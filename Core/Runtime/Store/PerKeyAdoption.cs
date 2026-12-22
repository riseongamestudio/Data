using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace RiseOn.Data {
    // Deliberately separate from DataStore: opening that writer can repair or create old files.
    // This converter only reads originals. Its output goes through the current local codec.
    internal sealed class PerKeyAdoption {
        private readonly string destination;
        private readonly string[] roots;
        private readonly StoreFiles files;
        private readonly SaveSetCodec codec;
        private readonly DataKey[] keys;
        private readonly SaveSetCatalog catalog;
        private Dictionary<string, byte[]> snapshot;
        internal PerKeyAdoption(string destination, string previous, SaveSetCodec codec,
            SaveSetCatalog catalog, IReadOnlyCollection<DataKey> keys, IReadOnlyCollection<Guid> expectedKeys, StoreFiles files) {
            if (string.IsNullOrWhiteSpace(destination) || !Path.IsPathRooted(destination) ||
                (previous != null && (string.IsNullOrWhiteSpace(previous) || !Path.IsPathRooted(previous))))
                throw new ArgumentException("Absolute Data store directories required.");
            if (codec == null || !codec.IsLocal) throw new ArgumentException("Current local profile required.");
            if (keys == null || expectedKeys == null || keys.Count == 0 || expectedKeys.Count != keys.Count ||
                expectedKeys.Distinct().Count() != keys.Count || !new HashSet<Guid>(expectedKeys).SetEquals(keys.Select(k => k.Id)))
                throw new InvalidOperationException("Approve the exact complete generated key roster before adoption.");
            catalog.RequireExact(keys);
            this.destination = Path.GetFullPath(destination);
            roots = new[] { this.destination, Path.GetFullPath(previous ?? destination) }.Distinct(StringComparer.Ordinal).ToArray();
            this.codec = codec; this.catalog = catalog; this.keys = keys.OrderBy(k => k.Id).ToArray();
            this.files = files ?? throw new ArgumentNullException(nameof(files));
        }
        private byte[] Read(string path) {
            files.fault?.Invoke(DataPhase.Read, path);
            try {
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length > codec.Limit) throw new IOException("Per-key image exceeds the approved read budget.");
                var bytes = new byte[checked((int)input.Length)];
                for (int at = 0; at < bytes.Length;) {
                    var count = input.Read(bytes, at, bytes.Length - at);
                    if (count == 0) throw new EndOfStreamException();
                    at += count;
                }
                if (input.ReadByte() != -1) throw new IOException("Per-key image changed during read.");
                return bytes;
            } catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
        private static bool Same(byte[] a, byte[] b) => ReferenceEquals(a, b) || (a != null && b != null && a.SequenceEqual(b));
        // Scan all artifact names, including unknown/removed keys, directories and interrupted writes.
        private Dictionary<string, byte[]> Scan() {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots) {
                files.fault?.Invoke(DataPhase.Read, root);
                try {
                    foreach (var path in Directory.EnumerateFileSystemEntries(root)) {
                        if (!PerKeyAdoptionGuard.IsArtifact(Path.GetFileName(path))) continue;
                        if (!result.TryAdd(path, Read(path))) throw new InvalidDataException("Ambiguous per-key artifact.");
                    }
                } catch (DirectoryNotFoundException) { }
            }
            return result;
        }
        private void AssertSource() {
            var now = Scan();
            if (now.Count != snapshot.Count || snapshot.Any(row => !now.TryGetValue(row.Key, out var bytes) || !Same(row.Value, bytes)))
                throw new IOException("Per-key source changed during adoption. Stop all other writers and retry.");
        }
        private void AssertDestination() {
            // Never overwrite even an unreadable/invalid whole-set image.
            if (Read(Path.Combine(destination, "save-set.data")) != null || Read(Path.Combine(destination, "save-set.data.bak")) != null ||
                Read(Path.Combine(destination, "save-set.data.tmp")) != null || Read(Path.Combine(destination, "save-set.data.bak.tmp")) != null)
                throw new IOException("A whole SaveSet already exists; use normal Data boot/recovery.");
        }
        internal void Inspect() {
            AssertDestination(); snapshot = Scan();
            var known = new HashSet<Guid>(keys.Select(k => k.Id));
            foreach (var path in snapshot.Keys) {
                var name = Path.GetFileName(path);
                if (!known.Contains(Guid.ParseExact(name.Substring(0, 32), "N")) ||
                    !(name.Substring(32).Equals(".data", StringComparison.OrdinalIgnoreCase) || name.Substring(32).Equals(".data.bak", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Unknown, marked or unfinished per-key artifacts require explicit owner resolution.");
            }
        }
        private Envelope Decode(byte[] bytes, DataKey key) {
            if (bytes == null) return null;
            try { return Envelope.Unpack(bytes, key.Id); }
            // Only demonstrable envelope corruption permits backup fallback. A newer format is not corrupt.
            catch (InvalidDataException) { return null; }
            catch (EndOfStreamException) { return null; }
            catch (System.Text.DecoderFallbackException) { return null; }
        }
        // Main/owner context: game validation and schema migration must not run on an IO worker.
        internal SaveSet Capture(Func<bool> current) {
            if (snapshot == null) throw new InvalidOperationException("Inspect adoption inputs first.");
            var parts = new List<SavePart>();
            var book = Array.Empty<byte>();
            foreach (var key in keys) {
                if (!current()) throw new OperationCanceledException();
                Envelope selected = null;
                foreach (var root in roots) {
                    byte[] Find(string suffix) {
                        var matches = snapshot.Where(row => string.Equals(Path.GetDirectoryName(row.Key), root, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(Path.GetFileName(row.Key), key.Id.ToString("N") + suffix, StringComparison.OrdinalIgnoreCase)).ToArray();
                        return matches.Length == 0 ? null : matches.Single().Value;
                    }
                    var primary = Find(".data"); var backup = Find(".data.bak");
                    if (primary == null && backup == null) continue;
                    if (selected != null) throw new InvalidDataException("The same key exists in two source stores; resolve the authoritative store explicitly.");
                    // Refuse unsupported schemas even in backup; never silently downgrade progress.
                    var p = Decode(primary, key); var b = Decode(backup, key);
                    if (p?.schema > key.CurrentSchema || b?.schema > key.CurrentSchema)
                        throw new DataSchemaException(Math.Max(p?.schema ?? 0, b?.schema ?? 0));
                    selected = p ?? b ?? throw new InvalidDataException("No valid per-key primary or backup.");
                }
                if (selected == null) throw new InvalidDataException("A roster key has no per-key image. Adoption never invents missing progress.");
                // Empty historical envelopes deliberately represent missing/default state.
                var part = selected.hasPayload ? catalog.Capture(key, key.Decode(selected.schema, selected.payload)) : catalog.Default(key);
                if (!current()) throw new OperationCanceledException();
                parts.Add(part);
                foreach (var entry in selected.metadata)
                    book = LocalReceiptBook.Read(book).Update(key.Id, entry.Key, entry.Value.Bytes, entry.Value.Version);
            }
            // Revision 1 means untouched defaults. This is the player's progress.
            return new SaveSet(Guid.NewGuid(), 2, parts, book);
        }
        // IO worker: all callbacks already completed. New output is authenticated by the exact current profile.
        internal void Publish(SaveSet set, CancellationToken token) {
            token.ThrowIfCancellationRequested(); AssertSource(); AssertDestination();
            var bytes = codec.Seal(set);
            Directory.CreateDirectory(destination);
            var temp = Path.Combine(destination, "save-set.adoption-" + Guid.NewGuid().ToString("N") + ".tmp");
            try {
                files.Write(temp, bytes, DataPhase.TempWrite);
                files.fault?.Invoke(DataPhase.TempVerify, temp);
                Verify(temp);
                token.ThrowIfCancellationRequested(); AssertSource(); AssertDestination();
                // Backup first: interruption after this point leaves a complete authenticated recoverable set.
                var backup = Path.Combine(destination, "save-set.data.bak");
                files.fault?.Invoke(DataPhase.Backup, backup);
                File.Move(temp, backup); Verify(backup);
                // Once a durable image exists cancellation cannot abandon the publication fence.
                files.Write(temp, bytes, DataPhase.TempWrite); Verify(temp); AssertSource();
                var primary = Path.Combine(destination, "save-set.data");
                files.fault?.Invoke(DataPhase.Promote, primary);
                File.Move(temp, primary); Verify(primary); Verify(backup); AssertSource();
            } finally {
                if (File.Exists(temp)) File.Delete(temp); // Only this invocation's uniquely named temporary output.
            }
            void Verify(string path) {
                var readback = Read(path);
                if (!Same(bytes, readback)) throw new IOException("Adoption durable readback mismatch.");
                var opened = codec.Open(readback);
                if (opened.Version != set.Version || opened.Parts.Count != keys.Length)
                    throw new InvalidDataException("Adoption authenticated readback failed.");
            }
        }
    }
}