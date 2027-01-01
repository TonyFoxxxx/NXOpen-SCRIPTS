"""Test the DXF loader shared by the setup journal, on the disposable Windows runner."""
import copy
import ctypes
import hashlib
import http.client
import importlib.util
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import threading
import traceback
from unittest.mock import patch
from urllib.parse import urlsplit


def exercise_setup_panel(directory, loader):
    # Windows keeps ctypes-loaded DLLs mapped until the interpreter exits.
    # Let the parent clean its temporary SDK and profile only after that exit.
    subprocess.run([sys.executable, '-I', '-B', str(Path(__file__).resolve()), str(directory)],
                   input=loader, check=True, timeout=50)


def _check_editor(card, directory):
    """A live HTML tab stays usable across journal unloads, including an abandoned lock."""
    path = directory / 'card.html'
    def document(letter):
        return ('<!DOCTYPE html><html><head><meta name="nx-card-id" content="sample">'
                '<meta name="nx-card-revision" content="' + letter * 32 + '">'
                '<meta name="nx-card-format" content="setup-sections-v1">'
                '</head><body>Card</body></html>').encode('utf8')

    path.write_bytes(document('a'))
    with patch.object(threading.Thread, 'start', side_effect=AssertionError('editor thread in journal')):
        url = card.local_card_url(path)
        with card.JournalChannel(card._Windows(), 'helper', start=False) as editor:
            assert editor.reused
            editor.request('lock')  # No explicit unlock. The channel is about to close.
        with card.local_card_guard():
            assert path.read_bytes() == document('a')
        assert card.local_card_url(path) == url
    address = urlsplit(url)
    def request(method, body=None, headers=None):
        connection = http.client.HTTPConnection(address.netloc, timeout=5)
        try:
            connection.request(method, address.path + ('save' if body else ''), body, headers or {})
            response = connection.getresponse()
            return response.status, response.read()
        finally:
            connection.close()
    code, data = request('GET')
    assert code == 200
    session = json.loads(re.search(rb'id="nx-local-session"[^>]*>(.*?)</script>', data)[1])
    headers = {'Origin': 'http://' + address.netloc, 'X-NX-Card-Key': session['key'],
               'X-NX-Card-Revision': 'a' * 32, 'X-NX-Card-Next': 'b' * 32,
               'Content-Type': 'text/html; charset=utf-8'}
    assert request('POST', document('b'), headers)[0] == 200
    headers['X-NX-Card-Next'] = 'c' * 32
    assert request('POST', document('c'), headers)[0] == 409
    assert path.read_bytes() == document('b')


