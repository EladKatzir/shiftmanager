"""QA-01 kit (NOT a test: no ``run(ctx)``): the plumbing of ``test_qa01_isolation.py`` - cross-tenant isolation of every annotation surface.

What lives here
* ``Resp`` / ``Actor`` / ``World``: one logged-in browser context per persona, ``fetch`` from inside a ``/My`` page (same-origin cookies + the CSRF header,
  exactly like the app's own JS), the ``/Api/Calendar`` rate limit (60 per user per minute: ``Actor.room`` keeps the trailing minute at or below ``RATE_SOFT``),
  and an interleaving runner (``run_queues``) that serves every persona's queue round-robin so the buckets refill while the others work.
* The second tenant (Project 2) comes from ``fixtures/make_second_tenant.py``; ``ensure_p2_calendar`` adds what an annotation calendar needs there
  (a job type of its area through the admin UI as ``owner2@test`` and a custom shift type made by the Project-2 manager): without a job type the
  Project-2 Shifts calendar does not exist and every Project-2 Shifts probe would be a trivial 404 ("no such calendar"), proving nothing about the Project bound.
* ``Victim`` = the data of one tenant (cells, ids, drafts, legacy rows, chips) written through the app's OWN endpoints; ``build_probes`` turns a victim
  into the probe list (surface x scope x id) run against it; every probe is also run by the victim's own writer as a CONTROL: a probe the owner cannot
  use (not 2xx) proves nothing when a stranger gets 404, so it is reported as UNPROVEN.
* Markers: every fixture text carries ``QA01`` + a tenant tag; every attack text carries ``QA01ATK``.  A response to a stranger that holds a victim marker
  (or the tenant's names) is a leak whatever its status.

Nothing here prints or stores a password: the login password comes from ``SM_TEST_PWD`` inside ``ui.login``.
"""
import collections
import datetime
import json
import re
import time

import common
import db
import scn
import ui

FLAG = "FF_CALENDAR_ANNOTATIONS"
API = "/Api/Calendar/Annotations/"
RATE_SOFT = 46                     # the trailing minute holds at most this many of OUR /Api/Calendar requests (the app limit is 60)
ATTACK = "QA01ATK"
OK_WRITE = (200, 201, 204)

# the personas of the isolation table: the BV-11 matrix, the Owner, the two directors, the two molecule admins and the employees
P1_ALIASES = ["moladmin_oren", "areaadmin", "assigner_oren", "dir_alhut", "emp_tz_text", "group1", "mgr_alhut_tz", "mil1", "nogrants",
              "trainee_alhut", "deptlead_tz", "owner2", "kabar_tzafona", "kabar_hir", "moladmin_ella", "emp_hit_alhut", "emp_tz_alhut",
              "alhut1_tzafona"]
P2_ALIAS = "bv2_manager"

# --------------------------------------------------------------------------------------------------------------- the wire
_FETCH_JS = r"""async ([method, url, body, limit]) => {
  const h = { 'X-Requested-With': 'XMLHttpRequest' };
  const init = { method, credentials: 'same-origin', headers: h };
  if (method !== 'GET') {
    h['Content-Type'] = 'application/json';
    const tok = document.querySelector('input[name="__RequestVerificationToken"]');
    if (tok) h['RequestVerificationToken'] = tok.value;
    init.body = JSON.stringify(body);
  }
  const r = await fetch(url, init);
  const t = await r.text();
  const u = new URL(r.url);
  return { status: r.status, ct: r.headers.get('content-type') || '', cc: r.headers.get('cache-control') || '', path: u.pathname + u.search,
           redirected: r.redirected, text: t.slice(0, limit), len: t.length };
}"""

HUB_JS = r"""async (groups) => {
  window.__qaEvents = [];
  const conn = new signalR.HubConnectionBuilder().withUrl('/hubs/calendar').build();
  ['ShiftsUpdated','ChoreChanged','AssignmentChanged','TextEntryChanged','OnCallChanged','NoteChanged','DayNoteChanged','CapacityChanged',
   'AnnotationChanged','AnnotationsBulkChanged'].forEach(ev =>
     conn.on(ev, (...args) => window.__qaEvents.push({ev, args: JSON.stringify(args).slice(0, 400)})));
  await conn.start();
  for (const g of groups) { try { await conn.invoke('JoinCalendarGroup', g); } catch (e) { window.__qaEvents.push({ev: 'joinError', g, e: String(e).slice(0, 200)}); } }
  window.__qaConn = conn;
  return conn.state;
}"""


