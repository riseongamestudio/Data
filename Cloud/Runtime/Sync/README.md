# Synchronization and checkpoints

The maintainer uses CloudManager as the sole owner of the state cloud by key. DataSdk is the only way to read snapshots, codecs, imports, and metadata; Do not access files or internal Data.

The maintainer keeps Defer suppression in the original whole-set session. Explicit SyncAsync can retry using fresh observations; ticks, reconnect and pause only observe/flush locally. Do not clear suppression on entering a retry, making a choice, SDK acceptance or any failure: clear only on Ready after successful reconciliation. Keep pending before dispatch and only receipt at the correct checkpoint. Old callbacks must go through generation/context guard; The result that the remote is received by the SDK does not mean that another device has received it. Import only in safe Sync; Background upload only preflight and write when reconciled.

The maintainer persists owner/iCloud as soon as the empty slot is successfully reconciled, before the first save can occur. Binding is in metadata Data via restart; Slots with payload do not automatically adopt other identities. Invalidation destroys the token of the waiting view and keeps the dispatched write result in UnknownOutcome.
