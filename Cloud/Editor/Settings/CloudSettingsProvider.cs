using System;
using System.Collections.Generic;
using System.IO;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Cloud.Editor {
    internal sealed class CloudSettingsProvider : SettingsProvider {
        private DataCloudSettings defaults; // shown while the project has no asset
        private List<IssueDescriptor> issues;
        private string message;
        internal CloudSettingsProvider() : base("Project/RiseOn/Data/Cloud", SettingsScope.Project) { label = "Cloud"; }
        [SettingsProvider] private static SettingsProvider Create() { return new CloudSettingsProvider(); }
        [MenuItem("RiseOn/Data/Cloud", priority = 1001)] internal static void Open() { SettingsService.OpenProjectSettings("Project/RiseOn/Data/Cloud"); }
        internal static void OpenGoogleSetup() { GooglePlayGames.Editor.GPGSAndroidSetupUI.MenuItemFileGPGSAndroidSetup(); }
        internal static void OpenAppleSettings() { SettingsService.OpenProjectSettings("Project/Apple Build Settings"); }
        internal static void OpenBootSettings() { SettingsService.OpenProjectSettings("Project/RiseOn/Bootstrap"); }
        internal static void OpenAuthSettings() { SettingsService.OpenProjectSettings("Project/RiseOn/Auth"); }
        internal static DataCloudSettings CreateAsset() {
            IssueService.RequireMutation();
            var settings = DataCloudSettings.Current;
            if (settings != null) return settings;
            Directory.CreateDirectory(Path.GetDirectoryName(DataCloudSettings.AssetPath));
            settings = ScriptableObject.CreateInstance<DataCloudSettings>();
            AssetDatabase.CreateAsset(settings, DataCloudSettings.AssetPath);
            AssetDatabase.SaveAssets();
            return settings;
        }
        public override void OnActivate(string searchContext, UnityEngine.UIElements.VisualElement root) {
            Refresh();
            EditorApplication.projectChanged += Refresh;
            Undo.undoRedoPerformed += Refresh;
        }
        public override void OnDeactivate() {
            EditorApplication.projectChanged -= Refresh;
            Undo.undoRedoPerformed -= Refresh;
            if (defaults != null) UnityEngine.Object.DestroyImmediate(defaults);
        }
        private void Refresh() { issues = null; }
        public override void OnGUI(string searchContext) {
            using var page = SettingsPage.Begin();
            DebugModule.DrawIssues();
            if (message != null) EditorGUILayout.HelpBox(message, MessageType.Error);
            IssueDescriptor.Draw(issues ??= CloudValidation.Issues(EditorUserBuildSettings.activeBuildTarget));
            RiseOn.Bootstrap.Editor.BootSettingsNavigation.DrawLink(DataCloudSdk.Boot, "Steps that require Data wait for this one too.");
            DebugModule.Draw();
            DrawSettings();
            using (var section = Section.Foldout("DataCloud.Remote", "Platform setup", "Saved Games and the iCloud container are set up in the vendors' own settings.")) {
                if (section.Open) {
                    if (GUILayout.Button("Open Google setup")) Act("data.cloud.google-settings");
                    if (GUILayout.Button("Open Apple settings")) Act("data.cloud.apple-settings");
                }
            }
            DrawSimulation();
        }
        private void DrawSettings() {
            var settings = DataCloudSettings.Current;
            if (settings == null) {
                if (defaults == null) {
                    defaults = ScriptableObject.CreateInstance<DataCloudSettings>();
                    defaults.hideFlags = HideFlags.HideAndDontSave;
                }
                settings = defaults;
            }
            var text = settings.text;
            var view = settings.customConflictView;
            var input = new CloudSettingsInput {
                title = text.title, message = text.message, thisDevice = text.thisDevice, cloud = text.cloud, later = text.later, unavailable = text.unavailable,
                restartTitle = text.restartTitle, restartMessage = text.restartMessage, restart = text.restart, closeMessage = text.closeMessage, close = text.close, reopen = text.reopen,
                uploadDelay = settings.uploadDelay, maximumUploadDelay = settings.maximumUploadDelay
            };
            EditorGUI.BeginChangeCheck();
            using (var section = Section.Foldout("DataCloud.Dialog", "Conflict dialog", "Shown when this device and the cloud have different progress.", open: true)) {
                if (section.Open) {
                    view = (DataCloudConflictView)EditorGUILayout.ObjectField(new GUIContent("Custom Conflict View", "Empty uses the built-in view, the platform's native dialog."), view, typeof(DataCloudConflictView), false);
                    if (view == null) EditorGUILayout.HelpBox("Empty uses the built-in view, the platform's native dialog.", MessageType.None);
                    input.title = EditorGUILayout.DelayedTextField("Title", input.title);
                    input.message = EditorGUILayout.DelayedTextField("Message", input.message);
                    input.thisDevice = EditorGUILayout.DelayedTextField("This device", input.thisDevice);
                    input.cloud = EditorGUILayout.DelayedTextField("Cloud", input.cloud);
                    input.later = EditorGUILayout.DelayedTextField("Later", input.later);
                    input.unavailable = EditorGUILayout.DelayedTextField("Unreadable save", input.unavailable);
                }
            }
            using (var section = Section.Foldout("DataCloud.Account", "Account change", "When another account signs in while the game runs. Signing out changes nothing.", open: true)) {
                if (section.Open) {
                    ChoiceFieldUtility.Enum(new GUIContent("Then", "Restart: a dialog with a single button, after which the app opens with the other account's save. Game Handles: the game goes on until it calls DataCloudSdk.SyncAsync.")
                                          , settings.accountChange, picked => Act(DataCloudSettingsAction.Set, ActionInput.Serialize(new CloudSettingsInput { accountChange = picked })));
                    if (settings.accountChange is AccountChange.Restart) {
                        input.restartTitle = EditorGUILayout.DelayedTextField("Title", input.restartTitle);
                        input.restartMessage = EditorGUILayout.DelayedTextField("Message (Android)", input.restartMessage);
                        input.restart = EditorGUILayout.DelayedTextField("Button (Android)", input.restart);
                        input.closeMessage = EditorGUILayout.DelayedTextField(new GUIContent("Message (iOS)", "iOS lets no app restart itself, so the button closes the game and the player opens it again."), input.closeMessage);
                        input.close = EditorGUILayout.DelayedTextField("Button (iOS)", input.close);
                        input.reopen = EditorGUILayout.DelayedTextField(new GUIContent("Notification (iOS)", "Comes right after the game closed and opens it when tapped. Only players who already allowed notifications see it."), input.reopen);
                    }
                }
            }
            using (var section = Section.Foldout("DataCloud.Upload", "Upload", "Progress uploads by itself after saves.", open: true)) {
                if (section.Open) {
                    input.uploadDelay = Mathf.Max(1, EditorGUILayout.DelayedFloatField(new GUIContent("Delay after a save (s)"), input.uploadDelay.Value));
                    input.maximumUploadDelay = Mathf.Max(1, EditorGUILayout.DelayedFloatField(new GUIContent("Longest delay (s)", "A game that saves all the time still uploads at least this often."), input.maximumUploadDelay.Value));
                }
            }
            if (EditorGUI.EndChangeCheck()) {
                input.customConflictView = view == null ? "" : AssetDatabase.GetAssetPath(view);
                Act(DataCloudSettingsAction.Set, ActionInput.Serialize(input));
            }
        }
        private void DrawSimulation() {
            using var section = Section.Foldout("DataCloud.Simulation", "Simulation", "A pretend cloud for Play mode, kept in UserSettings/RiseOn/DataCloudSimulation.");
            if (!section.Open) return;
            ChoiceFieldUtility.Enum(new GUIContent("Scenario"), CloudSimulationSettings.instance.scenario,
                picked => Act("data.cloud.simulation.scenario", ActionInput.Serialize(new CloudScenarioInput { scenario = picked })));
            if (Application.isPlaying) {
                if (GUILayout.Button("Newer progress from another device")) Act("data.cloud.simulation.newer");
                if (GUILayout.Button("Conflict with another device")) Act("data.cloud.simulation.conflict");
            } else if (GUILayout.Button("Clear simulated cloud")) Act("data.cloud.simulation.clear");
            if (GUILayout.Button("Open Auth simulation")) Act("data.cloud.auth-settings");
        }
        private void Act(string id, string input = "{}") {
            try {
                var plan = IssueService.Preview(id, input);
                var result = IssueService.ApplyPlan(plan, plan.revision);
                message = result.status is "applied" or "noOp" ? null : result.message ?? result.status;
            } catch (Exception error) when (error is not ExitGUIException) { message = error.Message; }
            Refresh();
        }
    }
}