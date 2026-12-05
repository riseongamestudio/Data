using System;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace RiseOn.Data.Cloud {
    internal sealed class RemoteCopy {
        internal string Id;
        internal byte[] Bytes;
        internal DateTime? SavedUtc;
        internal string Device;
        internal CloudEnvelope Envelope;
        internal string Issue;
    }
    internal sealed class RemoteRead {
        internal List<RemoteCopy> Copies = new();
        internal string Context;
        internal bool ConfirmedMissing;
        internal bool NativeConflict;
    }
    internal sealed class CloudFault : Exception {
        internal readonly DataCloudCode Code;
        internal readonly string Domain, NativeCode;
        internal readonly bool Dispatched;
        internal CloudFault(DataCloudCode code, string detail, string domain = null, string nativeCode = null, bool dispatched = false) : base(detail) { Code = code; Domain = domain; NativeCode = nativeCode; Dispatched = dispatched; }
    }
    internal interface ICloudPlatform : IDisposable {
        string Name { get; }
        event Action Invalidated;
        Task<string> IdentityAsync();
        Task<RemoteRead> ReadAsync(string filename);
        Task WriteAsync(string filename, byte[] bytes, string expectedContext, string owner, string identity);
        Task<DataCloudChoice> ChooseAsync(DataCloudConflict conflict);
        void CloseView();
    }
}