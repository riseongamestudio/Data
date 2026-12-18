﻿using System;
using System.IO;
using System.Threading;
namespace RiseOn.Data {
    internal static class AtomicReplaceRetry {
        internal const uint TransientReplaceError = 0x80070497u;
        internal static void Run(string temp, string target, Action<string,string> replace, int maxAttempts = 3, int delayMilliseconds = 25) {
            if (replace == null) throw new ArgumentNullException(nameof(replace));
            if (maxAttempts < 1) throw new ArgumentOutOfRangeException(nameof(maxAttempts));
            if (delayMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(delayMilliseconds));
            for (var attempt = 1; ; attempt++) {
                try { replace(temp, target); return; }
                catch (IOException error) {
                    var code = unchecked((uint)error.HResult);
                    if (code != TransientReplaceError || attempt >= maxAttempts) throw;
                    Thread.Sleep(delayMilliseconds * attempt);
                }
            }
        }
    }
}