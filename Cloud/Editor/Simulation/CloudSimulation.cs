using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using RiseOn.Auth;
namespace RiseOn.Data.Cloud.Editor {
    // These files emulate the remote service under Library, not player-local save IO.
#pragma warning disable RODA001
    internal enum CloudScenario { Online, Offline, Quota, UnknownAfterWrite }
    [InitializeOnLoad]
    internal static class CloudSimulation {
        internal static SimulationCloud current;
        static CloudSimulation() {
            Install();
            EditorApplication.playModeStateChanged += state => { if (state is PlayModeStateChange.ExitingPlayMode) Stop(); if (state is PlayModeStateChange.EnteredPlayMode) Install(); };
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
        }
        internal static void Install() { DataCloudSdk.editorPlatform = () => current = new SimulationCloud(); DataCloudSdk.editorView = CloudSimulationView.ChooseAsync; }
        internal static void Stop() { DataCloudSdk.Shutdown(); CloudSimulationView.Stop(); current = null; }
        internal static void Reset() {
            if (UnityEngine.Application.isPlaying) throw new InvalidOperationException("Stop Play Mode before resetting cloud fixtures.");
            var path = Path.GetFullPath("Library/RiseOn/DataCloudSimulation/Remote");
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        internal static async Task SeedAsync(Guid id) {
            if (current == null || AuthSdk.State.Status is not AuthStatus.SignedIn) throw new InvalidOperationException("Boot with Auth simulation SignedIn before seeding a remote copy.");
            if (!DataCloudCatalog.bindings.TryGetValue(id, out var binding)) throw new InvalidOperationException("Choose an applied cloud key.");
            using var subscription = DataSdk.ObserveChanges(new[] { binding.Key }, value => binding.version = value.Version);
            var local = binding.Read();
            if (!local.IsSuccess || local.Bytes == null) throw new InvalidOperationException("Save a local snapshot through Data before seeding a cloud copy.");
            var previous = await current.ReadAsync(id.ToString("N"));
            var envelope = new CloudEnvelope { slot = id, schema = local.Schema, payload = local.Bytes, digest = local.Digest, owner = AuthSdk.State.Platform + ":" + AuthSdk.State.Self.Id, commit = Guid.NewGuid().ToString("N"), device = "Simulated cloud device", savedUtc = DateTime.UtcNow };
            current.Seed(id.ToString("N"), previous.copies.Select(value => value.bytes).Concat(new[] { envelope.Encode() }).ToArray());
        }
    }
    internal sealed class SimulationCloud : ICloudPlatform {
        private const string Root = "Library/RiseOn/DataCloudSimulation/Remote";
        public string Name => "Editor simulation";
        public event Action Invalidated;
        internal int writes;
        internal bool missingConfirmed = true;
        internal string Identity => CloudSimulationSettings.instance.identity;
        private string DirectoryFor(string filename) { return Path.Combine(Root, CloudEnvelope.Hash(System.Text.Encoding.UTF8.GetBytes(AuthSdk.State.Platform + ":" + AuthSdk.State.Self?.Id + ":" + Identity)), filename); }
        internal Func<Task> beforeWrite;
        internal bool disposed;
        public Task<string> IdentityAsync() { Check(); return Task.FromResult(Identity); }
        public Task<RemoteRead> ReadAsync(string filename) {
            Check(); var result = new RemoteRead { confirmedMissing = missingConfirmed }; var path = DirectoryFor(filename);
            if (Directory.Exists(path)) foreach (var file in Directory.GetFiles(path, "*.remote").OrderBy(value => value, StringComparer.Ordinal)) {
                var bytes = File.ReadAllBytes(file); result.copies.Add(new RemoteCopy { id = Path.GetFileName(file), bytes = bytes, device = null, savedUtc = null });
            }
            result.confirmedMissing &= result.copies.Count is 0;
            result.nativeConflict = result.copies.Count > 1;
            result.context = CloudEnvelope.Hash(System.Text.Encoding.UTF8.GetBytes(string.Join("|", result.copies.Select(value => value.id + ":" + CloudEnvelope.Hash(value.bytes)))));
            return Task.FromResult(result);
        }
        public async Task WriteAsync(string filename, byte[] bytes, string expectedContext, string owner, string identity) {
            Check(); var fresh = await ReadAsync(filename);
            if (fresh.context != expectedContext) throw new CloudFault(DataCloudCode.StaleContext, "Simulation remote changed.", "Simulation");
            if (beforeWrite != null) await beforeWrite();
            var scenario = CloudSimulationSettings.instance.scenario;
            if (scenario is CloudScenario.Quota) throw new CloudFault(DataCloudCode.Quota, "Simulation quota reached.", "Simulation", "Quota");
            var path = DirectoryFor(filename); Directory.CreateDirectory(path);
            foreach (var file in Directory.GetFiles(path, "*.remote")) File.Delete(file);
            File.WriteAllBytes(Path.Combine(path, "0.remote"), bytes); ++writes;
            if (scenario is CloudScenario.UnknownAfterWrite) throw new CloudFault(DataCloudCode.UnknownOutcome, "Simulation ACK lost after native write.", "Simulation", "LostAck", true);
        }
        internal void Seed(string filename, byte[][] copies) {
            var path = DirectoryFor(filename); Directory.CreateDirectory(path);
            foreach (var file in Directory.GetFiles(path, "*.remote")) File.Delete(file);
            for (var i = 0; i < copies.Length; i++) File.WriteAllBytes(Path.Combine(path, i + ".remote"), copies[i]);
            Invalidated?.Invoke();
        }
        internal void SwitchIdentity() { var fixture = CloudSimulationSettings.instance; fixture.identity = Guid.NewGuid().ToString("N"); fixture.Store(); Invalidated?.Invoke(); }
        internal void NotifyReconnect() { DataCloudSdk.manager?.Reconnect(); }
        private void Check() { if (disposed) throw new ObjectDisposedException(nameof(SimulationCloud)); if (CloudSimulationSettings.instance.scenario is CloudScenario.Offline) throw new CloudFault(DataCloudCode.Offline, "Simulation network unavailable.", "Simulation", "Offline"); }
        public Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict) { throw new InvalidOperationException("Editor uses the UIDocument conflict view."); }
        public void CloseView() { CloudSimulationView.Stop(); }
        public void Dispose() { disposed = true; Invalidated = null; }
    }
#pragma warning restore RODA001
}