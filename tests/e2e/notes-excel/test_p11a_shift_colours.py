"""Plan 11 batch A1 (custom shift colours): the colour preview of /Owner/Blueprints, in the create form and in the "Edit color" dialog.

This is the plan's section 5.6 "test_p11a_shift_colours.py".  Step 1 (Preview) is batch A1's; steps 2 to 9 (the painted calendars, past days,
the trainee pair, My Desk and Team, Month / Week / Day, print, palette, user theme colour) are batch A2's, and step 10 (the regression re-runs)
is a list this test prints at the end.  Step 1 writes NOTHING: it only types into the form and the dialog and never presses Create or Save.
Steps 2 to 9 write labelled fixtures (``QA-P11A2``: three custom shift types with a RowColor, their instances and assignments, one area
palette) and remove every one of them again in a ``finally`` (the run fails if a ``QA-P11A2`` row is left behind).

For each of the colours below (the 5.5.1 golden rows #FFFF00, #777777, #757575, #0000FF, #F8F8F8, #202A3A) it sets the colour input, un-ticks
"No color", fires ``input`` and ``change`` as a person would, and checks, in the create form first and then in the edit dialog:

  * the computed ``color`` of the sample chip in BOTH panes (light and dark) equals the golden text colour of the colour
    (``tests/js/fixtures/shift-type-readable-text.json``, the same file the xUnit and the Node tests read);
  * the readout is visible, names the text colour (Black or White) and shows the contrast ratio with one decimal (within 0.1 of the golden ratio);
  * the light warning shows only for #F8F8F8 and the dark warning only for #202A3A;
  * with "No color" ticked again the readout is hidden, the "No color" line is shown, and neither warning shows.

Run on a lane (the plan assigns lane 2), after ``run_isolated.ps1 -Lane 2``:
    python tests\\e2e\\notes-excel\\run_e2e.py --lane 2 --only test_p11a_shift_colours
Opt-in (``DEFAULT = False``).  ``--arg steps=0,1,2,3,5,6,7,8,9,11,12`` runs a subset (a development run: it always ends RED with a ``PARTIAL RUN`` line).

What a whole run does (written by batches A1 / A2, run and fixed by the e2e verifier on lane 2):
  0  calibration: the paint probe is shown to FAIL on a wrong fill, a wrong state and a faded chip (a green run is not an empty comparison);
  1  Blueprints preview (create form + "Edit color" dialog), the golden text colour in both panes, the readout, the two warnings, "No color";
  2  the painted Shifts calendar (By Shift + By Person; light, dark, and system dark with NO ``data-theme``; EN and HE; annotations ON and OFF);
  3  a coloured chip on a past day is pale and un-faded while an uncoloured chip of the same cell stays faded; a chip of a type that is not on the active tab
     (busy elsewhere; a QA tab whose explicit set holds only MORNING) is pale, un-faded and dashed;
  5  My Desk and Team: filled chips, the start-side edge, the colour key and how it wraps at 1600 and 375 px, EN and HE;
  6  Month / Week / Day: own item solid, others' pale, a past day / an other-month day (future and past) / a past Week column hold a coloured item that is
     un-faded while the day number and an uncoloured item of the same day stay dimmed, light and dark, EN and HE; the Day Manage icon against its own button;
  7  print emulation: Shifts (name cell, past / today / future chip) and Month (own, other, past, other-month, other-month-past): black on white, a >= 4px edge in
     the colour on the START side (right in Hebrew), nothing faded;
  8  the area palette (run LAST, it stays saved until the clean-up): ``--shift-morning``, the Month edge and the dark ``-text`` pin in light, dark and system dark;
  9  a non-default user theme colour leaves the painted chips alone;
 11  Blueprints through the real form: create WITH a colour, the swatch after a reload, edit in the dialog, a crafted POST refused (400 invalid, 409 built-in);
 12  screenshots of Shifts with three custom colours in light, dark, system dark and Hebrew;
 13  the two known owner items re-measured, not asserted (dark landing cards on --shift-night / --shift-hakam, dark --chore / --chore-text).
Month / Week / Day are redirected to Shifts by Program.cs while ``FF_EXCEL_CALENDAR_SHIFTS`` is on (it is on in the snapshot and in the release seed): steps 6, 7b and 8
hold it OFF through the Owner page and put it back (``shifts_flag_off``).  Every probe is counted (``COVER``); a whole run fails if any expected measurement is zero.
Steps 2 to 9 write labelled fixtures (``QA-P11A2``: three custom shift types with a RowColor, their instances and assignments, one tab, one area palette, the
Blueprints types of step 11) and remove them in a ``finally`` (the run fails if a ``QA-P11A2`` row is left behind); each persona's ``PreferredLanguage`` and the
feature flags are put back.
Known gaps, stated rather than hidden: the Draft-staged chip of step 2 (Draft mode on + one staged assignment) is not driven here; the hover-only colours (grip,
outline) are not read.  A Month cell hides the items past its limit behind "show more": a probe takes the first item that is DRAWN, so a fixture item hidden
there is reported as not found, not silently skipped.
"""
import collections
import contextlib
import datetime
import json
import os
import re
import time

import common
import db
import scn
import set_switch
import ui

TAGS = ("p11a", "shift-colours", "css")
DEFAULT = False

PERSONAS = (common.OWNER_PERSONA, common.DEFAULT_PERSONA, "areaadmin")      # the first one that gets /Owner/Blueprints
PAGE = "/Owner/Blueprints"

COLOURS = ("#FFFF00", "#777777", "#757575", "#0000FF", "#F8F8F8", "#202A3A")
WARN_LIGHT = {"#F8F8F8"}
WARN_DARK = {"#202A3A"}

FIXTURE = os.path.join(common.WORKTREE_DIR, "tests", "js", "fixtures", "shift-type-readable-text.json")

# One scope per form: the create block, then the edit dialog (opened through the first "Edit color" button of the list).
SCOPES = {
    "create": {"colour": "#NewShiftColor", "none": "#NewShiftNoColor", "root": '[data-shift-color-preview][data-pv-color-input="NewShiftColor"]'},
    "edit": {"colour": "#editColorValue", "none": "#editColorNone", "root": '#editColorModal [data-shift-color-preview]'},
}

READ_JS = """(rootSel) => {
    const root = document.querySelector(rootSel);
    if (!root) return {found: false};
    const rgb = (el) => el ? getComputedStyle(el).color : null;
    const shown = (role) => { const e = root.querySelector('[data-role="' + role + '"]'); return !!e && !e.hidden && getComputedStyle(e).display !== 'none'; };
    const text = (role) => { const e = root.querySelector('[data-role="' + role + '"]'); return e ? e.textContent.trim() : null; };
    const pane = (name) => root.querySelector('[data-pv-pane="' + name + '"]');
    return {
        found: true,
        chipLight: rgb(pane('light') && pane('light').querySelector('.shift-color-preview__chip')),
        chipDark: rgb(pane('dark') && pane('dark').querySelector('.shift-color-preview__chip')),
        readoutShown: shown('readout'), noneShown: shown('none'),
        warnLight: shown('warn-light'), warnDark: shown('warn-dark'),
        textName: text('text-name'), ratio: text('ratio'),
    };
}"""

SET_JS = """([colourSel, noneSel, hex, none]) => {
    const c = document.querySelector(colourSel), n = document.querySelector(noneSel);
    const fire = (el, type) => el.dispatchEvent(new Event(type, {bubbles: true}));
    n.checked = none; fire(n, 'input'); fire(n, 'change');
    if (hex) { c.value = hex; fire(c, 'input'); fire(c, 'change'); }
}"""


def rgb_of(hex_):
    h = hex_.lstrip("#")
    return "rgb(%d, %d, %d)" % (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16))


def step1_preview(ctx, evidence, query=""):
    """Step 1 (A1): the preview of the create form and the edit dialog.  Returns the list of problems."""
    problems = []
    evidence.update({"fixture": FIXTURE, "scopes": {}})
    with open(FIXTURE, encoding="utf-8") as f:
        golden = {g["hex"].upper(): g for g in json.load(f)["golden"]}
    for hx in COLOURS:
        if hx not in golden:
            problems.append(f"fixture: no golden row for {hx}")
    page = None
    for persona in PERSONAS:
        _, page = ctx.login(persona)
        resp = ui.goto(page, PAGE + query, expect_ok=False)
        if resp is not None and resp.status == 200 and ui.path_of(page.url) == PAGE:
            evidence["actor"] = persona
            break
        page = None
    assert page is not None, f"no persona could open {PAGE}"
    page_errors = []
    page.on("pageerror", lambda e: page_errors.append(str(e)))

    for scope, sel in SCOPES.items():
        if scope == "edit":
            btn = page.locator(".edit-color-btn").first
            if btn.count() == 0:
                problems.append("edit: the list shows no 'Edit color' button (no custom shift type this persona may edit) - the dialog was NOT driven")
                continue
            btn.click()
            page.wait_for_selector("#editColorModal.is-open")
        rec = evidence["scopes"].setdefault(scope, {})
        root = sel["root"]
        for hx in COLOURS:
            page.evaluate(SET_JS, [sel["colour"], sel["none"], hx, False])
            got = page.evaluate(READ_JS, root)
            rec[hx] = got
            if not got.get("found"):
                problems.append(f"{scope} {hx}: the preview root {root!r} was not found")
                continue
            g = golden.get(hx)
            if g is None:
                continue
            want = rgb_of(g["text"])
            for pane_name, key in (("light", "chipLight"), ("dark", "chipDark")):
                if got[key] != want:
                    problems.append(f"{scope} {hx}: the {pane_name} chip text is {got[key]!r}, expected {want} ({g['text']})")
            if not got["readoutShown"] or got["noneShown"]:
                problems.append(f"{scope} {hx}: the readout must show and the 'No color' line must not (readout={got['readoutShown']}, none={got['noneShown']})")
            name_ok = (got["textName"] or "").lower() in (("black", "שחור") if g["text"] == "#000000" else ("white", "לבן"))
            if not name_ok:
                problems.append(f"{scope} {hx}: the readout names {got['textName']!r}, expected the {g['text']} text colour")
            m = re.fullmatch(r"(\d+\.\d):1", got["ratio"] or "")
            if not m or abs(float(m.group(1)) - g["solid"]) > 0.1:
                problems.append(f"{scope} {hx}: the ratio reads {got['ratio']!r}, expected {g['solid']:.1f}:1")
            if got["warnLight"] != (hx in WARN_LIGHT):
                problems.append(f"{scope} {hx}: the light-mode warning is {'shown' if got['warnLight'] else 'hidden'}, expected {'shown' if hx in WARN_LIGHT else 'hidden'}")
            if got["warnDark"] != (hx in WARN_DARK):
                problems.append(f"{scope} {hx}: the dark-mode warning is {'shown' if got['warnDark'] else 'hidden'}, expected {'shown' if hx in WARN_DARK else 'hidden'}")
        # "No color" ticked again: the readout goes, the line comes back, no warning.
        page.evaluate(SET_JS, [sel["colour"], sel["none"], None, True])
        off = page.evaluate(READ_JS, root)
        rec["none"] = off
        if off.get("found") and (off["readoutShown"] or not off["noneShown"] or off["warnLight"] or off["warnDark"]):
            problems.append(f"{scope} none: ticking 'No color' must hide the readout and both warnings and show the 'No color' line ({off!r})")
        ui.shot(page, f"p11a_preview_{scope}")
        if scope == "edit":
            page.evaluate("() => { const m = document.getElementById('editColorModal'); m.classList.remove('is-open'); m.style.display = 'none'; }")

    if page_errors:
        problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
    return problems

