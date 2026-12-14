"""B-FINAL2 browser round (lane 2): FX-2 live refresh, the R159 own-calendar / overlay rule, a switch-OFF smoke of the five calendars, and axe with nothing exempt.

One run (``run_e2e.py --lane 2 --only "test_b_final2*"``; opt-in), feature switch ``FF_CALENDAR_ANNOTATIONS`` (a fresh lane starts it ON; the run turns it OFF for the
last two cases and puts the starting state back).  Real second sessions only: every event below is produced by a REAL write of another browser session and received
over the page's own SignalR connection; the WebSocket frames of every viewer are recorded (``Frames``), so "the event arrived", "the event never arrived" and "the event
names nobody" are measured on the wire, not inferred.

* ``FX2a`` Team live refresh (switch ON): two Team viewers of desk 1 (a director of the desk, and the director of desk 2 = a Team PROJECTION) hold the page open; a
  desk-1 writer saves a Free Text on a person cell of the Overview.  Both viewers receive ``AnnotationsBulkChanged`` (the content-free team copy), swap their grid in place
  (no new document, one grid fetch) and draw the text.  A header text arrives as a cell event with the Team calendar key.
* ``FX2b`` Hidden people (SEC-1): the writer saves a Free Text on the Overview cell of people the Team page does not list (an inactive account, a Group user, a person
  without a job type of the molecule).  No frame of either Team viewer carries any of those ids, and the Team grid has no row and no text for them.
* ``FX2c`` Calendar tabs: a tab created in the admin reloads an idle Shifts viewer AFTER the commit (the new document already lists the tab); a create that rolls back
  sends nothing; a viewer whose Free Text editor holds typed text is NOT reloaded (editor value intact, the guard holds a deferred refresh) until the text is saved, then
  the text is stored and the page reloads; a rename and a delete reload the idle viewer again.
* ``FX2d`` Switch ON control of R159: a shift write reaches the Shifts, Chores and Overview viewers (own calendar + overlays); a chore write reaches Chores, Shifts, Overview.
* ``RST`` Stale moderator undelete (FX-FINAL M-2): an employee writes a note, the moderator deletes it, a second moderator session undoes the deletion; the first
  session's history panel (still on the version it saw) sends its undo with that stale ``baseVersion``: HTTP 409 with the stored note under ``server``, nothing written.
  Controls: the same undo with the current version answers 200; a restore without ``baseVersion`` answers 400.
* ``AXE`` axe-core on the five calendars (Shifts by shift / by person, Chores, On-Call, Overview, Team), desktop and 412 px touch, and on the notes surfaces (Cell Notes panel,
  the Notes page, the Free Text editor, the chip details popover / bottom sheet), nothing exempt: any serious / critical node fails; moderate / minor are recorded.
* ``FX2e`` R159 with the switch OFF: a shift write still refreshes the Shifts calendar of its own molecule; the Chores and Overview viewers receive NOTHING and do not
  reload (overlays wait for the switch); a chore write still reloads the Chores viewer; the Shifts and Overview viewers receive nothing.  A tab created with the switch OFF
  still reloads an idle Shifts viewer.
* ``SMK`` Switch OFF smoke: the five calendars (and Shifts by person) render for four personas, no console error, no failed request, no page error, no native dialog.

Every row the run writes (assignments, instances, chores, tabs, Free Text + revisions, mode preferences) is removed again by id floor, children first, and the digests of the
touched tables must equal their start.  Messages hold ASCII only (the console is not UTF-8); no password is ever read or printed here.
"""
import json
import os
import re
import subprocess
import time

import axe_views
import baselines
import common
import db
import scn
import ui
from b2_kit import (B2_CASES, DOC_JS, EDITOR_JS, GUARD_DEFERRED_JS, GRID_FACTS_JS, OREN, PEER, PHONE, RELOADED_JS, TABLES_B2, TEAM_X, B2Base, err_text)
from probe_kit import check
from ui04_kit import API, Section, identity

TAGS = ("b-final2", "fx-2", "r159", "team", "tabs", "axe", "smoke", "annotations")
DEFAULT = False

CASES = ("setup", "FX2a", "FX2b", "FX2c", "FX2d", "RST", "AXE", "FX2e", "SMK", "AXEC")
OWNER = "owner2"
TABLES_FX2 = list(TABLES_B2) + ["Chores", "ShiftTabCompanies", "ShiftTabShiftTypes", "UserShiftTabPreferences"]
# people the Team page does NOT list for desk 1 (inactive account, Group user, a person without a job type of the molecule): hidden on a Team projection
HERE = os.path.dirname(os.path.abspath(__file__))
HIDDEN = {"deactivated@test": "inactive", "groupuser.tz@test": "group-user", "assigner.oren@test": "no-job-type"}
AXE_FULL_JS = r"""async () => { const r = await window.axe.run(document);
  return r.violations.map(v => ({ id: v.id, impact: v.impact, nodes: v.nodes.map(n => n.target.join(' >> ')),
    detail: v.nodes.slice(0, 2).map(n => ({ html: n.html.slice(0, 160), msg: (n.any[0] || n.none[0] || {}).message })) })); }"""
TAB_POST_JS = r"""async ([handler, fields]) => {
  const t = document.querySelector('input[name="__RequestVerificationToken"]');
  if (!t) return { status: -1, note: 'no antiforgery token on the Tabs page' };
  const body = new URLSearchParams(); body.append('__RequestVerificationToken', t.value);
  for (const [k, v] of fields) body.append(k, String(v));
  const r = await fetch(location.pathname + '?handler=' + handler, { method: 'POST', credentials: 'same-origin',
                         headers: { 'Content-Type': 'application/x-www-form-urlencoded' }, body: body.toString(), redirect: 'follow' });
  return { status: r.status, finalPath: new URL(r.url).pathname };
}"""
TAB_NAMES_JS = r"""() => Array.from(document.querySelectorAll('.cal-tabs a, .cal-tabs button, .cal-tabs [role=tab]')).map(e => (e.textContent || '').replace(/\s+/g, ' ').trim()).filter(Boolean)"""
CELL_CHIPS_JS = r"""([row, date]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]'); return c ? c.querySelectorAll('.excel-calendar__assignment').length : null; }"""
GRID_HAS_TEXT_JS = r"""(t) => { const g = document.querySelector('.excel-calendar'); return !!g && (g.textContent || '').indexOf(t) >= 0; }"""
STATUS_JS = r"""() => { const r = window.CalendarRealtime; return r && r.getStatus ? r.getStatus() : null; }"""
ONE = {"AssignmentChanged", "ChoreChanged"}


def walk(o, path=""):
    """Every scalar of a parsed JSON value with its path."""
    if isinstance(o, dict):
        for k, v in o.items():
            yield from walk(v, f"{path}.{k}")
    elif isinstance(o, list):
        for n, v in enumerate(o):
            yield from walk(v, f"{path}[{n}]")
    else:
        yield path, o


