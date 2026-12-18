using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RiseOn.Auth;
using UnityEngine;
using UnityEngine.TestTools;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudProgress { public int Level; }
    internal sealed class MemoryCloud : ICloudPlatform {
        internal readonly List<byte[]> copies = new();
        internal bool missingConfirmed = true, conflict;
        internal int writes, reads;
        internal string identity = "test-icloud";
        internal Func<Task> beforeWrite, afterWrite, beforeRead;
        public string Name => "Memory test";
        public event Action Invalidated;
        public Task<string> IdentityAsync() { return Task.FromResult(identity); }
        public async Task<RemoteRead> ReadAsync(string filename) {
            ++reads; if (beforeRead != null) await beforeRead();
            var result = new RemoteRead { confirmedMissing = copies.Count is 0 && missingConfirmed, nativeConflict = conflict || copies.Count > 1, context = CloudEnvelope.Hash(Encoding.UTF8.GetBytes(string.Join("|", copies.Select(CloudEnvelope.Hash)))) };
            for (var i = 0; i < copies.Count; i++) result.copies.Add(new RemoteCopy { id = i.ToString(), bytes = (byte[])copies[i].Clone() });
            return result;
        }
        public async Task WriteAsync(string filename, byte[] bytes, string expectedContext, string owner, string identity) {
            if (beforeWrite != null) await beforeWrite();
            copies.Clear(); copies.Add((byte[])bytes.Clone()); ++writes; conflict = false;
            if (afterWrite != null) await afterWrite();
        }
        public Task<DataCloudChoice> ChooseAsync(DataCloudConflict value) { throw new InvalidOperationException("Tests provide the conflict chooser."); }
        public void CloseView() { }
        internal void Invalidate() { Invalidated?.Invoke(); }
        public void Dispose() { }
    }
    public sealed class CloudSyncTests {
        private DataKey<CloudProgress> key;
        private CloudBinding<CloudProgress> binding;
        private DataCloudSettings settings;
        private CloudManager manager;
        private MemoryCloud remote;
        private int prompts;
        private DataCloudChoice choice;
        private Func<DataCloudConflict, Task<DataCloudChoice>> choosing;
        [UnitySetUp] public IEnumerator Setup() {
            UnityEngine.Debug.Log("DATACLOUD_TEST " + TestContext.CurrentContext.Test.FullName);
            // EditMode does not execute RuntimeInitializeOnLoadMethod hooks.
            typeof(AuthSdk).GetMethod("Capture", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, null);
            var session = typeof(AuthSdk).GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            if (session.GetValue(null) == null) {
                // Keep the real Auth simulation session while avoiding its PlayMode-only GameObject host in EditMode.
                var adapter = ((Delegate)typeof(AuthSdk).GetField("editorPlatform", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null)).DynamicInvoke();
                var type = typeof(AuthSdk).Assembly.GetType("RiseOn.Auth.AuthSession");
                session.SetValue(null, Activator.CreateInstance(type, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new[] { adapter, (object)0L }, null));
            }
            var connect = AuthSdk.ConnectAsync(); while (!connect.IsCompleted) yield return null;
            Assert.That(connect.Result.Succeeded, Is.True); Assert.That(AuthSdk.State.Status, Is.EqualTo(AuthStatus.SignedIn));
            key = new DataKey<CloudProgress>(Guid.NewGuid(), "CloudTest", 1); DataCatalog.RegisterGenerated(key);
            var boot = DataSdk.Boot.ExecuteAsync(null, default); while (!boot.IsCompleted) yield return null;
            Assert.That(boot.Result.AllowsDependents, Is.True);
            settings = ScriptableObject.CreateInstance<DataCloudSettings>();
            binding = new CloudBinding<CloudProgress>(key, 3000000); remote = new MemoryCloud(); prompts = 0; choice = DataCloudChoice.Defer; choosing = null;
            manager = NewManager();
        }
        private CloudManager NewManager() { var value = new CloudManager(new[] { binding }, remote, settings, async (conflict, token) => { ++prompts; return choosing != null ? await choosing(conflict) : choice; }); value.Start(); return value; }
        [UnityTearDown] public IEnumerator Teardown() {
            manager?.Dispose(); var flush = DataSdk.FlushAsync(); while (!flush.IsCompleted) yield return null; UnityEngine.Object.DestroyImmediate(settings);
        }
        private Task<DataResult<DataCommit>> Save(int level) { return DataSdk.SaveAsync(key, new CloudProgress { Level = level }, DataSdk.Load(key).Version); }
        private byte[] Cloud(int level, string parent = null, string commit = null, string owner = null) {
            var payload = DataSdk.EncodeSnapshot(key, new CloudProgress { Level = level }).Value;
            return new CloudEnvelope { slot = key.Id, schema = 1, owner = owner ?? Owner(), commit = commit ?? Guid.NewGuid().ToString("N"), parent = parent, payload = payload, digest = CloudEnvelope.Hash(payload), device = "Other device", savedUtc = DateTime.UtcNow }.Encode();
        }
        private static string Owner() { return AuthSdk.State.Platform + ":" + AuthSdk.State.Self.Id; }
        private static void LoseAuth() {
            var type = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name is "RiseOn.Auth.Editor").GetType("RiseOn.Auth.Editor.AuthSimulation");
            var platform = type.GetProperty("Current", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
            platform.GetType().GetMethod("Lose", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(platform, null);
        }
        private static void SwitchAuth() {
            var type = AppDomain.CurrentDomain.GetAssemblies().Single(value => value.GetName().Name is "RiseOn.Auth.Editor").GetType("RiseOn.Auth.Editor.AuthSimulation");
            var platform = type.GetProperty("Current", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
            platform.GetType().GetMethod("Switch", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(platform, null);
        }
        private async Task<DataCloudResult> Sync(CancellationToken token = default) { return (await manager.SyncAsync(token)).Keys.Single(); }
        private CommittedSnapshot Snapshot() { return DataSdk.ReadCommittedBytes(key, DataSdk.Load(key).Version); }
        [Test] public async Task MissingRestoresCloudWithoutPromptOrEcho() {
            remote.copies.Add(Cloud(7)); var result = await Sync(); Assert.That(result.Succeeded, Is.True); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(7)); Assert.That(prompts, Is.Zero); Assert.That(remote.writes, Is.Zero);
            manager.Tick(); Assert.That(remote.writes, Is.Zero); Assert.That(manager.State.Single().Dirty, Is.False);
        }
        [Test] public async Task LocalOnlyConnectWaitsForSafeSyncBeforeUpload() {
            LoseAuth(); await Save(1); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.NotAuthenticated)); Assert.That(remote.writes, Is.Zero);
            Assert.That((await AuthSdk.ConnectAsync()).Succeeded, Is.True); manager.Tick(); Assert.That(remote.writes, Is.Zero); Assert.That(manager.State.Single().NeedsSafeSync, Is.True);
            Assert.That((await Sync()).Succeeded, Is.True); Assert.That(remote.writes, Is.EqualTo(1));
        }
        [Test] public async Task SignedInCommitBeforeFirstSyncCannotUploadToAnotherAccount() {
            await Save(1); await DataSdk.FlushAsync(); var owner = CloudBook.Read(Snapshot()).owner; Assert.That(owner, Is.EqualTo(Owner()));
            SwitchAuth(); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch)); Assert.That(remote.writes, Is.Zero); Assert.That(CloudBook.Read(Snapshot()).owner, Is.EqualTo(owner));
            LoseAuth(); await AuthSdk.ConnectAsync();
        }
        [TestCase(false, false)] [TestCase(true, false)] [TestCase(false, true)] [TestCase(true, true)]
        public async Task FirstCommitAfterEmptyReconcileCannotCrossICloudIdentity(bool restart, bool offline) {
            Assert.That((await Sync()).Succeeded, Is.True);
            Assert.That(DataSdk.Load(key).Code, Is.EqualTo(DataCode.Missing));
            Assert.That(CloudBook.Read(Snapshot()).identity, Is.EqualTo(remote.identity));
            // Network and LocalOnly commits retain the reconciled identity.
            if (offline) remote.beforeRead = () => throw new CloudFault(DataCloudCode.Offline, "offline"); else LoseAuth();
            await Save(1); await DataSdk.FlushAsync();
            if (offline) Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.Offline));
            Assert.That(CloudBook.Read(Snapshot()).identity, Is.EqualTo(remote.identity));
            if (restart) {
                manager.Dispose(); Assert.That((await DataSdk.Boot.ExecuteAsync(null, default)).AllowsDependents, Is.True); manager = NewManager();
            }
            await AuthSdk.ConnectAsync(); remote.beforeRead = null; remote.identity = "another-icloud"; remote.Invalidate();
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch));
            Assert.That(remote.writes, Is.Zero); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(1));
            remote.identity = "test-icloud"; remote.Invalidate(); Assert.That((await Sync()).Succeeded, Is.True);
        }
        [Test] public async Task EmptyBindingSurvivesRestartBeforeFirstCommit() {
            Assert.That((await Sync()).Succeeded, Is.True); await DataSdk.FlushAsync(); manager.Dispose();
            Assert.That((await DataSdk.Boot.ExecuteAsync(null, default)).AllowsDependents, Is.True); manager = NewManager();
            await Save(1); await DataSdk.FlushAsync(); remote.identity = "another-icloud"; remote.Invalidate();
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch)); Assert.That(remote.writes, Is.Zero);
        }
        [Test] public async Task EmptySlotCanRebindBeforeAnyLocalPayloadExists() {
            await Sync(); remote.identity = "another-icloud"; remote.Invalidate();
            Assert.That((await Sync()).Succeeded, Is.True); Assert.That(CloudBook.Read(Snapshot()).identity, Is.EqualTo(remote.identity));
            await Save(1); Assert.That((await Sync()).Succeeded, Is.True);
        }
        [Test] public async Task IdentityInvalidationClosesWaitingCustomViewAndReleasesKey() {
            await Save(1); remote.copies.Add(Cloud(2)); var entered = new TaskCompletionSource<bool>(); var closed = false;
            manager.Dispose(); manager = new CloudManager(new[] { binding }, remote, settings, (view, token) => {
                var waiter = new TaskCompletionSource<DataCloudChoice>(); token.Register(() => { closed = true; waiter.TrySetResult(DataCloudChoice.Defer); }); entered.SetResult(true); return waiter.Task;
            }); manager.Start();
            var operation = Sync(); await entered.Task; remote.identity = "another-icloud"; remote.Invalidate();
            Assert.That(await Task.WhenAny(operation, Task.Delay(2000)), Is.SameAs(operation));
            Assert.That((await operation).Code, Is.EqualTo(DataCloudCode.StaleContext)); Assert.That(closed, Is.True);
            Assert.That((await Sync()).Code, Is.Not.EqualTo(DataCloudCode.Busy)); Assert.That(remote.writes, Is.Zero);
        }
        [TestCase(false)] [TestCase(true)] public async Task NativeInvalidationFaultReleasesPendingReadOrWrite(bool dispatched) {
            await Save(1); var entered = new TaskCompletionSource<bool>(); var waiter = new TaskCompletionSource<bool>();
            if (dispatched) remote.afterWrite = () => { entered.SetResult(true); return waiter.Task; };
            else remote.beforeRead = () => { entered.SetResult(true); return waiter.Task; };
            var operation = Sync(); await entered.Task; remote.Invalidate();
            waiter.SetException(NativeWire.Fault(dispatched ? "UnknownOutcome" : "StaleContext", "RiseOn.Data.Cloud", "1", "iCloud identity changed.", dispatched));
            Assert.That(await Task.WhenAny(operation, Task.Delay(2000)), Is.SameAs(operation));
            Assert.That((await operation).Code, Is.EqualTo(dispatched ? DataCloudCode.UnknownOutcome : DataCloudCode.StaleContext));
            Assert.That(CloudBook.Read(Snapshot()).receiptCheckpoint, Is.Null);
            remote.afterWrite = remote.beforeRead = null; Assert.That((await Sync()).Succeeded, Is.True);
        }
        [Test] public async Task AuthLossAfterDispatchCannotAcknowledgeOldSession() {
            await Save(1); remote.afterWrite = () => { LoseAuth(); return Task.CompletedTask; };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome)); Assert.That(CloudBook.Read(Snapshot()).receiptCheckpoint, Is.Null); Assert.That(manager.State.Single().Dirty, Is.True);
        }
        [Test] public async Task NormalizedImportedBytesDoNotEchoOnAnotherSync() {
            var envelope = CloudEnvelope.Decode(Cloud(7), key.Id); envelope.payload = Encoding.UTF8.GetBytes(" { \"Level\" : 7 } "); envelope.digest = CloudEnvelope.Hash(envelope.payload); remote.copies.Add(envelope.Encode());
            Assert.That((await Sync()).Succeeded, Is.True); Assert.That(Snapshot().Digest, Is.Not.EqualTo(envelope.digest));
            Assert.That((await Sync()).Succeeded, Is.True); Assert.That(remote.writes, Is.Zero); Assert.That(prompts, Is.Zero);
        }
        [Test] public async Task OfflineSameSessionReconnectPushesWithoutImportOrPrompt() {
            await Save(1); await Sync(); remote.beforeRead = () => throw new CloudFault(DataCloudCode.Offline, "offline"); await Save(2); manager.Tick();
            for (var i = 0; i < 1000 && manager.State.Single().Result.Code is not DataCloudCode.Offline; i++) await Task.Delay(1);
            Assert.That(manager.State.Single().NeedsSafeSync, Is.False); Assert.That(manager.State.Single().Dirty, Is.True);
            remote.beforeRead = null; manager.Reconnect(); manager.Tick();
            for (var i = 0; i < 1000 && manager.State.Single().Dirty; i++) await Task.Delay(1);
            Assert.That(manager.State.Single().Dirty, Is.False); Assert.That(remote.writes, Is.EqualTo(2)); Assert.That(prompts, Is.Zero);
        }
        // Replay native probe evidence, not player save IO.
