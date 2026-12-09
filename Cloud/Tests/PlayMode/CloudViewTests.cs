using System;
using System.Collections;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudDecisionTestView : MonoBehaviour, IDataCloudConflictView {
        public UIDocument Document => GetComponent<UIDocument>();
        public System.Threading.Tasks.Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, CancellationToken token) {
            var ready = new System.Threading.Tasks.TaskCompletionSource<DataCloudChoice>();
            Document.rootVisualElement.Add(new Button(() => ready.TrySetResult(DataCloudChoice.KeepLocal)) { text = "Keep local" });
            return ready.Task;
        }
    }
    public sealed class CloudViewTests {
        [UnityTest] public IEnumerator PublicBootUploadsCommittedLocalInEditorSimulation() {
            if (!Application.isEditor) Assert.Ignore("The file-backed Editor service fixture is explicit.");
            var key = DataCatalog.Keys.Single(value => value.Id == new Guid("75d23cb8cc9843059089f25bbf3831a1"));
            var dataBoot = DataSdk.Boot.ExecuteAsync(null, default); while (!dataBoot.IsCompleted) yield return null; Assert.That(dataBoot.Result.AllowsDependents, Is.True);
            var authBoot = RiseOn.Auth.AuthSdk.Boot.ExecuteAsync(null, default); while (!authBoot.IsCompleted) yield return null; Assert.That(authBoot.Result.AllowsDependents, Is.True);
            var cloudBoot = DataCloudSdk.Boot.ExecuteAsync(null, default); while (!cloudBoot.IsCompleted) yield return null; Assert.That(cloudBoot.Result.AllowsDependents, Is.True);
            LocalVersion version = default; using var local = DataSdk.ObserveChanges(new[] { key }, value => version = value.Version);
            DataCloudChange state = null; using var cloud = DataCloudSdk.ObserveChanges(value => { if (value.Slot == key.Id) state = value; });
            var committed = DataSdk.ReadCommittedBytes(key, version);
            var level = committed.Bytes == null ? 1 : (int)Newtonsoft.Json.Linq.JObject.Parse(System.Text.Encoding.UTF8.GetString(committed.Bytes))["Level"] + 1;
            var imported = DataSdk.ImportAsync(key, 1, System.Text.Encoding.UTF8.GetBytes("{\"Level\":" + level + "}"), version, "Cloud.PlayProbe");
            while (!imported.IsCompleted) yield return null; Assert.That(imported.Result.IsSuccess, Is.True);
            var deadline = Time.realtimeSinceStartupAsDouble + 10;
            while ((state == null || state.Dirty) && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            Assert.That(state, Is.Not.Null, "The cloud change observer did not report the committed slot.");
            Assert.That(state.Dirty, Is.False, $"The upload receipt was not recorded: {state.Result}");
            Assert.That(state.Result.Code, Is.EqualTo(DataCloudCode.AcceptedBySdk));
            var flushed = DataSdk.FlushAsync(); while (!flushed.IsCompleted) yield return null; Assert.That(flushed.Result.IsSuccess, Is.True, flushed.Result.ToString());
            DataCloudSdk.Shutdown();
            dataBoot = DataSdk.Boot.ExecuteAsync(null, default); while (!dataBoot.IsCompleted) yield return null; Assert.That(dataBoot.Result.AllowsDependents, Is.True, dataBoot.Result.Failure?.Message ?? dataBoot.Result.Reason);
            cloudBoot = DataCloudSdk.Boot.ExecuteAsync(null, default); while (!cloudBoot.IsCompleted) yield return null; Assert.That(cloudBoot.Result.AllowsDependents, Is.True);
            Assert.That(DataCloudSdk.manager.State.Single(value => value.Slot == key.Id).Dirty, Is.False); DataCloudSdk.Shutdown();
        }
        [UnityTest] public IEnumerator AuthCanceledWithZeroBindingsDegradesAndAllowsDependents() {
            if (!Application.isEditor) Assert.Ignore("Editor Auth cancellation fixture.");
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.FlattenHierarchy;
            var authEditor = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name is "RiseOn.Auth.Editor");
            var fixtureType = authEditor.GetType("RiseOn.Auth.Editor.AuthSimulationSettings");
            var fixture = fixtureType.GetProperty("instance", flags).GetValue(null);
            var scenario = fixtureType.GetField("scenario", flags); var previousScenario = scenario.GetValue(fixture);
            var settings = DataCloudSettings.Current; var previousKeys = settings.keys.ToArray(); var previousBindings = DataCloudCatalog.bindings.Values.ToArray();
            try {
                scenario.SetValue(fixture, Enum.Parse(scenario.FieldType, "Canceled"));
                typeof(RiseOn.Auth.AuthSdk).GetMethod("Shutdown", flags).Invoke(null, null);
                settings.keys.Clear(); DataCloudCatalog.bindings.Clear();
                var data = DataSdk.Boot.ExecuteAsync(null, default); while (!data.IsCompleted) yield return null;
                Assert.That(data.Result.AllowsDependents, Is.True);
                var auth = RiseOn.Auth.AuthSdk.Boot.ExecuteAsync(null, default); while (!auth.IsCompleted) yield return null;
                Assert.That(auth.Result.Outcome, Is.EqualTo(RiseOn.Bootstrapper.BootOutcome.Degraded));
                Assert.That(RiseOn.Auth.AuthSdk.State.Status, Is.EqualTo(RiseOn.Auth.AuthStatus.LocalOnly));
                var cloud = DataCloudSdk.Boot.ExecuteAsync(null, default); while (!cloud.IsCompleted) yield return null;
                Assert.That(cloud.Result.Outcome, Is.EqualTo(RiseOn.Bootstrapper.BootOutcome.Degraded));
                Assert.That(cloud.Result.AllowsDependents, Is.True);
                Assert.That(cloud.Result.Source, Does.Contain("LocalOnly").And.Contain("No cloud bindings"));
                Assert.That(cloud.Result.Failure, Is.Null);
            } finally {
                DataCloudSdk.Shutdown(); settings.keys.Clear(); settings.keys.AddRange(previousKeys);
                DataCloudCatalog.bindings.Clear(); foreach (var binding in previousBindings) DataCloudCatalog.bindings.Add(binding.Key.Id, binding);
                scenario.SetValue(fixture, previousScenario);
                typeof(RiseOn.Auth.AuthSdk).GetMethod("Shutdown", flags).Invoke(null, null);
            }
        }
        [UnityTearDown] public IEnumerator Cleanup() {
            DataCloudSdk.Shutdown();
            if (Application.isEditor) {
                // The dependency owns its overlay; stop its Editor fixture before Unity tears down panels.
                var type = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name is "RiseOn.Auth.Editor").GetType("RiseOn.Auth.Editor.AuthSimulation");
                type.GetMethod("Stop", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, null);
            }
            yield return null;
        }
        [UnityTest] public IEnumerator CustomDecisionRemainsAboveBootCoverAndAcceptsChoice() {
            var settings = ScriptableObject.CreateInstance<DataCloudSettings>();
            var panel = ScriptableObject.CreateInstance<PanelSettings>();
            var template = new GameObject("Cloud decision template", typeof(UIDocument), typeof(CloudDecisionTestView));
            template.GetComponent<UIDocument>().panelSettings = panel;
            settings.conflictViewPrefab = template;
            var cover = new GameObject("Boot cover", typeof(Canvas)); cover.GetComponent<Canvas>().sortingOrder = 19999;
            var conflict = new DataCloudConflict("Progress", new DataCloudCopy(null, null, true), new[] { new DataCloudCopy(null, null, true) });
            using var cancellation = new CancellationTokenSource();
            try {
                var pending = ConflictPresenter.ChooseAsync(settings, null, conflict, cancellation.Token); yield return null;
                var view = UnityEngine.Object.FindObjectsByType<CloudDecisionTestView>(FindObjectsSortMode.None).Single(value => value.gameObject != template);
                Assert.That(view.Document.panelSettings.sortingOrder, Is.GreaterThan(cover.GetComponent<Canvas>().sortingOrder));
                var button = view.Document.rootVisualElement.Q<Button>(); button.Focus(); yield return null;
                using (var submit = NavigationSubmitEvent.GetPooled()) button.SendEvent(submit);
                for (var i = 0; i < 10 && !pending.IsCompleted; i++) yield return null;
                Assert.That(pending.IsCompleted, Is.True, "Decision button did not accept submit.");
                Assert.That(pending.Result.Selection, Is.EqualTo(DataCloudSelection.KeepLocal));
            } finally {
                cancellation.Cancel(); UnityEngine.Object.Destroy(template); UnityEngine.Object.Destroy(cover); UnityEngine.Object.Destroy(panel); UnityEngine.Object.Destroy(settings);
            }
            yield return null;
        }
        [UnityTest] public IEnumerator LifetimeCloseDefersWithoutEventSystem() {
            var before = Resources.FindObjectsOfTypeAll<MonoBehaviour>().Count(value => value != null && value.GetType().FullName is "UnityEngine.EventSystems.EventSystem");
            var host = new GameObject("Custom conflict UIDocument test"); var panel = ScriptableObject.CreateInstance<PanelSettings>(); panel.sortingOrder = 32760;
            var document = host.AddComponent<UIDocument>(); document.panelSettings = panel; var lifetime = host.AddComponent<CloudViewLifetime>();
            document.rootVisualElement.Add(new Button { text = "Máy này" }); Assert.That(lifetime.Closed.IsCompleted, Is.False);
            UnityEngine.Object.Destroy(host); yield return null;
            Assert.That(lifetime.Closed.Result.Selection, Is.EqualTo(DataCloudSelection.Defer));
            Assert.That(Resources.FindObjectsOfTypeAll<MonoBehaviour>().Count(value => value != null && value.GetType().FullName is "UnityEngine.EventSystems.EventSystem"), Is.EqualTo(before)); UnityEngine.Object.Destroy(panel);
        }
        [UnityTest] public IEnumerator EditorDialogUsesUIDocumentAndCancellationDefers() {
            if (!Application.isEditor) Assert.Ignore("Editor simulation acceptance.");
            var settings = DataCloudSettings.Current;
            Assert.That(settings, Is.Not.Null, "Run CloudEvidence.Setup before PlayMode acceptance.");
            using var cancellation = new CancellationTokenSource();
            var conflict = new DataCloudConflict("Progress", new DataCloudCopy(DateTime.UtcNow, "This device", true), new[] { new DataCloudCopy(null, null, true), new DataCloudCopy(DateTime.UtcNow, "Another device", true) });
            var pending = DataCloudSdk.editorView(conflict, cancellation.Token); yield return null;
            var document = Resources.FindObjectsOfTypeAll<UIDocument>().Single(value => value.gameObject.name.StartsWith("Cloud conflict", StringComparison.Ordinal));
            Assert.That(document.panelSettings.sortingOrder, Is.InRange(30000, 32767));
            var labels = document.rootVisualElement.Query<Label>().ToList(); Assert.That(labels.Any(value => value.text.Contains("Không rõ")), Is.True); Assert.That(document.rootVisualElement.Query<Button>().ToList().Count, Is.EqualTo(4));
            cancellation.Cancel(); while (!pending.IsCompleted) yield return null;
            Assert.That(pending.Result.Selection, Is.EqualTo(DataCloudSelection.Defer));
            yield return new WaitForSecondsRealtime(.25f);
            Assert.That(Resources.FindObjectsOfTypeAll<UIDocument>().Any(value => value.gameObject.name.StartsWith("Cloud conflict", StringComparison.Ordinal)), Is.False);
        }
    }
}