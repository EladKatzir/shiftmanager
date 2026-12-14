"""B-FINAL browser round (lane 2): the fixes merged since the last browser round, on the build under test (ec6214b).

Three things in ONE run (``run_e2e.py --lane 2 --only "b_final*"``; opt-in), on a fresh DB copy, the switch ``FF_CALENDAR_ANNOTATIONS`` set explicitly (the run needs it OFF at
the start - the run_e2e preflight writes a legacy day note - turns it ON for its fixtures, measures ON and OFF and puts the starting state back):

* ``FX4`` (FX-B, C32 + fix round 1): Shifts BY PERSON, switch OFF and ON, en-US and he-IL (1440 px fine pointer; 412 px touch in English): the shift NAME of a chip stays visible
  (non-zero width, not clipped to nothing) beside a long assignment note, a short one, a Hebrew one and none, on a shift chip, a shift chip with a trainee badge, the two-cube chip,
  a HOME chip with a long note and a HOME chip with no note.  A long note is cut with an ellipsis and never takes more than half the chip (shift chips).  PREMISE control: the same
  DOM with the pre-FX-4 rules set inline (name ``flex-basis:0%``, note ``flex-shrink:1`` / ``max-inline-size:100%``) shows the name at ~0 px, so the fixtures really are sensitive.
  Screenshots of the row elements (names of test personas only) go to the evidence folder.
* ``FX7`` (FX-B, QA-02b2 D-A): the Owner on a Chores calendar WITHOUT rows: switch ON = the date-header grid above the empty message (7 headers, writer pencils, no rows);
  switch OFF = the empty state only, no grid, no annotation attributes, no ``data-calendar-modes`` (as before the fix).  The writes themselves are ``test_qa02_gaps_l2`` case L2-03.
* ``FX1`` (FX-1, C41 / C34 / C35) smoke: the Shifts / Chores / On-Call / Overview pages of their normal personas (a molecule admin in its own molecule, the area admin in its own
  area, the Owner in its Project) still render their grids with rows AND the page's own data endpoint (GetShiftsData / GetChoresData / GetOnCallData / GetOverviewData) answers
  200 with data; a desk-1 member (``mil1``) switched to desk 2 loads the Overview of desk 2, its data endpoint answers 200 for the ACTIVE desk (and without ``companyId``) and 403 for
  the other desk (C34); the Owner / the molecule admin / the area admin asking for the other desk get 403 as well.  Both switch states (the fixes are always on).

Fixtures are the EVT-02-FX ones (``test_evt02fx_chip_layout.Run.make_fixtures``: Dana's chips d+0..d+6, Avi's two-cube chip, two slot Cell Notes) plus: a longer note on Dana's
d+3 shift chip and on her HOME chip, and a HOME chip with NO note on Avi's d+4.  Every row is removed again (children first) and the table digests must equal their start.

Evidence: ``test_b_final_evidence.json`` (every measurement), ``bfinal_*.png`` row screenshots.  Messages are ASCII only.
"""
import collections
import json
import os
import re
import subprocess

import common
import db
import ui
from b2_kit import GRID_FACTS_JS
from ch_kit import STATE_JS
from evt_details_kit import GRID_JS, now_text, resx
from probe_kit import Section, check, restore_preferred_language
from test_leg01_legacy_day_notes import DESK_JS

import test_evt02fx_chip_layout as fx

TAGS = ("b-final", "fx-4", "fx-7", "fx-1", "chip", "css", "annotations")
DEFAULT = False

LONG_SHIFT_NOTE = "B-FINAL shift note that is far too long to fit beside the name in any column width"
LONG_HOME_NOTE = "B-FINAL HOME note that is far too long to fit beside the name in any column width"
NAME_MIN_CH = 1.0                    # "not clipped to nothing": at least one character wide (1ch of the name's font), or the whole natural text
CONTROL_CLASSES = ("add-trainee-btn", "remove-btn", "cal-ctx-ind", "excel-calendar__badge")   # EVT-02-FX: controls that must never be pushed out of the chip - the name may be squeezed by them
# a chip whose name element is absent by design (the two-cube chip draws two cubes with the names inside): measured, not judged
NO_NAME_ELEMENT = ("two-cube-long-note",)
OWNER = "owner2"
MAIN = "moladmin_oren"
AREAADMIN = "areaadmin"
SWITCHED = "mil1"
DOER = "alhut1_tzafona"              # a Chores participant (own row), not a writer of colleagues' Free Text: the F-CH-CELL-404 persona of the CH-B round
ASIDE = "#calCellNotesAside"

# the measured chips: key -> (row owner, day offset, what it is, has a note, is a HOME chip)
MEASURED = {
    "shift-long-note": ("dana", 3, "MORNING shift chip, 80-char note", True, False),
    "shift-long-note-indicator": ("dana", 2, "MORNING shift chip, long note, slot Cell Note indicator (switch on)", True, False),
    "shift-trainee-long-note": ("dana", 1, "MORNING shift chip, trainee shift badge, long note", True, False),
    "shift-short-note": ("dana", 4, "AFTERNOON shift chip, short note", True, False),
    "shift-no-note": ("dana", 5, "AFTERNOON shift chip, no note", False, False),
    "shift-hebrew-note": ("dana", 6, "MORNING shift chip, Hebrew note", True, False),
    "two-cube-long-note": ("avi", 2, "worker + trainee chip, long note", True, False),
    "home-long-note": ("dana", 0, "HOME chip, 78-char note", True, True),
    "home-no-note": ("avi", 4, "HOME chip, no note", False, True),
}
PREMISE_KEYS = ("shift-long-note", "shift-trainee-long-note")      # the pre-FX-4 layout must show the name at ~0 px here (hard premise on the first)
CONTEXTS = {                      # key -> (culture, viewport, touch)
    "fine-en": ("en-US", {"width": 1440, "height": 900}, False),
    "touch-en": ("en-US", {"width": 412, "height": 915}, True),
    "fine-he": ("he-IL", {"width": 1440, "height": 900}, False),
}

