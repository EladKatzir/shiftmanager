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

``--stage post`` (P0-06c) writes the annotation rows on the MIGRATED schema of the same stopped copy: Free Texts + their revisions, Cell
Notes + their revisions and the staged draft changes of the open drafts, shaped exactly as ``CalendarAnnotationService`` /
``DraftAnnotationStaging`` write them (05 section 4, ``Models/Annotations``, migration ``AddCalendarAnnotations``). The copy made by
``-Build e02fd55`` has no annotation tables: start a build that carries the migration ONCE on the pre-stage copy (``run_isolated.ps1 -KeepDb``,
the app migrates at start-up), stop it, then run ``--stage post``. See ``README.md`` ("Synthetic data", "Performance baseline").
"""
import argparse
import base64
import bisect
import collections
import datetime
import hashlib
import hmac
import json
import os
import random
import secrets
import sys
import time
import uuid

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
NOW_DT = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)
NOW = NOW_DT.strftime("%Y-%m-%d %H:%M:%S.%f")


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


def eligible_users(job_type_id, desks):
    """The By-Person roster of one calendar as the generator sees it: active employees of the job type who do shifts, on the molecule's
    workforce desks (one definition for the pre stage, which tops the pool up, and the post stage, which annotates its cells)."""
    return [dict(Id=r["Id"], CompanyId=r["CompanyId"], DoesChores=r["DoesChores"]) for r in db.q(
        "SELECT Id, CompanyId, DoesChores FROM Users WHERE JobTypeId = ? AND DoesShifts = 1 AND IsActive = 1 AND Role = 2 AND CompanyId IN (%s)"
        % ",".join(str(d) for d in desks or [0]), (job_type_id,))]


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
            pool[(m["Id"], name)] = eligible_users(jt[name], desks)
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
# --stage post: annotations, revisions and staged draft changes (P0-06c) - on the MIGRATED schema of the pre-stage copy
# ----------------------------------------------------------------------------------------------------------------------
POST_TABLES = ("CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions", "DraftAnnotationChanges")
CAL_KIND = {"shifts": 1, "chores": 2, "onduty": 3, "overview": 4}          # AnnotationCalendarKind (Services/Annotations/CalendarIdentity.cs)
ANCHOR = {"header": 1, "person": 2, "slot": 3, "duty": 4}                  # AnnotationAnchorKind
CHANGE = {"created": 1, "edited": 2, "cleared": 3, "deleted": 4, "moderatorDeleted": 5}   # AnnotationChangeKind (Restored = 6 is not generated)
OP = {"freeTextSet": 1, "noteAdd": 2, "noteEdit": 3, "noteDelete": 4}      # DraftAnnotationOp
DELETION_AUTHOR, DELETION_MODERATOR = 1, 2                                  # NoteDeletionKind
PREVIEW_MAX = 200                                                           # AnnotationTextNormalizer.PreviewMaxLength
ANCHOR_COLS = ["ScopeKey", "CalendarKey", "TabId", "TabNameEn", "TabNameHe", "CalendarKind", "MoleculeId", "JobTypeId", "AreaId", "DeskCompanyId",
               "AnchorKind", "Date", "TargetId", "SubjectUserId", "ShiftTypeId"]
FT_COLS = ["Id"] + ANCHOR_COLS + ["Text", "Version", "CreatedAt", "CreatedByUserId", "UpdatedAt", "UpdatedByUserId"]
FTR_COLS = ["Id", "FreeTextId", "Version", "Text", "ChangeKind", "RestoredFromVersion", "ViaDraftSessionId", "EditorUserId", "EditedAt"]
NOTE_COLS = ["Id"] + ANCHOR_COLS + ["AuthorUserId", "Text", "Version", "CreatedAt", "UpdatedAt", "DeletedAt", "DeletedByUserId", "DeletionKind"]
NOTER_COLS = ["Id", "CellNoteId", "Version", "Text", "ChangeKind", "EditorUserId", "EditedAt", "ViaDraftSessionId"]
STAGED_COLS = ["Id", "DraftSessionId", "Op"] + ANCHOR_COLS + ["CellNoteId", "StagedNoteKey", "Text", "BaseVersion", "UpdatedAt"]

# Words without HTML-special characters (& < > " ') and inside the Basic Multilingual Plane, so the UTF-16 length the service sees is the Python
# length and an HTML-escaped preview has the same bytes as the stored text. Hebrew words keep the byte counts realistic for the site (2 bytes/char).
WORDS = ("shift swap approved", "on call tonight", "bring the radio", "training day", "handover at noon", "leave early", "cover needed", "new officer",
         "check the logbook", "meeting moved", "extra staffing", "night duty", "see the manager", "keys at the desk", "replaced by Dana", "half day",
         "משמרת לילה", "להביא קשר", "יום הדרכה", "החלפה מאושרת", "תורנות סופ״ש", "לבדוק יומן", "נדרש כיסוי", "ישיבה נדחתה",
         "מחליף את דנה", "חצי יום", "מפתחות במשרד", "קצין חדש")

Scope = collections.namedtuple("Scope", "kind key calendar_key molecule job_type area desk tab tab_en tab_he")


def shifts_scope(molecule, job_type, tab=None, tab_en=None, tab_he=None):
    base = f"shifts:{molecule}:{job_type}"
    return Scope("shifts", base + (f":tab{tab}" if tab else ""), base, molecule, job_type, None, None, tab, tab_en, tab_he)


def build_preview(text):
    """``AnnotationTextNormalizer.BuildPreview`` for text the generator writes (BMP only, so Python length == UTF-16 length): the whole text up
    to 200 characters, otherwise cut at the last whitespace before the limit (or the one AT the limit), trailing whitespace removed."""
    if len(text) <= PREVIEW_MAX:
        return text
    if text[PREVIEW_MAX].isspace():
        cut = PREVIEW_MAX
    else:
        cut = next((i for i in range(PREVIEW_MAX - 1, 0, -1) if text[i].isspace()), -1)
        if cut <= 0:
            cut = PREVIEW_MAX
    return text[:cut].rstrip()


def make_text(rnd, label, length):
    """Normalized annotation text carrying the QA label: no leading / trailing whitespace, no control characters except LF, BMP only."""
    out = label
    while len(out) < length:
        out += " " + rnd.choice(WORDS)
    if len(out) > 80 and rnd.random() < 0.08:                  # an occasional second line (the UI shows two)
        i = out.find(" ", len(label) + 20)
        if i > 0:
            out = out[:i] + "\n" + out[i + 1:]
    assert all(ord(c) < 0x10000 and (c >= " " or c == "\n") for c in out), "generated text left the normalized alphabet"
    return out.strip()


def ts(base, minutes):
    return (base + datetime.timedelta(minutes=minutes)).strftime("%Y-%m-%d %H:%M:%S.%f")


def recover_area_jt():
    """``{area: {job type name: id}}`` from the database (the pre stage names the job types of the areas it created ``QA-gen-...-<name>-a<area>``)."""
    out = {}
    for a in db.q("SELECT Id FROM Areas ORDER BY Id"):
        out[a["Id"]] = {}
        for name in JOB_TYPE_NAMES:
            jid = db.scalar("SELECT Id FROM JobTypes WHERE AreaId = ? AND (Name = ? OR Name LIKE ?) ORDER BY Id LIMIT 1", (a["Id"], name, f"QA-gen-%-{name}-a{a['Id']}"))
            if jid:
                out[a["Id"]][name] = jid
    return out


def build_universe(profile_name, area_jt, days):
    """The cells of the data window, per calendar: ``segments`` = ``{scope, anchor, targets, days}``; ``shift_roster`` = ``{(molecule, jt): [user ids]}``."""
    molecules = db.q("SELECT Id, AreaId FROM Molecules WHERE Type = 0 AND IsActive = 1 ORDER BY Id")
    if profile_name == "dense":
        oren = db.scalar("SELECT Id FROM Molecules WHERE Name = 'Oren'")
        molecules = [m for m in molecules if m["Id"] == oren]
    segments, shift_roster, onduty_areas = [], {}, set()
    for m in molecules:
        jt, desks = area_jt[m["AreaId"]], workforce_desks(m["Id"])
        by_desk, chore_users = {}, []
        for name in JOB_TYPE_NAMES:
            jid = jt.get(name)
            if not jid:
                continue
            users = eligible_users(jid, desks)
            if not users:
                continue
            scope = shifts_scope(m["Id"], jid)
            shift_roster[(m["Id"], jid)] = [u["Id"] for u in users]
            slots = [r["Id"] for r in db.q("SELECT Id FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId = ? AND Key IN ('MORNING', 'AFTERNOON', 'NIGHT') ORDER BY Id", (m["Id"], jid))]
            segments += [{"scope": scope, "anchor": "header", "targets": [0], "days": days},
                         {"scope": scope, "anchor": "person", "targets": [u["Id"] for u in users], "days": days}]
            if slots:
                segments.append({"scope": scope, "anchor": "slot", "targets": slots, "days": days})
            for u in users:
                by_desk.setdefault(u["CompanyId"], []).append(u["Id"])
                if u["DoesChores"]:
                    chore_users.append(u["Id"])
        if chore_users:
            chores = Scope("chores", f"chores:{m['Id']}", f"chores:{m['Id']}", m["Id"], None, None, None, None, None, None)
            segments += [{"scope": chores, "anchor": "header", "targets": [0], "days": days}, {"scope": chores, "anchor": "person", "targets": chore_users, "days": days}]
        if m["AreaId"] not in onduty_areas:
            onduty_areas.add(m["AreaId"])
            duty = Scope("onduty", f"onduty:{m['AreaId']}", f"onduty:{m['AreaId']}", None, None, m["AreaId"], None, None, None, None)
            segments += [{"scope": duty, "anchor": "header", "targets": [0], "days": days}, {"scope": duty, "anchor": "duty", "targets": [0, 1], "days": days}]
        for desk, uids in sorted(by_desk.items()):
            ov = Scope("overview", f"overview:{desk}", f"overview:{desk}", None, None, None, desk, None, None, None)
            segments += [{"scope": ov, "anchor": "header", "targets": [0], "days": days}, {"scope": ov, "anchor": "person", "targets": uids, "days": days}]
    return segments, shift_roster


class Universe:
    """Index space over every cell of every segment (``cell_at``), so K distinct cells can be drawn without listing millions of them."""

    def __init__(self, segments):
        self.segments, self.cum, total = segments, [], 0
        for s in segments:
            total += len(s["targets"]) * len(s["days"])
            self.cum.append(total)
        self.total = total

    def cell_at(self, i):
        si = bisect.bisect_right(self.cum, i)
        j = i - (self.cum[si - 1] if si else 0)
        s = self.segments[si]
        ti, di = divmod(j, len(s["days"]))
        return s["scope"], s["anchor"], s["days"][di], s["targets"][ti]


def draw(rnd, total, k, prefer=(), prefer_k=0):
    """K distinct indexes out of ``range(total)``; at least ``prefer_k`` of them from ``prefer`` (when it holds that many). Sorted."""
    k = min(k, total)
    chosen = set(rnd.sample(list(prefer), min(prefer_k, len(prefer)))) if prefer and prefer_k else set()
    while len(chosen) < k:
        chosen.update(rnd.sample(range(total), min(total, k - len(chosen))))
    return sorted(chosen)


class PostGen:
    """Builds the annotation rows in memory, in the shapes the service writes (versions, revisions, soft deletes), and the facts the
    performance test needs (which anchors carry content, how many preview bytes they render)."""

    def __init__(self, g, rnd):
        self.g, self.rnd = g, rnd
        self.rows = {t: [] for t in POST_TABLES}
        self.live_ft = {}          # (scope key, anchor, date, target) -> (text, version) of non-empty Free Texts
        self.live_notes = {}       # same key -> number of live notes
        self.notes_by_scope = {}   # scope key -> [(note id, date, anchor, target, version, scope)] of live notes (for the staged edits / deletes)
        self.all_ft = {}           # same key as live_ft -> version of every Free Text row (also cleared ones)
        self.authors = [g.admin]
        self.stats = {"freeTexts": 0, "freeTextsCleared": 0, "freeTextChars": 0, "freeTextsWithEditHistory": 0, "cellNotes": 0, "cellNotesLive": 0,
                      "cellNotesAuthorDeleted": 0, "cellNotesModeratorDeleted": 0, "cellNoteChars": 0}

    # -- shared pieces ---------------------------------------------------------------------------------------------------
    def anchor_block(self, scope, anchor, date, target):
        subject = target if anchor == "person" else None
        shift_type = target if anchor == "slot" else None
        return [scope.key, scope.calendar_key, scope.tab, scope.tab_en, scope.tab_he, CAL_KIND[scope.kind], scope.molecule, scope.job_type,
                scope.area, scope.desk, ANCHOR[anchor], date.isoformat(), target, subject, shift_type]

    def author(self):
        return self.rnd.choice(self.authors)

    def when(self):
        """A creation time somewhere in the 30 days before the run."""
        return NOW_DT - datetime.timedelta(minutes=self.rnd.randrange(60, 30 * 24 * 60))

    def free_text_length(self):
        r = self.rnd
        return r.randint(40, 160) if r.random() < 0.88 else r.randint(200, 420)       # mean ~125 characters

    # -- Free Text ---------------------------------------------------------------------------------------------------------
    def add_free_text(self, scope, anchor, date, target):
        rnd, label = self.rnd, self.g.label
        fid = self.g.next("CalendarFreeTexts")
        texts = [make_text(rnd, label, self.free_text_length())]
        kinds = ["created"]
        r = rnd.random()
        if r < 0.17:                                          # one edit
            texts.append(make_text(rnd, label, self.free_text_length()))
            kinds.append("edited")
        elif r < 0.22:                                        # two edits
            for _ in range(2):
                texts.append(make_text(rnd, label, self.free_text_length()))
                kinds.append("edited")
        elif r < 0.25:                                        # saved empty: the row and its history stay (Cleared)
            texts.append("")
            kinds.append("cleared")
        t0, editors, minutes = self.when(), [self.author()], [0]
        for _ in texts[1:]:
            editors.append(self.author())
            minutes.append(minutes[-1] + rnd.randrange(5, 3000))
        for v, (text, kind) in enumerate(zip(texts, kinds), start=1):
            self.rows["CalendarFreeTextRevisions"].append([self.g.next("CalendarFreeTextRevisions"), fid, v, text, CHANGE[kind], None, None, editors[v - 1], ts(t0, minutes[v - 1])])
        final, version = texts[-1], len(texts)
        self.rows["CalendarFreeTexts"].append([fid] + self.anchor_block(scope, anchor, date, target) + [final, version, ts(t0, 0), editors[0], ts(t0, minutes[-1]), editors[-1]])
        key = (scope.key, anchor, date, target)
        self.all_ft[key] = version
        self.stats["freeTexts"] += 1
        self.stats["freeTextsWithEditHistory"] += version > 1
        if final:
            self.live_ft[key] = (final, version)
            self.stats["freeTextChars"] += len(final)
        else:
            self.stats["freeTextsCleared"] += 1

    # -- Cell Notes --------------------------------------------------------------------------------------------------------
    def add_cell_note(self, scope, anchor, date, target):
        rnd, label = self.rnd, self.g.label
        nid = self.g.next("CalendarCellNotes")
        text = make_text(rnd, label, rnd.randint(20, 200))
        t0, author = self.when(), self.author()
        revisions = [(1, text, "created", author, 0)]
        deleted_by = deletion = None
        r = rnd.random()
        if r < 0.10:                                          # edited once
            text = make_text(rnd, label, rnd.randint(20, 200))
            revisions.append((2, text, "edited", author, rnd.randrange(5, 3000)))
        elif r < 0.15:                                        # deleted by its author (the text stays in the row and in every revision)
            revisions.append((2, text, "deleted", author, rnd.randrange(5, 3000)))
            deleted_by, deletion = author, DELETION_AUTHOR
            self.stats["cellNotesAuthorDeleted"] += 1
        elif r < 0.16:                                        # deleted by a moderator
            revisions.append((2, text, "moderatorDeleted", self.g.admin, rnd.randrange(5, 3000)))
            deleted_by, deletion = self.g.admin, DELETION_MODERATOR
            self.stats["cellNotesModeratorDeleted"] += 1
        for v, rtext, kind, editor, mins in revisions:
            self.rows["CalendarCellNoteRevisions"].append([self.g.next("CalendarCellNoteRevisions"), nid, v, rtext, CHANGE[kind], editor, ts(t0, mins), None])
        last_minutes = revisions[-1][4]
        deleted_at = ts(t0, last_minutes) if deletion else None
        version = revisions[-1][0]
        self.rows["CalendarCellNotes"].append([nid] + self.anchor_block(scope, anchor, date, target)
                                              + [author, text, version, ts(t0, 0), ts(t0, last_minutes), deleted_at, deleted_by, deletion])
        key = (scope.key, anchor, date, target)
        self.stats["cellNotes"] += 1
        self.stats["cellNoteChars"] += len(text)
        if not deletion:
            self.stats["cellNotesLive"] += 1
            self.live_notes[key] = self.live_notes.get(key, 0) + 1
            self.notes_by_scope.setdefault(scope.key, []).append((nid, date, anchor, target, version, scope))

    # -- staged draft changes ----------------------------------------------------------------------------------------------
    def stage(self, drafts, shift_scopes, shift_roster, per_draft):
        """Staged changes for the open Shifts drafts: FreeTextSet / NoteAdd / NoteEdit / NoteDelete in turn, inside the draft's week and calendar
        (the partial unique indexes allow one FreeTextSet per anchor and draft and one NoteEdit / NoteDelete per live note and draft)."""
        rnd, label, rows = self.rnd, self.g.label, self.rows["DraftAnnotationChanges"]
        by_op = {k: 0 for k in OP}
        staged_drafts = 0
        for d in drafts:
            scope = shift_scopes.get((d["MoleculeId"], d["JobTypeId"]))
            roster = shift_roster.get((d["MoleculeId"], d["JobTypeId"]))
            if scope is None or not roster:
                continue
            week = [datetime.date.fromisoformat(d["WeekStart"][:10]) + datetime.timedelta(days=i) for i in range(7)]
            used_notes, used_headers, made = set(), set(), 0
            for k in range(per_draft):
                op = ("freeTextSet", "noteAdd", "noteEdit", "noteDelete")[k % 4]
                row = [self.g.next("DraftAnnotationChanges"), d["Id"], OP[op]]
                if op == "freeTextSet":
                    date = rnd.choice(week)
                    if date in used_headers:
                        continue
                    used_headers.add(date)
                    rows.append(row + self.anchor_block(scope, "header", date, 0) + [None, None, make_text(rnd, label, 90), self.all_ft.get((scope.key, "header", date, 0), 0), NOW])
                elif op == "noteAdd":
                    date, target = rnd.choice(week), rnd.choice(roster)
                    rows.append(row + self.anchor_block(scope, "person", date, target)
                                + [None, str(uuid.UUID(int=rnd.getrandbits(128), version=4)).upper(), make_text(rnd, label, 80), 0, NOW])
                else:
                    live = [n for n in self.notes_by_scope.get(scope.key, []) if n[1] in week and n[0] not in used_notes]
                    if not live:
                        continue
                    nid, date, anchor, target, version, _ = rnd.choice(live)
                    used_notes.add(nid)
                    text = make_text(rnd, label, 70) if op == "noteEdit" else None         # NoteDelete carries no text
                    rows.append(row + self.anchor_block(scope, anchor, date, target) + [nid, None, text, version, NOW])
                by_op[op] += 1
                made += 1
            staged_drafts += bool(made)
        return {"draftsWithStagedChanges": staged_drafts, "changes": sum(by_op.values()), "byOp": by_op}

    # -- facts for the performance test ------------------------------------------------------------------------------------
    def window_facts(self, first, last):
        """Per calendar and anchor kind, inside ``[first, last]``: the anchors a range read of the calendar level would return (own content or
        content of a tab level) and the UTF-8 bytes of their rendered previews (own level, and the tab levels shown as inherited lines)."""
        cells, own, inherited, with_ft, with_notes = {}, {}, {}, {}, {}

        def add(key, bucket):
            scope_key, anchor, date, target = key
            if not first <= date <= last:
                return None
            cal = scope_key.split(":tab")[0]
            cells.setdefault((cal, anchor), set()).add((date, target))
            bucket.setdefault((cal, anchor), set()).add((date, target))
            return cal, anchor

        for key, (text, _version) in self.live_ft.items():
            hit = add(key, with_ft)
            if hit:
                size = len(build_preview(text).encode("utf-8"))
                sink = inherited if ":tab" in key[0] else own
                sink[hit] = sink.get(hit, 0) + size
        for key in self.live_notes:
            add(key, with_notes)
        out = {}
        for (cal, anchor), anchors in sorted(cells.items()):
            out.setdefault(cal, {})[anchor] = {"cells": len(anchors), "previewBytes": own.get((cal, anchor), 0), "inheritedPreviewBytes": inherited.get((cal, anchor), 0),
                                                "withFreeText": len(with_ft.get((cal, anchor), ())), "withNotes": len(with_notes.get((cal, anchor), ()))}
        return out


def check_post_ready(cfg, profile_name):
    """The post stage needs: a stopped copy, a migrated schema, the pre stage's manifest for THIS copy and no annotation rows yet."""
    if cfg.running:
        raise common.ConfigError("sm-notes-env.json says the instance is running: stop it (stop_isolated.ps1) - the generator writes SQLite directly")
    pids = common.listening_pids()
    if pids:
        raise common.ConfigError(f"something listens on 127.0.0.1:{common.ISOLATED_PORT} (PID {pids}); the generator writes SQLite directly and needs the instance stopped")
    missing = [t for t in POST_TABLES if not db.table_exists(t)]
    if missing:
        raise common.ConfigError(f"the copy has no annotation tables ({', '.join(missing)}): it still has the e02fd55 schema. Start a build that carries the "
                                 "AddCalendarAnnotations migration once on this copy (run_isolated.ps1 -KeepDb; the app migrates at start-up), stop it, then run --stage post.")
    if not os.path.exists(MANIFEST):
        raise common.ConfigError(f"{MANIFEST} does not exist: run --stage pre first (on the same copy)")
    with open(MANIFEST, encoding="utf-8") as f:
        manifest = json.load(f)
    if manifest.get("profile") != profile_name:
        raise common.ConfigError(f"the manifest was written for profile {manifest.get('profile')!r}, not {profile_name!r}")
    users, want = db.count("Users", "Email LIKE 'qa-gen-%'"), manifest.get("insertedRows", {}).get("Users")
    if not users or users != want:
        raise common.ConfigError(f"dense_manifest.json does not belong to this database copy: {users} generated users here, the manifest recorded {want}")
    if "post" in manifest:
        raise common.ConfigError("the manifest already has a post stage: make a fresh copy and run the pre stage again")
    held = {t: db.count(t) for t in POST_TABLES if db.count(t)}
    if held:
        raise common.ConfigError(f"the copy already holds annotation rows {held}: make a fresh copy and run the pre stage again")
    return manifest


