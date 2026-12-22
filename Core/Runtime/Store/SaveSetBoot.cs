using System;
using RiseOn.Core;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data {
    internal enum SetBootPath { None, Local, Backup, Defaults, Failed }

    // Opens the local save set. Nothing here waits for an account or the network, so a game can always start.
    // Data.Cloud synchronizes later, on top of the opened store.
    internal sealed class SaveSetBoot {
        private readonly SaveSetStore store;
        private readonly int thread;
        private readonly SynchronizationContext context;
        private bool busy, started, released, closed;
        private Task<Result<DataCode>> pause;
        internal bool Interrupted { get; private set; }
        internal SetBootPath Path { get; private set; }
        internal SaveSetFile.Origin? Origin { get; private set; }
        internal bool Ready => released && !closed && store.Ready;
        internal SaveSetStore Store { get { Check(); return Ready ? store : null; } }
        internal SaveSetOwner Owner => store.Owner;
        internal bool OnOwner => thread == Thread.CurrentThread.ManagedThreadId && context == SynchronizationContext.Current;

        internal SaveSetBoot(SaveSetFile file, SaveSetCatalog catalog) {
            store = new SaveSetStore(file, catalog);
            thread = Thread.CurrentThread.ManagedThreadId;
            context = SynchronizationContext.Current;
        }
        private void Check() {
            if (!OnOwner) throw new InvalidOperationException("Use the owning context.");
        }
        internal void InterruptStartup() {
            Check();
            Interrupted = true;
        }
        internal async Task<Result<DataCode>> InitializeAsync(CancellationToken token = default) {
            Check();
            if (busy || closed || started) throw new InvalidOperationException("Already initialized.");
            busy = started = true;
            try {
                var local = await Owner.Wait(store.OpenAsync(token));
                if (Interrupted) return local.IsSuccess || local.Code == DataCode.RecoveryRequired
                    ? DataResults.Of(DataCode.ExternalChange, DataPhase.Read) : local;
                Check();
                if (!local.IsSuccess && local.Code != DataCode.RecoveryRequired) {
                    Path = SetBootPath.Failed;
                    return local;
                }
                Origin = store.RecoveryOrigin ?? (local.Code == DataCode.Recovered ? SaveSetFile.Origin.Backup : SaveSetFile.Origin.Primary);
                if (store.Ready) return Release(Origin == SaveSetFile.Origin.Backup ? SetBootPath.Backup : SetBootPath.Local, local);
                return Release(SetBootPath.Defaults, await Owner.Wait(store.RecoverDefaultsAsync(token)));
            } finally { busy = false; }
        }
        private Result<DataCode> Release(SetBootPath path, Result<DataCode> result) {
            if (!result.IsSuccess || !store.Ready) { Path = SetBootPath.Failed; return result; }
            released = true;
            Path = path;
            return result;
        }
        // A timed-out pause still owns a result, even if another profile replaces
        // this one. Observe it before completing this host's close, never on the next host.
        internal Result<DataCode> Pause(int milliseconds) {
            Check();
            pause = Follow(pause, store.PauseAsync());
            if (!pause.Wait(milliseconds))
                return DataResults.Of(DataCode.ExternalChange, DataPhase.Flush, detail: "Pause deadline elapsed. Flush still pending.");
            var result = pause.GetAwaiter().GetResult();
            pause = null;
            return result;
        }
        private static async Task<Result<DataCode>> Follow(Task<Result<DataCode>> prior, Task<Result<DataCode>> next) {
            var previous = prior == null ? null : await prior.ConfigureAwait(false);
            var outcome = await next.ConfigureAwait(false);
            return previous != null && !previous.IsSuccess ? previous : outcome;
        }
        internal Task<Result<DataCode>> CloseAsync() {
            bool finishing = Interrupted && Owner.Recovering;
            if (!finishing) Check();
            if (busy) throw new InvalidOperationException("Drain the boot operation first.");
            closed = true;
            var close = finishing ? store.CloseInterrupted() : store.CloseAsync();
            return pause == null ? close : Follow(pause, close);
        }
    }
}