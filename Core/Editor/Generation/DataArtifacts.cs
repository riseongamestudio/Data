using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
namespace RiseOn.Data.Editor {
    internal static class DataArtifacts {
        internal const string SourcePath = DataSettings.GeneratedDirectory + "/DataKeys.g.cs";
        internal const string LinkPath = DataSettings.GeneratedDirectory + "/link.xml";
        internal static string Authoring(DataSettings settings) => DataAuthoringReview.Snapshot(settings);
        internal static bool HasPending(DataSettings settings) { return settings != null && Authoring(settings) != settings.appliedAuthoring; }
        internal static void Discard(DataSettings settings) { IssueService.RequireMutation();
            if (string.IsNullOrEmpty(settings.appliedAuthoring)) throw new InvalidOperationException("Apply the initial catalog before discarding edits.");
            var gameId = settings.gameId;
            var keyId = settings.keyId;
            Undo.RecordObject(settings, "Discard unapplied authoring edits");
            // Older snapshots may contain root material. Never restore or retain that field.
            var authoring = DataAuthoringReview.WithoutMaterial(settings.appliedAuthoring);
            UnityEngine.JsonUtility.FromJsonOverwrite(authoring, settings);
            settings.appliedAuthoring = authoring;
            // Once initialized, identity survives discarding other pending authoring edits.
            if (!string.IsNullOrEmpty(gameId)) settings.gameId = gameId;
            if (!string.IsNullOrEmpty(keyId)) settings.keyId = keyId;
            EditorUtility.SetDirty(settings); DeferredSave.Request(settings);
        }
        internal static IEnumerable<IssueDescriptor> Issues() { return Issues(DataSettings.Current); }
        internal static bool ValidSecurity(DataSettings settings) => settings != null &&
            DataSecurityPolicy.Valid(settings.gameId, settings.keyId, settings.rootMaterialHex, settings.saveBudget);

