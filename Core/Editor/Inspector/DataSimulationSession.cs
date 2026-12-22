﻿using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Core;

namespace RiseOn.Data.Editor {
    internal enum DataSimulationFault { None, DiskFull, ReadDenied, InterruptPromotion }

    internal sealed class DataSimulationSession {
        private const int Budget = 4 * 1024 * 1024;
        private static readonly Guid GameId = new Guid("1b1cfb12-1572-4f3e-bf5a-1bca2be5a101");
        private static readonly Guid KeyId = new Guid("2f8ea84a-3fd4-4c1f-bec3-4be4c6a2f102");
        private readonly string root;
        private readonly StoreFiles files;
        private SaveSetCodec codec;
        private SaveSetStore store;
        private Task<Result<DataCode>> opening;
        private Task closing;

        internal DataSimulationSession(DataSimulationFault fault) {
            root = Path.GetFullPath("Library/RiseOn/DataSimulation/InspectorWholeSet");
            files = new StoreFiles { fault = (phase, _) => {
                if (fault is DataSimulationFault.DiskFull && phase is DataPhase.TempWrite) throw new IOException("Injected simulation disk-full failure.");
                if (fault is DataSimulationFault.ReadDenied && phase is DataPhase.Read) throw new UnauthorizedAccessException("Injected simulation read denial.");
                if (fault is DataSimulationFault.InterruptPromotion && phase is DataPhase.Promote) throw new IOException("Injected simulation promotion interruption.");
            } };
        }

        internal Task<Result<DataCode>> OpenAsync(CancellationToken token = default) {
            if (closing != null) throw new InvalidOperationException("The simulation session is closing.");
            return opening ??= OpenCoreAsync(token);
        }
        private async Task<Result<DataCode>> OpenCoreAsync(CancellationToken token) {
            Directory.CreateDirectory(root);
            codec = SaveSetCodec.Portable(new byte[32], GameId, KeyId, Budget);
            var catalog = DataCatalog.Provision();
            store = new SaveSetStore(new SaveSetFile(root, codec, files), catalog);
            var result = await store.OpenAsync(token);
            if (result.Code == DataCode.RecoveryRequired) result = await store.RecoverDefaultsAsync(token);
            return result;
        }

        internal CommittedSnapshot Read(DataKey key) => store == null || !store.Ready
            ? new CommittedSnapshot(DataResults.Of(DataCode.NotInitialized, DataPhase.Catalog, key?.Id ?? default), null)
            : store.SnapshotCurrent(key);

        internal Task<Result<DataCommit, DataCode>> Save(DataKey key, object model, LocalVersion expected) =>
            store.ImportPart(key, key.CurrentSchema, key.Encode(model), expected, "InspectorSimulation", CancellationToken.None);

        internal Task<Result<DataCommit, DataCode>> Reset(DataKey key, LocalVersion expected) {
            var receipt = Guid.NewGuid().ToString("N");
            foreach (var suffix in new[] { "", ".bak" }) {
                var source = PathFor(suffix);
                if (File.Exists(source)) File.Copy(source, source + ".before-reset-" + receipt, false);
            }
            return store.ResetAsync(key, expected);
        }
        internal Task<Result<DataCode>> FlushAsync() => store.FlushAsync();
        internal Task CloseAsync() => closing ??= CloseCoreAsync();
        private async Task CloseCoreAsync() {
            // Window teardown may arrive while Open/Recovery is awaiting IO. Drain it first.
            try { if (opening != null) await opening; }
            catch { /* The close fence still owns cleanup after failed opening. */ }
            try {
                if (store != null) {
                    var result = await store.Owner.Wait(store.CloseAsync());
                    if (!result.IsSuccess) throw new IOException("Simulation close reported an IO failure.");
                }
            } finally {
                store = null;
                codec?.Dispose();
                codec = null;
            }
        }

        internal string PathFor(string suffix) => Path.Combine(root, "save-set.data" + suffix);
    }

}