"""Scenario helpers shared by the baseline captures and the ported probes (BV-01..BV-25 equivalents).

* ``Ids`` resolves every entity id the research scripts hard-coded (molecule 1, job type 1, user 74, shift types 1-3 ...) from
  the isolated DB by NAME / e-mail at run time, so a probe never silently targets the wrong row.
* ``brief`` / ``post_override`` turn the ``ui.api_post`` result into the small, normalizable shape the baselines store.
* ``cell_info`` / ``header_notes`` / ... are the DOM probes of the research scripts.
"""
import json

import db
import ui

SUBJECT_ALIAS = "alhut1_tzafona"      # user 74 in the snapshot: the employee whose rows the notes are written on
SECOND_SUBJECT_ALIAS = "alhut2_tzafona"


class Ids:
    """Entity ids of the Oren molecule / Alhut job type calendar, resolved from the DB by name."""

    def __init__(self):
        self.mol = db.scalar("SELECT Id FROM Molecules WHERE Name = 'Oren'")
        self.mol2 = db.scalar("SELECT Id FROM Molecules WHERE Name = 'Ella'")
        self.area = db.scalar("SELECT AreaId FROM Molecules WHERE Id = ?", (self.mol,))
        self.jt = db.scalar("SELECT Id FROM JobTypes WHERE Name = 'Alhut'")
        self.jt_text = db.scalar("SELECT Id FROM JobTypes WHERE Name = 'Text'")
        self.desk = db.scalar("SELECT Id FROM Companies WHERE Name = 'Tzafona'")
        self.desk2 = db.scalar("SELECT Id FROM Companies WHERE Name = 'Hir'")
        self.desk_empty = db.scalar("SELECT Id FROM Companies WHERE Name = 'Test Company Empty'")
        self.subject = db.user_id(SUBJECT_ALIAS)
        self.subject2 = db.user_id(SECOND_SUBJECT_ALIAS)
        self.other_molecule_user = db.user_id("emp.hit.alhut@test")       # Hitazmut desk, molecule 2, Alhut
        self.employee = db.user_id("emp_tz_alhut")                         # note-only employee, desk 1
        for key in ("MORNING", "AFTERNOON", "NIGHT"):
            setattr(self, "st_" + key.lower(), db.scalar(
                "SELECT Id FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId = ? AND Key = ?", (self.mol, self.jt, key)))
        self.st_m2_morning = db.scalar("SELECT Id FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId = ? AND Key = 'MORNING'", (self.mol2, self.jt))
        self.tab_geo = db.scalar("SELECT Id FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ? AND NameEn = 'Geo'", (self.mol, self.jt))
        self.system_molecule = db.scalar("SELECT Id FROM Molecules WHERE Name = 'System'")
        self.system_jobtype = db.scalar("SELECT Id FROM JobTypes WHERE Name = 'BR'")
        missing = [k for k, v in vars(self).items() if v is None]
        if missing:
            raise RuntimeError(f"the snapshot lacks entities the scenarios need: {missing}")

    def shifts(self, start, mode="shift", jt=None, tab=0, extra=""):
        return f"/Calendar/Shifts?Start={start}&Mode={mode}&MoleculeId={self.mol}&JobTypeId={jt or self.jt}&Tab={tab}{extra}"

    def row_user(self, user_id=None):
        return f"user-{user_id or self.subject}"

    def row_shift(self, shift_type_id):
        return f"shift-{shift_type_id}"


def brief(res):
    """``ui.api_post`` result -> ``{status, json | body}`` - the parsed JSON when there is one (ids inside it are masked by
    the normalizer), else the first 200 characters of the redacted body."""
    out = {"status": res["status"]}
    if res.get("json") is not None:
        out["json"] = res["json"]
    else:
        out["body"] = (res.get("body") or "")[:200]
    return out


def needs_override(res):
    j = res.get("json")
    return isinstance(j, dict) and j.get("requiresOverride") is True and bool(j.get("overrideToken"))


