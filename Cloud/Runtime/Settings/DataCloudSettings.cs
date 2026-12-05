using System;
using System.Collections.Generic;
using RiseOn.Bootstrapper;
using UnityEngine;
namespace RiseOn.Data.Cloud {
    [Serializable]
    internal sealed class CloudSlotSettings {
        [SerializeField] internal string key;
        // Budgets are explicit project decisions, measured over the entire remote envelope.
        [SerializeField] internal int budget;
    }
    internal sealed class DataCloudSettings : ScriptableObject {
        internal const string ResourceName = "RiseOnDataCloudSettings";
        internal const string AssetPath = "Assets/RiseOn/DataCloud/Resources/RiseOnDataCloudSettings.asset";
        [SerializeField] internal List<CloudSlotSettings> keys = new();
        [SerializeField] internal GameObject conflictViewPrefab;
        [SerializeField] internal int viewSortingOrder = 9000;
        [SerializeField] internal int simulationSortingOrder = 31000;
        [SerializeField] internal float debounceSeconds;
        [SerializeField] internal float maximumWaitSeconds;
        [SerializeField] internal BootStepSettings boot = DefaultBoot();
        [SerializeField, HideInInspector] internal string fingerprint;
        internal static DataCloudSettings Current => Resources.Load<DataCloudSettings>(ResourceName);
        internal static BootStepSettings DefaultBoot() { var value = new BootStepSettings(); value.Stages.Add(new BootStageSettings("Sync", "Checking cloud saves")); value.Actions.Clear(); return value; }
    }
}