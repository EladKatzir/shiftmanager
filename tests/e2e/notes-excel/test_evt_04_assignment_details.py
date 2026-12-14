"""EVT-04 phase B (D14, D43, AC 22, NT-24): the read-only assignment details of shift, chore and duty chips.

Switch ``FF_CALENDAR_ANNOTATIONS`` ON: the body of a chip that says what it is (``data-details-type`` + ``data-details-id``, written by the grid only with
the switch on) opens a read-only popover from ``GET /Api/Calendar/Annotations/AssignmentDetails`` with the chip's title, type, date, times, assignee,
trainee and the assignment-specific note AS TEXT.  Switch OFF: no ``data-details-*`` / ``data-annotation*`` attribute, no script, no popover, the
endpoint answers 404 (a malformed request included).  So this test must be RED on a build before EVT-04 (``run_isolated.ps1 -Build 5816d0f``: the
switch changes nothing there) and GREEN on the head; it runs on the ISOLATED instance and its database only.

The page plumbing, the popover reader, the closing mechanics and the write-regression flows (x, trainee, Quick Entry) are shared with EVT-02 in ``evt_details_kit``.
Focus is STRICT (EVT-04-FX; rulings R121 / R124): whichever way the popover closes, the keyboard focus is back on the chip that opened it (B3, B7, B10) - there is no switch
to run without that check.  One finding that is NOT a test failure is RECORDED in the evidence (``findings``): ``NAME-COLLAPSED`` (a By Person chip that carries an assignment
note squeezes the shift name to 0 px - CSS older than EVT-04).

Chips that are NOT covered here on purpose: the overlay (Id 0) context badges of Shifts By Person / Chores (EVT-02's identity; ``test_evt_02_context_badges``
covers them); Overview and Team chips (OV-01 / TM-01).  Known limits that are NOT tested as failures (deferred by the task, recorded in the evidence under
``limits``): a chip is not a keyboard tab stop, and on a touch device the bottom sheet captures cell taps before the popover can open.  A window that loses the focus
(alt-tab) with a chip focused is covered by the Node tests of the module (``tests/js``), not here: a headless page cannot lose its window focus.

People: Dana (``alhut1_tzafona``, desk 1 Tzafona, molecule 1 "Oren", Alhut) is the subject; ``moladmin_oren`` (molecule admin) edits and reads;
``emp_tz_alhut`` (Employee, same desk, no grants) is the read-only viewer; ``bv2.manager@test`` (Project 2, ``fixtures/make_second_tenant.py``) is the
outsider; ``kabar_hir`` (he-IL, RTL) reads the Hebrew view.

Fixtures (every row carries the run label ``QA-evt04-<run id>``; dates relative to the first clean week ``db.clean_window``, ``d+n`` = ``n`` days after its
Sunday; product rows through the app's own endpoints, the rest through ``db.fixture_write``):

  D   chore   Dana d+1  typed (QA chore type "Kitchen"), notes with a line break + Hebrew, 18:30-20:00 (QuickAddChore; the times by labelled UPDATE)
  F   shift   Dana d+2  MORNING (AssignEmployee); its assignment note ``F`` (labelled UPDATE; the By Person sub-label)
  E   duty    Dana d+3  Hakam, notes ``<b>``, ``<script>``, ``&`` and quotes (``POST /Api/Calendar/QuickAddOnDuty`` stores ``Notes``, up to 1000 characters)
  G   shift   Dana d+4  AFTERNOON (AssignEmployee), later the trainee ``+`` target
  R   shift   Dana d+0  MORNING (AssignEmployee; no rest conflict with F), the x target (ClearAssignment keeps the row, its ``UserId`` becomes NULL)
  D2  chore   Dana d+6  untyped, no notes (QuickAddChore): the "No note" state
  X   chore   Dana d+0  created and canceled again through DeleteChore: a canceled row (404)
  T   shift   Avi d+1   AFTERNOON (AssignEmployee, B10 only): the write whose realtime echo refreshes the open page in place

Cases (every case is its own section list: a failing or crashing section is RECORDED and the run continues, so a RED run lists everything that is wrong;
a harness safety refusal, ``common.ConfigError``, aborts the run):

  B1  Switch OFF = today.   Shifts By Shift and By Person, Chores, On-Call: no ``data-details`` / ``data-annotation`` text and no ``AssignmentDetails_``
                            localization key in the served HTML, no ``CalendarAssignmentDetails`` object, a click on a chip body opens nothing and sends no
                            details request, the endpoint answers 404 (valid and malformed).  Repeated after the switch has been ON and OFF again.
  B2  Switch ON, markup.    The instance serves the details script (literals of the served, minified file); the grid root of the four views carries ``data-annotation-scope`` / ``-calendar`` / ``-tab`` and ``data-annotations-enabled``; the
                            live chips (shift, chore, duty) carry ``data-details-type`` + ``data-details-id`` of THEIR row; the busy-elsewhere ghost carries none.
  B3  Popover, ON.          A click on the body of the F shift (By Shift and By Person), the D chore (Chores) and the E duty (On-Call) opens ONE read-only
                            popover: dialog role, title, type, date, times, assignee, the note as TEXT (the hostile note: no element, no script ran), no
                            input and no button but close; the request is ``type=&scope=&id=`` with the chip's id, the answer 200 JSON with ``Cache-Control:
                            no-store``, the exact contract fields equal to the database; "No note" for a chore without notes.  Escape, the close button, a
                            press outside (at a point that takes no focus) and a grid refresh close it, and after EACH the focus is on the chip that opened it
                            (after two frames and still a second later, temporary ``tabindex="-1"`` while focused and gone once the focus left, the chip's
                            markup otherwise unchanged, Enter / Space / arrows on the focused chip do nothing); a second chip replaces the first; nothing is written.
  B4  Endpoint, ON.         The (type, user, date) form of the overlay chips (shift on Chores, chore and duty on Shifts By Person) returns the cell's items;
                            a person who is not a row of the level, a wrong calendar kind and a wrong scope are 404.
  B4b NT-24.                The assignment-specific notes D / E / F are shown ONLY in the details and are not Cell Notes: ``Range`` and ``Cell`` count 0 notes (and no
                            Free Text) on their cells, no note marker sits in those cells, and the D and E text is in none of the four grids (F's shows as the By Person
                            sub-label of the live shift chip, as before EVT-04).
  B5  NT-72 probes.         Another molecule / another Project / a nonexistent scope, a canceled row, a nonexistent id and the wrong calendar kind answer the
                            SAME 404 (status, content type, body); malformed requests (type, selector, id, date, scope spelling) are 400 with the error code;
                            ``Cache-Control: no-store`` on 200; an anonymous caller gets no data.
  B6  Personas.             ``emp_tz_alhut`` opens the same details exactly when the calendar view itself is open to him; the Project 2 manager gets the same 404 as for a
                            nonexistent scope.
  B7  Hebrew / RTL.         ``kabar_hir`` (he-IL): the popover is a Hebrew dialog (resx strings), anchored to the chip's RIGHT edge, inside the viewport, the
                            Hebrew note reads in its own direction.
  B8  Regression.           The x removes a shift, the trainee ``+`` adds a trainee, the trainee x removes it, a row reorder by keyboard (Alt+Arrow) AND by a real pointer
                            drag of the row grip saves and puts back, Quick Entry still opens on an empty cell, a click on any of these opens no popover and
                            sends no details request; a ghost chip opens nothing.
  B9  Read-only.            Digests of ``Chores``, ``OnDuties``, ``ShiftAssignments`` and ``ShiftInstances`` are identical before the first and after the last READ
                            (B2..B7); no native dialog and no uncaught page error on any view.
  B10 Focus (writes).       Real presses against the focus rule of EVT-04-FX: chip B pressed while A is open, then Escape -> B (A keeps no tabindex, no focus ring
                            appeared on A); a press on a grid CELL keeps the cell (R124) and the arrow keys then move on from it; a press on a Quick Entry input
                            keeps the input and typing works; a REAL in-place refresh (another write's realtime echo) with the popover open puts the focus on the
                            NEW chip of the same cell; the served minified script is the one that runs and carries the focus API.

The switch is flipped through the Owner page (``set_switch.set_flag``); the initial state is put back at the end.  Every fixture row is removed again (the
app's own ClearAssignment / DeleteChore first, then labelled ``db.fixture_write`` deletes); the run fails when a row is left or a table count differs from
where it started.  Evidence (``test_evt_04_assignment_details_evidence.json``, ``..._views.json``, the screenshots): no password, token or key is on any page.

Opt-in (``DEFAULT = False``): ``run_e2e.py --only "evt_04*"``.
"""
import json
import os

import common
import db
import scn
import ui
from evt_details_kit import (CONTRACT_KEYS, CONTRACT_REQUIRED, ENDPOINT, HOSTILE_NOTE, SCRIPT, DetailsRun, anonymous_get, has_table, norm, now_text, resx)
from fixtures import make_second_tenant
from probe_kit import Section, check, has_hebrew

TAGS = ("evt-04", "nt-24", "ac-22", "details")
DEFAULT = False

ROWS_JS = "() => Array.from(document.querySelectorAll('.excel-calendar tbody tr[data-row-id]')).filter(r => r.style.display !== 'none').map(r => r.getAttribute('data-row-id'))"

GRID_TEXT_JS = "() => { const g = document.querySelector('.excel-calendar'); return g ? [g.textContent || '', g.outerHTML] : null; }"

# what a cell holds of the annotation layer: a note marker (Cell Notes count), a Free Text preview; and how many chips it holds (a vacuity guard)
CELL_MARKERS_JS = r"""([row, date]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]');
  if (!c) return { cell: false }; return { cell: true, chips: c.querySelectorAll('.excel-calendar__assignment').length, markers: c.querySelectorAll('.cal-notes-marker').length,
    texts: c.querySelectorAll('.cal-annot__text').length, inherited: c.querySelectorAll('.cal-annot--inherited').length }; }"""

# the focus-in log (a transient focus ring on a chip is a focusin with :focus-visible true)
FOCUS_LOG_JS = r"""() => { window.__qaFocusLog = []; if (window.__qaFocusLogOn) return; window.__qaFocusLogOn = true;
  document.addEventListener('focusin', (e) => { const t = e.target, cs = t.nodeType === 1 ? getComputedStyle(t) : null;
    window.__qaFocusLog.push({ t: t.tagName + '.' + (t.className || '').toString().slice(0, 40), id: t.getAttribute ? t.getAttribute('data-details-id') : null,
      focusVisible: t.matches ? t.matches(':focus-visible') : null, outline: cs ? cs.outlineStyle + ' ' + cs.outlineWidth : null }); }, true); }"""

