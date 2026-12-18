﻿using RiseOn.Core.TestSupport;
using NUnit.Framework;
using UnityEngine;
using RiseOn.Data.Editor;
namespace RiseOn.Data.Tests {
    public sealed class UnappliedSettingsTests {
        [Test] public void DiscardRestoresAuthoring() {
            var settings = ScriptableObject.CreateInstance<DataSettings>();
            try {
                settings.keys.Add(new DataSlotSettings { symbol = "Progress" });
                settings.appliedAuthoring = DataArtifacts.Authoring(settings);
                var applied = settings.appliedAuthoring;
                Assert.That(DataArtifacts.HasPending(settings), Is.False);
                settings.keys[0].symbol = "Edited"; settings.keys.Add(new DataSlotSettings());
                Assert.That(DataArtifacts.HasPending(settings), Is.True);
                ActionTestUtility.Run(() => DataArtifacts.Discard(settings));
                Assert.That(DataArtifacts.Authoring(settings), Is.EqualTo(applied));
                Assert.That(DataArtifacts.HasPending(settings), Is.False);
                Assert.That(settings.keys.Count, Is.EqualTo(1));
            } finally { Object.DestroyImmediate(settings); }
        }
    }
}