from pathlib import Path
import argparse, sys

def main():
    parser=argparse.ArgumentParser(description='Prepare and run Data.Cloud acceptance in an isolated Unity project.')
    parser.add_argument('--project',type=Path,required=True)
    parser.add_argument('--unity',type=Path,required=True)
    parser.add_argument('--stage',choices=['prepare','setup','fixture','edit','play','compile','capture'],required=True)
    parser.add_argument('--tooling', type=Path, required=True)
    args=parser.parse_args();project=args.project.resolve();root=Path(__file__).resolve().parent
    sys.path.insert(0, str(args.tooling.resolve() / 'tools'))
    from riseon.unity_process import run_unity
    if args.stage=='prepare':
        if not (project/'Packages/manifest.json').exists():raise RuntimeError('Create an isolated project with Data.Cloud, its dependencies, Odin, and package testables first.')
        fixture=(root/'cloud-acceptance~/CloudFixture.cs').read_text(encoding='utf-8-sig')
        parts=fixture.split('public class CloudFixtureView',1)
        files={'Assets/CloudFixture.cs':parts[0],'Assets/CloudFixtureView.cs':parts[0].split('[assembly:',1)[0]+'public class CloudFixtureView'+parts[1],
            'Assets/Editor/CloudTestMarker.cs':(root/'cloud-acceptance~/CloudTestMarker.cs').read_text(encoding='utf-8-sig'),
            'Assets/Editor/CloudCapture.cs':(root/'cloud-acceptance~/CloudCapture.cs').read_text(encoding='utf-8-sig')}
        for relative,text in files.items():
            path=project/relative
            if path.exists():raise RuntimeError('Refusing to overwrite '+str(path))
            path.parent.mkdir(parents=True,exist_ok=True);path.write_bytes(b'\xef\xbb\xbf'+text.replace('\r\n','\n').rstrip('\n').replace('\n','\r\n').encode('utf-8'))
        print('Prepared fixture scripts. Run setup, then fixture, then edit/play/compile.');return
    output=project.parent;stage=args.stage
    command=[str(args.unity),'-batchmode','-job-worker-count','2','-projectPath',str(project),'-buildTarget','Android','-logFile',str(output/('cloud-'+stage+'.log'))]
    command+=['-force-d3d11' if stage=='capture' else '-nographics']
    if stage in ('edit','play'):
        command+=['-runTests','-testPlatform','EditMode' if stage=='edit' else 'PlayMode','-assemblyNames','RiseOn.Data.Cloud.Tests' if stage=='edit' else 'RiseOn.Data.Cloud.PlayTests','-testResults',str(output/('cloud-'+stage+'.xml'))]
    else:
        method={'setup':'RiseOn.Data.Cloud.Tests.CloudEvidence.Setup','fixture':'CloudCapture.Setup','compile':'RiseOn.Data.Cloud.Tests.CloudEvidence.Compile','capture':'CloudCapture.Run'}[stage]
        command+=['-executeMethod',method]
        if stage!='capture':command+=['-quit']
    # Capture creates only an offscreen window; all execution remains Unity batchmode.
    flags=command[1:]
    index=flags.index('-logFile');log=Path(flags[index+1]);del flags[index:index+2]
    sys.exit(run_unity(args.unity,flags,log,600,cwd=project))

if __name__=='__main__':
    try:main()
    except Exception as error:print(str(error),file=sys.stderr);sys.exit(1)
