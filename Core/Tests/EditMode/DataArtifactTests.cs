using System;
using System.Linq;
using System.IO;
using System.Text;
using NUnit.Framework;
using RiseOn.Data.Editor;
using RiseOn.Serialization;
using UnityEngine;
namespace RiseOn.Data.Tests {
    public sealed class NestedProgress { public Progress Child = new(); public System.Collections.Generic.Dictionary<string, Progress> Other = new(); public NestedProgress() { } }
    public sealed class UnsupportedDictionary { public System.Collections.Generic.Dictionary<ConcreteBase, int> Values = new(); public UnsupportedDictionary() { } }
    public sealed class UnsupportedModel { public object Polymorphic; public UnsupportedModel() { } }
    public sealed class DataArtifactTests {
        [Test] public void BootHasNoPublicConstructor() { Assert.IsEmpty(typeof(DataBootStep).GetConstructors()); Assert.AreSame(DataSdk.Boot, DataSdk.Boot); }
        private DataSettings settings;
        [SetUp] public void Setup() { settings = ScriptableObject.CreateInstance<DataSettings>(); DataTestFixture.ConfigureSecurity(settings); settings.keys.Add(new DataSlotSettings { guid = "e15bb6fb8fda41bdb3cb375723491181", symbol = "Progress", model = new SerType(typeof(NestedProgress)) }); }
        [TearDown] public void Teardown() { UnityEngine.Object.DestroyImmediate(settings); }
        [Test] public void GeneratorIsDeterministicAndPreservesNestedMembers() {
            var first = DataArtifacts.Generate(settings); var second = DataArtifacts.Generate(settings);
            CollectionAssert.AreEqual(first.source, second.source); CollectionAssert.AreEqual(first.link, second.link);
            var link = Encoding.UTF8.GetString(first.link); StringAssert.Contains(typeof(Progress).FullName, link); StringAssert.Contains(typeof(NestedProgress).FullName, link);
            StringAssert.DoesNotContain("\r", link); StringAssert.DoesNotContain("\r\r\n", Encoding.UTF8.GetString(first.source));
            settings.keys[0].symbol = "Renamed"; var renamed = DataArtifacts.Generate(settings); StringAssert.Contains(settings.keys[0].guid, Encoding.UTF8.GetString(renamed.source)); CollectionAssert.AreEqual(first.link, renamed.link);
        }
        [Test] public void GeneratorRejectsUnsupportedGraphAndDuplicateIdentity() {
            settings.keys[0].model = new SerType(typeof(UnsupportedModel)); Assert.Throws<InvalidOperationException>(() => DataArtifacts.Generate(settings));
            settings.keys[0].model = new SerType(typeof(Progress)); settings.keys.Add(new DataSlotSettings { guid = settings.keys[0].guid, symbol = "Other", model = new SerType(typeof(Progress)) }); Assert.Throws<InvalidOperationException>(() => DataArtifacts.Generate(settings));
        }
        [Test] public void MoveKeyPutsTheKeyAtTheIndexAndRejectsUnknownKeysAndPlaces() {
            settings.keys.Clear();
            var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString("N")).ToArray();
            foreach (string id in ids) settings.keys.Add(new DataSlotSettings { guid = id, symbol = "Key" + id });
            Assert.That(Move(ids[0], 2), Is.EqualTo("applied"));
            Assert.That(settings.keys.Select(key => key.guid), Is.EqualTo(new[] { ids[1], ids[2], ids[0] }));
            Assert.That(Move(ids[0], 2), Is.EqualTo("noOp"));
            Assert.That(Move(ids[0], 3), Is.EqualTo("invalidInput"));
            Assert.That(Move(Guid.NewGuid().ToString("N"), 0), Is.EqualTo("notFound"));
            string Move(string key, int index) => DataNamedAction.MoveKey(settings, JsonUtility.ToJson(new DataMoveInput { key = key, index = index })).status;
        }
        [Test] public void CatalogAllowsConcreteBaseGraph() {
            settings.keys[0].model = new SerType(typeof(ConcreteGraph)); DataArtifacts.Generate(settings);
        }
        [Test] public void CatalogRejectsObjectDictionaryKeys() {
            settings.keys[0].model = new SerType(typeof(UnsupportedDictionary));
            Assert.Throws<InvalidOperationException>(() => DataArtifacts.Generate(settings));
        }
        [TestCase("__arglist")]
        [TestCase("__makeref")]
        [TestCase("__reftype")]
        [TestCase("__refvalue")]
        public void CompilerTokensBlockGeneration(string symbol) {
            settings.keys[0].symbol = symbol;
            Assert.IsFalse(DataArtifacts.ValidSymbol(symbol));
            Assert.Throws<InvalidOperationException>(() => DataArtifacts.Generate(settings));
        }
        [Test] public void InvalidSymbolsAreBlocked() { Assert.IsFalse(DataArtifacts.ValidSymbol("class")); Assert.IsFalse(DataArtifacts.ValidSymbol("12Progress")); Assert.IsTrue(DataArtifacts.ValidSymbol("Progress")); }
    }
}