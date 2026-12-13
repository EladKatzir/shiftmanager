"""CH-B kit (NOT a test: no ``run(ctx)``): the shared plumbing of ``test_ch_chores.py`` - the browser proof of CH-01 (Chores annotation entry points,
C17 filter rule, R93 molecule) and CH-02 (Chores refreshes in place through ``CalendarEditGuard`` instead of reloading).

It reuses ``ui04_kit.Base`` (personas / pages with every console error, page error, native dialog and failed response recorded, the rate-limit
pacing, the switch and its restore, the language restore) and adds what the Chores proof needs: the in-page probes, a Playwright-level request
recorder (``Net``), a route that can pass / hold / fail the grid fetch (``PageFetchRoute``), and the PEER EVENT.

The peer event.  In the product a ``ChoreChanged`` realtime event is sent by exactly one writer: a Draft Mode COMMIT on Chores
(``DraftChoreService`` -> ``chores-{molecule}`` group).  ``QuickAddChore`` / ``DeleteChore`` publish nothing.  So the peer of this test is a real
second session (``assigner_oren``, parked on the reload-free Shifts page) that enters a Chores draft, stages one chore and commits it
(``EnterChoreDraft`` -> ``DraftChoreStage`` -> ``CommitChoreDraft``, the app's own handlers); the commit response names the group it notified.

Messages hold ASCII only (the console is not UTF-8).
"""
from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import db
import ui
from probe_kit import check
from ui04_kit import Base

CH_CASES = ("setup", "CH01", "C17on", "R93on", "CH02a", "CH02b", "CH02c", "CH02d", "CH02e", "CH02f", "CH02g", "C17off", "R93off", "CH02h")
AUTO_ALLOW = {"alhut1_tzafona": (404,), "emp_tz_text": (404,)}   # GET Annotations/Cell of a colleague's cell answers 404 (the composer still opens): seen, recorded, not a failure of CH-01
OFF_403 = ("mil1", "group1")                                     # switch OFF, switched member: the legacy refresh's GetChoresData answers 403 (review-CH-01 I-1 / C35): recorded
PEER = "assigner_oren"                  # AssignChores area-wide, Assigner template; never the page under test
ENTER, STAGE, COMMIT = ("/Calendar/Chores?handler=" + h for h in ("EnterChoreDraft", "DraftChoreStage", "CommitChoreDraft"))

# --------------------------------------------------------------------------------------------------------------- probes
# What is open on the page right now: the Free Text editor, the notes panel / composer / full page, a bottom sheet, the legacy note modal, a Quick Entry
# input, the assignment-details popover, and the toasts.
STATE_JS = r"""() => {
  const vis = e => { const r = e.getBoundingClientRect(); const cs = getComputedStyle(e); return r.width > 0 && r.height > 0 && cs.visibility !== 'hidden' && cs.display !== 'none'; };
  const ed = Array.from(document.querySelectorAll('.cal-ft-editor')).filter(vis)[0] || null;
  const aside = document.getElementById('calCellNotesAside');
  const composer = document.getElementById('calNoteText');
  const qe = document.querySelector('input.quick-entry-input');
  return { path: location.pathname + location.search,
    editor: ed ? { fullscreen: ed.classList.contains('cal-ft-editor--fullscreen'), value: (ed.querySelector('.cal-ft-editor__input') || {}).value,
                   where: ((ed.querySelector('.cal-ft-editor__where') || {}).textContent || '').trim() } : null,
    aside: !!aside && !aside.hidden, composer: !!composer && vis(composer), notesPage: !!document.getElementById('calNotesPageRoot'),
    sheets: Array.from(document.querySelectorAll('.bottom-sheet--open')).map(s => s.id || s.className),
    toasts: Array.from(document.querySelectorAll('.toast')).map(t => (t.textContent || '').replace(/Dismiss\d*$/, '').replace(/\s+/g, ' ').trim().slice(0, 140)),
    noteModal: !!document.querySelector('#noteModal.is-open'), qe: !!qe, qeValue: qe ? qe.value : null, details: !!document.querySelector('.assignment-details') };
}"""
ANY_OPEN_JS = "() => { const s = (" + STATE_JS + ")(); return !!(s.editor || s.aside || s.composer || s.notesPage || s.sheets.length || s.noteModal || s.qe || s.details); }"
NONE_OPEN_JS = "() => !(" + ANY_OPEN_JS + ")()"
# the in-page counter: ``evt`` = calls of the page's refreshCalendarData (what a ChoreChanged event / a focus refresh runs).  The requests themselves are counted
# outside the page by ``Net``.  Installed once per document (a reload loses it: that IS a finding).
WATCH_JS = r"""() => { if (window.__ch) return true; const st = window.__ch = { evt: 0 };
  const orc = window.refreshCalendarData;
  if (typeof orc === 'function') window.refreshCalendarData = function () { st.evt++; return orc.apply(this, arguments); };
  return typeof orc === 'function'; }"""
