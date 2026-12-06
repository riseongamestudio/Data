using System;
using System.Linq;
using System.Text;
using NUnit.Framework;
using RiseOn.Data.Editor;
using RiseOn.Serializables;
using UnityEngine;
namespace RiseOn.Data.Tests {
    public sealed class NestedProgress { public Progress Child = new(); public System.Collections.Generic.Dictionary<string, Progress> Other = new(); public NestedProgress() { } }
    public sealed class UnsupportedDictionary { public System.Collections.Generic.Dictionary<ConcreteBase, int> Values = new(); public UnsupportedDictionary() { } }
    public sealed class UnsupportedModel { public object Polymorphic; public UnsupportedModel() { } }
    public sealed class PathImporter : IDataLegacyImporter<Progress> {
        internal static string Primary = "old.json";
        internal static string Backup = "old.bak";
        public string PrimaryPath => Primary;
        public string BackupPath => Backup;
        public bool HasAuxiliaryData => throw new InvalidOperationException("Validation must not inspect auxiliary data.");
        public Progress Decode(byte[] bytes) { throw new InvalidOperationException("Validation must not decode saves."); }
    }
    public sealed class DataArtifactTests {
        [Test] public void BootHasNoPublicConstructor() { Assert.IsEmpty(typeof(DataBootStep).GetConstructors()); Assert.AreSame(DataSdk.Boot, DataSdk.Boot); }
        private DataSettings settings;
        [SetUp] public void Setup() { settings = ScriptableObject.CreateInstance<DataSettings>(); settings.keys.Add(new DataSlotSettings { guid = "e15bb6fb8fda41bdb3cb375723491181", symbol = "Progress", model = new SerType(typeof(NestedProgress)) }); }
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
        [TestCase("")]
        [TestCase(" ")]
        [TestCase("../outside.json")]
        [TestCase("folder/./old.json")]
        [TestCase("folder\\..\\old.json")]
        [TestCase("/outside.json")]
        [TestCase("C:\\outside.json")]
        [TestCase("RiseOn/Data")]
        [TestCase("RiseOn/Data/old.json")]
        [TestCase("RiseOn\\Data\\old.json")]
        public void CatalogRejectsInvalidPrimaryAndBackupPaths(string path) {
            settings.keys[0].model = new SerType(typeof(Progress)); settings.keys[0].legacyImporter = new SerType(typeof(PathImporter));
            try {
                PathImporter.Primary = path; PathImporter.Backup = "old.bak";
                Assert.Throws<ArgumentException>(() => DataArtifacts.Generate(settings));
                Assert.IsTrue(DataArtifacts.Issues(settings).Any(issue => issue.Blocking));
                Assert.Throws<UnityEditor.Build.BuildFailedException>(() => DataBuildGuard.Validate(settings));
                PathImporter.Primary = "old.json"; PathImporter.Backup = path;
                Assert.Throws<ArgumentException>(() => DataArtifacts.Generate(settings));
                Assert.IsTrue(DataArtifacts.Issues(settings).Any(issue => issue.Blocking));
                Assert.Throws<UnityEditor.Build.BuildFailedException>(() => DataBuildGuard.Validate(settings));
            } finally { PathImporter.Primary = "old.json"; PathImporter.Backup = "old.bak"; }
        }
        [Test] public void CatalogAllowsConcreteBaseGraphAndSafeLegacyPaths() {
            settings.keys[0].model = new SerType(typeof(ConcreteGraph)); DataArtifacts.Generate(settings);
            settings.keys[0].model = new SerType(typeof(Progress)); settings.keys[0].legacyImporter = new SerType(typeof(PathImporter));
            try { PathImporter.Primary = "RiseOn/Database/old.json"; PathImporter.Backup = "folder/old.bak"; DataArtifacts.Generate(settings); }
            finally { PathImporter.Primary = "old.json"; PathImporter.Backup = "old.bak"; }
        }
        [Test] public void CatalogRejectsObjectDictionaryKeys() {
            settings.keys[0].model = new SerType(typeof(UnsupportedDictionary));
            Assert.Throws<InvalidOperationException>(() => DataArtifacts.Generate(settings));
        }
        [Test] public void InvalidSymbolsAreBlocked() { Assert.IsFalse(DataArtifacts.ValidSymbol("class")); Assert.IsFalse(DataArtifacts.ValidSymbol("12Progress")); Assert.IsTrue(DataArtifacts.ValidSymbol("Progress")); }
    }
}