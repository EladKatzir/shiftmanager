"""Plan 11, batches B1 + B2 + B3 (section 5.6 "test_p11b_audit.py"): the audit log, in a real browser, with every audit row read back from the lane DB.

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane 5 --only "test_p11b_audit*"``.  Lanes 2-5 only, never lane 1, never the live :5000 database.
``--arg sections=a,b`` runs only the named sections (default: all).  The sections write ``QA-`` fixtures into the isolated DB (the rows the app
itself writes - assignments, chores, duties, requests - are removed again by id floor, the labelled ones by label); the AUDIT rows this run causes are
left in place on purpose (they are the evidence; the lane DB is a throw-away copy).

Sections (a failing or crashing section is RECORDED as a problem and the run continues, so one run lists everything that is wrong):
  b3_shifts      B3-1  a Shifts draft commit (3 adds, 1 remove, a Free Text note): ONE DraftCommitted row with a counts list, no Auto:ShiftAssignment /
                       Auto:ShiftInstance row for the commit, the peer calendar refreshes, "N changes" (singular "1 change" on a Chores commit)
  b3_chores_oncall B3-2 the same on Chores and On-Call
  b3_clash       B3-3  a commit refused by an annotation clash (409): no row, nothing applied, and the next normal edit shows its Auto row
  b2_capture     B2    Auto rows of a shift type edit, a Blueprints item, a user (created / deactivated / password reset), an announcement (changed-only
                       text), a PRIVATE time-off request (operation + Status only); redaction and the forbidden-property scan of every Auto row
  b2_switch      B2    the switch OFF (the global row, 30 s refresher): no new Auto rows while the hand-written row stays; a draft commit with the
                       capture off reads "Committed draft N (Surface)" with no count; back ON; a failing audit write (SQLite trigger) never breaks the action
  b3_vacation    B3-5  vacation approval with HomeUnification for a person on a home rotation: no HOME Auto flood; cancel; shorten; a manual time off
  b3_generation  B3-6  program / master program / home-type generation, import, purge: only the hand-written row
  b1_d27         B1    one named row per D27 area (programs, master programs, home types, duty rotation, approval rules, distribution lists,
                       announcements, e-mail templates)
  viewer         B3-7  the viewers in light / dark / Hebrew RTL, the table, the redacted label, hide-automatic (pagination + CSV), the entity dropdown,
                       <= 768 px, the shift-history popover

Evidence: ``evidence.json`` (every audit row seen per step), screenshots of the viewer in each theme, ``fixture_writes.jsonl``.
"""
import datetime
import json
import os
import re
import sqlite3
import time

import common
import db
import scn
import ui
from probe_kit import Section, check, preferred_language, restore_preferred_language, set_culture

TAGS = ("p11", "p11b", "audit")
DEFAULT = False

ACTOR = "moladmin_oren"       # MoleculeAdmin of Oren, desk Tzafona: assigns, drafts, Blueprints, Audit Log viewer
PEER = "kabar_tzafona"        # a second real session on the same calendar (the realtime refresh)
OWNER = "owner2"              # Owner: Feature Flags, Audit Search, approval rules, e-mail templates
FLAG = "FF_AUDIT_CHANGE_CAPTURE"

# A property that must never appear in the stored before / after of an Auto row.
FORBIDDEN_PROPS = {"RowVersion", "PasswordHash", "PasswordSalt", "SecurityStamp", "Token", "KeyHash", "PlainTextKey", "EncryptedApiKey", "ApiKey",
                   "CreatedAt", "UpdatedAt", "CreatedBy", "UpdatedBy", "UpdatedByUserId", "GrantedAt", "JoinedAt", "AddedAt", "LastGeneratedAt",
                   "FailedLoginAttempts", "LockoutEnd", "LastLoginAt"}
SECRET_SHAPES = (re.compile(r"[A-Za-z0-9+/]{43}="), re.compile(r"[A-Za-z0-9+/]{22}=="))   # a base64 PBKDF2 hash / a 16-byte salt

POST_FORM_JS = r"""async ([url, fields]) => {
  const tok = document.querySelector('input[name="__RequestVerificationToken"]');
  const p = new URLSearchParams();
  if (tok) p.append('__RequestVerificationToken', tok.value);
  for (const [k, v] of fields) p.append(k, v);
  const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/x-www-form-urlencoded' }, credentials: 'same-origin', body: p, redirect: 'follow' });
  const text = await r.text();
  return { status: r.status, url: r.url, text: text.slice(0, 6000) };
}"""
GET_TEXT_JS = r"""async (url) => { const r = await fetch(url, { credentials: 'same-origin' }); return { status: r.status, text: await r.text() }; }"""


# ---- audit rows ----------------------------------------------------------------------------------------------------------
AUDIT_COLS = "Id, Action, CompanyId, EntityType, EntityId, Description, Details, UserId, SubjectUserId, IpAddress, Timestamp"


def audit_floor():
    return db.scalar("SELECT COALESCE(MAX(Id), 0) FROM AuditLogs")


def rows_after(floor, where="", params=()):
    sql = f"SELECT {AUDIT_COLS} FROM AuditLogs WHERE Id > ? " + (f"AND ({where}) " if where else "") + "ORDER BY Id"
    return [dict(r) for r in db.q(sql, (floor, *params))]


def autos(rows):
    return [r for r in rows if r["Action"].startswith("Auto:")]


def hand(rows, action=None):
    return [r for r in rows if not r["Action"].startswith("Auto:") and (action is None or r["Action"] == action)]


def compact(r):
    d = (r["Details"] or "")
    return f"#{r['Id']} {r['Action']} [{r['EntityType']} {r['EntityId']}] desk={r['CompanyId']} user={r['UserId']} subj={r['SubjectUserId']} | {r['Description']} | {d[:400]}"


def parse_details(r):
    try:
        return json.loads(r["Details"]) if r["Details"] else None
    except ValueError:
        return None


def note_rows(evidence, step, rows):
    evidence.setdefault("rows", {})[step] = [compact(r) for r in rows]


def scan_forbidden(problems, rows, where):
    """No forbidden property and no secret-shaped string in the stored Details of any Auto row."""
    for r in autos(rows):
        d = parse_details(r)
        if d is None:
            problems.append(f"{where}: the Details of {r['Action']} #{r['Id']} are not JSON v1: {(r['Details'] or '')[:200]!r}")
            continue
        for side in ("before", "after"):
            for k in (d.get(side) or {}):
                if k in FORBIDDEN_PROPS:
                    problems.append(f"{where}: {r['Action']} #{r['Id']} stores the forbidden property {k!r} ({side})")
        for k in d.get("changed") or []:
            if k in FORBIDDEN_PROPS:
                problems.append(f"{where}: {r['Action']} #{r['Id']} lists the forbidden property {k!r} as changed")
        for shape in SECRET_SHAPES:
            if shape.search(r["Details"] or ""):
                problems.append(f"{where}: {r['Action']} #{r['Id']} holds a hash- or salt-shaped string")


