using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using RiseOn.Core.PlatformKit;

namespace RiseOn.Data.Cloud {
    internal static class ConflictPresenter {
        // Tests answer in the player's place.
        internal static Func<DataCloudConflict, CancellationToken, UniTask<DataCloudChoice>> dialog = AskAsync;

        private static async UniTask<DataCloudChoice> AskAsync(DataCloudConflict conflict, CancellationToken token) {
            var text = DataCloudSdk.Text;
            var actions = new List<PlatformAlertAction> { Row(text.thisDevice, conflict.ThisDevice) };
            for (int i = 0; i < conflict.Cloud.Count; i++) actions.Add(Row(text.CloudName(i, conflict.Cloud.Count), conflict.Cloud[i]));
            actions.Add(new PlatformAlertAction(text.later, PlatformAlertActionStyle.Cancel));
            int picked = await PlatformAlert.ShowAsync(new PlatformAlertRequest(text.title, text.message, actions), token);
            return picked == 0 ? DataCloudChoice.ThisDevice : picked == actions.Count - 1 ? DataCloudChoice.Later : DataCloudChoice.Cloud(picked - 1);

            PlatformAlertAction Row(string name, DataCloudCopy copy) {
                string about = text.Describe(copy);
                return new PlatformAlertAction(string.IsNullOrEmpty(about) ? name : name + "\n" + about, enabled: copy.IsAvailable);
            }
        }

        internal static async UniTask<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, CancellationToken token) {
            var prefab = DataCloudSettings.Current?.customConflictView;
            if (prefab == null) return await dialog(conflict, token);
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