using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;
namespace RiseOn.Data.Tests {
    public class ConcreteBase { public int Value; public ConcreteBase() { } }
    public sealed class ConcreteDerived : ConcreteBase { public int Extra; public ConcreteDerived() { } }
    public sealed class ObjectKeyGraph { public Dictionary<ConcreteBase, int> Values = new(); public ObjectKeyGraph() { } }
    public sealed class ConcreteGraph {
        public ConcreteBase Member;
        public ConcreteBase[] Array;
        public List<ConcreteBase> List;
        public Dictionary<string, ConcreteBase> Dictionary;
        public List<List<ConcreteBase>> Nested;
        public int? Optional;
        public ConcreteGraph() { }
    }
    public sealed class Progress {
        public int Level;
        public List<int> Rewards = new();
        public Progress() { }
    }
    public sealed class ProgressContract : IDataContract<Progress> {
        public JObject Migrate(int schema, JObject data) { data["Level"] = (int)data["oldLevel"]; data.Remove("oldLevel"); return data; }
        public void Validate(Progress snapshot) { if (snapshot.Level < 0) throw new ArgumentException("Level cannot be negative."); }
    }
    public sealed class LegacyProgress : IDataLegacyImporter<Progress> {
        public string PrimaryPath => "old.json";
        public string BackupPath => "old.json.bak";
        public bool HasAuxiliaryData => false;
        public Progress Decode(byte[] bytes) { return JsonConvert.DeserializeObject<Progress>(Encoding.UTF8.GetString(bytes)) ?? throw new InvalidDataException("Null legacy model."); }
    }
    public sealed class AuxiliaryProgress : IDataLegacyImporter<Progress> {
        internal static int level;
        public string PrimaryPath => "old.json";
        public string BackupPath => "old.json.bak";
        public bool HasAuxiliaryData => level > 0;
        public Progress Decode(byte[] bytes) { if (bytes != null) throw new InvalidDataException("Invalid fixture file."); return new Progress { Level = level }; }
    }
    public sealed class ParentPathProgress : IDataLegacyImporter<Progress> {
        public string PrimaryPath => "../other.json";
        public string BackupPath => "old.json.bak";
        public bool HasAuxiliaryData => false;
        public Progress Decode(byte[] bytes) { throw new InvalidOperationException(); }
    }
    public sealed class DataStoreTests {
        private DataKey<Progress> key;
        private string directory;
        private string legacyRoot;
        private StoreFiles files;
        private DataStore store;
        [SetUp] public void Setup() {
            legacyRoot = Path.GetFullPath("Library/RiseOn/DataTests/" + Guid.NewGuid().ToString("N")); directory = Path.Combine(legacyRoot, "Store"); Directory.CreateDirectory(directory);
            key = new DataKey<Progress>(Guid.NewGuid(), "Progress", 1, new ProgressContract()); files = new StoreFiles(); store = new DataStore(directory, new[] { key }, legacyRoot, files);
        }
        [TearDown] public void Teardown() { if (store != null && store.PendingWrites is 0) store.Dispose(); }
        [UnityTest] public IEnumerator UnsupportedSubtypesNeverChangeCommittedState() { return Run(async () => {
            var graphKey = new DataKey<ConcreteGraph>(Guid.NewGuid(), "Graph", 1);
            var objectKey = new DataKey<ObjectKeyGraph>(Guid.NewGuid(), "ObjectKeys", 1);
            var rootKey = new DataKey<ConcreteBase>(Guid.NewGuid(), "Base", 1);
            using var guarded = new DataStore(directory + "-types", new DataKey[] { graphKey, rootKey, objectKey });
            await guarded.BootAsync();
            Assert.IsTrue((await guarded.SaveAsync(graphKey, new ConcreteGraph { Member = new ConcreteBase { Value = 1 }, Optional = 4 }, guarded.Load(graphKey).Version)).IsSuccess);
            Assert.IsTrue((await guarded.SaveAsync(rootKey, new ConcreteBase { Value = 2 }, guarded.Load(rootKey).Version)).IsSuccess);
            Assert.AreEqual(4, guarded.Load(graphKey).Value.Optional);
            var derived = new ConcreteDerived { Value = 3, Extra = 42 };
            var cases = new[] {
                new ConcreteGraph { Member = derived }, new ConcreteGraph { Array = new ConcreteBase[] { derived } },
                new ConcreteGraph { List = new List<ConcreteBase> { derived } }, new ConcreteGraph { Dictionary = new Dictionary<string, ConcreteBase> { ["child"] = derived } },
                new ConcreteGraph { Nested = new List<List<ConcreteBase>> { new() { derived } } }
            };
            var read = guarded.Load(graphKey); var checkpoint = guarded.ReadCommittedBytes(graphKey, read.Version);
            var before = Directory.GetFiles(guarded.DirectoryPath).ToDictionary(path => path, File.ReadAllBytes);
            var notifications = 0; using var observer = guarded.ObserveChanges(new DataKey[] { graphKey, rootKey }, _ => notifications++); var replay = notifications;
            foreach (var model in cases) {
                Assert.AreEqual(DataCode.InvalidModel, guarded.EncodeSnapshot(graphKey, model).Code);
                var saved = await guarded.SaveAsync(graphKey, model, read.Version);
                Assert.AreEqual(DataCode.InvalidModel, saved.Code); Assert.AreEqual(DataPhase.Capture, saved.Phase);
                Assert.AreEqual(read.Version, guarded.Load(graphKey).Version); Assert.AreEqual(checkpoint.Checkpoint, guarded.Load(graphKey).Checkpoint);
            }
            var objectKeys = new ObjectKeyGraph { Values = new Dictionary<ConcreteBase, int> { [derived] = 1 } };
            Assert.AreEqual(DataCode.InvalidModel, (await guarded.SaveAsync(objectKey, objectKeys, guarded.Load(objectKey).Version)).Code);
            var rootRead = guarded.Load(rootKey);
            Assert.AreEqual(DataCode.InvalidModel, (await guarded.SaveAsync(rootKey, derived, rootRead.Version)).Code);
            Assert.AreEqual(rootRead.Version, guarded.Load(rootKey).Version); Assert.AreEqual(rootRead.Checkpoint, guarded.Load(rootKey).Checkpoint);
            Assert.AreEqual(replay, notifications); Assert.AreEqual(0, guarded.PendingWrites);
            CollectionAssert.AreEquivalent(before.Keys, Directory.GetFiles(guarded.DirectoryPath));
            foreach (var file in before) CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key));
            Assert.IsTrue((await guarded.FlushAsync()).IsSuccess);
        }); }
        [UnityTest] public IEnumerator MissingAndDetachedSnapshots() { return Run(async () => {
            Assert.AreEqual(DataCode.NotInitialized, store.Load(key).Code); Assert.IsTrue((await store.BootAsync()).IsSuccess);
            var missing = store.Load(key); Assert.AreEqual(DataCode.Missing, missing.Code); Assert.AreNotEqual(default(LocalVersion), missing.Version);
            var model = new Progress { Level = 4 }; model.Rewards.Add(7); var save = store.SaveAsync(key, model, missing.Version); model.Level = 99; model.Rewards.Add(9);
            var commit = await save; Assert.AreEqual(DataCode.CommittedLocal, commit.Code); Assert.AreEqual(4, store.Load(key).Value.Level); Assert.AreEqual(1, store.Load(key).Value.Rewards.Count);
            var first = store.Load(key); first.Value.Level = 100; Assert.AreEqual(4, store.Load(key).Value.Level);
            Assert.AreEqual(DataCode.StaleLocal, store.ReadCommittedBytes(key, missing.Version).Code);
            var bytes = store.ReadCommittedBytes(key, commit.Value.Version); var copy = bytes.Bytes; copy[0] = 0; Assert.AreNotEqual(0, bytes.Bytes[0]);
            Assert.AreEqual(4, store.DecodeSnapshot(key, bytes.Schema, bytes.Bytes).Value.Level);
            Assert.IsTrue((await store.FlushAsync()).IsSuccess); Reopen(); Assert.IsTrue((await store.BootAsync()).IsSuccess); Assert.AreEqual(commit.Value.Version, store.Load(key).Version);
        }); }
        [UnityTest] public IEnumerator FifoStaleImportAndReplay() { return Run(async () => {
            await store.BootAsync(); var expected = store.Load(key).Version; var seen = new List<DataChange>(); var thread = Thread.CurrentThread.ManagedThreadId;
            using var observation = store.ObserveChanges(new[] { key }, change => { Assert.AreEqual(thread, Thread.CurrentThread.ManagedThreadId); seen.Add(change); });
            Assert.AreEqual(1, seen.Count); Assert.AreEqual(DataCode.Missing, seen[0].Code);
            var first = store.SaveAsync(key, new Progress { Level = 2 }, expected); var second = store.SaveAsync(key, new Progress { Level = 3 }, expected);
            var imported = store.ImportAsync(key, 1, Encoding.UTF8.GetBytes("{\"Level\":5}"), expected, "Restore");
            Assert.AreEqual(DataCode.CommittedLocal, (await first).Code); Assert.AreEqual(DataCode.StaleLocal, (await second).Code); Assert.AreEqual(DataCode.StaleLocal, (await imported).Code); Assert.AreEqual(2, seen.Count);
            var current = store.Load(key); var commit = await store.ImportAsync(key, 1, Encoding.UTF8.GetBytes("{\"Level\":8}"), current.Version, "Restore");
            Assert.IsTrue(commit.IsSuccess); Assert.AreEqual("Restore", seen.Last().Cause); Assert.AreEqual(8, store.Load(key).Value.Level);
            Assert.AreEqual(DataCode.StaleLocal, (await store.FlushAsync()).Code);
        }); }
        [UnityTest] public IEnumerator MetadataHasIndependentCas() { return Run(async () => {
            await store.BootAsync(); var missing = store.Load(key); var events = 0; using var observation = store.ObserveChanges(new[] { key }, _ => events++);
            var metadata = await store.UpdateMetadataAsync(key, "consumer", new byte[] { 1, 2 }, default); Assert.IsTrue(metadata.IsSuccess); Assert.AreEqual(1, events); Assert.AreEqual(missing.Version, store.Load(key).Version);
            var before = store.ReadCommittedBytes(key, missing.Version); Assert.IsNull(before.Bytes); Assert.AreEqual(metadata.Value, before.GetMetadata("consumer").Version);
            Assert.AreEqual(DataCode.StaleMetadata, (await store.UpdateMetadataAsync(key, "consumer", new byte[] { 3 }, default)).Code);
            var save = store.SaveAsync(key, new Progress { Level = 9 }, missing.Version); var update = store.UpdateMetadataAsync(key, "consumer", new byte[] { 4 }, metadata.Value);
            Assert.IsTrue((await save).IsSuccess); Assert.IsTrue((await update).IsSuccess); Assert.AreEqual(9, store.Load(key).Value.Level); Assert.AreEqual(2, events);
            var version = store.Load(key).Version; Assert.AreEqual(4, store.ReadCommittedBytes(key, version).GetMetadata("consumer").Bytes[0]);
            await store.FlushAsync(); Reopen(); await store.BootAsync(); Assert.AreEqual(version, store.Load(key).Version); Assert.AreEqual(4, store.ReadCommittedBytes(key, version).GetMetadata("consumer").Bytes[0]);
        }); }
        [UnityTest] public IEnumerator RecoveryPreservesCheckpointAndBadBytes() { return Run(async () => {
            await SaveTwice(); var backup = Envelope.Unpack(File.ReadAllBytes(PathFor() + ".bak"), key.Id); await store.FlushAsync(); store.Dispose(); store = null;
            File.WriteAllBytes(PathFor(), new byte[] { 2, 3 }); Reopen(); Assert.AreEqual(DataCode.Recovered, (await store.BootAsync()).Code);
            var read = store.Load(key); Assert.AreEqual(1, read.Value.Level); Assert.AreEqual(backup.version, read.Version); Assert.AreEqual(backup.checkpoint, read.Checkpoint);
            Assert.AreEqual(1, Directory.GetFiles(directory, "*.rejected-*").Length); Assert.AreEqual(1, key.Decode(backup.schema, backup.payload) is Progress progress ? progress.Level : -1);
            Assert.IsTrue((await store.SaveAsync(key, new Progress { Level = 3 }, read.Version)).IsSuccess);
        }); }
        [UnityTest] public IEnumerator BothCorruptBlockDefaultsAndExplicitResetArchives() { return Run(async () => {
            File.WriteAllBytes(PathFor(), new byte[] { 1 }); File.WriteAllBytes(PathFor() + ".bak", new byte[] { 2 });
            Assert.AreEqual(DataCode.Corrupt, (await store.BootAsync()).Code); Assert.IsNull(store.Load(key).Value);
            Assert.AreEqual(DataCode.Corrupt, (await store.SaveAsync(key, new Progress(), default)).Code);
            Assert.IsTrue((await store.ResetAsync(key, default)).IsSuccess); Assert.AreEqual(DataCode.Missing, store.Load(key).Code); Assert.AreEqual(2, Directory.GetFiles(directory, "*.rejected-*").Length);
            Assert.IsTrue((await store.SaveAsync(key, new Progress { Level = 6 }, store.Load(key).Version)).IsSuccess);
        }); }
        [UnityTest] public IEnumerator FutureSchemaNeverRollsBackBackup() { return Run(async () => {
            await SaveTwice(); await store.FlushAsync(); store.Dispose(); store = null; var primary = Envelope.Unpack(File.ReadAllBytes(PathFor()), key.Id); primary.schema = 999; var future = primary.Pack(); File.WriteAllBytes(PathFor(), future);
            Reopen(); Assert.AreEqual(DataCode.UnsupportedSchema, (await store.BootAsync()).Code); Assert.AreEqual(DataCode.UnsupportedSchema, (await store.SaveAsync(key, new Progress(), default)).Code); CollectionAssert.AreEqual(future, File.ReadAllBytes(PathFor()));
        }); }
        [UnityTest] public IEnumerator BackupIsDecodedAndValidated() { return Run(async () => {
            await SaveTwice(); await store.FlushAsync(); store.Dispose(); store = null; var backup = Envelope.Unpack(File.ReadAllBytes(PathFor() + ".bak"), key.Id); backup.payload = Encoding.UTF8.GetBytes("{\"Level\":-9}"); File.WriteAllBytes(PathFor() + ".bak", backup.Pack()); File.WriteAllBytes(PathFor(), new byte[] { 1 });
            Reopen(); Assert.AreEqual(DataCode.Corrupt, (await store.BootAsync()).Code);
        }); }
        [UnityTest] public IEnumerator ReadDeniedIsNotMissingOrRecovery() { return Run(async () => {
            files.fault = (phase, path) => { if (phase is DataPhase.Read && path.EndsWith(".data")) throw new UnauthorizedAccessException("Fixture denied"); };
            var result = await store.BootAsync(); Assert.AreEqual(DataCode.ReadFailed, result.Code); Assert.IsInstanceOf<UnauthorizedAccessException>(result.Error); Assert.AreEqual(0, Directory.GetFiles(directory).Length);
        }); }
        [UnityTest] public IEnumerator RepairFailureLeavesBackupAndFailsBoot() { return Run(async () => {
            await SaveTwice(); await store.FlushAsync(); var backup = File.ReadAllBytes(PathFor() + ".bak"); store.Dispose(); store = null; File.WriteAllBytes(PathFor(), new byte[] { 1 });
            files.fault = (phase, _) => { if (phase is DataPhase.Repair) throw new IOException("Repair failed"); }; Reopen(); var result = await store.BootAsync(); Assert.AreEqual(DataCode.WriteFailed, result.Code); Assert.AreEqual(DataPhase.Repair, result.Phase); CollectionAssert.AreEqual(backup, File.ReadAllBytes(PathFor() + ".bak"));
        }); }
        [UnityTest] public IEnumerator WriteFailuresKeepCommittedVersionAndBackup() { return Run(async () => {
            await SaveTwice(); var stable = store.Load(key); var primary = File.ReadAllBytes(PathFor());
            foreach (var failedPhase in new[] { DataPhase.TempWrite, DataPhase.TempVerify, DataPhase.Backup, DataPhase.Promote }) {
                files.fault = (phase, _) => { if (phase == failedPhase) throw new IOException("Injected " + phase); };
                var result = await store.SaveAsync(key, new Progress { Level = 10 }, stable.Version); Assert.AreEqual(DataCode.WriteFailed, result.Code, failedPhase.ToString()); Assert.AreEqual(failedPhase, result.Phase); Assert.AreEqual(stable.Version, store.Load(key).Version); CollectionAssert.AreEqual(primary, File.ReadAllBytes(PathFor()));
                files.fault = null; Assert.IsNotNull(Envelope.Unpack(File.ReadAllBytes(PathFor() + ".bak"), key.Id));
            }
            Assert.IsFalse((await store.FlushAsync()).IsSuccess); Reopen(); Assert.IsTrue((await store.BootAsync()).IsSuccess); Assert.AreEqual(2, store.Load(key).Value.Level);
        }); }
        [UnityTest] public IEnumerator CancelWaiterDoesNotWithdrawWrite() { return Run(async () => {
            await store.BootAsync(); var expected = store.Load(key).Version;
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); using var cancel = new CancellationTokenSource();
            files.fault = (phase, _) => { if (phase is DataPhase.TempWrite) { entered.Set(); if (!release.Wait(10000)) throw new TimeoutException(); } };
            var save = store.SaveAsync(key, new Progress { Level = 7 }, expected, cancel.Token);
            while (!entered.IsSet) await Task.Yield(); cancel.Cancel(); Assert.AreEqual(DataCode.Canceled, (await save).Code); release.Set(); files.fault = null;
            Assert.IsTrue((await store.FlushAsync()).IsSuccess); Assert.AreEqual(7, store.Load(key).Value.Level);
        }); }
        [UnityTest] public IEnumerator LegacyBackupImportRestartAndMarker() { return Run(async () => {
            store.Dispose(); key = new DataKey<Progress>(key.Id, "Progress", 1, new ProgressContract(), new LegacyProgress()); store = null;
            File.WriteAllText(Path.Combine(legacyRoot, "old.json"), "{"); File.WriteAllText(Path.Combine(legacyRoot, "old.json.bak"), "{\"Level\":12}"); Reopen();
            Assert.AreEqual(DataCode.Imported, (await store.BootAsync()).Code); Assert.AreEqual(12, store.Load(key).Value.Level); Assert.IsTrue(File.Exists(PathFor() + ".imported"));
            File.WriteAllText(Path.Combine(legacyRoot, "old.json.bak"), "{\"Level\":1}"); await store.FlushAsync(); Reopen(); await store.BootAsync(); Assert.AreEqual(12, store.Load(key).Value.Level);
            await store.FlushAsync(); store.Dispose(); store = null; File.Delete(PathFor()); Reopen(); Assert.AreEqual(DataCode.RecoveryRequired, (await store.BootAsync()).Code);
        }); }
        [UnityTest] public IEnumerator InterruptedMarkerUsesCommittedStoreOnRestart() { return Run(async () => {
            store.Dispose(); key = new DataKey<Progress>(key.Id, "Progress", 1, new ProgressContract(), new LegacyProgress()); store = null; File.WriteAllText(Path.Combine(legacyRoot, "old.json"), "{\"Level\":15}");
            files.fault = (phase, _) => { if (phase is DataPhase.Marker) throw new IOException("Marker interrupted"); }; Reopen(); var result = await store.BootAsync(); Assert.AreEqual(DataCode.WriteFailed, result.Code); Assert.AreEqual(DataPhase.Marker, result.Phase); files.fault = null;
            Reopen(); await store.BootAsync(); Assert.AreEqual(15, store.Load(key).Value.Level);
        }); }
        [UnityTest] public IEnumerator MigrationValidationAndNoOpVersion() { return Run(async () => {
            store.Dispose(); key = new DataKey<Progress>(key.Id, "Progress", 2, new ProgressContract()); store = null; Reopen(); await store.BootAsync();
            var imported = await store.ImportAsync(key, 1, Encoding.UTF8.GetBytes("{\"oldLevel\":5}"), store.Load(key).Version, "Migration"); Assert.IsTrue(imported.IsSuccess); Assert.AreEqual(5, store.Load(key).Value.Level);
            Assert.AreEqual(DataCode.InvalidModel, (await store.SaveAsync(key, new Progress { Level = -1 }, imported.Value.Version)).Code);
            var same = await store.SaveAsync(key, new Progress { Level = 5 }, imported.Value.Version); Assert.AreEqual(imported.Value.Version, same.Value.Version); Assert.AreEqual(imported.Value.Checkpoint, same.Value.Checkpoint);
        }); }
        [UnityTest] public IEnumerator RawWriteGuardAndUnpromotedTemp() { return Run(async () => {
            File.WriteAllText(PathFor() + ".tmp", "uncommitted"); await store.BootAsync(); Assert.AreEqual(DataCode.Missing, store.Load(key).Code);
            await store.SaveAsync(key, new Progress { Level = 2 }, store.Load(key).Version); var stable = store.Load(key); File.WriteAllBytes(PathFor(), new byte[] { 1 });
            Assert.AreEqual(DataCode.ExternalChange, (await store.SaveAsync(key, new Progress { Level = 3 }, stable.Version)).Code); Assert.AreEqual(1, File.ReadAllBytes(PathFor()).Length);
        }); }
        [UnityTest] public IEnumerator ConcurrentFlushWaitersShareAcceptedBarrier() { return Run(async () => {
            await store.BootAsync();
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            files.fault = (phase, _) => { if (phase is DataPhase.TempWrite) { entered.Set(); if (!release.Wait(10000)) throw new TimeoutException(); } };
            var save = store.SaveAsync(key, new Progress { Level = 8 }, store.Load(key).Version);
            while (!entered.IsSet) await Task.Yield();
            var first = store.FlushAsync(); var second = store.FlushAsync(); Assert.IsFalse(first.IsCompleted); Assert.IsFalse(second.IsCompleted);
            release.Set(); files.fault = null; Assert.IsTrue((await first).IsSuccess); Assert.IsTrue((await second).IsSuccess); Assert.IsTrue((await save).IsSuccess);
        }); }
        [UnityTest] public IEnumerator BothLegacyCandidatesInvalidNeverCreateDefaults() { return Run(async () => {
            store.Dispose(); key = new DataKey<Progress>(key.Id, "Progress", 1, new ProgressContract(), new LegacyProgress()); store = null;
            File.WriteAllText(Path.Combine(legacyRoot, "old.json"), "{\"Level\":-1}"); File.WriteAllText(Path.Combine(legacyRoot, "old.json.bak"), "{"); Reopen();
            Assert.AreEqual(DataCode.RecoveryRequired, (await store.BootAsync()).Code); Assert.IsFalse(File.Exists(PathFor())); Assert.AreEqual(DataCode.RecoveryRequired, (await store.SaveAsync(key, new Progress(), default)).Code);
        }); }
        [UnityTest] public IEnumerator FutureEnvelopeNeverFallsBack() { return Run(async () => {
            await SaveTwice(); await store.FlushAsync(); store.Dispose(); store = null;
            var bytes = File.ReadAllBytes(PathFor()); Array.Copy(BitConverter.GetBytes(2), 0, bytes, 4, 4); File.WriteAllBytes(PathFor(), bytes); Reopen();
            Assert.AreEqual(DataCode.UnsupportedSchema, (await store.BootAsync()).Code);
        }); }
        [UnityTest] public IEnumerator CodecIgnoresGlobalJsonDefaults() { return Run(async () => {
            var original = JsonConvert.DefaultSettings;
            try {
                JsonConvert.DefaultSettings = () => new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.All, ReferenceLoopHandling = ReferenceLoopHandling.Ignore };
                await store.BootAsync(); var encoded = store.EncodeSnapshot(key, new Progress { Level = 2 }); StringAssert.DoesNotContain("$type", Encoding.UTF8.GetString(encoded.Value)); Assert.AreEqual(2, store.DecodeSnapshot(key, 1, encoded.Value).Value.Level);
            } finally { JsonConvert.DefaultSettings = original; }
        }); }
        [UnityTest] public IEnumerator EditorBootUsesIsolatedSimulationRoot() { return Run(async () => {
            Assert.IsTrue((await DataSdk.CloseSetAsync()).IsSuccess);
            DataTestFixture.ResetSession();
            var settings = UnityEngine.ScriptableObject.CreateInstance<DataSettings>();
            DataStorageLocation isolated = null;
            try {
                DataTestFixture.ConfigureSecurity(settings);
                var location = PlatformStorage.Resolve(DataBindingMode.On);
                Assert.AreEqual(Path.GetFullPath("Library/RiseOn/DataSimulation/Store"), location.Directory);
                Assert.AreEqual(Path.GetFullPath("Library/RiseOn/DataSimulation/Legacy"), location.LegacyDirectory);
                isolated = new DataStorageLocation(Path.Combine(location.Directory, "Test-" + Guid.NewGuid().ToString("N")),
                    location.LegacyDirectory, location.BindingContext, location.BackupExcluded);
                var sibling = new DataKey<Progress>(Guid.NewGuid(), "Sibling", 1);
                for (var round = 0; round < 2; round++) {
                    DataTestFixture.RegisterWholeSet(settings, isolated, key, sibling);
                    var result = await DataSdk.OpenAsync(default); Assert.IsTrue(result.IsSuccess, result.ToString());
                    Assert.IsNull(DataSdk.Store, "Whole-set boot must not publish the legacy per-key store.");
                    Assert.AreEqual(2, DataSdk.Active.Current.Parts.Count);
                    var loaded = DataSdk.Load(key); Assert.IsTrue(loaded.IsSuccess, loaded.ToString());
                    Assert.AreEqual(round == 0 ? 0 : 7, loaded.Value.Level);
                    Assert.AreEqual(0, DataSdk.Load(sibling).Value.Level);
                    if (round == 0) {
                        var before = DataSdk.Active.Current.Parts[sibling.Id].Capture();
                        Assert.IsTrue((await DataSdk.SaveAsync(key, new Progress { Level = 7 }, loaded.Version)).IsSuccess);
                        Assert.IsTrue((await DataSdk.FlushAsync()).IsSuccess);
                        CollectionAssert.AreEqual(before, DataSdk.Active.Current.Parts[sibling.Id].Capture());
                        Assert.IsTrue(File.Exists(Path.Combine(isolated.Directory, "save-set.data")));
                    }
                    Assert.IsTrue((await DataSdk.CloseSetAsync()).IsSuccess);
                    DataTestFixture.ResetSession();
                }
            } finally {
                try { Assert.IsTrue((await DataSdk.CloseSetAsync()).IsSuccess); }
                finally {
                    DataTestFixture.ResetSession();
                    UnityEngine.Object.DestroyImmediate(settings);
                    if (isolated != null && Directory.Exists(isolated.Directory)) Directory.Delete(isolated.Directory, true);
                }
            }
        }); }
        [UnityTest] public IEnumerator AuxiliaryOnlyLegacySourceIsImportedAndNeverReplayed() { return Run(async () => {
            store.Dispose(); key = new DataKey<Progress>(key.Id, "Progress", 1, new ProgressContract(), new AuxiliaryProgress()); store = null; AuxiliaryProgress.level = 18;
            Reopen(); Assert.AreEqual(DataCode.Imported, (await store.BootAsync()).Code); Assert.AreEqual(18, store.Load(key).Value.Level);
            await store.FlushAsync(); AuxiliaryProgress.level = 3; Reopen(); await store.BootAsync(); Assert.AreEqual(18, store.Load(key).Value.Level);
        }); }
        [UnityTest] public IEnumerator AuxiliarySourceCannotMaskCorruptLegacyFiles() { return Run(async () => {
            store.Dispose(); key = new DataKey<Progress>(key.Id, "Progress", 1, new ProgressContract(), new AuxiliaryProgress()); store = null; AuxiliaryProgress.level = 19;
            File.WriteAllText(Path.Combine(legacyRoot, "old.json"), "{"); Reopen(); Assert.AreEqual(DataCode.RecoveryRequired, (await store.BootAsync()).Code); Assert.IsFalse(File.Exists(PathFor()));
        }); }
        [Test] public void ParentLegacyPathsAreRejectedBeforeReading() {
            var invalid = new DataKey<Progress>(Guid.NewGuid(), "Invalid", 1, importer: new ParentPathProgress());
            Assert.Throws<ArgumentException>(() => new DataStore(directory, new[] { invalid }, legacyRoot));
        }
        [UnityTest] public IEnumerator RecoveringMetadataOnlyEnvelopeStillReportsMissingPayload() { return Run(async () => {
            await store.BootAsync(); var missing = store.Load(key);
            var first = await store.UpdateMetadataAsync(key, "owner", new byte[] { 1 }, default);
            await store.UpdateMetadataAsync(key, "owner", new byte[] { 2 }, first.Value); await store.FlushAsync(); store.Dispose(); store = null;
            File.WriteAllBytes(PathFor(), new byte[] { 1 }); Reopen(); Assert.AreEqual(DataCode.Recovered, (await store.BootAsync()).Code);
            Assert.AreEqual(DataCode.Missing, store.Load(key).Code); Assert.IsNull(store.Load(key).Value); Assert.AreEqual(missing.Version, store.Load(key).Version);
            var snapshot = store.ReadCommittedBytes(key, missing.Version); Assert.AreEqual(DataCode.Missing, snapshot.Code); Assert.IsNull(snapshot.Bytes); Assert.AreEqual(1, snapshot.GetMetadata("owner").Bytes[0]);
        }); }
        private void Reopen() { if (store != null) store.Dispose(); store = new DataStore(directory, new[] { key }, legacyRoot, files); }
        private string PathFor() { return Path.Combine(directory, key.Id.ToString("N") + ".data"); }
        private async Task SaveTwice() { await store.BootAsync(); await store.SaveAsync(key, new Progress { Level = 1 }, store.Load(key).Version); await store.SaveAsync(key, new Progress { Level = 2 }, store.Load(key).Version); }
        private static IEnumerator Run(Func<Task> scenario) { var task = scenario(); while (!task.IsCompleted) yield return null; if (task.IsFaulted) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(task.Exception.GetBaseException()).Throw(); if (task.IsCanceled) Assert.Fail("Scenario canceled unexpectedly."); }
    }
}