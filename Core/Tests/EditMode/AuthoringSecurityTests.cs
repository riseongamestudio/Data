﻿using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using RiseOn.Data.Editor;
using RiseOn.Serialization;
using RiseOn.Core.TestSupport;
using UnityEngine;

namespace RiseOn.Data.Tests {
    public sealed class SecurityAuthoringModel { public int Count; }

    public sealed class PassiveSecurityModel {
        public static int Constructions;
        public PassiveSecurityModel() { Constructions++; }
        public int Count;
    }

    // Managed pure workflow cases run separately; these asset/reflection cases require Unity.
    public sealed class AuthoringSecurityTests {
        private DataSettings settings;
        private const string FixtureRoot = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        [SetUp] public void SetUp() {
            settings = ScriptableObject.CreateInstance<DataSettings>();
            settings.keys.Add(new DataSlotSettings {
                guid = "a1111111111111111111111111111111", symbol = "SecurityProgress",
                model = new SerType(typeof(SecurityAuthoringModel))
            });
            settings.gameId = "11111111-1111-1111-1111-111111111111";
            settings.keyId = "22222222-2222-2222-2222-222222222222";
            settings.rootMaterialHex = FixtureRoot;
            settings.saveBudget = 4096;
        }
        [TearDown] public void TearDown() { UnityEngine.Object.DestroyImmediate(settings); }

        [TestCase("game"), TestCase("key"), TestCase("root"), TestCase("budget")]
        public void InvalidSecurityBlocksApplyBeforeGeneratedWrites(string field) {
            if (field == "game") settings.gameId = Guid.Empty.ToString();
            if (field == "key") settings.keyId = "invalid";
            if (field == "root") settings.rootMaterialHex = new string('g', 64);
            if (field == "budget") settings.saveBudget = 122;
            var beforeSource = Read(DataArtifacts.SourcePath);
            var beforeLink = Read(DataArtifacts.LinkPath);
            var issue = DataArtifacts.Issues(settings).First(x => x.id == "data/security/unconfigured");
            Assert.IsTrue(issue.blocking);
            var error = Assert.Throws<InvalidOperationException>(() => ActionTestUtility.Run(() => DataArtifacts.Apply(settings)));
            StringAssert.DoesNotContain(FixtureRoot, error.Message);
            CollectionAssert.AreEqual(beforeSource, Read(DataArtifacts.SourcePath));
            CollectionAssert.AreEqual(beforeLink, Read(DataArtifacts.LinkPath));
        }

        [Test] public void GeneratedWholeSetRegistrationContainsNoSecurityMaterial() {
            var generated = DataArtifacts.Generate(settings);
            var source = Encoding.UTF8.GetString(generated.source);
            StringAssert.Contains("DataCatalog.RegisterConstructed", source);
            StringAssert.Contains("DataCatalog.DeclareGenerated", source);
            StringAssert.DoesNotContain("DataCatalog.RegisterGenerated(", source);
            StringAssert.DoesNotContain(FixtureRoot, source);
            StringAssert.DoesNotContain(FixtureRoot, Encoding.UTF8.GetString(generated.link));
        }

        [Test] public void DiscardPreservesInitializedIdsAndTracksExplicitBindingOff() {
            settings.gameId = settings.keyId = null;
            settings.appliedAuthoring = DataArtifacts.Authoring(settings);
            var game = settings.gameId = "11111111-1111-1111-1111-111111111111";
            var key = settings.keyId = "22222222-2222-2222-2222-222222222222";
            settings.bindToDevice = false;
            Assert.IsTrue(DataArtifacts.HasPending(settings));
            ActionTestUtility.Run(() => DataArtifacts.Discard(settings));
            Assert.AreEqual(game, settings.gameId);
            Assert.AreEqual(key, settings.keyId);
            Assert.Throws<InvalidOperationException>(() => DataSecurityPolicy.RequireEmptyIds(settings.gameId, settings.keyId));
        }

        [Test] public void PassiveReviewDoesNotConstructGameDefaultsOrAcquireMaterial() {
            settings.keys[0].model = new SerType(typeof(PassiveSecurityModel));
            PassiveSecurityModel.Constructions = 0;
            var acquisitions = 0;
            var sourceBefore = Read(DataArtifacts.SourcePath); var linkBefore = Read(DataArtifacts.LinkPath);
            using (DataSecurityProvisioning.Register(() => { acquisitions++; throw new InvalidOperationException("Fixture must not acquire during review."); })) {
                DataArtifacts.Generate(settings);
                DataArtifacts.Issues(settings).ToArray();
                new DataSecurityAction(DataSecurityAction.Status, () => settings, () => "fixture").Preview("{}");
            }
            Assert.AreEqual(0, PassiveSecurityModel.Constructions); Assert.AreEqual(0, acquisitions);
            CollectionAssert.AreEqual(sourceBefore, Read(DataArtifacts.SourcePath)); CollectionAssert.AreEqual(linkBefore, Read(DataArtifacts.LinkPath));
        }

        [Test] public void DiscardCannotRestoreMaterialFromAnOlderSnapshot() {
            settings.appliedAuthoring = DataArtifacts.Authoring(settings);
            var old = Newtonsoft.Json.Linq.JObject.Parse(settings.appliedAuthoring);
            old["rootMaterialHex"] = new string('b', 64);
            settings.appliedAuthoring = old.ToString();
            ActionTestUtility.Run(() => DataArtifacts.Discard(settings));
            Assert.AreEqual(FixtureRoot, settings.rootMaterialHex);
            StringAssert.DoesNotContain("rootMaterialHex", settings.appliedAuthoring);
            StringAssert.DoesNotContain(FixtureRoot, DataArtifacts.Authoring(settings));
        }

        private static byte[] Read(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;
    }
}