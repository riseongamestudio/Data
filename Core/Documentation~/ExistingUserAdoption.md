# Existing per-key user adoption

The previous Data store uses `persistentDataPath/RiseOn/Data/<guid>.data` and
`.data.bak` (Editor: `Library/RiseOn/DataSimulation/Store`). The whole SaveSet
uses authenticated `save-set.data` in the current platform storage directory,
which can differ on Android/iOS. The registered platform profile supplies both
directories and the current provisioned security configuration.

## Explicit full-roster conversion

`await DataSdk.AdoptPerKeyAsync(IReadOnlyCollection<Guid> expectedKeys,
CancellationToken cancellation = default)` converts the retained Data RODA v1
per-key format. Call it on Unity's owning context after all generated Data
registrations and profile setup, before starting Data boot, or after a failed
Data boot has fully returned `UpgradeRequired`. It never releases a usable store;
after `Imported`, run the normal Data boot flow. The call is exclusive with boot,
load/save, retirement and another adoption. Stop every other process/writer that
can access either directory before calling it.

The application's reviewed migration must list **every GUID in the complete
generated current roster**, including package-owned keys such as Achievement.
The API compares that explicit list to the generated roster. It reads current
and previous store roots and refuses unknown/removed keys, duplicate stores for
one key, absent keys, directories at file paths, import/rejection markers and
unfinished per-key temp files. It does not infer that a key without files is new:
missing history requires an owner-reviewed migration policy, not silent defaults.
Only an explicit old empty envelope can take that key's validated default.

For each key the converter reads the primary and backup without opening the old
`DataStore` writer. A framing/checksum-corrupt primary may fall back to a valid
backup. Unsupported envelope/schema versions, game contract failures and failed
schema migration stop the operation; a model rejection does not authorize
silently selecting older progress. Existing valid primary remains authoritative
over an older supported backup. The retained RODA decoder is byte-compatible
with Data 3.0.1. Its checksums detect accidental corruption; historical files
were not authenticated. Adoption does not retroactively prove their origin.

Every model passes its current generated `DataKey` schema migration and contract
validation on the owning context, then a detached current-schema capture and
decode check. Opaque per-key metadata retains its bytes and metadata version in
the authenticated local receipt book. Historical local version/checkpoint tokens
are not reusable SaveSet concurrency tokens: conversion starts a new whole-set
identity/revision. Per-key Cloud bookkeeping is retained only as opaque local
metadata; it does not authorize any remote acknowledgement, upload or account
selection. Data.Cloud policy is unchanged.

The converter uses the **registered current local security profile**. There is no
portable fallback, root material generator, guard bypass or game legacy importer.
`IDataLegacyImporter<T>` remains for unrelated game-owned formats and is not used.

## Durability and restart

All original artifact names and bytes are retained. The converter snapshots every
per-key artifact and rechecks source bytes/names before publication. It seals the
complete set using the current profile, flushes a unique temporary file to disk,
reads it back byte-for-byte and authenticates it. It publishes and verifies the
backup **first**, then writes/flushes/verifies and publishes the primary, and
reads back/authenticates both final images before returning `Imported`. Existing
whole-set primary/backup files are never overwritten by adoption, even if corrupt.

Before the first durable backup cancellation aborts publication. After it exists,
the publication fence finishes independently of cancellation. On a write/IO
failure the API returns non-success; originals remain and an already-published
authenticated backup can be recovered by normal Data boot. Do not delete it or
retry conversion over it. A later boot validates models and repairs the primary
through the existing SaveSet recovery path. No separate migration-complete marker
can authorize fresh defaults.

The normal `PerKeyAdoptionGuard` still returns `UpgradeRequired` whenever no usable
whole set remains and GUID-named old evidence exists, including empty markers or
unknown/removed keys. A usable whole set is authoritative over retained originals;
normal boots never reimport them. Deleted evidence is indistinguishable from a
new installation. IO/access failures never authorize defaults.

Source rechecks are not an interprocess lock/CAS. The owner must stop other writers.
The existing filesystem's flush/atomic move guarantees still apply; directory
fsync or native hardware power-loss guarantees are not added. Managed tests cover
full-roster conversion, contracts/schema migration, metadata, original retention,
faults/cancellation and backup recovery. Native path/profile/IL2CPP acceptance and
real consumer upgrade remain required before shipping an adoption flow.
