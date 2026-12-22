using NUnit.Framework;
using RiseOn.Data.Cloud.Editor;
using UnityEditor;
using UnityEngine;

namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudSettingsTests {
        [Test] public void BootHasNoPublicConstructor() {
            Assert.IsEmpty(typeof(DataCloudBootStep).GetConstructors());
            Assert.AreSame(DataCloudSdk.Boot, DataCloudSdk.Boot);
        }
        [TestCase(BuildTarget.StandaloneWindows64)]
        [TestCase(BuildTarget.WebGL)]
        public void UnsupportedTargetDoesNotBlockTheBuild(BuildTarget target) {
            Assert.IsFalse(CloudValidation.Issues(target).Exists(value => value.blocking));
            Assert.DoesNotThrow(() => CloudBuildCheck.Validate(target));
        }
        [Test] public void NewAssetHoldsTheDefaultsTheRuntimeUsesWithoutOne() {
            var settings = ScriptableObject.CreateInstance<DataCloudSettings>();
            try {
                Assert.IsNull(settings.customConflictView);
                Assert.AreEqual(10, settings.uploadDelay);
                Assert.AreEqual(60, settings.maximumUploadDelay);
                Assert.AreEqual(new DataCloudText().title, settings.text.title);
            } finally { Object.DestroyImmediate(settings); }
        }
    }
}