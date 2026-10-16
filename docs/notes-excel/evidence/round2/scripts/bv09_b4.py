"""BV-09 (round 2): B4 typed-chore title. Fixture created through the real admin UI (chore type in molecule 1),
typed chores created through Quick Entry and the + sheet. ISOLATED instance only; text prefixed BV-."""
import traceback
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
U = 74  # alhut1.tzafona@test, desk 1, DoesChores
out = {"sections": {}}


def sec(name, fn):
    try:
        out["sections"][name] = fn()
    except Exception as e:
        out["sections"][name] = {"error": repr(e), "trace": traceback.format_exc()[-1200:]}


CHIP_JS = """([rowId, date]) => {
  const c = document.querySelector('.excel-calendar__cell[data-row-id="'+rowId+'"][data-date="'+date+'"]');
  if (!c) return null;
  return Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({
     text: a.textContent.replace(/\s+/g,' ').trim(), title: a.getAttribute('title'), aria: a.getAttribute('aria-label'),
     style: a.getAttribute('style'), html: a.outerHTML.slice(0, 700)}));
}"""

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    ctx = new_context(b)
    page = login(ctx, "moladmin.oren@test")
    net = NetLog(page, "moladmin")

    def create_type():
        goto(page, "/Admin/Organization/ChoreTypes?MoleculeId=1")
        f = page.locator('form[action*="handler=Create"]').filter(has=page.locator('#ChoreTypeName'))
        vis = page.locator('#ChoreTypeName').is_visible()
        if not vis:
            # open the create panel if it is collapsed
            opener = page.locator('button, a, summary').filter(has_text="Chore Type").first
            opener.click(); page.wait_for_timeout(400)
        page.fill('#ChoreTypeName', 'bv_kitchen')
        page.fill('#ChoreTypeDisplayName', 'BV Kitchen')
        page.fill('#ChoreTypeNameEn', 'BV Kitchen')
        page.fill('#ChoreTypeNameHe', 'BV מטבח')
        page.fill('#ChoreTypeColor', '#16a34a')
        with page.expect_navigation(wait_until="domcontentloaded"):
            f.locator('button[type=submit]').click()
        page.wait_for_load_state("networkidle")
        msg = page.evaluate("() => Array.from(document.querySelectorAll('.alert, .toast, [role=alert], .feedback')).map(e=>e.textContent.trim()).filter(Boolean).slice(0,3)")
        shot(page, "bv09_choretype_created")
        return {"panelInitiallyVisible": vis, "messages": msg,
                "db": q("select Id, Name, DisplayName, MoleculeId, IsActive, Color from ChoreTypes where Name='bv_kitchen'")}
    sec("A_create_chore_type_ui", create_type)

    def qe_typed():
        goto(page, f"/Calendar/Chores?Start={START}")
        on = qe_on(page)
        pt = click_cell_body(page, f"user-{U}", "2026-11-16")
        page.wait_for_selector(".quick-entry-input", timeout=5000)
        page.keyboard.type("BV Kit")
        page.wait_for_timeout(600)
        items1 = dropdown_items(page)
        # pick the chore-type item explicitly (the one whose text is the type name)
        idx = page.evaluate("""() => { const it = Array.from(document.querySelectorAll('.quick-entry-dropdown .quick-entry-item'));
            return it.findIndex(e => /BV Kitchen/.test(e.textContent) && !/Create|צור/.test(e.textContent)); }""")
        page.locator('.quick-entry-dropdown .quick-entry-item').nth(idx).dispatch_event("mousedown")
        page.wait_for_timeout(400)
        ph = page.evaluate("() => (document.querySelector('.quick-entry-input')||{}).placeholder")
        chip = page.evaluate("() => { const c = document.querySelector('.quick-entry-chore-type-chip, .quick-entry-type-chip'); return c ? c.textContent : null; }")
        page.keyboard.type("BV-typed title one")
        with page.expect_response(lambda r: "QuickAddChore" in r.url) as ri:
            page.keyboard.press("Enter")
        resp = ri.value
        page.wait_for_timeout(1800)
        chips = page.evaluate(CHIP_JS, [f"user-{U}", "2026-11-16"])
        shot(page, "bv09_B4_typed_chip_qe")
        return {"qeOn": on, "itemsAfterTyping": items1, "pickedIndex": idx, "placeholderAfterPick": ph, "typeChipInInput": chip,
                "post": {"status": resp.status, "body": resp.request.post_data}, "chips": chips,
                "db": q("select Id, Title, ChoreTypeId, UserId, Date, CanceledAt from Chores where Title like 'BV-typed%'")}
    sec("B_qe_typed_chore", qe_typed)

    def qe_untyped():
        pt = click_cell_body(page, f"user-{U}", "2026-11-18")
        page.wait_for_selector(".quick-entry-input", timeout=5000)
        page.keyboard.type("BV-untyped title")
        page.wait_for_timeout(600)
        items = dropdown_items(page)
        idx = page.evaluate("""() => Array.from(document.querySelectorAll('.quick-entry-dropdown .quick-entry-item')).findIndex(e => /Create|צור/.test(e.textContent))""")
        with page.expect_response(lambda r: "QuickAddChore" in r.url) as ri:
            page.locator('.quick-entry-dropdown .quick-entry-item').nth(idx).dispatch_event("mousedown")
        page.wait_for_timeout(1800)
        return {"items": items, "status": ri.value.status, "chips": page.evaluate(CHIP_JS, [f"user-{U}", "2026-11-18"])}
    sec("C_qe_untyped_chore", qe_untyped)

    def sheet_typed():
        qe_off(page)
        goto(page, f"/Calendar/Chores?Start={START}")
        reveal_row(page, f"user-{U}")
        cell = page.locator(cell_selector(f"user-{U}", "2026-11-17"))
        cell.scroll_into_view_if_needed()
        cell.hover()
        cell.locator('.excel-calendar__add-btn').click(force=True)
        page.wait_for_timeout(800)
        fields = page.evaluate("""() => Array.from(document.querySelectorAll('.bottom-sheet.is-open input, .bottom-sheet.is-open select, .bottom-sheet.is-open textarea, .bottom-sheet--open input, .bottom-sheet--open select, [class*=sheet][class*=open] input, [class*=sheet][class*=open] select'))
            .map(e => ({tag: e.tagName, name: e.name, id: e.id, ph: e.placeholder, visible: !!(e.offsetParent), opts: e.tagName==='SELECT' ? Array.from(e.options).map(o=>o.text).slice(0,8) : null}))""")
        shot(page, "bv09_sheet_open")
        return {"fields": fields}
    sec("D_sheet_discovery", sheet_typed)

    out["net"] = net.dump()
    b.close()

report(out)
