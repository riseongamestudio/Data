using System;
using System.IO;

namespace RiseOn.Data {
    // Evidence is enough to refuse adoption; decoding it is a separate migration policy.
    // Scan all old GUIDs, including keys removed from the current generated catalog.
    internal sealed class PerKeyAdoptionRequiredException : InvalidOperationException {
        internal PerKeyAdoptionRequiredException() : base(
            "Existing per-key Data artifacts require a supported full-set migration. Original data was retained; continue with the legacy version.") { }
    }

    internal sealed class PerKeyAdoptionGuard {
        private readonly string directory, previous;
        private readonly StoreFiles files;
        internal PerKeyAdoptionGuard(string directory, string previous, StoreFiles files) {
            this.directory = Path.GetFullPath(directory);
            if (previous != null && (string.IsNullOrWhiteSpace(previous) || !Path.IsPathRooted(previous)))
                throw new ArgumentException("Absolute previous per-key store directory required.");
            this.previous = previous == null ? this.directory : Path.GetFullPath(previous);
            this.files = files;
        }
        internal void AssertNoData() {
            Inspect(directory);
            if (!string.Equals(directory, previous, StringComparison.Ordinal)) Inspect(previous);
        }
        private void Inspect(string root) {
            files.fault?.Invoke(DataPhase.Read, root);
            try {
                // Do not use Exists: access/IO errors are not evidence of an empty store.
                // Entries (rather than files) also refuse a directory at an old artifact path.
                foreach (var entry in Directory.EnumerateFileSystemEntries(root))
                    if (IsArtifact(Path.GetFileName(entry))) throw new PerKeyAdoptionRequiredException();
            } catch (DirectoryNotFoundException) { /* A never-created old store has no evidence. */ }
        }
        internal static bool IsArtifact(string name) {
            if (name.Length < 37 || !Guid.TryParseExact(name.Substring(0, 32), "N", out _)) return false;
            var tail = name.Substring(32);
            if (tail.Equals(".data", StringComparison.OrdinalIgnoreCase) ||
                tail.Equals(".data.bak", StringComparison.OrdinalIgnoreCase) ||
                tail.Equals(".data.bak.tmp", StringComparison.OrdinalIgnoreCase) ||
                tail.Equals(".data.tmp", StringComparison.OrdinalIgnoreCase) ||
                tail.Equals(".data.imported", StringComparison.OrdinalIgnoreCase) ||
                tail.Equals(".data.imported.tmp", StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var prefix in new[] { ".data.rejected-", ".data.bak.rejected-" })
                if (tail.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    Guid.TryParseExact(tail.Substring(prefix.Length), "N", out _)) return true;
            return false;
        }
    }
}