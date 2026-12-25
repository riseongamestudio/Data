using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using RiseOn.Auth;
using RiseOn.Core;

namespace RiseOn.Data.Cloud {
    internal enum SyncMode {
        // Uploads only. Never changes the game's data and never asks the player.
        Background,
        // May download or ask. Leaves a plain upload to the background so startup does not wait for it.
        Boot,
        Full
    }

    // Keeps one local store and one cloud save the same. The local store is always the one the game uses.
    internal sealed class CloudSync : IDisposable {
        private const int MaximumPasses = 10;
        private const double RetryDelay = 30, MaximumRetryDelay = 600, ResumeCheckInterval = 300;
        private readonly Func<AuthState, ICloudPlatform> openPlatform;
        private readonly Func<double> clock;
        private readonly float uploadDelay, maximumUploadDelay;
        private readonly CancellationTokenSource lifetime = new();
        internal Func<DataSettings> settings = () => DataSettings.Current;
        private readonly Action<AuthState> auth;
        private CloudAccount account;
        private SaveSetStore observed;
        private Task tail = Task.CompletedTask;
        private bool disposed, syncing, needsSync, checkCloud;
        private double firstChange = -1, lastChange, retryAt, retryDelay, lastCheck = double.NegativeInfinity;
        private Result<DataCloudCode> lastResult;
        private DateTime? lastSynced;
        internal DataCloudState State { get; private set; }
        internal event Action<DataCloudState> StateChanged;
        /// <summary>The game runs with one player's save, and another player who can have their own now is signed in.</summary>
        internal event Action PlayerChanged;
        // The player whose save the last sync that may switch asked for. Asking again could not do more.
        private string asked;

        internal CloudSync(Func<AuthState, ICloudPlatform> openPlatform, Func<double> clock, float uploadDelay, float maximumUploadDelay) {
            this.openPlatform = openPlatform; this.clock = clock; this.uploadDelay = uploadDelay; this.maximumUploadDelay = Math.Max(uploadDelay, maximumUploadDelay);
            Observe();
            Publish();
            auth = _ => AuthChanged();
            AuthSdk.StateChanged += auth; AuthChanged();
        }
        private void AuthChanged() {
            if (disposed || account == null && !SignedIn) { if (!disposed) Publish(); return; }
            if (account?.IsCurrent == true) return;
            // A running sync notices by itself and releases the account when it ends.
            if (!syncing) Release();
            needsSync = false;
            CheckSoon();
            Publish();
        }
        private static bool SignedIn => AuthSdk.State.Status == AuthStatus.SignedIn && AuthSdk.State.Self != null;
        private void Release() {
            var old = account; account = null;
            if (old == null) return;
            old.Platform.Changed -= CheckSoon;
            old.Dispose();
        }
        internal void CheckSoon() { checkCloud = true; retryAt = 0; retryDelay = 0; }
        internal void Resumed() { if (clock() - lastCheck >= ResumeCheckInterval) CheckSoon(); }

        // The store can be closed and opened again while the pack keeps running.
        private SaveSetStore Observe() {
            var store = DataSdk.Active;
            if (ReferenceEquals(store, observed)) return store;
            if (observed != null) observed.Changed -= Saved;
            observed = store;
            if (store != null) { store.Changed += Saved; Saved(store.Current); }
            return store;
        }
        private void Saved(SaveSet _) {
            lastChange = clock();
            if (firstChange < 0) firstChange = lastChange;
            Publish();
        }
        private bool Unsynced {
            get {
                var local = observed != null && ReferenceEquals(DataSdk.Active, observed) ? observed.Current : null;
                if (local == null || SetCloudSync.Pristine(local)) return false;
                if (!LocalReceiptBook.HasCloud(local.Book)) return true;
                var book = SetCloudBook.Read(local.Book);
                return book.Dirty(local) || !book.Pending.Empty;
            }
        }
        private void Publish() {
            var next = new DataCloudState(syncing, Unsynced, needsSync, lastResult, lastSynced);
            if (next.Same(State)) return;
            State = next;
            var handlers = StateChanged;
            if (handlers == null) return;
            foreach (Action<DataCloudState> handler in handlers.GetInvocationList()) {
                try { handler(next); }
                catch (Exception error) when (error is not OutOfMemoryException) { UnityEngine.Debug.LogException(error); }
            }
        }

