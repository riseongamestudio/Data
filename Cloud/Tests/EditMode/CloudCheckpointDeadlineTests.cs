﻿using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudCheckpointDeadlineTests {
        [TestCase("timeout")] [TestCase("cancel")] [TestCase("retire")]
        public void HeldManualRetryAfterDeferPreservesFilesAndReleasesGate(string end) {
            using var f = new ConditionalCloudFixture();
            var field = typeof(DataCloudSdk).GetField("readDeadline", BindingFlags.Static | BindingFlags.NonPublic);
            var prior = field?.GetValue(null);
            var deadline = new TaskCompletionSource<bool>();
            var held = new TaskCompletionSource<bool>();
            var entered = new TaskCompletionSource<bool>();
            Task<DataCloudResult> operation = null;
            try {
                if (field != null) field.SetValue(null, (Func<CancellationToken, Task>)(_ => deadline.Task));
                f.Pump.Run(f.Save(1)); f.SetRemote(2);
                Assert.That(f.Pump.Run(f.Sync()).Code, Is.EqualTo(DataCloudCode.ConflictPending));
                var disk = f.Disk; var backup = File.ReadAllBytes(Path.Combine(f.Root, "save-set.data.bak"));
                var runtime = f.Runtime;
                f.BeforeRead = () => { entered.TrySetResult(true); return held.Task; };
                using var cancel = new CancellationTokenSource();
                operation = f.Sync(cancel.Token); f.Pump.Run(entered.Task);
                Assert.That(f.Pump.Run(f.Sync()).Code, Is.EqualTo(DataCloudCode.Busy));
                if (end == "cancel") cancel.Cancel();
                else if (end == "retire") { f.Identity = "retired"; f.Tick(); }
                else deadline.TrySetResult(true);
                Assert.That(field, Is.Not.Null, "Explicit read checkpoint needs a bounded deadline.");
                Assert.That(f.Pump.Run(operation).Code, Is.EqualTo(end == "timeout" ? DataCloudCode.Unavailable :
                    end == "cancel" ? DataCloudCode.Canceled : DataCloudCode.StaleContext));
                Assert.That(f.Disk, Is.EqualTo(disk));
                Assert.That(File.ReadAllBytes(Path.Combine(f.Root, "save-set.data.bak")), Is.EqualTo(backup));
                Assert.That((bool)ConditionalCloudFixture.Get(runtime, "Deferred"), Is.True);
                Assert.That(f.Writes, Is.Zero);
                held.TrySetResult(true); f.BeforeRead = null;
                if (end != "retire") {
                    f.SetRemote(8); f.Choice = DataCloudChoice.UseCloud(0);
                    // A fresh explicit retry may settle; the late held reply cannot.
                    Assert.That(f.Pump.Run(f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
                    Assert.That(f.Level, Is.EqualTo(8));
                    Assert.That(DataSdk.Load(f.Sibling).Value.Level, Is.EqualTo(100));
                    Assert.That(File.ReadAllBytes(Path.Combine(f.Root, "save-set.data.bak")), Is.EqualTo(disk));
                    Assert.That((bool)ConditionalCloudFixture.Get(runtime, "Deferred"), Is.False);
                } else Assert.That(f.Pump.Run(f.Sync()).Code, Is.Not.EqualTo(DataCloudCode.Busy));
            } finally {
                held.TrySetResult(true); f.BeforeRead = null;
                if (operation != null && !operation.IsCompleted) f.Pump.Run(operation);
                if (field != null) field.SetValue(null, prior);
            }
        }

        [Test] public void ManualRetryAfterDeferRejectsForeignOwnerAndStaleChoice() {
            using var f = new ConditionalCloudFixture();
            f.Pump.Run(f.Save(1)); f.SetRemote(2);
            Assert.That(f.Pump.Run(f.Sync()).Code, Is.EqualTo(DataCloudCode.ConflictPending));
            var disk = f.Disk; var backup = File.ReadAllBytes(Path.Combine(f.Root, "save-set.data.bak"));
            f.ReadOwner = "foreign";
            Assert.That(f.Pump.Run(f.Sync()).Code, Is.EqualTo(DataCloudCode.OwnerMismatch));
            Assert.That(f.Prompts, Is.EqualTo(1)); Assert.That(f.Disk, Is.EqualTo(disk));
            Assert.That(File.ReadAllBytes(Path.Combine(f.Root, "save-set.data.bak")), Is.EqualTo(backup));
            f.ReadOwner = null;
            f.Choosing = (view, token) => { f.SetRemote(9); return Task.FromResult(DataCloudChoice.UseCloud(0)); };
            Assert.That(f.Pump.Run(f.Sync()).Code, Is.EqualTo(DataCloudCode.StaleContext));
            Assert.That(f.Disk, Is.EqualTo(disk)); Assert.That(f.Writes, Is.Zero);
            Assert.That((bool)ConditionalCloudFixture.Get(f.Runtime, "Deferred"), Is.True);
            f.Choosing = null; f.Choice = DataCloudChoice.UseCloud(0);
            Assert.That(f.Pump.Run(f.Sync()).Code, Is.EqualTo(DataCloudCode.Ready));
            Assert.That(f.Level, Is.EqualTo(9));
        }
    }
}