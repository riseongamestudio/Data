﻿using System;
using UnityEngine;

namespace RiseOn.Data {
    // One Core-owned host per play session, including projects without Data.Cloud.
    internal sealed class DataLifecycleHost : MonoBehaviour {
        private static DataLifecycleHost current;
        private bool stopping, retired;
        private const int PauseBudgetMs = 200;
        private const int ExitBudgetMs = 1000;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install() {
            if (current != null) return;
            var root = new GameObject("RiseOn Data Lifetime") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(root);
            current = root.AddComponent<DataLifecycleHost>();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.playModeStateChanged -= PlayChanged;
            UnityEditor.EditorApplication.playModeStateChanged += PlayChanged;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= BeforeReload;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
#endif
        }
#if UNITY_EDITOR
        private static void PlayChanged(UnityEditor.PlayModeStateChange state) {
            if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode) BeforeReload();
        }
        private static void BeforeReload() {
            if (current != null) current.StopSession();
        }
#endif
        private static void Report(DataResult result) {
            if (!result.IsSuccess) UnityEngine.Debug.LogError("Data lifecycle " + result.Code + " / " + result.Phase);
        }
        private void OnApplicationPause(bool paused) {
            if (paused && ReferenceEquals(current, this)) Report(DataSdk.PauseOwned(PauseBudgetMs));
        }
        private void OnApplicationQuit() => StopSession();
        private void StopSession() {
            if (!ReferenceEquals(current, this) || stopping || retired) return;
            stopping = true;
            try {
                var result = DataSdk.RetireOwned(ExitBudgetMs);
                retired = result.IsSuccess;
                Report(result);
            } finally { stopping = false; }
        }
        private void OnDestroy() {
            if (!ReferenceEquals(current, this)) return;
            try { StopSession(); if (!retired) DataSdk.OwnerDestroyed(); }
            finally {
                current = null;
#if UNITY_EDITOR
                UnityEditor.EditorApplication.playModeStateChanged -= PlayChanged;
                UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= BeforeReload;
#endif
            }
        }
    }
}