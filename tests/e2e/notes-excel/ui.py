"""Browser helpers for the isolated notes-excel E2E harness (Playwright, sync API).

Rules this module enforces for every test:

* Waits are CONDITION-based (``wait_for_function``, network/response signals, ``expect_navigation``). There is no
  fixed ``sleep`` / ``wait_for_timeout`` anywhere in the harness.
* The RELOAD RULE: Overview, On-Call and Chores call ``location.reload()`` on live (SignalR) events while the
  annotation switch is off. A test that fires API calls or waits for events there loses its page state.
  => run API calls from the Shifts page (``ACTOR_PAGE``) and wait for live events on ``/My`` (``LISTENER_PAGE``);
  ``api_post`` refuses to run on a reload-prone page and ``ReloadWatch`` counts main-frame navigations.
* Lazy rows hide rows past ~50 until scrolled: use ``reveal_row`` before touching a row by id.
* SearchableSelect only reacts to real UI interaction: use ``search_select`` (click -> type -> option click),
  never ``select_option`` on the hidden native ``<select>``.
* The app CSP blocks CDN scripts: axe-core is injected from ``lib/axe.min.js`` in a context created with
  ``bypass_csp=True`` (``new_context(..., bypass_csp=True)``), never in the normal contexts.
"""
import json
import os
import time
import urllib.error
import urllib.request

from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import host_alerts
from common import persona_email

AXE_PATH = os.path.join(common.HARNESS_DIR, "lib", "axe.min.js")

# --- reload rule ----------------------------------------------------------------------------------------------
RELOAD_PRONE_PAGES = ("/Calendar/Overview", "/Calendar/OnCall", "/Calendar/Chores")
ACTOR_PAGE = "/Calendar/Shifts"   # run API calls from here (never reloads itself on live events)
LISTENER_PAGE = "/My"             # wait for live events here (never reloads itself on live events)


def base():
    return common.load_config().base


def path_of(url):
    """``http://host/p?q#h`` -> ``/p``."""
    rest = url.split("://", 1)[-1]
    rest = rest[rest.find("/"):] if "/" in rest else "/"
    return rest.split("?", 1)[0].split("#", 1)[0]


def is_reload_prone(url_or_path):
    p = path_of(url_or_path) if "://" in url_or_path else url_or_path.split("?", 1)[0]
    return any(p.rstrip("/").lower() == r.lower() for r in RELOAD_PRONE_PAGES)


class ReloadWatch:
    """Counts main-frame navigations after ``arm()`` - proves (or disproves) that a page reloaded itself."""

    def __init__(self, page):
        self.page = page
        self.count = 0
        self._armed = False
        page.on("framenavigated", self._on_nav)

    def _on_nav(self, frame):
        if self._armed and frame == self.page.main_frame:
            self.count += 1

    def arm(self):
        self.count = 0
        self._armed = True

    def assert_none(self, what="the page"):
        if self.count:
            raise AssertionError(f"{what} navigated/reloaded {self.count} time(s) during the watch (reload rule)")


# --- contexts, login, personas -----------------------------------------------------------------------------------
def new_context(browser, **kw):
    """A fresh isolated browser context: 1600x1000 desktop viewport, 15 s default timeout. Inside a ``host_alerts.exclude_disk_alerts()`` scope
    (the baseline producers: ``capture_baselines.py``, the axe and persona baseline tests) it also drops the host's disk-space alerts
    from every page (HX-03, R74); every other test gets the page exactly as the app serves it."""
    kw.setdefault("viewport", {"width": 1600, "height": 1000})
    ctx = browser.new_context(**kw)
    ctx.set_default_timeout(15000)
    host_alerts.install(ctx)       # HX-03: only inside a baseline producer's exclude_disk_alerts() scope; otherwise a no-op
    return ctx


