# RiseOn Data Core

## Contents

- Requirements
- Installation
- Overview
- Quick start
- Components
- Change log
- License

## Requirements

Unity 6000.7.0f1, Odin Inspector 4.1, Bootstrap 6.0.2, Core 8.0.0, Serialization 5.0.0 and Newtonsoft JSON 3.2.2.

## Installation

Configure the RiseOn registry and install `com.riseon.data` 5.0.5. Local development may use `file:../Data/Core`.

<!-- riseon:self-install -->
```json
{"dependencies":{"com.riseon.data":"5.0.5"}}
```
<!-- /riseon:self-install -->

Git: `https://github.com/riseongamestudio/Data.git?path=/Core`; local: `file:../Data/Core`.

## Overview

Data stores typed snapshots, validates schemas and recovers a primary file from its backup. User data migration is provided by the Data API.

## Quick start

Use `DataSdk.Load`, `SaveAsync`, `FlushAsync`, `ObserveChanges`, `ImportAsync` and `ResetAsync` on the Unity main thread.

## Components

The package contains catalog authoring, a transactional writer, validation and recovery.

## Change log

Read `CHANGELOG.md`.

## License

See `LICENSE.md`.
