﻿using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data {
    // Read-only transport. A verified read is independent of conditional write capability.
    // The adapter supplies an authoritative provider+player+cloud owner, never device data.
    internal interface ISetRecoverySource {
        Task<SetRecoveryRead> ReadAsync(string expectedOwner, int byteLimit, CancellationToken cancellation);
    }
    // Classified transport unavailability is not authoritative absence. A missing
    // local image cannot turn this into permission to persist fresh defaults.
    internal sealed class SetRecoveryUnavailableException : Exception { }
    internal sealed class SetRecoveryRead {
        private readonly byte[][] branches;
        internal bool HasBranches => branches != null;
        internal byte[][] Branches => branches == null ? null : Array.ConvertAll(branches, b => b == null ? null : (byte[])b.Clone());
        internal readonly string Owner, Context;
        internal readonly SetReadKind Kind;
        private readonly byte[] data;
        internal byte[] Data => data == null ? null : (byte[])data.Clone();
        internal SetRecoveryRead(string owner, SetReadKind kind, string context = null, byte[] data = null) {
            Owner = owner;
            Kind = kind;
            Context = context;
            this.data = data == null ? null : (byte[])data.Clone();
        }
        // V2: a complete, ordered authoritative conflict snapshot. V1 NativeConflict
        // carries no selectable payload and remains read-only/fail-closed.
        internal SetRecoveryRead(string owner, SetReadKind kind, string context, byte[] data, byte[][] branches)
            : this(owner, kind, context, data) {
            this.branches = branches == null ? null : Array.ConvertAll(branches, b => b == null ? null : (byte[])b.Clone());
        }
    }
    internal enum SetBootPath {
        None, WaitingForAuth, Local, Backup, Cloud, CoreDefaults, GuestDefaults,
        AbsentDefaults, UnavailableDefaults, Stale, Foreign, Conflict, InvalidRemote, Failed, LocalContinuation, SelectedCloud, UnconfirmedAbsence
    }

    // Core owns initialization and storage. Data.Cloud completes a second, optional
    // phase after Auth. Nothing outside this gate receives the store before release.
    internal sealed class SaveSetBoot {
        private readonly SaveSetStore store;
        private readonly bool withCloud;
        private readonly int waitMs, thread;
        private readonly SynchronizationContext context;
        private TaskCompletionSource<bool> changed;
        private SetCloudSync.Actor actor;
        private ISetRecoverySource source;
        private CancellationTokenSource reading;
        internal bool Interrupted { get; private set; }
        internal void InterruptStartup() {
            Check();
            Interrupted = true;
            // These are the only callbacks that may require the old Unity context.
            Detach();
            if (reading != null) CancelRead(reading);
        }
        private DataResult local;
        private bool busy, released, closed;
        internal SetBootPath Path { get; private set; }
        internal SaveSetFile.Origin? Origin { get; private set; }
        internal bool ValidatedLocal => !closed && !released && store.Ready;
        internal bool Ready => released && !closed && store.Ready;
        internal SaveSetStore Store { get { Check(); return Ready ? store : null; } }

        internal SaveSetBoot(SaveSetFile file, SaveSetCatalog catalog, bool withCloud, int waitMs = 10000) {
            if (waitMs < 1) throw new ArgumentOutOfRangeException(nameof(waitMs));
            store = new SaveSetStore(file, catalog);
            this.withCloud = withCloud;
            this.waitMs = waitMs;
            thread = Thread.CurrentThread.ManagedThreadId;
            context = SynchronizationContext.Current;
        }
        internal SaveSetOwner Owner => store.Owner;
        internal bool OnOwner => thread == Thread.CurrentThread.ManagedThreadId && context == SynchronizationContext.Current;
        private void Check() {
            if (!OnOwner)
                throw new InvalidOperationException("Use the owning context.");
        }
        private DataResult Stop(SetBootPath path, DataCode code, DataPhase phase = DataPhase.Read) {
            Path = path;
            return new DataResult(code, phase, detail: path.ToString());
        }
        private DataResult Release(SetBootPath path, DataResult result) {
            if (!result.IsSuccess || !store.Ready) { Path = SetBootPath.Failed; return result; }
            released = true;
            Path = path;
            return new DataResult(result.Code, result.Phase, detail: path + " after " + Origin);
        }
        internal async Task<DataResult> InitializeAsync(CancellationToken token = default) {
            Check();
            if (busy || closed || local != null) throw new InvalidOperationException("Already initialized.");
            busy = true;
            try {
                local = await Owner.Wait(store.OpenAsync(token));
                if (Interrupted) return local.IsSuccess || local.Code == DataCode.RecoveryRequired
                    ? Stop(SetBootPath.Stale, DataCode.ExternalChange) : local;
                Check();
                if (!local.IsSuccess && local.Code != DataCode.RecoveryRequired) {
                    Path = SetBootPath.Failed;
                    return local;
                }
                Origin = store.RecoveryOrigin ?? (local.Code == DataCode.Recovered ? SaveSetFile.Origin.Backup : SaveSetFile.Origin.Primary);
                if (withCloud) return Stop(SetBootPath.WaitingForAuth, DataCode.Success);
                if (store.Ready) return Release(LocalPath(), local);
                return Release(SetBootPath.CoreDefaults, await Owner.Wait(store.RecoverDefaultsAsync(token)));
            } finally { busy = false; }
        }
        private SetBootPath LocalPath() => Origin == SaveSetFile.Origin.Backup ? SetBootPath.Backup : SetBootPath.Local;

        // Auth unknown is distinct from an explicitly established guest. Every
        // notification, including a fresh sign-in to the same account, retires the old epoch.
        internal void Session(SetCloudSync.Actor signedIn, ISetRecoverySource reader) {
            Check();
            if (!withCloud || closed || released || (signedIn == null && reader != null))
                throw new InvalidOperationException("Invalid boot session.");
            store.Cloud.ReplaceActor(signedIn);
            actor = signedIn;
            source = reader;
            var old = changed;
            changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            old?.TrySetResult(true);
        }
        internal void InvalidateSession() {
            Check();
            if (!withCloud || closed || released) throw new InvalidOperationException("No pending auth phase.");
            store.Cloud.ReplaceActor(null);
            var old = changed;
            changed = null;
            source = null;
            actor = null;
            old?.TrySetResult(true);
        }
        private static async Task<(SetRecoveryRead read, bool rejected)> Observe(ISetRecoverySource reader,
            string owner, int limit, CancellationToken token) {
            // Static helper: an abandoned adapter never owns a codec, store or game callback.
            try {
                var read = await reader.ReadAsync(owner, limit, token).ConfigureAwait(false);
                return (read, read == null);
            } catch (SetRecoveryUnavailableException) { return (null, false); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { return (null, true); }
        }
        private static async Task<int> ObserveChoice(Func<string[], CancellationToken, Task<int>> choose,
            string[] issues, CancellationToken token) {
            try { return await choose(issues, token).ConfigureAwait(false); }
            catch (Exception error) when (!(error is OutOfMemoryException)) { return -1; }
        }
        private static void CancelRead(CancellationTokenSource cts) {
            try { cts.Cancel(); }
            catch (AggregateException) { /* Failing adapter cleanup cannot grant admission. */ }
        }

        internal async Task<DataResult> CompleteAsync(CancellationToken token = default, Func<bool> isCurrent = null, bool localContinuation = false,
            Func<string[], CancellationToken, Task<int>> choose = null) {
            Check();
            if (!withCloud || busy || closed || released || local == null ||
                (!local.IsSuccess && local.Code != DataCode.RecoveryRequired))
                throw new InvalidOperationException("No waiting Core prerequisite.");
            if (changed == null) return Stop(SetBootPath.WaitingForAuth, DataCode.RecoveryRequired);
            var epoch = changed;
            var grant = actor;
            // Auth and platform identities are independent. A provider can lose its
            // principal without emitting an Auth event while a read is in flight.
            bool Current() => !Interrupted && (isCurrent == null || isCurrent()) && epoch == changed && (grant == null || !grant.Closed);
            DataResult Stale() => Stop(SetBootPath.Stale, DataCode.ExternalChange);
            DataResult Canceled() => Stop(SetBootPath.Failed, DataCode.Canceled);
            busy = true;
            try {
                if (!Current()) return Stale();
                if (token.IsCancellationRequested) return Canceled();
                if (store.Ready) {
                    // Local authority authenticates this device image, not a cloud
                    // account. Preserve its book and pending receipts untouched.
                    // No actor may accompany offline local continuation.
                    if (localContinuation) {
                        if (grant != null || source != null) return Stop(SetBootPath.Failed, DataCode.ExternalChange);
                        return Release(SetBootPath.LocalContinuation, local);
                    }
                    var set = store.Current;
                    if (LocalReceiptBook.HasCloud(set.Book)) {
                        var owner = SetCloudBook.Read(set.Book).Owner;
                        if (grant == null || grant.Owner != owner) return Stop(SetBootPath.Foreign, DataCode.ExternalChange);
                    }
                    // A valid local image is not a reason to bind an unassigned guest
                    // to the current account. Normal sync is a separate operation.
                    return Release(LocalPath(), local);
                }

                if (localContinuation) return Stop(SetBootPath.Failed, DataCode.RecoveryRequired);
                var path = grant == null ? SetBootPath.GuestDefaults : SetBootPath.UnavailableDefaults;
                SetCloudSync.Remote remote = null;
                int selected = -1;
                SetCloudSync.Remote shown = null;
                // One read for discovery, at most one more to revalidate a player choice.
                for (int pass = 0; grant != null && source != null && pass < 2; ++pass) {
                    var ticket = store.Cloud.BeginRead();
                    using var cancel = new CancellationTokenSource();
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var timer = Task.Delay(waitMs, deadline.Token);
                    reading = cancel;
                    var pending = Observe(source, grant.Owner, grant.Codec.Limit, cancel.Token);
                    var completed = await Owner.Wait(Task.WhenAny(pending, timer, epoch.Task));
                    reading = null;
                    if (completed != pending && !Interrupted) CancelRead(cancel);
                    deadline.Cancel();
                    if (Interrupted) return Stale();
                    Check();
                    if (!Current()) return Stale();
                    if (token.IsCancellationRequested) return Canceled();
                    var response = completed == pending ? await Owner.Wait(pending) : default;
                    if (response.rejected) return Stop(SetBootPath.Failed, DataCode.ReadFailed);
                    var read = response.read;
                    if (read == null) return Stop(SetBootPath.UnavailableDefaults, DataCode.RecoveryRequired);
                    if (read.Owner != grant.Owner) return Stop(SetBootPath.Foreign, DataCode.ExternalChange);
                    if (read.Kind == SetReadKind.NativeConflict && (choose == null || !read.HasBranches))
                        return Stop(SetBootPath.Conflict, DataCode.RecoveryRequired);
                    remote = await Owner.Wait(store.Cloud.FinishBranchesAsync(ticket, read.Kind, read.Context, read.Data, read.Branches));
                    if (Interrupted || !Current()) return Stale();
                    Check();
                    if (token.IsCancellationRequested) return Canceled();
                    if (remote == null) return Stop(SetBootPath.InvalidRemote, DataCode.Corrupt);
                    if (shown != null) {
                        if (shown.Ticket.Actor != remote.Ticket.Actor || !shown.Same(remote))
                            return Stop(SetBootPath.Conflict, DataCode.RecoveryRequired);
                        path = SetBootPath.SelectedCloud;
                        break;
                    }
                    if (remote.Kind != SetReadKind.NativeConflict) {
                        if (remote.Kind == SetReadKind.ConfirmedAbsent) {
                            // Empty cloud storage is not permission to replace damaged local progress.
                            if (Origin != SaveSetFile.Origin.Missing) return Stop(SetBootPath.Failed, DataCode.RecoveryRequired);
                            path = SetBootPath.AbsentDefaults;
                        }
                        else if (remote.Kind == SetReadKind.Single) path = SetBootPath.Cloud;
                        else return Stop(SetBootPath.UnconfirmedAbsence, DataCode.RecoveryRequired);
                        break;
                    }
                    var issues = store.Cloud.ConflictIssues(remote);
                    if (issues == null || !Current()) return Stale();
                    if (token.IsCancellationRequested) return Canceled();
                    if (!Array.Exists(issues, issue => issue == null))
                        return Stop(SetBootPath.InvalidRemote, DataCode.Corrupt);
                    shown = remote;
                    // Human input is not subject to the transport deadline. Revocation,
                    // destruction and cancellation still release the quarantined host.
                    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
                    reading = lifetime;
                    try {
                        var choice = ObserveChoice(choose, (string[])issues.Clone(), lifetime.Token);
                        var canceled = Task.Delay(Timeout.Infinite, lifetime.Token);
                        var winner = await Owner.Wait(Task.WhenAny(choice, epoch.Task, canceled));
                        if (Interrupted || !Current()) return Stale();
                        if (token.IsCancellationRequested) return Canceled();
                        if (winner != choice) return Stale();
                        selected = await Owner.Wait(choice);
                        if (selected < 0 || selected >= issues.Length || issues[selected] != null)
                            return Stop(SetBootPath.Conflict, DataCode.RecoveryRequired);
                    } finally {
                        reading = null;
                        CancelRead(lifetime);
                    }
                    if (!Current()) return Stale();
                    if (token.IsCancellationRequested) return Canceled();
                }
                if (!Current()) return Stale();
                if (token.IsCancellationRequested) return Canceled();
                // Unknown, timeout and transport unavailability never establish
                // first-use authority. Do not persist defaults that a cold retry
                // could subsequently mistake for an admitted local image.
                if (path == SetBootPath.UnavailableDefaults)
                    return Stop(path, DataCode.RecoveryRequired);
                var result = await Owner.Wait(store.RecoverForBootAsync(remote, Current, token, selected));
                if (Interrupted) return result.IsSuccess ? Stale() : result;
                Check();
                if (!Current()) {
                    // A successful promotion may have crossed an identity change. Its
                    // owned bytes stay durable. This host can never publish them as a
                    // different session's result. A fresh host must re-inspect disk.
                    if (store.Ready) {
                        closed = true;
                        await Owner.Wait(store.CloseAsync());
                    }
                    return Stale();
                }
                if (result.Code == DataCode.Corrupt) return Stop(SetBootPath.InvalidRemote, result.Code, result.Phase);
                return Release(path, result);
            } catch (NotSupportedException) {
                return Stop(SetBootPath.Failed, DataCode.UnsupportedSchema);
            } catch (InvalidDataException) {
                return Stop(SetBootPath.InvalidRemote, DataCode.Corrupt);
            } catch (Exception error) when (!(error is OutOfMemoryException)) {
                return !Current() ? Stale() : Stop(SetBootPath.Failed, DataCode.ReadFailed);
            } finally { reading = null; busy = false; }
        }
        // A timed-out pause still owns a result, even if another profile replaces
        // this one. Observe it before completing this host's close, never on the next host.
        internal Action DetachSession;
        private Task<DataResult> pause;
        internal DataResult Pause(int milliseconds) {
            Check();
            pause = Follow(pause, store.PauseAsync());
            if (!pause.Wait(milliseconds))
                return new DataResult(DataCode.ExternalChange, DataPhase.Flush, detail: "Pause deadline elapsed. Flush still pending.");
            var result = pause.GetAwaiter().GetResult();
            pause = null;
            return result;
        }
        private static async Task<DataResult> Follow(Task<DataResult> prior, Task<DataResult> next) {
            var previous = prior == null ? null : await prior.ConfigureAwait(false);
            var outcome = await next.ConfigureAwait(false);
            return previous != null && !previous.IsSuccess ? previous : outcome;
        }
        private void Detach() {
            var detach = DetachSession;
            DetachSession = null;
            try { detach?.Invoke(); }
            catch (Exception error) when (!(error is OutOfMemoryException)) {
                // Cleanup errors must not skip the writer fence or key release.
                pause = Follow(pause, Task.FromResult(new DataResult(DataCode.ExternalChange, DataPhase.Observer, error: error)));
            }
        }
        internal Task<DataResult> CloseAsync() {
            bool finishing = Interrupted && Owner.Recovering;
            if (!finishing) Check();
            if (busy) throw new InvalidOperationException("Cancel and drain the boot operation first.");
            closed = true;
            changed?.TrySetResult(true);
            var close = finishing ? store.CloseInterrupted() : store.CloseAsync();
            if (!Interrupted) Detach();
            return pause == null ? close : Follow(pause, close);
        }
    }

    internal sealed partial class SaveSetStore {
        // Only the quarantined host calls this path. No grant is derived from an
        // absent local image. A verified remote carries its own account and head.
        internal async Task<DataResult> RecoverForBootAsync(SetCloudSync.Remote remote, Func<bool> current, CancellationToken token, int selected = -1) {
            Check();
            if (opening || closing != null || writer != null || unresolved == null || current == null)
                throw new InvalidOperationException("No unresolved recovery.");
            var phase = remote == null ? DataPhase.Capture : DataPhase.Decode;
            opening = true;
            try {
                var source = unresolved;
                SaveSet set;
                if (!current()) return new DataResult(DataCode.ExternalChange, phase);
                if (token.IsCancellationRequested) return new DataResult(DataCode.Canceled, phase);
                // An unresolved view may wait for identity. Newly discovered old
                // per-key data must stop recovery before any defaults are captured.
                await Owner.Wait(Task.Run(() => source.AssertCurrent(file)));
                if (!current()) return new DataResult(DataCode.ExternalChange, phase);
                if (token.IsCancellationRequested) return new DataResult(DataCode.Canceled, phase);
                if (remote == null) set = catalog.Defaults();
                else if (remote.Kind == SetReadKind.ConfirmedAbsent) {
                    // These are newly created defaults, not an existing guest image.
                    // Verified absence admits this exact account without claiming
                    // pre-existing local data or granting any write capability.
                    if (!Cloud.OwnsRecovery(remote)) return new DataResult(DataCode.ExternalChange, phase);
                    set = catalog.Defaults().WithBook(SetCloudBook.Bind(remote.Ticket.Actor.Owner).Encode());
                }
                else if (remote.Kind == SetReadKind.NativeConflict) {
                    if (!Cloud.OwnsRecovery(remote) || remote.Branches == null || selected < 0 ||
                        selected >= remote.Branches.Length || remote.Branches[selected].Issue != null)
                        return new DataResult(DataCode.ExternalChange, phase);
                    var full = catalog.Validate(remote.Branches[selected].Value, current);
                    if (!current()) return new DataResult(DataCode.ExternalChange, phase);
                    if (full == null) return new DataResult(DataCode.Corrupt, phase);
                    // A local recovery is not an acknowledgement of a unique server head.
                    set = full.WithBook(SetCloudBook.Bind(remote.Ticket.Actor.Owner).Encode());
                }
                else {
                    if (remote.Kind != SetReadKind.Single || !Cloud.OwnsRecovery(remote))
                        return new DataResult(DataCode.ExternalChange, phase);
                    var full = catalog.Validate(remote.Value, current);
                    if (!current()) return new DataResult(DataCode.ExternalChange, phase);
                    if (full == null) return new DataResult(DataCode.Corrupt, phase);
                    var book = SetCloudBook.Bind(remote.Ticket.Actor.Owner).Accept(remote.Head);
                    set = full.WithBook(book.Encode());
                }
                if (!current() || (remote != null && !Cloud.OwnsRecovery(remote))) return new DataResult(DataCode.ExternalChange, phase);
                if (token.IsCancellationRequested) return new DataResult(DataCode.Canceled, phase);
                phase = DataPhase.Repair;
                // Commit rechecks both origin bytes and .bak before any replacement.
                var promoted = await Owner.Wait(Task.Run(() => file.Commit(source, set)));
                var code = remote == null || remote.Kind == SetReadKind.ConfirmedAbsent ? DataCode.Recovered : DataCode.Imported;
                if (!Owner.Recovering) Bind(promoted, code);
                return new DataResult(code, phase);
            } catch (Exception error) when (!(error is OutOfMemoryException)) {
                return Failure(error, phase, phase == DataPhase.Repair ? DataCode.WriteFailed : DataCode.InvalidModel);
            } finally { opening = false; }
        }
    }
}