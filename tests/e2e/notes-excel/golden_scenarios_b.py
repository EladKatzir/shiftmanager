"""Golden scenarios, part 2: BV-03 (live refresh vs an open editor) and BV-04 (reported defects). See ``golden_scenarios``."""
import db
import scn
import ui
from golden_scenarios import header_chips, text_chips, wait_input
from playwright.sync_api import TimeoutError as PlaywrightTimeout

LIVE_WAIT_MS = 15000       # upper bound for an event that MUST arrive (a condition wait; returns as soon as it does)
ABSENCE_MS = 5000          # observation window to confirm that something does NOT arrive (SignalR delivers in ms locally)


def editor_state(page, origin):
    return page.evaluate("""(o) => { const i = document.querySelector('.quick-entry-input');
        return { inputPresent: !!i, value: i ? i.value : null, focusedTag: document.activeElement ? document.activeElement.tagName : null,
                 modalOpen: !!document.querySelector('#noteModal.is-open'), modalText: (document.getElementById('noteText') || {}).value ?? null,
                 navType: (performance.getEntriesByType('navigation')[0] || {}).type, sameDocument: performance.timeOrigin === o }; }""", origin)


def realtime_brief(page):
    return page.evaluate("() => { const s = window.CalendarRealtime && window.CalendarRealtime.getStatus(); return s ? { connectionState: s.connectionState, currentGroup: s.currentGroup, isPolling: s.isPolling } : null; }")


