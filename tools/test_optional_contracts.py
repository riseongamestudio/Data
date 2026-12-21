"""Validate the optional assembly boundary independently of a Unity installation."""
import json
from pathlib import Path
import unittest
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]


def read(path):
    return json.loads((ROOT / path).read_text(encoding="utf-8-sig"))


class OptionalModuleTests(unittest.TestCase):
    def test_debug_activation_and_dependencies(self):
        for directory, owner, symbol in MODULES:
            with self.subTest(owner=owner):
                module = read(f"{directory}/Runtime/Debug/{owner}.Debug.asmdef")
                self.assertEqual(module["name"], owner + ".Debug")
                self.assertCountEqual(module["references"], [
                    owner, "RiseOn.Debug", "RiseOn.Debug.Tools",
                ])
                self.assertCountEqual(module["defineConstraints"], [
                    "ODIN_INSPECTOR_4_1", symbol, "UNITY_EDITOR || DEBUG_TOOLS",
                ])
                self.assertEqual(module["versionDefines"], [{
                    "name": "com.riseon.debug", "define": symbol,
                    "expression": "[5.0.0,6.0.0)",
                }])
                self.assertFalse(module.get("includePlatforms"))
                self.assertFalse(module.get("excludePlatforms"))

    def test_base_assemblies_can_load_without_debug(self):
        for directory, owner, _ in MODULES:
            with self.subTest(owner=owner):
                manifest = read(f"{directory}/package.json")
                self.assertEqual(manifest["unity"], "6000.7")
                self.assertNotIn("com.riseon.debug", manifest["dependencies"])
                for folder, suffix in (("Runtime", ""), ("Editor", ".Editor")):
                    assembly = read(f"{directory}/{folder}/{owner}{suffix}.asmdef")
                    self.assertIn("ODIN_INSPECTOR_4_1", assembly["defineConstraints"])
                    for ref in assembly["references"]:
                        self.assertFalse(ref.startswith("RiseOn.Debug") or ref.endswith(".Debug"), ref)

    def test_cloud_packages_private_grant_screen(self):
        library = ROOT / "Cloud/Runtime/Platforms/Android/RiseOnDataCloud.androidlib"
        gradle = (library / "build.gradle").read_text(encoding="utf-8-sig")
        self.assertIn("manifest.srcFile 'AndroidManifest.xml'", gradle)
        manifest = ET.parse(library / "AndroidManifest.xml")
        android = "{http://schemas.android.com/apk/res/android}"
        grants = [a for a in manifest.findall("./application/activity")
                  if a.get(android + "name") == "com.riseon.datacloud.CloudBridge$GrantActivity"]
        self.assertEqual(len(grants), 1)
        self.assertEqual(grants[0].get(android + "exported"), "false")
        self.assertIsNone(grants[0].find("intent-filter"))

    def test_cloud_requires_auth_and_the_current_data_release(self):
        core = read("Core/package.json")
        cloud = read("Cloud/package.json")
        self.assertNotIn("com.riseon.auth", core["dependencies"])
        self.assertIn("com.riseon.auth", cloud["dependencies"])
        self.assertEqual(cloud["dependencies"]["com.riseon.data"], core["version"])


MODULES = (
    ("Core", "RiseOn.Data", "DATA_SUPPORT_DEBUG"),
    ("Cloud", "RiseOn.Data.Cloud", "DATA_CLOUD_SUPPORT_DEBUG"),
)


if __name__ == "__main__":
    unittest.main()
