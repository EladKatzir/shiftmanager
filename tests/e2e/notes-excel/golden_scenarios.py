"""Golden-baseline scenarios: BV-01 .. BV-08 equivalents of the notes-excel research (``evidence/scripts/bv0*.py``).

Every scenario is the research script re-written for the harness:

* dates are OFFSETS of the run's clean window (``common.Window``: weeks a / b / c = the research weeks 11-01 / 11-08 / 11-15),
  computed at run time and recorded in the evidence - never fixed calendar dates;
* entity ids (molecule 1, job type 1, user 74, shift types 1-3 ...) are resolved from the DB by name / e-mail (``scn.Ids``);
* waits are conditions (``wait_for_function``, ``expect_response``, ``ui.observe`` for "does not happen" checks) - no sleeps;
* the result of a scenario is a dict of named steps; ``baselines.normalize`` turns ids / timestamps / dates into placeholders.

The captured values are what the app does TODAY (e02fd55): that includes known defects the redesign fixes (DEF-RLD reload,
the Quick Entry input destroyed by a live refresh, DEF-AES ...). They are a regression baseline, not a statement of correctness.
Run ``python golden_scenarios.py bv02 bv03`` for a development capture of single scenarios.
"""
import json
import os
import sys
import time

import common
import db
import host_alerts
import scn
import ui

QE_INPUT = ".quick-entry-input"


def mark(msg):
    """Development aid: ``SM_TRACE=1`` prints a progress marker with the time (to see where a scenario waits)."""
    if os.environ.get("SM_TRACE"):
        print(f"[{time.strftime('%H:%M:%S')}] {msg}", flush=True)


class G:
    """Scenario context: browser, the clean window, resolved ids, and the contexts to close."""

    def __init__(self, ctx, window):
        self.ctx = ctx
        self.browser = ctx.browser
        self.w = window
        self.ids = scn.Ids()
        self.admin_id = db.user_id("moladmin_oren")
        self.meta = {}           # run-derived facts a scenario chose (e.g. the month of a month-view probe): they go to the baseline ``meta``, never ``data``
        self._contexts = []

    def login(self, alias, password=None, **ctx_kw):
        c = ui.new_context(self.browser, **ctx_kw)
        self._contexts.append(c)
        return c, ui.login(c, alias, password)

    def close(self):
        for c in self._contexts:
            self.ctx.close_context(c, where="golden scenario")     # a context that fails to close is RECORDED in ctx.notes, never swallowed
        self._contexts = []


def wait_input(page, ms=15000):
    page.wait_for_selector(QE_INPUT, state="visible", timeout=ms)


def text_chips(page, row, date):
    """The legacy-note renderings inside one cell (B chips, C chips, plain note, badges)."""
    return page.evaluate("""([row, date]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]');
        if (!c) return 'NO-CELL';
        return { chips: Array.from(c.querySelectorAll('[data-entry-type="text"]')).map(e => e.textContent.trim().replace(/\\s+/g, ' ')),
                 hasRemove: Array.from(c.querySelectorAll('[data-entry-type="text"]')).map(e => !!e.querySelector('.excel-calendar__remove-btn')),
                 badges: Array.from(c.querySelectorAll('.excel-calendar__text-entry')).map(e => e.textContent.trim()),
                 ovChips: Array.from(c.querySelectorAll('[data-role-color="overview-note"]')).map(e => e.textContent.trim()),
                 ovBadge: Array.from(c.querySelectorAll('.excel-calendar__badge--note')).map(e => e.getAttribute('title')),
                 plainNote: (c.querySelector('.excel-calendar__note') || {}).textContent || null }; }""", [row, date])


def header_chips(page, date):
    return page.evaluate("""(d) => Array.from(document.querySelectorAll('th[data-date="' + d + '"] .excel-calendar__day-note-text')).map(e => e.textContent)""", date)


def header_count(page, date):
    return page.evaluate("""(d) => document.querySelectorAll('th[data-date="' + d + '"] .excel-calendar__day-note').length""", date)


def page_config(page):
    return page.evaluate("() => window.CalendarPageConfig || null")