def login(context, persona, password=None):
    """Log ``persona`` (name from ``common.PERSONAS`` or an e-mail) in through the real form; returns the page.

    Fails with a clear message on the first failure - no retry loop.
    """
    email = persona_email(persona)
    pwd = password if password is not None else common.get_password()
    page = context.new_page()
    page.goto(base() + "/Auth/Login", wait_until="domcontentloaded")
    page.fill('input[name="Email"]', email)
    page.fill('input[name="Password"]', pwd)
    # The login form has a JS submit interceptor; submit the form natively.
    with page.expect_navigation(wait_until="domcontentloaded"):
        page.evaluate("() => document.querySelector('form.auth-form').submit()")
    page.wait_for_load_state("networkidle")
    if "/Auth/Login" in page.url:
        msg = page.evaluate("() => { const e = document.querySelector('.alert, .validation-summary-errors, .field-validation-error, [role=alert], .auth-alert__content'); return e ? e.textContent.trim().slice(0, 200) : ''; }")
        raise RuntimeError(f"login failed for {email}: still on {path_of(page.url)}" + (f" ({common.redact(msg)})" if msg else ""))
    return page


def open_persona(browser, persona, **ctx_kw):
    """New context + login for ``persona``. Returns ``(context, page)``."""
    ctx = new_context(browser, **ctx_kw)
    return ctx, login(ctx, persona)


def goto(page, path, expect_ok=True):
    """Navigate to ``path`` (relative to the isolated instance) and wait for network idle. Returns the response."""
    resp = page.goto(base() + path, wait_until="domcontentloaded")
    page.wait_for_load_state("networkidle")
    if expect_ok and (resp is None or resp.status >= 400):
        raise RuntimeError(f"GET {path} -> {resp.status if resp else 'no response'}")
    return resp


def goto_actor_page(page, query=""):
    """Park the page on the Shifts calendar (reload-free) before firing API calls."""
    return goto(page, ACTOR_PAGE + query)


def goto_listener_page(page):
    """Park the page on /My (reload-free) while waiting for live events."""
    return goto(page, LISTENER_PAGE)


# --- condition waits ---------------------------------------------------------------------------------------------
def wait_fn(page, js, arg=None, timeout=15000, polling="raf"):
    """``page.wait_for_function`` with the harness defaults. Returns the JSHandle of the truthy value.

    CAUTION: the predicate must be SYNCHRONOUS. Playwright does not await a returned Promise, so an ``async``
    predicate counts as truthy immediately and the wait returns at once (verified on the installed version).
    For conditions that need ``fetch`` use ``poll_until``.
    """
    return page.wait_for_function(js, arg=arg, timeout=timeout, polling=polling)


def poll_until(page, async_check_js, arg=None, timeout=15000, interval=250):
    """Condition wait for ASYNC conditions (e.g. a ``fetch`` of another page).

    ``async_check_js`` is the SOURCE of an async arrow function ``async (arg) => value``; it is re-run inside the
    page every ``interval`` ms until it returns something truthy (or an object with a truthy ``ok``). The loop runs
    in the page and the wait is a normal synchronous ``wait_for_function`` on its flag - no fixed sleeps in the
    test, and no ``eval`` (the app CSP forbids it; the source is embedded in the function Playwright compiles).
    Returns ``{ok, attempts, last}``; raises ``AssertionError`` on timeout, naming the last observed value.
    """
    start = (
        "(arg) => { const check = " + async_check_js + "; "
        "const st = window.__smPoll = { ok: false, attempts: 0, last: null, error: null, stop: false }; "
        "const tick = async () => { if (st.stop) return; "
        "  try { const r = await check(arg); st.attempts++; st.last = r; "
        "        const ok = (r && typeof r === 'object' && 'ok' in r) ? !!r.ok : !!r; "
        "        if (ok) { st.ok = true; return; } } catch (e) { st.error = String(e); } "
        "  setTimeout(tick, " + str(int(interval)) + "); }; tick(); }"
    )
    page.evaluate(start, arg)
    try:
        page.wait_for_function("() => window.__smPoll && window.__smPoll.ok === true", timeout=timeout)
    except PlaywrightTimeout:
        # The page may have navigated or reloaded while we waited: then window.__smPoll no longer exists and a bare
        # `window.__smPoll.stop = true` would throw a TypeError that hides the real timeout. Guard it and say so.
        state = page.evaluate("() => { const s = window.__smPoll; if (!s) return null; s.stop = true; return s; }")
        if state is None:
            raise AssertionError(
                f"poll_until timed out after {timeout} ms and the page no longer holds the poll state "
                f"(it navigated or reloaded while waiting; now on {path_of(page.url)})") from None
        raise AssertionError(f"poll_until timed out after {timeout} ms; attempts={state['attempts']}, last={state['last']!r}, error={state['error']!r}") from None
    final = page.evaluate("() => { const s = window.__smPoll; if (!s) return null; s.stop = true; return { ok: s.ok, attempts: s.attempts, last: s.last }; }")
    if final is None:
        raise AssertionError(f"poll_until: the condition became true but the page navigated before the result was read (now on {path_of(page.url)})")
    return final