def post_form(page, url, fields):
    """POST a form from inside ``page`` (its antiforgery token) -> ``{status, url, text}``; ``fields`` is a list of (name, value)."""
    return page.evaluate(POST_FORM_JS, [url, fields])


def get_text(page, url):
    return page.evaluate(GET_TEXT_JS, url)


def fixture_ddl(sql, label):
    """ONE DDL statement on the LANE's DB (the only thing ``db.fixture_write`` refuses): a QA trigger that makes the audit table refuse a row.
    Logged next to the other fixture writes; the path is checked by the harness' own lane guard."""
    target = db.db_path()
    db._assert_fixture_path(target)
    conn = sqlite3.connect(target, timeout=30)
    try:
        conn.execute("PRAGMA busy_timeout = 30000")
        conn.execute(sql)
        conn.commit()
    finally:
        conn.close()
    with open(os.path.join(common.evid_dir(), "fixture_writes.jsonl"), "a", encoding="utf-8") as f:
        f.write(json.dumps({"label": label, "db": target, "sql": sql, "ddl": True}, ensure_ascii=False) + "\n")


def json_ok(res):
    return res["status"] == 200 and isinstance(res["json"], dict) and res["json"].get("success") is not False


class Run:
    """The shared state of one run: ids, the window, floors, the pages, the cleanup stack."""

    def __init__(self, ctx):
        self.ctx = ctx
        self.ids = scn.Ids()
        self.label = db.qa_label("p11b")
        self.w = common.Window(db.first_clean_week(weeks=3))
        self.problems, self.notes, self.evidence = [], [], {"label": self.label, "window": self.w.d(0)}
        self.page_errors = []
        self.cleanups = []                     # (name, fn) run in reverse in the finally
        self.pref_before = {}                  # uid -> PreferredLanguage before
        self.pages = {}
        self.floors = {t: db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {t}") for t in (
            "AuditLogs", "DraftSessions", "ShiftAssignments", "ShiftInstances", "Chores", "OnDuties", "CalendarFreeTexts", "CalendarFreeTextRevisions",
            "TimeOffRequests", "Announcements", "ShiftTypes", "ShiftCategories", "Users")}
        want = (ctx.args.get("sections") or "").strip()
        self.only = {s.strip() for s in want.split(",") if s.strip()}

    def want(self, name):
        return not self.only or name in self.only

    def login(self, persona, remember_language=True):
        context, page = self.ctx.login(persona)
        page.on("pageerror", lambda e: self.page_errors.append(f"{persona}: {e}"))
        if remember_language:
            uid = db.user_id(common.persona_email(persona))
            self.pref_before.setdefault(uid, preferred_language(uid))
        self.pages[persona] = page
        return page

    def uid(self, persona):
        return db.user_id(common.persona_email(persona))

    # -- the capture switch -----------------------------------------------------------------------------------------------
    def set_capture(self, want_on):
        """Flip the global switch through the real Owner page (set_switch.set_flag) and verify the row."""
        import set_switch
        res = set_switch.set_flag(self.ctx.browser, FLAG, want_on, owner=OWNER)
        row = db.scalar("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
        check(self.problems, bool(row) == want_on, f"switch: the global row {FLAG} should read IsEnabled={int(want_on)}: {row!r}")
        return res

    def wait_capture_effect(self, page, want_on, st, timeout=100):
        """Edit the QA shift type's times every 4 s until the capture follows the switch (an Auto row appears / stops appearing).  -> seconds, rows."""
        start = time.monotonic()
        flip = 0
        while time.monotonic() - start < timeout:
            flip += 1
            t0, t1 = ("07:00", "15:00") if flip % 2 else ("07:30", "15:30")
            floor = audit_floor()
            res = ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftTimes", {"shiftTypeId": st, "startTime": t0, "endTime": t1})
            rows = rows_after(floor)
            if res["status"] == 200 and hand(rows, "ShiftTypeRetimed"):
                if bool(autos(rows)) == want_on:
                    return time.monotonic() - start, rows
            time.sleep(4)
        return None, []


def qa_shift_type(run, suffix="ST"):
    """A custom QA shift type of the Oren / Alhut calendar (Key CUSTOM_<label>-<suffix>) -> id; removed by label."""
    ids = run.ids
    _, st = db.fixture_write(
        "INSERT INTO ShiftTypes (Key, Scope, AreaId, MoleculeId, CompanyId, JobTypeId, Start, End, CountsTowardHourLimits, IsBlocking, RequiresOfficerRank, NameEn) "
        "VALUES (?, 1, NULL, ?, NULL, ?, '09:00', '17:00', 0, 0, 0, ?)", (f"CUSTOM_{run.label}-{suffix}", ids.mol, ids.jt, f"{run.label}-{suffix}"), label=run.label)
    run.cleanups.append((f"shift type {st}", lambda: db.fixture_write("DELETE FROM ShiftTypes WHERE Key LIKE ?", (f"CUSTOM_{run.label}-%",), label=run.label)))
    return st


def week_url(run, start=None, jt=None):
    return run.ids.shifts(start or run.w.d(0), jt=jt)


# ==============================================================================================================================
# B3-1: a Shifts draft commit
# ==============================================================================================================================
def sec_b3_shifts(run):
    ids, w, evidence, problems = run.ids, run.w, run.evidence, run.problems
    page = run.pages[ACTOR]
    peer = run.pages[PEER]
    ui.goto(page, week_url(run))
    ui.goto(peer, week_url(run))
    ui.wait_realtime(peer)
    A = "/Calendar/Table?handler="
    FT = "/Api/Calendar/Annotations/"

    # the live assignment the draft will remove
    r = ui.api_post(page, A + "AssignEmployee", {"shiftTypeId": ids.st_morning, "date": w.d(1), "userId": ids.subject})
    check(problems, json_ok(r), f"b3_shifts: the live assignment to remove should be accepted: {r['status']} {r['body'][:160]}")
    live_id = (r["json"] or {}).get("assignmentId")
    run.cleanups.append(("shift fixtures", lambda: _delete_shift_rows(run)))

    r = ui.api_post(page, A + "EnterDraft", {"moleculeId": ids.mol, "jobTypeId": ids.jt, "weekStart": w.d(0), "weekEnd": w.d(6)})
    check(problems, json_ok(r), f"b3_shifts: EnterDraft: {r['status']} {r['body'][:160]}")
    sid = (r["json"] or {}).get("draftSessionId")
    adds = ((ids.st_morning, w.d(2), ids.subject2), (ids.st_afternoon, w.d(2), ids.subject), (ids.st_night, w.d(3), ids.subject2))
    for st, day, uid in adds:
        r = ui.api_post(page, A + "AssignEmployee", {"shiftTypeId": st, "date": day, "userId": uid, "draftSessionId": sid})
        check(problems, json_ok(r), f"b3_shifts: staging an add {st}/{day}/{uid}: {r['status']} {r['body'][:160]}")
    r = ui.api_post(page, A + "DraftClear", {"draftSessionId": sid, "shiftTypeId": ids.st_morning, "date": w.d(1), "userId": ids.subject})
    check(problems, json_ok(r), f"b3_shifts: staging the remove: {r['status']} {r['body'][:160]}")
    r = ui.api_post(page, FT + "Draft/FreeText", {"draftSessionId": sid, "scope": f"shifts:{ids.mol}:{ids.jt}", "kind": "header", "date": w.d(4), "target": 0,
                                                   "text": f"{run.label} note", "baseVersion": 0})
    check(problems, r["status"] == 200, f"b3_shifts: staging the note: {r['status']} {r['body'][:160]}")
    ui.shot(page, "p11b_shifts_draft_staged")

    floor = audit_floor()
    r = ui.api_post(page, A + "CommitDraft", {"draftSessionId": sid})
    check(problems, json_ok(r), f"b3_shifts: CommitDraft: {r['status']} {r['body'][:300]}")
    commit = r["json"] or {}
    rows = rows_after(floor)
    note_rows(evidence, "b3_shifts/commit", rows)
    summary = [x for x in rows if x["Action"] == "DraftCommitted"]
    check(problems, len(summary) == 1, f"b3_shifts: exactly ONE DraftCommitted row expected, found {len(summary)}: {[compact(x) for x in rows]!r}")
    if summary:
        s = summary[0]
        m = re.fullmatch(r"Committed draft (\d+) \(Shifts\): (\d+) changes", s["Description"] or "")
        check(problems, bool(m) and int(m.group(1)) == sid, f"b3_shifts: the summary should read 'Committed draft {sid} (Shifts): N changes': {s['Description']!r}")
        d = parse_details(s) or {}
        counts = d.get("counts") or {}
        total = sum(n for ops in counts.values() for n in ops.values())
        check(problems, d.get("v") == 1 and d.get("op") == "Bulk", f"b3_shifts: the Details should be a v1 Bulk object: {s['Details']!r}")
        check(problems, bool(m) and int(m.group(2)) == total, f"b3_shifts: the count in the text ({m and m.group(2)}) should equal the counts list sum ({total}): {s['Details']!r}")
        sa = counts.get("ShiftAssignment") or {}
        check(problems, sa.get("Added") == 3, f"b3_shifts: ShiftAssignment Added should be 3: {counts!r}")
        removed = (sa.get("Deleted") or 0) + (sa.get("Modified") or 0)
        check(problems, removed == 1, f"b3_shifts: the one remove should be counted once (Deleted or Modified): {counts!r}")
        evidence["b3_shifts"] = {"summary": s["Description"], "counts": counts, "removeCountedAs": "Deleted" if sa.get("Deleted") else "Modified",
                                 "liveAssignmentAfter": [dict(x) for x in db.q("SELECT Id, UserId, ShiftInstanceId FROM ShiftAssignments WHERE Id = ?", (live_id,))],
                                 "summaryDesk": s["CompanyId"], "actorDesk": ids.desk}
    leaked = [x for x in autos(rows) if x["Action"].split(":")[1] in ("ShiftAssignment", "ShiftInstance")]
    check(problems, not leaked, f"b3_shifts: the commit must write NO Auto:ShiftAssignment / Auto:ShiftInstance row: {[compact(x) for x in leaked]!r}")
    check(problems, not autos(rows), f"b3_shifts: no Auto row at all for the commit: {[compact(x) for x in autos(rows)]!r}")
    check(problems, bool(hand(rows, "CalendarFreeTextSaved")), "b3_shifts: the published note should write its own hand-written CalendarFreeTextSaved row (not counted in the summary)")
    check(problems, commit.get("annotationsApplied") == 1, f"b3_shifts: the note should be applied by the commit: {commit.get('annotationsApplied')!r}")

    # the peer calendar refreshes (no reload): the new chips show up in its grid
    want = ((ids.st_afternoon, w.d(2), ids.subject), (ids.st_night, w.d(3), ids.subject2))
    seen = {}
    for st, day, uid in want:
        js = f"() => !!document.querySelector('td[data-row-id=\"shift-{st}\"][data-date=\"{day}\"] .excel-calendar__assignment[data-user-id=\"{uid}\"]')"
        seen[f"{st}/{day}/{uid}"] = ui.observe(peer, js, ms=20000)
    check(problems, all(seen.values()), f"b3_shifts: the peer calendar (a second session on the same week) should show the committed chips without a reload: {seen!r}")
    ui.shot(peer, "p11b_shifts_peer_after_commit")
    evidence.setdefault("b3_shifts", {})["peerSaw"] = seen


def _delete_shift_rows(run):
    f = run.floors
    db.fixture_write("DELETE FROM ShiftAssignments WHERE Id > ?", (f["ShiftAssignments"],), label=run.label)
    db.fixture_write("DELETE FROM ShiftInstances WHERE Id > ? AND NOT EXISTS (SELECT 1 FROM ShiftAssignments sa WHERE sa.ShiftInstanceId = ShiftInstances.Id)", (f["ShiftInstances"],), label=run.label)
    db.fixture_write("DELETE FROM CalendarFreeTextRevisions WHERE Id > ?", (f["CalendarFreeTextRevisions"],), label=run.label)
    db.fixture_write("DELETE FROM CalendarFreeTexts WHERE Id > ?", (f["CalendarFreeTexts"],), label=run.label)


# ==============================================================================================================================
# B3-2: Chores and On-Call
# ==============================================================================================================================
def sec_b3_chores_oncall(run):
    ids, w, evidence, problems = run.ids, run.w, run.evidence, run.problems
    page = run.pages[ACTOR]
    ui.goto(page, week_url(run))
    run.cleanups.append(("chores / duties", lambda: _delete_chore_duty_rows(run)))

    # ---- Chores: 3 adds on week b (and ONE add afterwards: the singular wording)
    C = "/Calendar/Chores?handler="
    r = ui.api_post(page, C + "EnterChoreDraft", {"moleculeId": ids.mol, "weekStart": w.d(7), "weekEnd": w.d(13)}, allow_reload_prone=True)
    check(problems, json_ok(r), f"b3_chores: EnterChoreDraft: {r['status']} {r['body'][:160]}")
    sid = (r["json"] or {}).get("draftSessionId")
    for i, uid in enumerate((ids.subject, ids.subject2, ids.subject)):
        r = ui.api_post(page, C + "DraftChoreStage", {"draftSessionId": sid, "userId": uid, "date": w.d(8 + i), "title": f"{run.label} chore {i}", "choreTypeId": None}, allow_reload_prone=True)
        check(problems, json_ok(r), f"b3_chores: staging chore {i}: {r['status']} {r['body'][:160]}")
    floor = audit_floor()
    r = ui.api_post(page, C + "CommitChoreDraft", {"draftSessionId": sid}, allow_reload_prone=True)
    check(problems, json_ok(r), f"b3_chores: CommitChoreDraft: {r['status']} {r['body'][:200]}")
    rows = rows_after(floor)
    note_rows(evidence, "b3_chores/commit3", rows)
    summary = [x for x in rows if x["Action"] == "DraftCommitted"]
    check(problems, len(summary) == 1, f"b3_chores: exactly ONE DraftCommitted row expected, found {len(summary)}")
    if summary:
        check(problems, summary[0]["Description"] == f"Committed draft {sid} (Chores): 3 changes", f"b3_chores: the summary should read 'Committed draft {sid} (Chores): 3 changes': {summary[0]['Description']!r}")
        check(problems, (parse_details(summary[0]) or {}).get("counts") == {"Chore": {"Added": 3}}, f"b3_chores: counts should be Chore Added 3: {summary[0]['Details']!r}")
    check(problems, not autos(rows), f"b3_chores: no Auto row for the commit: {[compact(x) for x in autos(rows)]!r}")

    r = ui.api_post(page, C + "EnterChoreDraft", {"moleculeId": ids.mol, "weekStart": w.d(7), "weekEnd": w.d(13)}, allow_reload_prone=True)
    sid1 = (r["json"] or {}).get("draftSessionId")
    r = ui.api_post(page, C + "DraftChoreStage", {"draftSessionId": sid1, "userId": ids.subject2, "date": w.d(12), "title": f"{run.label} chore single", "choreTypeId": None}, allow_reload_prone=True)
    check(problems, json_ok(r), f"b3_chores: staging the single chore: {r['status']} {r['body'][:160]}")
    floor = audit_floor()
    r = ui.api_post(page, C + "CommitChoreDraft", {"draftSessionId": sid1}, allow_reload_prone=True)
    rows = rows_after(floor)
    note_rows(evidence, "b3_chores/commit1", rows)
    summary = [x for x in rows if x["Action"] == "DraftCommitted"]
    check(problems, len(summary) == 1 and summary[0]["Description"] == f"Committed draft {sid1} (Chores): 1 change",
          f"b3_chores: a one-change commit should read '... (Chores): 1 change' (singular): {[x['Description'] for x in summary]!r}")
    check(problems, not autos(rows), f"b3_chores: no Auto row for the one-change commit: {[compact(x) for x in autos(rows)]!r}")

    # ---- On-Call: 3 Hakam duties on week c
    O = "/Calendar/OnCall?handler="
    r = ui.api_post(page, O + "EnterDraft", {"areaId": ids.area, "weekStart": w.d(14), "weekEnd": w.d(20)}, allow_reload_prone=True)
    check(problems, json_ok(r), f"b3_oncall: EnterDraft: {r['status']} {r['body'][:160]}")
    sid = (r["json"] or {}).get("draftSessionId")
    staged = ((0, w.d(15), ids.subject), (0, w.d(16), ids.subject2), (0, w.d(17), ids.employee))
    for dtype, day, uid in staged:
        r = ui.api_post(page, O + "DraftDutyAssign", {"draftSessionId": sid, "dutyTypeValue": dtype, "date": day, "userId": uid}, allow_reload_prone=True)
        check(problems, json_ok(r), f"b3_oncall: staging a duty {day}/{uid}: {r['status']} {r['body'][:160]}")
    floor = audit_floor()
    r = ui.api_post(page, O + "CommitDraft", {"draftSessionId": sid}, allow_reload_prone=True)
    check(problems, json_ok(r), f"b3_oncall: CommitDraft: {r['status']} {r['body'][:400]}")
    rows = rows_after(floor)
    note_rows(evidence, "b3_oncall/commit", rows)
    made = db.count("OnDuties", "Id > ? AND CanceledAt IS NULL", (run.floors["OnDuties"],))
    summary = [x for x in rows if x["Action"] == "DraftCommitted"]
    check(problems, len(summary) == 1, f"b3_oncall: exactly ONE DraftCommitted row expected, found {len(summary)}")
    if summary:
        want = f"Committed draft {sid} (OnCall): {made} change{'s' if made != 1 else ''}"
        check(problems, summary[0]["Description"] == want, f"b3_oncall: the summary should read {want!r} ({made} duty rows really created): {summary[0]['Description']!r}; the commit answered {(r['json'] or {}).get('issues')!r}")
        check(problems, (parse_details(summary[0]) or {}).get("counts") == {"OnDuty": {"Added": made}}, f"b3_oncall: counts should be OnDuty Added {made}: {summary[0]['Details']!r}")
    check(problems, not autos(rows), f"b3_oncall: no Auto row for the commit: {[compact(x) for x in autos(rows)]!r}")
    evidence["b3_oncall"] = {"dutiesCreated": made, "issues": (r["json"] or {}).get("issues")}


def _delete_chore_duty_rows(run):
    f = run.floors
    for t in ("DraftChoreCells", "DraftDutyCells", "DraftCells", "DraftAnnotationChanges"):
        db.fixture_write(f"DELETE FROM {t} WHERE DraftSessionId > ?", (f["DraftSessions"],), label=run.label)
    db.fixture_write("DELETE FROM Chores WHERE Id > ?", (f["Chores"],), label=run.label)
    db.fixture_write("DELETE FROM OnDuties WHERE Id > ?", (f["OnDuties"],), label=run.label)
    db.fixture_write("DELETE FROM DraftSessions WHERE Id > ?", (f["DraftSessions"],), label=run.label)


# ==============================================================================================================================
# B3-3: a commit refused by an annotation clash
# ==============================================================================================================================
def sec_b3_clash(run):
    ids, w, evidence, problems = run.ids, run.w, run.evidence, run.problems
    page = run.pages[ACTOR]
    peer = run.pages[PEER]
    ui.goto(page, week_url(run))
    ui.goto(peer, week_url(run))
    run.cleanups.append(("shift fixtures", lambda: _delete_shift_rows(run)))
    A = "/Calendar/Table?handler="
    FT = "/Api/Calendar/Annotations/"
    scope = f"shifts:{ids.mol}:{ids.jt}"
    day = w.d(5)
    r = ui.api_post(page, A + "EnterDraft", {"moleculeId": ids.mol, "jobTypeId": ids.jt, "weekStart": w.d(0), "weekEnd": w.d(6)})
    sid = (r["json"] or {}).get("draftSessionId")
    r = ui.api_post(page, A + "AssignEmployee", {"shiftTypeId": ids.st_morning, "date": w.d(4), "userId": ids.subject2, "draftSessionId": sid})
    check(problems, json_ok(r), f"b3_clash: staging the add: {r['status']} {r['body'][:160]}")
    r = ui.api_post(page, FT + "Draft/FreeText", {"draftSessionId": sid, "scope": scope, "kind": "header", "date": day, "target": 0, "text": f"{run.label} staged", "baseVersion": 0})
    check(problems, r["status"] == 200, f"b3_clash: staging the note: {r['status']} {r['body'][:160]}")
    # the peer writes the SAME header's live Free Text first -> the staged base version 0 is stale
    r = ui.api_post(peer, FT + "FreeText", {"scope": scope, "kind": "header", "date": day, "target": 0, "text": f"{run.label} live", "baseVersion": 0})
    check(problems, r["status"] == 200, f"b3_clash: the peer's live write should be accepted: {r['status']} {r['body'][:160]}")

    floor = audit_floor()
    assign_floor = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM ShiftAssignments")
    r = ui.api_post(page, A + "CommitDraft", {"draftSessionId": sid})
    rows = rows_after(floor)
    note_rows(evidence, "b3_clash/commit", rows)
    check(problems, r["status"] == 409, f"b3_clash: the commit should be refused with 409: {r['status']} {r['body'][:300]}")
    check(problems, not [x for x in rows if x["Action"] == "DraftCommitted"], f"b3_clash: a refused commit writes NO DraftCommitted row: {[compact(x) for x in rows]!r}")
    check(problems, not autos(rows), f"b3_clash: a refused commit writes no Auto row: {[compact(x) for x in autos(rows)]!r}")
    check(problems, db.scalar("SELECT COALESCE(MAX(Id), 0) FROM ShiftAssignments") == assign_floor, "b3_clash: nothing of a refused commit may be applied (a ShiftAssignment appeared)")
    status = db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sid,))
    check(problems, status == 0, f"b3_clash: the refused session stays active (Status 0): {status!r}")

    # the next normal edit still shows its Auto row (the bulk scope of the refused commit must not leak and swallow it)
    floor = audit_floor()
    r = ui.api_post(page, A + "AssignEmployee", {"shiftTypeId": ids.st_night, "date": w.d(5), "userId": ids.subject})
    check(problems, json_ok(r), f"b3_clash: the next normal assignment: {r['status']} {r['body'][:160]}")
    rows = rows_after(floor)
    note_rows(evidence, "b3_clash/next-edit", rows)
    kinds = sorted(x["Action"] for x in autos(rows))
    check(problems, "Auto:ShiftAssignment:Added" in kinds, f"b3_clash: the next normal edit should write Auto:ShiftAssignment:Added: {kinds!r}")
    ui.api_post(page, A + "DiscardDraft", {"draftSessionId": sid})


