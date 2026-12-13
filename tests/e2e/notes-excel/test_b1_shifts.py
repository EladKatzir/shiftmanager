"""B1 - combined phase-B browser round for the SHIFTS calendar: SH-01 (annotations on Shifts), SH-02 (person-day <-> slot chip indicators), SH-03 (Quick Entry
"Add day note" opens the header editor, legacy write gate), UI-03 (the Free Text editor on Shifts) and UI-06 (Free Text in Draft Mode).  Feature switch
``FF_CALENDAR_ANNOTATIONS``.

Cases (shared plumbing in ``b1_kit.py``; ``--arg cases=SH01a,UI03a`` runs a subset, a subset is a development run, not a verdict):

* ``SH01a`` slot text + header text on By Shift save and show after a reload, By Person shows the header text, the other job type's calendar does not; no legacy row is written.
* ``SH01b`` Cell Note on a slot (Shift+F2 -> composer -> save): marker after a reload, stored on the slot anchor.
* ``SH01c`` the ROW-LESS calendar (molecule System / job type BR, no shift rows): the date header still takes text.
* ``SH01d`` switch OFF: no annotation UI at all, the annotation endpoints answer 404, the legacy Quick Entry day note still writes (and shows).
* ``SH02``  person-day text in By Person lights the chip in By Shift and a slot text lights the chip in By Person; the chip opens the linked anchor's editor.
* ``SH03a`` Quick Entry "Add day note": empty header -> editor prefilled; saved header -> pending panel: Append keeps both, Replace replaces, Cancel leaves the saved text and writes nothing.
* ``SH03b`` an old client (direct ``POST QuickAddDayNote`` with the switch ON) -> 400 ``LEGACY_WRITE_DISABLED`` and no day note.
* ``UI03a`` keys: Enter saves + moves down (header -> first row), Shift+Enter up, Tab saves + moves to the next date, Shift+Tab back, Alt+Enter newline, Escape cancels.
* ``UI03b`` a peer's save on ANOTHER cell while typing patches the grid but never touches the typed text (no reload).
* ``UI03c`` a peer's save on the SAME cell: notice, then the conflict panel; Keep mine saves mine, Use theirs takes theirs and writes nothing.
* ``UI03d`` a reload with an unsaved draft (the unload prompt) -> the recovery panel offers the draft: Use draft restores it, Discard draft drops it.
* ``SH03c`` a HELD Enter that opened the editor from Quick Entry acts once: no save, no Append / Replace.
* ``UI03e`` he-IL (RTL): the editor sits over its cell, Tab goes to the NEXT date (visually leftwards), Alt+Arrow stays in the editor.
* ``UI03f`` 412x915 touch: a tap (Free Text mode, chosen in the Tools sheet) opens the full-screen editor, Enter is a newline, the Save button stores.
* ``UI03g`` 412x915 touch: the Cancel button is on the screen and cancels.
* ``UI06a`` Draft Mode: a staged Free Text is private (the colleague does not see it, no live row), a clean commit publishes it.
* ``UI06b`` a live edit of the same cells by the colleague before the commit -> the clash dialog (Cancel keeps the draft; Keep live / Use my draft per cell).

Week a (``w.d(0..6)``) holds SH-01 / SH-02 / SH-03, week b (``w.d(7..13)``) holds UI-03 / UI-06: the cells of one case never meet those of another.  Fixtures: annotation
rows, assignments / instances, draft sessions and their staged rows, stored mode preferences; the clean-up removes them by id floor / label (children first) and the
digest of the touched tables must equal its start value.  Run: ``run_e2e.py --lane N --only "test_b1*" [--arg cases=...]`` (opt-in).
Messages hold ASCII only (the console is not UTF-8).
"""
import datetime
import hashlib
import os
import time

import b1_kit
import common
import db
import scn
import ui
import ui02_kit as K
from b1_kit import (B1_TABLES, CELL_HAS_JS, CELL_TEXT_JS, CHIP_IND_JS, DOC_JS, DRAFT_KEYS_JS, HEADER_HAS_JS, LABELS_JS, OTHER, OWNER, PEER, ROW_IDS_JS, WRITER,
                    B1Base, err_text)
from probe_kit import check
from ui04_kit import Section, identity

TAGS = ("b1", "sh-01", "sh-02", "sh-03", "ui-03", "ui-06", "annotations", "shifts", "draft")
DEFAULT = False

CASES = ("setup", "SH01a", "SH01b", "SH01c", "SH02", "SH03a", "SH03b", "SH03c", "UI03a", "UI03b", "UI03c", "UI03d", "UI03e", "UI03f", "UI03g", "UI06a", "UI06b", "SH01d")
DESC = {"SH01a": "SH-01 slot + header text, reload, By Person, other job type", "SH01b": "SH-01 Cell Note on a slot", "SH01c": "SH-01 row-less calendar header",
        "SH01d": "SH-01 switch OFF page + endpoints + legacy Quick Entry", "SH02": "SH-02 person-day <-> slot chip indicators both ways",
        "SH03a": "SH-03 Quick Entry day note: prefill / Append / Replace / Cancel", "SH03b": "SH-03 old client POST QuickAddDayNote -> 400",
        "UI03a": "UI-03 Enter / Shift+Enter / Tab / Shift+Tab / Alt+Enter / Escape", "UI03b": "UI-03 peer save on another cell while typing",
        "UI03c": "UI-03 conflict on the same cell (Keep mine / Use theirs)", "UI03d": "UI-03 reload with an unsaved draft -> recovery",
        "SH03c": "SH-03 a HELD Enter that opened the editor acts once (no save, no Append)", "UI03e": "UI-03 he-IL / RTL: Tab goes to the next date, Alt+Arrow stays in the editor",
        "UI03f": "UI-03 412x915 touch: tap opens the full-screen editor, Enter is a newline, Save button stores",
        "UI03g": "UI-03 412x915 touch: the Cancel button is on the screen and cancels",
        "UI06a": "UI-06 staged text is private, clean commit publishes", "UI06b": "UI-06 live edit before commit -> clash dialog"}


# a free point of a cell for a TOUCH tap: the grid scrolls horizontally under a sticky row-label column, so the cell is scrolled clear of it first (the shared finder of
# ui.py re-centres the cell and, on a 412 px screen, leaves it under the label)
TOUCH_POINT_JS = """([r, d]) => {
  const cell = document.querySelector('td[data-row-id="' + r + '"][data-date="' + d + '"]'); if (!cell) return { found: false };
  cell.scrollIntoView({ block: 'center', inline: 'nearest' });
  const lab = cell.parentElement.querySelector('td.excel-calendar__row-label');
  let sc = cell.parentElement; while (sc && !(sc.scrollWidth > sc.clientWidth + 2 && getComputedStyle(sc).overflowX !== 'visible')) sc = sc.parentElement;
  if (sc && lab) sc.scrollLeft += cell.getBoundingClientRect().left - (lab.getBoundingClientRect().right + 6);
  const b = cell.getBoundingClientRect(); const vv = window.visualViewport; const vw = vv ? vv.width : window.innerWidth, vh = vv ? vv.height : window.innerHeight;
  const bad = el => !!(el && el.closest && (el.closest('.excel-calendar__add-btn') || el.closest('.excel-calendar__assignment') || el.closest('button') || el.closest('a') || el.closest('.cal-annot__edit')));
  for (let fy = 0.85; fy >= 0.15; fy -= 0.1) for (let fx = 0.15; fx <= 0.85; fx += 0.1) {
    const x = b.left + b.width * fx, y = b.top + b.height * fy; const el = document.elementFromPoint(x, y);
    if (el && cell.contains(el) && !bad(el) && x > 0 && x < vw && y > 0 && y < vh) return { found: true, x, y, dx: x - b.left, dy: y - b.top };
  }
  return { found: true, x: null, y: null };
}"""


def dlabel(iso):
    """``2026-12-22`` -> ``Tuesday 22/12`` (the day label the editor names a cell by, en-US)."""
    return datetime.date.fromisoformat(iso).strftime("%A %d/%m")


