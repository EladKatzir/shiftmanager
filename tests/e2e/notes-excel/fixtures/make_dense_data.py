"""Synthetic calendar data for performance and rehearsal runs - ``--stage pre`` (data that exists BEFORE the release).

    powershell -ExecutionPolicy Bypass -File tests\\e2e\\notes-excel\\run_isolated.ps1 -Build e02fd55 -CopyOnly      # fresh copy, nothing started
    python tests\\e2e\\notes-excel\\fixtures\\make_dense_data.py --stage pre --profile dense|rehearsal
    powershell ... run_isolated.ps1 -KeepDb ...                                                                      # start on the generated copy

* A run that fails half-way leaves a partial copy (every table is committed on its own): make a fresh copy and run again.
* Works on a **STOPPED** isolated copy only: it refuses when the lane's env file (``sm-notes-env.json``; lane 2: ``-l2``) says the instance runs or
  something listens on 127.0.0.1:5199 (lane 2: :5198) (SQLite is written directly), and when the copy already holds generated rows (``qa-gen-*`` users).
* The schema is the one of the build that made the copy (``e02fd55`` for the golden build). Sizes come from ``fixtures/sizes.json``
  (profiles ``dense`` / ``rehearsal``; the numbers are TOTALS to reach, counting what the frozen snapshot already holds).
* Every write goes through ``db.fixture_insert_many`` (isolated DB only, labelled ``QA-gen-<profile>-<run>``, audited). Everything is
  deterministic for a given ``--seed``; dates are relative to the first clean future window (recorded in
  ``%TEMP%\\sm-notes-db\\dense_manifest.json`` together with the counts).
* Users get the password of the seeded personas (hash copied from ``alhut1.tzafona@test``), the grants of that exemplar remapped to
  their desk / molecule / area / job type, and rows in the calendars of their molecule: shift instances + assignments, chores,
  on-duty, approved one-day time off, legacy notes A (day notes) / B (person text) / C (overview notes), API keys (rehearsal; hashed
  with the run's HMAC secret so they authenticate; some without a request row) and open drafts.

``--stage post`` (annotations, revisions, staged draft changes on the MIGRATED schema) is built in P0-06c, after the annotation
schema exists, and exits with code 64 here.
"""
import argparse
import base64
import datetime
import hashlib
import hmac
import json
import os
import random
import secrets
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import common  # noqa: E402
import db  # noqa: E402

SIZES_FILE = os.path.join(HERE, "sizes.json")
MANIFEST = os.path.join(common.DB_DIR, "dense_manifest.json")
EXEMPLAR = "alhut1_tzafona"
ADMIN = "moladmin_oren"
JOB_TYPE_NAMES = ("Alhut", "BR", "Text")
# NOT "@test": Program.cs (start-up, every environment) runs RepairUserGrantsAsync for every user whose e-mail ends with "@test" or
# "@shifty.test" - for thousands of synthetic users that turned a 2-minute start into 7+ minutes (dense, Development) and more than 10
# minutes (rehearsal). Generated users must look like real users to the start-up code.
GEN_DOMAIN = "@qa-gen.example"
NOW = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%d %H:%M:%S.%f")


def load_profile(name):
    with open(SIZES_FILE, encoding="utf-8") as f:
        doc = json.load(f)
    if name not in doc["profiles"]:
        raise SystemExit(f"unknown profile {name!r}; known: {sorted(doc['profiles'])}")
    return doc["profiles"][name]


class Gen:
    """One generation run: keeps the id counters, the label and the row buffers."""

    def __init__(self, profile_name, prof, seed, cfg):
        self.name, self.prof, self.cfg = profile_name, prof["pre"], cfg
        self.rnd = random.Random(seed)
        self.label = db.qa_label("gen-" + profile_name)
        self.ids = {}
        self.counts = {}
        self.admin = db.user_id(ADMIN)
        ex = db.q("SELECT * FROM Users WHERE lower(Email) = lower(?)", (common.persona_email(EXEMPLAR),))[0]
        self.exemplar = ex
        self.exemplar_grants = db.q("SELECT * FROM Grants WHERE UserId = ?", (ex["Id"],))

    # ---- id handling ----
    def next(self, table):
        if table not in self.ids:
            self.ids[table] = db.next_id(table)
        v = self.ids[table]
        self.ids[table] += 1
        return v

    def insert(self, table, columns, rows, label_column=None):
        if rows:
            n = db.fixture_insert_many(table, columns, rows, label=self.label, label_column=label_column)
            self.counts[table] = self.counts.get(table, 0) + n
        return len(rows)


