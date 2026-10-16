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
    """A fresh isolated browser context: 1600x1000 desktop viewport, 15 s default timeout."""
    kw.setdefault("viewport", {"width": 1600, "height": 1000})
    ctx = browser.new_context(**kw)
    ctx.set_default_timeout(15000)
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
        msg = page.evaluate("() => { const e = document.querySelector('.alert, .validation-summary-errors, .field-validation-error, [role=alert]'); return e ? e.textContent.trim().slice(0, 200) : ''; }")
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
        state = page.evaluate("() => { window.__smPoll.stop = true; return window.__smPoll; }")
        raise AssertionError(f"poll_until timed out after {timeout} ms; attempts={state['attempts']}, last={state['last']!r}, error={state['error']!r}") from None
    return page.evaluate("() => { const s = window.__smPoll; s.stop = true; return { ok: s.ok, attempts: s.attempts, last: s.last }; }")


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


# --- screenshots / evidence ------------------------------------------------------------------------------------
def shot(page, name, full=False):
    path = os.path.join(common.evid_dir(), name + ".png")
    page.screenshot(path=path, full_page=full)
    return path


# --- network log (ported from the research helpers) -----------------------------------------------------------
class NetLog:
    """Records non-GET requests (and calendar GETs) with bodies and statuses - redacted - for evidence."""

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
            body = None
            try:
                body = resp.text()[:600]
            except Exception:  # body not available (redirect, aborted) - the status is still recorded
                body = "<body unavailable>"
            self.entries.append({"t": time.time(), "dir": "resp", "method": req.method,
                                 "url": req.url.replace(self._base, ""), "status": resp.status,
                                 "body": common.redact(body)})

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
      * ``body``      the REDACTED body, at most ``EVIDENCE_BODY_LIMIT`` characters (evidence only - never parse it);
      * ``truncated`` ``True`` when ``body`` is shorter than the real response; ``bodyLength`` is the real length.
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


def reveal_row(page, row_id, max_steps=40):
    """Scroll until the lazily-rendered row ``row_id`` is visible. Returns ``'visible'``, ``'missing'`` or ``'hidden'``.

    After each scroll it waits (condition) for either the row to appear or more rows to be revealed.
    """
    for _ in range(max_steps):
        seen = page.evaluate(_VISIBLE_ROWS_JS)
        state = page.evaluate(_REVEAL_STEP_JS, [row_id])
        if state != "hidden":
            return state
        try:
            page.wait_for_function(_ROW_REVEALED_JS, arg=[row_id, seen], timeout=3000)
        except PlaywrightTimeout:
            pass  # no new rows this scroll - scroll again until max_steps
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


def cell_selector(row_id, date):
    return f'.excel-calendar__cell[data-row-id="{row_id}"][data-date="{date}"]'


def click_cell_body(page, row_id, date, dbl=False):
    """Click (or double-click) a free spot inside a cell - not on a chip, badge or button."""
    if reveal_row(page, row_id) == "missing":
        raise RuntimeError(f"row {row_id} not found")
    pt = page.evaluate(_FIND_BODY_POINT_JS, [row_id, date])
    if not pt.get("found"):
        raise RuntimeError(f"cell not found {row_id} {date}")
    if pt.get("x") is None:
        raise RuntimeError(f"no free body point in cell {row_id} {date}: {pt}")
    (page.mouse.dblclick if dbl else page.mouse.click)(pt["x"], pt["y"])
    return pt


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
