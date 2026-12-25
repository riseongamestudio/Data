# Change log

## [8.0.1] - 2026-12-25

- A checkout that changes line endings, which Git does on Windows, no longer makes the generated keys look edited or out of date.

## [8.0.0] - 2026-12-25

- **Breaking for `com.riseon.data.cloud`:** needs its version 8. The save of another account now waits in its own file on the device.

## [7.0.0] - 2026-12-23

- **Breaking:** needs RiseOn.Bootstrap 9. What happens when the step fails is now chosen in the step's own settings on the Bootstrap page. By default the player can only try again, because playing without the save would lose progress.

## [6.0.2] - 2026-12-23

- Fixed: with Data.Cloud, progress saved right after the player chose the cloud save could overwrite that save. The player is asked again instead.

## [6.0.1] - 2026-12-23

- Same package content as 6.0.0; the repository contract checks now match it.

## [6.0.0] - 2026-12-23

- Settings: keys are reordered by dragging, or with the action `data.keys.move`; the rename, apply, discard and undo buttons are below the Keys section.
- The preview of `data.settings.create` lists the asset it creates.
- **Breaking:** `DataSdk.ObserveChanges(keys, observer)` -> the `DataSdk.Changed` event. It does not replay the current data on subscribe and works before boot. `DataChange.Slot` -> `Key`; `DataChange.Code` is removed.
- **Breaking:** `DataCode.NotInitialized` -> `NotReady`.
- **Breaking:** `DataResult` / `DataResult<T>` -> `RiseOn.Core.Result<DataCode>` / `Result<T, DataCode>`. `Phase`, `Slot`, `Detail` and the exception `Error` -> `Error.Message` (starts with the step) and `Error.Exception`. `DataPhase` is internal. `LocalRead<T>` and `CommittedSnapshot` expose `Code` and `ResultError Error`; `LocalRead<T>.Value` throws when the read failed.
- **Breaking:** `SaveAsync`, `ResetAsync`, `ImportAsync`, `UpdateMetadataAsync`, `FlushAsync` and `AdoptPerKeyAsync` return `UniTask`, and canceling the token throws `OperationCanceledException`. They wait for `DataSdk.Boot` when Data is not open yet.
- The link to Bootstrap is the shared one, in the same place on every settings page.
- Add the `RiseOn.Data.TestSupport` assembly: `TestSave.OpenAsync(keys)` gives a test its own throwaway save.
- Add `DataSdk.UpdateAsync`, which loads, changes and saves in one line.
- **Breaking:** the legacy importer setting and `IDataLegacyImporter<T>` are gone; every choice was already rejected. Remove the last argument (`, null`) of each key in your generated `DataKeys` file, then press **Apply**.
- **Breaking:** the local save opens at once. Data no longer waits for an account or the cloud, and `requireCloud` and the cloud recovery contracts are gone.
- **Create settings** makes the game's save key and a 1 MB size limit, so a new project can apply its keys at once. Existing values are never replaced.

## [5.2.1] - 2026-12-22

- Report a whole-save size failure as `DataCode.BudgetExceeded` with required and configured byte counts. Preserve the original primary, backup, version and pending flush result.
- Keep a primary that exceeds the configured read budget out of backup recovery. The save format, configured limits and game identity stay unchanged.

## [5.2.0] - 2026-12-21

- Validate startup conflict candidates and re-read the complete ordered snapshot before importing a player-selected branch locally. Never acknowledge a canonical server head from a conflict.
- Keep unresolved, canceled and retired sessions closed. Distinguish unconfirmed absence from transport failure. Verified cloud absence cannot replace damaged local progress.

## [5.1.0] - 2026-12-21

- Add explicit full-roster `DataSdk.AdoptPerKeyAsync` for retained Data per-key saves. Validate every key with current contracts, preserve metadata and originals, and authenticate/read back durable whole-set primary and backup using the registered local profile.
- Keep detection fail-closed for incomplete/unknown/interrupted histories; do not add defaults/reset or Cloud acknowledgement shortcuts.

## [5.0.11] - 2026-12-19

- Publish the corrected Unity 6.7 package artifact.

## [5.0.10] - 2026-12-18

- Require Odin Inspector 4.1 and the corrected Unity 6.7 dependency closure.

## [5.0.5] - 2026-12-18

- Publish the Odin Inspector 4 and Unity 6.7 dependency closure.

## [5.0.3] - 2026-12-18

- Publish against the served Auth 5.0.3 dependency and the current Unity 6.7 tooling.

## [5.0.2] - 2026-12-18

- Publish the clean Unity 6.7 dependency closure.


## [5.0.1] - 2026-12-17

- Fix release metadata and publish the Unity 6000.7 migration after the frozen 5.0.0 tag validation attempt.

- **Breaking:** Unity 6000.7.0f1 is now the minimum supported Editor version.

### Changed

- Migration for `com.riseon.data@5.0.0`: the package ID remains `com.riseon.data`. Use namespace `RiseOn.Data` and `DataSdk`. Update assembly references and singular RiseOn settings/resource paths together. No compatibility aliases are provided.


### AI CLI P1 root rewrite

- Normalize rename inputs once, rejecting ambiguous or conflicting pairs before preview or apply; route both Debug installers through the shared asynchronous package action.

- Register catalog and cloud actions with generated schemas and strict DTOs; keep all settings writes behind the shared action service.

