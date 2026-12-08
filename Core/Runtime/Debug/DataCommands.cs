using System;
using System.Threading.Tasks;
using RiseOn.Debug;
namespace RiseOn.Data {
    internal static partial class DataCommands {
        [DebugAction("Flush local writes", Category = "Data")]
        private static async Task<DebugResult> FlushDebug() { var result = await DataSdk.FlushAsync(); return result.IsSuccess ? DebugResult.Success(result.ToString()) : DebugResult.Failed(result.ToString()); }
        [DebugElement("Inspect local slots", Category = "Data")]
        private static UnityEngine.UIElements.VisualElement DebugSlots() {
            var view = new UnityEngine.UIElements.VisualElement();
            foreach (var key in DataCatalog.Keys) {
                var row = new UnityEngine.UIElements.Label(key.Name); view.Add(row);
                row.schedule.Execute(() => { if (DataSdk.Store == null) { row.text = key.Name + ": Not initialized"; return; } var status = DataSdk.Store.Status(key); row.text = $"{key.Name}: {status.Code} / schema {key.CurrentSchema} / {status.Version} / queue {DataSdk.Store.PendingWrites}"; }).Every(250);
                var snapshot = new UnityEngine.UIElements.TextField { multiline = true, isReadOnly = true, value = "Read a detached snapshot to inspect its model." };
                view.Add(new UnityEngine.UIElements.Button(() => {
                    try { var status = DataSdk.Store?.Status(key); snapshot.value = status?.IsSuccess is true && status.Bytes != null ? key.Describe(status.Schema, status.Bytes) : status?.ToString() ?? "Not initialized"; }
                    catch (Exception error) { snapshot.value = error.ToString(); }
                }) { text = "Read " + key.Name + " snapshot" });
                view.Add(snapshot);
            }
            return view;
        }
    }
}