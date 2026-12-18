﻿using System;
using System.Threading.Tasks;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Cloud.Editor {
    [Serializable] internal sealed class CloudSimulationInput { public string key; public string scenario; }
    [InitializeOnLoad] internal static class CloudSimulationActions {
        static CloudSimulationActions() {
            foreach (var name in new[] { "scenario", "seed", "identity", "sync", "reset" }) ProviderRegistry.Register<CloudSimulationInput>(new CloudSimulationAction(name));
            Revision.RegisterContext("data.cloud.simulation", () => JsonUtility.ToJson(CloudSimulationSettings.instance) + Application.isPlaying + ":" + RiseOn.Auth.AuthSdk.State.Status + ":" + CloudSimulation.current?.Revision + ":" + DataCloudSdk.ObservationStamp);
        }
    }
    internal sealed class CloudSimulationAction : IAsyncCoreAction {
        readonly string operation;
        public ActionDescriptor Descriptor { get; }
        internal CloudSimulationAction(string operation) {
            this.operation = operation;
            Descriptor = new ActionDescriptor { id = "data.cloud.simulation." + operation, description = "Apply cloud simulation " + operation, kind = ActionKind.Mutation, asynchronous = operation != "scenario", sideEffects = "Changes only Editor simulation state" };
        }
        public ActionPlan Preview(string inputJson) {
            var input = ActionInput.Parse<CloudSimulationInput>(inputJson);
            if (operation == "seed" && (!Guid.TryParseExact(input.key, "N", out var set) || set != Guid.Empty)) throw new ArgumentException("Whole-save-set simulation requires the empty GUID.");
            if (operation == "scenario" && (!Enum.TryParse<CloudScenario>(input.scenario, out var value) || !Enum.IsDefined(typeof(CloudScenario), value))) throw new ArgumentException("Choose a known network outcome.");
            return new ActionPlan { actionId = Descriptor.id, inputJson = inputJson, revision = Revision.Current() };
        }
        public ActionResult Apply(ActionPlan plan, string expectedRevision) {
            if (operation != "scenario") return new ActionResult { status = "unsupportedMode", errorCode = "unsupportedMode", message = "Use asynchronous apply." };
            if (plan.revision != expectedRevision || plan.revision != Revision.Current()) return new ActionResult { status = "stalePlan", errorCode = "stalePlan" };
            var input = ActionInput.Parse<CloudSimulationInput>(plan.inputJson);
            if (!Enum.TryParse<CloudScenario>(input.scenario, out var scenario) || !Enum.IsDefined(typeof(CloudScenario), scenario)) throw new ArgumentException("Unknown network outcome.");
            var fixture = CloudSimulationSettings.instance;
            if (fixture.scenario == scenario) return new ActionResult { status = "noOp" };
            Undo.RecordObject(fixture, "Set cloud simulation outcome"); fixture.scenario = scenario; fixture.Store(); CloudSimulation.current?.NotifyReconnect(); return new ActionResult { status = "applied", changed = true };
        }
        public async Task<ActionResult> ApplyAsync(ActionPlan plan, string expectedRevision) {
            if (plan.revision != expectedRevision || plan.revision != Revision.Current()) return new ActionResult { status = "stalePlan", errorCode = "stalePlan" };
            if (operation == "scenario") return Apply(plan, expectedRevision);
            if (operation == "reset") { CloudSimulation.Reset(); }
            else {
                if (!Application.isPlaying || CloudSimulation.current == null) return new ActionResult { status = "needsInput", errorCode = "needsInput", message = "Boot Editor simulation before this operation." };
                if (operation == "seed") await CloudSimulation.SeedAsync(Guid.ParseExact(ActionInput.Parse<CloudSimulationInput>(plan.inputJson).key, "N"));
                else if (operation == "identity") CloudSimulation.current.SwitchIdentity();
                else if (operation == "sync") { var result = await DataCloudSdk.SyncAsync(); if (!result.Succeeded) return new ActionResult { status = "partialFailure", errorCode = "partialFailure", message = result.ToString() }; }
            }
            return new ActionResult { status = "applied", changed = true };
        }
    }
}