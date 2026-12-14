"""QA-02b lane 1 - the 17 gap cases of the QA-02 matrix manifest that no earlier spec proves (``qa02_matrix_manifest.md``, section "Gap cases for QA-02b / Lane 1").
Feature switch ``FF_CALENDAR_ANNOTATIONS`` stays ON for the whole run (set at the start when the DB copy has it OFF, put back at the end).

Cases (``--arg cases=L1-01,L1-05`` runs a subset - a development run, not a verdict):

* ``L1-01`` slot lifecycle: slot text + Cell Notes on an empty Monday Morning write no instance / assignment; assign through the ``+`` sheet and remove through the chip x
  keep the text and all notes; By Person shows the chip indicator and its own person-day marker (1, not 4).
* ``L1-02`` the ROW-LESS calendar (System / BR) in en and he: header Free Text through the pencil, header Cell Note through Shift+F2, scope keys, the "no shifts" message stays.
* ``L1-03`` typing a colleague's name / "vacation" / "day at beach" in Free Text mode writes nothing but FreeText rows; the text is shown literally.
* ``L1-04`` key matrix: the editor keys in he-IL (RTL mirrors LTR), Quick Entry keys unchanged, F2 / Shift+F2 / pencil in Regular and Quick Entry, the read-only viewer gets none,
  arrows + Enter in Regular (LTR and RTL), the focus is never BODY after a close.
* ``L1-05`` forced failures: click outside / period Next / mode change save first; a 500 keeps the page, the draft and shows the retry panel; one Retry = one row; an aborted
  request keeps the text and creates no duplicate; a HELD save makes the navigation wait.
* ``L1-06`` the ``+`` of another cell is intercepted by a dirty editor: saved first, then the sheet; a failed save keeps the sheet closed; the sheet and the chip x work as today.
* ``L1-07`` 12 lines / past, today and future dates / 1001 characters (ANNOTATION_TOO_LONG); the employee on the same past slot reads, cannot edit, can add a note.
* ``L1-08`` Draft Mode: staged text and note are private, Discard leaves no rows, Commit publishes one frame per anchor, the clash dialog asks again (409), a concurrent commit
  leaves a peer's open editor alone.
* ``L1-09`` the drafter loses the grant / the tab before the commit: refused and not applied.
* ``L1-10`` a second tab shows "being edited in another tab"; logout clears the drafts; the next user in the same profile is never offered them.
* ``L1-11`` tabs at two levels (All / Geo / Tacti): scope keys, read-only cross-level lines, a deactivated tab is "removed" and refuses writes, reactivated it is back.
* ``L1-12`` a workforce molecule without job types: annotations unavailable with a hint, no write controls, no ``:tech`` key.
* ``L1-13`` Quick Entry "Add day note": a non-assigner gets the Cell Note composer, the assigner the Free Text editor.
* ``L1-14`` touch (412 en / he) and a mouse on a touch-capable 1280 px browser.
* ``L1-15`` own echo, queued saves and a second tab of the same user.
* ``L1-16`` an old client (pre-annotation JS) against the switched-on server.
* ``L1-17`` Shifts regression pack: Quick Entry assign, capacity prompt, override modal, tabs / lists / filters after an in-place refresh.

Day allocation: one calendar day (``w.d(n)``, n = 0..13, week a = 0..6, week b = 7..13) per case where a case writes on the Oren / Alhut calendar, so the anchors of two cases
never meet.  Fixtures: annotation rows, assignments / instances, draft sessions and their staged rows, stored mode preferences, grants and tabs touched by L1-09 / L1-11 -
removed (or restored) by id floor / label; the DB digest of the touched tables must equal its start value.  Run: ``run_e2e.py --lane N --only "test_qa02_gaps_l1*"
[--arg cases=...]`` (opt-in).  Messages hold ASCII only (the console is not UTF-8).
"""
import datetime
import hashlib
import os
import time
import traceback
from urllib.parse import urlsplit

import b1_kit
import common
import db
import test_b1_shifts as b1t
import test_p0_11_payloads as p11
import ui
import ui02_kit as K
from b1_kit import B1_TABLES, CELL_TEXT_JS, CHIP_IND_JS, LABELS_JS, OWNER, PEER, ROW_IDS_JS, WRITER, B1Base, PlaywrightError, PlaywrightTimeout, err_text
from ch_kit import MODES_JS
from probe_kit import check, preferred_language, set_culture
from ui04_kit import DEFAULT_LANG, EXPECTED_LANG, FOCUS_JS, identity
from ui04_kit import Section as _KitSection


class Section(_KitSection):
    """The kit's Section that names the line of THIS file in a stopped section (the kit only looks at its own frames)."""

    def __exit__(self, et, ev, tb):
        if et is not None and issubclass(et, Exception) and not issubclass(et, (common.ConfigError, common.Skip, common.Inconclusive)):
            mine = [f for f in traceback.extract_tb(tb) if os.path.basename(f.filename) == os.path.basename(__file__)]
            first = " | ".join(l.strip() for l in str(ev).splitlines()[:20] if l.strip())[:1800]
            where = f" at {os.path.basename(mine[-1].filename)}:{mine[-1].lineno}" if mine else ""
            self.problems.append(f"{self.name}: section stopped by {et.__name__}{where}: {first}")
            return True
        return super().__exit__(et, ev, tb)

TAGS = ("qa02", "gaps", "lane1", "annotations", "shifts")
DEFAULT = False

CASES = ("setup", "L1-01", "L1-02", "L1-03", "L1-04", "L1-05", "L1-06", "L1-07", "L1-08", "L1-09", "L1-10", "L1-11", "L1-12", "L1-13", "L1-14", "L1-15", "L1-16", "L1-17")
DESC = {"L1-01": "slot lifecycle: text + 3 notes, assign via + sheet, remove via chip x, By Person indicator + own marker",
        "L1-02": "row-less calendar (System / BR) en + he: header text and header Cell Note",
        "L1-03": "keyword typing in Free Text mode writes nothing but FreeText rows",
        "L1-04": "key matrix RTL + LTR, Quick Entry keys unchanged, F2 / Shift+F2 / pencil, read-only viewer, focus never BODY",
        "L1-05": "forced failures: outside click / Next / mode change save first, 500 keeps page + draft + retry panel, abort, held save",
        "L1-06": "the + of another cell is intercepted by a dirty editor (saved first / failed save keeps the sheet closed)",
        "L1-07": "12 lines, past / today / future, 1001 characters refused, employee on a past slot",
        "L1-08": "Draft Mode: private staging, discard, commit frames, clash dialog re-asks, concurrent commit vs open editor",
        "L1-09": "the drafter loses the grant / the tab before the commit",
        "L1-10": "second tab, logout clears drafts, other user in the same profile",
        "L1-11": "tabs at two levels, deactivated tab refuses writes, reactivated restores",
        "L1-12": "workforce molecule without job types: unavailable with a hint, no :tech key",
        "L1-13": "Quick Entry Add day note: non-assigner composer / assigner editor",
        "L1-14": "touch 412 (en, he) and mouse on a touch-capable 1280 px browser",
        "L1-15": "own echo, queued saves, second tab of the same user",
        "L1-16": "old client JS against the switched-on server",
        "L1-17": "Shifts regression pack: QE assign, capacity prompt, override modal, tabs / lists / filters after an in-place refresh"}

DAY = {"L1-01": 1, "L1-02": 1, "L1-03": 2, "L1-04": 3, "L1-05": 4, "L1-06": 5, "L1-07": 6, "L1-08": 7, "L1-09": 9, "L1-10": 10, "L1-11": 11, "L1-12": 1,
       "L1-13": 12, "L1-14": 13, "L1-15": 12, "L1-16": 0, "L1-17": 0}

SHEET = ".bottom-sheet.bottom-sheet--open"


HE_DAYS = ("שני", "שלישי", "רביעי", "חמישי", "שישי", "שבת", "ראשון")      # datetime.weekday(): Monday = 0


def dlabel(iso, he=False):
    """``2026-12-22`` -> ``Tuesday 22/12`` (the day label the editor names a cell by, en-US); ``he`` -> the Hebrew one (``יום שלישי 22.12``)."""
    dt = datetime.date.fromisoformat(iso)
    if he:
        return f"יום {HE_DAYS[dt.weekday()]} {dt.day:02d}.{dt.month:02d}"
    return dt.strftime("%A %d/%m")


class PostRoute:
    """A route on ``POST **/Annotations/FreeText`` of one page: ``mode`` = ``pass`` | ``500`` (answered by the route, the request never reaches the server) | ``abort_once``
    (the request fails, the mode falls back to ``pass``) | ``hold`` (kept pending in ``held``; ``release`` lets them through, fails them with 500 or aborts them).  The handler
    never blocks (only ``continue_`` / ``abort`` / ``fulfill``)."""

    BODY = '{"error":{"code":"QA_FORCED_FAILURE","message":"QA forced failure"}}'

    def __init__(self, page, pattern="**/Api/Calendar/Annotations/FreeText"):
        self.page, self.pattern = page, pattern
        self.mode, self.held, self.delayed, self.seen = "pass", [], [], 0
        page.route(pattern, self._handle)

    def _handle(self, route):
        if route.request.method != "POST":
            route.continue_()
            return
        self.seen += 1
        mode = self.mode
        if mode == "500":
            route.fulfill(status=500, content_type="application/json", body=self.BODY)
        elif mode == "abort_once":
            self.mode = "pass"
            route.abort("aborted")
        elif mode == "hold":
            self.held.append(route)
        elif mode == "delay":
            self.delayed.append((route, route.fetch()))          # the server has processed the request; the answer is kept back until ``release``
        else:
            route.continue_()

    def release(self, how="continue"):
        held, self.held, self.mode = self.held, [], "pass"
        delayed, self.delayed = self.delayed, []
        for route, response in delayed:
            route.fulfill(response=response)
        for route in held:
            if how == "500":
                route.fulfill(status=500, content_type="application/json", body=self.BODY)
            elif how == "abort":
                route.abort("aborted")
            else:
                route.continue_()
        return len(held)

    def close(self):
        self.release()
        try:
            self.page.unroute(self.pattern, self._handle)
        except PlaywrightError:
            pass


class Frames:
    """The names of the SignalR invocations a page received on the calendar hub (``AnnotationChanged`` and the like), in order.  The hook hangs on the Page and survives navigation."""

    def __init__(self, page):
        self.names = []
        page.on("websocket", self._on)

    def _on(self, ws):
        if urlsplit(ws.url).path != "/hubs/calendar":
            return
        ws.on("framereceived", self._rx)

    def _rx(self, payload):
        for rec in p11.records(p11.frame_text(payload)):
            if rec.get("type") == 1 and rec.get("target"):
                self.names.append(rec["target"])

    def mark(self):
        return len(self.names)


