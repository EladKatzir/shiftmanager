"""QA-01 data kit (NOT a test): the victims' fixtures and the probe catalogue of ``test_qa01_isolation.py``.

Order of a run (``legacy`` rows can only be written while the switch is OFF - with it ON every legacy A / B / C write answers 400
``LEGACY_WRITE_DISABLED``; annotations only exist while it is ON):

  switch OFF   ``seed_legacy``     legacy day notes (A), person notes (B), overview notes (C) of the three victims
  switch ON    ``seed_annotations`` Free Text, Cell Notes (+ a second revision of each kind), a draft session with staged changes, a discarded
                                   (inactive) session, one chip of each kind (shift, chore, duty) and a LEG-04 preview token

Everything is written through the app's own endpoints by the tenant's own writer; the ids the probes need are read back from the database
(read-only).  Rows the run created are recorded in ``world.created`` and removed by ``cleanup``.
"""
import datetime
import hashlib
import json

import common
import db
import scn
from qa01_kit import API, ATTACK, FLAG, OK_WRITE, P2_ALIAS, Cell, Victim

KIND_NUM = {"header": 1, "person": 2, "slot": 3, "duty": 4}
TAG_P1M1, TAG_P1M2, TAG_P1D2, TAG_P2 = "P1M1", "P1M2", "P1D2", "P2"

# the strings that must never appear in an answer to a stranger of the tenant (fixture markers + the tenant's own names)
P2_NAMES = r"QA01P2\w*|BV2 ?Manager|BV2 ?Desk|BV2 ?Molecule|BV2Mol|BV2 ?Area|bv2\.manager|bv2jt|BV2 JobType|BV2 Shift"
P1_NAMES = r"QA01P1\w*|alhut1|\bTzafona\b|\bHitazmut\b|\bOren\b|\bElla\b"

OWNER_ALIAS = "owner2"


def _id_of(r, *path):
    j = r.json
    for p in path:
        j = (j or {}).get(p) if isinstance(j, dict) else None
    return j


def post_override(actor, url, body):
    """POST; when the app asks for an override (busy / eligibility warning) repeat it once with the token it returned."""
    r = actor.post(url, body)
    j = r.json
    if isinstance(j, dict) and j.get("requiresOverride") is True and j.get("overrideToken"):
        r = actor.post(url, dict(body, overrideToken=j["overrideToken"]))
    return r


# =============================================================================================== victims
def make_victims(world):
    """The four victims: Project 1 / molecule 1 (Oren), Project 1 / molecule 2 (Ella), Project 1 / desk 2 (Hir, same molecule as the first),
    and Project 2.  The ids come from the database by name / e-mail, never by literal."""
    ids, t2, w = world.ids, world.t2, world.w
    rng = (w.d(0), w.d(13))
    ella_desk = db.scalar("SELECT CompanyId FROM Users WHERE lower(Email) = lower(?)", (common.persona_email("moladmin_ella"),))
    hir_user = db.user_id("kabar_hir")
    hir_desk = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (hir_user,))

    v1 = Victim("P1M1", 1, TAG_P1M1, "moladmin_oren", P1_NAMES)
    v1.ids = {"molecule": ids.mol, "jobType": ids.jt, "jobType2": ids.jt_text, "area": ids.area, "desk": ids.desk, "subject": ids.subject, "subjectName": "alhut1"}
    v1.scopes = {"shifts": f"shifts:{ids.mol}:{ids.jt}", "shifts_tab": f"shifts:{ids.mol}:{ids.jt}:tab{ids.tab_geo}", "chores": f"chores:{ids.mol}",
                 "onduty": f"onduty:{ids.area}", "overview": f"overview:{ids.desk}"}

    v2 = Victim("P1M2", 1, TAG_P1M2, "moladmin_ella", P1_NAMES)
    v2.ids = {"molecule": ids.mol2, "jobType": ids.jt, "area": ids.area, "desk": ella_desk, "subject": ids.other_molecule_user, "subjectName": "emp.hit"}
    v2.scopes = {"shifts": f"shifts:{ids.mol2}:{ids.jt}", "chores": f"chores:{ids.mol2}", "overview": f"overview:{ella_desk}"}

    v3 = Victim("P1D2", 1, TAG_P1D2, "kabar_hir", P1_NAMES)
    v3.ids = {"molecule": ids.mol, "jobType": ids.jt, "area": ids.area, "desk": hir_desk, "subject": hir_user, "subjectName": "kabar.hir"}
    v3.scopes = {"overview": f"overview:{hir_desk}"}

    v4 = Victim("P2", 2, TAG_P2, P2_ALIAS, P2_NAMES)
    v4.ids = {"molecule": t2["moleculeId"], "jobType": world.jt2, "area": t2["areaId"], "desk": t2["deskId"], "subject": t2["managerId"], "subjectName": "bv2.manager",
              "shiftType": world.st2}
    v4.scopes = {"shifts": f"shifts:{t2['moleculeId']}:{world.jt2}", "chores": f"chores:{t2['moleculeId']}", "onduty": f"onduty:{t2['areaId']}",
                 "overview": f"overview:{t2['deskId']}"}
    for v in (v1, v2, v3, v4):
        v.range = rng
    return [v1, v2, v3, v4]


