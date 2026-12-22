﻿using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Core;

namespace RiseOn.Data {
    // One coordinator per directory. Its owner supplies the platform store, trusted key
    // lifetime and recovery policy. Only immutable snapshots reach the file worker.
    internal sealed partial class SaveSetStore {
        internal readonly SaveSetOwner Owner = new();
        private readonly SaveSetFile file;
        private readonly SaveSetCatalog catalog;
        private readonly SynchronizationContext context;
        private readonly int owner;
        private SaveSetFile.View unresolved;
        private SaveSetWriter writer;
        private SaveSet live;
        private readonly Dictionary<Guid, LocalVersion> versions = new Dictionary<Guid, LocalVersion>();
        private Task published = Task.CompletedTask;
        private Task<Result<DataCode>> closing;
        private bool opening;
        internal bool Ready => writer != null && closing == null;
        internal DateTime? WrittenUtc => file.WrittenUtc;
        internal SaveSetFile.Origin? RecoveryOrigin => unresolved?.Source;
        internal SaveSet Current { get { Check(); return live; } }
        internal event Action<SaveSet> Changed;
        internal event Action<Result<DataCode>> ObserverError;
        internal SaveSetStore(SaveSetFile file, SaveSetCatalog catalog) {
            this.file = file ?? throw new ArgumentNullException(nameof(file));
            this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            context = SynchronizationContext.Current ?? throw new InvalidOperationException("A main thread context is required.");
            owner = Thread.CurrentThread.ManagedThreadId;
            catalog.Freeze();
            Cloud = new SetCloudSync(catalog) { OwnerLoop = Owner };
        }
        private void Check() {
            if (owner != Thread.CurrentThread.ManagedThreadId || SynchronizationContext.Current != context)
                throw new InvalidOperationException("Call from the owning main thread context.");
        }
        private static Result<DataCode> Failure(Exception error, DataPhase phase, DataCode fallback, [CallerMemberName] string operation = null) {
            if (error is SaveBudgetExceededException)
                return DataResults.Of(DataCode.BudgetExceeded, phase == DataPhase.Read ? DataPhase.Read : DataPhase.Envelope, error: error, operation: operation);
            var code = error switch {
                PerKeyAdoptionRequiredException => DataCode.UpgradeRequired,
                DataSchemaException => DataCode.UnsupportedSchema,
                NotSupportedException when phase == DataPhase.Read => DataCode.UnsupportedSchema,
                MigrationException => DataCode.MigrationFailed,
                _ => fallback
            };
            return DataResults.Of(code, phase, error: error, operation: operation);
        }

