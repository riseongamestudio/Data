﻿using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudRuntimeRegressionTests {
        private ConditionalCloudFixture f;
        [SetUp] public void Setup() { f = new ConditionalCloudFixture(); }
        [TearDown] public void Teardown() { f?.Dispose(); }
        private void Run(Func<Task> body) => f.Pump.Run(body());
        private void Branches() { f.SetRemote(5); f.Copies.Add(f.Cloud(9)); }
        [Test] public void V1NativeConflictHasNoFabricatedCandidatesOrWrites() => Run(async () => {
            await f.Save(1); Branches(); f.LegacyConflictRead = true; var disk = f.Disk;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Unsupported));
            Assert.That(f.Prompts, Is.Zero); Assert.That(f.Dispatches, Is.Zero); Assert.That(f.Disk, Is.EqualTo(disk));
        });
        [Test] public void V2SnapshotWithoutBranchWriteCapabilityRemainsReadOnly() => Run(async () => {
            f.UseLegacyProvider(); f.Restart(); await f.Save(1); Branches(); var disk = f.Disk;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Unsupported));
            Assert.That(f.Prompts, Is.Zero); Assert.That(f.Dispatches, Is.Zero); Assert.That(f.Disk, Is.EqualTo(disk));
        });
        [Test] public void CompleteBranchVectorIsComparedEvenWhenContextDidNotChange() => Run(async () => {
            await f.Save(1); Branches(); f.Choice = DataCloudChoice.KeepLocal;
            f.BeforeWrite = () => { f.Copies[0] = (byte[])f.Copies[1].Clone(); return Task.CompletedTask; };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.NeedsSafeSync));
            Assert.That(f.Dispatches, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero); Assert.That(f.Pending, Is.False); Assert.That(f.Level, Is.EqualTo(1));
        });
        [Test] public void InvalidBranchRemainsVisibleButCannotBeSelected() => Run(async () => {
            await f.Save(1); Branches(); f.Copies[1] = new byte[] { 1, 2, 3 };
            f.Choosing = (view, token) => {
                Assert.That(view.Cloud.Count, Is.EqualTo(2)); Assert.That(view.Cloud[0].Available, Is.True);
                Assert.That(view.Cloud[1].Available, Is.False); Assert.That(view.Cloud[1].Issue, Is.Not.Empty);
                return Task.FromResult(DataCloudChoice.UseCloud(1));
            };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.InvalidCandidate));
            Assert.That(f.Dispatches, Is.Zero); Assert.That(f.Pending, Is.False); Assert.That(f.Level, Is.EqualTo(1));
        });
        [Test] public void BranchSelectionNeverOverwritesAConcurrentLocalCommit() => Run(async () => {
            await f.Save(1); Branches(); f.Choice = DataCloudChoice.UseCloud(1);
            f.AfterWrite = () => f.Save(12);
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(f.Level, Is.EqualTo(12)); Assert.That(f.State.Dirty, Is.True); Assert.That(f.Pending, Is.False);
            Assert.That(f.RemoteLevel(), Is.EqualTo(9)); Assert.That(f.Writes, Is.EqualTo(1));
        });
        [Test] public void RemoteSelectionSurvivesColdRestartWithoutRedispatch() => Run(async () => {
            await f.Save(1); Branches(); f.Choice = DataCloudChoice.UseCloud(1); f.UnknownBeforeWrite = true;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome));
            var wire = (byte[])ConditionalCloudFixture.Get(f.LastRequest, "Bytes");
            var pendingLocal = ConditionalCloudFixture.Get(f.Book, "PendingLocal");
            Assert.That(pendingLocal, Is.EqualTo(f.Version)); Assert.That(((byte[])ConditionalCloudFixture.Call(f.Book, "Encode")).Length, Is.EqualTo(180));
            f.Restart(); Assert.That(ConditionalCloudFixture.Get(f.Book, "PendingLocal"), Is.EqualTo(pendingLocal));
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome)); Assert.That(f.Dispatches, Is.EqualTo(1));
            // The endpoint later exposes the exact already-dispatched bytes. This is
            // independent readback, not a client retry or a fabricated SDK success.
            f.Copies.Clear(); f.Copies.Add(wire);
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(f.Level, Is.EqualTo(9)); Assert.That(f.Pending, Is.False); Assert.That(f.Dispatches, Is.EqualTo(1));
            Assert.That(((byte[])ConditionalCloudFixture.Call(f.Book, "Encode")).Length, Is.EqualTo(164));
        });
        [Test] public void BranchChangeWhileChoosingCannotImportOrDispatch() => Run(async () => {
            await f.Save(1); Branches();
            f.Choosing = (view, token) => { f.Copies.Reverse(); return Task.FromResult(DataCloudChoice.UseCloud(1)); };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext));
            Assert.That(f.Level, Is.EqualTo(1)); Assert.That(f.Dispatches, Is.Zero);
        });
        [Test] public void LocalSaveWhileChoosingBranchesRejectsTheChoice() => Run(async () => {
            await f.Save(1); Branches();
            f.Choosing = async (view, token) => { await f.Save(12); return DataCloudChoice.UseCloud(1); };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.StaleLocal));
            Assert.That(f.Level, Is.EqualTo(12)); Assert.That(f.Dispatches, Is.Zero);
        });
        [Test] public void CancellationClosesWaitingViewAndReleasesOperation() => Run(async () => {
            await f.Save(1); f.SetRemote(2); using var cancellation = new CancellationTokenSource();
            var entered = new TaskCompletionSource<bool>(); var closed = false;
            f.Choosing = (view, token) => { entered.TrySetResult(true); token.Register(() => closed = true); return new TaskCompletionSource<DataCloudChoice>().Task; };
            var operation = f.Sync(cancellation.Token); await entered.Task; cancellation.Cancel();
            Assert.That((await operation).Code, Is.EqualTo(DataCloudCode.Canceled)); Assert.That(closed, Is.True);
            f.Choosing = null; f.Choice = DataCloudChoice.KeepLocal;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready)); Assert.That(f.Prompts, Is.EqualTo(2));
        });
        [Test] public void CorruptCandidateWaitingViewAlsoClosesAtOwnerRetirement() => Run(async () => {
            await f.Save(1); f.Copies.Clear(); f.Copies.Add(new byte[] { 1, 2, 3 });
            var entered = new TaskCompletionSource<bool>(); var closed = false;
            f.Choosing = (view, token) => { entered.TrySetResult(true); token.Register(() => closed = true); return new TaskCompletionSource<DataCloudChoice>().Task; };
            var operation = f.Sync(); await entered.Task; f.Identity = "retired"; f.Tick();
            Assert.That((await operation).Code, Is.EqualTo(DataCloudCode.StaleContext)); Assert.That(closed, Is.True);
            Assert.That(f.Dispatches, Is.Zero);
        });
        [Test] public void BranchRequestAndReadSnapshotsOwnTheirInputBuffers() => Run(async () => {
            await f.Save(1); Branches(); var bytes = f.Copies.Select(b => (byte[])b.Clone()).ToArray(); var original = (byte[])bytes[0].Clone();
            var read = ConditionalCloudFixture.New(ConditionalCloudFixture.TypeOf("SetRecoveryRead"), f.Owner,
                Enum.Parse(ConditionalCloudFixture.TypeOf("SetReadKind"), "NativeConflict"), "context", null, bytes);
            bytes[0][0] ^= 1; var first = (byte[][])ConditionalCloudFixture.Get(read, "Branches"); first[0][0] ^= 1;
            Assert.That(((byte[][])ConditionalCloudFixture.Get(read, "Branches"))[0], Is.EqualTo(original));
            f.Choice = DataCloudChoice.KeepLocal;
            f.BeforeWrite = () => { var vector = (string[])ConditionalCloudFixture.Get(f.LastRequest, "BranchDigests"); vector[0] = "tampered"; return Task.CompletedTask; };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready)); Assert.That(f.Writes, Is.EqualTo(1));
        });
        [Test] public void ClassifiedDispatchFailureRetainsPendingAndVendorMetadata() => Run(async () => {
            await f.Save(1); f.BeforeWrite = () => throw new CloudFault(DataCloudCode.Offline, "lost transport", "Vendor", "42", true);
            var result = await f.Sync();
            Assert.That(result.Code, Is.EqualTo(DataCloudCode.UnknownOutcome)); Assert.That(result.VendorDomain, Is.EqualTo("Vendor"));
            Assert.That(result.VendorCode, Is.EqualTo("42")); Assert.That(result.RemoteAccepted, Is.False);
            Assert.That(f.Pending, Is.True); Assert.That(f.Writes, Is.Zero); Assert.That(f.Dispatches, Is.EqualTo(1));
        });
        [Test] public void ThrowingViewCancellationCallbackCannotBreakOwnerRetirement() => Run(async () => {
            await f.Save(1); f.SetRemote(2); var entered = new TaskCompletionSource<bool>();
            f.Choosing = (view, token) => { entered.TrySetResult(true); token.Register(() => throw new InvalidOperationException("bad view callback")); return new TaskCompletionSource<DataCloudChoice>().Task; };
            var operation = f.Sync(); await entered.Task; f.Identity = "retired"; f.Tick();
            Assert.That((await operation).Code, Is.EqualTo(DataCloudCode.StaleContext)); Assert.That(f.HostDisposals, Is.EqualTo(1));
            Assert.That(f.Dispatches, Is.Zero);
        });
        [Test] public void AuthenticatedInvalidModelIsVisibleWithoutImport() => Run(async () => {
            await f.Save(1); f.Copies.Clear(); f.Copies.Add(f.Cloud(7, System.Text.Encoding.UTF8.GetBytes("not-json")));
            f.Choosing = (view, token) => { Assert.That(view.Cloud.Single().Available, Is.False); return Task.FromResult(DataCloudChoice.UseCloud(0)); };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.InvalidCandidate));
            Assert.That(f.Prompts, Is.EqualTo(1)); Assert.That(f.Level, Is.EqualTo(1)); Assert.That(f.Dispatches, Is.Zero);
        });
        [Test] public void RemoteBranchReceiptFailureReportsAcceptedWithoutImportingEarly() => Run(async () => {
            f.ExpectedCloseFailure = DataCode.WriteFailed;
            await f.Save(1); Branches(); f.Choice = DataCloudChoice.UseCloud(1);
            f.AfterWrite = () => { f.SetIoFault((phase, path) => { if (phase == DataPhase.TempWrite) throw new System.IO.IOException("receipt fault"); }); return Task.CompletedTask; };
            var result = await f.Sync();
            Assert.That(result.Code, Is.EqualTo(DataCloudCode.ReceiptFailed)); Assert.That(result.RemoteAccepted, Is.True);
            Assert.That(f.Level, Is.EqualTo(1)); Assert.That(f.RemoteLevel(), Is.EqualTo(9)); Assert.That(f.DiskPending(), Is.True);
        });
        [Test] public void SameVersionDifferentBranchContentCannotBeAcknowledged() => Run(async () => {
            await f.Save(1); Branches();
            var decoded = f.Decode(f.Copies[1]);
            var parts = ConditionalCloudFixture.Get(ConditionalCloudFixture.Get(decoded, "Parts"), "Values");
            var collision = ConditionalCloudFixture.New(ConditionalCloudFixture.TypeOf("SaveSet"), f.Version,
                ConditionalCloudFixture.Get(decoded, "Revision"), parts, Array.Empty<byte>());
            f.Copies[1] = (byte[])ConditionalCloudFixture.Call(ConditionalCloudFixture.Get(f.Actor, "Codec"), "Seal", collision);
            f.Choice = DataCloudChoice.UseCloud(1);
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.InvalidCandidate));
            Assert.That(f.Level, Is.EqualTo(1)); Assert.That(f.Dispatches, Is.Zero); Assert.That(f.Pending, Is.False);
        });
        [Test] public void OversizedAggregateBranchesNeverReachAViewOrWriter() => Run(async () => {
            await f.Save(1); Branches(); f.Copies.Add(new byte[3000000]); var disk = f.Disk;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.InvalidCandidate));
            Assert.That(f.Dispatches, Is.Zero); Assert.That(f.Disk, Is.EqualTo(disk));
        });
    }
}