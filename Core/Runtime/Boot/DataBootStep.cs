using System;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Bootstrapper;
using UnityEngine;
namespace RiseOn.Data {
    public sealed class DataBootStep : BootStep {
        internal DataBootStep() { }
        internal enum Stage { LoadLocal }
        private readonly BootStepSettings defaults = DataSettings.DefaultBoot();
        public override BootStepSettings Settings => DataSettings.Current != null ? DataSettings.Current.boot : defaults;
        public override UnityEngine.Object SettingsOwner => DataSettings.Current;
        public override void Declare(BootDeclaration declaration) { declaration.Stages<Stage>(); }
        public override async Task<BootResult> ExecuteAsync(BootContext context, CancellationToken token) {
            context?.Begin(Stage.LoadLocal);
            var result = await DataSdk.OpenAsync(token);
            if (result.Code is DataCode.Canceled) return BootResult.Canceled("Local Data boot canceled.");
            if (!result.IsSuccess) return BootResult.Failed(new BootFailure("RiseOn.Data", result.Code.ToString(), result.Phase.ToString(), "Local data could not be opened", result.ToString(), Array.Empty<BootAction>(), result.Slot.ToString("N"), result.Error));
            return result.Code is DataCode.Recovered ? BootResult.Degraded("Local data recovered from its backup.", true) : BootResult.Succeeded("Local Data");
        }
    }
}