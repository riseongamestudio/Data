﻿#if UNITY_ANDROID
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
namespace RiseOn.Data.Cloud {
    internal sealed class AndroidCloud : ICloudPlatform, INativeSetPlatform {
        private readonly HashSet<Callback> pending = new();
        private static readonly HashSet<Callback> retained = new();
        private bool disposed;
        public string Name => "Android";
        public event Action Invalidated { add { } remove { } }
        private StartupGrant nextGrant;
        // JNI holds an opaque reference, never a bearer string. The owner closes
        // the grant on every return path, including a new local save or cancellation.
        internal sealed class StartupGrant : IDisposable {
            internal AndroidJavaObject Handle { get; private set; }
            public void Attach(INativeSetPlatform target) {
                if (target is AndroidCloud android) android.nextGrant = this;
            }
            public async Task<bool> RequestAsync(string player, CancellationToken token) {
                token.ThrowIfCancellationRequested();
                var id = Guid.NewGuid().ToString("N");
                Handle = new AndroidJavaObject("com.riseon.datacloud.CloudBridge$ReadGrant");
                var view = new AndroidCloud();
                var response = view.Call("requestAccess", player, id, Handle);
                using var registration = token.Register(() => DataCloudSdk.Post(() => {
                    if (response.IsCompleted) return;
                    using var owner = new AndroidJavaClass("com.riseon.datacloud.CloudBridge");
                    owner.CallStatic("cancelAccess", id);
                }));
                return await response == "granted" && !token.IsCancellationRequested;
            }
            public void Dispose() {
                var handle = Handle;
                Handle = null;
                if (handle == null) return;
                try { handle.Call("close"); }
                finally { handle.Dispose(); }
            }
        }
        public Task<string> IdentityAsync() { return Task.FromResult("pgs"); }
        // PGS exposes a fresh enumeration, but no account-bound atomic enumeration token.
        // A pre/post player check cannot rule out an unobserved A->B->A switch for an empty result.
        public bool CanConfirmAbsence => false;
        public async Task<NativeSetIdentity> VerifyIdentityAsync() => NativeSetIdentity.Parse(await Call("identitySet"));
        public async Task<RemoteRead> ReadSetAsync(string filename, NativeSetIdentity expected) {
            var grant = nextGrant;
            nextGrant = null;
            return NativeWire.Read(grant?.Handle == null
                ? await Call("readSet", filename, expected.Player)
                : await Call("readSetWithGrant", filename, expected.Player, grant.Handle));
        }
        public async Task<RemoteRead> ReadAsync(string filename) { return NativeWire.Read(await Call("read", filename)); }
        public async Task WriteAsync(string filename, byte[] bytes, string expectedContext, string owner, string identity) { await Call("write", filename, Convert.ToBase64String(bytes), expectedContext, owner); }
        public async Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict) { return NativeWire.Choice(await Call("choose", NativeWire.Conflict(conflict))); }
        public void CloseView() { using var bridge = new AndroidJavaClass("com.riseon.datacloud.CloudBridge"); bridge.CallStatic("closeView"); }
        private Task<string> Call(string operation, params object[] parameters) {
            if (disposed) throw new ObjectDisposedException(nameof(AndroidCloud));
            var completed = new TaskCompletionSource<string>();
            Callback callback = null; callback = new Callback((data, error) => { pending.Remove(callback); retained.Remove(callback); if (error == null) completed.TrySetResult(data); else completed.TrySetException(error); }, () => completed.TrySetException(new OperationCanceledException("Cloud bridge stopped."))); pending.Add(callback); retained.Add(callback);
            try {
                using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
                using var bridge = new AndroidJavaClass("com.riseon.datacloud.CloudBridge");
                var arguments = new object[parameters.Length + 2]; arguments[0] = activity; Array.Copy(parameters, 0, arguments, 1, parameters.Length); arguments[arguments.Length - 1] = callback;
                bridge.CallStatic(operation, arguments);
            }
            catch { pending.Remove(callback); retained.Remove(callback); throw; }
            return completed.Task;
        }
        public void Dispose() {
            if (disposed) return;
            disposed = true;
            try { CloseView(); }
            finally {
                // Native callbacks retain their proxy until completion and only release the pending waiter.
                foreach (var callback in new List<Callback>(pending)) callback.Stop();
                pending.Clear();
            }
        }
        private sealed class Callback : AndroidJavaProxy {
            private readonly Action<string, Exception> completed;
            private readonly Action canceled;
            internal Callback(Action<string, Exception> completed, Action canceled) : base("com.riseon.datacloud.CloudBridge$Callback") { this.completed = completed; this.canceled = canceled; }
            internal void Stop() { canceled(); }
            [UnityEngine.Scripting.Preserve]
            public void complete(string data, string code, string domain, string vendorCode, string message, bool dispatched) {
                DataCloudSdk.Post(() => completed(data, code == null ? null : NativeWire.Fault(code, domain, vendorCode, message, dispatched)));
            }
        }
    }
}
#endif