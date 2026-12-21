﻿using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Auth;
using UnityEngine;

namespace RiseOn.Data.Cloud {
    // Only an audited platform binding can supply the cloud principal, a recovery reader
    // and a live identity check. A normal platform WriteAsync is not a CAS provider.
    internal sealed class RecoveryBinding {
        internal readonly AuthState State;
        internal readonly SetCloudSync.Actor Actor;
        internal readonly ISetRecoverySource Reader;
        // Recovery is wrapped to fence identities. Keep its original native
        // presentation capability without exposing ordinary writes as CAS.
        internal ICloudPlatform ConflictPlatform => Reader as ICloudPlatform ?? (Reader as NativeSetRecovery)?.ConflictPlatform;
        internal readonly Func<bool> IsCurrent;
        internal RecoveryBinding(AuthState state, string principal, byte[] material, Guid game, Guid key,
            int budget, ISetRecoverySource reader, Func<bool> isCurrent)
            : this(state, principal, material, game, key, budget, reader, isCurrent, null) { }
        // Only trusted package composition may install this capability. Stock
        // Snapshots/GameKit writes are deliberately never promoted into CAS.
        internal RecoveryBinding(AuthState state, string principal, byte[] material, Guid game, Guid key,
            int budget, ISetRecoverySource reader, Func<bool> isCurrent, IConditionalSetProvider provider) {
            if (state == null || state.Status != AuthStatus.SignedIn || state.Self == null ||
                state.Self.Generation != state.Generation || state.Self.Platform != state.Platform ||
                string.IsNullOrWhiteSpace(state.Self.Id) || string.IsNullOrWhiteSpace(principal))
                throw new ArgumentException("A verified player and provider principal are required.");
            State = state;
            IsCurrent = isCurrent ?? throw new ArgumentNullException(nameof(isCurrent));
            Reader = reader ?? throw new ArgumentNullException(nameof(reader));
            using var buffer = new MemoryStream();
            using (var bytes = new BinaryWriter(buffer, new UTF8Encoding(false, true), true)) {
                bytes.Write("RiseOn.Data.Cloud.v1");
                bytes.Write(state.Platform.ToString());
                bytes.Write(state.Self.Id);
                bytes.Write(principal);
            }
            Actor = new SetCloudSync.Actor(buffer.ToArray(), material, game, key, budget, provider);
        }
    }

