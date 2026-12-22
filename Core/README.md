# RiseOn Data

Saves the game's objects on the device: encrypted, with a backup, and written so that a crash or a full disk cannot damage the last good save. `com.riseon.data.cloud` adds Play Games and iCloud on top.

## Contents

- [Requirements](#requirements)
- [Installation](#installation)
- [Overview](#overview)
- [Quick start](#quick-start)
- [Common tasks](#common-tasks)
- [Settings](#settings)
- [Result codes](#result-codes)
- [Command line](#command-line)
- [FAQ](#faq)
- [Components](#components)
- [Change log](#change-log)
- [License](#license)

## Requirements

| Dependency | Installation | Purpose |
|---|---|---|
| Unity 6000.7.0f1 or newer | Unity Hub | Editor and builds |
| [Odin Inspector](https://odininspector.com) 4.1 | By hand from the Asset Store, before this package | Editor controls; every RiseOn package requires it |
| `com.cysharp.unitask` | Automatic, OpenUPM registry | Async API |
| `com.riseon.bootstrap` | Automatic, RiseOn registry | Boot steps and startup order |
| `com.riseon.core` | Automatic, RiseOn registry | Settings pages and shared utilities |
| `com.riseon.serialization` | Automatic, RiseOn registry | Serialized types in settings |
| `com.unity.nuget.newtonsoft-json` | Automatic, Unity registry | JSON |

## Installation

Install Odin Inspector first. Then add this to `Packages/manifest.json`. Keep the registries and packages the project already has.

<!-- riseon:self-install -->
```json
{
  "scopedRegistries": [
    { "name": "RiseOn", "url": "https://upm.riseongamestudio.com", "scopes": ["com.riseon"] },
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.cysharp", "com.annulusgames"] }
  ],
  "dependencies": {
    "com.riseon.data": "6.0.0"
  }
}
```
<!-- /riseon:self-install -->

Git: in Package Manager, choose **Add package from git URL** and enter `https://github.com/riseongamestudio/Data.git?path=/Core`. Keep the registries above: the dependencies come from them.

Local: set the dependency to a `file:` path, `"com.riseon.data": "file:D:/path/to/Data/Core"`. Keep the registries above: the dependencies come from them.

## Overview

- Each saved object is a plain C# class with a key in **Project Settings > RiseOn > Data**. The key's generated name, `DataKeys.Progress`, carries the class, so a call cannot mix up two objects.
- The boot step opens the save. After it, `Load` reads from memory and `UpdateAsync` changes and saves in one call.
- A save writes a new file and keeps the last good one as the backup. A damaged save opens from the backup and answers `Recovered`.

## Quick start

1. Write a plain class. Public fields and properties are saved; no attributes are needed.

```csharp
using System.Collections.Generic;

public sealed class PlayerProgress {
    public int Level;
    public Dictionary<string, int> Items = new();
}
```

2. Open **Project Settings > RiseOn > Data**, press **Create settings**, add a key named `Progress` with this class, and press **Apply**. This generates `DataKeys.Progress`. Commit the generated files and the settings asset.
3. Save with one line, after the Data boot step:

```csharp
using RiseOn.Data;
using RiseOn.Data.Generated;
using Cysharp.Threading.Tasks;
using UnityEngine;

public sealed class LevelUp {
    // DataKeys.Progress is a key of your Data settings, typed PlayerProgress.
    public static async UniTask LevelUpAsync() {
        var saved = await DataSdk.UpdateAsync(DataKeys.Progress, progress => progress.Level++);
        if (!saved.IsSuccess) Debug.LogError(saved);
    }
}
```

Awaitable calls return `UniTask<Result<…, DataCode>>` (`RiseOn.Core`). A call made before the boot step has opened Data waits for it. Canceling the token throws `OperationCanceledException`; a save that already started still finishes.

A boot step that needs the save declares `declaration.Requires(DataSdk.Boot)`.

## Common tasks

**Read**

```csharp
using RiseOn.Data;
using RiseOn.Data.Generated;
using UnityEngine.UI;

public sealed class LevelLabel  {
    public static void Show(Text levelText) {
        var read = DataSdk.Load(DataKeys.Progress);
        if (read.IsSuccess) levelText.text = "Level " + read.Value.Level;
    }
}
```

`Value` is a copy. Changing it changes nothing until you save. Reading `Value` of a failed result throws.

**Save a value you read earlier.** `SaveAsync` takes the version you read and returns `StaleLocal` if something else saved in between, so that you can decide what to do:

```csharp
using RiseOn.Data;
using RiseOn.Data.Generated;
using Cysharp.Threading.Tasks;
using UnityEngine;

public sealed class SetLevel  {
    public static async UniTask SetLevelAsync(int level) {
        var read = DataSdk.Load(DataKeys.Progress);
        read.Value.Level = level;
        var saved = await DataSdk.SaveAsync(DataKeys.Progress, read.Value, read.Version);
    }
}
```

**Know when a save changed:** subscribe to `DataSdk.Changed`. It is raised once for each changed key, and you unsubscribe with `-=`.

```csharp
using RiseOn.Data;
using RiseOn.Data.Generated;

public sealed class Watcher  {
    public static void Watch() {
        DataSdk.Changed += change => {
            if (change.Key == DataKeys.Progress) { /* redraw */ }
        };
    }
}
```

**Start over:** `DataSdk.ResetAsync(DataKeys.Progress, read.Version)`.

**Wait until everything is on disk:** `DataSdk.FlushAsync()`. The pack does this itself when the app goes to the background.

**Test code that saves:** reference `RiseOn.Data.TestSupport` from your test assembly. The test gets an empty save of its own and the real one is not touched:

```csharp
using RiseOn.Data;
using RiseOn.Data.Generated;
using RiseOn.Data.TestSupport;
using Cysharp.Threading.Tasks;

public sealed class SaveTest  {
    public static async UniTask LevelSurvivesRestartAsync() {
        await using var save = await TestSave.OpenAsync(DataKeys.Progress);
        await DataSdk.UpdateAsync(DataKeys.Progress, progress => progress.Level++);
        await save.ReopenAsync();   // reads the file again, like a restart
    }
}
```

**Rename a field or change its type:** raise **Schema** of the key and add a migration for the old number in the class's data contract. Old saves are converted on load. A save from a newer schema is never overwritten.

**Take over the saves of your old system:** once Data is open, read the old files in your own code, write the values with `DataSdk.UpdateAsync`, then rename the old files so they are read only once. For saves of `com.riseon.data` before version 5, see [existing-user adoption](Documentation~/ExistingUserAdoption.md).

## Settings

| Setting | Meaning |
|---|---|
| Keys | One entry for each saved object: name, class, schema, data contract |
| Bind to device | On: a save file copied to another device does not open. Cloud saves are not affected |
| Save size limit | Largest complete save in bytes, 1 MB by default. A save above it fails with `BudgetExceeded` and the last good save stays |

**Create settings** also makes the key that opens this game's saves. It is stored in the settings asset. Keep the asset in version control and never create it again for a released game: players would lose their progress.

## Result codes

| Code | Meaning | What to do |
|---|---|---|
| `Loaded`, `Success`, `CommittedLocal` | It worked | |
| `Recovered`, `Imported` | It worked, from the backup or your old system | |
| `NotReady` | Data is not open: the boot step failed or is not in the boot plan | Require `DataSdk.Boot`; see its result |
| `StaleLocal` | Something else saved this key first | Load again, or use `UpdateAsync` |
| `InvalidModel` | The object cannot be saved | Read `Error.Message` |
| `BudgetExceeded` | The save is above the size limit | Save less or raise the limit |
| `WriteFailed`, `ReadFailed` | The device refused, for example a full disk | Tell the player; the last good save stays |
| `UnsupportedSchema`, `UpgradeRequired` | A newer version of the game wrote this save | Ask the player to update |
| `MigrationFailed`, `Corrupt`, `RecoveryRequired` | The save cannot be read. It is left in place | Read `Error.Message` and `Error.Exception`, fix the migration |
| `Canceled` | Data was retired or closed while a conversion ran | Call it again before boot |

## Command line

Everything on the settings page is also a RiseOn action: `data.settings.create`, `data.keys.add`, `data.keys.update`, `data.keys.remove`, `data.keys.move`, `data.security.configure`, `data.catalog.preview`, `data.catalog.apply`. See the [Core README](https://github.com/riseongamestudio/Core#readme) for running actions without opening the Editor window.

## FAQ

**One key or many?** Data that must change together belongs in one object. Keys are saved together in one file, so a few keys are fine.

**When should I save?** When the player would be upset to lose it. There is no autosave timer.

**Can I edit a save in the Editor?** Yes, with `com.riseon.debug` installed.

## Components

| Component | Job | Detail |
|---|---|---|
| `DataSdk` | Load, update, reset and import; the `Changed` event | [Common tasks](#common-tasks) |
| `DataKeys` (generated) | One typed key for each object of the settings page | [Quick start](#quick-start) |
| `DataSdk.Boot` | The boot step that opens the save | [Quick start](#quick-start) |
| `DataCode` | What a call answered | [Result codes](#result-codes) |
| Settings page | Keys, size limit, device binding, generated code | [Settings](#settings) |

## Change log

See [CHANGELOG.md](CHANGELOG.md).

## License

[MIT](LICENSE.md)