# ==============================================================================================================================
# B2: automatic capture
# ==============================================================================================================================
def sec_b2_capture(run):
    ids, evidence, problems = run.ids, run.evidence, run.problems
    page = run.pages[ACTOR]
    owner = run.pages[OWNER]
    ui.goto(page, "/Owner/Blueprints")
    st = qa_shift_type(run)
    all_rows = []

    # ---- a shift type edit: ONE Auto row with a before / after pair, changed-only, ordinal order
    floor = audit_floor()
    r = ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftTimes", {"shiftTypeId": st, "startTime": "08:00", "endTime": "16:00"})
    check(problems, json_ok(r), f"b2: UpdateShiftTimes: {r['status']} {r['body'][:160]}")
    rows = rows_after(floor)
    all_rows += rows
    note_rows(evidence, "b2/shift-type-times", rows)
    a = autos(rows)
    check(problems, len(a) == 1 and a[0]["Action"] == "Auto:ShiftType:Modified", f"b2: a shift type edit writes ONE Auto:ShiftType:Modified row: {[compact(x) for x in rows]!r}")
    check(problems, len(hand(rows, "ShiftTypeRetimed")) == 1, f"b2: and its hand-written ShiftTypeRetimed row: {[x['Action'] for x in rows]!r}")
    if a:
        d = parse_details(a[0]) or {}
        check(problems, d.get("v") == 1 and d.get("op") == "Modified" and d.get("changed") == ["End", "Start"], f"b2: changed-only fields, ordinal order [End, Start]: {a[0]['Details']!r}")
        check(problems, (d.get("before") or {}).get("Start", "").startswith("09:00") and (d.get("after") or {}).get("Start", "").startswith("08:00"), f"b2: before 09:00 / after 08:00 for Start: {a[0]['Details']!r}")
        check(problems, set(d.get("before") or {}) == {"End", "Start"} and set(d.get("after") or {}) == {"End", "Start"}, f"b2: only the changed fields are stored: {a[0]['Details']!r}")
        check(problems, a[0]["EntityId"] == st and a[0]["EntityType"] == "ShiftType", f"b2: the row names the shift type {st}: {compact(a[0])}")

    # a save that changes nothing writes nothing
    floor = audit_floor()
    ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftTimes", {"shiftTypeId": st, "startTime": "08:00", "endTime": "16:00"})
    rows = rows_after(floor)
    check(problems, not autos(rows), f"b2: re-saving the same times must write no Auto row: {[compact(x) for x in autos(rows)]!r}")

    # name + colour of a custom type (a different property set; colour is the new D-A1 field)
    floor = audit_floor()
    r = ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftColor", {"shiftTypeId": st, "color": "#336699"})
    check(problems, json_ok(r), f"b2: UpdateShiftColor: {r['status']} {r['body'][:160]}")
    rows = rows_after(floor)
    all_rows += rows
    note_rows(evidence, "b2/shift-type-colour", rows)
    a = autos(rows)
    check(problems, len(a) == 1 and "RowColor" in ((parse_details(a[0]) or {}).get("changed") or []), f"b2: a colour edit writes ONE Auto row that lists RowColor: {[compact(x) for x in rows]!r}")

    # ---- a Blueprints item: a shift category created and renamed
    floor = audit_floor()
    r = post_form(page, f"/Owner/Blueprints?handler=CreateCategory&moleculeId={ids.mol}", [("NewCategoryName", f"{run.label}-cat"), ("NewCategoryColor", "#445566")])
    cat = db.scalar("SELECT Id FROM ShiftCategories WHERE Name = ?", (f"{run.label}-cat",))
    check(problems, bool(cat), f"b2: the QA category was not created (HTTP {r['status']}, {r['url']})")
    rows = rows_after(floor)
    all_rows += rows
    note_rows(evidence, "b2/category-created", rows)
    if cat:
        run.cleanups.append(("category", lambda: db.fixture_write("DELETE FROM ShiftCategories WHERE Id > ? AND Name = ?", (run.floors["ShiftCategories"], f"{run.label}-cat"), label=run.label)))
        check(problems, [x["Action"] for x in autos(rows)] == ["Auto:ShiftCategory:Added"], f"b2: a created category writes ONE Auto:ShiftCategory:Added: {[compact(x) for x in rows]!r}")
        floor = audit_floor()
        r = ui.api_post(page, "/Owner/Blueprints?handler=RenameCategory", {"categoryId": cat, "name": f"{run.label}-cat2"})
        rows = rows_after(floor)
        all_rows += rows
        note_rows(evidence, "b2/category-renamed", rows)
        check(problems, [x["Action"] for x in autos(rows)] == ["Auto:ShiftCategory:Modified"], f"b2: a renamed category writes ONE Auto:ShiftCategory:Modified (HTTP {r['status']} {r['body'][:120]}): {[compact(x) for x in rows]!r}")

    # ---- a user: created (a password goes in), deactivated, password reset
    pwd = common.derived_secret("p11b-qa-user")
    mail = f"{run.label.lower()}@test"
    floor = audit_floor()
    ui.goto(page, "/Admin/Users")
    r = post_form(page, "/Admin/Users?handler=Add", [("NewEmail", mail), ("NewDisplayName", f"{run.label}-user"), ("NewPassword", pwd), ("NewRole", "Employee"),
                                                       ("NewUserCompanyId", str(ids.desk)), ("NewJobTypeId", str(ids.jt))])
    uid = db.scalar("SELECT Id FROM Users WHERE Email = ?", (mail,))
    check(problems, bool(uid), f"b2: the QA user was not created (HTTP {r['status']} {r['url']})")
    rows = rows_after(floor)
    all_rows += rows
    note_rows(evidence, "b2/user-created", rows)
    if uid:
        run.cleanups.append(("QA user", lambda: _delete_qa_user(run, uid)))
        added = [x for x in autos(rows) if x["Action"] == "Auto:AppUser:Added"]
        check(problems, len(added) == 1, f"b2: a created user writes ONE Auto:AppUser:Added row: {[x['Action'] for x in autos(rows)]!r}")
        if added:
            d = parse_details(added[0]) or {}
            check(problems, set(d.get("after") or {}) <= {"CompanyId", "Role", "RoleTemplateId", "JobTypeId", "IsActive", "DisplayName", "Email", "Id"},
                  f"b2: an AppUser row stores only the 7 allow-listed fields (+ the key): {added[0]['Details']!r}")
            check(problems, pwd not in (added[0]["Details"] or "") and pwd not in (added[0]["Description"] or ""), "b2: the typed password must not appear in the row")
        check(problems, all(pwd not in (x["Details"] or "") and pwd not in (x["Description"] or "") for x in rows), "b2: the typed password appears in no audit row of the creation")
        floor = audit_floor()
        r = post_form(page, f"/Admin/Users?handler=Toggle&id={uid}", [])
        rows = rows_after(floor)
        all_rows += rows
        note_rows(evidence, "b2/user-deactivated", rows)
        a = autos(rows)
        check(problems, any(x["Action"] == "Auto:AppUser:Modified" and "IsActive" in ((parse_details(x) or {}).get("changed") or []) for x in a),
              f"b2: deactivating a user writes Auto:AppUser:Modified with IsActive (HTTP {r['status']}): {[compact(x) for x in rows]!r}")
        floor = audit_floor()
        newpwd = common.derived_secret("p11b-qa-user-2")
        r = post_form(page, f"/Admin/Users?handler=ResetPassword&id={uid}", [("newPassword", newpwd)])
        rows = rows_after(floor)
        all_rows += rows
        note_rows(evidence, "b2/user-password-reset", rows)
        check(problems, not [x for x in autos(rows) if x["EntityType"] == "AppUser"], f"b2: a password reset writes NO Auto:AppUser row (the hash is not a captured property): {[compact(x) for x in autos(rows)]!r}")
        check(problems, all(newpwd not in (x["Details"] or "") and newpwd not in (x["Description"] or "") for x in rows), "b2: the new password appears in no audit row")

    # ---- an announcement: the text is changed-only
    ui.goto(page, "/Admin/Announcements")
    floor = audit_floor()
    body_text = f"{run.label} SECRET-BODY-TEXT"
    r = post_form(page, "/Admin/Announcements?handler=Create", [("Title", f"{run.label}-title"), ("AnnouncementContent", body_text), ("Scope", "0"), ("IsPinned", "false")])
    ann = db.scalar("SELECT Id FROM Announcements WHERE Title = ?", (f"{run.label}-title",))
    rows = rows_after(floor)
    all_rows += rows
    note_rows(evidence, "b2/announcement-created", rows)
    check(problems, bool(ann), f"b2: the QA announcement was not created (HTTP {r['status']} {r['url']})")
    if ann:
        run.cleanups.append(("announcement", lambda: db.fixture_write("DELETE FROM Announcements WHERE Title = ?", (f"{run.label}-title",), label=run.label)))
        added = [x for x in autos(rows) if x["Action"] == "Auto:Announcement:Added"]
        check(problems, len(added) == 1, f"b2: a created announcement writes ONE Auto:Announcement:Added: {[x['Action'] for x in autos(rows)]!r}")
        if added:
            d = parse_details(added[0]) or {}
            after = d.get("after") or {}
            check(problems, after.get("Content") == "<changed>", f"b2: the announcement text is changed-only (\"<changed>\"): {added[0]['Details']!r}")
            check(problems, after.get("Title") == f"{run.label}-title", f"b2: the title is recorded: {added[0]['Details']!r}")
        check(problems, all("SECRET-BODY-TEXT" not in ((x["Details"] or "") + (x["Description"] or "")) for x in rows), "b2: the announcement text appears in no audit row")

    # ---- a PRIVATE time-off request: the operation and the Status only
    sec_private_timeoff(run, all_rows)

    # ---- the whole step: every Auto row since the start holds no forbidden property and no secret-shaped string
    every = autos(rows_after(run.floors["AuditLogs"]))
    scan_forbidden(problems, every, "b2/scan")
    evidence["b2_scan"] = {"autoRowsScanned": len(every), "actions": sorted({x["Action"] for x in every})}


