using System;
using UnityEngine;
namespace RiseOn.Data.Cloud {
    internal sealed class CloudHost : MonoBehaviour {
        private NetworkReachability network;
        private void Update() {
            DataCloudSdk.manager?.Tick();
            var current = Application.internetReachability;
            if (network is NetworkReachability.NotReachable && current is not NetworkReachability.NotReachable) DataCloudSdk.manager?.Reconnect();
            network = current;
        }
        private void OnApplicationPause(bool paused) {
            if (paused) Flush(); else Resume();
            static async void Resume() { try { if (DataCloudSdk.manager != null) await DataCloudSdk.manager.ResumeAsync(); } catch (Exception error) { UnityEngine.Debug.LogException(error); } }
        }
        private void OnApplicationQuit() { Flush(); }
        private static async void Flush() { try { if (DataCloudSdk.manager != null) await DataCloudSdk.manager.LifecycleAsync(); } catch (Exception error) { UnityEngine.Debug.LogException(error); } }
        private void OnDestroy() { DataCloudSdk.Destroyed(this); }
    }
}