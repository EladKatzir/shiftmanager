"""BV-03: two concurrent sessions — live refresh vs. an in-progress editor (Shifts QE input, Overview C modal,
Chores B note box). Isolated instance only."""
from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context, q, NetLog
from bv_ui import click_cell_body, qe_on, qe_off, cell_selector

START = "2026-11-01"
out = {"steps": []}


def step(name, **kw):
    kw["step"] = name
    out["steps"].append(kw)


def editor_state(page):
    return page.evaluate("""() => { const i = document.querySelector('.quick-entry-input');
        return { inputPresent: !!i, value: i ? i.value : null, focusedTag: document.activeElement ? document.activeElement.tagName : null,
                 modalOpen: !!document.querySelector('#noteModal.is-open'), modalText: (document.getElementById('noteText') || {}).value ?? null,
                 navType: (performance.getEntriesByType('navigation')[0] || {}).type, timeOrigin: performance.timeOrigin }; }""")


with sync_playwright() as p:
    browser = p.chromium.launch(headless=True)
    c1 = new_context(browser)
    c2 = new_context(browser)
    s1 = login(c1, "moladmin.oren@test")
    s2 = login(c2, "kabar.tzafona@test")
    n2 = NetLog(s2, "s2")

    # ---- 1) Shifts: S2 typing in Quick Entry while S1 adds a day note ----
    try:
        url = f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0"
        goto(s1, url)
        goto(s2, url)
        s2.wait_for_timeout(2500)  # let SignalR connect + join
        rt2 = s2.evaluate("() => window.CalendarRealtime && window.CalendarRealtime.getStatus()")
        qe_on(s2)
        click_cell_body(s2, "shift-2", "2026-11-05")
        s2.wait_for_selector(".quick-entry-input", timeout=5000)
        s2.keyboard.type("S2 typing in progress")
        before = editor_state(s2)
        qe_on(s1)
        click_cell_body(s1, "shift-3", "2026-11-06")
        s1.wait_for_selector(".quick-entry-input", timeout=5000)
        s1.keyboard.type("BV-A from S1 during S2 typing")
        s1.wait_for_timeout(400)
        with s1.expect_response(lambda r: "QuickAddDayNote" in r.url) as ri:
            s1.locator(".quick-entry-item--day-note").first.dispatch_event("mousedown")
        s1.wait_for_timeout(5000)
        after = editor_state(s2)
        s2_sees_note = s2.evaluate("""() => Array.from(document.querySelectorAll('th[data-date="2026-11-06"] .excel-calendar__day-note-text')).map(e => e.textContent)""")
        step("shifts.qe_vs_live_daynote", s2Realtime=rt2, s1Status=ri.value.status, s2Before=before, s2After=after, s2SeesNewNote=s2_sees_note)
        shot(s2, "bv03_s2_shifts_after_live_refresh")
    except Exception as ex:
        step("SECTION-FAILED", section='# ---- 1) Shifts: S2 typing in Quick Entry while S1 adds a day note ----', error=str(ex)[:500])

    # ---- 2) Overview: S2 typing in the C modal while S1 saves another C ----
    try:
        goto(s1, f"/Calendar/Overview?Start={START}")
        goto(s2, f"/Calendar/Overview?Start={START}")
        s2.wait_for_timeout(2500)
        qe_state = s2.evaluate("() => ({ toggleOn: (document.getElementById('quickEntryToggle')?.className || '').includes('btn-primary'), ls: localStorage.getItem('quickEntryActive') })")
        click_cell_body(s2, "user-74", "2026-11-05", dbl=True)
        s2.wait_for_timeout(800)
        conflict = s2.evaluate("() => ({ modalOpen: !!document.querySelector('#noteModal.is-open'), qeInput: !!document.querySelector('.quick-entry-input') })")
        step("overview.dblclick_with_qe_on", qeState=qe_state, result=conflict)
        shot(s2, "bv03_s2_overview_dblclick_qe_on")
        s2.keyboard.press("Escape")
        qe_off(s2)
        s2.wait_for_timeout(300)
        click_cell_body(s2, "user-74", "2026-11-05", dbl=True)
        s2.wait_for_selector("#noteModal.is-open", timeout=5000)
        s2.fill("#noteText", "S2 unsaved overview text")
        before = editor_state(s2)
        qe_off(s1)
        s1.wait_for_timeout(300)
        click_cell_body(s1, "user-74", "2026-11-06", dbl=True)
        s1.wait_for_selector("#noteModal.is-open", timeout=5000)
        s1.fill("#noteText", "BV-C from S1 while S2 edits")
        with s1.expect_response(lambda r: "handler=SaveNote" in r.url) as ri:
            s1.click("#noteModal .btn-primary")
        s1.wait_for_timeout(5000)
        after = editor_state(s2)
        step("overview.modal_vs_live_note", s1Status=ri.value.status, s2Before=before, s2After=after)
        shot(s2, "bv03_s2_overview_after_live_refresh")
    except Exception as ex:
        step("SECTION-FAILED", section='# ---- 2) Overview: S2 typing in the C modal while S1 saves another C ----', error=str(ex)[:500])

    # ---- 3) Chores: does a B note written by S1 reach S2's Chores grid live? ----
    try:
        goto(s1, f"/Calendar/Chores?Start={START}")
        goto(s2, f"/Calendar/Chores?Start={START}")
        s2.wait_for_timeout(2500)
        qe_off(s1)
        click_cell_body(s1, "user-74", "2026-11-05")
        s1.wait_for_selector(".quick-entry-input", timeout=5000)
        s1.keyboard.type("BV-B live check")
        with s1.expect_response(lambda r: "QuickAddTextEntry" in r.url) as ri:
            s1.keyboard.press("Enter")
        s1.wait_for_timeout(5000)
        s2_cell = s2.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector("user-74", "2026-11-05")}');
            return c ? Array.from(c.querySelectorAll('[data-entry-type="text"]')).map(e => e.textContent.trim()) : 'NO-CELL'; }}""")
        goto(s2, f"/Calendar/Chores?Start={START}")
        s2_cell_reload = s2.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector("user-74", "2026-11-05")}');
            return c ? Array.from(c.querySelectorAll('[data-entry-type="text"]')).map(e => e.textContent.trim()) : 'NO-CELL'; }}""")
        step("chores.B_live_propagation", s1Status=ri.value.status, s2WithoutReload=s2_cell, s2AfterReload=s2_cell_reload)
    except Exception as ex:
        step("SECTION-FAILED", section="# ---- 3) Chores: does a B note written by S1 reach S2's Chores grid live? ----", error=str(ex)[:500])

    out["s2network"] = n2.dump()
    report(out)
    browser.close()
