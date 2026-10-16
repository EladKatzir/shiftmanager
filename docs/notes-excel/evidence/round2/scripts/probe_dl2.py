from playwright.sync_api import sync_playwright
from bv_common import *
with sync_playwright() as p:
    b = p.chromium.launch(headless=True); page = login(new_context(b), "owner2@test"); goto(page, "/Owner/DataLifecycle")
    btn = page.locator('form[action*="handler=Preview"] button[type=submit]')
    box = btn.bounding_box()
    vis = btn.is_visible()
    pane = page.evaluate("() => { const p = document.getElementById('archive'); return p ? p.className + ' display=' + getComputedStyle(p).display + ' opacity=' + getComputedStyle(p).opacity : 'no #archive'; }")
    page.screenshot(path=EVID + "\probe_dl.png", full_page=False)
    report({"box": box, "visible": vis, "pane": pane, "url": page.url})
    b.close()
