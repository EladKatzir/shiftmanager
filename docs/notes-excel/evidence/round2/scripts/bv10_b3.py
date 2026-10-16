"""BV-10: B3 past-date warning clock. Runs against the TZ-shifted ISOLATED instance (:5198, server local zone
simulated as UTC-10 by a test-only startup hook) so server-local 'today' (grid) != UTC 'today' (BusyService)."""
import json, traceback
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

out = {"sections": {}}
def sec(name, fn):
    try: out["sections"][name] = fn()
    except Exception as e: out["sections"][name] = {"error": repr(e), "trace": traceback.format_exc()[-900:]}

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    ctx = new_context(b, timezone_id="Pacific/Honolulu")
    page = login(ctx, "moladmin.oren@test")
    net = NetLog(page, "moladmin")

    def grid_clock():
        goto(page, "/Calendar/Shifts?Start=2026-10-11&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        hdr = page.evaluate("""() => Array.from(document.querySelectorAll('th.excel-calendar__header-day')).map(th => ({date: th.dataset.date,
            today: th.classList.contains('excel-calendar__header-day--today'), past: th.classList.contains('excel-calendar__header-day--past')}))""")
        shot(page, "bv10_B3_grid_today")
        return {"headers": hdr}
    sec("A_grid_today_is_server_local", grid_clock)

    def api_compare():
        res = {}
        for d in ["2026-10-13", "2026-10-14", "2026-10-15"]:
            r = api_post(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": 1, "date": d, "userId": 74})
            try:
                j = json.loads(r["body"])
                res[d] = {"status": r["status"], "success": j.get("success"), "requiresOverride": j.get("requiresOverride"),
                          "warnings": [w.get("code") or w.get("Code") for w in (j.get("warnings") or [])],
                          "errors": [w.get("code") or w.get("Code") for w in (j.get("errors") or [])], "message": (j.get("message") or "")[:160]}
            except Exception:
                res[d] = r
        return res
    sec("B_assign_endpoint_by_date", api_compare)

    def ui_today():
        goto(page, "/Calendar/Shifts?Start=2026-10-11&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        cell = page.locator(cell_selector("shift-1", "2026-10-14"))
        cell.scroll_into_view_if_needed(); cell.hover()
        cell.locator('.excel-calendar__add-btn').click(force=True)
        page.wait_for_timeout(900)
        sel = page.evaluate("""() => Array.from(document.querySelectorAll('select')).filter(s => s.offsetParent || s.closest('.bottom-sheet'))
              .map(s => ({id: s.id, n: s.options.length, has74: Array.from(s.options).some(o => o.value === '74')}))""")
        sid = next((s["id"] for s in sel if s["has74"]), None)
        page.evaluate("(id) => { const s = document.getElementById(id); s.value = '74'; s.dispatchEvent(new Event('change', {bubbles:true})); }", sid)
        with page.expect_response(lambda r: "AssignEmployee" in r.url, timeout=8000) as ri:
            page.locator('.bottom-sheet__action-btn').first.click()
        page.wait_for_timeout(900)
        modal = page.evaluate("""() => Array.from(document.querySelectorAll('.modal.is-open, .feedback-modal, [role=dialog], [role=alertdialog]')).filter(e => e.offsetParent)
              .map(e => e.innerText.trim().slice(0, 400))""")
        shot(page, "bv10_B3_today_warning")
        # cancel without overriding
        for txt in ["Cancel", "ביטול", "No"]:
            btn = page.locator('[role=dialog] button, .modal.is-open button, .feedback-modal button').filter(has_text=txt)
            if btn.count():
                btn.first.click(); break
        return {"selects": sel, "resp": ri.value.text()[:600], "visibleDialog": modal}
    sec("C_ui_assign_on_server_today", ui_today)

    out["net"] = [e for e in net.dump() if "Telemetry" not in e["url"]]
    out["db_assignments_after"] = q("select sa.Id, si.WorkDate, sa.UserId from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.ShiftTypeId=1 and si.WorkDate between '2026-10-13' and '2026-10-15'")
    b.close()
report(out)
