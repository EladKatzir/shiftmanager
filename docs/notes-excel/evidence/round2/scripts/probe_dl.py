from playwright.sync_api import sync_playwright
from bv_common import *
with sync_playwright() as p:
    b = p.chromium.launch(headless=True); page = login(new_context(b), "owner2@test"); goto(page, "/Owner/DataLifecycle")
    report(page.evaluate("""() => ({tabs: Array.from(document.querySelectorAll('[role=tab], [data-tab], .tab-btn, .tabs button, .tabs a')).map(t => (t.textContent||'').trim().slice(0,30) + '|' + (t.dataset.tab||t.getAttribute('href')||'') + '|vis=' + !!t.offsetParent),
        previewVisible: !!(document.querySelector('form[action*="handler=Preview"] button') || {}).offsetParent}"""))
    b.close()
