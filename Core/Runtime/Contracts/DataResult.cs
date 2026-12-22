﻿using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RiseOn.Core;
namespace RiseOn.Data {
    public enum DataCode { Loaded, Missing, Recovered, Imported, CommittedLocal, Success, NotInitialized, InvalidKey, InvalidModel, UnsupportedSchema, MigrationFailed, Corrupt, RecoveryRequired, ReadFailed, WriteFailed, StaleLocal, StaleMetadata, ExternalChange, Canceled, Unsupported, UpgradeRequired, BudgetExceeded }
    internal enum DataPhase { Catalog, Read, Envelope, Decode, Validate, LegacyRead, LegacyDecode, Capture, Version, TempWrite, TempVerify, Backup, Promote, Repair, Marker, Metadata, Flush, Observer }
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
    /// <summary>What a read of the save returned: the code, and the error when it failed.</summary>
    public abstract class DataSnapshot {
        private readonly Result<DataCode> result;
        public bool IsSuccess => result.IsSuccess;
        public DataCode Code => result.Code;
        /// <summary>Null on success and never null on failure.</summary>
        public ResultError Error => result.Error;
        private protected DataSnapshot(Result<DataCode> result) { this.result = result; }
        public override string ToString() => result.ToString();
    }
    public sealed class LocalRead<T> : DataSnapshot {
        private readonly T value;
        /// <summary>Check <see cref="DataSnapshot.IsSuccess"/> first. Reading the value of a failed read throws.</summary>
        public T Value => IsSuccess ? value : throw new InvalidOperationException("The read has no value. " + this, Error.Exception);
        public LocalVersion Version { get; }
        public Guid Checkpoint { get; }
        internal LocalRead(Result<DataCode> result, T value, LocalVersion version, Guid checkpoint) : base(result) { this.value = value; Version = version; Checkpoint = checkpoint; }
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
    public sealed class CommittedSnapshot : DataSnapshot {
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
            : base(Result<DataCode>.Success(DataCode.Loaded)) {
            bytes = part.Capture();
            Schema = part.Schema;
            Digest = Envelope.HashText(bytes);
            Version = version;
            Checkpoint = checkpoint;
            metadata = localMetadata ?? new System.Collections.ObjectModel.ReadOnlyDictionary<string, DataMetadata>(
                new Dictionary<string, DataMetadata>(StringComparer.Ordinal));
        }
        internal CommittedSnapshot(Result<DataCode> result, Envelope envelope) : base(result) {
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
    // Turns a code and the step it was reached in into the public result. The message starts with the step.
    internal static class DataResults {
        internal static bool Succeeds(DataCode code) => code is DataCode.Loaded or DataCode.Missing or DataCode.Recovered or DataCode.Imported or DataCode.CommittedLocal or DataCode.Success;
        internal static Result<DataCode> Of(DataCode code, DataPhase phase, Guid slot = default, Exception error = null, string detail = null,
            [CallerMemberName] string operation = null) =>
            Succeeds(code) ? Result<DataCode>.Success(code) : Result<DataCode>.Failure(code, Explain(code, phase, slot, error, detail, operation));
        internal static Result<T, DataCode> With<T>(DataCode code, DataPhase phase, Guid slot = default, T value = default, Exception error = null, string detail = null,
            [CallerMemberName] string operation = null) =>
            Succeeds(code) ? Result<T, DataCode>.Success(value, code) : Result<T, DataCode>.Failure(code, Explain(code, phase, slot, error, detail, operation));
        private static ResultError Explain(DataCode code, DataPhase phase, Guid slot, Exception error, string detail, string operation) {
            var reason = detail ?? error?.Message;
            if (string.IsNullOrWhiteSpace(reason)) reason = code switch {
                DataCode.NotInitialized => "Data is not open. Add DataSdk.Boot to the boot plan and check BootstrapSdk.Report.",
                DataCode.InvalidKey => "The key is not in the catalog. Use a generated key.",
                DataCode.InvalidModel => "The model does not fit its contract.",
                DataCode.StaleLocal => "The key was saved in between. Load it again.",
                DataCode.StaleMetadata => "The metadata was written in between. Read it again.",
                DataCode.ExternalChange => "The Data session changed. Load again after it is open.",
                DataCode.Canceled => "The operation was canceled.",
                DataCode.BudgetExceeded => "The save is larger than the limit in Data settings.",
                DataCode.WriteFailed => "The save could not be written. Check the free space and try again.",
                _ => "The operation failed with " + code + "."
            };
            return new ResultError(operation, phase + ": " + reason + (slot == Guid.Empty ? "" : " (key " + slot.ToString("N") + ")"), exception: error);
        }
    }
}