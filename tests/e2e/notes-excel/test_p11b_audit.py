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
  b3_vacation    B3-5  vacation approval with HomeUnification for a person on a home rotation: no HOME Auto flood; cancel; shorten; a manual time off.
                       The approval and the manual time off DELETE the person's own assignments in the range (rotation HOME rows included): one hand-written
                       row + exactly one Auto:ShiftAssignment:Deleted row per assignment freed (counted from the DB before / after; ledger item 34 finding 1,
                       the controller's ruling) and NO Added row from the HOME materialiser; negative control = a second person with nothing to free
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
        self.cleanups = []                     # (name, fn) run newest first after every section and again in the finally
        self.leftovers = {}                    # name -> what could not be cleaned
        self.pref_before = {}                  # uid -> PreferredLanguage before
        self.pages = {}
        self.floors = {t: db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {t}") for t in (
            "AuditLogs", "DraftSessions", "ShiftAssignments", "ShiftInstances", "Chores", "OnDuties", "CalendarFreeTexts", "CalendarFreeTextRevisions",
            "TimeOffRequests", "Announcements", "ShiftTypes", "ShiftCategories", "Users")}
        want = (ctx.args.get("sections") or "").strip()
        self.only = {s.strip() for s in want.split(",") if s.strip()}

    def want(self, name):
        return not self.only or name in self.only

    def run_cleanups(self):
        """Run (and empty) the cleanup stack, newest first.  Called after EVERY section, so one section's rows never change what the next one sees
        (a person who still holds a shift is skipped by the home-type generation); the final ``finally`` calls it again as the safety net."""
        while self.cleanups:
            name, fn = self.cleanups.pop()
            try:
                fn()
            except Exception as ex:  # noqa: BLE001 - recorded, never swallowed
                self.leftovers[name] = f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"

    def login(self, persona, remember_language=True):
        context, page = self.ctx.login(persona)
        page.on("pageerror", lambda e: self.page_errors.append(f"{persona}: {e}"))
        if remember_language:
            uid = db.user_id(common.persona_email(persona))
            self.pref_before.setdefault(persona, (uid, preferred_language(uid)))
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
        run.cleanups.append(("category", lambda: db.fixture_write("DELETE FROM ShiftCategories WHERE Id = ? AND Name LIKE ?", (cat, f"{run.label}-cat%"), label=run.label)))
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


# ==============================================================================================================================
# generic helpers for the B1 / B3-5 / B3-6 sections
# ==============================================================================================================================
def purge(run, table, where, params=()):
    """Delete the rows of ``table`` matching ``where`` AND everything that references them (children first, via the schema's own foreign keys).
    Never cascades into Users or AuditLogs (a reference from them is set aside by the caller first); every statement is one labelled DELETE."""
    fks = {}
    for (t,) in [(r["name"],) for r in db.q("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'")]:
        for fk in db.q(f"PRAGMA foreign_key_list({t})"):
            fks.setdefault(fk["table"], []).append((t, fk["from"], fk["to"] or "Id"))
    seen = set()

    def rec(tab, cond, prm):
        key = (tab, cond, tuple(prm))
        if key in seen:
            return
        seen.add(key)
        for child, col, parent_col in fks.get(tab, []):
            if child in ("Users", "AuditLogs"):
                n = db.scalar(f"SELECT COUNT(*) FROM {child} WHERE {col} IN (SELECT {parent_col} FROM {tab} WHERE {cond})", tuple(prm))
                if n:
                    raise RuntimeError(f"purge {tab}: {child}.{col} still references {n} row(s); clear it first")
                continue
            rec(child, f"{col} IN (SELECT {parent_col} FROM {tab} WHERE {cond})", prm)
        db.fixture_write(f"DELETE FROM {tab} WHERE {cond}", tuple(prm), label=run.label)

    rec(table, where, list(params))


def max_id(table):
    return db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {table}") or 0


def d27_step(run, label, fn, action, entity, *, name=None, subject=None, desk=None, auto=None, no_auto_of=(), extra_hand=()):
    """Run ``fn`` and check the ONE hand-written row it must leave.  ``auto`` names an entity that must also show an Auto row (None = not asserted);
    ``no_auto_of`` lists entities that must NOT show any Auto row (the bulk scope's job)."""
    floor = audit_floor()
    res = fn()
    rows = rows_after(floor)
    note_rows(run.evidence, f"b1/{label}", rows)
    if isinstance(res, dict):
        run.evidence.setdefault("b1_responses", {})[label] = {"http": res.get("status"), "body": (res.get("body") or res.get("text") or "")[:240]}
    mine = [x for x in hand(rows) if x["Action"] not in ("LoginSucceeded",) and x["Action"] not in extra_hand]
    problems = run.problems
    named = [x for x in mine if x["Action"] == action]
    check(problems, len(named) == 1, f"b1 {label}: exactly ONE {action} row expected, found {len(named)}; rows: {[compact(x) for x in rows]!r}")
    others = [x for x in mine if x["Action"] != action]
    check(problems, not others, f"b1 {label}: no other hand-written row besides {action}: {[compact(x) for x in others]!r}")
    if named:
        x = named[0]
        check(problems, x["EntityType"] == entity, f"b1 {label}: EntityType should be {entity}: {compact(x)}")
        check(problems, x["EntityId"] not in (None, 0) or action in ("EmailTemplateAppliedToAllDesks",), f"b1 {label}: the row should carry an EntityId: {compact(x)}")
        if name:
            check(problems, name in (x["Description"] or ""), f"b1 {label}: the Description should name {name!r}: {x['Description']!r}")
        if subject is not None:
            check(problems, x["SubjectUserId"] == subject, f"b1 {label}: SubjectUserId should be {subject}: {compact(x)}")
        if desk is not None:
            check(problems, x["CompanyId"] == desk, f"b1 {label}: the row should be filed under desk {desk}: {compact(x)}")
    if auto:
        got = [x for x in autos(rows) if x["Action"].split(":")[1] == auto]
        check(problems, bool(got), f"b1 {label}: an Auto:{auto}:* row should accompany the hand-written row: {[x['Action'] for x in autos(rows)]!r}")
    for ent in no_auto_of:
        got = [x for x in autos(rows) if x["Action"].split(":")[1] == ent]
        check(problems, not got, f"b1/b3-6 {label}: the bulk scope must leave NO Auto:{ent} row: {len(got)} found, first {[compact(x) for x in got[:2]]!r}")
    return res, rows


def ht_fields(run, name, days=("Tuesday", "Wednesday")):
    return [("Name", name), ("NameHe", name + "-he"), ("CreateMoleculeId", str(run.ids.mol)), ("RuleCycleWeeks", "1"), ("RuleWeekOffsets", "0"),
            ("RuleAnchor", run.w.d(0))] + [("RuleHomeDays", d) for d in days]


def home_rows(user, lo, hi):
    """The user's HOME* assignments in [lo, hi]: (date, key, SourceTimeOffRequestId)."""
    return [(r["WorkDate"], r["Key"], r["SourceTimeOffRequestId"]) for r in db.q(
        "SELECT si.WorkDate, st.Key, sa.SourceTimeOffRequestId FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId "
        "JOIN ShiftTypes st ON st.Id = si.ShiftTypeId WHERE sa.UserId = ? AND st.Key LIKE 'HOME%' AND si.WorkDate BETWEEN ? AND ? ORDER BY si.WorkDate, st.Key",
        (user, lo, hi))]


