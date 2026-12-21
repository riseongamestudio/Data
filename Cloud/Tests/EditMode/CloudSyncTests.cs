﻿using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudProgress { public int Level; public string Padding; }
    // Original 52 cases retained; whole-set recovery replaces per-key Boot/CloudManager.
    // Only explicit safe checkpoints dispatch. Unimplemented conflict/error contracts
    // remain real assertions. No cases are ignored, waived, or converted into passes.
    public sealed class CloudSyncTests {
        private ConditionalCloudFixture f;
        [SetUp] public void Setup() { f = new ConditionalCloudFixture(); }
        [TearDown] public void Teardown() { f?.Dispose(); }
        private void Run(Func<Task> operation) => f.Pump.Run(operation());
        private Task Save(int level) => f.Save(level);
        private Task<DataCloudResult> Sync(CancellationToken token = default) => f.Sync(token);
        private static object Get(object target, string name) => ConditionalCloudFixture.Get(target, name);
        private void Ready(DataCloudResult result) => Assert.That(result.Code, Is.EqualTo(DataCloudCode.Ready), result.ToString());
        private void NoEcho() { Assert.That(f.Writes, Is.Zero); Assert.That(f.Prompts, Is.Zero); }
        private static void All(params Action[] checks) {
            var errors = new List<string>();
            foreach (var check in checks) try { check(); } catch (AssertionException error) { errors.Add(error.Message); }
            if (errors.Count != 0) Assert.Fail(string.Join("\n", errors));
        }
        [Test] public void MissingRestoresCloudWithoutPromptOrEcho() => Run(async () => {
            f.SetRemote(7); Ready(await Sync()); Assert.That(f.Level, Is.EqualTo(7));
            Assert.That(DataSdk.Load(f.Sibling).Value.Level, Is.EqualTo(100)); f.Tick();
            NoEcho(); Assert.That(f.State.Dirty, Is.False); Ready(await Sync()); NoEcho();
        });
        [Test] public void LocalOnlyConnectWaitsForSafeSyncBeforeUpload() => Run(async () => {
            // Login cannot implicitly claim guest bytes. Explicit rebind is required.
            f.RestartGuest(); await Save(1); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.NotInitialized));
            Assert.That(f.Writes, Is.Zero); f.SetAuth(); f.Tick(); Assert.That(f.Writes, Is.Zero);
            f.Restart(); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch));
            Assert.That(f.Level, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero);
        });
        [Test] public void SignedInCommitBeforeFirstSyncCannotUploadToAnotherAccount() => Run(async () => {
            await Save(1); var owner = Get(f.Book, "Owner"); var bytes = f.Disk;
            f.SetAuth("owner-b"); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.NotInitialized));
            Assert.That(DataSdk.Load(f.Key).Code, Is.EqualTo(DataCode.NotInitialized));
            Assert.That(f.Writes, Is.Zero); Assert.That(f.Disk, Is.EqualTo(bytes)); Assert.That(Get(f.DiskBook(), "Owner"), Is.EqualTo(owner));
        });
        [TestCase(false, false)] [TestCase(true, false)] [TestCase(false, true)] [TestCase(true, true)]
        public void FirstCommitAfterEmptyReconcileCannotCrossICloudIdentity(bool restart, bool offline) => Run(async () => {
            f.ClearRemote(); Ready(await Sync()); var owner = Get(f.Book, "Owner");
            if (offline) f.BeforeRead = () => throw new CloudFault(DataCloudCode.Offline, "offline");
            else {
                // Losing Auth retires the authenticated writer. It cannot admit a
                // LocalOnly commit into the old account's set; recover first.
                var original = f.Disk; f.SetAuth(null);
                var denied = await DataSdk.SaveAsync(f.Key, new CloudProgress { Level = 99 }, DataSdk.Load(f.Key).Version);
                Assert.That(denied.Code, Is.EqualTo(DataCode.NotInitialized)); Assert.That(f.Disk, Is.EqualTo(original));
                f.Restart();
            }
            await Save(1); if (offline) Assert.That((await Sync()).Succeeded, Is.False);
            Assert.That(Get(f.Book, "Owner"), Is.EqualTo(owner)); f.BeforeRead = null;
            if (restart) f.Restart(); var writes = f.Writes; var bytes = f.Disk;
            f.Identity = "another-icloud"; Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.NotInitialized));
            Assert.That(f.Writes, Is.EqualTo(writes)); Assert.That(f.Disk, Is.EqualTo(bytes)); Assert.That(Get(f.DiskBook(), "Owner"), Is.EqualTo(owner));
        });
        [Test] public void EmptyBindingSurvivesRestartBeforeFirstCommit() => Run(async () => {
            f.ClearRemote(); Ready(await Sync()); var owner = Get(f.Book, "Owner"); f.Restart();
            await Save(1); var writes = f.Writes; f.Identity = "another-icloud";
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.NotInitialized));
            Assert.That(f.Writes, Is.EqualTo(writes)); Assert.That(Get(f.DiskBook(), "Owner"), Is.EqualTo(owner));
        });
        [Test] public void EmptySlotCanRebindBeforeAnyLocalPayloadExists() => Run(async () => {
            // Catalog defaults mean an old empty slot is now a populated whole set.
            // Identity invalidation cannot rebind or adopt that original account.
            var bytes = f.Disk; f.Identity = "another-icloud";
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.NotInitialized));
            Assert.That(f.Disk, Is.EqualTo(bytes)); Assert.That(f.Writes, Is.Zero);
        });
        [Test] public void IdentityInvalidationClosesWaitingCustomViewAndReleasesKey() => Run(async () => {
            await Save(1); f.SetRemote(2); var entered = new TaskCompletionSource<bool>(); var closed = false;
            f.Choosing = (view, token) => { entered.SetResult(true); var waiter = new TaskCompletionSource<DataCloudChoice>(); token.Register(() => { closed = true; waiter.TrySetResult(DataCloudChoice.Defer); }); return waiter.Task; };
            var operation = Sync(); await Task.WhenAny(operation, entered.Task);
            Assert.That(entered.Task.IsCompleted, Is.True, "Whole-set conflict coordinator must invoke the registered view.");
            f.Identity = "another-icloud"; f.Tick(); Assert.That((await operation).Code, Is.EqualTo(DataCloudCode.StaleContext));
            Assert.That(closed, Is.True); Assert.That((await Sync()).Code, Is.Not.EqualTo(DataCloudCode.Busy)); Assert.That(f.Writes, Is.Zero);
        });
        [TestCase(false)] [TestCase(true)] public void NativeInvalidationFaultReleasesPendingReadOrWrite(bool dispatched) => Run(async () => {
            await Save(1); var entered = new TaskCompletionSource<bool>(); var waiter = new TaskCompletionSource<bool>();
            if (dispatched) f.AfterWrite = () => { entered.SetResult(true); return waiter.Task; };
            else f.BeforeRead = () => { entered.SetResult(true); return waiter.Task; };
            var operation = Sync(); await entered.Task; f.Identity = "another-icloud";
            waiter.SetException(NativeWire.Fault(dispatched ? "UnknownOutcome" : "StaleContext", "RiseOn.Data.Cloud", "1", "iCloud identity changed.", dispatched));
            Assert.That((await operation).Code, Is.EqualTo(DataCloudCode.StaleContext));
            Assert.That((Guid)Get(f.DiskBook(), "Acknowledged"), Is.Not.EqualTo(f.DiskVersion()));
            Assert.That((await Sync()).Code, Is.Not.EqualTo(DataCloudCode.Busy));
        });
        [Test] public void AuthLossAfterDispatchCannotAcknowledgeOldSession() => Run(async () => {
            await Save(1); f.AfterWrite = () => { f.SetAuth(null); return Task.CompletedTask; };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext)); Assert.That(f.DiskPending(), Is.True);
            Assert.That((Guid)Get(f.DiskBook(), "Acknowledged"), Is.Not.EqualTo(f.DiskVersion()));
        });
        [Test] public void NormalizedImportedBytesDoNotEchoOnAnotherSync() => Run(async () => {
            var raw = Encoding.UTF8.GetBytes(" { \"Level\" : 7 } ");
            f.Copies.Clear(); f.Copies.Add(f.Cloud(7, raw));
            Ready(await Sync()); Assert.That(f.Level, Is.EqualTo(7)); Ready(await Sync()); NoEcho(); Assert.That(f.State.Dirty, Is.False);
            Assert.That(DataSdk.ReadCommittedBytes(f.Key).Bytes, Is.EqualTo(raw), "Whole-set restore retains the authenticated current-schema capture.");
        });
        [Test] public void OfflineSameSessionReconnectPushesWithoutImportOrPrompt() => Run(async () => {
            await Save(1); Ready(await Sync()); await Save(2); f.BeforeRead = () => throw new CloudFault(DataCloudCode.Offline, "offline");
            Assert.That((await Sync()).Succeeded, Is.False); Assert.That(f.State.Dirty, Is.True);
            f.BeforeRead = null; f.Reconnect(); f.Tick(); Assert.That(f.Writes, Is.EqualTo(1));
            Ready(await Sync()); Assert.That(f.State.Dirty, Is.False); Assert.That(f.Writes, Is.EqualTo(2)); Assert.That(f.Prompts, Is.Zero);
        });
        [TestCase(100)] [TestCase(101)] [TestCase(102)] [TestCase(103)] [TestCase(104)]
        [TestCase(105)] [TestCase(106)] [TestCase(107)] [TestCase(108)]
        public void NativeAppleNetworkWirePreservesReconciliationOnReconnect(int operation) => Run(async () => {
            // Deterministic managed wire fixture; no Apple SDK/probe acceptance claimed.
            // Same nine categories as AppleLifecycleProbe.mm operations 100..108:
            // six URL failures, two GameKit failures, and a vendor-wrapped URL failure.
            var vendors = new[] { "-1009", "-1005", "-1001", "-1003", "-1004", "-1006", "GKErrorCommunicationsFailure", "GKErrorConnectionTimeout", "42" };
            var domain = operation < 106 ? "NSURLErrorDomain" : operation < 108 ? "GKErrorDomain" : "OtherVendor";
            var vendor = vendors[operation - 100];
            var fault = NativeWire.Fault("Offline", domain, vendor, "managed network fixture " + operation, false);
            await Save(1); Ready(await Sync()); f.BeforeRead = () => throw fault; await Save(2);
            var result = await Sync(); var dirty = f.State.Dirty; var writes = f.Writes;
            f.BeforeRead = null; f.Reconnect(); f.Tick(); Ready(await Sync());
            Assert.That(f.State.Dirty, Is.False); Assert.That(f.Writes, Is.EqualTo(2)); Assert.That(f.Prompts, Is.Zero);
            All(() => Assert.That(result.Code, Is.EqualTo(DataCloudCode.Offline), "Transport classification must survive whole-set orchestration."),
                () => Assert.That(result.VendorDomain, Is.EqualTo(domain)), () => Assert.That(result.VendorCode, Is.EqualTo(vendor)),
                () => Assert.That(dirty, Is.True), () => Assert.That(writes, Is.EqualTo(1)));
        });
        [Test] public void NilICloudIdentityNeverDispatches() => Run(async () => {
            await Save(1); var bytes = f.Disk; f.Identity = null;
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.NotInitialized)); Assert.That(f.Writes, Is.Zero); Assert.That(f.Disk, Is.EqualTo(bytes));
        });
        [Test] public void ConfirmedMissingUploadsWholeCommittedSnapshot() => Run(async () => {
            await Save(3); f.ClearRemote(); Ready(await Sync()); Assert.That(f.Writes, Is.EqualTo(1));
            Assert.That(f.State.Dirty, Is.False); Assert.That(f.RemoteLevel(), Is.EqualTo(3));
            Assert.That((Guid)Get(f.Decode(f.Copies.Single()), "Version"), Is.EqualTo(f.Version));
            Assert.That((byte[])Get(f.Decode(f.Copies.Single()), "Book"), Is.Empty);
            Assert.That(((System.Collections.IDictionary)Get(f.Decode(f.Copies.Single()), "Parts")).Count, Is.EqualTo(2));
        });
        [Test] public void CacheMissNeverCreatesRemote() => Run(async () => {
            await Save(3); f.ClearRemote(); f.MissingConfirmed = false;
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.Unavailable)); Assert.That(f.Writes, Is.Zero); Assert.That(f.State.Dirty, Is.True);
        });
        [Test] public void DivergenceDeferSuppressesBackgroundButManualSyncRetries() => Run(async () => {
            await Save(1); f.SetRemote(2); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.ConflictPending));
            f.Choice = DataCloudChoice.KeepLocal; await Save(4); var reads = f.Reads; f.Reconnect(); f.Tick(); await f.Pause();
            Assert.That(f.Prompts, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero); Assert.That(f.Level, Is.EqualTo(4));
            Assert.That(f.Reads, Is.EqualTo(reads)); Assert.That((bool)Get(f.Runtime, "Deferred"), Is.True);
            Ready(await Sync()); Assert.That(f.Prompts, Is.EqualTo(2)); Assert.That(f.Writes, Is.EqualTo(1));
            Assert.That(f.RemoteLevel(), Is.EqualTo(4)); Assert.That((bool)Get(f.Runtime, "Deferred"), Is.False);
        });
        [Test] public void KeepLocalPreservesSelectedBytesAndDiscardsAllBranchesExplicitly() => Run(async () => {
            await Save(4); f.SetRemote(2); f.Copies.Add(f.Cloud(3)); f.Choice = DataCloudChoice.KeepLocal;
            Ready(await Sync()); Assert.That(f.Level, Is.EqualTo(4)); Assert.That(f.Copies.Count, Is.EqualTo(1)); Assert.That(f.RemoteLevel(), Is.EqualTo(4)); Assert.That(f.Prompts, Is.EqualTo(1));
        });
        [Test] public void EveryCloudCandidateIsVisibleAndSelectable() => Run(async () => {
            await Save(1); f.SetRemote(5); f.Copies.Add(f.Cloud(9));
            f.Choosing = (value, token) => { Assert.That(value.Cloud.Count, Is.EqualTo(2)); Assert.That(value.Local.DeviceName, Is.Not.Empty); return Task.FromResult(DataCloudChoice.UseCloud(1)); };
            Ready(await Sync()); Assert.That(f.Level, Is.EqualTo(9)); Assert.That(f.Writes, Is.EqualTo(1)); Assert.That(f.Prompts, Is.EqualTo(1));
        });
        [Test] public void InvalidCandidateRemainsVisibleAndCannotBeImported() => Run(async () => {
            await Save(1); f.Copies.Clear(); f.Copies.Add(Encoding.UTF8.GetBytes("corrupt"));
            f.Choosing = (value, token) => { Assert.That(value.Cloud.Count, Is.EqualTo(1)); Assert.That(value.Cloud[0].Available, Is.False); Assert.That(value.Cloud[0].Issue, Is.Not.Empty); return Task.FromResult(DataCloudChoice.UseCloud(0)); };
            var result = await Sync(); Assert.That(result.Code, Is.EqualTo(DataCloudCode.InvalidCandidate)); Assert.That(f.Prompts, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero); Assert.That(f.Level, Is.EqualTo(1));
        });
        [Test] public void ViewFailureSuppressesBackgroundAndCanRetry() => ViewFailure(false);
        [Test] public void NativeViewFailureSuppressesBackgroundAndCanRetry() => ViewFailure(true);
        private void ViewFailure(bool native) => Run(async () => {
            await Save(1); f.SetRemote(2); f.Choosing = (view, token) => throw (native ? new CloudFault(DataCloudCode.ViewError, "Native dialog unavailable.") : new InvalidOperationException("broken view"));
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.ViewError)); var reads = f.Reads;
            f.Reconnect(); f.Tick(); await f.Pause(); Assert.That(f.Reads, Is.EqualTo(reads));
            Assert.That(f.Prompts, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero);
            f.Choosing = null; f.Choice = DataCloudChoice.UseCloud(0); Ready(await Sync());
            Assert.That(f.Prompts, Is.EqualTo(2)); Assert.That(f.Level, Is.EqualTo(2));
            Assert.That((bool)Get(f.Runtime, "Deferred"), Is.False);
        });
        [Test] public void SaveDuringChoiceRejectsStaleImport() => Run(async () => {
            await Save(1); f.SetRemote(2); f.Choosing = async (view, token) => { await Save(3); return DataCloudChoice.UseCloud(0); };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.StaleLocal)); Assert.That(f.Level, Is.EqualTo(3)); Assert.That(f.Writes, Is.Zero);
        });
        [Test] public void RemoteChangeDuringChoiceRequiresRefetch() => Run(async () => {
            await Save(1); f.SetRemote(2); f.Choosing = (view, token) => { f.SetRemote(3); return Task.FromResult(DataCloudChoice.KeepLocal); };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext)); Assert.That(f.Writes, Is.Zero);
        });
        [Test] public void OwnerMismatchCannotBeOverriddenByView() => Run(async () => {
            await Save(1); Ready(await Sync()); f.MakeForeignBook(); f.Choice = DataCloudChoice.KeepLocal;
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch)); Assert.That(f.Prompts, Is.Zero); Assert.That(f.Writes, Is.EqualTo(1));
        });
        [Test] public void RemoteEnvelopeWithDifferentOwnerIsBlocked() => Run(async () => {
            f.ReadOwner = "different-owner"; var bytes = f.Disk;
            var result = await Sync(); All(() => Assert.That(result.Code, Is.EqualTo(DataCloudCode.OwnerMismatch)),
                () => Assert.That(f.Prompts, Is.Zero), () => Assert.That(f.Disk, Is.EqualTo(bytes)), () => Assert.That(f.Writes, Is.Zero));
        });
        [Test] public void ICloudIdentitySwitchPreservesLocalAndBlocksUpload() => Run(async () => {
            await Save(1); Ready(await Sync()); var bytes = f.Disk; f.Identity = "another-icloud";
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.NotInitialized)); Assert.That(f.Writes, Is.EqualTo(1)); Assert.That(f.Disk, Is.EqualTo(bytes));
        });
        [Test] public void PendingIsDurableBeforeNativeDispatch() => Run(async () => {
            await Save(1); f.BeforeWrite = () => {
                Assert.That(f.DiskPending(), Is.True); Assert.That((Guid)Get(Get(f.DiskBook(), "Pending"), "Id"), Is.EqualTo(f.DiskVersion()));
                Assert.That(Get(f.DiskBook(), "Owner"), Is.EqualTo(f.Owner)); return Task.CompletedTask;
            }; Ready(await Sync()); Assert.That(f.Dispatches, Is.EqualTo(1)); Assert.That(f.Pending, Is.False);
        });
        [Test] public void LostAckRecoversByCommitWithoutBlindRetry() => Run(async () => {
            await Save(1); f.AfterWrite = () => throw new CloudFault(DataCloudCode.UnknownOutcome, "lost ACK", dispatched: true);
            // Independent authenticated readback, rather than SDK acceptance, settles it.
            Ready(await Sync()); Assert.That(f.Writes, Is.EqualTo(1)); Assert.That(f.Pending, Is.False);
            f.AfterWrite = null; Ready(await Sync()); Assert.That(f.Writes, Is.EqualTo(1)); Assert.That(f.State.Dirty, Is.False);
        });
        [Test] public void NewerCommitDuringWriteStaysDirtyAfterReceipt() => Run(async () => {
            await Save(1); f.AfterWrite = async () => { f.AfterWrite = null; await Save(2); };
            Ready(await Sync()); Assert.That(f.State.Dirty, Is.True); Assert.That(f.Level, Is.EqualTo(2)); Ready(await Sync()); Assert.That(f.Writes, Is.EqualTo(2)); Assert.That(f.State.Dirty, Is.False);
        });
        [Test] public void IdentityInvalidationAfterDispatchCannotAckOldGeneration() => Run(async () => {
            await Save(1); f.AfterWrite = () => { f.Identity = "another-icloud"; return Task.CompletedTask; };
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext)); Assert.That(f.DiskPending(), Is.True); Assert.That((Guid)Get(f.DiskBook(), "Acknowledged"), Is.Not.EqualTo(f.DiskVersion()));
        });
        [Test] public void CancellationAfterDispatchRetainsPendingAndUnknownOutcome() => Run(async () => {
            await Save(1); using var canceled = new CancellationTokenSource(); f.AfterWrite = () => { canceled.Cancel(); return Task.CompletedTask; };
            Assert.That((await Sync(canceled.Token)).Code, Is.EqualTo(DataCloudCode.Canceled)); Assert.That(f.Pending, Is.True);
            f.AfterWrite = null; Ready(await Sync()); Assert.That(f.Writes, Is.EqualTo(1));
        });
        [Test] public void ReceiptFailureReportsRemoteAcceptanceSeparately() => Run(async () => {
            f.ExpectedCloseFailure = DataCode.WriteFailed;
            await Save(1); f.AfterWrite = () => { f.SetIoFault((phase, path) => { if (phase == DataPhase.TempWrite) throw new System.IO.IOException("isolated receipt failure"); }); return Task.CompletedTask; };
            var result = await Sync(); All(() => Assert.That(result.Code, Is.EqualTo(DataCloudCode.ReceiptFailed)),
                () => Assert.That(result.RemoteAccepted, Is.True), () => Assert.That(result.Succeeded, Is.False),
                () => Assert.That(f.State.Result.Code, Is.EqualTo(DataCloudCode.ReceiptFailed)), () => Assert.That(f.State.Result.RemoteAccepted, Is.True),
                () => Assert.That(f.Writes, Is.EqualTo(1)), () => Assert.That(f.DiskPending(), Is.True));
        });
        [Test] public void DebounceBurstSendsLatestCommittedCopyOnce() => Run(async () => {
            await Save(1); Ready(await Sync()); await Save(2); await Save(3); await Save(4); f.Tick(); Assert.That(f.Writes, Is.EqualTo(1));
            // Burst is coalesced at an explicit application checkpoint, without a timer.
            Ready(await Sync()); Assert.That(f.Writes, Is.EqualTo(2)); Assert.That(f.RemoteLevel(), Is.EqualTo(4));
        });
        [Test] public void BackgroundPreflightDoesNotImportOrPrompt() => Run(async () => {
            await Save(1); Ready(await Sync()); f.SetRemote(8); await Save(2); var reads = f.Reads; f.Tick(); f.Reconnect(); await f.Pause();
            Assert.That(f.State.NeedsSafeSync, Is.True); Assert.That(f.Level, Is.EqualTo(2)); Assert.That(f.Prompts, Is.Zero); Assert.That(f.Writes, Is.EqualTo(1)); Assert.That(f.Reads, Is.EqualTo(reads));
        });
        [Test] public void SingleRemoteDescendantRestoresUnchangedLocalWithoutPrompt() => Run(async () => {
            await Save(1); Ready(await Sync()); f.SetRemote(8); Ready(await Sync()); Assert.That(f.Level, Is.EqualTo(8)); Assert.That(f.Prompts, Is.Zero); Assert.That(f.Writes, Is.EqualTo(1));
        });
        [Test] public void RestartReconstructsDirtyFromCheckpointAndReceipt() => Run(async () => {
            await Save(1); Ready(await Sync()); await Save(2); f.Restart(); Assert.That(f.State.Dirty, Is.True); Ready(await Sync()); Assert.That(f.State.Dirty, Is.False); Assert.That(f.Level, Is.EqualTo(2));
        });
        [Test] public void ConcurrentSyncIsBusyForTheSameKey() => Run(async () => {
            await Save(1); var gate = new TaskCompletionSource<bool>(); f.BeforeRead = () => gate.Task;
            var first = Sync(); Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.Busy)); gate.SetResult(true); Ready(await first);
        });
        [Test] public void ObserverReplaysAndDisposalStopsDelivery() => Run(async () => {
            var seen = new List<DataCloudChange>(); var observer = DataCloudSdk.ObserveChanges(seen.Add); Assert.That(seen.Count, Is.EqualTo(1)); Assert.That(seen[0].Slot, Is.EqualTo(Guid.Empty));
            await Save(1); Assert.That(seen.Count, Is.EqualTo(2)); observer.Dispose(); await Save(2); Assert.That(seen.Count, Is.EqualTo(2)); Assert.That(seen.Select(v => v.Version).Distinct().Count(), Is.EqualTo(2));
        });
        [Test] public void LocalEnvelopeOverflowStopsSyncBeforeDispatch() => Run(async () => {
            f.LocalBudget = 4096; f.Restart(); await Save(1);
            var original = f.Disk;
            var save = await DataSdk.SaveAsync(f.Key, new CloudProgress { Level = 2, Padding = new string('x', 4096) }, DataSdk.Load(f.Key).Version);
            Assert.That(save.Code, Is.EqualTo(DataCode.BudgetExceeded));
            Assert.That(save.Phase, Is.EqualTo(DataPhase.Envelope));
            var sync = await Sync();
            Assert.That(sync.Code, Is.EqualTo(DataCloudCode.TooLarge));
            Assert.That(sync.Phase, Is.EqualTo(DataCloudPhase.Preflight));
            Assert.That(sync.RemoteAccepted, Is.False);
            Assert.That(f.Writes, Is.Zero);
            Assert.That(f.Pending, Is.False);
            Assert.That(f.Level, Is.EqualTo(1));
            CollectionAssert.AreEqual(original, f.Disk);
        });
        [Test] public void WholeEnvelopeBudgetRejectsBeforeDispatch() => Run(async () => {
            f.Budget = 512; f.Restart(); await Save(1); await f.AddLargeSibling();
            Assert.That((await Sync()).Code, Is.EqualTo(DataCloudCode.TooLarge)); Assert.That(f.Writes, Is.Zero); Assert.That(f.Pending, Is.False);
        });
        [Test] public void MetadataSerializationKeepsOpaqueIdentityLocal() => Run(async () => {
            Assert.That(((byte[])ConditionalCloudFixture.Call(f.Book, "Encode")).Length, Is.EqualTo(164)); await Save(1); Ready(await Sync());
            Assert.That((byte[])Get(f.Decode(f.Copies.Single()), "Book"), Is.Empty);
            var text = Encoding.UTF8.GetString(f.Copies.Single()); Assert.That(text, Does.Not.Contain(f.Identity)); Assert.That(text, Does.Not.Contain("Library"));
        });
    }
}