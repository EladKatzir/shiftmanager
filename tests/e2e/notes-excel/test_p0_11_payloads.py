"""P0-11 (RD-02 items 8 and 9, AC-09): no legacy note text in realtime events and none in the Overview note audit row.

Always-on fix, so this test has no switch: it must be GREEN on the build with P0-11 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each, a fresh DB copy before the first run of each build).  It runs on the ISOLATED
instance and its database only.

The two events (verified in source before this test was written):

 * C - the Overview note.  ``POST /Calendar/Overview?handler=SaveNote`` (``Pages/Calendar/Overview.cshtml.cs``) broadcasts
   ``CalendarNoteChangedEvent`` as the SignalR target ``NoteChanged`` to the group ``overview-{companyId}``
   (``CalendarGroups.Overview``).  The only page that joins that group is Overview (``calendar-realtime.js``,
   ``buildGroupName('overview')``).  The save also writes the audit row ``OverviewNoteCreated`` / ``OverviewNoteUpdated``.
 * B - the Quick Entry text entry.  ``POST /Api/Calendar/QuickAddTextEntry`` broadcasts ``CalendarTextEntryChangedEvent`` as
   ``TextEntryChanged`` to ``CalendarGroups.Shifts(moleculeId, null)`` = ``shifts-{moleculeId}-0``.  The group is joined only by a
   Shifts page whose ``JobTypeId`` is null, and ``Shifts.cshtml.cs`` forces that for TECH molecules only (a workforce molecule's
   Shifts page always carries a job type, so nobody joins ``shifts-{workforceMolecule}-0``).  So B is exercised on the seeded Tech
   molecule (Shikma, id 6): ``emp.tech.pie@test`` writes an entry on its own row and ``emp.tech.tao@test`` (another desk of the
   same molecule) watches the molecule's Shifts page in the by-user view.  Both are seeded personas.

Which page listens, which page acts (the reload rule):
 * C listener = a real Overview page of a second persona (``kabar.tzafona@test``, same desk as the actor).  Overview calls
   ``location.reload()`` on ``NoteChanged``; that is the live behaviour being checked ("as before"), so the listener is NOT parked
   on a reload-free page.  The capture survives the reload because it hangs on the Playwright ``Page`` (``page.on('websocket')``,
   ``framereceived``), which outlives the documents it loads; every frame is copied into Python lists when it arrives, and the
   test waits for the event frame itself (``WebSocket.expect_event``) before the reload.  Each reload opens a new socket, which is
   logged as another socket of the same page.
 * C actor = ``moladmin.oren@test`` on the Shifts page (reload-free, ``ui.goto_actor_page``); the API calls run from there.
 * B listener = the Shifts page of the Tech molecule (reload-free by design: ``TextEntryChanged`` has no page handler, so
   ``calendar-realtime.js`` runs ``triggerShadowRefresh()``, an in-place grid swap).  B actor = the Shifts page of the same molecule.

What "as before" means (asserted identically on the base build and on the build with P0-11):
 * C: every note save / update / delete by another user makes the Overview peer reload its document exactly once, and the
   reloaded Overview cell shows the note as read from the server (created / updated: exactly the saved text; deleted: no note).
 * B: a Quick Entry create by another user makes the Tech Shifts peer refresh its grid in place - the document is not replaced
   and nothing navigates - and the peer's cell for that row shows the new entry as a text chip with exactly the entry's text;
   the delete removes the chip again.

What it proves:
 (a) Non-vacuous: the NoteChanged (created, updated, deleted) and TextEntryChanged (created, deleted) frames WERE received by the
     peer, for this run's user / date / change type, after the peer had joined the expected group.
 (b) No calendar-hub frame (a frame of a ``/hubs/calendar`` websocket; any other websocket is only recorded as ``otherSockets``,
     not scanned) received by any page of the run contains a marker text, neither in the raw frame text (also as a JSON
     ``\\uXXXX`` escape) nor in any decoded JSON string; and the ``note`` / ``text`` property of every NoteChanged /
     TextEntryChanged payload is null.
 (c) The audit row written by each C save (read from the isolated DB) is exactly
     ``<created|updated> overview note <id> for user <uid> on <date> (<n> characters)`` with n the length of the saved text,
     and no audit column holds any marker text.
 (d) Live behaviour unchanged, as defined above.

Not asserted (out of scope, ticket DEF-AUDTXT-AB): the audit rows of the B create / delete still hold the entry text; the run
records how many do (``bAuditRowsStillHoldText``) as evidence only.

Opt-in (``DEFAULT = False``): it writes QA fixtures (a note, a text entry and the audit rows those saves produce) into the
isolated DB and removes them again; the run fails when anything is left.
"""
import json
import time
from urllib.parse import urlsplit

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import legacy_switch
import scn
import ui

