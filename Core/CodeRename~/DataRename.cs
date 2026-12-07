using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
internal static class DataRenameProgram {
    public sealed class Rename { public string From; public string To; }
    public sealed class Input { public string Name; public string[] Sources; public string[] References; public string[] Defines; }
    public sealed class Request { public string TypeName; public string TypeAssembly; public Rename[] Renames; public Input[] Assemblies; public string[] Writable; }
    public sealed class Change { public string Path; public string Before; public string After; }
    private static int Main(string[] args) {
        try { Execute(args); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        static void Execute(string[] args) {
            var options = new JsonSerializerOptions { IncludeFields = true };
            var request = JsonSerializer.Deserialize<Request>(File.ReadAllText(args[0]), options);
            var map = request.Renames.ToDictionary(x => x.From, x => x.To);
            var allowed = request.Writable.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var edits = new Dictionary<string, Dictionary<int, (int Length, string Text)>>(StringComparer.OrdinalIgnoreCase);
            var originals = request.Writable.ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
            foreach (var input in request.Assemblies) {
                var candidates = input.Sources.Where(allowed.Contains).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(path => new KeyValuePair<string, string>(path, File.ReadAllText(path))).Where(x => map.Keys.Any(x.Value.Contains)).ToArray();
                if (candidates.Length is 0) continue;
                var sources = input.Sources.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(path => path, File.ReadAllText);
                var references = input.References.Distinct(StringComparer.OrdinalIgnoreCase).Select(path => MetadataReference.CreateFromFile(path)).ToArray();
                foreach (var file in candidates) {
                    // Enumerating conditional symbols covers Player, platform, and custom-define branches.
                    // Large state spaces fail before any project source is changed.
                    var raw = CSharpSyntaxTree.ParseText(file.Value).GetRoot();
                    var symbols = raw.DescendantNodes(descendIntoTrivia: true).OfType<DirectiveTriviaSyntax>()
                        .Where(x => x is IfDirectiveTriviaSyntax or ElifDirectiveTriviaSyntax)
                        .SelectMany(x => x.DescendantNodes().OfType<IdentifierNameSyntax>()).Select(x => x.Identifier.ValueText).Distinct().ToArray();
                    if (symbols.Length > 10) throw new InvalidOperationException("Too many conditional symbols to verify rename safely: " + file.Key);
                    var baseline = input.Defines.Except(symbols).ToArray();
                    for (var mask = 0; mask < (1 << symbols.Length); mask++) {
                        var defines = baseline.Concat(symbols.Where((_, index) => (mask & (1 << index)) is not 0));
                        var parse = new CSharpParseOptions(LanguageVersion.Latest, documentationMode: DocumentationMode.Diagnose, preprocessorSymbols: defines);
                        var trees = sources.Select(x => CSharpSyntaxTree.ParseText(x.Value, parse, x.Key)).ToArray();
                        var compilation = CSharpCompilation.Create(input.Name, trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                        var assembly = compilation.Assembly.Name == request.TypeAssembly ? compilation.Assembly : compilation.SourceModule.ReferencedAssemblySymbols.SingleOrDefault(x => x.Name == request.TypeAssembly);
                        var target = assembly?.GetTypeByMetadataName(request.TypeName);
                        var tree = trees.Single(x => x.FilePath == file.Key); var model = compilation.GetSemanticModel(tree);
                        var members = target?.GetMembers().Where(x => map.ContainsKey(x.Name)).ToHashSet(SymbolEqualityComparer.Default);
                        foreach (var name in tree.GetRoot().DescendantNodes(descendIntoTrivia: true).OfType<SimpleNameSyntax>().Where(x => map.ContainsKey(x.Identifier.ValueText))) {
                            if (name is IdentifierNameSyntax identifier && model.GetAliasInfo(identifier) != null) continue;
                            var info = model.GetSymbolInfo(name);
                            if (info.Symbol == null) throw new InvalidOperationException("Cannot prove rename binding at " + file.Key + ":" + name.SpanStart + ". Resolve this source before refactoring.");
                            if (members == null || !members.Contains(info.Symbol.OriginalDefinition)) continue;
                            if (!edits.TryGetValue(file.Key, out var replacements)) edits.Add(file.Key, replacements = new());
                            var replacement = (name.Identifier.Span.Length, map[info.Symbol.Name]);
                            if (replacements.TryGetValue(name.Identifier.SpanStart, out var existing) && existing != replacement) throw new InvalidOperationException("Conflicting rename at " + file.Key);
                            replacements[name.Identifier.SpanStart] = replacement;
                        }
                    }
                }
            }
            var changes = new List<Change>();
            foreach (var file in edits.OrderBy(x => x.Key, StringComparer.Ordinal)) {
                var bytes = originals[file.Key]; using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
                var text = reader.ReadToEnd(); var encoding = reader.CurrentEncoding; var preamble = encoding.GetPreamble();
                var bom = preamble.Length > 0 && bytes.Take(preamble.Length).SequenceEqual(preamble);
                foreach (var edit in file.Value.OrderByDescending(x => x.Key)) text = text.Remove(edit.Key, edit.Value.Length).Insert(edit.Key, edit.Value.Text);
                var after = (bom ? preamble : Array.Empty<byte>()).Concat(encoding.GetBytes(text)).ToArray();
                changes.Add(new Change { Path = file.Key, Before = Convert.ToBase64String(bytes), After = Convert.ToBase64String(after) });
            }
            File.WriteAllText(args[1], JsonSerializer.Serialize(new { Changes = changes }, options));
        }
    }

}