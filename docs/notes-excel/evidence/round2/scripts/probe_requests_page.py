"""Probe /Requests for the swap approval controls (tabs, visibility)."""
from playwright.sync_api import sync_playwright
from bv_common import *

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    mgr = login(new_context(b), "kabar.tzafona@test")
    goto(mgr, "/Requests")
    info = mgr.evaluate("""() => ({
        tabs: Array.from(document.querySelectorAll('[role=tab], .tab, .tabs a, .nav-link, button[data-tab], a[href*="tab="]')).map(t => (t.textContent || '').trim().slice(0, 40) + ' | ' + (t.getAttribute('href') || t.dataset.tab || '')).slice(0, 15),
        approveForms: Array.from(document.querySelectorAll('form[action*="ApproveSwap"]')).map(f => ({action: f.getAttribute('action'), visible: !!f.offsetParent, html: f.outerHTML.slice(0, 260)}))
    })""")
    mgr.screenshot(path=EVID + "\\probe_requests.png", full_page=True)
    report(info)
    b.close()
