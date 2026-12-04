from pathlib import Path
import argparse
import subprocess
import shutil
import json
import sys

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--workdir', required=True)
    parser.add_argument('--unity-data', default='C:/Program Files/Unity/Hub/Editor/6000.3.19f1/Editor/Data')
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    work, unity, nuget = Path(args.workdir), Path(args.unity_data), Path.home()/'.nuget/packages'
    work.mkdir(parents=True, exist_ok=True)
    refs = nuget/'netstandard.library/2.0.3/build/netstandard2.0/ref'
    dependencies = [nuget/'microsoft.codeanalysis.common/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.dll', nuget/'microsoft.codeanalysis.csharp/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.CSharp.dll', nuget/'system.collections.immutable/6.0.0/lib/netstandard2.0/System.Collections.Immutable.dll', root/'Core/Runtime/Analyzer/RiseOn.Data.Generator.dll']
    for path in dependencies: shutil.copyfile(path, work/path.name)
    executable = work/'GeneratorTests.dll'
    arguments = ['-nologo','-nostdlib','-target:exe','-langversion:9.0','-out:'+str(executable),str(root/'Core/Generator~/Tests/Program.cs')]
    arguments += ['-r:'+str(path) for path in list(refs.glob('*.dll'))+dependencies]
    runtime = unity/'NetCoreRuntime/dotnet.exe'
    subprocess.run([str(runtime),'exec',str(unity/'DotNetSdkRoslyn/csc.dll'),*arguments],check=True,timeout=60)
    (work/'GeneratorTests.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net6.0','framework':{'name':'Microsoft.NETCore.App','version':'6.0.21'}}}))
    subprocess.run([str(runtime),str(executable),str(refs)],check=True,timeout=60)

if __name__ == '__main__':
    try: main()
    except Exception as error:
        print(str(error),file=sys.stderr)
        sys.exit(1)
