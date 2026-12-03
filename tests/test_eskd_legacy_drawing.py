"""Run the actual legacy dimension/view paths with ignored writes and an unupdatable view."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class LegacyDrawingTests(unittest.TestCase):
    def test_effective_object_styles_and_isolated_view_updates(self):
        source = (ROOT / 'scripts/NX_ESKD_Format_GOST_A.cs').read_text(encoding='utf-8')
        parts = []
        for begin, end in [('private static void ApplyCurrentViewLineWidths', 'private static void SetNativeThinLine'),
                           ('private static ArrowheadType NormalizeDimensionArrow', 'private static void ApplyDimensionAppearance'),
                           ('private sealed class DimensionTargets', 'private static bool SectionLabelStyleMatches')]:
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
                (path / 'Checks.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
                    '<OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework>'
                    '<LangVersion>7.3</LangVersion></PropertyGroup></Project>', encoding='ascii')
                compile_cmd = [dotnet, 'build', '--nologo', '-v:q']
                run = [dotnet, str(path / 'bin/Debug/net8.0/Checks.dll')]
            for cmd in (compile_cmd, run):
                result = subprocess.run(cmd, cwd=path, capture_output=True, text=True, timeout=120)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)


if __name__ == '__main__':
    unittest.main()
