"""QA-02b lane 2 - the gap cases of the acceptance matrix for Chores, Overview, On-Call, Team and Hebrew (manifest "Gap cases for QA-02b / Lane 2").
Feature switch ``FF_CALENDAR_ANNOTATIONS``; the cases run with it ON, the legacy fixtures (C notes) are seeded in a short OFF phase first and the switch is put back to
its starting state at the end (a fresh lane starts it ON from the release seed: ``set_switch.py off`` BEFORE the run_e2e preflight, which writes a legacy day note).

Cases (a subset is a development run, never a verdict: ``--arg cases=L2-01,L2-03``):

* ``L2-01`` Cross-calendar independence (AC1, AC8, NT-26): a Free Text in the A header, the Overview header, a Chores person cell - same Monday, en and he - shows
  only where it was written; one stored row per key, under three different scopes.
* ``L2-02`` Chores / Overview write nothing but Free Text (AC12): typing a name / "vacation" / "day at beach" in Free Text mode and clicking empty cells in Regular
  mode changes no time-off, assignment, instance, chore, on-duty, day-note or legacy-note row; the only writes are ``POST Annotations/FreeText``.
* ``L2-03`` Row-less and empty headers (NT-13): the Owner on Chores / Overview / On-Call (and a row-less Shifts calendar) writes a header text; stored under the grid's
  own ``data-annotation-scope``.
* ``L2-04`` Notify on a person-day (AC19): preview, Cancel sends nothing, Confirm sends exactly one in-app notification + one mail, a header anchor offers no Notify.
* ``L2-05`` Overview employee header and a switched desk (NT-65, NT-28, NT-32, NT-36): an employee writes his desk's header; a foreign desk cannot; a switched member
  sees the active desk only (scope, realtime group, live update).
* ``L2-06`` Draft Mode on Chores and On-Call (NT-59, NT-45, NT-29, RT-06): Discard leaves nothing; a clash dialog (Keep live / Use my draft / Cancel); a live write that
  lands between the preview and the commit answers 409 ANNOTATION_CLASHES and the dialog comes back.
* ``L2-07`` In-place refresh under he-IL / 412 px touch / keyboard-only (AC24, NT-12) on Chores, Overview and On-Call: a dirty Free Text editor survives a peer event.
* ``L2-08`` Regression pack (RT-03, RT-04, RT-05, RT-10): Chores create / undo / restore + typed chore, on-call assign / delete / officer-rank error, Quick Entry
  vacation / after / day-at, Requests, Shifts print, Capacity Mode, Justice drawer.
* ``L2-09`` Hebrew English-fallback tour (G-11): the annotation UI in he-IL shows no English fallback string (en resx value of the annotation key families and the
  ``L.X || 'English'`` literals of ``calendar-*.js``), no raw key, no ``[Missing``.
* ``L2-10`` axe on the dialogs (NT-38): clash, notify, legacy details, chip details (oren en / he, an employee) against ``baseline/axe_e02fd55.json``.

Fixtures: peer duties / chores, annotations, drafts, a legacy C note; every one is removed by id floor (children first) and the digest of the touched tables must equal
its start value.  Needs the mail sink (``run_isolated.ps1 -Lane N -Build <sha> -Mail``).  Messages hold ASCII only (the console is not UTF-8).

Run: ``run_e2e.py --lane N --only "test_qa02_gaps_l2*" [--arg cases=...]``.
"""
import contextlib
import hashlib
import json
import os
import re
import time
import traceback

import axe_views
import baselines
import common
import db
import mail_sink
import scn
import test_b3_oncall_touch as b3
import test_ch_chores as chc
import ui
from b2_kit import (CELL_JS, EDITOR_JS, GRID_FACTS_JS, POP_JS, POP_LOADED_JS, B2Base, err_text)
from ch_kit import (ANY_OPEN_JS, CHIP_JS, DOC_JS, GUARD_DEFERRED_JS, MOLECULE_JS, NONE_OPEN_JS, WATCH_JS, PlaywrightTimeout)
from probe_kit import check
from test_leg01_legacy_day_notes import DESK_JS
from ui04_kit import API, ASIDE, REPO, identity, resx
from ui04_kit import Section as _Ui04Section

TAGS = ("qa-02b2", "lane-2", "gap-cases", "chores", "overview", "on-call", "team", "hebrew", "annotations")
DEFAULT = False

L2_CASES = ("L2-01", "L2-02", "L2-03", "L2-04", "L2-05", "L2-06", "L2-07", "L2-08", "L2-09", "L2-10")
MAIN, PEER_OV, READER, AREAADMIN, DOER = "moladmin_oren", "kabar_tzafona", "emp_tz_alhut", "areaadmin", "alhut1_tzafona"
ASSIGNER, OWNER, SWITCHED, OTHER_DESK, HIR = "assigner_oren", "owner2", "mil1", "emp_hit_alhut", "kabar_hir"
ROW = b3.ROW                                          # dutytype-0 (Hakam)
PHONE = b3.PHONE
L2_TABLES = list(dict.fromkeys(b3.B3_TABLES + ["CalendarTextEntries", "TimeOffRequests", "ShiftAssignments", "ShiftInstances", "CalendarDayNotes"]))
CELL_READ_JS = b3.CELL_READ_JS
CELL_TEXT_JS = b3.CELL_TEXT_JS
HDR_TEXT_JS = b3.HDR_TEXT_JS
CELL_CHIP_JS = b3.CELL_CHIP_JS
DLG_JS = b3.DLG_JS
TEXTS_JS = "() => Array.from(document.querySelectorAll('.cal-annot__text')).map(e => e.textContent)"
EDITOR_UP_JS = "() => !!document.querySelector('.cal-ft-editor .cal-ft-editor__input')"
CLASH_JS = r"""() => { const d = document.querySelector('.cal-clash'); if (!d) return null;
  return { title: d.innerText.replace(/\s+/g, ' ').slice(0, 160), confirmDisabled: !!(d.querySelector('.cal-clash__confirm') || {}).disabled,
           items: Array.from(d.querySelectorAll('.cal-clash__item')).map(it => ({ text: it.innerText.replace(/\s+/g, ' '),
             radios: Array.from(it.querySelectorAll('input.cal-clash__radio')).map(r => r.value) })) }; }"""
STRINGS_JS = r"""() => {
  const roots = Array.from(document.querySelectorAll(['.cal-annot', '.cal-ft-editor', '#calCellNotesAside', '#calNotesPageRoot', '.cal-clash', '#js-feedback-confirm',
    '.assignment-details', '.bottom-sheet--open', '.toast', '[data-calendar-mode-option]', '.cal-from-overview', '.cal-access-sheet__btn', '.cal-notes-marker',
    '.cal-annot__draft', '#calendarModeSwitch', '.cal-mode'].join(',')));
  const out = new Set();
  const add = s => { s = (s || '').replace(/\s+/g, ' ').trim(); if (s) out.add(s); };
  const visit = r => {
    ['aria-label', 'title', 'placeholder', 'aria-description', 'data-annot-label'].forEach(a => add(r.getAttribute(a)));
    r.querySelectorAll('[aria-label],[title],[placeholder]').forEach(e => ['aria-label', 'title', 'placeholder'].forEach(a => add(e.getAttribute(a))));
    const w = document.createTreeWalker(r, NodeFilter.SHOW_TEXT); let n;
    while ((n = w.nextNode())) { if (n.parentElement && !/^(SCRIPT|STYLE)$/.test(n.parentElement.tagName)) add(n.nodeValue); }
  };
  roots.forEach(visit);
  return Array.from(out);
}"""
SHEET_SETTLED_JS = B2Base.SHEET_SETTLED_JS
AXE_FULL_JS = r"""async () => { const r = await window.axe.run(document);
  return r.violations.map(v => ({ id: v.id, impact: v.impact, nodes: v.nodes.map(n => n.target.join(' >> ')),
    detail: v.nodes.slice(0, 2).map(n => ({ html: n.html.slice(0, 200), data: (n.any[0] || n.none[0] || {}).data, msg: (n.any[0] || n.none[0] || {}).message })) })); }"""
NOTIFY_BTN_JS = "() => !!document.querySelector('#calCellNotesAside [data-act=\"notify\"]')"
PANEL_TEXT_JS = "() => (document.getElementById('calCellNotesAside') || { innerText: '' }).innerText.slice(0, 300)"
RAW_KEY = re.compile(r"^[A-Z][A-Za-z0-9]+(_[A-Za-z0-9]+)+$")
FAMILIES = re.compile(r"^(Annotation|ANNOTATION|CellNotes|CalendarNotify|CalAccess|FreeText|DraftClash|DraftCommit|CalendarMode|LegacyNote|LegacyWrite|AssignmentDetails|AssignmentManage|"
                      r"QuickEntry|CommandPalette|KeyboardShortcuts|CloseDialog)(_|$)")
# B3 recorded two moderate nodes (touch view), "#bottom-sheet-title" (heading-order) and "#calAccessChipHint" (region), and this list exempted them.
# FX-6 fixed both in the scripts (h2 with the switch on; the hint inside <main>), so nothing is exempt any more: a regression of either node is a finding.
# (The owed browser re-run of this gap is what proves the fix; until it is green a red here means exactly that.)
KNOWN_AXE = ()


def norm(s):
    return re.sub(r"\s+", " ", s or "").strip()


def a(x):
    return ascii(x)


class Section(_Ui04Section):
    """``ui04_kit.Section`` whose problem line also says WHERE a stopped section stopped (the last frame of this module or of the kits it calls): a timeout
    is otherwise a bare ``wait_for_function`` message."""

    def __exit__(self, et, ev, tb):
        r = super().__exit__(et, ev, tb)
        if r and et is not None and self.problems and "section stopped by" in self.problems[-1]:
            keep = ("test_qa02_", "ch_kit", "b2_kit", "ui04_kit", "ui.py", "probe_kit")
            frames = [f for f in traceback.extract_tb(tb) if os.path.basename(f.filename).startswith(keep)]
            if frames:
                self.problems[-1] += " [" + " < ".join(f"{os.path.basename(f.filename)}:{f.lineno} {f.name}" for f in reversed(frames[-3:])) + "]"
        return r


