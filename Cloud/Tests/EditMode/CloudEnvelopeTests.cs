﻿using System;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudEnvelopeTests {
        private static CloudEnvelope Envelope(Guid id) { var bytes = Encoding.UTF8.GetBytes("{\"Level\":2}"); return new CloudEnvelope { slot = id, schema = 1, owner = "Android:test", commit = Guid.NewGuid().ToString("N"), payload = bytes, digest = CloudEnvelope.Hash(bytes) }; }
        [Test] public void RoundTripIncludesLineageAndExactBytes() { var id = Guid.NewGuid(); var value = Envelope(id); value.parent = Guid.NewGuid().ToString("N"); value.discarded = new[] { Guid.NewGuid().ToString("N") }; var result = CloudEnvelope.Decode(value.Encode(), id); Assert.That(result.payload, Is.EqualTo(value.payload)); Assert.That(result.parent, Is.EqualTo(value.parent)); Assert.That(result.discarded, Is.EqualTo(value.discarded)); }
        [TestCase("digest", "wrong")]
        [TestCase("owner", "")]
        [TestCase("commit", "invalid")]
        [TestCase("payload", "invalid base64")]
        public void InvalidEnvelopeIsNotMissing(string property, string value) { var id = Guid.NewGuid(); var json = JObject.Parse(Encoding.UTF8.GetString(Envelope(id).Encode())); json[property] = value; Assert.Catch(() => CloudEnvelope.Decode(Encoding.UTF8.GetBytes(json.ToString()), id)); }
        [Test] public void WrongSlotIsRejected() { var value = Envelope(Guid.NewGuid()); Assert.Catch(() => CloudEnvelope.Decode(value.Encode(), Guid.NewGuid())); }
        [Test] public void FutureFormatIsRejected() { var id = Guid.NewGuid(); var json = JObject.Parse(Encoding.UTF8.GetString(Envelope(id).Encode())); json["format"] = 2; Assert.Catch(() => CloudEnvelope.Decode(Encoding.UTF8.GetBytes(json.ToString()), id)); }
        [Test] public void TrailingContentIsRejected() { var id = Guid.NewGuid(); Assert.Catch(() => CloudEnvelope.Decode(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Envelope(id).Encode()) + " {}"), id)); }
        [Test] public void MissingDeviceAndTimeAreExplicit() { var value = new DataCloudCopy(null, null, true); Assert.That(value.DeviceName, Is.EqualTo("Không rõ")); Assert.That(NativeWire.Describe(value), Does.Contain("Không rõ")); }
        [Test] public void NativeMissNeedsProvenance() { Assert.Catch(() => NativeWire.Read("{\"missing\":true,\"copies\":[]}")); }
        [Test] public void SimulationSettingsPersistWithTheirScriptIdentity() {
            var settings = Editor.CloudSimulationSettings.instance; settings.Store();
            var script = UnityEditor.MonoScript.FromScriptableObject(settings);
            Assert.That(script, Is.Not.Null); Assert.That(script.GetClass(), Is.EqualTo(typeof(Editor.CloudSimulationSettings)));
            Assert.That(System.IO.File.Exists("Library/RiseOn/DataCloudSimulation/Settings.asset"), Is.True);
        }
    }
}