"""Exercise both standalone journals and mixed-generation saved cards, without NX."""
import ctypes
import importlib.util
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading
import unittest
from unittest.mock import Mock, patch

from test_setup_card_model import CARD, report
from test_setup_card_datums import mcs_report

PATH = Path(__file__).resolve().parents[1] / 'scripts/Setup_card.py'
SPEC = importlib.util.spec_from_file_location('setup_card_three', PATH)
NEW = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(NEW)


def job(folder, mcs, seconds, fallback=False):
    item = mcs_report(folder, [mcs, mcs + '_SIDE'])
    item.update(setup_name=mcs, selected_folder=folder)
    for op in item['operation_rows']:
        op['depth'] = 2
    item['operation_rows'][:0] = [
        dict(kind='group', name=folder, depth=0, seconds=seconds,
             time_source='sum_of_active_toolpaths' if fallback else 'active_toolpaths_plus_machine_tool_changes'),
        dict(kind='group', name='ROUGH', depth=1, seconds=70)]
    return item


class TimeSummary(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)
        self.path = self.folder / 'card.html'

    def export(self, module, *items):
        state = dict(setups=items, document_stem='card', _existing_card=module.read_existing_card(self.path))
        module.write_preview(self.folder, state)
        html = module.CardMarkup(self.path.read_text(encoding='utf-8'))
        times = [n for n in html.nodes if html.has_class(n, 'setup-times')]
        self.assertEqual(len(times), 2)  # live page + a single template for browser repagination
        live, = [node for node in times if not html.in_template(node)]
        first = html.pages()[0]
        self.assertTrue(html.has_class(first, 'project-tools-page'))
        self.assertLess(first['start'], live['start'])
        self.assertLess(live['end'], first['end'])
        self.assertLessEqual(live['end'], next(n['start'] for n in html.nodes if html.has_class(n, 'catalog-heading')))
        return html.raw(live)

    def test_top_folder_only_across_mcs_views_and_nested_groups(self):
        a = job('O5000', 'G54', 3600.6)
        b = job('O5001', 'G54', 86405.1)
        text = self.export(CARD, a, b)
        self.assertEqual(text.count('class="setup-time"'), 2)
        for word in ('G54 · O5000', 'G54 · O5001', '01:00:01', '24:00:05', '25:00:06'):
            self.assertIn(word, text)
        self.assertNotIn('00:01:10', text)
        self.assertNotIn('SIDE', text)

    def test_previous_html_and_two_way_partial_updates(self):
        self.export(CARD, job('O1', 'G54', 12, True), job('O2', 'G55', 20))
        # Older cards have the operation source but no timing block.
        parsed = CARD.CardMarkup(self.path.read_text(encoding='utf-8'))
        old = CARD.edit_markup_spans(parsed.source, [(n['start'], n['end'], '') for n in parsed.nodes
                                                     if parsed.has_class(n, 'setup-times')])
        self.path.write_bytes(old.encode('utf-8'))
        text = self.export(NEW, job('O2', 'G57', 3662))
        self.assertIn('Σ 00:00:12', text)
        self.assertIn('01:01:14', text)
        self.assertNotIn('G55', text)
        text = self.export(CARD, job('O1', 'G58', 11))
        self.assertNotIn('Σ', text)
        self.assertIn('01:01:13', text)
        self.assertIn('G57', text)
        self.assertEqual(text.count('class="setup-time"'), 2)

    def test_missing_time_is_distinct_from_zero(self):
        text = self.export(NEW, job('O1', 'A & <B>', 0), job('O2', 'G56', None))
        self.assertIn('A &amp; &lt;B&gt;', text)
        self.assertIn('Итого <b>—</b>', text)
        self.assertEqual(text.count('<b>—</b>'), 2)
        self.assertEqual(text.count('00:00:00'), 1)

    def test_parent_replaces_old_children(self):
        a,b = job('A', 'X', 30),job('B', 'Y', 40)
        for item in (a,b):
            item['selected_folder_path'].insert(1, 'SETUP')
        self.export(NEW, a,b)
        text = self.export(NEW, job('SETUP','P',500))
        self.assertEqual(text.count('class="setup-time"'), 1)
        self.assertEqual(text.count('00:08:20'), 2)
        self.assertNotIn('00:00:40', text)

    def test_unknown_master_never_infers_totals_from_subgroups(self):
        entry = dict(report=report())
        self.assertEqual(CARD.setup_time(entry), (None, False))
        entry['report']['operation_rows'] = [dict(kind='group', depth=1, seconds=28)]
        self.assertEqual(NEW.setup_time(entry), (None, False))
        self.assertEqual(CARD.SCRIPT_AUTHOR, NEW.SCRIPT_AUTHOR)
        self.assertEqual(NEW.DISPLAY_NAME, 'Setup_card_V3.08')
        self.assertIn('type="range" id="project_model_accuracy"', NEW.PANEL_HTML)
        self.assertIn('#foot .btn:focus-visible', NEW.PANEL_HTML)
        self.assertNotIn('text-decoration:underline', NEW.PANEL_HTML)
        self.assertIn('role="listbox"', NEW.PANEL_HTML)
        self.assertNotIn('<select', NEW.PANEL_HTML)
        self.assertIn('window.chrome.webview', NEW.PANEL_HTML)
        self.assertIn("font-src data:", NEW.PANEL_HTML)
        self.assertNotIn('window.chrome.webview', CARD.CARD_TEMPLATE)

    @unittest.skipUnless(shutil.which('node'), 'Node.js is required for the grid interaction test')
    def test_grid_preview_colors_keyboard_and_insert(self):
        browser = os.environ.get('NX_SETUP_CHROME') or next(
            (path for name in ('chromium', 'google-chrome', 'chrome') if (path := shutil.which(name))), None)
        if not browser:
            self.skipTest('Requires a Chromium browser')
        NEW.write_preview(self.folder, dict(document_stem='grid', setups=[report()]))
        # The journal returns a Windows extended-length path, not a browser URL.
        url = (self.folder / 'grid.html').as_uri()
        probe = Path(__file__).with_name('fixtures') / 'SetupCardGrid.js'
        result = subprocess.run([shutil.which('node'), str(probe), browser, url],
                                capture_output=True, text=True, timeout=45)
        if result.returncode == 77:
            self.skipTest('Requires Playwright for Node.js')
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)


