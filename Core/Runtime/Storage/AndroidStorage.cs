﻿#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using UnityEngine;
namespace RiseOn.Data {
    internal static class AndroidStorage {
        internal static DataStorageLocation Resolve(DataBindingMode mode) {
            using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
            if (activity == null) throw new PlatformStorageUnavailableException("Android activity unavailable.");
            using var context = activity.Call<AndroidJavaObject>("getApplicationContext");
            using var files = mode == DataBindingMode.On ? context.Call<AndroidJavaObject>("getNoBackupFilesDir") : context.Call<AndroidJavaObject>("getFilesDir");
            var directory = files?.Call<string>("getAbsolutePath");
            if (string.IsNullOrWhiteSpace(directory)) throw new PlatformStorageUnavailableException("Android internal storage unavailable.");
            var previous = System.IO.Path.Combine(Application.persistentDataPath, "RiseOn", "Data");
            if (mode == DataBindingMode.Off) return new DataStorageLocation(System.IO.Path.Combine(directory, "RiseOn", "Data"), directory, "android-portable", false, previous);
            using var settings = new AndroidJavaClass("android.provider.Settings$Secure");
            using var resolver = context.Call<AndroidJavaObject>("getContentResolver");
            var id = settings.CallStatic<string>("getString", resolver, "android_id");
            if (string.IsNullOrWhiteSpace(id)) throw new PlatformStorageUnavailableException("Android ANDROID_ID unavailable.");
            return new DataStorageLocation(System.IO.Path.Combine(directory, "RiseOn", "Data"), directory, "android:" + id, true, previous);
        }
    }
}
#endif