# ======================================================================================================================
# BV-03  two sessions: live refresh vs an in-progress editor
# ======================================================================================================================
def bv03_refresh(g):
    ids, w = g.ids, g.w
    start = w.d(0)
    subj = ids.subject
    out = {}
    _, s1 = g.login("moladmin_oren")
    _, s2 = g.login("kabar_tzafona")

    # ---- 1) Shifts: S2 typing in Quick Entry while S1 adds a day note ----
    url = ids.shifts(start, "shift")
    ui.goto(s1, url)
    ui.goto(s2, url)
    ui.wait_realtime(s1)
    ui.wait_realtime(s2)
    out["shifts_realtime"] = realtime_brief(s2)
    ui.qe_on(s2)
    ui.click_cell_body(s2, ids.row_shift(ids.st_afternoon), w.d(4))
    wait_input(s2)
    s2.keyboard.type("S2 typing in progress")
    origin2 = ui.doc_origin(s2)
    before = editor_state(s2, origin2)
    ui.qe_on(s1)
    ui.click_cell_body(s1, ids.row_shift(ids.st_night), w.d(5))
    wait_input(s1)
    ui.qe_type(s1, "QA-A from S1 during S2 typing")
    with s1.expect_response(lambda r: "QuickAddDayNote" in r.url) as ri:
        s1.locator(".quick-entry-item--day-note").first.dispatch_event("mousedown")
    s2.wait_for_function("(d) => !!document.querySelector('th[data-date=\"' + d + '\"] .excel-calendar__day-note-text')", arg=w.d(5), timeout=LIVE_WAIT_MS)
    out["shifts_qe_vs_live_daynote"] = {"s1Status": ri.value.status, "s2Before": before, "s2After": editor_state(s2, origin2),
                                        "s2SeesNewNote": header_chips(s2, w.d(5))}
    ui.shot(s2, "golden_bv03_s2_shifts_after_live_refresh")

    # ---- 2) Overview: S2 typing in the C modal while S1 saves another C ----
    ui.goto(s1, f"/Calendar/Overview?Start={start}")
    ui.goto(s2, f"/Calendar/Overview?Start={start}")
    ui.wait_realtime(s1)
    ui.wait_realtime(s2)
    qe_state = s2.evaluate("() => ({ toggleOn: (document.getElementById('quickEntryToggle')?.className || '').includes('btn-primary'), ls: localStorage.getItem('quickEntryActive') })")
    ui.click_cell_body(s2, ids.row_user(), w.d(4), dbl=True)
    ui.observe(s2, "() => !!document.querySelector('#noteModal.is-open') || !!document.querySelector('.quick-entry-input')", ms=3000)
    out["overview_dblclick_with_qe_on"] = {"qeState": qe_state, "modalOpen": s2.evaluate("() => !!document.querySelector('#noteModal.is-open')"),
                                           "qeInput": s2.evaluate("() => !!document.querySelector('.quick-entry-input')")}
    ui.shot(s2, "golden_bv03_s2_overview_dblclick_qe_on")
    s2.keyboard.press("Escape")
    ui.qe_off(s2)
    ui.click_cell_body(s2, ids.row_user(), w.d(4), dbl=True)
    s2.wait_for_selector("#noteModal.is-open")
    s2.fill("#noteText", "S2 unsaved overview text")
    origin2 = ui.doc_origin(s2)
    before = editor_state(s2, origin2)
    ui.qe_off(s1)
    ui.click_cell_body(s1, ids.row_user(), w.d(5), dbl=True)
    s1.wait_for_selector("#noteModal.is-open")
    s1.fill("#noteText", "QA-C from S1 while S2 edits")
    origin1 = ui.doc_origin(s1)
    with s1.expect_response(lambda r: "handler=SaveNote" in r.url) as ri:
        s1.click("#noteModal .btn-primary")
    ui.wait_new_document(s1, origin1)
    s2_reloaded = True
    try:
        ui.wait_new_document(s2, origin2, timeout=LIVE_WAIT_MS)
    except PlaywrightTimeout:
        s2_reloaded = False
    out["overview_modal_vs_live_note"] = {"s1Status": ri.value.status, "s2Before": before, "s2Reloaded": s2_reloaded,
                                          "s2After": editor_state(s2, origin2)}
    ui.shot(s2, "golden_bv03_s2_overview_after_live_refresh")

    # ---- 3) Chores: does a B note written by S1 reach S2's Chores grid live? ----
    ui.goto(s1, f"/Calendar/Chores?Start={start}")
    ui.goto(s2, f"/Calendar/Chores?Start={start}")
    ui.wait_realtime(s1)
    ui.wait_realtime(s2)
    ui.qe_off(s1)
    cell = ui.cell_selector(ids.row_user(), w.d(4))
    origin2 = ui.doc_origin(s2)
    ui.click_cell_body(s1, ids.row_user(), w.d(4))
    wait_input(s1)
    s1.keyboard.type("QA-B live check")
    with s1.expect_response(lambda r: "QuickAddTextEntry" in r.url) as ri:
        s1.keyboard.press("Enter")
    # "live" = the chip shows up in S2's DOM or S2 loads a new document; confirm the ABSENCE within the observation window
    arrived = ui.observe(s2, "([o, sel]) => performance.timeOrigin !== o || !!(document.querySelector(sel) && document.querySelector(sel).querySelector('[data-entry-type=\"text\"]'))",
                         [origin2, cell], ms=ABSENCE_MS)
    s2_without_reload = text_chips(s2, ids.row_user(), w.d(4)) if arrived and ui.doc_origin(s2) == origin2 else None
    ui.goto(s2, f"/Calendar/Chores?Start={start}")
    out["chores_B_live_propagation"] = {"s1Status": ri.value.status, "arrivedLive": arrived, "s2WithoutReload": s2_without_reload,
                                        "s2AfterReload": text_chips(s2, ids.row_user(), w.d(4))}
    return out


# ======================================================================================================================
# BV-04  re-check of the reported defects B1, B4, B5, B6, E (OnDuty.Notes as CSS), D (Chore.Notes display), touch
# ======================================================================================================================
def _created_duty_rows(before_ids):
    marks = ",".join(str(i) for i in (before_ids or [0]))
    return db.q(f"SELECT o.Id, o.UserId, u.Email, u.DisplayName, o.Type, o.Date, o.CreatedBy FROM OnDuties o JOIN Users u ON u.Id = o.UserId WHERE o.Id NOT IN ({marks})")


def _cleanup_duties(page, rows):
    return [scn.brief(ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]})) for r in rows]


