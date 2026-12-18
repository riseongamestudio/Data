﻿using UnityEditor;
namespace RiseOn.Data.Cloud.Editor {
    [FilePath("Library/RiseOn/DataCloudSimulation/Settings.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class CloudSimulationSettings : ScriptableSingleton<CloudSimulationSettings> {
        public CloudScenario scenario;
        public string identity = "simulation-icloud";
        internal void Store() { Save(true); }
    }
}