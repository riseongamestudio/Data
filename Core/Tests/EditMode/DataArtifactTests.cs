﻿using System;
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
    public sealed class PathImporter : IDataLegacyImporter<Progress> {
        internal static string primary = "old.json";
        internal static string backup = "old.bak";
        public string PrimaryPath => primary;
        public string BackupPath => backup;
        public bool HasAuxiliaryData => throw new InvalidOperationException("Validation must not inspect auxiliary data.");
        public Progress Decode(byte[] bytes) { throw new InvalidOperationException("Validation must not decode saves."); }
    }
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
            var legacyRoot = Path.GetFullPath("Library/RiseOn/DataArtifactTests");
            var storeRoot = Path.Combine(legacyRoot, "RiseOn", "Data");
            var legacyKey = new DataKey<Progress>(Guid.ParseExact(settings.keys[0].guid, "N"), "Progress", 1, importer: new PathImporter());
            try {
                PathImporter.primary = path; PathImporter.backup = "old.bak";
                Assert.Throws<ArgumentException>(() => new DataStore(storeRoot, new[] { legacyKey }, legacyRoot));
                RejectLegacyCatalog();
                Assert.IsTrue(DataArtifacts.Issues(settings).Any(issue => issue.blocking));
                Assert.Throws<UnityEditor.Build.BuildFailedException>(() => DataBuildGuard.Validate(settings));
                PathImporter.primary = "old.json"; PathImporter.backup = path;
                Assert.Throws<ArgumentException>(() => new DataStore(storeRoot, new[] { legacyKey }, legacyRoot));
                RejectLegacyCatalog();
                Assert.IsTrue(DataArtifacts.Issues(settings).Any(issue => issue.blocking));
                Assert.Throws<UnityEditor.Build.BuildFailedException>(() => DataBuildGuard.Validate(settings));
            } finally { PathImporter.primary = "old.json"; PathImporter.backup = "old.bak"; }
        }
        [Test] public void CatalogAllowsConcreteBaseGraphAndRejectsSafeLegacyPaths() {
            settings.keys[0].model = new SerType(typeof(ConcreteGraph)); DataArtifacts.Generate(settings);
            settings.keys[0].model = new SerType(typeof(Progress)); settings.keys[0].legacyImporter = new SerType(typeof(PathImporter));
            try {
                PathImporter.primary = "RiseOn/Database/old.json"; PathImporter.backup = "folder/old.bak";
                var legacyRoot = Path.GetFullPath("Library/RiseOn/DataArtifactTests");
                var storeRoot = Path.Combine(legacyRoot, "RiseOn", "Data");
                var legacyKey = new DataKey<Progress>(Guid.ParseExact(settings.keys[0].guid, "N"), "Progress", 1, importer: new PathImporter());
                using var legacy = new DataStore(storeRoot, new[] { legacyKey }, legacyRoot);
                RejectLegacyCatalog();
                Assert.IsTrue(DataArtifacts.Issues(settings).Any(issue => issue.blocking));
                Assert.Throws<UnityEditor.Build.BuildFailedException>(() => DataBuildGuard.Validate(settings));
            }
            finally { PathImporter.primary = "old.json"; PathImporter.backup = "old.bak"; }
        }
        private void RejectLegacyCatalog() {
            var error = Assert.Throws<InvalidOperationException>(() => DataArtifacts.Generate(settings));
            StringAssert.Contains("Whole-save-set catalogs do not support legacy importers", error.Message);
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