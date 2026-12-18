﻿using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RiseOn.Core.Editor;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using Sirenix.Utilities.Editor;
using UnityEditor;
using UnityEngine;
namespace RiseOn.Data.Cloud.Editor {
    internal sealed class CloudSettingsProvider : SettingsProvider {
        private SectionRows keyRows = new();
        private PropertyTree tree;
        private DataCloudSettings drawn;
        private List<IssueDescriptor> issues;
        private List<CloudArtifacts.Reference> references;
        private string message;
        private bool pageDrawn;
        private bool reloading;
        private int pickRevision;
        private bool active;
        private void Reloading() { pickRevision++; active = false; reloading = true; }
        internal CloudSettingsProvider() : base("Project/RiseOn/Data/Cloud", SettingsScope.Project) { label = "Cloud"; }
        [SettingsProvider] private static SettingsProvider Create() { return new CloudSettingsProvider(); }
        [MenuItem("RiseOn/Data/Cloud", priority = 1001)] internal static void Open() { SettingsService.OpenProjectSettings("Project/RiseOn/Data/Cloud"); }
        internal static void OpenGoogleSetup() { GooglePlayGames.Editor.GPGSAndroidSetupUI.MenuItemFileGPGSAndroidSetup(); }
        internal static void OpenAppleSettings() { SettingsService.OpenProjectSettings("Project/Apple Build Settings"); }
        internal static void OpenBootSettings() { SettingsService.OpenProjectSettings("Project/RiseOn/Bootstrap"); }
        internal static void OpenAuthSettings() { SettingsService.OpenProjectSettings("Project/RiseOn/Auth"); }
        internal static void CreateAsset() { IssueService.RequireMutation(); if (DataCloudSettings.Current != null) return; Directory.CreateDirectory(Path.GetDirectoryName(DataCloudSettings.AssetPath)); var settings = ScriptableObject.CreateInstance<DataCloudSettings>(); settings.appliedAuthoring = CloudArtifacts.Authoring(settings); AssetDatabase.CreateAsset(settings, DataCloudSettings.AssetPath); AssetDatabase.SaveAssets(); }
        public override void OnActivate(string searchContext, UnityEngine.UIElements.VisualElement root) { pickRevision++; active = true; reloading = false; AssemblyReloadEvents.beforeAssemblyReload += Reloading; Refresh(); EditorApplication.projectChanged += Refresh; Undo.undoRedoPerformed += Refresh; }
        private void Refresh() { keyRows = new SectionRows(); issues = CloudValidation.Issues(EditorUserBuildSettings.activeBuildTarget); references = CloudArtifacts.References(); }
        public override void OnDeactivate() {
            pickRevision++; active = false;
            AssemblyReloadEvents.beforeAssemblyReload -= Reloading;
            var settings = DataCloudSettings.Current;
            if (pageDrawn && !reloading && CloudArtifacts.HasPending(settings)) {
                try {
                    var canDiscard = !string.IsNullOrEmpty(settings.appliedAuthoring);
                    if (EditorUtility.DisplayDialog("Unapplied Data.Cloud bindings", "Apply writes the bindings. Discard restores only unapplied binding edits; scripts, Boot, and simulation settings are unchanged.", "Apply bindings", canDiscard ? "Discard unapplied edits" : "Keep unapplied edits")) ApplyAction("data.cloud.settings.apply");
                    else if (canDiscard) ApplyAction("data.cloud.settings.discard");
                } catch (Exception error) { UnityEngine.Debug.LogException(error); }
            }
            pageDrawn = false; keyRows = new SectionRows(); drawn = null; EditorApplication.projectChanged -= Refresh; Undo.undoRedoPerformed -= Refresh; tree?.Dispose(); tree = null; }
        public override void OnGUI(string searchContext) {
            pageDrawn = true;
            using var page = SettingsPage.Begin();
            DebugModule.DrawIssues();
            if (message != null) EditorGUILayout.HelpBox(message, MessageType.Error);
            IssueDescriptor.Draw(issues ?? CloudValidation.Issues(EditorUserBuildSettings.activeBuildTarget));
            var settings = DataCloudSettings.Current;
            if (settings != null) {
                using (var section = Section.Foldout("DataCloud.Boot", "Bootstrap", "Sync after Data and Auth, before gameplay.")) { if (section.Open && GUILayout.Button("Open Bootstrap")) { ApplyExternal("data.cloud.boot-settings"); GUIUtility.ExitGUI(); } }
            }
            DebugModule.Draw();
            if (settings != null) {
                if (tree == null || drawn != settings) { tree?.Dispose(); drawn = settings; tree = PropertyTree.Create(settings); }
                tree.UpdateTree();
                using (var section = Section.Foldout("DataCloud.Keys", "Keys", "Legacy key bindings. Whole-save-set sync includes every Data catalog key; these bindings do not select its contents.", buttons: 1, padded: false, showArrow: settings.keys.Count > 0)) {
                    if (section.Button(0, SdfIconType.Plus, "Choose a Data key")) {
                        var choices = (references ?? CloudArtifacts.References()).Where(value => settings.keys.All(entry => entry.key != value.key.Id.ToString("N"))).ToArray();
                        var revision = pickRevision;
                        var rect = GUILayoutUtility.GetLastRect();
                        RiseOn.Core.Editor.SearchWindow.ChoiceSearchWindow.Open(rect, "Add cloud key", choices.Select(value => new RiseOn.Core.Editor.SearchWindow.SearchChoice<CloudArtifacts.Reference>(value.key.Name, value)), picked => {
                            if (!active || reloading || revision != pickRevision || settings != DataCloudSettings.Current) return;
                            Run(() => ApplyAction("data.cloud.settings.set", JsonUtility.ToJson(new CloudSetInput { key = picked.key.Id.ToString("N"), budget = 1, setBudget = true, addIfMissing = true })));
                        });
                    }
                    if (section.Open) {
                        // Bindings are a keyed set, not an execution order. SectionRows owns
                        // the alternating rows and remove affordance; actions still own writes.
                        var bindingKeys = settings.keys.Select(entry => entry.key).ToArray();
                        keyRows.Draw(settings.keys.Count, index => {
                            var entry = settings.keys[index]; var key = references?.FirstOrDefault(value => value.key.Id.ToString("N") == entry.key)?.key;
                            using (new EditorGUILayout.HorizontalScope()) {
                                GUILayout.Label(new GUIContent(key?.Name ?? "Removed Data key", entry.key), Section.CutLabel, GUILayout.MinWidth(0), GUILayout.ExpandWidth(true), GUILayout.Height(EditorGUIUtility.singleLineHeight));
                                GUILayout.Label(new GUIContent("Bytes", "Legacy per-key envelope budget. The whole-save-set budget is configured in Data settings."), GUILayout.Width(34));
                                var budget = EditorGUILayout.IntField(entry.budget, GUILayout.Width(70));
                                if (budget != entry.budget) Run(() => ApplyAction("data.cloud.settings.set", JsonUtility.ToJson(new CloudSetInput { key = entry.key, budget = budget, setBudget = true })));
                            }
                        }, "No legacy key bindings. Whole-save-set sync still includes every Data catalog key.", remove: index => {
                            if (settings != DataCloudSettings.Current || index < 0 || index >= bindingKeys.Length || index >= settings.keys.Count || settings.keys[index].key != bindingKeys[index]) return;
                            var key = bindingKeys[index];
                            Run(() => ApplyAction("data.cloud.settings.remove", JsonUtility.ToJson(new CloudRemoveInput { key = key })));
                        }, removeTooltip: "Remove binding and retain cloud files");
                        if (!string.IsNullOrEmpty(settings.appliedAuthoring) && CloudArtifacts.HasPending(settings) && GUILayout.Button("Discard unapplied binding edits")) { ApplyAction("data.cloud.settings.discard"); tree.UpdateTree(); }
                        if (GUILayout.Button("Apply bindings")) Run(() => { ApplyAction("data.cloud.settings.apply"); Refresh(); });
                        if (GUILayout.Button("Open Data catalog")) SettingsService.OpenProjectSettings("Project/RiseOn/Data");
                    }
                }
                using (new Section("Sync timing", "Synchronize the whole save set at an explicit safe checkpoint.")) {
                    EditorGUILayout.HelpBox("Local Save commits on this device. Call DataCloudSdk.SyncAsync at a safe checkpoint with gameplay mutation stopped. Update, reconnect and pause never send cloud data; pause may flush locally. Later or a view error can be retried explicitly. A canceled or failed retry keeps the deferred choice pending until reconciliation succeeds.", MessageType.Info);
                    var debounce = EditorGUILayout.FloatField("Legacy debounce (s)", settings.debounceSeconds);
                    if (debounce != settings.debounceSeconds) Run(() => ApplyAction("data.cloud.settings.set", JsonUtility.ToJson(new CloudSetInput { debounceSeconds = debounce, setDebounce = true })));
                    var maximum = EditorGUILayout.FloatField("Legacy maximum wait (s)", settings.maximumWaitSeconds);
                    if (maximum != settings.maximumWaitSeconds) Run(() => ApplyAction("data.cloud.settings.set", JsonUtility.ToJson(new CloudSetInput { maximumWaitSeconds = maximum, setMaximum = true })));
                    EditorGUILayout.HelpBox("Legacy timing values are retained for compatibility and validation; they do not schedule whole-save-set synchronization.", MessageType.Info);
                }
                using (var section = Section.Foldout("DataCloud.View", "Conflict View Custom", "Empty uses the native OS dialog; Editor simulates it with a UIDocument.")) {
                    if (section.Open) {
                        var prefab = (GameObject)EditorGUILayout.ObjectField("View Custom", settings.conflictViewPrefab, typeof(GameObject), false);
                        if (prefab != settings.conflictViewPrefab) Run(() => ApplyAction("data.cloud.settings.edit", JsonUtility.ToJson(new CloudEditInput { field = "conflictViewPrefab", value = prefab == null ? "" : AssetDatabase.GetAssetPath(prefab) })));
                        if (settings.conflictViewPrefab != null) {
                            var order = EditorGUILayout.IntField("Sorting order", settings.viewSortingOrder);
                            if (order != settings.viewSortingOrder) Run(() => ApplyAction("data.cloud.settings.edit", JsonUtility.ToJson(new CloudEditInput { field = "viewSortingOrder", value = order.ToString() })));
                        }
                    }
                }
                using (var section = Section.Foldout("DataCloud.Remote", "Remote setup", "Platform setup stays in the vendor's own settings.")) {
                    if (section.Open) { if (GUILayout.Button("Open Google setup")) ApplyExternal("data.cloud.google-settings"); if (GUILayout.Button("Open Apple settings")) ApplyExternal("data.cloud.apple-settings"); }
                }
                using (var section = Section.Foldout("DataCloud.Simulation", "Simulation", "Editor-only remote fixture. Authentication always comes from Auth simulation.")) {
                    if (section.Open) {
                        var simulationOrder = EditorGUILayout.IntField("Sorting order", settings.simulationSortingOrder);
                        if (simulationOrder != settings.simulationSortingOrder) Run(() => ApplyAction("data.cloud.settings.edit", JsonUtility.ToJson(new CloudEditInput { field = "simulationSortingOrder", value = simulationOrder.ToString() })));
                        var fixture = CloudSimulationSettings.instance;
                        ChoiceFieldUtility.Enum(new GUIContent("Network outcome"), fixture.scenario, picked => Run(() => ApplyAction("data.cloud.simulation.scenario", JsonUtility.ToJson(new CloudSimulationInput { scenario = picked.ToString() }))));
                        if (GUILayout.Button("Open Auth simulation")) ApplyExternal("data.cloud.auth-settings");
                        if (Application.isPlaying) {
                            if (GUILayout.Button("Add cloud copy from committed local save set")) RunAsync("data.cloud.simulation.seed", JsonUtility.ToJson(new CloudSimulationInput { key = Guid.Empty.ToString("N") }));
                            if (GUILayout.Button("Switch simulated iCloud identity")) RunAsync("data.cloud.simulation.identity");
                            EditorGUILayout.HelpBox("Add a whole-set cloud copy, edit local through Data Inspector, then Sync here to choose a whole version.", MessageType.Info);
                        }
                        if (Application.isPlaying && GUILayout.Button("Sync at safe checkpoint")) RunAsync("data.cloud.simulation.sync");
                        if (!Application.isPlaying && GUILayout.Button("Reset remote fixture")) RunAsync("data.cloud.simulation.reset");
                        EditorGUILayout.HelpBox("Library/RiseOn/DataCloudSimulation. Simulation does not prove cloud delivery to another device.", MessageType.Info);
                    }
                }
            }

        }
        private void Run(Action action) { try { action(); message = null; } catch (Exception error) { message = error.Message; } }
        private void ApplyAction(string id, string input = "{}") { var plan = IssueService.Preview(id, input); var result = IssueService.ApplyPlan(plan, plan.revision); if (result.status is not ("applied" or "noOp")) throw new InvalidOperationException(result.message ?? result.status); }
        private void ApplyExternal(string id) => ApplyAction(id);
        private async void RunAsync(string id, string input = "{}") {
            try { var plan = IssueService.Preview(id, input); var result = await IssueService.ApplyPlanAsync(plan, plan.revision); message = result.status is "applied" or "noOp" ? null : result.message ?? result.status; }
            catch (Exception error) { message = error.Message; }
        }

        private void Changed(DataCloudSettings settings) { tree?.UpdateTree(); Refresh(); }
    }
}