def check_stopped(cfg):
    if cfg.running:
        raise common.ConfigError("sm-notes-env.json says the instance is running: stop it (stop_isolated.ps1) or make a copy with run_isolated.ps1 -CopyOnly")
    pids = common.listening_pids()
    if pids:
        raise common.ConfigError(f"something listens on 127.0.0.1:{common.ISOLATED_PORT} (PID {pids}); the generator writes SQLite directly and needs the instance stopped")
    if db.scalar("SELECT COUNT(*) FROM Users WHERE Email LIKE 'qa-gen-%'"):
        raise common.ConfigError("the copy already holds generated users (qa-gen-*): make a fresh copy first (run_isolated.ps1 -CopyOnly)")


def workforce_desks(molecule_id):
    return [r["Id"] for r in db.q("SELECT Id FROM Companies WHERE MoleculeId = ? AND IsHeadquarters = 0 AND Name NOT LIKE 'Test %' AND Name NOT LIKE 'Multi %' ORDER BY Id", (molecule_id,))]


# ----------------------------------------------------------------------------------------------------------------------
# organisation (rehearsal): areas / job types / molecules / desks / shift types
# ----------------------------------------------------------------------------------------------------------------------
def grow_organisation(g):
    """Bring Areas / Molecules / Companies up to the profile totals. Returns ``{molecule_id: {"area": a, "desks": [...], "jt": {name: id}}}``."""
    p = g.prof
    area_rows = db.q("SELECT * FROM Areas ORDER BY Id")
    project_id = db.scalar("SELECT Id FROM Projects ORDER BY Id LIMIT 1")
    new_areas = []
    for i in range(max(0, p.get("areas", len(area_rows)) - len(area_rows))):
        aid = g.next("Areas")
        new_areas.append(aid)
        g.insert("Areas", ["Id", "ProjectId", "Name", "DisplayName", "IsActive", "CreatedAt", "SortOrder"],
                 [(aid, project_id, f"{g.label}-area{i + 1}", f"{g.label} area {i + 1}", 1, NOW, 10 + i)], label_column="Name")
    # job types of the new areas: clones of the area-1 Alhut / BR / Text
    base_jt = {r["Name"]: r for r in db.q("SELECT * FROM JobTypes WHERE AreaId = (SELECT MIN(Id) FROM Areas) AND Name IN ('Alhut', 'BR', 'Text')")}
    area_jt = {}
    for a in db.q("SELECT Id FROM Areas ORDER BY Id"):
        area_jt[a["Id"]] = {r["Name"]: r["Id"] for r in db.q("SELECT Id, Name FROM JobTypes WHERE AreaId = ? AND Name IN ('Alhut', 'BR', 'Text')", (a["Id"],))}
    for aid in new_areas:
        rows, mapping = [], {}
        for name in JOB_TYPE_NAMES:
            b = base_jt[name]
            jid = g.next("JobTypes")
            mapping[name] = jid
            # Job-type NAMES must stay unique among the molecule-less job types: the app's start-up (Program.cs:832, the role-template
            # grant seeding) builds a Dictionary keyed by Name and crashes on a duplicate ("An item with the same key has already been
            # added. Key: BR") - found when the first rehearsal copy was started. Clones of the area-1 types are therefore named per area.
            rows.append((jid, aid, b["Color"], NOW, f"{g.label} {name} (area {aid})", 1, None, f"{g.label}-{name}-a{aid}", b["SortOrder"], b["IsWorkforceOnly"]))
        g.insert("JobTypes", ["Id", "AreaId", "Color", "CreatedAt", "DisplayName", "IsActive", "MoleculeId", "Name", "SortOrder", "IsWorkforceOnly"], rows)
        area_jt[aid] = mapping

    molecules = db.q("SELECT * FROM Molecules ORDER BY Id")
    want_m = p.get("molecules", len(molecules))
    new_m = []
    areas_for_new = new_areas or [m["AreaId"] for m in molecules[:1]]
    for i in range(max(0, want_m - len(molecules))):
        mid = g.next("Molecules")
        new_m.append(mid)
        g.insert("Molecules", ["Id", "AreaId", "Name", "DisplayName", "Type", "IsActive", "CreatedAt", "SortOrder"],
                 [(mid, areas_for_new[i % len(areas_for_new)], f"{g.label}-mol{i + 1}", f"{g.label} molecule {i + 1}", 0, 1, NOW, 20 + i)], label_column="Name")

    # shift types for new molecules: clones of molecule 1 / Alhut (MORNING, AFTERNOON, NIGHT) for each of the three job types
    tmpl = db.q("SELECT * FROM ShiftTypes WHERE MoleculeId = (SELECT Id FROM Molecules WHERE Name = 'Oren') AND JobTypeId = ? AND Key IN ('MORNING', 'AFTERNOON', 'NIGHT') ORDER BY Id",
                (base_jt["Alhut"]["Id"],))
    home_tmpl = db.q("SELECT * FROM ShiftTypes WHERE MoleculeId = (SELECT Id FROM Molecules WHERE Name = 'Oren') AND JobTypeId IS NULL AND Key IN ('HOME', 'HOME_AM') ORDER BY Id")
    for mid in new_m:
        aid = db.scalar("SELECT AreaId FROM Molecules WHERE Id = ?", (mid,))
        ensure_shift_types(g, mid, aid, area_jt[aid], tmpl)
        g.insert("ShiftTypes", ["Id", "AreaId", "CategoryId", "CompanyId", "CountsTowardHourLimits", "EligibleCompanyIds", "End", "IsBlocking", "JobTypeId", "Key",
                                "MoleculeId", "NameEn", "NameHe", "NameKey", "RequiresOfficerRank", "RowColor", "Scope", "ShiftGroupingId", "Start", "TechShiftType"],
                 [(g.next("ShiftTypes"), t["AreaId"], t["CategoryId"], None, t["CountsTowardHourLimits"], t["EligibleCompanyIds"], t["End"], t["IsBlocking"], None,
                   t["Key"], mid, t["NameEn"], t["NameHe"], t["NameKey"], t["RequiresOfficerRank"], t["RowColor"], t["Scope"], t["ShiftGroupingId"], t["Start"],
                   t["TechShiftType"]) for t in home_tmpl])

    # desks
    desks = db.scalar("SELECT COUNT(*) FROM Companies")
    want_d = p.get("desks", desks)
    workforce = [r["Id"] for r in db.q("SELECT Id FROM Molecules WHERE Type = 0 AND IsActive = 1 ORDER BY Id")]
    rows = []
    for i in range(max(0, want_d - desks)):
        cid = g.next("Companies")
        mid = workforce[i % len(workforce)]
        rows.append((cid, f"{g.label} desk {i + 1}", mid, f"{g.label}-desk-{i + 1}", f"{g.label}-desk-{i + 1}".lower(), 0, 50 + i, f"{g.label} דסק {i + 1}"))
    g.insert("Companies", ["Id", "DisplayName", "MoleculeId", "Name", "Slug", "IsHeadquarters", "SortOrder", "NameHe"], rows, label_column="Name")
    return area_jt


