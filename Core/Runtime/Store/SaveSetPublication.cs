using System;
using RiseOn.Core;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data {
    // One durable queue for local edits, cloud book mutations and complete replacements.
    // The host owns authentication lifecycle. This bridge never creates a provider.
    internal sealed partial class SaveSetStore {
        internal SetCloudSync Cloud { get; }
        private void PublishChanges(SaveSet previous, IReadOnlyDictionary<Guid, string> causes, string replacementCause) {
            var changes = new List<DataChange>();
            foreach (var row in live.Parts) {
                if (previous.Parts.TryGetValue(row.Key, out var prior) && ReferenceEquals(row.Value, prior)) continue;
                var key = catalog.Key(row.Key);
                if (key != null) changes.Add(new DataChange(key, versions[row.Key], live.Version, replacementCause ?? causes[row.Key]));
            }
            Notify();
            foreach (var change in changes) DataSdk.Raise(this, change);
        }

        internal async Task<Result<DataCode>> ApplyCloudAsync(SetCloudSync.Decision plan, CancellationToken token = default) {
            Check();
            if (!Ready) return DataResults.Of(DataCode.NotReady, DataPhase.Catalog);
            if (plan == null || plan.Book == null || plan.Local == null || plan.Step == SetSyncStep.Conflict)
                return DataResults.Of(DataCode.InvalidModel, DataPhase.Metadata);
            var content = plan.Replacement != null;
            var phase = content ? DataPhase.Promote : DataPhase.Metadata;
            var stale = content ? DataCode.StaleLocal : DataCode.StaleMetadata;
            if (token.IsCancellationRequested) return DataResults.Of(DataCode.Canceled, phase);
            if (plan.Local != live || plan.Written != null || !Cloud.OwnsDecision(plan)) return DataResults.Of(stale, phase);
            string cause = plan.Step switch {
                SetSyncStep.Download => "Data.Cloud.Import",
                SetSyncStep.Merge => "Data.Cloud.Merge",
                _ => null
            };
            if (content != (cause != null)) return DataResults.Of(DataCode.InvalidModel, phase);
            Task<SaveSetWriter.Outcome> accepted;
            try { accepted = Cloud.Persist(plan, writer); }
            catch (InvalidOperationException error) { return DataResults.Of(stale, phase, error: error); }
            // Once admitted, track the actual disk result even if the caller cancels or
            // the actor changes. Never suppress a durable snapshot or transfer its owner.
            var result = await PublishInOrder(accepted, Guid.Empty, cause);
            Check();
            return result;
        }

        // This device plays the save of another account. Puts that save aside and opens the one `account` left here,
        // or a new game. RecoveryRequired: the account left nothing here and may have a save elsewhere, so nothing changed.
        internal async Task<Result<DataCode>> SwitchAccountAsync(string account, Func<Task<bool>> mayStartNew) {
            Check();
            if (!Ready) return DataResults.Of(DataCode.NotReady, DataPhase.Catalog);
            var basis = live;
            var previous = SetCloudBook.OwnerOf(basis);
            if (previous == null || previous == account) return DataResults.Of(DataCode.StaleLocal, DataPhase.Version);
            SaveSet next;
            try {
                next = await Owner.Wait(Task.Run(() => file.Aside(account)));
                Check();
                if (next != null) next = catalog.Validate(next);
            } catch (Exception error) { return Failure(error, DataPhase.Read, DataCode.ReadFailed); }
            if (next == null) {
                if (!await Owner.Wait(mayStartNew())) return DataResults.Of(DataCode.RecoveryRequired, DataPhase.Read, detail: "This account has no save on this device.");
                Check();
                try { next = catalog.Defaults().WithBook(SetCloudBook.Bind(account).Encode()); }
                catch (Exception error) { return Failure(error, DataPhase.Capture, DataCode.InvalidModel); }
            }
            if (!Ready || !catalog.Current || !ReferenceEquals(basis, live)) return DataResults.Of(DataCode.StaleLocal, DataPhase.Version);
            return await PublishInOrder(writer.Replace(basis, next, previous), Guid.Empty, "Data.Cloud.Account");
        }

        internal Task<SetSyncStep> DispatchPendingAsync(SetCloudSync.Decision plan, SetCloudSync.Remote fresh) {
            Check();
            // Do not dispatch an obsolete generation while a newer save is queued but
            // its durable result has not yet reached the owner context.
            if (!Ready || !published.IsCompletedSuccessfully || !Cloud.OwnsDecision(plan))
                return Task.FromResult(SetSyncStep.Stale);
            return Cloud.DispatchAsync(plan, live, fresh);
        }
    }
}