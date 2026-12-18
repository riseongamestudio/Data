﻿using System;
using System.Linq;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace RiseOn.Data.Cloud.Editor {
    internal static class DebugModule {
        private const string Package = "com.riseon.debug";
        private const string Version = "5.0.0";
        private static readonly PackAdapter debug = new("Debug", Package, "../Debug");
        private static readonly PackAdapters adapters = new(typeof(DataCloudSettings), debug);
        internal static bool Supports(string version) => PackageVersionRange.SupportsMajor(version, 5, 6);
        internal static void DrawIssues() {
            var info = PackageInfo.FindForPackageName(Package);
            if (info == null || Supports(info.version)) return;
            EditorGUILayout.HelpBox("Data.Cloud debug commands require com.riseon.debug >=5.0.0 <6.0.0; installed " + info.version + ".", MessageType.Warning);
            if (GUILayout.Button("Install supported Debug")) Install();
        }
        internal static void Draw() {
            var info = PackageInfo.FindForPackageName(Package);
            if (info != null && !Supports(info.version)) return;
            adapters.Load();
            using var section = Section.Foldout("Data.Cloud.Debug", "Debug commands", "Optional development commands; requires Debug major 5.", open: true);
            if (!section.Open) return;
            if (info != null && Supports(info.version)) {
                EditorGUILayout.LabelField("Debug " + info.version + "; open its Data.Cloud command group.", EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Open Debug settings")) SettingsService.OpenProjectSettings("Project/RiseOn/Debug");
                return;
            }
            EditorGUILayout.HelpBox("Requires com.riseon.debug >=5.0.0 <6.0.0. Commands stay inactive until called. The module has no separate settings.", MessageType.Info);
            var row = adapters.Missing(debug);
            bool local = PackageInfo.FindForAssembly(typeof(DataCloudSettings).Assembly)?.source is UnityEditor.PackageManager.PackageSource.Local;
            var versions = row.Versions?.Where(value => Supports(value)).ToArray();
            string latest = versions?.FirstOrDefault() ?? Version;
            PackageRow.Draw(EditorGUILayout.GetControlRect(), local && row.Install != null ? row : new PackageRow("Debug", null, latest, () => Install(latest), null, versions: versions, installVersion: Install));
        }
        private static void Install() { Install(Version); }
        private static void Install(string version) {
            _ = IssueService.RunFromEditorAsync("core.pack.change", ActionInput.Serialize(new PackageChangeInput { add = new[] { string.IsNullOrEmpty(version) ? Package : Package + "@" + version } }));
        }
    }
}