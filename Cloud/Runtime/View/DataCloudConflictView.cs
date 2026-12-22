using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace RiseOn.Data.Cloud {
    /// <summary>Base class of a game's own conflict dialog. Put it on a prefab and select the prefab in Project Settings > RiseOn > Data > Cloud.
    /// The pack creates the prefab when it has to ask and destroys it when the method returns.</summary>
    public abstract class DataCloudConflictView : MonoBehaviour {
        public abstract UniTask<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, CancellationToken token);
    }
}