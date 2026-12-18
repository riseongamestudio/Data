using System;
using System.IO;
using System.Linq;
using System.Reflection;
using RiseOn.Data;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Player;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
public static class DataAcceptance {
    private static readonly string evidence = Path.GetFullPath("..");
    public static void SetupDebug() {
        try {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(x => x.GetName().Name is "RiseOn.Debug.Editor");
            var settings = assembly.GetType("RiseOn.Debug.Editor.DebugProjectSettings").GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            assembly.GetType("RiseOn.Debug.Editor.DebugCompiler").GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new[] { settings });
            AssetDatabase.SaveAssets(); File.WriteAllText(Path.Combine(evidence, "debug-setup.txt"), "Applied Debug fixture settings.");
        } catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
    }
    public static void SetupData() {
        try {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(x => x.GetName().Name is "RiseOn.Data");
            var editor = AppDomain.CurrentDomain.GetAssemblies().Single(x => x.GetName().Name is "RiseOn.Data.Editor");
            editor.GetType("RiseOn.Data.Editor.DataSettingsProvider").GetMethod("CreateAsset", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            var type = assembly.GetType("RiseOn.Data.DataSettings"); var settings = type.GetProperty("Current", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var keys = (System.Collections.IList)type.GetField("keys", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(settings); keys.Clear();
            var rowType = assembly.GetType("RiseOn.Data.DataSlotSettings"); var row = Activator.CreateInstance(rowType, true);
            rowType.GetField("guid", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(row, "e15bb6fb8fda41bdb3cb375723491181");
            rowType.GetField("symbol", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(row, "Progress");
            var model = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("RiseOn.Data.Acceptance.ProgressSnapshot")).FirstOrDefault(x => x != null) ?? throw new Exception("Fixture model missing.");
            rowType.GetField("model", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(row, new RiseOn.Serializables.SerType(model)); keys.Add(row);
            editor.GetType("RiseOn.Data.Editor.DataArtifacts").GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new[] { settings });
            var bootEditor = AppDomain.CurrentDomain.GetAssemblies().Single(x => x.GetName().Name is "RiseOn.Bootstrapper.Editor");
            bootEditor.GetType("RiseOn.Bootstrapper.Editor.BootSettingsProvider").GetMethod("CreateAsset", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            var boot = AssetDatabase.LoadMainAssetAtPath("Assets/RiseOn/Bootstrapper/Resources/RiseOnBootstrapperSettings.asset");
            var runtime = AppDomain.CurrentDomain.GetAssemblies().Single(x => x.GetName().Name is "RiseOn.Bootstrapper");
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            const string profileId = "59ed03b736eb46c0bbc8c90260d20614";
            var profileType = runtime.GetType("RiseOn.Bootstrapper.BootProfileSettings");
            var profiles = (System.Collections.IList)boot.GetType().GetField("profiles", fields).GetValue(boot);
            var profile = profiles.Cast<object>().SingleOrDefault(x => (string)profileType.GetField("id", fields).GetValue(x) == profileId);
            if (profile == null) { profile = Activator.CreateInstance(profileType, true); profiles.Add(profile); }
            profileType.GetField("id", fields).SetValue(profile, profileId); profileType.GetField("name", fields).SetValue(profile, "DataAcceptance");
            var steps = (System.Collections.IList)profileType.GetField("steps", fields).GetValue(profile); steps.Clear();
            var stepType = runtime.GetType("RiseOn.Bootstrapper.BootProfileStep");
            var registrations = (System.Collections.IDictionary)runtime.GetType("RiseOn.Bootstrapper.BootCatalog").GetField("editor", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var dataRegistered = false;
            foreach (System.Collections.DictionaryEntry entry in registrations) {
                var factory = (Func<RiseOn.Bootstrapper.BootStep>)entry.Value.GetType().GetField("factory", fields).GetValue(entry.Value);
                var step = factory(); var schedule = step.CreateDefaults();
                schedule.Enabled = ReferenceEquals(step, DataSdk.Boot); schedule.Background = false; dataRegistered |= schedule.Enabled;
                var item = Activator.CreateInstance(stepType, true);
                stepType.GetField("id", fields).SetValue(item, (string)entry.Key); stepType.GetField("settings", fields).SetValue(item, schedule); steps.Add(item);
            }
            if (!dataRegistered) throw new InvalidOperationException("The Data boot step is missing from the generated catalog.");
            boot.GetType().GetField("autoStart", fields).SetValue(boot, true);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single); EditorSceneManager.SaveScene(scene, "Assets/DataProbe.unity");
            var bindings = (System.Collections.IList)boot.GetType().GetField("scenes", fields).GetValue(boot);
            var sceneType = runtime.GetType("RiseOn.Bootstrapper.BootSceneProfile"); var sceneGuid = AssetDatabase.AssetPathToGUID("Assets/DataProbe.unity");
            var binding = bindings.Cast<object>().SingleOrDefault(x => (string)sceneType.GetField("sceneGuid", fields).GetValue(x) == sceneGuid);
            if (binding == null) { binding = Activator.CreateInstance(sceneType, true); bindings.Add(binding); }
            sceneType.GetField("sceneGuid", fields).SetValue(binding, sceneGuid); sceneType.GetField("profile", fields).SetValue(binding, profileId);
            EditorUtility.SetDirty(boot);
            bootEditor.GetType("RiseOn.Bootstrapper.Editor.BootProfilesFile").GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { null });
            AssetDatabase.SaveAssets();
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene("Assets/DataProbe.unity", true) }.Concat(EditorBuildSettings.scenes.Where(x => x.path is not "Assets/DataProbe.unity")).ToArray();
            PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android, "com.riseon.dataprobe");
            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetManagedStrippingLevel(UnityEditor.Build.NamedBuildTarget.Android, ManagedStrippingLevel.High);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.X86_64;
            foreach (var target in new[] { NamedBuildTarget.Standalone, NamedBuildTarget.Android, NamedBuildTarget.iOS }) {
                var defines = PlayerSettings.GetScriptingDefineSymbols(target).Split(';').Where(x => !string.IsNullOrEmpty(x)).Append("DATA_ACCEPTANCE_READY").Distinct();
                PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", defines));
            }
            File.WriteAllText(Path.Combine(evidence, "data-setup.txt"), "Applied Data key + nested link.xml, Android IL2CPP High stripping.");
        } catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
    }
    public static void CompilePlayers() {
        try {
            var arguments = Environment.GetCommandLineArgs();
            var target = arguments.Contains("-dataIOS") ? BuildTarget.iOS : BuildTarget.Android;
            var tools = arguments.Contains("-dataTools");
            {
                var variant = tools ? "Tester" : "Final";
                var output = "Library/DataPlayerCompile/" + target + "/" + variant; Directory.CreateDirectory(output);
                var defines = tools ? new[] { "ODIN_INSPECTOR_4_1", "DEBUG_TOOLS", "DEBUG_BUILD_TESTER", "DEBUG_REQUEST_ADAPTER" } : new[] { "ODIN_INSPECTOR_4_1" };
                var result = PlayerBuildInterface.CompilePlayerScripts(new ScriptCompilationSettings { target = target, group = BuildPipeline.GetBuildTargetGroup(target), extraScriptingDefines = defines }, output);
                if (result.assemblies == null || !result.assemblies.Any(x => Path.GetFileNameWithoutExtension(x) is "RiseOn.Data")) throw new Exception("Missing Data assembly for " + target);
                File.WriteAllLines(Path.Combine(evidence, "compile-" + target + "-" + variant + ".txt"), result.assemblies);
            }
            EditorApplication.Exit(0);
        } catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
    }
    public static void BuildAndroid() {
        try {
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = EditorBuildSettings.scenes.Where(x => x.enabled).Select(x => x.path).ToArray(), target = BuildTarget.Android, locationPathName = Path.Combine(evidence, "DataProbe.apk"), options = BuildOptions.None });
            File.WriteAllText(Path.Combine(evidence, "android-build.txt"), report.summary.result + " / " + report.summary.totalSize);
            EditorApplication.Exit(report.summary.result is BuildResult.Succeeded ? 0 : 1);
        } catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
    }
    public static void BuildIOS() {
        try {
            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.SimulatorSDK;
            PlayerSettings.iOS.simulatorSdkArchitecture = AppleMobileArchitectureSimulator.ARM64;
            PlayerSettings.iOS.buildNumber = "1";
            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.iOS, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetManagedStrippingLevel(UnityEditor.Build.NamedBuildTarget.iOS, ManagedStrippingLevel.High);
            PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.iOS, "com.riseon.dataprobe");
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = EditorBuildSettings.scenes.Where(x => x.enabled).Select(x => x.path).ToArray(), target = BuildTarget.iOS, locationPathName = Path.Combine(evidence, "IOS"), options = BuildOptions.None, extraScriptingDefines = new[] { "ODIN_INSPECTOR_4_1" } });
            File.WriteAllText(Path.Combine(evidence, "ios-build.txt"), report.summary.result + " / " + report.summary.totalSize);
            EditorApplication.Exit(report.summary.result is BuildResult.Succeeded ? 0 : 1);
        } catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
    }
    public static void CaptureSettings() {
        try {
            SettingsService.OpenProjectSettings("Project/RiseOn/Data");
            EditorApplication.delayCall += () => {
                try {
                    var window = Resources.FindObjectsOfTypeAll<EditorWindow>().FirstOrDefault(x => x.GetType().Name is "SettingsWindow");
                    if (window == null) { File.WriteAllText(Path.Combine(evidence, "settings-visual.txt"), "Batchmode did not create a SettingsWindow. No rendered UI image is available."); EditorApplication.Exit(0); return; }
                    window.position = new Rect(-30000, -30000, 320, 850); window.Repaint();
                    File.WriteAllText(Path.Combine(evidence, "settings-visual.txt"), "Offscreen SettingsWindow exists at width 320. Batchmode supplies no supported window-only screenshot surface; pixel review remains unverified.");
                    EditorApplication.Exit(0);
                } catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
            };
        } catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
    }
    public static void Rename() { Refactor(false); }
    public static void RevertRename() { Refactor(true); }
    private static void Refactor(bool reverse) {
        try {
            var runtime = AppDomain.CurrentDomain.GetAssemblies().Single(x => x.GetName().Name is "RiseOn.Data");
            var editor = AppDomain.CurrentDomain.GetAssemblies().Single(x => x.GetName().Name is "RiseOn.Data.Editor");
            var type = runtime.GetType("RiseOn.Data.DataSettings"); var settings = type.GetProperty("Current", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var keys = (System.Collections.IList)type.GetField("keys", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(settings); var row = keys[0]; var rowType = row.GetType();
            var keyType = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("RiseOn.Data.Generated.DataKeys")).First(x => x != null);
            var from = reverse ? "RenamedProgress" : "Progress"; var to = reverse ? "Progress" : "RenamedProgress";
            if (!reverse) { File.WriteAllBytes(Path.Combine(evidence, "rename-original.bin"), File.ReadAllBytes("Assets/ProgressSnapshot.cs")); rowType.GetField("symbol", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(row, to); }
            if (reverse) rowType.GetField("symbol", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(row, "UnappliedDraft");
            var rename = AppDomain.CurrentDomain.GetAssemblies().Single(x => x.GetName().Name is "RiseOn.Utils.Editor").GetType("RiseOn.Utils.Editor.CodeRename");
            var plan = rename.GetMethod("Preview", BindingFlags.Static | BindingFlags.Public).Invoke(null, new object[] { keyType, new[] { (from, to) } });
            var paths = (System.Collections.Generic.IReadOnlyList<string>)plan.GetType().GetProperty("Paths", BindingFlags.Instance | BindingFlags.Public).GetValue(plan);
            if (!paths.Any(path => path.EndsWith("ProgressSnapshot.cs"))) throw new Exception("Typed usage was absent from rename preview.");
            editor.GetType("RiseOn.Data.Editor.DataArtifacts").GetMethod("Refactor", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { settings, plan, reverse });
            if (reverse && !File.ReadAllBytes(Path.Combine(evidence, "rename-original.bin")).SequenceEqual(File.ReadAllBytes("Assets/ProgressSnapshot.cs"))) throw new Exception("Reverse refactor did not restore exact source bytes.");
            if (reverse && ((string)rowType.GetField("symbol", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(row) is not "Progress" || (string)rowType.GetField("appliedSymbol", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(row) is not "Progress" || rowType.GetField("previousSymbol", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(row) != null)) throw new Exception("Reverse refactor did not restore applied naming state.");
            var guid = (string)rowType.GetField("guid", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(row); if (guid != "e15bb6fb8fda41bdb3cb375723491181") throw new Exception("Rename changed slot identity.");
            File.WriteAllText(Path.Combine(evidence, reverse ? "rename-revert.txt" : "rename-apply.txt"), "Passed: " + from + " -> " + to + " / " + guid + " / " + string.Join(", ", paths));
        } catch (Exception error) { UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
    }
}