def bv04_defects(g):
    ids, w = g.ids, g.w
    start = w.d(0)
    subj = ids.subject
    out = {}
    _, page = g.login("moladmin_oren")
    net = ui.NetLog(page, "moladmin")

    # ---------- B1: choosing a duty-type item in the On-Call Quick Entry ----------
    ui.goto(page, f"/Calendar/OnCall?Start={start}")
    ui.qe_on(page)
    ui.click_cell_body(page, "dutytype-0", w.d(1))
    wait_input(page)
    items = ui.qe_type(page, "Lead")
    idx = page.evaluate("""() => { const all = Array.from(document.querySelectorAll('.quick-entry-dropdown > *'));
        let inDuty = false;
        for (const el of all) {
          if (el.classList.contains('quick-entry-group-header')) { inDuty = /Day Shifts|כוננ/.test(el.textContent); continue; }
          if (inDuty && el.classList.contains('quick-entry-item')) return el.dataset.index; }
        return null; }""")
    before_ids = [r["Id"] for r in db.q("SELECT Id FROM OnDuties")]
    b1 = {"dropdown": items, "dutyItemIndex": idx}
    if idx is not None:
        with page.expect_response(lambda r: "QuickAddOnDuty" in r.url, timeout=15000) as ri:
            page.locator(f'.quick-entry-dropdown .quick-entry-item[data-index="{idx}"]').dispatch_event("mousedown")
        b1.update(status=ri.value.status, requestBody=ri.value.request.post_data, responseJson=_json_or_none(ri.value))
        page.wait_for_load_state("networkidle")           # On-Call may reload itself on the OnCallChanged event
        created = _created_duty_rows(before_ids)
        b1["createdRows"] = created
        ui.shot(page, "golden_bv04_B1_oncall_after_pick")
        ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
        b1["cleanup"] = _cleanup_duties(page, created)
    out["B1_pick_duty_item"] = b1
    ui.goto(page, f"/Calendar/OnCall?Start={start}")

    # ---------- B5 on On-Call: unmatched text -> "No matches", Tab must not auto-select ----------
    ui.qe_on(page)
    net.clear()
    ui.click_cell_body(page, "dutytype-1", w.d(2))
    wait_input(page)
    dd = ui.qe_type(page, "qqzz nothing")
    page.keyboard.press("Tab")
    gone = ui.observe(page, "() => !document.querySelector('.quick-entry-input')", ms=2000)
    st = page.evaluate("""() => { const i = document.querySelector('.quick-entry-input'); const c = i && i.closest('.excel-calendar__cell');
        return { inputPresent: !!i, value: i ? i.value : null, cell: c ? c.dataset.rowId + ' ' + c.dataset.date : null }; }""")
    out["B5_oncall_tab"] = {"dropdown": dd, "inputGone": gone, "after": st,
                            "posts": [e for e in net.dump() if e["dir"] == "req" and "Telemetry" not in e["url"]]}
    page.keyboard.press("Escape")

    # ---------- E: OnDuty.Notes rendered as CSS (the payload arrives through the existing API) ----------
    ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
    payload = "red; outline: 4px dashed rgb(255, 0, 0)"
    created = scn.post_override(page, "/Api/Calendar/QuickAddOnDuty", {"date": w.d(2), "assigneeId": subj, "onDutyType": 0, "notes": payload})
    ui.goto(page, f"/Calendar/OnCall?Start={start}")
    chip = page.evaluate("""(sel) => { const c = document.querySelector(sel); const a = c && c.querySelector('.excel-calendar__assignment'); if (!a) return null;
        const cs = getComputedStyle(a);
        return { styleAttr: a.getAttribute('style'), dataRoleColor: a.dataset.roleColor, outlineStyle: cs.outlineStyle, outlineWidth: cs.outlineWidth, text: a.textContent.trim() }; }""",
                         ui.cell_selector("dutytype-0", w.d(2)))
    ui.shot(page, "golden_bv04_E_oncall_notes_as_css")
    out["E_onduty_notes_as_css"] = {"seed": created, "chip": chip}
    ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
    rows = db.q("SELECT Id FROM OnDuties WHERE Date = ? AND UserId = ? AND CanceledAt IS NULL", (w.d(2), subj))
    out["E_cleanup"] = _cleanup_duties(page, rows)

    # ---------- D + B4: Chore.Notes display ----------
    ct = db.q("SELECT Id FROM ChoreTypes WHERE MoleculeId = ? AND IsActive = 1 ORDER BY Id LIMIT 1", (ids.mol,))
    body = {"date": w.d(3), "assigneeId": subj, "title": "QA-D chore title", "notes": "QA-D chore notes text", "moleculeId": ids.mol}
    if ct:
        body["choreTypeId"] = ct[0]["Id"]
    resp = scn.post_override(page, "/Api/Calendar/QuickAddChore", body)
    ui.goto(page, f"/Calendar/Chores?Start={start}")
    ui.reveal_row(page, ids.row_user())
    chips = page.evaluate("""(sel) => { const c = document.querySelector(sel);
        return c ? Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({ text: a.textContent.trim().replace(/\\s+/g, ' '), title: a.getAttribute('title') })) : null; }""",
                          ui.cell_selector(ids.row_user(), w.d(3)))
    ui.shot(page, "golden_bv04_D_B4_chores")
    mctx, mine = g.login("alhut1_tzafona")
    # an EXPLICIT range: the default "/My" shows [today, today + 1 month), so whether the chore is listed would depend on the run date
    ui.goto(mine, f"/My?range=custom&customStart={w.d(0)}&customEnd={w.d(7)}")
    my = {"hasNotes": mine.evaluate("() => document.body.innerText.includes('QA-D chore notes text')"),
          "hasTitle": mine.evaluate("() => document.body.innerText.includes('QA-D chore title')"), "url": ui.path_of(mine.url)}
    mctx.close()
    out["D_B4_chore_notes"] = {"choreTypeUsed": bool(ct), "resp": resp, "chips": chips, "myTimeline": my,
                               "db": db.q("SELECT Id, Date, Title, Notes, MoleculeId, CompanyId FROM Chores WHERE Date = ? AND UserId = ? AND CanceledAt IS NULL", (w.d(3), subj))}
    ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
    for r in db.q("SELECT Id FROM Chores WHERE Date = ? AND UserId = ? AND CanceledAt IS NULL", (w.d(3), subj)):
        ui.api_post(page, "/Api/Calendar/DeleteChore", {"id": r["Id"]})

    # ---------- B5 on Shifts: Tab on unmatched text ----------
    ui.qe_on(page)
    net.clear()
    ui.click_cell_body(page, ids.row_shift(ids.st_morning), w.d(4))
    wait_input(page)
    ui.qe_type(page, "zzqq unmatched")
    page.keyboard.press("Tab")
    gone = ui.observe(page, "() => !document.querySelector('.quick-entry-input')", ms=2000)
    st = page.evaluate("""() => { const i = document.querySelector('.quick-entry-input'); const c = i && i.closest('.excel-calendar__cell');
        return { inputPresent: !!i, value: i ? i.value : null, cell: c ? c.dataset.rowId + ' ' + c.dataset.date : null }; }""")
    out["B5_shifts_tab"] = {"inputGone": gone, "state": st, "posts": [e for e in net.dump() if e["dir"] == "req" and "Telemetry" not in e["url"]]}
    page.keyboard.press("Escape")

    # ---------- B6: the Quick Entry help text ----------
    page.click("#quickEntryHelp")
    page.wait_for_selector(".quick-entry-help-modal", state="visible")
    out["B6_help"] = {"text": page.evaluate("() => { const m = document.querySelector('.quick-entry-help-modal'); return m ? m.innerText.replace(/\\s+/g, ' ').slice(0, 3000) : null; }"),
                      "fillHandles": page.evaluate("() => document.querySelectorAll('.fill-handle').length")}
    ui.shot(page, "golden_bv04_B6_help")

    # ---------- Touch (412x915): Quick Entry on a phone ----------
    tctx, tp = g.login("moladmin_oren", viewport={"width": 412, "height": 915}, has_touch=True, is_mobile=True)
    tp.evaluate("() => localStorage.setItem('quickEntryActive', 'true')")
    ui.goto(tp, ids.shifts(start, "shift"))
    touch = {"toggleVisible": tp.locator("#quickEntryToggle").is_visible(),
             "qeActive": tp.evaluate("() => window.quickEntryActive === true"),
             "maxTouchPoints": tp.evaluate("() => navigator.maxTouchPoints")}

    def tap(row, date):
        if ui.reveal_row(tp, row) == "hidden":      # HX-02: a stalled lazy reveal must fail loudly, never be recorded as "tapped: false"
            raise RuntimeError(f"row {row} is still lazily hidden after reveal_row (bv04 touch tap)")
        pt = tp.evaluate(ui.FIND_BODY_POINT_JS, [row, date])
        if pt.get("x") is None:
            tp.evaluate("""([row, date]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]');
                const g = document.querySelector('.excel-calendar'); if (c && g) { g.scrollLeft = Math.max(0, c.offsetLeft - 160); } }""", [row, date])
            pt = tp.evaluate(ui.FIND_BODY_POINT_JS, [row, date])
        if pt.get("x") is None:
            return {"tapped": False}
        top = tp.evaluate("([x, y]) => { const e = document.elementFromPoint(x, y); return e ? (e.className || e.tagName) : null; }", [pt["x"], pt["y"]])
        tp.touchscreen.tap(pt["x"], pt["y"])
        ui.observe(tp, "() => document.querySelectorAll('.bottom-sheet--open').length > 0 || !!document.querySelector('.quick-entry-input') || !!document.querySelector('#noteModal.is-open')", ms=2500)
        return {"tapped": True, "topElementAtPoint": top}

    def sheet_state():
        return tp.evaluate("""() => ({ bodyFlag: document.body.classList.contains('bottom-sheet-open'), openSheets: document.querySelectorAll('.bottom-sheet--open').length,
            qeInput: !!document.querySelector('.quick-entry-input') })""")

    touch["shifts_qe_on_tap"] = {"tap": tap(ids.row_shift(ids.st_morning), w.d(4)), "state": sheet_state()}
    ui.shot(tp, "golden_bv04_touch_shifts_qe_on")
    tp.evaluate("() => localStorage.setItem('quickEntryActive', 'false')")
    ui.goto(tp, f"/Calendar/Chores?Start={start}")
    st = {"tap": tap(ids.row_user(), w.d(5))}
    st["state"] = sheet_state()
    st["state"]["sheetFields"] = tp.evaluate("() => Array.from(document.querySelectorAll('.bottom-sheet--open input, .bottom-sheet--open textarea, .bottom-sheet--open select')).map(e => e.tagName + ':' + (e.placeholder || e.name || e.id || ''))")
    touch["chores_note_mode_tap"] = st
    ui.shot(tp, "golden_bv04_touch_chores")
    ui.goto(tp, f"/Calendar/Overview?Start={start}")
    ui.reveal_row(tp, ids.row_user())
    pt = tp.evaluate(ui.FIND_BODY_POINT_JS, [ids.row_user(), w.d(6)])
    if pt.get("x") is not None:
        tp.touchscreen.tap(pt["x"], pt["y"])
        tp.touchscreen.tap(pt["x"], pt["y"])
        ui.observe(tp, "() => document.querySelectorAll('.bottom-sheet--open').length > 0 || !!document.querySelector('#noteModal.is-open')", ms=2500)
    touch["overview_double_tap"] = {"state": sheet_state(), "modalOpen": tp.evaluate("() => !!document.querySelector('#noteModal.is-open')")}
    out["touch"] = touch
    tctx.close()
    out["network"] = [e for e in net.dump() if "Telemetry" not in e["url"]]
    return out


def _json_or_none(response):
    """The response body as JSON, ``None`` when the body is not JSON (a decode error only - a body that cannot be read at all raises)."""
    try:
        return response.json()
    except ValueError:
        return None