# ==============================================================================================================================
# B1 + B3-6: one named row per D27 area; generation / import / purge leave only their hand-written row
# ==============================================================================================================================
def sec_b1_d27(run):
    ids, w, evidence, problems = run.ids, run.w, run.evidence, run.problems
    page, owner = run.pages[ACTOR], run.pages[OWNER]
    L = run.label
    desk = ids.desk
    fl = {t: max_id(t) for t in ("ShiftPrograms", "MasterPrograms", "HomeTypes", "DutyRotations", "VacationApprovalRules", "DistributionLists",
                                 "Announcements", "EmailTemplateCustomizations", "ShiftInstances", "ShiftAssignments", "ShiftTypes")}
    run.cleanups.append(("b1 fixtures", lambda: _clean_b1(run, fl)))
    gen_from, gen_to = w.d(21), w.d(27)

    # ---- Programs
    ui.goto(page, "/Owner/Programs")
    P = "/Owner/Programs?handler="
    d27_step(run, "program-create", lambda: post_form(page, P + "CreateProgram", [("ProgramName", f"{L}-prog"), ("ShiftTypeId", str(ids.st_morning)), ("SelectedDays", "Monday"),
                                                                                     ("SelectedDays", "Tuesday"), ("DefaultStaffing", "1"), ("PerDayStaffingJson", "{}")]),
             "ShiftProgramCreated", "ShiftProgram", name=f"{L}-prog", desk=desk, auto="ShiftProgram")
    prog = db.scalar("SELECT Id FROM ShiftPrograms WHERE Name = ?", (f"{L}-prog",))
    check(problems, bool(prog), "b1: the QA program was not created")
    if prog:
        ui.goto(page, "/Owner/Programs")
        d27_step(run, "program-update", lambda: post_form(page, P + "UpdateProgram", [("EditProgramId", str(prog)), ("ProgramName", f"{L}-prog2"), ("ShiftTypeId", str(ids.st_morning)),
                                                                                      ("SelectedDays", "Monday"), ("SelectedDays", "Tuesday"), ("SelectedDays", "Wednesday"),
                                                                                      ("DefaultStaffing", "2"), ("PerDayStaffingJson", "{}")]),
                 "ShiftProgramUpdated", "ShiftProgram", name=f"{L}-prog2", desk=desk, auto="ShiftProgram")
        ui.goto(page, "/Owner/Programs")
        _, rows = d27_step(run, "program-generate", lambda: post_form(page, P + "GenerateInstances", [("GenerateProgramId", str(prog)), ("GenerateStartDate", gen_from),
                                                                                                     ("GenerateEndDate", gen_to), ("OverwriteExisting", "false")]),
                           "ShiftProgramGenerated", "ShiftProgram", name=f"{L}-prog2", desk=desk, no_auto_of=("ShiftInstance", "ShiftAssignment"))
        evidence["b3_6_program_generate"] = {"rows": [compact(x) for x in rows], "autos": [x["Action"] for x in autos(rows)],
                                             "instancesCreated": db.count("ShiftInstances", "Id > ?", (fl["ShiftInstances"],))}
        check(problems, evidence["b3_6_program_generate"]["instancesCreated"] > 0, "b3-6: the program generation created no instance (nothing to prove)")

        # ---- Master programs (needs the program)
        ui.goto(page, "/Owner/MasterPrograms")
        M = "/Owner/MasterPrograms?handler="
        d27_step(run, "master-create", lambda: post_form(page, M + "CreateMasterProgram", [("MasterProgramName", f"{L}-master"), ("MasterProgramDescription", "QA"), ("SelectedProgramIds", str(prog))]),
                 "MasterProgramCreated", "MasterProgram", name=f"{L}-master", desk=desk, auto="MasterProgram")
        mp = db.scalar("SELECT Id FROM MasterPrograms WHERE Name = ?", (f"{L}-master",))
        check(problems, bool(mp), "b1: the QA master program was not created")
        if mp:
            ui.goto(page, "/Owner/MasterPrograms")
            d27_step(run, "master-update", lambda: post_form(page, M + "UpdateMasterProgram", [("EditMasterProgramId", str(mp)), ("MasterProgramName", f"{L}-master2"),
                                                                                              ("MasterProgramDescription", "QA2"), ("SelectedProgramIds", str(prog))]),
                     "MasterProgramUpdated", "MasterProgram", name=f"{L}-master2", desk=desk, auto="MasterProgram")
            ui.goto(page, "/Owner/MasterPrograms")
            _, rows = d27_step(run, "master-generate", lambda: post_form(page, M + "GenerateFromMaster", [("GenerateMasterProgramId", str(mp)), ("GenerateStartDate", w.d(28)),
                                                                                                        ("GenerateEndDate", w.d(34)), ("OverwriteExisting", "false")]),
                               "MasterProgramGenerated", "MasterProgram", name=f"{L}-master2", desk=desk, no_auto_of=("ShiftInstance", "ShiftAssignment"))
            evidence["b3_6_master_generate"] = {"rows": [compact(x) for x in rows], "autos": [x["Action"] for x in autos(rows)]}
            ui.goto(page, "/Owner/MasterPrograms")
            d27_step(run, "master-delete", lambda: post_form(page, M + f"DeleteMasterProgram&masterProgramId={mp}", []), "MasterProgramDeleted", "MasterProgram",
                     name=f"{L}-master2", desk=desk)
        ui.goto(page, "/Owner/Programs")
        d27_step(run, "program-delete", lambda: post_form(page, P + f"DeleteProgram&programId={prog}", []), "ShiftProgramDeleted", "ShiftProgram", name=f"{L}-prog2", desk=desk)

    # ---- Home types (the full lifecycle; the vacation section makes its own)
    ui.goto(page, f"/Admin/HomeTypes?MoleculeId={ids.mol}")
    H = f"/Admin/HomeTypes?MoleculeId={ids.mol}&handler="
    d27_step(run, "hometype-create", lambda: post_form(page, H + "Create", ht_fields(run, f"{L}-ht")), "HomeTypeCreated", "HomeType", name=f"{L}-ht", auto="HomeType")
    ht = db.scalar("SELECT Id FROM HomeTypes WHERE Name = ?", (f"{L}-ht",))
    check(problems, bool(ht), "b1: the QA home type was not created")
    if ht:
        ui.goto(page, f"/Admin/HomeTypes?MoleculeId={ids.mol}")
        d27_step(run, "hometype-edit", lambda: post_form(page, H + "Edit", [("EditId", str(ht)), ("EditName", f"{L}-ht2"), ("EditNameHe", f"{L}-ht2-he"), ("RuleCycleWeeks", "1"), ("RuleWeekOffsets", "0"),
                                                                                  ("RuleAnchor", w.d(0)), ("RuleHomeDays", "Tuesday"), ("RuleHomeDays", "Wednesday")]),
                 "HomeTypeUpdated", "HomeType", name=f"{L}-ht2", auto="HomeType")
        ui.goto(page, f"/Admin/HomeTypes?MoleculeId={ids.mol}")
        d27_step(run, "hometype-toggle-off", lambda: post_form(page, H + f"ToggleActive&id={ht}", []), "HomeTypeActiveChanged", "HomeType", name=f"{L}-ht2", auto="HomeType")
        d27_step(run, "hometype-toggle-on", lambda: post_form(page, H + f"ToggleActive&id={ht}", []), "HomeTypeActiveChanged", "HomeType", name=f"{L}-ht2", auto="HomeType")
        d27_step(run, "hometype-assign", lambda: post_form(page, H + "AssignUsers", [("AssignHomeTypeId", str(ht)), ("AssignUserIds", str(ids.subject2))]),
                 "HomeTypeUsersAssigned", "HomeType", name=f"{L}-ht2", subject=ids.subject2, no_auto_of=("ShiftAssignment", "ShiftInstance"))
        # Since the merged home-type sync, ASSIGNING a person fills their HOME days four months ahead by itself (HomeTypeService.HorizonMonths = 4), so a
        # keep-mode Generate over the next two weeks creates nothing and - by the page's own rule ("a run that created nothing writes none") - writes no
        # row.  The Generate step therefore runs over a range BEYOND that horizon, where it really creates rows; the near range is a separate step below.
        near_homes = home_rows(ids.subject2, w.d(0), w.d(13))
        check(problems, len(near_homes) >= 2, f"b3-6: assigning the person should already have filled the next two weeks with HOME rows (the sync): {near_homes!r}")
        far0 = datetime.date.today() + datetime.timedelta(days=5 * 31)
        far_from, far_to = far0.isoformat(), (far0 + datetime.timedelta(days=13)).isoformat()
        far_before = home_rows(ids.subject2, far_from, far_to)
        _, rows = d27_step(run, "hometype-generate", lambda: post_form(page, H + "Generate", [("GenerateHomeTypeId", str(ht)), ("GenerateStartDate", far_from),
                                                                                                ("GenerateEndDate", far_to), ("GenerateMode", "keep")]),
                           "HomeTypeGenerated", "HomeType", name=f"{L}-ht2", no_auto_of=("ShiftAssignment", "ShiftInstance"))
        homes = home_rows(ids.subject2, far_from, far_to)
        evidence["b3_6_hometype_generate"] = {"rows": [compact(x) for x in rows], "autos": [x["Action"] for x in autos(rows)], "range": [far_from, far_to],
                                              "homeRowsBefore": len(far_before), "homeRows": len(homes)}
        check(problems, len(homes) >= len(far_before) + 2, f"b3-6: the generation beyond the sync horizon should create HOME rows for the assigned person ({len(far_before)} before, {len(homes)} after)")
        # the documented counterpart: a keep-mode run that creates nothing (the already-synced next two weeks) writes NO row, and no Auto row either
        floor = audit_floor()
        g0 = post_form(page, H + "Generate", [("GenerateHomeTypeId", str(ht)), ("GenerateStartDate", w.d(0)), ("GenerateEndDate", w.d(13)), ("GenerateMode", "keep")])
        rows = rows_after(floor)
        note_rows(evidence, "b1/hometype-generate-nothing-new", rows)
        check(problems, g0["status"] == 200, f"b1 hometype-generate (nothing new): HTTP {g0['status']}")
        check(problems, not [x for x in rows if x["Action"] == "HomeTypeGenerated"] and not [x for x in autos(rows) if x["Action"].split(":")[1] in ("ShiftAssignment", "ShiftInstance")],
              f"b1 hometype-generate (nothing new): a keep-mode run over the already-synced range creates nothing, so it writes no HomeTypeGenerated row and no Auto shift row: {[compact(x) for x in rows]!r}")
        floor = audit_floor()
        ov = ui.api_post(page, "/Admin/HomeTypes?handler=SaveOverride", {"UserId": ids.subject2, "HomeTypeId": ht, "Dates": [w.d(4)]}, allow_reload_prone=True)
        rows = rows_after(floor)
        note_rows(evidence, "b1/hometype-override", rows)
        named = [x for x in rows if x["Action"] == "HomeTypeOverrideSaved"]
        check(problems, ov["status"] == 200 and len(named) == 1, f"b1 hometype-override: one HomeTypeOverrideSaved row expected (HTTP {ov['status']} {ov['body'][:120]}): {[compact(x) for x in rows]!r}")
        d27_step(run, "hometype-unassign", lambda: post_form(page, H + "UnassignUser", [("UnassignHomeTypeId", str(ht)), ("UnassignUserId", str(ids.subject2))]),
                 "HomeTypeUserUnassigned", "HomeType", name=f"{L}-ht2", subject=ids.subject2, no_auto_of=("ShiftAssignment", "ShiftInstance"))
        d27_step(run, "hometype-delete", lambda: post_form(page, H + f"Delete&id={ht}", []), "HomeTypeDeleted", "HomeType", name=f"{L}-ht2", no_auto_of=("ShiftAssignment", "ShiftInstance"))

    # ---- Duty rotation
    ui.goto(page, "/Admin/DutyRotation")
    D = "/Admin/DutyRotation?handler="
    d27_step(run, "rotation-create", lambda: post_form(page, D + "Create", [("RotationName", f"{L}-rot"), ("SelectedDutyType", "Hakam"), ("SelectedFrequency", "Weekly"),
                                                                              ("FormIncludeWeekends", "false"), ("FormMaxConsecutive", "1")]),
             "DutyRotationCreated", "DutyRotation", name=f"{L}-rot", auto="DutyRotation")
    rot = db.scalar("SELECT Id FROM DutyRotations WHERE Name = ?", (f"{L}-rot",))
    check(problems, bool(rot), "b1: the QA duty rotation was not created")
    if rot:
        ui.goto(page, f"/Admin/DutyRotation?rotationId={rot}")
        d27_step(run, "rotation-update", lambda: post_form(page, D + "Update", [("EditRotationId", str(rot)), ("EditName", f"{L}-rot2"), ("EditFrequency", "Biweekly"),
                                                                                  ("EditIncludeWeekends", "false"), ("EditMaxConsecutive", "2"), ("EditIsActive", "true")]),
                 "DutyRotationUpdated", "DutyRotation", name=f"{L}-rot2", auto="DutyRotation")
        for u in (ids.subject, ids.subject2):
            d27_step(run, f"rotation-add-{u}", lambda u=u: post_form(page, D + "AddUser", [("QueueRotationId", str(rot)), ("QueueUserId", str(u))]),
                     "DutyRotationMemberAdded", "DutyRotation", name=f"{L}-rot2", subject=u)
        d27_step(run, "rotation-reorder", lambda: post_form(page, D + "ReorderQueue", [("QueueRotationId", str(rot)), ("ReorderUserIds", f"{ids.subject2},{ids.subject}")]),
                 "DutyRotationReordered", "DutyRotation", name=f"{L}-rot2")
        d27_step(run, "rotation-remove", lambda: post_form(page, D + "RemoveUser", [("QueueRotationId", str(rot)), ("QueueUserId", str(ids.subject))]),
                 "DutyRotationMemberRemoved", "DutyRotation", name=f"{L}-rot2", subject=ids.subject)
        d27_step(run, "rotation-delete", lambda: post_form(page, D + f"Delete&id={rot}", []), "DutyRotationDeleted", "DutyRotation", name=f"{L}-rot2")

    # ---- Approval rules (Owner: Grant:SystemConfiguration); filed under the RULE's desk, not the claim's
    ui.goto(owner, "/Admin/Settings/ApprovalRules")
    R = "/Admin/Settings/ApprovalRules?handler="
    owner_desk = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (run.uid(OWNER),))
    d27_step(run, "rule-create", lambda: post_form(owner, R + "Create", [("Form.JobTypeId", str(ids.jt)), ("Form.ApproverUserId", str(run.uid(ACTOR))), ("Form.ApproverGrantKey", "ApproveVacations"),
                                                                           ("Form.MaxAutoApproveDays", "0"), ("Form.ExtendedLeaveDaysThreshold", "5"), ("Form.Priority", "9")]),
             "ApprovalRuleCreated", "VacationApprovalRule", name="approval rule for job type", desk=owner_desk, auto="VacationApprovalRule")
    rule = db.scalar("SELECT Id FROM VacationApprovalRules WHERE Id > ? ORDER BY Id DESC LIMIT 1", (fl["VacationApprovalRules"],))
    check(problems, bool(rule), "b1: the QA approval rule was not created")
    if rule:
        ui.goto(owner, "/Admin/Settings/ApprovalRules")
        d27_step(run, "rule-update", lambda: post_form(owner, R + "Update", [("Form.Id", str(rule)), ("Form.JobTypeId", str(ids.jt)), ("Form.ApproverUserId", str(run.uid(ACTOR))),
                                                                              ("Form.ApproverGrantKey", "ApproveVacations"), ("Form.MaxAutoApproveDays", "1"),
                                                                              ("Form.ExtendedLeaveDaysThreshold", "5"), ("Form.Priority", "9"), ("Form.IsActive", "true")]),
                 "ApprovalRuleUpdated", "VacationApprovalRule", name="approval rule for job type", desk=owner_desk, auto="VacationApprovalRule")
        d27_step(run, "rule-delete", lambda: post_form(owner, R + f"Delete&ruleId={rule}", []), "ApprovalRuleDeleted", "VacationApprovalRule", name="approval rule for job type", desk=owner_desk)

    # ---- Distribution lists (JSON)
    ui.goto(page, week_url(run))     # the manager modal lives on the Shifts calendar; the handler page itself has no antiforgery token
    DL = "/Calendar/ManageDistributionLists?handler="
    d27_step(run, "list-create", lambda: ui.api_post(page, DL + "Create", {"MoleculeId": ids.mol, "Name": f"{L}-list", "UserIds": [ids.subject, ids.subject2]}, allow_reload_prone=True),
             "DistributionListCreated", "DistributionList", name=f"{L}-list", auto="DistributionList")
    lst = db.scalar("SELECT Id FROM DistributionLists WHERE Name = ?", (f"{L}-list",))
    check(problems, bool(lst), "b1: the QA distribution list was not created")
    if lst:
        _, rows = d27_step(run, "list-update", lambda: ui.api_post(page, DL + "Update", {"ListId": lst, "Name": f"{L}-list2", "UserIds": [ids.subject]}, allow_reload_prone=True),
                           "DistributionListUpdated", "DistributionList", name=f"{L}-list2")
        upd = [x for x in rows if x["Action"] == "DistributionListUpdated"]
        check(problems, bool(upd) and "-1" in (upd[0]["Description"] or ""), f"b1 list-update: the row should count the members (+0 / -1): {[x['Description'] for x in upd]!r}")
        d27_step(run, "list-delete", lambda: ui.api_post(page, DL + "Delete", {"ListId": lst}, allow_reload_prone=True), "DistributionListDeleted", "DistributionList", name=f"{L}-list2")

    # ---- Announcements (title only, never the text)
    ui.goto(page, "/Admin/Announcements")
    A = "/Admin/Announcements?handler="
    text = f"{L} ANNOUNCE-BODY"
    d27_step(run, "announcement-create", lambda: post_form(page, A + "Create", [("Title", f"{L}-ann"), ("AnnouncementContent", text), ("Scope", "0"), ("IsPinned", "false")]),
             "AnnouncementCreated", "Announcement", name=f"{L}-ann", auto="Announcement")
    ann = db.scalar("SELECT Id FROM Announcements WHERE Title = ?", (f"{L}-ann",))
    check(problems, bool(ann), "b1: the QA announcement was not created")
    if ann:
        ui.goto(page, "/Admin/Announcements")
        d27_step(run, "announcement-toggle", lambda: post_form(page, A + f"ToggleActive&id={ann}", []), "AnnouncementActiveChanged", "Announcement", name=f"{L}-ann", auto="Announcement")
        d27_step(run, "announcement-delete", lambda: post_form(page, A + f"Delete&id={ann}", []), "AnnouncementDeleted", "Announcement", name=f"{L}-ann")
        check(problems, all("ANNOUNCE-BODY" not in ((x["Details"] or "") + (x["Description"] or "")) for x in rows_after(fl_floor(run))), "b1: the announcement text appears in no audit row")

    # ---- E-mail templates (Owner): the TYPE only, never the text
    ui.goto(owner, "/Owner/EmailTemplates")
    E = "/Owner/EmailTemplates?handler="
    body = f"{L} EMAIL-BODY"
    d27_step(run, "template-save", lambda: post_form(owner, E + "SaveTemplate", [("EditingTemplateType", "ShiftAssigned"), ("CustomMessage", body), ("IsEnabled", "true"), ("IsEnabled", "false")]),
             "EmailTemplateSaved", "EmailTemplate", name="ShiftAssigned", auto="EmailTemplate")
    ui.goto(owner, "/Owner/EmailTemplates")
    d27_step(run, "template-apply-all", lambda: post_form(owner, E + "ApplyToAllCompanies", [("EditingTemplateType", "ShiftChanged"), ("CustomMessage", body), ("IsEnabled", "true"), ("IsEnabled", "false")]),
             "EmailTemplateAppliedToAllDesks", "EmailTemplate", name="ShiftChanged")
    ui.goto(owner, "/Owner/EmailTemplates")
    d27_step(run, "template-reset", lambda: post_form(owner, E + "ResetTemplate&templateType=ShiftAssigned", []), "EmailTemplateReset", "EmailTemplate", name="ShiftAssigned")
    check(problems, all("EMAIL-BODY" not in ((x["Details"] or "") + (x["Description"] or "")) for x in rows_after(fl_floor(run))), "b1: the e-mail template text appears in no audit row")

    # ---- the whole B1 run: every Auto row of it is clean of forbidden properties
    scan_forbidden(problems, autos(rows_after(fl_floor(run))), "b1/scan")


