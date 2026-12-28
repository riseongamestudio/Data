using UnityEditor;

namespace RiseOn.Data.Cloud.Editor {
    internal enum CloudScenario { Online, Offline, NoAnswer, WriteFails, WriteReplyLost }

    [FilePath("UserSettings/RiseOn/DataCloudSimulation/Settings.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class CloudSimulationSettings : ScriptableSingleton<CloudSimulationSettings> {
        public CloudScenario scenario;
        internal void Store() { Save(true); }
    }
}