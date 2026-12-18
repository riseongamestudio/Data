﻿using RiseOn.Data;
using UnityEngine;
using UnityEngine.UIElements;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Data.Cloud;
[assembly: DataSlot("75d23cb8cc9843059089f25bbf3831a1", "CloudFixture", typeof(CloudFixtureProgress))]
[assembly: DataSlot("b01e47a260284e4fa727d60f210078cb", "CloudFixtureWithAnIntentionallyLongNameForNarrowSettings", typeof(CloudFixtureProgress))]
public class CloudFixtureProgress { public int Level; }
public class CloudFixtureView : MonoBehaviour, IDataCloudConflictView {
    public UIDocument Document => GetComponent<UIDocument>();
    public Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, CancellationToken token) { return Task.FromResult(DataCloudChoice.Defer); }
}