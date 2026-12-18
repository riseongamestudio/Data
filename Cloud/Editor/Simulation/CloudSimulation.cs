﻿using System;
using System.Threading.Tasks;
using UnityEditor;
using RiseOn.Auth;
namespace RiseOn.Data.Cloud.Editor {
    internal enum CloudScenario { Online, Offline, Quota, UnknownAfterWrite }
    [InitializeOnLoad]
    internal static class CloudSimulation {
        internal static SimulationCloud current;
        static CloudSimulation() {
            Install();
            EditorApplication.playModeStateChanged += state => { if (state == PlayModeStateChange.ExitingPlayMode) Stop(); if (state == PlayModeStateChange.EnteredPlayMode) Install(); };
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
        }
        internal static void Install() {
            DataCloudSdk.editorRecovery = state => (current ??= new SimulationCloud()).Bind(state);
            DataCloudSdk.editorView = CloudSimulationView.ChooseAsync;
        }
        internal static void Stop() {
            DataCloudSdk.Shutdown(); CloudSimulationView.Stop(); current?.Dispose(); current = null;
        }
        internal static void Reset() {
            if (UnityEngine.Application.isPlaying) throw new InvalidOperationException("Stop Play Mode before resetting cloud fixtures.");
            current?.Dispose(); current = null;
        }
        internal static Task SeedAsync(Guid id) {
            if (id != Guid.Empty) throw new ArgumentException("Whole-save-set simulation uses the empty GUID, never a per-key remote.");
            return current?.SeedAsync() ?? throw new InvalidOperationException("Boot whole-set simulation before seeding.");
        }
    }
    internal sealed class SimulationCloud : IDisposable {
        private readonly WholeSetSimulation endpoint = new(() => CloudSimulationSettings.instance.identity, () => CloudSimulationSettings.instance.scenario.ToString());
        internal int writes => endpoint.Writes;
        internal long Revision => endpoint.Revision;
        internal RecoveryBinding Bind(AuthState state) => endpoint.BindConfigured(state);
        internal Task SeedAsync() => endpoint.SeedCurrentAsync();
        internal void SwitchIdentity() {
            RiseOn.Core.Editor.IssueService.RequireMutation();
            var fixture = CloudSimulationSettings.instance; fixture.identity = Guid.NewGuid().ToString("N"); fixture.Store();
            // Active-owner validation revokes the old principal; it never rebinds local data.
            DataCloudSdk.Reconnect();
        }
        internal void NotifyReconnect() => DataCloudSdk.Reconnect();
        public void Dispose() => endpoint.Dispose();
    }
}