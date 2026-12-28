# Change log

## [8.2.2] - 2026-12-28

- Editor only: the simulated cloud moved from `Library` to `UserSettings/RiseOn`, so deleting `Library` no longer loses it. It starts over once.

## [8.2.1] - 2026-12-25

- Needs RiseOn.Data 8.0.1, where line endings no longer make generated files look edited.

## [8.2.0] - 2026-12-25

- iOS: after another account signed in and the player closed the game, a notification opens it again when tapped. Only players who already allowed notifications see it. Its words are in the settings and in `DataCloudSdk.Text`.

## [8.1.0] - 2026-12-25

- **Changed:** when another account signs in while the game runs, the pack shows a dialog with a single button that restarts the app, which then opens with that account's save. iOS lets no app restart itself, so there the button closes the game. Signing out changes nothing. To decide in the game as before, set **Account change** to **Game Handles** in Project Settings > RiseOn > Data > Cloud.

## [8.0.0] - 2026-12-25

- **Changed:** a save that was synced once stays with its player. When another player signs in, the next `SyncAsync` or start of the game opens that player's own save, or a new game if there is none. The first player's save waits on the device and comes back with that player. Before, it could be uploaded to the other player's cloud.
- **Changed:** signing in alone gives the save to nobody. Progress that never reached a cloud still goes to the first player whose cloud is empty, and the player is asked when the cloud already has a save.
- Steps that require `DataSdk.Boot` now wait for this pack too, so a game no longer has to name `DataCloudSdk.Boot`. Needs RiseOn.Bootstrap 10.
- When the step fails, the steps that need Data still run with the progress on the device. The popup, when chosen, has its own words.
- Google Play Games now comes only through `com.riseon.auth`, so its version is set in one place.

## [7.1.1] - 2026-12-24

- Fixed: a game with RiseOn.Core 9 could get an older Auth pack that does not compile with it. This version needs RiseOn.Auth 8.0.0.

## [7.1.0] - 2026-12-24

- The conflict dialog comes from `com.riseon.platform`, which replaces `com.riseon.core.platformkit`. In the Editor it looks like the build target's own dialog.

## [7.0.0] - 2026-12-23

- **Breaking:** needs RiseOn.Bootstrap 9. What happens when the step fails is now chosen in the step's own settings on the Bootstrap page. The default is to continue, as before.
- The conflict dialog uses RiseOn.Core.PlatformKit, the same dialog in the Editor and on both platforms.

## [6.0.1] - 2026-12-23

- Fixed: when Play Games or GameKit kept two copies and the player chose a cloud copy, the game could go on with the progress of this device until the next sync.
- Fixed: after the player chose a copy that this device had replaced earlier, syncing stayed at `UploadPending` until the game was restarted.

## [6.0.0] - 2026-12-23

- **Breaking:** the conflict view setting is **Custom Conflict View** (`customConflictView`, also the input name of the settings action); assign it again.
- **Breaking:** needs the RiseOn.Auth release with `UniTask`, `Result` and the `AuthSdk.StateChanged` event.
- The link to Bootstrap is the shared one, in the same place on every settings page.
- **Breaking:** the pack now uses the conflict handling of Play Games and GameKit. Progress uploads by itself on Android and iOS; the earlier 5.x versions could not upload.
- **Breaking:** the cloud never blocks startup. The game starts offline, without sign-in and on a first install.
- **Breaking:** `SyncAsync` returns one `Result<DataCloudCode>`. Per-key bindings, `Reconnect`, `PauseAsync` and `IDataCloudConflictView` are gone. A custom dialog derives from `DataCloudConflictView`.
- Fixed: with several kept copies on the platform, the player's choice was never uploaded and the question came back up to 10 times.
- Google Drive permission is no longer requested.
- Fixed: on Android the game closed when a save was uploaded.
- Fixed: an iOS build did not link, because GameKit was missing from the framework that holds the native code.
- Fixed: on iOS a reinstalled game could start as new, because iCloud lists no saves for about a second after an install.
- On Android the `Offline` error also names the other cause: an account that is not a tester of an unpublished Play Games configuration.
- `DataCloudSdk.DescribeSave` adds a line such as "Level 23" to each save in the conflict dialog. This device's save now shows its time.
- Dialog words can be translated with `DataCloudSdk.Text`.
- The Editor simulation follows the platforms' conflict rules and can act as a second device.

