using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace RiseOn.Data.Cloud.Editor {
    // Shows in the Game view what the platform's native dialog asks on a phone.
    internal sealed class CloudSimulationView : IDisposable {
        internal const int SortingOrder = 31000; // above boot covers
        private static readonly HashSet<CloudSimulationView> views = new();
        private readonly UniTaskCompletionSource<DataCloudChoice> completion = new();
        private GameObject host;
        private PanelSettings panel;
        private UIDocument document;
        private CancellationTokenRegistration cancellation;
        private float opacity;
        private double last;
        private bool exiting, disposed;

        internal static UniTask<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, CancellationToken token) {
            var view = new CloudSimulationView();
            views.Add(view);
            try {
                view.Build(conflict);
                view.cancellation = token.Register(() => DataCloudSdk.Post(() => { view.completion.TrySetCanceled(token); view.Close(); }));
            } catch { view.Dispose(); throw; }
            return view.completion.Task;
        }
        private void Build(DataCloudConflict conflict) {
            var text = DataCloudSdk.Text;
            host = new GameObject("Cloud conflict (Editor simulation)");
            UnityEngine.Object.DontDestroyOnLoad(host);
            panel = ScriptableObject.CreateInstance<PanelSettings>();
            panel.sortingOrder = SortingOrder;
            panel.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>("Packages/com.riseon.data.cloud/Editor/Simulation/CloudSimulation.tss");
            panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panel.referenceResolution = new Vector2Int(720, 1280);
            document = host.AddComponent<UIDocument>();
            document.panelSettings = panel;
            var root = document.rootVisualElement;
            root.style.position = Position.Absolute;
            root.style.left = root.style.right = root.style.top = root.style.bottom = 0;
            RiseOn.Core.UIToolkitTheme.Apply(root, EditorGUIUtility.isProSkin);
            root.style.justifyContent = Justify.Center;
            root.style.alignItems = Align.Center;
            root.style.backgroundColor = new Color(0, 0, 0, .45f);
            root.style.opacity = 0;
            var card = new VisualElement();
            card.style.width = Length.Percent(92);
            card.style.maxWidth = 520;
            card.style.maxHeight = Length.Percent(90);
            card.style.paddingLeft = card.style.paddingRight = card.style.paddingTop = card.style.paddingBottom = 16;
            card.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.16f, .16f, .16f) : new Color(.94f, .94f, .94f);
            card.style.color = EditorGUIUtility.isProSkin ? Color.white : Color.black;
            root.Add(card);
            card.Add(new Label("Editor simulation"));
            Add(card, text.title).style.fontSize = 22;
            Add(card, text.message);
            var list = new ScrollView();
            list.style.flexShrink = 1;
            card.Add(list);
            AddCopy(list, text.thisDevice, conflict.ThisDevice, DataCloudChoice.ThisDevice);
            for (var i = 0; i < conflict.Cloud.Count; i++) AddCopy(list, text.CloudName(i, conflict.Cloud.Count), conflict.Cloud[i], DataCloudChoice.Cloud(i));
            card.Add(new Button(() => Complete(DataCloudChoice.Later)) { text = text.later });
            root.RegisterCallback<KeyDownEvent>(value => { if (value.keyCode is KeyCode.Escape) Complete(DataCloudChoice.Later); });
            last = EditorApplication.timeSinceStartup;
            EditorApplication.update += Update;
        }
        private static Label Add(VisualElement parent, string words) {
            var label = new Label(words);
            label.style.whiteSpace = WhiteSpace.Normal;
            parent.Add(label);
            return label;
        }
        private void AddCopy(VisualElement list, string name, DataCloudCopy copy, DataCloudChoice choice) {
            Add(list, name + "\n" + DataCloudSdk.Text.Describe(copy)).style.marginTop = 12;
            var button = new Button(() => Complete(choice)) { text = name };
            button.SetEnabled(copy.IsAvailable);
            list.Add(button);
        }
        private void Complete(DataCloudChoice choice) {
            if (exiting) return;
            Close();
            completion.TrySetResult(choice);
        }
        // Fades out; Update disposes when nothing is visible.
        private void Close() {
            exiting = true;
            document?.rootVisualElement?.SetEnabled(false);
        }
        private void Update() {
            if (host == null || !Application.isPlaying) { Dispose(); return; }
            var now = EditorApplication.timeSinceStartup;
            opacity = Mathf.MoveTowards(opacity, exiting ? 0 : 1, (float)(now - last) * 5);
            last = now;
            document.rootVisualElement.style.opacity = opacity;
            if (exiting && opacity <= 0) Dispose();
        }
        internal static void Stop() {
            foreach (var view in views.ToArray()) view.Dispose();
        }
        public void Dispose() {
            if (disposed) return;
            disposed = true;
            completion.TrySetResult(DataCloudChoice.Later);
            cancellation.Dispose();
            EditorApplication.update -= Update;
            views.Remove(this);
            if (host != null) Destroy(host);
            if (panel != null) Destroy(panel);
            static void Destroy(UnityEngine.Object value) {
                if (Application.isPlaying) UnityEngine.Object.Destroy(value);
                else UnityEngine.Object.DestroyImmediate(value);
            }
        }
    }
}