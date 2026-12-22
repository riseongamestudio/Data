using System;
using RiseOn.Core;

namespace RiseOn.Data.Cloud {
    /// <summary>What a settings screen or a cloud icon needs to know. Immutable.</summary>
    public sealed class DataCloudState {
        public bool IsSyncing { get; }
        /// <summary>This device has progress the cloud has not confirmed.</summary>
        public bool HasUnsyncedProgress { get; }
        /// <summary>The cloud holds other progress. Call SyncAsync at a safe moment, such as the main menu.</summary>
        public bool NeedsSync { get; }
        /// <summary>Null until the first sync ends.</summary>
        public Result<DataCloudCode> LastResult { get; }
        public DateTime? LastSyncedUtc { get; }
        internal DataCloudState(bool syncing, bool unsynced, bool needsSync, Result<DataCloudCode> result, DateTime? synced) {
            IsSyncing = syncing; HasUnsyncedProgress = unsynced; NeedsSync = needsSync; LastResult = result; LastSyncedUtc = synced;
        }
        internal bool Same(DataCloudState other) => other != null && IsSyncing == other.IsSyncing && HasUnsyncedProgress == other.HasUnsyncedProgress &&
            NeedsSync == other.NeedsSync && ReferenceEquals(LastResult, other.LastResult) && LastSyncedUtc == other.LastSyncedUtc;
        public override string ToString() => $"syncing={IsSyncing}, unsynced={HasUnsyncedProgress}, needsSync={NeedsSync}, last={LastResult?.ToString() ?? "none"}";
    }
}