class Frames:
    """The SignalR invocations a page RECEIVED over its WebSocket(s), in order.  The handler only appends (it never calls Playwright: sync-API rule)."""

    def __init__(self, page):
        self.events, self.sockets, self.raw = [], 0, 0
        page.on("websocket", self._ws)

    def _ws(self, ws):
        if "/hubs/" not in ws.url:
            return
        self.sockets += 1
        ws.on("framereceived", self._frame)

    def _frame(self, payload):
        text = payload if isinstance(payload, str) else bytes(payload).decode("utf-8", "replace")
        self.raw += 1
        for part in text.split("\x1e"):
            part = part.strip()
            if not part:
                continue
            try:
                msg = json.loads(part)
            except ValueError:
                continue
            if isinstance(msg, dict) and msg.get("type") == 1:
                self.events.append({"target": msg.get("target"), "args": msg.get("arguments")})

    def mark(self):
        return len(self.events)

    def since(self, mark, targets=None):
        return [e for e in self.events[mark:] if targets is None or e["target"] in targets]

    def ids_of(self, mark, wanted):
        """Paths of every scalar equal to one of ``wanted`` (ints or their text) in the frames since ``mark``."""
        hits = []
        for e in self.events[mark:]:
            for p, v in walk(e["args"]):
                if isinstance(v, bool) or v is None:
                    continue
                if v in wanted or (isinstance(v, str) and v in {str(w) for w in wanted}):
                    hits.append(f"{e['target']}{p}={v}")
        return hits


class View:
    def __init__(self, page, frames, net, persona, key):
        self.page, self.frames, self.net, self.persona, self.key = page, frames, net, persona, key