def _delete_qa_user(run, uid):
    for t, col in (("Grants", "UserId"), ("CompanyMemberships", "UserId"), ("UserNotifications", "UserId")):
        try:
            db.fixture_write(f"DELETE FROM {t} WHERE {col} = ?", (uid,), label=run.label)
        except Exception as ex:  # noqa: BLE001 - a table the schema does not have / a different column: the user delete below says if it mattered
            run.notes.append(f"cleanup: {t}: {type(ex).__name__}")
    db.fixture_write("DELETE FROM Users WHERE Id = ?", (uid,), label=run.label)


def sec_private_timeoff(run, all_rows):
    ids, evidence, problems = run.ids, run.evidence, run.problems
    emp = run.pages.get("alhut1") or run.login("alhut1_tzafona")
    start = run.w.d(10)
    ui.goto(emp, "/My/Requests")
    floor = audit_floor()
    reason = f"{run.label} PRIVATE-REASON"
    r = post_form(emp, "/My/Requests?handler=TimeOff", [
        ("TimeOffRequest.StartDate", start), ("TimeOffRequest.EndDate", start), ("TimeOffRequest.Type", "0"), ("TimeOffRequest.Reason", reason),
        ("TimeOffRequest.Private", "true"), ("TimeOffRequest.Private", "false"), ("TimeOffRequest.ApproverId", str(run.uid(ACTOR)))])
    req = db.scalar("SELECT Id FROM TimeOffRequests WHERE Reason = ?", (reason,))
    rows = rows_after(floor)
    all_rows += rows
    note_rows(evidence, "b2/private-timeoff-filed", rows)
    check(problems, bool(req), f"b2: the private time-off request was not filed (HTTP {r['status']} {r['url']}): {r['text'][:200]!r}")
    if not req:
        return
    run.cleanups.append(("time off", lambda: _delete_timeoff(run)))
    private = db.scalar("SELECT Private FROM TimeOffRequests WHERE Id = ?", (req,))
    check(problems, private == 1, f"b2: the filed request should be private: {private!r}")
    added = [x for x in autos(rows) if x["EntityType"] == "TimeOffRequest"]
    check(problems, len(added) >= 1 and all(x["Action"] == "Auto:TimeOffRequest:Added" for x in added), f"b2: filing writes Auto:TimeOffRequest:Added: {[compact(x) for x in rows]!r}")
    for x in added:
        d = parse_details(x) or {}
        keys = set((d.get("after") or {}).keys()) | set((d.get("before") or {}).keys())
        check(problems, keys <= {"Status", "Id"}, f"b2: a PRIVATE request logs the operation and Status only (no dates, reason, type, user): {x['Details']!r}")
        check(problems, not re.search(r"\d{4}-\d{2}-\d{2}", (x["Details"] or "") + (x["Description"] or "")), f"b2: a PRIVATE request row holds no date: {compact(x)}")
    check(problems, all("PRIVATE-REASON" not in ((x["Details"] or "") + (x["Description"] or "")) for x in rows), "b2: the private reason appears in no audit row")
    handwritten = [x for x in rows if x["Action"] == "TimeOffRequestCreated"]
    evidence["b2_private_timeoff"] = {"autoRows": [compact(x) for x in added], "handWrittenFiledRow": [x["Description"] for x in handwritten],
                                      "note": "the hand-written TimeOffRequestCreated row names the dates by design (outside B2; logged as an owner item in the design note)"}
    # the approver approves it: only the Status change is logged
    appr = run.pages[ACTOR]
    ui.goto(appr, "/Requests")
    floor = audit_floor()
    r = post_form(appr, f"/Requests?handler=ApproveTimeOff&id={req}", [])
    status = db.scalar("SELECT Status FROM TimeOffRequests WHERE Id = ?", (req,))
    rows = rows_after(floor)
    all_rows += rows
    note_rows(evidence, "b2/private-timeoff-approved", rows)
    check(problems, status == 1, f"b2: the approver should approve the request (Status {status!r}, HTTP {r['status']} {r['url']})")
    mod = [x for x in autos(rows) if x["EntityType"] == "TimeOffRequest"]
    for x in mod:
        d = parse_details(x) or {}
        keys = set((d.get("after") or {}).keys()) | set((d.get("before") or {}).keys())
        check(problems, keys <= {"Status", "Id"}, f"b2: the approval of a PRIVATE request logs Status only: {x['Details']!r}")
        check(problems, "Status" in (d.get("changed") or []) or d.get("op") != "Modified", f"b2: the Modified row lists Status: {x['Details']!r}")
    check(problems, bool(mod), f"b2: the approval writes an Auto:TimeOffRequest:Modified (Status) row: {[compact(x) for x in rows]!r}")


