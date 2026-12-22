using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace RiseOn.Data.Cloud {
    internal static class ConflictPresenter {
        internal static async UniTask<DataCloudChoice> ChooseAsync(ICloudPlatform platform, DataCloudConflict conflict, CancellationToken token) {
            var prefab = DataCloudSettings.Current?.customConflictView;
            if (prefab == null) {
                if (DataCloudSdk.editorView != null && Application.isPlaying) return await DataCloudSdk.editorView(conflict, token);
                using (token.Register(platform.CloseView)) return await platform.ChooseAsync(conflict, DataCloudSdk.Text);
            }
            var view = UnityEngine.Object.Instantiate(prefab);
            UnityEngine.Object.DontDestroyOnLoad(view.gameObject);
            // A view the game destroys must not leave the sync waiting.
            using var closed = CancellationTokenSource.CreateLinkedTokenSource(token, view.GetCancellationTokenOnDestroy());
            try { return await view.ChooseAsync(conflict, closed.Token).AttachExternalCancellation(closed.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return DataCloudChoice.Later; }
            finally { if (view != null) UnityEngine.Object.Destroy(view.gameObject); }
        }
    }
}