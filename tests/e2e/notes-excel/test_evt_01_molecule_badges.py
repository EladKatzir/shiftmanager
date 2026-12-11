"""EVT-01 phase B (D27, D29, AC 9 molecule clause): the cross-calendar badges stay within the molecule.

Switch ``FF_CALENDAR_ANNOTATIONS`` ON: the badges a molecule's calendars show for its people - the chore chips of Shifts By Person and the
"other shifts" commitment chips of Chores (and the ``overlays`` of ``/Api/Calendar/GetShiftsData``) - hold only what belongs to THAT molecule:
a chore stamped for it (a legacy chore without molecule: resolved through its desk), a shift of one of its shift types or of an area shift
type of its area.  A chore stamped for another molecule, a legacy chore of another molecule's desk (or of a desk without molecule) and a
shift of another molecule's shift type are NOT badges there ("no automatic regular-assignment badge in unrelated Molecule N").  Switch OFF:
today's overlays, every chore and every shift of the people.  So this test must be RED on a build before EVT-01
(``run_isolated.ps1 -Build a423979``: the out-of-molecule badges are visible with the switch on) and GREEN on the head; it runs on the
ISOLATED instance and its database only.

People: Dana (``alhut1_tzafona``, desk 1 Tzafona, molecule 1 "Oren", Alhut) is a row of molecule 1; Hit (``emp_hit_alhut``, desk 6 Hitazmut,
molecule 2 "Ella", Alhut) is a row of molecule 2.  The roster of every badge is the HOME-desk roster (02 section 2.3), which EVT-01 leaves alone.
Viewers: ``moladmin_oren`` (molecule 1) and ``moladmin_ella`` (molecule 2).

Fixtures (every row carries the run label ``QA-evt01-<run id>`` in ``Title`` / ``Name`` / ``Note`` / ``NameEn``; dates relative to the first clean
week ``db.clean_window``, ``d+n`` = ``n`` days after its Sunday; written with ``db.fixture_write``, except the two molecule-1 controls that go
through the app's own endpoints ``QuickAddChore`` and ``AssignEmployee``).  ``on`` / ``off`` = shown as a badge of the person's molecule with the
switch on / off:

  chores  Dana  m1           d+1  stamped molecule 1, desk 1 (QuickAddChore)               on  off      the happy path
                m2           d+2  stamped molecule 2, desk 1                                -   off      another molecule's chore (a multi-desk
                                                                                                         member's chore: on neither calendar)
                legacy-own   d+3  NO molecule, desk 1 (a molecule 1 desk)                   on  off      legacy: resolved through its desk
                legacy-m2    d+4  NO molecule, desk 6 (a molecule 2 desk)                   -   off      legacy of another molecule's desk
                legacy-nomol d+5  NO molecule, a desk that belongs to no molecule           -   off      legacy of a desk without molecule
          Hit   ella         d+1  stamped molecule 2, desk 6                                on  off      the happy path on molecule 2
                hit-m1       d+2  stamped molecule 1, desk 6                                -   off      the same, the other way round
  shifts  Dana  morning      d+1  molecule 1 MORNING (AssignEmployee)                       on  off
                area         d+4  an AREA shift type of the molecules' area (fixture type)  on  off      area types still badge
                m2-night     d+6  molecule 2 NIGHT                                          -   off
          Hit   m2-morning   d+1  molecule 2 MORNING                                        on  off
                area         d+4  the same area shift type                                  on  off      every molecule of the area
                m1-afternoon d+3  molecule 1 AFTERNOON                                      -   off

Cases (every case is its own section list: a failing or crashing section is RECORDED and the run continues, so a RED run lists everything that is
wrong; a harness safety refusal, ``common.ConfigError``, aborts the run).  The problem messages carry the case id.

  A1  AC 9, switch ON.     ``moladmin_oren`` on Shifts By Person of molecule 1: Dana's chore chips are m1 (d+1) and legacy-own (d+3) - read-only (Id 0,
                           no remove control) - and NOT m2, legacy-m2, legacy-nomol.
  A2  AC 9, switch ON.     ``moladmin_oren`` on Chores of molecule 1 (read-only context chips) and on ``GetShiftsData`` of molecule 1: Dana's other shifts are
                           the Morning shift (d+1) and the area shift (d+4), NOT the molecule 2 NIGHT shift (d+6); the chore items of the API are
                           the same set as the By Person chips.
  A3  AC 9, switch ON.     ``moladmin_ella`` on molecule 2 (By Person, ``GetShiftsData``): Hit's chip ella and Hit's molecule 2 and area shifts show, Hit's
                           molecule 1 chore (hit-m1) and molecule 1 AFTERNOON shift do not.  Dana is no row of molecule 2 and Hit none of molecule 1: Dana's
                           molecule 2 chore is on NEITHER calendar (the accepted home-desk-roster limitation, see the review's release note).
  A4  Switch OFF = today.  The same views: every chore and every shift of both people shows on the home molecule's views (and still on no other).  The
                           Chores page's own chore chips are the same set with the switch on and off.  Switch ON again restores A1.
  A5  Regression.          Digests of ``Chores``, ``ShiftInstances`` and ``ShiftAssignments`` are identical before the first and after the last view (the
                           badge path writes nothing); no native dialog and no uncaught page error on any view.

The switch is flipped through the Owner page (``set_switch.set_flag``), so each flip is the real thing; the initial state is put back at the end.
Every fixture row is removed again (the app's own ClearAssignment / DeleteChore first for the two it created, then labelled ``db.fixture_write``
deletes); the run fails when a row is left or a table count differs from where it started.  Evidence
(``test_evt_01_molecule_badges_evidence.json``, ``..._views.json``, the screenshots): no password, token or key is on any page it captures.

Opt-in (``DEFAULT = False``): ``run_e2e.py --only "evt_01*"``.
"""
import datetime
import os

