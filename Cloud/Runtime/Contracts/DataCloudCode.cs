namespace RiseOn.Data.Cloud {
    public enum DataCloudCode {
        /// <summary>This device and the cloud hold the same progress.</summary>
        Synced,
        /// <summary>The cloud has nothing newer. This device's progress is still on its way up and will be confirmed later.</summary>
        UploadPending,
        NotReady, NotConfigured, Unsupported, NotSignedIn, Offline, Unavailable,
        /// <summary>The cloud holds other progress. Call SyncAsync when the game can show a dialog and reload its data.</summary>
        NeedsSync,
        /// <summary>The player has not chosen between this device and the cloud yet.</summary>
        ConflictPending,
        TooLarge,
        /// <summary>The cloud save is damaged, or a newer version of the game wrote it. It is never overwritten.</summary>
        InvalidCloudSave,
        LocalError, SessionChanged, ViewError
    }
}