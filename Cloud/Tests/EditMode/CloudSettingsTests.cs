﻿using NUnit.Framework;
using System.IO;
using RiseOn.Data.Cloud.Editor;
using UnityEngine;
using UnityEditor;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudSettingsTests {
        bool created;
        [SetUp] public void EnsureFixture() {
            if (DataCloudSettings.Current != null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(DataCloudSettings.AssetPath)); AssetDatabase.Refresh();
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<DataCloudSettings>(), DataCloudSettings.AssetPath); AssetDatabase.SaveAssets(); created = true;
        }
        [TearDown] public void RemoveFixture() { if (created) AssetDatabase.DeleteAsset(DataCloudSettings.AssetPath); created = false; }
        [Test] public void BootHasNoPublicConstructor() { Assert.IsEmpty(typeof(DataCloudBootStep).GetConstructors()); Assert.AreSame(DataCloudSdk.Boot, DataCloudSdk.Boot); }
        [TestCase(BuildTarget.StandaloneWindows64)] [TestCase(BuildTarget.WebGL)]
        public void UnsupportedTargetDoesNotRequireNativeSettingsOrBlockPrebuild(BuildTarget target) {
            var settings = DataCloudSettings.Current;
            var previous = settings.conflictViewPrefab; var order = settings.viewSortingOrder;
            var invalid = new GameObject("Invalid conflict view");
            try {
                settings.conflictViewPrefab = invalid; settings.viewSortingOrder = 15000;
                Assert.That(CloudValidation.Issues(target).Exists(value => value.blocking && value.message.Contains("30000–32767")), Is.True);
                Assert.DoesNotThrow(() => CloudBuildCheck.Validate(target));
            } finally { settings.conflictViewPrefab = previous; settings.viewSortingOrder = order; Object.DestroyImmediate(invalid); }
        }
        [TestCase(9000)] [TestCase(15000)] [TestCase(19999)] [TestCase(29999)]
        public void ValidatorRejectsDecisionHiddenByBootOrDeveloperLayers(int order) {
            var settings = DataCloudSettings.Current;
            Assert.That(settings, Is.Not.Null, "Create the sandbox fixture first.");
            var prefab = new GameObject("Invalid conflict prefab fixture");
            var previous = settings.conflictViewPrefab; var previousOrder = settings.viewSortingOrder;
            try {
                settings.conflictViewPrefab = prefab; settings.viewSortingOrder = order;
                foreach (var target in new[] { BuildTarget.Android, BuildTarget.iOS, BuildTarget.StandaloneWindows64, BuildTarget.WebGL }) {
                    var issues = CloudValidation.Issues(target);
                    Assert.That(issues.Exists(value => value.blocking && value.message.Contains("30000–32767")), Is.True, target.ToString());
                }
                Assert.Throws<UnityEditor.Build.BuildFailedException>(() => CloudBuildCheck.Validate(BuildTarget.Android));
                Assert.Throws<UnityEditor.Build.BuildFailedException>(() => CloudBuildCheck.Validate(BuildTarget.iOS));
            } finally { settings.conflictViewPrefab = previous; settings.viewSortingOrder = previousOrder; Object.DestroyImmediate(prefab); }
        }
        [Test] public void DefaultCustomViewUsesBootstrapperDecisionBand() {
            var settings = ScriptableObject.CreateInstance<DataCloudSettings>();
            try { Assert.That(settings.viewSortingOrder, Is.EqualTo(32760)); }
            finally { Object.DestroyImmediate(settings); }
        }
    }
}