import common
import db
import scn
import set_switch
import ui
from probe_kit import Section, check

TAGS = ("evt-01", "ac-9", "badges", "projection")
DEFAULT = False

FLAG = "FF_CALENDAR_ANNOTATIONS"
DAYS = list(range(0, 7))          # the visible week: Sunday d+0 .. Saturday d+6

# every chip of the cells of the given people, with what tells an overlay chip from a real one
GRID_JS = r"""([users, dates]) => {
  const out = {};
  for (const u of users) {
    const rows = document.querySelectorAll('tr[data-row-id="user-' + u + '"]');
    const cells = {};
    for (const d of dates) {
      cells[d] = Array.from(document.querySelectorAll('.excel-calendar__cell[data-row-id="user-' + u + '"][data-date="' + d + '"]')).map(c => ({
        chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({
          text: ((a.querySelector('.excel-calendar__assignment-name') || a).textContent || '').replace(/\s+/g, ' ').trim(),
          id: a.dataset.assignmentId || '', role: a.dataset.roleColor || '',
          commitment: a.classList.contains('chip-commitment'), removable: !!a.querySelector('.excel-calendar__remove-btn') }))
      }));
    }
    out[u] = { rows: rows.length, cells: cells };
  }
  return { lang: document.documentElement.lang, dir: document.documentElement.dir, path: location.pathname,
           grid: !!document.querySelector('.excel-calendar'), cellCount: document.querySelectorAll('.excel-calendar__cell').length, users: out };
}"""

JSON_JS = r"""async (url) => {
  const r = await fetch(url, { credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } });
  return { status: r.status, text: await r.text() };
}"""


# ------------------------------------------------------------------------------------------------------------------ the fixture table
def chore(key, who, day, stamp, desk, on, off, product=False):
    return {"kind": "chore", "key": key, "who": who, "day": day, "stamp": stamp, "desk": desk, "on": on, "off": off, "product": product}


def shift(key, who, day, st, desk, on, off, product=False):
    return {"kind": "shift", "key": key, "who": who, "day": day, "st": st, "desk": desk, "on": on, "off": off, "product": product}


FIXTURES = [
    chore("m1", "dana", 1, "mol1", "desk1", True, True, product=True),
    chore("m2", "dana", 2, "mol2", "desk1", False, True),
    chore("legacy-own", "dana", 3, None, "desk1", True, True),
    chore("legacy-m2", "dana", 4, None, "desk6", False, True),
    chore("legacy-nomol", "dana", 5, None, "nomol", False, True),
    chore("ella", "hit", 1, "mol2", "desk6", True, True),
    chore("hit-m1", "hit", 2, "mol1", "desk6", False, True),
    shift("morning", "dana", 1, "m1_morning", "desk1", True, True, product=True),
    shift("area", "dana", 4, "area", "desk1", True, True),
    shift("m2-night", "dana", 6, "m2_night", "desk6", False, True),
    shift("m2-morning", "hit", 1, "m2_morning", "desk6", True, True),
    shift("area-hit", "hit", 4, "area", "desk6", True, True),
    shift("m1-afternoon", "hit", 3, "m1_afternoon", "desk1", False, True),
]


