﻿using System;
using System.Linq;
using NUnit.Framework;
using RiseOn.Data.Cloud.Editor;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudAiRootTests {
        [Test] public void SettingsEditDispatchesToItsTypedDto() {
            var settings = DataCloudSettings.Current; var created = false;
            if (settings == null) { System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(DataCloudSettings.AssetPath)); AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<DataCloudSettings>(), DataCloudSettings.AssetPath); AssetDatabase.SaveAssets(); settings = DataCloudSettings.Current; created = true; }
            var original = settings.simulationSortingOrder;
            try { var plan = IssueService.Preview("data.cloud.settings.edit", "{\"field\":\"simulationSortingOrder\",\"value\":\"30001\"}"); Assert.That(IssueService.ApplyPlan(plan, plan.revision).status, Is.EqualTo("applied")); Assert.That(settings.simulationSortingOrder, Is.EqualTo(30001)); }
            finally { settings.simulationSortingOrder = original; EditorUtility.SetDirty(settings); AssetDatabase.SaveAssets(); if (created) AssetDatabase.DeleteAsset(DataCloudSettings.AssetPath); }
        }
        [Test] public void SimulationActionsHaveExecutableSchemasAndRejectInvalidEnumValues() {
            var ids = IssueService.DescribeActions("data.cloud").Select(value => value.id).ToArray();
            foreach (var operation in new[] { "scenario", "seed", "identity", "sync", "reset" }) Assert.That(ids, Does.Contain("data.cloud.simulation." + operation));
            foreach (var id in new[] { "data.cloud.google-settings", "data.cloud.apple-settings", "data.cloud.boot-settings", "data.cloud.auth-settings" }) Assert.That(ids, Does.Contain(id));
            Assert.Throws<ArgumentException>(() => IssueService.Preview("data.cloud.simulation.scenario", "{\"scenario\":\"999\"}"));
            Assert.Throws<ArgumentException>(() => IssueService.Preview("data.cloud.simulation.seed", "{\"key\":\"not-a-guid\"}"));
        }
        [Test] public void RemoveActionAdvertisesAndValidatesStableGuidSchema() {
            var descriptor = IssueService.DescribeActions("data.cloud").Single(action => action.id == "data.cloud.settings.remove");
            Assert.That(descriptor.inputSchema, Does.Contain("key"));
            Assert.Throws<ArgumentException>(() => IssueService.Preview(descriptor.id, "{}"));
            Assert.Throws<ArgumentException>(() => IssueService.Preview(descriptor.id, "{\"key\":\"not-guid\"}"));
        }
        [Test] public void ScenarioActionSharesUiAndCliMutationAndDetectsFixtureDrift() {
            var fixture = CloudSimulationSettings.instance; var original = fixture.scenario;
            try {
                var next = original == CloudScenario.Online ? CloudScenario.Offline : CloudScenario.Online;
                var input = JsonUtility.ToJson(new CloudSimulationInput { scenario = next.ToString() });
                var plan = IssueService.Preview("data.cloud.simulation.scenario", input);
                fixture.scenario = next; Assert.That(IssueService.ApplyPlan(plan, plan.revision).status, Is.EqualTo("stalePlan")); fixture.scenario = original;
                plan = IssueService.Preview("data.cloud.simulation.scenario", input); Assert.That(IssueService.ApplyPlan(plan, plan.revision).status, Is.EqualTo("applied"));
                plan = IssueService.Preview("data.cloud.simulation.scenario", input); Assert.That(IssueService.ApplyPlan(plan, plan.revision).status, Is.EqualTo("noOp"));
            } finally { fixture.scenario = original; fixture.Store(); }
        }
    }
}