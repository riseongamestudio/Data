using System;
using NUnit.Framework;
using RiseOn.Data.Cloud.Editor;

namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudWireTests {
        // Without a context a write could not name what it replaces, and an empty answer would prove nothing.
        [Test] public void NativeReadWithoutContextIsRejected() =>
            Assert.Throws<FormatException>(() => NativeWire.Read("{\"copies\":[]}"));

        [Test] public void DialogDescribesOnlyWhatThePlatformReported() {
            var text = new DataCloudText();
            var set = new SaveSet(Guid.NewGuid(), 1, Array.Empty<SavePart>(), Array.Empty<byte>());
            var unnamed = new DataCloudCopy(set, null, "  ", true);
            Assert.IsNull(unnamed.DeviceName);
            Assert.IsEmpty(text.Describe(unnamed));
            Assert.AreEqual("Pixel", text.Describe(new DataCloudCopy(set, null, "Pixel", true)));
            Assert.AreEqual(text.unavailable + "\nPixel", text.Describe(new DataCloudCopy(null, null, "Pixel", true)));
        }

        [Test] public void DialogShowsTheGamesOwnLine() {
            var text = new DataCloudText();
            var copy = new DataCloudCopy(new SaveSet(Guid.NewGuid(), 1, Array.Empty<SavePart>(), Array.Empty<byte>()), null, "Pixel", true);
            try {
                DataCloudSdk.DescribeSave = _ => "Level 23";
                Assert.AreEqual("Level 23\nPixel", text.Describe(copy));
                DataCloudSdk.DescribeSave = _ => throw new InvalidOperationException("game text");
                UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Exception, "InvalidOperationException: game text");
                Assert.AreEqual("Pixel", text.Describe(copy));
            } finally { DataCloudSdk.DescribeSave = null; }
        }

        [Test] public void SimulationSettingsPersistWithTheirScriptIdentity() {
            var settings = CloudSimulationSettings.instance;
            settings.Store();
            var script = UnityEditor.MonoScript.FromScriptableObject(settings);
            Assert.That(script, Is.Not.Null);
            Assert.That(script.GetClass(), Is.EqualTo(typeof(CloudSimulationSettings)));
            Assert.That(System.IO.File.Exists("UserSettings/RiseOn/DataCloudSimulation/Settings.asset"), Is.True);
        }
    }
}