#pragma warning disable RODA001
        [TestCase(100)] [TestCase(101)] [TestCase(102)] [TestCase(103)] [TestCase(104)]
        [TestCase(105)] [TestCase(106)] [TestCase(107)] [TestCase(108)]
        public async Task NativeAppleNetworkWirePreservesReconciliationOnReconnect(int operation) {
            var path = Environment.GetEnvironmentVariable("RISEON_CLOUD_APPLE_WIRE");
            if (string.IsNullOrEmpty(path)) Assert.Ignore("Run tools/apple_cloud_probe.py and set RISEON_CLOUD_APPLE_WIRE to its native-wire.json.");
            var wire = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(path))["responses"][operation.ToString()]["error"];
            var fault = NativeWire.Fault((string)wire["code"], (string)wire["domain"], (string)wire["vendor"], (string)wire["message"], (bool)wire["dispatched"]);
            await Save(1); await Sync(); remote.beforeRead = () => throw fault; await Save(2); manager.Tick();
            for (var i = 0; i < 1000 && manager.State.Single().Result.Code is not DataCloudCode.Offline; i++) await Task.Delay(1);
            var result = manager.State.Single();
            Assert.That(result.NeedsSafeSync, Is.False); Assert.That(result.Dirty, Is.True);
            Assert.That(result.Result.VendorDomain, Is.EqualTo((string)wire["domain"])); Assert.That(result.Result.VendorCode, Is.EqualTo((string)wire["vendor"]));
            remote.beforeRead = null; manager.Reconnect(); manager.Tick();
            for (var i = 0; i < 1000 && manager.State.Single().Dirty; i++) await Task.Delay(1);
            Assert.That(manager.State.Single().Dirty, Is.False); Assert.That(remote.writes, Is.EqualTo(2)); Assert.That(prompts, Is.Zero);
        }
