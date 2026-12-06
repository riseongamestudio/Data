#if UNITY_EDITOR || DEBUG_TOOLS
using System;
using RiseOn.Debug;
using UnityEngine.UIElements;
namespace RiseOn.Data.Cloud {
    internal static partial class CloudCommands {
        [DebugElement("Inspect cloud saves")]
        private static VisualElement Saves() {
            var root = new VisualElement();
            var state = new Label(); state.style.whiteSpace = WhiteSpace.Normal; root.Add(state);
            var subscription = DataCloudSdk.manager?.Observe(_ => Refresh(state)); Refresh(state);
            root.RegisterCallback<DetachFromPanelEvent>(_ => subscription?.Dispose());
            root.Add(new Label("Pause mutations before Sync, then reload Data before resuming gameplay."));
            root.Add(new Button(async () => { try { var result = await DataCloudSdk.SyncAsync(); Refresh(state); if (!result.Succeeded) state.text += "\nSafe Sync needs attention."; } catch (Exception error) { state.text = error.Message; } }) { text = "Sync at safe checkpoint" });
            var copies = new VisualElement(); root.Add(copies);
            root.Add(new Button(() => {
                copies.Clear(); if (DataCloudSdk.manager == null) return;
                foreach (var copy in DataCloudSdk.manager.DebugCopies()) { copies.Add(new Label(copy.Label)); copies.Add(new TextField { value = copy.Snapshot, multiline = true, isReadOnly = true }); }
            }) { text = "Inspect decoded candidates" });
            return root;

            static void Refresh(Label label) { label.text = DataCloudSdk.manager == null ? "Data.Cloud not initialized" : string.Join("\n", System.Linq.Enumerable.Select(DataCloudSdk.manager.State, value => $"{value.Slot:N}: dirty={value.Dirty}, pending={value.ConflictPending}, safeSync={value.NeedsSafeSync}\n{value.Result}")); }
        }
    }
}
#endif