def ensure_shift_types(g, molecule_id, area_id, jt_map, tmpl):
    """MORNING / AFTERNOON / NIGHT for every job type of the profile in this molecule (cloned from the template rows)."""
    rows = []
    for name in JOB_TYPE_NAMES:
        jid = jt_map[name]
        have = {r["Key"] for r in db.q("SELECT Key FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId = ?", (molecule_id, jid))}
        for t in tmpl:
            if t["Key"] in have:
                continue
            rows.append((g.next("ShiftTypes"), t["AreaId"], t["CategoryId"], None, t["CountsTowardHourLimits"], t["EligibleCompanyIds"], t["End"], t["IsBlocking"],
                         jid, t["Key"], molecule_id, t["NameEn"], t["NameHe"], t["NameKey"], t["RequiresOfficerRank"], t["RowColor"], t["Scope"],
                         t["ShiftGroupingId"], t["Start"], t["TechShiftType"]))
    g.insert("ShiftTypes", ["Id", "AreaId", "CategoryId", "CompanyId", "CountsTowardHourLimits", "EligibleCompanyIds", "End", "IsBlocking", "JobTypeId", "Key",
                            "MoleculeId", "NameEn", "NameHe", "NameKey", "RequiresOfficerRank", "RowColor", "Scope", "ShiftGroupingId", "Start", "TechShiftType"], rows)