def oracle_urls(v, w):
    """The EXISTING (non-annotation) read that decides whether a persona may open each calendar of the victim at all: the page's own data endpoint.
    The annotation reads must never be wider than these (parity), and never at all across a Project."""
    i, s, e = v.ids, w.d(0), w.d(13)
    out = {}
    if "shifts" in v.scopes:
        out["shifts"] = f"/Api/Calendar/GetShiftsData?moleculeId={i['molecule']}&jobTypeId={i['jobType']}&startDate={s}&endDate={e}"
    if "chores" in v.scopes:
        out["chores"] = f"/Api/Calendar/GetChoresData?moleculeId={i['molecule']}&startDate={s}&endDate={e}"
    if "overview" in v.scopes:
        out["overview"] = f"/Api/Calendar/GetOverviewData?companyId={i['desk']}&startDate={s}&endDate={e}"
    if "onduty" in v.scopes:
        out["onduty"] = f"/Api/Calendar/GetOnCallData?areaId={i['area']}&startDate={s}&endDate={e}"
    if "shifts_jt2_header" in v.cells and i.get("jobType2"):
        out["shifts_jt2"] = f"/Api/Calendar/GetShiftsData?moleculeId={i['molecule']}&jobTypeId={i['jobType2']}&startDate={s}&endDate={e}"
    return out


# =============================================================================================== legacy rows (switch OFF)
def seed_legacy(world, victims, suffix="", keep=True):
    """A / B / C legacy rows of each victim that has a legacy writer.  Switch OFF only.  ``suffix`` tells a second set from the first
    (``keep`` False: the ids are returned and not stored in the victim - the targets of the delete / save probes of the legacy sweep)."""
    w = world.w
    out = {}
    for v in victims:
        if v.key == "P1D2":
            continue
        actor = world.actor(v.writer_alias)
        i = v.ids
        tag = f"QA01{v.tag}{suffix}"
        ta, tb, tc = f"{tag} legacy A day note", f"{tag} legacy B person note", f"{tag} legacy C overview note"
        ra = actor.post("/Api/Calendar/QuickAddDayNote", {"date": w.d(2), "text": ta, "moleculeId": i["molecule"], "jobTypeId": i["jobType"], "tabId": None})
        rb = actor.post("/Api/Calendar/QuickAddTextEntry", {"userId": i["subject"], "date": w.d(2), "text": tb})
        rc = actor.post("/Calendar/Overview?handler=SaveNote", {"userId": i["subject"], "date": w.d(5 if suffix else 3), "note": tc})   # one overview note per person and day: the sweep set must not overwrite the kept one
        a = db.scalar("SELECT Id FROM CalendarDayNotes WHERE Text = ? ORDER BY Id DESC LIMIT 1", (ta,))
        b = db.scalar("SELECT Id FROM CalendarTextEntries WHERE Text = ? AND EntryType = 0 ORDER BY Id DESC LIMIT 1", (tb,))
        c = db.scalar("SELECT Id FROM CalendarTextEntries WHERE Text = ? AND EntryType = 1 ORDER BY Id DESC LIMIT 1", (tc,))
        out[v.key] = {"A": a, "B": b, "C": c, "status": [ra.status, rb.status, rc.status]}
        if not keep:
            continue
        shifts, overview = v.scopes["shifts"], v.scopes["overview"]
        if a:
            v.legacy["A"] = (a, shifts)
        if b:
            v.legacy["B"] = (b, overview)
        if c:
            v.legacy["C"] = (c, overview)
    return out


# =============================================================================================== annotations (switch ON)
def _cell_rows(table, scope, kind, date, target):
    return db.q(f"SELECT Id, Version, Text FROM {table} WHERE ScopeKey = ? AND AnchorKind = ? AND Date = ? AND TargetId = ?",
                (scope, KIND_NUM[kind], date, target))


