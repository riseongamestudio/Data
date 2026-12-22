using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace RiseOn.Data.Cloud {
    internal sealed class RemoteCopy {
        internal byte[] bytes;
        internal DateTime? savedUtc;
        internal string device;
    }
    // Everything the platform holds for one save. Two or more copies are a conflict the platform kept for the game to resolve.
    internal sealed class RemoteRead {
        internal List<RemoteCopy> copies = new();
        // Identifies exactly this remote state. A write names the state it replaces.
        internal string context;
    }
    internal sealed class CloudFault : Exception {
        internal readonly DataCloudCode code;
        internal readonly string domain, nativeCode;
        // True when the write reached the platform, so its outcome is not known from this error alone.
        internal readonly bool dispatched;
        internal CloudFault(DataCloudCode code, string detail, string domain = null, string nativeCode = null, bool dispatched = false)
            : base(string.IsNullOrWhiteSpace(detail) ? code.ToString() : detail) { this.code = code; this.domain = domain; this.nativeCode = nativeCode; this.dispatched = dispatched; }
    }
    // Play Games and GameKit, and their Editor simulation. All three keep both versions when two devices race.
    internal interface ICloudPlatform : IDisposable {
        // The remote save may have changed, or the platform's cloud account did.
        event Action Changed;
        Task<string> PlayerAsync();
        Task<RemoteRead> ReadAsync(string filename, string player);
        // Fails without writing when the player or the remote state is no longer the expected one. Replaces all copies of a conflict.
        Task WriteAsync(string filename, byte[] bytes, string expectedContext, string player);
        Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, DataCloudText text);
        void CloseView();
    }
}