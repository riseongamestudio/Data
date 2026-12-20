﻿using System;
using System.Reflection;
using RiseOn.Bootstrap;
using UnityEditor;
[InitializeOnLoad]
internal static class CloudTestMarker {
    static CloudTestMarker() { typeof(BootstrapSdk).GetField("testMarker", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, new Func<bool>(() => true)); }
}