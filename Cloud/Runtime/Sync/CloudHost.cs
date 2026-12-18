﻿using System;
using UnityEngine;
namespace RiseOn.Data.Cloud {
    internal sealed class CloudHost : MonoBehaviour, IDisposable {
        private CloudRuntime runtime;
        private NetworkReachability network;
        internal static IDisposable Attach(CloudRuntime runtime) {
            var gameObject = new GameObject("RiseOn Data.Cloud whole-set owner");
            UnityEngine.Object.DontDestroyOnLoad(gameObject);
            var host = gameObject.AddComponent<CloudHost>();
            host.runtime = runtime; host.network = Application.internetReachability;
            return host;
        }
        private void Update() {
            var original = runtime;
            if (original == null) return;
            original.Tick();
            var current = Application.internetReachability;
            if (network == NetworkReachability.NotReachable && current != NetworkReachability.NotReachable) original.Reconnect();
            network = current;
        }
        private void OnApplicationPause(bool paused) { if (paused) Flush(); else runtime?.Reconnect(); }
        private void OnApplicationQuit() => Flush();
        private async void Flush() {
            var original = runtime;
            if (original == null) return;
            try { await original.PauseAsync(); }
            catch (Exception error) { UnityEngine.Debug.LogException(error); }
        }
        private void OnDestroy() { var original = runtime; runtime = null; if (original != null) DataCloudSdk.Destroyed(original); }
        public void Dispose() { runtime = null; if (this != null) UnityEngine.Object.Destroy(gameObject); }
    }
}