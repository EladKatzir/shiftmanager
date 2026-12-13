"""CH-B - phase B browser proof of CH-01 (Chores annotation entry points, C17 filter rule, R93 molecule) and CH-02 (Chores refreshes in place through
``CalendarEditGuard`` instead of reloading).  Feature switch ``FF_CALENDAR_ANNOTATIONS``.

Always on (the switch changes nothing): C17 - the Chores search runs on the shared row-visibility rule (finds people past the lazy window, day cells of
matching rows stay displayed, Clear restores the window); R93 - the Chores molecule is the ACTIVE desk's (a switched member sees the resolver desk's molecule).
Switch ON only: CH-01 entry points; CH-02 in-place refresh.  Switch OFF: today's page (the CH-02 baseline: GetChoresData, then ``location.reload()``).

The peer event.  A ``ChoreChanged`` realtime event is sent by ONE writer in the app: a Draft Mode COMMIT on Chores (``DraftChoreService`` -> group
``chores-{molecule}``); ``QuickAddChore`` / ``DeleteChore`` publish nothing.  So the "peer" is a real second session (``assigner_oren``, parked on the reload-free
Shifts page) that enters a Chores draft, stages one chore and commits it through the app's own handlers; the commit answer names the notified group.

Cases (shared plumbing in ``ch_kit.py``; ``--arg cases=CH01,CH02a`` runs a subset, a subset is a development run, not a verdict):

* ``CH01``  - entry points: Regular click on own / colleague / any row (CanEdit) opens the Free Text editor or Add note per R112, silently; Free Text mode on a
  colleague's cell = hint toast + Add note; Enter -> sheet, ``+`` -> sheet, F2 / Shift+F2, a drag opens nothing, Quick Entry mode unchanged; Quick Entry offered only
  to CanEdit; a date outside the write window = hint only; touch (412 px): tap -> full-screen editor / notes page, ``+`` -> sheet; he-IL.
* ``C17on`` / ``C17off`` - the filter rule on Chores, in both switch states.
* ``R93on`` / ``R93off`` - the switched member (group1: desk 1 -> desk 6 of the other molecule) sees the active desk's molecule, scope and realtime group; the
  same-molecule control and a forged cookie change nothing.
* ``CH02a`` dirty Free Text editor, ``CH02b`` non-empty Quick Entry input, ``CH02c`` dirty notes composer survive a peer event (no GetChoresData, no grid fetch,
  navigation type unchanged, text and caret kept, one in-place replay after it closes); ``CH02d`` an empty open Quick Entry input survives the swap and still works;
  ``CH02e`` burst -> one in flight + one trailing; ``CH02f`` failed fetch -> reload only when nothing is dirty; ``CH02g`` after a swap filter / lazy window / chips /
  Quick Entry still work; ``CH02h`` switch OFF -> the reload baseline (and the legacy open-Quick-Entry skip).

Run: ``run_e2e.py --lane N --only "test_ch_chores*" [--arg cases=...]`` (opt-in; needs the switch row to be flippable through the Owner page).  Fixtures: peer chores
(committed drafts), the draft sessions / chore cells of the peer, chores made through Quick Entry, stored mode preferences; the clean-up removes them by label / id floor
(children first) and the digest of the annotation tables, Chores, DraftSessions, DraftChoreCells and UserCalendarModePreferences must equal its start value.
Messages hold ASCII only (the console is not UTF-8).
"""
import hashlib
import os
import time

import common
import db
import test_ud_05_filter_collapse_lazy as ud05
import ui
from ch_kit import ANY_OPEN_JS, CH_CASES, CHIP_JS, DOC_JS, GUARD_DEFERRED_JS, MODES_JS, MOLECULE_JS, ChBase, PageFetchRoute, err_text
from probe_kit import check, has_hebrew
from test_leg01_legacy_day_notes import DESK_JS
from ui04_kit import TABLES, Section, identity

TAGS = ("ch-01", "ch-02", "chores", "annotations", "refresh")
DEFAULT = False

MAIN, ASSIGNER, DOER, NOWRITE, ORACLE = "moladmin_oren", "assigner_oren", "alhut1_tzafona", "emp_tz_text", "moladmin_ella"
CH_TABLES = TABLES + ["Chores", "DraftSessions", "DraftChoreCells", "UserCalendarModePreferences"]
PHONE = {"viewport": {"width": 412, "height": 915}, "has_touch": True, "is_mobile": True}
EDITOR_JS = r"""() => { const t = document.querySelector('.cal-ft-editor .cal-ft-editor__input'); return t ? { value: t.value, start: t.selectionStart, end: t.selectionEnd, focused: document.activeElement === t } : null; }"""
NOTE_JS = r"""() => { const t = document.getElementById('calNoteText'); return t ? { value: t.value, focused: document.activeElement === t } : null; }"""
QE_JS = r"""() => { const i = document.querySelector('input.quick-entry-input'); return i ? { value: i.value, focused: document.activeElement === i, inGrid: !!i.closest('.excel-calendar') } : null; }"""
RELOADED_JS = "(o) => performance.timeOrigin !== o"
DAYCELLS_JS = r"""() => { const hdr = document.querySelectorAll('th.excel-calendar__header-day').length; const bad = [];
  document.querySelectorAll('tbody tr[data-row-id]').forEach(tr => { if (getComputedStyle(tr).display === 'none') return;
    const cells = Array.from(tr.querySelectorAll('td.excel-calendar__cell[data-date]')); const hidden = cells.filter(c => getComputedStyle(c).display === 'none').length;
    if (cells.length !== hdr || hidden) bad.push(tr.getAttribute('data-row-id') + ':' + cells.length + '/' + hidden); });
  return { header: hdr, bad: bad }; }"""
TOKEN_JS = r"""() => { const t = document.getElementById('filterSearchInput'); return t ? t.value : null; }"""


