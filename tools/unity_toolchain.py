"""Resolve the managed compiler shipped with the supported Unity Editor."""

from pathlib import Path


DEFAULT_UNITY_DATA = Path(
    "C:/Program Files/Unity/Hub/Editor/6000.7.0f1/Editor/Data"
)


def resolve_unity_toolchain(unity_data: Path) -> tuple[Path, Path]:
    """Return Unity 6000.7's dotnet host and Roslyn compiler.

    Unity 6000.7 moved both tools under ``Data/DotNetSdk``. Do not fall back
    to pre-6000.7 layouts: those paths can silently select a different
    compiler and invalidate the pinned generator output.
    """

    sdk = Path(unity_data) / "DotNetSdk"
    runtime = sdk / "dotnet.exe"
    compilers = sorted(
        sdk.glob("sdk/*/Roslyn/bincore/csc.dll"),
        key=lambda path: tuple(int(part) for part in path.parents[2].name.split(".")),
    )
    if not runtime.is_file():
        raise FileNotFoundError(f"Unity DotNetSdk runtime not found: {runtime}")
    if not compilers:
        raise FileNotFoundError(
            f"Unity DotNetSdk Roslyn compiler not found under: {sdk / 'sdk'}"
        )
    return runtime, compilers[-1]
