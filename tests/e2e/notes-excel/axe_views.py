"""BV-21 screen-reader proxy (ported from ``evidence/round2/scripts/bv21_a11y.py``): axe-core per view + accessible names of the
note-bearing elements. NOT a substitute for NVDA / JAWS / Narrator.

* axe-core 4.10.2 is injected from ``lib/axe.min.js`` into a context created with ``bypass_csp=True`` (the app CSP blocks CDNs
  and ``eval``); no other context ever gets it.
* For each persona (LTR ``moladmin_oren``, RTL he-IL ``kabar_hir``) and each of the six views: the violations of the whole
  document as ``{id, impact, nodes}`` sorted by id. Dates are the run's relative window (``common.Window``).
* ``names`` = accessible names of grid / header / chip / note elements on By Person and By Shift (the display fixtures
  ``QA-A/B/C fixture-axe`` give the note-bearing elements something to describe), the Overview note modal and the Chores note box.

``new_violations(golden, current)`` is the "no new violations" rule of 05 section 15: a rule id that did not fail before, or a
rule with MORE failing nodes. Fewer violations are an improvement and never a failure.
"""
import datetime

import baselines
import common
import scn
import ui
from fixtures import bv11_fixtures
from golden_scenarios import wait_input

AXE_VERSION = "4.10.2"
PERSONAS = ("moladmin_oren", "kabar_hir")

NAMES_JS = r"""() => {
  const pick = (sel, n) => Array.from(document.querySelectorAll(sel)).slice(0, n).map(e => ({
     tag: e.tagName.toLowerCase(), role: e.getAttribute('role'), aria: e.getAttribute('aria-label'), title: e.getAttribute('title'),
     text: (e.textContent || '').replace(/\s+/g, ' ').trim().slice(0, 50), tabindex: e.getAttribute('tabindex') }));
  return { grid: pick('.excel-calendar table, .excel-calendar [role=grid]', 1), headerDay: pick('th.excel-calendar__header-day', 2),
           dayNote: pick('.excel-calendar__day-note', 2), dayNoteDelete: pick('.excel-calendar__day-note-delete', 2),
           cell: pick('.excel-calendar__cell', 2), addBtn: pick('.excel-calendar__add-btn', 2),
           textChip: pick('[data-entry-type="text"]', 2), ovChip: pick('[data-role-color="overview-note"]', 2),
           plainNote: pick('.excel-calendar__note', 2), assignment: pick('.excel-calendar__assignment', 2) };
}"""


def aria_snapshot(page, selector):
    """The complete ARIA snapshot of the element ``selector`` - or a ``_harnessError`` marker when Playwright cannot take it. An exception
    name is never baseline data: the marker makes the capture (``baselines.assert_no_harness_errors``) and the test (``baselines.check``) fail."""
    try:
        return page.locator(selector).aria_snapshot()
    except Exception as ex:  # noqa: BLE001 - recorded as a harness-error marker, see above
        first = (str(ex).splitlines() or [""])[0][:160]
        return {baselines.HARNESS_ERROR_KEY: f"aria_snapshot({selector}) failed: {type(ex).__name__}: {first}"}


def _violations(page, selector=None):
    res = ui.run_axe(page, selector)
    if res["version"] != AXE_VERSION:
        raise RuntimeError(f"axe {res['version']} ran, expected {AXE_VERSION} (lib/axe.min.js)")
    # axe calls the rule name "id"; baselines.normalize masks keys named "id" (row ids), so store it as "rule"
    violations = sorted(({"rule": v["id"], "impact": v["impact"], "nodes": v["nodes"]} for v in res["violations"]), key=lambda v: v["rule"])
    return {"violations": violations, "passes": res["passes"], "incomplete": res["incomplete"]}


def views_for(window, ids):
    start = window.d(0)
    return [
        ("shifts_byshift", ids.shifts(start, "shift")),
        ("shifts_byperson", ids.shifts(start, "user")),
        ("chores", f"/Calendar/Chores?Start={start}"),
        ("oncall", f"/Calendar/OnCall?Start={start}"),
        ("overview", f"/Calendar/Overview?Start={start}"),
        ("team", f"/Calendar/Team?Start={start}"),
    ]


