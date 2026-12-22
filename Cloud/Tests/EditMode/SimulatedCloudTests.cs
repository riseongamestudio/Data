using System;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using RiseOn.Data.Cloud.Editor;

namespace RiseOn.Data.Cloud.Tests {
    // The sync tests are only as good as these rules, which follow the platforms' own.
    public sealed class SimulatedCloudTests {
        private const string Name = "save", Player = "player-a";
        private string folder, signedIn;
        private CloudScenario scenario;
        private SimulatedCloud cloud;

        [SetUp] public void SetUp() {
            folder = Path.Combine(Path.GetTempPath(), "RiseOnSimulatedCloud", Guid.NewGuid().ToString("N"));
            signedIn = Player;
            scenario = CloudScenario.Online;
            cloud = new SimulatedCloud(() => signedIn, () => scenario, folder);
        }
        [TearDown] public void TearDown() {
            cloud.Dispose();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        private Task<RemoteRead> Read() => cloud.ReadAsync(Name, Player);
        private async Task Write(byte value) => await cloud.WriteAsync(Name, new[] { value }, (await Read()).context, Player);

        [Test] public async Task WriteNamesTheStateItReplaces() {
            var seen = (await Read()).context;
            await Write(1);
            var fault = Assert.ThrowsAsync<CloudFault>(async () => await cloud.WriteAsync(Name, new byte[] { 2 }, seen, Player));
            Assert.AreEqual(DataCloudCode.SessionChanged, fault.code);
            Assert.AreEqual(1, (await Read()).copies[0].bytes[0]);
            Assert.AreEqual(1, cloud.Writes);
        }
        [Test] public async Task DevicesThatRaceLeaveTwoCopiesAndOneWriteReplacesBoth() {
            await Write(1);
            cloud.PutFromOtherDevice(Name, Player, new byte[] { 2 }, racing: true);
            Assert.AreEqual(2, (await Read()).copies.Count);
            await Write(3);
            var copies = (await Read()).copies;
            Assert.AreEqual(1, copies.Count);
            Assert.AreEqual(3, copies[0].bytes[0]);
        }
        [Test] public async Task LaterWriteOfAnotherDeviceReplacesTheSaveAndIsAnnounced() {
            var changes = 0;
            cloud.Changed += () => changes++;
            await Write(1);
            cloud.PutFromOtherDevice(Name, Player, new byte[] { 2 }, racing: false);
            var copies = (await Read()).copies;
            Assert.AreEqual(1, copies.Count);
            Assert.AreEqual(2, copies[0].bytes[0]);
            Assert.AreEqual(1, changes);
        }
        [Test] public async Task PlayerChangeKeepsSavesApartAndStopsTheWrite() {
            await Write(1);
            var seen = (await Read()).context;
            signedIn = "player-b";
            Assert.IsEmpty((await cloud.ReadAsync(Name, signedIn)).copies);
            var fault = Assert.ThrowsAsync<CloudFault>(async () => await cloud.WriteAsync(Name, new byte[] { 2 }, seen, Player));
            Assert.AreEqual(DataCloudCode.SessionChanged, fault.code);
        }
        [TestCase(true), TestCase(false)]
        public async Task FailedWriteSaysWhetherItReachedTheCloud(bool replyLost) {
            await Write(1);
            var seen = (await Read()).context;
            scenario = replyLost ? CloudScenario.WriteReplyLost : CloudScenario.WriteFails;
            var fault = Assert.ThrowsAsync<CloudFault>(async () => await cloud.WriteAsync(Name, new byte[] { 2 }, seen, Player));
            Assert.AreEqual(replyLost, fault.dispatched);
            scenario = CloudScenario.Online;
            Assert.AreEqual(replyLost ? 2 : 1, (await Read()).copies[0].bytes[0]);
        }
        [Test] public void OfflineAnswersNothing() {
            scenario = CloudScenario.Offline;
            var fault = Assert.ThrowsAsync<CloudFault>(async () => await Read());
            Assert.AreEqual(DataCloudCode.Offline, fault.code);
        }
    }
}