COUNTS_JS = "() => window.__ch ? { evt: window.__ch.evt } : null"
DOC_JS = "() => ({ origin: performance.timeOrigin, nav: performance.getEntriesByType('navigation')[0].type })"
CHIP_JS = r"""(a) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + a.row + '"][data-date="' + a.date + '"]'); return !!c && c.textContent.indexOf(a.title) >= 0; }"""
GUARD_DEFERRED_JS = "() => !!(window.CalendarEditGuard && window.CalendarEditGuard.hasDeferred && window.CalendarEditGuard.hasDeferred())"
ROWS_JS = r"""() => Array.from(document.querySelectorAll('tbody tr[data-row-id]')).map(t => ({ id: t.getAttribute('data-row-id'), lazy: t.classList.contains('calendar-lazy-hidden'),
  writable: t.getAttribute('data-anchor-writable') }))"""
MODES_JS = r"""() => { const m = window.CalendarModes; return { options: Array.from(document.querySelectorAll('[data-calendar-mode-option]')).map(o => o.getAttribute('data-calendar-mode-option')),
  eff: m ? m.effective() : null, qeActive: window.quickEntryActive === true }; }"""
MOLECULE_JS = r"""() => { const sel = document.getElementById('moleculeSelect'); const g = document.querySelector('.excel-calendar');
  const j = document.querySelector('[data-justice-molecule-id]');
  const rt = window.CalendarRealtime && window.CalendarRealtime.getStatus ? window.CalendarRealtime.getStatus() : null;
  return { path: location.pathname, molecule: sel ? sel.value : null, options: sel ? Array.from(sel.options).map(o => o.value) : null,
    justice: j ? j.getAttribute('data-justice-molecule-id') : null, scope: g ? g.getAttribute('data-annotation-scope') : null,
    rows: Array.from(document.querySelectorAll('tbody tr[data-row-id]')).map(t => t.getAttribute('data-row-id')),
    group: rt ? rt.currentGroup : null, connection: rt ? rt.connectionState : null }; }"""


class Net:
    """Playwright-level record of what a page asked for (independent of the in-page counters): ``grid`` = a GET fetch / xhr of the page's own URL (the
    in-place refresh), ``chdata`` = GetChoresData, ``doc`` = a document request, ``write`` = a non-GET that is not telemetry; main-frame navigations are counted."""

    NOISE = ("Telemetry", "/hubs/", "GetBusyStates", "SessionStatus")

    def __init__(self, page):
        self.page = page
        self.url = page.url.split("#")[0]
        self.reqs = []
        self.navs = 0
        page.on("request", self._on_request)
        page.on("framenavigated", self._on_nav)

    def _on_request(self, req):
        url = req.url
        if any(n in url for n in self.NOISE):
            return
        path = url.replace(ui.base(), "")
        if req.resource_type == "document":
            kind = "doc"
        elif req.method == "GET" and req.resource_type in ("fetch", "xhr") and url.split("#")[0] == self.page.url.split("#")[0]:   # the page's CURRENT url: opening the notes panel may rewrite it (deep link)
            kind = "grid"
        elif "GetChoresData" in url:
            kind = "chdata"
        elif req.method != "GET":
            kind = "write"
        else:
            return
        self.reqs.append((kind, req.method, path[:120]))

    def _on_nav(self, frame):
        if frame == self.page.main_frame:
            self.navs += 1

    def count(self, kind):
        return sum(1 for r in self.reqs if r[0] == kind)

    def writes(self):
        return [r[1:] for r in self.reqs if r[0] == "write"]

    def mark(self):
        """Snapshot to diff against: ``(grid, chdata, doc, navs, len(reqs))``."""
        return (self.count("grid"), self.count("chdata"), self.count("doc"), self.navs, len(self.reqs))

    def since(self, mark):
        return {"grid": self.count("grid") - mark[0], "chdata": self.count("chdata") - mark[1], "doc": self.count("doc") - mark[2], "navs": self.navs - mark[3]}


