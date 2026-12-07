from pathlib import Path
import argparse
import subprocess
import sys

# Share process supervision with the Utils maintenance tools, including under Python -I.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from process_support import run_process

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--unity-data', default='C:/Program Files/Unity/Hub/Editor/6000.3.19f1/Editor/Data')
    parser.add_argument('--nuget-root', default=str(Path.home()/'.nuget/packages'))
    parser.add_argument('--dotnet', type=Path)
    parser.add_argument('--compiler', type=Path)
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    unity, nuget = Path(args.unity_data), Path(args.nuget_root)
    output = args.output or root/'Core/Runtime/Analyzer/RiseOn.Data.Generator.dll'
    output.parent.mkdir(parents=True, exist_ok=True)
    references = list((nuget/'netstandard.library/2.0.3/build/netstandard2.0/ref').glob('*.dll'))
    if not references:
        raise RuntimeError('Restore netstandard.library 2.0.3 before building.')
    references += [nuget/'microsoft.codeanalysis.common/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.dll', nuget/'microsoft.codeanalysis.csharp/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.CSharp.dll', nuget/'system.collections.immutable/6.0.0/lib/netstandard2.0/System.Collections.Immutable.dll']
    for reference in references:
        if not reference.is_file(): raise FileNotFoundError(reference)
    arguments = ['-nologo', '-nostdlib', '-target:library', '-langversion:9.0', '-deterministic+', '-optimize+', '-debug-', '-out:'+str(output), '-pathmap:'+str(root)+'=/_/Data']
    arguments += ['-r:'+str(reference) for reference in references]
    arguments += [str(root/'Core/Generator~/DataGenerator.cs')]
    run_process([str(args.dotnet or unity/'NetCoreRuntime/dotnet.exe'), 'exec', str(args.compiler or unity/'DotNetSdkRoslyn/csc.dll'), *arguments], check=True)
    print(output)

if __name__ == '__main__':
    try: main()
    except Exception as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
