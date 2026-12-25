using System;
using System.Collections.Generic;
using RiseOn.Core.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Cloud.Editor {
    [InitializeOnLoad]
    internal static class DataCloudAiRegistration {
        static DataCloudAiRegistration() {
            var actions = new List<ICoreAction>();
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudSettingsAction(DataCloudSettingsAction.Create), actions);
            ProviderRegistry.Register<CloudSettingsInput>(new DataCloudSettingsAction(DataCloudSettingsAction.Set), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudExternalAction("data.cloud.google-settings", CloudSettingsProvider.OpenGoogleSetup), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudExternalAction("data.cloud.apple-settings", CloudSettingsProvider.OpenAppleSettings), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudExternalAction("data.cloud.boot-settings", CloudSettingsProvider.OpenBootSettings), actions);
            ProviderRegistry.Register<EmptyActionInput>(new DataCloudExternalAction("data.cloud.auth-settings", CloudSettingsProvider.OpenAuthSettings), actions);
            ProviderRegistry.Register(new DataCloudIssueProvider(), actions.ToArray());
        }
    }
    internal sealed class DataCloudIssueProvider : IIssueProvider {
        public string Id => "data.cloud";
        public string DisplayName => "RiseOn Data Cloud";
        public IEnumerable<IssueDescriptor> Collect(IssueCollectContext context) => CloudValidation.Issues(context.Target == BuildTarget.NoTarget ? EditorUserBuildSettings.activeBuildTarget : context.Target);
    }

    // An absent member keeps the current value.
    [Serializable] internal sealed class CloudSettingsInput {
        public string customConflictView;
        public string title;
        public string message;
        public string thisDevice;
        public string cloud;
        public string later;
        public string unavailable;
        public string restartTitle;
        public string restartMessage;
        public string restart;
        public string closeMessage;
        public string close;
        public string reopen;
        public AccountChange? accountChange;
        public float? uploadDelay;
        public float? maximumUploadDelay;

        internal void Validate() {
            foreach (var word in new[] { title, message, thisDevice, cloud, later, unavailable, restartTitle, restartMessage, restart, closeMessage, close, reopen })
                ActionInput.Require(word == null || !string.IsNullOrWhiteSpace(word), "Dialog words cannot be empty.");
            ActionInput.Require(!(uploadDelay < 1) && !(maximumUploadDelay < 1), "Upload delays are at least 1 second.");
            ActionInput.Require(string.IsNullOrEmpty(customConflictView) || LoadView() != null, "customConflictView is the path of a prefab with a DataCloudConflictView on its root, or empty for the native dialog.");
        }
        internal DataCloudConflictView LoadView() {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(customConflictView);
            return prefab == null ? null : prefab.GetComponent<DataCloudConflictView>();
        }
    }

    internal sealed class DataCloudSettingsAction : ICoreAction {
        internal const string Create = "data.cloud.settings.create";
        internal const string Set = "data.cloud.settings.set";
        public ActionDescriptor Descriptor { get; }
        internal DataCloudSettingsAction(string id) {
            Descriptor = new ActionDescriptor {
                id = id, kind = ActionKind.Mutation, undo = true, requiresRequestId = id == Create,
                description = id == Create ? "Create the optional Data.Cloud settings asset with the default values" : "Set the conflict view, dialog words, what an account change does and upload delays; absent members are kept",
                sideEffects = "Creates or edits the Data.Cloud settings asset"
            };
        }
        public ActionPlan Preview(string inputJson) {
            if (Descriptor.id == Create) ActionInput.Parse<EmptyActionInput>(inputJson);
            else Read(inputJson);
            return new ActionPlan { actionId = Descriptor.id, inputJson = inputJson ?? "{}", revision = Revision.Current() };
        }
        public ActionResult Apply(ActionPlan plan, string expectedRevision) {
            if (plan == null || plan.actionId != Descriptor.id || plan.revision != expectedRevision || plan.revision != Revision.Current())
                return new ActionResult { status = "stalePlan", errorCode = "stalePlan" };
            var settings = DataCloudSettings.Current;
            if (Descriptor.id == Create) {
                if (settings != null) return new ActionResult { status = "noOp" };
                CloudSettingsProvider.CreateAsset();
            } else {
                var input = Read(plan.inputJson);
                if (!Changes(input, settings)) return new ActionResult { status = "noOp" };
                IssueService.RequireMutation();
                if (settings == null) settings = CloudSettingsProvider.CreateAsset();
                else Undo.RecordObject(settings, "Set Data.Cloud settings");
                Write(input, settings);
                EditorUtility.SetDirty(settings);
                DeferredSave.Request(settings);
            }
            return new ActionResult { status = "applied", changed = true, undo = true };
        }
        private static CloudSettingsInput Read(string json) {
            var input = ActionInput.Parse<CloudSettingsInput>(json);
            input.Validate();
            return input;
        }
        private static void Write(CloudSettingsInput input, DataCloudSettings settings) {
            if (input.customConflictView != null) settings.customConflictView = input.customConflictView.Length == 0 ? null : input.LoadView();
            var text = settings.text;
            text.title = input.title ?? text.title;
            text.message = input.message ?? text.message;
            text.thisDevice = input.thisDevice ?? text.thisDevice;
            text.cloud = input.cloud ?? text.cloud;
            text.later = input.later ?? text.later;
            text.unavailable = input.unavailable ?? text.unavailable;
            text.restartTitle = input.restartTitle ?? text.restartTitle;
            text.restartMessage = input.restartMessage ?? text.restartMessage;
            text.restart = input.restart ?? text.restart;
            text.closeMessage = input.closeMessage ?? text.closeMessage;
            text.close = input.close ?? text.close;
            text.reopen = input.reopen ?? text.reopen;
            settings.accountChange = input.accountChange ?? settings.accountChange;
            settings.uploadDelay = input.uploadDelay ?? settings.uploadDelay;
            settings.maximumUploadDelay = input.maximumUploadDelay ?? settings.maximumUploadDelay;
        }
        // Without an asset the current values are the defaults, so setting a default creates nothing.
        private static bool Changes(CloudSettingsInput input, DataCloudSettings current) {
            var draft = current != null ? UnityEngine.Object.Instantiate(current) : ScriptableObject.CreateInstance<DataCloudSettings>();
            try {
                var before = EditorJsonUtility.ToJson(draft);
                Write(input, draft);
                return EditorJsonUtility.ToJson(draft) != before;
            } finally { UnityEngine.Object.DestroyImmediate(draft); }
        }
    }

    internal sealed class DataCloudExternalAction : ICoreAction {
        private readonly Action open;
        public ActionDescriptor Descriptor { get; }
        internal DataCloudExternalAction(string id, Action open) {
            this.open = open;
            Descriptor = new ActionDescriptor { id = id, description = "Open the owning Data.Cloud setup page", kind = ActionKind.ExternalStep, headless = false, sideEffects = "Opens an editor or vendor settings page" };
        }
        public ActionPlan Preview(string inputJson) => new() { actionId = Descriptor.id, inputJson = inputJson ?? "{}", revision = Revision.Current() };
        public ActionResult Apply(ActionPlan plan, string expectedRevision) {
            if (plan.revision != expectedRevision || plan.revision != Revision.Current()) return new ActionResult { status = "stalePlan", errorCode = "stalePlan" };
            open();
            return new ActionResult { status = "applied" };
        }
    }
}