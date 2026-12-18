﻿using System;
using System.IO;
using System.Text;

namespace RiseOn.Data.Cloud {
    // Constructed only after the host has independently verified its authority
    // account lease. This value routes data; it is never authentication evidence.
    internal sealed class SetAuthorityPartition {
        internal string Authority { get; }
        internal string Owner { get; }
        internal Guid Game { get; }
        internal Guid Key { get; }
        internal string Route { get; }
        internal string Scope => "set-authority-partition-v1/" + Route;
        internal SetAuthorityPartition(string authority, string owner, Guid game, Guid key) {
            if (string.IsNullOrWhiteSpace(authority) || authority.Length > 512 || game == Guid.Empty || key == Guid.Empty ||
                owner == null || Convert.FromBase64String(owner).Length != 32)
                throw new ArgumentException("An exact authority/account/game/key partition is required.");
            Authority = authority; Owner = owner; Game = game; Key = key;
            using var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, new UTF8Encoding(false, true), true)) {
                w.Write("RiseOn.Data.AuthorityPartition.v1"); w.Write(authority); w.Write(owner);
                w.Write(game.ToByteArray()); w.Write(key.ToByteArray());
            }
            Route = SetHead.Hash(bytes.ToArray()).Replace('/', '_').Replace('+', '-').TrimEnd('=');
        }
    }
}