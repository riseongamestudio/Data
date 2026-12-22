using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Editor {
    [InitializeOnLoad]
    internal static class DataAiRegistration {
        static DataAiRegistration() {
            var actions = new List<ICoreAction>();
            ProviderRegistry.Register<DataSecurityInput>(new DataSecurityAction(DataSecurityAction.Configure), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataSecurityAction(DataSecurityAction.Fill), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCreateAction(), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataApplyAction(), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataNamedAction("data.settings.ensure"), actions);
            ProviderRegistry.Register<DataKeyInput>(new DataNamedAction("data.keys.set"), actions);
            ProviderRegistry.Register<DataRowInput>(new DataNamedAction("data.keys.add"), actions);
            ProviderRegistry.Register<DataRowInput>(new DataNamedAction("data.keys.update"), actions);
            ProviderRegistry.Register<DataRemoveInput>(new DataNamedAction("data.keys.remove"), actions);
            ProviderRegistry.Register<DataMoveInput>(new DataNamedAction("data.keys.move"), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataNamedAction("data.renames.undo"), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataNamedAction("data.catalog.preview"), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataNamedAction("data.catalog.discard"), actions);
            ProviderRegistry.Register<DataRenameInput>(new DataNamedAction("data.renames.preview"), actions);
            ProviderRegistry.Register<DataRenameInput>(new DataNamedAction("data.renames.apply"), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataNamedAction("data.catalog.apply"), actions);
            ProviderRegistry.Register(new DataIssueProvider(), actions.ToArray());
        }
    }

    sealed class DataIssueProvider : IIssueProvider {
        public string Id => "data";
        public string DisplayName => "RiseOn Data";
        
        public IEnumerable<IssueDescriptor> Collect(IssueCollectContext context) => DataArtifacts.Issues();
    }

    sealed class DataCreateAction : ICoreAction {
        public ActionDescriptor Descriptor { get; } = new() { id = "data.settings.create", description = "Create the Data settings asset with its game ID, key ID, key and save size limit", requiresRequestId = true, kind = ActionKind.Mutation, sideEffects = "Creates one Data settings asset", undo = true };
        public ActionPlan Preview(string inputJson) => new() { actionId = Descriptor.id, inputJson = inputJson ?? "{}", revision = Revision.Current(), changes = DataSettings.Current != null ? new() : new() { new FileChange(DataSettings.AssetPath, "", "", "create") } };
        public ActionResult Apply(ActionPlan plan, string expectedRevision) {
            if (plan.revision != expectedRevision) return new ActionResult { status = "stalePlan", errorCode = "stalePlan" };
            if (DataSettings.Current != null) return new ActionResult { status = "noOp", changed = false };
            DataSettingsProvider.CreateAsset();
            return new ActionResult { status = "applied", changed = true, undo = true };
        }
    }

    sealed class DataApplyAction : ICoreAction {
        public ActionDescriptor Descriptor { get; } = new() { id = "data.settings.apply", description = "Apply Data keys and preservation artifacts", kind = ActionKind.Mutation, sideEffects = "Writes generated DataKeys.g.cs and link.xml", requiresRecompile = true, undo = true };
        public ActionPlan Preview(string inputJson) { var plan = new DataNamedAction("data.catalog.apply").Preview(inputJson); plan.actionId = Descriptor.id; return plan; }
        public ActionResult Apply(ActionPlan plan, string expectedRevision) => DataNamedAction.ApplyShared("data.catalog.apply", plan, expectedRevision);
    }

    [Serializable] sealed class DataRowInput {
        [JsonProperty(Required = Required.Always)] public string key; [JsonProperty(Required = Required.Always)] public string symbol; public string model; public int schema = 1; public string contract;
        internal static DataRowInput From(DataSlotSettings row) => new() { key = row.guid, symbol = row.symbol, model = row.model.Type?.AssemblyQualifiedName, schema = row.schema, contract = row.contract.Type?.AssemblyQualifiedName };
    }
    [Serializable] sealed class DataKeyInput { [JsonProperty(Required = Required.Always)] public string key; [JsonProperty(Required = Required.Always)] public string symbol; [JsonProperty(Required = Required.Always)] public int schema; }
    [Serializable] sealed class DataRemoveInput { [JsonProperty(Required = Required.Always)] public string key; }
    [Serializable] sealed class DataMoveInput { [JsonProperty(Required = Required.Always)] public string key; [JsonProperty(Required = Required.Always)] public int index; }
    [Serializable] internal sealed class DataRenameInput { public string from; public string to; public DataRenamePair[] items; }
    [Serializable] internal sealed class DataRenamePair { [JsonProperty(Required = Required.Always)] public string from; [JsonProperty(Required = Required.Always)] public string to; }

    sealed class DataNamedAction : ICoreAction {
        public ActionDescriptor Descriptor { get; }
        public DataNamedAction(string id) {
            var mutation = id is "data.keys.add" or "data.keys.update" or "data.keys.remove" or "data.keys.move" or "data.renames.undo" or "data.settings.ensure" or "data.keys.set" or "data.catalog.discard" or "data.renames.apply" or "data.catalog.apply";
            Descriptor = new ActionDescriptor { id = id, requiresRequestId = id is "data.keys.add" or "data.settings.ensure", description = id is "data.catalog.preview" or "data.renames.preview" ? "Preview typed Data changes" : "Apply a typed Data catalog operation", kind = mutation ? ActionKind.Mutation : ActionKind.Edit, sideEffects = "Changes the Data catalog or generated preservation files", undo = mutation, requiresRecompile = id is "data.renames.apply" or "data.catalog.apply" };
        }
        public ActionPlan Preview(string inputJson) {
            if (Descriptor.id == "data.keys.set") ActionInput.Parse<DataKeyInput>(inputJson);
            else if (Descriptor.id is "data.keys.add" or "data.keys.update") ActionInput.Parse<DataRowInput>(inputJson);
            else if (Descriptor.id == "data.keys.remove") ActionInput.Parse<DataRemoveInput>(inputJson);
            else if (Descriptor.id == "data.keys.move") ActionInput.Parse<DataMoveInput>(inputJson);
            var plan = new ActionPlan { actionId = Descriptor.id, inputJson = inputJson ?? "{}", revision = Revision.Current(), requiresRecompile = Descriptor.requiresRecompile };
            if (Descriptor.id is "data.renames.preview" or "data.renames.apply") ParseRename(inputJson);
            var settings = DataSettings.Current;
            if (settings == null) { plan.warnings = new[] { "Create Data settings before previewing catalog changes." }; return plan; }
            try {
                if (Descriptor.id is "data.catalog.preview" or "data.catalog.apply" or "data.settings.apply") plan.changes = ArtifactChanges(settings);
                else if (Descriptor.id == "data.renames.preview") plan.changes = RenameChanges(inputJson);
            } catch (Exception error) { plan.warnings = new[] { error.Message }; }
            return plan;
        }
        public ActionResult Apply(ActionPlan plan, string expectedRevision) => ApplyShared(Descriptor.id, plan, expectedRevision);

        internal static ActionResult ApplyShared(string id, ActionPlan plan, string expectedRevision) {
            if (plan == null || plan.revision != expectedRevision || plan.revision != Revision.Current()) return new ActionResult { status = "stalePlan", errorCode = "stalePlan" };
            if (id == "data.settings.ensure") {
                if (DataSettings.Current != null) return new ActionResult { status = "noOp", changed = false };
                DataSettingsProvider.CreateAsset(); return new ActionResult { status = "applied", changed = true, undo = true };
            }
            var settings = DataSettings.Current;
            if (settings == null) return new ActionResult { status = "notFound", errorCode = "notFound", message = "Data settings asset is missing." };
            if (id == "data.keys.set") return SetKey(settings, plan.inputJson);
            if (id is "data.keys.add" or "data.keys.update" or "data.keys.remove") return EditRow(settings, id, plan.inputJson);
            if (id == "data.keys.move") return MoveKey(settings, plan.inputJson);
            if (id == "data.renames.undo") {
                var pairs = settings.keys.Where(key => !string.IsNullOrEmpty(key.previousSymbol) && key.previousSymbol != key.appliedSymbol).Select(key => (key.appliedSymbol, key.previousSymbol)).ToArray();
                if (pairs.Length == 0) return new ActionResult { status = "noOp" };
                DataArtifacts.Refactor(settings, CodeRename.Preview(KeysType(), pairs), true); return new ActionResult { status = "applied", changed = true, requiresRecompile = true };
            }
            if (id == "data.catalog.preview") return new ActionResult { status = "previewed", changed = false, changes = plan.changes };
            if (id == "data.catalog.discard") { if (!DataArtifacts.HasPending(settings)) return new ActionResult { status = "noOp", changed = false }; DataArtifacts.Discard(settings); return new ActionResult { status = "applied", changed = true, undo = true }; }
            if (id == "data.catalog.apply") {
                var changes = ArtifactChanges(settings);
                var before = DataArtifacts.HasPending(settings) || changes.Any(change => change.beforeHash != change.afterHash);
                DataArtifacts.Apply(settings);
                return new ActionResult { status = before ? "applied" : "noOp", changed = before, changes = changes, requiresRecompile = before, undo = before };
            }
            if (id == "data.renames.preview") return new ActionResult { status = "previewed", changed = false, changes = plan.changes };
            if (id == "data.renames.apply") {
                var input = ParseRename(plan.inputJson);
                var pairs = input.Select(x => (x.from, x.to)).ToArray();
                var expected = settings.keys.Where(x => !string.IsNullOrEmpty(x.appliedSymbol) && x.appliedSymbol != x.symbol).Select(x => (x.appliedSymbol, x.symbol)).ToArray();
                if (!pairs.OrderBy(pair => pair.from, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(pair => pair.appliedSymbol, StringComparer.Ordinal))) return new ActionResult { status = "stalePlan", errorCode = "stalePlan", message = "Rename pairs do not match the current pending catalog edits." };
                var renamePlan = CodeRename.Preview(KeysType(), pairs); var changes = RenameChanges(plan.inputJson); DataArtifacts.Refactor(settings, renamePlan);
                return new ActionResult { status = "applied", changed = true, changes = changes, requiresRecompile = true, undo = false };
            }
            return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = "Unsupported Data action input." };
        }

        static ActionResult EditRow(DataSettings settings, string id, string json) {
            var input = id == "data.keys.remove" ? new DataRowInput { key = ActionInput.Parse<DataRemoveInput>(json).key } : ActionInput.Parse<DataRowInput>(json);
            if (input == null || !Guid.TryParseExact(input.key, "N", out _)) throw new ArgumentException("A stable key GUID is required.");
            var row = settings.keys.FirstOrDefault(value => value.guid == input.key);
            if (id == "data.keys.remove") {
                if (row == null) return new ActionResult { status = "noOp" };
                if (!string.IsNullOrEmpty(row.appliedSymbol)) {
                    var usages = CodeRename.Preview(KeysType(), new[] { (row.appliedSymbol, "RemovedDataSlot_" + row.guid) });
                    if (usages.Paths.Any(path => Path.GetFullPath(path) != Path.GetFullPath(DataArtifacts.SourcePath))) return new ActionResult { status = "needsInput", errorCode = "needsInput", message = "Remove source usages before removing this key." };
                }
                Undo.RecordObject(settings, "Remove Data key"); settings.keys.Remove(row);
            } else {
                if (!DataArtifacts.ValidSymbol(input.symbol) || input.schema < 1) throw new ArgumentException("Use a C# identifier and positive schema.");
                if (row == null && id != "data.keys.add") return new ActionResult { status = "notFound", errorCode = "notFound" };
                var model = Resolve(input.model); var contract = Resolve(input.contract);
                if (row != null && JsonUtility.ToJson(DataRowInput.From(row)) == JsonUtility.ToJson(input)) return new ActionResult { status = "noOp" };
                if (id == "data.keys.add" && row != null) throw new ArgumentException("Key already exists with different authoring.");
                Undo.RecordObject(settings, "Edit Data key"); if (row == null) { row = new DataSlotSettings { guid = input.key }; settings.keys.Add(row); }
                row.symbol = input.symbol; row.schema = input.schema; row.model = new RiseOn.Serialization.SerType(model); row.contract = new RiseOn.Serialization.SerType(contract);
            }
            EditorUtility.SetDirty(settings); AssetDatabase.SaveAssetIfDirty(settings); return new ActionResult { status = "applied", changed = true, undo = true };
            static Type Resolve(string name) => string.IsNullOrEmpty(name) ? null : Type.GetType(name, true);
        }

        internal static ActionResult MoveKey(DataSettings settings, string json) {
            var input = ActionInput.Parse<DataMoveInput>(json);
            int from = settings.keys.FindIndex(value => value.guid == input.key);
            if (from < 0) return new ActionResult { status = "notFound", errorCode = "notFound", message = input.key };
            if (input.index < 0 || input.index >= settings.keys.Count) return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = "index must be from 0 to " + (settings.keys.Count - 1) + "." };
            if (input.index == from) return new ActionResult { status = "noOp" };
            Undo.RecordObject(settings, "Reorder Data keys");
            var row = settings.keys[from];
            settings.keys.RemoveAt(from);
            settings.keys.Insert(input.index, row);
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            return new ActionResult { status = "applied", changed = true, undo = true };
        }

        static ActionResult SetKey(DataSettings settings, string json) {
            DataKeyInput input; try { input = ActionInput.Parse<DataKeyInput>(json); } catch (ArgumentException error) { return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = error.Message }; }
            if (input == null || !Guid.TryParseExact(input.key, "N", out _) || string.IsNullOrWhiteSpace(input.symbol) || input.schema < 1) return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = "key must be a stable GUID, symbol a C# identifier, and schema positive." };
            var key = settings.keys.FirstOrDefault(x => string.Equals(x.guid, input.key, StringComparison.OrdinalIgnoreCase));
            if (key == null) return new ActionResult { status = "notFound", errorCode = "notFound", message = input.key };
            if (key.symbol == input.symbol && key.schema == input.schema) return new ActionResult { status = "noOp", changed = false };
            var snapshot = EditorJsonUtility.ToJson(settings); Undo.RecordObject(settings, "Set Data key"); key.symbol = input.symbol; key.schema = input.schema;
            try { DataArtifacts.Generate(settings); } catch (Exception error) { EditorJsonUtility.FromJsonOverwrite(snapshot, settings); return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = error.Message }; }
            EditorUtility.SetDirty(settings); AssetDatabase.SaveAssetIfDirty(settings); return new ActionResult { status = "applied", changed = true, undo = true };
        }

        internal static DataRenameInput[] ParseRename(string json) {
            var input = ActionInput.Parse<DataRenameInput>(json);
            // Unity's UI serializer emits empty defaults; JSON callers can omit them.
            // Select the operation by nonempty content, not by member presence.
            var single = !string.IsNullOrEmpty(input.from) || !string.IsNullOrEmpty(input.to);
            var batch = input.items is { Length: > 0 };
            ActionInput.Require(single != batch, "Provide either from/to or nonempty items, exclusively.");
            var pairs = single ? new[] { input } : input.items.Select(pair => pair == null ? null : new DataRenameInput { from = pair.from, to = pair.to }).ToArray();
            ActionInput.Require(pairs.Length > 0 && pairs.All(pair => pair != null && DataArtifacts.ValidSymbol(pair.from) && DataArtifacts.ValidSymbol(pair.to) && pair.from != pair.to), "Provide nonempty rename pairs with distinct valid C# symbols.");
            ActionInput.Require(pairs.Select(pair => pair.from).Distinct(StringComparer.Ordinal).Count() == pairs.Length && pairs.Select(pair => pair.to).Distinct(StringComparer.Ordinal).Count() == pairs.Length, "Rename sources and destinations must each be unique.");
            return pairs;
        }

        static List<FileChange> ArtifactChanges(DataSettings settings) {
            var output = DataArtifacts.Generate(settings); return new[] { Change(DataArtifacts.SourcePath, output.source), Change(DataArtifacts.LinkPath, output.link) }.ToList();
        }
        static List<FileChange> RenameChanges(string json) {
            var input = ParseRename(json) ?? throw new InvalidOperationException("Provide valid from/to rename pairs."); var plan = CodeRename.Preview(KeysType(), input.Select(x => (x.from, x.to)).ToArray()); return plan.Paths.Select(path => new FileChange(path, Hash(File.ReadAllBytes(path)), "", "rewrite")).ToList();
        }
        static FileChange Change(string path, byte[] after) => new(path, File.Exists(path) ? Hash(File.ReadAllBytes(path)) : "", Hash(after), "write");
        static string Hash(byte[] bytes) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        static Type KeysType() => AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("RiseOn.Data.Generated.DataKeys")).FirstOrDefault(x => x != null) ?? throw new InvalidOperationException("Apply the initial catalog before renaming its usages.");
    }
}