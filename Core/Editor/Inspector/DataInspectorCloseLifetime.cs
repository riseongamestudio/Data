﻿using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEditor;

namespace RiseOn.Data.Editor {
    // No window references or worker-thread Unity calls. The Editor pump observes results
    // even after the originating window closes; tasks own resources until the fence settles.
    internal sealed class DataCloseQueue {
        private readonly List<Task> pending = new();
        internal int Count => pending.Count;
        internal void Add(Func<Task> close) {
            Task task;
            try { task = close() ?? Task.FromException(new InvalidOperationException()); }
            catch (Exception error) { task = Task.FromException(error); }
            pending.Add(task);
        }
        internal int Drain() {
            var failures = 0;
            for (var i = pending.Count - 1; i >= 0; i--) {
                var task = pending[i];
                if (!task.IsCompleted) continue;
                if (task.IsFaulted) { _ = task.Exception; failures++; }
                else if (task.IsCanceled) failures++;
                pending.RemoveAt(i);
            }
            return failures;
        }
    }

    internal static class DataInspectorCloseLifetime {
        private static readonly DataCloseQueue queue = new();
        private static bool attached;
        internal static bool Pending => queue.Count > 0;
        internal static void Close(Func<Task> close) {
            if (!attached) {
                attached = true;
                // Do not block the owner thread on IO/publication. Keep the domain and
                // Editor pump alive until admitted closes actually complete.
                EditorApplication.LockReloadAssemblies();
                EditorApplication.update += Update;
                EditorApplication.wantsToQuit += CanQuit;
            }
            queue.Add(close);
        }
        private static bool CanQuit() => queue.Count == 0;
        private static void Update() {
            var failures = queue.Drain();
            if (queue.Count == 0 && attached) {
                attached = false;
                EditorApplication.update -= Update;
                EditorApplication.wantsToQuit -= CanQuit;
                EditorApplication.UnlockReloadAssemblies();
            }
            for (var i = 0; i < failures; i++)
                UnityEngine.Debug.LogError("Data Inspector simulation close failed. Admitted IO has settled; inspect fixture state before reopening. No clean-close claim was made.");
        }
    }
}