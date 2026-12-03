"""Run the legacy dimension, view and warning paths with limited journal references."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class LegacyDrawingTests(unittest.TestCase):
    def test_effective_object_styles_and_isolated_view_updates(self):
        source = (ROOT / 'scripts/NX_ESKD_Format_GOST_A.cs').read_text(encoding='utf-8')
        parts = []
        for begin, end in [('private sealed class DrawingUpdateDelay', 'private static void SetNativeThinLine'),
                           ('private static void UpdateCurrentSectionGeometry', 'private static void VerifyNewSectionDefaults'),
                           ('private static ArrowheadType NormalizeDimensionArrow', 'private static void ApplyDimensionAppearance'),
                           ('private sealed class DimensionTargets', 'private static bool SectionLabelStyleMatches'),
                           ('private static readonly List<string> Warnings', 'private static readonly List<Tag> SheetViews'),
                           ('private static void AddObjectIssue', 'private static void AddStyleWarning'),
                           ('private static string WarningText', 'private static void ShowDrawingMessage')]:
            parts.append(source[source.index(begin):source.index(end, source.index(begin))])
        fixtures = ROOT / 'tests' / 'fixtures'
        fixture = (fixtures / 'EskdLegacyDrawing.cs').read_text(encoding='utf-8')
        with tempfile.TemporaryDirectory(prefix='eskd-legacy-') as tmp:
            path = Path(tmp)
            (path / 'Checks.cs').write_text(fixture.replace('// PRODUCTION_METHODS', '\n'.join(parts)), encoding='utf-8')
            shutil.copyfile(fixtures / 'ManagedTestHost.cs', path / 'ManagedTestHost.cs')
            if os.name == 'nt':
                csc = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
                compile_cmd = [str(csc), '/nologo', '/out:Checks.exe', 'Checks.cs', 'ManagedTestHost.cs']
                run = [str(path / 'Checks.exe')]
            else:
                dotnet = shutil.which('dotnet')
                if not dotnet:
                    self.skipTest('.NET SDK required')
                # Match the failing journal's reference boundary. A normal SDK
                # project implicitly references System.Collections.dll and masks CS1069.
                sdks = subprocess.check_output([dotnet, '--list-sdks'], text=True)
                runtimes = subprocess.check_output([dotnet, '--list-runtimes'], text=True)
                sv, sp = re.findall(r'^(\S+) \[(.+)\]$', sdks, re.M)[-1]
                rv, rp = re.findall(r'^Microsoft\.NETCore\.App (\S+) \[(.+)\]$', runtimes, re.M)[-1]
                core = Path(rp) / rv
                compiler = Path(sp) / sv / 'Roslyn' / 'bincore' / 'csc.dll'
                (path / 'Checks.runtimeconfig.json').write_text(json.dumps({'runtimeOptions': {
                    'tfm': 'net' + '.'.join(rv.split('.')[:2]),
                    'framework': {'name': 'Microsoft.NETCore.App', 'version': rv}}}), encoding='ascii')
                compile_cmd = [dotnet, str(compiler), '-noconfig', '-nostdlib+', '-nologo',
                               '-langversion:7.3', '-out:Checks.dll'] + [
                    '-r:' + str(core / (name + '.dll')) for name in
                    ('System.Private.CoreLib', 'System.Runtime', 'System.Console')
                ] + ['Checks.cs', 'ManagedTestHost.cs']
                run = [dotnet, str(path / 'Checks.dll')]
            for cmd in (compile_cmd, run):
                result = subprocess.run(cmd, cwd=path, capture_output=True, text=True, timeout=120)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)


if __name__ == '__main__':
    unittest.main()
