"""Golden scenarios, part 3: BV-05 (roles / boundaries / RTL), BV-06 (time off + assignment side effects), BV-07 (hidden C, badges,
Draft Mode, capacity, keyboard), BV-08 (grid shape). See ``golden_scenarios``."""
import calendar
import datetime

import db
import scn
import ui
from golden_scenarios import mark, wait_input
import baselines

LIVE_WAIT_MS = 15000


def _first(rows):
    return rows[0] if rows else None


# ======================================================================================================================
# BV-05  roles, organizational boundaries, server-side authorization, empty calendars, RTL, keyboard
# ======================================================================================================================
def bv05_roles(g):
    ids, w = g.ids, g.w
    start = w.d(0)
    subj = ids.subject
    out = {}
    a_note = _first(db.q("SELECT Id FROM CalendarDayNotes WHERE Text = 'QA-A golden day note'"))
    b_note = _first(db.q("SELECT Id FROM CalendarTextEntries WHERE Text = 'QA-B live check'"))
    out["fixtures"] = {"aNote": bool(a_note), "bNoteOnColleague": bool(b_note)}

    # ---------- Employee (note-only) ----------
    _, e = g.login("emp_tz_alhut")
    ui.goto(e, ids.shifts(start, "shift"))
    out["emp_shifts"] = {"readonly": e.evaluate("() => document.querySelector('.excel-calendar').dataset.readonly"),
                         "qeToggle": e.locator("#quickEntryToggle").count(),
                         "canAssign": e.evaluate("() => document.getElementById('quickEntryToggle')?.dataset.canAssign"),
                         "addBtns": e.evaluate("() => document.querySelectorAll('.excel-calendar__add-btn').length"),
                         "headerNotes": scn.header_notes(e, w.d(1))}
    if a_note:
        out["emp_api_delete_others_daynote"] = scn.brief(ui.api_post(e, "/Api/Calendar/DeleteDayNote", {"noteId": a_note["Id"]}))
    out["emp_api_add_daynote"] = scn.brief(ui.api_post(e, "/Api/Calendar/QuickAddDayNote", {"date": w.d(6), "text": "QA-A by employee", "moleculeId": ids.mol, "jobTypeId": ids.jt, "tabId": None}))
    own = _first(db.q("SELECT Id FROM CalendarDayNotes WHERE Text = 'QA-A by employee'"))
    if own:
        out["emp_api_delete_own_daynote"] = scn.brief(ui.api_post(e, "/Api/Calendar/DeleteDayNote", {"noteId": own["Id"]}))
    if b_note:
        out["emp_api_delete_B_on_colleague_row"] = scn.brief(ui.api_post(e, "/Api/Calendar/DeleteTextEntry", {"id": b_note["Id"]}))
    before = db.q("SELECT Id, UserId, Date, Text, CreatedByUserId FROM CalendarTextEntries WHERE EntryType = 1 AND UserId = ?", (subj,))
    r1 = ui.api_post(e, "/Calendar/Overview?handler=SaveNote", {"userId": subj, "date": w.d(5), "note": "QA-C overwritten by employee"})
    after = db.q("SELECT Id, UserId, Date, Text, CreatedByUserId FROM CalendarTextEntries WHERE EntryType = 1 AND UserId = ?", (subj,))
    out["emp_overview_overwrite_colleague_C"] = {"before": before, "resp": scn.brief(r1), "after": after}
    ui.goto(e, f"/Calendar/OnCall?Start={start}")
    out["emp_oncall"] = {"readonly": e.evaluate("() => document.querySelector('.excel-calendar') && document.querySelector('.excel-calendar').dataset.readonly"),
                         "addBtns": e.evaluate("() => document.querySelectorAll('.excel-calendar__add-btn').length")}

    # ---------- Cross-desk BR director of desk 2 (he-IL, RTL) ----------
    _, k = g.login("kabar_hir")
    ui.goto(k, ids.shifts(start, "shift"))
    out["kabarhir_shifts"] = {"dir": k.evaluate("() => document.documentElement.dir"), "lang": k.evaluate("() => document.documentElement.lang"),
                              "cfg": k.evaluate("() => window.CalendarPageConfig"),
                              "headerNotes": scn.header_notes(k, w.d(1))}
    ui.shot(k, "golden_bv05_kabarhir_shifts_rtl")
    ui.goto(k, ids.shifts(start, "user"))
    out["kabarhir_byperson"] = {"d1": scn.cell_info(k, ids.row_user(), w.d(1)), "d2": scn.cell_info(k, ids.row_user(), w.d(2))}
    ui.goto(k, f"/Calendar/Overview?Start={start}")
    out["kabarhir_overview"] = {"rows": k.evaluate("() => document.querySelectorAll('tbody tr[data-row-id]').length"),
                                "hasSubjectRow": k.evaluate("(id) => !!document.querySelector('tr[data-row-id=\"user-' + id + '\"]')", subj)}
    ui.goto_actor_page(k, f"?Start={start}")
    out["kabarhir_api_overview_note_other_desk"] = scn.brief(ui.api_post(k, "/Calendar/Overview?handler=SaveNote", {"userId": ids.employee, "date": w.d(7), "note": "QA-C cross-desk attempt"}))
    ui.goto(k, f"/Calendar/Team?Start={start}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}")
    out["kabarhir_team_desk1"] = {"title": k.evaluate("() => document.title"), "d2": scn.cell_info(k, ids.row_user(), w.d(2))}
    ui.goto(k, ids.shifts(start, "shift"))
    k.locator(ui.cell_selector(ids.row_shift(ids.st_morning), w.d(1))).focus()
    k.keyboard.press("ArrowLeft")
    out["kabarhir_rtl_arrowleft"] = {"focused": k.evaluate("() => document.activeElement && document.activeElement.dataset ? document.activeElement.dataset.date : null")}

    # ---------- Admin of ANOTHER molecule (Ella) ----------
    _, el = g.login("moladmin_ella")
    ui.goto(el, f"/Calendar/Shifts?Start={start}&Mode=shift&MoleculeId={ids.mol}&JobTypeId={ids.jt}")
    out["ella_shifts_m1_requested"] = {"cfg": el.evaluate("() => window.CalendarPageConfig"), "headerNotes": scn.header_notes(el, w.d(1))}
    out["ella_api_add_daynote_m1"] = scn.brief(ui.api_post(el, "/Api/Calendar/QuickAddDayNote", {"date": w.d(6), "text": "QA-A cross-molecule attempt", "moleculeId": ids.mol, "jobTypeId": ids.jt, "tabId": None}))
    out["ella_api_add_text_entry_m1_user"] = scn.brief(ui.api_post(el, "/Api/Calendar/QuickAddTextEntry", {"userId": ids.employee, "date": w.d(6), "text": "QA-B cross-molecule"}))
    if a_note:
        out["ella_api_delete_m1_daynote"] = scn.brief(ui.api_post(el, "/Api/Calendar/DeleteDayNote", {"noteId": a_note["Id"]}))

    # ---------- Empty calendars (the Owner, System molecule) ----------
    _, o = g.login("owner2")
    ui.goto(o, f"/Calendar/Shifts?Start={start}&Mode=shift&MoleculeId={ids.system_molecule}&JobTypeId={ids.system_jobtype}")
    out["owner2_system_molecule_shifts"] = {
        "cfg": o.evaluate("() => window.CalendarPageConfig"), "hasGrid": o.evaluate("() => !!document.querySelector('.excel-calendar')"),
        "headers": o.evaluate("() => document.querySelectorAll('th.excel-calendar__header-day').length"),
        "empty": o.evaluate("() => (document.querySelector('.cal-empty__title') || {}).textContent || null"),
        "dbNotesOnThisCalendar": db.q("SELECT Id, Date, Text FROM CalendarDayNotes WHERE MoleculeId = ? AND JobTypeId = ?", (ids.system_molecule, ids.system_jobtype))}
    ui.shot(o, "golden_bv05_owner2_empty_shifts")
    ui.goto(o, f"/Calendar/Team?Start={start}&SelectedCompanyId={ids.desk_empty}")
    out["owner2_team_empty_company"] = {"hasGrid": o.evaluate("() => !!document.querySelector('.excel-calendar')"),
                                        "headers": o.evaluate("() => document.querySelectorAll('th.excel-calendar__header-day').length")}

    # ---------- Keyboard (LTR, assigner) ----------
    _, m = g.login("moladmin_oren")
    ui.goto(m, ids.shifts(start, "shift"))
    m.locator(ui.cell_selector(ids.row_shift(ids.st_morning), w.d(1))).focus()
    m.keyboard.press("ArrowRight")
    after_right = m.evaluate("() => document.activeElement.dataset.date")
    m.keyboard.press("Enter")
    sheet = ui.observe(m, "() => Array.from(document.querySelectorAll('.bottom-sheet')).some(e => getComputedStyle(e).visibility !== 'hidden' && e.getBoundingClientRect().height > 0)", ms=2000)
    out["moladmin_keyboard_ltr"] = {"afterArrowRight": after_right, "enterOpensSheet": sheet}
    ui.goto(m, f"/Calendar/Overview?Start={start}")
    m.locator(ui.cell_selector(ids.row_user(), w.d(1))).focus()
    m.keyboard.press("Enter")
    ui.observe(m, "() => !!document.querySelector('#noteModal.is-open') || !!document.querySelector('.quick-entry-input')", ms=2000)
    out["moladmin_overview_enter"] = {"modalOpen": m.evaluate("() => !!document.querySelector('#noteModal.is-open')"),
                                      "qeInput": m.evaluate("() => !!document.querySelector('.quick-entry-input')"),
                                      "keyboardNavLoaded": m.evaluate("() => Array.from(document.scripts).some(s => (s.src || '').includes('calendar-keyboard-nav'))")}
    return out