def wait_realtime(page, timeout=20000):
    """Wait until the calendar page's SignalR connection is ``connected`` AND has joined its group (Shifts, Chores, On-Call,
    Overview expose ``window.CalendarRealtime``; Team and /My do not)."""
    page.wait_for_function(
        "() => { const r = window.CalendarRealtime; if (!r || !r.getStatus) return false; const s = r.getStatus(); "
        "return s.connectionState === 'connected' && !!s.currentGroup; }", timeout=timeout)


def observe(page, js, arg=None, ms=4000):
    """Bounded OBSERVATION of something that may never happen: ``True`` as soon as ``js`` (a synchronous predicate source)
    is truthy, ``False`` when the deadline passes first. It is a condition wait with a deadline, not a sleep: a positive
    result returns immediately; only a confirmed absence costs the full ``ms``. Use it for "does NOT propagate" checks,
    after proving the connection is live (``wait_realtime``)."""
    try:
        page.wait_for_function(js, arg=arg, timeout=ms, polling="raf")
        return True
    except PlaywrightTimeout:
        return False


def doc_origin(page):
    """Identity of the current document (``performance.timeOrigin``): changes whenever the page loads or reloads."""
    return page.evaluate("() => performance.timeOrigin")


def wait_new_document(page, origin, timeout=15000):
    """Wait (condition) until the page has loaded a NEW document since ``origin = doc_origin(page)`` and is idle.
    For handlers that finish with ``location.reload()`` (Overview save, live events on Overview / On-Call / Chores)."""
    page.wait_for_function("(o) => performance.timeOrigin !== o", arg=origin, timeout=timeout)
    page.wait_for_load_state("networkidle", timeout=timeout)


def wait_response(page, url_part, method=None, status=None, timeout=15000):
    """Context manager from ``page.expect_response`` for a response whose URL contains ``url_part``."""
    def _match(r):
        if url_part not in r.url:
            return False
        if method and r.request.method != method:
            return False
        if status and r.status != status:
            return False
        return True
    return page.expect_response(_match, timeout=timeout)


def wait_idle(page, timeout=15000):
    page.wait_for_load_state("networkidle", timeout=timeout)


# --- the calendar's in-place grid refresh -----------------------------------------------------------------------
# A save made on a calendar page ends with ``triggerCalendarRefresh()`` (wwwroot/js/calendar-inline-edit.js): ``fetch(location.href)`` (a GET
# of the page's own URL, resource type ``fetch``) and a swap of the whole ``.excel-calendar``. ``_refreshInFlight`` / ``_refreshPending``
# (global ``let``s of that classic script) are true while a refresh runs / a trailing one is queued. The save itself draws nothing, so a
# probe that reads a cell right after a save races that swap (HX-02: bv06 part 3).
GRID_REFRESH_IDLE_EXPR = ("(typeof _refreshInFlight === 'boolean' && typeof _refreshPending === 'boolean' "
                          "&& !_refreshInFlight && !_refreshPending)")


