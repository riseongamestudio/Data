using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RiseOn.Bootstrap;

namespace RiseOn.Data.Cloud.Tests {
    public partial class NativeAdmissionBootTests {
        private static RemoteRead StartupConflict(Scope f) {
            var s = f.State;
            var binding = NativeSetRecovery.BindAsync(s, new Platform(), () => s, Material, Game, Secret, 100000, default).GetAwaiter().GetResult();
            try {
                byte[] Envelope() => binding.Actor.Codec.Seal(Authored(Array.Empty<byte>()));
                return new RemoteRead {
                    context = "observed", nativeConflict = true,
                    copies = {
                        new RemoteCopy { id = "a", bytes = Envelope(), device = "Phone" },
                        new RemoteCopy { id = "b", bytes = Envelope(), savedUtc = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc) }
                    }
                };
            } finally { binding.Actor.Dispose(); ((NativeSetRecovery)binding.Reader).Dispose(); }
        }

        private static BootResult WithStartupView(Scope f, Func<DataCloudConflict, CancellationToken, Task<DataCloudChoice>> view,
            CancellationToken token = default) {
            var prior = DataCloudSdk.editorView;
            try { DataCloudSdk.editorView = view; return f.CloudBoot(token); }
            finally { DataCloudSdk.editorView = prior; }
        }

        [Test] public void StartupRereadsAndImportsOnlyTheChosenVerifiedBranchWithoutAcknowledgingServer() {
            using var f = new Scope(); f.Setup(); f.DataBoot();
            var remote = f.Platform.Remote = StartupConflict(f);
            remote.copies[0].bytes[0] ^= 1;
            DataCloudConflict shown = null;
            var result = WithStartupView(f, (view, token) => {
                shown = view;
                return Task.FromResult(DataCloudChoice.UseCloud(1));
            });
            Assert.IsTrue(result.AllowsDependents, result.Failure?.Message);
            Assert.IsFalse(shown.Local.Available);
            Assert.AreEqual(2, shown.Cloud.Count);
            Assert.AreEqual("Phone", shown.Cloud[0].DeviceName);
            Assert.IsFalse(shown.Cloud[0].Available);
            Assert.IsTrue(shown.Cloud[1].Available);
            Assert.AreEqual(remote.copies[1].savedUtc, shown.Cloud[1].SavedUtc);
            Assert.AreEqual(2, f.Platform.Reads);
            Assert.AreEqual(37, DataSdk.Load(f.Key).Value.Level);
            var book = SetCloudBook.Read(DataSdk.Active.Current.Book);
            Assert.AreEqual(DataCloudSdk.ReleasedRecovery.Actor.Owner, book.Owner);
            Assert.AreEqual(Guid.Empty, book.Acknowledged);
            Assert.IsTrue(book.Pending.Empty);
            var bytes = File.ReadAllBytes(f.Disk);
            f.End(); f.Setup(); f.DataBoot();
            Assert.IsTrue(f.CloudBoot().AllowsDependents);
            Assert.AreEqual(37, DataSdk.Load(f.Key).Value.Level);
            Assert.AreEqual(0, f.Platform.Reads);
            Assert.AreEqual(bytes, File.ReadAllBytes(f.Disk));
        }

        [TestCase("defer")][TestCase("local")][TestCase("invalid")][TestCase("corrupt")]
        [TestCase("reorder")][TestCase("changed")][TestCase("single")][TestCase("closed")]
        public void StartupRefusesUnverifiedChoiceOrChangedSnapshot(string kind) {
            using var f = new Scope(); f.Setup(); f.DataBoot();
            var remote = f.Platform.Remote = StartupConflict(f);
            if (kind == "corrupt") remote.copies[0].bytes[0] ^= 1;
            int calls = 0;
            var result = WithStartupView(f, (view, token) => {
                ++calls;
                if (kind == "reorder") remote.copies.Reverse();
                if (kind == "changed") remote.context = "new";
                if (kind == "single") { remote.nativeConflict = false; remote.copies.RemoveAt(1); }
                if (kind == "closed") throw new InvalidOperationException();
                return Task.FromResult(kind switch {
                    "local" => DataCloudChoice.KeepLocal, "defer" => DataCloudChoice.Defer,
                    "invalid" => DataCloudChoice.UseCloud(2), _ => DataCloudChoice.UseCloud(0)
                });
            });
            Assert.AreEqual(1, calls);
            Assert.IsFalse(result.AllowsDependents);
            Assert.AreEqual("RecoveryConflict", result.Failure.Code);
            CollectionAssert.AreEqual(new[] { BootAction.Retry }, result.Failure.Actions);
            Assert.IsFalse(File.Exists(f.Disk));
            Assert.IsNull(DataSdk.Active);
        }

