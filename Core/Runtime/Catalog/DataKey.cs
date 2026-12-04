using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using System.Reflection;
namespace RiseOn.Data {
    public interface IDataContract<T> {
        JObject Migrate(int schema, JObject data);
        void Validate(T snapshot);
    }
    public interface IDataLegacyImporter<T> {
        string PrimaryPath { get; }
        string BackupPath { get; }
        bool HasAuxiliaryData { get; }
        /// <summary>Bytes are null only when both files are missing and auxiliary data exists.</summary>
        T Decode(byte[] bytes);
    }
    public abstract class DataKey {
        public Guid Id { get; }
        public string Name { get; }
        public int CurrentSchema { get; }
        public abstract Type ModelType { get; }
        internal DataKey(Guid id, string name, int schema) {
            if (id == Guid.Empty || string.IsNullOrWhiteSpace(name) || schema < 1) throw new ArgumentException("A slot requires a stable GUID, symbol and positive schema.");
            Id = id; Name = name; CurrentSchema = schema;
        }
        internal abstract byte[] Encode(object value);
        internal abstract object Decode(int schema, byte[] bytes);
        internal abstract IDataLegacy Legacy { get; }
        internal abstract System.Threading.Tasks.Task<DataResult<DataCommit>> Save(DataStore store, object draft, LocalVersion expected);
#if UNITY_EDITOR || DEBUG_TOOLS
        internal abstract string Describe(int schema, byte[] bytes);
#endif
    }
    internal interface IDataLegacy {
        string PrimaryPath { get; }
        string BackupPath { get; }
        bool HasAuxiliaryData { get; }
        byte[] Decode(byte[] bytes);
    }
    public sealed class DataKey<T> : DataKey where T : class {
        private readonly IDataContract<T> contract;
        private readonly IDataLegacy legacy;
        private static readonly UTF8Encoding utf8 = new(false, true);
        public override Type ModelType => typeof(T);
        internal override IDataLegacy Legacy => legacy;
        // Only generated factories call this constructor. Models remain ordinary JSON types.
        public DataKey(Guid id, string name, int schema, IDataContract<T> contract = null, IDataLegacyImporter<T> importer = null) : base(id, name, schema) {
            this.contract = contract; legacy = importer == null ? null : new LegacyAdapter(this, importer);
        }
        internal override byte[] Encode(object value) {
            if (value is not T typed || value.GetType() != typeof(T)) throw new ArgumentException("The snapshot must match the slot's concrete type.");
            contract?.Validate(typed);
            using var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            using (var writer = new JsonTextWriter(text)) JsonSerializer.Create(Settings()).Serialize(writer, typed, typeof(T));
            return utf8.GetBytes(text.ToString());
        }
        internal override object Decode(int schema, byte[] bytes) {
            if (schema > CurrentSchema) throw new DataSchemaException(schema);
            if (schema < 1) throw new JsonSerializationException("Invalid schema.");
            var json = utf8.GetString(bytes);
            if (schema != CurrentSchema) {
                if (contract == null) throw new MigrationException("This slot has no migration for the stored schema.");
                try { json = (contract.Migrate(schema, JObject.Parse(json)) ?? throw new MigrationException("Migration returned null.")).ToString(Formatting.None); }
                catch (Exception error) { throw new MigrationException("Schema migration failed.", error); }
            }
            using var text = new StringReader(json); using var reader = new JsonTextReader(text);
            var value = JsonSerializer.Create(Settings()).Deserialize<T>(reader) ?? throw new JsonSerializationException("A snapshot cannot be null.");
            contract?.Validate(value);
            return value;
        }
        internal override System.Threading.Tasks.Task<DataResult<DataCommit>> Save(DataStore store, object draft, LocalVersion expected) { return store.SaveAsync(this, (T)draft, expected); }
#if UNITY_EDITOR || DEBUG_TOOLS
        internal override string Describe(int schema, byte[] bytes) {
            var snapshot = (T)Decode(schema, bytes);
            using var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            using (var writer = new JsonTextWriter(text) { Formatting = Formatting.Indented }) JsonSerializer.Create(Settings()).Serialize(writer, snapshot, typeof(T));
            return text.ToString();
        }
#endif
        private static readonly IContractResolver resolver = new SnapshotResolver();
        private sealed class SnapshotResolver : DefaultContractResolver {
            protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization serialization) {
                var property = base.CreateProperty(member, serialization);
                if (!property.Ignored) {
                    if (property.Converter != null || property.ItemConverter != null) throw new JsonSerializationException("Custom member converters are unsupported.");
                    property.Converter = new ExactType(property.PropertyType);
                }
                return property;
            }
            protected override JsonArrayContract CreateArrayContract(Type type) {
                var contract = base.CreateArrayContract(type);
                if (contract.ItemConverter != null) throw new JsonSerializationException("Custom item converters are unsupported.");
                contract.ItemConverter = new ExactType(contract.CollectionItemType);
                return contract;
            }
            protected override JsonDictionaryContract CreateDictionaryContract(Type type) {
                var contract = base.CreateDictionaryContract(type);
                if (contract.DictionaryKeyType != typeof(string)) throw new JsonSerializationException("Snapshot dictionaries require string keys.");
                if (contract.ItemConverter != null) throw new JsonSerializationException("Custom item converters are unsupported.");
                contract.ItemConverter = new ExactType(contract.DictionaryValueType);
                return contract;
            }
        }
        private sealed class ExactType : JsonConverter {
            private readonly Type expected;
            internal ExactType(Type expected) { this.expected = Nullable.GetUnderlyingType(expected) ?? expected; }
            public override bool CanRead => false;
            public override bool CanConvert(Type type) { return true; }
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer) {
                if (value != null && value.GetType() != expected) throw new JsonSerializationException("Snapshot subtype is unsupported. Expected " + expected + "; received " + value.GetType());
                serializer.Serialize(writer, value, expected);
            }
            public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer) { throw new NotSupportedException(); }
        }
        private static JsonSerializerSettings Settings() { return new JsonSerializerSettings { ContractResolver = resolver, TypeNameHandling = TypeNameHandling.None, DateParseHandling = DateParseHandling.None, Culture = System.Globalization.CultureInfo.InvariantCulture, CheckAdditionalContent = true }; }
        private sealed class LegacyAdapter : IDataLegacy {
            private readonly DataKey<T> key;
            private readonly IDataLegacyImporter<T> importer;
            internal LegacyAdapter(DataKey<T> key, IDataLegacyImporter<T> importer) { this.key = key; this.importer = importer; }
            public string PrimaryPath => importer.PrimaryPath;
            public string BackupPath => importer.BackupPath;
            public bool HasAuxiliaryData => importer.HasAuxiliaryData;
            public byte[] Decode(byte[] bytes) { return key.Encode(importer.Decode(bytes == null ? null : (byte[])bytes.Clone())); }
        }
    }
    public sealed class DataSchemaException : Exception { public int Schema { get; } public DataSchemaException(int schema) : base($"Unsupported schema {schema}.") { Schema = schema; } }
    internal sealed class MigrationException : Exception { internal MigrationException(string message, Exception inner = null) : base(message, inner) { } }
    public static class DataCatalog {
        private static readonly Dictionary<Guid, DataKey> entries = new();
        public static IReadOnlyCollection<DataKey> Keys => new List<DataKey>(entries.Values).AsReadOnly();
        public static void RegisterGenerated(DataKey key) {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (entries.TryGetValue(key.Id, out var old) && !ReferenceEquals(old, key)) throw new InvalidOperationException($"Duplicate Data GUID {key.Id}.");
            entries[key.Id] = key;
        }
        internal static void Clear() { entries.Clear(); }
    }
}