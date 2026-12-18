﻿using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace RiseOn.Data {
    /// <summary>Owns one explicit local store. Call its API from the creating main thread.</summary>
    internal sealed class DataStore : IDisposable {
        private sealed class Slot {
            internal DataKey key;
            internal Envelope current;
            internal DataResult read;
            internal byte[] disk;
            internal Task tail = Task.CompletedTask;
            internal int pending;
            internal bool recovered;
            internal readonly List<Action<DataChange>> observers = new();
        }
        private readonly Dictionary<Guid, Slot> slots;
        private readonly string root;
        private readonly string legacyRoot;
        private readonly int thread;
        private readonly SynchronizationContext context;
        private readonly StoreFiles files;
        private bool booted;
        private bool booting;
        private bool disposed;
        private readonly List<Task<DataResult>> accepted = new();
        internal string DirectoryPath => root;
        internal bool IsInitialized => booted;
        internal int PendingWrites => slots.Values.Sum(x => x.pending);
        internal event Action<DataResult> ObserverError;
        internal DataStore(string directory, IEnumerable<DataKey> keys, string legacyDirectory = null) : this(directory, keys, legacyDirectory, new StoreFiles()) { }
        internal DataStore(string directory, IEnumerable<DataKey> keys, string legacyDirectory, StoreFiles files) {
            context = SynchronizationContext.Current ?? throw new InvalidOperationException("Create a Data store on the Unity main thread with a synchronization context.");
            thread = Thread.CurrentThread.ManagedThreadId; root = Path.GetFullPath(directory); legacyRoot = Path.GetFullPath(legacyDirectory ?? directory); this.files = files;
            slots = new Dictionary<Guid, Slot>();
            foreach (var key in keys ?? throw new ArgumentNullException(nameof(keys))) {
                if (key == null) throw new ArgumentException("Null catalog key.");
                if (key.Legacy != null) { LegacyPath(key.Legacy.PrimaryPath); LegacyPath(key.Legacy.BackupPath); }
                slots.Add(key.Id, new Slot { key = key, read = new DataResult(DataCode.NotInitialized, DataPhase.Catalog, key.Id) });
            }
        }
        internal async Task<DataResult> BootAsync(CancellationToken token = default) {
            Check(); if (booted) return Summary();
            if (booting) throw new InvalidOperationException("Boot is already running.");
            if (token.IsCancellationRequested) return new DataResult(DataCode.Canceled, DataPhase.Catalog);
            booting = true;
            try {
                foreach (var slot in slots.Values) {
                    if (token.IsCancellationRequested) return new DataResult(DataCode.Canceled, DataPhase.Catalog, slot.key.Id);
                    try { await Open(this, slot); }
                    catch (Exception error) { slot.read = Failure(error, slot.key.Id, DataPhase.Read, DataCode.ReadFailed); }
                }
                booted = true; return Summary();
            } finally { booting = false; }
            static async Task Open(DataStore context, Slot slot) {
                var key = slot.key; var primary = await context.ReadCandidate(slot, context.PathFor(slot));
                if (primary.result?.Code is DataCode.UnsupportedSchema or DataCode.ReadFailed) { slot.read = primary.result; return; }
                if (primary.value != null) { slot.current = primary.value; slot.disk = primary.bytes; slot.read = new DataResult(primary.value.hasPayload ? DataCode.Loaded : DataCode.Missing, DataPhase.Read, key.Id); return; }
                var backup = await context.ReadCandidate(slot, context.PathFor(slot) + ".bak");
                if (backup.result?.Code is DataCode.UnsupportedSchema or DataCode.ReadFailed) { slot.read = backup.result; return; }
                if (backup.value != null) {
                    slot.current = backup.value; slot.disk = primary.bytes;
                    var phase = DataPhase.Repair;
                    try {
                        await Task.Run(() => {
                            if (primary.bytes != null) context.files.Preserve(context.PathFor(slot));
                            Directory.CreateDirectory(context.root); context.files.Write(context.PathFor(slot) + ".tmp", backup.bytes, phase);
                        });
                        context.Validate(slot, await Task.Run(() => context.files.Read(context.PathFor(slot) + ".tmp")));
                        await Task.Run(() => context.files.Promote(context.PathFor(slot) + ".tmp", context.PathFor(slot), phase));
                        slot.disk = backup.bytes; slot.recovered = true;
                        slot.read = new DataResult(backup.value.hasPayload ? DataCode.Recovered : DataCode.Missing, phase, key.Id, primary.result?.Error, primary.result?.ToString() ?? "Primary is missing.");
                    } catch (Exception error) { slot.read = Failure(error, key.Id, phase, DataCode.WriteFailed); }
                    return;
                }
                if (primary.bytes != null || backup.bytes != null) { slot.read = new DataResult(primary.result?.Code is DataCode.MigrationFailed || backup.result?.Code is DataCode.MigrationFailed ? DataCode.MigrationFailed : DataCode.Corrupt, DataPhase.Decode, key.Id, primary.result?.Error ?? backup.result?.Error, $"Primary: {primary.result}; backup: {backup.result}"); return; }
                var marker = await Task.Run(() => context.files.Read(context.PathFor(slot) + ".imported"));
                if (marker != null) { slot.read = new DataResult(DataCode.RecoveryRequired, DataPhase.Marker, key.Id, detail: "An import completed, but its store and backup are missing."); return; }
                slot.current = Empty(key); slot.read = new DataResult(DataCode.Missing, DataPhase.Read, key.Id);
                if (key.Legacy != null) await ImportLegacy(context, slot);
                static async Task ImportLegacy(DataStore context, Slot slot) {
                    var importer = slot.key.Legacy; Exception primaryError = null; byte[] payload = null; bool found = false;
                    bool auxiliary;
                    try { auxiliary = importer.HasAuxiliaryData; }
                    catch (Exception error) { slot.read = Failure(error, slot.key.Id, DataPhase.LegacyRead, DataCode.ReadFailed); return; }
                    foreach (var path in new[] { importer.PrimaryPath, importer.BackupPath }) {
                        byte[] bytes;
                        try { bytes = await Task.Run(() => context.files.Read(context.LegacyPath(path))); }
                        catch (Exception error) { slot.read = Failure(error, slot.key.Id, DataPhase.LegacyRead, DataCode.ReadFailed); return; }
                        if (bytes == null) continue; found = true;
                        try { payload = importer.Decode(bytes); slot.key.Decode(slot.key.CurrentSchema, payload); break; }
                        catch (DataSchemaException error) { slot.read = Failure(error, slot.key.Id, DataPhase.LegacyDecode, DataCode.UnsupportedSchema); return; }
                        catch (Exception error) { primaryError ??= error; payload = null; }
                    }
                    if (!found && auxiliary) {
                        found = true;
                        try { payload = importer.Decode(null); slot.key.Decode(slot.key.CurrentSchema, payload); }
                        catch (DataSchemaException error) { slot.read = Failure(error, slot.key.Id, DataPhase.LegacyDecode, DataCode.UnsupportedSchema); return; }
                        catch (Exception error) { primaryError = error; payload = null; }
                    }
                    if (payload == null) { if (found) slot.read = new DataResult(DataCode.RecoveryRequired, DataPhase.LegacyDecode, slot.key.Id, primaryError); return; }
                    var commit = await context.Commit(slot, slot.key.CurrentSchema, payload, slot.current.version, "LegacyImport");
                    if (!commit.IsSuccess) { slot.read = commit; return; }
                    try {
                        var verified = await context.ReadCandidate(slot, context.PathFor(slot));
                        if (verified.value == null || verified.value.version != slot.current.version) throw new InvalidDataException("Import readback failed.");
                        await Task.Run(() => { context.files.Write(context.PathFor(slot) + ".imported.tmp", slot.current.checkpoint.ToByteArray(), DataPhase.Marker); context.files.Promote(context.PathFor(slot) + ".imported.tmp", context.PathFor(slot) + ".imported", DataPhase.Marker); });
                        slot.read = new DataResult(DataCode.Imported, DataPhase.Marker, slot.key.Id, primaryError);
                    } catch (Exception error) { slot.read = Failure(error, slot.key.Id, DataPhase.Marker, DataCode.WriteFailed); }
                }
            }
        }
        internal LocalRead<T> Load<T>(DataKey<T> key) where T : class {
            Check(); var slot = Find(key);
            if (!booted || slot == null) return new LocalRead<T>(Invalid(key, slot), default, default, default);
            if (!slot.read.IsSuccess || !slot.current.hasPayload) return new LocalRead<T>(slot.read, default, slot.current?.version ?? default, slot.current?.checkpoint ?? default);
            try { return new LocalRead<T>(slot.read, (T)key.Decode(slot.current.schema, slot.current.payload), slot.current.version, slot.current.checkpoint); }
            catch (Exception error) { return new LocalRead<T>(Failure(error, key.Id, DataPhase.Decode, DataCode.InvalidModel), default, slot.current.version, slot.current.checkpoint); }
        }
        internal DataResult<byte[]> EncodeSnapshot<T>(DataKey<T> key, T snapshot) where T : class {
            Check(); if (Find(key) == null) return new DataResult<byte[]>(DataCode.InvalidKey, DataPhase.Catalog, key?.Id ?? default);
            try { return new DataResult<byte[]>(DataCode.Success, DataPhase.Capture, key.Id, key.Encode(snapshot)); }
            catch (Exception error) { return new DataResult<byte[]>(DataCode.InvalidModel, DataPhase.Capture, key.Id, error: error); }
        }
        internal DataResult<T> DecodeSnapshot<T>(DataKey<T> key, int schema, byte[] bytes) where T : class {
            Check(); if (Find(key) == null) return new DataResult<T>(DataCode.InvalidKey, DataPhase.Catalog, key?.Id ?? default);
            try { return new DataResult<T>(DataCode.Success, DataPhase.Decode, key.Id, (T)key.Decode(schema, (byte[])bytes.Clone())); }
            catch (Exception error) { var result = Failure(error, key.Id, DataPhase.Decode, DataCode.InvalidModel); return new DataResult<T>(result.Code, result.Phase, key.Id, error: error); }
        }
        internal Task<DataResult<DataCommit>> SaveAsync<T>(DataKey<T> key, T snapshot, LocalVersion expected, CancellationToken token = default) where T : class {
            Check(); var slot = Find(key);
            if (!booted || slot == null || !slot.read.IsSuccess) return Task.FromResult(CommitError(Invalid(key, slot)));
            if (token.IsCancellationRequested) return Task.FromResult(CommitError(new DataResult(DataCode.Canceled, DataPhase.Capture, key.Id)));
            try { var bytes = key.Encode(snapshot); key.Decode(key.CurrentSchema, bytes); return Wait(Enqueue(slot, () => Commit(slot, key.CurrentSchema, bytes, expected, "Save")), token, key.Id); }
            catch (Exception error) { return Task.FromResult(CommitError(Failure(error, key.Id, DataPhase.Capture, DataCode.InvalidModel))); }
        }
        internal Task<DataResult<DataCommit>> ImportAsync(DataKey key, int schema, byte[] bytes, LocalVersion expected, string cause, CancellationToken token = default) {
            Check(); var slot = Find(key);
            if (!booted || slot == null || !slot.read.IsSuccess) return Task.FromResult(CommitError(Invalid(key, slot)));
            if (token.IsCancellationRequested) return Task.FromResult(CommitError(new DataResult(DataCode.Canceled, DataPhase.Capture, key.Id)));
            try {
                if (string.IsNullOrWhiteSpace(cause)) throw new ArgumentException("An import cause is required.");
                var captured = key.Encode(key.Decode(schema, (byte[])bytes.Clone()));
                return Wait(Enqueue(slot, () => Commit(slot, key.CurrentSchema, captured, expected, cause)), token, key.Id);
            } catch (Exception error) { return Task.FromResult(CommitError(Failure(error, key.Id, DataPhase.Decode, DataCode.InvalidModel))); }
        }
        internal CommittedSnapshot ReadCommittedBytes(DataKey key, LocalVersion expected) {
            Check(); var slot = Find(key);
            if (!booted || slot == null || !slot.read.IsSuccess) return new CommittedSnapshot(Invalid(key, slot), null);
            return expected != slot.current.version ? new CommittedSnapshot(new DataResult(DataCode.StaleLocal, DataPhase.Version, key.Id), null) : new CommittedSnapshot(slot.read, slot.current);
        }
        internal CommittedSnapshot Status(DataKey key) { Check(); var slot = Find(key); return new CommittedSnapshot(!booted || slot == null ? Invalid(key, slot) : slot.read, slot?.current); }
        internal Task<DataResult<MetadataVersion>> UpdateMetadataAsync(DataKey key, string metadataNamespace, byte[] bytes, MetadataVersion expected, CancellationToken token = default) {
            Check(); var slot = Find(key);
            if (!booted || slot == null || !slot.read.IsSuccess) { var result = Invalid(key, slot); return Task.FromResult(new DataResult<MetadataVersion>(result.Code, result.Phase, result.Slot, error: result.Error)); }
            if (token.IsCancellationRequested) return Task.FromResult(new DataResult<MetadataVersion>(DataCode.Canceled, DataPhase.Metadata, key.Id));
            if (string.IsNullOrWhiteSpace(metadataNamespace) || bytes == null) return Task.FromResult(new DataResult<MetadataVersion>(DataCode.InvalidModel, DataPhase.Metadata, key.Id, error: new ArgumentException("Metadata needs a namespace and bytes.")));
            var copy = (byte[])bytes.Clone();
            return Wait(Enqueue(slot, async () => {
                if (!slot.read.IsSuccess) return new DataResult<MetadataVersion>(slot.read.Code, slot.read.Phase, key.Id, error: slot.read.Error);
                var version = slot.current.metadata.TryGetValue(metadataNamespace, out var old) ? old.Version : default;
                if (version != expected) return new DataResult<MetadataVersion>(DataCode.StaleMetadata, DataPhase.Metadata, key.Id);
                var next = slot.current.Copy(); var updated = new MetadataVersion(Guid.NewGuid()); next.metadata[metadataNamespace] = new DataMetadata(copy, updated);
                var result = await Write(slot, next, false);
                return new DataResult<MetadataVersion>(result.Code, result.Phase, key.Id, result.IsSuccess ? updated : default, result.Error);
            }), token, key.Id);
        }
        internal IDisposable ObserveChanges(IEnumerable<DataKey> keys, Action<DataChange> observer) {
            Check(); if (!booted) throw new InvalidOperationException("Boot Data before observing changes.");
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            var selected = keys.Select(key => Find(key) ?? throw new ArgumentException("Unknown catalog key.")).Distinct().ToArray();
            foreach (var slot in selected) slot.observers.Add(observer);
            var replay = selected.Where(x => x.current != null).Select(x => new DataChange(x.key.Id, x.current, x.read.Code)).ToArray();
            foreach (var change in replay) Notify(observer, change);
            return new Subscription(this, selected, observer);
        }
        internal Task<DataResult> FlushAsync(CancellationToken token = default) {
            Check(); if (!booted) return Task.FromResult(new DataResult(DataCode.NotInitialized, DataPhase.Flush));
            var barriers = accepted.ToArray(); return Wait(Barrier(barriers, accepted), token);
            static async Task<DataResult> Barrier(Task<DataResult>[] barriers, List<Task<DataResult>> accepted) { var results = await Task.WhenAll(barriers); foreach (var barrier in barriers) accepted.Remove(barrier); return results.FirstOrDefault(x => !x.IsSuccess) ?? new DataResult(DataCode.Success, DataPhase.Flush); }
        }
        internal Task<DataResult<DataCommit>> ResetAsync(DataKey key, LocalVersion expected, CancellationToken token = default) {
            Check(); var slot = Find(key);
            if (!booted || slot == null) return Task.FromResult(CommitError(Invalid(key, slot)));
            if (token.IsCancellationRequested) return Task.FromResult(CommitError(new DataResult(DataCode.Canceled, DataPhase.Repair, key.Id)));
            return Wait(Enqueue(slot, async () => {
                if ((slot.current?.version ?? default) != expected) return CommitError(new DataResult(DataCode.StaleLocal, DataPhase.Version, key.Id));
                try {
                    await Task.Run(() => { files.Preserve(PathFor(slot)); files.Preserve(PathFor(slot) + ".bak"); });
                    slot.disk = await Task.Run(() => files.Read(PathFor(slot)));
                    var next = Empty(key); var result = await Write(slot, next, false, true);
                    if (result.IsSuccess) { slot.read = new DataResult(DataCode.Missing, DataPhase.Repair, key.Id); Publish(slot); }
                    return result.IsSuccess ? CommitSuccess(slot) : CommitError(result);
                } catch (Exception error) { return CommitError(Failure(error, key.Id, DataPhase.Repair, DataCode.WriteFailed)); }
            }), token, key.Id);
        }
        public void Dispose() { Check(); if (booting || PendingWrites is not 0) throw new InvalidOperationException("Flush before disposing the store."); disposed = true; foreach (var slot in slots.Values) slot.observers.Clear(); }
        private async Task<(Envelope value, byte[] bytes, DataResult result)> ReadCandidate(Slot slot, string path) {
            byte[] bytes;
            try { bytes = await Task.Run(() => files.Read(path)); }
            catch (Exception error) { return (null, null, Failure(error, slot.key.Id, DataPhase.Read, DataCode.ReadFailed)); }
            if (bytes == null) return (null, null, null);
            var phase = DataPhase.Envelope;
            try {
                var value = Envelope.Unpack(bytes, slot.key.Id);
                if (value.schema > slot.key.CurrentSchema) throw new DataSchemaException(value.schema);
                phase = DataPhase.Decode;
                if (value.hasPayload) slot.key.Decode(value.schema, value.payload);
                return (value, bytes, null);
            } catch (Exception error) { return (null, bytes, Failure(error, slot.key.Id, phase, DataCode.Corrupt)); }
        }
        private Envelope Validate(Slot slot, byte[] bytes) {
            var value = Envelope.Unpack(bytes, slot.key.Id);
            if (value.schema > slot.key.CurrentSchema) throw new DataSchemaException(value.schema);
            if (value.hasPayload) slot.key.Decode(value.schema, value.payload);
            return value;
        }
        private async Task<DataResult<DataCommit>> Commit(Slot slot, int schema, byte[] bytes, LocalVersion expected, string cause) {
            if (!slot.read.IsSuccess) return CommitError(slot.read);
            if (slot.current.version != expected) return CommitError(new DataResult(DataCode.StaleLocal, DataPhase.Version, slot.key.Id));
            var next = slot.current.Copy();
            if (next.hasPayload && next.schema == schema && next.payload.SequenceEqual(bytes)) {
                try { var actual = await Task.Run(() => files.Read(PathFor(slot))); if (actual == null || slot.disk == null || !actual.SequenceEqual(slot.disk)) throw new ExternalWriteException(); return CommitSuccess(slot); }
                catch (Exception error) { var failure = Failure(error, slot.key.Id, DataPhase.Version, error is ExternalWriteException ? DataCode.ExternalChange : DataCode.ReadFailed); if (error is ExternalWriteException) slot.read = failure; return CommitError(failure); }
            }
            next.schema = schema; next.payload = (byte[])bytes.Clone(); next.hasPayload = true; next.revision = checked(next.revision + 1); next.checkpoint = Guid.NewGuid(); next.version = new LocalVersion(Guid.NewGuid()); next.cause = cause;
            var result = await Write(slot, next, true);
            if (!result.IsSuccess) return CommitError(result);
            slot.read = new DataResult(DataCode.Loaded, DataPhase.Promote, slot.key.Id); Publish(slot); return CommitSuccess(slot);
        }
        private async Task<DataResult> Write(Slot slot, Envelope next, bool payload, bool reset = false) {
            var path = PathFor(slot); var phase = DataPhase.Version; var packed = next.Pack(); var previous = slot.disk;
            try {
                await Task.Run(() => {
                    Directory.CreateDirectory(root);
                    var actual = files.Read(path);
                    if (!(actual == null && previous == null) && (actual == null || previous == null || !actual.SequenceEqual(previous))) throw new ExternalWriteException();
                    phase = DataPhase.TempWrite; files.Write(path + ".tmp", packed, phase);
                });
                phase = DataPhase.TempVerify; files.fault?.Invoke(phase, path); Validate(slot, await Task.Run(() => files.Read(path + ".tmp")));
                if (reset || previous != null) {
                    if (!reset) Validate(slot, previous); phase = DataPhase.Backup;
                    var backup = reset ? packed : previous;
                    await Task.Run(() => files.Write(path + ".bak.tmp", backup, DataPhase.Backup));
                    Validate(slot, await Task.Run(() => files.Read(path + ".bak.tmp")));
                    await Task.Run(() => files.Promote(path + ".bak.tmp", path + ".bak", DataPhase.Backup));
                }
                phase = DataPhase.Promote; await Task.Run(() => files.Promote(path + ".tmp", path, DataPhase.Promote));
                slot.disk = packed; slot.current = next; return new DataResult(DataCode.CommittedLocal, DataPhase.Promote, slot.key.Id);
            } catch (Exception error) {
                var result = Failure(error, slot.key.Id, phase, error is ExternalWriteException ? DataCode.ExternalChange : DataCode.WriteFailed);
                if (error is ExternalWriteException) slot.read = result;
                return result;
            }
        }
        private Task<DataResult<T>> Enqueue<T>(Slot slot, Func<Task<DataResult<T>>> work) {
            var prior = slot.tail; var gate = new TaskCompletionSource<bool>();
            slot.pending++;
            var task = Run(gate.Task, prior, work, slot); slot.tail = Finish(task, slot);
            accepted.RemoveAll(x => x.IsCompletedSuccessfully && x.Result.IsSuccess);
            accepted.Add(Outcome(task)); gate.SetResult(true); return task;
            static async Task<DataResult<T>> Run(Task gate, Task prior, Func<Task<DataResult<T>>> work, Slot slot) { await gate; await prior; try { return await work(); } catch (Exception error) { return new DataResult<T>(DataCode.WriteFailed, DataPhase.Version, slot.key.Id, error: error); } }
            static async Task Finish(Task<DataResult<T>> task, Slot slot) { try { await task; } finally { slot.pending--; } }
            static async Task<DataResult> Outcome(Task<DataResult<T>> task) { return await task; }
        }
        private async Task<DataResult<T>> Wait<T>(Task<DataResult<T>> task, CancellationToken token, Guid slot) {
            if (!token.CanBeCanceled) return await task;
            var cancel = new TaskCompletionSource<bool>();
            using (token.Register(() => cancel.TrySetResult(true))) {
                if (await Task.WhenAny(task, cancel.Task) != task) return new DataResult<T>(DataCode.Canceled, DataPhase.Version, slot);
                return await task;
            }
        }
        private async Task<DataResult> Wait(Task<DataResult> task, CancellationToken token) {
            if (!token.CanBeCanceled) return await task;
            var cancel = new TaskCompletionSource<bool>();
            using (token.Register(() => cancel.TrySetResult(true))) { return await Task.WhenAny(task, cancel.Task) == task ? await task : new DataResult(DataCode.Canceled, DataPhase.Flush); }
        }
        private void Publish(Slot slot) { var change = new DataChange(slot.key.Id, slot.current, slot.read.Code); foreach (var observer in slot.observers.ToArray()) Notify(observer, change); }
        private void Notify(Action<DataChange> observer, DataChange change) {
            try { observer(change); }
            catch (Exception error) {
                var result = new DataResult(DataCode.InvalidModel, DataPhase.Observer, change.Slot, error);
                if (ObserverError == null) System.Diagnostics.Trace.TraceError(result.ToString());
                else { try { ObserverError(result); } catch (Exception reportingError) { System.Diagnostics.Trace.TraceError(result + "\nObserver error reporting failed: " + reportingError); } }
            }
        }
        private Slot Find(DataKey key) { return key != null && slots.TryGetValue(key.Id, out var slot) && ReferenceEquals(slot.key, key) ? slot : null; }
        private DataResult Invalid(DataKey key, Slot slot) { return new DataResult(!booted ? DataCode.NotInitialized : slot == null ? DataCode.InvalidKey : slot.read.Code, slot?.read.Phase ?? DataPhase.Catalog, key?.Id ?? default, slot?.read.Error, slot?.read.Detail); }
        private string PathFor(Slot slot) { return Path.Combine(root, slot.key.Id.ToString("N") + ".data"); }
        private string LegacyPath(string relative) {
            return LegacyPaths.Resolve(relative, legacyRoot, root);
        }
        private void Check() { if (disposed) throw new ObjectDisposedException(nameof(DataStore)); if (Thread.CurrentThread.ManagedThreadId != thread || SynchronizationContext.Current != context) throw new InvalidOperationException("Data APIs require the creating Unity main thread."); }
        private DataResult Summary() { return slots.Values.Select(x => x.read).FirstOrDefault(x => !x.IsSuccess) ?? new DataResult(slots.Values.Any(x => x.recovered) ? DataCode.Recovered : slots.Values.Any(x => x.read.Code is DataCode.Imported) ? DataCode.Imported : DataCode.Success, DataPhase.Catalog); }
        private static Envelope Empty(DataKey key) { return new Envelope { slot = key.Id, schema = key.CurrentSchema, version = new LocalVersion(Guid.NewGuid()) }; }
        private static DataResult<DataCommit> CommitError(DataResult result) { return new DataResult<DataCommit>(result.Code, result.Phase, result.Slot, error: result.Error, detail: result.Detail); }
        private static DataResult<DataCommit> CommitSuccess(Slot slot) { return new DataResult<DataCommit>(DataCode.CommittedLocal, DataPhase.Promote, slot.key.Id, new DataCommit(slot.current.version, slot.current.checkpoint)); }
        private static DataResult Failure(Exception error, Guid slot, DataPhase phase, DataCode fallback) { return new DataResult(error is DataSchemaException ? DataCode.UnsupportedSchema : error is MigrationException ? DataCode.MigrationFailed : fallback, phase, slot, error); }
        private sealed class ExternalWriteException : IOException { internal ExternalWriteException() : base("The committed file changed outside this store. Reopen and diagnose before writing.") { } }
        private sealed class Subscription : IDisposable {
            private DataStore store; private readonly Slot[] selected; private readonly Action<DataChange> observer;
            internal Subscription(DataStore store, Slot[] selected, Action<DataChange> observer) { this.store = store; this.selected = selected; this.observer = observer; }
            public void Dispose() { if (store == null) return; if (!store.disposed) { store.Check(); foreach (var slot in selected) slot.observers.Remove(observer); } store = null; }
        }
    }
}