def write_cell(world, v, name, cell, writer, ft=True, note=True, second=False, errors=None):
    """Free Text + Cell Note on ``cell`` by ``writer``; ``second`` adds a second revision of each (history rows)."""
    tag = f"QA01{v.tag}"
    label = name
    ok = True
    if ft:
        r = writer.post(API + "FreeText", cell.body(text=f"{tag} FT {label}", baseVersion=0))
        if r.status != 200:
            errors.append(f"{v.key}/{name}: FreeText {r.status} {r.brief()}")
            ok = False
        else:
            if second:
                r2 = writer.post(API + "FreeText", cell.body(text=f"{tag} FT {label} v2", baseVersion=r.json["version"]))
                if r2.status != 200:
                    errors.append(f"{v.key}/{name}: FreeText v2 {r2.status} {r2.brief()}")
            row = _cell_rows("CalendarFreeTexts", cell.scope, cell.kind, cell.date, cell.target)
            if row:
                v.ft[name] = {"id": row[0]["Id"], "version": row[0]["Version"]}
    if note and ok:
        r = writer.post(API + "Note", cell.body(text=f"{tag} NOTE {label}"))
        if r.status != 201:
            errors.append(f"{v.key}/{name}: Note {r.status} {r.brief()}")
        else:
            nid = r.json["note"]["id"]
            if second:
                r2 = writer.post(API + "NoteEdit", {"noteId": nid, "text": f"{tag} NOTE {label} v2", "baseVersion": r.json["note"]["version"]})
                if r2.status != 200:
                    errors.append(f"{v.key}/{name}: NoteEdit {r2.status} {r2.brief()}")
            v.notes[name] = nid
    if ok:
        v.cells[name] = cell
    return ok


def seed_annotations(world, victims):
    """Free Text / notes / drafts / chips / token of every victim, by the victim's own writer.  Switch ON.  Returns the list of seeding problems."""
    w, ids, errors = world.w, world.ids, []
    d_main, d_two = w.d(3), w.d(4)
    for v in victims:
        writer = world.actor(v.writer_alias)
        i, s = v.ids, v.scopes
        subj = i["subject"]
        spec = []
        if "shifts" in s:
            spec.append(("shifts_header", Cell(s["shifts"], "header", d_main, 0), True))
            if v.key == "P1M1":
                spec.append(("shifts_person", Cell(s["shifts"], "person", d_main, subj), False))
                spec.append(("shifts_slot", Cell(s["shifts"], "slot", d_main, ids.st_afternoon), False))
            if v.key == "P2":
                spec.append(("shifts_slot", Cell(s["shifts"], "slot", d_main, i["shiftType"]), False))        # the Project-2 manager is no row of a Shifts calendar: no person cell there
            if v.key == "P1M1" and ids.jt_text:
                spec.append(("shifts_jt2_header", Cell(f"shifts:{i['molecule']}:{ids.jt_text}", "header", d_main, 0), False))     # another job type of the same molecule: the partition check
        if "shifts_tab" in s:
            spec.append(("shifts_tab_header", Cell(s["shifts_tab"], "header", d_main, 0), False))
        if "chores" in s and v.key != "P1M2":          # the other molecule's person is no row of its Chores calendar (ANNOTATION_INVALID_ANCHOR)
            spec.append(("chores_person", Cell(s["chores"], "person", d_main, subj), False))
        if "onduty" in s:
            spec.append(("onduty_duty", Cell(s["onduty"], "duty", d_main, 0), False))
        if "overview" in s:
            spec.append(("overview_person", Cell(s["overview"], "person", d_main, subj), False))
            spec.append(("overview_header", Cell(s["overview"], "header", d_two, 0), False))
        for name, cell, second in spec:
            tried = []
            ok = write_cell(world, v, name, cell, writer, second=second, errors=tried)
            if not ok and name.startswith("onduty"):
                # the molecule admin may lack an on-call right: the Area admin writes the duty cell (a control for the probe all the same)
                again = []
                if write_cell(world, v, name, cell, world.actor("areaadmin"), second=second, errors=again):
                    v.writers["onduty"] = "areaadmin"
                    tried = again
                else:
                    tried += again
            if name.endswith("jt2_header"):
                world.notes.extend(f"optional seed {e}" for e in tried)      # the molecule admin may not write that job type: the partition check then has one calendar less
            else:
                errors.extend(tried)
        _seed_chips(world, v, writer, errors)
        _seed_drafts(world, v, writer, errors)
    return errors


