using System;
using System.Globalization;
using UnityEngine;

namespace RiseOn.Data.Cloud {
    /// <summary>Words of the default conflict dialog. Edit them in settings, or set <see cref="DataCloudSdk.Text"/> to translate them.</summary>
    [Serializable]
    public sealed class DataCloudText {
        public string title = "Choose your progress";
        public string message = "This device and the cloud have different progress. Which one do you want to keep?";
        public string thisDevice = "This device";
        public string cloud = "Cloud";
        public string later = "Later";
        public string unavailable = "This save cannot be opened";

        internal string CloudName(int index, int count) => count == 1 ? cloud : cloud + " " + (index + 1).ToString(CultureInfo.CurrentCulture);
        internal string Describe(DataCloudCopy copy) {
            string time = copy.SavedUtc?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            string line = time == null ? copy.DeviceName : copy.DeviceName == null ? time : time + " · " + copy.DeviceName;
            return copy.IsAvailable ? line ?? "" : string.IsNullOrEmpty(line) ? unavailable : line + "\n" + unavailable;
        }
    }
}