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
            var value = new BootStepSettings { Options = new BootFailureOptions { Title = "Can't check your cloud save", Message = "Try again, or play with the progress on this device.", ContinueFromAttempt = 1 } };
            value.Stages.Add(new BootStageSettings("Sync", "Checking cloud saves"));
            return value;
        }
        public override void Declare(BootDeclaration declaration) {
            // The save is not ready for the game before the cloud had its turn, so whoever requires Data gets this step too.
            declaration.Extends(DataSdk.Boot);
            declaration.Requires(AuthSdk.Boot);
            declaration.Stages<Stage>();
        }
        // The steps that need Data still run, with the progress on this device.
        public override async UniTask<BootBranch> HandleFailureAsync(BootFailure failure, BootContext context, CancellationToken token) {
            var branch = await base.HandleFailureAsync(failure, context, token);
            return branch.Equals(BootBranch.Continue) ? BootBranch.ContinueWith(BootResult.Degraded("The game starts with the progress on this device: " + failure, postcondition: true)) : branch;
        }
        public override async UniTask<BootResult> ExecuteAsync(BootContext context, CancellationToken token) {
            if (!DataSdk.Configured) return BootResult.NotApplicable("Data is not configured, so there is nothing to synchronize.", postcondition: true);
            context?.Begin(Stage.Sync);
            context?.Indeterminate();
            var result = await DataCloudSdk.Start().SyncAsync(SyncMode.Boot, context == null ? null : context.WaitForPlayer, token);
            return result.IsSuccess ? BootResult.Succeeded(result.ToString()) :
                result.Code == DataCloudCode.Unsupported ? BootResult.NotApplicable(result.Error.Message, postcondition: true) :
                BootResult.Degraded("The game starts with the progress on this device. " + result, true);
        }
    }
}