"""Compact recon of forms on several admin pages. usage: python recon_multi.py <email> <path> [<path>...]"""
import sys
from playwright.sync_api import sync_playwright
from bv_common import *

FORMS_JS = r"""() => Array.from(document.querySelectorAll('form')).filter(f => !/Logout|SetScope/.test(f.getAttribute('action')||'')).map(f => ({
    action: f.getAttribute('action'),
    fields: Array.from(f.querySelectorAll('input,select,textarea,button')).filter(e => e.name !== '__RequestVerificationToken').map(e => {
        const o = {t: e.tagName.toLowerCase() + (e.type ? ':' + e.type : ''), n: e.name || null, id: e.id || null};
        if (e.tagName === 'SELECT') o.opts = Array.from(e.options).slice(0, 12).map(x => x.value + '=' + x.textContent.trim().slice(0, 30));
        if (e.tagName === 'BUTTON') o.text = e.textContent.trim().slice(0, 30);
        return o; })
}))"""

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), sys.argv[1])
    res = {}
    for path in sys.argv[2:]:
        goto(page, path)
        res[path] = {"url": page.url.replace(BASE, ""), "forms": page.evaluate(FORMS_JS)}
    report(res)
    b.close()
