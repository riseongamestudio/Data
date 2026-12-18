﻿using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RiseOn.Data.Editor {
    internal static class DataAuthoringReview {
        [Serializable] private sealed class SnapshotFields {
            public List<DataSlotSettings> keys;
            public bool bindToDevice;
            public string gameId;
            public string keyId;
            public int saveBudget;
        }
        internal static string Snapshot(DataSettings settings) => JsonUtility.ToJson(new SnapshotFields {
            keys = settings.keys, bindToDevice = settings.bindToDevice,
            gameId = settings.gameId, keyId = settings.keyId, saveBudget = settings.saveBudget
        });
        internal static string WithoutMaterial(string snapshot) {
            var previous = JObject.Parse(snapshot);
            var authoring = new JObject();
            foreach (var field in new[] { "keys", "bindToDevice", "gameId", "keyId", "saveBudget" })
                if (previous.TryGetValue(field, StringComparison.Ordinal, out var value)) authoring[field] = value.DeepClone();
            return authoring.ToString(Formatting.None);
        }
    }
}