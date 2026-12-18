﻿using System;
using RiseOn.Debug;

namespace RiseOn.Data {
    internal static partial class DataCommands {
        [DebugElement("Inspect whole-save-set", Category = "Data")]
        private static UnityEngine.UIElements.VisualElement DebugSlots() {
            var view = new UnityEngine.UIElements.VisualElement();
            foreach (var key in DataCatalog.Keys) {
                DataOwnerLease displayedLease = null;
                var snapshot = new UnityEngine.UIElements.TextField {
                    multiline = true,
                    isReadOnly = true,
                    value = "Read a detached whole-save-set snapshot."
                };
                var row = new UnityEngine.UIElements.Label(key.Name);
                view.Add(row);
                row.schedule.Execute(() => {
                    if (displayedLease != null && !displayedLease.IsCurrent) {
                        snapshot.value = "Runtime owner changed; previous model view cleared.";
                        displayedLease.Dispose();
                        displayedLease = null;
                    }
                    using var lease = DataSdk.AcquireOwnerLease();
                    if (lease == null || !lease.IsCurrent) {
                        row.text = key.Name + ": Runtime owner unavailable";
                        return;
                    }
                    var state = lease.Read(key);
                    row.text = $"{key.Name}: {state.Code} / schema {state.Schema} / {state.Version} / {state.Digest ?? "(none)"}";
                }).Every(250);
                view.Add(new UnityEngine.UIElements.Button(() => {
                    displayedLease?.Dispose();
                    displayedLease = null;
                    var lease = DataSdk.AcquireOwnerLease();
                    if (lease == null || !lease.IsCurrent) {
                        lease?.Dispose();
                        snapshot.value = "Runtime owner changed; read was rejected.";
                        return;
                    }
                    try {
                        var detached = lease.Read(key);
                        var description = detached.IsSuccess && detached.Bytes != null
                            ? key.Describe(detached.Schema, detached.Bytes) + "\nDigest: " + detached.Digest
                            : detached.Code + " / " + detached.Phase;
                        if (lease.IsCurrent) {
                            displayedLease = lease;
                            snapshot.value = description;
                        } else snapshot.value = "Runtime owner changed; detached view was rejected.";
                    } catch (Exception error) {
                        snapshot.value = error.Message;
                    } finally { if (!ReferenceEquals(displayedLease, lease)) lease.Dispose(); }
                }) { text = "Read detached " + key.Name });
                snapshot.RegisterCallback<UnityEngine.UIElements.DetachFromPanelEvent>(_ => {
                    snapshot.value = "Read a detached whole-save-set snapshot.";
                    displayedLease?.Dispose();
                    displayedLease = null;
                });
                view.Add(snapshot);
            }
            return view;
        }
    }
}