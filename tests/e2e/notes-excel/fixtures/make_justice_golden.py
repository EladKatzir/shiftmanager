"""Golden lane data for the Justice redesign (plan 10, section 7.8): the hand-computed datasets of section 7.4, built in a lane's database.

    powershell -ExecutionPolicy Bypass -File tests\\e2e\\notes-excel\\run_isolated.ps1 -Lane 3 -CopyOnly      # a fresh copy of the frozen snapshot
    powershell -ExecutionPolicy Bypass -File tests\\e2e\\notes-excel\\run_isolated.ps1 -Lane 3 -KeepDb         # start ONCE: the app migrates the old snapshot
    powershell -ExecutionPolicy Bypass -File tests\\e2e\\notes-excel\\stop_isolated.ps1 -Lane 3               #   (UserOnDutyPools exists only after this)
    $env:SM_LANE='3'; python tests\\e2e\\notes-excel\\fixtures\\make_justice_golden.py
    powershell -ExecutionPolicy Bypass -File tests\\e2e\\notes-excel\\run_isolated.ps1 -Lane 3 -KeepDb         # start on the golden copy
    $env:SM_LANE='3'; python tests\\e2e\\notes-excel\\pt_kit.py set-logins golden-viewer@qa-gen.example golden-viewer-b@qa-gen.example

* Works on a STOPPED lane-N copy only (SQLite is written directly) and REFUSES lane 1 and every path that is not exactly the ``app.db`` of lane
  2-5 (``pt_kit.lane_of_db``, like ``pt_kit.py set-logins``). It also refuses a copy that already holds the golden area.
* The frozen snapshot predates the migration ``AddUserOnDutyPool`` (the on-call pool switches of G6), so the copy must be started once with a build
  that carries it (the app migrates at start-up); the fixture says so and stops when the table is missing.
* Its own area. On-call and Chores are area-wide (plan 4.7), so the fixture adds the area "Justice Golden" and nothing else lives in it: no number
  of the lane's other data can change a golden number. Two molecules:

    "Justice Golden A"  desks S, L, Z and an HQ desk.
        S, L = G3 exactly (S: 7 eligible, 35 = 30 + 5, one 0-shift person, one shift whose instance AND assignment row are stamped with L, one
        non-DoesShifts person with 2 shifts; L: 20 eligible, 73 = 60 + 13, two 0-shift people). Z = the G5 people A-E (not DoesShifts, so also
        G3c). G6: the Hakam duties, CreatedAt values and pool rows of P1-P12 are on L1-L12. The HQ desk holds only the viewer. The "then" data of
        G4 / G5c / G6b lies in the 28 days before the window.
    "Justice Golden B"  desks S2 (7, 35 = 30 + 5), L2 (20, 73 = 60 + 13), T (3, 21 = 18 + 3) = G3b, and an HQ desk.

  Every golden person has the same job type; only A-D are DoesChores; every person on S, L, S2, L2 and T does shifts except S's one trap person.
  A second, empty job type exists so the drawer's job-type select has something to change to.
* Dates. The golden window is today - 20 ... today + 7 (28 days): every "done" item lies in today - 20 ... today, every "planned" item in today + 1 ...
  today + 7. G6's December dates map to offsets from today (Dec 2 -> -14, 3 -> -13, 5 -> -11, 8 -> -8, 10 -> -6, 12 -> -4, 14 -> -2, 16 -> 0,
  20 -> +4, 28 -> +6); a CreatedAt / SetAt the table does not name is today - 21. The fixture must run on the day the test runs (the manifest records
  the day and the test refuses a stale one). "Today" is the machine's LOCAL date, like the server's.
* Viewers (the ``@qa-gen.example`` domain on purpose: start-up runs RepairUserGrantsAsync for every ``@test`` address, which would rewrite their grants):
    golden-viewer@qa-gen.example     home desk = Golden A's HQ; the grants of ``areaadmin@test`` rescaled to the golden area, ViewJusticeTable and the
                                     calendar grants AREA-wide (both molecules drillable, every on-call name visible).
    golden-viewer-b@qa-gen.example   home desk = the HQ desk of the snapshot's first molecule (ANOTHER area: the on-call calendar shows a user their HOME
                                     area only); ViewJusticeTable on that home molecule (the page's grant check follows the home claims) and on molecule B
                                     (plan 7.7: the viewer whose Justice scope reaches an area the on-call calendar does not show them: molecule A is a
                                     locked row, no names; molecule A's calendar, desks and people are a 403).
* Every write goes through ``db.fixture_insert_many`` (the lane's DB only, labelled ``QA-justice-golden-<run>``, audited in ``fixture_writes.jsonl``).
  The manifest ``golden_manifest.json`` lands next to the lane DB: the window, the then-window, the ids, the golden numbers' people and the ready
  links.  The golden numbers are never edited to fit: if one does not appear on the lane, the code or this fixture is wrong.
"""
import datetime
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import common  # noqa: E402
import db  # noqa: E402
import pt_kit  # noqa: E402

