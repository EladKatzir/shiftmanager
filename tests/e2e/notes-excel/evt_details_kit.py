"""Shared pieces of the two assignment-details browser tests (``test_evt_04_assignment_details`` and ``test_evt_02_context_badges``).

* constants and in-page probes: the endpoint and script paths, the contract keys, the chips of a cell, the grid root facts, the open popover, a GET with the app's own headers,
  the point where a real pointer can press a chip body;
* text helpers (``resx`` reads the localized strings of the CHECKOUT's ``.resx`` files, ``norm`` strips antiforgery token values, ``now_text``, ``anonymous_get``);
* ``DetailsRun``: the plumbing both tests build on - personas' pages with their error / dialog / request hooks, the switch (``FF_CALENDAR_ANNOTATIONS``) flipped through the Owner
  page and checked in the database, the views, a press on a chip body that waits for the details request, the popover reader, the closing mechanics (Escape / close button /
  outside click / grid refresh; focus that does not return to the chip is RECORDED as a finding, ``--arg strict_focus=1`` makes it fail) and the three write-regression flows
  (Quick Entry, the x, the trainee + / x) that must keep working next to the details.

A press is a REAL pointer press (hover first, so the hover-revealed controls have their room), aimed by a hit test at the chip body - never at a control.  The grid refreshes
in place after a write of the app's own (and on realtime events); a press that meets such a refresh is repeated on the new chip and recorded (``clickMetRefresh``), a press that
sends no details request is recorded with what the pointer hit (``noDetailsRequest``) and fails the case.  Nothing here writes to the database except through the tests that
use it (``db.fixture_write`` with a run label); no shared state outside a ``DetailsRun`` instance.
"""
import datetime
import json
import os
import re
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET

from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import scn
import set_switch
import ui
from probe_kit import check

ENDPOINT = "/Api/Calendar/Annotations/AssignmentDetails"
SCRIPT = "/js/calendar-assignment-details.js"
SCRIPT_LITERALS = (ENDPOINT, "data-details-type", "assignment-details__close", "assignment-details__note-text")     # string literals that survive the build's minifier
CONTRACT_KEYS = {"assignee", "date", "endTime", "id", "note", "startTime", "title", "trainee", "type", "typeName"}   # null members are left out of the JSON
CONTRACT_REQUIRED = {"assignee", "date", "id", "title", "type"}

HOSTILE_NOTE = "<b>bold</b> <script>window.__qaXss=1</script> <img src=x onerror=\"window.__qaXss=2\"> & \"dq\" 'sq' &amp; &lt;i&gt;"

CHIPS_JS = r"""([rowId, date]) => Array.from(document.querySelectorAll('.excel-calendar__cell[data-row-id="' + rowId + '"][data-date="' + date + '"] .excel-calendar__assignment')).map((a, i) => ({
  i, text: ((a.querySelector('.excel-calendar__assignment-name') || a).textContent || '').replace(/\s+/g, ' ').trim(),
  assignmentId: a.dataset.assignmentId || '', detailsType: a.getAttribute('data-details-type'), detailsId: a.getAttribute('data-details-id'),
  role: a.dataset.roleColor || '', ghost: a.classList.contains('is-busy-elsewhere'), commitment: a.classList.contains('chip-commitment'),
  remove: !!a.querySelector('.excel-calendar__remove-btn'), plus: !!a.querySelector('.excel-calendar__add-trainee-btn'),
  traineeX: !!a.querySelector('.excel-calendar__trainee-remove-btn'), trainee: a.dataset.traineeName || '', title: a.getAttribute('title'),
  sub: ((a.querySelector('.excel-calendar__assignment-note') || {}).textContent || null), cls: a.className, time: ((a.querySelector('.chip-time') || {}).textContent || null) }))"""

GRID_JS = r"""() => { const g = document.querySelector('.excel-calendar');
  return { lang: document.documentElement.lang, dir: document.documentElement.dir, path: location.pathname, grid: !!g,
    scope: g ? g.getAttribute('data-annotation-scope') : null, calendar: g ? g.getAttribute('data-annotation-calendar') : null,
    tab: g ? g.getAttribute('data-annotation-tab') : null, enabled: g ? g.hasAttribute('data-annotations-enabled') : false,
    detailsChips: document.querySelectorAll('[data-details-type]').length, detailsObject: typeof window.CalendarAssignmentDetails,
    localizerKey: !!(window.AppLocalizer && ('AssignmentDetails_Dialog' in window.AppLocalizer)),
    popover: !!document.querySelector('.assignment-details'), qa: window.__qaXss === undefined ? null : window.__qaXss }; }"""

