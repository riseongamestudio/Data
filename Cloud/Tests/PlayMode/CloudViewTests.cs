﻿using System;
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
        private CloudViewDataFixture data;
        [UnityTest] public IEnumerator PublicObservationAndSyncReportOneWholeSet() {
            // Managed production-boot/recovery fixtures live in the isolated successor harness.
            // This Unity fixture checks the public observation contract in the current session.
            var values = new System.Collections.Generic.List<DataCloudChange>();
            using var subscription = DataCloudSdk.ObserveChanges(values.Add);
            Assert.That(values.Count, Is.EqualTo(1));
            Assert.That(values[0].Slot, Is.EqualTo(Guid.Empty));
            Assert.That(DataCloudSdk.State.Slot, Is.EqualTo(Guid.Empty));
            var operation = DataCloudSdk.SyncAsync();
            while (!operation.IsCompleted) yield return null;
            Assert.That(operation.Result.Keys.Count, Is.EqualTo(1));
            Assert.That(operation.Result.Keys[0].Slot, Is.EqualTo(Guid.Empty));
            if (values[0].Result.Code == DataCloudCode.NotInitialized)
                Assert.That(operation.Result.Keys[0].Code, Is.EqualTo(DataCloudCode.NotInitialized));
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
                this.data = new CloudViewDataFixture(new DataKey<CloudViewSnapshot>(new Guid("aadc0000-0000-0000-0000-0000000000a1"), "CloudView", 1));
                var opening = this.data.OpenAsync(); while (!opening.IsCompleted) yield return null;
                if (opening.IsFaulted) throw opening.Exception.GetBaseException();
                var data = DataSdk.Boot.ExecuteAsync(null, default); while (!data.IsCompleted) yield return null;
                Assert.That(data.Result.AllowsDependents, Is.True);
                var auth = RiseOn.Auth.AuthSdk.Boot.ExecuteAsync(null, default); while (!auth.IsCompleted) yield return null;
                Assert.That(auth.Result.Outcome, Is.EqualTo(RiseOn.Bootstrap.BootOutcome.Degraded));
                Assert.That(RiseOn.Auth.AuthSdk.State.Status, Is.EqualTo(RiseOn.Auth.AuthStatus.LocalOnly));
                var cloud = DataCloudSdk.Boot.ExecuteAsync(null, default); while (!cloud.IsCompleted) yield return null;
                Assert.That(cloud.Result.Outcome, Is.EqualTo(RiseOn.Bootstrap.BootOutcome.Degraded));
                Assert.That(cloud.Result.AllowsDependents, Is.True);
                Assert.That(cloud.Result.Source, Does.Contain("local-only"));
                Assert.That(cloud.Result.Reason, Is.Null);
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
            if (data != null) {
                var closing = data.CloseAsync(); while (!closing.IsCompleted) yield return null;
                if (closing.IsFaulted) throw closing.Exception.GetBaseException();
                Assert.That(closing.IsCanceled, Is.False); data = null;
            }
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
                var view = UnityEngine.Object.FindObjectsByType<CloudDecisionTestView>().Single(value => value.gameObject != template);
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