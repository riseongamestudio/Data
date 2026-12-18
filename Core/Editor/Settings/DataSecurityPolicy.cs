﻿using System;

namespace RiseOn.Data.Editor {
    // Matches codec1513's minimum envelope budget. Never include material in errors.
    internal static class DataSecurityPolicy {
        internal const int MinimumBudget = 123;
        internal static bool ValidIds(string gameId, string keyId) =>
            Guid.TryParse(gameId, out var game) && game != Guid.Empty &&
            Guid.TryParse(keyId, out var key) && key != Guid.Empty;
        internal static bool Valid(string gameId, string keyId, string root, int budget) {
            if (!ValidIds(gameId, keyId) ||
                root == null || root.Length != 64 || budget < MinimumBudget) return false;
            foreach (var ch in root)
                if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F'))) return false;
            return true;
        }

        internal static void RequireEmptyIds(string gameId, string keyId) {
            if (!string.IsNullOrEmpty(gameId) || !string.IsNullOrEmpty(keyId))
                throw new InvalidOperationException("Security IDs already exist; refusing to replace them.");
        }
    }
}