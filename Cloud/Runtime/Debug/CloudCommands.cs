﻿using System;
using RiseOn.Debug;
using UnityEngine.UIElements;
namespace RiseOn.Data.Cloud {
    internal static partial class CloudCommands {
        [DebugElement("Inspect cloud saves", Category = "Data.Cloud")]
        private static VisualElement Saves() {
            var root = new VisualElement();
            var state = new Label(); state.style.whiteSpace = WhiteSpace.Normal; root.Add(state);
            IDisposable subscription = null;
            void Attach() { subscription?.Dispose(); subscription = DataCloudSdk.ObserveChanges(Refresh); }
            root.RegisterCallback<AttachToPanelEvent>(_ => Attach());
            root.RegisterCallback<DetachFromPanelEvent>(_ => { subscription?.Dispose(); subscription = null; });
            Refresh(DataCloudSdk.State);
            root.Add(new Label("Pause mutations, Sync at a safe checkpoint, then reload Data before gameplay resumes."));
            var sync = new Button { text = "Sync whole save set" };
            sync.clicked += async () => {
                sync.SetEnabled(false);
                try { await DataCloudSdk.SyncAsync(); Refresh(DataCloudSdk.State); }
                catch (Exception error) { state.text = error.GetType().Name; }
                finally { sync.SetEnabled(true); }
            };
            root.Add(sync);
            root.Add(new Button(Attach) { text = "Observe current owner" });
            var models = new VisualElement(); root.Add(models);
            root.Add(new Button(() => {
                models.Clear();
                try {
                    foreach (var row in DataCloudSdk.DescribeLocal()) {
                        models.Add(new Label(row.Name));
                        models.Add(new TextField { multiline = true, isReadOnly = true, value = row.Json });
                    }
                } catch (Exception error) { models.Clear(); models.Add(new Label(error.GetType().Name)); }
            }) { text = "Inspect detached local models" });
            return root;
            void Refresh(DataCloudChange value) {
                state.text = $"Whole save set: {value.Checkpoint:N}\ndirty={value.Dirty}, pending={value.Pending}, conflict={value.ConflictPending}, safeSync={value.NeedsSafeSync}\n{value.Result}";
            }
        }
    }
}