        [TestCase(true)][TestCase(false)]
        public void StartupChoiceRetiresOnCancellationOrRevocationEvenIfViewDoesNotReturn(bool cancel) {
            using var f = new Scope(); f.Setup(); f.DataBoot();
            f.Platform.Remote = StartupConflict(f);
            using var stop = new CancellationTokenSource();
            var pending = new TaskCompletionSource<DataCloudChoice>();
            CancellationToken viewToken = default;
            var result = WithStartupView(f, (view, token) => {
                viewToken = token;
                if (cancel) stop.Cancel(); else DataSdk.Revoke();
                return pending.Task;
            }, stop.Token);
            Assert.IsTrue(viewToken.IsCancellationRequested);
            pending.TrySetResult(DataCloudChoice.UseCloud(0));
            Assert.IsFalse(result.AllowsDependents);
            Assert.IsFalse(File.Exists(f.Disk));
            Assert.AreEqual(1, f.Platform.Reads);
        }

        [TestCase("RESOLUTION_REQUIRED", "permission")]
        [TestCase("SCOPE_MISSING", "permission")]
        [TestCase("HTTP_STATUS", "could not confirm")]
        [TestCase("VERIFY_OWNER_MISMATCH", "profile")]
        [TestCase("HTTP_TIMEOUT", "internet")]
        [TestCase("DEADLINE", "internet")]
        [TestCase("IO_FAILURE", "internet")]
        [TestCase("MATCHING_SNAPSHOT_EXISTS", "appeared")]
        [TestCase("APP_METADATA_INVALID", "configured")]
        [TestCase("VERIFIED_ABSENT", "could not confirm")]
        [TestCase("untrusted-private-message", "could not confirm")]
        public void UnconfirmedProofPreservesOnlyActionableReasons(string problem, string expected) {
            using var f = new Scope(); f.Setup(); f.DataBoot();
            f.Platform.Remote = NativeWire.Read("{\"context\":\"missing\",\"missing\":true,\"proofFailure\":\"" + problem + "\",\"copies\":[]}");
            var result = f.CloudBoot();
            Assert.IsFalse(result.AllowsDependents);
            Assert.AreEqual("RecoveryUnconfirmed", result.Failure.Code);
            StringAssert.Contains(expected, result.Failure.Message);
            StringAssert.DoesNotContain(problem, result.Failure.Message);
            Assert.IsNull(DataSdk.Active);
            Assert.AreEqual(0, f.Captures);
            Assert.IsFalse(File.Exists(f.Disk));
        }

        [TestCase("deny")][TestCase("repeat")][TestCase("grant")][TestCase("network")][TestCase("switch")]
        public void PermissionDoesNotReplaceASecondVerifiedRead(string path) {
            using var f = new Scope(); f.Setup(); f.DataBoot();
            f.Platform.Remote = new RemoteRead { context = "empty", confirmedMissing = true,
                issue = path == "network" ? StartupReadIssue.Network : StartupReadIssue.Authorization };
            var calls = 0;
            var grants = 0;
            var boot = f.Pump.Run(DataCloudBootStep.RecoverAsync(null, default, (player, token) => {
                ++calls;
                Assert.AreEqual("player", player);
                Assert.IsNull(DataSdk.BootIdentity);
                Assert.IsFalse(File.Exists(f.Disk));
                if (path == "switch") {
                    var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                    typeof(RiseOn.Auth.AuthSdk).GetField("initial", flags).SetValue(null, State(RiseOn.Auth.AuthStatus.SignedIn));
                }
                if (path == "grant" || path == "switch")
                    f.Platform.Remote = new RemoteRead { context = "checked", confirmedMissing = true, verifiedMissingPlayer = player };
                return Task.FromResult(path != "deny");
            }, platform => {
                Assert.AreSame(f.Platform, platform);
                Assert.AreEqual(1, f.Platform.Reads);
                ++grants;
            }));
            Assert.AreEqual(path == "grant" || path == "repeat" ? 1 : 0, grants);
            Assert.AreEqual(path == "network" ? 0 : 1, calls);
            Assert.AreEqual(path == "grant" || path == "repeat" ? 2 : 1, f.Platform.Reads);
            Assert.AreEqual(path == "grant", boot.AllowsDependents);
            Assert.AreEqual(path == "grant", File.Exists(f.Disk));
            Assert.AreEqual(path == "grant" ? 1 : 0, f.Captures);
        }