class Run(ChBase):
    _ella = set()

    # ------------------------------------------------------------------------------------------------------------ small helpers
    def press(self, page, row, date):
        ui.click_cell_body(page, row, date)

    def open_state(self, page, ms=1500):
        """Something of the annotation layer is open right now (bounded wait for it to show up)."""
        return ui.observe(page, ANY_OPEN_JS, ms=ms)

    def nothing_opens(self, page, ms=1500):
        return not ui.observe(page, ANY_OPEN_JS, ms=ms)

    def wait_editor(self, page):
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)

    def wait_composer(self, page):
        page.wait_for_selector("#calNoteText", timeout=8000)

    def quiet(self, page, label, st, problems, toasts=False):
        """Nothing but what the case expects is open: no sheet, legacy note modal, Quick Entry input, details popover (and no toast unless ``toasts``)."""
        check(problems, not st["sheets"], f"{label}: a bottom sheet opened {st['sheets']}")
        check(problems, not st["noteModal"], f"{label}: the legacy note modal opened")
        check(problems, not st["qe"], f"{label}: a Quick Entry input opened")
        check(problems, not st["details"], f"{label}: the details popover opened")
        if not toasts:
            check(problems, not st["toasts"], f"{label}: a toast was shown {[ascii(t) for t in st['toasts']]}")

    def cell_pt(self, page, row, date):
        ui.reveal_row(page, row)
        pt = page.evaluate(ui.FIND_BODY_POINT_JS, [row, date])
        if not pt.get("found") or pt.get("x") is None:
            raise AssertionError(f"no free point in {row} {date}: {pt}; open now: {self.state(page)}")
        return pt

    def tap(self, page, row, date):
        pt = self.cell_pt(page, row, date)
        page.touchscreen.tap(pt["x"], pt["y"])

    def hint_in(self, st, text):
        return any(text in t for t in st["toasts"])

    # ------------------------------------------------------------------------------------------------------------ CH01
    def case_ch01(self):
        P = self.problems["CH01"]
        en, he = self.en["FreeText_ReadOnlyHint"], self.he["FreeText_ReadOnlyHint"]
        own, d1, d2, d3 = self.own, self.w.d(2), self.w.d(3), self.w.d(4)
        rec = self.ev["cases"].setdefault("CH01", {})

        with Section(P, "CH01/employee-click"):
            page, net = self.open_chores(DOER, "e1", realtime=False)
            coll = self.coll
            rec["rows"] = {"own": own, "coll": coll}
            modes = page.evaluate(MODES_JS)
            rec["employeeModes"] = modes
            check(P, modes["options"] == ["regular", "freeText"], f"employee: the mode selector offers {modes['options']}, expected regular + freeText (no Quick Entry: R112)")
            check(P, not modes["qeActive"], "employee: Quick Entry is active")
            self.press(page, own, d1)
            self.wait_editor(page)
            st = self.state(page)
            ed = page.evaluate(EDITOR_JS)
            check(P, st["editor"] is not None and bool(st["editor"]["where"]), f"employee click on the OWN cell: no Free Text editor with a location line: {st['editor']}")
            check(P, ed is not None and ed["focused"], "employee click on the OWN cell: the editor's text box is not focused")
            check(P, not st["aside"] and not st["composer"], "employee click on the OWN cell: the notes panel opened as well")
            self.quiet(page, "employee click on the OWN cell", st, P)
            check(P, self.close_all(page), "employee: the editor did not close on Escape")

            self.press(page, coll, d2)
            self.wait_composer(page)
            st = self.state(page)
            check(P, st["editor"] is None, "employee click on a COLLEAGUE's cell: the Free Text editor opened")
            check(P, st["aside"] and st["composer"], f"employee click on a colleague's cell: no Add note composer ({st['aside']}/{st['composer']})")
            check(P, page.evaluate("() => document.activeElement === document.getElementById('calNoteText')"), "employee click on a colleague's cell: the composer is not focused")
            self.quiet(page, "employee click on a colleague's cell (Regular: silent)", st, P)
            check(P, self.close_all(page), "employee: the composer did not close on Escape")

            self.select_mode(page, "freeText")
            self.press(page, coll, d3)
            self.wait_composer(page)
            st = self.state(page)
            check(P, self.hint_in(st, en), f"employee, Free Text mode, colleague's cell: no hint toast {en!r}: {[ascii(t) for t in st['toasts']]}")
            check(P, st["aside"] and st["composer"] and st["editor"] is None, "employee, Free Text mode, colleague's cell: Add note did not open (alone)")
            self.close_all(page)
            self.select_mode(page, "regular")

        with Section(P, "CH01/window"):
            page = self.pages[(DOER, "e1")][1]
            far = "2029-01-07"
            self.open_chores(DOER, "e1", start=far, realtime=False)
            day = page.evaluate("() => document.querySelector('th.excel-calendar__header-day').getAttribute('data-date')")
            attrs = page.evaluate("() => { const g = document.querySelector('.excel-calendar'); return [g.getAttribute('data-annotation-write-from'), g.getAttribute('data-annotation-write-to')]; }")
            rec["writeWindow"] = attrs
            check(P, bool(attrs[1]) and attrs[1] < day, f"{day} is not outside the write window {attrs}: the case cannot prove 'hint only'")
            for who, row in (("OWN", own), ("COLLEAGUE", self.coll)):
                self.open_chores(DOER, "e1", start=far, realtime=False)        # a fresh document each time: the toast of the first press must not stand in for the second
                self.press(page, row, day)
                ui.observe(page, "() => document.querySelectorAll('.toast').length > 0", ms=4000)
                st = self.state(page)
                check(P, self.hint_in(st, en), f"outside the write window ({who} cell): no hint toast")
                check(P, st["editor"] is None and not st["aside"] and not st["composer"], f"outside the write window ({who} cell): an editor or notes panel opened")
                self.quiet(page, f"outside the write window ({who})", st, P, toasts=True)

        with Section(P, "CH01/drag"):
            page, net = self.open_chores(MAIN, "o0", realtime=False)
            try:
                p1, p2 = self.cell_pt(page, self.coll, self.w.d(5)), self.cell_pt(page, self.coll, self.w.d(6))
            except AssertionError as ex:
                self.limit(f"CH01: the drag across two cells was NOT exercised (no free point to press): {err_text(ex)[:200]}")
                rec["dragExercised"] = False
            else:
                page.mouse.move(p1["x"], p1["y"])
                page.mouse.down()
                page.mouse.move(p2["x"], p2["y"], steps=8)
                page.mouse.up()
                rec["dragExercised"] = True
                check(P, self.nothing_opens(page), f"a drag across two cells opened something: {self.state(page)}")

        with Section(P, "CH01/assigner-keys"):
            page, net = self.open_chores(MAIN, "o1", realtime=False)
            coll = self.coll
            modes = page.evaluate(MODES_JS)
            rec["canEditModes"] = modes
            check(P, modes["options"] == ["regular", "quickEntry", "freeText"], f"CanEdit: the mode selector offers {modes['options']}, expected regular + quickEntry + freeText")
            self.press(page, coll, d1)
            self.wait_editor(page)
            st = self.state(page)
            check(P, st["editor"] is not None and not st["aside"], f"CanEdit click on ANY row: no Free Text editor (alone): {st['editor']}")
            self.quiet(page, "CanEdit click", st, P)
            self.close_all(page)
            sel = ui.cell_selector(coll, d2)
            ui.reveal_row(page, coll)
            page.focus(sel)
            page.keyboard.press("Enter")
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
            st = self.state(page)
            check(P, st["editor"] is None and not st["aside"], "Enter on a focused cell: the editor / notes opened next to the sheet")
            self.close_all(page)
            page.focus(sel)
            page.keyboard.press("F2")
            self.wait_editor(page)
            check(P, self.state(page)["sheets"] == [], "F2: a sheet opened next to the editor")
            self.close_all(page)
            page.focus(sel)
            page.keyboard.press("Shift+F2")
            self.wait_composer(page)
            st = self.state(page)
            check(P, st["editor"] is None and st["aside"], "Shift+F2: Add note did not open (alone)")
            self.close_all(page)
            # the + button keeps the sheet
            page.hover(sel)
            btn = page.locator(sel + " .excel-calendar__add-btn")
            check(P, btn.count() > 0, "the + button of a cell is missing")
            if btn.count():
                btn.first.click()
                page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
                st = self.state(page)
                check(P, st["editor"] is None and not st["aside"], "+ button: the editor / notes opened next to the sheet")
                self.close_all(page)
            # Quick Entry mode: unchanged (an input, no editor)
            self.select_mode(page, "quickEntry")
            self.press(page, coll, d2)
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            st = self.state(page)
            check(P, st["editor"] is None and not st["aside"] and not st["sheets"], "Quick Entry mode click: the editor / notes / a sheet opened next to the input")
            self.close_all(page)
            self.select_mode(page, "regular")

        with Section(P, "CH01/assigner-and-note-writer"):
            page, net = self.open_chores(ASSIGNER, "a1", realtime=False)
            self.press(page, self.coll, d1)
            self.wait_editor(page)
            check(P, self.state(page)["editor"] is not None, "assigner click on any row: no Free Text editor")
            self.close_all(page)
            page, net = self.open_chores(NOWRITE, "n1", realtime=False)
            modes = page.evaluate(MODES_JS)
            rec["noWriteModes"] = modes
            check(P, modes["options"] == ["regular"], f"a note writer without CanEdit: the mode selector offers {modes['options']}, expected regular only")
            self.press(page, self.coll, d1)
            self.wait_composer(page)
            st = self.state(page)
            check(P, st["editor"] is None and st["aside"] and st["composer"], "note writer click: Add note did not open (alone)")
            self.quiet(page, "note writer click", st, P)
            check(P, not page.evaluate(MODES_JS)["qeActive"], "note writer: Quick Entry is active")
            self.close_all(page)

        with Section(P, "CH01/touch"):
            page, net = self.open_chores(DOER, "t1", realtime=False, **PHONE)
            self.tap(page, own, d1)
            self.wait_editor(page)
            st = self.state(page)
            check(P, st["editor"] is not None and st["editor"]["fullscreen"], f"touch, own cell: no full-screen editor: {st['editor']}")
            self.quiet(page, "touch tap on the OWN cell", st, P)
            self.close_all(page)
            self.tap(page, self.coll, d1)
            page.wait_for_url("**/Calendar/Notes**", timeout=10000)
            self.wait_composer(page)
            st = self.state(page)
            check(P, st["notesPage"] and st["composer"] and st["editor"] is None, f"touch, colleague's cell: the notes page with the composer did not open: {st['path']}")
            self.quiet(page, "touch tap on a colleague's cell", st, P)
            page, net = self.open_chores(MAIN, "t2", realtime=False, **PHONE)
            self.tap(page, self.coll, d2)
            self.wait_editor(page)
            st = self.state(page)
            check(P, st["editor"] is not None and st["editor"]["fullscreen"] and not st["sheets"], f"touch, CanEdit tap: no full-screen editor (alone): {st['editor']}")
            self.close_all(page)
            sel = ui.cell_selector(self.coll, d3)
            ui.reveal_row(page, self.coll)
            btn = page.locator(sel + " .excel-calendar__add-btn").first
            check(P, btn.count() > 0 and btn.is_visible(), "touch: the + button is not reachable")
            btn.tap()
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
            st = self.state(page)
            check(P, st["editor"] is None and not st["aside"], "touch + tap: the editor / notes opened next to the sheet")
            self.close_all(page)

        with Section(P, "CH01/he-IL"):
            page, net = self.open_chores(DOER, "he", culture="he-IL", realtime=False)
            check(P, page.evaluate("() => document.documentElement.dir") == "rtl", "he-IL: the page is not RTL")
            self.select_mode(page, "freeText")
            self.press(page, self.coll, d2)
            self.wait_composer(page)
            st = self.state(page)
            check(P, self.hint_in(st, he), f"he-IL: Free Text mode, colleague's cell: no Hebrew hint {ascii(he)}: {[ascii(t) for t in st['toasts']]}")
            check(P, st["aside"] and st["composer"], "he-IL: Add note did not open")
            self.close_all(page)
            self.select_mode(page, "regular")
            self.press(page, own, d3)
            self.wait_editor(page)
            st = self.state(page)
            check(P, st["editor"] is not None and has_hebrew(st["editor"]["where"]), f"he-IL: the editor's location line has no Hebrew: {ascii((st['editor'] or {}).get('where'))}")
            self.close_all(page)

    # ------------------------------------------------------------------------------------------------------------ C17
    def pick_token(self, st):
        """A search text that matches a lazy row and a reached row but not every row (3-5 letter pieces of the row labels)."""
        import re
        words = set()
        for r in st["rows"]:
            for w in re.split(r"\W+", r["label"]):
                for n in (3, 4, 5):
                    words.update(w[i:i + n] for i in range(len(w) - n + 1))
        best = None
        for t in sorted(words):
            m = [r for r in st["rows"] if t in r["label"] or t in r["names"]]
            if not m or len(m) == len(st["rows"]) or not any(r["lazy"] for r in m) or all(r["lazy"] for r in m):
                continue
            if best is None or (len(m) >= 3 and len(m) < best[0]) or (best[0] < 3 and len(m) > best[0]):
                best = (len(m), t)
        return best[1] if best else None

    def filter_apply(self, page, text):
        page.locator('button[onclick="openFilterModal()"]').click()
        page.wait_for_function(ud05.MODAL_OPEN_JS)
        check(self._cur, page.evaluate(TOKEN_JS) == "", "the filter box is not emptied when the dialog opens")
        page.locator("#filterSearchInput").fill(text)
        page.locator("#filterModal .cal-filter-modal__footer .btn-primary").click()
        page.wait_for_function(ud05.MODAL_CLOSED_JS)
        ud05.settle(page)

    def filter_clear(self, page):
        page.locator('button[onclick="openFilterModal()"]').click()
        page.wait_for_function(ud05.MODAL_OPEN_JS)
        page.locator("#filterModal .cal-filter-modal__footer .btn-ghost").click()
        page.wait_for_function(ud05.MODAL_CLOSED_JS)
        ud05.settle(page)

    def case_c17(self, tag):
        P = self._cur = self.problems[tag]
        rec = self.ev["cases"].setdefault(tag, {})
        with Section(P, f"{tag}/filter"):
            page, net = self.open_chores(MAIN, "c17", realtime=False)
            st0 = ud05.snap(page)
            lazy0 = [r["id"] for r in st0["rows"] if r["lazy"]]
            check(P, len(st0["rows"]) > 60 and lazy0, f"{tag}: the view has {len(st0['rows'])} rows, {len(lazy0)} lazy: not enough to prove the lazy window")
            ud05.verify5(P, f"{tag}/initial", st0, "", set(), set())
            token = self.pick_token(st0)
            rec["token"] = ascii(token)
            if not check(P, token is not None, f"{tag}: no search text matches both a lazy and a reached row"):
                return
            self.filter_apply(page, token)
            st1 = ud05.snap(page)
            ud05.verify5(P, f"{tag}/search", st1, token, set(), set())
            shown1 = [r["id"] for r in st1["rows"] if r["shown"]]
            found_lazy = [i for i in shown1 if i in lazy0]
            check(P, bool(found_lazy), f"{tag}: the search shows no row past the lazy window (shown {len(shown1)}, lazy before {len(lazy0)})")
            dc = page.evaluate(DAYCELLS_JS)
            check(P, not dc["bad"] and dc["header"] > 0, f"{tag}: day cells of shown rows are hidden or missing {dc['bad'][:4]} (header days {dc['header']})")
            rec["search"] = {"shown": len(shown1), "foundPastWindow": len(found_lazy), "dayCellsBad": dc["bad"]}
            ud05.refresh_grid(page)
            st2 = ud05.snap(page)
            ud05.verify5(P, f"{tag}/after-swap", st2, token, set(), set())
            check(P, [r["id"] for r in st2["rows"] if r["shown"]] == shown1, f"{tag}: the filter result changed across an in-place grid swap")
            page.locator('button[onclick="openFilterModal()"]').click()
            page.wait_for_function(ud05.MODAL_OPEN_JS)
            check(P, page.evaluate(TOKEN_JS) == "", f"{tag}: the box was not emptied on reopening")
            page.evaluate("() => closeFilterModal()")
            page.wait_for_function(ud05.MODAL_CLOSED_JS)
            ud05.verify5(P, f"{tag}/reopened-and-closed", ud05.snap(page), token, set(), set())
            self.filter_clear(page)
            st3 = ud05.snap(page)
            ud05.verify5(P, f"{tag}/cleared", st3, "", set(), set())
            check(P, [r["id"] for r in st3["rows"] if r["lazy"]] == lazy0, f"{tag}: Clear did not restore the lazy window ({len(lazy0)} rows)")
            check(P, bool(st3["loading"] and st3["loading"]["shown"]), f"{tag}: Clear did not restore the 'N more rows' row")
            rec["cleared"] = ud05.slim5(st3)

    # ------------------------------------------------------------------------------------------------------------ R93
    def case_r93(self, tag, on):
        P = self.problems[tag]
        rec = self.ev["cases"].setdefault(tag, {})
        desk6 = db.scalar("SELECT Id FROM Companies WHERE Name = 'Hitazmut' AND MoleculeId = ?", (self.ids.mol2,))
        with Section(P, f"{tag}/oracle"):
            check(P, db.scalar("SELECT MoleculeId FROM Companies WHERE Id = ?", (desk6,)) == self.ids.mol2, "scenario: the target desk is not in the other molecule")
            page, _ = self.open_chores(ORACLE, "ella", mol=self.ids.mol2, realtime=False)
            ella = page.evaluate(MOLECULE_JS)
            check(P, ella["molecule"] == str(self.ids.mol2) and len(ella["rows"]) > 0, f"{tag}: the molecule admin's own page is not molecule {self.ids.mol2}: {ella['molecule']}, {len(ella['rows'])} rows")
            self._ella = set(ella["rows"])
        with Section(P, f"{tag}/switched-member"):
            self.drop("group1", f"g1-{tag}")             # (no-op) the desk choice is a cookie of the context: every R93 case gets its own
            page, _ = self.open_chores("group1", f"g1-{tag}", mol=0, realtime=on, regular=False)
            home = page.evaluate(MOLECULE_JS)
            check(P, home["molecule"] == str(self.ids.mol) and home["justice"] == str(self.ids.mol), f"{tag}: group1 at home sees molecule {home['molecule']}/{home['justice']}, expected {self.ids.mol}")
            res = page.evaluate(DESK_JS, [desk6, "/My"])
            rec["deskSwitch"] = res
            ui.goto(page, self.chores_url(mol=0))
            if on:
                ui.wait_realtime(page)
            sw = page.evaluate(MOLECULE_JS)
            rec["switched"] = {k: (v if k != "rows" else len(v)) for k, v in sw.items()}
            check(P, sw["molecule"] == str(self.ids.mol2), f"{tag}: after switching to desk {desk6} the molecule picker reads {sw['molecule']}, expected {self.ids.mol2}")
            check(P, sw["justice"] == str(self.ids.mol2), f"{tag}: the page's molecule id is {sw['justice']}, expected {self.ids.mol2}")
            check(P, set(sw["rows"]) == self._ella and len(sw["rows"]) > 0,
                  f"{tag}: the switched member's rows ({len(sw['rows'])}) are not the molecule admin's ({len(self._ella)})")
            check(P, not (set(sw["rows"]) - self._ella), f"{tag}: rows of another molecule are shown")
            if on:
                check(P, sw["scope"] == f"chores:{self.ids.mol2}", f"{tag}: the annotation scope is {sw['scope']}, expected chores:{self.ids.mol2}")
                check(P, sw["group"] == f"chores-{self.ids.mol2}" and sw["connection"] == "connected", f"{tag}: the realtime group is {sw['group']} ({sw['connection']}), expected chores-{self.ids.mol2}")
            else:
                self.limit(f"{tag}: switch OFF, switched member: realtime group is {sw['group']!r} ({sw['connection']}); the legacy hub rule uses the claim desk (review-CH-01 I-1, known) - recorded, not asserted")
        with Section(P, f"{tag}/same-molecule-control"):
            page, _ = self.open_chores("mil1", "m1", mol=0, realtime=False, regular=False)
            before = page.evaluate(MOLECULE_JS)
            res = page.evaluate(DESK_JS, [self.ids.desk2, "/My"])
            ui.goto(page, self.chores_url(mol=0))
            after = page.evaluate(MOLECULE_JS)
            check(P, before["molecule"] == after["molecule"] == str(self.ids.mol) and before["rows"] == after["rows"],
                  f"{tag}: a switch to another desk of the SAME molecule changed the page: {before['molecule']}->{after['molecule']}, rows {len(before['rows'])}->{len(after['rows'])} ({res})")
        with Section(P, f"{tag}/forged-cookie"):
            page, _ = self.open_chores(NOWRITE, "f1", mol=0, realtime=False, regular=False)
            home = page.evaluate(MOLECULE_JS)
            self.context_of(NOWRITE, "f1").add_cookies([{"name": "member_selected_company", "value": str(desk6), "url": ui.base()}])
            ui.goto(page, self.chores_url(mol=0))
            forged = page.evaluate(MOLECULE_JS)
            check(P, forged["molecule"] == home["molecule"] == str(self.ids.mol) and forged["rows"] == home["rows"] and forged["options"] == home["options"],
                  f"{tag}: a forged desk cookie of a non-member changed the page: molecule {home['molecule']}->{forged['molecule']}, rows {len(home['rows'])}->{len(forged['rows'])}")

    # ------------------------------------------------------------------------------------------------------------ CH02 helpers
    def fresh_s2(self, key="s2", **kw):
        page, net = self.open_chores(MAIN, key, **kw)
        self.close_all(page)
        return page, net

    def arrival(self, page, origin, problems, what):
        """The peer event reached the page (its refreshCalendarData ran, or the document is a new one)."""
        return check(problems, self.wait_event(page, origin), f"{what}: the peer's event never reached the page (refreshCalendarData did not run in 10 s)")

    def untouched(self, page, net, mark, origin, problems, what, nav="navigate", grids=0):
        """No reload, no new document, no GetChoresData, no grid fetch: the page lived through the event untouched."""
        reloaded = ui.observe(page, RELOADED_JS, arg=origin, ms=2000)
        since = net.since(mark)
        check(problems, not reloaded and ui.doc_origin(page) == origin, f"{what}: the page loaded a new document")
        check(problems, since["navs"] == 0 and since["doc"] == 0, f"{what}: navigations {since['navs']}, document requests {since['doc']}")
        check(problems, since["chdata"] == 0, f"{what}: GetChoresData was requested {since['chdata']} time(s)")
        check(problems, since["grid"] == grids, f"{what}: {since['grid']} in-place grid fetch(es) while an input held text, expected {grids}")
        if not reloaded:
            check(problems, page.evaluate(DOC_JS)["nav"] == nav, f"{what}: navigation type is {page.evaluate(DOC_JS)['nav']!r}, expected {nav!r}")
        return since

    def replayed(self, page, net, mark, origin, ev, problems, what, grids=1):
        """After the input closed / turned clean: ONE in-place refresh, the peer's chore is drawn, still no reload and no GetChoresData."""
        got = self.wait_chip(page, ev)
        check(problems, got, f"{what}: the peer's chore never appeared in place")
        since = net.since(mark)
        check(problems, since["grid"] == grids, f"{what}: {since['grid']} in-place grid fetch(es), expected {grids}")
        check(problems, since["chdata"] == 0 and since["navs"] == 0 and since["doc"] == 0 and ui.doc_origin(page) == origin,
              f"{what}: the replay reloaded or asked for GetChoresData: {since}")
        return since

    # ------------------------------------------------------------------------------------------------------------ CH02a-d
    def case_ch02a(self):
        P = self.problems["CH02a"]
        rec = self.ev["cases"].setdefault("CH02a", {})
        with Section(P, "CH02a/dirty-free-text-editor"):
            page, net = self.fresh_s2()
            self.press(page, self.own, self.w.d(3))
            self.wait_editor(page)
            page.locator(".cal-ft-editor__input").press_sequentially("abc def")
            page.keyboard.press("Home")
            page.keyboard.press("ArrowRight")
            page.keyboard.press("ArrowRight")
            before = page.evaluate(EDITOR_JS)
            origin, mark = ui.doc_origin(page), net.mark()
            ev = self.peer("a")
            self.arrival(page, origin, P, "CH02a")
            check(P, page.evaluate(GUARD_DEFERRED_JS), "CH02a: CalendarEditGuard holds no deferred refresh (the dirty editor did not defer it)")
            since = self.untouched(page, net, mark, origin, P, "CH02a")
            after = page.evaluate(EDITOR_JS)
            rec["editor"] = {"before": before, "after": after, "since": since}
            check(P, after == before, f"CH02a: the editor changed across the event: {before} -> {after}")
            check(P, not page.evaluate(CHIP_JS, {"row": ev["row"], "date": ev["date"], "title": ev["title"]}), "CH02a: the peer's chore was drawn while the editor held text")
            page.keyboard.press("Escape")
            check(P, self.close_all(page), "CH02a: the editor did not close on Escape")
            self.replayed(page, net, mark, origin, ev, P, "CH02a after Escape")

    def case_ch02b(self):
        P = self.problems["CH02b"]
        rec = self.ev["cases"].setdefault("CH02b", {})
        with Section(P, "CH02b/non-empty-quick-entry-input"):
            page, net = self.fresh_s2()
            self.select_mode(page, "quickEntry")
            self.press(page, self.own, self.w.d(4))
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            page.locator("input.quick-entry-input").press_sequentially("zz")
            before = page.evaluate(QE_JS)
            origin, mark = ui.doc_origin(page), net.mark()
            ev = self.peer("b")
            self.arrival(page, origin, P, "CH02b")
            check(P, page.evaluate(GUARD_DEFERRED_JS), "CH02b: CalendarEditGuard holds no deferred refresh (the non-empty input did not defer it)")
            since = self.untouched(page, net, mark, origin, P, "CH02b")
            after = page.evaluate(QE_JS)
            rec["input"] = {"before": before, "after": after, "since": since}
            check(P, after is not None and after["value"] == "zz" and after["inGrid"], f"CH02b: the Quick Entry input did not survive: {before} -> {after}")
            page.locator("input.quick-entry-input").press("Control+a")
            page.keyboard.press("Backspace")        # clean again, still open: the watch replays the deferred refresh
            self.replayed(page, net, mark, origin, ev, P, "CH02b once the input is empty")
            rec["afterReplay"] = page.evaluate(QE_JS)
            check(P, page.evaluate("() => window.quickEntryActive === true"), "CH02b: Quick Entry is no longer active after the replay")
            self.close_all(page)
            self.select_mode(page, "regular")

    def case_ch02c(self):
        P = self.problems["CH02c"]
        rec = self.ev["cases"].setdefault("CH02c", {})
        with Section(P, "CH02c/dirty-notes-composer"):
            page, net = self.open_chores(DOER, "s2b")
            self.press(page, self.coll, self.w.d(3))
            self.wait_composer(page)
            page.locator("#calNoteText").press_sequentially("typed note")
            before = page.evaluate(NOTE_JS)
            origin, mark = ui.doc_origin(page), net.mark()
            ev = self.peer("c")
            self.arrival(page, origin, P, "CH02c")
            check(P, page.evaluate(GUARD_DEFERRED_JS), "CH02c: CalendarEditGuard holds no deferred refresh (the dirty composer did not defer it)")
            since = self.untouched(page, net, mark, origin, P, "CH02c")
            after = page.evaluate(NOTE_JS)
            rec["composer"] = {"before": before, "after": after, "since": since}
            check(P, after == before, f"CH02c: the composer changed across the event: {before} -> {after}")
            page.locator("#calNoteText").fill("")     # clean again, panel still open: the watch replays
            self.replayed(page, net, mark, origin, ev, P, "CH02c once the composer is empty")
            st = self.state(page)
            check(P, st["aside"] and st["composer"], "CH02c: the notes panel did not stay open across the swap")
            self.close_all(page)

    def case_ch02d(self):
        P = self.problems["CH02d"]
        rec = self.ev["cases"].setdefault("CH02d", {})
        with Section(P, "CH02d/empty-quick-entry-input"):
            page, net = self.fresh_s2()
            self.select_mode(page, "quickEntry")
            self.press(page, self.own, self.w.d(4))
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            origin, mark = ui.doc_origin(page), net.mark()
            ev = self.peer("d")
            self.arrival(page, origin, P, "CH02d")
            self.replayed(page, net, mark, origin, ev, P, "CH02d (empty input: no deferral, one swap)")
            check(P, not page.evaluate(GUARD_DEFERRED_JS), "CH02d: an EMPTY Quick Entry input deferred the refresh")
            after = page.evaluate(QE_JS)
            rec["inputAfterSwap"] = after
            check(P, after is None or after["inGrid"], f"CH02d: an orphan Quick Entry input is left outside the live grid: {after}")
            check(P, page.evaluate("() => window.quickEntryActive === true") and page.evaluate(MODES_JS)["eff"] == "quickEntry", "CH02d: Quick Entry is not active after the swap")
            title = f"{self.label} qe"
            self.close_all(page)
            self.press(page, self.own, self.w.d(5))
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            page.locator("input.quick-entry-input").press_sequentially(title)
            page.wait_for_selector(".quick-entry-dropdown .quick-entry-item", timeout=8000)
            with ui.wait_response(page, "QuickAddChore", method="POST") as resp_info:
                page.keyboard.press("Enter")
            check(P, resp_info.value.status == 200, f"CH02d: the Quick Entry chore was refused: {resp_info.value.status}")
            made = {"row": self.own, "date": self.w.d(5), "title": title}
            check(P, ui.observe(page, CHIP_JS, arg=made, ms=8000), "CH02d: the chore made with Quick Entry after the swap never appeared")
            self.close_all(page)
            self.select_mode(page, "regular")

    # ------------------------------------------------------------------------------------------------------------ CH02e-h
    def case_ch02e(self):
        P = self.problems["CH02e"]
        rec = self.ev["cases"].setdefault("CH02e", {})
        with Section(P, "CH02e/burst"):
            page, net = self.fresh_s2()
            route = PageFetchRoute(page)
            try:
                route.mode = "hold"
                origin, mark = ui.doc_origin(page), net.mark()
                evs = [self.peer("e1"), self.peer("e2"), self.peer("e3")]
                ui.observe(page, "() => window.__ch.evt >= 3", ms=10000)
                evt = page.evaluate("() => window.__ch.evt")
                flags = page.evaluate("() => [_refreshInFlight, _refreshPending]")
                rec["whileHeld"] = {"events": evt, "held": len(route.held), "inFlight": flags[0], "pending": flags[1], "seen": route.seen}
                check(P, evt >= 2, f"CH02e: only {evt} event(s) reached the page for 3 commits")
                check(P, len(route.held) == 1 and route.seen == 1, f"CH02e: {route.seen} grid fetch(es) started while one was in flight, expected exactly 1")
                check(P, flags == [True, True], f"CH02e: in flight / trailing flags are {flags}, expected [true, true]")
                route.mode = "pass"
                route.release()
                check(P, ui.observe(page, "() => " + ui.GRID_REFRESH_IDLE_EXPR, ms=15000), "CH02e: the refresh never became idle after the release")
                since = net.since(mark)
                rec["afterRelease"] = {"since": since, "routeSeen": route.seen}
                check(P, since["grid"] == 2 and route.seen == 2, f"CH02e: {since['grid']} grid fetches for {evt} events, expected 2 (one in flight + one trailing)")
                check(P, since["chdata"] == 0 and since["navs"] == 0 and since["doc"] == 0, f"CH02e: the burst reloaded or asked for GetChoresData: {since}")
                for k, ev in enumerate(evs):
                    check(P, self.wait_chip(page, ev), f"CH02e: the chore of event {k + 1} never appeared")
            finally:
                route.close()

    def case_ch02f(self):
        P = self.problems["CH02f"]
        rec = self.ev["cases"].setdefault("CH02f", {})
        for mode in ("500", "abort"):
            with Section(P, f"CH02f/clean-page-{mode}"):
                page, net = self.fresh_s2()
                route = PageFetchRoute(page)
                try:
                    route.mode = mode
                    origin, mark = ui.doc_origin(page), net.mark()
                    ev = self.peer(f"f-{mode}")
                    with self.allow(page, 500):
                        self.arrival(page, origin, P, f"CH02f/{mode}")
                        ui.wait_new_document(page, origin, timeout=15000)
                    route.mode = "pass"
                    nav = page.evaluate(DOC_JS)
                    since = net.since(mark)
                    rec[f"clean-{mode}"] = {"nav": nav, "since": since, "routeSeen": route.seen}
                    check(P, route.seen >= 1 and since["grid"] >= 1, f"CH02f/{mode}: the in-place fetch was never attempted")
                    check(P, nav["nav"] == "reload", f"CH02f/{mode}: a failed fetch on a clean page ended with navigation type {nav['nav']!r}, expected a reload")
                    check(P, since["chdata"] == 0, f"CH02f/{mode}: the fallback asked for GetChoresData")
                    check(P, self.wait_chip(page, ev), f"CH02f/{mode}: the chore is not on the reloaded page")
                finally:
                    route.close()
        with Section(P, "CH02f/dirty-during-fetch"):
            page, net = self.fresh_s2()
            route = PageFetchRoute(page)
            try:
                route.mode = "hold"
                origin, mark = ui.doc_origin(page), net.mark()
                ev = self.peer("f-dirty")
                ui.observe(page, "() => " + "_refreshInFlight", ms=10000)
                check(P, len(route.held) == 1, f"CH02f/dirty: {len(route.held)} fetch(es) held, expected 1")
                self.press(page, self.own, self.w.d(3))        # the user starts typing while the refresh is in flight
                self.wait_editor(page)
                page.locator(".cal-ft-editor__input").press_sequentially("typing")
                before = page.evaluate(EDITOR_JS)
                route.mode = "pass"
                route.release("abort")                          # the fetch fails with text in the editor
                since = self.untouched(page, net, mark, origin, P, "CH02f/dirty", nav="navigate", grids=1)       # the one fetch that failed
                check(P, page.evaluate(GUARD_DEFERRED_JS), "CH02f/dirty: the failed refresh was not deferred while the editor held text")
                after = page.evaluate(EDITOR_JS)
                check(P, after is not None and after["value"] == before["value"], f"CH02f/dirty: the editor lost its text: {before} -> {after}")
                page.keyboard.press("Escape")
                self.close_all(page)
                mark2 = net.mark()
                got = self.wait_chip(page, ev)
                since2 = net.since(mark2)
                check(P, got and since2["grid"] >= 1 and since2["navs"] == 0 and ui.doc_origin(page) == origin,
                      f"CH02f/dirty: after the editor closed the deferred refresh did not complete in place ({since2})")
                rec["dirty"] = {"before": before, "after": after, "replay": since2}
            finally:
                route.close()

    def case_ch02g(self):
        P = self._cur = self.problems["CH02g"]
        rec = self.ev["cases"].setdefault("CH02g", {})
        with Section(P, "CH02g/after-swap"):
            page, net = self.fresh_s2()
            st0 = ud05.snap(page)
            token = self.pick_token(st0)
            if not check(P, token is not None, "CH02g: no search text matches both a lazy and a reached row"):
                return
            self.filter_apply(page, token)
            st1 = ud05.snap(page)
            shown1 = [r["id"] for r in st1["rows"] if r["shown"]]
            ud05.verify5(P, "CH02g/before-swap", st1, token, set(), set())
            target = next((r for r in st1["rows"] if r["shown"] and r["id"].startswith("user-") and r["id"] != self.own), None)
            if not check(P, target is not None, "CH02g: the search shows no row to assign to"):
                return
            page.evaluate("() => { window.__qaRow = document.querySelector('tbody tr[data-row-id]'); }")
            origin, mark = ui.doc_origin(page), net.mark()
            ev = self.peer("g", uid=int(target["id"].split("-", 1)[1]), day=2)
            check(P, self.wait_chip(page, ev), "CH02g: the peer's chore never appeared in place")
            ui.observe(page, "() => " + ui.GRID_REFRESH_IDLE_EXPR, ms=10000)
            since = net.since(mark)
            check(P, since["grid"] == 1 and since["chdata"] == 0 and since["navs"] == 0 and ui.doc_origin(page) == origin, f"CH02g: expected one in-place swap and nothing else: {since}")
            check(P, page.evaluate("() => !!window.__qaRow && !document.contains(window.__qaRow)"), "CH02g: the grid was not swapped (the old row is still in the document)")
            ud05.settle(page)
            st2 = ud05.snap(page)
            ud05.verify5(P, "CH02g/after-swap", st2, token, set(), set())
            check(P, [r["id"] for r in st2["rows"] if r["shown"]] == shown1, "CH02g: the filter result changed across the swap")
            dc = page.evaluate(DAYCELLS_JS)
            check(P, not dc["bad"], f"CH02g: day cells are hidden after the swap {dc['bad'][:4]}")
            rec["swap"] = {"token": ascii(token), "shown": len(shown1), "lazy": len([r for r in st2["rows"] if r["lazy"]]), "since": since}
            # the chip is live: a click opens its details popover
            chip = page.locator(ui.cell_selector(ev["row"], ev["date"]) + " .excel-calendar__assignment", has_text=ev["title"]).first
            chip.scroll_into_view_if_needed()
            chip.click()
            page.wait_for_selector(".assignment-details", timeout=8000)
            self.close_all(page)
            # Quick Entry still works on the swapped grid
            self.select_mode(page, "quickEntry")
            self.press(page, target["id"], self.w.d(5))
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            self.close_all(page)
            self.select_mode(page, "regular")
            # clear: the lazy window comes back on the swapped grid
            self.filter_clear(page)
            st3 = ud05.snap(page)
            ud05.verify5(P, "CH02g/cleared", st3, "", set(), set())
            check(P, [r["id"] for r in st3["rows"] if r["lazy"]] == [r["id"] for r in st0["rows"] if r["lazy"]], "CH02g: Clear did not restore the lazy window after a swap")

    def case_ch02h(self):
        P = self.problems["CH02h"]
        rec = self.ev["cases"].setdefault("CH02h", {})
        with Section(P, "CH02h/switch-off-baseline"):
            page, net = self.open_chores(MAIN, "off")
            origin, mark = ui.doc_origin(page), net.mark()
            ev = self.peer("h")
            self.arrival(page, origin, P, "CH02h")
            ui.wait_new_document(page, origin, timeout=15000)
            nav = page.evaluate(DOC_JS)
            since = net.since(mark)
            rec["clean"] = {"nav": nav, "since": since}
            check(P, nav["nav"] == "reload", f"CH02h: with the switch OFF the event ended with navigation type {nav['nav']!r}, expected the legacy reload")
            check(P, since["chdata"] >= 1, f"CH02h: with the switch OFF GetChoresData was not requested ({since})")
            check(P, since["grid"] == 0, f"CH02h: with the switch OFF an in-place grid fetch happened ({since})")
            check(P, self.wait_chip(page, ev), "CH02h: the chore is not on the reloaded page")
        with Section(P, "CH02h/legacy-quick-entry-skip"):
            page, net = self.open_chores(MAIN, "off")
            check(P, ui.qe_on(page), "CH02h: the legacy Quick Entry toggle did not turn on")
            self.press(page, self.own, self.w.d(4))
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            origin, mark = ui.doc_origin(page), net.mark()
            self.peer("h2")
            self.arrival(page, origin, P, "CH02h/legacy-QE")
            reloaded = ui.observe(page, RELOADED_JS, arg=origin, ms=3000)
            since = net.since(mark)
            rec["legacyQe"] = {"reloaded": reloaded, "since": since}
            check(P, not reloaded and since["chdata"] == 0 and since["navs"] == 0, f"CH02h: the legacy refresh did not skip while a Quick Entry input was open ({since})")
            self.limit("CH02h: switch OFF, open Quick Entry input: the event is skipped and NOT replayed when the input closes (legacy behaviour, as its own comment says)")
            self.close_all(page)
            ui.qe_off(page)


