using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using RiseOn.Core.Editor;
using RiseOn.Core.TestSupport;
using RiseOn.Data.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Tests {
    public sealed class DataSecurityWorkflowTests {
        private DataSettings settings;
        private const string Fixture = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        [SetUp] public void SetUp() {
            settings = ScriptableObject.CreateInstance<DataSettings>();
            settings.gameId = "11111111-1111-1111-1111-111111111111";
            settings.keyId = "22222222-2222-2222-2222-222222222222";
            settings.saveBudget = 4096;
        }
        [TearDown] public void TearDown() { UnityEngine.Object.DestroyImmediate(settings); }
        private DataSecurityAction Action(string id) => new(id, () => settings, () => "fixture-revision");
        private static ActionResult Apply(DataSecurityAction action, ActionPlan plan) {
            ActionResult result = null;
            ActionTestUtility.Run(() => result = action.Apply(plan, plan.revision));
            return result;
        }
        [TestCase("{}")]
        [TestCase("{\"bindToDevice\":false}")]
        [TestCase("{\"bindToDevice\":\"false\",\"saveBudget\":4096}")]
        [TestCase("{\"bindToDevice\":true,\"saveBudget\":122}")]
        [TestCase("{\"bindToDevice\":true,\"saveBudget\":4096,\"rootMaterialHex\":\"synthetic\"}")]
        [TestCase("{\"bindToDevice\":true,\"bindToDevice\":false,\"saveBudget\":4096}")]
        public void ConfigureRejectsIncompleteCoercedSecretAndInvalidInput(string json) {
            Assert.Throws<ArgumentException>(() => Action(DataSecurityAction.Configure).Preview(json));
            Assert.IsTrue(settings.bindToDevice); Assert.AreEqual(4096, settings.saveBudget);
        }
        [Test] public void SharedPolicyChecksIdsMaterialShapeAndWholeEnvelopeMinimum() {
            Assert.IsTrue(DataSecurityPolicy.Valid(settings.gameId, settings.keyId, Fixture, 123));
            Assert.IsFalse(DataSecurityPolicy.Valid(settings.gameId, settings.keyId, Fixture, 122));
            Assert.IsFalse(DataSecurityPolicy.Valid(Guid.Empty.ToString(), settings.keyId, Fixture, 4096));
            Assert.IsFalse(DataSecurityPolicy.Valid(settings.gameId, "invalid", Fixture, 4096));
            Assert.IsFalse(DataSecurityPolicy.Valid(settings.gameId, settings.keyId, new string('g', 64), 4096));
            Assert.IsFalse(DataSecurityPolicy.Valid(settings.gameId, settings.keyId, null, 4096));
        }
        [Test] public void ConfigurePreviewIsReadOnlyAndRoundTripPlanAppliesWithUndo() {
            var action = Action(DataSecurityAction.Configure);
            var plan = action.Preview("{\"bindToDevice\":false,\"saveBudget\":8192}");
            Assert.IsTrue(settings.bindToDevice); Assert.AreEqual(4096, settings.saveBudget);
            StringAssert.Contains("4096", plan.preparationJson);
            plan = JsonConvert.DeserializeObject<ActionPlan>(JsonConvert.SerializeObject(plan));
            Assert.AreEqual("applied", Apply(action, plan).status);
            Assert.IsFalse(settings.bindToDevice); Assert.AreEqual(8192, settings.saveBudget);
            Undo.FlushUndoRecordObjects(); Undo.PerformUndo();
            Assert.IsTrue(settings.bindToDevice); Assert.AreEqual(4096, settings.saveBudget);
        }
        [Test] public void ConfigureNoOpAndUnsavedProfileDriftAreFenced() {
            var action = Action(DataSecurityAction.Configure);
            var plan = action.Preview("{\"bindToDevice\":true,\"saveBudget\":4096}");
            Assert.AreEqual("noOp", Apply(action, plan).status);
            settings.bindToDevice = false;
            Assert.AreEqual("stalePlan", Apply(action, plan).status);
            Assert.IsFalse(settings.bindToDevice);
        }
        [Test] public void DirectMutationOutsideServiceIsRejected() {
            var action = Action(DataSecurityAction.Configure);
            var plan = action.Preview("{\"bindToDevice\":false,\"saveBudget\":8192}");
            Assert.Throws<InvalidOperationException>(() => action.Apply(plan, plan.revision));
            Assert.IsTrue(settings.bindToDevice);
        }
        [Test] public void PlanAndSnapshotNeverContainRootMaterial() {
            settings.rootMaterialHex = Fixture;
            var plan = Action(DataSecurityAction.Fill).Preview("{}");
            StringAssert.DoesNotContain(Fixture, JsonConvert.SerializeObject(plan));
            StringAssert.DoesNotContain(Fixture, DataAuthoringReview.Snapshot(settings));
            StringAssert.DoesNotContain("rootMaterialHex", DataAuthoringReview.Snapshot(settings));
        }
        [Test] public void OldSnapshotMaterialIsRemovedWithoutRestoringIt() {
            var snapshot = "{\"rootMaterialHex\":\"" + Fixture + "\",\"saveBudget\":4096}";
            var safe = DataAuthoringReview.WithoutMaterial(snapshot);
            StringAssert.DoesNotContain(Fixture, safe);
            settings.rootMaterialHex = "current-fixture";
            JsonUtility.FromJsonOverwrite(safe, settings);
            Assert.AreEqual("current-fixture", settings.rootMaterialHex);
        }
        [Test] public void DiscardProjectionDropsUnknownSerializedState() {
            var safe = DataAuthoringReview.WithoutMaterial("{\"RootMaterialHex\":\"synthetic-fixture\",\"fingerprint\":\"unreviewed\",\"saveBudget\":4096}");
            StringAssert.DoesNotContain("synthetic-fixture", safe);
            StringAssert.DoesNotContain("fingerprint", safe);
            StringAssert.Contains("4096", safe);
        }
        [Test] public void FillCreatesOnlyTheMissingValuesOnceAndSupportsUndo() {
            var game = settings.gameId; var key = settings.keyId;
            var action = Action(DataSecurityAction.Fill); var plan = action.Preview("{}");
            Assert.IsNull(settings.rootMaterialHex);
            var result = Apply(action, plan);
            Assert.AreEqual("applied", result.status);
            Assert.AreEqual(game, settings.gameId); Assert.AreEqual(key, settings.keyId); Assert.AreEqual(4096, settings.saveBudget);
            Assert.IsTrue(DataSecurityPolicy.Valid(settings.gameId, settings.keyId, settings.rootMaterialHex, settings.saveBudget));
            var material = settings.rootMaterialHex;
            Assert.IsFalse(JsonConvert.SerializeObject(result).Contains(material), "The result must not carry the key.");
            Assert.IsFalse(JsonConvert.SerializeObject(action.Preview("{}")).Contains(material), "A plan must not carry the key.");
            Assert.AreEqual("noOp", Apply(action, action.Preview("{}")).status);
            Assert.IsTrue(material == settings.rootMaterialHex, "An existing key is never replaced.");
            Undo.FlushUndoRecordObjects(); Undo.PerformUndo();
            Assert.IsTrue(string.IsNullOrEmpty(settings.rootMaterialHex));
        }
        [Test] public void FillSetsEveryValueOfEmptySettings() {
            settings.gameId = settings.keyId = null; settings.saveBudget = 0;
            var action = Action(DataSecurityAction.Fill);
            Assert.AreEqual("applied", Apply(action, action.Preview("{}")).status);
            Assert.IsTrue(DataSecurityPolicy.Valid(settings.gameId, settings.keyId, settings.rootMaterialHex, settings.saveBudget));
            Assert.AreEqual(DataSecurityPolicy.DefaultBudget, settings.saveBudget);
        }
        [Test] public void FillNeverReplacesInvalidExistingValuesAndTakesNoInput() {
            var action = Action(DataSecurityAction.Fill);
            Assert.Throws<ArgumentException>(() => action.Preview("{\"rootMaterialHex\":\"synthetic\"}"));
            settings.rootMaterialHex = "invalid-existing-fixture";
            Assert.AreEqual("noOp", Apply(action, action.Preview("{}")).status);
            Assert.AreEqual("invalid-existing-fixture", settings.rootMaterialHex);
        }
        [Test] public void RevisionDriftInvalidatesProfilePlan() {
            var revision = "before";
            var action = new DataSecurityAction(DataSecurityAction.Configure, () => settings, () => revision);
            var plan = action.Preview("{\"bindToDevice\":false,\"saveBudget\":123}"); revision = "after";
            Assert.AreEqual("stalePlan", Apply(action, plan).status); Assert.IsTrue(settings.bindToDevice);
        }
    }
    public sealed class DataInspectorCloseTests {
        [Test] public void CloseQueueRetainsAdmittedIoUntilCompletionAndReportsFailureOnce() {
            var admitted = new TaskCompletionSource<bool>(); var queue = new DataCloseQueue();
            queue.Add(() => admitted.Task);
            Assert.AreEqual(1, queue.Count); Assert.AreEqual(0, queue.Drain()); Assert.AreEqual(1, queue.Count);
            admitted.SetException(new Exception("synthetic IO failure"));
            Assert.AreEqual(1, queue.Drain()); Assert.AreEqual(0, queue.Count); Assert.AreEqual(0, queue.Drain());
        }
        [Test] public void CloseQueueHandlesSuccessfulCanceledSynchronousAndNullClosers() {
            var queue = new DataCloseQueue();
            queue.Add(() => Task.CompletedTask);
            queue.Add(() => Task.FromCanceled(new CancellationToken(true)));
            queue.Add(() => throw new Exception("synthetic failure"));
            queue.Add(() => null);
            Assert.AreEqual(3, queue.Drain()); Assert.AreEqual(0, queue.Count);
        }
    }
}