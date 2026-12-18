﻿using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RiseOn.Data.Cloud {
    internal sealed class CloudEnvelope {
        internal Guid slot;
        internal int schema;
        internal string owner;
        internal string commit;
        internal string parent;
        internal string[] discarded = Array.Empty<string>();
        internal byte[] payload;
        internal string digest;
        internal DateTime? savedUtc;
        internal string device;
        internal byte[] Encode() {
            return Encoding.UTF8.GetBytes(new JObject {
                ["format"] = 1, ["slot"] = slot.ToString("N"), ["schema"] = schema, ["owner"] = owner,
                ["commit"] = commit, ["parent"] = parent, ["discarded"] = new JArray(discarded),
                ["digest"] = digest, ["payload"] = Convert.ToBase64String(payload),
                ["savedUtc"] = savedUtc?.ToString("O"), ["device"] = device
            }.ToString(Formatting.None));
        }
        internal static CloudEnvelope Decode(byte[] bytes, Guid slot) {
            using var text = new System.IO.StringReader(new UTF8Encoding(false, true).GetString(bytes));
            using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None };
            var json = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new FormatException("Trailing remote content.");
            var result = new CloudEnvelope {
                slot = Guid.ParseExact((string)json["slot"], "N"), schema = (int)json["schema"], owner = (string)json["owner"],
                commit = (string)json["commit"], parent = (string)json["parent"], discarded = json["discarded"]?.Values<string>().ToArray() ?? Array.Empty<string>(),
                payload = Convert.FromBase64String((string)json["payload"]), digest = (string)json["digest"],
                savedUtc = DateTime.TryParse((string)json["savedUtc"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var time) ? time.ToUniversalTime() : null,
                device = (string)json["device"]
            };
            if ((int)json["format"] is not 1 || result.slot != slot || result.schema < 1 || string.IsNullOrEmpty(result.owner) || !Guid.TryParseExact(result.commit, "N", out _) || result.digest != Hash(result.payload)) throw new FormatException("Invalid cloud envelope, slot, owner, commit, or digest.");
            return result;
        }
        internal static string Hash(byte[] bytes) { using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
    internal sealed class CloudBook {
        internal const string Namespace = "RiseOn.Data.Cloud.v1";
        internal string owner, identity, baseline, baselineDigest, receiptCheckpoint, pendingCommit, pendingDigest, pendingCheckpoint;
        internal string localCheckpoint, localCommit, device;
        internal DateTime? savedUtc;
        internal static CloudBook Read(CommittedSnapshot snapshot) {
            var bytes = snapshot.GetMetadata(Namespace).Bytes;
            if (bytes.Length is 0) return new CloudBook();
            var json = JObject.Parse(new UTF8Encoding(false, true).GetString(bytes));
            if ((int?)json["format"] is not 1) throw new FormatException("Unsupported cloud bookkeeping format.");
            return new CloudBook { owner = (string)json["owner"], identity = (string)json["identity"], baseline = (string)json["baseline"], baselineDigest = (string)json["baselineDigest"], receiptCheckpoint = (string)json["receipt"], pendingCommit = (string)json["pendingCommit"], pendingDigest = (string)json["pendingDigest"], pendingCheckpoint = (string)json["pendingCheckpoint"], localCheckpoint = (string)json["localCheckpoint"], localCommit = (string)json["localCommit"], device = (string)json["device"], savedUtc = (DateTime?)json["savedUtc"] };
        }
        internal byte[] Encode() { return Encoding.UTF8.GetBytes(new JObject { ["format"] = 1, ["owner"] = owner, ["identity"] = identity, ["baseline"] = baseline, ["baselineDigest"] = baselineDigest, ["receipt"] = receiptCheckpoint, ["pendingCommit"] = pendingCommit, ["pendingDigest"] = pendingDigest, ["pendingCheckpoint"] = pendingCheckpoint, ["localCheckpoint"] = localCheckpoint, ["localCommit"] = localCommit, ["device"] = device, ["savedUtc"] = savedUtc }.ToString(Formatting.None)); }
        internal bool Dirty(CommittedSnapshot snapshot) { return snapshot.Bytes != null && snapshot.Checkpoint.ToString("N") != receiptCheckpoint; }
        internal bool OwnedBy(string owner, string identity) { return (this.owner == null || this.owner == owner) && (this.identity == null || this.identity == identity); }
    }
}