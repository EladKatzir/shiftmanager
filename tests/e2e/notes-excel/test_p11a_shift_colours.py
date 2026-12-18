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
Opt-in (``DEFAULT = False``).  Written by batches A1 (step 1) and A2 (steps 2 to 10); NOT run by their authors (the build policy of both
batches forbade starting a lane), so every selector, every fixture column and every expected value below is UNVERIFIED against a live page.
Known gaps, stated rather than hidden: the Draft-staged chip of step 2 (Draft mode on + one staged assignment) is not driven here; "busy
elsewhere" (step 3) is not driven here; the Team page is opened with its defaults (no desk or job type picked), so its chip check only holds
when the default view happens to show a fixture week; the hover-only colours (grip, outline) are not read.
Step 6 also reads the Manage icon of a Day item against its own button (>= 3:1, light and dark, one black-ink and one white-ink item), and step 7 the
print of a past Month day (a faded container prints un-faded).  A Month cell hides the items past its limit behind "show more": a probe takes the first
item that is DRAWN, so a fixture item hidden there is reported as not found, not silently skipped.
"""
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


def step1_preview(ctx, evidence):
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
        resp = ui.goto(page, PAGE, expect_ok=False)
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
        today = datetime.date.today()
        self.today, self.past, self.future = today, today - datetime.timedelta(days=3), today + datetime.timedelta(days=3)
        self.other_day = today + datetime.timedelta(days=4)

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
        self._assign(self.rows["type"][PAINT_COLOURS[0]], self.future, me)       # an item of the viewer's own (black ink)
        self._assign(self.rows["type"][PAINT_COLOURS[1]], self.other_day, me)    # and one with white ink: the Day Manage icon must show in light AND dark
        # a MORNING item in the visible month for the palette edge (step 8)
        self._assign(i.st_morning, self.future, i.subject2)

    def remove(self):
        for asg in self.rows["assignment"]:
            db.fixture_write("DELETE FROM ShiftAssignments WHERE Id = ?", (asg,), label=LABEL)
        for inst in self.rows["instance"]:
            db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (inst,), label=LABEL)
        for sid in self.rows["type"].values():
            db.fixture_write("DELETE FROM ShiftTypes WHERE Id = ?", (sid,), label=LABEL)

    def leftovers(self):
        return db.count("ShiftTypes", "NameEn LIKE ?", (LABEL + "-%",)) + db.count("ShiftInstances", "Name = ?", (LABEL + "-inst",))


def open_view(ctx, lang, theme, persona=CALENDAR_PERSONA):
    """A new context (the language cookie, ``prefers-color-scheme``) with the persona logged in; the theme attribute is set per page."""
    context, page = ctx.login(persona, color_scheme="dark" if theme == "auto-dark" else "light")
    context.add_cookies([{"name": ".AspNetCore.Culture", "value": CULTURE[lang], "url": ui.base()}])
    return context, page


def set_theme(page, theme):
    page.evaluate("""(t) => { const h = document.documentElement;
        if (t === 'auto-dark') { h.removeAttribute('data-theme'); localStorage.removeItem('theme'); }
        else h.setAttribute('data-theme', t); }""", theme)


def paint(page, specs):
    return page.evaluate(PAINT_JS, [specs, OWN_SURFACE])


def with_theme_values(result):
    """Copy the page-level theme colours into every item (``paint`` returns them once) and return the items."""
    for item in result["items"]:
        item["_surface"], item["_text"], item["_info_soft"] = result["surface"], result["text"], result["infoSoft"]
    return result["items"]


def check_paint(problems, where, got, fill_hex, golden, *, state):
    """``state``: ``solid`` or ``pale``.  Asserts the fill (or its 30% mix over the theme surface), the ink, the effective opacity and the contrast."""
    if not got.get("found"):
        problems.append(f"{where}: not found")
        return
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
                                    if not near(it["bg"], (ib["r"], ib["g"], ib["b"]), 2.5):
                                        problems.append(f"{tag}: the trainee cube background {it['bg']} is not info-soft (it must be unchanged)")
                                    continue
                                check_paint(problems, f"{tag} {it['label']}", it, hx, golden,
                                            state="solid" if it["label"] == "name cell" else state)
                            found = {it["label"] for it in items if it["found"]}
                            if label == "today" and mode == "shift" and "worker cube" not in found:
                                problems.append(f"{tag}: the chip with a trainee shows no coloured worker cube (step 4)")
            finally:
                ctx.close_context(context, "grid")


def step5_my_desk_and_team(ctx, ids, fx, problems):
    context, page = open_view(ctx, "en", "light")
    try:
        for path in ("/Calendar/Overview", "/Calendar/Team"):
            ui.goto(page, path, expect_ok=False)
            legend = page.evaluate("""() => Array.from(document.querySelectorAll('.shift-type-legend__item')).map((e) => ({
                name: e.textContent.trim(), swatch: getComputedStyle(e.querySelector('.shift-type-legend__swatch')).borderTopColor}))""")
            names = {x["name"] for x in legend}
            for hx in PAINT_COLOURS:
                want = f"{LABEL}-{hx[1:]}"
                if not any(want in n for n in names):
                    problems.append(f"{path}: the colour key lacks {want} (shows {sorted(names)[:6]})")
            if not page.evaluate(CLASS_JS, ".chip-type-colored"):
                problems.append(f"{path}: no .chip-type-colored chip on the page (the week shown may not hold the fixtures)")
    finally:
        ctx.close_context(context, "my-desk-team")


def step6_month_week_day(ctx, ids, fx, golden, problems):
    hx = PAINT_COLOURS[0]
    for lang in ("en", "he"):
        context, page = open_view(ctx, lang, "light")
        try:
            for name in ("Month", "Week", "Day"):
                day = fx.future
                ui.goto(page, f"/Calendar/{name}?year={day.year}&month={day.month}" + ("" if name == "Month" else f"&day={day.day}"), expect_ok=False)
                item_cls = "day-item" if name == "Day" else "calendar-item"
                own = with_theme_values(paint(page, [{"label": "own item", "sel": f".{item_cls}.shift-type-colored.personal{type_fill(hx)}"}]))[0]
                if own["found"]:
                    check_paint(problems, f"{lang}/{name} own item", own, hx, golden, state="solid")
                    if own["borderStartWidth"] != "3px":
                        problems.append(f"{lang}/{name} own item: the primary border is {own['borderStartWidth']}, expected 3px")
                else:
                    problems.append(f"{lang}/{name}: no own coloured item on {day} (the persona's fixture)")
                other = with_theme_values(paint(page, [{"label": "other item", "sel": f".{item_cls}.shift-type-colored.other{type_fill(hx)}"}]))[0]
                if other["found"]:
                    check_paint(problems, f"{lang}/{name} other item", other, hx, golden, state="pale")
            # a past day of Month and the past column of Week hold a coloured item of the past fixture
            for name, sel in (("Month", f".calendar-cell.past-date .calendar-item.shift-type-colored{type_fill(hx)}"),
                              ("Week", f".week-column.past-date .calendar-item.shift-type-colored{type_fill(hx)}")):
                d = fx.past
                ui.goto(page, f"/Calendar/{name}?year={d.year}&month={d.month}" + ("" if name == "Month" else f"&day={d.day}"), expect_ok=False)
                it = with_theme_values(paint(page, [{"label": "past item", "sel": sel}]))[0]
                if not it["found"]:
                    problems.append(f"{lang}/{name}: no coloured item on the past day {d}")
                    continue
                check_paint(problems, f"{lang}/{name} past item", it, hx, golden, state="pale")
                dim = page.evaluate("(sel) => { " + EFFECTIVE_OPACITY_JS + """const el = document.querySelector(sel); const box = el.closest('.calendar-cell, .week-column');
                    const date = box && box.querySelector('.cell-date, .day-date'); return date ? effOpacity(date) : null; }""", sel)
                if dim is not None and dim >= 0.99:
                    problems.append(f"{lang}/{name}: the day number of a day with a coloured item is not dimmed any more (effective opacity {dim:.2f})")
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
            for hx, day in ((PAINT_COLOURS[0], fx.future), (PAINT_COLOURS[1], fx.other_day)):
                ui.goto(page, f"/Calendar/Day?year={day.year}&month={day.month}&day={day.day}", expect_ok=False)
                set_theme(page, theme)
                got = page.evaluate(MANAGE_ICON_JS, f".day-item.shift-type-colored.personal{type_fill(hx)} .item-actions .manage-icon")
                tag = f"Day/{theme}/{hx} Manage icon"
                if not got["found"]:
                    problems.append(f"{tag}: not found ({got['matches']} match(es), none drawn: the persona needs the admin view of the Day page)")
                elif not got["inButton"]:
                    problems.append(f"{tag}: it is not inside a .btn any more (the test assumes the button is the surface)")
                elif got["contrast"] < 3 or got["strokeContrast"] < 3:
                    problems.append(f"{tag}: the icon colour {got['color']} (stroke {got['stroke']}) on the button {got['surface']} has contrast "
                                    f"{min(got['contrast'], got['strokeContrast']):.2f} (< 3:1): the item ink must not reach it")
        finally:
            ctx.close_context(context, "day-manage-icon")


def step7_print(ctx, ids, fx, problems):
    hx = PAINT_COLOURS[0]
    want = "rgb(%d, %d, %d)" % rgb_tuple(hx)
    for lang in ("en", "he"):
        context, page = open_view(ctx, lang, "light")
        try:
            sid = fx.rows["type"][hx]
            ui.goto(page, ids.shifts(common.week_start(fx.future).isoformat(), mode="shift"))
            ui.reveal_row(page, f"shift-{sid}")
            page.emulate_media(media="print")
            cell = ui.cell_selector(f"shift-{sid}", fx.future.isoformat())
            chip = page.evaluate("""(sel) => { const e = document.querySelector(sel); if (!e) return null; const cs = getComputedStyle(e);
                return {bg: cs.backgroundColor, color: cs.color, edge: cs.borderInlineStartColor, width: cs.borderInlineStartWidth}; }""",
                                 f"{cell} .excel-calendar__assignment.chip-type-colored{type_fill(hx)}")
            if chip is None:
                problems.append(f"print/{lang}: no coloured chip on Shifts")
            elif chip["bg"] != "rgb(255, 255, 255)" or chip["color"] != "rgb(0, 0, 0)" or chip["edge"] != want:
                problems.append(f"print/{lang} Shifts chip: {chip!r}, expected white / black / edge {want}")
            d = fx.future
            ui.goto(page, f"/Calendar/Month?year={d.year}&month={d.month}", expect_ok=False)
            page.emulate_media(media="print")
            item = page.evaluate("""(sel) => { const e = Array.from(document.querySelectorAll(sel)).find((n) => n.getBoundingClientRect().width > 0); if (!e) return null; const cs = getComputedStyle(e);
                return {bg: cs.backgroundColor, color: cs.color, edge: cs.borderInlineStartColor, right: cs.borderRightColor, rightWidth: cs.borderRightWidth,
                        dir: getComputedStyle(document.documentElement).direction}; }""", f".calendar-item.shift-type-colored{type_fill(hx)}")
            if item is None:
                problems.append(f"print/{lang}: no coloured item on Month")
            else:
                if item["bg"] != "rgb(255, 255, 255)" or item["color"] != "rgb(0, 0, 0)" or item["edge"] != want:
                    problems.append(f"print/{lang} Month item: {item!r}, expected white / black / edge {want}")
                if lang == "he" and (item["dir"] != "rtl" or item["right"] != want or item["rightWidth"] != "4px"):
                    problems.append(f"print/he Month item: the edge must be on the right in Hebrew (dir {item['dir']}, right {item['right']} {item['rightWidth']})")
            # a past day (faded as a whole by site.css) prints un-faded when it holds a coloured item: the item is black on white at full strength
            d = fx.past
            ui.goto(page, f"/Calendar/Month?year={d.year}&month={d.month}", expect_ok=False)
            page.emulate_media(media="print")
            past = page.evaluate("(sel) => { " + EFFECTIVE_OPACITY_JS + """const e = Array.from(document.querySelectorAll(sel)).find((n) => n.getBoundingClientRect().width > 0);
                return e ? {opacity: effOpacity(e), color: getComputedStyle(e).color} : null; }""", f".calendar-cell.past-date .calendar-item.shift-type-colored{type_fill(hx)}")
            if past is None:
                problems.append(f"print/{lang}: no coloured item on the past day {d} of Month")
            elif abs(past["opacity"] - 1) > 0.001 or past["color"] != "rgb(0, 0, 0)":
                problems.append(f"print/{lang} past Month item: effective opacity {past['opacity']:.3f}, colour {past['color']} (expected 1 and rgb(0, 0, 0): the container fade is undone in print)")
            page.emulate_media(media="screen")
        finally:
            ctx.close_context(context, "print")


def step8_palette(ctx, ids, fx, problems):
    context, page = ctx.login("areaadmin")
    try:
        ui.goto(page, f"/Admin/Organization/AreaPalette?areaId={ids.area}", expect_ok=False)
        for slot, value in PALETTE.items():
            page.fill(f'input[type=color][name="{slot}"]', value)
        fx.palette_set = True
        page.locator("#palette-form button[type=submit]").first.click()
        page.wait_for_load_state("networkidle")
    except Exception as ex:  # noqa: BLE001 - recorded: the palette step cannot continue
        problems.append(f"palette: could not save the area palette: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        return
    finally:
        ctx.close_context(context, "palette-admin")

    for theme in ("dark", "auto-dark"):
        view, page = open_view(ctx, "en", theme)
        try:
            d = fx.future
            ui.goto(page, f"/Calendar/Month?year={d.year}&month={d.month}", expect_ok=False)
            set_theme(page, theme)
            got = page.evaluate("""(morning) => {
                const root = getComputedStyle(document.documentElement);
                const probe = (css) => { const d = document.createElement('span'); d.style.cssText = css; document.body.appendChild(d); const c = getComputedStyle(d).color; d.remove(); return c; };
                const badge = document.createElement('span'); badge.className = 'busy-badge--home'; document.body.appendChild(badge);
                const badgeColor = getComputedStyle(badge).color; badge.remove();
                const item = document.querySelector('.calendar-item.shift-morning');
                return {morning: root.getPropertyValue('--shift-morning').trim(), homeText: probe('color: var(--shift-home-text)'), badgeColor: badgeColor,
                        paletteMorning: probe('color: ' + morning),
                        edge: item ? getComputedStyle(item).borderInlineStartColor : null, edgeWidth: item ? getComputedStyle(item).borderInlineStartWidth : null};
            }""", PALETTE["ShiftMorning"])
            if got["morning"].lower() != PALETTE["ShiftMorning"].lower():
                problems.append(f"palette/{theme}: --shift-morning is {got['morning']!r}, expected {PALETTE['ShiftMorning']} (the palette must reach the dark theme)")
            if got["badgeColor"] != got["homeText"]:
                problems.append(f"palette/{theme}: .busy-badge--home is {got['badgeColor']}, expected the dark -text token {got['homeText']}")
            if got["edge"] is None:
                problems.append(f"palette/{theme}: no .calendar-item.shift-morning on Month {d:%Y-%m} (the MORNING fixture)")
            elif got["edge"] != got["paletteMorning"] or got["edgeWidth"] != "4px":
                problems.append(f"palette/{theme}: the MORNING item edge is {got['edge']} {got['edgeWidth']}, expected {got['paletteMorning']} 4px")
        finally:
            ctx.close_context(view, "palette")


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


def run(ctx):
    evidence = {}
    problems = step1_preview(ctx, evidence)
    with open(FIXTURE, encoding="utf-8") as f:
        golden = {g["hex"].upper(): g for g in json.load(f)["golden"]}
    ids = scn.Ids()
    fx = Fixtures(ids)
    try:
        fx.create()
        # steps 2 and 4 (grid, trainee pair) and 3 (past day) with the annotation switch ON, then OFF
        for on in (True, False):
            set_switch.set_flag(ctx.browser, "FF_CALENDAR_ANNOTATIONS", on)
            step2_to_4_grid(ctx, ids, fx, golden, problems, annotations=on)
        set_switch.set_flag(ctx.browser, "FF_CALENDAR_ANNOTATIONS", True)
        step5_my_desk_and_team(ctx, ids, fx, problems)
        step6_month_week_day(ctx, ids, fx, golden, problems)
        step6b_day_manage_icon(ctx, fx, problems)
        step7_print(ctx, ids, fx, problems)
        step8_palette(ctx, ids, fx, problems)
        step9_theme_colour(ctx, ids, fx, problems)
    finally:
        try:
            if fx.palette_set:
                reset_palette(ctx, ids, problems)
        except Exception as ex:  # noqa: BLE001 - recorded
            problems.append(f"cleanup: the area palette was not reset: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        try:
            fx.remove()
        except Exception as ex:  # noqa: BLE001 - recorded
            problems.append(f"cleanup: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        left = fx.leftovers()
        if left:
            problems.append(f"cleanup: {left} {LABEL} row(s) are still in the database")
    evidence["problems"] = problems
    evidence["step10"] = ["re-run test_p0_01_appearance.py", "re-run test_p0_01b_appearance.py", "re-run test_p0_01b_color_sinks.py",
                          "if CUSTOM_TACTICAL_MORNING already has a RowColor in the snapshot (UNVERIFIED), its chips now carry chip-type-colored: expected"]
    ctx.save("evidence", evidence)
    assert not problems, f"{len(problems)} problem(s):\n  - " + "\n  - ".join(problems[:60])
    return {"actor": evidence.get("actor"), "colours": len(COLOURS), "painted": list(PAINT_COLOURS), "scopes": list(evidence.get("scopes", {})),
            "step10": evidence["step10"]}
