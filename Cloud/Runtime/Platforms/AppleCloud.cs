﻿#if UNITY_IOS
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AOT;
using Newtonsoft.Json.Linq;
namespace RiseOn.Data.Cloud {
    internal sealed class AppleCloud : ICloudPlatform, INativeSetPlatform {
        private delegate void NativeCallback(int operation, IntPtr result);
        private static readonly NativeCallback callback = Completed;
        private static readonly Dictionary<int, TaskCompletionSource<string>> pending = new();
        private static int serial;
        private static AppleCloud current;
        private bool disposed;
        public string Name => "iOS";
        public event Action Invalidated;
        [DllImport("__Internal")] private static extern void ROCCloudRun(int id, string operation, string arguments, NativeCallback completed);
        [DllImport("__Internal")] private static extern void ROCCloudStop();
        [DllImport("__Internal")] private static extern void ROCCloudCloseView();
        internal AppleCloud() { current = this; ROCCloudRun(0, "listen", "{}", callback); }
        public Task<string> IdentityAsync() { return Call("identity", new JObject()); }
        // GameKit enumeration has no exposed network-freshness proof; empty is Unknown.
        public bool CanConfirmAbsence => false;
        public async Task<NativeSetIdentity> VerifyIdentityAsync() => NativeSetIdentity.Parse(await Call("identitySet", new JObject()));
        public async Task<RemoteRead> ReadSetAsync(string filename, NativeSetIdentity expected) =>
            NativeWire.Read(await Call("readSet", new JObject { ["filename"] = filename, ["player"] = expected.Player, ["principal"] = expected.Principal }));
        public async Task<RemoteRead> ReadAsync(string filename) { return NativeWire.Read(await Call("read", new JObject { ["filename"] = filename })); }
        public async Task WriteAsync(string filename, byte[] bytes, string expectedContext, string owner, string identity) { await Call("write", new JObject { ["filename"] = filename, ["data"] = Convert.ToBase64String(bytes), ["context"] = expectedContext, ["owner"] = owner, ["identity"] = identity }); }
        public async Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict) { return NativeWire.Choice(await Call("choose", JObject.Parse(NativeWire.Conflict(conflict)))); }
        public void CloseView() { ROCCloudCloseView(); }
        private Task<string> Call(string operation, JObject arguments) {
            if (disposed) throw new ObjectDisposedException(nameof(AppleCloud));
            var id = ++serial; var completion = new TaskCompletionSource<string>(); pending.Add(id, completion);
            try { ROCCloudRun(id, operation, arguments.ToString(Newtonsoft.Json.Formatting.None), callback); }
            catch { pending.Remove(id); throw; }
            return completion.Task;
        }
        [MonoPInvokeCallback(typeof(NativeCallback))]
        private static void Completed(int id, IntPtr text) {
            var json = Marshal.PtrToStringAnsi(text);
            DataCloudSdk.Post(() => {
                if (id is 0) { current?.Invalidated?.Invoke(); return; }
                if (!pending.TryGetValue(id, out var completion)) return;
                pending.Remove(id);
                try {
                    var value = JObject.Parse(json);
                    if (value["error"] is JObject error) completion.TrySetException(NativeWire.Fault((string)error["code"], (string)error["domain"], (string)error["vendor"], (string)error["message"], (bool?)error["dispatched"] is true));
                    else completion.TrySetResult((string)value["value"]);
                } catch (Exception error) { completion.TrySetException(error); }
            });
        }
        public void Dispose() {
            disposed = true;
            if (current == this) { current = null; ROCCloudStop(); }
            foreach (var completion in pending.Values) completion.TrySetException(new OperationCanceledException("Cloud bridge stopped.")); pending.Clear();
        }
    }
}
#endif