        // Called every frame.
        internal void Tick() {
            if (disposed) return;
            Observe();
            if (syncing || !SignedIn || observed == null || needsSync) return;
            double now = clock();
            if (now < retryAt) return;
            bool upload = firstChange >= 0 && (now >= lastChange + uploadDelay || now >= firstChange + maximumUploadDelay) && Unsynced;
            if (upload || checkCloud) _ = SyncAsync(SyncMode.Background, null, default);
        }
        // The app may be stopped at any moment from here. Do not wait for the usual delay.
        internal void Paused() {
            if (!disposed && !syncing && !needsSync && SignedIn && clock() >= retryAt && Unsynced) _ = SyncAsync(SyncMode.Background, null, default);
        }

        internal async Task<Result<DataCloudCode>> SyncAsync(SyncMode mode, Func<IDisposable> beforeDialog, CancellationToken token) {
            var prior = tail;
            var done = new TaskCompletionSource<bool>();
            tail = done.Task;
            try {
                await prior;
                token.ThrowIfCancellationRequested();
                if (disposed) return Fail(DataCloudCode.SessionChanged, "Data.Cloud stopped.");
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
                syncing = true; checkCloud = false; lastCheck = clock();
                double change = lastChange;
                Publish();
                Result<DataCloudCode> result;
                try { result = await RunAsync(mode, beforeDialog, linked.Token); }
                catch (CloudFault fault) { result = Fail(fault); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (OperationCanceledException) { result = Fail(DataCloudCode.SessionChanged, "Data.Cloud stopped."); }
                catch (Exception error) when (error is not OutOfMemoryException) {
                    UnityEngine.Debug.LogException(error);
                    result = Result<DataCloudCode>.Failure(DataCloudCode.Unavailable, new ResultError(nameof(SyncAsync), error.Message, exception: error));
                } finally {
                    syncing = false;
                    if (account != null && (disposed || !account.IsCurrent)) Release();
                }
                Finish(result, change);
                return result;
            } finally { done.TrySetResult(true); }
        }
        private void Finish(Result<DataCloudCode> result, double change) {
            lastResult = result;
            needsSync = result.Code is DataCloudCode.NeedsSync or DataCloudCode.ConflictPending;
            if (result.IsSuccess) {
                retryDelay = 0;
                retryAt = result.Code == DataCloudCode.Synced ? 0 : clock() + uploadDelay;
                if (result.Code == DataCloudCode.Synced) lastSynced = DateTime.UtcNow;
                // Progress saved while the sync ran starts its own delay.
                firstChange = lastChange > change || Unsynced ? lastChange : -1;
            } else if (result.Code is not (DataCloudCode.NeedsSync or DataCloudCode.ConflictPending)) {
                retryDelay = Math.Min(MaximumRetryDelay, Math.Max(RetryDelay, retryDelay * 2));
                retryAt = clock() + retryDelay;
                checkCloud = result.Code != DataCloudCode.Unsupported && result.Code != DataCloudCode.NotConfigured;
            }
            Publish();
        }
        private static Result<DataCloudCode> Fail(DataCloudCode code, string message) => Result<DataCloudCode>.Failure(code, new ResultError(nameof(SyncAsync), message));
        private static Result<DataCloudCode> Fail(CloudFault fault) => Result<DataCloudCode>.Failure(fault.code, new ResultError(nameof(SyncAsync), fault.Message, fault.domain, fault.nativeCode));
        private static Result<DataCloudCode> Synced => Result<DataCloudCode>.Success(DataCloudCode.Synced);

        private async Task<Result<DataCloudCode>> RunAsync(SyncMode mode, Func<IDisposable> beforeDialog, CancellationToken token) {
            var store = Observe();
            if (store == null) return Fail(DataCloudCode.NotReady, "Data is not open.");
            var state = AuthSdk.State;
            if (!SignedIn) return Fail(DataCloudCode.NotSignedIn, "The player is not signed in. Progress stays on this device.");
            if (account?.IsCurrent != true) {
                Release();
                var platform = openPlatform(state);
                if (platform == null) return Fail(DataCloudCode.Unsupported, "This platform has no cloud saves. Progress stays on this device.");
                account = await CloudAccount.OpenAsync(store, platform, state, settings(), token);
                account.Platform.Changed += CheckSoon;
            }
            var current = account;
            var cloud = store.Cloud;
            if (mode != SyncMode.Background) asked = current.Actor.Owner;
            CloudFault writeFault = null;
            // Each pass reads the cloud and takes one step. A save made by the game meanwhile only costs another pass.
            for (int pass = 0; pass < MaximumPasses; ++pass) {
                token.ThrowIfCancellationRequested();
                if (!current.IsCurrent) return Fail(DataCloudCode.SessionChanged, "The player changed during the sync.");
                var flushed = await store.Owner.Wait(store.FlushAsync());
                if (!flushed.IsSuccess) return Local(flushed);
                if (!current.IsCurrent) continue;
                var holder = SetCloudBook.OwnerOf(store.Current);
                if (holder != null && holder != current.Actor.Owner) {
                    if (mode == SyncMode.Background && asked != current.Actor.Owner) {
                        // Without an answer from the cloud, the restart could not switch either.
                        if ((await current.ReadAsync(token))?.Kind is null or SetReadKind.Unknown) return Fail(DataCloudCode.Unavailable, "The cloud did not say whether this player has a save. The game goes on with the progress on this device.");
                        if (!current.IsCurrent) continue;
                        asked = current.Actor.Owner;
                        PlayerChanged?.Invoke();
                    }
                    if (mode == SyncMode.Background) return Fail(DataCloudCode.NeedsSync, "This device still plays another player's progress. Call SyncAsync when the game can reload its data.");
                    // Without a clear answer from the cloud, a new game could hide progress this player has there.
                    var switched = await store.Owner.Wait(store.SwitchAccountAsync(current.Actor.Owner, async () => (await current.ReadAsync(token))?.Kind is not (null or SetReadKind.Unknown)));
                    if (switched.Code == DataCode.RecoveryRequired) return Fail(DataCloudCode.Unavailable, "The cloud did not say whether this player has a save. The game goes on with the progress on this device.");
                    if (!switched.IsSuccess && !Stale(switched)) return Local(switched);
                    continue;
                }
                var remote = await current.ReadAsync(token);
                var plan = await store.Owner.Wait(cloud.PlanAsync(store.Current, remote));
                if (plan.Step == SetSyncStep.Uncertain) plan = await store.Owner.Wait(cloud.ResolveRejectionAsync(store.Current, remote));
                if (plan.Step == SetSyncStep.Conflict) {
                    if (mode == SyncMode.Background) return Fail(DataCloudCode.NeedsSync, "The cloud has other progress. Call SyncAsync when the game can ask the player.");
                    plan = await AskAsync(current, plan, remote, beforeDialog, token);
                    if (plan == null) return Fail(DataCloudCode.ConflictPending, "The player has not chosen a save yet.");
                    mode = SyncMode.Full; // Finish what the player chose before the game continues.
                }
                switch (plan.Step) {
                    case SetSyncStep.Ready: return Synced;
                    case SetSyncStep.Stale: continue;
                    case SetSyncStep.Retry: return Result<DataCloudCode>.Success(DataCloudCode.UploadPending);
                    case SetSyncStep.Uncertain: return Result<DataCloudCode>.Success(DataCloudCode.UploadPending);
                    case SetSyncStep.TooLarge: return Fail(DataCloudCode.TooLarge, "The save is larger than the limit in Data settings.");
                    case SetSyncStep.Invalid: return Fail(DataCloudCode.InvalidCloudSave, "The cloud save does not fit this version of the game.");
                    case SetSyncStep.Download when mode == SyncMode.Background:
                        return Fail(DataCloudCode.NeedsSync, "The cloud has newer progress. Call SyncAsync when the game can reload its data.");
                    case SetSyncStep.Upload when mode == SyncMode.Boot: return Result<DataCloudCode>.Success(DataCloudCode.UploadPending);
                    case SetSyncStep.Upload or SetSyncStep.Download or SetSyncStep.Acknowledge or SetSyncStep.Rejected or SetSyncStep.Reconciled or SetSyncStep.Rebase: break;
                    default: throw new InvalidOperationException("Unexpected sync step " + plan.Step + ".");
                }
                var applied = await store.Owner.Wait(store.ApplyCloudAsync(plan, token));
                if (Stale(applied)) continue;
                if (!applied.IsSuccess) return Local(applied);
                if (plan.Step == SetSyncStep.Rejected && writeFault != null && writeFault.code != DataCloudCode.SessionChanged) return Fail(writeFault);
                if (plan.Step == SetSyncStep.Upload) {
                    // After a dialog the plan rests on a newer read than the one that started this pass.
                    await store.Owner.Wait(store.DispatchPendingAsync(plan, plan.Seen));
                    writeFault = plan.DispatchError as CloudFault;
                } else if (plan.Step is SetSyncStep.Download or SetSyncStep.Acknowledge && !SetCloudBook.Read(store.Current.Book).Dirty(store.Current)) return Synced;
            }
            return Result<DataCloudCode>.Success(DataCloudCode.UploadPending);
        }
        // The game saved in between, or the account changed. The next pass sees which.
        private static bool Stale(Result<DataCode> result) => result.Code is DataCode.StaleLocal or DataCode.StaleMetadata or DataCode.ExternalChange;
        private static Result<DataCloudCode> Local(Result<DataCode> result) => result.Code == DataCode.BudgetExceeded
            ? Fail(DataCloudCode.TooLarge, "The save is larger than the limit in Data settings.")
            : Result<DataCloudCode>.Failure(DataCloudCode.LocalError, new ResultError(nameof(SyncAsync), result.ToString(), exception: result.Error.Exception));

        private static async Task<SetCloudSync.Decision> AskAsync(CloudAccount account, SetCloudSync.Decision conflict, SetCloudSync.Remote remote,
            Func<IDisposable> beforeDialog, CancellationToken token) {
            var store = account.Store;
            var info = account.LastRead.copies;
            DataCloudCopy[] copies;
            if (remote.Branches == null) copies = new[] { new DataCloudCopy(remote.Value, info[0].savedUtc, info[0].device, true) };
            else {
                var issues = store.Cloud.ConflictIssues(remote);
                if (issues == null) return new SetCloudSync.Decision(SetSyncStep.Stale);
                copies = issues.Select((issue, i) => new DataCloudCopy(remote.Branches[i].Value, info[i].savedUtc, info[i].device, issue == null)).ToArray();
            }
            DataCloudChoice choice;
            using (beforeDialog?.Invoke()) {
                try { choice = await ConflictPresenter.ChooseAsync(new DataCloudConflict(new DataCloudCopy(store.Current, store.WrittenUtc, null, true), copies), token); }
                catch (Exception error) when (error is not (OperationCanceledException or CloudFault or OutOfMemoryException)) {
                    UnityEngine.Debug.LogException(error);
                    throw new CloudFault(DataCloudCode.ViewError, error.Message);
                }
            }
            if (choice.IsLater) return null;
            if (!choice.IsThisDevice && (choice.CloudIndex >= copies.Length || !copies[choice.CloudIndex].IsAvailable)) throw new CloudFault(DataCloudCode.ViewError, "The dialog returned a save that cannot be used.");
            if (!account.IsCurrent) return new SetCloudSync.Decision(SetSyncStep.Stale);
            // The dialog may have been open for minutes. Apply the choice only to what the player saw.
            var fresh = await account.ReadAsync(token);
            var picked = choice.IsThisDevice ? SetChoice.KeepLocal : SetChoice.TakeRemote;
            // Autosaves under an open dialog do not make the player answer twice.
            if (!ReferenceEquals(conflict.Local, store.Current)) conflict = new SetCloudSync.Decision(SetSyncStep.Conflict, store.Current, conflict.Seen, store.Cloud.Book(store.Current));
            return remote.Branches == null ? store.Cloud.Resolve(conflict, store.Current, fresh, picked)
                : await store.Owner.Wait(store.Cloud.ResolveBranchesAsync(conflict, store.Current, fresh, picked, choice.IsThisDevice ? -1 : choice.CloudIndex));
        }
        // Editor simulation: this device's progress as another device would have uploaded it.
        internal (string filename, string player, byte[] bytes) SealAsOtherDevice() {
            if (account?.IsCurrent != true) throw new InvalidOperationException("Sign in and let Data.Cloud sync once first.");
            var local = account.Store.Current;
            return (account.Filename, account.Player, account.Actor.Codec.Seal(new SaveSet(Guid.NewGuid(), checked(local.Revision + 1), local.Parts.Values, Array.Empty<byte>())));
        }
        public void Dispose() {
            if (disposed) return;
            disposed = true;
            AuthSdk.StateChanged -= auth;
            if (observed != null) observed.Changed -= Saved;
            lifetime.Cancel();
            if (!syncing) Release();
            StateChanged = null;
        }
    }
}