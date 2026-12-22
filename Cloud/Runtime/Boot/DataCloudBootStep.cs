using System.Threading;
using Cysharp.Threading.Tasks;
using RiseOn.Auth;
using RiseOn.Bootstrap;

namespace RiseOn.Data.Cloud {
    /// <summary>Brings newer cloud progress to this device before the game loads it. It never stops the game:
    /// without a player, a connection or an answer, the game starts with the progress on this device.</summary>
    public sealed class DataCloudBootStep : BootStep {
        internal DataCloudBootStep() { }
        internal enum Stage { Sync }
        public override string Name => "Data.Cloud";
        public override BootStepSettings CreateDefaults() {
            var value = new BootStepSettings();
            value.Stages.Add(new BootStageSettings("Sync", "Checking cloud saves"));
            value.Actions.Clear();
            return value;
        }
        public override void Declare(BootDeclaration declaration) {
            declaration.Requires(DataSdk.Boot);
            declaration.Requires(AuthSdk.Boot);
            declaration.Stages<Stage>();
        }
        public override async UniTask<BootResult> ExecuteAsync(BootContext context, CancellationToken token) {
            if (!DataSdk.Configured) return BootResult.NotApplicable("Data is not configured, so there is nothing to synchronize.", postcondition: true);
            context?.Begin(Stage.Sync);
            context?.Indeterminate();
            var result = await DataCloudSdk.Start().SyncAsync(SyncMode.Boot, context == null ? null : wait => context.WaitForPlayerAsync(wait), token);
            return result.IsSuccess ? BootResult.Succeeded(result.ToString()) :
                result.Code == DataCloudCode.Unsupported ? BootResult.NotApplicable(result.Error.Message, postcondition: true) :
                BootResult.Degraded("The game starts with the progress on this device. " + result, true);
        }
    }
}