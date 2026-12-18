﻿using System;
using System.Linq;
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
        [Test] public void StatusAndSnapshotNeverContainRootMaterial() {
            settings.rootMaterialHex = Fixture;
            var status = Action(DataSecurityAction.Status);
            var plan = status.Preview("{}");
            StringAssert.DoesNotContain(Fixture, JsonConvert.SerializeObject(plan));
            StringAssert.DoesNotContain(Fixture, DataAuthoringReview.Snapshot(settings));
            StringAssert.DoesNotContain("rootMaterialHex", DataAuthoringReview.Snapshot(settings));
            Assert.AreEqual("previewed", Apply(status, plan).status);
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
        [Test] public void ProvisionRejectsInlineMaterialAndNeverReplacesInvalidExistingMaterial() {
            var calls = 0;
            using var source = DataSecurityProvisioning.Register(() => { calls++; return new byte[32]; });
            var action = Action(DataSecurityAction.Provision);
            Assert.Throws<ArgumentException>(() => action.Preview("{\"rootMaterialHex\":\"synthetic\"}"));
            settings.rootMaterialHex = "invalid-existing-fixture";
            Assert.AreEqual("alreadyProvisioned", Apply(action, action.Preview("{}")).status);
            Assert.AreEqual("invalid-existing-fixture", settings.rootMaterialHex);
            Assert.AreEqual(0, calls);
        }
        [Test] public void ProvisionRequiresApprovedSourceAndValidProfile() {
            var action = Action(DataSecurityAction.Provision);
            Assert.AreEqual("externalStepRequired", Apply(action, action.Preview("{}")).status);
            var calls = 0;
            using var source = DataSecurityProvisioning.Register(() => { calls++; return new byte[32]; });
            settings.gameId = null;
            Assert.AreEqual("invalidInput", Apply(action, action.Preview("{}")).status);
            Assert.AreEqual(0, calls);
        }
        [Test] public void ProvisionIsExplicitOneTimeClearsSyntheticBufferAndSupportsUndo() {
            var calls = 0; var bytes = Enumerable.Repeat((byte)0xaa, 32).ToArray();
            using var source = DataSecurityProvisioning.Register(() => { calls++; return bytes; });
            var action = Action(DataSecurityAction.Provision); var plan = action.Preview("{}");
            Assert.AreEqual(0, calls); Assert.IsNull(settings.rootMaterialHex);
            Assert.AreEqual("applied", Apply(action, plan).status);
            Assert.AreEqual(1, calls); Assert.IsTrue(bytes.All(value => value == 0));
            Assert.IsTrue(DataSecurityPolicy.Valid(settings.gameId, settings.keyId, settings.rootMaterialHex, settings.saveBudget));
            StringAssert.DoesNotContain(Fixture, JsonConvert.SerializeObject(plan));
            Assert.AreEqual("alreadyProvisioned", Apply(action, action.Preview("{}")).status);
            Assert.AreEqual(1, calls);
            Undo.FlushUndoRecordObjects(); Undo.PerformUndo();
            Assert.IsTrue(string.IsNullOrEmpty(settings.rootMaterialHex));
        }
        [Test] public void ProvisionFailuresAreRedactedAndClearInvalidBuffers() {
            var action = Action(DataSecurityAction.Provision); var bytes = Enumerable.Repeat((byte)0xaa, 31).ToArray();
            using (DataSecurityProvisioning.Register(() => bytes)) {
                var result = Apply(action, action.Preview("{}"));
                Assert.AreEqual("provisioningFailed", result.status);
                Assert.IsTrue(bytes.All(value => value == 0)); Assert.IsNull(settings.rootMaterialHex);
            }
            using (DataSecurityProvisioning.Register(() => throw new Exception(Fixture))) {
                var result = Apply(action, action.Preview("{}"));
                Assert.AreEqual("provisioningFailed", result.status);
                StringAssert.DoesNotContain(Fixture, JsonConvert.SerializeObject(result));
                Assert.IsNull(settings.rootMaterialHex);
            }
        }
        [Test] public void ProviderReplacementAndCallbackMutationInvalidateProvisionReview() {
            var action = Action(DataSecurityAction.Provision); ActionPlan plan;
            using (DataSecurityProvisioning.Register(() => new byte[32])) plan = action.Preview("{}");
            var calls = 0;
            using (DataSecurityProvisioning.Register(() => { calls++; return new byte[32]; })) {
                Assert.AreEqual("stalePlan", Apply(action, plan).status); Assert.AreEqual(0, calls);
            }
            using (DataSecurityProvisioning.Register(() => { settings.saveBudget++; return new byte[32]; })) {
                Assert.AreEqual("stalePlan", Apply(action, action.Preview("{}")).status);
                Assert.IsNull(settings.rootMaterialHex);
            }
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