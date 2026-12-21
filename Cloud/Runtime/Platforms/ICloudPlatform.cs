﻿using System;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace RiseOn.Data.Cloud {
    internal sealed class RemoteCopy {
        internal string id;
        internal byte[] bytes;
        internal DateTime? savedUtc;
        internal string device;
        internal CloudEnvelope envelope;
        internal string issue;
    }
    internal enum StartupReadIssue { Unknown, Authorization, Account, Network, Changed, Configuration }
    internal sealed class RemoteRead {
        internal List<RemoteCopy> copies = new();
        internal string context;
        internal bool confirmedMissing;
        internal string verifiedMissingPlayer;
        internal StartupReadIssue issue;
        internal bool nativeConflict;
    }
    internal sealed class CloudFault : Exception {
        internal readonly DataCloudCode code;
        internal readonly string domain, nativeCode;
        internal readonly bool dispatched;
        internal CloudFault(DataCloudCode code, string detail, string domain = null, string nativeCode = null, bool dispatched = false) : base(detail) { this.code = code; this.domain = domain; this.nativeCode = nativeCode; this.dispatched = dispatched; }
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