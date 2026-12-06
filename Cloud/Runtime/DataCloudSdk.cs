using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
namespace RiseOn.Data.Cloud {
    public static class DataCloudSdk {
        public static DataCloudBootStep Boot { get; } = new();
        internal static CloudManager manager;
        internal static Func<ICloudPlatform> editorPlatform;
        internal static Func<DataCloudConflict, CancellationToken, Task<DataCloudChoice>> editorView;
        private static CloudHost host;
        private static SynchronizationContext main;
        private static int thread;
        private static bool unsupportedReported;
        internal static bool Supported => Application.platform is RuntimePlatform.Android or RuntimePlatform.IPhonePlayer or RuntimePlatform.WindowsEditor or RuntimePlatform.OSXEditor or RuntimePlatform.LinuxEditor;
        internal static SyncResult Unsupported() { return new(new[] { new DataCloudResult(default, DataCloudCode.Unsupported, DataCloudPhase.Boot, "Data.Cloud supports Android, iOS, and Editor simulation; local Data remains available.") }); }
        public static Task<SyncResult> SyncAsync(CancellationToken token = default) {
            return OnMain(() => !Supported ? Task.FromResult(Unsupported()) : manager == null ? Task.FromResult(new SyncResult(new[] { new DataCloudResult(default, DataCloudCode.NotInitialized, DataCloudPhase.Boot) })) : manager.SyncAsync(token));
        }
        public static IDisposable ObserveChanges(Action<DataCloudChange> observer) {
            if (Thread.CurrentThread.ManagedThreadId != thread) throw new InvalidOperationException("Subscribe to Data.Cloud on the Unity main thread.");
            return (manager ?? throw new InvalidOperationException("Run DataCloudSdk.Boot before observing cloud changes.")).Observe(observer);
        }
        internal static Task<T> OnMain<T>(Func<Task<T>> operation) {
            if (Thread.CurrentThread.ManagedThreadId == thread) return operation();
            if (main == null) return Task.FromException<T>(new InvalidOperationException("Unity main thread has not been captured."));
            var completion = new TaskCompletionSource<T>();
            main.Post(async _ => { try { completion.TrySetResult(await operation()); } catch (Exception error) { completion.TrySetException(error); } }, null);
            return completion.Task;
        }
        internal static void Post(Action action) { if (Thread.CurrentThread.ManagedThreadId == thread) action(); else if (main != null) main.Post(_ => action(), null); }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() { unsupportedReported = false; Shutdown(); DataCloudCatalog.bindings.Clear(); }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void Capture() { main = SynchronizationContext.Current; thread = Thread.CurrentThread.ManagedThreadId; }
        internal static async Task<SyncResult> OpenAsync(CancellationToken token) {
            Shutdown();
            if (!Supported) {
                var result = Unsupported();
                if (!unsupportedReported) { unsupportedReported = true; UnityEngine.Debug.LogError(result.Keys[0].Detail); }
                return result;
            }
            var settings = DataCloudSettings.Current;
            if (settings == null) throw new InvalidOperationException("Create Data.Cloud settings and Apply bindings.");
            if (settings.debounceSeconds < 0 || settings.maximumWaitSeconds < settings.debounceSeconds) throw new InvalidOperationException("Maximum wait must be at least the debounce delay.");
            if (settings.keys.Count != DataCloudCatalog.bindings.Count || settings.keys.Any(value => !Guid.TryParseExact(value.key, "N", out var id) || !DataCloudCatalog.bindings.TryGetValue(id, out var binding) || binding.Budget != value.budget)) throw new InvalidOperationException("Cloud bindings are stale. Apply Data.Cloud settings.");
            ICloudPlatform platform;
            switch (Application.platform) {
                case RuntimePlatform.WindowsEditor: case RuntimePlatform.OSXEditor: case RuntimePlatform.LinuxEditor:
                    platform = editorPlatform?.Invoke() ?? throw new InvalidOperationException("Data.Cloud simulation is unavailable."); break;
                case RuntimePlatform.Android:
#if UNITY_ANDROID
                    platform = new AndroidCloud(); break;
#else
                    throw new InvalidOperationException("The Android cloud bridge is not compiled.");
#endif
                case RuntimePlatform.IPhonePlayer:
#if UNITY_IOS
                    platform = new AppleCloud(); break;
#else
                    throw new InvalidOperationException("The iOS cloud bridge is not compiled.");
#endif
                default: throw new InvalidOperationException("Data.Cloud supports Android, iOS, and Editor simulation.");
            }
            manager = new CloudManager(DataCloudCatalog.bindings.Values, platform, settings, (conflict, cancellation) => ConflictPresenter.ChooseAsync(settings, platform, conflict, cancellation));
            var owner = new GameObject("RiseOn Data.Cloud"); UnityEngine.Object.DontDestroyOnLoad(owner); host = owner.AddComponent<CloudHost>();
            manager.Start();
            return await manager.SyncAsync(token);
        }
        internal static void Shutdown() {
            manager?.Dispose(); manager = null;
            var previous = host; host = null;
            if (previous != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(previous.gameObject); else UnityEngine.Object.DestroyImmediate(previous.gameObject); }
        }
        internal static void Destroyed(CloudHost value) { if (host == value) Shutdown(); }
    }
}