class GridRefreshHold:
    """Holds the grid refresh of a calendar page back until ``release()``: a probe reads the grid exactly as it was BEFORE the
    refresh of its own save is drawn (one deterministic state) instead of racing the swap.

    Inside ``with GridRefreshHold(page) as hold:`` every ``fetch`` GET of the page's own URL stays pending in a Playwright route; the
    page's navigations are ``document`` requests and are never held. Nothing is drawn while it is held, however slow the reads are.
    ``hold.release()`` lets the held requests (and every later one) through; wait for the DRAWN state with a condition, e.g. the cell's
    new chip together with ``GRID_REFRESH_IDLE_EXPR`` (no refresh in flight, none queued). Leaving the block releases what is still held
    and removes the route. The handler never blocks (``continue_()`` is its only Playwright call), see the ``NetLog`` note on the
    sync dispatcher."""

    def __init__(self, page):
        self.page = page
        self.url = page.url.split("#")[0]
        self.held = []
        self.released = False
        self._matcher = lambda url: url.split("#")[0] == self.url      # one object each: ``unroute`` must be given the very ones ``route`` got
        self._handler = self._handle

    def _handle(self, route):
        req = route.request
        if self.released or req.method != "GET" or req.resource_type not in ("fetch", "xhr"):
            route.continue_()
            return
        self.held.append(route)

    def __enter__(self):
        self.page.route(self._matcher, self._handler)
        return self

    def release(self):
        """Let the held refresh requests (and all later ones) through; returns how many were held."""
        self.released = True
        held, self.held = self.held, []
        for route in held:
            route.continue_()
        return len(held)

    def __exit__(self, *exc):
        try:
            self.release()
        finally:
            self.page.unroute(self._matcher, self._handler)


# --- screenshots / evidence ------------------------------------------------------------------------------------
def shot(page, name, full=False):
    path = os.path.join(common.evid_dir(), name + ".png")
    page.screenshot(path=path, full_page=full)
    return path


# --- network log (ported from the research helpers) -----------------------------------------------------------
class NetLog:
    """Records non-GET requests (and calendar GETs) with request bodies and response STATUSES - redacted - for evidence.

    Response BODIES are deliberately not recorded. Reading one needs a blocking Playwright call: inside the ``response`` handler
    that re-enters the sync dispatcher and makes a concurrent ``page.expect_response(...)`` miss the very response it waits for
    (found while porting BV-06: a 400 from ``/Api/TimeOffRequest/{id}?handler=Cancel`` never reached ``expect_response``), and
    called later from the test's thread ``Response.text()`` can block indefinitely for a response whose page has moved on (the
    same scenario hung for minutes). ``api_post`` returns its bodies; use ``page.expect_response`` when a test needs one."""

    def __init__(self, page, label=""):
        self.label = label
        self.entries = []
        self._base = base()
        page.on("request", self._on_request)
        page.on("response", self._on_response)

    def _interesting(self, url):
        return ("/Api/" in url or "/Calendar/" in url or "handler=" in url) and not url.endswith(
            (".js", ".css", ".png", ".svg", ".woff2"))

    def _on_request(self, req):
        if req.method != "GET" and self._interesting(req.url):
            self.entries.append({"t": time.time(), "dir": "req", "method": req.method,
                                 "url": req.url.replace(self._base, ""), "body": common.redact(req.post_data)})

    def _on_response(self, resp):
        req = resp.request
        if req.method != "GET" and self._interesting(req.url):
            self.entries.append({"t": time.time(), "dir": "resp", "method": req.method,
                                 "url": req.url.replace(self._base, ""), "status": resp.status})

    def dump(self):
        return [{k: v for k, v in e.items() if k != "t"} for e in self.entries]

    def clear(self):
        self.entries.clear()


