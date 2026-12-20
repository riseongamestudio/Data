# Debug module checks

Maintainers pass `--hiddendesk <UPM>/tools/hiddendesk/hiddendesk.ps1` from a tooling checkout/bundle containing `riseon.unity_process` and `UnityLifetime.cs`. Every phase, including createProject and headless phases, uses the same lifetime helper, separate logs for each invocation, and a hidden desktop while sharing the Licensing Client. Full receipts are in `<output>-reports/unity-invocations/<id>/process.json`; the lookup copy is `<log>.process.json`. UPM/IPC errors return 126, timeouts return 124 and fail the phase. Release developers update the public pin after tooling is released; never pin an unpublished local commit.

Data.Cloud checks also pass `--tooling <UPM checkout>` to `cloud_acceptance.py` at every stage; capture uses hidden-desktop D3D11 and the other stages use headless mode through the same helper.

Maintainers run Python 3.11+, Unity 6000.7.0f1 with Android/iOS support, and a valid Odin installation on Windows:

```powershell
python tools/test-debug-module.py --unity '<Unity.exe>' --odin-source '<Sirenix>' --hiddendesk '<UPM>/tools/hiddendesk/hiddendesk.ps1' --local-root '<RiseOn repo directory>' --output '<temp>/debug-core-without' --package Core --debug without
```

Use `--debug with` to test Debug 5.0.8; add `--package Cloud` to test both Core and Cloud. Cloud uses `--debug with` or `--debug unsupported`: the unsupported fixture sets the local Debug package version to 4.0.0 to verify that only Debug 5 activates the module. Auth outside this repository still depends on Debug and has no package-level Debug module gate; a real Cloud profile cannot omit Debug. To check Cloud without Debug separately, use `--package Cloud --debug without --auth-without-debug-fixture`: this copies Auth after removing its Debug command directory and manifest dependency; the Auth core source stays unchanged. `auth-fixture.json` records what was removed. This is an isolated dependency fixture, not an unmodified Auth consumer; the Auth repository is not changed. Core `without` rejects a dependency closure that still pulls Debug.

Add `--no-odin` in a new output to check that only the expected Requirements errors remain; add `--extra-source <path>` to check a package at the same time. The script copies source into LocalPackages and keeps logs/XML/compile JSON in `<output>-reports`; each process has a 600-second timeout. Tests check the Editor and Android/iOS players: Debug modules are present in the Editor only for the supported major; players omit modules by default because DEBUG_TOOLS is not enabled.

CI operators provide a `self-hosted, Windows, riseon-unity` runner and `RISEON_UNITY`, `RISEON_ODIN_SOURCE`, `RISEON_HIDDENDESK`, `RISEON_SOURCE_ROOT` (the RiseOn repository closure at the exact revision under test). The workflow checks Core presence/absence, Cloud with real Debug, Cloud without Debug using the Auth fixture and the Cloud major gate, plus both Odin profiles. Workflow configuration does not prove that a GitHub job ran. Consumers must perform a separate registry check after serving a new version. Managed tests do not replace native or on-device evidence.

Use `--phase compile --debug-tools` to verify Debug modules in Android/iOS player scripts when DEBUG_TOOLS is enabled and Debug has the supported major; missing or wrong major is still rejected.

Keep explicit Achievement fault skips separate (run in a separate process) and keep the nine Data.Cloud native Apple-wire cases for dedicated device evidence. The parser accepts only listed skips with zero failed/inconclusive tests and at least one passed test, even when Unity/NUnit reports the aggregate status as `Skipped:Ignored`; any other skip fails the job. Details are in XML and `.summary.json`; a native skip is not treated as checked.

The `--debug-tools` profile is a CompilePlayerScripts fixture with exactly the Tester symbols supplied by DebugBuild.BuildPlayer(Tester): DEBUG_BUILD_TESTER, DEBUG_TOOLS, DEBUG_REQUEST_ADAPTER. It does not set DEBUG_TOOLS alone because that is an invalid Debug combination. The fixture does not call a native build or bypass the build-adapter validator; it is not native BuildPlayer/IL2CPP evidence.

Add `--graphics` if Unity crashes headlessly while quitting: check phases run D3D11 on HiddenDesk and do not bring a window to the user's desktop. CI with Odin uses this mode; without Odin, Requirements are checked in graphics-free batchmode. An exit crash still fails the job and is not converted to a pass because a report exists.
### Optional module checks

GitHub checks assembly contracts on every pull request. Run the Unity matrix on a licensed Windows runner with the `riseon-unity` label using Actions → Run workflow. Set the repository variable `RISEON_UNITY_RUNNER` to `enabled` for automatic runs on pushes to main. The hosted contract checks do not compile Unity players.