# ----------------------------------------------------------------------------------------------------------------------
# users and grants
# ----------------------------------------------------------------------------------------------------------------------
def make_users(g, area_jt):
    """New users per (molecule, desk, job type) up to the profile target. -> ``{(molecule, jt_name): [user dict]}`` for ALL
    eligible users (existing + new)."""
    p, rnd = g.prof, g.rnd
    ex = g.exemplar
    molecules = [r for r in db.q("SELECT Id, AreaId FROM Molecules WHERE Type = 0 AND IsActive = 1 ORDER BY Id")]
    scope = molecules if g.name == "rehearsal" else [m for m in molecules if m["Id"] == db.scalar("SELECT Id FROM Molecules WHERE Name = 'Oren'")]
    pool = {}
    for m in scope:
        jt = area_jt[m["AreaId"]]
        desks = workforce_desks(m["Id"])
        for name in JOB_TYPE_NAMES:
            pool[(m["Id"], name)] = [dict(Id=r["Id"], CompanyId=r["CompanyId"], DoesChores=r["DoesChores"]) for r in db.q(
                "SELECT Id, CompanyId, DoesChores FROM Users WHERE JobTypeId = ? AND DoesShifts = 1 AND IsActive = 1 AND Role = 2 AND CompanyId IN (%s)" % ",".join(str(d) for d in desks or [0]), (jt[name],))]
    existing_users = db.scalar("SELECT COUNT(*) FROM Users")
    if g.name == "dense":
        need = {k: max(0, p["rowsPerJobType"] - len(v)) for k, v in pool.items()}
    else:
        total_new = max(0, p["users"] - existing_users)
        weights = {k: 1.0 for k in pool}
        for k in weights:
            weights[k] = {"Alhut": 0.5, "BR": 0.2, "Text": 0.3}[k[1]]
        wsum = sum(weights.values())
        need = {k: int(total_new * w / wsum) for k, w in weights.items()}
        first = next(iter(need))
        need[first] += total_new - sum(need.values())          # rounding remainder: the profile total is exact
    user_rows, grant_rows, created = [], [], 0
    for (mid, name), count in need.items():
        area = next(m["AreaId"] for m in scope if m["Id"] == mid)
        jtid = area_jt[area][name]
        desks = workforce_desks(mid)
        for i in range(count):
            uid = g.next("Users")
            created += 1
            desk = desks[(uid + i) % len(desks)]
            chores = 1 if rnd.random() < 0.75 else 0
            user_rows.append((uid, desk, f"{g.label} user {created}", 1, f"qa-gen-{g.name}-{created}{GEN_DOMAIN}", 0, 1, 1, jtid, 0, ex["PasswordHash"], ex["PasswordSalt"],
                              rnd.choice((0, 0, 0, 1)), 2, ex["RoleTemplateId"], chores, rnd.choice((0, 1, 2)), 0, 0, "en-US"))
            pool[(mid, name)].append(dict(Id=uid, CompanyId=desk, DoesChores=chores))
            for gr in g.exemplar_grants:
                grant_rows.append((g.next("Grants"), uid, gr["GrantTypeId"], gr["ProjectId"],
                                   area if gr["AreaId"] is not None else None,
                                   mid if gr["MoleculeId"] is not None else None,
                                   gr["DepartmentId"],
                                   desk if gr["CompanyId"] is not None else None,
                                   jtid if gr["JobTypeId"] is not None else None,
                                   gr["CanOwn"], gr["CanGive"], None, NOW, None, gr["IsAutoGrant"]))
    g.insert("Users", ["Id", "CompanyId", "DisplayName", "DoesShifts", "Email", "FailedLoginAttempts", "HasCompletedOnboarding", "IsActive", "JobTypeId",
                       "MustChangePassword", "PasswordHash", "PasswordSalt", "Rank", "Role", "RoleTemplateId", "DoesChores", "Gender", "AccountType",
                       "SuppressSuccessToasts", "PreferredLanguage"], user_rows, label_column="DisplayName")
    g.insert("Grants", ["Id", "UserId", "GrantTypeId", "ProjectId", "AreaId", "MoleculeId", "DepartmentId", "CompanyId", "JobTypeId", "CanOwn", "CanGive",
                        "GrantedByUserId", "GrantedAt", "Notes", "IsAutoGrant"], grant_rows)
    return pool


