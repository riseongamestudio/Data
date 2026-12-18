﻿using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudDeferredRetryTests {
        private ConditionalCloudFixture f;
        [SetUp] public void Setup() { f = new ConditionalCloudFixture(); }
        [TearDown] public void Teardown() { f?.Dispose(); }
        private void Run(Func<Task> body) => f.Pump.Run(body());
        private bool Deferred => (bool)ConditionalCloudFixture.Get(f.Runtime, "Deferred");
        private async Task Defer(bool branches = false) {
            await f.Save(1); f.SetRemote(2); if (branches) f.Copies.Add(f.Cloud(9));
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.ConflictPending));
            Assert.That(Deferred, Is.True);
        }
        private async Task Background() {
            var reads = f.Reads; var prompts = f.Prompts; var writes = f.Writes;
            f.Reconnect(); f.Tick(); await f.Pause();
            Assert.That(f.Reads, Is.EqualTo(reads)); Assert.That(f.Prompts, Is.EqualTo(prompts));
            Assert.That(f.Writes, Is.EqualTo(writes)); Assert.That(Deferred, Is.True);
        }
        [TestCase(false)] [TestCase(true)] public void RetryUsesFreshWholeSetAndClearsOnlyAfterSettlement(bool cloud) => Run(async () => {
            await Defer(true); await f.Save(4); f.SetRemote(6); f.Copies.Add(f.Cloud(12));
            await Background(); var reads = f.Reads;
            f.Choosing = (view, token) => {
                Assert.That(Deferred, Is.True); Assert.That(f.Reads, Is.GreaterThan(reads));
                Assert.That(view.Cloud.Count, Is.EqualTo(2));
                return Task.FromResult(cloud ? DataCloudChoice.UseCloud(1) : DataCloudChoice.KeepLocal);
            };
            f.BeforeWrite = () => { Assert.That(Deferred, Is.True); Assert.That(f.DiskPending(), Is.True); return Task.CompletedTask; };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(f.Level, Is.EqualTo(cloud ? 12 : 4)); Assert.That(f.RemoteLevel(), Is.EqualTo(f.Level));
            Assert.That(DataSdk.Load(f.Sibling).Value.Level, Is.EqualTo(100));
            Assert.That(f.Prompts, Is.EqualTo(2)); Assert.That(f.Writes, Is.EqualTo(1)); Assert.That(Deferred, Is.False);
            var count = f.Reads; f.Reconnect(); f.Tick(); await f.Pause(); Assert.That(f.Reads, Is.EqualTo(count));
        });
        [Test] public void RepeatedDeferDoesNotClearOrWrite() => Run(async () => {
            await Defer(); var disk = f.Disk;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.ConflictPending));
            Assert.That(f.Prompts, Is.EqualTo(2)); Assert.That(f.Disk, Is.EqualTo(disk)); await Background();
        });
        [Test] public void RestartAfterDeferStillRequiresFreshExplicitChoice() => Run(async () => {
            await Defer(); await f.Save(4); f.SetRemote(8); f.Choice = DataCloudChoice.KeepLocal;
            f.Restart(); Assert.That(f.Prompts, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero);
            Assert.That(Deferred, Is.False); Assert.That(f.Level, Is.EqualTo(4));
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(f.Prompts, Is.EqualTo(2)); Assert.That(f.RemoteLevel(), Is.EqualTo(4)); Assert.That(f.Writes, Is.EqualTo(1));
        });
        [TestCase(false)] [TestCase(true)] public void CancellationKeepsSuppressionAndReleasesBusy(bool duringChoice) => Run(async () => {
            await Defer(); using var canceled = new CancellationTokenSource();
            if (duringChoice) f.Choosing = (view, token) => { canceled.Cancel(); return new TaskCompletionSource<DataCloudChoice>().Task; };
            else canceled.Cancel();
            Assert.That((await f.Sync(canceled.Token)).Code, Is.EqualTo(DataCloudCode.Canceled));
            Assert.That(f.Writes, Is.Zero); await Background();
            f.Choosing = null; f.Choice = DataCloudChoice.KeepLocal;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready)); Assert.That(Deferred, Is.False);
        });
        [Test] public void ConcurrentRetryReturnsBusyAndKeepsSingleChooser() => Run(async () => {
            await Defer(); var entered = new TaskCompletionSource<bool>(); var choice = new TaskCompletionSource<DataCloudChoice>();
            f.Choosing = (view, token) => { entered.TrySetResult(true); return choice.Task; };
            var first = f.Sync(); await entered.Task;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Busy));
            Assert.That(f.Prompts, Is.EqualTo(2)); await Background();
            choice.SetResult(DataCloudChoice.KeepLocal); Assert.That((await first).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(f.Writes, Is.EqualTo(1)); Assert.That(Deferred, Is.False);
        });
        [TestCase(false)] [TestCase(true)] public void ChangedLocalOrRemoteDuringRetryCannotApplyChoice(bool local) => Run(async () => {
            await Defer();
            f.Choosing = async (view, token) => { if (local) await f.Save(4); else f.SetRemote(8); return DataCloudChoice.UseCloud(0); };
            Assert.That((await f.Sync()).Code, Is.EqualTo(local ? DataCloudCode.StaleLocal : DataCloudCode.StaleContext));
            Assert.That(f.Level, Is.EqualTo(local ? 4 : 1)); Assert.That(f.Writes, Is.Zero); await Background();
        });
        [TestCase(false)] [TestCase(true)] public void InvalidSelectionOrCorruptCandidateCannotSettleRetry(bool corrupt) => Run(async () => {
            await Defer(); if (corrupt) { f.Copies.Clear(); f.Copies.Add(new byte[] { 1, 2, 3 }); }
            f.Choice = DataCloudChoice.UseCloud(corrupt ? 0 : 99);
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.InvalidCandidate));
            Assert.That(f.Level, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero); await Background();
        });
        [Test] public void OfflineRetryPreservesLatchUntilFreshRecovery() => Run(async () => {
            await Defer(); f.BeforeRead = () => throw new CloudFault(DataCloudCode.Offline, "offline");
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Offline)); await Background();
            f.BeforeRead = null; f.Choice = DataCloudChoice.UseCloud(0);
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready)); Assert.That(Deferred, Is.False);
        });
        [Test] public void ReceiptFailureRetainsSuppressionAndPendingDespiteAcceptedWrite() => Run(async () => {
            await Defer(); f.Choice = DataCloudChoice.KeepLocal; f.ExpectedCloseFailure = DataCode.WriteFailed;
            f.AfterWrite = () => { f.SetIoFault((phase, path) => { if (phase == DataPhase.TempWrite) throw new System.IO.IOException("receipt"); }); return Task.CompletedTask; };
            var result = await f.Sync(); Assert.That(result.Code, Is.EqualTo(DataCloudCode.ReceiptFailed));
            Assert.That(result.RemoteAccepted, Is.True); Assert.That(f.DiskPending(), Is.True); Assert.That(Deferred, Is.True);
            f.SetIoFault(null); f.AfterWrite = null; f.ExpectedCloseFailure = null; await Background();
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready)); Assert.That(f.Dispatches, Is.EqualTo(1)); Assert.That(Deferred, Is.False);
        });
        [Test] public void UnknownDispatchDoesNotClearOrRedispatchUntilExactReadback() => Run(async () => {
            await Defer(true); f.Choice = DataCloudChoice.UseCloud(1); f.UnknownBeforeWrite = true;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome)); await Background();
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome)); Assert.That(f.Dispatches, Is.EqualTo(1));
            Assert.That(Deferred, Is.True); f.Copies.Clear(); f.Copies.Add((byte[])ConditionalCloudFixture.Get(f.LastRequest, "Bytes"));
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready)); Assert.That(f.Level, Is.EqualTo(9));
            Assert.That(f.Dispatches, Is.EqualTo(1)); Assert.That(Deferred, Is.False);
        });
        [Test] public void OwnerMismatchRetryCannotPromptOrWrite() => Run(async () => {
            await Defer(); f.ReadOwner = "foreign"; var prompts = f.Prompts; var disk = f.Disk;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch));
            Assert.That(f.Prompts, Is.EqualTo(prompts)); Assert.That(f.Disk, Is.EqualTo(disk)); await Background();
        });
        [Test] public void RetiredRetryCannotSettleOrClearOriginalLatch() => Run(async () => {
            await Defer(); var old = f.Runtime; var entered = new TaskCompletionSource<bool>();
            f.Choosing = (view, token) => { entered.TrySetResult(true); return new TaskCompletionSource<DataCloudChoice>().Task; };
            var operation = f.Sync(); await entered.Task; f.Identity = "retired"; f.Tick();
            Assert.That((await operation).Code, Is.EqualTo(DataCloudCode.StaleContext));
            Assert.That((bool)ConditionalCloudFixture.Get(old, "Deferred"), Is.True);
            Assert.That(f.Writes, Is.Zero); Assert.That((await f.Sync()).Code, Is.Not.EqualTo(DataCloudCode.Busy));
        });
        [Test] public void SdkAcceptanceAloneNeverClearsDeferred() => Run(async () => {
            await Defer(); var accepted = new SyncResult(new[] { new DataCloudResult(default, DataCloudCode.AcceptedBySdk, DataCloudPhase.Dispatch) });
            ConditionalCloudFixture.Call(f.Runtime, "Complete", accepted); Assert.That(Deferred, Is.True); await Background();
        });
    }
}