using System;
using System.Globalization;
using UnityEngine;

namespace RiseOn.Data.Cloud {
    /// <summary>Words of the pack's dialogs. Edit them in settings, or set <see cref="DataCloudSdk.Text"/> to translate them.</summary>
    [Serializable]
    public sealed class DataCloudText {
        public string title = "Choose your progress";
        public string message = "This device and the cloud have different progress. Which one do you want to keep?";
        public string thisDevice = "This device";
        public string cloud = "Cloud";
        public string later = "Later";
        public string unavailable = "This save cannot be opened";
        public string restartTitle = "Account changed";
        public string restartMessage = "Restart the game to continue with this account's progress.";
        public string restart = "Restart";
        /// <summary>iOS lets no app restart itself, so the player closes it and opens it again.</summary>
        public string closeMessage = "Close the game, then open it again to continue with this account's progress.";
        public string close = "Close game";
        /// <summary>iOS: a notification right after the game closed, for players who allowed notifications. Tapping it opens the game.</summary>
        public string reopen = "Tap to continue playing.";

        internal string CloudName(int index, int count) => count == 1 ? cloud : cloud + " " + (index + 1).ToString(CultureInfo.CurrentCulture);
        internal string Describe(DataCloudCopy copy) {
            string time = copy.SavedUtc?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            string line = time == null ? copy.DeviceName : copy.DeviceName == null ? time : time + " · " + copy.DeviceName;
            string about = copy.IsAvailable ? Ask(copy) : unavailable;
            return string.IsNullOrEmpty(about) ? line ?? "" : string.IsNullOrEmpty(line) ? about : about + "\n" + line;
        }
        // A mistake in the game's text must not take the choice away from the player.
        private static string Ask(DataCloudCopy copy) {
            try { return DataCloudSdk.DescribeSave?.Invoke(copy); }
            catch (Exception error) when (error is not OutOfMemoryException) { Debug.LogException(error); return null; }
        }
    }
}