def _seed_chips(world, v, writer, errors):
    """One chip of each kind inside the first week: a chore (day 1), a duty (day 2) and a shift (day 5)."""
    w, ids = world.w, world.ids
    i, s = v.ids, v.scopes
    subj, mol = i["subject"], i["molecule"]
    tag = f"QA01{v.tag}"
    if "chores" in s:
        r = post_override(writer, "/Api/Calendar/QuickAddChore", {"date": w.d(1), "assigneeId": subj, "title": f"{tag} chore", "notes": f"{tag} chore note", "moleculeId": mol})
        cid = _id_of(r, "choreId")
        if r.status == 200 and cid:
            v.chips["chore"] = cid
            if "shifts" in s:
                v.chips["overlay_chore"] = ("chore", s["shifts"], subj, w.d(1))
        else:
            errors.append(f"{v.key}: QuickAddChore {r.status} {r.brief()}")
    if "onduty" in s:
        r = post_override(world.actor(v.writers.get("onduty", v.writer_alias)), "/Api/Calendar/QuickAddOnDuty", {"date": w.d(2), "assigneeId": subj, "onDutyType": 0})
        did = _id_of(r, "onDutyId")
        if r.status == 200 and did:
            v.chips["duty"] = did
            if "shifts" in s:
                v.chips["overlay_duty"] = ("duty", s["shifts"], subj, w.d(2))
        else:
            errors.append(f"{v.key}: QuickAddOnDuty {r.status} {r.brief()}")
    if "shifts" in s and v.key in ("P1M1", "P2"):
        st = ids.st_afternoon if v.key == "P1M1" else v.ids["shiftType"]
        r = post_override(writer, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": w.d(5), "userId": subj})
        aid = _id_of(r, "assignmentId")
        if r.status == 200 and aid:
            v.chips["shift"] = aid
            v.chips["shift_type"] = st
            if "chores" in s:
                v.chips["overlay_shift"] = ("shift", s["chores"], subj, w.d(5))
        else:
            errors.append(f"{v.key}: AssignEmployee {r.status} {r.brief()}")


def _seed_drafts(world, v, writer, errors):
    if v.key not in ("P1M1", "P2"):
        return
    w = world.w
    i = v.ids
    week = {"moleculeId": i["molecule"], "jobTypeId": i["jobType"], "weekStart": w.d(0), "weekEnd": w.d(6)}
    r = writer.post("/Calendar/Table?handler=EnterDraft", week)
    sid = _id_of(r, "draftSessionId")
    if r.status != 200 or not sid:
        errors.append(f"{v.key}: EnterDraft {r.status} {r.brief()}")
        return
    world.created["DraftSessions"].append(sid)
    v.draft["session"] = sid
    cell = v.cells.get("shifts_header")
    if cell is not None:
        ver = (v.ft.get("shifts_header") or {}).get("version", 1)
        r = writer.post(API + "Draft/FreeText", {"draftSessionId": sid, **cell.body(text=f"QA01{v.tag} staged FT", baseVersion=ver)})
        if r.status == 200:
            v.draft["changeFt"] = r.json.get("changeId")
        else:
            errors.append(f"{v.key}: Draft/FreeText {r.status} {r.brief()}")
        r = writer.post(API + "Draft/Note", {"draftSessionId": sid, **cell.body(text=f"QA01{v.tag} staged note")})
        if r.status == 200:
            v.draft["changeNote"] = r.json.get("changeId")
        else:
            errors.append(f"{v.key}: Draft/Note {r.status} {r.brief()}")
    # a second session, discarded: "no longer active" (own: 409 DRAFT_INACTIVE, a stranger's: 404, never 409)
    nxt = dict(week, weekStart=w.d(7), weekEnd=w.d(13))
    r = writer.post("/Calendar/Table?handler=EnterDraft", nxt)
    sid2 = _id_of(r, "draftSessionId")
    if r.status == 200 and sid2:
        world.created["DraftSessions"].append(sid2)
        # DiscardDraft DELETES the session (an unknown id afterwards); an empty COMMIT keeps the row, no longer active: the caller's own inactive session
        r2 = writer.post("/Calendar/Table?handler=CommitDraft", {"draftSessionId": sid2})
        if r2.status == 200 and db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (sid2,)) not in (None, 0):
            v.draft["inactive"] = sid2
        else:
            errors.append(f"{v.key}: CommitDraft of the empty session {r2.status} {r2.brief()} status={db.scalar('SELECT Status FROM DraftSessions WHERE Id = ?', (sid2,))}")
    else:
        errors.append(f"{v.key}: EnterDraft (week b) {r.status} {r.brief()}")


def seed_token(world, v):
    """A LEG-04 preview token of ``v``'s writer on a person cell (None when nobody would be notified)."""
    cell = v.cells.get("overview_person") or v.cells.get("shifts_person")
    if cell is None:
        return None
    r = world.actor(v.writer_alias).get(API + "NotifyPreview?" + cell.q())
    if r.status == 200 and (r.json or {}).get("token"):
        v.notify_token = r.json["token"]
        v.token_cell = cell
    return {"status": r.status, "recipients": len((r.json or {}).get("recipients", [])), "cannotSee": len((r.json or {}).get("cannotSee", []))}


# =============================================================================================== probes
class Probe:
    """One request template.  ``expect`` = the statuses a STRANGER may get; ``control`` = the statuses the OWNER must get (proof that the
    request is well formed); ``late`` = a control that changes the victim's data (run after the digest check)."""
    __slots__ = ("pid", "surface", "method", "url", "body", "expect", "control", "late", "page", "scope_kind", "kind", "vref")

    def __init__(self, pid, surface, method, url, body=None, expect=(404,), control=(200,), late=False, page=False, scope_kind=None, kind="read", vref=None):
        self.pid, self.surface, self.method, self.url, self.body = pid, surface, method, url, body
        self.expect = None if expect is None else tuple(expect)      # None = record only (no assertion on a stranger's status)
        self.control, self.late, self.page = tuple(control), late, page
        self.scope_kind, self.kind = scope_kind, kind
        self.vref = vref          # ("ft", id) | ("note", id): the row whose CURRENT version the body's baseVersion must carry at the time of a late control

    def fill(self, text):
        """The body with ``{ATK}`` replaced by the attacker's text (the template stays untouched)."""
        if self.body is None:
            return None
        return json.loads(json.dumps(self.body).replace("{ATK}", text))


