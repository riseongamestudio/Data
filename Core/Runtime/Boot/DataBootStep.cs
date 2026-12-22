﻿using System;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Bootstrap;
using UnityEngine;
namespace RiseOn.Data {
    public sealed class DataBootStep : BootStep {
        internal DataBootStep() { }
        internal enum Stage { LoadLocal }
        public override BootStepSettings CreateDefaults() { var value = new BootStepSettings(); value.Stages.Add(new BootStageSettings("LoadLocal", "Loading local data")); value.Actions.Clear(); return value; }
        public override void Declare(BootDeclaration declaration) { declaration.Stages<Stage>(); }
        public override async Task<BootResult> ExecuteAsync(BootContext context, CancellationToken token) {
            context?.Begin(Stage.LoadLocal);
            if (!DataSdk.Configured) {
                const string problem = "Data is not configured. Create settings and Apply in Project Settings > RiseOn > Data.";
                // In the Editor PlayCheck reports this once. The build guard keeps it out of players, so there it is a real fault.
                if (!Application.isEditor) UnityEngine.Debug.LogError(problem);
                return BootResult.NotApplicable(problem, postcondition: true);
            }
            var result = await DataSdk.OpenAsync(token);
            if (result.Code is DataCode.Canceled) return BootResult.Canceled("Local Data boot canceled.");
            if (!result.IsSuccess) return BootResult.Failed(new BootFailure("RiseOn.Data", result.Code.ToString(), result.Phase.ToString(), "Local data could not be opened", result.ToString(), Array.Empty<BootAction>(), result.Slot.ToString("N"), result.Error));
            if (DataSdk.WaitingForCloud) return BootResult.Succeeded("Local inspection complete. Waiting for Auth and Data.Cloud.");
            if (DataSdk.Active == null) return BootResult.Failed(new BootFailure("RiseOn.Data", "NotInitialized", "Boot",
                "Data is unavailable", "No released save set.", Array.Empty<BootAction>()));
            return result.Code is DataCode.Recovered ? BootResult.Degraded(result.Detail ?? "Local data recovered.", true) : BootResult.Succeeded("Local Data");
        }
    }
}