def fl_floor(run):
    return run.floors["AuditLogs"]


def _clean_b1(run, fl):
    users_with = db.q("SELECT Id FROM Users WHERE HomeTypeId IS NOT NULL AND HomeTypeId > ?", (fl["HomeTypes"],))
    for u in users_with:
        db.fixture_write("UPDATE Users SET HomeTypeId = NULL WHERE Id = ?", (u["Id"],), label=run.label)
    if "HomeGeneratedThrough" in db.columns("Users"):
        db.fixture_write("UPDATE Users SET HomeGeneratedThrough = NULL WHERE Id = ?", (run.ids.subject2,), label=run.label)
    for table, floor_key in (("MasterPrograms", "MasterPrograms"), ("ShiftPrograms", "ShiftPrograms"), ("HomeTypes", "HomeTypes"), ("DutyRotations", "DutyRotations"),
                             ("VacationApprovalRules", "VacationApprovalRules"), ("DistributionLists", "DistributionLists"), ("Announcements", "Announcements"),
                             ("EmailTemplateCustomizations", "EmailTemplateCustomizations")):
        purge(run, table, "Id > ?", (fl[floor_key],))
    db.fixture_write("DELETE FROM ShiftAssignments WHERE Id > ?", (fl["ShiftAssignments"],), label=run.label)
    db.fixture_write("DELETE FROM ShiftInstances WHERE Id > ? AND NOT EXISTS (SELECT 1 FROM ShiftAssignments sa WHERE sa.ShiftInstanceId = ShiftInstances.Id)", (fl["ShiftInstances"],), label=run.label)
    db.fixture_write("DELETE FROM ShiftTypes WHERE Id > ? AND Key LIKE 'HOME%' AND NOT EXISTS (SELECT 1 FROM ShiftInstances si WHERE si.ShiftTypeId = ShiftTypes.Id)", (fl["ShiftTypes"],), label=run.label)


