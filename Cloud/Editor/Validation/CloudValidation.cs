using System;
using System.Collections.Generic;
using System.Linq;
using RiseOn.Utils.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
namespace RiseOn.Data.Cloud.Editor {
    internal static class CloudValidation {
        internal static Action<List<SettingsIssue>> validateApple;
        internal static List<SettingsIssue> Issues(BuildTarget target) {
            var issues = new List<SettingsIssue>(); var settings = DataCloudSettings.Current;
            var error = CloudArtifacts.Validate(settings);
            if (error != null) issues.Add(new(BuildTarget.NoTarget, true, error, settings == null ? "Create settings" : "Apply bindings", settings == null ? CloudSettingsProvider.CreateAsset : () => CloudArtifacts.Apply(settings)));
            if (target is BuildTarget.Android) issues.Add(SettingsIssue.Info("Enable Saved Games in Play Console and the Google vendor setup. Native preflight measures the SDK byte cap; local settings do not prove console availability.", "Open Google setup", () => GooglePlayGames.Editor.GPGSAndroidSetupUI.MenuItemFileGPGSAndroidSetup()));
            if (target is BuildTarget.iOS) {
                if (validateApple != null) validateApple(issues);
                else issues.Add(new(BuildTarget.iOS, true, "Check the saved-game iCloud container in Apple Build Settings on macOS with Apple GameKit 4.1.0 and Core 3.3.0 installed.", "Open Apple settings", () => SettingsService.OpenProjectSettings("Project/Apple Build Settings")));
            }
            issues.Add(SettingsIssue.Info("Data.Cloud requires Data and Auth. Put gameplay/scene activation after Data.Cloud in the boot plan; the installed Bootstrapper has no public insertion API.", "Open boot plan", () => SettingsService.OpenProjectSettings("Project/RiseOn/Bootstrapper")));
            return issues;
        }
    }
    internal sealed class CloudBuildCheck : IPreprocessBuildWithReport {
        public int callbackOrder => 0;
        public void OnPreprocessBuild(BuildReport report) {
            var issues = CloudValidation.Issues(report.summary.platform).Where(value => value.Blocking && value.Concerns(report.summary.platform)).ToArray();
            if (issues.Length > 0) throw new BuildFailedException(string.Join("\n", issues.Select(value => value.Message)));
        }
    }
}