TAGS = ("p0-11", "security", "realtime", "audit")
DEFAULT = False

C_ACTOR = common.DEFAULT_PERSONA                  # moladmin.oren@test - writes the Overview note
C_PEER = "kabar_tzafona"                          # kabar.tzafona@test - same desk, watches Overview
B_ACTOR = "emp.tech.pie@test"                     # Tech molecule, writes a Quick Entry text on its own row
B_PEER = "emp.tech.tao@test"                      # Tech molecule, other desk, watches the molecule's Shifts page
TECH_MOLECULE_TYPE = 1                            # Models/Support/MoleculeType.cs: Tech = 1

EVENT_WAIT = 15000                                # ms a frame may take to arrive after the API call answered
RS = "\x1e"                                       # SignalR JSON protocol record separator
AUDIT_ACTIONS = ("OverviewNoteCreated", "OverviewNoteUpdated", "OverviewNoteDeleted", "TextEntryCreated", "TextEntryDeleted")


# ----------------------------------------------------------------------------------------------------------------------
# problem recording (same contract as test_p0_04)
# ----------------------------------------------------------------------------------------------------------------------
class Section:
    """Run a block of checks; a failed wait or assertion inside it is RECORDED as a problem and the run continues, so a RED run
    lists everything.  A harness safety refusal (``common.ConfigError``) and unexpected exception types still abort the run."""

    def __init__(self, problems, name):
        self.problems, self.name = problems, name

    def __enter__(self):
        return self

    def __exit__(self, et, ev, tb):
        if et is None:
            return False
        if issubclass(et, common.ConfigError):
            return False
        if issubclass(et, (PlaywrightTimeout, PlaywrightError, AssertionError, RuntimeError)):
            first = " | ".join(l.strip() for l in str(ev).splitlines()[:30] if l.strip())[:2400]
            self.problems.append(f"{self.name}: section stopped by {et.__name__}: {first}")
            return True
        return False


def check(problems, cond, message):
    if not cond:
        problems.append(message)
    return bool(cond)


# ----------------------------------------------------------------------------------------------------------------------
# SignalR frame capture
# ----------------------------------------------------------------------------------------------------------------------
def frame_text(payload):
    return payload if isinstance(payload, str) else bytes(payload).decode("utf-8", "replace")


def records(text):
    """One WebSocket frame -> the SignalR JSON records in it (a frame may carry several, separated by 0x1e)."""
    out = []
    for part in text.split(RS):
        part = part.strip()
        if not part:
            continue
        try:
            out.append(json.loads(part))
        except ValueError:
            out.append({"_unparsed": part[:200]})
    return out


def event_args(rec, target):
    """The first argument of an invocation of ``target``, else None."""
    if isinstance(rec, dict) and rec.get("type") == 1 and rec.get("target") == target:
        args = rec.get("arguments") or []
        if args and isinstance(args[0], dict):
            return args[0]
    return None


def event_match(payload, target, change_type, user_id, date):
    """Does this frame carry ``target`` for this run's user / date / change type?  (Used as a Playwright predicate: must not raise.)"""
    for rec in records(frame_text(payload)):
        a = event_args(rec, target)
        if a is not None and a.get("changeType") == change_type and a.get("userId") == user_id and a.get("date") == date:
            return True
    return False


class Sock:
    def __init__(self, ws):
        self.ws = ws
        self.path = urlsplit(ws.url).path
        self.rx = []        # text of every received frame, in order
        self.tx = []        # text of every sent frame
        self.closed = False
        ws.on("framereceived", lambda p: self.rx.append(frame_text(p)))
        ws.on("framesent", lambda p: self.tx.append(frame_text(p)))
        ws.on("close", lambda *_: setattr(self, "closed", True))


