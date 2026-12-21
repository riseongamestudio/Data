﻿using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Auth;
using Newtonsoft.Json.Linq;

namespace RiseOn.Data.Cloud {
    // This capability is read-only. Neither stock bridge implements conditional writes.
    internal interface INativeSetPlatform : IDisposable {
        event Action Invalidated;
        Task<NativeSetIdentity> VerifyIdentityAsync();
        Task<RemoteRead> ReadSetAsync(string filename, NativeSetIdentity expected);
        bool CanConfirmAbsence { get; }
    }
    internal sealed class NativeSetIdentity {
        internal readonly string Player, Principal;
        internal NativeSetIdentity(string player, string principal) {
            if (string.IsNullOrWhiteSpace(player) || string.IsNullOrWhiteSpace(principal))
                throw new InvalidDataException("Native player/cloud identity is absent.");
            Player = player; Principal = principal;
        }
        internal bool Same(NativeSetIdentity other) => other != null && Player == other.Player && Principal == other.Principal;
        internal static NativeSetIdentity Parse(string value) {
            var json = JObject.Parse(value);
            return new NativeSetIdentity((string)json["player"], (string)json["principal"]);
        }
    }
    internal sealed class NativeSetRecovery : ISetRecoverySource, IDisposable {
        private readonly INativeSetPlatform platform;
        private readonly AuthState state;
        private readonly Func<AuthState> current;
        private readonly string filename;
        private string owner;
        private bool retired, disposed;
        private NativeSetRecovery(INativeSetPlatform platform, AuthState state,
            Func<AuthState> current, string filename) {
            this.platform = platform; this.state = state; this.current = current; this.filename = filename;
            platform.Invalidated += Retire;
        }
        private void Retire() { retired = true; }
        internal ICloudPlatform ConflictPlatform => IsCurrent() ? platform as ICloudPlatform : null;
        internal bool IsCurrent() {
            if (retired || disposed) return false;
            try { return ReferenceEquals(current(), state); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { return false; }
        }
        private void Check(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) throw new CloudFault(DataCloudCode.OwnerMismatch, "The native reader owner retired.");
        }
        private async Task<T> Await<T>(Task<T> operation, CancellationToken token) {
            if (operation == null) throw new InvalidDataException("Native operation returned no task.");
            if (!token.CanBeCanceled) return await operation;
            var canceled = new TaskCompletionSource<bool>();
            using (token.Register(() => canceled.TrySetResult(true))) {
                if (await Task.WhenAny(operation, canceled.Task) != operation) {
                    // Native SDK reads are not cancelable. Observe late faults; never use a late result.
                    _ = operation.ContinueWith(t => { var ignored = t.Exception; }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    token.ThrowIfCancellationRequested();
                }
                return await operation;
            }
        }
        // Admission occurs before Core starts its read deadline. A native identity
        // callback that never arrives must not hold Boot indefinitely. A deadline
        // is unavailability, never authoritative absence or permission to reset.
        private async Task<NativeSetIdentity> AwaitIdentity(Task<NativeSetIdentity> operation,
            CancellationToken token, int milliseconds) {
            if (operation == null) throw new InvalidDataException("Native identity returned no task.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            var timer = Task.Delay(milliseconds, deadline.Token);
            if (await Task.WhenAny(operation, timer) != operation) {
                _ = operation.ContinueWith(t => { var ignored = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                token.ThrowIfCancellationRequested();
                throw new CloudFault(DataCloudCode.Unavailable, "Native identity admission deadline elapsed.");
            }
            deadline.Cancel();
            token.ThrowIfCancellationRequested();
            return await operation;
        }
        internal static async Task<RecoveryBinding> BindAsync(AuthState state, INativeSetPlatform platform,
            Func<AuthState> current, byte[] root, Guid game, Guid key, int budget, CancellationToken token, int identityTimeoutMs = 10000) {
            if (platform == null) throw new ArgumentNullException(nameof(platform));
            if (identityTimeoutMs < 1) throw new ArgumentOutOfRangeException(nameof(identityTimeoutMs));
            NativeSetRecovery reader = null;
            try {
                if (state == null || state.Status != AuthStatus.SignedIn || state.Self == null ||
                    state.Self.Generation != state.Generation || state.Self.Platform != state.Platform ||
                    state.Platform == AuthPlatform.Unsupported || !ReferenceEquals(current(), state))
                    throw new CloudFault(DataCloudCode.OwnerMismatch, "A current signed-in native player is required.");
                // Subscribe before identity I/O. A native invalidation during verification fences admission.
                reader = new NativeSetRecovery(platform, state, current,
                    "riseon-save-set-" + game.ToString("N") + "-" + key.ToString("N"));
                reader.Check(token);
                var identity = await reader.AwaitIdentity(platform.VerifyIdentityAsync(), token, identityTimeoutMs);
                reader.Check(token);
                if (identity == null || identity.Player != state.Self.Id)
                    throw new CloudFault(DataCloudCode.OwnerMismatch, "Auth and native provider players differ.");
                reader.identityValue = identity;
                var binding = new RecoveryBinding(state, identity.Principal, root, game, key, budget, reader, reader.IsCurrent);
                reader.owner = binding.Actor.Owner;
                return binding;
            } catch {
                if (reader != null) reader.Dispose();
                else { try { platform.Dispose(); } catch (Exception error) when (!(error is OutOfMemoryException)) { } }
                throw;
            }
        }
        internal void AttachGrant(Action<INativeSetPlatform> attach) => attach(platform);
        internal StartupReadIssue Issue { get; private set; }
        private NativeSetIdentity identityValue;
        private (DateTime? time, string device)[] metadata;
        internal DataCloudCopy Describe(int index, string issue) {
            var info = metadata != null && index < metadata.Length ? metadata[index] : default;
            return new DataCloudCopy(info.time, info.device, issue == null, issue);
        }
        public async Task<SetRecoveryRead> ReadAsync(string expectedOwner, int byteLimit, CancellationToken token) {
            Check(token);
            if (expectedOwner != owner) throw new CloudFault(DataCloudCode.OwnerMismatch, "Unexpected whole-set owner.");
            if (byteLimit < 1) throw new ArgumentOutOfRangeException(nameof(byteLimit));
            try {
                var before = await Await(platform.VerifyIdentityAsync(), token); Check(token);
                if (!identityValue.Same(before)) throw new CloudFault(DataCloudCode.OwnerMismatch, "Native principal changed before reading.");
                var read = await Await(platform.ReadSetAsync(filename, identityValue), token); Check(token);
                var after = await Await(platform.VerifyIdentityAsync(), token); Check(token);
                if (!identityValue.Same(after)) throw new CloudFault(DataCloudCode.OwnerMismatch, "Native principal changed during reading.");
                // A plain empty enumeration has no owner. Only a separately verified
                // per-request result from the PGS bridge can supplement that evidence.
                bool verified = read?.verifiedMissingPlayer != null;
                if (verified && (state.Platform != AuthPlatform.Android || !read.confirmedMissing ||
                    read.verifiedMissingPlayer != identityValue.Player || identityValue.Principal != "pgs:" + identityValue.Player))
                    throw new CloudFault(DataCloudCode.OwnerMismatch, "The absence proof does not match this player.");
                var result = Convert(read, expectedOwner, byteLimit, platform.CanConfirmAbsence || verified);
                Issue = result.Kind == SetReadKind.Unknown ? read.issue : StartupReadIssue.Unknown;
                metadata = read.nativeConflict ? read.copies.ConvertAll(copy => (copy.savedUtc, copy.device)).ToArray() : null;
                return result;
            } catch (CloudFault fault) when (fault.code == DataCloudCode.Offline && !fault.dispatched) {
                Check(token);
                throw new SetRecoveryUnavailableException();
            }
        }
        internal static SetRecoveryRead Convert(RemoteRead read, string owner, int limit, bool authoritativeAbsence) {
            if (limit < 1 || string.IsNullOrWhiteSpace(owner)) throw new InvalidDataException("A valid owner and byte budget are required.");
            if (read == null || string.IsNullOrWhiteSpace(read.context) || read.copies == null ||
                read.confirmedMissing && (read.copies.Count != 0 || read.nativeConflict))
                throw new InvalidDataException("Incomplete native read provenance.");
            if (read.confirmedMissing)
                return new SetRecoveryRead(owner, authoritativeAbsence ? SetReadKind.ConfirmedAbsent : SetReadKind.Unknown, read.context);
            if (read.nativeConflict) {
                if (read.copies.Count < 2 || read.copies.Count > 32) throw new InvalidDataException("Incomplete conflict snapshot.");
            } else if (read.copies.Count != 1) throw new InvalidDataException("Expected exactly one native head.");
            long total = 0;
            var rows = new byte[read.copies.Count][];
            var ids = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Length; ++i) {
                var copy = read.copies[i];
                if (copy == null || string.IsNullOrWhiteSpace(copy.id) || !ids.Add(copy.id) || copy.issue != null || copy.bytes == null)
                    throw new InvalidDataException("A native branch is unavailable or ambiguous.");
                total += copy.bytes.LongLength;
                if (total > limit) throw new InvalidDataException("Native snapshot exceeds the aggregate byte budget.");
                rows[i] = copy.bytes;
            }
            return read.nativeConflict
                ? new SetRecoveryRead(owner, SetReadKind.NativeConflict, read.context, null, rows)
                : new SetRecoveryRead(owner, SetReadKind.Single, read.context, rows[0]);
        }
        internal Exception DisposalError { get; private set; }
        public void Dispose() {
            if (disposed) return;
            disposed = retired = true;
            try { platform.Invalidated -= Retire; }
            catch (Exception error) when (!(error is OutOfMemoryException)) { DisposalError = error; }
            try { platform.Dispose(); }
            catch (Exception error) when (!(error is OutOfMemoryException)) {
                DisposalError = DisposalError == null ? error : new AggregateException(DisposalError, error);
            }
        }
        internal static async Task<RecoveryBinding> CreateConfiguredAsync(AuthState state, CancellationToken token) {
            INativeSetPlatform platform = null;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (state.Platform == AuthPlatform.Android) platform = new AndroidCloud();
#elif UNITY_IOS && !UNITY_EDITOR
            if (state.Platform == AuthPlatform.IOS) platform = new AppleCloud();
#endif
            if (platform == null) return null;
            var settings = DataSettings.Current;
            if (settings == null || !settings.TryReadSecurity(out var game, out var key, out var root, out var budget)) {
                platform.Dispose();
                throw new InvalidOperationException("Configure the whole-set security profile before native Cloud boot.");
            }
            try { return await BindAsync(state, platform, () => AuthSdk.State, root, game, key, budget, token); }
            finally { Array.Clear(root, 0, root.Length); }
        }
    }
}