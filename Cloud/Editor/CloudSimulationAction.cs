using System;
using System.IO;
using Newtonsoft.Json;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Cloud.Editor {
    [Serializable] internal sealed class CloudScenarioInput {
        [JsonProperty(Required = Required.Always)] public CloudScenario scenario;
    }

    [InitializeOnLoad] internal static class CloudSimulationActions {
        static CloudSimulationActions() {
            ProviderRegistry.Register<CloudScenarioInput>(new CloudSimulationAction("scenario"));
            foreach (var name in new[] { "newer", "conflict", "clear" }) ProviderRegistry.Register<EmptyActionInput>(new CloudSimulationAction(name));
            Revision.RegisterContext("data.cloud.simulation", () => JsonUtility.ToJson(CloudSimulationSettings.instance) + Application.isPlaying);
        }
    }

    internal sealed class CloudSimulationAction : ICoreAction {
        private readonly string operation;
        public ActionDescriptor Descriptor { get; }
        internal CloudSimulationAction(string operation) {
            this.operation = operation;
            Descriptor = new ActionDescriptor {
                id = "data.cloud.simulation." + operation, kind = ActionKind.Mutation,
                description = operation switch {
                    "scenario" => "Choose how the simulated cloud answers",
                    "newer" => "In Play mode, put newer progress from another device in the simulated cloud",
                    "conflict" => "In Play mode, make another device save at the same time, leaving a conflict",
                    _ => "Outside Play mode, delete every save in the simulated cloud"
                },
                sideEffects = "Changes only the Editor cloud simulation"
            };
        }
        public ActionPlan Preview(string inputJson) {
            if (operation == "scenario") ActionInput.Parse<CloudScenarioInput>(inputJson);
            else ActionInput.Parse<EmptyActionInput>(inputJson);
            return new ActionPlan { actionId = Descriptor.id, inputJson = inputJson ?? "{}", revision = Revision.Current() };
        }
        public ActionResult Apply(ActionPlan plan, string expectedRevision) {
            if (plan == null || plan.actionId != Descriptor.id || plan.revision != expectedRevision || plan.revision != Revision.Current())
                return new ActionResult { status = "stalePlan", errorCode = "stalePlan" };
            if (operation == "scenario") {
                var picked = ActionInput.Parse<CloudScenarioInput>(plan.inputJson).scenario;
                var fixture = CloudSimulationSettings.instance;
                if (fixture.scenario == picked) return new ActionResult { status = "noOp" };
                fixture.scenario = picked;
                fixture.Store();
                DataCloudSdk.sync?.CheckSoon();
            } else if (operation == "clear") {
                if (Application.isPlaying) return NeedsInput("Stop Play mode first.");
                if (!Directory.Exists(SimulatedCloud.DefaultFolder)) return new ActionResult { status = "noOp" };
                CloudSimulation.Clear();
            } else {
                try { CloudSimulation.PutFromOtherDevice(operation == "conflict"); }
                catch (InvalidOperationException error) { return NeedsInput(error.Message); }
            }
            return new ActionResult { status = "applied", changed = true };
            static ActionResult NeedsInput(string message) => new() { status = "needsInput", errorCode = "needsInput", message = message };
        }
    }
}