# ==============================================================================================================================
# B3-5: vacation approval with HomeUnification for a person on a home rotation
# ==============================================================================================================================
SHIFT_ENTITIES = ("ShiftAssignment", "ShiftInstance", "ShiftType")


def home_autos(rows):
    """-> (added, other): the Auto rows of the shift-row entities, split into the derived rows' additions and everything else (deletions, edits)."""
    got = [x for x in autos(rows) if x["Action"].split(":")[1] in SHIFT_ENTITIES]
    return [x for x in got if x["Action"].endswith(":Added")], [x for x in got if not x["Action"].endswith(":Added")]


def assignments_by_id():
    """Every ShiftAssignment of the lane DB as ``{Id: UserId}`` (read-only): the before / after sets whose difference is "the assignments an action freed"."""
    return {r["Id"]: r["UserId"] for r in db.q("SELECT Id, UserId FROM ShiftAssignments")}


def check_freed_audit(run, label, rows, before, after, person, hand_action, *, min_freed):
    """The controller's ruling (ledger item 34, finding 1): approving a vacation and entering a manual time off DELETE the person's own assignments in the
    range (the rotation HOME rows included).  That is real, per-row-audited work that no hand-written row lists, so the Auto rows are EXPECTED:

      * exactly ONE hand-written row (``hand_action``);
      * exactly one ``Auto:ShiftAssignment:Deleted`` row per assignment the action freed (the freed set = the DB's assignment ids before minus after;
        every freed assignment belonged to ``person``), the row's EntityId = that assignment, its SubjectUserId = ``person``;
      * NO ``Auto:ShiftAssignment:Added`` / ``Auto:ShiftInstance:Added`` (or other shift-row Auto row) from the HOME materialiser - the derived rows are
        written inside a suppress-only scope.
    ``min_freed`` = 0 is the negative control (a person with nothing to free): then there is no Deleted row at all."""
    problems = run.problems
    freed = {i: before[i] for i in before if i not in after}
    handrows = [x for x in hand(rows) if x["Action"] != "LoginSucceeded"]
    check(problems, len(handrows) == 1 and handrows[0]["Action"] == hand_action,
          f"b3_vacation {label}: exactly ONE hand-written row ({hand_action}) expected: {[compact(x) for x in handrows]!r}")
    added, other = home_autos(rows)
    check(problems, not added, f"b3_vacation {label}: NO Auto:ShiftAssignment:Added / Auto:ShiftInstance:Added row from the HOME materialiser: {[compact(x) for x in added[:3]]!r}")
    deleted = [x for x in other if x["Action"] == "Auto:ShiftAssignment:Deleted"]
    stray = [x for x in other if x["Action"] != "Auto:ShiftAssignment:Deleted"]
    check(problems, not stray, f"b3_vacation {label}: no shift-row Auto row other than the per-assignment Deleted rows: {[compact(x) for x in stray[:3]]!r}")
    check(problems, len(freed) >= min_freed, f"b3_vacation {label}: the action should have freed at least {min_freed} assignment(s) (the premise of the count): freed {sorted(freed)!r}")
    check(problems, all(u == person for u in freed.values()), f"b3_vacation {label}: every freed assignment should be the person's own: {freed!r}")
    got = sorted(int(x["EntityId"]) for x in deleted)
    check(problems, got == sorted(freed),
          f"b3_vacation {label}: exactly one Auto:ShiftAssignment:Deleted row per freed assignment: freed {sorted(freed)!r}, audited {got!r}: {[compact(x) for x in deleted[:4]]!r}")
    check(problems, all(x["SubjectUserId"] == person for x in deleted), f"b3_vacation {label}: every Deleted row names the person as its subject ({person}): {[compact(x) for x in deleted[:3]]!r}")
    run.evidence["b3_vacation"].setdefault("freed", {})[label] = {"freedAssignmentIds": sorted(freed), "auditedDeletedEntityIds": got,
                                                                 "handRows": [x["Action"] for x in handrows], "autoActions": sorted(x["Action"] for x in autos(rows))}


