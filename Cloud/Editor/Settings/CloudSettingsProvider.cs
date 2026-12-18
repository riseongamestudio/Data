using System;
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
        private PropertyTree tree;
        private readonly SectionRows keyRows = new();
        private DataCloudSettings drawn;
        private List<SettingsIssue> issues;
        private List<CloudArtifacts.Reference> references;
        private string message;
        private Guid simulationKey;
        private Vector2 scroll;
        private bool pageDrawn;
        private bool reloading;
        private void Reloading() { reloading = true; }
        internal CloudSettingsProvider() : base("Project/RiseOn/Data/Cloud", SettingsScope.Project) { label = "Cloud"; }
        [SettingsProvider] private static SettingsProvider Create() { return new CloudSettingsProvider(); }
        [MenuItem("RiseOn/Data/Cloud", priority = 100)] internal static void Open() { SettingsService.OpenProjectSettings("Project/RiseOn/Data/Cloud"); }
        internal static void CreateAsset() { if (DataCloudSettings.Current != null) return; Directory.CreateDirectory(Path.GetDirectoryName(DataCloudSettings.AssetPath)); var settings = ScriptableObject.CreateInstance<DataCloudSettings>(); settings.appliedAuthoring = CloudArtifacts.Authoring(settings); AssetDatabase.CreateAsset(settings, DataCloudSettings.AssetPath); AssetDatabase.SaveAssets(); }
        public override void OnActivate(string searchContext, UnityEngine.UIElements.VisualElement root) { reloading = false; AssemblyReloadEvents.beforeAssemblyReload += Reloading; Refresh(); EditorApplication.projectChanged += Refresh; Undo.undoRedoPerformed += Refresh; }
        private void Refresh() { issues = CloudValidation.Issues(EditorUserBuildSettings.activeBuildTarget); references = CloudArtifacts.References(); }
        public override void OnDeactivate() {
            AssemblyReloadEvents.beforeAssemblyReload -= Reloading;
            var settings = DataCloudSettings.Current;
            if (pageDrawn && !reloading && CloudArtifacts.HasPending(settings)) {
                try {
                    var canDiscard = !string.IsNullOrEmpty(settings.appliedAuthoring);
                    if (EditorUtility.DisplayDialog("Unapplied Data.Cloud bindings", "Apply writes the bindings. Discard restores only unapplied binding edits; scripts, Boot, and simulation settings are unchanged.", "Apply bindings", canDiscard ? "Discard unapplied edits" : "Keep unapplied edits")) CloudArtifacts.Apply(settings);
                    else if (canDiscard) CloudArtifacts.Discard(settings);
                } catch (Exception error) { UnityEngine.Debug.LogException(error); }
            }
            pageDrawn = false; EditorApplication.projectChanged -= Refresh; Undo.undoRedoPerformed -= Refresh; tree?.Dispose(); tree = null; }
        public override void OnGUI(string searchContext) {
            pageDrawn = true;
            var previous = EditorGUIUtility.labelWidth; EditorGUIUtility.labelWidth = Mathf.Min(130, EditorGUIUtility.currentViewWidth * .4f);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            DebugModule.DrawIssues();
            if (message != null) EditorGUILayout.HelpBox(message, MessageType.Error);
            SettingsIssue.Draw(issues ?? CloudValidation.Issues(EditorUserBuildSettings.activeBuildTarget));
            DebugModule.Draw();
            var settings = DataCloudSettings.Current;
            if (settings != null) {
                if (tree == null || drawn != settings) { tree?.Dispose(); drawn = settings; tree = PropertyTree.Create(settings); }
                tree.UpdateTree();
                const string keysTooltip = "References the Data catalog. Removing a binding retains its cloud file.";
                using (var section = settings.keys.Count == 0
                    ? new Section("Keys", keysTooltip, buttons: 1, padded: false, barOnly: true)
                    : Section.Foldout("DataCloud.Keys", "Keys", keysTooltip, buttons: 1, padded: false)) {
                    if (section.Button(0, SdfIconType.Plus, "Choose a Data key")) {
                        var choices = (references ?? CloudArtifacts.References()).Where(value => settings.keys.All(entry => entry.key != value.key.Id.ToString("N"))).ToArray();
                        var rect = GUILayoutUtility.GetLastRect();
                        RiseOn.Core.Editor.SearchWindow.ChoiceSearchWindow.Open(rect, "Add cloud key", choices.Select(value => new RiseOn.Core.Editor.SearchWindow.SearchChoice<CloudArtifacts.Reference>(value.key.Name, value)), picked => { Undo.RecordObject(settings, "Add cloud key"); settings.keys.Add(new CloudSlotSettings { key = picked.key.Id.ToString("N") }); Changed(settings); });
                    }
                    if (section.Open) {
                        keyRows.Draw(settings.keys.Count, i => {
                            var entry = settings.keys[i]; var key = references?.FirstOrDefault(value => value.key.Id.ToString("N") == entry.key)?.key;
                            using (new EditorGUILayout.HorizontalScope()) {
                                GUILayout.Label(new GUIContent(key?.Name ?? "Removed Data key", entry.key), new GUIStyle(EditorStyles.label) { clipping = TextClipping.Ellipsis }, GUILayout.MinWidth(0), GUILayout.ExpandWidth(true), GUILayout.Height(EditorGUIUtility.singleLineHeight));
                                GUILayout.Label(new GUIContent("Bytes", "Measured whole-envelope byte budget."), GUILayout.Width(34));
                                var budget = EditorGUILayout.IntField(entry.budget, GUILayout.Width(70));
                                if (budget != entry.budget) { Undo.RecordObject(settings, "Change cloud budget"); entry.budget = budget; Changed(settings); }
                            }
                        }, "Choose Data keys to sync. Unselected keys stay local.", (from, to) => {
                            Undo.RecordObject(settings, "Reorder cloud bindings"); var entry = settings.keys[from]; settings.keys.RemoveAt(from); settings.keys.Insert(to, entry); Changed(settings);
                        }, i => { Undo.RecordObject(settings, "Remove cloud binding"); settings.keys.RemoveAt(i); Changed(settings); }, "Remove binding and retain cloud files");
                    }
                }
                using (var section = Section.Foldout("DataCloud.Sync", "Sync policy", "Checkpoint scheduling and binding publication.")) {
                    if (section.Open) {
                        Draw(tree, "debounceSeconds", "Debounce (s)"); Draw(tree, "maximumWaitSeconds", "Maximum wait (s)");
                        EditorGUILayout.HelpBox("Zero delay sends the latest committed copy on the next update. Set both delays for the game's checkpoint policy; the vendors specify no universal save interval.", MessageType.Info);
                        if (!string.IsNullOrEmpty(settings.appliedAuthoring) && CloudArtifacts.HasPending(settings) && GUILayout.Button("Discard unapplied binding edits")) { CloudArtifacts.Discard(settings); tree.UpdateTree(); }
                        if (GUILayout.Button("Apply bindings")) Run(() => { CloudArtifacts.Apply(settings); Refresh(); });
                        if (GUILayout.Button("Open Data catalog")) SettingsService.OpenProjectSettings("Project/RiseOn/Data");
                    }
                }
                using (var section = Section.Foldout("DataCloud.View", "Conflict view", "Empty uses the native OS dialog; Editor simulates it with a UIDocument.")) {
                    if (section.Open) { Draw(tree, "conflictViewPrefab", "Custom"); if (settings.conflictViewPrefab != null) Draw(tree, "viewSortingOrder", "Sorting order"); }
                }
                using (var section = Section.Foldout("DataCloud.Remote", "Remote setup", "Platform setup stays in the vendor's own settings.")) {
                    if (section.Open) { if (GUILayout.Button("Open Google setup")) GooglePlayGames.Editor.GPGSAndroidSetupUI.MenuItemFileGPGSAndroidSetup(); if (GUILayout.Button("Open Apple settings")) SettingsService.OpenProjectSettings("Project/Apple Build Settings"); }
                }
                using (var section = Section.Foldout("DataCloud.Boot", "Bootstrap", "Sync after Data and Auth, before gameplay.")) { if (section.Open && GUILayout.Button("Configure startup")) SettingsService.OpenProjectSettings("Project/RiseOn/Bootstrapper"); }
                using (var section = Section.Foldout("DataCloud.Simulation", "Simulation", "Editor-only remote fixture. Authentication always comes from Auth simulation.")) {
                    if (section.Open) {
                        Draw(tree, "simulationSortingOrder", "Sorting order");
                        var fixture = CloudSimulationSettings.instance;
                        ChoiceFieldUtils.Enum(new GUIContent("Network outcome"), fixture.scenario, picked => { Undo.RecordObject(fixture, "Change cloud simulation"); fixture.scenario = picked; fixture.Store(); CloudSimulation.current?.NotifyReconnect(); });
                        if (GUILayout.Button("Open Auth simulation")) SettingsService.OpenProjectSettings("Project/RiseOn/Auth");
                        if (Application.isPlaying && settings.keys.Count > 0) {
                            var selected = (references ?? CloudArtifacts.References()).Where(value => settings.keys.Any(entry => entry.key == value.key.Id.ToString("N"))).ToArray();
                            ChoiceFieldUtils.Value(new GUIContent("Fixture key"), selected.Select(value => (value.key.Name, value.key.Id)).ToArray(), simulationKey, value => simulationKey = value);
                            if (GUILayout.Button("Add cloud copy from committed local")) Seed(this);
                            if (GUILayout.Button("Switch simulated iCloud identity")) CloudSimulation.current?.SwitchIdentity();
                            EditorGUILayout.HelpBox("Add a cloud copy, edit local through Data Inspector, then Sync here to test choosing a whole version.", MessageType.Info);
                        }
                        if (Application.isPlaying && GUILayout.Button("Sync at safe checkpoint")) Run(() => { _ = DataCloudSdk.SyncAsync(); });
                        if (!Application.isPlaying && GUILayout.Button("Reset remote fixture")) Run(CloudSimulation.Reset);
                        EditorGUILayout.HelpBox("Library/RiseOn/DataCloudSimulation. Simulation does not prove cloud delivery to another device.", MessageType.Info);
                    }
                }
                if (tree.ApplyChanges()) Changed(settings);
            }
            EditorGUILayout.EndScrollView(); EditorGUIUtility.labelWidth = previous;
            static async void Seed(CloudSettingsProvider context) { try { await CloudSimulation.SeedAsync(context.simulationKey); context.message = null; } catch (Exception error) { context.message = error.Message; } }
            static void Draw(PropertyTree tree, string property, string label) { tree.GetPropertyAtPath(property).Draw(new GUIContent(label)); }
        }
        private void Run(Action action) { try { action(); message = null; } catch (Exception error) { message = error.Message; } }
        private void Changed(DataCloudSettings settings) { EditorUtility.SetDirty(settings); DeferredSave.Request(settings); tree?.UpdateTree(); Refresh(); }
    }
}