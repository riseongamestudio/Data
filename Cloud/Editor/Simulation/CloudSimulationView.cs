using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
namespace RiseOn.Data.Cloud.Editor {
    internal sealed class CloudSimulationView : IDisposable {
        private static readonly List<CloudSimulationView> views = new();
        private GameObject host;
        private UIDocument document;
        private PanelSettings panel;
        private readonly TaskCompletionSource<DataCloudChoice> completion = new();
        private CancellationTokenRegistration cancellation;
        private float opacity;
        private double last;
        private bool exiting, disposed;
        internal static Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, CancellationToken token) {
            var view = new CloudSimulationView(); views.Add(view);
            try { Build(view, conflict); view.cancellation = token.Register(() => DataCloudSdk.Post(() => view.Complete(DataCloudChoice.Defer))); return view.completion.Task; }
            catch { view.Dispose(); throw; }

            static void Build(CloudSimulationView context, DataCloudConflict conflict) {
                context.host = new GameObject("Cloud conflict · Editor simulation"); UnityEngine.Object.DontDestroyOnLoad(context.host);
                context.panel = ScriptableObject.CreateInstance<PanelSettings>(); context.panel.sortingOrder = DataCloudSettings.Current.simulationSortingOrder;
                context.panel.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>("Packages/com.riseon.data.cloud/Editor/Simulation/CloudSimulation.tss");
                context.panel.scaleMode = PanelScaleMode.ScaleWithScreenSize; context.panel.referenceResolution = new Vector2Int(720, 1280);
                context.document = context.host.AddComponent<UIDocument>(); context.document.panelSettings = context.panel;
                var root = context.document.rootVisualElement; root.style.position = Position.Absolute; root.style.left = root.style.right = root.style.top = root.style.bottom = 0;
                RiseOn.Utils.UIToolkitTheme.Apply(root, EditorGUIUtility.isProSkin);
                root.style.justifyContent = Justify.Center; root.style.alignItems = Align.Center; root.style.backgroundColor = new Color(0, 0, 0, .45f); root.style.opacity = 0;
                var card = new VisualElement(); card.style.width = Length.Percent(92); card.style.maxWidth = 520; card.style.maxHeight = Length.Percent(90);
                card.style.paddingLeft = card.style.paddingRight = card.style.paddingTop = card.style.paddingBottom = 16;
                card.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.16f,.16f,.16f) : new Color(.94f,.94f,.94f);
                card.style.color = EditorGUIUtility.isProSkin ? Color.white : Color.black; root.Add(card);
                card.Add(new Label("DATA.CLOUD SIMULATION · Editor only"));
                var title = new Label("Chọn bản lưu · " + conflict.KeyName); title.style.fontSize = 22; title.style.whiteSpace = WhiteSpace.Normal; card.Add(title);
                card.Add(new Label("Thời gian chỉ để tham khảo."));
                var list = new ScrollView(); list.style.flexShrink = 1; card.Add(list);
                Add(list, "Máy này", conflict.Local, () => context.Complete(DataCloudChoice.KeepLocal));
                for (var i = 0; i < conflict.Cloud.Count; i++) { var index = i; Add(list, "Đám mây " + (i + 1), conflict.Cloud[i], () => context.Complete(DataCloudChoice.UseCloud(index))); }
                card.Add(new Button(() => context.Complete(DataCloudChoice.Defer)) { text = "Để sau" });
                root.RegisterCallback<KeyDownEvent>(value => { if (value.keyCode is KeyCode.Escape) context.Complete(DataCloudChoice.Defer); });
                context.last = EditorApplication.timeSinceStartup; EditorApplication.update += context.Update;

                static void Add(VisualElement list, string name, DataCloudCopy copy, Action selected) {
                    var label = new Label(name + "\n" + NativeWire.Describe(copy)); label.style.whiteSpace = WhiteSpace.Normal; label.style.marginTop = 12; list.Add(label);
                    var button = new Button(selected) { text = name }; button.SetEnabled(copy.Available); list.Add(button);
                }
            }
        }
        private void Complete(DataCloudChoice value) { if (exiting) return; exiting = true; document?.rootVisualElement.SetEnabled(false); completion.TrySetResult(value); }
        private void Update() {
            if (host == null || !Application.isPlaying) { Dispose(); return; }
            var now = EditorApplication.timeSinceStartup; opacity = Mathf.MoveTowards(opacity, exiting ? 0 : 1, (float)(now - last) * 5); last = now;
            document.rootVisualElement.style.opacity = opacity;
            if (exiting && opacity <= 0) Dispose();
        }
        internal static void Stop() { foreach (var view in views.ToArray()) view.Dispose(); }
        public void Dispose() {
            if (disposed) return; disposed = true; completion.TrySetResult(DataCloudChoice.Defer); cancellation.Dispose(); EditorApplication.update -= Update; views.Remove(this);
            if (host != null) Destroy(host); if (panel != null) Destroy(panel);
            static void Destroy(UnityEngine.Object value) { if (Application.isPlaying) UnityEngine.Object.Destroy(value); else UnityEngine.Object.DestroyImmediate(value); }
        }
    }
}