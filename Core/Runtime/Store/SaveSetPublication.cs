﻿using System;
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