## [5.1.6] - 2026-12-22

- Surface Data 5.2.1 local budget failures as `TooLarge` during sync preflight. Stop before dispatch and retain the last local checkpoint.
- Preserve `ReceiptFailed` and the remote acceptance flag when a write has already been accepted.

## [5.1.5] - 2026-12-21

- Request permission for the game's private Drive data during Android first-use verification. A Games-only grant could pass player verification while the snapshot list returned HTTP 401.
- Let snapshot requests use the remaining verification time. Previously a slow first page could fail after 1.5 seconds even with time left.
- Offer permission recovery for incomplete grants. Cancellation, missing permissions and failed requests leave progress untouched.

## [5.1.4] - 2026-12-21

- Use the result of the Google permission screen for the immediate Android recovery read. The read no longer depends on Google retaining a default account after approval.
- Restrict the result to one read for the same player and clear it when the boot attempt ends. Keep application, owner and snapshot verification mandatory.

## [5.1.3] - 2026-12-21

- Use the Unity Android library manifest in Gradle so the private Google permission screen is included in the installed application.

## [5.1.2] - 2026-12-21

- Offer an explicit Google permission step when silent verification requires interaction. Recheck storage and the current player after approval before recovering progress or confirming first use.
- Keep network, account mismatch and changed-save reasons distinct. Closing the prompt or receiving an ambiguous reply leaves progress untouched.

## [5.1.1] - 2026-12-21

- Report the stage, outcome, status code and elapsed time of Android first-use verification without logging account or save data.

## [5.1.0] - 2026-12-21

- Present verified cloud branches before release, re-read the selected snapshot and expose Bootstrap Retry for recoverable failures with specific diagnostics.
- Verify first-use absence through a silent, application- and player-bound Android snapshot listing. Preserve local files on ambiguous, unavailable or changed results.
- Require Data 5.2.0.

## [5.0.11] - 2026-12-19

- Publish the corrected Unity 6.7 package with Odin Inspector 4.1.

## [5.0.10] - 2026-12-18

- Require Odin Inspector 4.1 and the corrected Unity 6.7 dependency closure.

## [5.0.5] - 2026-12-18

- Publish the Odin Inspector 4 and Unity 6.7 dependency closure.

Integrators see this section for API and package usage. Changes according to Keep a Changelog.

## [5.0.3] - 2026-12-18

- Publish against Data 5.0.3 and Auth 5.0.3 with the current Unity 6.7 tooling.

## [5.0.1] - 2026-12-17

- Fix release metadata and publish the Unity 6000.7 migration after the frozen 5.0.0 tag validation attempt.

- **Breaking:** Unity 6000.7.0f1 is now the minimum supported Editor version.

### Changed

- Whole-save-set explicit SyncAsync can reopen conflict choice after Later/closing or a view error without reboot. Lifecycle work remains suppressed until successful reconciliation; retries retain fresh reads and all owner/local/candidate fences.

- Migration for `com.riseon.data.cloud@5.0.0`: the package ID remains `com.riseon.data.cloud`. Use namespace `RiseOn.Data.Cloud` and `DataCloudSdk`. Update assembly references and singular RiseOn settings/resource paths together. No compatibility aliases are provided.


- Advertise and enforce the stable GUID remove input, with settings controls submitting the same typed action.

## [3.0.1] - 2026-12-09

- The developer uses the Utils general control theme for all child controls in the simulated view, including the scroll bar when the content overflows.

## [3.0.0] - 2026-12-08


### Change

- Dev configures boot schedule according to Bootstrapper 4.0.0 profile; pack declares by default via `CreateDefaults()` and keeps its own business configuration.
- The consumer receives a clear error when waiting before activating or when the profile turns off the step; RiseOn dependency matches the versions checked in the local sandbox.

## [2.0.2] - 2026-12-08

### Change

- Debug is an optional module, removing direct dependencies and Debug references from the core assembly. Install Debug major 3 to use command/panel; The settings page always has status and Install, warning when the major is wrong. Main API and data retention intact. Using Bootstrapper 3.1.0 and Data 2.0.3 tested with this version.

