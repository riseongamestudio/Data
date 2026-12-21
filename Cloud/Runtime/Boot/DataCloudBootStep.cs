﻿using System;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Auth;
using RiseOn.Bootstrap;

namespace RiseOn.Data.Cloud {
    public sealed class DataCloudBootStep : BootStep {
        internal DataCloudBootStep() { }
        internal enum Stage { Sync }
        public override BootStepSettings CreateDefaults() {
            var value = new BootStepSettings();
            value.Stages.Add(new BootStageSettings("Sync", "Checking cloud saves"));
            value.Actions.Clear();
            value.Actions.Add(BootAction.Retry);
            return value;
        }
        public override bool CanRetry => true;
        public override string Name => "Data.Cloud";
        public override void Declare(BootDeclaration declaration) {
            declaration.Requires(DataSdk.Boot);
            declaration.Requires(AuthSdk.Boot);
            declaration.Stages<Stage>();
        }
        public override async Task<BootResult> ExecuteAsync(BootContext context, CancellationToken token) {
            if (token.IsCancellationRequested) return BootResult.Canceled("Cloud recovery canceled before opening.");
            try {
                context?.Begin(Stage.Sync);
                context?.Indeterminate();
                // Bootstrap retries this step, not its Data prerequisite. Only a retired
                // host may be reopened. An admission failure before handoff leaves the
                // existing waiting gate intact and never authorizes replacing it.
                if (context?.Attempt > 1 && DataSdk.BootIdentity == null) {
                    var inspected = await DataSdk.OpenAsync(token);
                    if (!inspected.IsSuccess) return Complete(inspected, token);
                }
                var result = await DataCloudSdk.OpenAsync(token, context);
                return Complete(result, token);
            } catch (OperationCanceledException) {
                return BootResult.Canceled("Cloud recovery canceled.");
            } catch (CloudFault fault) when (fault.code == DataCloudCode.Offline || fault.code == DataCloudCode.Unavailable) {
                return Retry("RecoveryUnavailable", "The cloud service could not be reached.");
            } catch (Exception error) {
                return BootResult.Failed(new BootFailure("RiseOn.Data.Cloud", "Configuration", "Boot", "Cloud recovery failed", "No verified session was released.", Array.Empty<BootAction>(), exception: error));
            }
        }
        private static BootResult Complete(DataResult result, CancellationToken token) {
                if (token.IsCancellationRequested || result.Code is DataCode.Canceled)
                    return BootResult.Canceled("Cloud recovery canceled.");
                if (result.Code == DataCode.RecoveryRequired) {
                    if (result.Detail == nameof(SetBootPath.Conflict))
                        return Retry("RecoveryConflict", "Choose a verified save to continue. The previous choice may have changed.");
                    if (result.Detail == nameof(SetBootPath.UnconfirmedAbsence))
                        return Retry("RecoveryUnconfirmed", "The provider could not confirm whether this account has a save.");
                    if (result.Detail == nameof(SetBootPath.UnavailableDefaults))
                        return Retry("RecoveryUnavailable", "The cloud service did not return a verified result.");
                }
                if (result.Code == DataCode.ReadFailed && result.Phase == DataPhase.Read)
                    return Retry("RecoveryReadFailed", "Cloud saves could not be read.");
                if (!result.IsSuccess)
                    return Failed(result, "Cloud recovery did not complete.");
                var auth = AuthSdk.State;
                var store = DataSdk.Active;
                var gate = DataSdk.BootIdentity as SaveSetBoot;
                if (store == null || gate == null || !gate.Ready || gate.Store != store || DataSdk.WaitingForCloud)
                    return Failed(result, "Cloud recovery returned without a released Core Data session.");
                // Defensive rejection: missing/timed-out replies never grant
                // first-use recovery or permission to create default local data.
                if (gate.Path is SetBootPath.UnavailableDefaults)
                    return BootResult.Failed(new BootFailure("RiseOn.Data.Cloud", "RecoveryUnavailable", "Read", "Cloud recovery is unavailable", "No authoritative cloud recovery result was received.", Array.Empty<BootAction>()));
                if (!ReferenceEquals(auth, AuthSdk.State))
                    return BootResult.Failed(new BootFailure("RiseOn.Data.Cloud", "Identity", "Boot", "Cloud identity changed", "The current identity changed while the released Core session was checked.", Array.Empty<BootAction>()));
                if (gate.Path == SetBootPath.LocalContinuation)
                    return BootResult.Degraded("Existing local Data released without cloud identity admission; ownership and pending receipts are preserved. Cloud synchronization is unavailable for this session.", true);
                if (auth.Status is AuthStatus.LocalOnly && auth.Self == null)
                    return BootResult.Degraded("Local Data released for an explicit local-only session; cloud synchronization is unavailable.", true);
                if (auth.Status is not AuthStatus.SignedIn || auth.Self == null || auth.Self.Generation != auth.Generation ||
                    auth.Self.Platform != auth.Platform || string.IsNullOrWhiteSpace(auth.Self.Id))
                    return BootResult.Failed(new BootFailure("RiseOn.Data.Cloud", "Identity", "Boot", "Cloud identity is not verified", "Data released, but no current signed-in player identity was verified.", Array.Empty<BootAction>()));
                return BootResult.Degraded(DataCloudSdk.ConditionalProviderInstalled
                    ? "Data released for the verified session; use SyncAsync at an explicit safe checkpoint."
                    : "Data released for the verified session; conditional cloud synchronization is not installed.", true);
        }
        private static BootResult Retry(string code, string reason) =>
            BootResult.Failed(new BootFailure("RiseOn.Data.Cloud", code, "Read", "Cloud recovery needs your attention",
                reason, new[] { BootAction.Retry }));
        private static BootResult Failed(DataResult result, string title) =>
            BootResult.Failed(new BootFailure("RiseOn.Data.Cloud", result.Code.ToString(), result.Phase.ToString(), title, result.ToString(), Array.Empty<BootAction>(), exception: result.Error));
    }
}