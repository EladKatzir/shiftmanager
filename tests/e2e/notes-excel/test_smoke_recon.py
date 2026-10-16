"""Smoke test = BV-01-equivalent reconnaissance of the six calendar views for one persona (read-only).

The preflight in run_e2e.py has already proven the DB wiring; this test proves that login works and that every
calendar view renders for a molecule admin. It uses RELATIVE dates (the first Sunday at least a week ahead), never
the fixed 2026 dates of the research scripts, and performs no write.
"""
import common
import ui

TAGS = ("smoke", "recon")

PERSONA = common.DEFAULT_PERSONA

# (key, path template) - {start} is the Sunday that opens the displayed week
VIEWS = [
    ("shifts_byshift", "/Calendar/Shifts?Start={start}&Mode=shift"),
    ("shifts_byperson", "/Calendar/Shifts?Start={start}&Mode=user"),
    ("chores", "/Calendar/Chores?Start={start}"),
    ("oncall", "/Calendar/OnCall?Start={start}"),
    ("overview", "/Calendar/Overview?Start={start}"),
    ("team", "/Calendar/Team?Start={start}"),
]

PROBE = """() => {
  const g = document.querySelector('.excel-calendar');
  const cells = document.querySelectorAll('.excel-calendar__cell[data-date]');
  const rows = Array.from(document.querySelectorAll('tbody tr[data-row-id]')).map(r => r.getAttribute('data-row-id'));
  const uniq = Array.from(new Set(rows));
  return {
    url: location.pathname + location.search,
    path: location.pathname,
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
    tabs: Array.from(document.querySelectorAll('.cal-tab')).map(t => t.textContent.trim()),
    pageConfig: window.CalendarPageConfig || null,
    readonlyBanner: !!document.querySelector('.excel-calendar__readonly-banner'),
    emptyState: (document.querySelector('.cal-empty__title, .overview-calendar__empty-title') || {}).textContent || null
  };
}"""


def run(ctx):
    start = common.iso(common.future_week_start())
    context, page = ctx.login(PERSONA)
    console_errors = []
    page.on("console", lambda m: console_errors.append(m.text) if m.type == "error" else None)

    results = {}
    problems = []
    for key, template in VIEWS:
        path = template.format(start=start)
        resp = ui.goto(page, path, expect_ok=False)
        info = page.evaluate(PROBE)
        info["httpStatus"] = resp.status if resp else None
        info["requested"] = path
        results[key] = info
        ui.shot(page, f"smoke_{PERSONA}_{key}")

        want_path = ui.path_of(path)
        if info["httpStatus"] != 200:
            problems.append(f"{key}: HTTP {info['httpStatus']}")
        if info["path"] != want_path:
            problems.append(f"{key}: ended on {info['path']} instead of {want_path} (login/AccessDenied redirect?)")
        if not info["hasGrid"]:
            problems.append(f"{key}: no .excel-calendar grid")
        if info["dateHeaders"] < 7:
            problems.append(f"{key}: {info['dateHeaders']} date headers, expected at least 7")
        if info["rowCount"] < 1:
            problems.append(f"{key}: no rows (emptyState={info['emptyState']!r})")

    if results["team"]["readonly"] != "true":
        problems.append(f"team: expected a read-only grid, data-readonly={results['team']['readonly']!r}")
    if not results["shifts_byshift"]["qeToggle"]:
        problems.append(f"shifts_byshift: Quick Entry toggle missing for {PERSONA} (an assigner)")

    out = {"persona": PERSONA, "start": start, "browser": ctx.browser.version, "build": ctx.cfg.build_sha,
           "environment": ctx.cfg.environment, "consoleErrors": console_errors[:20], "results": results,
           "problems": problems}
    ctx.save("recon", out)
    assert not problems, "recon problems: " + "; ".join(problems)
    return {"views": {k: {"rows": v["rowCount"], "headers": v["dateHeaders"]} for k, v in results.items()},
            "consoleErrors": len(console_errors)}