class Resp:
    """One HTTP answer as the page's fetch saw it."""
    __slots__ = ("status", "ct", "cc", "path", "redirected", "text", "len", "_json", "_parsed")

    def __init__(self, raw):
        self.status, self.ct, self.cc = raw["status"], raw["ct"], raw["cc"]
        self.path, self.redirected = raw["path"], raw["redirected"]
        self.text, self.len = raw["text"], raw["len"]
        self._json, self._parsed = None, False

    @property
    def json(self):
        if not self._parsed:
            self._parsed = True
            try:
                self._json = json.loads(self.text)
            except ValueError:
                self._json = None
        return self._json

    @property
    def denied_page(self):
        """A page request answered by the app's own refusal page (the fetch followed the redirect)."""
        return self.redirected and any(p in self.path for p in ("/AccessDenied", "/Auth/Login"))

    @property
    def refused(self):
        return self.status in (400, 401, 403, 404) or self.denied_page

    def brief(self, snippet=140):
        out = {"status": self.status, "len": self.len}
        if self.denied_page:
            out["redirectedTo"] = self.path.split("?")[0]
        if self.ct:
            out["ct"] = self.ct.split(";")[0]
        if self.text and self.status != 404:
            out["head"] = common.redact(self.text[:snippet])
        return out


class Actor:
    """A persona: a logged-in context parked on ``/My`` (never reloads itself) and its rate-limit ledger."""

    def __init__(self, world, alias, email, project):
        self.world, self.alias, self.email, self.project = world, alias, email, project
        self.ctx = self.page = None
        self.hits = collections.deque()
        self.calls = 0
        self.paced = 0.0

    def open(self):
        if self.alias == P2_ALIAS:
            from fixtures import make_second_tenant
            self.ctx, self.page = make_second_tenant.login_manager(self.world.browser)
        else:
            self.ctx, self.page = ui.open_persona(self.world.browser, self.alias)
        self.world.ctx.track(self.ctx)
        self.park()
        return self

    def park(self):
        if ui.path_of(self.page.url) != "/My":
            ui.goto(self.page, "/My", expect_ok=False)

    def room(self, need=1):
        now = time.monotonic()
        while self.hits and now - self.hits[0] > 61:
            self.hits.popleft()
        return len(self.hits) + need <= RATE_SOFT

    def call(self, method, url, body=None, limit=60000):
        if not self.room(1):
            t0 = time.monotonic()
            db.wait_for(lambda: self.room(1), timeout=90.0, interval=0.5, what=f"rate-limit room for {self.alias}")
            self.paced += time.monotonic() - t0
        self.hits.append(time.monotonic())
        self.calls += 1
        return Resp(self.page.evaluate(_FETCH_JS, [method, url, body, limit]))

    def get(self, url, limit=60000):
        return self.call("GET", url, None, limit)

    def post(self, url, body):
        return self.call("POST", url, body)


class World:
    """Everything one run shares: the browser, the window, the ids, the actors and the ledger of rows the run created."""

    def __init__(self, ctx):
        self.ctx, self.browser = ctx, ctx.browser
        self.w = db.clean_window(weeks=2)
        self.ids = scn.Ids()
        self.t2 = {}
        self.jt2 = None
        self.st2 = None
        self.actors = {}
        self.created = collections.defaultdict(list)        # table -> [row ids] the run created and must remove
        self.floors = {}
        self.notes = []

    # ---- ledger ------------------------------------------------------------------------------------------------------
    def snapshot_floors(self, tables):
        for t in tables:
            self.floors[t] = db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {t}") or 0

    def actor(self, alias):
        return self.actors[alias]

    def open_actors(self, aliases):
        for alias in aliases:
            if alias in self.actors:
                continue
            email = common.SECOND_TENANT_EMAIL if alias == P2_ALIAS else common.persona_email(alias)
            project = 2 if alias == P2_ALIAS else 1
            self.actors[alias] = Actor(self, alias, email, project).open()

    # ---- the second tenant's calendar ------------------------------------------------------------------------------
    def ensure_p2_calendar(self):
        """A job type in the Project-2 area (admin UI, as owner2) and a custom shift type in the Project-2 molecule (made by its manager)."""
        from fixtures import make_second_tenant
        t = make_second_tenant.facts()
        if not t:
            raise common.ConfigError("the second tenant does not exist: run fixtures/make_second_tenant.py first")
        self.t2 = t
        jt = db.scalar("SELECT Id FROM JobTypes WHERE AreaId = ? AND MoleculeId IS NULL AND IsActive = 1 ORDER BY Id LIMIT 1", (t["areaId"],))
        created = {}
        if not jt:
            ctx, page = ui.open_persona(self.browser, common.OWNER_PERSONA)
            try:
                ui.goto(page, "/Admin/Organization/JobTypes")
                form = "form[action*=Create]"
                page.select_option(form + " [name=SelectedAreaId]", value=str(t["areaId"]))
                page.fill(form + " [name=JobTypeName]", "bv2jt")
                page.fill(form + " [name=JobTypeDisplayName]", "BV2 JobType")
                with page.expect_navigation(wait_until="domcontentloaded"):
                    page.locator(form + " button[type=submit]").first.click()
            finally:
                ctx.close()
            jt = db.scalar("SELECT Id FROM JobTypes WHERE AreaId = ? AND MoleculeId IS NULL AND IsActive = 1 ORDER BY Id LIMIT 1", (t["areaId"],))
            created["jobType"] = jt
        if not jt:
            raise RuntimeError("the Project-2 job type was not created through the admin page")
        self.jt2 = jt
        st = db.scalar("SELECT Id FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId = ?", (t["moleculeId"], jt))
        if not st:
            mgr = self.actor(P2_ALIAS)
            r = mgr.post("/Calendar/Table?handler=CreateCustomShiftType",
                         {"name": "BV2 Shift", "startTime": "08:00", "endTime": "16:00", "moleculeId": t["moleculeId"], "jobTypeId": jt})
            if r.status != 200 or not (r.json or {}).get("success"):
                raise RuntimeError(f"the Project-2 manager could not create a shift type: HTTP {r.status} {r.brief()}")
            st = r.json["shiftTypeId"]
            created["shiftType"] = st
        self.st2 = st
        return {"jobTypeId": jt, "shiftTypeId": st, **created}


