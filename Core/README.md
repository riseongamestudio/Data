# RiseOn Data

For Unity programmers: `com.riseon.data` saves local snapshots by typed key. The game has checkpoint times and data models.

## Contents

- [Requirements](#requirements)
- [Installation](#installation)
- [Overview](#overview)
- [Quick start](#quick-start)
- [Save budget](#save-budget)
- [Migration and legacy](#migration-and-legacy)
- [Consumer](#consumer)
- [Tools](#tools)
- [Components](#components)
- [Test](#test)
- [Change log](#change-log)
- [Startup profile](#startup-profile)
- [License](#license)

## Requirements

Dev installs dependencies according to the table; UPM resolve version in package.json. Dev installs Odin separately before using the pack.

| Package or tool | Minimum version | Installation | Purpose |
|---|---|---|---|
| Unity | 6000.7.0f1 | Unity Hub | Run Editor and Player |
| Odin Inspector | Unity 6000.7.0f1 support release | Asset Store, install manually | Open Settings and enable gate assembly `ODIN_INSPECTOR_4_1`  |
| `com.riseon.bootstrap` | 6.0.1 | UPM, registry RiseOn | Register the initialization step and boot results |
|  `com.riseon.debug` , optional | >=5.0.0 <6.0.0 | UPM, install separately | Command/panel in Editor or DEBUG_TOOLS; not needed for main API |
| `com.riseon.core` | 8.0.0 | UPM, registry RiseOn | Settings controls and DeferredSave |
| `com.riseon.serialization` | 5.0.0 | UPM, registry RiseOn | Select the type and configuration to be serialized |
| `com.unity.nuget.newtonsoft-json` | 3.2.2 | UPM, Unity Registry | Read and write JSON snapshots |

Dev installs the dependencies in the table from the registry. Local checkout developers can override with `file:` in a separate test project.

## Installation

Registry users add `com.riseon` at `https://upm.riseongamestudio.com`, `com.annulusgames` and `com.cysharp` at `https://package.openupm.com`. Dev uses the versions served in the registry according to the manifest.

<!-- riseon:self-install -->
```json
{
  "scopedRegistries": [
    { "name": "RiseOn", "url": "https://upm.riseongamestudio.com", "scopes": ["com.riseon"] },
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.annulusgames", "com.cysharp"] }
  ],
  "dependencies": { "com.riseon.data": "5.2.1" }
}
```
<!-- /riseon:self-install -->

Git user added `https://github.com/riseongamestudio/Data.git?path=/Core` in Package Manager; dependencies still take the version from the registry as an example. Local developers add `"com.riseon.data": "5.2.1"` to manifest dependencies.

Existing Data per-key users can explicitly convert a complete reviewed generated roster with `DataSdk.AdoptPerKeyAsync` before normal Data boot. The converter keeps original files and metadata, validates all models and current schemas, and durably reads back authenticated whole-set primary/backup using the registered local security profile. Missing or unknown history fails closed. See [existing-user adoption](Documentation~/ExistingUserAdoption.md) for lifecycle, failure and native acceptance requirements.

With Data.Cloud, startup can present verified remote candidates when no local image is usable. The store remains closed until the player selects a valid branch and a second read confirms the same owner, context and ordered branch contents. This local import does not resolve a server conflict or acknowledge a server head. A cloud absence result can initialize a signed-in save only when both local files are missing.

## Overview

Gameplay users only read/write locally via DataSdk. The game owns model, validation/migration, legacy importer and checkpoint schedule. Data owns envelope/backup/recovery, FIFO writer and committed snapshot. Consumer observes/imports/metadata using public API; Data does not know the sync service or owner.

Integrators use DataSdk and public contracts/keys/results. Dev uses instance `DataSdk.Boot` ; constructor `DataBootStep` is for internal package only. DataBootStep's DataStore and Stage are internal; The pack's editor/tests are accessed using friend assembly. Tools outside the package need to be moved from constructor store to Boot/API DataSdk.

## Quick start

The integrator opens **Project Settings > RiseOn > Data**, creates settings, adds a key with the name C#, a public concrete model with a parameterless public constructor, schema from 1 and contract/importer if necessary. Model uses regular JSON fields/properties; no need for attributes or partials. Validators block graphs that contain UnityEngine.Object, object/interface, or converters that are not yet supported. Dictionary uses key string. Snapshot must use the exact concrete type declared at root, member and collection element; codec rejects subtype with InvalidModel before enqueue, does not change file/version/checkpoint.

Integrator clicks **Apply catalog and preserve** to record `Assets/RiseOn/Data/Generated/DataKeys.g.cs`, `link.xml` and fingerprint; keep the artifact in source control. Keys are in namespace `RiseOn.Data.Generated`. Preservation holds model ctors/members and nested graphs. Import/build only checks stale, does not regenerate automatically.

The gameplay writer declares `declaration.Requires(DataSdk.Boot)` in BootStep, then calls the API on the Unity main thread after booting. A key = a monolithic object = a main file; The data that needs to be committed together is in the same object.

```csharp
using RiseOn.Data;
using RiseOn.Data.Generated;

var read = DataSdk.Load(DataKeys.Progress);
if (read.Code is DataCode.Missing) {
    var saved = await DataSdk.SaveAsync(DataKeys.Progress, new PlayerProgress(), read.Version);
    // Check saved.IsSuccess before depending on durability.
} else if (read.IsSuccess) {
    var draft = read.Value;
    draft.Level++;
    var saved = await DataSdk.SaveAsync(DataKeys.Progress, draft, read.Version);
    // StaleLocal requires a new read and a gameplay decision.
}
```

The caller checks `Code` , `Phase` , `Slot` , `Error` , `Detail` . Getter/Awake does not init. Load returns detached model; Fix the model without changing the cache. Save encoding/capture at call time, check expected version when it's the slot's FIFO turn, ACK CommittedLocal after promote. Multiple saves with the same token can be StaleLocal. Same schema/bytes keep same version/checkpoint. Cancel waiter does not withdraw the received write.

Gameplay writers call and await checkpoints when progress is needed. Flush waits for write to be received before the barrier's call and error response; Does not read new models, does not sync network, does not promise enough time when killing. No autosave timer or multi-slot transactions.

## Save budget

Set **Save budget (bytes)** under **Project Settings → RiseOn → Data** and apply the configuration. Size it for the largest complete save, including all keys, receipts, metadata, padding and authentication overhead. A separate per-key cloud budget does not raise this limit.

A write that would exceed the limit returns `DataCode.BudgetExceeded` in `DataPhase.Envelope`. The primary and backup stay unchanged. The next flush also reports the failure. For an existing file above the read limit the phase is `Read`. The store leaves that file in place and does not select an older backup or create defaults.

Inspect `result.Error is SaveBudgetExceededException size` for `size.RequiredBytes` and `size.LimitBytes`. To raise the limit, keep the existing game and key IDs, binding mode and provisioned material. Reopen the saved state under the updated configuration and resubmit any uncommitted change from that state.

## Migration and legacy

Model owner writes `IDataContract<T>` : Migrate gets the old schema/JObject and returns the current JSON schema; Validate throws an error when the model is invalid. Methods have no side effects and run on the main thread. Future Schema blocks writes and does not rollback old backups. Replace the field name/type/meaning to match the old schema/fixture.

The game owner writes `IDataLegacyImporter<T>` with primary/backup relative in persistentDataPath, outside the Data folder. Data reads bytes; importer keeps the old decoder, declares `HasAuxiliaryData` to check related Prefs on the main thread, does not edit the source/reward. When both files are absent but the secondary source has data, Data calls Decode with null bytes to let the game importer create a model from the secondary source; Secondary sources do not cover corrupt legacy files. Generate/Apply and build guard check both PrimaryPath/BackupPath (relative, not empty, not `.` / `..` , outside the zone `RiseOn/Data` ) using the same runtime rules; Just build the importer and read the two property paths, don't call Decode/HasAuxiliaryData or read the save. Importer encounters future schema throwing `DataSchemaException` . Data decode/validate primary then backup, commit/readback before marker. Valid store prevents reimport when killed before marker; marker is present but store/backup is lost, then RecoveryRequired. Old files/Prefs are kept.

The whole-set store writes `save-set.data` in the configured storage directory. The previous primary becomes `save-set.data.bak` on a successful replacement. Temporary files are never treated as checkpoints. File access errors leave recovery decisions pending.

## Consumer

Consumer writers use ObserveChanges to subscribe/replay the latest committed state; The callback has slot/version/checkpoint/cause, no payload, just after promotion on the main thread. Observer errors are reported via ObserverError/log, leaving the ACK of the committed write unchanged.

The consumer writer uses ReadCommittedBytes(key, expected) to get an immutable snapshot via a copy of bytes/schema/digest/checkpoint/metadata. Missing has token/metadata but not bytes. EncodeSnapshot/DecodeSnapshot uses codec/migration/validation without writing. ImportAsync commit via FIFO and expected; cause/baseline helps avoid echo.

Consumer writer uses UpdateMetadataAsync with namespace, bytes and expected MetadataVersion. Each namespace has its own CAS, the first default. Metadata with envelope/writer, do not change payload version, do not broadcast payload events, do not override new payload. Data does not interpret bytes/namespace.

The package developer declares `[assembly: DataSlot("<guid N>", "State", typeof(StateModel))]` to generate a key at `RiseOn.Data.Generated.<assembly_name_with_dots_replaced_by_underscores>.DataKeys` . Catalog subscription generator; Apply Data to create preservation for graph consumers. The game does not need to re-declare the key.

## Tools

The person renaming the key uses Preview renames → Refactor usages and apply catalog and preservation. Preview uses the pack's Roslyn runner to consolidate reference semantics across all `#if` combinations in each Assets/embedded package file, including scripts removed from the current assembly; Delete check usages along this line. Preview rejects files with more than 10 conditional symbols or references that cannot be resolved, and do not edit the source without proving binding. Changing files/adding scripts after preview must preview again. **Undo applied rename and usages** (Apply or Discard the entire previous draft catalog; the rename being edited requires Preview/Refactor) reverse the most recent rename in the catalog and source after the dev confirms; GUID/save file remains the same. Source read-only/stale or write artifact return errors and restore fixed source/settings; recovery error lists the path to be processed. No alias compatible.

The data inspector opens **RiseOn > Data > Inspector**, selecting Simulation/Runtime explicitly. Editor Boot uses `Library/RiseOn/DataSimulation/Store` ; Fixture Inspector specifically uses `Library/RiseOn/DataSimulation/Inspector/Store` , same engine/queue/Newtonsoft. Select Runtime to use the writer of the running DataSdk; Do not open the second writer or open the player save yourself. Load draft decodes typed objects via Odin; Save uses token when reading, stale/error keeps draft. Create draft explicit when Missing, Save validate. Fixture has broken primary/backup inject, future schema, disk-full, denied, interrupted promote/import marker and confirmation reset. Runtime Debug views status/version/schema/queue, reads explicit and Flush snapshots; Do not log the payload yourself.

Game writers get RODA001 semantics when File/Stream/PlayerPrefs can bypass the save API in the Data reference assembly. Literal root Assets/Packages/Library/Logs is ignored; Dynamic path needs review. Importer or IO outside of save uses local pragma with reason. Analyzer and guard bytes/version have limitations, do not detect all writers outside the process.

Dev uses **Discard unapplied catalog and preserve edits** to restore authoring to the time Apply or when creating settings; This operation keeps the source and Boot configuration. Devs use Preview/Refactor on the page before leaving if they want to edit the usages of the rename; The Apply/Discard box only applies the pack's catalog and artifacts. The developer who reopens the asset created before the snapshot needs to be applied once to get the Discard mark.

## Components

Source readers see [catalog/codec ](Runtime/Catalog/README.md) , [store ](Runtime/Store/README.md) , DataSdk, DataBootStep, Editor and Generator~.

## Test

Developer runs EditMode `RiseOn.Data.Tests` , PlayMode `RiseOn.Data.PlayTests` ; Roslyn harness via `tools/test_generator.py --workdir <test-directory>` ; rename semantic/conditional branch via `tools/test_rename.py --workdir <test-directory>` . `tools/build_generator.py` regenerates the deterministic DLL using compiler Unity 6000.7.0f1, Roslyn 4.3.1, netstandard.library 2.0.3 in NuGet cache. `tools/acceptance~` is specifically for mobile/stripping testing projects, does not run in the game itself. The maintainer copies `ProgressSnapshot.cs` into Assets and `DataAcceptance.cs` into Assets/Editor of the test project, runs batchmode `-executeMethod DataAcceptance.SetupData -quit` , then opens scene `Assets/DataProbe.unity` to test the probe. Setup creates Bootstrap profile `DataAcceptance` , only turns on Data step and assigns scene probe; Do not set a schedule in settings Data. Probe waits for readiness from `MonoBehaviour.Start` , after Auto activation. In the Editor, the maintainer adds component `PlayerProbe` via the harness to run with nested JSON/save checks; The self-generated callback probe only runs in the Player. Log `DATA_PROBE_PASS` records platform, but stripping/constructor on IL2CPP must be checked with real IL2CPP Player.

## Change log

Upgraders see [CHANGELOG](CHANGELOG.md) for API and integration.

## Startup profile

Dev configures on/off, blocking/background, predecessor, weight, text, error action and slow threshold in **Project Settings > RiseOn > Bootstrap**, per profile. Pack only declares `CreateDefaults()` and required dependencies; Business settings still belong to this pack.

Auto defaults to triggering a one-time boot from the first scene (unassigned scene uses Default). Dev wants to proactively turn off Auto and call `BootstrapSdk.Start(BootProfiles.Gameplay)` after Apply profile keys; The function returns the same `BootRun` when called back with the profile. Dev `await BootstrapSdk.Completed` to wait for the blocking step or call `WhenReady()` on the pack's corresponding BootStep to read the step results. Wait before activation or disabled step gives clear error; Other profiles after activation are rejected. Dev reads Snapshot/Report to see background steps.

## License

Distributor see [MIT ](LICENSE.md) .

Maintainers use the shared `RiseOn.Core.Editor.CodeRename` to merge symbol-bound edits from Editor, Player, and conditional branches in one preview; Dev views Paths before **Refactor usages and apply catalog and preservation**, creating new preview if source set or bytes have changed.

Developers view **Debug commands** on the package's own settings page. Missing Debug has **Install**; wrong major with warning and **Install supported Debug** at the top. Separate module supports `[5.0.0,6.0.0)`, no separate assets or settings page; execute command only when called.

The maintainer runs `tools/test-debug-module.py` at the root repo with Unity/Odin/HiddenDesk, `--package Core --debug with` and `--package Core --debug without` to check the presence/absence of real Debug. Add `--no-odin` in the new project to check the Requirements; Script checks Editor, Android/iOS and EditMode/PlayMode.

Optional Debug commands support `[5.0.0,6.0.0)` (Debug 5). Missing Debug offers Install; unsupported versions show a warning and Install supported Debug. Commands stay inactive until called.
