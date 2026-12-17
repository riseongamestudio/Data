# CI and tooling history

For repository maintainers; package history is kept in each package directory.

## [Unreleased]

### Fixed

- The generator parity workflow checks out the pinned Utils tooling revision and passes its path to the entry point and child processes, so DLL parity and generator tests run from a clean Data checkout. Release developers must push the pinned Utils commit before pushing the Data workflow.
