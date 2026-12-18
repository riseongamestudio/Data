﻿using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace RiseOn.Data {
    internal enum DataBindingMode { Off = 0, On = 1 }

    internal sealed class DataStorageLocation {
        internal string Directory { get; }
        internal string LegacyDirectory { get; }
        // Previous DataSdk per-key store; LegacyDirectory is the game importer root.
        internal string PreviousStoreDirectory { get; }
        internal string BindingContext { get; }
        internal bool BackupExcluded { get; }
        internal byte[] BindingBytes => Encoding.UTF8.GetBytes(BindingContext);
        internal DataStorageLocation(string directory, string legacyDirectory, string bindingContext, bool backupExcluded, string previousStoreDirectory = null) {
            var legacy = legacyDirectory ?? directory;
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory)) throw new ArgumentException("Absolute Data directory required.");
            if (string.IsNullOrWhiteSpace(legacy) || !Path.IsPathRooted(legacy)) throw new ArgumentException("Absolute legacy Data directory required.");
            if (string.IsNullOrWhiteSpace(bindingContext)) throw new PlatformStorageUnavailableException("A stable platform binding identity is unavailable.");
            if (directory.Contains("..", StringComparison.Ordinal) || legacy.Contains("..", StringComparison.Ordinal)) throw new ArgumentException("Path traversal is not a platform storage resolver.");
            var previous = previousStoreDirectory ?? directory;
            if (string.IsNullOrWhiteSpace(previous) || !Path.IsPathRooted(previous) || previous.Contains("..", StringComparison.Ordinal)) throw new ArgumentException("Absolute previous Data store required.");
            PreviousStoreDirectory = previous;
            Directory = directory; LegacyDirectory = legacy; BindingContext = bindingContext; BackupExcluded = backupExcluded;
        }
    }
    internal sealed class PlatformStorageUnavailableException : InvalidOperationException {
        internal PlatformStorageUnavailableException(string message) : base(message) { }
    }

    internal static class PlatformStorage {
        // Editor/managed fixture seam only. Production leaves this null and
        // always executes the platform resolver below; no runtime setter is public.
        internal static Func<DataBindingMode, DataStorageLocation> TestResolver;
        internal static DataStorageLocation Resolve(DataBindingMode mode) {
            if (TestResolver != null) return TestResolver(mode) ?? throw new PlatformStorageUnavailableException("Injected Data storage resolver returned no location.");
            if (Application.isEditor) {
                var fixture = Path.GetFullPath("Library/RiseOn/DataSimulation");
                return new DataStorageLocation(Path.Combine(fixture, "Store"), Path.Combine(fixture, "Legacy"), "editor-fixture", false);
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidStorage.Resolve(mode);
#elif UNITY_IOS && !UNITY_EDITOR
            return IOSStorage.Resolve(mode);
#else
            if (mode == DataBindingMode.On) throw new PlatformStorageUnavailableException("Device-bound Data storage is unsupported on this target.");
            return new DataStorageLocation(Path.Combine(Application.persistentDataPath, "RiseOn", "Data"), Application.persistentDataPath, "portable-storage", false);
#endif
        }
    }
}