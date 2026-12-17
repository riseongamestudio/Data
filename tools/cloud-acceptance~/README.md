# Data.Cloud Acceptance

Maintainers run these scripts in a separate test project; never copy them into a game. The project installs Cloud and its dependencies through the manifest, Odin, and `testables: ["com.riseon.data.cloud"]`.

Run `python -I tools/cloud_acceptance.py --tooling <UPM-checkout> --project <test-project> --unity <Unity.exe> --stage prepare`, then run `setup`, `fixture`, `edit`, `play`, and `compile` in order, keeping `--tooling` at every stage. Tooling requires `riseon.unity_process` and `UnityLifetime.cs`. Prepare writes only new fixture files and refuses to overwrite existing files; setup creates Debug and Cloud settings; fixture applies the Data.Cloud test key. Every Unity stage uses the shared helper; the capture stage uses hidden D3D11 on desktop. Logs and images stay beside the test project; the receipt is `<log>.process.json` with a separate physical log for each invocation.

Run compile to check Android and iOS Player scripts. This stage does not build an IL2CPP/native app or prove that a cloud account is available; native checks require Play/tester/signing and the project's correct iCloud container.

For iOS, run the separate probe with `python -I tools/apple_cloud_probe.py --host <Mac-SSH> --key <SSH-key> --output <output> --remote /Volumes/SSD/BuildCache/impl1204/datacloud/<run> --runtime <simulator-runtime>`. The probe compiles the simulator/iphoneos bridge, creates a separate simulator, keeps the GameKit callback under fault injection, and emits the identity notification; it does not sign in or call real cloud services. The probe shuts down and removes its simulator for that run and keeps `evidence/native-wire.json` with the compile log. It does not replace iCloud account checks or Unity IL2CPP validation.

Set `RISEON_CLOUD_APPLE_WIRE` to that native JSON before the `edit` stage to check the path from bridged NSError through NativeWire and the manager to reconnect. These cases are explicitly skipped when the JSON is absent; the remaining manager cases do not require a Mac. Fixture settings include two keys, including one long name, so developers can inspect 300/360 px screenshots.
