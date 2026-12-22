using System;
using RiseOn.Debug;
using UnityEngine.UIElements;

namespace RiseOn.Data.Cloud {
    internal static partial class CloudCommands {
        [DebugElement("Cloud saves", Category = "Data.Cloud")]
        private static VisualElement Saves() {
            var root = new VisualElement();
            var state = new Label(); state.style.whiteSpace = WhiteSpace.Normal; root.Add(state);
            void Refresh(DataCloudState value) => state.text = value.ToString().Replace(", ", "\n");
            root.RegisterCallback<AttachToPanelEvent>(_ => { DataCloudSdk.StateChanged += Refresh; Refresh(DataCloudSdk.State); });
            root.RegisterCallback<DetachFromPanelEvent>(_ => DataCloudSdk.StateChanged -= Refresh);
            var sync = new Button { text = "Sync now" };
            sync.clicked += async () => {
                sync.SetEnabled(false);
                try { await DataCloudSdk.SyncAsync(); }
                catch (Exception error) { UnityEngine.Debug.LogException(error); }
                finally { sync.SetEnabled(true); Refresh(DataCloudSdk.State); }
            };
            root.Add(sync);
            return root;
        }
    }
}