- Route catalog drafts and cloud simulation through the action service; report generated-file drift and true no-op applies.


For integration programmers and package maintainers.


## [3.0.1] - 2026-12-09

- README correctly names the operation Refactor usages and apply catalog and preservation.

## [3.0.0] - 2026-12-08

- The preview rename maintainer only parses keyed assemblies and referenced assemblies, still merges Editor/Player and scripts eliminated by condition; Do not create Roslyn compilation for any unrelated packages.

### Bug fix

- Maintainer uses fixture acceptance with separate Bootstrapper profile for Data; setup is no longer reflected in settings Data's deleted calendar. Probe waits for readiness in Start after Auto activation and records the correct running platform.


### Change

- Dev configures boot schedule according to Bootstrapper 4.0.0 profile; pack declares by default via `CreateDefaults()` and keeps its own business configuration.
- The consumer receives a clear error when waiting before activating or when the profile turns off the step; RiseOn dependency matches the versions checked in the local sandbox.

## [2.0.3] - 2026-12-08

### Change

- Debug is an optional module, removing direct dependencies and Debug references from the core assembly. Install Debug major 3 to use command/panel; The settings page always has status and Install, warning when the major is wrong. Main API and data retention intact.

## [2.0.2] - 2026-12-08

### Fix

- Maintainers use Utils 6.0.0 for helper testing and shared rename coordination; no more copies of FileGuard or compiler runner in package.


### Fix

- The core package documentation only guides local snapshots and public contracts; Remove the expansion pack name from the introduction. The package list in the original README of the repo remains the same.
- Install Bootstrapper 3.1.0, Debug 3.0.1 and Serializables 3.0.1 tested with this version; The API and save format are unchanged.

## [2.0.1] - 2026-12-07

### Change

- Dev Preview/Refactor/Undo rename uses one pass of symbol analysis for Editor, Player and condition branch; runner uninitializes metadata on assemblies without source candidates, keeping snapshot checks before writing. The maintainer uses lowerCamelCase for internal fields, preserving the envelope format and public API.

- The integrated dev installs `com.riseon.utils` at least 5.1.3 to rename in settings (Preview/Refactor/Undo via CodeRename) to run the analysis process with GC workstation, without exceeding the 60 second limit on the first run.

- The integrated dev installs `com.riseon.bootstrapper` 3.0.1, `com.riseon.serializables` 3.0.0 according to the dependency table in README.
- Dev configures catalog using Unity serialization; dev saves snapshot Data using JSON concrete model according to Data contract and does not attach SerRef/EnumMap converter.

## [2.0.0] - 2026-12-06

### Change

- Dev integration uses `DataSdk.Boot` ; constructor `DataBootStep` is only internal. Dev removes all `new DataBootStep()` and uses SDK instance; narrow public API requires major.
- Dev Apply or Discard the entire draft catalog before Undo applying rename and usages; rename being edited needs to Preview/Refactor first. The tool rejects any recording in advance if there is still a draft, keeping the settings, usages and artifacts intact.

- Dev creates new settings with a Discard mark right from the moment of creation; Dev opens an asset without a milestone and needs to Apply once.

- Dev uses the Apply button to write the catalog in the correct range, Discard to remove authoring that has not been applied, and the Apply/Discard box when leaving the page. The developer reverses the applied rename with a separate button that confirms and checks the source separately from the Undo asset.
- Dev Apply catalog is not empty then quit Odin only get Requirements error; generated key is wrapped in `ODIN_INSPECTOR` .
- Dev opens Debug and sees captions starting with verbs; Debug in batches grouped by package displayName.
- Dev installs the correct version of dependencies in package.json from the registry; dev install Odin separately before using the pack.

## [1.0.0] - 2026-12-05

### Added

- Local core `DataSdk` /DataBootStep, typed key/catalog and Newtonsoft JSON; does not depend on Auth/native service SDK.
- Envelope has digest, checkpoint and version; writer FIFO, temp verification, backup, promotion, recovery keeping error bytes and explicit reset.
- Snapshot detached, CAS payload, import has version, observer replay and opaque metadata with its own CAS.
- Legacy importer of the game; commit/readback before the marker and prevent re-import after the store already exists.
- Settings, typed factory/link.xml/fingerprint, CodeRename, Data Inspector and simulation fixture.
- Consumer slot generator, analyzer RODA001 and EditMode/PlayMode/Roslyn checker.

### Fix

- The integrator receives InvalidModel first if the snapshot contains a subtype at root/member/collection; No more ACKs and loss of private members when Load.
- Key renamers can check both Player/platform/define and script branches in addition to the current configuration; Revert takes the name already applied even though the draft has been further edited. Delete uses the same usages check.
- The importer configurator gets the legacy settings issue API (renamed to IssueDescriptor)/build block for both legacy paths wrong; runtime keeps the same guard.
- The maintainer has DataStore/Stage internal, static local helper and compares according to the pack convention.

### Integrated

- New users declare keys at Project Settings > RiseOn > Data, Apply artifact, declare gameplay Requires(DataSdk.Boot), then use Load/SaveAsync/FlushAsync.
- The person transferring the old save needs to write the game's importer, keeping the legacy source and removing the old writer during game integration; pack does not fix the game itself.

DataStore/Stage API users outside the package need to switch to public DataSdk/contract/key/result; API narrowing changes need to be major when releasing from a consumer version.