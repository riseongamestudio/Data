using System;
using System.IO;
namespace RiseOn.Data {
    internal sealed class StoreFiles {
        internal Action<DataPhase, string> Fault;
        internal byte[] Read(string path) {
            Fault?.Invoke(DataPhase.Read, path);
            try { return File.ReadAllBytes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
        internal void Write(string path, byte[] bytes, DataPhase phase) {
            Fault?.Invoke(phase, path);
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            file.Write(bytes, 0, bytes.Length); file.Flush(true);
        }
        internal void Promote(string temp, string target, DataPhase phase) {
            Fault?.Invoke(phase, target);
            // No delete/move fallback: an unsupported atomic replacement is a write failure.
            if (File.Exists(target)) File.Replace(temp, target, null);
            else File.Move(temp, target);
        }
        internal void Preserve(string path) {
            var bytes = Read(path); if (bytes == null) return;
            var target = path + ".rejected-" + Guid.NewGuid().ToString("N");
            Write(target, bytes, DataPhase.Repair);
        }
    }
}