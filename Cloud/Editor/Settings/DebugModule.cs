using System;
using System.Linq;
using System.Text.RegularExpressions;
using RiseOn.Utils.Editor;
using UnityEditor;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace RiseOn.Data.Cloud.Editor {
    internal static class DebugModule {
        private const string Package = "com.riseon.debug";
        private const string Version = "3.0.1";
        private static readonly PackAdapter debug = new("Debug", Package, "../Debug");
        private static readonly PackAdapters adapters = new(typeof(DataCloudSettings), debug);
        internal static bool Supports(string version) {
            var match = Regex.Match(version ?? "", @"^(3)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$");
            return match.Success && !(match.Groups[2].Value is "0" && match.Groups[3].Value is "0" && match.Groups[4].Success);
        }
        internal static void DrawIssues() {
            var info = PackageInfo.FindForPackageName(Package);
            if (info == null || Supports(info.version)) return;
            EditorGUILayout.HelpBox("Data.Cloud debug commands require com.riseon.debug >=3.0.0 <4.0.0; installed " + info.version + ".", MessageType.Warning);
            if (GUILayout.Button("Install supported Debug")) Install();
        }
        internal static void Draw() {
            adapters.Load();
            using var section = Section.Foldout("Data.Cloud.Debug", "Debug commands", "Optional development commands; requires Debug major 3.", open: true);
            if (!section.Open) return;
            var info = PackageInfo.FindForPackageName(Package);
            if (info != null) {
                EditorGUILayout.LabelField("Debug " + info.version + "; open its Data.Cloud command group.", EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Open Debug settings")) SettingsService.OpenProjectSettings("Project/RiseOn/Debug");
                return;
            }
            EditorGUILayout.HelpBox("Requires com.riseon.debug >=3.0.0 <4.0.0. Commands stay inactive until called. The module has no separate settings.", MessageType.Info);
            var row = adapters.Missing(debug);
            bool local = PackageInfo.FindForAssembly(typeof(DataCloudSettings).Assembly)?.source is UnityEditor.PackageManager.PackageSource.Local;
            var versions = row.Versions?.Where(value => Supports(value)).ToArray();
            string latest = versions?.FirstOrDefault() ?? Version;
            PackageRow.Draw(EditorGUILayout.GetControlRect(), local && row.Install != null ? row : new PackageRow("Debug", null, latest, () => Install(latest), null, versions: versions, installVersion: Install));
        }
        private static void Install() { Install(Version); }
        private static void Install(string version) { PackageJobs.Change("Installing Debug", new[] { Package + "@" + version }, null); }
    }
}