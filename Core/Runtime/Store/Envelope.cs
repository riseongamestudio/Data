using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
namespace RiseOn.Data {
    internal sealed class Envelope {
        internal Guid Slot;
        internal int Schema;
        internal long Revision;
        internal LocalVersion Version;
        internal Guid Checkpoint;
        internal bool HasPayload;
        internal byte[] Payload = Array.Empty<byte>();
        internal string Cause = "";
        internal readonly Dictionary<string, DataMetadata> Metadata = new(StringComparer.Ordinal);
        internal Envelope Copy() {
            var copy = new Envelope { Slot = Slot, Schema = Schema, Revision = Revision, Version = Version, Checkpoint = Checkpoint, HasPayload = HasPayload, Payload = (byte[])Payload.Clone(), Cause = Cause };
            foreach (var item in Metadata) copy.Metadata.Add(item.Key, new DataMetadata(item.Value.Bytes, item.Value.Version));
            return copy;
        }
        internal byte[] Pack() {
            using var body = new MemoryStream();
            using (var writer = new BinaryWriter(body, Encoding.UTF8, true)) {
                writer.Write(Slot.ToByteArray()); writer.Write(Schema); writer.Write("newtonsoft-json/1"); writer.Write(Revision); writer.Write(Version.value.ToByteArray());
                writer.Write(Checkpoint.ToByteArray()); writer.Write(HasPayload); writer.Write(Cause); writer.Write(Payload.Length); writer.Write(Payload); writer.Write(Hash(Payload));
                writer.Write(Metadata.Count);
                foreach (var item in Metadata.OrderBy(x => x.Key, StringComparer.Ordinal)) { writer.Write(item.Key); writer.Write(item.Value.Version.value.ToByteArray()); var bytes = item.Value.Bytes; writer.Write(bytes.Length); writer.Write(bytes); }
            }
            var data = body.ToArray(); using var output = new MemoryStream();
            using (var writer = new BinaryWriter(output, Encoding.UTF8, true)) { writer.Write(0x524F4441); writer.Write(1); writer.Write(data.Length); writer.Write(Hash(data)); writer.Write(data); }
            return output.ToArray();
        }
        internal static Envelope Unpack(byte[] data, Guid slot) {
            using var input = new MemoryStream(data, false); using var reader = new BinaryReader(input, new UTF8Encoding(false, true));
            if (reader.ReadInt32() is not 0x524F4441) throw new InvalidDataException("Invalid Data envelope.");
            var format = reader.ReadInt32();
            if (format > 1) throw new DataSchemaException(format);
            if (format is not 1) throw new InvalidDataException("Invalid Data envelope version.");
            var length = reader.ReadInt32(); var digest = Exact(reader, 32);
            if (length < 0 || length != input.Length - input.Position) throw new InvalidDataException("Truncated envelope.");
            var body = Exact(reader, length); if (!Hash(body).SequenceEqual(digest)) throw new InvalidDataException("Envelope digest mismatch.");
            using var stream = new MemoryStream(body, false); using var source = new BinaryReader(stream, new UTF8Encoding(false, true));
            var value = new Envelope { Slot = new Guid(Exact(source, 16)), Schema = source.ReadInt32() };
            if (value.Slot != slot || source.ReadString() is not "newtonsoft-json/1") throw new InvalidDataException("Slot or codec mismatch.");
            value.Revision = source.ReadInt64(); value.Version = new LocalVersion(new Guid(Exact(source, 16))); value.Checkpoint = new Guid(Exact(source, 16)); value.HasPayload = source.ReadBoolean(); value.Cause = source.ReadString();
            value.Payload = Sized(source); if (!Hash(value.Payload).SequenceEqual(Exact(source, 32))) throw new InvalidDataException("Payload digest mismatch.");
            if (value.Version.value == Guid.Empty || value.Revision < 0 || (value.HasPayload && (value.Checkpoint == Guid.Empty || value.Schema < 1)) || (!value.HasPayload && (value.Payload.Length is not 0 || value.Checkpoint != Guid.Empty))) throw new InvalidDataException("Invalid checkpoint identity.");
            var count = source.ReadInt32(); if (count < 0 || count > body.Length / 21) throw new InvalidDataException("Invalid metadata count.");
            for (var i = 0; i < count; i++) { var name = source.ReadString(); var version = new MetadataVersion(new Guid(Exact(source, 16))); if (string.IsNullOrWhiteSpace(name) || version.value == Guid.Empty) throw new InvalidDataException("Invalid metadata identity."); value.Metadata.Add(name, new DataMetadata(Sized(source), version)); }
            if (stream.Position != stream.Length) throw new InvalidDataException("Trailing envelope bytes.");
            return value;
            static byte[] Sized(BinaryReader source) { var size = source.ReadInt32(); if (size < 0 || size > source.BaseStream.Length - source.BaseStream.Position) throw new InvalidDataException("Invalid field length."); return Exact(source, size); }
        }
        private static byte[] Exact(BinaryReader reader, int count) { var result = reader.ReadBytes(count); return result.Length == count ? result : throw new EndOfStreamException(); }
        internal static byte[] Hash(byte[] bytes) { using var hash = SHA256.Create(); return hash.ComputeHash(bytes); }
        internal static string HashText(byte[] bytes) { return BitConverter.ToString(Hash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}