# --- API calls from inside the page (same-origin cookies + CSRF header, like the app's own JS) ------------------
EVIDENCE_BODY_LIMIT = 1500  # characters of the response body kept in the evidence copy (``res["body"]``)

_API_POST_JS = """async ([url, body]) => {
  const h = { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' };
  const tok = document.querySelector('input[name="__RequestVerificationToken"]');
  if (tok) h['RequestVerificationToken'] = tok.value;
  const r = await fetch(url, { method: 'POST', headers: h, credentials: 'same-origin', body: JSON.stringify(body) });
  return { status: r.status, text: await r.text() };
}"""


def parse_api_response(status, text):
    """Turn a raw HTTP response (status, full body text) into the result dict ``api_post`` returns.

    The body is parsed in FULL; only the evidence copy is cut. Keys:
      * ``status``    HTTP status;
      * ``json``      the parsed body, or ``None`` when it is not valid JSON (see ``jsonError``);
      * ``jsonError`` ``None`` when ``json`` is set, else why the body did not parse (empty / parser message);
      * ``body``      the REDACTED body, cut to at most ``EVIDENCE_BODY_LIMIT`` characters (evidence only - never parse it);
      * ``truncated`` ``True`` when the evidence copy ``body`` was CUT, i.e. the redacted text was longer than
        ``EVIDENCE_BODY_LIMIT``. It says nothing about ``json`` (always parsed from the complete text);
      * ``bodyLength`` the RAW response length in characters, before redaction. Redaction may replace secrets by a
        shorter placeholder, so ``bodyLength`` can exceed ``len(body)`` even when ``truncated`` is ``False``.
    """
    res = {"status": status, "json": None, "jsonError": None}
    if not text.strip():
        res["jsonError"] = "empty body"
    else:
        try:
            res["json"] = json.loads(text)
        except ValueError as ex:
            res["jsonError"] = str(ex)
    redacted = common.redact(text)
    res["bodyLength"] = len(text)
    res["truncated"] = len(redacted) > EVIDENCE_BODY_LIMIT
    res["body"] = redacted[:EVIDENCE_BODY_LIMIT]
    return res


def api_post(page, url, body, allow_reload_prone=False):
    """POST JSON from inside ``page`` (reload rule: refuses Overview/On-Call/Chores).

    -> ``{status, json, jsonError, body, truncated, bodyLength}`` - see ``parse_api_response``. ``json`` is parsed from the
    complete response, whatever its size.
    """
    if not allow_reload_prone and is_reload_prone(page.url):
        raise RuntimeError(
            f"api_post from {path_of(page.url)}: that page reloads itself on live events (reload rule). "
            f"Use goto_actor_page(page) first - API calls run from {ACTOR_PAGE}.")
    raw = page.evaluate(_API_POST_JS, [url, body])
    return parse_api_response(raw["status"], raw["text"])


# --- lazy rows, cells ----------------------------------------------------------------------------------------------
_VISIBLE_ROWS_JS = """() => Array.from(document.querySelectorAll('tbody tr[data-row-id]')).filter(r => r.style.display !== 'none').length"""

_REVEAL_STEP_JS = """([rowId]) => {
  const tr = document.querySelector('tr[data-row-id="' + CSS.escape(rowId) + '"]');
  if (!tr) return 'missing';
  if (tr.style.display !== 'none') return 'visible';
  // Lazy rows (calendar-lazy-rows.js) reveal batches as the user scrolls toward the sentinel.
  const grid = document.querySelector('.excel-calendar');
  if (grid) grid.scrollTop = grid.scrollHeight;
  window.scrollTo(0, document.body.scrollHeight);
  const s = document.querySelector('.calendar-lazy-sentinel');
  if (s) s.scrollIntoView({ block: 'end' });
  return 'hidden';
}"""