        internal static IEnumerable<IssueDescriptor> Issues(DataSettings settings) {
            if (settings == null) { yield return new IssueDescriptor("data/settings/missing", "data.settings.missing", IssueSeverity.Error, true, "all", "Create Data settings, define keys, then Apply.", fixes: new[] { new IssueFix("data.settings.create", IssueFixKind.Mutation) }); yield break; }
            Exception failure = null; (byte[] source, byte[] link) output = default;
            try { output = Generate(settings); } catch (Exception error) { failure = error; }
            if (failure != null) { yield return new IssueDescriptor("data/settings/invalid", "data.settings.invalid", IssueSeverity.Error, true, "all", failure.Message, fixes: new[] { new IssueFix("data.settings.edit", IssueFixKind.ExternalStep) }); yield break; }
            if (!ValidSecurity(settings))
                yield return new IssueDescriptor("data/security/unconfigured", "data.security.unconfigured", IssueSeverity.Error, true, "all", "Security profile is missing or invalid. Initialize stable IDs, configure the whole-envelope budget and provision through the approved Editor source; Data fails closed until all fields are valid.", edit: new IssueEditLocator("data/security", "security", "Project/RiseOn/Data"), fixes: DataSecurityPolicy.ValidIds(settings.gameId, settings.keyId)
                        ? new[] { new IssueFix(DataSecurityAction.Configure, IssueFixKind.EditRequired), new IssueFix(DataSecurityAction.Provision, IssueFixKind.EditRequired) }
                        : string.IsNullOrEmpty(settings.gameId) && string.IsNullOrEmpty(settings.keyId)
                            ? new[] { new IssueFix("data.security.initialize", IssueFixKind.Mutation) }
                            : new[] { new IssueFix(DataSecurityAction.Status, IssueFixKind.ExternalStep) });
            if (HasPending(settings) || settings.keys.Any(x => x.appliedSymbol != x.symbol) || !Matches(SourcePath, output.source) || !Matches(LinkPath, output.link) || settings.fingerprint != Fingerprint(output)) yield return new IssueDescriptor("data/catalog/stale", "data.catalog.stale", IssueSeverity.Error, true, "all", "Data keys or preservation artifacts are stale. Preview renamed usages before Apply.", fixes: new[] { new IssueFix("data.settings.apply", IssueFixKind.Mutation) });
        }
        internal static void Apply(DataSettings settings) { IssueService.RequireMutation();
            if (!ValidSecurity(settings)) throw new InvalidOperationException("Data security configuration is missing or invalid; Apply is blocked.");
            var output = Generate(settings);
            ValidateDefaults(settings);
            if (settings.keys.Any(x => !string.IsNullOrEmpty(x.appliedSymbol) && x.appliedSymbol != x.symbol)) throw new InvalidOperationException("Refactor renamed usages before Apply.");
            var outputs = new[] { (SourcePath, output.source), (LinkPath, output.link) };
            if (Matches(SourcePath, output.source) && Matches(LinkPath, output.link) && settings.fingerprint == Fingerprint(output) && !HasPending(settings)) return;
            Undo.RecordObject(settings, "Apply Data keys");
            foreach (var item in outputs) {
                Directory.CreateDirectory(Path.GetDirectoryName(item.Item1));
                if (File.Exists(item.Item1) && (File.GetAttributes(item.Item1) & FileAttributes.ReadOnly) is not 0) throw new IOException("Generated file is read-only: " + item.Item1);
                File.WriteAllBytes(item.Item1 + ".staged", item.Item2);
            }
            var previous = outputs.Select(x => File.Exists(x.Item1) ? File.ReadAllBytes(x.Item1) : null).ToArray();
            try {
                AssetDatabase.StartAssetEditing();
                foreach (var item in outputs) { if (File.Exists(item.Item1)) File.Replace(item.Item1 + ".staged", item.Item1, null); else File.Move(item.Item1 + ".staged", item.Item1); }
                foreach (var key in settings.keys) key.appliedSymbol = key.symbol;
                settings.fingerprint = Fingerprint(output); settings.appliedAuthoring = Authoring(settings); EditorUtility.SetDirty(settings); AssetDatabase.SaveAssetIfDirty(settings);
            } catch {
                for (var i = 0; i < outputs.Length; i++) { if (previous[i] == null) File.Delete(outputs[i].Item1); else File.WriteAllBytes(outputs[i].Item1, previous[i]); }
                throw;
            } finally { AssetDatabase.StopAssetEditing(); AssetDatabase.Refresh(); }
        }
        internal static void Refactor(DataSettings settings, CodeRename.Plan plan, bool reverse = false) { IssueService.RequireMutation();
            if (!ValidSecurity(settings)) throw new InvalidOperationException("Data security configuration is missing or invalid; Refactor Apply is blocked.");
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
            var slots = new List<(Guid, string, int, Type, Type)>();
            var ids = new HashSet<Guid>(); var symbols = new HashSet<string>(StringComparer.Ordinal); var preserved = new HashSet<Type>();
            var text = new StringBuilder("// <auto-generated/>\n#if ODIN_INSPECTOR_4_1\nnamespace RiseOn.Data.Generated {\n    public static class DataKeys {\n");
            foreach (var key in settings.keys.OrderBy(x => x.guid, StringComparer.Ordinal)) {
                if (!Guid.TryParseExact(key.guid, "N", out var guid) || guid == Guid.Empty || !ids.Add(guid)) throw new InvalidOperationException("Every key needs a unique stable GUID.");
                if (!ValidSymbol(key.symbol) || !symbols.Add(key.symbol) || key.symbol is "DataKeys" or "Register") throw new InvalidOperationException("Every key needs a unique C# identifier: " + key.symbol);
                var type = key.model.Type; ValidateModel(type, preserved);
                if (key.schema < 1) throw new InvalidOperationException("Schema must be positive: " + key.symbol);
                ValidateFactory(key.contract.Type, key.contract.IsMissing, typeof(IDataContract<>).MakeGenericType(type), preserved);
                ValidateFactory(key.legacyImporter.Type, key.legacyImporter.IsMissing, typeof(IDataLegacyImporter<>).MakeGenericType(type), preserved);
                if (key.legacyImporter.Type != null || key.legacyImporter.IsMissing)
                    throw new InvalidOperationException("Whole-save-set catalogs do not support legacy importers.");
                slots.Add((guid, key.symbol, key.schema, type, key.contract.Type));
                var model = TypeName(type);
                text.AppendLine($"        public static readonly global::RiseOn.Data.DataKey<{model}> {key.symbol} = new(new global::System.Guid(\"{key.guid}\"), \"{key.symbol}\", {key.schema}, {Factory(key.contract.Type)}, {Factory(key.legacyImporter.Type)});");
            }
            text.AppendLine("        [global::UnityEngine.RuntimeInitializeOnLoadMethod(global::UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]");
            text.AppendLine("#if UNITY_EDITOR\n        [global::UnityEditor.InitializeOnLoadMethod]\n#endif\n        private static void Register() {");
            foreach (var declaration in ConsumerSlots()) {
                var id = Guid.ParseExact(declaration.Id, "N");
                if (id == Guid.Empty || !ids.Add(id)) throw new InvalidOperationException("Duplicate or invalid consumer Data GUID.");
                ValidateModel(declaration.Model, preserved);
                slots.Add((id, declaration.Symbol, declaration.Schema, declaration.Model, null));
            }
            text.AppendLine($"            global::RiseOn.Data.DataCatalog.DeclareGenerated(\"{DataCatalog.Signature(slots)}\");");
            foreach (var key in settings.keys.OrderBy(x => x.guid, StringComparer.Ordinal)) text.AppendLine($"            global::RiseOn.Data.DataCatalog.RegisterConstructed({key.symbol});");
            text.AppendLine("        }\n    }\n}\n#endif");
            var linker = new XElement("linker", preserved.Where(x => !x.IsArray).Select(x => x.IsGenericType ? x.GetGenericTypeDefinition() : x).Distinct().OrderBy(x => x.Assembly.GetName().Name, StringComparer.Ordinal).ThenBy(x => x.FullName, StringComparer.Ordinal).GroupBy(x => x.Assembly.GetName().Name).Select(group => new XElement("assembly", new XAttribute("fullname", group.Key), group.Select(type => new XElement("type", new XAttribute("fullname", type.FullName), new XAttribute("preserve", "all"))))));
            return (new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(text.ToString().TrimEnd().Replace("\r\n", "\n").Replace("\n", "\r\n"))).ToArray(), Encoding.UTF8.GetBytes(linker.ToString().Replace("\r\n", "\n")));
            static string Factory(Type type) { return type == null ? "null" : "new " + TypeName(type) + "()"; }
        }
        // Explicit Apply and build only. Passive inspector refresh must not run game factories.
        internal static void ValidateDefaults(DataSettings settings) {
            var probe = typeof(DataArtifacts).GetMethod(nameof(ProbeDefault), BindingFlags.NonPublic | BindingFlags.Static);
            foreach (var key in settings.keys)
                Check(key.guid, key.symbol, key.schema, key.model.Type, key.contract.Type);
            foreach (var slot in ConsumerSlots())
                Check(slot.Id, slot.Symbol, slot.Schema, slot.Model, null);
            void Check(string id, string symbol, int schema, Type model, Type contract) {
                try {
                    probe.MakeGenericMethod(model).Invoke(null, new object[] { Guid.ParseExact(id, "N"), symbol, schema, contract });
                } catch (TargetInvocationException) {
                    throw new InvalidOperationException("Invalid Data default for " + symbol +
                        ". Supply a constructible valid model or implement IDataDefaultContract<T> on the configured contract.");
                }
            }
        }
        private static void ProbeDefault<T>(Guid id, string name, int schema, Type contract) where T : class, new() {
            var rules = contract == null ? null : (IDataContract<T>)Activator.CreateInstance(contract);
            var key = new DataKey<T>(id, name, schema, rules);
            var catalog = new SaveSetCatalog();
            key.Bind(catalog, () => new T());
            catalog.Default(key);
        }
        internal static IEnumerable<DataSlotAttribute> ConsumerSlots() { return AppDomain.CurrentDomain.GetAssemblies().SelectMany(assembly => assembly.GetCustomAttributes<DataSlotAttribute>()); }
        internal static bool ValidSymbol(string symbol) {
            if (string.IsNullOrWhiteSpace(symbol) || !(char.IsLetter(symbol[0]) || symbol[0] is '_') || symbol.Skip(1).Any(x => !char.IsLetterOrDigit(x) && x is not '_')) return false;
            return !new HashSet<string>(("__arglist __makeref __reftype __refvalue abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while async await record required file global var dynamic get set init value partial where yield").Split(' ')).Contains(symbol);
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
    [UnityEditor.InitializeOnLoad]
    internal static class DataPlayCheck {
        static DataPlayCheck() { PlayCheck.Register("Data", "Project/RiseOn/Data", () => DataArtifacts.Issues().Where(x => x.blocking).Select(x => x.message)); }
    }
    internal sealed class DataBuildGuard : IPreprocessBuildWithReport {
        public int callbackOrder => 0;
        public void OnPreprocessBuild(BuildReport report) { Validate(DataSettings.Current); }
        internal static void Validate(DataSettings settings) { var issue = DataArtifacts.Issues(settings).FirstOrDefault(x => x.blocking); if (issue != null) throw new BuildFailedException(issue.message); DataArtifacts.ValidateDefaults(settings); }
    }
}