class Run(b3.Run):
    # Overview / Team pieces of the B2 kit (they only use members that exist on every Base).
    overview_url = B2Base.overview_url
    team_url = B2Base.team_url
    attach_net = B2Base.attach_net
    open_overview = B2Base.open_overview
    open_team = B2Base.open_team
    cell = B2Base.cell
    wait_cell = B2Base.wait_cell
    seed_legacy = B2Base.seed_legacy
    peer_edit = B2Base.peer_edit
    free_text = B2Base.free_text

    def __init__(self, ctx):
        super().__init__(ctx)
        self.problems = {c: [] for c in ("setup",) + L2_CASES}
        self.seed = {}
        self.peer_n = 0
        self.fl2 = {t: db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {t}") or 0
                    for t in ("CalendarTextEntries", "TimeOffRequests", "ShiftAssignments", "ShiftInstances", "Chores", "OnDuties", "CalendarFreeTexts")}
        self.reads = {}
        self.l2 = {}
        self.axe_res = {}
        self.strings = {}
        self.he_keys = set()
        self.note_ids_l210 = []
        self.clash_ctl = None
        self.dana = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (self.ids.subject,))

    # ------------------------------------------------------------------------------------------------------------ pages
    def shifts_path(self, jt=None, mode="user", mol=None, start=None):
        return f"/Calendar/Shifts?Start={start or self.w.d(0)}&Mode={mode}&MoleculeId={mol or self.ids.mol}&JobTypeId={jt or self.ids.jt}&Tab=0"

    def open_shifts(self, persona, key, jt=None, mode="user", mol=None, culture=None, regular=True, **ctx_kw):
        page = self.page(persona, key, culture=culture, **ctx_kw)
        self.pace(persona, 8)
        ui.goto(page, self.shifts_path(jt, mode, mol))
        net = self.attach_net(page)
        if regular and self.switch_on:
            self.ensure_regular(page)
        return page, net

    def hek(self, key):
        self.he_keys.add(key)
        return key

    def end_he(self):
        """Hebrew contexts closed, the stored languages restored (an open he-IL page keeps re-learning the language: HE01 of the B3 round)."""
        for (persona, key) in list(self.pages):
            if key in self.he_keys:
                self.drop(persona, key)
        self.he_keys.clear()
        self.restore_languages()

    def hdr_open(self, page, date):
        th = f'th.excel-calendar__header-day[data-date="{date}"]'
        page.hover(th)
        page.locator(th + " .cal-annot__edit").click()
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)

    def hdr_write(self, page, date, text):
        self.hdr_open(page, date)
        return self.ft_save(page, text)

    def ftrows(self, text):
        return db.q("SELECT ScopeKey, AnchorKind, Date, TargetId, Version, Text FROM CalendarFreeTexts WHERE Text = ?", (text,))

    def facts(self, page):
        return page.evaluate(GRID_FACTS_JS)

    def texts(self, page):
        return page.evaluate(TEXTS_JS)

    def open_editor(self, page, row, date, first="click"):
        """The Free Text editor of a cell the way the surface opens it: a click (Chores), a double click (Overview) or F2 on the focused cell; tries the others."""
        ui.reveal_row(page, row)
        order = ["click", "dbl", "key"] if first == "click" else (["dbl", "click", "key"] if first == "dbl" else ["key", "click", "dbl"])
        for how in order:
            if how == "key":
                sel = ui.cell_selector(row, date)
                page.locator(sel).first.scroll_into_view_if_needed()
                page.focus(sel)
                page.keyboard.press("F2")
            else:
                ui.click_cell_body(page, row, date, dbl=(how == "dbl"))
            if ui.observe(page, EDITOR_UP_JS, ms=1800):
                return how
            self.close_all(page)
        raise AssertionError(f"no Free Text editor opened on {row} {date} by click, double click or F2")

    def select_mode(self, page, mode):
        """The mode option of a page that was just loaded without the realtime wait can be clicked before its handler is bound: the click is repeated once
        when the mode did not change within 3 s (a click that does nothing is not a state the cases are about)."""
        loc = page.locator(f'[data-calendar-mode-option="{mode}"]')
        loc.click()
        if not ui.observe(page, "(m) => !!window.CalendarModes && window.CalendarModes.effective() === m", arg=mode, ms=3000):
            loc.click()
        super().select_mode(page, mode)

    def typed_save(self, page, text):
        """Type into the open editor and save with Ctrl+Enter; -> the status of the Free Text POST."""
        return self.ft_save(page, text)

    def writes_since(self, net, mark):
        """The data writes since ``mark``: the mode preference (``POST Annotations/Mode``) stores a UI choice, not calendar data, and is left out."""
        return [r for r in net.reqs[mark:] if r[0] == "write" and "Annotations/Mode" not in r[2]]

    def tcounts(self, tables):
        return {t: db.count(t) for t in tables}

    def note_by_api(self, persona, scope, kind, date, target, text):
        return self.new_note(persona, scope, kind, date, target, text)

    # ------------------------------------------------------------------------------------------------------------ L2-01
    def case_l201(self):
        P = self.problems["L2-01"]
        rec = self.ev["cases"].setdefault("L2-01", {})
        d = self.w.d(1)                                   # the Monday of the clean window (it starts on a Sunday)
        t_a, t_ov, t_ch = self.tag("L201 A header"), self.tag("L201 desk meeting"), self.tag("L201 meeting until 16")
        scope_a, scope_ov, scope_ch = f"shifts:{self.ids.mol}:{self.ids.jt}", f"overview:{self.ids.desk}", f"chores:{self.ids.mol}"
        with Section(P, "L2-01/write"):
            page, _ = self.open_shifts(MAIN, "w1")
            self.close_all(page)
            check(P, self.hdr_write(page, d, t_a) == 200, "L2-01: the A header text was not saved (200)")
            page, _ = self.open_overview(MAIN, "w1ov", realtime=False)
            self.close_all(page)
            check(P, self.hdr_write(page, d, t_ov) == 200, "L2-01: the Overview header text was not saved (200)")
            page, _ = self.open_chores(MAIN, "w1ch", realtime=False)
            self.close_all(page)
            self.ft_open(page, self.own, d)
            check(P, self.ft_save(page, t_ch) == 200, "L2-01: the Chores person-cell text was not saved (200)")
        with Section(P, "L2-01/storage"):
            for text, scope in ((t_a, scope_a), (t_ov, scope_ov), (t_ch, scope_ch)):
                rows = self.ftrows(text)
                check(P, len(rows) == 1 and rows[0]["ScopeKey"] == scope and rows[0]["Date"] == d,
                      f"L2-01: stored rows of {a(text)}: {[(r['ScopeKey'], r['Date'], r['AnchorKind']) for r in rows]}, expected exactly one under {scope} on {d}")
            rec["rows"] = {n: [(r["ScopeKey"], r["AnchorKind"], r["TargetId"]) for r in self.ftrows(t)] for n, t in (("A", t_a), ("overview", t_ov), ("chores", t_ch))}
        presence = {}
        for lang in ("en", "he"):
            cul = "he-IL" if lang == "he" else None
            key = self.hek("tour-he") if lang == "he" else "tour-en"
            with Section(P, f"L2-01/tour-{lang}"):
                views = [("A_byperson", lambda: self.open_shifts(MAIN, key, mode="user", culture=cul)),
                         ("A_byshift", lambda: self.open_shifts(MAIN, key, mode="shift", culture=cul)),
                         ("B", lambda: self.open_shifts(MAIN, key, jt=self.ids.jt_text, mode="user", culture=cul)),
                         ("Chores", lambda: self.open_chores(MAIN, key, culture=cul, realtime=False)),
                         ("Overview", lambda: self.open_overview(MAIN, key, culture=cul, realtime=False)),
                         ("OnCall", lambda: self.open_oc(MAIN, key, day=0, culture=cul, realtime=False)),
                         ("Team", lambda: self.open_team(MAIN, key, culture=cul))]
                for name, opener in views:
                    page = opener()[0]
                    if name == "Chores":
                        ui.reveal_row(page, self.own)
                    got = " | ".join(self.texts(page))
                    pres = {k: (t in got) for k, t in (("A", t_a), ("overview", t_ov), ("chores", t_ch))}
                    presence[f"{lang}/{name}"] = pres
                    expect = {"A_byperson": {"A"}, "A_byshift": set(), "B": set(), "Chores": {"chores"}, "Overview": {"overview"}, "OnCall": set(), "Team": set()}[name]
                    optional = {"A_byshift": {"A"}, "Team": {"overview"}}.get(name, set())
                    for k, here in pres.items():
                        if k in expect:
                            check(P, here, f"L2-01 {lang}/{name}: the {k} text is not shown where it was written")
                        elif k not in optional:
                            check(P, not here, f"L2-01 {lang}/{name}: the {k} text is shown on a calendar it was NOT written in")
        rec["presence"] = presence
        self.end_he()

    # ------------------------------------------------------------------------------------------------------------ L2-02
    def case_l202(self):
        P = self.problems["L2-02"]
        rec = self.ev["cases"].setdefault("L2-02", {})
        tables = ["TimeOffRequests", "ShiftAssignments", "ShiftInstances", "Chores", "OnDuties", "CalendarDayNotes", "CalendarTextEntries"]
        before = self.tcounts(tables)
        words = [("vacation", 2), ("day at beach", 3), (self.dana or "Dana", 4)]
        with Section(P, "L2-02/chores"):
            page, net = self.open_chores(MAIN, "w2", realtime=False)
            self.close_all(page)
            mk = len(net.reqs)
            self.select_mode(page, "freeText")
            for text, day in words:
                self.open_editor(page, self.own, self.w.d(day), first="click")
                check(P, self.typed_save(page, text) == 200, f"L2-02 Chores: Free Text {a(text)} was not saved")
            self.select_mode(page, "regular")
            for day in (5, 6):
                how = self.open_editor(page, self.own, self.w.d(day), first="click")
                check(P, page.evaluate(EDITOR_UP_JS), "L2-02 Chores: no editor on an empty cell in Regular mode")
                page.keyboard.press("Escape")
                self.close_all(page)
            w = self.writes_since(net, mk)
            rec["chores"] = {"writes": [x[2].split("?")[0] for x in w]}
            check(P, w and all("Annotations/FreeText" in x[2] for x in w), f"L2-02 Chores: writes other than Annotations/FreeText: {[x[1:] for x in w]}")
            check(P, len(w) == len(words), f"L2-02 Chores: {len(w)} write request(s), expected {len(words)} (one per saved text)")
        with Section(P, "L2-02/overview"):
            page, net = self.open_overview(PEER_OV, "w2", realtime=False)
            self.close_all(page)
            mk = len(net.reqs)
            row = f"user-{self.ids.subject}"
            self.select_mode(page, "freeText")
            for text, day in words:
                self.open_editor(page, row, self.w.d(day + 7), first="dbl")
                check(P, self.typed_save(page, text) == 200, f"L2-02 Overview: Free Text {a(text)} was not saved")
            self.select_mode(page, "regular")
            for day in (12, 13):
                self.open_editor(page, row, self.w.d(day), first="dbl")
                page.keyboard.press("Escape")
                self.close_all(page)
            w = self.writes_since(net, mk)
            rec["overview"] = {"writes": [x[2].split("?")[0] for x in w]}
            check(P, w and all("Annotations/FreeText" in x[2] for x in w), f"L2-02 Overview: writes other than Annotations/FreeText: {[x[1:] for x in w]}")
        after = self.tcounts(tables)
        rec["tables"] = {"before": before, "after": after}
        check(P, before == after, f"L2-02: row counts changed: {before} -> {after}")

    # ------------------------------------------------------------------------------------------------------------ L2-03
    def case_l203(self):
        P = self.problems["L2-03"]
        rec = self.ev["cases"].setdefault("L2-03", {})

        def stored(text, scope, tag):
            rows = self.ftrows(text)
            check(P, len(rows) == 1 and rows[0]["ScopeKey"] == scope and rows[0]["AnchorKind"] == 1 and rows[0]["TargetId"] == 0,
                  f"L2-03 {tag}: stored {[(r['ScopeKey'], r['AnchorKind'], r['TargetId']) for r in rows]}, expected one header row under {scope}")
            return rows

        with Section(P, "L2-03/chores-owner"):
            page = self.page(OWNER, "o3c")
            self.pace(OWNER, 8)
            ui.goto(page, self.chores_url(mol=0))
            f = self.facts(page)
            rec["chores"] = {"grid": bool(f), "emptyState": page.evaluate("() => !!document.querySelector('.cal-empty')"),
                             "bodyText": page.evaluate("() => (document.querySelector('main, .page-content') || document.body).innerText.replace(/\\s+/g, ' ').slice(0, 120)")}
            if check(P, f is not None and bool(f["scope"]),
                     "L2-03 Chores: a Chores calendar without rows renders NO grid (empty state), so its date headers cannot be annotated"):
                text = self.tag("L203 chores header")
                self.close_all(page)
                check(P, self.hdr_write(page, self.w.d(2), text) == 200, "L2-03 Chores: the header text was not saved")
                stored(text, f["scope"], "Chores")
        with Section(P, "L2-03/overview-owner"):
            page, _ = self.open_overview(OWNER, "o3o", realtime=False)
            f = self.facts(page)
            rec["overview"] = {"scope": f and f["scope"], "rows": f and len(f["rows"]), "pencils": f and f["pencils"]}
            check(P, f is not None and f["pencils"] > 0, f"L2-03 Overview: no header pencils for the Owner: {rec['overview']}")
            text = self.tag("L203 overview header")
            self.close_all(page)
            check(P, self.hdr_write(page, self.w.d(2), text) == 200, "L2-03 Overview: the header text was not saved")
            stored(text, f["scope"], "Overview")
            ui.goto(page, self.overview_url())
            check(P, text in " | ".join(self.texts(page)), "L2-03 Overview: the saved header text is gone after a reload")
        with Section(P, "L2-03/oncall-owner"):
            page, _, _ = self.open_oc(OWNER, "o3a", day=0, realtime=False)
            f = self.facts(page)
            rec["oncall"] = {"scope": f and f["scope"], "rows": f and len(f["rows"]), "pencils": f and f["pencils"]}
            text = self.tag("L203 oncall header")
            self.close_all(page)
            check(P, self.hdr_write(page, self.w.d(3), text) == 200, "L2-03 On-Call: the header text was not saved")
            stored(text, f["scope"], "On-Call")
            check(P, f["scope"] == self.scope_oc, f"L2-03 On-Call: the scope is {f['scope']}, expected {self.scope_oc}")
        with Section(P, "L2-03/shifts-rowless-owner"):
            page, _ = self.open_shifts(OWNER, "o3s", jt=2, mol=9)
            f = self.facts(page)
            rec["shiftsRowless"] = {"scope": f and f["scope"], "rows": f and len(f["rows"]), "pencils": f and f["pencils"]}
            if check(P, f is not None and f["scope"] == "shifts:9:2", f"L2-03 Shifts row-less: grid facts {rec['shiftsRowless']}"):
                text = self.tag("L203 shifts header")
                self.close_all(page)
                check(P, self.hdr_write(page, self.w.d(4), text) == 200, "L2-03 Shifts row-less: the header text was not saved")
                stored(text, "shifts:9:2", "Shifts row-less")

    def notify_ready(self, page):
        """Shift+F2 opens the composer; Notify is not offered while editing, so an empty composer is cancelled first.  -> is the Notify button there."""
        if page.evaluate("() => !!document.getElementById('calNoteText')"):
            page.locator(ASIDE + ' [data-act="cancel"]').first.click()
        return ui.observe(page, NOTIFY_BTN_JS, ms=8000)

    # ------------------------------------------------------------------------------------------------------------ L2-04
    def person_note(self, page, date, text):
        """A note on Dana's day through the panel; -> the note id."""
        self.open_by_key(page, f"user-{self.ids.subject}", date)
        self.composer(page)
        page.locator("#calNoteText").press_sequentially(text)
        with page.expect_response(lambda r: r.request.method == "POST" and r.url.endswith("/Annotations/Note")) as info:
            page.click(ASIDE + " [data-act=save]")
        assert info.value.status == 201, f"adding the note answered {info.value.status}"
        nid = (info.value.json().get("note") or {}).get("id")
        self.note_ids.append(nid)
        ui.wait_fn(page, "(t) => Array.from(document.querySelectorAll('#calCellNotesAside li.cal-note .cal-note__text')).some(e => e.textContent === t)", arg=text)
        return nid

    def case_l204(self):
        P = self._cur = self.problems["L2-04"]
        rec = self.ev["cases"].setdefault("L2-04", {})
        d = self.w.d(1)
        dana, sender = self.ids.subject, db.user_id(MAIN)
        email = db.scalar("SELECT Email FROM Users WHERE Id = ?", (dana,))
        title = self.en["CalendarNotify_Title"]
        note = self.tag("L204 person note")
        sent_re = re.escape(self.en["CalendarNotify_Sent"]).replace(r"\{0\}", r"\d+")
        scope = f"shifts:{self.ids.mol}:{self.ids.jt}"
        with Section(P, "L2-04/header-has-no-notify"):
            cell = self.get(MAIN, API + f"Cell?scope={scope}&kind=header&date={d}&target=0", deliberate=(400, 404))
            rec["headerCell"] = {"status": cell["status"], "keys": sorted((cell["json"] or {}).keys())[:12], "canNotify": (cell["json"] or {}).get("canNotify")}
            check(P, not (cell["json"] or {}).get("canNotify"), f"L2-04: the server offers Notify on a header anchor: {rec['headerCell']}")
            page = self.page(MAIN, "n4h")
            resp = ui.goto(page, self.notes_url(scope, "header", d, 0), expect_ok=False)
            rec["headerNotesPageStatus"] = resp.status if resp else None
            rec["headerNotifyButtons"] = page.locator('[data-act="notify"]').count()
            check(P, rec["headerNotifyButtons"] == 0, f"L2-04: the header notes page shows {rec['headerNotifyButtons']} Notify button(s)")
        with Section(P, "L2-04/person-day-notify"):
            page, net = self.open_shifts(MAIN, "n4", mode="user")
            self.close_all(page)
            nid = self.person_note(page, d, note)
            check(P, page.locator(ASIDE + ' [data-act="notify"]').count() >= 1, "L2-04: no Notify button in the panel of a person-day note")
            prev = self.page_get(page, f"/Api/Calendar/Annotations/NotifyPreview?scope={scope}&kind=person&date={d}&target={dana}&noteId={nid}")
            pj = prev["json"] or {}
            ids_ = [r["id"] for r in pj.get("recipients", [])]
            rec["preview"] = {"status": prev["status"], "recipients": ids_, "channels": pj.get("channels")}
            check(P, prev["status"] == 200 and dana in ids_ and sender not in ids_, f"L2-04: preview recipients {ids_}, expected Dana ({dana}) and not the sender ({sender})")
            names = [r["name"] for r in pj.get("recipients", [])]
            mail0 = len(mail_sink.read_mail(self.mail_out))
            n0 = db.count("UserNotifications", "Type = 33 AND Id > ?", (self.floors["UserNotifications"],))
            a0 = db.count("AuditLogs", "Action = 'CalendarAnnotationNotifySent' AND Id > ?", (self.floors["AuditLogs"],))
            self.notify_click(page)
            page.wait_for_function(DLG_JS, timeout=8000)
            body = page.evaluate(DLG_JS)
            check(P, self.en["CalendarNotify_WillNotify"] in body and all(n in body for n in names) and note not in body, f"L2-04: the confirmation is wrong: {a(body)[:200]}")
            page.locator('#js-feedback-confirm [data-action="cancel"]').click()
            page.wait_for_function("() => !document.querySelector('#js-feedback-confirm.is-open')", timeout=5000)
            ui.observe(page, "() => false", ms=2500)
            check(P, not [m for m in b3.sink_rows(self.mail_out, mail0) if m["subject"] == title], "L2-04: Cancel still sent a mail")
            check(P, db.count("UserNotifications", "Type = 33 AND Id > ?", (self.floors["UserNotifications"],)) == n0, "L2-04: Cancel still created an in-app notification")
            check(P, db.count("AuditLogs", "Action = 'CalendarAnnotationNotifySent' AND Id > ?", (self.floors["AuditLogs"],)) == a0, "L2-04: Cancel still wrote an audit row")
            self.notify_click(page)
            page.wait_for_function(DLG_JS, timeout=8000)
            page.locator('#js-feedback-confirm [data-action="ok"]').click()
            check(P, ui.observe(page, b3.TOAST_RE_JS, arg=sent_re, ms=10000), f"L2-04: no success toast: {self.state(page)['toasts']}")
            try:
                mails = db.wait_for(lambda: [m for m in b3.sink_rows(self.mail_out, mail0) if m["subject"] == title], timeout=20, interval=0.5, what="the notification mail")
            except TimeoutError:
                mails = []
            rec["mails"] = [{"to": m["to"]} for m in mails]
            check(P, len(mails) == 1 and email.lower() in mails[0]["to"].lower(), f"L2-04: {len(mails)} mail(s) to {[m['to'] for m in mails]}, expected one to {email}")
            if mails:
                check(P, note not in mails[0]["html"], "L2-04: the mail carries the note text")
            rows = db.q("SELECT UserId FROM UserNotifications WHERE Type = 33 AND Id > ? ORDER BY Id", (self.floors["UserNotifications"],))
            check(P, len(rows) - n0 == 1 and rows[-1]["UserId"] == dana, f"L2-04: in-app notifications {rows[n0:]}, expected one to Dana")
            check(P, db.count("AuditLogs", "Action = 'CalendarAnnotationNotifySent' AND Id > ?", (self.floors["AuditLogs"],)) - a0 == 1, "L2-04: not exactly one audit row for the send")
            self.close_panel(page)

    # ------------------------------------------------------------------------------------------------------------ L2-05
    def case_l205(self):
        P = self.problems["L2-05"]
        rec = self.ev["cases"].setdefault("L2-05", {})
        i = self.ids
        d, d2 = self.w.d(3), self.w.d(4)
        e1, e2 = self.w.d(5), self.w.d(6)                  # dates of the live writes (d / d2 hold the employee's and the refused text)
        t_emp, t_far = self.tag("L205 employee header"), self.tag("L205 foreign write")
        with Section(P, "L2-05/employee-own-desk"):
            page, _ = self.open_overview(READER, "e5", realtime=False)
            f = self.facts(page)
            check(P, f is not None and f["scope"] == f"overview:{i.desk}" and f["pencils"] > 0, f"L2-05: the employee's Overview facts {f and (f['scope'], f['pencils'])}")
            self.close_all(page)
            check(P, self.hdr_write(page, d, t_emp) == 200, "L2-05: the employee's header text was not saved")
            rows = self.ftrows(t_emp)
            check(P, len(rows) == 1 and rows[0]["ScopeKey"] == f"overview:{i.desk}" and rows[0]["AnchorKind"] == 1, f"L2-05: stored {[(r['ScopeKey'], r['AnchorKind']) for r in rows]}")
        with Section(P, "L2-05/foreign-desk-refused"):
            body = {"scope": f"overview:{i.desk}", "kind": "header", "date": d2, "target": 0, "text": t_far, "baseVersion": 0}
            res = self.post(OTHER_DESK, "FreeText", body, deliberate=(400, 403, 404))
            rng = self.get(OTHER_DESK, API + f"Range?scope=overview:{i.desk}&from={d}&to={d2}", deliberate=(400, 403, 404))
            cell = self.get(OTHER_DESK, API + f"Cell?scope=overview:{i.desk}&kind=header&date={d}&target=0", deliberate=(400, 403, 404))
            rec["foreign"] = {"write": res["status"], "range": rng["status"], "cell": cell["status"]}
            check(P, res["status"] in (403, 404), f"L2-05: a foreign-molecule desk's write to overview:{i.desk} answered {res['status']}")
            check(P, not self.ftrows(t_far), "L2-05: the refused write left a row")
        with Section(P, "L2-05/switched-member"):
            t1, t2 = self.tag("L205 desk1 note"), self.tag("L205 desk2 note")
            page, _ = self.open_overview(SWITCHED, "m5", realtime=True)
            home = page.evaluate(MOLECULE_JS)
            f1 = self.facts(page)
            check(P, f1["scope"] == f"overview:{i.desk}" and home["group"] == f"overview-{i.desk}", f"L2-05: at home the scope is {f1['scope']} / group {home['group']}")
            # positive control: a colleague's live write on the active desk reaches the page in place
            st, _ = self.free_text(PEER_OV, f"overview:{i.desk}", "header", e1, 0, t1)
            check(P, st in (200, 201), f"L2-05: the desk-1 colleague's write answered {st}")
            check(P, ui.observe(page, HDR_TEXT_JS, arg=[e1, t1], ms=12000), "L2-05: the live update of the ACTIVE desk never reached the page")
            res = page.evaluate(DESK_JS, [i.desk2, "/My"])
            ui.goto(page, self.overview_url())
            ui.wait_realtime(page)
            sw = page.evaluate(MOLECULE_JS)
            f2 = self.facts(page)
            rec["switched"] = {"deskSwitch": res, "scope": f2["scope"], "group": sw["group"], "connection": sw["connection"]}
            check(P, f2["scope"] == f"overview:{i.desk2}", f"L2-05: after switching to desk {i.desk2} the scope is {f2['scope']}")
            check(P, sw["group"] == f"overview-{i.desk2}", f"L2-05: after switching the realtime group is {sw['group']}, expected overview-{i.desk2}")
            check(P, t1 not in " | ".join(self.texts(page)), "L2-05: the desk-1 text is shown on the switched member's desk 2")
            st, _ = self.free_text(PEER_OV, f"overview:{i.desk}", "header", e2, 0, self.tag("L205 desk1 late"))
            check(P, not ui.observe(page, HDR_TEXT_JS, arg=[e2, self.tag("L205 desk1 late")], ms=4000), "L2-05: a live write of the OTHER desk was drawn on the active desk")
            st2, _ = self.free_text(HIR, f"overview:{i.desk2}", "header", e1, 0, t2)
            check(P, st2 in (200, 201), f"L2-05: the desk-2 colleague's write answered {st2}")
            check(P, ui.observe(page, HDR_TEXT_JS, arg=[e1, t2], ms=12000), "L2-05: the live update of the switched-to desk never reached the page")
            page.evaluate(DESK_JS, [i.desk, "/My"])
            ui.goto(page, self.overview_url())
            texts = " | ".join(self.texts(page))
            check(P, t1 in texts and t2 not in texts, f"L2-05: back on desk 1 the page shows desk1={t1 in texts} desk2={t2 in texts}")
            # Chores of the switched member: desk 2 is in the SAME molecule, so the Chores scope does not move
            page.evaluate(DESK_JS, [i.desk2, "/My"])
            cpage, _ = self.open_chores(SWITCHED, "m5c", mol=0, realtime=True, regular=False)
            cf = cpage.evaluate(MOLECULE_JS)
            rec["chores"] = {"scope": cf["scope"], "group": cf["group"]}
            check(P, cf["scope"] == f"chores:{i.mol}" and cf["group"] == f"chores-{i.mol}", f"L2-05: Chores on desk 2 reads scope {cf['scope']} / group {cf['group']}")
            page.evaluate(DESK_JS, [i.desk, "/My"])

    # ------------------------------------------------------------------------------------------------------------ L2-06
    def surf(self, name):
        i = self.ids
        if name == "chores":
            return {"name": name, "scope": f"chores:{i.mol}", "kind": "person", "target": i.subject, "row": self.own, "commit": "CommitChoreDraft", "peer": ASSIGNER,
                    "reader": DOER, "days": (8, 9, 10),
                    "open": lambda key, **kw: self.open_chores(MAIN, key, start=self.w.d(7), realtime=False, **kw)[0],
                    "read": lambda key: self.open_chores(DOER, key, start=self.w.d(7), realtime=False)[0]}
        return {"name": name, "scope": self.scope_oc, "kind": "duty", "target": 0, "row": ROW, "commit": "CommitDraft", "peer": AREAADMIN, "reader": READER, "days": (8, 9, 10),
                "open": lambda key, **kw: self.open_oc(MAIN, key, day=7, realtime=False, **kw)[0],
                "read": lambda key: self.open_oc(READER, key, day=7, realtime=False)[0]}

    def live_write(self, s, day, text, base=0):
        st, j = self.free_text(s["peer"], s["scope"], s["kind"], self.w.d(day), s["target"], text, base_version=base)
        if st not in (200, 201):
            raise AssertionError(f"the live write of {s['peer']} on {s['name']} day {day} answered {st}: {j}")

    def stage(self, page, s, day, text, what=None):
        """Stage a Free Text in the open draft; -> the cell selector."""
        return self.stage_ft(page, s["row"], self.w.d(day), text, self._cur, what or f"L2-06/{s['name']}")

    def leave_draft(self, page, how):
        with self.allow(page, 409):                      # the page's reads of the just-ended session answer 409 DRAFT_INACTIVE and fall back to the live cell
            with page.expect_navigation(wait_until="domcontentloaded", timeout=30000):
                page.locator("#discardDraftBtn" if how == "discard" else "#commitDraftBtn").click()
            page.wait_for_load_state("networkidle")

    def case_l206(self):
        P = self._cur = self.problems["L2-06"]
        rec = self.ev["cases"].setdefault("L2-06", {})
        for name in ("chores", "oncall"):
            s = self.surf(name)
            r = rec.setdefault(name, {})
            d_disc, d_keep, d_flight = s["days"]
            if name == "oncall":
                for day in s["days"]:
                    self.duty_peer(day, f"l206-{day}")
            t_disc, t_d1, t_l1, t_d2, t_l2 = (self.tag(f"L206 {name} {x}") for x in ("discard", "draft1", "live1", "draft2", "live2"))
            with Section(P, f"L2-06/{name}/discard"):
                page = s["open"]("dr")
                self.close_all(page)
                self.enter_draft(page)
                sel = self.stage(page, s, d_disc, t_disc)
                sess = db.scalar("SELECT MAX(Id) FROM DraftSessions WHERE Id > ?", (self.sess_floor,))
                staged = db.count("DraftAnnotationChanges", "DraftSessionId = ?", (sess,))
                check(P, staged == 1, f"L2-06 {name}: {staged} staged change(s) before Discard, expected 1")
                self.leave_draft(page, "discard")
                status = db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sess,))
                left = db.count("DraftAnnotationChanges", "DraftSessionId = ?", (sess,))
                r["discard"] = {"status": status, "staged": staged, "stagedAfter": left}
                check(P, "DraftMode=true" not in page.url and status != 0, f"L2-06 {name}: Discard did not end the draft (status {status}, url {ui.path_of(page.url)})")
                check(P, db.count("CalendarFreeTexts", "Text = ?", (t_disc,)) == 0, f"L2-06 {name}: Discard left a live row")
                if name == "oncall":
                    page = s["open"]("dr")
                ui.reveal_row(page, s["row"])
                seen = page.evaluate(CELL_READ_JS, sel)
                check(P, seen is not None and seen["text"] is None and not seen["draft"], f"L2-06 {name}: the drafter's cell still shows {seen}")
                rpage = s["read"]("rd")
                ui.reveal_row(rpage, s["row"])
                seen = rpage.evaluate(CELL_READ_JS, sel)
                check(P, seen is not None and seen["text"] is None, f"L2-06 {name}: a colleague sees {seen} after the Discard")
            with Section(P, f"L2-06/{name}/clash-cancel-keep-live"):
                page = s["open"]("dr")
                self.close_all(page)
                self.enter_draft(page)
                self.stage(page, s, d_keep, t_d1)
                sess = db.scalar("SELECT MAX(Id) FROM DraftSessions WHERE Id > ?", (self.sess_floor,))
                self.live_write(s, d_keep, t_l1)
                page.locator("#commitDraftBtn").click()
                page.wait_for_selector(".cal-clash", state="visible", timeout=15000)
                cl = page.evaluate(CLASH_JS)
                r["clashKeep"] = cl
                check(P, len(cl["items"]) == 1 and set(cl["items"][0]["radios"]) == {"keepLive", "useDraft"} and t_d1 in cl["items"][0]["text"] and t_l1 in cl["items"][0]["text"],
                      f"L2-06 {name}: the clash item is {cl}")
                check(P, cl["confirmDisabled"], f"L2-06 {name}: Confirm is enabled before the clash is answered")
                page.locator(".cal-clash__cancel").click()
                check(P, ui.observe(page, "() => !document.querySelector('.cal-clash')", ms=4000) and "DraftMode=true" in page.url, f"L2-06 {name}: Cancel left the dialog or the draft")
                check(P, db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sess,)) == 0, f"L2-06 {name}: Cancel ended the session")
                row = self.ftrows(t_l1)
                check(P, len(row) == 1 and row[0]["Version"] == 1, f"L2-06 {name}: Cancel changed the live text {row}")
                page.locator("#commitDraftBtn").click()
                page.wait_for_selector(".cal-clash", state="visible", timeout=15000)
                page.locator('.cal-clash__item input.cal-clash__radio[value="keepLive"]').first.check()
                with self.allow(page, 409):
                    with page.expect_navigation(wait_until="domcontentloaded", timeout=30000):
                        page.locator(".cal-clash__confirm").click()
                    page.wait_for_load_state("networkidle")
                row = self.ftrows(t_l1)
                check(P, len(row) == 1 and row[0]["Version"] == 1 and not self.ftrows(t_d1), f"L2-06 {name}: Keep live changed the live text: {row}, draft text stored {bool(self.ftrows(t_d1))}")
                check(P, db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sess,)) == 1, f"L2-06 {name}: the session is not committed after Keep live")
            with Section(P, f"L2-06/{name}/inflight-409-use-draft"):
                page = s["open"]("dr")
                self.close_all(page)
                self.enter_draft(page)
                self.stage(page, s, d_flight, t_d2)
                sess = db.scalar("SELECT MAX(Id) FROM DraftSessions WHERE Id > ?", (self.sess_floor,))
                held = []
                match = lambda u: f"handler={s['commit']}" in u              # noqa: E731
                page.route(match, lambda route: held.append(route) if route.request.method == "POST" else route.continue_())
                try:
                    page.locator("#commitDraftBtn").click()
                    t0 = time.monotonic()
                    while not held and time.monotonic() - t0 < 15:
                        page.wait_for_timeout(100)
                    check(P, bool(held), f"L2-06 {name}: the commit POST was never sent (a dialog took its place?): {page.evaluate(CLASH_JS)}")
                    check(P, page.evaluate(CLASH_JS) is None, f"L2-06 {name}: a clash dialog is up before any clash exists")
                    self.live_write(s, d_flight, t_l2)
                    with self.allow(page, 409):
                        for route in held:
                            route.continue_()
                        page.wait_for_selector(".cal-clash", state="visible", timeout=15000)
                finally:
                    page.unroute(match)
                cl = page.evaluate(CLASH_JS)
                r["clash409"] = cl
                check(P, cl is not None and len(cl["items"]) == 1 and t_d2 in cl["items"][0]["text"] and t_l2 in cl["items"][0]["text"], f"L2-06 {name}: the 409 dialog is {cl}")
                check(P, not self.ftrows(t_d2) and db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sess,)) == 0, f"L2-06 {name}: the 409 commit applied something")
                page.locator('.cal-clash__item input.cal-clash__radio[value="useDraft"]').first.check()
                with self.allow(page, 409):
                    with page.expect_navigation(wait_until="domcontentloaded", timeout=30000):
                        page.locator(".cal-clash__confirm").click()
                    page.wait_for_load_state("networkidle")
                row = self.ftrows(t_d2)
                check(P, len(row) == 1 and row[0]["Version"] == 2 and not self.ftrows(t_l2), f"L2-06 {name}: Use my draft stored {row}")
                check(P, db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sess,)) == 1, f"L2-06 {name}: the session is not committed after Use my draft")

    # ------------------------------------------------------------------------------------------------------------ L2-07
    def reads_of(self, page):
        if id(page) not in self.reads:
            lst = self.reads[id(page)] = []
            page.on("request", lambda q, l=lst: l.append(q.url) if re.search(r"Get(Chores|Overview|OnCall)Data", q.url) else None)
        return self.reads[id(page)]

    def tap_to_editor(self, page, row, date, surf):
        """A real tap: On-Call and Overview answer with the bottom sheet (its "Edit free text" entry is tapped next); Chores (a writer) opens the editor at once."""
        if surf == "oncall":
            self.tap_cell(page, row, date)
        else:
            ui.reveal_row(page, row)
            loc = page.locator(ui.cell_selector(row, date)).first
            loc.scroll_into_view_if_needed()
            box = loc.bounding_box()
            # at 412 px the sticky row label (164 px) can cover the left part of the cell after the scroll: tap right of it (B-FINAL: the label caught the tap, no sheet opened)
            label_right = page.evaluate("(sel) => { const c = document.querySelector(sel); const l = c && c.parentElement.querySelector('.excel-calendar__row-label'); return l ? l.getBoundingClientRect().right : 0; }", ui.cell_selector(row, date))
            page.touchscreen.tap(min(max(box["x"] + box["width"] * 0.3, label_right + 8), box["x"] + box["width"] - 6), box["y"] + box["height"] * 0.7)
        ui.observe(page, "() => !!document.querySelector('.cal-ft-editor .cal-ft-editor__input') || !!document.querySelector('.bottom-sheet--open')", ms=8000)
        if not page.evaluate(EDITOR_UP_JS):
            page.locator('.bottom-sheet--open [data-cal-access="freeText"], .bottom-sheet--open button:has-text("Edit free text")').first.tap()
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)

    def inplace(self, surf, variant):
        P = self.problems["L2-07"]
        tag = f"{surf}/{variant}"
        key = self.hek(f"he-{surf}") if variant == "he" else f"{surf}-{variant}"
        kw = {"culture": "he-IL"} if variant == "he" else (dict(PHONE) if variant == "touch" else {})
        orec = None
        if surf == "chores":
            page, net = self.open_chores(MAIN, key, realtime=True, **kw)
            row, day = self.own, self.w.d(4)
        elif surf == "overview":
            page, net = self.open_overview(MAIN, key, realtime=True, **kw)
            page.evaluate(WATCH_JS)
            row, day = f"user-{self.ids.employee}", self.w.d(7)
        else:
            page, net, orec = self.open_oc(MAIN, key, day=0, realtime=True, **kw)
            row, day = ROW, self.w.d(4)
        reads = self.reads_of(page)
        self.close_all(page)
        if variant == "touch":
            self.tap_to_editor(page, row, day, surf)
        elif variant == "key":
            self.ft_open(page, row, day)
        else:
            self.open_editor(page, row, day, first={"chores": "click", "overview": "dbl", "oncall": "key"}[surf])
        page.locator(".cal-ft-editor__input").press_sequentially("abc def")
        page.keyboard.press("Home")
        page.keyboard.press("ArrowRight")
        page.keyboard.press("ArrowRight")
        before = page.evaluate(EDITOR_JS)
        origin, mark, rmark = ui.doc_origin(page), net.mark(), len(reads)
        fmark = len(orec["frames"]) if orec else 0
        if surf == "chores":
            ev = self.peer(f"l207-{variant}")
        elif surf == "overview":
            old = self.cell(page, f"user-{self.ids.subject2}", self.seed["B"]["date"])["legacy"]
            new_text = self.peer_edit("B", f"l207-{variant}")
        else:
            ev = self.duty_peer({"he": 3, "touch": 5, "key": 6}[variant], f"l207-{variant}")
        check(P, self.wait_event(page, origin), f"L2-07 {tag}: the peer event never reached the page (refreshCalendarData did not run)")
        if orec is not None:
            check(P, self.wait_frame(orec, fmark), f"L2-07 {tag}: no OnCallChanged frame reached the page")
        check(P, page.evaluate(GUARD_DEFERRED_JS), f"L2-07 {tag}: CalendarEditGuard holds no deferred refresh")
        reloaded = ui.observe(page, "(o) => performance.timeOrigin !== o", arg=origin, ms=2000)
        since = net.since(mark)
        check(P, not reloaded and ui.doc_origin(page) == origin and since["navs"] == 0 and since["doc"] == 0, f"L2-07 {tag}: the page reloaded ({since})")
        check(P, len(reads) == rmark and since["grid"] == 0, f"L2-07 {tag}: GetXData {len(reads) - rmark} time(s), in-place grid fetch {since['grid']} while the editor held text")
        after = page.evaluate(EDITOR_JS)
        check(P, after == before, f"L2-07 {tag}: the editor changed across the event: {before} -> {after}")
        if surf == "chores":
            check(P, not self.wait_chip(page, ev, ms=300), f"L2-07 {tag}: the peer's chore was drawn while the editor held text")
        elif surf == "overview":
            check(P, self.cell(page, f"user-{self.ids.subject2}", self.seed["B"]["date"])["legacy"] == old, f"L2-07 {tag}: the peer's legacy edit was drawn while the editor held text")
        else:
            check(P, not page.evaluate(CELL_CHIP_JS, ev["sel"]), f"L2-07 {tag}: the peer's duty was drawn while the editor held text")
        page.keyboard.press("Escape")
        check(P, self.close_all(page), f"L2-07 {tag}: the editor did not close on Escape")
        if surf == "chores":
            drawn = self.wait_chip(page, ev)
        elif surf == "overview":
            drawn = self.wait_cell(page, f"user-{self.ids.subject2}", self.seed["B"]["date"], "legacy", new_text)
        else:
            drawn = ui.observe(page, CELL_CHIP_JS, arg=ev["sel"], ms=8000)
        check(P, drawn, f"L2-07 {tag}: the peer's content never appeared after the editor closed")
        since2 = net.since(mark)
        check(P, since2["grid"] == 1 and since2["navs"] == 0 and since2["doc"] == 0 and len(reads) == rmark and ui.doc_origin(page) == origin,
              f"L2-07 {tag}: the replay was not ONE in-place fetch: {since2}, GetXData {len(reads) - rmark}")
        ui.observe(page, SHEET_SETTLED_JS, ms=2500)
        self.ev["cases"].setdefault("L2-07", {})[tag] = {"before": before, "after": after, "since": since2}

    def case_l207(self):
        P = self.problems["L2-07"]
        for surf in ("chores", "overview", "oncall"):
            for variant in ("he", "touch", "key"):
                with Section(P, f"L2-07/{surf}/{variant}"):
                    self.inplace(surf, variant)
                if variant == "he":
                    self.end_he()

    # ------------------------------------------------------------------------------------------------------------ L2-08
    def case_l208(self):
        P = self.problems["L2-08"]
        rec = self.ev["cases"].setdefault("L2-08", {})
        i = self.ids
        title = self.tag("L208 chore")
        with Section(P, "L2-08/chores-create-undo-restore-ui"):
            page, net = self.open_chores(MAIN, "r8", realtime=False)
            self.close_all(page)
            self.select_mode(page, "quickEntry")
            day = self.w.d(2)
            ui.click_cell_body(page, self.own, day)
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            ui.qe_type(page, title)
            with page.expect_response(lambda r: "QuickAddChore" in r.url) as ri:
                page.keyboard.press("Enter")
            check(P, ri.value.status == 200, f"L2-08: QuickAddChore answered {ri.value.status}")
            row = db.q("SELECT Id, UserId, Date, CanceledAt FROM Chores WHERE Title = ?", (title,))
            check(P, len(row) == 1 and row[0]["CanceledAt"] is None and row[0]["UserId"] == i.subject and row[0]["Date"].startswith(day), f"L2-08: stored chore {row}")
            cid = row[0]["Id"] if row else None
            self.close_all(page)
            check(P, self.wait_chip(page, {"row": self.own, "date": day, "title": title}), "L2-08: the new chore chip never appeared")
            btn = page.locator(f'{ui.cell_selector(self.own, day)} .excel-calendar__remove-btn[data-assignment-id="{cid}"]')
            if btn.count() == 0:
                btn = page.locator(f'{ui.cell_selector(self.own, day)} .excel-calendar__assignment', has_text=title).locator(".excel-calendar__remove-btn")
            with page.expect_response(lambda r: "DeleteChore" in r.url) as di:
                ui.confirm_remove(btn.first)
            check(P, di.value.status == 200 and db.scalar("SELECT CanceledAt FROM Chores WHERE Id = ?", (cid,)) is not None,
                  f"L2-08: the chip x answered {di.value.status} and did not cancel the chore")
            page.wait_for_selector(".toast-undo__btn", timeout=10000)
            with page.expect_response(lambda r: "RestoreChore" in r.url) as rr:
                page.locator(".toast-undo__btn").last.click()
            check(P, rr.value.status == 200 and db.scalar("SELECT CanceledAt FROM Chores WHERE Id = ?", (cid,)) is None, f"L2-08: Undo answered {rr.value.status}; chore still cancelled")
            check(P, self.wait_chip(page, {"row": self.own, "date": day, "title": title}), "L2-08: the restored chore chip is not back")
        with Section(P, "L2-08/typed-chore-api"):
            ctype = db.scalar("SELECT Id FROM ChoreTypes WHERE MoleculeId = ? ORDER BY Id LIMIT 1", (i.mol,))
            ttitle = self.tag("L208 typed chore")
            page = self.actor(MAIN)
            res = ui.api_post(page, "/Api/Calendar/QuickAddChore", {"assigneeId": i.subject, "date": self.w.d(3), "title": ttitle, "choreTypeId": ctype, "moleculeId": i.mol})
            row = db.q("SELECT Id, ChoreTypeId FROM Chores WHERE Title = ?", (ttitle,))
            check(P, res["status"] == 200 and len(row) == 1 and row[0]["ChoreTypeId"] == ctype, f"L2-08: typed chore {res['status']} {row} (type {ctype})")
            if row:
                d1 = ui.api_post(page, "/Api/Calendar/DeleteChore", {"id": row[0]["Id"]})
                r1 = ui.api_post(page, "/Api/Calendar/RestoreChore", {"id": row[0]["Id"]})
                check(P, d1["status"] == 200 and r1["status"] == 200 and db.scalar("SELECT CanceledAt FROM Chores WHERE Id = ?", (row[0]["Id"],)) is None,
                      f"L2-08: typed chore delete {d1['status']} / restore {r1['status']}")
        with Section(P, "L2-08/oncall-assign-delete-officer"):
            page = self.actor(AREAADMIN)
            dana, d = i.subject, self.w.d(5)
            ok = ui.api_post(page, "/Api/Calendar/QuickAddOnDuty", {"assigneeId": dana, "date": d, "onDutyType": 0, "notes": None})
            row = db.q("SELECT Id, CanceledAt FROM OnDuties WHERE UserId = ? AND Date LIKE ? AND Id > ?", (dana, d + "%", self.fl2["OnDuties"]))
            check(P, ok["status"] == 200 and len(row) == 1, f"L2-08: on-duty assign {ok['status']} {row}")
            if row:
                de = ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": row[0]["Id"]})
                check(P, de["status"] == 200 and db.scalar("SELECT CanceledAt FROM OnDuties WHERE Id = ?", (row[0]["Id"],)) is not None, f"L2-08: on-duty delete {de['status']}")
            with self.allow(page, 403):
                bad = ui.api_post(page, "/Api/Calendar/QuickAddOnDuty", {"assigneeId": dana, "date": self.w.d(6), "onDutyType": 1, "notes": None})
            rec["officerRank"] = {"status": bad["status"], "error": (bad["json"] or {}).get("error"), "fix": bool((bad["json"] or {}).get("fix"))}
            check(P, bad["status"] == 403 and (bad["json"] or {}).get("error") == "OFFICER_RANK_REQUIRED", f"L2-08: Lead duty for a non-officer answered {bad['status']} {a(bad['body'])[:160]}")
            check(P, not db.q("SELECT Id FROM OnDuties WHERE UserId = ? AND Date LIKE ? AND Id > ?", (dana, self.w.d(6) + "%", self.fl2["OnDuties"])), "L2-08: the refused Lead duty left a row")
        with Section(P, "L2-08/quick-entry-timeoff"):
            page, net = self.open_shifts(MAIN, "q8", mode="user")
            self.close_all(page)
            self.select_mode(page, "quickEntry")
            made = {}
            for word, day in (("day at QA-beach", 2), ("vacation", 4), ("after", 6)):
                ui.click_cell_body(page, f"user-{i.subject}", self.w.d(day))
                page.wait_for_selector("input.quick-entry-input", timeout=8000)
                ui.qe_type(page, word)
                with page.expect_response(lambda r: "QuickAddTimeOff" in r.url) as ri:
                    page.keyboard.press("Enter")
                made[word] = ri.value.status
                check(P, ri.value.status == 200, f"L2-08: Quick Entry {a(word)} answered {ri.value.status}")
                ui.observe(page, "() => " + ui.GRID_REFRESH_IDLE_EXPR, ms=6000)
            types = db.q("SELECT Type, Status FROM TimeOffRequests WHERE Id > ? ORDER BY Id", (self.fl2["TimeOffRequests"],))
            rec["timeoff"] = {"responses": made, "rows": [(t["Type"], t["Status"]) for t in types]}
            check(P, len(types) == 3, f"L2-08: {len(types)} time-off row(s) after three Quick Entry entries, expected 3")
            check(P, ui.observe(page, "() => document.querySelectorAll('.excel-calendar__badge--dayat').length > 0", ms=8000), "L2-08: no Day-at badge drawn")
            rp = self.page(MAIN, "q8r")
            resp = ui.goto(rp, "/Requests")
            check(P, resp.status == 200 and ui.path_of(rp.url) == "/Requests", f"L2-08: /Requests answered {resp.status} at {ui.path_of(rp.url)}")
        with Section(P, "L2-08/print-capacity-justice"):
            page, net = self.open_shifts(MAIN, "p8", mode="shift")
            page.emulate_media(media="print")
            try:
                f = page.evaluate("""() => { const g = document.querySelector('.excel-calendar'); const r = g ? g.getBoundingClientRect() : null;
                  return { grid: r ? { w: r.width, h: r.height } : null, editors: document.querySelectorAll('.cal-ft-editor').length }; }""")
            finally:
                page.emulate_media(media="screen")
            check(P, f["grid"] and f["grid"]["w"] > 100 and f["grid"]["h"] > 100 and f["editors"] == 0, f"L2-08: the Shifts print view is not laid out: {f}")
            apage = self.actor(MAIN)
            asg = scn.post_override(apage, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": i.st_afternoon, "date": self.w.d(3), "userId": i.subject})
            rec["capacityAssign"] = asg["status"]
            check(P, asg["status"] == 200, f"L2-08: the assignment that gives a cell a capacity answered {asg['status']}")
            ui.goto(page, self.shifts_path(mode="shift") + "&CapacityMode=True")
            badges = page.evaluate("() => document.querySelectorAll('.excel-calendar__capacity-badge').length")
            on = page.evaluate("() => Array.from(document.querySelectorAll('.cal-toolbar__toggle-group a')).some(a => /CapacityMode=False/.test(a.href) && a.classList.contains('btn-primary'))")
            rec["capacity"] = {"badges": badges, "toggleOn": on}
            check(P, badges > 0 and on, f"L2-08: Capacity Mode shows {badges} capacity badge(s), toggle on={on}")
            opage, _, _ = self.open_oc(MAIN, "j8", day=0, realtime=False)
            trig = opage.locator("[data-justice-trigger]").first
            if check(P, trig.count() == 1, "L2-08: the On-Call page has no Justice trigger"):
                trig.click()
                shown = ui.observe(opage, "() => { const d = document.querySelector('[data-justice-drawer]'); return !!d && d.getBoundingClientRect().width > 0 && !d.hidden; }", ms=8000)
                check(P, shown, "L2-08: the Justice drawer did not open")
                opage.evaluate("() => { const b = document.querySelector('[data-justice-close]'); if (b) b.click(); }")

    # ------------------------------------------------------------------------------------------------------------ L2-09
    def fallback_set(self):
        """``{english text: where from}`` of the annotation key families (the he value differs) and of the JS fallback literals."""
        out = {}
        en, he = self.en, self.he
        for k, v in resx("en").items():
            h = resx("he").get(k)
            if FAMILIES.match(k) and h and norm(h) != norm(v) and len(norm(v)) >= 3 and re.search(r"[A-Za-z]", v):
                out[norm(v)] = f"resx:{k}"
        hed = resx("he")
        js_dir = os.path.join(REPO, "wwwroot", "js")
        pats = [re.compile(r"\bL\.([A-Za-z0-9_]+)\s*\|\|\s*'((?:[^'\\]|\\.)*)'"), re.compile(r"AppLocalizer\??\.([A-Za-z0-9_]+)\s*\|\|\s*'((?:[^'\\]|\\.)*)'"),
                re.compile(r"\bt\(\s*'([A-Za-z0-9_]+)'\s*,\s*'((?:[^'\\]|\\.)*)'")]
        skipped = 0
        for fn in sorted(os.listdir(js_dir)):
            if not (fn.startswith("calendar-") and fn.endswith(".js") and ".min." not in fn):
                continue
            with open(os.path.join(js_dir, fn), encoding="utf-8") as fh:
                src = fh.read()
            for pat in pats:
                for key, lit in pat.findall(src):
                    lit = norm(lit.replace("\\'", "'"))
                    h = hed.get(key)
                    if h is None:
                        skipped += 1
                    if h is not None and norm(h) != lit and len(lit) >= 3 and re.search(r"[A-Za-z]", lit):
                        out.setdefault(lit, f"js:{fn}:{key}")
        self.l2["fallbackStrings"] = len(out)
        self.l2["jsKeysWithoutHebrew"] = skipped
        return out

    def scan(self, page, where, persona, fallbacks, P):
        """Collect the annotation UI strings of the page now; flag English fallbacks, raw keys and [Missing."""
        got = page.evaluate(STRINGS_JS)
        self.strings.setdefault(persona, {}).setdefault(where, [])
        self.strings[persona][where] = sorted(set(self.strings[persona][where]) | set(got))
        regexes = None
        for s in got:
            if self.label in s or "QA-" in s:
                continue
            n = norm(s)
            bad = None
            if n in fallbacks:
                bad = f"English fallback ({fallbacks[n]})"
            elif RAW_KEY.match(n):
                bad = "raw resource key"
            elif n.startswith("[Missing") or "[Missing" in n:
                bad = "[Missing marker"
            else:
                if regexes is None:
                    regexes = [(re.compile("^" + re.escape(t).replace(r"\{0\}", ".+").replace(r"\{1\}", ".+") + "$"), w) for t, w in fallbacks.items() if "{" in t]
                hit = next((w for rx, w in regexes if rx.match(n)), None)
                if hit:
                    bad = f"English fallback with placeholder ({hit})"
            if bad:
                P.append(f"L2-09 {persona}/{where}: {bad}: {a(n)[:120]}")

    @contextlib.contextmanager
    def clash_open(self, key, day, culture=None, axe=False, **ctx_kw):
        """On-Call draft of ``MAIN`` with a clash dialog up (a colleague wrote live into the staged cell); closes the dialog and discards the draft."""
        s = self.surf("oncall")
        self.duty_peer(day, "clash-" + key)
        page = s["open"](key, culture=culture, **ctx_kw)
        self.close_all(page)
        self.enter_draft(page)
        self.stage(page, s, day, self.tag("clash draft " + key), what=f"clash dialog {key}")
        self.live_write(s, day, self.tag("clash live " + key))
        if axe:
            self.clash_ctl = self.axe(page)              # the same draft page, dialog not yet open
        page.locator("#commitDraftBtn").click()
        page.wait_for_selector(".cal-clash", state="visible", timeout=15000)
        try:
            yield page
        finally:
            page.locator(".cal-clash__cancel").click()
            ui.observe(page, "() => !document.querySelector('.cal-clash')", ms=4000)
            self.leave_draft(page, "discard")

    def tour(self, persona, key, P, fallbacks, writer):
        he_key = self.hek(key)
        page, _ = self.open_shifts(persona, he_key, mode="user", culture="he-IL")
        self.scan(page, "shifts-byperson", persona, fallbacks, P)
        pencil = page.locator("th.excel-calendar__header-day .cal-annot__edit").first
        if pencil.count():
            page.locator("th.excel-calendar__header-day").first.hover()
            pencil.click()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            self.scan(page, "editor", persona, fallbacks, P)
            self.close_all(page)
        for name, opener in (("shifts-byshift", lambda: self.open_shifts(persona, he_key, mode="shift", culture="he-IL")),
                             ("chores", lambda: self.open_chores(persona, he_key, culture="he-IL", realtime=False)),
                             ("overview", lambda: self.open_overview(persona, he_key, culture="he-IL", realtime=False)),
                             ("oncall", lambda: self.open_oc(persona, he_key, day=0, culture="he-IL", realtime=False)),
                             ("team", lambda: self.open_team(persona, he_key, culture="he-IL"))):
            page = opener()[0]
            self.scan(page, name, persona, fallbacks, P)
        return page

    def case_l209(self):
        P = self._cur = self.problems["L2-09"]
        rec = self.ev["cases"].setdefault("L2-09", {})
        fallbacks = self.fallback_set()
        rec["fallbackStrings"] = len(fallbacks)
        check(P, len(fallbacks) > 50, f"L2-09: only {len(fallbacks)} known English fallback strings were collected (the lists did not load)")
        i = self.ids
        d = self.w.d(1)
        for persona in (READER, HIR):
            with Section(P, f"L2-09/tour-{persona}"):
                self.tour(persona, f"h9-{persona}", P, fallbacks, writer=False)
            self.end_he()
        with Section(P, "L2-09/writer-surfaces"):
            # notes panel + notify dialog on Dana's day, legacy details on the Overview, chip details on On-Call, the clash dialog
            nid = self.new_note(MAIN, f"shifts:{i.mol}:{i.jt}", "person", d, i.subject, "L209 note")
            page, _ = self.open_shifts(MAIN, self.hek("h9-oren"), mode="user", culture="he-IL")
            self.open_by_key(page, f"user-{i.subject}", d)
            self.scan(page, "notes-panel", MAIN, fallbacks, P)
            has_notify = self.notify_ready(page)
            if not has_notify:
                P.append(f"L2-09: no Notify button in the Hebrew notes panel: {a(page.evaluate(PANEL_TEXT_JS))}")
            if has_notify:
                self.notify_click(page)
                page.wait_for_function(DLG_JS, timeout=8000)
                self.scan(page, "notify-dialog", MAIN, fallbacks, P)
                page.locator('#js-feedback-confirm [data-action="cancel"]').click()
                page.wait_for_function("() => !document.querySelector('#js-feedback-confirm.is-open')", timeout=5000)
            self.close_panel(page)
            page, _ = self.open_overview(MAIN, "h9-oren", culture="he-IL", realtime=False)
            s = self.seed["A"]
            self.click_legacy(page, f"user-{s['uid']}", s["date"])
            page.wait_for_selector(".assignment-details", timeout=10000)
            ui.wait_fn(page, POP_LOADED_JS, timeout=10000)
            self.scan(page, "legacy-details", MAIN, fallbacks, P)
            page.keyboard.press("Escape")
            duty = self.duty_peer(6, "l209")
            page, _, _ = self.open_oc(MAIN, "h9-oren", day=0, culture="he-IL", realtime=False)
            self.click_chip(page, duty["sel"])
            self.scan(page, "chip-details", MAIN, fallbacks, P)
            self.close_all(page)
            with self.clash_open("h9c", 11, culture="he-IL") as cp:
                self.scan(cp, "clash-dialog", MAIN, fallbacks, P)
        self.end_he()
        with Section(P, "L2-09/positive-control"):
            # the detector must catch what it looks for: the SAME views in English are full of English fallback-list strings
            page, _ = self.open_shifts(MAIN, "h9-ctl", mode="user")
            page.locator("th.excel-calendar__header-day").first.hover()
            page.locator("th.excel-calendar__header-day .cal-annot__edit").first.click()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            probe = []
            self.scan(page, "english-control", "control", fallbacks, probe)
            self.close_all(page)
            rec["controlHits"] = len(probe)
            check(P, len(probe) >= 2, f"L2-09: the English control page produced only {len(probe)} fallback hit(s): the detector may be blind")
        rec["strings"] = {p: {w: len(v) for w, v in d_.items()} for p, d_ in self.strings.items()}

    def hover_legacy(self, page, row, date):
        ui.reveal_row(page, row)
        loc = page.locator(ui.cell_selector(row, date) + " .excel-calendar__note").first
        loc.scroll_into_view_if_needed()
        loc.hover()

    def click_legacy(self, page, row, date):
        ui.reveal_row(page, row)
        loc = page.locator(ui.cell_selector(row, date) + " .excel-calendar__note").first
        loc.scroll_into_view_if_needed()
        loc.click()

    def click_chip(self, page, sel):
        loc = page.locator(sel + " .excel-calendar__assignment").first
        loc.scroll_into_view_if_needed()
        loc.click()
        page.wait_for_selector(".assignment-details, .bottom-sheet--open", timeout=10000)
        ui.observe(page, "() => !!document.querySelector('.assignment-details__title') || !!document.querySelector('.bottom-sheet--open')", ms=8000)

    # ------------------------------------------------------------------------------------------------------------ L2-10
    @staticmethod
    def axe_nodes(res):
        return {v["id"]: set(v["nodes"]) for v in (res or [])}

    def axe_dialog(self, page, view, persona, tag, P, ctl, off=None, closer=None):
        """axe on the whole page with the dialog open.  Reported against the baseline of the view (the matrix oracle, ``baseline/axe_e02fd55.json``) and
        classified: a violating node that the SAME page shows without the dialog (``ctl``) or that the same dialog shows with the switch OFF (``off``)
        is page-level / pre-existing; only a node that appears with the dialog open on this build is a problem of this task.  ``closer`` closes the
        dialog afterwards and the page is measured once more: axe judges only what is in the viewport / not covered, so a page-level node that the
        dialog's own scroll brings into view must not count as the dialog's (a second control, merged with ``ctl``)."""
        with self.allow_axe(page):
            ui.inject_axe(page)
            res = page.evaluate(AXE_FULL_JS)
        if closer is not None:
            closer()
            after = self.axe(page)
            merged = {}
            for r in list(ctl or []) + list(after or []):
                merged.setdefault(r["id"], {"id": r["id"], "nodes": set()})["nodes"].update(r["nodes"])
            ctl = [{"id": k, "nodes": sorted(v["nodes"])} for k, v in merged.items()]
        base = axe_views.violation_map(baselines.load_json(os.path.join(os.path.dirname(os.path.abspath(__file__)), "baseline", "axe_e02fd55.json"))["data"])
        was = base.get(f"{persona}/{view}", {})
        ctl_n, off_n = self.axe_nodes(ctl), self.axe_nodes(off)
        vs_baseline, caused, moderate, known = [], [], [], []
        for v in res:
            nodes = [n for n in v["nodes"] if not any(k in n for k in KNOWN_AXE)]
            known += [{"rule": v["id"], "node": n} for n in v["nodes"] if any(k in n for k in KNOWN_AXE)]
            if v["id"] not in was and nodes:
                vs_baseline.append(f"NEW rule {v['id']} ({v['impact']}) on {len(nodes)} node(s)")
            elif v["id"] in was and len(nodes) > was[v["id"]]:
                vs_baseline.append(f"{v['id']} on {len(nodes)} node(s), baseline {was[v['id']]}")
            own = [n for n in nodes if n not in ctl_n.get(v["id"], ()) and n not in off_n.get(v["id"], ())]
            if own:
                msg = (f"{v['id']} ({v['impact']}) on {len(own)} node(s) that exist only with the dialog open (not on the same page without it" +
                       (", not with the switch OFF" if off is not None else "") + f"): {own[:2]}")
                # the README convention of the B3 axe sections: only a NEW serious / critical node fails; a moderate / minor one is recorded (QA-01 D-2 is the open
                # defect of the details popover's h3 heading order) and goes to the report
                (caused if v["impact"] in ("serious", "critical") else moderate).append(msg)
        self.axe_res[tag] = {"violations": {v["id"]: len(v["nodes"]) for v in res}, "baselineView": f"{persona}/{view}", "baseline": was, "deltaVsBaseline": vs_baseline,
                             "withoutDialog": {k: len(v) for k, v in ctl_n.items()}, "switchOff": None if off is None else {k: len(v) for k, v in off_n.items()},
                             "attributableToDialog": caused, "moderateRecorded": moderate, "knownB3": known,
                             "detail": {v["id"]: v["detail"] for v in res if v["id"] in ("color-contrast", "heading-order")}}
        for c in caused:
            P.append(f"L2-10 {tag}: {c}")

    def off_probe(self, kind, P):
        """The same details popover with the switch OFF (the legacy component): its axe nodes; None when the popover is not offered then."""
        s = self.seed["A"]
        try:
            if kind == "legacy":
                page, _ = self.open_overview(MAIN, "x10-off", realtime=False, regular=False, bypass_csp=True)
                self.click_legacy(page, f"user-{s['uid']}", s["date"])
                page.wait_for_selector(".assignment-details", timeout=6000)
            else:
                duty = self.duty_peer(7, "l210-off")
                page, _, _ = self.open_oc(MAIN, "x10-off", day=7, realtime=False, regular=False, bypass_csp=True)
                self.click_chip(page, duty["sel"])
            ui.observe(page, "() => !!document.querySelector('.assignment-details__title') || !!document.querySelector('.bottom-sheet--open')", ms=6000)
            return self.axe(page)
        except (PlaywrightTimeout, AssertionError) as ex:
            self.axe_res[f"off/{kind}"] = {"note": f"the details were not offered with the switch OFF: {err_text(ex)[:120]}"}
            return None

    def case_l210(self):
        P = self._cur = self.problems["L2-10"]
        i = self.ids
        d = self.w.d(1)
        s = self.seed["A"]
        off = {}
        with Section(P, "L2-10/switch-off-reference"):
            self.set_switch(False)
            try:
                off["legacy"] = self.off_probe("legacy", P)
                off["chip"] = self.off_probe("chip", P)
            finally:
                for k in [k for k in self.pages if k[1] == "x10-off"]:
                    self.drop(*k)
                self.set_switch(True)
        for lang, base_persona, cul in (("en", "moladmin_oren", None), ("he", "kabar_hir", "he-IL")):
            kw = {"bypass_csp": True}
            key = self.hek(f"x10-{lang}") if cul else f"x10-{lang}"
            with Section(P, f"L2-10/{lang}/notify"):
                if not self.note_ids_l210:
                    self.note_ids_l210.append(self.new_note(MAIN, f"shifts:{i.mol}:{i.jt}", "person", d, i.subject, "L210 note"))
                page, _ = self.open_shifts(MAIN, key, mode="user", culture=cul, **kw)
                ctl = self.axe(page)
                self.open_by_key(page, f"user-{i.subject}", d)
                check(P, self.notify_ready(page), f"L2-10 {lang}: no Notify button in the panel")
                self.notify_click(page)
                page.wait_for_function(DLG_JS, timeout=8000)
                def close_notify(page=page):
                    page.locator('#js-feedback-confirm [data-action="cancel"]').click()
                    page.wait_for_function("() => !document.querySelector('#js-feedback-confirm.is-open')", timeout=5000)
                    self.close_panel(page)
                self.axe_dialog(page, "shifts_byperson", base_persona, f"{lang}/notify-dialog", P, ctl, closer=close_notify)
            with Section(P, f"L2-10/{lang}/legacy-details"):
                page, _ = self.open_overview(MAIN, key, culture=cul, realtime=False, **kw)
                self.hover_legacy(page, f"user-{s['uid']}", s["date"])         # the pointer stays on the note after the click: the control gets the same hover state
                ctl = self.axe(page)
                self.click_legacy(page, f"user-{s['uid']}", s["date"])
                page.wait_for_selector(".assignment-details", timeout=10000)
                ui.wait_fn(page, POP_LOADED_JS, timeout=10000)
                self.axe_dialog(page, "overview", base_persona, f"{lang}/legacy-details", P, ctl, off.get("legacy"), closer=lambda: page.keyboard.press("Escape"))
            with Section(P, f"L2-10/{lang}/chip-details"):
                duty = self.duty_peer(7, "l210-" + lang)
                page, _, _ = self.open_oc(MAIN, key, day=7, culture=cul, realtime=False, **kw)
                page.locator(duty["sel"] + " .excel-calendar__assignment").first.hover()
                ctl = self.axe(page)
                self.click_chip(page, duty["sel"])
                self.axe_dialog(page, "oncall", base_persona, f"{lang}/chip-details", P, ctl, off.get("chip"))
                self.close_all(page)
            with Section(P, f"L2-10/{lang}/clash"):
                with self.clash_open(f"x10c-{lang}", 12 if lang == "en" else 13, culture=cul, axe=True, **kw) as cp:
                    self.axe_dialog(cp, "oncall", base_persona, f"{lang}/clash-dialog", P, ctl=self.clash_ctl)
            self.end_he()
        with Section(P, "L2-10/employee"):
            page, _ = self.open_overview(READER, "x10-emp", realtime=False, bypass_csp=True)
            self.hover_legacy(page, f"user-{s['uid']}", s["date"])
            ctl = self.axe(page)
            self.click_legacy(page, f"user-{s['uid']}", s["date"])
            page.wait_for_selector(".assignment-details", timeout=10000)
            ui.wait_fn(page, POP_LOADED_JS, timeout=10000)
            self.axe_dialog(page, "overview", "moladmin_oren", "emp/legacy-details", P, ctl, off.get("legacy"), closer=lambda: page.keyboard.press("Escape"))
            duty = self.duty_peer(7, "l210-emp")
            page, _, _ = self.open_oc(READER, "x10-emp", day=7, realtime=False, bypass_csp=True)
            page.locator(duty["sel"] + " .excel-calendar__assignment").first.hover()
            ctl = self.axe(page)
            self.click_chip(page, duty["sel"])
            self.axe_dialog(page, "oncall", "moladmin_oren", "emp/chip-details", P, ctl, off.get("chip"))
            self.close_all(page)
        self.ev["cases"].setdefault("L2-10", {})["axe"] = self.axe_res

    # ------------------------------------------------------------------------------------------------------------ clean-up
    def remove_l2_fixtures(self):
        label, f = self.label, self.fl2
        out = {}
        out["textEntries"] = db.fixture_write("DELETE FROM CalendarTextEntries WHERE Id > ?", (f["CalendarTextEntries"],), label=label)[0]
        out["assignments"] = db.fixture_write("DELETE FROM ShiftAssignments WHERE Id > ?", (f["ShiftAssignments"],), label=label)[0]
        out["instances"] = db.fixture_write("DELETE FROM ShiftInstances WHERE Id > ?", (f["ShiftInstances"],), label=label)[0]
        out["timeOff"] = db.fixture_write("DELETE FROM TimeOffRequests WHERE Id > ?", (f["TimeOffRequests"],), label=label)[0]
        out["chores"] = db.fixture_write("DELETE FROM Chores WHERE Id > ?", (f["Chores"],), label=label)[0]
        self.ev["cleanupL2"] = out
        left = self.remove_b3_fixtures()
        left.update({"textEntries": db.count("CalendarTextEntries", "Id > ?", (f["CalendarTextEntries"],)), "assignments": db.count("ShiftAssignments", "Id > ?", (f["ShiftAssignments"],)),
                     "instances": db.count("ShiftInstances", "Id > ?", (f["ShiftInstances"],)), "timeOff": db.count("TimeOffRequests", "Id > ?", (f["TimeOffRequests"],)),
                     "choresAll": db.count("Chores", "Id > ?", (f["Chores"],))})
        return left


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity(__file__))
    here = os.path.dirname(os.path.abspath(__file__))
    ev["kitSha256"] = {n: hashlib.sha256(open(os.path.join(here, n), "rb").read()).hexdigest() for n in ("ch_kit.py", "b2_kit.py", "test_b3_oncall_touch.py", "test_ch_chores.py")}
    by_lower = {c.lower(): c for c in L2_CASES}
    wanted = [by_lower.get(c.strip().lower(), c.strip()) for c in (ctx.args.get("cases") or ",".join(L2_CASES)).split(",") if c.strip()]
    bad = [c for c in wanted if c not in L2_CASES]
    if bad:
        raise common.ConfigError(f"--arg cases={ctx.args.get('cases')}: unknown case(s) {bad}; known: {list(L2_CASES)}")
    partial = set(wanted) != set(L2_CASES)
    ev["casesRequested"], ev["partialRun"] = wanted, partial
    r.initial_switch = r.switch_row()
    ev["initialSwitch"] = r.initial_switch
    before = after = leftovers = None
    timing = {}
    try:
        with Section(r.problems["setup"], "setup"):
            before = db.table_digests(L2_TABLES)
            ev["window"] = r.w.record()
            busy = db.q("SELECT Date FROM OnDuties WHERE Date >= ? AND Date <= ? AND CanceledAt IS NULL", (r.w.d(0), r.w.d(13)))
            check(r.problems["setup"], not busy, f"setup: the window already holds on-duty rows {busy[:3]}")
            if r.switch_row():
                r.set_switch(False)
            r.switch_on = False
            r.seed_legacy("A", r.ids.subject, r.w.d(1), "LEG-A")             # legacy C notes need the switch OFF
            r.seed_legacy("B", r.ids.subject2, r.w.d(2), "PEER-B")
            r.set_switch(True)
            r.switch_on = True
        for c in wanted:
            t0 = time.monotonic()
            with Section(r.problems[c], f"{c}/case"):
                getattr(r, "case_" + c.lower().replace("-", ""))()
            timing[c] = round(time.monotonic() - t0, 1)
    finally:
        ev["timingSeconds"] = timing
        for k in list(r.pages):
            r.drop(*k)
        try:
            if r.initial_switch is not None and r.switch_row() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
            elif r.initial_switch is None and r.switch_row():
                r.set_switch(False)
        except Exception as ex:  # noqa: BLE001 - recorded: the cleanup must still run
            r.problems["setup"].append(f"the switch was not put back to {r.initial_switch}: {err_text(ex)}")
        try:
            leftovers = r.remove_l2_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err_text(ex)}
        try:
            r.restore_languages()
        except Exception as ex:  # noqa: BLE001 - recorded
            r.problems["setup"].append(f"the language restore failed: {err_text(ex)}")
        after = db.table_digests(L2_TABLES)
        ev["finalSwitch"] = r.switch_row()
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    ev["mailsAfterFloor"] = len(b3.sink_rows(r.mail_out, r.mail_floor))
    ev["axeResults"] = r.axe_res
    ev["annotationStrings"] = r.strings
    ev["l2"] = r.l2
    cases = {}
    for case in ("setup",) + L2_CASES:
        probs = r.problems[case]
        ran = case == "setup" or case in wanted
        cases[case] = {"result": ("PASS" if not probs else "FAIL") if ran else "NOT RUN", "problems": probs}
    for c, v in cases.items():
        r.ev["cases"].setdefault(c, {}).update(v)
    problems = [p for c, probs in r.problems.items() for p in probs]
    if r.page_errors:
        problems.append(f"uncaught page errors: {r.page_errors[:5]}")
    if r.dialogs:
        problems.append(f"native dialogs opened: {r.dialogs[:5]}")
    if r.console_errors:
        problems.append(f"console errors: {r.console_errors[:5]}")
    if r.unexpected:
        problems.append(f"unexpected failed requests ({len(r.unexpected)}): {r.unexpected[:6]}")
    if r.csp:
        problems.append(f"CSP reports: {r.csp[:3]}")
    if leftovers and "cleanupFailed" in leftovers:
        problems.append(f"the cleanup itself failed: {leftovers['cleanupFailed']}")
    elif leftovers and any(v for k, v in leftovers.items() if isinstance(v, int) and k != "unlabelledNotes"):
        problems.append(f"cleanup left fixtures behind: {leftovers}")
    if diff:
        problems.append(f"the DB digest of the touched tables differs after the clean-up: {diff}")
    if r.initial_switch is not None and r.switch_row() != r.initial_switch:
        problems.append(f"the switch is {r.switch_row()}, it was {r.initial_switch} when the run started")
    for persona, rec in (ev.get("languages") or {}).items():
        if rec.get("error") or rec.get("after") != rec.get("target"):
            problems.append(f"the stored language of {persona} is {rec.get('after')}, expected {rec.get('target')} ({rec.get('error', '')})")
    if partial:
        problems.append(f"PARTIAL RUN ({wanted}): a development run, not a verdict")
    ev["problems"] = problems
    ev["pageErrors"], ev["dialogs"], ev["consoleErrors"] = r.page_errors, r.dialogs, r.console_errors
    ev["unexpectedFailures"] = r.unexpected
    ev["deliberateFailures"] = {f"{m} {p} {s}": n for (m, p, s), n in r.deliberate.items()}
    ev["rateLimited429"] = r.rate_limited
    ctx.save("evidence", ev)
    sha7 = (ctx.cfg.build_sha or "unknown")[:7]
    summary = {c: v["result"] for c, v in cases.items()}
    assert not problems, f"{len(problems)} problem(s) on build {sha7} (cases: " + ", ".join(f"{c}={s}" for c, s in summary.items()) + "):\n  - " + "\n  - ".join(problems[:150])
    return {"build": sha7, "cases": summary, "cleanup": leftovers}
