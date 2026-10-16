"""BV-01: reconnaissance of every calendar for one persona. Read-only (no clicks that write)."""
import sys
from playwright.sync_api import sync_playwright
from bv_common import BASE, login, goto, shot, report, new_context

EMAIL = sys.argv[1] if len(sys.argv) > 1 else "moladmin.oren@test"
TAG = sys.argv[2] if len(sys.argv) > 2 else "moladmin"
START = "2026-11-01"

PAGES = [
    ("shifts_byshift", f"/Calendar/Shifts?Start={START}&Mode=shift"),
    ("shifts_byperson", f"/Calendar/Shifts?Start={START}&Mode=user"),
    ("chores", f"/Calendar/Chores?Start={START}"),
    ("oncall", f"/Calendar/OnCall?Start={START}"),
    ("overview", f"/Calendar/Overview?Start={START}"),
    ("team", f"/Calendar/Team?Start={START}"),
]

PROBE = """() => {
  const g = document.querySelector('.excel-calendar');
  const cells = document.querySelectorAll('.excel-calendar__cell[data-date]');
  const rows = Array.from(document.querySelectorAll('tbody tr[data-row-id]')).map(r => r.getAttribute('data-row-id'));
  const uniq = Array.from(new Set(rows));
  return {
    url: location.pathname + location.search,
    htmlDir: document.documentElement.getAttribute('dir'),
    htmlLang: document.documentElement.lang,
    hasGrid: !!g,
    calendarType: g ? g.dataset.calendarType : null,
    readonly: g ? g.dataset.readonly : null,
    dateHeaders: document.querySelectorAll('th.excel-calendar__header-day').length,
    rowCount: rows.length,
    uniqueRowIds: uniq.length,
    sampleRowIds: uniq.slice(0, 6),
    cellCount: cells.length,
    addButtons: document.querySelectorAll('.excel-calendar__add-btn').length,
    qeToggle: !!document.getElementById('quickEntryToggle'),
    qeCanAssign: document.getElementById('quickEntryToggle')?.dataset.canAssign ?? null,
    dayNoteChips: document.querySelectorAll('.excel-calendar__day-note').length,
    dayNoteTriggers: document.querySelectorAll('.excel-calendar__day-notes-trigger').length,
    textEntryChips: document.querySelectorAll('[data-entry-type="text"]').length,
    overviewNoteChips: document.querySelectorAll('[data-role-color="overview-note"]').length,
    cellNotes: document.querySelectorAll('.excel-calendar__note').length,
    assignmentChips: document.querySelectorAll('.excel-calendar__assignment').length,
    fillHandles: document.querySelectorAll('.fill-handle').length,
    draftBtn: !!document.getElementById('enterDraftBtn'),
    capacityLink: Array.from(document.querySelectorAll('a')).some(a => /CapacityMode=/.test(a.getAttribute('href') || '')),
    tabs: Array.from(document.querySelectorAll('.cal-tab')).map(t => t.textContent.trim()),
    pageConfig: window.CalendarPageConfig || null,
    readonlyBanner: !!document.querySelector('.excel-calendar__readonly-banner'),
    emptyState: (document.querySelector('.cal-empty__title, .overview-calendar__empty-title') || {}).textContent || null,
    qeActiveLS: (function(){ try { return localStorage.getItem('quickEntryActive'); } catch(e) { return 'ERR'; } })()
  };
}"""

with sync_playwright() as p:
    browser = p.chromium.launch(headless=True)
    ctx = new_context(browser)
    page = login(ctx, EMAIL)
    console_errors = []
    page.on("console", lambda m: console_errors.append(m.text) if m.type == "error" else None)
    out = {"persona": EMAIL, "browser": browser.version, "results": {}}
    for name, path in PAGES:
        resp = page.goto(BASE + path, wait_until="domcontentloaded")
        page.wait_for_load_state("networkidle")
        info = page.evaluate(PROBE)
        info["httpStatus"] = resp.status if resp else None
        out["results"][name] = info
        shot(page, f"bv01_{TAG}_{name}")
    out["consoleErrors"] = console_errors[:20]
    report(out)
    browser.close()
