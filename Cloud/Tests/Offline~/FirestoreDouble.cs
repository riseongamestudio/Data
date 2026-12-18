﻿#if RISEON_DATA_FIRESTORE_OFFLINE_TESTS
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace Firebase.Firestore {
    // Offline API double only. No Firebase SDK, initialization or network exists here.
    public enum Source { Server }
    public sealed class SnapshotMetadata { public bool IsFromCache, HasPendingWrites; }
    public sealed class DocumentSnapshot {
        public bool Exists; public SnapshotMetadata Metadata = new();
        public Dictionary<string,object> Fields = new();
        public Dictionary<string,object> ToDictionary() => new(Fields);
    }
    public sealed class FirebaseFirestore {
        public readonly Dictionary<string,DocumentSnapshot> Rows = new();
        public int DocumentAccesses;
        public DocumentReference Document(string path) { DocumentAccesses++; return new(this,path); }
        public Task<T> RunTransactionAsync<T>(Func<Transaction,Task<T>> body) => body(new Transaction());
    }
    public sealed class DocumentReference {
        internal readonly FirebaseFirestore Db;
        public readonly string Path;
        public DocumentReference(FirebaseFirestore db,string path) { Db=db;Path=path; }
        public CollectionReference Collection(string name) => new(Db,Path+"/"+name);
        public Task<DocumentSnapshot> GetSnapshotAsync(Source source) => Task.FromResult(Db.Rows.TryGetValue(Path,out var x) ? x : new DocumentSnapshot());
    }
    public sealed class CollectionReference {
        readonly FirebaseFirestore db; readonly string path;
        public CollectionReference(FirebaseFirestore db,string path) {this.db=db;this.path=path;}
        public DocumentReference Document(string id) => new(db,path+"/"+id);
    }
    public sealed class Transaction {
        public Task<DocumentSnapshot> GetSnapshotAsync(DocumentReference doc) => doc.GetSnapshotAsync(Source.Server);
        public void Set(DocumentReference doc,Dictionary<string,object> fields) => doc.Db.Rows[doc.Path]=new DocumentSnapshot { Exists=true,Fields=new(fields) };
    }
}

#endif