MANIFEST = os.path.join(common.DB_DIR, "golden_manifest.json")
GEN_DOMAIN = "@qa-gen.example"
EXEMPLAR_ADMIN = "areaadmin"            # areaadmin@test: its grants are copied to the viewer and rescaled
EXEMPLAR_PEOPLE = "alhut1_tzafona"      # the password hash / salt of the seeded personas
AREA_NAME = "Justice Golden"
MOLECULE_A = "Justice Golden A"
MOLECULE_B = "Justice Golden B"
JOB_TYPE = "Justice Golden Shifts"
JOB_TYPE_2 = "Justice Golden Spare"
VIEWER = "golden-viewer" + GEN_DOMAIN
VIEWER_B = "golden-viewer-b" + GEN_DOMAIN
LONG_NAME = "שלומית" * 20                # 120 characters, no spaces (plan 7.5): L20, a 0-shift person

NOW_DT = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)
NOW = NOW_DT.strftime("%Y-%m-%d %H:%M:%S.%f")
TODAY = datetime.date.today()           # the machine's local date, like the server's


def iso(d):
    return d.isoformat()


def day(offset):
    return TODAY + datetime.timedelta(days=offset)


def stamp(offset, hour=12):
    """A UTC timestamp ``offset`` days from today at ``hour`` (CreatedAt / SetAt of the duties and the pool switches)."""
    d = day(offset)
    return f"{d.isoformat()} {hour:02d}:00:00.0000000"


# the fixed shapes of plan 7.4 (and of the B3 unit-test world, which proves them)
# (Morning done, Morning planned, Night done, Night planned) of S1..S7; S2 has nothing
S_SHIFTS = [(4, 1, 2, 0), (0, 0, 0, 0), (3, 0, 3, 1), (3, 0, 3, 0), (3, 1, 2, 0), (3, 0, 2, 1), (1, 1, 1, 0)]


def l_total(i):
    return 5 if i == 1 else 4 if i <= 18 else 0


def l_nights(i):
    return 0 if i > 18 else 2 if i <= 5 else 1


def l_planned(i):
    return 1 if i <= 13 else 0


def done_day(n):
    return day(-20 + (n % 21))          # today - 20 ... today


def planned_day(n):
    return day(1 + (n % 7))             # today + 1 ... today + 7


def then_day(n):
    return day(-48 + (n % 28))          # today - 48 ... today - 21: the 28 days before the window


