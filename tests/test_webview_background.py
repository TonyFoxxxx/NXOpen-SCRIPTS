"""Exercise the shared choice without changing the user profile or starting NX."""
from contextlib import nullcontext
import importlib.util
import json
from pathlib import Path
import sys
import unittest
from unittest.mock import Mock,patch

ROOT=Path(__file__).resolve().parents[1]
def journal(name):
    spec=importlib.util.spec_from_file_location(name,ROOT/'scripts'/(name+'.py'))
    mod=importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod

up=journal('NX_Update_Scripts')
card=journal('Setup_card')


class TestWebViewPreference(unittest.TestCase):
    def setUp(self):
        self.values={}
        self.reg=Mock(REG_DWORD=4)
        def key(parent,name,*args):
            return nullcontext(name)
        self.reg.OpenKey.side_effect=self.reg.CreateKeyEx.side_effect=key
        self.reg.SetValueEx.side_effect=lambda key,name,_,kind,data:self.values.update({(key,name):(data,kind)})
        self.reg.QueryValueEx.side_effect=lambda key,name:self.values.get((key,name),(None,None))
        for p in (patch.dict(sys.modules,winreg=self.reg),patch.object(up.os,'name','nt')):
            p.start()
            self.addCleanup(p.stop)

    def test_unknown_means_no_background_until_explicit_choice(self):
        self.assertEqual(up._wv_setting(),-1)
        self.assertEqual(card._wv_setting(),-1)
        self.assertEqual(up._wv_setting('1'),-1)
        self.assertEqual(card._wv_setting(1),-1)
        self.reg.SetValueEx.assert_not_called()

    def test_both_directions_and_denied_write(self):
        self.assertEqual(card._wv_setting(True),1)
        self.assertEqual(up._wv_setting(),1)
        self.assertEqual(up._wv_setting(False),0)
        self.assertEqual(card._wv_setting(),0)
        self.reg.SetValueEx.side_effect=PermissionError()
        self.assertEqual(up._wv_setting(True),-1)
        self.assertEqual(card._wv_setting(),0)
        self.values[(up._WV_KEY,up._WV_VALUE)]=(2,4)
        self.assertEqual(card._wv_setting(),-1)
        self.values[(up._WV_KEY,up._WV_VALUE)]=(1,1)
        self.assertEqual(up._wv_setting(),-1)

    def test_mutating_setting_does_not_touch_catalog(self):
        w=up.WebWindow(Mock(),None,'unused',session=Mock())
        w.ready=True;w.send=Mock()
        with patch.object(up,'_wv_retire_card') as retire:
            w.command(dict(cmd='wv',enabled=True))
            w.send.assert_called_once_with(dict(type='wvResult',choice=1))
            w.command(dict(cmd='wv',enabled=False))
            retire.assert_called_once()
            self.assertEqual(w.send.call_args.args[0]['choice'],0)
        self.assertFalse(w.session.mock_calls)
        self.assertFalse(w.job)

    def test_disabled_or_unconfirmed_viewer_exits_without_parking(self):
        for choice in [-1,0,1]:
            with self.subTest(choice=choice),patch.object(card,'_wv_setting',return_value=choice):
                bridge=object.__new__(card.CardBridge)
                bridge.host=Mock();bridge.send=Mock()
                bridge.close()
                if choice==1:
                    bridge.send.assert_called_once_with('park',wait=True)
                    bridge.host.stop.assert_not_called()
                else:
                    bridge.host.stop.assert_called_once()
                    bridge.send.assert_not_called()
                bridge.host.detach.assert_called_once()

    def test_stale_messages_cannot_change_card_choice(self):
        window=card.CardWindow(Mock(),None,Mock())
        window.mode='folders';window.screen='new';window.ready=True
        window.bridge.stopping.is_set.return_value=False
        window.bridge.out.empty.return_value=True
        window.send=Mock()
        window.commands.put(dict(cmd='wv',screen='old',enabled=True))
        window.dispatch_pending()
        self.reg.SetValueEx.assert_not_called()
        window.commands.put(dict(cmd='wv',screen='new',enabled=True))
        window.dispatch_pending()
        self.assertEqual(up._wv_setting(),1)
        window.send.assert_called_with(dict(type='wvResult',screen='new',choice=1))

    def test_standalone_journals_have_matching_settings_and_controller_ids(self):
        uptext=(ROOT/'scripts/NX_Update_Scripts.py').read_text(encoding='utf-8')
        blocks=[]
        for file in ('PATTERN_CURVE.cs','NX_Export_Current_View_To_DXF.cs','POSTPROCESSING_MENU.cs'):
            txt=(ROOT/'scripts'/file).read_text(encoding='utf-8')
            a=txt.index('        private static class WarmView')
            blocks.append(txt[a:txt.index('\n        }',a)])
            for text in (up._WV_KEY,up._WV_VALUE,'NX_SCRIPTS_WV2_1_',
                         'b96d755e-0319-4e92-a296-23436f46a1fc','4d00c0d1-9434-4eb6-8078-8697a560334f'):
                self.assertIn(text,blocks[-1])
                self.assertIn(text,uptext)
        self.assertEqual(len(set(blocks)),1)
        self.assertEqual(up._WV_KEY,card._WV_KEY)
        self.assertEqual(up._WV_VALUE,card._WV_VALUE)

    def test_notice_uses_identical_controls_in_each_menu(self):
        source=(ROOT/'scripts/POSTPROCESSING_MENU.cs').read_text(encoding='ascii')
        start=source.index('\n',source.index('private const string Document ='))+1
        end=source.index(';\n}',start)
        post=''.join(json.loads(line) for line in source[start:end].split(' +\n'))
        for html in (up.web_document().decode(),card.PANEL_HTML,post,*[
            (ROOT/'scripts'/f).read_text(encoding='utf-8-sig').replace('""','"')
            for f in ('NX_Export_Current_View_To_DXF.cs','PATTERN_CURVE.cs')]):
            self.assertIn('id="wv-keep" type="checkbox" checked',html)
            self.assertIn('Оставить WebView2 работать в фоне',html)
            self.assertIn('Для ускорения работы скрипта',html)
            self.assertIn('в оперативной памяти до выхода из NX',html)
            self.assertIn('Настройка общая для всех скриптов, которые поддерживают быстрый запуск.',html)
            self.assertNotIn('PATTERN_CURVE и DXF',html)
            self.assertIn('Продолжить',html)
            self.assertIn('Закрыть без сохранения',html)
