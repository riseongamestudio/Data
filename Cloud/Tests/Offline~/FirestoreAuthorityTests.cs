﻿#if RISEON_DATA_FIRESTORE && RISEON_DATA_FIRESTORE_OFFLINE_TESTS
using System;
using System.Linq;
using System.Threading.Tasks;
using Firebase.Firestore;
using NUnit.Framework;
using RiseOn.Data;

namespace RiseOn.Data.Cloud.Tests {
    // Linked only by the offline test job; never a production backend.
    public sealed class FirestoreAuthorityTests {
        private static readonly Guid Game = new Guid("aa000001-0000-0000-0000-000000000001");
        private static readonly Guid Key = new Guid("aa000002-0000-0000-0000-000000000002");
        private static readonly string Owner = Convert.ToBase64String(new byte[32]);
        private static SetAuthorityPartition Partition(string authority = "authority-A", string owner = null,
            Guid? game = null, Guid? key = null) => new SetAuthorityPartition(authority, owner ?? Owner, game ?? Game, key ?? Key);

        [Test] public async Task AuthorityFenceCannotContaminateAnotherAuthority() {
            var db = new FirebaseFirestore();
            var a = Partition(); var b = Partition("authority-B");
            var sa = new FirestoreSetTransactionStore(db, "verified-uid", a);
            var sb = new FirestoreSetTransactionStore(db, "verified-uid", b);
            var pa = new TransactionalSetProvider(sa, a.Scope, Owner, 65536, () => true);
            var pb = new TransactionalSetProvider(sb, b.Scope, Owner, 65536, () => true);
            var attempt = Guid.NewGuid(); var payload = new SetHead(Guid.NewGuid(), SetHead.Hash(new byte[] { 1 }));
            Assert.That(await pb.PermanentlyRejectedAsync(Owner, attempt, payload), Is.True);
            Assert.That(await pa.PermanentlyRejectedAsync(Owner, attempt, payload), Is.True);
            Assert.That(await pb.PermanentlyRejectedAsync(Owner, attempt, payload), Is.True);
            Assert.That(db.Rows.Count, Is.EqualTo(2));
            Assert.That(db.Rows.Keys.Any(p => p.Contains("/sets/" + a.Route + "/records/attempt-")), Is.True);
            Assert.That(db.Rows.Keys.Any(p => p.Contains("/sets/" + b.Route + "/records/attempt-")), Is.True);
        }

        [TestCase("authority")] [TestCase("owner")] [TestCase("game")] [TestCase("key")] [TestCase("uid")]
        public async Task HeadAndAttemptNamespacesAreIsolated(string dimension) {
            var db = new FirebaseFirestore(); var a = Partition();
            var b = Partition(dimension == "authority" ? "authority-B" : "authority-A",
                dimension == "owner" ? Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray()) : Owner,
                dimension == "game" ? Guid.NewGuid() : Game, dimension == "key" ? Guid.NewGuid() : Key);
            var sa = new FirestoreSetTransactionStore(db, "verified-uid", a);
            var sb = new FirestoreSetTransactionStore(db, dimension == "uid" ? "other-uid" : "verified-uid", b);
            var attempt = "attempt-" + Guid.NewGuid().ToString("N");
            await sa.RunAsync(tx => { tx.Set("head", "head-A"); tx.Set(attempt, "attempt-A"); return Task.FromResult(true); });
            Assert.That(await sb.ReadServerAsync("head"), Is.Null);
            Assert.That(await sb.ReadServerAsync(attempt), Is.Null);
            await sb.RunAsync(tx => { tx.Set("head", "head-B"); tx.Set(attempt, "attempt-B"); return Task.FromResult(true); });
            var reopened = new FirestoreSetTransactionStore(db, "verified-uid", Partition());
            Assert.That(await reopened.ReadServerAsync("head"), Is.EqualTo("head-A"));
            Assert.That(await reopened.ReadServerAsync(attempt), Is.EqualTo("attempt-A"));
            Assert.That(await sb.ReadServerAsync("head"), Is.EqualTo("head-B"));
            Assert.That(await sb.ReadServerAsync(attempt), Is.EqualTo("attempt-B"));
            Assert.That(db.Rows.Count, Is.EqualTo(4));
        }

        [Test] public void MissingConstructorInputsFailBeforeDocumentAccess() {
            var db = new FirebaseFirestore();
            Assert.Throws<ArgumentNullException>(() => new FirestoreSetTransactionStore(null, "verified-uid", Partition()));
            Assert.Throws<ArgumentNullException>(() => new FirestoreSetTransactionStore(db, "verified-uid", null));
            Assert.That(db.Rows.Count, Is.Zero);
            Assert.That(db.DocumentAccesses, Is.Zero);
        }

        [TestCase(null)] [TestCase("")] [TestCase(" ")] [TestCase(".")] [TestCase("..")] [TestCase("a/b")]
        public void InvalidVerifiedUidIsRejected(string uid) {
            var db = new FirebaseFirestore();
            Assert.Throws<ArgumentException>(() => new FirestoreSetTransactionStore(db, uid, Partition()));
            Assert.That(db.DocumentAccesses, Is.Zero);
        }

        [Test] public void VerifiedUidLengthBoundaryIsEnforced() {
            Assert.DoesNotThrow(() => new FirestoreSetTransactionStore(new FirebaseFirestore(), new string('a', 128), Partition()));
            Assert.Throws<ArgumentException>(() => new FirestoreSetTransactionStore(new FirebaseFirestore(), new string('a', 129), Partition()));
        }
    }
}
#endif