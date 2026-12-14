using System;
using System.IO;
namespace RiseOn.Data {
    internal sealed class StoreFiles {
        internal Action<DataPhase, string> fault;
        internal byte[] Read(string path) {
            fault?.Invoke(DataPhase.Read, path);
            try { return File.ReadAllBytes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
        internal void Write(string path, byte[] bytes, DataPhase phase) {
            fault?.Invoke(phase, path);
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            file.Write(bytes, 0, bytes.Length); file.Flush(true);
        }
        internal void Promote(string temp, string target, DataPhase phase) {
            fault?.Invoke(phase, target);
            // No delete/move fallback: an unsupported atomic replacement is a write failure.
            if (File.Exists(target)) ReplaceTransient(temp, target);
            else File.Move(temp, target);
        }
        private static void ReplaceTransient(string temp, string target) { AtomicReplaceRetry.Run(temp, target, (source, destination) => File.Replace(source, destination, null)); }
        internal void Preserve(string path) {
            var bytes = Read(path); if (bytes == null) return;
            var target = path + ".rejected-" + Guid.NewGuid().ToString("N");
            Write(target, bytes, DataPhase.Repair);
        }
    }
}