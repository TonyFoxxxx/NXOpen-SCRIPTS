# UpdaterNxStartup.py — isolated NX startup probe, never a production journal
# SCRIPT_VERSION: V1
"""From a Windows checkout: python tools/run_tests.py --timeout 150 -- python tests/fixtures/UpdaterNxStartup.py"""
import ctypes
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

SCRIPT_VERSION = 'V1'


def require_private_desktop():
    if os.name != 'nt':
        raise RuntimeError('This probe requires Windows and Siemens NX.')
    api = ctypes.windll.user32
    api.GetThreadDesktop.restype = ctypes.c_void_p
    desk = ctypes.c_void_p(api.GetThreadDesktop(ctypes.windll.kernel32.GetCurrentThreadId()))
    name = ctypes.create_unicode_buffer(256)
    size = ctypes.c_ulong()
    if not api.GetUserObjectInformationW(desk, 2, name, ctypes.sizeof(name), ctypes.byref(size)):
        raise RuntimeError('Cannot identify test desktop')
    if not name.value.startswith('NXOpenTests_'):
        raise RuntimeError('Refusing to run outside the private desktop of tools/run_tests.py')
    return name.value


def launch(desktop):
    runner = (Path(sys.argv[1]) if len(sys.argv) > 1 else
              Path(os.environ.get('UGII_BASE_DIR', '')) / 'NXBIN' / 'run_journal.exe')
    if not runner.is_file():
        raise FileNotFoundError('Set UGII_BASE_DIR or pass the full path to NXBIN/run_journal.exe')
    test = Path(__file__).resolve()
    with tempfile.TemporaryDirectory(prefix='nx-updater-probe-', ignore_cleanup_errors=True) as temp:
        work = Path(temp)
        for sub in ('temp', 'profile', 'web'):
            (work / sub).mkdir()
        env = dict(os.environ, NX_UPDATER_PROBE_DESKTOP=desktop,
                   NX_UPDATER_PROBE_ROOT=str(test.parents[2]), NX_UPDATER_PROBE_WEB=str(work/'web'),
                   UGII_TMP_DIR=str(work/'temp'), UGII_USER_PROFILE_DIR=str(work/'profile'))
        run = subprocess.run([str(runner.resolve()), str(test)], env=env, cwd=temp,
                             stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=130)
        print(run.stdout.decode('utf-8', 'replace'), flush=True)
        if run.returncode or b'NX_UPDATER_START_OK ' not in run.stdout:
            raise RuntimeError('NX did not confirm WebView2 startup; exit code ' + str(run.returncode))


def inside_nx(desktop):
    if desktop != os.environ['NX_UPDATER_PROBE_DESKTOP']:
        raise RuntimeError('NX is not on the expected private desktop')
    import NXOpen
    if NXOpen.Session.GetSession() is None:
        raise RuntimeError('NX session unavailable')
    import runpy
    root = Path(os.environ['NX_UPDATER_PROBE_ROOT'])
    journal = root / 'scripts' / 'NX_Update_Scripts.py'
    catalog = (root / 'manifest.json').read_bytes()
    started = time.perf_counter()
    updater = runpy.run_path(str(journal))
    g = updater['run_window'].__globals__
    times = {}

    def stamp(label):
        times.setdefault(label, round((time.perf_counter() - started) * 1000))

    class Probe(updater['WebWindow']):
        def start_web(self):
            if not self.a.IsWindowVisible(self.hwnd):
                raise RuntimeError('Initial frame is not visible')
            stamp('window_ms')
            super().start_web()

        def command(self, msg):
            if msg['cmd'] == 'ready':
                stamp('web_ready_ms')
            if msg['cmd'] not in ('ready', 'close'):
                raise RuntimeError('Unexpected command during launch')
            super().command(msg)

        def send(self, msg):
            super().send(msg)
            if msg.get('phase') == 'ready':
                if len(msg['rows']) != len(json.loads(catalog)['scripts']):
                    raise RuntimeError('Incomplete catalog')
                stamp('catalog_sent_ms')
                self.a.PostMessageW(self.hwnd, 0x10, 0, 0)
            elif msg.get('phase') == 'error':
                raise RuntimeError('Catalog check failed')

    # The UI and the Windows/COM message loop are real. Only use the checkout
    # as read-only test data; do not touch a user's updater, INI or DXF profile.
    os.environ['LOCALAPPDATA'] = os.environ['NX_UPDATER_PROBE_WEB']
    cfg = updater['load_settings'](str(Path(os.environ['LOCALAPPDATA']) / journal.name))
    cfg['working_folder'] = str(journal.parent)
    g.update(WebWindow=Probe, download_bytes=lambda *args: catalog,
             load_settings=lambda *args, **kwargs: cfg, cleanup_stages=lambda *args: None)
    updater['run_window'](str(journal))
    if not all(k in times for k in ('window_ms', 'web_ready_ms', 'catalog_sent_ms')):
        raise RuntimeError('The window closed before the catalog was sent')
    os.write(1, ('NX_UPDATER_START_OK ' + updater['SCRIPT_VERSION'] + ' ' + json.dumps(times) + '\n').encode())


if __name__ == '__main__':
    checked = require_private_desktop()
    if 'NX_UPDATER_PROBE_DESKTOP' in os.environ:
        inside_nx(checked)
    else:
        launch(checked)
