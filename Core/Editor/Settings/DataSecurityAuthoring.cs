﻿using System;
using System.Text;
using Newtonsoft.Json;
using RiseOn.Core.Editor;
using UnityEditor;

namespace RiseOn.Data.Editor {
    [Serializable] internal sealed class DataSecurityInput {
        [JsonProperty(Required = Required.Always)] public bool bindToDevice;
        [JsonProperty(Required = Required.Always)] public int saveBudget;
    }

    /// <summary>Register an approved Editor-only acquisition callback. Discovery, validation
    /// and Preview never call it. Apply consumes and clears the returned 32-byte buffer.
    /// Root material is never accepted through AI/CLI input or returned in an action plan.</summary>
    public static class DataSecurityProvisioning {
        private static Func<byte[]> acquire;
        private static long epoch;
        internal static long Epoch => epoch;
        internal static bool Available => acquire != null;
        public static IDisposable Register(Func<byte[]> acquireRoot) {
            if (acquireRoot == null) throw new ArgumentNullException(nameof(acquireRoot));
            if (acquire != null) throw new InvalidOperationException("A Data provisioning source is already registered.");
            acquire = acquireRoot;
            epoch++;
            return new Registration(acquireRoot);
        }
        private sealed class Registration : IDisposable {
            private Func<byte[]> source;
            internal Registration(Func<byte[]> source) { this.source = source; }
            public void Dispose() {
                if (source == null) return;
                if (ReferenceEquals(acquire, source)) { acquire = null; epoch++; }
                source = null;
            }
        }
        internal static string Acquire() {
            byte[] bytes = null;
            try {
                if (acquire == null) throw new InvalidOperationException();
                bytes = acquire();
                if (bytes == null || bytes.Length != 32) throw new InvalidOperationException();
                var text = new StringBuilder(64);
                foreach (var value in bytes) text.Append(value.ToString("x2"));
                return text.ToString();
            } catch {
                // A callback exception can contain sensitive content. Do not propagate it.
                throw new InvalidOperationException("Data provisioning failed. No material was applied; check the approved provisioning source.");
            } finally { if (bytes != null) Array.Clear(bytes, 0, bytes.Length); }
        }
    }

    internal sealed class DataSecurityAction : ICoreAction {
        internal const string Configure = "data.security.configure";
        internal const string Provision = "data.security.provision";
        internal const string Status = "data.security.status";
        private readonly Func<DataSettings> current;
        private readonly Func<string> revision;
        public ActionDescriptor Descriptor { get; }
        internal DataSecurityAction(string id, Func<DataSettings> current = null, Func<string> revision = null) {
            if (id != Configure && id != Provision && id != Status) throw new ArgumentException("Unsupported Data security action.");
            this.current = current ?? (() => DataSettings.Current);
            this.revision = revision ?? Revision.Current;
            Descriptor = new ActionDescriptor {
                id = id, kind = id == Status ? ActionKind.Edit : ActionKind.Mutation,
                description = id == Configure ? "Configure device binding and the whole-save-set envelope budget" : id == Provision ? "Import root material once from the registered approved Editor source" : "Review the nonsecret Data security profile",
                sideEffects = id == Status ? "None" : "Edits the Data settings asset; does not generate catalog files",
                undo = id != Status, requiresRequestId = id == Provision
            };
        }
        internal static string Review(DataSettings settings) => JsonConvert.SerializeObject(new {
            gameId = settings.gameId, keyId = settings.keyId, bindToDevice = settings.bindToDevice,
            saveBudget = settings.saveBudget, rootConfigured = !string.IsNullOrEmpty(settings.rootMaterialHex),
            profileValid = DataSecurityPolicy.Valid(settings.gameId, settings.keyId, settings.rootMaterialHex, settings.saveBudget),
            provisioningAvailable = DataSecurityProvisioning.Available, provisioningEpoch = DataSecurityProvisioning.Epoch
        });
        public ActionPlan Preview(string inputJson) {
            if (Descriptor.id == Configure) ValidateInput(inputJson);
            else ActionInput.Parse<EmptyActionInput>(inputJson);
            var settings = current();
            var plan = new ActionPlan { actionId = Descriptor.id, inputJson = inputJson ?? "{}", revision = revision() };
            if (settings == null) { plan.warnings = new[] { "Create Data settings first." }; return plan; }
            plan.preparationJson = Review(settings);
            plan.warnings = Descriptor.id == Configure
                ? new[] { "Binding changes can make existing local saves unreadable. Budget applies to the entire encoded envelope, including metadata and authentication overhead; lowering it can reject saves. Review before Apply." }
                : Descriptor.id == Provision
                    ? new[] { "Apply acquires root material from the registered approved source once. IDs and budget must be configured first. Existing material is never replaced; provisioning does not apply the catalog." }
                    : Array.Empty<string>();
            return plan;
        }
        private static DataSecurityInput ValidateInput(string json) {
            var input = ActionInput.Parse<DataSecurityInput>(json);
            if (input.saveBudget < DataSecurityPolicy.MinimumBudget)
                throw new ArgumentException("The whole-set envelope budget must be at least 123 bytes.");
            return input;
        }
        public ActionResult Apply(ActionPlan plan, string expectedRevision) {
            var settings = current();
            if (plan == null || plan.actionId != Descriptor.id || plan.revision != expectedRevision ||
                plan.revision != revision() || settings == null || plan.preparationJson != Review(settings))
                return Result("stalePlan");
            if (Descriptor.id == Status) { ActionInput.Parse<EmptyActionInput>(plan.inputJson); return Result("previewed"); }
            if (Descriptor.id == Configure) {
                var input = ValidateInput(plan.inputJson);
                if (settings.bindToDevice == input.bindToDevice && settings.saveBudget == input.saveBudget) return Result("noOp");
                IssueService.RequireMutation();
                Undo.RecordObject(settings, "Configure Data security profile");
                settings.bindToDevice = input.bindToDevice;
                settings.saveBudget = input.saveBudget;
            } else {
                ActionInput.Parse<EmptyActionInput>(plan.inputJson);
                if (!string.IsNullOrEmpty(settings.rootMaterialHex)) return Result("alreadyProvisioned");
                if (!DataSecurityPolicy.ValidIds(settings.gameId, settings.keyId) || settings.saveBudget < DataSecurityPolicy.MinimumBudget)
                    return Result("invalidInput");
                if (!DataSecurityProvisioning.Available) return Result("externalStepRequired");
                IssueService.RequireMutation();
                string material;
                try { material = DataSecurityProvisioning.Acquire(); }
                catch { return Result("provisioningFailed"); }
                // A trusted acquisition callback can trigger Editor work. Recheck before mutation.
                if (plan.revision != revision() || plan.preparationJson != Review(settings) || settings != current()) return Result("stalePlan");
                Undo.RecordObject(settings, "Provision Data security material");
                settings.rootMaterialHex = material;
            }
            EditorUtility.SetDirty(settings);
            DeferredSave.Request(settings);
            return new ActionResult { status = "applied", changed = true, undo = true };
        }
        private static ActionResult Result(string code) => new() {
            status = code, errorCode = code is "noOp" or "previewed" ? null : code,
            message = code == "provisioningFailed" ? "Data provisioning failed; no material was applied." : null
        };
    }
}