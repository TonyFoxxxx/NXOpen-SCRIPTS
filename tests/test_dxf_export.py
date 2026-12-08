"""Exercise the production loop classifier and DXF verifier without NX or a machine control."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class DxfExportTests(unittest.TestCase):
    def test_closed_rings_and_translator_revisions(self):
        text = (ROOT / 'scripts/NX_Export_Current_View_To_DXF.cs').read_text(encoding='utf-8-sig')
        geometry = text[text.index('    internal struct Vertex2'):text.index('    private static void EnsureUpdateAvailable')]
        files = text[text.index('    internal static void CheckDxf'):text.index('    // Этот помощник не хранит')]
        with tempfile.TemporaryDirectory(prefix='nx-dxf-check-') as tmp:
            wd = Path(tmp)
            (wd / 'Core.cs').write_text('using System;\nusing System.IO;\nusing System.Text;\n'
                                        'using System.Collections.Generic;\nclass NX_Export_Current_View_To_DXF {\n'
                                        + geometry + files + '}\n', encoding='utf-8')
            for filename in ('DxfOuterProjection.cs', 'ManagedTestHost.cs'):
                shutil.copyfile(ROOT / 'tests/fixtures' / filename, wd / filename)
            if os.name == 'nt':
                compiler = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
                build = [str(compiler), '/nologo', '/codepage:65001', '/out:checks.exe',
                         'Core.cs', 'DxfOuterProjection.cs', 'ManagedTestHost.cs']
                run = [str(wd / 'checks.exe')]
            else:
                dotnet = shutil.which('dotnet')
                if not dotnet:
                    self.skipTest('.NET SDK required')
                (wd / 'Checks.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
                                                  '<OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework>'
                                                  '</PropertyGroup></Project>', encoding='ascii')
                build = [dotnet, 'build', 'Checks.csproj', '--nologo', '-v:q']
                run = [dotnet, str(wd / 'bin/Debug/net8.0/Checks.dll')]
            for cmd in (build, run + [str(wd / 'check.dxf')]):
                proc = subprocess.run(cmd, cwd=wd, capture_output=True, text=True, timeout=120)
                self.assertEqual(proc.returncode, 0, proc.stdout + proc.stderr)
            self.assertIn('regression checks passed', proc.stdout)


if __name__ == '__main__':
    unittest.main()
