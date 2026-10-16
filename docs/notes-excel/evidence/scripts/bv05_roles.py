"""BV-05: roles, organizational boundaries, server-side authorization, empty calendars, RTL, keyboard.
Run AFTER bv02/bv03 (it reads the BV- records they created). Isolated instance only."""
from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context, q
from bv_ui import click_cell_body, qe_on, api_post, cell_selector

START = "2026-11-01"
out = {"steps": []}


def step(name, **kw):
    kw["step"] = name
    out["steps"].append(kw)


def header_notes(page, date):
    return page.evaluate(f"""() => Array.from(document.querySelectorAll('th[data-date="{date}"] .excel-calendar__day-note')).map(e => ({{ text: e.querySelector('.excel-calendar__day-note-text').textContent, del: !!e.querySelector('.excel-calendar__day-note-delete') }}))""")


def cell_info(page, row, date):
    return page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector(row, date)}'); if (!c) return 'NO-CELL';
        return {{ add: !!c.querySelector('.excel-calendar__add-btn'), readonlyCls: c.classList.contains('excel-calendar__cell--readonly'),
                 textChips: Array.from(c.querySelectorAll('[data-entry-type="text"]')).map(e => ({{ t: e.textContent.trim(), x: !!e.querySelector('.excel-calendar__remove-btn') }})),
                 ovChips: Array.from(c.querySelectorAll('[data-role-color="overview-note"]')).map(e => e.textContent.trim()),
                 plainNote: (c.querySelector('.excel-calendar__note') || {{}}).textContent || null }}; }}""")


a_note = q("select Id from CalendarDayNotes where Text='BV-A day note one'")
b_note_74 = q("select Id from CalendarTextEntries where Text='BV-B live check'")
step("fixtures", aNote=a_note, bNote74=b_note_74)

with sync_playwright() as p:
    browser = p.chromium.launch(headless=True)

    # ---------- Employee (note-only), user 27 ----------
    c = new_context(browser)
    e = login(c, "emp.tz.alhut@test")
    goto(e, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    step("emp.shifts", readonly=e.evaluate("() => document.querySelector('.excel-calendar').dataset.readonly"),
         qeToggle=e.locator('#quickEntryToggle').count(), canAssign=e.evaluate("() => document.getElementById('quickEntryToggle')?.dataset.canAssign"),
         addBtns=e.evaluate("() => document.querySelectorAll('.excel-calendar__add-btn').length"), headerNotes=header_notes(e, "2026-11-02"))
    if a_note:
        step("emp.api_delete_others_daynote", resp=api_post(e, "/Api/Calendar/DeleteDayNote", {"noteId": a_note[0]["Id"]}))
    r = api_post(e, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-07", "text": "BV-A by employee", "moleculeId": 1, "jobTypeId": 1, "tabId": None})
    step("emp.api_add_daynote", resp=r)
    own = q("select Id from CalendarDayNotes where Text='BV-A by employee'")
    if own:
        step("emp.api_delete_own_daynote", resp=api_post(e, "/Api/Calendar/DeleteDayNote", {"noteId": own[0]["Id"]}))
    if b_note_74:
        step("emp.api_delete_B_on_colleague_row", resp=api_post(e, "/Api/Calendar/DeleteTextEntry", {"id": b_note_74[0]["Id"]}))
    goto(e, f"/Calendar/OnCall?Start={START}")
    step("emp.oncall", readonly=e.evaluate("() => document.querySelector('.excel-calendar') && document.querySelector('.excel-calendar').dataset.readonly"),
         addBtns=e.evaluate("() => document.querySelectorAll('.excel-calendar__add-btn').length"))
    goto(e, f"/Calendar/Overview?Start={START}")
    before = q("select Id, UserId, Date, Text, CreatedByUserId from CalendarTextEntries where EntryType=1 and UserId=74")
    r1 = api_post(e, "/Calendar/Overview?handler=SaveNote", {"userId": 74, "date": "2026-11-06", "note": "BV-C overwritten by employee"})
    after = q("select Id, UserId, Date, Text, CreatedByUserId, UpdatedAt from CalendarTextEntries where EntryType=1 and UserId=74")
    step("emp.overview_overwrite_colleague_C", before=before, resp=r1, after=after)
    c.close()

    # ---------- Cross-desk BR director in molecule 1 (company 2, he-IL) ----------
    c = new_context(browser)
    k = login(c, "kabar.hir@test")
    goto(k, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    step("kabarhir.shifts_alhut", dir=k.evaluate("() => document.documentElement.dir"), lang=k.evaluate("() => document.documentElement.lang"),
         cfg=k.evaluate("() => window.CalendarPageConfig"), headerNotes=header_notes(k, "2026-11-02"))
    shot(k, "bv05_kabarhir_shifts_rtl")
    goto(k, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
    step("kabarhir.byperson_user74", d02=cell_info(k, "user-74", "2026-11-02"), d03=cell_info(k, "user-74", "2026-11-03"))
    goto(k, f"/Calendar/Overview?Start={START}")
    step("kabarhir.overview_rows", rows=k.evaluate("() => document.querySelectorAll('tbody tr[data-row-id]').length"),
         hasUser74=k.evaluate("() => !!document.querySelector('tr[data-row-id=\"user-74\"]')"))
    step("kabarhir.api_overview_note_other_desk", resp=api_post(k, "/Calendar/Overview?handler=SaveNote", {"userId": 27, "date": "2026-11-08", "note": "BV-C cross-desk attempt"}))
    goto(k, f"/Calendar/Team?Start={START}&SelectedCompanyId=1&SelectedJobTypeId=1")
    step("kabarhir.team_company1", status=k.evaluate("() => document.title"), d03=cell_info(k, "user-74", "2026-11-03"))
    # keyboard in RTL: focus a cell and press ArrowLeft (later date in RTL)
    goto(k, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    k.locator(cell_selector("shift-1", "2026-11-02")).focus()
    k.keyboard.press("ArrowLeft")
    step("kabarhir.rtl_arrowleft", focused=k.evaluate("() => document.activeElement && document.activeElement.dataset ? document.activeElement.dataset.date : null"))
    c.close()

    # ---------- Admin of ANOTHER molecule (Ella, molecule 2) ----------
    c = new_context(browser)
    el = login(c, "moladmin.ella@test")
    goto(el, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1")
    step("ella.shifts_m1_requested", cfg=el.evaluate("() => window.CalendarPageConfig"), headerNotes=header_notes(el, "2026-11-02"))
    step("ella.api_add_daynote_m1", resp=api_post(el, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-07", "text": "BV cross-molecule attempt", "moleculeId": 1, "jobTypeId": 1, "tabId": None}))
    step("ella.api_add_text_entry_m1_user", resp=api_post(el, "/Api/Calendar/QuickAddTextEntry", {"userId": 27, "date": "2026-11-07", "text": "BV cross-molecule B"}))
    if a_note:
        step("ella.api_delete_m1_daynote", resp=api_post(el, "/Api/Calendar/DeleteDayNote", {"noteId": a_note[0]["Id"]}))
    c.close()

    # ---------- Empty calendars (owner of the System molecule) ----------
    c = new_context(browser)
    o = login(c, "owner2@test")
    goto(o, "/Calendar/Shifts?Start=2026-09-13&Mode=shift&MoleculeId=9&JobTypeId=2")
    step("owner2.system_molecule_shifts", cfg=o.evaluate("() => window.CalendarPageConfig"), hasGrid=o.evaluate("() => !!document.querySelector('.excel-calendar')"),
         headers=o.evaluate("() => document.querySelectorAll('th.excel-calendar__header-day').length"),
         empty=o.evaluate("() => (document.querySelector('.cal-empty__title') || {}).textContent || null"),
         dbNotesOnThisCalendar=q("select Id, Date, Text from CalendarDayNotes where MoleculeId=9 and JobTypeId=2"))
    shot(o, "bv05_owner2_empty_shifts")
    goto(o, f"/Calendar/Team?Start={START}&SelectedCompanyId=31")
    step("owner2.team_empty_company", hasGrid=o.evaluate("() => !!document.querySelector('.excel-calendar')"),
         headers=o.evaluate("() => document.querySelectorAll('th.excel-calendar__header-day').length"))
    c.close()

    # ---------- Keyboard (LTR, assigner) ----------
    c = new_context(browser)
    m = login(c, "moladmin.oren@test")
    goto(m, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    m.locator(cell_selector("shift-1", "2026-11-02")).focus()
    m.keyboard.press("ArrowRight")
    f1 = m.evaluate("() => document.activeElement.dataset.date")
    m.keyboard.press("Enter")
    m.wait_for_timeout(600)
    sheet = m.evaluate("() => Array.from(document.querySelectorAll('.bottom-sheet')).some(e => getComputedStyle(e).visibility !== 'hidden' && e.getBoundingClientRect().height > 0)")
    step("moladmin.keyboard_ltr", afterArrowRight=f1, enterOpensSheet=sheet)
    goto(m, f"/Calendar/Overview?Start={START}")
    m.locator(cell_selector("user-74", "2026-11-02")).focus()
    m.keyboard.press("Enter")
    m.wait_for_timeout(600)
    step("moladmin.overview_enter", modalOpen=m.evaluate("() => !!document.querySelector('#noteModal.is-open')"),
         qeInput=m.evaluate("() => !!document.querySelector('.quick-entry-input')"),
         keyboardNavLoaded=m.evaluate("() => Array.from(document.scripts).some(s => (s.src||'').includes('calendar-keyboard-nav'))"))
    c.close()

    report(out)
    browser.close()
