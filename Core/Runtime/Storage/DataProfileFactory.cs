﻿using System;

namespace RiseOn.Data {
    // Generated/bootstrap code supplies the configured per-game root and stable
    // game/key ids. This factory never creates or logs key material.
    internal static class DataProfileFactory {
        internal static (string directory, SaveSetCodec codec) CreateFromSettings(DataStorageLocation location, DataSettings settings, DataBindingMode mode) {
            if (settings == null || !settings.TryReadSecurity(out var game, out var key, out var root, out var budget)) throw new InvalidOperationException("Data security configuration is missing or invalid.");
            return Create(location, root, game, key, budget, mode);
        }
        internal static (string directory, SaveSetCodec codec) Create(DataStorageLocation location,
            byte[] root, Guid game, Guid key, int limit, DataBindingMode mode) {
            if (location == null) throw new ArgumentNullException(nameof(location));
            if (root == null || root.Length != 32) throw new InvalidOperationException("Configured Data root material is unavailable.");
            if (game == Guid.Empty || key == Guid.Empty) throw new InvalidOperationException("Configured Data game/key identity is unavailable.");
            var codec = mode == DataBindingMode.On
                ? SaveSetCodec.Bound(root, game, key, limit, location.BindingBytes)
                : SaveSetCodec.Portable(root, game, key, limit);
            return (location.Directory, codec);
        }
    }
}