def capture(ctx, window):
    """-> payload dict (raw). Creates the display fixtures of ``window`` first (``QA-*-axe``)."""
    ids = scn.Ids()
    browser = ctx.browser
    bv11_fixtures.ensure_display_fixtures(browser, window, suffix="-axe")
    out = {"axeVersion": AXE_VERSION, "views": {}, "names": {}}
    current_week = {}
    for alias in PERSONAS:
        context = ui.new_context(browser, bypass_csp=True)       # CSP bypass for the test-only axe injection
        try:
            page = ui.login(context, alias)
            for key, path in views_for(window, ids):
                ui.goto(page, path)
                out["views"][f"{alias}/{key}"] = _violations(page)
            if alias == "moladmin_oren":
                ui.goto(page, ids.shifts(window.d(0), "user"))
                out["names"]["byperson"] = page.evaluate(NAMES_JS)
                out["names"]["byperson_grid_axe"] = _violations(page, ".excel-calendar")
                ui.goto(page, ids.shifts(window.d(0), "shift"))
                out["names"]["byshift"] = page.evaluate(NAMES_JS)
                out["names"]["byshift_grid_axe"] = _violations(page, ".excel-calendar")
                switch_on = bv11_fixtures.annotations_switch_on()
                if switch_on:
                    # QA-02b1: with FF_CALENDAR_ANNOTATIONS ON the legacy Overview note modal and the legacy Chores note box are not offered (Cell Notes / Free Text replace them): the two
                    # probes are recorded as not applicable (strings: ``violation_map`` compares dicts only), the row's accessible tree is still taken
                    out["names"]["overview_modal_axe"] = "n/a: the legacy Overview note modal is not offered with the switch ON"
                    out["names"]["overview_modal"] = None
                    out["names"]["chores_notebox"] = None
                    ui.goto(page, f"/Calendar/Chores?Start={window.d(0)}")
                    out["names"]["chores_aria_snapshot_row"] = aria_snapshot(page, f'tr[data-row-id="{ids.row_user()}"]')
                else:
                    # Overview note modal
                    ui.goto(page, f"/Calendar/Overview?Start={window.d(0)}")
                    ui.qe_off(page)
                    ui.click_cell_body(page, ids.row_user(), window.d(3), dbl=True)
                    opened = ui.observe(page, "() => !!document.querySelector('#noteModal.is-open')", ms=5000)
                    out["names"]["overview_modal_axe"] = _violations(page, "#noteModal") if opened else "modal not open"
                    out["names"]["overview_modal"] = page.evaluate("""() => { const m = document.querySelector('#noteModal'); if (!m) return null;
                        return {role: m.getAttribute('role'), ariaModal: m.getAttribute('aria-modal'), labelledby: m.getAttribute('aria-labelledby'),
                                textareaLabel: (() => { const t = m.querySelector('textarea'); if (!t) return null; const l = t.id && document.querySelector('label[for="' + t.id + '"]');
                                    return {aria: t.getAttribute('aria-label'), label: l ? l.textContent.trim() : null, placeholder: t.placeholder}; })(),
                                focusInside: m.contains(document.activeElement)}; }""")
                    page.keyboard.press("Escape")
                    # Chores note box
                    ui.goto(page, f"/Calendar/Chores?Start={window.d(0)}")
                    ui.qe_off(page)
                    ui.click_cell_body(page, ids.row_user(), window.d(4))
                    wait_input(page)
                    out["names"]["chores_notebox"] = page.evaluate("""() => { const t = Array.from(document.querySelectorAll('textarea, input[type=text]')).find(e => e.offsetParent && /note|הערה/i.test(e.placeholder || ''));
                        return t ? {aria: t.getAttribute('aria-label'), labelledby: t.getAttribute('aria-labelledby'), placeholder: t.placeholder, focused: document.activeElement === t} : null; }""")
                    out["names"]["chores_aria_snapshot_row"] = aria_snapshot(page, f'tr[data-row-id="{ids.row_user()}"]')
                    page.keyboard.press("Escape")
                # informational: the CURRENT week (past columns and today) - depends on the data of the day, so it is
                # evidence in meta, never part of the compared payload
                this_week = common.week_start(datetime.date.today())
                today_week = this_week.isoformat()
                for key, path in views_for(common.Window(this_week), ids):
                    ui.goto(page, path)
                    current_week[key] = _violations(page)
        finally:
            context.close()
    out["_informational"] = {"currentWeekStart": today_week, "moladmin_oren_current_week": current_week}
    return out


def violation_map(data):
    """``{view: {rule id: nodes}}`` from a payload."""
    m = {}
    for key, v in data.get("views", {}).items():
        m[key] = {x["rule"]: x["nodes"] for x in v["violations"]}
    for key in ("byperson_grid_axe", "byshift_grid_axe", "overview_modal_axe"):
        v = data.get("names", {}).get(key)
        if isinstance(v, dict):
            m["names/" + key] = {x["rule"]: x["nodes"] for x in v["violations"]}
    return m


def new_violations(golden_data, current_data):
    """Rule ids that are new, or fail on more nodes, relative to the golden payload (05 section 15)."""
    g, c = violation_map(golden_data), violation_map(current_data)
    problems = []
    for view, rules in c.items():
        for rule, nodes in rules.items():
            was = g.get(view, {}).get(rule)
            if was is None:
                problems.append(f"{view}: NEW rule {rule} ({nodes} node(s))")
            elif nodes > was:
                problems.append(f"{view}: {rule} fails on {nodes} node(s), was {was}")
    return problems
