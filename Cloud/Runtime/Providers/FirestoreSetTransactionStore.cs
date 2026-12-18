﻿#if RISEON_DATA_FIRESTORE
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Firebase.Firestore;

namespace RiseOn.Data.Cloud {
    // Optional compile-time adapter to the installed PUBLIC managed SDK.
    // No DefaultInstance, initialization, credentials, native calls or account work
    // occur on type load. The host must supply a configured instance and verified UID.
    internal sealed class FirestoreSetTransactionStore : ISetTransactionStore {
        private readonly FirebaseFirestore database;
        private readonly DocumentReference root;
        internal FirestoreSetTransactionStore(FirebaseFirestore database, string verifiedUid, SetAuthorityPartition partition) {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
            if (partition == null) throw new ArgumentNullException(nameof(partition));
            if (string.IsNullOrWhiteSpace(verifiedUid) || verifiedUid.Length > 128 || verifiedUid.Contains("/") ||
                verifiedUid == "." || verifiedUid == "..") throw new ArgumentException("Invalid verified route.");
            // Route includes the exact authority namespace, owner, game and key.
            // UID is independently verified by the host; this hash is routing only.
            root = database.Document("riseonDataAccounts/" + verifiedUid + "/sets/" + partition.Route);
        }
        private DocumentReference Record(string record) {
            if (record != "head" && !(record != null && record.StartsWith("attempt-", StringComparison.Ordinal) &&
                record.Length == 40 && Guid.TryParseExact(record.Substring(8), "N", out _)))
                throw new InvalidDataException("Invalid authority record route.");
            return root.Collection("records").Document(record);
        }
        public async Task<string> ReadServerAsync(string record) {
            var snapshot = await Record(record).GetSnapshotAsync(Source.Server);
            if (snapshot.Metadata.IsFromCache || snapshot.Metadata.HasPendingWrites)
                throw new InvalidDataException("Non-authoritative Firestore snapshot.");
            return Wire(snapshot);
        }
        private static string Wire(DocumentSnapshot snapshot) {
            if (!snapshot.Exists) return null;
            var fields = snapshot.ToDictionary();
            if (fields.Count != 1 || !fields.TryGetValue("wire", out var value) || !(value is string wire))
                throw new InvalidDataException("Invalid Firestore record schema.");
            return wire;
        }
        public Task<T> RunAsync<T>(Func<ISetTransaction, Task<T>> body) =>
            database.RunTransactionAsync(tx => body(new Port(this, tx)));
        private sealed class Port : ISetTransaction {
            private readonly FirestoreSetTransactionStore store;
            private readonly Transaction transaction;
            private bool writing;
            internal Port(FirestoreSetTransactionStore store, Transaction transaction) { this.store = store; this.transaction = transaction; }
            public async Task<string> GetAsync(string record) {
                if (writing) throw new InvalidOperationException("Firestore transaction reads must precede writes.");
                return Wire(await transaction.GetSnapshotAsync(store.Record(record)));
            }
            public void Set(string record, string wire) {
                if (wire == null) throw new ArgumentNullException(nameof(wire));
                writing = true;
                transaction.Set(store.Record(record), new Dictionary<string, object> { { "wire", wire } });
            }
        }
    }
}
#endif