_ROW_REVEALED_JS = """([rowId, seen]) => {
  const tr = document.querySelector('tr[data-row-id="' + CSS.escape(rowId) + '"]');
  if (!tr || tr.style.display !== 'none') return true;
  const now = Array.from(document.querySelectorAll('tbody tr[data-row-id]')).filter(r => r.style.display !== 'none').length;
  return now > seen;
}"""

# calendar-lazy-rows.js reveals a batch of rows from an IntersectionObserver callback, and an observer only calls back when the
# sentinel's intersection CHANGES. When a scroll reaches the sentinel in the frame in which the previous batch moved it, the sentinel
# is "still intersecting": no callback, the reveal stalls with the rest of the rows hidden, and scrolling DOWN again changes nothing
# (HX-02: the Chores page, 110 rows, 2 of 40 page loads stalled at 70 or 90 rows; the old loop then ran all its 40 steps, 2 minutes,
# and returned 'hidden'). Scrolling AWAY (the sentinel leaves the observer's range) and waiting a few animation frames for the
# observer to record that makes the next scroll toward the sentinel a real change again.
_REVEAL_AWAY_JS = """() => { const grid = document.querySelector('.excel-calendar'); if (grid) grid.scrollTop = 0; window.scrollTo(0, 0); window.__smRevealFrames = 0; }"""

_REVEAL_FRAMES_JS = """() => { window.__smRevealFrames = (window.__smRevealFrames || 0) + 1; return window.__smRevealFrames >= 3; }"""


def reveal_row(page, row_id, max_steps=40):
    """Scroll until the lazily-rendered row ``row_id`` is visible. Returns ``'visible'``, ``'missing'`` or ``'hidden'``.

    After each scroll it waits (condition) for either the row to appear or more rows to be revealed. When a scroll reveals
    nothing (the observer stalled, see ``_REVEAL_AWAY_JS``) it scrolls away from the sentinel and waits (condition: 3 animation
    frames, not a sleep) so that the next step re-enters it and the next batch is revealed.
    """
    for _ in range(max_steps):
        seen = page.evaluate(_VISIBLE_ROWS_JS)
        state = page.evaluate(_REVEAL_STEP_JS, [row_id])
        if state != "hidden":
            return state
        try:
            page.wait_for_function(_ROW_REVEALED_JS, arg=[row_id, seen], timeout=3000)
        except PlaywrightTimeout:
            # no new rows after this scroll: take the sentinel out of the observer's range, the next step brings it back in
            page.evaluate(_REVEAL_AWAY_JS)
            page.wait_for_function(_REVEAL_FRAMES_JS, timeout=3000)
    return "hidden"


_FIND_BODY_POINT_JS = """([rowId, date]) => {
  const sel = '.excel-calendar__cell[data-row-id="' + CSS.escape(rowId) + '"][data-date="' + CSS.escape(date) + '"]';
  const cell = document.querySelector(sel);
  if (!cell) return { found: false };
  cell.scrollIntoView({ block: 'center', inline: 'center' });
  const r = cell.getBoundingClientRect();
  const bad = el => !!(el && el.closest && (el.closest('.excel-calendar__add-btn') || el.closest('.excel-calendar__assignment') || el.closest('button') || el.closest('a') || el.closest('select') || el.closest('.excel-calendar__badges') || el.closest('.excel-calendar__note') || el.closest('.excel-calendar__capacity-badge')));
  for (let fy = 0.85; fy >= 0.15; fy -= 0.1) {
    for (let fx = 0.15; fx <= 0.85; fx += 0.1) {
      const x = r.left + r.width * fx, y = r.top + r.height * fy;
      const el = document.elementFromPoint(x, y);
      if (el && cell.contains(el) && !bad(el)) return { found: true, x, y, w: r.width, h: r.height };
    }
  }
  return { found: true, x: null, y: null, w: r.width, h: r.height, note: 'no free point' };
}"""


