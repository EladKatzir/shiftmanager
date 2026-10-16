"""BV-09c: typed chore through the + sheet (Assign button)."""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *
CELL_JS = """([rowId, date, needle]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="'+rowId+'"][data-date="'+date+'"]');
  return c ? {text: c.textContent.replace(/\s+/g,' ').trim().slice(0,200), htmlHasNeedle: c.outerHTML.includes(needle),
              titles: Array.from(c.querySelectorAll('[title]')).map(e=>e.getAttribute('title'))} : null; }"""
with sync_playwright() as p:
    b = p.chromium.launch(headless=True); ctx = new_context(b); page = login(ctx, "moladmin.oren@test")
    goto(page, "/Calendar/Chores?Start=2026-11-15"); qe_off(page); reveal_row(page, "user-74")
    cell = page.locator(cell_selector("user-74", "2026-11-17")); cell.scroll_into_view_if_needed(); cell.hover()
    cell.locator('.excel-calendar__add-btn').click(force=True)
    page.wait_for_selector('#bottom-sheet-chore-type', state='visible', timeout=5000)
    page.select_option('#bottom-sheet-chore-type', label='BV Kitchen')
    page.fill('#bottom-sheet-chore-title', 'BV-typed title two')
    page.wait_for_timeout(500)
    shot(page, "bv09c_sheet_filled")
    with page.expect_response(lambda r: "QuickAddChore" in r.url, timeout=8000) as ri:
        page.locator('.bottom-sheet__action-btn').filter(has_text="Assign").first.click()
    page.wait_for_timeout(2000)
    report({"post": {"status": ri.value.status, "body": ri.value.request.post_data, "resp": ri.value.text()[:200]},
            "cell": page.evaluate(CELL_JS, ["user-74", "2026-11-17", "BV-typed title two"]),
            "db": q("select Id, Title, ChoreTypeId from Chores where Title='BV-typed title two'")})
    shot(page, "bv09c_B4_sheet_typed_chip")
    b.close()
