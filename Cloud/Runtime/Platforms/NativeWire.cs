using System;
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
        internal static CloudFault Fault(string code, string domain, string vendor, string message, bool dispatched) =>
            new(Enum.TryParse<DataCloudCode>(code, out var parsed) ? parsed : DataCloudCode.Unavailable, message, domain, vendor, dispatched);
    }
}