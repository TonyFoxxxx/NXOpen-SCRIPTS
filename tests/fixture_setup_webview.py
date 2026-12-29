"""Test the DXF loader shared by the setup journal, on the disposable Windows runner."""
import importlib.util
import os
from pathlib import Path
import threading
from unittest.mock import patch


def exercise_setup_panel(directory, loader):
    spec = importlib.util.spec_from_file_location('setup_smoke', Path(__file__).resolve().parents[1] / 'scripts/Setup_card.py')
    card = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(card)
    sdk = directory / 'NXOpen-Scripts' / 'DXF' / 'WebView2SDK' / card.LOADER_HASH[:16]
    sdk.mkdir(parents=True)
    (sdk / 'WebView2Loader.dll').write_bytes(loader)
    # Test commands are injected only in the isolated in-memory fixture.
    probe = """<script>
    host.addEventListener('message',e=>{
     const item=e.data;
     if(item.type==='screen'){
      if(item.mode==='folders'){
        $('number_operations').click();
        document.querySelectorAll('.pick')[1].click();
      }else if(item.mode==='ask') $('multiple').click();
      else if(item.mode==='components') document.querySelectorAll('.pick')[0].click();
      else if(item.mode==='mcs') $('all').click();
      else if(item.mode==='report') $('go').click();
     }else if(item.type==='state') $('go').click();
    });
    </script>"""
    card.PANEL_HTML = card.PANEL_HTML.replace('</body>', probe + '</body>')

    def fail(*args, **kw):
        raise RuntimeError('Unexpected native fallback. ' + card._PANEL_ERROR)

    card._native_setup_folders = card._native_warning_dialog = card._native_setup_components = fail
    with patch.dict(os.environ, {'LOCALAPPDATA': str(directory)}):
        try:
            options = card.preparation_options()
            rows = [dict(name='ROOT', path=('ROOT',), operation_count=1, key='A', parent=None, ancestors=()),
                    dict(name='F1', path=('ROOT','F1'), operation_count=1, key='B', parent='A', ancestors=('A',))]
            assert card.show_setup_folders(rows, options) == ['B']
            assert options['number_operations']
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
            progress.hide_for_capture(True)
            assert not card._PANEL.api.IsWindowVisible(card._PANEL.hwnd)
            progress.hide_for_capture(False)
            assert card._PANEL.api.IsWindowVisible(card._PANEL.hwnd)
            progress.close()
            card.show_panel_report(None, None, 'Information', 'Test OK')
            worker = card._PANEL.thread
        finally:
            card.close_panel()
        assert not worker.is_alive()
