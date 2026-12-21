﻿using System;
using System.Collections.Generic;
namespace RiseOn.Data {
    public enum DataCode { Loaded, Missing, Recovered, Imported, CommittedLocal, Success, NotInitialized, InvalidKey, InvalidModel, UnsupportedSchema, MigrationFailed, Corrupt, RecoveryRequired, ReadFailed, WriteFailed, StaleLocal, StaleMetadata, ExternalChange, Canceled, Unsupported, UpgradeRequired, BudgetExceeded }
    public enum DataPhase { Catalog, Read, Envelope, Decode, Validate, LegacyRead, LegacyDecode, Capture, Version, TempWrite, TempVerify, Backup, Promote, Repair, Marker, Metadata, Flush, Observer }
    /// <summary>The complete save exceeds the configured byte ceiling. The exception contains no save contents.</summary>
    public sealed class SaveBudgetExceededException : System.IO.IOException {
        public long RequiredBytes { get; }
        public int LimitBytes { get; }
        internal SaveBudgetExceededException(long requiredBytes, int limitBytes)
            : base($"Save requires {requiredBytes} bytes. The configured save budget is {limitBytes} bytes.") {
            RequiredBytes = requiredBytes;
            LimitBytes = limitBytes;
        }
    }

    public readonly struct LocalVersion : IEquatable<LocalVersion> {
        internal readonly Guid value;
        internal LocalVersion(Guid value) { this.value = value; }
        public bool Equals(LocalVersion other) => value.Equals(other.value);
        public override bool Equals(object obj) => obj is LocalVersion other && Equals(other);
        public override int GetHashCode() => value.GetHashCode();
        public override string ToString() => value.ToString("N");
        public static bool operator ==(LocalVersion a, LocalVersion b) => a.Equals(b);
        public static bool operator !=(LocalVersion a, LocalVersion b) => !a.Equals(b);
    }
    public readonly struct MetadataVersion : IEquatable<MetadataVersion> {
        internal readonly Guid value;
        internal MetadataVersion(Guid value) { this.value = value; }
        public bool Equals(MetadataVersion other) => value.Equals(other.value);
        public override bool Equals(object obj) => obj is MetadataVersion other && Equals(other);
        public override int GetHashCode() => value.GetHashCode();
        public override string ToString() => value.ToString("N");
        public static bool operator ==(MetadataVersion a, MetadataVersion b) => a.Equals(b);
        public static bool operator !=(MetadataVersion a, MetadataVersion b) => !a.Equals(b);
    }
    public class DataResult {
        public DataCode Code { get; }
        public DataPhase Phase { get; }
        public Guid Slot { get; }
        public Exception Error { get; }
        public string Detail { get; }
        public bool IsSuccess => Code is DataCode.Loaded or DataCode.Missing or DataCode.Recovered or DataCode.Imported or DataCode.CommittedLocal or DataCode.Success;
        internal DataResult(DataCode code, DataPhase phase, Guid slot = default, Exception error = null, string detail = null) { Code = code; Phase = phase; Slot = slot; Error = error; Detail = detail; }
        public override string ToString() => $"{Code} / {Phase} / {Slot:N}: {Detail ?? Error?.Message}";
    }
    public sealed class DataResult<T> : DataResult {
        public T Value { get; }
        internal DataResult(DataCode code, DataPhase phase, Guid slot = default, T value = default, Exception error = null, string detail = null) : base(code, phase, slot, error, detail) { Value = value; }
    }
    public sealed class LocalRead<T> : DataResult {
        public T Value { get; }
        public LocalVersion Version { get; }
        public Guid Checkpoint { get; }
        internal LocalRead(DataResult result, T value, LocalVersion version, Guid checkpoint) : base(result.Code, result.Phase, result.Slot, result.Error, result.Detail) { Value = value; Version = version; Checkpoint = checkpoint; }
    }
    public sealed class DataCommit {
        public LocalVersion Version { get; }
        public Guid Checkpoint { get; }
        internal DataCommit(LocalVersion version, Guid checkpoint) { Version = version; Checkpoint = checkpoint; }
    }
    public sealed class DataMetadata {
        private readonly byte[] bytes;
        public byte[] Bytes => (byte[])bytes.Clone();
        public MetadataVersion Version { get; }
        internal DataMetadata(byte[] bytes, MetadataVersion version) { this.bytes = (byte[])bytes.Clone(); Version = version; }
    }
    public sealed class CommittedSnapshot : DataResult {
        private readonly byte[] bytes;
        private readonly IReadOnlyDictionary<string, DataMetadata> metadata;
        public byte[] Bytes => bytes == null ? null : (byte[])bytes.Clone();
        public int Schema { get; }
        public string Digest { get; }
        public LocalVersion Version { get; }
        public Guid Checkpoint { get; }
        public IReadOnlyDictionary<string, DataMetadata> Metadata => metadata;
        public DataMetadata GetMetadata(string name) { return metadata.TryGetValue(name, out var value) ? value : new DataMetadata(Array.Empty<byte>(), default); }

        internal CommittedSnapshot(SavePart part, LocalVersion version, Guid checkpoint, IReadOnlyDictionary<string, DataMetadata> localMetadata = null)
            : base(DataCode.Loaded, DataPhase.Read, part.Id) {
            bytes = part.Capture();
            Schema = part.Schema;
            Digest = Envelope.HashText(bytes);
            Version = version;
            Checkpoint = checkpoint;
            metadata = localMetadata ?? new System.Collections.ObjectModel.ReadOnlyDictionary<string, DataMetadata>(
                new Dictionary<string, DataMetadata>(StringComparer.Ordinal));
        }
        internal CommittedSnapshot(DataResult result, Envelope envelope) : base(result.Code, result.Phase, result.Slot, result.Error, result.Detail) {
            bytes = envelope?.hasPayload is true ? (byte[])envelope.payload.Clone() : null;
            Schema = envelope?.schema ?? 0; Digest = bytes == null ? null : Envelope.HashText(bytes);
            Version = envelope?.version ?? default; Checkpoint = envelope?.checkpoint ?? default;
            var copy = new Dictionary<string, DataMetadata>(StringComparer.Ordinal);
            if (envelope != null) foreach (var item in envelope.metadata) copy.Add(item.Key, new DataMetadata(item.Value.Bytes, item.Value.Version));
            metadata = new System.Collections.ObjectModel.ReadOnlyDictionary<string, DataMetadata>(copy);
        }
    }
    public sealed class DataChange {
        public Guid Slot { get; }
        public LocalVersion Version { get; }
        public Guid Checkpoint { get; }
        public DataCode Code { get; }
        public string Cause { get; }
        internal DataChange(Guid slot, LocalVersion version, Guid checkpoint, string cause, DataCode code) {
            Slot = slot; Version = version; Checkpoint = checkpoint; Cause = cause; Code = code;
        }
        internal DataChange(Guid slot, Envelope value, DataCode code) { Slot = slot; Version = value.version; Checkpoint = value.checkpoint; Cause = value.cause; Code = code; }
    }
}