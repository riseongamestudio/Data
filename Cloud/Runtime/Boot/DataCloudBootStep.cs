using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Auth;
using RiseOn.Bootstrapper;
namespace RiseOn.Data.Cloud {
    public sealed class DataCloudBootStep : BootStep {
        internal DataCloudBootStep() { }
        internal enum Stage { Sync }
        private readonly BootStepSettings defaults = DataCloudSettings.DefaultBoot();
        public override BootStepSettings Settings => DataCloudSettings.Current != null ? DataCloudSettings.Current.boot : defaults;
        public override UnityEngine.Object SettingsOwner => DataCloudSettings.Current;
        public override string Name => "Data.Cloud";
        public override void Declare(BootDeclaration declaration) { declaration.Requires(DataSdk.Boot); declaration.Requires(AuthSdk.Boot); declaration.Stages<Stage>(); }
        public override async Task<BootResult> ExecuteAsync(BootContext context, CancellationToken token) {
            try {
                context?.Begin(Stage.Sync); context?.Indeterminate();
                var result = await DataCloudSdk.OpenAsync(token);
                if (result.Keys.Any(value => value.Code is DataCloudCode.Unsupported)) return BootResult.NotApplicable(result.Keys[0].Detail, true);
                if (result.Keys.Any(value => value.Code is DataCloudCode.Configuration or DataCloudCode.NotInitialized)) throw new InvalidOperationException(string.Join("\n", result.Keys.Select(value => value.ToString())));
                if (token.IsCancellationRequested) return BootResult.Canceled("Cloud sync waiter canceled.");
                if (result.Succeeded && AuthSdk.State.Status is AuthStatus.SignedIn) return BootResult.Succeeded("Data.Cloud: cloud saves checked.");
                var reason = AuthSdk.State.Status is AuthStatus.SignedIn ? "Data.Cloud: cloud synchronization is incomplete; local Data remains available." : $"Data.Cloud: Auth is {AuthSdk.State.Status}; local Data remains available.";
                reason += result.Keys.Count is 0 ? " No cloud bindings are configured." : "\n" + string.Join("\n", result.Keys.Select(value => value.ToString()));
                return BootResult.Degraded(reason, true);
            } catch (Exception error) { return BootResult.Failed(new BootFailure("RiseOn.Data.Cloud", "Configuration", "Boot", "Cloud saves could not be initialized", error.Message, Array.Empty<BootAction>(), exception: error)); }
        }
    }
}