"""Run the shipped PATTERN_CURVE HTML and native window bridge on an isolated Windows runner."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[1]


class PatternCurvePanelTests(unittest.TestCase):
    def test_embedded_window(self):
        source = (ROOT / 'scripts/PATTERN_CURVE.cs').read_text(encoding='utf-8-sig')
        def section(start, end):
            a = source.index(start)
            return source[a:source.index(end, a)]
        core = (section('using System;', 'using NXOpen;') + 'public partial class PATTERN_CURVE {\n'
                + section('    private sealed class RunReport', '    private static void ShowWorkflow')
                + section('    internal static string J(', 'internal sealed class PatternJob'))
        probe = (ROOT / 'tests/fixtures/PatternCurveWindowProbe.js').read_text(encoding='utf8')
        core = core.replace('</script></body></html>',probe.replace('"','""')+'\n</script></body></html>')
        core = core.replace('private sealed class Panel','private sealed partial class Panel')
        core = core.replace('private static class WarmView','private static partial class WarmView')
        # The lifetime fixture exercises an opted-in copy without touching user preferences.
        core = core.replace('internal static int Choice(){','internal static int Choice(){return 1;}internal static int UnusedRead(){')
        core = core.replace('if(cmd=="ready"){', 'if(cmd=="ready"){RecordStart();')
        core = core.replace('string cmd=a[1];','string cmd=a[1];if(cmd=="qa"){TraceProbe(a[2]);return;}if(cmd=="qa-size"){CheckWindowSize(a[2]);return;}')
        core = core.replace('if(msg==StartBrowser){if(!done)Start();',
                            'if(msg==StartBrowser){if(nativeCase!=0)QuickCheck();else if(!done)Start();')
        core = core.replace('quick.Prepared=true;SendFirstPage();return;',
                            'quick.Prepared=true;SendFirstPage();if(nativeCase!=0)done=true;return;')
        core = core.replace('if(cmd=="opened"&&quick.Sent)',
                            'if(cmd=="enter"){Choose(a[2]=="curves"?1:2);return;}if(cmd=="opened"&&quick.Sent)')
        core = core.replace('SwitchToWeb();return (IntPtr)1;',
                            'SwitchToWeb();Send("{\\"shown\\":true}");return (IntPtr)1;')
        core = core.replace("if('paste' in next)", "if(next.shown){window.switched=true;return;}if('paste' in next)")
        core = core.replace('let listHeight=@LIST_HEIGHT@;', 'window.testReopen=@QA_REOPEN@;window.testRestart=@QA_RESTART@;let listHeight=@LIST_HEIGHT@;')
        core = core.replace('Document.Replace(', 'Document.Replace("@QA_REOPEN@",reopening?"true":"false").Replace("@QA_RESTART@",Environment.GetEnvironmentVariable("PATTERN_TEST_RESTART")=="1"?"true":"false").Replace(')
        # NXOpen.Session belongs to the installed NXOpen.dll, even for an in-memory
        # journal. Use the on-disk fixture host for that path in every loaded copy.
        self.assertEqual(core.count('typeof(Session).Assembly.Location'),1)
        core = core.replace('typeof(Session).Assembly.Location','Assembly.GetEntryAssembly().Location')
        core = core.replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)','Environment.CurrentDirectory')
        key = 'Software\\PatternCurveFixture-' + uuid.uuid4().hex
        core = core.replace(r'Software\NXOpen-Scripts\PATTERN_CURVE',key)
        core = core.replace(r'Software\NXOpen-Scripts\WebView2',key)
        if os.name != 'nt':
            self.skipTest('Win32 and WebView2 are required')
        csc = Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        with tempfile.TemporaryDirectory(prefix='nx-pattern-panel-',ignore_cleanup_errors=True) as tmp:
            wd = Path(tmp)
            (wd/'Core.cs').write_text(core,encoding='utf8')
            subprocess.run([str(csc),'/nologo','/codepage:65001','/out:Panel.exe',str(wd/'Core.cs'),
                            str(ROOT/'tests/fixtures/PatternCurveWindow.cs'),str(ROOT/'tests/fixtures/ManagedTestHost.cs')],
                           cwd=wd,check=True,timeout=35)
            trial = subprocess.run([str(wd/'Panel.exe')],cwd=wd,capture_output=True,text=True,encoding='utf8',
                                   env=dict(os.environ,PATTERN_NATIVE_TEST='1'),errors='replace',timeout=15)
            self.assertEqual(trial.returncode,0,trial.stdout+'\n'+trial.stderr)
            self.assertIn('NATIVE MENU PASSED',trial.stdout)
            if os.environ.get('NX_PATTERN_HOSTED_WEBVIEW') != '1':
                return
            self.assertEqual(os.environ.get('RUNNER_ENVIRONMENT'),'github-hosted')
            self.assertEqual(os.environ.get('GITHUB_ACTIONS'),'true')
            import winreg
            try:
                for restart in ('0','1'):
                    proc = subprocess.run([str(wd/'Panel.exe')],cwd=wd,capture_output=True,text=True,encoding='utf8',
                                          env=dict(os.environ,PATTERN_TEST_RESTART=restart),errors='replace',timeout=55)
                    self.assertEqual(proc.returncode,0,proc.stdout+'\n'+proc.stderr)
                    self.assertIn('PATTERN WINDOW PASSED',proc.stdout)
                    for mode in ('cold','report','warm','recovery'):
                        self.assertIn('WebView2 '+mode+' ',proc.stdout)
                    for line in proc.stdout.splitlines():
                        if line.startswith('WebView2 '):
                            print(line,flush=True)
            finally:
                try:
                    winreg.DeleteKey(winreg.HKEY_CURRENT_USER,key)
                except FileNotFoundError:
                    pass


if __name__ == '__main__':
    unittest.main()