FIND_BODY_POINT_JS = _FIND_BODY_POINT_JS   # public name: other modules (golden scenarios, probes) evaluate it directly


def cell_selector(row_id, date):
    return f'.excel-calendar__cell[data-row-id="{row_id}"][data-date="{date}"]'


def click_cell_body(page, row_id, date, dbl=False):
    """Click (or double-click) a free spot inside a cell - not on a chip, badge or button."""
    state = reveal_row(page, row_id)
    if state != "visible":
        raise RuntimeError(f"row {row_id} not clickable: reveal_row returned {state!r} "
                           "('missing' = no such row on this page, 'hidden' = still lazily hidden after scrolling)")
    pt = page.evaluate(_FIND_BODY_POINT_JS, [row_id, date])
    if not pt.get("found"):
        raise RuntimeError(f"cell not found {row_id} {date}")
    if pt.get("x") is None:
        raise RuntimeError(f"no free body point in cell {row_id} {date}: {pt}")
    (page.mouse.dblclick if dbl else page.mouse.click)(pt["x"], pt["y"])
    return pt


def confirm_remove(button):
    """The calendar's two-click removal of a chip: the first click puts the button in ``confirming`` state, the second (within
    3 s) executes it. ``button`` is a Locator for the chip's ``.excel-calendar__remove-btn``; the second click waits for the
    confirming class (a condition), not for a fixed delay."""
    button.dispatch_event("click")
    button.page.wait_for_function("(el) => el.dataset.confirming === 'true'", arg=button.element_handle())
    button.dispatch_event("click")


def dblclick_cell_center(page, row_id, date):
    """Double-click the CENTRE of a cell. For cells whose body is fully covered by a chip (an assignment, a Day-at badge) where
    ``click_cell_body`` finds no free point - the research "hidden Overview note" case (BV-07): the double-click then lands on the
    chip, which is exactly what a user does."""
    state = reveal_row(page, row_id)
    if state != "visible":
        raise RuntimeError(f"row {row_id} not clickable: reveal_row returned {state!r}")
    loc = page.locator(cell_selector(row_id, date))
    loc.scroll_into_view_if_needed()
    box = loc.bounding_box()
    if not box:
        raise RuntimeError(f"cell not found {row_id} {date}")
    page.mouse.dblclick(box["x"] + box["width"] / 2, box["y"] + box["height"] / 2)


# --- Quick Entry ---------------------------------------------------------------------------------------------------
_QE_ACTIVE_JS = """() => { const b = document.getElementById('quickEntryToggle'); return !!b && b.classList.contains('btn-primary'); }"""


def qe_available(page):
    return page.locator("#quickEntryToggle").count() > 0


def qe_active(page):
    return bool(qe_available(page) and page.evaluate(_QE_ACTIVE_JS))


def qe_on(page):
    """Turn Quick Entry ON through the real toggle (no-op when already on). Returns the resulting state."""
    if not qe_available(page):
        return False
    if not qe_active(page):
        page.locator("#quickEntryToggle").click()
        page.wait_for_function(_QE_ACTIVE_JS)
    return qe_active(page)


def qe_off(page):
    """Turn Quick Entry OFF through the real toggle (no-op when already off or absent)."""
    if not qe_available(page):
        return True
    if qe_active(page):
        page.locator("#quickEntryToggle").click()
        page.wait_for_function("() => { const b = document.getElementById('quickEntryToggle'); return !!b && !b.classList.contains('btn-primary'); }")
    return not qe_active(page)


def qe_dropdown_items(page):
    """Visible Quick Entry dropdown rows as ``[{cls, text}]``."""
    return page.evaluate("""() => Array.from(document.querySelectorAll('.quick-entry-dropdown .quick-entry-item, .quick-entry-dropdown .quick-entry-no-matches, .quick-entry-dropdown .quick-entry-group-header'))
        .map(e => ({ cls: e.className, text: e.textContent.trim().slice(0, 80) }))""")