def sec_b3_vacation(run):
    ids, w, evidence, problems = run.ids, run.w, run.evidence, run.problems
    page = run.pages[ACTOR]
    emp = run.login("alhut2_tzafona")
    person = ids.subject2
    L = run.label
    fl = {t: max_id(t) for t in ("HomeTypes", "ShiftInstances", "ShiftAssignments", "ShiftTypes", "TimeOffRequests")}
    run.cleanups.append(("vacation fixtures", lambda: _clean_vacation(run, fl, person)))
    evidence["b3_vacation"] = {}
    ev = evidence["b3_vacation"]
    hflag = db.scalar("SELECT IsEnabled FROM FeatureFlags WHERE Name = 'FF_HOME_UNIFICATION' AND CompanyId IS NULL AND UserId IS NULL")
    check(problems, bool(hflag), f"b3_vacation: FF_HOME_UNIFICATION should be ON in the lane (the premise of the step): {hflag!r}")

    # a rotation: HOME on Tuesday and Wednesday, every week; the person is assigned and 3 weeks are generated
    ui.goto(page, f"/Admin/HomeTypes?MoleculeId={ids.mol}")
    H = f"/Admin/HomeTypes?MoleculeId={ids.mol}&handler="
    post_form(page, H + "Create", ht_fields(run, f"{L}-rot-ht"))
    ht = db.scalar("SELECT Id FROM HomeTypes WHERE Name = ?", (f"{L}-rot-ht",))
    check(problems, bool(ht), "b3_vacation: the QA home type was not created")
    if not ht:
        return
    ui.goto(page, f"/Admin/HomeTypes?MoleculeId={ids.mol}")
    post_form(page, H + "AssignUsers", [("AssignHomeTypeId", str(ht)), ("AssignUserIds", str(person))])
    ui.goto(page, f"/Admin/HomeTypes?MoleculeId={ids.mol}")
    post_form(page, H + "Generate", [("GenerateHomeTypeId", str(ht)), ("GenerateStartDate", w.d(0)), ("GenerateEndDate", w.d(20)), ("GenerateMode", "keep")])
    base = home_rows(person, w.d(0), w.d(20))
    ev["rotationHomeRows"] = [list(x) for x in base]
    check(problems, any(x[0] == w.d(2) and x[1] == "HOME" for x in base) and any(x[0] == w.d(3) and x[1] == "HOME" for x in base),
          f"b3_vacation: the rotation should give HOME on Tuesday {w.d(2)} and Wednesday {w.d(3)}: {base!r}")

    # ---- the person files a vacation Monday..Thursday, the approver approves it
    ui.goto(emp, "/My/Requests")
    floor = audit_floor()
    r = post_form(emp, "/My/Requests?handler=TimeOff", [("TimeOffRequest.StartDate", w.d(1)), ("TimeOffRequest.EndDate", w.d(4)), ("TimeOffRequest.Type", "0"),
                                                        ("TimeOffRequest.Reason", f"{L} vac"), ("TimeOffRequest.Private", "false"), ("TimeOffRequest.ApproverId", str(run.uid(ACTOR)))])
    req = db.scalar("SELECT Id FROM TimeOffRequests WHERE UserId = ? AND StartDate = ? AND Id > ?", (person, w.d(1), fl["TimeOffRequests"]))
    note_rows(evidence, "b3_vacation/filed", rows_after(floor))
    check(problems, bool(req), f"b3_vacation: the vacation was not filed (HTTP {r['status']} {r['url']})")
    if not req:
        return
    ev["status_after_filing"] = db.scalar("SELECT Status FROM TimeOffRequests WHERE Id = ?", (req,))
    appr = run.pages[ACTOR]
    ui.goto(appr, "/Requests")
    floor = audit_floor()
    rotation_in_range = [x for x in base if w.d(1) <= x[0] <= w.d(4)]       # the rotation's HOME rows the vacation Monday..Thursday covers
    before = assignments_by_id()
    r = post_form(appr, f"/Requests?handler=ApproveTimeOff&id={req}", [])
    after = assignments_by_id()
    rows = rows_after(floor)
    note_rows(evidence, "b3_vacation/approved", rows)
    status = db.scalar("SELECT Status FROM TimeOffRequests WHERE Id = ?", (req,))
    check(problems, status == 1, f"b3_vacation: the request should be approved (Status {status!r}, HTTP {r['status']} {r['url']})")
    check(problems, len([x for x in rows if x["Action"] == "TimeOffRequestApproved"]) == 1, f"b3_vacation: exactly ONE TimeOffRequestApproved row: {[compact(x) for x in rows]!r}")
    # ledger item 34 finding 1 (controller ruling): the approval frees the person's own assignments in the range, the rotation HOME rows included; that is
    # real deletion work and is audited as one Auto:ShiftAssignment:Deleted row per assignment freed.  The HOME materialiser adds NO Auto row.
    check_freed_audit(run, "approval", rows, before, after, person, "TimeOffRequestApproved", min_freed=len(rotation_in_range))
    homes = home_rows(person, w.d(0), w.d(8))
    ev["homeRowsAfterApproval"] = [list(x) for x in homes]
    ev["approvalSideEffectDeletes"] = [compact(x) for x in home_autos(rows)[1]]
    ev["note"] = ("the /Requests page approval path never calls the HOME materialiser (VacationApprovalService.ApproveAsync has no caller outside tests); "
                  "so no HOME rows are materialised by the approval itself on this build: the materialiser runs on shorten, cancel and the manual time off")
    ev["approvalAutoActions"] = sorted(x["Action"] for x in autos(rows))

    # the calendar draws them
    ui.goto(page, week_url(run))
    home_st = db.scalar("SELECT Id FROM ShiftTypes WHERE Key = 'HOME' AND MoleculeId = ?", (ids.mol,))
    drawn = ui.observe(page, f"() => !!document.querySelector('td[data-row-id=\"shift-{home_st}\"][data-date=\"{w.d(2)}\"] [data-user-id=\"{person}\"]')", ms=15000)
    has_row = page.evaluate(f"() => !!document.querySelector('tr[data-row-id=\"shift-{home_st}\"]')")
    ev["calendar"] = {"homeRowPresent": has_row, "chipDrawnOnTuesday": drawn}
    ui.shot(page, "p11b_vacation_calendar_home_rows")

    # ---- cancel of an APPROVED request: the service only cancels a Pending one (observation) ----
    floor = audit_floor()
    ui.goto(emp, "/My/Requests")
    c = ui.api_post(emp, f"/Api/TimeOffRequest/{req}?handler=Cancel", {}, allow_reload_prone=True)
    ev["cancelOfApproved"] = {"http": c["status"], "body": c["body"][:160], "newAuditRows": [compact(x) for x in rows_after(floor)]}

    # ---- shorten: Monday..Tuesday; Wednesday (a rotation day) goes back to the rotation's HOME ----
    floor = audit_floor()
    u = ui.api_post(emp, f"/Api/TimeOffRequest/{req}?handler=UpdateDates", {"NewStart": w.d(1), "NewEnd": w.d(2)}, allow_reload_prone=True)
    rows = rows_after(floor)
    note_rows(evidence, "b3_vacation/shortened", rows)
    check(problems, u["status"] == 200, f"b3_vacation: shortening should be accepted: HTTP {u['status']} {u['body'][:200]}")
    check(problems, len([x for x in rows if x["Action"] == "TimeOffRequestDatesUpdated"]) == 1, f"b3_vacation: exactly ONE TimeOffRequestDatesUpdated row: {[compact(x) for x in rows]!r}")
    added, other = home_autos(rows)
    check(problems, not added and not other, f"b3_vacation: NO HOME Auto row for the shortening (the sync and the restore are bulk-suppressed): {[compact(x) for x in added + other][:3]!r}")
    homes = home_rows(person, w.d(0), w.d(8))
    ev["homeRowsAfterShorten"] = [list(x) for x in homes]
    check(problems, any(x[0] == w.d(1) and x[1] == "HOME" and x[2] == req for x in homes) and any(x[0] == w.d(2) and x[1] == "HOME" and x[2] == req for x in homes),
          f"b3_vacation: the shortened request should hold HOME on {w.d(1)} and {w.d(2)}: {homes!r}")
    wed = [x for x in homes if x[0] == w.d(3) and x[1] == "HOME" and x[2] is None]
    ev["wednesdayRotationHomeRestoredAfterShorten"] = bool(wed)
    check(problems, not [x for x in homes if x[0] == w.d(4) and x[2] == req], f"b3_vacation: Thursday {w.d(4)} must no longer be covered by the request: {homes!r}")

    # ---- a PENDING vacation on two rotation days, cancelled: the rotation stays / is restored ----
    ui.goto(emp, "/My/Requests")
    r = post_form(emp, "/My/Requests?handler=TimeOff", [("TimeOffRequest.StartDate", w.d(9)), ("TimeOffRequest.EndDate", w.d(10)), ("TimeOffRequest.Type", "0"),
                                                        ("TimeOffRequest.Reason", f"{L} vac2"), ("TimeOffRequest.Private", "false"), ("TimeOffRequest.ApproverId", str(run.uid(ACTOR)))])
    req2 = db.scalar("SELECT Id FROM TimeOffRequests WHERE UserId = ? AND StartDate = ? AND Id > ?", (person, w.d(9), fl["TimeOffRequests"]))
    check(problems, bool(req2), f"b3_vacation: the second vacation was not filed (HTTP {r['status']})")
    if req2:
        floor = audit_floor()
        c = ui.api_post(emp, f"/Api/TimeOffRequest/{req2}?handler=Cancel", {}, allow_reload_prone=True)
        rows = rows_after(floor)
        note_rows(evidence, "b3_vacation/cancelled-pending", rows)
        check(problems, c["status"] == 200, f"b3_vacation: cancelling a PENDING request: HTTP {c['status']} {c['body'][:200]}")
        check(problems, len([x for x in rows if x["Action"] == "TimeOffRequestCanceled"]) == 1, f"b3_vacation: exactly ONE TimeOffRequestCanceled row: {[compact(x) for x in rows]!r}")
        added, other = home_autos(rows)
        check(problems, not added and not other, f"b3_vacation: NO HOME Auto row for the cancel (the restore is bulk-suppressed): {[compact(x) for x in added + other][:3]!r}")
        homes = home_rows(person, w.d(9), w.d(10))
        ev["homeRowsAfterCancel"] = [list(x) for x in homes]
        check(problems, {x[0] for x in homes if x[1] == "HOME"} >= {w.d(9), w.d(10)}, f"b3_vacation: the rotation's HOME rows on {w.d(9)} and {w.d(10)} should be present after the cancel: {homes!r}")

    # ---- a manual time off entered on the calendar (an approved request + HOME rows in one go) ----
    ui.goto(page, week_url(run))
    floor = audit_floor()
    before = assignments_by_id()
    q = ui.api_post(page, "/Api/Calendar/QuickAddTimeOff", {"userId": person, "type": "vacation", "date": w.d(16), "label": f"{L} manual"})
    after = assignments_by_id()
    rows = rows_after(floor)
    note_rows(evidence, "b3_vacation/manual", rows)
    check(problems, json_ok(q), f"b3_vacation: the manual time off: HTTP {q['status']} {q['body'][:200]}")
    check(problems, len([x for x in rows if x["Action"] == "TimeOffEnteredOnCalendar"]) == 1, f"b3_vacation: exactly ONE TimeOffEnteredOnCalendar row: {[compact(x) for x in rows]!r}")
    # ledger item 34 finding 1: the manual time off frees the rotation's HOME row of that day -> exactly one Auto:ShiftAssignment:Deleted row for it, no Added row
    check_freed_audit(run, "manual", rows, before, after, person, "TimeOffEnteredOnCalendar", min_freed=1)
    ev["manualSideEffectDeletes"] = [compact(x) for x in home_autos(rows)[1]]
    homes = home_rows(person, w.d(16), w.d(17))
    ev["homeRowsAfterManual"] = [list(x) for x in homes]
    check(problems, any(x[0] == w.d(16) and x[1] == "HOME" and x[2] is not None for x in homes), f"b3_vacation: the manual leave should materialise HOME on {w.d(16)}: {homes!r}")

    # ---- NEGATIVE CONTROL (a second person with NOTHING to free): the same two paths write their one hand-written row and NO Auto:ShiftAssignment:Deleted
    # (and no Added) row - so the Deleted rows above are the freed assignments and not a blanket row of every approval / manual entry.
    ctrl = ids.subject
    ctrl_emp = run.login("alhut1_tzafona")
    held = db.scalar("SELECT COUNT(*) FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE sa.UserId = ? AND si.WorkDate BETWEEN ? AND ?", (ctrl, w.d(1), w.d(17)))
    check(problems, held == 0, f"b3_vacation control: the control person {ctrl} must hold no assignment in {w.d(1)}..{w.d(17)} (the premise): {held}")
    ui.goto(ctrl_emp, "/My/Requests")
    r = post_form(ctrl_emp, "/My/Requests?handler=TimeOff", [("TimeOffRequest.StartDate", w.d(1)), ("TimeOffRequest.EndDate", w.d(4)), ("TimeOffRequest.Type", "0"),
                                                             ("TimeOffRequest.Reason", f"{L} vac ctrl"), ("TimeOffRequest.Private", "false"), ("TimeOffRequest.ApproverId", str(run.uid(ACTOR)))])
    creq = db.scalar("SELECT Id FROM TimeOffRequests WHERE UserId = ? AND StartDate = ? AND Id > ?", (ctrl, w.d(1), fl["TimeOffRequests"]))
    check(problems, bool(creq), f"b3_vacation control: the control person's vacation was not filed (HTTP {r['status']} {r['url']})")
    if creq:
        ui.goto(appr, "/Requests")
        floor = audit_floor()
        before = assignments_by_id()
        r = post_form(appr, f"/Requests?handler=ApproveTimeOff&id={creq}", [])
        after = assignments_by_id()
        rows = rows_after(floor)
        note_rows(evidence, "b3_vacation/control-approved", rows)
        check(problems, db.scalar("SELECT Status FROM TimeOffRequests WHERE Id = ?", (creq,)) == 1, f"b3_vacation control: the control request should be approved (HTTP {r['status']} {r['url']})")
        check_freed_audit(run, "control-approval", rows, before, after, ctrl, "TimeOffRequestApproved", min_freed=0)
        check(problems, not [x for x in autos(rows) if x["Action"] == "Auto:ShiftAssignment:Deleted"], f"b3_vacation control: the control approval writes NO Auto:ShiftAssignment:Deleted row: {[compact(x) for x in autos(rows)][:3]!r}")
    ui.goto(page, week_url(run))
    floor = audit_floor()
    before = assignments_by_id()
    q = ui.api_post(page, "/Api/Calendar/QuickAddTimeOff", {"userId": ctrl, "type": "vacation", "date": w.d(17), "label": f"{L} manual ctrl"})
    after = assignments_by_id()
    rows = rows_after(floor)
    note_rows(evidence, "b3_vacation/control-manual", rows)
    check(problems, json_ok(q), f"b3_vacation control: the control manual time off: HTTP {q['status']} {q['body'][:200]}")
    check_freed_audit(run, "control-manual", rows, before, after, ctrl, "TimeOffEnteredOnCalendar", min_freed=0)
    check(problems, not [x for x in autos(rows) if x["Action"] == "Auto:ShiftAssignment:Deleted"], f"b3_vacation control: the control manual time off writes NO Auto:ShiftAssignment:Deleted row: {[compact(x) for x in autos(rows)][:3]!r}")


