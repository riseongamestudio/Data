using System;
using System.Collections.Generic;

namespace RiseOn.Data.Cloud {
    public readonly struct DataCloudChoice {
        private readonly int choice; // 0 later, 1 this device, 2+ cloud save
        private DataCloudChoice(int choice) { this.choice = choice; }
        /// <summary>Change nothing now. The game keeps this device's progress and can ask again.</summary>
        public static DataCloudChoice Later => default;
        public static DataCloudChoice ThisDevice => new(1);
        /// <param name="index">Position in <see cref="DataCloudConflict.Cloud"/>.</param>
        public static DataCloudChoice Cloud(int index = 0) => index < 0 ? throw new ArgumentOutOfRangeException(nameof(index)) : new(index + 2);
        internal bool IsLater => choice == 0;
        internal bool IsThisDevice => choice == 1;
        internal int CloudIndex => choice - 2;
    }

    /// <summary>One of the saves the player can choose.</summary>
    public sealed class DataCloudCopy {
        private readonly SaveSet set;
        /// <summary>The time the platform reported, or null.</summary>
        public DateTime? SavedUtc { get; }
        /// <summary>The device name the platform reported, or null.</summary>
        public string DeviceName { get; }
        /// <summary>False when the save is damaged or was written by a newer version of the game.</summary>
        public bool IsAvailable { get; }
        internal DataCloudCopy(SaveSet set, DateTime? savedUtc, string deviceName, bool available) {
            this.set = set; SavedUtc = savedUtc; DeviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName; IsAvailable = available && set != null;
        }
        /// <summary>Reads one of the game's saved objects from this copy, for example to show "Level 23" in the dialog.</summary>
        public bool TryRead<T>(DataKey<T> key, out T value) where T : class {
            value = null;
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (!IsAvailable || !set.Parts.TryGetValue(key.Id, out var part)) return false;
            try { value = (T)key.Decode(part.Schema, part.Capture()); return value != null; }
            catch (Exception error) when (error is not OutOfMemoryException) { return false; }
        }
    }

    public sealed class DataCloudConflict {
        public DataCloudCopy ThisDevice { get; }
        public IReadOnlyList<DataCloudCopy> Cloud { get; }
        internal DataCloudConflict(DataCloudCopy local, DataCloudCopy[] cloud) { ThisDevice = local; Cloud = Array.AsReadOnly(cloud); }
    }
}