using System;
using System.Security.Cryptography;

namespace RiseOn.Data.Editor {
    // Matches codec1513's minimum envelope budget. Never include material in errors.
    internal static class DataSecurityPolicy {
        internal const int MinimumBudget = 123;
        internal const int DefaultBudget = 1048576;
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

        internal static bool Missing(DataSettings settings) =>
            string.IsNullOrEmpty(settings.gameId) || string.IsNullOrEmpty(settings.keyId) ||
            string.IsNullOrEmpty(settings.rootMaterialHex) || settings.saveBudget == 0;

        // Never replaces a value: a new ID or key makes this game's saves unreadable.
        internal static void Fill(DataSettings settings) {
            RiseOn.Core.Editor.IssueService.RequireMutation();
            if (string.IsNullOrEmpty(settings.gameId)) settings.gameId = Guid.NewGuid().ToString();
            if (string.IsNullOrEmpty(settings.keyId)) settings.keyId = Guid.NewGuid().ToString();
            if (string.IsNullOrEmpty(settings.rootMaterialHex)) settings.rootMaterialHex = NewRootMaterial();
            if (settings.saveBudget == 0) settings.saveBudget = DefaultBudget;
        }

        private static string NewRootMaterial() {
            var bytes = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            var text = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            Array.Clear(bytes, 0, bytes.Length);
            return text;
        }
    }
}