CHIP_JS = r"""(sel) => {
  const chip = document.querySelector(sel);
  if (!chip) return null;
  const r2 = (n) => Math.round(n * 100) / 100;
  const nameEl = chip.querySelector(':scope > .excel-calendar__assignment-name');
  const noteEl = chip.querySelector(':scope > .excel-calendar__assignment-note');
  const box = (e) => { if (!e) return null; const b = e.getBoundingClientRect(), cs = getComputedStyle(e);
    return { w: r2(b.width), l: r2(b.left), r: r2(b.right), cw: e.clientWidth, sw: e.scrollWidth, text: (e.textContent || '').trim().slice(0, 70), display: cs.display, visibility: cs.visibility,
             basis: cs.flexBasis, grow: cs.flexGrow, shrink: cs.flexShrink, maxInline: cs.maxInlineSize, bidi: cs.unicodeBidi, overflowX: cs.overflowX, textOverflow: cs.textOverflow }; };
  const cs = getComputedStyle(chip), b = chip.getBoundingClientRect();
  const ch = nameEl ? (() => { const s = document.createElement('span'); s.style.cssText = 'position:absolute;visibility:hidden;white-space:pre;font:' + getComputedStyle(nameEl).font;
    s.textContent = '0000000000'; document.body.appendChild(s); const w = s.getBoundingClientRect().width / 10; s.remove(); return r2(w); })() : null;
  return { cls: chip.className, chip: { w: r2(b.width), l: r2(b.left), r: r2(b.right), content: r2(chip.clientWidth - parseFloat(cs.paddingLeft) - parseFloat(cs.paddingRight)), gap: parseFloat(cs.columnGap) || 0, display: cs.display,
                                         dir: cs.direction }, name: box(nameEl), note: box(noteEl), ch,
           kids: Array.from(chip.children).map(k => ({ cls: (k.className || '').toString().split(' ').slice(0, 2).join('.'), w: r2(k.getBoundingClientRect().width),
                                                       hidden: !!k.hidden || getComputedStyle(k).display === 'none' })) };
}"""

# the same DOM with the pre-FX-4 rules set inline: name basis 0, note shrink 1 / max 100%  (inline !important beats every author rule)
OLD_LAYOUT_JS = r"""(sel) => {
  const chip = document.querySelector(sel); if (!chip) return null;
  const nm = chip.querySelector(':scope > .excel-calendar__assignment-name'), nt = chip.querySelector(':scope > .excel-calendar__assignment-note');
  if (!nm) return null;
  const keep = [nm.getAttribute('style'), nt ? nt.getAttribute('style') : null];
  nm.style.setProperty('flex-basis', '0%', 'important');
  if (nt) { nt.style.setProperty('flex-shrink', '1', 'important'); nt.style.setProperty('max-inline-size', '100%', 'important'); }
  const out = { name: Math.round(nm.getBoundingClientRect().width * 100) / 100, note: nt ? Math.round(nt.getBoundingClientRect().width * 100) / 100 : null };
  for (const [e, k] of [[nm, keep[0]], [nt, keep[1]]]) { if (!e) continue; if (k === null) e.removeAttribute('style'); else e.setAttribute('style', k); }
  return out;
}"""

SMOKE_JS = r"""() => { const g = document.querySelector('.excel-calendar');
  const m = Array.from(document.scripts).map(s => s.textContent || '').join('\n').match(/const companyId = (\d+);/);      // the Overview page's own active desk (both switch states)
  return { path: location.pathname, grid: !!g, rows: g ? g.querySelectorAll('tbody tr[data-row-id]').length : 0, scope: g ? g.getAttribute('data-annotation-scope') : null,
           desk: m ? Number(m[1]) : null, denied: /\/AccessDenied|\/Auth\/Login/i.test(location.pathname) }; }"""

CHORES_ROWLESS_JS = r"""() => { const g = document.querySelector('.excel-calendar'), empty = document.querySelector('.cal-empty');
  const order = g && empty ? (g.compareDocumentPosition(empty) & Node.DOCUMENT_POSITION_FOLLOWING ? 'grid-before-empty' : 'empty-before-grid') : null;
  return { path: location.pathname, grid: !!g, empty: !!empty, emptyText: empty ? empty.textContent.replace(/\s+/g, ' ').trim().slice(0, 100) : null, order,
           rows: g ? g.querySelectorAll('tbody tr[data-row-id]').length : 0, headerDays: g ? g.querySelectorAll('th.excel-calendar__header-day').length : 0,
           scoped: !!document.querySelector('[data-annotation-scope]'), annotAttr: !!document.querySelector('[data-annotations-enabled]'),
           modes: document.documentElement.getAttribute('data-calendar-modes') }; }"""


EXTRA_EDITOR_JS = r"""() => { const ed = document.querySelector('.cal-ft-editor'); if (!ed) return null;
  return { value: (ed.querySelector('.cal-ft-editor__input') || {}).value,
           notices: Array.from(ed.querySelectorAll('.cal-ft-editor__notice')).map(n => n.textContent.replace(/\s+/g, ' ').trim()) }; }"""
EXTRA_ASIDE_JS = r"""() => { const a = document.getElementById('calCellNotesAside'); if (!a) return null; const c = document.getElementById('calNoteText');
  return { hidden: !!a.hidden, composer: c ? c.value : null, alerts: Array.from(a.querySelectorAll('[role="alert"]')).map(e => e.textContent.replace(/\s+/g, ' ').trim()),
           text: a.innerText.replace(/\s+/g, ' ').trim().slice(0, 700) }; }"""
ROW_IDS_JS = "() => Array.from(document.querySelectorAll('tbody tr[data-row-id^=\"user-\"]')).map(t => t.getAttribute('data-row-id'))"


def path_query(url):
    """``http://host/p?q#h`` -> ``/p?q`` (redacted): the URL behind an error, query kept (dates and ids, no secrets are in these calendar URLs)."""
    rest = url.split("://", 1)[-1]
    rest = rest[rest.find("/"):] if "/" in rest else "/"
    return common.redact(rest.split("#", 1)[0])


