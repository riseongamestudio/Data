using System.Linq;
using UnityEditor;
using RiseOn.Utils.Editor;
namespace RiseOn.Data.Cloud.Editor {
    [InitializeOnLoad]
    internal static class CloudGameKitValidation {
        static CloudGameKitValidation() {
            CloudValidation.validateApple = issues => {
                var path = Apple.Core.AppleBuildProfile.DefaultBuildSettingsAssetPath;
                var step = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Apple.GameKit.Editor.AppleGameKitBuildStep>().FirstOrDefault();
                if (step == null || !step.IsEnabled || string.IsNullOrWhiteSpace(step.SavedGameContainerIdentifier)) issues.Add(new SettingsIssue(BuildTarget.iOS, true, "Choose the saved-game iCloud container in AppleGameKitBuildStep.SavedGameContainerIdentifier.", "Open Apple settings", () => SettingsService.OpenProjectSettings("Project/Apple Build Settings")));
            };
        }
    }
}