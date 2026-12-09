"""Run the shipped PATTERN_CURVE HTML and native window bridge on an isolated Windows runner."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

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
        core = core.replace('string cmd=a[1];','string cmd=a[1];if(cmd=="qa"){TraceProbe(a[2]);return;}')
        core = core.replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)','Environment.CurrentDirectory')
        core = core.replace(r'Software\NXOpen-Scripts\PATTERN_CURVE',r'Software\NXOpen-Scripts\PatternCurveDisposableFixture')
        if os.name != 'nt':
            self.skipTest('Win32 and WebView2 are required')
        csc = Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        with tempfile.TemporaryDirectory(prefix='nx-pattern-panel-',ignore_cleanup_errors=True) as tmp:
            wd = Path(tmp)
            (wd/'Core.cs').write_text(core,encoding='utf8')
            subprocess.run([str(csc),'/nologo','/codepage:65001','/out:Panel.exe',str(wd/'Core.cs'),
                            str(ROOT/'tests/fixtures/PatternCurveWindow.cs'),str(ROOT/'tests/fixtures/ManagedTestHost.cs')],
                           cwd=wd,check=True,timeout=35)
            if os.environ.get('NX_PATTERN_HOSTED_WEBVIEW') != '1':
                return
            self.assertEqual(os.environ.get('RUNNER_ENVIRONMENT'),'github-hosted')
            self.assertEqual(os.environ.get('GITHUB_ACTIONS'),'true')
            proc = subprocess.run([str(wd/'Panel.exe')],cwd=wd,capture_output=True,text=True,encoding='utf8',errors='replace',timeout=85)
            self.assertEqual(proc.returncode,0,proc.stdout+'\n'+proc.stderr)
            self.assertIn('PATTERN WINDOW PASSED',proc.stdout)
            print(proc.stdout)


if __name__ == '__main__':
    unittest.main()
