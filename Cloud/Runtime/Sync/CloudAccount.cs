using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Auth;

namespace RiseOn.Data.Cloud {
    // One signed-in player connected to one opened local store. A new sign-in gets a new account object;
    // the local store stays open and usable through every change.
    internal sealed class CloudAccount : IDisposable {
        internal const int ReadTimeout = 10000, PlayerTimeout = 5000;
        internal readonly SaveSetStore Store;
        internal readonly ICloudPlatform Platform;
        internal readonly SetCloudSync.Actor Actor;
        private readonly CloudWriter writer;
        private readonly AuthState state;
        internal readonly string Filename;
        internal string Player => state.Self.Id;
        private bool disposed;
        internal RemoteRead LastRead { get; private set; }
        internal bool IsCurrent => !disposed && ReferenceEquals(DataSdk.Active, Store) && Same(AuthSdk.State, state);
        private static bool Same(AuthState now, AuthState then) => now.Status == AuthStatus.SignedIn && now.Platform == then.Platform &&
            now.Generation == then.Generation && now.Self?.Id == then.Self.Id;

        private CloudAccount(SaveSetStore store, ICloudPlatform platform, AuthState state, byte[] root, Guid game, Guid key, int budget) {
            Store = store; Platform = platform; this.state = state;
            string player = state.Self.Id;
            Filename = "riseon-save-set-" + game.ToString("N") + "-" + key.ToString("N");
            // GameKit lists the saves of the iCloud account, so two Game Center players on one iCloud account need two files.
            if (state.Platform == AuthPlatform.IOS) Filename += "-" + Hex(player);
            writer = new CloudWriter(platform, Filename, player);
            using var identity = new MemoryStream();
            using (var output = new BinaryWriter(identity, new UTF8Encoding(false, true), true)) {
                output.Write("RiseOn.Data.Cloud.v1"); output.Write(state.Platform.ToString()); output.Write(player);
                output.Write((state.Platform == AuthPlatform.IOS ? "gamekit:" : "pgs:") + player);
            }
            Actor = new SetCloudSync.Actor(identity.ToArray(), root, game, key, budget, writer);
            Store.Cloud.ReplaceActor(Actor);
        }
        private static string Hex(string value) {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value)), 0, 8).Replace("-", "").ToLowerInvariant();
        }

        // Takes ownership of the platform, also when it throws.
        internal static async Task<CloudAccount> OpenAsync(SaveSetStore store, ICloudPlatform platform, AuthState state, DataSettings settings, CancellationToken token) {
            byte[] root = null;
            try {
                if (settings?.TryReadSecurity(out var game, out var key, out root, out var budget) != true)
                    throw new CloudFault(DataCloudCode.NotConfigured, "Complete Project Settings > RiseOn > Data first.");
                string player = await Within(platform.PlayerAsync(), PlayerTimeout, token);
                if (!Same(AuthSdk.State, state) || !ReferenceEquals(DataSdk.Active, store)) throw new CloudFault(DataCloudCode.SessionChanged, "The player changed while the cloud was opening.");
                if (player != state.Self.Id) throw new CloudFault(DataCloudCode.SessionChanged, "Auth and the platform report different players.");
                return new CloudAccount(store, platform, state, root, game, key, budget);
            } catch { platform.Dispose(); throw; }
            finally { if (root != null) Array.Clear(root, 0, root.Length); }
        }

        internal async Task<SetCloudSync.Remote> ReadAsync(CancellationToken token) {
            var ticket = Store.Cloud.BeginRead();
            var read = await Within(Platform.ReadAsync(Filename, Player), ReadTimeout, token);
            if (!IsCurrent) throw new CloudFault(DataCloudCode.SessionChanged, "The player changed while the cloud save was read.");
            LastRead = read;
            var kind = SetReadKind.ConfirmedAbsent;
            byte[] data = null; byte[][] branches = null;
            // A read can lag behind a write this device already finished. It says nothing about the current cloud save.
            if (writer.HasReplaced(read)) {
                // Except for a save the player just chose: the platform took it, so the game must not go on with the other one.
                data = ChosenSave();
                kind = data == null ? SetReadKind.Unknown : SetReadKind.Single;
            }
            else if (read.copies.Count > 1) {
                kind = SetReadKind.NativeConflict;
                // A copy without content cannot be chosen, but the conflict it belongs to still has to be resolved.
                branches = read.copies.ConvertAll(copy => copy.bytes.Length == 0 ? new byte[1] : copy.bytes).ToArray();
            } else if (read.copies.Count == 1 && read.copies[0].bytes.Length > 0) { kind = SetReadKind.Single; data = read.copies[0].bytes; }
            SetCloudSync.Remote remote;
            try { remote = await Store.Owner.Wait(Store.Cloud.FinishBranchesAsync(ticket, kind, read.context, data, branches)); }
            catch (Exception error) when (error is InvalidDataException or CryptographicException or NotSupportedException) {
                throw new CloudFault(DataCloudCode.InvalidCloudSave, error.Message);
            }
            return remote ?? throw new CloudFault(DataCloudCode.SessionChanged, "The player changed while the cloud save was read.");
        }

        private byte[] ChosenSave() {
            if (!LocalReceiptBook.HasCloud(Store.Current.Book)) return null;
            var book = SetCloudBook.Read(Store.Current.Book);
            return book.Owner == Actor.Owner && book.PendingLocal != Guid.Empty ? writer.Accepted(book.Attempt) : null;
        }

        // Platform calls cannot be canceled. A late answer is observed and dropped.
        internal static async Task<T> Within<T>(Task<T> work, int milliseconds, CancellationToken token) {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (await Task.WhenAny(work, Task.Delay(milliseconds, stop.Token)) != work) {
                _ = work.ContinueWith(late => late.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                token.ThrowIfCancellationRequested();
                throw new CloudFault(DataCloudCode.Unavailable, "The platform did not answer in time.");
            }
            stop.Cancel();
            return await work;
        }
        public void Dispose() {
            if (disposed) return;
            disposed = true;
            if (Store.Cloud != null && !Actor.Closed) Store.Cloud.ReleaseActor(Actor);
            Actor.Dispose();
            Platform.Dispose();
        }
    }

    // Writes through the platform and remembers what became of each attempt in this run of the game.
    internal sealed class CloudWriter : IConditionalSetProvider, IConditionalSetBranchProvider, ISetAppliedReadback {
        internal const int WriteTimeout = 30000;
        private enum Fate { Running, Accepted, NotWritten, Unknown }
        private readonly ICloudPlatform platform;
        private readonly string filename, player;
        private readonly Dictionary<Guid, (Fate fate, byte[] bytes)> attempts = new();
        private readonly HashSet<string> replaced = new(StringComparer.Ordinal);
        private byte[] written; // The last content the platform took.
        internal CloudWriter(ICloudPlatform platform, string filename, string player) { this.platform = platform; this.filename = filename; this.player = player; }
        // The context stands for the content. Content that was replaced earlier is current again once it is written again, as when the player chooses an older copy.
        internal bool HasReplaced(RemoteRead read) => replaced.Contains(read.context) &&
            !(written != null && read.copies.Count == 1 && read.copies[0].bytes.AsSpan().SequenceEqual(written));
        public Task<SetReply> CompareAndWriteAsync(SetCloudSync.Request request) => WriteAsync(request);
        public Task<SetReply> CompareBranchesAndWriteAsync(SetCloudSync.Request request) => WriteAsync(request);
        private Task<SetReply> WriteAsync(SetCloudSync.Request request) => CloudAccount.Within(SettleAsync(request), WriteTimeout, default);
        private async Task<SetReply> SettleAsync(SetCloudSync.Request request) {
            byte[] bytes = request.Bytes;
            attempts[request.Attempt] = (Fate.Running, null);
            var fate = Fate.Unknown;
            try {
                await platform.WriteAsync(filename, bytes, request.Context, player);
                fate = Fate.Accepted;
                replaced.Add(request.Context);
                written = bytes;
                return SetReply.SdkAccepted;
            } catch (CloudFault fault) when (!fault.dispatched) { fate = Fate.NotWritten; throw; }
            finally { attempts[request.Attempt] = (fate, fate == Fate.Accepted ? bytes : null); }
        }
        // An attempt of an earlier run is not running any more. If it did reach the platform after all, the platform reports a conflict.
        public Task<bool> PermanentlyRejectedAsync(string owner, Guid attempt, SetHead payload) =>
            Task.FromResult(!attempts.TryGetValue(attempt, out var known) || known.fate is Fate.NotWritten or Fate.Unknown);
        public Task<byte[]> ReadAppliedAsync(string owner, Guid attempt, SetHead payload, int byteLimit) =>
            Task.FromResult(Accepted(attempt));
        internal byte[] Accepted(Guid attempt) => attempts.TryGetValue(attempt, out var known) && known.fate == Fate.Accepted ? known.bytes : null;
    }
}