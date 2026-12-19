"""R10 release: real journal actions against disposable directories, no network or NX."""
import ctypes
import hashlib
import json
import os
from pathlib import Path
import tempfile
import threading
import unittest
from unittest.mock import patch, Mock
import test_updater as base
u=base.u

class SessionTests(unittest.TestCase):
    def setUp(self):
        self.fx=base.UpdaterTests();self.fx.setUp();self.addCleanup(self.fx.doCleanups)
        self.root=self.fx.root; self.journal=self.root/'NX_Update_Scripts.py'
        self.ini=self.root/'NX_Update_Scripts.ini'
        self.ini.write_text('[Paths]\nworking_folder='+str(self.root)+'\n[Personal]\nkeep=unchanged\n')
        self.s=u.CatalogSession(str(self.journal),threading.Event(),self.fx.fetch)

    def test_first_scan_and_page_handshake_in_either_order(self):
        self.fx.add_script('First.py')
        for early,offline in ((True,False),(True,True),(False,False),(False,True)):
            with self.subTest(scan_first=early,offline=offline):
                entered,go=threading.Event(),threading.Event()
                def fetch(*args):
                    entered.set()
                    if not go.wait(5):raise TimeoutError('test gate')
                    if offline:raise OSError('offline')
                    return self.fx.fetch(*args)
                host=u.WebWindow(Mock(),None,str(self.journal))
                host.session.fetch=Mock(side_effect=fetch)
                out=[];host.send=out.append
                with patch.object(host,'start_web'):
                    host.start()
                try:
                    self.assertTrue(entered.wait(3))
                    if early:
                        go.set();host.thread.join(3)
                        self.assertFalse(host.thread.is_alive())
                    host.dispatch_pending()
                    self.assertFalse(out)
                    host.commands.put({'cmd':'ready'});host.dispatch_pending()
                    if not early:
                        self.assertEqual(host.phase,'loading')
                        go.set();host.thread.join(3)
                    host.commands.put({'cmd':'ready'});host.dispatch_pending()
                    host.session.fetch.assert_called_once()
                    self.assertEqual([x['phase'] for x in out if x['type']=='state'],
                                     ['error' if offline else 'ready'])
                    if offline:self.assertIn('offline',out[-1]['text'])
                    else:self.assertEqual(out[-1]['rows'][0]['id'],'First')
                finally:
                    go.set();host.thread.join(4)

    def test_fast_catalog_match_preserves_manual_and_conflicting_versions(self):
        self.fx.add_script('First.py')
        target=self.root/'First.py'
        for data in (base.source(),u.pack_script(base.source(),target.name)):
            target.write_bytes(data)
            with patch.object(u,'version_declarations',side_effect=AssertionError('reparsed published source')):
                self.assertEqual(self.s.refresh()['rows'][0]['kind'],'current')
        target.write_bytes(data.replace(b'SCRIPT_VERSION = "V1.10"',b'SCRIPT_VERSION = "V1.09"'))
        conflict=self.s.refresh()['rows'][0]
        self.assertEqual(conflict['kind'],'blocked')
        self.assertIn('Разные версии',conflict['reason'])
        target.write_bytes(data.replace(b'SCRIPT_VERSION =',b'SCRIPT_VERSION  ='))
        changed=self.s.refresh()['rows'][0]
        self.assertEqual(changed['kind'],'manual')
        self.assertFalse(changed['checked'])

    @unittest.skipUnless(os.name=='nt','Windows private desktop')
    def test_native_startup_is_painted_before_webview_and_early_close_stops(self):
        api=u._Windows();host=u.WebWindow(api,None,str(self.journal),self.s)
        with patch.object(api,'paint_start',wraps=api.paint_start) as paint:
            def before_web():
                self.assertTrue(api.IsWindowVisible(host.hwnd))
                self.assertGreater(paint.call_count,0)
                api.SendMessageW(host.hwnd,0x100,27,0)  # Escape while the browser is not ready
            with patch.object(host,'start_web',side_effect=before_web):
                self.assertIsNone(host.run())
        self.assertTrue(host.closed)
        self.assertIsNone(host.thread)
        self.assertFalse(api.IsWindow(host.hwnd))

    def test_only_catalog_names_appear_real_install_rescan_and_keep_ini(self):
        record=self.fx.add_script('First.py');record['release_date']='2026-12-09'
        other=self.root/'Mine.py';other.write_bytes(b'# private');before=self.ini.read_bytes()
        data=self.s.refresh();self.assertEqual([r['id'] for r in data['rows']],['First'])
        r=data['rows'][0];self.assertEqual((r['kind'],r['release_date'],r['checked']),('install','2026-12-09',False))
        pending,_=self.s.apply(data['epoch'],['First']);self.assertIsNone(pending)
        self.assertEqual(self.s.refresh()['rows'][0]['kind'],'current')
        self.assertEqual(self.ini.read_bytes(),before);self.assertEqual(other.read_bytes(),b'# private')

    def test_switch_reloads_existing_paths_invalidates_selection_and_keeps_self_at_launch_path(self):
        self.fx.add_script('First.py',version='V1.10')
        self.fx.add_script(self.journal.name,version='V1.22')
        self.journal.write_bytes(base.source('V1.21'))
        old=self.root/'First.py';old.write_bytes(base.source('V1.03'))
        new=self.root/'Другие скрипты';new.mkdir()
        data=self.s.refresh()
        self.assertTrue(self.s.change_folder(str(new)))
        with self.assertRaises(ValueError):self.s.apply(data['epoch'],['First'])
        state=self.s.refresh();rows={r['id']:r for r in state['rows']}
        self.assertEqual(rows['First']['kind'],'install')
        self.assertFalse(rows['First']['checked'])
        self.assertTrue(rows['NX_Update_Scripts']['self'])
        self.assertEqual(rows['NX_Update_Scripts']['target'],str(self.journal))
        pending,_=self.s.apply(state['epoch'],['First','NX_Update_Scripts'])
        self.assertEqual(pending['path'],str(self.journal))
        self.assertEqual(self.journal.read_bytes(),base.source('V1.21'))
        self.assertEqual(old.read_bytes(),base.source('V1.03'))
        self.assertEqual(list(new.iterdir()),[new/'First.py'])
        self.assertEqual(u.load_settings(str(self.journal))['working_folder'],str(new))
        self.assertTrue(self.s.change_folder(str(self.root)))
        self.assertEqual(next(r for r in self.s.refresh()['rows'] if r['id']=='First')['installed'],'V1.03')

    def test_folder_picker_preserves_legacy_encoding_comments_and_unrelated_ini_bytes(self):
        folder=self.root/'Станок 201';folder.mkdir()
        legacy=self.root/u.LEGACY_CONFIG_FILENAME;self.ini.unlink()
        for codec in ('utf-8-sig','cp1251','utf-16'):
            with self.subTest(encoding=codec):
                text='; Настройки\r\n[PATHS]\r\nWorking_Folder = .\r\nupdate_folder=remote\r\n[Personal]\r\nworking_folder=keep\r\n; Не удалять'
                legacy.write_bytes(text.encode(codec))
                self.s.settings=None
                self.assertTrue(self.s.change_folder(str(folder)))
                self.assertEqual(legacy.read_bytes(),text.replace(' = .',' = '+str(folder)).encode(codec))
                self.assertFalse(self.ini.exists())
                self.assertFalse(self.s.change_folder(str(folder)))

    def test_missing_folder_repair_without_probe_files_or_catalog_access(self):
        self.fx.add_script('First.py')
        self.ini.unlink();new=self.root/'Теперь доступно';new.mkdir()
        with patch.object(u,'DEFAULT_WORKING_FOLDER',str(self.root/'missing')):
            with self.assertRaises(u.WorkingFolderError):self.s.refresh()
            self.assertEqual(self.fx.calls,[])
            self.assertFalse(self.ini.exists())
            self.assertTrue(self.s.change_folder(str(new)))
        self.assertEqual(self.s.refresh()['workingFolder'],str(new))
        self.assertEqual(list(new.iterdir()),[])
        self.assertEqual(set(self.root.iterdir()),{new,self.ini})
        for ini in ('[Paths]\nworking_folder=\n','[Paths]\nupdate_folder=offline\n','[Other]\nkeep=1'):
            self.ini.write_bytes(ini.encode())
            with self.assertRaises(u.WorkingFolderError):self.s.refresh()
            self.s.change_folder(str(new))
            self.assertEqual(u.load_settings(str(self.journal))['working_folder'],str(new))

    def test_picker_cancel_invalid_destination_and_stale_ini_leave_files_untouched(self):
        self.fx.add_script('First.py')
        data=self.s.refresh();before=self.ini.read_bytes()
        host=u.WebWindow(Mock(),None,str(self.journal),session=self.s)
        host.ready=True;host.phase='ready';host.send=Mock()
        with patch.object(u,'choose_working_folder',return_value='') as picker:
            host.command({'cmd':'chooseFolder','path':str(self.root/'untrusted')})
            picker.assert_not_called()
            host.command({'cmd':'chooseFolder'})
            picker.assert_called_once_with(host.a,None,str(self.root))
        self.assertFalse(host.job)
        self.assertEqual(data['epoch'],self.s.epoch)
        with self.assertRaises(u.WorkingFolderError):self.s.change_folder(str(self.ini))
        with self.assertRaises(u.WorkingFolderError):self.s.change_folder(str(self.root/'missing'))
        self.assertEqual(self.ini.read_bytes(),before)
        second=self.root/'second';second.mkdir()
        self.ini.write_bytes(before+b'\n; manual edit\n')
        with self.assertRaisesRegex(ValueError,'INI'):self.s.change_folder(str(second))
        self.assertEqual(self.ini.read_bytes(),before+b'\n; manual edit\n')
        self.assertFalse(list(self.root.rglob('*.pending')))

    @unittest.skipUnless(os.name=='nt','Windows Shell dialog on the runner private desktop')
    def test_windows_folder_picker_uses_real_shell_and_does_not_create_a_probe(self):
        api=u._Windows();u.checked(api.CoInitializeEx(None,2))
        try:
            before=set(self.root.iterdir())
            u.check_working_folder(str(self.root),require_write=True)
            with u._folder_dialog(api,str(self.root)) as picker:
                flags=u.U32()
                u._shell_check(u.com(picker,10,u.I,[ctypes.POINTER(u.U32)],ctypes.byref(flags)))
                self.assertEqual(flags.value & 0x68,0x68)
            self.assertEqual(set(self.root.iterdir()),before)
        finally:api.CoUninitialize()

    def test_queue_rejects_local_change_duplicate_unknown_removed_or_stale_id(self):
        a=self.fx.add_script('First.py');self.fx.add_script('Second.py')
        first=self.root/a['file'];first.write_bytes(u.pack_script(base.source('V1'),a['file']))
        s=self.s.refresh();self.assertTrue(s['rows'][-1]['checked'])
        for bad in (['First','First'],['../Mine'],[],[17]):
            with self.assertRaises(ValueError):self.s.apply(s['epoch'],bad)
        with self.assertRaises(ValueError):self.s.apply(s['epoch']-1,['First'])
        first.write_bytes(b'local edits')
        with self.assertRaisesRegex(ValueError,'изменился'):self.s.apply(s['epoch'],['First','Second'])
        self.assertFalse((self.root/'Second.py').exists())
        r=next(r for r in self.s.refresh()['rows'] if r['id']=='First');self.assertEqual((r['kind'],r['checked']),('manual',False))
        self.fx.manifest['scripts'].remove(a)
        with self.assertRaisesRegex(ValueError,'изменился'):self.s.apply(self.s.epoch,['First'])
        self.assertEqual(first.read_bytes(),b'local edits')

    def test_catalog_backed_folder_excludes_private_sources_and_dates_other_versions(self):
        e=self.fx.add_script('Known.py','V1.10');e['release_date']='2026-12-09'
        folder=self.root/'releases';folder.mkdir()
        self.ini.write_text('[Paths]\nworking_folder='+str(self.root)+'\nupdate_folder='+str(folder)+'\n[Source]\ntype=folder\n')
        (folder/'Known_V1.09.py').write_bytes(base.source('V1.09'));(folder/'Private.py').write_bytes(base.source('V1'))
        d=self.s.refresh();self.assertEqual([(r['id'],r['release_date']) for r in d['rows']],[('Known','')])
        self.s.apply(d['epoch'],['Known']);self.assertFalse((self.root/'Private.py').exists())
        self.s.fetch=Mock(side_effect=OSError('unavailable'))
        with self.assertRaises(OSError):self.s.refresh()
        self.assertFalse(self.s.rows)

    def test_self_replaced_only_after_close_phase(self):
        self.fx.add_script(self.journal.name,version='V1.21')
        self.journal.write_bytes(base.source('V1.20'));before=self.journal.read_bytes()
        d=self.s.refresh();r=d['rows'][0];self.assertTrue(r['self']);self.assertFalse(r['checked'])
        pending,rows=self.s.apply(d['epoch'],[r['id']])
        self.assertEqual(self.journal.read_bytes(),before)
        u.commit_jobs([pending]);self.assertEqual(u.internal_info(self.journal.name,self.journal.read_bytes())['label'],'V1.21')

    def test_date_and_release_renderer_use_real_host_metadata(self):
        for x in [None,4,'2026-02-29','2026-12-9','draft','']:
            self.assertEqual(u._public_date(x),'')
        self.assertEqual(u._public_date('2028-02-29'),'2028-02-29')
        page=u.web_document().decode()
        self.assertIn('font-src data:',page);self.assertIn(u.SCRIPT_VERSION,page);self.assertIn(u.SCRIPT_AUTHOR,page)
        self.assertNotIn('Демо без установки',page);self.assertNotIn('NX_Setup_Prototype.py',page)
        self.assertNotIn('Вернуться к макету',page)
        import re,base64
        js=re.search(r'<script>(.*?)</script>',page,re.S)[1]
        self.assertIn(base64.b64encode(hashlib.sha256(js.encode()).digest()).decode(),page)
        self.assertEqual(page.count('@font-face'),2)

    def test_number_setup_deferred_after_install_keeps_history(self):
        notice=self.fx.add_script('NX_Number_Program_Folders.cs',config=True,numbering=True)
        d=self.s.refresh();pending,rows=self.s.apply(d['epoch'],[notice['id']])
        host=u.WebWindow(Mock(),None,str(self.journal),session=self.s);events=[]
        host.send=events.append;host.start_job=Mock()
        host.finish_job('apply',(pending,rows),None)
        self.assertEqual(events[-1]['type'],'number')
        host.ready=True;host.command({'cmd':'deferNumber'})
        self.assertTrue((self.root/notice['file']).exists());self.assertFalse(list(self.root.glob('*.xlsx')))
        self.assertTrue(any(x.get('type')=='report' for x in events))

    @unittest.skipUnless(os.name=='nt' and ctypes.sizeof(ctypes.c_void_p)==8,'Windows x64 loader/COM stream')
    def test_real_bundled_loader_and_html_memory_stream(self):
        import _ctypes
        api=u._Windows()
        with patch.dict(os.environ,{'LOCALAPPDATA':str(self.root)}):
            dll,create,profile=api.loader()
            try:
                self.assertEqual(Path(profile).relative_to(self.root).as_posix(),'NXOpen-Scripts/DXF/WebView2')
                self.assertEqual(u.digest(Path(dll._name).read_bytes()),u.LOADER_HASH)
                self.assertTrue(create)
            finally:
                del create
                _ctypes.FreeLibrary(dll._handle)
        data=u.web_document();buf=ctypes.create_string_buffer(data)
        stream=api.SHCreateMemStream(buf,len(data));self.assertTrue(stream)
        try:
            out=ctypes.create_string_buffer(len(data));n=u.U32()
            u.checked(u.com(stream,3,u.I,[u.P,u.U32,ctypes.POINTER(u.U32)],out,len(data),ctypes.byref(n)))
            self.assertEqual(n.value,len(data));self.assertEqual(out.raw,data)
        finally:u.release(stream)

    @unittest.skipUnless(os.name=='nt','Win64 COM ABI')
    def test_callback_query_interface_addref_release_and_late_completion(self):
        import uuid
        calls=[];cb=u._ComCallback('environment',lambda hr,env:calls.append((hr,env)),self.fail)
        ident=ctypes.create_string_buffer(uuid.UUID(u._WV_IIDS['environment']).bytes_le);result=u.P()
        self.assertEqual(u.com(cb.address,0,u.I,[u.P,u.PP],ident,ctypes.byref(result)),0)
        u.release(cb.address);self.assertEqual(u.com(result,3,u.I,[u.I,u.P],0,99),0)
        self.assertEqual(calls,[(0,99)]);u.release(result);self.assertEqual(cb.refs,0)

if __name__=='__main__':unittest.main()