- Integrated dev using Utils 6.0.0; compiler/scanner rename tracks progress and supports cancellation according to Utils contracts.

## [2.0.1] - 2026-12-07

### Change

- Maintainers use lowerCamelCase for field implementation and fixture; dev keeps the public API, JSON cloud/bookkeeping key, and metadata format intact.

- The integrated dev installs `com.riseon.utils` at least 5.1.3 according to the served registry version.

- Integrated dev uses the same batch versions: `com.riseon.data` 2.0.1, `com.riseon.auth` 2.0.1.

- The integrated dev installs `com.riseon.bootstrapper` 3.0.1 according to the dependency table in README.

## [2.0.0] - 2026-12-06

### Change

- Integrated developers use `DataCloudSdk.Boot` instead of `new DataCloudBootStep()` because the constructor is only internal; dev uses Data 2.0.0.
- Dev selecting desktop/WebGL in Editor still receives conflict view/ordering and bindings configuration error; build Player unsupported bypasses native/common cloud validation so local Data continues to run.

- Dev creates new settings with a Discard mark right from the moment of creation; Dev opens an asset without a milestone and needs to Apply once.

- Upgraded dev moves settings from `Assets/RiseOn/DataCloud/Resources/` to `Assets/RiseOn/Data.Cloud/Resources/` , moves generated files to `Assets/RiseOn/Data.Cloud/Generated/` , keeps `.meta` , then Apply bindings; Do not keep generated copies at the old path. Changing the artifact path requires major.
- Dev finds the subpage at **Project Settings > RiseOn > Data > Cloud**, uses Discard to edit bindings that have not been applied and select Apply/Discard when leaving the page.
- Dev checks desktop/WebGL for Unsupported and Boot NotApplicable for a reason; Local data/achievements continue to be available.
- Dev boot Auth cancel/LocalOnly with zero binding accepts Degraded with valid source; Booting completed. Dev uses default custom conflict view 32760 in decision range 30000–32767; validator reports self-covering configuration. Dev removes binding using Utils' common X icon.
- Dev Apply bindings accept generated source with Odin gate, even if the catalog is not empty.
- Dev opens Debug and sees captions starting with verbs; Debug in batches grouped by package displayName.
- Dev installs the correct version of dependencies in package.json from the registry; dev install Odin separately before using the pack.

## [1.0.0] - 2026-12-05

### Added

- Dev selects key from Data catalog and Apply binding typed with durable GUID, full envelope budget, debounce/maximum wait.
- The game uses DataCloudSdk.Boot after Data/Auth, SyncAsync at secure checkpoints and ObserveChanges with replay; local save continues via DataSdk.
- Player chooses native/cloud in native Android/iOS dialog, UI Toolkit simulation or prefab UIDocument; Defer suppresses background work for the session; explicit safe Sync can retry the whole-set choice.
- Dev has pending/receipt metadata via Data writer, lineage/preflight, stale import, owner/iCloud guard and separate outcome when ACK/receipt error is lost.
- Dev has fixture Editor according to Auth simulation, Debug decoded candidates, analyzer RODC001 and EditMode/PlayMode checker.

### Fix

- The player creates a save after reconciling the empty slot keeping the binding owner/iCloud offline and restarting; iCloud change does not send old saves to new account.
- The dev import package receives valid Unity metadata and the Cloud analyzer is loaded into the compiler.
- The player changes iCloud when reading/writing/selecting the version to receive the end result of the request; write dispatched keeps UnknownOutcome and pending, late callback does not ACK.
- The player loses their iOS network after reconciling, keeping dirty and pushing themselves when reconnecting; error keeping domain/code vendor.
- Dev distinguishes keys on settings 300–360 px; The long name collapses in the same row as the budget and delete button.

### Integration

- Devs need to place gameplay/scene activation after Data.Cloud in the boot plan because Bootstrapper currently does not have a public API to manually insert this barrier into every gameplay step.
- iOS Dev adds Apple GameKit/Core on Mac and selects container in Apple Build Settings itself; Windows uses Google dependency and Editor simulation.