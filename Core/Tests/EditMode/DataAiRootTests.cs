using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RiseOn.Data.Editor;
using RiseOn.Serialization;
using RiseOn.Core.Editor;
using RiseOn.Core.TestSupport;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Tests {
    public sealed class DataAiRootTests {
        [Test] public void TypedCatalogInputRejectsUnknownMembers() {
            Assert.Throws<ArgumentException>(() => IssueService.Preview("data.keys.set", "{\"key\":\"x\",\"symbol\":\"Progress\",\"schema\":1,\"propertyPath\":\"hack\"}"));
        }
        [Test] public void RenameParserAcceptsTheAdvertisedSinglePairShape() {
            var parsed = DataNamedAction.ParseRename("{\"from\":\"OldName\",\"to\":\"NewName\"}");
            Assert.That(parsed, Has.Length.EqualTo(1)); Assert.That(parsed[0].from, Is.EqualTo("OldName")); Assert.That(parsed[0].to, Is.EqualTo("NewName"));
        }
        [TestCase("{\"from\":\"A\",\"to\":\"B\",\"items\":[{\"from\":\"C\",\"to\":\"D\"}]}")]
        [TestCase("{\"items\":[]}")]
        [TestCase("{\"items\":[null]}")]
        [TestCase("{\"items\":[{\"from\":\"A\",\"to\":\"B\"},{\"from\":\"A\",\"to\":\"C\"}]}")]
        [TestCase("{\"from\":\"A\",\"to\":\"A\"}")]
        [TestCase("{\"from\":\"A\"}")]
        public void RenameInputsRejectAmbiguousIncompleteOrConflictingMeaning(string json) {
            foreach (var id in new[] { "data.renames.preview", "data.renames.apply" }) Assert.Throws<ArgumentException>(() => IssueService.Preview(id, json));
        }
        [Test] public void RenameBatchAndSingleNormalizeToTheSameMeaning() {
            var single = DataNamedAction.ParseRename("{\"from\":\"OldName\",\"to\":\"NewName\"}");
            var input = new DataRenameInput { items = new[] { new DataRenamePair { from = "OldName", to = "NewName" } } };
            foreach (var json in new[] { "{\"items\":[{\"from\":\"OldName\",\"to\":\"NewName\"}]}", JsonUtility.ToJson(input), ActionInput.Serialize(input), "{\"from\":\"OldName\",\"to\":\"NewName\",\"items\":[]}" }) {
                var batch = DataNamedAction.ParseRename(json);
                Assert.That(batch.Select(pair => (pair.from, pair.to)), Is.EqualTo(single.Select(pair => (pair.from, pair.to))), json);
                foreach (var id in new[] { "data.renames.preview", "data.renames.apply" }) Assert.DoesNotThrow(() => IssueService.Preview(id, json), json);
            }
        }
        [Test] public void CreatedSettingsAreReadyToApply() {
            if (DataSettings.Current != null) Assert.Ignore("The test project already has Data settings.");
            using var guard = new FileGuard(DataSettings.AssetPath);
            ActionTestUtility.Run(() => DataSettingsProvider.CreateAsset());
            Assert.IsTrue(DataArtifacts.ValidSecurity(DataSettings.Current));
            Assert.AreEqual(DataSecurityPolicy.DefaultBudget, DataSettings.Current.saveBudget);
            Assert.IsFalse(DataArtifacts.HasPending(DataSettings.Current));
        }
        [Test] public void GeneratedByteDriftIsARealChangeAndSecondApplyDoesNotRewrite() {
            using var guard = new FileGuard(DataSettings.AssetPath, DataArtifacts.SourcePath, DataArtifacts.LinkPath);
            ActionTestUtility.Run(() => DataSettingsProvider.CreateAsset()); var settings = DataSettings.Current;
            var snapshot = EditorJsonUtility.ToJson(settings);
            try {
                DataTestFixture.ConfigureSecurity(settings);
                settings.keys.Clear(); settings.keys.Add(new DataSlotSettings { symbol = "Progress", model = new SerType(typeof(Progress)) }); ActionTestUtility.Run(() => DataArtifacts.Apply(settings));
                File.AppendAllText(DataArtifacts.SourcePath, "\n// external edit");
                var preview = IssueService.Preview("data.catalog.apply", "{}"); Assert.That(preview.changes.Any(change => change.beforeHash != change.afterHash), Is.True);
                var applied = IssueService.ApplyPlan(preview, preview.revision); Assert.That(applied.changed, Is.True); Assert.That(applied.status, Is.EqualTo("applied"));
                var time = File.GetLastWriteTimeUtc(DataArtifacts.SourcePath); var bytes = File.ReadAllBytes(DataArtifacts.SourcePath);
                var next = IssueService.Preview("data.catalog.apply", "{}"); var result = IssueService.ApplyPlan(next, next.revision);
                Assert.That(result.status, Is.EqualTo("noOp")); Assert.That(result.changed, Is.False); CollectionAssert.AreEqual(bytes, File.ReadAllBytes(DataArtifacts.SourcePath)); Assert.That(File.GetLastWriteTimeUtc(DataArtifacts.SourcePath), Is.EqualTo(time));
            } finally { EditorJsonUtility.FromJsonOverwrite(snapshot, settings); }
        }
        [Test] public void DraftKeyEditsUseTheSameRegisteredServiceAndPreserveAppliedIdentity() {
            using var guard = new FileGuard(DataSettings.AssetPath); ActionTestUtility.Run(() => DataSettingsProvider.CreateAsset()); var settings = DataSettings.Current; var snapshot = EditorJsonUtility.ToJson(settings);
            try {
                var key = Guid.NewGuid().ToString("N"); var json = JsonUtility.ToJson(new DataRowInput { key = key, symbol = "NewKey", schema = 2 });
                var plan = IssueService.Preview("data.keys.add", json); Assert.That(IssueService.ApplyPlan(plan, plan.revision).status, Is.EqualTo("applied"));
                var row = settings.keys.Single(value => value.guid == key); row.appliedSymbol = "Original"; EditorUtility.SetDirty(settings); AssetDatabase.SaveAssetIfDirty(settings);
                json = JsonUtility.ToJson(new DataRowInput { key = key, symbol = "Renamed", schema = 3 }); plan = IssueService.Preview("data.keys.update", json); Assert.That(IssueService.ApplyPlan(plan, plan.revision).status, Is.EqualTo("applied"));
                Assert.That(row.appliedSymbol, Is.EqualTo("Original")); Assert.That(row.symbol, Is.EqualTo("Renamed"));
            } finally { EditorJsonUtility.FromJsonOverwrite(snapshot, settings); }
        }
    }
}