class Run(B1Base):
    def __init__(self, ctx):
        super().__init__(ctx, CASES)
        i = self.ids
        self.MOR, self.AFT, self.NIG = f"shift-{i.st_morning}", f"shift-{i.st_afternoon}", f"shift-{i.st_night}"
        self.ev["rows"] = {"morning": self.MOR, "afternoon": self.AFT, "night": self.NIG}

    # ------------------------------------------------------------------------------------------------------------ helpers
    def e(self, n):
        """Day ``n`` of week b (ISO string)."""
        return self.w.d(7 + n)

    def rlabel(self, page, row):
        return page.evaluate(LABELS_JS, row)["row"]

    def where(self, page, row, date):
        return dlabel(date) if row is None else f"{self.rlabel(page, row)}, {dlabel(date)}"

    def fresh(self, page):
        """A new document of the same URL (the stored state as a user sees it after a reload)."""
        ui.goto(page, page.url.replace(ui.base(), ""))
        if self.switch_on:
            ui.wait_realtime(page)

    def cell(self, page, row, date):
        return page.evaluate(CELL_TEXT_JS, [row, date])

    def type_save(self, page, text, key="Control+Enter", route="Annotations/FreeText"):
        page.keyboard.type(text)
        return self.save(page, key, route)

    def draft_keys(self, page, fragment=None):
        return page.evaluate(DRAFT_KEYS_JS, fragment)

    def other_lane_state(self):
        return K.other_lane()

    # ------------------------------------------------------------------------------------------------------------ SH01a
    def case_sh01a(self):
        P, rec = self.problems["SH01a"], self.ev["cases"].setdefault("SH01a", {})
        d1, i = self.w.d(1), self.ids
        header, slot = self.tag("header text"), self.tag("slot text")
        leg0 = self.legacy_counts()
        self.pace(WRITER, 20)
        page, net, log = self.shifts(WRITER, "a")
        with Section(P, "SH01a/header"):
            st = self.open_header_editor(page, d1)
            check(P, st["where"] == dlabel(d1), f"header editor names {st['where']!r}, expected {dlabel(d1)!r}")
            check(P, st["level"] == self.en["FreeText_Level_Calendar"], f"header level line is {st['level']!r}")
            status = self.type_save(page, header)
            check(P, status == 200, f"saving the header text answered {status}")
            check(P, self.wait_ed_gone(page), "the editor did not close after Ctrl+Enter")
            row = self.ft("header", d1, 0)
            check(P, row is not None and row["Text"] == header and row["Version"] == 1, f"stored header row {row}")
        with Section(P, "SH01a/slot"):
            st = self.open_cell_editor(page, self.MOR, d1)
            check(P, st["where"] == self.where(page, self.MOR, d1), f"slot editor names {st['where']!r}")
            rec["slotLevel"] = st["level"]
            status = self.type_save(page, slot)
            check(P, status == 200, f"saving the slot text answered {status}")
            check(P, self.wait_ed_gone(page), "the slot editor did not close after Ctrl+Enter")
            row = self.ft("slot", d1, i.st_morning)
            check(P, row is not None and row["Text"] == slot and row["Version"] == 1, f"stored slot row {row}")
        with Section(P, "SH01a/reload"):
            self.fresh(page)
            h, s = self.cell(page, None, d1), self.cell(page, self.MOR, d1)
            check(P, h is not None and h["text"] and header in h["text"], f"after a reload the header shows {h}")
            check(P, s is not None and s["text"] and slot in s["text"], f"after a reload the Morning cell shows {s}")
            other = self.cell(page, self.AFT, d1)
            check(P, other is not None and not other["text"], f"the Afternoon cell of the same day shows text {other}")
        with Section(P, "SH01a/by-person"):
            page, net, log = self.shifts(WRITER, "a", mode="user")
            check(P, page.evaluate(HEADER_HAS_JS, [d1, header]), "By Person: the header text of the calendar is not shown")
        with Section(P, "SH01a/other-calendar"):
            page, net, log = self.shifts(WRITER, "a", jt=i.jt_text)
            check(P, page.evaluate("() => !!document.querySelector('th.excel-calendar__header-day')"), "the Text job type's calendar shows no date headers")
            check(P, not page.evaluate(HEADER_HAS_JS, [d1, header]), "the header text of the Alhut calendar shows on the Text job type's calendar")
        leg1 = self.legacy_counts()
        check(P, leg1 == leg0, f"annotations wrote legacy rows: before {leg0}, after {leg1}")

    # ------------------------------------------------------------------------------------------------------------ SH01b
    def case_sh01b(self):
        P, rec = self.problems["SH01b"], self.ev["cases"].setdefault("SH01b", {})
        d1, i = self.w.d(1), self.ids
        note = self.tag("cell note on a slot")
        self.pace(WRITER, 20)
        page, net, log = self.shifts(WRITER, "a")
        with Section(P, "SH01b/note"):
            ui.reveal_row(page, self.NIG)
            page.focus(ui.cell_selector(self.NIG, d1))
            page.keyboard.press("Shift+F2")
            page.wait_for_selector("#calNoteText", state="visible", timeout=8000)
            page.locator("#calNoteText").press_sequentially(note)
            with ui.wait_response(page, "Annotations/Note", method="POST") as info:
                page.locator("#calCellNotesAside [data-act=save]").click()
            check(P, info.value.status == 201, f"saving the Cell Note answered {info.value.status}")
            check(P, self.close_all(page), "the notes panel did not close")
            rows = db.q("SELECT AnchorKind, Date, TargetId, Text FROM CalendarCellNotes WHERE Id > ?", (self.max_note,))
            check(P, len(rows) == 1 and rows[0]["AnchorKind"] == 3 and rows[0]["TargetId"] == i.st_night and rows[0]["Date"] == d1 and rows[0]["Text"] == note,
                  f"stored Cell Note rows {rows}")
            check(P, self.ft("slot", d1, i.st_night) is None, "a Cell Note created a Free Text row on the slot")
        with Section(P, "SH01b/marker"):
            self.fresh(page)
            c = self.cell(page, self.NIG, d1)
            check(P, c is not None and c["marker"] == "1", f"after a reload the Night cell shows the marker {c}")
            label = page.evaluate("([r, d]) => { const m = document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + d + '\"] .cal-notes-marker'); return m ? m.getAttribute('aria-label') : null; }",
                                  [self.NIG, d1])
            rec["markerLabel"] = label
            check(P, label is not None and "1" in label and dlabel(d1) in label and self.rlabel(page, self.NIG) in label, f"marker label {label!r}")
            other = self.cell(page, self.MOR, d1)
            check(P, other is not None and not other["marker"], f"the Morning cell of the same day carries a marker {other}")

    # ------------------------------------------------------------------------------------------------------------ SH01c
    def case_sh01c(self):
        P, rec = self.problems["SH01c"], self.ev["cases"].setdefault("SH01c", {})
        i = self.ids
        d2, text = self.w.d(2), self.tag("row-less header")
        mol, jt = i.system_molecule, i.system_jobtype
        self.pace(OWNER, 20)
        page, net, log = self.shifts(OWNER, "rl", mol=mol, jt=jt, realtime=False)
        with Section(P, "SH01c/page"):
            facts = page.evaluate("""() => { const g = document.querySelector('.excel-calendar'); return { grid: !!g, scope: g ? g.getAttribute('data-annotation-scope') : null,
                rows: document.querySelectorAll('tbody tr[data-row-id]').length, headers: document.querySelectorAll('th.excel-calendar__header-day').length,
                pencils: document.querySelectorAll('th.excel-calendar__header-day .cal-annot__edit').length }; }""")
            rec["page"] = facts
            check(P, facts["grid"] and facts["rows"] == 0, f"the System / BR calendar is not row-less: {facts}")
            check(P, facts["scope"] == f"shifts:{mol}:{jt}", f"annotation scope {facts['scope']!r}")
            check(P, facts["headers"] == 7 and facts["pencils"] == 7, f"date headers / pencils: {facts}")
        with Section(P, "SH01c/save"):
            st = self.open_header_editor(page, d2)
            check(P, st["where"] == dlabel(d2), f"row-less header editor names {st['where']!r}")
            status = self.type_save(page, text)
            check(P, status == 200, f"saving the row-less header text answered {status}")
            check(P, self.wait_ed_gone(page), "the row-less header editor did not close")
            row = self.ft("header", d2, 0, mol=mol, jt=jt)
            check(P, row is not None and row["Text"] == text and row["Version"] == 1, f"stored row-less header {row}")
            check(P, self.ft("header", d2, 0) is None, "the row-less header text leaked into the Oren / Alhut calendar")
        with Section(P, "SH01c/reload"):
            self.fresh(page)
            h = self.cell(page, None, d2)
            check(P, h is not None and h["text"] and text in h["text"], f"after a reload the row-less header shows {h}")

    # ------------------------------------------------------------------------------------------------------------ SH02
    def case_sh02(self):
        P, rec = self.problems["SH02"], self.ev["cases"].setdefault("SH02", {})
        i = self.ids
        da, db_ = self.w.d(2), self.w.d(3)
        slot_text, person_text = self.tag("slot text for dana"), self.tag("person day text of dana")
        dana = f"user-{i.subject}"
        self.pace(WRITER, 30)
        page, net, log = self.shifts(WRITER, "a")
        with Section(P, "SH02/fixtures"):
            self.fx.assign(page, "sh02-a", i.st_morning, self.w.day(2), i.subject)
            self.fx.assign(page, "sh02-b", i.st_morning, self.w.day(3), i.subject)
            self.fresh(page)
        with Section(P, "SH02/slot-text->by-person-chip"):
            before = page.evaluate(CHIP_IND_JS, [self.MOR, da])
            rec["chipBeforeByShift"] = before
            st = self.open_cell_editor(page, self.MOR, da)
            status = self.type_save(page, slot_text)
            check(P, status == 200, f"saving the slot text answered {status}")
            self.wait_ed_gone(page)
            page, net, log = self.shifts(WRITER, "a", mode="user")
            ui.reveal_row(page, dana)
            chips = page.evaluate(CHIP_IND_JS, [dana, da])
            rec["byPersonChips"] = chips
            check(P, len(chips) == 1 and not chips[0]["hidden"], f"By Person: Dana's cell shows the indicator(s) {chips}")
            page.locator(f'td[data-row-id="{dana}"][data-date="{da}"] .cal-ctx-ind').first.click()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
            st = self.wait_ed_ready(page)
            check(P, st["value"] == slot_text, f"By Person chip opened an editor holding {st['value']!r}, expected the slot text")
            rec["byPersonChipEditor"] = {"where": st["where"], "level": st["level"]}
            check(P, st["where"].endswith(dlabel(da)), f"the chip's editor names {st['where']!r}, expected a label ending in {dlabel(da)!r}")
            if "Morning Shift" not in st["where"]:
                self.finding("B1-F1", "minor", "A slot's editor opened from a By Person chip names only the day (no shift name) and shows the person row's level line: the user cannot tell "
                             "WHICH shift's text it holds. SH-02 AC 5 is met (same anchor, same text); the label is a gap in describe() of calendar-freetext-editor.js "
                             "(the row label is read from the anchor's own grid cell, a By Person grid has none)", where=st["where"], level=st["level"])
            page.keyboard.press("Escape")
            check(P, self.wait_ed_gone(page), "the chip's editor did not close on Escape")
        with Section(P, "SH02/person-text->by-shift-chip"):
            ui.reveal_row(page, dana)
            before = page.evaluate(CHIP_IND_JS, [dana, db_])
            check(P, not any(not c["hidden"] for c in before), f"By Person: an indicator shows on Dana's {dlabel(db_)} before any text exists {before}")
            st = self.open_cell_editor(page, dana, db_)
            check(P, dlabel(db_) in st["where"], f"person-day editor names {st['where']!r}")
            status = self.type_save(page, person_text)
            check(P, status == 200, f"saving the person-day text answered {status}")
            self.wait_ed_gone(page)
            row = self.ft("person", db_, i.subject)
            check(P, row is not None and row["Text"] == person_text, f"stored person-day row {row}")
            page, net, log = self.shifts(WRITER, "a", mode="shift")
            chips = page.evaluate(CHIP_IND_JS, [self.MOR, db_])
            rec["byShiftChips"] = chips
            check(P, len(chips) == 1 and not chips[0]["hidden"], f"By Shift: the Morning chip of {dlabel(db_)} shows the indicator(s) {chips}")
            page.locator(f'td[data-row-id="{self.MOR}"][data-date="{db_}"] .cal-ctx-ind').first.click()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
            st = self.wait_ed_ready(page)
            check(P, st["value"] == person_text, f"By Shift chip opened an editor holding {st['value']!r}, expected the person-day text")
            rec["byShiftChipEditor"] = {"where": st["where"], "level": st["level"]}
            check(P, "Morning Shift" not in st["where"] and st["where"].endswith(dlabel(db_)), f"the chip's editor names {st['where']!r}, expected the person-day anchor")
            if st["where"] == dlabel(db_):
                self.finding("B1-F2", "minor", "A person-day text opened from a By Shift chip names only the day (no person name): the user cannot tell WHOSE day text it is. Same cause as "
                             "B1-F1 (describe() reads the label from the anchor's own grid row; By Shift has no person row)", where=st["where"], level=st["level"])
            page.keyboard.press("Escape")
            check(P, self.wait_ed_gone(page), "the chip's editor did not close on Escape")

    # ------------------------------------------------------------------------------------------------------------ SH03
    def qe_pick(self, page, row, date, text):
        """Quick Entry: a press on an empty cell, the text typed, the "Add day note" item chosen.  -> nothing; the editor is opening."""
        ui.click_cell_body(page, row, date)
        page.wait_for_selector("input.quick-entry-input", state="visible", timeout=8000)
        page.locator("input.quick-entry-input").press_sequentially(text)
        page.wait_for_selector(".quick-entry-dropdown .quick-entry-item--day-note", state="visible", timeout=8000)
        page.locator(".quick-entry-dropdown .quick-entry-item--day-note").click()
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="attached", timeout=8000)

    def case_sh03a(self):
        P, rec = self.problems["SH03a"], self.ev["cases"].setdefault("SH03a", {})
        i = self.ids
        d_new, d_app, d_rep, d_can = self.w.d(4), self.w.d(5), self.w.d(6), self.w.d(0)
        saved = {d_app: self.tag("saved append"), d_rep: self.tag("saved replace"), d_can: self.tag("saved cancel")}
        sugg = {d: self.tag(n) for d, n in ((d_new, "drill new"), (d_app, "drill append"), (d_rep, "drill replace"), (d_can, "drill cancel"))}
        self.pace(WRITER, 40)
        page, net, log = self.shifts(WRITER, "s3")
        notes0 = db.count("CalendarDayNotes")
        with Section(P, "SH03a/fixtures"):
            for d, t in saved.items():
                self.fx.save_text(page, f"s3-{d}", "all", "header", datetime.date.fromisoformat(d), 0, t)
            self.fresh(page)
            self.select_mode(page, "quickEntry")
        with Section(P, "SH03a/empty-header-prefill"):
            mark = log.mark()
            self.qe_pick(page, self.AFT, d_new, sugg[d_new])
            st = self.wait_ed_ready(page)
            check(P, st["where"] == dlabel(d_new), f"Quick Entry opened an editor for {st['where']!r}, expected the header {dlabel(d_new)!r}")
            check(P, st["value"] == sugg[d_new] and st["panel"] is None and not st["ro"], f"empty header: editor value {st['value']!r}, panel {st['panel']!r}, read-only {st['ro']}")
            check(P, not log.posts(mark), f"opening the editor wrote something: {log.posts(mark)}")
            status = self.save(page)
            check(P, status == 200, f"saving the prefilled header answered {status}")
            self.wait_ed_gone(page)
            row = self.ft("header", d_new, 0)
            check(P, row is not None and row["Text"] == sugg[d_new] and row["Version"] == 1, f"stored header {row}")
            check(P, not log.posts(mark, "QuickAddDayNote"), "the legacy QuickAddDayNote endpoint was called")
        for name, d in (("append", d_app), ("replace", d_rep), ("cancel", d_can)):
            with Section(P, f"SH03a/pending-{name}"):
                self.idle(page)
                mark = log.mark()
                before = self.ft("header", d, 0)
                self.qe_pick(page, self.AFT, d, sugg[d])
                st = self.wait_panel(page, "pendingAppend")
                rec[f"pending_{name}"] = {"panel": st["panel"], "active": st["active"], "actions": st["actions"], "actionsHidden": st["actionsHidden"], "value": st["value"], "ro": st["ro"]}
                check(P, st["where"] == dlabel(d), f"{name}: the editor names {st['where']!r}, expected the header {dlabel(d)!r}")
                check(P, self.en["FreeText_Pending_Title"] in st["panel"] and saved[d] in st["panel"] and sugg[d] in st["panel"],
                      f"{name}: the pending panel does not show the title, the saved text and the suggestion: {st['panel']!r}")
                check(P, self.en["FreeText_StoredNow"] in st["panel"] and self.en["FreeText_Pending_Addition"] in st["panel"], f"{name}: panel labels missing: {st['panel']!r}")
                check(P, st["ro"] and st["active"] == "pendingAppend" and st["actionsHidden"], f"{name}: read-only {st['ro']}, focus on {st['active']!r}, Save/Cancel hidden {st['actionsHidden']}")
                check(P, {"pendingAppend", "pendingReplace"} <= set(st["actions"]), f"{name}: buttons {st['actions']}")
                check(P, self.ft("header", d, 0) == before and not log.posts(mark), f"{name}: something was written before a choice was made")
                if name == "append":
                    self.press_action(page, "pendingAppend")
                    st = self.ed(page)
                    check(P, st["value"] == saved[d] + "\n" + sugg[d] and not st["ro"], f"Append: editor value {st['value']!r}")
                    status = self.save(page)
                    check(P, status == 200, f"saving the appended text answered {status}")
                    self.wait_ed_gone(page)
                    row = self.ft("header", d, 0)
                    check(P, row is not None and row["Text"] == saved[d] + "\n" + sugg[d] and row["Version"] == 2, f"Append: stored header {row}")
                elif name == "replace":
                    self.press_action(page, "pendingReplace")
                    st = self.ed(page)
                    check(P, st["value"] == sugg[d] and not st["ro"], f"Replace: editor value {st['value']!r}")
                    status = self.save(page)
                    check(P, status == 200, f"saving the replacing text answered {status}")
                    self.wait_ed_gone(page)
                    row = self.ft("header", d, 0)
                    check(P, row is not None and row["Text"] == sugg[d] and row["Version"] == 2, f"Replace: stored header {row}")
                else:
                    other = [a for a in st["actions"] if a not in ("pendingAppend", "pendingReplace")]
                    check(P, len(other) == 1, f"Cancel: cannot tell the Cancel button among {st['actions']}")
                    self.press_action(page, other[0])
                    check(P, self.wait_ed_gone(page), "Cancel: the editor did not close")
                    row = self.ft("header", d, 0)
                    check(P, row == before and row["Text"] == saved[d] and row["Version"] == 1, f"Cancel: stored header {row} (was {before})")
                    check(P, not log.posts(mark), f"Cancel: wrote {log.posts(mark)}")
        with Section(P, "SH03a/no-legacy-write"):
            check(P, db.count("CalendarDayNotes") == notes0, f"Quick Entry day notes wrote CalendarDayNotes rows: {notes0} -> {db.count('CalendarDayNotes')}")
        with Section(P, "SH03a/restore-mode"):
            self.select_mode(page, "regular")

    def case_sh03b(self):
        P, rec = self.problems["SH03b"], self.ev["cases"].setdefault("SH03b", {})
        i = self.ids
        self.pace(WRITER, 10)
        page, net, log = self.shifts(WRITER, "s3")
        with Section(P, "SH03b/old-client-post"):
            notes0 = db.count("CalendarDayNotes")
            body = {"date": self.w.d(3), "text": self.tag("old client day note"), "moleculeId": i.mol, "jobTypeId": i.jt, "tabId": None}
            with self.allow(page, 400):
                res = K.api_post(page, "/Api/Calendar/QuickAddDayNote", body)
            rec["answer"] = {"status": res["status"], "json": res["json"]}
            j = res["json"] or {}
            check(P, res["status"] == 400, f"POST QuickAddDayNote with the switch ON answered {res['status']}: {res['body'][:160]!r}")
            check(P, j.get("success") is False and j.get("error") == "LEGACY_WRITE_DISABLED", f"answer body {j}")
            check(P, j.get("message") == self.en["LegacyWrite_Disabled"], f"answer message {j.get('message')!r}, expected the resource text")
            check(P, db.count("CalendarDayNotes") == notes0, "the rejected old-client request wrote a day note")
            check(P, db.count("CalendarDayNotes", "Text LIKE ?", (f"%{self.label}%",)) == 0, "a labelled day note exists")

    # ------------------------------------------------------------------------------------------------------------ UI03
    def case_ui03a(self):
        P, rec = self.problems["UI03a"], self.ev["cases"].setdefault("UI03a", {})
        i = self.ids
        e0, e1, e2 = self.e(0), self.e(1), self.e(2)
        self.pace(WRITER, 40)
        page, net, log = self.shifts(WRITER, "u3", start=e0)
        rows = page.evaluate(ROW_IDS_JS)
        rec["rows"] = rows
        r0, r1 = rows[0], rows[1]
        with Section(P, "UI03a/enter-moves-down"):
            st = self.open_header_editor(page, e0)
            check(P, st["where"] == dlabel(e0), f"header editor names {st['where']!r}")
            mark = log.mark()
            status = self.type_save(page, self.tag("k1"), key="Enter")
            check(P, status == 200, f"Enter on the header saved with {status}")
            st = self.wait_where(page, self.where(page, r0, e0))
            check(P, st["value"] == "", f"the first row's editor opens with {st['value']!r}")
            hdr = self.ft("header", e0, 0)
            check(P, hdr is not None and hdr["Text"] == self.tag("k1"), f"stored header after Enter {hdr}")
            status = self.type_save(page, self.tag("k2"), key="Enter")
            check(P, status == 200, f"Enter on the first row saved with {status}")
            st = self.wait_where(page, self.where(page, r1, e0))
            kind_target = int(r0.split("-", 1)[1])
            row = self.ft("slot", e0, kind_target)
            check(P, row is not None and row["Text"] == self.tag("k2"), f"stored first-row slot after Enter {row}")
            n = len(log.posts(mark))
            page.keyboard.press("Shift+Enter")
            st = self.wait_where(page, self.where(page, r0, e0))
            check(P, st["value"] == self.tag("k2"), f"Shift+Enter went back to the first row: value {st['value']!r}")
            check(P, len(log.posts(mark)) == n, "Shift+Enter on an unchanged editor wrote something")
            page.keyboard.press("Escape")
            check(P, self.wait_ed_gone(page), "Escape did not close the editor")
        with Section(P, "UI03a/tab-moves-sideways"):
            self.idle(page)
            st = self.open_cell_editor(page, self.AFT, e0)
            mark = log.mark()
            status = self.type_save(page, self.tag("t1"), key="Tab")
            check(P, status == 200, f"Tab saved with {status}")
            st = self.wait_where(page, self.where(page, self.AFT, e1))
            row = self.ft("slot", e0, i.st_afternoon)
            check(P, row is not None and row["Text"] == self.tag("t1"), f"stored slot after Tab {row}")
            n = len(log.posts(mark))
            page.keyboard.press("Shift+Tab")
            st = self.wait_where(page, self.where(page, self.AFT, e0))
            check(P, st["value"] == self.tag("t1") and len(log.posts(mark)) == n, f"Shift+Tab went back: value {st['value']!r}, extra writes {len(log.posts(mark)) - n}")
            page.keyboard.press("Escape")
            check(P, self.wait_ed_gone(page), "Escape did not close the editor after Shift+Tab")
        with Section(P, "UI03a/alt-enter-newline"):
            self.idle(page)
            self.open_cell_editor(page, self.NIG, e2)
            page.keyboard.type("a")
            page.keyboard.press("Alt+Enter")
            page.keyboard.type("b")
            st = self.ed(page)
            check(P, st is not None and st["value"] == "a\nb", f"Alt+Enter: editor value {st and st['value']!r}")
            status = self.save(page)
            check(P, status == 200, f"Ctrl+Enter saved with {status}")
            self.wait_ed_gone(page)
            row = self.ft("slot", e2, i.st_night)
            check(P, row is not None and row["Text"] == "a\nb", f"stored text after Alt+Enter {row}")
        with Section(P, "UI03a/escape-cancels"):
            self.idle(page)
            self.open_cell_editor(page, self.NIG, e1)
            page.keyboard.type(self.tag("never saved"))
            mark = log.mark()
            page.keyboard.press("Escape")
            check(P, self.wait_ed_gone(page, ms=4000), f"Escape did not close a dirty editor: {self.ed(page)}")
            check(P, not log.posts(mark), f"Escape wrote {log.posts(mark)}")
            check(P, self.ft("slot", e1, i.st_night) is None, "Escape left a stored row")
            check(P, not self.draft_keys(page, f"|slot|{e1}|{i.st_night}"), f"Escape left a draft in the browser store: {self.draft_keys(page)}")
            c = self.cell(page, self.NIG, e1)
            check(P, c is not None and not c["text"], f"the cell shows text after Escape {c}")

    def case_ui03b(self):
        P, rec = self.problems["UI03b"], self.ev["cases"].setdefault("UI03b", {})
        i = self.ids
        d = self.e(2)
        self.pace(WRITER, 25)
        page, net, log = self.shifts(WRITER, "u3", start=self.e(0))
        with Section(P, "UI03b/peer-other-cell"):
            self.open_cell_editor(page, self.MOR, d)
            page.keyboard.type("typing in A ")
            origin = ui.doc_origin(page)
            nav0 = net.mark()
            self.pace(PEER, 6)
            self.peer_text("slot", d, i.st_afternoon, self.tag("peer other cell"))
            patched = ui.observe(page, CELL_HAS_JS, arg=[self.AFT, d, self.tag("peer other cell")], ms=10000)
            check(P, patched, "the peer's text did not appear in its cell while the editor was open (no live patch)")
            st = self.ed(page)
            check(P, st is not None and st["value"] == "typing in A ", f"the typed text after the peer's save: {st and st['value']!r}")
            check(P, st is not None and st["focused"], "the editor lost the focus after the peer's save")
            check(P, ui.doc_origin(page) == origin and page.evaluate(DOC_JS)["nav"] == "navigate", f"the page reloaded: {page.evaluate(DOC_JS)}")
            check(P, net.since(nav0)["navs"] == 0, f"navigations during the peer's save: {net.since(nav0)}")
            page.keyboard.type("more")
            status = self.save(page)
            check(P, status == 200, f"saving the typed text answered {status}")
            self.wait_ed_gone(page)
            row = self.ft("slot", d, i.st_morning)
            check(P, row is not None and row["Text"] == "typing in A more" and row["Version"] == 1, f"stored typed text {row}")
            peer = self.ft("slot", d, i.st_afternoon)
            check(P, peer is not None and peer["Text"] == self.tag("peer other cell"), f"the peer's text {peer}")

    def case_ui03c(self):
        P, rec = self.problems["UI03c"], self.ev["cases"].setdefault("UI03c", {})
        i = self.ids
        d_keep, d_theirs = self.e(3), self.e(4)
        self.pace(WRITER, 30)
        page, net, log = self.shifts(WRITER, "u3", start=self.e(0))
        for name, d in (("keep", d_keep), ("theirs", d_theirs)):
            with Section(P, f"UI03c/{name}"):
                self.idle(page)
                mine, theirs = self.tag(f"mine {name}"), self.tag(f"theirs {name}")
                self.open_cell_editor(page, self.MOR, d)
                page.keyboard.type(mine)
                self.pace(PEER, 6)
                self.peer_text("slot", d, i.st_morning, theirs)
                seen = ui.observe(page, "(t) => { const n = document.querySelector('.cal-ft-editor .cal-ft-editor__notices'); return !!n && !n.hidden && n.textContent.indexOf(t) >= 0; }",
                                  arg=self.en["FreeText_ChangedElsewhere"], ms=10000)
                check(P, seen, f"{name}: no 'someone else changed this text' notice while typing")
                st = self.ed(page)
                check(P, st["value"] == mine, f"{name}: the typed text changed to {st['value']!r}")
                with self.allow(page, 409):
                    page.keyboard.press("Control+Enter")
                    st = self.wait_panel(page, "keepMine")
                rec[f"{name}Panel"] = st["panel"]
                head = self.en["FreeText_Conflict_Title"].split("{0}")[0]
                check(P, head in st["panel"] and self.en["FreeText_Conflict_Theirs"] in st["panel"] and theirs in st["panel"],
                      f"{name}: the conflict panel does not show the title, 'Their text' and their text: {st['panel']!r}")
                check(P, st["value"] == mine, f"{name}: 'Your text is above': the textarea holds {st['value']!r}")
                check(P, {"keepMine", "useTheirs", "editMerged"} <= set(st["actions"]), f"{name}: conflict buttons {st['actions']}")
                check(P, self.ft("slot", d, i.st_morning)["Text"] == theirs, f"{name}: the stored text changed before a choice was made")
                if name == "keep":
                    with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                        self.press_action(page, "keepMine")
                    check(P, info.value.status == 200, f"Keep mine saved with {info.value.status}")
                    row = db.wait_for(lambda: (lambda r: r if r and r["Text"] == mine else None)(self.ft("slot", d, i.st_morning)), timeout=8.0, interval=0.3, what="the kept text")
                    check(P, row["Version"] == 2, f"Keep mine: stored {row}")
                else:
                    mark = log.mark()
                    self.press_action(page, "useTheirs")
                    st = self.ed(page)
                    check(P, st is not None and st["value"] == theirs and st["panel"] is None, f"Use theirs: editor {st and st['value']!r}, panel {st and st['panel']!r}")
                    row = self.ft("slot", d, i.st_morning)
                    check(P, row["Text"] == theirs and row["Version"] == 1 and not log.posts(mark), f"Use theirs: stored {row}, writes {log.posts(mark)}")
                if not self.wait_ed_gone(page, ms=2000):
                    page.keyboard.press("Escape")
                    check(P, self.wait_ed_gone(page), f"{name}: the editor did not close")

    def case_ui03d(self):
        P, rec = self.problems["UI03d"], self.ev["cases"].setdefault("UI03d", {})
        i = self.ids
        d = self.e(5)
        self.pace(WRITER, 30)
        page, net, log = self.shifts(WRITER, "u3", start=self.e(0))
        for name, row, target in (("use", self.MOR, i.st_morning), ("discard", self.AFT, i.st_afternoon)):
            with Section(P, f"UI03d/{name}"):
                self.idle(page)
                text = self.tag(f"unsaved {name}")
                self.open_cell_editor(page, row, d)
                page.keyboard.type(text)
                frag = f"|slot|{d}|{target}"
                page.wait_for_function("(a) => (" + DRAFT_KEYS_JS + ")(a).length > 0", arg=frag, timeout=6000)
                check(P, len(self.draft_keys(page, frag)) == 1, f"{name}: draft keys {self.draft_keys(page)}")
                self.unload_ok.add(id(page))
                n_before = len(self.unloads)
                page.reload()
                self.unload_ok.discard(id(page))
                check(P, len(self.unloads) == n_before + 1, f"{name}: a reload with an unsaved editor raised {len(self.unloads) - n_before} unload prompts, expected 1")
                ui.wait_realtime(page)
                check(P, page.evaluate(DOC_JS)["nav"] == "reload", f"{name}: navigation type {page.evaluate(DOC_JS)['nav']}")
                check(P, self.ft("slot", d, target) is None, f"{name}: the unsaved text was stored by the reload")
                check(P, len(self.draft_keys(page, frag)) == 1, f"{name}: the draft did not survive the reload: {self.draft_keys(page)}")
                self.open_cell_editor(page, row, d)
                st = self.wait_panel(page, "useRecovery")
                rec[f"{name}Panel"] = st["panel"]
                check(P, self.en["FreeText_Recovery_Offer"] in st["panel"] and text in st["panel"] and self.en["FreeText_StoredNow"] in st["panel"] and self.en["FreeText_Empty"] in st["panel"],
                      f"{name}: recovery panel {st['panel']!r}")
                check(P, {"useRecovery", "discardRecovery"} <= set(st["actions"]) and st["value"] == "", f"{name}: buttons {st['actions']}, textarea {st['value']!r}")
                if name == "use":
                    self.press_action(page, "useRecovery")
                    st = self.ed(page)
                    check(P, st["value"] == text and st["panel"] is None, f"Use draft: editor {st['value']!r}, panel {st['panel']!r}")
                    status = self.save(page)
                    check(P, status == 200, f"saving the recovered text answered {status}")
                    self.wait_ed_gone(page)
                    stored = self.ft("slot", d, target)
                    check(P, stored is not None and stored["Text"] == text and stored["Version"] == 1, f"Use draft: stored {stored}")
                else:
                    self.press_action(page, "discardRecovery")
                    st = self.ed(page)
                    check(P, st is not None and st["value"] == "" and st["panel"] is None, f"Discard draft: editor {st and st['value']!r}, panel {st and st['panel']!r}")
                    page.keyboard.press("Escape")
                    check(P, self.wait_ed_gone(page), "Discard draft: the editor did not close")
                    check(P, self.ft("slot", d, target) is None, "Discard draft: a row was stored")
                check(P, not self.draft_keys(page, frag), f"{name}: the draft is still in the browser store: {self.draft_keys(page)}")


    # ------------------------------------------------------------------------------------------------------------ SH03c / UI03e / UI03f (should)
    def case_sh03c(self):
        P, rec = self.problems["SH03c"], self.ev["cases"].setdefault("SH03c", {})
        d_empty, d_full = self.w.d(2), self.w.d(3)
        saved, drill = self.tag("saved for held enter"), self.tag("held enter drill")
        self.pace(WRITER, 25)
        page, net, log = self.shifts(WRITER, "s3")
        with Section(P, "SH03c/fixtures"):
            self.fx.save_text(page, "s3c", "all", "header", self.w.day(3), 0, saved)
            self.fresh(page)
            self.select_mode(page, "quickEntry")
        for name, d in (("empty", d_empty), ("pending", d_full)):
            with Section(P, f"SH03c/{name}"):
                self.idle(page)
                ui.click_cell_body(page, self.AFT, d)
                page.wait_for_selector("input.quick-entry-input", state="visible", timeout=8000)
                page.locator("input.quick-entry-input").press_sequentially(drill)
                page.wait_for_selector(".quick-entry-dropdown .quick-entry-item--day-note", state="visible", timeout=8000)
                mark = log.mark()
                page.keyboard.down("Enter")                      # the key goes DOWN and stays down: it opens the editor
                page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="attached", timeout=8000)
                if name == "pending":
                    self.wait_panel(page, "pendingAppend")
                else:
                    self.wait_ed_ready(page)
                for _ in range(8):
                    page.keyboard.down("Enter")                  # the auto-repeat of the held key (repeat = true)
                st = self.ed(page)
                rec[name] = {"value": st["value"], "panel": st["panel"], "active": st["active"]}
                check(P, st is not None, f"{name}: the editor closed under the held Enter")
                check(P, not log.posts(mark), f"{name}: a held Enter wrote {log.posts(mark)}")
                if name == "empty":
                    check(P, st["value"] == drill and st["panel"] is None, f"{name}: the held Enter changed the editor: value {st['value']!r}, panel {st['panel']!r}")
                else:
                    check(P, st["ro"] and st["panel"] is not None and st["value"] == saved, f"{name}: the held Enter answered the pending panel: value {st['value']!r}, read-only {st['ro']}")
                page.keyboard.up("Enter")
                page.keyboard.press("Escape")
                check(P, self.wait_ed_gone(page), f"{name}: Escape did not close the editor")
                row = self.ft("header", d, 0)
                check(P, (row is None) if name == "empty" else (row is not None and row["Text"] == saved and row["Version"] == 1), f"{name}: stored header after the held Enter {row}")
        with Section(P, "SH03c/restore-mode"):
            self.select_mode(page, "regular")

    def case_ui03e(self):
        P, rec = self.problems["UI03e"], self.ev["cases"].setdefault("UI03e", {})
        i = self.ids
        d_h, d1, d2 = self.e(3), self.e(3), self.e(4)
        hebrew = "\u05e9\u05dc\u05d5\u05dd \u05e2\u05d5\u05dc\u05dd " + self.label
        self.pace(OTHER, 25)
        page, net, log = self.shifts(OTHER, "he", start=self.e(0), culture="he-IL")
        facts = page.evaluate("() => ({ dir: document.documentElement.getAttribute('dir'), lang: document.documentElement.getAttribute('lang'), w: window.innerWidth })")
        rec["page"] = facts
        with Section(P, "UI03e/page"):
            check(P, facts["dir"] == "rtl", f"he-IL page dir is {facts['dir']!r}")
        with Section(P, "UI03e/header-hebrew"):
            st = self.open_header_editor(page, d_h)
            check(P, 0 <= st["rect"]["l"] and st["rect"]["l"] + st["rect"]["w"] <= facts["w"] + 1, f"the editor is outside the viewport: {st['rect']}")
            status = self.type_save(page, hebrew)
            check(P, status == 200, f"saving Hebrew header text answered {status}")
            self.wait_ed_gone(page)
            row = self.ft("header", d_h, 0)
            check(P, row is not None and row["Text"] == hebrew, f"stored Hebrew header {ascii(row)}")
        with Section(P, "UI03e/tab-next-date"):
            self.idle(page)
            st1 = self.open_cell_editor(page, self.AFT, d1)
            cell1 = page.evaluate("([r, d]) => { const b = document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + d + '\"]').getBoundingClientRect(); return { l: b.left, w: b.width }; }", [self.AFT, d1])
            cell2 = page.evaluate("([r, d]) => { const b = document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + d + '\"]').getBoundingClientRect(); return { l: b.left, w: b.width }; }", [self.AFT, d2])
            rec["cells"] = {"d1": cell1, "d2": cell2}
            check(P, cell2["l"] < cell1["l"], f"RTL layout: the next date's cell is not to the left ({cell1} / {cell2})")
            old_where = st1["where"]
            status = self.type_save(page, "rtl tab", key="Tab")
            check(P, status == 200, f"Tab saved with {status}")
            page.wait_for_function("(w) => { const x = document.querySelector('.cal-ft-editor .cal-ft-editor__where'); return !!x && x.textContent.replace(/\\s+/g, ' ').trim() !== w; }", arg=old_where, timeout=10000)
            st2 = self.wait_ed_ready(page)
            rec["tabRects"] = {"from": st1["rect"], "to": st2["rect"]}
            mid = st2["rect"]["l"] + st2["rect"]["w"] / 2
            check(P, cell2["l"] - 2 <= mid <= cell2["l"] + max(cell2["w"], st2["rect"]["w"]) + 2, f"the editor after Tab is not over the NEXT date's cell: {st2['rect']} vs {cell2}")
            check(P, st2["rect"]["l"] < st1["rect"]["l"], f"after Tab the editor did not move left: {st1['rect']} -> {st2['rect']}")
            saved = self.ft("slot", d1, i.st_afternoon)
            check(P, saved is not None and saved["Text"] == "rtl tab", f"stored text after Tab {ascii(saved)}")
            url0, mark = page.url, net.mark()
            page.keyboard.type("x")
            page.keyboard.press("Alt+ArrowLeft")
            page.keyboard.press("Alt+ArrowRight")
            check(P, page.url == url0 and net.since(mark)["navs"] == 0 and net.since(mark)["doc"] == 0, f"Alt+Arrow in the editor moved the period: {page.url} {net.since(mark)}")
            st3 = self.ed(page)
            check(P, st3 is not None and st3["value"] == "x", f"Alt+Arrow changed the typed text: {st3 and st3['value']!r}")
            page.keyboard.press("Escape")
            check(P, self.wait_ed_gone(page), "Escape did not close the editor")

    PHONE = {"viewport": {"width": 412, "height": 915}, "has_touch": True, "is_mobile": True}

    def phone_mode(self, page, mode, problems):
        """The mode selector of a phone lives in the Tools sheet (the toolbar one is hidden under 768 px): open it, tap the option, wait for the mode."""
        page.evaluate("() => { window.scrollTo(0, 0); }")
        page.locator(".cal-toolbar__overflow-trigger").first.tap()
        opt = page.locator(f'#calendarToolsSheetBody [data-calendar-mode-option="{mode}"]').first
        opt.wait_for(state="visible", timeout=8000)
        opt.tap()
        page.wait_for_function("(m) => window.CalendarModes && window.CalendarModes.effective() === m", arg=mode, timeout=8000)
        check(problems, ui.observe(page, "() => !document.querySelector('#calendarToolsSheet.bottom-sheet--open')", ms=4000), f"the Tools sheet stayed open after choosing {mode}")

    def phone_tap(self, page, row, d):
        """A real touch tap on a free point of a cell.  Locator.tap with a position: on a phone the layout viewport (508 px) is wider than the screen (412 px), so
        page.touchscreen.tap(x, y) lands elsewhere (measured, case UI03f)."""
        ui.reveal_row(page, row)
        pt = page.evaluate(TOUCH_POINT_JS, [row, d])
        if not pt.get("found") or pt.get("x") is None:
            raise AssertionError(f"no free point in {row} {d}: {pt}")
        page.locator(ui.cell_selector(row, d)).first.tap(position={"x": pt["dx"], "y": pt["dy"]})
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
        return self.wait_ed_ready(page)

    def case_ui03f(self):
        P, rec = self.problems["UI03f"], self.ev["cases"].setdefault("UI03f", {})
        i = self.ids
        d, row = self.e(3), self.NIG
        self.pace(WRITER, 20)
        page, net, log = self.shifts(WRITER, "touch", start=self.e(0), **self.PHONE)
        with Section(P, "UI03f/free-text-mode"):
            self.phone_mode(page, "freeText", P)
        with Section(P, "UI03f/tap-save"):
            st = self.phone_tap(page, row, d)
            check(P, st["fullscreen"], f"a tap on a cell did not open the full-screen editor: {st['rect']}")
            check(P, st["where"] == self.where(page, row, d), f"the editor names {st['where']!r}")
            mark = log.mark()
            page.keyboard.type("a")
            page.keyboard.press("Enter")
            page.keyboard.type("b")
            st = self.ed(page)
            check(P, st["value"] == "a\nb" and not log.posts(mark), f"Enter in the full-screen editor: value {st['value']!r}, writes {log.posts(mark)}")
            check(P, {"commit", "escape"} <= set(st["actions"]), f"Save / Cancel buttons are missing: {st['actions']}")
            with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                page.locator('.cal-ft-editor [data-ft-action="commit"]').first.tap()
            check(P, info.value.status == 200, f"the Save button answered {info.value.status}")
            check(P, self.wait_ed_gone(page), "the editor did not close after Save")
            row_db = self.ft("slot", d, i.st_night)
            check(P, row_db is not None and row_db["Text"] == "a\nb", f"stored text {row_db}")
        with Section(P, "UI03f/reopen"):
            self.idle(page)
            st = self.phone_tap(page, row, d)
            check(P, st["value"] == "a\nb", f"the second tap shows {st['value']!r}")
            page.keyboard.press("Escape")                # test hygiene: a phone has no Escape key, the touch Cancel is the case UI03g
            check(P, self.wait_ed_gone(page, ms=4000), "Escape did not close the editor")
        with Section(P, "UI03f/restore-mode"):
            self.phone_mode(page, "regular", P)

    def case_ui03g(self):
        P, rec = self.problems["UI03g"], self.ev["cases"].setdefault("UI03g", {})
        i = self.ids
        d, row = self.e(4), self.NIG
        self.pace(WRITER, 20)
        page, net, log = self.shifts(WRITER, "touch", start=self.e(0), **self.PHONE)
        with Section(P, "UI03g/cancel-by-touch"):
            self.phone_mode(page, "freeText", P)
            st = self.phone_tap(page, row, d)
            page.keyboard.type("zzz")
            geo = page.evaluate("""() => { const vv = window.visualViewport; const r = a => { const b = document.querySelector('.cal-ft-editor [data-ft-action="' + a + '"]'); if (!b) return null; const x = b.getBoundingClientRect();
                return { l: Math.round(x.left), r: Math.round(x.right), t: Math.round(x.top), b: Math.round(x.bottom) }; };
                return { screenW: vv ? vv.width : innerWidth, screenH: vv ? vv.height : innerHeight, layoutW: innerWidth, commit: r('commit'), escape: r('escape') }; }""")
            rec["geometry"] = geo
            visible = all(geo[k] is not None and geo[k]["l"] >= 0 and geo[k]["r"] <= geo["screenW"] and geo[k]["b"] <= geo["screenH"] for k in ("commit", "escape"))
            if not visible:
                self.finding("B1-F3", "medium", "At 412x915 touch emulation the full-screen Free Text editor's Cancel button is off the screen: the page's layout viewport is wider than the screen "
                             "(the shell's .app-header-right is 467 px wide, so Chromium lays the page out at 508 px) and the fixed editor spans it; Save sits at x 337-407, Cancel at x 414-496 of a 412 px "
                             "screen. A Cancel by touch is not possible (Playwright: Save intercepts the tap). Cause is the shell header overflow, not the editor's own code; whether a real phone "
                             "lays the page out the same way is unverified", geometry=geo)
            check(P, visible, f"the editor's Save / Cancel buttons are not both on the screen: {geo}")
            mark = log.mark()
            if visible:
                page.locator('.cal-ft-editor [data-ft-action="escape"]').first.tap()
            else:
                page.keyboard.press("Escape")            # test hygiene only: the case already failed above
            check(P, self.wait_ed_gone(page, ms=4000), f"the editor did not close: {self.ed(page)}")
            check(P, not log.posts(mark) and self.ft("slot", d, i.st_night) is None, f"Cancel wrote {log.posts(mark)} / stored {self.ft('slot', d, i.st_night)}")
        with Section(P, "UI03g/restore-mode"):
            self.phone_mode(page, "regular", P)

    # ------------------------------------------------------------------------------------------------------------ UI06
    def enter_draft(self, page):
        page.locator("#enterDraftBtn").click()
        page.wait_for_url("**DraftMode=true**", timeout=20000)
        page.wait_for_load_state("networkidle")
        sid = page.evaluate("() => window.__draftSessionId")
        if not sid:
            raise AssertionError("no draft session id on the Draft Mode page")
        return int(sid)

    def commit_and_leave(self, page, log):
        """Press Commit and wait for the page to leave Draft Mode.  The commit's own realtime event makes the drafter's page re-read the changed cells with the session id it
        still holds: the server answers 409 DRAFT_INACTIVE and the client falls back to a live read (``readsLive`` of calendar-draft-commit.js, UI-06 by design).  That 409 is the
        designed signal, not a failure: it is allowed on THIS page for exactly this window and the requests are recorded.  -> the fragment requests seen."""
        mark = log.mark()
        with self.allow(page, 409):
            page.locator("#commitDraftBtn").click()
            page.wait_for_url(lambda u: "DraftMode" not in u, timeout=20000)
            page.wait_for_load_state("networkidle")
        return log.since(mark, "GET", "CellFragment")

    def case_ui06a(self):
        P, rec = self.problems["UI06a"], self.ev["cases"].setdefault("UI06a", {})
        i = self.ids
        d = self.e(6)
        text = self.tag("staged text")
        self.pace(WRITER, 40)
        page, net, log = self.shifts(WRITER, "d", start=self.e(0))
        sid = None
        with Section(P, "UI06a/stage"):
            sid = self.enter_draft(page)
            rec["session"] = sid
            self.idle(page)
            st = self.open_cell_editor(page, self.AFT, d)
            check(P, st["draft"], "the editor does not say it is a draft in Draft Mode")
            mark = log.mark()
            page.keyboard.type(text)
            status = self.save(page, route="Annotations/Draft/FreeText")
            check(P, status == 200, f"staging the text answered {status}")
            self.wait_ed_gone(page)
            check(P, not log.posts(mark, "Annotations/FreeText"), f"a LIVE FreeText write was made while staging: {log.posts(mark)}")
            check(P, self.ft("slot", d, i.st_afternoon) is None, "a live row exists after staging")
            staged = [r for r in self.draft_rows() if r["Date"] == d and r["TargetId"] == i.st_afternoon]
            check(P, len(staged) == 1 and staged[0]["Text"] == text and staged[0]["AnchorKind"] == 3, f"staged rows {staged}")
            c = self.cell(page, self.AFT, d)
            check(P, c is not None and c["draft"] and c["text"] and text in c["text"], f"the drafter's cell shows {c}")
        with Section(P, "UI06a/colleague-does-not-see"):
            cpage, cnet, clog = self.shifts(PEER, "c", start=self.e(0))
            c = self.cell(cpage, self.AFT, d)
            check(P, c is not None and not c["text"] and not c["draft"], f"the colleague sees {c}")
        with Section(P, "UI06a/commit"):
            mark = log.mark()
            frags = self.commit_and_leave(page, log)
            rec["fragmentReadsAfterCommit"] = frags
            posts = [r for r in log.since(mark, "POST") if "Calendar/Table" in r["p"]]
            rec["commitPosts"] = posts
            check(P, db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sid,)) == 1, f"the draft session status after the commit is {db.scalar('SELECT Status FROM DraftSessions WHERE Id = ?', (sid,))}, expected 1 (committed)")
            check(P, len(posts) == 1 and "CommitDraft" in posts[0]["q"] and posts[0]["status"] == 200, f"commit requests {posts}")
            preview = log.since(mark, "GET", "CommitPreview")
            rec["preview"] = preview
            check(P, preview and all(r["status"] == 200 for r in preview), f"preview requests {preview}")
            row = self.ft("slot", d, i.st_afternoon)
            check(P, row is not None and row["Text"] == text and row["Version"] == 1, f"stored after the commit {row}")
            check(P, page.locator(".cal-clash").count() == 0, "a clash dialog is showing after a clean commit")
            live = ui.observe(cpage, CELL_HAS_JS, arg=[self.AFT, d, text], ms=8000)
            rec["colleagueLivePatched"] = live
            if not live:
                self.fresh(cpage)
            c = self.cell(cpage, self.AFT, d)
            check(P, c is not None and c["text"] and text in c["text"] and not c["draft"], f"after the commit the colleague sees {c}")

    def case_ui06b(self):
        P, rec = self.problems["UI06b"], self.ev["cases"].setdefault("UI06b", {})
        i = self.ids
        d = self.e(6)
        y1, y2 = (self.MOR, i.st_morning), (self.NIG, i.st_night)
        draft1, draft2, live1, live2 = self.tag("draft Y1"), self.tag("draft Y2"), self.tag("live Y1"), self.tag("live Y2")
        self.pace(WRITER, 30)
        page, net, log = self.shifts(WRITER, "d", start=self.e(0))
        with Section(P, "UI06b/stage"):
            sid = self.enter_draft(page)
            rec["session"] = sid
            for (row, target), text in ((y1, draft1), (y2, draft2)):
                self.idle(page)
                self.open_cell_editor(page, row, d)
                status = self.type_save(page, text, route="Annotations/Draft/FreeText")
                check(P, status == 200, f"staging {text!r} answered {status}")
                self.wait_ed_gone(page)
            staged = [r for r in self.draft_rows() if r["DraftSessionId"] == sid]
            check(P, len(staged) == 2, f"staged rows of the session {staged}")
            check(P, self.ft("slot", d, y1[1]) is None and self.ft("slot", d, y2[1]) is None, "a live row exists after staging")
        with Section(P, "UI06b/colleague-live-edit"):
            self.pace(PEER, 10)
            self.peer_text("slot", d, y1[1], live1)
            self.peer_text("slot", d, y2[1], live2)
            changed = ui.observe(page, "([r, d]) => !!document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + d + '\"] .cal-annot__draft--live-changed')", arg=[y1[0], d], ms=10000)
            rec["liveChangedBadge"] = changed
            check(P, changed, "the drafter's cell does not say the text changed live")
        with Section(P, "UI06b/clash-cancel"):
            page.locator("#commitDraftBtn").click()
            page.wait_for_selector(".cal-clash", state="visible", timeout=15000)
            items = page.evaluate("() => Array.from(document.querySelectorAll('.cal-clash__item')).map(it => ({ text: it.innerText.replace(/\\s+/g, ' '), radios: Array.from(it.querySelectorAll('input.cal-clash__radio')).map(r => r.value) }))")
            rec["clashItems"] = items
            title = page.evaluate("() => { const t = document.querySelector('.cal-clash'); return t ? t.innerText.replace(/\\s+/g, ' ') : ''; }")
            check(P, self.en["DraftClash_Title"] in title, f"clash dialog title {title[:80]!r}")
            check(P, len(items) == 2 and all(set(x["radios"]) == {"keepLive", "useDraft"} for x in items), f"clash items {items}")
            check(P, any(draft1 in x["text"] and live1 in x["text"] for x in items) and any(draft2 in x["text"] and live2 in x["text"] for x in items),
                  f"the clash items do not show both sides of each cell: {items}")
            check(P, all(self.en["DraftClash_KindFreeText"] in x["text"] for x in items), f"clash item kind labels {items}")
            check(P, page.evaluate("() => document.querySelector('.cal-clash__confirm').disabled"), "Confirm is enabled before any clash is answered")
            page.locator(".cal-clash__item").nth(0).locator("input.cal-clash__radio").first.check()
            check(P, page.evaluate("() => document.querySelector('.cal-clash__confirm').disabled"), "Confirm is enabled with one of two clashes answered")
            page.locator(".cal-clash__cancel").click()
            check(P, ui.observe(page, "() => !document.querySelector('.cal-clash')", ms=4000), "Cancel did not close the clash dialog")
            check(P, "DraftMode=true" in page.url, f"Cancel left Draft Mode: {page.url}")
            status = db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sid,))
            check(P, status == 0, f"the draft session status after Cancel is {status}, expected 0 (active)")
            check(P, len([r for r in self.draft_rows() if r["DraftSessionId"] == sid]) == 2, "Cancel changed the staged rows")
            check(P, self.ft("slot", d, y1[1])["Text"] == live1 and self.ft("slot", d, y2[1])["Text"] == live2, "Cancel changed the live texts")
        with Section(P, "UI06b/clash-resolve"):
            mark = log.mark()
            page.locator("#commitDraftBtn").click()
            page.wait_for_selector(".cal-clash", state="visible", timeout=15000)
            items = page.evaluate("() => Array.from(document.querySelectorAll('.cal-clash__item')).map(it => it.innerText.replace(/\\s+/g, ' '))")
            ix1 = next(n for n, t in enumerate(items) if draft1 in t)
            ix2 = next(n for n, t in enumerate(items) if draft2 in t)
            page.locator(".cal-clash__item").nth(ix1).locator('input.cal-clash__radio[value="keepLive"]').check()
            page.locator(".cal-clash__item").nth(ix2).locator('input.cal-clash__radio[value="useDraft"]').check()
            check(P, not page.evaluate("() => document.querySelector('.cal-clash__confirm').disabled"), "Confirm is still disabled with every clash answered")
            with self.allow(page, 409):
                page.locator(".cal-clash__confirm").click()
                page.wait_for_url(lambda u: "DraftMode" not in u, timeout=20000)
                page.wait_for_load_state("networkidle")
            rec["fragmentReadsAfterCommit"] = log.since(mark, "GET", "CellFragment")
            check(P, db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sid,)) == 1, "the draft session is not committed after the dialog's Confirm")
            posts = [r for r in log.since(mark, "POST") if "Calendar/Table" in r["p"]]
            check(P, len(posts) == 1 and "CommitDraft" in posts[0]["q"] and posts[0]["status"] == 200, f"commit requests {posts}")
            r1, r2 = self.ft("slot", d, y1[1]), self.ft("slot", d, y2[1])
            check(P, r1 is not None and r1["Text"] == live1, f"Keep live: Y1 stored {r1}")
            check(P, r2 is not None and r2["Text"] == draft2 and r2["Version"] == 2, f"Use my draft: Y2 stored {r2}")
            c1, c2 = self.cell(page, y1[0], d), self.cell(page, y2[0], d)
            check(P, c1 is not None and c1["text"] and live1 in c1["text"] and not c1["draft"], f"after the commit Y1 shows {c1}")
            check(P, c2 is not None and c2["text"] and draft2 in c2["text"] and not c2["draft"], f"after the commit Y2 shows {c2}")

    # ------------------------------------------------------------------------------------------------------------ SH01d (switch OFF)
    def case_sh01d(self):
        P, rec = self.problems["SH01d"], self.ev["cases"].setdefault("SH01d", {})
        i = self.ids
        d1 = self.w.d(1)
        legacy = self.tag("off legacy day note")
        self.pace(WRITER, 25)
        page, net, log = self.shifts(WRITER, "off")
        with Section(P, "SH01d/page"):
            facts = page.evaluate("""() => { const g = document.querySelector('.excel-calendar'); const q = s => document.querySelectorAll(s).length;
                return { grid: !!g, enabledAttr: g ? g.hasAttribute('data-annotations-enabled') : null, pencils: q('.cal-annot__edit'), annot: q('.cal-annot'), annotText: q('.cal-annot__text'),
                  markers: q('.cal-notes-marker'), chips: q('.cal-ctx-ind'), aside: !!document.getElementById('calCellNotesAside') && !document.getElementById('calCellNotesAside').hidden,
                  modes: Array.from(document.querySelectorAll('[data-calendar-mode-option]')).map(o => o.getAttribute('data-calendar-mode-option')) }; }""")
            rec["page"] = facts
            check(P, facts["grid"] and not facts["enabledAttr"], f"switch OFF: the grid carries data-annotations-enabled {facts}")
            check(P, not (facts["pencils"] or facts["annot"] or facts["annotText"] or facts["markers"] or facts["chips"]), f"switch OFF: annotation UI is on the page {facts}")
            check(P, not page.evaluate(HEADER_HAS_JS, [d1, self.tag("header text")]), "switch OFF: the stored header text of the day is shown")
            ui.reveal_row(page, self.MOR)
            page.focus(ui.cell_selector(self.MOR, d1))
            page.keyboard.press("F2")
            check(P, not ui.observe(page, "() => !!document.querySelector('.cal-ft-editor')", ms=1500), "switch OFF: F2 opened the Free Text editor")
            page.keyboard.press("Shift+F2")
            check(P, not ui.observe(page, "() => { const a = document.getElementById('calCellNotesAside'); return !!a && !a.hidden; }", ms=1500), "switch OFF: Shift+F2 opened the notes panel")
        with Section(P, "SH01d/endpoints"):
            q = f"scope={self.scope_key()}&kind=header&date={d1}&target=0"
            res = self.get(WRITER, b1_kit.API + "Cell?" + q, deliberate=(404,))
            check(P, res["status"] == 404, f"switch OFF: GET Cell answered {res['status']}")
            rows0 = db.count("CalendarFreeTexts")
            res = self.post(WRITER, "FreeText", {"scope": self.scope_key(), "kind": "header", "date": d1, "target": 0, "text": self.tag("off write"), "baseVersion": 0}, deliberate=(404,))
            check(P, res["status"] == 404, f"switch OFF: POST FreeText answered {res['status']}")
            check(P, db.count("CalendarFreeTexts") == rows0, "switch OFF: a POST FreeText wrote a row")
        with Section(P, "SH01d/legacy-quick-entry"):
            notes0 = db.count("CalendarDayNotes")
            check(P, ui.qe_available(page), "switch OFF: the page has no Quick Entry toggle")
            ui.qe_on(page)
            ui.click_cell_body(page, self.AFT, d1)
            ui.qe_type(page, legacy)
            with ui.wait_response(page, "QuickAddDayNote", method="POST") as info:
                page.locator(".quick-entry-dropdown .quick-entry-item--day-note").click()
            check(P, info.value.status == 200, f"switch OFF: the legacy day note answered {info.value.status}")
            ids_ = [r["Id"] for r in db.q("SELECT Id FROM CalendarDayNotes WHERE Text LIKE ?", (f"%{legacy}%",))]
            self.fx.day_notes.extend(ids_)
            check(P, db.count("CalendarDayNotes") == notes0 + 1 and len(ids_) == 1, f"switch OFF: day notes {notes0} -> {db.count('CalendarDayNotes')}")
            check(P, not page.evaluate("() => !!document.querySelector('.cal-ft-editor')"), "switch OFF: the Free Text editor opened for a day note")
            # the app refreshes the grid in place after a day note (fetch of the page URL): let it finish before the next navigation, else the navigation
            # aborts that fetch and calendar-inline-edit.js logs "[InlineEdit] API Error: TypeError: Failed to fetch" (seen once in two runs; a test race, not a finding)
            check(P, self.idle(page), "switch OFF: the in-place grid refresh after the legacy day note did not finish")
            ui.qe_off(page)
            self.fresh(page)
            shown = page.evaluate(scn.HEADER_NOTES_JS, d1)
            rec["legacyHeaderNotes"] = shown
            check(P, any(legacy in (n["t"] or "") for n in shown), f"switch OFF: the legacy day note is not shown in the header {shown}")

    # ------------------------------------------------------------------------------------------------------------ run
    def reset_page_state(self):
        for k in list(self.pages):
            page = self.pages[k][1]
            try:
                self.close_all(page)
            except Exception:  # noqa: BLE001 - a closed page: nothing to close
                pass