# ======================================================================================================================
# BV-06  structured-event behaviour the redesign must project, plus B2 and assignment side effects (week b)
# ======================================================================================================================
def bv06_timeoff(g):
    ids, w = g.ids, g.w
    bs = w.b.isoformat()
    bd = lambda n: w.d(7 + n)  # noqa: E731 - day n of week b (research 11-08 + n)
    subj = ids.subject
    out = {}
    _, page = g.login("moladmin_oren")
    net = ui.NetLog(page, "moladmin")

    def posts():
        return [(e["method"], e["url"], e.get("status")) for e in net.dump() if "Telemetry" not in e["url"]]

    # ---------- 1) Assignment write-path side effects (By Shift) ----------
    mark("bv06 part 1 assign")
    st = ids.st_morning
    ui.goto(page, ids.shifts(bs, "shift"))
    inst0 = db.count("ShiftInstances", "ShiftTypeId = ? AND WorkDate = ?", (st, bd(1)))
    r1 = ui.api_post(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": bd(1), "userId": g.admin_id})
    out["assign_cancelled_attempt"] = {
        "instancesBefore": inst0, "resp": scn.brief(r1),
        "instancesAfter": db.q("SELECT Id, WorkDate, StaffingRequired, CompanyId FROM ShiftInstances WHERE ShiftTypeId = ? AND WorkDate = ?", (st, bd(1))),
        "assignmentsAfter": db.scalar("SELECT COUNT(*) FROM ShiftAssignments a JOIN ShiftInstances i ON i.Id = a.ShiftInstanceId WHERE i.ShiftTypeId = ? AND i.WorkDate = ?", (st, bd(1)))}
    r2 = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": bd(1), "userId": subj})
    ui.goto(page, ids.shifts(bs, "shift"))
    cell = ui.cell_selector(ids.row_shift(st), bd(1))
    chips = page.evaluate("(sel) => { const c = document.querySelector(sel); return c ? Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({ assignmentId: a.dataset.assignmentId, user: a.dataset.userId })) : null; }", cell)
    out["assign_real"] = {"resp": r2, "chips": chips}
    aid = chips[0]["assignmentId"] if chips else None
    if aid:
        btn = page.locator(f'{cell} .excel-calendar__remove-btn[data-assignment-id="{aid}"]')
        net.clear()
        ui.confirm_remove(btn)
        page.wait_for_function("([sel, id]) => { const c = document.querySelector(sel); return !!c && !c.querySelector('.excel-calendar__remove-btn[data-assignment-id=\"' + id + '\"]'); }",
                               arg=[cell, aid], timeout=LIVE_WAIT_MS)
        out["assign_remove_via_chip_x"] = {
            "posts": posts(),
            "instancesAfter": db.q("SELECT Id, WorkDate, StaffingRequired FROM ShiftInstances WHERE ShiftTypeId = ? AND WorkDate = ?", (st, bd(1))),
            "assignmentsAfter": db.q("SELECT a.Id, i.WorkDate, a.UserId FROM ShiftAssignments a JOIN ShiftInstances i ON i.Id = a.ShiftInstanceId WHERE i.ShiftTypeId = ? AND i.WorkDate = ?", (st, bd(1)))}

    # ---------- 2) "Day at X" via Quick Entry on a person row (By Person) ----------
    mark("bv06 part 2 day-at")
    ui.goto(page, ids.shifts(bs, "user"))
    ui.qe_on(page)
    ui.click_cell_body(page, ids.row_user(), bd(2))
    wait_input(page)
    items = ui.qe_type(page, "day at QA-beach")
    with page.expect_response(lambda r: "QuickAddTimeOff" in r.url) as ri:
        page.keyboard.press("Enter")
    page.wait_for_function("(sel) => { const c = document.querySelector(sel); return !!c && !!c.querySelector('.excel-calendar__badge--dayat'); }",
                           arg=ui.cell_selector(ids.row_user(), bd(2)), timeout=LIVE_WAIT_MS)
    out["dayat_create"] = {"items": items, "status": ri.value.status,
                           "db": db.q("SELECT Id, UserId, StartDate, EndDate, Type, Status, Label, Reason, CompanyId, ApproverId FROM TimeOffRequests WHERE UserId = ? AND StartDate = ?", (subj, bd(2))),
                           "byPerson": scn.cell_info(page, ids.row_user(), bd(2))}
    ui.goto(page, f"/Calendar/Overview?Start={bs}")
    out["dayat_overview"] = scn.cell_info(page, ids.row_user(), bd(2))
    ui.goto(page, f"/Calendar/Chores?Start={bs}")
    out["dayat_chores"] = scn.cell_info(page, ids.row_user(), bd(2))
    ui.goto(page, f"/Calendar/Team?Start={bs}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}")
    out["dayat_team_own_desk"] = scn.cell_info(page, ids.row_user(), bd(2))
    ui.goto(page, ids.shifts(bs, "shift"))
    out["dayat_byshift_no_row_expected"] = page.evaluate("() => document.querySelectorAll('.excel-calendar__badge--dayat').length")

    # ---------- 3) Vacation via Quick Entry (materialised HOME / After) + B2 repro A (calendar cancel) ----------
    mark("bv06 part 3 vacation")
    ui.goto(page, ids.shifts(bs, "user"))
    ui.qe_on(page)
    ui.click_cell_body(page, ids.row_user(), bd(3))
    wait_input(page)
    ui.qe_type(page, "vacation")
    vac_cell = ui.cell_selector(ids.row_user(), bd(3))
    # HX-02: the quick-add draws nothing itself - every chip comes from the page's in-place grid refresh, which lands ~15-45 ms after the
    # response, so reading d3 / d4 right away raced it (the old wait for "a home chip in d3" was already true on part 2's leftover After chip).
    # The committed d3 / d4 are the grid as it is BEFORE that refresh is drawn (d3 = the leftover After chip of part 2's day-at, d4 empty),
    # so the refresh is held (ui.GridRefreshHold) until the reads are done. B2 repro A then starts from the DRAWN state and clicks the
    # vacation's OWN chip (data-source-request-id), the one whose dialog says "(Vacation)".
    with ui.GridRefreshHold(page) as hold:
        with page.expect_response(lambda r: "QuickAddTimeOff" in r.url) as ri:
            page.keyboard.press("Enter")
        out["vacation_create"] = {
            "status": ri.value.status,
            "db": db.q("SELECT Id, StartDate, EndDate, Type, Status, Reason FROM TimeOffRequests WHERE UserId = ? AND StartDate = ?", (subj, bd(3))),
            "materialised": db.q("SELECT a.Id, i.WorkDate, st.Key, a.SourceTimeOffRequestId FROM ShiftAssignments a JOIN ShiftInstances i ON i.Id = a.ShiftInstanceId JOIN ShiftTypes st ON st.Id = i.ShiftTypeId WHERE a.UserId = ? AND i.WorkDate BETWEEN ? AND ?", (subj, bd(3), bd(4))),
            "d3": scn.cell_info(page, ids.row_user(), bd(3)), "d4": scn.cell_info(page, ids.row_user(), bd(4))}
        hold.release()
    vac_row = _first(out["vacation_create"]["db"])
    vac_id = vac_row["Id"] if vac_row else None
    if vac_id is not None:
        # drawn state: the vacation's own HOME chip is in d3 and no refresh is in flight or queued (a late swap would replace the chip under the click)
        page.wait_for_function("([sel, id]) => { const c = document.querySelector(sel); return !!c && !!c.querySelector('.excel-calendar__assignment[data-is-home=\"1\"][data-source-request-id=\"' + id + '\"]') && " + ui.GRID_REFRESH_IDLE_EXPR + "; }",
                               arg=[vac_cell, vac_id], timeout=LIVE_WAIT_MS)
    ui.shot(page, "golden_bv06_vacation_byperson")
    home_btn = page.locator(f'{vac_cell} .excel-calendar__assignment[data-is-home="1"][data-source-request-id="{vac_id}"] .excel-calendar__remove-btn').first
    net.clear()
    if home_btn.count():
        ui.confirm_remove(home_btn)
        dlg = page.locator(".cancel-or-shorten-dialog")
        dlg_visible = ui.observe(page, "() => !!document.querySelector('.cancel-or-shorten-dialog')", ms=5000)
        dialog_text = dlg.inner_text()[:600] if dlg_visible else None
        cancel_btn = dlg.locator("button").filter(has_text="Cancel entire request")
        cancel_buttons = cancel_btn.count() if dlg_visible else 0
        feedback = None
        if cancel_buttons:
            with page.expect_response(lambda r: "TimeOffRequest" in r.url or "TimeOff" in r.url, timeout=15000):
                cancel_btn.first.click()
            ui.observe(page, "() => !!document.querySelector('.feedback-modal, .feedback-modal__message')", ms=3000)
            feedback = page.evaluate("() => { const m = document.querySelector('.feedback-modal, .feedback-modal__message'); return m ? m.innerText.slice(0, 300) : null; }")
        mark("B2A: before posts()")
        _posts = posts()
        mark("B2A: after posts()")
        out["B2_repro_A_calendar_cancel"] = {"dialogShown": dlg_visible, "dialogText": dialog_text, "cancelButtons": cancel_buttons,
                                             "posts": _posts, "feedback": feedback,
                                             "requestAfter": db.q("SELECT Id, StartDate, Status FROM TimeOffRequests WHERE UserId = ? AND StartDate = ?", (subj, bd(3)))}
        mark("B2A: before shot")
        ui.shot(page, "golden_bv06_B2_repro_A")
        mark("B2A: before Escape")
        page.keyboard.press("Escape")
        mark("B2A: done")
    else:
        out["B2_repro_A_calendar_cancel"] = {baselines.HARNESS_ERROR_KEY: "no HOME chip remove button found", "cell": scn.cell_info(page, ids.row_user(), bd(3))}

    # ---------- 4) B2 repro B: delete the approved vacation from /Requests ----------
    mark("bv06 part 4 requests delete")
    vac = _first(db.q("SELECT Id FROM TimeOffRequests WHERE UserId = ? AND StartDate = ? AND Status = 1", (subj, bd(3))))
    if vac:
        ui.goto(page, "/Requests")
        form = page.locator(f'form:has(input[name="id"][value="{vac["Id"]}"])')
        found = form.count()
        if found:
            with page.expect_navigation(wait_until="domcontentloaded"):   # the native submit skips the confirm-modal interceptor
                form.first.evaluate("f => f.submit()")
            page.wait_for_load_state("networkidle")
        orphans = db.q("SELECT a.Id, i.WorkDate, st.Key, a.SourceTimeOffRequestId FROM ShiftAssignments a JOIN ShiftInstances i ON i.Id = a.ShiftInstanceId JOIN ShiftTypes st ON st.Id = i.ShiftTypeId WHERE a.UserId = ? AND i.WorkDate BETWEEN ? AND ?", (subj, bd(3), bd(4)))
        out["B2_repro_B_requests_delete"] = {"formFound": found, "requestAfter": db.q("SELECT Id, StartDate, Status FROM TimeOffRequests WHERE Id = ?", (vac["Id"],)), "orphanShifts": orphans}
        ui.goto(page, ids.shifts(bs, "user"))
        ui.reveal_row(page, ids.row_user())
        for d in (bd(3), bd(4)):
            for b in page.locator(f'{ui.cell_selector(ids.row_user(), d)} .excel-calendar__remove-btn').all():
                aid2 = b.get_attribute("data-assignment-id")
                ui.confirm_remove(b)
                page.wait_for_function("(id) => !document.querySelector('.excel-calendar__remove-btn[data-assignment-id=\"' + id + '\"]')", arg=aid2, timeout=LIVE_WAIT_MS)
        out["B2_cleanup"] = {"remaining": db.q("SELECT a.Id, i.WorkDate FROM ShiftAssignments a JOIN ShiftInstances i ON i.Id = a.ShiftInstanceId WHERE a.UserId = ? AND i.WorkDate BETWEEN ? AND ?", (subj, bd(3), bd(4)))}
    else:
        out["B2_repro_B_requests_delete"] = {baselines.HARNESS_ERROR_KEY: "no approved vacation row to delete from /Requests (the calendar cancel in step 3 removed it?)"}

    # ---------- 5) A pending request is not shown as approved leave ----------
    mark("bv06 part 5 pending")
    _, p74 = g.login("alhut1_tzafona")
    ui.goto(p74, "/My/Requests")
    p74.select_option("#tof-type", index=0)
    p74.fill("#tof-start", bd(5))
    p74.fill("#tof-end", bd(5))
    p74.fill("#tof-reason", "QA pending")
    with p74.expect_navigation(wait_until="domcontentloaded"):
        p74.locator('form[action*="handler=TimeOff"]').first.evaluate("f => f.submit()")
    p74.wait_for_load_state("networkidle")
    out["pending_create_via_my_requests_form"] = {
        "typeOptions": p74.evaluate("() => Array.from(document.querySelectorAll('#tof-type option')).map(o => o.value + ':' + o.textContent.trim())"),
        "db": db.q("SELECT Id, StartDate, Status, Type, Reason, CompanyId, LeaveGroupId FROM TimeOffRequests WHERE UserId = ? AND StartDate = ?", (subj, bd(5)))}
    ui.goto(page, ids.shifts(bs, "user"))
    out["pending_byperson"] = scn.cell_info(page, ids.row_user(), bd(5))
    ui.goto(page, f"/Calendar/Overview?Start={bs}")
    out["pending_overview"] = scn.cell_info(page, ids.row_user(), bd(5))

    # ---------- 6) Cross-desk Team view (the desk-2 BR director looks at desk 1) ----------
    mark("bv06 part 6 team")
    _, pk = g.login("kabar_hir")
    ui.goto(pk, f"/Calendar/Team?Start={bs}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}")
    out["team_cross_desk_dayat"] = scn.cell_info(pk, ids.row_user(), bd(2))
    return out


# ======================================================================================================================
# BV-07  hidden Overview note behind assignments, person badges, Draft Mode vs notes, capacity badge, keyboard Enter
# ======================================================================================================================
def _reveal(page, ids):
    ui.reveal_row(page, ids.row_user())


def bv07_misc(g):
    ids, w = g.ids, g.w
    bs = w.b.isoformat()
    bd = lambda n: w.d(7 + n)  # noqa: E731
    subj = ids.subject
    out = {}
    _, page = g.login("moladmin_oren")

    # ---------- Hidden C: user has a materialised chip on bd(2) (the Day-at of BV-06) ----------
    ui.goto(page, f"/Calendar/Overview?Start={bs}")
    ui.qe_off(page)
    ui.dblclick_cell_center(page, ids.row_user(), bd(2))
    page.wait_for_selector("#noteModal.is-open")
    page.fill("#noteText", "QA-C hidden behind a chip")
    origin = ui.doc_origin(page)
    with page.expect_response(lambda r: "handler=SaveNote" in r.url):
        page.click("#noteModal .btn-primary")
    ui.wait_new_document(page, origin)
    _reveal(page, ids)
    cell = page.evaluate("""(sel) => { const c = document.querySelector(sel);
        return { chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => a.textContent.trim().slice(0, 30)), plainNote: (c.querySelector('.excel-calendar__note') || {}).textContent || null,
                 anyNoteText: c.innerText.includes('QA-C hidden') }; }""", ui.cell_selector(ids.row_user(), bd(2)))
    db1 = db.q("SELECT Id, Date, Text, CreatedByUserId FROM CalendarTextEntries WHERE EntryType = 1 AND UserId = ? AND Date = ?", (subj, bd(2)))
    ui.shot(page, "golden_bv07_hiddenC_after_save")
    ui.dblclick_cell_center(page, ids.row_user(), bd(2))
    page.wait_for_selector("#noteModal.is-open")
    reopened = page.evaluate("() => ({ text: document.getElementById('noteText').value, deleteHidden: document.getElementById('deleteNoteBtn').hidden })")
    ui.shot(page, "golden_bv07_hiddenC_reopened_blank")
    page.fill("#noteText", "QA-C typed into the blank editor")
    origin = ui.doc_origin(page)
    with page.expect_response(lambda r: "handler=SaveNote" in r.url):
        page.click("#noteModal .btn-primary")
    ui.wait_new_document(page, origin)
    out["C_hidden_behind_assignment"] = {
        "cellAfterSave": cell, "dbAfterFirstSave": db1, "editorOnReopen": reopened,
        "dbAfterSecondSave": db.q("SELECT Id, Date, Text, CreatedByUserId FROM CalendarTextEntries WHERE EntryType = 1 AND UserId = ? AND Date = ?", (subj, bd(2))),
        "auditTail": db.q("SELECT Action, EntityId, Timestamp, substr(Description, 1, 120) AS Description FROM AuditLogs WHERE EntityType = 'CalendarTextEntry' ORDER BY Id DESC LIMIT 3")}

    # ---------- Person badges on By Shift, On-Call and By Person for an assigned user ----------
    ui.goto_actor_page(page, f"?Start={bs}&Mode=shift&Tab=0")
    r = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ids.st_afternoon, "date": bd(1), "userId": subj})
    r2 = scn.post_override(page, "/Api/Calendar/QuickAddOnDuty", {"date": bd(2), "assigneeId": subj, "onDutyType": 1})
    r3 = scn.post_override(page, "/Api/Calendar/QuickAddOnDuty", {"date": bd(1), "assigneeId": subj, "onDutyType": 0})
    r4 = scn.post_override(page, "/Api/Calendar/QuickAddOnDuty", {"date": bd(2), "assigneeId": subj, "onDutyType": 0})
    ui.goto(page, ids.shifts(bs, "shift"))
    by_shift = scn.cell_info(page, ids.row_shift(ids.st_afternoon), bd(1))
    ui.goto(page, f"/Calendar/OnCall?Start={bs}")
    on_call = {"lead_d2": scn.cell_info(page, "dutytype-1", bd(2), reveal=False), "hakam_d1": scn.cell_info(page, "dutytype-0", bd(1), reveal=False),
               "hakam_d2": scn.cell_info(page, "dutytype-0", bd(2), reveal=False)}
    ui.goto(page, ids.shifts(bs, "user"))
    by_person = scn.cell_info(page, ids.row_user(), bd(2))
    out["badges_assigned_user"] = {"assignResp": r, "ondutyResp": [r2, r3, r4], "byShiftCell_d1": by_shift, "onCallCells": on_call, "byPersonCell_d2": by_person}
    ui.shot(page, "golden_bv07_byperson_crosscalendar_chips")
    ui.goto_actor_page(page, f"?Start={bs}&Mode=shift&Tab=0")
    for row in db.q("SELECT Id FROM OnDuties WHERE UserId = ? AND Date IN (?, ?) AND CanceledAt IS NULL", (subj, bd(1), bd(2))):
        ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": row["Id"]})
    for row in db.q("SELECT a.Id FROM ShiftAssignments a JOIN ShiftInstances i ON i.Id = a.ShiftInstanceId WHERE a.UserId = ? AND i.ShiftTypeId = ? AND i.WorkDate = ?", (subj, ids.st_afternoon, bd(1))):
        ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": row["Id"]})

    # ---------- Draft Mode vs notes (week c) ----------
    cs = w.c.isoformat()
    ui.goto(page, ids.shifts(cs, "shift"))
    btn = page.locator("#enterDraftBtn")
    entered = False
    if btn.count():
        with page.expect_navigation(wait_until="domcontentloaded"):
            btn.click()
        page.wait_for_load_state("networkidle")
        entered = "DraftMode=true" in page.url
    has_draft_id = bool(page.evaluate("() => window.__draftSessionId"))
    ui.qe_on(page)
    ui.click_cell_body(page, ids.row_shift(ids.st_morning), w.d(15))
    wait_input(page)
    dd = ui.qe_type(page, "note during draft")
    page.keyboard.press("Escape")
    banner = page.evaluate("() => ((document.querySelector('.draft-banner, [class*=draft-banner], [class*=draft]') || {}).textContent || '').trim().slice(0, 160) || null")
    ui.shot(page, "golden_bv07_draft_shifts_qe")
    out["draft_shifts_qe_notes"] = {"entered": entered, "hasDraftId": has_draft_id, "dropdown": dd, "banner": banner}
    disc = page.locator("#discardDraftBtn")
    if disc.count():
        with page.expect_navigation(wait_until="domcontentloaded"):
            disc.click()
        page.wait_for_load_state("networkidle")
    out["draft_discarded"] = {"drafts": db.q("SELECT Id, WeekStart, Status, Surface FROM DraftSessions WHERE OwnerUserId = ? ORDER BY Id DESC LIMIT 3", (g.admin_id,))}

    # ---------- Capacity Mode badge ----------
    ui.goto(page, ids.shifts(bs, "shift", extra="&CapacityMode=True"))
    out["capacity_badges"] = page.evaluate("""() => Array.from(document.querySelectorAll('.excel-calendar__capacity-badge')).slice(0, 5).map(b => ({ text: b.textContent.trim(), tag: b.tagName,
        cell: b.closest('.excel-calendar__cell').dataset.rowId + ' ' + b.closest('.excel-calendar__cell').dataset.date }))""")

    # ---------- Keyboard Enter (Quick Entry off) on Shifts ----------
    ui.goto(page, ids.shifts(bs, "shift"))
    ui.qe_off(page)
    page.locator(ui.cell_selector(ids.row_shift(ids.st_night), bd(2))).focus()
    page.keyboard.press("Enter")
    ui.observe(page, "() => document.querySelectorAll('.bottom-sheet--open').length > 0", ms=2000)
    out["keyboard_enter_qe_off"] = {"sheetOpen": page.evaluate("() => document.querySelectorAll('.bottom-sheet--open').length")}
    page.keyboard.press("Escape")

    # ---------- Overview note modal layering ----------
    ui.goto(page, f"/Calendar/Overview?Start={bs}")
    ui.qe_off(page)
    ui.click_cell_body(page, ids.row_user(ids.subject2), bd(5), dbl=True)
    page.wait_for_selector("#noteModal.is-open")
    out["overview_modal_layering"] = page.evaluate("""() => { const d = document.getElementById('deleteNoteBtn'); const cs = getComputedStyle(d);
        const t = document.getElementById('noteText'); const tr = t.getBoundingClientRect();
        const topAtTextarea = document.elementFromPoint(tr.left + tr.width / 2, tr.top + 8);
        const title = document.getElementById('noteModalTitle').getBoundingClientRect();
        const topAtTitle = document.elementFromPoint(title.left + 5, title.top + 5);
        const info = document.querySelector('.modal__user-info').getBoundingClientRect();
        const topAtInfo = document.elementFromPoint(info.left + info.width / 2, info.top + info.height / 2);
        const desc = e => e ? (e.id ? '#' + e.id : '') + '.' + (e.className || e.tagName).toString().split(' ').slice(0, 2).join('.') : null;
        return { deleteHiddenProp: d.hidden, deleteDisplay: cs.display, deleteVisible: d.getBoundingClientRect().width > 0 && cs.visibility !== 'hidden',
                 elementAtTextareaTop: desc(topAtTextarea), textareaReachable: t.contains(topAtTextarea) || topAtTextarea === t,
                 elementAtTitle: desc(topAtTitle), elementAtUserInfo: desc(topAtInfo) }; }""")
    ui.shot(page, "golden_bv07_overview_modal_layering")
    return out


