﻿using System;
using System.Collections.Generic;
using System.Linq;
namespace RiseOn.Data.Cloud {
    public enum DataCloudCode { Ready, AcceptedBySdk, NotInitialized, NotAuthenticated, Busy, NeedsSafeSync, ConflictPending, OwnerMismatch, StaleLocal, StaleContext, InvalidCandidate, TooLarge, Offline, Quota, Unavailable, Configuration, LocalError, ReceiptFailed, UnknownOutcome, ViewError, Canceled, Unsupported }
    public enum DataCloudPhase { Boot, Identity, Read, Decode, Choose, Import, Preflight, Pending, Dispatch, Receipt, Lifecycle, Observer }
    public sealed class DataCloudResult {
        public Guid Slot { get; }
        public DataCloudCode Code { get; }
        public DataCloudPhase Phase { get; }
        public string Platform { get; }
        public string VendorDomain { get; }
        public string VendorCode { get; }
        public string Detail { get; }
        public bool RemoteAccepted { get; }
        public bool Succeeded => Code is DataCloudCode.Ready or DataCloudCode.AcceptedBySdk;
        internal DataCloudResult(Guid slot, DataCloudCode code, DataCloudPhase phase, string detail = null, string platform = null, string domain = null, string vendorCode = null, bool accepted = false) {
            Slot = slot; Code = code; Phase = phase; Detail = detail; Platform = platform; VendorDomain = domain; VendorCode = vendorCode; RemoteAccepted = accepted;
        }
        public override string ToString() { return $"{Code} / {Phase} / {Slot:N}: {Detail} ({VendorDomain}/{VendorCode})"; }
    }
    public sealed class SyncResult {
        public IReadOnlyList<DataCloudResult> Keys { get; }
        public bool Succeeded => Keys.All(value => value.Succeeded);
        internal SyncResult(IEnumerable<DataCloudResult> keys) { Keys = Array.AsReadOnly(keys.ToArray()); }
        public override string ToString() => string.Join("\n", Keys.Select(value => value.ToString()));
    }
    public sealed class DataCloudChange {
        public Guid Slot { get; }
        public bool Dirty { get; }
        public bool NeedsSafeSync { get; }
        /// <summary>Whole-set choice remains unresolved or deferred for this owner. Independent of the latest Result code; local Save does not settle it.</summary>
        public bool ConflictPending { get; }
        public DataCloudResult Result { get; }
        public long Version { get; }
        /// <summary>Durable unresolved whole-set cloud attempt; never cleared by a timeout.</summary>
        public bool Pending { get; }
        /// <summary>Local whole-set content identity. Slot is Guid.Empty for whole-set events.</summary>
        public Guid Checkpoint { get; }
        internal DataCloudChange(Guid slot, bool dirty, bool safe, bool deferred, DataCloudResult result, long version, bool pending = false, Guid checkpoint = default) { Pending = pending; Checkpoint = checkpoint; Slot = slot; Dirty = dirty; NeedsSafeSync = safe; ConflictPending = deferred; Result = result; Version = version; }
    }
}