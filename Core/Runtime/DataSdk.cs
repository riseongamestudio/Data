using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
#if UNITY_EDITOR || DEBUG_TOOLS
using RiseOn.Debug;
#endif
using UnityEngine;
namespace RiseOn.Data {
    public static partial class DataSdk {
        public static DataBootStep Boot { get; } = new();
        internal static DataStore Store { get; private set; }
        internal static async Task<DataResult> OpenAsync(CancellationToken token) {
            if (Store != null) { if (Store.IsInitialized) { var flushed = await Store.FlushAsync(); if (!flushed.IsSuccess) return flushed; } Store.Dispose(); }
            string directory, legacy;
            if (Application.isEditor) { var fixture = Path.GetFullPath("Library/RiseOn/DataSimulation"); directory = Path.Combine(fixture, "Store"); legacy = Path.Combine(fixture, "Legacy"); }
            else { directory = Path.Combine(Application.persistentDataPath, "RiseOn", "Data"); legacy = Application.persistentDataPath; }
            Store = new DataStore(directory, DataCatalog.Keys, legacy);
            Store.ObserverError += result => UnityEngine.Debug.LogError(result.ToString());
            return await Store.BootAsync(token);
        }
        public static LocalRead<T> Load<T>(DataKey<T> key) where T : class { return Store == null ? new LocalRead<T>(NotReady(key), default, default, default) : Store.Load(key); }
        public static Task<DataResult<DataCommit>> SaveAsync<T>(DataKey<T> key, T snapshot, LocalVersion expected, CancellationToken token = default) where T : class { return Store == null ? NotReadyTask<DataCommit>(key) : Store.SaveAsync(key, snapshot, expected, token); }
        public static Task<DataResult> FlushAsync(CancellationToken token = default) { return Store == null ? Task.FromResult(NotReady(null)) : Store.FlushAsync(token); }
        public static IDisposable ObserveChanges(IEnumerable<DataKey> keys, Action<DataChange> observer) { return (Store ?? throw new InvalidOperationException("Boot Data before observing changes.")).ObserveChanges(keys, observer); }
        public static CommittedSnapshot ReadCommittedBytes(DataKey key, LocalVersion expected) { return Store == null ? new CommittedSnapshot(NotReady(key), null) : Store.ReadCommittedBytes(key, expected); }
        public static DataResult<byte[]> EncodeSnapshot<T>(DataKey<T> key, T snapshot) where T : class { return Store == null ? new DataResult<byte[]>(DataCode.NotInitialized, DataPhase.Catalog, key?.Id ?? default) : Store.EncodeSnapshot(key, snapshot); }
        public static DataResult<T> DecodeSnapshot<T>(DataKey<T> key, int schema, byte[] bytes) where T : class { return Store == null ? new DataResult<T>(DataCode.NotInitialized, DataPhase.Catalog, key?.Id ?? default) : Store.DecodeSnapshot(key, schema, bytes); }
        public static Task<DataResult<DataCommit>> ImportAsync(DataKey key, int schema, byte[] bytes, LocalVersion expected, string cause, CancellationToken token = default) { return Store == null ? NotReadyTask<DataCommit>(key) : Store.ImportAsync(key, schema, bytes, expected, cause, token); }
        public static Task<DataResult<MetadataVersion>> UpdateMetadataAsync(DataKey key, string metadataNamespace, byte[] bytes, MetadataVersion expected, CancellationToken token = default) { return Store == null ? NotReadyTask<MetadataVersion>(key) : Store.UpdateMetadataAsync(key, metadataNamespace, bytes, expected, token); }
        public static Task<DataResult<DataCommit>> ResetAsync(DataKey key, LocalVersion expected, CancellationToken token = default) { return Store == null ? NotReadyTask<DataCommit>(key) : Store.ResetAsync(key, expected, token); }
#if UNITY_EDITOR || DEBUG_TOOLS
        [DebugAction("Data / Flush local writes")]
        private static async Task<DebugResult> FlushDebug() { var result = await FlushAsync(); return result.IsSuccess ? DebugResult.Success(result.ToString()) : DebugResult.Failed(result.ToString()); }
        [DebugElement("Data / Local slots")]
        private static UnityEngine.UIElements.VisualElement DebugSlots() {
            var view = new UnityEngine.UIElements.VisualElement();
            foreach (var key in DataCatalog.Keys) {
                var row = new UnityEngine.UIElements.Label(key.Name); view.Add(row);
                row.schedule.Execute(() => { if (Store == null) { row.text = key.Name + ": Not initialized"; return; } var status = Store.Status(key); row.text = $"{key.Name}: {status.Code} / schema {key.CurrentSchema} / {status.Version} / queue {Store.PendingWrites}"; }).Every(250);
                var snapshot = new UnityEngine.UIElements.TextField { multiline = true, isReadOnly = true, value = "Read a detached snapshot to inspect its model." };
                view.Add(new UnityEngine.UIElements.Button(() => {
                    try { var status = Store?.Status(key); snapshot.value = status?.IsSuccess is true && status.Bytes != null ? key.Describe(status.Schema, status.Bytes) : status?.ToString() ?? "Not initialized"; }
                    catch (Exception error) { snapshot.value = error.ToString(); }
                }) { text = "Read " + key.Name + " snapshot" });
                view.Add(snapshot);
            }
            return view;
        }
#endif
        private static DataResult NotReady(DataKey key) { return new DataResult(DataCode.NotInitialized, DataPhase.Catalog, key?.Id ?? default); }
        private static Task<DataResult<T>> NotReadyTask<T>(DataKey key) { return Task.FromResult(new DataResult<T>(DataCode.NotInitialized, DataPhase.Catalog, key?.Id ?? default)); }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSession() { Store = null; DataCatalog.Clear(); }
    }
}