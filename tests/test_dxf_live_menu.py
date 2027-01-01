"""Run the actual embedded HTML, with only the NX message endpoint replaced for this test."""
import hashlib
import math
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
    version = re.search(r'private const string SCRIPT_VERSION = "([^"]+)";', s).group(1)
    for key, value in {'NONCE': 'fixture', 'AUTHOR': 'by @Tony_Foxxx (TG)', 'VERSION': version, 'TITLE': 'Экспорт DXF — '+version}.items():
        h = h.replace('@' + key + '@', value)
    return h


# Asymmetric wedge with a separate open curve. Geometry lives exclusively in the test.
def packet():
    pts = [-11, -6, 0, 9, -6, 0, 9, 6, 3, -11, 6, 3]
    hole = [v for i in range(33) for v in (2*math.cos(math.pi*i/16), 2*math.sin(math.pi*i/16), 1.5+.5*math.sin(math.pi*i/16))]
    return {'faces': [[1, 1, pts, [0, 1, 2, 0, 2, 3]]],
            'edges': [[2+i, pts[3*i:3*i+3]+pts[3*((i+1)%4):3*((i+1)%4)+3], 1] for i in range(4)]
                     + [[6, [-12, 8, 3, -3, 10, 4]], [8, hole, 1]]}


MOCK = """
const sink=[],calls=[],events=[];window.historyLog=calls;window.receipts=[];window.picks=[];window.fixtureState={taken:false};
const identity=[1,0,0,0,1,0,0,0,1], normal=[1,0,0,0,.9701425001453319,.24253562503633297,0,-.24253562503633297,.9701425001453319];
window.chrome=window.chrome||{};window.chrome.webview={
 addEventListener:(name,f)=>sink.push(f),
 postMessage:t=>{const [key,type,n,op,data]=String(t).split('|');if(type==='faceReady'){window.receipts.push([n,document.querySelector('.window').inert]);return;}
 if(op==='pickFace')window.picks.push([n,false]);
 if(type!=='live'){events.push(type==='size'?'size|'+n:type);return;}
 calls.push([op,data]);
 let value=op==='init'?{name:'Деталь',file:'Деталь.prt',matrix:identity,years:[['R12','AC1009'],['2007','AC1021']]}:
 op==='begin'?1:op==='chunk'?PACKET:op==='end'?(window.fixtureState.pre||[]):op==='pickFace'?(window.fixtureState.cancelFace?null:data==='projection'?{id:window.fixtureState.faceID||1,matrix:normal,perimeter:[2,3,4,5],allEdges:window.fixtureState.faceID===7?[2,3,4,5]:[2,3,4,5,8]}:data==='outer'?[2,3]:[2,3,4,5]):op==='snap'?(data.startsWith('0;')?identity:normal):
 op==='rule'?(data.startsWith('tangent;')?[2,3]:data.startsWith('face;')?[2,3,4,5]:data.startsWith('outer;')?[2,3]:[Number(data.split(';')[1])]):
 op==='export'?(window.fixtureState.taken&&!data.endsWith(';yes')?{replace:'D:/DXF/Деталь.dxf'}:{accepted:true}):null;
 setTimeout(()=>sink.forEach(f=>f({data:'reply|'+key+'|'+n+'|'+JSON.stringify(op==='pickFace'&&window.fixtureState.failFace?{error:'NX: грань недоступна'}:{value})})),op==='pickFace'?(window.fixtureState.pickDelay||0):0);}
};window.eventsSeen=events;
"""


