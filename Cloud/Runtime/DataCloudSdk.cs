using System;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using RiseOn.Auth;
using RiseOn.Core;
using RiseOn.Platform;
using UnityEngine;

namespace RiseOn.Data.Cloud {
    /// <summary>Keeps the player's Data in Play Games or iCloud. Saving stays a DataSdk job: the pack uploads by itself after each save.</summary>
    public static class DataCloudSdk {
        public static DataCloudBootStep Boot { get; } = new();
        private static CloudHost host;
        internal static CloudSync sync;
        private static SynchronizationContext main;
        private static int thread;
        private static DataCloudText text;
        // Set by the Editor assembly. Players use the native platforms.
        internal static Func<AuthState, ICloudPlatform> platformFactory = NativePlatform;

        /// <summary>True once the boot step has run. Local Data is usable before that.</summary>
        public static bool IsReady => sync != null;
        public static DataCloudState State => sync?.State ?? Idle;
        private static readonly DataCloudState Idle = new(false, false, false, null, null);
        /// <summary>Raised on the main thread. Read <see cref="State"/> for the current value.</summary>
        public static event Action<DataCloudState> StateChanged;
        /// <summary>Words of the pack's dialogs. Set it again when the language changes.</summary>
        public static DataCloudText Text {
            get => text ??= DataCloudSettings.Current?.text ?? new DataCloudText();
            set => text = value ?? throw new ArgumentNullException(nameof(value));
        }
        /// <summary>One line about a save for the default conflict dialog, such as "Level 23". Set it before the boot steps run, because the dialog can open there.</summary>
        public static Func<DataCloudCopy, string> DescribeSave { get; set; }

        /// <summary>Makes this device and the cloud the same now. It can show the conflict dialog and can replace local Data,
        /// so call it where the game can reload, such as the main menu, then load your models again.
        /// You do not need it to upload: that happens by itself.</summary>
        public static async UniTask<Result<DataCloudCode>> SyncAsync(CancellationToken token = default) {
            await UniTask.SwitchToMainThread(token);
            if (sync == null) return Result<DataCloudCode>.Failure(DataCloudCode.NotReady, new ResultError(nameof(SyncAsync), "The Data.Cloud boot step has not run yet."));
            return await sync.SyncAsync(SyncMode.Full, null, token);
        }

        internal static CloudSync Start() {
            if (sync != null) return sync;
            var settings = DataCloudSettings.Current;
            sync = new CloudSync(state => platformFactory(state), () => Time.realtimeSinceStartupAsDouble, settings?.uploadDelay ?? 10, settings?.maximumUploadDelay ?? 60);
            if (settings == null || settings.accountChange is AccountChange.Restart) sync.PlayerChanged += Restart;
            sync.StateChanged += state => StateChanged?.Invoke(state);
            host = CloudHost.Create(sync);
            return sync;
        }
        internal static void Shutdown() {
            var old = sync; sync = null;
            old?.Dispose();
            if (host != null) UnityEngine.Object.Destroy(host.gameObject);
            host = null; text = null;
        }
        private static void Restart() {
            var words = Text;
            var ios = PlatformSdk.IsIOS;
            PlatformSdk.RestartAppAsync(words.restartTitle, ios ? words.closeMessage : words.restartMessage, ios ? words.close : words.restart, async () => await DataSdk.FlushAsync(), words.reopen).Forget();
        }
        private static ICloudPlatform NativePlatform(AuthState state) {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (state.Platform == AuthPlatform.Android) return new AndroidCloud();
#elif UNITY_IOS && !UNITY_EDITOR
            if (state.Platform == AuthPlatform.IOS) return new AppleCloud();
#endif
            return null;
        }
        // Native callbacks arrive on other threads.
        internal static void Post(Action action) {
            if (Thread.CurrentThread.ManagedThreadId == thread) action();
            else main?.Post(_ => action(), null);
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() { Shutdown(); StateChanged = null; DescribeSave = null; }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void Capture() { main = SynchronizationContext.Current; thread = Thread.CurrentThread.ManagedThreadId; }
    }
}