# registered AFTER the popover opened, so it runs after the module's own listener of ``calendar:grid-refreshed``: what the focus is the moment the module has handled the refresh
REFRESH_SAMPLE_JS = r"""([sel, i]) => { const old = document.querySelectorAll(sel)[i] || null, cell = old ? old.closest('.excel-calendar__cell') : null;
  window.__qaOldChip = old; window.__qaRefreshSamples = [];
  const key = (el) => { const c = el && el.closest ? el.closest('.excel-calendar__cell') : null; return c ? c.getAttribute('data-row-id') + '|' + c.getAttribute('data-date') : null; };
  const wantKey = key(old), wantId = old ? old.getAttribute('data-details-id') : null, api = window.CalendarAssignmentDetails;
  document.addEventListener('calendar:grid-refreshed', () => { const a = document.activeElement;
    window.__qaRefreshSamples.push({ active: a ? a.tagName + '.' + (a.className || '').toString().slice(0, 40) : null, isOldElement: a === old, oldStillInPage: !!old && old.isConnected,
      onNewChipOfSameCell: !!a && a !== old && !!a.matches && a.matches('.excel-calendar__assignment[data-details-type]') && a.getAttribute('data-details-id') === wantId && key(a) === wantKey,
      tabindex: a && a.getAttribute ? a.getAttribute('tabindex') : null, lastReturn: api ? api.lastFocusReturn() : 'no-api', popover: !!document.querySelector('.assignment-details') }); }); }"""

CELL_FOCUS_JS = r"""([row, date]) => { const a = document.activeElement, c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]'), api = window.CalendarAssignmentDetails;
  return { isCell: !!c && a === c, inCell: !!c && !!a && c.contains(a), active: a ? a.tagName + '.' + (a.className || '').toString().slice(0, 50) : null, date: a && a.getAttribute ? a.getAttribute('data-date') : null,
           lastReturn: api ? api.lastFocusReturn() : 'no-api', popover: !!document.querySelector('.assignment-details') }; }"""


