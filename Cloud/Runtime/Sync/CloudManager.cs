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
            internal CloudBinding Binding;
            internal bool Busy, Deferred, Safe = true, Scheduled, Dispatched;
            internal double First, Last;
            internal long Epoch;
            internal string Identity;
            internal CancellationTokenSource Operation;
            internal DataCloudChange Change;
            internal DateTime? SavedUtc;
            internal Guid SavedCheckpoint;
            internal RemoteRead Candidates;
            internal DataCloudPhase Phase;
            internal readonly SemaphoreSlim MetadataGate = new(1, 1);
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
            slots = bindings.ToDictionary(value => value.Key.Id, value => new Slot { Binding = value });
            platform.Invalidated += Invalidate;
        }
        internal void Start() {
            replaying = true;
            localSubscription = DataSdk.ObserveChanges(slots.Values.Select(value => value.Binding.Key), Changed);
            replaying = false;
            authSubscription = AuthSdk.ObserveState(state => {
                if (generation != state.Generation || state.Status is not AuthStatus.SignedIn) { generation = state.Generation; Invalidate(); }
            });
        }
        internal IReadOnlyList<DataCloudChange> State => slots.Values.Select(value => value.Change).Where(value => value != null).ToArray();
        internal IDisposable Observe(Action<DataCloudChange> callback) {
            var item = new Subscription(callback, observers); observers.Add(item);
            foreach (var slot in slots.Values) if (slot.Change != null) item.Deliver(slot.Change);
            return item;
        }
        private void Changed(DataChange value) {
            if (disposed || !slots.TryGetValue(value.Slot, out var slot)) return;
            slot.Binding.Version = value.Version;
            if (!replaying && value.Code is not DataCode.Missing && value.Cause is not "Data.Cloud.Import") {
                slot.SavedUtc = DateTime.UtcNow; slot.SavedCheckpoint = value.Checkpoint;
                var auth = AuthSdk.State;
                var owner = auth.Status is AuthStatus.SignedIn ? auth.Platform + ":" + auth.Self.Id : null;
                _ = RecordCommit(this, slot, value.Checkpoint, slot.SavedUtc.Value, owner);
            }
            try {
                var snapshot = Read(slot); var book = CloudBook.Read(snapshot);
                if (book.Dirty(snapshot) && value.Cause is not "Data.Cloud.Import") Schedule(slot);
                Publish(slot, slot.Change?.Result ?? Result(slot, DataCloudCode.NeedsSafeSync, DataCloudPhase.Boot));
            } catch (Exception error) { PublishFailure(slot, error, DataCloudPhase.Read); }

            static async Task RecordCommit(CloudManager context, Slot slot, Guid checkpoint, DateTime time, string owner) {
                try {
                    await context.Metadata(slot, book => {
                        if (Read(slot).Checkpoint != checkpoint || book.LocalCheckpoint == checkpoint.ToString("N")) return;
                        if (book.Owner == null && owner != null) book.Owner = owner;
                        book.LocalCheckpoint = checkpoint.ToString("N"); book.LocalCommit = Guid.NewGuid().ToString("N"); book.SavedUtc = time; book.Device = SystemInfo.deviceName;
                    });
                } catch (Exception error) { if (!context.disposed) context.PublishFailure(slot, error, DataCloudPhase.Pending); }
            }
        }
        internal void Invalidate() {
            foreach (var slot in slots.Values) { slot.Safe = true; ++slot.Epoch; slot.Operation?.Cancel(); Publish(slot, Result(slot, DataCloudCode.NeedsSafeSync, DataCloudPhase.Identity)); }
        }
        internal Task<SyncResult> SyncAsync(CancellationToken token) {
            return Wait(this, token);
            static async Task<SyncResult> Wait(CloudManager context, CancellationToken token) {
                var canceled = new TaskCompletionSource<bool>();
                using var registration = token.Register(() => canceled.TrySetResult(true));
                var operation = Sync(context, token);
                if (await Task.WhenAny(operation, canceled.Task) == operation) return await operation;
                return new SyncResult(context.slots.Values.Select(slot => context.Result(slot, slot.Dispatched ? DataCloudCode.UnknownOutcome : DataCloudCode.Canceled, slot.Dispatched ? DataCloudPhase.Dispatch : DataCloudPhase.Read)));
            }
            static async Task<SyncResult> Sync(CloudManager context, CancellationToken token) {
                var outcomes = new List<DataCloudResult>();
                foreach (var slot in context.slots.Values) outcomes.Add(await context.Run(slot, true, token));
                return new SyncResult(outcomes);
            }
        }
        private async Task<DataCloudResult> Run(Slot slot, bool safeSync, CancellationToken token) {
            if (slot.Deferred) return Finish(slot, Result(slot, DataCloudCode.ConflictPending, DataCloudPhase.Choose));
            if (slot.Busy) return Result(slot, DataCloudCode.Busy, DataCloudPhase.Read);
            if (!safeSync && slot.Safe) return Finish(slot, Result(slot, DataCloudCode.NeedsSafeSync, DataCloudPhase.Preflight));
            slot.Busy = true; slot.Dispatched = false; slot.Scheduled = false;
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            slot.Operation = operation;
            var callerToken = token; token = operation.Token;
            var phase = DataCloudPhase.Identity; slot.Phase = phase;
            try {
                Check(token);
                var auth = AuthSdk.State;
                if (auth.Status is not AuthStatus.SignedIn) return Finish(slot, Result(slot, DataCloudCode.NotAuthenticated, phase));
                var stamp = auth.Generation; var epoch = slot.Epoch; var owner = auth.Platform + ":" + auth.Self.Id;
                var identity = await platform.IdentityAsync();
                await Guard(slot, stamp, epoch, identity, token);
                var local = Read(slot); var book = CloudBook.Read(local);
                if (local.Bytes != null && !book.OwnedBy(owner, identity)) return Finish(slot, Result(slot, DataCloudCode.OwnerMismatch, phase));
                if (local.Bytes == null && !book.OwnedBy(owner, identity)) book = new CloudBook();
                phase = slot.Phase = DataCloudPhase.Read;
                var remote = await platform.ReadAsync(Filename(slot));
                slot.Candidates = remote;
                await Guard(slot, stamp, epoch, identity, token);
                foreach (var copy in remote.Copies) {
                    try {
                        if (copy.Bytes == null || copy.Bytes.Length > slot.Binding.Budget) throw new FormatException("Remote envelope exceeds this key's byte budget.");
                        copy.Envelope = CloudEnvelope.Decode(copy.Bytes, slot.Binding.Key.Id);
                        copy.Issue = copy.Envelope.Owner != owner ? "OwnerMismatch" : slot.Binding.Validate(copy.Envelope.Schema, copy.Envelope.Payload);
                    } catch (Exception error) { copy.Issue = error.Message; }
                }
                if (remote.Copies.Any(copy => copy.Envelope != null && copy.Envelope.Owner != owner)) return Finish(slot, Result(slot, DataCloudCode.OwnerMismatch, DataCloudPhase.Identity));
                if (!safeSync) {
                    if (remote.NativeConflict || remote.Copies.Count > 1 || remote.Copies.Any(value => value.Issue != null) || !MatchesBaseline(remote, book)) {
                        slot.Safe = true; return Finish(slot, Result(slot, DataCloudCode.NeedsSafeSync, DataCloudPhase.Preflight));
                    }
                    if (!book.Dirty(local)) return Finish(slot, Result(slot, DataCloudCode.Ready, DataCloudPhase.Preflight));
                    phase = slot.Phase = DataCloudPhase.Dispatch;
                    return Finish(slot, await Upload(slot, remote, local, book, owner, identity, stamp, epoch, token));
                }
                var recovered = remote.Copies.FirstOrDefault(value => value.Issue == null && value.Envelope.Commit == book.PendingCommit && value.Envelope.Digest == book.PendingDigest);
                if (remote.Copies.Count is 1 && !remote.NativeConflict && recovered != null) {
                    phase = slot.Phase = DataCloudPhase.Receipt;
                    await Receipt(slot, recovered.Envelope, book.PendingCheckpoint, owner, identity);
                    book = CloudBook.Read(Read(slot));
                }
                phase = slot.Phase = DataCloudPhase.Choose;
                var selected = DataCloudChoice.Defer;
                var needsView = false;
                if (remote.Copies.Count is 0) {
                    if (!remote.ConfirmedMissing) return Finish(slot, Result(slot, DataCloudCode.Unavailable, DataCloudPhase.Read, "Remote absence has no authoritative provenance."));
                    if (local.Bytes == null) {
                        await Metadata(slot, value => {
                            if (Read(slot).Bytes != null) throw new CloudFault(DataCloudCode.StaleLocal, "Local data appeared while binding the empty slot.");
                            value.Owner = owner; value.Identity = identity;
                        });
                        await Guard(slot, stamp, epoch, identity, token);
                        slot.Safe = false; slot.Identity = identity; return Finish(slot, Result(slot, DataCloudCode.Ready, phase));
                    }
                    selected = DataCloudChoice.KeepLocal;
                } else if (remote.Copies.Count is 1 && !remote.NativeConflict && remote.Copies[0].Issue == null) {
                    var cloud = remote.Copies[0].Envelope;
                    if (local.Bytes == null || cloud.Digest == local.Digest) selected = DataCloudChoice.UseCloud(0);
                    else if (book.Baseline != null && cloud.Commit == book.Baseline) {
                        if (!book.Dirty(local)) { slot.Safe = false; slot.Identity = identity; return Finish(slot, Result(slot, DataCloudCode.Ready, phase)); }
                        selected = DataCloudChoice.KeepLocal;
                    }
                    else if (book.Baseline != null && !book.Dirty(local) && cloud.Parent == book.Baseline) selected = DataCloudChoice.UseCloud(0);
                    else needsView = true;
                } else needsView = true;
                if (needsView) {
                    var copies = remote.Copies.Select(value => new DataCloudCopy(value.SavedUtc ?? value.Envelope?.SavedUtc, value.Device ?? value.Envelope?.Device, value.Issue == null, value.Issue)).ToArray();
                    var view = new DataCloudConflict(slot.Binding.Key.Name, new DataCloudCopy(book.SavedUtc ?? slot.SavedUtc, book.Device ?? (slot.SavedUtc.HasValue ? SystemInfo.deviceName : null), local.Bytes != null), copies);
                    try { selected = await choose(view, token); Check(token); }
                    catch (CloudFault error) when (error.Code is DataCloudCode.StaleContext or DataCloudCode.UnknownOutcome or DataCloudCode.OwnerMismatch) { throw; }
                    catch (OperationCanceledException) when (!callerToken.IsCancellationRequested) { throw; }
                    catch (Exception error) { slot.Deferred = true; return Finish(slot, Result(slot, DataCloudCode.ViewError, phase, error.Message)); }
                    if (selected.Selection is DataCloudSelection.Defer) { slot.Deferred = true; return Finish(slot, Result(slot, DataCloudCode.ConflictPending, phase)); }
                }
                await Guard(slot, stamp, epoch, identity, token);
                // UI owns no native handles. Refetch after a decision and reject a changed candidate set.
                if (needsView) {
                    var fresh = await platform.ReadAsync(Filename(slot));
                    if (fresh.Context != remote.Context) throw new CloudFault(DataCloudCode.StaleContext, "Cloud versions changed while choosing.");
                    await Guard(slot, stamp, epoch, identity, token);
                }
                if (Read(slot).Version != local.Version) throw new CloudFault(DataCloudCode.StaleLocal, "Local data changed during reconciliation.");
                if (selected.Selection is DataCloudSelection.UseCloud) {
                    if (selected.Candidate < 0 || selected.Candidate >= remote.Copies.Count || remote.Copies[selected.Candidate].Issue != null) throw new CloudFault(DataCloudCode.InvalidCandidate, "The chosen cloud copy is unavailable.");
                    var cloud = remote.Copies[selected.Candidate].Envelope;
                    phase = slot.Phase = DataCloudPhase.Import;
                    if (local.Digest != cloud.Digest || local.Bytes == null) {
                        var imported = await DataSdk.ImportAsync(slot.Binding.Key, cloud.Schema, cloud.Payload, local.Version, "Data.Cloud.Import", token);
                        if (!imported.IsSuccess) throw LocalFault(imported);
                        await Guard(slot, stamp, epoch, identity, token);
                        local = Read(slot);
                        if (local.Version != imported.Value.Version) throw new CloudFault(DataCloudCode.StaleLocal, "A newer commit followed the cloud import.");
                    }
                    phase = slot.Phase = DataCloudPhase.Receipt;
                    await Receipt(slot, cloud, local.Checkpoint.ToString("N"), owner, identity);
                    book = CloudBook.Read(Read(slot));
                    if (remote.NativeConflict || remote.Copies.Count > 1) {
                        // Resolving native versions remains a remote write, even when the local bytes came from cloud.
                        phase = slot.Phase = DataCloudPhase.Dispatch;
                        var resolved = await Upload(slot, remote, local, book, owner, identity, stamp, epoch, token);
                        slot.Safe = !resolved.Succeeded; slot.Identity = identity; return Finish(slot, resolved);
                    }
                    slot.Safe = false; slot.Identity = identity;
                    return Finish(slot, Result(slot, DataCloudCode.Ready, phase));
                }
                if (selected.Selection is not DataCloudSelection.KeepLocal || local.Bytes == null) throw new CloudFault(DataCloudCode.InvalidCandidate, "No local copy is available.");
                phase = slot.Phase = DataCloudPhase.Dispatch;
                var uploaded = await Upload(slot, remote, local, book, owner, identity, stamp, epoch, token);
                slot.Safe = !uploaded.Succeeded; slot.Identity = identity;
                return Finish(slot, uploaded);
            } catch (Exception error) {
                if (error is not CloudFault { Code: DataCloudCode.Offline }) slot.Safe = true;
                if (error is OperationCanceledException && !callerToken.IsCancellationRequested && !disposed) error = new CloudFault(slot.Dispatched ? DataCloudCode.UnknownOutcome : DataCloudCode.StaleContext, "The cloud operation was invalidated.", dispatched: slot.Dispatched);
                var result = Failure(slot, error, slot.Phase);
                return Finish(slot, result);
            } finally {
                slot.Operation = null; slot.Busy = false;
                if (!slot.Safe && !slot.Deferred && !disposed) {
                    try { var snapshot = Read(slot); if (CloudBook.Read(snapshot).Dirty(snapshot) && slot.Change?.Result.Succeeded is true) Schedule(slot); }
                    catch (Exception error) { PublishFailure(slot, error, DataCloudPhase.Read); }
                }
            }
            static bool MatchesBaseline(RemoteRead remote, CloudBook book) { return remote.ConfirmedMissing && book.Baseline == null || remote.Copies.Count is 1 && remote.Copies[0].Envelope?.Commit == book.Baseline && remote.Copies[0].Envelope?.Digest == book.BaselineDigest; }
        }
        private async Task<DataCloudResult> Upload(Slot slot, RemoteRead remote, CommittedSnapshot local, CloudBook book, string owner, string identity, long stamp, long epoch, CancellationToken token) {
            if (!remote.ConfirmedMissing && remote.Copies.Count is 0) throw new CloudFault(DataCloudCode.Unavailable, "Cannot create from an unconfirmed cache miss.");
            // Always preflight the current set immediately before persisting pending and dispatching.
            slot.Phase = DataCloudPhase.Preflight;
            var fresh = await platform.ReadAsync(Filename(slot));
            if (fresh.Context != remote.Context) throw new CloudFault(DataCloudCode.StaleContext, "Remote preflight changed.");
            await Guard(slot, stamp, epoch, identity, token);
            var current = Read(slot);
            if (current.Version != local.Version) throw new CloudFault(DataCloudCode.StaleLocal, "A newer local commit must be reconciled first.");
            var checkpoint = local.Checkpoint.ToString("N");
            var envelope = new CloudEnvelope { Slot = slot.Binding.Key.Id, Schema = local.Schema, Payload = local.Bytes, Digest = local.Digest, Owner = owner,
                Commit = book.LocalCheckpoint == checkpoint && book.LocalCommit != null ? book.LocalCommit : Guid.NewGuid().ToString("N"), Parent = book.Baseline,
                Discarded = remote.Copies.Select(value => value.Envelope?.Commit).Where(value => value != null).Distinct().ToArray(),
                SavedUtc = slot.SavedCheckpoint == local.Checkpoint ? slot.SavedUtc : book.SavedUtc, Device = SystemInfo.deviceName };
            var bytes = envelope.Encode();
            if (bytes.Length > slot.Binding.Budget) throw new CloudFault(DataCloudCode.TooLarge, $"Remote envelope uses {bytes.Length} bytes; budget is {slot.Binding.Budget}.");
            slot.Phase = DataCloudPhase.Pending;
            await Metadata(slot, value => { value.Owner = owner; value.Identity = identity; value.PendingCommit = envelope.Commit; value.PendingDigest = envelope.Digest; value.PendingCheckpoint = checkpoint; value.LocalCheckpoint = checkpoint; value.LocalCommit = envelope.Commit; value.SavedUtc = envelope.SavedUtc; value.Device = envelope.Device; });
            await Guard(slot, stamp, epoch, identity, token);
            slot.Dispatched = true; slot.Phase = DataCloudPhase.Dispatch;
            try { await platform.WriteAsync(Filename(slot), bytes, remote.Context, owner, identity); }
            catch (CloudFault error) when (!error.Dispatched) { slot.Dispatched = false; throw; }
            if (token.IsCancellationRequested || disposed || slot.Epoch != epoch || AuthSdk.State.Generation != stamp) throw new CloudFault(DataCloudCode.UnknownOutcome, "The dispatched write outlived its session or waiter.", dispatched: true);
            await Guard(slot, stamp, epoch, identity, token);
            slot.Dispatched = false;
            slot.Phase = DataCloudPhase.Receipt;
            try { await Receipt(slot, envelope, checkpoint, owner, identity); }
            catch (Exception error) { slot.Safe = true; return Result(slot, DataCloudCode.ReceiptFailed, DataCloudPhase.Receipt, error.Message, accepted: true); }
            if (disposed || slot.Epoch != epoch || AuthSdk.State.Generation != stamp) throw new CloudFault(DataCloudCode.UnknownOutcome, "The session changed while persisting the local receipt.", dispatched: true);
            return Result(slot, DataCloudCode.AcceptedBySdk, DataCloudPhase.Receipt, accepted: true);
        }
        private Task Receipt(Slot slot, CloudEnvelope envelope, string checkpoint, string owner, string identity) {
            return Metadata(slot, value => { value.Owner = owner; value.Identity = identity; value.Baseline = envelope.Commit; value.BaselineDigest = envelope.Digest; value.ReceiptCheckpoint = checkpoint; value.PendingCommit = value.PendingDigest = value.PendingCheckpoint = null; value.SavedUtc = envelope.SavedUtc; value.Device = envelope.Device; });
        }
        private async Task Metadata(Slot slot, Action<CloudBook> mutate) {
            // Commit timestamps and upload receipts share one namespace; capture CAS versions in order.
            await slot.MetadataGate.WaitAsync(lifetime.Token);
            try {
                while (true) {
                    if (disposed) throw new OperationCanceledException();
                    var local = Read(slot); var book = CloudBook.Read(local); mutate(book);
                    var result = await DataSdk.UpdateMetadataAsync(slot.Binding.Key, CloudBook.Namespace, book.Encode(), local.GetMetadata(CloudBook.Namespace).Version, lifetime.Token);
                    if (result.Code is DataCode.StaleMetadata) continue;
                    if (!result.IsSuccess) throw LocalFault(result);
                    return;
                }
            } finally { slot.MetadataGate.Release(); }
        }
        private async Task Guard(Slot slot, long stamp, long epoch, string identity, CancellationToken token) {
            Check(token);
            var valid = await AuthSdk.ValidateSessionAsync(stamp, token);
            if (!valid.Succeeded || disposed || slot.Epoch != epoch || AuthSdk.State.Generation != stamp) throw new CloudFault(slot.Dispatched ? DataCloudCode.UnknownOutcome : DataCloudCode.StaleContext, "Authentication generation or cloud context changed.", valid.Error?.VendorDomain, valid.Error?.VendorCode, slot.Dispatched);
            if (identity == null || await platform.IdentityAsync() != identity) throw new CloudFault(slot.Dispatched ? DataCloudCode.UnknownOutcome : DataCloudCode.StaleContext, "Cloud identity changed.", dispatched: slot.Dispatched);
            Check(token);
        }
        private void Check(CancellationToken token) { if (disposed || token.IsCancellationRequested) throw new OperationCanceledException(token); }
        private static CommittedSnapshot Read(Slot slot) { var value = slot.Binding.Read(); if (!value.IsSuccess) throw LocalFault(value); return value; }
        private static CloudFault LocalFault(DataResult value) { return new(value.Code is DataCode.StaleLocal ? DataCloudCode.StaleLocal : DataCloudCode.LocalError, value.ToString(), "RiseOn.Data", value.Code.ToString()); }
        private static string Filename(Slot slot) { return slot.Binding.Key.Id.ToString("N"); }
        private void Schedule(Slot slot) { var now = Time.realtimeSinceStartupAsDouble; if (!slot.Scheduled) slot.First = now; slot.Last = now; slot.Scheduled = true; }
        internal void Tick() {
            if (disposed) return;
            var now = Time.realtimeSinceStartupAsDouble;
            foreach (var slot in slots.Values) if (slot.Scheduled && !slot.Busy && !slot.Safe && !slot.Deferred && AuthSdk.State.Status is AuthStatus.SignedIn && (now - slot.Last >= settings.debounceSeconds || now - slot.First >= settings.maximumWaitSeconds)) { slot.Scheduled = false; _ = Run(slot, false, lifetime.Token); }
        }
        internal async Task LifecycleAsync() {
            var flushed = await DataSdk.FlushAsync(lifetime.Token);
            if (!flushed.IsSuccess) { foreach (var slot in slots.Values) Publish(slot, Result(slot, DataCloudCode.LocalError, DataCloudPhase.Lifecycle, flushed.ToString())); return; }
            foreach (var slot in slots.Values) {
                if (!slot.Safe && !slot.Deferred && !slot.Busy) await Run(slot, false, lifetime.Token);
            }
        }
        internal void Reconnect() { foreach (var slot in slots.Values) if (!slot.Safe && !slot.Deferred) Schedule(slot); }
        internal async Task ResumeAsync() {
            if (disposed) return;
            try {
                var identity = await platform.IdentityAsync();
                if (slots.Values.Any(slot => !slot.Safe && slot.Identity != identity)) Invalidate();
            } catch (Exception error) { foreach (var slot in slots.Values) PublishFailure(slot, error, DataCloudPhase.Identity); }
        }