# --------------------------------------------------------------------------------------------------------------- the runner
def run_queues(actors_queues, hold=None):
    """Serve every actor's queue (callables) round-robin, an actor only while it has rate-limit room, so a persona that is out of tokens
    never blocks the others.  ``actors_queues`` = ``{Actor: deque([callable, ...])}``.  Returns the number of tasks run."""
    done = 0
    pending = {a: collections.deque(q) for a, q in actors_queues.items() if q}
    while pending:
        progressed = False
        for actor in list(pending):
            q = pending[actor]
            burst = 0
            while q and actor.room(1) and burst < 12:
                q.popleft()()
                done += 1
                burst += 1
                progressed = True
            if not q:
                del pending[actor]
        if pending and not progressed:
            db.wait_for(lambda: any(a.room(1) for a in pending), timeout=90.0, interval=0.5, what="rate-limit room for any persona")
    return done


# --------------------------------------------------------------------------------------------------------------- victims
class Cell:
    __slots__ = ("scope", "kind", "date", "target")

    def __init__(self, scope, kind, date, target):
        self.scope, self.kind, self.date, self.target = scope, kind, date, target

    def q(self, **extra):
        from urllib.parse import urlencode
        return urlencode({"scope": self.scope, "kind": self.kind, "date": self.date, "target": self.target, **extra})

    def body(self, **extra):
        return {"scope": self.scope, "kind": self.kind, "date": self.date, "target": self.target, **extra}

    def __repr__(self):
        return f"{self.scope}/{self.kind}/{self.date}/{self.target}"


class Victim:
    """The data of one tenant: what a stranger must not reach."""

    def __init__(self, key, project, tag, writer_alias, names_re):
        self.key, self.project, self.tag, self.writer_alias = key, project, tag, writer_alias
        self.leak_re = re.compile(names_re)
        self.scopes = {}        # 'shifts' | 'shifts_tab' | 'chores' | 'onduty' | 'overview' -> scope key
        self.cells = {}         # name -> Cell
        self.ft = {}            # cell name -> CalendarFreeTexts.Id
        self.notes = {}         # cell name -> noteId
        self.draft = {}         # session, changeFt, changeNote, inactive
        self.legacy = {}        # 'A' | 'B' | 'C' -> (id, scope)
        self.chips = {}         # 'shift' | 'chore' | 'duty' -> id ; 'overlay_*' -> (type, scope, user, date)
        self.ids = {}           # free ids (desk, molecule, area, jobType, subject user ...)
        self.range = ("", "")
        self.notify_token = None
        self.writers = {}       # scope kind -> alias that wrote (and so can control) that scope

    def controller(self, scope_kind):
        """The persona that wrote (and so can control) the calendar of ``scope_kind``."""
        return self.writers.get(scope_kind, self.writer_alias)

    def controllers(self):
        return {self.writer_alias, *self.writers.values()}

    def leaks(self, text):
        return [m.group(0) for m in self.leak_re.finditer(text or "")][:3]