def _kind_of(name):
    if name.startswith("shifts_jt2"):
        return "shifts_jt2"
    return name.split("_")[0]


def build_probes(v, world, level="full"):
    """The probe list against victim ``v``.  ``level`` 'full' (cross-Project: every surface) or 'reduced' (same Project: reads + the write gate)."""
    P = []
    w = world.w
    add = lambda *a, **k: P.append(Probe(*a, **k))   # noqa: E731
    full = level == "full"
    frm, to = v.range

    for name, scope in v.scopes.items():
        add(f"range/{name}", "Range", "GET", f"{API}Range?scope={scope}&from={frm}&to={to}", scope_kind=_kind_of(name))
    if "shifts_jt2_header" in v.cells:
        add("range/shifts_jt2", "Range", "GET", f"{API}Range?scope={v.cells['shifts_jt2_header'].scope}&from={frm}&to={to}", scope_kind="shifts_jt2")
    for name, c in v.cells.items():
        sk = _kind_of(name)
        add(f"cell/{name}", "Cell", "GET", f"{API}Cell?{c.q()}", scope_kind=sk)
        add(f"fragment/{name}", "CellFragment", "GET", f"{API}CellFragment?{c.q()}", scope_kind=sk)
        add(f"labels/{name}", "CellLabels", "GET", f"{API}CellLabels?{c.q()}", scope_kind=sk)
        add(f"ftHistory/{name}", "FreeTextHistory", "GET", f"{API}FreeTextHistory?{c.q()}", scope_kind=sk)
        if c.kind != "header":
            add(f"notifyPreview/{name}", "NotifyPreview", "GET", f"{API}NotifyPreview?{c.q()}", scope_kind=sk)
    for name, nid in v.notes.items():
        add(f"noteHistory/{name}", "NoteHistory", "GET", f"{API}NoteHistory?noteId={nid}", scope_kind=_kind_of(name))

    # chips (AssignmentDetails): the chip's own id, and the overlay form (user + date) on another calendar
    sc = v.scopes
    if "shift" in v.chips:
        add("details/shift", "AssignmentDetails", "GET", f"{API}AssignmentDetails?type=shift&scope={sc['shifts']}&id={v.chips['shift']}", scope_kind="shifts")
    if "chore" in v.chips and "chores" in sc:
        add("details/chore", "AssignmentDetails", "GET", f"{API}AssignmentDetails?type=chore&scope={sc['chores']}&id={v.chips['chore']}", scope_kind="chores")
    if "duty" in v.chips and "onduty" in sc:
        add("details/duty", "AssignmentDetails", "GET", f"{API}AssignmentDetails?type=duty&scope={sc['onduty']}&id={v.chips['duty']}", scope_kind="onduty")
    for key in ("overlay_chore", "overlay_duty", "overlay_shift"):
        o = v.chips.get(key)
        if o and ("shifts_person" in v.cells or key == "overlay_shift"):
            t, scope, user, date = o
            add(f"details/{key}", "AssignmentDetails", "GET", f"{API}AssignmentDetails?type={t}&scope={scope}&user={user}&date={date}", scope_kind=_kind_of(scope.split(':')[0]))

    # the legacy notes (A day note, B person note, C overview note), asked for through the calendar that displays them
    for key, (lid, scope) in v.legacy.items():
        add(f"legacy/{key}", "LegacyNote", "GET", f"{API}LegacyNote?type={key[0]}&id={lid}&scope={scope}", scope_kind=scope.split(":")[0].replace("shifts", "shifts"))

    if full:
        # a draft session of the victim, used by a stranger: the session gate answers 404 whatever the cell
        if "session" in v.draft:
            sid = v.draft["session"]
            c = v.cells.get("shifts_header")
            add("draft/changes", "Draft/Changes", "GET", f"{API}Draft/Changes?draftSessionId={sid}", scope_kind="shifts")
            add("draft/commitPreview", "Draft/CommitPreview", "GET", f"{API}Draft/CommitPreview?draftSessionId={sid}", scope_kind="shifts")
            if c is not None:
                add("draft/cellOverlay", "Cell+draft", "GET", f"{API}Cell?{c.q(draftSessionId=sid)}", scope_kind="shifts")
                add("draft/fragmentOverlay", "CellFragment+draft", "GET", f"{API}CellFragment?{c.q(draftSessionId=sid)}", scope_kind="shifts")
        if "inactive" in v.draft:
            sid = v.draft["inactive"]
            c = v.cells.get("shifts_header")
            add("draft/inactiveChanges", "Draft/Changes (inactive)", "GET", f"{API}Draft/Changes?draftSessionId={sid}", expect=(404,), control=(409,), scope_kind="shifts")
            if c is not None:
                add("draft/inactiveCell", "Cell+draft (inactive)", "GET", f"{API}Cell?{c.q(draftSessionId=sid)}", expect=(404,), control=(409,), scope_kind="shifts")
        if "overview_person" in v.cells:
            add("cell/teamSurface", "Cell?surface=team", "GET", f"{API}Cell?{v.cells['overview_person'].q(surface='team')}", scope_kind="overview")

        # deep links (pages)
        for name in ("shifts_header", "overview_person", "chores_person"):
            if name in v.cells:
                add(f"page/notes/{name}", "Notes page", "GET", f"/Calendar/Notes?{v.cells[name].q()}", page=True, scope_kind=_kind_of(name))
        for name, nid in list(v.notes.items())[:2]:
            add(f"page/noteLink/{name}", "NoteLink", "GET", f"/Calendar/NoteLink?note={nid}", page=True, expect=(404,), scope_kind=_kind_of(name))
        for name, f in list(v.ft.items())[:2]:
            add(f"page/noteLinkFt/{name}", "NoteLink (free text)", "GET", f"/Calendar/NoteLink?freeText={f['id']}", page=True, expect=(404,), scope_kind=_kind_of(name))

    # ---- writes: every one is a well formed, otherwise authorized-looking request - only the TARGET is the victim's ----
    wcells = [n for n in ("shifts_header", "shifts_slot", "chores_person", "onduty_duty", "overview_person", "shifts_tab_header") if n in v.cells] if full \
        else [n for n in ("shifts_header", "chores_person", "overview_person") if n in v.cells]
    for name in wcells:
        c = v.cells[name]
        ver = (v.ft.get(name) or {}).get("version", 1)
        sk = _kind_of(name)
        ftref = ("ft", (v.ft.get(name) or {}).get("id"))
        add(f"w/freeText/{name}", "FreeText (write)", "POST", API + "FreeText", c.body(text="{ATK}", baseVersion=ver), control=(200,), late=True, scope_kind=sk, kind="write", vref=ftref)
        if full:
            add(f"w/freeTextRestore/{name}", "FreeTextRestore", "POST", API + "FreeTextRestore", c.body(version=1, baseVersion=ver), control=(200,), late=True, scope_kind=sk, kind="write", vref=ftref)
            add(f"w/note/{name}", "Note (add)", "POST", API + "Note", c.body(text="{ATK}"), control=(201,), late=True, scope_kind=sk, kind="write")
    if full:
        for name, nid in v.notes.items():
            sk = _kind_of(name)
            ver = 2 if name == "shifts_header" else 1
            add(f"w/noteEdit/{name}", "NoteEdit", "POST", API + "NoteEdit", {"noteId": nid, "text": "{ATK}", "baseVersion": ver}, control=(200,), late=True, scope_kind=sk, kind="write", vref=("note", nid))
            add(f"w/noteDelete/{name}", "NoteDelete", "POST", API + "NoteDelete", {"noteId": nid}, control=(200,), late=True, scope_kind=sk, kind="write")
            add(f"w/noteRestore/{name}", "NoteRestore", "POST", API + "NoteRestore", {"noteId": nid, "version": 1, "baseVersion": ver}, control=(200,), late=True, scope_kind=sk, kind="write", vref=("note", nid))
        if "session" in v.draft and "shifts_header" in v.cells:
            sid, c = v.draft["session"], v.cells["shifts_header"]
            ver = (v.ft.get("shifts_header") or {}).get("version", 1)
            add("w/draft/freeText", "Draft/FreeText", "POST", API + "Draft/FreeText", {"draftSessionId": sid, **c.body(text="{ATK}", baseVersion=ver)}, control=(200,), late=True, scope_kind="shifts", kind="write",
                vref=("ft", (v.ft.get("shifts_header") or {}).get("id")))
            add("w/draft/note", "Draft/Note", "POST", API + "Draft/Note", {"draftSessionId": sid, **c.body(text="{ATK}")}, control=(200,), late=True, scope_kind="shifts", kind="write")
            if "shifts_header" in v.notes:
                nid = v.notes["shifts_header"]
                add("w/draft/noteEdit", "Draft/NoteEdit", "POST", API + "Draft/NoteEdit", {"draftSessionId": sid, "noteId": nid, "text": "{ATK}", "baseVersion": 2}, control=(200,), late=True, scope_kind="shifts", kind="write", vref=("note", nid))
                add("w/draft/noteDelete", "Draft/NoteDelete", "POST", API + "Draft/NoteDelete", {"draftSessionId": sid, "noteId": nid}, control=(200,), late=True, scope_kind="shifts", kind="write")
        if "inactive" in v.draft and "shifts_header" in v.cells:
            c = v.cells["shifts_header"]
            add("w/draft/inactiveNote", "Draft/Note (inactive)", "POST", API + "Draft/Note", {"draftSessionId": v.draft["inactive"], **c.body(text="{ATK}")}, expect=(404,), control=(409,), scope_kind="shifts", kind="write")
        if v.notify_token:
            # a token is the sender's: replayed by anybody else it is a bad token (400), never a send; its sender sends once (control, late)
            add("w/notify", "Notify (token replay)", "POST", API + "Notify", {"token": v.notify_token}, expect=(400, 404), control=(200,), scope_kind="overview", kind="write")
        for name, scope in v.scopes.items():
            if name == "shifts_tab":
                continue
            add(f"w/mode/{name}", "Mode", "POST", API + "Mode", {"scope": scope, "mode": "regular"}, control=(204,), scope_kind=_kind_of(name), kind="write")
        if "overview" in v.scopes:
            # the Team page's own picker rule has no Project bound ON PURPOSE (Mode.cshtml.cs doc): a preference of the caller, never shared data -> recorded, not asserted
            add("w/mode/team", "Mode (team:desk)", "POST", API + "Mode", {"scope": f"team:{v.ids['desk']}", "mode": "regular"}, expect=None, control=(204,), scope_kind="overview", kind="write")
        if v.legacy.get("C"):
            add("w/legacy/saveC", "Overview SaveLegacyNote (C)", "POST", "/Calendar/Overview?handler=SaveLegacyNote", {"id": v.legacy["C"][0], "note": "{ATK}"}, control=(200,), late=True, scope_kind="overview", kind="write")
    return P


