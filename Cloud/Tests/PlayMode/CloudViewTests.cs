using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using RiseOn.Auth;
using RiseOn.Bootstrap;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudDecisionTestView : DataCloudConflictView {
        internal static CloudDecisionTestView shown;
        internal static bool broken;
        internal readonly UniTaskCompletionSource<DataCloudChoice> choice = new();
        public override UniTask<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, CancellationToken token) {
            shown = this;
            if (broken) throw new InvalidOperationException("synthetic view failure");
            return choice.Task;
        }
    }

    public sealed class CloudViewTests {
        private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private CloudViewDataFixture data;

        private static DataCloudConflict Conflict(params DataCloudCopy[] cloud) =>
            new(new DataCloudCopy(null, DateTime.UtcNow, "This device", true), cloud);
        private static DataCloudCopy Copy() => new(null, null, null, true);

        [UnityTearDown] public IEnumerator Cleanup() => UniTask.ToCoroutine(async () => {
            DataCloudSdk.Shutdown();
            if (data != null) { await data.CloseAsync(); data = null; }
        });

        [UnityTest] public IEnumerator SyncBeforeBootIsNotReady() => UniTask.ToCoroutine(async () => {
            DataCloudSdk.Shutdown();
            var result = await DataCloudSdk.SyncAsync();
            Assert.That(result.Code, Is.EqualTo(DataCloudCode.NotReady));
        });

        [UnityTest] public IEnumerator BootWithoutSignInDegradesAndAllowsDependents() => UniTask.ToCoroutine(async () => {
            if (!Application.isEditor) Assert.Ignore("Editor Auth cancellation fixture.");
            var authEditor = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name is "RiseOn.Auth.Editor");
            var fixtureType = authEditor.GetType("RiseOn.Auth.Editor.AuthSimulationSettings");
            var fixture = fixtureType.GetProperty("instance", Hidden | BindingFlags.FlattenHierarchy).GetValue(null);
            var scenario = fixtureType.GetField("scenario", Hidden);
            var previous = scenario.GetValue(fixture);
            var shutdown = typeof(AuthSdk).GetMethod("Shutdown", Hidden);
            try {
                scenario.SetValue(fixture, Enum.Parse(scenario.FieldType, "Canceled"));
                shutdown.Invoke(null, null);
                data = new CloudViewDataFixture(new DataKey<CloudViewSnapshot>(new Guid("aadc0000-0000-0000-0000-0000000000a1"), "CloudView", 1));
                await data.OpenAsync();
                await AuthSdk.Boot.ExecuteAsync(null, default);
                Assert.That(AuthSdk.State.Status, Is.EqualTo(AuthStatus.LocalOnly));
                var cloud = await DataCloudSdk.Boot.ExecuteAsync(null, default);
                Assert.That(cloud.Outcome, Is.EqualTo(BootOutcome.Degraded), cloud.ToString());
                Assert.That(cloud.AllowsDependents, Is.True);
                Assert.That(DataCloudSdk.State.LastResult?.Code, Is.EqualTo(DataCloudCode.NotSignedIn));
            } finally {
                DataCloudSdk.Shutdown();
                scenario.SetValue(fixture, previous);
                shutdown.Invoke(null, null);
                // Auth owns its overlay. Stop it before Unity tears down panels.
                authEditor.GetType("RiseOn.Auth.Editor.AuthSimulation").GetMethod("Stop", Hidden).Invoke(null, null);
            }
        });

        [UnityTest] public IEnumerator EditorDialogOffersEveryCopyAndCancelingClosesIt() => UniTask.ToCoroutine(async () => {
            if (!Application.isEditor) Assert.Ignore("Editor simulation.");
            using var cancellation = new CancellationTokenSource();
            var pending = DataCloudSdk.editorView(Conflict(Copy(), Copy()), cancellation.Token);
            await UniTask.NextFrame();
            var document = Resources.FindObjectsOfTypeAll<UIDocument>().Single(IsDialog);
            Assert.That(document.panelSettings.sortingOrder, Is.EqualTo(31000));
            Assert.That(document.rootVisualElement.Query<Label>().ToList().Any(value => value.text.Contains(DataCloudSdk.Text.unavailable)), Is.True);
            Assert.That(document.rootVisualElement.Query<Button>().ToList().Count, Is.EqualTo(4));
            cancellation.Cancel();
            var (canceled, _) = await pending.SuppressCancellationThrow();
            Assert.That(canceled, Is.True);
            await UniTask.Delay(500, DelayType.Realtime);
            Assert.That(Resources.FindObjectsOfTypeAll<UIDocument>().Any(IsDialog), Is.False);
            static bool IsDialog(UIDocument value) => value.gameObject.name.StartsWith("Cloud conflict", StringComparison.Ordinal);
        });

        [UnityTest] public IEnumerator CustomViewReturnsTheChoiceAndIsDestroyed() => WithCustomView(async () => {
            var pending = ConflictPresenter.ChooseAsync(null, Conflict(Copy()), default);
            var view = CloudDecisionTestView.shown;
            view.choice.TrySetResult(DataCloudChoice.ThisDevice);
            Assert.That((await pending).IsThisDevice, Is.True);
            await UniTask.NextFrame();
            Assert.That(view == null, Is.True);
        });
        [UnityTest] public IEnumerator ViewTheGameDestroysMeansLaterAndCanBeShownAgain() => WithCustomView(async () => {
            var pending = ConflictPresenter.ChooseAsync(null, Conflict(Copy()), default);
            await UniTask.NextFrame();
            Object.Destroy(CloudDecisionTestView.shown.gameObject);
            Assert.That((await pending).IsLater, Is.True);
            var again = ConflictPresenter.ChooseAsync(null, Conflict(Copy()), default);
            CloudDecisionTestView.shown.choice.TrySetResult(DataCloudChoice.Cloud());
            Assert.That((await again).CloudIndex, Is.Zero);
        });
        [UnityTest] public IEnumerator FailingViewIsDestroyedAndReported() => WithCustomView(async () => {
            CloudDecisionTestView.broken = true;
            Exception failure = null;
            try { await ConflictPresenter.ChooseAsync(null, Conflict(Copy()), default); }
            catch (InvalidOperationException error) { failure = error; }
            Assert.That(failure, Is.Not.Null);
            var view = CloudDecisionTestView.shown;
            await UniTask.NextFrame();
            Assert.That(view == null, Is.True);
        });
        [UnityTest] public IEnumerator CancelingDestroysTheCustomView() => WithCustomView(async () => {
            using var cancellation = new CancellationTokenSource();
            var pending = ConflictPresenter.ChooseAsync(null, Conflict(Copy()), cancellation.Token);
            var view = CloudDecisionTestView.shown;
            cancellation.Cancel();
            var (canceled, _) = await pending.SuppressCancellationThrow();
            Assert.That(canceled, Is.True);
            await UniTask.NextFrame();
            Assert.That(view == null, Is.True);
        });

        // The presenter reads the view from the settings asset, so these need the Editor to make one.
        private static IEnumerator WithCustomView(Func<UniTask> scenario) => UniTask.ToCoroutine(async () => {
#if UNITY_EDITOR
            var settings = DataCloudSettings.Current;
            var created = settings == null;
            if (created) {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(DataCloudSettings.AssetPath));
                UnityEditor.AssetDatabase.Refresh();
                UnityEditor.AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<DataCloudSettings>(), DataCloudSettings.AssetPath);
                settings = DataCloudSettings.Current;
            }
            var previous = settings.customConflictView;
            var template = new GameObject("Cloud decision template").AddComponent<CloudDecisionTestView>();
            try {
                settings.customConflictView = template;
                CloudDecisionTestView.shown = null;
                CloudDecisionTestView.broken = false;
                await scenario();
            } finally {
                settings.customConflictView = previous;
                if (CloudDecisionTestView.shown != null) Object.Destroy(CloudDecisionTestView.shown.gameObject);
                Object.Destroy(template.gameObject);
                if (created) UnityEditor.AssetDatabase.DeleteAsset(DataCloudSettings.AssetPath);
            }
#else
            await UniTask.CompletedTask;
            Assert.Ignore("Needs a temporary settings asset.");
#endif
        });
    }
}