POP_JS = r"""() => { const p = document.querySelector('.assignment-details'); if (!p) return null;
  const r = p.getBoundingClientRect(), vw = document.documentElement.clientWidth, vh = document.documentElement.clientHeight;
  const items = Array.from(p.querySelectorAll('.assignment-details__item')).map(s => {
    const facts = {}; const dts = s.querySelectorAll('dt'), dds = s.querySelectorAll('dd');
    dts.forEach((dt, i) => { facts[dt.textContent] = dds[i] ? dds[i].textContent : null; });
    const note = s.querySelector('.assignment-details__note-text');
    return { kind: (s.querySelector('.assignment-details__kind') || {}).textContent, title: (s.querySelector('.assignment-details__title') || {}).textContent,
             facts, factOrder: Array.from(dts).map(d => d.textContent), noteLabel: (s.querySelector('.assignment-details__note-label') || {}).textContent,
             note: note ? note.textContent : null, noteEmpty: !!(note && note.classList.contains('assignment-details__note-text--empty')),
             noteDir: note ? note.getAttribute('dir') : null, noteHtml: note ? note.innerHTML : null }; });
  const header = p.querySelector('.assignment-details__header .assignment-details__kind');
  const close = p.querySelector('.assignment-details__close');
  return { role: p.getAttribute('role'), modal: p.getAttribute('aria-modal'), label: p.getAttribute('aria-label'), headerText: header ? header.textContent : null,
    closeLabel: close ? close.getAttribute('aria-label') : null, closeText: close ? close.textContent : null,
    rect: { left: r.left, right: r.right, top: r.top, bottom: r.bottom, width: r.width, height: r.height }, viewport: { w: vw, h: vh },
    inputs: p.querySelectorAll('input, select, textarea').length, buttons: Array.from(p.querySelectorAll('button')).map(b => b.className),
    status: (p.querySelector('.assignment-details__status') || {}).textContent || null, statusError: !!p.querySelector('.assignment-details__status--error'),
    items, elementsInNotes: p.querySelectorAll('.assignment-details__note-text *').length, scripts: p.querySelectorAll('script, img, b, i, a, svg').length,
    focusInside: p.contains(document.activeElement), focusOnPopover: document.activeElement === p, htmlDir: document.documentElement.dir,
    docOverflowX: document.documentElement.scrollWidth > document.documentElement.clientWidth }; }"""

# Where a real pointer can press the BODY of chip ``idx``: the centre of its name when the name is wide enough and is what the point hits, else a point
# near either edge of the chip that hits a non-control part of it (a hover-revealed button, the x or the trainee +, is never a candidate).
POINT_JS = r"""([sel, idx]) => {
  const chip = document.querySelectorAll(sel + ' .excel-calendar__assignment')[idx]; if (!chip) return null;
  const body = (el) => !!el && chip.contains(el) && !el.closest('button, a, input, select, textarea, [role="button"]');
  const r = chip.getBoundingClientRect(), name = chip.querySelector('.excel-calendar__assignment-name');
  const nr = name ? name.getBoundingClientRect() : null, tries = [];
  if (nr && nr.width >= 8) tries.push(['name', nr.left + nr.width / 2, nr.top + nr.height / 2]);
  for (const dx of [10, 24, r.width / 2, r.width - 24, r.width - 10]) tries.push(['chip', r.left + Math.max(2, Math.min(dx, r.width - 2)), r.top + Math.min(12, r.height / 2)]);
  for (const [kind, x, y] of tries) { const el = document.elementFromPoint(x, y); if (body(el)) return { kind, x, y, hit: (el.className || '').toString().slice(0, 60), nameWidth: nr ? Math.round(nr.width * 10) / 10 : 0 }; }
  return { kind: 'none', nameWidth: nr ? Math.round(nr.width * 10) / 10 : 0, w: Math.round(r.width) };
}"""

GET_JS = r"""async (url) => {
  const r = await fetch(url, { credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest', 'Accept': 'application/json' }, cache: 'no-store' });
  return { status: r.status, cc: r.headers.get('cache-control'), ct: r.headers.get('content-type'), text: await r.text() };
}"""


def now_text():
    return datetime.datetime.utcnow().strftime("%Y-%m-%d %H:%M:%S.%f")


def resx(key, culture):
    """The value of ``key`` in the checkout's English or Hebrew .resx (a checkout without the key: ConfigError, the run aborts)."""
    name = "SharedResources.resx" if culture.startswith("en") else "SharedResources.he-IL.resx"
    path = os.path.join(common.WORKTREE_DIR, "Resources", name)
    for d in ET.parse(path).getroot().findall("data"):
        if d.get("name") == key:
            return " ".join((d.findtext("value") or "").split())
    raise common.ConfigError(f"{name} holds no '{key}' - run the harness from a checkout that has it")


