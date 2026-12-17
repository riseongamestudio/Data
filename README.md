# Data

For integrators: [Core](Core/README.md) contains `com.riseon.data`, the local snapshot store; [Cloud](Cloud/README.md) contains `com.riseon.data.cloud`, which synchronizes platform Saved Games through Auth. Games that need local storage install Core independently.

Maintainers running scripts in `tools/` must check out Utils 6 beside Data (`../Utils/tools/process_progress.py`), or set `RISEON_UTILS_TOOLS` to the `tools` directory of the matching Utils checkout for the command environment. The scripts share the Utils supervisor: they continue while CPU/output/log files progress, report a hang after 300 seconds without activity, and Ctrl+C stops and reclaims the process tree. This is an inactivity interval, not a compiler or generator deadline.

The Apple probe sends the same supervisor to the host to measure work on that host; SSH still uses OpenSSH's dead-connection detection policy. Do not change account environment variables or PATH to run these scripts.

CI maintainers use the `Generator source parity` workflow: the job checks out `riseongamestudio/Utils` at commit `3070f8bab312090f45632fb0fdf00380252ef610` into `.ci-utils` and passes `RISEON_UTILS_TOOLS` to the entry point and child compiler/test processes. The job does not need a Utils checkout beside Data. Release developers must push the pinned Utils commit before pushing the Data workflow; after merging or changing the pin, recheck DLL parity and generator tests with that exact commit.

CI and tooling history is in the root [CHANGELOG](CHANGELOG.md); each package keeps its own history in its directory.

Maintainers use the [Debug matrix](tools/README.md) to check the module with Debug present or absent, the wrong major, and without Odin in a separate project.
