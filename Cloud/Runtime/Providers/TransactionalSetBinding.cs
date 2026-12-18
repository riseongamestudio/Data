﻿using System;
using System.Threading;
using System.Threading.Tasks;
using RiseOn.Auth;

namespace RiseOn.Data.Cloud {
    internal static class TransactionalSetBinding {
        // Only trusted startup composition may call this with an independently
        // verified account lease and an authority enforcing the same principal.
        // current must be a thread-safe generation fence, including SDK callbacks.
        // Does not register itself, sign in, link accounts, or alter native policy.
        internal static RecoveryBinding Create(AuthState state, string principal, byte[] material, Guid game, Guid key,
            int budget, string authorityNamespace, Func<SetAuthorityPartition, ISetTransactionStore> storeForPartition, Func<bool> current) {
            if (string.IsNullOrWhiteSpace(authorityNamespace) || storeForPartition == null || current == null || !current())
                throw new ArgumentException("A live verified authority lease is required.");
            var port = new Port();
            var binding = new RecoveryBinding(state, principal, material, game, key, budget, port, current, port);
            try {
                var partition = new SetAuthorityPartition(authorityNamespace, binding.Actor.Owner, game, key);
                // The host must bind the store to its VERIFIED authority account
                // and this entire partition, not owner alone or a mutable global UID.
                port.Provider = new TransactionalSetProvider(storeForPartition(partition), partition.Scope, partition.Owner, budget, current);
                if (!current()) throw new InvalidOperationException("Authority retired during composition.");
                return binding;
            } catch { binding.Actor.Dispose(); throw; }
        }
        private sealed class Port : IConditionalSetProvider, ISetRecoverySource, ISetAppliedReadback {
            internal TransactionalSetProvider Provider;
            public Task<SetRecoveryRead> ReadAsync(string owner, int limit, CancellationToken token) => Provider.ReadAsync(owner, limit, token);
            public Task<SetReply> CompareAndWriteAsync(SetCloudSync.Request request) => Provider.CompareAndWriteAsync(request);
            public Task<bool> PermanentlyRejectedAsync(string owner, Guid attempt, SetHead payload) => Provider.PermanentlyRejectedAsync(owner, attempt, payload);
            public Task<byte[]> ReadAppliedAsync(string owner, Guid attempt, SetHead payload, int limit) => Provider.ReadAppliedAsync(owner, attempt, payload, limit);
        }
    }
}