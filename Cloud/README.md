# RiseOn Data.Cloud

This package coordinates whole-save-set recovery and explicit conditional synchronization for `com.riseon.data`. The stock Android bridge provides read-only whole-set recovery; the stock iOS GameKit bridge reports `Unsupported` because it cannot supply a stable cross-device iCloud principal. Neither stock bridge provides atomic conditional writes, so production upload, first cloud creation and conflict resolution remain `Unsupported`. Gameplay continues to call `DataSdk.Load` , `SaveAsync` , `FlushAsync` to save locally.

## Contents

- [Requirements](#requirements)
- [Installation](#installation)
- [Overview](#overview)
- [Conditional provider requirement](#conditional-provider-requirement)
- [Quick start](#quick-start)
- [Select save](#select-save)
- [Results and limitations](#results-and-limitations)
- [Testing and simulation](#testing-and-simulation)
- [Components](#components)
- [Change log](#change-log)
- [Startup profile](#startup-profile)
- [License](#license)

## Requirements

Dev installs dependencies according to the table; UPM resolve version in package.json. Dev installs Odin separately before using the pack.

| Package or tool | Minimum version | Installation | Purpose |
|---|---|---|---|
| Unity | 6000.7.0f1 | Unity Hub | Run Editor and Player |
| Odin Inspector | Unity 6000.7.0f1 support release | Asset Store, install manually | Open Settings and enable gate assembly `ODIN_INSPECTOR_4_1`  |
| `com.riseon.data` | 5.0.3 | UPM, registry RiseOn | Save snapshots, backups, imports and metadata locally |
| `com.riseon.auth` | 5.0.3 | UPM, registry RiseOn | Use a Play Games or Game Center session |
| `com.riseon.bootstrap` | 6.0.1 | UPM, registry RiseOn | Register the initialization step and boot results |
| `com.riseon.core` | 8.0.0 | UPM, registry RiseOn | Settings controls, DeferredSave and CodeRename |
|  `com.riseon.debug` , optional | >=5.0.0 <6.0.0 | UPM, install separately | Command/panel in Editor or DEBUG_TOOLS; not needed for main API |
| `com.google.play.games` | 2.3.0 | UPM, OpenUPM | Call Play Games Android; bridge uses games-v2 22.1.0 |
| `com.unity.nuget.newtonsoft-json` | 3.2.2 | UPM, Unity Registry | Read and write JSON snapshots |
| `com.unity.modules.uielements` | 1.0.0 | UPM, Unity Registry | Display interactive UIDocument |
| `com.unity.modules.androidjni` | 1.0.0 | UPM, Unity Registry | Call bridge Android |
| `com.apple.unityplugin.gamekit` | 4.1.0 | RiseOn Apple registry, opt-in on macOS for iOS | Call Game Center or saved-game container |
| `com.apple.unityplugin.core` | 3.3.0 | Transitive dependency of GameKit 4.1.0 | Apple Build Settings and native libraries |

Windows supports Editor simulation and Android without the Apple SDK. For iOS on macOS only, follow the [hosted Apple installation in Auth](https://github.com/riseongamestudio/Auth#installation), then configure entitlements and the container in Apple Build Settings. Add only the `com.apple.unityplugin` scope at `https://upm.riseongamestudio.com`; GameKit 4.1.0 resolves Core 3.3.0 transitively.

Dev installs the dependencies in the table from the registry. Local checkout developers can override with `file:` in a separate test project.

## Installation

Dev integrates the following registry and dependencies into the project manifest:

```json
{
  "scopedRegistries": [
    {
      "name": "RiseOn",
      "url": "https://upm.riseongamestudio.com",
      "scopes": ["com.riseon"]
    },
    {
      "name": "OpenUPM",
      "url": "https://package.openupm.com",
      "scopes": ["com.google.play.games", "com.google.external-dependency-manager", "com.cysharp", "com.annulusgames"]
    }
  ],
  "dependencies": {
    "com.riseon.data.cloud": "5.0.3"
  }
}
```

For Git installs, use `https://github.com/riseongamestudio/Data.git?path=/Cloud` and retain the dependency registries above. For iOS on macOS, use the opt-in hosted Apple installation above; no manual native build or local tarball installation is required.

Dev uses the registry version according to the following entry; When developing locally, replace version with `file:D:/Unity/Projects/Data/Cloud` .

<!-- riseon:self-install -->
```json
{ "dependencies": { "com.riseon.data.cloud": "5.1.5" } }
```
<!-- /riseon:self-install -->

## Overview

The integration treats every Data catalog key as one whole save set. Conditional synchronization requires the provider capability described below. Core owns local commits and cloud receipts. Boot recovers before gameplay; a local Save commits on this device and never schedules an upload. Use an explicit safe Sync checkpoint for remote reconciliation.

## Recovering at startup

Enable **Retry** on the Data.Cloud step in existing Bootstrap profiles. New profiles include it by default. Register the conflict view in Data.Cloud settings before starting Bootstrap. A custom view must be usable before Home and must respect each copy's availability. A missing or damaged local set has no selectable local copy.

A player can choose a validated remote branch. Before local import, Data reads again and checks the current owner, ordered contents and conflict context. Choosing a branch does not replace or acknowledge a remote head. Deferring keeps the store closed. A timeout, cancellation or unconfirmed empty list never authorizes a reset. Existing local data and pending receipts retain their existing admission policy.

Bootstrap reports `RecoveryConflict` for unresolved choices, `RecoveryUnconfirmed` for ambiguous absence, `RecoveryUnavailable` for no reply and `RecoveryReadFailed` for a rejected read. The Retry decision re-inspects local storage if the previous gate retired. Do not restart Bootstrap or skip its Data prerequisite.

## Conditional provider requirement

The trusted package composition must supply an audited `IConditionalSetProvider` before whole-set synchronization can write. At one serialization point, it must compare the account/principal, exact expected head and context (or create only if absent), then write the exact payload. Native conflict replacement additionally requires `IConditionalSetBranchProvider` to compare the complete ordered branch digest vector. A client read/check followed by an ordinary native write does not satisfy this contract.

An attempt ID must remain bound to its account and exact payload. Replaying an applied attempt must not apply it again or manufacture a rejection proof. `PermanentlyRejectedAsync` may return true only for that exact tuple when it can never commit. SDK acceptance is not an acknowledgement: Core retains the pending receipt until independent authenticated readback or a valid permanent rejection. The in-memory Editor endpoint implements this protocol only within its process lifetime; it supplies no backend or cross-device evidence.

## Quick start

1. Dev completes Data and Auth, opens **Project Settings > RiseOn > Data > Cloud**, creates settings.
2. Configure the whole-save-set security and envelope budget in Data settings. **Keys** retains legacy generated bindings and per-key budgets; these do not filter the whole set. **Sync timing** explains explicit checkpoints. Legacy debounce/maximum-wait values remain editable for compatibility and existing validation, and do not schedule whole-set uploads. Apply bindings when legacy authoring validation requests it.
3. Dev checks boot plan: `DataCloudSdk.Boot` is the only instance for integration, constructor `DataCloudBootStep` is only for internal packs; The instance is automatically registered by the Bootstrap catalog and `Requires(DataSdk.Boot, AuthSdk.Boot)` . **Dev needs to place gameplay/scene activation after Data.Cloud in the current boot plan.** Bootstrap does not have a public API for the package to insert this dependency into every available gameplay step. Gameplay only requires Data to wait for the cloud step when the game turns on the cloud.
4. Dev leaves View Prefab empty to use native dialog. To change the view, select the UI Toolkit prefab that has exactly one `IDataCloudConflictView` , `UIDocument` and `PanelSettings` .
5. Game calls `DataCloudSdk.SyncAsync` in Home/settings when Connect or receives `NeedsSafeSync` mid-session: stop mutation while awaiting, then Reload Data before continuing. Remote reconciliation happens only at Boot or an explicit Sync call. Update, reconnect and pause do not send cloud data or reopen a view; pause may flush local storage.

Rename keys through Data's refactor process. Apply again if legacy authoring reports a stale artifact. Removing a legacy binding does not exclude the key from the whole save set or delete remote snapshots. Type/schema changes require migration of local data and fixtures.

## Select save

Players see native `AlertDialog` / `UIAlertController` according to the operating system's interface and light/dark; Editor displays `UIDocument` by skin in default sorting order 31000. Each copy has retention time and device name; missing metadata shows “Unknown”. View displays all candidates, including error versions; Error version cannot be selected for import.

The player chooses **This Machine**, **Cloud** or **Later** for the entire save set. Later/closing the view or a view error preserves local data and suppresses background work for this session. An explicit `DataCloudSdk.SyncAsync` at a safe checkpoint may read fresh local/cloud state and ask again without restarting. Reconnect, pause/resume and ticks never reopen the chooser or synchronize remotely. Suppression stays set through repeated Defer, cancellation, stale context, invalid candidates, transport/write/receipt failures and unknown outcomes; only successful whole-set reconciliation clears it. Keep gameplay mutation stopped while awaiting and reload Data after a successful cloud selection.

Dev writes views according to the small contract below; package instantiate/close prefab and manage PanelSettings separately. View only returns selection, does not save or call remotely. View automatically animates in/out; EventSystem is not needed for UI Toolkit. Dev keeps sorting order custom view in the decision range 30000–32767; default 32760 according to Bootstrap. Dev selects desktop/WebGL in Editor but still receives error configuring view to test simulation; prebuild Player unsupported bypasses cloud validation. Validator reports views below this range because it may be covered by the boot layer 10000–19999 or Debug 20000–29999.

```csharp
public interface IDataCloudConflictView {
    UnityEngine.UIElements.UIDocument Document { get; }
    System.Threading.Tasks.Task<DataCloudChoice> ChooseAsync(
        DataCloudConflict conflict, System.Threading.CancellationToken token);
}
```

Dev returns `DataCloudChoice.KeepLocal` , `.UseCloud(index)` or `.Defer` . `DataCloudConflict` only gives metadata and candidate status to the view. Disable/destroy prefab or cancel waiter to return Defer; package does not create EventSystem itself. Dev keeps prefab/UIDocument enabled and chooses a sorting order higher than boot cover when needed.

## Results and limitations

The migrated model returns one whole-set outcome in `SyncResult.Keys`; `Slot` is `Guid.Empty`. Subscribe to `ObserveChanges` after Boot for an immediate immutable snapshot followed by increasing event `Version` values on the captured owner context. Subscriptions end at owner retirement; subscribe again for a new owner. A throwing observer cannot change the committed result or stop other observers. The getter does not initialize the SDK.

`ConflictPending` means an unresolved/deferred choice remains for this owner; it stays true after a deferred retry returns Canceled, Busy, ViewError, Offline, StaleLocal, InvalidCandidate, ReceiptFailed or UnknownOutcome. `Result` reports the latest operation/lifecycle outcome independently. `Pending` means a durable dispatched attempt awaits reconciliation, so Defer alone does not set it. A local Save can change `Checkpoint` and `Dirty` while preserving the choice and without remote IO. Successful reconciliation clears the deferred latch and public choice flag; a concurrent newer local Save may still leave Dirty/NeedsSafeSync true. Retirement publishes StaleContext with the old choice flag false and ends that subscription.

Editor simulation seeds the entire committed save set using the empty GUID. It does not require a legacy Keys entry or select a per-key remote.

Whole-set synchronization never treats SDK acceptance as success. `Ready` requires an independently authenticated matching head or an applied valid remote choice. `ReceiptFailed` with `RemoteAccepted=true` means the exact pending head was observed but local bookkeeping failed. Cancellation, changed identity or a lost response can leave `UnknownOutcome`; pending remains until exact readback or an audited permanent rejection proof. A newer local checkpoint can remain dirty after an older pending upload is acknowledged.

Android checks the native player before and after a fresh enumeration. When the native slot is missing, the independent REST check requests `games_lite` and `drive.appdata` silently. The snapshot list can require the second scope even after the application check succeeds. This permission covers the [game's hidden application data](https://developers.google.com/workspace/drive/api/guides/appdata) and permits changes there. The recovery check uses only GET requests. The player must explicitly continue before Google can display the permission prompt. The read itself never opens a consent screen or an account picker. With the same in-memory credential it checks [the application and player](https://developer.android.com/games/services/web/api/rest/v1/applications/verify) and reads [all snapshot pages for that player](https://developer.android.com/games/services/web/api/rest/v1/snapshots/list). Only a complete matching response with no target slot can confirm first use. Missing grants, stale data, mismatches, incomplete responses and deadlines keep the result unconfirmed. A signed-in Games session alone may lack the grant. No token is returned to Unity. This read adds no conditional-write capability.

When Google requires interaction, Cloud Boot ends the unconfirmed read and offers a separate permission dialog. Only **Continue with Google** starts the Google flow. Canceling or dismissing it leaves the save untouched. After approval, Boot checks the same player session, reopens local storage, and reads the cloud again. If the slot is still empty, the native bridge uses the returned grant once for that verification instead of asking Google for another silent grant. The credential never crosses into Unity or persists across launches. Approval alone cannot establish that a save is missing. A newly visible save is recovered through the normal validation path. A second unresolved result returns control to Bootstrap without opening another permission dialog in that attempt.

For Android startup diagnostics, filter logcat by `RiseOnCloudProof`. Each first-use check reports its final stage, reason, status type, numeric status and elapsed milliseconds once. A resolution request leaves the cloud state unconfirmed until a new read succeeds. The log contains no player ID, credential, filename, URL or response body.

The stock iOS whole-set identity operation stops with `Unsupported` before using its device-local ubiquity-token mapping. That mapping cannot identify the same iCloud account across devices. A stable cross-device account binding and independent native validation are required before whole-set recovery can be supported there.

Native reads and ordinary writes do not close the physical compare-and-swap gap. Until a provider satisfies the contract above, stock upload, cloud creation and conflict replacement remain unavailable; an extra client preflight or readback cannot make them atomic. This package does not provide a transaction server or authoritative balances. Restore IAP purchase rights through the store.

## Testing and simulation

Dev runs Editor using existing Auth simulation; Data.Cloud does not create its own SignedIn. The active whole-set remote fixture is process-local memory, separated by simulated account/iCloud and lost when its endpoint is disposed or reset; local snapshots belong to Data simulation. Dev uses **Add cloud copy from committed local**, edits local via Data Inspector, then **Sync at safe checkpoint** to check views and multiple candidates. Dev can choose Offline, Quota, UnknownAfterWrite, change iCloud emulator or reset fixture when Play Mode is stopped.

Dev opens Debug group **Data.Cloud**, section **Inspect cloud saves** to read dirty/pending/errors and inspect candidates decoded with Data codec; Click Sync only when the mutation has stopped. The tool does not write payload/token to the log.

Dev uses `RODC001` to detect direct semantic calls to PGS Saved Games/GameKit Saved Games from the Data.Cloud reference assembly. Assembly of package/adapters/vendor is exempted by identity, game namespace is not exempted. Dev has his own reason for using local pragma `#pragma warning disable RODC001` with explanation; Self-written JNI/PInvoke still needs review because the C# analyzer does not know the native content.

The maintenance developer uses [runner acceptance ](https://github.com/riseongamestudio/Data/blob/com.riseon.data.cloud/5.0.3/tools/cloud_acceptance.py) with [fixture ](https://github.com/riseongamestudio/Data/blob/com.riseon.data.cloud/5.0.3/tools/cloud-acceptance~/README.md) in a separate project to run EditMode/PlayMode, compile Player Android/iOS, and use a project lacking Odin to check Requirements. [Script analyzer ](https://github.com/riseongamestudio/Data/blob/com.riseon.data.cloud/5.0.3/tools/cloud_analyzer.py) uses compiler path explicit, Roslyn 4.3.1 and netstandard 2.0.3; `--check` compares DLL with source. Release developers still have to check IL2CPP, cloud accounts, two devices, quota and account/iCloud switch on the test environment; Editor does not verify delivery.

Source for native integration dev: [SnapshotsClient ](https://developers.google.com/android/reference/com/google/android/gms/games/SnapshotsClient) , [Google Saved Games ](https://developer.android.com/games/pgs/android/saved-games) , [Apple fetch Saved Games ](https://developer.apple.com/documentation/gamekit/gklocalplayer/fetchsavedgames(completionhandler:) ).

Dev uses **Discard unapplied binding edits** to restore bindings to the time Apply or when creating settings; Boot, view and simulation configurations are kept. Devs leaving the page while still editing bindings will choose Apply or Discard. Dev sets settings at `Assets/RiseOn/Data.Cloud/Resources/` , holds Apply code at `Assets/RiseOn/Data.Cloud/Generated/` , then puts assets and generated files into source control.

Dev build desktop/WebGL gets an explicit initialization error and results in `Unsupported` ; Boot returns `NotApplicable` to the cloud, allowing the local part to continue. Validator does not block Players just because of platforms other than Android/iOS.

Dev allows Auth LocalOnly to still receive Data.Cloud `Degraded` with a source/reason and postcondition that allows the following step to run, even if the binding list is empty. Dev handles real configuration errors through Boot failure.

Dev opening an existing asset but without a Discard mark needs to Apply bindings once; The dev creates new settings with a Discard mark right from the moment of creation.

## Components

| Directory | Used by the maintainer |
|---|---|
| `Runtime/Sync`, `Bindings` | Whole-set reconciliation, explicit simulation and typed bindings through Data |
| `Runtime/Platforms` | Android SnapshotsClient and bridge Foundation/GameKit/UIKit iOS |
| `Runtime/View` | Contract UIDocument and lifecycle prefab/native dialog |
| `Editor` | Settings, Apply deterministic, build validation, fixture and UI Toolkit simulation |
| `Generator~`, `Analyzer` | Source, check semantics and DLL `RODC001` |
| `Tests` | Race/dirty/receipt/owner, codec envelope, PlayMode UIDocument |

## Change log

Dev upgrade reads [CHANGELOG ](CHANGELOG.md) .

## Startup profile

Dev configures on/off, blocking/background, predecessor, weight, text, error action and slow threshold in **Project Settings > RiseOn > Bootstrap**, per profile. Pack only declares `CreateDefaults()` and required dependencies; Business settings still belong to this pack.

Auto defaults to triggering a one-time boot from the first scene (unassigned scene uses Default). Dev wants to proactively turn off Auto and call `BootstrapSdk.Start(BootProfiles.Gameplay)` after Apply profile keys; The function returns the same `BootRun` when called back with the profile. Dev `await BootstrapSdk.Completed` to wait for the blocking step or call `WhenReady()` on the pack's corresponding BootStep to read the step results. Wait before activation or disabled step gives clear error; Other profiles after activation are rejected. Dev reads Snapshot/Report to see background steps.

## License

Distributed Dev reads [MIT ](LICENSE.md) .

Developers view **Debug commands** on the package's own settings page. Missing Debug has **Install**; wrong major with warning and **Install supported Debug** at the top. Separate module supports `[5.0.0,6.0.0)`, no separate assets or settings page; execute command only when called.

The maintainer runs `tools/test-debug-module.py` at the root repo with Unity/Odin/HiddenDesk. Profile Core checks the presence/absence of real Debug; Cloud checks that Debug is supported, the fixture metadata is in the wrong major, and the fixture Auth command/dependency Debug type is in the copy to isolate the module without Debug. Auth still requires Debug, so consumer Cloud cannot completely avoid Debug.

Optional Debug commands support `[5.0.0,6.0.0)` (Debug 5). Missing Debug offers Install; unsupported versions show a warning and Install supported Debug. Commands stay inactive until called.


## Read-only synchronization and admission limits

Each authoritative read in an explicit `SyncAsync` checkpoint has a ten-second deadline, including the native identity checks around that read. Timeout returns `Unavailable`; caller cancellation returns `Canceled`, and retirement returns `StaleContext`. A transport that ignores cancellation cannot retain the public sync gate. Late replies are discarded and late faults are observed. Timeout never certifies cloud absence, clears a pending attempt, or changes local primary/backup bytes. This bound does not impose a deadline on player choices, local writes, conditional dispatch or historical receipt/fence operations.

The native recovery wrapper retains its original platform's conflict presentation capability while its account lease remains current. For a supported single-head conflict, the default native dialog can select a valid remote set for local download without a conditional writer. KeepLocal upload and native multi-branch replacement still require their respective conditional capabilities. The wrapper does not expose ordinary platform writes as CAS. Custom-prefab and Editor presentation keep their existing precedence. Actual native dialog rendering and callbacks require platform validation.

An admitted authoritative reader can reconcile an already account-owned local set through `SyncAsync` without a conditional writer. Exact authenticated readback can settle a pending receipt; an unchanged local set can download a remote head. Unknown observations, unresolved attempts, foreign owners, unsupported catalog data and stale identity preserve local bytes. Upload, create-if-absent, KeepLocal/merge rebasing and native branch replacement still require their conditional capabilities. Local opaque receipt namespaces survive downloads and internal initial ownership binding.

Defaults newly created after verified authoritative absence retain that verified account in the local receipt. Native enumeration without an account-bound absence proof remains Unknown and cannot authorize this path. Existing guest data is never adopted on login. The internal initial `Bind` operation is not a public guest adoption or cross-account transfer API; no such policy is supplied here. The recovery/provider interfaces and registration are internal trusted composition seams, not a public custom-provider extension API.

The managed regression harness proves client planning, real public Sync, codec and file-writer behavior using synthetic identities and a read-only in-memory transport. It does not prove native callbacks, vendor freshness, physical accounts, durable remote CAS or cross-device operation. The Editor WholeSetSimulation remains process-local and provides no production persistence guarantee.