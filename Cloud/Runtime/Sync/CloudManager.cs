using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Auth;
using UnityEngine;
namespace RiseOn.Data.Cloud {
    internal sealed class CloudManager : IDisposable {
        private sealed class Slot {
            internal CloudBinding binding;
            internal bool busy, deferred, safe = true, scheduled, dispatched;
            internal double first, last;
            internal long epoch;
            internal string identity;
            internal CancellationTokenSource operation;
            internal DataCloudChange change;
            internal DateTime? savedUtc;
            internal Guid savedCheckpoint;
            internal RemoteRead candidates;
            internal DataCloudPhase phase;
            internal readonly SemaphoreSlim metadataGate = new(1, 1);
        }
        private readonly Dictionary<Guid, Slot> slots;
        private readonly List<Subscription> observers = new();
        private readonly ICloudPlatform platform;
        private readonly DataCloudSettings settings;
        private readonly Func<DataCloudConflict, CancellationToken, Task<DataCloudChoice>> choose;
        private IDisposable localSubscription, authSubscription;
        private long generation, version;
        private bool disposed, replaying;
        private readonly CancellationTokenSource lifetime = new();
        internal CloudManager(IEnumerable<CloudBinding> bindings, ICloudPlatform platform, DataCloudSettings settings, Func<DataCloudConflict, CancellationToken, Task<DataCloudChoice>> choose) {
            this.platform = platform; this.settings = settings; this.choose = choose;
            slots = bindings.ToDictionary(value => value.Key.Id, value => new Slot { binding = value });
            platform.Invalidated += Invalidate;
        }
        internal void Start() {
            replaying = true;
            localSubscription = DataSdk.ObserveChanges(slots.Values.Select(value => value.binding.Key), Changed);
            replaying = false;
            authSubscription = AuthSdk.ObserveState(state => {
                if (generation != state.Generation || state.Status is not AuthStatus.SignedIn) { generation = state.Generation; Invalidate(); }
            });
        }
        internal IReadOnlyList<DataCloudChange> State => slots.Values.Select(value => value.change).Where(value => value != null).ToArray();
        internal IDisposable Observe(Action<DataCloudChange> callback) {
            var item = new Subscription(callback, observers); observers.Add(item);
            foreach (var slot in slots.Values) if (slot.change != null) item.Deliver(slot.change);
            return item;
        }
        private void Changed(DataChange value) {
            if (disposed || !slots.TryGetValue(value.Slot, out var slot)) return;
            slot.binding.version = value.Version;
            if (!replaying && value.Code is not DataCode.Missing && value.Cause is not "Data.Cloud.Import") {
                slot.savedUtc = DateTime.UtcNow; slot.savedCheckpoint = value.Checkpoint;
                var auth = AuthSdk.State;
                var owner = auth.Status is AuthStatus.SignedIn ? auth.Platform + ":" + auth.Self.Id : null;
                _ = RecordCommit(this, slot, value.Checkpoint, slot.savedUtc.Value, owner);
            }
            try {
                var snapshot = Read(slot); var book = CloudBook.Read(snapshot);
                if (book.Dirty(snapshot) && value.Cause is not "Data.Cloud.Import") Schedule(slot);
                Publish(slot, slot.change?.Result ?? Result(slot, DataCloudCode.NeedsSafeSync, DataCloudPhase.Boot));
            } catch (Exception error) { PublishFailure(slot, error, DataCloudPhase.Read); }

            static async Task RecordCommit(CloudManager context, Slot slot, Guid checkpoint, DateTime time, string owner) {
                try {
                    await context.Metadata(slot, book => {
                        if (Read(slot).Checkpoint != checkpoint || book.localCheckpoint == checkpoint.ToString("N")) return;
                        if (book.owner == null && owner != null) book.owner = owner;
                        book.localCheckpoint = checkpoint.ToString("N"); book.localCommit = Guid.NewGuid().ToString("N"); book.savedUtc = time; book.device = SystemInfo.deviceName;
                    });
                } catch (Exception error) { if (!context.disposed) context.PublishFailure(slot, error, DataCloudPhase.Pending); }
            }
        }
        internal void Invalidate() {
            foreach (var slot in slots.Values) { slot.safe = true; ++slot.epoch; slot.operation?.Cancel(); Publish(slot, Result(slot, DataCloudCode.NeedsSafeSync, DataCloudPhase.Identity)); }
        }
        internal Task<SyncResult> SyncAsync(CancellationToken token) {
            return Wait(this, token);
            static async Task<SyncResult> Wait(CloudManager context, CancellationToken token) {
                var canceled = new TaskCompletionSource<bool>();
                using var registration = token.Register(() => canceled.TrySetResult(true));
                var operation = Sync(context, token);
                if (await Task.WhenAny(operation, canceled.Task) == operation) return await operation;
                return new SyncResult(context.slots.Values.Select(slot => context.Result(slot, slot.dispatched ? DataCloudCode.UnknownOutcome : DataCloudCode.Canceled, slot.dispatched ? DataCloudPhase.Dispatch : DataCloudPhase.Read)));
            }
            static async Task<SyncResult> Sync(CloudManager context, CancellationToken token) {
                var outcomes = new List<DataCloudResult>();
                foreach (var slot in context.slots.Values) outcomes.Add(await context.Run(slot, true, token));
                return new SyncResult(outcomes);
            }
        }
        private async Task<DataCloudResult> Run(Slot slot, bool safeSync, CancellationToken token) {
            if (slot.busy) return Result(slot, DataCloudCode.Busy, DataCloudPhase.Read);
            // Defer suppresses automatic work, not a new player-requested safe sync.
            // Keep the latch until a fresh, guarded reconciliation succeeds.
            if (slot.deferred && !safeSync) return Finish(slot, Result(slot, DataCloudCode.ConflictPending, DataCloudPhase.Choose));
            if (!safeSync && slot.safe) return Finish(slot, Result(slot, DataCloudCode.NeedsSafeSync, DataCloudPhase.Preflight));
            slot.busy = true; slot.dispatched = false; slot.scheduled = false;
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            slot.operation = operation;
            var callerToken = token; token = operation.Token;
            var phase = DataCloudPhase.Identity; slot.phase = phase;
            try {
                Check(token);
                var auth = AuthSdk.State;
                if (auth.Status is not AuthStatus.SignedIn) return Finish(slot, Result(slot, DataCloudCode.NotAuthenticated, phase));
                var stamp = auth.Generation; var epoch = slot.epoch; var owner = auth.Platform + ":" + auth.Self.Id;
                var identity = await platform.IdentityAsync();
                await Guard(slot, stamp, epoch, identity, token);
                var local = Read(slot); var book = CloudBook.Read(local);
                if (local.Bytes != null && !book.OwnedBy(owner, identity)) return Finish(slot, Result(slot, DataCloudCode.OwnerMismatch, phase));
                if (local.Bytes == null && !book.OwnedBy(owner, identity)) book = new CloudBook();
                phase = slot.phase = DataCloudPhase.Read;
                var remote = await platform.ReadAsync(Filename(slot));
                slot.candidates = remote;
                await Guard(slot, stamp, epoch, identity, token);
                foreach (var copy in remote.copies) {
                    try {
                        if (copy.bytes == null || copy.bytes.Length > slot.binding.Budget) throw new FormatException("Remote envelope exceeds this key's byte budget.");
                        copy.envelope = CloudEnvelope.Decode(copy.bytes, slot.binding.Key.Id);
                        copy.issue = copy.envelope.owner != owner ? "OwnerMismatch" : slot.binding.Validate(copy.envelope.schema, copy.envelope.payload);
                    } catch (Exception error) { copy.issue = error.Message; }
                }
                if (remote.copies.Any(copy => copy.envelope != null && copy.envelope.owner != owner)) return Finish(slot, Result(slot, DataCloudCode.OwnerMismatch, DataCloudPhase.Identity));
                if (!safeSync) {
                    if (remote.nativeConflict || remote.copies.Count > 1 || remote.copies.Any(value => value.issue != null) || !MatchesBaseline(remote, book)) {
                        slot.safe = true; return Finish(slot, Result(slot, DataCloudCode.NeedsSafeSync, DataCloudPhase.Preflight));
                    }
                    if (!book.Dirty(local)) return Finish(slot, Result(slot, DataCloudCode.Ready, DataCloudPhase.Preflight));
                    phase = slot.phase = DataCloudPhase.Dispatch;
                    return Finish(slot, await Upload(slot, remote, local, book, owner, identity, stamp, epoch, token));
                }
                var recovered = remote.copies.FirstOrDefault(value => value.issue == null && value.envelope.commit == book.pendingCommit && value.envelope.digest == book.pendingDigest);
                if (remote.copies.Count is 1 && !remote.nativeConflict && recovered != null) {
                    phase = slot.phase = DataCloudPhase.Receipt;
                    await Receipt(slot, recovered.envelope, book.pendingCheckpoint, owner, identity);
                    book = CloudBook.Read(Read(slot));
                }
                phase = slot.phase = DataCloudPhase.Choose;
                var selected = DataCloudChoice.Defer;
                var needsView = false;
                if (remote.copies.Count is 0) {
                    if (!remote.confirmedMissing) return Finish(slot, Result(slot, DataCloudCode.Unavailable, DataCloudPhase.Read, "Remote absence has no authoritative provenance."));
                    if (local.Bytes == null) {
                        await Metadata(slot, value => {
                            if (Read(slot).Bytes != null) throw new CloudFault(DataCloudCode.StaleLocal, "Local data appeared while binding the empty slot.");
                            value.owner = owner; value.identity = identity;
                        });
                        await Guard(slot, stamp, epoch, identity, token);
                        slot.safe = false; slot.identity = identity; return Finish(slot, Result(slot, DataCloudCode.Ready, phase));
                    }
                    selected = DataCloudChoice.KeepLocal;
                } else if (remote.copies.Count is 1 && !remote.nativeConflict && remote.copies[0].issue == null) {
                    var cloud = remote.copies[0].envelope;
                    if (local.Bytes == null || cloud.digest == local.Digest) selected = DataCloudChoice.UseCloud(0);
                    else if (book.baseline != null && cloud.commit == book.baseline) {
                        if (!book.Dirty(local)) { slot.safe = false; slot.identity = identity; return Finish(slot, Result(slot, DataCloudCode.Ready, phase)); }
                        selected = DataCloudChoice.KeepLocal;
                    }
                    else if (book.baseline != null && !book.Dirty(local) && cloud.parent == book.baseline) selected = DataCloudChoice.UseCloud(0);
                    else needsView = true;
                } else needsView = true;
                if (needsView) {
                    var copies = remote.copies.Select(value => new DataCloudCopy(value.savedUtc ?? value.envelope?.savedUtc, value.device ?? value.envelope?.device, value.issue == null, value.issue)).ToArray();
                    var view = new DataCloudConflict(slot.binding.Key.Name, new DataCloudCopy(book.savedUtc ?? slot.savedUtc, book.device ?? (slot.savedUtc.HasValue ? SystemInfo.deviceName : null), local.Bytes != null), copies);
                    try { selected = await choose(view, token); Check(token); }
                    catch (CloudFault error) when (error.code is DataCloudCode.StaleContext or DataCloudCode.UnknownOutcome or DataCloudCode.OwnerMismatch) { throw; }
                    catch (OperationCanceledException) when (!callerToken.IsCancellationRequested) { throw; }
                    catch (Exception error) { slot.deferred = true; return Finish(slot, Result(slot, DataCloudCode.ViewError, phase, error.Message)); }
                    if (selected.Selection is DataCloudSelection.Defer) { slot.deferred = true; return Finish(slot, Result(slot, DataCloudCode.ConflictPending, phase)); }
                }
                await Guard(slot, stamp, epoch, identity, token);
                // UI owns no native handles. Refetch after a decision and reject a changed candidate set.
                if (needsView) {
                    var fresh = await platform.ReadAsync(Filename(slot));
                    if (fresh.context != remote.context) throw new CloudFault(DataCloudCode.StaleContext, "Cloud versions changed while choosing.");
                    await Guard(slot, stamp, epoch, identity, token);
                }
                if (Read(slot).Version != local.Version) throw new CloudFault(DataCloudCode.StaleLocal, "Local data changed during reconciliation.");
                if (selected.Selection is DataCloudSelection.UseCloud) {
                    if (selected.Candidate < 0 || selected.Candidate >= remote.copies.Count || remote.copies[selected.Candidate].issue != null) throw new CloudFault(DataCloudCode.InvalidCandidate, "The chosen cloud copy is unavailable.");
                    var cloud = remote.copies[selected.Candidate].envelope;
                    phase = slot.phase = DataCloudPhase.Import;
                    if (local.Digest != cloud.digest || local.Bytes == null) {
                        var imported = await DataSdk.ImportAsync(slot.binding.Key, cloud.schema, cloud.payload, local.Version, "Data.Cloud.Import", token);
                        if (!imported.IsSuccess) throw LocalFault(imported);
                        await Guard(slot, stamp, epoch, identity, token);
                        local = Read(slot);
                        if (local.Version != imported.Value.Version) throw new CloudFault(DataCloudCode.StaleLocal, "A newer commit followed the cloud import.");
                    }
                    phase = slot.phase = DataCloudPhase.Receipt;
                    await Receipt(slot, cloud, local.Checkpoint.ToString("N"), owner, identity);
                    book = CloudBook.Read(Read(slot));
                    if (remote.nativeConflict || remote.copies.Count > 1) {
                        // Resolving native versions remains a remote write, even when the local bytes came from cloud.
                        phase = slot.phase = DataCloudPhase.Dispatch;
                        var resolved = await Upload(slot, remote, local, book, owner, identity, stamp, epoch, token);
                        slot.safe = !resolved.Succeeded; slot.identity = identity; return Finish(slot, resolved);
                    }
                    slot.safe = false; slot.identity = identity;
                    return Finish(slot, Result(slot, DataCloudCode.Ready, phase));
                }
                if (selected.Selection is not DataCloudSelection.KeepLocal || local.Bytes == null) throw new CloudFault(DataCloudCode.InvalidCandidate, "No local copy is available.");
                phase = slot.phase = DataCloudPhase.Dispatch;
                var uploaded = await Upload(slot, remote, local, book, owner, identity, stamp, epoch, token);
                slot.safe = !uploaded.Succeeded; slot.identity = identity;
                return Finish(slot, uploaded);
            } catch (Exception error) {
                if (error is not CloudFault { code: DataCloudCode.Offline }) slot.safe = true;
                if (error is OperationCanceledException && !callerToken.IsCancellationRequested && !disposed) error = new CloudFault(slot.dispatched ? DataCloudCode.UnknownOutcome : DataCloudCode.StaleContext, "The cloud operation was invalidated.", dispatched: slot.dispatched);
                var result = Failure(slot, error, slot.phase);
                return Finish(slot, result);
            } finally {
                slot.operation = null; slot.busy = false;
                if (!slot.safe && !slot.deferred && !disposed) {
                    try { var snapshot = Read(slot); if (CloudBook.Read(snapshot).Dirty(snapshot) && slot.change?.Result.Succeeded is true) Schedule(slot); }
                    catch (Exception error) { PublishFailure(slot, error, DataCloudPhase.Read); }
                }
            }
            static bool MatchesBaseline(RemoteRead remote, CloudBook book) { return remote.confirmedMissing && book.baseline == null || remote.copies.Count is 1 && remote.copies[0].envelope?.commit == book.baseline && remote.copies[0].envelope?.digest == book.baselineDigest; }
        }
        private async Task<DataCloudResult> Upload(Slot slot, RemoteRead remote, CommittedSnapshot local, CloudBook book, string owner, string identity, long stamp, long epoch, CancellationToken token) {
            if (!remote.confirmedMissing && remote.copies.Count is 0) throw new CloudFault(DataCloudCode.Unavailable, "Cannot create from an unconfirmed cache miss.");
            // Always preflight the current set immediately before persisting pending and dispatching.
            slot.phase = DataCloudPhase.Preflight;
            var fresh = await platform.ReadAsync(Filename(slot));
            if (fresh.context != remote.context) throw new CloudFault(DataCloudCode.StaleContext, "Remote preflight changed.");
            await Guard(slot, stamp, epoch, identity, token);
            var current = Read(slot);
            if (current.Version != local.Version) throw new CloudFault(DataCloudCode.StaleLocal, "A newer local commit must be reconciled first.");
            var checkpoint = local.Checkpoint.ToString("N");
            var envelope = new CloudEnvelope { slot = slot.binding.Key.Id, schema = local.Schema, payload = local.Bytes, digest = local.Digest, owner = owner,
                commit = book.localCheckpoint == checkpoint && book.localCommit != null ? book.localCommit : Guid.NewGuid().ToString("N"), parent = book.baseline,
                discarded = remote.copies.Select(value => value.envelope?.commit).Where(value => value != null).Distinct().ToArray(),
                savedUtc = slot.savedCheckpoint == local.Checkpoint ? slot.savedUtc : book.savedUtc, device = SystemInfo.deviceName };
            var bytes = envelope.Encode();
            if (bytes.Length > slot.binding.Budget) throw new CloudFault(DataCloudCode.TooLarge, $"Remote envelope uses {bytes.Length} bytes; budget is {slot.binding.Budget}.");
            slot.phase = DataCloudPhase.Pending;
            await Metadata(slot, value => { value.owner = owner; value.identity = identity; value.pendingCommit = envelope.commit; value.pendingDigest = envelope.digest; value.pendingCheckpoint = checkpoint; value.localCheckpoint = checkpoint; value.localCommit = envelope.commit; value.savedUtc = envelope.savedUtc; value.device = envelope.device; });
            await Guard(slot, stamp, epoch, identity, token);
            slot.dispatched = true; slot.phase = DataCloudPhase.Dispatch;
            try { await platform.WriteAsync(Filename(slot), bytes, remote.context, owner, identity); }
            catch (CloudFault error) when (!error.dispatched) { slot.dispatched = false; throw; }
            if (token.IsCancellationRequested || disposed || slot.epoch != epoch || AuthSdk.State.Generation != stamp) throw new CloudFault(DataCloudCode.UnknownOutcome, "The dispatched write outlived its session or waiter.", dispatched: true);
            await Guard(slot, stamp, epoch, identity, token);
            slot.dispatched = false;
            slot.phase = DataCloudPhase.Receipt;
            try { await Receipt(slot, envelope, checkpoint, owner, identity); }
            catch (Exception error) { slot.safe = true; return Result(slot, DataCloudCode.ReceiptFailed, DataCloudPhase.Receipt, error.Message, accepted: true); }
            if (disposed || slot.epoch != epoch || AuthSdk.State.Generation != stamp) throw new CloudFault(DataCloudCode.UnknownOutcome, "The session changed while persisting the local receipt.", dispatched: true);
            return Result(slot, DataCloudCode.AcceptedBySdk, DataCloudPhase.Receipt, accepted: true);
        }
        private Task Receipt(Slot slot, CloudEnvelope envelope, string checkpoint, string owner, string identity) {
            return Metadata(slot, value => { value.owner = owner; value.identity = identity; value.baseline = envelope.commit; value.baselineDigest = envelope.digest; value.receiptCheckpoint = checkpoint; value.pendingCommit = value.pendingDigest = value.pendingCheckpoint = null; value.savedUtc = envelope.savedUtc; value.device = envelope.device; });
        }
        private async Task Metadata(Slot slot, Action<CloudBook> mutate) {
            // Commit timestamps and upload receipts share one namespace; capture CAS versions in order.
            await slot.metadataGate.WaitAsync(lifetime.Token);
            try {
                while (true) {
                    if (disposed) throw new OperationCanceledException();
                    var local = Read(slot); var book = CloudBook.Read(local); mutate(book);
                    var result = await DataSdk.UpdateMetadataAsync(slot.binding.Key, CloudBook.Namespace, book.Encode(), local.GetMetadata(CloudBook.Namespace).Version, lifetime.Token);
                    if (result.Code is DataCode.StaleMetadata) continue;
                    if (!result.IsSuccess) throw LocalFault(result);
                    return;
                }
            } finally { slot.metadataGate.Release(); }
        }
        private async Task Guard(Slot slot, long stamp, long epoch, string identity, CancellationToken token) {
            Check(token);
            var valid = await AuthSdk.ValidateSessionAsync(stamp, token);
            if (!valid.Succeeded || disposed || slot.epoch != epoch || AuthSdk.State.Generation != stamp) throw new CloudFault(slot.dispatched ? DataCloudCode.UnknownOutcome : DataCloudCode.StaleContext, "Authentication generation or cloud context changed.", valid.Error?.VendorDomain, valid.Error?.VendorCode, slot.dispatched);
            if (identity == null || await platform.IdentityAsync() != identity) throw new CloudFault(slot.dispatched ? DataCloudCode.UnknownOutcome : DataCloudCode.StaleContext, "Cloud identity changed.", dispatched: slot.dispatched);
            Check(token);
        }
        private void Check(CancellationToken token) { if (disposed || token.IsCancellationRequested) throw new OperationCanceledException(token); }
        private static CommittedSnapshot Read(Slot slot) { var value = slot.binding.Read(); if (!value.IsSuccess) throw LocalFault(value); return value; }
        private static CloudFault LocalFault(DataResult value) { return new(value.Code is DataCode.StaleLocal ? DataCloudCode.StaleLocal : DataCloudCode.LocalError, value.ToString(), "RiseOn.Data", value.Code.ToString()); }
        private static string Filename(Slot slot) { return slot.binding.Key.Id.ToString("N"); }
        private void Schedule(Slot slot) { var now = Time.realtimeSinceStartupAsDouble; if (!slot.scheduled) slot.first = now; slot.last = now; slot.scheduled = true; }
        internal void Tick() {
            if (disposed) return;
            var now = Time.realtimeSinceStartupAsDouble;
            foreach (var slot in slots.Values) if (slot.scheduled && !slot.busy && !slot.safe && !slot.deferred && AuthSdk.State.Status is AuthStatus.SignedIn && (now - slot.last >= settings.debounceSeconds || now - slot.first >= settings.maximumWaitSeconds)) { slot.scheduled = false; _ = Run(slot, false, lifetime.Token); }
        }
        internal async Task LifecycleAsync() {
            var flushed = await DataSdk.FlushAsync(lifetime.Token);
            if (!flushed.IsSuccess) { foreach (var slot in slots.Values) Publish(slot, Result(slot, DataCloudCode.LocalError, DataCloudPhase.Lifecycle, flushed.ToString())); return; }
            foreach (var slot in slots.Values) {
                if (!slot.safe && !slot.deferred && !slot.busy) await Run(slot, false, lifetime.Token);
            }
        }
        internal void Reconnect() { foreach (var slot in slots.Values) if (!slot.safe && !slot.deferred) Schedule(slot); }
        internal async Task ResumeAsync() {
            if (disposed) return;
            try {
                var identity = await platform.IdentityAsync();
                if (slots.Values.Any(slot => !slot.safe && slot.identity != identity)) Invalidate();
            } catch (Exception error) { foreach (var slot in slots.Values) PublishFailure(slot, error, DataCloudPhase.Identity); }
        }
        internal IEnumerable<(string Label, string Snapshot)> DescribeCopies() {
            foreach (var slot in slots.Values) {
                if (slot.candidates == null) continue;
                for (var i = 0; i < slot.candidates.copies.Count; i++) {
                    var copy = slot.candidates.copies[i];
                    yield return (slot.binding.Key.Name + " / cloud " + (i + 1), copy.issue ?? (copy.envelope == null ? "Not decoded" : slot.binding.Describe(copy.envelope.schema, copy.envelope.payload)));
                }
            }
        }
        private DataCloudResult Result(Slot slot, DataCloudCode code, DataCloudPhase phase, string detail = null, bool accepted = false) { return new(slot.binding.Key.Id, code, phase, detail, platform.Name, accepted: accepted); }
        private DataCloudResult Failure(Slot slot, Exception error, DataCloudPhase phase) {
            if (error is CloudFault fault) return new(slot.binding.Key.Id, slot.dispatched && fault.dispatched ? DataCloudCode.UnknownOutcome : fault.code, phase, fault.Message, platform.Name, fault.domain, fault.nativeCode);
            return Result(slot, slot.dispatched ? DataCloudCode.UnknownOutcome : error is OperationCanceledException ? DataCloudCode.Canceled : DataCloudCode.Configuration, phase, error.Message);
        }
        private void PublishFailure(Slot slot, Exception error, DataCloudPhase phase) { slot.safe = true; Publish(slot, Failure(slot, error, phase)); }
        private DataCloudResult Finish(Slot slot, DataCloudResult result) { if (result.Succeeded) slot.deferred = false; Publish(slot, result); return result; }
        private void Publish(Slot slot, DataCloudResult result) {
            var dirty = slot.change?.Dirty ?? false;
            try { var local = Read(slot); dirty = CloudBook.Read(local).Dirty(local); }
            catch (Exception error) { if (result.Code is not DataCloudCode.ReceiptFailed and not DataCloudCode.UnknownOutcome) result = Result(slot, DataCloudCode.LocalError, DataCloudPhase.Read, error.Message); dirty = true; slot.safe = true; }
            slot.change = new(slot.binding.Key.Id, dirty, slot.safe, slot.deferred, result, ++version);
            foreach (var observer in observers.ToArray()) observer.Deliver(slot.change);
        }
        public void Dispose() {
            if (disposed) return;
            disposed = true; lifetime.Cancel(); localSubscription?.Dispose(); authSubscription?.Dispose(); platform.Invalidated -= Invalidate; platform.Dispose();
            foreach (var observer in observers.ToArray()) observer.Dispose();
            lifetime.Dispose();
        }
        private sealed class Subscription : IDisposable {
            private readonly Action<DataCloudChange> callback;
            private readonly List<Subscription> owner;
            private bool disposed;
            private readonly Dictionary<Guid, long> versions = new();
            internal Subscription(Action<DataCloudChange> callback, List<Subscription> owner) { this.callback = callback ?? throw new ArgumentNullException(nameof(callback)); this.owner = owner; }
            internal void Deliver(DataCloudChange value) {
                if (disposed || versions.TryGetValue(value.Slot, out var previous) && previous >= value.Version) return;
                versions[value.Slot] = value.Version;
                try { callback(value); } catch (Exception error) { UnityEngine.Debug.LogException(error); }
            }
            public void Dispose() { disposed = true; owner.Remove(this); }
        }
    }
}