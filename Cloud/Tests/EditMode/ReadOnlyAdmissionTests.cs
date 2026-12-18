﻿using System;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;

namespace RiseOn.Data.Cloud.Tests {
    public partial class NativeAdmissionBootTests {
        [Test] public void ConfirmedAbsentDefaultsBindExactReaderOwnerAcrossColdBoot() {
            using var f = new Scope(); f.Setup(); f.Platform.CanConfirmAbsence = true; f.DataBoot();
            Assert.IsTrue(f.CloudBoot().AllowsDependents);
            var binding = DataCloudSdk.ReleasedRecovery;
            Assert.IsNotNull(binding); Assert.IsNull(binding.Actor.Provider);
            var owner = binding.Actor.Owner;
            using (var codec = LocalCodec()) {
                var book = SetCloudBook.Read(codec.Open(File.ReadAllBytes(f.Disk)).Book);
                Assert.AreEqual(owner, book.Owner); Assert.IsTrue(book.Pending.Empty);
            }
            var bytes = File.ReadAllBytes(f.Disk); f.End(); f.Setup(); f.DataBoot();
            Assert.IsTrue(f.CloudBoot().AllowsDependents);
            Assert.AreEqual(owner, DataCloudSdk.ReleasedRecovery.Actor.Owner);
            Assert.AreEqual(bytes, File.ReadAllBytes(f.Disk));
            using (var codec = LocalCodec()) Assert.AreEqual(owner, SetCloudBook.Read(codec.Open(bytes).Book).Owner);
        }
    }
    public sealed class ReadOnlyDownloadTests {
        private ConditionalCloudFixture f;
        [SetUp] public void Setup() { f = new ConditionalCloudFixture(); }
        [TearDown] public void Teardown() { f?.Dispose(); }
        private void Run(Func<Task> body) => f.Pump.Run(body());
        private void Reader() { f.ConditionalSupported = false; f.Restart(); }
        [Test] public void UnchangedOwnedLocalDownloadsAndColdReopensWithoutWrite() => Run(async () => {
            Reader(); var before = f.Disk; f.SetRemote(23);
            Assert.AreEqual(DataCloudCode.Ready, (await f.Sync()).Code);
            Assert.AreEqual(23, f.Level); Assert.AreNotEqual(before, f.Disk);
            Assert.AreEqual(0, f.Writes); Assert.AreEqual(0, f.Dispatches); Assert.IsFalse(f.State.Dirty);
            var disk = f.Disk; f.Restart(); Assert.AreEqual(23, f.Level); Assert.AreEqual(disk, f.Disk);
            Assert.AreEqual(DataCloudCode.Ready, (await f.Sync()).Code); Assert.AreEqual(0, f.Dispatches);
        });
        [Test] public void ExactPendingReadbackSettlesWithoutWriterOrRedispatch() => Run(async () => {
            await f.Save(27);
            f.AfterWrite = () => { f.BeforeRead = () => throw new InvalidOperationException("held readback"); return Task.CompletedTask; };
            Assert.IsFalse((await f.Sync()).Succeeded); Assert.IsTrue(f.Pending);
            f.BeforeRead = f.AfterWrite = null; Reader();
            Assert.AreEqual(DataCloudCode.Ready, (await f.Sync()).Code);
            Assert.IsFalse(f.Pending); Assert.AreEqual(27, f.Level);
            Assert.AreEqual(1, f.Writes); Assert.AreEqual(1, f.Dispatches);
        });
        [Test] public void UnresolvedPendingStaysDurableWithoutWriter() => Run(async () => {
            await f.Save(28); f.UnknownBeforeWrite = true;
            Assert.AreEqual(DataCloudCode.UnknownOutcome, (await f.Sync()).Code);
            Reader(); var disk = f.Disk;
            Assert.AreEqual(DataCloudCode.UnknownOutcome, (await f.Sync()).Code);
            Assert.IsTrue(f.Pending); Assert.AreEqual(disk, f.Disk); Assert.AreEqual(0, f.Writes); Assert.AreEqual(1, f.Dispatches);
        });
        [TestCase(false)] [TestCase(true)] public void ConflictChoiceDownloadsOrPreservesWithoutRebase(bool takeRemote) => Run(async () => {
            Reader(); await f.Save(29); f.SetRemote(30); var disk = f.Disk;
            f.Choice = takeRemote ? DataCloudChoice.UseCloud(0) : DataCloudChoice.KeepLocal;
            Assert.AreEqual(takeRemote ? DataCloudCode.Ready : DataCloudCode.Unsupported, (await f.Sync()).Code);
            Assert.AreEqual(takeRemote ? 30 : 29, f.Level);
            if (!takeRemote) Assert.AreEqual(disk, f.Disk);
            Assert.AreEqual(0, f.Writes); Assert.AreEqual(0, f.Dispatches);
        });
        [Test] public void UnknownObservationPreservesReaderOwnedDisk() => Run(async () => {
            Reader(); f.ClearRemote(); f.MissingConfirmed = false; var disk = f.Disk;
            Assert.IsFalse((await f.Sync()).Succeeded); Assert.AreEqual(disk, f.Disk);
            Assert.AreEqual(0, f.Writes); Assert.AreEqual(0, f.Dispatches);
        });
    }
}