# ======================================================================================================================
# BV-01  reconnaissance of the six views (read-only)
# ======================================================================================================================
RECON_PROBE = """() => {
  const g = document.querySelector('.excel-calendar');
  const cells = document.querySelectorAll('.excel-calendar__cell[data-date]');
  const rows = Array.from(document.querySelectorAll('tbody tr[data-row-id]')).map(r => r.getAttribute('data-row-id'));
  const uniq = Array.from(new Set(rows));
  return {
    url: location.pathname + location.search,
    htmlDir: document.documentElement.getAttribute('dir'),
    htmlLang: document.documentElement.lang,
    calendarModesAttr: document.documentElement.getAttribute('data-calendar-modes'),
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
    qeActiveLS: (function () { try { return localStorage.getItem('quickEntryActive'); } catch (e) { return 'ERR'; } })()
  };
}"""


def bv01_recon(g):
    """BV-01: the six views for a molecule admin and for a cross-desk, he-IL (RTL) director."""
    start = g.w.d(0)
    pages = [
        ("shifts_byshift", g.ids.shifts(start, "shift")),
        ("shifts_byperson", g.ids.shifts(start, "user")),
        ("chores", f"/Calendar/Chores?Start={start}"),
        ("oncall", f"/Calendar/OnCall?Start={start}"),
        ("overview", f"/Calendar/Overview?Start={start}"),
        ("team", f"/Calendar/Team?Start={start}"),
    ]
    out = {}
    for alias in ("moladmin_oren", "kabar_hir"):
        _, page = g.login(alias)
        errors = []
        page.on("console", lambda m, errors=errors: errors.append(m) if m.type == "error" else None)
        res = {}
        for name, path in pages:
            resp = ui.goto(page, path, expect_ok=False)
            info = page.evaluate(RECON_PROBE)
            info["httpStatus"] = resp.status if resp else None
            res[name] = info
        # The app rate-limits its own telemetry beacon (POST /Api/Telemetry answers 429 when the harness loads pages in quick succession).
        # That resource error is filtered by WHERE it came from (the telemetry URL), not by a substring of the text; everything else is kept.
        res["consoleErrors"] = [m.text for m in errors if not (("/Api/Telemetry" in (m.location or {}).get("url", "")) and "429" in m.text)]
        out[alias] = res
    return out


