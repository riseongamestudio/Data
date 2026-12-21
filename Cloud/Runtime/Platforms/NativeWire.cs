﻿using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RiseOn.Data.Cloud {
    internal static class NativeWire {
        internal static RemoteRead Read(string text) {
            var json = JObject.Parse(text); var result = new RemoteRead { context = (string)json["context"], confirmedMissing = (bool?)json["missing"] is true, nativeConflict = (bool?)json["conflict"] is true };
            if (json["verifiedMissingPlayer"]?.Type == JTokenType.String)
                result.verifiedMissingPlayer = (string)json["verifiedMissingPlayer"];
            if (json["proofFailure"] != null) {
                if (!result.confirmedMissing || result.verifiedMissingPlayer != null || result.nativeConflict)
                    throw new FormatException("Contradictory native save evidence.");
                result.issue = (json["proofFailure"].Type == JTokenType.String ? (string)json["proofFailure"] : null) switch {
                    "RESOLUTION_REQUIRED" or "SCOPE_MISSING" => StartupReadIssue.Authorization,
                    "VERIFY_OWNER_MISMATCH" => StartupReadIssue.Account,
                    "IO_FAILURE" or "DEADLINE" or "HTTP_TIMEOUT" => StartupReadIssue.Network,
                    "MATCHING_SNAPSHOT_EXISTS" => StartupReadIssue.Changed,
                    "APP_METADATA_INVALID" or "LINKAGE_FAILURE" => StartupReadIssue.Configuration,
                    _ => StartupReadIssue.Unknown
                };
            }
            foreach (var item in (JArray)json["copies"]) result.copies.Add(new RemoteCopy { id = (string)item["id"], bytes = item["data"]?.Type is JTokenType.String ? Convert.FromBase64String((string)item["data"]) : null, device = (string)item["device"], savedUtc = (long?)item["time"] is long time && time > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(time).UtcDateTime : null, issue = (string)item["issue"] });
            if (result.context == null || result.confirmedMissing && result.copies.Count > 0) throw new FormatException("Invalid native read provenance.");
            return result;
        }
        internal static string Conflict(DataCloudConflict value) {
            return new JObject { ["title"] = "Chọn bản lưu · " + value.KeyName, ["local"] = Describe(value.Local), ["available"] = value.Local.Available,
                ["cloud"] = new JArray(value.Cloud.Select(copy => new JObject { ["text"] = Describe(copy), ["available"] = copy.Available })) }.ToString(Newtonsoft.Json.Formatting.None);
        }
        internal static string Describe(DataCloudCopy value) { return (value.SavedUtc?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? "Không rõ") + " · " + value.DeviceName + (value.Issue == null ? "" : "\n" + value.Issue); }
        internal static DataCloudChoice Choice(string value) { return value is "local" ? DataCloudChoice.KeepLocal : int.TryParse(value, out var index) ? DataCloudChoice.UseCloud(index) : DataCloudChoice.Defer; }
        internal static CloudFault Fault(string code, string domain, string vendor, string message, bool dispatched) {
            return new(Enum.TryParse<DataCloudCode>(code, out var parsed) ? parsed : DataCloudCode.Unavailable, message, domain, vendor, dispatched);
        }
    }
}