def now_text():
    return datetime.datetime.utcnow().strftime("%Y-%m-%d %H:%M:%S.%f")


# ------------------------------------------------------------------------------------------------------------------ the run
class Run:
    def __init__(self, ctx):
        self.ctx = ctx
        self.ids = scn.Ids()
        i = self.ids
        self.w = db.clean_window(weeks=1)
        self.start, self.end = self.w.d(0), self.w.d(6)
        self.dates = [self.w.d(n) for n in DAYS]
        self.label = db.qa_label("evt01")
        self.who = {"dana": i.subject, "hit": i.other_molecule_user}
        self.home_molecule = {"dana": i.mol, "hit": i.mol2}
        self.desks = {"desk1": i.desk,
                      "desk6": db.scalar("SELECT Id FROM Companies WHERE Name = 'Hitazmut' AND MoleculeId = ?", (i.mol2,)),
                      "nomol": db.scalar("SELECT Id FROM Companies WHERE MoleculeId IS NULL ORDER BY Id LIMIT 1")}
        self.shift_types = {
            "m1_morning": i.st_morning,
            "m1_afternoon": i.st_afternoon,
            "m2_morning": i.st_m2_morning,
            "m2_night": db.scalar("SELECT Id FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId = ? AND Key = 'NIGHT'", (i.mol2, i.jt)),
            "area": None,                                   # the fixture area shift type, created below
        }
        self.molecules = {"mol1": i.mol, "mol2": i.mol2, None: None}
        for name, value in list(self.desks.items()) + [(k, v) for k, v in self.shift_types.items() if k != "area"]:
            if value is None:
                raise RuntimeError(f"the snapshot lacks the '{name}' the fixtures need")
        self.creator = db.user_id("moladmin_oren")
        self.problems = {c: [] for c in ("A1", "A2", "A3", "A4", "A5", "setup")}
        self.evidence = {"build": ctx.cfg.build_sha, "window": self.w.record(), "label": self.label,
                         "desks": dict(self.desks), "molecules": {"mol1": i.mol, "mol2": i.mol2, "area": i.area}, "people": dict(self.who),
                         "switchLog": [], "views": {}, "shots": [], "observations": []}
        self.titles = {f["key"]: f"{self.label}-{f['key']}" for f in FIXTURES if f["kind"] == "chore"}
        self.rows = {}                                      # key -> {"chore": id} or {"instance": id, "assignment": id}
        self.area_type = None
        self.pages, self.views = {}, {}
        self.dialogs, self.page_errors, self.console_errors = [], [], []
        self.switch_on = False

    # ---- the fixture sets -----------------------------------------------------------------------------------
    def fx(self, kind, who=None, shown_with=None):
        """The fixtures of ``kind`` (and person ``who``); ``shown_with`` True / False keeps those that badge with the switch on / off."""
        out = [f for f in FIXTURES if f["kind"] == kind and (who is None or f["who"] == who)]
        if shown_with is not None:
            out = [f for f in out if f["on" if shown_with else "off"]]
        return out

    def expected_titles(self, who, day, on):
        return sorted(self.titles[f["key"]] for f in self.fx("chore", who, on) if f["day"] == day)

    def expected_shift_count(self, who, day, on):
        return sum(1 for f in self.fx("shift", who, on) if f["day"] == day)

    # ---- fixtures -------------------------------------------------------------------------------------------
    def product_flow(self):
        """The molecule 1 controls through the app's own endpoints (as moladmin_oren, from the reload-free Shifts page)."""
        i = self.ids
        page = self.page("moladmin_oren")
        ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0")
        for f in FIXTURES:
            if not f["product"]:
                continue
            day, user = self.w.d(f["day"]), self.who[f["who"]]
            if f["kind"] == "chore":
                res = scn.post_override(page, "/Api/Calendar/QuickAddChore",
                                        {"date": day, "assigneeId": user, "title": self.titles[f["key"]], "moleculeId": i.mol})
                row = db.q("SELECT Id, MoleculeId, CompanyId FROM Chores WHERE Title = ? AND CanceledAt IS NULL", (self.titles[f["key"]],))
                if res["status"] != 200 or len(row) != 1:
                    raise AssertionError(f"QuickAddChore for {f['key']}: {res}, rows {row}")
                self.rows[f["key"]] = {"chore": row[0]["Id"]}
                self.evidence["observations"].append({"productChore": {"key": f["key"], "molecule": row[0]["MoleculeId"], "desk": row[0]["CompanyId"]}})
            else:
                st = self.shift_types[f["st"]]
                res = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": day, "userId": user})
                row = db.q("SELECT a.Id AS assignment, a.ShiftInstanceId AS instance FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId "
                           "WHERE a.UserId = ? AND si.ShiftTypeId = ? AND si.WorkDate = ?", (user, st, day))
                if res["status"] != 200 or len(row) != 1:
                    raise AssertionError(f"AssignEmployee for {f['key']}: {res}, rows {row}")
                self.rows[f["key"]] = {"assignment": row[0]["assignment"], "instance": row[0]["instance"]}

    def insert_fixtures(self):
        """The rest through ``db.fixture_write``: one statement each, the label in a bound parameter."""
        i = self.ids
        _, self.area_type = db.fixture_write(
            "INSERT INTO ShiftTypes (Key, Scope, AreaId, MoleculeId, JobTypeId, Start, End, CountsTowardHourLimits, IsBlocking, RequiresOfficerRank, NameEn) "
            "VALUES (?, 2, ?, NULL, NULL, '09:00', '17:00', 0, 0, 0, ?)",
            (f"{self.label}-AREA", i.area, f"{self.label}-area-type"), label=self.label)
        self.shift_types["area"] = self.area_type
        self.evidence["areaShiftType"] = {"id": self.area_type, "area": i.area, "name": f"{self.label}-area-type"}
        for f in FIXTURES:
            if f["product"]:
                continue
            day, user, desk = self.w.d(f["day"]), self.who[f["who"]], self.desks[f["desk"]]
            if f["kind"] == "chore":
                _, cid = db.fixture_write(
                    "INSERT INTO Chores (CompanyId, MoleculeId, UserId, Date, Title, WeightMinutes, CreatedBy, CreatedAt) VALUES (?, ?, ?, ?, ?, 480, ?, ?)",
                    (desk, self.molecules[f["stamp"]], user, day, self.titles[f["key"]], self.creator, now_text()), label=self.label)
                self.rows[f["key"]] = {"chore": cid}
            else:
                name = f"{self.label}-{f['key']}"
                _, inst = db.fixture_write(
                    "INSERT INTO ShiftInstances (CompanyId, Concurrency, IsDetached, Name, ShiftTypeId, StaffingRequired, UpdatedAt, WorkDate) "
                    "VALUES (?, 0, 0, ?, ?, 1, ?, ?)", (desk, name, self.shift_types[f["st"]], now_text(), day), label=self.label)
                _, asg = db.fixture_write(
                    "INSERT INTO ShiftAssignments (CompanyId, CreatedAt, IsTraineeShift, Note, ShiftInstanceId, UserId) VALUES (?, ?, 0, ?, ?, ?)",
                    (desk, now_text(), name, inst, user), label=self.label)
                self.rows[f["key"]] = {"instance": inst, "assignment": asg}
        self.evidence["fixtures"] = {k: dict(v) for k, v in self.rows.items()}

    def remove_fixtures(self):
        """The app's own endpoints first for what it created, then labelled deletes for everything (FK cascade: an instance takes its slots with it)."""
        answers = []
        mine = {k: v for k, v in self.rows.items() if next(f for f in FIXTURES if f["key"] == k)["product"]}
        if mine:
            try:
                page = self.page("moladmin_oren")
                ui.goto_actor_page(page, "?Mode=user")
                for key, row in mine.items():
                    if "assignment" in row:
                        answers.append({"clear": key, **scn.brief(ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": row["assignment"]}))})
                    if "chore" in row:
                        answers.append({"delete": key, **scn.brief(ui.api_post(page, "/Api/Calendar/DeleteChore", {"id": row["chore"]}))})
            except Exception as ex:  # noqa: BLE001 - recorded: the labelled deletes below still run
                answers.append({"appCleanupFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
        for row in self.rows.values():
            if "chore" in row:
                db.fixture_write("DELETE FROM Chores WHERE Id = ?", (row["chore"],), label=self.label)       # the app cancels a chore, it never deletes the row
            if "instance" in row:
                db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (row["instance"],), label=self.label)
        if self.area_type is not None:
            db.fixture_write("DELETE FROM ShiftTypes WHERE Id = ?", (self.area_type,), label=self.label)
        self.evidence["cleanupAnswers"] = answers
        return {"chores": db.count("Chores", "Title LIKE ?", (f"{self.label}%",)),
                "instances": db.count("ShiftInstances", "Name LIKE ?", (f"{self.label}%",)),
                "assignments": db.count("ShiftAssignments", "Note LIKE ?", (f"{self.label}%",)),
                "areaTypes": db.count("ShiftTypes", "NameEn LIKE ?", (f"{self.label}%",)),
                "instancesInWindow": db.count("ShiftInstances", "WorkDate >= ? AND WorkDate <= ?", (self.start, self.end))}

    # ---- switch ---------------------------------------------------------------------------------------------
    @staticmethod
    def switch_row():
        rows = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
        return None if not rows else bool(rows[0]["IsEnabled"])

    def set_switch(self, on):
        res = set_switch.set_flag(self.ctx.browser, FLAG, on)
        row = self.switch_row()
        self.evidence["switchLog"].append({"want": on, "changed": res["changed"], "dbIsEnabled": row})
        if row != on:
            raise AssertionError(f"SM_DB says {FLAG} IsEnabled={row} after the Owner page saved {on}")
        self.switch_on = on

    # ---- pages ----------------------------------------------------------------------------------------------
    def page(self, persona):
        if persona not in self.pages:
            _, page = self.ctx.login(persona)
            page.on("pageerror", lambda e, p=persona: self.page_errors.append(f"{p}: {common.redact(str(e))[:200]}"))
            page.on("dialog", lambda d, p=persona: (self.dialogs.append(f"{p}: {d.type}: {common.redact(d.message)[:120]}"), d.dismiss()))
            page.on("console", lambda m, p=persona: self.console_errors.append(f"{p}: {common.redact(m.text)[:160]}") if m.type == "error" else None)
            self.pages[persona] = page
        return self.pages[persona]

    def url(self, view):
        s, i = self.start, self.ids
        return {"bp1": f"/Calendar/Shifts?Start={s}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0",
                "bp2": f"/Calendar/Shifts?Start={s}&Mode=user&MoleculeId={i.mol2}&JobTypeId={i.jt}&Tab=0",
                "chores1": f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}"}[view]

    def read(self, persona, view, tag, shot=None, focus=None):
        """Open ``view`` as ``persona`` and read the chips of the cells of both people; ``tag`` names the reading in the evidence.  ``shot`` (a file
        stem) also saves a viewport screenshot with the row of ``focus`` (a person key) scrolled into view."""
        page = self.page(persona)
        ui.goto(page, self.url(view))
        page.wait_for_selector(".excel-calendar__cell", state="attached")
        grid = page.evaluate(GRID_JS, [list(self.who.values()), self.dates])
        grid["persona"], grid["view"], grid["switch"] = persona, view, self.switch_on
        if shot and focus is not None:
            row_id = f"user-{self.who[focus]}"
            state = ui.reveal_row(page, row_id)
            if state == "visible":
                page.locator(f'tr[data-row-id="{row_id}"]').first.scroll_into_view_if_needed()
            path = os.path.join(common.evid_dir(), f"evt01_{shot}.png")
            page.screenshot(path=path)
            self.evidence["shots"].append(os.path.basename(path))
        self.views[tag] = grid
        self.evidence["views"][tag] = {"persona": persona, "view": view, "switch": self.switch_on, "lang": grid["lang"], "cellCount": grid["cellCount"],
                                       "rows": {w: grid["users"][str(u)]["rows"] for w, u in self.who.items()}}
        return grid

    def read_json(self, persona, molecule, tag):
        """``GetShiftsData`` of ``molecule`` as ``persona`` -> ``{(userId, date): {"chores": [names], "other": [names]}}`` (an entry exists only
        where the service returned a badge)."""
        page = self.page(persona)
        path = f"/Api/Calendar/GetShiftsData?moleculeId={molecule}&jobTypeId={self.ids.jt}&startDate={self.start}&endDate={self.end}"
        raw = page.evaluate(JSON_JS, path)
        res = ui.parse_api_response(raw["status"], raw["text"])
        if res["status"] != 200 or not isinstance(res["json"], dict) or not res["json"].get("success"):
            raise AssertionError(f"GET {path.split('?')[0]} as {persona} -> {res['status']} {res['body'][:160]!r}")
        overlays = {}
        for o in res["json"]["data"]["overlays"]:
            overlays[(o["userId"], o["date"])] = {"chores": sorted(c["name"] for c in o["choreItems"]), "other": list(o["otherShifts"])}
        self.views[tag] = {f"{u}|{d}": v for (u, d), v in overlays.items()}
        self.evidence["views"][tag] = {"persona": persona, "view": "GetShiftsData", "molecule": molecule, "switch": self.switch_on,
                                       "users": sorted({u for u, _ in overlays}), "entries": len(overlays)}
        return overlays

    # ---- expectations ---------------------------------------------------------------------------------------
    def chips_of(self, grid, who, day):
        data = grid["users"].get(str(self.who[who]))
        cells = (data or {"cells": {}})["cells"].get(self.w.d(day)) or []
        return [chip for c in cells for chip in c["chips"]], len(cells)

    def expect_chores_grid(self, cp, label, grid, who, on, readonly=True):
        """Dana's / Hit's chore chips on a By Person grid: exactly the fixtures that badge (``on``), each read-only."""
        data = grid["users"].get(str(self.who[who]))
        if not data or not data["rows"]:
            cp.append(f"{label}: no row for {who} (user {self.who[who]}) on the page - the check would be vacuous")
            return
        wanted_titles = set(self.titles[f["key"]] for f in self.fx("chore", who))
        for n in DAYS:
            chips, cells = self.chips_of(grid, who, n)
            if not cells:
                cp.append(f"{label}: no cell for {who} on d+{n}")
                continue
            seen = sorted({c["text"] for c in chips if c["text"] in wanted_titles})
            want = self.expected_titles(who, n, on)
            if seen != want:
                short = lambda xs: [x.replace(self.label + "-", "") for x in xs]  # noqa: E731
                cp.append(f"{label}: {who} d+{n}: chore chips {short(seen)}, expected {short(want)}")
            if readonly:
                for c in chips:
                    if c["text"] in wanted_titles and (c["id"] != "0" or c["removable"]):
                        cp.append(f"{label}: {who} d+{n}: chip {c['text'].replace(self.label + '-', '')!r} is not a read-only overlay chip (id {c['id']!r}, removable {c['removable']})")

    def expect_commitments(self, cp, label, grid, who, on):
        """The Chores page: the read-only 'other shift' chips of a person, counted per day (names depend on the culture, counts do not)."""
        data = grid["users"].get(str(self.who[who]))
        if not data or not data["rows"]:
            cp.append(f"{label}: no row for {who} on the Chores page - the check would be vacuous")
            return
        for n in DAYS:
            chips, cells = self.chips_of(grid, who, n)
            if not cells:
                cp.append(f"{label}: no cell for {who} on d+{n}")
                continue
            got = sum(1 for c in chips if c["commitment"])
            want = self.expected_shift_count(who, n, on)
            if got != want:
                cp.append(f"{label}: {who} d+{n}: {got} read-only shift chip(s), expected {want}")

    def expect_json(self, cp, label, overlays, who, on):
        for n in DAYS:
            entry = overlays.get((self.who[who], self.w.d(n))) or {"chores": [], "other": []}
            want_c = self.expected_titles(who, n, on)
            got_c = sorted(c for c in entry["chores"] if c.startswith(self.label))
            if got_c != want_c:
                short = lambda xs: [x.replace(self.label + "-", "") for x in xs]  # noqa: E731
                cp.append(f"{label}: {who} d+{n}: chore items {short(got_c)}, expected {short(want_c)}")
            want_s = self.expected_shift_count(who, n, on)
            if len(entry["other"]) != want_s:
                cp.append(f"{label}: {who} d+{n}: {len(entry['other'])} other shift(s) {entry['other']}, expected {want_s}")

    def chore_chips_of_page(self, grid, who):
        """The page's OWN chore chips of a person (the strict Chores loader), as fixture keys per day."""
        keys = {self.titles[f["key"]]: f["key"] for f in self.fx("chore", who)}
        return {n: sorted(keys[c["text"]] for c in self.chips_of(grid, who, n)[0] if c["text"] in keys) for n in DAYS}

    # ---- the cases ------------------------------------------------------------------------------------------
    def a1(self):
        cp = self.problems["A1"]
        with Section(cp, "A1/by-person-molecule-1"):
            g = self.read("moladmin_oren", "bp1", "on/oren/bp1", shot="A1_byperson_m1_switch_on", focus="dana")
            self.expect_chores_grid(cp, "A1 moladmin_oren on Shifts By Person (molecule 1), switch on", g, "dana", True)

    def a2(self):
        cp = self.problems["A2"]
        with Section(cp, "A2/chores-molecule-1"):
            g = self.read("moladmin_oren", "chores1", "on/oren/chores1", shot="A2_chores_m1_switch_on", focus="dana")
            self.expect_commitments(cp, "A2 moladmin_oren on Chores (molecule 1), switch on", g, "dana", True)
        with Section(cp, "A2/json-molecule-1"):
            ov = self.read_json("moladmin_oren", self.ids.mol, "on/oren/json1")
            self.expect_json(cp, "A2 GetShiftsData (molecule 1) as moladmin_oren, switch on", ov, "dana", True)
            # the API's chore items are the same set as the By Person chips (one service, two renderings)
            by_person = self.views.get("on/oren/bp1")
            if by_person:
                for n in DAYS:
                    chips, _ = self.chips_of(by_person, "dana", n)
                    wanted = {self.titles[f["key"]] for f in self.fx("chore", "dana")}
                    page_set = sorted(c["text"] for c in chips if c["text"] in wanted)
                    api_set = sorted(c for c in (ov.get((self.who["dana"], self.w.d(n))) or {"chores": []})["chores"] if c in wanted)
                    check(cp, page_set == api_set, f"A2 consistency: Dana d+{n}: By Person chips {page_set} differ from the API's chore items {api_set}")

    def a3(self):
        cp = self.problems["A3"]
        with Section(cp, "A3/by-person-molecule-2"):
            g = self.read("moladmin_ella", "bp2", "on/ella/bp2", shot="A3_byperson_m2_switch_on", focus="hit")
            self.expect_chores_grid(cp, "A3 moladmin_ella on Shifts By Person (molecule 2), switch on", g, "hit", True)
            check(cp, not g["users"][str(self.who["dana"])]["rows"],
                  "A3 roster: Dana (home desk of molecule 1) is a row of the molecule 2 calendar - the home-desk roster changed")
        with Section(cp, "A3/json-molecule-2"):
            ov = self.read_json("moladmin_ella", self.ids.mol2, "on/ella/json2")
            self.expect_json(cp, "A3 GetShiftsData (molecule 2) as moladmin_ella, switch on", ov, "hit", True)
            dana = [k for k in ov if k[0] == self.who["dana"]]
            check(cp, not dana, f"A3 roster: the molecule 2 overlays hold entries for Dana {sorted(dana)} (a home-desk roster of molecule 1)")
            # Dana's chore stamped for molecule 2 is on NEITHER calendar: not molecule 1 (A1), not molecule 2 (she is not a row there)
            m2 = self.titles["m2"]
            check(cp, all(m2 not in v["chores"] for v in ov.values()), "A3 multi-desk case: Dana's molecule 2 chore shows on the molecule 2 calendar's overlays")
            g2 = self.views.get("on/ella/bp2")
            if g2:
                page_has = any(c["text"] == m2 for u in g2["users"].values() for cells in u["cells"].values() for cell in cells for c in cell["chips"])
                check(cp, not page_has, "A3 multi-desk case: Dana's molecule 2 chore shows on Shifts By Person of molecule 2")
        with Section(cp, "A3/molecule-1-views-hold-nothing-of-hit"):
            g1 = self.views.get("on/oren/bp1")
            check(cp, g1 is not None and not g1["users"][str(self.who["hit"])]["rows"],
                  "A3 roster: Hit (home desk of molecule 2) is a row of the molecule 1 calendar")
            ov1 = self.views.get("on/oren/json1") or {}
            hit_keys = [k for k in ov1 if k.startswith(f"{self.who['hit']}|")]
            check(cp, not hit_keys, f"A3 roster: the molecule 1 overlays hold entries for Hit: {hit_keys}")

    def a4_off(self):
        cp = self.problems["A4"]
        with Section(cp, "A4/by-person-molecule-1-off"):
            g = self.read("moladmin_oren", "bp1", "off/oren/bp1", shot="A4_byperson_m1_switch_off", focus="dana")
            self.expect_chores_grid(cp, "A4 (off) moladmin_oren on Shifts By Person (molecule 1)", g, "dana", False)
        with Section(cp, "A4/chores-molecule-1-off"):
            g = self.read("moladmin_oren", "chores1", "off/oren/chores1", shot="A4_chores_m1_switch_off", focus="dana")
            self.expect_commitments(cp, "A4 (off) moladmin_oren on Chores (molecule 1)", g, "dana", False)
            on_chips = self.chore_chips_of_page(self.views["on/oren/chores1"], "dana") if "on/oren/chores1" in self.views else None
            off_chips = self.chore_chips_of_page(g, "dana")
            self.evidence["observations"].append({"choresPageOwnChoreChips": {"on": on_chips, "off": off_chips}})
            check(cp, on_chips == off_chips, f"A4 (off) the Chores page's own chore chips changed with the switch: on {on_chips}, off {off_chips}")
            check(cp, any("m1" in keys for keys in off_chips.values()), "A4 (off) the Chores page shows no m1 chore chip - the unchanged-set check would be vacuous")
        with Section(cp, "A4/json-molecule-1-off"):
            ov = self.read_json("moladmin_oren", self.ids.mol, "off/oren/json1")
            self.expect_json(cp, "A4 (off) GetShiftsData (molecule 1) as moladmin_oren", ov, "dana", False)
        with Section(cp, "A4/by-person-molecule-2-off"):
            g = self.read("moladmin_ella", "bp2", "off/ella/bp2", shot="A4_byperson_m2_switch_off", focus="hit")
            self.expect_chores_grid(cp, "A4 (off) moladmin_ella on Shifts By Person (molecule 2)", g, "hit", False)
        with Section(cp, "A4/json-molecule-2-off"):
            ov = self.read_json("moladmin_ella", self.ids.mol2, "off/ella/json2")
            self.expect_json(cp, "A4 (off) GetShiftsData (molecule 2) as moladmin_ella", ov, "hit", False)
            check(cp, not [k for k in ov if k[0] == self.who["dana"]], "A4 (off) the molecule 2 overlays hold entries for Dana (a roster change)")

    def a4_restore(self):
        cp = self.problems["A4"]
        with Section(cp, "A4/switch-on-again"):
            g = self.read("moladmin_oren", "bp1", "on2/oren/bp1")
            self.expect_chores_grid(cp, "A4 (switch on again) moladmin_oren on Shifts By Person (molecule 1)", g, "dana", True)
            ov = self.read_json("moladmin_oren", self.ids.mol, "on2/oren/json1")
            self.expect_json(cp, "A4 (switch on again) GetShiftsData (molecule 1) as moladmin_oren", ov, "dana", True)

    def a5(self, before, after, counts_before, counts_after):
        cp = self.problems["A5"]
        diff = db.diff_digests(before, after)
        check(cp, not diff, f"A5: the read-only views changed rows: {diff}")
        check(cp, counts_before == counts_after, f"A5: row counts moved around the cleanup: {counts_before} -> {counts_after}")
        check(cp, not self.page_errors, f"A5: uncaught page errors: {self.page_errors[:5]}")
        check(cp, not self.dialogs, f"A5: native dialogs opened: {self.dialogs[:5]}")
        self.evidence["digestDiff"] = diff
        self.evidence["consoleErrors"] = self.console_errors[:30]
        self.evidence["rowCounts"] = {"before": counts_before, "after": counts_after}


def counts():
    return {t: db.count(t) for t in ("Chores", "ShiftInstances", "ShiftAssignments", "ShiftTypes")}


def run(ctx):
    r = Run(ctx)
    evidence = r.evidence
    r.initial_switch = r.switch_row()
    r.switch_on = bool(r.initial_switch)
    evidence["initialSwitch"] = r.initial_switch
    counts_before = counts()
    leftovers, counts_after, before, after = None, None, None, None
    try:
        with Section(r.problems["setup"], "setup/fixtures"):
            r.product_flow()
            r.insert_fixtures()
        if len(r.rows) != len(FIXTURES):
            raise AssertionError(f"only {len(r.rows)} of {len(FIXTURES)} fixtures were written")
        before = db.table_digests(["Chores", "ShiftInstances", "ShiftAssignments"])
        r.set_switch(True)

        r.a1()
        r.a2()
        r.a3()

        r.set_switch(False)
        r.a4_off()

        r.set_switch(True)
        r.a4_restore()
        after = db.table_digests(["Chores", "ShiftInstances", "ShiftAssignments"])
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
        r.a5(before, after, counts_before, counts_after)
    else:
        r.problems["A5"].append("A5: the run did not reach its last view - no digest comparison")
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
    ctx.save("views", r.views)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    assert not problems, f"{len(problems)} problem(s) on build {sha} (cases: " + ", ".join(f"{c}={v['result']}" for c, v in cases.items()) + "):\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "cases": {c: v["result"] for c, v in cases.items()}, "cleanup": leftovers}