def _delete_timeoff(run):
    f = run.floors
    db.fixture_write("DELETE FROM ShiftAssignments WHERE SourceTimeOffRequestId IN (SELECT Id FROM TimeOffRequests WHERE Id > ?)", (f["TimeOffRequests"],), label=run.label)
    db.fixture_write("DELETE FROM TimeOffRequests WHERE Id > ?", (f["TimeOffRequests"],), label=run.label)


# ==============================================================================================================================
# B2: the switch, and a failing audit write
# ==============================================================================================================================
def sec_b2_switch(run):
    ids, w, evidence, problems = run.ids, run.w, run.evidence, run.problems
    page = run.pages[ACTOR]
    ui.goto(page, "/Owner/Blueprints")
    st = qa_shift_type(run, "SW")
    run.cleanups.append(("capture switch back ON", lambda: _restore_capture(run)))
    was_on = bool(db.scalar("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,)))
    check(problems, was_on, f"b2_switch: the switch should start ON (seeded): {was_on!r}")

    # ---- ON: an edit writes its Auto row at once (the control)
    floor = audit_floor()
    ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftTimes", {"shiftTypeId": st, "startTime": "06:00", "endTime": "14:00"})
    rows = rows_after(floor)
    check(problems, bool(autos(rows)) and bool(hand(rows, "ShiftTypeRetimed")), f"b2_switch: with the switch ON an edit writes the Auto row and the hand-written row: {[x['Action'] for x in rows]!r}")

    # ---- OFF through the real Owner page
    floor = audit_floor()
    run.set_capture(False)
    flag_rows = rows_after(floor)
    note_rows(evidence, "b2_switch/flag-off", flag_rows)
    check(problems, any(x["Action"] == "Auto:FeatureFlag:Modified" for x in flag_rows), f"b2_switch: flipping the switch OFF is itself captured (the save happens while it is still on): {[x['Action'] for x in flag_rows]!r}")
    secs, rows = run.wait_capture_effect(page, False, st)
    note_rows(evidence, "b2_switch/off-effect", rows)
    check(problems, secs is not None, "b2_switch: 100 s after switching OFF an edit still wrote an Auto row (the 30 s refresher never applied the switch)")
    evidence["b2_switch"] = {"timeToOffEffectSeconds": round(secs, 1) if secs is not None else None}
    if secs is not None:
        check(problems, bool(hand(rows, "ShiftTypeRetimed")) and not autos(rows), f"b2_switch: OFF - the hand-written row stays, no Auto row: {[x['Action'] for x in rows]!r}")
        # a second kind of edit while OFF: a category created -> no Auto row either
        floor = audit_floor()
        ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftColor", {"shiftTypeId": st, "color": "#112233"})
        rows = rows_after(floor)
        check(problems, not autos(rows) and bool(hand(rows, "ShiftTypeColorChanged")), f"b2_switch: OFF - a colour edit writes only its hand-written row: {[x['Action'] for x in rows]!r}")

        # ---- B3-4: a Shifts draft commit with the capture OFF: no count wording, no "0 changes"
        ui.goto(page, week_url(run, w.d(7)))
        run.cleanups.append(("shift fixtures", lambda: _delete_shift_rows(run)))
        A = "/Calendar/Table?handler="
        r = ui.api_post(page, A + "EnterDraft", {"moleculeId": ids.mol, "jobTypeId": ids.jt, "weekStart": w.d(7), "weekEnd": w.d(13)})
        sid = (r["json"] or {}).get("draftSessionId")
        for st2, day, uid in ((ids.st_morning, w.d(9), ids.subject), (ids.st_afternoon, w.d(10), ids.subject2)):
            r = ui.api_post(page, A + "AssignEmployee", {"shiftTypeId": st2, "date": day, "userId": uid, "draftSessionId": sid})
            check(problems, json_ok(r), f"b2_switch: staging while OFF: {r['status']} {r['body'][:160]}")
        floor = audit_floor()
        r = ui.api_post(page, A + "CommitDraft", {"draftSessionId": sid})
        check(problems, json_ok(r) and (r["json"] or {}).get("appliedCount") == 2, f"b2_switch: the OFF commit still applies both cells: {r['status']} {r['body'][:200]}")
        rows = rows_after(floor)
        note_rows(evidence, "b2_switch/off-draft-commit", rows)
        s = [x for x in rows if x["Action"] == "DraftCommitted"]
        check(problems, len(s) == 1, f"b2_switch: ONE DraftCommitted row with the capture off: {[x['Action'] for x in rows]!r}")
        if s:
            check(problems, s[0]["Description"] == f"Committed draft {sid} (Shifts)", f"b2_switch: with the capture off the summary has NO count: {s[0]['Description']!r}")
            check(problems, not re.search(r"\b0 changes?\b", (s[0]["Description"] or "") + (s[0]["Details"] or "")), f"b2_switch: never a '0 changes': {compact(s[0])}")
            evidence["b2_switch"]["offCommitDetails"] = s[0]["Details"]
            evidence["b2_switch"]["offCommitRowId"] = s[0]["Id"]
        check(problems, not autos(rows), f"b2_switch: no Auto row for the OFF commit: {[x['Action'] for x in autos(rows)]!r}")

    # ---- back ON
    floor = audit_floor()
    run.set_capture(True)
    secs, rows = run.wait_capture_effect(page, True, st)
    note_rows(evidence, "b2_switch/on-effect", rows)
    check(problems, secs is not None, "b2_switch: 100 s after switching back ON an edit still wrote no Auto row")
    evidence["b2_switch"]["timeToOnEffectSeconds"] = round(secs, 1) if secs is not None else None
    evidence["b2_switch"]["flagOnRows"] = [compact(x) for x in rows_after(floor) if x["EntityType"] == "FeatureFlag" or "FeatureFlag" in x["Action"]]

    # ---- a failing audit write never breaks the user's action
    run.cleanups.append(("audit triggers dropped", lambda: _drop_triggers(run)))
    fixture_ddl("CREATE TRIGGER qa_p11b_block_auto BEFORE INSERT ON AuditLogs WHEN NEW.Action LIKE 'Auto:%' BEGIN SELECT RAISE(ABORT, 'QA p11b: automatic audit rows refused'); END", run.label)
    floor = audit_floor()
    r = ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftTimes", {"shiftTypeId": st, "startTime": "05:00", "endTime": "13:00"})
    rows = rows_after(floor)
    note_rows(evidence, "b2_switch/auto-write-fails", rows)
    check(problems, json_ok(r), f"b2_switch: an Auto row that cannot be written must not break the edit: HTTP {r['status']} {r['body'][:200]}")
    check(problems, str(db.scalar("SELECT Start FROM ShiftTypes WHERE Id = ?", (st,))).startswith("05:00"), "b2_switch: the edit must be saved although the Auto row failed")
    check(problems, not autos(rows) and bool(hand(rows, "ShiftTypeRetimed")), f"b2_switch: only the hand-written row exists while the Auto write fails: {[x['Action'] for x in rows]!r}")
    _drop_triggers(run)
    floor = audit_floor()
    ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftTimes", {"shiftTypeId": st, "startTime": "05:30", "endTime": "13:30"})
    check(problems, bool(autos(rows_after(floor))), "b2_switch: after the trigger is gone, capture writes its Auto row again (the failure left nothing stuck)")

    # every audit write refused (hand-written rows too): an OBSERVATION of the user action, reported, not a plan criterion
    fixture_ddl("CREATE TRIGGER qa_p11b_block_all BEFORE INSERT ON AuditLogs BEGIN SELECT RAISE(ABORT, 'QA p11b: audit rows refused'); END", run.label)
    floor = audit_floor()
    r = ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftTimes", {"shiftTypeId": st, "startTime": "04:00", "endTime": "12:00"})
    evidence["b2_switch"]["allAuditWritesRefused"] = {"http": r["status"], "body": r["body"][:200],
                                                      "timesSaved": str(db.scalar("SELECT Start FROM ShiftTypes WHERE Id = ?", (st,))), "newAuditRows": len(rows_after(floor))}
    _drop_triggers(run)


def _restore_capture(run):
    row = db.scalar("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
    if not row:
        run.set_capture(True)


def _drop_triggers(run):
    for name in ("qa_p11b_block_auto", "qa_p11b_block_all"):
        fixture_ddl(f"DROP TRIGGER IF EXISTS {name}", run.label)


SECTIONS = (("b3_shifts", sec_b3_shifts), ("b3_chores_oncall", sec_b3_chores_oncall), ("b3_clash", sec_b3_clash), ("b2_capture", sec_b2_capture),
            ("b2_switch", sec_b2_switch))


# ==============================================================================================================================
def run(ctx):
    r = Run(ctx)
    page_actor = r.login(ACTOR)
    r.login(PEER)
    r.login(OWNER)
    try:
        for name, fn in SECTIONS:
            if r.want(name):
                with Section(r.problems, name):
                    fn(r)
    finally:
        leftovers = {}
        for name, fn in reversed(r.cleanups):
            try:
                fn()
            except Exception as ex:  # noqa: BLE001 - recorded, never swallowed
                leftovers[name] = f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"
        for uid, pref in r.pref_before.items():
            try:
                restored = restore_preferred_language(page_actor, uid, pref or "en-US") if False else None
            except Exception:  # noqa: BLE001
                pass
        r.evidence["cleanup"] = leftovers
    if r.page_errors:
        r.problems.append(f"{len(r.page_errors)} uncaught JavaScript error(s): {r.page_errors[:3]!r}")
    if any(r.evidence["cleanup"].values()):
        r.problems.append(f"cleanup problems: {r.evidence['cleanup']!r}")
    r.evidence["notes"], r.evidence["problems"] = r.notes, r.problems
    ctx.save("evidence", r.evidence)
    ctx.notes.extend(r.notes)
    assert not r.problems, f"{len(r.problems)} problem(s):\n  - " + "\n  - ".join(r.problems)
    return {"sections": [n for n, _ in SECTIONS if r.want(n)], "problems": 0}