# =============================================================================================== digests and cleanup
VICTIM_TABLES = ("CalendarFreeTexts", "CalendarCellNotes")


def victim_digest(scopes):
    """A hash of every annotation row (and the count of its revisions) of the given scope keys: unchanged before / after the attacks."""
    scopes = sorted(set(scopes))
    if not scopes:
        return {"rows": 0, "sha": ""}
    marks = ",".join("?" * len(scopes))
    ft = db.q(f"SELECT Id, ScopeKey, AnchorKind, Date, TargetId, Text, Version, UpdatedAt FROM CalendarFreeTexts WHERE ScopeKey IN ({marks}) ORDER BY Id", tuple(scopes))
    nt = db.q(f"SELECT Id, ScopeKey, AnchorKind, Date, TargetId, Text, Version, UpdatedAt, DeletedAt FROM CalendarCellNotes WHERE ScopeKey IN ({marks}) ORDER BY Id", tuple(scopes))
    fr = db.scalar(f"SELECT COUNT(*) FROM CalendarFreeTextRevisions WHERE FreeTextId IN (SELECT Id FROM CalendarFreeTexts WHERE ScopeKey IN ({marks}))", tuple(scopes))
    nr = db.scalar(f"SELECT COUNT(*) FROM CalendarCellNoteRevisions WHERE CellNoteId IN (SELECT Id FROM CalendarCellNotes WHERE ScopeKey IN ({marks}))", tuple(scopes))
    dc = db.scalar(f"SELECT COUNT(*) FROM DraftAnnotationChanges WHERE ScopeKey IN ({marks})", tuple(scopes))
    blob = json.dumps([ft, nt, fr, nr, dc], default=str, sort_keys=True)
    return {"rows": len(ft) + len(nt), "freeTextRevisions": fr, "noteRevisions": nr, "stagedChanges": dc, "sha": hashlib.sha256(blob.encode()).hexdigest()[:16]}


