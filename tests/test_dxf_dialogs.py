"""Exercise the production SmartBook DXF dialogs, with real HWNDs on a private Windows desktop."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class DxfDialogTests(unittest.TestCase):
    def test_corners_menu_placement_and_modal_controls(self):
        source = (ROOT / 'scripts/NX_Export_Current_View_To_DXF.cs').read_text(encoding='utf-8-sig')
        def section(start, end):
            return source[source.index(start):source.index(end)]
        core = (section('using System;', 'using NXOpen;') + 'internal partial class Journal {\n'
                + section('    private const string SCRIPT_VERSION', '    private static string diagnosticRun')
                + 'class DxfdwgCreator { public enum AutoCADRevisionOptions '
                  '{R12,R13,R14,R2000,R2004,R2005,R2007,R2010,R2013,R2018} }\n'
                + section('    private sealed class DxfFormat', '    private sealed class ExportChoices')
                + section('    // Managed pixel coverage', '    private static string NormalizeFilename') + '}\n')
        with tempfile.TemporaryDirectory(prefix='nx-dxf-dialog-') as tmp:
            wd = Path(tmp)
            (wd / 'Core.cs').write_text(core, encoding='utf-8')
            for file in ('DxfSmartBook.cs', 'ManagedTestHost.cs'):
                shutil.copyfile(ROOT / 'tests/fixtures' / file, wd / file)
            if os.name == 'nt':
                csc = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
                build = [str(csc), '/nologo', '/codepage:65001', '/out:check.exe', 'Core.cs',
                         'DxfSmartBook.cs', 'ManagedTestHost.cs']
                run = [str(wd / 'check.exe')]
            else:
                dotnet = shutil.which('dotnet')
                if not dotnet:
                    self.skipTest('.NET SDK required')
                (wd / 'Check.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
                    '<OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework>'
                    '<UseSharedCompilation>false</UseSharedCompilation>'
                    '</PropertyGroup></Project>', encoding='ascii')
                build = [dotnet, 'build', 'Check.csproj', '--nologo', '-v:q']
                run = [dotnet, str(wd / 'bin/Debug/net8.0/Check.dll')]
            for cmd in (build, run):
                p = subprocess.run(cmd, cwd=wd, capture_output=True, text=True, timeout=85)
                self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
            self.assertIn('dialog checks passed', p.stdout)
            if os.name == 'nt':
                self.assertIn('Win32 modal and popup checks passed', p.stdout)

if __name__ == '__main__':
    unittest.main()
