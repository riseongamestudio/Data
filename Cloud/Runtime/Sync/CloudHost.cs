using UnityEngine;

namespace RiseOn.Data.Cloud {
    internal sealed class CloudHost : MonoBehaviour {
        internal CloudSync sync;
        private NetworkReachability network;
        internal static CloudHost Create(CloudSync sync) {
            var owner = new GameObject("RiseOn Data.Cloud") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(owner);
            var host = owner.AddComponent<CloudHost>();
            host.sync = sync; host.network = Application.internetReachability;
            return host;
        }
        private void Update() {
            var now = Application.internetReachability;
            if (network == NetworkReachability.NotReachable && now != network) sync.CheckSoon();
            network = now;
            sync.Tick();
        }
        private void OnApplicationPause(bool paused) { if (paused) sync?.Paused(); else sync?.Resumed(); }
        private void OnDestroy() => sync?.Dispose();
    }
}