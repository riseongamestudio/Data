﻿using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Auth;

namespace RiseOn.Data.Cloud.Tests {
    // Test-only atomic endpoint. Stock platform writes are never treated as CAS.
    // Reflection reaches the existing trusted composition seam, not account validation.
    // The emitted adapter uses Core's existing test friend name solely to implement its
    // internal transport interfaces. All policy, crypto, recovery and writer work is real.
    internal sealed class ConditionalCloudFixture : IDisposable {
        internal const BindingFlags Hidden = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        internal sealed class OwnerPump : SynchronizationContext {
            private readonly BlockingCollection<Action> queue = new();
            public override void Post(SendOrPostCallback cb, object state) => queue.Add(() => cb(state));
            internal void Run(Task task) {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (!task.IsCompleted) {
                    if (timer.Elapsed.TotalSeconds > 8) throw new TimeoutException("CloudSync owner pump: operation did not complete.");
                    if (queue.TryTake(out var next, 5)) next();
                }
                task.GetAwaiter().GetResult();
            }
            internal T Run<T>(Task<T> task) { Run((Task)task); return task.GetAwaiter().GetResult(); }
        }
        internal readonly OwnerPump Pump = new();
        internal readonly DataKey<CloudProgress> Key = new(new Guid("aadc0000-0000-0000-0000-000000000001"), "CloudTest", 1);
        internal readonly DataKey<CloudProgress> Sibling = new(new Guid("aadc0000-0000-0000-0000-000000000002"), "CloudSibling", 1);
        internal readonly List<byte[]> Copies = new();
        internal Func<Task> BeforeRead, BeforeWrite, AfterWrite;
        internal int Reads, Writes, Dispatches;
        internal string Identity = "test-icloud", ReadOwner;
        internal bool MissingConfirmed = true, UnknownBeforeWrite;
        internal bool ConditionalSupported = true;
        internal bool LegacyConflictRead;
        internal int Budget = 3000000;
        internal int LocalBudget = 3000000;
        internal string Root { get; private set; }
        internal object Runtime, Actor, Binding;
        internal DataCloudConflict LastConflict;
        internal int Prompts;
        internal Func<DataCloudConflict, CancellationToken, Task<DataCloudChoice>> Choosing;
        internal DataCloudChoice Choice = DataCloudChoice.Defer;
        internal int HostDisposals;
        internal object LastRequest;
        internal DataCode? ExpectedCloseFailure;
        private readonly object mutex = new();
        private readonly Dictionary<Guid, (string Owner, object Payload)> rejected = new();
        private readonly HashSet<Guid> accepted = new();
        private readonly SynchronizationContext prior = SynchronizationContext.Current;
        private readonly Dictionary<FieldInfo, object> saved = new();
        private object provider;
        private AuthState authenticated;
        private string boundIdentity;
        private int sequence;
        private long generation = 31;
        private bool seeded;
        private readonly byte[] material = Enumerable.Range(1, 32).Select(x => (byte)x).ToArray();
        private static readonly Guid game = new("aadc0000-0000-0000-0000-000000000003"), secret = new("aadc0000-0000-0000-0000-000000000004");
        private string Context => "test-context-" + sequence;
        internal string Owner => (string)Get(Actor, "Owner");
        internal object Store => Static(typeof(DataSdk), "Active");
        internal object Current => Get(Store, "Current");
        internal object Book => Call(TypeOf("SetCloudBook"), "Read", Get(Current, "Book"));
        internal Guid Version => (Guid)Get(Current, "Version");
        internal bool Pending => !(bool)Get(Get(Book, "Pending"), "Empty");
        internal byte[] Disk => File.ReadAllBytes(Path.Combine(Root, "save-set.data"));
        internal int Level => DataSdk.Load(Key).Value.Level;
        internal DataCloudChange State => DataCloudSdk.State;
        internal ConditionalCloudFixture() {
            var output = Environment.GetEnvironmentVariable("RISEON_CLOUD_TEST_ROOT");
            if (string.IsNullOrWhiteSpace(output) || !Path.IsPathRooted(output))
                throw new InvalidOperationException("Set RISEON_CLOUD_TEST_ROOT to an isolated absolute output directory before running these file-backed tests.");
            Root = Path.Combine(output, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Root);
            SynchronizationContext.SetSynchronizationContext(Pump);
            SaveField(typeof(AuthSdk), "initial"); SaveField(typeof(AuthSdk), "session");
            SaveField(typeof(DataCloudSdk), "hostFactory"); SaveField(typeof(DataCloudSdk), "editorRecovery"); SaveField(typeof(DataCloudSdk), "editorView");
            Set(typeof(AuthSdk), "session", null);
            Set(typeof(DataCloudSdk), "editorRecovery", null);
            Set(typeof(DataCloudSdk), "editorView", (Func<DataCloudConflict, CancellationToken, Task<DataCloudChoice>>)(async (conflict, token) => {
                LastConflict = conflict; ++Prompts;
                return Choosing == null ? Choice : await Choosing(conflict, token);
            }));
            Call(typeof(DataCloudSdk), "Reset"); Call(typeof(DataSdk), "ResetSession");
            Call(typeof(AuthSdk), "Capture"); Call(typeof(DataCloudSdk), "Capture");
            SetAuth("owner-a");
            provider = CreateProvider(args => {
                var name = (string)args[0]; var values = args.Skip(1).ToArray();
                return name == "ReadAsync" ? Read(values) : (name == "CompareAndWriteAsync" || name == "CompareBranchesAndWriteAsync") ? Write(values[0]) : Rejected(values);
            });
            var host = typeof(DataCloudSdk).GetField("hostFactory", Hidden);
            host.SetValue(null, DelegateFor(host.FieldType, args => { Runtime = args[0]; return new Host(this); }));
            Open();
        }
        private sealed class Host : IDisposable {
            private readonly ConditionalCloudFixture owner;
            internal Host(ConditionalCloudFixture owner) { this.owner = owner; }
            public void Dispose() { ++owner.HostDisposals; }
        }
        private void SaveField(Type type, string name) { var f = type.GetField(name, Hidden); saved.Add(f, f.GetValue(null)); }
        internal void SetAuth(string id = "owner-a") {
            var player = id == null ? null : AuthPlayer.FromPlatformId(AuthPlatform.Android, id, ++generation);
            var state = Activator.CreateInstance(typeof(AuthState), Hidden, null,
                new object[] { id == null ? AuthStatus.LocalOnly : AuthStatus.SignedIn, AuthPlatform.Android, player, null, generation, generation }, null);
            Set(typeof(AuthSdk), "initial", state);
        }
        internal void Open() {
            DataCatalog.RegisterGenerated(Key); DataCatalog.RegisterGenerated(Sibling);
            var register = typeof(DataSdk).GetMethod("RegisterSaveSet", Hidden);
            var factory = DelegateFor(register.GetParameters()[0].ParameterType, _ => {
                var catalog = New(TypeOf("SaveSetCatalog"));
                var add = catalog.GetType().GetMethod("Add", Hidden).MakeGenericMethod(typeof(CloudProgress));
                add.Invoke(catalog, new object[] { Key, (Func<CloudProgress>)(() => new CloudProgress()), null });
                add.Invoke(catalog, new object[] { Sibling, (Func<CloudProgress>)(() => new CloudProgress { Level = 100 }), null });
                var codec = Call(TypeOf("SaveSetCodec"), "Bound", material, game, secret, LocalBudget, new byte[] { 9, 2 });
                return Activator.CreateInstance(register.GetParameters()[0].ParameterType.GenericTypeArguments[0], Root, codec, catalog);
            });
            register.Invoke(null, new object[] { factory, false, null });
            var recovery = typeof(DataCloudSdk).GetMethod("RegisterRecovery", Hidden);
            recovery.Invoke(null, new object[] { DelegateFor(recovery.GetParameters()[0].ParameterType, args => {
                authenticated = (AuthState)args[0]; boundIdentity = Identity;
                Binding = New(typeof(RecoveryBinding), authenticated, Identity, material, game, secret, Budget,
                    provider, (Func<bool>)CurrentPrincipal, ConditionalSupported ? provider : null);
                Actor = Get(Binding, "Actor");
                if (!seeded) { SetRemote(0); seeded = true; }
                return Binding;
            }) });
            // Retain the original failed prerequisite itself: both real Boot steps
            // must allow dependents after explicit whole-set composition.
            var local = Pump.Run(DataSdk.Boot.ExecuteAsync(null, default));
            Check(local.AllowsDependents, "Core Boot must allow dependents: " + local);
            var cloud = Pump.Run(DataCloudSdk.Boot.ExecuteAsync(null, default));
            Check(cloud.AllowsDependents, "Cloud Boot must release account-authenticated whole-set recovery: " + cloud);
            Check(DataSdk.Load(Key).IsSuccess, "typed key released after recovery");
        }
        internal async Task Save(int value) {
            var result = await DataSdk.SaveAsync(Key, new CloudProgress { Level = value }, DataSdk.Load(Key).Version);
            Check(result.IsSuccess, "real typed save: " + result.Code);
        }
        internal async Task<DataCloudResult> Sync(CancellationToken token = default) => (await DataCloudSdk.SyncAsync(token)).Keys.Single();
        internal void Tick() => Call(Runtime, "Tick");
        internal void Reconnect() => DataCloudSdk.Reconnect();
        internal Task<DataCloudResult> Pause() => DataCloudSdk.PauseAsync();
        internal void Restart() {
            Check(Pump.Run((Task<DataResult>)Call(typeof(DataSdk), "CloseSetAsync")).IsSuccess, "close before restart");
            Call(typeof(DataCloudSdk), "Reset"); Call(typeof(DataSdk), "ResetSession"); Call(typeof(DataCloudSdk), "Capture");
            SetAuth(); Open();
        }
        internal void RestartGuest() {
            Check(Pump.Run((Task<DataResult>)Call(typeof(DataSdk), "CloseSetAsync")).IsSuccess, "close before guest");
            Call(typeof(DataCloudSdk), "Reset"); Call(typeof(DataSdk), "ResetSession"); Call(typeof(DataCloudSdk), "Capture");
            Root = Path.Combine(Path.GetDirectoryName(Root), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(Root);
            SetAuth(null); Open();
        }
        private object DiskSet() {
            using var codec = (IDisposable)Call(TypeOf("SaveSetCodec"), "Bound", material, game, secret, LocalBudget, new byte[] { 9, 2 });
            return Call(codec, "Open", Disk);
        }
        internal object DiskBook() => Call(TypeOf("SetCloudBook"), "Read", Get(DiskSet(), "Book"));
        internal Guid DiskVersion() => (Guid)Get(DiskSet(), "Version");
        internal bool DiskPending() => !(bool)Get(Get(DiskBook(), "Pending"), "Empty");
        internal Task<bool> RejectionProof(string owner, Guid attempt, object payload) => (Task<bool>)Call(provider, "PermanentlyRejectedAsync", owner, attempt, payload);
        internal Task ReplayLastRequest() => (Task)Call(provider, "CompareAndWriteAsync", LastRequest);
        internal void MakeForeignBook() {
            var foreign = Call(TypeOf("SetCloudBook"), "Bind", Call(TypeOf("SetHead"), "Hash", System.Text.Encoding.UTF8.GetBytes("other-owner")));
            var bytes = Call(TypeOf("LocalReceiptBook"), "WithCloud", Get(Current, "Book"), Call(foreign, "Encode"));
            Check(Pump.Run((Task<DataResult>)Call(Store, "UpdateBookAsync", Current, bytes)).IsSuccess, "inject foreign book through original durable writer");
        }
        internal void SetIoFault(Action<DataPhase, string> fault) => Set(Get(Get(Store, "file"), "files"), "fault", fault);
        internal async Task AddLargeSibling() {
            var result = await DataSdk.SaveAsync(Sibling, new CloudProgress { Level = 100, Padding = new string('x', 4096) }, DataSdk.Load(Sibling).Version);
            Check(result.IsSuccess, "large sibling save");
        }
        internal byte[] Cloud(int level, byte[] json = null) {
            var parts = Array.CreateInstance(TypeOf("SavePart"), 2);
            parts.SetValue(New(TypeOf("SavePart"), Key.Id, 1, json ?? System.Text.Encoding.UTF8.GetBytes("{\"Level\":" + level + "}")), 0);
            parts.SetValue(New(TypeOf("SavePart"), Sibling.Id, 1, System.Text.Encoding.UTF8.GetBytes("{\"Level\":100}")), 1);
            var bytes = new byte[16]; BitConverter.GetBytes(++sequence).CopyTo(bytes, 0); bytes[15] = 77;
            var set = New(TypeOf("SaveSet"), new Guid(bytes), 1L, parts, Array.Empty<byte>());
            return (byte[])Call(Get(Actor, "Codec"), "Seal", set);
        }
        internal void SetRemote(int level) { Copies.Clear(); Copies.Add(Cloud(level)); ++sequence; }
        internal void ClearRemote() { Copies.Clear(); ++sequence; }
        internal object Decode(byte[] bytes) => Call(Get(Actor, "Codec"), "Open", bytes);
        internal int RemoteLevel() {
            var set = Decode(Copies.Single());
            var part = Get(set, "Parts").GetType().GetProperty("Item").GetValue(Get(set, "Parts"), new object[] { Key.Id });
            return DataSdk.DecodeSnapshot(Key, 1, (byte[])Call(part, "Capture")).Value.Level;
        }
        private bool CurrentPrincipal() => Identity != null && Identity == boundIdentity && ReferenceEquals(AuthSdk.State, authenticated);
        private async Task<object> ReadCore(object[] args) {
            ++Reads; if (BeforeRead != null) await BeforeRead();
            lock (mutex) {
                string kind = Copies.Count > 1 ? "NativeConflict" : Copies.Count == 1 ? "Single" : MissingConfirmed ? "ConfirmedAbsent" : "Unknown";
                if (LegacyConflictRead) return New(TypeOf("SetRecoveryRead"), ReadOwner ?? Owner, Enum.Parse(TypeOf("SetReadKind"), kind), Context,
                    Copies.Count == 1 ? Copies[0] : null);
                return New(TypeOf("SetRecoveryRead"), ReadOwner ?? Owner, Enum.Parse(TypeOf("SetReadKind"), kind), Context,
                    Copies.Count == 1 ? Copies[0] : null, Copies.Count > 1 ? Copies.Select(b => (byte[])b.Clone()).ToArray() : null);
            }
        }
        private object Read(object[] args) => ConvertTask(ReadCore(args), TypeOf("SetRecoveryRead"));
        private async Task<object> WriteCore(object request) {
            LastRequest = request; ++Dispatches; if (BeforeWrite != null) await BeforeWrite();
            lock (mutex) {
                var attempt = (Guid)Get(request, "Attempt");
                var payload = Get(request, "Payload");
                // An already-applied attempt can never acquire a not-applied proof.
                if (accepted.Contains(attempt)) return Enum.Parse(TypeOf("SetReply"), "Unknown");
                object head = Copies.Count == 1 ? Head(Copies[0]) : Activator.CreateInstance(TypeOf("SetHead"));
                var branchDigests = (string[])Get(request, "BranchDigests");
                var branchMatch = Copies.Count > 1
                    ? Get(request, "ExpectedKind").ToString() == "NativeConflict" && branchDigests != null &&
                        branchDigests.SequenceEqual(Copies.Select(b => (string)Call(TypeOf("SetHead"), "Hash", b)))
                    : branchDigests == null;
                if (!CurrentPrincipal() || Get(request, "Owner").ToString() != Owner || Get(request, "Context").ToString() != Context ||
                    !branchMatch || !Equals(Get(request, "Expected"), head) || rejected.ContainsKey(attempt)) {
                    rejected[attempt] = (Get(request, "Owner").ToString(), payload);
                    return Enum.Parse(TypeOf("SetReply"), "TerminalNotApplied");
                }
                if (UnknownBeforeWrite) return Enum.Parse(TypeOf("SetReply"), "Unknown");
                Copies.Clear(); Copies.Add((byte[])Get(request, "Bytes")); ++sequence; ++Writes; accepted.Add(attempt);
            }
            if (AfterWrite != null) await AfterWrite();
            return Enum.Parse(TypeOf("SetReply"), "SdkAccepted");
        }
        private object Write(object request) => ConvertTask(WriteCore(request), TypeOf("SetReply"));
        private object Rejected(object[] args) {
            lock (mutex) return Task.FromResult(CurrentPrincipal() && rejected.TryGetValue((Guid)args[1], out var value) && value.Owner == (string)args[0] && Equals(value.Payload, args[2]));
        }
        private object Head(byte[] data) => New(TypeOf("SetHead"), Get(Decode(data), "Version"), Call(TypeOf("SetHead"), "Hash", data));
        private static object ConvertTask(Task<object> task, Type result) => typeof(ConditionalCloudFixture).GetMethod(nameof(ConvertTaskCore), Hidden).MakeGenericMethod(result).Invoke(null, new object[] { task });
        private static async Task<T> ConvertTaskCore<T>(Task<object> task) => (T)await task;
        internal static Type TypeOf(string name) => typeof(DataSdk).Assembly.GetType("RiseOn.Data." + name, true);
        internal static object New(Type type, params object[] args) => Activator.CreateInstance(type, Hidden, null, args, null);
        internal static object Static(Type type, string name) => Get(type, name);
        internal static object Get(object target, string name) {
            var type = target as Type ?? target.GetType(); var instance = target is Type ? null : target;
            return type.GetField(name, Hidden)?.GetValue(instance) ?? type.GetProperty(name, Hidden)?.GetValue(instance);
        }
        internal static void Set(object target, string name, object value) => (target as Type ?? target.GetType()).GetField(name, Hidden).SetValue(target is Type ? null : target, value);
        internal static object Call(object target, string name, params object[] args) {
            var type = target as Type ?? target.GetType();
            var method = type.GetMethods(Hidden).Single(m => m.Name == name && m.GetParameters().Length == args.Length);
            try { return method.Invoke(target is Type ? null : target, args); }
            catch (TargetInvocationException e) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
        }
        private static Delegate DelegateFor(Type type, Func<object[], object> callback) {
            var signature = type.GetMethod("Invoke"); var parameters = signature.GetParameters().Select(p => Expression.Parameter(p.ParameterType)).ToArray();
            var invoke = Expression.Invoke(Expression.Constant(callback), Expression.NewArrayInit(typeof(object), parameters.Select(p => Expression.Convert(p, typeof(object)))));
            return Expression.Lambda(type, Expression.Convert(invoke, signature.ReturnType), parameters).Compile();
        }
        private static readonly Type adapter = BuildAdapter(true), adapterV1 = BuildAdapter(false);
        internal void UseLegacyProvider() {
            provider = Activator.CreateInstance(adapterV1);
            adapterV1.GetField("Callback").SetValue(provider, (Func<object[], object>)(args => {
                var name = (string)args[0]; var values = args.Skip(1).ToArray();
                return name == "ReadAsync" ? Read(values) : name == "CompareAndWriteAsync" ? Write(values[0]) : Rejected(values);
            }));
        }
        private static Type BuildAdapter(bool branches) {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("RiseOn.Data.Tests"), AssemblyBuilderAccess.Run);
            var builder = assembly.DefineDynamicModule("ConditionalTransport").DefineType("RiseOn.CloudTests.ConditionalTransport", TypeAttributes.Public | TypeAttributes.Sealed);
            var callback = builder.DefineField("Callback", typeof(Func<object[], object>), FieldAttributes.Public);
            foreach (var contract in new[] { TypeOf("IConditionalSetProvider"), TypeOf("IConditionalSetBranchProvider"), TypeOf("ISetRecoverySource") }) {
                if (!branches && contract.Name == "IConditionalSetBranchProvider") continue;
                builder.AddInterfaceImplementation(contract);
                foreach (var method in contract.GetMethods()) {
                    var args = method.GetParameters().Select(p => p.ParameterType).ToArray();
                    var implementation = builder.DefineMethod(method.Name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot, method.ReturnType, args);
                    var il = implementation.GetILGenerator(); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, callback);
                    il.Emit(OpCodes.Ldc_I4, args.Length + 1); il.Emit(OpCodes.Newarr, typeof(object));
                    il.Emit(OpCodes.Dup); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ldstr, method.Name); il.Emit(OpCodes.Stelem_Ref);
                    for (var i = 0; i < args.Length; ++i) {
                        il.Emit(OpCodes.Dup); il.Emit(OpCodes.Ldc_I4, i + 1); il.Emit(OpCodes.Ldarg, i + 1);
                        if (args[i].IsValueType) il.Emit(OpCodes.Box, args[i]); il.Emit(OpCodes.Stelem_Ref);
                    }
                    il.Emit(OpCodes.Callvirt, typeof(Func<object[], object>).GetMethod("Invoke")); il.Emit(OpCodes.Castclass, method.ReturnType); il.Emit(OpCodes.Ret);
                    builder.DefineMethodOverride(implementation, method);
                }
            }
            return builder.CreateType();
        }
        private static object CreateProvider(Func<object[], object> callback) { var value = Activator.CreateInstance(adapter); adapter.GetField("Callback").SetValue(value, callback); return value; }
        private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        public void Dispose() {
            try {
                BeforeRead = BeforeWrite = AfterWrite = null;
                var closed = Pump.Run((Task<DataResult>)Call(typeof(DataSdk), "CloseSetAsync"));
                Check(ExpectedCloseFailure.HasValue ? closed.Code == ExpectedCloseFailure.Value : closed.IsSuccess,
                    "close fence result: " + closed.Code);
                Call(typeof(DataCloudSdk), "Reset"); Call(typeof(DataSdk), "ResetSession");
            } finally {
                foreach (var item in saved) item.Key.SetValue(null, item.Value);
                SynchronizationContext.SetSynchronizationContext(prior);
            }
            // Retain isolated real on-disk evidence; the owning task controls cleanup.
        }
    }
}