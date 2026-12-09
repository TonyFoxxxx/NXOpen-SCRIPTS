# build_updater_ui.py — pack the NX updater's offline WebView resources
# SCRIPT_VERSION: V1
"""Rebuild checked-in resources. No downloads; distribute only NX_Update_Scripts.py."""
SCRIPT_VERSION = "V1"
import argparse
import base64
import hashlib
from pathlib import Path
import re
import textwrap
import zlib
ROOT = Path(__file__).resolve().parents[1]
UI = ROOT / 'tools/updater_ui'
START = '# BEGIN GENERATED WEBVIEW RESOURCES\n'
END = '# END GENERATED WEBVIEW RESOURCES'
LOADER_HASH = '462b36fd1be6ca9f7563466a89e57c41ef4a4def3e0a84fa885d203aea4a3aaf'

def packed(name, data):
    encoded = base64.b64encode(zlib.compress(data, 9)).decode('ascii')
    return name + ' = (\n' + ''.join('    b"' + line + '"\n' for line in textwrap.wrap(encoded, 112)) + ')\n'

def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--check', action='store_true')
    check = ap.parse_args().check
    read = lambda f: (UI / f).read_text(encoding='utf-8')
    code = read('scroll.js') + '\n' + read('app.js')
    page = read('page.html').replace('__CSS__', '\n'.join(read(f) for f in ('fonts.css','reference.css','window.css')))
    page = page.replace('__CODE__',code).replace('__SCRIPT_HASH__',base64.b64encode(hashlib.sha256(code.encode()).digest()).decode())
    source = (ROOT / 'scripts/NX_Export_Current_View_To_DXF.cs').read_text(encoding='utf-8')
    b64 = re.search(r'\bconst string LoaderBase64\s*=([^;]+);', source).group(1)
    loader = base64.b64decode(''.join(re.findall(r'"([A-Za-z0-9+/=]+)"', b64)), validate=True)
    if hashlib.sha256(loader).hexdigest()!=LOADER_HASH: raise ValueError('Unexpected Microsoft WebView2 loader')
    target=ROOT/'scripts/NX_Update_Scripts.py'
    before=target.read_text(encoding='utf-8')
    head,tail=before.split(START)
    _,foot=tail.split(END)
    final=head+START+packed('_PAGE',page.encode())+packed('_LOADER',loader)+END+foot
    if final!=before and check: raise SystemExit('Rebuild WebView resources: python tools/build_updater_ui.py')
    if not check: target.write_bytes(final.encode('utf-8'))
    print('WebView resources verified: HTML, script hash, Inter, original x64 loader.')
if __name__=='__main__':main()
