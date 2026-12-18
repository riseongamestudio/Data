﻿using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace RiseOn.Data {
    // Only the save set's continuations can be serviced at teardown. Never pump
    // the global Unity queue, change SynchronizationContext, or run user work on IO.
    internal sealed class SaveSetOwner {
        private readonly SynchronizationContext context = SynchronizationContext.Current;
        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private readonly Queue<Action> ready = new();
        private int outstanding;
        private bool finishing;
        // Only a destroyed host may leave an already sealed fence behind. A later
        // subsystem on this exact thread can service its internal completions.
        private readonly Thread originalThread = Thread.CurrentThread;
        private volatile bool released;
        private bool recovering;
        internal bool Released => released;
        internal bool Settled { get; private set; }
        internal bool OriginalThread => ReferenceEquals(originalThread, Thread.CurrentThread);
        internal bool Recovering => recovering && OriginalThread;
        internal void ReleaseAtDestruction() {
            Check();
            lock (ready) released = true;
        }
        internal bool FinishReleased(int milliseconds) {
            if (!released || !OriginalThread || recovering)
                throw new InvalidOperationException("Only the original thread may finish a surrendered fence.");
            recovering = true;
            try { return Settled = Drain(milliseconds); }
            finally { recovering = false; }
        }
        private void Check() {
            if (thread != Thread.CurrentThread.ManagedThreadId || (context != SynchronizationContext.Current && !Recovering))
                throw new InvalidOperationException("Use the save set's owning context.");
        }
        private void Schedule(Task task, Action continuation) {
            Check();
            lock (ready) ++outstanding;
            task.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(() => {
                bool post;
                lock (ready) {
                    ready.Enqueue(continuation);
                    post = !finishing && !released;
                    Monitor.Pulse(ready);
                }
                if (post) Post();
            });
        }
        private void Post() {
            if (released) return;
            try {
                context.Post(_ => {
                    if (!released) Dispatch();
                }, null);
            } catch (Exception error) when (released && !(error is OutOfMemoryException)) {
                // The original context closed during Post. The queue owns the work.
            }
        }
        private void Dispatch() {
            Action action;
            lock (ready) {
                // A termination drain can have consumed this post before the next frame.
                if (ready.Count == 0) return;
                Check();
                action = ready.Dequeue();
            }
            try { action(); }
            finally { lock (ready) --outstanding; }
        }
        internal bool Drain(int milliseconds) {
            Check();
            var clock = Stopwatch.StartNew();
            lock (ready) {
                if (finishing) return false;
                finishing = true;
            }
            try {
                for (;;) {
                    lock (ready) {
                        if (outstanding == 0) return true;
                        long left = milliseconds - clock.ElapsedMilliseconds;
                        if (left <= 0) return false;
                        if (ready.Count == 0) {
                            Monitor.Wait(ready, (int)left);
                            continue;
                        }
                    }
                    Dispatch();
                }
            } finally {
                int pending;
                lock (ready) {
                    finishing = false;
                    pending = ready.Count;
                }
                // A timeout is not a release. Resume normal dispatch if the owner survives.
                for (int i = 0; i < pending; i++) Post();
            }
        }

        internal readonly struct Completion<T> : ICriticalNotifyCompletion {
            private readonly SaveSetOwner owner;
            private readonly Task<T> work;
            internal Completion(SaveSetOwner owner, Task<T> work) { this.owner = owner; this.work = work; }
            public Completion<T> GetAwaiter() => this;
            public bool IsCompleted => work.IsCompleted;
            public T GetResult() => work.GetAwaiter().GetResult();
            public void OnCompleted(Action resume) => UnsafeOnCompleted(resume);
            public void UnsafeOnCompleted(Action resume) {
                if (owner == null) work.GetAwaiter().UnsafeOnCompleted(resume);
                else owner.Schedule(work, resume);
            }
        }
        internal static Completion<T> Track<T>(SaveSetOwner owner, Task<T> task) => new(owner, task);
        internal Completion<T> Wait<T>(Task<T> task) => new(this, task);
        private static async Task<bool> Complete(Task task) { await task.ConfigureAwait(false); return true; }
        internal Completion<bool> Wait(Task task) => new(this, Complete(task));
    }
}