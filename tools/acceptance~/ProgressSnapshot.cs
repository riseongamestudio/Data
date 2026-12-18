﻿using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RiseOn.Data;
using UnityEngine;
namespace RiseOn.Data.Acceptance {
    public sealed class ProgressSnapshot {
        public int Level;
        public NestedSnapshot Child;
        public Dictionary<string, NestedSnapshot> Inventory;
        public JsonOnlySnapshot Preserved;
        public ProgressSnapshot() { }
    }
    public sealed class NestedSnapshot { public int Count; public NestedSnapshot() { } }
    public sealed class JsonOnlySnapshot {
        public int Value;
        public bool ConstructorRan;
        public JsonOnlySnapshot() { ConstructorRan = true; }
    }
#if DATA_ACCEPTANCE_READY
    internal sealed class PlayerProbe : MonoBehaviour {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Create() {
            if (!Application.isEditor) new GameObject("Data acceptance probe").AddComponent<PlayerProbe>();
        }
        private async void Start() {
            try {
                var result = await DataSdk.Boot.WhenReady();
                if (!result.AllowsDependents) throw new Exception(result.Failure?.Message);
                var key = RiseOn.Data.Generated.DataKeys.Progress;
                var read = DataSdk.Load(key);
                var level = read.Code is DataCode.Missing ? 1 : read.Value.Level + 1;
                var fixture = System.Text.Encoding.UTF8.GetBytes("{\"Level\":" + level + ",\"Child\":{\"Count\":3},\"Inventory\":{\"coin\":{\"Count\":7}},\"Preserved\":{\"Value\":42}}");
                var decoded = DataSdk.DecodeSnapshot(key, 1, fixture);
                if (!decoded.IsSuccess || !decoded.Value.Preserved.ConstructorRan) throw new Exception("JSON-only constructor was stripped.");
                var model = decoded.Value;
                var saved = await DataSdk.SaveAsync(key, model, read.Version); model.Child.Count = 999;
                if (!saved.IsSuccess) throw new Exception(saved.ToString());
                var loaded = DataSdk.Load(key);
                if (loaded.Value.Level != level || loaded.Value.Child.Count != 3 || loaded.Value.Inventory["coin"].Count != 7 || !loaded.Value.Preserved.ConstructorRan || loaded.Value.Preserved.Value != 42) throw new Exception("Nested JSON/ctor/detachment failed.");
                var metadata = DataSdk.ReadCommittedBytes(key, loaded.Version).GetMetadata("probe");
                var updated = await DataSdk.UpdateMetadataAsync(key, "probe", new byte[] { (byte)level }, metadata.Version);
                if (!updated.IsSuccess) throw new Exception(updated.ToString());
                var same = await DataSdk.SaveAsync(key, loaded.Value, loaded.Version);
                if (!same.IsSuccess || same.Value.Version != loaded.Version) throw new Exception("No-op CAS failed.");
                if (!(await DataSdk.FlushAsync()).IsSuccess) throw new Exception("Flush failed.");
                UnityEngine.Debug.Log($"DATA_PROBE_PASS level={level} platform={UnityEngine.Application.platform} nested=3 inventory=7 jsonOnlyCtor=true checkpoint={saved.Value.Checkpoint}");
            } catch (Exception error) { UnityEngine.Debug.LogError("DATA_PROBE_FAIL " + error); }
        }
    }
    internal static class ConditionalProbe {
#if UNITY_EDITOR
        internal static DataKey<ProgressSnapshot> Editor => RiseOn.Data.Generated.DataKeys.Progress;
#endif
#if UNITY_ANDROID
        internal static DataKey<ProgressSnapshot> Android => RiseOn.Data.Generated.DataKeys.Progress;
#elif UNITY_IOS
        internal static DataKey<ProgressSnapshot> IOS => RiseOn.Data.Generated.DataKeys.Progress;
#endif
#if DEBUG_TOOLS
        internal static DataKey<ProgressSnapshot> Tools => RiseOn.Data.Generated.DataKeys.Progress;
#endif
    }
#endif
}