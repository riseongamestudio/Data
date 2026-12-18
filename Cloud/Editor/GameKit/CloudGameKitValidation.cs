﻿using System.Linq;
using UnityEditor;
using RiseOn.Core.Editor;
namespace RiseOn.Data.Cloud.Editor {
    [InitializeOnLoad]
    internal static class CloudGameKitValidation {
        static CloudGameKitValidation() {
            CloudValidation.validateApple = issues => {
                var path = Apple.Core.AppleBuildProfile.DefaultBuildSettingsAssetPath;
                var step = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Apple.GameKit.Editor.AppleGameKitBuildStep>().FirstOrDefault();
                if (step == null || !step.IsEnabled || string.IsNullOrWhiteSpace(step.SavedGameContainerIdentifier)) issues.Add(new IssueDescriptor("data.cloud/apple-gamekit/container", "data.cloud.apple-gamekit.container", IssueSeverity.Error, true, BuildTarget.iOS.ToString(), "Choose the saved-game iCloud container in AppleGameKitBuildStep.SavedGameContainerIdentifier.", fixes: new[] { new IssueFix("data.cloud.apple-settings", IssueFixKind.ExternalStep) }));
            };
        }
    }
}