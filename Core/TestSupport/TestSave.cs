using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Cysharp.Threading.Tasks;
using RiseOn.Core;
using UnityEngine;

namespace RiseOn.Data.TestSupport {
    /// <summary>A throwaway save for tests. The game's own save, keys and Data settings are not used.</summary>
    /// <example><code>await using var save = await TestSave.OpenAsync(progressKey);</code></example>
    public sealed class TestSave {
        private static readonly MethodInfo Register = typeof(DataCatalog).GetMethod(nameof(DataCatalog.RegisterConstructed));
        private readonly string directory = Path.Combine(Application.temporaryCachePath, "RiseOnTestSave", Guid.NewGuid().ToString("N"));

        /// <summary>The save file. Its backup is the same path with ".bak".</summary>
        public string FilePath => Path.Combine(directory, "save-set.data");

        private TestSave() { }

        /// <summary>Closes any open save, then opens an empty one that holds only these keys.</summary>
        public static async UniTask<TestSave> OpenAsync(params DataKey[] keys) {
            var save = new TestSave();
            await CloseAsync();
            foreach (var key in keys) Register.MakeGenericMethod(key.ModelType).Invoke(null, new object[] { key });
            DataCatalog.DeclareGenerated(DataCatalog.RegisteredSignature());
            DataSdk.RegisterSaveSet(() => (save.directory, Codec(), DataCatalog.Provision()));
            Directory.CreateDirectory(save.directory);
            var opened = await save.ReopenAsync();
            if (!opened.IsSuccess) throw new InvalidOperationException(opened.ToString());
            return save;

            static SaveSetCodec Codec() => SaveSetCodec.Portable(Enumerable.Range(1, 32).Select(value => (byte)value).ToArray(), new Guid(1, 0, 0, new byte[8]), new Guid(2, 0, 0, new byte[8]), 1024 * 1024);
        }
        /// <summary>Closes the save and reads the same file again, as a restart of the game does.</summary>
        public async UniTask<Result<DataCode>> ReopenAsync() => await DataSdk.OpenAsync(default);

        public async UniTask DisposeAsync() {
            // Throwing here would hide why the test body failed. The logged error still fails the test.
            try { await CloseAsync(); }
            catch (InvalidOperationException error) { Debug.LogException(error); }
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
        private static async UniTask CloseAsync() {
            try {
                if (DataSdk.Active == null) return;
                var closed = await DataSdk.CloseSetAsync();
                if (!closed.IsSuccess) throw new InvalidOperationException(closed.ToString());
            } finally { DataSdk.ResetSession(); }
        }
    }
}