# ----------------------------------------------------------------------------------------------------------------------
# calendar data
# ----------------------------------------------------------------------------------------------------------------------
def days_of(start, weeks):
    return [start + datetime.timedelta(days=i) for i in range(weeks * 7)]


def make_calendar_data(g, pool, area_jt, start):
    p, rnd = g.prof, g.rnd
    weeks = p["weeks"]
    first = start + datetime.timedelta(weeks=p.get("startOffsetWeeks", 0))
    days = days_of(first, weeks)
    iso = lambda d: d.isoformat()  # noqa: E731

    existing_inst = {(r["ShiftTypeId"], r["WorkDate"][:10]): r["Id"] for r in db.q("SELECT Id, ShiftTypeId, WorkDate FROM ShiftInstances")}
    existing_asg = {(r["ShiftInstanceId"], r["UserId"]) for r in db.q("SELECT ShiftInstanceId, UserId FROM ShiftAssignments")}
    duty_taken = {(r["UserId"], r["Date"][:10], r["Type"]) for r in db.q("SELECT UserId, Date, Type FROM OnDuties WHERE CanceledAt IS NULL")}

    inst_rows, asg_rows, chore_rows, duty_rows, off_rows = [], [], [], [], []

    def instance_for(shift_type_id, day, desk, staffing, name):
        key = (shift_type_id, iso(day))
        inst = existing_inst.get(key)
        if inst is None:
            inst = g.next("ShiftInstances")
            existing_inst[key] = inst
            inst_rows.append((inst, desk, 0, 0, name, None, None, shift_type_id, staffing, NOW, iso(day), None))
        return inst

    by_molecule, home_types = {}, {}
    for (mid, name), users in pool.items():
        by_molecule.setdefault(mid, {})[name] = users
    for mid, per_jt in by_molecule.items():
        area = db.scalar("SELECT AreaId FROM Molecules WHERE Id = ?", (mid,))
        desks = workforce_desks(mid)
        owner_desk = desks[0]
        home_types.setdefault(mid, {r["Key"]: r["Id"] for r in db.q(
            "SELECT Id, Key FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId IS NULL AND Key IN ('HOME', 'HOME_AM')", (mid,))})
        for name, users in per_jt.items():
            jtid = area_jt[area][name]
            types = db.q("SELECT Id, Key, NameEn FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId = ? AND Key IN ('MORNING', 'AFTERNOON', 'NIGHT') ORDER BY Id", (mid, jtid))
            if not types:
                continue
            per_day = max(len(types), round(len(users) * p["shiftStaffingPctPerDay"] / 100))
            for d in days:
                picked = rnd.sample(users, min(per_day, len(users)))
                for k, t in enumerate(types):
                    key = (t["Id"], iso(d))
                    inst = existing_inst.get(key)
                    if inst is None:
                        inst = g.next("ShiftInstances")
                        existing_inst[key] = inst
                        inst_rows.append((inst, owner_desk, 0, 0, t["NameEn"] or t["Key"], None, None, t["Id"], 3, NOW, iso(d), None))
                    for u in picked[k::len(types)]:
                        if (inst, u["Id"]) in existing_asg:
                            continue
                        existing_asg.add((inst, u["Id"]))
                        asg_rows.append((g.next("ShiftAssignments"), u["CompanyId"], NOW, 0, None, None, inst, None, None, u["Id"]))
                # chores
                chorers = [u for u in users if u["DoesChores"]]
                for u in rnd.sample(chorers, min(len(chorers), round(len(chorers) * p["chorePctPerDay"] / 100))):
                    chore_rows.append((g.next("Chores"), None, None, None, u["CompanyId"], NOW, g.admin, iso(d), mid, None, f"{g.label} chore", u["Id"], None, None, 480))
            # time off: pct of the users per week, one approved day (vacation) each
            for w in range(weeks):
                for u in rnd.sample(users, round(len(users) * p["timeOffPctUsersPerWeek"] / 100)):
                    day = first + datetime.timedelta(days=w * 7 + rnd.randrange(7))
                    rid = g.next("TimeOffRequests")
                    off_rows.append((rid, g.admin, u["CompanyId"], NOW, iso(day), None, None, 0, f"{g.label} time off", None, None, iso(day), 1, 0, u["Id"], None, None))
                    # An approved Vacation is MATERIALISED as HOME on each day + HOME_AM on the next (HomeMaterialiserService.ComputeDesiredRows).
                    # Without these rows the app backfills them one request at a time at start-up (~0.4 s each: 40 minutes for 5,900 requests).
                    for d2, key2 in ((day, "HOME"), (day + datetime.timedelta(days=1), "HOME_AM")):
                        st2 = home_types[mid].get(key2)
                        if st2 is None:
                            continue
                        inst2 = instance_for(st2, d2, u["CompanyId"], 99, key2)
                        if (inst2, u["Id"]) in existing_asg:
                            continue
                        existing_asg.add((inst2, u["Id"]))
                        asg_rows.append((g.next("ShiftAssignments"), u["CompanyId"], NOW, 0, None, None, inst2, rid, None, u["Id"]))
        # on-duty: dutiesPerDay rows per day among the molecule's users (Hakam=0 / Lead=1)
        all_users = [u for us in per_jt.values() for u in us]
        for d in days:
            for k in range(p["dutiesPerDay"]):
                u, typ = rnd.choice(all_users), k % 2
                if (u["Id"], iso(d), typ) in duty_taken:
                    continue
                duty_taken.add((u["Id"], iso(d), typ))
                duty_rows.append((g.next("OnDuties"), u["Id"], iso(d), typ, None, g.admin, NOW, None, None))

    # TimeOffRequests before ShiftAssignments: the materialised HOME rows reference them (FK SourceTimeOffRequestId)
    g.insert("ShiftInstances", ["Id", "CompanyId", "Concurrency", "IsDetached", "Name", "OriginalProgramId", "OverriddenFields", "ShiftTypeId", "StaffingRequired", "UpdatedAt", "WorkDate", "RowVersion"], inst_rows)
    g.insert("TimeOffRequests", ["Id", "ApproverId", "CompanyId", "CreatedAt", "EndDate", "FirstApprovalActedAt", "FirstApprovalActorId", "Private", "Reason", "SecondApprovalActedAt", "SecondApprovalActorId", "StartDate", "Status", "Type", "UserId", "Label", "LeaveGroupId"], off_rows, label_column="Reason")
    g.insert("ShiftAssignments", ["Id", "CompanyId", "CreatedAt", "IsTraineeShift", "Note", "RowVersion", "ShiftInstanceId", "SourceTimeOffRequestId", "TraineeUserId", "UserId"], asg_rows)
    g.insert("Chores", ["Id", "CanceledAt", "CanceledBy", "ChoreTypeId", "CompanyId", "CreatedAt", "CreatedBy", "Date", "MoleculeId", "Notes", "Title", "UserId", "EndTime", "StartTime", "WeightMinutes"], chore_rows, label_column="Title")
    g.insert("OnDuties", ["Id", "UserId", "Date", "Type", "Notes", "CreatedBy", "CreatedAt", "CanceledAt", "CanceledBy"], duty_rows)
    return days, by_molecule