def post_override(page, url, body):
    """POST; when the app asks for an override (busy/eligibility warning) repeat it once with the token it returned.
    Returns ``{status, json|body, override: bool}`` of the final call."""
    r = ui.api_post(page, url, body)
    if needs_override(r):
        r = ui.api_post(page, url, dict(body, overrideToken=r["json"]["overrideToken"]))
        out = brief(r)
        out["override"] = True
        return out
    out = brief(r)
    out["override"] = False
    return out


# --- DOM probes (as in the research scripts) -----------------------------------------------------------------------
HEADER_NOTES_JS = r"""(d) => Array.from(document.querySelectorAll('th[data-date="' + d + '"] .excel-calendar__day-note')).map(e => ({
    t: (e.querySelector('.excel-calendar__day-note-text') || {}).textContent, del: !!e.querySelector('.excel-calendar__day-note-delete') }))"""

CELL_JS = r"""([row, d]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + d + '"]');
    if (!c) return 'NO-CELL';
    return { add: !!c.querySelector('.excel-calendar__add-btn'), readonlyCls: c.classList.contains('excel-calendar__cell--readonly'),
      textChips: Array.from(c.querySelectorAll('[data-entry-type="text"]')).map(e => ({ t: e.textContent.trim().slice(0, 40), x: !!e.querySelector('.excel-calendar__remove-btn') })),
      ovChips: Array.from(c.querySelectorAll('[data-role-color="overview-note"]')).map(e => e.textContent.trim().slice(0, 40)),
      plainNote: (c.querySelector('.excel-calendar__note') || {}).textContent || null,
      chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({ name: (a.querySelector('.excel-calendar__assignment-name') || a).textContent.trim().slice(0, 40), home: a.dataset.isHome || null, role: a.dataset.roleColor || null, removable: !!a.querySelector('.excel-calendar__remove-btn') })),
      vacation: !!c.querySelector('.excel-calendar__badge--vacation'), dayAt: (c.querySelector('.excel-calendar__badge--dayat') || {}).textContent || null,
      noteBadges: Array.from(c.querySelectorAll('.excel-calendar__badge--note')).map(e => e.getAttribute('title')),
      textBadges: Array.from(c.querySelectorAll('.excel-calendar__text-entry')).map(e => e.textContent.trim().slice(0, 40)) }; }"""

GRID_JS = r"""() => { const g = document.querySelector('.excel-calendar');
  const qe = document.getElementById('quickEntryToggle');
  const txt = (document.querySelector('main') || document.body).innerText;
  return { path: location.pathname, hasGrid: !!g, ds: g ? Object.assign({}, g.dataset) : null,
    qeToggle: !!qe, qeCanAssign: qe ? qe.dataset.canAssign : null,
    addBtns: document.querySelectorAll('.excel-calendar__add-btn').length,
    rows: document.querySelectorAll('tbody tr[data-row-id]').length,
    draftBtn: /Enter Draft Mode|מצב טיוטה/.test(txt),
    accessDenied: /Access Denied|אין הרשאה|Forbidden/.test(document.title + ' ' + txt.slice(0, 400)),
    emptyState: (document.querySelector('.cal-empty__title') || {}).textContent || null,
    cfg: window.CalendarPageConfig || null }; }"""


def header_notes(page, date):
    return page.evaluate(HEADER_NOTES_JS, date)


def cell_info(page, row, date, reveal=True):
    if reveal:
        ui.reveal_row(page, row)
    return page.evaluate(CELL_JS, [row, date])


def grid_info(page):
    return page.evaluate(GRID_JS)


def visible_sheet(page):
    """Is a bottom sheet (phone entry UI) visible?"""
    return page.evaluate("""() => Array.from(document.querySelectorAll('.bottom-sheet')).some(e => getComputedStyle(e).display !== 'none'
        && getComputedStyle(e).visibility !== 'hidden' && e.getBoundingClientRect().height > 0)""")


def js_json(page, expression, arg=None):
    """Evaluate and return a JSON-clean value."""
    return json.loads(json.dumps(page.evaluate(expression, arg), default=str))
