﻿using System;
using System.Linq;
using System.Reflection;

namespace RiseOn.Data.Tests {
    internal static class DataTestFixture {
        // Public synthetic test material, never a project credential or a root generator.
        internal const string SyntheticGameId = "11111111-1111-1111-1111-111111111111";
        internal const string SyntheticKeyId = "22222222-2222-2222-2222-222222222222";
        internal const string SyntheticRootHex = "0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f20";
        internal static byte[] SyntheticMaterial() => Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
        internal static SaveSetCodec PortableCodec() => SaveSetCodec.Portable(SyntheticMaterial(),
            new Guid(SyntheticGameId), new Guid(SyntheticKeyId), 65536);
        internal static void ConfigureSecurity(DataSettings settings) {
            settings.gameId = SyntheticGameId;
            settings.keyId = SyntheticKeyId;
            settings.rootMaterialHex = SyntheticRootHex;
            settings.saveBudget = 65536;
            settings.bindToDevice = true;
        }

        // Exercise the actual subsystem callback, including retirement and epoch rotation.
        internal static void ResetSession() => typeof(DataSdk)
            .GetMethod("ResetSession", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);

        internal static void RegisterWholeSet<T>(DataSettings settings, DataStorageLocation location, params DataKey<T>[] keys) where T : class, new() {
            foreach (var key in keys) DataCatalog.RegisterConstructed(key);
            DataCatalog.DeclareGenerated(DataCatalog.Signature(keys.Select(key =>
                (key.Id, key.Name, key.CurrentSchema, key.ModelType, key.ContractType))));
            DataSdk.RegisterSaveSet(() => {
                var catalog = DataCatalog.Provision();
                var profile = DataProfileFactory.CreateFromSettings(location, settings, DataBindingMode.On);
                return (profile.directory, profile.codec, catalog);
            }, false);
        }
    }
}