        [Test] public void IncompleteGoogleGrantOffersOneNewReadAndNeverImpliesAnEmptyAccount() {
            using var f = new Scope(); f.Setup(); f.DataBoot();
            f.Platform.Remote = NativeWire.Read(@"{""context"":""missing"",""missing"":true,""proofFailure"":""SCOPE_MISSING"",""copies"":[]}");
            int requests = 0;
            var result = f.Pump.Run(DataCloudBootStep.RecoverAsync(null, default, (player, token) => {
                ++requests;
                Assert.AreEqual("player", player);
                return Task.FromResult(true);
            }));
            Assert.AreEqual(1, requests);
            Assert.AreEqual(2, f.Platform.Reads);
            Assert.IsFalse(result.AllowsDependents);
            Assert.AreEqual("RecoveryUnconfirmed", result.Failure.Code);
            Assert.IsNull(DataSdk.Active);
            Assert.AreEqual(0, f.Captures);
            Assert.IsFalse(File.Exists(f.Disk));
        }

        [Test] public void SaveFoundAfterPermissionIsRecoveredInsteadOfStartingOver() {
            using var f = new Scope(); f.Setup(); f.DataBoot();
            f.Platform.Remote = new RemoteRead { context = "empty", confirmedMissing = true, issue = StartupReadIssue.Authorization };
            var boot = f.Pump.Run(DataCloudBootStep.RecoverAsync(null, default, (player, token) => {
                var found = StartupConflict(f);
                found.nativeConflict = false;
                found.copies.RemoveAt(1);
                f.Platform.Remote = found;
                return Task.FromResult(true);
            }));
            Assert.IsTrue(boot.AllowsDependents);
            Assert.AreEqual(2, f.Platform.Reads);
            Assert.AreEqual(37, DataSdk.Load(f.Key).Value.Level);
            Assert.AreEqual(SetBootPath.Cloud, ((SaveSetBoot)DataSdk.BootIdentity).Path);
            Assert.AreEqual(0, f.Captures);
        }

        [Test] public void CanceledPermissionCannotTriggerAnotherRead() {
            using var f = new Scope(); f.Setup(); f.DataBoot();
            using var cancel = new CancellationTokenSource();
            f.Platform.Remote = new RemoteRead { context = "empty", confirmedMissing = true, issue = StartupReadIssue.Authorization };
            Assert.Catch<OperationCanceledException>(() => f.Pump.Run(DataCloudBootStep.RecoverAsync(null, cancel.Token, (player, token) => {
                cancel.Cancel();
                return Task.FromResult(true);
            })));
            Assert.AreEqual(1, f.Platform.Reads);
            Assert.IsFalse(File.Exists(f.Disk));
            Assert.IsNull(DataSdk.Active);
        }

        [Test] public void GrantHintNeverOverridesConflictingProof() {
            Assert.Throws<FormatException>(() => NativeWire.Read("{\"context\":\"missing\",\"missing\":true,\"verifiedMissingPlayer\":\"player\",\"proofFailure\":\"RESOLUTION_REQUIRED\",\"copies\":[]}"));
        }

        [Test] public void StartupUnconfirmedEmptyOffersRetryAloneAndNeverPersistsDefaults() {
            using var f = new Scope(); f.Setup(); f.DataBoot();
            var result = f.CloudBoot();
            Assert.AreEqual("RecoveryUnconfirmed", result.Failure.Code);
            Assert.IsTrue(DataCloudSdk.Boot.CanRetry);
            CollectionAssert.AreEqual(new[] { BootAction.Retry }, result.Failure.Actions);
            CollectionAssert.AreEqual(result.Failure.Actions, DataCloudSdk.Boot.CreateDefaults().Actions);
            Assert.IsFalse(File.Exists(f.Disk));
            Assert.IsNull(DataSdk.BootIdentity);
        }

        [TestCase("player", true, false)][TestCase("other", false, false)][TestCase("player", false, true)]
        public void StartupConfirmedAbsenceRequiresExactPlayerAndNoDamagedProgress(string player, bool admitted, bool lost) {
            using var f = new Scope(); f.Setup();
            var damaged = new byte[] { 5, 4, 3 };
            if (lost) File.WriteAllBytes(f.Disk, damaged);
            f.DataBoot();
            f.Platform.Remote = NativeWire.Read("{\"context\":\"missing\",\"missing\":true,\"verifiedMissingPlayer\":\"" + player + "\",\"copies\":[]}");
            Assert.AreEqual(admitted, f.CloudBoot().AllowsDependents);
            if (lost) Assert.AreEqual(damaged, File.ReadAllBytes(f.Disk));
            else Assert.AreEqual(admitted, File.Exists(f.Disk));
            if (admitted) {
                Assert.AreEqual(1, DataSdk.Load(f.Key).Value.Level);
                Assert.AreEqual(DataCloudSdk.ReleasedRecovery.Actor.Owner, SetCloudBook.Read(DataSdk.Active.Current.Book).Owner);
            }
        }
    }
}