def run_post(args, cfg):
    manifest = check_post_ready(cfg, args.profile)
    post = load_profile(args.profile).get("post")
    if not post:
        raise common.ConfigError(f"profile {args.profile!r} has no 'post' sizes in sizes.json")
    t0 = time.time()
    g = Gen(args.profile, load_profile(args.profile), args.seed + 1, cfg)      # ids, label, QA-labelled inserts; the post stage draws from its own seed
    rnd = g.rnd
    counts_sql = open(os.path.join(HERE, "site_counts.sql"), encoding="utf-8").read().strip()
    site_before = db.q(counts_sql)[0]
    first, last = datetime.date.fromisoformat(manifest["dataFirstDay"]), datetime.date.fromisoformat(manifest["dataLastDay"])
    perf_first = datetime.date.fromisoformat(manifest["perfWindowStart"])
    perf_last = perf_first + datetime.timedelta(days=13)
    days = days_of(first, ((last - first).days + 1) // 7)
    segments, shift_roster = build_universe(args.profile, recover_area_jt(), days)
    uni = Universe(segments)
    if not uni.total:
        raise common.ConfigError("the copy has no calendar cells to annotate (no generated roster found): was --stage pre run on it?")
    gen = PostGen(g, rnd)
    roster_users = sorted({u for ids in shift_roster.values() for u in ids})
    gen.authors += rnd.sample(roster_users, min(20, len(roster_users)))

    # legacy cells (written by the pre stage): person-days with a B/C text entry and shifts date headers with an A day note
    legacy_idx, legacy_pct = [], post.get("legacyMigratedPctOfCells", 0)
    if legacy_pct:
        b_c = {(r["UserId"], r["Date"][:10]) for r in db.q("SELECT UserId, Date FROM CalendarTextEntries WHERE Text LIKE 'QA-gen-%'")}
        a_notes = {(r["MoleculeId"], r["JobTypeId"], r["Date"][:10]) for r in db.q("SELECT MoleculeId, JobTypeId, Date FROM CalendarDayNotes WHERE Text LIKE 'QA-gen-%'")}
        for i in range(uni.total):
            scope, anchor, date, target = uni.cell_at(i)
            if (anchor == "person" and (target, date.isoformat()) in b_c) or \
               (anchor == "header" and scope.kind == "shifts" and (scope.molecule, scope.job_type, date.isoformat()) in a_notes):
                legacy_idx.append(i)

    # how many cells carry a Free Text / Cell Notes
    if "freeTextPctOfCells" in post:
        k_ft = round(uni.total * post["freeTextPctOfCells"] / 100)
        per_cell = post["cellNotesPerCell"]
        k_note_cells = round(uni.total * post["cellNotesPctOfCells"] / 100)
        notes_total = k_note_cells * per_cell
    else:
        k_ft, per_cell, notes_total = post["freeTexts"], post.get("cellNotesPerCell", 3), post["cellNotes"]
        k_note_cells = -(-notes_total // per_cell)
    ft_cells = draw(rnd, uni.total, k_ft, prefer=legacy_idx, prefer_k=round(k_ft * legacy_pct / 100))
    note_cells = draw(rnd, uni.total, k_note_cells)
    for i in ft_cells:
        gen.add_free_text(*uni.cell_at(i))
    remaining = notes_total
    for i in note_cells:
        n = min(per_cell, remaining)
        for _ in range(n):
            gen.add_cell_note(*uni.cell_at(i))
        remaining -= n

    # tab levels (Shifts calendars that have active tabs): a Free Text on the date header of a share of the days - what the All level shows as inherited lines
    tab_pct, tab_rows = post.get("tabHeaderPct", 0), 0
    if tab_pct:
        for (mid, jid) in sorted(shift_roster):
            for tab in db.q("SELECT Id, NameEn, NameHe FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ? AND IsActive = 1 ORDER BY Id", (mid, jid)):
                for d in days:
                    if rnd.random() * 100 < tab_pct:
                        gen.add_free_text(shifts_scope(mid, jid, tab["Id"], tab["NameEn"], tab["NameHe"]), "header", d, 0)
                        tab_rows += 1

    # staged changes of the open Shifts drafts
    drafts = db.q("SELECT Id, OwnerUserId, MoleculeId, JobTypeId, WeekStart FROM DraftSessions WHERE Surface = 0 AND Status = 0 AND MoleculeId IS NOT NULL AND JobTypeId IS NOT NULL ORDER BY Id")
    staged = gen.stage(drafts, {key: shifts_scope(*key) for key in shift_roster}, shift_roster, post.get("stagedPerDraft", 0))

    # write: parents before children (revisions reference their rows, staged changes reference notes and drafts)
    g.insert("CalendarFreeTexts", FT_COLS, gen.rows["CalendarFreeTexts"])
    g.insert("CalendarFreeTextRevisions", FTR_COLS, gen.rows["CalendarFreeTextRevisions"])
    g.insert("CalendarCellNotes", NOTE_COLS, gen.rows["CalendarCellNotes"], label_column="Text")
    g.insert("CalendarCellNoteRevisions", NOTER_COLS, gen.rows["CalendarCellNoteRevisions"], label_column="Text")
    g.insert("DraftAnnotationChanges", STAGED_COLS, gen.rows["DraftAnnotationChanges"])

    # verify what was written
    problems = []
    fk = db.q("PRAGMA foreign_key_check")
    if fk:
        problems.append(f"foreign_key_check reports {len(fk)} violation(s), first: {dict(fk[0])}")
    rows_now = {t: db.count(t) for t in POST_TABLES}
    for t in POST_TABLES:
        if rows_now[t] != len(gen.rows[t]):
            problems.append(f"{t}: {rows_now[t]} rows in the database, {len(gen.rows[t])} generated")
    integrity = db.scalar("PRAGMA integrity_check")
    if integrity != "ok":
        problems.append(f"integrity_check: {integrity}")
    if problems:
        raise common.ConfigError("the post stage wrote an inconsistent copy - make a fresh copy and run again. " + "; ".join(problems))

    legacy_set = set(legacy_idx)
    overlap = sum(1 for i in ft_cells if i in legacy_set)
    stats = gen.stats
    summary = {
        "stage": "post", "profile": args.profile, "seed": args.seed + 1, "build": cfg.build_sha, "migration": db.latest_migration(),
        "generatedAt": NOW, "elapsedSec": round(time.time() - t0, 1),
        "universeCells": uni.total, "freeTextCells": len(ft_cells), "cellNoteCells": len(note_cells), "tabLevelFreeTexts": tab_rows,
        "insertedRows": {t: len(gen.rows[t]) for t in POST_TABLES}, "annotationRows": rows_now,
        "freeText": {"rows": stats["freeTexts"], "current": len(gen.live_ft), "cleared": stats["freeTextsCleared"], "withEditHistory": stats["freeTextsWithEditHistory"],
                     "avgChars": round(stats["freeTextChars"] / max(1, len(gen.live_ft)), 1)},
        "cellNotes": {"rows": stats["cellNotes"], "live": stats["cellNotesLive"], "authorDeleted": stats["cellNotesAuthorDeleted"],
                      "moderatorDeleted": stats["cellNotesModeratorDeleted"], "avgChars": round(stats["cellNoteChars"] / max(1, stats["cellNotes"]), 1)},
        "legacy": {"legacyCells": len(legacy_idx), "freeTextCellsOnALegacyCell": overlap, "sharePct": round(100 * overlap / max(1, len(ft_cells)), 1), "requestedMinPct": legacy_pct},
        "staged": staged,
        "window": {"first": first.isoformat(), "last": last.isoformat(), "perfFirst": perf_first.isoformat(), "perfLast": perf_last.isoformat()},
        "annotated": gen.window_facts(perf_first, perf_last),
        "siteCounts": db.q(counts_sql)[0], "siteCountsBeforePost": site_before,
    }
    manifest["post"] = summary
    with open(MANIFEST, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=1)
    shown = {k: v for k, v in summary.items() if k != "annotated"}
    shown["annotatedCalendars"] = len(summary["annotated"])
    common.report(shown)
    return 0


# ----------------------------------------------------------------------------------------------------------------------
def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--stage", required=True, choices=["pre", "post"])
    ap.add_argument("--profile", default="dense")
    ap.add_argument("--seed", type=int, default=20261017)
    args = ap.parse_args(argv)
    cfg = common.load_config(require_running=False)
    if args.stage == "post":
        return run_post(args, cfg)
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

    summary = {"profile": args.profile, "stage": "pre", "seed": args.seed, "build": cfg.build_sha,
               # which file the copy came from (the perf baselines tie their data files back to the frozen snapshot through this) and its schema
               "snapshotSha256": cfg.source_sha256, "sourceIsFrozenSnapshot": bool(cfg.raw.get("sourceIsFrozenSnapshot")), "migration": db.latest_migration(),
               "perfWindowStart": window_start.isoformat(),
               "dataFirstDay": days[0].isoformat(), "dataLastDay": days[-1].isoformat(), "insertedRows": g.counts, "elapsedSec": round(time.time() - t0, 1),
               "siteCounts": db.q(open(os.path.join(HERE, "site_counts.sql"), encoding="utf-8").read().strip())[0]}
    with open(MANIFEST, "w", encoding="utf-8") as f:
        json.dump(summary, f, indent=1)
    common.report(summary)
    return 0


if __name__ == "__main__":
    sys.exit(main())