class Run(fx.Run):
    """The EVT-02-FX fixtures and contexts, reused; the measurements and cases are this test's own."""

    def __init__(self, ctx):
        super().__init__(ctx)                                  # builds ids, window, label, pages; role B (the build holds the EVT-02-FX fix) - only used for the fixtures here
        self.tag = "bfinal"
        self.label = db.qa_label("bfinal")
        self.problems = {c: [] for c in ("setup", "FX4", "FX4touch", "FX7", "FX1", "EXTRA", "Q")}
        self.extra = {"cellGone": {}, "httpErrors": [], "consoleErrors": []}
        self.probed = set()                         # URLs this test fetched ON PURPOSE (a 403 / 404 from them is the probe, not the page)
        self.cleaning = False
        self.pref_floor = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM UserCalendarModePreferences") or 0
        self.home0 = None
        self.measures = []
        self.premise = []
        self.smoke = []
        self.fx7 = []
        self.shots = []
        self.pref_before = {}

    # ---- fixtures ---------------------------------------------------------------------------------------------------
    def make_fixtures(self):
        super().make_fixtures()                                # 8 chips + 2 slot notes (the switch must be ON)
        i = self.ids
        db.fixture_write("UPDATE ShiftAssignments SET Note = ? WHERE Id = ?", (LONG_SHIFT_NOTE, self.rows["J"]["assignment"]), label=self.label)
        db.fixture_write("UPDATE ShiftAssignments SET Note = ? WHERE Id = ?", (LONG_HOME_NOTE, self.rows["HOME"]["assignment"]), label=self.label)
        home_type = db.scalar("SELECT Id FROM ShiftTypes WHERE Key = 'HOME' AND MoleculeId = ?", (i.mol,))
        if home_type is None:
            raise common.ConfigError(f"molecule {i.mol} has no HOME shift type")
        _, inst = db.fixture_write("INSERT INTO ShiftInstances (CompanyId, Concurrency, IsDetached, Name, ShiftTypeId, StaffingRequired, UpdatedAt, WorkDate) VALUES (?, 0, 0, ?, ?, 1, ?, ?)",
                                   (self.company, f"{self.label}-home0", home_type, now_text(), self.w.d(4)), label=self.label)
        _, asg = db.fixture_write(f"INSERT INTO ShiftAssignments (CompanyId, CreatedAt, IsTraineeShift, Note, ShiftInstanceId, UserId) VALUES (?, ?, 0, NULL, ?, ?) /* {self.label} */",
                                  (self.company, now_text(), inst, self.avi), label=self.label)
        self.home0 = {"instance": inst, "assignment": asg}
        self.evidence["fixtures"]["HOME0"] = dict(self.home0)

    def remove_fixtures(self):
        self.cleaning = True
        if db.count("UserCalendarModePreferences", "Id > ?", (self.pref_floor,)):
            db.fixture_write("DELETE FROM UserCalendarModePreferences WHERE Id > ?", (self.pref_floor,), label=self.label)       # the mode switch of the Free Text probe (a1b)
        if self.home0:
            if db.count("ShiftAssignments", "Id = ?", (self.home0["assignment"],)):
                db.fixture_write("DELETE FROM ShiftAssignments WHERE Id = ?", (self.home0["assignment"],), label=self.label)
            if db.count("ShiftInstances", "Id = ?", (self.home0["instance"],)):
                db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (self.home0["instance"],), label=self.label)
        left = super().remove_fixtures()
        if self.home0:
            left["home0"] = db.count("ShiftAssignments", "Id = ?", (self.home0["assignment"],)) + db.count("ShiftInstances", "Id = ?", (self.home0["instance"],))
        return left

    # ---- FX4: the chips ------------------------------------------------------------------------------------------------
    def chip_selector(self, who, day):
        return ui.cell_selector(self.row_of(who), self.w.d(day)) + " .excel-calendar__assignment"

    def screenshot_rows(self, page, phase):
        for who in ("dana", "avi"):
            row = self.row_of(who)
            try:
                ui.reveal_row(page, row)
                path = os.path.join(common.evid_dir(), f"bfinal_{phase}_{who}.png")
                page.locator(f'tr[data-row-id="{row}"]').first.screenshot(path=path)
                self.shots.append(os.path.basename(path))
            except Exception as ex:  # noqa: BLE001 - a screenshot is evidence, not a verdict
                self.evidence["observations"].append({"screenshotFailed": f"{phase}/{who}: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"})

    def measure_context(self, page, ck, switch):
        """Measure every chip of MEASURED in the By Person view of ``page`` (already loaded) and judge it.  Problems of the 412 px touch context are listed under ``FX4touch``."""
        P = self.problems["FX4touch" if ck.startswith("touch") else "FX4"]
        phase = f"{switch}-{ck}"
        grid = page.evaluate(GRID_JS)
        want_on = switch == "on"
        check(P, grid["grid"] and grid["enabled"] == want_on, f"FX4 {phase}: the grid reports annotations enabled={grid.get('enabled')}, the run expects the switch {switch}")
        for key, (who, day, what, has_note, is_home) in MEASURED.items():
            tag = f"FX4 {phase} {key}"
            sel = self.chip_selector(who, day)
            if ui.reveal_row(page, self.row_of(who)) != "visible":
                P.append(f"{tag}: row {self.row_of(who)} is not visible")
                continue
            m = page.evaluate(CHIP_JS, sel)
            if m is None:
                P.append(f"{tag}: no chip in {self.row_of(who)} {self.w.d(day)} ({what})")
                continue
            nm, nt = m["name"], m["note"]
            row = {"phase": phase, "switch": switch, "ctx": ck, "chip": key, "what": what, "measure": m}
            if key in NO_NAME_ELEMENT:
                row["judged"] = False
                row["why"] = f"no name element by design (children {[k['cls'] for k in m['kids']]})"
                self.measures.append(row)
                continue
            if not check(P, nm is not None, f"{tag}: the chip has no name element (children {[k['cls'] for k in m['kids']]})"):
                self.measures.append(row)
                continue
            natural = nm["sw"]
            ch = m["ch"] or 6.5
            visible = nm["display"] != "none" and nm["visibility"] != "hidden" and nm["text"] != ""
            check(P, visible, f"{tag}: the shift name is not rendered (display {nm['display']}, visibility {nm['visibility']}, text {nm['text']!r})")
            # the room the name could have: the chip's content box minus the CONTROLS that may not be pushed out (hover x / +, context indicator, trainee badge) and the gaps
            kids = [k for k in m["kids"] if not k["hidden"]]
            controls = sum(k["w"] for k in kids if any(c in k["cls"] for c in CONTROL_CLASSES))
            room = m["chip"]["content"] - controls - m["chip"]["gap"] * (len(kids) - 1)
            row["room"] = round(room, 2)
            row["controlBound"] = (not is_home) and nm["w"] >= room - 1.5
            big_enough = nm["w"] >= min(NAME_MIN_CH * ch, natural) - 0.3 and nm["w"] > 0.5
            if not big_enough and row["controlBound"]:
                row["observation"] = (f"the name is {nm['w']} px: the controls of the chip leave {round(room, 1)} px (EVT-02-FX: a hard floor would push them out of the chip) - not judged")
            else:
                check(P, big_enough,
                      f"{tag}: the shift name {nm['text']!r} is {nm['w']} px wide (natural {natural} px, 1ch {ch} px, chip {m['chip']['w']} px, note {nt and nt['w']} px, room beside the controls {round(room, 1)} px): "
                      f"clipped to nothing beside a {'HOME chip' if is_home else 'chip'} (basis {nm['basis']}, grow {nm['grow']}, shrink {nm['shrink']}; chip children {[(k['cls'].split('.')[0][-18:], k['w']) for k in kids]})")
            check(P, nm["l"] >= m["chip"]["l"] - 1.5 and nm["r"] <= m["chip"]["r"] + 1.5, f"{tag}: the name box [{nm['l']}, {nm['r']}] is outside the chip [{m['chip']['l']}, {m['chip']['r']}]")
            if has_note:
                check(P, nt is not None and nt["text"] != "", f"{tag}: the chip lost its assignment note")
            else:
                check(P, nt is None or nt["text"] == "", f"{tag}: a chip with no note carries a note {nt and nt['text']!r}")
            if has_note and nt is not None and "long-note" in key:
                # the note gives way first: it is cut (ellipsis box narrower than its text) and, on a shift chip, never wider than half the chip
                if not is_home:
                    check(P, nt["w"] <= 0.5 * m["chip"]["w"] + 1.5, f"{tag}: the note is {nt['w']} px of a {m['chip']['w']} px chip (cap 50 percent)")
                    row["noteCut"] = nt["sw"] > nt["cw"] + 0.5
                    check(P, nt["sw"] > nt["cw"] + 0.5 or nt["w"] >= nt["sw"] - 0.5, f"{tag}: the note neither fits nor is cut (box {nt['cw']} px, text {nt['sw']} px)")
                if is_home:
                    check(P, nt["w"] < m["chip"]["w"], f"{tag}: the HOME note ({nt['w']} px) fills the whole chip ({m['chip']['w']} px)")
            if key in PREMISE_KEYS or is_home and has_note:
                old = page.evaluate(OLD_LAYOUT_JS, sel)
                row["preFx4Layout"] = old
                self.premise.append({"phase": phase, "chip": key, "preFx4Name": old and old["name"], "currentName": nm["w"]})
            self.measures.append(row)
        self.screenshot_rows(page, phase)

    def run_phase(self, switch, ck):
        culture, viewport, touch = CONTEXTS[ck]
        phase = f"{switch}-{ck}"
        with Section(self.problems["FX4touch" if ck.startswith("touch") else "FX4"], f"FX4/{phase}"):
            key = f"{ck}-{switch}"
            page = self.open_context(key, culture, viewport, touch)
            self.load(page, "user")
            self.measure_context(page, ck, switch)
        c = self.contexts.pop(f"{ck}-{switch}", None)
        if c:
            self.ctx.close_context(c["context"], phase)

    # ---- FX7: row-less Chores ----------------------------------------------------------------------------------------
    def chores_rowless(self, switch):
        P = self.problems["FX7"]
        tag = f"FX7 switch {switch}"
        with Section(P, tag):
            page = self.page(OWNER)
            ui.goto(page, f"/Calendar/Chores?Start={self.w.d(0)}")                # no MoleculeId: the Owner's active desk's molecule (R93) - one without chore participants
            f = page.evaluate(CHORES_ROWLESS_JS)
            self.fx7.append({"switch": switch, **f})
            if not check(P, f["rows"] == 0 and f["empty"], f"{tag}: premise - the Owner's Chores calendar is not row-less / has no empty state: {f}"):
                return
            if switch == "on":
                check(P, f["grid"] and f["headerDays"] == 7, f"{tag}: the row-less Chores calendar draws no 7-day header grid: {f}")
                check(P, f["order"] == "grid-before-empty", f"{tag}: the header grid is not above the empty message: {f['order']}")
                facts = page.evaluate(GRID_FACTS_JS)
                self.fx7[-1]["facts"] = {k: facts and facts.get(k) for k in ("scope", "surface", "pencils", "modes")}
                check(P, facts is not None and facts["pencils"] > 0 and bool(facts["scope"]), f"{tag}: no header Free Text pencils / scope on the row-less Chores grid: {self.fx7[-1]['facts']}")
                check(P, f["modes"] is not None, f"{tag}: html data-calendar-modes is absent with the switch ON")
            else:
                check(P, not f["grid"] and f["headerDays"] == 0, f"{tag}: the row-less Chores page draws a grid with the switch OFF: {f}")
                check(P, not f["scoped"] and not f["annotAttr"] and f["modes"] is None, f"{tag}: annotation attributes are present with the switch OFF: {f}")
            if switch == "off":
                check(P, f["emptyText"] is not None and f["emptyText"] != "", f"{tag}: the empty state has no text")

    # ---- every >= 400 answer and every console error with its URL (Extra checks, b) --------------------------------------
    def hook(self, page, persona):
        super().hook(page, persona)
        page.on("response", lambda resp, p=persona: self._http(p, resp))
        page.on("console", lambda m, p=persona: self._console(p, m))

    def _http(self, persona, resp):
        if resp.status < 400:
            return
        try:
            doc = ui.path_of(resp.frame.url)
        except Exception:  # noqa: BLE001 - a frame that is already gone
            doc = None
        url = path_query(resp.url)
        self.extra["httpErrors"].append({"persona": persona, "switch": "on" if self.switch_on else "off", "status": resp.status, "method": resp.request.method,
                                         "url": url, "document": doc, "resourceType": resp.request.resource_type, "deliberate": self.deliberate_url(url)})

    def _console(self, persona, msg):
        if msg.type != "error":
            return
        loc = msg.location or {}
        url = path_query(loc["url"]) if loc.get("url") else None
        self.extra["consoleErrors"].append({"persona": persona, "switch": "on" if self.switch_on else "off", "text": common.redact(msg.text)[:200], "url": url, "deliberate": self.deliberate_url(url)})

    def deliberate_url(self, url):
        """True for an answer to a request the test sent on purpose (its own probes and the cleanup of its fixtures), not to one a page made by itself."""
        return bool(url) and (self.cleaning or url in self.probed)

    def get(self, page, path):
        self.probed.add(common.redact(path))
        return super().get(page, path)

    def visit_for_errors(self, switch):
        """Extra checks (b): load the four calendars (Shifts By Shift and By Person, Chores, Overview, On-Call) as four personas; the hooks above list every >= 400 answer and console error."""
        i, s = self.ids, self.w.d(0)
        pages = {"shifts-by-shift": f"/Calendar/Shifts?Start={s}&Mode=shift&MoleculeId={i.mol}&JobTypeId={i.jt}", "shifts-by-person": f"/Calendar/Shifts?Start={s}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}",
                 "chores": f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}", "overview": f"/Calendar/Overview?Start={s}", "on-call": f"/Calendar/OnCall?Start={s}&AreaId={i.area}"}
        seen = {}
        for persona in (MAIN, DOER, AREAADMIN, OWNER):
            page = self.page(persona)
            for kind, url in pages.items():
                with Section(self.problems["EXTRA"], f"EXTRA-b/{switch}/{persona}/{kind}"):
                    resp = ui.goto(page, url, expect_ok=False)
                    seen[f"{persona}/{kind}"] = {"status": resp.status if resp else None, "path": ui.path_of(page.url)}
        self.extra.setdefault("visited", {})[switch] = seen
        # real interaction on By Person (the pages the EVT-02-FX round measured): hover chips and cells, open and close the chip details popover
        with Section(self.problems["EXTRA"], f"EXTRA-b/{switch}/by-person-interaction"):
            page = self.page(MAIN)
            ui.goto(page, pages["shifts-by-person"])
            for who, day in (("dana", 2), ("dana", 3), ("dana", 0), ("avi", 2)):
                row = self.row_of(who)
                ui.reveal_row(page, row)
                chip = page.locator(self.chip_selector(who, day)).first
                chip.hover()
                page.wait_for_load_state("networkidle")
            self.click_body(page, self.row_of("dana"), self.w.d(2), 0)          # the chip body: the read-only details popover (switch on)
            page.wait_for_load_state("networkidle")
            page.keyboard.press("Escape")

    # ---- Extra checks (a): F-CH-CELL-404 -------------------------------------------------------------------------------
    def cell_404_checks(self):
        P = self.problems["EXTRA"]
        i, d = self.ids, self.w.d(2)
        own, coll = f"user-{i.subject}", None
        rec = self.extra["cellGone"]
        chores = f"/Calendar/Chores?Start={self.w.d(0)}&MoleculeId={i.mol}"
        en_cannot, en_off, en_cell_gone = resx("FreeText_CannotOpen", "en"), resx("FreeText_SwitchedOff", "en"), resx("CellNotes_ErrUnavailable", "en")   # a 404 on a NEW note: ErrUnavailable (CellGone is the re-read path)
        # (1) the natural case of the CH-B round: a member clicks a COLLEAGUE's Chores cell; the Add note composer opens; what does GET Annotations/Cell answer, and is a note typed there kept?
        with Section(P, "EXTRA-a1/colleague-cell-natural"):
            page = self.page(DOER)
            ui.goto(page, chores)
            rows = page.evaluate(ROW_IDS_JS)
            coll = next((r for r in rows if r != own), None)
            if not check(P, coll is not None and own in rows, f"EXTRA-a1: no own row {own} / colleague row on the Chores page of {DOER}: {rows[:5]}"):
                return
            rec["natural"] = self._colleague_note(page, coll, d, "a1")
        # (1b) the same in Free Text mode (the mode the CH-B round's 404 note came from): the read-only hint, then Add note
        with Section(P, "EXTRA-a1b/colleague-cell-free-text-mode"):
            page = self.page(DOER)
            ui.goto(page, chores)
            page.locator('[data-calendar-mode-option="freeText"]').click()
            page.wait_for_function("() => window.CalendarModes && window.CalendarModes.effective() === 'freeText'")
            try:
                rec["freeTextMode"] = self._colleague_note(page, coll, self.w.d(3), "a1b")
            finally:
                page.locator('[data-calendar-mode-option="regular"]').click()
                page.wait_for_function("() => window.CalendarModes && window.CalendarModes.effective() === 'regular'")
        # (2)-(4): a 404 forced with a route (a row that vanished between render and open, a calendar that turned unavailable between open and save): throw-away contexts, no
        # beforeunload dialog can reach the recorded ones
        for tag, fn in (("a2/free-text-open-404", self._open_404), ("a3/free-text-save-404", self._save_404), ("a4/note-save-404", self._note_save_404)):
            if coll is None:
                P.append(f"EXTRA-{tag}: skipped, no colleague row was found by a1")
                continue
            with Section(P, f"EXTRA-{tag}"):
                c, page = ui.open_persona(self.ctx.browser, DOER)
                self.ctx.track(c)
                try:
                    ui.goto(page, chores)
                    fn(page, own, coll, d, rec, en_cannot, en_off, en_cell_gone)
                finally:
                    self.ctx.close_context(c, tag)

    def _colleague_note(self, page, coll, date, tag):
        """Click a colleague's Chores cell, record every /Api/Calendar answer (GET Annotations/Cell first), type a note in the composer and save it."""
        P = self.problems["EXTRA"]
        seen = []
        handler = lambda resp: seen.append({"method": resp.request.method, "url": path_query(resp.url), "status": resp.status}) if "/Api/Calendar/" in resp.url else None  # noqa: E731
        page.on("response", handler)
        try:
            ui.reveal_row(page, coll)
            ui.click_cell_body(page, coll, date)
            page.wait_for_selector("#calNoteText", timeout=8000)
            page.wait_for_load_state("networkidle")
            st = page.evaluate(STATE_JS)
            cell_reads = [x for x in seen if "/Annotations/Cell?" in x["url"] and x["method"] == "GET"]
            for x in cell_reads:
                if x["status"] >= 400:
                    self.probed.add(x["url"])             # recorded below as the F-CH-CELL-404 evidence, not as a stray page error
            text = f"{self.label} F-CH-CELL-404 {tag} colleague note typed after the Cell read"
            page.locator("#calNoteText").press_sequentially(text)
            with page.expect_response(lambda r: r.request.method == "POST" and r.url.endswith("/Annotations/Note")) as info:
                page.click(ASIDE + " [data-act=save]")
            post = info.value.status
            shown = ui.observe(page, "(t) => Array.from(document.querySelectorAll('#calCellNotesAside li.cal-note .cal-note__text')).some(e => e.textContent === t)", arg=text, ms=8000)
            stored = db.count("CalendarCellNotes", "Text = ?", (text,))
            out = {"colleagueRow": coll, "getCell": cell_reads, "composerOpened": st["composer"], "freeTextEditorOpened": st["editor"] is not None, "postNote": post,
                   "noteShownInPanel": bool(shown), "noteRowsInDb": stored, "toastsOnOpen": st["toasts"]}
            check(P, st["composer"] and st["editor"] is None, f"EXTRA-{tag}: clicking a colleague's cell: composer {st['composer']}, Free Text editor {st['editor']}")
            check(P, post == 201 and shown and stored == 1, f"EXTRA-{tag}: the note typed after the Cell read answered {cell_reads} was not kept: POST Note {post}, shown {bool(shown)}, rows {stored}")
            return out
        finally:
            page.remove_listener("response", handler)
            if page.evaluate("() => !!document.getElementById('calCellNotesAside') && !document.getElementById('calCellNotesAside').hidden"):
                page.keyboard.press("Escape")

    def _open_404(self, page, own, coll, d, rec, en_cannot, en_off, en_cell_gone):
        P = self.problems["EXTRA"]
        page.route(re.compile(r".*/Api/Calendar/Annotations/Cell\?.*"), lambda route: route.fulfill(status=404, content_type="application/json", body="{}"))
        ui.reveal_row(page, own)
        ui.click_cell_body(page, own, d)
        ui.observe(page, "() => !!document.querySelector('.cal-ft-editor, .toast')", ms=4000)
        st = page.evaluate(STATE_JS)
        rec["openGet404"] = {"simulated": "route: GET Annotations/Cell -> 404", "freeTextEditorOpened": st["editor"] is not None, "toasts": st["toasts"], "composer": st["composer"]}
        check(P, st["editor"] is None, "EXTRA-a2: a Free Text editor opened although GET Cell answered 404 (the text would be written on an unread base)")
        check(P, any(en_cannot in t for t in st["toasts"]), f"EXTRA-a2: no 'cannot open' message {en_cannot!r}: toasts {[ascii(t) for t in st['toasts']]}")

    def _save_404(self, page, own, coll, d, rec, en_cannot, en_off, en_cell_gone):
        P = self.problems["EXTRA"]
        ui.reveal_row(page, own)
        ui.click_cell_body(page, own, d)
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
        text = f"{self.label} typed before the calendar went away"
        page.locator(".cal-ft-editor__input").press_sequentially(text)
        page.route(re.compile(r".*/Api/Calendar/Annotations/FreeText$"), lambda route: route.fulfill(status=404, content_type="application/json", body="{}"))
        with page.expect_response(lambda r: r.request.method == "POST" and r.url.endswith("/Annotations/FreeText")) as info:
            page.keyboard.press("Control+Enter")
        status = info.value.status
        ui.observe(page, "() => !!document.querySelector('.cal-ft-editor__notice')", ms=4000)
        e = page.evaluate(EXTRA_EDITOR_JS)
        rec["saveGet404"] = {"simulated": "route: POST Annotations/FreeText -> 404", "post": status, "editorStillOpen": e is not None, "textKept": bool(e) and e["value"] == text, "notices": e and e["notices"]}
        check(P, e is not None and e["value"] == text, f"EXTRA-a3: after a 404 on save the typed text is {e and e['value']!r}, expected it kept in the editor")
        check(P, e is not None and any(en_off in n for n in e["notices"]), f"EXTRA-a3: no 'switched off / no longer available' notice {en_off!r}: {e and e['notices']}")

    def _note_save_404(self, page, own, coll, d, rec, en_cannot, en_off, en_cell_gone):
        P = self.problems["EXTRA"]
        ui.reveal_row(page, coll)
        ui.click_cell_body(page, coll, d)
        page.wait_for_selector("#calNoteText", timeout=8000)
        text = f"{self.label} note typed before the cell went away"
        page.locator("#calNoteText").press_sequentially(text)
        page.route(re.compile(r".*/Api/Calendar/Annotations/Note$"), lambda route: route.fulfill(status=404, content_type="application/json", body="{}"))
        with page.expect_response(lambda r: r.request.method == "POST" and r.url.endswith("/Annotations/Note")) as info:
            page.click(ASIDE + " [data-act=save]")
        status = info.value.status
        ui.observe(page, "(t) => (document.getElementById('calCellNotesAside') || { innerText: '' }).innerText.includes(t)", arg=en_cell_gone[:40], ms=6000)
        a = page.evaluate(EXTRA_ASIDE_JS)
        rec["noteSave404"] = {"simulated": "route: POST Annotations/Note -> 404", "post": status, "composerValue": a and a["composer"], "textKept": bool(a) and a["composer"] == text,
                              "bannerShown": bool(a) and en_cell_gone in a["text"], "alerts": a and a["alerts"]}
        check(P, a is not None and a["composer"] == text, f"EXTRA-a4: after a 404 on the note save the typed text is {a and a['composer']!r}, expected it kept in the composer")
        check(P, a is not None and en_cell_gone in a["text"], f"EXTRA-a4: no 'cell is no longer available, your text is kept' message {en_cell_gone!r} in the panel: {a and a['text'][:200]!r}")

    # ---- FX1: smoke ---------------------------------------------------------------------------------------------------
    def urls(self):
        i, s, e = self.ids, self.w.d(0), self.w.d(13)
        return {"shifts": (f"/Calendar/Shifts?Start={s}&Mode=shift&MoleculeId={i.mol}&JobTypeId={i.jt}", f"/Api/Calendar/GetShiftsData?moleculeId={i.mol}&jobTypeId={i.jt}&startDate={s}&endDate={e}"),
                "chores": (f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}", f"/Api/Calendar/GetChoresData?moleculeId={i.mol}&startDate={s}&endDate={e}"),
                "oncall": (f"/Calendar/OnCall?Start={s}&AreaId={i.area}", f"/Api/Calendar/GetOnCallData?areaId={i.area}&startDate={s}&endDate={e}"),
                "overview": (f"/Calendar/Overview?Start={s}", None)}

    @staticmethod
    def payload_sizes(res):
        j = res.get("json")
        data = (j or {}).get("data") if isinstance(j, dict) else None
        return {k: len(v) for k, v in (data or {}).items() if isinstance(v, list)}

    def overview_data(self, page, desk, omit=False):
        s, e = self.w.d(0), self.w.d(13)
        q = f"startDate={s}&endDate={e}" if omit else f"companyId={desk}&startDate={s}&endDate={e}"
        return self.get(page, f"/Api/Calendar/GetOverviewData?{q}")

    def smoke_persona(self, persona, switch):
        P = self.problems["FX1"]
        i = self.ids
        urls = self.urls()
        page = self.page(persona)
        rec = {"persona": persona, "switch": switch, "calendars": {}}
        for kind, (page_url, data_url) in urls.items():
            tag = f"FX1 {switch} {persona} {kind}"
            with Section(P, tag):
                ui.goto(page, page_url)
                f = page.evaluate(SMOKE_JS)
                one = {"page": f}
                check(P, not f["denied"] and f["grid"] and f["rows"] > 0, f"{tag}: the page does not render its grid with rows: {f}")
                if kind == "overview":
                    active = f["desk"]
                    one["activeDesk"] = active
                    if switch == "on":
                        check(P, f["scope"] == f"overview:{active}", f"{tag}: the grid scope {f['scope']} is not the page's desk {active}")
                    if not check(P, active is not None, f"{tag}: the Overview page names no active desk ({f})"):
                        rec["calendars"][kind] = one
                        continue
                    mine = self.overview_data(page, active)
                    omit = self.overview_data(page, active, omit=True)
                    other_id = i.desk2 if active == i.desk else i.desk
                    other = self.overview_data(page, other_id)
                    one["data"] = {"activeDesk": mine["status"], "omitted": omit["status"], "otherDesk": other["status"], "sizes": self.payload_sizes(mine)}
                    check(P, mine["status"] == 200 and any(self.payload_sizes(mine).values()), f"{tag}: GetOverviewData for the active desk {active} answered {mine['status']} {self.payload_sizes(mine)}")
                    check(P, omit["status"] == 200, f"{tag}: GetOverviewData without companyId answered {omit['status']} (the active desk)")
                    check(P, other["status"] == 403, f"{tag}: GetOverviewData for another desk {other_id} answered {other['status']}, expected 403 (C34)")
                else:
                    res = self.get(page, data_url)
                    one["data"] = {"status": res["status"], "sizes": self.payload_sizes(res)}
                    ok = isinstance(res.get("json"), dict) and res["json"].get("success") is True
                    check(P, res["status"] == 200 and ok and any(self.payload_sizes(res).values()),
                          f"{tag}: the page's data endpoint answered {res['status']} (success {ok}, lists {self.payload_sizes(res)}) although the page renders the calendar - FX-1 C41 regression")
                rec["calendars"][kind] = one
        self.smoke.append(rec)

    def smoke_switched(self, switch):
        """C34 with a real desk switch: a desk-1 member switched to desk 2 reads the Overview of desk 2 and only that."""
        P = self.problems["FX1"]
        i = self.ids
        tag = f"FX1 {switch} {SWITCHED} desk switch"
        rec = {"persona": SWITCHED, "switch": switch, "steps": {}}
        with Section(P, tag):
            page = self.page(SWITCHED)
            url = self.urls()["overview"][0]
            ui.goto(page, url)
            home = page.evaluate(SMOKE_JS)
            rec["steps"]["home"] = {"desk": home["desk"], "rows": home["rows"], "own": self.overview_data(page, i.desk)["status"], "other": self.overview_data(page, i.desk2)["status"]}
            check(P, home["desk"] == i.desk and home["rows"] > 0, f"{tag}: at home the Overview desk is {home['desk']} with {home['rows']} rows")
            check(P, rec["steps"]["home"]["own"] == 200 and rec["steps"]["home"]["other"] == 403, f"{tag}: at home own desk {rec['steps']['home']['own']}, desk 2 {rec['steps']['home']['other']} (expected 200 / 403)")
            try:
                sw = page.evaluate(DESK_JS, [i.desk2, "/My"])
                rec["steps"]["switch"] = sw
                ui.goto(page, url)
                after = page.evaluate(SMOKE_JS)
                mine = self.overview_data(page, i.desk2)
                omit = self.overview_data(page, i.desk2, omit=True)
                old = self.overview_data(page, i.desk)
                rec["steps"]["switched"] = {"desk": after["desk"], "rows": after["rows"], "activeDesk": mine["status"], "omitted": omit["status"], "homeDesk": old["status"], "sizes": self.payload_sizes(mine)}
                check(P, after["desk"] == i.desk2 and after["rows"] > 0 and not after["denied"], f"{tag}: after the switch the Overview desk is {after['desk']} with {after['rows']} rows (denied {after['denied']})")
                check(P, mine["status"] == 200 and any(self.payload_sizes(mine).values()), f"{tag}: the active desk {i.desk2} data answered {mine['status']} {self.payload_sizes(mine)} after the switch")
                check(P, omit["status"] == 200, f"{tag}: the data without companyId answered {omit['status']} after the switch")
                check(P, old["status"] == 403, f"{tag}: the HOME desk {i.desk} data answered {old['status']} while desk {i.desk2} is active (expected 403, C34)")
            finally:
                page.evaluate(DESK_JS, [i.desk, "/My"])                      # back on desk 1 (the member cookie lives in this context only)
        self.smoke.append(rec)

    def smoke_all(self, switch):
        for persona in (MAIN, AREAADMIN, OWNER):
            self.smoke_persona(persona, switch)
        self.smoke_switched(switch)