def make_legacy_notes(g, by_molecule, area_jt, days):
    """Legacy A (day notes) / B (person text) / C (overview notes)."""
    p, rnd = g.prof, g.rnd
    leg = p["legacy"]
    a_rows, bc_rows = [], []
    calendars = [(mid, area_jt[db.scalar("SELECT AreaId FROM Molecules WHERE Id = ?", (mid,))][name], users, workforce_desks(mid)[0])
                 for mid, per_jt in by_molecule.items() for name, users in per_jt.items()]
    if "A_pctOfCalendarDays" in leg:      # dense: percentages
        for mid, jtid, users, desk in calendars:
            for d in days:
                if rnd.random() * 100 < leg["A_pctOfCalendarDays"]:
                    a_rows.append((g.next("CalendarDayNotes"), desk, NOW, g.admin, d.isoformat(), jtid, mid, None, f"{g.label} A note", None, None))
                for u in users:
                    r = rnd.random() * 100
                    if r < leg["B_pctOfPersonDayCells"]:
                        bc_rows.append((g.next("CalendarTextEntries"), u["Id"], d.isoformat(), f"{g.label} B text", u["CompanyId"], g.admin, NOW, 0, None))
                    elif r < leg["B_pctOfPersonDayCells"] + leg["C_pctOfPersonDayCells"]:
                        bc_rows.append((g.next("CalendarTextEntries"), u["Id"], d.isoformat(), f"{g.label} C note", u["CompanyId"], g.admin, NOW, 1, None))
    else:                                   # rehearsal: absolute counts, spread at random
        for _ in range(leg["A"]):
            mid, jtid, users, desk = rnd.choice(calendars)
            a_rows.append((g.next("CalendarDayNotes"), desk, NOW, g.admin, rnd.choice(days).isoformat(), jtid, mid, None, f"{g.label} A note", None, None))
        seen_c = set()
        for kind, entry_type in (("B", 0), ("C", 1)):
            made = 0
            while made < leg[kind]:
                mid, jtid, users, desk = rnd.choice(calendars)
                u, d = rnd.choice(users), rnd.choice(days).isoformat()
                if entry_type == 1:                                  # one overview note (C) per person and day
                    if (u["Id"], d) in seen_c:
                        continue
                    seen_c.add((u["Id"], d))
                bc_rows.append((g.next("CalendarTextEntries"), u["Id"], d, f"{g.label} {kind} text", u["CompanyId"], g.admin, NOW, entry_type, None))
                made += 1
    g.insert("CalendarDayNotes", ["Id", "CompanyId", "CreatedAt", "CreatedByUserId", "Date", "JobTypeId", "MoleculeId", "TabId", "Text", "UpdatedAt", "UpdatedByUserId"], a_rows, label_column="Text")
    g.insert("CalendarTextEntries", ["Id", "UserId", "Date", "Text", "CompanyId", "CreatedByUserId", "CreatedAt", "EntryType", "UpdatedAt"], bc_rows, label_column="Text")


