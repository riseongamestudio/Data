﻿using System;
using System.Reflection;
using RiseOn.Bootstrapper;
using UnityEditor;
[InitializeOnLoad]
internal static class CloudTestMarker {
    static CloudTestMarker() { typeof(BootSdk).GetField("testMarker", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, new Func<bool>(() => true)); }
}