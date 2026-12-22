using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace RiseOn.Data {
    public static partial class DataSdk {
        public static DataBootStep Boot { get; } = new();
        // The legacy Editor and Debug clients must never acquire a per-key runtime store.
        internal static DataStore Store => null;
        private static Func<(string directory, SaveSetCodec codec, SaveSetCatalog catalog)> open;
        private static Func<string> previousStore;
        private static bool busy, revoked, stopRequested;
        private static SaveSetBoot gate;
        private static object registration;
        private static bool OwnsRoster => !revoked && DataCatalog.Owns(registration);
        private static bool CurrentSession(SaveSetBoot host) => host != null && gate == host && host.OnOwner && OwnsRoster;
        private static SaveSetCodec codec;
        private static Task<DataResult> drain;
        private static bool ending, destroying;
        private static SaveSetBoot priorFence;
        private static bool PriorLifecycle => gate != null && ReferenceEquals(priorFence, gate)
            && gate.Owner.OriginalThread && !gate.Owner.Recovering && gate.Owner.Released;
        private static DataResult ObservePrior() => gate.Owner.Settled && drain?.Status == TaskStatus.RanToCompletion
            ? drain.GetAwaiter().GetResult()
            : new DataResult(DataCode.ExternalChange, DataPhase.Flush, detail: "Prior retirement pending.");
        internal static SaveSetOwner SessionOwner => gate?.Owner;

        public static DataOwnerLease AcquireOwnerLease() {
            var store = Active;
            var owner = SessionOwner;
            return store == null || owner == null ? null : new DataOwnerLease(store, owner);
        }

        // No Auth callbacks here. A pause only seals already admitted local edits.
        internal static DataResult PauseOwned(int milliseconds) {
            if (milliseconds < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
            if (PriorLifecycle) return ObservePrior();
            if (gate != null && !gate.OnOwner) throw new InvalidOperationException("Pause Data on its owning context.");
            if (ending || gate?.Store == null) return new DataResult(DataCode.Success, DataPhase.Flush);
            return gate.Pause(milliseconds);
        }
        // Retire while the original context is still valid. Never start a new boot
        // from late game callbacks before the next SubsystemRegistration.
        internal static DataResult RetireOwned(int milliseconds) {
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
                return new DataResult(DataCode.ExternalChange, DataPhase.Flush, detail: "Retirement incomplete. Preserve owner and retry.");
            return RetireAsync().GetAwaiter().GetResult();
        }
        // The awaited stage is published only after it has returned to its caller.
        // Do not surrender a profile factory, an ordinary close or an active user callback.
        private static Task<DataResult> startup;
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
        private static async Task<DataResult> CloseInterrupted(SaveSetBoot host, Task completed, SaveSetCodec local) {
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
        private static DataResult Fail(DataCode code, string reason) => new DataResult(code, DataPhase.Catalog, detail: reason);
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
        private static Task<DataResult> DrainAsync(SaveSetBoot host, SaveSetCodec local) =>
            FinishDrainAsync(host.Owner, host.CloseAsync(), local);
        private static async Task<DataResult> FinishDrainAsync(SaveSetOwner loop, Task<DataResult> fence, SaveSetCodec local) {
            var result = await loop.Wait(fence);
            local.Dispose();
            return result;
        }
        private static async Task<DataResult> RetireAsync() {
            if (gate == null) return new DataResult(DataCode.Success, DataPhase.Flush);
            revoked = true;
            var result = await gate.Owner.Wait(drain ?? DrainAsync(gate, codec));
            codec = null;
            gate = null; drain = null; priorFence = null;
            return result;
        }
        internal static async Task<DataResult> CloseSetAsync() {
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
        internal static async Task<DataResult> OpenAsync(CancellationToken token) {
            if (ending) return Fail(DataCode.ExternalChange, "Data is exiting.");
            if (gate?.Owner.Released == true && (!gate.Owner.OriginalThread || gate.Owner.Recovering || (busy && !PriorLifecycle)))
                return Fail(DataCode.ExternalChange, "The original thread must finish the sealed retirement.");
            if (!FinishDestroyed()) return Fail(DataCode.ExternalChange, "Prior retirement pending. No new profile opened.");
            if (!CanRetire) return Fail(DataCode.ExternalChange, "Retire Data on its owning context before changing context.");
            if (busy) return Fail(DataCode.ExternalChange, "Data boot is busy.");
            if (open == null) return Fail(DataCode.NotInitialized, "No save-set profile was registered.");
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
                return new DataResult(DataCode.NotInitialized, DataPhase.Catalog, error:e, detail:"Could not initialize save-set profile.");
            } finally { End(); }
        }
        public static LocalRead<T> Load<T>(DataKey<T> key) where T : class {
            var store = Active;
            if (store == null) return new LocalRead<T>(NotReady(key), default, default, default);
            var result = store.Load(key);
            return StillActive(store) ? result : new LocalRead<T>(NotReady(key), default, default, default);
        }
        internal static bool StillActive(SaveSetStore store) =>
            !busy && !revoked && gate?.Store == store && store == Active;
        // A committed write remains a durable fact even if its host was retired while
        // publication was queued. Its version belongs only to that original store.
        private static async Task<DataResult<DataCommit>> Receipt(SaveSetStore store, Task<DataResult<DataCommit>> write) {
            var result = await store.Owner.Wait(write);
            if (result.Code != DataCode.CommittedLocal || StillActive(store)) return result;
            return new DataResult<DataCommit>(result.Code, result.Phase, result.Slot, result.Value,
                detail: "Committed locally for the prior session. Reload before using the current profile.");
        }
        public static Task<DataResult<DataCommit>> SaveAsync<T>(DataKey<T> key, T snapshot, LocalVersion expected, CancellationToken token = default) where T : class {
            var store = Active;
            return store == null ? NotReadyTask<DataCommit>(key) : Receipt(store, store.SaveAsync(key, snapshot, expected, token));
        }
        /// <summary>Loads, changes and saves one object: <c>await DataSdk.UpdateAsync(DataKeys.Progress, p => p.Level++);</c>
        /// If another save of the same key finishes first, the change runs again on the newer data, so it must only touch the object it gets.</summary>
        public static async UniTask<DataResult<DataCommit>> UpdateAsync<T>(DataKey<T> key, Action<T> change, CancellationToken token = default) where T : class {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (change == null) throw new ArgumentNullException(nameof(change));
            while (true) {
                var read = Load(key);
                if (!read.IsSuccess) return new DataResult<DataCommit>(read.Code, read.Phase, read.Slot, error: read.Error, detail: read.Detail);
                var model = read.Value;
                change(model);
                var saved = await SaveAsync(key, model, read.Version, token);
                if (saved.Code != DataCode.StaleLocal) return saved;
            }
        }
        public static Task<DataResult> FlushAsync(CancellationToken token = default) {
            if (token.IsCancellationRequested) return Task.FromResult(Fail(DataCode.Canceled, "Flush waiter canceled."));
            return Active?.FlushAsync() ?? Task.FromResult(NotReady(null));
        }
        public static IDisposable ObserveChanges(IEnumerable<DataKey> keys, Action<DataChange> observer) {
            var store = Active ?? throw new InvalidOperationException("Boot Data before observing changes.");
            return store.ObserveChanges(keys, observer, StillActive);
        }
        public static CommittedSnapshot ReadCommittedBytes(DataKey key, LocalVersion expected) =>
            Active?.Snapshot(key, expected) ?? new CommittedSnapshot(NotReady(key), null);

        // Returns an immutable detached view of the current whole-save-set part.
        // The owner lease is the lifetime fence; this overload intentionally has no write path.
        public static CommittedSnapshot ReadCommittedBytes(DataKey key) {
            using var lease = AcquireOwnerLease();
            return lease?.Read(key) ?? new CommittedSnapshot(NotReady(key), null);
        }
        public static DataResult<byte[]> EncodeSnapshot<T>(DataKey<T> key, T snapshot) where T : class =>
            Active?.ConvertModel(key, () => key.Encode(snapshot)) ?? new DataResult<byte[]>(DataCode.NotInitialized, DataPhase.Catalog, key?.Id ?? default);
        public static DataResult<T> DecodeSnapshot<T>(DataKey<T> key, int schema, byte[] bytes) where T : class =>
            Active?.ConvertModel(key, () => (T)key.Decode(schema, bytes)) ?? new DataResult<T>(DataCode.NotInitialized, DataPhase.Catalog, key?.Id ?? default);
        public static Task<DataResult<DataCommit>> ImportAsync(DataKey key, int schema, byte[] bytes, LocalVersion expected, string cause, CancellationToken token = default) {
            var store = Active;
            return store == null ? NotReadyTask<DataCommit>(key) : Receipt(store, store.ImportPart(key, schema, bytes, expected, cause, token));
        }
        public static Task<DataResult<MetadataVersion>> UpdateMetadataAsync(DataKey key, string metadataNamespace, byte[] bytes, MetadataVersion expected, CancellationToken token = default) {
            var store = Active;
            return store == null ? NotReadyTask<MetadataVersion>(key) :
                store.UpdateReceiptAsync(key, metadataNamespace, bytes, expected, () => StillActive(store), token);
        }
        public static Task<DataResult<DataCommit>> ResetAsync(DataKey key, LocalVersion expected, CancellationToken token = default) {
            var store = Active;
            return store == null ? NotReadyTask<DataCommit>(key) : Receipt(store, store.ResetAsync(key, expected, token));
        }
        private static DataResult NotReady(DataKey key) => new DataResult(DataCode.NotInitialized, DataPhase.Catalog, key?.Id ?? default);
        private static Task<DataResult<T>> NotReadyTask<T>(DataKey key) => Task.FromResult(new DataResult<T>(DataCode.NotInitialized, DataPhase.Catalog, key?.Id ?? default));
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
            if (!catalog.Has(key)) return new CommittedSnapshot(new DataResult(DataCode.InvalidKey, DataPhase.Catalog, key?.Id ?? default), null);
            return new CommittedSnapshot(live.Parts[key.Id], versions[key.Id], live.Version, LocalReceiptBook.Read(live.Book).For(key.Id));
        }

        internal CommittedSnapshot Snapshot(DataKey key, LocalVersion expected) {
            Check();
            if (!catalog.Has(key)) return new CommittedSnapshot(new DataResult(DataCode.InvalidKey, DataPhase.Catalog), null);
            if (versions[key.Id] != expected) return new CommittedSnapshot(new DataResult(DataCode.StaleLocal, DataPhase.Version, key.Id), null);
            return new CommittedSnapshot(live.Parts[key.Id], expected, live.Version, LocalReceiptBook.Read(live.Book).For(key.Id));
        }
        internal DataResult<T> ConvertModel<T>(DataKey key, Func<T> convert) {
            Check();
            if (!catalog.Has(key)) return new DataResult<T>(DataCode.InvalidKey, DataPhase.Catalog);
            try {
                var model = convert();
                return DataSdk.StillActive(this) ? new DataResult<T>(DataCode.Success, DataPhase.Decode, key.Id, model) :
                    new DataResult<T>(DataCode.ExternalChange, DataPhase.Decode, key.Id);
            } catch (Exception e) { return new DataResult<T>(e is DataSchemaException ? DataCode.UnsupportedSchema :
                e is MigrationException ? DataCode.MigrationFailed : DataCode.InvalidModel, DataPhase.Decode, key.Id, error:e); }
        }
        internal Task<DataResult<DataCommit>> ImportPart(DataKey key, int schema, byte[] bytes, LocalVersion expected,
            string cause, CancellationToken token) =>
            Submit(key, expected, () => catalog.Capture(key, key.Decode(schema, bytes)), cause ?? "Import", token);
    }
}