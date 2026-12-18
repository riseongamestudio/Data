﻿using System;
using System.IO;
using System.Linq;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using RiseOn.Data.Generator;
internal static class Program {
    private static MetadataReference[] references;
    private static MetadataReference data;
    private static int tests;
    private static int Main(string[] args) {
        try {
            references = Directory.GetFiles(args[0], "*.dll").Select(path => MetadataReference.CreateFromFile(path)).ToArray();
            var stub = Compile("RiseOn.Data", @"using System; namespace RiseOn.Data { public class DataSdk {} public class DataKey<T> { public DataKey(Guid id,string name,int schema){} } public static class DataCatalog {public static void RegisterGenerated<T>(DataKey<T> key) where T : class,new() {} } [AttributeUsage(AttributeTargets.Assembly,AllowMultiple=true)] public class DataSlotAttribute:Attribute {public DataSlotAttribute(string id,string name,Type type,int schema=1){} } } namespace UnityEngine {public enum RuntimeInitializeLoadType { AfterAssembliesLoaded } public class RuntimeInitializeOnLoadMethodAttribute:Attribute {public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType value){} } public static class PlayerPrefs {public static void SetInt(string key,int value){} } }");
            using var bytes = new MemoryStream(); var emitted = stub.Emit(bytes); if (!emitted.Success) throw new Exception(string.Join("\n", emitted.Diagnostics)); data = MetadataReference.CreateFromImage(bytes.ToArray());
            Analyzer("Game", "System.IO.File.WriteAllText(\"save.json\",\"data\");", 1);
            Analyzer("Game", "System.IO.File.ReadAllText(path);", 1);
            Analyzer("Game", "System.IO.File.WriteAllText(\"Assets/fixture.json\",\"data\");", 0);
            Analyzer("Game", "UnityEngine.PlayerPrefs.SetInt(\"level\",1);", 1);
            Analyzer("Game", "using var file = new System.IO.FileStream(path, System.IO.FileMode.Create);", 1);
            Analyzer("RiseOn.Data.Editor", "System.IO.File.WriteAllText(path,\"data\");", 0);
            Analyzer("Game", "System.IO.File.WriteAllText(path,\"data\");", 0, false);
            Analyzer("Game", "\n#pragma warning disable RODA001\nSystem.IO.File.WriteAllText(path,\"data\");\n#pragma warning restore RODA001\n", 0);
            Analyzer("Game", "System.IO.File.WriteAllText(path,\"data\");", 1, true, "RiseOn.Data");
            Generate("[assembly:RiseOn.Data.DataSlot(\"e15bb6fb8fda41bdb3cb375723491181\",\"State\",typeof(State))] public class State {public int Value;}", false);
            Generate("[assembly:RiseOn.Data.DataSlot(\"invalid\",\"State\",typeof(State))] public class State {}", true);
            Generate("[assembly:RiseOn.Data.DataSlot(\"e15bb6fb8fda41bdb3cb375723491181\",\"State\",typeof(State))] public abstract class State {}", true);
            Console.WriteLine($"PASS {tests} analyzer/generator cases"); return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    private static CSharpCompilation Compile(string assembly, string source, bool withData = false) { return CSharpCompilation.Create(assembly, new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp9)) }, withData ? references.Concat(new[] { data }) : references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); }
    private static void Analyzer(string assembly, string body, int count, bool withData = true, string space = "Game") {
        var compilation = Compile(assembly, "namespace " + space + " { public class Test {public void Save(string path){" + body + "}}}", withData);
        // Missing Unity references in the no-Data control do not affect the File control's semantic binding.
        var errors = compilation.GetDiagnostics().Where(x => x.Severity is DiagnosticSeverity.Error).ToArray(); if (errors.Length > 0) throw new Exception(string.Join("\n", errors.Select(x => x.ToString())));
        var diagnostics = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new DataWriteAnalyzer())).GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
        var actual = diagnostics.Count(x => x.Id is "RODA001" && !x.IsSuppressed); if (actual != count) throw new Exception($"{assembly}: expected {count}, got {actual}: {body}"); tests++;
    }
    private static void Generate(string source, bool invalid) {
        var compilation = Compile("Consumer", source, true); GeneratorDriver driver = CSharpGeneratorDriver.Create(new[] { new DataGenerator() }, parseOptions: new CSharpParseOptions(LanguageVersion.CSharp9)); driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var errors = diagnostics.Where(x => x.Severity is DiagnosticSeverity.Error).ToArray();
        if (invalid != errors.Any(x => x.Id is "RODA002")) throw new Exception("Unexpected consumer generator validation result.");
        if (!invalid) { var compileErrors = output.GetDiagnostics().Where(x => x.Severity is DiagnosticSeverity.Error).ToArray(); if (compileErrors.Length > 0) throw new Exception(string.Join("\n", compileErrors.Select(x => x.ToString()))); }
        tests++;
    }
}