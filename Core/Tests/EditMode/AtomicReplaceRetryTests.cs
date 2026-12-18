﻿using System;
using System.IO;
using NUnit.Framework;

namespace RiseOn.Data.Tests {
    public sealed class AtomicReplaceRetryTests {
        [TestCase(0, 0)]
        [TestCase(-1, 0)]
        [TestCase(3, -1)]
        public void InvalidRetryConfigurationIsRejectedBeforeReplacement(int maxAttempts, int delayMilliseconds) {
            var attempts = 0;
            Assert.Throws<ArgumentOutOfRangeException>(() => AtomicReplaceRetry.Run("incoming.tmp", "current.data",
                (source, destination) => attempts++, maxAttempts, delayMilliseconds));
            Assert.That(attempts, Is.Zero);
        }

        [Test]
        public void MissingReplacementIsDiagnosedAsAnArgumentError() {
            Assert.Throws<ArgumentNullException>(() => AtomicReplaceRetry.Run("incoming.tmp", "current.data", null));
        }

        sealed class ReplaceError : IOException {
            internal ReplaceError(uint code) { HResult = unchecked((int)code); }
        }

        [Test]
        public void TransientReplacementErrorRetriesTheSameAtomicOperationUntilSuccess() {
            var attempts = 0;
            AtomicReplaceRetry.Run("incoming.tmp", "current.data", (source, destination) => {
                Assert.That(source, Is.EqualTo("incoming.tmp"));
                Assert.That(destination, Is.EqualTo("current.data"));
                if (++attempts < 3) throw new ReplaceError(0x80070497u);
            }, delayMilliseconds: 0);
            Assert.That(attempts, Is.EqualTo(3));
        }

        [Test]
        public void PersistentReplacementErrorRemainsAnExplicitWriteFailureAtTheBound() {
            var attempts = 0;
            var failure = Assert.Throws<ReplaceError>(() => AtomicReplaceRetry.Run("incoming.tmp", "current.data", (source, destination) => {
                attempts++;
                throw new ReplaceError(0x80070497u);
            }, delayMilliseconds: 0));
            Assert.That(unchecked((uint)failure.HResult), Is.EqualTo(0x80070497u));
            Assert.That(attempts, Is.EqualTo(3));
        }

        [Test]
        public void SharingViolationIsReturnedImmediatelyWithoutRetryOrFallback() {
            var attempts = 0;
            var failure = Assert.Throws<ReplaceError>(() => AtomicReplaceRetry.Run("incoming.tmp", "current.data", (source, destination) => {
                attempts++;
                throw new ReplaceError(0x80070020u);
            }, delayMilliseconds: 0));
            Assert.That(unchecked((uint)failure.HResult), Is.EqualTo(0x80070020u));
            Assert.That(attempts, Is.EqualTo(1));
        }
    }
}