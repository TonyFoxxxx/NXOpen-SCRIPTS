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

    def test_only_catalog_names_appear_real_install_rescan_and_keep_ini(self):
        record=self.fx.add_script('First.py');record['release_date']='2026-12-09'
        other=self.root/'Mine.py';other.write_bytes(b'# private');before=self.ini.read_bytes()
        data=self.s.refresh();self.assertEqual([r['id'] for r in data['rows']],['First'])
        r=data['rows'][0];self.assertEqual((r['kind'],r['release_date'],r['checked']),('install','2026-12-09',False))
        pending,_=self.s.apply(data['epoch'],['First']);self.assertIsNone(pending)
        self.assertEqual(self.s.refresh()['rows'][0]['kind'],'current')
        self.assertEqual(self.ini.read_bytes(),before);self.assertEqual(other.read_bytes(),b'# private')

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
