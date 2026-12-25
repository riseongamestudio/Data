using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using RiseOn.Auth;
using RiseOn.Core;
using RiseOn.Data.Cloud.Editor;
using UnityEngine;

namespace RiseOn.Data.Cloud.Tests {
    // The real local store and the real sync code against a cloud that follows the vendors' conflict rules.
    // A device is a local folder. Every device of a test shares one cloud folder.
    public sealed class CloudSyncTests {
        [Serializable] internal sealed class Progress { public int Level; }
        private readonly DataKey<Progress> key = new(new Guid("aadc0000-0000-0000-0000-000000000011"), "SyncProgress", 1);
        private string root;
        private DataSettings settings;
        private SimulatedCloud cloud;
        private CloudSync sync;
        private string player;
        private CloudScenario scenario;
        private double now;
        private int prompts;
        private Func<DataCloudConflict, DataCloudChoice> answer;
        private Func<DataCloudConflict, CancellationToken, UniTask<DataCloudChoice>> dialog;
        private AuthState priorAuth;
        private long generation = 100;

        private static FieldInfo AuthField(string name) => typeof(AuthSdk).GetField(name, BindingFlags.NonPublic | BindingFlags.Static);
        // Entering Play mode captures the main thread for Auth. Edit Mode tests do it themselves.
        private static readonly MethodInfo captureAuth = typeof(AuthSdk).GetMethod("Capture", BindingFlags.NonPublic | BindingFlags.Static);
        [SetUp] public void SetUp() {
            captureAuth.Invoke(null, null);
            root = Path.Combine(Path.GetTempPath(), "RiseOnCloudSync", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            settings = ScriptableObject.CreateInstance<DataSettings>();
            settings.gameId = "11111111-1111-1111-1111-111111111111"; settings.keyId = "22222222-2222-2222-2222-222222222222";
            settings.rootMaterialHex = "0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f20"; settings.saveBudget = 65536; settings.bindToDevice = false;
            priorAuth = (AuthState)AuthField("initial").GetValue(null);
            scenario = CloudScenario.Online; now = 1000; prompts = 0; answer = _ => DataCloudChoice.Later;
            dialog = ConflictPresenter.dialog;
            ConflictPresenter.dialog = (conflict, _) => { ++prompts; return UniTask.FromResult(answer(conflict)); };
        }
        [TearDown] public void TearDown() {
            ConflictPresenter.dialog = dialog;
            sync?.Dispose(); sync = null;
            AuthField("initial").SetValue(null, priorAuth);
            ResetData();
            UnityEngine.Object.DestroyImmediate(settings);
            Directory.Delete(root, true);
        }
        private static void ResetData() => DataSdk.ResetSession();

        private void SignIn(string id) {
            player = id;
            ++generation;
            var self = id == null ? null : AuthPlayer.FromPlatformId(AuthPlatform.Android, id, generation);
            var state = (AuthState)Activator.CreateInstance(typeof(AuthState), BindingFlags.NonPublic | BindingFlags.Instance, null,
                new object[] { id == null ? AuthStatus.LocalOnly : AuthStatus.SignedIn, AuthPlatform.Android, self, AuthCode.Success, null, generation, generation }, null);
            AuthField("initial").SetValue(null, state);
            typeof(AuthSdk).GetMethod("Raise", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { state });
        }
        // Starts the game on a device. A new name is a fresh install.
        private async Task Launch(string device) {
            sync?.Dispose(); sync = null;
            if (DataSdk.Active != null) Assert.That((await DataSdk.CloseSetAsync()).IsSuccess);
            ResetData();
            DataCatalog.RegisterConstructed(key);
            DataCatalog.DeclareGenerated(DataCatalog.Signature(new[] { (key.Id, key.Name, key.CurrentSchema, key.ModelType, key.ContractType) }));
            string folder = Path.Combine(root, device);
            Directory.CreateDirectory(folder);
            DataSdk.RegisterSaveSet(() => {
                Assert.That(settings.TryReadSecurity(out var game, out var id, out var material, out int budget));
                return (folder, SaveSetCodec.Portable(material, game, id, budget), DataCatalog.Provision());
            });
            var opened = await DataSdk.OpenAsync(default);
            Assert.That(opened.IsSuccess, opened.ToString());
            sync = new CloudSync(_ => cloud = new SimulatedCloud(() => player, () => scenario, Path.Combine(root, "cloud")), () => now, 10, 60) { settings = () => settings };
        }
        private int Level => DataSdk.Load(key).Value.Level;
        private async Task Save(int level) {
            var saved = await DataSdk.SaveAsync(key, new Progress { Level = level }, DataSdk.Load(key).Version);
            Assert.That(saved.IsSuccess, saved.ToString());
        }
        private Task<Result<DataCloudCode>> Sync(SyncMode mode = SyncMode.Full) => sync.SyncAsync(mode, null, default);
        private async Task Expect(DataCloudCode code, SyncMode mode = SyncMode.Full) {
            var result = await Sync(mode);
            Assert.That(result.Code, Is.EqualTo(code), result.ToString());
        }
        // One frame of the game, until the background work it started ends.
        private async Task Frame(double later = 0) {
            now += later;
            sync.Tick();
            for (int i = 0; sync.State.IsSyncing; ++i) { Assert.That(i, Is.LessThan(2000), "The background sync did not end."); await Task.Delay(1); }
        }
        // What this device uploads, read by a second fresh install.
        private async Task<int> CloudLevel() { await Launch("reader " + Guid.NewGuid().ToString("N")); await Expect(DataCloudCode.Synced); return Level; }

        [Test] public async Task SavedProgressUploadsByItselfAfterTheDelay() {
            SignIn("a"); await Launch("phone");
            await Frame(); // The check that follows every sign-in.
            Assert.That(cloud.Writes, Is.Zero, "nothing to upload yet");
            await Save(5);
            await Frame(9);
            Assert.That(sync.State.HasUnsyncedProgress); Assert.That(cloud.Writes, Is.Zero, "too early");
            await Frame(2);
            Assert.That(sync.State.HasUnsyncedProgress, Is.False); Assert.That(cloud.Writes, Is.EqualTo(1));
            Assert.That(await CloudLevel(), Is.EqualTo(5));
        }
        [Test] public async Task OverlappingUpdatesAreAllKept() {
            SignIn(null); await Launch("phone");
            var first = DataSdk.UpdateAsync(key, progress => ++progress.Level).AsTask(); var second = DataSdk.UpdateAsync(key, progress => ++progress.Level).AsTask();
            Assert.That((await first).IsSuccess && (await second).IsSuccess);
            Assert.That(Level, Is.EqualTo(2));
        }
        [Test] public async Task ConstantSavingDoesNotPostponeTheUploadForever() {
            SignIn("a"); await Launch("phone");
            for (int i = 1; i <= 13; ++i) { await Save(i); await Frame(5); }
            Assert.That(cloud?.Writes, Is.GreaterThanOrEqualTo(1));
        }
        [Test] public async Task PauseUploadsAtOnce() {
            SignIn("a"); await Launch("phone"); await Save(3);
            sync.Paused();
            await Frame();
            Assert.That(await CloudLevel(), Is.EqualTo(3));
        }
        [Test] public async Task FreshInstallTakesTheCloudSaveWithoutAsking() {
            SignIn("a"); await Launch("phone"); await Save(7); await Expect(DataCloudCode.Synced);
            await Launch("tablet");
            await Expect(DataCloudCode.Synced, SyncMode.Boot);
            Assert.That(Level, Is.EqualTo(7)); Assert.That(prompts, Is.Zero);
        }
        [Test] public async Task FreshInstallNeverUploadsItsDefaults() {
            SignIn("a"); await Launch("phone");
            await Expect(DataCloudCode.Synced);
            Assert.That(cloud.Writes, Is.Zero); Assert.That(sync.State.HasUnsyncedProgress, Is.False);
        }
        [Test] public async Task FirstInstallOfflineIsPlayableAndUploadsLater() {
            SignIn("a"); scenario = CloudScenario.Offline; await Launch("phone");
            await Expect(DataCloudCode.Offline, SyncMode.Boot);
            await Save(4); await Frame(11);
            Assert.That(Level, Is.EqualTo(4)); Assert.That(sync.State.HasUnsyncedProgress);
            scenario = CloudScenario.Online; await Frame(700);
            Assert.That(sync.State.HasUnsyncedProgress, Is.False);
            Assert.That(await CloudLevel(), Is.EqualTo(4));
        }
        [Test] public async Task NewerCloudProgressReplacesAnUnchangedDevice() {
            SignIn("a"); await Launch("phone"); await Save(1); await Expect(DataCloudCode.Synced);
            await Launch("tablet"); await Expect(DataCloudCode.Synced); await Save(2); await Expect(DataCloudCode.Synced);
            await Launch("phone");
            await Expect(DataCloudCode.NeedsSync, SyncMode.Background);
            Assert.That(Level, Is.EqualTo(1), "The background sync must not change the game's data."); Assert.That(sync.State.NeedsSync);
            await Expect(DataCloudCode.Synced);
            Assert.That(Level, Is.EqualTo(2)); Assert.That(prompts, Is.Zero);
        }
        private async Task TwoDevicesPlayApart() {
            SignIn("a"); await Launch("phone"); await Save(1); await Expect(DataCloudCode.Synced);
            await Launch("tablet"); await Expect(DataCloudCode.Synced); await Save(20); await Expect(DataCloudCode.Synced);
            await Launch("phone"); await Save(10);
        }
        [Test] public async Task ConflictKeepsBothUntilThePlayerChooses() {
            await TwoDevicesPlayApart();
            await Expect(DataCloudCode.NeedsSync, SyncMode.Background);
            Assert.That(prompts, Is.Zero);
            await Expect(DataCloudCode.ConflictPending);
            Assert.That(prompts, Is.EqualTo(1)); Assert.That(Level, Is.EqualTo(10)); Assert.That(cloud.Writes, Is.Zero);
        }
        [Test] public async Task ConflictDialogCanReadBothSaves() {
            await TwoDevicesPlayApart();
            int local = 0, remote = 0;
            answer = conflict => {
                Assert.That(conflict.ThisDevice.TryRead(key, out var mine)); local = mine.Level;
                Assert.That(conflict.Cloud[0].TryRead(key, out var theirs)); remote = theirs.Level;
                return DataCloudChoice.Later;
            };
            await Expect(DataCloudCode.ConflictPending);
            Assert.That((local, remote), Is.EqualTo((10, 20)));
        }
        [Test] public async Task ChoosingTheCloudReplacesThisDevice() {
            await TwoDevicesPlayApart(); answer = _ => DataCloudChoice.Cloud();
            await Expect(DataCloudCode.Synced);
            Assert.That(Level, Is.EqualTo(20)); Assert.That(await CloudLevel(), Is.EqualTo(20));
        }
        [Test] public async Task ChoosingThisDeviceReplacesTheCloud() {
            await TwoDevicesPlayApart(); answer = _ => DataCloudChoice.ThisDevice;
            await Expect(DataCloudCode.Synced);
            Assert.That(Level, Is.EqualTo(10)); Assert.That(await CloudLevel(), Is.EqualTo(10));
        }
        [Test] public async Task ChoiceMadeAtBootIsUploadedAtBoot() {
            await TwoDevicesPlayApart(); answer = _ => DataCloudChoice.ThisDevice;
            await Expect(DataCloudCode.Synced, SyncMode.Boot);
            Assert.That(await CloudLevel(), Is.EqualTo(10));
        }
        private async Task RacingCopy(int level) {
            var sealedCopy = sync.SealAsOtherDevice();
            await Save(level);
            cloud.PutFromOtherDevice(sealedCopy.filename, sealedCopy.player, sealedCopy.bytes, true);
        }
        [TestCase(true)] [TestCase(false)] public async Task CopiesKeptByThePlatformAreResolvedToOne(bool thisDevice) {
            SignIn("a"); await Launch("phone"); await Save(1); await Expect(DataCloudCode.Synced);
            await Save(2); await RacingCopy(3);
            int seen = 0;
            answer = conflict => {
                seen = conflict.Cloud.Count;
                if (thisDevice) return DataCloudChoice.ThisDevice;
                for (int i = 0; i < conflict.Cloud.Count; ++i) if (conflict.Cloud[i].TryRead(key, out var copy) && copy.Level == 2) return DataCloudChoice.Cloud(i);
                throw new InvalidOperationException("The other device's save is missing.");
            };
            await Expect(DataCloudCode.Synced);
            Assert.That(seen, Is.EqualTo(2)); Assert.That(prompts, Is.EqualTo(1));
            Assert.That(Level, Is.EqualTo(thisDevice ? 3 : 2)); Assert.That(await CloudLevel(), Is.EqualTo(thisDevice ? 3 : 2));
        }
        [Test] public async Task LostWriteReplyIsRecognizedAsUploaded() {
            SignIn("a"); await Launch("phone"); await Save(5);
            scenario = CloudScenario.WriteReplyLost; await Sync();
            scenario = CloudScenario.Online; await Expect(DataCloudCode.Synced);
            Assert.That(prompts, Is.Zero); Assert.That(await CloudLevel(), Is.EqualTo(5));
        }
        [Test] public async Task LostWriteReplyAfterARestartIsRecognizedAsUploaded() {
            SignIn("a"); await Launch("phone"); await Save(5);
            scenario = CloudScenario.WriteReplyLost; await Sync();
            scenario = CloudScenario.Online; await Launch("phone"); await Expect(DataCloudCode.Synced);
            Assert.That(prompts, Is.Zero); Assert.That(Level, Is.EqualTo(5)); Assert.That(await CloudLevel(), Is.EqualTo(5));
        }
        [Test] public async Task RefusedWriteIsReportedAndRetried() {
            SignIn("a"); await Launch("phone"); await Save(5);
            scenario = CloudScenario.WriteFails; await Expect(DataCloudCode.Unavailable);
            Assert.That(sync.State.HasUnsyncedProgress);
            scenario = CloudScenario.Online; await Frame(31);
            Assert.That(await CloudLevel(), Is.EqualTo(5));
        }
        [Test] public async Task RefusedWriteAndRestartDoesNotAskThePlayer() {
            SignIn("a"); await Launch("phone"); await Save(5);
            scenario = CloudScenario.WriteFails; await Sync();
            scenario = CloudScenario.Online; await Launch("phone"); await Save(6); await Expect(DataCloudCode.Synced);
            Assert.That(prompts, Is.Zero); Assert.That(await CloudLevel(), Is.EqualTo(6));
        }
        [Test] public async Task ProgressSavedDuringAnUploadIsUploadedNext() {
            SignIn("a"); await Launch("phone"); await Save(5);
            await Sync(SyncMode.Boot);
            bool saved = false;
            Task second = Task.CompletedTask;
            cloud.BeforeWrite = () => { if (!saved) { saved = true; second = Save(6); } };
            await Sync(); await second;
            Assert.That(Level, Is.EqualTo(6)); await Expect(DataCloudCode.Synced);
            Assert.That(prompts, Is.Zero); Assert.That(await CloudLevel(), Is.EqualTo(6));
        }
        [Test] public async Task OtherDeviceWritingFirstBecomesAConflictNotALoss() {
            SignIn("a"); await Launch("phone"); await Save(1); await Expect(DataCloudCode.Synced);
            var other = sync.SealAsOtherDevice();
            await Save(2);
            bool raced = false;
            cloud.BeforeWrite = () => { if (!raced) { raced = true; cloud.PutFromOtherDevice(other.filename, other.player, other.bytes, false); } };
            await Expect(DataCloudCode.ConflictPending);
            Assert.That(prompts, Is.EqualTo(1)); Assert.That(Level, Is.EqualTo(2));
        }
        [Test] public async Task SigningOutKeepsTheGameRunning() {
            SignIn("a"); await Launch("phone"); await Save(1); await Expect(DataCloudCode.Synced);
            SignIn(null); await Save(2);
            await Expect(DataCloudCode.NotSignedIn); Assert.That(Level, Is.EqualTo(2));
            SignIn("a"); await Expect(DataCloudCode.Synced);
            Assert.That(prompts, Is.Zero); Assert.That(await CloudLevel(), Is.EqualTo(2));
        }
        [Test] public async Task SigningInDuringPlayUploads() {
            SignIn(null); await Launch("phone"); await Save(8);
            Assert.That(sync.State.HasUnsyncedProgress);
            SignIn("a"); await Frame(1);
            Assert.That(sync.State.HasUnsyncedProgress, Is.False); Assert.That(await CloudLevel(), Is.EqualTo(8));
        }
        [Test] public async Task AnotherPlayersCloudSaveIsNeverOverwrittenSilently() {
            SignIn("b"); await Launch("tablet"); await Save(50); await Expect(DataCloudCode.Synced);
            SignIn("a"); await Launch("phone"); await Save(9); await Expect(DataCloudCode.Synced);
            SignIn("b"); await Frame(1);
            Assert.That(sync.State.NeedsSync); Assert.That(Level, Is.EqualTo(9), "A running game keeps its data until it asks.");
            await Expect(DataCloudCode.Synced); Assert.That(Level, Is.EqualTo(50)); Assert.That(prompts, Is.Zero);
            SignIn("a"); Assert.That(await CloudLevel(), Is.EqualTo(9), "Player a's cloud save must be untouched.");
        }
        [Test] public async Task AnotherPlayerDuringPlayAsksForOneRestartOnceTheCloudAnswers() {
            var restarts = 0;
            SignIn("a"); await Launch("phone"); sync.PlayerChanged += () => ++restarts;
            await Expect(DataCloudCode.Synced, SyncMode.Boot); await Save(9); await Frame(20);
            SignIn(null); await Frame(1); SignIn("a"); await Frame(1);
            Assert.That(restarts, Is.Zero, "Signing out, or in again as the same player, changes nothing.");
            SignIn("b"); scenario = CloudScenario.Offline; await Frame(1);
            Assert.That(restarts, Is.Zero, "The restart could not open this player's save.");
            scenario = CloudScenario.Online; await Frame(700); await Frame(700);
            Assert.That(restarts, Is.EqualTo(1)); Assert.That(sync.State.NeedsSync); Assert.That(Level, Is.EqualTo(9));
        }
        [Test] public async Task RestartThatCouldNotSwitchIsNotAskedForAgain() {
            SignIn("a"); await Launch("phone"); await Save(9); await Expect(DataCloudCode.Synced);
            var restarts = 0;
            SignIn("b"); await Launch("phone"); sync.PlayerChanged += () => ++restarts;
            scenario = CloudScenario.Offline; Assert.That((await Sync(SyncMode.Boot)).IsSuccess, Is.False);
            scenario = CloudScenario.Online; await Frame(700); await Frame(700);
            Assert.That(restarts, Is.Zero); Assert.That(Level, Is.EqualTo(9));
        }
        [Test] public async Task PlayerWithoutACloudSaveStartsNewAndTheOtherPlayerFindsEverythingAgain() {
            SignIn("a"); await Launch("phone"); await Save(9); await Expect(DataCloudCode.Synced);
            SignIn(null); await Save(10); // Signed out, still player a's progress.
            SignIn("b"); await Expect(DataCloudCode.Synced); Assert.That(Level, Is.Zero);
            await Save(2); await Expect(DataCloudCode.Synced);
            SignIn("a"); await Launch("phone"); await Expect(DataCloudCode.UploadPending, SyncMode.Boot);
            Assert.That(Level, Is.EqualTo(10)); Assert.That(prompts, Is.Zero);
            await Expect(DataCloudCode.Synced); Assert.That(await CloudLevel(), Is.EqualTo(10));
            SignIn("b"); Assert.That(await CloudLevel(), Is.EqualTo(2));
        }
        [Test] public async Task PlayerWhoseCloudCannotBeReadDoesNotGetANewGame() {
            SignIn("a"); await Launch("phone"); await Save(9); await Expect(DataCloudCode.Synced);
            SignIn("b"); scenario = CloudScenario.Offline;
            Assert.That((await Sync()).IsSuccess, Is.False); Assert.That(Level, Is.EqualTo(9));
            scenario = CloudScenario.Online; await Expect(DataCloudCode.Synced); Assert.That(Level, Is.Zero);
        }
        [Test] public async Task ProgressThatNeverSyncedMayGoToTheNextPlayer() {
            SignIn("a"); await Launch("tablet"); await Save(50); await Expect(DataCloudCode.Synced);
            SignIn(null); await Launch("phone"); await Save(3);
            SignIn("a"); await Expect(DataCloudCode.ConflictPending); Assert.That(Level, Is.EqualTo(3));
            SignIn("b"); await Expect(DataCloudCode.Synced); Assert.That(prompts, Is.EqualTo(1));
            Assert.That(Level, Is.EqualTo(3)); Assert.That(await CloudLevel(), Is.EqualTo(3));
            SignIn("a"); Assert.That(await CloudLevel(), Is.EqualTo(50));
        }
        [Test] public async Task PlayerChangingDuringTheWriteDoesNotReachTheOtherPlayer() {
            SignIn("a"); await Launch("phone"); await Save(9); await Sync(SyncMode.Boot);
            cloud.BeforeWrite = () => { if (player == "a") SignIn("b"); };
            Assert.That((await Sync()).IsSuccess, Is.False);
            await Launch("reader"); await Expect(DataCloudCode.Synced); Assert.That(cloud.Writes, Is.Zero); Assert.That(Level, Is.Zero);
        }
        [Test] public async Task DamagedCloudSaveIsNeverOverwritten() {
            SignIn("a"); await Launch("phone"); await Save(1); await Expect(DataCloudCode.Synced);
            string file = Directory.GetFiles(Path.Combine(root, "cloud"), "*.save", SearchOption.AllDirectories).Single();
            byte[] damaged = File.ReadAllBytes(file); damaged[damaged.Length / 2] ^= 1; File.WriteAllBytes(file, damaged);
            await Save(2);
            await Expect(DataCloudCode.InvalidCloudSave); await Frame(700);
            Assert.That(File.ReadAllBytes(file), Is.EqualTo(damaged)); Assert.That(Level, Is.EqualTo(2));
        }
        [Test] public async Task FailuresAreRetriedLessAndLessOften() {
            SignIn("a"); scenario = CloudScenario.Offline; await Launch("phone"); await Save(1);
            await Frame(11); Assert.That(cloud.Reads, Is.EqualTo(1));
            // The platform object is replaced only when the account opens again.
            int Count() => cloud.Reads;
            int before = Count(); await Frame(29); Assert.That(Count(), Is.EqualTo(before));
            await Frame(2); Assert.That(Count(), Is.EqualTo(before + 1));
            await Frame(31); Assert.That(Count(), Is.EqualTo(before + 1));
            await Frame(30); Assert.That(Count(), Is.EqualTo(before + 2));
        }
        [Test] public async Task StoppingEndsARunningSync() {
            SignIn("a"); await Launch("phone"); await Save(1); scenario = CloudScenario.NoAnswer;
            var running = Sync(); await Task.Yield();
            sync.Dispose();
            var first = await Task.WhenAny(running, Task.Delay(3000));
            Assert.That(first, Is.SameAs(running)); Assert.That((await running).Code, Is.EqualTo(DataCloudCode.SessionChanged));
            Assert.That(Level, Is.EqualTo(1));
        }
        [Test] public async Task CancelingTheCallerCancelsOnlyThatCall() {
            SignIn("a"); await Launch("phone"); await Save(1); scenario = CloudScenario.NoAnswer;
            using var stop = new CancellationTokenSource();
            var running = sync.SyncAsync(SyncMode.Full, null, stop.Token); await Task.Yield();
            stop.Cancel();
            try { await running; Assert.Fail("The call must be canceled."); } catch (OperationCanceledException) { }
            scenario = CloudScenario.Online; await Expect(DataCloudCode.Synced);
        }
    }
}