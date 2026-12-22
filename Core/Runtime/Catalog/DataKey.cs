﻿using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using System.Reflection;
namespace RiseOn.Data {
    public interface IDataContract<T> {
        JObject Migrate(int schema, JObject data);
        void Validate(T snapshot);
    }
    /// <summary>Optional initial state for a configured model. Return a fresh valid snapshot without IO.</summary>
    public interface IDataDefaultContract<T> : IDataContract<T> {
        T CreateDefault();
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
        internal abstract string Describe(int schema, byte[] bytes);
    }
    internal interface IDataLegacy {
        string PrimaryPath { get; }
        string BackupPath { get; }
        bool HasAuxiliaryData { get; }
        byte[] Decode(byte[] bytes);
    }
    public sealed class DataKey<T> : DataKey where T : class {
        private readonly IDataContract<T> contract;
        internal Type ContractType => contract?.GetType();
        internal void Bind(SaveSetCatalog catalog, Func<T> construct) {
            // A configured factory owns the decision. Nulls and exceptions must fail capture.
            if (contract is IDataDefaultContract<T> custom) catalog.Add(this, custom.CreateDefault);
            else catalog.Add(this, construct);
        }
        private readonly IDataLegacy legacy;
        private static readonly UTF8Encoding utf8 = new(false, true);
        public override Type ModelType => typeof(T);
        internal override IDataLegacy Legacy => legacy;
        // Only generated factories call this constructor. Models remain ordinary JSON types.
        public DataKey(Guid id, string name, int schema, IDataContract<T> contract = null, IDataLegacyImporter<T> importer = null) : base(id, name, schema) {
            this.contract = contract; legacy = importer == null ? null : new LegacyAdapter(this, importer);
        }
        private static bool checkedModel;
        private static void EnsureModel() {
            if (checkedModel) return;
            SnapshotContract.Check(typeof(T), new HashSet<Type>());
            checkedModel = true;
        }
        internal override byte[] Encode(object value) {
            if (value is not T typed || value.GetType() != typeof(T)) throw new ArgumentException("The snapshot must match the slot's concrete type.");
            EnsureModel();
            contract?.Validate(typed);
            using var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            using (var writer = new JsonTextWriter(text)) JsonSerializer.Create(SnapshotContract.Settings()).Serialize(writer, typed, typeof(T));
            return utf8.GetBytes(text.ToString());
        }
        internal override object Decode(int schema, byte[] bytes) {
            if (schema > CurrentSchema) throw new DataSchemaException(schema);
            if (schema < 1) throw new JsonSerializationException("Invalid schema.");
            EnsureModel();
            var json = utf8.GetString(bytes);
            if (schema != CurrentSchema) {
                if (contract == null) throw new MigrationException("This slot has no migration for the stored schema.");
                try { json = (contract.Migrate(schema, SnapshotContract.MigrationInput(json, typeof(T))) ?? throw new MigrationException("Migration returned null.")).ToString(Formatting.None); }
                catch (Exception error) { throw new MigrationException("Schema migration failed.", error); }
            }
            SnapshotContract.CheckWire(json, typeof(T));
            using var text = new StringReader(json); using var reader = new SnapshotContract.SnapshotReader(text, json);
            var value = JsonSerializer.Create(SnapshotContract.Settings()).Deserialize<T>(reader) ?? throw new JsonSerializationException("A snapshot cannot be null.");
            contract?.Validate(value);
            return value;
        }
        internal override System.Threading.Tasks.Task<DataResult<DataCommit>> Save(DataStore store, object draft, LocalVersion expected) { return store.SaveAsync(this, (T)draft, expected); }
        internal override string Describe(int schema, byte[] bytes) {
            var snapshot = (T)Decode(schema, bytes);
            using var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            using (var writer = new JsonTextWriter(text) { Formatting = Formatting.Indented }) JsonSerializer.Create(SnapshotContract.Settings()).Serialize(writer, snapshot, typeof(T));
            return text.ToString();
        }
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
    // Incompatible data is not proof of corruption. Keep both authenticated generations.
    internal sealed class SnapshotContractException : JsonSerializationException {
        internal SnapshotContractException(string message) : base(message) { }
    }
    internal static class SnapshotContract {
        private static readonly IContractResolver resolver = new SnapshotResolver();
        private sealed class SnapshotResolver : DefaultContractResolver {
            // Array covariance still permits runtime subtypes of a declared array.
            private static bool NeedsGuard(Type type) => type != null && (!type.IsSealed || type.IsArray);
            // Reflection on the leaf alone may collapse a public "new" member before
            // Json.NET resolves it. Each included base slot must survive independently.
            protected override IList<JsonProperty> CreateProperties(Type type, MemberSerialization mode) {
                var resolved = base.CreateProperties(type, mode);
                if (type.BaseType == null || type.BaseType == typeof(object) || type.IsValueType) return resolved;
                var declared = new Dictionary<string, MemberInfo>(StringComparer.Ordinal);
                var wire = new Dictionary<string, MemberInfo>(StringComparer.Ordinal);
                for (var level = type; level != null && level != typeof(object); level = level.BaseType) {
                    foreach (var member in base.GetSerializableMembers(level)) {
                        if (member.DeclaringType != level) continue;
                        var property = base.CreateProperty(member, mode);
                        if (property.Ignored) continue;
                        RequireDistinct(declared, member.Name, member);
                        RequireDistinct(wire, property.PropertyName, member);
                        var owner = declared[member.Name].DeclaringType;
                        if (!resolved.Any(p => !p.Ignored && p.DeclaringType == owner && p.UnderlyingName == member.Name))
                            throw new SnapshotContractException("Inherited snapshot member was excluded: " + member.Name);
                    }
                }
                return resolved;
            }
            private static void RequireDistinct(Dictionary<string, MemberInfo> seen, string key, MemberInfo member) {
                if (!seen.TryGetValue(key, out var prior)) seen.Add(key, member);
                else if (!SameSlot(prior, member))
                    throw new SnapshotContractException("Ambiguous inherited snapshot member: " + member.Name);
            }
            private static bool SameSlot(MemberInfo left, MemberInfo right) {
                if (left is not PropertyInfo a || right is not PropertyInfo b) return false;
                var first = a.GetGetMethod(true) ?? a.GetSetMethod(true);
                var second = b.GetGetMethod(true) ?? b.GetSetMethod(true);
                return first != null && second != null && first.IsVirtual &&
                    first.GetBaseDefinition().Equals(second.GetBaseDefinition());
            }
            protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization serialization) {
                var property = base.CreateProperty(member, serialization);
                if (!property.Ignored) {
                    if (property.Converter != null || property.ItemConverter != null) throw new JsonSerializationException("Custom member converters are unsupported.");
                    if (!property.Readable || !property.Writable || property.ShouldSerialize != null ||
                        property.ShouldDeserialize != null || property.GetIsSpecified != null || property.SetIsSpecified != null ||
                        property.ObjectCreationHandling.HasValue || property.TypeNameHandling.HasValue ||
                        property.ItemTypeNameHandling.HasValue || property.IsReference.HasValue || property.ItemIsReference.HasValue ||
                        property.NullValueHandling.HasValue || property.DefaultValueHandling.HasValue)
                        throw new SnapshotContractException("Snapshot members must support unconditional read and write: " + member.Name);
                    // A converter disables Json.NET's typed numeric read path even when CanRead
                    // is false. Sealed types cannot have a runtime subtype to guard.
                    if (NeedsGuard(property.PropertyType)) property.Converter = new ExactType(property.PropertyType);
                }
                return property;
            }
            protected override JsonArrayContract CreateArrayContract(Type type) {
                var contract = base.CreateArrayContract(type);
                if (contract.ItemConverter != null) throw new JsonSerializationException("Custom item converters are unsupported.");
                if (NeedsGuard(contract.CollectionItemType)) contract.ItemConverter = new ExactType(contract.CollectionItemType);
                return contract;
            }
            protected override JsonDictionaryContract CreateDictionaryContract(Type type) {
                var contract = base.CreateDictionaryContract(type);
                if (contract.DictionaryKeyType != typeof(string)) throw new JsonSerializationException("Snapshot dictionaries require string keys.");
                if (contract.ItemConverter != null) throw new JsonSerializationException("Custom item converters are unsupported.");
                if (NeedsGuard(contract.DictionaryValueType)) contract.ItemConverter = new ExactType(contract.DictionaryValueType);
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
        internal static JsonSerializerSettings Settings() => new JsonSerializerSettings {
            ContractResolver = resolver,
            TypeNameHandling = TypeNameHandling.None,
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            MissingMemberHandling = MissingMemberHandling.Error,
            DateParseHandling = DateParseHandling.None,
            Culture = System.Globalization.CultureInfo.InvariantCulture,
            CheckAdditionalContent = true
        };

        // Resolve the whole graph even if a default happens to contain a null or empty member.
        // Editor also walks this graph for linker preservation. Never run user constructors here.
        internal static void Check(Type type, HashSet<Type> seen) {
            if (!seen.Add(type)) return;
            if (type.IsPointer || type.IsByRef || type == typeof(object) || type.IsInterface || type.IsAbstract ||
                type.ContainsGenericParameters || typeof(Delegate).IsAssignableFrom(type) || typeof(UnityEngine.Object).IsAssignableFrom(type))
                throw new SnapshotContractException("Unsupported snapshot type: " + type);
            var contract = resolver.ResolveContract(type);
            if (contract.Converter != null || contract.IsReference == true ||
                contract.OnDeserializingCallbacks.Count != 0 ||
                contract.OnDeserializedCallbacks.Count != 0 || contract.OnErrorCallbacks.Count != 0)
                throw new SnapshotContractException("Unsupported snapshot conversion or lifecycle: " + type);
            if (Nullable.GetUnderlyingType(type) is Type underlying) { Check(underlying, seen); return; }
            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) ||
                type == typeof(Guid) || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)) return;
            if (type.IsArray && type.GetArrayRank() == 1) { Check(type.GetElementType(), seen); return; }
            if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(List<>) ||
                type.GetGenericTypeDefinition() == typeof(Dictionary<,>))) {
                foreach (var argument in type.GetGenericArguments()) Check(argument, seen);
                return;
            }
            if (contract is not JsonObjectContract model || model.OverrideCreator != null || model.ExtensionDataSetter != null ||
                model.ExtensionDataGetter != null || model.ItemIsReference == true || model.ItemTypeNameHandling.HasValue ||
                model.ItemConverter != null || model.ItemNullValueHandling.HasValue ||
                (type.IsClass && type.GetConstructor(Type.EmptyTypes) == null))
                throw new SnapshotContractException("Snapshot objects need an ordinary default constructor and explicit members: " + type);
            foreach (var property in model.Properties)
                if (!property.Ignored) Check(property.PropertyType, seen);
        }

        // Parse decimal and binary numbers from the original spelling. A Double DOM
        // would round money, while Decimal alone cannot hold all valid coordinates.
        // The original spelling must survive a writer round trip before the callback.
        internal sealed class SnapshotReader : JsonTextReader {
            private static readonly System.Globalization.CultureInfo invariant = System.Globalization.CultureInfo.InvariantCulture;
            private const System.Globalization.NumberStyles number = System.Globalization.NumberStyles.Float;
            private readonly string input;
            private int line = 1, start;
            internal SnapshotReader(TextReader text, string input) : base(text) {
                this.input = input;
                DateParseHandling = DateParseHandling.None;
                MaxDepth = 64;
                SupportMultipleContent = true;
            }
            // The bundled Json.NET reader normalizes "-0.0" to boxed +0 for both
            // Read and ReadAsDouble. Restore the original binary sign without
            // advancing the parser or changing its array index a second time.
            public override bool Read() {
                bool result = base.Read();
                if (result && TokenType == JsonToken.Float && Value is double value && value == 0d)
                    RestoreZero();
                // Json.NET gives Enum.ToObject a BigInteger for the upper half of
                // an unsigned 64-bit enum. Keep the existing index and exact value.
                if (result && TokenType == JsonToken.Integer && Value is System.Numerics.BigInteger wide &&
                    wide > long.MaxValue && wide <= ulong.MaxValue)
                    SetToken(JsonToken.Integer, (ulong)wide, false);
                return result;
            }
            public override double? ReadAsDouble() {
                var value = base.ReadAsDouble();
                if (value == 0d && TokenType == JsonToken.Float && RestoreZero()) return -0.0d;
                return value;
            }
            private bool RestoreZero() {
                var raw = Spelling();
                if (raw[0] != '-' || Canonical(raw).digits != "-0") return false;
                SetToken(JsonToken.Float, -0.0d, false);
                return true;
            }
            private string Spelling() {
                while (line < LineNumber && start < input.Length) {
                    var c = input[start++];
                    if (c != '\r' && c != '\n') continue;
                    if (c == '\r' && start < input.Length && input[start] == '\n') ++start;
                    ++line;
                }
                var end = start + LinePosition;
                if (line != LineNumber || end <= start || end > input.Length)
                    throw new SnapshotContractException("Migration number could not be verified.");
                var first = end;
                while (first > start && "0123456789eE.+-".IndexOf(input[first - 1]) >= 0) --first;
                if (first == end) throw new SnapshotContractException("Expected a finite JSON number.");
                return input.Substring(first, end - first);
            }
            internal void RequireIntegerSpelling() {
                // The permissive Json.NET grammar treats 012 as octal and accepts
                // hex. Once in the DOM these become indistinguishable from 10 or 16.
                var raw = Spelling();
                var first = start + LinePosition - raw.Length;
                if ((first > start && (input[first - 1] == 'x' || input[first - 1] == 'X')) ||
                    raw != ((IFormattable)Value).ToString(null, invariant))
                    throw new SnapshotContractException("Expected a decimal JSON integer.");
            }
            internal JValue Number(Type type, bool beforeCallback) {
                var raw = Spelling();
                var original = Canonical(raw);
                bool Matches(string written) => Canonical(written) == original;
                // An integer converted to a binary value can print the same short
                // digits even when its full integer value has changed.
                bool ExactInteger(double value) => TokenType != JsonToken.Integer ||
                    new System.Numerics.BigInteger(value).ToString(invariant) == raw;
                // The installed JValue(double) constructor caches both signs as positive
                // zero. An explicitly boxed value retains the sign through DOM writes.
                if (original.digits == "-0") {
                    if (!beforeCallback && type != typeof(float) && type != typeof(double))
                        throw new SnapshotContractException("The destination cannot preserve negative zero.");
                    return new JValue((object)(-0.0d));
                }
                // Only an exact unchanged wire path can prefer a declared binary type.
                // An unrecognized historical path has no inferred destination. In that
                // case require exact decimal or a binary spelling that writes identically.
                if (type == typeof(float) && float.TryParse(raw, number, invariant, out var single) &&
                    !float.IsInfinity(single) && ExactInteger(single) && Matches(JsonConvert.ToString(single))) return new JValue(single);
                if ((type == typeof(double) || type == typeof(float)) &&
                    double.TryParse(raw, number, invariant, out var real) && !double.IsInfinity(real) &&
                    ExactInteger(real) && Matches(JsonConvert.ToString(real)) && (beforeCallback || type == typeof(double))) return new JValue(real);
                if ((beforeCallback || type == typeof(decimal)) &&
                    decimal.TryParse(raw, number, invariant, out var amount) && Matches(JsonConvert.ToString(amount)))
                    return new JValue(amount);
                // A current member name does not prove the old value had its
                // current type. Let an explicit migration consume a finite binary
                // value, without weakening the pre-callback decimal money check.
                if (beforeCallback && type != typeof(decimal) && double.TryParse(raw, number, invariant, out var neutral) &&
                    !double.IsInfinity(neutral) && Matches(JsonConvert.ToString(neutral))) return new JValue(neutral);
                throw new SnapshotContractException("Migration number cannot be represented exactly.");
            }
            private static (string digits, long scale) Canonical(string value) {
                var exponent = value.IndexOf('e');
                if (exponent < 0) exponent = value.IndexOf('E');
                var power = exponent < 0 ? 0 : int.Parse(value.Substring(exponent + 1),
                    System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture);
                var mantissa = exponent < 0 ? value : value.Substring(0, exponent);
                var point = mantissa.IndexOf('.');
                var digits = mantissa.TrimStart('-').Replace(".", "").TrimStart('0');
                if (digits.Length == 0) return (mantissa[0] == '-' ? "-0" : "0", 0);
                var significant = digits.TrimEnd('0');
                long fraction = point < 0 ? 0 : mantissa.Length - point - 1;
                return ((mantissa[0] == '-' ? "-" : "") + significant, fraction - power - (digits.Length - significant.Length));
            }
        }

        internal static JObject MigrationInput(string json, Type type) {
            using var text = new StringReader(json);
            using var reader = new SnapshotReader(text, json);
            if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
                throw new SnapshotContractException("Migration expects a single object.");
            var input = (JObject)Visit(reader, type, true);
            if (reader.Read()) throw new SnapshotContractException("Unexpected data after migration input.");
            return input;
        }

        // Exact membership applies to the current wire format. A migration may see
        // old names and types but must consume or convert them explicitly. Validate
        // the callback output before Json.NET can coerce or narrow the values.
        internal static void CheckWire(string json, Type type) {
            using var text = new StringReader(json);
            using var reader = new SnapshotReader(text, json);
            if (!reader.Read()) throw new JsonSerializationException("Empty snapshot.");
            Visit(reader, type, false);
            if (reader.Read()) throw new SnapshotContractException("Unexpected data after the snapshot.");
        }

        // Match the serializer's token families. In particular Enum.ToObject
        // truncates out-of-range integers, even on checksummed current snapshots.
        // Flags combinations and unnamed in-range enum values remain legal.
        private static void RequireScalar(SnapshotReader reader, Type type) {
            var token = reader.TokenType;
            if (type == typeof(bool) && token == JsonToken.Boolean) return;
            if (token == JsonToken.String) {
                var text = (string)reader.Value;
                if (type == typeof(string) || type == typeof(byte[]) ||
                    (type == typeof(char) && text.Length == 1)) return;
                if (text.Length != 0 && (type == typeof(Guid) || type == typeof(DateTime) ||
                    type == typeof(DateTimeOffset) || type == typeof(TimeSpan))) return;
            }
            if (token is JsonToken.Integer or JsonToken.Float) {
                if (type == typeof(decimal) || type == typeof(float) || type == typeof(double)) {
                    reader.Number(type, false);
                    return;
                }
                if (token == JsonToken.Integer) {
                    var target = type.IsEnum ? Enum.GetUnderlyingType(type) : type;
                    var code = Type.GetTypeCode(target);
                    if (code >= TypeCode.SByte && code <= TypeCode.UInt64) {
                        if (reader.Value is System.Numerics.BigInteger wide) {
                            if (code == TypeCode.UInt64 && wide >= 0 && wide <= ulong.MaxValue) return;
                        } else {
                            try {
                                Convert.ChangeType(reader.Value, target, System.Globalization.CultureInfo.InvariantCulture);
                                return;
                            } catch (OverflowException) { /* Reject instead of truncating. */ }
                        }
                    }
                }
            }
            throw new SnapshotContractException("Snapshot value does not match the declared type: " + type);
        }

        private static JToken Visit(SnapshotReader reader, Type type, bool input) {
            if (reader.TokenType == JsonToken.Null) {
                if (!input && type.IsValueType && Nullable.GetUnderlyingType(type) == null)
                    throw new SnapshotContractException("Null in a non-nullable snapshot member.");
                return input ? JValue.CreateNull() : null;
            }
            if (type != null) type = Nullable.GetUnderlyingType(type) ?? type;
            var contract = type == null ? null : resolver.ResolveContract(type);
            if (reader.TokenType == JsonToken.StartObject) {
                var dictionary = contract as JsonDictionaryContract;
                var model = contract as JsonObjectContract;
                if (!input && model == null && dictionary == null)
                    throw new SnapshotContractException("Object in a non-object snapshot member.");
                var names = new HashSet<string>(StringComparer.Ordinal);
                var obj = input ? new JObject() : null;
                while (reader.Read()) {
                    if (reader.TokenType == JsonToken.EndObject) return obj;
                    if (reader.TokenType != JsonToken.PropertyName) break;
                    var name = (string)reader.Value;
                    if (!names.Add(name)) throw new SnapshotContractException("Duplicate snapshot member.");
                    var member = model?.Properties.GetProperty(name, StringComparison.Ordinal);
                    if (!input && dictionary == null && (member == null || member.Ignored))
                        throw new SnapshotContractException("Snapshot member is not in the declared schema.");
                    if (!reader.Read()) break;
                    var child = dictionary?.DictionaryValueType ?? (member?.Ignored == false ? member.PropertyType : null);
                    var value = Visit(reader, child, input);
                    obj?.Add(name, value);
                }
            } else if (reader.TokenType == JsonToken.StartArray && (input || contract is JsonArrayContract)) {
                var array = input ? new JArray() : null;
                var element = (contract as JsonArrayContract)?.CollectionItemType;
                while (reader.Read()) {
                    if (reader.TokenType == JsonToken.EndArray) return array;
                    var value = Visit(reader, element, input);
                    array?.Add(value);
                }
            } else if (reader.TokenType is JsonToken.Integer or JsonToken.Float or JsonToken.Boolean or JsonToken.String) {
                if (reader.TokenType == JsonToken.Integer) reader.RequireIntegerSpelling();
                if (!input) {
                    RequireScalar(reader, type);
                    return null;
                }
                if (reader.TokenType == JsonToken.Float) return reader.Number(type, true);
                return new JValue(reader.Value);
            }
            throw new JsonSerializationException("Unexpected snapshot token.");
        }
    }
    public sealed class DataSchemaException : Exception { public int Schema { get; } public DataSchemaException(int schema) : base($"Unsupported schema {schema}.") { Schema = schema; } }
    internal sealed class MigrationException : Exception { internal MigrationException(string message, Exception inner = null) : base(message, inner) { } }
    public static class DataCatalog {
        private static readonly Dictionary<Guid, DataKey> entries = new();
        public static IReadOnlyCollection<DataKey> Keys => new List<DataKey>(entries.Values).AsReadOnly();
        public static void RegisterGenerated(DataKey key) {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (entries.TryGetValue(key.Id, out var old) && ReferenceEquals(old, key)) return;
            if (sealedRoster || old != null) Reject();
            entries.Add(key.Id, key);
        }
        /// <summary>Generated typed registration preserves the factory required by the whole set.</summary>
        public static void RegisterGenerated<T>(DataKey<T> key) where T : class, new() {
            RegisterConstructed(key);
        }
        private static readonly Dictionary<Guid, (Type contract, Action<SaveSetCatalog> bind)> bindings = new();
        private static string expected;
        private static bool conflict, sealedRoster;
        private static object epoch = new object();
        private static void Reject() {
            conflict = true;
            throw new InvalidOperationException("Duplicate or late Data registration.");
        }
        // A callback cannot hide a rejected mutation by catching the exception. Reset
        // rotates the identity even when the next catalog contains the same key objects.
        internal static object Seal() {
            if (conflict) throw new InvalidOperationException("Conflicting Data registrations.");
            sealedRoster = true;
            return epoch;
        }
        internal static bool Owns(object identity) => identity == epoch && sealedRoster && !conflict;

        /// <summary>Called by generated code for settings and assembly slots.</summary>
        public static void RegisterConstructed<T>(DataKey<T> key) where T : class, new() {
            RegisterGenerated((DataKey)key);
            if (bindings.ContainsKey(key.Id)) return;
            if (sealedRoster) Reject();
            bindings[key.Id] = (key.ContractType, catalog => key.Bind(catalog, () => new T()));
        }

        /// <summary>Called by the applied project catalog, independently of per-assembly callbacks.</summary>
        public static void DeclareGenerated(string signature) {
            if (string.IsNullOrEmpty(signature) || (sealedRoster && expected == null) || (expected != null && expected != signature)) {
                conflict = true;
                throw new InvalidOperationException("Inconsistent generated Data catalogs.");
            }
            expected = signature;
        }

        // A build-consistency check only. The authenticated wire manifest remains authoritative on disk.
        internal static string Signature(IEnumerable<(Guid id, string name, int schema, Type model, Type contract)> slots) {
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output, Encoding.UTF8, true);
            foreach (var slot in slots.OrderBy(x => x.id)) {
                writer.Write(slot.id.ToByteArray());
                writer.Write(slot.name);
                writer.Write(slot.schema);
                WriteType(slot.model);
                writer.Write(slot.contract != null);
                if (slot.contract != null) WriteType(slot.contract);
            }
            writer.Flush();
            return Envelope.HashText(output.ToArray());

            void WriteType(Type type) {
                writer.Write(type.Assembly.GetName().Name);
                writer.Write(type.FullName);
            }
        }

        internal static string RegisteredSignature() => Signature(entries.Values.Select(k => (k.Id, k.Name, k.CurrentSchema, k.ModelType, bindings[k.Id].contract)));

        internal static SaveSetCatalog Provision() {
            if (conflict || expected == null || entries.Count == 0 || entries.Count != bindings.Count ||
                expected != RegisteredSignature())
                throw new InvalidOperationException("Missing or stale generated Data registrations. Rebuild the applied catalog.");
            var catalog = new SaveSetCatalog();
            var visited = new HashSet<Type>();
            foreach (var key in entries.Values.OrderBy(k => k.Id)) {
                SnapshotContract.Check(key.ModelType, visited);
                bindings[key.Id].bind(catalog);
            }
            catalog.RequireExact(Keys);
            catalog.Freeze();
            return catalog;
        }
        internal static void Clear() {
            epoch = new object();
            sealedRoster = false;
            entries.Clear();
            bindings.Clear();
            expected = null;
            conflict = false;
        }
    }
}