class LiveMenuTests(unittest.TestCase):
    def test_reference_css_and_live_dom(self):
        h = document()
        css = h.split('<style>', 1)[1].split('/* The HWND is the reference', 1)[0]
        self.assertEqual(hashlib.sha256(css.encode()).hexdigest(), 'd995eb5a928735527cdd7912a397a3fdb1477d4ec915e3db81376e2b5bff71d0')
        self.assertEqual(re.findall(r'data-method="(\w+)"', h), ['face','curves','view'])
        self.assertNotRegex(h, 'Прижим|Учебная модель|groupFor\\(|экспортDemo|Файл DXF не создаётся|референс единого меню')
        self.assertNotIn('SmartBook Neo',h)
        self.assertIn('Что вывести в DXF?', h)
        self.assertEqual(re.findall(r'data-mode="(\w+)"', h), ['faceOuter','faceAll','visible','outer'])
        self.assertIn('Все рёбра грани',h)
        self.assertIn('Внешний контур грани',h)
        self.assertNotIn('id="pick1"',h)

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
                        bounds=pg.locator('.window').evaluate("(e)=>{const r=e.getBoundingClientRect(),s=getComputedStyle(e);return [r.left,r.top,innerWidth-r.right,innerHeight-r.bottom,s.borderTopWidth,s.borderRadius,s.boxShadow]}")
                        self.assertEqual(bounds,[0,0,0,0,'0px','0px','none'])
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
                    clicks=['[data-method=face]','[data-mode=faceAll]']
                    center();pg.locator('#drawing').press('F8');waitfire('snap',1);self.assertTrue(fires('snap')[0].startswith('0;'))
                    pg.evaluate('fixtureState.cancelFace=true');click(clicks[0]);waitfire('pickFace',1)
                    until("document.querySelector('#note1').textContent.includes('отменён')")
                    self.assertEqual(pg.locator('[data-method=face]').get_attribute('aria-pressed'),'false')
                    pg.evaluate('fixtureState.cancelFace=false;fixtureState.pickDelay=60');click(clicks[0]);waitfire('pickFace',2)
                    until("!document.querySelector('#body2').hidden")
                    self.assertEqual(fires('pickFace'),['projection','projection'])
                    pg.locator('#drawing').press('F8');waitfire('snap',2);self.assertTrue(fires('snap')[1].startswith('1;'))
                    self.assertEqual(pg.locator('[data-mode]:visible').evaluate_all('bs=>bs.map(b=>b.dataset.mode)'),['faceOuter','faceAll'])
                    self.assertEqual(pg.locator('#faceOuterCount').inner_text(),'4 ребра')
                    self.assertEqual(pg.locator('#faceAllCount').inner_text(),'5 рёбер')
                    click(clicks[1]);until("document.activeElement.id==='filename'")
                    self.assertEqual(pg.locator('#filename').evaluate('el=>el.value.slice(el.selectionStart,el.selectionEnd)'), 'Деталь')
                    pg.locator('#filename').press('F8');self.assertEqual(len(fires('snap')),2)
                    pg.locator('#filename').fill('Фланец_12');click('#yearBtn');click('#yearList [data-index="0"]');click('#head2')
                    pg.evaluate('fixtureState.cancelFace=true');click('#repickFace')
                    until("document.querySelector('#note2').textContent.includes('Прежняя грань сохранена')")
                    pg.evaluate('fixtureState.cancelFace=false;fixtureState.failFace=true');click('#repickFace')
                    until("document.querySelector('#note2').textContent.includes('недоступна')")
                    self.assertEqual(pg.evaluate('picks.length'),4)
                    self.assertEqual(pg.evaluate('receipts'),pg.evaluate('picks'))  # unlocked on cancel, success, retry and error
                    self.assertTrue(present('#copyLiveError'));pg.evaluate('fixtureState.failFace=false')
                    click('#head3');self.assertEqual(pg.locator('#filename').input_value(),'Фланец_12');self.assertIn('R12',pg.locator('#yearVal').inner_text())
                    click('#viewToggle');drag();click('#go');waitfire('export',1)
                    self.assertEqual(fires('export')[0].split(';')[:4],['face','faceAll','1',''])
                    self.assertEqual(fires('export')[0].split(';')[4],'1,0,0,0,0.9701425001453319,0.24253562503633297,0,-0.24253562503633297,0.9701425001453319')
                    start();click('[data-method=face]');click('[data-mode=faceOuter]');pg.locator('#filename').fill('Плита');click('#head2')
                    pg.evaluate('fixtureState.faceID=7');click('#repickFace');until("historyLog.filter(x=>x[0]==='pickFace').length===2&&!document.querySelector('.window').inert")
                    self.assertEqual(pg.locator('[data-mode=faceOuter]').get_attribute('aria-pressed'),'true')
                    self.assertEqual(pg.locator('#faceAllCount').inner_text(),'4 ребра')
                    click('#head3');self.assertEqual(pg.locator('#filename').input_value(),'Плита');click('#go');waitfire('export',1)
                    self.assertEqual(fires('export')[0].split(';')[:4],['face','faceOuter','7',''])
                    start();click('[data-method=curves]');click('#ruleBtn');self.assertEqual(pg.locator('#ruleList .opt').count(),11);self.assertEqual(pg.locator('[data-mode]:visible').count(),0)
                    click('#ruleList [data-index="4"]');center();self.assertEqual(fires('rule'),[]);self.assertEqual(fires('pickFace'),[])
                    click('#nativeRuleFace');until("document.querySelector('#pickCount2').textContent==='Выбрано: 4'")
                    click('#pick2 [data-accept]');self.assertTrue(present('#body3'));click('#fileEdit');click('#ruleBtn');click('#ruleList [data-index="5"]');click('#nativeRuleFace')
                    until("document.querySelector('#pickCount2').textContent==='Выбрано: 2'")
                    pg.evaluate('fixtureState.cancelFace=true');click('#nativeRuleFace');until("document.querySelector('#note2').textContent.includes('не изменён')")
                    self.assertEqual(pg.locator('#pickCount2').text_content(),'Выбрано: 2');self.assertEqual(fires('pickFace'),['face','outer','outer'])
                    click('#pick2 [data-discard]');click('#head3')
                    self.assertIn('Выбрано: 4',pg.locator('#fileMode').inner_text())
                    click('#yearBtn');click('#yearList [data-index="0"]');click('#viewToggle');drag();click('#go');waitfire('export',1)
                    method,mode,face,edges,mat,year,_,_=fires('export')[0].split(';');self.assertEqual((method,mode,edges,year),('curves','selected','2,3,4,5','0'));self.assertNotEqual(mat,'1,0,0,0,1,0,0,0,1')
                    start();click('[data-method=view]');click('[data-mode=outer]');pg.locator('#filename').fill('NUL');self.assertTrue(pg.locator('#go').is_disabled())
                    pg.locator('#filename').fill('Деталь.dxf');pg.evaluate('fixtureState.taken=true');click('#go');pg.locator('#doneTitle').wait_for()
                    click('#backToFile');self.assertTrue(present('#body3'));click('#go');click('#again');waitfire('export',3)
                    self.assertTrue(fires('export')[-1].endswith(';yes'));until("eventsSeen.includes('accepted')");self.assertEqual(pg.evaluate("eventsSeen.filter(t=>t==='accepted').length"),1)
                    start();pg.set_viewport_size({'width':590,'height':440});click('[data-method=curves]')
                    self.assertTrue(pg.locator('#slot2 #drawing').count());click('#ruleBtn');pg.keyboard.press('Escape')
                    self.assertFalse(present('#ruleList'));self.assertTrue(present('#pick2'));pg.keyboard.press('Escape');self.assertFalse(present('#pick2'))
                    self.assertEqual(errors,[]);pg.close()
            browser.close()

    @unittest.skipUnless(sync_playwright and (shutil.which('chromium') or shutil.which('chrome')), 'Chromium and Playwright required')
    def test_marking_palette_picking_resize_and_method_switch(self):
        with sync_playwright() as pw:
            browser = pw.chromium.launch(executable_path=shutil.which('chromium') or shutil.which('chrome'),args=['--no-sandbox'])
            for density in (1,1.5):
                with self.subTest(density=density):
                    page=browser.new_page(viewport={'width':1064,'height':535},device_scale_factor=density)
                    errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
                    page.add_init_script(MOCK.replace('PACKET',json.dumps(packet())))
                    page.route('https://fixture.invalid/menu',lambda r:r.fulfill(content_type='text/html',body=document()))
                    def wait(expr,arg=None):
                        # CDP evaluation is permitted by the production CSP; injected eval-based polling is not.
                        deadline=time.monotonic()+5
                        while time.monotonic()<deadline:
                            if page.evaluate(expr,arg):return
                            page.wait_for_timeout(30)
                        self.fail((expr,page.evaluate('historyLog'),errors))
                    page.goto('https://fixture.invalid/menu')
                    wait("document.querySelector('#legend')?.textContent==='Модель в текущем виде'")
                    def loc(q):return page.locator(q)
                    def click(q):loc(q).click()
                    def box(q):return loc(q).bounding_box()
                    def mid(q):
                        r=box(q);return r['x']+r['width']/2,r['y']+r['height']/2
                    def command(cmd=None, escape=False, coords=None):
                        page.mouse.move(*(coords or mid('#drawing')));page.mouse.down(button='right')
                        loc('#markMenu').wait_for()
                        if cmd:page.mouse.move(*mid('[data-cmd='+cmd+']'),steps=4)
                        if escape:page.keyboard.press('Escape')
                        page.mouse.up(button='right');loc('#markMenu').wait_for(state='hidden')
                    def modes():return loc('[data-mode]:visible').evaluate_all('bs=>bs.map(b=>b.dataset.mode)')
                    def frame():
                        return page.evaluate("""() => [innerWidth,innerHeight,...['.window','#dock','#flow','#scroll'].map(q=>{
                            const e=document.querySelector(q),r=e.getBoundingClientRect();return [r.left,r.width,e.clientWidth];})]""")
                    def count(n):wait("n=>document.querySelector('#pickCount2').textContent==='Выбрано: '+n",arg=n)
                    def snapcount():return page.evaluate("historyLog.filter(x=>x[0]==='snap').length")
                    overflow=lambda:page.evaluate("(()=>{const s=document.querySelector('#scroll');return [s.scrollHeight,s.clientHeight]})()")
                    # Choose a height just above the measured content; the open rule list must then need a scrollbar.
                    height,client=overflow();page.set_viewport_size({'width':1064,'height':535+max(0,height-client)+35})
                    before=frame();height,client=overflow();noOverflow=height<=client
                    self.assertTrue(noOverflow);command();self.assertEqual(snapcount(),0)
                    command('snap',escape=True);self.assertEqual(snapcount(),0)
                    command('snap');wait("historyLog.filter(x=>x[0]==='snap').length===1")
                    wait("document.querySelector('#asideNote').textContent.includes('Ближайший')")
                    command('wire');self.assertEqual(loc('#drawing').get_attribute('data-shading'),'wire')
                    command('shaded');self.assertEqual(loc('#drawing').get_attribute('data-face-edges'),'false')
                    command('edges');self.assertEqual(loc('#drawing').get_attribute('data-face-edges'),'true')
                    command('analysis');self.assertEqual(loc('#drawing').get_attribute('data-shading'),'analysis')
                    command('studio');command('fit')
                    # Clamping the palette near a canvas corner cannot turn a no-motion release into a command.
                    r=box('#drawing');command(coords=(r['x']+r['width']-2,r['y']+2));self.assertEqual(snapcount(),1)
                    click('[data-method=curves]');click('[data-rule=tangent]');self.assertTrue(loc('#curveTools').is_visible())
                    click('#ruleBtn');self.assertEqual(loc('#ruleList .opt').count(),11);self.assertTrue((lambda dims:dims[0]>dims[1])(overflow()))
                    self.assertEqual(frame(),before);page.keyboard.press('Escape')
                    # Find a real projected edge of the test wedge using the actual preselection cursor.
                    r=box('#drawing');x=r['x']+r['width']/2
                    y=None
                    for t in range(20,94,2):
                        cy=r['y']+r['height']*t/100;page.mouse.move(x,cy)
                        if loc('#drawing').get_attribute('data-hit')=='edge':y=cy;break
                    self.assertIsNotNone(y);self.assertIn('crosshair',loc('#drawing').evaluate('e=>getComputedStyle(e).cursor'))
                    page.mouse.click(x,y);count(2);wait("historyLog.some(c=>c[0]==='rule'&&c[1].startsWith('tangent;'))")
                    page.mouse.click(x,y);count(0);page.mouse.click(x,y);count(2)
                    r=box('#drawing');click('#expandModel')
                    self.assertGreater(box('#drawing')['width'],r['width']*1.6)
                    self.assertTrue(loc('#curveTools').is_visible());self.assertEqual(loc('#wideCount').inner_text(),'Выбрано: 2')
                    # In expanded mode the user can finish the same draft, including on a narrow layout.
                    page.set_viewport_size({'width':575,'height':535})
                    self.assertTrue(loc('#asideHome #drawing').is_visible());click('#wideAccept');self.assertTrue(loc('#body3').is_visible())
                    self.assertEqual(loc('#expandModel').get_attribute('aria-expanded'),'false')
                    click('#head2');self.assertEqual(modes(),[]);self.assertTrue(loc('#pick2').is_visible());click('#head1');click('[data-method=view]')
                    self.assertEqual(modes(),['visible','outer']);self.assertFalse(loc('#curveTools').is_visible())
                    click('[data-mode=outer]');loc('#filename').fill('Контур');click('#head1');click('[data-method=curves]')
                    click('#pick2 [data-discard]');click('#head2')
                    self.assertEqual(modes(),['visible','outer']);self.assertFalse(loc('#fileEdit').is_visible())
                    click('#head3');click('#go')
                    wait("historyLog.some(c=>c[0]==='export')")
                    data=page.evaluate("historyLog.filter(c=>c[0]==='export').pop()[1].split(';')")
                    self.assertEqual((data[0],data[1],data[3]),('view','outer',''))
                    # The three bottom hit areas sit above the footer and survive the rounded clip of the host.
                    for direction,x,y in [(6,287,533),(7,12,528),(8,563,528)]:
                        self.assertEqual(page.evaluate('p=>document.elementFromPoint(...p)?.dataset.r',[x,y]),str(direction))
                        page.mouse.click(x,y)
                    self.assertEqual(page.evaluate("eventsSeen.filter(t=>t.startsWith('size|'))"),['size|6','size|7','size|8'])
                    self.assertEqual(errors,[]);page.close()
            browser.close()
