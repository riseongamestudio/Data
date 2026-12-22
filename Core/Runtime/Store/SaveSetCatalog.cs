﻿using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace RiseOn.Data {
    // Generated registrations can bind a factory without changing the public key contract.
    internal sealed class SaveSetCatalog {
        private sealed class Entry {
            internal DataKey Key;
            internal Func<object> Create;
            internal Func<Exception, bool> IsInvalid;
        }
        private readonly Dictionary<Guid, Entry> entries = new Dictionary<Guid, Entry>();
        private bool frozen;
        private Func<bool> owns;
        internal bool Current => owns == null || owns();
        internal void Guard(Func<bool> check) {
            if (owns != null) throw new InvalidOperationException("Catalog already has a session.");
            owns = check ?? throw new ArgumentNullException(nameof(check));
        }
        private void RequireCurrent() {
            if (!Current) throw new InvalidOperationException("Data catalog session retired.");
        }
        internal void Add<T>(DataKey<T> key, Func<T> create, Func<Exception, bool> invalidModel = null) where T : class {
            if (frozen) throw new InvalidOperationException("Catalog has already been bound.");
            if (key == null || create == null) throw new ArgumentNullException();
            entries.Add(key.Id, new Entry { Key = key, Create = create, IsInvalid = invalidModel });
        }
        internal void RequireExact(IReadOnlyCollection<DataKey> registered) {
            if (registered.Count == 0 || entries.Count != registered.Count)
                throw new InvalidOperationException("Register every save-set key.");
            foreach (var key in registered)
                if (!Has(key)) throw new InvalidOperationException("Catalog does not match generated key identities.");
        }
        internal void Freeze() => frozen = true;
        internal bool Has(DataKey key) => key != null && entries.TryGetValue(key.Id, out var item) && ReferenceEquals(item.Key, key);
        internal DataKey Key(Guid id) => entries.TryGetValue(id, out var item) ? item.Key : null;
        internal SavePart Capture(DataKey key, object snapshot) {
            if (!Has(key)) throw new ArgumentException("Unknown key.");
            RequireCurrent();
            var data = key.Encode(snapshot);
            RequireCurrent();
            key.Decode(key.CurrentSchema, data);
            RequireCurrent();
            return new SavePart(key.Id, key.CurrentSchema, data);
        }
        internal SavePart Default(DataKey key) {
            RequireCurrent();
            return Capture(key, entries[key.Id].Create());
        }
        internal SaveSet Defaults() {
            var parts = new List<SavePart>(entries.Count);
            foreach (var item in entries.Values) parts.Add(Default(item.Key));
            return new SaveSet(Guid.NewGuid(), 1, parts, Array.Empty<byte>());
        }

        // A thrown game callback is not proof of corruption. Only explicit model rejections
        // or a separate, contract-free syntax check can authorize rejecting an entire image.
        private static bool Malformed(byte[] bytes) {
            try {
                using var input = new StringReader(new UTF8Encoding(false, true).GetString(bytes));
                using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None, MaxDepth = null, SupportMultipleContent = true };
                var seen = false;
                var complete = false;
                while (reader.Read()) {
                    if (complete) throw new SnapshotContractException("Unexpected data after the snapshot.");
                    if (reader.TokenType == JsonToken.Comment) continue;
                    if (!seen && reader.TokenType == JsonToken.Null) return true;
                    seen = true;
                    complete = reader.Depth == 0 && reader.TokenType != JsonToken.StartObject &&
                        reader.TokenType != JsonToken.StartArray && reader.TokenType != JsonToken.StartConstructor;
                }
                return !seen || reader.Depth != 0 ||
                    reader.TokenType is JsonToken.StartArray or JsonToken.StartObject or JsonToken.PropertyName;
            } catch (DecoderFallbackException) { return true; }
            catch (JsonReaderException) { return true; }
        }

        // A null value signals proven model corruption. All other failures stop recovery.
        // Scan first so a corrupt sibling cannot silently downgrade an unsupported save.
        internal SaveSet Validate(SaveSet set, Func<bool> stillCurrent = null) {
            foreach (var part in set.Parts.Values) {
                if (!entries.TryGetValue(part.Id, out var item) || part.Schema > item.Key.CurrentSchema)
                    throw new DataSchemaException(part.Schema);
            }
            var migrated = new List<(DataKey key, object value)>();
            var corrupt = false;
            foreach (var part in set.Parts.Values) {
                // Cloud validation can re-enter authentication through a contract.
                // Never invoke the next model callback after losing this observation.
                if (!Current || (stillCurrent != null && !stillCurrent())) return null;
                var item = entries[part.Id];
                var bytes = part.Capture();
                if (part.Schema != item.Key.CurrentSchema) {
                    // Old-schema decoding wraps both syntax failures and operational
                    // migration errors. Classify proven damaged input before invoking it.
                    if (Malformed(bytes)) { corrupt = true; continue; }
                    try { migrated.Add((item.Key, item.Key.Decode(part.Schema, bytes))); }
                    catch (MigrationException) { throw; }
                    catch (Exception error) { throw new MigrationException("Migrated model failed validation.", error); }
                    continue;
                }
                try { item.Key.Decode(part.Schema, bytes); }
                catch (SnapshotContractException) { throw; }
                catch (Exception error) when (!(error is OperationCanceledException || error is OutOfMemoryException)) {
                    if (!Current || (stillCurrent != null && !stillCurrent())) return null;
                    if (!Malformed(bytes) && item.IsInvalid?.Invoke(error) != true) throw;
                    corrupt = true;
                }
            }
            if (!Current || corrupt) return null;
            var edits = new List<SavePart>();
            foreach (var migration in migrated) {
                if (!Current || (stillCurrent != null && !stillCurrent())) return null;
                try { edits.Add(Capture(migration.key, migration.value)); }
                catch (Exception error) { throw new MigrationException("Migrated model cannot be saved.", error); }
            }
            foreach (var item in entries.Values) {
                if (!Current || (stillCurrent != null && !stillCurrent())) return null;
                if (!set.Parts.ContainsKey(item.Key.Id)) edits.Add(Default(item.Key));
            }
            return edits.Count == 0 ? set : set.Apply(edits, set.Book);
        }
    }
}