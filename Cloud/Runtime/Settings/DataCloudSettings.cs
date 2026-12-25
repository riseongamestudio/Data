using UnityEngine;

namespace RiseOn.Data.Cloud {
    internal enum AccountChange {
        /// <summary>The player restarts the app, which then opens the other player's save.</summary>
        Restart,
        /// <summary>The game goes on with the save it has until it calls <see cref="DataCloudSdk.SyncAsync"/>.</summary>
        GameHandles
    }

    internal sealed class DataCloudSettings : ScriptableObject {
        internal const string ResourceName = "RiseOnDataCloudSettings";
        internal const string AssetPath = "Assets/RiseOn/Data.Cloud/Resources/RiseOnDataCloudSettings.asset";
        [SerializeField, Tooltip("Your own conflict dialog. Empty uses the built-in view, the platform's native dialog.")] internal DataCloudConflictView customConflictView;
        [SerializeField] internal DataCloudText text = new();
        [SerializeField, Min(1), Tooltip("Progress uploads this many seconds after the last save.")] internal float uploadDelay = 10;
        [SerializeField, Min(1), Tooltip("A game that saves all the time still uploads at least this often, in seconds.")] internal float maximumUploadDelay = 60;
        [SerializeField, Tooltip("What happens when another account signs in while the game runs.")] internal AccountChange accountChange;
        // The pack works without this asset. It exists only when a project changes a default.
        internal static DataCloudSettings Current => Resources.Load<DataCloudSettings>(ResourceName);
    }
}