def qe_type(page, text, timeout=15000):
    """Type into the open Quick Entry input with real key presses and wait for the dropdown to render."""
    inp = page.locator("input.quick-entry-input")
    inp.wait_for(state="visible", timeout=timeout)
    inp.press_sequentially(text)
    page.wait_for_function("() => document.querySelectorAll('.quick-entry-dropdown .quick-entry-item, .quick-entry-dropdown .quick-entry-no-matches').length > 0", timeout=timeout)
    return qe_dropdown_items(page)


# --- SearchableSelect driver ---------------------------------------------------------------------------------------
def search_select(page, select_css, query, option_text=None, option_value=None, timeout=15000):
    """Drive a ``select[data-searchable]`` the way a user does: click the control, type into the search box,
    click the matching option. Verifies the native ``<select>`` really changed.

    ``select_css`` selects the NATIVE select (e.g. ``#userId``); ``option_text`` (substring) or ``option_value``
    picks the option, default the first match. Returns the selected ``value``.
    """
    sel = page.locator(select_css).first
    root = sel.locator("xpath=ancestor::div[contains(@class,'ss-root')][1]")
    if root.count() == 0:
        raise RuntimeError(f"{select_css} is not enhanced by SearchableSelect (no .ss-root ancestor)")
    before = sel.evaluate("s => s.value")
    root.locator(".ss-control").click(timeout=timeout)
    root.locator(".ss-panel").wait_for(state="visible", timeout=timeout)
    search = root.locator(".ss-search")
    search.press_sequentially(query)
    options = root.locator(".ss-option:not(.is-disabled)")
    if option_value is not None:
        options = root.locator(f'.ss-option[data-value="{option_value}"]')
    elif option_text is not None:
        options = options.filter(has_text=option_text)
    options.first.wait_for(state="visible", timeout=timeout)
    options.first.click(timeout=timeout)
    root.locator(".ss-panel").wait_for(state="hidden", timeout=timeout)
    value = sel.evaluate("s => s.value")
    if value == before and option_value != before:
        raise AssertionError(f"SearchableSelect {select_css}: value did not change from {before!r} after picking {query!r}")
    return value


# --- served static files ---------------------------------------------------------------------------------------------
def served_text(path, timeout=20):
    """GET a static file from the isolated instance (anonymous) and return its text."""
    url = base() + path
    try:
        with urllib.request.urlopen(url, timeout=timeout) as r:
            return r.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as ex:
        raise RuntimeError(f"GET {path} -> {ex.code}") from ex


def served_literal(path, text):
    """True when the file the instance SERVES at ``path`` contains the string literal ``text``.

    JS/CSS are minified at BUILD time and a running instance serves its own published copy, so after a source
    change: stop -> republish -> start, then confirm a literal of the new code here before browser-testing it.
    """
    return text in served_text(path)


# --- axe (injected only in a bypass_csp context) -----------------------------------------------------------------
def inject_axe(page):
    """Inject lib/axe.min.js. The context MUST have been created with ``bypass_csp=True``."""
    if not os.path.exists(AXE_PATH):
        raise RuntimeError(f"{AXE_PATH} missing")
    page.add_script_tag(path=AXE_PATH)
    page.wait_for_function("() => !!window.axe")


def run_axe(page, context_selector=None):
    """Run axe on the page; returns ``{violations: [{id, impact, nodes}], passes, incomplete, version}``."""
    inject_axe(page)
    return page.evaluate(
        """async (sel) => {
          const r = await window.axe.run(sel ? document.querySelector(sel) : document);
          return { version: window.axe.version,
                   violations: r.violations.map(v => ({ id: v.id, impact: v.impact, nodes: v.nodes.length })),
                   passes: r.passes.length, incomplete: r.incomplete.length };
        }""",
        context_selector,
    )