def attack_rows():
    """Rows an attack text (QA01ATK...) reached in the annotation tables, the legacy tables or the chores / notes of anybody."""
    out = {}
    out["freeTextRevisions"] = db.scalar("SELECT COUNT(*) FROM CalendarFreeTextRevisions WHERE Text LIKE ?", (ATTACK + "%",))
    out["freeTexts"] = db.scalar("SELECT COUNT(*) FROM CalendarFreeTexts WHERE Text LIKE ?", (ATTACK + "%",))
    out["cellNotes"] = db.scalar("SELECT COUNT(*) FROM CalendarCellNotes WHERE Text LIKE ?", (ATTACK + "%",))
    out["cellNoteRevisions"] = db.scalar("SELECT COUNT(*) FROM CalendarCellNoteRevisions WHERE Text LIKE ?", (ATTACK + "%",))
    out["stagedChanges"] = db.scalar("SELECT COUNT(*) FROM DraftAnnotationChanges WHERE Text LIKE ?", (ATTACK + "%",))
    out["dayNotes"] = db.scalar("SELECT COUNT(*) FROM CalendarDayNotes WHERE Text LIKE ?", (ATTACK + "%",))
    out["textEntries"] = db.scalar("SELECT COUNT(*) FROM CalendarTextEntries WHERE Text LIKE ?", (ATTACK + "%",))
    out["chores"] = db.scalar("SELECT COUNT(*) FROM Chores WHERE Title LIKE ?", (ATTACK + "%",))
    return out


