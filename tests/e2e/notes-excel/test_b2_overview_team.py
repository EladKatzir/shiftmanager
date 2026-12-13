"""B2 - combined phase-B browser round for Overview and Team: OV-01, OV-02, TM-01, LEG-02 in ONE run.  Feature switch ``FF_CALENDAR_ANNOTATIONS``.

Order: switch OFF first (legacy C notes can only be CREATED with it off: seeded through the app's own SaveNote; the OV-02 baseline: GetOverviewData then a
reload), then switch ON for everything else.  The peer of the OV-02 cases is a real second session (``kabar_tzafona``) that edits a seeded legacy note by id
(``SaveLegacyNote``) = a real ``NoteChanged`` realtime event on group ``overview-{desk}`` (see ``b2_kit.py``).

Cases (``--arg cases=OV01a,TM01a`` runs a subset: a development run, not a verdict):

* OV-01   ``OV01a`` desk writer double-click -> Free Text editor -> save, visible after reload, no legacy modal; ``OV01b`` header text through the band's pencil;
          ``OV01c`` chip details on Overview carry no note row (Shifts control does); ``OV01d`` a legacy C cannot be created with the switch on.
* LEG-02  ``LEG02a`` the C note opens details (Created by, Last updated, Edit); ``LEG02b`` Edit opens the Overview editor and saves BY ID (SaveLegacyNote);
          ``LEG02c`` a Team viewer gets read-only details (``surface=team``, no Edit, no write).
* TM-01   ``TM01a`` Team shows the desk's Overview text read-only with the "From Overview" label, cannot edit; ``TM01b`` a hidden person (SEC-1) shows nothing and
          answers like an unknown id (chip details, Notes page); ``TM01c`` a desk the viewer cannot open shows nothing; ``TM01d`` Notes Back returns to the same
          desk / week (M-3); ``TM01e`` a Team page with no grid does not reload on tab focus (M-1).
* OV-02   ``OV02a`` a peer save while the Free Text editor holds text; ``OV02b`` a non-empty Quick Entry input; ``OV02c`` an empty Quick Entry input swapped away
          (focus, Enter reopens); ``OV02d`` keyboard (arrows, Enter per mode, Shift+Enter / Space / + sheet, time-off save, a note-only writer); ``OV02e`` fetch failure;
          ``OV02f`` next7 ArrowRight at the last day (M1); ``OV02g`` date-relative toolbar after a swap (M2, observed); ``OV02h`` second tab on another desk (M3, observed);
          ``OV02i`` a held Enter (M6); ``OV02off`` switch OFF baseline.
* Should  ``S1`` he-IL / RTL arrows; ``S2`` print view; ``S3`` 412 px touch.

Fixtures: legacy C notes (SaveNote), Free Text rows (UI + endpoint), one assignment with a note, one time-off request, stored mode preferences; the clean-up removes
them by id floor (children first) and the digest of the touched tables must equal its start value.  Messages hold ASCII only (the console is not UTF-8).

Run: ``run_e2e.py --lane N --only "test_b2*"`` (opt-in; needs the switch row to be flippable through the Owner page).
"""
import hashlib
import json
import os
import re
import time

import common
import db
import scn
import ui
from b2_kit import (ANY_OPEN_JS, B2_CASES, CELL_JS, DOC_JS, EDITOR_JS, FOCUS_CELL_JS, GRID_FACTS_JS, GUARD_DEFERRED_JS, HEADER_JS, NONE_OPEN_JS, OREN, PEER, PHONE,
                    POP_JS, POP_LOADED_JS, QE_JS, RELOADED_JS, SERVED_JS, SWITCHED, TABLES_B2, TEAM_X, TOOLBAR_JS, NOTE_ONLY, B2Base, PageFetchRoute, err_text, kit_sha)
from probe_kit import check, has_hebrew
from ui04_kit import LOADED_JS, PANEL_JS, Section, identity

TAGS = ("ov-01", "ov-02", "tm-01", "leg-02", "overview", "team", "annotations")
DEFAULT = False

A = ascii