def _run_panel(directory, loader):
    spec = importlib.util.spec_from_file_location('setup_smoke', Path(__file__).resolve().parents[1] / 'scripts/Setup_card.py')
    card = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(card)
    sdk = directory / 'NXOpen-Scripts' / 'DXF' / 'WebView2SDK' / card.LOADER_HASH[:16]
    sdk.mkdir(parents=True)
    (sdk / 'WebView2Loader.dll').write_bytes(loader)
    # Only the private fixture copy gets UI actions and simulated process events.
    probe = """<script>
    host.addEventListener('message',e=>{
     const item=e.data;
     if(item.type==='screen'){
      if(item.mode==='folders'){
        if(item.selected.length){
          if($('number_operations').checked && $('include_tool_numbers').value==='1'
             && $('query').value==='F1' && document.querySelectorAll('.row.on').length===1
             && document.querySelector('.row.on .setup-order')?.textContent==='Установ 1')
            $('go').click();
          else $('back').click();
        }else{
          if($('query').value||$('number_operations').checked){$('back').click();return;}
          if(item.rows[0].name==='Cancel after edits'){
            $('create_project_model').click();
            const slider=$('project_model_accuracy');
            if(slider.type!=='range'||slider.value!=='1'){$('back').click();return;}
            slider.value='0.37';
            slider.dispatchEvent(new Event('input',{bubbles:true}));
            if($('accuracyValue').textContent!=='37 %'||!$('accuracyTolerance').textContent.includes('0,027')){
              $('back').click();return;
            }
          }
          $('number_operations').click();
          $('update_descriptions').click();
          $('include_tool_numbers').click();
          if($('format-list').hidden){$('back').click();return;}
          $('numbers').click();
          $('query').value='F1';
          $('query').dispatchEvent(new Event('input'));
          for(const key of ['m','c']){
            document.dispatchEvent(new KeyboardEvent('keydown',{key,ctrlKey:true,bubbles:true}));
            window.dispatchEvent(new Event('blur'));
          }
          post('fixtureNotify');
          document.querySelectorAll('.pick')[1].click();
        }
      }else if(item.mode==='ask') $('multiple').click();
      else if(item.mode==='components') document.querySelectorAll('.pick')[0].click();
      else if(item.mode==='mcs') $('all').click();
      else if(item.mode==='report') $('go').click();
     }else if(item.type==='state'){
        if(mode==='folders' && (document.querySelector('.row.on .setup-order')?.textContent!=='Установ 1'
           ||document.querySelector('.row.on .number')?.textContent!=='1 оп.'
           ||document.querySelector('.row:not(.on) .setup-order:not([hidden])'))){$('back').click();return;}
        if(mode==='folders' && data.rows[0].name==='Cancel after edits')$('x').click();
        else if(mode==='folders' && data.rows[0].name==='Recover')post('fixtureExit');
        else $('go').click();
     }
    });
    </script>"""
    fixture = directory / 'viewer.py'
    source = Path(card.__file__).read_text(encoding='utf8')
    source = source.replace(card.PANEL_HTML, card.PANEL_HTML.replace('</body>', probe + '</body>'))
    source = source.replace("        if cmd=='shown':", """        if cmd=='fixtureNotify':
            self.process_status(6)
            self.process_status(2)
            return
        if cmd=='fixtureExit':
            self.process_status(1)
            return
        if cmd=='shown':""")
    fixture.write_text(source, encoding='utf8')
    card.__file__ = str(fixture)

    def fail(*args, **kw):
        raise RuntimeError('Unexpected native fallback. ' + card._PANEL_ERROR)

    card._native_setup_folders = card._native_warning_dialog = card._native_setup_components = fail
    with patch.dict(os.environ, {'LOCALAPPDATA': str(directory)}):
        try:
            initial_threads = set(threading.enumerate())
            initial_mp = '_multiprocessing' in sys.modules
            options = card.preparation_options()
            rows = [dict(name='ROOT', path=('ROOT',), operation_count=1, key='A', parent=None, ancestors=()),
                    dict(name='F1', path=('ROOT','F1'), operation_count=1, key='B', parent='A', ancestors=('A',))]
            assert card.show_setup_folders(rows, options) == ['B']
            assert options['number_operations'] and options['include_tool_numbers']
            first = card._PANEL.host
            hwnd = card._PANEL.hwnd
            card.close_panel()
            assert first.handle is None
            assert first.process.poll() is None and not card._Windows().IsWindowVisible(hwnd)
            _check_editor(card, directory)
            # Only the slider survives X. Do not accept the other switches,
            # run the export or leave a thread in the NX interpreter.
            rows[0]['name'] = 'Cancel after edits'
            for _ in range(3):
                draft = card.preparation_options()
                original = copy.deepcopy(draft)
                commands = []
                receive = card.CardBridge.receive
                def observe(self, deadline):
                    message = receive(self, deadline)
                    commands.append(message['cmd'])
                    return message
                with patch.object(threading.Thread, 'start', side_effect=AssertionError('thread in journal')):
                    with patch.object(card.CardBridge, 'receive', observe):
                        assert card.show_setup_folders(rows, draft) is None
                    host = card._PANEL.host
                    assert card._PANEL.shown and card._PANEL.hwnd == hwnd
                    assert host.reused and host.process.pid == first.process.pid
                    card.close_panel()
                assert {'draft', 'toggle', 'close'} <= set(commands)
                assert card._PANEL is None and host.handle is None
                assert draft == dict(original, project_model_accuracy=.37)
                assert set(threading.enumerate()) == initial_threads
                assert ('_multiprocessing' in sys.modules) == initial_mp
                assert not card._Windows().IsWindowVisible(hwnd)
            rows[0]['name'] = 'ROOT'
            # Repeat the journal import with fresh module globals in the same session.
            card = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(card)
            card.__file__ = str(fixture)
            card._native_setup_folders = card._native_warning_dialog = card._native_setup_components = fail
            with card.JournalChannel(card._Windows(), 'helper', start=False) as helper:
                assert helper.reused and helper.process.pid != first.process.pid
            assert card.show_setup_folders(rows, card.preparation_options()) == ['B']
            assert card._PANEL.reused and card._PANEL.hwnd == hwnd
            assert card._PANEL.host.process.pid == first.process.pid
            rows[0]['name'] = 'Recover'
            assert card.show_setup_folders(rows, card.preparation_options()) == ['B']
            assert card._PANEL.host.process.pid != first.process.pid and first.process.poll() is not None
            assert card.show_warning_dialog('A', 'Multiple MCS', True) == 'multiple'
            mcs = [dict(name='1',key='G',parent=None,object=None),dict(name='G54',key='K',parent='G',object='M1')]
            assert card.show_setup_folders(mcs, mcs_mode=True) == [['M1']]
            journal = threading.get_ident()
            calls = []

            def preview(keys):
                assert threading.get_ident() == journal
                calls.append(keys)

            parts = [dict(name='part 1', key='P1', ancestors=(), suppressed=False, visible=True, path='Part')]
            assert card.show_all_setup_components(parts, [dict(setup_name='1')], preview) == [{'P1'}]
            assert calls == [set(), {'P1'}]
            progress = card.progress_window()
            assert isinstance(progress, card.CardProgress)
            progress.update(41, 'Снимки', '1 / 2')
            style = card._PANEL.api.u.GetWindowLongW
            style.argtypes = [ctypes.c_void_p, ctypes.c_int]
            assert style(card._PANEL.hwnd, -20) & 8  # WS_EX_TOPMOST
            progress.hide_for_capture(True)
            assert not card._PANEL.api.IsWindowVisible(card._PANEL.hwnd)
            assert not style(card._PANEL.hwnd, -20) & 8
            progress.hide_for_capture(False)
            assert card._PANEL.api.IsWindowVisible(card._PANEL.hwnd)
            assert style(card._PANEL.hwnd, -20) & 8
            progress.close()
            assert not style(card._PANEL.hwnd, -20) & 8
            card.show_panel_report(None, None, 'Information', 'Test OK')
            worker = card._PANEL.host
        finally:
            card.close_panel(discard=True)
        assert worker.process.poll() is not None


if __name__ == '__main__':
    try:
        if (os.name != 'nt' or os.environ.get('RUNNER_ENVIRONMENT') != 'github-hosted'
                or os.environ.get('NX_DXF_HOSTED_WEBVIEW') != '1'):
            raise RuntimeError('Requires the disposable Windows WebView2 runner')
        data = sys.stdin.buffer.read(1024 * 1024)
        if hashlib.sha256(data).hexdigest() != '462b36fd1be6ca9f7563466a89e57c41ef4a4def3e0a84fa885d203aea4a3aaf':
            raise ValueError('Unexpected WebView2 loader')
        _run_panel(Path(sys.argv[1]), data)
    except BaseException:
        traceback.print_exc()
        sys.exit(1)
