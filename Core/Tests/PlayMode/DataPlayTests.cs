﻿using System;
using System.Collections;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;
namespace RiseOn.Data.PlayTests {
    public sealed class PlayerSnapshot { public int Level; public PlayerSnapshot() { } }
    public sealed class DataPlayTests {
        [UnityTest] public IEnumerator CheckpointImportAndReopen() {
            var task = Scenario(); while (!task.IsCompleted) yield return null; if (task.IsFaulted) throw task.Exception.GetBaseException();
            static async Task Scenario() {
                var path = Path.GetFullPath("Library/RiseOn/DataPlayTests/" + Guid.NewGuid().ToString("N"));
                var key = new DataKey<PlayerSnapshot>(Guid.NewGuid(), "Progress", 1);
                var store = new DataStore(path, new[] { key }); await store.BootAsync();
                var events = 0; using var observation = store.ObserveChanges(new[] { key }, _ => events++);
                var first = await store.SaveAsync(key, new PlayerSnapshot { Level = 8 }, store.Load(key).Version); Assert.IsTrue(first.IsSuccess);
                var encoded = store.EncodeSnapshot(key, new PlayerSnapshot { Level = 11 });
                var imported = await store.ImportAsync(key, 1, encoded.Value, first.Value.Version, "Replay"); Assert.IsTrue(imported.IsSuccess); Assert.AreEqual(3, events);
                Assert.AreEqual(11, store.Load(key).Value.Level); await store.FlushAsync(); store.Dispose();
                using var reopened = new DataStore(path, new[] { key }); Assert.IsTrue((await reopened.BootAsync()).IsSuccess); Assert.AreEqual(11, reopened.Load(key).Value.Level);
            }
        }
    }
}