class Gen:
    def __init__(self, cfg):
        self.cfg = cfg
        self.label = db.qa_label("justice-golden")
        self.ids = {}
        self.counts = {}
        self.rows = {}
        ex = db.q("SELECT * FROM Users WHERE lower(Email) = lower(?)", (common.persona_email(EXEMPLAR_PEOPLE),))
        if not ex:
            raise common.ConfigError(f"the copy lacks {common.persona_email(EXEMPLAR_PEOPLE)} (the password exemplar)")
        self.people_ex = ex[0]
        adm = db.q("SELECT * FROM Users WHERE lower(Email) = lower(?)", (common.persona_email(EXEMPLAR_ADMIN),))
        if not adm:
            raise common.ConfigError(f"the copy lacks {common.persona_email(EXEMPLAR_ADMIN)} (the grant exemplar)")
        self.admin_ex = adm[0]
        self.admin_grants = db.q("SELECT * FROM Grants WHERE UserId = ?", (adm[0]["Id"],))

    def next(self, table):
        if table not in self.ids:
            self.ids[table] = db.next_id(table)
        v = self.ids[table]
        self.ids[table] += 1
        return v

    def add(self, table, row):
        self.rows.setdefault(table, []).append(row)

    def flush(self, table, columns, label_column=None):
        rows = self.rows.pop(table, [])
        if rows:
            n = db.fixture_insert_many(table, columns, rows, label=self.label, label_column=label_column)
            self.counts[table] = self.counts.get(table, 0) + n


USER_COLUMNS = ["Id", "CompanyId", "DisplayName", "DoesShifts", "Email", "FailedLoginAttempts", "HasCompletedOnboarding", "IsActive", "JobTypeId",
                "MustChangePassword", "PasswordHash", "PasswordSalt", "Rank", "Role", "RoleTemplateId", "DoesChores", "Gender", "AccountType",
                "SuppressSuccessToasts", "PreferredLanguage"]
COMPANY_COLUMNS = ["Id", "DisplayName", "MoleculeId", "Name", "Slug", "IsHeadquarters", "SortOrder", "NameHe"]
SHIFT_TYPE_COLUMNS = ["Id", "AreaId", "CategoryId", "CompanyId", "CountsTowardHourLimits", "EligibleCompanyIds", "End", "IsBlocking", "JobTypeId", "Key",
                      "MoleculeId", "NameEn", "NameHe", "NameKey", "RequiresOfficerRank", "RowColor", "Scope", "ShiftGroupingId", "Start", "TechShiftType"]
INSTANCE_COLUMNS = ["Id", "CompanyId", "Concurrency", "IsDetached", "Name", "OriginalProgramId", "OverriddenFields", "ShiftTypeId", "StaffingRequired",
                    "UpdatedAt", "WorkDate", "RowVersion"]
ASSIGNMENT_COLUMNS = ["Id", "CompanyId", "CreatedAt", "IsTraineeShift", "Note", "RowVersion", "ShiftInstanceId", "SourceTimeOffRequestId", "TraineeUserId", "UserId"]
CHORE_COLUMNS = ["Id", "CanceledAt", "CanceledBy", "ChoreTypeId", "CompanyId", "CreatedAt", "CreatedBy", "Date", "MoleculeId", "Notes", "Title", "UserId",
                 "EndTime", "StartTime", "WeightMinutes"]
DUTY_COLUMNS = ["Id", "UserId", "Date", "Type", "Notes", "CreatedBy", "CreatedAt", "CanceledAt", "CanceledBy"]
GRANT_COLUMNS = ["Id", "UserId", "GrantTypeId", "ProjectId", "AreaId", "MoleculeId", "DepartmentId", "CompanyId", "JobTypeId", "CanOwn", "CanGive",
                 "GrantedByUserId", "GrantedAt", "Notes", "IsAutoGrant"]


def check_stopped(cfg):
    if cfg.running:
        raise common.ConfigError("the lane's env file says the instance is running: stop it (stop_isolated.ps1 -Lane N); the fixture writes SQLite directly")
    pids = common.listening_pids()
    if pids:
        raise common.ConfigError(f"something listens on 127.0.0.1:{common.ISOLATED_PORT} (PID {pids}); the fixture needs the lane stopped")


