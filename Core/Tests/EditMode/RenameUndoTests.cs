#pragma warning disable RODA001 // Editor source artifacts, not player saves.
using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RiseOn.Data.Editor;
using UnityEditor;
using UnityEngine;
namespace RiseOn.Data.Tests {
    public static class RenameUndoKeys { public static readonly int Current = 1; public static readonly int Other = 2; }
    public sealed class RenameUndoTests {
        [TestCase(false)] [TestCase(true)]
        public void UndoRequiresResolvedDraftAndPreservesOtherUsages(bool pending) {
            var settings = ScriptableObject.CreateInstance<DataSettings>();
            var paths = new[] { DataArtifacts.SourcePath, DataArtifacts.LinkPath };
            var originals = paths.ToDictionary(path => path, path => File.Exists(path) ? File.ReadAllBytes(path) : null);
            var usage = "Assets/Editor/RenameUndoUsage_" + Guid.NewGuid().ToString("N") + ".cs";
            AssetDatabase.StartAssetEditing();
            try {
                settings.keys.Add(new DataSlotSettings { symbol = "Current", previousSymbol = "Earlier", model = new RiseOn.Serializables.SerType(typeof(Progress)) });
                settings.keys.Add(new DataSlotSettings { symbol = "Other", model = new RiseOn.Serializables.SerType(typeof(Progress)) });
                DataArtifacts.Apply(settings);
                File.WriteAllText(usage, "internal static class RenameUndoUsage { internal static int A => global::RiseOn.Data.Tests.RenameUndoKeys.Current; internal static int B => global::RiseOn.Data.Tests.RenameUndoKeys.Other; }");
                var plan = DataRename.Preview(typeof(RenameUndoKeys), new[] { ("Current", "Earlier") });
                Assert.That(plan.Paths.Select(Path.GetFullPath), Does.Contain(Path.GetFullPath(usage)), "Preview must include a real source usage.");
                var applied = EditorJsonUtility.ToJson(settings);
                var appliedBytes = paths.ToDictionary(path => path, File.ReadAllBytes);
                var usageBytes = File.ReadAllBytes(usage);
                if (!pending) {
                    settings.boot.Enabled = false;
                    Assert.That(DataArtifacts.HasPending(settings), Is.False);
                    DataArtifacts.Refactor(settings, plan, true);
                    Assert.That(settings.keys[0].symbol, Is.EqualTo("Earlier"));
                    Assert.That(settings.keys[0].appliedSymbol, Is.EqualTo("Earlier"));
                    Assert.That(settings.keys[0].previousSymbol, Is.Null.Or.Empty);
                    Assert.That(settings.keys[1].symbol, Is.EqualTo("Other"));
                    Assert.That(settings.boot.Enabled, Is.False);
                    Assert.That(DataArtifacts.HasPending(settings), Is.False);
                    StringAssert.Contains("RenameUndoKeys.Earlier", File.ReadAllText(usage));
                    StringAssert.Contains("RenameUndoKeys.Other", File.ReadAllText(usage));
                    StringAssert.Contains(" Earlier =", File.ReadAllText(DataArtifacts.SourcePath));
                    return;
                }
                foreach (var change in new[] { "PendingName", "NewRow", "RemovedRow", "Schema" }) {
                    EditorJsonUtility.FromJsonOverwrite(applied, settings);
                    switch (change) {
                        case "PendingName": settings.keys[1].symbol = "PendingOther"; break;
                        case "NewRow": settings.keys.Add(new DataSlotSettings { symbol = "NewOther", model = new RiseOn.Serializables.SerType(typeof(Progress)) }); break;
                        case "RemovedRow": settings.keys.RemoveAt(1); break;
                        case "Schema": settings.keys[1].schema++; break;
                    }
                    var draft = EditorJsonUtility.ToJson(settings);
                    var error = Assert.Throws<InvalidOperationException>(() => DataArtifacts.Refactor(settings, plan, true), change);
                    StringAssert.Contains("Apply or discard", error.Message);
                    Assert.That(EditorJsonUtility.ToJson(settings), Is.EqualTo(draft), change);
                    CollectionAssert.AreEqual(usageBytes, File.ReadAllBytes(usage), change);
                    foreach (var file in appliedBytes) CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key), change + ": " + file.Key);
                }
            } finally {
                try {
                    foreach (var file in originals) { if (file.Value == null) File.Delete(file.Key); else File.WriteAllBytes(file.Key, file.Value); }
                    File.Delete(usage); File.Delete(usage + ".meta");
                    UnityEngine.Object.DestroyImmediate(settings);
                } finally { AssetDatabase.StopAssetEditing(); AssetDatabase.Refresh(); }
            }
        }
    }
}