# ======================================================================================================================
# BV-02  the three legacy note systems created through their REAL UI paths, then read across calendars
# ======================================================================================================================
def bv02_legacy(g):
    ids, w = g.ids, g.w
    start = w.d(0)
    d_a, d_b, d_c = w.d(1), w.d(1), w.d(2)
    subj = ids.subject
    out = {}
    _, page = g.login("moladmin_oren")

    # ---- A: CalendarDayNote via Quick Entry "Add day note" (By Shift) ----
    ui.goto(page, ids.shifts(start, "shift"))
    out["A_load_cfg"] = page_config(page)
    before = db.count("CalendarDayNotes")
    on = ui.qe_on(page)
    pt = ui.click_cell_body(page, ids.row_shift(ids.st_morning), d_a)
    wait_input(page)
    items = ui.qe_type(page, "QA-A golden day note")
    with page.expect_response(lambda r: "QuickAddDayNote" in r.url) as ri:
        page.locator(".quick-entry-item--day-note").first.dispatch_event("mousedown")
    resp = ri.value
    page.wait_for_function("(d) => !!document.querySelector('th[data-date=\"' + d + '\"] .excel-calendar__day-note-text')", arg=d_a)
    row = db.q("SELECT Id, Date, Text, MoleculeId, JobTypeId, TabId, CompanyId, CreatedByUserId FROM CalendarDayNotes ORDER BY Id DESC LIMIT 1")
    out["A_created"] = {"qeOn": on, "dropdown": items, "status": resp.status, "chipsInHeader": header_chips(page, d_a),
                        "dbDelta": db.count("CalendarDayNotes") - before, "dbRow": row,
                        "instancesForCell": db.count("ShiftInstances", "ShiftTypeId = ? AND WorkDate = ?", (ids.st_morning, d_a))}
    ui.shot(page, "golden_bv02_A_byshift_after_add")
    ui.goto(page, ids.shifts(start, "user"))
    out["A_byperson_same_calendar"] = header_chips(page, d_a)
    ui.goto(page, f"/Calendar/Shifts?Start={start}&Mode=shift&MoleculeId={ids.mol}&JobTypeId={ids.jt_text}")
    out["A_other_jobtype_text"] = header_chips(page, d_a)
    ui.goto(page, ids.shifts(start, "shift", tab=ids.tab_geo))
    out["A_real_tab_geo"] = {"chips": header_chips(page, d_a), "activeTab": page.evaluate("() => window.CalendarPageConfig && window.CalendarPageConfig.activeTabId")}
    ui.goto(page, f"/Calendar/Chores?Start={start}")
    out["A_chores_header"] = header_count(page, d_a)
    ui.goto(page, f"/Calendar/OnCall?Start={start}")
    out["A_oncall_header"] = header_count(page, d_a)
    ui.goto(page, f"/Calendar/Overview?Start={start}")
    out["A_overview_header"] = header_count(page, d_a)

    # ---- B: CalendarTextEntry / person text via the Chores note box (Quick Entry OFF) ----
    ui.goto(page, f"/Calendar/Chores?Start={start}")
    ui.qe_off(page)
    before_b = db.count("CalendarTextEntries", "EntryType = 0")
    ui.click_cell_body(page, ids.row_user(), d_b)
    wait_input(page)
    inp = page.locator(QE_INPUT)
    placeholder, maxlength = inp.get_attribute("placeholder"), inp.get_attribute("maxlength")
    page.keyboard.type("QA-B golden person text")
    with page.expect_response(lambda r: "QuickAddTextEntry" in r.url) as ri:
        page.keyboard.press("Enter")
    resp = ri.value
    cell = ui.cell_selector(ids.row_user(), d_b)
    page.wait_for_function("(sel) => { const c = document.querySelector(sel); return !!c && !!c.querySelector('[data-entry-type=\"text\"]'); }", arg=cell)
    chip = page.evaluate("""(sel) => { const c = document.querySelector(sel); const t = c && c.querySelector('[data-entry-type="text"]');
        return t ? { text: t.textContent.trim().replace(/\\s+/g, ' '), hasRemove: !!t.querySelector('.excel-calendar__remove-btn'), removable: t.dataset.removable } : null; }""", cell)
    out["B_created"] = {
        "placeholder": placeholder, "maxlength": maxlength, "status": resp.status, "chip": chip,
        "dbDelta": db.count("CalendarTextEntries", "EntryType = 0") - before_b,
        "dbRow": db.q("SELECT Id, UserId, Date, Text, EntryType, CompanyId, CreatedByUserId FROM CalendarTextEntries ORDER BY Id DESC LIMIT 1"),
        # notifications are written by a background worker after the response: wait for the first one, record "was notified"
        "subjectNotified": bool(db.wait_for(lambda: db.count("UserNotifications", "UserId = ? AND Message LIKE '%QA-B golden%'", (subj,)),
                                            what="the notification to the subject of the B note")),
    }
    ui.shot(page, "golden_bv02_B_chores_after_add")
    ui.goto(page, ids.shifts(start, "user"))
    out["B_shifts_byperson"] = text_chips(page, ids.row_user(), d_b)
    ui.goto(page, f"/Calendar/Overview?Start={start}")
    out["B_overview"] = text_chips(page, ids.row_user(), d_b)
    ui.goto(page, f"/Calendar/Team?Start={start}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}")
    out["B_team"] = text_chips(page, ids.row_user(), d_b)

    # ---- C: CalendarTextEntry / OverviewNote via the Overview double-click modal ----
    ui.goto(page, f"/Calendar/Overview?Start={start}")
    before_c = db.count("CalendarTextEntries", "EntryType = 1")
    ui.click_cell_body(page, ids.row_user(), d_c, dbl=True)
    page.wait_for_selector("#noteModal.is-open")
    modal = page.evaluate("() => ({ text: document.getElementById('noteText').value, deleteHidden: document.getElementById('deleteNoteBtn').hidden, userName: document.getElementById('noteUserName').textContent })")
    page.fill("#noteText", "QA-C golden overview note")
    origin = ui.doc_origin(page)
    with page.expect_response(lambda r: "handler=SaveNote" in r.url) as ri:
        page.click("#noteModal .btn-primary")
    resp = ri.value
    ui.wait_new_document(page, origin)      # the Overview reloads itself after a save
    ui.reveal_row(page, ids.row_user())
    out["C_created"] = {"modalOnOpen": modal, "status": resp.status, "dbDelta": db.count("CalendarTextEntries", "EntryType = 1") - before_c,
                        "dbRow": db.q("SELECT Id, UserId, Date, Text, EntryType, CompanyId, CreatedByUserId FROM CalendarTextEntries WHERE EntryType = 1 ORDER BY Id DESC LIMIT 1"),
                        "cell": text_chips(page, ids.row_user(), d_c)}
    ui.shot(page, "golden_bv02_C_overview_after_add")
    ui.goto(page, ids.shifts(start, "user"))
    out["C_shifts_byperson"] = text_chips(page, ids.row_user(), d_c)
    ui.goto(page, f"/Calendar/Chores?Start={start}")
    out["C_chores"] = text_chips(page, ids.row_user(), d_c)
    ui.goto(page, f"/Calendar/Team?Start={start}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}")
    out["C_team"] = text_chips(page, ids.row_user(), d_c)
    return out


