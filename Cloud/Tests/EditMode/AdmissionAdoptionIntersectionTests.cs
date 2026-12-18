﻿using System; using System.IO; using System.Linq; using System.Collections.Generic; using System.Threading.Tasks;
using NUnit.Framework; using RiseOn.Auth;
namespace RiseOn.Data.Cloud.Tests {
 public partial class NativeAdmissionBootTests {
  static readonly string OldGuid="41333333333333333333333333333333";
  static string Evidence(Scope f,bool previous,string suffix=".data") {
   var dir=previous?f.Previous:f.Root;Directory.CreateDirectory(dir);
   var path=Path.Combine(dir,OldGuid+suffix);File.WriteAllBytes(path,new byte[]{11,29,47});return path;
  }
  static Dictionary<string,string> DiskImage(Scope f)=>Directory.GetFiles(f.Root,"*",SearchOption.AllDirectories).ToDictionary(x=>x,x=>Convert.ToBase64String(File.ReadAllBytes(x)));
  static void DiskExact(Scope f,Dictionary<string,string> before) {
   var after=DiskImage(f);CollectionAssert.AreEquivalent(before.Keys,after.Keys);foreach(var row in before)Assert.AreEqual(row.Value,after[row.Key],row.Key);
  }
  [TestCase("unknown")][TestCase("offline")][TestCase("unavailable")][TestCase("guest")][TestCase("unresolved")]
  public void Initial_perkey_evidence_refuses_cloud_and_local_admission_before_any_default_capture(string mode) {
   foreach(bool previous in new[]{false,true})foreach(bool lost in new[]{false,true})
   foreach(var suffix in new[]{".data",".data.bak",".data.imported",".data.tmp",".data.bak.rejected-44444444444444444444444444444444"}) {
    using var f=new Scope();f.Setup(mode=="guest"?AuthStatus.LocalOnly:mode=="unresolved"?(AuthStatus)0:AuthStatus.SignedIn);
    if(mode=="offline"||mode=="unavailable") f.Platform.Identity=()=>Task.FromException<NativeSetIdentity>(new CloudFault(mode=="offline"?DataCloudCode.Offline:DataCloudCode.Unavailable,"unavailable"));
    Evidence(f,previous,suffix);if(lost){File.WriteAllBytes(f.Disk,new byte[]{1,9});File.WriteAllBytes(f.Disk+".bak",new byte[]{2,8});}
    var before=DiskImage(f);var result=f.Pump.Run(DataSdk.Boot.ExecuteAsync(null,default));
    Assert.IsFalse(result.AllowsDependents);Assert.AreEqual(DataCode.UpgradeRequired,f.Pump.Run(DataSdk.OpenAsync(default)).Code);
    Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);Assert.AreEqual(0,f.Captures);Assert.AreEqual(0,f.Platform.Identities);Assert.AreEqual(0,f.Platform.Reads);DiskExact(f,before);
   }
  }
  [TestCase("unknown")][TestCase("offline")][TestCase("unavailable")][TestCase("unresolved")]
  public void Evidence_arriving_while_waiting_does_not_turn_empty_or_unavailable_into_defaults(string mode) {
   foreach(bool previous in new[]{false,true}) {
    using var f=new Scope();f.Setup(mode=="unresolved"?(AuthStatus)0:AuthStatus.SignedIn);f.DataBoot();Evidence(f,previous);var before=DiskImage(f);
    if(mode=="offline"||mode=="unavailable")f.Platform.Identity=()=>Task.FromException<NativeSetIdentity>(new CloudFault(mode=="offline"?DataCloudCode.Offline:DataCloudCode.Unavailable,"identity unavailable"));
    Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.AreEqual(0,f.Captures);Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);DiskExact(f,before);
   }
  }
  [TestCase(false)][TestCase(true)]
  public void Late_evidence_blocks_guest_defaults_before_factory_capture(bool previous) {
   using var f=new Scope();f.Setup(AuthStatus.LocalOnly);f.DataBoot();Evidence(f,previous);var before=DiskImage(f);
   Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.AreEqual(0,f.Captures);Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);DiskExact(f,before);
  }
  [TestCase("guest")][TestCase("owned")][TestCase("pending")]
  public void Valid_local_with_retained_perkey_evidence_continues_without_capture_or_rebinding(string kind) {
   using var f=new Scope();f.SeedBook(kind);f.Setup();Evidence(f,true);var before=DiskImage(f);
   f.Platform.Identity=()=>Task.FromException<NativeSetIdentity>(new CloudFault(DataCloudCode.Unavailable,"offline"));f.DataBoot();
   Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.AreEqual(37,DataSdk.Load(f.Key).Value.Level);Assert.AreEqual(0,f.Captures);Assert.IsNull(DataCloudSdk.ReleasedRecovery);DiskExact(f,before);
  }
  [TestCase(false)][TestCase(true)]
  public void Late_perkey_evidence_blocks_confirmed_absence_before_default_capture(bool previous) {
   using var f=new Scope();f.Setup();f.Platform.CanConfirmAbsence=true;f.DataBoot();Evidence(f,previous);var before=DiskImage(f);
   Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.AreEqual(1,f.Platform.Reads);Assert.AreEqual(0,f.Captures);Assert.IsFalse(DataSdk.Load(f.Key).IsSuccess);DiskExact(f,before);
  }
  [Test]public void Verified_absence_without_perkey_evidence_retains_audited_default_policy() {
   using var f=new Scope();f.Setup();f.Platform.CanConfirmAbsence=true;f.DataBoot();
   Assert.IsTrue(f.CloudBoot().AllowsDependents);Assert.AreEqual(1,f.Captures);Assert.AreEqual(1,DataSdk.Load(f.Key).Value.Level);Assert.AreEqual(SetBootPath.AbsentDefaults,((SaveSetBoot)DataSdk.BootIdentity).Path);
  }
  [Test]public void Unknown_empty_two_cold_starts_and_late_identity_never_invoke_defaults() {
   using var f=new Scope();for(int i=0;i<2;i++){f.Setup();f.DataBoot();Assert.IsFalse(f.CloudBoot().AllowsDependents);Assert.AreEqual(0,f.Captures);Assert.IsFalse(File.Exists(f.Disk));f.End();}
  }
 }
}