def make_api_keys(g, by_molecule):
    n = g.prof.get("apiKeys", 0)
    if not n:
        return
    secret = g.cfg.hmac_secret
    if not secret:
        raise common.ConfigError("no hmacSecret in sm-notes-env.json: the API keys cannot be hashed like the instance does")
    no_request = g.prof.get("apiKeysWithoutRequestRow", 0)
    desks = [d for mid in by_molecule for d in workforce_desks(mid)]
    key_rows, req_rows = [], []
    for i in range(n):
        key = secrets.token_urlsafe(32)                       # never stored anywhere: only its hash reaches the DB
        digest = base64.b64encode(hmac.new(secret.encode("utf-8"), key.encode("utf-8"), hashlib.sha256).digest()).decode("ascii")
        kid = g.next("ApiKeys")
        desk = g.rnd.choice(desks)
        key_rows.append((kid, digest, desk, f"{g.label} key {i + 1}", "chore:read,onduty:read", 1, 100, g.admin, NOW, None, None, None))
        if i >= no_request:
            req_rows.append((g.next("ApiKeyRequests"), desk, g.admin, f"{g.label} key {i + 1}", "QA generated", "chore:read,onduty:read", 1, NOW, g.admin, NOW, None, kid, 100, "chore:read,onduty:read", None))
    g.insert("ApiKeys", ["Id", "KeyHash", "CompanyId", "Name", "Scopes", "IsActive", "RateLimitPerMinute", "CreatedBy", "CreatedAt", "ExpiresAt", "LastUsedAt", "PlainTextKey"], key_rows, label_column="Name")
    g.insert("ApiKeyRequests", ["Id", "CompanyId", "RequestedBy", "Name", "Description", "RequestedScopes", "Status", "RequestedAt", "ReviewedBy", "ReviewedAt", "ReviewNotes",
                                "GeneratedApiKeyId", "ApprovedRateLimit", "ApprovedScopes", "ApprovedExpiresAt"], req_rows, label_column="Name")


