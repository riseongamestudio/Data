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
namespace RiseOn.Data.Editor {
    internal sealed class DataSettingsProvider : SettingsProvider {
        private PropertyTree tree;
        private SectionRows keyRows = new();
        private DataSettings drawn;
        private DataSettings draftSettings;
        private CodeRename.Plan preview;
        private string previewSignature;
        private string message;
        private bool pageDrawn;
        private bool reloading;
        public override void OnActivate(string searchContext, UnityEngine.UIElements.VisualElement root) { reloading = false; AssemblyReloadEvents.beforeAssemblyReload += Reloading; }
        private void Reloading() { reloading = true; }
        internal DataSettingsProvider() : base("Project/RiseOn/Data", SettingsScope.Project) { label = "Data"; }
        [SettingsProvider] private static SettingsProvider Create() { return new DataSettingsProvider(); }
#if RISEON_DATA_CLOUD
        [MenuItem("RiseOn/Data/Local", priority = 1000)]
#else
        [MenuItem("RiseOn/Data", priority = 1000)]
#endif
        internal static void Open() { SettingsService.OpenProjectSettings("Project/RiseOn/Data"); }
        internal static void CreateAsset() { IssueService.RequireMutation();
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
                    if (EditorUtility.DisplayDialog("Unapplied Data catalog and preservation", "Apply writes the catalog and preservation. Renamed usages require Preview renames and Refactor on this page first. Discard restores only unapplied authoring edits; scripts and runtime settings are unchanged.", "Apply catalog and preservation", canDiscard ? "Discard unapplied edits" : "Keep unapplied edits")) ApplyAiAction("data.settings.apply");
                    else if (canDiscard) ApplyAiAction("data.catalog.discard");
                } catch (Exception error) { UnityEngine.Debug.LogException(error); }
            }
            pageDrawn = false; keyRows = new SectionRows(); tree?.Dispose(); tree = null; }
        public override void OnGUI(string searchContext) {
            pageDrawn = true;
            var settings = DataSettings.Current;
            using var page = SettingsPage.Begin();
            DebugModule.DrawIssues();
            if (message != null) EditorGUILayout.HelpBox(message, MessageType.Info);
            foreach (var issue in DataArtifacts.Issues()) issue.Draw();
            if (settings != null) {
                using (var section = Section.Foldout("Data.Boot", "Bootstrap", "Gameplay requires DataSdk.Boot. No Auth or network dependency.")) { if (section.Open && GUILayout.Button("Open Bootstrap")) { SettingsService.OpenProjectSettings("Project/RiseOn/Bootstrap"); GUIUtility.ExitGUI(); } }
            }
            DebugModule.Draw();
            if (settings == null) return;
            if (tree == null || drawn != settings) { keyRows = new SectionRows(); tree?.Dispose(); drawn = settings; if (draftSettings != null) UnityEngine.Object.DestroyImmediate(draftSettings); draftSettings = UnityEngine.Object.Instantiate(settings); tree = PropertyTree.Create(draftSettings); }
            EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(settings), draftSettings);
            tree.UpdateTree();
            using (var section = Section.Foldout("Data.Keys", "Keys", "Each key stores one whole object. Apply writes typed factories and link.xml.", buttons: 1, padded: false, onFold: (expanded, recursive) => {
                if (!recursive) return;
                foreach (var key in settings.keys) SessionState.SetBool("Data.Key." + key.guid, expanded);
                foreach (var property in tree.GetPropertyAtPath("keys").Children) Section.SetExpandedRecursively(property, expanded);
            }, showArrow: settings.keys.Count > 0)) {
                if (section.Button(0, SdfIconType.Plus, "Add a local slot")) { ApplyAiAction("data.keys.add", JsonUtility.ToJson(new DataRowInput { key = Guid.NewGuid().ToString("N"), symbol = "Slot" + (settings.keys.Count + 1) })); Changed(settings); }
                if (section.Open) {
                    var keys = settings.keys.ToArray();
                    keyRows.Draw(keys.Length, i => {
                        var index = i; var key = keys[i];
                        using (var row = Section.NamedFoldout("Data.Key." + key.guid, key.symbol, out var renamed, "Stable GUID identifies this model inside the whole save set.", listItem: true, onFold: (expanded, recursive) => {
                            if (recursive) Section.SetExpandedRecursively(tree.GetPropertyAtPath("keys").Children[index], expanded);
                        })) {
                            if (renamed != null) Run(() => {
                                var input = DataRowInput.From(key);
                                input.symbol = renamed;
                                ApplyAiAction("data.keys.update", JsonUtility.ToJson(input));
                                Changed(settings);
                            });
                            if (GUI.enabled && Event.current.type == EventType.ContextClick && row.Bar.Contains(Event.current.mousePosition)) {
                                var owner = tree;
                                var revision = Revision.Current();
                                var menu = new GenericMenu();
                                menu.AddItem(new GUIContent("Duplicate"), false, () => Duplicate(settings, key.guid, owner, revision));
                                menu.ShowAsContext(); Event.current.Use();
                            }
                            if (row.Open) {
                                var property = tree.GetPropertyAtPath("keys").Children[i];
                                EditorGUI.BeginChangeCheck();
                                property.Children["model"].Draw(new GUIContent("Model"));
                                property.Children["schema"].Draw(new GUIContent("Schema"));
                                property.Children["contract"].Draw(new GUIContent("Migration", "Concrete IDataContract<T> for migration and validation."));
                                // Whole-save-set runtime deliberately has no legacy import path.
                                if (EditorGUI.EndChangeCheck()) { tree.ApplyChanges(); ApplyAiAction("data.keys.update", JsonUtility.ToJson(DataRowInput.From(draftSettings.keys[i]))); Changed(settings); }
                                EditorGUILayout.SelectableLabel(key.guid, EditorStyles.miniLabel, GUILayout.Height(18));
                            }
                        }
                    }, "Add a key, then choose its concrete model type.", remove: i => {
                        var index = settings.keys.IndexOf(keys[i]);
                        if (index >= 0) Remove(this, settings, index);
                    }, removeTooltip: "Remove key after checking usages", marksFirstRow: true);
                    EditorGUILayout.HelpBox("Apply writes Assets/RiseOn/Data/Generated/DataKeys.g.cs and link.xml. Runtime always uses Newtonsoft JSON.", MessageType.Info);
                    if (GUILayout.Button("Preview renames")) Run(() => { preview = CodeRename.Preview(KeysType(), Renames(settings)); previewSignature = Signature(settings); message = preview.Paths.Count is 0 ? "No game usages need renaming." : string.Join("\n", preview.Paths); });
                    if (preview != null && GUILayout.Button("Refactor usages and apply catalog and preservation")) Run(() => {
                        if (previewSignature != Signature(settings)) throw new InvalidOperationException("Key edits changed. Preview again.");
                        ApplyAiAction("data.renames.apply", JsonUtility.ToJson(new DataRenameInput { items = Renames(settings).Select(pair => new DataRenamePair { from = pair.From, to = pair.To }).ToArray() })); preview = null; message = "Renamed usages and applied Data artifacts.";
                    });
                    if (GUILayout.Button("Apply catalog and preservation")) Run(() => { ApplyAiAction("data.settings.apply"); message = "Data keys and preservation artifacts applied."; });
                    if (!string.IsNullOrEmpty(settings.appliedAuthoring) && DataArtifacts.HasPending(settings) && GUILayout.Button("Discard unapplied catalog and preservation edits")) Run(() => { ApplyAiAction("data.catalog.discard"); preview = null; tree.UpdateTree(); });
                    if (settings.keys.Any(value => !string.IsNullOrEmpty(value.previousSymbol)) && GUILayout.Button("Undo applied rename and usages")) Run(() => {
                        if (DataArtifacts.HasPending(settings)) throw new InvalidOperationException("Apply or discard unapplied catalog edits before undoing an applied rename. For pending names, Preview and Refactor their usages first.");
                        if (!EditorUtility.DisplayDialog("Undo applied rename and usages", "Reverse the last applied key rename in the catalog and source usages? Apply or discard unapplied catalog edits first; pending names require Preview and Refactor. Boot settings are preserved. Review source changes separately from asset Undo.", "Undo rename and usages", "Cancel")) return;
                        ApplyAiAction("data.renames.undo");
                        preview = null;
                    });
                }
            }
            using (var section = Section.Foldout("Data.Security", "Security", "The whole-save-set profile. Binding is ON by default; root material is provisioned externally and is never generated or printed here.")) {
                if (section.Open) {
                    EditorGUI.BeginChangeCheck();
                    var bindToDevice = EditorGUILayout.Toggle(new GUIContent("Bind to device", "ON uses the platform identity in the local MAC; OFF keeps encryption/MAC but uses the portable local domain."), settings.bindToDevice);
                    var saveBudget = EditorGUILayout.DelayedIntField(new GUIContent("Save budget (bytes)", "Whole-set envelope ceiling, minimum 123 bytes, including metadata and authentication overhead."), settings.saveBudget);
                    EditorGUILayout.LabelField("Game ID", string.IsNullOrEmpty(settings.gameId) ? "Not configured" : settings.gameId, EditorStyles.miniLabel);
                    EditorGUILayout.LabelField("Key ID", string.IsNullOrEmpty(settings.keyId) ? "Not configured" : settings.keyId, EditorStyles.miniLabel);
                    using (new EditorGUI.DisabledScope(true)) EditorGUILayout.PasswordField("Root material", string.IsNullOrEmpty(settings.rootMaterialHex) ? "Not provisioned" : "Configured (hidden)");
                    if (EditorGUI.EndChangeCheck()) Run(() => ApplyAiAction(DataSecurityAction.Configure, JsonUtility.ToJson(new DataSecurityInput { bindToDevice = bindToDevice, saveBudget = saveBudget })));
                    if (GUILayout.Button("Initialize security IDs")) Run(() => {
                        ApplyAiAction("data.security.initialize");
                        message = "Security IDs initialized. Root material still requires approved external provisioning; it was not generated or logged.";
                    });
                    using (new EditorGUI.DisabledScope(!DataSecurityProvisioning.Available || !string.IsNullOrEmpty(settings.rootMaterialHex) || !DataSecurityPolicy.ValidIds(settings.gameId, settings.keyId) || settings.saveBudget < DataSecurityPolicy.MinimumBudget)) {
                        if (GUILayout.Button("Provision from approved Editor source")) Run(() => {
                            ApplyAiAction(DataSecurityAction.Provision);
                            message = "Root material provisioned (hidden). Review the profile, then apply the catalog.";
                        });
                    }
                    if (!DataSecurityProvisioning.Available && string.IsNullOrEmpty(settings.rootMaterialHex)) EditorGUILayout.HelpBox("Register an approved Editor provisioning source through DataSecurityProvisioning.Register, then Preview/Apply data.security.provision. No root values are accepted in AI input.", MessageType.Info);
                    if (!string.IsNullOrEmpty(settings.rootMaterialHex)) EditorGUILayout.HelpBox("Root material is hidden. Replacing it can make existing data unreadable; use the approved provisioning/recovery process.", MessageType.Warning);
                }
            }
            using (var section = Section.Foldout("Data.Simulation", "Simulation", "Explicit Library/RiseOn/DataSimulation store; never falls back from player data.")) {
                if (section.Open) { EditorGUILayout.HelpBox("Data Inspector uses the same queue and codec in an isolated fixture. Choose runtime explicitly to inspect a running game.", MessageType.Info); if (GUILayout.Button("Open Data Inspector")) DataInspector.Open(); }
            }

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
                    ApplyAiAction("data.keys.remove", JsonUtility.ToJson(new DataRemoveInput { key = key.guid })); context.Changed(settings); GUIUtility.ExitGUI();
                });
            }
        }
        private void Run(Action action) { try { action(); } catch (Exception error) when (error is not ExitGUIException) { message = error.ToString(); } }
        private void Changed(DataSettings settings) {
            preview = null;
            if (tree == null || draftSettings == null) return;
            EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(settings), draftSettings);
            tree.UpdateTree();
        }
        private void Duplicate(DataSettings settings, string guid, PropertyTree owner, string revision) {
            if (!pageDrawn || reloading || !GUI.enabled || !ReferenceEquals(tree, owner) || DataSettings.Current != settings || Revision.Current() != revision) return;
            var key = settings.keys.FirstOrDefault(value => value.guid == guid);
            if (key == null) return;
            Run(() => {
                var input = DataRowInput.From(key);
                input.key = Guid.NewGuid().ToString("N");
                var stem = key.symbol + "Copy";
                input.symbol = stem;
                for (var suffix = 2; settings.keys.Any(value => value.symbol == input.symbol); suffix++) input.symbol = stem + suffix;
                ApplyAiAction("data.keys.add", JsonUtility.ToJson(input));
                Changed(settings);
                SessionState.SetBool("Data.Key." + input.key, true);
            });
        }
        private static void ApplyAiAction(string id, string input = "{}") { var plan = IssueService.Preview(id, input); var result = IssueService.ApplyPlan(plan, plan.revision); if (result.status is not ("applied" or "noOp")) throw new InvalidOperationException(result.message ?? result.status); }

        private static Type KeysType() { return AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("RiseOn.Data.Generated.DataKeys")).FirstOrDefault(x => x != null) ?? throw new InvalidOperationException("Apply the initial catalog before renaming its usages."); }
        private static string Signature(DataSettings settings) { return string.Join("|", settings.keys.Select(x => x.guid + x.symbol + x.model + x.schema + x.contract + x.legacyImporter)); }

    }
}