def check_preconditions(cfg):
    lane = pt_kit.lane_of_db(db.db_path())          # refuses lane 1 and any path that is not exactly a lane 2-5 app.db
    if lane != common.LANE:
        raise common.ConfigError(f"the DB is lane {lane}'s but this process runs on lane {common.LANE}")
    check_stopped(cfg)
    if not db.table_exists("UserOnDutyPools"):
        raise common.ConfigError(
            "the copy has no UserOnDutyPools table: the frozen snapshot predates the migration AddUserOnDutyPool. Start the lane once on this copy "
            "(run_isolated.ps1 -Lane N -KeepDb), stop it (stop_isolated.ps1 -Lane N), then run the fixture again")
    if db.scalar("SELECT COUNT(*) FROM Areas WHERE Name = ?", (AREA_NAME,)):
        raise common.ConfigError(f"the copy already holds the area {AREA_NAME!r}: make a fresh copy first (run_isolated.ps1 -Lane N -CopyOnly)")


def build(g):
    m = {}                     # the manifest
    project = db.scalar("SELECT Id FROM Projects ORDER BY Id LIMIT 1")
    area = g.next("Areas")
    g.add("Areas", (area, project, AREA_NAME, AREA_NAME, 1, NOW, 90))
    g.flush("Areas", ["Id", "ProjectId", "Name", "DisplayName", "IsActive", "CreatedAt", "SortOrder"])

    jt, jt2 = g.next("JobTypes"), g.next("JobTypes")
    for jid, name, order in ((jt, JOB_TYPE, 1), (jt2, JOB_TYPE_2, 2)):
        g.add("JobTypes", (jid, area, "#3b82f6", NOW, name, 1, None, name, order, 1))
    g.flush("JobTypes", ["Id", "AreaId", "Color", "CreatedAt", "DisplayName", "IsActive", "MoleculeId", "Name", "SortOrder", "IsWorkforceOnly"])

    mol_a, mol_b = g.next("Molecules"), g.next("Molecules")
    g.add("Molecules", (mol_a, area, MOLECULE_A, MOLECULE_A, 0, 1, NOW, 90))
    g.add("Molecules", (mol_b, area, MOLECULE_B, MOLECULE_B, 0, 1, NOW, 91))
    g.flush("Molecules", ["Id", "AreaId", "Name", "DisplayName", "Type", "IsActive", "CreatedAt", "SortOrder"])

    # ---- desks ----
    desks = {}
    for key, name, mol, hq in (("S", "S", mol_a, 0), ("L", "L", mol_a, 0), ("Z", "Z", mol_a, 0), ("HQ_A", "HQ", mol_a, 1),
                               ("S2", "S2", mol_b, 0), ("L2", "L2", mol_b, 0), ("T", "T", mol_b, 0), ("HQ_B", "HQ", mol_b, 1)):
        cid = g.next("Companies")
        desks[key] = cid
        slug = "justice-golden-" + key.lower().replace("_", "-")
        g.add("Companies", (cid, name, mol, name, slug, hq, 90, None))
    g.flush("Companies", COMPANY_COLUMNS)

    # ---- shift types (MORNING 08-16, NIGHT 00-08) of both molecules, plus AFTERNOON 16-00 in A: only the three hole instances use it, so the Shifts
    # calendar (one instance per cell) shows them as under-staffed cells in Capacity Mode, and no golden number sees it ----
    types = {}
    for mol_key, mol in (("A", mol_a), ("B", mol_b)):
        extra = (("AFTERNOON", "16:00", "00:00"),) if mol_key == "A" else ()
        for key, start, end in (("MORNING", "08:00", "16:00"), ("NIGHT", "00:00", "08:00")) + extra:
            tid = g.next("ShiftTypes")
            types[(mol_key, key)] = tid
            g.add("ShiftTypes", (tid, None, None, None, 1, None, end, 1, jt, key, mol, None, None, f"ShiftType_{key}_Name", 0, None, 1, None, start, None))
    g.flush("ShiftTypes", SHIFT_TYPE_COLUMNS)

    # ---- the viewers (rows now: every golden duty and chore names the viewer as its creator) ----
    ex = g.people_ex
    viewer, viewer_b = g.next("Users"), g.next("Users")
    g.add("Users", (viewer, desks["HQ_A"], "Golden Viewer", 0, VIEWER, 0, 1, 1, None, 0, ex["PasswordHash"], ex["PasswordSalt"], 0, 1, None, 0, 0, 0, 0, "en-US"))
    # viewer B lives in ANOTHER area (the HQ desk of the snapshot's first molecule): a user always sees the On-call calendar of their own area, so a home
    # desk inside the golden area would show every name; with this one the golden area is reachable only through ViewJusticeTable on molecule B
    outside_desk = db.scalar("SELECT Id FROM Companies WHERE Slug = 'hq-oren'") or db.scalar("SELECT MIN(Id) FROM Companies WHERE IsHeadquarters = 1")
    g.add("Users", (viewer_b, outside_desk, "Golden Viewer B", 0, VIEWER_B, 0, 1, 1, None, 0, ex["PasswordHash"], ex["PasswordSalt"], 0, 2, None, 0, 0, 0, 0, "en-US"))
    g.flush("Users", USER_COLUMNS)
    m["viewer"] = {"id": viewer, "email": VIEWER, "desk": desks["HQ_A"]}
    m["viewerB"] = {"id": viewer_b, "email": VIEWER_B, "desk": outside_desk}
    m["afternoonType"] = types[("A", "AFTERNOON")]

    def person(name, desk, does_shifts=1, does_chores=0, email_key=None):
        uid = g.next("Users")
        email = "jg-" + (email_key or name).lower().replace(" ", "-").replace(".", "-") + GEN_DOMAIN
        g.add("Users", (uid, desk, name, does_shifts, email, 0, 1, 1, jt, 0, ex["PasswordHash"], ex["PasswordSalt"], 0, 2, None, does_chores, 0, 0, 0, "en-US"))
        return uid

    def shift(user, mol_key, key, when, instance_desk, row_desk=None, staffing=1):
        inst = g.next("ShiftInstances")
        g.add("ShiftInstances", (inst, instance_desk, 0, 0, key.title(), None, None, types[(mol_key, key)], staffing, NOW, iso(when), None))
        g.add("ShiftAssignments", (g.next("ShiftAssignments"), row_desk or instance_desk, NOW, 0, None, None, inst, None, None, user))

    people = {}
    # ---- Golden A: S (G3) ----
    n = 0
    for i, (md, mp, nd, np_) in enumerate(S_SHIFTS, start=1):
        uid = person(f"S{i}", desks["S"])
        people[f"S{i}"] = uid
        for k in range(md):
            if i == 1 and k == 0:        # the trap: S1's first done Morning shift sits on an instance AND a row stamped with L
                shift(uid, "A", "MORNING", done_day(n), desks["L"], desks["L"])
            else:
                shift(uid, "A", "MORNING", done_day(n), desks["S"])
            n += 1
        for _ in range(mp):
            shift(uid, "A", "MORNING", planned_day(n), desks["S"]); n += 1
        for _ in range(nd):
            shift(uid, "A", "NIGHT", done_day(n), desks["S"]); n += 1
        for _ in range(np_):
            shift(uid, "A", "NIGHT", planned_day(n), desks["S"]); n += 1
    s8 = person("S8", desks["S"], does_shifts=0)          # not eligible: two shifts that are counted nowhere
    people["S8"] = s8
    for _ in range(2):
        shift(s8, "A", "MORNING", done_day(n), desks["S"]); n += 1

    # ---- Golden A: L (G3; L1..L12 are also P1..P12 of G6) ----
    for i in range(1, 21):
        uid = person(LONG_NAME if i == 20 else f"L{i}", desks["L"], email_key=f"l{i}")
        people[f"L{i}"] = uid
        total, nights, planned = l_total(i), l_nights(i), l_planned(i)
        for _ in range(nights):
            shift(uid, "A", "NIGHT", done_day(n), desks["L"]); n += 1
        for k in range(total - nights):
            if k < planned:
                shift(uid, "A", "MORNING", planned_day(n), desks["L"])
            else:
                shift(uid, "A", "MORNING", done_day(n), desks["L"])
            n += 1

    # ---- Golden A: Z (G5 / G3c): A-E, nobody does shifts; A-D do chores, E does not ----
    chores = {}
    for name in "ABCDE":
        chores[name] = person(name, desks["Z"], does_shifts=0, does_chores=1 if name != "E" else 0, email_key="z-" + name)
        people["Z-" + name] = chores[name]

    # ---- Golden B: S2, L2 (same shapes as S and L without the traps) and T (G3b) ----
    for i, (md, mp, nd, np_) in enumerate(S_SHIFTS, start=1):
        uid = person(f"S2.{i}", desks["S2"], email_key=f"b-s2-{i}")
        people[f"S2.{i}"] = uid
        for _ in range(md):
            shift(uid, "B", "MORNING", done_day(n), desks["S2"]); n += 1
        for _ in range(mp):
            shift(uid, "B", "MORNING", planned_day(n), desks["S2"]); n += 1
        for _ in range(nd):
            shift(uid, "B", "NIGHT", done_day(n), desks["S2"]); n += 1
        for _ in range(np_):
            shift(uid, "B", "NIGHT", planned_day(n), desks["S2"]); n += 1
    for i in range(1, 21):
        uid = person(f"L2.{i}", desks["L2"], email_key=f"b-l2-{i}")
        people[f"L2.{i}"] = uid
        total, nights, planned = l_total(i), l_nights(i), l_planned(i)
        for _ in range(nights):
            shift(uid, "B", "NIGHT", done_day(n), desks["L2"]); n += 1
        for k in range(total - nights):
            shift(uid, "B", "MORNING", planned_day(n) if k < planned else done_day(n), desks["L2"]); n += 1
    for i in range(1, 4):
        uid = person(f"T{i}", desks["T"], email_key=f"b-t{i}")
        people[f"T{i}"] = uid
        for k in range(7):                          # 21 = 18 + 3: the last three of the 21 are planned
            planned = (i - 1) * 7 + k >= 18
            shift(uid, "B", "MORNING", planned_day(n) if planned else done_day(n), desks["T"]); n += 1

    # ---- the "then" data (G4): 28 shifts of S and 80 of L, four per person, in the 28 days before the window ----
    for i in range(1, 8):
        for k in range(4):
            shift(people[f"S{i}"], "A", "MORNING", then_day(7 * (i - 1) + k), desks["S"])
    for i in range(1, 21):
        for k in range(4):
            shift(people[f"L{i}"], "A", "MORNING", then_day(3 * (i - 1) + k), desks["L"])

    # ---- holes: three empty future Afternoon instances of desk S (the Shifts calendar's under-staffed cells, the drawer's focus list) ----
    for off in (2, 3, 4):
        inst = g.next("ShiftInstances")
        g.add("ShiftInstances", (inst, desks["S"], 0, 0, "Afternoon", None, None, types[("A", "AFTERNOON")], 1, NOW, iso(day(off)), None))
        m.setdefault("holes", []).append({"instance": inst, "date": iso(day(off))})

    g.flush("Users", USER_COLUMNS)
    g.flush("ShiftInstances", INSTANCE_COLUMNS)
    g.flush("ShiftAssignments", ASSIGNMENT_COLUMNS)

    # ---- G5 chores (every chore 480 min = 8.0 h, one desk, one molecule, one job type) ----
    def chore(user, offset):
        g.add("Chores", (g.next("Chores"), None, None, None, desks["Z"], NOW, viewer, iso(day(offset)), mol_a, None, "chore", user, None, None, 480))

    chore(chores["A"], -18); chore(chores["A"], -10)
    chore(chores["B"], -15)
    chore(chores["C"], -12)
    chore(chores["E"], -8)                  # E does not do chores but holds one
    chore(chores["A"], -40)                 # G5c: then, only A held one chore
    g.flush("Chores", CHORE_COLUMNS)

    # ---- G6 on-call pool (type Hakam = 0) on L1..L12 = P1..P12; offsets of the plan's December dates ----
    p = {f"P{i}": people[f"L{i}"] for i in range(1, 13)}
    early = stamp(-21)

    def duty(user, offset, created, canceled=False):
        g.add("OnDuties", (g.next("OnDuties"), user, iso(day(offset)), 0, None, viewer, created, stamp(-1) if canceled else None, viewer if canceled else None))

    duty(p["P2"], -6, early)                            # P2: assigned Dec 10
    duty(p["P3"], 4, early)                             # P3: assigned Dec 20 (future)
    duty(p["P4"], -13, early)                           # P4: assigned Dec 3 ...
    duty(p["P5"], -4, stamp(-8))                        # P5: duty CREATED Dec 8 for Dec 12, after its Off
    duty(p["P6"], -2, early, canceled=True)             # P6: assigned then cancelled
    duty(p["P9"], 0, early)                             # P9: today
    duty(p["P10"], 0, early)                            # P10: today and Dec 28
    duty(p["P10"], 6, early)
    duty(p["P11"], 4, stamp(-13))                       # P11: DATED Dec 20 but CREATED Dec 3 (before its Off)
    duty(p["P12"], -14, stamp(-8))                      # P12: DATED Dec 2 but CREATED Dec 8 (entered late, after its Off)
    duty(p["P2"], -42, stamp(-60))                      # G6b: P2's two Hakam duties of the then period
    duty(p["P2"], -30, stamp(-59))
    g.flush("OnDuties", DUTY_COLUMNS)

    pool_columns = ["Id", "UserId", "TypeValue", "Mode", "SetAt", "SetByUserId"]
    for name, mode, off in (("P4", 0, -11), ("P5", 0, -11), ("P11", 0, -11), ("P12", 0, -11), ("P8", 1, -21)):
        g.add("UserOnDutyPools", (g.next("UserOnDutyPools"), p[name], 0, mode, stamp(off), viewer))
    g.flush("UserOnDutyPools", pool_columns)

    # P7: only a staged draft (never committed). Owned by P7 himself so the viewer's On-call page shows no draft prompt.
    week_start = day(2) - datetime.timedelta(days=(day(2).weekday() + 1) % 7)       # the Sunday on or before today + 2
    session = g.next("DraftSessions")
    g.add("DraftSessions", (session, area, NOW, None, None, p["P7"], 0, 2, iso(week_start + datetime.timedelta(days=6)), iso(week_start)))
    g.flush("DraftSessions", ["Id", "AreaId", "CreatedAt", "JobTypeId", "MoleculeId", "OwnerUserId", "Status", "Surface", "WeekEnd", "WeekStart"])
    g.add("DraftDutyCells", (g.next("DraftDutyCells"), session, 0, iso(day(2)), "", str(p["P7"])))
    g.flush("DraftDutyCells", ["Id", "DraftSessionId", "DutyTypeValue", "WorkDate", "BaselineUserIds", "StagedUserIds"])

    # ---- grants ----
    area_wide = (1, 2, 12, 13, 16, 17, 28, 29, 34, 110, 116, 117, 118, 122, 127, 128, 131, 133)    # shifts, duties, chores, on-call, users, Justice: area-wide for the viewer
    wanted, seen = [], set()

    def want(uid, gt, project=None, area_id=None, mol=None, dept=None, comp=None, jt_id=None, own=1, give=0, auto=0):
        key = (uid, gt, project, area_id, mol, dept, comp, jt_id)
        if key not in seen:
            seen.add(key)
            wanted.append((g.next("Grants"), uid, gt, project, area_id, mol, dept, comp, jt_id, own, give, None, NOW, None, auto))

    for gr in g.admin_grants:
        gt = gr["GrantTypeId"]
        if gt == 133:                       # ViewJusticeTable is re-granted area-wide below
            continue
        mols = (mol_a, mol_b) if gr["MoleculeId"] is not None else (None,)
        for mol in mols:
            want(viewer, gt, gr["ProjectId"], area if gr["AreaId"] is not None else None, mol, gr["DepartmentId"],
                 desks["HQ_A"] if gr["CompanyId"] is not None else None, jt if gr["JobTypeId"] is not None else None, gr["CanOwn"], gr["CanGive"])
    for gt in area_wide:
        want(viewer, gt, area_id=area, give=1 if gt in (13, 122) else 0)
    # Viewer B: the page's grant check follows the HOME desk's claims, so ViewJusticeTable must cover the home molecule too; the second grant reaches Golden B.
    # The golden area is then readable (molecule B) but molecule A is not drillable, and the on-call calendar shows the viewer their HOME area only.
    home_molecule = db.scalar("SELECT MoleculeId FROM Companies WHERE Id = ?", (outside_desk,))
    want(viewer_b, 133, mol=home_molecule)
    want(viewer_b, 133, mol=mol_b)
    g.rows["Grants"] = wanted
    g.flush("Grants", GRANT_COLUMNS)

    # ---- the manifest ----
    window = {"from": iso(day(-20)), "to": iso(day(7))}
    then = {"from": iso(day(-48)), "to": iso(day(-21))}
    m.update({
        "today": iso(TODAY), "window": window, "then": then, "area": area, "moleculeA": mol_a, "moleculeB": mol_b, "jobType": jt, "jobType2": jt2,
        "desks": desks, "people": people, "choreDoers": chores, "P": p, "label": g.label, "build": g.cfg.build_sha,
    })
    period = f"period=custom&from={window['from']}&to={window['to']}"
    m["links"] = {
        "shiftsA": f"/Admin/Analytics?tab=shifts&mol={mol_a}&jt={jt}&{period}",
        "shiftsADesks": f"/Admin/Analytics?tab=shifts&mol={mol_a}&jt={jt}&rows=desks&{period}",
        "shiftsB": f"/Admin/Analytics?tab=shifts&mol={mol_b}&jt={jt}&{period}",
        "shiftsBDesks": f"/Admin/Analytics?tab=shifts&mol={mol_b}&jt={jt}&rows=desks&{period}",
        "chores": f"/Admin/Analytics?tab=chores&area={area}&{period}",
        "onCall": f"/Admin/Analytics?tab=oncall&area={area}&{period}",
    }
    return m


def main():
    cfg = common.load_config(require_running=False)
    check_preconditions(cfg)
    if TODAY != datetime.date.today():              # a run across midnight would split the dates
        raise common.ConfigError("the date changed while the fixture ran: run it again")
    g = Gen(cfg)
    manifest = build(g)
    if datetime.date.today() != TODAY:
        raise common.ConfigError("the date changed while the fixture ran: make a fresh copy and run it again")
    manifest["insertedRows"] = g.counts
    manifest["migration"] = db.latest_migration()
    with open(MANIFEST, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=1, ensure_ascii=False)
    common.report({"golden": True, "today": manifest["today"], "area": manifest["area"], "insertedRows": g.counts, "manifest": MANIFEST})
    return 0


if __name__ == "__main__":
    sys.exit(main())
