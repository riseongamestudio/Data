using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace RiseOn.Data.Tests {
    [TestFixture]
    public sealed class ReceiptRecoveryIntegrityTests {
        public sealed class Model { public int Coins; }
        private sealed class InvalidModel : Exception { }
        private sealed class Contract : IDataContract<Model> {
            internal int Validations, Migrations;
            public JObject Migrate(int schema, JObject value) { Migrations++; return value; }
            public void Validate(Model value) {
                Validations++;
                if (value.Coins < 0) throw new InvalidModel();
            }
        }
        // Same owner-context pattern as PerKeyAdoptionGuardTests. No frame timing,
        // transport doubles, global SDK session, or test-only product entry point.
        private sealed class OwnerContext : SynchronizationContext {
            private readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
            public override void Post(SendOrPostCallback callback, object state) => queue.Add(() => callback(state));
            internal T Complete<T>(Task<T> task) {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!task.IsCompleted) {
                    if (watch.Elapsed.TotalSeconds > 10) throw new TimeoutException("Owned recovery did not drain.");
                    if (queue.TryTake(out var work, 5)) work();
                }
                return task.GetAwaiter().GetResult();
            }
        }
        private SynchronizationContext previous;
        private OwnerContext context;
        private string root, path;
        private SaveSetCodec codec;
        private DataKey<Model> key;
        private Contract contract;
        private StoreFiles files;
        private int writes, defaults;
        private readonly List<SaveSetStore> stores = new List<SaveSetStore>();
        private readonly List<SaveSetBoot> boots = new List<SaveSetBoot>();
        private readonly List<SetCloudSync.Actor> actors = new List<SetCloudSync.Actor>();
        private static readonly Guid Version = new Guid("44444444-4444-4444-4444-444444444444");

        [SetUp] public void SetUp() {
            previous = SynchronizationContext.Current;
            context = new OwnerContext(); SynchronizationContext.SetSynchronizationContext(context);
            root = Path.GetFullPath("DataIntegrity-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root); path = Path.Combine(root, "save-set.data");
            codec = DataTestFixture.PortableCodec();
            contract = new Contract(); key = Key(1);
            writes = defaults = 0;
            files = new StoreFiles { fault = (phase, _) => { if (phase != DataPhase.Read) Interlocked.Increment(ref writes); } };
        }
        [TearDown] public void TearDown() {
            SynchronizationContext.SetSynchronizationContext(context);
            try {
                // Drain every owner before disposing keys or deleting its fixture.
                foreach (var boot in boots) context.Complete(boot.CloseAsync());
                foreach (var store in stores) context.Complete(store.CloseAsync());
            } finally {
                try {
                    foreach (var actor in actors) actor.Dispose();
                    codec?.Dispose();
                    if (root != null && Directory.Exists(root)) Directory.Delete(root, true);
                    Assert.That(root == null || !Directory.Exists(root), Is.True, "Fixture leaked.");
                } finally {
                    boots.Clear(); stores.Clear(); actors.Clear();
                    SynchronizationContext.SetSynchronizationContext(previous);
                }
            }
        }
        private static SaveSetCodec WithBudget(int bytes) => SaveSetCodec.Portable(DataTestFixture.SyntheticMaterial(),
            new Guid(DataTestFixture.SyntheticGameId), new Guid(DataTestFixture.SyntheticKeyId), bytes);

        [Test] public void CombinedSaveBudgetRejectsOneMoreByteWithoutChangingEitherFile() {
            using var small = WithBudget(4096);
            using var large = WithBudget(1048576);
            var catalog = Catalog();
            var other = new DataKey<Model>(new Guid("55555555-5555-5555-5555-555555555555"), "Second", 1, contract);
            catalog.Add(other, () => new Model());
            var one = catalog.Capture(key, new Model { Coins = 9 });
            var two = catalog.Capture(other, new Model { Coins = 43 });
            // Two manifest rows. Use legal JSON whitespace so the next decimal digit
            // puts the combined payload exactly on a new padding block.
            var padded = two.Capture().Concat(Enumerable.Repeat((byte)' ', 3935 - one.Length - two.Length)).ToArray();
            var seed = new SaveSet(Version, 1, new[] { one, new SavePart(other.Id, 1, padded) }, Array.Empty<byte>());
            var original = small.Seal(seed);
            Assert.AreEqual(4091, original.Length);
            File.WriteAllBytes(path, original);
            var backup = small.Seal(seed);
            File.WriteAllBytes(path + ".bak", backup);
            SaveSetStore Open(SaveSetCodec profile) {
                var store = new SaveSetStore(new SaveSetFile(root, profile, files), catalog);
                stores.Add(store);
                Assert.AreEqual(DataCode.Loaded, context.Complete(store.OpenAsync()).Code);
                return store;
            }
            var first = Open(small);
            var version = first.Load(key).Version;
            var update = new Model { Coins = 10 };
            var rejected = context.Complete(first.SaveAsync(key, update, version));
            Assert.AreEqual(DataCode.BudgetExceeded, rejected.Code);
            StringAssert.StartsWith("Envelope: ", rejected.Error.Message);
            Assert.IsFalse(rejected.IsSuccess);
            var error = (SaveBudgetExceededException)rejected.Error.Exception;
            Assert.AreEqual(4107L, error.RequiredBytes);
            Assert.AreEqual(4096, error.LimitBytes);
            Assert.AreEqual(DataCode.BudgetExceeded, context.Complete(first.FlushAsync()).Code);
            Assert.AreEqual(DataCode.Success, context.Complete(first.FlushAsync()).Code);
            Assert.AreEqual(version, first.Load(key).Version);
            Assert.AreEqual(9, first.Load(key).Value.Coins);
            Assert.AreEqual(0, writes);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(backup, File.ReadAllBytes(path + ".bak"));
            Assert.IsFalse(File.Exists(path + ".tmp"));
            Assert.IsTrue(context.Complete(first.CloseAsync()).IsSuccess);
            var raised = Open(large);
            Assert.AreEqual(DataCode.CommittedLocal, context.Complete(raised.SaveAsync(key, update, raised.Load(key).Version)).Code);
            Assert.IsTrue(context.Complete(raised.CloseAsync()).IsSuccess);
            Assert.AreEqual(4107, new FileInfo(path).Length);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path + ".bak"));
            var reopened = Open(large);
            Assert.AreEqual(10, reopened.Load(key).Value.Coins);
            Assert.AreEqual(43, reopened.Load(other).Value.Coins);
            CollectionAssert.AreEqual(padded, reopened.Current.Parts[other.Id].Capture());
        }

        [Test] public void OversizedPrimaryCannotSelectAnOlderBackupOrDefaults() {
            Write(Set(6), ".bak");
            var primary = codec.Seal(Set(9, new byte[4096]));
            File.WriteAllBytes(path, primary);
            using var limited = WithBudget(4096);
            var store = new SaveSetStore(new SaveSetFile(root, limited, files), Catalog());
            stores.Add(store);
            var result = context.Complete(store.OpenAsync());
            Assert.AreEqual(DataCode.BudgetExceeded, result.Code);
            StringAssert.StartsWith("Read: ", result.Error.Message);
            Assert.AreEqual(primary.Length, ((SaveBudgetExceededException)result.Error.Exception).RequiredBytes);
            Assert.IsFalse(store.Ready);
            Assert.IsNull(store.RecoveryOrigin);
            Assert.AreEqual(0, writes);
            Assert.AreEqual(0, defaults);
            CollectionAssert.AreEqual(primary, File.ReadAllBytes(path));
        }

        [Test] public void ReceiptOverflowRetainsHeadAndDoesNotMislabelIoFailures() {
            Write(Set(12));
            using var limited = WithBudget(4096);
            var store = new SaveSetStore(new SaveSetFile(root, limited, files), Catalog());
            stores.Add(store);
            Assert.AreEqual(DataCode.Loaded, context.Complete(store.OpenAsync()).Code);
            var before = store.Current;
            var result = context.Complete(store.UpdateReceiptAsync(key, "probe", new byte[4096], default, () => true, default));
            Assert.AreEqual(DataCode.BudgetExceeded, result.Code);
            StringAssert.StartsWith("Envelope: ", result.Error.Message);
            Assert.Greater(((SaveBudgetExceededException)result.Error.Exception).RequiredBytes, 4096);
            Assert.AreEqual(0, writes);
            Assert.AreSame(before, store.Current);
            Assert.AreEqual(DataCode.BudgetExceeded, context.Complete(store.FlushAsync()).Code);
            files.fault = (phase, _) => { if (phase == DataPhase.TempWrite) throw new IOException("Disk unavailable."); };
            var fault = context.Complete(store.SaveAsync(key, new Model { Coins = 13 }, store.Load(key).Version));
            Assert.AreEqual(DataCode.WriteFailed, fault.Code);
            Assert.AreEqual(DataCode.WriteFailed, context.Complete(store.FlushAsync()).Code);
            Assert.AreSame(before, store.Current);
        }

        [TestCase(4090, false)]
        [TestCase(4091, true)]
        [TestCase(4096, true)]
        public void BoundCodecAcceptsExactEnvelopeLimit(int budget, bool fits) {
            using var bound = SaveSetCodec.Bound(DataTestFixture.SyntheticMaterial(), new Guid(DataTestFixture.SyntheticGameId),
                new Guid(DataTestFixture.SyntheticKeyId), budget, new byte[] { 1, 2, 3 });
            var set = new SaveSet(Version, 1, new[] { new SavePart(key.Id, 1, new byte[3959]) }, Array.Empty<byte>());
            if (!fits) {
                var error = Assert.Throws<SaveBudgetExceededException>(() => bound.Seal(set));
                Assert.AreEqual(4091L, error.RequiredBytes);
                Assert.AreEqual(budget, error.LimitBytes);
                return;
            }
            var bytes = bound.Seal(set);
            Assert.AreEqual(4091, bytes.Length);
            Assert.AreEqual(3959, bound.Open(bytes).Parts[key.Id].Length);
        }

        private DataKey<Model> Key(int schema) => new DataKey<Model>(new Guid("33333333-3333-3333-3333-333333333333"), "ReceiptProgress", schema, contract);
        private SaveSetCatalog Catalog(bool addKey = false) {
            var catalog = new SaveSetCatalog();
            catalog.Add(key, () => { defaults++; return new Model(); }, error => error is InvalidModel);
            if (addKey) catalog.Add(new DataKey<Model>(new Guid("55555555-5555-5555-5555-555555555555"), "NewProgress", 1),
                () => { defaults++; return new Model(); });
            return catalog;
        }
        private SaveSetStore Store(bool addKey = false) {
            var store = new SaveSetStore(new SaveSetFile(root, codec, files), Catalog(addKey)); stores.Add(store); return store;
        }
        private SaveSetBoot Boot() {
            var boot = new SaveSetBoot(new SaveSetFile(root, codec, files), Catalog()); boots.Add(boot); return boot;
        }
        private SetCloudSync.Actor Actor(string account = "synthetic/account-A") {
            var actor = new SetCloudSync.Actor(Encoding.UTF8.GetBytes(account), DataTestFixture.SyntheticMaterial(),
                new Guid(DataTestFixture.SyntheticGameId), new Guid(DataTestFixture.SyntheticKeyId), 65536, null);
            actors.Add(actor); return actor;
        }
        private SaveSet Set(int coins, byte[] book = null, int schema = 1) => new SaveSet(Version, 1,
            new[] { new SavePart(key.Id, schema, Encoding.UTF8.GetBytes("{\"Coins\":" + coins + "}")) }, book ?? Array.Empty<byte>());
        private void Write(SaveSet value, string suffix = "", bool damageAuthentication = false) {
            var bytes = codec.Seal(value);
            if (damageAuthentication) bytes[bytes.Length - 1] ^= 1;
            File.WriteAllBytes(path + suffix, bytes);
        }
        private static byte[] BadBook(string kind) {
            if (kind == "truncated") return new byte[] { 1, 2, 3 };
            if (kind == "unknown") return new byte[] { 1, 2, 3, 4 };
            // A correctly framed SCB1 with an acknowledgement but no base head.
            var bytes = SetCloudBook.Bind(Convert.ToBase64String(new byte[32])).Encode();
            Array.Copy(Version.ToByteArray(), 0, bytes, 84, 16);
            return bytes;
        }
        private Dictionary<string, byte[]> Snapshot() => Directory.GetFiles(root).ToDictionary(Path.GetFileName, File.ReadAllBytes);
        private void Unchanged(Dictionary<string, byte[]> before) {
            CollectionAssert.AreEquivalent(before.Keys, Directory.GetFiles(root).Select(Path.GetFileName));
            foreach (var row in before) CollectionAssert.AreEqual(row.Value, File.ReadAllBytes(Path.Combine(root, row.Key)), row.Key);
            Assert.That(writes, Is.Zero); Assert.That(defaults, Is.Zero);
        }

        [TestCase("truncated", 0), TestCase("unknown", 0), TestCase("inconsistent-cloud", 0)]
        [TestCase("truncated", 1), TestCase("unknown", 1), TestCase("inconsistent-cloud", 1)]
        [TestCase("truncated", 2), TestCase("unknown", 2), TestCase("inconsistent-cloud", 2)]
        public void EveryCandidateValidatesItsReceipt(string kind, int route) {
            // 0: bad primary book; 1: failed authentication; 2: explicit model rejection.
            Write(Set(route == 2 ? -1 : 4, route == 0 ? BadBook(kind) : null), damageAuthentication: route == 1);
            Write(Set(7, route == 0 ? null : BadBook(kind)), ".bak");
            var before = Snapshot(); var store = Store();
            var result = context.Complete(store.OpenAsync());
            Assert.That(result.Code, Is.EqualTo(DataCode.UnsupportedSchema), result.ToString());
            Assert.That(result.Error.Message, Does.StartWith("Read: "));
            Assert.That(store.Ready, Is.False); Assert.That(store.Current, Is.Null);
            Assert.That(contract.Validations, Is.EqualTo(route == 2 ? 1 : 0), "Rejected receipt reached a game contract.");
            Unchanged(before);
            Assert.Throws<InvalidOperationException>(() => context.Complete(store.RecoverDefaultsAsync()));
            Unchanged(before);
        }

        [TestCase(false), TestCase(true)]
        public void InvalidBackupReceiptPrecedesDefaultsAndMigration(bool upgrade) {
            if (upgrade) key = Key(2);
            Write(Set(-1, schema: upgrade ? 2 : 1)); Write(Set(7, BadBook("truncated")), ".bak");
            var before = Snapshot(); var store = Store(addKey: !upgrade);
            var result = context.Complete(store.OpenAsync());
            Assert.That(result.Code, Is.EqualTo(DataCode.UnsupportedSchema));
            Assert.That(contract.Migrations, Is.Zero, "Unsupported receipt reached migration.");
            Assert.That(store.Ready, Is.False); Unchanged(before);
        }

        [TestCase(false), TestCase(true)]
        public void ValidBackupStillAllowsMissingKeysAndSchemaUpgrade(bool upgrade) {
            if (upgrade) key = Key(2);
            Write(Set(-1, schema: upgrade ? 2 : 1)); Write(Set(7), ".bak");
            var backup = File.ReadAllBytes(path + ".bak"); var store = Store(addKey: !upgrade);
            Assert.That(context.Complete(store.OpenAsync()).Code, Is.EqualTo(DataCode.Recovered));
            Assert.That(store.Load(key).Value.Coins, Is.EqualTo(7));
            Assert.That(store.Current.Version, Is.Not.EqualTo(Version)); Assert.That(store.Current.Book, Is.Empty);
            Assert.That(store.Current.Parts.Count, Is.EqualTo(upgrade ? 1 : 2));
            Assert.That(defaults, Is.EqualTo(upgrade ? 0 : 1)); Assert.That(contract.Migrations, Is.EqualTo(upgrade ? 1 : 0));
            CollectionAssert.AreEqual(backup, File.ReadAllBytes(path + ".bak"));
            Assert.That(context.Complete(store.CloseAsync()).IsSuccess, Is.True);
            var reopened = Store(addKey: !upgrade);
            Assert.That(context.Complete(reopened.OpenAsync()).Code, Is.EqualTo(DataCode.Loaded));
            Assert.That(reopened.Load(key).Value.Coins, Is.EqualTo(7));
            Assert.That(defaults, Is.EqualTo(upgrade ? 0 : 1)); Assert.That(contract.Migrations, Is.EqualTo(upgrade ? 1 : 0));
        }

        [TestCase(false), TestCase(true)]
        public void ValidBackupRetainsExactBookAndContentIdentity(bool damagedEnvelope) {
            var actor = Actor();
            var pending = SetCloudBook.Bind(actor.Owner).Prepare(new SetHead(Version, SetHead.Hash(new byte[] { 9 })));
            var book = LocalReceiptBook.Read(Array.Empty<byte>()).Update(key.Id, "regression", new byte[] { 8, 9 }, new MetadataVersion(Version));
            book = LocalReceiptBook.WithCloud(book, pending.Encode());
            Write(Set(-1), damageAuthentication: damagedEnvelope); Write(Set(7, book), ".bak");
            var primary = File.ReadAllBytes(path); var backup = File.ReadAllBytes(path + ".bak");
            var store = Store(); var result = context.Complete(store.OpenAsync());
            Assert.That(result.Code, Is.EqualTo(DataCode.Recovered)); Assert.That(store.Ready, Is.True);
            Assert.That(store.Load(key).Value.Coins, Is.EqualTo(7)); Assert.That(store.Current.Version, Is.EqualTo(Version));
            CollectionAssert.AreEqual(book, store.Current.Book); CollectionAssert.AreEqual(backup, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(backup, File.ReadAllBytes(path + ".bak"));
            CollectionAssert.AreEqual(primary, File.ReadAllBytes(path + ".rejected"));
            CollectionAssert.AreEquivalent(new[] { "save-set.data", "save-set.data.bak", "save-set.data.rejected" }, Directory.GetFiles(root).Select(Path.GetFileName));
            Assert.That(SetCloudBook.Read(store.Current.Book).Attempt, Is.EqualTo(pending.Attempt));
            Assert.That(SetCloudBook.Read(store.Current.Book).Pending, Is.EqualTo(pending.Pending));
            CollectionAssert.AreEqual(new byte[] { 8, 9 }, LocalReceiptBook.Read(store.Current.Book).Get(key.Id, "regression").Bytes);
            Assert.That(defaults, Is.Zero);
        }

        [Test] public void BadBackupReceiptStopsBootBeforeDefaults() {
            Write(Set(-1)); Write(Set(7, BadBook("truncated")), ".bak");
            var before = Snapshot(); var boot = Boot();
            Assert.That(context.Complete(boot.InitializeAsync()).Code, Is.EqualTo(DataCode.UnsupportedSchema));
            Assert.That(boot.Path, Is.EqualTo(SetBootPath.Failed)); Assert.That(boot.Ready, Is.False);
            Unchanged(before);
        }

        [Test] public void RecoveredPendingCloudReceiptOpensAndKeepsItsAccountBoundary() {
            var owner = Actor();
            var book = SetCloudBook.Bind(owner.Owner).Prepare(new SetHead(Version, SetHead.Hash(new byte[] { 9 })));
            Write(Set(-1)); Write(Set(7, book.Encode()), ".bak");
            var boot = Boot(); Assert.That(context.Complete(boot.InitializeAsync()).Code, Is.EqualTo(DataCode.Recovered));
            Assert.That(boot.Path, Is.EqualTo(SetBootPath.Backup));
            CollectionAssert.AreEqual(book.Encode(), boot.Store.Current.Book);
            boot.Store.Cloud.ReplaceActor(Actor("synthetic/account-B"));
            var remote = context.Complete(boot.Store.Cloud.FinishReadAsync(boot.Store.Cloud.BeginRead(), SetReadKind.ConfirmedAbsent, "synthetic-read"));
            Assert.That(context.Complete(boot.Store.Cloud.PlanAsync(boot.Store.Current, remote)).Step, Is.EqualTo(SetSyncStep.Foreign));
        }

        [Test] public void CloudWireCannotCarryAnInvalidLocalReceiptIntoTheStore() {
            var store = Recovered(); var actor = Actor(); store.Cloud.ReplaceActor(actor);
            Commit(store, store.Cloud.Bind(actor, store.Current));
            var wire = actor.Codec.Seal(Set(23, BadBook("truncated")));
            var remote = context.Complete(store.Cloud.FinishReadAsync(store.Cloud.BeginRead(), SetReadKind.Single, "synthetic-read", wire));
            Assert.That(remote.Value.Book, Is.Empty, "Cloud envelopes must exclude local receipts.");
            var plan = context.Complete(store.Cloud.PlanAsync(store.Current, remote));
            Assert.That(plan.Step, Is.EqualTo(SetSyncStep.Download)); Commit(store, plan);
            Assert.That(store.Load(key).Value.Coins, Is.EqualTo(23));
            var receipt = SetCloudBook.Read(store.Current.Book);
            Assert.That(receipt.Owner, Is.EqualTo(actor.Owner)); Assert.That(receipt.Base, Is.EqualTo(remote.Head));
            Assert.That(receipt.Pending.Empty, Is.True); Assert.That(receipt.Acknowledged, Is.EqualTo(Version));
        }

        [Test] public void RetiredCloudObservationCannotReplaceTheSave() {
            var store = Recovered(); var actor = Actor(); store.Cloud.ReplaceActor(actor);
            Commit(store, store.Cloud.Bind(actor, store.Current));
            var remote = context.Complete(store.Cloud.FinishReadAsync(store.Cloud.BeginRead(), SetReadKind.Single, "synthetic-read", actor.Codec.Seal(Set(23))));
            store.Cloud.ReplaceActor(Actor("synthetic/account-B"));
            var before = Snapshot(); writes = 0;
            Assert.That(context.Complete(store.Cloud.PlanAsync(store.Current, remote)).Step, Is.EqualTo(SetSyncStep.Stale));
            Assert.That(writes, Is.Zero);
            CollectionAssert.AreEqual(before["save-set.data"], File.ReadAllBytes(path));
        }

        [Test] public void ChangedFilesCannotBeReplacedByCloud() {
            var store = Recovered(); var actor = Actor(); store.Cloud.ReplaceActor(actor);
            Commit(store, store.Cloud.Bind(actor, store.Current));
            var remote = context.Complete(store.Cloud.FinishReadAsync(store.Cloud.BeginRead(), SetReadKind.Single, "synthetic-read", actor.Codec.Seal(Set(23))));
            var plan = context.Complete(store.Cloud.PlanAsync(store.Current, remote));
            Assert.That(plan.Step, Is.EqualTo(SetSyncStep.Download));
            File.WriteAllBytes(path, new byte[] { 5 });
            Assert.That(context.Complete(store.ApplyCloudAsync(plan)).IsSuccess, Is.False);
            CollectionAssert.AreEqual(new byte[] { 5 }, File.ReadAllBytes(path));
        }

        // A store that started from defaults because it had no save yet.
        private SaveSetStore Recovered() {
            var store = Store(); Assert.That(context.Complete(store.OpenAsync()).Code, Is.EqualTo(DataCode.RecoveryRequired));
            Assert.That(context.Complete(store.RecoverDefaultsAsync()).IsSuccess, Is.True);
            return store;
        }
        private void Commit(SaveSetStore store, SetCloudSync.Decision decision) =>
            Assert.That(context.Complete(store.ApplyCloudAsync(decision)).IsSuccess, Is.True);
    }
}