using NUnit.Framework;
using UnityEngine;
using RiseOn.Data.Cloud.Editor;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class UnappliedSettingsTests {
        [Test] public void DiscardRestoresAuthoringButPreservesBootSettings() {
            var settings = ScriptableObject.CreateInstance<DataCloudSettings>();
            try {
                settings.keys.Add(new CloudSlotSettings { key = "test", budget = 1024 });
                settings.appliedAuthoring = CloudArtifacts.Authoring(settings);
                var applied = settings.appliedAuthoring;
                Assert.That(CloudArtifacts.HasPending(settings), Is.False);
                settings.keys[0].budget = 2048; settings.keys.Clear();
                settings.boot.Enabled = false;
                Assert.That(CloudArtifacts.HasPending(settings), Is.True);
                CloudArtifacts.Discard(settings);
                Assert.That(CloudArtifacts.Authoring(settings), Is.EqualTo(applied));
                Assert.That(CloudArtifacts.HasPending(settings), Is.False);
                Assert.That(settings.boot.Enabled, Is.False);
                Assert.That(settings.keys.Count, Is.EqualTo(1));
            } finally { Object.DestroyImmediate(settings); }
        }
    }
}