def _clean_vacation(run, fl, person):
    db.fixture_write("DELETE FROM ShiftAssignments WHERE Id > ?", (fl["ShiftAssignments"],), label=run.label)
    db.fixture_write("UPDATE Users SET HomeTypeId = NULL WHERE Id = ?", (person,), label=run.label)
    if "HomeGeneratedThrough" in db.columns("Users"):      # the merged home-type sync leaves its horizon on the person (a column the plan-11-only build does not have)
        db.fixture_write("UPDATE Users SET HomeGeneratedThrough = NULL WHERE Id = ?", (person,), label=run.label)
    purge(run, "HomeTypes", "Id > ?", (fl["HomeTypes"],))
    db.fixture_write("DELETE FROM TimeOffRequests WHERE Id > ?", (fl["TimeOffRequests"],), label=run.label)
    db.fixture_write("DELETE FROM ShiftInstances WHERE Id > ? AND NOT EXISTS (SELECT 1 FROM ShiftAssignments sa WHERE sa.ShiftInstanceId = ShiftInstances.Id)", (fl["ShiftInstances"],), label=run.label)
    db.fixture_write("DELETE FROM ShiftTypes WHERE Id > ? AND Key LIKE 'HOME%' AND NOT EXISTS (SELECT 1 FROM ShiftInstances si WHERE si.ShiftTypeId = ShiftTypes.Id)", (fl["ShiftTypes"],), label=run.label)


# ==============================================================================================================================
# B3-7: the viewers
# ==============================================================================================================================
CONTRAST_JS = r"""(sel) => {
  const parse = (c) => { const m = c.match(/rgba?\(([^)]+)\)/); if (!m) return null; const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number);
    return {r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1}; };
  const over = (t, b) => { const a = t.a + b.a * (1 - t.a); if (a === 0) return {r: 0, g: 0, b: 0, a: 0};
    return {r: (t.r * t.a + b.r * b.a * (1 - t.a)) / a, g: (t.g * t.a + b.g * b.a * (1 - t.a)) / a, b: (t.b * t.a + b.b * b.a * (1 - t.a)) / a, a}; };
  const bgOf = (el) => { const layers = []; for (let e = el; e; e = e.parentElement) { const c = parse(getComputedStyle(e).backgroundColor);
      if (c && c.a > 0) { layers.push(c); if (c.a >= 1) break; } }
    let base = {r: 255, g: 255, b: 255, a: 1}; for (let i = layers.length - 1; i >= 0; i--) base = over(layers[i], base); return base; };
  const lum = (c) => { const f = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); }; return 0.2126 * f(c.r) + 0.7152 * f(c.g) + 0.0722 * f(c.b); };
  const out = [];
  for (const el of Array.from(document.querySelectorAll(sel))) {
    if (!el.offsetParent && getComputedStyle(el).position !== 'fixed') continue;     // hidden (an unopened details row)
    const text = (el.textContent || '').trim(); if (!text) continue;
    const cs = getComputedStyle(el); const fg = parse(cs.color); if (!fg) { out.push({text: text.slice(0, 40), ratio: null, color: cs.color}); continue; }
    const bg = bgOf(el); const fgc = over(fg, bg); const l1 = lum(fgc), l2 = lum(bg);
    out.push({text: text.slice(0, 40), ratio: (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05), color: cs.color, bg: `rgb(${Math.round(bg.r)}, ${Math.round(bg.g)}, ${Math.round(bg.b)})`});
  }
  return out;
}"""

VIEW_STATE_JS = r"""() => {
  const q = (s) => Array.from(document.querySelectorAll(s));
  const surface = (() => { const d = document.createElement('div'); d.style.background = 'var(--surface)'; document.body.appendChild(d); const c = getComputedStyle(d).backgroundColor; d.remove(); return c; })();
  const th = q('table.audit-change-table thead th').filter(e => e.offsetParent);
  const pre = q('pre.details-pre').filter(e => e.offsetParent);
  const cellPad = q('table.audit-change-table td').filter(e => e.offsetParent).slice(0, 1).map(e => getComputedStyle(e).padding);
  const outerPad = q('table.audit-table > tbody > tr:not(.details-row) > td').slice(0, 1).map(e => getComputedStyle(e).padding);
  return {
    theme: document.documentElement.getAttribute('data-theme'), dir: document.documentElement.getAttribute('dir'), lang: document.documentElement.getAttribute('lang'),
    surface, changeTables: q('table.audit-change-table').length,
    thText: th.slice(0, 3).map(e => e.textContent.trim()), thTransform: th.slice(0, 3).map(e => getComputedStyle(e).textTransform),
    redactedLabels: q('.audit-change-empty').map(e => e.textContent.trim()).filter(t => t && t !== '—').slice(0, 4),
    truncated: q('.audit-change-truncated').map(e => e.textContent.trim()),
    bulkLists: q('ul.audit-bulk-counts').map(e => e.textContent.replace(/\s+/g, ' ').trim()),
    bulkEmpty: q('p.audit-bulk-empty').map(e => e.textContent.trim()),
    preCount: pre.length, preBg: pre.slice(0, 1).map(e => getComputedStyle(e).backgroundColor), preText: pre.slice(0, 6).map(e => e.textContent.trim().slice(0, 80)),
    cellPad, outerPad,
    optionTexts: q('#auditEntityType option').map(o => [o.value, o.textContent.trim()]),
    toggles: q('.audit-details-toggle').length,
    filterNote: (q('.filter-note')[0] || {}).textContent || '',
    hideChecked: !!(q('input[name=HideAutomatic]')[0] || {}).checked,
    rows: q('table.audit-table > tbody > tr:not(.details-row)').length,
    overflowX: document.documentElement.scrollWidth > document.documentElement.clientWidth,
  };
}"""

OPEN_ALL_JS = r"""() => { let n = 0; for (const b of document.querySelectorAll('.audit-details-toggle')) { if (b.getAttribute('aria-expanded') !== 'true') { b.click(); n++; } } return n; }"""

TOGGLE_IDS_JS = r"""() => Array.from(document.querySelectorAll('.audit-details-toggle')).map(b => Number((b.getAttribute('aria-controls') || '').replace('details', '')))"""

OVERFLOW_JS = r"""() => { const vw = document.documentElement.clientWidth;
  return {scrollW: document.documentElement.scrollWidth, clientW: vw,
          over: Array.from(document.querySelectorAll('body *')).filter(e => e.offsetParent && e.getBoundingClientRect().right > vw + 1)
            .slice(0, 6).map(e => e.tagName.toLowerCase() + '.' + String(e.className || '').slice(0, 50) + ' right=' + Math.round(e.getBoundingClientRect().right))}; }"""

REACH_JS = r"""() => { const t = Array.from(document.querySelectorAll('table.audit-change-table')).find(e => e.offsetParent); if (!t) return null;
  const chain = []; let scroller = null;
  for (let e = t.parentElement; e && e !== document.documentElement; e = e.parentElement) { const cs = getComputedStyle(e);
    if (e.scrollWidth > e.clientWidth + 1 || cs.overflowX !== 'visible') chain.push({el: e.tagName.toLowerCase() + '.' + String(e.className || '').slice(0, 40), ox: cs.overflowX, scrollW: e.scrollWidth, clientW: e.clientWidth});
    if (!scroller && (cs.overflowX === 'auto' || cs.overflowX === 'scroll')) scroller = e.tagName.toLowerCase() + '.' + String(e.className || '').slice(0, 40); }
  const ths = Array.from(t.querySelectorAll('thead th')).map(h => { const r = h.getBoundingClientRect(); return [h.textContent.trim(), Math.round(r.left), Math.round(r.right)]; });
  const tr = t.getBoundingClientRect();
  return {tableLeft: Math.round(tr.left), tableRight: Math.round(tr.right), viewport: document.documentElement.clientWidth, scrollingAncestor: scroller, ths, chain: chain.slice(0, 6)}; }"""

CSV_JS = r"""async (url) => { const r = await fetch(url, {credentials: 'same-origin'}); const t = await r.text(); return {status: r.status, text: t, type: r.headers.get('content-type')}; }"""


def csv_col(rows, name):
    """The values of the column ``name`` of a parsed audit CSV (header row first)."""
    if not rows:
        return []
    i = rows[0].index(name)
    return [r[i] for r in rows[1:] if len(r) > i]


def csv_rows(text):
    """The rows of the audit CSV (BOM stripped) as lists of fields."""
    import csv as _csv
    import io as _io
    return list(_csv.reader(_io.StringIO(text.lstrip("﻿"))))


def insert_audit_fixture(run, action, entity, entity_id, description, details=None, desk=1):
    """One labelled QA row for the viewer (a plain-text legacy row, a truncated v1 row, a type spelled the other way): the PRODUCT cannot be made to
    write these on demand.  Removed again by label in the cleanup."""
    ts = datetime.datetime.utcnow().strftime("%Y-%m-%d %H:%M:%S.%f") + "0"
    db.fixture_write(
        "INSERT INTO AuditLogs (Action, CompanyId, Description, Details, EntityId, EntityType, IpAddress, Timestamp, UserAgent, UserDisplayName, UserEmail, UserId, SubjectUserId) "
        "VALUES (?, ?, ?, ?, ?, ?, '127.0.0.1', ?, 'qa', 'MolAdmin Oren', 'moladmin.oren@test', ?, NULL)",
        (action, desk, description, details, entity_id, entity, ts, run.uid(ACTOR)), label=run.label)


