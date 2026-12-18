﻿using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Auth;

namespace RiseOn.Data.Cloud {
    // Explicit managed simulation capability. Never wraps or promotes a native vendor write.
    // Single process memory only; no user/project/remote file IO.
    internal sealed class WholeSetSimulation : ISetRecoverySource, IConditionalSetProvider, IDisposable {
        private sealed class Head {
            internal byte[] Bytes;
            internal SetHead Payload;
            internal string Context = Guid.NewGuid().ToString("N");
            // Account-scoped, exact-payload operation ledger. An applied attempt
            // must never become a permanent rejection after its head changes.
            internal readonly Dictionary<Guid, (SetHead Payload, SetReply Reply)> Attempts = new();
        }
        private readonly object mutex = new();
        private readonly Dictionary<string, Head> accounts = new();
        private readonly Dictionary<string, Func<bool>> grants = new();
        private readonly Func<string> identity;
        private readonly Func<string> scenario;
        private bool disposed;
        private long revision;
        internal long Revision => Interlocked.Read(ref revision);
        internal int Writes { get; private set; }
        internal Action BeforeCompare;
        internal WholeSetSimulation(Func<string> identity, Func<string> scenario) {
            this.identity = identity ?? throw new ArgumentNullException(nameof(identity));
            this.scenario = scenario ?? throw new ArgumentNullException(nameof(scenario));
        }
        internal RecoveryBinding Bind(AuthState state, byte[] root, Guid game, Guid key, int budget) {
            var principal = identity();
            bool Current() => !disposed && identity() == principal && ReferenceEquals(AuthSdk.State, state);
            var binding = new RecoveryBinding(state, "whole-set-simulation:" + principal, root, game, key, budget, this, Current, this);
            lock (mutex) { grants[binding.Actor.Owner] = Current; Interlocked.Increment(ref revision); }
            return binding;
        }
        // Only Editor simulation composition calls this. Production still needs an audited reader/provider.
        internal RecoveryBinding BindConfigured(AuthState state) {
            var settings = DataSettings.Current;
            if (settings == null || !settings.TryReadSecurity(out var game, out var key, out var root, out var budget))
                throw new InvalidOperationException("Configure the whole-set security profile before simulation.");
            try { return Bind(state, root, game, key, budget); }
            finally { Array.Clear(root, 0, root.Length); }
        }
        private Head Account(string owner) {
            if (!accounts.TryGetValue(owner, out var head)) accounts.Add(owner, head = new Head());
            return head;
        }
        private void Check() {
            if (disposed) throw new ObjectDisposedException(nameof(WholeSetSimulation));
            if (scenario() == "Offline") throw new SetRecoveryUnavailableException();
        }
        private void Check(string owner) {
            Check();
            if (!grants.TryGetValue(owner, out var current) || !current())
                throw new InvalidOperationException("Simulation principal is not current.");
        }
        public Task<SetRecoveryRead> ReadAsync(string owner, int budget, CancellationToken token) {
            lock (mutex) {
                Check(owner); token.ThrowIfCancellationRequested(); var head = Account(owner);
                return Task.FromResult(new SetRecoveryRead(owner, head.Bytes == null ? SetReadKind.ConfirmedAbsent : SetReadKind.Single,
                    head.Context, head.Bytes == null ? null : (byte[])head.Bytes.Clone()));
            }
        }
        public Task<SetReply> CompareAndWriteAsync(SetCloudSync.Request request) {
            // Race injection happens before the serialization point. All checks are inside the lock.
            BeforeCompare?.Invoke();
            lock (mutex) {
                Check(request.Owner); var head = Account(request.Owner);
                if (head.Attempts.TryGetValue(request.Attempt, out var prior))
                    return Task.FromResult(prior.Payload.Equals(request.Payload) ? prior.Reply : SetReply.Unknown);
                if (scenario() == "Quota" || request.Context != head.Context || !request.Expected.Equals(head.Payload)) {
                    head.Attempts.Add(request.Attempt, (request.Payload, SetReply.TerminalNotApplied));
                    return Task.FromResult(SetReply.TerminalNotApplied);
                }
                head.Attempts.Add(request.Attempt, (request.Payload, SetReply.SdkAccepted));
                head.Bytes = request.Bytes; head.Payload = request.Payload; head.Context = Guid.NewGuid().ToString("N"); ++Writes;
                Interlocked.Increment(ref revision);
                return Task.FromResult(scenario() == "UnknownAfterWrite" ? SetReply.Unknown : SetReply.SdkAccepted);
            }
        }
        public Task<bool> PermanentlyRejectedAsync(string owner, Guid attempt, SetHead payload) {
            lock (mutex) { Check(owner); return Task.FromResult(Account(owner).Attempts.TryGetValue(attempt, out var prior) &&
                prior.Reply == SetReply.TerminalNotApplied && prior.Payload.Equals(payload)); }
        }
        internal void Seed(string owner, byte[] bytes, SetHead payload) {
            lock (mutex) {
                Check(owner); var head = Account(owner);
                head.Bytes = (byte[])bytes.Clone(); head.Payload = payload; head.Context = Guid.NewGuid().ToString("N");
                Interlocked.Increment(ref revision);
            }
        }
        internal async Task SeedCurrentAsync() {
            var binding = DataCloudSdk.ReleasedRecovery;
            var store = DataSdk.Active;
            if (binding == null || store == null || !ReferenceEquals(binding.Actor.Provider, this))
                throw new InvalidOperationException("Boot the explicit whole-set simulation before seeding.");
            var flushed = await store.Owner.Wait(store.FlushAsync());
            if (!flushed.IsSuccess || DataSdk.Active != store || DataCloudSdk.ReleasedRecovery != binding)
                throw new InvalidOperationException("The original whole-set owner is unavailable.");
            var local = store.Current;
            var candidate = new SaveSet(Guid.NewGuid(), checked(local.Revision + 1), local.Parts.Values, Array.Empty<byte>());
            var bytes = binding.Actor.Codec.Seal(candidate);
            Seed(binding.Actor.Owner, bytes, new SetHead(candidate.Version, SetHead.Hash(bytes)));
            DataCloudSdk.Reconnect();
        }
        public void Dispose() { lock (mutex) { disposed = true; accounts.Clear(); grants.Clear(); Interlocked.Increment(ref revision); } }
    }
}