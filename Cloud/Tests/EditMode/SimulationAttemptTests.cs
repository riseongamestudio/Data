﻿using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RiseOn.Auth;

namespace RiseOn.Data.Cloud.Tests {
    public sealed class SimulationAttemptTests {
        private sealed class Fixture : IDisposable {
            internal readonly WholeSetSimulation Endpoint;
            internal readonly RecoveryBinding Binding;
            internal string Principal = "synthetic-provider-account";
            internal string Scenario = "Online";
            private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            private readonly FieldInfo initial = typeof(AuthSdk).GetField("initial", Hidden);
            private readonly FieldInfo session = typeof(AuthSdk).GetField("session", Hidden);
            private readonly object savedInitial, savedSession;
            internal Fixture() {
                savedInitial = initial.GetValue(null); savedSession = session.GetValue(null);
                session.SetValue(null, null);
                var player = AuthPlayer.FromPlatformId(AuthPlatform.Android, "synthetic-player", 37);
                var state = (AuthState)Activator.CreateInstance(typeof(AuthState), BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object[] { AuthStatus.SignedIn, AuthPlatform.Android, player, null, 37L, 1L }, null);
                initial.SetValue(null, state);
                Endpoint = new WholeSetSimulation(() => Principal, () => Scenario);
                Binding = Endpoint.Bind(state, Enumerable.Range(1,32).Select(x => (byte)x).ToArray(),
                    new Guid("aadc0000-0000-0000-0000-000000000003"), new Guid("aadc0000-0000-0000-0000-000000000004"), 100000);
            }
            internal async Task<SetCloudSync.Remote> Read() {
                var read = await Endpoint.ReadAsync(Binding.Actor.Owner, 100000, CancellationToken.None);
                return new SetCloudSync.Remote(new SetCloudSync.Ticket(Binding.Actor), read.Kind, read.Context, read.Data);
            }
            internal SetCloudSync.Request Request(SetCloudSync.Remote seen) {
                var value = new SaveSet(Guid.NewGuid(), 1, Array.Empty<SavePart>(), Array.Empty<byte>());
                var bytes = Binding.Actor.Codec.Seal(value);
                var pending = SetCloudBook.Bind(Binding.Actor.Owner).Prepare(new SetHead(value.Version, SetHead.Hash(bytes)));
                return new SetCloudSync.Request(seen, pending, bytes);
            }
            internal Task<bool> Rejected(SetCloudSync.Request r) => Endpoint.PermanentlyRejectedAsync(r.Owner, r.Attempt, r.Payload);
            public void Dispose() {
                Binding.Actor.Dispose(); Endpoint.Dispose(); initial.SetValue(null, savedInitial); session.SetValue(null, savedSession);
            }
        }
        [Test] public async Task AppliedReplayDoesNotManufacturePermanentRejection() {
            using var f = new Fixture(); var r = f.Request(await f.Read());
            Assert.That(await f.Endpoint.CompareAndWriteAsync(r), Is.EqualTo(SetReply.SdkAccepted));
            Assert.That(await f.Endpoint.CompareAndWriteAsync(r), Is.EqualTo(SetReply.SdkAccepted));
            Assert.That(await f.Rejected(r), Is.False); Assert.That(f.Endpoint.Writes, Is.EqualTo(1));
        }
        [Test] public async Task AppliedReplayAfterNewHeadDoesNotOverwriteOrBecomeRejected() {
            using var f = new Fixture(); var first = f.Request(await f.Read());
            await f.Endpoint.CompareAndWriteAsync(first); var second = f.Request(await f.Read());
            await f.Endpoint.CompareAndWriteAsync(second);
            var reply = await f.Endpoint.CompareAndWriteAsync(first);
            Assert.That(await f.Rejected(first), Is.False);
            Assert.That(reply, Is.EqualTo(SetReply.SdkAccepted)); Assert.That(f.Endpoint.Writes, Is.EqualTo(2));
            Assert.That((await f.Read()).Head, Is.EqualTo(second.Payload));
        }
        [Test] public async Task PermanentProofBindsExactPayloadAndOwner() {
            using var f = new Fixture(); var r = f.Request(await f.Read()); f.Scenario = "Quota";
            Assert.That(await f.Endpoint.CompareAndWriteAsync(r), Is.EqualTo(SetReply.TerminalNotApplied));
            Assert.That(await f.Rejected(r), Is.True);
            Assert.That(await f.Endpoint.PermanentlyRejectedAsync(r.Owner, r.Attempt, default), Is.False);
            var wrong = new SetHead(r.Payload.Id, SetHead.Hash(new byte[] { 99 }));
            Assert.That(await f.Endpoint.PermanentlyRejectedAsync(r.Owner, r.Attempt, wrong), Is.False);
            Assert.That(await f.Endpoint.PermanentlyRejectedAsync(r.Owner, Guid.NewGuid(), r.Payload), Is.False);
            // A second authorized account with the same attempt has no rejection record.
            var state = AuthSdk.State; f.Principal = "second-synthetic-account";
            using var actor = f.Endpoint.Bind(state, new byte[32], Guid.NewGuid(), Guid.NewGuid(), 100000).Actor;
            Assert.That(await f.Endpoint.PermanentlyRejectedAsync(actor.Owner, r.Attempt, r.Payload), Is.False);
        }
        [Test] public async Task RejectedAttemptNeverWritesAfterConditionsRecover() {
            using var f = new Fixture(); var r = f.Request(await f.Read()); f.Scenario = "Quota";
            await f.Endpoint.CompareAndWriteAsync(r); f.Scenario = "Online";
            Assert.That(await f.Endpoint.CompareAndWriteAsync(r), Is.EqualTo(SetReply.TerminalNotApplied));
            Assert.That(await f.Rejected(r), Is.True); Assert.That(f.Endpoint.Writes, Is.Zero);
        }
        [Test] public async Task UnknownAfterApplyRemainsAppliedOnReplay() {
            using var f = new Fixture(); var r = f.Request(await f.Read()); f.Scenario = "UnknownAfterWrite";
            Assert.That(await f.Endpoint.CompareAndWriteAsync(r), Is.EqualTo(SetReply.Unknown));
            Assert.That((await f.Read()).Head, Is.EqualTo(r.Payload));
            await f.Endpoint.CompareAndWriteAsync(r);
            Assert.That(await f.Rejected(r), Is.False); Assert.That(f.Endpoint.Writes, Is.EqualTo(1));
        }
        [Test] public async Task CompetingCreatesCompareAtOneSerializationPoint() {
            using var f = new Fixture(); var absent = await f.Read();
            var a=f.Request(absent); var b=f.Request(absent);
            var replies = await Task.WhenAll(Task.Run(() => f.Endpoint.CompareAndWriteAsync(a)), Task.Run(() => f.Endpoint.CompareAndWriteAsync(b)));
            Assert.That(replies.Count(x => x == SetReply.SdkAccepted), Is.EqualTo(1));
            Assert.That(replies.Count(x => x == SetReply.TerminalNotApplied), Is.EqualTo(1));
            Assert.That(f.Endpoint.Writes, Is.EqualTo(1));
            var loser=replies[0]==SetReply.TerminalNotApplied?a:b;
            Assert.That(await f.Rejected(loser), Is.True);
        }
        [Test] public async Task HeadRaceFencesAttemptWithoutOverwrite() {
            using var f = new Fixture(); var r=f.Request(await f.Read()); var competing=f.Request(await f.Read());
            f.Endpoint.Seed(r.Owner, competing.Bytes, competing.Payload);
            Assert.That(await f.Endpoint.CompareAndWriteAsync(r), Is.EqualTo(SetReply.TerminalNotApplied));
            Assert.That(await f.Rejected(r), Is.True); Assert.That(f.Endpoint.Writes, Is.Zero);
            Assert.That((await f.Read()).Head, Is.EqualTo(competing.Payload));
        }
        [Test] public async Task PrincipalChangeAtCompareBoundaryCannotWrite() {
            using var f = new Fixture(); var r=f.Request(await f.Read());
            f.Endpoint.BeforeCompare=()=>f.Principal="different-account";
            Assert.ThrowsAsync<InvalidOperationException>(async ()=>await f.Endpoint.CompareAndWriteAsync(r));
            Assert.That(f.Endpoint.Writes, Is.Zero);
        }
    }
}