﻿using System;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using RiseOn.Data;

namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudViewSnapshot { public int Value; }
    // Data5 has no per-key boot fallback. Own a complete, device-bound save set
    // in a GUID directory; reflection is restricted to this Editor test composition.
    // Never register a production profile or change project settings for a test.
    internal sealed class CloudViewDataFixture {
        private const BindingFlags HiddenStatic = BindingFlags.NonPublic | BindingFlags.Static;
        private const BindingFlags HiddenInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        private readonly DataKey<CloudViewSnapshot> key;
        private readonly string directory = Path.GetFullPath(Path.Combine("Library", "RiseOn", "DataCloudViewTests", Guid.NewGuid().ToString("N")));
        private readonly Guid game = Guid.NewGuid(), keyId = Guid.NewGuid();
        private readonly byte[] material = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
        internal CloudViewDataFixture(DataKey<CloudViewSnapshot> key) { this.key = key; }

        internal async Task OpenAsync() {
            await CloseOwnerAsync();
            Call("ResetSession");
            DataCatalog.RegisterGenerated(key);
            var assembly = typeof(DataSdk).Assembly;
            var catalogType = assembly.GetType("RiseOn.Data.SaveSetCatalog", true);
            var codecType = assembly.GetType("RiseOn.Data.SaveSetCodec", true);
            var register = typeof(DataSdk).GetMethod("RegisterSaveSet", HiddenStatic);
            var factoryType = register.GetParameters()[0].ParameterType;
            var tupleType = factoryType.GenericTypeArguments.Single();
            Func<object> create = () => {
                var catalog = Activator.CreateInstance(catalogType, true);
                catalogType.GetMethod("Add", HiddenInstance).MakeGenericMethod(typeof(CloudViewSnapshot))
                    .Invoke(catalog, new object[] { key, (Func<CloudViewSnapshot>)(() => new CloudViewSnapshot()), null });
                var codec = codecType.GetMethod("Bound", HiddenStatic).Invoke(null,
                    new object[] { material, game, keyId, 1024 * 1024, new byte[] { 7, 3, 1 } });
                return Activator.CreateInstance(tupleType, directory, codec, catalog);
            };
            var factory = Expression.Lambda(factoryType,
                Expression.Convert(Expression.Invoke(Expression.Constant(create)), tupleType)).Compile();
            register.Invoke(null, new object[] { factory, true, null });
            var boot = await DataSdk.Boot.ExecuteAsync(null, default);
            Assert.IsTrue(boot.AllowsDependents, boot.ToString());
            Assert.That(DataSdk.Load(key).Code, Is.EqualTo(DataCode.NotInitialized), "Core must retain the real save set until Auth and Cloud finish recovery.");
        }

        internal async Task CloseAsync() {
            // Close consumes the actual writer fence before registration reset or file cleanup.
            await CloseOwnerAsync();
            Call("ResetSession");
            if (Directory.Exists(directory)) {
#pragma warning disable RODA001 // Deletes only this fixture's GUID-scoped directory after its writer has closed.
                foreach (var file in Directory.GetFiles(directory)) File.Delete(file);
                Directory.Delete(directory);
#pragma warning restore RODA001
            }
            Array.Clear(material, 0, material.Length);
        }

        private static async Task CloseOwnerAsync() {
            var close = (Task<DataResult>)typeof(DataSdk).GetMethod("CloseSetAsync", HiddenStatic).Invoke(null, null);
            var result = await close;
            Assert.IsTrue(result.IsSuccess, result.ToString());
        }
        private static void Call(string method) => typeof(DataSdk).GetMethod(method, HiddenStatic).Invoke(null, null);
    }
}