﻿using System;
using System.Threading;

namespace RiseOn.Data {
    /// <summary>Read-only lifetime fence for a released whole-save-set session.</summary>
    public sealed class DataOwnerLease : IDisposable {
        private readonly SaveSetStore store;
        private readonly SaveSetOwner owner;
        private readonly Thread thread = Thread.CurrentThread;
        private readonly SynchronizationContext context = SynchronizationContext.Current;
        private bool disposed;

        internal DataOwnerLease(SaveSetStore store, SaveSetOwner owner) {
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        }

        /// <summary>True only while this lease still belongs to the active owner generation.</summary>
        public bool IsCurrent => !disposed && ReferenceEquals(Thread.CurrentThread, thread) &&
            ReferenceEquals(SynchronizationContext.Current, context) &&
            ReferenceEquals(DataSdk.SessionOwner, owner) && DataSdk.StillActive(store);

        /// <summary>Reads detached authenticated model bytes without opening a writer.</summary>
        public CommittedSnapshot Read(DataKey key) {
            if (!IsCurrent) return new CommittedSnapshot(new DataResult(DataCode.ExternalChange, DataPhase.Version, key?.Id ?? default), null);
            var snapshot = store.SnapshotCurrent(key);
            return IsCurrent ? snapshot : new CommittedSnapshot(new DataResult(DataCode.ExternalChange, DataPhase.Version, key?.Id ?? default), null);
        }

        public void Dispose() { disposed = true; }
    }
}