"""Rebuild the reviewed analyzer with immutable compiler inputs and run its tests."""
import argparse
import hashlib
import io
from pathlib import Path
import subprocess
import sys
import urllib.request
import zipfile

PACKAGES = [
    ('microsoft.net.compilers.toolset', '4.3.1', 'ccbb7f75ba7271f5fad020e8b1b4eeffe5c56da5dd3a17797c2943aacf29ef78'),
    ('netstandard.library', '2.0.3', '3eb87644f79bcffb3c0331dbdac3c7837265f2cdf58a7bfd93e431776f77c9ba'),
    ('microsoft.codeanalysis.common', '4.3.1', '2295d7f84867f0fd6446001ae05c2bbf0dadb793812090a9a4dbdd323b37f965'),
    ('microsoft.codeanalysis.csharp', '4.3.1', 'cf2daf86b504f2b9974814b4b4b1219f250f57d76112e32c5c34a8308503fc55'),
    ('system.collections.immutable', '6.0.0', '0ca11ba45a9708811faa9f69ddecea69d9f96ff4b5613937dbf1102beb4449cb'),
]

# Share process supervision with the Utils maintenance tools, including under Python -I.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from process_support import run_process

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--workdir', type=Path, required=True)
    parser.add_argument('--dotnet', required=True)
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    work = args.workdir.resolve()
    work.mkdir(parents=True, exist_ok=True)
    nuget = work/'packages'
    for name, version, digest in PACKAGES:
        url = f'https://api.nuget.org/v3-flatcontainer/{name}/{version}/{name}.{version}.nupkg'
        with urllib.request.urlopen(url) as response:
            data = response.read(64 * 1024 * 1024 + 1)
        if len(data) > 64 * 1024 * 1024 or hashlib.sha256(data).hexdigest() != digest:
            raise ValueError('NuGet package digest differs: ' + name)
        destination = nuget/name/version
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            for member in archive.infolist():
                target = (destination/member.filename).resolve()
                if not target.is_relative_to(destination.resolve()):
                    raise ValueError('NuGet path escapes package: ' + member.filename)
            archive.extractall(destination)
    compiler = nuget/'microsoft.net.compilers.toolset/4.3.1/tasks/net6.0/bincore/csc.dll'
    options = ['--dotnet', args.dotnet, '--compiler', str(compiler), '--nuget-root', str(nuget)]
    output = work/'RiseOn.Data.Generator.dll'
    run_process([sys.executable, str(root/'tools/build_generator.py'), *options, '--output', str(output)], check=True)
    tracked = root/'Core/Runtime/Analyzer/RiseOn.Data.Generator.dll'
    if output.read_bytes() != tracked.read_bytes():
        raise ValueError('Tracked generator DLL differs from its pinned source build.')
    print('PASS generator parity: ' + hashlib.sha256(output.read_bytes()).hexdigest(), flush=True)
    run_process([sys.executable, str(root/'tools/test_generator.py'), *options, '--workdir', str(work/'tests')], check=True)

if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
