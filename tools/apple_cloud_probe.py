"""Run the native Apple bridge lifecycle/error probe on an isolated simulator."""
from pathlib import Path
import argparse, inspect, json, plistlib, shlex, subprocess, sys, time


# Share process supervision with the Utils maintenance tools, including under Python -I.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from process_support import run_process

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--host',required=True)
    parser.add_argument('--key',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--remote',required=True)
    parser.add_argument('--runtime',required=True)
    args=parser.parse_args(); output=args.output.resolve(); output.mkdir(parents=True,exist_ok=True)
    if not args.remote.startswith('/Volumes/SSD/BuildCache/impl1204/datacloud/') or '..' in args.remote.split('/'):
        raise ValueError('The remote probe must stay under its authorized Data.Cloud workspace.')
    remote=args.remote.rstrip('/'); q=shlex.quote
    def ssh(command):
        supervisor = 'import os, subprocess, sys\nfrom pathlib import Path\n' + inspect.getsource(run_process)
        supervisor += "\nr = run_process(['/bin/zsh', '-lc', " + repr('source /Volumes/SSD/BuildCache/env.sh && '+command) + "])\nsys.exit(r.returncode)\n"
        remote_command = 'python3 -c ' + q(supervisor)
        result=run_process(['ssh','-o','BatchMode=yes','-o','ConnectTimeout=15','-o','ServerAliveInterval=15','-o','ServerAliveCountMax=3','-i',str(args.key),args.host,remote_command],capture_output=True,text=True,encoding='utf-8',errors='replace')
        with (output/'ssh.log').open('a',encoding='utf-8') as log: log.write(command+'\n'+result.stdout+result.stderr+'\n')
        if result.returncode: raise RuntimeError(result.stdout+result.stderr)
        return result.stdout.strip()
    def copy(source,destination):
        run_process(['scp','-v','-i',str(args.key),str(source),destination],check=True)
    root=Path(__file__).resolve().parents[1]
    info={'CFBundleExecutable':'CloudProbe','CFBundleIdentifier':'com.riseon.datacloud.lifecycleprobe','CFBundleName':'Cloud lifecycle probe','CFBundlePackageType':'APPL','CFBundleVersion':'1','CFBundleShortVersionString':'1.0','LSRequiresIPhoneOS':True,'UILaunchScreen':{},'UIDeviceFamily':[1,2]}
    (output/'Info.plist').write_bytes(plistlib.dumps(info))
    ssh('mkdir -p '+q(remote+'/CloudProbe.app')+' '+q(remote+'/evidence'))
    copy(root/'Cloud/Runtime/Platforms/iOS/RiseOnDataCloud.mm',args.host+':'+remote+'/RiseOnDataCloud.mm')
    copy(root/'tools/cloud-acceptance~/AppleLifecycleProbe.mm',args.host+':'+remote+'/Probe.mm')
    copy(output/'Info.plist',args.host+':'+remote+'/CloudProbe.app/Info.plist')
    build='cd '+q(remote)+' && SDK=$(xcrun --sdk iphonesimulator --show-sdk-path) && xcrun clang++ -arch arm64 -isysroot "$SDK" -mios-simulator-version-min=15.0 -fobjc-arc -framework UIKit -framework Foundation -framework GameKit Probe.mm -o CloudProbe.app/CloudProbe > evidence/simulator-compile.log 2>&1 && codesign --force --sign - CloudProbe.app >> evidence/simulator-compile.log 2>&1 && SDK=$(xcrun --sdk iphoneos --show-sdk-path) && xcrun clang++ -arch arm64 -isysroot "$SDK" -miphoneos-version-min=15.0 -fobjc-arc -fsyntax-only RiseOnDataCloud.mm > evidence/device-compile.log 2>&1'
    simulator=None
    try:
        ssh(build)
        simulator=ssh('xcrun simctl create impl-datacloud-revision1 com.apple.CoreSimulator.SimDeviceType.iPhone-17-Pro '+q(args.runtime))
        (output/'simulator.json').write_text(json.dumps({'uuid':simulator,'remote':remote},indent=2),encoding='utf-8')
        ssh('xcrun simctl boot '+q(simulator)); ssh('xcrun simctl bootstatus '+q(simulator)+' -b')
        ssh('xcrun simctl install '+q(simulator)+' '+q(remote+'/CloudProbe.app'))
        ssh('xcrun simctl launch '+q(simulator)+' '+info['CFBundleIdentifier'])
        container=ssh('xcrun simctl get_app_container '+q(simulator)+' '+info['CFBundleIdentifier']+' data')
        deadline=time.monotonic()+45
        while time.monotonic()<deadline:
            status=ssh('test -f '+q(container+'/Documents/native-wire.json')+' && echo ready || true')
            if status=='ready':break
            time.sleep(1)
        else:raise TimeoutError('The native probe did not produce its result.')
        ssh('cp '+q(container+'/Documents/native-wire.json')+' '+q(remote+'/evidence/native-wire.json'))
    finally:
        if simulator:
            ssh('xcrun simctl shutdown '+q(simulator)); ssh('xcrun simctl delete '+q(simulator))
        run_process(['scp','-v','-r','-i',str(args.key),args.host+':'+remote+'/evidence',str(output)],check=True)
        # Delete only this run's named inputs/app; preserve evidence on both hosts.
        cleanup='from pathlib import Path; import shutil; p=Path('+repr(remote)+'); assert str(p).startswith("/Volumes/SSD/BuildCache/impl1204/datacloud/"); shutil.rmtree(p/"CloudProbe.app") if (p/"CloudProbe.app").exists() else None; [(p/n).unlink(missing_ok=True) for n in ("RiseOnDataCloud.mm","Probe.mm")]'
        ssh('python3 -c '+q(cleanup))
    report=json.loads((output/'evidence/native-wire.json').read_text(encoding='utf-8'))
    failed=[item for item in report['checks'] if not item['pass']]
    if failed or report.get('exception'):raise RuntimeError(json.dumps(report))
    print(json.dumps({'checks':len(report['checks']),'networkCases':report['networkCount'],'allPassed':True,'output':str(output)}))

if __name__=='__main__':
    try:main()
    except Exception as error:print(str(error),file=sys.stderr);sys.exit(1)