ON_CASES = ("SH01a", "SH01b", "SH01c", "SH02", "SH03a", "SH03b", "SH03c", "UI03a", "UI03b", "UI03c", "UI03d", "UI03e", "UI03f", "UI03g", "UI06a", "UI06b")
OFF_CASES = ("SH01d",)
CASE_FN = {c: f"case_{c.lower()}" for c in ON_CASES + OFF_CASES}


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity(__file__))
    here = os.path.dirname(os.path.abspath(__file__))
    with open(os.path.join(here, "b1_kit.py"), "rb") as f:
        ev["b1KitSha256"] = hashlib.sha256(f.read()).hexdigest()
    all_cases = ON_CASES + OFF_CASES
    by_lower = {c.lower(): c for c in all_cases}
    wanted = [by_lower.get(c.strip().lower(), c.strip()) for c in (ctx.args.get("cases") or ",".join(all_cases)).split(",") if c.strip()]
    bad = [c for c in wanted if c not in all_cases]
    if bad:
        raise common.ConfigError(f"--arg cases={ctx.args.get('cases')}: unknown case(s) {bad}; known: {list(all_cases)}")
    partial = set(wanted) != set(all_cases)
    ev["casesRequested"], ev["partialRun"] = wanted, partial
    r.initial_switch = r.switch_row()
    ev["initialSwitch"] = r.initial_switch
    ev["otherLaneBefore"] = K.other_lane()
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
                getattr(r, CASE_FN[c])()
            timing[c] = round(time.monotonic() - t0, 1)
            try:
                r.reset_page_state()
            except Exception as ex:  # noqa: BLE001 - recorded
                r.problems[c].append(f"{c}: closing what the case left open failed: {err_text(ex)}")

    try:
        with Section(r.problems["setup"], "setup"):
            before = db.table_digests(B1_TABLES)
            ev["auditBefore"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
        go(ON_CASES, True)
        go(OFF_CASES, False)
    finally:
        ev["timingSeconds"] = timing
        for k in list(r.pages):
            r.drop_page(*k)
        try:
            if r.initial_switch is not None and r.switch_row() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
            elif r.initial_switch is None and r.switch_row():
                r.set_switch(False)
        except Exception as ex:  # noqa: BLE001 - recorded: the cleanup must still run
            r.problems["setup"].append(f"the switch was not put back to {r.initial_switch}: {err_text(ex)}")
        try:
            leftovers = r.remove_b1_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err_text(ex)}
        try:
            r.restore_languages()
        except Exception as ex:  # noqa: BLE001 - recorded
            r.problems["setup"].append(f"the language restore failed: {err_text(ex)}")
        after = db.table_digests(B1_TABLES)
        ev["finalSwitch"] = r.switch_row()
        ev["auditAfter"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
        ev["otherLaneAfter"] = K.other_lane()
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    cases = {}
    for case in CASES:
        probs = r.problems[case]
        ran = case == "setup" or case in wanted
        cases[case] = {"result": ("PASS" if not probs else "FAIL") if ran else "NOT RUN", "problems": probs, "what": DESC.get(case)}
    for c, v in cases.items():
        r.ev["cases"].setdefault(c, {}).update(v)
    problems = [p for c, probs in r.problems.items() for p in probs]
    if r.page_errors:
        problems.append(f"uncaught page errors: {r.page_errors[:5]}")
    if r.dialogs:
        problems.append(f"native dialogs opened: {r.dialogs[:5]}")
    stray = [u for u in r.unloads if not u["expected"]]
    if stray:
        problems.append(f"unexpected beforeunload prompts: {stray[:5]}")
    if r.console_errors:
        problems.append(f"console errors: {r.console_errors[:5]}")
    if r.unexpected:
        problems.append(f"unexpected failed requests ({len(r.unexpected)}): {r.unexpected[:6]}")
    if r.csp:
        problems.append(f"CSP reports: {r.csp[:3]}")
    if leftovers and "cleanupFailed" in leftovers:
        problems.append(f"the cleanup itself failed: {leftovers['cleanupFailed']}")
    elif leftovers and any(v for k, v in leftovers.items() if isinstance(v, int)):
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
    return {"build": sha7, "cases": summary, "cleanup": leftovers}