    public static partial class DataCloudSdk {
        public static DataCloudBootStep Boot { get; } = new();
        private static CloudRuntime runtime;
        private static IDisposable host;
        // Host allocation is injected only by isolated managed tests; default is the Unity owner.
        internal static Func<CloudRuntime, IDisposable> hostFactory = CloudHost.Attach;
        public static DataCloudChange State {
            get { EnsureMain(); runtime?.Tick(); return runtime?.State ?? Dormant(); }
        }
        private static DataCloudChange Dormant() => new(default, false, true, false,
            new DataCloudResult(default, DataCloudCode.NotInitialized, DataCloudPhase.Boot), 0);
        private static void EnsureMain() {
            if (thread == 0 || Thread.CurrentThread.ManagedThreadId != thread || !ReferenceEquals(SynchronizationContext.Current, main))
                throw new InvalidOperationException("Call Cloud observation from the captured owner context.");
        }
        internal static Func<AuthState, RecoveryBinding> editorRecovery;
        // Isolated managed tests replace only this factory, not platform policy.
        internal static Func<AuthState, CancellationToken, Task<RecoveryBinding>> nativeRecoveryFactory = NativeSetRecovery.CreateConfiguredAsync;
        internal static RecoveryBinding ReleasedRecovery => releasedBinding;
        internal static string ObservationStamp {
            get {
                if (thread == 0 || Thread.CurrentThread.ManagedThreadId != thread || !ReferenceEquals(SynchronizationContext.Current, main)) return "no-owner-context";
                var value = State;
                return $"{value.Checkpoint:N}:{value.Version}:{value.Pending}:{value.Result.Code}";
            }
        }
        internal static Func<DataCloudConflict, CancellationToken, Task<DataCloudChoice>> editorView;
        private static SynchronizationContext main;
        private static int thread;
        private static IDisposable observer;
        private static Func<AuthState, RecoveryBinding> resolver;
        private static object opening;
        private static bool resetting;
        private static object session, owner;
        private static RecoveryBinding releasedBinding;
        internal static bool ConditionalProviderInstalled => releasedBinding?.Actor.Provider != null && !releasedBinding.Actor.Closed;
        internal static void RegisterRecovery(Func<AuthState, RecoveryBinding> resolve) {
            if (resetting) throw new InvalidOperationException("Cloud subsystem is retiring.");
            if (resolver != null || opening != null || session != null) throw new InvalidOperationException("Recovery is already registered.");
            if (resolve == null) throw new ArgumentNullException(nameof(resolve));
            // This is a requirement declaration, never ownership of the local
            // profile factory. Core evaluates it when boot actually opens storage.
            DataSdk.RequireCloudRecovery();
            resolver = resolve;
        }
        internal static SyncResult Unsupported() => new(new[] { new DataCloudResult(default, DataCloudCode.Unsupported,
            DataCloudPhase.Boot, "No atomic conditional provider is installed. No upload was attempted.") });
        /// <summary>Explicit safe checkpoint. May ask again after Defer or a view failure;
        /// pause, reconnect and ticks never retry the choice. Stop local mutation while awaiting.</summary>
        public static Task<SyncResult> SyncAsync(CancellationToken token = default) => OnMain(async () => {
            var original = runtime;
            var result = token.IsCancellationRequested ? Outcome(DataCloudCode.Canceled, DataCloudPhase.Preflight) : await SynchronizeAsync(token);
            original?.Complete(result);
            return result;
        });
        /// <summary>Replays one whole-set state. Subscription ends at retirement; subscribe again for a new owner.</summary>
        public static IDisposable ObserveChanges(Action<DataCloudChange> observer) {
            EnsureMain();
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            var original = runtime;
            if (original != null) return original.Observe(observer);
            // Preboot observation is an inert snapshot, never authority to follow a later owner.
            try { observer(Dormant()); } catch (Exception error) when (!(error is OutOfMemoryException)) { }
            return new EmptySubscription();
        }
        private sealed class EmptySubscription : IDisposable { public void Dispose() { } }
        internal static void Reconnect() { EnsureMain(); runtime?.Reconnect(); }
        internal static System.Collections.Generic.IReadOnlyList<(string Name, string Json)> DescribeLocal() {
            EnsureMain();
            return runtime?.DescribeLocal() ?? Array.Empty<(string, string)>();
        }
        internal static Task<DataCloudResult> PauseAsync() { EnsureMain(); return runtime?.PauseAsync() ?? Task.FromResult(new DataCloudResult(default, DataCloudCode.NotInitialized, DataCloudPhase.Lifecycle)); }
        internal static Task<T> OnMain<T>(Func<Task<T>> operation) {
            if (Thread.CurrentThread.ManagedThreadId == thread && ReferenceEquals(SynchronizationContext.Current, main)) return operation();
            if (main == null) return Task.FromException<T>(new InvalidOperationException("Unity main thread has not been captured."));
            var completion = new TaskCompletionSource<T>();
            main.Post(async _ => { try { completion.TrySetResult(await operation()); } catch (Exception error) { completion.TrySetException(error); } }, null);
            return completion.Task;
        }
        internal static void Post(Action action) { if (Thread.CurrentThread.ManagedThreadId == thread) action(); else if (main != null) main.Post(_ => action(), null); }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() {
            resetting = true;
            try { Shutdown(); opening = null; synchronizing = null; resolver = null; DataCloudCatalog.bindings.Clear(); }
            finally { resetting = false; }
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void Capture() {
            main = SynchronizationContext.Current; thread = Thread.CurrentThread.ManagedThreadId;
            if (editorRecovery != null && resolver == null) RegisterRecovery(editorRecovery);
#if !UNITY_EDITOR && (UNITY_ANDROID || UNITY_IOS)
            if (resolver == null) DataSdk.RequireCloudRecovery();
#endif
        }
        internal static async Task<DataResult> OpenAsync(CancellationToken token, RiseOn.Bootstrap.BootContext context = null,
            Action<StartupReadIssue> reportIssue = null, Action<INativeSetPlatform> attachGrant = null) {
            DataResult Deny(string reason) => new DataResult(DataCode.NotInitialized, DataPhase.Catalog, detail:reason);
            if (resetting || opening != null || !DataSdk.WaitingForCloud) return Deny("Core is not waiting for Cloud.");
            if (token.IsCancellationRequested) return new DataResult(DataCode.Canceled, DataPhase.Read);
            var lease = new object();
            opening = lease;
            RecoveryBinding binding = null;
            bool transferred = false, ready = false;
            try {
                Forget();
                if (opening != lease || !DataSdk.WaitingForCloud) return Deny("Recovery opening was retired.");
                session = lease;
                var gate = owner = DataSdk.BootIdentity;
                var state = AuthSdk.State;
                var hasLocal = DataSdk.HasValidatedLocalForCloud;
                bool localContinuation = false;
                if (state.Status == AuthStatus.SignedIn) {
                    try {
                        binding = resolver != null ? resolver(state) : await nativeRecoveryFactory(state, token);
                    } catch (CloudFault fault) when (hasLocal && (fault.code == DataCloudCode.Offline ||
                        fault.code == DataCloudCode.Unavailable || fault.code == DataCloudCode.Unsupported)) {
                        // Existing authenticated local bytes remain usable without
                        // provider availability. This grants no remote capability.
                        localContinuation = true;
                    }
                    token.ThrowIfCancellationRequested();
                    if (binding == null) {
                        if (!hasLocal) return Deny("No verified reader for this session.");
                        localContinuation = true;
                    } else if (!ReferenceEquals(binding.State, state)) return Deny("No verified reader for this session.");
                } else if (hasLocal) {
                    // Unresolved or signed-out Auth is not guest creation. Existing
                    // local authority is sufficient only for these exact bytes.
                    localContinuation = true;
                } else if (state.Status != AuthStatus.LocalOnly || state.Self != null) {
                    return Deny("Auth is unresolved. A guest must be explicit.");
                }
                bool OwnsGate() => session == lease && DataSdk.BootIdentity == gate;
                bool MatchesPrincipal(AuthState now) =>
                    OwnsGate() && now.Status == state.Status && now.Platform == state.Platform &&
                    now.Generation == state.Generation && now.Self?.Id == state.Self?.Id &&
                    now.Self?.Generation == state.Self?.Generation;
                bool validating = false;
                bool Current() {
                    if (validating) return false;
                    validating = true;
                    // A provider check may pump a new identity without delivering an
                    // observer notification. Recheck both the lease and the principal.
                    try {
                        return MatchesPrincipal(AuthSdk.State) &&
                            (binding == null || binding.IsCurrent()) && MatchesPrincipal(AuthSdk.State);
                    } catch { return false; }
                    finally { validating = false; }
                }
                // Until handoff, this lease does not own the Core gate. A competing
                // claim must run its own validation without inheriting our sentinel.
                bool Probe() => !transferred ? Current() : DataSdk.CheckPrincipal(gate, Current);
                if (!Probe()) return Deny("The recovery session changed.");
                // Subscription delivers inline. A callback may retire the lease before
                // ObserveState returns, so publish the handle only to its original owner.
                var attached = AuthSdk.ObserveState(_ => {
                    if (!OwnsGate()) return;
                    // An in-flight provider check already samples Auth again on return.
                    // A nested notification still fences an actual principal change.
                    bool valid = validating ? MatchesPrincipal(AuthSdk.State) : Probe();
                    if (!valid && OwnsGate()) DataSdk.Revoke();
                });
                if (!OwnsGate()) {
                    attached.Dispose();
                    return Deny("Retired while subscribing to Auth.");
                }
                observer = attached;
                if (!Probe()) return Deny("The recovery session changed.");
                if (attachGrant != null && binding?.Reader is NativeSetRecovery reader)
                    reader.AttachGrant(attachGrant);
                transferred = true;
                var loop = DataSdk.SessionOwner;
                async Task<int> ChooseStartup(string[] issues, CancellationToken lifetime) {
                    using var modal = context == null ? null : await context.WaitForPlayerAsync(lifetime);
                    if (lifetime.IsCancellationRequested || !Current()) return -1;
                    var copies = new DataCloudCopy[issues.Length];
                    for (int i = 0; i < issues.Length; ++i) {
                        var issue = issues[i] == null ? null : "This cloud save could not be verified.";
                        copies[i] = binding.Reader is NativeSetRecovery native ? native.Describe(i, issue)
                            : new DataCloudCopy(null, null, issue == null, issue);
                    }
                    var conflict = new DataCloudConflict("Save set", new DataCloudCopy(null, Environment.MachineName, false), copies);
                    var view = editorView;
                    var choice = await (view != null ? view(conflict, lifetime)
                        : ConflictPresenter.ChooseAsync(DataCloudSettings.Current, binding.ConflictPlatform, conflict, lifetime));
                    return !lifetime.IsCancellationRequested && Current() && choice.Selection == DataCloudSelection.UseCloud
                        ? choice.Candidate : -1;
                }
                var recovery = DataSdk.CompleteSetAsync(binding?.Actor, binding?.Reader, Current, token, localContinuation, ChooseStartup);
                // Destruction may precede the first provider reply. The old owner must
                // be able to retire this exact observer before surrendering its queue.
                void DetachLease() { Forget(lease); }
                if (!recovery.IsCompleted && OwnsGate()) ((SaveSetBoot)gate).DetachSession = DetachLease;
                var result = await SaveSetOwner.Track(loop, recovery);
                if (result.Code == DataCode.RecoveryRequired && result.Detail == nameof(SetBootPath.UnconfirmedAbsence)
                    && binding?.Reader is NativeSetRecovery source && ReferenceEquals(AuthSdk.State, state) && !token.IsCancellationRequested)
                    reportIssue?.Invoke(source.Issue);
                var released = result.IsSuccess && Probe() && DataSdk.Active != null;
                // The Auth handle belongs to the original owner context. A later
                // SubsystemRegistration may already have a different context.
                if (released) {
                    ((SaveSetBoot)gate).DetachSession = DetachLease;
                    releasedBinding = binding;
                    var active = DataSdk.Active;
                    var created = new CloudRuntime(active, binding, () => session == lease && owner == gate);
                    runtime = created;
                    host = hostFactory(created) ?? throw new InvalidOperationException("Cloud owner host was not installed.");
                    ready = created.IsCurrent;
                }
                if (result.IsSuccess && !ready) { if (OwnsGate()) DataSdk.Revoke(); return Deny("No current save set."); }
                return result;
            } finally {
                if (!transferred && binding != null && !binding.Actor.Claimed) binding.Actor.Dispose();
                if (!ready && binding?.Reader is NativeSetRecovery nativeReader) nativeReader.Dispose();
                if (!ready && session == lease) {
                    if (transferred && OwnsOriginal()) DataSdk.Revoke();
                    Forget(lease);
                }
                bool OwnsOriginal() => owner != null && DataSdk.BootIdentity == owner;
                // A surrendered completion may span SubsystemRegistration. Only
                // its original lease may release the current opening sentinel.
                if (opening == lease) opening = null;
            }
        }
        private static void Forget(object expected = null) {
            if (expected != null && session != expected) return;
            var previous = runtime; runtime = null;
            var previousHost = host; host = null;
            var previousReader = releasedBinding?.Reader as NativeSetRecovery;
            releasedBinding = null; session = owner = null;
            previousReader?.Dispose();
            var attached = observer; observer = null;
            attached?.Dispose(); previous?.Dispose(); previousHost?.Dispose();
        }
        internal static void Shutdown() {
            var original = session;
            if (original == null) return;
            if (DataSdk.BootIdentity == owner) DataSdk.Revoke();
            Forget(original);
        }
        internal static void Destroyed(CloudRuntime original) {
            if (ReferenceEquals(runtime, original)) Shutdown();
            else original.Dispose();
        }
    }
}