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
    public sealed class DataKeyTests {
        private readonly DataKey<Progress> key = new(Guid.NewGuid(), "Progress", 1, new ProgressContract());
        [Test] public void SubtypesAreRejectedInsteadOfLosingTheirFields() {
            var graph = new DataKey<ConcreteGraph>(Guid.NewGuid(), "Graph", 1);
            var derived = new ConcreteDerived { Value = 3, Extra = 42 };
            var saved = graph.Encode(new ConcreteGraph { Member = new ConcreteBase { Value = 1 }, Optional = 4 });
            Assert.AreEqual(4, ((ConcreteGraph)graph.Decode(1, saved)).Optional);
            foreach (var model in new[] {
                new ConcreteGraph { Member = derived }, new ConcreteGraph { Array = new ConcreteBase[] { derived } },
                new ConcreteGraph { List = new List<ConcreteBase> { derived } },
                new ConcreteGraph { Dictionary = new Dictionary<string, ConcreteBase> { ["x"] = derived } },
                new ConcreteGraph { Nested = new List<List<ConcreteBase>> { new() { derived } } }
            }) Assert.Catch(() => graph.Encode(model));
            Assert.Catch(() => new DataKey<ConcreteBase>(Guid.NewGuid(), "Base", 1).Encode(derived));
            var objects = new DataKey<ObjectKeyGraph>(Guid.NewGuid(), "ObjectKeys", 1);
            Assert.Catch(() => objects.Encode(new ObjectKeyGraph { Values = new Dictionary<ConcreteBase, int> { [derived] = 1 } }));
        }
        [Test] public void OldSchemaIsMigratedAndValidated() {
            var second = new DataKey<Progress>(key.Id, "Progress", 2, new ProgressContract());
            Assert.AreEqual(5, ((Progress)second.Decode(1, Encoding.UTF8.GetBytes("{\"oldLevel\":5}"))).Level);
            Assert.Catch(() => second.Decode(1, Encoding.UTF8.GetBytes("{\"oldLevel\":-1}")));
            Assert.Throws<DataSchemaException>(() => key.Decode(2, second.Encode(new Progress())));
            Assert.Catch(() => key.Encode(new Progress { Level = -1 }));
        }
        [Test] public void GlobalJsonDefaultsAreIgnored() {
            var original = JsonConvert.DefaultSettings;
            try {
                JsonConvert.DefaultSettings = () => new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.All };
                StringAssert.DoesNotContain("$type", Encoding.UTF8.GetString(key.Encode(new Progress { Level = 2 })));
            } finally { JsonConvert.DefaultSettings = original; }
        }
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
        private static IEnumerator Run(Func<Task> scenario) { var task = scenario(); while (!task.IsCompleted) yield return null; if (task.IsFaulted) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(task.Exception.GetBaseException()).Throw(); if (task.IsCanceled) Assert.Fail("Scenario canceled unexpectedly."); }
    }
}