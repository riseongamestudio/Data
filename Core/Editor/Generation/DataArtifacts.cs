using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using RiseOn.Utils.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
namespace RiseOn.Data.Editor {
    internal static class DataArtifacts {
        internal const string SourcePath = DataSettings.GeneratedDirectory + "/DataKeys.g.cs";
        internal const string LinkPath = DataSettings.GeneratedDirectory + "/link.xml";
        internal static string Authoring(DataSettings settings) {
            var serialized = Newtonsoft.Json.Linq.JObject.Parse(UnityEngine.JsonUtility.ToJson(settings));
            var authoring = new Newtonsoft.Json.Linq.JObject();
            foreach (var field in new[] { "keys" }) authoring[field] = serialized[field]?.DeepClone();
            return authoring.ToString(Newtonsoft.Json.Formatting.None);
        }
        internal static bool HasPending(DataSettings settings) { return settings != null && Authoring(settings) != settings.appliedAuthoring; }
        internal static void Discard(DataSettings settings) {
            if (string.IsNullOrEmpty(settings.appliedAuthoring)) throw new InvalidOperationException("Apply the initial catalog before discarding edits.");
            Undo.RecordObject(settings, "Discard unapplied authoring edits");
            UnityEngine.JsonUtility.FromJsonOverwrite(settings.appliedAuthoring, settings);
            EditorUtility.SetDirty(settings); DeferredSave.Request(settings);
        }
        internal static IEnumerable<SettingsIssue> Issues() { return Issues(DataSettings.Current); }
        internal static IEnumerable<SettingsIssue> Issues(DataSettings settings) {
            if (settings == null) { yield return new SettingsIssue(BuildTarget.NoTarget, true, "Create Data settings, define keys, then Apply.", "Create settings", DataSettingsProvider.CreateAsset); yield break; }
            Exception failure = null; (byte[] source, byte[] link) output = default;
            try { output = Generate(settings); } catch (Exception error) { failure = error; }
            if (failure != null) { yield return new SettingsIssue(BuildTarget.NoTarget, true, failure.Message, "Edit keys", DataSettingsProvider.Open, settings, "keys"); yield break; }
            if (settings.keys.Any(x => x.appliedSymbol != x.symbol) || !Matches(SourcePath, output.source) || !Matches(LinkPath, output.link) || settings.fingerprint != Fingerprint(output)) yield return new SettingsIssue(BuildTarget.NoTarget, true, "Data keys or preservation artifacts are stale. Preview renamed usages before Apply.", "Open Data", DataSettingsProvider.Open);
        }
        internal static void Apply(DataSettings settings) {
            var output = Generate(settings);
            if (settings.keys.Any(x => !string.IsNullOrEmpty(x.appliedSymbol) && x.appliedSymbol != x.symbol)) throw new InvalidOperationException("Refactor renamed usages before Apply.");
            var outputs = new[] { (SourcePath, output.source), (LinkPath, output.link) };
            foreach (var item in outputs) {
                Directory.CreateDirectory(Path.GetDirectoryName(item.Item1));
                if (File.Exists(item.Item1) && (File.GetAttributes(item.Item1) & FileAttributes.ReadOnly) is not 0) throw new IOException("Generated file is read-only: " + item.Item1);
                File.WriteAllBytes(item.Item1 + ".staged", item.Item2);
            }
            var previous = outputs.Select(x => File.Exists(x.Item1) ? File.ReadAllBytes(x.Item1) : null).ToArray();
            try {
                AssetDatabase.StartAssetEditing();
                foreach (var item in outputs) { if (File.Exists(item.Item1)) File.Replace(item.Item1 + ".staged", item.Item1, null); else File.Move(item.Item1 + ".staged", item.Item1); }
                Undo.RecordObject(settings, "Apply Data keys"); foreach (var key in settings.keys) key.appliedSymbol = key.symbol;
                settings.fingerprint = Fingerprint(output); settings.appliedAuthoring = Authoring(settings); EditorUtility.SetDirty(settings); AssetDatabase.SaveAssetIfDirty(settings);
            } catch {
                for (var i = 0; i < outputs.Length; i++) { if (previous[i] == null) File.Delete(outputs[i].Item1); else File.WriteAllBytes(outputs[i].Item1, previous[i]); }
                throw;
            } finally { AssetDatabase.StopAssetEditing(); AssetDatabase.Refresh(); }
        }
        internal static void Refactor(DataSettings settings, CodeRename.Plan plan, bool reverse = false) {
            if (reverse && HasPending(settings)) throw new InvalidOperationException("Apply or discard unapplied catalog edits before undoing an applied rename. For pending names, Preview and Refactor their usages first.");
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var renames = settings.keys.Select(key => (From: key.appliedSymbol, To: reverse && !string.IsNullOrEmpty(key.previousSymbol) ? key.previousSymbol : reverse ? key.appliedSymbol : key.symbol)).Where(x => !string.IsNullOrEmpty(x.From) && x.From != x.To).OrderBy(x => x.From, StringComparer.Ordinal).ToArray();
            if (!renames.SequenceEqual(plan.Renames.OrderBy(x => x.From, StringComparer.Ordinal))) throw new InvalidOperationException("Key edits changed. Preview again.");
            var snapshot = EditorJsonUtility.ToJson(settings);
            var originals = plan.Paths.ToDictionary(path => path, File.ReadAllBytes);
            foreach (var path in originals.Keys) if ((File.GetAttributes(path) & FileAttributes.ReadOnly) is not 0) throw new IOException("Rename target is read-only: " + path);
            try {
                Undo.RecordObject(settings, reverse ? "Revert Data names" : "Refactor Data names");
                if (reverse) foreach (var key in settings.keys) key.symbol = string.IsNullOrEmpty(key.previousSymbol) ? key.appliedSymbol : key.previousSymbol;
                Generate(settings);
                CodeRename.Apply(plan);
                foreach (var key in settings.keys) {
                    if (reverse && !string.IsNullOrEmpty(key.previousSymbol)) { key.symbol = key.previousSymbol; key.appliedSymbol = key.previousSymbol; key.previousSymbol = null; }
                    else if (!reverse && key.appliedSymbol != key.symbol) { key.previousSymbol = key.appliedSymbol; key.appliedSymbol = key.symbol; }
                }
                Apply(settings);
            } catch (Exception failure) {
                var failures = new List<Exception> { failure };
                foreach (var file in originals) { try { File.WriteAllBytes(file.Key, file.Value); } catch (Exception restore) { failures.Add(new IOException("Restore failed: " + file.Key, restore)); } }
                EditorJsonUtility.FromJsonOverwrite(snapshot, settings); EditorUtility.SetDirty(settings); DeferredSave.Request(settings);
                if (failures.Count > 1) throw new AggregateException("Refactor failed; these files could not be restored. Review the reported paths before continuing.", failures);
                throw;
            }
        }
        internal static (byte[] source, byte[] link) Generate(DataSettings settings) {
            var ids = new HashSet<Guid>(); var symbols = new HashSet<string>(StringComparer.Ordinal); var preserved = new HashSet<Type>();
            var text = new StringBuilder("// <auto-generated/>\n#if ODIN_INSPECTOR_4_1\nnamespace RiseOn.Data.Generated {\n    public static class DataKeys {\n");
            foreach (var key in settings.keys.OrderBy(x => x.guid, StringComparer.Ordinal)) {
                if (!Guid.TryParseExact(key.guid, "N", out var guid) || guid == Guid.Empty || !ids.Add(guid)) throw new InvalidOperationException("Every key needs a unique stable GUID.");
                if (!ValidSymbol(key.symbol) || !symbols.Add(key.symbol) || key.symbol is "DataKeys" or "Register") throw new InvalidOperationException("Every key needs a unique C# identifier: " + key.symbol);
                var type = key.model.Type; ValidateModel(type, preserved);
                if (key.schema < 1) throw new InvalidOperationException("Schema must be positive: " + key.symbol);
                ValidateFactory(key.contract.Type, key.contract.IsMissing, typeof(IDataContract<>).MakeGenericType(type), preserved);
                ValidateFactory(key.legacyImporter.Type, key.legacyImporter.IsMissing, typeof(IDataLegacyImporter<>).MakeGenericType(type), preserved);
                if (key.legacyImporter.Type != null) {
                    var importer = Activator.CreateInstance(key.legacyImporter.Type);
                    var declaration = typeof(IDataLegacyImporter<>).MakeGenericType(type);
                    foreach (var property in new[] { "PrimaryPath", "BackupPath" }) {
                        var relative = (string)declaration.GetProperty(property).GetValue(importer);
                        LegacyPaths.Resolve(relative, UnityEngine.Application.persistentDataPath, Path.Combine(UnityEngine.Application.persistentDataPath, "RiseOn", "Data"));
                    }
                }
                var model = TypeName(type);
                text.AppendLine($"        public static readonly global::RiseOn.Data.DataKey<{model}> {key.symbol} = new(new global::System.Guid(\"{key.guid}\"), \"{key.symbol}\", {key.schema}, {Factory(key.contract.Type)}, {Factory(key.legacyImporter.Type)});");
            }
            text.AppendLine("        [global::UnityEngine.RuntimeInitializeOnLoadMethod(global::UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]");
            text.AppendLine("#if UNITY_EDITOR\n        [global::UnityEditor.InitializeOnLoadMethod]\n#endif\n        private static void Register() {");
            foreach (var key in settings.keys.OrderBy(x => x.guid, StringComparer.Ordinal)) text.AppendLine($"            global::RiseOn.Data.DataCatalog.RegisterGenerated({key.symbol});");
            text.AppendLine("        }\n    }\n}\n#endif");
            foreach (var declaration in ConsumerSlots()) { if (!ids.Add(Guid.Parse(declaration.Id))) throw new InvalidOperationException("Duplicate consumer Data GUID."); ValidateModel(declaration.Model, preserved); }
            var linker = new XElement("linker", preserved.Where(x => !x.IsArray).Select(x => x.IsGenericType ? x.GetGenericTypeDefinition() : x).Distinct().OrderBy(x => x.Assembly.GetName().Name, StringComparer.Ordinal).ThenBy(x => x.FullName, StringComparer.Ordinal).GroupBy(x => x.Assembly.GetName().Name).Select(group => new XElement("assembly", new XAttribute("fullname", group.Key), group.Select(type => new XElement("type", new XAttribute("fullname", type.FullName), new XAttribute("preserve", "all"))))));
            return (new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(text.ToString().TrimEnd().Replace("\r\n", "\n").Replace("\n", "\r\n"))).ToArray(), Encoding.UTF8.GetBytes(linker.ToString().Replace("\r\n", "\n")));
            static string Factory(Type type) { return type == null ? "null" : "new " + TypeName(type) + "()"; }
        }
        internal static IEnumerable<DataSlotAttribute> ConsumerSlots() { return AppDomain.CurrentDomain.GetAssemblies().SelectMany(assembly => assembly.GetCustomAttributes<DataSlotAttribute>()); }
        internal static bool ValidSymbol(string symbol) {
            if (string.IsNullOrWhiteSpace(symbol) || !(char.IsLetter(symbol[0]) || symbol[0] is '_') || symbol.Skip(1).Any(x => !char.IsLetterOrDigit(x) && x is not '_')) return false;
            return !new HashSet<string>(("abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while async await record required file global var dynamic get set init value partial where yield").Split(' ')).Contains(symbol);
        }
        internal static string TypeName(Type type) {
            if (type.IsGenericType) return "global::" + type.GetGenericTypeDefinition().FullName.Split('`')[0].Replace('+', '.') + "<" + string.Join(", ", type.GetGenericArguments().Select(TypeName)) + ">";
            return "global::" + type.FullName.Replace('+', '.');
        }
        private static void ValidateFactory(Type type, bool missing, Type contract, HashSet<Type> preserved) {
            if (missing) throw new InvalidOperationException("A contract or importer type is missing.");
            if (type == null) return;
            if (!type.IsVisible || type.IsAbstract || type.ContainsGenericParameters || !contract.IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null) throw new InvalidOperationException("Select a public concrete factory implementing " + contract);
            preserved.Add(type);
        }
        private static void ValidateModel(Type type, HashSet<Type> seen) {
            if (type == null || !type.IsClass || type.IsAbstract || type.ContainsGenericParameters || !type.IsVisible || type.IsGenericType || type.GetConstructor(Type.EmptyTypes) == null) throw new InvalidOperationException("Select a public concrete model with a public default constructor.");
            Visit(type, seen);
            static void Visit(Type current, HashSet<Type> seen) {
                if (seen.Contains(current)) return;
                if (typeof(UnityEngine.Object).IsAssignableFrom(current) || current.IsPointer || current.IsByRef || current == typeof(object) || current.IsInterface || current.IsAbstract || typeof(Delegate).IsAssignableFrom(current)) throw new InvalidOperationException("Unsupported JSON member type: " + current);
                if (current.IsPrimitive || current.IsEnum || current == typeof(string) || current == typeof(decimal) || current == typeof(Guid) || current == typeof(DateTime) || current == typeof(DateTimeOffset) || current == typeof(TimeSpan)) return;
                if (!current.IsVisible || current.ContainsGenericParameters) throw new InvalidOperationException("JSON member types must be public and concrete: " + current);
                seen.Add(current);
                if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(Dictionary<,>) && current.GetGenericArguments()[0] != typeof(string)) throw new InvalidOperationException("JSON dictionaries require string keys: " + current);
                if (current.IsArray) { Visit(current.GetElementType(), seen); return; }
                if (current.IsGenericType && (current.GetGenericTypeDefinition() == typeof(List<>) || current.GetGenericTypeDefinition() == typeof(Dictionary<,>) || current.GetGenericTypeDefinition() == typeof(Nullable<>))) { foreach (var argument in current.GetGenericArguments()) Visit(argument, seen); return; }
                if (current.IsClass && current.GetConstructor(Type.EmptyTypes) == null) throw new InvalidOperationException("JSON member needs a default constructor: " + current);
                if (new DefaultContractResolver().ResolveContract(current) is not JsonObjectContract json || json.Converter != null) throw new InvalidOperationException("Unsupported JSON contract: " + current);
                foreach (var member in json.Properties.Where(x => !x.Ignored)) { if (member.Converter != null || member.ItemConverter != null) throw new InvalidOperationException("Custom member converters need an explicit supported model contract."); Visit(member.PropertyType, seen); }
            }
        }
        private static bool Matches(string path, byte[] bytes) { return File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes); }
        private static string Fingerprint((byte[] source, byte[] link) output) { return Envelope.HashText(output.source.Concat(output.link).ToArray()); }
    }
    internal sealed class DataBuildGuard : IPreprocessBuildWithReport {
        public int callbackOrder => 0;
        public void OnPreprocessBuild(BuildReport report) { Validate(DataSettings.Current); }
        internal static void Validate(DataSettings settings) { var issue = DataArtifacts.Issues(settings).FirstOrDefault(x => x.Blocking); if (issue != null) throw new BuildFailedException(issue.Message); }
    }
}