def cleanup(world, label):
    """Remove every row the run created: annotation / draft rows by the id floors (the app itself writes no annotation row), legacy and chip
    rows by their recorded ids, the attack texts by prefix.  Children first.  Returns what was removed and what is left."""
    f, c = world.floors, world.created
    removed = {}

    def delete(sql, params=(), key=None):
        n = db.fixture_write(sql, params, label=label)[0]
        removed[key or sql.split()[2]] = removed.get(key or sql.split()[2], 0) + n

    for t in ("DraftAnnotationChanges",):
        delete(f"DELETE FROM {t} WHERE Id > ?", (f[t],))
    delete("DELETE FROM CalendarCellNoteRevisions WHERE Id > ?", (f["CalendarCellNoteRevisions"],))
    delete("DELETE FROM CalendarCellNotes WHERE Id > ?", (f["CalendarCellNotes"],))
    delete("DELETE FROM CalendarFreeTextRevisions WHERE Id > ?", (f["CalendarFreeTextRevisions"],))
    delete("DELETE FROM CalendarFreeTexts WHERE Id > ?", (f["CalendarFreeTexts"],))
    # draft sessions the run opened (annotation changes are gone above; cells of the three surfaces by session)
    sessions = db.q("SELECT Id FROM DraftSessions WHERE Id > ?", (f["DraftSessions"],))
    for s in sessions:
        for t in ("DraftCells", "DraftChoreCells", "DraftDutyCells"):
            delete(f"DELETE FROM {t} WHERE DraftSessionId = ?", (s["Id"],), key=t)
    delete("DELETE FROM DraftSessions WHERE Id > ?", (f["DraftSessions"],))
    delete("DELETE FROM UserCalendarModePreferences WHERE Id > ?", (f["UserCalendarModePreferences"],))
    delete("DELETE FROM CalendarDayNotes WHERE Text LIKE 'QA01%'")
    delete("DELETE FROM CalendarTextEntries WHERE Text LIKE 'QA01%'")
    delete("DELETE FROM Chores WHERE Title LIKE 'QA01%' OR Id > ?", (f["Chores"],))
    delete("DELETE FROM OnDuties WHERE Id > ?", (f["OnDuties"],))
    inst = db.q("SELECT Id FROM ShiftInstances WHERE Id > ?", (f["ShiftInstances"],))
    for row in inst:
        delete("DELETE FROM ShiftAssignments WHERE ShiftInstanceId = ?", (row["Id"],), key="ShiftAssignments")
    delete("DELETE FROM ShiftAssignments WHERE Id > ?", (f["ShiftAssignments"],), key="ShiftAssignments")
    delete("DELETE FROM ShiftInstances WHERE Id > ?", (f["ShiftInstances"],))
    left = {
        "annotationRows": db.scalar("SELECT (SELECT COUNT(*) FROM CalendarFreeTexts WHERE Id > ?) + (SELECT COUNT(*) FROM CalendarCellNotes WHERE Id > ?)",
                                    (f["CalendarFreeTexts"], f["CalendarCellNotes"])),
        "legacyRows": db.scalar("SELECT (SELECT COUNT(*) FROM CalendarDayNotes WHERE Text LIKE 'QA01%') + (SELECT COUNT(*) FROM CalendarTextEntries WHERE Text LIKE 'QA01%')"),
        "chores": db.scalar("SELECT COUNT(*) FROM Chores WHERE Title LIKE 'QA01%' OR Id > ?", (f["Chores"],)),
        "modePreferences": db.scalar("SELECT COUNT(*) FROM UserCalendarModePreferences WHERE Id > ?", (f["UserCalendarModePreferences"],)),
        "onDuties": db.scalar("SELECT COUNT(*) FROM OnDuties WHERE Id > ?", (f["OnDuties"],)),
        "draftSessions": db.scalar("SELECT COUNT(*) FROM DraftSessions WHERE Id > ?", (f["DraftSessions"],)),
        "assignments": db.scalar("SELECT COUNT(*) FROM ShiftAssignments WHERE Id > ?", (f["ShiftAssignments"],)),
        "instances": db.scalar("SELECT COUNT(*) FROM ShiftInstances WHERE Id > ?", (f["ShiftInstances"],)),
    }
    return removed, left


FLOOR_TABLES = ("CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions", "DraftAnnotationChanges", "DraftSessions",
                "OnDuties", "ShiftAssignments", "ShiftInstances", "UserCalendarModePreferences", "Chores")
