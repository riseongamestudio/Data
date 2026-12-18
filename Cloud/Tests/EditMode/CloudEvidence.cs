using RiseOn.Core.TestSupport;
using System;
using System.IO;
using System.Linq;
using RiseOn.Data.Cloud.Editor;
using UnityEditor;
using UnityEditor.Build.Player;
using UnityEngine;
namespace RiseOn.Data.Cloud.Tests {
    internal static class CloudEvidence {
        private static string Output => Path.GetFullPath("..");
        public static void Setup() {
            try {
                var debug = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(value => value.GetName().Name is "RiseOn.Debug.Editor");
                if (debug != null) {
                var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                var settings = debug.GetType("RiseOn.Debug.Editor.DebugProjectSettings").GetMethod("Create", flags).Invoke(null, null);
                debug.GetType("RiseOn.Debug.Editor.DebugCompiler").GetMethod("Apply", flags).Invoke(null, new[] { settings });
                }
                ActionTestUtility.Run(() => CloudSettingsProvider.CreateAsset()); ActionTestUtility.Run(() => CloudArtifacts.Apply(DataCloudSettings.Current)); AssetDatabase.SaveAssets(); File.WriteAllText(Path.Combine(Output, "setup.txt"), "Applied empty cloud binding fixture and configured Debug when installed.");
            }
            catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
        }
        public static void Compile() {
            try {
                foreach (var target in new[] { BuildTarget.Android, BuildTarget.iOS }) {
                    var path = Path.Combine(Output, "Compile", target + "-Final"); Directory.CreateDirectory(path);
                    var result = PlayerBuildInterface.CompilePlayerScripts(new ScriptCompilationSettings { target = target, group = BuildPipeline.GetBuildTargetGroup(target), extraScriptingDefines = new[] { "ODIN_INSPECTOR_4_1" } }, path);
                    var assemblies = result.assemblies?.ToArray() ?? Array.Empty<string>(); File.WriteAllLines(Path.Combine(path, "assemblies.txt"), assemblies);
                    if (!assemblies.Any(value => Path.GetFileName(value) is "RiseOn.Data.Cloud.dll")) throw new InvalidOperationException("Missing cloud assembly for " + target);
                    UnityEngine.Debug.Log("DATACLOUD_COMPILE_OK " + target);
                }
            } catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
        }
    }
}