﻿using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data {
    // One durable queue for local edits, cloud book mutations and complete replacements.
    // The host owns authentication lifecycle. This bridge never creates a provider.
    internal sealed partial class SaveSetStore {
        internal SetCloudSync Cloud { get; }
        private readonly Dictionary<Guid, (string cause, DataCode code)> provenance = new();
        private readonly List<Watch> watchers = new();

        private sealed class Watch : IDisposable {
            private SaveSetStore owner;
            private readonly Action<DataChange> observer;
            internal readonly List<Guid> Keys;
            private readonly Func<SaveSetStore, bool> authorized;
            internal Watch(SaveSetStore owner, List<Guid> keys, Action<DataChange> observer, Func<SaveSetStore, bool> authorized) {
                this.owner = owner;
                this.authorized = authorized;
                Keys = keys;
                this.observer = observer;
            }
            // The principal predicate itself can pump callbacks, including disposal.
            private bool Attached() {
                var store = owner;
                if (store != null && (authorized == null || authorized(store)) && owner == store) return true;
                Dispose();
                return false;
            }
            internal bool Deliver(DataChange change) {
                if (!Attached()) return false;
                var store = owner;
                try { observer(change); }
                catch (Exception error) { store.ReportObserver(change.Slot, error); }
                return Attached();
            }
            internal void Detach() => owner = null;
            public void Dispose() {
                if (owner == null) return;
                owner.Check();
                owner.watchers.Remove(this);
                Detach();
            }
        }
        private void ReleaseSubscriptions() {
            foreach (var watch in watchers) watch.Detach();
            watchers.Clear();
            provenance.Clear();
        }
        private void ReportObserver(Guid id, Exception error) {
            var handlers = ObserverError;
            if (handlers == null) return;
            var issue = new DataResult(DataCode.InvalidModel, DataPhase.Observer, id, error);
            foreach (Action<DataResult> handler in handlers.GetInvocationList()) {
                try { handler(issue); }
                catch (Exception) { /* A failed reporter cannot roll back a commit. */ }
            }
        }
        private DataChange Change(Guid id) {
            var last = provenance[id];
            return new DataChange(id, versions[id], live.Version, last.cause, last.code);
        }
        internal IDisposable ObserveChanges(IEnumerable<DataKey> keys, Action<DataChange> observer) =>
            ObserveChanges(keys, observer, null);
        internal IDisposable ObserveChanges(IEnumerable<DataKey> keys, Action<DataChange> observer, Func<SaveSetStore, bool> authorized) {
            Check();
            if (!Ready) throw new InvalidOperationException("Boot Data before observing changes.");
            if (keys == null || observer == null) throw new ArgumentNullException();
            var ids = new List<Guid>();
            var seen = new HashSet<Guid>();
            foreach (var key in keys) {
                if (!catalog.Has(key)) throw new ArgumentException("Unknown catalog key.");
                if (seen.Add(key.Id)) ids.Add(key.Id);
            }
            // Caller-supplied enumeration may run arbitrary code, including shutdown.
            if ((authorized != null && !authorized(this)) || !Ready)
                throw new InvalidOperationException("Data session changed during registration.");
            var watch = new Watch(this, ids, observer, authorized);
            watchers.Add(watch);
            // Synchronous replay is one immutable view. Any write admitted by a replay
            // callback must publish after the complete replay, even on synchronous IO.
            var replay = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            published = Task.WhenAll(published, replay.Task);
            try {
                foreach (var id in ids)
                    if (!watch.Deliver(Change(id))) throw new InvalidOperationException("Data session changed during replay.");
                return watch;
            } catch {
                watch.Dispose();
                throw;
            } finally { replay.TrySetResult(true); }
        }

        private void PublishChanges(SaveSet previous, IReadOnlyDictionary<Guid, string> causes, string replacementCause) {
            var changes = new Dictionary<Guid, DataChange>();
            foreach (var row in live.Parts) {
                if (previous.Parts.TryGetValue(row.Key, out var prior) && ReferenceEquals(row.Value, prior)) continue;
                var cause = replacementCause ?? causes[row.Key];
                provenance[row.Key] = (cause, DataCode.Loaded);
                changes.Add(row.Key, Change(row.Key));
            }
            // Capture membership before user code. A new subscription receives a replay
            // of this generation, never an additional notification for that generation.
            var listeners = watchers.ToArray();
            Notify();
            foreach (var watch in listeners)
                foreach (var id in watch.Keys)
                    if (changes.TryGetValue(id, out var change)) watch.Deliver(change);
        }

        internal async Task<DataResult> ApplyCloudAsync(SetCloudSync.Decision plan, CancellationToken token = default) {
            Check();
            if (!Ready) return new DataResult(DataCode.NotInitialized, DataPhase.Catalog);
            if (plan == null || plan.Book == null || plan.Local == null || plan.Step == SetSyncStep.Conflict)
                return new DataResult(DataCode.InvalidModel, DataPhase.Metadata);
            var content = plan.Replacement != null;
            var phase = content ? DataPhase.Promote : DataPhase.Metadata;
            var stale = content ? DataCode.StaleLocal : DataCode.StaleMetadata;
            if (token.IsCancellationRequested) return new DataResult(DataCode.Canceled, phase);
            if (plan.Local != live || plan.Written != null || !Cloud.OwnsDecision(plan)) return new DataResult(stale, phase);
            string cause = plan.Step switch {
                SetSyncStep.Download => "Data.Cloud.Import",
                SetSyncStep.Merge => "Data.Cloud.Merge",
                _ => null
            };
            if (content != (cause != null)) return new DataResult(DataCode.InvalidModel, phase);
            Task<SaveSetWriter.Outcome> accepted;
            try { accepted = Cloud.Persist(plan, writer); }
            catch (InvalidOperationException error) { return new DataResult(stale, phase, error: error); }
            // Once admitted, track the actual disk result even if the caller cancels or
            // the actor changes. Never suppress a durable snapshot or transfer its owner.
            var result = await PublishInOrder(accepted, Guid.Empty, cause);
            Check();
            if (result.Code == DataCode.CommittedLocal && !Cloud.OwnsDecision(plan))
                return new DataResult(result.Code, result.Phase,
                    detail: "Committed locally for the prior session. Reconcile before any further cloud action.");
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