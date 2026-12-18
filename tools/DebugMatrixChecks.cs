using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build.Player;
using UnityEditor.Compilation;
using UnityEngine;

internal static class DebugMatrixChecks {
    [Serializable] private sealed class Result {
        public bool ok;
        public string target;
        public string profile;
        public string error;
        public string[] assemblies;
    }
    public static void Run() {
        var result = new Result { target = Argument("-debugTarget") };
        try {
            bool tools = bool.Parse(Argument("-debugTools"));
            result.profile = tools ? "Tester symbol compilation fixture" : "Final script compilation";
            if (result.target is "Editor") {
                result.assemblies = CompilationPipeline.GetAssemblies(AssembliesType.Editor).Select(assembly => assembly.name).ToArray();
            } else {
                var target = (BuildTarget)Enum.Parse(typeof(BuildTarget), result.target);
                var group = BuildPipeline.GetBuildTargetGroup(target);
                if (!BuildPipeline.IsBuildTargetSupported(group, target)) throw new InvalidOperationException("Install the Unity target module: " + target);
                string output = "Library/DebugMatrix/" + target;
                Directory.CreateDirectory(output);
                // Compile the Tester symbol contract injected by DebugBuild.BuildPlayer, without a native build.
                var compiled = PlayerBuildInterface.CompilePlayerScripts(new ScriptCompilationSettings { target = target, group = group, extraScriptingDefines = tools ? new[] { "ODIN_INSPECTOR_4_1", "DEBUG_BUILD_TESTER", "DEBUG_TOOLS", "DEBUG_REQUEST_ADAPTER" } : new[] { "ODIN_INSPECTOR_4_1" } }, output);
                var files = compiled.assemblies?.ToArray() ?? Array.Empty<string>();
                foreach (string file in files) if (!File.Exists(Path.Combine(output, Path.GetFileName(file)))) throw new IOException("Missing compiled assembly: " + file);
                result.assemblies = files.Select(Path.GetFileNameWithoutExtension).ToArray();
            }
            bool debug = bool.Parse(Argument("-debugExpected"));
            foreach (string owner in new[] { "RiseOn.Data", "RiseOn.Achievement", "RiseOn.Data.Cloud", "RiseOn.Achievement.Cloud" }) {
                if (!result.assemblies.Contains(owner)) continue;
                if (result.assemblies.Contains(owner + ".Debug") != (debug && (result.target is "Editor" || tools))) throw new InvalidOperationException("Wrong Debug module state for " + owner);
            }
            if (!result.assemblies.Contains("RiseOn.Data")) throw new InvalidOperationException("Missing core assembly.");
            result.ok = true;
        } catch (Exception error) { result.error = error.ToString(); Debug.LogException(error); }
        try { File.WriteAllText(Argument("-debugResult"), JsonUtility.ToJson(result, true)); }
        catch (Exception error) { result.ok = false; Debug.LogException(error); }
        int exitCode = result.ok ? 0 : 1;
        // Leave the compilation callback before Unity tears down its native compiler workers.
        EditorApplication.delayCall += () => EditorApplication.Exit(exitCode);
    }
    public static void PrepareDependencies() {
        try {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(value => value.GetName().Name is "RiseOn.Debug.Editor");
            if (assembly != null) {
                const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                var type = assembly.GetType("RiseOn.Debug.Editor.DebugProjectSettings", true);
                var settings = type.GetMethod("Find", flags).Invoke(null, null) ?? type.GetMethod("Create", flags).Invoke(null, null);
                assembly.GetType("RiseOn.Debug.Editor.DebugCompiler", true).GetMethod("Apply", flags).Invoke(null, new[] { settings });
                AssetDatabase.SaveAssets();
            }
            EditorApplication.Exit(0);
        } catch (Exception error) { Debug.LogException(error.GetBaseException()); EditorApplication.Exit(1); }
    }
    private const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static Type Find(string name) { return AppDomain.CurrentDomain.GetAssemblies().Select(value => value.GetType(name)).FirstOrDefault(value => value != null); }
    private static object Call(string type, string method, params object[] arguments) {
        var owner = Find(type) ?? throw new TypeLoadException(type);
        var target = owner.GetMethods(All).SingleOrDefault(value => value.Name == method && value.GetParameters().Length == arguments.Length)
            ?? throw new MissingMethodException(type, method + "/" + arguments.Length);
        return target.Invoke(null, arguments);
    }
    private static object Current(string type) { return Find(type).GetProperty("Current", All).GetValue(null); }
    public static void PrepareFixture() {
        try {
            // Auth 3 has no authoring settings asset; its provider only displays setup and simulation controls.
            foreach (string provider in new[] { "RiseOn.Data.Editor.DataSettingsProvider", "RiseOn.Achievement.Editor.AchievementSettingsProvider", "RiseOn.Bootstrapper.Editor.BootSettingsProvider", "RiseOn.Data.Cloud.Editor.CloudSettingsProvider", "RiseOn.Achievement.Cloud.Editor.CloudSettingsProvider" }) {
                if (Find(provider) != null) Call(provider, "CreateAsset");
            }
            var data = (UnityEngine.Object)Current("RiseOn.Data.DataSettings");
            JsonUtility.FromJsonOverwrite("{\"keys\":[{\"guid\":\"75d23cb8cc9843059089f25bbf3831a1\",\"symbol\":\"MatrixProgress\",\"schema\":1}]}", data);
            var row = ((System.Collections.IList)data.GetType().GetField("keys", All).GetValue(data))[0];
            row.GetType().GetField("model", All).SetValue(row, Activator.CreateInstance(Find("RiseOn.Serializables.SerType"), typeof(DebugMatrixProgress)));
            Call("RiseOn.Data.Editor.DataArtifacts", "Apply", data);
            if (Find("RiseOn.Achievement.AchievementSettings") != null) {
                var achievement = (UnityEngine.Object)Current("RiseOn.Achievement.AchievementSettings");
                JsonUtility.FromJsonOverwrite("{\"definitions\":[{\"guid\":\"05f2e232e45a45a0bbe94e07cb4cb3bb\",\"symbol\":\"FirstWin\",\"target\":1,\"schema\":1},{\"guid\":\"edebcbb49faf48ebb71e6d0f48169c57\",\"symbol\":\"WinTen\",\"target\":10,\"schema\":1}]}", achievement);
                Call("RiseOn.Achievement.Editor.AchievementArtifacts", "Apply", achievement);
            }
            AssetDatabase.SaveAssets(); EditorApplication.Exit(0);
        } catch (Exception error) { Debug.LogException(error.GetBaseException()); EditorApplication.Exit(1); }
    }
    public static void FinishFixture() {
        try {
            Call("RiseOn.Data.Editor.DataArtifacts", "Apply", Current("RiseOn.Data.DataSettings"));
            if (Find("RiseOn.Data.Cloud.DataCloudSettings") != null) {
                var cloud = (UnityEngine.Object)Current("RiseOn.Data.Cloud.DataCloudSettings");
                JsonUtility.FromJsonOverwrite("{\"keys\":[{\"key\":\"75d23cb8cc9843059089f25bbf3831a1\",\"budget\":65536}]}", cloud);
                Call("RiseOn.Data.Cloud.Editor.CloudArtifacts", "Apply", cloud);
            }
            if (Find("RiseOn.Achievement.Cloud.AchievementCloudSettings") != null) Call("RiseOn.Achievement.Cloud.Editor.CloudArtifacts", "Apply", Current("RiseOn.Achievement.Cloud.AchievementCloudSettings"));
            AssetDatabase.SaveAssets(); EditorApplication.Exit(0);
        } catch (Exception error) { Debug.LogException(error.GetBaseException()); EditorApplication.Exit(1); }
    }
    private static string Argument(string name) {
        var arguments = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(arguments, name);
        if (index < 0 || index + 1 >= arguments.Length) throw new ArgumentException("Missing " + name);
        return arguments[index + 1];
    }
}
