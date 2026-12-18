﻿using System; using System.IO; using System.Linq; using System.Reflection; using System.Threading; using System.Threading.Tasks;
using NUnit.Framework; using RiseOn.Auth;
namespace RiseOn.Data.Cloud.Tests {
 public class NativeSetRecoveryTests {
  sealed class Bridge:INativeSetPlatform {
   public event Action Invalidated;
   public bool CanConfirmAbsence {get;set;}=true;
   internal NativeSetIdentity Identity=new NativeSetIdentity("player","pgs:player");
   internal RemoteRead Read=new RemoteRead {context="snapshot",confirmedMissing=true};
   internal Func<Task<RemoteRead>> Reading; internal Func<Task<NativeSetIdentity>> Identifying;
   internal int Reads,Identities; internal bool Disposed,ThrowDispose; internal string Filename;
   public Task<NativeSetIdentity> VerifyIdentityAsync(){++Identities; return Identifying?.Invoke() ?? Task.FromResult(Identity);}
   public Task<RemoteRead> ReadSetAsync(string filename,NativeSetIdentity expected){ ++Reads;Filename=filename;return Reading?.Invoke()??Task.FromResult(Read); }
   internal void Invalidate()=>Invalidated?.Invoke();
   public void Dispose(){Disposed=true;if(ThrowDispose)throw new IOException("cleanup failure");}
  }
  static AuthState State(string id="player",AuthStatus status=AuthStatus.SignedIn){
   var player=(AuthPlayer)Activator.CreateInstance(typeof(AuthPlayer),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{AuthPlatform.Android,id,"name",7L,null},null);
   return (AuthState)Activator.CreateInstance(typeof(AuthState),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{status,AuthPlatform.Android,player,null,7L,1L},null);
  }
  static RemoteRead Single(params byte[] bytes)=> new RemoteRead{context="exact",copies={new RemoteCopy{id="head",bytes=bytes}}};
  static async Task<RecoveryBinding> Bind(Bridge p,AuthState s=null,Func<AuthState> now=null,CancellationToken token=default){s??=State();return await NativeSetRecovery.BindAsync(s,p,now??(()=>s),Enumerable.Range(1,32).Select(x=>(byte)x).ToArray(),Guid.Parse("92782bde-258b-4e55-bceb-4b023ed48df5"),Guid.Parse("30b52dd4-c75d-4057-9888-fb07b43080cc"),2048,token);}
  // Await on Unity's owning context; NUnit ThrowsAsync blocks that context on a genuinely delayed task.
  static async Task<T> FailureAsync<T>(Func<Task> action,bool exact=true) where T:Exception {
   try { await action(); } catch(T error) { if(exact) Assert.That(error.GetType(),Is.EqualTo(typeof(T))); return error; }
   Assert.Fail("Expected "+typeof(T).FullName); return null;
  }
  static void Close(RecoveryBinding b){((IDisposable)b.Reader).Dispose();b.Actor.Dispose();}
  [Test] public async Task Verified_native_empty_is_confirmed_only_when_provider_proves_it(){var p=new Bridge();var b=await Bind(p);try{var r=await b.Reader.ReadAsync(b.Actor.Owner,2048,default);Assert.AreEqual(SetReadKind.ConfirmedAbsent,r.Kind);Assert.IsNull(b.Actor.Provider);Assert.AreEqual(3,p.Identities);Assert.AreEqual(1,p.Reads);Assert.IsTrue(p.Filename.StartsWith("riseon-save-set-"));}finally{Close(b);}}
  [Test] public async Task GameKit_empty_without_network_freshness_stays_unknown(){var p=new Bridge{CanConfirmAbsence=false};var b=await Bind(p);try{Assert.AreEqual(SetReadKind.Unknown,(await b.Reader.ReadAsync(b.Actor.Owner,2048,default)).Kind);}finally{Close(b);}}
  [Test] public async Task Single_data_retains_context_and_owns_buffer(){var bytes=new byte[]{1,2,3};var p=new Bridge{Read=Single(bytes)};var b=await Bind(p);try{var r=await b.Reader.ReadAsync(b.Actor.Owner,2048,default);bytes[0]=99;Assert.AreEqual(SetReadKind.Single,r.Kind);Assert.AreEqual("exact",r.Context);Assert.AreEqual(1,r.Data[0]);}finally{Close(b);}}
  [Test] public async Task Conflict_is_read_only_complete_ordered_snapshot(){var p=new Bridge{Read=Single(1)};p.Read.nativeConflict=true;p.Read.copies.Add(new RemoteCopy{id="second",bytes=new byte[]{2}});var b=await Bind(p);try{var r=await b.Reader.ReadAsync(b.Actor.Owner,2048,default);Assert.AreEqual(SetReadKind.NativeConflict,r.Kind);Assert.AreEqual(2,r.Branches.Length);Assert.AreEqual(2,r.Branches[1][0]);Assert.IsNull(b.Actor.Provider);}finally{Close(b);}}
  [Test] public async Task Wrong_native_player_cannot_bind(){var p=new Bridge{Identity=new NativeSetIdentity("foreign","cloud")};await FailureAsync<CloudFault>(async()=>await Bind(p));Assert.IsTrue(p.Disposed);}
  [Test] public async Task Unresolved_auth_cannot_bind(){var p=new Bridge();await FailureAsync<CloudFault>(async()=>await Bind(p,State(status:AuthStatus.LocalOnly)));Assert.IsTrue(p.Disposed);}
  [Test] public async Task Identity_exception_is_not_offline(){var p=new Bridge{Identifying=()=>throw new IOException("bad SDK")};await FailureAsync<IOException>(async()=>await Bind(p));Assert.IsTrue(p.Disposed);}
  [Test] public async Task Invalidation_during_initial_identity_fences_binding(){var p=new Bridge();p.Identifying=()=>{p.Invalidate();return Task.FromResult(p.Identity);};await FailureAsync<CloudFault>(async()=>await Bind(p));Assert.IsTrue(p.Disposed);}
  [Test] public async Task Wrong_expected_owner_cannot_dispatch(){var p=new Bridge();var b=await Bind(p);try{await FailureAsync<CloudFault>(async()=>await b.Reader.ReadAsync("wrong",2048,default));Assert.AreEqual(0,p.Reads);}finally{Close(b);}}
  [Test] public async Task Auth_generation_replacement_fences_before_dispatch(){var p=new Bridge();var s=State();var current=s;var b=await Bind(p,s,()=>current);try{current=State();Assert.IsFalse(b.IsCurrent());await FailureAsync<CloudFault>(async()=>await b.Reader.ReadAsync(b.Actor.Owner,2048,default));Assert.AreEqual(0,p.Reads);}finally{Close(b);}}
  [Test] public async Task Native_principal_changed_before_read_cannot_dispatch(){var p=new Bridge();var b=await Bind(p);try{p.Identity=new NativeSetIdentity("player","foreigncloud");await FailureAsync<CloudFault>(async()=>await b.Reader.ReadAsync(b.Actor.Owner,2048,default));Assert.AreEqual(0,p.Reads);}finally{Close(b);}}
  [Test] public async Task Native_principal_changed_after_read_cannot_return_bytes(){var p=new Bridge();var b=await Bind(p);try{p.Reading=()=>{p.Identity=new NativeSetIdentity("player","changed");return Task.FromResult(Single(1));};await FailureAsync<CloudFault>(async()=>await b.Reader.ReadAsync(b.Actor.Owner,2048,default));}finally{Close(b);}}
  [Test] public async Task Native_invalidation_even_with_same_principal_fences_read(){var p=new Bridge();var b=await Bind(p);try{p.Reading=()=>{p.Invalidate();return Task.FromResult(Single(1));};await FailureAsync<CloudFault>(async()=>await b.Reader.ReadAsync(b.Actor.Owner,2048,default));}finally{Close(b);}}
  [Test] public async Task Only_classified_predispatch_offline_allows_offline_defaults(){var p=new Bridge();var b=await Bind(p);try{p.Reading=()=>throw new CloudFault(DataCloudCode.Offline,"network","PGS","7");await FailureAsync<SetRecoveryUnavailableException>(async()=>await b.Reader.ReadAsync(b.Actor.Owner,2048,default));}finally{Close(b);}}
  [Test] public async Task Unclassified_io_does_not_become_offline(){var p=new Bridge();var b=await Bind(p);try{p.Reading=()=>throw new IOException("SDK parse");await FailureAsync<IOException>(async()=>await b.Reader.ReadAsync(b.Actor.Owner,2048,default));}finally{Close(b);}}
  [Test] public async Task Dispatched_fault_preserves_metadata_not_offline(){var p=new Bridge();var b=await Bind(p);try{p.Reading=()=>throw new CloudFault(DataCloudCode.Offline,"uncertain","vendor","native",true);var e=await FailureAsync<CloudFault>(async()=>await b.Reader.ReadAsync(b.Actor.Owner,2048,default));Assert.AreEqual("vendor",e.domain);Assert.AreEqual("native",e.nativeCode);}finally{Close(b);}}
  [Test] public async Task Cancel_pending_read_never_returns_late_payload(){var p=new Bridge();var b=await Bind(p);try{var pending=new TaskCompletionSource<RemoteRead>();p.Reading=()=>pending.Task;using var cts=new CancellationTokenSource();var task=b.Reader.ReadAsync(b.Actor.Owner,2048,cts.Token);cts.Cancel();await FailureAsync<OperationCanceledException>(async()=>await task,false);pending.SetResult(Single(1));}finally{Close(b);}}
  [Test] public async Task Dispose_fences_reader_and_releases_bridge(){var p=new Bridge();var b=await Bind(p);try{((IDisposable)b.Reader).Dispose();Assert.IsTrue(p.Disposed);Assert.IsFalse(b.IsCurrent());await FailureAsync<CloudFault>(async()=>await b.Reader.ReadAsync(b.Actor.Owner,2048,default));}finally{Close(b);}}
  [TestCase(0)][TestCase(-1)] public void Invalid_budget_rejected(int n){Assert.Throws<InvalidDataException>(()=>NativeSetRecovery.Convert(Single(1),"owner",n,true));}
  [Test] public void Aggregate_conflict_budget_rejected(){var r=Single(1,2);r.nativeConflict=true;r.copies.Add(new RemoteCopy{id="second",bytes=new byte[]{3,4}});Assert.Throws<InvalidDataException>(()=>NativeSetRecovery.Convert(r,"owner",3,true));}
  [Test] public void Contradictory_missing_rejected(){var r=Single(1);r.confirmedMissing=true;Assert.Throws<InvalidDataException>(()=>NativeSetRecovery.Convert(r,"owner",20,true));}
  [Test] public void Empty_without_provenance_rejected(){Assert.Throws<InvalidDataException>(()=>NativeSetRecovery.Convert(new RemoteRead{context="x"},"owner",20,true));}
  [Test] public void Missing_context_rejected(){Assert.Throws<InvalidDataException>(()=>NativeSetRecovery.Convert(new RemoteRead{confirmedMissing=true},"owner",20,true));}
  [Test] public void Conflict_without_all_branches_rejected(){var r=Single(1);r.nativeConflict=true;Assert.Throws<InvalidDataException>(()=>NativeSetRecovery.Convert(r,"owner",20,true));}
  [Test] public void Duplicate_native_branch_ids_rejected(){var r=Single(1);r.nativeConflict=true;r.copies.Add(new RemoteCopy{id="head",bytes=new byte[]{2}});Assert.Throws<InvalidDataException>(()=>NativeSetRecovery.Convert(r,"owner",20,true));}
  [Test] public void Unavailable_branch_rejected(){var r=Single(1);r.copies[0].issue="cannot read";Assert.Throws<InvalidDataException>(()=>NativeSetRecovery.Convert(r,"owner",20,true));}
  [Test] public void Null_bytes_rejected(){var r=Single(1);r.copies[0].bytes=null;Assert.Throws<InvalidDataException>(()=>NativeSetRecovery.Convert(r,"owner",20,true));}
  [Test] public async Task Authenticated_whole_set_bytes_reach_real_cloud_codec(){var p=new Bridge();var b=await Bind(p);try{var set=new SaveSet(Guid.NewGuid(),1,Array.Empty<SavePart>(),Array.Empty<byte>());p.Read=Single(b.Actor.Codec.Seal(set));var r=await b.Reader.ReadAsync(b.Actor.Owner,2048,default);var decoded=b.Actor.Codec.Open(r.Data);Assert.AreEqual(set.Version,decoded.Version);Assert.AreEqual(1,decoded.Revision);}finally{Close(b);}}
  [Test] public async Task Corrupt_native_bytes_are_not_authenticated_by_adapter(){var p=new Bridge{Read=Single(1,2,3)};var b=await Bind(p);try{var r=await b.Reader.ReadAsync(b.Actor.Owner,2048,default);Assert.Throws<InvalidDataException>(()=>b.Actor.Codec.Open(r.Data));}finally{Close(b);}}
  [Test] public async Task Cleanup_exception_does_not_keep_owner_alive(){var p=new Bridge{ThrowDispose=true};var b=await Bind(p);try{var reader=(NativeSetRecovery)b.Reader;reader.Dispose();Assert.IsFalse(reader.IsCurrent());Assert.IsInstanceOf<IOException>(reader.DisposalError);}finally{Close(b);}}
  [Test] public async Task Unsupported_platform_identity_never_installs_binding(){var p=new Bridge{Identifying=()=>throw new CloudFault(DataCloudCode.Unsupported,"No stable cloud principal","GameKit","identity")};var e=await FailureAsync<CloudFault>(async()=>await Bind(p));Assert.AreEqual(DataCloudCode.Unsupported,e.code);Assert.AreEqual("identity",e.nativeCode);Assert.IsTrue(p.Disposed);}
  [Test] public async Task Desktop_without_native_adapter_returns_null_not_simulation(){Assert.IsNull(await NativeSetRecovery.CreateConfiguredAsync(State(),default));}
  [Test] public async Task Throwing_owner_probe_fails_closed(){var p=new Bridge();bool throwing=false;var s=State();var b=await Bind(p,s,()=>throwing?throw new IOException("probe"):s);try{throwing=true;Assert.IsFalse(b.IsCurrent());await FailureAsync<CloudFault>(async()=>await b.Reader.ReadAsync(b.Actor.Owner,2048,default));Assert.AreEqual(0,p.Reads);}finally{Close(b);}}
  [Test] public async Task Admission_deadline_disposes_bridge_without_fabricating_missing(){
   var p=new Bridge();var pending=new TaskCompletionSource<NativeSetIdentity>();p.Identifying=()=>pending.Task;
   var s=State();var e=await FailureAsync<CloudFault>(async()=>await NativeSetRecovery.BindAsync(s,p,()=>s,Enumerable.Range(1,32).Select(x=>(byte)x).ToArray(),Guid.NewGuid(),Guid.NewGuid(),2048,default,20));
   Assert.AreEqual(DataCloudCode.Unavailable,e.code);Assert.IsTrue(p.Disposed);Assert.AreEqual(0,p.Reads);pending.SetException(new IOException("late native fault"));await Task.Delay(5);
  }
  [Test] public async Task Admission_cancellation_disposes_bridge_and_ignores_late_identity(){
   var p=new Bridge();var pending=new TaskCompletionSource<NativeSetIdentity>();p.Identifying=()=>pending.Task;var s=State();using var cancel=new CancellationTokenSource();
   var opening=NativeSetRecovery.BindAsync(s,p,()=>s,Enumerable.Range(1,32).Select(x=>(byte)x).ToArray(),Guid.NewGuid(),Guid.NewGuid(),2048,cancel.Token,10000);cancel.Cancel();
   await FailureAsync<OperationCanceledException>(async()=>await opening,false);Assert.IsTrue(p.Disposed);Assert.AreEqual(0,p.Reads);pending.SetResult(p.Identity);await Task.Delay(5);
  }
  [Test] public async Task Android_empty_remains_unknown_even_after_successful_identity(){
   var p=new Bridge{CanConfirmAbsence=false};var b=await Bind(p);try{var r=await b.Reader.ReadAsync(b.Actor.Owner,2048,default);Assert.AreEqual(SetReadKind.Unknown,r.Kind);Assert.IsNull(b.Actor.Provider);}finally{Close(b);}
  }
 }
}