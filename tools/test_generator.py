from pathlib import Path
import argparse
import shutil
import json
import sys

# Share process supervision with the Core maintenance tools, including under Python -I.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from process_support import run_process
from unity_toolchain import DEFAULT_UNITY_DATA, resolve_unity_toolchain

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--workdir', required=True)
    parser.add_argument('--unity-data', type=Path, default=DEFAULT_UNITY_DATA)
    parser.add_argument('--nuget-root', type=Path, default=Path.home()/'.nuget/packages')
    parser.add_argument('--dotnet', type=Path)
    parser.add_argument('--compiler', type=Path)
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    work, unity, nuget = Path(args.workdir), Path(args.unity_data), args.nuget_root
    default_dotnet = default_compiler = None
    if args.dotnet is None or args.compiler is None:
        default_dotnet, default_compiler = resolve_unity_toolchain(unity)
    work.mkdir(parents=True, exist_ok=True)
    refs = nuget/'netstandard.library/2.0.3/build/netstandard2.0/ref'
    dependencies = [nuget/'microsoft.codeanalysis.common/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.dll', nuget/'microsoft.codeanalysis.csharp/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.CSharp.dll', nuget/'system.collections.immutable/6.0.0/lib/netstandard2.0/System.Collections.Immutable.dll', root/'Core/Runtime/Analyzer/RiseOn.Data.Generator.dll']
    for path in dependencies: shutil.copyfile(path, work/path.name)
    executable = work/'GeneratorTests.dll'
    arguments = ['-nologo','-nostdlib','-target:exe','-langversion:9.0','-out:'+str(executable),str(root/'Core/Generator~/Tests/Program.cs')]
    arguments += ['-r:'+str(path) for path in list(refs.glob('*.dll'))+dependencies]
    runtime = args.dotnet or default_dotnet
    run_process([str(runtime),'exec',str(args.compiler or default_compiler),*arguments],check=True)
    (work/'GeneratorTests.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net6.0','framework':{'name':'Microsoft.NETCore.App','version':'6.0.21'}}}))
    # Unity 6000.7 ships the compiler host with .NET 10, while the generated
    # contract executable targets net6.0. Keep the target unchanged and let
    # the Unity host roll forward to its installed major runtime.
    run_process([str(runtime),'--roll-forward','Major',str(executable),str(refs)],check=True)

if __name__ == '__main__':
    try: main()
    except Exception as error:
        print(str(error),file=sys.stderr)
        sys.exit(1)
