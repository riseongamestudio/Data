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
            if (settings != null && settings.conflictViewPrefab != null && (settings.viewSortingOrder < 30000 || settings.viewSortingOrder > 32767)) issues.Add(new(BuildTarget.NoTarget, true, "The custom conflict decision must use sorting order 30000–32767, above boot covers (10000–19999).", "Edit conflict view", CloudSettingsProvider.Open, settings, "viewSortingOrder"));
            var error = CloudArtifacts.Validate(settings);
            if (error != null) issues.Add(new(BuildTarget.NoTarget, true, error, settings == null ? "Create settings" : "Apply bindings", settings == null ? CloudSettingsProvider.CreateAsset : () => CloudArtifacts.Apply(settings)));
            if (target is not (BuildTarget.Android or BuildTarget.iOS)) { issues.Add(SettingsIssue.Info("Data.Cloud returns Unsupported on this Player target; local Data remains available. Editor simulation still uses the conflict view settings above.", "Open Data", () => SettingsService.OpenProjectSettings("Project/RiseOn/Data"))); return issues; }
            if (target is BuildTarget.Android) issues.Add(SettingsIssue.Info("Enable Saved Games in Play Console and the Google vendor setup. Native preflight measures the SDK byte cap; local settings do not prove console availability.", "Open Google setup", () => GooglePlayGames.Editor.GPGSAndroidSetupUI.MenuItemFileGPGSAndroidSetup()));
            if (target is BuildTarget.iOS) {
                if (validateApple != null) validateApple(issues);
                else issues.Add(new(BuildTarget.iOS, true, "Check the saved-game iCloud container in Apple Build Settings on macOS with Apple GameKit 4.1.0 and Core 3.3.0 installed.", "Open Apple settings", () => SettingsService.OpenProjectSettings("Project/Apple Build Settings")));
            }
            issues.Add(SettingsIssue.Info("Data.Cloud requires Data and Auth. Put gameplay/scene activation after Data.Cloud in the boot plan; declare its step as a prerequisite of gameplay.", "Open boot plan", () => SettingsService.OpenProjectSettings("Project/RiseOn/Bootstrapper")));
            return issues;
        }
    }
    internal sealed class CloudBuildCheck : IPreprocessBuildWithReport {
        public int callbackOrder => 0;
        public void OnPreprocessBuild(BuildReport report) { Validate(report.summary.platform); }
        internal static void Validate(BuildTarget target) {
            if (target is not (BuildTarget.Android or BuildTarget.iOS)) return;
            var issues = CloudValidation.Issues(target).Where(value => value.Blocking && value.Concerns(target)).ToArray();
            if (issues.Length > 0) throw new BuildFailedException(string.Join("\n", issues.Select(value => value.Message)));
        }
    }
}