#if UNITY_EDITOR || DEBUG_TOOLS
        internal IEnumerable<(string Label, string Snapshot)> DebugCopies() {
            foreach (var slot in slots.Values) {
                if (slot.Candidates == null) continue;
                for (var i = 0; i < slot.Candidates.Copies.Count; i++) {
                    var copy = slot.Candidates.Copies[i];
                    yield return (slot.Binding.Key.Name + " / cloud " + (i + 1), copy.Issue ?? (copy.Envelope == null ? "Not decoded" : slot.Binding.Describe(copy.Envelope.Schema, copy.Envelope.Payload)));
                }
            }
        }
#endif
        private DataCloudResult Result(Slot slot, DataCloudCode code, DataCloudPhase phase, string detail = null, bool accepted = false) { return new(slot.Binding.Key.Id, code, phase, detail, platform.Name, accepted: accepted); }
        private DataCloudResult Failure(Slot slot, Exception error, DataCloudPhase phase) {
            if (error is CloudFault fault) return new(slot.Binding.Key.Id, slot.Dispatched && fault.Dispatched ? DataCloudCode.UnknownOutcome : fault.Code, phase, fault.Message, platform.Name, fault.Domain, fault.NativeCode);
            return Result(slot, slot.Dispatched ? DataCloudCode.UnknownOutcome : error is OperationCanceledException ? DataCloudCode.Canceled : DataCloudCode.Configuration, phase, error.Message);
        }
        private void PublishFailure(Slot slot, Exception error, DataCloudPhase phase) { slot.Safe = true; Publish(slot, Failure(slot, error, phase)); }
        private DataCloudResult Finish(Slot slot, DataCloudResult result) { Publish(slot, result); return result; }
        private void Publish(Slot slot, DataCloudResult result) {
            var dirty = slot.Change?.Dirty ?? false;
            try { var local = Read(slot); dirty = CloudBook.Read(local).Dirty(local); }
            catch (Exception error) { if (result.Code is not DataCloudCode.ReceiptFailed and not DataCloudCode.UnknownOutcome) result = Result(slot, DataCloudCode.LocalError, DataCloudPhase.Read, error.Message); dirty = true; slot.Safe = true; }
            slot.Change = new(slot.Binding.Key.Id, dirty, slot.Safe, slot.Deferred, result, ++version);
            foreach (var observer in observers.ToArray()) observer.Deliver(slot.Change);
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