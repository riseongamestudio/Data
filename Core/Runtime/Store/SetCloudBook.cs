using System;
using System.IO;
using System.Security.Cryptography;

namespace RiseOn.Data {
    // These bytes live exclusively in the encrypted local book. Head digests identify
    // exact authenticated cloud bytes, including their IV, rather than model JSON.
    internal readonly struct SetHead : IEquatable<SetHead> {
        internal Guid Id { get; }
        internal string Digest { get; }
        internal bool Empty => Id == Guid.Empty;
        internal SetHead(Guid id, string digest) {
            if ((id == Guid.Empty) != (digest == null)) throw new InvalidDataException("Incomplete cloud head.");
            if (digest != null && Convert.FromBase64String(digest).Length != 32)
                throw new InvalidDataException("Invalid cloud digest.");
            Id = id;
            Digest = digest;
        }
        internal static string Hash(byte[] data) {
            using var hash = SHA256.Create();
            return Convert.ToBase64String(hash.ComputeHash(data));
        }
        public bool Equals(SetHead other) => Id == other.Id && Digest == other.Digest;
        public override bool Equals(object value) => value is SetHead other && Equals(other);
        public override int GetHashCode() => Id.GetHashCode();
    }

    internal sealed class SetCloudBook {
        private const uint Magic = 0x31424353;
        private const uint ImportMagic = 0x32424353; // SCB2: explicit pending remote-choice checkpoint // SCB1
        internal string Owner { get; }
        internal SetHead Base { get; }
        internal Guid Acknowledged { get; }
        internal SetHead Pending { get; }
        internal Guid Attempt { get; }
        internal Guid PendingLocal { get; }
        internal bool Dirty(SaveSet local) => Acknowledged != local.Version;

        private SetCloudBook(string owner, SetHead basis, Guid acknowledged, SetHead pending, Guid attempt, Guid pendingLocal = default) {
            if (string.IsNullOrEmpty(owner) || Convert.FromBase64String(owner).Length != 32 ||
                (acknowledged != Guid.Empty && acknowledged != basis.Id) || pending.Empty != (attempt == Guid.Empty) || (pending.Empty && pendingLocal != Guid.Empty))
                throw new InvalidDataException("Inconsistent cloud bookkeeping.");
            Owner = owner;
            Base = basis;
            Acknowledged = acknowledged;
            Pending = pending;
            Attempt = attempt;
            PendingLocal = pendingLocal;
        }
        internal static SetCloudBook Bind(string owner) => new SetCloudBook(owner, default, default, default, default);
        internal SetCloudBook Prepare(SetHead payload) {
            if (payload.Empty || !Pending.Empty) throw new InvalidOperationException("Resolve any prior attempt first.");
            return new SetCloudBook(Owner, Base, Acknowledged, payload, Guid.NewGuid());
        }
        internal SetCloudBook PrepareImport(SetHead payload, Guid expectedLocal) {
            if (payload.Empty || !Pending.Empty || expectedLocal == Guid.Empty) throw new InvalidOperationException("A current local choice checkpoint is required.");
            return new SetCloudBook(Owner, Base, Acknowledged, payload, Guid.NewGuid(), expectedLocal);
        }
        internal SetCloudBook ClearRejected() => new SetCloudBook(Owner, Base, Acknowledged, default, default);
        internal SetCloudBook Accept(SetHead remote) {
            if (remote.Empty || (!Pending.Empty && !Pending.Equals(remote))) throw new InvalidOperationException("Unrelated receipt.");
            return new SetCloudBook(Owner, remote, remote.Id, default, default);
        }
        internal SetCloudBook Rebase(SetHead remote) {
            if (!Pending.Empty || remote.Empty) throw new InvalidOperationException("A resolved head is required.");
            return new SetCloudBook(Owner, remote, default, default, default);
        }

        // Constant size. The zero-initialized digest is reserved for absent heads only.
        internal byte[] Encode() {
            using var bytes = new MemoryStream();
            using var output = new BinaryWriter(bytes);
            output.Write(PendingLocal == Guid.Empty ? Magic : ImportMagic);
            output.Write(Convert.FromBase64String(Owner));
            Write(Base);
            output.Write(Acknowledged.ToByteArray());
            Write(Pending);
            output.Write(Attempt.ToByteArray());
            if (PendingLocal != Guid.Empty) output.Write(PendingLocal.ToByteArray());
            return bytes.ToArray();
            void Write(SetHead head) {
                output.Write(head.Id.ToByteArray());
                output.Write(head.Empty ? new byte[32] : Convert.FromBase64String(head.Digest));
            }
        }
        // The account whose cloud this save went to or came from. Null: it never belonged to one.
        internal static string OwnerOf(SaveSet save) => LocalReceiptBook.HasCloud(save.Book) ? Read(save.Book).Owner : null;
        internal static SetCloudBook Read(byte[] data) => ReadCore(LocalReceiptBook.Cloud(data));
        internal static SetCloudBook ReadCore(byte[] data) {
            if (data == null || data.Length != 164 && data.Length != 180) throw new InvalidDataException("Invalid cloud book size.");
            using var input = new BinaryReader(new MemoryStream(data, false));
            var magic = input.ReadUInt32();
            if (!(magic == Magic && data.Length == 164) && !(magic == ImportMagic && data.Length == 180))
                throw new NotSupportedException("Unsupported cloud book.");
            var owner = Convert.ToBase64String(input.ReadBytes(32));
            var basis = ReadHead(); var acknowledged = ReadGuid(); var pending = ReadHead(); var attempt = ReadGuid();
            var pendingLocal = magic == ImportMagic ? ReadGuid() : Guid.Empty;
            if (magic == ImportMagic && pendingLocal == Guid.Empty) throw new InvalidDataException("Missing import checkpoint.");
            return new SetCloudBook(owner, basis, acknowledged, pending, attempt, pendingLocal);
            Guid ReadGuid() => new Guid(input.ReadBytes(16));
            SetHead ReadHead() {
                var id = ReadGuid();
                var digest = input.ReadBytes(32);
                if (id != Guid.Empty) return new SetHead(id, Convert.ToBase64String(digest));
                foreach (byte b in digest) if (b != 0) throw new InvalidDataException("Dangling digest.");
                return default;
            }
        }
    }
}