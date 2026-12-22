using System;
using System.Collections;
using System.Threading.Tasks;
using NUnit.Framework;
using RiseOn.Data.TestSupport;
using UnityEngine.TestTools;
namespace RiseOn.Data.PlayTests {
    public sealed class PlayerSnapshot { public int Level; public PlayerSnapshot() { } }
    public sealed class DataPlayTests {
        [UnityTest] public IEnumerator SaveSurvivesARestart() {
            var task = Scenario(); while (!task.IsCompleted) yield return null; if (task.IsFaulted) throw task.Exception.GetBaseException();
            static async Task Scenario() {
                var key = new DataKey<PlayerSnapshot>(Guid.NewGuid(), "Progress", 1);
                await using var save = await TestSave.OpenAsync(key);
                Assert.IsTrue((await DataSdk.SaveAsync(key, new PlayerSnapshot { Level = 8 }, DataSdk.Load(key).Version)).IsSuccess);
                Assert.IsTrue((await DataSdk.UpdateAsync(key, value => value.Level += 3)).IsSuccess);
                Assert.IsTrue((await save.ReopenAsync()).IsSuccess);
                Assert.AreEqual(11, DataSdk.Load(key).Value.Level);
            }
        }
    }
}