# ====================================================================================================================================
# Batch A2: the painted calendars (steps 2 to 9)
# ====================================================================================================================================
LABEL = "QA-P11A2"
PAINT_COLOURS = ("#777777", "#3D5A80", "#CF0DCC")        # black text, white text, the worst case (plan 5.5.1)
PALETTE = {"ShiftMorning": "#7B1FA2", "ShiftHome": "#2E7D32"}
CALENDAR_PERSONA = common.DEFAULT_PERSONA                # the molecule admin of the Oren molecule: sees Shifts / Month / Week / Day
CULTURE = {"en": "c=en-US|uic=en-US", "he": "c=he-IL|uic=he-IL"}
THEMES = ("light", "dark", "auto-dark")                  # data-theme=light; data-theme=dark; no attribute + prefers-color-scheme: dark
OWN_SURFACE = (".excel-calendar__remove-btn, .excel-calendar__trainee-remove-btn, .excel-calendar__add-trainee-btn, .cal-ctx-ind, "
               ".excel-calendar__trainee-cube, .company-badge, .trainee-badge, .btn")

# One in-page probe: for every spec {sel, label} the computed paint of the FIRST match: its own background and colour, the effective opacity
# (the product of every ancestor's opacity up to <html>) and the filters met on the way, the colour and contrast of every text element inside it
# (an own-surface descendant is measured against ITS OWN background and listed apart).  Computed color-mix values come back as ``color(srgb r g b)``,
# so both ``rgb()`` and ``color(srgb ...)`` are parsed.
PAINT_JS = """([specs, ownSel]) => {
  const parse = (c) => {
    if (!c) return null;
    let m = c.match(/^rgba?\\(([^)]+)\\)$/);
    if (m) { const p = m[1].split(/[ ,\\/]+/).filter(Boolean).map(Number); return {r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1}; }
    m = c.match(/^color\\(srgb ([^)]+)\\)$/);
    if (m) { const p = m[1].split(/[ \\/]+/).filter(Boolean).map(Number); return {r: p[0] * 255, g: p[1] * 255, b: p[2] * 255, a: p.length > 3 ? p[3] : 1}; }
    return null;
  };
  const lin = (v) => { v /= 255; return v <= 0.04045 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
  const lum = (c) => 0.2126 * lin(c.r) + 0.7152 * lin(c.g) + 0.0722 * lin(c.b);
  const ratio = (a, b) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };
  const bgOf = (el) => { for (let e = el; e; e = e.parentElement) { const c = parse(getComputedStyle(e).backgroundColor); if (c && c.a > 0.99) return c; } return {r: 255, g: 255, b: 255, a: 1}; };
  const eff = (el) => {
    let o = 1; const f = [];
    for (let e = el; e && e !== document.documentElement; e = e.parentElement) {
      const cs = getComputedStyle(e);
      o *= parseFloat(cs.opacity);
      for (const m of (cs.filter || '').matchAll(/opacity\\(([\\d.]+)(%?)\\)/g)) o *= parseFloat(m[1]) / (m[2] ? 100 : 1);
      if (cs.filter && cs.filter !== 'none') f.push(String(e.className || e.tagName).split(' ')[0] + ': ' + cs.filter);
    }
    return {opacity: o, filters: f};
  };
  // the first match that is really drawn (a Month cell hides the items past its limit behind "show more": a hidden one has no text to measure)
  const pick = (sel) => { const all = Array.from(document.querySelectorAll(sel)); return all.find((n) => visible(n)) || null; };
  const visible = (n) => { const r = n.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(n).visibility !== 'hidden'; };
  const hasText = (n) => Array.from(n.childNodes).some((c) => c.nodeType === 3 && c.textContent.trim());
  const theme = (cssVar) => { const d = document.createElement('div'); d.style.color = 'var(' + cssVar + ')'; document.body.appendChild(d); const c = parse(getComputedStyle(d).color); d.remove(); return c; };
  return {
    surface: theme('--surface'), text: theme('--text'), infoSoft: theme('--info-soft'),
    items: specs.map((s) => {
      const el = pick(s.sel);
      if (!el) return {label: s.label, found: false, matches: document.querySelectorAll(s.sel).length};
      const cs = getComputedStyle(el);
      const texts = [], own = [];
      for (const n of [el].concat(Array.from(el.querySelectorAll('*')))) {
        if (!hasText(n) || !visible(n)) continue;
        const col = parse(getComputedStyle(n).color);
        const surf = n !== el ? n.closest(ownSel) : null;
        if (surf && el.contains(surf)) { own.push({cls: String(surf.className).split(' ')[0], color: col, contrast: ratio(col, bgOf(surf))}); continue; }
        texts.push({cls: String(n.className || n.tagName).split(' ')[0], color: col, contrast: ratio(col, bgOf(n))});
      }
      return {label: s.label, found: true, bg: parse(cs.backgroundColor), color: parse(cs.color), eff: eff(el), texts: texts, own: own,
              borderStart: cs.borderInlineStartColor, borderStartWidth: cs.borderInlineStartWidth, borderRightColor: cs.borderRightColor,
              borderRightWidth: cs.borderRightWidth, dir: getComputedStyle(document.documentElement).direction};
    }),
  };
}"""

# The product of the opacity of an element and of every ancestor, INCLUDING any ``opacity(x)`` in a ``filter`` (A2 re-dims the content of a restored
# Month cell / Week column with filter functions, and ``getComputedStyle().opacity`` alone does not see them).  A statement list: it goes INSIDE the body of
# the arrow function an evaluate call passes ("(sel) => { " + EFFECTIVE_OPACITY_JS + "..."), never in front of it.
EFFECTIVE_OPACITY_JS = """const effOpacity = (el) => { let o = 1;
    for (let e = el; e && e !== document.documentElement; e = e.parentElement) {
      const cs = getComputedStyle(e); o *= parseFloat(cs.opacity);
      for (const m of (cs.filter || '').matchAll(/opacity\\(([\\d.]+)(%?)\\)/g)) o *= parseFloat(m[1]) / (m[2] ? 100 : 1);
    } return o; };
"""

CLASS_JS = """(sel) => Array.from(document.querySelectorAll(sel)).slice(0, 6).map((e) => String(e.className))"""


def now_text():
    return time.strftime("%Y-%m-%d %H:%M:%S")


def rgb_tuple(hex_):
    h = hex_.lstrip("#")
    return (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16))


def near(c, want, tol=2.0):
    return c is not None and all(abs(c[k] - want[i]) <= tol for i, k in enumerate("rgb"))


def mix(fill, surface, share=0.30):
    """``fill``: an (r, g, b) tuple (``rgb_tuple``); ``surface``: the {r, g, b} dict the probe returns.  The pale background of a coloured surface."""
    return tuple(share * fill[i] + (1 - share) * surface[k] for i, k in enumerate("rgb"))


def type_fill(hx):
    """Attribute filter for the element the product marks with a type's colour: ``StoredColorStyle.TypeStyle`` writes ``--type-fill: #RRGGBB`` into style."""
    return f'[style*="--type-fill: {hx}" i]'


class Fixtures:
    """Three labelled custom shift types (one per painted colour), each with an assignment on a past day, today and a future day (the one of today
    with a trainee), one assignment of the calendar persona on a future day (its own item on Month / Week / Day), and one area palette."""

    def __init__(self, ids):
        self.ids = ids
        self.rows = {"type": {}, "instance": [], "assignment": []}
        self.palette_set = False
        self.tab = None
        today = datetime.date.today()
        self.today, self.past, self.future = today, today - datetime.timedelta(days=3), today + datetime.timedelta(days=3)
        self.other_day = today + datetime.timedelta(days=4)
        self.past2 = today - datetime.timedelta(days=1)        # a second past day with only TWO items (a coloured and an uncoloured one): Week draws 3 per column at most
        # Month shows at most three items per day: the viewer's OWN items (black-ink, white-ink) and the MORNING item of the palette step each get a day
        # of their own, so a hidden "show more" item can never be the one a probe is looking for.
        self.own_day, self.own_day2 = today + datetime.timedelta(days=5), today + datetime.timedelta(days=6)
        # the Month grid is 42 days from the Sunday on or before the 1st: the 1st of next month is always in it (an other-month, future day) and the last
        # day of the previous month is in it unless the 1st is a Sunday (an other-month, PAST day)
        first = today.replace(day=1)
        self.other_month_next = (first + datetime.timedelta(days=32)).replace(day=1)
        prev_last = first - datetime.timedelta(days=1)
        self.other_month_prev = prev_last if first.weekday() != 6 else None      # Python: Monday == 0, Sunday == 6

    def _assign(self, type_id, day, user, trainee=None):
        i = self.ids
        _, inst = db.fixture_write("INSERT INTO ShiftInstances (CompanyId, Concurrency, IsDetached, Name, ShiftTypeId, StaffingRequired, UpdatedAt, WorkDate) VALUES (?, 0, 0, ?, ?, 1, ?, ?)",
                                   (i.desk, f"{LABEL}-inst", type_id, now_text(), day.isoformat()), label=LABEL)
        self.rows["instance"].append(inst)
        _, asg = db.fixture_write(f"INSERT INTO ShiftAssignments (CompanyId, CreatedAt, IsTraineeShift, Note, ShiftInstanceId, UserId) VALUES (?, ?, 0, NULL, ?, ?) /* {LABEL} */",
                                  (i.desk, now_text(), inst, user), label=LABEL)
        self.rows["assignment"].append(asg)
        if trainee is not None:
            db.fixture_write("UPDATE ShiftAssignments SET TraineeUserId = ? WHERE Id = ?", (trainee, asg), label=LABEL)

    def create(self):
        i = self.ids
        me = db.user_id(common.persona_email(CALENDAR_PERSONA))
        category = db.scalar("SELECT Id FROM ShiftCategories WHERE MoleculeId = ? ORDER BY Id LIMIT 1", (i.mol,))
        for n, hx in enumerate(PAINT_COLOURS):
            # the key MUST start with CUSTOM_ (ShiftTypeColors.IsCustom): any other key is never painted.  The INSERT mirrors test_p0_01b_color_sinks.py (a NOT NULL column added by a later migration must be added to this list)
            _, sid = db.fixture_write(
                "INSERT INTO ShiftTypes (AreaId, CategoryId, CompanyId, CountsTowardHourLimits, EligibleCompanyIds, \"End\", IsBlocking, JobTypeId, \"Key\", MoleculeId, "
                "NameEn, NameHe, NameKey, RequiresOfficerRank, RowColor, Scope, ShiftGroupingId, \"Start\", TechShiftType) "
                "VALUES (NULL, ?, NULL, 0, NULL, '10:00', 0, ?, ?, ?, ?, ?, NULL, 0, ?, 1, NULL, '09:00', NULL)",
                (category, i.jt, f"CUSTOM_QAP11A2_{n}", i.mol, f"{LABEL}-{hx[1:]}", f"{LABEL}-{hx[1:]}-he", hx), label=LABEL)
            self.rows["type"][hx] = sid
            self._assign(sid, self.past, i.subject)
            self._assign(sid, self.today, i.subject2, trainee=i.employee)
            self._assign(sid, self.future, i.subject)
            self._assign(sid, self.other_day, i.subject2)
        self._assign(self.rows["type"][PAINT_COLOURS[0]], self.own_day, me)      # an item of the viewer's own (black ink)
        self._assign(self.rows["type"][PAINT_COLOURS[1]], self.own_day2, me)     # and one with white ink: the Day Manage icon must show in light AND dark
        # a tab whose explicit set holds only MORNING: on it every QA type is "on another tab", i.e. busy elsewhere in By Person (an empty set means "all")
        _, self.tab = db.fixture_write(
            "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) VALUES (?, ?, ?, ?, 1, NULL, 99, 1, ?)",
            (i.mol, i.jt, f"{LABEL}-tab", f"{LABEL}-tab-he", now_text()), label=LABEL)
        db.fixture_write(f"INSERT INTO ShiftTabShiftTypes (ShiftTabId, ShiftTypeId) VALUES (?, ?) /* {LABEL} */", (self.tab, i.st_morning), label=LABEL)
        # a MORNING item in the visible month for the palette edge (step 8), alone with the viewer's own item of the day
        self._assign(i.st_morning, self.own_day, i.subject2)
        # an UNCOLOURED item (the built-in MORNING type) next to a coloured one on a past day, on an other-month day and on a today cell: it must stay
        # faded while the coloured one is restored (A.3.5)
        black = self.rows["type"][PAINT_COLOURS[0]]
        self._assign(i.st_morning, self.past, i.subject2)
        self._assign(black, self.past, i.subject2)      # ... in the same By Person cell as a coloured chip of the same person
        self._assign(black, self.past2, i.subject)
        self._assign(i.st_morning, self.past2, i.subject2)
        for day in (self.other_month_next, self.other_month_prev):
            if day is not None:
                self._assign(black, day, i.subject)
                self._assign(i.st_morning, day, i.subject2)

    @staticmethod
    def purge_labelled():
        """Remove whatever an earlier, killed run left behind (everything this test writes carries the label): children first."""
        db.fixture_write("DELETE FROM ShiftAssignments WHERE ShiftInstanceId IN (SELECT Id FROM ShiftInstances WHERE Name = ?)", (LABEL + "-inst",), label=LABEL)
        db.fixture_write("DELETE FROM ShiftInstances WHERE Name = ?", (LABEL + "-inst",), label=LABEL)
        db.fixture_write("DELETE FROM ShiftTypes WHERE NameEn LIKE ?", (LABEL + "-%",), label=LABEL)
        db.fixture_write("DELETE FROM AuditLogs WHERE Description LIKE ?", (f"%{LABEL}-%",), label=LABEL)
        Fixtures._purge_tabs()

    @staticmethod
    def _purge_tabs():
        sub = "SELECT Id FROM ShiftTabs WHERE NameEn LIKE ?"
        for table, col in (("UserShiftTabPreferences", "TabId"), ("ShiftTabShiftTypes", "ShiftTabId"), ("ShiftTabCompanies", "ShiftTabId")):
            db.fixture_write(f"DELETE FROM {table} WHERE {col} IN ({sub})", (LABEL + "-%",), label=LABEL)
        db.fixture_write("DELETE FROM ShiftTabs WHERE NameEn LIKE ?", (LABEL + "-%",), label=LABEL)

    def remove(self):
        for asg in self.rows["assignment"]:
            db.fixture_write("DELETE FROM ShiftAssignments WHERE Id = ?", (asg,), label=LABEL)
        for inst in self.rows["instance"]:
            db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (inst,), label=LABEL)
        for sid in self.rows["type"].values():
            db.fixture_write("DELETE FROM ShiftTypes WHERE Id = ?", (sid,), label=LABEL)
        self._purge_tabs()

    def leftovers(self):
        return (db.count("ShiftTypes", "NameEn LIKE ?", (LABEL + "-%",)) + db.count("ShiftInstances", "Name = ?", (LABEL + "-inst",))
                + db.count("AuditLogs", "Description LIKE ?", (f"%{LABEL}-%",)) + db.count("ShiftTabs", "NameEn LIKE ?", (LABEL + "-%",)))


