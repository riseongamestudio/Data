# RiseOn Data Cloud

## Contents

- Requirements
- Installation
- Overview
- Quick start
- Components
- Change log
- License

## Requirements

Unity 6000.7.0f1, Odin Inspector 4.1, Data 5.0.5, Auth 5.0.5, Bootstrap 6.0.2, Core 8.0.0 and Google Play Games 2.3.0 from OpenUPM.

## Installation

Install `com.riseon.data.cloud` 5.0.5 from the RiseOn registry.

<!-- riseon:self-install -->
```json
{"dependencies":{"com.riseon.data.cloud":"5.0.5"}}
```
<!-- /riseon:self-install -->

Git: `https://github.com/riseongamestudio/Data.git?path=/Cloud`; local: `file:../Data/Cloud`.

## Overview

Cloud reconciles complete Data snapshots with platform saved games. A deferred choice keeps the local preview until the player chooses during a later manual sync.

## Quick start

Use the Cloud SDK after Data and Auth boot. Handle preview, use-cloud and conflict results explicitly.

## Components

The package contains platform bridges, sync policy, preview state and conflict handling.

## Change log

Read `CHANGELOG.md`.

## License

See `LICENSE.md`.
