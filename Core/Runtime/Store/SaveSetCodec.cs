﻿using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace RiseOn.Data {
    // The owner of the security configuration supplies both stable identifiers and 32 bytes of root material.
    // The device identity is context, never a substitute for the game root.
    internal sealed class SaveSetCodec : IDisposable {
        private const int Magic = 0x53534F52; // ROSS, little endian
        private const byte Format = 1, Suite = 1;
        private const int Header = 4 + 3 + 16 + 16 + 4, Tag = 32;
        private enum Domain : byte { Bound = 1, Portable = 2, Cloud = 3 }
        private readonly Domain domain;
        private readonly Guid keyId;
        private readonly byte[] encryption, authentication, owner;
        private bool disposed;
        internal int Limit { get; }
        internal bool IsLocal => domain != Domain.Cloud;

        internal static SaveSetCodec Bound(byte[] root, Guid game, Guid key, int limit, byte[] device) =>
            new SaveSetCodec(root, game, key, limit, Domain.Bound, device);
        internal static SaveSetCodec Portable(byte[] root, Guid game, Guid key, int limit) =>
            new SaveSetCodec(root, game, key, limit, Domain.Portable, Array.Empty<byte>());
        internal static SaveSetCodec Cloud(byte[] root, Guid game, Guid key, int limit, byte[] account) =>
            new SaveSetCodec(root, game, key, limit, Domain.Cloud, account);

        private SaveSetCodec(byte[] root, Guid game, Guid key, int limit, Domain profile, byte[] identity) {
            if (root == null || root.Length != 32 || game == Guid.Empty || key == Guid.Empty)
                throw new ArgumentException("Missing game security configuration.");
            if (identity == null || (profile != Domain.Portable && identity.Length == 0))
                throw new InvalidOperationException("Required save identity unavailable.");
            if (limit < Header + 48 + Tag) throw new ArgumentOutOfRangeException(nameof(limit));
            Limit = limit;
            keyId = key;
            domain = profile;
            owner = profile == Domain.Cloud ? (byte[])identity.Clone() : Array.Empty<byte>();
            encryption = Derive("RiseOn.Data/enc", Array.Empty<byte>());
            authentication = Derive("RiseOn.Data/mac", identity);

            byte[] Derive(string purpose, byte[] context) {
                using var message = new MemoryStream();
                using var writer = new BinaryWriter(message, Encoding.UTF8, true);
                writer.Write(purpose);
                writer.Write(game.ToByteArray());
                writer.Write(key.ToByteArray());
                writer.Write((byte)profile);
                writer.Write(context.Length);
                writer.Write(context);
                using var mac = new HMACSHA256(root);
                return mac.ComputeHash(message.GetBuffer(), 0, checked((int)message.Length));
            }
        }

        private void Check() {
            if (disposed) throw new ObjectDisposedException(nameof(SaveSetCodec));
        }
        public void Dispose() {
            if (disposed) return;
            disposed = true;
            Array.Clear(encryption, 0, encryption.Length);
            Array.Clear(authentication, 0, authentication.Length);
            Array.Clear(owner, 0, owner.Length);
        }

        // Internal wire layout: content identity, revision, account or local book, independent
        // manifest, then one length-delimited payload per entry in canonical GUID order.
        internal int Size(SaveSet value) {
            Check();
            long plain = 16 + 8 + 4 + 4L + (IsLocal ? value.BookSize : owner.Length);
            foreach (var row in value.Parts.Values) plain = checked(plain + 24 + row.Length);
            var size = Header + (plain / 16 + 1) * 16 + Tag;
            if (size > Limit) throw new InvalidDataException("Save exceeds the whole-envelope budget.");
            return (int)size;
        }
        internal byte[] Seal(SaveSet value) {
            var size = Size(value);
            using var plain = new MemoryStream(size - Header - Tag);
            using var writer = new BinaryWriter(plain, Encoding.UTF8, true);
            var info = IsLocal ? value.Book : owner;
            writer.Write(value.Version.ToByteArray());
            writer.Write(value.Revision);
            writer.Write(info.Length);
            writer.Write(info);
            var rows = value.Parts.Values.OrderBy(p => p.Id).ToArray();
            writer.Write(rows.Length);
            foreach (var row in rows) {
                writer.Write(row.Id.ToByteArray());
                writer.Write(row.Schema);
                writer.Write(row.Length);
            }
            foreach (var row in rows) row.Write(writer);
            var buffer = plain.GetBuffer();
            try {
                using var aes = Cipher();
                aes.GenerateIV();
                using var encrypt = aes.CreateEncryptor();
                var cipher = encrypt.TransformFinalBlock(buffer, 0, (int)plain.Length);
                var bytes = new byte[size];
                using var output = new MemoryStream(bytes);
                using var outer = new BinaryWriter(output, Encoding.UTF8, true);
                outer.Write(Magic);
                outer.Write(Format);
                outer.Write(Suite);
                outer.Write((byte)domain);
                outer.Write(keyId.ToByteArray());
                outer.Write(aes.IV);
                outer.Write(cipher.Length);
                outer.Write(cipher);
                if (output.Position != size - Tag) throw new CryptographicException("Unexpected cipher size.");
                using var mac = new HMACSHA256(authentication);
                outer.Write(mac.ComputeHash(bytes, 0, size - Tag));
                return bytes;
            } finally {
                Array.Clear(buffer, 0, buffer.Length);
            }
        }
        private Aes Cipher() {
            var aes = Aes.Create();
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = encryption;
            return aes;
        }
        private static InvalidDataException Invalid() => new InvalidDataException("Save authentication or framing failed.");

        internal SaveSet Open(byte[] input) {
            Check();
            if (input == null || input.Length < Header + 16 + Tag || input.Length > Limit) throw Invalid();
            // Own the bytes through authentication and decryption, even for mutable provider buffers.
            var bytes = (byte[])input.Clone();
            var signed = bytes.Length - Tag;
            using var mac = new HMACSHA256(authentication);
            var expected = mac.ComputeHash(bytes, 0, signed);
            if (!CryptographicOperations.FixedTimeEquals(expected, new ReadOnlySpan<byte>(bytes, signed, Tag))) throw Invalid();
            using var header = new BinaryReader(new MemoryStream(bytes, 0, Header, false));
            if (header.ReadInt32() != Magic) throw Invalid();
            if (header.ReadByte() != Format || header.ReadByte() != Suite)
                throw new NotSupportedException("Unsupported authenticated save format or algorithm.");
            if (header.ReadByte() != (byte)domain || new Guid(header.ReadBytes(16)) != keyId) throw Invalid();
            var iv = header.ReadBytes(16);
            var length = header.ReadInt32();
            if (length != signed - Header || length % 16 != 0) throw Invalid();
            using var aes = Cipher();
            using var decrypt = aes.CreateDecryptor(encryption, iv);
            byte[] plain;
            try { plain = decrypt.TransformFinalBlock(bytes, Header, length); }
            catch (CryptographicException) { throw Invalid(); }
            try { return Parse(plain); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        private SaveSet Parse(byte[] plain) {
            using var stream = new MemoryStream(plain, false);
            using var reader = new BinaryReader(stream);
            long Remaining() => stream.Length - stream.Position;
            if (Remaining() < 32) throw Invalid();
            var version = new Guid(reader.ReadBytes(16));
            long revision = reader.ReadInt64();
            int infoSize = reader.ReadInt32();
            if (infoSize < 0 || infoSize > Remaining() - 4) throw Invalid();
            var info = reader.ReadBytes(infoSize);
            if (!IsLocal && !owner.SequenceEqual(info)) throw Invalid();
            int count = reader.ReadInt32();
            if (count < 0 || count > Remaining() / 25) throw Invalid();
            var manifest = new (Guid id, int schema, int length)[count];
            long payloadSize = Remaining() - 24L * count;
            var previous = Guid.Empty;
            for (int i = 0; i < count; i++) {
                var id = new Guid(reader.ReadBytes(16));
                int schema = reader.ReadInt32(), length = reader.ReadInt32();
                if (id.CompareTo(previous) <= 0 || schema < 1 || length < 1 || length > payloadSize) throw Invalid();
                manifest[i] = (id, schema, length);
                previous = id;
                payloadSize -= length;
            }
            if (payloadSize != 0) throw Invalid();
            var parts = new List<SavePart>(count);
            foreach (var row in manifest) parts.Add(new SavePart(row.id, row.schema, reader.ReadBytes(row.length)));
            return new SaveSet(version, revision, parts, IsLocal ? info : Array.Empty<byte>());
        }
    }
}