        internal async Task<Result<DataCode>> OpenAsync(CancellationToken token = default) {
            Check();
            if (opening || closing != null || writer != null) throw new InvalidOperationException("Store is busy or already opened.");
            if (token.IsCancellationRequested) return DataResults.Of(DataCode.Canceled, DataPhase.Read);
            unresolved = null;
            opening = true;
            var phase = DataPhase.Read;
            try {
                var view = await Owner.Wait(Task.Run(file.Inspect));
                if (Owner.Recovering) return DataResults.Of(DataCode.ExternalChange, phase);
                while (view.Value != null) {
                    // Every authenticated candidate needs the same receipt-schema check,
                    // including a backup selected after rejecting the primary model.
                    try { LocalReceiptBook.Read(view.Value.Book); }
                    catch (Exception error) when (error is System.IO.InvalidDataException || error is System.IO.EndOfStreamException ||
                        error is FormatException || error is ArgumentException || error is OverflowException) {
                        // The envelope authenticated. A receipt-schema failure cannot
                        // authorize fallback to an older book or fresh owner defaults.
                        throw new NotSupportedException("Authenticated local receipt book is invalid or unsupported.", error);
                    }
                    Check();
                    if (token.IsCancellationRequested) return DataResults.Of(DataCode.Canceled, phase);
                    phase = DataPhase.Decode;
                    var next = catalog.Validate(view.Value);
                    if (!catalog.Current) return DataResults.Of(DataCode.ExternalChange, phase);
                    if (next == null) {
                        phase = DataPhase.Read;
                        view = await Owner.Wait(Task.Run(() => file.RejectModel(view)));
                        if (Owner.Recovering) return DataResults.Of(DataCode.ExternalChange, phase);
                        continue;
                    }
                    if (token.IsCancellationRequested) return DataResults.Of(DataCode.Canceled, phase);
                    var repair = view.Source == SaveSetFile.Origin.Backup;
                    // Replacing an upgraded backup directly avoids promoting a second generation
                    // and leaves the original authenticated backup available after any fault.
                    if (!ReferenceEquals(next, view.Value)) {
                        phase = DataPhase.Promote;
                        view = await Owner.Wait(Task.Run(() => file.Commit(view, next)));
                    } else if (repair) {
                        phase = DataPhase.Repair;
                        view = await Owner.Wait(Task.Run(() => file.Repair(view)));
                    }
                    if (!Owner.Recovering) Bind(view, repair ? DataCode.Recovered : DataCode.Loaded);
                    return DataResults.Of(repair ? DataCode.Recovered : DataCode.Loaded, repair ? DataPhase.Repair : DataPhase.Read);
                }
                Check();
                if (token.IsCancellationRequested) return DataResults.Of(DataCode.Canceled, DataPhase.Read);
                unresolved = view;
                return DataResults.Of(DataCode.RecoveryRequired, DataPhase.Read, detail: "No usable save. Last checked: " + view.Source + ".");
            } catch (Exception error) {
                return Failure(error, phase, phase == DataPhase.Decode ? DataCode.InvalidModel :
                    phase == DataPhase.Read ? DataCode.ReadFailed : DataCode.WriteFailed);
            } finally { opening = false; }
        }