def sec_viewer(run):
    ids, w, evidence, problems = run.ids, run.w, run.evidence, run.problems
    page, owner = run.pages[ACTOR], run.pages[OWNER]
    L = run.label
    ev = evidence.setdefault("viewer", {})
    fl = {t: max_id(t) for t in ("Announcements", "ShiftTypes", "Chores", "DraftSessions", "Areas", "ShiftInstances", "ShiftAssignments")}
    run.cleanups.append(("viewer fixtures", lambda: _clean_viewer(run, fl)))

    # ---- the data the viewers show: real rows through the product, plus labelled fixture rows for what it cannot be made to write ----
    ui.goto(page, "/Owner/Blueprints")
    st = qa_shift_type(run, "VW")
    ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftTimes", {"shiftTypeId": st, "startTime": "08:00", "endTime": "16:00"})
    ui.api_post(page, "/Owner/Blueprints?handler=UpdateShiftColor", {"shiftTypeId": st, "color": "#336699"})
    ui.goto(page, "/Admin/Announcements")
    post_form(page, "/Admin/Announcements?handler=Create", [("Title", f"{L}-vw-ann"), ("AnnouncementContent", f"{L} body"), ("Scope", "0"), ("IsPinned", "false")])
    ui.goto(page, week_url(run))
    C = "/Calendar/Chores?handler="
    ui.goto(page, "/Calendar/Chores")
    sids = []
    for n_chores, label in ((3, "a"), (1, "b")):
        r = ui.api_post(page, C + "EnterChoreDraft", {"moleculeId": ids.mol, "weekStart": w.d(35), "weekEnd": w.d(41)}, allow_reload_prone=True)
        sid = (r["json"] or {}).get("draftSessionId")
        for i in range(n_chores):
            ui.api_post(page, C + "DraftChoreStage", {"draftSessionId": sid, "userId": ids.subject, "date": w.d(36 + i + (3 if label == "b" else 0)), "title": f"{L} vw chore {label}{i}", "choreTypeId": None}, allow_reload_prone=True)
        ui.api_post(page, C + "CommitChoreDraft", {"draftSessionId": sid}, allow_reload_prone=True)
    # the same chores again: a commit that applies nothing (capture ON): counts {}
    r = ui.api_post(page, C + "EnterChoreDraft", {"moleculeId": ids.mol, "weekStart": w.d(35), "weekEnd": w.d(41)}, allow_reload_prone=True)
    sid = (r["json"] or {}).get("draftSessionId")
    ui.api_post(page, C + "DraftChoreStage", {"draftSessionId": sid, "userId": ids.subject, "date": w.d(36), "title": f"{L} vw chore a0", "choreTypeId": None}, allow_reload_prone=True)
    ui.api_post(page, C + "CommitChoreDraft", {"draftSessionId": sid}, allow_reload_prone=True)
    zero = db.q("SELECT Id, Description, Details FROM AuditLogs WHERE Action = 'DraftCommitted' AND Id > ? ORDER BY Id DESC LIMIT 1", (run.floors["AuditLogs"],))
    ev["zeroCommit"] = [dict(x) for x in zero]
    run.cleanups.append(("chores / duties", lambda: _delete_chore_duty_rows(run)))

    # a real Area through the owner's page: the hand-written row spells the type "Area", the automatic row "area"
    project = db.scalar("SELECT Id FROM Projects ORDER BY Id LIMIT 1")
    ui.goto(owner, "/Admin/Organization/Areas")
    post_form(owner, "/Admin/Organization/Areas?handler=Create", [("AreaName", f"{L}-area"), ("AreaDisplayName", f"{L}-area"), ("SelectedProjectId", str(project))])
    area_id = db.scalar("SELECT Id FROM Areas WHERE Name = ?", (f"{L}-area",))
    ev["realArea"] = {"id": area_id, "rows": [compact(x) for x in rows_after(run.floors["AuditLogs"], "EntityType IN ('Area','area')")]}
    if area_id:
        run.cleanups.append(("area", lambda: purge(run, "Areas", "Id = ?", (area_id,))))

    insert_audit_fixture(run, "ShiftTypeColorChanged", "ShiftType", 1, f"{L} legacy plain-text row", "colour red to blue (written before the capture existed)")
    insert_audit_fixture(run, "ArchiveValidated", "DataArchive", None, f"{L} json that is not version 1", '{"IsValid":true,"Errors":[],"Warnings":["x"]}')
    insert_audit_fixture(run, "Auto:ShiftType:Modified", "ShiftType", 1, f"{L} truncated row",
                         '{"v":1,"op":"Modified","changed":["End","Start"],"before":{"End":"17:00:00","Start":"09:00:00"},"after":{"End":"16:00:00","Start":"08:00:00"},"truncated":true}')
    for ent, hand, auto in (("Company", "CompanyUpdated", "company"), ("Molecule", "ApprovalSettingsChanged", "molecule"), ("Area", "AreaRenamed", "area")):
        insert_audit_fixture(run, hand, ent, 1, f"{L} {ent} hand-written row spelled {ent}")
        insert_audit_fixture(run, f"Auto:{auto}:Modified", auto, 1, f"{L} {auto} automatic row spelled {auto}",
                             '{"v":1,"op":"Modified","changed":["Name"],"before":{"Name":"a"},"after":{"Name":"b"}}')
    off_row = db.scalar("SELECT Id FROM AuditLogs WHERE Action = 'DraftCommitted' AND Details IS NULL ORDER BY Id DESC LIMIT 1")
    ev["captureOffCommitRowId"] = off_row

    cases = (("admin", page, "/Admin/AuditLog"), ("owner", owner, "/Owner/Hub/AuditSearch"))
    pref = {persona: (run.uid(persona), preferred_language(run.uid(persona))) for persona in (ACTOR, OWNER)}
    for kind, pg, path in cases:
        for mode in ("light", "dark", "he"):
            culture = "he-IL" if mode == "he" else "en-US"
            theme = "dark" if mode == "dark" else "light"
            set_culture(pg.context, culture)
            pg.evaluate(f"() => localStorage.setItem('theme', '{theme}')")
            tag = f"{kind}-{mode}"
            res = ev.setdefault(tag, {})
            # Q1: the rows of this run (search on the label) - the table, the redacted label, the truncated note, the plain-text rows
            ui.goto(pg, f"{path}?SearchTerm={L}")
            pg.evaluate(OPEN_ALL_JS)
            pg.wait_for_timeout(250)
            st1 = pg.evaluate(VIEW_STATE_JS)
            res["q1"] = st1
            check(problems, st1["theme"] == theme, f"viewer {tag}: data-theme should be {theme}: {st1['theme']!r}")
            check(problems, st1["dir"] == ("rtl" if mode == "he" else "ltr"), f"viewer {tag}: dir should be {'rtl' if mode == 'he' else 'ltr'}: {st1['dir']!r}")
            check(problems, st1["changeTables"] >= 2, f"viewer {tag}: the Auto rows should show Field / Before / After tables: {st1['changeTables']} found")
            check(problems, st1["thTransform"] and all(t != "uppercase" for t in st1["thTransform"]), f"viewer {tag}: the nested table header must NOT be upper-cased: {st1['thTransform']!r} {st1['thText']!r}")
            check(problems, len(st1["thText"]) == 3 and all(t.strip() for t in st1["thText"]), f"viewer {tag}: the table has Field / Before / After headers: {st1['thText']!r}")
            check(problems, bool(st1["redactedLabels"]) and all("<changed>" not in t for t in st1["redactedLabels"]), f"viewer {tag}: a redacted value shows the label, never the raw marker: {st1['redactedLabels']!r}")
            check(problems, len(st1["truncated"]) >= 1 and all(t for t in st1["truncated"]), f"viewer {tag}: the truncated note shows for the truncated row: {st1['truncated']!r}")
            check(problems, st1["preCount"] >= 2, f"viewer {tag}: the plain-text and non-v1 rows show in a details-pre block: {st1['preCount']}")
            check(problems, not st1["preBg"] or st1["preBg"][0] == st1["surface"], f"viewer {tag}: .details-pre background should be --surface ({st1['surface']}): {st1['preBg']!r}")
            check(problems, "{" not in " ".join(st1["bulkEmpty"]), f"viewer {tag}: no raw JSON in a bulk line")
            for sel, what in (("pre.details-pre", "plain-text details"), ("table.audit-change-table td", "table cells"), ("table.audit-change-table tbody th", "field names"),
                              ("table.audit-change-table thead th", "table headers"), (".audit-change-truncated", "truncated note"), (".audit-change-empty", "dash / redacted label")):
                got = pg.evaluate(CONTRAST_JS, sel)
                bad = [g for g in got if g["ratio"] is not None and g["ratio"] < 4.5]
                res.setdefault("contrast", {})[what] = {"n": len(got), "min": round(min([g["ratio"] for g in got if g["ratio"] is not None] or [0]), 2)}
                check(problems, bool(got) or what in ("truncated note", ), f"viewer {tag}: nothing to measure for {what}")
                if sel == ".audit-change-empty":
                    # the dash / redacted label is the muted colour by design: AA for text (4.5) is still expected
                    pass
                check(problems, not bad, f"viewer {tag}: contrast of {what} below 4.5: {bad[:3]!r}")
            ui.shot(pg, f"p11b_viewer_{tag}_rows")
            # the opened details themselves (the page shot is the viewport only): the Field / Before / After table and the plain-text block
            for sel, nm in (("table.audit-change-table", "table"), ("pre.details-pre", "plaintext"), ("p.audit-change-truncated", "truncated")):
                loc = pg.locator(sel + ":visible").first
                if loc.count():
                    loc.scroll_into_view_if_needed()
                    loc.screenshot(path=os.path.join(common.evid_dir(), f"p11b_viewer_{tag}_{nm}.png"))
            # Q2: the bulk summary rows
            ui.goto(pg, f"{path}?Action=DraftCommitted")
            pg.evaluate(OPEN_ALL_JS)
            st2 = pg.evaluate(VIEW_STATE_JS)
            res["q2"] = st2
            check(problems, len(st2["bulkLists"]) >= 1, f"viewer {tag}: a bulk summary shows a counts list: {st2['bulkLists']!r}")
            check(problems, all("{" not in b and '"v"' not in b for b in st2["bulkLists"]), f"viewer {tag}: the counts list holds no raw JSON: {st2['bulkLists']!r}")
            check(problems, len(st2["bulkEmpty"]) >= 1, f"viewer {tag}: a commit that changed nothing shows the short 'no individual changes' line: {st2['bulkEmpty']!r}")
            check(problems, all("0 change" not in t for t in st2["bulkEmpty"] + st2["bulkLists"]), f"viewer {tag}: never '0 changes'")
            ui.shot(pg, f"p11b_viewer_{tag}_bulk")
            loc = pg.locator("ul.audit-bulk-counts:visible, p.audit-bulk-empty:visible")
            if loc.count():
                loc.first.scroll_into_view_if_needed()
                loc.first.screenshot(path=os.path.join(common.evid_dir(), f"p11b_viewer_{tag}_bulkline.png"))
            # the capture-off commit: Details are NULL, so the row has no details expander at all (the brief expected the short line here)
            if off_row:
                row_state = pg.evaluate("""(id) => { const b = document.querySelector('.audit-details-toggle[aria-controls="details' + id + '"]'); return {hasToggle: !!b}; }""", off_row)
                res["captureOffRow"] = {"id": off_row, **row_state}
            # the entity dropdown: one entry per type whatever the spelling
            opts = st1["optionTexts"]
            low = {}
            for val, text in opts:
                low.setdefault(val.lower(), []).append((val, text))
            for ent in ("company", "molecule", "area"):
                entries = low.get(ent, [])
                check(problems, len(entries) == 1, f"viewer {tag}: ONE '{ent}' entry in the entity dropdown (both spellings merge): {entries!r}")
            if mode == "he":
                comp = low.get("company", [(None, "")])[0][1]
                check(problems, comp == "דסק", f"viewer {tag}: the Company entry should read דסק in Hebrew: {comp!r}")
            else:
                ev.setdefault("entityLabelsEn", {})[tag] = {k: low.get(k) for k in ("company", "molecule", "area")}

    # ---- hide automatic: both pages, in light English (the pagination and the CSV do not depend on theme)
    for kind, pg, path in cases:
        set_culture(pg.context, "en-US")
        pg.evaluate("() => localStorage.setItem('theme', 'light')")
        tag = f"{kind}-hide"
        res = ev.setdefault(tag, {})
        ui.goto(pg, path)
        ids_all = pg.evaluate(TOGGLE_IDS_JS)
        check(problems, any(db.scalar("SELECT Action FROM AuditLogs WHERE Id = ?", (i,)).startswith("Auto:") for i in ids_all if i), f"viewer {tag}: without the filter the first page shows Auto rows (the premise)")
        pg.check("input[name=HideAutomatic]")
        with pg.expect_navigation():
            pg.evaluate("() => document.querySelector('input[name=HideAutomatic]').form.requestSubmit()")
        pg.wait_for_load_state("load")
        st = pg.evaluate(VIEW_STATE_JS)
        shown = [i for i in pg.evaluate(TOGGLE_IDS_JS) if i]
        autos_shown = [i for i in shown if db.scalar("SELECT Action FROM AuditLogs WHERE Id = ?", (i,)).startswith("Auto:")]
        check(problems, st["hideChecked"] and not autos_shown, f"viewer {tag}: with Hide automatic no Auto row shows (checked={st['hideChecked']}, Auto rows shown: {autos_shown[:5]!r})")
        links = pg.evaluate("() => Array.from(document.querySelectorAll('.pagination-buttons a')).map(a => a.getAttribute('href'))")
        res["paginationLinks"] = links[:4]
        check(problems, bool(links) and all("HideAutomatic=True" in (h or "") for h in links), f"viewer {tag}: every pagination link carries HideAutomatic=True: {links[:3]!r}")
        if links:
            nxt = [h for h in links if "PageNumber=2" in (h or "")]
            if nxt:
                with pg.expect_navigation():
                    pg.locator("a.btn-ghost[href*='PageNumber=2']").first.click()
                pg.wait_for_load_state("load")
                shown2 = [i for i in pg.evaluate(TOGGLE_IDS_JS) if i]
                st2 = pg.evaluate(VIEW_STATE_JS)
                autos2 = [i for i in shown2 if db.scalar("SELECT Action FROM AuditLogs WHERE Id = ?", (i,)).startswith("Auto:")]
                check(problems, st2["hideChecked"] and not autos2, f"viewer {tag}: page 2 keeps the filter (checked={st2['hideChecked']}, Auto rows: {autos2[:5]!r})")
                res["page2"] = {"url": pg.url, "rows": st2["rows"]}
            else:
                res["page2"] = "no page 2 (fewer rows than one page)"
        csv_link = pg.evaluate("() => (Array.from(document.querySelectorAll('a')).find(a => (a.getAttribute('href') || '').includes('handler=ExportCsv')) || {}).href || null")
        check(problems, bool(csv_link) and "HideAutomatic=True" in csv_link, f"viewer {tag}: the CSV link carries HideAutomatic=True: {csv_link!r}")
        if csv_link:
            got = pg.evaluate(CSV_JS, csv_link)
            rows = csv_rows(got["text"])
            acts = csv_col(rows, "Action")
            check(problems, got["status"] == 200 and acts and not [a for a in acts if a.startswith("Auto:")], f"viewer {tag}: the CSV with Hide automatic holds no Auto rows ({len(acts)} rows, HTTP {got['status']})")
            full = pg.evaluate(CSV_JS, csv_link.replace("HideAutomatic=True", "HideAutomatic=False"))
            fa = csv_col(csv_rows(full["text"]), "Action")
            check(problems, any(a.startswith("Auto:") for a in fa), f"viewer {tag}: the CSV without the filter holds Auto rows ({len(fa)} rows)")
            res["csv"] = {"hiddenRows": len(acts), "fullRows": len(fa), "header": rows[0] if rows else None}
        # one entity filter finds both spellings (CSV, either spelling typed)
        for ent_val in ("area", "Area", "company", "Company", "molecule", "Molecule"):
            got = pg.evaluate(CSV_JS, f"{path}?handler=ExportCsv&EntityType={ent_val}&SearchTerm={L}")
            types = set(csv_col(csv_rows(got["text"]), "Entity Type"))
            check(problems, {ent_val.lower(), ent_val.capitalize()} <= types, f"viewer {tag}: EntityType={ent_val} should find both spellings ({ent_val.lower()} and {ent_val.capitalize()}): {sorted(types)!r}")
        ui.shot(pg, f"p11b_viewer_{tag}")

    # ---- a narrow window: the nested table keeps compact padding
    for kind, pg, path in cases:
        tag = f"{kind}-narrow"
        pg.set_viewport_size({"width": 390, "height": 844})
        set_culture(pg.context, "en-US")
        pg.evaluate("() => localStorage.setItem('theme', 'light')")
        ui.goto(pg, f"{path}?SearchTerm={L}")
        pg.evaluate(OPEN_ALL_JS)
        st = pg.evaluate(VIEW_STATE_JS)
        ev[tag] = {"cellPad": st["cellPad"], "outerPad": st["outerPad"], "overflowX": st["overflowX"], "overflow_open": pg.evaluate(OVERFLOW_JS)}
        ui.goto(pg, f"{path}?SearchTerm=zzz-none-{L}")
        ev[tag]["overflow_empty_result"] = pg.evaluate(OVERFLOW_JS)
        ui.goto(pg, "/Admin/Announcements")
        ev[tag]["overflow_baseline_other_page"] = pg.evaluate(OVERFLOW_JS)
        ui.goto(pg, f"{path}?SearchTerm={L}")
        pg.evaluate(OPEN_ALL_JS)
        check(problems, bool(st["cellPad"]) and st["cellPad"][0] == "6px 10px", f"viewer {tag}: at <= 768 px the nested table cells keep the compact padding (6px 10px): {st['cellPad']!r} (outer cells {st['outerPad']!r})")
        ev[tag]["changeTableReach"] = pg.evaluate(REACH_JS)
        ui.shot(pg, f"p11b_viewer_{tag}")
        loc = pg.locator("table.audit-change-table:visible").first
        if loc.count():
            loc.scroll_into_view_if_needed()
            loc.screenshot(path=os.path.join(common.evid_dir(), f"p11b_viewer_{tag}_table.png"))
        pg.set_viewport_size({"width": 1280, "height": 900})

    # ---- the shift-history list (the endpoint behind the popover) shows no Auto row
    ui.goto(page, week_url(run))
    hist = page.evaluate("""async (u) => { const r = await fetch('/Api/Calendar/ShiftHistory?userId=' + u + '&limit=200', {credentials: 'same-origin'}); return {status: r.status, rows: await r.json()}; }""", ids.subject)
    ev["shiftHistory"] = {"http": hist["status"], "rows": len(hist["rows"]), "autoRows": [(x.get("action") or x.get("Action") or "") for x in hist["rows"] if (x.get("action") or x.get("Action") or "").startswith("Auto:")][:3],
                          "note": "no client script in this tree calls the endpoint (no popover found); the endpoint that feeds it was checked"}
    check(problems, hist["status"] == 200 and len(hist["rows"]) > 0, f"viewer shift-history: HTTP {hist['status']}, {len(hist['rows'])} rows (nothing to prove if empty)")
    check(problems, not ev["shiftHistory"]["autoRows"], f"viewer shift-history: no Auto row in the list: {ev['shiftHistory']['autoRows']!r}")
    both = db.scalar("SELECT COUNT(*) FROM AuditLogs WHERE Action LIKE 'Auto:ShiftAssignment:%' AND SubjectUserId = ?", (ids.subject,))
    ev["shiftHistory"]["autoShiftAssignmentRowsInDb"] = both

    # the pages' own state back
    for kind, pg, path in cases:
        pg.evaluate("() => localStorage.removeItem('theme')")
        set_culture(pg.context, "en-US")


def _clean_viewer(run, fl):
    db.fixture_write("DELETE FROM AuditLogs WHERE Description LIKE ?", (f"{run.label}%",), label=run.label)
    db.fixture_write("DELETE FROM Announcements WHERE Id > ?", (fl["Announcements"],), label=run.label)


SECTIONS = (("b3_shifts", sec_b3_shifts), ("b3_chores_oncall", sec_b3_chores_oncall), ("b3_clash", sec_b3_clash), ("b2_capture", sec_b2_capture),
            ("b2_switch", sec_b2_switch), ("b1_d27", sec_b1_d27), ("b3_vacation", sec_b3_vacation), ("viewer", sec_viewer))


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
                r.run_cleanups()
    finally:
        r.run_cleanups()
        leftovers = r.leftovers
        for persona, (uid, pref) in r.pref_before.items():
            try:
                if pref and preferred_language(uid) != pref:
                    got = restore_preferred_language(r.pages[persona], uid, pref)
                    if got != pref:
                        leftovers[f"PreferredLanguage of {persona}"] = f"stored {got!r}, wanted {pref!r}"
            except Exception as ex:  # noqa: BLE001 - recorded, never swallowed
                leftovers[f"PreferredLanguage of {persona}"] = f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"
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
