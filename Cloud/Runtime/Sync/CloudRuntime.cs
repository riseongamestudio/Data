﻿using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data.Cloud {
    // One released Core owner. Never reacquire a replacement store from a late callback.
    internal sealed class CloudRuntime : IDisposable {
        private readonly SaveSetStore store;
        private readonly DataOwnerLease lease;
        private readonly RecoveryBinding binding;
        private readonly Func<bool> owns;
        private readonly List<Subscription> observers = new();
        private readonly Queue<DataCloudChange> delivery = new();
        private readonly SynchronizationContext context = SynchronizationContext.Current;
        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private SaveSet seen;
        private bool disposed, publishing;
        private readonly CancellationTokenSource lifetime = new();
        private readonly CancellationToken lifetimeToken;
        internal CancellationToken Lifetime => lifetimeToken;
        internal bool Deferred { get; private set; }
        internal void Defer() { Deferred = true; }
        private long version;
        private DataCloudResult result;
        internal DataCloudChange State { get; private set; }
        internal string ObserverError { get; private set; }
        internal bool IsCurrent => !disposed && owns() && lease.IsCurrent && !disposed && owns();
        internal CloudRuntime(SaveSetStore store, RecoveryBinding binding, Func<bool> owns) {
            lifetimeToken = lifetime.Token;
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            this.binding = binding;
            this.owns = owns ?? throw new ArgumentNullException(nameof(owns));
            lease = DataSdk.AcquireOwnerLease() ?? throw new InvalidOperationException("No released Data owner.");
            store.Changed += Changed;
            result = new DataCloudResult(default, binding == null ? DataCloudCode.Unsupported : DataCloudCode.NeedsSafeSync,
                DataCloudPhase.Boot, "Whole-save-set session released. Synchronize only at an explicit safe checkpoint.");
            Refresh(true);
        }
        private void Changed(SaveSet _) => Refresh();
        internal void Tick() { if (!disposed) Refresh(); }
        internal IReadOnlyList<(string Name, string Json)> DescribeLocal() {
            if (!IsCurrent) throw new InvalidOperationException("No current whole-set owner.");
            var rows = new List<(string, string)>();
            foreach (var key in DataCatalog.Keys) {
                var snapshot = lease.Read(key);
                if (!IsCurrent) throw new InvalidOperationException("The original whole-set owner retired.");
                rows.Add((key.Name, snapshot.IsSuccess && snapshot.Bytes != null ? Encoding.UTF8.GetString(snapshot.Bytes) : snapshot.Code.ToString()));
            }
            return rows.AsReadOnly();
        }
        internal void Refresh(bool force = false) {
            if (!IsCurrent) { Dispose(); return; }
            var value = store.Current;
            if (!force && ReferenceEquals(value, seen)) return;
            seen = value;
            var owned = LocalReceiptBook.HasCloud(value.Book);
            var book = owned ? SetCloudBook.Read(value.Book) : null;
            var dirty = book == null || book.Dirty(value);
            var pending = book != null && !book.Pending.Empty;
            if (dirty && result.Code == DataCloudCode.Ready)
                result = new DataCloudResult(default, DataCloudCode.NeedsSafeSync, DataCloudPhase.Preflight);
            State = new DataCloudChange(default, dirty, dirty || pending || result.Code != DataCloudCode.Ready,
                Deferred || result.Code == DataCloudCode.ConflictPending, result, ++version, pending, value.Version);
            Publish(State);
        }
        internal void Complete(SyncResult outcome) {
            if (!IsCurrent) { Dispose(); return; }
            result = outcome.Keys.Single();
            // A choice or SDK acceptance alone cannot settle the whole set. Keep
            // suppression across every failed/canceled retry until exact reconciliation.
            if (result.Code == DataCloudCode.Ready) Deferred = false;
            Refresh(true);
        }
        internal void Reconnect() {
            if (!IsCurrent) { Dispose(); return; }
            if (Deferred) { Refresh(true); return; }
            result = new DataCloudResult(default, binding == null ? DataCloudCode.Unsupported : DataCloudCode.NeedsSafeSync,
                DataCloudPhase.Lifecycle, "Connectivity/resume changed. Reconcile at a safe checkpoint.");
            Refresh(true);
        }
        internal async Task<DataCloudResult> PauseAsync() {
            if (!IsCurrent) return new DataCloudResult(default, DataCloudCode.StaleContext, DataCloudPhase.Lifecycle);
            try {
                var flushed = await store.Owner.Wait(store.PauseAsync());
                if (!IsCurrent) return new DataCloudResult(default, DataCloudCode.StaleContext, DataCloudPhase.Lifecycle);
                if (Deferred && flushed.IsSuccess) { Refresh(true); return result; }
                result = new DataCloudResult(default, flushed.IsSuccess ? DataCloudCode.NeedsSafeSync : DataCloudCode.LocalError,
                    DataCloudPhase.Lifecycle, flushed.Code.ToString());
                Refresh(true);
                return result;
            } catch (Exception error) when (!(error is OutOfMemoryException)) {
                var failed = new DataCloudResult(default, DataCloudCode.LocalError, DataCloudPhase.Lifecycle, error.GetType().Name);
                if (IsCurrent) { result = failed; Refresh(true); }
                return failed;
            }
        }
        internal IDisposable Observe(Action<DataCloudChange> callback) {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            Refresh();
            var item = new Subscription(this, callback);
            if (!disposed) observers.Add(item);
            if (publishing) item.Deliver(State);
            else {
                publishing = true;
                try { item.Deliver(State); }
                finally { publishing = false; Drain(); }
            }
            return item;
        }
        private void Publish(DataCloudChange value) {
            delivery.Enqueue(value);
            Drain();
        }
        private void Drain() {
            if (publishing) return;
            publishing = true;
            try {
                while (delivery.Count != 0) {
                    var next = delivery.Dequeue();
                    // Retirement during a callback fences the remainder of older queued states.
                    if (!disposed || ReferenceEquals(next, State))
                        foreach (var item in observers.ToArray()) {
                            if (disposed && !ReferenceEquals(next, State)) break;
                            item.Deliver(next);
                        }
                }
            } finally {
                publishing = false;
                if (disposed) foreach (var item in observers.ToArray()) item.Dispose();
            }
        }
        private void Remove(Subscription item) {
            if (Thread.CurrentThread.ManagedThreadId == thread && ReferenceEquals(SynchronizationContext.Current, context)) observers.Remove(item);
            else context.Post(_ => observers.Remove(item), null);
        }
        public void Dispose() {
            if (disposed) return;
            disposed = true;
            // A view's user cancellation callback cannot prevent retirement of the
            // original lease, subscriptions and native/custom presentation owner.
            try { lifetime.Cancel(); }
            catch (Exception error) when (!(error is OutOfMemoryException)) { ObserverError = error.GetType().Name; }
            finally { lifetime.Dispose(); }
            store.Changed -= Changed;
            lease.Dispose();
            var prior = State;
            State = new DataCloudChange(default, prior?.Dirty ?? false, true, false,
                new DataCloudResult(default, DataCloudCode.StaleContext, DataCloudPhase.Identity, "The original whole-set owner retired."),
                ++version, prior?.Pending ?? false, prior?.Checkpoint ?? default);
            Publish(State);
        }
        private sealed class Subscription : IDisposable {
            private readonly CloudRuntime owner;
            private readonly Action<DataCloudChange> callback;
            private long delivered;
            private int disposed;
            internal Subscription(CloudRuntime owner, Action<DataCloudChange> callback) { this.owner = owner; this.callback = callback; }
            internal void Deliver(DataCloudChange value) {
                if (Volatile.Read(ref disposed) != 0 || value == null || delivered >= value.Version) return;
                delivered = value.Version;
                try { callback(value); }
                catch (Exception error) when (!(error is OutOfMemoryException)) { owner.ObserverError = error.GetType().Name; }
            }
            public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) == 0) owner.Remove(this); }
        }
    }
}