﻿using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Core.Editor;
using Sirenix.OdinInspector.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Editor {
    internal sealed class DataInspector : EditorWindow {
        private enum StoreChoice { Simulation, Runtime }

        private StoreChoice choice;
        private DataSimulationFault fault;
        private DataSimulationSession simulation;
        private DataOwnerLease runtimeLease;
        private DataKey selected;
        private PropertyTree draft;
        private object model;
        private LocalVersion expected;
        private string status = "Choose Simulation and open the isolated whole-save-set fixture, or choose Runtime for a read-only detached view.";
        private bool busy;
        private bool disabled;
        private void OnEnable() { disabled = false; }
        private Vector2 scroll;

        [MenuItem("RiseOn/Tools/Data Inspector", priority = 2000)]
        internal static void Open() => GetWindow<DataInspector>("Data Inspector");

        private void OnDisable() {
            disabled = true;
            draft?.Dispose();
            draft = null;
            runtimeLease?.Dispose();
            runtimeLease = null;
            if (simulation != null) { var closing = simulation; simulation = null; DataInspectorCloseLifetime.Close(closing.CloseAsync); }
        }

        private void OnGUI() {
            EditorGUIUtility.labelWidth = Mathf.Min(135, position.width * .4f);
            if (choice == StoreChoice.Runtime && runtimeLease != null && !runtimeLease.IsCurrent) {
                ClearDraft();
                status = "Runtime owner changed. Acquire a new read lease.";
            }
            EditorGUILayout.HelpBox(status, MessageType.Info);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            ChoiceFieldUtility.Enum(new GUIContent("Store"), choice, next => {
                if (busy || choice == next) return;
                choice = next;
                ClearDraft();
                runtimeLease?.Dispose();
                runtimeLease = null;
                status = choice == StoreChoice.Runtime
                    ? "Runtime inspection is detached and read-only; it never opens a writer."
                    : "Open the explicit whole-save-set simulation fixture.";
            });
            using (new EditorGUI.DisabledScope(busy)) {
                if (choice == StoreChoice.Simulation) {
                    ChoiceFieldUtility.Enum(new GUIContent("Fixture fault"), fault, next => fault = next);
                    if (GUILayout.Button("Open simulation")) Execute(async () => {
                        if (DataInspectorCloseLifetime.Pending) throw new InvalidOperationException("The previous simulation is still closing. Wait for its admitted IO to settle.");
                        if (simulation != null) { var old = simulation; simulation = null; await old.CloseAsync(); }
                        simulation = new DataSimulationSession(fault);
                        var result = await simulation.OpenAsync();
                        status = result.ToString();
                        ClearDraft();
                    });
                } else {
                    if (GUILayout.Button("Acquire runtime read lease")) {
                        runtimeLease?.Dispose();
                        runtimeLease = DataSdk.AcquireOwnerLease();
                        ClearDraft();
                        status = runtimeLease == null ? "Runtime Data is not released." : "Runtime read lease acquired. No writer opened.";
                    }
                }

                var keys = DataCatalog.Keys.Select(x => (x.Name, x)).ToArray();
                ChoiceFieldUtility.Value(new GUIContent("Key"), keys, selected, next => { selected = next; ClearDraft(); });
                if (selected != null) {
                    var snapshot = Read(selected);
                    EditorGUILayout.LabelField($"{snapshot.Code} / schema {snapshot.Schema}", EditorStyles.wordWrappedLabel);
                    EditorGUILayout.SelectableLabel(
                        "Version " + snapshot.Version + "\nCheckpoint " + snapshot.Checkpoint + "\nDigest " + (snapshot.Digest ?? "(none)"),
                        EditorStyles.miniLabel, GUILayout.Height(64));
                    if (snapshot.IsSuccess && snapshot.Bytes != null && GUILayout.Button("Load detached draft")) Execute(() => {
                        var value = selected.Decode(snapshot.Schema, snapshot.Bytes);
                        if (choice == StoreChoice.Runtime && (runtimeLease == null || !runtimeLease.IsCurrent)) {
                            ClearDraft();
                            status = "Runtime owner changed while decoding; draft was rejected.";
                            return Task.CompletedTask;
                        }
                        draft?.Dispose();
                        model = value;
                        draft = PropertyTree.Create(model);
                        expected = snapshot.Version;
                        status = choice == StoreChoice.Simulation
                            ? "Detached draft loaded from the fixture. Save is fenced by its captured version."
                            : "Detached draft loaded from Runtime. Runtime Save is disabled by policy.";
                        return Task.CompletedTask;
                    });
                    if (draft != null) {
                        draft.Draw(false);
                        using (new EditorGUI.DisabledScope(choice != StoreChoice.Simulation)) {
                            if (GUILayout.Button("Save draft (simulation only)")) Execute(async () => {
                                var result = await simulation.Save(selected, model, expected);
                                status = result.Code == DataCode.StaleLocal
                                    ? "Stale simulation snapshot. Reload before saving; draft retained."
                                    : result.ToString();
                                if (result.IsSuccess) expected = result.Value.Version;
                            });
                        }
                    }
                    if (choice == StoreChoice.Simulation && simulation != null) {
                        if (GUILayout.Button("Flush simulation")) Execute(async () => status = (await simulation.FlushAsync()).ToString());
                        DrawFaults(this, snapshot);
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private CommittedSnapshot Read(DataKey key) {
            if (choice == StoreChoice.Simulation) return simulation == null
                ? new CommittedSnapshot(DataResults.Of(DataCode.NotInitialized, DataPhase.Catalog, key.Id), null)
                : simulation.Read(key);
            if (runtimeLease == null || !runtimeLease.IsCurrent)
                return new CommittedSnapshot(DataResults.Of(DataCode.ExternalChange, DataPhase.Version, key.Id, detail: "Runtime owner changed; reacquire the read lease."), null);
            return runtimeLease.Read(key);
        }

        private static void DrawFaults(DataInspector context, CommittedSnapshot snapshot) {
            using var section = Section.Foldout("Data.Inspector.Faults", "Fixture tools", "Only the explicitly opened simulation file is changed; Runtime has no mutation path.", open: false);
            if (!section.Open || context.simulation == null) return;
            EditorGUILayout.HelpBox("Fault injection closes the fixture. Reopen it to observe whole-set recovery; player data is never targeted.", MessageType.Info);
            if (GUILayout.Button("Corrupt primary")) context.Inject("", new byte[] { 1, 2, 3 });
            if (GUILayout.Button("Corrupt backup")) context.Inject(".bak", new byte[] { 1, 2, 3 });
            if (GUILayout.Button("Reset selected fixture slot")) context.Execute(async () => {
                if (!EditorUtility.DisplayDialog("Reset fixture slot", "Archive the whole-save-set bytes and reset this selected model?", "Reset", "Cancel")) return;
                var result = await context.simulation.Reset(context.selected, snapshot.Version);
                context.status = result.ToString();
                context.ClearDraft();
            });
        }

        private void Inject(string suffix, byte[] bytes) {
            Execute(async () => {
                var old = simulation;
                simulation = null;
                await old.CloseAsync();
                var path = old.PathFor(suffix);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, bytes);
                ClearDraft();
                status = "Simulation bytes changed explicitly. Reopen simulation to inspect recovery.";
            });
        }

        private async void Execute(Func<Task> operation) {
            busy = true;
            try { await operation(); }
            catch (Exception error) { status = error.Message; }
            finally { busy = false; if (!disabled) Repaint(); }
        }

        private void ClearDraft() { draft?.Dispose(); draft = null; model = null; expected = default; }
    }
}