class PageFetchRoute:
    """A route on the fetch / xhr GET of the page's OWN URL (the in-place grid refresh): ``mode`` = ``pass`` | ``hold`` (kept pending in ``held``) | ``abort`` |
    ``500``.  Document requests (a reload) are always passed.  The handler never blocks (only ``continue_`` / ``abort`` / ``fulfill``)."""

    def __init__(self, page):
        self.page = page
        self.url = page.url.split("#")[0]
        self.mode = "pass"
        self.held = []
        self.seen = 0
        self._matcher = lambda url: url.split("#")[0] == self.page.url.split("#")[0]      # the page's CURRENT url (an open panel may rewrite it)
        self._handler = self._handle
        page.route(self._matcher, self._handler)

    def _handle(self, route):
        req = route.request
        if req.method != "GET" or req.resource_type not in ("fetch", "xhr"):
            route.continue_()
            return
        self.seen += 1
        if self.mode == "abort":
            route.abort("aborted")
        elif self.mode == "500":
            route.fulfill(status=500, content_type="text/plain", body="QA forced failure")
        elif self.mode == "hold":
            self.held.append(route)
        else:
            route.continue_()

    def release(self, how="continue"):
        """Let the held fetches through (``continue``) or fail them (``abort``); -> how many were held."""
        held, self.held = self.held, []
        for route in held:
            if how == "abort":
                route.abort("aborted")
            else:
                route.continue_()
        return len(held)

    def close(self):
        self.mode = "pass"
        self.release()
        try:
            self.page.unroute(self._matcher, self._handler)
        except PlaywrightError:
            pass


