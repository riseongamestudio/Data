using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using RiseOn.Core;
using UnityEngine;

namespace RiseOn.Data {
    public static partial class DataSdk {
        public static DataBootStep Boot { get; } = new();
        // The legacy Editor and Debug clients must never acquire a per-key runtime store.
        private static Func<(string directory, SaveSetCodec codec, SaveSetCatalog catalog)> open;
        private static Func<string> previousStore;
        private static bool busy, revoked, stopRequested;
        private static SaveSetBoot gate;
        private static object registration;
        private static bool OwnsRoster => !revoked && DataCatalog.Owns(registration);
        private static bool CurrentSession(SaveSetBoot host) => host != null && gate == host && host.OnOwner && OwnsRoster;
        private static SaveSetCodec codec;
        private static Task<Result<DataCode>> drain;
        private static bool ending, destroying;
        private static SaveSetBoot priorFence;
        private static bool PriorLifecycle => gate != null && ReferenceEquals(priorFence, gate)
            && gate.Owner.OriginalThread && !gate.Owner.Recovering && gate.Owner.Released;
        private static Result<DataCode> ObservePrior() => gate.Owner.Settled && drain?.Status == TaskStatus.RanToCompletion
            ? drain.GetAwaiter().GetResult()
            : DataResults.Of(DataCode.ExternalChange, DataPhase.Flush, detail: "Prior retirement pending.", operation: "FlushAsync");
        internal static SaveSetOwner SessionOwner => gate?.Owner;

        public static DataOwnerLease AcquireOwnerLease() {
            var store = Active;
            var owner = SessionOwner;
            return store == null || owner == null ? null : new DataOwnerLease(store, owner);
        }