CASE_FN = {"CH01": "case_ch01", "CH02a": "case_ch02a", "CH02b": "case_ch02b", "CH02c": "case_ch02c", "CH02d": "case_ch02d", "CH02e": "case_ch02e", "CH02f": "case_ch02f",
           "CH02g": "case_ch02g", "CH02h": "case_ch02h"}
ON_CASES = ("CH01", "C17on", "R93on", "CH02a", "CH02b", "CH02c", "CH02d", "CH02e", "CH02f", "CH02g")
OFF_CASES = ("C17off", "R93off", "CH02h")
ALL = ON_CASES + OFF_CASES


def run_case(r, name):
    if name == "C17on":
        r.case_c17("C17on")
    elif name == "C17off":
        r.case_c17("C17off")
    elif name == "R93on":
        r.case_r93("R93on", True)
    elif name == "R93off":
        r.case_r93("R93off", False)
    else:
        getattr(r, CASE_FN[name])()


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity(__file__))
    here = os.path.dirname(os.path.abspath(__file__))
    with open(os.path.join(here, "ch_kit.py"), "rb") as f:
        ev["chKitSha256"] = hashlib.sha256(f.read()).hexdigest()
    by_lower = {c.lower(): c for c in ALL}
    wanted = [by_lower.get(c.strip().lower(), c.strip()) for c in (ctx.args.get("cases") or ",".join(ALL)).split(",") if c.strip()]
    bad = [c for c in wanted if c not in ALL]
    if bad:
        raise common.ConfigError(f"--arg cases={ctx.args.get('cases')}: unknown case(s) {bad}; known: {list(ALL)}")
    partial = set(wanted) != set(ALL)
    ev["casesRequested"], ev["partialRun"] = wanted, partial
    r.initial_switch = r.switch_row()
    ev["initialSwitch"] = r.initial_switch
    before = after = leftovers = None
    timing = {}

    def go(names, on):
        todo = [c for c in names if c in wanted]
        if not todo:
            return
        with Section(r.problems["setup"], f"setup/switch-{'on' if on else 'off'}"):
            if r.switch_row() != on:
                r.set_switch(on)
            r.switch_on = on
        for c in todo:
            t0 = time.monotonic()
            with Section(r.problems[c], f"{c}/case"):
                run_case(r, c)
            timing[c] = round(time.monotonic() - t0, 1)

    try:
        with Section(r.problems["setup"], "setup"):
            before = db.table_digests(CH_TABLES)
            ev["auditBefore"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
        go(ON_CASES, True)
        go(OFF_CASES, False)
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
            leftovers = r.remove_chb_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err_text(ex)}
        try:
            r.restore_languages()
        except Exception as ex:  # noqa: BLE001 - recorded
            r.problems["setup"].append(f"the language restore failed: {err_text(ex)}")
        after = db.table_digests(CH_TABLES)
        ev["finalSwitch"] = r.switch_row()
        ev["auditAfter"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    cases = {}
    for case in CH_CASES:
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
    known = [c for c in r.console_errors if c.startswith(("mil1:", "group1:")) and "Shadow refresh failed" in c]      # switch OFF, GetChoresData 403 (review-CH-01 I-1 / C35)
    ev["knownConsoleErrors"] = known
    other = [c for c in r.console_errors if c not in known]
    if other:
        problems.append(f"console errors: {other[:5]}")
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
    ev["abortedRequests"] = {"count": r.aborted, "first": r.aborted_urls}
    ev["rateLimited429"] = r.rate_limited
    ctx.save("evidence", ev)
    sha7 = (ctx.cfg.build_sha or "unknown")[:7]
    summary = {c: v["result"] for c, v in cases.items()}
    assert not problems, f"{len(problems)} problem(s) on build {sha7} (cases: " + ", ".join(f"{c}={s}" for c, s in summary.items()) + "):\n  - " + "\n  - ".join(problems[:150])
    return {"build": sha7, "cases": summary, "cleanup": leftovers, "peers": len(r.peers)}
