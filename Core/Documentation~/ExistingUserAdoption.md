# Existing per-key user adoption

The whole SaveSet implementation is a storage-format and storage-location change.
The previous local implementation stores `persistentDataPath/RiseOn/Data/<guid>.data`
and `.bak`; the Editor fixture uses `Library/RiseOn/DataSimulation/Store`.
SaveSet uses an authenticated `save-set.data` in the resolved platform directory.
Android internal/no-backup storage and iOS Application Support may differ from the
previous persistentDataPath directory, regardless of device-binding mode.

The reviewed inputs provide no supported per-key-to-whole-set conversion policy.
The old `IDataLegacyImporter<T>` handles game-owned legacy models, not this full-set
adoption, and whole-set generation rejects those importers. Existing adopters must
retain the legacy version until an owner-approved converter provides a complete
roster, authenticated output, readback and durable closure with originals retained.
This guard supplies detection only. It never converts, deletes, moves or rewrites
old per-key files, and contains no reset/ignore/migration-completed bypass.

When no usable whole-set primary or backup remains (including authenticated
images rejected as corrupt models), Data scans both the new directory and the
previous per-key store. Any GUID-named `.data`, `.data.bak`, `.data.tmp`,
`.data.bak.tmp`, `.data.imported`, `.data.imported.tmp`, `.data.rejected-<guid>` or
`.data.bak.rejected-<guid>` entry produces non-success `UpgradeRequired` before
defaults or a recovery image can be committed. Unknown/removed keys, zero-length
markers and corrupt old bytes still count. The evidence is not decoded. Discovery
access/IO errors fail closed. The check runs again before recovery promotion.

The public SDK does not release a store after this result; load/save remain
unavailable. The same file guard protects Core and optional boot recovery. No
Data.Cloud provider, remote-read classification or recovery policy is changed.

An already usable whole-set primary/backup remains authoritative; retained old
files do not force reimport or stop normal SaveSet load/repair/save. With no old
evidence, the candidate's existing new-user and lost-whole-set defaults policy
remains in force. Direct custom composition scans its own directory automatically;
if it moves storage, it must supply the previous store via the optional
`RegisterSaveSet` callback or `SaveSetFile` argument. Generated platform composition
does so through `DataStorageLocation.PreviousStoreDirectory`. `LegacyDirectory`
continues to mean the game importer root, not the old Data store.

Limits: deleted evidence is indistinguishable from a new installation. This is not
a migration-complete marker, a detector for arbitrary game Prefs/importer files,
or an interprocess lock/CAS. A different writer must be stopped by the owner during
adoption. Path mappings and crypto still require real native/IL2CPP acceptance.
