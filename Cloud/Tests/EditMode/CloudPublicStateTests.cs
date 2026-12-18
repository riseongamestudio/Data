﻿using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudPublicStateTests {
        private ConditionalCloudFixture f;
        [SetUp] public void Setup() { f = new ConditionalCloudFixture(); }
        [TearDown] public void Teardown() { f?.Dispose(); }
        private void Run(Func<Task> body) => f.Pump.Run(body());
        private bool Deferred => (bool)ConditionalCloudFixture.Get(f.Runtime, "Deferred");
        private async Task Defer(bool viewError = false) {
            await f.Save(1); f.SetRemote(2);
            if (viewError) f.Choosing = (view, token) => throw new InvalidOperationException("view");
            Assert.That((await f.Sync()).Code, Is.EqualTo(viewError ? DataCloudCode.ViewError : DataCloudCode.ConflictPending));
            f.Choosing = null;
        }
        private void PendingChoice(DataCloudCode code) {
            Assert.That(Deferred, Is.True);
            Assert.That(f.State.ConflictPending, Is.True, "public unresolved choice must survive latest outcome");
            Assert.That(f.State.Result.Code, Is.EqualTo(code), "latest outcome must stay honest");
            Assert.That(f.State.NeedsSafeSync, Is.True);
        }
        [TestCase(false)] [TestCase(true)] public void DeferAndViewErrorExposePendingChoice(bool viewError) => Run(async () => {
            await Defer(viewError); PendingChoice(viewError ? DataCloudCode.ViewError : DataCloudCode.ConflictPending);
            Assert.That(f.State.Pending, Is.False, "deferred choice is not a durable dispatched attempt");
        });
        [TestCase(false)] [TestCase(true)] public void CanceledRetryRetainsFlagAndLastCode(bool duringChoice) => Run(async () => {
            await Defer(); var events = new List<DataCloudChange>(); using var observer = DataCloudSdk.ObserveChanges(events.Add);
            using var c = new CancellationTokenSource();
            if (duringChoice) f.Choosing = (v,t) => { c.Cancel(); return new TaskCompletionSource<DataCloudChoice>().Task; }; else c.Cancel();
            Assert.That((await f.Sync(c.Token)).Code, Is.EqualTo(DataCloudCode.Canceled)); PendingChoice(DataCloudCode.Canceled);
            Assert.That(events.All(v => v.ConflictPending), Is.True);
            var reads=f.Reads; var writes=f.Writes; var prompts=f.Prompts;
            await f.Save(4); f.Tick(); f.Reconnect(); await f.Pause(); PendingChoice(DataCloudCode.Canceled);
            Assert.That(f.Level, Is.EqualTo(4)); Assert.That(f.Reads, Is.EqualTo(reads)); Assert.That(f.Writes, Is.EqualTo(writes)); Assert.That(f.Prompts, Is.EqualTo(prompts));
        });
        [TestCase("offline")] [TestCase("invalid")] [TestCase("local")] [TestCase("remote")] [TestCase("view")]
        public void RealFailedRetryRetainsFlag(string failure) => Run(async () => {
            await Defer(); DataCloudCode expected;
            if (failure=="offline") { expected=DataCloudCode.Offline; f.BeforeRead=()=>throw new CloudFault(expected,"offline"); }
            else if (failure=="invalid") { expected=DataCloudCode.InvalidCandidate; f.Choice=DataCloudChoice.UseCloud(99); }
            else if (failure=="view") { expected=DataCloudCode.ViewError; f.Choosing=(v,t)=>throw new InvalidOperationException("broken"); }
            else { expected=failure=="local"?DataCloudCode.StaleLocal:DataCloudCode.StaleContext;
                f.Choosing=async(v,t)=>{if(failure=="local")await f.Save(7);else f.SetRemote(8);return DataCloudChoice.UseCloud(0);}; }
            Assert.That((await f.Sync()).Code, Is.EqualTo(expected)); PendingChoice(expected);
            Assert.That(f.State.Pending, Is.False); Assert.That(f.Writes, Is.Zero);
        });
        [Test] public void BusyRetryKeepsPendingUntilFirstOperationSettles() => Run(async () => {
            await Defer(); var entered=new TaskCompletionSource<bool>();var answer=new TaskCompletionSource<DataCloudChoice>();
            f.Choosing=(v,t)=>{entered.SetResult(true);return answer.Task;};var first=f.Sync();await entered.Task;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Busy));PendingChoice(DataCloudCode.Busy);
            answer.SetResult(DataCloudChoice.KeepLocal);Assert.That((await first).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(Deferred, Is.False);Assert.That(f.State.ConflictPending, Is.False);Assert.That(f.Writes, Is.EqualTo(1));
        });
        [Test] public void UnknownOutcomeKeepsDispatchAndChoiceStatesSeparate() => Run(async () => {
            await Defer();f.Choice=DataCloudChoice.KeepLocal;f.UnknownBeforeWrite=true;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome));PendingChoice(DataCloudCode.UnknownOutcome);
            Assert.That(f.State.Pending, Is.True);Assert.That(f.Writes, Is.Zero);
            f.Copies.Clear();f.Copies.Add((byte[])ConditionalCloudFixture.Get(f.LastRequest,"Bytes"));
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));Assert.That(f.State.Pending, Is.False);
            Assert.That(f.State.ConflictPending, Is.False);Assert.That(Deferred, Is.False);Assert.That(f.Dispatches, Is.EqualTo(1));
        });
        [Test] public void ReceiptFailureKeepsAcceptedDispatchAndChoiceStatesSeparate() => Run(async () => {
            await Defer();f.Choice=DataCloudChoice.KeepLocal;f.ExpectedCloseFailure=DataCode.WriteFailed;
            f.AfterWrite=()=>{f.SetIoFault((phase,path)=>{if(phase==DataPhase.TempWrite)throw new System.IO.IOException("receipt");});return Task.CompletedTask;};
            var result=await f.Sync();Assert.That(result.Code, Is.EqualTo(DataCloudCode.ReceiptFailed));PendingChoice(DataCloudCode.ReceiptFailed);
            Assert.That(result.RemoteAccepted, Is.True);Assert.That(f.State.Pending, Is.True);
            f.SetIoFault(null);f.AfterWrite=null;f.ExpectedCloseFailure=null;
            // Core's FIFO flush reports the prior write error once. This local
            // lifecycle result still cannot settle the outstanding choice.
            Assert.That((await f.Pause()).Code, Is.EqualTo(DataCloudCode.LocalError));PendingChoice(DataCloudCode.LocalError);
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));Assert.That(f.State.Pending, Is.False);
            Assert.That(f.State.ConflictPending, Is.False);Assert.That(Deferred, Is.False);Assert.That(f.Dispatches, Is.EqualTo(1));
        });
        [Test] public void LocalSaveChangesCheckpointWithoutRemoteSettlementOrLostConflict() => Run(async () => {
            await Defer();var before=f.State;var disk=f.Disk;var reads=f.Reads;var writes=f.Writes;
            var events=new List<DataCloudChange>();using var observer=DataCloudSdk.ObserveChanges(events.Add);
            await f.Save(3);PendingChoice(DataCloudCode.ConflictPending);
            Assert.That(f.Disk, Is.Not.EqualTo(disk));Assert.That(f.State.Checkpoint, Is.Not.EqualTo(before.Checkpoint));
            Assert.That(f.State.Dirty, Is.True);Assert.That(f.State.Pending, Is.False);Assert.That(f.Reads, Is.EqualTo(reads));Assert.That(f.Writes, Is.EqualTo(writes));
            f.Choice=DataCloudChoice.KeepLocal;Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(events.Last().ConflictPending, Is.False);Assert.That(events.Last().Result.Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(events.Take(events.Count-1).All(v=>v.ConflictPending), Is.True);
            Assert.That(before.ConflictPending, Is.True, "old event snapshot stays immutable");
            Assert.That(f.State.Dirty, Is.False);
        });
        [Test] public void FreshOwnerCancellationDoesNotInventDeferredConflict() => Run(async () => {
            using var c=new CancellationTokenSource();c.Cancel();await f.Sync(c.Token);
            Assert.That(Deferred, Is.False);Assert.That(f.State.ConflictPending, Is.False);Assert.That(f.State.Result.Code, Is.EqualTo(DataCloudCode.Canceled));
        });
        [Test] public void ReentrantReplayQueuesIncreasingVersionsForEveryObserver() => Run(async () => {
            await Defer();var a=new List<DataCloudChange>();var b=new List<DataCloudChange>();var late=new List<DataCloudChange>();
            IDisposable added=null;bool nested=false;
            using var first=DataCloudSdk.ObserveChanges(v=>{
                a.Add(v);
                if(v.Result.Code==DataCloudCode.Canceled&&!nested){nested=true;f.Reconnect();added=DataCloudSdk.ObserveChanges(late.Add);}
            });
            using var second=DataCloudSdk.ObserveChanges(b.Add);
            using var c=new CancellationTokenSource();c.Cancel();await f.Sync(c.Token);
            f.Choice=DataCloudChoice.KeepLocal;await f.Sync();added?.Dispose();
            foreach(var list in new[]{a,b,late}) {
                Assert.That(list.Count, Is.GreaterThan(1));
                Assert.That(list.Zip(list.Skip(1),(x,y)=>x.Version<y.Version).All(x=>x), Is.True);
                Assert.That(list.Last().ConflictPending, Is.False);Assert.That(list.Last().Result.Code, Is.EqualTo(DataCloudCode.Ready));
                Assert.That(list.Where(v=>v.Result.Code==DataCloudCode.Canceled).All(v=>v.ConflictPending), Is.True);
            }
        });
        [Test] public void ThrowingAndDisposedObserversCannotHideFinalState() => Run(async () => {
            await Defer();var good=new List<DataCloudChange>();var disposed=new List<DataCloudChange>();
            using var bad=DataCloudSdk.ObserveChanges(v=>throw new InvalidOperationException("observer"));
            using var observer=DataCloudSdk.ObserveChanges(good.Add);var stopped=DataCloudSdk.ObserveChanges(disposed.Add);stopped.Dispose();
            using var c=new CancellationTokenSource();c.Cancel();await f.Sync(c.Token);PendingChoice(DataCloudCode.Canceled);
            f.Choice=DataCloudChoice.KeepLocal;await f.Sync();Assert.That(good.Last().ConflictPending, Is.False);
            Assert.That(disposed.Count, Is.EqualTo(1));Assert.That((string)ConditionalCloudFixture.Get(f.Runtime,"ObserverError"), Is.EqualTo("InvalidOperationException"));
        });
        [Test] public void RetirementEndsOldConflictEventWithoutClearingOldLatchOrFollowingRestart() => Run(async () => {
            await Defer();var old=f.Runtime;var events=new List<DataCloudChange>();using var observer=DataCloudSdk.ObserveChanges(events.Add);
            f.Restart();Assert.That(events.Last().Result.Code, Is.EqualTo(DataCloudCode.StaleContext));Assert.That(events.Last().ConflictPending, Is.False);
            Assert.That((bool)ConditionalCloudFixture.Get(old,"Deferred"), Is.True);var count=events.Count;
            await f.Save(6);Assert.That(events.Count, Is.EqualTo(count));Assert.That(f.State.ConflictPending, Is.False);
        });
    }
}