def sha256_file(path):
    return fx.sha256_file(path)


def run(ctx):
    r = Run(ctx)
    ev = r.evidence
    ev.update({"build": r.build[:7], "testSha256": sha256_file(os.path.abspath(__file__)), "engines": {"chromium": ctx.browser.version},
               "harnessHead": subprocess.run(["git", "-C", common.WORKTREE_DIR, "rev-parse", "HEAD"], capture_output=True, text=True, timeout=60).stdout.strip(), "contexts": list(CONTEXTS)})
    r.initial_switch = r.switch_row()
    r.switch_on = bool(r.initial_switch)
    ev["initialSwitch"] = r.initial_switch
    r.pref_before = {MAIN: db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (r.creator,))}
    ev["preferredLanguageBefore"] = dict(r.pref_before)
    tabs = fx.tables()
    digest_start, digest_end, leftovers = None, None, None
    try:
        digest_start = db.table_digests(tabs)
        with Section(r.problems["setup"], "setup/fixtures"):
            if not r.initial_switch:
                r.set_switch(True)
            r.make_fixtures()
        if len(r.rows) != 8 or r.home0 is None:
            raise AssertionError(f"only {len(r.rows)} of 8 chips and home0={r.home0} were created; setup problems: {r.problems['setup']}")
        # ---- switch ON
        r.run_phase("on", "fine-en")
        r.run_phase("on", "touch-en")
        r.chores_rowless("on")
        r.smoke_all("on")
        r.visit_for_errors("on")
        r.cell_404_checks()
        # ---- switch OFF
        r.set_switch(False)
        r.run_phase("off", "fine-en")
        r.run_phase("off", "touch-en")
        r.chores_rowless("off")
        r.smoke_all("off")
        r.run_phase("off", "fine-he")                       # Hebrew last of the OFF phase: the first Hebrew request stores he-IL as the user's language
        r.set_switch(True)
        r.run_phase("on", "fine-he")
        # the premise: the pre-FX-4 layout really hides the name on the fixtures
        hard = [p for p in r.premise if p["chip"] == "shift-long-note"]
        ev["premise"] = r.premise
        check(r.problems["FX4"], bool(hard) and any(p["preFx4Name"] is not None and p["preFx4Name"] <= 0.5 for p in hard),
              f"FX4 premise: the pre-FX-4 layout never shows the shift-long-note name at ~0 px in any context ({[(p['phase'], p['preFx4Name']) for p in hard]}): the fixtures are not sensitive to the defect")
    finally:
        try:
            if r.initial_switch is not None and r.switch_row() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
        except Exception as ex:  # noqa: BLE001 - recorded: the run must still clean its fixtures
            ev["observations"].append({"switchRestoreFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
            ctx.notes.append(f"the switch was not put back to {r.initial_switch}: {type(ex).__name__}")
        try:
            en_page = r.page(MAIN)
            target = r.pref_before.get(MAIN)
            if target and db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (r.creator,)) != target:
                restore_preferred_language(en_page, r.creator, target)
        except Exception as ex:  # noqa: BLE001 - recorded
            ev["observations"].append({"languageRestoreFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
        leftovers = r.remove_fixtures()
        digest_end = db.table_digests(tabs) if digest_start is not None else None
        ev["cleanup"] = leftovers
        ev["finalSwitch"] = r.switch_row()
        ev["preferredLanguageAfter"] = {MAIN: db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (r.creator,))}
        ev["problemsSoFar"] = {c: list(p) for c, p in r.problems.items()}
        ctx.save("evidence_partial", ev)

    q = r.problems["Q"]
    if digest_start is not None and digest_end is not None:
        diff = db.diff_digests(digest_start, digest_end)
        ev["endDiff"] = diff
        check(q, not diff, f"Q: the database differs from its start after the cleanup: {json.dumps(diff)[:300]}")
    check(q, not any(v for v in (leftovers or {}).values()), f"Q: cleanup left fixtures behind: {leftovers}")
    check(q, r.switch_row() == r.initial_switch, f"Q: the switch is {r.switch_row()}, it was {r.initial_switch} when the run started")
    check(q, ev.get("preferredLanguageAfter") == r.pref_before, f"Q: stored languages {ev.get('preferredLanguageAfter')}, were {r.pref_before}")
    check(q, not r.page_errors, f"Q: uncaught page errors: {r.page_errors[:5]}")
    check(q, not r.dialogs, f"Q: native dialogs opened: {r.dialogs[:5]}")
    ev["measures"] = r.measures
    ev["smoke"] = r.smoke
    ev["fx7"] = r.fx7
    ev["shots"] = r.shots
    ev["extra"] = r.extra
    ev["consoleErrors"] = r.console_errors[:30]
    cases = {c: {"result": "PASS" if not p else "FAIL", "problems": p} for c, p in r.problems.items()}
    ev["cases"] = cases
    problems = [p for ps in r.problems.values() for p in ps]
    ev["problems"] = problems
    ctx.save("evidence", ev)
    summary = ", ".join(f"{c}={v['result']}" for c, v in cases.items())
    assert not problems, f"{len(problems)} problem(s) on build {r.build[:7]} (cases: {summary}):\n  - " + "\n  - ".join(problems[:80])
    return {"build": r.build[:7], "cases": {c: v["result"] for c, v in cases.items()}, "measured": len(r.measures), "screenshots": len(r.shots), "cleanup": leftovers}
