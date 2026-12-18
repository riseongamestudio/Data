﻿using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace RiseOn.Data.Cloud.Tests {
    // Negative controls for the provider used by the migrated 52-case fixture.
    // All operations enter public SyncAsync and retain Core's recovery/writer fences.
    public sealed class CloudConditionalProviderTests {
        private ConditionalCloudFixture f;
        [SetUp] public void Setup() { f = new ConditionalCloudFixture(); }
        [TearDown] public void Teardown() { f?.Dispose(); }
        private void Run(Func<Task> body) => f.Pump.Run(body());
        [TestCase(false)] [TestCase(true)]
        public void CompareBoundaryPrincipalChangeCannotWrite(bool auth) => Run(async () => {
            await f.Save(4); var originalRemote = (byte[])f.Copies.Single().Clone();
            f.BeforeWrite = () => { if (auth) f.SetAuth("owner-b"); else f.Identity = "other-icloud"; return Task.CompletedTask; };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext));
            Assert.That(f.Dispatches, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero); Assert.That(f.DiskPending(), Is.True);
            Assert.That(f.DiskVersion(), Is.Not.EqualTo(Guid.Empty));
            // A durable pending book is allowed; model bytes must not cross accounts.
            Assert.That(f.Copies.Count, Is.EqualTo(1));
            Assert.That(f.Copies.Single(), Is.EqualTo(originalRemote));
        });
        [Test] public void UnknownAttemptSurvivesColdRestartWithoutRedispatch() => Run(async () => {
            await f.Save(4); f.UnknownBeforeWrite = true;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome));
            var attempt = ConditionalCloudFixture.Get(f.Book, "Attempt");
            Assert.That(f.Pending, Is.True); Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome));
            Assert.That(f.Dispatches, Is.EqualTo(1)); f.Restart();
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.UnknownOutcome));
            Assert.That(ConditionalCloudFixture.Get(f.Book, "Attempt"), Is.EqualTo(attempt));
            Assert.That(f.Dispatches, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero); Assert.That(f.Level, Is.EqualTo(4));
        });
        [Test] public void ContextRaceFencesExactAttemptWithoutAutomaticReplacement() => Run(async () => {
            await f.Save(5); f.BeforeWrite = () => { f.ClearRemote(); return Task.CompletedTask; };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.NeedsSafeSync));
            Assert.That(f.Dispatches, Is.EqualTo(1)); Assert.That(f.Writes, Is.Zero); Assert.That(f.Pending, Is.False);
            Assert.That(f.Level, Is.EqualTo(5)); Assert.That(f.State.Dirty, Is.True);
            var request = f.LastRequest; var payload = ConditionalCloudFixture.Get(request, "Payload");
            var attempt = (Guid)ConditionalCloudFixture.Get(request, "Attempt");
            Assert.That(await f.RejectionProof(f.Owner, attempt, payload), Is.True);
            Assert.That(await f.RejectionProof("foreign-owner", attempt, payload), Is.False);
            Assert.That(await f.RejectionProof(f.Owner, Guid.Empty, payload), Is.False);
            Assert.That(await f.RejectionProof(f.Owner, attempt, Activator.CreateInstance(ConditionalCloudFixture.TypeOf("SetHead"))), Is.False);
            f.BeforeWrite = null; Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(f.Dispatches, Is.EqualTo(2)); Assert.That(f.Writes, Is.EqualTo(1));
        });
        [Test] public void AcceptedSdkWithoutIndependentReadbackKeepsDurablePending() => Run(async () => {
            await f.Save(6); f.AfterWrite = () => { f.BeforeRead = () => throw new InvalidOperationException("readback unavailable"); return Task.CompletedTask; };
            Assert.That((await f.Sync()).Succeeded, Is.False); Assert.That(f.Pending, Is.True);
            Assert.That(f.Writes, Is.EqualTo(1)); Assert.That(f.State.Dirty, Is.True);
            f.BeforeRead = f.AfterWrite = null; Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(f.Pending, Is.False); Assert.That(f.Dispatches, Is.EqualTo(1)); Assert.That(f.Writes, Is.EqualTo(1));
        });
        [Test] public void PrincipalChangeDuringHeldReadCannotReplaceLocalBytes() => Run(async () => {
            await f.Save(8); var disk = f.Disk;
            f.BeforeRead = () => { f.SetAuth("owner-b"); return Task.CompletedTask; };
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext));
            Assert.That(f.Disk, Is.EqualTo(disk)); Assert.That(f.Writes, Is.Zero); Assert.That(f.Dispatches, Is.Zero);
        });
        [Test] public void AppliedAttemptCannotGainFalseRejectionProofOrApplyTwice() => Run(async () => {
            await f.Save(9); Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
            var request = f.LastRequest; var attempt = (Guid)ConditionalCloudFixture.Get(request, "Attempt");
            var payload = ConditionalCloudFixture.Get(request, "Payload");
            await f.ReplayLastRequest(); Assert.That(f.Writes, Is.EqualTo(1));
            Assert.That(await f.RejectionProof(f.Owner, attempt, payload), Is.False);
            Assert.That(f.RemoteLevel(), Is.EqualTo(9));
        });
        [Test] public void ReaderWithoutConditionalCapabilityReadsButCannotUpload() => Run(async () => {
            f.ConditionalSupported = false; f.Restart(); await f.Save(10);
            var disk = f.Disk; var reads = f.Reads;
            Assert.That((await f.Sync()).Code, Is.EqualTo(DataCloudCode.Unsupported));
            Assert.That(f.Reads, Is.EqualTo(reads + 1)); Assert.That(f.Writes, Is.Zero); Assert.That(f.Dispatches, Is.Zero);
            Assert.That(f.Disk, Is.EqualTo(disk)); Assert.That(f.State.Dirty, Is.True);
        });
        [Test] public void MissingWholeSetCompositionReproducesOriginalBootFailure() => Run(async () => {
            var closed = await (Task<DataResult>)ConditionalCloudFixture.Call(typeof(DataSdk), "CloseSetAsync");
            Assert.That(closed.IsSuccess, Is.True);
            ConditionalCloudFixture.Call(typeof(DataCloudSdk), "Reset");
            ConditionalCloudFixture.Call(typeof(DataSdk), "ResetSession");
            DataCatalog.RegisterGenerated(f.Key);
            var boot = await DataSdk.Boot.ExecuteAsync(null, default);
            Assert.That(boot.AllowsDependents, Is.False, "Registering a per-key key alone must not invent a save-set profile.");
            Assert.That(DataSdk.Load(f.Key).Code, Is.EqualTo(DataCode.NotInitialized)); Assert.That(f.Writes, Is.Zero);
        });
    }
}