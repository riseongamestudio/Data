#if UNITY_ANDROID
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
namespace RiseOn.Data.Cloud {
    internal sealed class AndroidCloud : ICloudPlatform {
        private readonly HashSet<Callback> pending = new();
        private static readonly HashSet<Callback> retained = new();
        private bool disposed;
        // Play Games has no change notification. The pack checks again when the player returns to the game.
        public event Action Changed { add { } remove { } }
        public Task<string> PlayerAsync() => Call("player");
        public async Task<RemoteRead> ReadAsync(string filename, string player) => NativeWire.Read(await Call("read", filename, player));
        public Task WriteAsync(string filename, byte[] bytes, string expectedContext, string player) => Call("write", filename, Convert.ToBase64String(bytes), expectedContext, player);
        public async Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, DataCloudText text) =>
            NativeWire.Choice(await Call("choose", NativeWire.Dialog(conflict, text).ToString(Newtonsoft.Json.Formatting.None)));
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