class ChBase(Base):
    """``ui04_kit.Base`` + the Chores pieces.  ``problems`` is keyed by ``CH_CASES``."""

    def __init__(self, ctx):
        super().__init__(ctx)
        self.problems = {c: [] for c in CH_CASES}
        self.label = db.qa_label("chb")
        self.nets = {}                            # id(page) -> Net
        self.titles = []                          # peer chore titles (all carry the label)
        self.peers = []                           # evidence of every peer event
        self.sess_floor = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM DraftSessions") or 0
        self.cell_floor = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM DraftChoreCells") or 0
        self.pref_floor = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM UserCalendarModePreferences") or 0
        self.pref_before = db.q("SELECT Id, Mode, UpdatedAt FROM UserCalendarModePreferences")
        self.own = f"user-{self.ids.subject}"                 # the row of alhut1_tzafona (DoesChores): the only row he may write
        self.coll = None                                      # a colleague's row, found on the first page that shows rows
        self.pool = []                                        # rows the peer events assign to (never own / coll)
        self.ev.update({"label": self.label, "peers": self.peers, "limits": [], "deferred": []})

    # ---- urls / pages -------------------------------------------------------------------------------------------------
    def chores_url(self, start=None, mol=None):
        """The Chores page of the clean week; ``mol`` None = Oren's molecule, 0 = NO MoleculeId (the page picks the active desk's molecule: R93)."""
        url = f"/Calendar/Chores?Start={start or self.w.d(0)}"
        return url if mol == 0 else url + f"&MoleculeId={mol or self.ids.mol}"

    def open_chores(self, persona, key, start=None, mol=None, culture=None, regular=True, realtime=True, **ctx_kw):
        """The persona's Chores page on a fresh load: realtime joined, the in-page counters installed, the Playwright recorder attached (once per page),
        and (switch ON) the mode put back to Regular - a mode picked by an earlier case is a stored preference."""
        page = self.page(persona, key, culture=culture, **ctx_kw)
        self.pace(persona, 8)
        ui.goto(page, self.chores_url(start, mol))
        if realtime:
            ui.wait_realtime(page)
        if id(page) not in self.nets:
            self.nets[id(page)] = Net(page)
        net = self.nets[id(page)]
        net.url = page.url.split("#")[0]
        if not page.evaluate(WATCH_JS):
            raise AssertionError("window.refreshCalendarData is not a function on the Chores page: the event counter cannot be installed")
        if not self.pool and mol is None and persona in ("moladmin_oren", "assigner_oren", "alhut1_tzafona", "emp_tz_text"):
            rows = [r for r in self.visible_row_ids(page) if r.startswith("user-")]
            self.coll = next((r for r in rows if r != self.own), None)
            self.pool = [r for r in rows if r not in (self.own, self.coll)][:8]
        extra = set(AUTO_ALLOW.get(persona, ()))
        if not self.switch_on and persona in OFF_403:
            extra.add(403)
        if extra:
            self.allowed.setdefault(id(page), set()).update(extra)            # deliberate, counted in the evidence (deliberateFailures)
        if regular and self.switch_on:
            self.ensure_regular(page)
        return page, net

    def ensure_regular(self, page):
        if page.evaluate("() => !!window.CalendarModes && window.CalendarModes.effective() !== 'regular'"):
            self.select_mode(page, "regular")

    def select_mode(self, page, mode):
        page.locator(f'[data-calendar-mode-option="{mode}"]').click()
        page.wait_for_function("(m) => window.CalendarModes && window.CalendarModes.effective() === m", arg=mode)
        if mode == "quickEntry":
            page.wait_for_function("() => window.quickEntryActive === true")

    def drop(self, persona, key):
        k = (persona, key)
        if k in self.pages:
            self.nets.pop(id(self.pages[k][1]), None)
        self.drop_page(persona, key)

    def state(self, page):
        return page.evaluate(STATE_JS)

    def close_all(self, page, tries=5):
        """Escape (a clean input / editor / panel closes at once) until nothing of the annotation layer is open; a bottom sheet is closed by its button."""
        for _ in range(tries):
            if not page.evaluate(ANY_OPEN_JS):
                return True
            if page.evaluate("() => !!document.querySelector('.bottom-sheet--open')"):
                page.evaluate("() => { const s = document.querySelector('.bottom-sheet--open'); const c = s && (s.querySelector('.bottom-sheet__close-btn') || s.querySelector('.bottom-sheet__close')); if (c) c.click(); }")
            else:
                page.keyboard.press("Escape")
            ui.observe(page, NONE_OPEN_JS, ms=1200)
        return not page.evaluate(ANY_OPEN_JS)

    def rows(self, page):
        return page.evaluate(ROWS_JS)

    def visible_row_ids(self, page, skip=()):
        return [r["id"] for r in self.rows(page) if not r["lazy"] and r["id"] not in skip]

    # ---- the peer event -------------------------------------------------------------------------------------------------
    def target(self):
        """The next (assignee id, day offset) of a peer event: assignees rotate over the pool, so no two peer chores share a person and a day."""
        k = len(self.peers)
        return int(self.pool[k % len(self.pool)].split("-", 1)[1]), k % 7

    def peer(self, tag, uid=None, day=None):
        """A REAL ChoreChanged event: the peer session commits a one-chore Chores draft (assignee ``uid`` on ``w.d(day)``, both from ``target()`` by default).
        Returns ``{title, row, date, draft, groups}``; raises when the commit did not apply or did not notify the Chores group."""
        i = self.ids
        if uid is None or day is None:
            t_uid, t_day = self.target()
            uid, day = (t_uid if uid is None else uid), (t_day if day is None else day)
        page = self.actor(PEER)
        title = f"{self.label} {tag}"
        date = self.w.d(day)
        enter = ui.api_post(page, ENTER, {"moleculeId": i.mol, "weekStart": self.w.d(0), "weekEnd": self.w.d(6)})
        draft = (enter["json"] or {}).get("draftSessionId")
        if enter["status"] != 200 or not draft:
            raise AssertionError(f"peer {tag}: EnterChoreDraft answered {enter['status']}: {enter['body'][:160]}")
        stage = ui.api_post(page, STAGE, {"draftSessionId": draft, "userId": uid, "date": date, "title": title, "choreTypeId": None})
        if stage["status"] != 200:
            raise AssertionError(f"peer {tag}: DraftChoreStage answered {stage['status']}: {stage['body'][:160]}")
        self.titles.append(title)
        commit = ui.api_post(page, COMMIT, {"draftSessionId": draft})
        j = commit["json"] or {}
        groups = j.get("notifiedGroups") or []
        if commit["status"] != 200 or not j.get("success") or j.get("appliedCount") != 1 or f"chores-{i.mol}" not in groups:
            raise AssertionError(f"peer {tag}: CommitChoreDraft answered {commit['status']} success={j.get('success')} applied={j.get('appliedCount')} groups={groups} "
                                 f"issues={j.get('issues')} skipped={j.get('skipped')}")
        rec = {"title": title, "row": f"user-{uid}", "date": date, "draft": draft, "groups": groups}
        self.peers.append({k: rec[k] for k in ("row", "date", "draft", "groups")} | {"tag": tag})
        return rec

    def wait_chip(self, page, ev, ms=8000):
        """Condition: the chore of the peer event is in the cell's text (a hidden lazy row counts: the DOM holds it)."""
        return ui.observe(page, CHIP_JS, arg={"row": ev["row"], "date": ev["date"], "title": ev["title"]}, ms=ms)

    def wait_event(self, page, origin, n=1, ms=10000):
        """The event reached the page: its refreshCalendarData ran ``n`` time(s) - or the document is a new one (a reload loses the counter)."""
        return ui.observe(page, "([o, n]) => performance.timeOrigin !== o || (window.__ch && window.__ch.evt >= n)", arg=[origin, n], ms=ms)

    def doc(self, page):
        return page.evaluate(DOC_JS)

    def counts(self, page):
        return page.evaluate(COUNTS_JS)

    def idle(self, page, ms=10000):
        return ui.observe(page, "() => " + ui.GRID_REFRESH_IDLE_EXPR, ms=ms)

    # ---- clean-up -----------------------------------------------------------------------------------------------------
    def remove_chb_fixtures(self):
        """Every row this run wrote: the peer chores (by the run label), the draft sessions + their chore cells created after the run started, and the
        mode preferences the run stored.  Children first.  -> the counts of what is left."""
        label = self.label
        out = {}
        out["chores"] = db.fixture_write("DELETE FROM Chores WHERE Title LIKE ?", (f"{label}%",), label=label)[0]
        out["draftCells"] = db.fixture_write("DELETE FROM DraftChoreCells WHERE DraftSessionId > ?", (self.sess_floor,), label=label)[0]
        out["draftSessions"] = db.fixture_write("DELETE FROM DraftSessions WHERE Id > ?", (self.sess_floor,), label=label)[0]
        out["modePreferences"] = db.fixture_write("DELETE FROM UserCalendarModePreferences WHERE Id > ?", (self.pref_floor,), label=label)[0]
        restored = 0
        for row in self.pref_before:                       # a stored mode that existed before the run and was changed by it goes back
            now = db.q("SELECT Mode, UpdatedAt FROM UserCalendarModePreferences WHERE Id = ?", (row["Id"],))
            if now and (now[0]["Mode"], now[0]["UpdatedAt"]) != (row["Mode"], row["UpdatedAt"]):
                db.fixture_write("UPDATE UserCalendarModePreferences SET Mode = ?, UpdatedAt = ? WHERE Id = ?", (row["Mode"], row["UpdatedAt"], row["Id"]), label=label)
                restored += 1
        out["modePreferencesRestored"] = restored
        self.ev["cleanupRemoved"] = out
        base = super().remove_fixtures()
        return {"chores": db.count("Chores", "Title LIKE ?", (f"{label}%",)), "draftSessions": db.count("DraftSessions", "Id > ?", (self.sess_floor,)),
                "draftCells": db.count("DraftChoreCells", "Id > ?", (self.cell_floor,)), "modePreferences": db.count("UserCalendarModePreferences", "Id > ?", (self.pref_floor,)),
                "notes": base.get("notes", 0), "revisions": base.get("revisions", 0)}


def err_text(ex):
    return f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:240]}"


__all__ = ["ChBase", "Net", "PageFetchRoute", "STATE_JS", "ANY_OPEN_JS", "NONE_OPEN_JS", "WATCH_JS", "COUNTS_JS", "DOC_JS", "CHIP_JS", "GUARD_DEFERRED_JS", "MODES_JS",
           "MOLECULE_JS", "ROWS_JS", "CH_CASES", "PEER", "PlaywrightTimeout", "err_text"]
