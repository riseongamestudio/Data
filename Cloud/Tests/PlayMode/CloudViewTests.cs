using System;
using System.Collections;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
namespace RiseOn.Data.Cloud.Tests {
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
            for (var i = 0; i < 600 && (state == null || state.Dirty); i++) yield return null;
            Assert.That(state, Is.Not.Null); Assert.That(state.Dirty, Is.False); Assert.That(state.Result.Code, Is.EqualTo(DataCloudCode.AcceptedBySdk));
            var flushed = DataSdk.FlushAsync(); while (!flushed.IsCompleted) yield return null; Assert.That(flushed.Result.IsSuccess, Is.True, flushed.Result.ToString());
            DataCloudSdk.Shutdown();
            dataBoot = DataSdk.Boot.ExecuteAsync(null, default); while (!dataBoot.IsCompleted) yield return null; Assert.That(dataBoot.Result.AllowsDependents, Is.True, dataBoot.Result.Failure?.Message ?? dataBoot.Result.Reason);
            cloudBoot = DataCloudSdk.Boot.ExecuteAsync(null, default); while (!cloudBoot.IsCompleted) yield return null; Assert.That(cloudBoot.Result.AllowsDependents, Is.True);
            Assert.That(DataCloudSdk.manager.State.Single(value => value.Slot == key.Id).Dirty, Is.False); DataCloudSdk.Shutdown();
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
        [UnityTest] public IEnumerator LifetimeCloseDefersWithoutEventSystem() {
            var before = Resources.FindObjectsOfTypeAll<MonoBehaviour>().Count(value => value != null && value.GetType().FullName is "UnityEngine.EventSystems.EventSystem");
            var host = new GameObject("Custom conflict UIDocument test"); var panel = ScriptableObject.CreateInstance<PanelSettings>(); panel.sortingOrder = 9000;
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