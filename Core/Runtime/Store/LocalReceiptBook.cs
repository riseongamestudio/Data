﻿using System;
using RiseOn.Core;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data {
    // A local-only book inside codec1513's authenticated/encrypted envelope.
    // Legacy raw SCB1 cloud receipts remain readable. Cloud wire serialization
    // excludes this entire book; no local receipt can be imported from a provider.
    internal sealed class LocalReceiptBook {
        private const uint Magic = 0x3142524C; // LRB1
        private readonly byte[] cloud;
        private readonly Dictionary<(Guid slot, string name), DataMetadata> entries;
        private LocalReceiptBook(byte[] cloud, Dictionary<(Guid, string), DataMetadata> entries) {
            this.cloud = (byte[])cloud.Clone(); this.entries = entries;
        }
        internal static bool ValidName(string name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 128 &&
            name.All(ch => ch >= 0x21 && ch <= 0x7e);
        internal static LocalReceiptBook Read(byte[] bytes) {
            if (bytes == null) throw new InvalidDataException("Missing local receipt book.");
            var rows = new Dictionary<(Guid, string), DataMetadata>();
            if (bytes.Length == 0) return new LocalReceiptBook(bytes, rows);
            if ((bytes.Length == 164 && BitConverter.ToUInt32(bytes, 0) == 0x31424353) ||
                (bytes.Length == 180 && BitConverter.ToUInt32(bytes, 0) == 0x32424353)) {
                SetCloudBook.ReadCore(bytes);
                return new LocalReceiptBook(bytes, rows);
            }
            using var stream = new MemoryStream(bytes, false);
            using var input = new BinaryReader(stream, new UTF8Encoding(false, true));
            if (input.ReadUInt32() != Magic) throw new InvalidDataException("Unknown local receipt book.");
            var cloudSize = input.ReadInt32();
            if (cloudSize != 0 && cloudSize != 164 && cloudSize != 180) throw new InvalidDataException("Invalid cloud receipt length.");
            var cloud = Exact(cloudSize);
            if (cloud.Length != 0) SetCloudBook.ReadCore(cloud);
            int count = input.ReadInt32();
            if (count < 0 || count > (stream.Length - stream.Position) / 38) throw new InvalidDataException("Invalid receipt count.");
            (Guid slot, string name)? previous = null;
            for (int i = 0; i < count; i++) {
                var slot = new Guid(Exact(16));
                var nameSize = input.ReadUInt16();
                if (nameSize == 0 || nameSize > 128) throw new InvalidDataException("Invalid receipt namespace.");
                var nameBytes = Exact(nameSize);
                if (nameBytes.Any(value => value < 0x21 || value > 0x7e)) throw new InvalidDataException("Invalid receipt namespace.");
                var name = Encoding.ASCII.GetString(nameBytes);
                var version = new Guid(Exact(16));
                var size = input.ReadInt32();
                if (slot == Guid.Empty || version == Guid.Empty || !ValidName(name) || size < 0 ||
                    (previous.HasValue && Compare(previous.Value, (slot, name)) >= 0))
                    throw new InvalidDataException("Invalid or unordered receipt entry.");
                rows.Add((slot, name), new DataMetadata(Exact(size), new MetadataVersion(version)));
                previous = (slot, name);
            }
            if (stream.Position != stream.Length) throw new InvalidDataException("Trailing receipt bytes.");
            return new LocalReceiptBook(cloud, rows);
            byte[] Exact(int size) {
                if (size < 0 || size > stream.Length - stream.Position) throw new InvalidDataException("Truncated receipt book.");
                var result = input.ReadBytes(size);
                if (result.Length != size) throw new InvalidDataException("Truncated receipt book.");
                return result;
            }
        }
        private static int Compare((Guid slot, string name) a, (Guid slot, string name) b) {
            int bySlot = a.slot.CompareTo(b.slot);
            return bySlot != 0 ? bySlot : StringComparer.Ordinal.Compare(a.name, b.name);
        }
        internal IReadOnlyDictionary<string, DataMetadata> For(Guid slot) {
            var copy = new Dictionary<string, DataMetadata>(StringComparer.Ordinal);
            foreach (var row in entries) if (row.Key.slot == slot)
                copy.Add(row.Key.name, new DataMetadata(row.Value.Bytes, row.Value.Version));
            return new System.Collections.ObjectModel.ReadOnlyDictionary<string, DataMetadata>(copy);
        }
        internal DataMetadata Get(Guid slot, string name) => entries.TryGetValue((slot, name), out var row)
            ? row : new DataMetadata(Array.Empty<byte>(), default);
        internal byte[] Update(Guid slot, string name, byte[] bytes, MetadataVersion version) {
            if (slot == Guid.Empty || !ValidName(name) || bytes == null || version.value == Guid.Empty)
                throw new ArgumentException("Invalid local receipt.");
            var copy = new Dictionary<(Guid, string), DataMetadata>(entries);
            copy[(slot, name)] = new DataMetadata(bytes, version);
            return new LocalReceiptBook(cloud, copy).Encode();
        }
        internal static byte[] Cloud(byte[] bytes) => (byte[])Read(bytes).cloud.Clone();
        internal static bool HasCloud(byte[] bytes) => Read(bytes).cloud.Length != 0;
        internal static byte[] WithCloud(byte[] local, byte[] cloud) {
            if (cloud == null || (cloud.Length != 0 && cloud.Length != 164 && cloud.Length != 180)) throw new InvalidDataException("Invalid cloud receipt.");
            if (cloud.Length != 0) SetCloudBook.ReadCore(cloud);
            return new LocalReceiptBook(cloud, Read(local).entries).Encode();
        }
        private byte[] Encode() {
            if (entries.Count == 0) return (byte[])cloud.Clone();
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, new UTF8Encoding(false, true), true);
            writer.Write(Magic); writer.Write(cloud.Length); writer.Write(cloud); writer.Write(entries.Count);
            foreach (var row in entries.OrderBy(x => x.Key.slot).ThenBy(x => x.Key.name, StringComparer.Ordinal)) {
                var name = Encoding.ASCII.GetBytes(row.Key.name); var bytes = row.Value.Bytes;
                writer.Write(row.Key.slot.ToByteArray()); writer.Write((ushort)name.Length); writer.Write(name);
                writer.Write(row.Value.Version.value.ToByteArray()); writer.Write(bytes.Length); writer.Write(bytes);
            }
            return stream.ToArray();
        }
    }
    internal sealed partial class SaveSetStore {
        // An authenticated local receipt transaction shares the whole-set writer.
        // The namespace token prevents overwriting a receipt read before a competing
        // receipt; the exact SaveSet reference also fences intervening content writes.
        internal async Task<Result<MetadataVersion, DataCode>> UpdateReceiptAsync(DataKey key, string name,
            byte[] bytes, MetadataVersion expected, Func<bool> current, CancellationToken token) {
            Check();
            var slot = key?.Id ?? Guid.Empty;
            Result<MetadataVersion, DataCode> Deny(DataCode code, string detail = null) =>
                DataResults.With<MetadataVersion>(code, DataPhase.Metadata, slot, detail: detail, operation: "UpdateMetadataAsync");
            if (current == null || !current() || !Ready || !catalog.Current) return Deny(DataCode.ExternalChange);
            if (!catalog.Has(key)) return Deny(DataCode.InvalidKey);
            if (!LocalReceiptBook.ValidName(name) || bytes == null) return Deny(DataCode.InvalidModel);
            if (token.IsCancellationRequested) return Deny(DataCode.Canceled);
            var basis = live;
            var book = LocalReceiptBook.Read(basis.Book);
            if (book.Get(slot, name).Version != expected) return Deny(DataCode.StaleMetadata);
            var next = new MetadataVersion(Guid.NewGuid());
            var encoded = book.Update(slot, name, bytes, next);
            if (!current() || !Ready || !ReferenceEquals(basis, live) || !catalog.Current) return Deny(DataCode.ExternalChange);
            if (token.IsCancellationRequested) return Deny(DataCode.Canceled);
            // Cancellation after this admission does not erase a durable transaction.
            var result = await Owner.Wait(UpdateBookAsync(basis, encoded));
            if (!result.IsSuccess) return Result<MetadataVersion, DataCode>.Failure(result.Code, result.Error);
            if (!current()) return Deny(DataCode.ExternalChange, "Receipt committed for a retired session. Reload before continuing.");
            return Result<MetadataVersion, DataCode>.Success(next, result.Code);
        }
    }
}