class MenuTests(unittest.TestCase):
    def test_application_quit_is_not_renderer_failure(self):
        class Message(ctypes.Structure):
            _fields_ = [('message', ctypes.c_uint), ('wParam', ctypes.c_size_t)]
        bridge = object.__new__(NEW.CardBridge)
        bridge.msg = Message(0x0012, 45)
        bridge.api = Mock()
        bridge.api.PeekMessageW.return_value = True
        bridge.host = Mock()
        bridge.owner = 42
        bridge.hwnd = None
        bridge.begin = lambda **view: bridge.pump()
        with patch.object(NEW, '_NX_QUITTING', False), patch.object(NEW, '_PANEL', bridge), \
             patch.object(NEW, '_PANEL_ERROR', ''), patch.object(NEW, 'CardBridge') as restart, \
             patch.object(NEW, '_native_warning_dialog') as fallback:
            with self.assertRaises(NEW.ExportCancelled):
                NEW.show_warning_dialog('?')
            NEW.close_panel()
            self.assertIsNone(NEW._PANEL)
            with self.assertRaises(NEW.ExportCancelled):
                NEW.show_warning_dialog('?')
            restart.assert_not_called()
            fallback.assert_not_called()
        bridge.api.PostQuitMessage.assert_called_once_with(45)
        bridge.api.DispatchMessageW.assert_not_called()
        bridge.api.EnableWindow.assert_called_with(42, 1)
        bridge.host.send.assert_not_called()
        bridge.host.detach.assert_called_once()

    def test_park_failure_always_releases_client(self):
        bridge = object.__new__(NEW.CardBridge)
        bridge.host = Mock()
        bridge.send = Mock(side_effect=RuntimeError('unexpected error'))
        with patch.object(NEW, '_PANEL', bridge), patch.object(NEW, '_wv_setting', return_value=1):
            with self.assertRaisesRegex(RuntimeError, 'unexpected error'):
                NEW.close_panel()
            self.assertIsNone(NEW._PANEL)
        bridge.host.detach.assert_called_once()

    def play(self, fn, events):
        def panel(view, handle, native):
            self.view = view
            self.states = []
            for command in events:
                if command['cmd']=='close':
                    return None
                done, current = handle(command)
                if done:
                    return current
                self.states.append(current)
            self.fail('No final decision')
        with patch.object(NEW, 'panel_prompt', panel):
            return fn()

    def test_folders_validation_and_cancel(self):
        rows = [dict(key='A', name='ALL', ancestors=(), parent=None, operation_count=3),
                dict(key='B', name='P', ancestors=('A',), parent='A', operation_count=3)]
        options = NEW.preparation_options()
        toggle = dict(cmd='toggle',index=1)
        self.assertIsNone(self.play(lambda: NEW.show_setup_folders(rows,options),[toggle,dict(cmd='close')]))
        self.assertFalse(options['create_project_model'])
        proposed = dict(options, create_project_model=True, project_model_accuracy='0,4',
                        project_model_triangle_limit='320 000')
        commands = [toggle,dict(cmd='toggle',index=0),dict(cmd='accept',options=dict(proposed,project_model_accuracy='2')),
                    dict(cmd='accept',options=proposed)]
        self.assertEqual(self.play(lambda: NEW.show_setup_folders(rows,options), commands),['B'])
        self.assertEqual(self.states[0]['disabled'],[0])
        self.assertIn('error',self.states[-1])
        self.assertEqual(options['project_model_triangle_limit'],320000)
        self.assertAlmostEqual(options['project_model_accuracy'],.4)

    def test_setup_sequence_tracks_program_order_and_survives_restore(self):
        rows = [dict(key=key, name=key, ancestors=(), parent=None, operation_count=ops)
                for key, ops in [('O1880', 18), ('O32', 0), ('O1881', 32)]]
        options = NEW.preparation_options()
        commands = [dict(cmd='toggle', index=i) for i in (0, 0, 0)]
        commands.append(dict(cmd='accept', options=options.copy()))
        result = self.play(lambda: NEW.show_setup_folders(rows, options, selected=['O1881']), commands)
        self.assertEqual(self.view['selected'], [2])
        self.assertEqual(self.view['disabled'], [1])
        self.assertEqual([s['selected'] for s in self.states], [[0, 2], [2], [0, 2]])
        self.assertEqual(result, ['O1880', 'O1881'])
        self.assertEqual([row['note'] for row in self.view['rows']], ['18 оп.', 'Нет операций', '32 оп.'])

    def test_component_availability_before_setup_selection(self):
        suppressed = [dict(suppressed=True)]
        assembly = suppressed + [dict(suppressed=False, visible=False)]
        self.assertIn('нет компонентов', NEW.component_hint([]))
        self.assertIn('подавлены', NEW.component_hint(suppressed))
        hint = NEW.component_hint(assembly)
        self.assertIn('· 1.', hint)
        rows = [dict(key='A', name='F', ancestors=(), parent=None, operation_count=1)]
        self.play(lambda: NEW.show_setup_folders(rows, hint=hint), [dict(cmd='close')])
        self.assertEqual(self.view['hint'], hint)
        with patch.object(NEW, 'ask_warning', return_value=False) as question:
            for items in ([], suppressed, assembly):
                display = type('Display', (), {'rows': items})()
                self.assertEqual(NEW.ask_all_setup_components(None, display, [{}, {}]), [set(), set()])
            question.assert_called_once_with(None, 'Добавить компоненты сборки для отображения?')

    def test_components_independent_and_preview_on_caller(self):
        rows=[dict(key='p',name='p',ancestors=(),suppressed=False,visible=True),
              dict(key='s',name='s',ancestors=('p',),suppressed=True,visible=False)]
        jobs=[dict(setup_name='G54'),dict(setup_name='G55')]
        main=threading.get_ident()
        events=[]
        def preview(value):
            self.assertEqual(main,threading.get_ident())
            events.append(value)
        result=self.play(lambda: NEW.show_all_setup_components(rows,jobs,preview),
                         [dict(cmd='all'),dict(cmd='select',index=1),dict(cmd='toggle',index=1),dict(cmd='accept')])
        self.assertEqual(result,[{'p'},set()])
        self.assertEqual(events,[set(),{'p'},set()])

    def test_mcs_choice_and_distinct_warning_decisions(self):
        rows=[dict(key='A',parent=None,name='A'),dict(key='M',name='M',parent='A',object='mcs')]
        self.assertEqual(self.play(lambda: NEW.show_setup_folders(rows,mcs_mode=True),
                                   [dict(cmd='none'),dict(cmd='all'),dict(cmd='accept')]),[['mcs']])
        self.assertFalse(self.states[0]['ok'])
        for cmd, expected in [('accept',True),('no',False),('close',None),('multiple','multiple')]:
            self.assertEqual(self.play(lambda: NEW.show_warning_dialog('?',allow_multiple_mcs=True),
                                       [dict(cmd=cmd)]),expected)

    def test_native_fallback_is_separate_from_cancel(self):
        with patch.object(NEW, '_PANEL_ERROR','runtime unavailable'), \
             patch.object(NEW, '_native_warning_dialog', return_value=False) as prompt:
            self.assertIs(NEW.show_warning_dialog('?'),False)
            prompt.assert_called_once_with('?', '', False)

    def test_stall_and_gpu_restart_are_not_terminal(self):
        window = NEW.CardWindow(None, None, None)
        window.ready, window.mode = True, 'folders'
        for kind in (2, 2, 3, 4, 5, 6, 7, 8, 9):
            window.process_status(kind)
            self.assertIsNone(window.error)
        self.assertEqual(window.commands.qsize(), 1)
        window.command(dict(cmd='alive'))
        self.assertIsNone(window.stalled)
        for kind in (0, 1):
            window.error = None
            window.process_status(kind)
            self.assertIsInstance(window.error, RuntimeError)

    def test_repeated_viewer_loss_does_not_silently_reopen_native_menu(self):
        with patch.object(NEW, '_PANEL', None), patch.object(NEW, '_PANEL_ERROR', ''), \
             patch.object(NEW, '_PANEL_USED', False), patch.object(NEW, 'CardBridge') as create, \
             patch.object(NEW, '_native_warning_dialog') as native:
            create.return_value.shown = True
            create.return_value.prompt.side_effect = NEW.PanelUnavailable('broken')
            with self.assertRaisesRegex(NEW.PanelUnavailable, 'broken'):
                NEW.show_warning_dialog('?')
            self.assertEqual(create.call_count, 2)
            self.assertEqual(create.return_value.discard.call_count, 2)
            native.assert_not_called()


if __name__=='__main__':
    unittest.main()