#pragma warning restore RODA001
        [Test] public async Task NilICloudIdentityNeverDispatches() {
            await Save(1); remote.identity = null; Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext)); Assert.That(remote.writes, Is.Zero); Assert.That(manager.State.Single().Dirty, Is.True);
        }
        [Test] public async Task ConfirmedMissingUploadsWholeCommittedSnapshot() {
            await Save(3); var result = await Sync(); Assert.That(result.Code, Is.EqualTo(DataCloudCode.AcceptedBySdk)); Assert.That(remote.writes, Is.EqualTo(1)); Assert.That(manager.State.Single().Dirty, Is.False); Assert.That(CloudEnvelope.Decode(remote.copies.Single(), key.Id).payload, Is.EqualTo(Snapshot().Bytes));
        }
        [Test] public async Task CacheMissNeverCreatesRemote() {
            await Save(3); remote.missingConfirmed = false; Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.Unavailable)); Assert.That(remote.writes, Is.Zero); Assert.That(manager.State.Single().Dirty, Is.True);
        }
        [Test] public async Task DeferSuppressesAutomaticWorkButExplicitSyncRetriesWithoutRestart() {
            await Save(1); remote.copies.Add(Cloud(2)); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.ConflictPending));
            choice = DataCloudChoice.KeepLocal; await Save(4); manager.Reconnect(); manager.Tick(); await manager.LifecycleAsync();
            Assert.That(prompts, Is.EqualTo(1)); Assert.That(remote.writes, Is.Zero); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(4));
            Assert.That((await Sync()).Succeeded, Is.True); Assert.That(prompts, Is.EqualTo(2)); Assert.That(remote.writes, Is.EqualTo(1));
            Assert.That(manager.State.Single().ConflictPending, Is.False);
        }
        [Test] public async Task ExplicitRetryAfterDeferRefetchesNewCloudCopy() {
            await Save(1); remote.copies.Add(Cloud(2)); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.ConflictPending));
            remote.copies.Clear(); remote.copies.Add(Cloud(9)); choice = DataCloudChoice.UseCloud(0);
            Assert.That((await Sync()).Succeeded, Is.True); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(9));
            Assert.That(prompts, Is.EqualTo(2)); Assert.That(remote.writes, Is.Zero);
        }
        [Test] public async Task ConcurrentExplicitRetryAfterDeferIsBusyAndHasOnlyOneChooser() {
            await Save(1); remote.copies.Add(Cloud(2)); await Sync();
            var entered = new TaskCompletionSource<bool>(); var waiter = new TaskCompletionSource<DataCloudChoice>();
            choosing = value => { entered.SetResult(true); return waiter.Task; };
            var retry = Sync(); await entered.Task;
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.Busy));
            manager.Reconnect(); manager.Tick(); await manager.LifecycleAsync();
            Assert.That(prompts, Is.EqualTo(2)); Assert.That(remote.writes, Is.Zero);
            waiter.SetResult(DataCloudChoice.KeepLocal); Assert.That((await retry).Succeeded, Is.True); Assert.That(remote.writes, Is.EqualTo(1));
        }
        [Test] public async Task CanceledExplicitRetryRetainsDeferredAutomaticSuppression() {
            await Save(1); remote.copies.Add(Cloud(2)); await Sync();
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            Assert.That((await Sync(canceled.Token)).Succeeded, Is.False);
            manager.Reconnect(); manager.Tick(); await manager.LifecycleAsync();
            Assert.That(prompts, Is.EqualTo(1)); Assert.That(remote.writes, Is.Zero); Assert.That(manager.State.Single().ConflictPending, Is.True);
            choice = DataCloudChoice.KeepLocal; Assert.That((await Sync()).Succeeded, Is.True);
        }
        [Test] public async Task StaleRemoteOnExplicitRetryKeepsDeferredDataIsolated() {
            await Save(1); remote.copies.Add(Cloud(2)); await Sync();
            choosing = value => { remote.copies.Add(Cloud(3)); return Task.FromResult(DataCloudChoice.KeepLocal); };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext));
            Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(1)); Assert.That(remote.writes, Is.Zero);
            Assert.That(manager.State.Single().ConflictPending, Is.True);
        }
        [Test] public async Task KeepLocalPreservesSelectedBytesAndDiscardsAllBranchesExplicitly() {
            await Save(4); remote.copies.Add(Cloud(2)); remote.copies.Add(Cloud(3)); choice = DataCloudChoice.KeepLocal;
            Assert.That((await Sync()).Succeeded, Is.True); var envelope = CloudEnvelope.Decode(remote.copies.Single(), key.Id); Assert.That(envelope.discarded.Length, Is.EqualTo(2)); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(4));
        }
        [Test] public async Task EveryCloudCandidateIsVisibleAndSelectable() {
            await Save(1); remote.copies.Add(Cloud(5)); remote.copies.Add(Cloud(9));
            choosing = value => { Assert.That(value.Cloud.Count, Is.EqualTo(2)); Assert.That(value.Local.DeviceName, Is.Not.Empty); return Task.FromResult(DataCloudChoice.UseCloud(1)); };
            Assert.That((await Sync()).Succeeded, Is.True); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(9)); Assert.That(remote.writes, Is.EqualTo(1));
        }
        [Test] public async Task InvalidCandidateRemainsVisibleAndCannotBeImported() {
            await Save(1); remote.copies.Add(Encoding.UTF8.GetBytes("corrupt"));
            choosing = value => { Assert.That(value.Cloud.Count, Is.EqualTo(1)); Assert.That(value.Cloud[0].Available, Is.False); Assert.That(value.Cloud[0].Issue, Is.Not.Empty); return Task.FromResult(DataCloudChoice.UseCloud(0)); };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.InvalidCandidate)); Assert.That(remote.writes, Is.Zero); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(1));
        }
        [Test] public async Task ViewFailureSuppressesAutomaticWorkAndExplicitRetryCanRecover() {
            await Save(1); remote.copies.Add(Cloud(2)); choosing = value => throw new InvalidOperationException("broken view");
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.ViewError));
            manager.Reconnect(); manager.Tick(); await manager.LifecycleAsync(); Assert.That(prompts, Is.EqualTo(1)); Assert.That(remote.writes, Is.Zero);
            choosing = null; choice = DataCloudChoice.KeepLocal; Assert.That((await Sync()).Succeeded, Is.True); Assert.That(prompts, Is.EqualTo(2));
        }
        [Test] public async Task NativeViewFailureSuppressesAutomaticWorkAndExplicitRetryCanRecover() {
            await Save(1); remote.copies.Add(Cloud(2)); choosing = value => throw new CloudFault(DataCloudCode.ViewError, "Native dialog unavailable.");
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.ViewError));
            manager.Reconnect(); manager.Tick(); await manager.LifecycleAsync(); Assert.That(prompts, Is.EqualTo(1)); Assert.That(remote.writes, Is.Zero);
            choosing = null; choice = DataCloudChoice.KeepLocal; Assert.That((await Sync()).Succeeded, Is.True); Assert.That(prompts, Is.EqualTo(2));
        }
        [Test] public async Task SaveDuringChoiceRejectsStaleImport() {
            await Save(1); remote.copies.Add(Cloud(2)); choosing = async value => { await Save(3); return DataCloudChoice.UseCloud(0); };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.StaleLocal)); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(3)); Assert.That(remote.writes, Is.Zero);
        }
        [Test] public async Task RemoteChangeDuringChoiceRequiresRefetch() {
            await Save(1); remote.copies.Add(Cloud(2)); choosing = value => { remote.copies.Add(Cloud(3)); return Task.FromResult(DataCloudChoice.KeepLocal); };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext)); Assert.That(remote.writes, Is.Zero);
        }
        [Test] public async Task OwnerMismatchCannotBeOverriddenByView() {
            await Save(1); await Sync();
            var local = Snapshot(); var book = CloudBook.Read(local); book.owner = "Android:other-owner";
            Assert.That((await DataSdk.UpdateMetadataAsync(key, CloudBook.Namespace, book.Encode(), local.GetMetadata(CloudBook.Namespace).Version)).IsSuccess, Is.True);
            choice = DataCloudChoice.KeepLocal; Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch)); Assert.That(prompts, Is.Zero); Assert.That(remote.writes, Is.EqualTo(1));
        }
        [Test] public async Task RemoteEnvelopeWithDifferentOwnerIsBlocked() {
            remote.copies.Add(Cloud(2, owner: "Android:other-owner")); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch)); Assert.That(prompts, Is.Zero); Assert.That(DataSdk.Load(key).Code, Is.EqualTo(DataCode.Missing));
        }
        [Test] public async Task ICloudIdentitySwitchPreservesLocalAndBlocksUpload() {
            await Save(1); await Sync(); remote.identity = "another-icloud"; remote.Invalidate(); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch)); Assert.That(remote.writes, Is.EqualTo(1));
        }
        [Test] public async Task PendingIsDurableBeforeNativeDispatch() {
            await Save(1); remote.beforeWrite = () => { var book = CloudBook.Read(Snapshot()); Assert.That(book.pendingCommit, Is.Not.Empty); Assert.That(book.pendingCheckpoint, Is.EqualTo(Snapshot().Checkpoint.ToString("N"))); Assert.That(book.owner, Is.EqualTo(Owner())); return Task.CompletedTask; };
            Assert.That((await Sync()).Succeeded, Is.True);
        }
        [Test] public async Task LostAckRecoversByCommitWithoutBlindRetry() {
            await Save(1); remote.afterWrite = () => throw new CloudFault(DataCloudCode.UnknownOutcome, "lost ACK", dispatched: true);
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome)); Assert.That(CloudBook.Read(Snapshot()).pendingCommit, Is.Not.Empty);
            remote.afterWrite = null; Assert.That((await Sync()).Succeeded, Is.True); Assert.That(remote.writes, Is.EqualTo(1)); Assert.That(manager.State.Single().Dirty, Is.False);
        }
        [Test] public async Task NewerCommitDuringWriteStaysDirtyAfterReceipt() {
            await Save(1); remote.afterWrite = async () => { remote.afterWrite = null; await Save(2); };
            Assert.That((await Sync()).Succeeded, Is.True); Assert.That(manager.State.Single().Dirty, Is.True); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(2));
            await Sync(); Assert.That(remote.writes, Is.EqualTo(2)); Assert.That(manager.State.Single().Dirty, Is.False);
        }
        [Test] public async Task IdentityInvalidationAfterDispatchCannotAckOldGeneration() {
            await Save(1); remote.afterWrite = () => { remote.Invalidate(); return Task.CompletedTask; };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome)); Assert.That(manager.State.Single().Dirty, Is.True); Assert.That(CloudBook.Read(Snapshot()).receiptCheckpoint, Is.Null);
        }
        [Test] public async Task CancellationAfterDispatchRetainsPendingAndUnknownOutcome() {
            await Save(1); using var canceled = new CancellationTokenSource(); remote.afterWrite = () => { canceled.Cancel(); return Task.CompletedTask; };
            Assert.That((await Sync(canceled.Token)).Code, Is.EqualTo(DataCloudCode.UnknownOutcome)); Assert.That(CloudBook.Read(Snapshot()).pendingCommit, Is.Not.Empty);
        }
        [Test] public async Task ReceiptFailureReportsRemoteAcceptanceSeparately() {
            await Save(1); remote.afterWrite = async () => { var local = Snapshot(); await DataSdk.UpdateMetadataAsync(key, CloudBook.Namespace, Encoding.UTF8.GetBytes("broken bookkeeping"), local.GetMetadata(CloudBook.Namespace).Version); };
            var result = await Sync(); Assert.That(result.Code, Is.EqualTo(DataCloudCode.ReceiptFailed)); Assert.That(result.RemoteAccepted, Is.True); Assert.That(result.Succeeded, Is.False);
            Assert.That(manager.State.Single().Result.Code, Is.EqualTo(DataCloudCode.ReceiptFailed)); Assert.That(manager.State.Single().Result.RemoteAccepted, Is.True);
        }
        [Test] public async Task DebounceBurstSendsLatestCommittedCopyOnce() {
            await Save(1); await Sync(); settings.debounceSeconds = 100; settings.maximumWaitSeconds = 100;
            await Save(2); await Save(3); await Save(4); manager.Tick(); Assert.That(remote.writes, Is.EqualTo(1));
            settings.debounceSeconds = 0; settings.maximumWaitSeconds = 0; manager.Tick(); for (var i = 0; i < 1000 && manager.State.Single().Dirty; i++) await Task.Delay(1);
            Assert.That(remote.writes, Is.EqualTo(2)); var payload = CloudEnvelope.Decode(remote.copies.Single(), key.Id); Assert.That(DataSdk.DecodeSnapshot(key, payload.schema, payload.payload).Value.Level, Is.EqualTo(4));
        }
        [Test] public async Task BackgroundPreflightDoesNotImportOrPrompt() {
            await Save(1); await Sync(); var baseline = CloudBook.Read(Snapshot()).baseline;
            remote.copies.Clear(); remote.copies.Add(Cloud(8, parent: baseline)); await Save(2); manager.Tick(); await Task.Yield();
            for (var i = 0; i < 1000 && !manager.State.Single().NeedsSafeSync; i++) await Task.Delay(1);
            Assert.That(manager.State.Single().NeedsSafeSync, Is.True); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(2)); Assert.That(prompts, Is.Zero); Assert.That(remote.writes, Is.EqualTo(1));
        }
        [Test] public async Task SingleRemoteDescendantRestoresUnchangedLocalWithoutPrompt() {
            await Save(1); await Sync(); var baseline = CloudBook.Read(Snapshot()).baseline;
            remote.copies.Clear(); remote.copies.Add(Cloud(8, parent: baseline)); Assert.That((await Sync()).Succeeded, Is.True); Assert.That(DataSdk.Load(key).Value.Level, Is.EqualTo(8)); Assert.That(prompts, Is.Zero); Assert.That(remote.writes, Is.EqualTo(1));
        }
        [Test] public async Task RestartReconstructsDirtyFromCheckpointAndReceipt() {
            await Save(1); await Sync(); await Save(2); await DataSdk.FlushAsync(); manager.Dispose();
            var boot = await DataSdk.Boot.ExecuteAsync(null, default); Assert.That(boot.AllowsDependents, Is.True);
            manager = NewManager(); Assert.That(manager.State.Single().Dirty, Is.True); await Sync(); Assert.That(manager.State.Single().Dirty, Is.False);
        }
        [Test] public async Task ConcurrentSyncIsBusyForTheSameKey() {
            await Save(1); var gate = new TaskCompletionSource<bool>(); remote.beforeRead = () => gate.Task;
            var first = Sync(); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.Busy)); gate.SetResult(true); Assert.That((await first).Succeeded, Is.True);
        }
        [Test] public async Task ObserverReplaysAndDisposalStopsDelivery() {
            var seen = new List<DataCloudChange>(); var observer = manager.Observe(seen.Add); Assert.That(seen.Count, Is.EqualTo(1)); await Save(1); Assert.That(seen.Count, Is.EqualTo(2)); observer.Dispose(); await Save(2); Assert.That(seen.Count, Is.EqualTo(2)); Assert.That(seen.Select(value => value.Version).Distinct().Count(), Is.EqualTo(2));
        }
        [Test] public async Task WholeEnvelopeBudgetRejectsBeforeDispatch() {
            manager.Dispose(); binding = new CloudBinding<CloudProgress>(key, 20); manager = NewManager(); await Save(1); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.TooLarge)); Assert.That(remote.writes, Is.Zero); Assert.That(CloudBook.Read(Snapshot()).pendingCommit, Is.Null);
        }
        [Test] public void MetadataSerializationKeepsOpaqueIdentityLocal() {
            var book = new CloudBook { owner = Owner(), identity = "local-only-opaque", pendingCommit = "pending" }; var text = Encoding.UTF8.GetString(book.Encode()); Assert.That(text, Does.Contain("local-only-opaque"));
            var cloud = Encoding.UTF8.GetString(Cloud(1)); Assert.That(cloud, Does.Not.Contain("local-only-opaque")); Assert.That(cloud, Does.Not.Contain("Library"));
        }
    }
}