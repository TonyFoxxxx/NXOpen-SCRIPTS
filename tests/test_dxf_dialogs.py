"""Exercise the real SmartBook HTML and the WebView2 bridge on a private Windows desktop."""
import contextlib
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import unittest

ROOT = Path(__file__).resolve().parents[1]


@contextlib.contextmanager
def fixture_directory():
    directory = tempfile.TemporaryDirectory(prefix='nx-dxf-dialog-')
    try:
        yield Path(directory.name)
    finally:
        # Chromium may still be flushing the isolated test profile after Controller.Close.
        # Release only our own directory, without touching or killing any user's browser.
        deadline = time.monotonic() + 15
        while True:
            try:
                directory.cleanup()
                break
            except OSError as err:
                # The renderer can recreate an entry between listing and rmdir (ERROR_DIR_NOT_EMPTY).
                if getattr(err, 'winerror', None) not in (5, 32, 33, 145) or time.monotonic() >= deadline:
                    raise
                time.sleep(.15)


class DxfDialogTests(unittest.TestCase):
    def test_release_contains_the_pinned_loader(self):
        # Verify delivery independently of the Windows loader cache and of the hash in the journal.
        import base64
        import hashlib
        import re
        source = (ROOT / 'scripts/NX_Export_Current_View_To_DXF.cs').read_text(encoding='utf-8-sig')
        encoded = source.split('private const string LoaderBase64=', 1)[1].split(';', 1)[0]
        data = base64.b64decode(''.join(re.findall(r'"([A-Za-z0-9+/=]+)"', encoded)), validate=True)
        self.assertEqual(hashlib.sha256(data).hexdigest(),
                         '462b36fd1be6ca9f7563466a89e57c41ef4a4def3e0a84fa885d203aea4a3aaf')
        # The setup journal reuses this exact loader without shipping a second copy.
        if os.environ.get('NX_DXF_HOSTED_WEBVIEW') == '1' and os.environ.get('RUNNER_ENVIRONMENT') == 'github-hosted':
            from fixture_setup_webview import exercise_setup_panel
            with fixture_directory() as directory:
                exercise_setup_panel(directory, data)

    def test_native_picker_contracts(self):
        src=(ROOT/'scripts/NX_Export_Current_View_To_DXF.cs').read_text(encoding='utf-8-sig')
        cases=[('Face', '    private static string[] FaceInstructions', '    // Values defined by NX Block',
                {}),
               ('Curve', '    [Flags] private enum CurveRuleMask', '    private static string ErrorText',
                {'NXOpen.BlockStyler.CurveCollector':'CurveBlock','NXOpen.BlockStyler.BlockDialog':'RuleDialog'})]
        for kind,start,end,aliases in cases:
            with self.subTest(kind=kind), tempfile.TemporaryDirectory(prefix='nx-dxf-picker-') as temp:
                body=src[src.index(start):src.index(end)]
                for original,alias in aliases.items():
                    body=body.replace(original,alias)
                wd=Path(temp)
                (wd/'Picker.cs').write_text('using System;using System.Collections.Generic;partial class Journal{'+body+'}',encoding='utf-8')
                fixture='DxfFacePicker.cs' if kind=='Face' else 'DxfCurveRules.cs'
                for f in (fixture,'ManagedTestHost.cs'):
                    shutil.copyfile(ROOT/'tests/fixtures'/f,wd/f)
                if os.name=='nt':
                    csc=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
                    commands=[[str(csc),'/nologo','/codepage:65001','/out:pick.exe','Picker.cs',fixture,'ManagedTestHost.cs'],[str(wd/'pick.exe')]]
                else:
                    dotnet=shutil.which('dotnet')
                    if not dotnet:self.skipTest('.NET SDK required')
                    (wd/'pick.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><UseSharedCompilation>false</UseSharedCompilation></PropertyGroup></Project>')
                    commands=[[dotnet,'run','--project','pick.csproj']]
                for cmd in commands:
                    proc=subprocess.run(cmd,cwd=wd,text=True,capture_output=True,timeout=120)
                    self.assertEqual(proc.returncode,0,proc.stdout+proc.stderr)
                self.assertIn('contract passed',proc.stdout)

    def test_html_controls_and_webview_messages(self):
        source = (ROOT / 'scripts/NX_Export_Current_View_To_DXF.cs').read_text(encoding='utf-8-sig')
        def section(start, end):
            return source[source.index(start):source.index(end)]
        core = (section('using System;', 'using NXOpen;') + 'public partial class Journal {\n'
                + section('    private const string SCRIPT_VERSION', '    private static string diagnosticRun')
                + 'class DxfdwgCreator { public enum AutoCADRevisionOptions '
                  '{R12,R13,R14,R2000,R2004,R2005,R2007,R2010,R2013,R2018} }\n'
                + section('    private sealed class DxfFormat', '    private sealed class ExportChoices')
                + section('    // SmartBook Neo: one NX-owned', '    private static string NormalizeFilename') + '}\n')
        with fixture_directory() as wd:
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
            # Test-only DOM actions execute AFTER the production page starts. They cannot enter the shipped journal.
            probe = (ROOT / 'tests/fixtures/DxfSmartBookProbe.js').read_text(encoding='utf-8')
            # Do not read or alter a real NX user's window preference or browser profile.
            core = core.replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)',
                                'Environment.CurrentDirectory')
            import uuid
            reg_key = r'Software\NXOpen-Scripts-DXF-Fixture-' + uuid.uuid4().hex
            core = core.replace(r'Software\NXOpen-Scripts\DXF', reg_key)
            if os.name == 'nt':
                import winreg
                def remove_own_test_key():
                    try:
                        winreg.DeleteKey(winreg.HKEY_CURRENT_USER, reg_key)
                    except FileNotFoundError:
                        pass
                self.addCleanup(remove_own_test_key)
            # Hold only the fixture's native startup message; the production early button remains live.
            core = core.replace('PostMessageW(window,StartBrowser,IntPtr.Zero,IntPtr.Zero);',
                'if(current.hint=="cold-probe")SetTimer(window,(UIntPtr)73,15000,IntPtr.Zero);'
                'else PostMessageW(window,StartBrowser,IntPtr.Zero,IntPtr.Zero);')
            core = core.replace('if(msg==StartBrowser){Start();',
                'if(msg==0x113&&w.ToInt64()==73){KillTimer(hwnd,(UIntPtr)73);throw new Exception("Cold first page did not accept input");}'
                'if(msg==StartBrowser){Start();')
            core = core.replace('</script></body></html>', probe.replace(chr(34), chr(34)*2) + '\n</script></body></html>')
            # This separate hook is injected into the live document only in the isolated test process.
            live_probe = """let visitsNX=0,exportedNX=false;setInterval(function(){
              const b=document.querySelector('[data-method=face]'),note=document.getElementById('note1');
              if(!b||b.disabled||document.querySelector('.window').inert||exportedNX)return;
              if(!visitsNX){visitsNX++;b.click();return;}
              if(visitsNX===1&&note.textContent.includes('отменён')){visitsNX++;b.click();return;}
              if(visitsNX===2&&note.textContent.includes('fixture pick failure')){visitsNX++;b.click();return;}
              if(visitsNX===3&&!document.getElementById('body2').hidden){
                document.querySelector('[data-mode=visible]').click();const go=document.getElementById('go');
                if(!go.disabled){exportedNX=true;go.click();}}
              },120);"""
            # Only the lost-receipt case suppresses the HTML acknowledgement. Keep the real host timeout.
            core = core.replace("send('faceReady|'+requestId);",
                                "if(!lastError.includes('drop receipt'))send('faceReady|'+requestId);")
            core = core.replace('setTimeout(boot,80);',
                                'setTimeout(boot,80);' + live_probe)
            (wd / 'Core.cs').write_text(core, encoding='utf-8')
            for cmd in (build, run):
                p = subprocess.run(cmd, cwd=wd, capture_output=True, text=True, timeout=150)
                if p.returncode == 77 and not os.environ.get('NX_DXF_HOSTED_WEBVIEW'):
                    self.skipTest(p.stdout.strip())
                self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
            self.assertIn('dialog checks passed', p.stdout)
            if os.name == 'nt':
                self.assertIn('WebView2 host and HTML bridge checks passed', p.stdout)

if __name__ == '__main__':
    unittest.main()
