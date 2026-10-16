import json as _j
from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context, q
from bv_ui import qe_off, api_post, cell_selector, reveal_row
U = 74
out = {"steps": []}
def step(n, **kw): kw["step"] = n; out["steps"].append(kw)
def dbl_center(pg, row, date):
    reveal_row(pg, row)
    loc = pg.locator(cell_selector(row, date)); loc.scroll_into_view_if_needed(); b = loc.bounding_box()
    pg.mouse.dblclick(b["x"] + b["width"] / 2, b["y"] + b["height"] / 2)
with sync_playwright() as p:
    br = p.chromium.launch(headless=True); ctx = new_context(br); pg = login(ctx, "moladmin.oren@test")
    try:
        goto(pg, "/Calendar/Overview?Start=2026-11-08"); qe_off(pg)
        dbl_center(pg, f"user-{U}", "2026-11-10"); pg.wait_for_selector("#noteModal.is-open", timeout=5000)
        pg.fill("#noteText", "BV-C hidden behind a chip")
        with pg.expect_response(lambda r: "handler=SaveNote" in r.url): pg.click("#noteModal .btn-primary")
        pg.wait_for_load_state("networkidle"); pg.wait_for_timeout(600); reveal_row(pg, f"user-{U}")
        cell = pg.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector(f"user-{U}", "2026-11-10")}');
            return {{ chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => a.textContent.trim().slice(0,30)), plainNote: (c.querySelector('.excel-calendar__note')||{{}}).textContent || null, anyNoteText: c.innerText.includes('BV-C hidden') }}; }}""")
        db1 = q("select Id, Text, CreatedByUserId from CalendarTextEntries where EntryType=1 and UserId=? and Date='2026-11-10'", (U,))
        shot(pg, "bv07b_hiddenC_after_save")
        dbl_center(pg, f"user-{U}", "2026-11-10"); pg.wait_for_selector("#noteModal.is-open", timeout=5000)
        reopened = pg.evaluate("() => ({ text: document.getElementById('noteText').value, deleteHidden: document.getElementById('deleteNoteBtn').hidden })")
        shot(pg, "bv07b_hiddenC_reopened_blank")
        pg.fill("#noteText", "BV-C typed into the blank editor")
        with pg.expect_response(lambda r: "handler=SaveNote" in r.url): pg.click("#noteModal .btn-primary")
        pg.wait_for_load_state("networkidle")
        db2 = q("select Id, Text, CreatedByUserId, UpdatedAt from CalendarTextEntries where EntryType=1 and UserId=? and Date='2026-11-10'", (U,))
        audit = q("select Action, EntityId, substr(Description,1,120) d from AuditLogs where EntityType='CalendarTextEntry' order by Id desc limit 3")
        step("C.hidden_behind_assignment", cellAfterSave=cell, dbAfterFirstSave=db1, editorOnReopen=reopened, dbAfterSecondSave=db2, auditTail=audit)
    except Exception as ex: step("SECTION-FAILED", section="hiddenC", error=str(ex)[:600])
    try:
        made = []
        for d in ("2026-11-02", "2026-11-03"):
            body = {"date": d, "assigneeId": U, "onDutyType": 0}
            r = api_post(pg, "/Api/Calendar/QuickAddOnDuty", body)
            if '"requiresOverride":true' in (r.get("body") or "").replace(" ", ""):
                body["overrideToken"] = _j.loads(r["body"]).get("overrideToken"); r = {"first": r, "withOverride": api_post(pg, "/Api/Calendar/QuickAddOnDuty", body)}
            made.append(r)
        goto(pg, "/Calendar/OnCall?Start=2026-11-01")
        def onc(d): return pg.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector("dutytype-0", d)}');
            return {{ chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => a.textContent.trim().slice(0,20)), textBadges: Array.from(c.querySelectorAll('.excel-calendar__text-entry')).map(e => e.textContent), ovBadge: Array.from(c.querySelectorAll('.excel-calendar__badge--note')).map(e => e.getAttribute('title')) }}; }}""")
        step("oncall.person_badges", created=made, d02=onc("2026-11-02"), d03=onc("2026-11-03"))
        shot(pg, "bv07b_oncall_badges")
        for row in q("select Id from OnDuties where UserId=? and Date in ('2026-11-02','2026-11-03') and CanceledAt is null", (U,)): api_post(pg, "/Api/Calendar/DeleteOnDuty", {"id": row["Id"]})
    except Exception as ex: step("SECTION-FAILED", section="oncall", error=str(ex)[:600])
    report(out); br.close()