class Gap(B1Base):
    def __init__(self, ctx):
        super().__init__(ctx, CASES)
        i = self.ids
        self.MOR, self.AFT, self.NIG = f"shift-{i.st_morning}", f"shift-{i.st_afternoon}", f"shift-{i.st_night}"
        self.unload_stay = set()          # id(page) of the pages whose leave prompt is answered "stay" (the kit accepts it, i.e. leaves)
        self.dana = f"user-{i.subject}"
        self.dana_name = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (i.subject,))
        self.ev["rows"] = {"morning": self.MOR, "afternoon": self.AFT, "night": self.NIG, "dana": self.dana}
        self.today = datetime.date.today()
        self.grant_backup = []                   # grants L1-09 removed (put back by ``restore_fixtures``)
        self.tab_backup = []                     # (tab id, IsActive) that L1-09 / L1-11 changed

    # ------------------------------------------------------------------------------------------------------------ helpers
    QUIET2_JS = r"""() => { const bad = el => !el || !!el.closest('a, button, input, select, textarea, label, summary, [tabindex], [role=button], [role=tab], [role=menuitem], .excel-calendar, .cal-ft-editor, .bottom-dock, .modal, .bottom-sheet, [onclick]');
      for (let y = 8; y < window.innerHeight - 8; y += 16) for (let x = 8; x < window.innerWidth - 8; x += 24) { const el = document.elementFromPoint(x, y); if (!bad(el)) return { x, y, tag: el.tagName + '.' + (el.className || '') }; }
      return null; }"""

    def quiet_press(self, page):
        """A real press on a spot of the page that nothing owns (outside the editor, the grid and every control; the app header / aside background count as outside)."""
        pt = page.evaluate(self.QUIET2_JS) or page.evaluate(b1_kit.QUIET_POINT_JS)
        if pt is None:
            raise AssertionError("no quiet point on the page for an outside press")
        page.mouse.click(pt["x"], pt["y"])
        return pt

    def pace(self, persona, need=8):
        """The kit's reservation is capped by its soft limit (50 in the trailing minute); a case needing more is paced again by every call and every page it opens."""
        super().pace(persona, min(need, 40))

    def dn(self, case):
        """The day (ISO string) this case writes on, its date object and the Start of the week page that shows it."""
        n = DAY[case]
        return self.w.d(n), self.w.day(n), self.w.d(7 if n >= 7 else 0)

    def rlabel(self, page, row):
        return page.evaluate(LABELS_JS, row)["row"]

    def _on_dialog(self, d, persona, page):
        if d.type == "beforeunload" and id(page) in self.unload_stay:
            self.unloads.append({"persona": persona, "url": ui.path_of(page.url), "expected": id(page) in self.unload_ok, "answer": "stay"})
            d.dismiss()
            return
        super()._on_dialog(d, persona, page)

    def pwait(self, page, predicate, timeout, what, step_ms=200):
        """Wait for ``predicate()`` while the page's events run (route handlers, websocket frames and the request recorder are only served inside a Playwright call: a plain sleep
        loop would starve them).  ``wait_for_timeout`` is the pump; the condition is the exit."""
        deadline = time.monotonic() + timeout
        while True:
            value = predicate()
            if value:
                return value
            if time.monotonic() >= deadline:
                raise TimeoutError(f"timed out after {timeout} s waiting for {what}")
            page.wait_for_timeout(step_ms)

    def is_he(self, page):
        return (page.evaluate("() => document.documentElement.getAttribute('lang') || ''") or "").lower().startswith("he")

    def dlab(self, page, date):
        """The day label of the page's language."""
        return dlabel(date, self.is_he(page))

    def where(self, page, row, date):
        return self.dlab(page, date) if row is None else f"{self.rlabel(page, row)}, {self.dlab(page, date)}"

    def shifts(self, persona, key, culture=None, **kw):
        """The kit's ``shifts`` with the language of the persona pinned (a persona that opened a he-IL page earlier would otherwise keep that language on a later page)."""
        return super().shifts(persona, key, culture=culture or EXPECTED_LANG.get(persona, DEFAULT_LANG), **kw)

    def fresh(self, page):
        """A new document of the same URL (the stored state as a user sees it after a reload)."""
        ui.goto(page, page.url.replace(ui.base(), ""))
        ui.wait_realtime(page)

    def cell(self, page, row, date):
        return page.evaluate(CELL_TEXT_JS, [row, date])

    def type_save(self, page, text, key="Control+Enter", route="Annotations/FreeText"):
        page.keyboard.type(text)
        return self.save(page, key, route)

    def focus_now(self, page):
        return page.evaluate(FOCUS_JS)

    def counts(self, *extra):
        t = {**self.legacy_counts(), "Chores": db.count("Chores"), "OnDuties": db.count("OnDuties")}
        for name in extra:
            t[name] = db.count(name)
        return t

    def register_assignment(self, user, shift_type, date):
        """An assignment made through the UI: record it (and its instance) for the clean-up."""
        rows = db.q("SELECT a.Id AS a, a.ShiftInstanceId AS i FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId "
                    "WHERE a.UserId = ? AND si.ShiftTypeId = ? AND si.WorkDate = ?", (user, shift_type, date))
        for r in rows:
            if r["a"] not in self.fx.assignments:
                self.fx.assignments.append(r["a"])
            if r["i"] not in self.fx.instances:
                self.fx.instances.append(r["i"])
        return rows

    def add_note_ui(self, page, row, date, text, timeout=8000, route="Annotations/Note"):
        """Shift+F2 on a grid cell (``row`` None = the date header: its pencil takes the focus) -> composer -> Save.  -> the HTTP status of the save."""
        if row is None:
            loc = page.locator(f'th.excel-calendar__header-day[data-date="{date}"] .cal-annot__edit').first
            loc.scroll_into_view_if_needed()
            loc.focus()
        else:
            ui.reveal_row(page, row)
            page.focus(ui.cell_selector(row, date))
        page.keyboard.press("Shift+F2")
        page.wait_for_selector("#calNoteText", state="visible", timeout=timeout)
        page.locator("#calNoteText").press_sequentially(text)
        with ui.wait_response(page, route, method="POST") as info:
            page.locator("#calCellNotesAside [data-act=save]").click()
        status = info.value.status
        self.close_all(page)
        return status

    def notes_rows(self, scope=None, kind=None, date=None, target=None):
        """Live Cell Notes of an anchor (above the run's floor)."""
        sql, args = "SELECT Id, Text, Version, AnchorKind, TargetId, Date, ScopeKey FROM CalendarCellNotes WHERE Id > ? AND DeletedAt IS NULL", [self.max_note]
        if scope is not None:
            sql, args = sql + " AND ScopeKey = ?", args + [scope]
        if kind is not None:
            sql, args = sql + " AND AnchorKind = ?", args + [b1_kit.KIND[kind]]
        if date is not None:
            sql, args = sql + " AND Date = ?", args + [date]
        if target is not None:
            sql, args = sql + " AND TargetId = ?", args + [target]
        return db.q(sql + " ORDER BY Id", tuple(args))

    # ------------------------------------------------------------------------------------------------------------ L1-01
    def case_l101(self):
        P, rec = self.problems["L1-01"], self.ev["cases"].setdefault("L1-01", {})
        import test_p0_09_assign_scope as p09
        i = self.ids
        d, day, start = self.dn("L1-01")
        row, st = self.MOR, i.st_morning
        slot_text, n1, n2, n3, pnote = (self.tag(x) for x in ("L101 slot text", "L101 note one", "L101 note two", "L101 note three", "L101 dana person-day note"))
        self.pace(WRITER, 70)
        page, net, log = self.shifts(WRITER, "l101", start=start)
        c0 = {t: db.count(t) for t in ("ShiftInstances", "ShiftAssignments")}
        rec["counts0"] = c0
        with Section(P, "L1-01/precondition"):
            c = self.cell(page, row, d)
            check(P, c is not None and not c["chips"] and not c["marker"], f"Monday Morning is not empty / clean before the case: {c}")
        with Section(P, "L1-01/slot-text-and-notes"):
            st_ = self.open_cell_editor(page, row, d)
            check(P, st_["where"] == self.where(page, row, d), f"slot editor names {st_['where']!r}")
            status = self.type_save(page, slot_text)
            check(P, status == 200, f"saving the slot text answered {status}")
            check(P, self.wait_ed_gone(page), "the slot editor did not close")
            self.idle(page)
            s1 = self.add_note_ui(page, row, d, n1)
            check(P, s1 == 201, f"Cell Note 1 answered {s1}")
            self.idle(page)
            s2 = self.add_note_ui(page, row, d, n2)
            check(P, s2 == 201, f"Cell Note 2 answered {s2}")
            self.idle(page)
            self.fx.add_note(page, "l101-3", "all", "slot", day, st, n3)
            check(P, {t: db.count(t) for t in c0} == c0, f"annotation writes changed the instance / assignment counts: {c0} -> { {t: db.count(t) for t in c0} }")
            ft = self.ft("slot", d, st)
            notes = self.notes_rows(self.scope_key(), "slot", d, st)
            rec["stored"] = {"freeText": ft, "notes": [n["Text"] for n in notes]}
            check(P, ft is not None and ft["Text"] == slot_text, f"stored slot text {ft}")
            check(P, [n["Text"] for n in notes] == [n1, n2, n3], f"stored slot notes {[n['Text'] for n in notes]}")
            ids_ = [n["Id"] for n in notes]
        with Section(P, "L1-01/marker-3"):
            self.fresh(page)
            c = self.cell(page, row, d)
            check(P, c is not None and c["marker"] == "3" and c["text"] and slot_text in c["text"], f"after a reload the slot cell shows {c}")
        with Section(P, "L1-01/assign-through-sheet"):
            res = p09.sheet_assign(page, row, d, i.subject, self.dana_name, P, "L1-01 assign Dana")
            check(P, res["status"] == 200 and isinstance(res["json"], dict) and res["json"].get("success"), f"assigning Dana answered {res['status']} {res['json']}")
            self.register_assignment(i.subject, st, d)
            self.idle(page)
            self.fresh(page)
            c = self.cell(page, row, d)
            check(P, c is not None and str(i.subject) in c["chips"], f"Dana's chip is not in the cell after the assignment: {c}")
            check(P, c["marker"] == "3" and c["text"] and slot_text in c["text"], f"the assignment changed the slot text / marker: {c}")
            live = self.notes_rows(self.scope_key(), "slot", d, st)
            check(P, [n["Id"] for n in live] == ids_, f"the slot notes after the assignment: {[n['Id'] for n in live]} (expected {ids_})")
        with Section(P, "L1-01/by-person"):
            pg, _net, plog = self.shifts(WRITER, "l101p", mode="user", start=start)
            ui.reveal_row(pg, self.dana)
            ind = pg.evaluate(CHIP_IND_JS, [self.dana, d])
            rec["byPersonIndicator"] = ind
            check(P, len(ind) >= 1 and not any(x["hidden"] for x in ind), f"By Person: Dana's Monday chip indicator {ind}")
            s3 = self.add_note_ui(pg, self.dana, d, pnote)
            check(P, s3 == 201, f"the person-day note answered {s3}")
            prow = self.notes_rows(self.scope_key(), "person", d, i.subject)
            check(P, [n["Text"] for n in prow] == [pnote], f"stored person-day notes {[n['Text'] for n in prow]}")
            self.fresh(pg)
            ui.reveal_row(pg, self.dana)
            pc = self.cell(pg, self.dana, d)
            check(P, pc is not None and pc["marker"] == "1", f"Dana's person-day marker is {pc and pc['marker']!r} (expected 1, not the slot's 3 + 1)")
            self.drop("moladmin_oren", "l101p")
        with Section(P, "L1-01/remove-chip"):
            self.fresh(page)
            ui.reveal_row(page, row)
            btn = page.locator(f"{ui.cell_selector(row, d)} .excel-calendar__remove-btn").first      # revealed on hover only: ui.confirm_remove dispatches the click
            with ui.wait_response(page, "handler=ClearAssignment", method="POST") as info:
                ui.confirm_remove(btn)
            check(P, info.value.status == 200, f"removing the chip answered {info.value.status}")
            self.idle(page)
            self.fresh(page)
            c = self.cell(page, row, d)
            check(P, c is not None and not c["chips"], f"the chip is still there after the removal: {c}")
            check(P, c["marker"] == "3" and c["text"] and slot_text in c["text"], f"the removal changed the slot text / marker: {c}")
            live = self.notes_rows(self.scope_key(), "slot", d, st)
            ft2 = self.ft("slot", d, st)
            check(P, [n["Id"] for n in live] == ids_ and [n["Version"] for n in live] == [n["Version"] for n in notes], f"slot notes after assign + remove: {[(n['Id'], n['Version']) for n in live]}")
            check(P, ft2 is not None and ft2["Text"] == slot_text and ft2["Version"] == ft["Version"], f"slot text after assign + remove: {ft2} (was {ft})")
            # ClearAssignment keeps the slot row of the instance (UserId NULL: the same contract test_evt_04 relies on): the person is gone, the row count is the one after the assign
            left = db.scalar("SELECT COUNT(*) FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId WHERE a.UserId = ? AND si.ShiftTypeId = ? AND si.WorkDate = ?", (i.subject, st, d))
            check(P, left == 0, f"{left} assignment(s) of Dana are left on the slot after the chip x")
            check(P, db.count("ShiftAssignments") <= c0["ShiftAssignments"] + 1, f"assignments {c0['ShiftAssignments']} -> {db.count('ShiftAssignments')} after assign + remove (one emptied slot row allowed)")
            rec["afterRemove"] = {"instances": db.count("ShiftInstances"), "assignments": db.count("ShiftAssignments"), "danaRowsLeft": left}

    # ------------------------------------------------------------------------------------------------------------ L1-02
    def case_l102(self):
        P, rec = self.problems["L1-02"], self.ev["cases"].setdefault("L1-02", {})
        i = self.ids
        mol, jt = i.system_molecule, i.system_jobtype
        scope = f"shifts:{mol}:{jt}"
        inst0 = db.count("ShiftInstances")
        for culture, key, n_ in (("en-US", "l102en", 1), ("he-IL", "l102he", 2)):
            d = self.w.d(n_)
            text, note = self.tag(f"L102 {culture} header text"), self.tag(f"L102 {culture} header note")
            self.pace(OWNER, 40)
            page, net, log = self.shifts(OWNER, key, mol=mol, jt=jt, realtime=False, culture=None if culture == "en-US" else culture)
            with Section(P, f"L1-02/{culture}/page"):
                facts = page.evaluate("""() => { const g = document.querySelector('.excel-calendar'); const e = document.querySelector('.cal-empty__title');
                    return { dir: document.documentElement.getAttribute('dir'), grid: !!g, scope: g ? g.getAttribute('data-annotation-scope') : null,
                    rows: document.querySelectorAll('tbody tr[data-row-id]').length, pencils: document.querySelectorAll('th.excel-calendar__header-day .cal-annot__edit').length,
                    empty: e ? e.textContent.trim() : null }; }""")
                rec[culture] = {"page": facts}
                check(P, facts["grid"] and facts["rows"] == 0 and facts["scope"] == scope, f"{culture}: the System / BR page is not the row-less grid of {scope}: {facts}")
                check(P, facts["pencils"] == 7, f"{culture}: header pencils {facts['pencils']}")
                want_dir = "rtl" if culture == "he-IL" else "ltr"
                check(P, facts["dir"] == want_dir, f"{culture}: page dir {facts['dir']!r}")
                check(P, facts["empty"] == (self.he if culture == "he-IL" else self.en)["Calendar_Empty_NoShifts"], f"{culture}: the empty-state title is {facts['empty']!r}")
            with Section(P, f"L1-02/{culture}/header-text"):
                st = self.open_header_editor(page, d)
                status = self.type_save(page, text)
                check(P, status == 200, f"{culture}: saving the header text answered {status}")
                check(P, self.wait_ed_gone(page), f"{culture}: the header editor did not close")
                row = self.ft("header", d, 0, mol=mol, jt=jt)
                check(P, row is not None and row["Text"] == text and row["Version"] == 1, f"{culture}: stored header text {row}")
            with Section(P, f"L1-02/{culture}/header-note"):
                self.idle(page)
                status = self.add_note_ui(page, None, d, note)
                check(P, status == 201, f"{culture}: the header Cell Note (Shift+F2 on the pencil) answered {status}")
                rows = self.notes_rows(scope, "header", d, 0)
                check(P, len(rows) == 1 and rows[0]["Text"] == note, f"{culture}: stored header notes {[r['Text'] for r in rows]}")
                check(P, not db.q("SELECT 1 FROM CalendarFreeTexts WHERE ScopeKey LIKE '%tech%' OR ScopeKey LIKE '%:0'"), f"{culture}: a tech / zero-job-type scope key exists")
            with Section(P, f"L1-02/{culture}/after-reload"):
                self.idle(page)
                ui.goto(page, page.url.replace(ui.base(), ""))
                h = self.cell(page, None, d)
                check(P, h is not None and h["text"] and text in h["text"] and h["marker"] == "1", f"{culture}: the header after a reload shows {h}")
                still = page.evaluate("() => { const e = document.querySelector('.cal-empty__title'); return e ? e.textContent.trim() : null; }")
                check(P, still == (self.he if culture == "he-IL" else self.en)["Calendar_Empty_NoShifts"], f"{culture}: the empty-state message is gone after the writes: {still!r}")
                check(P, db.count("ShiftInstances") == inst0, f"{culture}: ShiftInstances {inst0} -> {db.count('ShiftInstances')}")
        with Section(P, "L1-02/scope-keys"):
            keys = {r["ScopeKey"] for r in db.q("SELECT ScopeKey FROM CalendarFreeTexts WHERE Id > ?", (self.fx.baseline["CalendarFreeTexts"],))}
            nkeys = {r["ScopeKey"] for r in db.q("SELECT ScopeKey FROM CalendarCellNotes WHERE Id > ?", (self.max_note,))}
            rec["scopeKeys"] = {"freeText": sorted(keys), "notes": sorted(nkeys)}
            check(P, keys <= {scope} and nkeys <= {scope}, f"scope keys outside {scope}: {sorted(keys)} / {sorted(nkeys)}")

    # ------------------------------------------------------------------------------------------------------------ L1-03
    def case_l103(self):
        P, rec = self.problems["L1-03"], self.ev["cases"].setdefault("L1-03", {})
        i = self.ids
        d, day, start = self.dn("L1-03")
        name2 = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (i.subject2,))
        row2 = f"user-{i.subject2}"
        texts = {"name": name2, "vacation": "vacation", "beach": "day at beach"}
        t0 = self.counts("TimeOffRequests")
        self.pace(WRITER, 60)
        page, net, log = self.shifts(WRITER, "l103p", mode="user", start=start)
        with Section(P, "L1-03/by-person"):
            self.select_mode(page, "freeText")
            mark = log.mark()
            for key, row, text in (("name", self.dana, texts["name"]), ("vacation", row2, texts["vacation"])):
                if ui.reveal_row(page, row) != "visible":
                    P.append(f"row {row} is not visible on By Person")
                    continue
                self.click_body(page, row, d)
                page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
                self.wait_ed_ready(page)
                status = self.type_save(page, text)
                check(P, status == 200, f"saving {text!r} in {row} answered {status}")
                check(P, self.wait_ed_gone(page), f"the editor did not close after {text!r}")
                self.idle(page)
            posts = log.since(mark)
            rec["byPersonRequests"] = [(r["m"], r["p"], r["status"]) for r in posts]
            writes_ = [r for r in posts if r["m"] != "GET"]
            check(P, writes_ and all(r["m"] == "POST" and r["p"].endswith("/Annotations/FreeText") for r in writes_), f"By Person writes were not FreeText only: {[(r['m'], r['p']) for r in posts]}")
            self.select_mode(page, "regular")
        with Section(P, "L1-03/by-shift"):
            pg, _n, log2 = self.shifts(WRITER, "l103s", mode="shift", start=start)
            self.select_mode(pg, "freeText")
            mark2 = log2.mark()
            self.click_body(pg, self.AFT, d)
            pg.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
            self.wait_ed_ready(pg)
            status = self.type_save(pg, texts["beach"])
            check(P, status == 200, f"saving the slot text answered {status}")
            check(P, self.wait_ed_gone(pg), "the slot editor did not close")
            self.idle(pg)
            posts = log2.since(mark2)
            writes_ = [r for r in posts if r["m"] != "GET"]
            check(P, writes_ and all(r["m"] == "POST" and r["p"].endswith("/Annotations/FreeText") for r in writes_), f"By Shift writes were not FreeText only: {[(r['m'], r['p']) for r in posts]}")
            self.select_mode(pg, "regular")
        with Section(P, "L1-03/stored-and-literal"):
            check(P, self.ft_text("person", d, i.subject) == texts["name"], f"stored person text {self.ft_text('person', d, i.subject)!r}")
            check(P, self.ft_text("person", d, i.subject2) == texts["vacation"], f"stored person text {self.ft_text('person', d, i.subject2)!r}")
            check(P, self.ft_text("slot", d, i.st_afternoon) == texts["beach"], f"stored slot text {self.ft_text('slot', d, i.st_afternoon)!r}")
            t1 = self.counts("TimeOffRequests")
            check(P, t1 == t0, f"a keyword text wrote rows elsewhere: {t0} -> {t1}")
            pg2, _n2, _l2 = self.shifts(WRITER, "l103p2", mode="user", start=start)
            ui.reveal_row(pg2, self.dana)
            ui.reveal_row(pg2, row2)
            c1, c2 = self.cell(pg2, self.dana, d), self.cell(pg2, row2, d)
            check(P, c1 and c1["text"] == texts["name"] and not c1["chips"], f"After a reload the name is shown as {c1} (literal text, no chip)")
            check(P, c2 and c2["text"] == texts["vacation"] and not c2["chips"], f"After a reload 'vacation' is shown as {c2}")
            self.drop("moladmin_oren", "l103p2")
        rec["counts"] = {"before": t0, "after": self.counts("TimeOffRequests")}


    # ------------------------------------------------------------------------------------------------------------ L1-04
    def editor_keys(self, page, log, lang, start_row, next_row, d, d2, rtl, P, rec):
        """The editor key matrix of one language: Enter / Shift+Enter / Tab / Shift+Tab / Alt+Enter / Escape / Ctrl+Enter, and where the focus is after a close.
        ``start_row`` None = the date header (opened through its pencil), else a grid row; ``next_row`` is the row below it."""
        w = lambda r, dd: self.where(page, r, dd)      # noqa: E731
        k1, k2 = self.tag(f"{lang} enter"), self.tag(f"{lang} tab")
        anchor_kind, target = ("header", 0) if start_row is None else ("slot", int(start_row.split("-", 1)[1]))
        next_target = int(next_row.split("-", 1)[1])
        with Section(P, f"L1-04/{lang}/enter-down-shift-enter-up"):
            st = self.open_header_editor(page, d) if start_row is None else self.open_cell_editor(page, start_row, d)
            check(P, st["where"] == w(start_row, d), f"{lang}: the editor names {st['where']!r}")
            mark = log.mark()
            status = self.type_save(page, k1, key="Enter")
            check(P, status == 200, f"{lang}: Enter saved with {status}")
            st = self.wait_where(page, w(next_row, d))
            check(P, self.ft(anchor_kind, d, target) is not None and self.ft_text(anchor_kind, d, target) == k1, f"{lang}: stored text after Enter {self.ft_text(anchor_kind, d, target)!r}")
            n = len(log.posts(mark))
            page.keyboard.press("Shift+Enter")
            st = self.wait_where(page, w(start_row, d))
            check(P, st["value"] == k1, f"{lang}: Shift+Enter went back to the first anchor: value {st['value']!r}")
            check(P, len(log.posts(mark)) == n, f"{lang}: Shift+Enter on an unchanged editor wrote something")
        with Section(P, f"L1-04/{lang}/tab-next-date"):
            before = page.evaluate("([r, dd]) => { const e = r ? document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + dd + '\"]') : document.querySelector('th.excel-calendar__header-day[data-date=\"' + dd + '\"]');"
                                   " const b = e.getBoundingClientRect(); return { l: b.left }; }", [start_row, d])
            after = page.evaluate("([r, dd]) => { const e = r ? document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + dd + '\"]') : document.querySelector('th.excel-calendar__header-day[data-date=\"' + dd + '\"]');"
                                  " const b = e.getBoundingClientRect(); return { l: b.left }; }", [start_row, d2])
            check(P, (after["l"] < before["l"]) == rtl, f"{lang}: the next date's cell is at {after} vs {before} (rtl={rtl})")
            status = self.type_save(page, "+" + k2, key="Tab")
            check(P, status == 200, f"{lang}: Tab saved with {status}")
            st = self.wait_where(page, w(start_row, d2))
            check(P, self.ft_text(anchor_kind, d, target) == k1 + "+" + k2, f"{lang}: stored text after Tab {self.ft_text(anchor_kind, d, target)!r}")
            n = len(log.posts(mark))
            page.keyboard.press("Shift+Tab")
            st = self.wait_where(page, w(start_row, d))
            check(P, st["value"] == k1 + "+" + k2 and len(log.posts(mark)) == n, f"{lang}: Shift+Tab went back: value {st['value']!r}, extra writes {len(log.posts(mark)) - n}")
        with Section(P, f"L1-04/{lang}/alt-enter-escape"):
            page.keyboard.type("a")
            page.keyboard.press("Alt+Enter")
            page.keyboard.type("b")
            st = self.ed(page)
            check(P, st is not None and st["value"].endswith("a\nb"), f"{lang}: Alt+Enter value {st and st['value']!r}")
            n = len(log.posts(mark))
            page.keyboard.press("Escape")
            check(P, self.wait_ed_gone(page, ms=4000), f"{lang}: Escape did not close the dirty editor")
            check(P, len(log.posts(mark)) == n, f"{lang}: Escape wrote {log.posts(mark)[n:]}")
            check(P, self.ft_text(anchor_kind, d, target) == k1 + "+" + k2, f"{lang}: Escape changed the stored text {self.ft_text(anchor_kind, d, target)!r}")
            f = self.focus_now(page)
            rec[f"{lang}FocusAfterEscape"] = f
            check(P, f is not None and not f["isBody"] and f["date"] == d, f"{lang}: after Escape the focus is {f}")
            if start_row is not None:
                check(P, f["isCell"] and f["row"] == start_row, f"{lang}: after Escape the focus is not the cell: {f}")
        with Section(P, f"L1-04/{lang}/ctrl-enter-focus"):
            self.idle(page)
            st = self.open_header_editor(page, d) if start_row is None else self.open_cell_editor(page, start_row, d)
            page.keyboard.type("!")
            status = self.save(page)
            check(P, status == 200, f"{lang}: Ctrl+Enter saved with {status}")
            check(P, self.wait_ed_gone(page), f"{lang}: the editor did not close after Ctrl+Enter")
            f = self.focus_now(page)
            rec[f"{lang}FocusAfterSave"] = f
            check(P, f is not None and not f["isBody"], f"{lang}: after Ctrl+Enter the focus is {f}")
            if start_row is not None:
                check(P, f["isCell"] and f["row"] == start_row and f["date"] == d, f"{lang}: after Ctrl+Enter the focus is not the cell: {f}")

    def qe_pick_state(self, page):
        return page.evaluate("() => { const i = document.querySelector('input.quick-entry-input'); const td = i && i.closest('td'); return { input: !!i, date: td ? td.getAttribute('data-date') : null }; }")

    def case_l104(self):
        P, rec = self.problems["L1-04"], self.ev["cases"].setdefault("L1-04", {})
        i = self.ids
        d, day, start = self.dn("L1-04")
        d2 = self.w.d(4)
        e = self.w.d(2)               # the Quick Entry / F2 cells: a day nothing of this case writes on
        self.pace(WRITER, 90)
        with Section(P, "L1-04/rtl-editor-keys"):
            page, net, log = self.shifts(WRITER, "l104he", start=start, culture="he-IL")
            check(P, page.evaluate("() => document.documentElement.getAttribute('dir')") == "rtl", "the he-IL page is not RTL")
            rows = page.evaluate(ROW_IDS_JS)
            self.editor_keys(page, log, "he", None, rows[0], d, d2, True, P, rec)
        with Section(P, "L1-04/ltr-editor-keys"):
            page, net, log = self.shifts(WRITER, "l104en", start=start)
            rows = page.evaluate(ROW_IDS_JS)
            k = rows.index(self.AFT)
            self.editor_keys(page, log, "en", self.AFT, rows[k + 1], d, d2, False, P, rec)
        with Section(P, "L1-04/regular-arrows-enter-ltr"):
            self.idle(page)
            ui.reveal_row(page, self.AFT)
            page.focus(ui.cell_selector(self.AFT, e))
            all_rows = page.evaluate(ROW_IDS_JS)
            below = all_rows[all_rows.index(self.AFT) + 1]            # the row under the afternoon row on the page (not necessarily the night row of the fixtures)
            rec["rowBelowAfternoon"] = below
            for key, want_date, want_row in (("ArrowRight", self.w.d(3), self.AFT), ("ArrowLeft", e, self.AFT), ("ArrowDown", e, below), ("ArrowUp", e, self.AFT)):
                page.keyboard.press(key)
                f = self.focus_now(page)
                check(P, f is not None and f["date"] == want_date and f["row"] == want_row and f["isCell"], f"LTR {key}: the focus is {f}, expected {want_row} {want_date}")
            page.keyboard.press("Enter")
            try:
                page.wait_for_selector(SHEET + " .bottom-sheet__content", state="visible", timeout=6000)
                opened = True
            except Exception:  # noqa: BLE001 - recorded
                opened = False
            check(P, opened, "LTR Regular mode: Enter on a cell did not open the + sheet")
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => { const s = document.querySelector('.bottom-sheet'); return !s || s.hasAttribute('hidden'); }")
            f = self.focus_now(page)
            check(P, f is not None and not f["isBody"], f"LTR: after closing the sheet the focus is {f}")
        with Section(P, "L1-04/regular-arrows-rtl"):
            page, net, log = self.shifts(WRITER, "l104he", start=start, culture="he-IL")
            ui.reveal_row(page, self.AFT)
            page.focus(ui.cell_selector(self.AFT, e))
            for key, want_date in (("ArrowLeft", self.w.d(3)), ("ArrowRight", e)):
                page.keyboard.press(key)
                f = self.focus_now(page)
                check(P, f is not None and f["date"] == want_date and f["isCell"], f"RTL {key}: the focus is {f}, expected {want_date}")
            page.keyboard.press("Enter")
            try:
                page.wait_for_selector(SHEET + " .bottom-sheet__content", state="visible", timeout=6000)
            except Exception:  # noqa: BLE001 - recorded
                P.append("RTL Regular mode: Enter on a cell did not open the + sheet")
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => { const s = document.querySelector('.bottom-sheet'); return !s || s.hasAttribute('hidden'); }")
        with Section(P, "L1-04/f2-shift-f2-pencil-in-both-modes"):
            page, net, log = self.shifts(WRITER, "l104en", start=start)
            for mode in ("regular", "quickEntry"):
                self.select_mode(page, mode)
                eff0 = page.evaluate(MODES_JS)["eff"]
                self.idle(page)
                mark = log.mark()
                st = self.open_cell_editor(page, self.NIG, e)
                page.keyboard.press("Escape")
                check(P, self.wait_ed_gone(page, ms=4000), f"{mode}: F2 editor did not close")
                ui.reveal_row(page, self.NIG)
                page.focus(ui.cell_selector(self.NIG, e))
                page.keyboard.press("Shift+F2")
                try:
                    page.wait_for_selector("#calNoteText", state="visible", timeout=6000)
                except Exception:  # noqa: BLE001 - recorded
                    P.append(f"{mode}: Shift+F2 did not open the Cell Note composer")
                self.close_all(page)
                st = self.open_header_editor(page, e)
                page.keyboard.press("Escape")
                check(P, self.wait_ed_gone(page, ms=4000), f"{mode}: the pencil editor did not close")
                eff1 = page.evaluate(MODES_JS)["eff"]
                check(P, eff0 == eff1 == mode, f"{mode}: F2 / Shift+F2 / pencil changed the mode {eff0} -> {eff1}")
                check(P, not log.posts(mark, "Annotations/FreeText") and not log.posts(mark, "Annotations/Note"), f"{mode}: opening and cancelling wrote {log.posts(mark)}")
            self.select_mode(page, "regular")
        with Section(P, "L1-04/quick-entry-keys-unchanged"):
            self.idle(page)
            self.select_mode(page, "quickEntry")
            # plain Tab with no explicit choice commits nothing and moves the input to the next cell
            self.click_body(page, self.MOR, e)
            ui.qe_type(page, "qqq tab")
            mark = log.mark()
            page.keyboard.press("Tab")
            s0 = self.qe_pick_state(page)
            rec["qePlainTab"] = s0
            check(P, not log.writes(mark), f"QE plain Tab wrote {log.writes(mark)}")
            check(P, self.ed(page) is None, "QE plain Tab opened the Free Text editor")
            page.keyboard.press("Escape")
            # Enter commits the top item: with the switch ON the day-note item opens the header editor prefilled, nothing is written
            self.click_body(page, self.MOR, e)
            ui.qe_type(page, "qqq enter")
            mark = log.mark()
            page.keyboard.press("Enter")
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="attached", timeout=8000)
            st = self.wait_ed_ready(page)
            rec["qeEnter"] = {"where": st["where"], "value": st["value"], "panel": st["panel"]}
            check(P, st["where"] == self.dlab(page, e) and "qqq enter" in (st["value"] or "") + (st["panel"] or ""), f"QE Enter: editor {st['where']!r} value {st['value']!r} panel {st['panel']!r}")
            check(P, not log.writes(mark), f"QE Enter wrote {log.writes(mark)} before the user saved")
            page.keyboard.press("Escape")
            self.wait_ed_gone(page)
            self.close_all(page)
            # ArrowDown + Tab chooses an item explicitly: whichever the second item is, no LEGACY day note / text entry is written while the switch is ON
            self.click_body(page, self.MOR, e)
            items = ui.qe_type(page, "qqq arrow")
            mark = log.mark()
            page.keyboard.press("ArrowDown")
            page.keyboard.press("Tab")
            self.idle(page)
            wr = log.writes(mark)
            rec["qeArrowDownTab"] = {"items": [str(x)[:40] for x in (items or [])][:6], "writes": [(w_["m"], w_["p"], w_["status"]) for w_ in wr]}
            check(P, not any("QuickAddDayNote" in w_["p"] or "QuickAddTextEntry" in w_["p"] for w_ in wr), f"QE ArrowDown+Tab sent a legacy write: {wr}")
            self.close_all(page)
            self.select_mode(page, "regular")
        with Section(P, "L1-04/read-only-viewer"):
            rpage, rnet, rlog = self.shifts("emp_tz_alhut", "l104ro", start=start)
            facts = rpage.evaluate("() => ({ pencils: document.querySelectorAll('th.excel-calendar__header-day .cal-annot__edit').length, "
                                   "headers: document.querySelectorAll('th.excel-calendar__header-day').length })")
            rec["viewerPencils"] = facts
            check(P, facts["headers"] >= 7 and facts["pencils"] == 0, f"the read-only viewer sees header pencils: {facts}")
            ui.reveal_row(rpage, self.MOR)
            rpage.focus(ui.cell_selector(self.MOR, e))
            rpage.keyboard.press("F2")
            check(P, not ui.observe(rpage, "() => !!document.querySelector('.cal-ft-editor__input')", ms=1500), "the read-only viewer got a Free Text editor on F2")

    # ------------------------------------------------------------------------------------------------------------ L1-05
    HOVER_FREE_JS = """([rowId, date, x, y]) => {
      const cell = document.querySelector('.excel-calendar__cell[data-row-id="' + CSS.escape(rowId) + '"][data-date="' + CSS.escape(date) + '"]');
      const el = cell ? document.elementFromPoint(x, y) : null;
      return !!(el && cell.contains(el) && !el.closest('.excel-calendar__add-btn, .excel-calendar__assignment, button, a, select, .excel-calendar__badges, .excel-calendar__note, .excel-calendar__capacity-badge, .cal-notes-marker, .cal-annot__edit'));
    }"""

    def click_body(self, page, row, date):
        """``ui.click_cell_body`` with the point taken AFTER the mouse has hovered it: the floating cell pencil appears only on hover, in the cell's bottom corner, and the at-rest
        free point of the shared helper can sit exactly there (the click then opens Free Text instead of what the case wants).  Centre-out; RuntimeError when nothing is free."""
        ui.reveal_row(page, row)
        box = page.evaluate("""([rowId, date]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + CSS.escape(rowId) + '"][data-date="' + CSS.escape(date) + '"]');
            if (!c) return null; c.scrollIntoView({ block: 'center', inline: 'center' }); const r = c.getBoundingClientRect(); return { l: r.left, t: r.top, w: r.width, h: r.height }; }""", [row, date])
        if not box:
            raise RuntimeError(f"cell not found {row} {date}")
        for fy in (0.5, 0.35, 0.65, 0.25, 0.75, 0.15, 0.85):
            for fx in (0.5, 0.4, 0.6, 0.3, 0.7, 0.2, 0.8):
                x, y = box["l"] + box["w"] * fx, box["t"] + box["h"] * fy
                page.mouse.move(x, y)
                if page.evaluate(self.HOVER_FREE_JS, [row, date, x, y]):
                    page.mouse.click(x, y)
                    return {"x": x, "y": y}
        raise RuntimeError(f"no free body point in cell {row} {date} after hovering it")

    ALERT_JS = "() => { const a = document.querySelector('.cal-ft-editor__alert'); return !!a && !a.hidden; }"

    def wait_alert(self, page, timeout=15000):
        try:
            page.wait_for_function(self.ALERT_JS, timeout=timeout)
        except PlaywrightTimeout:
            st = self.ed(page)
            extra = page.evaluate("""() => ({ editors: document.querySelectorAll('.cal-ft-editor').length, alerts: Array.from(document.querySelectorAll('[role=alert]')).map(a => (a.textContent || '').trim().slice(0, 80)).filter(Boolean),
                toasts: Array.from(document.querySelectorAll('.toast, .feedback-modal, [class*=tray]')).map(a => a.className + ':' + (a.textContent || '').trim().slice(0, 60)).slice(0, 4),
                active: document.activeElement ? document.activeElement.tagName + '.' + String(document.activeElement.className).slice(0, 40) : null, drafts: Object.keys(localStorage).filter(k => k.indexOf('sm.annot.draft.v1:') === 0).length })""")
            try:
                ui.shot(page, "l1_no_alert")
            except Exception:  # noqa: BLE001 - evidence only
                pass
            raise AssertionError(f"no failure alert within {timeout // 1000} s; url {page.url.replace(ui.base(), '')}; editor {None if st is None else {k: st.get(k) for k in ('where', 'value', 'alert', 'notices', 'panel', 'actions', 'active')}}; page {extra}; unloads {self.unloads[-3:]}")
        return self.ed(page)

    def next_period(self, page):
        page.locator('[data-cal-nav="next"]').first.click()

    def case_l105(self):
        P, rec = self.problems["L1-05"], self.ev["cases"].setdefault("L1-05", {})
        i = self.ids
        d, day, start = self.dn("L1-05")
        d5 = self.w.d(5)
        self.pace(WRITER, 120)

        def fresh_page():
            pg, nt, lg = self.shifts(WRITER, "l105", start=start)
            self.unload_ok.add(id(pg))          # a dirty editor met by a navigation may raise the browser's own leave prompt: recorded (``unloadPrompts``), not a stray one
            return pg, nt, lg, PostRoute(pg)

        with Section(P, "L1-05/a-click-outside"):
            page, net, log, route = fresh_page()
            try:
                text = self.tag("a outside")
                self.open_cell_editor(page, self.MOR, d)
                page.keyboard.type(text)
                mark = log.mark()
                with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                    self.quiet_press(page)
                check(P, info.value.status == 200, f"a press outside the editor saved with {info.value.status}")
                check(P, self.wait_ed_gone(page), "the editor stayed open after the outside press")
                check(P, self.ft_text("slot", d, i.st_morning) == text, f"stored text after the outside press {self.ft_text('slot', d, i.st_morning)!r}")
                check(P, len(log.posts(mark, "Annotations/FreeText")) == 1, f"the outside press sent {len(log.posts(mark, 'Annotations/FreeText'))} saves")
            finally:
                route.close()
        with Section(P, "L1-05/b-next-period-saves-first"):
            page, net, log, route = fresh_page()
            try:
                text = self.tag("b next")
                self.open_cell_editor(page, self.AFT, d)
                page.keyboard.type(text)
                url0 = page.url
                mark = log.mark()
                with page.expect_navigation(wait_until="domcontentloaded", timeout=30000):
                    self.next_period(page)
                posts = log.posts(mark, "Annotations/FreeText")
                check(P, len(posts) == 1 and posts[0]["status"] == 200, f"period Next: saves {[(p['m'], p['status']) for p in posts]}")
                check(P, page.url != url0 and self.w.d(7) in page.url, f"period Next did not reach the next week: {ui.path_of(page.url)}")
                check(P, self.ft_text("slot", d, i.st_afternoon) == text, f"stored text after Next {self.ft_text('slot', d, i.st_afternoon)!r}")
            finally:
                route.close()
        with Section(P, "L1-05/c-500-keeps-page-draft-retry"):
            page, net, log, route = fresh_page()
            try:
                text = self.tag("c failing")
                self.open_cell_editor(page, self.NIG, d)
                page.keyboard.type(text)
                url0 = page.url
                route.mode = "500"
                mark = log.mark()
                self.unload_stay.add(id(page))          # the failed text arms the page's leave prompt: answered "stay" (the kit would accept it and leave)
                with self.allow(page, 500):
                    self.next_period(page)
                    # By design (calendar-freetext-editor.js onSaveFailed / canAutoReopen): the editor closed with the press, the save failed, the anchor is MARKED ("Not saved",
                    # ``data-ft-unsaved``) and the text stays in the browser draft; the editor reopens by itself only while the focus is not elsewhere, and the leave prompt stops the navigation.
                    unsaved_sel = f"{ui.cell_selector(self.NIG, d)}[data-ft-unsaved]"
                    page.wait_for_selector(unsaved_sel, state="attached", timeout=15000)
                    rec["failedCell"] = page.evaluate("(sel) => document.querySelector(sel).getAttribute('data-ft-unsaved')", unsaved_sel)
                    check(P, page.url == url0, f"the navigation was not blocked by the failed save: {page.url.replace(ui.base(), '')}")
                    check(P, self.ft("slot", d, i.st_night) is None, "a row exists after a failed save")
                    check(P, bool(self.draft_keys_of(page)), "no draft is kept in the browser after the failed save")
                    route.mode = "pass"
                    st = self.open_cell_editor(page, self.NIG, d)            # the user comes back to the cell: the editor offers the local text
                    rec["reopened"] = {"value": st["value"], "alert": st["alert"], "actions": st["actions"]}
                    check(P, st["value"] == text, f"the reopened editor holds {st['value']!r}, expected the local text")
                    with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                        if "retry" in (st["actions"] or []):
                            self.press_action(page, "retry")
                        else:
                            page.keyboard.press("Control+Enter")
                    check(P, info.value.status == 200, f"Retry answered {info.value.status}")
                self.pwait(page, lambda: not page.evaluate("(sel) => !!document.querySelector(sel)", unsaved_sel), 10.0, "the Not saved mark to go")
                statuses = [p["status"] for p in log.posts(mark, "Annotations/FreeText")]
                rec["retryStatuses"] = statuses
                check(P, statuses == [500, 200], f"saves around the failure: {statuses} (expected [500, 200])")
                rows = db.q("SELECT Text, Version FROM CalendarFreeTexts WHERE ScopeKey = ? AND AnchorKind = 3 AND Date = ? AND TargetId = ?", (self.scope_key(), d, i.st_night))
                check(P, len(rows) == 1 and rows[0]["Text"] == text and rows[0]["Version"] == 1, f"rows after the retry {rows}")
            finally:
                self.unload_stay.discard(id(page))
                route.close()
        with Section(P, "L1-05/d-aborted-request-no-duplicate"):
            page, net, log, route = fresh_page()
            try:
                text = self.tag("d abort")
                self.open_header_editor(page, d)
                page.keyboard.type(text)
                route.mode = "abort_once"
                mark = log.mark()
                page.keyboard.press("Control+Enter")
                st = self.wait_alert(page)
                check(P, st["value"] == text and "retry" in st["actions"], f"after the aborted request: value {st['value']!r}, actions {st['actions']}")
                check(P, self.ft("header", d, 0) is None, "a row exists after an aborted request")
                with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                    self.press_action(page, "retry")
                check(P, info.value.status == 200, f"Retry after the abort answered {info.value.status}")
                rows = db.q("SELECT Text, Version FROM CalendarFreeTexts WHERE ScopeKey = ? AND AnchorKind = 1 AND Date = ?", (self.scope_key(), d))
                check(P, len(rows) == 1 and rows[0]["Text"] == text and rows[0]["Version"] == 1, f"rows after the abort + retry {rows}")
            finally:
                route.close()
        with Section(P, "L1-05/e-held-save-navigation-waits"):
            page, net, log, route = fresh_page()
            try:
                text = self.tag("e held")
                self.open_cell_editor(page, self.MOR, d5)
                page.keyboard.type(text)
                url0 = page.url
                route.mode = "hold"
                page.keyboard.press("Control+Enter")
                ui.observe(page, "() => true", ms=200)
                self.pwait(page, lambda: len(route.held) == 1, 10.0, "the held save to reach the route")
                self.next_period(page)
                time.sleep(1.5)       # an ABSENCE is observed: the navigation must not happen while the save is held
                check(P, page.url == url0, f"the navigation did not wait for the held save: {ui.path_of(page.url)}")
                with page.expect_navigation(wait_until="domcontentloaded", timeout=30000):
                    route.release("continue")
                check(P, self.w.d(7) in page.url, f"after the held save was released the page is at {ui.path_of(page.url)}")
                check(P, self.ft_text("slot", d5, i.st_morning) == text, f"stored text after the released save {self.ft_text('slot', d5, i.st_morning)!r}")
            finally:
                route.close()
        with Section(P, "L1-05/f-held-save-fails-stays"):
            page, net, log, route = fresh_page()
            try:
                text = self.tag("f held fails")
                self.open_cell_editor(page, self.AFT, d5)
                page.keyboard.type(text)
                url0 = page.url
                route.mode = "hold"
                page.keyboard.press("Control+Enter")
                self.pwait(page, lambda: len(route.held) == 1, 10.0, "the held save to reach the route")
                self.unload_stay.add(id(page))
                self.next_period(page)
                with self.allow(page, 500):
                    route.release("500")
                    unsaved_sel = f"{ui.cell_selector(self.AFT, d5)}[data-ft-unsaved]"
                    page.wait_for_selector(unsaved_sel, state="attached", timeout=15000)
                check(P, page.url == url0, f"a held save that failed: the page moved to {page.url.replace(ui.base(), '')}")
                check(P, self.ft("slot", d5, i.st_afternoon) is None, "a failed held save left a row")
                check(P, bool(self.draft_keys_of(page)), "no draft is kept after the failed held save")
                route.mode = "pass"
                st = self.open_cell_editor(page, self.AFT, d5)
                check(P, st["value"] == text, f"the reopened editor holds {st['value']!r}")
                with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                    if "retry" in (st["actions"] or []):
                        self.press_action(page, "retry")
                    else:
                        page.keyboard.press("Control+Enter")
                check(P, info.value.status == 200, f"Retry after the held failure answered {info.value.status}")
            finally:
                self.unload_stay.discard(id(page))
                route.close()
        with Section(P, "L1-05/g-mode-change-saves-first"):
            page, net, log, route = fresh_page()
            try:
                text = self.tag("g mode")
                self.open_cell_editor(page, self.NIG, d5)
                page.keyboard.type(text)
                with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                    page.locator('[data-calendar-mode-option="quickEntry"]').click()
                check(P, info.value.status == 200, f"a mode change saved with {info.value.status}")
                page.wait_for_function("(m) => window.CalendarModes && window.CalendarModes.effective() === m", arg="quickEntry", timeout=10000)
                check(P, self.ft_text("slot", d5, i.st_night) == text, f"stored text after the mode change {self.ft_text('slot', d5, i.st_night)!r}")
                self.select_mode(page, "regular")
            finally:
                route.close()

    def draft_keys_of(self, page):
        return page.evaluate("() => Object.keys(localStorage).filter(k => k.indexOf('sm.annot.draft.v1:') === 0)")

    # ------------------------------------------------------------------------------------------------------------ L1-06
    def case_l106(self):
        P, rec = self.problems["L1-06"], self.ev["cases"].setdefault("L1-06", {})
        import test_p0_09_assign_scope as p09
        i = self.ids
        d, day, start = self.dn("L1-06")
        t1, t2 = self.tag("L106 first"), self.tag(" second")
        self.pace(WRITER, 90)
        page, net, log = self.shifts(WRITER, "l106", start=start)
        route = PostRoute(page)
        try:
            self.select_mode(page, "freeText")
            plus = page.locator(f"{ui.cell_selector(self.NIG, d)} .excel-calendar__add-btn").first
            with Section(P, "L1-06/plus-replayed-after-save"):
                self.open_cell_editor(page, self.AFT, d)
                page.keyboard.type(t1)
                mark = log.mark()
                ui.reveal_row(page, self.NIG)
                plus.scroll_into_view_if_needed()
                plus.click()
                page.wait_for_selector(SHEET + " .bottom-sheet__content", state="visible", timeout=15000)
                posts = log.posts(mark, "Annotations/FreeText")
                check(P, len(posts) == 1 and posts[0]["status"] == 200, f"the + click saved {[(p['m'], p['status']) for p in posts]}")
                check(P, self.ft_text("slot", d, i.st_afternoon) == t1, f"stored text {self.ft_text('slot', d, i.st_afternoon)!r}")
                check(P, not page.evaluate("() => !!document.querySelector('.cal-ft-editor__input') && getComputedStyle(document.querySelector('.cal-ft-editor')).display !== 'none'")
                      or self.wait_ed_gone(page, ms=3000), "the editor is still open next to the sheet")
                page.keyboard.press("Escape")
                ui.wait_fn(page, "() => { const s = document.querySelector('.bottom-sheet'); return !s || s.hasAttribute('hidden'); }")
            with Section(P, "L1-06/plus-with-failed-save"):
                self.idle(page)
                self.open_cell_editor(page, self.AFT, d)
                page.keyboard.type(t2)
                route.mode = "500"
                mark = log.mark()
                unsaved_sel = f"{ui.cell_selector(self.AFT, d)}[data-ft-unsaved]"
                with self.allow(page, 500):
                    plus.scroll_into_view_if_needed()
                    plus.click()
                    # Two outcomes of one design (calendar-freetext-editor.js onSaveFailed / canAutoReopen), decided by where the focus is when the failure arrives: the editor reopens
                    # with its alert + Retry panel, or - the + button owns the focus - it stays closed and the cell is marked "Not saved" with the text kept in the browser draft.
                    # Both keep the text and neither may open the sheet.
                    self.pwait(page, lambda: page.evaluate(self.ALERT_JS) or page.evaluate("(sel) => !!document.querySelector(sel)", unsaved_sel), 15.0, "the failure alert or the Not saved mark")
                    marker = not page.evaluate(self.ALERT_JS)
                    opened = page.locator(SHEET).count() > 0
                    rec["failedSave"] = {"outcome": "not-saved-mark" if marker else "alert-panel", "sheetOpen": opened}
                    check(P, not opened, "the + sheet opened although the save failed")
                    check(P, self.ft_text("slot", d, i.st_afternoon) == t1, "the failed save changed the stored text")
                    if marker:
                        check(P, bool(self.draft_keys_of(page)), "no draft is kept in the browser after the failed save")
                        st = self.open_cell_editor(page, self.AFT, d)
                    else:
                        st = self.ed(page)
                    rec["failedSave"].update({"alert": st["alert"], "actions": st["actions"], "value": (st["value"] or "")[-60:]})
                    check(P, st["value"] is not None and st["value"].endswith(t2), f"the draft after the failed save: {st['value']!r}")
                    route.mode = "pass"
                    with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                        if "retry" in (st["actions"] or []):
                            self.press_action(page, "retry")
                        else:
                            page.keyboard.press("Control+Enter")
                    check(P, info.value.status == 200, f"Retry answered {info.value.status}")
                self.idle(page)
                rec["sheetAfterRetry"] = page.locator(SHEET).count() > 0
                self.close_all(page)
                check(P, self.ft_text("slot", d, i.st_afternoon) == t1 + t2, f"stored text after the retry {self.ft_text('slot', d, i.st_afternoon)!r}")
            with Section(P, "L1-06/sheet-assign-and-chip-x"):
                self.select_mode(page, "regular")
                res = p09.sheet_assign(page, self.NIG, d, i.subject, self.dana_name, P, "L1-06 assign Dana")
                check(P, res["status"] == 200 and isinstance(res["json"], dict) and res["json"].get("success"), f"assigning through the sheet answered {res['status']} {res['json']}")
                self.register_assignment(i.subject, i.st_night, d)
                self.idle(page)
                c = self.cell(page, self.NIG, d)
                check(P, c is not None and str(i.subject) in c["chips"], f"Dana's chip is missing after the assignment: {c}")
                ui.reveal_row(page, self.NIG)
                btn = page.locator(f"{ui.cell_selector(self.NIG, d)} .excel-calendar__remove-btn").first
                with ui.wait_response(page, "handler=ClearAssignment", method="POST") as info:
                    ui.confirm_remove(btn)
                check(P, info.value.status == 200, f"the chip x answered {info.value.status}")
                self.idle(page)
                c = self.cell(page, self.NIG, d)
                check(P, c is not None and not c["chips"], f"the chip is still there after the removal: {c}")
                check(P, self.ft_text("slot", d, i.st_afternoon) == t1 + t2 and not self.notes_rows(self.scope_key(), "slot", d, i.st_afternoon), "the sheet work changed the text / notes of the other cell")
        finally:
            route.close()

    # ------------------------------------------------------------------------------------------------------------ L1-07
    EFFBG_JS = r"""(sel) => { const el = document.querySelector(sel); if (!el) return null; const fg = getComputedStyle(el).color; let op = 1, bg = null;
      for (let e = el; e && e.nodeType === 1; e = e.parentElement) { const cs = getComputedStyle(e); op *= parseFloat(cs.opacity);
        if (bg === null) { const m = /rgba?\(([^)]+)\)/.exec(cs.backgroundColor); if (m) { const p = m[1].split(/[ ,/]+/).filter(Boolean).map(Number); if ((p.length < 4 ? 1 : p[3]) > 0.999) bg = cs.backgroundColor; } } }
      return { fg: fg, bg: bg, opacity: op }; }"""

    def case_l107(self):
        P, rec = self.problems["L1-07"], self.ev["cases"].setdefault("L1-07", {})
        i = self.ids
        d, day, start = self.dn("L1-07")
        lines = [f"line {n}" for n in range(1, 13)]
        twelve = "\n".join(lines)
        past = self.today - datetime.timedelta(days=14)
        past_iso, today_iso = past.isoformat(), self.today.isoformat()
        self.pace(WRITER, 110)
        page, net, log = self.shifts(WRITER, "l107", start=start)
        with Section(P, "L1-07/twelve-lines-week"):
            self.open_cell_editor(page, self.MOR, d)
            for n_, ln in enumerate(lines):
                if n_:
                    page.keyboard.press("Alt+Enter")
                page.keyboard.type(ln)
            status = self.save(page)
            check(P, status == 200, f"saving 12 lines answered {status}")
            check(P, self.wait_ed_gone(page), "the 12-line editor did not close")
            check(P, self.ft_text("slot", d, i.st_morning) == twelve, f"stored text {self.ft_text('slot', d, i.st_morning)!r}")
            self.idle(page)
            self.fresh(page)
            sel = f'td[data-row-id="{self.MOR}"][data-date="{d}"]'
            g = page.evaluate("""(sel) => { const c = document.querySelector(sel); if (!c) return null; const t = c.querySelector('.cal-annot__text'); const x = c.querySelector('.cal-annot__expand');
                const cs = t ? getComputedStyle(t) : null; const r = t ? t.getBoundingClientRect() : null;
                return { text: t ? t.textContent : null, clamp: cs ? cs.webkitLineClamp : null, h: r ? r.height : null, lh: cs ? parseFloat(cs.lineHeight) : null,
                         expand: x ? { hidden: x.hidden, w: x.getBoundingClientRect().width } : null, cellH: c.getBoundingClientRect().height }; }""", sel)
            rec["week"] = g
            check(P, g is not None and g["text"] is not None and g["clamp"] == "2" and g["h"] <= 2 * g["lh"] + 1, f"week view: the 12-line text is not clamped to 2 lines: {g}")
            check(P, g["expand"] is not None and not g["expand"]["hidden"] and g["expand"]["w"] > 0, f"week view: no expand control: {g['expand']}")
            page.locator(f"{sel} .cal-annot__expand").first.click()
            page.wait_for_selector(".cal-annot-popover", state="visible", timeout=8000)
            full = page.evaluate("() => (document.querySelector('.cal-annot-popover__text') || {}).textContent || ''")
            check(P, "line 12" in full and "line 1" in full, f"the expand popover does not hold the full text: {full[:80]!r}")
            page.keyboard.press("Escape")
        with Section(P, "L1-07/month-compact"):
            pg, _n, _l = self.shifts_url_of(WRITER, "l107m", K.shifts_url(i, start, mode="shift", view="month"))
            ui.reveal_row(pg, self.MOR)
            m = pg.evaluate("""(sel) => { const c = document.querySelector(sel); if (!c) return null; const a = c.querySelector('.cal-annot');
                return { cls: a ? a.className : null, text: !!c.querySelector('.cal-annot__text'), expand: !!c.querySelector('.cal-annot__expand'), h: c.getBoundingClientRect().height }; }""", sel)
            rec["month"] = m
            check(P, m is not None and m["cls"] and "cal-annot--compact" in m["cls"] and not m["text"] and m["expand"], f"month view cell: {m}")
        with Section(P, "L1-07/past-today-future"):
            wrote = {}
            for label, day_iso in (("past", past_iso), ("today", today_iso)):
                wstart = K.week_start(datetime.date.fromisoformat(day_iso)).isoformat()
                pg, _n, plog = self.shifts(WRITER, "l107d", start=wstart)
                self.open_cell_editor(pg, self.MOR, day_iso)
                text = self.tag(f"{label} text")
                status = self.type_save(pg, text)
                check(P, status == 200, f"{label}: saving on {day_iso} answered {status}")
                check(P, self.wait_ed_gone(pg), f"{label}: the editor did not close")
                wrote[label] = (text, day_iso, wstart)
                self.idle(pg)
                self.fresh(pg)
                c = self.cell(pg, self.MOR, day_iso)
                check(P, c is not None and c["text"] and text in c["text"], f"{label}: the saved text is not shown after a reload: {c}")
                bg = pg.evaluate(self.EFFBG_JS, f'td[data-row-id="{self.MOR}"][data-date="{day_iso}"] .cal-annot__text')
                ratio = K.contrast(bg["fg"], bg["bg"]) if bg and bg["bg"] else None
                rec[f"{label}Contrast"] = {"bg": bg, "ratio": ratio}
                check(P, ratio is None or (ratio * (1 if bg["opacity"] >= 0.999 else 1) >= 4.5 and bg["opacity"] >= 0.6), f"{label}: the text contrast is {ratio} (opacity {bg and bg['opacity']}): {bg}")
        with Section(P, "L1-07/too-long"):
            pg, _n, tlog = self.shifts(WRITER, "l107", start=start)
            self.open_cell_editor(pg, self.AFT, d)
            pg.keyboard.type("x" * 1001)
            st = self.ed(pg)
            counter_js = "() => { const c = document.querySelector('.cal-ft-editor__counter'); return c ? { hidden: c.hidden, over: c.classList.contains('cal-ft-editor__counter--over'), text: c.textContent.trim() } : null; }"
            rec["typed1001"] = {"valueLength": None if st is None else len(st["value"]), "counter": pg.evaluate(counter_js)}
            # the textarea carries maxlength=1000: the 1001st typed character is not accepted (the first of three layers that refuse it)
            check(P, st is not None and len(st["value"]) == 1000, f"typing 1001 characters leaves {st and len(st['value'])} in the editor (maxlength 1000)")
            check(P, rec["typed1001"]["counter"] is not None and rec["typed1001"]["counter"]["text"].replace(" ", "").startswith("1000/1000"), f"the counter after 1001 typed characters: {rec['typed1001']['counter']}")
            # the second layer: a value over the limit by other means (a script / an unconstrained paste) is refused by the editor itself - counter over, nothing sent
            pg.evaluate("() => { const t = document.querySelector('.cal-ft-editor__input'); t.value = 'x'.repeat(1001); t.dispatchEvent(new Event('input', { bubbles: true })); }")
            pg.wait_for_function("() => { const c = document.querySelector('.cal-ft-editor__counter'); return !!c && !c.hidden && c.classList.contains('cal-ft-editor__counter--over'); }", timeout=8000)
            counter = pg.evaluate(counter_js)
            rec["counter"] = counter
            check(P, counter is not None and not counter["hidden"] and counter["over"], f"the counter at 1001 characters (set by script): {counter}")
            mark = tlog.mark()
            pg.keyboard.press("Control+Enter")
            ui.observe(pg, "() => false", ms=800)
            check(P, not tlog.posts(mark, "Annotations/FreeText"), f"1001 characters were sent to the server: {tlog.posts(mark)}")
            st = self.ed(pg)
            check(P, st is not None and len(st["value"]) == 1001, f"the over-long text is not kept in the editor: {st and len(st['value'])}")
            check(P, self.ft("slot", d, i.st_afternoon) is None, "a row exists for the refused text")
            pg.keyboard.press("Escape")
            self.wait_ed_gone(pg)
            # the third layer: the server
            res = self.post(WRITER, "FreeText", {"scope": self.scope_key(), "kind": "slot", "date": d, "target": i.st_afternoon, "text": "y" * 1001, "baseVersion": 0}, deliberate=(400,))
            check(P, res["status"] == 400 and "ANNOTATION_TOO_LONG" in res["text"].upper(), f"the server answered {res['status']} {res['text'][:100]!r} to 1001 characters")
            check(P, self.ft("slot", d, i.st_afternoon) is None, "the server stored the refused text")
        with Section(P, "L1-07/employee-on-the-same-past-slot"):
            wtext, wday, wstart = wrote["past"]
            rp, _rn, rlog = self.shifts("emp_tz_alhut", "l107e", start=wstart)
            c = self.cell(rp, self.MOR, wday)
            check(P, c is not None and c["text"] and wtext in c["text"], f"the employee does not see the past text: {c}")
            ui.reveal_row(rp, self.MOR)
            rp.focus(ui.cell_selector(self.MOR, wday))
            rp.keyboard.press("F2")
            check(P, not ui.observe(rp, "() => !!document.querySelector('.cal-ft-editor__input')", ms=1500), "the employee got an editor on the past slot")
            ntext = self.tag("employee note on the past slot")
            status = self.add_note_ui(rp, self.MOR, wday, ntext)
            check(P, status == 201, f"the employee's Cell Note on the past slot answered {status}")
            check(P, any(n["Text"] == ntext for n in self.notes_rows(self.scope_key(), "slot", wday, i.st_morning)), "the employee's note is not stored")

    # ------------------------------------------------------------------------------------------------------------ L1-08
    enter_draft = b1t.Run.enter_draft
    commit_and_leave = b1t.Run.commit_and_leave

    def stage_text(self, page, row, date, text):
        self.idle(page)
        self.open_cell_editor(page, row, date)
        status = self.type_save(page, text, route="Annotations/Draft/FreeText")
        self.wait_ed_gone(page)
        return status

    def case_l108(self):
        P, rec = self.problems["L1-08"], self.ev["cases"].setdefault("L1-08", {})
        i = self.ids
        d, day, start = self.dn("L1-08")
        d_b = self.w.d(8)
        slot_text, note_text = self.tag("L108 staged slot"), self.tag("L108 staged header note")
        self.pace(WRITER, 150)
        self.pace(PEER, 60)
        s2p = self.page(PEER, "l108s2")
        frames = Frames(s2p)
        s2, s2net, s2log = self.shifts(PEER, "l108s2", start=start)
        s1, net, log = self.shifts(WRITER, "l108s1", start=start)
        def ann_frames(mark):
            return [n for n in frames.names[mark:] if n.startswith("Annotation")]

        with Section(P, "L1-08/stage-is-private"):
            sid = self.enter_draft(s1)
            stage_status = self.stage_text(s1, self.MOR, d, slot_text)
            check(P, stage_status == 200, f"staging the slot text answered {stage_status}")
            self.idle(s1)
            ns = self.add_note_ui(s1, None, d, note_text, route="Annotations/Draft/Note")
            check(P, ns in (200, 201), f"staging the header note answered {ns}")
            staged = [r for r in self.draft_rows() if r["DraftSessionId"] == sid]
            rec["staged"] = [(r["Op"], r["AnchorKind"], r["Date"]) for r in staged]
            check(P, len(staged) == 2, f"staged rows of the session {staged}")
            check(P, self.ft("slot", d, i.st_morning) is None and not self.notes_rows(self.scope_key(), "header", d, 0), "a live row exists while only staged")
            mark = frames.mark()
            c = self.cell(s2, self.MOR, d)
            h = self.cell(s2, None, d)
            check(P, c is not None and not c["text"] and not c["draft"], f"the colleague's slot cell shows {c}")
            check(P, h is not None and not h["text"] and not h["marker"], f"the colleague's header shows {h}")
            ui.observe(s2, "() => false", ms=1500)
            check(P, not ann_frames(mark), f"the colleague received annotation frames while only staged: {ann_frames(mark)}")
        with Section(P, "L1-08/discard-leaves-no-rows"):
            mark = frames.mark()
            s1.locator("#discardDraftBtn").click()
            s1.wait_for_url(lambda u: "DraftMode" not in u, timeout=20000)
            s1.wait_for_load_state("networkidle")
            left = db.count("DraftAnnotationChanges", "DraftSessionId = ?", (sid,))
            sess = db.q("SELECT Status FROM DraftSessions WHERE Id = ?", (sid,))
            rec["afterDiscard"] = {"stagedRows": left, "session": sess}
            check(P, left == 0, f"Discard left {left} staged rows")
            check(P, self.ft("slot", d, i.st_morning) is None and not self.notes_rows(self.scope_key(), "header", d, 0), "Discard published something")
            ui.observe(s2, "() => false", ms=1200)
            check(P, not ann_frames(mark), f"the colleague received annotation frames after Discard: {ann_frames(mark)}")
        with Section(P, "L1-08/commit-one-frame-per-anchor"):
            self.fresh(s1)
            sid2 = self.enter_draft(s1)
            check(P, self.stage_text(s1, self.MOR, d, slot_text) == 200, "staging the slot text again failed")
            self.idle(s1)
            check(P, self.add_note_ui(s1, None, d, note_text, route="Annotations/Draft/Note") in (200, 201), "staging the header note again failed")
            mark = frames.mark()
            self.commit_and_leave(s1, log)
            ui.observe(s2, "() => false", ms=1500)
            names = ann_frames(mark)
            rec["commitFrames"] = names
            check(P, db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sid2,)) == 1, "the draft session is not committed")
            row = self.ft("slot", d, i.st_morning)
            check(P, row is not None and row["Text"] == slot_text and row["Version"] == 1, f"stored slot text after the commit {row}")
            check(P, [n["Text"] for n in self.notes_rows(self.scope_key(), "header", d, 0)] == [note_text], "the header note is not live after the commit")
            check(P, len(names) == 2, f"the commit sent {len(names)} annotation frames {names} (expected one per anchor = 2)")
            live = ui.observe(s2, "([r, dd, t]) => { const c = document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + dd + '\"]'); return !!c && c.textContent.indexOf(t) >= 0; }", arg=[self.MOR, d, slot_text], ms=8000)
            check(P, live, "the colleague's grid did not show the committed text")
        with Section(P, "L1-08/clash-asks-again"):
            held = []
            live_text, draft_text = self.tag("L108 live Y"), self.tag("L108 draft Y")
            self.fresh(s1)
            sid3 = self.enter_draft(s1)
            check(P, self.stage_text(s1, self.AFT, d_b, draft_text) == 200, "staging Y failed")
            self.idle(s1)

            def hold_commit(route):
                if route.request.method == "POST":
                    held.append(route)
                else:
                    route.continue_()
            matcher = lambda url: "handler=CommitDraft" in url      # noqa: E731
            s1.route(matcher, hold_commit)
            try:
                with self.allow(s1, 409):
                    s1.locator("#commitDraftBtn").click()
                    self.pwait(s1, lambda: len(held) == 1, 20.0, "the CommitDraft POST to be held")
                    self.peer_text("slot", d_b, i.st_afternoon, live_text)
                    held.pop().continue_()
                    s1.wait_for_selector(".cal-clash", state="visible", timeout=20000)
                    items = s1.evaluate("() => Array.from(document.querySelectorAll('.cal-clash__item')).map(it => it.innerText.replace(/\\s+/g, ' '))")
                rec["clashAfterRace"] = items
                check(P, len(items) == 1 and draft_text in items[0] and live_text in items[0], f"the re-asked clash dialog shows {items}")
                check(P, self.ft_text("slot", d_b, i.st_afternoon) == live_text, "the commit applied something although a clash was found")
                check(P, db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sid3,)) == 0, "the draft session is not active after the 409")
                check(P, len([r for r in self.draft_rows() if r["DraftSessionId"] == sid3]) == 1, "the staged row is gone after the 409")
            finally:
                s1.unroute(matcher, hold_commit)
            s1.locator(".cal-clash__item").nth(0).locator('input.cal-clash__radio[value="useDraft"]').check()
            with self.allow(s1, 409):
                s1.locator(".cal-clash__confirm").click()
                s1.wait_for_url(lambda u: "DraftMode" not in u, timeout=20000)
                s1.wait_for_load_state("networkidle")
            row = self.ft("slot", d_b, i.st_afternoon)
            check(P, row is not None and row["Text"] == draft_text and row["Version"] == 2, f"Use my draft after the re-ask: stored {row}")
        with Section(P, "L1-08/concurrent-commit-vs-open-editor"):
            self.pace(PEER, 30)
            s2, s2net, s2log = self.shifts(PEER, "l108s2", start=self.w.d(7))
            s1, net, log = self.shifts(WRITER, "l108s1", start=self.w.d(7))
            peer_typed = "abc"
            self.open_cell_editor(s2, self.NIG, d_b)
            s2.keyboard.type(peer_typed)
            s2.keyboard.press("ArrowLeft")
            before = self.ed(s2)
            sid4 = self.enter_draft(s1)
            check(P, self.stage_text(s1, self.MOR, d_b, self.tag("L108 committed while the peer types")) == 200, "staging the concurrent text failed")
            self.commit_and_leave(s1, log)
            ui.observe(s2, "() => false", ms=2000)
            after = self.ed(s2)
            rec["peerEditor"] = {"before": {k: before[k] for k in ("value", "start", "end", "where")}, "after": after and {k: after[k] for k in ("value", "start", "end", "where", "notices")}}
            check(P, after is not None and after["value"] == peer_typed and after["start"] == before["start"] and after["end"] == before["end"],
                  f"the peer's editor after the other user's commit: {after and (after['value'], after['start'], after['end'])} (was {before['value'], before['start'], before['end']})")
            s2.keyboard.press("Escape")
            self.wait_ed_gone(s2)
            shown = ui.observe(s2, "([r, dd, t]) => { const c = document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + dd + '\"]'); return !!c && c.textContent.indexOf(t) >= 0; }",
                               arg=[self.MOR, d_b, "committed while the peer types"], ms=8000)
            if not shown:
                self.fresh(s2)
                shown = bool(self.cell(s2, self.MOR, d_b)["text"])
                rec["refreshAfterCloseNeeded"] = True
            check(P, shown, "the committed text is not shown on the peer's grid after the editor closed")

    # ------------------------------------------------------------------------------------------------------------ L1-09
    def revoke_grants(self, persona, grant_key):
        """Remove every grant of ``grant_key`` of the persona (a labelled fixture write; the rows are kept in ``self.grant_backup`` and put back by ``restore_fixtures``)."""
        rows = db.q("SELECT g.* FROM Grants g JOIN GrantTypes gt ON gt.Id = g.GrantTypeId WHERE g.UserId = ? AND gt.Key = ?", (db.user_id(persona), grant_key))
        for r in rows:
            self.grant_backup.append(r)
            db.fixture_write("DELETE FROM Grants WHERE Id = ?", (r["Id"],), label=self.label)
        return rows

    def restore_fixtures(self):
        """The grants and tab flags a case changed, exactly as they were."""
        for r in self.grant_backup:
            if not db.count("Grants", "Id = ?", (r["Id"],)):
                cols = list(r.keys())
                db.fixture_write(f"INSERT INTO Grants ({', '.join(cols)}) VALUES ({', '.join('?' for _ in cols)}) /* {self.label} */", tuple(r[c] for c in cols), label=self.label)
        self.grant_backup = []
        for tab_id, flag in self.tab_backup:
            db.fixture_write("UPDATE ShiftTabs SET IsActive = ? WHERE Id = ?", (flag, tab_id), label=self.label)
        self.tab_backup = []

    def commit_report(self, page, timeout=30000):
        """Press Commit and read the answer of ``CommitDraft``.  -> ``{status, json}``."""
        with page.expect_response(lambda r: "handler=CommitDraft" in r.url and r.request.method == "POST", timeout=timeout) as info:
            page.locator("#commitDraftBtn").click()
        resp = info.value
        try:
            body = resp.json()
        except Exception:  # noqa: BLE001 - recorded as None
            body = None
        return {"status": resp.status, "json": body}

    def case_l109(self):
        P, rec = self.problems["L1-09"], self.ev["cases"].setdefault("L1-09", {})
        import test_p0_09_assign_scope as p09
        i = self.ids
        d, day, start = self.dn("L1-09")
        text_a, text_b = self.tag("L109 staged slot A"), self.tag("L109 staged slot B")
        self.pace(WRITER, 140)
        try:
            with Section(P, "L1-09/grant-removed-before-commit"):
                page, net, log = self.shifts(WRITER, "l109a", start=start)
                sid = self.enter_draft(page)
                check(P, self.stage_text(page, self.MOR, d, text_a) == 200, "staging the slot text failed")
                cells0 = db.count("DraftCells", "DraftSessionId = ?", (sid,))
                try:
                    res = p09.sheet_assign(page, self.NIG, d, i.subject, self.dana_name, P, "L1-09 stage assignment")
                    rec["stagedAssign"] = {"status": res["status"], "json": res["json"]}
                except Exception as ex:  # noqa: BLE001 - recorded: the annotation half of the case still runs
                    rec["stagedAssign"] = {"error": err_text(ex)}
                    self.close_all(page)
                cells1 = db.count("DraftCells", "DraftSessionId = ?", (sid,))
                rec["stagedCells"] = [cells0, cells1]
                gone = self.revoke_grants(WRITER, "AssignShifts")
                rec["revokedGrants"] = len(gone)
                check(P, len(gone) >= 1, "moladmin_oren holds no AssignShifts grant to remove")
                with self.allow(page, 401, 403, 409):
                    rep = self.commit_report(page)
                rec["commitAfterGrantRemoval"] = {"status": rep["status"], "json": rep["json"]}
                self.restore_fixtures()
                j = rep["json"] if isinstance(rep["json"], dict) else {}
                check(P, self.ft("slot", d, i.st_morning) is None, "the staged slot text was published although the drafter had lost AssignShifts")
                unauth = j.get("annotationsUnauthorized") or []
                check(P, rep["status"] in (200, 403) and (rep["status"] == 403 or len(unauth) >= 1), f"the commit answer does not report the staged text as refused: {rep['status']} {j.get('annotationsUnauthorized')} / {j.get('unauthorized')}")
                if cells1 > cells0:
                    check(P, rep["status"] == 403 or len(j.get("unauthorized") or []) >= 1 or len(j.get("skipped") or []) >= 1, f"the staged assignment is not reported as unauthorized / skipped: {j}")
                    check(P, not db.q("SELECT 1 FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId WHERE a.UserId = ? AND si.ShiftTypeId = ? AND si.WorkDate = ?", (i.subject, i.st_night, d)),
                          "the staged assignment was applied although the drafter had lost AssignShifts")
                self.register_assignment(i.subject, i.st_night, d)
                check(P, db.count("Grants", "UserId = ?", (db.user_id(WRITER),)) >= len(gone), "the grants were not restored")
        finally:
            self.restore_fixtures()
        with Section(P, "L1-09/tab-deactivated-before-commit"):
            try:
                page, net, log = self.shifts(WRITER, "l109b", start=start, tab=i.tab_geo)
                sid = self.enter_draft(page)
                check(P, self.stage_text(page, self.AFT, d, text_b) == 200, "staging the slot text on the Geo tab failed")
                scope = f"{self.scope_key()}:tab{i.tab_geo}"
                staged = [r for r in self.draft_rows() if r["DraftSessionId"] == sid]
                check(P, len(staged) == 1, f"staged rows {staged}")
                was = db.scalar("SELECT IsActive FROM ShiftTabs WHERE Id = ?", (i.tab_geo,))
                self.tab_backup.append((i.tab_geo, was))
                db.fixture_write("UPDATE ShiftTabs SET IsActive = 0 WHERE Id = ?", (i.tab_geo,), label=self.label)
                with self.allow(page, 401, 403, 404, 409):
                    rep = self.commit_report(page)
                rec["commitAfterTabDeactivation"] = {"status": rep["status"], "json": rep["json"]}
                self.restore_fixtures()
                j = rep["json"] if isinstance(rep["json"], dict) else {}
                live = db.q("SELECT Text FROM CalendarFreeTexts WHERE ScopeKey = ? AND AnchorKind = 3 AND Date = ? AND TargetId = ?", (scope, d, i.st_afternoon))
                check(P, not live, f"the staged text was published to a deactivated tab: {live}")
                refused = (j.get("annotationsUnauthorized") or []) + (j.get("annotationsRejected") or [])
                check(P, rep["status"] in (403, 404, 409) or len(refused) >= 1, f"the commit answer does not report the staged text as refused: {rep['status']} {j}")
                check(P, db.scalar("SELECT IsActive FROM ShiftTabs WHERE Id = ?", (i.tab_geo,)) == was, "the Geo tab was not put back")
            finally:
                self.restore_fixtures()

    # ------------------------------------------------------------------------------------------------------------ L1-10
    def case_l110(self):
        P, rec = self.problems["L1-10"], self.ev["cases"].setdefault("L1-10", {})
        i = self.ids
        d, day, start = self.dn("L1-10")
        text = self.tag("L110 unsaved text")
        self.pace(WRITER, 60)
        page1, net1, log1 = self.shifts(WRITER, "l110", start=start)
        ctx = self.context_of(WRITER, "l110")
        url = page1.url.replace(ui.base(), "")
        page2 = ctx.new_page()
        self._hook(page2, WRITER)
        extra = [page2]
        try:
            with Section(P, "L1-10/other-tab-notice"):
                # The notice rides on the browser's ``storage`` event (calendar-annotation-drafts.js): tab 2 learns of tab 1's typing while ITS editor is open on the same text,
                # so tab 2 opens its editor first and tab 1 types afterwards.
                ui.goto(page2, url)
                ui.wait_realtime(page2)
                ui.reveal_row(page2, self.AFT)
                page2.focus(ui.cell_selector(self.AFT, d))
                page2.keyboard.press("F2")
                page2.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
                self.wait_ed_ready(page2)
                self.open_cell_editor(page1, self.AFT, d)
                page1.keyboard.type(text)
                try:       # the browser draft is written after the editor's own short delay (``draftDelayMs``): a condition, not a sleep
                    keys1 = self.pwait(page1, lambda: self.draft_keys_of(page1), 8.0, "the browser draft of tab 1")
                except TimeoutError:
                    keys1 = []
                rec["draftKeysTab1"] = len(keys1)
                check(P, len(keys1) >= 1, "no draft is kept in the browser while tab 1 types")
                notice = self.en.get("FreeText_OtherTab") or "This text is being edited in another tab."
                shown = ui.observe(page2, "(t) => { const n = document.querySelector('.cal-ft-editor .cal-ft-editor__notices'); return !!n && !n.hidden && n.textContent.indexOf(t) >= 0; }", arg=notice, ms=8000)
                st2 = self.ed(page2)
                rec["tab2Editor"] = {"notices": st2 and st2["notices"], "panel": st2 and st2["panel"], "value": st2 and st2["value"]}
                check(P, shown, f"tab 2 does not say the text is edited in another tab: notices {st2 and st2['notices']!r}")
                page2.keyboard.press("Escape")
                self.wait_ed_gone(page2)
            with Section(P, "L1-10/logout-clears-drafts"):
                self.unload_ok.add(id(page1))
                with page1.expect_navigation(wait_until="domcontentloaded", timeout=30000):
                    page1.evaluate("() => { const f = document.querySelector('form[action*=\"/Auth/Logout\"]'); if (!f) throw new Error('no logout form'); f.requestSubmit(); }")
                page1.wait_for_load_state("networkidle")
                rec["afterLogoutUrl"] = ui.path_of(page1.url)
                left = self.draft_keys_of(page1)
                check(P, not left, f"logout left {len(left)} draft key(s) in the browser store")
            with Section(P, "L1-10/other-user-in-the-same-profile"):
                page3 = ui.login(ctx, PEER)
                self._hook(page3, PEER)
                extra.append(page3)
                ui.goto(page3, url)
                ui.wait_realtime(page3)
                ui.reveal_row(page3, self.AFT)
                page3.focus(ui.cell_selector(self.AFT, d))
                page3.keyboard.press("F2")
                page3.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
                ui.observe(page3, "() => false", ms=1200)
                st3 = self.ed(page3)
                rec["otherUserEditor"] = {"value": st3 and st3["value"], "panel": st3 and st3["panel"], "actions": st3 and st3["actions"]}
                check(P, st3 is not None and st3["value"] == "" and not st3["panel"] and "useRecovery" not in (st3["actions"] or []), f"the second user is offered: {rec['otherUserEditor']}")
                check(P, not any(text in (k or "") for k in self.draft_keys_of(page3)), "the first user's draft key is still in the browser store")
                page3.keyboard.press("Escape")
                self.wait_ed_gone(page3)
        finally:
            for p in extra:
                try:
                    p.close()
                except PlaywrightError:
                    pass

    # ------------------------------------------------------------------------------------------------------------ L1-11
    INH_JS = r"""(date) => { const th = document.querySelector('th.excel-calendar__header-day[data-date="' + date + '"]'); if (!th) return null; const inh = th.querySelector('.cal-annot--inherited');
      return { inherited: inh ? (inh.textContent || '').replace(/\s+/g, ' ').trim() : null, controls: inh ? inh.querySelectorAll('button, a, input, textarea').length : 0,
               own: ((th.querySelector('.cal-annot__text') || {}).textContent || '').trim(), pencil: !!th.querySelector('.cal-annot__edit') }; }"""

    def case_l111(self):
        P, rec = self.problems["L1-11"], self.ev["cases"].setdefault("L1-11", {})
        i = self.ids
        d, day, start = self.dn("L1-11")
        fire, geo = self.tag("Fire drill"), self.tag("Geo briefing")
        geo_scope, all_scope = f"{self.scope_key()}:tab{i.tab_geo}", self.scope_key()
        self.pace(WRITER, 110)
        with Section(P, "L1-11/write-at-both-levels"):
            page, net, log = self.shifts(WRITER, "l111a", start=start, tab=0)
            self.open_header_editor(page, d)
            check(P, self.type_save(page, fire) == 200, "saving the All-tab header text failed")
            self.wait_ed_gone(page)
            gpage, gnet, glog = self.shifts(WRITER, "l111g", start=start, tab=i.tab_geo)
            st = self.open_header_editor(gpage, d)
            rec["geoEditorLevel"] = st["level"]
            check(P, self.type_save(gpage, geo) == 200, "saving the Geo-tab header text failed")
            self.wait_ed_gone(gpage)
            rows = {r["ScopeKey"]: r["Text"] for r in db.q("SELECT ScopeKey, Text FROM CalendarFreeTexts WHERE AnchorKind = 1 AND Date = ? AND Id > ?", (d, self.fx.baseline["CalendarFreeTexts"]))}
            check(P, rows == {all_scope: fire, geo_scope: geo}, f"stored header rows by scope key {rows}")
        with Section(P, "L1-11/read-only-inherited-lines"):
            expect = [("All", 0, fire, geo, None), ("Geo", i.tab_geo, geo, fire, None), ("Tacti", self.tacti_id(), "", fire, geo)]
            for name, tab_id, own, inh_has, inh_not in expect:
                pg, _n, _l = self.shifts(WRITER, "l111r", start=start, tab=tab_id)
                self.idle(pg)
                h = pg.evaluate(self.INH_JS, d)
                rec[f"tab{name}"] = h
                check(P, h is not None, f"{name}: no header cell")
                if h is None:
                    continue
                check(P, (own in h["own"]) if own else not h["own"], f"{name}: the header's own text is {h['own']!r} (expected {own!r})")
                check(P, h["inherited"] is not None and inh_has in h["inherited"] and h["controls"] == 0, f"{name}: the inherited line is {h['inherited']!r} with {h['controls']} controls (expected read-only, naming {inh_has!r})")
                if inh_not:
                    check(P, inh_not not in (h["inherited"] or ""), f"{name}: the inherited line shows the Geo text: {h['inherited']!r}")
                check(P, h["pencil"], f"{name}: the header has no pencil")
        with Section(P, "L1-11/tab-deactivated-then-reactivated"):
            try:
                was = db.scalar("SELECT IsActive FROM ShiftTabs WHERE Id = ?", (i.tab_geo,))
                self.tab_backup.append((i.tab_geo, was))
                db.fixture_write("UPDATE ShiftTabs SET IsActive = 0 WHERE Id = ?", (i.tab_geo,), label=self.label)
                res = self.post(WRITER, "FreeText", {"scope": geo_scope, "kind": "header", "date": self.w.d(12), "target": 0, "text": self.tag("to a deactivated tab"), "baseVersion": 0}, deliberate=(400, 403, 404, 409))
                rec["writeToDeactivated"] = {"status": res["status"], "text": res["text"][:160]}
                check(P, res["status"] >= 400, f"a write to a deactivated tab answered {res['status']}")
                check(P, not db.q("SELECT 1 FROM CalendarFreeTexts WHERE ScopeKey = ? AND Date = ?", (geo_scope, self.w.d(12))), "a row was stored for the deactivated tab")
                pg, _n, _l = self.shifts(WRITER, "l111r", start=start, tab=0)
                rec["allWhileDeactivated"] = pg.evaluate(self.INH_JS, d)
            finally:
                self.restore_fixtures()
            res = self.post(WRITER, "FreeText", {"scope": geo_scope, "kind": "header", "date": d, "target": 0, "text": geo + " v2", "baseVersion": 1})
            check(P, res["status"] == 200, f"after the reactivation a write to the Geo tab answered {res['status']}")
            pg, _n, _l = self.shifts(WRITER, "l111r", start=start, tab=0)
            h = pg.evaluate(self.INH_JS, d)
            check(P, h is not None and h["inherited"] and "Geo briefing" in h["inherited"], f"after the reactivation the All tab's inherited line is {h}")
        with Section(P, "L1-11/tab-deleted-in-the-admin-page"):
            self.fx.insert_tabs([("tabdel", None)])
            tab = self.fx.tabs["tabdel"]
            qa_scope = self.fx.scopes["tabdel"]
            ptmp = self.actor(WRITER)
            self.fx.save_text(ptmp, "l111-del", "tabdel", "header", self.w.day(11), 0, self.tag("text of the tab that gets deleted"))
            admin = self.page(WRITER, "l111admin")
            ui.goto(admin, f"/Admin/Organization/Tabs?MoleculeId={i.mol}&JobTypeId={i.jt}")
            btn = admin.locator(f'.js-delete-tab[data-id="{tab["id"]}"]').first
            if btn.count() == 0:
                P.append("L1-11: the admin Tabs page lists no delete button for the QA tab (a molecule / job type filter?)")
            else:
                btn.scroll_into_view_if_needed()
                btn.click()
                admin.wait_for_selector("#js-feedback-confirm.is-open", state="visible", timeout=10000)
                with admin.expect_navigation(wait_until="domcontentloaded", timeout=30000):
                    admin.locator('#js-feedback-confirm [data-action="ok"]').click()
                check(P, db.count("ShiftTabs", "Id = ?", (tab["id"],)) == 0, "the tab is still in the DB after the admin delete")
                pg, _n, _l = self.shifts(WRITER, "l111r", start=start, tab=0)
                h = pg.evaluate(self.INH_JS, d)
                rec["allAfterDelete"] = h
                check(P, h is not None and h["inherited"] and self.en["Annotation_RemovedTab"] in h["inherited"], f"after the tab was deleted the All tab's inherited line is {h and h['inherited']!r} (expected '(removed tab)')")
                res = self.post(WRITER, "FreeText", {"scope": qa_scope, "kind": "header", "date": self.w.d(12), "target": 0, "text": self.tag("to a deleted tab"), "baseVersion": 0}, deliberate=(400, 403, 404, 409))
                check(P, res["status"] >= 400, f"a write to a deleted tab answered {res['status']}")

    def tacti_id(self):
        return db.scalar("SELECT Id FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ? AND NameEn = 'Tacti'", (self.ids.mol, self.ids.jt))

    # ------------------------------------------------------------------------------------------------------------ L1-12
    def case_l112(self):
        P, rec = self.problems["L1-12"], self.ev["cases"].setdefault("L1-12", {})
        from fixtures import make_second_tenant as mst
        # the fixture drives the admin pages by their English button texts: the owner persona (a Hebrew run of L1-02 stored he-IL for it) must read en-US first
        uid_o = db.user_id(common.OWNER_PERSONA)
        self.langs.setdefault(common.OWNER_PERSONA, {"initial": preferred_language(uid_o), "afterLogin": preferred_language(uid_o)})
        if preferred_language(uid_o) != "en-US":
            lctx, lpage = self.ctx.login(common.OWNER_PERSONA)
            try:
                set_culture(lctx, "en-US")
                lpage.goto(ui.base() + "/My", wait_until="domcontentloaded", timeout=60000)
                db.wait_for(lambda: preferred_language(uid_o) == "en-US", timeout=20.0, interval=0.5, what="the stored language of the owner persona to read en-US")
            finally:
                self.ctx.close_context(lctx, "l112 owner language")
        orig_submit = mst._submit

        def spy_submit(pg, form_sel, button_text):
            try:
                return orig_submit(pg, form_sel, button_text)
            except Exception:  # noqa: BLE001 - evidence of where the admin page was, then the failure goes on
                try:
                    rec.setdefault("tenantSubmitDiag", []).append(pg.evaluate("() => ({ url: location.pathname + location.search, title: document.title, forms: Array.from(document.querySelectorAll('form')).map(f => f.getAttribute('action')).slice(0, 8), "
                                                                              "heading: (document.querySelector('h1, h2') || {}).textContent, alerts: Array.from(document.querySelectorAll('.alert, [role=alert]')).map(a => (a.textContent || '').trim().slice(0, 100)).slice(0, 3) })"))
                    ui.shot(pg, "l112_tenant_create_project")
                except Exception:  # noqa: BLE001
                    pass
                raise
        mst._submit = spy_submit
        try:
            t = mst.ensure_second_tenant(self.ctx.browser)
        except PlaywrightTimeout as ex:
            # seen once on a freshly started instance (the first Create Project click never found its form); only a first-step failure - nothing created yet - may be repeated
            if db.scalar("SELECT COUNT(*) FROM Projects WHERE Name = ?", (mst.PROJECT[0],)):
                raise
            rec["tenantFirstAttemptFailed"] = err_text(ex)[:300]
            t = mst.ensure_second_tenant(self.ctx.browser)
        finally:
            mst._submit = orig_submit
        rec["tenant"] = {"created": t.get("created"), "moleculeId": t.get("moleculeId"), "areaId": t.get("areaId")}
        mol = t["moleculeId"]
        jts = db.count("JobTypes", "AreaId = ?", (t["areaId"],))
        check(P, jts == 0, f"the second tenant's area holds {jts} job types (the case needs none)")
        mctx, mpage = mst.login_manager(self.ctx.browser)
        reqs = []
        mpage.on("request", lambda r: reqs.append(r.url.replace(ui.base(), "")) if ("Annotations" in r.url or "tech" in r.url.lower()) and "/hubs/" not in r.url else None)
        try:
            with Section(P, "L1-12/page"):
                resp = ui.goto(mpage, f"/Calendar/Shifts?MoleculeId={mol}", expect_ok=False)
                rec["status"] = resp.status if resp is not None else None
                facts = mpage.evaluate("""() => { const q = s => document.querySelectorAll(s).length; const e = document.querySelector('.cal-empty__message'); const g = document.querySelector('.excel-calendar');
                    return { path: location.pathname + location.search, grid: !!g, annotationsEnabled: g ? g.hasAttribute('data-annotations-enabled') : false, scope: g ? g.getAttribute('data-annotation-scope') : null,
                      pencils: q('.cal-annot__edit'), markers: q('.cal-notes-marker'), modes: q('[data-calendar-mode-option]'), empty: e ? e.textContent.replace(/\\s+/g, ' ').trim() : null,
                      cfg: (window.CalendarPageConfig || {}).moleculeId || null }; }""")
                rec["facts"] = facts
                rec["pageDetail"] = mpage.evaluate("""() => { const t = e => (e ? (e.textContent || '').replace(/\\s+/g, ' ').trim().slice(0, 200) : null); const g = document.querySelector('.excel-calendar');
                    return { rows: document.querySelectorAll('td[data-row-id]').length, rowIds: Array.from(document.querySelectorAll('tr[data-row-id], td[data-row-id]')).map(e => e.getAttribute('data-row-id')).filter((v, i, a) => a.indexOf(v) === i).slice(0, 8),
                      heads: document.querySelectorAll('th.excel-calendar__header-day').length, emptyBlock: !!document.querySelector('.cal-empty'), emptyTitle: t(document.querySelector('.cal-empty__title')),
                      jobTypeOptions: Array.from(document.querySelectorAll('select[name=JobTypeId] option')).map(o => o.textContent.trim()), gridAttrs: g ? Array.from(g.attributes).map(a => a.name).filter(n => n.indexOf('data-') === 0).slice(0, 12) : null,
                      main: t(document.querySelector('main, .page-content, #main-content')) }; }""")
                try:
                    ui.shot(mpage, "l112_second_tenant_shifts")
                except Exception:  # noqa: BLE001 - evidence only
                    pass
                check(P, facts["pencils"] == 0 and facts["markers"] == 0, f"write controls / markers on a calendar without job types: {facts}")
                check(P, not facts["annotationsEnabled"] or not facts["scope"], f"the page declares annotations on a molecule without job types: {facts}")
                if facts["empty"] is None:
                    self.finding("L1-12-F1", "S4", "A workforce molecule without job types shows only its Home / Offline rows: no Free Text / Cell Notes UI (correct, no :tech key) but also no hint explaining why. "
                                 "The hint 'Calendar_Empty_NoJobTypes' is rendered only in the row-less branch (Pages/Calendar/Shifts.cshtml ~387), which is not reached while Home / Offline rows exist.",
                                 molecule=mol, rows=rec["pageDetail"]["rowIds"])
                check(P, facts["empty"] is not None and self.en["Calendar_Empty_NoJobTypes"] in facts["empty"], f"no 'no job types' hint on the page: {facts['empty']!r}")
                check(P, not any(":tech" in r.lower() for r in reqs), f"a request names a tech key: {reqs[:5]}")
            with Section(P, "L1-12/no-tech-key-in-db"):
                bad = db.q("SELECT ScopeKey FROM CalendarFreeTexts WHERE ScopeKey LIKE ? OR ScopeKey LIKE '%tech%'", (f"shifts:{mol}:%",))
                bad2 = db.q("SELECT ScopeKey FROM CalendarCellNotes WHERE ScopeKey LIKE ? OR ScopeKey LIKE '%tech%'", (f"shifts:{mol}:%",))
                check(P, not bad and not bad2, f"scope keys exist for the molecule without job types: {bad} {bad2}")
        finally:
            try:
                mctx.close()
            except PlaywrightError:
                pass

    # ------------------------------------------------------------------------------------------------------------ L1-13
    def case_l113(self):
        P, rec = self.problems["L1-13"], self.ev["cases"].setdefault("L1-13", {})
        i = self.ids
        d, day, start = self.dn("L1-13")
        pending = self.tag("L113 pending text")
        self.pace(WRITER, 50)
        chosen = None
        d_plain = self.w.d(DAY["L1-13"] + 1)          # a day whose header has no text of its own
        with Section(P, "L1-13/precondition-header-text"):
            # a date header is an annotation anchor for a reader only while it carries text (the band is rendered with the text): oren writes one on the case's day
            res = self.post(WRITER, "FreeText", {"scope": self.scope_key(), "kind": "header", "date": d, "target": 0, "text": self.tag("L113 header text"), "baseVersion": 0})
            check(P, res["status"] == 200, f"the header text of the case answered {res['status']}")

        def add_day_note(pg, lg, row, date):
            """Quick Entry on ``row`` / ``date``, the 'Add day note' item: -> (composer value or None, toasts, editor open, writes)."""
            tried = [row] + [r_ for r_ in pg.evaluate(ROW_IDS_JS) if r_ != row]
            for r_ in tried:
                try:
                    self.click_body(pg, r_, date)
                    break
                except RuntimeError:             # no free point in that cell (it is covered by text / chips): the next row of the same column
                    continue
            try:
                pg.wait_for_selector("input.quick-entry-input", state="visible", timeout=8000)
            except PlaywrightTimeout:
                rec["addDayNoteDiag"] = {"row": r_, "date": date, "state": pg.evaluate("() => ({ mode: window.CalendarModes && window.CalendarModes.effective(), qe: window.quickEntryActive, open: !!document.querySelector('.cal-ft-editor, .modal.is-open, .bottom-sheet--open'), toasts: Array.from(document.querySelectorAll('.toast')).map(t => (t.textContent || '').trim().slice(0, 80)) })")}
                try:
                    ui.shot(pg, "l113_add_day_note_noinput")
                except Exception:  # noqa: BLE001 - evidence only
                    pass
                raise
            pg.locator("input.quick-entry-input").press_sequentially(pending)
            pg.wait_for_selector(".quick-entry-dropdown .quick-entry-item--day-note", state="visible", timeout=8000)
            mk = lg.mark()
            pg.locator(".quick-entry-dropdown .quick-entry-item--day-note").click()
            try:
                pg.wait_for_selector("#calNoteText", state="visible", timeout=6000)
                composer = pg.evaluate("() => (document.getElementById('calNoteText') || {}).value")
            except PlaywrightError:
                composer = None
            toasts = pg.evaluate("() => Array.from(document.querySelectorAll('.toast')).map(t => (t.textContent || '').replace(/Dismiss\\d*$/, '').replace(/\\s+/g, ' ').trim().slice(0, 120))")
            return composer, toasts, self.ed(pg) is not None, lg.posts(mk, "Annotations/FreeText")

        def leave_composer(pg):
            """Cancel the Add note composer (typed text -> 'Discard the unsaved note?' confirm -> Discard)."""
            clicked = pg.evaluate("""() => { let n = document.getElementById('calNoteText'); while (n && n !== document.body) {
                const b = Array.from(n.querySelectorAll('button')).find(x => /^(Cancel|\\u05d1\\u05d9\\u05d8\\u05d5\\u05dc)$/.test((x.textContent || '').trim()));
                if (b) { b.click(); return true; } n = n.parentElement; } return false; }""")
            if not clicked:
                pg.keyboard.press("Escape")
            try:
                pg.wait_for_selector(".modal--feedback.is-open [data-action=\"ok\"]", state="visible", timeout=2500)
                pg.locator(".modal--feedback.is-open [data-action=\"ok\"]").click()
            except PlaywrightTimeout:
                pass
            self.close_all(pg)

        with Section(P, "L1-13/non-assigner"):
            anchor_js = ("(dd) => { const h = document.querySelector('th.excel-calendar__header-day[data-date=\"' + dd + '\"]'); const a = (window.CalendarAnnotations && h && typeof window.CalendarAnnotations.anchorOf === 'function') ? window.CalendarAnnotations.anchorOf(h) : null; "
                         "return a ? { writable: a.writable, inWriteWindow: a.inWriteWindow } : null; }")
            for persona in ("mil1", "alhut1_tzafona", "emp_tz_text", "group1", "kabar_hir", "mgr_alhut_tz", "dir_alhut"):          # personas whose first login already happened in the snapshot (a first login writes its template grants)
                try:
                    self.pace(persona, 20)
                    page, net, log = self.shifts(persona, "l113n", start=start, mode="shift")
                    modes = page.evaluate(MODES_JS)
                    anc = page.evaluate(anchor_js, d)
                except Exception as ex:      # noqa: BLE001 - a persona that cannot open the page is simply not a candidate
                    rec.setdefault("candidates", {})[persona] = {"error": err_text(ex)}
                    try:
                        self.drop(persona, "l113n")
                    except Exception:      # noqa: BLE001
                        pass
                    continue
                rec.setdefault("candidates", {})[persona] = {"options": modes["options"], "headerAnchor": anc}
                if "quickEntry" in modes["options"] and anc is not None and not anc["writable"]:
                    chosen = persona
                    break
                self.drop(persona, "l113n")
            check(P, chosen is not None, f"no persona shows the Quick Entry option with a header it may add a note to but not write (tried {rec.get('candidates')})")
            if chosen:
                rec["persona"] = chosen
                rec["nonAssigner"] = {}
                for view in ("user", "shift"):          # By Person (people rows) and By Shift (shift rows): the day note is the date header's, whatever the row
                    pg, nt, lg = self.shifts(chosen, f"l113n{view}", start=start, mode=view)
                    self.select_mode(pg, "quickEntry")
                    rows = pg.evaluate(ROW_IDS_JS)
                    composer, toasts, editor, writes = add_day_note(pg, lg, rows[0] if rows else None, d)
                    rec["nonAssigner"][view] = {"composerValue": composer, "freeTextEditorOpened": editor, "toasts": toasts}
                    if composer is None:
                        try:
                            ui.shot(pg, f"l113_non_assigner_{view}")
                        except Exception:  # noqa: BLE001 - evidence only
                            pass
                    check(P, composer is not None and pending in composer, f"{view}: the non-assigner's 'Add day note' did not open the Cell Note composer with the pending text: composer {composer!r}, Free Text editor {editor}, toasts {toasts}")
                    check(P, not writes, f"{view}: a Free Text write was sent for a non-assigner: {writes}")
                    leave_composer(pg)
        with Section(P, "L1-13/read-only-viewer-observation"):
            # observation, not a verdict: the read-only employee (no header anchor of its own) is offered Quick Entry; what does "Add day note" do on a day with / without header text?
            persona = "emp_tz_alhut"
            self.pace(persona, 30)
            pg, nt, lg = self.shifts(persona, "l113v", start=start, mode="shift")
            rec["viewerObservation"] = {}
            if "quickEntry" in pg.evaluate(MODES_JS)["options"]:
                self.select_mode(pg, "quickEntry")
                rows = pg.evaluate(ROW_IDS_JS)
                for label, dd in (("withHeaderText", d), ("withoutHeaderText", d_plain)):
                    if pg.evaluate("() => !!window.CalendarModes && window.CalendarModes.effective() !== 'quickEntry'"):
                        self.select_mode(pg, "quickEntry")
                    composer, toasts, editor, writes = add_day_note(pg, lg, rows[0], dd)
                    rec["viewerObservation"][label] = {"composer": composer is not None, "toasts": toasts, "editor": editor, "writes": len(writes)}
                    leave_composer(pg)
                obs = rec["viewerObservation"]
                if not obs["withoutHeaderText"]["composer"] and obs["withoutHeaderText"]["toasts"]:
                    self.finding("L1-13-F1", "S4", "A read-only employee is offered Quick Entry and its 'Add day note' item. On a day whose header has no text, picking it shows the toast "
                                 "'The text could not be opened. Try again.' (calendar-quick-entry.js openDayNoteAnnotation -> cannotOpenDayNote: a date header is an annotation anchor for a "
                                 "non-writer only while it carries text, so neither the editor nor Add note can open). Nothing is written; the item cannot work for this persona there.",
                                 persona=persona, observation=obs)
            else:
                rec["viewerObservation"] = {"quickEntryOffered": False}
        with Section(P, "L1-13/assigner"):
            page, net, log = self.shifts(WRITER, "l113a", start=start)
            self.select_mode(page, "quickEntry")
            self.click_body(page, self.AFT, d_plain)
            page.wait_for_selector("input.quick-entry-input", state="visible", timeout=8000)
            page.locator("input.quick-entry-input").press_sequentially(pending)
            page.wait_for_selector(".quick-entry-dropdown .quick-entry-item--day-note", state="visible", timeout=8000)
            mark = log.mark()
            page.locator(".quick-entry-dropdown .quick-entry-item--day-note").click()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="attached", timeout=8000)
            st = self.wait_ed_ready(page)
            rec["assigner"] = {"where": st["where"], "value": st["value"]}
            check(P, st["where"] == self.dlab(page, d_plain) and pending in (st["value"] or ""), f"the assigner's 'Add day note' opened {st['where']!r} with {st['value']!r}")
            check(P, not log.writes(mark), f"the assigner's 'Add day note' wrote {log.writes(mark)} before Save")
            page.keyboard.press("Escape")
            self.wait_ed_gone(page)
            self.select_mode(page, "regular")

    # ------------------------------------------------------------------------------------------------------------ L1-14
    PHONE = b1t.Run.PHONE
    phone_mode = b1t.Run.phone_mode
    phone_tap = b1t.Run.phone_tap

    def case_l114(self):
        P, rec = self.problems["L1-14"], self.ev["cases"].setdefault("L1-14", {})
        i = self.ids
        d, day, start = self.dn("L1-14")
        self.pace(WRITER, 100)
        for culture in ("en-US", "he-IL"):
            tag_ = culture[:2]
            with Section(P, f"L1-14/{tag_}/touch"):
                page, net, log = self.shifts(WRITER, f"l114{tag_}", start=start, culture=None if culture == "en-US" else culture, **self.PHONE)
                route = PostRoute(page)
                try:
                    cell_row = self.MOR if tag_ == "en" else self.AFT           # a cell of its own per language: the first run's saved text must not be the second's start
                    self.phone_mode(page, "freeText", P)
                    st = self.phone_tap(page, cell_row, d)
                    check(P, st["fullscreen"], f"{tag_}: a tap did not open the full-screen editor")
                    mark = log.mark()
                    page.keyboard.type("a")
                    page.keyboard.press("Enter")
                    check(P, self.ed(page)["value"] == "a\n" and not log.posts(mark), f"{tag_}: Enter on touch: {self.ed(page)['value']!r}, writes {log.posts(mark)}")
                    url0 = page.url
                    page.evaluate("() => { window.__printed = 0; window.print = () => { window.__printed++; }; }")
                    page.keyboard.press("Alt+ArrowRight")
                    page.keyboard.press("Alt+ArrowLeft")
                    page.keyboard.press("Control+p")
                    ui.observe(page, "() => false", ms=600)
                    check(P, page.url == url0, f"{tag_}: Alt+Arrow moved the period while typing: {ui.path_of(page.url)}")
                    check(P, page.evaluate("() => window.__printed") == 0, f"{tag_}: Ctrl+P printed while typing")
                    check(P, self.ed(page) is not None and self.ed(page)["value"] == "a\n", f"{tag_}: the editor lost its text on Alt+Arrow / Ctrl+P: {self.ed(page)}")
                    route.mode = "500"
                    with self.allow(page, 500):
                        page.locator('.cal-ft-editor [data-ft-action="commit"]').first.tap()
                        st = self.wait_alert(page)
                        check(P, st["value"] == "a\n", f"{tag_}: the text after the failed save is {st['value']!r}")
                        page.locator('.cal-ft-editor [data-ft-action="escape"]').first.tap()
                        ui.observe(page, "() => false", ms=800)
                        after = self.ed(page)
                        rec[f"{tag_}CancelAfterFailedSave"] = {"editor": bool(after), "panel": after and after["panel"], "actions": after and after["actions"], "draftKeys": len(self.draft_keys_of(page))}
                        # the text must not be lost without asking: either the editor stays (asking) or the draft is kept for the next opening
                        check(P, after is not None or len(self.draft_keys_of(page)) >= 1, f"{tag_}: Cancel after a failed save dropped the text without asking and kept no draft")
                        confirm_open = page.locator("#js-feedback-confirm.is-open").count() > 0
                        rec[f"{tag_}CancelAsks"] = confirm_open
                        if confirm_open:                       # the app asks before it drops a text that failed to save: answer "keep it"
                            page.locator('#js-feedback-confirm [data-action="cancel"]').first.tap()
                            page.wait_for_function("() => !document.querySelector('#js-feedback-confirm.is-open')", timeout=6000)
                    route.mode = "pass"
                    if self.ed(page) is not None:              # the editor is still open with the text: the user saves it (Retry) and the editor goes
                        with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                            page.locator('.cal-ft-editor [data-ft-action="commit"]').first.tap()
                        check(P, info.value.status == 200, f"{tag_}: saving again answered {info.value.status}")
                        gone = self.wait_ed_gone(page, ms=8000)
                        if not gone:
                            now = self.ed(page)
                            rec[f"{tag_}EditorAfterSave"] = now and {k: now.get(k) for k in ("value", "alert", "notices", "panel", "actions")}
                        check(P, gone, f"{tag_}: the editor did not close after the save")
                    self.close_all(page)
                    self.phone_mode(page, "regular", P)
                finally:
                    route.close()
        with Section(P, "L1-14/mouse-on-touch"):
            page, net, log = self.shifts(WRITER, "l114m", start=start, viewport={"width": 1280, "height": 900}, has_touch=True, is_mobile=False)
            vis = page.evaluate("() => Array.from(document.querySelectorAll('[data-calendar-mode-option]')).filter(o => { const r = o.getBoundingClientRect(); return r.width > 0 && r.height > 0; }).map(o => o.getAttribute('data-calendar-mode-option'))")
            rec["modeSelectorVisible"] = vis
            # Playwright's touch emulation (has_touch) leaves no fine pointer (``any-pointer: fine`` is false), so Quick Entry is withheld by design (calendar-modes.js
            # finePointerPresent); a touchscreen laptop WITH a mouse cannot be emulated here and stays an owner hardware item.
            rec["anyPointerFine"] = page.evaluate("() => window.matchMedia('(any-pointer: fine)').matches")
            check(P, {"regular", "freeText"} <= set(vis) and (("quickEntry" in vis) == bool(rec["anyPointerFine"])), f"the mode selector shows {vis} on a touch-capable 1280 px browser (any-pointer: fine = {rec['anyPointerFine']})")
            self.select_mode(page, "freeText")
            self.click_body(page, self.NIG, d)           # a MOUSE click: pointerType mouse
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
            st = self.wait_ed_ready(page)
            rec["mouseClickEditor"] = {"where": st["where"], "fullscreen": st["fullscreen"]}
            check(P, st["where"] == self.where(page, self.NIG, d), f"a mouse click in Free Text mode opened {st['where']!r} (fullscreen {st['fullscreen']})")
            page.keyboard.press("Escape")
            self.wait_ed_gone(page)
            self.select_mode(page, "regular")
            ui.reveal_row(page, self.NIG)
            pt = page.evaluate(ui._FIND_BODY_POINT_JS, [self.NIG, d])
            check(P, pt.get("found") and pt.get("x") is not None, f"no free point in the cell for the tap: {pt}")
            page.touchscreen.tap(pt["x"], pt["y"])           # a TOUCH tap: pointerType touch
            try:
                page.wait_for_selector(SHEET + " .bottom-sheet__content", state="visible", timeout=6000)
                opened = True
            except PlaywrightError:
                opened = False
            check(P, opened, "a touch tap in Regular mode did not open the + sheet")
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => { const s = document.querySelector('.bottom-sheet'); return !s || s.hasAttribute('hidden'); }")
            check(P, self.ed(page) is None, "the tap opened the Free Text editor as well as the sheet")
        with Section(P, "L1-14/layered-escape"):
            # the Cell Notes panel (aside) is open; the focus moves to a cell and F2 opens the editor above it: Escape closes the top-most layer first
            page.focus(ui.cell_selector(self.AFT, d))
            page.keyboard.press("Shift+F2")
            page.wait_for_selector("#calNoteText", state="visible", timeout=8000)
            page.focus(ui.cell_selector(self.AFT, d))
            page.keyboard.press("F2")
            try:
                page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=6000)
                both = True
            except PlaywrightError:
                both = False
            aside_open = page.evaluate("() => { const a = document.getElementById('calCellNotesAside'); return !!a && !a.hidden; }")
            rec["layers"] = {"editorOpenedOverAside": both, "asideOpen": aside_open}
            if both:
                page.keyboard.press("Escape")
                self.wait_ed_gone(page)
                still = page.evaluate("() => { const a = document.getElementById('calCellNotesAside'); return !!a && !a.hidden; }")
                check(P, still, "Escape closed the Cell Notes panel before the editor above it")
                page.keyboard.press("Escape")
                ui.observe(page, "() => { const a = document.getElementById('calCellNotesAside'); return !a || a.hidden; }", ms=4000)
            else:
                rec["layersNote"] = "the editor does not open over an open Cell Notes panel (F2 ignored): the two layers cannot be stacked by keyboard"
            self.close_all(page)

    # ------------------------------------------------------------------------------------------------------------ L1-15
    def case_l115(self):
        P, rec = self.problems["L1-15"], self.ev["cases"].setdefault("L1-15", {})
        i = self.ids
        d, day, start = self.dn("L1-15")
        own, q1, q2 = self.tag("L115 own echo"), self.tag("L115 q1"), self.tag("L115 q2")
        self.pace(WRITER, 120)
        p1 = self.page(WRITER, "l115a")
        frames = Frames(p1)
        page, net, log = self.shifts(WRITER, "l115a", start=start)
        route = PostRoute(page)
        ctx = self.context_of(WRITER, "l115a")
        p2 = ctx.new_page()
        self._hook(p2, WRITER)
        try:
            ui.goto(p2, page.url.replace(ui.base(), ""))
            ui.wait_realtime(p2)
            with Section(P, "L1-15/own-echo-is-not-a-conflict"):
                self.open_cell_editor(page, self.AFT, d)
                page.keyboard.type(own)
                route.mode = "delay"
                mark = frames.mark()
                page.keyboard.press("Control+Enter")
                self.pwait(page, lambda: len(route.delayed) == 1, 15.0, "the delayed save to reach the server")
                echoed = self.pwait(page, lambda: any(n.startswith("Annotation") for n in frames.names[mark:]), 12.0, "the own AnnotationChanged echo")
                st = self.ed(page)
                rec["editorWhileEchoed"] = {"notices": st and st["notices"], "panel": st and st["panel"], "actions": st and st["actions"]}
                check(P, st is not None and self.en["FreeText_ChangedElsewhere"] not in (st["notices"] or "") and not (st["panel"] or ""), f"the own echo shows the editor as: notices {st and st['notices']!r}, panel {st and st['panel']!r}")
                route.release("continue")
                check(P, self.wait_ed_gone(page, ms=10000), "the editor did not close after the delayed save was answered")
                check(P, self.ft_text("slot", d, i.st_afternoon) == own, f"stored text {self.ft_text('slot', d, i.st_afternoon)!r}")
            with Section(P, "L1-15/second-tab-updates"):
                shown = ui.observe(p2, "([r, dd, t]) => { const c = document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + dd + '\"]'); return !!c && c.textContent.indexOf(t) >= 0; }", arg=[self.AFT, d, own], ms=10000)
                check(P, shown, "the second tab of the same user did not show the saved text")
            with Section(P, "L1-15/queued-saves-never-conflict"):
                self.idle(page)
                self.open_cell_editor(page, self.NIG, d)
                page.keyboard.type(q1)
                route.mode = "delay"
                mark_log = log.mark()
                page.keyboard.press("Tab")
                self.pwait(page, lambda: len(route.delayed) == 1, 15.0, "the first delayed save")
                moved = ui.observe(page, "([w]) => { const x = document.querySelector('.cal-ft-editor .cal-ft-editor__where'); return !!x && x.textContent.indexOf(w) < 0; }", arg=[self.dlab(page, d)], ms=2500)
                rec["movedBeforeAnswer"] = moved
                if moved:
                    self.wait_ed_ready(page)             # the next cell's text is read first: typing before that goes nowhere
                    page.keyboard.type(q2)
                    page.keyboard.press("Tab")
                if moved:        # the second text is a different anchor: its save may be in flight at once (held by the route too); the release waits for it to arrive
                    try:
                        self.pwait(page, lambda: len(route.delayed) >= 2, 5.0, "the second save to reach the route")
                    except TimeoutError:
                        rec["secondSaveHeldTogether"] = False
                    else:
                        rec["secondSaveHeldTogether"] = True
                route.mode = "pass"
                route.release("continue")
                if moved:
                    try:
                        self.pwait(page, lambda: len([p for p in log.posts(mark_log, "Annotations/FreeText") if p["status"]]) >= 2, 20.0, "the queued second save")
                    except TimeoutError:
                        now = self.ed(page)
                        rec["queuedDiag"] = {"posts": [(p["m"], p["status"]) for p in log.posts(mark_log, "Annotations/FreeText")], "routeSeen": route.seen, "editor": now and {k: now.get(k) for k in ("where", "value", "alert", "notices", "panel")},
                                             "unsaved": page.evaluate("() => Array.from(document.querySelectorAll('[data-ft-unsaved]')).map(c => (c.getAttribute('data-row-id') || '') + '@' + (c.getAttribute('data-date') || ''))")}
                        raise
                else:
                    self.pwait(page, lambda: len([p for p in log.posts(mark_log, "Annotations/FreeText") if p["status"]]) >= 1, 20.0, "the first save")
                sts = [p["status"] for p in log.posts(mark_log, "Annotations/FreeText")]
                rec["queuedStatuses"] = sts
                check(P, sts and all(s_ == 200 for s_ in sts), f"queued saves answered {sts}")
                check(P, 409 not in sts, f"queued saves conflicted: {sts}")
                check(P, self.ft_text("slot", d, i.st_night) == q1, f"stored first text {self.ft_text('slot', d, i.st_night)!r}")
                if moved:
                    nxt = self.w.d(DAY["L1-15"] + 1)
                    check(P, self.ft_text("slot", nxt, i.st_night) == q2, f"stored second text {self.ft_text('slot', nxt, i.st_night)!r}")
                self.close_all(page)
        finally:
            route.close()
            try:
                p2.close()
            except PlaywrightError:
                pass

    # ------------------------------------------------------------------------------------------------------------ L1-16
    OLD_COMMIT = "e02fd55"

    def old_client_qe_on(self, page):
        """An old client's way into Quick Entry: its own toggle button (the old script binds it; the switched-on page hides the button, so the click is dispatched)."""
        page.locator("#quickEntryToggle").dispatch_event("click")
        page.wait_for_function("() => window.quickEntryActive === true", timeout=10000)

    def old_js(self, path):
        import subprocess
        repo = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
        out = subprocess.run(["git", "-C", repo, "show", f"{self.OLD_COMMIT}:{path}"], capture_output=True, check=True)
        return out.stdout

    def case_l116(self):
        P, rec = self.problems["L1-16"], self.ev["cases"].setdefault("L1-16", {})
        i = self.ids
        d, day, start = self.dn("L1-16")
        qe_old, ie_old = self.old_js("wwwroot/js/calendar-quick-entry.js"), self.old_js("wwwroot/js/calendar-inline-edit.js")
        rec["oldFiles"] = {"commit": self.OLD_COMMIT, "quickEntryBytes": len(qe_old), "inlineEditBytes": len(ie_old),
                           "sha256": {"quickEntry": hashlib.sha256(qe_old).hexdigest()[:16], "inlineEdit": hashlib.sha256(ie_old).hexdigest()[:16]}}
        served = {"hits": []}

        def serve(route):
            url = route.request.url
            body = qe_old if "/js/calendar-quick-entry.js" in url else ie_old
            served["hits"].append(url.replace(ui.base(), "")[:80])
            route.fulfill(status=200, content_type="application/javascript", body=body)

        pat_qe, pat_ie = "**/js/calendar-quick-entry.js*", "**/js/calendar-inline-edit.js*"
        c0 = self.counts()
        self.pace(WRITER, 80)
        page = self.page(WRITER, "l116")
        page.route(pat_qe, serve)
        page.route(pat_ie, serve)
        try:
            with Section(P, "L1-16/old-day-note"):
                page, net, log = self.shifts(WRITER, "l116", start=start)
                rec["servedOld"] = sorted(set(served["hits"]))
                check(P, any("quick-entry" in h for h in served["hits"]) and any("inline-edit" in h for h in served["hits"]), f"the old scripts were not served to the page: {served['hits']}")
                self.old_client_qe_on(page)
                self.click_body(page, self.AFT, d)
                page.wait_for_selector("input.quick-entry-input", state="visible", timeout=8000)
                page.locator("input.quick-entry-input").press_sequentially(self.tag("L116 old day note"))
                page.wait_for_selector(".quick-entry-dropdown .quick-entry-item--day-note", state="visible", timeout=8000)
                with self.allow(page, 400):
                    with ui.wait_response(page, "QuickAddDayNote", method="POST") as info:
                        page.locator(".quick-entry-dropdown .quick-entry-item--day-note").click()
                    body = info.value.json() if info.value.status == 400 else None
                    ui.observe(page, "() => !!document.querySelector('.toast')", ms=4000)
                toasts = page.evaluate("() => Array.from(document.querySelectorAll('.toast')).map(t => (t.textContent || '').replace(/Dismiss\\d*$/, '').replace(/\\s+/g, ' ').trim().slice(0, 160))")
                rec["oldDayNote"] = {"status": info.value.status, "error": body and body.get("error"), "toasts": toasts}
                check(P, info.value.status == 400 and isinstance(body, dict), f"the old client's day note answered {info.value.status}")
                check(P, any(self.en["LegacyWrite_Disabled"] in t for t in toasts), f"the old client shows {toasts} instead of the server's reload message")
                check(P, self.counts() == c0, f"the old day note changed rows: {c0} -> {self.counts()}")
                self.close_all(page)
            with Section(P, "L1-16/old-text-entry"):
                cpage, cnet = self.open_chores(WRITER, "l116c", start=start)
                cpage.route(pat_qe, serve)
                cpage.route(pat_ie, serve)
                ui.goto(cpage, cpage.url.replace(ui.base(), ""))
                ui.wait_realtime(cpage)
                self.old_client_qe_on(cpage)
                row = next((r for r in self.visible_row_ids(cpage) if r.startswith("user-")), None)
                check(P, row is not None, "the Chores page shows no person row")
                if row:
                    # The click path cannot reach the OLD input here: the current page scripts (served unchanged) own a Chores cell click in regular mode and open the Cell Notes editor
                    # first (recorded below), so the stale client's own text-entry function (the exact code that POSTs QuickAddTextEntry and shows the toasts) is called directly.
                    self.click_body(cpage, row, d)
                    cpage.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="attached", timeout=8000)
                    rec["oldClientClickOpens"] = "the Cell Notes editor (new page scripts take the click before the stale Quick Entry handler)"
                    self.close_all(cpage)
                    uid = int(row.split("-", 1)[1])
                    has_fn = cpage.evaluate("() => typeof window.quickAddTextEntry === 'function'")
                    check(P, has_fn, "the stale calendar-inline-edit.js does not expose quickAddTextEntry")
                    if has_fn:
                        with self.allow(cpage, 400):
                            with ui.wait_response(cpage, "QuickAddTextEntry", method="POST") as info2:
                                cpage.evaluate("([dd, u]) => { window.quickAddTextEntry(dd, u, 'zzqq old note'); }", [d, uid])
                            ui.observe(cpage, "() => !!document.querySelector('.toast')", ms=4000)
                        toasts = cpage.evaluate("() => Array.from(document.querySelectorAll('.toast')).map(t => (t.textContent || '').replace(/Dismiss\\d*$/, '').replace(/\\s+/g, ' ').trim().slice(0, 160))")
                        rec["oldTextEntry"] = {"status": info2.value.status, "toasts": toasts}
                        check(P, info2.value.status == 400, f"the old client's text entry answered {info2.value.status}")
                        check(P, bool(toasts), "the old client's text entry showed no message at all")
                        check(P, self.counts() == c0, f"the old text entry changed rows: {c0} -> {self.counts()}")
        finally:
            for pg in list(self.pages.values()):
                for pat in (pat_qe, pat_ie):
                    try:
                        pg[1].unroute(pat)
                    except PlaywrightError:
                        pass

    # ------------------------------------------------------------------------------------------------------------ L1-17
    def case_l117(self):
        P, rec = self.problems["L1-17"], self.ev["cases"].setdefault("L1-17", {})
        import test_p0_09_assign_scope as p09
        i = self.ids
        d, day, start = self.dn("L1-17")
        d1 = self.w.d(1)
        name2 = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (i.subject2,))
        self.pace(WRITER, 120)
        rec["instanceFloor"] = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM ShiftInstances") or 0
        page, net, log = self.shifts(WRITER, "l117", start=start)
        with Section(P, "L1-17/qe-assign"):
            self.select_mode(page, "quickEntry")
            self.click_body(page, self.NIG, d)
            items = ui.qe_type(page, self.dana_name)
            mark = log.mark()
            with ui.wait_response(page, "handler=AssignEmployee", method="POST") as info:
                page.keyboard.press("Enter")
            rec["qeAssign"] = {"status": info.value.status, "items": [str(x)[:40] for x in (items or [])][:4]}
            check(P, info.value.status == 200, f"the Quick Entry assignment answered {info.value.status}")
            body = info.value.json()
            if isinstance(body, dict) and body.get("requiresOverride"):
                with ui.wait_response(page, "handler=AssignEmployee", method="POST") as info:
                    page.locator('.modal--feedback.is-open [data-action="ok"]').click()
                body = info.value.json()
            check(P, isinstance(body, dict) and body.get("success"), f"the Quick Entry assignment answer {body}")
            self.register_assignment(i.subject, i.st_night, d)
            chip_js = "([r, dd, u]) => { const c = document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + dd + '\"]'); return !!c && !!c.querySelector('.excel-calendar__assignment[data-user-id=\"' + u + '\"]'); }"
            seen = ui.observe(page, chip_js, arg=[self.NIG, d, str(i.subject)], ms=8000)
            rec["qeChipWithoutReload"] = seen
            if not seen:
                self.fresh(page)
            c = self.cell(page, self.NIG, d)
            check(P, c is not None and str(i.subject) in c["chips"], f"Dana's chip is not in the cell after the Quick Entry assignment (reload needed: {not seen}): {c}")
            check(P, seen, "the Quick Entry assignment needed a page reload before its chip showed")
        with Section(P, "L1-17/capacity-prompt"):
            self.select_mode(page, "quickEntry")
            inst = db.q("SELECT si.Id AS id, si.StaffingRequired AS need FROM ShiftInstances si WHERE si.ShiftTypeId = ? AND si.WorkDate = ?", (i.st_night, d))
            rec["nightInstance"] = inst
            if len(inst) == 1 and inst[0]["need"] != 1:        # the slot of this case is its own row: one seat, so that the second person meets the capacity prompt
                db.fixture_write("UPDATE ShiftInstances SET StaffingRequired = 1 WHERE Id = ?", (inst[0]["id"],), label=self.label)
            self.click_body(page, self.NIG, d)
            ui.qe_type(page, name2)
            first = None
            with ui.wait_response(page, "handler=AssignEmployee", method="POST") as info:
                page.keyboard.press("Enter")
            first = info.value.json()
            rec["secondAssignFirstAnswer"] = {k: (first or {}).get(k) for k in ("success", "error", "errorKey", "requiresOverride")} if isinstance(first, dict) else None
            try:
                page.wait_for_selector(".modal--feedback.is-open", state="visible", timeout=8000)
                prompt = page.evaluate("() => (document.querySelector('.modal--feedback.is-open') || {}).textContent.replace(/\\s+/g, ' ').trim().slice(0, 200)")
            except PlaywrightError:
                prompt = None
            rec["capacityPrompt"] = prompt
            check(P, prompt is not None, f"assigning a second person to a full slot showed no capacity prompt (first answer {rec['secondAssignFirstAnswer']})")
            if prompt is not None:
                with ui.wait_response(page, "handler=UpdateShiftStaffing", method="POST", timeout=15000) as info:
                    page.locator('.modal--feedback.is-open [data-action="ok"]').click()
                check(P, info.value.status == 200, f"confirming the capacity prompt answered {info.value.status}")
                self.idle(page)
                self.register_assignment(i.subject2, i.st_night, d)
                page.wait_for_function("() => !document.querySelector('.modal--feedback.is-open')", timeout=10000)
                self.fresh(page)
                c = self.cell(page, self.NIG, d)
                check(P, c is not None and {str(i.subject), str(i.subject2)} <= set(c["chips"]), f"both chips are expected in the cell after the prompt: {c}")
            self.close_all(page)
        with Section(P, "L1-17/override-modal"):
            self.select_mode(page, "regular")
            # BusyService answers a time-off clash with a WARNING (BusyService.cs, category TimeOff), i.e. the app asks for an override: an approved day off of Dana (a labelled
            # row of this case, removed again below) on the day of the assignment
            to_day = self.w.d(DAY["L1-17"] + 3)
            company = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (i.subject,))
            now = datetime.datetime.utcnow().strftime("%Y-%m-%d %H:%M:%S.%f") + "0"
            _, to_id = db.fixture_write(
                "INSERT INTO TimeOffRequests (CompanyId, CreatedAt, EndDate, Private, Reason, StartDate, Status, Type, UserId, Label) VALUES (?, ?, ?, 0, ?, ?, 1, 0, ?, ?)",
                (company, now, to_day, f"{self.label} L117 day off", to_day, i.subject, self.label), label=self.label)
            try:
                res = p09.sheet_assign(page, self.AFT, to_day, i.subject, self.dana_name, P, "L1-17 override")
                self.register_assignment(i.subject, i.st_afternoon, to_day)
            finally:
                db.fixture_write("DELETE FROM TimeOffRequests WHERE Id = ?", (to_id,), label=self.label)
            rec["overrideAssign"] = {"status": res["status"], "override": res.get("override"), "json": res["json"], "timeOffDay": to_day}
            check(P, res["status"] == 200, f"the assignment behind the override modal answered {res['status']} {res['json']}")
            check(P, res.get("override") is not None, "the assignment on an approved day off did not ask for an override: the modal scenario was not reached")
            self.idle(page)
            floor_ = rec.get("instanceFloor", 0)
            for r_ in db.q("SELECT Id FROM ShiftInstances WHERE Id > ?", (floor_,)):
                if r_["Id"] not in self.fx.instances:
                    self.fx.instances.append(r_["Id"])
        with Section(P, "L1-17/tabs-lists-filter-after-refresh"):
            before = page.evaluate("() => ({ tabs: document.querySelectorAll('.cal-tab').length, filter: !!document.querySelector('.cal-toolbar button[onclick*=\"openFilterModal\"]'), lists: !!document.querySelector('[onclick*=\"DistributionLists\"]') })")
            self.pace(PEER, 10)
            self.fx.assign(self.actor(PEER), "l117-peer", i.st_afternoon, self.w.day(DAY["L1-17"] + 2), i.employee)
            # the peer's change refreshes the grid in place (calendar-inline-edit.js: one swap of .excel-calendar)
            refreshed = ui.observe(page, "([r, dd, u]) => { const c = document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + dd + '\"]'); return !!c && !!c.querySelector('.excel-calendar__assignment[data-user-id=\"' + u + '\"]'); }",
                                   arg=[self.AFT, self.w.d(DAY["L1-17"] + 2), str(i.employee)], ms=10000)
            rec["peerRefreshSeen"] = refreshed
            after = page.evaluate("() => ({ tabs: document.querySelectorAll('.cal-tab').length, filter: !!document.querySelector('.cal-toolbar button[onclick*=\"openFilterModal\"]'), lists: !!document.querySelector('[onclick*=\"DistributionLists\"]') })")
            rec["strip"] = {"before": before, "after": after}
            check(P, refreshed, "the peer's assignment did not reach this page")
            check(P, before == after and before["tabs"] >= 3, f"tabs / filter / lists changed with the refresh: {before} -> {after}")
            tabs = page.locator(".cal-tab")
            check(P, tabs.count() >= 3, f"the tab strip shows {tabs.count()} tabs")
            page.evaluate("() => window.openFilterModal && window.openFilterModal()")
            check(P, ui.observe(page, "() => { const m = document.getElementById('filterModal'); return !!m && getComputedStyle(m).display !== 'none'; }", ms=4000), "the filter modal does not open after the in-place refresh")
            page.evaluate("() => window.closeFilterModal && window.closeFilterModal()")
            with page.expect_navigation(wait_until="domcontentloaded", timeout=20000):
                tabs.nth(1).click()
            check(P, "Tab=" in page.url, f"clicking a tab after the refresh did not navigate: {ui.path_of(page.url)}")

    # ------------------------------------------------------------------------------------------------------------ clean-up
    def end_case(self, case):
        """After every case: close what it left open, drop its pages (a fresh login per case: no state crosses a case) and remove the rows it wrote, so the next case
        starts on clean anchors (the leftovers of each case are recorded)."""
        for k in list(self.pages):
            try:
                self.close_all(self.pages[k][1])
            except Exception:  # noqa: BLE001 - a closed page: nothing to close
                pass
            try:
                self.drop_page(*k)
            except Exception as ex:  # noqa: BLE001 - recorded
                self.problems[case].append(f"{case}: dropping a page failed: {err_text(ex)}")
        try:
            self.ev.setdefault("cleanupPerCase", {})[case] = self.remove_gap_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded
            self.problems[case].append(f"{case}: the per-case clean-up failed: {err_text(ex)}")
        self.fx = K.Fixtures(self.ids, self.w, self.label)

    def remove_gap_fixtures(self):
        """``B1Base``'s clean-up (every row above the starting floors, assignments, draft staging rows, mode preferences) + what the cases of this file restore themselves."""
        self.restore_fixtures()
        left = self.remove_b1_fixtures()
        return left