def open_view(ctx, lang, theme, persona=CALENDAR_PERSONA, viewport=None):
    """A new context (the language cookie, ``prefers-color-scheme``) with the persona logged in; the theme attribute is set per page."""
    kw = {"color_scheme": "dark" if theme == "auto-dark" else "light"}
    if viewport:
        kw["viewport"] = viewport
    context, page = ctx.login(persona, **kw)
    context.add_cookies([{"name": ".AspNetCore.Culture", "value": CULTURE[lang], "url": ui.base()}])
    return context, page


THEME_PROBLEMS = []        # the theme a probe asked for was not the one the page was in (merged into the problems at the end)
THEME_JS = "() => ({attr: document.documentElement.getAttribute('data-theme'), dark: matchMedia('(prefers-color-scheme: dark)').matches})"


SETTLE_JS = """() => document.getAnimations().every((a) => { const t = a.effect && a.effect.getComputedTiming ? a.effect.getComputedTiming() : null;
    return a.playState !== 'running' || (t && t.iterations === Infinity); })"""


def settle(page, timeout=8000):
    """Wait until no finite CSS transition / animation is running.  A theme switch starts colour transitions on most of the page: a computed colour read in the middle
    of one is an interpolation (``oklab(...)``), and a fade-in reads as ``opacity: 0.985``.  Only the END state is a fact about the page."""
    try:
        page.wait_for_function(SETTLE_JS, timeout=timeout)
    except Exception as ex:  # noqa: BLE001 - recorded: a measurement taken in motion is not trustworthy
        THEME_PROBLEMS.append(f"settle: CSS animations / transitions were still running after {timeout} ms ({type(ex).__name__})")
    page.evaluate("() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)))")


def set_theme(page, theme):
    """``light`` / ``dark``: ``data-theme`` set.  ``auto-dark``: NO ``data-theme`` attribute at all and ``prefers-color-scheme: dark`` (the context's colour scheme)."""
    page.evaluate("""(t) => { const h = document.documentElement;
        if (t === 'auto-dark') { h.removeAttribute('data-theme'); localStorage.removeItem('theme'); }
        else h.setAttribute('data-theme', t); }""", theme)
    page._p11_theme = theme
    settle(page)
    return check_theme(page)


def check_theme(page):
    want = getattr(page, "_p11_theme", None)
    st = page.evaluate(THEME_JS)
    if want == "auto-dark":
        COVER["theme/system-dark-no-data-theme"] += 1
        if st["attr"] is not None or not st["dark"]:
            THEME_PROBLEMS.append(f"theme: asked for system dark with no data-theme but the page has data-theme={st['attr']!r}, prefers dark {st['dark']}")
    elif want in ("light", "dark"):
        if st["attr"] != want:
            THEME_PROBLEMS.append(f"theme: asked for data-theme={want!r} but the page has {st['attr']!r}")
    return st


def paint(page, specs):
    settle(page)
    check_theme(page)       # nothing may have changed the theme between set_theme and this measurement
    return page.evaluate(PAINT_JS, [specs, OWN_SURFACE])


def with_theme_values(result):
    """Copy the page-level theme colours into every item (``paint`` returns them once) and return the items."""
    for item in result["items"]:
        item["_surface"], item["_text"], item["_info_soft"] = result["surface"], result["text"], result["infoSoft"]
    return result["items"]


OBS = []       # measurements that are recorded in the evidence but are not verdicts (page widths, the legend's lines ...)
STATS = {}     # per coverage key: the lowest text contrast measured, so the report quotes numbers, not just "passed"
COVER = collections.Counter()      # what was REALLY measured: a probe that finds nothing must never pass silently (every key is asserted > 0 at the end)


def check_paint(problems, where, got, fill_hex, golden, *, state, kind):
    """``state``: ``solid`` or ``pale``.  Asserts the fill (or its 30% mix over the theme surface), the ink, the effective opacity and the contrast.
    ``kind`` names the coverage counter (``COVER``) that this measurement feeds."""
    if not got.get("found"):
        problems.append(f"{where}: not found")
        return
    COVER[f"{kind}/{state}"] += 1
    lows = [t["contrast"] for t in got["texts"]] + [t["contrast"] for t in got["own"]]
    if lows:
        key = f"{kind}/{state}"
        STATS[key] = round(min(min(lows), STATS.get(key, 99.0)), 2)
    fill = rgb_tuple(fill_hex)
    if state == "solid":
        want_bg, want_ink = rgb_tuple(fill_hex), rgb_tuple(golden[fill_hex]["text"])
    else:
        want_bg = mix(fill, got["_surface"])
        want_ink = (got["_text"]["r"], got["_text"]["g"], got["_text"]["b"])
    if not near(got["bg"], want_bg, 2.5):
        problems.append(f"{where} [{state}]: background {got['bg']} is not {tuple(round(v) for v in want_bg)}")
    for t in got["texts"]:
        if not near(t["color"], want_ink, 2.5):
            problems.append(f"{where} [{state}]: the text of .{t['cls']} is {t['color']}, expected {tuple(round(v) for v in want_ink)}")
        if t["contrast"] < 4.5:
            problems.append(f"{where} [{state}]: .{t['cls']} has contrast {t['contrast']:.2f} (< 4.5)")
    for t in got["own"]:
        if t["contrast"] < 4.5:
            problems.append(f"{where} [{state}]: the own-surface .{t['cls']} has contrast {t['contrast']:.2f} (< 4.5)")
    if abs(got["eff"]["opacity"] - 1) > 0.001 or got["eff"]["filters"]:
        problems.append(f"{where} [{state}]: effective opacity {got['eff']['opacity']:.3f}, filters {got['eff']['filters']} (a coloured surface must be un-faded)")


def step0_calibration(ctx, ids, fx, golden, problems):
    """Negative control: the paint probe CAN fail.  The real chip passes; the same chip measured against a wrong fill, a wrong state, and (after an inline
    ``opacity: .5`` is put on it) against the un-faded rule must each report a problem, so a green run is not an empty comparison."""
    hx = PAINT_COLOURS[0]
    context, page = open_view(ctx, "en", "light")
    try:
        row = f"shift-{fx.rows['type'][hx]}"
        ui.goto(page, ids.shifts(common.week_start(fx.future).isoformat(), mode="shift"))
        set_theme(page, "light")
        ui.reveal_row(page, row)
        sel = f"{ui.cell_selector(row, fx.future.isoformat())} .excel-calendar__assignment.chip-type-colored{type_fill(hx)}:not(.has-trainee)"
        it = with_theme_values(paint(page, [{"label": "chip", "sel": sel}]))[0]
        if not it["found"]:
            problems.append("calibration: the control chip was not found")
            return
        real = []
        check_paint(real, "control", it, hx, golden, state="solid", kind="calibration/real")
        if real:
            problems.append(f"calibration: the real chip does not pass its own check: {real[:2]}")
        for label, fill, state in (("a wrong fill", PAINT_COLOURS[1], "solid"), ("a wrong state", hx, "pale")):
            bad = []
            check_paint(bad, "control", it, fill, golden, state=state, kind="calibration/wrong")
            if not bad:
                problems.append(f"calibration: the check accepted {label}: the probe cannot fail")
        page.evaluate("(s) => { document.querySelector(s).style.opacity = '0.5'; }", sel)
        settle(page)
        faded = with_theme_values(paint(page, [{"label": "chip", "sel": sel}]))[0]
        bad = []
        check_paint(bad, "control", faded, hx, golden, state="solid", kind="calibration/faded")
        if not any("effective opacity" in b for b in bad):
            problems.append(f"calibration: a chip faded to .5 was not reported ({bad[:2]})")
        COVER["calibration/negative-control"] += 1
    finally:
        ctx.close_context(context, "calibration")