class WsLog:
    """Every calendar-hub WebSocket a page opens (``page.on('websocket')``) and the frames it sends and receives.

    The hook hangs on the Page, so it survives ``location.reload()`` / navigation: each new document's socket is another entry."""

    def __init__(self, page, label):
        self.label = label
        self.socks = []
        self.other_sockets = []          # websockets that are not the calendar hub (recorded, not scanned)
        page.on("websocket", self._on)

    def _on(self, ws):
        if urlsplit(ws.url).path != "/hubs/calendar":
            self.other_sockets.append(urlsplit(ws.url).path)
            return
        self.socks.append(Sock(ws))

    def current(self):
        if not self.socks:
            raise AssertionError(f"{self.label}: the page has not opened a calendar-hub socket")
        return self.socks[-1]

    @staticmethod
    def join_state(sock, group):
        """``'joined'`` when the hub answered JoinCalendarGroup(group) without an error, ``'error'`` when it answered with one,
        else ``None`` (not sent, or no answer yet).  A hub that DENIES a group answers without error and joins nobody - the
        proof that a peer is in a group is therefore the event arriving (a), not this state alone."""
        invocation = None
        for text in sock.tx:
            for rec in records(text):
                if rec.get("type") == 1 and rec.get("target") == "JoinCalendarGroup" and rec.get("arguments") == [group]:
                    invocation = rec.get("invocationId")
        if invocation is None:
            return None
        for text in sock.rx:
            for rec in records(text):
                if rec.get("type") == 3 and rec.get("invocationId") == invocation:
                    return "error" if rec.get("error") else "joined"
        return None

    def wait_joined(self, group, timeout=EVENT_WAIT):
        """Condition wait: the CURRENT socket has asked to join ``group`` and the hub has answered.  Bounded; no sleeping."""
        sock = self.current()
        end = time.monotonic() + timeout / 1000.0
        while True:
            state = self.join_state(sock, group)
            if state == "joined":
                return
            if state == "error":
                raise AssertionError(f"{self.label}: the hub answered JoinCalendarGroup({group!r}) with an error")
            left = (end - time.monotonic()) * 1000.0
            if left <= 0 or sock.closed:
                raise AssertionError(f"{self.label}: no completion for JoinCalendarGroup({group!r}) within {timeout} ms (socket closed={sock.closed}; sent={[t[:120] for t in sock.tx]})")
            try:
                with sock.ws.expect_event("framereceived", predicate=lambda p: self.join_state(sock, group) is not None, timeout=left):
                    pass
            except PlaywrightTimeout:
                continue            # the loop re-evaluates the state and the deadline

    def groups_joined(self):
        found = set()
        for sock in self.socks:
            for text in sock.tx:
                for rec in records(text):
                    if rec.get("type") == 1 and rec.get("target") == "JoinCalendarGroup":
                        for arg in rec.get("arguments") or []:
                            if self.join_state(sock, arg) == "joined":
                                found.add(arg)
        return sorted(found)

    def events(self, target):
        """Every received invocation of ``target`` as ``(socket index, argument dict)``."""
        out = []
        for i, sock in enumerate(self.socks):
            for text in sock.rx:
                for rec in records(text):
                    a = event_args(rec, target)
                    if a is not None:
                        out.append((i, a))
        return out

    def summary(self):
        return {"label": self.label, "otherSockets": self.other_sockets,
                "sockets": [{"path": s.path, "framesReceived": len(s.rx), "framesSent": len(s.tx), "closed": s.closed,
                             "binaryOrUnparsed": sum(1 for t in s.rx for r in records(t) if "_unparsed" in r)} for s in self.socks],
                "groupsJoined": self.groups_joined()}


def expect_event_during(wslog, target, change_type, user_id, date, action):
    """Run ``action()`` (the API call that causes the event) while waiting for the matching frame on the peer's CURRENT socket.
    Returns ``(action result, the frame text)``.  Raises AssertionError naming the API answer when the frame does not come."""
    sock = wslog.current()
    res = None
    try:
        with sock.ws.expect_event("framereceived", predicate=lambda p: event_match(p, target, change_type, user_id, date), timeout=EVENT_WAIT) as ev:
            res = action()
    except PlaywrightTimeout:
        answer = (res["status"], (res.get("body") or "")[:160]) if isinstance(res, dict) else "the call itself did not return"
        raise AssertionError(f"{wslog.label}: no {target} {change_type!r} frame for user {user_id} on {date} within {EVENT_WAIT} ms "
                             f"(the API answered {answer}; frames received on this socket: {len(sock.rx)})") from None
    return res, ev.value


