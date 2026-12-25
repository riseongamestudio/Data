using System;
using System.IO;
using System.Linq;

namespace RiseOn.Data {
    // One file instance per store, used by that store's single writer. Byte checks detect external
    // changes between operations. They are not an interprocess compare-and-swap.
    internal sealed class SaveSetFile {
        internal enum Origin { Primary, Backup, Missing, Lost }
        internal sealed class View {
            internal SaveSet Value { get; }
            internal Origin Source { get; }
            private readonly SaveSetFile file;
            private readonly byte[] primary, backup;
            internal View(SaveSetFile file, SaveSet value, Origin source, byte[] primary, byte[] backup) {
                this.file = file;
                this.primary = primary;
                this.backup = backup;
                Value = value;
                Source = source;
            }
            internal void AssertCurrent(SaveSetFile current) {
                if (!ReferenceEquals(current, file) || !Same(primary, file.Read(file.path)) ||
                    (Source != Origin.Primary && !Same(backup, file.Read(file.path + ".bak"))))
                    throw new IOException("Save files changed outside the writer.");
                if (Value == null) file.adoption.AssertNoData();
            }
            internal byte[] Primary => primary == null ? null : (byte[])primary.Clone();
            internal byte[] Backup => backup == null ? null : (byte[])backup.Clone();
        }

        private readonly StoreFiles files;
        private readonly SaveSetCodec codec;
        private readonly string path;
        private readonly PerKeyAdoptionGuard adoption;
        internal SaveSetFile(string directory, SaveSetCodec codec, StoreFiles files, string previousStoreDirectory = null) {
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory)) throw new ArgumentException("Absolute save directory required.");
            if (codec == null || !codec.IsLocal) throw new ArgumentException("Local save profile required.");
            this.files = files ?? throw new ArgumentNullException(nameof(files));
            this.codec = codec;
            path = Path.Combine(directory, "save-set.data");
            adoption = new PerKeyAdoptionGuard(directory, previousStoreDirectory, files);
        }
        internal DateTime? WrittenUtc => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        private byte[] Read(string file) {
            files.fault?.Invoke(DataPhase.Read, file);
            try {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                // Do not treat an unsupported size, transient short read or an OS error as permission to reset.
                if (stream.Length > codec.Limit) throw new SaveBudgetExceededException(stream.Length, codec.Limit);
                var bytes = new byte[checked((int)stream.Length)];
                for (int offset = 0; offset < bytes.Length;) {
                    int n = stream.Read(bytes, offset, bytes.Length - offset);
                    if (n == 0) throw new EndOfStreamException();
                    offset += n;
                }
                if (stream.ReadByte() != -1) throw new IOException("File changed while reading.");
                return bytes;
            } catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
        private SaveSet Decode(byte[] bytes) {
            if (bytes == null) return null;
            try { return codec.Open(bytes); }
            catch (InvalidDataException) { return null; }
        }
        internal View Inspect() {
            var primary = Read(path);
            var value = Decode(primary);
            return value != null ? new View(this, value, Origin.Primary, primary, null) : Fallback(primary);
        }
        private View Fallback(byte[] primary) {
            var backup = Read(path + ".bak");
            var value = Decode(backup);
            var source = value != null ? Origin.Backup :
                primary == null && backup == null ? Origin.Missing : Origin.Lost;
            if (value == null) adoption.AssertNoData();
            return new View(this, value, source, primary, backup);
        }
        // Only call after a definitive invalid-model result on the main thread.
        // Never call for unsupported schemas, failed migrations, unavailable keys or transient errors.
        internal View RejectModel(View rejected) {
            rejected.AssertCurrent(this);
            if (rejected.Source == Origin.Primary) return Fallback(rejected.Primary);
            if (rejected.Source == Origin.Backup) {
                adoption.AssertNoData();
                return new View(this, null, Origin.Lost, rejected.Primary, rejected.Backup);
            }
            throw new InvalidOperationException("No candidate to reject.");
        }

        private static bool Same(byte[] a, byte[] b) => ReferenceEquals(a, b) || (a != null && b != null && a.SequenceEqual(b));
        private void Prepare(string temp, byte[] bytes, DataPhase phase, bool authenticate) {
            files.Write(temp, bytes, phase);
            files.fault?.Invoke(DataPhase.TempVerify, temp);
            var actual = Read(temp);
            if (!Same(bytes, actual)) throw new IOException("Temporary save verification failed.");
            if (authenticate) codec.Open(actual);
        }
        private void Preserve(string suffix, byte[] bytes, DataPhase phase, bool valid) {
            if (bytes == null) return;
            var target = path + suffix;
            Prepare(target + ".tmp", bytes, phase, valid);
            files.Promote(target + ".tmp", target, phase);
        }

        // The save of an account that is not playing now waits in its own file. The save in use is always newer than
        // the file with its account's name, so nothing ever has to delete one.
        private string AsidePath(string account) => path + "." + BitConverter.ToString(Convert.FromBase64String(account), 0, 16).Replace("-", "").ToLowerInvariant();
        internal void PutAside(string account, SaveSet set) {
            var target = AsidePath(account);
            Prepare(target + ".tmp", codec.Seal(set), DataPhase.Backup, true);
            files.Promote(target + ".tmp", target, DataPhase.Backup);
        }
        internal SaveSet Aside(string account) {
            var set = Decode(Read(AsidePath(account)));
            return set != null && SetCloudBook.OwnerOf(set) == account ? set : null;
        }

        // The coordinator validates every known model before treating a View as usable.
        // Repair does not roll content identity or overwrite the only usable backup.
        internal View Repair(View source) {
            if (source.Source != Origin.Backup) throw new InvalidOperationException("Backup required.");
            return Promote(source, source.Value, source.Backup, DataPhase.Repair);
        }
        internal View Commit(View source, SaveSet next) => Promote(source, next, codec.Seal(next), DataPhase.Promote);
        private View Promote(View source, SaveSet next, byte[] bytes, DataPhase phase) {
            source.AssertCurrent(this);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Prepare(path + ".tmp", bytes, DataPhase.TempWrite, true);
            source.AssertCurrent(this);
            if (source.Source == Origin.Primary) Preserve(".bak", source.Primary, DataPhase.Backup, true);
            else if (source.Primary != null) Preserve(".rejected", source.Primary, DataPhase.Repair, false);
            source.AssertCurrent(this);
            files.Promote(path + ".tmp", path, phase);
            return new View(this, next, Origin.Primary, bytes, null);
        }
    }
}