        // No Auth callbacks here. A pause only seals already admitted local edits.
        internal static Result<DataCode> PauseOwned(int milliseconds) {
            if (milliseconds < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
            if (PriorLifecycle) return ObservePrior();
            if (gate != null && !gate.OnOwner) throw new InvalidOperationException("Pause Data on its owning context.");
            if (ending || gate?.Store == null) return DataResults.Of(DataCode.Success, DataPhase.Flush);
            return gate.Pause(milliseconds);
        }
        // Retire while the original context is still valid. Never start a new boot
        // from late game callbacks before the next SubsystemRegistration.
        internal static Result<DataCode> RetireOwned(int milliseconds) {
            if (milliseconds < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
            if (PriorLifecycle) {
                ending = true;
                FinishDestroyed();
                return ObservePrior();
            }
            var host = gate;
            if (host != null && !host.OnOwner) throw new InvalidOperationException("Retire Data on its owning context.");
            ending = true;
            Revoke();
            if ((host != null && !host.Owner.Drain(milliseconds)) || busy || (gate != null && drain?.IsCompleted != true))
                return DataResults.Of(DataCode.ExternalChange, DataPhase.Flush, detail: "Retirement incomplete. Preserve owner and retry.");
            return RetireAsync().GetAwaiter().GetResult();
        }
        // The awaited stage is published only after it has returned to its caller.
        // Do not surrender a profile factory, an ordinary close or an active user callback.
        private static Task<Result<DataCode>> startup;
        internal static void OwnerDestroyed() {
            var host = gate;
            if (!ending || !revoked || destroying || host == null || !host.OnOwner || host.Owner.Released) return;
            destroying = true;
            try {
            if (busy && startup != null && drain == null && !host.Interrupted) {
                var completed = idle.Task;
                host.InterruptStartup();
                drain = CloseInterrupted(host, completed, codec);
            }
            if ((!busy || host.Interrupted) && drain != null) host.Owner.ReleaseAtDestruction();
            } finally { destroying = false; }
        }
        private static async Task<Result<DataCode>> CloseInterrupted(SaveSetBoot host, Task completed, SaveSetCodec local) {
            // Never touch keys until the original IO and the startup state machine unwind.
            await host.Owner.Wait(completed);
            return await host.Owner.Wait(DrainAsync(host, local));
        }
        private static bool FinishDestroyed() {
            var host = gate;
            if (host == null || !host.Owner.Released) return true;
            if (!revoked || (busy && !host.Interrupted) || drain == null)
                throw new InvalidOperationException("Missing the sealed teardown fence.");
            return host.Owner.FinishReleased(1000) && !busy && drain.IsCompleted;
        }
        private static TaskCompletionSource<bool> idle;

        // Trusted composition supplies fresh device material and the complete generated
        // catalog. A missing profile must never select the old per-key implementation.
        internal static void RegisterSaveSet(Func<(string, SaveSetCodec, SaveSetCatalog)> factory, Func<string> previousStoreDirectory = null) {
            if (open != null || (busy && !PriorLifecycle) || (gate != null && !revoked)) throw new InvalidOperationException("Data is already registered.");
            open = factory ?? throw new ArgumentNullException(nameof(factory));
            previousStore = previousStoreDirectory;
        }
        // Resolve generated registrations at boot, after all assembly callbacks. Never open
        // a platform profile for an incomplete catalog or synthesize a portable fallback.
        internal static void RegisterGeneratedSaveSet(Func<(string directory, SaveSetCodec codec)> profile, DataBindingMode binding = DataBindingMode.On) {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            DataStorageLocation location = null;
            RegisterSaveSet(() => {
                location = PlatformStorage.Resolve(binding);
                var catalog = DataCatalog.Provision();
                var local = profile();
                if (!string.Equals(local.directory, location.Directory, StringComparison.Ordinal)) { local.codec.Dispose(); throw new InvalidOperationException("Generated Data profile directory disagrees with platform storage resolver."); }
                return (location.Directory, local.codec, catalog);
            }, () => location.PreviousStoreDirectory);
        }
        // New generated registrations receive the resolved platform context so
        // the envelope layer can bind local codecs. Cloud account scope is
        // independent of local device binding and is selected by its codec.
        internal static void RegisterGeneratedSaveSet(Func<DataStorageLocation, (string directory, SaveSetCodec codec)> profile, DataBindingMode binding) {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            DataStorageLocation location = null;
            RegisterSaveSet(() => {
                location = PlatformStorage.Resolve(binding);
                var local = profile(location);
                if (!string.Equals(local.directory, location.Directory, StringComparison.Ordinal)) { local.codec.Dispose(); throw new InvalidOperationException("Generated Data profile directory disagrees with platform storage resolver."); }
                return (location.Directory, local.codec, DataCatalog.Provision());
            }, () => location.PreviousStoreDirectory);
        }
        internal static void RegisterConfiguredSaveSet(Func<DataStorageLocation, (string directory, SaveSetCodec codec)> profile, DataBindingMode binding = DataBindingMode.On) {
            RegisterGeneratedSaveSet(profile, binding);
        }
        internal static void RegisterConfiguredFromSettings() {
            var settings = DataSettings.Current ?? throw new InvalidOperationException("RiseOn Data settings asset is missing.");
            var mode = settings.bindToDevice ? DataBindingMode.On : DataBindingMode.Off;
            RegisterConfiguredSaveSet(location => DataProfileFactory.CreateFromSettings(location, settings, mode), mode);
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void RegisterConfiguredAtBoot() {
            if (DataSettings.Current != null) RegisterConfiguredFromSettings();
        }
        // False while the pack is only installed: no settings asset and no registered profile.
        internal static bool Configured => open != null;
        // Retirement must start on the context that owns the writer. A completed
        // drain is just a receipt and can safely be consumed on the next context.
        private static bool CanRetire => gate == null || (gate.Owner.Released
            ? gate.Owner.Settled && drain?.Status == TaskStatus.RanToCompletion
            : gate.OnOwner || drain?.Status == TaskStatus.RanToCompletion);
        internal static SaveSetStore Active {
            get {
                var host = gate;
                if (host == null || !host.OnOwner || busy || revoked) return null;
                if (CurrentSession(host)) return host.Store;
                if (gate == host && !busy) Revoke();
                return null;
            }
        }
        private static Result<DataCode> Fail(DataCode code, string reason, [CallerMemberName] string operation = null) =>
            DataResults.Of(code, DataPhase.Catalog, detail: reason, operation: operation);
        private static void Begin() { stopRequested = false; busy = true; idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }
        private static void End() { startup = null; busy = false; idle.TrySetResult(true); }
        internal static void Revoke() {
            // Check before touching stopRequested, the roster, or the drain slot.
            if (!CanRetire) throw new InvalidOperationException("Retire Data on its owning context.");
            if (busy) stopRequested = true;
            if (revoked) return;
            revoked = true;
            if (gate == null) return;
            if (!busy) drain = DrainAsync(gate, codec);
        }
        // A revoked host may never be opened again. Retain its fence result for a
        // later close, but destroy only its own keys as soon as its writer drains.
        private static Task<Result<DataCode>> DrainAsync(SaveSetBoot host, SaveSetCodec local) =>
            FinishDrainAsync(host.Owner, host.CloseAsync(), local);
        private static async Task<Result<DataCode>> FinishDrainAsync(SaveSetOwner loop, Task<Result<DataCode>> fence, SaveSetCodec local) {
            var result = await loop.Wait(fence);
            local.Dispose();
            return result;
        }
        private static async Task<Result<DataCode>> RetireAsync() {
            if (gate == null) return DataResults.Of(DataCode.Success, DataPhase.Flush);
            revoked = true;
            var result = await gate.Owner.Wait(drain ?? DrainAsync(gate, codec));
            codec = null;
            gate = null; drain = null; priorFence = null;
            return result;
        }
        internal static async Task<Result<DataCode>> CloseSetAsync() {
            var host = gate;
            if (destroying || host?.Owner.Released == true)
                return Fail(DataCode.ExternalChange, "Prior retirement must finish before closing.");
            Revoke();
            var operation = idle;
            if (busy) await SaveSetOwner.Track(SessionOwner, operation.Task);
            if (busy || operation != idle || host?.Owner.Released == true)
                return Fail(DataCode.ExternalChange, "The original close waiter no longer owns this operation.");
            Begin();
            try { return await SaveSetOwner.Track(SessionOwner, RetireAsync()); } finally { End(); }
        }
        internal static async Task<Result<DataCode>> OpenAsync(CancellationToken token) {
            if (ending) return Fail(DataCode.ExternalChange, "Data is exiting.");
            if (gate?.Owner.Released == true && (!gate.Owner.OriginalThread || gate.Owner.Recovering || (busy && !PriorLifecycle)))
                return Fail(DataCode.ExternalChange, "The original thread must finish the sealed retirement.");
            if (!FinishDestroyed()) return Fail(DataCode.ExternalChange, "Prior retirement pending. No new profile opened.");
            if (!CanRetire) return Fail(DataCode.ExternalChange, "Retire Data on its owning context before changing context.");
            if (busy) return Fail(DataCode.ExternalChange, "Data boot is busy.");
            if (open == null) return Fail(DataCode.NotReady, "No save-set profile was registered.");
            Begin();
            try {
                var result = await SaveSetOwner.Track(SessionOwner, RetireAsync());
                if (!result.IsSuccess) return result;
                if (stopRequested) return Fail(DataCode.ExternalChange, "Closed while draining the previous session.");
                if (token.IsCancellationRequested) return Fail(DataCode.Canceled, "Canceled before inspection.");
                registration = DataCatalog.Seal();
                revoked = false;
                var profile = open();
                codec = profile.codec ?? throw new InvalidOperationException("No local codec.");
                try {
                    if (!OwnsRoster) throw new InvalidOperationException("Retired while opening profile.");
                    profile.catalog.RequireExact(DataCatalog.Keys);
                    var host = new SaveSetBoot(new SaveSetFile(profile.directory, codec, new StoreFiles(), previousStore?.Invoke()), profile.catalog);
                    profile.catalog.Guard(() => CurrentSession(host));
                    gate = host;
                } catch { codec.Dispose(); codec = null; throw; }
                result = await gate.Owner.Wait(startup = gate.InitializeAsync(token));
                startup = null;
                if (gate.Interrupted) return result.IsSuccess ? Fail(DataCode.ExternalChange, "Startup interrupted.") : result;
                if (!OwnsRoster || token.IsCancellationRequested || !result.IsSuccess) {
                    var closed = await SaveSetOwner.Track(SessionOwner, RetireAsync());
                    if (!closed.IsSuccess) return closed;
                    return token.IsCancellationRequested ? Fail(DataCode.Canceled, "Canceled during inspection.") :
                        !result.IsSuccess ? result : Fail(DataCode.ExternalChange, "Retired during inspection.");
                }
                return result;
            } catch (Exception e) when (!(e is OutOfMemoryException)) {
                if (gate != null && !gate.Interrupted) await SaveSetOwner.Track(SessionOwner, RetireAsync());
                return DataResults.Of(DataCode.NotReady, DataPhase.Catalog, error: e, detail: "Could not initialize the save-set profile: " + e.Message);
            } finally { End(); }
        }
        public static LocalRead<T> Load<T>(DataKey<T> key) where T : class {
            var store = Active;
            if (store == null) return Missed(key);
            var result = store.Load(key);
            return StillActive(store) ? result : Missed(key);

            static LocalRead<T> Missed(DataKey<T> key) => new(NotReady(key, nameof(Load)), default, default, default);
        }
        internal static bool StillActive(SaveSetStore store) =>
            !busy && !revoked && gate?.Store == store && store == Active;
        // A call made before Data is open waits for the boot step. A boot that did not open Data leaves NotReady.
        private static async UniTask WaitForBootAsync(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            if (Active != null || Boot.Result != null) return;
            try { await Boot.WhenReady(token); }
            catch (InvalidOperationException) { } // The running boot has no Data step.
        }
        public static async UniTask<Result<DataCommit, DataCode>> SaveAsync<T>(DataKey<T> key, T snapshot, LocalVersion expected, CancellationToken token = default) where T : class {
            await WaitForBootAsync(token);
            var store = Active;
            if (store == null) return NotReady<DataCommit>(key, nameof(SaveAsync));
            // A committed write stays a fact even if its session was retired while publication was queued.
            return Canceled(await store.Owner.Wait(store.SaveAsync(key, snapshot, expected, token)), token);
        }
        // Cancellation is an exception on the public surface. A write already accepted still completes.
        private static TResult Canceled<TResult>(TResult result, CancellationToken token) where TResult : Result<DataCode> {
            if (result.Code == DataCode.Canceled) token.ThrowIfCancellationRequested();
            return result;
        }
        /// <summary>Loads, changes and saves one object: <c>await DataSdk.UpdateAsync(DataKeys.Progress, p => p.Level++);</c>
        /// If another save of the same key finishes first, the change runs again on the newer data, so it must only touch the object it gets.</summary>
        public static async UniTask<Result<DataCommit, DataCode>> UpdateAsync<T>(DataKey<T> key, Action<T> change, CancellationToken token = default) where T : class {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (change == null) throw new ArgumentNullException(nameof(change));
            await WaitForBootAsync(token);
            while (true) {
                var read = Load(key);
                if (!read.IsSuccess) return Result<DataCommit, DataCode>.Failure(read.Code, read.Error);
                var model = read.Value;
                change(model);
                var saved = await SaveAsync(key, model, read.Version, token);
                if (saved.Code != DataCode.StaleLocal) return saved;
            }
        }
        /// <summary>Completes when every save accepted so far is on disk. Canceling stops only the wait.</summary>
        public static async UniTask<Result<DataCode>> FlushAsync(CancellationToken token = default) {
            await WaitForBootAsync(token);
            var store = Active;
            if (store == null) return NotReady(null, nameof(FlushAsync));
            return await store.FlushAsync().AsUniTask().AttachExternalCancellation(token);
        }
        /// <summary>Raised on the main thread after a saved object changed on this device: a save, reset, import or cloud download.
        /// Once per changed key. Read the data with <see cref="Load{T}"/>.</summary>
        public static event Action<DataChange> Changed;
        internal static void Raise(SaveSetStore store, DataChange change) {
            if (Changed is not { } handlers) return;
            foreach (Action<DataChange> handler in handlers.GetInvocationList()) {
                // A handler may close the save; nobody is told about a save that is no longer open.
                if (!StillActive(store)) return;
                try { handler(change); } catch (Exception error) { UnityEngine.Debug.LogException(error); }
            }
        }
        public static CommittedSnapshot ReadCommittedBytes(DataKey key, LocalVersion expected) =>
            Active?.Snapshot(key, expected) ?? new CommittedSnapshot(NotReady(key, nameof(ReadCommittedBytes)), null);

        // Returns an immutable detached view of the current whole-save-set part.
        // The owner lease is the lifetime fence; this overload intentionally has no write path.
        public static CommittedSnapshot ReadCommittedBytes(DataKey key) {
            using var lease = AcquireOwnerLease();
            return lease?.Read(key) ?? new CommittedSnapshot(NotReady(key, nameof(ReadCommittedBytes)), null);
        }
        public static Result<byte[], DataCode> EncodeSnapshot<T>(DataKey<T> key, T snapshot) where T : class =>
            Active?.ConvertModel(key, () => key.Encode(snapshot), nameof(EncodeSnapshot)) ?? NotReady<byte[]>(key, nameof(EncodeSnapshot));
        public static Result<T, DataCode> DecodeSnapshot<T>(DataKey<T> key, int schema, byte[] bytes) where T : class =>
            Active?.ConvertModel(key, () => (T)key.Decode(schema, bytes), nameof(DecodeSnapshot)) ?? NotReady<T>(key, nameof(DecodeSnapshot));
        public static async UniTask<Result<DataCommit, DataCode>> ImportAsync(DataKey key, int schema, byte[] bytes, LocalVersion expected, string cause, CancellationToken token = default) {
            await WaitForBootAsync(token);
            var store = Active;
            if (store == null) return NotReady<DataCommit>(key, nameof(ImportAsync));
            return Canceled(await store.Owner.Wait(store.ImportPart(key, schema, bytes, expected, cause, token)), token);
        }
        public static async UniTask<Result<MetadataVersion, DataCode>> UpdateMetadataAsync(DataKey key, string metadataNamespace, byte[] bytes, MetadataVersion expected, CancellationToken token = default) {
            await WaitForBootAsync(token);
            var store = Active;
            if (store == null) return NotReady<MetadataVersion>(key, nameof(UpdateMetadataAsync));
            return Canceled(await store.Owner.Wait(store.UpdateReceiptAsync(key, metadataNamespace, bytes, expected, () => StillActive(store), token)), token);
        }
        public static async UniTask<Result<DataCommit, DataCode>> ResetAsync(DataKey key, LocalVersion expected, CancellationToken token = default) {
            await WaitForBootAsync(token);
            var store = Active;
            if (store == null) return NotReady<DataCommit>(key, nameof(ResetAsync));
            return Canceled(await store.Owner.Wait(store.ResetAsync(key, expected, token)), token);
        }
        private static Result<DataCode> NotReady(DataKey key, string operation) =>
            DataResults.Of(DataCode.NotReady, DataPhase.Catalog, key?.Id ?? default, operation: operation);
        private static Result<T, DataCode> NotReady<T>(DataKey key, string operation) =>
            DataResults.With<T>(DataCode.NotReady, DataPhase.Catalog, key?.Id ?? default, operation: operation);
        // Apart from ResetSession, which tests also call to restart Data while their subscriptions stay.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ClearSubscribers() => Changed = null;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetSession() {
            // Cancellation and detach callbacks run on the dying owner. They may
            // not recursively publish a subsystem reset or surrender their frame.
            if (destroying) throw new InvalidOperationException("Finish Data owner destruction before resetting.");
            // No replacement profile is admitted until the previous fence, including
            // its original failure result, can be consumed by OpenAsync.
            if (FinishDestroyed()) Revoke();
            priorFence = gate?.Owner.Released == true ? gate : null;
            ending = false;
            open = null;
            previousStore = null;
            DataCatalog.Clear();
        }
    }

    internal sealed partial class SaveSetStore {
        internal CommittedSnapshot SnapshotCurrent(DataKey key) {
            Check();
            if (!catalog.Has(key)) return new CommittedSnapshot(DataResults.Of(DataCode.InvalidKey, DataPhase.Catalog, key?.Id ?? default, operation: "ReadCommittedBytes"), null);
            return new CommittedSnapshot(live.Parts[key.Id], versions[key.Id], live.Version, LocalReceiptBook.Read(live.Book).For(key.Id));
        }

        internal CommittedSnapshot Snapshot(DataKey key, LocalVersion expected) {
            Check();
            if (!catalog.Has(key)) return new CommittedSnapshot(DataResults.Of(DataCode.InvalidKey, DataPhase.Catalog, operation: "ReadCommittedBytes"), null);
            if (versions[key.Id] != expected) return new CommittedSnapshot(DataResults.Of(DataCode.StaleLocal, DataPhase.Version, key.Id, operation: "ReadCommittedBytes"), null);
            return new CommittedSnapshot(live.Parts[key.Id], expected, live.Version, LocalReceiptBook.Read(live.Book).For(key.Id));
        }
        internal Result<T, DataCode> ConvertModel<T>(DataKey key, Func<T> convert, [CallerMemberName] string operation = null) {
            Check();
            if (!catalog.Has(key)) return DataResults.With<T>(DataCode.InvalidKey, DataPhase.Catalog, operation: operation);
            try {
                var model = convert();
                return DataSdk.StillActive(this) ? DataResults.With(DataCode.Success, DataPhase.Decode, key.Id, model, operation: operation) :
                    DataResults.With<T>(DataCode.ExternalChange, DataPhase.Decode, key.Id, operation: operation);
            } catch (Exception e) { return DataResults.With<T>(e is DataSchemaException ? DataCode.UnsupportedSchema :
                e is MigrationException ? DataCode.MigrationFailed : DataCode.InvalidModel, DataPhase.Decode, key.Id, error: e, operation: operation); }
        }
        internal Task<Result<DataCommit, DataCode>> ImportPart(DataKey key, int schema, byte[] bytes, LocalVersion expected,
            string cause, CancellationToken token) =>
            Submit(key, expected, () => catalog.Capture(key, key.Decode(schema, bytes)), cause ?? "Import", token, "ImportAsync");
    }
}