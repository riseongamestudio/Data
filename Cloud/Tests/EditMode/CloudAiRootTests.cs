using System;
using System.Linq;
using NUnit.Framework;
using RiseOn.Data.Cloud.Editor;
using RiseOn.Core.Editor;
using UnityEditor;

namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudAiRootTests {
        private const string Set = "data.cloud.settings.set", Scenario = "data.cloud.simulation.scenario";
        private static ActionResult Run(string id, string input = "{}") {
            var plan = IssueService.Preview(id, input);
            return IssueService.ApplyPlan(plan, plan.revision);
        }

        [Test] public void EverySettingAndSimulationStepHasATypedAction() {
            var actions = IssueService.DescribeActions("data.cloud");
            var ids = actions.Select(value => value.id).ToArray();
            foreach (var id in new[] { "data.cloud.settings.create", Set, Scenario, "data.cloud.simulation.newer", "data.cloud.simulation.conflict",
                "data.cloud.simulation.clear", "data.cloud.google-settings", "data.cloud.apple-settings", "data.cloud.boot-settings", "data.cloud.auth-settings" })
                Assert.That(ids, Does.Contain(id));
            var schema = actions.Single(value => value.id == Set).inputSchema;
            foreach (var member in new[] { "customConflictView", "title", "message", "thisDevice", "cloud", "later", "unavailable", "restartTitle", "restartMessage", "restart", "closeMessage", "close", "reopen", "accountChange", "uploadDelay", "maximumUploadDelay" })
                Assert.That(schema, Does.Contain(member));
        }
        [TestCase("{\"uploadDelay\":0}")]
        [TestCase("{\"maximumUploadDelay\":\"60\"}")]
        [TestCase("{\"title\":\" \"}")]
        [TestCase("{\"customConflictView\":\"Assets/Missing.prefab\"}")]
        [TestCase("{\"sortingOrder\":31000}")]
        public void SetRejectsInvalidInput(string json) => Assert.Throws<ArgumentException>(() => IssueService.Preview(Set, json));

        [TestCase("{}")]
        [TestCase("{\"scenario\":\"999\"}")]
        [TestCase("{\"scenario\":1}")]
        public void ScenarioRejectsUnknownValues(string json) => Assert.Throws<ArgumentException>(() => IssueService.Preview(Scenario, json));

        [Test] public void SettingAValueCreatesTheAssetOnlyWhenItDiffersFromTheDefault() {
            if (DataCloudSettings.Current != null) Assert.Ignore("The test project already has Data.Cloud settings.");
            try {
                Assert.AreEqual("noOp", Run(Set, "{\"uploadDelay\":10}").status);
                Assert.IsNull(DataCloudSettings.Current);
                Assert.AreEqual("applied", Run(Set, "{\"uploadDelay\":20,\"title\":\"Which one?\"}").status);
                Assert.AreEqual(20, DataCloudSettings.Current.uploadDelay);
                Assert.AreEqual("Which one?", DataCloudSettings.Current.text.title);
                Assert.AreEqual(60, DataCloudSettings.Current.maximumUploadDelay);
                Assert.AreEqual("noOp", Run(Set, "{\"uploadDelay\":20}").status);
            } finally { AssetDatabase.DeleteAsset(DataCloudSettings.AssetPath); }
        }
        [Test] public void SimulationActionsReportWhatTheyChanged() {
            var fixture = CloudSimulationSettings.instance;
            var original = fixture.scenario;
            try {
                var next = original == CloudScenario.Online ? CloudScenario.Offline : CloudScenario.Online;
                var input = ActionInput.Serialize(new CloudScenarioInput { scenario = next });
                var plan = IssueService.Preview(Scenario, input);
                fixture.scenario = next;
                Assert.AreEqual("stalePlan", IssueService.ApplyPlan(plan, plan.revision).status);
                fixture.scenario = original;
                Assert.AreEqual("applied", Run(Scenario, input).status);
                Assert.AreEqual("noOp", Run(Scenario, input).status);
                Assert.AreEqual("needsInput", Run("data.cloud.simulation.newer").status, "Only a running game has progress to copy.");
            } finally {
                fixture.scenario = original;
                fixture.Store();
            }
        }
    }
}