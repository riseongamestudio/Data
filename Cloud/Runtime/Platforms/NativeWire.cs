using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RiseOn.Data.Cloud {
    internal static class NativeWire {
        internal static RemoteRead Read(string text) {
            var json = JObject.Parse(text);
            var result = new RemoteRead { context = (string)json["context"] };
            foreach (var item in (JArray)json["copies"]) result.copies.Add(new RemoteCopy {
                bytes = Convert.FromBase64String((string)item["data"]), device = (string)item["device"],
                savedUtc = (long?)item["time"] is long time && time > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(time).UtcDateTime : null
            });
            if (string.IsNullOrEmpty(result.context)) throw new FormatException("The platform read has no context.");
            return result;
        }
        internal static JObject Dialog(DataCloudConflict conflict, DataCloudText text) => new() {
            ["title"] = text.title, ["message"] = text.message, ["later"] = text.later,
            ["local"] = Row(text.thisDevice, conflict.ThisDevice, text),
            ["cloud"] = new JArray(conflict.Cloud.Select((copy, i) => Row(text.CloudName(i, conflict.Cloud.Count), copy, text)))
        };
        private static JObject Row(string name, DataCloudCopy copy, DataCloudText text) => new() { ["name"] = name, ["detail"] = text.Describe(copy), ["available"] = copy.IsAvailable };
        internal static DataCloudChoice Choice(string value) => value == "local" ? DataCloudChoice.ThisDevice :
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? DataCloudChoice.Cloud(index) : DataCloudChoice.Later;
        internal static CloudFault Fault(string code, string domain, string vendor, string message, bool dispatched) =>
            new(Enum.TryParse<DataCloudCode>(code, out var parsed) ? parsed : DataCloudCode.Unavailable, message, domain, vendor, dispatched);
    }
}