using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RiseOn.Utils.Editor;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using Sirenix.Utilities.Editor;
using UnityEditor;
using UnityEngine;
namespace RiseOn.Data.Editor {
    internal sealed class DataSettingsProvider : SettingsProvider {
        private PropertyTree tree;
        private DataSettings drawn;
        private CodeRename.Plan preview;
        private string previewSignature;
        private string message;
        private Vector2 scroll;
        private bool pageDrawn;
        private bool reloading;
        public override void OnActivate(string searchContext, UnityEngine.UIElements.VisualElement root) { reloading = false; AssemblyReloadEvents.beforeAssemblyReload += Reloading; }
        private void Reloading() { reloading = true; }
        internal DataSettingsProvider() : base("Project/RiseOn/Data", SettingsScope.Project) { label = "Data"; }
        [SettingsProvider] private static SettingsProvider Create() { return new DataSettingsProvider(); }
        [MenuItem("RiseOn/Data/Settings")] internal static void Open() { SettingsService.OpenProjectSettings("Project/RiseOn/Data"); }
        internal static void CreateAsset() {
            if (DataSettings.Current != null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(DataSettings.AssetPath));
            var settings = ScriptableObject.CreateInstance<DataSettings>(); settings.appliedAuthoring = DataArtifacts.Authoring(settings); AssetDatabase.CreateAsset(settings, DataSettings.AssetPath); AssetDatabase.SaveAssets();
        }
        public override void OnDeactivate() {
            AssemblyReloadEvents.beforeAssemblyReload -= Reloading;
            var settings = DataSettings.Current;
            if (pageDrawn && !reloading && DataArtifacts.HasPending(settings)) {
                try {
                    var canDiscard = !string.IsNullOrEmpty(settings.appliedAuthoring);
                    if (EditorUtility.DisplayDialog("Unapplied Data catalog and preservation", "Apply writes the catalog and preservation. Renamed usages require Preview renames and Refactor on this page first. Discard restores only unapplied authoring edits; scripts and runtime settings are unchanged.", "Apply catalog and preservation", canDiscard ? "Discard unapplied edits" : "Keep unapplied edits")) DataArtifacts.Apply(settings);
                    else if (canDiscard) DataArtifacts.Discard(settings);
                } catch (Exception error) { UnityEngine.Debug.LogException(error); }
            }
            pageDrawn = false; tree?.Dispose(); tree = null; }
        public override void OnGUI(string searchContext) {
            pageDrawn = true;
            var settings = DataSettings.Current;
            var previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Min(135, EditorGUIUtility.currentViewWidth * .4f);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            DebugModule.DrawIssues();
            if (message != null) EditorGUILayout.HelpBox(message, MessageType.Info);
            foreach (var issue in DataArtifacts.Issues()) issue.Draw();
            DebugModule.Draw();
            if (settings == null) { EditorGUILayout.EndScrollView(); EditorGUIUtility.labelWidth = previousLabelWidth; return; }
            if (tree == null || drawn != settings) { tree?.Dispose(); drawn = settings; tree = PropertyTree.Create(settings); }
            tree.UpdateTree();
            using (var section = Section.Foldout("Data.Keys", "Keys", "Each key stores one whole object. Apply writes typed factories and link.xml.", buttons: 1, onFold: (expanded, recursive) => {
                if (!recursive) return;
                foreach (var key in settings.keys) SessionState.SetBool("Data.Key." + key.guid, expanded);
                foreach (var property in tree.GetPropertyAtPath("keys").Children) Section.SetExpandedRecursively(property, expanded);
            })) {
                if (section.Button(0, SdfIconType.Plus, "Add a local slot")) { Undo.RecordObject(settings, "Add Data key"); settings.keys.Add(new DataSlotSettings { symbol = "Slot" + (settings.keys.Count + 1) }); Changed(settings); }
                if (section.Open) {
                    if (settings.keys.Count is 0) EditorGUILayout.HelpBox("Add a key, then choose its concrete model type.", MessageType.Info);
                    for (var i = 0; i < settings.keys.Count; i++) {
                        var index = i; var key = settings.keys[i];
                        using (var row = Section.Foldout("Data.Key." + key.guid, key.symbol, "GUID preserves file identity when the symbol changes.", buttons: 1, onFold: (expanded, recursive) => {
                            if (recursive) Section.SetExpandedRecursively(tree.GetPropertyAtPath("keys").Children[index], expanded);
                        })) {
                            if (row.Button(0, SdfIconType.X, "Remove key after checking usages")) Remove(this, settings, index);
                            if (row.Open) {
                                var property = tree.GetPropertyAtPath("keys").Children[i];
                                EditorGUI.BeginChangeCheck();
                                property.Children["symbol"].Draw(new GUIContent("Name"));
                                property.Children["model"].Draw(new GUIContent("Model"));
                                property.Children["schema"].Draw(new GUIContent("Schema"));
                                property.Children["contract"].Draw(new GUIContent("Migration", "Concrete IDataContract<T> for migration and validation."));
                                property.Children["legacyImporter"].Draw(new GUIContent("Legacy importer"));
                                if (EditorGUI.EndChangeCheck()) { tree.ApplyChanges(); Changed(settings); }
                                EditorGUILayout.SelectableLabel(key.guid, EditorStyles.miniLabel, GUILayout.Height(18));
                            }
                        }
                    }
                    EditorGUILayout.HelpBox("Apply writes Assets/RiseOn/Data/Generated/DataKeys.g.cs and link.xml. Runtime always uses Newtonsoft JSON.", MessageType.Info);
                    if (GUILayout.Button("Preview renames")) Run(() => { preview = CodeRename.Preview(KeysType(), Renames(settings)); previewSignature = Signature(settings); message = preview.Paths.Count is 0 ? "No game usages need renaming." : string.Join("\n", preview.Paths); });
                    if (preview != null && GUILayout.Button("Refactor usages and apply catalog and preservation")) Run(() => {
                        if (previewSignature != Signature(settings)) throw new InvalidOperationException("Key edits changed. Preview again.");
                        DataArtifacts.Refactor(settings, preview); preview = null; message = "Renamed usages and applied Data artifacts.";
                    });
                    if (GUILayout.Button("Apply catalog and preservation")) Run(() => { DataArtifacts.Apply(settings); message = "Data keys and preservation artifacts applied."; });
                    if (!string.IsNullOrEmpty(settings.appliedAuthoring) && DataArtifacts.HasPending(settings) && GUILayout.Button("Discard unapplied catalog and preservation edits")) Run(() => { DataArtifacts.Discard(settings); preview = null; tree.UpdateTree(); });
                    if (settings.keys.Any(value => !string.IsNullOrEmpty(value.previousSymbol)) && GUILayout.Button("Undo applied rename and usages")) Run(() => {
                        if (DataArtifacts.HasPending(settings)) throw new InvalidOperationException("Apply or discard unapplied catalog edits before undoing an applied rename. For pending names, Preview and Refactor their usages first.");
                        if (!EditorUtility.DisplayDialog("Undo applied rename and usages", "Reverse the last applied key rename in the catalog and source usages? Apply or discard unapplied catalog edits first; pending names require Preview and Refactor. Boot settings are preserved. Review source changes separately from asset Undo.", "Undo rename and usages", "Cancel")) return;
                        if (settings.keys.Any(x => x.previousSymbol != null && x.previousSymbol.Length > 0)) {
                            var renames = settings.keys.Where(x => !string.IsNullOrEmpty(x.previousSymbol) && x.previousSymbol != x.appliedSymbol).Select(x => (x.appliedSymbol, x.previousSymbol)).ToArray();
                            var reverse = CodeRename.Preview(KeysType(), renames); message = "Reverse refactor: " + string.Join(", ", reverse.Paths);
                            DataArtifacts.Refactor(settings, reverse, true);
                        } else { Undo.RecordObject(settings, "Revert Data names"); foreach (var key in settings.keys.Where(x => !string.IsNullOrEmpty(x.appliedSymbol))) key.symbol = key.appliedSymbol; Changed(settings); }
                        preview = null;
                    });
                }
            }
            using (var section = Section.Foldout("Data.Boot", "Boot", "Gameplay requires DataSdk.Boot. No Auth or network dependency.", onFold: (expanded, recursive) => { if (recursive) Section.SetExpandedRecursively(tree.GetPropertyAtPath("boot"), expanded); })) { if (section.Open) tree.GetPropertyAtPath("boot").Draw(new GUIContent("Local preload")); }
            using (var section = Section.Foldout("Data.Simulation", "Simulation", "Explicit Library/RiseOn/DataSimulation store; never falls back from player data.")) {
                if (section.Open) { EditorGUILayout.HelpBox("Data Inspector uses the same queue and codec in an isolated fixture. Choose runtime explicitly to inspect a running game.", MessageType.Info); if (GUILayout.Button("Open Data Inspector")) DataInspector.Open(); }
            }
            if (tree.ApplyChanges()) Changed(settings);
            EditorGUILayout.EndScrollView(); EditorGUIUtility.labelWidth = previousLabelWidth;
            static (string From, string To)[] Renames(DataSettings settings) { return settings.keys.Where(x => !string.IsNullOrEmpty(x.appliedSymbol) && x.appliedSymbol != x.symbol).Select(x => (x.appliedSymbol, x.symbol)).ToArray(); }
            static void Remove(DataSettingsProvider context, DataSettings settings, int index) {
                context.Run(() => {
                    var key = settings.keys[index];
                    if (!string.IsNullOrEmpty(key.appliedSymbol)) {
                        var plan = CodeRename.Preview(KeysType(), new[] { (key.appliedSymbol, "RemovedDataSlot_" + key.guid) });
                        var usages = plan.Paths.Where(path => !string.Equals(Path.GetFullPath(path), Path.GetFullPath(DataArtifacts.SourcePath), StringComparison.OrdinalIgnoreCase)).ToArray();
                        if (usages.Length > 0) { context.message = "Remove these usages first:\n" + string.Join("\n", usages); return; }
                    }
                    if (!EditorUtility.DisplayDialog("Remove Data key", "Remove this catalog key? Existing local files are retained.", "Remove", "Cancel")) return;
                    Undo.RecordObject(settings, "Remove Data key"); settings.keys.RemoveAt(index); context.Changed(settings); GUIUtility.ExitGUI();
                });
            }
        }
        private void Run(Action action) { try { action(); } catch (Exception error) when (error is not ExitGUIException) { message = error.ToString(); } }
        private void Changed(DataSettings settings) { EditorUtility.SetDirty(settings); DeferredSave.Request(settings); preview = null; tree?.UpdateTree(); }
        private static Type KeysType() { return AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("RiseOn.Data.Generated.DataKeys")).FirstOrDefault(x => x != null) ?? throw new InvalidOperationException("Apply the initial catalog before renaming its usages."); }
        private static string Signature(DataSettings settings) { return string.Join("|", settings.keys.Select(x => x.guid + x.symbol + x.model + x.schema + x.contract + x.legacyImporter)); }

    }
}