"""EVT-04 phase B (D14, D43, AC 22, NT-24): the read-only assignment details of shift, chore and duty chips.

Switch ``FF_CALENDAR_ANNOTATIONS`` ON: the body of a chip that says what it is (``data-details-type`` + ``data-details-id``, written by the grid only with
the switch on) opens a read-only popover from ``GET /Api/Calendar/Annotations/AssignmentDetails`` with the chip's title, type, date, times, assignee,
trainee and the assignment-specific note AS TEXT.  Switch OFF: no ``data-details-*`` / ``data-annotation*`` attribute, no script, no popover, the
endpoint answers 404 (a malformed request included).  So this test must be RED on a build before EVT-04 (``run_isolated.ps1 -Build 5816d0f``: the
switch changes nothing there) and GREEN on the head; it runs on the ISOLATED instance and its database only.

The page plumbing, the popover reader, the closing mechanics and the write-regression flows (x, trainee, Quick Entry) are shared with EVT-02 in ``evt_details_kit``.
Findings that are NOT test failures are RECORDED in the evidence (``findings``): ``FOCUS-RETURN`` (focus lands on the body, not the chip, after Escape / the close
button - EVT-04 review M-1; ``--arg strict_focus=1`` makes it fail) and ``NAME-COLLAPSED`` (a By Person chip that carries an assignment note squeezes the shift name
to 0 px - CSS older than EVT-04).

Chips that are NOT covered here on purpose: the overlay (Id 0) context badges of Shifts By Person / Chores (EVT-02's identity; ``test_evt_02_context_badges``
covers them); Overview and Team chips (OV-01 / TM-01).  Known limits that are NOT tested as failures (deferred by the task, recorded in the evidence under
``limits``): a chip is not a keyboard tab stop, and on a touch device the bottom sheet captures cell taps before the popover can open.

People: Dana (``alhut1_tzafona``, desk 1 Tzafona, molecule 1 "Oren", Alhut) is the subject; ``moladmin_oren`` (molecule admin) edits and reads;
``emp_tz_alhut`` (Employee, same desk, no grants) is the read-only viewer; ``bv2.manager@test`` (Project 2, ``fixtures/make_second_tenant.py``) is the
outsider; ``kabar_hir`` (he-IL, RTL) reads the Hebrew view.

Fixtures (every row carries the run label ``QA-evt04-<run id>``; dates relative to the first clean week ``db.clean_window``, ``d+n`` = ``n`` days after its
Sunday; product rows through the app's own endpoints, the rest through ``db.fixture_write``):

  D   chore   Dana d+1  typed (QA chore type "Kitchen"), notes with a line break + Hebrew, 18:30-20:00 (QuickAddChore; the times by labelled UPDATE)
  F   shift   Dana d+2  MORNING (AssignEmployee); its assignment note ``F`` (labelled UPDATE; the By Person sub-label)
  E   duty    Dana d+3  Hakam, notes ``<b>``, ``<script>``, ``&`` and quotes (OnDuties INSERT; the note has no product path with a chip)
  G   shift   Dana d+4  AFTERNOON (AssignEmployee), later the trainee ``+`` target
  R   shift   Dana d+0  MORNING (AssignEmployee; no rest conflict with F), the x target (ClearAssignment keeps the row, its ``UserId`` becomes NULL)
  D2  chore   Dana d+6  untyped, no notes (QuickAddChore): the "No note" state
  X   chore   Dana d+0  created and canceled again through DeleteChore: a canceled row (404)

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
                            no-store``, the exact contract fields equal to the database; "No note" for a chore without notes.  Escape, the close button and a
                            click outside close it (focus returns to the chip on Escape and close); a second chip replaces the first; nothing is written.
  B4  Endpoint, ON.         The (type, user, date) form of the overlay chips (shift on Chores, chore and duty on Shifts By Person) returns the cell's items;
                            a person who is not a row of the level, a wrong calendar kind and a wrong scope are 404.
  B5  NT-72 probes.         Another molecule / another Project / a nonexistent scope, a canceled row, a nonexistent id and the wrong calendar kind answer the
                            SAME 404 (status, content type, body); malformed requests (type, selector, id, date, scope spelling) are 400 with the error code;
                            ``Cache-Control: no-store`` on 200; an anonymous caller gets no data.
  B6  Personas.             ``emp_tz_alhut`` opens the same details exactly when the calendar view itself is open to him; the Project 2 manager gets the same 404 as for a
                            nonexistent scope.
  B7  Hebrew / RTL.         ``kabar_hir`` (he-IL): the popover is a Hebrew dialog (resx strings), anchored to the chip's RIGHT edge, inside the viewport, the
                            Hebrew note reads in its own direction.
  B8  Regression.           The x removes a shift, the trainee ``+`` adds a trainee, the trainee x removes it, a row reorder (Alt+Arrow) saves and puts back, Quick
                            Entry still opens on an empty cell, a click on any of these opens no popover and sends no details request; a ghost chip opens nothing.
  B9  Read-only.            Digests of ``Chores``, ``OnDuties``, ``ShiftAssignments`` and ``ShiftInstances`` are identical before the first and after the last READ
                            (B2..B7); no native dialog and no uncaught page error on any view.

The switch is flipped through the Owner page (``set_switch.set_flag``); the initial state is put back at the end.  Every fixture row is removed again (the
app's own ClearAssignment / DeleteChore first, then labelled ``db.fixture_write`` deletes); the run fails when a row is left or a table count differs from
where it started.  Evidence (``test_evt_04_assignment_details_evidence.json``, ``..._views.json``, the screenshots): no password, token or key is on any page.

Opt-in (``DEFAULT = False``): ``run_e2e.py --only "evt_04*"``.
"""
import common
import db
import scn
import ui
from evt_details_kit import (CONTRACT_KEYS, CONTRACT_REQUIRED, ENDPOINT, HOSTILE_NOTE, DetailsRun, anonymous_get, has_table, norm, now_text, resx)
from fixtures import make_second_tenant
from probe_kit import Section, check, has_hebrew

