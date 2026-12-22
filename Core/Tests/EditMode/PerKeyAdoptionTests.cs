using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace RiseOn.Data.Tests {
    [TestFixture] public sealed class PerKeyAdoptionTests {
        public sealed class Progress { public int Coins; }
        public sealed class Awards { public int Unlocked; }
        private sealed class V2Contract : IDataContract<Progress> {
            public JObject Migrate(int schema, JObject data) => new JObject { ["Coins"] = data["Gold"] };
            public void Validate(Progress value) { if (value.Coins < 0) throw new InvalidOperationException("Negative coins."); }
        }
        private sealed class Pump : SynchronizationContext {
            private readonly BlockingCollection<Action> pending = new BlockingCollection<Action>();
            public override void Post(SendOrPostCallback callback, object state) => pending.Add(() => callback(state));
            internal T Run<T>(Task<T> task) {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!task.IsCompleted) {
                    if (watch.Elapsed.TotalSeconds > 10) throw new TimeoutException();
                    if (pending.TryTake(out var action, 5)) action();
                }
                return task.GetAwaiter().GetResult();
            }
        }
        private string root, old, current;
        private DataKey<Progress> progress;
        private DataKey<Awards> awards;
        private SaveSetCodec codec;
        private SaveSetCatalog catalog;
        private StoreFiles files;
        private DataKey[] keys;
        private Dictionary<string, byte[]> originals;
        [SetUp] public void Setup() {
            root = Path.GetFullPath(Path.Combine("test-data", "per-key-adoption", Guid.NewGuid().ToString("N")));
            old = Path.Combine(root, "old"); current = Path.Combine(root, "new"); Directory.CreateDirectory(old);
            progress = new DataKey<Progress>(Guid.Parse("8c27eea4-e48e-4305-b626-709c95a30929"), "Progress", 1);
            awards = new DataKey<Awards>(Guid.Parse("e673b740-0939-4f89-8877-656618314b88"), "Awards", 1);
            keys = new DataKey[] { progress, awards };
            codec = DataTestFixture.PortableCodec(); files = new StoreFiles();
            catalog = new SaveSetCatalog(); catalog.Add(progress, () => new Progress()); catalog.Add(awards, () => new Awards());
            Write(progress, "{\"Coins\":900}"); Write(awards, "{\"Unlocked\":9}"); Remember();
        }
        [TearDown] public void Close() { codec.Dispose(); }
        private void Write(DataKey key, string json, string suffix = "", int schema = 1, bool payload = true, bool metadata = false) {
            var envelope = new Envelope { slot = key.Id, schema = schema, revision = 4,
                version = new LocalVersion(Guid.NewGuid()), checkpoint = payload ? Guid.NewGuid() : Guid.Empty,
                hasPayload = payload, payload = payload ? Encoding.UTF8.GetBytes(json) : Array.Empty<byte>() };
            if (metadata) envelope.metadata.Add("achievement.owner", new DataMetadata(new byte[] { 7, 8, 9 }, new MetadataVersion(Guid.NewGuid())));
            File.WriteAllBytes(Path.Combine(old, key.Id.ToString("N") + ".data" + suffix), envelope.Pack());
        }
        private void Remember() => originals = Directory.GetFiles(old).ToDictionary(p => p, File.ReadAllBytes);
        private void Preserved() {
            CollectionAssert.AreEquivalent(originals.Keys, Directory.GetFiles(old));
            foreach (var row in originals) CollectionAssert.AreEqual(row.Value, File.ReadAllBytes(row.Key), row.Key);
        }
        private PerKeyAdoption Converter(IReadOnlyCollection<Guid> approved = null) => new PerKeyAdoption(current, old, codec, catalog,
            keys, approved ?? keys.Select(k => k.Id).ToArray(), files);
        private SaveSet Adopt(PerKeyAdoption c = null) {
            c ??= Converter(); c.Inspect(); var captured = c.Capture(() => true); c.Publish(captured, CancellationToken.None); return captured;
        }
        private void NoOutput() => Assert.IsFalse(File.Exists(Path.Combine(current, "save-set.data")) || File.Exists(Path.Combine(current, "save-set.data.bak")));

        [Test] public void FullRosterConvertsAndAuthenticatesBothImagesWithOriginalsRetained() {
            var set = Adopt(); Preserved();
            foreach (var suffix in new[] { "", ".bak" }) {
                var reopened = codec.Open(File.ReadAllBytes(Path.Combine(current, "save-set.data" + suffix)));
                Assert.AreEqual(set.Version, reopened.Version); Assert.AreEqual(2, reopened.Parts.Count);
                Assert.AreEqual(900, ((Progress)progress.Decode(1, reopened.Parts[progress.Id].Capture())).Coins);
                Assert.AreEqual(9, ((Awards)awards.Decode(1, reopened.Parts[awards.Id].Capture())).Unlocked);
            }
            Assert.AreEqual(SaveSetFile.Origin.Primary, new SaveSetFile(current, codec, files, old).Inspect().Source);
            Assert.Throws<IOException>(() => Converter().Inspect()); Preserved();
        }
        [Test] public void CorruptPrimaryFallsBackWithoutRepairingOriginal() {
            Write(progress, "{\"Coins\":837}", ".bak"); File.WriteAllBytes(Path.Combine(old, progress.Id.ToString("N") + ".data"), new byte[] { 1, 2 }); Remember();
            var set = Adopt(); Assert.AreEqual(837, ((Progress)progress.Decode(1, set.Parts[progress.Id].Capture())).Coins); Preserved();
        }
        [Test] public void MissingPrimaryMayUseBackup() {
            File.Move(Path.Combine(old, progress.Id.ToString("N") + ".data"), Path.Combine(old, progress.Id.ToString("N") + ".data.bak")); Remember();
            Adopt(); Preserved();
        }
        [Test] public void OpaquePerKeyMetadataPreservesBytesAndVersion() {
            Write(awards, "{\"Unlocked\":9}", metadata: true); Remember();
            var source = Envelope.Unpack(originals[Path.Combine(old, awards.Id.ToString("N") + ".data")], awards.Id);
            var set = Adopt(); var receipt = LocalReceiptBook.Read(set.Book).Get(awards.Id, "achievement.owner");
            CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, receipt.Bytes);
            Assert.AreEqual(source.metadata["achievement.owner"].Version, receipt.Version); Preserved();
        }
        [Test] public void ExplicitEmptyEnvelopeUsesValidatedDefault() {
            Write(awards, null, payload: false); Remember();
            Assert.AreEqual(0, ((Awards)awards.Decode(1, Adopt().Parts[awards.Id].Capture())).Unlocked); Preserved();
        }
        [Test] public void MissingKeyNeverBecomesDefaults() {
            File.Delete(Path.Combine(old, awards.Id.ToString("N") + ".data")); Remember();
            var c = Converter(); c.Inspect(); Assert.Throws<InvalidDataException>(() => c.Capture(() => true)); NoOutput(); Preserved();
        }
        [TestCase(false)] [TestCase(true)] public void FutureSchemaInEitherImageFailsClosed(bool backup) {
            Write(progress, "{\"Coins\":1000}", backup ? ".bak" : "", 2); Remember();
            var c = Converter(); c.Inspect(); Assert.Throws<DataSchemaException>(() => c.Capture(() => true)); NoOutput(); Preserved();
        }
        [Test] public void CorruptBothCandidatesCannotCreateDefaults() {
            foreach (var suffix in new[] { "", ".bak" }) File.WriteAllBytes(Path.Combine(old, progress.Id.ToString("N") + ".data" + suffix), new byte[] { 1 }); Remember();
            var c = Converter(); c.Inspect(); Assert.Throws<InvalidDataException>(() => c.Capture(() => true)); NoOutput(); Preserved();
        }
        [TestCase(".data")][TestCase(".data.tmp")][TestCase(".data.imported")][TestCase(".data.bak.rejected-44444444444444444444444444444444")]
        public void UnknownOrUnfinishedArtifactsStopAdoption(string suffix) {
            File.WriteAllBytes(Path.Combine(old, Guid.NewGuid().ToString("N") + suffix), new byte[] { 5 }); Remember();
            Assert.Throws<InvalidDataException>(() => Converter().Inspect()); NoOutput(); Preserved();
        }
        [Test] public void IncompleteOrDuplicateApprovedRosterIsRejected() {
            Assert.Throws<InvalidOperationException>(() => Converter(new[] { progress.Id }));
            Assert.Throws<InvalidOperationException>(() => Converter(new[] { progress.Id, progress.Id })); NoOutput(); Preserved();
        }
        [Test] public void InvalidCurrentModelFailsBeforeAnyOutput() {
            Write(progress, "{\"Coins\":\"oops\"}"); Remember(); var c = Converter(); c.Inspect();
            Assert.Throws<SnapshotContractException>(() => c.Capture(() => true)); NoOutput(); Preserved();
        }
        [Test] public void SourceChangeAfterCaptureIsDetectedBeforePublication() {
            var c = Converter(); c.Inspect(); var set = c.Capture(() => true); Write(progress, "{\"Coins\":991}"); Remember();
            Assert.Throws<IOException>(() => c.Publish(set, CancellationToken.None)); NoOutput(); Preserved();
        }
        [Test] public void ExternalWholeSetIsNeverOverwritten() {
            var c = Converter(); c.Inspect(); var set = c.Capture(() => true); Directory.CreateDirectory(current);
            var foreign = new byte[] { 1, 2, 3 }; File.WriteAllBytes(Path.Combine(current, "save-set.data"), foreign);
            Assert.Throws<IOException>(() => c.Publish(set, CancellationToken.None));
            CollectionAssert.AreEqual(foreign, File.ReadAllBytes(Path.Combine(current, "save-set.data"))); Preserved();
        }
        [Test] public void ChangedTempCannotBePromoted() {
            files.fault = (phase, path) => { if (phase == DataPhase.TempVerify) File.WriteAllBytes(path, new byte[] { 7 }); };
            Assert.Throws<IOException>(() => Adopt()); NoOutput(); Preserved();
        }
        [Test] public void UnfinishedWholeSetOutputRequiresOwnerResolution() {
            Directory.CreateDirectory(current); File.WriteAllBytes(Path.Combine(current, "save-set.data.tmp"), new byte[] { 5 });
            Assert.Throws<IOException>(() => Converter().Inspect()); NoOutput(); Preserved();
        }
        [Test] public void BoundCurrentProfileIsUsedWithoutPortableFallback() {
            codec.Dispose();
            codec = SaveSetCodec.Bound(DataTestFixture.SyntheticMaterial(), new Guid(DataTestFixture.SyntheticGameId),
                new Guid(DataTestFixture.SyntheticKeyId), 65536, new byte[] { 1, 2, 3 });
            Adopt();
            using var otherDevice = SaveSetCodec.Bound(DataTestFixture.SyntheticMaterial(), new Guid(DataTestFixture.SyntheticGameId),
                new Guid(DataTestFixture.SyntheticKeyId), 65536, new byte[] { 4, 5, 6 });
            Assert.Throws<InvalidDataException>(() => otherDevice.Open(File.ReadAllBytes(Path.Combine(current, "save-set.data"))));
            using var portable = DataTestFixture.PortableCodec();
            Assert.Throws<InvalidDataException>(() => portable.Open(File.ReadAllBytes(Path.Combine(current, "save-set.data"))));
        }
        [Test] public void FailureAfterBackupLeavesAuthenticatedRecoveryAndNoSuccess() {
            files.fault = (phase, path) => { if (phase == DataPhase.Promote) throw new IOException("Injected power loss."); };
            Assert.Throws<IOException>(() => Adopt()); Preserved();
            Assert.IsFalse(File.Exists(Path.Combine(current, "save-set.data")));
            var backup = codec.Open(File.ReadAllBytes(Path.Combine(current, "save-set.data.bak")));
            Assert.AreEqual(2, backup.Parts.Count);
            Assert.AreEqual(SaveSetFile.Origin.Backup, new SaveSetFile(current, codec, new StoreFiles(), old).Inspect().Source);
        }
        [Test] public void CancellationBeforePublicationPreservesEverything() {
            var c = Converter(); c.Inspect(); var set = c.Capture(() => true); using var cancel = new CancellationTokenSource(); cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => c.Publish(set, cancel.Token)); NoOutput(); Preserved();
        }
        [Test] public void IoFailureIsNotAbsence() {
            files.fault = (phase, path) => { if (path == old) throw new UnauthorizedAccessException(); };
            Assert.Throws<UnauthorizedAccessException>(() => Converter().Inspect()); NoOutput(); Preserved();
        }
        [Test] public void DifferentProfileCannotAuthenticateAdoptedOutput() {
            Adopt(); using var other = SaveSetCodec.Portable(Enumerable.Repeat((byte)42, 32).ToArray(),
                new Guid(DataTestFixture.SyntheticGameId), new Guid(DataTestFixture.SyntheticKeyId), 65536);
            Assert.Throws<InvalidDataException>(() => other.Open(File.ReadAllBytes(Path.Combine(current, "save-set.data"))));
        }
        [Test] public void OldSchemaMigratesThroughCurrentContractBeforePublication() {
            progress = new DataKey<Progress>(progress.Id, "Progress", 2, new V2Contract());
            keys = new DataKey[] { progress, awards };
            catalog = new SaveSetCatalog(); catalog.Add(progress, () => new Progress()); catalog.Add(awards, () => new Awards());
            Write(progress, "{\"Gold\":573}"); Remember();
            var set = Adopt(); Assert.AreEqual(2, set.Parts[progress.Id].Schema);
            Assert.AreEqual(573, ((Progress)progress.Decode(2, set.Parts[progress.Id].Capture())).Coins); Preserved();
        }
        [Test] public void ContractRejectionDoesNotFallbackOrInventDefaults() {
            progress = new DataKey<Progress>(progress.Id, "Progress", 1, new V2Contract()); keys = new DataKey[] { progress, awards };
            catalog = new SaveSetCatalog(); catalog.Add(progress, () => new Progress()); catalog.Add(awards, () => new Awards());
            Write(progress, "{\"Coins\":-1}"); Write(progress, "{\"Coins\":800}", ".bak"); Remember();
            var c = Converter(); c.Inspect(); Assert.Throws<InvalidOperationException>(() => c.Capture(() => true)); NoOutput(); Preserved();
        }
        [Test] public void RosterRetirementDuringCaptureStopsBeforeWrite() {
            var c = Converter(); c.Inspect(); int calls = 0;
            Assert.Throws<OperationCanceledException>(() => c.Capture(() => ++calls < 2)); NoOutput(); Preserved();
        }
        [Test] public void PublicApiAdoptsAfterUpgradeFailureThenBootsAndColdReopens() {
            var previousContext = SynchronizationContext.Current; var pump = new Pump(); SynchronizationContext.SetSynchronizationContext(pump);
            try {
                DataTestFixture.ResetSession();
                DataCatalog.RegisterConstructed(progress); DataCatalog.RegisterConstructed(awards);
                DataCatalog.DeclareGenerated(DataCatalog.Signature(keys.Select(k => (k.Id, k.Name, k.CurrentSchema, k.ModelType, (Type)null))));
                DataSdk.RegisterSaveSet(() => (current, DataTestFixture.PortableCodec(), DataCatalog.Provision()), () => old);
                Assert.AreEqual(DataCode.UpgradeRequired, pump.Run(DataSdk.OpenAsync(CancellationToken.None)).Code);
                Assert.IsNull(DataSdk.Active);
                var adopted = pump.Run(DataSdk.AdoptPerKeyAsync(keys.Select(k => k.Id).ToArray()).AsTask());
                Assert.AreEqual(DataCode.Imported, adopted.Code, adopted.Error?.ToString() ?? adopted.ToString());
                Assert.IsNull(DataSdk.Active); Preserved();
                Assert.AreEqual(DataCode.Loaded, pump.Run(DataSdk.OpenAsync(CancellationToken.None)).Code);
                Assert.AreEqual(900, DataSdk.Load(progress).Value.Coins); Assert.AreEqual(9, DataSdk.Load(awards).Value.Unlocked);
                Assert.AreEqual(DataCode.ExternalChange, pump.Run(DataSdk.AdoptPerKeyAsync(keys.Select(k => k.Id).ToArray()).AsTask()).Code);
                Assert.IsTrue(pump.Run(DataSdk.CloseSetAsync()).IsSuccess);
                Assert.AreEqual(DataCode.Loaded, pump.Run(DataSdk.OpenAsync(CancellationToken.None)).Code);
                Assert.AreEqual(900, DataSdk.Load(progress).Value.Coins); Preserved();
            } finally {
                if (DataSdk.SessionOwner != null) pump.Run(DataSdk.CloseSetAsync());
                DataTestFixture.ResetSession(); SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        }
    }
}