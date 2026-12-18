﻿using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data.Cloud {
    // Trusted package seam, not a public developer extension or ordinary-write adapter.
    // RunAsync MUST serialize all reads/writes atomically at the remote authority.
    // ReadServerAsync MUST return server data/absence; cache and failures must throw.
    internal interface ISetTransactionStore {
        Task<T> RunAsync<T>(Func<ISetTransaction, Task<T>> body);
        Task<string> ReadServerAsync(string record);
    }
    internal interface ISetTransaction {
        Task<string> GetAsync(string record);
        void Set(string record, string wire);
    }

    internal sealed class TransactionalSetProvider : IConditionalSetProvider, ISetRecoverySource, ISetAppliedReadback {
        private const string HeadRecord = "head", Absent = "absent-v1";
        private readonly ISetTransactionStore store;
        private readonly string scope, owner;
        private readonly int budget;
        // Thread-safe generation fence only: retry callbacks must never sample
        // Unity/Auth UI state or invoke game callbacks on an SDK worker thread.
        private readonly Func<bool> current;
        internal TransactionalSetProvider(ISetTransactionStore store, string scope, string owner, int budget, Func<bool> current) {
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            if (string.IsNullOrWhiteSpace(scope) || scope.Length > 1024 || string.IsNullOrWhiteSpace(owner) ||
                Convert.FromBase64String(owner).Length != 32 || budget < 128) throw new ArgumentException("Invalid authority scope/budget.");
            this.scope = scope; this.owner = owner; this.budget = budget;
            this.current = current ?? throw new ArgumentNullException(nameof(current));
        }
        private void Check() { if (!current()) throw new InvalidOperationException("Authority session retired."); }
        private static string AttemptRecord(Guid attempt) => "attempt-" + attempt.ToString("N");
        private void Identity(string requested, Guid attempt, SetHead payload) {
            if (requested != owner || attempt == Guid.Empty || payload.Empty) throw new InvalidDataException("Foreign or incomplete request.");
        }
        public async Task<SetRecoveryRead> ReadAsync(string expectedOwner, int byteLimit, CancellationToken token) {
            Check(); token.ThrowIfCancellationRequested();
            if (expectedOwner != owner || byteLimit < 1) throw new InvalidDataException("Foreign read or invalid budget.");
            var wire = await store.ReadServerAsync(HeadRecord);
            Check(); token.ThrowIfCancellationRequested();
            if (wire == null) return new SetRecoveryRead(owner, SetReadKind.ConfirmedAbsent, Absent);
            var head = ReadHead(wire);
            if (head.Bytes.Length > byteLimit) throw new InvalidDataException("Read exceeds caller budget.");
            return new SetRecoveryRead(owner, SetReadKind.Single, head.Context, head.Bytes);
        }
        public async Task<SetReply> CompareAndWriteAsync(SetCloudSync.Request request) {
            Check();
            if (request == null) throw new ArgumentNullException(nameof(request));
            Identity(request.Owner, request.Attempt, request.Payload);
            var bytes = request.Bytes; // One immutable capture, outside retryable callback.
            if (bytes.Length == 0 || bytes.Length > budget || SetHead.Hash(bytes) != request.Payload.Digest ||
                request.BranchDigests != null ||
                !(request.ExpectedKind == SetReadKind.Single && !request.Expected.Empty ||
                  request.ExpectedKind == SetReadKind.ConfirmedAbsent && request.Expected.Empty) ||
                string.IsNullOrEmpty(request.Context) || request.Context.Length > 1024)
                throw new InvalidDataException("Unsupported or inconsistent conditional payload.");
            var fingerprint = SetHead.Hash(Pack(w => {
                w.Write("request"); w.Write(request.Attempt.ToByteArray()); w.Write((int)request.ExpectedKind);
                Write(w, request.Expected); w.Write(request.Context); Write(w, request.Payload);
            }));
            var context = SetHead.Hash(Pack(w => { w.Write("context"); w.Write(request.Attempt.ToByteArray()); w.Write(fingerprint); }));
            var nextHead = PackText(w => { w.Write("head"); w.Write(context); Write(w, request.Payload); w.Write(bytes.Length); w.Write(bytes); });
            var result = await store.RunAsync(async tx => {
                Check();
                var previous = await tx.GetAsync(AttemptRecord(request.Attempt));
                var headWire = await tx.GetAsync(HeadRecord); // All reads before any writes.
                Check();
                if (previous != null) {
                    var receipt = ReadAttempt(previous, request.Attempt, request.Payload);
                    if (receipt.Fingerprint != "" && receipt.Fingerprint != fingerprint)
                        throw new InvalidDataException("Attempt reused with a different request.");
                    return receipt.Applied ? SetReply.SdkAccepted : SetReply.TerminalNotApplied;
                }
                var head = headWire == null ? null : ReadHead(headWire);
                var matches = head == null
                    ? request.ExpectedKind == SetReadKind.ConfirmedAbsent && request.Context == Absent
                    : request.ExpectedKind == SetReadKind.Single && request.Expected.Equals(head.Head) && request.Context == head.Context;
                // CAS mismatch COMMITS the rejection receipt; it must not abort it away.
                tx.Set(AttemptRecord(request.Attempt), AttemptWire(request.Attempt, request.Payload, fingerprint, matches, matches ? bytes : null));
                if (matches) tx.Set(HeadRecord, nextHead);
                return matches ? SetReply.SdkAccepted : SetReply.TerminalNotApplied;
            });
            Check(); // A late response cannot grant a retired actor authority.
            return result;
        }
        public async Task<bool> PermanentlyRejectedAsync(string expectedOwner, Guid attempt, SetHead payload) {
            Check(); Identity(expectedOwner, attempt, payload);
            var result = await store.RunAsync(async tx => {
                Check();
                var previous = await tx.GetAsync(AttemptRecord(attempt));
                Check();
                if (previous != null) return !ReadAttempt(previous, attempt, payload).Applied;
                // Same transaction namespace as dispatch: first serialized outcome wins.
                tx.Set(AttemptRecord(attempt), AttemptWire(attempt, payload, "", false));
                return true;
            });
            Check(); return result;
        }
        public async Task<byte[]> ReadAppliedAsync(string expectedOwner, Guid attempt, SetHead payload, int byteLimit) {
            Check(); Identity(expectedOwner, attempt, payload);
            if (byteLimit < 1) throw new InvalidDataException("Invalid historical read budget.");
            // The immutable server receipt owns the bytes. Never substitute a
            // supplied request buffer, local archive, current head or cached result.
            var wire = await store.ReadServerAsync(AttemptRecord(attempt));
            Check();
            if (wire == null) return null;
            var receipt = ReadAttempt(wire, attempt, payload);
            if (!receipt.Applied || receipt.Bytes == null) return null;
            if (receipt.Bytes.Length > byteLimit) throw new InvalidDataException("Historical read exceeds caller budget.");
            return (byte[])receipt.Bytes.Clone();
        }
        private string AttemptWire(Guid attempt, SetHead payload, string fingerprint, bool applied, byte[] bytes = null) =>
            PackText(w => {
                w.Write("attempt"); w.Write(attempt.ToByteArray()); Write(w, payload); w.Write(fingerprint); w.Write(applied);
                // Optional v1 extension: old receipts end before this field and
                // remain replay/fence compatible, but cannot settle history.
                w.Write(bytes?.Length ?? 0); if (bytes != null) w.Write(bytes);
            });
        private sealed class HeadValue { internal string Context; internal SetHead Head; internal byte[] Bytes; }
        private sealed class Receipt { internal string Fingerprint; internal bool Applied; internal byte[] Bytes; }
        private HeadValue ReadHead(string wire) => Open(wire, "head", r => {
            var value = new HeadValue { Context = r.ReadString(), Head = Read(r) };
            var length = r.ReadInt32();
            if (value.Context.Length != 44 || value.Head.Empty || length < 1 || length > budget)
                throw new InvalidDataException("Invalid authority head.");
            value.Bytes = r.ReadBytes(length);
            if (value.Bytes.Length != length || SetHead.Hash(value.Bytes) != value.Head.Digest)
                throw new InvalidDataException("Truncated or damaged authority envelope.");
            return value;
        });
        private Receipt ReadAttempt(string wire, Guid attempt, SetHead payload) => Open(wire, "attempt", r => {
            if (new Guid(r.ReadBytes(16)) != attempt || !Read(r).Equals(payload)) throw new InvalidDataException("Foreign attempt receipt.");
            var value = new Receipt { Fingerprint = r.ReadString(), Applied = r.ReadBoolean() };
            if ((value.Fingerprint.Length != 0 && value.Fingerprint.Length != 44) || value.Applied && value.Fingerprint.Length == 0)
                throw new InvalidDataException("Invalid attempt fingerprint.");
            if (r.BaseStream.Position != r.BaseStream.Length) {
                var length = r.ReadInt32();
                if (length < 0 || length > budget || (!value.Applied && length != 0) || (value.Applied && length == 0))
                    throw new InvalidDataException("Invalid historical envelope length.");
                if (length != 0) {
                    value.Bytes = r.ReadBytes(length);
                    if (value.Bytes.Length != length || SetHead.Hash(value.Bytes) != payload.Digest)
                        throw new InvalidDataException("Historical envelope damaged or unrelated.");
                }
            }
            return value;
        });
        private byte[] Pack(Action<BinaryWriter> write) {
            using var buffer = new MemoryStream();
            using (var output = new BinaryWriter(buffer, new UTF8Encoding(false, true), true)) {
                output.Write(1); output.Write(scope); output.Write(owner); write(output);
            }
            return buffer.ToArray();
        }
        private string PackText(Action<BinaryWriter> write) => Convert.ToBase64String(Pack(write));
        private T Open<T>(string wire, string kind, Func<BinaryReader, T> read) {
            // Base64 encoding is intentional: budget must include this extra wire cost.
            if (wire == null || wire.Length > ((long)budget + 4096) * 2) throw new InvalidDataException("Oversized authority record.");
            using var buffer = new MemoryStream(Convert.FromBase64String(wire), false);
            using var input = new BinaryReader(buffer, new UTF8Encoding(false, true));
            if (input.ReadInt32() != 1 || input.ReadString() != scope || input.ReadString() != owner || input.ReadString() != kind)
                throw new InvalidDataException("Foreign authority record or wire version.");
            var value = read(input);
            if (buffer.Position != buffer.Length) throw new InvalidDataException("Trailing authority bytes.");
            return value;
        }
        private static void Write(BinaryWriter output, SetHead head) { output.Write(head.Id.ToByteArray()); output.Write(head.Digest ?? ""); }
        private static SetHead Read(BinaryReader input) {
            var id = new Guid(input.ReadBytes(16)); var digest = input.ReadString();
            return new SetHead(id, digest == "" ? null : digest);
        }
    }
}