using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using RiseOn.Core;

namespace RiseOn.Data {
    public static partial class DataSdk {
        /// <summary>
        /// Explicit, full-roster conversion of retained Data per-key RODA v1 files into the
        /// registered local SaveSet profile. Call before Data boot (or after failed boot has
        /// returned), on Unity's owning context, with every generated key GUID. All other
        /// writers must be stopped. Never resets defaults for missing/corrupt keys. Originals
        /// are retained byte-for-byte. After Imported, boot Data normally to release the store.
        /// </summary>
        public static async UniTask<Result<DataCode>> AdoptPerKeyAsync(IReadOnlyCollection<Guid> expectedKeys,
            CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            if (SynchronizationContext.Current == null)
                return Fail(DataCode.NotInitialized, "Adopt per-key data on the Unity owning context.");
            if (ending || destroying || busy || gate != null || open == null)
                return Fail(DataCode.ExternalChange, "Adoption requires an idle registered profile before Data boot.");
            Begin();
            SaveSetCodec local = null;
            var phase = DataPhase.Catalog;
            try {
                var identity = DataCatalog.Seal();
                var profile = open();
                local = profile.codec ?? throw new InvalidOperationException("No current local profile.");
                bool Current() => !stopRequested && !ending && DataCatalog.Owns(identity) && !token.IsCancellationRequested;
                if (!Current()) throw new OperationCanceledException();
                var converter = new PerKeyAdoption(profile.directory, previousStore?.Invoke(), local,
                    profile.catalog, DataCatalog.Keys, expectedKeys, new StoreFiles());
                phase = DataPhase.LegacyRead;
                await Task.Run(converter.Inspect);
                if (!Current()) throw new OperationCanceledException();
                phase = DataPhase.LegacyDecode;
                var candidate = converter.Capture(Current);
                if (!Current()) throw new OperationCanceledException();
                phase = DataPhase.Promote;
                await Task.Run(() => converter.Publish(candidate, token));
                return DataResults.Of(DataCode.Imported, DataPhase.Flush);
            } catch (SaveBudgetExceededException error) {
                return DataResults.Of(DataCode.BudgetExceeded, DataPhase.Envelope, error: error);
            } catch (OperationCanceledException error) {
                token.ThrowIfCancellationRequested();
                return DataResults.Of(DataCode.Canceled, phase, error: error);
            } catch (Exception error) when (!(error is OutOfMemoryException)) {
                var code = error is DataSchemaException ? DataCode.UnsupportedSchema :
                    error is MigrationException ? DataCode.MigrationFailed :
                    phase == DataPhase.Promote ? DataCode.WriteFailed :
                    phase == DataPhase.LegacyRead ? DataCode.ReadFailed : DataCode.UpgradeRequired;
                return DataResults.Of(code, phase, error: error,
                    detail: "Adoption did not complete. Originals retained; do not reset. A durable backup may already permit normal boot/recovery.");
            } finally { local?.Dispose(); End(); }
        }
    }
}