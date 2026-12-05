using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RiseOn.Data.Cloud {
    internal sealed class CloudEnvelope {
        internal Guid Slot;
        internal int Schema;
        internal string Owner;
        internal string Commit;
        internal string Parent;
        internal string[] Discarded = Array.Empty<string>();
        internal byte[] Payload;
        internal string Digest;
        internal DateTime? SavedUtc;
        internal string Device;
        internal byte[] Encode() {
            return Encoding.UTF8.GetBytes(new JObject {
                ["format"] = 1, ["slot"] = Slot.ToString("N"), ["schema"] = Schema, ["owner"] = Owner,
                ["commit"] = Commit, ["parent"] = Parent, ["discarded"] = new JArray(Discarded),
                ["digest"] = Digest, ["payload"] = Convert.ToBase64String(Payload),
                ["savedUtc"] = SavedUtc?.ToString("O"), ["device"] = Device
            }.ToString(Formatting.None));
        }
        internal static CloudEnvelope Decode(byte[] bytes, Guid slot) {
            using var text = new System.IO.StringReader(new UTF8Encoding(false, true).GetString(bytes));
            using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None };
            var json = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new FormatException("Trailing remote content.");
            var result = new CloudEnvelope {
                Slot = Guid.ParseExact((string)json["slot"], "N"), Schema = (int)json["schema"], Owner = (string)json["owner"],
                Commit = (string)json["commit"], Parent = (string)json["parent"], Discarded = json["discarded"]?.Values<string>().ToArray() ?? Array.Empty<string>(),
                Payload = Convert.FromBase64String((string)json["payload"]), Digest = (string)json["digest"],
                SavedUtc = DateTime.TryParse((string)json["savedUtc"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var time) ? time.ToUniversalTime() : null,
                Device = (string)json["device"]
            };
            if ((int)json["format"] is not 1 || result.Slot != slot || result.Schema < 1 || string.IsNullOrEmpty(result.Owner) || !Guid.TryParseExact(result.Commit, "N", out _) || result.Digest != Hash(result.Payload)) throw new FormatException("Invalid cloud envelope, slot, owner, commit, or digest.");
            return result;
        }
        internal static string Hash(byte[] bytes) { using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
    internal sealed class CloudBook {
        internal const string Namespace = "RiseOn.Data.Cloud.v1";
        internal string Owner, Identity, Baseline, BaselineDigest, ReceiptCheckpoint, PendingCommit, PendingDigest, PendingCheckpoint;
        internal string LocalCheckpoint, LocalCommit, Device;
        internal DateTime? SavedUtc;
        internal static CloudBook Read(CommittedSnapshot snapshot) {
            var bytes = snapshot.GetMetadata(Namespace).Bytes;
            if (bytes.Length is 0) return new CloudBook();
            var json = JObject.Parse(new UTF8Encoding(false, true).GetString(bytes));
            if ((int?)json["format"] is not 1) throw new FormatException("Unsupported cloud bookkeeping format.");
            return new CloudBook { Owner = (string)json["owner"], Identity = (string)json["identity"], Baseline = (string)json["baseline"], BaselineDigest = (string)json["baselineDigest"], ReceiptCheckpoint = (string)json["receipt"], PendingCommit = (string)json["pendingCommit"], PendingDigest = (string)json["pendingDigest"], PendingCheckpoint = (string)json["pendingCheckpoint"], LocalCheckpoint = (string)json["localCheckpoint"], LocalCommit = (string)json["localCommit"], Device = (string)json["device"], SavedUtc = (DateTime?)json["savedUtc"] };
        }
        internal byte[] Encode() { return Encoding.UTF8.GetBytes(new JObject { ["format"] = 1, ["owner"] = Owner, ["identity"] = Identity, ["baseline"] = Baseline, ["baselineDigest"] = BaselineDigest, ["receipt"] = ReceiptCheckpoint, ["pendingCommit"] = PendingCommit, ["pendingDigest"] = PendingDigest, ["pendingCheckpoint"] = PendingCheckpoint, ["localCheckpoint"] = LocalCheckpoint, ["localCommit"] = LocalCommit, ["device"] = Device, ["savedUtc"] = SavedUtc }.ToString(Formatting.None)); }
        internal bool Dirty(CommittedSnapshot snapshot) { return snapshot.Bytes != null && snapshot.Checkpoint.ToString("N") != ReceiptCheckpoint; }
        internal bool OwnedBy(string owner, string identity) { return (Owner == null || Owner == owner) && (Identity == null || Identity == identity); }
    }
}