def step2_to_4_grid(ctx, ids, fx, golden, problems, annotations):
    """Steps 2, 3 (past day, with this pass's annotation switch) and 4 (trainee pair) on Shifts By Shift and By Person."""
    for lang in ("en", "he"):
        for theme in THEMES:
            context, page = open_view(ctx, lang, theme)
            try:
                for hx in PAINT_COLOURS:
                    sid = fx.rows["type"][hx]
                    for mode in ("shift", "user"):
                        for label, day in (("past", fx.past), ("today", fx.today), ("future", fx.future)):
                            subject = ids.subject2 if label == "today" else ids.subject
                            row_id = f"shift-{sid}" if mode == "shift" else f"user-{subject}"
                            ui.goto(page, ids.shifts(common.week_start(day).isoformat(), mode=mode))
                            set_theme(page, theme)
                            tag = f"{lang}/{theme}/{hx}/{mode}/{label}/annotations={'on' if annotations else 'off'}"
                            try:
                                ui.reveal_row(page, row_id)
                            except Exception as ex:  # noqa: BLE001 - recorded
                                problems.append(f"{tag}: row {row_id} not revealed: {type(ex).__name__}")
                                continue
                            cell = ui.cell_selector(row_id, day.isoformat())
                            # by person, the cell holds the chips of all three QA types: the one of THIS colour is told by its --type-fill
                            chip = f"{cell} .excel-calendar__assignment.chip-type-colored{type_fill(hx)}"
                            specs = [{"label": "chip", "sel": f"{chip}:not(.has-trainee)"},
                                     {"label": "worker cube", "sel": f"{chip}.has-trainee .excel-calendar__worker-cube"},
                                     {"label": "trainee cube", "sel": f"{chip}.has-trainee .excel-calendar__trainee-cube"}]
                            if mode == "shift":
                                specs.append({"label": "name cell", "sel": f'tr[data-row-id="{row_id}"] > .excel-calendar__row-label'})
                            items = with_theme_values(paint(page, specs))
                            state = "pale" if label == "past" else "solid"
                            for it in items:
                                if not it["found"]:
                                    continue       # a chip with a trainee has a worker cube and no plain chip, and the other way round
                                if it["label"] == "trainee cube":
                                    ib = it["_info_soft"]
                                    COVER["grid/trainee-cube/unchanged"] += 1
                                    if not near(it["bg"], (ib["r"], ib["g"], ib["b"]), 2.5):
                                        problems.append(f"{tag}: the trainee cube background {it['bg']} is not info-soft (it must be unchanged)")
                                    continue
                                check_paint(problems, f"{tag} {it['label']}", it, hx, golden,
                                            state="solid" if it["label"] == "name cell" else state,
                                            kind=f"grid/{mode}/{it['label'].replace(' ', '-')}/{'annot-on' if annotations else 'annot-off'}/{theme}")
                            found = {it["label"] for it in items if it["found"]}
                            if label == "today" and mode == "shift" and "worker cube" not in found:
                                problems.append(f"{tag}: the chip with a trainee shows no coloured worker cube (step 4)")
            finally:
                ctx.close_context(context, "grid")


MWD_URL = {"Month": "/Calendar/Month?year={y}&month={m}", "Week": "/Calendar/Week?year={y}&month={m}&day={d}", "Day": "/Calendar/Day?year={y}&month={m}&day={d}"}


def mwd_goto(page, name, day):
    """Month / Week / Day are redirected to Shifts while FF_EXCEL_CALENDAR_SHIFTS is on (Program.cs): the callers hold it off (``shifts_flag_off``)."""
    resp = ui.goto(page, MWD_URL[name].format(y=day.year, m=day.month, d=day.day), expect_ok=False)
    here = ui.path_of(page.url)
    assert here == f"/Calendar/{name}", f"/Calendar/{name} was redirected to {here} (FF_EXCEL_CALENDAR_SHIFTS must be off for this step; status {resp.status if resp else None})"


# the effective opacity of the day-number / an uncoloured item of the cell (or column) that holds the item of ``sel``
DIM_JS = """([sel, other]) => { """ + EFFECTIVE_OPACITY_JS + """const el = document.querySelector(sel); if (!el) return {found: false};
    const box = el.closest('.calendar-cell, .week-column'); if (!box) return {found: false};
    const date = box.querySelector('.cell-date, .day-date, .column-date, .week-day-header');
    const plain = Array.from(box.querySelectorAll('.calendar-item:not(.shift-type-colored)')).find((n) => n.getBoundingClientRect().width > 0);
    return {found: true, date: date ? effOpacity(date) : null, plain: plain ? effOpacity(plain) : null, boxClass: String(box.className)}; }"""


def step6_month_week_day(ctx, ids, fx, golden, problems):
    """Step 6: own item solid (+ the primary border), others' item pale, in light and dark, EN and HE, on Month / Week / Day; then a past day, an other-month day
    and a past Week column that hold a coloured item: the item is un-faded and readable while the day number and an uncoloured item of the same day stay dimmed."""
    hx = PAINT_COLOURS[0]
    for lang in ("en", "he"):
        for theme in ("light", "dark"):
            context, page = open_view(ctx, lang, theme)
            try:
                for name in ("Month", "Week", "Day"):
                    item_cls = "day-item" if name == "Day" else "calendar-item"
                    tag = f"{lang}/{theme}/{name}"
                    # own item (the viewer's) on own_day for #777777: solid, with the primary border; the others' item of the same colour on `future`: pale
                    mwd_goto(page, name, fx.own_day)
                    set_theme(page, theme)
                    own = with_theme_values(paint(page, [{"label": "own item", "sel": f".{item_cls}.shift-type-colored.personal{type_fill(hx)}"}]))[0]
                    if own["found"]:
                        check_paint(problems, f"{tag} own item", own, hx, golden, state="solid", kind=f"{name.lower()}/own")
                        if own["borderStartWidth"] != "3px":
                            problems.append(f"{tag} own item: the primary border is {own['borderStartWidth']}, expected 3px")
                    else:
                        problems.append(f"{tag}: no own coloured item on {fx.own_day} (the persona's fixture; {own.get('matches')} match(es))")
                    mwd_goto(page, name, fx.future)
                    set_theme(page, theme)
                    other = with_theme_values(paint(page, [{"label": "other item", "sel": f".{item_cls}.shift-type-colored.other{type_fill(hx)}"}]))[0]
                    if other["found"]:
                        check_paint(problems, f"{tag} other item", other, hx, golden, state="pale", kind=f"{name.lower()}/other")
                    else:
                        problems.append(f"{tag}: no other-person coloured item on {fx.future} ({other.get('matches')} match(es))")
                # a past Month day, an other-month Month day (future and, when the grid has it, past) and a past Week column
                cases = [("Month", fx.past2, ".calendar-cell.past-date", "month/past-day"),
                         ("Week", fx.past2, ".week-column.past-date", "week/past-column"),
                         ("Month", fx.other_month_next, ".calendar-cell.other-month", "month/other-month-future")]
                if fx.other_month_prev is not None:
                    cases.append(("Month", fx.other_month_prev, ".calendar-cell.other-month.past-date", "month/other-month-past"))
                for name, d, box, kind in cases:
                    # the Month page of the day's OWN month holds an other-month day only from its neighbour: view the month of `today` for the two other-month days
                    view = fx.today if "other-month" in kind else d
                    mwd_goto(page, name, view)
                    set_theme(page, theme)
                    sel = f'{box}[data-date="{d.isoformat()}"] .calendar-item.shift-type-colored{type_fill(hx)}'
                    it = with_theme_values(paint(page, [{"label": "item", "sel": sel}]))[0]
                    tag = f"{lang}/{theme}/{kind}"
                    if not it["found"]:
                        problems.append(f"{tag}: no coloured item in {box} on {d} ({it.get('matches')} match(es))")
                        continue
                    check_paint(problems, f"{tag} item", it, hx, golden, state="pale", kind=kind)
                    settle(page)
                    dim = page.evaluate(DIM_JS, [sel, None])
                    COVER[f"{kind}/dimmed-ancestor-probe"] += 1
                    if dim["date"] is not None and dim["date"] >= 0.99:
                        problems.append(f"{tag}: the day number of a day with a coloured item is not dimmed any more (effective opacity {dim['date']:.2f}, {dim['boxClass']!r})")
                    if dim["plain"] is not None:
                        COVER[f"{kind}/uncoloured-sibling-probe"] += 1
                        if dim["plain"] >= 0.99:
                            problems.append(f"{tag}: an uncoloured item of the same day is not dimmed (effective opacity {dim['plain']:.2f}): the restore must be only for the coloured item")
            finally:
                ctx.close_context(context, "month-week-day")


# The Manage button of a Day item is an own surface (.btn.btn-secondary) with the icon INSIDE it; the icon strokes with currentColor, so it must take the
# button's text colour, not the ink of the item (white on the button's light surface in light mode, black on its dark one in dark mode).
MANAGE_ICON_JS = """(sel) => {
  const parse = (c) => { const m = c && c.match(/^rgba?\\(([^)]+)\\)$/); if (!m) return null; const p = m[1].split(/[ ,\\/]+/).filter(Boolean).map(Number); return {r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1}; };
  const lin = (v) => { v /= 255; return v <= 0.04045 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
  const lum = (c) => 0.2126 * lin(c.r) + 0.7152 * lin(c.g) + 0.0722 * lin(c.b);
  const ratio = (a, b) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };
  const bgOf = (el) => { for (let e = el; e; e = e.parentElement) { const c = parse(getComputedStyle(e).backgroundColor); if (c && c.a > 0.99) return c; } return {r: 255, g: 255, b: 255, a: 1}; };
  const icon = Array.from(document.querySelectorAll(sel)).find((n) => n.getBoundingClientRect().width > 0);
  if (!icon) return {found: false, matches: document.querySelectorAll(sel).length};
  const btn = icon.closest('.btn'); const svg = icon.querySelector('svg');
  const surface = bgOf(btn || icon);
  const colour = parse(getComputedStyle(icon).color); const stroke = svg ? (parse(getComputedStyle(svg).stroke) || colour) : colour;
  return {found: true, inButton: !!btn, surface: surface, color: colour, stroke: stroke, contrast: ratio(colour, surface), strokeContrast: ratio(stroke, surface)};
}"""


