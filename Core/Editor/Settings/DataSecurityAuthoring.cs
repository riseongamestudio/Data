using System;
using Newtonsoft.Json;
using RiseOn.Core.Editor;
using UnityEditor;

namespace RiseOn.Data.Editor {
    [Serializable] internal sealed class DataSecurityInput {
        [JsonProperty(Required = Required.Always)] public bool bindToDevice;
        [JsonProperty(Required = Required.Always)] public int saveBudget;
    }

    internal sealed class DataSecurityAction : ICoreAction {
        internal const string Configure = "data.security.configure";
        internal const string Fill = "data.security.fill";
        private readonly Func<DataSettings> current;
        private readonly Func<string> revision;
        public ActionDescriptor Descriptor { get; }
        internal DataSecurityAction(string id, Func<DataSettings> current = null, Func<string> revision = null) {
            if (id != Configure && id != Fill) throw new ArgumentException("Unsupported Data security action.");
            this.current = current ?? (() => DataSettings.Current);
            this.revision = revision ?? Revision.Current;
            Descriptor = new ActionDescriptor {
                id = id, kind = ActionKind.Mutation,
                description = id == Configure ? "Configure device binding and the save size limit" : "Create the missing security values (game ID, key ID, key, save size limit); existing values are kept",
                sideEffects = "Edits the Data settings asset; does not generate catalog files",
                undo = true
            };
        }
        // The key itself never leaves the asset.
        internal static string Review(DataSettings settings) => JsonConvert.SerializeObject(new {
            gameId = settings.gameId, keyId = settings.keyId, bindToDevice = settings.bindToDevice,
            saveBudget = settings.saveBudget, rootConfigured = !string.IsNullOrEmpty(settings.rootMaterialHex),
            profileValid = DataSecurityPolicy.Valid(settings.gameId, settings.keyId, settings.rootMaterialHex, settings.saveBudget)
        });
        public ActionPlan Preview(string inputJson) {
            if (Descriptor.id == Configure) ValidateInput(inputJson);
            else ActionInput.Parse<EmptyActionInput>(inputJson);
            var settings = current();
            var plan = new ActionPlan { actionId = Descriptor.id, inputJson = inputJson ?? "{}", revision = revision() };
            if (settings == null) { plan.warnings = new[] { "Create Data settings first." }; return plan; }
            plan.preparationJson = Review(settings);
            if (Descriptor.id == Configure) plan.warnings = new[] { "Binding changes can make existing local saves unreadable. The size limit applies to the whole encrypted save, including its overhead; lowering it can reject saves. Review before Apply." };
            return plan;
        }
        private static DataSecurityInput ValidateInput(string json) {
            var input = ActionInput.Parse<DataSecurityInput>(json);
            if (input.saveBudget < DataSecurityPolicy.MinimumBudget)
                throw new ArgumentException("The save size limit must be at least 123 bytes.");
            return input;
        }
        public ActionResult Apply(ActionPlan plan, string expectedRevision) {
            var settings = current();
            if (plan == null || plan.actionId != Descriptor.id || plan.revision != expectedRevision ||
                plan.revision != revision() || settings == null || plan.preparationJson != Review(settings))
                return new ActionResult { status = "stalePlan", errorCode = "stalePlan" };
            if (Descriptor.id == Configure) {
                var input = ValidateInput(plan.inputJson);
                if (settings.bindToDevice == input.bindToDevice && settings.saveBudget == input.saveBudget) return new ActionResult { status = "noOp" };
                IssueService.RequireMutation();
                Undo.RecordObject(settings, "Configure Data security");
                settings.bindToDevice = input.bindToDevice;
                settings.saveBudget = input.saveBudget;
            } else {
                ActionInput.Parse<EmptyActionInput>(plan.inputJson);
                if (!DataSecurityPolicy.Missing(settings)) return new ActionResult { status = "noOp" };
                IssueService.RequireMutation();
                Undo.RecordObject(settings, "Fill Data security values");
                DataSecurityPolicy.Fill(settings);
            }
            EditorUtility.SetDirty(settings);
            DeferredSave.Request(settings);
            return new ActionResult { status = "applied", changed = true, undo = true };
        }
    }
}