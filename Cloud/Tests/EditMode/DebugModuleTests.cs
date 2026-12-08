using NUnit.Framework;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class DebugModuleTests {
        [TestCase("3.0.0", true), TestCase("3.0.1", true), TestCase("3.1.0-preview.1", true), TestCase("3.0.0-preview.1", false), TestCase("3.0.1+build.1", true), TestCase("2.9.9", false), TestCase("4.0.0", false), TestCase("invalid", false)]
        public void SettingsMatchSupportedDebugRange(string version, bool supported) { Assert.That(Editor.DebugModule.Supports(version), Is.EqualTo(supported)); }
    }
}