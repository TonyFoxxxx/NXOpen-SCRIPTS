"""Optional Chromium integration against the very HTML served from the release journal."""
import json, os, shutil, tempfile, threading, unittest
from pathlib import Path
from unittest.mock import Mock, patch
import test_updater as base
try:
    from playwright.sync_api import sync_playwright
except ImportError:
    sync_playwright=None

@unittest.skipUnless(sync_playwright,'Optional browser test: Playwright and Chromium')
class Browser(unittest.TestCase):
    def assert_live_palette(self, page):
        # Sample the rendered controls, not the swatch or the theme attribute:
        # the icon used to change while the large surfaces stayed lavender.
        surfaces = ['#app', '.bar', 'th', 'tr.current td', '.dock', '#apply',
                    '#filterUpdate', 'input:checked + .box', '.versions', '#appearance .dialogbar']
        page.locator('#accentOpen').click()
        def colors():
            return page.evaluate('ss => ss.map(s => getComputedStyle(document.querySelector(s)).backgroundColor)', surfaces)
        initial = colors()
        palettes = []
        for tone in ('green', 'orange', 'blue', 'neo'):
            page.locator(f'#swatches [data-color="{tone}"]').click()
            palettes.append(colors())
            self.assertEqual(page.locator('tr.current td').evaluate_all(
                'cells => new Set(cells.map(c => getComputedStyle(c).backgroundColor)).size'), 1)
            self.assertEqual(page.locator('tr.current td').first.evaluate(
                'cell => getComputedStyle(cell).boxShadow'), 'none')
        for selector, shades in zip(surfaces, zip(*palettes)):
            self.assertEqual(len(set(shades)), 4, selector)
        self.assertEqual(palettes[-1], initial)
        page.locator('#appearance [data-dismiss]').click()

    def assert_row_gestures(self, page, row):
        def highlighted():
            return page.locator('#rows tr.current').evaluate_all('rs => rs.map(r => r.dataset.id)')

        def point(name):
            box = row(name).locator('.rowname').bounding_box()
            return box['x'] + 12, box['y'] + box['height'] / 2

        # Reverse the drag before releasing. Cross both installed and uninstalled
        # rows without changing the proposed installation or selecting file text.
        page.mouse.move(*point('Current'))
        page.mouse.down()
        page.mouse.move(*point('First'), steps=4)
        page.wait_for_selector('#rows tr.current[data-id="First"]', timeout=2000)
        self.assertEqual(highlighted(), ['First', 'OldManual', 'New', 'Current'])
        page.mouse.move(*point('New'))
        page.mouse.up()
        self.assertEqual(highlighted(), ['New', 'Current'])
        self.assertEqual(page.locator('#rows tr.current').evaluate_all(
            'rs => rs.map(r => getComputedStyle(r).outlineStyle)'), ['none', 'none'])
        self.assertEqual(page.locator('#detailBody h2').inner_text(), 'New')
        self.assertEqual(page.evaluate('getSelection().toString()'), '')
        row('First').locator('.rowname').click(modifiers=['Control'])
        self.assertEqual(highlighted(), ['First', 'New', 'Current'])
        row('OldManual').locator('.rowname').click(modifiers=['Shift'])
        self.assertEqual(highlighted(), ['First', 'OldManual'])
        page.keyboard.press('Shift+ArrowDown')
        self.assertEqual(highlighted(), ['First', 'OldManual', 'New'])
        self.assertNotEqual(row('New').evaluate('r => getComputedStyle(r).outlineStyle'), 'none')
        self.assertEqual(page.locator('#rows input:checked').count(), 1)
        self.assertTrue(row('First').locator('input').is_checked())

    def assert_group_checks(self, page, row):
        def checked():
            return page.locator('#rows tr:has(input:checked)').evaluate_all('rs => rs.map(r => r.dataset.id)')

        def highlighted():
            return page.locator('#rows tr.current').evaluate_all('rs => rs.map(r => r.dataset.id)')

        # The range survived sorting. It contains a checked update, an unchecked
        # manual update and a new installation. Click away from the focused row.
        group = ['First', 'New', 'OldManual']
        row('OldManual').locator('input').click()
        self.assertEqual(checked(), ['First', 'OldManual'])
        self.assertEqual(highlighted(), group)
        self.assertEqual(page.locator('#breakdown').inner_text(), 'Обновить: 2 · Установить: 0')
        page.locator('#apply').click()
        self.assertEqual(page.locator('#review li').count(), 2)
        self.assertIn('OldManual', page.locator('#review').inner_text())
        page.locator('#confirm [data-dismiss]').click()

        row('First').locator('input').click()
        self.assertEqual(checked(), [])
        self.assertTrue(page.locator('#apply').is_disabled())
        self.assertEqual(highlighted(), group)
        row('First').locator('input').click()
        self.assertEqual(checked(), ['First', 'OldManual'])
        self.assertEqual(highlighted(), group)

        # Removing a row with Ctrl must exclude it from the next checkbox change.
        row('First').locator('.rowname').click(modifiers=['Control'])
        row('OldManual').locator('input').click()
        self.assertEqual(checked(), ['First'])
        self.assertEqual(highlighted(), ['New', 'OldManual'])

    def test_r10_selection_dates_resize_retry_confirm_and_disk_install(self):
        fx=base.UpdaterTests();fx.setUp();self.addCleanup(fx.doCleanups);u=base.u
        ini=fx.root/'NX_Update_Scripts.ini';ini.write_text('[Paths]\nworking_folder='+str(fx.root))
        names=('First','OldManual','New','Current')
        for i,k in enumerate(names):
            e=fx.add_script(k+'.py','V1.10');e.update(name=k,release_date=('2026-12-09','2026-11-01','2026-12-08','bad')[i])
            if k!='New':(fx.root/e['file']).write_bytes((base.source('V1.02') if k=='OldManual' else u.pack_script(base.source(e['version'] if k=='Current' else 'V1.09'),e['file'])))
        session=u.CatalogSession(str(fx.root/'NX_Update_Scripts.py'),threading.Event(),fx.fetch)
        host=u.WebWindow(Mock(),None,session.path,session);out=[];host.send=out.append
        session.fetch=Mock(side_effect=OSError('offline'))
        with patch.object(host,'start_web'):
            host.start()
        f=fx.root/'panel.html';f.write_bytes(host.html)
        with sync_playwright() as pw:
            exe=os.environ.get('NX_UPDATER_CHROME') or (pw.chromium.executable_path if Path(pw.chromium.executable_path).is_file() else None)
            if not exe:self.skipTest('Set NX_UPDATER_CHROME to a Chromium executable')
            br=pw.chromium.launch(executable_path=exe)
            page=br.new_page(offline=True,viewport={'width':1240,'height':784});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
            page.add_init_script("""window.sent=[];window.chrome=window.chrome||{};window.chrome.webview={postMessage(s){sent.push(JSON.parse(s))},addEventListener(k,fn){window.deliver=m=>fn({data:m})}}""")
            page.goto(f.as_uri());page.evaluate('document.fonts.ready')
            def cycle():
                for m in page.evaluate('sent.splice(0)'):host.command(m)
                while host.job:
                    result=host.events.get(timeout=8);host.finish_job(*result)
                while out:page.evaluate('m=>deliver(m)',out.pop(0))
            cycle()
            self.assertTrue(page.locator('#report').is_visible());page.locator('#report [data-dismiss]').click()
            session.fetch=fx.fetch;page.locator('#retry').click();cycle()
            rows=page.locator('#rows tr');self.assertEqual(rows.count(),4)
            row=lambda k:page.locator(f'#rows tr[data-id="{k}"]')
            self.assertTrue(row('First').locator('input').is_checked());self.assertFalse(row('OldManual').locator('input').is_checked())
            row('Current').locator('.rowname').click();self.assertEqual(page.locator('#detailBody h2').inner_text(),'Current')
            self.assertEqual(row('Current').locator('td').evaluate_all('(t)=>new Set(t.map(x=>getComputedStyle(x).backgroundColor)).size'),1)
            self.assertEqual(row('Current').locator('td').first.evaluate(
                'e=>[getComputedStyle(e).backgroundColor,getComputedStyle(e).boxShadow]'),['rgb(237, 234, 250)','none'])
            self.assert_row_gestures(page, row)
            page.locator('[data-sort="release_date"]').click();self.assertEqual(rows.last.get_attribute('data-id'),'Current')
            self.assertEqual(page.locator('#rows tr.current').evaluate_all('rs => rs.map(r => r.dataset.id)'),
                             ['First', 'New', 'OldManual'])
            self.assert_group_checks(page, row)
            self.assertEqual(rows.first.get_attribute('data-id'),'First');page.locator('[data-sort="release_date"]').click()
            self.assertEqual(rows.first.get_attribute('data-id'),'OldManual')
            page.locator('#filterUpdate').click();self.assertEqual(rows.count(),2)
            self.assert_live_palette(page)
            self.assertEqual(page.locator('#filterUpdate').get_attribute('aria-pressed'),'true')
            self.assertTrue(row('First').locator('input').is_checked())
            page.locator('#filterNew').click();self.assertEqual(rows.count(),1);row('New').locator('.rowname').dblclick()
            self.assertTrue(row('New').locator('input').is_checked());self.assertIn('Скрыто: 1',page.locator('#breakdown').inner_text())
            page.locator('#apply').click();self.assertEqual(page.locator('#review li').count(),2)
            page.locator('#confirm [data-dismiss]').click();self.assertFalse((fx.root/'New.py').exists())
            page.locator('#apply').click();page.locator('#commit').click();cycle()
            self.assertTrue((fx.root/'New.py').is_file());self.assertTrue(page.locator('#apply').is_disabled());self.assertEqual(rows.count(),0)
            page.locator('#filterNew').click();self.assertEqual(rows.count(),4)
            for width,height in ((390,650),(1280,820),(640,490),(1240,784)):
                page.set_viewport_size(dict(width=width,height=height))
                self.assertTrue(page.locator('#apply').is_visible());self.assertTrue(row('New').locator('time').is_visible())
                self.assertLessEqual(page.evaluate('document.documentElement.scrollWidth-innerWidth'),1)
            # Native selection is the only part stubbed. Use the production bridge,
            # INI writer, scan, confirmation and disk installation on both roots.
            folder=fx.root/'Новая папка для скриптов и операций NX';folder.mkdir()
            row('OldManual').locator('.rowname').dblclick()
            page.locator('#filterUpdate').click()
            page.get_by_role('button',name='Настройки',exact=True).click()
            self.assertEqual(page.locator('#folderPath').inner_text(),str(fx.root))
            with patch.object(u,'choose_working_folder',side_effect=['',str(folder)]):
                page.locator('#pickFolder').click();cycle()
                self.assertTrue(row('OldManual').locator('input').is_checked())
                self.assertEqual(page.locator('#folderPath').inner_text(),str(fx.root))
                page.locator('#pickFolder').click();cycle()
            self.assertFalse(page.locator('#appearance').is_visible())
            self.assertEqual(rows.count(),4);self.assertEqual(page.locator('#nNew').inner_text(),'4')
            self.assertEqual(page.locator('#rows input:checked').count(),0)
            self.assertEqual(u.load_settings(session.path)['working_folder'],str(folder))
            page.locator('#accentOpen').click()
            page.set_viewport_size(dict(width=355,height=488))
            self.assertEqual(page.locator('#folderPath').inner_text(),str(folder))
            self.assertTrue(page.locator('#appearance').evaluate('e=>e.scrollWidth<=e.clientWidth'))
            page.locator('#appearance [data-dismiss]').click()
            page.set_viewport_size(dict(width=1240,height=784))
            row('OldManual').locator('.rowname').dblclick();page.locator('#apply').click()
            self.assertIn(str(folder),page.locator('#confirmPath').inner_text())
            page.locator('#commit').click();cycle()
            self.assertTrue((folder/'OldManual.py').exists())
            self.assertEqual((fx.root/'OldManual.py').read_bytes(),base.source('V1.02'))
            (folder/'OldManual.py').unlink();folder.rmdir()
            host.start_job('scan',session.refresh);cycle()
            self.assertTrue(page.locator('#pickMissing').is_visible())
            self.assertFalse(page.locator('#report').is_visible())
            with patch.object(u,'choose_working_folder',return_value=str(fx.root)):
                page.locator('#pickMissing').click();cycle()
            self.assertEqual(rows.count(),4)
            self.assertEqual(page.locator('#nNew').inner_text(),'0')
            self.assertFalse(errors,errors)
            self.assertEqual(page.evaluate("Array.from(document.fonts,x=>x.status)"),['loaded','loaded'])
            br.close()

if __name__=='__main__':unittest.main()
