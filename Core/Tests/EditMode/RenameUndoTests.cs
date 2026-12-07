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
                File.WriteAllText(usage, "using Alias = RiseOn.Data.Tests.RenameUndoKeys;\n/// <summary><see cref=\"Alias.Current\"/></summary>\ninternal static class RenameUndoUsage {\ninternal static int A => Alias.Current;\ninternal static int B => Alias.Other;\ninternal static string Text => \"Alias.Current\";\ninternal static string Symbol => nameof(Alias.Current);\n#if UNITY_ANDROID\ninternal static int Platform => Alias.Current;\n#elif UNITY_IOS\ninternal static int Platform => Alias.Current;\n#else\ninternal static int Platform => Alias.Current;\n#endif\n}");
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
                    var rewritten = File.ReadAllText(usage);
                    StringAssert.Contains("Alias.Earlier", rewritten);
                    StringAssert.Contains("Alias.Other", rewritten);
                    StringAssert.Contains("nameof(Alias.Earlier)", rewritten);
                    StringAssert.Contains("cref=\"Alias.Earlier\"", rewritten);
                    StringAssert.Contains("Text => \"Alias.Current\"", rewritten);
                    Assert.That(rewritten.Split(new[] { "Platform => Alias.Earlier" }, StringSplitOptions.None).Length, Is.EqualTo(4), "Every conditional branch must be renamed.");
                    StringAssert.Contains(" Earlier =", File.ReadAllText(DataArtifacts.SourcePath));
                    return;
                }
                File.AppendAllText(usage, "\n// Changed after preview.");
                var stale = Assert.Throws<InvalidOperationException>(() => DataArtifacts.Refactor(settings, plan, true));
                StringAssert.Contains("preview is stale", stale.Message);
                foreach (var file in appliedBytes) CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key));
                File.WriteAllBytes(usage, usageBytes);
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