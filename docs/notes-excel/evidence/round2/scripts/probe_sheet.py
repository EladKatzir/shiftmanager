from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *
with sync_playwright() as p:
    b = p.chromium.launch(headless=True); ctx = new_context(b); page = login(ctx, "moladmin.oren@test")
    goto(page, "/Calendar/Chores?Start=2026-11-15"); qe_off(page); reveal_row(page, "user-74")
    cell = page.locator(cell_selector("user-74", "2026-11-17")); cell.scroll_into_view_if_needed(); cell.hover()
    cell.locator('.excel-calendar__add-btn').click(force=True)
    page.wait_for_selector('#bottom-sheet-chore-type', state='visible', timeout=5000)
    info = page.evaluate("""() => { const t = document.getElementById('bottom-sheet-chore-title');
       let root = t; for (let i=0;i<8 && root && root.parentElement;i++){ root = root.parentElement; if (root.querySelectorAll('button').length>1) break; }
       const sheet = t.closest('[class*=sheet]');
       return { sheetCls: sheet && sheet.className, sheetId: sheet && sheet.id,
         buttons: Array.from((sheet||document).querySelectorAll('button')).filter(b=>b.offsetParent).map(b=>({text:b.textContent.trim().slice(0,40), id:b.id, cls:b.className.slice(0,80), type:b.type})) }; }""")
    report(info); b.close()
