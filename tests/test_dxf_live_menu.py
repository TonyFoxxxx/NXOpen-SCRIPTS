"""Run the actual embedded HTML, with only the NX message endpoint replaced for this test."""
import hashlib
import json
from pathlib import Path
import re
import shutil
import time
import unittest

ROOT = Path(__file__).resolve().parents[1]
try:
    from playwright.sync_api import sync_playwright
except ImportError:
    sync_playwright = None


def document():
    s = (ROOT / 'scripts/NX_Export_Current_View_To_DXF.cs').read_text(encoding='utf-8-sig')
    h = re.search(r'private const string LiveDocument=@"((?:[^"]|"")*)";', s, re.S).group(1).replace('""', '"')
    for key, value in {'NONCE': 'fixture', 'AUTHOR': 'by @Tony_Foxxx (TG)', 'VERSION': 'V1.17', 'TITLE': 'Экспорт DXF — V1.17'}.items():
        h = h.replace('@' + key + '@', value)
    return h


# Asymmetric wedge with a separate open curve. Geometry lives exclusively in the test.
def packet():
    pts = [-11, -6, 0, 9, -6, 0, 9, 6, 3, -11, 6, 3]
    return {'faces': [[1, 1, pts, [0, 1, 2, 0, 2, 3]]],
            'edges': [[2+i, pts[3*i:3*i+3]+pts[3*((i+1)%4):3*((i+1)%4)+3]] for i in range(4)]
                     + [[6, [-12, 8, 3, -3, 10, 4]]]}


MOCK = """
const sink=[],calls=[],events=[];window.historyLog=calls;window.fixtureState={taken:false};
const identity=[1,0,0,0,1,0,0,0,1], normal=[1,0,0,0,.9701425001453319,.24253562503633297,0,-.24253562503633297,.9701425001453319];
window.chrome=window.chrome||{};window.chrome.webview={
 addEventListener:(name,f)=>sink.push(f),
 postMessage:t=>{const [key,type,n,op,data]=String(t).split('|');if(type!=='live'){events.push(type);return;}
 calls.push([op,data]);
 let value=op==='init'?{name:'Деталь',file:'Деталь.prt',matrix:identity,years:[['R12','AC1009'],['2007','AC1021']]}:
 op==='begin'?1:op==='chunk'?PACKET:op==='end'?[]:op==='face'?normal:op==='snap'?(data.startsWith('0;')?identity:normal):
 op==='rule'?(data.startsWith('face;')?[2,3,4,5]:data.startsWith('outer;')?[2,3]:[Number(data.split(';')[1])]):
 op==='export'?(window.fixtureState.taken&&!data.endsWith(';yes')?{replace:'D:/DXF/Деталь.dxf'}:{accepted:true}):null;
 setTimeout(()=>sink.forEach(f=>f({data:'reply|'+key+'|'+n+'|'+JSON.stringify({value})})),0);}
};window.eventsSeen=events;
"""


