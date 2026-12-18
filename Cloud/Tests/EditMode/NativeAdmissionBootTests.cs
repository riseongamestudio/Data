﻿using System;using System.IO;using System.Linq;using System.Text;using System.Reflection;using System.Collections.Concurrent;using System.Threading;using System.Threading.Tasks;using NUnit.Framework;using RiseOn.Auth;
namespace RiseOn.Data.Cloud.Tests {
 public partial class NativeAdmissionBootTests {
  public sealed class Progress { public int Level=1; }
  sealed class Pump:SynchronizationContext { readonly BlockingCollection<Action> q=new();public override void Post(SendOrPostCallback cb,object state)=>q.Add(()=>cb(state));public T Run<T>(Task<T> t){var w=System.Diagnostics.Stopwatch.StartNew();while(!t.IsCompleted){if(w.Elapsed.TotalSeconds>10)throw new TimeoutException();if(q.TryTake(out var a,5))a();}return t.GetAwaiter().GetResult();}}
  sealed class Host:IDisposable{public void Dispose(){}}
  sealed class Platform:INativeSetPlatform {
   public event Action Invalidated {add{} remove{}} public bool CanConfirmAbsence {get;set;}
   internal int Reads,Identities; internal bool Disposed;
   internal Func<Task<NativeSetIdentity>> Identity; internal RemoteRead Remote=new RemoteRead{context="empty-enumeration",confirmedMissing=true};
   public Task<NativeSetIdentity> VerifyIdentityAsync(){++Identities;return Identity?.Invoke()??Task.FromResult(new NativeSetIdentity("player","pgs:player"));}
   public Task<RemoteRead> ReadSetAsync(string filename,NativeSetIdentity expected){++Reads;return Task.FromResult(Remote);}
   public void Dispose(){Disposed=true;}
  }
  static readonly Guid Game=Guid.Parse("92782bde-258b-4e55-bceb-4b023ed48df5"),Secret=Guid.Parse("30b52dd4-c75d-4057-9888-fb07b43080cc"),KeyId=Guid.Parse("3bc3aa28-e427-4d55-8ca0-7a6484b29eef");
  static readonly byte[] Material=Enumerable.Range(1,32).Select(x=>(byte)x).ToArray();
  static object Invoke(Type t,string method,params object[] args)=>t.GetMethod(method,BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic).Invoke(null,args);
  static AuthState State(AuthStatus status=AuthStatus.SignedIn){var player=status==AuthStatus.SignedIn?AuthPlayer.FromPlatformId(AuthPlatform.Android,"player",7):null;return (AuthState)Activator.CreateInstance(typeof(AuthState),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{status,AuthPlatform.Android,player,null,7L,1L},null);}
  static SaveSetCodec LocalCodec()=>SaveSetCodec.Bound(Material,Game,Secret,100000,new byte[]{1,2});
  static SaveSet Authored(byte[] book)=>new SaveSet(Guid.NewGuid(),19,new[]{new SavePart(KeyId,1,Encoding.UTF8.GetBytes("{\"Level\":37}"))},book);
  static System.Collections.Generic.Dictionary<FieldInfo,object> CaptureDispatchers(){
   const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
   var authThread=typeof(AuthSdk).Assembly.GetType("RiseOn.Auth.AuthThread",true);
   var fields=new[]{typeof(DataCloudSdk).GetField("main",flags),typeof(DataCloudSdk).GetField("thread",flags),authThread.GetField("context",flags),authThread.GetField("thread",flags)};
   return fields.ToDictionary(field=>field,field=>field.GetValue(null));
  }
  sealed class Scope:IDisposable {
   internal readonly Pump Pump=new(); internal readonly string Root; internal Platform Platform=new();
   internal DataKey<Progress> Key; internal AuthState State; internal int Captures; internal string Previous=>Path.Combine(Root,"previous");
   readonly SynchronizationContext prior=SynchronizationContext.Current;
   readonly System.Collections.Generic.Dictionary<FieldInfo,object> dispatchers=CaptureDispatchers();
   readonly object priorEditorRecovery=typeof(DataCloudSdk).GetField("editorRecovery",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
   readonly object priorAuthInitial=typeof(AuthSdk).GetField("initial",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
   readonly object priorAuthSession=typeof(AuthSdk).GetField("session",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
   readonly Func<CloudRuntime,IDisposable> host=DataCloudSdk.hostFactory;
   readonly Func<AuthState,CancellationToken,Task<RecoveryBinding>> factory=DataCloudSdk.nativeRecoveryFactory;
   internal Scope(){Root=Path.Combine(Environment.GetEnvironmentVariable("COMPARE_TEST_ROOT")??Path.GetFullPath("Library/RiseOn/DataJoinTests"),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Root);SynchronizationContext.SetSynchronizationContext(Pump);}
   internal string Disk=>Path.Combine(Root,"save-set.data");
   internal void Setup(AuthStatus status=AuthStatus.SignedIn,bool asyncFactory=false){
    DataCloudSdk.editorRecovery=null;Invoke(typeof(DataCloudSdk),"Reset");Invoke(typeof(DataSdk),"ResetSession");State=NativeAdmissionBootTests.State(status);Platform=new Platform();
    typeof(AuthSdk).GetField("session",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,null);
    typeof(AuthSdk).GetField("initial",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,State);Invoke(typeof(AuthSdk),"Capture");Invoke(typeof(DataCloudSdk),"Capture");
    Key=new DataKey<Progress>(KeyId,"Progress",1);DataCatalog.RegisterGenerated(Key);
    DataSdk.RegisterSaveSet(()=>{var catalog=new SaveSetCatalog();catalog.Add(Key,()=>{++Captures;return new Progress();});return(Root,LocalCodec(),catalog);},true,()=>Previous);
    DataCloudSdk.hostFactory=_=>new Host();
    DataCloudSdk.RegisterRecovery(s=>NativeSetRecovery.BindAsync(s,Platform,()=>AuthSdk.State,Material,Game,Secret,100000,default).GetAwaiter().GetResult());
    if(asyncFactory){typeof(DataCloudSdk).GetField("resolver",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,null);DataCloudSdk.nativeRecoveryFactory=(s,t)=>NativeSetRecovery.BindAsync(s,Platform,()=>AuthSdk.State,Material,Game,Secret,100000,t,20);}
   }
   internal void SeedBook(string kind){
    byte[] book=Array.Empty<byte>();
    if(kind!="guest"){
     var s=NativeAdmissionBootTests.State();var p=new Platform();var b=NativeSetRecovery.BindAsync(s,p,()=>s,Material,Game,Secret,100000,default).GetAwaiter().GetResult();
     try{var cb=SetCloudBook.Bind(b.Actor.Owner);if(kind=="pending")cb=cb.PrepareImport(new SetHead(Guid.NewGuid(),SetHead.Hash(new byte[]{3,5,7})),Guid.NewGuid());book=cb.Encode();}finally{b.Actor.Dispose();((NativeSetRecovery)b.Reader).Dispose();}
    }
    using var codec=LocalCodec();File.WriteAllBytes(Disk,codec.Seal(Authored(book)));
   }
   internal void DataBoot()=>Assert.IsTrue(Pump.Run(DataSdk.Boot.ExecuteAsync(null,default)).AllowsDependents);
   internal RiseOn.Bootstrap.BootResult CloudBoot(CancellationToken token=default)=>Pump.Run(DataCloudSdk.Boot.ExecuteAsync(null,token));
   internal void End(){DataCloudSdk.Shutdown();Pump.Run(DataSdk.CloseSetAsync());Invoke(typeof(DataCloudSdk),"Reset");Invoke(typeof(DataSdk),"ResetSession");}
   public void Dispose(){try{End();}finally{
    try{
     DataCloudSdk.hostFactory=host;DataCloudSdk.nativeRecoveryFactory=factory;DataCloudSdk.editorRecovery=(Func<AuthState,RecoveryBinding>)priorEditorRecovery;
     typeof(AuthSdk).GetField("initial",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,priorAuthInitial);
     typeof(AuthSdk).GetField("session",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,priorAuthSession);
     foreach(var entry in dispatchers)entry.Key.SetValue(null,entry.Value);
    }finally{SynchronizationContext.SetSynchronizationContext(prior);}
   }}
  }
  [Test]public void Scope_disposal_restores_dispatchers_and_owning_context(){
   var context=SynchronizationContext.Current;var dispatchers=CaptureDispatchers();
   using(var scope=new Scope()){scope.Setup();}
   Assert.AreSame(context,SynchronizationContext.Current);
   foreach(var entry in dispatchers)Assert.AreEqual(entry.Value,entry.Key.GetValue(null),entry.Key.DeclaringType.FullName+"."+entry.Key.Name);
  }
  [Test]public void Constructor_io_failure_does_not_replace_owning_context(){
   var context=SynchronizationContext.Current;var dispatchers=CaptureDispatchers();var prior=Environment.GetEnvironmentVariable("COMPARE_TEST_ROOT");
   var blocker=Path.GetTempFileName();
   try{Environment.SetEnvironmentVariable("COMPARE_TEST_ROOT",blocker);Assert.Throws<IOException>(()=>new Scope());Assert.AreSame(context,SynchronizationContext.Current);
    foreach(var entry in dispatchers)Assert.AreEqual(entry.Value,entry.Key.GetValue(null),entry.Key.Name);
   }finally{Environment.SetEnvironmentVariable("COMPARE_TEST_ROOT",prior);File.Delete(blocker);}
  }
  [Test]public void Fresh_unknown_account_remains_unavailable_across_two_cold_starts_without_committing_defaults(){
   using var f=new Scope();
   for(int i=0;i<2;i++){f.Setup();f.DataBoot();Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);Assert.IsFalse(File.Exists(f.Disk));Assert.IsFalse(File.Exists(f.Disk+".bak"));Assert.AreEqual(1,f.Platform.Reads);f.End();}
  }
  [TestCase("guest")][TestCase("owned")][TestCase("pending")]
  public void Valid_local_continues_after_identity_offline_with_disk_and_receipts_exact(string kind){
   using var f=new Scope();f.SeedBook(kind);var before=File.ReadAllBytes(f.Disk);f.Setup();
   f.Platform.Identity=()=>Task.FromException<NativeSetIdentity>(new CloudFault(DataCloudCode.Offline,"native network unavailable"));
   f.DataBoot();Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.AreEqual(37,DataSdk.Load(f.Key).Value.Level);Assert.IsNull(DataCloudSdk.ReleasedRecovery);Assert.AreEqual(0,f.Platform.Reads);Assert.IsTrue(f.Platform.Disposed);Assert.AreEqual(before,File.ReadAllBytes(f.Disk));
   Assert.AreEqual(kind=="pending",DataCloudSdk.State.Pending);Assert.AreEqual(SetBootPath.LocalContinuation,((SaveSetBoot)DataSdk.BootIdentity).Path);
  }
  [Test]public void Valid_local_withheld_callback_times_out_without_late_binding(){
   using var f=new Scope();f.SeedBook("pending");var before=File.ReadAllBytes(f.Disk);f.Setup(asyncFactory:true);var waiting=new TaskCompletionSource<NativeSetIdentity>();f.Platform.Identity=()=>waiting.Task;
   f.DataBoot();var watch=System.Diagnostics.Stopwatch.StartNew();Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.Less(watch.ElapsedMilliseconds,2000);Assert.AreEqual(37,DataSdk.Load(f.Key).Value.Level);Assert.IsTrue(DataCloudSdk.State.Pending);Assert.IsTrue(f.Platform.Disposed);Assert.IsNull(DataCloudSdk.ReleasedRecovery);
   waiting.SetResult(new NativeSetIdentity("player","pgs:player"));f.Pump.Run(Task.Delay(5).ContinueWith(_=>true));Assert.IsNull(DataCloudSdk.ReleasedRecovery);Assert.AreEqual(before,File.ReadAllBytes(f.Disk));Assert.AreEqual(0,f.Platform.Reads);
  }
  [Test]public void Missing_local_withheld_callback_cannot_create_data(){
   using var f=new Scope();f.Setup(asyncFactory:true);var waiting=new TaskCompletionSource<NativeSetIdentity>();f.Platform.Identity=()=>waiting.Task;f.DataBoot();Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.IsFalse(File.Exists(f.Disk));Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);Assert.IsTrue(f.Platform.Disposed);waiting.SetException(new IOException("late fault"));
  }
  [TestCase(false)][TestCase(true)]public void Cancellation_never_falls_back_or_releases_data(bool local){
   using var f=new Scope();if(local)f.SeedBook("owned");var before=local?File.ReadAllBytes(f.Disk):null;f.Setup(asyncFactory:true);var waiting=new TaskCompletionSource<NativeSetIdentity>();f.Platform.Identity=()=>waiting.Task;f.DataBoot();using var cancel=new CancellationTokenSource();var operation=DataCloudSdk.Boot.ExecuteAsync(null,cancel.Token);cancel.Cancel();Assert.IsFalse(f.Pump.Run(operation).AllowsDependents);Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);Assert.AreEqual(before,File.Exists(f.Disk)?File.ReadAllBytes(f.Disk):null);waiting.SetResult(new NativeSetIdentity("player","pgs:player"));
  }
  [TestCase(AuthStatus.LocalOnly)][TestCase((AuthStatus)0)]public void Existing_local_can_play_signed_out_or_unresolved_without_adopting_cloud_owner(AuthStatus status){
   using var f=new Scope();f.SeedBook("pending");var before=File.ReadAllBytes(f.Disk);f.Setup(status);f.DataBoot();Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.AreEqual(37,DataSdk.Load(f.Key).Value.Level);Assert.IsTrue(DataCloudSdk.State.Pending);Assert.IsNull(DataCloudSdk.ReleasedRecovery);Assert.AreEqual(0,f.Platform.Identities);Assert.AreEqual(before,File.ReadAllBytes(f.Disk));
  }
  [Test]public void Missing_local_explicit_guest_can_create_defaults_but_unresolved_auth_cannot(){
   using(var f=new Scope()){f.Setup(AuthStatus.LocalOnly);f.DataBoot();Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.AreEqual(1,DataSdk.Load(f.Key).Value.Level);Assert.IsTrue(File.Exists(f.Disk));}
   using(var f=new Scope()){f.Setup((AuthStatus)0);f.DataBoot();Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.IsFalse(File.Exists(f.Disk));}
  }
  [Test]public void Successful_identity_preserves_binding_for_existing_owned_local(){
   using var f=new Scope();f.SeedBook("pending");var before=File.ReadAllBytes(f.Disk);f.Setup();f.DataBoot();Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.NotNull(DataCloudSdk.ReleasedRecovery);Assert.AreEqual(SetBootPath.Local,((SaveSetBoot)DataSdk.BootIdentity).Path);Assert.AreEqual(37,DataSdk.Load(f.Key).Value.Level);Assert.IsTrue(DataCloudSdk.State.Pending);Assert.AreEqual(0,f.Platform.Reads);Assert.AreEqual(before,File.ReadAllBytes(f.Disk));
  }
  [Test]public void Actual_identity_mismatch_does_not_get_reclassified_as_offline(){
   using var f=new Scope();f.SeedBook("owned");var before=File.ReadAllBytes(f.Disk);f.Setup();f.Platform.Identity=()=>Task.FromResult(new NativeSetIdentity("other-player","pgs:other-player"));f.DataBoot();Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);Assert.AreEqual(before,File.ReadAllBytes(f.Disk));Assert.AreEqual(0,f.Platform.Reads);
  }
  [Test]public void Native_conflict_on_missing_set_blocks_without_default_commit(){
   using var f=new Scope();f.Setup();f.Platform.Remote=new RemoteRead{context="conflict",nativeConflict=true,copies=new System.Collections.Generic.List<RemoteCopy>{new RemoteCopy{id="a",bytes=new byte[]{1}},new RemoteCopy{id="b",bytes=new byte[]{2}}}};f.DataBoot();Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.IsFalse(File.Exists(f.Disk));Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);
  }
  [Test]public void Lost_local_unknown_preserves_primary_and_backup_without_blessing_defaults(){
   using var f=new Scope();var primary=new byte[]{1,7,5,9};var backup=new byte[]{9,4,1};File.WriteAllBytes(f.Disk,primary);File.WriteAllBytes(f.Disk+".bak",backup);
   for(int i=0;i<2;i++){f.Setup();f.DataBoot();Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);Assert.AreEqual(primary,File.ReadAllBytes(f.Disk));Assert.AreEqual(backup,File.ReadAllBytes(f.Disk+".bak"));f.End();}
  }
  [Test]public void Verified_remote_head_still_recovers_missing_local_with_its_cloud_owner(){
   using var f=new Scope();f.Setup();var s=f.State;var p=new Platform();var b=NativeSetRecovery.BindAsync(s,p,()=>s,Material,Game,Secret,100000,default).GetAwaiter().GetResult();
   try{f.Platform.Remote=new RemoteRead{context="single-head",copies=new System.Collections.Generic.List<RemoteCopy>{new RemoteCopy{id="head",bytes=b.Actor.Codec.Seal(Authored(Array.Empty<byte>()))}}};}
   finally{b.Actor.Dispose();((NativeSetRecovery)b.Reader).Dispose();}
   f.DataBoot();Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.AreEqual(37,DataSdk.Load(f.Key).Value.Level);Assert.AreEqual(SetBootPath.Cloud,((SaveSetBoot)DataSdk.BootIdentity).Path);Assert.IsTrue(File.Exists(f.Disk));Assert.NotNull(DataCloudSdk.ReleasedRecovery);
  }
  [Test]public void Missing_local_predispatch_offline_read_does_not_write_defaults(){
   using var f=new Scope();f.Setup();var identities=0;f.Platform.Identity=()=>++identities==1?Task.FromResult(new NativeSetIdentity("player","pgs:player")):Task.FromException<NativeSetIdentity>(new CloudFault(DataCloudCode.Offline,"offline before read"));
   f.DataBoot();Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.IsFalse(File.Exists(f.Disk));Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);
  }
  [Test]public void Backup_local_remains_usable_after_identity_unavailable(){
   using var f=new Scope();f.SeedBook("owned");var original=File.ReadAllBytes(f.Disk);File.WriteAllBytes(f.Disk+".bak",original);File.WriteAllBytes(f.Disk,new byte[]{1,2});f.Setup();f.Platform.Identity=()=>Task.FromException<NativeSetIdentity>(new CloudFault(DataCloudCode.Unavailable,"no current callback"));f.DataBoot();Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.AreEqual(37,DataSdk.Load(f.Key).Value.Level);Assert.AreEqual(original,File.ReadAllBytes(f.Disk));Assert.IsNull(DataCloudSdk.ReleasedRecovery);
  }
  [TestCase(DataCloudCode.Unsupported)][TestCase(DataCloudCode.Unavailable)]public void Unsupported_or_unavailable_identity_only_releases_existing_local(DataCloudCode code){
   using(var f=new Scope()){f.SeedBook("owned");var before=File.ReadAllBytes(f.Disk);f.Setup();f.Platform.Identity=()=>Task.FromException<NativeSetIdentity>(new CloudFault(code,"identity cannot be admitted"));f.DataBoot();Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.AreEqual(before,File.ReadAllBytes(f.Disk));Assert.IsNull(DataCloudSdk.ReleasedRecovery);}
   using(var f=new Scope()){f.Setup();f.Platform.Identity=()=>Task.FromException<NativeSetIdentity>(new CloudFault(code,"identity cannot be admitted"));f.DataBoot();Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.IsFalse(File.Exists(f.Disk));}
  }
  [TestCase(false)][TestCase(true)]public void Missing_adapter_can_continue_local_but_cannot_initialize_missing_set(bool local){
   using var f=new Scope();if(local)f.SeedBook("pending");var before=local?File.ReadAllBytes(f.Disk):null;f.Setup(asyncFactory:true);DataCloudSdk.nativeRecoveryFactory=(s,t)=>Task.FromResult<RecoveryBinding>(null);f.DataBoot();Assert.AreEqual(local,f.CloudBoot().AllowsDependents);Assert.IsNull(DataCloudSdk.ReleasedRecovery);Assert.AreEqual(before,File.Exists(f.Disk)?File.ReadAllBytes(f.Disk):null);if(local){Assert.IsTrue(DataCloudSdk.State.Pending);Assert.AreEqual(37,DataSdk.Load(f.Key).Value.Level);}
  }
  [Test]public void Offline_local_edits_preserve_pending_import_and_cold_success_does_not_rebind_it(){
   using var f=new Scope();f.SeedBook("pending");f.Setup();f.Platform.Identity=()=>Task.FromException<NativeSetIdentity>(new CloudFault(DataCloudCode.Offline,"offline"));f.DataBoot();Assert.IsTrue(f.CloudBoot().AllowsDependents);var book=DataSdk.Active.Current.Book;var prior=DataSdk.Load(f.Key);var saved=f.Pump.Run(DataSdk.SaveAsync(f.Key,new Progress{Level=38},prior.Version));Assert.IsTrue(saved.IsSuccess);Assert.AreEqual(book,DataSdk.Active.Current.Book);Assert.IsTrue(DataCloudSdk.State.Pending);f.End();
   f.Setup();f.DataBoot();Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.AreEqual(38,DataSdk.Load(f.Key).Value.Level);Assert.AreEqual(book,DataSdk.Active.Current.Book);Assert.NotNull(DataCloudSdk.ReleasedRecovery);Assert.IsTrue(DataCloudSdk.State.Pending);Assert.AreEqual(0,f.Platform.Reads);
  }
 }
}