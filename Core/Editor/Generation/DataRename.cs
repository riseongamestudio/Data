using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using RiseOn.Utils.Editor;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.PackageManager;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
namespace RiseOn.Data.Editor {
    // Utils covers the active Editor compilation. The supplement unions symbol-bound edits
    // across conditional branches, including scripts excluded by the current platform's asmdefs.
    internal static class DataRename {
        [Serializable] internal sealed class Change { public string Path; public string Before; public string After; }
        [Serializable] private sealed class Response { public Change[] Changes; }
        [Serializable] private sealed class Rename { public string From; public string To; }
        [Serializable] private sealed class Input { public string Name; public string[] Sources; public string[] References; public string[] Defines; }
        [Serializable] private sealed class Request { public string TypeName; public string TypeAssembly; public Rename[] Renames; public Input[] Assemblies; public string[] Writable; }
        internal sealed class Plan {
            internal readonly CodeRename.Plan Editor;
            internal readonly Change[] Changes;
            internal readonly (string From, string To)[] Renames;
            internal readonly Dictionary<string, byte[]> Sources;
            internal IReadOnlyList<string> Paths { get; }
            internal Plan(CodeRename.Plan editor, Change[] changes, (string From, string To)[] renames, Dictionary<string, byte[]> sources) {
                Editor = editor; Changes = changes; Renames = renames; Sources = sources;
                Paths = Array.AsReadOnly(changes.Select(x => x.Path).Union(editor.Paths, StringComparer.OrdinalIgnoreCase).ToArray());
            }
        }
        internal static Plan Preview(Type type, IReadOnlyCollection<(string From, string To)> renames) {
            var snapshots = Scripts().Select(Path.GetFullPath).ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
            var editor = CodeRename.Preview(type, renames);
            if (renames.Count is 0) return new Plan(editor, Array.Empty<Change>(), renames.ToArray(), snapshots);
            var writable = Scripts().Select(Path.GetFullPath).ToArray();
            var assemblies = CompilationPipeline.GetAssemblies(AssembliesType.Editor).Concat(CompilationPipeline.GetAssemblies(AssembliesType.Player)).ToArray();
            var inputs = assemblies.Select(assembly => new Input {
                Name = assembly.name, Sources = assembly.sourceFiles.Select(Path.GetFullPath).ToArray(),
                References = assembly.allReferences.Select(Path.GetFullPath).Where(File.Exists).Distinct().ToArray(), Defines = assembly.defines
            }).ToList();
            var known = inputs.SelectMany(x => x.Sources).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var other = writable.Where(path => !known.Contains(path)).ToArray();
            if (other.Length > 0) inputs.Add(new Input {
                Name = "DataRenameExcludedScripts", Sources = other,
                References = inputs.SelectMany(x => x.References).Concat(assemblies.Select(x => Path.GetFullPath(x.outputPath))).Where(File.Exists).Distinct().ToArray(),
                Defines = inputs.SelectMany(x => x.Defines).Distinct().ToArray()
            });
            var folder = Path.GetFullPath("Library/RiseOn/DataRename"); Directory.CreateDirectory(folder);
            var contents = EditorApplication.applicationContentsPath;
            var roslyn = Path.Combine(contents, "DotNetSdkRoslyn"); var runtime = Path.Combine(contents, "NetCoreRuntime");
            var dotnet = Path.Combine(runtime, Application.platform is RuntimePlatform.WindowsEditor ? "dotnet.exe" : "dotnet");
            var source = Path.Combine(PackageInfo.FindForAssembly(typeof(DataRename).Assembly).resolvedPath, "CodeRename~/DataRename.cs");
            var executable = Path.Combine(folder, "DataRename.dll");
            var framework = Directory.GetDirectories(Path.Combine(runtime, "shared/Microsoft.NETCore.App")).Single();
            var references = Directory.GetFiles(framework, "*.dll").Where(Managed).Concat(new[] { Path.Combine(roslyn, "Microsoft.CodeAnalysis.dll"), Path.Combine(roslyn, "Microsoft.CodeAnalysis.CSharp.dll") });
            var response = Path.Combine(folder, "build.rsp");
            File.WriteAllLines(response, new[] { "-nologo", "-nostdlib", "-target:exe", "-out:" + Quote(executable), Quote(source) }.Concat(references.Select(path => "-reference:" + Quote(path))));
            Run(dotnet, "exec " + Quote(Path.Combine(roslyn, "csc.dll")) + " @" + Quote(response));
            foreach (var name in new[] { "Microsoft.CodeAnalysis.dll", "Microsoft.CodeAnalysis.CSharp.dll", "System.Collections.Immutable.dll", "System.Reflection.Metadata.dll" }) {
                var dependency = Path.Combine(roslyn, name); if (File.Exists(dependency)) File.Copy(dependency, Path.Combine(folder, name), true);
            }
            File.Copy(Path.Combine(roslyn, "csc.runtimeconfig.json"), Path.Combine(folder, "DataRename.runtimeconfig.json"), true);
            var input = Path.Combine(folder, "request.json"); var output = Path.Combine(folder, "response.json");
            File.WriteAllText(input, JsonUtility.ToJson(new Request { TypeName = type.FullName, TypeAssembly = type.Assembly.GetName().Name, Renames = renames.Select(x => new Rename { From = x.From, To = x.To }).ToArray(), Assemblies = inputs.ToArray(), Writable = writable }));
            Run(dotnet, Quote(executable) + " " + Quote(input) + " " + Quote(output));
            var result = JsonUtility.FromJson<Response>(File.ReadAllText(output));
            if (result?.Changes == null) throw new InvalidOperationException("Data rename returned no preview.");
            return new Plan(editor, result.Changes, renames.ToArray(), snapshots);
            static bool Managed(string path) {
                using var stream = File.OpenRead(path); using var reader = new BinaryReader(stream);
                stream.Position = 0x3c; var pe = reader.ReadUInt32(); stream.Position = pe;
                if (reader.ReadUInt32() is not 0x00004550) return false;
                stream.Position = pe + 24; var magic = reader.ReadUInt16();
                if (magic is not (0x10b or 0x20b)) return false;
                stream.Position = pe + 24 + (magic is 0x20b ? 112 : 96) + 14 * 8;
                return reader.ReadUInt32() is not 0;
            }
            static string Quote(string value) { return "\"" + value.Replace("\"", "\\\"") + "\""; }
            static void Run(string executable, string arguments) {
                using var process = Process.Start(new ProcessStartInfo(executable, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
                var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(60000)) { process.Kill(); throw new TimeoutException("Data rename exceeded 60 seconds."); }
                if (process.ExitCode is not 0) throw new InvalidOperationException(output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult());
            }
        }
        internal static void Apply(Plan plan) {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var allowed = Scripts().Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!allowed.SetEquals(plan.Sources.Keys)) throw new InvalidOperationException("Project scripts changed. Preview Data renames again.");
            foreach (var source in plan.Sources) if (!File.ReadAllBytes(source.Key).SequenceEqual(source.Value)) throw new InvalidOperationException("Data rename preview is stale: " + source.Key);
            foreach (var change in plan.Changes) {
                if (!allowed.Contains(change.Path) || !File.Exists(change.Path) || Convert.ToBase64String(File.ReadAllBytes(change.Path)) != change.Before) throw new InvalidOperationException("Data rename preview is stale: " + change.Path);
            }
            // Both previews share the same original bytes. Validate all files before writing.
            CodeRename.Apply(plan.Editor);
            foreach (var change in plan.Changes) File.WriteAllBytes(change.Path, Convert.FromBase64String(change.After));
        }
        private static IEnumerable<string> Scripts() {
            var roots = new[] { "Assets" }.Concat(PackageInfo.GetAllRegisteredPackages().Where(x => x.source is PackageSource.Embedded).Select(x => x.resolvedPath));
            return roots.Where(Directory.Exists).SelectMany(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories));
        }

    }
}