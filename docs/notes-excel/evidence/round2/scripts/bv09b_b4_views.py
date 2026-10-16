"""BV-09b: typed chore via the + sheet, and how typed/untyped chores read in every other view."""
import traceback
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
U = 74
out = {"sections": {}}


def sec(name, fn):
    try:
        out["sections"][name] = fn()
    except Exception as e:
        out["sections"][name] = {"error": repr(e), "trace": traceback.format_exc()[-1200:]}


CELL_JS = """([rowId, date, needle]) => {
  const c = document.querySelector('.excel-calendar__cell[data-row-id="'+rowId+'"][data-date="'+date+'"]');
  if (!c) return {found:false};
  const titled = Array.from(c.querySelectorAll('[title]')).map(e => e.getAttribute('title')).filter(Boolean);
  return {found:true, text: c.textContent.replace(/\s+/g,' ').trim().slice(0,300), titles: titled.slice(0,10),
          htmlHasNeedle: c.outerHTML.includes(needle)};
}"""

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    ctx = new_context(b)
    page = login(ctx, "moladmin.oren@test")
    net = NetLog(page, "moladmin")

    def sheet_typed():
        goto(page, f"/Calendar/Chores?Start={START}")
        qe_off(page)
        reveal_row(page, f"user-{U}")
        cell = page.locator(cell_selector(f"user-{U}", "2026-11-17"))
        cell.scroll_into_view_if_needed(); cell.hover()
        cell.locator('.excel-calendar__add-btn').click(force=True)
        page.wait_for_selector('#bottom-sheet-chore-type', state='visible', timeout=5000)
        page.select_option('#bottom-sheet-chore-type', label='BV Kitchen')
        page.fill('#bottom-sheet-chore-title', 'BV-typed title two')
        # submit button inside the sheet
        btn = page.locator('.bottom-sheet button').filter(has_text="Add").or_(page.locator('.bottom-sheet button').filter(has_text="Save")).first
        btns = page.evaluate("() => Array.from(document.querySelectorAll('.bottom-sheet button')).filter(b=>b.offsetParent).map(b=>b.textContent.trim()).slice(0,12)")
        with page.expect_response(lambda r: "QuickAddChore" in r.url, timeout=8000) as ri:
            page.keyboard.press("Enter") if False else btn.click()
        page.wait_for_timeout(1800)
        return {"buttons": btns, "post": {"status": ri.value.status, "body": ri.value.request.post_data},
                "cell": page.evaluate(CELL_JS, [f"user-{U}", "2026-11-17", "BV-typed title two"]),
                "db": q("select Id, Title, ChoreTypeId from Chores where Title='BV-typed title two'")}
    sec("A_sheet_typed_chore", sheet_typed)

    def chores_hover():
        goto(page, f"/Calendar/Chores?Start={START}")
        reveal_row(page, f"user-{U}")
        chip = page.locator(cell_selector(f"user-{U}", "2026-11-16") + " .excel-calendar__assignment").first
        chip.scroll_into_view_if_needed(); chip.hover(); page.wait_for_timeout(700)
        tip = page.evaluate("() => Array.from(document.querySelectorAll('.tooltip, [role=tooltip], .excel-calendar__tooltip, .calendar-tooltip')).filter(e=>e.offsetParent).map(e=>e.textContent.trim()).slice(0,3)")
        shot(page, "bv09b_B4_chores_hover")
        return {"visibleTooltips": tip, "cell16": page.evaluate(CELL_JS, [f"user-{U}", "2026-11-16", "BV-typed title one"]),
                "cell17": page.evaluate(CELL_JS, [f"user-{U}", "2026-11-17", "BV-typed title two"]),
                "cell18": page.evaluate(CELL_JS, [f"user-{U}", "2026-11-18", "BV-untyped title"])}
    sec("B_chores_view", chores_hover)

    def byperson():
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
        reveal_row(page, f"user-{U}")
        shot(page, "bv09b_B4_byperson")
        return {d: page.evaluate(CELL_JS, [f"user-{U}", d, n]) for d, n in [("2026-11-16", "BV-typed title one"), ("2026-11-17", "BV-typed title two"), ("2026-11-18", "BV-untyped title")]}
    sec("C_shifts_byperson_overlay", byperson)

    def overview():
        goto(page, f"/Calendar/Overview?Start={START}")
        reveal_row(page, f"user-{U}")
        return {d: page.evaluate(CELL_JS, [f"user-{U}", d, n]) for d, n in [("2026-11-16", "BV-typed title one"), ("2026-11-18", "BV-untyped title")]}
    sec("D_overview", overview)

    def team():
        goto(page, f"/Calendar/Team?Start={START}&SelectedCompanyId=1&SelectedJobTypeId=1")
        reveal_row(page, f"user-{U}")
        return {d: page.evaluate(CELL_JS, [f"user-{U}", d, n]) for d, n in [("2026-11-16", "BV-typed title one"), ("2026-11-18", "BV-untyped title")]}
    sec("E_team", team)

    def oncall_badge():
        goto(page, f"/Calendar/OnCall?Start={START}")
        return {"note": "On-Call rows are duty types; chore context only appears on assigned persons' chips",
                "htmlHasTyped": page.evaluate("() => document.body.innerHTML.includes('BV-typed title one')")}
    sec("F_oncall", oncall_badge)

    ctx2 = new_context(b)
    emp = login(ctx2, "alhut1.tzafona@test")

    def my_timeline():
        goto(emp, "/My")
        txt = emp.evaluate("() => document.body.innerText")
        shot(emp, "bv09b_B4_my_timeline", full=True)
        return {"hasTypedTitle1": "BV-typed title one" in txt, "hasTypeName": "BV Kitchen" in txt, "hasUntyped": "BV-untyped title" in txt}
    sec("G_my_assignee", my_timeline)

    out["net"] = [e for e in net.dump() if "Telemetry" not in e["url"]]
    b.close()
report(out)
