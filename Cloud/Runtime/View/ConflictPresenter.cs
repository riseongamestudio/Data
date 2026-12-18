﻿using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
namespace RiseOn.Data.Cloud {
    internal static class ConflictPresenter {
        internal static async Task<DataCloudChoice> ChooseAsync(DataCloudSettings settings, ICloudPlatform platform, DataCloudConflict conflict, CancellationToken token) {
            GameObject instance = null;
            try {
                if (settings != null && settings.conflictViewPrefab != null) {
                    instance = UnityEngine.Object.Instantiate(settings.conflictViewPrefab); UnityEngine.Object.DontDestroyOnLoad(instance);
                    IDataCloudConflictView view = null;
                    foreach (var component in instance.GetComponentsInChildren<MonoBehaviour>(true)) if (component is IDataCloudConflictView match) {
                        if (view != null) throw new InvalidOperationException("A conflict prefab must contain exactly one IDataCloudConflictView.");
                        view = match;
                    }
                    if (view?.Document == null || view.Document.panelSettings == null) throw new InvalidOperationException("A conflict view requires a UIDocument and PanelSettings.");
                    if (!view.Document.isActiveAndEnabled) throw new InvalidOperationException("The conflict UIDocument must be active and enabled.");
                    var panel = UnityEngine.Object.Instantiate(view.Document.panelSettings);
                    view.Document.panelSettings = panel; panel.sortingOrder = settings.viewSortingOrder;
                    try { return await Wait(view.ChooseAsync(conflict, token), instance, token); }
                    finally { UnityEngine.Object.Destroy(panel); }
                }
                if (Application.isEditor) return await (DataCloudSdk.editorView?.Invoke(conflict, token) ?? throw new InvalidOperationException("Editor conflict simulation is unavailable."));
                if (platform == null) throw new InvalidOperationException("The conditional recovery binding has no conflict presentation provider or custom view.");
                try { return await Wait(platform.ChooseAsync(conflict), null, token); }
                finally { platform.CloseView(); }
            } finally { if (instance != null) UnityEngine.Object.Destroy(instance); }

            static async Task<DataCloudChoice> Wait(Task<DataCloudChoice> task, GameObject owner, CancellationToken token) {
                var canceled = new TaskCompletionSource<DataCloudChoice>();
                using var registration = token.Register(() => canceled.TrySetResult(DataCloudChoice.Defer));
                if (owner != null) { var lifetime = owner.AddComponent<CloudViewLifetime>(); return await (await Task.WhenAny(task, canceled.Task, lifetime.Closed)); }
                return await (await Task.WhenAny(task, canceled.Task));
            }
        }
    }
}