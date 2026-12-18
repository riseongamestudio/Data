﻿using System;
using System.IO;
using System.Linq;
namespace RiseOn.Data {
    internal static class LegacyPaths {
        internal static string Resolve(string relative, string legacyRoot, string storeRoot) {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') || relative.StartsWith("/") || relative.StartsWith("\\")) throw new ArgumentException("Legacy paths must be relative to persistentDataPath.");
            if (relative.Split('/', '\\').Any(segment => segment is "" or "." or "..")) throw new ArgumentException("Legacy paths cannot contain empty, parent or current-directory segments.");
            var normalized = relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            var path = Path.GetFullPath(Path.Combine(legacyRoot, normalized));
            var legacy = Path.GetFullPath(legacyRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var store = Path.GetFullPath(storeRoot).TrimEnd(Path.DirectorySeparatorChar);
            if (!path.StartsWith(legacy, StringComparison.OrdinalIgnoreCase) || string.Equals(path, store, StringComparison.OrdinalIgnoreCase) || path.StartsWith(store + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Legacy paths must stay outside the Data store and inside the legacy root.");
            return path;
        }
    }
}