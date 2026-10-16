"""BV-02: legacy note systems A/B/C created through their REAL UI paths, then read across calendars.
Runs ONLY against the isolated instance (DB copy). Disposable data is prefixed BV-."""
from playwright.sync_api import sync_playwright
from bv_common import BASE, login, goto, shot, report, new_context, q, NetLog
from bv_ui import click_cell_body, qe_on, qe_off, dropdown_items, cell_selector

START = "2026-11-01"
D_A = "2026-11-02"   # day note date
D_B = "2026-11-02"   # person text entry date
D_C = "2026-11-03"   # overview note date
EMP_ID = 74          # alhut1.tzafona@test (company 1, Alhut, DoesChores=1)

out = {"steps": []}


def step(name, **kw):
    kw["step"] = name
    out["steps"].append(kw)


with sync_playwright() as p:
    browser = p.chromium.launch(headless=True)
    ctx = new_context(browser)
    page = login(ctx, "moladmin.oren@test")
    net = NetLog(page, "moladmin")

    # ---------------- A: CalendarDayNote via Quick Entry "Add day note" (By Shift) ----------------
    goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    step("A.load", url=page.url, cfg=page.evaluate("() => window.CalendarPageConfig"))
    before = q("select count(*) n from CalendarDayNotes")[0]["n"]
    on = qe_on(page)
    pt = click_cell_body(page, "shift-1", D_A)
    page.wait_for_selector(".quick-entry-input", timeout=5000)
    page.keyboard.type("BV-A day note three")
    page.wait_for_timeout(500)
    items = dropdown_items(page)
    step("A.dropdown", qeOn=on, clickPoint=pt, items=items)
    with page.expect_response(lambda r: "QuickAddDayNote" in r.url) as ri:
        page.locator(".quick-entry-item--day-note").first.dispatch_event("mousedown")
    resp = ri.value
    page.wait_for_timeout(1500)
    chips = page.evaluate(f"""() => Array.from(document.querySelectorAll('th[data-date="{D_A}"] .excel-calendar__day-note-text')).map(e => e.textContent)""")
    after = q("select count(*) n from CalendarDayNotes")[0]["n"]
    row = q("select Id, Date, Text, MoleculeId, JobTypeId, TabId, CompanyId, CreatedByUserId from CalendarDayNotes order by Id desc limit 1")
    step("A.created", status=resp.status, chipsInHeader=chips, dbBefore=before, dbAfter=after, dbRow=row,
         instancesForCell=q("select count(*) n from ShiftInstances where ShiftTypeId=1 and WorkDate=?", (D_A,))[0]["n"])
    shot(page, "bv02_A_byshift_after_add")

    goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
    step("A.byperson_same_calendar", chips=page.evaluate(f"""() => Array.from(document.querySelectorAll('th[data-date="{D_A}"] .excel-calendar__day-note-text')).map(e => e.textContent)"""))
    goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=3")
    step("A.other_jobtype_text", chips=page.evaluate(f"""() => Array.from(document.querySelectorAll('th[data-date="{D_A}"] .excel-calendar__day-note-text')).map(e => e.textContent)"""))
    goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=1")
    step("A.real_tab_geo", chips=page.evaluate(f"""() => Array.from(document.querySelectorAll('th[data-date="{D_A}"] .excel-calendar__day-note-text')).map(e => e.textContent)"""),
         activeTab=page.evaluate("() => window.CalendarPageConfig && window.CalendarPageConfig.activeTabId"))
    goto(page, f"/Calendar/Chores?Start={START}")
    step("A.chores_header", chips=page.evaluate(f"""() => document.querySelectorAll('th[data-date="{D_A}"] .excel-calendar__day-note').length"""))
    goto(page, f"/Calendar/OnCall?Start={START}")
    step("A.oncall_header", chips=page.evaluate(f"""() => document.querySelectorAll('th[data-date="{D_A}"] .excel-calendar__day-note').length"""))
    goto(page, f"/Calendar/Overview?Start={START}")
    step("A.overview_header", chips=page.evaluate(f"""() => document.querySelectorAll('th[data-date="{D_A}"] .excel-calendar__day-note').length"""))

    # ---------------- B: CalendarTextEntry/QuickEntry via Chores note box (Quick Entry OFF) ----------------
    goto(page, f"/Calendar/Chores?Start={START}")
    qe_off(page)
    beforeB = q("select count(*) n from CalendarTextEntries where EntryType=0")[0]["n"]
    pt = click_cell_body(page, f"user-{EMP_ID}", D_B)
    page.wait_for_selector(".quick-entry-input", timeout=5000)
    ph = page.locator(".quick-entry-input").get_attribute("placeholder")
    ml = page.locator(".quick-entry-input").get_attribute("maxlength")
    page.keyboard.type("BV-B person text")
    with page.expect_response(lambda r: "QuickAddTextEntry" in r.url) as ri:
        page.keyboard.press("Enter")
    resp = ri.value
    page.wait_for_timeout(1500)
    chip = page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector(f"user-{EMP_ID}", D_B)}');
        const t = c && c.querySelector('[data-entry-type="text"]'); return t ? {{ text: t.textContent.trim(), hasRemove: !!t.querySelector('.excel-calendar__remove-btn'), removable: t.dataset.removable }} : null; }}""")
    rowB = q("select Id, UserId, Date, Text, EntryType, CompanyId, CreatedByUserId from CalendarTextEntries order by Id desc limit 1")
    notif = q("select count(*) n from UserNotifications where UserId=? and Message like '%BV-B%'", (EMP_ID,))
    step("B.created", placeholder=ph, maxlength=ml, status=resp.status, chip=chip, dbBefore=beforeB, dbRow=rowB, notificationsToSubject=notif)
    shot(page, "bv02_B_chores_after_add")

    def text_chips(selector_cell):
        return page.evaluate(f"""() => {{ const c = document.querySelector('{selector_cell}'); if (!c) return 'NO-CELL';
            return {{ chips: Array.from(c.querySelectorAll('[data-entry-type="text"]')).map(e => e.textContent.trim()),
                     badges: Array.from(c.querySelectorAll('.excel-calendar__text-entry')).map(e => e.textContent.trim()),
                     ovChips: Array.from(c.querySelectorAll('[data-role-color="overview-note"]')).map(e => e.textContent.trim()),
                     ovBadge: Array.from(c.querySelectorAll('.excel-calendar__badge--note')).map(e => e.getAttribute('title')),
                     plainNote: (c.querySelector('.excel-calendar__note') || {{}}).textContent || null }}; }}""")

    goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
    step("B.shifts_byperson", cell=text_chips(cell_selector(f"user-{EMP_ID}", D_B)))
    goto(page, f"/Calendar/Overview?Start={START}")
    step("B.overview", cell=text_chips(cell_selector(f"user-{EMP_ID}", D_B)))
    goto(page, f"/Calendar/Team?Start={START}&SelectedCompanyId=1&SelectedJobTypeId=1")
    step("B.team", cell=text_chips(cell_selector(f"user-{EMP_ID}", D_B)))

    # ---------------- C: CalendarTextEntry/OverviewNote via Overview double-click ----------------
    goto(page, f"/Calendar/Overview?Start={START}")
    beforeC = q("select count(*) n from CalendarTextEntries where EntryType=1")[0]["n"]
    click_cell_body(page, f"user-{EMP_ID}", D_C, dbl=True)
    page.wait_for_selector("#noteModal.is-open", timeout=5000)
    modal = page.evaluate("() => ({ text: document.getElementById('noteText').value, deleteHidden: document.getElementById('deleteNoteBtn').hidden, userName: document.getElementById('noteUserName').textContent })")
    page.fill("#noteText", "BV-C overview note")
    with page.expect_response(lambda r: "handler=SaveNote" in r.url) as ri:
        page.click("#noteModal .btn-primary")
    resp = ri.value
    page.wait_for_load_state("networkidle")
    page.wait_for_timeout(800)
    rowC = q("select Id, UserId, Date, Text, EntryType, CompanyId, CreatedByUserId from CalendarTextEntries where EntryType=1 order by Id desc limit 1")
    step("C.created", modalOnOpen=modal, status=resp.status, dbBefore=beforeC, dbRow=rowC, cell=text_chips(cell_selector(f"user-{EMP_ID}", D_C)))
    shot(page, "bv02_C_overview_after_add")
    goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
    step("C.shifts_byperson", cell=text_chips(cell_selector(f"user-{EMP_ID}", D_C)))
    goto(page, f"/Calendar/Chores?Start={START}")
    step("C.chores", cell=text_chips(cell_selector(f"user-{EMP_ID}", D_C)))
    goto(page, f"/Calendar/Team?Start={START}&SelectedCompanyId=1&SelectedJobTypeId=1")
    step("C.team", cell=text_chips(cell_selector(f"user-{EMP_ID}", D_C)))

    out["network"] = net.dump()
    report(out)
    browser.close()
