﻿using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using RiseOn.Data.Cloud.Generator;
internal static class Program {
    private static int Main() {
        try {
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator).Select(value => MetadataReference.CreateFromFile(value)).ToArray();
            var vendor = Reference("Google.Play.Games", "namespace GooglePlayGames.BasicApi.SavedGame { public class Client { public void Open() {} } }", references);
            var apple = Reference("Apple.GameKit", "namespace Apple.GameKit { public class GKLocalPlayer { public void FetchSavedGames() {} public void Authenticate() {} } }", references);
            var cloud = Reference("RiseOn.Data.Cloud", "namespace RiseOn.Data.Cloud { public class Marker {} }", references);
            var checks = new[] {
                ("direct Google", "class Game { void Run(GooglePlayGames.BasicApi.SavedGame.Client c) { c.Open(); } }", "Game", true, 1),
                ("alias", "using Save = GooglePlayGames.BasicApi.SavedGame.Client; class Game { void Run(Save c) { c.Open(); } }", "Game", true, 1),
                ("method reference", "class Game { void Run(GooglePlayGames.BasicApi.SavedGame.Client c) { System.Action a = c.Open; } }", "Game", true, 1),
                ("namespace spoof", "namespace RiseOn.Data.Cloud { class Game { void Run(GooglePlayGames.BasicApi.SavedGame.Client c) { c.Open(); } } }", "Game", true, 1),
                ("pragma", "#pragma warning disable RODC001\nclass Game { void Run(GooglePlayGames.BasicApi.SavedGame.Client c) { c.Open(); } }", "Game", true, 0),
                ("without reference", "class Game { void Run(GooglePlayGames.BasicApi.SavedGame.Client c) { c.Open(); } }", "Game", false, 0),
                ("own runtime", "class Game { void Run(GooglePlayGames.BasicApi.SavedGame.Client c) { c.Open(); } }", "RiseOn.Data.Cloud", true, 0),
                ("own editor", "class Game { void Run(GooglePlayGames.BasicApi.SavedGame.Client c) { c.Open(); } }", "RiseOn.Data.Cloud.Editor", true, 0),
                ("vendor", "class Game { void Run(Apple.GameKit.GKLocalPlayer c) { c.FetchSavedGames(); } }", "Apple.GameKit", true, 0),
                ("Apple save", "class Game { void Run(Apple.GameKit.GKLocalPlayer c) { c.FetchSavedGames(); } }", "Game", true, 1),
                ("Apple auth belongs to Auth", "class Game { void Run(Apple.GameKit.GKLocalPlayer c) { c.Authenticate(); } }", "Game", true, 0),
                ("unrelated name", "class Game { void Open() {} void Run() { Open(); } }", "Game", true, 0)
            };
            foreach (var check in checks) {
                var refs = references.Concat(new[] { vendor, apple }).Concat(check.Item4 ? new[] { cloud } : Array.Empty<MetadataReference>());
                var compilation = CSharpCompilation.Create(check.Item3, new[] { CSharpSyntaxTree.ParseText(check.Item2) }, refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                var errors = compilation.GetDiagnostics().Where(value => value.Severity is DiagnosticSeverity.Error).ToArray(); if (errors.Length > 0) throw new Exception(string.Join("\n", errors.Select(value => value.ToString())));
                var diagnostics = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new CloudAnalyzer())).GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
                if (diagnostics.Length != check.Item5) throw new Exception(check.Item1 + ": expected " + check.Item5 + ", got " + diagnostics.Length);
                Console.WriteLine("PASS " + check.Item1);
            }
            Console.WriteLine(checks.Length + " analyzer checks passed."); return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }

        static MetadataReference Reference(string name, string source, MetadataReference[] references) {
            var compilation = CSharpCompilation.Create(name, new[] { CSharpSyntaxTree.ParseText(source) }, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); using var stream = new MemoryStream();
            var result = compilation.Emit(stream); if (!result.Success) throw new Exception(string.Join("\n", result.Diagnostics.Select(value => value.ToString()))); return MetadataReference.CreateFromImage(stream.ToArray());
        }
    }

}