CASE_FN = {c: "case_" + c.lower().replace("-", "") for c in CASES if c != "setup"}


# ------------------------------------------------------------------------------------------------------------------------ run
GAP_TABLES = list(dict.fromkeys(list(B1_TABLES) + ["Grants"]))


def run(ctx):
    r = Gap(ctx)
    ev = r.ev
    ev.update(identity(__file__))
    here = os.path.dirname(os.path.abspath(__file__))
    with open(os.path.join(here, "b1_kit.py"), "rb") as f:
        ev["b1KitSha256"] = hashlib.sha256(f.read()).hexdigest()
    all_cases = [c for c in CASES if c != "setup"]
    by_lower = {c.lower(): c for c in all_cases}
    wanted = [by_lower.get(c.strip().lower(), c.strip()) for c in (ctx.args.get("cases") or ",".join(all_cases)).split(",") if c.strip()]
    bad = [c for c in wanted if c not in all_cases]
    if bad:
        raise common.ConfigError(f"--arg cases={ctx.args.get('cases')}: unknown case(s) {bad}; known: {all_cases}")
    missing = [c for c in wanted if not hasattr(r, CASE_FN[c])]
    partial = set(wanted) != set(all_cases)
    ev["casesRequested"], ev["partialRun"], ev["notImplemented"] = wanted, partial, missing
    r.initial_switch = r.switch_row()
    ev["initialSwitch"] = r.initial_switch
    ev["otherLaneBefore"] = K.other_lane()
    before = after = leftovers = None
    timing = {}
    try:
        with Section(r.problems["setup"], "setup"):
            if r.switch_row() is not True:
                r.set_switch(True)
            r.switch_on = True
            before = db.table_digests(GAP_TABLES)
            ev["auditBefore"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
        for c in wanted:
            if c in missing:
                continue
            t0 = time.monotonic()
            with Section(r.problems[c], f"{c}/case"):
                getattr(r, CASE_FN[c])()
            timing[c] = round(time.monotonic() - t0, 1)
            r.end_case(c)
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
            leftovers = r.remove_gap_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err_text(ex)}
        try:
            r.restore_languages()
        except Exception as ex:  # noqa: BLE001 - recorded
            r.problems["setup"].append(f"the language restore failed: {err_text(ex)}")
        after = db.table_digests(GAP_TABLES)
        ev["finalSwitch"] = r.switch_row()
        ev["auditAfter"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
        ev["otherLaneAfter"] = K.other_lane()
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    if "Grants" in diff:
        # the second-tenant fixture of L1-12 (made through the admin UI, left in the lane DB by design) and its manager's first login add the manager's template grants: not a leftover of a case
        mgr = db.scalar("SELECT Id FROM Users WHERE lower(Email) = lower(?)", (common.SECOND_TENANT_EMAIL,))
        if mgr:
            own = {x["Id"] for x in db.q("SELECT Id FROM Grants WHERE UserId = ?", (mgr,))}
            diff["Grants"]["added"] = [g for g in diff["Grants"]["added"] if g not in own]
            ev["secondTenantManagerGrantsIgnored"] = len(own)
            if not (diff["Grants"]["added"] or diff["Grants"]["removed"] or diff["Grants"]["changed"]):
                del diff["Grants"]
    ev["digestDiff"] = diff
    cases = {}
    for case in CASES:
        probs = r.problems[case]
        ran = case == "setup" or (case in wanted and case not in missing)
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
    if missing:
        problems.append(f"NOT IMPLEMENTED YET: {missing}")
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
