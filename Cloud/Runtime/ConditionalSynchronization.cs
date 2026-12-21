﻿using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data.Cloud {
    public static partial class DataCloudSdk {
        private static object synchronizing;
        // The same bounded read covers native identity checks, transport and final
        // identity verification. Tests advance this deadline without wall-clock waits.
        internal static Func<CancellationToken, Task> readDeadline = token => Task.Delay(10000, token);
        private static async Task<SetRecoveryRead> ReadCheckpointAsync(RecoveryBinding binding, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            using var stopped = new CancellationTokenSource();
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(token);
            var canceled = new TaskCompletionSource<bool>();
            using var registration = token.Register(() => canceled.TrySetResult(true));
            Task<SetRecoveryRead> pending = null;
            try {
                var deadline = readDeadline(stopped.Token);
                pending = binding.Reader.ReadAsync(binding.Actor.Owner, binding.Actor.Codec.Limit, reading.Token);
                if (pending == null) throw new InvalidDataException("The authoritative reader returned no task.");
                var completed = await Task.WhenAny(pending, deadline, canceled.Task);
                token.ThrowIfCancellationRequested();
                if (completed != pending) throw new CloudFault(DataCloudCode.Unavailable, "Authoritative read deadline elapsed; local bytes and pending receipts are retained.");
                return await pending;
            } finally {
                // A timed-out or retired waiter must release the public sync gate
                // even if native IO ignores cancellation or a callback throws.
                // Late replies have no path back into the coordinator or writer.
                if (pending != null) _ = pending.ContinueWith(task => { var ignored = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                try { reading.Cancel(); }
                catch (Exception error) when (!(error is OutOfMemoryException)) { }
                try { stopped.Cancel(); }
                catch (Exception error) when (!(error is OutOfMemoryException)) { }
            }
        }
        private static SyncResult Outcome(DataCloudCode code, DataCloudPhase phase, string detail = null) =>
            new SyncResult(new[] { new DataCloudResult(default, code, phase, detail) });

        // One bounded checkpoint operation; never a timer, implicit bind, retry
        // loop or replacement for the Core-owned writer/session lifecycle.
        private static async Task<SyncResult> SynchronizeAsync(CancellationToken token) {
            if (token.IsCancellationRequested) return Outcome(DataCloudCode.Canceled, DataCloudPhase.Preflight);
            var binding = releasedBinding;
            var observation = runtime;
            var lease = session;
            var store = DataSdk.Active;
            if (binding == null || store == null || lease == null)
                return Outcome(DataCloudCode.NotInitialized, DataCloudPhase.Preflight, "Boot must release a verified account session before synchronization.");
            // Only explicit SyncAsync reaches this checkpoint. Defer continues to
            // suppress lifecycle work while a manual retry takes fresh observations.
            if (synchronizing != null) return Outcome(DataCloudCode.Busy, DataCloudPhase.Preflight);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, observation.Lifetime);
            var viewToken = lifetime.Token;
            CloudFault dispatchFault = null;
            var operation = new object();
            synchronizing = operation;
            bool Current() => session == lease && releasedBinding == binding && !binding.Actor.Closed &&
                ReferenceEquals(DataSdk.Active, store);
            SyncResult Stale() => Outcome(DataCloudCode.StaleContext, DataCloudPhase.Identity, "The original Data/account generation no longer owns this operation.");
            SyncResult Cancel() => Outcome(DataCloudCode.Canceled, DataCloudPhase.Preflight);
            async Task<DataCloudChoice> Choose(DataCloudConflict conflict) {
                    var view = editorView;
                    Task<DataCloudChoice> task = view != null ? view(conflict, viewToken) :
                        ConflictPresenter.ChooseAsync(DataCloudSettings.Current, binding.ConflictPlatform, conflict, viewToken);
                    var canceled = new TaskCompletionSource<DataCloudChoice>();
                    using var registration = viewToken.Register(() => canceled.TrySetResult(DataCloudChoice.Defer));
                    return await (await Task.WhenAny(task, canceled.Task));
                }
            try {
                if (!Current()) return Stale();
                var flushed = await store.Owner.Wait(store.FlushAsync());
                if (!Current()) return Stale();
                if (!flushed.IsSuccess) return Outcome(flushed.Code == DataCode.BudgetExceeded
                    ? DataCloudCode.TooLarge : DataCloudCode.LocalError, DataCloudPhase.Preflight, flushed.Code.ToString());
                if (token.IsCancellationRequested) return Cancel();
                // Existing unbound local data needs an explicit, separately reviewed
                // rebind policy. Login or Sync is never authority to claim a guest.
                if (!LocalReceiptBook.HasCloud(store.Current.Book))
                    return Outcome(DataCloudCode.OwnerMismatch, DataCloudPhase.Identity, "Local data has no verified cloud ownership. Explicit rebind is required.");

                async Task<SetCloudSync.Remote> Read() {
                    if (!Current()) return null;
                    var ticket = store.Cloud.BeginRead();
                    var read = await store.Owner.Wait(ReadCheckpointAsync(binding, viewToken));
                    if (!Current() || token.IsCancellationRequested || read == null) return null;
                    if (read.Owner != binding.Actor.Owner) throw new CloudFault(DataCloudCode.OwnerMismatch, "The authoritative reader returned a different owner.");
                    try { return await store.Owner.Wait(store.Cloud.FinishBranchesAsync(ticket, read.Kind, read.Context, read.Data, read.Branches)); }
                    catch (Exception error) when (error is InvalidDataException || error is CryptographicException || error is NotSupportedException) {
                        throw new CloudFault(DataCloudCode.InvalidCandidate, error.Message);
                    }
                }
                var remote = await Read();
                if (!Current()) return Stale();
                if (token.IsCancellationRequested) return Cancel();
                if (remote == null) return Outcome(DataCloudCode.Unavailable, DataCloudPhase.Read, "No current authoritative observation.");
                var plan = await store.Owner.Wait(store.Cloud.PlanAsync(store.Current, remote));
                if (!Current()) return Stale();
                if (token.IsCancellationRequested) return Cancel();
                if (plan.Step == SetSyncStep.Uncertain) {
                    // A pending dispatch can only be settled by the exact payload
                    // readback or a provider's permanent operation fence.
                    plan = await store.Owner.Wait(store.Cloud.ResolveRejectionAsync(store.Current, remote));
                    if (!Current()) return Stale();
                }
                if (plan.Step == SetSyncStep.Invalid) throw new CloudFault(DataCloudCode.InvalidCandidate, "The authenticated candidate does not satisfy the current catalog.");
                if (plan.Step == SetSyncStep.Conflict) {
                    var local = store.Current;
                    var issues = remote.Branches == null ? null : store.Cloud.ConflictIssues(remote);
                    if (!Current()) return Stale();
                    if (remote.Branches != null && issues == null) return Stale();
                    var copies = issues == null ? new[] { new DataCloudCopy(null, null, true) } :
                        issues.Select(issue => new DataCloudCopy(null, null, issue == null, issue)).ToArray();
                    DataCloudChoice choice;
                    try {
                        choice = await Choose(new DataCloudConflict("Save set", new DataCloudCopy(null, Environment.MachineName, true),
                            copies));
                    } catch (Exception error) when (!(error is OutOfMemoryException)) {
                        if (!Current()) return Stale();
                        if (token.IsCancellationRequested) return Cancel();
                        observation.Defer();
                        return error is CloudFault fault ? Fault(fault, DataCloudPhase.Choose) : Outcome(DataCloudCode.ViewError, DataCloudPhase.Choose, error.Message);
                    }
                    if (!Current()) return Stale();
                    if (token.IsCancellationRequested) return Cancel();
                    if (!ReferenceEquals(store.Current, local)) return Outcome(DataCloudCode.StaleLocal, DataCloudPhase.Choose);
                    if (choice.Selection == DataCloudSelection.Defer) {
                        observation.Defer(); return Outcome(DataCloudCode.ConflictPending, DataCloudPhase.Choose);
                    }
                    if (choice.Selection == DataCloudSelection.UseCloud && (choice.Candidate < 0 || choice.Candidate >= copies.Length || !copies[choice.Candidate].Available))
                        return Outcome(DataCloudCode.InvalidCandidate, DataCloudPhase.Choose);
                    var fresh = await Read();
                    if (!Current()) return Stale();
                    if (token.IsCancellationRequested) return Cancel();
                    plan = remote.Branches == null
                        ? store.Cloud.Resolve(plan, local, fresh, choice.Selection == DataCloudSelection.KeepLocal ? SetChoice.KeepLocal : SetChoice.TakeRemote)
                        : await store.Owner.Wait(store.Cloud.ResolveBranchesAsync(plan, local, fresh,
                            choice.Selection == DataCloudSelection.KeepLocal ? SetChoice.KeepLocal : SetChoice.TakeRemote, choice.Candidate));
                    if (!Current()) return Stale();
                    if (plan.Step == SetSyncStep.Rebase) {
                        var rebased = await store.Owner.Wait(store.ApplyCloudAsync(plan, token));
                        if (!Current()) return Stale();
                        if (!rebased.IsSuccess) return Local(rebased);
                        plan = await store.Owner.Wait(store.Cloud.PlanAsync(store.Current, fresh));
                        if (!Current()) return Stale();
                    }
                }
                if (plan.Step == SetSyncStep.Ready)
                    return Outcome(DataCloudCode.Ready, DataCloudPhase.Receipt, "Authoritative cloud head already matches the released local set.");
                if (plan.Step == SetSyncStep.Upload) {
                    var pending = await store.Owner.Wait(store.ApplyCloudAsync(plan, token));
                    observation?.Tick();
                    if (!Current()) return Stale();
                    if (!pending.IsSuccess) return Local(pending);
                    if (token.IsCancellationRequested) return Cancel();
                    var fresh = await Read();
                    if (!Current()) return Stale();
                    if (token.IsCancellationRequested) return Cancel();
                    if (fresh == null) return Outcome(DataCloudCode.UnknownOutcome, DataCloudPhase.Preflight, "Pending receipt retained; no fresh dispatch preflight.");
                    var dispatched = await store.Owner.Wait(store.DispatchPendingAsync(plan, fresh));
                    dispatchFault = plan.DispatchError as CloudFault;
                    if (!Current()) return Stale();
                    if (dispatched == SetSyncStep.Stale) return Outcome(DataCloudCode.StaleContext, DataCloudPhase.Dispatch, "Pending generation or preflight changed; no new dispatch.");
                    // SDK acceptance is deliberately not success. Read the exact
                    // authenticated payload head before acknowledging it locally.
                    var observed = await Read();
                    if (!Current()) return Stale();
                    if (token.IsCancellationRequested) return Cancel();
                    if (observed == null) return Outcome(DataCloudCode.UnknownOutcome, DataCloudPhase.Receipt, "Dispatch outcome is not independently known.");
                    plan = await store.Owner.Wait(store.Cloud.PlanAsync(store.Current, observed));
                    if (!Current()) return Stale();
                    if (plan.Step == SetSyncStep.Uncertain) {
                        plan = await store.Owner.Wait(store.Cloud.ResolveRejectionAsync(store.Current, observed));
                        if (!Current()) return Stale();
                    }
                }
                if (token.IsCancellationRequested) return Cancel();
                if (plan.Step is SetSyncStep.Acknowledge or SetSyncStep.Download or SetSyncStep.Rejected or SetSyncStep.Reconciled) {
                    var book = SetCloudBook.Read(store.Current.Book);
                    var accepted = plan.Step == SetSyncStep.Reconciled ||
                        !book.Pending.Empty && plan.Seen != null && book.Pending.Equals(plan.Seen.Head);
                    var receipt = await store.Owner.Wait(store.ApplyCloudAsync(plan, token));
                    if (!Current()) return Stale();
                    if (!receipt.IsSuccess) return accepted
                        ? new SyncResult(new[] { new DataCloudResult(default, DataCloudCode.ReceiptFailed, DataCloudPhase.Receipt, receipt.Code.ToString(), accepted: true) })
                        : Local(receipt);
                    if (plan.Step == SetSyncStep.Reconciled)
                        return Outcome(DataCloudCode.NeedsSafeSync, DataCloudPhase.Receipt,
                            "Historical exact Applied envelope acknowledged. Current head and local edits require a fresh checkpoint.");
                    return plan.Step == SetSyncStep.Rejected
                        ? Outcome(DataCloudCode.NeedsSafeSync, DataCloudPhase.Receipt, "Provider permanently fenced the previous attempt. No replacement write was dispatched.")
                        : Outcome(DataCloudCode.Ready, DataCloudPhase.Receipt, "Exact authoritative head applied through the original whole-set writer.");
                }
                return plan.Step switch {
                    SetSyncStep.Conflict => Outcome(DataCloudCode.ConflictPending, DataCloudPhase.Choose, "Explicit whole-set conflict choice is required; neither local nor remote was replaced."),
                    SetSyncStep.Foreign => Outcome(DataCloudCode.OwnerMismatch, DataCloudPhase.Identity),
                    SetSyncStep.Unsupported => Unsupported(),
                    SetSyncStep.TooLarge => Outcome(DataCloudCode.TooLarge, DataCloudPhase.Preflight),
                    SetSyncStep.Invalid => Outcome(DataCloudCode.InvalidCandidate, DataCloudPhase.Decode),
                    SetSyncStep.Stale => Stale(),
                    SetSyncStep.Retry => Outcome(DataCloudCode.Unavailable, DataCloudPhase.Read),
                    _ => dispatchFault == null ? Outcome(DataCloudCode.UnknownOutcome, DataCloudPhase.Receipt, "Pending operation remains unresolved. No repeated write was dispatched.") :
                        new SyncResult(new[] { new DataCloudResult(default, DataCloudCode.UnknownOutcome, DataCloudPhase.Receipt,
                            dispatchFault.Message, domain: dispatchFault.domain, vendorCode: dispatchFault.nativeCode) })
                };
            } catch (CloudFault fault) {
                if (!Current()) return Stale();
                if (token.IsCancellationRequested) return Cancel();
                if (fault.code == DataCloudCode.InvalidCandidate) {
                    // Corrupt candidates stay visible but can never enter Core's writer.
                    var conflict = new DataCloudConflict("Save set", new DataCloudCopy(null, Environment.MachineName, true),
                        new[] { new DataCloudCopy(null, null, false, fault.Message) });
                    try { await Choose(conflict); }
                    catch (Exception error) when (!(error is OutOfMemoryException)) { }
                    if (!Current()) return Stale();
                    if (token.IsCancellationRequested) return Cancel();
                }
                return Fault(fault, fault.code == DataCloudCode.InvalidCandidate ? DataCloudPhase.Decode : DataCloudPhase.Read);
            } catch (SetRecoveryUnavailableException) {
                return Current() ? Outcome(DataCloudCode.Offline, DataCloudPhase.Read) : Stale();
            } catch (OperationCanceledException) {
                return Current() ? Cancel() : Stale();
            } catch (Exception error) when (!(error is OutOfMemoryException)) {
                return Current() ? Outcome(DataCloudCode.Unavailable, DataCloudPhase.Read, error.GetType().Name) : Stale();
            } finally {
                if (synchronizing == operation) synchronizing = null;
            }
        }
        private static SyncResult Fault(CloudFault fault, DataCloudPhase phase) =>
            new SyncResult(new[] { new DataCloudResult(default, fault.code, phase, fault.Message, domain: fault.domain, vendorCode: fault.nativeCode) });
        private static SyncResult Local(DataResult result) => Outcome(
            result.Code is DataCode.BudgetExceeded ? DataCloudCode.TooLarge :
            result.Code is DataCode.Canceled ? DataCloudCode.Canceled :
            result.Code is DataCode.StaleLocal or DataCode.StaleMetadata or DataCode.ExternalChange ? DataCloudCode.StaleLocal : DataCloudCode.LocalError,
            DataCloudPhase.Receipt, result.Code.ToString());
    }
}