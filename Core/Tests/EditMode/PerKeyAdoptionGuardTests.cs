﻿using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace RiseOn.Data.Tests {
    [TestFixture]
    public sealed class PerKeyAdoptionGuardTests {
        public sealed class Model { public int Count; }
        private sealed class Pump : SynchronizationContext {
            private readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
            public override void Post(SendOrPostCallback callback, object state) => queue.Add(() => callback(state));
            internal T Run<T>(Task<T> task) {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!task.IsCompleted) {
                    if (watch.Elapsed.TotalSeconds > 10) throw new TimeoutException("Owned test timed out.");
                    if (queue.TryTake(out var work, 5)) work();
                }
                return task.GetAwaiter().GetResult();
            }
        }
        private SynchronizationContext previousContext;
        private Pump pump;
        private string root, current, previous;
        private DataKey<Model> key;
        private SaveSetCodec codec;
        private readonly List<SaveSetBoot> boots = new List<SaveSetBoot>();
        private readonly List<SaveSetStore> stores = new List<SaveSetStore>();
        private static readonly byte[] Material = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        private static readonly Guid Game = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Guid SecurityKey = Guid.Parse("22222222-2222-2222-2222-222222222222");
        private static readonly Guid OldKey = Guid.Parse("33333333-3333-3333-3333-333333333333");
        private static SaveSetCodec Codec() => SaveSetCodec.Portable(Material, Game, SecurityKey, 65536);
        [SetUp] public void Setup() {
            previousContext = SynchronizationContext.Current;
            pump = new Pump(); SynchronizationContext.SetSynchronizationContext(pump);
            root = Path.GetFullPath(Path.Combine("test-data", "candidate", Guid.NewGuid().ToString("N")));
            current = Path.Combine(root, "new"); previous = Path.Combine(root, "old");
            Directory.CreateDirectory(root);
            codec = Codec(); key = new DataKey<Model>(Guid.NewGuid(), "Progress", 1);
        }
        [TearDown] public void Teardown() {
            // Unity restores its context between fixture methods; owned objects retain the test pump.
            SynchronizationContext.SetSynchronizationContext(pump);
            try {
                if (DataSdk.BootIdentity != null) pump.Run(DataSdk.CloseSetAsync());
                foreach (var b in boots) pump.Run(b.CloseAsync());
                foreach (var s in stores) pump.Run(s.CloseAsync());
                PlatformStorage.TestResolver = null;
                Reset(); codec.Dispose();
            } finally { boots.Clear(); stores.Clear(); SynchronizationContext.SetSynchronizationContext(previousContext); }
        }
        private static void Reset() => typeof(DataSdk).GetMethod("ResetSession", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
        private SaveSetCatalog Catalog(Func<Model> defaults = null) {
            var c = new SaveSetCatalog(); c.Add(key, defaults ?? (() => new Model { Count = 4 })); return c;
        }
        private SaveSetFile FileLayer(StoreFiles files = null, bool moved = true) =>
            new SaveSetFile(current, codec, files ?? new StoreFiles(), moved ? previous : null);
        private SaveSetBoot Boot(bool cloud = false, StoreFiles files = null, Func<Model> defaults = null) {
            var b = new SaveSetBoot(FileLayer(files), Catalog(defaults), cloud); boots.Add(b); return b;
        }
        private SaveSetStore Store(StoreFiles files = null) {
            var s = new SaveSetStore(FileLayer(files), Catalog()); stores.Add(s); return s;
        }
        private static void Write(string path, byte[] bytes) { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllBytes(path, bytes); }
        private void Old(string suffix = ".data", bool moved = true) =>
            Write(Path.Combine(moved ? previous : current, OldKey.ToString("N") + suffix), new byte[] { 0, 255, 0 });
        private void Whole(int count, string suffix = "", bool malformed = false) => Write(Path.Combine(current, "save-set.data" + suffix),
            codec.Seal(new SaveSet(Guid.NewGuid(), 1, new[] { new SavePart(key.Id, 1,
                Encoding.UTF8.GetBytes(malformed ? "{bad" : "{\"Count\":" + count + "}")) }, Array.Empty<byte>())));
        private Dictionary<string, string> Snapshot() => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(p => p, p => Convert.ToBase64String(File.ReadAllBytes(p)));
        private void Unchanged(Dictionary<string, string> before) {
            var after = Snapshot(); CollectionAssert.AreEquivalent(before.Keys, after.Keys);
            foreach (var p in before) Assert.AreEqual(p.Value, after[p.Key], p.Key);
        }
        private void Refused(SaveSetBoot b, Dictionary<string, string> before) {
            var r = pump.Run(b.InitializeAsync());
            Assert.AreEqual(DataCode.UpgradeRequired, r.Code, r.ToString()); Assert.IsFalse(r.IsSuccess);
            Assert.IsFalse(b.Ready); Assert.IsNull(b.Store); Unchanged(before);
            Assert.IsFalse(File.Exists(Path.Combine(current, "save-set.data.tmp")));
        }

        [TestCase(".data")]
        [TestCase(".data.bak")]
        [TestCase(".data.bak.tmp")]
        [TestCase(".DATA.BAK")]
        [TestCase(".data.imported")]
        [TestCase(".data.tmp")]
        [TestCase(".data.imported.tmp")]
        [TestCase(".data.rejected-44444444444444444444444444444444")]
        [TestCase(".data.bak.rejected-44444444444444444444444444444444")]
        public void OldArtifactsBlockMissingAndLostSetsInBothDirectories(string suffix) {
            // Each matrix cell is a fresh, isolated store; no deletion simulates loss.
            var initial = root;
            foreach (bool moved in new[] { false, true }) foreach (bool lost in new[] { false, true }) {
                root = Path.Combine(initial, moved + "-" + lost); current = Path.Combine(root, "new"); previous = Path.Combine(root, "old");
                Old(suffix, moved);
                if (lost) { Write(Path.Combine(current, "save-set.data"), new byte[] { 1 }); Write(Path.Combine(current, "save-set.data.bak"), new byte[] { 2 }); }
                Refused(Boot(), Snapshot());
            }
        }
        [Test] public void RealOldStoreBytesRefuseAdoptionWithoutConversion() {
            // The retained per-key implementation is unchanged; this test is also standalone in NUnit.
            var oldKey = new DataKey<Model>(OldKey, "OldProgress", 1);
            Directory.CreateDirectory(previous);
            using (var oldStore = new DataStore(previous, new[] { oldKey })) {
                Assert.IsTrue(pump.Run(oldStore.BootAsync()).IsSuccess);
                Assert.IsTrue(pump.Run(oldStore.SaveAsync(oldKey, new Model { Count = 730 }, oldStore.Load(oldKey).Version)).IsSuccess);
                Assert.IsTrue(pump.Run(oldStore.FlushAsync()).IsSuccess);
            }
            Refused(Boot(), Snapshot());
        }
        [Test] public void FutureOrCorruptOldBytesAreNeverDecodedToAuthorizeDefaults() {
            Old(); Old(".data.bak"); Old(".data.imported"); Refused(Boot(), Snapshot());
        }
        [Test] public void EmptyImportMarkerStillPreventsSilentDefaults() {
            Write(Path.Combine(previous, OldKey.ToString("N") + ".data.imported"), Array.Empty<byte>());
            Refused(Boot(), Snapshot());
        }
        [Test] public void ValidWholeSetWinsOverRetainedOldArtifacts() {
            Whole(78); Old(); var old = File.ReadAllBytes(Path.Combine(previous, OldKey.ToString("N") + ".data"));
            var b = Boot(); Assert.AreEqual(DataCode.Loaded, pump.Run(b.InitializeAsync()).Code);
            Assert.AreEqual(78, b.Store.Load(key).Value.Count);
            CollectionAssert.AreEqual(old, File.ReadAllBytes(Path.Combine(previous, OldKey.ToString("N") + ".data")));
        }
        [Test] public void ValidWholeSetDoesNotRequireReadingPreviousStore() {
            Whole(78);
            var files = new StoreFiles { fault = (phase, path) => { if (path == previous) throw new UnauthorizedAccessException(); } };
            var b = Boot(files: files); Assert.AreEqual(DataCode.Loaded, pump.Run(b.InitializeAsync()).Code);
            Assert.AreEqual(78, b.Store.Load(key).Value.Count);
        }
        [Test] public void ValidBackupIsRepairedWithOldResidueRetained() {
            Write(Path.Combine(current, "save-set.data"), new byte[] { 1 }); Whole(67, ".bak"); Old(".data.imported");
            var backup = File.ReadAllBytes(Path.Combine(current, "save-set.data.bak")); var b = Boot();
            Assert.AreEqual(DataCode.Recovered, pump.Run(b.InitializeAsync()).Code); Assert.AreEqual(67, b.Store.Load(key).Value.Count);
            CollectionAssert.AreEqual(backup, File.ReadAllBytes(Path.Combine(current, "save-set.data.bak")));
            Assert.IsTrue(File.Exists(Path.Combine(previous, OldKey.ToString("N") + ".data.imported")));
        }
        [Test] public void ModelRejectedPrimaryMayUseValidBackupDespiteOldResidue() {
            Whole(1, malformed: true); Whole(56, ".bak"); Old(); var b = Boot();
            Assert.AreEqual(DataCode.Recovered, pump.Run(b.InitializeAsync()).Code); Assert.AreEqual(56, b.Store.Load(key).Value.Count);
        }
        [TestCase(false)] [TestCase(true)]
        public void ModelRejectedLastImageCannotDefaultOverPerKeyEvidence(bool backup) {
            Whole(1, malformed: true); if (backup) Whole(2, ".bak", true); Old(); Refused(Boot(), Snapshot());
        }
        [Test] public void NewStoreDefaultsSaveAndColdReopenRemainSupported() {
            var b = Boot(); Assert.AreEqual(DataCode.Recovered, pump.Run(b.InitializeAsync()).Code);
            var load = b.Store.Load(key); Assert.AreEqual(4, load.Value.Count);
            Assert.AreEqual(DataCode.CommittedLocal, pump.Run(b.Store.SaveAsync(key, new Model { Count = 91 }, load.Version)).Code);
            Assert.IsTrue(pump.Run(b.Store.FlushAsync()).IsSuccess); pump.Run(b.CloseAsync());
            var reopen = Boot(); Assert.AreEqual(DataCode.Loaded, pump.Run(reopen.InitializeAsync()).Code);
            Assert.AreEqual(91, reopen.Store.Load(key).Value.Count);
        }
        [Test] public void LostWholeSetWithoutPerKeyEvidenceRetainsCurrentDefaultsPolicy() {
            Write(Path.Combine(current, "save-set.data"), new byte[] { 1 }); var b = Boot();
            Assert.AreEqual(DataCode.Recovered, pump.Run(b.InitializeAsync()).Code); Assert.AreEqual(4, b.Store.Load(key).Value.Count);
            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(current, "save-set.data.rejected")));
        }
        [Test] public void UnrelatedFilesAndWholeSetTempAreNotPerKeyEvidence() {
            foreach (var name in new[] { "notes.txt", "save-set.data.tmp", "badguid.data", OldKey.ToString("N") + ".database", OldKey.ToString("N") + ".data.unrelated" })
                Write(Path.Combine(current, name), new byte[] { 4 });
            Assert.IsTrue(pump.Run(Boot().InitializeAsync()).IsSuccess);
        }
        [TestCase(false)] [TestCase(true)]
        public void ReadOrAccessFailureNeverAuthorizesDefaults(bool access) {
            var files = new StoreFiles { fault = (phase, path) => { if (path == previous) { if (access) throw new UnauthorizedAccessException(); throw new IOException(); } } };
            var before = Snapshot(); var b = Boot(files: files);
            Assert.AreEqual(DataCode.ReadFailed, pump.Run(b.InitializeAsync()).Code); Assert.IsFalse(b.Ready); Unchanged(before);
        }
        [Test] public void FileAtPreviousDirectoryFailsClosed() {
            Write(previous, new byte[] { 3 }); var before = Snapshot(); var b = Boot();
            Assert.AreEqual(DataCode.ReadFailed, pump.Run(b.InitializeAsync()).Code); Unchanged(before);
        }
        [Test] public void DirectoryAtOldArtifactPathIsAlsoEvidence() {
            Directory.CreateDirectory(Path.Combine(previous, OldKey.ToString("N") + ".data")); Refused(Boot(), Snapshot());
        }
        [TestCase(false)] [TestCase(true)]
        public void EvidenceAppearingAfterInspectionBlocksBothRecoveryEntryPoints(bool bootRecovery) {
            var s = Store(); Assert.AreEqual(DataCode.RecoveryRequired, pump.Run(s.OpenAsync()).Code); Old(); var before = Snapshot();
            var r = pump.Run(bootRecovery ? s.RecoverForBootAsync(null, () => true, CancellationToken.None) : s.RecoverDefaultsAsync());
            Assert.AreEqual(DataCode.UpgradeRequired, r.Code); Assert.IsFalse(s.Ready); Unchanged(before);
        }
        [TestCase(false)] [TestCase(true)]
        public void EvidenceAfterInspectionStopsRecoveryBeforeDefaultFactory(bool cloudRecovery) {
            int captures = 0;
            var catalog = Catalog(() => { ++captures; return new Model(); });
            var store = new SaveSetStore(FileLayer(), catalog); stores.Add(store);
            Assert.AreEqual(DataCode.RecoveryRequired, pump.Run(store.OpenAsync()).Code);
            Old(); var before = Snapshot();
            var result = pump.Run(cloudRecovery ? store.RecoverForBootAsync(null, () => true, CancellationToken.None) : store.RecoverDefaultsAsync());
            Assert.AreEqual(DataCode.UpgradeRequired, result.Code); Assert.AreEqual(0, captures);
            Assert.IsFalse(store.Ready); Unchanged(before);
        }
        [Test] public void EvidenceDuringDefaultFactoryIsCaughtBeforeWriting() {
            var b = Boot(defaults: () => { Old(".data.imported"); return new Model(); });
            Assert.AreEqual(DataCode.UpgradeRequired, pump.Run(b.InitializeAsync()).Code); Assert.IsFalse(b.Ready);
            Assert.IsFalse(Directory.Exists(current));
        }
        [Test] public void EvidenceDuringTempVerificationBlocksFinalPromotion() {
            bool created = false;
            var files = new StoreFiles { fault = (phase, path) => { if (phase == DataPhase.TempVerify && !created) { created = true; Old(); } } };
            var b = Boot(files: files); Assert.AreEqual(DataCode.UpgradeRequired, pump.Run(b.InitializeAsync()).Code);
            Assert.IsFalse(b.Ready); Assert.IsFalse(File.Exists(Path.Combine(current, "save-set.data")));
            CollectionAssert.AreEqual(new byte[] { 0, 255, 0 }, File.ReadAllBytes(Path.Combine(previous, OldKey.ToString("N") + ".data")));
        }
        [Test] public void DirectFileAdmissionAlsoRejectsEvidence() {
            Old(); Assert.Throws<PerKeyAdoptionRequiredException>(() => FileLayer().Inspect());
        }
        [Test] public void InvalidPreviousRootIsRejected() {
            Assert.Throws<ArgumentException>(() => new SaveSetFile(current, codec, new StoreFiles(), "relative"));
            Assert.Throws<ArgumentException>(() => new DataStorageLocation(current, root, "fixture", false, "relative"));
        }
        [TestCase(false)] [TestCase(true)]
        public void PublicSdkNeverReleasesOldDataAsDefaults(bool cloud) {
            Reset(); Old(moved: false); DataCatalog.RegisterGenerated(key);
            DataSdk.RegisterSaveSet(() => (current, Codec(), Catalog()), cloud);
            var before = Snapshot(); Assert.AreEqual(DataCode.UpgradeRequired, pump.Run(DataSdk.OpenAsync(CancellationToken.None)).Code);
            Assert.IsNull(DataSdk.Active); Assert.IsFalse(DataSdk.WaitingForCloud); Assert.AreEqual(DataCode.NotInitialized, DataSdk.Load(key).Code); Unchanged(before);
        }
        [TestCase(false)] [TestCase(true)]
        public void BothGeneratedCompositionOverloadsProbePreviousStore(bool contextProfile) {
            Reset(); Old(); var location = new DataStorageLocation(current, root, "fixture", false, previous);
            PlatformStorage.TestResolver = _ => location;
            DataCatalog.RegisterGenerated(key);
            DataCatalog.DeclareGenerated(DataCatalog.Signature(new[] { (key.Id, key.Name, key.CurrentSchema, key.ModelType, key.ContractType) }));
            if (contextProfile) DataSdk.RegisterConfiguredSaveSet(l => (l.Directory, Codec()), false, DataBindingMode.Off);
            else DataSdk.RegisterGeneratedSaveSet(() => (current, Codec()), false, DataBindingMode.Off);
            var before = Snapshot(); Assert.AreEqual(DataCode.UpgradeRequired, pump.Run(DataSdk.OpenAsync(CancellationToken.None)).Code);
            Assert.IsNull(DataSdk.Active); Unchanged(before);
        }
        [TestCase(false)] [TestCase(true)]
        public void NewGeneratedProfileSavesAndColdReopensThroughPublicSdk(bool contextProfile) {
            void Register() {
                Reset(); PlatformStorage.TestResolver = _ => new DataStorageLocation(current, root, "fixture", false, previous);
                DataCatalog.RegisterGenerated(key);
                DataCatalog.DeclareGenerated(DataCatalog.Signature(new[] { (key.Id, key.Name, key.CurrentSchema, key.ModelType, key.ContractType) }));
                if (contextProfile) DataSdk.RegisterConfiguredSaveSet(l => (l.Directory, Codec()), false, DataBindingMode.Off);
                else DataSdk.RegisterGeneratedSaveSet(() => (current, Codec()), false, DataBindingMode.Off);
            }
            Register(); Assert.IsTrue(pump.Run(DataSdk.OpenAsync(CancellationToken.None)).IsSuccess);
            var read = DataSdk.Load(key);
            Assert.AreEqual(DataCode.CommittedLocal, pump.Run(DataSdk.SaveAsync(key, new Model { Count = 91 }, read.Version)).Code);
            Assert.IsTrue(pump.Run(DataSdk.FlushAsync()).IsSuccess); Assert.IsTrue(pump.Run(DataSdk.CloseSetAsync()).IsSuccess);
            Register(); Assert.AreEqual(DataCode.Loaded, pump.Run(DataSdk.OpenAsync(CancellationToken.None)).Code);
            Assert.AreEqual(91, DataSdk.Load(key).Value.Count);
        }
        [Test] public void UpgradeCodeIsAppendedAndNeverSuccessful() {
            Assert.AreEqual(19, (int)DataCode.Unsupported); Assert.AreEqual(20, (int)DataCode.UpgradeRequired);
            Assert.IsFalse(new DataResult(DataCode.UpgradeRequired, DataPhase.Read).IsSuccess);
        }
    }
}