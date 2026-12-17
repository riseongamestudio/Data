# Local store

For writer maintainers: only successful promotion will replace the committed cache and broadcast the event payload. Temp/backup is located in the same filesystem as primary. Backup only accepts primary that has passed envelope/decode/validate; recovery keeps the backup until the primary is successfully repaired. Do not delete primary and then move to simulate replace.

For consumer writers: payload version and metadata version are opaque tokens. Metadata-only envelope can still represent Missing. Store requires Unity main thread/SynchronizationContext; Only IO runs the worker, codec/importer/validation and callback runs the main thread. A store has a separate writer for each slot; Do not open two stores in the same folder. Guard compares bytes before writing to detect some external changes, not altering writer ownership.

For test writers: StoreFiles.Fault is the internal injection point for the read/write/verify/backup/promote/repair/marker phase. Test creates its own fixture folder and keeps evidence under Library. Power loss, directory fsync and operating system crashes need to be checked separately on the target.