class LiveMenuTests(unittest.TestCase):
    def test_reference_css_and_live_dom(self):
        h = document()
        css = h.split('<style>', 1)[1].split('/* The HWND is the reference', 1)[0]
        self.assertEqual(hashlib.sha256(css.encode()).hexdigest(), 'd995eb5a928735527cdd7912a397a3fdb1477d4ec915e3db81376e2b5bff71d0')
        self.assertEqual(re.findall(r'data-method="(\w+)"', h), ['face','curves','view'])
        self.assertNotRegex(h, 'Прижим|Учебная модель|groupFor\\(|экспортDemo|Файл DXF не создаётся|референс единого меню')
        self.assertIn('Каким способом вывести контур DXF?', h)

    @unittest.skipUnless(sync_playwright and (shutil.which('chromium') or shutil.which('chrome')), 'Chromium and Playwright required')
    def test_live_paths_and_keyboard_scope(self):
        with sync_playwright() as pw:
            browser = pw.chromium.launch(executable_path=shutil.which('chromium') or shutil.which('chrome'),args=['--no-sandbox'])
            for density in [1, 1.5]:
                with self.subTest(density=density):
                    pg = browser.new_page(viewport={'width':1064,'height':724},device_scale_factor=density)
                    errors=[]; pg.on('pageerror',lambda e: errors.append(str(e)))
                    pg.add_init_script(MOCK.replace('PACKET',json.dumps(packet())))
                    pg.route('https://fixture.invalid/menu',lambda route:route.fulfill(content_type='text/html',body=document()))
                    def until(expr,arg=None):
                        end=time.monotonic()+6
                        while time.monotonic()<end:
                            if pg.evaluate(expr,arg):return
                            pg.wait_for_timeout(30)
                        self.fail((expr,pg.locator('#note1').text_content(),pg.locator('#note2').text_content(),pg.evaluate('historyLog')))
                    def start():
                        pg.goto('https://fixture.invalid/menu')
                        until("document.querySelector('#legend')?.textContent==='Модель в текущем виде'")
                        until("document.querySelector('#drawing').width>300")
                    def click(q):pg.locator(q).click()
                    def present(q):return pg.locator(q).is_visible()
                    def viewbox():return pg.locator('#drawing').bounding_box()
                    def drag():
                        b=viewbox();x=b['x']+.5*b['width'];y=b['y']+.5*b['height'];pg.mouse.move(x,y);pg.mouse.down();pg.mouse.move(x+44,y+13,steps=6);pg.mouse.up()
                    def center():
                        pg.locator('#drawing').click()
                    def fires(op):return pg.evaluate("x=>historyLog.filter(c=>c[0]===x).map(c=>c[1])",op)
                    def waitfire(op,n):until("([op,n])=>historyLog.filter(c=>c[0]===op).length>=n",arg=[op,n])
                    start()
                    buttons=pg.locator('[data-method]').evaluate_all('(rows)=>rows.map(b=>[b.offsetWidth,b.getBoundingClientRect().top,b.getAttribute("aria-pressed")])')
                    self.assertEqual(len(set(b[0] for b in buttons)),1);self.assertEqual([b[2] for b in buttons],['false']*3)
                    self.assertTrue(buttons[0][1]<buttons[1][1]<buttons[2][1])
                    clicks=['[data-method=face]','[data-mode=visible]']
                    click(clicks[0]);drag();self.assertEqual(pg.locator('#pickCount1').inner_text(),'Грань не выбрана')
                    pg.locator('#drawing').press('F8');waitfire('snap',1);self.assertTrue(fires('snap')[0].startswith('0;'))
                    pg.wait_for_timeout(70);center();until("document.querySelector('#pickCount1').textContent==='Выбрана 1 грань'")
                    pg.locator('#drawing').press('F8');waitfire('snap',2);self.assertTrue(fires('snap')[1].startswith('1;'))
                    click('#pick1 [data-accept]');click(clicks[1]);until("document.activeElement.id==='filename'")
                    self.assertEqual(pg.locator('#filename').evaluate('el=>el.value.slice(el.selectionStart,el.selectionEnd)'), 'Деталь')
                    pg.locator('#filename').press('F8');self.assertEqual(len(fires('snap')),2)
                    click('#viewToggle');drag();click('#go');waitfire('export',1)
                    self.assertEqual(fires('export')[0].split(';')[4],'1,0,0,0,0.9701425001453319,0.24253562503633297,0,-0.24253562503633297,0.9701425001453319')
                    start();click('[data-method=curves]');click('#ruleBtn1');self.assertEqual(pg.locator('#ruleList1 .opt').count(),10)
                    click('#ruleList1 [data-index="4"]');center();until("document.querySelector('#pickCount1').textContent==='Выбрано: 4'")
                    click('#pick1 [data-accept]');self.assertTrue(present('#body3'));click('#fileEdit');click('#ruleBtn2');click('#ruleList2 [data-index="5"]');center()
                    until("document.querySelector('#pickCount2').textContent==='Выбрано: 2'");click('#pick2 [data-discard]');click('#head3')
                    self.assertIn('Выбрано: 4',pg.locator('#fileMode').inner_text())
                    click('#yearBtn');click('#yearList [data-index="0"]');click('#viewToggle');drag();click('#go');waitfire('export',1)
                    method,mode,face,edges,mat,year,_,_=fires('export')[0].split(';');self.assertEqual((method,mode,edges,year),('curves','selected','2,3,4,5','0'));self.assertNotEqual(mat,'1,0,0,0,1,0,0,0,1')
                    start();click('[data-method=view]');click('[data-mode=outer]');pg.locator('#filename').fill('NUL');self.assertTrue(pg.locator('#go').is_disabled())
                    pg.locator('#filename').fill('Деталь.dxf');pg.evaluate('fixtureState.taken=true');click('#go');pg.locator('#doneTitle').wait_for()
                    click('#backToFile');self.assertTrue(present('#body3'));click('#go');click('#again');waitfire('export',3)
                    self.assertTrue(fires('export')[-1].endswith(';yes'));until("eventsSeen.includes('accepted')");self.assertEqual(pg.evaluate("eventsSeen.filter(t=>t==='accepted').length"),1)
                    start();pg.set_viewport_size({'width':590,'height':440});click('[data-method=curves]')
                    self.assertTrue(pg.locator('#slot1 #drawing').count());click('#ruleBtn1');pg.keyboard.press('Escape')
                    self.assertFalse(present('#ruleList1'));self.assertTrue(present('#pick1'));pg.keyboard.press('Escape');self.assertFalse(present('#pick1'))
                    self.assertEqual(errors,[]);pg.close()
            browser.close()