        // Call only after the owner has decided that authenticated cloud recovery is unavailable.
        // Re-check the originally inspected files before promotion. Never union damaged images.
        internal async Task<Result<DataCode>> RecoverDefaultsAsync(CancellationToken token = default) {
            Check();
            if (opening || closing != null || writer != null || unresolved == null)
                throw new InvalidOperationException("No unresolved local recovery.");
            if (token.IsCancellationRequested) return DataResults.Of(DataCode.Canceled, DataPhase.Capture);
            opening = true;
            var phase = DataPhase.Capture;
            try {
                var source = unresolved;
                // Recheck adoption evidence and the inspected bytes before invoking
                // any game defaults factory, not only before file promotion.
                await Owner.Wait(Task.Run(() => source.AssertCurrent(file)));
                if (Owner.Recovering || !catalog.Current) return DataResults.Of(DataCode.ExternalChange, phase);
                if (token.IsCancellationRequested) return DataResults.Of(DataCode.Canceled, phase);
                var set = catalog.Defaults();
                if (!catalog.Current) return DataResults.Of(DataCode.ExternalChange, phase);
                if (token.IsCancellationRequested) return DataResults.Of(DataCode.Canceled, phase);
                phase = DataPhase.Repair;
                var view = await Owner.Wait(Task.Run(() => file.Commit(source, set)));
                if (!Owner.Recovering) Bind(view, DataCode.Recovered);
                return DataResults.Of(DataCode.Recovered, phase);
            } catch (Exception error) {
                return Failure(error, phase, phase == DataPhase.Capture ? DataCode.InvalidModel : DataCode.WriteFailed);
            } finally { opening = false; }
        }
        private void Bind(SaveSetFile.View view, DataCode code) {
            Check();
            writer = new SaveSetWriter(file, view, context);
            unresolved = null;
            Install(view.Value);
            foreach (var id in live.Parts.Keys) provenance[id] = (string.Empty, code);
        }
        private void Install(SaveSet next) {
            foreach (var part in next.Parts.Values) {
                if (live == null || !live.Parts.TryGetValue(part.Id, out var previous) || !ReferenceEquals(previous, part))
                    versions[part.Id] = new LocalVersion(Guid.NewGuid());
            }
            live = next;
        }
        internal LocalRead<T> Load<T>(DataKey<T> key) where T : class {
            Check();
            var slot = key?.Id ?? Guid.Empty;
            // Shutdown rejects new writes immediately. Already admitted generations still
            // publish and their observers must be able to read that exact generation.
            if (writer == null || !catalog.Has(key))
                return new LocalRead<T>(DataResults.Of(writer == null ? DataCode.NotInitialized : DataCode.InvalidKey,
                    DataPhase.Catalog, slot), null, default, default);
            // Decode invokes game contracts. The callback can pump a commit or close
            // the store. Keep both tokens bound to the exact bytes we are returning.
            var part = live.Parts[slot];
            var version = versions[slot];
            var checkpoint = live.Version;
            try {
                return new LocalRead<T>(DataResults.Of(DataCode.Loaded, DataPhase.Read, slot),
                    (T)key.Decode(part.Schema, part.Capture()), version, checkpoint);
            } catch (Exception error) {
                return new LocalRead<T>(DataResults.Of(DataCode.InvalidModel, DataPhase.Decode, slot, error),
                    null, version, checkpoint);
            }
        }
        internal Task<Result<DataCommit, DataCode>> SaveAsync<T>(DataKey<T> key, T value, LocalVersion expected,
            CancellationToken token = default) where T : class => Submit(key, expected, () => catalog.Capture(key, value), "Save", token, "SaveAsync");
        internal Task<Result<DataCommit, DataCode>> ResetAsync(DataKey key, LocalVersion expected, CancellationToken token = default) =>
            Submit(key, expected, () => catalog.Default(key), "Reset", token, "ResetAsync");
        private Task<Result<DataCommit, DataCode>> Submit(DataKey key, LocalVersion expected, Func<SavePart> capture, string cause, CancellationToken token, string operation) {
            Check();
            var id = key?.Id ?? Guid.Empty;
            Task<Result<DataCommit, DataCode>> Reject(DataCode code, DataPhase phase, Exception error = null) =>
                Task.FromResult(DataResults.With<DataCommit>(code, phase, id, error: error, operation: operation));
            if (!Ready) return Reject(DataCode.NotInitialized, DataPhase.Catalog);
            if (!catalog.Has(key)) return Reject(DataCode.InvalidKey, DataPhase.Catalog);
            if (expected != versions[id]) return Reject(DataCode.StaleLocal, DataPhase.Version);
            if (token.IsCancellationRequested) return Reject(DataCode.Canceled, DataPhase.Capture);
            var expectedPart = live.Parts[id];
            SavePart part;
            try { part = capture(); }
            catch (Exception error) { return Reject(DataCode.InvalidModel, DataPhase.Capture, error); }
            // A contract may call application code. A concurrent close must win over late admission.
            if (!Ready || !catalog.Current) return Reject(DataCode.NotInitialized, DataPhase.Catalog);
            if (token.IsCancellationRequested) return Reject(DataCode.Canceled, DataPhase.Capture);
            var work = PublishInOrder(writer.Save(expectedPart, part, cause), id, operation: operation);
            return token.CanBeCanceled ? WaitForCommit(work, token, id, operation) : work;
        }
        private async Task<Result<DataCommit, DataCode>> WaitForCommit(Task<Result<DataCommit, DataCode>> work,
            CancellationToken token, Guid id, string operation) {
            var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => canceled.TrySetResult(true))) {
                if (await Owner.Wait(Task.WhenAny(work, canceled.Task)) == work) return await Owner.Wait(work);
                return DataResults.With<DataCommit>(DataCode.Canceled, DataPhase.Version, id,
                    detail: "Write accepted. Cancellation stopped waiting only. Flush and reload to resolve.", operation: operation);
            }
        }

        // Book writes share the exact writer and publication order. The caller is responsible
        // for the receipt schema and retrying a stale receipt against the current generation.
        internal async Task<Result<DataCode>> UpdateBookAsync(SaveSet expected, byte[] book) {
            Check();
            if (!Ready) return DataResults.Of(DataCode.NotInitialized, DataPhase.Metadata);
            return await Owner.Wait(PublishInOrder(writer.Book(expected, book), Guid.Empty));
        }
        private async Task<Result<DataCommit, DataCode>> PublishInOrder(Task<SaveSetWriter.Outcome> work, Guid id, string replacementCause = null, [CallerMemberName] string operation = null) {
            var prior = published;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            published = gate.Task;
            try {
                await Owner.Wait(prior);
                var outcome = await Owner.Wait(work);
                if (!Owner.Recovering) Check();
                var metadata = id == Guid.Empty && replacementCause == null;
                var phase = outcome.Code == DataCode.BudgetExceeded ? DataPhase.Envelope :
                    metadata ? DataPhase.Metadata :
                    outcome.Code == DataCode.StaleLocal ? DataPhase.Version : DataPhase.Promote;
                if (outcome.Code != DataCode.CommittedLocal)
                    return DataResults.With<DataCommit>(outcome.Code, phase, id, error: outcome.Error, operation: operation);
                if (!ReferenceEquals(live, outcome.Value)) {
                    var previous = live;
                    Install(outcome.Value);
                    if (!metadata && !Owner.Recovering) PublishChanges(previous, outcome.Causes, replacementCause);
                }
                return DataResults.With(outcome.Code, phase, id,
                    id == Guid.Empty ? null : new DataCommit(versions[id], live.Version), operation: operation);
            } finally { gate.TrySetResult(true); }
        }
        private void Notify() {
            var handlers = Changed;
            if (handlers == null) return;
            foreach (Action<SaveSet> handler in handlers.GetInvocationList()) {
                try { handler(live); }
                catch (Exception error) {
                    try { ObserverError?.Invoke(DataResults.Of(DataCode.InvalidModel, DataPhase.Observer, error: error)); }
                    catch (Exception) { /* An observer cannot change a committed result. */ }
                }
            }
        }
        private static async Task<Result<DataCode>> Fence(Task<SaveSetWriter.Outcome> durable, Task publication, [CallerMemberName] string operation = null) {
            var result = await durable.ConfigureAwait(false);
            await publication.ConfigureAwait(false);
            return DataResults.Of(result.Code, DataPhase.Flush, error: result.Error, operation: operation);
        }
        // The suspension callback may have no future frame. Do not require the owner thread
        // to pump publication before the durable fence can finish. Keep observing this task.
        internal Task<Result<DataCode>> PauseAsync() {
            Check();
            if (!Ready) return Task.FromResult(DataResults.Of(DataCode.NotInitialized, DataPhase.Flush));
            return Fence(writer.Flush(), Task.CompletedTask);
        }
        internal Task<Result<DataCode>> FlushAsync() {
            Check();
            if (!Ready) return Task.FromResult(DataResults.Of(DataCode.NotInitialized, DataPhase.Flush));
            return Fence(writer.Flush(), published);
        }
        // Once closing starts no more saves can be admitted. The owner may dispose the codec
        // after this task finishes. A write failure remains visible to repeated close callers.
        internal Task<Result<DataCode>> CloseAsync() {
            Check();
            return CloseCore();
        }
        internal Task<Result<DataCode>> CloseInterrupted() {
            if (!Owner.Recovering) throw new InvalidOperationException("Only a surrendered startup may finish here.");
            return CloseCore();
        }
        private Task<Result<DataCode>> CloseCore() {
            if (opening) throw new InvalidOperationException("Finish opening before closing.");
            if (closing != null) return closing;
            var fence = writer == null ? Task.FromResult(DataResults.Of(DataCode.Success, DataPhase.Flush)) : Fence(writer.Flush(), published);
            closing = FinishClose(fence);
            return closing;
        }
        private async Task<Result<DataCode>> FinishClose(Task<Result<DataCode>> fence) {
            var result = await Owner.Wait(fence);
            if (!Owner.Recovering) Check();
            writer = null;
            live = null;
            unresolved = null;
            versions.Clear();
            ReleaseSubscriptions();
            Cloud.ReplaceActor(null);
            Changed = null;
            ObserverError = null;
            return result;
        }
    }
}