class Run(DetailsRun):
    def __init__(self, ctx):
        super().__init__(ctx, "evt04", "evt04")
        self.trainee = db.user_id("trainee_alhut")
        self.problems = {c: [] for c in ("B1", "B2", "B3", "B4", "B4b", "B5", "B6", "B7", "B8", "B9", "B10", "setup")}
        self.rows = {}                       # fixture key -> {"chore": id} | {"assignment": id, "instance": id} | {"duty": id}
        self.qa_type = None
        self.titles = {k: f"{self.label}-{k}" for k in ("D", "D2", "X")}
        self.notes = {"D": f"{self.label} D note line 1\nline 2 שלום", "F": f"{self.label} F assignment note 'q' \"dq\" שלום",
                      "E": f"{self.label} {HOSTILE_NOTE}"}
        self.row_order_floor = None
        self.note_floor = None            # (CalendarCellNotes, CalendarCellNoteRevisions) max Id before the B4b positive control wrote its Cell Note
        self.second = None
        self.tab, self.tab_type_row = None, None
        self.mode_floor = None

    # ---- fixtures -----------------------------------------------------------------------------------------------
    def product_flow(self):
        i = self.ids
        page = self.page("moladmin_oren")
        ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0")
        _, type_id = db.fixture_write(
            "INSERT INTO ChoreTypes (MoleculeId, Name, DisplayName, Color, IsActive, SortOrder, CreatedAt, CreatedByUserId, DefaultWeightMinutes) VALUES (?, ?, 'Kitchen', '#3B82F6', 1, 0, ?, ?, 480)",
            (i.mol, f"{self.label}-kitchen", now_text(), self.creator), label=self.label)
        self.qa_type = type_id

        def chore(key, day, notes, type_id=None):
            body = {"date": self.w.d(day), "assigneeId": self.dana, "title": self.titles[key], "moleculeId": i.mol}
            if notes:
                body["notes"] = notes
            if type_id:
                body["choreTypeId"] = type_id
            res = scn.post_override(page, "/Api/Calendar/QuickAddChore", body)
            row = db.q("SELECT Id FROM Chores WHERE Title = ?", (self.titles[key],))
            if res["status"] != 200 or len(row) != 1:
                raise AssertionError(f"QuickAddChore {key}: {res}, rows {row}")
            self.rows[key] = {"chore": row[0]["Id"]}

        chore("D", 1, self.notes["D"], self.qa_type)
        chore("D2", 6, None)
        chore("X", 0, None)
        res = ui.api_post(page, "/Api/Calendar/DeleteChore", {"id": self.rows["X"]["chore"]})
        if res["status"] != 200:
            raise AssertionError(f"DeleteChore X: {scn.brief(res)}")
        self.evidence["canceledChore"] = db.q("SELECT Id, CanceledAt IS NOT NULL AS canceled FROM Chores WHERE Id = ?", (self.rows["X"]["chore"],))

        def shift(key, st, day):
            res = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": self.w.d(day), "userId": self.dana})
            row = db.q("SELECT a.Id AS assignment, a.ShiftInstanceId AS instance FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId "
                       "WHERE a.UserId = ? AND si.ShiftTypeId = ? AND si.WorkDate = ?", (self.dana, st, self.w.d(day)))
            if res["status"] != 200 or len(row) != 1:
                raise AssertionError(f"AssignEmployee {key}: {res}, rows {row}")
            self.rows[key] = {"assignment": row[0]["assignment"], "instance": row[0]["instance"], "shiftType": st}

        shift("F", i.st_morning, 2)
        shift("G", i.st_afternoon, 4)
        shift("R", i.st_morning, 0)
        # E: the duty goes in through the product's own endpoint like the others (QuickAddOnDuty stores ``Notes``, limit 1000): AC 22 allows a raw write only for what
        # the product cannot create
        res = scn.post_override(page, "/Api/Calendar/QuickAddOnDuty", {"date": self.w.d(3), "assigneeId": self.dana, "onDutyType": 0, "notes": self.notes["E"]})
        row = db.q("SELECT Id, Notes FROM OnDuties WHERE UserId = ? AND Date = ? AND Type = 0 AND CanceledAt IS NULL", (self.dana, self.w.d(3)))
        if res["status"] != 200 or len(row) != 1:
            raise AssertionError(f"QuickAddOnDuty E: {res}, rows {row}")
        self.rows["E"] = {"duty": row[0]["Id"]}
        if "<script>" not in (row[0]["Notes"] or "") or "&amp;" not in (row[0]["Notes"] or ""):
            raise AssertionError(f"QuickAddOnDuty E: the product did not keep the hostile note as sent (stored {row[0]['Notes']!r}) - the markup-as-text checks would be vacuous")

    def insert_fixtures(self):
        c = self.rows["D"]["chore"]
        db.fixture_write("UPDATE Chores SET StartTime = '18:30:00', EndTime = '20:00:00' WHERE Id = ? AND Title = ?", (c, self.titles["D"]), label=self.label)
        a = self.rows["F"]["assignment"]
        db.fixture_write("UPDATE ShiftAssignments SET Note = ? WHERE Id = ?", (self.notes["F"], a), label=self.label)
        # a tab whose explicit shift-type set holds only the Afternoon shift: on THAT tab Dana's Morning shifts (F, R) are busy-elsewhere ghosts
        self.tab = db.scalar("SELECT Id FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ? AND IsActive = 1 ORDER BY SortOrder, Id LIMIT 1", (self.ids.mol, self.ids.jt))
        if self.tab is None or db.count("ShiftTabShiftTypes", "ShiftTabId = ?", (self.tab,)):
            raise common.ConfigError(f"the tab fixture needs a tab of molecule {self.ids.mol} job type {self.ids.jt} with no explicit shift types (tab {self.tab})")
        db.fixture_write(f"INSERT INTO ShiftTabShiftTypes (ShiftTabId, ShiftTypeId) VALUES (?, ?) /* {self.label} */", (self.tab, self.ids.st_afternoon), label=self.label)
        self.tab_type_row = (self.tab, self.ids.st_afternoon)
        self.evidence["fixtures"] = {k: dict(v) for k, v in self.rows.items()}
        self.evidence["choreType"] = self.qa_type

    def remove_fixtures(self):
        """The app's own endpoints first for what it created, then labelled deletes for everything (an instance takes its assignments with it)."""
        answers = []
        try:
            page = self.page("moladmin_oren")
            ui.goto_actor_page(page, "?Mode=user")
            for key, row in self.rows.items():
                if "assignment" in row and db.count("ShiftAssignments", "Id = ?", (row["assignment"],)):
                    answers.append({"clear": key, **scn.brief(ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": row["assignment"]}))})
                if "chore" in row and db.count("Chores", "Id = ? AND CanceledAt IS NULL", (row["chore"],)):
                    answers.append({"delete": key, **scn.brief(ui.api_post(page, "/Api/Calendar/DeleteChore", {"id": row["chore"]}))})
                if "duty" in row and db.count("OnDuties", "Id = ? AND CanceledAt IS NULL", (row["duty"],)):
                    answers.append({"deleteDuty": key, **scn.brief(ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": row["duty"]}))})
        except Exception as ex:  # noqa: BLE001 - recorded: the labelled deletes below still run
            answers.append({"appCleanupFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
        for row in self.rows.values():
            if "chore" in row:
                db.fixture_write("DELETE FROM Chores WHERE Id = ?", (row["chore"],), label=self.label)
            if "instance" in row:
                db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (row["instance"],), label=self.label)
            if "duty" in row:
                db.fixture_write("DELETE FROM OnDuties WHERE Id = ?", (row["duty"],), label=self.label)
        if self.tab_type_row is not None:
            db.fixture_write("DELETE FROM ShiftTabShiftTypes WHERE ShiftTabId = ? AND ShiftTypeId = ?", self.tab_type_row, label=self.label)
        if self.qa_type is not None:
            db.fixture_write("DELETE FROM ChoreTypes WHERE Id = ?", (self.qa_type,), label=self.label)
        if self.row_order_floor is not None:
            db.fixture_write("DELETE FROM UserCalendarRowOrders WHERE UserId = ? AND Id > ?", (self.creator, self.row_order_floor), label=self.label)
        if self.mode_floor is not None:
            db.fixture_write("DELETE FROM UserCalendarModePreferences WHERE UserId = ? AND Id > ?", (self.creator, self.mode_floor), label=self.label)
        if self.note_floor is not None:
            db.fixture_write("DELETE FROM CalendarCellNoteRevisions WHERE Id > ? AND CellNoteId IN (SELECT Id FROM CalendarCellNotes WHERE Id > ? AND Text LIKE ?)",
                             (self.note_floor[1], self.note_floor[0], f"{self.label}%"), label=self.label)
            db.fixture_write("DELETE FROM CalendarCellNotes WHERE Id > ? AND Text LIKE ?", (self.note_floor[0], f"{self.label}%"), label=self.label)
        self.evidence["cleanupAnswers"] = answers
        return {"chores": db.count("Chores", "Title LIKE ?", (f"{self.label}%",)),
                "duties": db.count("OnDuties", "Notes LIKE ?", (f"{self.label}%",)),
                "assignments": db.count("ShiftAssignments", "Note LIKE ?", (f"{self.label}%",)) + sum(
                    db.count("ShiftAssignments", "Id = ?", (r["assignment"],)) for r in self.rows.values() if "assignment" in r),
                "instances": sum(db.count("ShiftInstances", "Id = ?", (r["instance"],)) for r in self.rows.values() if "instance" in r),
                "choreTypes": db.count("ChoreTypes", "Name LIKE ?", (f"{self.label}%",)),
                "tabShiftTypes": db.count("ShiftTabShiftTypes", "ShiftTabId = ? AND ShiftTypeId = ?", self.tab_type_row) if self.tab_type_row else 0,
                "rowOrders": db.count("UserCalendarRowOrders", "UserId = ? AND Id > ?", (self.creator, self.row_order_floor)) if self.row_order_floor is not None else 0,
                "modePreferences": db.count("UserCalendarModePreferences", "UserId = ? AND Id > ?", (self.creator, self.mode_floor)) if self.mode_floor is not None else 0,
                "cellNotes": db.count("CalendarCellNotes", "Id > ? AND Text LIKE ?", (self.note_floor[0], f"{self.label}%")) if self.note_floor is not None else 0}

    # ---- expectations -------------------------------------------------------------------------------------------
    def chip_targets(self):
        """(label, view, row id, date, fixture key, details type) of the live chips the cases use."""
        i = self.ids
        return [("F shift (By Shift)", "shift", f"shift-{i.st_morning}", self.w.d(2), "F", "shift"),
                ("F shift (By Person)", "user", f"user-{self.dana}", self.w.d(2), "F", "shift"),
                ("D chore (Chores)", "chores", f"user-{self.dana}", self.w.d(1), "D", "chore"),
                ("E duty (On-Call)", "oncall", "dutytype-0", self.w.d(3), "E", "duty")]

    def target_id(self, key):
        row = self.rows[key]
        return row.get("assignment") or row.get("chore") or row.get("duty")

    def b1(self, tag):
        """Switch OFF = today.  ``tag`` names the reading (``off`` at the start, ``off2`` after the switch was ON)."""
        cp = self.problems["B1"]
        for label, view, row_id, date, key, dtype in self.chip_targets():
            with Section(cp, f"B1/{tag}/{view}"):
                html, grid = self.open_view("moladmin_oren", view, tag=f"{tag}/oren/{view}")
                page = self.page("moladmin_oren")
                bad = [t for t in ("data-details", "data-annotation", "calendar-assignment-details", "AssignmentDetails_", "assignment-details") if t in html]
                check(cp, not bad, f"B1 ({tag}) {view}: the served HTML holds {bad} with the switch off")
                check(cp, grid["detailsObject"] == "undefined" and not grid["localizerKey"] and grid["detailsChips"] == 0 and not grid["enabled"],
                      f"B1 ({tag}) {view}: switch off but the page has the details object / localizer key / chips: {grid}")
                chip = self.find_chip(page, row_id, date)
                if not check(cp, chip is not None, f"B1 ({tag}) {view}: no chip in {row_id} on {date} - the click check would be vacuous"):
                    continue
                mark = len(self.requests)
                self.click_body(page, row_id, date, chip["i"])
                check(cp, self.never_opens(page), f"B1 ({tag}) {view}: a click on the chip body opened a details popover with the switch off")
                check(cp, not self.details_requests_since(mark), f"B1 ({tag}) {view}: the click sent {self.details_requests_since(mark)}")
        with Section(cp, f"B1/{tag}/endpoint"):
            page = self.page("moladmin_oren")
            ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={self.ids.mol}&JobTypeId={self.ids.jt}&Tab=0")
            probes = {"valid shift": f"?type=shift&scope={self.scope('shift')}&id={self.target_id('F')}",
                      "valid chore": f"?type=chore&scope={self.scope('chores')}&id={self.target_id('D')}",
                      "valid duty": f"?type=duty&scope={self.scope('oncall')}&id={self.target_id('E')}",
                      "cell form": f"?type=chore&scope={self.scope('user')}&user={self.dana}&date={self.w.d(1)}",
                      "malformed type": "?type=bogus&scope=" + self.scope("shift") + "&id=1", "no selector": "?type=shift&scope=" + self.scope("shift"),
                      "bad scope": "?type=shift&scope=%3Cnope%3E&id=1", "empty": ""}
            for name, q in probes.items():
                got = self.get(page, ENDPOINT + q)
                check(cp, got["status"] == 404, f"B1 ({tag}) endpoint {name}: HTTP {got['status']}, expected 404 with the switch off")
                check(cp, got["json"] is None and not (got["ct"] or "").startswith("application/json"), f"B1 ({tag}) endpoint {name}: the answer is JSON ({got['ct']!r}): {got['text'][:120]!r}")

    def b2(self):
        cp = self.problems["B2"]
        i = self.ids
        with Section(cp, "B2/served-script"):
            self.check_served_script(cp, "B2")
        for label, view, row_id, date, key, dtype in self.chip_targets():
            with Section(cp, f"B2/{view}"):
                html, grid = self.open_view("moladmin_oren", view, tag=f"on/oren/{view}")
                page = self.page("moladmin_oren")
                check(cp, grid["enabled"] and grid["scope"] == self.scope(view), f"B2 {view}: grid root scope {grid['scope']!r} enabled={grid['enabled']}, expected {self.scope(view)!r}")
                want_cal = {"shift": f"shifts:{i.mol}:{i.jt}", "user": f"shifts:{i.mol}:{i.jt}", "chores": f"chores:{i.mol}", "oncall": f"onduty:{i.area}"}[view]
                check(cp, grid["calendar"] == want_cal, f"B2 {view}: data-annotation-calendar {grid['calendar']!r}, expected {want_cal!r}")
                check(cp, grid["tab"] in ("", None) or view in ("shift", "user"), f"B2 {view}: data-annotation-tab {grid['tab']!r}")
                check(cp, grid["detailsObject"] == "object" and grid["localizerKey"], f"B2 {view}: details script / localizer key missing: {grid['detailsObject']} {grid['localizerKey']}")
                chip = self.find_chip(page, row_id, date, lambda c: c["text"] != "" and (c["detailsType"] == dtype or c["assignmentId"] == str(self.target_id(key))))
                if not check(cp, chip is not None, f"B2 {label}: no chip in {row_id} on {date}"):
                    continue
                check(cp, chip["detailsType"] == dtype and chip["detailsId"] == str(self.target_id(key)),
                      f"B2 {label}: data-details-type={chip['detailsType']!r} id={chip['detailsId']!r}, expected {dtype!r} / {self.target_id(key)}")
                check(cp, chip["assignmentId"] == str(self.target_id(key)) or view == "oncall", f"B2 {label}: data-assignment-id {chip['assignmentId']!r}")
        with Section(cp, "B2/ghost"):
            self.open_view("moladmin_oren", "user", tab=self.tab, tag="on/oren/user-ghost-tab")
            page = self.page("moladmin_oren")
            ghost = self.find_chip(page, f"user-{self.dana}", self.w.d(2), lambda c: c["ghost"])
            if check(cp, ghost is not None, "B2 ghost: Dana's Morning shift is not a busy-elsewhere ghost on the tab view - the ghost check would be vacuous"):
                check(cp, ghost["detailsType"] is None and ghost["detailsId"] is None, f"B2 ghost: the busy-elsewhere chip carries details attributes {ghost}")

    def b3(self):
        cp = self.problems["B3"]
        i = self.ids
        stored_f = db.q("SELECT a.Id AS id, a.Note AS note, st.Start AS s, st.End AS e FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId JOIN ShiftTypes st ON st.Id = si.ShiftTypeId WHERE a.Id = ?", (self.rows["F"]["assignment"],))[0]
        stored_d = db.q("SELECT Id, Title, Notes, StartTime, EndTime FROM Chores WHERE Id = ?", (self.rows["D"]["chore"],))[0]
        stored_e = db.q("SELECT Id, Notes FROM OnDuties WHERE Id = ?", (self.rows["E"]["duty"],))[0]
        dev_en = {"kind_shift": resx("Shift", "en-US"), "kind_chore": resx("Chore", "en-US"), "date": resx("Date", "en-US"), "time": resx("Time", "en-US"),
                  "assignee": resx("Assignee", "en-US"), "note": resx("Note", "en-US"), "dialog": resx("AssignmentDetails_Dialog", "en-US"),
                  "nonote": resx("AssignmentDetails_NoNote", "en-US"), "close": resx("Close", "en-US"), "hakam": resx("Hakam", "en-US"), "trainee": resx("Trainee", "en-US")}
        for label, view, row_id, date, key, dtype in self.chip_targets():
            with Section(cp, f"B3/{view}"):
                self.open_view("moladmin_oren", view)
                page = self.page("moladmin_oren")
                chip = self.find_chip(page, row_id, date, lambda c: c["assignmentId"] == str(self.target_id(key)) or (view == "oncall" and c["detailsType"] == "duty"))
                if not check(cp, chip is not None, f"B3 {label}: no chip"):
                    continue
                mark = len(self.requests)
                try:
                    got = self.open_details(page, row_id, date, chip["i"])
                except Exception as ex:  # noqa: BLE001 - a click that opens nothing is the finding, recorded with the reason
                    cp.append(f"B3 {label}: the click on the chip body sent no details request / opened no popover ({type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]})")
                    continue
                pop = got["pop"]
                want_q = f"type={dtype}&scope={self.scope(view).replace(':', '%3A')}&id={self.target_id(key)}"
                check(cp, want_q in got["url"].replace("%3a", "%3A"), f"B3 {label}: request {got['url']!r}, expected the query {want_q!r}")
                check(cp, got["status"] == 200 and (got["ct"] or "").startswith("application/json"), f"B3 {label}: HTTP {got['status']} {got['ct']!r}")
                check(cp, (got["cc"] or "").lower() == "no-store", f"B3 {label}: Cache-Control {got['cc']!r}, expected no-store")
                item = ((got["json"] or {}).get("items") or [None])[0]
                if not check(cp, isinstance(item, dict) and (got["json"] or {}).get("type") == dtype and len(got["json"]["items"]) == 1,
                             f"B3 {label}: the answer is not one {dtype} item: {str(got['json'])[:200]}"):
                    continue
                check(cp, CONTRACT_REQUIRED <= set(item) <= CONTRACT_KEYS, f"B3 {label}: contract keys {sorted(item)}, expected {sorted(CONTRACT_REQUIRED)} plus any of {sorted(CONTRACT_KEYS - CONTRACT_REQUIRED)}")
                check(cp, item["id"] == self.target_id(key) and item["type"] == dtype and item["date"] == date, f"B3 {label}: id/type/date {item['id']!r} {item['type']!r} {item['date']!r}")
                check(cp, item["assignee"] == self.dana_name and item.get("trainee") is None, f"B3 {label}: assignee {item['assignee']!r} trainee {item.get('trainee')!r}")
                ui_item = (pop["items"] or [None])[0] if pop else None
                if not check(cp, pop is not None and ui_item is not None, f"B3 {label}: no popover item rendered ({pop and pop['status']!r})"):
                    continue
                check(cp, pop["role"] == "dialog" and pop["label"] == dev_en["dialog"] and pop["headerText"] == dev_en["dialog"], f"B3 {label}: dialog role/label {pop['role']!r} {pop['label']!r} {pop['headerText']!r}")
                check(cp, pop["closeLabel"] == dev_en["close"] and pop["closeText"] == "×" and not pop["inputs"] and len(pop["buttons"]) == 1,
                      f"B3 {label}: controls: close label {pop['closeLabel']!r}, inputs {pop['inputs']}, buttons {pop['buttons']} (only the close button is allowed)")
                check(cp, pop["focusOnPopover"], f"B3 {label}: focus did not move to the popover")
                r, vp = pop["rect"], pop["viewport"]
                check(cp, r["left"] >= 0 and r["top"] >= 0 and r["right"] <= vp["w"] and r["bottom"] <= vp["h"], f"B3 {label}: the popover leaves the viewport {r} {vp}")
                check(cp, ui_item["facts"].get(dev_en["date"]) == date and ui_item["facts"].get(dev_en["assignee"]) == self.dana_name,
                      f"B3 {label}: date/assignee facts {ui_item['facts']}")
                if dtype == "shift":
                    check(cp, ui_item["kind"] == dev_en["kind_shift"] and ui_item["title"] == item["title"] and item["title"],
                          f"B3 {label}: kind/title {ui_item['kind']!r} / {ui_item['title']!r}")
                    check(cp, item.get("startTime") == stored_f["s"] and item.get("endTime") == stored_f["e"] and ui_item["facts"].get(dev_en["time"]) == f"{stored_f['s']}–{stored_f['e']}",
                          f"B3 {label}: times {item.get('startTime')!r}-{item.get('endTime')!r} / popover {ui_item['facts'].get(dev_en['time'])!r}, stored {stored_f['s']}-{stored_f['e']}")
                    check(cp, item.get("note") == stored_f["note"] and ui_item["note"] == stored_f["note"], f"B3 {label}: note {item.get('note')!r} / popover {ui_item['note']!r}, stored {stored_f['note']!r}")
                elif dtype == "chore":
                    check(cp, ui_item["kind"] == dev_en["kind_chore"] and item["title"] == stored_d["Title"] and ui_item["title"] == stored_d["Title"], f"B3 {label}: title {item['title']!r} / {ui_item['title']!r}")
                    check(cp, item.get("typeName") == "Kitchen" and ui_item["facts"].get(dev_en["kind_chore"]) == "Kitchen", f"B3 {label}: type name {item.get('typeName')!r} / facts {ui_item['facts']}")
                    check(cp, item.get("startTime") == "18:30" and item.get("endTime") == "20:00" and ui_item["facts"].get(dev_en["time"]) == "18:30–20:00",
                          f"B3 {label}: times {item.get('startTime')!r}-{item.get('endTime')!r} / {ui_item['facts'].get(dev_en['time'])!r}")
                    check(cp, item.get("note") == stored_d["Notes"] and ui_item["note"] == stored_d["Notes"] and "\n" in (ui_item["note"] or ""), f"B3 {label}: note {ui_item['note']!r}, stored {stored_d['Notes']!r}")
                    pre = page.evaluate("() => getComputedStyle(document.querySelector('.assignment-details__note-text')).whiteSpace")
                    check(cp, pre == "pre-wrap", f"B3 {label}: the note keeps its line break through CSS white-space={pre!r}, expected pre-wrap")
                else:
                    check(cp, ui_item["title"] == dev_en["hakam"] == item["title"], f"B3 {label}: title {ui_item['title']!r} / {item['title']!r}, expected the Hakam name {dev_en['hakam']!r}")
                    check(cp, item.get("startTime") is None and item.get("endTime") is None and dev_en["time"] not in ui_item["facts"], f"B3 {label}: a duty has no times: {item.get('startTime')!r} {ui_item['facts']}")
                    check(cp, item.get("note") == stored_e["Notes"] == ui_item["note"], f"B3 {label}: the hostile note is not shown byte for byte: {ui_item['note']!r}")
                    check(cp, pop["elementsInNotes"] == 0 and pop["scripts"] == 0, f"B3 {label}: the hostile note became markup: {pop['elementsInNotes']} element(s) in the note, {pop['scripts']} of script/img/b/i/a/svg in the popover")
                    check(cp, "&lt;b&gt;" in (ui_item["noteHtml"] or "") and "<b>" not in (ui_item["noteHtml"] or ""), f"B3 {label}: the note's innerHTML is not text-escaped: {(ui_item['noteHtml'] or '')[:160]!r}")
                    ran = page.evaluate("() => window.__qaXss === undefined ? null : window.__qaXss")
                    check(cp, ran is None, f"B3 {label}: the hostile note ran script (window.__qaXss = {ran!r})")
                check(cp, ui_item["noteLabel"] == dev_en["note"] and ui_item["noteDir"] == "auto", f"B3 {label}: note label {ui_item['noteLabel']!r} dir {ui_item['noteDir']!r}")
                check(cp, not self.writes_since(mark), f"B3 {label}: opening the popover wrote: {self.writes_since(mark)}")
                self.shot(page, f"B3_{view}_popover_en")
                self.close_mechanics(cp, label, page, row_id, date, chip["i"], view)
        with Section(cp, "B3/no-note-state"):
            self.open_view("moladmin_oren", "chores")
            page = self.page("moladmin_oren")
            chip = self.find_chip(page, f"user-{self.dana}", self.w.d(6), lambda c: c["assignmentId"] == str(self.rows["D2"]["chore"]))
            if check(cp, chip is not None, "B3 no-note: the D2 chore chip is missing"):
                got = self.open_details(page, f"user-{self.dana}", self.w.d(6), chip["i"])
                ui_item = (got["pop"] or {"items": [None]})["items"][0]
                if check(cp, ui_item is not None, "B3 no-note: no popover item"):
                    check(cp, ui_item["noteEmpty"] and ui_item["note"] == dev_en["nonote"], f"B3 no-note: shows {ui_item['note']!r} (empty class {ui_item['noteEmpty']}), expected {dev_en['nonote']!r}")
                    check(cp, ui_item["facts"].get(dev_en["kind_chore"]) is None, f"B3 no-note: an untyped chore shows a type fact: {ui_item['facts']}")
                    check(cp, dev_en["time"] not in ui_item["facts"], f"B3 no-note: a chore without times shows a time fact: {ui_item['facts']}")
                page.keyboard.press("Escape")

    def b3_replace(self):
        cp = self.problems["B3"]
        with Section(cp, "B3/second-chip-replaces"):
            self.open_view("moladmin_oren", "user")
            page = self.page("moladmin_oren")
            row = f"user-{self.dana}"
            f_chip = self.find_chip(page, row, self.w.d(2), lambda c: c["detailsType"] == "shift")
            g_chip = self.find_chip(page, row, self.w.d(4), lambda c: c["detailsType"] == "shift")
            if not check(cp, f_chip is not None and g_chip is not None, "B3 replace: the F / G shift chips are missing on By Person"):
                return
            self.open_details(page, row, self.w.d(2), f_chip["i"])
            got = self.open_details(page, row, self.w.d(4), g_chip["i"])
            count = page.evaluate("() => document.querySelectorAll('.assignment-details').length")
            check(cp, count == 1, f"B3 replace: {count} popovers are open after a second chip was clicked, expected exactly 1")
            item = ((got["json"] or {}).get("items") or [{}])[0]
            check(cp, item.get("id") == self.rows["G"]["assignment"], f"B3 replace: the popover is about {item.get('id')!r}, expected the G assignment {self.rows['G']['assignment']}")
            page.keyboard.press("Escape")

    def b4(self):
        cp = self.problems["B4"]
        i = self.ids
        page = self.page("moladmin_oren")
        with Section(cp, "B4/cell-form"):
            ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0")
            cases = [("chore on Shifts By Person", f"type=chore&scope={self.scope('user')}&user={self.dana}&date={self.w.d(1)}", "chore", [self.rows["D"]["chore"]]),
                     ("duty on Shifts By Person", f"type=duty&scope={self.scope('user')}&user={self.dana}&date={self.w.d(3)}", "duty", [self.rows["E"]["duty"]]),
                     ("shift on Chores (commitment)", f"type=shift&scope={self.scope('chores')}&user={self.dana}&date={self.w.d(2)}", "shift", [self.rows["F"]["assignment"]]),
                     ("duty on Chores", f"type=duty&scope={self.scope('chores')}&user={self.dana}&date={self.w.d(3)}", "duty", [self.rows["E"]["duty"]]),
                     ("shift on Shifts By Person", f"type=shift&scope={self.scope('user')}&user={self.dana}&date={self.w.d(2)}", "shift", [self.rows["F"]["assignment"]])]
            for name, q, dtype, want_ids in cases:
                got = self.get(page, f"{ENDPOINT}?{q}")
                ids = sorted(it["id"] for it in ((got["json"] or {}).get("items") or []))
                check(cp, got["status"] == 200 and ids == sorted(want_ids), f"B4 {name}: HTTP {got['status']} items {ids}, expected {sorted(want_ids)} ({got['text'][:100]!r})")
            for name, q in (("a canceled chore's day", f"type=chore&scope={self.scope('user')}&user={self.dana}&date={self.w.d(0)}"),
                            ("a day without a chore", f"type=chore&scope={self.scope('user')}&user={self.dana}&date={self.w.d(5)}"),
                            ("a person of molecule 2 (not a row)", f"type=chore&scope={self.scope('user')}&user={i.other_molecule_user}&date={self.w.d(1)}"),
                            ("a duty by id on a shifts scope", f"type=duty&scope={self.scope('shift')}&id={self.rows['E']['duty']}"),
                            ("a chore by id on a shifts scope", f"type=chore&scope={self.scope('shift')}&id={self.rows['D']['chore']}"),
                            ("a shift by id on the chores scope", f"type=shift&scope={self.scope('chores')}&id={self.rows['F']['assignment']}"),
                            ("a chore by id on the on-call scope", f"type=chore&scope={self.scope('oncall')}&id={self.rows['D']['chore']}")):
                got = self.get(page, f"{ENDPOINT}?{q}")
                check(cp, got["status"] == 404, f"B4 {name}: HTTP {got['status']}, expected 404 ({got['text'][:100]!r})")

    def b4b(self):
        """NT-24 (07 matrix): the assignment-specific notes (D chore, E duty, F shift) are shown ONLY in the details and are NOT Cell Notes.  So, with all three present:
        ``GET Cell`` / ``GET Range`` of the cells they sit in count no note and carry no Free Text, no note marker (``.cal-notes-marker``) or Free Text preview sits in those
        cells, and the D and E text is in none of the four grids (F's note is the By Person sub-label of the live shift chip - existing behaviour, only recorded)."""
        cp = self.problems["B4b"]
        i, d = self.ids, self.w.d
        row_user = f"user-{self.dana}"
        # (name, scope, anchor kind, date, target): every cell a D / E / F item sits in, on every calendar that shows it
        cells = [("D on Shifts By Person", self.scope("user"), "person", d(1), self.dana), ("D on Chores", self.scope("chores"), "person", d(1), self.dana),
                 ("F on Shifts By Shift", self.scope("shift"), "slot", d(2), i.st_morning), ("F on Shifts By Person", self.scope("user"), "person", d(2), self.dana),
                 ("F on Chores", self.scope("chores"), "person", d(2), self.dana),
                 ("E on On-Call", self.scope("oncall"), "duty", d(3), 0), ("E on Shifts By Person", self.scope("user"), "person", d(3), self.dana),
                 ("E on Chores", self.scope("chores"), "person", d(3), self.dana)]
        needles = {"D note": f"{self.label} D note line 1", "E note": "__qaXss"}
        with Section(cp, "B4b/endpoints"):
            page = self.page("moladmin_oren")
            ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0")
            seen = {}
            for name, scope, kind, date, target in cells:
                got = self.get(page, f"/Api/Calendar/Annotations/Cell?scope={scope}&kind={kind}&date={date}&target={target}")
                if not check(cp, got["status"] == 200 and isinstance(got["json"], dict), f"B4b Cell {name}: HTTP {got['status']} {got['text'][:100]!r} - the count check would be vacuous"):
                    continue
                body = got["json"]
                seen[name] = {"notes": len(body.get("notes") or []), "freeText": body.get("freeText") is not None}
                check(cp, (body.get("notes") or []) == [] and body.get("freeText") is None, f"B4b Cell {name}: the cell holds {len(body.get('notes') or [])} Cell Note(s) / Free Text {body.get('freeText')!r} - an assignment note was counted as an annotation")
                check(cp, self.label not in got["text"], f"B4b Cell {name}: the answer holds the run label, i.e. the text of an assignment note")
            for scope in sorted({c[1] for c in cells}):
                got = self.get(page, f"/Api/Calendar/Annotations/Range?scope={scope}&from={d(0)}&to={d(6)}")
                if not check(cp, got["status"] == 200 and isinstance(got["json"], dict) and isinstance(got["json"].get("cells"), list), f"B4b Range {scope}: HTTP {got['status']} {got['text'][:100]!r}"):
                    continue
                answered = got["json"]["cells"]
                for name, sc, kind, date, target in cells:
                    if sc != scope:
                        continue
                    for c in answered:
                        if c.get("kind") == kind and c.get("date") == date and c.get("target") == target:
                            check(cp, not c.get("noteCount") and c.get("freeText") is None, f"B4b Range {name}: noteCount {c.get('noteCount')} freeText {c.get('freeText')!r} - an assignment note was counted")
                check(cp, self.label not in got["text"], f"B4b Range {scope}: the answer holds the run label, i.e. the text of an assignment note")
                seen[f"range {scope}"] = {"cells": len(answered)}
            self.evidence["observations"].append({"nt24Endpoints": seen})
        views = [("shift", [(f"shift-{i.st_morning}", d(2), "F")]),
                 ("user", [(row_user, d(1), "D"), (row_user, d(2), "F"), (row_user, d(3), "E")]),
                 ("chores", [(row_user, d(1), "D"), (row_user, d(2), "F"), (row_user, d(3), "E")]),
                 ("oncall", [("dutytype-0", d(3), "E")])]
        for view, targets in views:
            with Section(cp, f"B4b/{view}"):
                self.open_view("moladmin_oren", view)
                page = self.page("moladmin_oren")
                grid = page.evaluate(GRID_TEXT_JS)
                if not check(cp, grid is not None, f"B4b {view}: no grid"):
                    continue
                text, html = grid
                for name, needle in needles.items():
                    check(cp, needle not in text and needle not in html, f"B4b {view}: the {name} ({needle!r}) is in the grid - an assignment note must show only in the details")
                self.evidence["observations"].append({"nt24FNoteInGrid": {view: f"{self.label} F assignment note" in text}})
                for row_id, date, key in targets:
                    ui.reveal_row(page, row_id)
                    facts = page.evaluate(CELL_MARKERS_JS, [row_id, date])
                    if not check(cp, facts["cell"] and facts["chips"] >= 1, f"B4b {view} {key} cell {row_id} {date}: the cell is missing or holds no chip ({facts}) - the marker check would be vacuous"):
                        continue
                    check(cp, facts["markers"] == 0 and facts["texts"] == 0 and facts["inherited"] == 0,
                          f"B4b {view} {key} cell {row_id} {date}: the cell shows a note marker / a Free Text preview ({facts}) although only an assignment note lives there")

    def b4b_control(self):
        """The positive control of B4b (writes, so it runs with B8 / B10): a REAL Cell Note, created through the product's own endpoint, IS counted by ``Range`` and shown
        as a note marker in the grid - so the zero counts of B4b are not the answer of a counter that never counts."""
        cp = self.problems["B4b"]
        i, d = self.ids, self.w.d
        scope = self.scope("user")
        text = f"{self.label} B4b control note"
        with Section(cp, "B4b/positive-control"):
            self.note_floor = (db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarCellNotes") or 0, db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarCellNoteRevisions") or 0)
            self.open_view("moladmin_oren", "user")
            page = self.page("moladmin_oren")
            markers_before = page.evaluate("() => document.querySelectorAll('.excel-calendar .cal-notes-marker').length")
            res = ui.api_post(page, "/Api/Calendar/Annotations/Note", {"scope": scope, "kind": "header", "date": d(6), "target": 0, "text": text})
            note_id = ((res.get("json") or {}).get("note") or {}).get("id") if isinstance(res.get("json"), dict) else None
            if note_id is None:
                note_id = db.scalar("SELECT Id FROM CalendarCellNotes WHERE Text = ? AND Id > ?", (text, self.note_floor[0]))
            if not check(cp, res["status"] in (200, 201) and note_id is not None, f"B4b control: creating a header Cell Note answered {res['status']} {str(res.get('body'))[:160]!r}, stored id {note_id}"):
                return
            try:
                rng = self.get(page, f"/Api/Calendar/Annotations/Range?scope={scope}&from={d(0)}&to={d(6)}")
                hits = [c for c in ((rng["json"] or {}).get("cells") or []) if c.get("kind") == "header" and c.get("date") == d(6)] if rng["status"] == 200 and isinstance(rng["json"], dict) else []
                check(cp, len(hits) == 1 and hits[0].get("noteCount") == 1, f"B4b control: Range does not count the real Cell Note on the header of {d(6)}: HTTP {rng['status']}, cells {hits}")
                cell = self.get(page, f"/Api/Calendar/Annotations/Cell?scope={scope}&kind=header&date={d(6)}&target=0")
                check(cp, cell["status"] == 200 and len((cell["json"] or {}).get("notes") or []) == 1, f"B4b control: Cell does not list the real Cell Note: HTTP {cell['status']} {cell['text'][:160]!r}")
                self.open_view("moladmin_oren", "user")
                markers_after = self.page("moladmin_oren").evaluate("() => document.querySelectorAll('.excel-calendar .cal-notes-marker').length")
                check(cp, markers_after > markers_before, f"B4b control: the grid shows no note marker for the real Cell Note ({markers_before} -> {markers_after})")
                self.evidence["observations"].append({"nt24Control": {"noteId": note_id, "rangeCell": hits, "markers": [markers_before, markers_after]}})
            finally:
                gone = ui.api_post(self.page("moladmin_oren"), "/Api/Calendar/Annotations/NoteDelete", {"noteId": note_id})
                self.evidence["observations"].append({"nt24ControlDelete": scn.brief(gone)})

    def b5(self):
        cp = self.problems["B5"]
        i = self.ids
        page = self.page("moladmin_oren")
        ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0")
        valid = f"{ENDPOINT}?type=shift&scope={self.scope('shift')}&id={self.rows['F']['assignment']}"
        with Section(cp, "B5/positive-control"):
            got = self.get(page, valid)
            check(cp, got["status"] == 200 and (got["cc"] or "").lower() == "no-store", f"B5 positive control: HTTP {got['status']} Cache-Control {got['cc']!r}")
        nf = {}
        with Section(cp, "B5/404s"):
            mol2_scope = f"shifts:{i.mol2}:{i.jt}"
            nf = {"another molecule's scope": f"type=shift&scope={mol2_scope}&id={self.rows['F']['assignment']}",
                  "a nonexistent molecule": f"type=shift&scope=shifts:999999:{i.jt}&id={self.rows['F']['assignment']}",
                  "a nonexistent id": f"type=shift&scope={self.scope('shift')}&id=99999999",
                  "a canceled chore": f"type=chore&scope={self.scope('chores')}&id={self.rows['X']['chore']}",
                  "a chore id that is no chore": f"type=chore&scope={self.scope('chores')}&id=99999999",
                  "a duty id that is no duty": f"type=duty&scope={self.scope('oncall')}&id=99999999",
                  "the wrong calendar kind": f"type=duty&scope={self.scope('chores')}&id={self.rows['E']['duty']}",
                  "an inactive/nonexistent tab": f"type=shift&scope={self.scope('shift')}:tab999999&id={self.rows['F']['assignment']}",
                  "Overview scope": f"type=shift&scope=overview:{i.desk}&id={self.rows['F']['assignment']}"}
            answers = {}
            for name, q in nf.items():
                got = self.get(page, f"{ENDPOINT}?{q}")
                answers[name] = (got["status"], got["ct"], got["cc"], norm(got["text"]))
                check(cp, got["status"] == 404, f"B5 {name}: HTTP {got['status']}, expected 404 ({got['text'][:100]!r})")
            shapes = {a for a in answers.values()}
            check(cp, len(shapes) == 1, f"B5 identical 404: the not-found answers differ (status, content type, Cache-Control or body): { {k: (v[0], v[1], v[2], len(v[3])) for k, v in answers.items() if v != next(iter(answers.values()))} }")
            self.evidence["observations"].append({"notFoundAnswers": {k: [v[0], v[1], v[2], len(v[3])] for k, v in answers.items()}})
        with Section(cp, "B5/400s"):
            sc = self.scope("shift")
            bad = {"no scope": ("type=shift&id=1", "INVALID_SCOPE"), "scope spelling": (f"type=shift&scope=SHIFTS:{i.mol}&id=1", "INVALID_SCOPE"),
                   "unknown type": (f"type=bogus&scope={sc}&id=1", "INVALID_REQUEST"), "no type": (f"scope={sc}&id=1", "INVALID_REQUEST"),
                   "id and user": (f"type=shift&scope={sc}&id=1&user=1&date={self.w.d(1)}", "INVALID_REQUEST"), "no selector": (f"type=shift&scope={sc}", "INVALID_REQUEST"),
                   "id zero": (f"type=shift&scope={sc}&id=0", "INVALID_REQUEST"), "negative id": (f"type=shift&scope={sc}&id=-1", "INVALID_REQUEST"),
                   "id with a sign": (f"type=shift&scope={sc}&id=%2B1", "INVALID_REQUEST"), "exponent id": (f"type=shift&scope={sc}&id=1e3", "INVALID_REQUEST"),
                   "Arabic-Indic digits": (f"type=shift&scope={sc}&id=%D9%A1%D9%A2", "INVALID_REQUEST"), "id over int": (f"type=shift&scope={sc}&id=99999999999", "INVALID_REQUEST"),
                   "user without date": (f"type=chore&scope={sc}&user={self.dana}", "INVALID_REQUEST"), "date without user": (f"type=chore&scope={sc}&date={self.w.d(1)}", "INVALID_REQUEST"),
                   "impossible date": (f"type=chore&scope={sc}&user={self.dana}&date=2026-13-45", "INVALID_REQUEST"), "short date": (f"type=chore&scope={sc}&user={self.dana}&date=2026-1-5", "INVALID_REQUEST"),
                   "slashed date": (f"type=chore&scope={sc}&user={self.dana}&date=2026%2F12%2F14", "INVALID_REQUEST")}
            for name, (q, code) in bad.items():
                got = self.get(page, f"{ENDPOINT}?{q}")
                err = (got["json"] or {}).get("error") if isinstance(got["json"], dict) else None
                check(cp, got["status"] == 400 and err == code, f"B5 malformed ({name}): HTTP {got['status']} error {err!r}, expected 400 {code} ({got['text'][:80]!r})")
        with Section(cp, "B5/anonymous"):
            status, body = anonymous_get(ui.base() + valid.replace(ENDPOINT, ENDPOINT))
            check(cp, status != 200 and "title" not in body and "assignee" not in body, f"B5 anonymous: HTTP {status}, body {body[:100]!r}")
            self.evidence["observations"].append({"anonymousStatus": status})
        with Section(cp, "B5/unknown-id-and-user-pair"):
            got = self.get(page, f"{ENDPOINT}?type=chore&scope={self.scope('user')}&user={self.dana}&date={self.w.d(1)}")
            check(cp, got["status"] == 200 and got["json"] and got["json"]["items"][0]["note"] == self.notes["D"], f"B5 cell form positive control: HTTP {got['status']} {got['text'][:100]!r}")

    def b6(self):
        cp = self.problems["B6"]
        i = self.ids
        valid = f"{ENDPOINT}?type=shift&scope={self.scope('shift')}&id={self.rows['F']['assignment']}"
        with Section(cp, "B6/employee"):
            emp = self.page("emp_tz_alhut")
            resp = ui.goto(emp, self.url("shift"), expect_ok=False)
            view_open = resp is not None and resp.status == 200 and "/AccessDenied" not in ui.path_of(emp.url) and emp.locator(".excel-calendar__cell").count() > 0
            got = self.get(emp, valid)
            self.evidence["observations"].append({"employee": {"calendarViewOpen": view_open, "calendarStatus": resp.status if resp else None, "detailsStatus": got["status"]}})
            check(cp, (got["status"] == 200) == view_open, f"B6 employee: the calendar view is {'open' if view_open else 'closed'} to emp_tz_alhut (HTTP {resp.status if resp else None}) but the details answer {got['status']} - the viewer rule differs")
            if view_open and got["status"] == 200:
                item = got["json"]["items"][0]
                check(cp, item["note"] == self.notes["F"], f"B6 employee: the note {item['note']!r}")
                check(cp, self.find_chip(emp, f"shift-{i.st_morning}", self.w.d(2)) is not None, "B6 employee: no chip to click on By Shift")
                try:
                    got_ui = self.open_details(emp, f"shift-{i.st_morning}", self.w.d(2), 0)
                    check(cp, got_ui["status"] == 200 and got_ui["pop"] and got_ui["pop"]["items"], f"B6 employee: popover {got_ui['status']} {got_ui['pop'] and got_ui['pop']['status']!r}")
                    emp.keyboard.press("Escape")
                except Exception as ex:  # noqa: BLE001
                    cp.append(f"B6 employee: the click opened no popover ({type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]})")
        with Section(cp, "B6/project-2-manager"):
            self.second = make_second_tenant.ensure_second_tenant(self.ctx.browser) if self.second is None else self.second
            c2, p2 = make_second_tenant.login_manager(self.ctx.browser)
            self.ctx.track(c2)
            self.hook(p2, "bv2.manager")
            ui.goto(p2, "/My")
            same = {}
            for name, q in {"Project 1 shift": f"type=shift&scope={self.scope('shift')}&id={self.rows['F']['assignment']}",
                            "Project 1 chore": f"type=chore&scope={self.scope('chores')}&id={self.rows['D']['chore']}",
                            "Project 1 duty": f"type=duty&scope={self.scope('oncall')}&id={self.rows['E']['duty']}",
                            "Project 1 cell form": f"type=chore&scope={self.scope('user')}&user={self.dana}&date={self.w.d(1)}",
                            "a nonexistent scope": f"type=shift&scope=shifts:999999:1&id={self.rows['F']['assignment']}"}.items():
                got = self.get(p2, f"{ENDPOINT}?{q}")
                same[name] = (got["status"], got["ct"], norm(got["text"]))
                check(cp, got["status"] == 404, f"B6 Project 2 manager {name}: HTTP {got['status']}, expected 404 ({got['text'][:100]!r})")
            check(cp, len(set(same.values())) == 1, f"B6 Project 2 manager: the answers differ between a real foreign scope and a nonexistent one: { {k: (v[0], v[1], len(v[2])) for k, v in same.items()} }")
            ui.goto(p2, "/My")
            p2.close()

    def b7(self):
        """Hebrew / RTL: ``kabar_hir`` (he-IL)."""
        cp = self.problems["B7"]
        he = {k: resx(k, "he-IL") for k in ("AssignmentDetails_Dialog", "Assignee", "Date", "Time", "Note", "Shift", "Close")}
        for label, view, row_id, date, key, dtype in (self.chip_targets()[0], self.chip_targets()[3]):
            with Section(cp, f"B7/{view}"):
                html, grid = self.open_view("kabar_hir", view, tag=f"on/kabar_hir/{view}")
                page = self.page("kabar_hir")
                check(cp, grid["dir"] == "rtl" and grid["lang"].startswith("he"), f"B7 {view}: lang={grid['lang']!r} dir={grid['dir']!r}, expected the he-IL RTL page")
                chip = self.find_chip(page, row_id, date, lambda c: c["detailsType"] == dtype)
                if not check(cp, chip is not None, f"B7 {label}: no details chip for kabar_hir (the view is closed to him or the markup is missing)"):
                    continue
                got = self.open_details(page, row_id, date, chip["i"])
                pop = got["pop"]
                ui_item = (pop["items"] or [None])[0] if pop else None
                if not check(cp, pop is not None and ui_item is not None, f"B7 {label}: no popover item ({pop and pop['status']!r})"):
                    continue
                check(cp, pop["label"] == he["AssignmentDetails_Dialog"] and pop["headerText"] == he["AssignmentDetails_Dialog"] and pop["closeLabel"] == he["Close"],
                      f"B7 {label}: dialog strings {pop['label']!r} / {pop['closeLabel']!r}, expected {he['AssignmentDetails_Dialog']!r} / {he['Close']!r}")
                check(cp, ui_item["noteLabel"] == he["Note"] and he["Assignee"] in ui_item["facts"] and he["Date"] in ui_item["facts"],
                      f"B7 {label}: Hebrew labels missing: note {ui_item['noteLabel']!r}, facts {list(ui_item['facts'])}")
                chip_rect = page.evaluate("""([sel, i]) => { const r = document.querySelectorAll(sel)[i].getBoundingClientRect(); return { left: r.left, right: r.right }; }""",
                                          [ui.cell_selector(row_id, date) + " .excel-calendar__assignment", chip["i"]])
                r, vp = pop["rect"], pop["viewport"]
                check(cp, r["left"] >= 0 and r["right"] <= vp["w"], f"B7 {label}: the popover leaves the viewport {r} {vp}")
                clamped = chip_rect["right"] - r["width"] < 8 or chip_rect["right"] > vp["w"] - 8
                self.record_placement(label, True, chip_rect, r, vp["w"], clamped)       # whether the alignment check below ran is evidence too (review M-6)
                if not clamped:
                    check(cp, abs(r["right"] - chip_rect["right"]) <= 2, f"B7 {label}: RTL placement: popover right edge {r['right']:.1f} vs chip right edge {chip_rect['right']:.1f} (the start edge of an RTL page is the right one)")
                check(cp, not pop["docOverflowX"], f"B7 {label}: the popover made the page scroll sideways")
                if dtype == "shift":
                    check(cp, has_hebrew(ui_item["title"]) or has_hebrew(self.dana_name), f"B7 {label}: no Hebrew in the title/assignee: {ui_item['title']!r}")
                    check(cp, has_hebrew(ui_item["note"]) and ui_item["noteDir"] == "auto", f"B7 {label}: the Hebrew note {ui_item['note']!r} / dir {ui_item['noteDir']!r}")
                self.shot(page, f"B7_{view}_popover_he")
                # the focus contract on the RTL page: Escape, then a real press outside
                facts = self.escape_focus_check(cp, f"B7 RTL {label}", page, row_id, date, chip["i"])
                outside = self.outside_press_check(cp, f"B7 RTL {label}", page, row_id, date, chip["i"])
                self.evidence["observations"].append({"rtlFocus": {label: {"escape": facts, "outside": outside}}})
        # LTR placement (English page), same rule seen from the other side
        with Section(cp, "B7/ltr-placement"):
            self.open_view("moladmin_oren", "shift")
            page = self.page("moladmin_oren")
            row_id, date = f"shift-{self.ids.st_morning}", self.w.d(2)
            chip = self.find_chip(page, row_id, date, lambda c: c["detailsType"] == "shift")
            if check(cp, chip is not None, "B7 LTR: no chip"):
                got = self.open_details(page, row_id, date, chip["i"])
                chip_rect = page.evaluate("""([sel, i]) => { const r = document.querySelectorAll(sel)[i].getBoundingClientRect(); return { left: r.left, right: r.right }; }""",
                                          [ui.cell_selector(row_id, date) + " .excel-calendar__assignment", chip["i"]])
                r, vp = got["pop"]["rect"], got["pop"]["viewport"]
                clamped = chip_rect["left"] + r["width"] > vp["w"] - 8
                self.record_placement("F shift (By Shift)", False, chip_rect, r, vp["w"], clamped)
                if not clamped:
                    check(cp, abs(r["left"] - chip_rect["left"]) <= 2, f"B7 LTR placement: popover left edge {r['left']:.1f} vs chip left edge {chip_rect['left']:.1f}")
                page.keyboard.press("Escape")

    def b8(self):
        """Regression (writes!): x, trainee +, trainee x, reorder, Quick Entry, ghost."""
        cp = self.problems["B8"]
        i = self.ids
        page = self.page("moladmin_oren")
        row = f"user-{self.dana}"
        if has_table("UserCalendarModePreferences"):
            self.mode_floor = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM UserCalendarModePreferences") or 0
        with Section(cp, "B8/ghost"):
            self.open_view("moladmin_oren", "user", tab=self.tab)
            ghost = self.find_chip(page, row, self.w.d(2), lambda c: c["ghost"])
            if check(cp, ghost is not None, "B8 ghost: no busy-elsewhere chip on the tab view"):
                mark = len(self.requests)
                # the ghost is non-interactive (pointer-events: none): a real user's click falls through to the cell, so click the point itself
                ghost_chip = page.locator(ui.cell_selector(row, self.w.d(2)) + " .excel-calendar__assignment").nth(ghost["i"])
                ghost_chip.scroll_into_view_if_needed()
                box = ghost_chip.bounding_box()
                page.mouse.click(box["x"] + 10, box["y"] + box["height"] / 2)
                check(cp, self.never_opens(page), "B8 ghost: a click on the busy-elsewhere chip opened a popover")
                page.keyboard.press("Escape")
                check(cp, not self.details_requests_since(mark), f"B8 ghost: the click sent {self.details_requests_since(mark)}")
        with Section(cp, "B8/quick-entry"):
            self.open_view("moladmin_oren", "user")
            self.flow_quick_entry(cp, page, row, self.w.d(5), "B8")     # Dana's d+5 cell holds nothing: an empty cell
        with Section(cp, "B8/x-removes"):
            self.open_view("moladmin_oren", "user")
            self.flow_remove_x(cp, page, row, self.w.d(0), self.rows["R"]["assignment"], "B8")
        with Section(cp, "B8/trainee"):
            self.open_view("moladmin_oren", "user")
            self.flow_trainee(cp, page, row, self.w.d(4), self.rows["G"]["assignment"], self.trainee, "B8")
        with Section(cp, "B8/reorder"):
            self.open_view("moladmin_oren", "shift")        # By Person rows sit in per-company groups: the first two rows are in different groups
            self.row_order_floor = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM UserCalendarRowOrders") or 0
            order0 = page.evaluate("() => Array.from(document.querySelectorAll('.excel-calendar tbody tr[data-row-id]')).filter(r => r.style.display !== 'none').map(r => r.getAttribute('data-row-id'))")
            if check(cp, len(order0) >= 2, f"B8 reorder: fewer than two rows ({order0})"):
                grip = page.locator(f'tr[data-row-id="{order0[0]}"] .excel-calendar__row-grip').first
                grip.focus()
                with ui.wait_response(page, "/Api/Calendar/SaveRowOrder", method="POST", status=200):
                    page.keyboard.press("Alt+ArrowDown")
                order1 = page.evaluate("() => Array.from(document.querySelectorAll('.excel-calendar tbody tr[data-row-id]')).filter(r => r.style.display !== 'none').map(r => r.getAttribute('data-row-id'))")
                check(cp, order1[:2] == [order0[1], order0[0]], f"B8 reorder: Alt+ArrowDown did not swap the first two rows: {order0[:3]} -> {order1[:3]}")
                page.locator(f'tr[data-row-id="{order0[0]}"] .excel-calendar__row-grip').first.focus()
                with ui.wait_response(page, "/Api/Calendar/SaveRowOrder", method="POST", status=200):
                    page.keyboard.press("Alt+ArrowUp")
                order2 = page.evaluate("() => Array.from(document.querySelectorAll('.excel-calendar tbody tr[data-row-id]')).filter(r => r.style.display !== 'none').map(r => r.getAttribute('data-row-id'))")
                check(cp, order2[:2] == order0[:2], f"B8 reorder: Alt+ArrowUp did not put the rows back: {order2[:3]}")
                check(cp, not self.popover_open(page), "B8 reorder: a popover opened")
        with Section(cp, "B8/reorder-drag"):
            # the same reorder by a REAL pointer drag of the row grip (HTML5 drag and drop: dragstart on the grip, dragover on the other row, drop saves)
            self.open_view("moladmin_oren", "shift")
            order0 = page.evaluate(ROWS_JS)
            if check(cp, len(order0) >= 2, f"B8 drag: fewer than two rows ({order0})"):
                mark = len(self.requests)

                def stored():
                    """{RowId: SortOrder} of this user's rows of the run (the keyboard reorder above already stored the rows: the drag UPDATES them, so a row COUNT would not show it)."""
                    return {x["RowId"]: x["SortOrder"] for x in db.q("SELECT RowId, SortOrder FROM UserCalendarRowOrders WHERE UserId = ? AND Id > ?", (self.creator, self.row_order_floor))}

                s0 = stored()

                def drag(src, dst, below):
                    grip = page.locator(f'tr[data-row-id="{src}"] .excel-calendar__row-grip').first
                    target = page.locator(f'tr[data-row-id="{dst}"]').first
                    target.scroll_into_view_if_needed()
                    box = target.bounding_box()
                    with ui.wait_response(page, "/Api/Calendar/SaveRowOrder", method="POST", status=200):
                        grip.drag_to(target, target_position={"x": min(60, box["width"] / 2), "y": box["height"] * (0.85 if below else 0.15)})

                drag(order0[0], order0[1], below=True)
                order1 = page.evaluate(ROWS_JS)
                check(cp, order1[:2] == [order0[1], order0[0]], f"B8 drag: the pointer drag of the first row's grip onto the lower half of the second did not swap them: {order0[:3]} -> {order1[:3]}")
                s1 = stored()
                a, b = order0[0], order0[1]
                if check(cp, a in s1 and b in s1, f"B8 drag: the stored rows do not hold both dragged rows ({sorted(s1)[:6]})"):
                    check(cp, s1[b] < s1[a], f"B8 drag: SaveRowOrder answered 200 but the stored SortOrder of {b} ({s1[b]}) is not below that of {a} ({s1[a]})")
                drag(order0[0], order0[1], below=False)           # the moved row (second now) back onto the upper half of the first
                order2 = page.evaluate(ROWS_JS)
                check(cp, order2[:2] == order0[:2], f"B8 drag: dragging back did not restore the order: {order0[:3]} -> {order2[:3]}")
                s2 = stored()
                if a in s2 and b in s2:
                    check(cp, s2[a] < s2[b], f"B8 drag: after dragging back the stored SortOrder of {a} ({s2[a]}) is not below that of {b} ({s2[b]})")
                check(cp, not self.popover_open(page) and not self.details_requests_since(mark), f"B8 drag: a drag opened a popover / sent {self.details_requests_since(mark)}")
                self.evidence["observations"].append({"pointerDrag": {"rows": order0[:2], "swapped": order1[:2], "restored": order2[:2], "stored": {"before": s0, "swapped": s1, "restored": s2}}})

    # ---- B10: the focus rule against real presses and a real refresh --------------------------------------------------------------
    def b10(self):
        """EVT-04-FX (R121, R124): the keyboard focus after real presses and a real in-place refresh.  Needs writes (Quick Entry mode, the refresh's own write), so it runs
        after the read-only window."""
        cp = self.problems["B10"]
        i, d = self.ids, self.w.d
        row = f"user-{self.dana}"
        page = self.page("moladmin_oren")
        f_id, g_id = str(self.rows["F"]["assignment"]), str(self.rows["G"]["assignment"])

        with Section(cp, "B10/second-opener"):
            # chip A open, a real press on chip B, Escape: the focus is on B, A has no tabindex left, no focus ring flashed on A
            self.open_view("moladmin_oren", "user")
            f_chip = self.find_chip(page, row, d(2), lambda c: c["assignmentId"] == f_id)
            g_chip = self.find_chip(page, row, d(4), lambda c: c["assignmentId"] == g_id)
            if check(cp, f_chip is not None and g_chip is not None, "B10 second opener: the F / G shift chips are missing on By Person"):
                sel_f, sel_g = self.chip_sel(row, d(2)), self.chip_sel(row, d(4))
                self.open_details(page, row, d(2), f_chip["i"])
                page.evaluate(FOCUS_LOG_JS)
                got = self.open_details(page, row, d(4), g_chip["i"])
                check(cp, ((got["json"] or {}).get("items") or [{}])[0].get("id") == self.rows["G"]["assignment"], "B10 second opener: the popover after the second press is not about chip B")
                log = page.evaluate("() => window.__qaFocusLog")
                self.evidence["observations"].append({"secondOpenerFocusLog": log})
                ring = [e for e in log if e["id"] == f_id and e["focusVisible"]]
                check(cp, not ring, f"B10 second opener: a focus ring (focus-visible) appeared on chip A while chip B was pressed: {ring}")
                page.keyboard.press("Escape")
                self.wait_closed(page)
                self.settle_frames(page)
                facts = self.focus_checks(cp, "B10 second opener / Escape (the focus belongs to chip B)", page, sel_g, g_chip["i"])
                st_f = self.focus_state(page, sel_f, f_chip["i"])
                check(cp, st_f["tabindex"] is None and not st_f["onChip"], f"B10 second opener: chip A kept tabindex={st_f['tabindex']!r} / the focus after chip B was pressed and closed")
                looks = page.evaluate("""([sel, i]) => { const c = document.querySelectorAll(sel)[i], cs = getComputedStyle(c);
                    return { focusVisible: c.matches(':focus-visible'), outlineStyle: cs.outlineStyle, outlineWidth: cs.outlineWidth, outlineColor: cs.outlineColor }; }""", [sel_g, g_chip["i"]])
                self.evidence["observations"].append({"focusedChipLooks": {"en": looks, "focusChecks": facts}})
                for theme in ("light", "dark"):
                    page.evaluate("(t) => document.documentElement.setAttribute('data-theme', t)", theme)
                    page.locator(ui.cell_selector(row, d(4))).screenshot(path=os.path.join(common.evid_dir(), f"evt04_B10_focused_chip_{theme}.png"))
                page.evaluate("() => document.documentElement.setAttribute('data-theme', 'light')")
                self.leave_chip(cp, "B10 second opener", page, sel_g, g_chip["i"], "tab")

        with Section(cp, "B10/press-on-cell"):
            # a press on a grid CELL (a tab stop) keeps the cell (R124); the keyboard then works from the cell
            self.open_view("moladmin_oren", "user")
            f_chip = self.find_chip(page, row, d(2), lambda c: c["assignmentId"] == f_id)
            if check(cp, f_chip is not None, "B10 cell press: the F chip is missing"):
                sel_f = self.chip_sel(row, d(2))
                self.open_details(page, row, d(2), f_chip["i"])
                pt = ui.click_cell_body(page, row, d(5))                 # Dana's d+5 cell holds nothing: a real press on its body
                self.wait_closed(page)
                page.wait_for_function("() => window.CalendarAssignmentDetails.lastFocusReturn() !== null", timeout=5000)
                self.settle_frames(page)
                st = page.evaluate(CELL_FOCUS_JS, [row, d(5)])
                self.evidence["observations"].append({"cellPress": {"point": {k: pt.get(k) for k in ("x", "y")}, **st}})
                check(cp, st["inCell"], f"B10 cell press: after a press on the cell the focus is on {st['active']}, not in the pressed cell - the module took the focus from the control the user chose")
                check(cp, st["lastReturn"] == "kept", f"B10 cell press: lastFocusReturn() is {st['lastReturn']!r}, expected 'kept' (a press on a focusable element keeps it, R124)")
                st_f = self.focus_state(page, sel_f, f_chip["i"])
                check(cp, not st_f["onChip"] and st_f["tabindex"] is None, f"B10 cell press: the opener chip holds the focus / a tabindex ({st_f['tabindex']!r}) after the user pressed the cell")
                if st["isCell"]:
                    page.keyboard.press("ArrowRight")
                    try:
                        page.wait_for_function("([row, date]) => { const a = document.activeElement; return !!a && a.classList && a.classList.contains('excel-calendar__cell') && a.getAttribute('data-row-id') === row && a.getAttribute('data-date') === date; }",
                                               arg=[row, d(6)], timeout=5000)
                    except Exception:  # noqa: BLE001 - recorded below with what has the focus
                        cp.append(f"B10 cell press: ArrowRight on the focused cell did not move the focus to the next day's cell (focus: {page.evaluate(CELL_FOCUS_JS, [row, d(6)])['active']})")
                else:
                    cp.append(f"B10 cell press: the focus is inside the cell but not on the cell itself ({st['active']}), so the arrow-key check could not run")

        with Section(cp, "B10/press-on-quick-entry-input"):
            # Quick Entry on: a press on an empty cell opens its input, which takes the focus and keeps it; typing works
            self.open_view("moladmin_oren", "user")
            how = self.qe_enter(page)
            try:
                f_chip = self.find_chip(page, row, d(2), lambda c: c["assignmentId"] == f_id)
                if check(cp, how is not None and f_chip is not None, f"B10 Quick Entry: Quick Entry could not be entered ({how}) or the F chip is missing"):
                    self.evidence["observations"].append({"quickEntryVia": how})
                    sel_f = self.chip_sel(row, d(2))
                    opened_by = "press"
                    try:
                        self.open_details(page, row, d(2), f_chip["i"])
                    except Exception as ex:  # noqa: BLE001 - recorded; the press under test is the OUTSIDE press, so the popover is opened through the module's own API
                        opened_by = f"api ({type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:120]})"
                        page.evaluate("([sel, i]) => window.CalendarAssignmentDetails.open(document.querySelectorAll(sel)[i])", [sel_f, f_chip["i"]])
                        page.wait_for_selector(".assignment-details")
                    self.evidence["observations"].append({"quickEntryPopoverOpenedBy": opened_by})
                    ui.click_cell_body(page, row, d(5))
                    self.wait_closed(page)
                    page.wait_for_selector("input.quick-entry-input", state="visible", timeout=5000)
                    page.wait_for_function("() => window.CalendarAssignmentDetails.lastFocusReturn() !== null", timeout=5000)
                    self.settle_frames(page)
                    st = page.evaluate("() => { const a = document.activeElement, api = window.CalendarAssignmentDetails; return { onInput: !!a && a.matches('input.quick-entry-input'), active: a ? a.tagName + '.' + (a.className || '').toString().slice(0, 50) : null, lastReturn: api.lastFocusReturn() }; }")
                    check(cp, st["onInput"], f"B10 Quick Entry: after a press on an empty cell the focus is on {st['active']}, not on the Quick Entry input it opened")
                    check(cp, st["lastReturn"] == "kept", f"B10 Quick Entry: lastFocusReturn() is {st['lastReturn']!r}, expected 'kept'")
                    typed = "qa"
                    page.keyboard.type(typed)
                    value = page.evaluate("() => (document.querySelector('input.quick-entry-input') || {}).value")
                    check(cp, value == typed, f"B10 Quick Entry: typed {typed!r} but the input holds {value!r}")
                    page.keyboard.press("Escape")                                   # abandons the entry: nothing is committed
                    check(cp, not self.popover_open(page), "B10 Quick Entry: a popover is open after the entry was abandoned")
            finally:
                self.qe_leave(page, how)

        with Section(cp, "B10/real-refresh"):
            # a REAL in-place refresh with the popover open: another write's realtime echo replaces the grid (the old chip is detached): the focus goes to the NEW chip of the same cell
            self.open_view("moladmin_oren", "shift")
            row_s = f"shift-{i.st_morning}"
            chip = self.find_chip(page, row_s, d(2), lambda c: c["assignmentId"] == f_id)
            if check(cp, chip is not None, "B10 refresh: the F chip is missing on By Shift"):
                sel = self.chip_sel(row_s, d(2))
                self.open_details(page, row_s, d(2), chip["i"])
                page.evaluate(REFRESH_SAMPLE_JS, [sel, chip["i"]])
                before = page.evaluate("() => window.__qaRefreshes")
                # the other write: a second person on the Afternoon shift of d+1 through the app's own endpoint (registered for cleanup at once)
                res = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": i.st_afternoon, "date": d(1), "userId": i.subject2})
                row_t = db.q("SELECT a.Id AS assignment, a.ShiftInstanceId AS instance FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId "
                             "WHERE a.UserId = ? AND si.ShiftTypeId = ? AND si.WorkDate = ?", (i.subject2, i.st_afternoon, d(1)))
                if len(row_t) == 1:
                    self.rows["T"] = {"assignment": row_t[0]["assignment"], "instance": row_t[0]["instance"], "shiftType": i.st_afternoon}
                if check(cp, res["status"] == 200 and len(row_t) == 1, f"B10 refresh: the write that should trigger the refresh failed: {res}, rows {row_t}"):
                    try:
                        page.wait_for_function("(n) => window.__qaRefreshes > n", arg=before, timeout=20000)
                    except Exception:  # noqa: BLE001 - no realtime echo: the check cannot be made, which fails it (a vacuous pass is not acceptable)
                        cp.append("B10 refresh: no in-place grid refresh arrived within 20 s of the other write - the focus check on a real refresh could not run")
                    else:
                        self.wait_closed(page)
                        self.settle_frames(page)
                        samples = page.evaluate("() => window.__qaRefreshSamples")
                        self.evidence["observations"].append({"realRefreshSamples": samples})
                        if check(cp, samples, "B10 refresh: the sampler saw no refresh event"):
                            first = samples[0]
                            check(cp, first["onNewChipOfSameCell"] and not first["isOldElement"], f"B10 refresh: right after the module handled the refresh the focus is on {first['active']} (old chip still in page: {first['oldStillInPage']}), not the new chip of the same cell")
                            check(cp, first["lastReturn"] == "chip", f"B10 refresh: lastFocusReturn() is {first['lastReturn']!r}, expected 'chip' (the new element of the same cell)")
                            check(cp, first["tabindex"] in ("-1", "0"), f"B10 refresh: the new chip carries tabindex={first['tabindex']!r}, expected the temporary -1 (or, since UI-05, the cell's tab stop 0)")
                            check(cp, not first["popover"], "B10 refresh: the popover is still open after the grid was replaced")
                        # a trailing refresh (the page coalesces two) puts the focus on the CELL (inline-edit restores a focused cell): recorded, not asserted
                        self.grid_quiet(page, 1500)
                        self.evidence["observations"].append({"afterQuiet": page.evaluate("() => { const a = document.activeElement; return a ? a.tagName + '.' + (a.className || '').toString().slice(0, 50) : null; }")})

        with Section(cp, "B10/served-script"):
            # the script that RUNS is the served, minified one (JS is minified when served): it carries the focus API and is not the source
            served = ui.served_text(SCRIPT)
            with open(os.path.join(common.WORKTREE_DIR, "wwwroot", "js", "calendar-assignment-details.js"), encoding="utf-8-sig") as fh:
                source = fh.read()
            missing = [lit for lit in ("lastFocusReturn", "tabindex", "blur") if lit not in served]
            check(cp, not missing, f"B10 served script: {SCRIPT} lacks {missing} - a build without the EVT-04-FX focus return")
            check(cp, served != source and len(served) < 0.7 * len(source), f"B10 served script: the served file ({len(served)} chars) is not a minified form of the source ({len(source)} chars)")
            api = page.evaluate("() => typeof (window.CalendarAssignmentDetails || {}).lastFocusReturn")
            check(cp, api == "function", f"B10 served script: window.CalendarAssignmentDetails.lastFocusReturn is {api!r}")
            self.evidence.setdefault("servedCode", {})["focusApi"] = {"servedChars": len(served), "sourceChars": len(source), "missing": missing}

    def b9(self, before, after):
        cp = self.problems["B9"]
        diff = db.diff_digests(before, after)
        check(cp, not diff, f"B9: the read-only views and clicks changed rows: {diff}")
        check(cp, not self.page_errors, f"B9: uncaught page errors: {self.page_errors[:5]}")
        check(cp, not self.dialogs, f"B9: native dialogs opened: {self.dialogs[:5]}")
        self.evidence["digestDiff"] = diff
        self.evidence["consoleErrors"] = self.console_errors[:30]


TABLES = ["Chores", "OnDuties", "ShiftAssignments", "ShiftInstances"]


def counts():
    return {t: db.count(t) for t in TABLES + ["ChoreTypes", "UserCalendarRowOrders", "ShiftTabShiftTypes", "UserCalendarModePreferences"] if has_table(t)}


def run(ctx):
    r = Run(ctx)
    evidence = r.evidence
    r.initial_switch = r.switch_row()
    r.switch_on = bool(r.initial_switch)
    evidence["initialSwitch"] = r.initial_switch
    counts_start = counts()
    leftovers, counts_after, before, after = None, None, None, None
    try:
        with Section(r.problems["setup"], "setup/fixtures"):
            if r.initial_switch:
                r.set_switch(False)
            r.product_flow()
            r.insert_fixtures()
            r.second = make_second_tenant.ensure_second_tenant(ctx.browser)
            evidence["secondTenant"] = {k: v for k, v in r.second.items() if k in ("created", "projectId", "moleculeId")}
        if len(r.rows) != 7:
            raise AssertionError(f"only {len(r.rows)} of 7 fixtures were written: {sorted(r.rows)}; setup problems: {r.problems['setup']}")
        # --- switch OFF = today (the instance starts dark) ---
        r.case = "B1"
        r.b1("off")
        # --- switch ON: the reads ---
        r.set_switch(True)
        before = db.table_digests(TABLES)
        r.case = "B2"
        r.b2()
        r.case = "B3"
        r.b3()
        r.b3_replace()
        r.case = "B4"
        r.b4()
        r.case = "B4b"
        r.b4b()
        r.case = "B5"
        r.b5()
        r.case = "B6"
        r.b6()
        r.case = "B7"
        r.b7()
        after = db.table_digests(TABLES)
        # --- switch ON: the writes of the regression checks and of the focus checks ---
        r.case = "B8"
        r.b8()
        r.case = "B4b"
        r.b4b_control()
        r.case = "B10"
        r.b10()
        # --- switch OFF again: live, no restart ---
        r.set_switch(False)
        r.case = "B1"
        r.b1("off2")
    finally:
        try:
            if r.switch_row() != r.initial_switch and r.initial_switch is not None:
                r.set_switch(bool(r.initial_switch))
        except Exception as ex:  # noqa: BLE001 - recorded: the run must still clean its fixtures
            evidence["observations"].append({"switchRestoreFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
            ctx.notes.append(f"the switch was not put back to {r.initial_switch}: {type(ex).__name__}")
        leftovers = r.remove_fixtures()
        counts_after = counts()
        evidence["cleanup"] = leftovers
        evidence["finalSwitch"] = r.switch_row()

    if before is not None and after is not None:
        r.b9(before, after)
    else:
        r.problems["B9"].append("B9: the run did not reach the end of its reads - no digest comparison")
    check(r.problems["B9"], counts_start == counts_after, f"B9: row counts moved around the run (fixtures included): {counts_start} -> {counts_after}")
    evidence["rowCounts"] = {"start": counts_start, "end": counts_after}
    evidence["limits"]["rowGripDrag"] = "row grips: tested by a real pointer drag and by Alt+Arrow (B8); the category grips (group headers) are not exercised"
    r.retry_report(r.problems)
    cases = {}
    for case, probs in r.problems.items():
        cases[case] = {"result": "PASS" if not probs else "FAIL", "problems": probs}
    evidence["cases"] = cases
    problems = [p for probs in r.problems.values() for p in probs]
    if any(v for v in leftovers.values()):
        problems.append(f"cleanup left fixtures behind: {leftovers}")
    if r.switch_row() != r.initial_switch:
        problems.append(f"the switch is {r.switch_row()}, it was {r.initial_switch} when the run started")
    evidence["problems"] = problems
    ctx.save("evidence", evidence)
    ctx.save("views", evidence["views"])
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    assert not problems, f"{len(problems)} problem(s) on build {sha} (cases: " + ", ".join(f"{c}={v['result']}" for c, v in cases.items()) + "):\n  - " + "\n  - ".join(problems[:80])
    return {"build": sha, "cases": {c: v["result"] for c, v in cases.items()}, "cleanup": leftovers}
