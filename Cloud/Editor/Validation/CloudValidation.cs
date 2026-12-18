﻿using System;
using System.Collections.Generic;
using System.Linq;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
namespace RiseOn.Data.Cloud.Editor {
    internal static class CloudValidation {
        internal static Action<List<IssueDescriptor>> validateApple;
        internal static List<IssueDescriptor> Issues(BuildTarget target) {
            var issues = new List<IssueDescriptor>(); var settings = DataCloudSettings.Current;
            if (settings != null && settings.conflictViewPrefab != null && (settings.viewSortingOrder < 30000 || settings.viewSortingOrder > 32767)) issues.Add(new IssueDescriptor("data.cloud/conflict/sorting-order", "data.cloud.conflict.sorting-order", IssueSeverity.Error, true, "all", "The custom conflict decision must use sorting order 30000–32767, above boot covers (10000–19999).", edit: new IssueEditLocator(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings)), "viewSortingOrder", "Project/RiseOn/Data/Cloud"), fixes: new[] { new IssueFix("data.cloud.settings.edit", IssueFixKind.EditRequired) }));
            var error = CloudArtifacts.Validate(settings);
            if (error != null) issues.Add(new IssueDescriptor("data.cloud/bindings/stale", "data.cloud.bindings.stale", IssueSeverity.Error, true, "all", error, fixes: new[] { new IssueFix(settings == null ? "data.cloud.settings.create" : "data.cloud.settings.apply", IssueFixKind.Mutation) }));
            if (target is not (BuildTarget.Android or BuildTarget.iOS)) { issues.Add(new IssueDescriptor("data.cloud/target/unsupported", "data.cloud.target.unsupported", IssueSeverity.Info, false, target.ToString(), "Data.Cloud returns Unsupported on this Player target; local Data remains available. Editor simulation still uses the conflict view settings above.", fixes: new[] { new IssueFix("data.cloud.settings.edit", IssueFixKind.ExternalStep) })); return issues; }
            if (target is BuildTarget.Android) issues.Add(new IssueDescriptor("data.cloud/android/saved-games", "data.cloud.android.saved-games", IssueSeverity.Info, false, target.ToString(), "Enable Saved Games in Play Console and the Google vendor setup. Native preflight measures the SDK byte cap; local settings do not prove console availability.", fixes: new[] { new IssueFix("data.cloud.google-settings", IssueFixKind.ExternalStep) }));
            if (target is BuildTarget.iOS) {
                if (validateApple != null) validateApple(issues);
                else issues.Add(new IssueDescriptor("data.cloud/apple/settings", "data.cloud.apple.settings", IssueSeverity.Error, true, target.ToString(), "Check the saved-game iCloud container in Apple Build Settings on macOS with Apple GameKit 4.1.0 and Core 3.3.0 installed.", fixes: new[] { new IssueFix("data.cloud.apple-settings", IssueFixKind.ExternalStep) }));
            }
            issues.Add(new IssueDescriptor("data.cloud/boot/prerequisite", "data.cloud.boot.prerequisite", IssueSeverity.Info, false, "all", "Data.Cloud requires Data and Auth. Put gameplay/scene activation after Data.Cloud in the boot plan; declare its step as a prerequisite of gameplay.", fixes: new[] { new IssueFix("data.cloud.boot-settings", IssueFixKind.ExternalStep) }));
            return issues;
        }
    }
    internal sealed class CloudBuildCheck : IPreprocessBuildWithReport {
        public int callbackOrder => 0;
        public void OnPreprocessBuild(BuildReport report) { Validate(report.summary.platform); }
        internal static void Validate(BuildTarget target) {
            if (target is not (BuildTarget.Android or BuildTarget.iOS)) return;
            var issues = CloudValidation.Issues(target).Where(value => value.blocking && value.Concerns(target)).ToArray();
            if (issues.Length > 0) throw new BuildFailedException(string.Join("\n", issues.Select(value => value.message)));
        }
    }
}