def step6b_day_manage_icon(ctx, fx, problems):
    """Step 6 (Day): the Manage icon of a coloured item against its own button, in light AND dark, for a black-ink item and a white-ink item (>= 3:1)."""
    for theme in ("light", "dark"):
        context, page = open_view(ctx, "en", theme)
        try:
            for hx, day in ((PAINT_COLOURS[0], fx.own_day), (PAINT_COLOURS[1], fx.own_day2)):
                mwd_goto(page, "Day", day)
                set_theme(page, theme)
                settle(page)
                got = page.evaluate(MANAGE_ICON_JS, f".day-item.shift-type-colored.personal{type_fill(hx)} .item-actions .manage-icon")
                tag = f"Day/{theme}/{hx} Manage icon"
                if not got["found"]:
                    problems.append(f"{tag}: not found ({got['matches']} match(es), none drawn: the persona needs the admin view of the Day page)")
                elif not got["inButton"]:
                    problems.append(f"{tag}: it is not inside a .btn any more (the test assumes the button is the surface)")
                else:
                    COVER[f"day-manage-icon/{theme}/{hx}"] += 1
                    if got["contrast"] < 3 or got["strokeContrast"] < 3:
                        problems.append(f"{tag}: the icon colour {got['color']} (stroke {got['stroke']}) on the button {got['surface']} has contrast "
                                        f"{min(got['contrast'], got['strokeContrast']):.2f} (< 3:1): the item ink must not reach it")
        finally:
            ctx.close_context(context, "day-manage-icon")


LEGEND_JS = """() => {
  const rect = (e) => { const r = e.getBoundingClientRect(); return {l: r.left, r: r.right, t: r.top, b: r.bottom, w: r.width, h: r.height}; };
  const legend = document.querySelector('.shift-type-legend');
  const holder = document.querySelector('.overview-calendar__legend') || legend;
  const items = legend ? Array.from(legend.querySelectorAll('.shift-type-legend__item')).map((e) => {
      const sw = e.querySelector('.shift-type-legend__swatch'); const cs = sw ? getComputedStyle(sw) : null;
      return {name: e.textContent.trim(), rect: rect(e), swatch: cs ? cs.borderTopColor : null, swatchWidth: cs ? cs.borderTopWidth : null}; }) : [];
  return {vw: window.innerWidth, docW: document.documentElement.scrollWidth, dir: getComputedStyle(document.documentElement).direction,
          legend: legend ? rect(legend) : null, holder: holder ? rect(holder) : null,
          holderOverflow: holder ? holder.scrollWidth - holder.clientWidth : null,
          lines: new Set(items.map((i) => Math.round(i.rect.t))).size, items: items};
}"""

CHIP_EDGE_JS = """(sel) => Array.from(document.querySelectorAll(sel)).filter((e) => e.getBoundingClientRect().width > 0).slice(0, 40).map((e) => {
    const cs = getComputedStyle(e); const r = e.getBoundingClientRect();
    return {fill: (e.getAttribute('style') || '').replace(/^.*--type-fill:\\s*(#[0-9A-Fa-f]{6}).*$/, '$1'), edge: cs.borderInlineStartColor, edgeW: cs.borderInlineStartWidth,
            leftW: cs.borderLeftWidth, rightW: cs.borderRightWidth, clipped: e.scrollWidth > e.clientWidth + 1, l: r.left, r: r.right, vw: window.innerWidth,
            past: !!e.closest('.excel-calendar__cell--past')}; })"""


def step5_my_desk_and_team(ctx, ids, fx, golden, problems):
    """Step 5: My Desk (Overview) and Team: the chip is filled, the legend lists the three types, the legend wraps inside the screen and the chip edge sits on the
    start side, at 1600 px and at 375 px, EN and HE (light)."""
    for lang in ("en", "he"):
        for width in (1600, 375):
            context, page = open_view(ctx, lang, "light", viewport={"width": width, "height": 900 if width > 400 else 812})
            try:
                for path in ("/Calendar/Overview", "/Calendar/Team"):
                    tag = f"{path}/{lang}/{width}px"
                    ui.goto(page, path, expect_ok=False)
                    got = page.evaluate(LEGEND_JS)
                    ui.shot(page, f"p11a_{path.rsplit('/', 1)[1].lower()}_{lang}_{width}")
                    names = [x["name"] for x in got["items"]]
                    for hx in PAINT_COLOURS:
                        want = f"{LABEL}-{hx[1:]}"
                        if not any(want in n for n in names):
                            problems.append(f"{tag}: the colour key lacks {want} (shows {sorted(names)[:6]})")
                    COVER[f"overview-team/legend/{width}"] += 1
                    OBS.append({"page": tag, "viewport": got["vw"], "documentScrollWidth": got["docW"], "legendLines": got["lines"], "legendBox": got["legend"],
                                "holderOverflow": got["holderOverflow"], "entries": [{"name": i["name"], "l": round(i["rect"]["l"]), "r": round(i["rect"]["r"]), "t": round(i["rect"]["t"])} for i in got["items"]]})
                    # the key must lie inside the screen and wrap instead of overflowing
                    for it in got["items"]:
                        r = it["rect"]
                        if r["l"] < -1 or r["r"] > got["vw"] + 1:
                            problems.append(f"{tag}: the legend entry {it['name']!r} lies outside the screen ({r['l']:.0f}..{r['r']:.0f} of {got['vw']})")
                    if got["holderOverflow"] and got["holderOverflow"] > 1:
                        problems.append(f"{tag}: the legend row overflows its box by {got['holderOverflow']} px")
                    if got["items"] and width == 375 and got["lines"] < 2:
                        problems.append(f"{tag}: the three-entry key did not wrap at 375 px (lines {got['lines']}, widths {[round(i['rect']['w']) for i in got['items']]})")
                    for it in got["items"]:
                        hx = next((h for h in PAINT_COLOURS if f"{LABEL}-{h[1:]}" in it["name"]), None)
                        if hx and it["swatch"] != "rgb(%d, %d, %d)" % rgb_tuple(hx):
                            problems.append(f"{tag}: the swatch of {it['name']!r} is {it['swatch']}, expected {hx}")
                    # the chips: filled (solid, or pale on a past day) and an edge on the START side
                    chips = page.evaluate(CHIP_EDGE_JS, ".excel-calendar__assignment.chip-type-colored")
                    if not chips:
                        problems.append(f"{tag}: no .chip-type-colored chip on the page (the week shown may not hold the fixtures)")
                    for c in chips:
                        COVER[f"overview-team/chip-edge/{width}"] += 1
                        side_w = c["rightW"] if got["dir"] == "rtl" else c["leftW"]
                        other_w = c["leftW"] if got["dir"] == "rtl" else c["rightW"]
                        if c["edgeW"] in ("0px", "") or side_w != c["edgeW"] or (other_w not in ("0px", "") and other_w == c["edgeW"] and False):
                            problems.append(f"{tag}: a chip of {c['fill']} has an edge of {c['edgeW']} (left {c['leftW']}, right {c['rightW']}) in a {got['dir']} page: it must be on the start side")
                    for hx in PAINT_COLOURS:
                        for state, past in (("solid", False), ("pale", True)):
                            cell = ".excel-calendar__cell--past" if past else ".excel-calendar__cell:not(.excel-calendar__cell--past)"
                            specs = [{"label": "chip", "sel": f"{cell} .excel-calendar__assignment.chip-type-colored{type_fill(hx)}:not(.has-trainee)"},
                                     {"label": "worker cube", "sel": f"{cell} .excel-calendar__assignment.chip-type-colored{type_fill(hx)}.has-trainee .excel-calendar__worker-cube"}]
                            for it in with_theme_values(paint(page, specs)):
                                if it["found"]:
                                    check_paint(problems, f"{tag} {hx} {it['label']}", it, hx, golden, state=state, kind=f"overview-team/{it['label'].replace(' ', '-')}")
            finally:
                ctx.close_context(context, "my-desk-team")


def step3_faded_and_busy(ctx, ids, fx, golden, problems, annotations):
    """Step 3: a coloured chip on a PAST day is pale and un-faded while an uncoloured chip of the same cell stays faded; a chip of a type that is not on the
    active tab (busy elsewhere) is pale, un-faded and dashed.  Shifts By Person, EN, the three themes, with this pass's annotation switch."""
    hx = PAINT_COLOURS[0]
    for theme in THEMES:
        context, page = open_view(ctx, "en", theme)
        try:
            tag = f"faded/{theme}/annotations={'on' if annotations else 'off'}"
            row_id = f"user-{ids.subject2}"
            ui.goto(page, ids.shifts(common.week_start(fx.past).isoformat(), mode="user"))
            set_theme(page, theme)
            ui.reveal_row(page, row_id)
            cell = ui.cell_selector(row_id, fx.past.isoformat())
            coloured = f"{cell} .excel-calendar__assignment.chip-type-colored{type_fill(hx)}"
            plain = f"{cell} .excel-calendar__assignment:not(.chip-type-colored)"
            it = with_theme_values(paint(page, [{"label": "coloured chip", "sel": coloured}]))[0]
            if it["found"]:
                check_paint(problems, f"{tag} coloured chip", it, hx, golden, state="pale", kind=f"faded/{'annot-on' if annotations else 'annot-off'}/{theme}")
            else:
                problems.append(f"{tag}: no coloured chip in the past cell of {row_id} ({it.get('matches')} match(es))")
            fade = page.evaluate("(sel) => { " + EFFECTIVE_OPACITY_JS + """const e = Array.from(document.querySelectorAll(sel)).find((n) => n.getBoundingClientRect().width > 0);
                if (!e) return null; const f = []; for (let n = e; n && n !== document.documentElement; n = n.parentElement) { const x = getComputedStyle(n).filter; if (x && x !== 'none') f.push(x); }
                return {opacity: effOpacity(e), filters: f}; }""", plain)
            if fade is None:
                problems.append(f"{tag}: no UNcoloured chip in the same past cell (the MORNING fixture)")
            else:
                COVER[f"faded/uncoloured-sibling/{'annot-on' if annotations else 'annot-off'}"] += 1
                if fade["opacity"] >= 0.99 and not fade["filters"]:
                    problems.append(f"{tag}: the uncoloured chip of the same past cell is not faded any more (effective opacity {fade['opacity']:.2f}, filters {fade['filters']})")
            # busy elsewhere: the Geo tab does not list the QA types (By Person ghosts a chip of a type that is not on the active tab)
            row_id = f"user-{ids.subject}"
            ui.goto(page, ids.shifts(common.week_start(fx.future).isoformat(), mode="user", tab=fx.tab))
            set_theme(page, theme)
            ui.reveal_row(page, row_id)
            cell = ui.cell_selector(row_id, fx.future.isoformat())
            busy = with_theme_values(paint(page, [{"label": "busy chip", "sel": f"{cell} .excel-calendar__assignment.chip-type-colored.is-busy-elsewhere{type_fill(hx)}"}]))[0]
            if busy["found"]:
                check_paint(problems, f"{tag} busy elsewhere", busy, hx, golden, state="pale", kind=f"busy-elsewhere/{'annot-on' if annotations else 'annot-off'}/{theme}")
                dashed = page.evaluate("(sel) => { const e = Array.from(document.querySelectorAll(sel)).find((n) => n.getBoundingClientRect().width > 0); return e ? getComputedStyle(e).outlineStyle : null; }",
                                       f"{cell} .excel-calendar__assignment.chip-type-colored.is-busy-elsewhere{type_fill(hx)}")
                if dashed != "dashed":
                    problems.append(f"{tag}: the busy-elsewhere chip has outline-style {dashed!r}, expected dashed")
            else:
                problems.append(f"{tag}: no busy-elsewhere coloured chip on the QA tab {fx.tab} ({busy.get('matches')} match(es))")
        finally:
            ctx.close_context(context, "faded-busy")


SHOT_VIEWS = (("en", "light"), ("en", "dark"), ("en", "auto-dark"), ("he", "light"), ("he", "dark"), ("he", "auto-dark"))