TAGS = ("evt-04", "nt-24", "ac-22", "details")
DEFAULT = False


class Run(DetailsRun):
    def __init__(self, ctx):
        super().__init__(ctx, "evt04", "evt04")
        self.trainee = db.user_id("trainee_alhut")
        self.problems = {c: [] for c in ("B1", "B2", "B3", "B4", "B5", "B6", "B7", "B8", "B9", "setup")}
        self.rows = {}                       # fixture key -> {"chore": id} | {"assignment": id, "instance": id} | {"duty": id}
        self.qa_type = None
        self.titles = {k: f"{self.label}-{k}" for k in ("D", "D2", "X")}
        self.notes = {"D": f"{self.label} D note line 1\nline 2 שלום", "F": f"{self.label} F assignment note 'q' \"dq\" שלום",
                      "E": f"{self.label} {HOSTILE_NOTE}"}
        self.row_order_floor = None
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

    def insert_fixtures(self):
        c = self.rows["D"]["chore"]
        db.fixture_write("UPDATE Chores SET StartTime = '18:30:00', EndTime = '20:00:00' WHERE Id = ? AND Title = ?", (c, self.titles["D"]), label=self.label)
        a = self.rows["F"]["assignment"]
        db.fixture_write("UPDATE ShiftAssignments SET Note = ? WHERE Id = ?", (self.notes["F"], a), label=self.label)
        _, duty = db.fixture_write(
            "INSERT INTO OnDuties (UserId, Date, Type, Notes, CreatedBy, CreatedAt) VALUES (?, ?, 0, ?, ?, ?)",
            (self.dana, self.w.d(3), self.notes["E"], self.creator, now_text()), label=self.label)
        self.rows["E"] = {"duty": duty}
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
        self.evidence["cleanupAnswers"] = answers
        return {"chores": db.count("Chores", "Title LIKE ?", (f"{self.label}%",)),
                "duties": db.count("OnDuties", "Notes LIKE ?", (f"{self.label}%",)),
                "assignments": db.count("ShiftAssignments", "Note LIKE ?", (f"{self.label}%",)) + sum(
                    db.count("ShiftAssignments", "Id = ?", (r["assignment"],)) for r in self.rows.values() if "assignment" in r),
                "instances": sum(db.count("ShiftInstances", "Id = ?", (r["instance"],)) for r in self.rows.values() if "instance" in r),
                "choreTypes": db.count("ChoreTypes", "Name LIKE ?", (f"{self.label}%",)),
                "tabShiftTypes": db.count("ShiftTabShiftTypes", "ShiftTabId = ? AND ShiftTypeId = ?", self.tab_type_row) if self.tab_type_row else 0,
                "rowOrders": db.count("UserCalendarRowOrders", "UserId = ? AND Id > ?", (self.creator, self.row_order_floor)) if self.row_order_floor is not None else 0,
                "modePreferences": db.count("UserCalendarModePreferences", "UserId = ? AND Id > ?", (self.creator, self.mode_floor)) if self.mode_floor is not None else 0}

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
                if not clamped:
                    check(cp, abs(r["right"] - chip_rect["right"]) <= 2, f"B7 {label}: RTL placement: popover right edge {r['right']:.1f} vs chip right edge {chip_rect['right']:.1f} (the start edge of an RTL page is the right one)")
                check(cp, not pop["docOverflowX"], f"B7 {label}: the popover made the page scroll sideways")
                if dtype == "shift":
                    check(cp, has_hebrew(ui_item["title"]) or has_hebrew(self.dana_name), f"B7 {label}: no Hebrew in the title/assignee: {ui_item['title']!r}")
                    check(cp, has_hebrew(ui_item["note"]) and ui_item["noteDir"] == "auto", f"B7 {label}: the Hebrew note {ui_item['note']!r} / dir {ui_item['noteDir']!r}")
                self.shot(page, f"B7_{view}_popover_he")
                page.keyboard.press("Escape")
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
                if chip_rect["left"] + r["width"] <= vp["w"] - 8:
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
        r.b1("off")
        # --- switch ON: the reads ---
        r.set_switch(True)
        before = db.table_digests(TABLES)
        r.b2()
        r.b3()
        r.b3_replace()
        r.b4()
        r.b5()
        r.b6()
        r.b7()
        after = db.table_digests(TABLES)
        # --- switch ON: the writes of the regression checks ---
        r.b8()
        # --- switch OFF again: live, no restart ---
        r.set_switch(False)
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
