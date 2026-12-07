from pathlib import Path
import argparse, subprocess, sys

# Share process supervision with the Utils maintenance tools, including under Python -I.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from process_support import run_process

def main():
    parser=argparse.ArgumentParser(description='Prepare and run Data.Cloud acceptance in an isolated Unity project.')
    parser.add_argument('--project',type=Path,required=True)
    parser.add_argument('--unity',type=Path,required=True)
    parser.add_argument('--stage',choices=['prepare','setup','fixture','edit','play','compile','capture'],required=True)
    args=parser.parse_args();project=args.project.resolve();root=Path(__file__).resolve().parent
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
    command=[str(args.unity),'-batchmode','-projectPath',str(project),'-buildTarget','Android','-logFile',str(output/('cloud-'+stage+'.log'))]
    if stage!='capture':command+=['-nographics']
    if stage in ('edit','play'):
        command+=['-runTests','-testPlatform','EditMode' if stage=='edit' else 'PlayMode','-assemblyNames','RiseOn.Data.Cloud.Tests' if stage=='edit' else 'RiseOn.Data.Cloud.PlayTests','-testResults',str(output/('cloud-'+stage+'.xml'))]
    else:
        method={'setup':'RiseOn.Data.Cloud.Tests.CloudEvidence.Setup','fixture':'CloudCapture.Setup','compile':'RiseOn.Data.Cloud.Tests.CloudEvidence.Compile','capture':'CloudCapture.Run'}[stage]
        command+=['-executeMethod',method]
        if stage!='capture':command+=['-quit']
    # Capture creates only an offscreen window; all execution remains Unity batchmode.
    result=run_process(command, progress_paths=[output/('cloud-'+stage+'.log')]);sys.exit(result.returncode)

if __name__=='__main__':
    try:main()
    except Exception as error:print(str(error),file=sys.stderr);sys.exit(1)
