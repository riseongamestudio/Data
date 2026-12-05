using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RiseOn.Data.Cloud {
    internal static class NativeWire {
        internal static RemoteRead Read(string text) {
            var json = JObject.Parse(text); var result = new RemoteRead { Context = (string)json["context"], ConfirmedMissing = (bool?)json["missing"] is true, NativeConflict = (bool?)json["conflict"] is true };
            foreach (var item in (JArray)json["copies"]) result.Copies.Add(new RemoteCopy { Id = (string)item["id"], Bytes = item["data"]?.Type is JTokenType.String ? Convert.FromBase64String((string)item["data"]) : null, Device = (string)item["device"], SavedUtc = (long?)item["time"] is long time && time > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(time).UtcDateTime : null, Issue = (string)item["issue"] });
            if (result.Context == null || result.ConfirmedMissing && result.Copies.Count > 0) throw new FormatException("Invalid native read provenance.");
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