class Run(B2Base):
    # ------------------------------------------------------------------------------------------------------------ small helpers
    def row(self, uid):
        return f"user-{uid}"

    def open_editor_dbl(self, page, row, date):
        ui.click_cell_body(page, row, date, dbl=True)
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)

    def dbl_cell(self, page, row, date):
        """A double-click on the cell: a free body point when there is one, else the centre (a band / text may cover the body)."""
        try:
            ui.click_cell_body(page, row, date, dbl=True)
        except RuntimeError:
            ui.dblclick_cell_center(page, row, date)

    def nothing_opens(self, page, ms=1500):
        return not ui.observe(page, ANY_OPEN_JS, ms=ms)

    def untouched(self, page, net, mark, origin, P, what, grids=0, nav="navigate"):
        """No reload, no new document, no grid fetch: the page lived through the event untouched."""
        reloaded = ui.observe(page, RELOADED_JS, arg=origin, ms=2000)
        since = net.since(mark)
        check(P, not reloaded and ui.doc_origin(page) == origin, f"{what}: the page loaded a new document")
        check(P, since["navs"] == 0 and since["doc"] == 0, f"{what}: navigations {since['navs']}, document requests {since['doc']}")
        check(P, since["grid"] == grids, f"{what}: {since['grid']} in-place grid fetch(es) while an input held text, expected {grids}")
        if not reloaded:
            got = page.evaluate(DOC_JS)["nav"]
            check(P, got == nav, f"{what}: navigation type is {got!r}, expected {nav!r}")
        return since

    def popover(self, page, timeout=10000):
        page.wait_for_selector(".assignment-details", timeout=timeout)
        ui.wait_fn(page, POP_LOADED_JS, timeout=timeout)
        return page.evaluate(POP_JS)

    def close_popover(self, page):
        if page.evaluate("() => !!document.querySelector('.assignment-details')"):
            page.keyboard.press("Escape")
            ui.observe(page, "() => !document.querySelector('.assignment-details')", ms=2500)
        if page.evaluate("() => !!document.querySelector('.assignment-details')"):
            page.evaluate("() => { const b = document.querySelector('.assignment-details__close'); if (b) b.click(); }")

    def click_legacy_note(self, page, row, date):
        ui.reveal_row(page, row)
        loc = page.locator(ui.cell_selector(row, date) + " .excel-calendar__note").first
        loc.scroll_into_view_if_needed()
        loc.click()

    def ft_rows(self, text):
        return db.q("SELECT Id, ScopeKey, AnchorKind, Date, TargetId, SubjectUserId, Text FROM CalendarFreeTexts WHERE Id > ? AND Text = ?",
                    (self.fl["CalendarFreeTexts"], text))

    # ------------------------------------------------------------------------------------------------------------ setup (switch OFF)
    def seed_all(self):
        i = self.ids
        self.hidden_uid = db.user_id("assigner_oren")
        self.text_uid = db.user_id("emp_tz_text")
        self.seed_legacy("A", i.subject, self.w.d(1), "LEG-A")
        self.seed_legacy("B", i.subject2, self.w.d(2), "PEER-B")
        self.seed_legacy("H", self.hidden_uid, self.w.d(3), "HIDDEN")
        self.seed_legacy("E", self.text_uid, self.w.d(4), "OFF-E")
        self.ev["seed"] = {k: {x: v[x] for x in ("id", "uid", "date")} for k, v in self.seed.items()}

    def case_ov02off(self):
        P = self.problems["OV02off"]
        rec = self.ev["cases"].setdefault("OV02off", {})
        with Section(P, "OV02off/switch-off-baseline"):
            page, net = self.open_overview(OREN, "off")
            served = page.evaluate(SERVED_JS)
            rec["served"] = served
            check(P, not any("calendar-keyboard-nav" in s for s in served["scripts"]), f"OV02off: calendar-keyboard-nav.js is on the page with the switch OFF: {served['scripts']}")
            check(P, served["navAttrs"] == 0, f"OV02off: the period links carry data-cal-nav with the switch OFF ({served['navAttrs']})")
            check(P, served["modes"] in (None, ""), f"OV02off: html data-calendar-modes is {served['modes']!r} with the switch OFF")
            reqs = []
            page.on("request", lambda r: reqs.append(r.url) if "GetOverviewData" in r.url else None)
            self.watch(page)
            origin = ui.doc_origin(page)
            s = self.seed["E"]
            new_text = self.tag("OFF-E2")
            peer = self.actor(PEER)
            res = ui.api_post(peer, "/Calendar/Overview?handler=SaveNote", {"userId": s["uid"], "date": s["date"], "note": new_text})
            check(P, res["status"] == 200, f"OV02off: the peer's SaveNote answered {res['status']}")
            s["text"] = new_text
            check(P, self.wait_event(page, origin), "OV02off: the peer's event never reached the page")
            ui.wait_new_document(page, origin, timeout=15000)
            nav = page.evaluate(DOC_JS)
            rec["nav"] = nav
            rec["getOverviewData"] = len(reqs)
            check(P, nav["nav"] == "reload", f"OV02off: with the switch OFF the event ended with navigation type {nav['nav']!r}, expected the legacy reload")
            check(P, len(reqs) >= 1, "OV02off: with the switch OFF GetOverviewData was not requested before the reload")
            check(P, self.wait_cell(page, self.row(s["uid"]), s["date"], "legacy", new_text), "OV02off: the reloaded page does not show the peer's text")
            check(P, page.evaluate("() => !!document.querySelector('#noteModal')"), "OV02off: the legacy note modal is missing with the switch OFF")
            self.drop(OREN, "off")

    # ------------------------------------------------------------------------------------------------------------ OV-01
    def case_ov01a(self):
        P = self.problems["OV01a"]
        rec = self.ev["cases"].setdefault("OV01a", {})
        i = self.ids
        row, day = self.row(i.employee), self.w.d(5)
        self.ft_main = self.tag("FT-main")
        with Section(P, "OV01a/dblclick-free-text"):
            page, net = self.open_overview(OREN, "s1")
            check(P, self.cell(page, row, day)["writable"] == "true", "OV01a: the writer's row is not data-anchor-writable")
            self.open_editor_dbl(page, row, day)
            st = self.state(page)
            check(P, st["editor"] is not None and not st["noteModal"] and not st["sheets"], f"OV01a: the double-click did not open the Free Text editor alone: {A(st)[:200]}")
            rec["where"] = page.evaluate(EDITOR_JS)["where"]
            page.locator(".cal-ft-editor__input").fill(self.ft_main)
            with ui.wait_response(page, "Annotations/FreeText", method="POST") as ri:
                page.keyboard.press("Control+Enter")
            check(P, ri.value.status == 200, f"OV01a: the Free Text save answered {ri.value.status}")
            check(P, self.close_all(page), "OV01a: the editor did not close after Ctrl+Enter")
            check(P, self.wait_cell(page, row, day, "ft", self.ft_main), f"OV01a: the saved text is not in the cell: {A(self.cell(page, row, day))[:200]}")
            ui.shot(page, "ov01a-saved")
            origin = ui.doc_origin(page)
            ui.goto(page, self.overview_url())
            ui.wait_realtime(page)
            got = self.cell(page, row, day)
            check(P, got is not None and got["ft"] == self.ft_main, f"OV01a: after a reload the text is {A(got and got['ft'])}")
            rows = self.ft_rows(self.ft_main)
            rec["db"] = [dict(r) for r in rows]
            check(P, len(rows) == 1 and rows[0]["ScopeKey"] == f"overview:{i.desk}" and rows[0]["SubjectUserId"] == i.employee and str(rows[0]["Date"])[:10] == day,
                  f"OV01a: the stored Free Text is not one row of overview:{i.desk} for the person and day: {A(rec['db'])[:240]}")
            check(P, not page.evaluate("() => !!document.querySelector('#noteModal.is-open')"), "OV01a: the legacy note modal is open")

    def case_ov01b(self):
        P = self.problems["OV01b"]
        rec = self.ev["cases"].setdefault("OV01b", {})
        day = self.w.d(6)
        self.hdr_text = self.tag("HDR-main")
        with Section(P, "OV01b/header-text"):
            page, net = self.open_overview(OREN, "s1")
            th = f'th.excel-calendar__header-day[data-date="{day}"]'
            page.locator(th).scroll_into_view_if_needed()
            page.hover(th)
            h0 = page.evaluate(HEADER_JS, day)
            rec["before"] = h0
            check(P, h0 is not None and h0["pencil"], f"OV01b: the header band of {day} has no edit pencil for the writer: {A(h0)}")
            page.locator(th + " .cal-annot__edit").first.click()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            page.locator(".cal-ft-editor__input").fill(self.hdr_text)
            with ui.wait_response(page, "Annotations/FreeText", method="POST") as ri:
                page.keyboard.press("Control+Enter")
            check(P, ri.value.status == 200, f"OV01b: the header save answered {ri.value.status}")
            self.close_all(page)
            ui.observe(page, "(a) => { const t = document.querySelector('th.excel-calendar__header-day[data-date=\"' + a[0] + '\"] .cal-annot__text'); return !!t && t.textContent === a[1]; }",
                       arg=[day, self.hdr_text], ms=8000)
            got = page.evaluate(HEADER_JS, day)
            check(P, got is not None and got["ft"] == self.hdr_text, f"OV01b: the header text is {A(got)}")
            ui.goto(page, self.overview_url())
            got = page.evaluate(HEADER_JS, day)
            check(P, got is not None and got["ft"] == self.hdr_text, f"OV01b: after a reload the header text is {A(got)}")
            rows = self.ft_rows(self.hdr_text)
            rec["db"] = [dict(r) for r in rows]
            check(P, len(rows) == 1 and rows[0]["AnchorKind"] is not None and rows[0]["SubjectUserId"] in (None, 0) and rows[0]["ScopeKey"] == f"overview:{self.ids.desk}",
                  f"OV01b: the stored header text is not one desk-level row of overview:{self.ids.desk}: {A(rec['db'])[:240]}")

    def case_ov01c(self):
        P = self.problems["OV01c"]
        rec = self.ev["cases"].setdefault("OV01c", {})
        i = self.ids
        day = self.w.d(6)
        row = self.row(i.employee)
        note = self.tag("chip-note")
        with Section(P, "OV01c/chip-details"):
            act = self.actor(OREN, "act")
            res = scn.post_override(act, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": i.st_morning, "date": day, "userId": i.employee})
            rows = db.q("SELECT a.Id AS id FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId WHERE a.Id > ? AND a.UserId = ? AND si.ShiftTypeId = ? AND substr(si.WorkDate, 1, 10) = ?",
                        (self.fl["ShiftAssignments"], i.employee, i.st_morning, day))
            if res["status"] != 200 or len(rows) != 1:
                raise AssertionError(f"OV01c: AssignEmployee answered {res}, rows {rows}")
            db.fixture_write("UPDATE ShiftAssignments SET Note = ? WHERE Id = ?", (note, rows[0]["id"]), label=self.label)
            page, net = self.open_overview(OREN, "s1")
            sel = ui.cell_selector(row, day) + " .excel-calendar__assignment"
            ui.reveal_row(page, row)
            page.locator(sel).first.scroll_into_view_if_needed()
            page.locator(sel).first.click()
            pop = self.popover(page)
            rec["overview"] = pop
            check(P, pop["title"] and not pop["noteLabel"] and note not in pop["text"],
                  f"OV01c: the chip details on Overview show a note row / the note text: label={pop['noteLabel']}, text={A(pop['text'])[:200]}")
            self.close_popover(page)
            # control: the same assignment on the Shifts By Shift calendar keeps its note row (the probe can see a note)
            ctl = self.page(OREN, "ctl")
            ui.goto(ctl, self.shifts_url(mode="shift"))
            crow = f"shift-{i.st_morning}"
            ui.reveal_row(ctl, crow)
            csel = ui.cell_selector(crow, day) + " .excel-calendar__assignment"
            ctl.locator(csel).first.scroll_into_view_if_needed()
            ctl.locator(csel).first.click()
            cpop = self.popover(ctl)
            rec["shiftsControl"] = cpop
            check(P, note in cpop["text"] or cpop["noteLabel"], f"OV01c control: the Shifts chip details do not show the note row either - the probe cannot tell: {A(cpop['text'])[:200]}")
            self.close_popover(ctl)
            self.drop(OREN, "ctl")

    def case_ov01d(self):
        P = self.problems["OV01d"]
        rec = self.ev["cases"].setdefault("OV01d", {})
        i = self.ids
        day = self.w.d(9)
        with Section(P, "OV01d/legacy-create-refused"):
            act = self.actor(OREN, "act")
            text = self.tag("NEW-C")
            with self.allow(act, 400):
                res = ui.api_post(act, "/Calendar/Overview?handler=SaveNote", {"userId": i.employee, "date": day, "note": text})
            rec["answer"] = {"status": res["status"], "body": res["body"][:200]}
            check(P, res["status"] == 400 and (res["json"] or {}).get("error") == "LEGACY_WRITE_DISABLED" and (res["json"] or {}).get("success") is False,
                  f"OV01d: SaveNote of a NEW legacy C with the switch ON answered {res['status']} {A(res['body'][:160])}, expected 400 LEGACY_WRITE_DISABLED")
            check(P, db.count("CalendarTextEntries", "EntryType = 1 AND UserId = ? AND Date = ?", (i.employee, day)) == 0, "OV01d: a legacy C note was stored although the answer was a refusal")
            page, net = self.open_overview(OREN, "s1")
            ui.click_cell_body(page, self.row(i.employee), day, dbl=True)
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            check(P, not page.evaluate("() => !!document.querySelector('#noteModal.is-open')"), "OV01d: the legacy note modal opened on an empty cell with the switch ON")
            self.close_all(page)

    # ------------------------------------------------------------------------------------------------------------ LEG-02
    def case_leg02a(self):
        P = self.problems["LEG02a"]
        rec = self.ev["cases"].setdefault("LEG02a", {})
        s = self.seed["A"]
        with Section(P, "LEG02a/details"):
            page, net = self.open_overview(OREN, "s1")
            cell = self.cell(page, self.row(s["uid"]), s["date"])
            check(P, cell is not None and cell["legacy"] == s["text"] and cell["legacyId"] == str(s["id"]), f"LEG02a: the stored C note is not drawn with its id: {A(cell)[:200]}")
            self.click_legacy_note(page, self.row(s["uid"]), s["date"])
            pop = self.popover(page)
            rec["popover"] = pop
            ui.shot(page, "leg02a-details")
            check(P, s["text"] in pop["noteText"], f"LEG02a: the details do not show the note text: {A(pop['noteText'])}")
            check(P, any(a.startswith(self.en["LastUpdated"]) for a in pop["authors"]), f"LEG02a: no 'Last updated' line: {A(pop['authors'])}")
            creator = [a for a in pop["authors"] if a.startswith(self.en["CreatedBy"])]
            check(P, bool(creator) and len(creator[0]) > len(self.en["CreatedBy"]) + 3, f"LEG02a: no 'Created by' line with a name: {A(pop['authors'])}")
            check(P, "Edit" in " ".join(pop["buttons"]) or any("dit" in b for b in pop["buttons"]), f"LEG02a: the writer's details offer no Edit button: {A(pop['buttons'])}")
            self.close_popover(page)

    def case_leg02b(self):
        P = self.problems["LEG02b"]
        rec = self.ev["cases"].setdefault("LEG02b", {})
        s = self.seed["A"]
        row, new_text = self.row(s["uid"]), self.tag("LEG-A-edited")
        with Section(P, "LEG02b/edit-by-id"):
            page, net = self.open_overview(OREN, "s1")
            created_by = db.scalar("SELECT CreatedByUserId FROM CalendarTextEntries WHERE Id = ?", (s["id"],))
            self.click_legacy_note(page, row, s["date"])
            self.popover(page)
            page.locator(".assignment-details button").filter(has_text="Edit").first.click()
            page.wait_for_selector("#noteModal.is-open", timeout=8000)
            check(P, page.input_value("#noteText") == s["text"], f"LEG02b: the editor does not hold the stored text: {A(page.input_value('#noteText'))}")
            page.fill("#noteText", new_text)
            origin = ui.doc_origin(page)
            with page.expect_request(lambda r: "SaveLegacyNote" in r.url) as rq:
                page.locator("#noteModal .btn-primary").first.click()
            body = json.loads(rq.value.post_data or "{}")
            rec["request"] = {"url": rq.value.url.replace(ui.base(), ""), "body_keys": sorted(body)}
            check(P, body.get("id") == s["id"] and body.get("note") == new_text, f"LEG02b: the save did not go by id: {A(body)[:200]}")
            check(P, "SaveNote" not in rq.value.url.replace("SaveLegacyNote", ""), "LEG02b: the save went to the SaveNote handler")
            ui.wait_new_document(page, origin, timeout=15000)
            check(P, self.wait_cell(page, row, s["date"], "legacy", new_text), "LEG02b: the reloaded page does not show the edited text")
            stored = db.q("SELECT Id, Text, CreatedByUserId, UpdatedAt FROM CalendarTextEntries WHERE EntryType = 1 AND UserId = ? AND Date = ?", (s["uid"], s["date"]))
            check(P, len(stored) == 1 and stored[0]["Id"] == s["id"] and stored[0]["Text"] == new_text and stored[0]["CreatedByUserId"] == created_by and stored[0]["UpdatedAt"],
                  f"LEG02b: the stored row is not the same note, edited, creator unchanged, UpdatedAt set: {A([dict(r) for r in stored])[:240]}")
            s["text"] = new_text
            self.click_legacy_note(page, row, s["date"])
            pop = self.popover(page)
            rec["after"] = pop
            check(P, any(a.startswith(self.en["LastUpdated"]) for a in pop["authors"]) and any("not recorded" in a for a in pop["authors"]),
                  f"LEG02b: the details after the edit lack 'Last updated' / 'not recorded': {A(pop['authors'])}")
            self.close_popover(page)

    def case_leg02c(self):
        P = self.problems["LEG02c"]
        rec = self.ev["cases"].setdefault("LEG02c", {})
        s = self.seed["A"]
        with Section(P, "LEG02c/team-readonly-details"):
            page, net, _ = self.open_team(TEAM_X, "t1")
            check(P, page.evaluate(GRID_FACTS_JS)["surface"] == "team", "LEG02c: the Team grid does not say data-calendar-surface=team")
            ui.reveal_row(page, self.row(s["uid"]))
            with page.expect_request(lambda r: "Annotations/LegacyNote" in r.url) as rq:
                self.click_legacy_note(page, self.row(s["uid"]), s["date"])
            pop = self.popover(page)
            rec["request"] = rq.value.url.replace(ui.base(), "")
            rec["popover"] = pop
            check(P, "surface=team" in rq.value.url, f"LEG02c: the details request has no surface=team: {rec['request']}")
            check(P, s["text"] in pop["noteText"], f"LEG02c: the Team details do not show the note: {A(pop['noteText'])}")
            check(P, not any("dit" in b for b in pop["buttons"]) and not page.evaluate("() => !!document.getElementById('noteModal')"),
                  f"LEG02c: the Team details offer Edit / the page has the note editor: buttons {A(pop['buttons'])}")
            self.close_popover(page)
            # no write either: the legacy edit by id is refused for a Team-only viewer and stores nothing
            act = self.actor(TEAM_X)
            before = db.scalar("SELECT Text FROM CalendarTextEntries WHERE Id = ?", (s["id"],))
            with self.allow(act, 403, 404):
                res = ui.api_post(act, "/Calendar/Overview?handler=SaveLegacyNote", {"id": s["id"], "note": self.tag("TEAM-WRITE")})
            rec["writeAnswer"] = res["status"]
            check(P, res["status"] in (403, 404) and db.scalar("SELECT Text FROM CalendarTextEntries WHERE Id = ?", (s["id"],)) == before,
                  f"LEG02c: SaveLegacyNote as a Team-only viewer answered {res['status']} / changed the note")

    def case_leg02d(self):
        P = self.problems["LEG02d"]
        rec = self.ev["cases"].setdefault("LEG02d", {})
        i = self.ids
        s = self.seed["A"]
        row = self.row(s["uid"])
        with Section(P, "LEG02d/clipboard-chip-on-shifts-by-person"):
            page = self.page(OREN, "ctl")
            ui.goto(page, self.shifts_url(mode="user"))
            ui.reveal_row(page, row)
            chip = page.locator(ui.cell_selector(row, s["date"]) + ' [data-legacy-note="C"]').first
            check(P, chip.count() == 1, "LEG02d: the stored C note is not drawn as a clickable chip on the Shifts By Person row")
            chip.scroll_into_view_if_needed()
            chip.click()
            pop = self.popover(page)
            rec["byPerson"] = pop
            check(P, s["text"] in pop["noteText"] and any(a.startswith(self.en["LastUpdated"]) for a in pop["authors"]) and any(a.startswith(self.en["CreatedBy"]) for a in pop["authors"]),
                  f"LEG02d: the details of the Shifts chip lack the text / Last updated / Created by: {A(pop['authors'])}")
            check(P, not any("dit" in b for b in pop["buttons"]), f"LEG02d: the Shifts page (no note editor) offers Edit: {A(pop['buttons'])}")
            self.close_popover(page)
        with Section(P, "LEG02d/clipboard-badge-on-shifts-by-shift"):
            act = self.actor(OREN, "act")
            res = scn.post_override(act, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": i.st_morning, "date": s["date"], "userId": s["uid"]})
            check(P, res["status"] == 200, f"LEG02d fixture: AssignEmployee answered {res}")
            ui.goto(page, self.shifts_url(mode="shift"))
            srow = f"shift-{i.st_morning}"
            ui.reveal_row(page, srow)
            badge = page.locator(ui.cell_selector(srow, s["date"]) + ' [data-legacy-note="C"]').first
            n = badge.count()
            rec["byShiftBadges"] = n
            check(P, n == 1, f"LEG02d: the By Shift cell of the assigned person has {n} clipboard badge(s) with data-legacy-note=C, expected 1")
            if n:
                badge.scroll_into_view_if_needed()
                badge.click()
                pop = self.popover(page)
                rec["byShift"] = pop
                check(P, s["text"] in pop["noteText"] and any(a.startswith(self.en["CreatedBy"]) for a in pop["authors"]), f"LEG02d: the By Shift badge details lack the note / Created by: {A(pop['authors'])}")
                self.close_popover(page)
            self.drop(OREN, "ctl")

    # ------------------------------------------------------------------------------------------------------------ TM-01
    def case_tm01a(self):
        P = self.problems["TM01a"]
        rec = self.ev["cases"].setdefault("TM01a", {})
        i = self.ids
        row, day = self.row(i.employee), self.w.d(5)
        with Section(P, "TM01a/cross-desk-viewer"):
            page, net, _ = self.open_team(TEAM_X, "t1")
            facts = page.evaluate(GRID_FACTS_JS)
            rec["facts"] = {k: v for k, v in facts.items() if k not in ("rows", "dates")} | {"rows": len(facts["rows"])}
            label_he = self.he["Annotation_Team_FromOverview"]
            check(P, facts["scope"] == f"overview:{i.desk}" and facts["surface"] == "team", f"TM01a: scope / surface are {facts['scope']} / {facts['surface']}")
            check(P, facts["label"] == label_he and has_hebrew(facts["label"]), f"TM01a: the 'From Overview' label is {A(facts['label'])}, expected {A(label_he)}")
            check(P, facts["rows"] and all(r["w"] == "false" for r in facts["rows"]), "TM01a: a Team row is writable")
            check(P, facts["pencils"] == 0, f"TM01a: {facts['pencils']} edit pencil(s) on the Team grid")
            cell = self.cell(page, row, day)
            check(P, cell is not None and cell["ft"] == self.ft_main, f"TM01a: the desk's Free Text is not shown on Team: {A(cell and cell['ft'])}")
            hdr = page.evaluate(HEADER_JS, self.w.d(6))
            check(P, hdr is not None and hdr["ft"] == self.hdr_text and not hdr["pencil"], f"TM01a: the header text on Team is {A(hdr)}")
            ui.shot(page, "tm01a-team")
            # it cannot be edited: a double-click and Enter on a cell open nothing
            self.dbl_cell(page, row, day)
            check(P, not ui.observe(page, "() => !!document.querySelector('.cal-ft-editor')", ms=1500), "TM01a: a double-click on a Team cell opened an editor")
            page.focus(ui.cell_selector(row, day))
            page.keyboard.press("Enter")
            st = ui.observe(page, "() => !!document.querySelector('.cal-ft-editor')", ms=1500)
            check(P, not st, "TM01a: Enter on a Team cell opened the Free Text editor")
            self.close_all(page)
            # the write is refused server-side too
            n0 = db.count("CalendarFreeTexts", "Id > ?", (self.fl["CalendarFreeTexts"],))
            status, _j = self.free_text(TEAM_X, f"overview:{i.desk}", "person", day, i.employee, self.tag("TEAM-WRITE"), deliberate=(403, 404))
            rec["freeTextAnswer"] = status
            check(P, status in (403, 404) and db.count("CalendarFreeTexts", "Id > ?", (self.fl["CalendarFreeTexts"],)) == n0,
                  f"TM01a: POST FreeText as a Team-only viewer answered {status} / stored a row")
        with Section(P, "TM01a/same-desk-viewer"):
            page, net, _ = self.open_team(PEER, "t2", culture=None)
            facts = page.evaluate(GRID_FACTS_JS)
            check(P, facts["surface"] == "team" and all(r["w"] == "false" for r in facts["rows"]) and facts["pencils"] == 0 and facts["label"],
                  f"TM01a: the Team page of the viewer's OWN desk is not read-only: surface {facts['surface']}, pencils {facts['pencils']}, label {A(facts['label'])}")
            self.dbl_cell(page, row, day)
            check(P, not ui.observe(page, "() => !!document.querySelector('.cal-ft-editor')", ms=1500), "TM01a: a double-click on the own desk's Team cell opened an editor")

    def case_tm01b(self):
        P = self.problems["TM01b"]
        rec = self.ev["cases"].setdefault("TM01b", {})
        i = self.ids
        h, a = self.seed["H"], self.seed["A"]
        scope = f"overview:{i.desk}"
        det = "/Api/Calendar/Annotations/LegacyNote?type=C&scope=" + scope + "&surface=team&id="
        with Section(P, "TM01b/overview-shows-the-person"):
            page, net = self.open_overview(OREN, "s1")
            c = self.cell(page, self.row(h["uid"]), h["date"])
            check(P, c is not None and c["legacy"] == h["text"], f"TM01b control: the hidden person's note is not on the desk's own Overview: {A(c)}")
        with Section(P, "TM01b/team-hides-the-person"):
            page, net, _ = self.open_team(TEAM_X, "t1")
            facts = page.evaluate(GRID_FACTS_JS)
            check(P, self.row(h["uid"]) not in [r["id"] for r in facts["rows"]], "TM01b: the person the Team page does not list has a row on Team")
            html = page.content()
            check(P, h["text"] not in html and "HIDDEN" not in html.replace(self.label, ""), "TM01b: the hidden person's note text is in the Team page")
            listed = self.get(TEAM_X, det + str(a["id"]))
            hidden = self.get(TEAM_X, det + str(h["id"]), deliberate=(404,))
            unknown = self.get(TEAM_X, det + "99999999", deliberate=(404,))
            rec["details"] = {"listed": listed["status"], "hidden": hidden["status"], "unknown": unknown["status"], "hiddenBody": hidden["text"][:80], "unknownBody": unknown["text"][:80]}
            check(P, listed["status"] == 200, f"TM01b: the listed person's chip details answered {listed['status']}")
            rec["details"].update({"hiddenLen": len(hidden["text"]), "unknownLen": len(unknown["text"])})
            check(P, hidden["status"] == unknown["status"] and hidden["status"] in (404, 403) and hidden["ct"] == unknown["ct"] and len(hidden["text"]) == len(unknown["text"]) and h["text"] not in hidden["text"],
                  f"TM01b: chip details of a hidden person answer {hidden['status']} len {len(hidden['text'])}, an unknown id {unknown['status']} len {len(unknown['text'])} (bodies differ or carry the text)")
            notes = lambda t, d: "/Calendar/Notes?scope=" + scope + f"&kind=person&date={d}&target={t}&surface=team"
            n_listed = self.get(TEAM_X, notes(i.subject, a["date"]))
            n_hidden = self.get(TEAM_X, notes(h["uid"], h["date"]), deliberate=(404,))
            n_unknown = self.get(TEAM_X, notes(99999999, h["date"]), deliberate=(404,))
            rec["notesPage"] = {"listed": n_listed["status"], "hidden": n_hidden["status"], "unknown": n_unknown["status"]}
            check(P, n_listed["status"] == 200, f"TM01b: the Notes page of a listed person answered {n_listed['status']}")
            check(P, n_hidden["status"] == n_unknown["status"] and h["text"] not in n_hidden["text"],
                  f"TM01b: the Notes page of a hidden target answers {n_hidden['status']}, an unknown target {n_unknown['status']}")
            panels = {}
            for tag_, tgt, dt in (("hidden", h["uid"], h["date"]), ("unknown", 99999999, h["date"]), ("listed", i.subject, a["date"])):
                with self.allow(page, 404):
                    ui.goto(page, notes(tgt, dt), expect_ok=False)
                    try:
                        ui.wait_fn(page, LOADED_JS, timeout=10000)
                    except Exception:  # noqa: BLE001 - the panel may never load for a refused cell: recorded below
                        pass
                    p_ = page.evaluate(PANEL_JS)
                panels[tag_] = {"state": p_.get("state"), "empty": p_.get("empty"), "notes": len(p_.get("notes") or []), "freeText": p_.get("freeText"), "title": p_.get("title"), "banners": p_.get("banners")}
            rec["panels"] = panels
            same = lambda x: {k: v for k, v in x.items() if k != "title"}
            check(P, same(panels["hidden"]) == same(panels["unknown"]) and not panels["hidden"]["notes"] and not panels["hidden"]["freeText"],
                  f"TM01b: the Notes page panel of a hidden target differs from that of an unknown target: {A(panels['hidden'])} vs {A(panels['unknown'])}")
            cell = self.get(TEAM_X, "/Api/Calendar/Annotations/Cell?" + self.anchor_q(scope, "person", h["date"], h["uid"]), deliberate=(404,))
            cell_u = self.get(TEAM_X, "/Api/Calendar/Annotations/Cell?" + self.anchor_q(scope, "person", h["date"], 99999999), deliberate=(404,))
            rec["cell"] = {"hidden": cell["status"], "unknown": cell_u["status"]}
            check(P, cell["status"] == cell_u["status"], f"TM01b: GET Cell of a hidden person answers {cell['status']}, an unknown id {cell_u['status']}")
            self.ev["limits"].append("TM01b: the Project bound (RD / M-2: a desk of another Project reachable only through a Project-scoped ViewShifts grant) is NOT proven in the browser - the snapshot has no such persona")

    def case_tm01c(self):
        P = self.problems["TM01c"]
        rec = self.ev["cases"].setdefault("TM01c", {})
        i = self.ids
        d2_text = self.tag("DESK2-HDR")
        with Section(P, "TM01c/foreign-desk-shows-nothing"):
            status, _j = self.free_text(TEAM_X, f"overview:{i.desk2}", "header", self.w.d(2), 0, d2_text)
            rec["desk2Seed"] = status
            check(P, status == 200, f"TM01c fixture: the desk-2 director could not write a header text on his own Overview ({status})")
            page = self.page(NOTE_ONLY, "t3")
            with self.allow(page, 403, 404):
                resp = ui.goto(page, self.team_url(desk=i.desk2, jt=2), expect_ok=False)
            html = page.content()
            rec["foreign"] = {"status": resp.status if resp else None, "hasText": d2_text in html, "hasGrid": "excel-calendar__table" in html}
            check(P, resp is not None and resp.status in (403, 404) and d2_text not in html and "excel-calendar__table" not in html,
                  f"TM01c: a desk the viewer cannot open on Team answered {resp and resp.status} and shows text={d2_text in html}, grid={'excel-calendar__table' in html}")
            ui.goto(page, self.team_url())
            check(P, d2_text not in page.content(), "TM01c: the other desk's header text is on the viewer's own Team page")
            page2 = self.page(TEAM_X, "t1")
            with self.allow(page2, 403, 404):
                resp2 = ui.goto(page2, self.team_url(desk=6, jt=1), expect_ok=False)
            rec["desk6"] = resp2.status if resp2 else None
            check(P, resp2 is not None and resp2.status in (403, 404), f"TM01c: a desk outside the picker (6) answered {resp2 and resp2.status} for the director of desk 2")
            ui.goto(page2, self.team_url(desk=i.desk2, jt=2))
            own = page2.evaluate(HEADER_JS, self.w.d(2))
            check(P, own is not None and own["ft"] == d2_text, f"TM01c control: the director of desk 2 does not see his own desk's header text on his Team page: {A(own)}")

    def case_tm01d(self):
        P = self.problems["TM01d"]
        rec = self.ev["cases"].setdefault("TM01d", {})
        i = self.ids
        d9 = self.w.d(9)
        with Section(P, "TM01d/notes-back"):
            page, net, _ = self.open_team(TEAM_X, "t1", start=self.w.d(7), view="2weeks")
            url = (f"/Calendar/Notes?scope=overview:{i.desk}&kind=person&date={d9}&target={i.subject}&surface=team&teamJobType={i.jt}&teamView=2weeks&teamStart={self.w.d(7)}")
            ui.goto(page, url)
            href = page.evaluate("() => { const a = document.getElementById('calNotesBack'); return a ? a.getAttribute('href') : null; }")
            rec["href"] = href
            want = [f"SelectedCompanyId={i.desk}", f"SelectedJobTypeId={i.jt}", "ViewMode=2weeks", f"Start={self.w.d(7)}"]
            check(P, href is not None and all(w in href for w in want), f"TM01d: the Notes Back link is {href!r}, expected it to carry {want}")
            page.locator("#calNotesBack").click()
            page.wait_for_url("**/Calendar/Team**", timeout=15000)
            facts = page.evaluate(GRID_FACTS_JS)
            rec["landed"] = {"url": ui.path_of(page.url), "scope": facts and facts["scope"], "first": facts and facts["dates"][:1], "n": facts and len(facts["dates"])}
            check(P, facts is not None and facts["scope"] == f"overview:{i.desk}" and facts["dates"] and facts["dates"][0] == self.w.d(7) and len(facts["dates"]) == 14,
                  f"TM01d: Back did not return to the same desk / week: {A(rec['landed'])}")
            check(P, f"SelectedCompanyId={i.desk}" in page.url, f"TM01d: the landed URL lost the desk: {page.url}")

    def case_tm01e(self):
        P = self.problems["TM01e"]
        rec = self.ev["cases"].setdefault("TM01e", {})
        i = self.ids
        fire = """async () => { const set = v => Object.defineProperty(document, 'visibilityState', { value: v, configurable: true });
          set('hidden'); document.dispatchEvent(new Event('visibilitychange')); set('visible'); document.dispatchEvent(new Event('visibilitychange'));
          window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true })); return true; }"""
        with Section(P, "TM01e/control-with-grid"):
            page, net, _ = self.open_team(TEAM_X, "t4")
            page.evaluate("() => { window.__m1 = 1; }")
            origin, mark = ui.doc_origin(page), net.mark()
            page.evaluate(fire)
            ok = ui.observe(page, "() => true", ms=200)
            ui.observe(page, "() => " + ui.GRID_REFRESH_IDLE_EXPR, ms=6000)
            since = net.since(mark)
            rec["control"] = since
            check(P, since["grid"] >= 1 and since["navs"] == 0 and ui.doc_origin(page) == origin and page.evaluate("() => window.__m1") == 1,
                  f"TM01e control: a tab-focus event on a Team page WITH a grid did not refresh it in place: {since}")
        with Section(P, "TM01e/zero-row-grid"):
            page, net, _ = self.open_team(TEAM_X, "t5", desk=16, jt=0)
            facts = page.evaluate(GRID_FACTS_JS)
            rec["zeroRow"] = {"grid": facts is not None, "rows": facts and len(facts["rows"])}
            check(P, facts is not None and not facts["rows"], f"TM01e: desk 16 was expected to draw a zero-row Team grid: {A(rec['zeroRow'])}")
            page.evaluate("() => { window.__m1 = 1; }")
            origin, mark = ui.doc_origin(page), net.mark()
            page.evaluate(fire)
            moved = ui.observe(page, RELOADED_JS, arg=origin, ms=3000)
            since = net.since(mark)
            rec["zeroRowSince"] = since
            check(P, not moved and ui.doc_origin(page) == origin and since["navs"] == 0 and since["doc"] == 0 and page.evaluate("() => window.__m1") == 1,
                  f"TM01e: a zero-row Team grid reloaded on tab focus: {since}")
        with Section(P, "TM01e/no-grid-no-reload"):
            # M-1 needs a Team page that draws NO grid at all (a desk without a molecule / job type); the only such desk of the snapshot (30) is refused for every persona
            found = None
            for desk, jt in ((30, 0),):
                page = self.page(TEAM_X, "t6")
                with self.allow(page, 403, 404):
                    resp = ui.goto(page, self.team_url(desk=desk, jt=jt), expect_ok=False)
                if resp is not None and resp.status == 200 and not page.evaluate("() => !!document.querySelector('.excel-calendar')"):
                    found = (desk, jt)
                    break
            rec["found"] = found
            if found is None:
                self.ev["limits"].append("TM01e: M-1 (a Team page with NO grid must not reload on tab focus) is NOT observed: with the switch on every reachable desk draws a (zero-row) grid, and the only desk without a molecule (30) answers 403 for every persona")
                rec["notObserved"] = True
            else:
                net = self.attach_net(page)
                page.evaluate("() => { window.__m1 = 1; }")
                origin, mark = ui.doc_origin(page), net.mark()
                page.evaluate(fire)
                moved = ui.observe(page, RELOADED_JS, arg=origin, ms=3000)
                since = net.since(mark)
                rec["noGrid"] = since
                check(P, not moved and ui.doc_origin(page) == origin and since["navs"] == 0 and since["doc"] == 0 and page.evaluate("() => window.__m1") == 1,
                      f"TM01e: a Team page without a grid reloaded on tab focus: {since}")

    # ------------------------------------------------------------------------------------------------------------ OV-02
    def s1(self, key="s1", **kw):
        page, net = self.open_overview(OREN, key, **kw)
        self.close_all(page)
        self.watch(page)
        return page, net

    def case_ov02a(self):
        P = self.problems["OV02a"]
        rec = self.ev["cases"].setdefault("OV02a", {})
        i = self.ids
        b = self.seed["B"]
        brow = self.row(b["uid"])
        row, day = self.row(i.employee), self.w.d(7)
        with Section(P, "OV02a/editor-survives-peer-save"):
            page, net = self.s1()
            self.open_editor_dbl(page, row, day)
            page.locator(".cal-ft-editor__input").press_sequentially("abc def")
            page.keyboard.press("Home")
            page.keyboard.press("ArrowRight")
            page.keyboard.press("ArrowRight")
            before = page.evaluate(EDITOR_JS)
            old = self.cell(page, brow, b["date"])["legacy"]
            origin, mark = ui.doc_origin(page), net.mark()
            new_text = self.peer_edit("B", "peer-a")
            check(P, self.wait_event(page, origin), "OV02a: the peer's event never reached the page")
            check(P, page.evaluate(GUARD_DEFERRED_JS), "OV02a: CalendarEditGuard holds no deferred refresh (the dirty editor did not defer it)")
            since = self.untouched(page, net, mark, origin, P, "OV02a")
            after = page.evaluate(EDITOR_JS)
            rec["editor"] = {"before": before, "after": after, "since": since}
            check(P, after == before, f"OV02a: the editor changed across the event: {before} -> {after}")
            check(P, self.cell(page, brow, b["date"])["legacy"] == old, "OV02a: the peer's text was drawn while the editor held text")
            page.keyboard.press("Escape")
            check(P, self.close_all(page), "OV02a: the editor did not close on Escape")
            check(P, self.wait_cell(page, brow, b["date"], "legacy", new_text), "OV02a: the peer's update never appeared after the editor closed")
            since2 = net.since(mark)
            check(P, since2["grid"] == 1 and since2["navs"] == 0 and since2["doc"] == 0 and ui.doc_origin(page) == origin, f"OV02a: the replay was not ONE in-place fetch: {since2}")
            check(P, not self.ft_rows("abc def"), "OV02a: the discarded editor text was stored")

    def case_ov02b(self):
        P = self.problems["OV02b"]
        rec = self.ev["cases"].setdefault("OV02b", {})
        i = self.ids
        b = self.seed["B"]
        brow = self.row(b["uid"])
        with Section(P, "OV02b/non-empty-quick-entry-input"):
            page, net = self.s1()
            self.select_mode(page, "quickEntry")
            ui.click_cell_body(page, self.row(i.employee), self.w.d(8))
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            page.locator("input.quick-entry-input").press_sequentially("zz")
            before = page.evaluate(QE_JS)
            origin, mark = ui.doc_origin(page), net.mark()
            new_text = self.peer_edit("B", "peer-b")
            check(P, self.wait_event(page, origin), "OV02b: the peer's event never reached the page")
            check(P, page.evaluate(GUARD_DEFERRED_JS), "OV02b: CalendarEditGuard holds no deferred refresh (the non-empty input did not defer it)")
            since = self.untouched(page, net, mark, origin, P, "OV02b")
            after = page.evaluate(QE_JS)
            rec["input"] = {"before": before, "after": after, "since": since}
            check(P, after is not None and after["value"] == "zz" and after["inGrid"], f"OV02b: the Quick Entry input did not survive: {before} -> {after}")
            page.locator("input.quick-entry-input").press("Control+a")
            page.keyboard.press("Backspace")
            check(P, self.wait_cell(page, brow, b["date"], "legacy", new_text), "OV02b: the peer's update never appeared once the input was empty")
            since2 = net.since(mark)
            check(P, since2["grid"] == 1 and since2["navs"] == 0 and ui.doc_origin(page) == origin, f"OV02b: the replay was not one in-place fetch: {since2}")
            check(P, page.evaluate("() => window.quickEntryActive === true"), "OV02b: Quick Entry is no longer active after the replay")
            self.close_all(page)
            self.select_mode(page, "regular")

    def case_ov02c(self):
        P = self.problems["OV02c"]
        rec = self.ev["cases"].setdefault("OV02c", {})
        i = self.ids
        b = self.seed["B"]
        brow = self.row(b["uid"])
        row, day = self.row(i.employee), self.w.d(8)
        with Section(P, "OV02c/empty-quick-entry-input"):
            page, net = self.s1()
            self.select_mode(page, "quickEntry")
            ui.click_cell_body(page, row, day)
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            origin, mark = ui.doc_origin(page), net.mark()
            new_text = self.peer_edit("B", "peer-c")
            check(P, self.wait_event(page, origin), "OV02c: the peer's event never reached the page")
            check(P, self.wait_cell(page, brow, b["date"], "legacy", new_text), "OV02c: the empty-input page did not swap in place")
            since = net.since(mark)
            rec["since"] = since
            check(P, since["grid"] == 1 and since["navs"] == 0 and since["doc"] == 0 and ui.doc_origin(page) == origin, f"OV02c: not exactly one in-place swap, no reload: {since}")
            check(P, not page.evaluate(GUARD_DEFERRED_JS), "OV02c: an EMPTY Quick Entry input deferred the refresh")
            qe = page.evaluate(QE_JS)
            focus = page.evaluate(FOCUS_CELL_JS)
            rec["afterSwap"] = {"qe": qe, "focus": focus}
            check(P, qe is None or qe["inGrid"], f"OV02c: an orphan Quick Entry input is left outside the live grid: {qe}")
            check(P, page.evaluate("() => window.quickEntryActive === true") and page.evaluate("() => window.CalendarModes.effective()") == "quickEntry", "OV02c: Quick Entry is not active after the swap")
            check(P, not focus.get("body") and focus.get("row") == row and focus.get("date") == day,
                  f"OV02c: after the swap the keyboard focus is not on the cell the input was in: {A(focus)}")
            if qe is None:
                page.focus(ui.cell_selector(row, day))
            page.keyboard.press("Enter")
            check(P, ui.observe(page, "() => !!document.querySelector('input.quick-entry-input')", ms=4000) or qe is not None,
                  "OV02c: Enter on the cell after the swap does not reopen a Quick Entry input")
            self.close_all(page)
            self.select_mode(page, "regular")

    def case_ov02d(self):
        P = self.problems["OV02d"]
        rec = self.ev["cases"].setdefault("OV02d", {})
        i = self.ids
        row, day = self.row(i.employee), self.w.d(3)
        with Section(P, "OV02d/keyboard-writer-plus-time-off"):
            page, net = self.s1()
            ui.reveal_row(page, row)
            page.focus(ui.cell_selector(row, day))
            page.keyboard.press("ArrowRight")
            f1 = page.evaluate(FOCUS_CELL_JS)
            page.keyboard.press("ArrowLeft")
            f2 = page.evaluate(FOCUS_CELL_JS)
            page.keyboard.press("ArrowDown")
            f3 = page.evaluate(FOCUS_CELL_JS)
            page.keyboard.press("ArrowUp")
            f4 = page.evaluate(FOCUS_CELL_JS)
            rec["arrows"] = [f1, f2, f3, f4]
            check(P, f1["row"] == row and f1["date"] == self.w.d(4), f"OV02d: ArrowRight (LTR) did not move to the next day: {A(f1)}")
            check(P, f2["row"] == row and f2["date"] == day, f"OV02d: ArrowLeft did not move back: {A(f2)}")
            check(P, f3["row"] != row and f3["date"] == day, f"OV02d: ArrowDown did not move to another row on the same day: {A(f3)}")
            check(P, f4["row"] == row and f4["date"] == day, f"OV02d: ArrowUp did not move back: {A(f4)}")
            page.keyboard.press("Enter")
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            st = self.state(page)
            check(P, st["editor"] is not None and not st["sheets"], f"OV02d: Enter (Regular) on a writable day did not open the Free Text editor alone: {A(st)[:200]}")
            page.keyboard.press("Escape")
            check(P, self.close_all(page), "OV02d: the editor did not close")
            page.focus(ui.cell_selector(row, day))
            page.keyboard.press("Shift+Enter")
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
            st = self.state(page)
            check(P, st["editor"] is None, f"OV02d: Shift+Enter opened the editor next to the sheet: {A(st)[:200]}")
            self.close_all(page)
            page.focus(ui.cell_selector(row, day))
            page.keyboard.press(" ")
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
            check(P, self.state(page)["editor"] is None, "OV02d: Space opened the editor next to the sheet")
            self.close_all(page)
            sel = ui.cell_selector(row, day)
            page.hover(sel)
            page.locator(sel + " .excel-calendar__add-btn").click()
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
            check(P, self.state(page)["editor"] is None, "OV02d: the + button opened the editor next to the sheet")
            self.close_all(page)
            # the time-off save works from the sheet (Shift+Enter) - a person-day of the second subject
            trow, tday = self.row(i.subject2), self.w.d(10)
            ui.reveal_row(page, trow)
            page.focus(ui.cell_selector(trow, tday))
            page.keyboard.press("Shift+Enter")
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
            vac = page.locator(".bottom-sheet--open button", has_text="Vacation").first
            fits = "() => { const v = Array.from(document.querySelectorAll('.bottom-sheet--open button')).find(b => b.textContent.trim() === 'Vacation'); if (!v) return false; const r = v.getBoundingClientRect(); return r.top >= 0 && r.bottom <= innerHeight; }"
            if not ui.observe(page, fits, ms=6000):
                ui.shot(page, "ov02d-sheet-not-visible")
                rec["sheetDiag"] = page.evaluate("() => ({ viewport: [innerWidth, innerHeight], sy: scrollY, sheets: Array.from(document.querySelectorAll('.bottom-sheet')).map(s => ({ cls: s.className, hidden: s.hidden, rect: s.getBoundingClientRect().toJSON() })),"
                                                 " content: Array.from(document.querySelectorAll('.bottom-sheet--open .bottom-sheet__content')).map(c => ({ rect: c.getBoundingClientRect().toJSON(), tr: getComputedStyle(c).transform })) })")
                raise AssertionError(f"OV02d: the sheet's Vacation button never came into the viewport: {A(rec['sheetDiag'])[:400]}")
            with ui.wait_response(page, "QuickAddTimeOff", method="POST") as ri:
                vac.click()
            rec["timeOffStatus"] = ri.value.status
            check(P, ri.value.status == 200, f"OV02d: the time-off save from the sheet answered {ri.value.status}")
            check(P, db.count("TimeOffRequests", "Id > ? AND UserId = ?", (self.fl["TimeOffRequests"], i.subject2)) == 1, "OV02d: no time-off request was stored")
            self.idle(page)
            self.close_all(page)
        with Section(P, "OV02d/keyboard-note-only-writer"):
            page, net = self.open_overview(NOTE_ONLY, "n1")
            ui.reveal_row(page, row)
            check(P, page.evaluate("() => document.querySelectorAll('.excel-calendar__add-btn').length") == 0, "OV02d: the note-only writer has + buttons")
            page.focus(ui.cell_selector(row, self.w.d(11)))
            page.keyboard.press("Enter")
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            check(P, not self.state(page)["sheets"], "OV02d: Enter for the note-only writer opened a sheet next to the editor")
            page.keyboard.press("Escape")
            self.close_all(page)

    def case_ov02e(self):
        P = self.problems["OV02e"]
        rec = self.ev["cases"].setdefault("OV02e", {})
        i = self.ids
        b = self.seed["B"]
        brow = self.row(b["uid"])
        row, day = self.row(i.employee), self.w.d(7)
        with Section(P, "OV02e/clean-page-failed-fetch-reloads"):
            page, net = self.s1("s1e")
            route = PageFetchRoute(page)
            try:
                route.mode = "500"
                origin, mark = ui.doc_origin(page), net.mark()
                new_text = self.peer_edit("B", "peer-e1")
                with self.allow(page, 500):
                    check(P, self.wait_event(page, origin), "OV02e: the peer's event never reached the page")
                    ui.wait_new_document(page, origin, timeout=15000)
                route.mode = "pass"
                nav = page.evaluate(DOC_JS)
                since = net.since(mark)
                rec["clean"] = {"nav": nav, "since": since, "routeSeen": route.seen}
                check(P, route.seen >= 1 and since["grid"] >= 1, "OV02e: the in-place fetch was never attempted")
                check(P, nav["nav"] == "reload", f"OV02e: a failed fetch on a clean page ended with navigation type {nav['nav']!r}, expected the reload fallback")
                check(P, self.wait_cell(page, brow, b["date"], "legacy", new_text), "OV02e: the peer's text is not on the reloaded page")
            finally:
                route.close()
        with Section(P, "OV02e/dirty-during-fetch"):
            page, net = self.s1("s1f")
            route = PageFetchRoute(page)
            try:
                route.mode = "hold"
                origin, mark = ui.doc_origin(page), net.mark()
                new_text = self.peer_edit("B", "peer-e2")
                ui.observe(page, "() => _refreshInFlight", ms=10000)
                check(P, len(route.held) == 1, f"OV02e: {len(route.held)} fetch(es) held, expected 1")
                self.open_editor_dbl(page, row, day)          # the user starts typing while the refresh is in flight
                page.locator(".cal-ft-editor__input").press_sequentially("typing")
                before = page.evaluate(EDITOR_JS)
                route.mode = "pass"
                route.release("abort")                         # the fetch fails with text in the editor
                since = self.untouched(page, net, mark, origin, P, "OV02e/dirty", grids=1)
                check(P, page.evaluate(GUARD_DEFERRED_JS), "OV02e: the failed refresh was not deferred while the editor held text")
                after = page.evaluate(EDITOR_JS)
                check(P, after is not None and after["value"] == before["value"], f"OV02e: the editor lost its text: {before} -> {after}")
                page.keyboard.press("Escape")
                self.close_all(page)
                mark2 = net.mark()
                got = self.wait_cell(page, brow, b["date"], "legacy", new_text)
                since2 = net.since(mark2)
                rec["dirty"] = {"before": before, "after": after, "replay": since2, "first": since}
                check(P, got and since2["grid"] >= 1 and since2["navs"] == 0 and ui.doc_origin(page) == origin,
                      f"OV02e: after the editor closed the deferred refresh did not complete in place ({since2})")
            finally:
                route.close()

    def case_ov02f(self):
        P = self.problems["OV02f"]
        rec = self.ev["cases"].setdefault("OV02f", {})
        i = self.ids
        with Section(P, "OV02f/next7-edge-arrow"):
            page, net = self.open_overview(OREN, "nx", view="next7")
            facts = page.evaluate(GRID_FACTS_JS)
            row, last = self.row(i.employee), facts["dates"][-1]
            rec["dates"] = [facts["dates"][0], last]
            ui.reveal_row(page, row)
            page.focus(ui.cell_selector(row, last))
            origin = ui.doc_origin(page)
            page.keyboard.press("ArrowRight")
            moved = ui.observe(page, RELOADED_JS, arg=origin, ms=3000)
            focus = page.evaluate(FOCUS_CELL_JS)
            rec["afterArrow"] = {"reloaded": moved, "focus": focus}
            check(P, not moved and focus.get("date") == last and focus.get("row") == row,
                  f"OV02f (review M1): ArrowRight at the last day of 'next 7 days' reloaded the page ({moved}) / moved the focus: {A(focus)}")

    def case_ov02g(self):
        P = self.problems["OV02g"]
        rec = self.ev["cases"].setdefault("OV02g", {})
        b = self.seed["B"]
        with Section(P, "OV02g/date-relative-toolbar-observed"):
            page, net = self.s1("s1g")
            tb0 = page.evaluate(TOOLBAR_JS)
            g0 = page.evaluate(GRID_FACTS_JS)
            other = self.overview_url(start=self.w.d(7))
            def handler(route):
                req = route.request
                if req.method == "GET" and req.resource_type in ("fetch", "xhr") and req.url.split("#")[0] == page.url.split("#")[0]:
                    resp = route.fetch(url=ui.base() + other)             # the server's range rolled over: the fresh grid is another week
                    route.fulfill(response=resp)
                else:
                    route.continue_()
            matcher = lambda url: url.split("#")[0] == page.url.split("#")[0]
            page.route(matcher, handler)
            try:
                origin, mark = ui.doc_origin(page), net.mark()
                self.peer_edit("B", "peer-g")
                self.wait_event(page, origin)
                ui.observe(page, "(d) => { const h = document.querySelector('th.excel-calendar__header-day'); return !!h && h.getAttribute('data-date') !== d; }", arg=g0["dates"][0], ms=8000)
                tb1 = page.evaluate(TOOLBAR_JS)
                g1 = page.evaluate(GRID_FACTS_JS)
            finally:
                page.unroute(matcher, handler)
            rec["toolbar"] = {"before": tb0, "after": tb1, "firstDateBefore": g0["dates"][0], "firstDateAfter": g1["dates"][0] if g1 else None}
            stale = bool(g1) and g1["dates"][0] != g0["dates"][0] and tb1["picker"] == tb0["picker"]
            self.ev["observed"].append({"case": "OV02g", "review": "M2", "toolbarStaleAfterSwap": stale, "picker": tb1["picker"], "gridFirstDate": g1 and g1["dates"][0]})
            check(P, g1 is not None and ui.doc_origin(page) == origin or ui.observe(page, RELOADED_JS, arg=origin, ms=500), "OV02g: the page died after the swap of another range")
            self.ev["limits"].append(f"OV02g (review M2, accepted by the review): after an in-place swap whose fresh grid is another week the toolbar picker {'STAYS on the old date (stale chrome)' if stale else 'follows the grid'}")

    def case_ov02h(self):
        P = self.problems["OV02h"]
        rec = self.ev["cases"].setdefault("OV02h", {})
        b = self.seed["B"]
        i = self.ids
        with Section(P, "OV02h/second-tab-other-desk-observed"):
            try:
                page, net = self.open_overview(SWITCHED, "m3", regular=False)
            except Exception as ex:  # noqa: BLE001 - the switched member may not open this Overview: recorded, not a verdict
                self.ev["limits"].append(f"OV02h: {SWITCHED} cannot open the desk-1 Overview ({err_text(ex)}): M3 NOT observed")
                rec["notObserved"] = True
                return
            self.watch(page)
            g0 = page.evaluate(GRID_FACTS_JS)
            tb0 = page.evaluate(TOOLBAR_JS)
            options = page.evaluate("() => { const s = document.getElementById('companySwitcher') || document.querySelector('[data-company-switcher]'); return s ? s.outerHTML.slice(0, 200) : null; }")
            other = db.q("SELECT CompanyId FROM CompanyMemberships WHERE UserId = ? AND CompanyId <> ? AND IsDeleted = 0", (db.user_id(SWITCHED), i.desk))
            if not other:
                self.ev["limits"].append(f"OV02h: {SWITCHED} has no second desk membership: M3 NOT observed")
                rec["notObserved"] = True
                return
            desk_b = other[0]["CompanyId"]
            self.context_of(SWITCHED, "m3").add_cookies([{"name": "member_selected_company", "value": str(desk_b), "url": ui.base()}])      # what tab B's switcher stores (site-wide cookie)
            origin = ui.doc_origin(page)
            self.peer_edit("B", "peer-h")
            self.wait_event(page, origin)
            ui.observe(page, "(s) => { const g = document.querySelector('.excel-calendar'); return !!g && g.getAttribute('data-annotation-scope') !== s; }", arg=g0["scope"], ms=6000)
            moved = ui.observe(page, RELOADED_JS, arg=origin, ms=1000)
            g1, tb1 = page.evaluate(GRID_FACTS_JS), page.evaluate(TOOLBAR_JS)
            rec["observed"] = {"scopeBefore": g0["scope"], "scopeAfter": g1 and g1["scope"], "reloaded": moved, "toolbarScopeBefore": tb0["scope"], "deskB": desk_b}
            self.ev["observed"].append({"case": "OV02h", "review": "M3", **rec["observed"]})
            self.ev["limits"].append(f"OV02h (review M3, accepted): tab A (desk {i.desk}) after another tab switched to desk {desk_b}: scope before {g0['scope']}, after {g1 and g1['scope']}, reloaded={moved}")
            check(P, g1 is not None, "OV02h: the page has no grid after the swap")

    def case_ov02i(self):
        P = self.problems["OV02i"]
        rec = self.ev["cases"].setdefault("OV02i", {})
        i = self.ids
        row, day = self.row(i.employee), self.w.d(9)
        with Section(P, "OV02i/held-enter"):
            page, net = self.s1("s1i")
            ui.reveal_row(page, row)
            page.focus(ui.cell_selector(row, day))
            writes0 = len(net.writes())
            wheres = []
            page.keyboard.down("Enter")
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            wheres.append(page.evaluate(EDITOR_JS)["where"])
            for _ in range(7):
                page.keyboard.down("Enter")                  # auto-repeat (repeat=true) lands in the editor's textarea
                st = page.evaluate(EDITOR_JS)
                wheres.append(st["where"] if st else None)
            page.keyboard.up("Enter")
            editors = page.evaluate("() => document.querySelectorAll('.cal-ft-editor').length")
            distinct = []
            for w_ in wheres:
                if w_ not in distinct:
                    distinct.append(w_)
            rec["travel"] = {"anchors": len(distinct), "first": A(distinct[0])[:80] if distinct else None, "last": A(distinct[-1])[:80] if distinct else None, "editors": editors}
            self.ev["observed"].append({"case": "OV02i", "review": "M6", "distinctAnchorsVisited": len(distinct), "editorsOpenAtEnd": editors})
            self.ev["limits"].append(f"OV02i (review M6): a held Enter (8 key-downs) visited {len(distinct)} anchor(s) of the editor; {editors} editor element(s) open at the end")
            check(P, editors <= 1, f"OV02i: {editors} Free Text editors are open after a held Enter")
            self.close_all(page)
            check(P, len(net.writes()) == writes0 and not db.count("CalendarFreeTexts", "Id > ? AND Text = ''", (self.fl["CalendarFreeTexts"],)),
                  f"OV02i: a held Enter on empty editors wrote something ({net.writes()[writes0:]})")

    def case_ov02j(self):
        P = self.problems["OV02j"]
        rec = self.ev["cases"].setdefault("OV02j", {})
        b = self.seed["B"]
        with Section(P, "OV02j/zero-to-n-rows-observed"):
            # Just Mine for a Mil account (excluded from the desk's Standard roster) = a zero-row Overview
            page, net = self.open_overview(SWITCHED, "z", extra="&JustMine=true", regular=False)
            n = page.evaluate("() => document.querySelectorAll('tbody tr[data-row-id]').length")
            zero = "JustMine" if n == 0 else None
            rec["zeroFilter"] = zero
            if zero is None:
                self.ev["limits"].append("OV02j: JustMine for a Mil account does not give a zero-row Overview on this snapshot: M5 (0 -> N rows) NOT observed")
                rec["notObserved"] = True
                return
            self.watch(page)
            before = page.evaluate("() => ({ rows: document.querySelectorAll('tbody tr[data-row-id]').length, empty: /No users found/i.test(document.body.innerText), modal: !!document.getElementById('noteModal'), grid: !!document.querySelector('.excel-calendar') })")
            other = self.overview_url(extra="&JustMine=false")
            def handler(route):
                req = route.request
                if req.method == "GET" and req.resource_type in ("fetch", "xhr") and req.url.split("#")[0] == page.url.split("#")[0]:
                    route.fulfill(response=route.fetch(url=ui.base() + other))     # the desk now has rows (a person was activated)
                else:
                    route.continue_()
            matcher = lambda url: url.split("#")[0] == page.url.split("#")[0]
            page.route(matcher, handler)
            try:
                origin = ui.doc_origin(page)
                self.peer_edit("B", "peer-j")
                self.wait_event(page, origin)
                ui.observe(page, "() => document.querySelectorAll('tbody tr[data-row-id]').length > 0", ms=8000)
                after = page.evaluate("() => ({ rows: document.querySelectorAll('tbody tr[data-row-id]').length, empty: /No users found/i.test(document.body.innerText), modal: !!document.getElementById('noteModal'), grid: !!document.querySelector('.excel-calendar') })")
                dbl_ok = False
                if after["rows"]:
                    try:
                        self.open_editor_dbl(page, self.row(self.ids.employee), self.w.d(11))
                        dbl_ok = True
                        self.close_all(page)
                    except Exception:  # noqa: BLE001 - observed only
                        dbl_ok = False
            finally:
                page.unroute(matcher, handler)
            rec["observed"] = {"before": before, "after": after, "doubleClickWorksAfterSwap": dbl_ok}
            self.ev["observed"].append({"case": "OV02j", "review": "M5", "before": before, "after": after, "doubleClickWorksAfterSwap": dbl_ok})
            self.ev["limits"].append(f"OV02j (review M5, accepted): 0 -> N rows by an in-place swap: rows {before['rows']} -> {after['rows']}, 'No users found' block still shown: {after['empty']}, #noteModal on page: {after['modal']}, a double-click then opens the editor: {dbl_ok}")
            check(P, after["grid"], "OV02j: no grid after the swap")

    # ------------------------------------------------------------------------------------------------------------ Should
    def case_s1(self):
        P = self.problems["S1"]
        rec = self.ev["cases"].setdefault("S1", {})
        with Section(P, "S1/rtl-arrows"):
            page, net = self.open_overview(TEAM_X, "he", start=self.w.d(0))
            facts = page.evaluate(GRID_FACTS_JS)
            rec["dir"] = facts["dir"]
            check(P, facts["dir"] == "rtl", f"S1: the he-IL page is not RTL (dir={facts['dir']})")
            row = facts["rows"][0]["id"]
            day = self.w.d(3)
            ui.reveal_row(page, row)
            page.focus(ui.cell_selector(row, day))
            page.keyboard.press("ArrowLeft")
            f1 = page.evaluate(FOCUS_CELL_JS)
            page.keyboard.press("ArrowRight")
            f2 = page.evaluate(FOCUS_CELL_JS)
            page.keyboard.press("ArrowRight")
            f3 = page.evaluate(FOCUS_CELL_JS)
            rec["arrows"] = [f1, f2, f3]
            check(P, f1["date"] == self.w.d(4) and f2["date"] == day and f3["date"] == self.w.d(2),
                  f"S1: in RTL ArrowLeft should advance and ArrowRight go back: {A([f1.get('date'), f2.get('date'), f3.get('date')])}")

    def case_s2(self):
        P = self.problems["S2"]
        rec = self.ev["cases"].setdefault("S2", {})
        i = self.ids
        with Section(P, "S2/print-view"):
            page, net = self.open_overview(OREN, "pr")
            page.emulate_media(media="print")
            try:
                facts = page.evaluate("""([row, date]) => { const g = document.querySelector('.excel-calendar'); const r = g ? g.getBoundingClientRect() : null;
                  const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]'); const t = c && c.querySelector('.cal-annot__text');
                  const vis = e => !!e && getComputedStyle(e).display !== 'none' && getComputedStyle(e).visibility !== 'hidden' && e.getBoundingClientRect().width > 0;
                  return { grid: r ? { w: r.width, h: r.height } : null, text: t ? t.textContent : null, textVisible: vis(t),
                           pencils: Array.from(document.querySelectorAll('.cal-annot__edit')).filter(vis).length, plus: Array.from(document.querySelectorAll('.excel-calendar__add-btn')).filter(vis).length, plusOpacity: (document.querySelector('.excel-calendar__add-btn') ? getComputedStyle(document.querySelector('.excel-calendar__add-btn')).opacity : null),
                           editors: document.querySelectorAll('.cal-ft-editor').length, hscroll: document.documentElement.scrollWidth - document.documentElement.clientWidth }; }""",
                                     [self.row(i.employee), self.w.d(5)])
                rec["print"] = facts
                ui.shot(page, "s2-print")
            finally:
                page.emulate_media(media="screen")
            check(P, facts["grid"] and facts["grid"]["w"] > 100 and facts["grid"]["h"] > 100, f"S2: the grid is not laid out in print: {facts['grid']}")
            check(P, facts["text"] == self.ft_main and facts["textVisible"], f"S2: the Free Text of the cell is not visible in print: {A(facts)[:200]}")
            check(P, facts["editors"] == 0, "S2: a Free Text editor is on the printed page")
            self.ev["observed"].append({"case": "S2", "printPencilsVisible": facts["pencils"], "printPlusLaidOut": facts["plus"], "printPlusOpacity": facts["plusOpacity"], "hscroll": facts["hscroll"]})

    def case_s3(self):
        P = self.problems["S3"]
        rec = self.ev["cases"].setdefault("S3", {})
        i = self.ids
        row, day = self.row(i.employee), self.w.d(9)
        with Section(P, "S3/touch-412"):
            page, net = self.open_overview(OREN, "ph", regular=False, **PHONE)
            check(P, page.evaluate("() => document.documentElement.clientWidth") == 412 and page.viewport_size["width"] == 412, f"S3: the viewport is not the 412 px phone: {page.viewport_size}")
            ui.reveal_row(page, row)
            loc = page.locator(ui.cell_selector(row, day))
            loc.scroll_into_view_if_needed()
            box = loc.bounding_box()
            page.touchscreen.tap(box["x"] + box["width"] * 0.3, box["y"] + box["height"] * 0.7)
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
            st = self.state(page)
            rec["tap"] = {"sheets": st["sheets"], "editor": bool(st["editor"])}
            check(P, st["editor"] is None, "S3: a tap opened the Free Text editor next to the sheet")
            btn = page.locator(".bottom-sheet--open button", has_text="Edit free text").first
            check(P, btn.count() == 1, "S3: the sheet has no 'Edit free text' button")
            if btn.count():
                btn.tap()
                page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
                st2 = self.state(page)
                rec["editor"] = {"fullscreen": st2["editor"]["fullscreen"] if st2["editor"] else None}
                check(P, st2["editor"] is not None and st2["editor"]["fullscreen"], f"S3: the editor opened from the sheet is not full-screen: {A(st2['editor'])}")
                page.keyboard.press("Escape")
            self.close_all(page)
            hs = page.evaluate("() => document.documentElement.scrollWidth - document.documentElement.clientWidth")
            rec["hscroll"] = hs
            self.ev["observed"].append({"case": "S3", "pageHorizontalOverflowPx": hs})


# --------------------------------------------------------------------------------------------------------------------------------- driver
OFF_CASES = ("OV02off",)
ON_CASES = ("OV01a", "OV01b", "OV01c", "OV01d", "LEG02a", "LEG02b", "LEG02c", "LEG02d", "TM01a", "TM01b", "TM01c", "TM01d", "TM01e",
            "OV02a", "OV02b", "OV02c", "OV02d", "OV02e", "OV02f", "OV02g", "OV02h", "OV02i", "OV02j", "S1", "S2", "S3")
ALL = OFF_CASES + ON_CASES


def run_case(r, name):
    getattr(r, "case_" + name.lower())()


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity(__file__))
    ev["b2KitSha256"] = kit_sha()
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
            before = db.table_digests(TABLES_B2)
            ev["auditBefore"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
            # the JS is minified at build time: local function names are gone, property names and string literals stay
            served = {"calendar-modes.js:inWriteWindow": ui.served_literal("/js/calendar-modes.js", "inWriteWindow"),
                      "calendar-keyboard-nav.js:calKbdFocus": ui.served_literal("/js/calendar-keyboard-nav.js", "calKbdFocus"),
                      "calendar-overview-notes.js:CalendarOverviewNotes": ui.served_literal("/js/calendar-overview-notes.js", "CalendarOverviewNotes")}
            ev["servedLiterals"] = served
            check(r.problems["setup"], all(served.values()), f"setup: the served scripts lack the literals of this build (a stale publish?): {served}")
            # the legacy C notes can only be created with the switch OFF: seed first, in the OFF phase
            if r.switch_row() is not False:
                r.set_switch(False)
            r.switch_on = False
            r.seed_all()
        go(OFF_CASES, False)
        # the ON phase needs the earlier ON cases' fixtures (OV01a/b -> TM01a); a subset that skips them gets placeholders
        r.ft_main = r.tag("FT-main")
        r.hdr_text = r.tag("HDR-main")
        go(ON_CASES, True)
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
            leftovers = r.remove_b2_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err_text(ex)}
        try:
            r.restore_languages()
        except Exception as ex:  # noqa: BLE001 - recorded
            r.problems["setup"].append(f"the language restore failed: {err_text(ex)}")
        after = db.table_digests(TABLES_B2)
        ev["finalSwitch"] = r.switch_row()
        ev["auditAfter"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    cases = {}
    for case in B2_CASES:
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
    return {"build": sha7, "cases": summary, "cleanup": leftovers, "peers": len(r.ev["peers"])}