class Run(B2Base):
    def __init__(self, ctx):
        super().__init__(ctx)
        self.problems = {c: [] for c in CASES}
        self.label = db.qa_label("bfinal2")
        self.views = {}
        self.ev.update({"label": self.label, "frames": {}, "fx2": {}, "axe": {}, "smoke": []})
        for t in ("Chores", "ShiftTabs"):
            self.fl[t] = db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {t}") or 0
        self.tab_ids_before = {r["Id"] for r in db.q("SELECT Id FROM ShiftTabs")}
        # the app remembers each user's last tab per molecule / job type (UserShiftTabPreferences) whenever a Shifts page is opened: rows the run's page views add or touch are put back
        self.pref_before = [dict(r) for r in db.q("SELECT Id, UserId, MoleculeId, JobTypeId, TabId, UpdatedAt FROM UserShiftTabPreferences ORDER BY Id")]
        self.axe_on, self.axe_off = {}, {}
        self.chore_type = db.scalar("SELECT Id FROM ChoreTypes WHERE MoleculeId = ? AND IsActive = 1 ORDER BY Id LIMIT 1", (self.ids.mol,))
        self.hidden = {db.user_id(e): kind for e, kind in HIDDEN.items()}
        if None in self.hidden:
            raise common.ConfigError(f"the snapshot lacks hidden-person fixtures {HIDDEN}")

    # ---- views (a page with its WebSocket recorder) -----------------------------------------------------------------------------
    def view(self, persona, key, url, realtime=True, **kw):
        k = (persona, key)
        if k not in self.views:
            page = self.page(persona, key, **kw)
            self.views[k] = View(page, Frames(page), None, persona, key)
        v = self.views[k]
        self.pace(persona, 8)
        ui.goto(v.page, url)
        if realtime:
            ui.wait_realtime(v.page)
        v.net = self.attach_net(v.page)
        return v

    def group_of(self, v):
        st = v.page.evaluate(STATUS_JS)
        return st["currentGroup"] if st else None

    def wait_events(self, v, mark, targets, ms=15000, n=1):
        """Condition wait (events are dispatched while Playwright is called): ``n`` frames of ``targets`` since ``mark``."""
        end = time.monotonic() + ms / 1000.0
        while time.monotonic() < end:
            if len(v.frames.since(mark, targets)) >= n:
                return True
            v.page.wait_for_timeout(150)
        return len(v.frames.since(mark, targets)) >= n

    def silent(self, v, mark, targets, ms=6000):
        """Bounded OBSERVATION of an absence: True when no frame of ``targets`` arrived in ``ms`` (a positive control must have proven the connection first)."""
        return not self.wait_events(v, mark, targets, ms=ms)

    def moved_doc(self, v, origin, ms=1500):
        return ui.observe(v.page, RELOADED_JS, arg=origin, ms=ms)

    def record_frames(self, name, v, mark=0):
        self.ev["frames"].setdefault(name, []).extend({"target": e["target"], "args": e["args"]} for e in v.frames.events[mark:])

    # ---- writers ----------------------------------------------------------------------------------------------------------------
    def writer(self):
        return self.actor(OREN)

    def assign(self, day, tag):
        i = self.ids
        self.pace(OREN, 4)
        res = scn.post_override(self.writer(), "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": i.st_morning, "date": day, "userId": i.subject})
        if res["status"] != 200:
            raise AssertionError(f"{tag}: AssignEmployee answered {res['status']}: {str(res.get('json') or res.get('body'))[:160]}")
        return res

    def add_chore(self, day, title):
        i = self.ids
        body = {"date": day, "assigneeId": i.subject, "title": title, "notes": "", "moleculeId": i.mol}
        if self.chore_type:
            body["choreTypeId"] = self.chore_type
        self.pace(OREN, 4)
        res = scn.post_override(self.writer(), "/Api/Calendar/QuickAddChore", body)
        if res["status"] != 200:
            raise AssertionError(f"QuickAddChore answered {res['status']}: {str(res.get('json') or res.get('body'))[:160]}")
        return res

    def tabs_page(self):
        page = self.page(OREN, "tabs-admin")
        i = self.ids
        url = f"/Admin/Organization/Tabs?MoleculeId={i.mol}&JobTypeId={i.jt}"
        if not page.url.endswith(url) or ui.path_of(page.url) != "/Admin/Organization/Tabs":
            ui.goto(page, url)
        return page

    def tab_post(self, handler, fields):
        page = self.tabs_page()
        i = self.ids
        base = [("MoleculeId", i.mol), ("JobTypeId", i.jt)]
        res = page.evaluate(TAB_POST_JS, [handler, base + list(fields)])
        if res.get("status") in (-1, 403, 401):
            raise AssertionError(f"the Tabs admin POST {handler} was refused: {res}")
        return res

    def tab_row(self, name):
        return db.q("SELECT Id, NameEn, MoleculeId, JobTypeId FROM ShiftTabs WHERE NameEn = ?", (name,))

    # ---- case FX2a / FX2b: Team live refresh --------------------------------------------------------------------------------------
    def open_team_pair(self):
        i = self.ids
        url = self.team_url()
        own = self.view(PEER, "team-own", url)
        x = self.view(TEAM_X, "team-x", url)
        return own, x

    def case_fx2a(self):
        P = self.problems["FX2a"]
        i = self.ids
        rec = self.ev["fx2"].setdefault("FX2a", {})
        day, row = self.w.d(3), f"user-{i.employee}"
        with Section(P, "FX2a/live-refresh"):
            own, x = self.open_team_pair()
            for v in (own, x):
                check(P, v.frames.sockets >= 1, f"FX2a {v.persona}: no SignalR WebSocket was opened (frames cannot be observed)")
                check(P, self.group_of(v) == f"team-{i.desk}", f"FX2a {v.persona}: the Team page joined {self.group_of(v)!r}, expected team-{i.desk}")
                check(P, v.page.evaluate("(r) => !!document.querySelector('tr[data-row-id=\"' + r + '\"]')", row), f"FX2a {v.persona}: the Team grid has no row {row}")
            text = self.tag("TEAM-LIVE")
            marks = {v.persona: (v.frames.mark(), ui.doc_origin(v.page), v.net.mark()) for v in (own, x)}
            status, j = self.free_text(OREN, f"overview:{i.desk}", "person", day, i.employee, text)
            check(P, status in (200, 201), f"FX2a: the writer's person-cell Free Text answered {status}")
            for v in (own, x):
                m, origin, nmark = marks[v.persona]
                got = self.wait_events(v, m, {"AnnotationsBulkChanged"}, ms=15000)
                check(P, got, f"FX2a {v.persona}: no AnnotationsBulkChanged reached the Team page (frames: {[e['target'] for e in v.frames.since(m)]})")
                check(P, self.wait_cell(v.page, row, day, "ft", text, ms=15000), f"FX2a {v.persona}: the writer's text was never drawn in the Team grid cell")
                since = v.net.since(nmark)
                check(P, not self.moved_doc(v, origin, ms=500) and ui.doc_origin(v.page) == origin and since["navs"] == 0 and since["doc"] == 0,
                      f"FX2a {v.persona}: the Team page loaded a new document instead of swapping in place: {since}")
                check(P, since["grid"] >= 1, f"FX2a {v.persona}: no in-place grid fetch ({since})")
                tg = [e["target"] for e in v.frames.since(m)]
                check(P, "AnnotationChanged" not in tg, f"FX2a {v.persona}: a person-cell write reached the Team page as a per-cell AnnotationChanged (it must be the content-free bulk copy): {tg}")
                leak = v.frames.ids_of(m, {i.employee})
                check(P, not leak, f"FX2a {v.persona}: the team copy names the person: {leak}")
                rec[v.persona] = {"events": tg, "grid": since["grid"], "navs": since["navs"], "docs": since["doc"]}
            # a header text is a cell event with the Team calendar key
            hdr = self.tag("TEAM-HDR")
            marks = {v.persona: v.frames.mark() for v in (own, x)}
            status, _j = self.free_text(OREN, f"overview:{i.desk}", "header", self.w.d(4), 0, hdr)
            check(P, status in (200, 201), f"FX2a: the writer's header Free Text answered {status}")
            for v in (own, x):
                got = self.wait_events(v, marks[v.persona], {"AnnotationChanged", "AnnotationsBulkChanged"}, ms=15000)
                check(P, got, f"FX2a {v.persona}: no annotation event reached the Team page for the header text")
                ev = v.frames.since(marks[v.persona], {"AnnotationChanged"})
                if ev:
                    keys = [(e["args"] or [{}])[0].get("calendarKey") for e in ev]
                    check(P, all(k == f"team:{i.desk}" for k in keys), f"FX2a {v.persona}: header event calendar keys {keys}, expected team:{i.desk}")
                    rec[v.persona + "-header-keys"] = keys
                check(P, ui.observe(v.page, "(t) => { const g = document.querySelector('.excel-calendar'); return !!g && g.textContent.indexOf(t) >= 0; }", arg=hdr, ms=15000),
                      f"FX2a {v.persona}: the header text was never drawn in the Team grid")
            for v in (own, x):
                self.record_frames(f"FX2a/{v.persona}", v)

    def case_fx2b(self):
        P = self.problems["FX2b"]
        i = self.ids
        rec = self.ev["fx2"].setdefault("FX2b", {})
        own, x = self.open_team_pair()
        day = self.w.d(5)
        for uid, kind in self.hidden.items():
            with Section(P, f"FX2b/{kind}"):
                text = self.tag(f"HIDDEN-{kind}")
                marks = {v.persona: v.frames.mark() for v in (own, x)}
                res = self.post(OREN, "FreeText", {"scope": f"overview:{i.desk}", "kind": "person", "date": day, "target": uid, "text": text, "baseVersion": 0}, deliberate=(400, 403, 404))
                rec[kind] = {"writerStatus": res["status"]}
                if res["status"] not in (200, 201):
                    # the server refuses to write the cell of that person: no event can exist, recorded (not a pass of the leak check by itself)
                    self.note("hidden-write-refused", kind=kind, status=res["status"])
                    continue
                for v in (own, x):
                    check(P, self.wait_events(v, marks[v.persona], {"AnnotationsBulkChanged"}, ms=15000), f"FX2b {kind} {v.persona}: no content-free team copy reached the page")
                    leak = v.frames.ids_of(marks[v.persona], {uid})
                    check(P, not leak, f"FX2b {kind} {v.persona}: the hidden person's id {uid} appears in the frames: {leak}")
                    check(P, not v.page.evaluate("(r) => !!document.querySelector('tr[data-row-id=\"' + r + '\"]')", f"user-{uid}"), f"FX2b {kind} {v.persona}: the Team grid lists the hidden person")
                    # the grid swap finished (one more fetch) and the hidden text is not in the page
                    ui.observe(v.page, "() => " + ui.GRID_REFRESH_IDLE_EXPR, ms=8000)
                    check(P, not v.page.evaluate(GRID_HAS_TEXT_JS, text), f"FX2b {kind} {v.persona}: the hidden person's text is drawn on the Team page")
        for v in (own, x):
            allv = v.frames.ids_of(0, set(self.hidden))
            check(P, not allv, f"FX2b {v.persona}: a hidden person's id appears somewhere in the frames of the whole run: {allv}")
            rec[v.persona] = {"frames": [e["target"] for e in v.frames.events]}
            self.record_frames(f"FX2b/{v.persona}", v)

    # ---- case FX2c: calendar tabs ---------------------------------------------------------------------------------------------------
    def case_fx2c(self):
        P = self.problems["FX2c"]
        i = self.ids
        rec = self.ev["fx2"].setdefault("FX2c", {})
        name = self.tag("TAB").replace(" ", "-")
        self.tab_names = [name]
        with Section(P, "FX2c/open"):
            idle = self.view(PEER, "tab-idle", self.shifts_url("user"))
            typ = self.view(OREN, "tab-typing", self.shifts_url("user"))
            self.ensure_regular(typ.page)
            for v in (idle, typ):
                check(P, v.frames.sockets >= 1, f"FX2c {v.persona}: no WebSocket frames can be observed")
        # a create that rolls back (an out-of-scope shift type) sends nothing and leaves no tab
        with Section(P, "FX2c/rollback-control"):
            m = idle.frames.mark()
            o = ui.doc_origin(idle.page)
            bad = name + "-RB"
            self.tab_post("Create", [("EditTabId", 0), ("NameEn", bad), ("NameHe", bad), ("Color", ""), ("PrioritizeCompanyUsers", "true"), ("SelectedShiftTypeIds", 99999999)])
            check(P, not self.tab_row(bad), "FX2c rollback: the create with an invalid selection left a tab behind")
            check(P, self.silent(idle, m, {"TabsChanged"}, ms=5000), "FX2c rollback: a TabsChanged arrived for a create that rolled back")
            check(P, not self.moved_doc(idle, o, ms=500), "FX2c rollback: the idle Shifts page reloaded for a create that rolled back")
        # typed text in the Free Text editor of the second viewer
        with Section(P, "FX2c/typing-holds"):
            d = self.w.d(2)
            th = f'th.excel-calendar__header-day[data-date="{d}"]'
            typ.page.locator(th + " .cal-annot__edit").first.click()
            typ.page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            typed = self.tag("TYPED-WHILE-TAB")
            typ.page.locator(".cal-ft-editor__input").press_sequentially(typed)
            before = typ.page.evaluate(EDITOR_JS)
            rec["editorBefore"] = {"value": before and before["value"]}
            tm_idle, tm_typ = idle.frames.mark(), typ.frames.mark()
            o_idle, o_typ = ui.doc_origin(idle.page), ui.doc_origin(typ.page)
            self.pace(OREN, 4)
            created = self.tab_post("Create", [("EditTabId", 0), ("NameEn", name), ("NameHe", name), ("Color", ""), ("PrioritizeCompanyUsers", "true")])
            row = db.wait_for(lambda: self.tab_row(name), timeout=15.0, interval=0.3, what="the created tab to be stored")
            check(P, len(row) == 1 and (row[0]["MoleculeId"], row[0]["JobTypeId"]) == (i.mol, i.jt), f"FX2c: the created tab row is {row}")
            for v, m, o, who in ((idle, tm_idle, o_idle, "idle"), (typ, tm_typ, o_typ, "typing")):
                check(P, self.wait_events(v, m, {"TabsChanged"}, ms=15000), f"FX2c {who}: no TabsChanged reached the Shifts page after the create")
            # the idle viewer reloads, and the new document already lists the tab (= the reload came after the commit)
            check(P, ui.observe(idle.page, RELOADED_JS, arg=o_idle, ms=15000), "FX2c idle: the Shifts page did not reload after the tab was created")
            ui.wait_idle(idle.page)
            idle.page.wait_for_function("() => !!window.CalendarRealtime", timeout=15000)
            names = idle.page.evaluate(TAB_NAMES_JS)
            check(P, any(name in n for n in names), f"FX2c idle: the reloaded page does not list the new tab (tabs: {names}) - the reload came before the commit or the tab strip is not on the page")
            rec["idleTabsAfter"] = names
            # the typing viewer keeps its text and its document
            check(P, not self.moved_doc(typ, o_typ, ms=8000), "FX2c typing: the page reloaded while the Free Text editor held typed text")
            after = typ.page.evaluate(EDITOR_JS)
            check(P, after is not None and before is not None and after["value"] == before["value"] == typed, f"FX2c typing: the editor text changed or closed: {before} -> {after}")
            check(P, typ.page.evaluate(GUARD_DEFERRED_JS), "FX2c typing: CalendarEditGuard holds no deferred refresh although the editor holds text")
            # save the text: it is stored, then the page reloads
            typ.page.keyboard.press("Control+Enter")
            check(P, db.wait_for(lambda: db.q("SELECT Id FROM CalendarFreeTexts WHERE Text = ?", (typed,)), timeout=15.0, interval=0.3, what="the typed Free Text to be stored"),
                  "FX2c typing: the typed text was not stored")
            check(P, ui.observe(typ.page, RELOADED_JS, arg=o_typ, ms=20000), "FX2c typing: the page never reloaded once the text was saved")
            ui.wait_idle(typ.page)
            names2 = typ.page.evaluate(TAB_NAMES_JS)
            check(P, any(name in n for n in names2), f"FX2c typing: the reloaded page does not list the new tab: {names2}")
        # rename and delete: one reload each for the idle viewer
        tab = self.tab_row(name)
        if tab:
            tid = tab[0]["Id"]
            with Section(P, "FX2c/rename"):
                new = name + "-R"
                o, m = ui.doc_origin(idle.page), idle.frames.mark()
                self.pace(OREN, 4)
                self.tab_post("Update", [("EditTabId", tid), ("NameEn", new), ("NameHe", new), ("Color", ""), ("PrioritizeCompanyUsers", "true")])
                check(P, bool(self.tab_row(new)), "FX2c rename: the tab was not renamed")
                check(P, self.wait_events(idle, m, {"TabsChanged"}, ms=15000), "FX2c rename: no TabsChanged for the rename")
                check(P, ui.observe(idle.page, RELOADED_JS, arg=o, ms=15000), "FX2c rename: the idle Shifts page did not reload")
                ui.wait_idle(idle.page)
                check(P, any(new in n for n in idle.page.evaluate(TAB_NAMES_JS)), "FX2c rename: the reloaded page shows the old tab name")
                self.tab_names.append(new)
            with Section(P, "FX2c/delete"):
                o, m = ui.doc_origin(idle.page), idle.frames.mark()
                self.pace(OREN, 4)
                self.tab_post("Delete&tabId=" + str(tid), [])
                check(P, not db.q("SELECT Id FROM ShiftTabs WHERE Id = ?", (tid,)), "FX2c delete: the tab is still stored")
                check(P, self.wait_events(idle, m, {"TabsChanged"}, ms=15000), "FX2c delete: no TabsChanged for the delete")
                check(P, ui.observe(idle.page, RELOADED_JS, arg=o, ms=15000), "FX2c delete: the idle Shifts page did not reload")
                ui.wait_idle(idle.page)
                check(P, not any(name in n for n in idle.page.evaluate(TAB_NAMES_JS)), "FX2c delete: the reloaded page still lists the deleted tab")
        for v in (idle, typ):
            self.record_frames(f"FX2c/{v.key}", v)

    # ---- case FX2d / FX2e: overlays vs own calendar -------------------------------------------------------------------------------------
    def matrix_views(self):
        i = self.ids
        s = self.w.d(0)
        sh = self.view(PEER, "m-shifts", self.shifts_url("shift"))
        ch = self.view(OREN, "m-chores", f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}")
        ov = self.view(OREN, "m-overview", self.overview_url())
        return sh, ch, ov

    def case_fx2d(self):
        self.matrix("FX2d", on=True)

    def case_fx2e(self):
        self.matrix("FX2e", on=False)

    def matrix(self, case, on):
        P = self.problems[case]
        i = self.ids
        rec = self.ev["fx2"].setdefault(case, {})
        sh, ch, ov = None, None, None
        with Section(P, f"{case}/open"):
            sh, ch, ov = self.matrix_views()
            case_mark = {v.key: v.frames.mark() for v in (sh, ch, ov)}
            for v in (sh, ch, ov):
                check(P, v.frames.sockets >= 1, f"{case} {v.key}: no SignalR WebSocket was opened")
        if sh is None or ov is None:
            return
        day = self.w.d(3 if on else 6)
        row = f"shift-{i.st_morning}"
        # ---- a SHIFT write: own calendar (Shifts) always; overlays (Chores, Overview) only with the switch on
        with Section(P, f"{case}/shift-write"):
            ms = {v.key: v.frames.mark() for v in (sh, ch, ov)}
            origin = {v.key: ui.doc_origin(v.page) for v in (sh, ch, ov)}
            before = sh.page.evaluate(CELL_CHIPS_JS, [row, day])
            self.assign(day, case)
            check(P, self.wait_events(sh, ms[sh.key], {"AssignmentChanged"}, ms=15000), f"{case}: the Shifts viewer received no AssignmentChanged for a shift write (own calendar)")
            check(P, ui.observe(sh.page, "([r, d, n]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id=\"' + r + '\"][data-date=\"' + d + '\"]');"
                                         " return !!c && c.querySelectorAll('.excel-calendar__assignment').length > n; }", arg=[row, day, before or 0], ms=15000),
                  f"{case}: the Shifts viewer's grid never drew the new assignment")
            for v in (ch, ov):
                if on:
                    check(P, self.wait_events(v, ms[v.key], {"AssignmentChanged"}, ms=15000), f"{case}: the {v.key} viewer received no overlay AssignmentChanged with the switch ON")
                    # what the page did with it (these two pages reload or swap on any event): recorded, then settled before the next write
                    rec.setdefault("overlayReaction", {})[v.key] = "new-document" if ui.observe(v.page, RELOADED_JS, arg=origin[v.key], ms=10000) else "in-place-or-none"
                    ui.wait_idle(v.page)
                else:
                    check(P, self.silent(v, ms[v.key], {"AssignmentChanged", "ChoreChanged"}, ms=7000), f"{case}: the {v.key} viewer received an overlay event with the switch OFF: {[e['target'] for e in v.frames.since(ms[v.key])]}")
                    check(P, not self.moved_doc(v, origin[v.key], ms=1500) and ui.doc_origin(v.page) == origin[v.key], f"{case}: the {v.key} page reloaded with the switch OFF (overlay)")
            rec["shiftWrite"] = {name: [e["target"] for e in v.frames.since(ms[v.key])] for name, v in (("shifts", sh), ("chores", ch), ("overview", ov))}
        # ---- a CHORE write: own calendar (Chores) always; overlays (Shifts, Overview) only with the switch on
        with Section(P, f"{case}/chore-write"):
            # the Chores / Overview pages may have reloaded (switch ON): wait until each is connected again
            for v in (ch, ov):
                ui.wait_realtime(v.page)
            ms = {v.key: v.frames.mark() for v in (sh, ch, ov)}
            origin = {v.key: ui.doc_origin(v.page) for v in (sh, ch, ov)}
            title = f"{self.label[-12:]} {case}"
            self.add_chore(self.w.d(4 if on else 5), title)
            check(P, self.wait_events(ch, ms[ch.key], {"ChoreChanged"}, ms=15000), f"{case}: the Chores viewer received no ChoreChanged for a chore write (own calendar)")
            check(P, ui.observe(ch.page, "(t) => { const g = document.querySelector('.excel-calendar'); return !!g && g.textContent.indexOf(t) >= 0; }", arg=title, ms=20000),
                  f"{case}: the Chores viewer never drew the new chore")
            if not on:
                check(P, ui.observe(ch.page, RELOADED_JS, arg=origin[ch.key], ms=15000), f"{case}: the Chores page did not refresh (reload) for its own calendar's event with the switch OFF")
            for v in (sh, ov):
                if on:
                    check(P, self.wait_events(v, ms[v.key], {"ChoreChanged"}, ms=15000), f"{case}: the {v.key} viewer received no overlay ChoreChanged with the switch ON")
                    rec.setdefault("overlayReaction", {})[v.key + "-chore"] = "new-document" if ui.observe(v.page, RELOADED_JS, arg=origin[v.key], ms=10000) else "in-place-or-none"
                else:
                    check(P, self.silent(v, ms[v.key], {"AssignmentChanged", "ChoreChanged"}, ms=7000), f"{case}: the {v.key} viewer received an overlay event with the switch OFF: {[e['target'] for e in v.frames.since(ms[v.key])]}")
                    check(P, not self.moved_doc(v, origin[v.key], ms=1500) and ui.doc_origin(v.page) == origin[v.key], f"{case}: the {v.key} page reloaded with the switch OFF (overlay)")
            rec["choreWrite"] = {name: [e["target"] for e in v.frames.since(ms[v.key])] for name, v in (("shifts", sh), ("chores", ch), ("overview", ov))}
        for v in (sh, ch, ov):
            self.record_frames(f"{case}/{v.key}", v, mark=case_mark[v.key])

    def case_fx2e_tabs(self):
        """A tab created with the switch OFF still reloads an idle Shifts viewer (own-calendar event, always on)."""
        P = self.problems["FX2e"]
        name = self.tag("TAB-OFF").replace(" ", "-")
        with Section(P, "FX2e/tab-off"):
            idle = self.view(PEER, "tab-idle-off", self.shifts_url("user"))
            o, m = ui.doc_origin(idle.page), idle.frames.mark()
            self.pace(OREN, 4)
            self.tab_post("Create", [("EditTabId", 0), ("NameEn", name), ("NameHe", name), ("Color", ""), ("PrioritizeCompanyUsers", "true")])
            db.wait_for(lambda: self.tab_row(name), timeout=15.0, interval=0.3, what="the created tab to be stored")
            check(P, self.wait_events(idle, m, {"TabsChanged"}, ms=15000), "FX2e tab: no TabsChanged with the switch OFF")
            check(P, ui.observe(idle.page, RELOADED_JS, arg=o, ms=15000), "FX2e tab: the idle Shifts page did not reload with the switch OFF")
            ui.wait_idle(idle.page)
            check(P, any(name in n for n in idle.page.evaluate(TAB_NAMES_JS)), "FX2e tab: the reloaded page does not list the new tab")
            tab = self.tab_row(name)
            if tab:
                self.tab_post("Delete&tabId=" + str(tab[0]["Id"]), [])
            self.record_frames("FX2e/tab-idle-off", idle)

    # ---- case RST: a stale moderator undelete -------------------------------------------------------------------------------------------
    def case_rst(self):
        """FX-FINAL M-2 / re-review M-4 through the endpoint.  An employee's note (v1) is deleted by a moderator (v2), undone by a moderator (v3) and deleted by a moderator again (v4);
        a moderator history panel that was loaded at v2 is stale.  Its undo (version 2, baseVersion 2) must answer 409 with the stored note under ``server`` (it was 400
        VERSION_NOT_FOUND before a48ed1d) and write nothing.  Controls: no baseVersion -> 400 INVALID_REQUEST; a CURRENT panel naming an older version -> 400 VERSION_NOT_FOUND (R110
        is unchanged); the current panel's undo -> 200."""
        P = self.problems["RST"]
        rec = self.ev["fx2"].setdefault("RST", {})
        day = self.w.d(2)

        def row(nid):
            r = db.q("SELECT Version, DeletedAt, Text FROM CalendarCellNotes WHERE Id = ?", (nid,))
            return dict(r[0]) if r else None
        with Section(P, "RST/stale-undelete"):
            nid = self.new_note("emp_tz_alhut", self.scope, "header", day, 0, "RST note")
            d1 = self.post(OREN, "NoteDelete", {"noteId": nid})
            check(P, d1["status"] == 200 and (d1["json"] or {}).get("deletedAs") == "moderator", f"RST: the first moderator delete answered {d1['status']} {d1['text'][:120]}")
            seen = (row(nid) or {}).get("Version")
            check(P, seen == 2 and row(nid)["DeletedAt"] is not None, f"RST: after the first delete the note is {row(nid)}, expected version 2 and deleted")
            nb = self.post(OREN, "NoteRestore", {"noteId": nid, "version": seen}, deliberate=(400,))
            check(P, nb["status"] == 400 and "INVALID_REQUEST" in nb["text"], f"RST control: a restore without baseVersion answered {nb['status']} {nb['text'][:120]}, expected 400 INVALID_REQUEST")
            check(P, row(nid)["Version"] == 2, "RST control: the refused request without baseVersion changed the note")
            u1 = self.post(OREN, "NoteRestore", {"noteId": nid, "version": seen, "baseVersion": seen})
            check(P, u1["status"] == 200 and row(nid)["DeletedAt"] is None and row(nid)["Version"] == 3, f"RST: the first moderator undo answered {u1['status']}, the note is {row(nid)}, expected version 3 and live")
            d2 = self.post(OREN, "NoteDelete", {"noteId": nid})
            check(P, d2["status"] == 200 and row(nid)["Version"] == 4 and row(nid)["DeletedAt"] is not None, f"RST: the second moderator delete answered {d2['status']}, the note is {row(nid)}, expected version 4 and deleted")
            frozen = row(nid)
            # the stale panel (it was loaded at version 2) undoes the deletion
            st = self.post(OREN, "NoteRestore", {"noteId": nid, "version": seen, "baseVersion": seen}, deliberate=(400, 409))
            body = st["json"] if isinstance(st["json"], dict) else {}
            server = body.get("server") if isinstance(body.get("server"), dict) else {}
            check(P, st["status"] == 409, f"RST: the stale moderator undelete answered {st['status']} {st['text'][:200]}, expected 409 (400 VERSION_NOT_FOUND before a48ed1d)")
            check(P, server.get("version") == 4, f"RST: the 409 body holds {st['text'][:240]}, expected the stored note (version 4) under 'server'")
            check(P, row(nid) == frozen, f"RST: the refused stale undelete changed the note: {row(nid)} vs {frozen}")
            # a CURRENT panel (baseVersion 4) that names an older version still meets R110
            r110 = self.post(OREN, "NoteRestore", {"noteId": nid, "version": 1, "baseVersion": 4}, deliberate=(400, 409))
            check(P, r110["status"] == 400 and "VERSION_NOT_FOUND" in r110["text"], f"RST control: a current panel naming an older version answered {r110['status']} {r110['text'][:160]}, expected 400 VERSION_NOT_FOUND (R110)")
            check(P, row(nid) == frozen, "RST control: the R110 refusal changed the note")
            ok = self.post(OREN, "NoteRestore", {"noteId": nid, "version": 4, "baseVersion": 4})
            check(P, ok["status"] == 200 and row(nid)["DeletedAt"] is None and row(nid)["Version"] == 5, f"RST control: the current panel's undo answered {ok['status']}, the note is {row(nid)}, expected 200, live, version 5")
            rec.update({"noBaseVersion": nb["status"], "stale": {"status": st["status"], "serverVersion": server.get("version"), "bodyKeys": sorted(body)}, "r110": r110["status"], "current": ok["status"]})

    # ---- case SMK: switch OFF smoke -------------------------------------------------------------------------------------------------
    def case_smk(self):
        P = self.problems["SMK"]
        i = self.ids
        s = self.w.d(0)
        pages = {"shifts-by-shift": self.shifts_url("shift"), "shifts-by-person": self.shifts_url("user"), "chores": f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}",
                 "on-call": f"/Calendar/OnCall?Start={s}&AreaId={i.area}", "overview": self.overview_url(), "team": self.team_url()}
        plan = {OREN: list(pages), OWNER: list(pages), PEER: list(pages), TEAM_X: ["team", "overview"]}
        n0 = (len(self.console_errors), len(self.unexpected), len(self.page_errors), len(self.dialogs))
        for persona, kinds in plan.items():
            page = self.page(persona, "smk")
            for kind in kinds:
                with Section(P, f"SMK/{persona}/{kind}"):
                    self.pace(persona, 6)
                    want = pages[kind]
                    if persona == TEAM_X and kind == "overview":
                        want = f"/Calendar/Overview?Start={s}"
                    resp = ui.goto(page, want, expect_ok=False)
                    facts = page.evaluate("() => { const g = document.querySelector('.excel-calendar'); return { path: location.pathname, grid: !!g, rows: g ? g.querySelectorAll('tbody tr[data-row-id]').length : 0,"
                                          " empty: !!document.querySelector('.cal-empty, .empty-state'), modes: document.documentElement.getAttribute('data-calendar-modes'), scoped: !!document.querySelector('[data-annotation-scope]') }; }")
                    rec = {"persona": persona, "kind": kind, "status": resp.status if resp else None, **facts}
                    self.ev["smoke"].append(rec)
                    check(P, resp is not None and resp.status == 200, f"SMK {persona}/{kind}: HTTP {rec['status']}")
                    check(P, facts["path"] == ui.path_of(want), f"SMK {persona}/{kind}: ended on {facts['path']}, expected {ui.path_of(want)}")
                    check(P, facts["grid"] or facts["empty"], f"SMK {persona}/{kind}: neither a grid nor an empty state rendered")
                    check(P, facts["modes"] is None and not facts["scoped"], f"SMK {persona}/{kind}: annotation attributes are present with the switch OFF: {facts}")
        new = (self.console_errors[n0[0]:], self.unexpected[n0[1]:], self.page_errors[n0[2]:], self.dialogs[n0[3]:])
        self.ev["smokeNew"] = {"console": new[0], "failedRequests": new[1], "pageErrors": new[2], "dialogs": new[3]}
        check(P, not new[0], f"SMK: console errors: {new[0][:5]}")
        check(P, not new[1], f"SMK: failed requests (any 4xx/5xx/network failure, so also any 404): {new[1][:8]}")
        check(P, not new[2], f"SMK: page errors: {new[2][:5]}")
        check(P, not new[3], f"SMK: native dialogs: {new[3][:5]}")

    # ---- case AXE -------------------------------------------------------------------------------------------------------------------
    def axe_run(self, page):
        with self.allow_axe(page):
            ui.inject_axe(page)
            return page.evaluate(AXE_FULL_JS)

    @staticmethod
    def axe_map(res):
        return {v["id"]: {"impact": v["impact"], "nodes": set(v["nodes"]), "detail": v["detail"]} for v in res}

    def axe_surface(self, P, tag, res, control):
        """A notes surface (panel, editor, popover) judged against the same page WITHOUT it: only a serious / critical node that exists with the surface open fails."""
        m = self.axe_map(res)
        bad, soft = [], []
        for rid, v in sorted(m.items()):
            own = v["nodes"] - (control.get(rid, {}).get("nodes", set()) if control else set())
            if own:
                (bad if v["impact"] in ("serious", "critical") else soft).append({"rule": rid, "impact": v["impact"], "nodes": sorted(own)[:6], "detail": v["detail"]})
        self.ev["axe"][tag] = {"serious_critical_added_by_the_surface": bad, "moderate_minor_added_by_the_surface": soft, "pageLevelRules": {r: len(v["nodes"]) for r, v in sorted(m.items())}}
        for v in bad:
            P.append(f"AXE {tag}: {v['rule']} ({v['impact']}) on {len(v['nodes'])} node(s) that the page does not show without the surface: {v['nodes'][:3]}")

    def axe_views_measure(self, store, P, label):
        i = self.ids
        s = self.w.d(0)
        views = {"shifts-by-shift": self.shifts_url("shift"), "shifts-by-person": self.shifts_url("user"), "chores": f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}",
                 "on-call": f"/Calendar/OnCall?Start={s}&AreaId={i.area}", "overview": self.overview_url(), "team": self.team_url()}
        for ctxname, kw in (("desktop", {}), ("touch", dict(PHONE))):
            for kind, url in views.items():
                with Section(P, f"{label}/{ctxname}/{kind}"):
                    page = self.page(OREN, f"axe-{ctxname}", bypass_csp=True, **kw)
                    self.pace(OREN, 6)
                    ui.goto(page, url)
                    store[f"{ctxname}/{kind}"] = self.axe_map(self.axe_run(page))

    def case_axe(self):
        """Switch ON: the six pages (desktop + touch) are measured here and judged in ``axe_verdict`` against the switch-OFF control (case AXEC) and the pre-notes
        baseline; the notes surfaces are judged here against the same page without them."""
        P = self.problems["AXE"]
        i = self.ids
        self.axe_views_measure(self.axe_on, P, "AXE")
        by_person, by_shift = self.axe_on.get("desktop/shifts-by-person"), self.axe_on.get("desktop/shifts-by-shift")
        with Section(P, "AXE/desktop/cell-notes-panel"):
            page = self.page(OREN, "axe-desktop", bypass_csp=True)
            ui.goto(page, self.shifts_url("user"))
            self.open_by_key(page, f"user-{i.subject}", self.w.d(2))
            self.axe_surface(P, "desktop/cell-notes-panel", self.axe_run(page), by_person)
            self.close_panel(page)
        with Section(P, "AXE/desktop/notes-page"):
            page = self.page(OREN, "axe-desktop", bypass_csp=True)
            ui.goto(page, self.notes_url(self.scope, "header", self.w.d(2), 0))
            self.axe_surface(P, "desktop/notes-page", self.axe_run(page), None)
        with Section(P, "AXE/desktop/free-text-editor"):
            page = self.page(OREN, "axe-desktop", bypass_csp=True)
            ui.goto(page, self.shifts_url("user"))
            self.ensure_regular(page)
            page.locator(f'th.excel-calendar__header-day[data-date="{self.w.d(2)}"] .cal-annot__edit').first.click()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            self.axe_surface(P, "desktop/free-text-editor", self.axe_run(page), by_person)
            page.keyboard.press("Escape")
        for ctxname, kw in (("desktop", {}), ("touch", dict(PHONE))):
            with Section(P, f"AXE/{ctxname}/chip-details"):
                page = self.page(OREN, f"axe-{ctxname}", bypass_csp=True, **kw)
                ui.goto(page, self.shifts_url("shift"))
                row, day = f"shift-{i.st_morning}", self.w.d(3)
                ui.reveal_row(page, row)
                chip = page.locator(ui.cell_selector(row, day) + " .excel-calendar__assignment").first
                chip.scroll_into_view_if_needed()
                chip.click()
                page.wait_for_selector(".assignment-details, .bottom-sheet--open", timeout=10000)
                ui.observe(page, "() => !!document.querySelector('.assignment-details__title') || !!document.querySelector('.bottom-sheet--open')", ms=8000)
                self.axe_surface(P, f"{ctxname}/chip-details", self.axe_run(page), self.axe_on.get(f"{ctxname}/shifts-by-shift"))
                self.close_all(page)

    def case_axec(self):
        """The control of case AXE: the same six pages, same persona and data, with the switch OFF (what is NOT caused by the notes feature)."""
        self.axe_views_measure(self.axe_off, self.problems["AXEC"], "AXEC")

    def axe_verdict(self):
        """Judge the six pages: a serious / critical node present with the switch ON and absent with it OFF is the notes feature's (fails); one present in both is page chrome that
        pre-dates it (recorded in the evidence under axePreExisting, with whether the pre-notes e02fd55 baseline holds it too).  Desktop is also held to the e02fd55 baseline:
        a serious / critical rule that the baseline lacks, or on more nodes, fails whatever the switch says."""
        P = self.problems["AXE"]
        base = axe_views.violation_map(baselines.load_json(os.path.join(HERE, "baseline", "axe_e02fd55.json"))["data"])
        key = {"shifts-by-shift": "shifts_byshift", "shifts-by-person": "shifts_byperson", "on-call": "oncall"}
        pre, summary = {}, {}
        for tag, on in sorted(self.axe_on.items()):
            off = self.axe_off.get(tag)
            if off is None:
                P.append(f"AXE {tag}: no switch-OFF control measurement")
                continue
            ctxname, kind = tag.split("/")
            was = base.get(f"moladmin_oren/{key.get(kind, kind)}", {}) if ctxname == "desktop" else None
            for rid, v in sorted(on.items()):
                if v["impact"] not in ("serious", "critical"):
                    continue
                with_off = off.get(rid, {}).get("nodes", set())
                added, same = v["nodes"] - with_off, v["nodes"] & with_off
                if added:
                    P.append(f"AXE {tag}: {rid} ({v['impact']}) on {len(added)} node(s) that exist only with the switch ON: {sorted(added)[:3]}")
                if was is not None and (rid not in was or len(v["nodes"]) > was[rid]):
                    P.append(f"AXE {tag}: {rid} ({v['impact']}) on {len(v['nodes'])} node(s), the pre-notes e02fd55 baseline has {was.get(rid, 0)}")
                if same:
                    pre.setdefault(tag, {})[rid] = {"impact": v["impact"], "nodes": len(same), "inE02fd55Baseline": None if was is None else (rid in was and len(v["nodes"]) <= was[rid])}
        for tag, rules in pre.items():
            for rid, info in rules.items():
                summary[rid] = summary.get(rid, 0) + info["nodes"]
        self.ev["axePreExisting"] = pre
        self.ev["axePreExistingByRule"] = summary
        self.ev["axeOffMeasured"] = {t: {r: len(v["nodes"]) for r, v in m.items()} for t, m in sorted(self.axe_off.items())}

    # ---- clean-up ---------------------------------------------------------------------------------------------------------------------
    def remove_fx2_fixtures(self):
        label = self.label
        f = self.fl
        new_tabs = [r["Id"] for r in db.q("SELECT Id FROM ShiftTabs") if r["Id"] not in self.tab_ids_before]
        removed = {"tabs": 0}
        if new_tabs:
            marks = ",".join("?" for _ in new_tabs)
            for t in ("ShiftTabCompanies", "ShiftTabShiftTypes", "UserShiftTabPreferences"):
                db.fixture_write(f"DELETE FROM {t} WHERE TabId IN ({marks})", tuple(new_tabs), label=label)
            removed["tabs"] = db.fixture_write(f"DELETE FROM ShiftTabs WHERE Id IN ({marks})", tuple(new_tabs), label=label)[0]
        removed["chores"] = db.fixture_write("DELETE FROM Chores WHERE Id > ?", (f["Chores"],), label=label)[0]
        # the remembered tab of every user: rows the page views added go, rows they touched get their start values back
        keep = [row["Id"] for row in self.pref_before]
        marks = ",".join("?" for _ in keep) or "NULL"
        removed["tabPreferencesAdded"] = db.fixture_write(f"DELETE FROM UserShiftTabPreferences WHERE Id NOT IN ({marks})", tuple(keep), label=label)[0]
        restored = 0
        for row in self.pref_before:
            restored += db.fixture_write("UPDATE UserShiftTabPreferences SET UserId = ?, MoleculeId = ?, JobTypeId = ?, TabId = ?, UpdatedAt = ? WHERE Id = ?",
                                         (row["UserId"], row["MoleculeId"], row["JobTypeId"], row["TabId"], row["UpdatedAt"], row["Id"]), label=label)[0]
        removed["tabPreferencesRestored"] = restored
        self.ev["cleanupFx2"] = removed
        left = self.remove_b2_fixtures()
        left["tabs"] = len([r for r in db.q("SELECT Id FROM ShiftTabs") if r["Id"] not in self.tab_ids_before])
        left["chores"] = db.count("Chores", "Id > ?", (f["Chores"],))
        return left


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity(__file__))
    ev["engines"] = {"chromium": ctx.browser.version}
    r.initial_switch = r.switch_row()
    ev["initialSwitch"] = r.initial_switch
    before = after = leftovers = None
    timing = {}

    def go(names, on):
        with Section(r.problems["setup"], f"setup/switch-{'on' if on else 'off'}"):
            if r.switch_row() != on:
                r.set_switch(on)
            r.switch_on = on
        for c in names:
            t0 = time.monotonic()
            n0 = (len(r.console_errors), len(r.unexpected), len(r.page_errors), len(r.dialogs))
            with Section(r.problems[c], f"{c}/case"):
                getattr(r, "case_" + c.lower())()
            if c != "SMK":      # the smoke judges its own window; every other case judges only what the page itself raised
                for what, lst, n in (("console error", r.console_errors, n0[0]), ("failed request", r.unexpected, n0[1]), ("page error", r.page_errors, n0[2]), ("native dialog", r.dialogs, n0[3])):
                    if len(lst) > n:
                        r.problems[c].append(f"{c}: {len(lst) - n} {what}(s) during the case: {lst[n:n + 3]}")
            timing[c] = round(time.monotonic() - t0, 1)

    try:
        with Section(r.problems["setup"], "setup"):
            before = db.table_digests(TABLES_FX2)
            r.ev["choreType"] = r.chore_type          # None = the molecule has no chore type: the chore is added typed (no choreTypeId), as test_b_final / golden_scenarios_b do
        go(("FX2a", "FX2b", "FX2c", "FX2d", "RST", "AXE"), True)
        go(("FX2e", "SMK", "AXEC"), False)
        with Section(r.problems["AXE"], "AXE/verdict"):
            r.axe_verdict()
        with Section(r.problems["FX2e"], "FX2e/tab-off"):
            r.case_fx2e_tabs()
    finally:
        ev["timingSeconds"] = timing
        for k in list(r.pages):
            r.drop(*k)
        try:
            if r.initial_switch is not None and r.switch_row() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
        except Exception as ex:  # noqa: BLE001 - recorded: the cleanup must still run
            r.problems["setup"].append(f"the switch was not put back to {r.initial_switch}: {err_text(ex)}")
        try:
            leftovers = r.remove_fx2_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err_text(ex)}
        try:
            r.restore_languages()
        except Exception as ex:  # noqa: BLE001 - recorded
            r.problems["setup"].append(f"the language restore failed: {err_text(ex)}")
        after = db.table_digests(TABLES_FX2)
        ev["finalSwitch"] = r.switch_row()
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    check(r.problems["setup"], not diff, f"setup: the database differs from its start after the cleanup: {json.dumps(diff)[:300]}")
    check(r.problems["setup"], not any(v for v in (leftovers or {}).values() if isinstance(v, int)), f"setup: cleanup left fixtures behind: {leftovers}")
    check(r.problems["setup"], r.switch_row() == r.initial_switch, f"setup: the switch is {r.switch_row()}, it was {r.initial_switch}")
    cases = {c: {"result": "PASS" if not p else "FAIL", "problems": p} for c, p in r.problems.items()}
    ev["cases"] = cases
    ev["consoleErrors"], ev["unexpected"], ev["pageErrors"], ev["dialogs"] = r.console_errors[:30], r.unexpected[:30], r.page_errors[:30], r.dialogs[:30]
    ev["deliberate"] = {f"{k[0]} {k[1]} {k[2]}": n for k, n in r.deliberate.items()}
    ctx.save("evidence", ev)
    problems = [p for ps in r.problems.values() for p in ps]
    summary = ", ".join(f"{c}={v['result']}" for c, v in cases.items())
    assert not problems, f"{len(problems)} problem(s) on build {ctx.cfg.build_sha[:7]} (cases: {summary}):\n  - " + "\n  - ".join(problems[:80])
    return {"build": ctx.cfg.build_sha[:7], "cases": {c: v["result"] for c, v in cases.items()}, "cleanup": leftovers}
