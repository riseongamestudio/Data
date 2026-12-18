﻿using System;
using System.Collections.Generic;
using RiseOn.Bootstrap;
using RiseOn.Serialization;
using UnityEngine;
namespace RiseOn.Data {
    [Serializable]
    internal sealed class DataSlotSettings {
        [SerializeField] internal string symbol = "Progress";
        [SerializeField] internal string guid = Guid.NewGuid().ToString("N");
        [SerializeField] internal SerType model;
        [SerializeField] internal int schema = 1;
        [SerializeField] internal SerType contract;
        [SerializeField] internal SerType legacyImporter;
        [SerializeField, HideInInspector] internal string appliedSymbol;
        [SerializeField, HideInInspector] internal string previousSymbol;
    }
    internal sealed class DataSettings : ScriptableObject {
        internal const string ResourceName = "RiseOnDataSettings";
        internal const string AssetPath = "Assets/RiseOn/Data/Resources/RiseOnDataSettings.asset";
        internal const string GeneratedDirectory = "Assets/RiseOn/Data/Generated";
        [SerializeField] internal List<DataSlotSettings> keys = new();
        [SerializeField] internal bool bindToDevice = true;
        // Provisioned by the project authoring pipeline; never generated at runtime.
        [SerializeField] internal string gameId;
        [SerializeField] internal string keyId;
        [SerializeField] internal string rootMaterialHex;
        [SerializeField] internal int saveBudget;
        internal bool TryReadSecurity(out Guid game, out Guid key, out byte[] root, out int budget) {
            game = key = Guid.Empty; root = null; budget = 0;
            if (!Guid.TryParse(gameId, out game) || game == Guid.Empty || !Guid.TryParse(keyId, out key) || key == Guid.Empty || string.IsNullOrWhiteSpace(rootMaterialHex)) return false;
            if (rootMaterialHex.Length != 64 || saveBudget < 1) return false;
            root = new byte[32];
            for (var i = 0; i < root.Length; i++) {
                if (!byte.TryParse(rootMaterialHex.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out root[i])) { root = null; return false; }
            }
            budget = saveBudget; return true;
        }
    [SerializeField, HideInInspector] internal string fingerprint;
        [SerializeField, HideInInspector] internal string appliedAuthoring;
        internal static DataSettings Current => Resources.Load<DataSettings>(ResourceName);

    }
}