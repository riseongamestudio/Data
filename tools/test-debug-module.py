"""Compile and test Data with optional Debug modules in an isolated Unity project."""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--unity', type=Path, required=True)
    parser.add_argument('--odin-source', type=Path, required=True)
    parser.add_argument('--hiddendesk', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--package', choices=['Core', 'Cloud'], default='Core')
    parser.add_argument('--debug', choices=['with', 'without', 'unsupported'], default='without')
    parser.add_argument('--auth-without-debug-fixture', action='store_true', help='In the test copy only, exclude Auth Debug commands and its manifest dependency; not a production consumer check')
    parser.add_argument('--local-root', type=Path)
    parser.add_argument('--extra-source', type=Path, action='append', default=[])
    parser.add_argument('--graphics', action='store_true', help='Run all checking phases with D3D11 on HiddenDesk; use when headless Unity crashes during shutdown')
    parser.add_argument('--timeout', type=int, default=600)
    parser.add_argument('--phase', choices=['all', 'import', 'prepare-dependencies', 'fixture', 'fixture-finish', 'core-edit', 'fault', 'core-play', 'compile'], default='all')
    parser.add_argument('--resume', action='store_true')
    parser.add_argument('--no-odin', action='store_true', help='Verify the intended Requirements-only failure without installing Odin')
    parser.add_argument('--debug-tools', action='store_true', help='Compile the development player with DEBUG_TOOLS')
    parser.add_argument('--targets', default='Editor,Android,iOS', help='Comma-separated compile targets')
    args = parser.parse_args()
    sys.path.insert(0, str(args.hiddendesk.resolve().parents[1]))
    from riseon.unity_process import run_unity
    if args.timeout <= 0:
        raise ValueError('A positive timeout is required')
    targets = args.targets.split(',')
    if not targets or any(target not in ('Editor', 'Android', 'iOS') for target in targets):
        raise ValueError('Compile targets must be Editor, Android or iOS')
    root = Path(__file__).resolve().parents[1]
    project = args.output.resolve()
    if project.is_relative_to(root) or root.is_relative_to(project):
        raise ValueError('The test project must be outside the repository')
    if project.exists() and not args.resume:
        raise ValueError('Use a new output directory, or --resume for an owned test project')
    if args.resume and not (project / '.debug-module-matrix').is_file():
        raise ValueError('Resume requires an Debug matrix project marker')
    if args.resume and (project / '.debug-module-matrix').read_text('ascii') != args.package + ':' + args.debug:
        raise ValueError('Resume cannot change the package or Debug profile')
    reports = project.parent / (project.name + '-reports')
    reports.mkdir(parents=True, exist_ok=True)
    if not args.resume:
        code = run_unity(args.unity, ['-batchmode', '-nographics', '-createProject', str(project), '-quit'], reports / 'create.log', args.timeout)
        if code:
            raise RuntimeError('Unity could not create the isolated project; inspect create.log.process.json')
    (project / '.debug-module-matrix').write_text(args.package + ':' + args.debug, encoding='ascii')
    available = {}
    if args.local_root:
        for config in args.local_root.glob('*/riseon-pack.json'):
            for entry in json.loads(config.read_text('utf-8-sig'))['packages']:
                source = config.parent / entry['path']
                if (source / 'package.json').is_file():
                    available[entry['name']] = source
    sources = {'com.riseon.data': root / 'Core'}
    if args.package == 'Cloud':
        sources['com.riseon.data.cloud'] = root / 'Cloud'
    for source in args.extra_source:
        sources[json.loads((source / 'package.json').read_text('utf-8-sig'))['name']] = source
    if args.debug != 'without' and 'com.riseon.debug' in available:
        sources['com.riseon.debug'] = available['com.riseon.debug']
    if args.auth_without_debug_fixture and (args.package != 'Cloud' or args.debug != 'without' or not args.local_root):
        raise ValueError('The Auth fixture requires Cloud, Debug without, and --local-root')
    pending = list(sources)
    while pending:
        data = json.loads((sources[pending.pop()] / 'package.json').read_text('utf-8-sig'))
        for name in data.get('dependencies', {}):
            if args.auth_without_debug_fixture and data['name'] == 'com.riseon.auth' and name == 'com.riseon.debug':
                continue
            if name in available and name not in sources:
                sources[name] = available[name]
                pending.append(name)
    if args.debug == 'without' and 'com.riseon.debug' in sources:
        raise ValueError('A required dependency still pulls Debug (Auth currently does); use Core for true absence, Cloud unsupported for the major gate')
    dependencies = {'com.unity.test-framework': '1.6.0', 'com.unity.mathematics': '1.3.2',
                    'com.unity.modules.audio': '1.0.0', 'com.unity.modules.androidjni': '1.0.0', 'com.unity.modules.imageconversion': '1.0.0', 'com.unity.modules.unitywebrequesttexture': '1.0.0', 'com.unity.modules.imgui': '1.0.0',
                    'com.unity.modules.jsonserialize': '1.0.0', 'com.unity.modules.uielements': '1.0.0'}
    for name, source in sources.items():
        destination = project / 'LocalPackages' / name
        copy_source(source, destination)
        dependencies[name] = 'file:' + destination.as_posix()
    if args.debug != 'without' and 'com.riseon.debug' not in dependencies:
        dependencies['com.riseon.debug'] = '3.0.1'
    if args.debug == 'unsupported':
        source = sources.get('com.riseon.debug')
        if source is None:
            raise ValueError('The unsupported metadata fixture requires --local-root with Debug source')
        fixture = project / 'LocalPackages/com.riseon.debug/package.json'
        data = json.loads(fixture.read_text('utf-8-sig')); data['version'] = '4.0.0'
        fixture.write_text(json.dumps(data, indent=2), encoding='utf8')
    if args.auth_without_debug_fixture:
        auth = project / 'LocalPackages/com.riseon.auth'
        if not auth.resolve().is_relative_to(project / 'LocalPackages'):
            raise ValueError('Auth fixture escaped its owned project')
        fixture_files = list((auth / 'Runtime/Debug').rglob('*'))
        removed = [str(path.relative_to(auth)) for path in fixture_files if path.is_file()]
        for path in sorted(fixture_files, key=lambda value: len(value.parts), reverse=True):
            if path.is_file(): path.unlink()
            elif path.is_dir(): path.rmdir()
        (auth / 'Runtime/Debug').rmdir()
        (auth / 'Runtime/Debug.meta').unlink(missing_ok=True)
        config = auth / 'package.json'
        data = json.loads(config.read_text('utf-8-sig')); del data['dependencies']['com.riseon.debug']
        config.write_text(json.dumps(data, indent=2), encoding='utf8')
        unchanged = all(path.read_bytes() == (sources['com.riseon.auth'] / path.relative_to(auth)).read_bytes() for path in auth.rglob('*') if path.is_file() and path != config)
        if not unchanged:
            raise RuntimeError('The Auth fixture changed source outside its Debug commands')
        (reports / 'auth-fixture.json').write_text(json.dumps({'fixtureOnly': True, 'source': str(sources['com.riseon.auth']), 'excluded': removed, 'manifestDependencyRemoved': 'com.riseon.debug', 'coreSourceUnchanged': unchanged}, indent=2), encoding='utf8')
    manifest = {'dependencies': dependencies,
                'testables': ['com.riseon.bootstrap'] + [name for name in sources if name.startswith(('com.riseon.data', 'com.riseon.achievement'))],
                'scopedRegistries': [
                    {'name': 'RiseOn', 'url': 'https://upm.riseongamestudio.com', 'scopes': ['com.riseon']},
                    {'name': 'OpenUPM', 'url': 'https://package.openupm.com', 'scopes': ['com.cysharp', 'com.annulusgames', 'com.google']}]}
    (project / 'Packages').mkdir(exist_ok=True)
    (project / 'Packages/manifest.json').write_text(json.dumps(manifest, indent=2), encoding='utf8')
    (project / 'ProjectSettings').mkdir(exist_ok=True)
    if not args.resume and not args.no_odin:
        shutil.copytree(args.odin_source, project / 'Assets/Plugins/Sirenix')
    settings_path = project / 'ProjectSettings/ProjectSettings.asset'
    settings = settings_path.read_text('utf8')
    if args.no_odin and ((project / 'Assets/Plugins/Sirenix').exists() or 'ODIN_INSPECTOR_4_1' in settings):
        raise ValueError('The no-Odin project must contain neither Odin nor its define')
    if not args.no_odin:
        settings = re.sub(r'(?m)^  scriptingDefineSymbols: \{\}$', '  scriptingDefineSymbols:\n    Standalone: ODIN_INSPECTOR_4_1\n    Android: ODIN_INSPECTOR_4_1\n    iPhone: ODIN_INSPECTOR_4_1', settings)
    settings_path.write_text(settings, encoding='utf8')
    editor = project / 'Assets/Editor'
    editor.mkdir(parents=True, exist_ok=True)
    harness = root / 'tools/DebugMatrixChecks.cs'
    shutil.copy2(harness, editor / harness.name)
    (project / 'Assets/DebugMatrixProgress.cs').write_bytes(b'\xef\xbb\xbf' + b'public sealed class DebugMatrixProgress { public int Level; }')
    summary = []

    def run(label, arguments, graphics=False):
        graphics = graphics or args.graphics
        log = reports / (label + '.log')
        base = ['-batchmode', '-force-d3d11' if graphics else '-nographics', '-projectPath', str(project), *arguments]
        print('RUN', label, flush=True)
        code = run_unity(args.unity, base, log, args.timeout, cwd=project)
        text = log.read_text('utf8', errors='replace') if log.exists() else ''
        errors = re.findall(r'^.*(?:error CS\d+|Failed to load.*asset|YAML parse error|Error while reading).*$' , text, re.M)
        result = {'step': label, 'exit': code, 'log': str(log), 'errors': list(dict.fromkeys(errors))}
        (reports / (label + '.receipt.json')).write_text(json.dumps(result, indent=2), encoding='utf8')
        summary.append(result)
        (reports / 'matrix.json').write_text(json.dumps(summary, indent=2), encoding='utf8')
        if args.no_odin:
            diagnostics = set(re.findall(r'error CS1029: #error: .(RiseOn[.A-Za-z]+) needs Odin Inspector', text))
            expected = set()
            for asmdef in (path for name in sources for path in (project / 'LocalPackages' / name).rglob('*.asmdef')):
                name = json.loads(asmdef.read_text('utf-8-sig'))['name']
                if name.endswith('.Requirements'):
                    expected.add(name.removesuffix('.Requirements'))
            if code != 1 or not errors or any('error CS1029' not in error or 'needs Odin Inspector' not in error for error in errors) or not expected or not expected.issubset(diagnostics):
                raise RuntimeError('Unexpected no-Odin diagnostics: ' + str(result))
        elif code or errors:
            raise RuntimeError(str(result))
        print('PASS', label, flush=True)

    def tests(label, platform, selection):
        xml = reports / (label + '.xml')
        xml.unlink(missing_ok=True)
        run(label, ['-runTests', '-testPlatform', platform, '-testFilter', selection, '-testResults', str(xml)], graphics=True)
        result = check_tests(xml)
        print('TESTS', label, result.attrib, flush=True)

    if args.no_odin:
        run('no-odin', ['-quit'])
        return
    phases = [args.phase] if args.phase != 'all' else ['import', 'prepare-dependencies', 'fixture', 'fixture-finish', 'core-edit', 'fault', 'compile', 'core-play']
    for phase in phases:
        if phase == 'import':
            run('import', ['-quit'])
        elif phase == 'compile':
            for target in targets:
                label = 'compile-' + target + ('-tools' if args.debug_tools else '')
                result = reports / (label + '.json')
                result.unlink(missing_ok=True)
                run(label, ['-executeMethod', 'DebugMatrixChecks.Run', '-debugExpected', str(args.debug == 'with').lower(), '-debugTools', str(args.debug_tools).lower(), '-debugTarget', target, '-debugResult', str(result)])
                if not json.loads(result.read_text('utf8'))['ok']:
                    raise RuntimeError('Player compilation failed: ' + str(result))
        elif phase == 'fixture':
            run(phase, ['-executeMethod', 'DebugMatrixChecks.PrepareFixture'])
        elif phase == 'fixture-finish':
            run(phase, ['-executeMethod', 'DebugMatrixChecks.FinishFixture'])
        elif phase == 'prepare-dependencies':
            run(phase, ['-executeMethod', 'DebugMatrixChecks.PrepareDependencies'])
        elif phase == 'core-edit':
            tests(phase, 'EditMode', 'RiseOn.Data.Tests;RiseOn.Achievement.Tests;RiseOn.Data.Cloud.Tests;RiseOn.Achievement.Cloud.Tests')
        elif phase == 'fault':
            if 'com.riseon.achievement' in sources:
                tests(phase, 'EditMode', 'RiseOn.Achievement.FaultTests.AchievementFaultTests.WriteFailureRetainsCommittedProgress')
        elif phase == 'core-play':
            tests(phase, 'PlayMode', 'RiseOn.Data.PlayTests;RiseOn.Achievement.PlayTests;RiseOn.Data.Cloud.Tests;RiseOn.Achievement.Cloud.PlayTests')


def check_tests(xml):
    result = ET.parse(xml).getroot()
    skipped = []
    for test in result.iter('test-case'):
        if not test.get('result', '').startswith('Skipped'):
            continue
        name = test.get('fullname', '')
        reason = test.findtext('reason/message') or ''
        allowed = name == 'RiseOn.Achievement.FaultTests.AchievementFaultTests.WriteFailureRetainsCommittedProgress' or (name in {'RiseOn.Data.Cloud.Tests.CloudSyncTests.NativeAppleNetworkWirePreservesReconciliationOnReconnect(' + str(code) + ')' for code in range(100, 109)} and 'Run tools/apple_cloud_probe.py' in reason)
        if not allowed:
            raise RuntimeError('Unexpected skipped test: ' + name + ': ' + reason)
        skipped.append({'name': name, 'reason': reason})
    if result.get('result') not in ('Passed', 'Skipped:Ignored') or int(result.get('failed', '0')) or int(result.get('inconclusive', '0')) or int(result.get('passed', '0')) == 0:
        raise RuntimeError('Tests did not pass: ' + str(xml) + ': ' + str(result.attrib))
    summary = {'result': result.attrib, 'skipped': skipped, 'nativeWireNotRun': any('NativeAppleNetworkWire' in item['name'] for item in skipped)}
    xml.with_suffix('.summary.json').write_text(json.dumps(summary, indent=2), encoding='utf8')
    return result


def copy_source(source, destination):
    repo = Path(subprocess.check_output(['git', '-C', str(source), 'rev-parse', '--show-toplevel'], text=True).strip())
    prefix = source.resolve().relative_to(repo.resolve()).as_posix()
    prefix = '' if prefix == '.' else prefix + '/'
    files = subprocess.check_output(['git', '-C', str(repo), 'ls-files', '--cached', '--others', '--exclude-standard'], text=True).splitlines()
    expected = set()
    for name in files:
        if not name.startswith(prefix):
            continue
        relative = name[len(prefix):]
        path = repo / name
        if not path.is_file():
            continue
        target = destination / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(path, target)
        expected.add(relative)
    if destination.exists():
        for path in destination.rglob('*'):
            if path.is_file() and path.relative_to(destination).as_posix() not in expected:
                path.unlink()


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        print(type(error).__name__ + ': ' + str(error), file=sys.stderr)
        sys.exit(1)