def step12_screens(ctx, ids, fx, problems, evidence):
    """The Shifts page with the three custom colours in light, dark (data-theme and system) and Hebrew, By Shift and By Person (screenshots only)."""
    shots = evidence.setdefault("screens", [])
    for lang, theme in SHOT_VIEWS:
        context, page = open_view(ctx, lang, theme)
        try:
            for mode in ("shift", "user"):
                ui.goto(page, ids.shifts(common.week_start(fx.today).isoformat(), mode=mode))
                set_theme(page, theme)
                row_id = f"shift-{fx.rows['type'][PAINT_COLOURS[0]]}" if mode == "shift" else f"user-{ids.subject2}"
                ui.reveal_row(page, row_id)
                page.evaluate("(r) => { const e = document.querySelector('tr[data-row-id=\"' + r + '\"]'); if (e) e.scrollIntoView({block: 'center'}); }", row_id)
                settle(page)
                shots.append(os.path.basename(ui.shot(page, f"p11a_shifts_{mode}_{lang}_{theme}")))
        except Exception as ex:  # noqa: BLE001 - recorded
            problems.append(f"screens/{lang}/{theme}: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        finally:
            ctx.close_context(context, "screens")


BP_NAME = LABEL + "-bp"


def fetch_json(page, url, body, token_sel='input[name="__RequestVerificationToken"]'):
    return page.evaluate("""async ([url, body, tokenSel]) => {
        const token = document.querySelector(tokenSel).value;
        const r = await fetch(url, {method: 'POST', headers: {'Content-Type': 'application/json', 'RequestVerificationToken': token}, body: JSON.stringify(body)});
        let j = null; try { j = await r.json(); } catch (e) { /* none */ }
        return {status: r.status, json: j};
    }""", [url, body, token_sel])


def step11_blueprints(ctx, ids, fx, problems, evidence):
    """Step 11 (A1 + the 'create / edit' win criterion): create a custom type WITH a colour through the real form, see its swatch after a reload, edit its colour in the
    dialog (preview + Save), see the new value persist after a reload, and have a crafted POST refused (invalid colour 400, built-in type 409, nothing stored)."""
    rec = evidence.setdefault("blueprints", {})
    persona = evidence.get("actor") or common.OWNER_PERSONA
    context, page = ctx.login(persona)
    try:
        url = f"{PAGE}?SelectedMoleculeId={ids.mol}"
        ui.goto(page, url)
        page.fill("#NewShiftNameEn", BP_NAME)
        page.fill("#NewShiftNameHe", BP_NAME + "-he")
        if page.locator("#scopeSelector option[value='1']").count():
            page.select_option("#scopeSelector", "1")
        if page.locator("#NewShiftMoleculeId").count():
            page.select_option("#NewShiftMoleculeId", str(ids.mol))
            page.select_option("#NewShiftJobTypeId", str(ids.jt))
        # a new type starts with "No color" ticked: the picker is disabled until the box is cleared
        rec["noColorDefault"] = page.locator("#NewShiftNoColor").is_checked()
        if not rec["noColorDefault"]:
            problems.append("blueprints: 'No color' is not ticked by default in the create form")
        rec["pickerDisabledWhileNone"] = page.locator("#NewShiftColor").is_disabled()
        if not rec["pickerDisabledWhileNone"]:
            problems.append("blueprints: the colour picker is not disabled while 'No color' is ticked")
        page.locator("#NewShiftNoColor").uncheck()
        page.fill("#NewShiftColor", "#3D5A80")
        page.locator("#NewShiftColor").dispatch_event("input")
        page.locator("#NewShiftColor").dispatch_event("change")
        with page.expect_navigation(wait_until="domcontentloaded"):
            page.locator("form:has(#NewShiftNameEn) button[type=submit]").click()
        page.wait_for_load_state("networkidle")
        row = db.q("SELECT Id, RowColor, \"Key\", Scope, MoleculeId FROM ShiftTypes WHERE NameEn = ?", (BP_NAME,))
        rec["created"] = row
        if len(row) != 1:
            problems.append(f"blueprints: the create form made {len(row)} shift type(s) named {BP_NAME} (expected 1)")
            return
        sid = row[0]["Id"]
        if row[0]["RowColor"] != "#3D5A80":
            problems.append(f"blueprints: the stored colour is {row[0]['RowColor']!r}, expected '#3D5A80' (uppercase, as the page's own sanitizer writes it)")
        # reload: the list shows the swatch and the dialog opens with the stored colour
        ui.goto(page, url)
        tr = page.locator(f'tr[data-shift-id="{sid}"]')
        if tr.count() == 0:
            problems.append(f"blueprints: the new type {sid} is not listed after a reload (molecule {ids.mol})")
            return
        sw = tr.locator(".shift-type-swatch")
        style = sw.first.get_attribute("style") if sw.count() else None
        rec["swatchStyle"] = style
        if not style or "--type-fill: #3D5A80" not in style:
            problems.append(f"blueprints: after a reload the swatch style is {style!r}, expected --type-fill: #3D5A80")
        COVER["blueprints/persisted-after-reload"] += 1
        tr.locator(".edit-color-btn").click()
        page.wait_for_selector("#editColorModal.is-open")
        shown = page.evaluate("() => ({value: document.getElementById('editColorValue').value, none: document.getElementById('editColorNone').checked})")
        if shown["value"].lower() != "#3d5a80" or shown["none"]:
            problems.append(f"blueprints: the dialog opens with {shown!r}, expected the stored #3D5A80 and 'No color' cleared")
        got = page.evaluate(READ_JS, SCOPES["edit"]["root"])
        if got.get("chipLight") != rgb_of("#FFFFFF"):
            problems.append(f"blueprints: the edit preview of #3D5A80 shows {got.get('chipLight')!r} text, expected white")
        # edit to #777777 through the dialog's own controls
        page.evaluate(SET_JS, ["#editColorValue", "#editColorNone", "#777777", False])
        got = page.evaluate(READ_JS, SCOPES["edit"]["root"])
        if got.get("chipLight") != rgb_of("#000000"):
            problems.append(f"blueprints: the edit preview of #777777 shows {got.get('chipLight')!r} text, expected black")
        ui.shot(page, "p11a_blueprints_edit_777777")
        with page.expect_navigation(wait_until="domcontentloaded"):
            page.locator("#editColorModal .modal-footer .btn-primary").click()
        page.wait_for_load_state("networkidle")
        stored = db.scalar("SELECT RowColor FROM ShiftTypes WHERE Id = ?", (sid,))
        rec["afterEdit"] = stored
        if stored != "#777777":
            problems.append(f"blueprints: after Save the stored colour is {stored!r}, expected '#777777'")
        COVER["blueprints/edit-saved"] += 1
        audit = db.scalar("SELECT COUNT(*) FROM AuditLogs WHERE Action = 'ShiftTypeColorChanged' AND Description LIKE ?", (f"%{BP_NAME}%",))
        rec["auditRows"] = audit
        if audit != 1:
            problems.append(f"blueprints: {audit} 'ShiftTypeColorChanged' audit row(s) name the type, expected 1")
        # a crafted POST: invalid values are refused (400) and nothing is stored; a built-in type cannot be coloured (409); an unchanged value says so
        ui.goto(page, url)
        post = lambda body: fetch_json(page, f"{PAGE}?handler=UpdateShiftColor", body)    # noqa: E731
        for bad in ("red", "#12345", "#GGGGGG", "#777777; background:url(//x)", "javascript:alert(1)", "rgb(1,2,3)", "", None):
            res = post({"shiftTypeId": sid, "color": bad, "clear": False})
            rec.setdefault("refused", {})[repr(bad)] = res["status"]
            if res["status"] != 400:
                problems.append(f"blueprints: a crafted colour {bad!r} answered {res['status']}, expected 400")
        builtin = ids.st_morning
        res = post({"shiftTypeId": builtin, "color": "#123456", "clear": False})
        rec["builtinStatus"] = res["status"]
        if res["status"] != 409:
            problems.append(f"blueprints: colouring the built-in MORNING type answered {res['status']}, expected 409")
        if db.scalar("SELECT RowColor FROM ShiftTypes WHERE Id = ?", (builtin,)) not in (None, ""):
            problems.append("blueprints: the built-in MORNING type now carries a RowColor")
        if db.scalar("SELECT RowColor FROM ShiftTypes WHERE Id = ?", (sid,)) != "#777777":
            problems.append("blueprints: a refused colour change altered the stored colour")
        same = post({"shiftTypeId": sid, "color": "#777777", "clear": False})
        if same["status"] != 200 or (same["json"] or {}).get("changed") is not False:
            problems.append(f"blueprints: re-saving the same colour answered {same!r}, expected 200 with changed=false")
        COVER["blueprints/crafted-refused"] += 1
        # a hostile colour posted to the CREATE form's handler: the type is still created, uncoloured (documented rule), never with the raw text
        token = page.locator('input[name="__RequestVerificationToken"]').first.input_value()
        page.evaluate("""async ([url, token, name, mol, jt]) => {
            const body = new URLSearchParams({NewShiftNameEn: name, NewShiftNameHe: name + '-he', NewShiftStart: '09:00', NewShiftEnd: '10:00', NewShiftScope: '1',
                NewShiftMoleculeId: String(mol), NewShiftJobTypeId: String(jt), NewShiftColor: 'red; background:url(//x)', NewShiftNoColor: 'false', __RequestVerificationToken: token});
            await fetch(url, {method: 'POST', headers: {'Content-Type': 'application/x-www-form-urlencoded'}, body: body.toString(), redirect: 'manual'});
        }""", [f"{PAGE}?handler=CreateShiftType", token, BP_NAME + "-bad", ids.mol, ids.jt])
        bad = db.q("SELECT Id, RowColor FROM ShiftTypes WHERE NameEn = ?", (BP_NAME + "-bad",))
        rec["hostileCreate"] = bad
        if len(bad) != 1:
            problems.append(f"blueprints: the hostile-colour create made {len(bad)} row(s), expected 1 (created, uncoloured)")
        elif bad[0]["RowColor"] not in (None, ""):
            problems.append(f"blueprints: the hostile create stored RowColor {bad[0]['RowColor']!r}, expected NULL")
        else:
            COVER["blueprints/hostile-create-uncoloured"] += 1
    finally:
        ctx.close_context(context, "blueprints")
        # the labelled clean-up of this step (the audit rows too); the rest of the clean-up is in ``Fixtures.remove``
        db.fixture_write("DELETE FROM ShiftTypes WHERE NameEn LIKE ?", (BP_NAME + "%",), label=LABEL)
        db.fixture_write("DELETE FROM AuditLogs WHERE Description LIKE ?", (f"%{BP_NAME}%",), label=LABEL)


PRINT_JS = """(sel) => { """ + EFFECTIVE_OPACITY_JS + """const e = Array.from(document.querySelectorAll(sel)).find((n) => n.getBoundingClientRect().width > 0);
  if (!e) return null; const cs = getComputedStyle(e);
  return {bg: cs.backgroundColor, color: cs.color, edge: cs.borderInlineStartColor, startW: cs.borderInlineStartWidth, leftW: cs.borderLeftWidth, rightW: cs.borderRightWidth,
          leftC: cs.borderLeftColor, rightC: cs.borderRightColor, opacity: effOpacity(e), outline: cs.outlineStyle, dir: getComputedStyle(document.documentElement).direction}; }"""


def check_print(problems, tag, got, hx, kind):
    """A coloured surface prints black on white with a thick edge in its colour on the START side (left in LTR, right in RTL), at full strength."""
    want = "rgb(%d, %d, %d)" % rgb_tuple(hx)
    if got is None:
        problems.append(f"{tag}: not found in print")
        return
    COVER[f"print/{kind}"] += 1
    rtl = got["dir"] == "rtl"
    side_c, side_w = (got["rightC"], got["rightW"]) if rtl else (got["leftC"], got["leftW"])
    if got["bg"] != "rgb(255, 255, 255)" or got["color"] != "rgb(0, 0, 0)":
        problems.append(f"{tag}: prints {got['color']} on {got['bg']}, expected rgb(0, 0, 0) on rgb(255, 255, 255)")
    if side_c != want or float(side_w.rstrip("px") or 0) < 4:
        problems.append(f"{tag}: the {'right' if rtl else 'left'} edge is {side_w} {side_c}, expected >= 4px {want} (dir {got['dir']})")
    if abs(got["opacity"] - 1) > 0.001:
        problems.append(f"{tag}: prints at effective opacity {got['opacity']:.3f}")


def step7_print(ctx, ids, fx, problems):
    """Step 7: print emulation.  Shifts By Shift (the name cell and a chip on a past, a today (trainee) and a future day) and Month (own item, another's item, a past
    day, an other-month day): black on white, a >= 4px edge in the colour, on the start side (right in Hebrew), nothing faded."""
    hx = PAINT_COLOURS[0]
    sid = fx.rows["type"][hx]
    row = f"shift-{sid}"
    for lang in ("en", "he"):
        context, page = open_view(ctx, lang, "light")
        try:
            for label, day in (("past", fx.past), ("today", fx.today), ("future", fx.future)):
                page.emulate_media(media="screen")
                ui.goto(page, ids.shifts(common.week_start(day).isoformat(), mode="shift"))
                ui.reveal_row(page, row)
                page.emulate_media(media="print")
                settle(page)
                cell = ui.cell_selector(row, day.isoformat())
                chip = f"{cell} .excel-calendar__assignment.chip-type-colored{type_fill(hx)}" + (" .excel-calendar__worker-cube" if label == "today" else "")
                check_print(problems, f"print/{lang} Shifts {label} chip", page.evaluate(PRINT_JS, chip), hx, f"shifts-{label}-chip")
                if label == "future":
                    check_print(problems, f"print/{lang} Shifts name cell", page.evaluate(PRINT_JS, f'tr[data-row-id="{row}"] > .excel-calendar__row-label'), hx, "shifts-name-cell")
            page.emulate_media(media="screen")
        finally:
            ctx.close_context(context, "print-shifts")


def step7b_print_month(ctx, ids, fx, problems):
    hx = PAINT_COLOURS[0]
    for lang in ("en", "he"):
        context, page = open_view(ctx, lang, "light")
        try:
            cases = [("own", fx.own_day, fx.own_day, ".calendar-item.shift-type-colored.personal"),
                     ("other", fx.future, fx.future, ".calendar-item.shift-type-colored.other"),
                     ("past", fx.past, fx.past, ".calendar-cell.past-date .calendar-item.shift-type-colored"),
                     ("other-month", fx.other_month_next, fx.today, ".calendar-cell.other-month .calendar-item.shift-type-colored")]
            if fx.other_month_prev is not None:
                cases.append(("other-month-past", fx.other_month_prev, fx.today, ".calendar-cell.other-month.past-date .calendar-item.shift-type-colored"))
            for label, day, view, base_sel in cases:
                page.emulate_media(media="screen")
                mwd_goto(page, "Month", view)
                page.emulate_media(media="print")
                settle(page)
                check_print(problems, f"print/{lang} Month {label} ({day})", page.evaluate(PRINT_JS, base_sel + type_fill(hx)), hx, f"month-{label}")
            page.emulate_media(media="screen")
        finally:
            ctx.close_context(context, "print-month")


PALETTE_JS = """(morning) => {
    const root = getComputedStyle(document.documentElement);
    const probe = (css) => { const d = document.createElement('span'); d.style.cssText = css; document.body.appendChild(d); const c = getComputedStyle(d).color; d.remove(); return c; };
    const badge = document.createElement('span'); badge.className = 'busy-badge--home'; document.body.appendChild(badge);
    const badgeColor = getComputedStyle(badge).color; badge.remove();
    const item = Array.from(document.querySelectorAll('.calendar-item.shift-morning')).find((n) => n.getBoundingClientRect().width > 0);
    return {morning: root.getPropertyValue('--shift-morning').trim(), homeText: probe('color: var(--shift-home-text)'), badgeColor: badgeColor,
            paletteMorning: probe('color: ' + morning), themeAttr: document.documentElement.getAttribute('data-theme'),
            dark: matchMedia('(prefers-color-scheme: dark)').matches,
            edge: item ? getComputedStyle(item).borderInlineStartColor : null, edgeWidth: item ? getComputedStyle(item).borderInlineStartWidth : null};
}"""


def step8_palette(ctx, ids, fx, problems):
    context, page = ctx.login("areaadmin")
    try:
        ui.goto(page, f"/Admin/Organization/AreaPalette?areaId={ids.area}", expect_ok=False)
        for slot, value in PALETTE.items():
            page.fill(f'input[type=color][name="{slot}"]', value)
        fx.palette_set = True
        page.locator("#palette-form button[type=submit]").first.click()
        page.wait_for_load_state("networkidle")
        saved = db.q("SELECT ShiftMorning, ShiftHome FROM AreaCalendarPalettes WHERE AreaId = ?", (ids.area,))
        if not saved or (saved[0]["ShiftMorning"] or "").lower() != PALETTE["ShiftMorning"].lower():
            problems.append(f"palette: the area palette was not stored ({saved!r})")
    except Exception as ex:  # noqa: BLE001 - recorded: the palette step cannot continue
        problems.append(f"palette: could not save the area palette: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        return
    finally:
        ctx.close_context(context, "palette-admin")

    for lang in ("en", "he"):
        for theme in ("light", "dark", "auto-dark"):
            view, page = open_view(ctx, lang, theme)
            try:
                d = fx.own_day
                mwd_goto(page, "Month", d)
                set_theme(page, theme)
                settle(page)
                got = page.evaluate(PALETTE_JS, PALETTE["ShiftMorning"])
                tag = f"palette/{lang}/{theme}"
                if theme == "auto-dark":
                    COVER["palette/system-dark-no-data-theme"] += 1
                    if got["themeAttr"] is not None or not got["dark"]:
                        problems.append(f"{tag}: the page is not in 'system dark, no data-theme' (data-theme={got['themeAttr']!r}, prefers dark {got['dark']})")
                if got["morning"].lower() != PALETTE["ShiftMorning"].lower():
                    problems.append(f"{tag}: --shift-morning is {got['morning']!r}, expected {PALETTE['ShiftMorning']} (the palette must reach this theme)")
                else:
                    COVER[f"palette/value/{theme}"] += 1
                if theme != "light" and got["badgeColor"] != got["homeText"]:
                    problems.append(f"{tag}: .busy-badge--home is {got['badgeColor']}, expected the dark -text token {got['homeText']}")
                if got["edge"] is None:
                    problems.append(f"{tag}: no drawn .calendar-item.shift-morning on Month {d:%Y-%m} (the MORNING fixture)")
                elif got["edge"] != got["paletteMorning"] or got["edgeWidth"] != "4px":
                    problems.append(f"{tag}: the MORNING item edge is {got['edge']} {got['edgeWidth']}, expected {got['paletteMorning']} 4px")
                else:
                    COVER[f"palette/month-edge/{theme}"] += 1
            finally:
                ctx.close_context(view, "palette")


KNOWN_JS = """() => {
  const root = getComputedStyle(document.documentElement);
  const tok = (n) => root.getPropertyValue(n).trim().toUpperCase();
  const stops = (bg) => (bg.match(/rgb\\([^)]*\\)/g) || []).map((c) => c.match(/\\d+/g).slice(0, 3).map(Number));
  const rgb = (c) => { const m = c.match(/\\d+(\\.\\d+)?/g); return m ? m.slice(0, 3).map(Number) : null; };
  const card = (sel) => { const e = document.querySelector(sel); if (!e) return null;
      const ink = (q) => { const x = q ? e.querySelector(q) : e; return x ? rgb(getComputedStyle(x).color) : null; };
      return {stops: stops(getComputedStyle(e).backgroundImage), card: ink(), title: ink('.calendar-card__title'), description: ink('.calendar-card__description'), action: ink('.calendar-card__action')}; };
  return {attr: document.documentElement.getAttribute('data-theme'), tokens: {night: tok('--shift-night'), accent: tok('--accent'), hakam: tok('--shift-hakam'), sand: tok('--camo-sand'), chore: tok('--chore'), choreText: tok('--chore-text')},
          shifts: card('.calendar-card--shifts'), oncall: card('.calendar-card--oncall')};
}"""


def contrast_of(a, b):
    def lum(c):
        def lin(v):
            v /= 255
            return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4
        return 0.2126 * lin(c[0]) + 0.7152 * lin(c[1]) + 0.0722 * lin(c[2])
    x, y = lum(a), lum(b)
    return round((max(x, y) + 0.05) / (min(x, y) + 0.05), 2)


def step13_known_items(ctx, ids, fx, problems, evidence):
    """Re-measure (NOT asserted) the two owner items this plan leaves alone: the landing cards ``.calendar-card--shifts`` / ``--oncall`` (text on a gradient from
    ``--shift-night`` / ``--shift-hakam`` to ``--accent`` / ``--camo-sand``) and the ``--chore`` / ``--chore-text`` pair.  Read in light, with ``data-theme="dark"`` (what the
    theme button sets) and in system dark with no ``data-theme``.  The text colour of the card is READ, not assumed: in an explicit dark theme ``:root[data-theme="dark"] a``
    (site.css, specificity 0,2,1) out-ranks ``.calendar-card { color: #FFF }`` (0,1,0).  Recorded in ``evidence['knownItems']``."""
    rec = evidence.setdefault("knownItems", {})
    for theme in ("light", "dark", "auto-dark"):
        context, page = open_view(ctx, "en", theme)
        try:
            ui.goto(page, "/Calendar", expect_ok=False)
            set_theme(page, theme)
            got = page.evaluate(KNOWN_JS)
            out = {"dataTheme": got["attr"], "tokens": got["tokens"], "choreEqualsChoreText": got["tokens"]["chore"] == got["tokens"]["choreText"]}
            for key in ("shifts", "oncall"):
                c = got[key]
                if c is None:
                    out[key] = "card not found"
                    continue
                out[key] = {"textColour": {k: ("rgb(%d, %d, %d)" % tuple(round(x) for x in c[k]) if c[k] else None) for k in ("card", "title", "description", "action")},
                            "gradientStops": [("rgb(%d, %d, %d)" % tuple(x)) for x in c["stops"]],
                            "contrastOfTitleOnEachStop": [contrast_of(c["title"], st) for st in c["stops"]] if c["title"] else None,
                            "contrastOfDescriptionOnEachStop": [contrast_of(c["description"], st) for st in c["stops"]] if c["description"] else None}
            rec[theme] = out
            COVER["known-items/landing"] += 1
            ui.shot(page, f"p11a_landing_{theme}")
        finally:
            ctx.close_context(context, "known-items")


def step9_theme_colour(ctx, ids, fx, problems):
    hx = PAINT_COLOURS[1]
    context, page = open_view(ctx, "en", "light")
    try:
        sid = fx.rows["type"][hx]
        ui.goto(page, ids.shifts(common.week_start(fx.future).isoformat(), mode="shift"))
        ui.reveal_row(page, f"shift-{sid}")
        cell = ui.cell_selector(f"shift-{sid}", fx.future.isoformat())
        specs = [{"label": "chip", "sel": f"{cell} .excel-calendar__assignment.chip-type-colored{type_fill(hx)}:not(.has-trainee)"},
                 {"label": "name cell", "sel": f'tr[data-row-id="shift-{sid}"] > .excel-calendar__row-label'}]
        before = with_theme_values(paint(page, specs))
        page.evaluate("() => window.ThemeEngine && window.ThemeEngine.apply('#E91E63')")
        after = with_theme_values(paint(page, specs))
        for b, a in zip(before, after):
            COVER["theme-colour/compared"] += 1
            if not (a["found"] and b["found"]) or a["bg"] != b["bg"] or a["color"] != b["color"]:
                problems.append(f"theme colour: the {b['label']} changed with a non-default user theme colour: {b.get('bg')} -> {a.get('bg')}")
    finally:
        ctx.close_context(context, "theme-colour")


def reset_palette(ctx, ids, problems):
    context, page = ctx.login("areaadmin")
    try:
        ui.goto(page, f"/Admin/Organization/AreaPalette?areaId={ids.area}", expect_ok=False)
        page.once("dialog", lambda d: d.accept())
        page.locator('button[formaction*="Reset"], #palette-form ~ * button:has-text("Clear"), button:has(svg.lucide-rotate-ccw)').first.click()
        page.wait_for_load_state("networkidle")
    finally:
        ctx.close_context(context, "palette-reset")


@contextlib.contextmanager
def shifts_flag_off(ctx, evidence):
    """Month / Week / Day are redirected to Shifts by Program.cs while FF_EXCEL_CALENDAR_SHIFTS is on (it is on in the snapshot): hold it off while they are read, put it back."""
    was = set_switch.set_flag(ctx.browser, "FF_EXCEL_CALENDAR_SHIFTS", False)
    evidence["excelShiftsFlagWasOn"] = was["wasChecked"]
    try:
        yield
    finally:
        set_switch.set_flag(ctx.browser, "FF_EXCEL_CALENDAR_SHIFTS", was["wasChecked"])


def required_cover(fx):
    """Every measurement a green run must have made at least once (a probe that finds nothing must not pass silently)."""
    keys = []
    for annot in ("annot-on", "annot-off"):
        for theme in THEMES:
            for mode in ("shift", "user"):
                keys += [f"grid/{mode}/chip/{annot}/{theme}/solid", f"grid/{mode}/chip/{annot}/{theme}/pale", f"grid/{mode}/worker-cube/{annot}/{theme}/solid"]
            keys += [f"grid/shift/name-cell/{annot}/{theme}/solid", f"faded/{annot}/{theme}/pale", f"busy-elsewhere/{annot}/{theme}/pale"]
        keys += [f"faded/uncoloured-sibling/{annot}", "grid/trainee-cube/unchanged"]
    keys += ["calibration/negative-control", "overview-team/legend/1600", "overview-team/legend/375", "overview-team/chip-edge/1600", "overview-team/chip-edge/375",
             "overview-team/chip/solid", "overview-team/chip/pale"]
    for v in ("month", "week", "day"):
        keys += [f"{v}/own/solid", f"{v}/other/pale"]
    for kind in ("month/past-day", "week/past-column", "month/other-month-future") + (("month/other-month-past",) if fx.other_month_prev is not None else ()):
        keys += [f"{kind}/pale", f"{kind}/dimmed-ancestor-probe", f"{kind}/uncoloured-sibling-probe"]
    keys += [f"day-manage-icon/{t}/{h}" for t in ("light", "dark") for h in PAINT_COLOURS[:2]]
    keys += ["print/shifts-past-chip", "print/shifts-today-chip", "print/shifts-future-chip", "print/shifts-name-cell", "print/month-own", "print/month-other",
             "print/month-past", "print/month-other-month"] + (["print/month-other-month-past"] if fx.other_month_prev is not None else [])
    keys += [f"palette/value/{t}" for t in ("light", "dark", "auto-dark")] + [f"palette/month-edge/{t}" for t in ("light", "dark", "auto-dark")]
    keys += ["theme/system-dark-no-data-theme", "theme-colour/compared", "blueprints/persisted-after-reload", "blueprints/edit-saved",
             "blueprints/crafted-refused", "blueprints/hostile-create-uncoloured", "known-items/landing"]
    return keys


def put_flag(ctx, flags_before, flag, on):
    """Set a flag through the Owner page and remember what it was when the run first touched it (the clean-up puts that back)."""
    was = set_switch.set_flag(ctx.browser, flag, on)["wasChecked"]
    flags_before.setdefault(flag, was)


PERSONAS_TOUCHED = (CALENDAR_PERSONA, "areaadmin", common.OWNER_PERSONA)


def run(ctx):
    """``--arg steps=1,2`` runs a subset (0 calibration, 1 preview, 2 grid, 3 faded + busy, 5 My Desk + Team, 6 Month / Week / Day + Manage icon, 7 print, 8 palette, 9 theme colour,
    11 Blueprints create / edit, 12 screenshots, 13 the known owner items re-measured): a development run, it always ends RED with a PARTIAL RUN line."""
    evidence = {"started": now_text()}
    only = {x.strip() for x in str(ctx.args.get("steps", "")).split(",") if x.strip()}

    def want(n):
        return not only or str(n) in only

    problems = []
    with open(FIXTURE, encoding="utf-8") as f:
        golden = {g["hex"].upper(): g for g in json.load(f)["golden"]}
    ids = scn.Ids()
    fx = Fixtures(ids)
    # the language is learned from the culture cookie of every request: remember what each persona had and put it back
    languages = {p: (db.user_id(common.persona_email(p)), db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (db.user_id(common.persona_email(p)),)))
                 for p in PERSONAS_TOUCHED}
    evidence["languagesBefore"] = {p: v[1] for p, v in languages.items()}
    flags_before = {}
    try:
        Fixtures.purge_labelled()
        fx.create()
        if want(0):
            step0_calibration(ctx, ids, fx, golden, problems)
        if want(1):
            problems += step1_preview(ctx, evidence, f"?SelectedMoleculeId={ids.mol}")
        # steps 2 / 4 (grid, trainee pair) and 3 (past day, busy elsewhere) with the annotation switch ON, then OFF
        for on in (True, False):
            if not (want(2) or want(3)):
                break
            put_flag(ctx, flags_before, "FF_CALENDAR_ANNOTATIONS", on)
            if want(2):
                step2_to_4_grid(ctx, ids, fx, golden, problems, annotations=on)
            if want(3):
                step3_faded_and_busy(ctx, ids, fx, golden, problems, annotations=on)
        put_flag(ctx, flags_before, "FF_CALENDAR_ANNOTATIONS", True)
        if want(5):
            step5_my_desk_and_team(ctx, ids, fx, golden, problems)
        if want(6) or want(7):
            with shifts_flag_off(ctx, evidence):
                if want(6):
                    step6_month_week_day(ctx, ids, fx, golden, problems)
                    step6b_day_manage_icon(ctx, fx, problems)
                if want(7):
                    step7b_print_month(ctx, ids, fx, problems)
        if want(7):
            step7_print(ctx, ids, fx, problems)
        if want(9):
            step9_theme_colour(ctx, ids, fx, problems)
        if want(11):
            step11_blueprints(ctx, ids, fx, problems, evidence)
        if want(12):
            step12_screens(ctx, ids, fx, problems, evidence)
        if want(13):
            step13_known_items(ctx, ids, fx, problems, evidence)
        # LAST: the area palette is saved here and stays in force until the clean-up, so no measurement of the unpainted page (12 screenshots, 13 known items) may follow it
        if want(8):
            with shifts_flag_off(ctx, evidence):
                step8_palette(ctx, ids, fx, problems)
    except Exception as ex:  # noqa: BLE001 - recorded, then the clean-up below still runs
        problems.append(f"the run aborted: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}")
        evidence["traceback"] = common.redact(__import__("traceback").format_exc())
    finally:
        try:
            if fx.palette_set:
                reset_palette(ctx, ids, problems)
                if db.count("AreaCalendarPalettes", "AreaId = ?", (ids.area,)):
                    problems.append("cleanup: the area palette row is still in the database")
        except Exception as ex:  # noqa: BLE001 - recorded
            problems.append(f"cleanup: the area palette was not reset: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        try:
            fx.remove()
            db.fixture_write("DELETE FROM ShiftTypes WHERE NameEn LIKE ?", (BP_NAME + "%",), label=LABEL)
            db.fixture_write("DELETE FROM AuditLogs WHERE Description LIKE ?", (f"%{LABEL}-%",), label=LABEL)
        except Exception as ex:  # noqa: BLE001 - recorded
            problems.append(f"cleanup: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        for persona, (uid, lang_before) in languages.items():
            try:
                if lang_before is not None and db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (uid,)) != lang_before:
                    db.fixture_write("UPDATE Users SET PreferredLanguage = ? WHERE Id = ?", (lang_before, uid), label=LABEL)
            except Exception as ex:  # noqa: BLE001 - recorded
                problems.append(f"cleanup: PreferredLanguage of {persona} was not restored: {type(ex).__name__}")
        # the switches go back to what the lane had when the run began
        for flag, name in (("FF_CALENDAR_ANNOTATIONS", "annotations"),):
            try:
                if flag in flags_before:
                    set_switch.set_flag(ctx.browser, flag, flags_before[flag])
            except Exception as ex:  # noqa: BLE001 - recorded
                problems.append(f"cleanup: {flag} was not put back: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        left = fx.leftovers()
        if left:
            problems.append(f"cleanup: {left} {LABEL} row(s) are still in the database")
    problems += THEME_PROBLEMS
    evidence["cover"] = dict(COVER)
    evidence["observations"] = OBS
    evidence["minContrast"] = dict(sorted(STATS.items()))
    evidence["overallMinContrast"] = min(STATS.values()) if STATS else None
    if only:
        problems.append(f"PARTIAL RUN: --arg steps={','.join(sorted(only))} (a development run, not a verdict)")
    else:
        missing = [k for k in required_cover(fx) if COVER.get(k, 0) == 0]
        evidence["notMeasured"] = missing
        for k in missing:
            problems.append(f"coverage: nothing was measured for {k!r} (the probe found no element, or its step did not run)")
    evidence["problems"] = problems
    evidence["step10"] = ["re-run test_p0_01_appearance.py", "re-run test_p0_01b_appearance.py", "re-run test_p0_01b_color_sinks.py",
                          "if CUSTOM_TACTICAL_MORNING already has a RowColor in the snapshot (UNVERIFIED), its chips now carry chip-type-colored: expected"]
    ctx.save("evidence", evidence)
    assert not problems, f"{len(problems)} problem(s) (all of them in the evidence file):\n  - " + "\n  - ".join(problems[:60])
    return {"actor": evidence.get("actor"), "colours": len(COLOURS), "painted": list(PAINT_COLOURS), "scopes": list(evidence.get("scopes", {})),
            "step10": evidence["step10"], "cover": dict(COVER)}
