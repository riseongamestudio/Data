﻿using System.Threading.Tasks;
using UnityEngine;
namespace RiseOn.Data.Cloud {
    internal sealed class CloudViewLifetime : MonoBehaviour {
        private readonly TaskCompletionSource<DataCloudChoice> closed = new();
        internal Task<DataCloudChoice> Closed => closed.Task;
        private void OnDisable() { closed.TrySetResult(DataCloudChoice.Defer); }
        private void OnDestroy() { closed.TrySetResult(DataCloudChoice.Defer); }
    }
}