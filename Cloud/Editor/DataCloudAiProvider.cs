﻿using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Cloud.Editor {
    [InitializeOnLoad]
    internal static class DataCloudAiRegistration {
        static DataCloudAiRegistration() {
            var actions = new List<ICoreAction>();
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudAction("data.cloud.settings.create"), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudAction("data.cloud.settings.apply"), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudAction("data.cloud.settings.discard"), actions);
            ProviderRegistry.Register<CloudSetInput>(new DataCloudAction("data.cloud.settings.set"), actions);
            ProviderRegistry.Register<CloudRemoveInput>(new DataCloudAction("data.cloud.settings.remove"), actions);
            ProviderRegistry.Register<CloudEditInput>(new DataCloudAction("data.cloud.settings.edit"), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudExternalAction("data.cloud.google-settings", CloudSettingsProvider.OpenGoogleSetup), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudExternalAction("data.cloud.apple-settings", CloudSettingsProvider.OpenAppleSettings), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudExternalAction("data.cloud.boot-settings", CloudSettingsProvider.OpenBootSettings), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudExternalAction("data.cloud.auth-settings", CloudSettingsProvider.OpenAuthSettings), actions);
            ProviderRegistry.Register(new DataCloudIssueProvider(), actions.ToArray());
        }
    }
    sealed class DataCloudIssueProvider : IIssueProvider {
        public string Id => "data.cloud";
        public string DisplayName => "RiseOn Data Cloud";
        
        public IEnumerable<IssueDescriptor> Collect(IssueCollectContext context) => CloudValidation.Issues(context.Target == BuildTarget.NoTarget ? EditorUserBuildSettings.activeBuildTarget : context.Target);
    }

    [Serializable] sealed class CloudSetInput { public string key; public int budget; public float debounceSeconds; public float maximumWaitSeconds; public bool setBudget; public bool setDebounce; public bool setMaximum; public bool addIfMissing; }
    [Serializable] sealed class CloudRemoveInput { [JsonProperty(Required = Required.Always)] public string key; }
    [Serializable] sealed class CloudEditInput { [JsonProperty(Required = Required.Always)] public string field; [JsonProperty(Required = Required.Always)] public string value; }
    sealed class DataCloudAction : ICoreAction {
        public ActionDescriptor Descriptor { get; }
        public DataCloudAction(string id) { var mutation = id is "data.cloud.settings.create" or "data.cloud.settings.apply" or "data.cloud.settings.discard" or "data.cloud.settings.set" or "data.cloud.settings.remove" or "data.cloud.settings.edit"; Descriptor = new ActionDescriptor { id = id, requiresRequestId = id is "ads.manager.create_own" or "data.cloud.settings.create", description = mutation ? "Apply a typed Data.Cloud settings operation" : "Open the owning Data.Cloud setup step", kind = mutation ? ActionKind.Mutation : ActionKind.ExternalStep, sideEffects = mutation ? "Changes the typed Data.Cloud settings asset or generated binding" : "Requires an external vendor or settings step", undo = mutation }; }
        public ActionPlan Preview(string inputJson) {
            var json = inputJson ?? "{}";
            if (Descriptor.kind == ActionKind.Mutation) ParseAndValidate(json);
            return new() { actionId = Descriptor.id, inputJson = json, revision = Revision.Current(), requiresRecompile = Descriptor.id is "data.cloud.settings.apply" or "data.cloud.settings.create" };
        }
        public ActionResult Apply(ActionPlan plan, string expectedRevision) {
            if (plan.revision != expectedRevision || plan.revision != Revision.Current()) return new ActionResult { status = "stalePlan", errorCode = "stalePlan" };
            if (Descriptor.kind == ActionKind.ExternalStep) return new ActionResult { status = "externalStepRequired", errorCode = "externalStepRequired", message = "Complete this step in the owning Data.Cloud settings or vendor UI." };
            if (Descriptor.id == "data.cloud.settings.create") { if (DataCloudSettings.Current != null) return new ActionResult { status = "noOp" }; CloudSettingsProvider.CreateAsset(); return new ActionResult { status = "applied", changed = true, undo = true }; }
            var settings = DataCloudSettings.Current; if (settings == null) return new ActionResult { status = "notFound", errorCode = "notFound", message = "Data.Cloud settings asset is missing." };
            if (Descriptor.id == "data.cloud.settings.apply") { if (!CloudArtifacts.HasPending(settings) && CloudArtifacts.Validate(settings) == null) return new ActionResult { status = "noOp" }; CloudArtifacts.Apply(settings); return new ActionResult { status = "applied", changed = true, requiresRecompile = true, undo = true }; }
            if (Descriptor.id == "data.cloud.settings.discard") { if (!CloudArtifacts.HasPending(settings)) return new ActionResult { status = "noOp" }; CloudArtifacts.Discard(settings); return new ActionResult { status = "applied", changed = true, undo = true }; }
            if (Descriptor.id == "data.cloud.settings.edit") {
                try { return ApplyEdit(settings, ActionInput.Parse<CloudEditInput>(plan.inputJson), plan.revision, expectedRevision); }
                catch (ArgumentException error) { return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = error.Message }; }
            }
            CloudSetInput input; try { input = Descriptor.id == "data.cloud.settings.remove" ? new CloudSetInput { key = ActionInput.Parse<CloudRemoveInput>(plan.inputJson).key } : ActionInput.Parse<CloudSetInput>(plan.inputJson); } catch (ArgumentException error) { return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = error.Message }; }
            if (Descriptor.id == "data.cloud.settings.set") {
                if (input == null || !input.setBudget && !input.setDebounce && !input.setMaximum) return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = "Set at least one typed Data.Cloud field." };
                if (input.setBudget && input.budget < 1) return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = "budget must be positive." };
                if ((input.setDebounce && (float.IsNaN(input.debounceSeconds) || float.IsInfinity(input.debounceSeconds) || input.debounceSeconds < 0)) || (input.setMaximum && (float.IsNaN(input.maximumWaitSeconds) || float.IsInfinity(input.maximumWaitSeconds) || input.maximumWaitSeconds < 0))) return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = "Delays must be finite and nonnegative." };
                var entry = input.setBudget ? settings.keys.Find(x => x.key == input.key) : null;
                var adding = input.setBudget && entry == null && input.addIfMissing;
                if (adding && !Guid.TryParseExact(input.key, "N", out _)) throw new ArgumentException("key must be a stable GUID.");
                if (input.setBudget && entry == null && !adding) return new ActionResult { status = "notFound", errorCode = "notFound", message = input.key };
                var changed = adding || input.setBudget && entry != null && entry.budget != input.budget || input.setDebounce && settings.debounceSeconds != input.debounceSeconds || input.setMaximum && settings.maximumWaitSeconds != input.maximumWaitSeconds;
                var nextDebounce = input.setDebounce ? input.debounceSeconds : settings.debounceSeconds; var nextMaximum = input.setMaximum ? input.maximumWaitSeconds : settings.maximumWaitSeconds;
                if (nextMaximum < nextDebounce) return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = "maximumWaitSeconds must be at least debounceSeconds." };
                if (!changed) return new ActionResult { status = "noOp", changed = false };
                Undo.RecordObject(settings, "Set Data.Cloud settings"); if (adding) { entry = new CloudSlotSettings { key = input.key }; settings.keys.Add(entry); } if (input.setBudget) entry.budget = input.budget; if (input.setDebounce) settings.debounceSeconds = input.debounceSeconds; if (input.setMaximum) settings.maximumWaitSeconds = input.maximumWaitSeconds; EditorUtility.SetDirty(settings); AssetDatabase.SaveAssetIfDirty(settings); return new ActionResult { status = "applied", changed = true, undo = true };
            }
            if (Descriptor.id == "data.cloud.settings.remove") { if (input == null || string.IsNullOrEmpty(input.key)) return new ActionResult { status = "invalidInput", errorCode = "invalidInput" }; var index = settings.keys.FindIndex(x => x.key == input.key); if (index < 0) return new ActionResult { status = "noOp" }; Undo.RecordObject(settings, "Remove Data.Cloud binding"); settings.keys.RemoveAt(index); EditorUtility.SetDirty(settings); AssetDatabase.SaveAssetIfDirty(settings); return new ActionResult { status = "applied", changed = true, undo = true }; }
            return new ActionResult { status = "invalidInput", errorCode = "invalidInput" };
        }

        void ParseAndValidate(string json) {
            if (Descriptor.id == "data.cloud.settings.edit") { ApplyEditValidation(ActionInput.Parse<CloudEditInput>(json)); return; }
            if (Descriptor.id == "data.cloud.settings.remove") { var remove = ActionInput.Parse<CloudRemoveInput>(json); if (string.IsNullOrWhiteSpace(remove.key) || !Guid.TryParseExact(remove.key, "N", out _)) throw new ArgumentException("key must be a stable GUID."); return; }
            if (Descriptor.id != "data.cloud.settings.set") return;
            var input = ActionInput.Parse<CloudSetInput>(json);
            if (!input.setBudget && !input.setDebounce && !input.setMaximum) throw new ArgumentException("Set at least one typed Data.Cloud field.");
            if (input.setBudget && input.budget < 1) throw new ArgumentException("budget must be positive.");
            if ((input.setDebounce && (float.IsNaN(input.debounceSeconds) || float.IsInfinity(input.debounceSeconds) || input.debounceSeconds < 0)) || (input.setMaximum && (float.IsNaN(input.maximumWaitSeconds) || float.IsInfinity(input.maximumWaitSeconds) || input.maximumWaitSeconds < 0))) throw new ArgumentException("Delays must be finite and nonnegative.");
            if (input.setDebounce && input.setMaximum && input.maximumWaitSeconds < input.debounceSeconds) throw new ArgumentException("maximumWaitSeconds must be at least debounceSeconds.");
        }

        static void ApplyEditValidation(CloudEditInput edit) {
            if (edit == null || string.IsNullOrWhiteSpace(edit.field)) throw new ArgumentException("field is required.");
            if (edit.field is "debounceSeconds" or "maximumWaitSeconds") {
                if (!float.TryParse(edit.value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) || float.IsNaN(value) || float.IsInfinity(value) || value < 0) throw new ArgumentException("Delay must be finite and nonnegative.");
                return;
            }
            if (edit.field is "viewSortingOrder" or "simulationSortingOrder") { if (!int.TryParse(edit.value, out var value) || value < 30000 || value > 32767) throw new ArgumentException("Sorting order must be 30000..32767."); return; }
            if (edit.field == "conflictViewPrefab") return;
            throw new ArgumentException("Unsupported Data.Cloud field.");
        }

        static ActionResult ApplyEdit(DataCloudSettings settings, CloudEditInput edit, string revision, string expectedRevision) {
            try { ApplyEditValidation(edit); }
            catch (ArgumentException error) { return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = error.Message }; }
                if (edit.field is "debounceSeconds" or "maximumWaitSeconds") {
                    if (!float.TryParse(edit.value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)) return new ActionResult { status = "invalidInput", errorCode = "invalidInput" };
                    var json = JsonUtility.ToJson(new CloudSetInput { debounceSeconds = value, maximumWaitSeconds = value, setDebounce = edit.field == "debounceSeconds", setMaximum = edit.field == "maximumWaitSeconds" });
                    var copy = new ActionPlan { actionId = "data.cloud.settings.set", inputJson = json, revision = revision }; return new DataCloudAction("data.cloud.settings.set").Apply(copy, expectedRevision);
                }
                if (edit.field is "viewSortingOrder" or "simulationSortingOrder") {
                    if (!int.TryParse(edit.value, out var value) || value < 30000 || value > 32767) return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = "Sorting order must be 30000..32767." };
                    if ((edit.field == "viewSortingOrder" ? settings.viewSortingOrder : settings.simulationSortingOrder) == value) return new ActionResult { status = "noOp" };
                    Undo.RecordObject(settings, "Set Data.Cloud sorting order"); if (edit.field == "viewSortingOrder") settings.viewSortingOrder = value; else settings.simulationSortingOrder = value; EditorUtility.SetDirty(settings); AssetDatabase.SaveAssetIfDirty(settings); return new ActionResult { status = "applied", changed = true, undo = true };
                }
                if (edit.field == "conflictViewPrefab") {
                    var path = (edit.value ?? string.Empty).Replace('\\', '/'); var prefab = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path); if (!string.IsNullOrEmpty(path) && prefab == null) return new ActionResult { status = "notFound", errorCode = "notFound", message = path };
                    if (settings.conflictViewPrefab == prefab) return new ActionResult { status = "noOp", changed = false }; Undo.RecordObject(settings, "Set Data.Cloud conflict view"); settings.conflictViewPrefab = prefab; EditorUtility.SetDirty(settings); AssetDatabase.SaveAssetIfDirty(settings); return new ActionResult { status = "applied", changed = true, undo = true };
                }
                return new ActionResult { status = "invalidInput", errorCode = "invalidInput", message = "Unsupported Data.Cloud field." };
        }
    }

    sealed class DataCloudExternalAction : ICoreAction {
        readonly Action open;
        public ActionDescriptor Descriptor { get; }
        public DataCloudExternalAction(string id, Action open) { this.open = open; Descriptor = new ActionDescriptor { id = id, description = "Open the owning Data.Cloud setup page", kind = ActionKind.ExternalStep, headless = false, sideEffects = "Opens an editor or vendor settings page" }; }
        public ActionPlan Preview(string inputJson) => new() { actionId = Descriptor.id, inputJson = inputJson ?? "{}", revision = Revision.Current() };
        public ActionResult Apply(ActionPlan plan, string expectedRevision) { if (plan.revision != expectedRevision || plan.revision != Revision.Current()) return new ActionResult { status = "stalePlan", errorCode = "stalePlan" }; open?.Invoke(); return new ActionResult { status = "applied", changed = false }; }
    }
}