# ----------------------------------------------------------------------------------------------------------------------
# marker scan
# ----------------------------------------------------------------------------------------------------------------------
def forbidden_tokens(markers):
    """The marker texts, each whitespace-separated token of them (>= 4 characters) and the run-independent QA prefix."""
    toks = {"QA-P011"}
    for m in markers:
        toks.add(m)
        toks.update(t for t in m.split() if len(t) >= 4)
    return sorted(toks)


def json_escaped(token):
    """The token as System.Text.Json writes it by default (non-ASCII as \\uXXXX), lower-cased for a case-insensitive compare."""
    return "".join(c if ord(c) < 128 else "\\u%04x" % ord(c) for c in token).lower()


def walk_strings(obj):
    if isinstance(obj, str):
        yield obj
    elif isinstance(obj, dict):
        for k, v in obj.items():
            yield k
            yield from walk_strings(v)
    elif isinstance(obj, list):
        for v in obj:
            yield from walk_strings(v)


def scan_frames(logs, tokens):
    """Every place a token shows up in a received frame: ``(log label, socket index, where, token, record target)``."""
    hits = []
    for log in logs:
        for i, sock in enumerate(log.socks):
            for text in sock.rx:
                low = text.lower()
                for tok in tokens:
                    if tok.lower() in low or json_escaped(tok) in low:
                        hits.append((log.label, i, "raw frame text", tok, text[:60]))
                for rec in records(text):
                    strings = list(walk_strings(rec))
                    for tok in tokens:
                        if any(tok in s for s in strings):
                            hits.append((log.label, i, "decoded JSON string", tok, rec.get("target") if isinstance(rec, dict) else None))
    return hits


# ----------------------------------------------------------------------------------------------------------------------
# page-side probes
# ----------------------------------------------------------------------------------------------------------------------
TEXT_CHIP_JS = """([row, d, text]) => {
  const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + d + '"]');
  if (!c) return false;
  return Array.from(c.querySelectorAll('[data-entry-type="text"]')).some(e => e.textContent.trim() === text);
}"""

NO_TEXT_CHIP_JS = """([row, d, text]) => {
  const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + d + '"]');
  if (!c) return false;
  return !Array.from(c.querySelectorAll('[data-entry-type="text"]')).some(e => e.textContent.trim() === text);
}"""


def overview_note_of(page, row, day):
    """The note text the Overview cell shows (``.excel-calendar__note``), None when there is none."""
    ui.reveal_row(page, row)
    info = page.evaluate(scn.CELL_JS, [row, day])
    if info == "NO-CELL":
        raise AssertionError(f"Overview shows no cell {row} / {day}")
    note = info["plainNote"]
    return note.strip() if note is not None else None


def audit_rows(after_id, actions):
    marks = ",".join("?" for _ in actions)
    return db.q(f"SELECT Id, Action, EntityType, EntityId, Description, Details, UserId, CompanyId FROM AuditLogs "
                f"WHERE Id > ? AND Action IN ({marks}) ORDER BY Id", (after_id, *actions))


# ----------------------------------------------------------------------------------------------------------------------
# run
# ----------------------------------------------------------------------------------------------------------------------
def run(ctx):
    """FX-6: the legacy steps below need ``FF_CALENDAR_ANNOTATIONS`` OFF (the release seed ships it ON): ``legacy_switch`` flips it for the run and puts it back."""
    with legacy_switch.switch_off(ctx):
        return _run(ctx)