def norm(text):
    """A page body without the per-request antiforgery token values (the only part of an error page that differs between two requests)."""
    return re.sub(r'(__RequestVerificationToken"[^>]*?value=")[^"]*', r'\1T', text or "")


def anonymous_get(url):
    """GET without cookies, no redirects followed -> (status, body text)."""
    class _NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, *a, **k):
            return None
    try:
        with urllib.request.build_opener(_NoRedirect).open(url, timeout=20) as r:
            return r.status, r.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as ex:
        return ex.code, ex.read().decode("utf-8", "replace")


class ChipReplaced(Exception):
    """The chip a press was aimed at disappeared (an in-place grid refresh swapped the cells): the press is repeated on the new chip."""


def served_has(path, literal):
    """Does the file the INSTANCE serves at ``path`` hold this literal (False when it serves none: a build before the script)?"""
    try:
        return ui.served_literal(path, literal)
    except RuntimeError:
        return False


def has_table(name):
    """Does the running build's database have this table (a migration of a later build creates some at start-up)?"""
    return bool(db.q("SELECT name FROM sqlite_master WHERE type = 'table' AND name = ?", (name,)))


class DetailsRun:
    """What both assignment-details tests do with a page: log a persona in once, hook its errors / dialogs / requests, open a calendar view, read the chips of a cell,
    click a chip BODY, wait for the popover, read it, flip the switch.  A subclass adds its fixtures and its cases."""
    FLAG = "FF_CALENDAR_ANNOTATIONS"

    def __init__(self, ctx, tag, label_name):
        self.ctx = ctx
        self.tag = tag                                   # evidence file prefix, e.g. 'evt04'
        self.ids = scn.Ids()
        self.w = db.clean_window(weeks=1)
        self.start = self.w.d(0)
        self.label = db.qa_label(label_name)
        self.dana = self.ids.subject
        self.dana_name = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (self.dana,))
        self.creator = db.user_id("moladmin_oren")
        self.evidence = {"build": ctx.cfg.build_sha, "window": self.w.record(), "label": self.label, "switchLog": [], "views": {}, "shots": [], "observations": [], "findings": [],
                         "limits": {"chipIsTabStop": None, "touch": "the bottom sheet captures cell taps before the popover (EVT-04 M-4, deferred)"}}
        self.pages, self.page_errors, self.dialogs, self.console_errors = {}, [], [], []
        self.switch_on = False
        self.requests = []                               # (persona, method, url) of every request to the details endpoint / any non-GET, newest last

    # ---- urls -------------------------------------------------------------------------------------------------
    def check_served_script(self, cp, tag):
        """The instance serves ITS OWN published copy of the details script (JS is minified at build time): confirm the literals the clicks rely on."""
        found = {literal: served_has(SCRIPT, literal) for literal in SCRIPT_LITERALS}
        self.evidence["servedCode"] = {SCRIPT: found}
        missing = [literal for literal, ok in found.items() if not ok]
        check(cp, not missing, f"{tag}: the served {SCRIPT} is missing or lacks {missing}")

    def url(self, view, tab=0):
        s, i = self.start, self.ids
        return {"shift": f"/Calendar/Shifts?Start={s}&Mode=shift&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab={tab}",
                "user": f"/Calendar/Shifts?Start={s}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab={tab}",
                "chores": f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}",
                "oncall": f"/Calendar/OnCall?AreaId={i.area}&Start={s}"}[view]

    def scope(self, view, tab=None):
        i = self.ids
        return {"shift": f"shifts:{i.mol}:{i.jt}", "user": f"shifts:{i.mol}:{i.jt}", "chores": f"chores:{i.mol}", "oncall": f"onduty:{i.area}"}[view] + (f":tab{tab}" if tab else "")

    # ---- pages ------------------------------------------------------------------------------------------------
    def page(self, persona):
        if persona not in self.pages:
            _, page = self.ctx.login(persona)
            self.hook(page, persona)
            self.pages[persona] = page
        return self.pages[persona]

    REFRESH_COUNTER_JS = ("() => { window.__qaRefreshes = 0; window.__qaRefreshAt = null; "
                          "document.addEventListener('calendar:grid-refreshed', () => { window.__qaRefreshes++; window.__qaRefreshAt = performance.now(); }); }")

    def hook(self, page, persona):
        page.add_init_script("(" + self.REFRESH_COUNTER_JS + ")()")      # counts the in-place grid refreshes of every page load: evidence for a click that met one
        page.on("pageerror", lambda e, p=persona: self.page_errors.append(f"{p}: {common.redact(str(e))[:200]}"))
        page.on("dialog", lambda d, p=persona: (self.dialogs.append(f"{p}: {d.type}: {common.redact(d.message)[:120]}"), d.dismiss()))
        page.on("console", lambda m, p=persona: self.console_errors.append(f"{p}: {common.redact(m.text)[:160]}") if m.type == "error" else None)
        page.on("request", lambda r, p=persona: self.requests.append((p, r.method, r.url.replace(ui.base(), ""))) if (ENDPOINT in r.url or r.method != "GET") else None)

    def open_view(self, persona, view, tab=0, tag=None):
        """Navigate ``persona`` to ``view``; returns ``(response text, grid facts)``.  The served HTML is the response body, not the DOM."""
        page = self.page(persona)
        resp = ui.goto(page, self.url(view, tab))
        html = resp.text()
        page.wait_for_selector(".excel-calendar__cell", state="attached")
        grid = page.evaluate(GRID_JS)
        if tag:
            self.evidence["views"][tag] = {"persona": persona, "view": view, "tab": tab, "switch": self.switch_on, **{k: v for k, v in grid.items() if k != "qa"}}
        return html, grid

    def shot(self, page, name):
        path = ui.shot(page, f"{self.tag}_{name}")
        self.evidence["shots"].append(os.path.basename(path))

    def get(self, page, path):
        """GET ``path`` from inside ``page`` (same-origin cookies + the app's own CSRF header) -> ``{status, cc, ct, text, json}``."""
        raw = page.evaluate(GET_JS, path)
        try:
            raw["json"] = json.loads(raw["text"]) if raw["text"].strip() else None
        except ValueError:
            raw["json"] = None
        return raw

    def chips(self, page, row_id, date):
        ui.reveal_row(page, row_id)
        return page.evaluate(CHIPS_JS, [row_id, date])

    def find_chip(self, page, row_id, date, pred=None):
        chips = self.chips(page, row_id, date)
        for c in chips:
            if pred is None or pred(c):
                return c
        return None

    def grid_quiet(self, page, quiet_ms=1000):
        """No in-place grid refresh for ``quiet_ms`` of the page's clock: the app refreshes the grid again after its own write (a realtime hub event with a 250 ms
        debounce), and a press that meets that refresh is lost."""
        page.wait_for_function("(q) => window.__qaRefreshAt === null || window.__qaRefreshAt === undefined || performance.now() - window.__qaRefreshAt >= q", arg=quiet_ms, timeout=20000)

    def wait_chip(self, page, row_id, date, assignment_id, trainee=None):
        """The chip of assignment ``assignment_id`` in its cell once the grid has settled (a refresh replaces the cells): ``trainee`` True / False waits for it to
        carry / not carry a trainee.  -> the chip's facts, or None when it never appears."""
        cond = ("([sel, id, tr]) => { const c = document.querySelector(sel + ' .excel-calendar__assignment[data-assignment-id=\"' + id + '\"]'); "
                "return !!c && (tr === null || c.classList.contains('has-trainee') === tr); }")
        for _ in range(4):
            try:
                page.wait_for_function(cond, arg=[ui.cell_selector(row_id, date), str(assignment_id), trainee], timeout=8000)
            except Exception:  # noqa: BLE001 - the chip is simply not there: the caller records it
                return None
            self.settle_frames(page)
            if trainee is not None:
                self.grid_quiet(page)          # after a write of ours: let the realtime refresh of that write come and go
            chip = self.find_chip(page, row_id, date, lambda c: c["assignmentId"] == str(assignment_id))
            if chip is not None:
                return chip
        return None

    # ---- the click ----------------------------------------------------------------------------------------------
    def click_body(self, page, row_id, date, index):
        """Click the BODY of chip ``index`` of a cell: its name when the name has width, else the left part of the chip (a By Person chip that
        carries an assignment note squeezes its name to 0 px - recorded once as ``nameCollapsed``).  Never a control."""
        state = ui.reveal_row(page, row_id)
        chip = page.locator(ui.cell_selector(row_id, date) + " .excel-calendar__assignment").nth(index)
        try:
            chip.evaluate("e => e.scrollIntoView({ block: 'center', inline: 'nearest' })")     # the middle of the viewport: clear of the sticky headers and the floating panels
            box = chip.bounding_box()
            if box is None:
                raise ChipReplaced(f"the chip {index} of {row_id} {date} is gone")
            page.mouse.move(box["x"] + 10, box["y"] + 12)       # a real pointer arrives over the chip first: the hover-revealed controls take their room BEFORE the target is measured
            self.settle_frames(page)
            pick = page.evaluate(POINT_JS, [ui.cell_selector(row_id, date), index])
            if pick is None or pick["kind"] == "none":
                raise AssertionError(f"no point of the chip body can be pressed: {pick}")
            if pick["kind"] != "name" and not any("nameCollapsed" in o for o in self.evidence["observations"]):
                self.evidence["observations"].append({"nameCollapsed": {"row": row_id, "date": date, "nameWidth": pick["nameWidth"], "pressed": pick,
                                                                          "chip": chip.evaluate("e => ({ w: e.getBoundingClientRect().width, note: (e.querySelector('.excel-calendar__assignment-note') || {}).textContent || null })")}})
                chip.screenshot(path=os.path.join(common.evid_dir(), f"{self.tag}_nameCollapsed_{row_id}_{date}.png"))
                self.evidence["findings"].append({"id": "NAME-COLLAPSED", "where": f"{row_id} {date}", "what": "a Shifts By Person chip that carries an assignment note shows the note and squeezes the "
                                                   "shift name to a sliver or to 0 px, more so while the pointer is over the chip (CSS flex of calendar.css, not changed by EVT-04; the same on the base build)"})
            self.last_pick = pick
            page.mouse.click(pick["x"], pick["y"])
        except ChipReplaced:
            raise
        except Exception as ex:  # noqa: BLE001 - the page state at the failure is evidence, then the failure goes on
            facts = page.evaluate("""([sel]) => { const n = document.querySelector(sel + ' .excel-calendar__assignment-name'); const out = { present: !!n, chain: [] }; let e = n;
                while (e && e !== document.body && out.chain.length < 8) { const cs = getComputedStyle(e), r = e.getBoundingClientRect();
                  out.chain.push([e.tagName + '.' + (e.className || '').toString().slice(0, 40), cs.display, cs.visibility, cs.opacity, Math.round(r.width) + 'x' + Math.round(r.height)]); e = e.parentElement; }
                out.scroll = [window.scrollX, window.scrollY, document.documentElement.scrollWidth, document.documentElement.clientWidth]; return out; }""",
                                [ui.cell_selector(row_id, date)])
            self.evidence["observations"].append({"clickFailed": {"row": row_id, "date": date, "reveal": state, "facts": facts}})
            self.shot(page, f"clickfail_{row_id}_{date}")
            raise

    def open_details(self, page, row_id, date, index):
        """Click a chip body and wait for the popover to settle.  -> ``{url, status, cc, ct, json, pop}``.  A click that sends no details request is recorded
        (``noDetailsRequest``: where it pressed, what was there, how many grid refreshes the page had) and raises; when the chip itself was REPLACED between the marker and
        the press (an in-place grid refresh swaps the cells) the press is repeated on the new chip (up to three presses) and that is recorded too (``chipReplacedBeforePress`` / ``clickMetRefresh``)."""
        for attempt in (1, 2, 3):
            self.mark_opener(page, row_id, date, index)
            try:
                with page.expect_response(lambda r: ENDPOINT in r.url, timeout=15000) as info:
                    self.click_body(page, row_id, date, index)
            except ChipReplaced as ex:
                self.evidence["observations"].append({"chipReplacedBeforePress": {"row": row_id, "date": date, "index": index, "attempt": attempt, "refreshes": page.evaluate("() => window.__qaRefreshes")}})
                if attempt == 3:
                    raise AssertionError(f"the chip never settled: {ex}") from ex
                self.settle_frames(page)
                self.grid_quiet(page, 500)
                continue
            except PlaywrightTimeout:
                lost = page.evaluate("() => !document.querySelector('[data-qa-opener]')")
                self.record_no_request(page, row_id, date, index, attempt, lost)
                if lost and attempt < 3:
                    self.settle_frames(page)
                    self.grid_quiet(page, 500)
                    continue
                raise
            break
        if attempt > 1:
            self.evidence["observations"].append({"clickMetRefresh": {"row": row_id, "date": date, "index": index, "attempts": attempt, "refreshes": page.evaluate("() => window.__qaRefreshes")}})
        resp = info.value
        page.wait_for_function("() => { const p = document.querySelector('.assignment-details'); return !!p && !!p.querySelector('.assignment-details__item, .assignment-details__status--error'); }")
        try:
            body = resp.json()
        except Exception:  # noqa: BLE001 - a non-JSON answer is a finding of the case that asks
            body = None
        pop = page.evaluate(POP_JS)
        return {"url": resp.url.replace(ui.base(), ""), "status": resp.status, "cc": resp.headers.get("cache-control"), "ct": resp.headers.get("content-type"),
                "json": body, "pop": pop}

    def record_no_request(self, page, row_id, date, index, attempt, replaced):
        """Evidence for a press that sent no details request: what the pointer hit, the chip, the page's refresh count (at most the first three get a screenshot)."""
        pick = getattr(self, "last_pick", None)
        facts = page.evaluate("""([sel, i, pick]) => {
            const chip = document.querySelectorAll(sel)[i] || document.querySelector('[data-qa-opener]');
            const at = pick ? document.elementFromPoint(pick.x, pick.y) : null, selection = window.getSelection();
            const cls = (e) => e ? (e.tagName + '.' + (e.className || '').toString().slice(0, 60)) : null;
            return { refreshes: window.__qaRefreshes, sinceRefreshMs: window.__qaRefreshAt === null ? null : Math.round(performance.now() - window.__qaRefreshAt),
                     chipHtml: chip ? chip.outerHTML.slice(0, 900) : null, chipDetails: chip ? [chip.getAttribute('data-details-type'), chip.getAttribute('data-details-id')] : null,
                     atPoint: cls(at), atPointInChip: !!(chip && at && chip.contains(at)), popovers: document.querySelectorAll('.assignment-details').length,
                     selectionLength: selection ? selection.toString().length : null, pickerOpen: !!document.querySelector('.excel-calendar__trainee-picker'),
                     quickEntryInput: !!document.querySelector('input.quick-entry-input') }; }""",
                            [ui.cell_selector(row_id, date) + " .excel-calendar__assignment", index, pick])
        self.evidence["observations"].append({"noDetailsRequest": {"row": row_id, "date": date, "index": index, "attempt": attempt, "chipReplaced": replaced, "pick": pick, **facts}})
        shots = sum(1 for o in self.evidence["observations"] if "noDetailsRequest" in o)
        if shots <= 3:
            self.shot(page, f"noRequest_{row_id}_{date}_{attempt}")

    def mark_opener(self, page, row_id, date, index):
        page.evaluate("""([sel, i]) => { document.querySelectorAll('[data-qa-opener]').forEach(e => e.removeAttribute('data-qa-opener'));
            const c = document.querySelectorAll(sel)[i]; if (c) c.setAttribute('data-qa-opener', '1'); }""",
                      [ui.cell_selector(row_id, date) + " .excel-calendar__assignment", index])

    @staticmethod
    def settle_frames(page):
        """Two animation frames: a focus fix-up of the browser (the focused element lost its focusability) has happened by then."""
        page.evaluate("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))")

    def popover_open(self, page):
        return page.evaluate("() => !!document.querySelector('.assignment-details')")

    def wait_closed(self, page):
        page.wait_for_function("() => !document.querySelector('.assignment-details')")

    def never_opens(self, page, ms=1500):
        """Bounded observation of an absence: no popover appears within ``ms``."""
        return not ui.observe(page, "() => !!document.querySelector('.assignment-details')", ms=ms)

    def details_requests_since(self, mark):
        return [r for r in self.requests[mark:] if ENDPOINT in r[2]]

    def writes_since(self, mark):
        return [r for r in self.requests[mark:] if r[1] != "GET" and not any(n in r[2] for n in ("/Api/Telemetry", "/hub", "/Api/Analytics", "/Api/Client"))]

    # ---- switch -------------------------------------------------------------------------------------------------
    def switch_row(self):
        rows = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (self.FLAG,))
        return None if not rows else bool(rows[0]["IsEnabled"])

    def set_switch(self, on):
        res = set_switch.set_flag(self.ctx.browser, self.FLAG, on)
        row = self.switch_row()
        self.evidence["switchLog"].append({"want": on, "changed": res["changed"], "dbIsEnabled": row})
        if row != on:
            raise AssertionError(f"SM_DB says {self.FLAG} IsEnabled={row} after the Owner page saved {on}")
        self.switch_on = on

    def close_mechanics(self, cp, label, page, row_id, date, index, view):
        """Escape, the close button, a click outside; focus returns to the chip on Escape and close; a second chip replaces the first."""
        results = {}
        page.keyboard.press("Escape")
        self.wait_closed(page)
        self.settle_frames(page)
        results["escape"] = page.evaluate("() => { const a = document.activeElement; return { onChip: !!a && a.hasAttribute('data-qa-opener'), tag: a ? a.tagName + '.' + (a.className || '').toString().slice(0, 40) : null }; }")
        self.mark_opener(page, row_id, date, index)
        with page.expect_response(lambda r: ENDPOINT in r.url):
            self.click_body(page, row_id, date, index)
        page.wait_for_function("() => !!document.querySelector('.assignment-details .assignment-details__item, .assignment-details .assignment-details__status--error')")
        page.locator(".assignment-details__close").click()
        self.wait_closed(page)
        self.settle_frames(page)
        results["closeButton"] = page.evaluate("() => { const a = document.activeElement; return { onChip: !!a && a.hasAttribute('data-qa-opener'), tag: a ? a.tagName + '.' + (a.className || '').toString().slice(0, 40) : null }; }")
        with page.expect_response(lambda r: ENDPOINT in r.url):
            self.click_body(page, row_id, date, index)
        page.wait_for_function("() => !!document.querySelector('.assignment-details .assignment-details__item, .assignment-details .assignment-details__status--error')")
        page.mouse.click(5, 5)                        # the page's top-left corner: outside the popover and outside any chip
        self.wait_closed(page)
        results["outside"] = True
        with page.expect_response(lambda r: ENDPOINT in r.url):
            self.click_body(page, row_id, date, index)
        page.wait_for_function("() => !!document.querySelector('.assignment-details .assignment-details__item')")
        page.evaluate("() => document.dispatchEvent(new Event('calendar:grid-refreshed'))")
        self.wait_closed(page)
        results["gridRefresh"] = True
        self.evidence["observations"].append({"closeMechanics": {label: results}})
        lost = [(how, results[how]["tag"]) for how in ("escape", "closeButton") if not results[how]["onChip"]]
        if lost:
            self.evidence["findings"].append({"id": "FOCUS-RETURN", "where": label, "focusAfter": dict(lost),
                                              "what": "closing the popover (Escape / close button) leaves the focus on the page body, not on the chip that opened it "
                                                      "(EVT-04 review M-1: the temporary tabindex=-1 is removed again before the focus is kept)"})
            if str(self.ctx.args.get("strict_focus", "")).lower() in ("1", "true", "yes"):
                cp.append(f"details {label}: focus does not return to the chip that opened the popover: {dict(lost)}")

    def qe_enter(self, page):
        """Quick Entry on: through the mode selector when the page has one (switch on, UI-01), else through the toggle.  -> 'selector' | 'toggle' | None."""
        option = page.locator('#calendarModeSelector [data-calendar-mode-option="quickEntry"]')
        if option.count() and option.first.is_visible():
            with ui.wait_response(page, "/Api/Calendar/Annotations/Mode", method="POST"):
                option.first.click()
            page.wait_for_function("() => !!window.CalendarModes && window.CalendarModes.effective() === 'quickEntry'")
            return "selector"
        if ui.qe_available(page) and ui.qe_on(page):
            return "toggle"
        return None

    def qe_leave(self, page, how):
        if how == "selector":
            with ui.wait_response(page, "/Api/Calendar/Annotations/Mode", method="POST"):
                page.locator('#calendarModeSelector [data-calendar-mode-option="regular"]').first.click()
            page.wait_for_function("() => window.CalendarModes.effective() === 'regular'")
        elif how == "toggle":
            ui.qe_off(page)

    # ---- regression flows: what a chip still does after the details feature (writes!) ---------------------------------
    def flow_quick_entry(self, cp, page, row, date, tag):
        """Quick Entry on, a click on the body of an EMPTY cell opens its input and no popover, Quick Entry off again."""
        how = self.qe_enter(page)
        try:
            if check(cp, how is not None, f"{tag} quick entry: neither the mode selector nor the Quick Entry toggle is available"):
                self.evidence["observations"].append({"quickEntryVia": how})
                ui.click_cell_body(page, row, date)
                opened = ui.observe(page, "() => !!document.querySelector('input.quick-entry-input')", ms=4000)
                check(cp, opened, f"{tag} quick entry: a click on the body of an empty cell with Quick Entry on did not open the input")
                page.keyboard.press("Escape")
                check(cp, not self.popover_open(page), f"{tag} quick entry: a details popover opened on a cell click")
        finally:
            self.qe_leave(page, how)

    def flow_remove_x(self, cp, page, row, date, assignment_id, tag):
        """The two-click x on a shift chip empties the slot (ClearAssignment keeps the row, UserId NULL) and opens / requests no details."""
        chip = self.wait_chip(page, row, date, assignment_id)
        if not check(cp, chip is not None and chip["remove"], f"{tag} x: the shift chip has no remove control: {chip}"):
            return
        mark = len(self.requests)
        btn = page.locator(ui.cell_selector(row, date) + " .excel-calendar__assignment").nth(chip["i"]).locator(".excel-calendar__remove-btn")
        with ui.wait_response(page, "handler=ClearAssignment", method="POST") as info:
            ui.confirm_remove(btn)
        answer = info.value
        try:
            body = answer.json()
        except Exception:  # noqa: BLE001
            body = (answer.text() or "")[:200]
        self.evidence["observations"].append({"xAnswer": [answer.status, body]})
        check(cp, answer.status == 200 and isinstance(body, dict) and body.get("success") is True, f"{tag} x: ClearAssignment answered {answer.status} {body!r}")
        left = db.q("SELECT UserId FROM ShiftAssignments WHERE Id = ?", (assignment_id,))
        check(cp, not left or left[0]["UserId"] is None, f"{tag} x: the person is still assigned in the database after the x: {left}")
        check(cp, not self.details_requests_since(mark), f"{tag} x: removing sent {self.details_requests_since(mark)}")
        check(cp, self.never_opens(page, ms=800), f"{tag} x: a popover opened on the x click")

    def flow_trainee(self, cp, page, row, date, assignment_id, trainee_id, tag):
        """The + opens the trainee picker (no popover, no details request), choosing one stores it, the chip body then shows the trainee in its details, the trainee x removes it."""
        chip = self.wait_chip(page, row, date, assignment_id)
        if not check(cp, chip is not None and chip["plus"], f"{tag} trainee +: no + control on the shift chip: {chip}"):
            return
        options = page.evaluate("() => Array.from(document.querySelectorAll('#traineeSelect option')).map(o => ({ v: o.value, t: o.textContent }))")
        tid = next((o["v"] for o in options if o["v"] == str(trainee_id)), None)
        if not check(cp, tid is not None, f"{tag} trainee +: the trainee {trainee_id} is not offered by the page ({options[:5]})"):
            return
        mark = len(self.requests)
        cell_chip = page.locator(ui.cell_selector(row, date) + " .excel-calendar__assignment").nth(chip["i"])
        cell_chip.hover(position={"x": 10, "y": 12})
        cell_chip.locator(".excel-calendar__add-trainee-btn").click()
        check(cp, page.locator(".excel-calendar__trainee-picker").count() == 1 and not self.popover_open(page), f"{tag} trainee +: the picker did not open exactly alone")
        check(cp, not self.details_requests_since(mark), f"{tag} trainee +: the click sent {self.details_requests_since(mark)}")
        with ui.wait_response(page, "handler=AddTrainee", method="POST", status=200):
            page.locator(".excel-calendar__trainee-picker").select_option(tid)
        check(cp, db.scalar("SELECT TraineeUserId FROM ShiftAssignments WHERE Id = ?", (assignment_id,)) == trainee_id, f"{tag} trainee +: the trainee is not stored")
        again = self.wait_chip(page, row, date, assignment_id, trainee=True)
        if not check(cp, again is not None, f"{tag} trainee +: the chip does not show the trainee after the picker"):
            return
        # the details of a chip WITH a trainee: a feature check, so a build without the details only records it - the regression part (the trainee x below) still runs
        try:
            got = self.open_details(page, row, date, again["i"])
        except Exception as ex:  # noqa: BLE001 - recorded, not fatal for the regression flow
            cp.append(f"{tag} trainee +: the click on the chip with a trainee opened no details ({type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]})")
        else:
            ui_item = ((got["pop"] or {}).get("items") or [None])[0]
            trainee_name = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (trainee_id,))
            check(cp, ui_item is not None and ui_item["facts"].get(resx("Trainee", "en-US")) == trainee_name, f"{tag} trainee +: the popover shows the trainee {ui_item and ui_item['facts']}, expected {trainee_name!r}")
            page.keyboard.press("Escape")
            self.wait_closed(page)
        again = self.wait_chip(page, row, date, assignment_id, trainee=True)
        if check(cp, again is not None and again["traineeX"], f"{tag} trainee x: no trainee x on the chip: {again}"):
            mark = len(self.requests)
            with ui.wait_response(page, "handler=RemoveTrainee", method="POST", status=200):
                again_chip = page.locator(ui.cell_selector(row, date) + " .excel-calendar__assignment").nth(again["i"])
                again_chip.hover(position={"x": 10, "y": 12})
                again_chip.locator(".excel-calendar__trainee-remove-btn").click()
            check(cp, db.scalar("SELECT TraineeUserId FROM ShiftAssignments WHERE Id = ?", (assignment_id,)) is None, f"{tag} trainee x: the trainee is still stored")
            check(cp, not self.details_requests_since(mark) and self.never_opens(page, ms=800), f"{tag} trainee x: the click opened / requested details")
