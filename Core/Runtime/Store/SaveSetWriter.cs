using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data {
    // Admissions, codec lifetime and main-thread publication belong to the Core coordinator.
    // The writer executes only immutable data and IO. It never invokes a model or a Unity API.
    internal sealed class SaveSetWriter {
        internal readonly struct Outcome {
            internal readonly DataCode Code;
            internal readonly SaveSet Value;
            internal readonly Exception Error;
            internal readonly IReadOnlyDictionary<Guid, string> Causes;
            internal Outcome(DataCode code, SaveSet value, Exception error = null, IReadOnlyDictionary<Guid, string> causes = null) {
                Causes = causes;
                Code = code;
                Value = value;
                Error = error;
            }
        }
        private sealed class Edit {
            internal SavePart Expected;
            internal string Cause;
            internal SavePart Part;
            internal readonly TaskCompletionSource<Outcome> Done = Completion();
        }
        private static TaskCompletionSource<Outcome> Completion() =>
            new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SaveSetFile store;
        private readonly SynchronizationContext context;
        private readonly int thread;
        private readonly Queue<Action> queue = new Queue<Action>();
        private bool running;
        private List<Edit> pending;
        // Only the drain touches these fields after construction.
        private SaveSetFile.View head;
        private Exception firstError;

        internal SaveSetWriter(SaveSetFile store, SaveSetFile.View ready, SynchronizationContext context) {
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            if (ready == null || ready.Source != SaveSetFile.Origin.Primary || ready.Value == null)
                throw new ArgumentException("A validated durable primary is required.");
            head = ready;
            this.context = context ?? throw new ArgumentNullException(nameof(context));
            thread = Thread.CurrentThread.ManagedThreadId;
        }
        private void CheckThread() {
            if (thread != Thread.CurrentThread.ManagedThreadId) throw new InvalidOperationException("Wrong writer admission thread.");
        }
        // A null expected part means that the key was not listed. A reference to an unchanged
        // capture remains valid across unrelated saves and bookkeeping writes.
        internal Task<Outcome> Save(SavePart expected, SavePart captured, string cause = "Save") {
            CheckThread();
            if (captured == null || ReferenceEquals(expected, captured) || (expected != null && expected.Id != captured.Id))
                throw new ArgumentException("A fresh capture for the expected key is required.");
            if (string.IsNullOrWhiteSpace(cause)) throw new ArgumentException("Missing local change cause.");
            var edit = new Edit { Expected = expected, Part = captured, Cause = cause };
            if (pending != null) {
                pending.Add(edit);
            } else {
                pending = new List<Edit> { edit };
                try {
                    context.Post(batch => {
                        CheckThread();
                        if (ReferenceEquals(batch, pending)) Seal();
                    }, pending);
                } catch {
                    pending = null;
                    throw;
                }
            }
            return edit.Done.Task;
        }
        // A receipt is conditional on the exact content and book it was derived from.
        // A stale operation returns the current snapshot for reconciliation, never a silent overwrite.
        internal Task<Outcome> Book(SaveSet expected, byte[] book) {
            CheckThread();
            if (expected == null || book == null) throw new ArgumentNullException();
            var captured = (byte[])book.Clone();
            var done = Completion();
            Seal();
            Enqueue(() => {
                if (!ReferenceEquals(head.Value, expected)) {
                    done.SetResult(new Outcome(DataCode.StaleMetadata, head.Value));
                    return;
                }
                try { done.SetResult(Commit(expected.WithBook(captured))); }
                catch (Exception error) { done.SetResult(Failed(error)); }
            });
            return done.Task;
        }
        // The coordinator supplies a fully validated cloud, merge or default snapshot, including
        // defaults for any newly authored keys. Do not accidentally drop previously listed records.
        // putAside names the account whose save is replaced. That save is on disk under its own name first.
        internal Task<Outcome> Replace(SaveSet expected, SaveSet replacement, string putAside = null) {
            CheckThread();
            if (expected == null || replacement == null || expected.Version == replacement.Version)
                throw new ArgumentException("A new whole-set content identity is required.");
            foreach (var key in expected.Parts.Keys)
                if (!replacement.Parts.ContainsKey(key)) throw new ArgumentException("Missing committed model.");
            var captures = new List<SavePart>(replacement.Parts.Count);
            foreach (var item in replacement.Parts.Values) captures.Add(item.Fresh());
            var next = new SaveSet(replacement.Version, replacement.Revision, captures, replacement.Book);
            var done = Completion();
            Seal();
            Enqueue(() => {
                if (!ReferenceEquals(head.Value, expected)) {
                    done.SetResult(new Outcome(DataCode.StaleLocal, head.Value));
                    return;
                }
                try {
                    if (putAside != null) store.PutAside(putAside, head.Value);
                    done.SetResult(Commit(next));
                }
                catch (Exception error) { done.SetResult(Failed(error)); }
            });
            return done.Task;
        }
        // Flush is a FIFO fence. It never waits on the Unity pump to seal accepted writes.
        internal Task<Outcome> Flush() {
            CheckThread();
            Seal();
            var done = Completion();
            Enqueue(() => {
                var failure = firstError;
                firstError = null;
                done.SetResult(new Outcome(failure == null ? DataCode.Success : FailureCode(failure), head.Value, failure));
            });
            return done.Task;
        }
        private void Seal() {
            var batch = pending;
            pending = null;
            if (batch != null) Enqueue(() => Write(batch));
        }
        private static DataCode FailureCode(Exception error) =>
            error is SaveBudgetExceededException ? DataCode.BudgetExceeded : DataCode.WriteFailed;
        private Outcome Failed(Exception error) {
            firstError ??= error;
            return new Outcome(FailureCode(error), head.Value, error);
        }
        private Outcome Commit(SaveSet next) {
            head = store.Commit(head, next);
            return new Outcome(DataCode.CommittedLocal, head.Value);
        }
        private void Write(List<Edit> batch) {
            try {
                var accepted = new Dictionary<Guid, SavePart>();
                var causes = new Dictionary<Guid, string>();
                foreach (var edit in batch) {
                    var key = edit.Part.Id;
                    head.Value.Parts.TryGetValue(key, out var current);
                    if (!ReferenceEquals(current, edit.Expected) || accepted.ContainsKey(key))
                        edit.Done.SetResult(new Outcome(DataCode.StaleLocal, head.Value));
                    else {
                        accepted.Add(key, edit.Part);
                        causes.Add(key, edit.Cause);
                    }
                }
                if (accepted.Count == 0) return;
                var captured = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string>(causes);
                var committed = Commit(head.Value.Apply(accepted.Values, head.Value.Book));
                var result = new Outcome(committed.Code, committed.Value, committed.Error, captured);
                foreach (var edit in batch) edit.Done.TrySetResult(result);
            } catch (Exception error) {
                var result = Failed(error);
                foreach (var edit in batch) edit.Done.TrySetResult(result);
            }
        }
        private void Enqueue(Action work) {
            lock (queue) {
                queue.Enqueue(work);
                if (running) return;
                running = true;
                Task.Run(Drain);
            }
        }
        private void Drain() {
            while (true) {
                Action work;
                lock (queue) {
                    if (queue.Count == 0) {
                        running = false;
                        return;
                    }
                    work = queue.Dequeue();
                }
                work();
            }
        }
    }
}