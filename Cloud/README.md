# RiseOn Data.Cloud

Keeps the player's `com.riseon.data` saves in Google Play Games (Android) and iCloud (iOS). The game keeps saving with `DataSdk`; this package uploads by itself, and asks the player when two devices have different progress.

## Contents

- [Requirements](#requirements)
- [Installation](#installation)
- [Overview](#overview)
- [Quick start](#quick-start)
- [While the game runs](#while-the-game-runs)
- [When another player signs in](#when-another-player-signs-in)
- [When two devices have different progress](#when-two-devices-have-different-progress)
- [Settings](#settings)
- [Platform setup](#platform-setup)
- [Test in the Editor](#test-in-the-editor)
- [Result codes](#result-codes)
- [FAQ](#faq)
- [Components](#components)
- [Change log](#change-log)
- [License](#license)

## Requirements

| Dependency | Installation | Purpose |
|---|---|---|
| Unity 6000.7.0f1 or newer | Unity Hub | Editor and builds |
| [Odin Inspector](https://odininspector.com) 4.1 | By hand from the Asset Store, before this package | Editor controls; every RiseOn package requires it |
| `com.riseon.data` | Automatic, RiseOn registry | Local save |
| `com.riseon.auth` | Automatic, RiseOn registry | The cloud save belongs to the signed-in player. Brings Google Play Games on Android |
| `com.riseon.bootstrap` | Automatic, RiseOn registry | Boot step |
| `com.riseon.core` | Automatic, RiseOn registry | Shared utilities |
| `com.riseon.platform` | Automatic, RiseOn registry | The dialog that asks which save to keep |
| `com.cysharp.unitask` | Automatic, OpenUPM registry | Async API |
| `com.unity.nuget.newtonsoft-json` | Automatic, Unity registry | JSON |
| `com.unity.modules.uielements` | Automatic, built into Unity | Conflict view |
| `com.unity.modules.androidjni` | Automatic, built into Unity | Android bridge |

Set up `com.riseon.data` and `com.riseon.auth` first.

## Installation

Install Odin Inspector first. Then add this to `Packages/manifest.json`. Keep the registries and packages the project already has.

<!-- riseon:self-install -->
```json
{
  "scopedRegistries": [
    { "name": "RiseOn", "url": "https://upm.riseongamestudio.com", "scopes": ["com.riseon"] },
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.google", "com.cysharp", "com.annulusgames"] }
  ],
  "dependencies": {
    "com.riseon.data.cloud": "8.2.1"
  }
}
```
<!-- /riseon:self-install -->

Git: in Package Manager, choose **Add package from git URL** and enter `https://github.com/riseongamestudio/Data.git?path=/Cloud`. Keep the registries above: the dependencies come from them.

Local: set the dependency to a `file:` path, `"com.riseon.data.cloud": "file:D:/path/to/Data/Cloud"`. Keep the registries above: the dependencies come from them.

## Overview

- The game does not change how it saves: this package watches `DataSdk` and uploads what changed.
- The boot step brings a new device up to date before the steps that read the save.
- While the game runs, newer progress from another device is only announced (`NeedsSync`); the game decides when to take it.
- When both devices have progress of their own, the player chooses. Neither copy is dropped without an answer.

## Quick start

There is nothing to call for uploads. The boot step runs after Data and Auth. Progress is uploaded about 10 seconds after a save, and at once when the player leaves the game.

Boot steps that read the player's progress require Data, as they would without this package. They then wait for the cloud too, so that a new phone starts with the old phone's progress:

```csharp
using RiseOn.Bootstrap;
using RiseOn.Data;
using Cysharp.Threading.Tasks;
using System.Threading;

public sealed class GameStep : BootStep {
    public override BootStepSettings CreateDefaults() => new();

    // The game step also waits for the first sync.
    public override void Declare(BootDeclaration declaration) => declaration.Requires(DataSdk.Boot);

    public override UniTask<BootResult> ExecuteAsync(BootContext context, CancellationToken token) =>
        UniTask.FromResult(BootResult.Succeeded());
}
```

The cloud never blocks the game. Offline, not signed in or not set up, the game starts with the progress on the device and synchronizes later.

## While the game runs

If another device saved newer progress, the pack does not replace data under a running game. It sets `NeedsSync`. Call `SyncAsync` where the game can reload, such as the main menu:

```csharp
using RiseOn.Data.Cloud;
using UnityEngine;

public sealed class SyncButton : MonoBehaviour {
    public async void SyncNow() {
        if (!DataCloudSdk.State.NeedsSync) return;
        var result = await DataCloudSdk.SyncAsync(destroyCancellationToken);
        if (result.IsSuccess) Debug.Log("Read your models from DataSdk again.");
        else Debug.Log(result);
    }
}
```

For a cloud icon or a settings screen, read `DataCloudSdk.State` (`IsSyncing`, `HasUnsyncedProgress`, `NeedsSync`, `LastResult`, `LastSyncedUtc`) and listen to `DataCloudSdk.StateChanged`.

## When another player signs in

A save belongs to a player from its first upload or download. It never goes to another player's cloud.

| On this device | The signed-in player's cloud | Result |
|---|---|---|
| Never synced | Empty | The save is uploaded and belongs to this player |
| Never synced | Has a save | The player chooses, see [below](#when-two-devices-have-different-progress) |
| Belongs to this player | Any | Normal sync |
| Belongs to another player | Has a save | The cloud save is opened, without a question |
| Belongs to another player | Empty | A new game starts, without a question |

The other player's save stays on the device, with everything that was not uploaded yet, and is opened again when that player signs in. After signing out, the game goes on with the same save, and it still belongs to the player who left.

A running game cannot follow such a change, so the pack shows a dialog with a single button:

| | Android | iOS |
|---|---|---|
| The button | Restarts the app | Closes the app, because iOS lets no app restart itself; the player opens it again |
| Then | The app starts with the new account's save | The same. Players who allowed notifications get one that opens the app |

The dialog waits until the cloud can be read, so the restart really opens the other save. If it could not be read when the game started, no dialog comes later: the next start of the game switches. Signing out, or signing in again as the same player, shows nothing. Its words are in the settings, and `DataCloudSdk.Text` translates them.

To decide in the game instead, set **Account change** to **Game Handles** in Project Settings > RiseOn > Data > Cloud. Then only `NeedsSync` is set, and the next `SyncAsync` or start of the game switches.

## When two devices have different progress

The player chooses between this device and the cloud in a native dialog. "Later" keeps both, and the game continues with this device's progress. A new install with no progress of its own takes the cloud save without asking.

Tell the player what each save holds, so the choice is easy. Set this before the boot steps run, because the dialog can open there:

```csharp
using RiseOn.Data.Cloud;
using RiseOn.Data.Generated;
using UnityEngine;

public sealed class SaveDescription  {
    // DataKeys.Progress is a key of your Data settings, with a model that has a Level field.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void DescribeSaves() =>
        DataCloudSdk.DescribeSave = copy => copy.TryRead(DataKeys.Progress, out var progress) ? "Level " + progress.Level : null;
}
```

To show your own dialog, put a script like this on a prefab and select the prefab under **Custom Conflict View**:

```csharp
using System.Threading;
using Cysharp.Threading.Tasks;
using RiseOn.Data.Cloud;
using RiseOn.Data.Generated;
using UnityEngine;
using UnityEngine.UI;

public sealed class ConflictView : DataCloudConflictView {
    [SerializeField] private Text device, cloud;
    [SerializeField] private Button keepDevice, useCloud;

    public override async UniTask<DataCloudChoice> ChooseAsync(DataCloudConflict conflict, CancellationToken token) {
        device.text = Level(conflict.ThisDevice);
        cloud.text = Level(conflict.Cloud[0]);
        useCloud.interactable = conflict.Cloud[0].IsAvailable;
        int pressed = await UniTask.WhenAny(keepDevice.OnClickAsync(token), useCloud.OnClickAsync(token));
        return pressed == 0 ? DataCloudChoice.ThisDevice : DataCloudChoice.Cloud();
    }

    private static string Level(DataCloudCopy copy) => copy.TryRead(DataKeys.Progress, out var progress) ? "Level " + progress.Level : "";
}
```

`conflict.Cloud` has more than one save when the platform kept several copies. Show them all, or the newest by `SavedUtc`.

## Settings

**Project Settings > RiseOn > Data > Cloud**. The package works without a settings asset; the page creates it on your first change.

| Setting | Default |
|---|---|
| Custom Conflict View | Empty uses the device's own dialog |
| Dialog words | English. To translate, set `DataCloudSdk.Text` when the language changes |
| Upload delay | 10 seconds after the last save, 60 seconds at most while the game keeps saving |

## Platform setup

- **Android:** in Play Console, open Play Games Services > Configuration and turn on **Saved Games**. Without it every sync returns `Unavailable`.
- **iOS:** install the Apple GameKit package (macOS only), then set the saved-game container in Apple Build Settings and enable iCloud Documents for the app ID. Register the app in App Store Connect and turn on Game Center. The player needs iCloud Drive turned on.

## Test in the Editor

The Editor uses a simulated cloud with the platforms' conflict rules. On the settings page choose a scenario (online, offline, no answer, failed write, lost reply). In Play mode, **Newer progress from another device** and **Conflict with another device** act as a second phone. **Clear simulated cloud** starts over.

## Result codes

| Code | Meaning | What to do |
|---|---|---|
| `Synced` | Device and cloud are the same | Reload models after `SyncAsync` |
| `UploadPending` | Nothing newer in the cloud; the upload is not confirmed yet | Nothing |
| `NeedsSync` | The cloud has other progress | Call `SyncAsync` where the game can reload |
| `ConflictPending` | The player chose "Later" | Ask again at a good moment |
| `NotSignedIn`, `Offline`, `Unavailable` | The cloud cannot be reached | Nothing; the pack tries again |
| `NotReady` | The boot step has not run | Call it after boot |
| `NotConfigured` | Data settings are incomplete | Complete the Data settings page |
| `TooLarge` | The save is above the limit in Data settings | Raise the limit or save less |
| `InvalidCloudSave` | The cloud save is damaged or from a newer game version; it is never overwritten | Ask the player to update the game |
| `SessionChanged` | The player signed out or changed during the sync | Nothing |
| `LocalError`, `ViewError` | Saving on the device or your conflict view failed | Read `result.Error` |
| `Unsupported` | Not Android or iOS | Nothing |

## FAQ

**`Offline` on an Android phone that has a connection?** Until the Play Games configuration is published, only its testers can use cloud saves. Add the phone's Google account in Play Console under **Play Games Services > Setup and management > Testers**. A new tester can see a few failed syncs in the first minutes.

**`NotSignedIn` on an iPhone that is signed in to iCloud?** The build has no iCloud container: iCloud is off for the app ID, or the saved-game container in Apple Build Settings is empty. A player gets the same answer when iCloud Drive is off, for the phone or for this game. It also happens before the app is registered in App Store Connect with Game Center on: until then Game Center has no lasting ID for the player, so there is nothing to keep the save under.

**Does the player lose progress after signing out?** No. The save on the device stays usable and uploads after the next sign-in.

**Another player signs in on the same phone?** If that player already has a cloud save, the pack asks which progress to keep. The first player's cloud save is not touched.

**Can I keep the best of both saves?** Not automatically. Read both copies in a custom view and let the player choose.

## Components

| Component | Job | Detail |
|---|---|---|
| `DataCloudSdk` | `SyncAsync`, `State` and `StateChanged` | [While the game runs](#while-the-game-runs) |
| `DataCloudSdk.Boot` | The boot step that runs the first sync | [Quick start](#quick-start) |
| `DataCloudConflictView` | Base class of the game's own conflict screen | [When two devices have different progress](#when-two-devices-have-different-progress) |
| `DataCloudText` | The words of the conflict dialog | [When two devices have different progress](#when-two-devices-have-different-progress) |
| `DataCloudCode` | What a sync answered | [Result codes](#result-codes) |
| Simulation | Tries the cloud in the Editor | [Test in the Editor](#test-in-the-editor) |

## Change log

See [CHANGELOG.md](CHANGELOG.md).

## License

[MIT](LICENSE.md)