"""BV-07: hidden Overview note (C) behind assignments + overwrite, person badges on By Shift / On-Call,
Draft Mode vs notes, Capacity Mode badge, keyboard Enter. Isolated instance only."""
import json as _j
from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context, q, NetLog
from bv_ui import click_cell_body, qe_on, qe_off, dropdown_items, api_post, cell_selector, reveal_row

out = {"steps": []}
U = 74


def step(name, **kw):
    kw["step"] = name
    out["steps"].append(kw)


with sync_playwright() as p:
    browser = p.chromium.launch(headless=True)
    ctx = new_context(browser)
    page = login(ctx, "moladmin.oren@test")
    net = NetLog(page, "moladmin")

    # ---------- Hidden C: user 74 has a materialised HOME chip on 2026-11-10 (Day-at) ----------
    try:
        goto(page, "/Calendar/Overview?Start=2026-11-08")
        qe_off(page)
        click_cell_body(page, f"user-{U}", "2026-11-10", dbl=True)
        page.wait_for_selector("#noteModal.is-open", timeout=5000)
        page.fill("#noteText", "BV-C hidden behind a chip")
        with page.expect_response(lambda r: "handler=SaveNote" in r.url):
            page.click("#noteModal .btn-primary")
        page.wait_for_load_state("networkidle"); page.wait_for_timeout(600)
        reveal_row(page, f"user-{U}")
        cell = page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector(f"user-{U}", "2026-11-10")}');
            return {{ chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => a.textContent.trim().slice(0,30)), plainNote: (c.querySelector('.excel-calendar__note')||{{}}).textContent || null }}; }}""")
        db1 = q("select Id, Text from CalendarTextEntries where EntryType=1 and UserId=? and Date='2026-11-10'", (U,))
        shot(page, "bv07_hiddenC_after_save")
        click_cell_body(page, f"user-{U}", "2026-11-10", dbl=True)
        page.wait_for_selector("#noteModal.is-open", timeout=5000)
        reopened = page.evaluate("() => ({ text: document.getElementById('noteText').value, deleteHidden: document.getElementById('deleteNoteBtn').hidden })")
        page.fill("#noteText", "BV-C typed into the blank editor")
        with page.expect_response(lambda r: "handler=SaveNote" in r.url):
            page.click("#noteModal .btn-primary")
        page.wait_for_load_state("networkidle")
        db2 = q("select Id, Text from CalendarTextEntries where EntryType=1 and UserId=? and Date='2026-11-10'", (U,))
        step("C.hidden_behind_assignment", cellAfterSave=cell, dbAfterFirstSave=db1, editorOnReopen=reopened, dbAfterSecondSave=db2)
    except Exception as ex:
        step("SECTION-FAILED", section="hiddenC", error=str(ex)[:600])

    # ---------- Person badges on By Shift and On-Call for an assigned user ----------
    try:
        body = {"shiftTypeId": 2, "date": "2026-11-02", "userId": U}
        r = api_post(page, "/Calendar/Table?handler=AssignEmployee", body)
        if '"requiresOverride":true' in (r.get("body") or "").replace(" ", ""):
            body["overrideToken"] = _j.loads(r["body"]).get("overrideToken")
            r = {"first": r, "withOverride": api_post(page, "/Calendar/Table?handler=AssignEmployee", body)}
        od = {"date": "2026-11-03", "assigneeId": U, "onDutyType": 1}
        r2 = api_post(page, "/Api/Calendar/QuickAddOnDuty", od)
        if '"requiresOverride":true' in (r2.get("body") or "").replace(" ", ""):
            od["overrideToken"] = _j.loads(r2["body"]).get("overrideToken")
            r2 = {"first": r2, "withOverride": api_post(page, "/Api/Calendar/QuickAddOnDuty", od)}
        goto(page, "/Calendar/Shifts?Start=2026-11-01&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        bys = page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector("shift-2", "2026-11-02")}');
            return {{ chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => a.textContent.trim().slice(0,30)),
                     textBadges: Array.from(c.querySelectorAll('.excel-calendar__text-entry')).map(e => e.textContent),
                     ovBadge: Array.from(c.querySelectorAll('.excel-calendar__badge--note')).map(e => e.getAttribute('title')) }}; }}""")
        goto(page, "/Calendar/OnCall?Start=2026-11-01")
        onc = page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector("dutytype-1", "2026-11-03")}');
            return c ? {{ chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => a.textContent.trim().slice(0,30)),
                     ovBadge: Array.from(c.querySelectorAll('.excel-calendar__badge--note')).map(e => e.getAttribute('title')),
                     textBadges: Array.from(c.querySelectorAll('.excel-calendar__text-entry')).map(e => e.textContent) }} : 'NO-CELL'; }}""")
        goto(page, "/Calendar/Shifts?Start=2026-11-01&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
        reveal_row(page, f"user-{U}")
        byp = page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector(f"user-{U}", "2026-11-03")}');
            return {{ chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({{ t: a.textContent.trim().slice(0,30), role: a.dataset.roleColor, removable: !!a.querySelector('.excel-calendar__remove-btn') }})) }}; }}""")
        step("badges.assigned_user", assignResp=r, ondutyResp=r2, byShiftCell_d02=bys, onCallCell_d03=onc, byPersonCell_d03=byp)
        shot(page, "bv07_byperson_crosscalendar_chips")
        # cleanup on-duty + assignment
        for row in q("select Id from OnDuties where UserId=? and Date='2026-11-03' and CanceledAt is null", (U,)):
            api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": row["Id"]})
        for row in q("select a.Id from ShiftAssignments a join ShiftInstances i on i.Id=a.ShiftInstanceId where a.UserId=? and i.ShiftTypeId=2 and i.WorkDate='2026-11-02'", (U,)):
            api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": row["Id"]})
    except Exception as ex:
        step("SECTION-FAILED", section="badges", error=str(ex)[:600])

    # ---------- Draft Mode vs notes ----------
    try:
        goto(page, "/Calendar/Shifts?Start=2026-11-15&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        btn = page.locator("#enterDraftBtn")
        entered = False
        if btn.count():
            with page.expect_navigation(wait_until="domcontentloaded"):
                btn.click()
            page.wait_for_load_state("networkidle")
            entered = "DraftMode=true" in page.url
        draft_id = page.evaluate("() => window.__draftSessionId")
        qe_on(page)
        click_cell_body(page, "shift-1", "2026-11-16")
        page.wait_for_selector(".quick-entry-input", timeout=5000)
        page.keyboard.type("note during draft")
        page.wait_for_timeout(500)
        dd = dropdown_items(page)
        page.keyboard.press("Escape")
        step("draft.shifts_qe_notes", entered=entered, draftId=draft_id, dropdown=dd, banner=page.evaluate("() => (document.querySelector('.draft-banner, [class*=draft-banner], [class*=draft]') || {}).textContent?.trim().slice(0,160) || null"))
        shot(page, "bv07_draft_shifts_qe")
        disc = page.locator("#discardDraftBtn")
        if disc.count():
            with page.expect_navigation(wait_until="domcontentloaded"):
                disc.click()
            page.wait_for_load_state("networkidle")
        step("draft.discarded", activeDrafts=q("select Id, Status, Surface from DraftSessions where OwnerUserId=23 order by Id desc limit 3"))
    except Exception as ex:
        step("SECTION-FAILED", section="draft", error=str(ex)[:600])

    # ---------- Capacity Mode badge ----------
    try:
        goto(page, "/Calendar/Shifts?Start=2026-11-08&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0&CapacityMode=True")
        cap = page.evaluate("""() => Array.from(document.querySelectorAll('.excel-calendar__capacity-badge')).slice(0,5).map(b => ({ text: b.textContent.trim(), tag: b.tagName,
            cell: b.closest('.excel-calendar__cell').dataset.rowId + ' ' + b.closest('.excel-calendar__cell').dataset.date }))""")
        step("capacity.badges", badges=cap)
    except Exception as ex:
        step("SECTION-FAILED", section="capacity", error=str(ex)[:600])

    # ---------- Keyboard Enter (Quick Entry off) on Shifts ----------
    try:
        qe_off(page)
        goto(page, "/Calendar/Shifts?Start=2026-11-08&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        qe_off(page)
        page.locator(cell_selector("shift-3", "2026-11-10")).focus()
        page.keyboard.press("Enter")
        page.wait_for_timeout(700)
        step("keyboard.enter_qe_off", sheetOpen=page.evaluate("() => document.querySelectorAll('.bottom-sheet--open').length"))
        page.keyboard.press("Escape")
    except Exception as ex:
        step("SECTION-FAILED", section="keyboard", error=str(ex)[:600])

    report(out)
    browser.close()
