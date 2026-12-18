﻿#if UNITY_IOS && !UNITY_EDITOR
using System;
using System.IO;
using System.Runtime.InteropServices;
namespace RiseOn.Data {
    internal static class IOSStorage {
        [DllImport("__Internal")] private static extern string RiseOnDataApplicationSupportPath();
        [DllImport("__Internal")] private static extern string RiseOnDataThisDeviceOnlyIdentity();
        [DllImport("__Internal")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool RiseOnDataSetBackupExcluded(string path, [MarshalAs(UnmanagedType.I1)] bool excluded);
        internal static DataStorageLocation Resolve(DataBindingMode mode) {
            var root = RiseOnDataApplicationSupportPath();
            if (string.IsNullOrWhiteSpace(root)) throw new PlatformStorageUnavailableException("iOS Application Support is unavailable.");
            var directory = Path.Combine(root, "RiseOn", "Data");
            var previous = Path.Combine(UnityEngine.Application.persistentDataPath, "RiseOn", "Data");
            if (mode == DataBindingMode.Off) {
                if (!RiseOnDataSetBackupExcluded(directory, false)) throw new PlatformStorageUnavailableException("iOS normal backup policy could not be applied.");
                return new DataStorageLocation(directory, root, "ios-portable", false, previous);
            }
            var identity = RiseOnDataThisDeviceOnlyIdentity();
            if (string.IsNullOrWhiteSpace(identity)) throw new PlatformStorageUnavailableException("iOS ThisDeviceOnly Keychain identity unavailable.");
            if (!RiseOnDataSetBackupExcluded(directory, true)) throw new PlatformStorageUnavailableException("iOS backup exclusion could not be applied.");
            return new DataStorageLocation(directory, root, "ios:" + identity, true, previous);
        }
    }
}
#endif