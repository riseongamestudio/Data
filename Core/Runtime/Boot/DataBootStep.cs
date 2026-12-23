using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using RiseOn.Bootstrap;
using UnityEngine;
namespace RiseOn.Data {
    public sealed class DataBootStep : BootStep {
        internal DataBootStep() { }
        internal enum Stage { LoadLocal }
        public override BootStepSettings CreateDefaults() {
            var value = new BootStepSettings {
                // Without the save the player would start from zero, so the popup never offers to go on.
                Options = new BootFailureOptions { OnFailure = BootFailureAction.AskPlayer, Title = "Can't open your progress", Message = "Try again. If a newer version of the game is available, update it first." }
            };
            value.Stages.Add(new BootStageSettings("LoadLocal", "Loading local data"));
            return value;
        }
        public override bool CanRetry => true;
        public override void Declare(BootDeclaration declaration) { declaration.Stages<Stage>(); }
        public override async UniTask<BootResult> ExecuteAsync(BootContext context, CancellationToken token) {
            context?.Begin(Stage.LoadLocal);
            if (!DataSdk.Configured) {
                const string problem = "Data is not configured. Create settings and Apply in Project Settings > RiseOn > Data.";
                // In the Editor PlayCheck reports this once. The build guard keeps it out of players, so there it is a real fault.
                if (!Application.isEditor) UnityEngine.Debug.LogError(problem);
                return BootResult.NotApplicable(problem, postcondition: true);
            }
            var result = await DataSdk.OpenAsync(token);
            if (result.Code is DataCode.Canceled) return BootResult.Canceled("Local Data boot canceled.");
            if (!result.IsSuccess) return BootResult.Failed(new BootFailure("RiseOn.Data", result.Code.ToString(), nameof(Stage.LoadLocal), "Local data could not be opened", result.ToString(), exception: result.Error.Exception));
            if (DataSdk.Active == null) return BootResult.Failed(new BootFailure("RiseOn.Data", "NotReady", "Boot",
                "Data is unavailable", "No released save set."));
            return result.Code is DataCode.Recovered ? BootResult.Degraded("Local data recovered.", true) : BootResult.Succeeded("Local Data");
        }
    }
}