def make_drafts(g, by_molecule, area_jt, start):
    n = g.prof.get("openDrafts", 0)
    if not n:
        return
    rows, seen = [], set()
    calendars = [(mid, area_jt[db.scalar("SELECT AreaId FROM Molecules WHERE Id = ?", (mid,))][name], users) for mid, per_jt in by_molecule.items() for name, users in per_jt.items()]
    i = 0
    while len(rows) < n:
        mid, jtid, users = calendars[i % len(calendars)]
        owner = users[(i // len(calendars)) % len(users)]["Id"]
        week = start + datetime.timedelta(weeks=i % 2)
        key = (owner, mid, jtid, week)
        i += 1
        if key in seen:
            continue
        seen.add(key)
        rows.append((g.next("DraftSessions"), None, NOW, jtid, mid, owner, 0, 0, (week + datetime.timedelta(days=6)).isoformat(), week.isoformat()))
    g.insert("DraftSessions", ["Id", "AreaId", "CreatedAt", "JobTypeId", "MoleculeId", "OwnerUserId", "Status", "Surface", "WeekEnd", "WeekStart"], rows)


# ----------------------------------------------------------------------------------------------------------------------
def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--stage", required=True, choices=["pre", "post"])
    ap.add_argument("--profile", default="dense")
    ap.add_argument("--seed", type=int, default=20261017)
    args = ap.parse_args(argv)
    if args.stage == "post":
        print("--stage post (annotations, revisions, staged draft changes) is built in P0-06c, after the annotation schema exists.")
        return 64
    cfg = common.load_config(require_running=False)
    check_stopped(cfg)
    profile = load_profile(args.profile)
    window_start = db.first_clean_week(weeks=2)
    g = Gen(args.profile, profile, args.seed, cfg)
    t0 = time.time()
    area_jt = grow_organisation(g) if args.profile == "rehearsal" else {a["Id"]: {r["Name"]: r["Id"] for r in db.q("SELECT Id, Name FROM JobTypes WHERE AreaId = ? AND Name IN ('Alhut','BR','Text')", (a["Id"],))} for a in db.q("SELECT Id FROM Areas")}
    if args.profile == "dense":       # the BR job type has no shift types in the snapshot's molecule 1: clone the Alhut ones
        mol = db.scalar("SELECT Id FROM Molecules WHERE Name = 'Oren'")
        area = db.scalar("SELECT AreaId FROM Molecules WHERE Id = ?", (mol,))
        tmpl = db.q("SELECT * FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId = ? AND Key IN ('MORNING', 'AFTERNOON', 'NIGHT') ORDER BY Id", (mol, area_jt[area]["Alhut"]))
        ensure_shift_types(g, mol, area, area_jt[area], tmpl)
    pool = make_users(g, area_jt)
    days, by_molecule = make_calendar_data(g, pool, area_jt, window_start)
    make_legacy_notes(g, by_molecule, area_jt, days)
    make_api_keys(g, by_molecule)
    make_drafts(g, by_molecule, area_jt, window_start)

    summary = {"profile": args.profile, "stage": "pre", "seed": args.seed, "build": cfg.build_sha, "perfWindowStart": window_start.isoformat(),
               "dataFirstDay": days[0].isoformat(), "dataLastDay": days[-1].isoformat(), "insertedRows": g.counts, "elapsedSec": round(time.time() - t0, 1),
               "siteCounts": db.q(open(os.path.join(HERE, "site_counts.sql"), encoding="utf-8").read().strip())[0]}
    with open(MANIFEST, "w", encoding="utf-8") as f:
        json.dump(summary, f, indent=1)
    common.report(summary)
    return 0


if __name__ == "__main__":
    sys.exit(main())