def scenarios():
    """The scenarios in execution order (later ones read what earlier ones created, as in the research)."""
    import golden_scenarios_b as b
    import golden_scenarios_c as c
    return {
        "bv01": bv01_recon,
        "bv02": bv02_legacy,
        "bv03": b.bv03_refresh,
        "bv04": b.bv04_defects,
        "bv05": c.bv05_roles,
        "bv06": c.bv06_timeoff,
        "bv07": c.bv07_misc,
        "bv08": c.bv08_shape,
    }


def capture(ctx, window, only=None):
    """Run the scenarios in order -> ``{name: result}`` (raw; the caller normalizes)."""
    g = G(ctx, window)
    out = {"scenarios": {}}      # the window is recorded in the baseline meta
    try:
        for name, fn in scenarios().items():
            if only and name not in only:
                continue
            out["scenarios"][name] = fn(g)
            g.close()
        if g.meta:
            out["_meta"] = g.meta        # popped by the caller (capture_baselines / main): not part of the compared data
    finally:
        g.close()
    return out


def normalized_dump(data, nctx):
    """The text ``python golden_scenarios.py`` prints: the captured scenarios normalized like a committed baseline, redacted, in full."""
    import baselines
    return json.dumps(common.redact_obj(baselines.normalize(data, nctx)), ensure_ascii=False, indent=1)


def main(argv):
    import baselines
    from playwright.sync_api import sync_playwright
    import run_e2e
    try:
        cfg = common.load_config()
    except common.ConfigError as ex:
        print(f"CONFIG ERROR: {ex}", file=sys.stderr)
        return 3
    only = set(argv) or None
    anchor = db.first_clean_week(weeks=1)        # like capture_baselines: the session anchor is taken before the first capture consumes a week
    window = db.clean_window(weeks=3)
    nctx = baselines.NormCtx.for_run(window.start, anchor, cfg)
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        ctx = run_e2e.Ctx(cfg, pw, browser)
        try:
            with host_alerts.exclude_disk_alerts() as host:      # like capture_baselines: the dump does not depend on the host's free disk (HX-03)
                data = capture(ctx, window, only)
            probe_meta = data.pop("_meta", None)        # not part of the dump (the baseline keeps it in meta)
        finally:
            ctx.close_contexts()
            browser.close()
    print(normalized_dump(data, nctx))
    for note in ctx.notes:
        print(f"NOTE: {note}", file=sys.stderr)
    if probe_meta:
        print(f"NOTE: probe choices (baseline meta): {json.dumps(probe_meta)}", file=sys.stderr)
    print(f"NOTE: host disk-space alerts excluded (baseline meta): {json.dumps(host.meta_fields(), ensure_ascii=False)}", file=sys.stderr)
    errors = baselines.find_harness_errors(data)
    for e in errors:
        print(f"HARNESS ERROR: {e}", file=sys.stderr)
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
