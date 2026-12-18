﻿using System;
using System.Collections.Generic;
using System.ComponentModel;
namespace RiseOn.Data.Cloud {
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class DataCloudCatalog {
        internal static readonly Dictionary<Guid, CloudBinding> bindings = new();
        public static void RegisterGenerated<T>(DataKey<T> key, int byteBudget) where T : class {
            if (key == null || byteBudget < 1) throw new ArgumentException("Cloud bindings require a Data key and measured byte budget.");
            // Announce account recovery before touching generated bindings. A late
            // announcement must not mutate a running local Data session.
            DataSdk.RequireCloudRecovery();
            if (bindings.TryGetValue(key.Id, out var previous)) {
                if (ReferenceEquals(previous.Key, key) && previous.Budget == byteBudget) return;
                throw new InvalidOperationException("Duplicate cloud binding.");
            }
            bindings.Add(key.Id, new CloudBinding<T>(key, byteBudget));
        }
    }
    internal abstract class CloudBinding {
        internal DataKey Key { get; }
        internal int Budget { get; }
        internal LocalVersion version;
        protected CloudBinding(DataKey key, int budget) { Key = key; Budget = budget; }
        internal abstract string Validate(int schema, byte[] bytes);
        internal abstract string Describe(int schema, byte[] bytes);
        internal CommittedSnapshot Read() { return DataSdk.ReadCommittedBytes(Key, version); }
    }
    internal sealed class CloudBinding<T> : CloudBinding where T : class {
        private readonly DataKey<T> key;
        internal CloudBinding(DataKey<T> key, int budget) : base(key, budget) { this.key = key; }
        internal override string Validate(int schema, byte[] bytes) { var result = DataSdk.DecodeSnapshot(key, schema, bytes); return result.IsSuccess ? null : result.ToString(); }
        internal override string Describe(int schema, byte[] bytes) {
            var decoded = DataSdk.DecodeSnapshot(key, schema, bytes);
            if (!decoded.IsSuccess) return decoded.ToString();
            var encoded = DataSdk.EncodeSnapshot(key, decoded.Value);
            return encoded.IsSuccess ? System.Text.Encoding.UTF8.GetString(encoded.Value) : encoded.ToString();
        }
    }
}