# ======================================================================================================================
# BV-08  grid shape at 2 weeks and a month (sizes and counts only - timings belong to test_bv08_perf)
# ======================================================================================================================
def month30_start(day):
    """First day of the first month that begins on or after ``day`` and has exactly 30 days (April, June, September, November).

    The Shifts month view spans ``Start .. Start + (days of Start's month) - 1`` (``Pages/Calendar/Shifts.cshtml.cs``), so a month probe opened at
    the window start counts 28 / 29 / 30 / 31 day columns depending on the run date (the committed golden held 30 because it was captured in
    November): R65 / HX-01. Opened on the 1st of a month of a fixed length it counts the same on every run date.

    ``bv08_shape`` passes the first day AFTER the 3-week window (``w.day(21)``), never the window start: the scenarios bv01-bv07 leave fixture
    rows at window offsets +1 .. +12 (day notes, text entries, on-duty, time off, chores, shift instances) and a month that starts within 12 days
    after the window start would contain some or all of them (their DOM nodes change ``domNodes``; the old probe's 9003 held them)."""
    year, month = day.year, day.month
    if day.day != 1:
        year, month = (year + 1, 1) if month == 12 else (year, month + 1)
    while calendar.monthrange(year, month)[1] != 30:
        year, month = (year + 1, 1) if month == 12 else (year, month + 1)
    return datetime.date(year, month, 1)


