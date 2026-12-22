using System;
using RiseOn.Auth;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Cloud.Editor {
    [InitializeOnLoad]
    internal static class CloudSimulation {
        private static SimulatedCloud current;
        static CloudSimulation() {
            DataCloudSdk.platformFactory = _ => current = new SimulatedCloud(() => AuthSdk.State.Self?.Id, () => CloudSimulationSettings.instance.scenario);
            DataCloudSdk.editorView = CloudSimulationView.ChooseAsync;
            EditorApplication.playModeStateChanged += state => { if (state == PlayModeStateChange.ExitingPlayMode) { DataCloudSdk.Shutdown(); CloudSimulationView.Stop(); current = null; } };
        }
        internal static void PutFromOtherDevice(bool racing) {
            var sync = DataCloudSdk.sync;
            if (!Application.isPlaying || sync == null || current == null) throw new InvalidOperationException("Enter Play mode, sign in and let the game boot first.");
            var (filename, player, bytes) = sync.SealAsOtherDevice();
            current.PutFromOtherDevice(filename, player, bytes, racing);
        }
        internal static void Clear() {
            if (Application.isPlaying) throw new InvalidOperationException("Stop Play mode before clearing the simulated cloud.");
            SimulatedCloud.Clear();
        }
    }
}