def _run(ctx):
    ids = scn.Ids()
    window = db.clean_window(weeks=2)
    start, day_b, day_c = window.d(0), window.d(2), window.d(3)
    rid = common.run_id()
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    label = db.qa_label("p011")
    # Latin + Hebrew in every marker, unique per run; the BMP-only text makes Python's len() equal .NET's string.Length.
    marker_c1 = f"QA-P011-C-create-{rid} הערה-ראשונה-{rid}"
    marker_c2 = f"QA-P011-C-update-{rid} הערה-מעודכנת-{rid}"
    marker_b = f"QA-P011-B-{rid} רשומה-מהירה-{rid}"
    tokens = forbidden_tokens([marker_c1, marker_c2, marker_b])

    problems, notes = [], []
    evidence = {"build": ctx.cfg.build_sha, "window": window.record(), "label": label, "days": {"c": day_c, "b": day_b},
                "markers": {"c1": marker_c1, "c2": marker_c2, "b": marker_b}}

    pie, tao = db.user_id(B_ACTOR), db.user_id(B_PEER)
    oren, kabar = db.user_id(C_ACTOR), db.user_id(C_PEER)
    check(problems, None not in (pie, tao, oren, kabar), f"precondition: seeded personas missing (pie={pie}, tao={tao}, oren={oren}, kabar={kabar})")
    tech = {r["uid"]: (r["mol"], r["typ"]) for r in db.q(
        "SELECT u.Id AS uid, c.MoleculeId AS mol, m.Type AS typ FROM Users u JOIN Companies c ON c.Id = u.CompanyId "
        "JOIN Molecules m ON m.Id = c.MoleculeId WHERE u.Id IN (?, ?)", (pie, tao))}
    check(problems, tech.get(pie) is not None and tech.get(pie) == tech.get(tao) and tech[pie][1] == TECH_MOLECULE_TYPE,
          f"precondition: {B_ACTOR} and {B_PEER} must belong to the same Tech molecule, found {tech}")
    tech_mol = tech[pie][0] if pie in tech else None
    group_c, group_b = f"overview-{ids.desk}", f"shifts-{tech_mol}-0"
    evidence["groups"] = {"c": group_c, "b": group_b, "techMolecule": tech_mol}
    stale = db.count("CalendarTextEntries", "Text LIKE 'QA-P011-%'")
    check(problems, stale == 0, f"precondition: {stale} QA-P011 text entries are already in the DB (a failed earlier run? make a fresh copy)")
    audit_before = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM AuditLogs")

    c_actor_ctx, c_actor = ctx.login(C_ACTOR)
    c_peer_ctx, c_peer = ctx.login(C_PEER)
    b_actor_ctx, b_actor = ctx.login(B_ACTOR)
    b_peer_ctx, b_peer = ctx.login(B_PEER)
    logs = {"c_actor": WsLog(c_actor, "C actor (Shifts, moladmin.oren)"), "c_peer": WsLog(c_peer, "C peer (Overview, kabar.tzafona)"),
            "b_actor": WsLog(b_actor, "B actor (Tech Shifts, emp.tech.pie)"), "b_peer": WsLog(b_peer, "B peer (Tech Shifts, emp.tech.tao)")}
    c_watch, b_watch = ui.ReloadWatch(c_peer), ui.ReloadWatch(b_peer)
    note_url = "/Calendar/Overview?handler=SaveNote"
    row_subject = ids.row_user()
    # Every value a later section reads is initialised HERE, before the sections, to "not produced": a failure in an earlier
    # section is then RECORDED (the dependent step is skipped and the missing input named) instead of surfacing as a NameError /
    # KeyError / None input that aborts the run and loses the evidence.
    c_steps = {}
    evidence["c"] = c_steps                 # filled step by step by c_save
    evidence["b"] = {}                      # filled field by field by B/create and B/delete
    b_origin = None                         # B/setup: identity of the B peer's document before the create
    entry_id = None                         # B/create: id of the new text entry

    def save_evidence(escaping=None):
        """Complete and write the evidence file.  Runs once, on every path that ends the run (the normal end, or an exception
        escaping the sections / the cleanup).  ``escaping`` = that exception: its type and first line go under ``aborted``."""
        evidence["sockets"] = {k: v.summary() for k, v in logs.items()}
        # the event frames (and join answers) of every page, redacted, for the evidence folder; pings and handshakes are only counted
        evidence["eventFrames"] = {k: [{"socket": i, "target": rec.get("target"), "args": rec.get("arguments")}
                                       for i, s in enumerate(v.socks) for t in s.rx for rec in records(t)
                                       if rec.get("type") == 1 and rec.get("target") in ("NoteChanged", "TextEntryChanged")] for k, v in logs.items()}
        evidence["notes"] = notes
        left = evidence.get("cleanup") or {}
        if any(v for v in left.values()):
            problems.append(f"cleanup left fixtures behind: {left}")
        if escaping is not None:
            evidence["aborted"] = f"{type(escaping).__name__}: {(str(escaping).splitlines() or [''])[0][:300]}"
        evidence["problems"] = problems
        ctx.save("evidence", evidence)

    try:
        try:
            # ------------------------------------------------------------------------------------ C: Overview note
            with Section(problems, "C/setup"):
                ui.goto(c_peer, f"/Calendar/Overview?Start={start}")           # the real listener: reloads on NoteChanged
                ui.wait_realtime(c_peer)
                logs["c_peer"].wait_joined(group_c)
                ui.goto_actor_page(c_actor, f"?Start={start}&Mode=user")        # reload-free page for the API calls
                check(problems, overview_note_of(c_peer, row_subject, day_c) is None, "C/setup: the Overview cell must start without a note")

            def c_save(step, text, change_type, expect_shown):
                """One C step: the actor saves ``text`` (empty = delete); wait for the peer's frame; then the peer's reload."""
                origin = ui.doc_origin(c_peer)
                c_watch.arm()
                res, frame = expect_event_during(
                    logs["c_peer"], "NoteChanged", change_type, ids.subject, day_c,
                    lambda: ui.api_post(c_actor, note_url, {"userId": ids.subject, "date": day_c, "note": text}))
                check(problems, res["status"] == 200 and (res.get("json") or {}).get("success") is True, f"C/{step}: SaveNote answered {res['status']} {res['body'][:120]}")
                ui.wait_new_document(c_peer, origin)                              # (d) the peer reloaded its document ...
                check(problems, c_watch.count == 1, f"C/{step}: the Overview peer navigated {c_watch.count} time(s) after the event, expected exactly 1 reload")
                ui.wait_realtime(c_peer)
                logs["c_peer"].wait_joined(group_c)
                shown = overview_note_of(c_peer, row_subject, day_c)               # ... and shows the note as stored
                check(problems, shown == expect_shown, f"C/{step}: the reloaded Overview cell shows {shown!r}, expected {expect_shown!r}")
                c_steps[step] = {"saveStatus": res["status"], "reloads": c_watch.count, "shown": shown, "eventFrame": common.redact(frame)[:400]}

            with Section(problems, "C/create"):
                c_save("create", marker_c1, "created", marker_c1)
            note_id = db.scalar("SELECT Id FROM CalendarTextEntries WHERE EntryType = 1 AND UserId = ? AND Date = ?", (ids.subject, day_c))
            check(problems, note_id is not None, "C/create: the note row was not stored")
            with Section(problems, "C/update"):
                c_save("update", marker_c2, "updated", marker_c2)
            stored = db.scalar("SELECT Text FROM CalendarTextEntries WHERE Id = ?", (note_id,)) if note_id else None
            check(problems, stored == marker_c2, f"C/update: the stored note is {stored!r}, expected the updated text")
            with Section(problems, "C/delete"):
                c_save("delete", "", "deleted", None)
            check(problems, db.count("CalendarTextEntries", "EntryType = 1 AND UserId = ? AND Date = ?", (ids.subject, day_c)) == 0, "C/delete: the note row is still stored")

            # ------------------------------------------------------------------------------------ (c) the audit rows of the C saves
            with Section(problems, "C/audit"):
                rows = audit_rows(audit_before, ("OverviewNoteCreated", "OverviewNoteUpdated", "OverviewNoteDeleted"))
                evidence["cAuditRows"] = rows
                by_action = {r["Action"]: r for r in rows}
                check(problems, [r["Action"] for r in rows] == ["OverviewNoteCreated", "OverviewNoteUpdated", "OverviewNoteDeleted"],
                      f"C/audit: expected one Created, Updated and Deleted audit row in order, found {[r['Action'] for r in rows]}")
                for action, change_type, text in (("OverviewNoteCreated", "created", marker_c1), ("OverviewNoteUpdated", "updated", marker_c2)):
                    row = by_action.get(action)
                    if row is None:
                        continue
                    if note_id is None:
                        problems.append(f"C/audit: the {action} description and entity-id checks were skipped, C/create produced no note id")
                    else:
                        expected = f"{change_type} overview note {note_id} for user {ids.subject} on {day_c} ({len(text)} characters)"
                        check(problems, row["Description"] == expected,
                              f"C/audit: the {action} description is {row['Description']!r}, expected {expected!r} (ids, date, change type and the text LENGTH only)")
                        check(problems, row["EntityId"] == note_id and row["EntityType"] == "CalendarTextEntry", f"C/audit: the {action} row points at {row['EntityType']}/{row['EntityId']}, expected CalendarTextEntry/{note_id}")
                    everything = "|".join(str(row[k]) for k in ("Action", "EntityType", "Description", "Details"))
                    leaked = [t for t in tokens if t in everything]
                    check(problems, not leaked, f"C/audit: the {action} audit row holds note text: {leaked} in {common.redact(everything)[:300]!r}")
                    check(problems, row["Details"] in (None, ""), f"C/audit: the {action} Details column is {row['Details']!r}, expected empty")
                row = by_action.get("OverviewNoteDeleted")
                if row is not None:
                    leaked = [t for t in tokens if t in row["Description"]]
                    check(problems, not leaked, f"C/audit: the OverviewNoteDeleted row holds note text: {leaked}")

            # ------------------------------------------------------------------------------------ B: Quick Entry text entry
            with Section(problems, "B/setup"):
                ui.goto(b_peer, f"/Calendar/Shifts?Start={start}&Mode=user")
                ui.goto(b_actor, f"/Calendar/Shifts?Start={start}&Mode=user")
                for page in (b_peer, b_actor):
                    ui.wait_realtime(page)
                logs["b_peer"].wait_joined(group_b)
                logs["b_actor"].wait_joined(group_b)
                ui.reveal_row(b_peer, f"user-{pie}")
                check(problems, b_peer.evaluate(NO_TEXT_CHIP_JS, [f"user-{pie}", day_b, marker_b]), "B/setup: the peer's cell must start without the entry")
                b_origin = ui.doc_origin(b_peer)
                b_watch.arm()

            with Section(problems, "B/create"):
                res, frame = expect_event_during(
                    logs["b_peer"], "TextEntryChanged", "created", pie, day_b,
                    lambda: ui.api_post(b_actor, "/Api/Calendar/QuickAddTextEntry", {"userId": pie, "date": day_b, "text": marker_b}))
                evidence["b"]["createStatus"] = res["status"]
                ok = res["status"] == 200 and isinstance(res.get("json"), dict) and res["json"].get("success") is True
                check(problems, ok, f"B/create: QuickAddTextEntry answered {res['status']} {res['body'][:160]}")
                entry_id = (res.get("json") or {}).get("textEntryId")
                evidence["b"]["entryId"] = entry_id
                evidence["b"]["eventFrame"] = common.redact(frame)[:400]
                if entry_id is None:
                    problems.append("B/create: the answer carried no textEntryId, so the stored-text and the frame-names-entry checks were skipped")
                else:
                    check(problems, db.scalar("SELECT Text FROM CalendarTextEntries WHERE Id = ?", (entry_id,)) == marker_b, "B/create: the entry was not stored with its text")
                ui.wait_fn(b_peer, TEXT_CHIP_JS, [f"user-{pie}", day_b, marker_b])      # (d) the peer's grid shows the new entry, as stored
                if b_origin is None:
                    problems.append("B/create: the in-place refresh check was skipped, B/setup produced no document origin")
                else:
                    check(problems, ui.doc_origin(b_peer) == b_origin and b_watch.count == 0,
                          f"B/create: the Tech Shifts peer replaced its document / navigated ({b_watch.count}); the refresh must be in place")
                evidence["b"]["peerNavigations"] = b_watch.count
                if entry_id is not None:
                    created_ev = [a for _, a in logs["b_peer"].events("TextEntryChanged") if a.get("changeType") == "created"]
                    check(problems, any(a.get("textEntryId") == entry_id for a in created_ev), f"B/create: no created TextEntryChanged names entry {entry_id}: {created_ev}")

            if entry_id is None:
                problems.append("B/delete: skipped, B/create produced no entry id")
            else:
                with Section(problems, "B/delete"):
                    res, frame = expect_event_during(
                        logs["b_peer"], "TextEntryChanged", "deleted", pie, day_b,
                        lambda: ui.api_post(b_actor, "/Api/Calendar/DeleteTextEntry", {"id": entry_id}))
                    evidence["b"]["deleteStatus"] = res["status"]
                    check(problems, res["status"] == 200, f"B/delete: DeleteTextEntry answered {res['status']} {res['body'][:160]}")
                    ui.wait_fn(b_peer, NO_TEXT_CHIP_JS, [f"user-{pie}", day_b, marker_b])  # (d) the chip is gone again
                    if b_origin is None:
                        problems.append("B/delete: the in-place refresh check was skipped, B/setup produced no document origin")
                    else:
                        check(problems, ui.doc_origin(b_peer) == b_origin and b_watch.count == 0, f"B/delete: the Tech Shifts peer navigated ({b_watch.count})")
            b_audit = audit_rows(audit_before, ("TextEntryCreated", "TextEntryDeleted"))
            evidence["bAuditRowsStillHoldText"] = sum(1 for r in b_audit if any(t in r["Description"] for t in tokens))
            evidence["bAuditRows"] = b_audit

            # ------------------------------------------------------------------------------------ (a) + (b): the frames
            with Section(problems, "frames"):
                peer_c, peer_b = logs["c_peer"], logs["b_peer"]
                for target, log, group, user, day, wanted in (
                        ("NoteChanged", peer_c, group_c, ids.subject, day_c, ["created", "updated", "deleted"]),
                        ("TextEntryChanged", peer_b, group_b, pie, day_b, ["created", "deleted"])):
                    got = [a for _, a in log.events(target) if a.get("userId") == user and a.get("date") == day]
                    check(problems, len(got) >= len(wanted) and [a["changeType"] for a in got] == wanted,
                          f"frames: {log.label} received {target} frames {[a.get('changeType') for a in got]}, expected {wanted} (non-vacuity)")
                    check(problems, group in log.groups_joined(), f"frames: {log.label} never joined {group}: {log.groups_joined()}")
                    for a in got:
                        for prop in ("note", "text", "Note", "Text"):
                            check(problems, a.get(prop) is None, f"frames: {target} {a.get('changeType')} carries {prop}={common.redact(str(a.get(prop)))[:80]!r}; the payload text must be null")
                hits = scan_frames(list(logs.values()), tokens)
                evidence["frameHits"] = [{"log": h[0], "socket": h[1], "where": h[2], "token": h[3], "in": h[4]} for h in hits[:40]]
                check(problems, not hits, f"frames: {len(hits)} marker occurrence(s) in received frames, e.g. {[(h[0], h[2], h[3], h[4]) for h in hits[:4]]}")
        finally:
            # ---------------------------------------------------------------------------------- cleanup: through the app, then labelled DB deletes
            cleanup_notes = []
            try:
                ui.goto_actor_page(c_actor, f"?Start={start}&Mode=user")
                if db.count("CalendarTextEntries", "EntryType = 1 AND UserId = ? AND Date = ?", (ids.subject, day_c)):
                    ui.api_post(c_actor, note_url, {"userId": ids.subject, "date": day_c, "note": ""})
                ui.goto(b_actor, f"/Calendar/Shifts?Start={start}&Mode=user")
                for r in db.q("SELECT Id FROM CalendarTextEntries WHERE Text LIKE 'QA-P011-%'"):
                    ui.api_post(b_actor, "/Api/Calendar/DeleteTextEntry", {"id": r["Id"]})
            except Exception as ex:  # noqa: BLE001 - recorded; the labelled deletes below still run
                cleanup_notes.append(f"cleanup through the app failed: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
            try:
                # The audit rows the saves above wrote (they hold QA text on a build without P0-11, and the B rows always do):
                # exactly the rows this run created, by id.
                for r in audit_rows(audit_before, AUDIT_ACTIONS):
                    if r["UserId"] in (oren, pie):
                        db.fixture_write("DELETE FROM AuditLogs WHERE Id = ?", (r["Id"],), label=label)
            except Exception as ex:  # noqa: BLE001 - recorded
                cleanup_notes.append(f"labelled delete of the audit rows failed: {type(ex).__name__}: {ex}")
            leftovers = {
                "notes": db.count("CalendarTextEntries", "EntryType = 1 AND UserId = ? AND Date = ?", (ids.subject, day_c)),
                "textEntries": db.count("CalendarTextEntries", "Text LIKE 'QA-P011-%'"),
                "auditRows": len(audit_rows(audit_before, AUDIT_ACTIONS)),
                "auditRowsWithQaText": db.count("AuditLogs", "Description LIKE '%QA-P011-%'"),
            }
            evidence["cleanup"] = leftovers
            notes.extend(cleanup_notes)
    except Exception as ex:
        # An exception escaped the sections or the cleanup (a common.ConfigError, or an unexpected type): the cleanup above has
        # already run; keep what was gathered, then let the exception propagate unchanged (the run still ends failed / error).
        try:
            save_evidence(ex)
        except Exception as save_ex:  # noqa: BLE001 - recorded; a failure to save must not hide the original exception
            ctx.notes.append(f"evidence not saved after {type(ex).__name__}: {type(save_ex).__name__}: {(str(save_ex).splitlines() or [''])[0][:160]}")
        ctx.notes.extend(notes)
        raise

    save_evidence()
    ctx.notes.extend(notes)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "problems": 0, "cleanup": leftovers, "bAuditRowsStillHoldText": evidence.get("bAuditRowsStillHoldText"),
            "frames": {k: {"received": sum(s["framesReceived"] for s in v["sockets"]), "groups": v["groupsJoined"]} for k, v in evidence["sockets"].items()}}