def bv08_shape(g):
    """Grid shape (counts only) of the four 2-week views at the window start and of the by-person MONTH view on a fixed 30-day month after the window.

    Known and measured (HX-01): the clean 30-day month counts 8953 DOM nodes on a fresh copy and 8952 after the scenarios bv01-bv07 have run (the
    golden build and the head app agree on both); the committed baseline holds the post-scenario 8952. Its origin is not known; it is state, not date."""
    ids, w = g.ids, g.w
    start = w.d(0)
    month_start = month30_start(w.day(21))                       # the day after week c: clean from there on (see ``month30_start``)
    month_end = month_start + datetime.timedelta(days=calendar.monthrange(month_start.year, month_start.month)[1] - 1)
    if not db.week_is_clean(month_start, days=(month_end - month_start).days + 1):
        raise RuntimeError(
            f"bv08: the month-view probe month {month_start} .. {month_end} is not clean: the isolated DB holds calendar data in it (shift instances, "
            f"chores, on-duty, time off, day notes or text entries). The probe would count that data's DOM nodes and the golden compare would depend on "
            f"it. The month is chosen after the 3-week window ({w.d(0)} .. {w.d(20)}) where the scenarios leave no rows; find the rows (db.week_is_clean) "
            f"before capturing - the probe is not run on a month that holds data.")
    g.meta["bv08MonthStart"] = month_start.isoformat()       # run-derived, so recorded in the baseline ``meta``, never in ``data``
    out = {}
    _, page = g.login("moladmin_oren")
    views = [
        ("shifts_byperson_2w", ids.shifts(start, "user", extra="&ViewMode=2weeks")),
        ("shifts_byshift_2w", ids.shifts(start, "shift", extra="&ViewMode=2weeks")),
        ("chores_2w", f"/Calendar/Chores?Start={start}&ViewMode=2weeks"),
        ("overview_2w", f"/Calendar/Overview?Start={start}&ViewMode=2weeks"),
        ("shifts_byperson_month", ids.shifts(month_start.isoformat(), "user", extra="&ViewMode=month")),
    ]
    for name, path in views:
        page.goto(ui.base() + path, wait_until="load")
        page.wait_for_load_state("networkidle")
        m = page.evaluate("""() => ({ cells: document.querySelectorAll('.excel-calendar__cell[data-date]').length, rows: document.querySelectorAll('tbody tr[data-row-id]').length,
            domNodes: document.getElementsByTagName('*').length, lazyHidden: document.querySelectorAll('.calendar-lazy-hidden').length,
            headers: document.querySelectorAll('th.excel-calendar__header-day').length })""")
        refresh = page.evaluate("""async () => { if (typeof triggerCalendarRefresh !== 'function') return { available: false };
            try { await triggerCalendarRefresh(); return { available: true, ok: true }; } catch (e) { return { available: true, ok: false, error: String(e).slice(0, 120) }; } }""")
        m["inPlaceRefresh"] = refresh
        if name == "shifts_byperson_month":
            g.meta["bv08MonthDays"] = m["headers"]               # the day columns the month view actually showed (also in ``data``)
        out[name] = m
    return out
