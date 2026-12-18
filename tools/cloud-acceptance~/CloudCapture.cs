﻿using System;
using System.IO;
using System.Linq;
using System.Reflection;
using RiseOn.Data.Cloud;
using UnityEditor;
using UnityEngine;
internal class CloudCaptureWindow : EditorWindow {
    internal SettingsProvider provider;
    internal static readonly BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private void OnGUI() {
        try {
            if (provider == null) {
                var type = typeof(DataCloudSdk).Assembly.GetType("Unused");
                type = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name is "RiseOn.Data.Cloud.Editor").GetType("RiseOn.Data.Cloud.Editor.CloudSettingsProvider");
                provider = (SettingsProvider)Activator.CreateInstance(type, true); provider.OnActivate("", rootVisualElement);
            }
            provider.GetType().GetField("scroll", all).SetValue(provider, Vector2.zero);
            provider.OnGUI("");
        } catch (Exception error) { CloudCapture.Fail(error); }
    }
    private void OnDisable() { provider?.OnDeactivate(); }
}
internal static class CloudCapture {
    private static readonly string output = Path.GetFullPath("../Screens/") + Path.DirectorySeparatorChar;
    private static CloudCaptureWindow window;
    private static int index;
    private static double next;
    private static ScriptableObject settings;
    private static string original;
    public static void Setup() {
        try {
            var type = typeof(DataCloudSdk).Assembly.GetType("RiseOn.Data.Cloud.DataCloudSettings");
            var settings = (ScriptableObject)type.GetProperty("Current", CloudCaptureWindow.all).GetValue(null);
            var serialized = new SerializedObject(settings); var keys = serialized.FindProperty("keys"); keys.arraySize = 2;
            keys.GetArrayElementAtIndex(0).FindPropertyRelative("key").stringValue = "75d23cb8cc9843059089f25bbf3831a1";
            keys.GetArrayElementAtIndex(0).FindPropertyRelative("budget").intValue = 3000000;
            keys.GetArrayElementAtIndex(1).FindPropertyRelative("key").stringValue = "b01e47a260284e4fa727d60f210078cb";
            keys.GetArrayElementAtIndex(1).FindPropertyRelative("budget").intValue = 2500000; serialized.ApplyModifiedPropertiesWithoutUndo();
            var editor = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name is "RiseOn.Data.Cloud.Editor");
            editor.GetType("RiseOn.Data.Cloud.Editor.CloudArtifacts").GetMethod("Apply", CloudCaptureWindow.all).Invoke(null, new object[] { settings }); AssetDatabase.SaveAssets();
            Directory.CreateDirectory("Assets/CloudCaptureFixtures"); AssetDatabase.Refresh();
            var panel = AssetDatabase.LoadAssetAtPath<UnityEngine.UIElements.PanelSettings>("Assets/CloudCaptureFixtures/Panel.asset");
            if (panel == null) { panel = ScriptableObject.CreateInstance<UnityEngine.UIElements.PanelSettings>(); AssetDatabase.CreateAsset(panel, "Assets/CloudCaptureFixtures/Panel.asset"); }
            var root = new GameObject("CloudConflict", typeof(UnityEngine.UIElements.UIDocument), typeof(CloudFixtureView)); root.GetComponent<UnityEngine.UIElements.UIDocument>().panelSettings = panel;
            PrefabUtility.SaveAsPrefabAsset(root, "Assets/CloudCaptureFixtures/ConflictViewWithAnIntentionallyLongName.prefab"); UnityEngine.Object.DestroyImmediate(root); AssetDatabase.SaveAssets();
        } catch (Exception error) { Fail(error); }
    }
    public static void Run() {
        try {
            Directory.CreateDirectory(output);
            var type = typeof(DataCloudSdk).Assembly.GetType("RiseOn.Data.Cloud.DataCloudSettings"); settings = (ScriptableObject)type.GetProperty("Current", CloudCaptureWindow.all).GetValue(null); original = EditorJsonUtility.ToJson(settings);
            foreach (var key in new[] { "Keys", "View", "Remote", "Simulation" }) SessionState.SetBool("DataCloud." + key, true);
            SessionState.SetBool("DataCloud.Boot", false);
            window = ScriptableObject.CreateInstance<CloudCaptureWindow>(); window.minSize = new Vector2(300, 1000); window.maxSize = new Vector2(360, 1000);
            window.position = new Rect(-30000,-30000,300,1000); window.Show(); window.position = new Rect(-30000,-30000,300,1000);
            next = EditorApplication.timeSinceStartup + 2; EditorApplication.update += Tick;
        } catch (Exception error) { Fail(error); }
    }
    private static void Tick() {
        if (EditorApplication.timeSinceStartup < next) return;
        try {
            var parent = typeof(EditorWindow).GetField("m_Parent", CloudCaptureWindow.all).GetValue(window);
            parent.GetType().GetMethod("RepaintImmediately", CloudCaptureWindow.all).Invoke(parent, null);
            var rect = (Rect)parent.GetType().GetProperty("position", CloudCaptureWindow.all).GetValue(parent);
            var scale = EditorGUIUtility.pixelsPerPoint;
            UnityEngine.Debug.Log("CLOUD_CAPTURE rect=" + rect + " dpi=" + scale);
            var texture = new RenderTexture((int)Math.Ceiling(rect.width * scale), (int)Math.Ceiling(rect.height * scale), 24); texture.Create();
            parent.GetType().GetMethod("GrabPixels", CloudCaptureWindow.all).Invoke(parent, new object[] { texture, new Rect(0,0,texture.width,texture.height) });
            var previous = RenderTexture.active; RenderTexture.active = texture;
            var image = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false); image.ReadPixels(new Rect(0,0,texture.width,texture.height),0,0); image.Apply(); RenderTexture.active = previous;
            var pixels = image.GetPixels(); var flipped = new Color[pixels.Length];
            for (var y = 0; y < image.height; y++) Array.Copy(pixels,y*image.width,flipped,(image.height-1-y)*image.width,image.width);
            image.SetPixels(flipped); image.Apply();
            File.WriteAllBytes(output + "settings-" + (index % 2 is 0 ? "300" : "360") + (index < 2 ? "-native" : "-prefab") + ".png", image.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(image); UnityEngine.Object.DestroyImmediate(texture);
            if (++index < 4) {
                if (index is 2) { var serialized = new SerializedObject(settings); serialized.FindProperty("conflictViewPrefab").objectReferenceValue = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/CloudCaptureFixtures/ConflictViewWithAnIntentionallyLongName.prefab"); serialized.ApplyModifiedPropertiesWithoutUndo(); }
                window.position = new Rect(-30000,-30000,index % 2 is 0 ? 300 : 360,1000); next = EditorApplication.timeSinceStartup + 2; return;
            }
            EditorJsonUtility.FromJsonOverwrite(original, settings); original = null;
            EditorApplication.update -= Tick; window.Close(); EditorApplication.Exit(0);
        } catch (Exception error) { Fail(error); }
    }
    internal static void Fail(Exception error) { if (settings != null && original != null) EditorJsonUtility.FromJsonOverwrite(original, settings); EditorApplication.update -= Tick; if (window != null) window.Close(); UnityEngine.Debug.LogException(error); EditorApplication.Exit(1); }
}