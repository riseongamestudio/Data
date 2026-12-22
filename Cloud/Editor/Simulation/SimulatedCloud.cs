using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace RiseOn.Data.Cloud.Editor {
    // Stands in for Play Games and GameKit, with their rules: a write names the state it replaces, and two devices that race leave two copies.
    // The game runs the same sync code as on a phone. Saves live in Library, so they survive Play sessions like a real cloud.
    internal sealed class SimulatedCloud : ICloudPlatform {
        internal const string DefaultFolder = "Library/RiseOn/DataCloudSimulation/Saves";
        private readonly string folder;
        private readonly Func<string> player;
        private readonly Func<CloudScenario> scenario;
        private bool disposed;
        internal int Reads { get; private set; }
        internal int Writes { get; private set; }
        internal Action BeforeWrite;
        internal Func<DataCloudConflict, Task<DataCloudChoice>> Choose;
        public event Action Changed;
        internal SimulatedCloud(Func<string> player, Func<CloudScenario> scenario, string folder = DefaultFolder) { this.player = player; this.scenario = scenario; this.folder = folder; }

        private static string Hash(byte[] bytes) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private string Folder(string filename, string owner) => Path.Combine(folder, Hash(Encoding.UTF8.GetBytes(owner + "/" + filename)).Substring(0, 16));
        private static string[] Files(string path) => Directory.Exists(path) ? Directory.GetFiles(path, "*.save").OrderBy(file => file, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
        private static string Context(string[] files) => files.Length == 0 ? "missing" : Hash(Encoding.UTF8.GetBytes(string.Join("|", files.Select(file => Path.GetFileName(file) + Hash(File.ReadAllBytes(file))))));
        private async Task Answer() {
            if (disposed) throw new ObjectDisposedException(nameof(SimulatedCloud));
            if (scenario() == CloudScenario.Offline) throw new CloudFault(DataCloudCode.Offline, "Simulated: no connection.");
            if (scenario() == CloudScenario.NoAnswer) await new TaskCompletionSource<bool>().Task;
        }
        public Task<string> PlayerAsync() => Task.FromResult(player());
        public async Task<RemoteRead> ReadAsync(string filename, string owner) {
            ++Reads;
            await Answer();
            Check(owner);
            var files = Files(Folder(filename, owner));
            return new RemoteRead { context = Context(files), copies = files.Select(file => new RemoteCopy {
                bytes = File.ReadAllBytes(file), savedUtc = File.GetLastWriteTimeUtc(file), device = Path.GetFileNameWithoutExtension(file).Substring(3) }).ToList() };
        }
        private void Check(string owner) { if (player() != owner) throw new CloudFault(DataCloudCode.SessionChanged, "Simulated: the player changed."); }
        public async Task WriteAsync(string filename, byte[] bytes, string expectedContext, string owner) {
            await Answer();
            BeforeWrite?.Invoke();
            Check(owner);
            string path = Folder(filename, owner);
            var files = Files(path);
            if (Context(files) != expectedContext) throw new CloudFault(DataCloudCode.SessionChanged, "Simulated: the cloud save changed before the write.");
            if (scenario() == CloudScenario.WriteFails) throw new CloudFault(DataCloudCode.Unavailable, "Simulated: the platform refused the write.");
            foreach (string file in files) File.Delete(file);
            Put(path, "0. This Editor", bytes);
            ++Writes;
            if (scenario() == CloudScenario.WriteReplyLost) throw new CloudFault(DataCloudCode.Unavailable, "Simulated: the reply to the write was lost.", dispatched: true);
        }
        private static void Put(string path, string name, byte[] bytes) { Directory.CreateDirectory(path); File.WriteAllBytes(Path.Combine(path, name + ".save"), bytes); }

        // Another device of the same player. racing: it wrote at the same time, so the platform keeps both copies.
        internal void PutFromOtherDevice(string filename, string owner, byte[] bytes, bool racing) {
            string path = Folder(filename, owner);
            if (!racing) foreach (string file in Files(path)) File.Delete(file);
            Put(path, "1. Other device", bytes);
            Changed?.Invoke();
        }
        internal static void Clear(string folder = DefaultFolder) { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        public Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, DataCloudText text) => Choose?.Invoke(conflict) ?? Task.FromResult(DataCloudChoice.Later);
        public void CloseView() { }
        public void Dispose() { disposed = true; }
    }
}