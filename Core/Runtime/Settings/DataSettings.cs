using System;
using System.Collections.Generic;
using RiseOn.Bootstrapper;
using RiseOn.Serializables;
using UnityEngine;
namespace RiseOn.Data {
    [Serializable]
    internal sealed class DataSlotSettings {
        [SerializeField] internal string symbol = "Progress";
        [SerializeField] internal string guid = Guid.NewGuid().ToString("N");
        [SerializeField] internal SerType model;
        [SerializeField] internal int schema = 1;
        [SerializeField] internal SerType contract;
        [SerializeField] internal SerType legacyImporter;
        [SerializeField, HideInInspector] internal string appliedSymbol;
        [SerializeField, HideInInspector] internal string previousSymbol;
    }
    internal sealed class DataSettings : ScriptableObject {
        internal const string ResourceName = "RiseOnDataSettings";
        internal const string AssetPath = "Assets/RiseOn/Data/Resources/RiseOnDataSettings.asset";
        internal const string GeneratedDirectory = "Assets/RiseOn/Data/Generated";
        [SerializeField] internal List<DataSlotSettings> keys = new();
        [SerializeField] internal BootStepSettings boot = DefaultBoot();
        [SerializeField, HideInInspector] internal string fingerprint;
        [SerializeField, HideInInspector] internal string appliedAuthoring;
        internal static DataSettings Current => Resources.Load<DataSettings>(ResourceName);
        internal static BootStepSettings DefaultBoot() { var value = new BootStepSettings(); value.Stages.Add(new BootStageSettings("LoadLocal", "Loading local data")); value.Actions.Clear(); return value; }
    }
}