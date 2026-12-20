from pathlib import Path
import argparse, json, shutil, sys

# Share process supervision with the Core maintenance tools, including under Python -I.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from process_support import run_process
from unity_toolchain import DEFAULT_UNITY_DATA, resolve_unity_toolchain

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--workdir',type=Path,required=True)
    parser.add_argument('--dotnet',type=Path)
    parser.add_argument('--compiler',type=Path)
    parser.add_argument('--unity-data',type=Path,default=DEFAULT_UNITY_DATA)
    parser.add_argument('--check',action='store_true')
    args=parser.parse_args(); root=Path(__file__).resolve().parent.parent/'Cloud'; work=args.workdir; work.mkdir(parents=True,exist_ok=True)
    default_dotnet, default_compiler = resolve_unity_toolchain(args.unity_data)
    nuget=Path.home()/'.nuget/packages'; refs=list((nuget/'netstandard.library/2.0.3/build/netstandard2.0/ref').glob('*.dll'))
    dependencies=[nuget/'microsoft.codeanalysis.common/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.dll',nuget/'microsoft.codeanalysis.csharp/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.CSharp.dll',nuget/'system.collections.immutable/6.0.0/lib/netstandard2.0/System.Collections.Immutable.dll']
    if not refs:raise RuntimeError('Restore netstandard.library 2.0.3 first.')
    runtime=args.dotnet or default_dotnet; compiler=args.compiler or default_compiler; dll=work/'RiseOn.Data.Cloud.Generator.dll'; output=root/'Analyzer'/dll.name
    common=['-nologo','-nostdlib','-langversion:9.0','-deterministic+','-optimize+','-debug-','-pathmap:'+str(root)+'=/_/Data.Cloud']
    run_process([str(runtime),'exec',str(compiler),*common,'-target:library','-out:'+str(dll),*['-r:'+str(p) for p in refs+dependencies],str(root/'Generator~/CloudAnalyzer.cs')],check=True)
    if args.check:
        if not output.exists() or output.read_bytes()!=dll.read_bytes():raise RuntimeError('Committed analyzer differs from source.')
    else:output.parent.mkdir(exist_ok=True);shutil.copyfile(dll,output)
    for dependency in dependencies:shutil.copyfile(dependency,work/dependency.name)
    program=work/'AnalyzerChecks.dll'
    run_process([str(runtime),'exec',str(compiler),*common,'-target:exe','-out:'+str(program),*['-r:'+str(p) for p in refs+dependencies+[dll]],str(root/'Generator~/Tests/Program.cs')],check=True)
    program.with_suffix('.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net6.0','framework':{'name':'Microsoft.NETCore.App','version':'6.0.21'}}}))
    # The Unity 6000.7 host carries .NET 10; execute the net6.0 contract on
    # that installed runtime without changing the contract target framework.
    run_process([str(runtime),'--roll-forward','Major',str(program)],check=True)

if __name__=='__main__':
    try:main()
    except Exception as error:print(str(error),file=sys.stderr);sys.exit(1)
