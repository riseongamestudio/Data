using System;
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
            var issues = new List<IssueDescriptor>();
            if (target is BuildTarget.Android) issues.Add(new IssueDescriptor("data.cloud/android/saved-games", "data.cloud.android.saved-games", IssueSeverity.Info, false, target.ToString(), "Turn on Saved Games for the game in Play Console and finish the Google Play Games setup.", fixes: new[] { new IssueFix("data.cloud.google-settings", IssueFixKind.ExternalStep) }));
            else if (target is BuildTarget.iOS) {
                if (validateApple != null) validateApple(issues);
                else issues.Add(new IssueDescriptor("data.cloud/apple/settings", "data.cloud.apple.settings", IssueSeverity.Error, true, target.ToString(), "Check the saved-game iCloud container in Apple Build Settings on macOS with Apple GameKit 4.1.0 and Core 3.3.0 installed.", fixes: new[] { new IssueFix("data.cloud.apple-settings", IssueFixKind.ExternalStep) }));
            } else issues.Add(new IssueDescriptor("data.cloud/target/unsupported", "data.cloud.target.unsupported", IssueSeverity.Info, false, target.ToString(), "Data.Cloud returns Unsupported on this platform; local saves work as usual."));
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