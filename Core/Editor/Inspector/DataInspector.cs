using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RiseOn.Utils.Editor;
using Sirenix.OdinInspector.Editor;
using UnityEditor;
using UnityEngine;
namespace RiseOn.Data.Editor {
    internal sealed class DataInspector : EditorWindow {
        private enum StoreChoice { Simulation, Runtime }
        private enum FixtureFault { None, DiskFull, ReadDenied, InterruptPromotion, InterruptImportMarker }
        private StoreChoice choice;
        private volatile FixtureFault fault;
        private DataStore simulation;
        private DataKey selected;
        private PropertyTree draft;
        private object model;
        private LocalVersion expected;
        private string status = "Open the simulation store explicitly, then select a slot.";
        private bool busy;
        private Vector2 scroll;
        private DataStore Store => choice is StoreChoice.Simulation ? simulation : DataSdk.Store;
        [MenuItem("RiseOn/Data/Inspector")] internal static void Open() { GetWindow<DataInspector>("Data Inspector"); }
        private void OnDisable() { draft?.Dispose(); if (simulation != null && simulation.PendingWrites is 0) simulation.Dispose(); simulation = null; }
        private void OnGUI() {
            EditorGUIUtility.labelWidth = Mathf.Min(120, position.width * .4f);
            EditorGUILayout.HelpBox(status, MessageType.Info);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            ChoiceFieldUtils.Enum(new GUIContent("Store"), choice, next => { if (busy) return; choice = next; ClearDraft(); });
            using (new EditorGUI.DisabledScope(busy)) {
                if (choice is StoreChoice.Simulation) ChoiceFieldUtils.Enum(new GUIContent("Fixture fault"), fault, next => fault = next);
                if (choice is StoreChoice.Simulation && GUILayout.Button("Open simulation")) Execute(async () => {
                    if (simulation != null) { await simulation.FlushAsync(); simulation.Dispose(); }
                    var files = new StoreFiles { Fault = (phase, _) => {
                        if (fault is FixtureFault.DiskFull && phase is DataPhase.TempWrite) throw new IOException("Injected fixture disk-full failure.");
                        if (fault is FixtureFault.ReadDenied && phase is DataPhase.Read) throw new UnauthorizedAccessException("Injected fixture read denial.");
                        if (fault is FixtureFault.InterruptPromotion && phase is DataPhase.Promote) throw new IOException("Injected fixture promotion interruption.");
                        if (fault is FixtureFault.InterruptImportMarker && phase is DataPhase.Marker) throw new IOException("Injected fixture import-marker interruption.");
                    } };
                    simulation = new DataStore(Path.GetFullPath("Library/RiseOn/DataSimulation/Inspector/Store"), DataCatalog.Keys, Path.GetFullPath("Library/RiseOn/DataSimulation/Inspector/Legacy"), files);
                    status = (await simulation.BootAsync()).ToString(); ClearDraft();
                });
                var keys = DataCatalog.Keys.Select(x => (x.Name, x)).ToArray();
                ChoiceFieldUtils.Value(new GUIContent("Key"), keys, selected, next => { selected = next; ClearDraft(); });
                if (Store != null && selected != null) {
                    var current = Store.Status(selected); EditorGUILayout.LabelField($"{current.Code} / schema {current.Schema}", EditorStyles.wordWrappedLabel);
                    EditorGUILayout.SelectableLabel("Version " + current.Version + "\nCheckpoint " + current.Checkpoint + "\nQueue " + Store.PendingWrites, EditorStyles.miniLabel, GUILayout.Height(48));
                    if (current.Code is DataCode.Missing && GUILayout.Button("Create draft")) Execute(() => {
                        var value = Activator.CreateInstance(selected.ModelType); draft?.Dispose(); model = value; draft = PropertyTree.Create(model); expected = current.Version;
                        status = "New draft created explicitly. Save validates it before committing."; return Task.CompletedTask;
                    });
                    if (GUILayout.Button("Load draft")) Execute(() => {
                        var snapshot = Store.Status(selected);
                        if (!snapshot.IsSuccess || snapshot.Code is DataCode.Missing) { status = snapshot + " — no model to edit."; return Task.CompletedTask; }
                        var value = selected.Decode(snapshot.Schema, snapshot.Bytes); draft?.Dispose(); model = value; draft = PropertyTree.Create(model); expected = snapshot.Version; status = "Draft loaded. Save checks this version."; return Task.CompletedTask;
                    });
                    if (draft != null) {
                        draft.Draw(false);
                        if (GUILayout.Button("Save draft")) Execute(async () => { var result = await selected.Save(Store, model, expected); status = result.Code is DataCode.StaleLocal ? "Stale local data. Reload before saving; draft retained." : result.ToString(); if (result.IsSuccess) expected = result.Value.Version; });
                    }
                    if (GUILayout.Button("Flush")) Execute(async () => status = (await Store.FlushAsync()).ToString());
                    if (choice is StoreChoice.Simulation) DrawFaults(this);
                }
            }
            EditorGUILayout.EndScrollView();
            static void DrawFaults(DataInspector context) {
                using var section = Section.Foldout("Data.Inspector.Faults", "Fixture tools", "Only the explicitly opened simulation fixture is changed.", open: false);
                if (!section.Open) return;
                EditorGUILayout.HelpBox("Injection closes the fixture. Reopen it to run recovery. Player data is never targeted.", MessageType.Info);
                if (GUILayout.Button("Corrupt primary")) context.Inject(".data", new byte[] { 1, 2, 3 });
                if (GUILayout.Button("Corrupt backup")) context.Inject(".data.bak", new byte[] { 1, 2, 3 });
                if (GUILayout.Button("Inject future schema")) context.Execute(async () => {
                    var snapshot = context.simulation.Status(context.selected); if (!snapshot.IsSuccess) throw new InvalidOperationException(snapshot.ToString());
                    var path = Path.Combine(context.simulation.DirectoryPath, context.selected.Id.ToString("N") + ".data");
                    await context.simulation.FlushAsync(); context.simulation.Dispose(); context.simulation = null; var envelope = Envelope.Unpack(File.ReadAllBytes(path), context.selected.Id); envelope.Schema = context.selected.CurrentSchema + 1; File.WriteAllBytes(path, envelope.Pack()); context.status = "Future schema injected. Reopen simulation.";
                });
                if (GUILayout.Button("Reset selected fixture slot")) context.Execute(async () => {
                    if (!EditorUtility.DisplayDialog("Reset fixture slot", "Archive the selected fixture bytes and commit Missing?", "Reset", "Cancel")) return;
                    var snapshot = context.simulation.Status(context.selected); context.status = (await context.simulation.ResetAsync(context.selected, snapshot.Version)).ToString(); context.ClearDraft();
                });
            }
        }
        private void Inject(string suffix, byte[] bytes) { Execute(async () => { var path = Path.Combine(simulation.DirectoryPath, selected.Id.ToString("N") + suffix); await simulation.FlushAsync(); simulation.Dispose(); simulation = null; Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllBytes(path, bytes); ClearDraft(); status = "Corruption injected. Reopen simulation."; }); }
        private async void Execute(Func<Task> operation) { busy = true; try { await operation(); } catch (Exception error) { status = error.ToString(); } finally { busy = false; Repaint(); } }
        private void ClearDraft() { draft?.Dispose(); draft = null; model = null; }
    }
}