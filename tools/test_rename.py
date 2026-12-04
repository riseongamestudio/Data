from pathlib import Path
import argparse
import base64
import json
import shutil
import struct
import subprocess
import sys


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--workdir', required=True)
    parser.add_argument('--unity-data', default='C:/Program Files/Unity/Hub/Editor/6000.3.19f1/Editor/Data')
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    work, unity = Path(args.workdir), Path(args.unity_data)
    work.mkdir(parents=True, exist_ok=True)
    roslyn, runtime = unity/'DotNetSdkRoslyn', unity/'NetCoreRuntime'
    framework = next((runtime/'shared/Microsoft.NETCore.App').iterdir())

    def managed(path):
        data = path.read_bytes()
        pe = struct.unpack_from('<I', data, 0x3c)[0]
        if data[pe:pe+4] != b'PE\0\0':
            return False
        magic = struct.unpack_from('<H', data, pe+24)[0]
        offset = pe+24+(112 if magic == 0x20b else 96)+14*8
        return magic in (0x10b, 0x20b) and struct.unpack_from('<I', data, offset)[0] != 0

    references = [p for p in framework.glob('*.dll') if managed(p)]
    for name in ['Microsoft.CodeAnalysis.dll', 'Microsoft.CodeAnalysis.CSharp.dll', 'System.Collections.Immutable.dll', 'System.Reflection.Metadata.dll']:
        if (roslyn/name).exists():
            shutil.copyfile(roslyn/name, work/name)
    executable = work/'DataRename.dll'
    subprocess.run([str(runtime/'dotnet.exe'), 'exec', str(roslyn/'csc.dll'), '-nologo', '-nostdlib', '-target:exe', '-out:'+str(executable), str(root/'Core/CodeRename~/DataRename.cs'), *['-r:'+str(p) for p in references+[roslyn/'Microsoft.CodeAnalysis.dll', roslyn/'Microsoft.CodeAnalysis.CSharp.dll']]], check=True, timeout=60)
    shutil.copyfile(roslyn/'csc.runtimeconfig.json', work/'DataRename.runtimeconfig.json')
    fixture = work/'Fixture.cs'
    source = '''using K = Keys;
using static Keys;
public static class Keys { public static int Progress; }
public static class Other { public static int Progress; }
/// <see cref="Keys.Progress"/>
public class Use {
    public int Always = Keys.Progress;
    public int Alias = K.Progress;
    public int Static = Progress;
    public int Unrelated = Other.Progress;
    public string Text = "Keys.Progress"; // Keys.Progress stays in comments.
#if !UNITY_EDITOR
    public int Player = Keys.Progress;
#endif
#if UNITY_IOS
    public int IOS = Keys.Progress;
#elif UNITY_ANDROID
    public int Android = Keys.Progress;
#endif
#if FEATURE
#if DEBUG_TOOLS
    public int Feature = Keys.Progress;
#endif
#else
    public int NoFeature = Keys.Progress;
#endif
}
'''
    original = b'\xef\xbb\xbf'+source.rstrip().replace('\n', '\r\n').encode()
    fixture.write_bytes(original)
    request = {'TypeName': 'Keys', 'TypeAssembly': 'Fixture', 'Renames': [{'From': 'Progress', 'To': 'Renamed'}], 'Writable': [str(fixture)], 'Assemblies': [{'Name': 'Fixture', 'Sources': [str(fixture)], 'References': [str(p) for p in references], 'Defines': ['UNITY_EDITOR', 'UNITY_ANDROID']}]}
    input_file, output_file = work/'request.json', work/'response.json'

    def run(expected_success=True):
        input_file.write_text(json.dumps(request), encoding='utf-8')
        result = subprocess.run([str(runtime/'dotnet.exe'), str(executable), str(input_file), str(output_file)], capture_output=True, text=True, timeout=60)
        if (result.returncode == 0) != expected_success:
            raise RuntimeError(result.stdout+result.stderr)
        assert fixture.read_bytes() == original, 'Preview wrote project source.'
        return json.loads(output_file.read_text()) if expected_success else result.stderr

    response = run()
    assert len(response['Changes']) == 1
    change = response['Changes'][0]
    assert base64.b64decode(change['Before']) == original
    renamed = base64.b64decode(change['After'])
    assert renamed.startswith(b'\xef\xbb\xbf') and not renamed.endswith(b'\n')
    text = renamed.decode('utf-8-sig')
    for member in ['Always', 'Alias', 'Static', 'Player', 'IOS', 'Android', 'Feature', 'NoFeature']:
        line = next(line for line in text.splitlines() if 'int '+member+' =' in line)
        assert 'Renamed' in line, line
    assert 'cref="Keys.Renamed"' in text
    assert 'Other.Progress' in text and '"Keys.Progress"' in text and '// Keys.Progress' in text
    assert b'\n' not in renamed.replace(b'\r\n', b'')

    # An excluded asmdef is supplied as a separate compilation with a reference to the key assembly.
    key_source, key_dll = work/'Key.cs', work/'Key.dll'
    key_source.write_text('public static class Keys { public static int Progress; }')
    subprocess.run([str(runtime/'dotnet.exe'), 'exec', str(roslyn/'csc.dll'), '-nologo', '-nostdlib', '-target:library', '-out:'+str(key_dll), str(key_source), *['-r:'+str(p) for p in references]], check=True, timeout=60)
    fixture.write_bytes(b'\xef\xbb\xbf#if UNITY_IOS\r\npublic class IOSOnly { public int Value = Keys.Progress; }\r\n#endif')
    original = fixture.read_bytes()
    request['TypeAssembly'] = 'Key'
    request['Assemblies'] = [{'Name': 'Excluded', 'Sources': [str(fixture)], 'References': [str(p) for p in references]+[str(key_dll)], 'Defines': ['UNITY_ANDROID']}]
    assert b'Keys.Renamed' in base64.b64decode(run()['Changes'][0]['After'])

    fixture.write_bytes(b'public class Broken { public int Value = Missing.Progress; }')
    original = fixture.read_bytes()
    assert 'Cannot prove rename binding' in run(False)
    fixture.write_bytes(('\n'.join('#if F'+str(n)+'\n#endif' for n in range(11))+'\n// Progress').encode())
    original = fixture.read_bytes()
    assert 'Too many conditional symbols' in run(False)
    print('PASS rename: 8 usage forms, cref, exclusions, byte format, excluded assembly, unresolved binding, bounded conditions')


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
