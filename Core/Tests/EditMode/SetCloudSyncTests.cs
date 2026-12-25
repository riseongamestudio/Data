using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace RiseOn.Data.Tests {
    // What Data.Cloud relies on: the plan for each pair of local and cloud save, applied to a real store.
    public sealed class SetCloudSyncTests {
        public sealed class Model { public int Coins; }
        private class Provider : IConditionalSetProvider {
            internal int Writes;
            internal SetReply Reply = SetReply.SdkAccepted;
            internal Exception Error;
            internal bool Rejected;
            internal SetCloudSync.Request Last;
            public Task<SetReply> CompareAndWriteAsync(SetCloudSync.Request request) {
                Writes++; Last = request;
                return Error == null ? Task.FromResult(Reply) : Task.FromException<SetReply>(Error);
            }
            public Task<bool> PermanentlyRejectedAsync(string owner, Guid attempt, SetHead payload) => Task.FromResult(Rejected);
        }
        private sealed class Platform : Provider, IConditionalSetBranchProvider, ISetAppliedReadback {
            internal byte[] Applied;
            public Task<SetReply> CompareBranchesAndWriteAsync(SetCloudSync.Request request) => CompareAndWriteAsync(request);
            public Task<byte[]> ReadAppliedAsync(string owner, Guid attempt, SetHead payload, int byteLimit) => Task.FromResult(Applied);
        }
        private sealed class OwnerContext : SynchronizationContext {
            private readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
            public override void Post(SendOrPostCallback callback, object state) => queue.Add(() => callback(state));
            internal T Complete<T>(Task<T> task) {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!task.IsCompleted) {
                    if (watch.Elapsed.TotalSeconds > 10) throw new TimeoutException("The owned work did not finish.");
                    if (queue.TryTake(out var work, 5)) work();
                }
                return task.GetAwaiter().GetResult();
            }
        }

        private readonly DataKey<Model> key = new DataKey<Model>(new Guid("66666666-6666-6666-6666-666666666666"), "PlanProgress", 1);
        private readonly List<SetCloudSync.Actor> actors = new List<SetCloudSync.Actor>();
        private readonly List<SaveSetStore> stores = new List<SaveSetStore>();
        private SynchronizationContext previous;
        private OwnerContext context;
        private Platform platform;
        private SetCloudSync.Actor actor;
        private SaveSetStore store;
        private SaveSetCodec codec;
        private string root;

        [SetUp] public void SetUp() {
            previous = SynchronizationContext.Current;
            context = new OwnerContext(); SynchronizationContext.SetSynchronizationContext(context);
            root = Path.GetFullPath("SetCloudSync-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            codec = DataTestFixture.PortableCodec();
            platform = new Platform();
            store = Open();
            actor = Connect(platform);
        }
        [TearDown] public void TearDown() {
            SynchronizationContext.SetSynchronizationContext(context);
            try { foreach (var opened in stores) context.Complete(opened.CloseAsync()); }
            finally {
                foreach (var made in actors) made.Dispose();
                codec.Dispose();
                stores.Clear(); actors.Clear();
                SynchronizationContext.SetSynchronizationContext(previous);
                Directory.Delete(root, true);
            }
        }
        // An empty folder gives the defaults of a new install.
        private SaveSetStore Open() {
            var catalog = new SaveSetCatalog();
            catalog.Add(key, () => new Model());
            var opened = new SaveSetStore(new SaveSetFile(root, codec, new StoreFiles()), catalog);
            stores.Add(opened);
            if (context.Complete(opened.OpenAsync()).Code == DataCode.RecoveryRequired)
                Assert.IsTrue(context.Complete(opened.RecoverDefaultsAsync()).IsSuccess);
            return opened;
        }
        private SetCloudSync.Actor Account(IConditionalSetProvider provider, string name = "synthetic/account-A", int budget = 65536) {
            var made = new SetCloudSync.Actor(Encoding.UTF8.GetBytes(name), DataTestFixture.SyntheticMaterial(),
                new Guid(DataTestFixture.SyntheticGameId), new Guid(DataTestFixture.SyntheticKeyId), budget, provider);
            actors.Add(made);
            return made;
        }
        private SetCloudSync.Actor Connect(IConditionalSetProvider provider, string name = "synthetic/account-A", int budget = 65536) {
            var made = Account(provider, name, budget);
            store.Cloud.ReplaceActor(made);
            return made;
        }
        private void Apply(SetCloudSync.Decision decision) {
            var result = context.Complete(store.ApplyCloudAsync(decision));
            Assert.IsTrue(result.IsSuccess, result.ToString());
        }
        private void Play(int coins) {
            var result = context.Complete(store.SaveAsync(key, new Model { Coins = coins }, store.Load(key).Version));
            Assert.IsTrue(result.IsSuccess, result.ToString());
        }
        private int Coins() => store.Load(key).Value.Coins;
        private SetCloudBook Book() => SetCloudBook.Read(store.Current.Book);
        private byte[] Wire(int coins, Guid version = default) => actor.Codec.Seal(new SaveSet(version == default ? Guid.NewGuid() : version, 2,
            new[] { new SavePart(key.Id, 1, Encoding.UTF8.GetBytes("{\"Coins\":" + coins + "}")) }, Array.Empty<byte>()));
        private SetCloudSync.Remote Read(SetReadKind kind, byte[] data = null, byte[][] branches = null, string cloudState = "state-1") =>
            context.Complete(store.Cloud.FinishBranchesAsync(store.Cloud.BeginRead(), kind, cloudState, data, branches));
        private SetCloudSync.Remote Absent() => Read(SetReadKind.ConfirmedAbsent);
        private SetCloudSync.Remote Single(byte[] data) => Read(SetReadKind.Single, data);
        private SetCloudSync.Decision Plan(SetCloudSync.Remote remote) => context.Complete(store.Cloud.PlanAsync(store.Current, remote));
        private SetSyncStep Dispatch(SetCloudSync.Decision plan, SetCloudSync.Remote remote) => context.Complete(store.DispatchPendingAsync(plan, remote));
        private SetCloudSync.Decision Upload() {
            var remote = Absent();
            var plan = Plan(remote);
            Assert.AreEqual(SetSyncStep.Upload, plan.Step);
            Apply(plan);
            Dispatch(plan, remote);
            return plan;
        }

        [Test] public void SavedProgressUploadsAndIsAcknowledgedByTheNextRead() {
            Assert.AreEqual(SetSyncStep.Ready, Plan(Absent()).Step, "Untouched defaults are never uploaded.");
            Play(3);
            Upload();
            Assert.AreEqual(1, platform.Writes);
            Assert.IsFalse(Book().Pending.Empty, "Acceptance alone does not settle an upload.");
            var plan = Plan(Single(platform.Last.Bytes));
            Assert.AreEqual(SetSyncStep.Acknowledge, plan.Step);
            Apply(plan);
            Assert.IsFalse(Book().Dirty(store.Current));
            Assert.AreEqual(SetSyncStep.Ready, Plan(Single(platform.Last.Bytes)).Step);
        }

        [Test] public void UntouchedDefaultsTakeTheCloudSaveWithoutAsking() {
            var plan = Plan(Single(Wire(5)));
            Assert.AreEqual(SetSyncStep.Download, plan.Step);
            Apply(plan);
            Assert.AreEqual(5, Coins());
            Assert.AreEqual(0, platform.Writes);
        }

        [TestCase(true), TestCase(false)]
        public void DifferentProgressWaitsForAChoice(bool keepLocal) {
            Play(3);
            var cloud = Wire(9);
            var conflict = Plan(Single(cloud));
            Assert.AreEqual(SetSyncStep.Conflict, conflict.Step);
            var fresh = Single(cloud);
            Assert.AreEqual(SetSyncStep.Deferred, store.Cloud.Resolve(conflict, store.Current, fresh, SetChoice.Defer).Step);
            var choice = store.Cloud.Resolve(conflict, store.Current, fresh, keepLocal ? SetChoice.KeepLocal : SetChoice.TakeRemote);
            Assert.AreEqual(keepLocal ? SetSyncStep.Rebase : SetSyncStep.Download, choice.Step);
            Apply(choice);
            Assert.AreEqual(keepLocal ? 3 : 9, Coins());
            if (keepLocal) Assert.AreEqual(SetSyncStep.Upload, Plan(Single(cloud)).Step);
        }

        [TestCase(true), TestCase(false)]
        public void ChoiceAboutAnOldStateIsStale(bool localChanged) {
            Play(3);
            var cloud = Wire(9);
            var conflict = Plan(Single(cloud));
            if (localChanged) Play(4);
            var fresh = Single(localChanged ? cloud : Wire(11));
            Assert.AreEqual(SetSyncStep.Stale, store.Cloud.Resolve(conflict, store.Current, fresh, SetChoice.TakeRemote).Step);
            Assert.AreEqual(localChanged ? 4 : 3, Coins());
        }

        private DataCode Switch(bool mayStartNew = true) => context.Complete(store.SwitchAccountAsync(actor.Owner, () => Task.FromResult(mayStartNew))).Code;
        [Test] public void SaveOfAnotherAccountWaitsAsideUntilThatAccountReturns() {
            var first = actor;
            Play(3);
            Assert.IsNull(SetCloudBook.OwnerOf(store.Current), "Signing in alone gives the save to nobody.");
            Upload();
            Play(4);
            actor = Connect(platform, "synthetic/account-B");
            Assert.AreEqual(SetSyncStep.Foreign, Plan(Absent()).Step);
            Assert.AreEqual(DataCode.RecoveryRequired, Switch(mayStartNew: false)); Assert.AreEqual(4, Coins());
            Assert.AreEqual(DataCode.CommittedLocal, Switch()); Assert.AreEqual(0, Coins());
            Assert.AreEqual(actor.Owner, Book().Owner);
            Play(8);
            actor = Connect(platform, "synthetic/account-A");
            Assert.AreEqual(first.Owner, actor.Owner);
            store = Reopen();
            Assert.AreEqual(8, Coins()); store.Cloud.ReplaceActor(actor = Account(platform));
            Assert.AreEqual(DataCode.CommittedLocal, Switch(mayStartNew: false)); Assert.AreEqual(4, Coins());
            Assert.IsFalse(Book().Pending.Empty, "What the account had not finished uploading is still known.");
        }
        private SaveSetStore Reopen() { Assert.IsTrue(context.Complete(store.CloseAsync()).IsSuccess); stores.Remove(store); return Open(); }
        [Test] public void SwitchThatCannotPutTheOldSaveAsideChangesNothing() {
            Play(3); Upload();
            Directory.CreateDirectory(Path.Combine(root, "save-set.data." + BitConverter.ToString(Convert.FromBase64String(actor.Owner), 0, 16).Replace("-", "").ToLowerInvariant()));
            actor = Connect(platform, "synthetic/account-B");
            Assert.AreEqual(DataCode.WriteFailed, Switch()); Assert.AreEqual(3, Coins()); Assert.AreNotEqual(actor.Owner, Book().Owner);
        }

        [Test] public void UnknownReadIsRetried() {
            Assert.AreEqual(SetSyncStep.Retry, Plan(Read(SetReadKind.Unknown, cloudState: null)).Step);
        }

        [Test] public void SameVersionWithOtherContentIsInvalid() {
            Play(3);
            Assert.AreEqual(SetSyncStep.Invalid, Plan(Single(Wire(99, store.Current.Version))).Step);
            var branches = new[] { Wire(99, store.Current.Version), Wire(7) };
            var conflict = Plan(Read(SetReadKind.NativeConflict, branches: branches));
            var fresh = Read(SetReadKind.NativeConflict, branches: branches);
            Assert.AreEqual(SetSyncStep.Invalid, context.Complete(store.Cloud.ResolveBranchesAsync(conflict, store.Current, fresh, SetChoice.TakeRemote, 0)).Step);
        }

        [Test] public void ReadOfAReplacedSessionIsStale() {
            var remote = Absent();
            Connect(platform);
            Assert.AreEqual(SetSyncStep.Stale, Plan(remote).Step);
        }

        [Test] public void UnsettledUploadStaysPendingAfterARestartUntilProvenRejected() {
            Play(3);
            Upload();
            var attempt = Book().Attempt;
            context.Complete(store.CloseAsync());
            store = Open();
            actor = Connect(platform);
            Assert.AreEqual(attempt, Book().Attempt);
            var remote = Absent();
            Assert.AreEqual(SetSyncStep.Uncertain, Plan(remote).Step);
            Assert.AreEqual(SetSyncStep.Uncertain, context.Complete(store.Cloud.ResolveRejectionAsync(store.Current, remote)).Step);
            platform.Rejected = true;
            remote = Absent();
            var rejected = context.Complete(store.Cloud.ResolveRejectionAsync(store.Current, remote));
            Assert.AreEqual(SetSyncStep.Rejected, rejected.Step);
            Apply(rejected);
            Assert.AreEqual(SetSyncStep.Upload, Plan(Absent()).Step);
            Assert.AreEqual(1, platform.Writes, "Planning never writes.");
        }

        [Test] public void ReadbackSettlesAnUploadAnotherDeviceReplaced() {
            Play(3);
            Upload();
            platform.Applied = platform.Last.Bytes;
            var remote = Single(Wire(9));
            Assert.AreEqual(SetSyncStep.Uncertain, Plan(remote).Step);
            var settled = context.Complete(store.Cloud.ResolveRejectionAsync(store.Current, remote));
            Assert.AreEqual(SetSyncStep.Reconciled, settled.Step);
            Apply(settled);
            Assert.IsTrue(Book().Pending.Empty);
            Assert.AreEqual(3, Coins());
        }

        [Test] public void RefusedAndFailedWritesAreReportedApart() {
            Play(3);
            var remote = Absent();
            var plan = Plan(remote);
            Apply(plan);
            platform.Reply = SetReply.TerminalNotApplied;
            Assert.AreEqual(SetSyncStep.Rejected, Dispatch(plan, remote));
            Assert.AreEqual(SetSyncStep.Stale, Dispatch(plan, remote), "A plan is dispatched once.");

            actor = Connect(platform, "synthetic/account-B");
            Assert.AreEqual(DataCode.CommittedLocal, Switch());
            Play(4);
            remote = Absent();
            plan = Plan(remote);
            Apply(plan);
            platform.Error = new IOException("synthetic");
            Assert.AreEqual(SetSyncStep.Uncertain, Dispatch(plan, remote));
            Assert.AreSame(platform.Error, plan.DispatchError);
        }

        [Test] public void SaveOverTheCloudLimitIsNotUploaded() {
            actor = Connect(platform, budget: 123);
            Play(3);
            Assert.AreEqual(SetSyncStep.TooLarge, Plan(Absent()).Step);
        }

        [Test] public void ReaderWithoutAWriterDownloadsButCannotUpload() {
            actor = Connect(null);
            var download = Plan(Single(Wire(5)));
            Assert.AreEqual(SetSyncStep.Download, download.Step);
            Apply(download);
            Play(6);
            Assert.AreEqual(SetSyncStep.Unsupported, Plan(Absent()).Step);
        }

        [Test] public void ConflictCopiesNeedAWriterThatCanReplaceThem() {
            actor = Connect(new Provider());
            var branches = new[] { Wire(7), Wire(9) };
            Assert.AreEqual(SetSyncStep.Unsupported, Plan(Read(SetReadKind.NativeConflict, branches: branches)).Step);
        }

        [TestCase(true), TestCase(false)]
        public void ConflictCopiesAreReplacedByTheChosenOne(bool keepLocal) {
            Play(3);
            var branches = new[] { Wire(7), Wire(9) };
            var conflict = Plan(Read(SetReadKind.NativeConflict, branches: branches));
            Assert.AreEqual(SetSyncStep.Conflict, conflict.Step);
            var fresh = Read(SetReadKind.NativeConflict, branches: branches);
            CollectionAssert.AreEqual(new string[2], store.Cloud.ConflictIssues(fresh));
            var upload = context.Complete(store.Cloud.ResolveBranchesAsync(conflict, store.Current, fresh,
                keepLocal ? SetChoice.KeepLocal : SetChoice.TakeRemote, 1));
            Assert.AreEqual(SetSyncStep.Upload, upload.Step);
            Apply(upload);
            Assert.AreEqual(3, Coins(), "Nothing is imported before the cloud holds the choice.");
            Dispatch(upload, fresh);
            var settled = Plan(Single(platform.Last.Bytes));
            Assert.AreEqual(keepLocal ? SetSyncStep.Acknowledge : SetSyncStep.Download, settled.Step);
            Apply(settled);
            Assert.AreEqual(keepLocal ? 3 : 9, Coins());
        }

        [Test] public void DamagedCopyIsReportedAndCannotBeChosen() {
            Play(3);
            var branches = new[] { Wire(7), new byte[] { 1 } };
            var conflict = Plan(Read(SetReadKind.NativeConflict, branches: branches));
            var fresh = Read(SetReadKind.NativeConflict, branches: branches);
            var issues = store.Cloud.ConflictIssues(fresh);
            Assert.IsNull(issues[0]);
            Assert.IsNotNull(issues[1]);
            Assert.AreEqual(SetSyncStep.Invalid, context.Complete(store.Cloud.ResolveBranchesAsync(conflict, store.Current, fresh, SetChoice.TakeRemote, 1)).Step);
        }

        [Test] public void CopiesThatChangedWhileChoosingAreStale() {
            Play(3);
            var first = Wire(7);
            var conflict = Plan(Read(SetReadKind.NativeConflict, branches: new[] { first, Wire(9) }));
            var fresh = Read(SetReadKind.NativeConflict, branches: new[] { first, Wire(11) });
            Assert.AreEqual(SetSyncStep.Stale, context.Complete(store.Cloud.ResolveBranchesAsync(conflict, store.Current, fresh, SetChoice.KeepLocal, -1)).Step);
        }

        [Test] public void CopiesOverTheLimitTogetherAreRefused() {
            var branches = new[] { Wire(7), Wire(9) };
            actor = Connect(platform, budget: branches[0].Length + 1);
            Assert.Throws<InvalidDataException>(() => Read(SetReadKind.NativeConflict, branches: branches));
        }

        [Test] public void ReadOwnsItsBuffers() {
            var branches = new[] { Wire(7), Wire(9) };
            var work = store.Cloud.FinishBranchesAsync(store.Cloud.BeginRead(), SetReadKind.NativeConflict, "state-1", null, branches);
            Array.Clear(branches[0], 0, branches[0].Length);
            branches[1] = null;
            var remote = context.Complete(work);
            CollectionAssert.AreEqual(new string[2], store.Cloud.ConflictIssues(remote));
        }
    }
}