"""UI-01 phase B (AC 2, NT-62, AC 13 mode part): the three-mode selector (Regular / Quick Entry / Free Text) and its activation router.

Switch ``FF_CALENDAR_ANNOTATIONS`` ON: every calendar page renders ``<html data-calendar-modes="on">`` and ``#calendarModeSelector`` (the
partial ``_CalendarModeSelector.cshtml``; ``window.CalendarModes`` from ``calendar-modes.js``); the mode a user picks is stored per calendar
on the server (``POST /Api/Calendar/Annotations/Mode``, 204) and rendered on the next load without a flicker; Quick Entry no longer reads
the toggle's attributes or its ``localStorage`` flag.  So this test must be RED on the base build without UI-01 (``run_isolated.ps1 -Build
e7a791d``: no selector, no ``data-calendar-modes``; cases C1-C5, C7, C8 fail, C9 - the switch OFF section - passes) and GREEN on the head;
it runs on the ISOLATED instance and its database only.  Free Text mode has no editor yet (UI-03): selecting it is tested for the selector
state, the stored value, the network calls and the DOM contract only.

Personas (``common.PERSONAS``): ``moladmin_oren`` (an assigner: all three modes on Shifts / Chores / On-Call / Overview, Quick Entry on Team),
``assigner_oren`` (the second persona of the "same browser profile" case), ``emp_tz_text`` (a Chores note writer WITHOUT CanEdit: R112),
``group1`` (a viewer with no writable anchor) and ``trainee_alhut``.  The stored modes are the only rows the test creates
(``UserCalendarModePreferences``, through the page's own selector); they are removed again with a labelled ``db.fixture_write`` and the run fails
when one is left.  The switch is flipped through the Owner page (``set_switch.set_flag``); the initial state is put back at the end.

Cases (a failing or crashing section is RECORDED and the run continues, so a RED run lists everything that is wrong; a harness safety refusal,
``common.ConfigError``, aborts the run).  Cases run in en-US (LTR) and he-IL (RTL, the ``.AspNetCore.Culture`` cookie set after the login) unless
marked "en only":

  C1  AC 2      Free Text picked on Shifts By Shift -> one POST (204) and the DB row -> By Person (the toolbar link), Tab "Geo", reload: still Free Text
                (the SERVER-rendered selector already says so: no flicker, no POST on load); Chores and the Text calendar stay Regular; Quick Entry on the
                Text calendar does not touch Alhut; clicking the checked option sends nothing; a second persona on the SAME browser profile (a left-over
                ``quickEntryActive`` in localStorage included) sees Regular and QE stays off; the localStorage flag is never written or read.
  C2  NT-62     the selector offers Quick Entry exactly where today's toggle renders (and, on Chores, only to a CanEdit user) and Free Text only where the
                caller has a writable anchor (en only: persona x six views, ``data-can-assign`` = the toggle's, Team never Free Text, a viewer sees
                no Free Text); a stored Quick Entry on a coarse-pointer context (touch, no fine pointer) is effective Regular, the option is hidden and
                the stored value is unchanged - the same page on a fine pointer is Quick Entry again.
  C3  R112      with modes on a Chores note writer WITHOUT CanEdit is offered no Quick Entry (and a body click opens no legacy note box); one who is on
                the Chores roster writes through Free Text (stored, effective), one who is not has only Regular; a CanEdit
                assigner keeps the ``/`` palette and "Create chore" in Quick Entry; Overview / Team Quick Entry never offers assign commands.
  C4  Just Mine a stored Quick Entry under ``JustMine=True`` loads as effective Regular with NO toast; clicking Quick Entry gives ONE toast and changes
                nothing (no request, stored value kept); other modes still work.
  C5  412 px    the selector is not in the toolbar, it is in the Tools overflow sheet (44 px targets, no duplicate id, the toggle clone never shown);
                a pick closes the sheet and applies; on a touch context the sheet has no Quick Entry; light and dark contrast of the checked option (all
                widths).
  C6  NT-18     DEFERRED to UI-03's phase B: the dirty Free Text editor does not exist yet (the harness must not stub ``CalendarEditGuard``).
  C7            a failing store (HTTP 500, then a dropped request): the mode still changes locally, ONE warning toast with the localized message, nothing is
                stored, the next change sends and stores its own mode.
  C8            keyboard: one tab stop (only the checked option has tabindex 0), arrows move AND select (RTL: ArrowLeft = next), Home / End, Tab leaves.
  C9  switch OFF (en only) today's behaviour: no ``data-calendar-modes``, no selector, no mode assets, ``window.CalendarModes`` undefined, the Mode endpoint
                404 and never called, the toggle with its attributes, the ``localStorage`` flag written and restored as before, the Just Mine toast, the
                Chores note box for a note writer; the toggle facts of five personas x six views equal the COMMITTED persona baseline
                (``baseline/personas_e02fd55.json``, after the BV-11a on-duty fixture the baseline was captured with); the normalized HTML of the six
                views of three personas is recorded, and with ``--arg compare=<the other build's ui01_modes_evidence.json>`` it is COMPARED with that
                build's pages (``?v=`` asset hashes, tokens and the host's disk-space percentage masked): a difference FAILS the case (strict by default,
                ``--arg compare_strict=0`` only lists it); the Just Mine toast of the old toggle is asserted (one toast, its localized text).

Run: ``run_e2e.py [--lane N] --only "ui01*"`` (opt-in, ``DEFAULT = False``); needs SM_TEST_PWD.  RED on a build without UI-01 (``run_isolated.ps1 -Build
e7a791d``), GREEN with it, each on a FRESH copy.  Evidence: ``ui01_modes_evidence.json``, the selector screenshots and the normalized HTML files.
"""
import datetime
import hashlib
import json
import os
import re
import xml.etree.ElementTree as ET

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import baselines
import common
import db
import scn
import set_switch
import ui
from fixtures import bv11_fixtures
from probe_kit import Section, check, has_hebrew, preferred_language, restore_preferred_language, set_culture

NAME = "ui01_modes"
TAGS = ("ui-01", "ac-2", "nt-62", "modes", "quick-entry")
DEFAULT = False

FLAG = "FF_CALENDAR_ANNOTATIONS"
MODE_URL = "/Api/Calendar/Annotations/Mode"
LS_KEY = "quickEntryActive"
NOISE = ("Telemetry", "/hubs/", "GetBusyStates", "SessionStatus")      # non-GET requests that are not a write of the page
CULTURES = {"en": "en-US", "he": "he-IL"}
MODES = ("regular", "quickEntry", "freeText")

MAIN, SECOND, NOTE_WRITER, VIEWER, TRAINEE = "moladmin_oren", "assigner_oren", "emp_tz_text", "group1", "trainee_alhut"
CHORE_DOER = "alhut1_tzafona"       # DoesChores employee, no CanEdit: on the Chores roster, so Free Text (own person-day) is his write path
PERSONAS = (MAIN, SECOND, NOTE_WRITER, VIEWER, TRAINEE, CHORE_DOER)
CASES = ("setup", "C1", "C2", "C3", "C4", "C5", "C7", "C8", "C9")

FACTS_JS = r"""() => {
  const el = document.getElementById('calendarModeSelector');
  const tg = document.getElementById('quickEntryToggle');
  const opts = el ? Array.from(el.querySelectorAll('[data-calendar-mode-option]')).map(o => { const r = o.getBoundingClientRect(); return {
      mode: o.getAttribute('data-calendar-mode-option'), checked: o.getAttribute('aria-checked') === 'true', tabindex: o.getAttribute('tabindex'),
      role: o.getAttribute('role'), shown: o.offsetParent !== null, text: o.textContent.trim().replace(/\s+/g, ' '), h: Math.round(r.height), w: Math.round(r.width) }; }) : null;
  const m = window.CalendarModes, qe = window.CalendarQuickEntry;
  return { path: location.pathname, lang: document.documentElement.lang, dir: document.documentElement.dir,
    htmlAttr: document.documentElement.getAttribute('data-calendar-modes'),
    selector: !!el, selectorShown: !!el && el.offsetParent !== null, hiddenAttr: el ? el.hidden : null, role: el ? el.getAttribute('role') : null,
    label: el ? el.getAttribute('aria-label') : null, data: el ? Object.assign({}, el.dataset) : null, opts: opts,
    toggle: !!tg, toggleCanAssign: tg ? tg.dataset.canAssign : null, toggleShown: !!tg && tg.offsetParent !== null,
    cur: m ? m.current() : null, eff: m ? m.effective() : null, qeWin: window.quickEntryActive === true,
    qeApi: qe && typeof qe.isActive === 'function' ? qe.isActive() : null, finePointer: matchMedia('(any-pointer: fine)').matches,
    ls: localStorage.getItem('quickEntryActive'), modesObj: !!m, modesCss: !!document.querySelector('link[href*="calendar-annotations.css"]'),
    modesJs: !!document.querySelector('script[src*="calendar-modes.js"]') };
}"""

# the selector as the SERVER rendered it (no script has run): what the user sees before any JS
SERVER_JS = r"""async (url) => {
  const r = await fetch(url, { credentials: 'same-origin', cache: 'no-store' });
  const t = await r.text();
  const d = new DOMParser().parseFromString(t, 'text/html');
  const el = d.getElementById('calendarModeSelector');
  return { status: r.status, htmlAttr: d.documentElement.getAttribute('data-calendar-modes'), selector: !!el,
           mode: el ? el.getAttribute('data-mode') : null, hiddenAttr: el ? el.hasAttribute('hidden') : null,
           opts: el ? Array.from(el.querySelectorAll('[data-calendar-mode-option]')).map(o => [o.getAttribute('data-calendar-mode-option'), o.getAttribute('aria-checked'), o.getAttribute('tabindex')]) : null };
}"""

TOASTS_JS = r"""() => Array.from(document.querySelectorAll('.toast-container .toast')).map(t => ({
  cls: t.className, text: ((t.querySelector('.toast-undo__text') || t).textContent || '').trim().replace(/\s+/g, ' ') }))"""

DROPDOWN_JS = r"""() => {
  const dd = document.querySelector('.quick-entry-dropdown');
  if (!dd) return null;
  return { items: Array.from(dd.querySelectorAll('[role="option"]')).map(el => ({ text: el.textContent.trim().replace(/\s+/g, ' '), cls: el.className,
             command: el.classList.contains('quick-entry-item--command'), textEntry: el.classList.contains('quick-entry-item--text-entry'),
             dayNote: el.classList.contains('quick-entry-item--day-note') })) };
}"""

INPUT_JS = r"""() => { const i = document.querySelector('input.quick-entry-input'); return i ? { value: i.value, max: i.maxLength, placeholder: i.placeholder } : null; }"""

CONTRAST_JS = r"""() => {
  const parse = s => (s.match(/[\d.]+/g) || []).slice(0, 3).map(Number);
  const lum = c => { const f = v => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); }; return 0.2126 * f(c[0]) + 0.7152 * f(c[1]) + 0.0722 * f(c[2]); };
  const ratio = (a, b) => { const la = lum(a), lb = lum(b); return (Math.max(la, lb) + 0.05) / (Math.min(la, lb) + 0.05); };
  const el = document.getElementById('calendarModeSelector');
  if (!el) return null;
  const bgOf = e => { for (let n = e; n; n = n.parentElement) { const c = getComputedStyle(n).backgroundColor; if (c && !/rgba\(.*,\s*0\)$/.test(c) && c !== 'transparent') return c; } return 'rgb(255, 255, 255)'; };
  const out = [];
  el.querySelectorAll('[data-calendar-mode-option]').forEach(o => { if (o.offsetParent === null) return; const cs = getComputedStyle(o);
    out.push({ mode: o.getAttribute('data-calendar-mode-option'), checked: o.getAttribute('aria-checked') === 'true', color: cs.color, bg: bgOf(o),
               ratio: Math.round(ratio(parse(cs.color), parse(bgOf(o))) * 100) / 100 }); });
  return { theme: document.documentElement.getAttribute('data-theme'), options: out };
}"""

# the keys of persona-baseline views the switch must not move (what the page tells about the toggle, the grid kind and the page config)
BASELINE_VIEW_KEYS = ("hasGrid", "qeToggle", "qeCanAssign", "accessDenied", "emptyState", "draftBtn", "cfg")
BASELINE_DS_KEYS = ("calendarType", "readonly", "reorderContext", "widthContext", "minColWidth", "maxColWidth")

_RESX = {}


def resx(key, culture):
    """The value of ``key`` in the resx of THIS checkout (the harness runs from the checkout that holds the UI-01 keys); a missing key aborts."""
    name = "SharedResources.resx" if culture == "en-US" else "SharedResources.he-IL.resx"
    if name not in _RESX:
        root = ET.parse(os.path.join(common.WORKTREE_DIR, "Resources", name)).getroot()
        _RESX[name] = {d.get("name"): (d.findtext("value") or "") for d in root.iter("data")}
    if key not in _RESX[name]:
        raise common.ConfigError(f"{name} has no key {key!r}: run the harness from the checkout that carries UI-01")
    return _RESX[name][key]


def checked_of(facts):
    return next((o["mode"] for o in (facts.get("opts") or []) if o["checked"]), None)


def offered(facts):
    """The modes the selector offers (shown options)."""
    return [o["mode"] for o in (facts.get("opts") or []) if o["shown"]]


def present(facts):
    """The option elements the page rendered (an option can be rendered and hidden by the pointer rule)."""
    return [o["mode"] for o in (facts.get("opts") or [])]


class Flow:
    """One culture: its contexts, pages and per-flow bookkeeping."""

    def __init__(self, run, tag):
        self.r, self.tag, self.culture = run, tag, CULTURES[tag]
        self.rtl = tag == "he"
        self.pages = []

    def cp(self, case):
        return self.r.problems[case]

    def open(self, persona, **ctx_kw):
        """New context + real login + culture; returns ``(context, page, log)``.  Page errors, native dialogs and console errors are collected."""
        r = self.r
        context = r.ctx.new_context(**ctx_kw)
        uid = r.users[persona]
        r.lang_before.setdefault(uid, preferred_language(uid))
        page = ui.login(context, persona)
        r.lang_after_login.setdefault(uid, preferred_language(uid))
        set_culture(context, self.culture)               # AFTER the login: the login rewrites the cookie from the stored preference
        r.watch(page, f"{self.tag}/{persona}")
        return context, page, ui.NetLog(page)

    def login_in(self, context, persona):
        """Another persona in the SAME context (the same browser profile): drop the auth cookies, log in again."""
        r = self.r
        uid = r.users[persona]
        r.lang_before.setdefault(uid, preferred_language(uid))
        context.clear_cookies()
        page = ui.login(context, persona)
        r.lang_after_login.setdefault(uid, preferred_language(uid))
        set_culture(context, self.culture)
        r.watch(page, f"{self.tag}/{persona}")
        return page, ui.NetLog(page)

    def close(self, context):
        self.r.ctx.close_context(context, f"close {self.tag}")


class Run:
    def __init__(self, ctx):
        self.ctx = ctx
        self.ids = scn.Ids()
        self.w = db.clean_window(weeks=2)
        self.start = self.w.d(0)
        self.label = db.qa_label("ui01")
        self.users = {p: db.user_id(p) for p in PERSONAS}
        missing = [p for p, u in self.users.items() if u is None]
        if missing:
            raise RuntimeError(f"the snapshot lacks the personas {missing}")
        self.problems = {c: [] for c in CASES}
        self.lang_before, self.lang_after_login = {}, {}
        self.page_errors, self.dialogs, self.console_errors = [], [], []
        self.evidence = {"build": ctx.cfg.build_sha, "lane": common.LANE, "window": self.w.record(), "label": self.label, "users": dict(self.users),
                         "flows": {}, "matrix": {}, "shots": [], "observations": [], "deferred": {
                             "C6": "NT-18 (a dirty Free Text editor is saved before a mode switch, a refused save keeps the mode): the editor is UI-03; "
                                   "listed for UI-03's phase B, not stubbed here"}}
        i = self.ids
        self.urls = {
            "alhut_shift": i.shifts(self.start, "shift"),
            "alhut_person": i.shifts(self.start, "user"),
            "alhut_geo": i.shifts(self.start, "shift", tab=i.tab_geo),
            "text_shift": i.shifts(self.start, "shift", jt=i.jt_text),
            "chores": f"/Calendar/Chores?Start={self.start}",
            "oncall": f"/Calendar/OnCall?Start={self.start}",
            "overview": f"/Calendar/Overview?Start={self.start}",
            "team": f"/Calendar/Team?Start={self.start}",
        }
        self.alhut_key = f"shifts:{i.mol}:{i.jt}"
        self.text_key = f"shifts:{i.mol}:{i.jt_text}"
        self.initial_switch = None

    # ---- observation ------------------------------------------------------------------------------------------
    def watch(self, page, who):
        page.on("pageerror", lambda e, w=who: self.page_errors.append(f"{w}: {common.redact(str(e))[:200]}"))
        page.on("dialog", lambda d, w=who: (self.dialogs.append(f"{w}: {d.type}: {common.redact(d.message)[:120]}"), d.dismiss()))
        page.on("console", lambda m, w=who: self.console_errors.append(f"{w}: {common.redact(m.text)[:160]}") if m.type == "error" else None)

    # ---- the stored modes -------------------------------------------------------------------------------------
    def prefs(self, persona):
        """``{CalendarKey: Mode}`` of a persona (Mode: 0 regular, 1 quickEntry, 2 freeText)."""
        if not db.table_exists("UserCalendarModePreferences"):
            return {}
        rows = db.q("SELECT CalendarKey, Mode FROM UserCalendarModePreferences WHERE UserId = ? ORDER BY CalendarKey", (self.users[persona],))
        return {row["CalendarKey"]: row["Mode"] for row in rows}

    def all_pref_rows(self):
        return db.count("UserCalendarModePreferences") if db.table_exists("UserCalendarModePreferences") else 0

    def reset_prefs(self):
        if not db.table_exists("UserCalendarModePreferences"):
            return
        for uid in self.users.values():
            if db.count("UserCalendarModePreferences", "UserId = ?", (uid,)):
                db.fixture_write("DELETE FROM UserCalendarModePreferences WHERE UserId = ?", (uid,), label=self.label)

    def initial_flag(self):
        rows = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
        return None if not rows else bool(rows[0]["IsEnabled"])

    def set_switch(self, on):
        set_switch.set_flag(self.ctx.browser, FLAG, on)
        row = self.initial_flag()
        if row != on:
            raise AssertionError(f"SM_DB says {FLAG} IsEnabled={row} after the Owner page saved {on}")


# ------------------------------------------------------------------------------------------------------------------ small drivers
def facts(page):
    return page.evaluate(FACTS_JS)


def mode_requests(log):
    """``[(body dict, status)]`` of the POSTs to the Mode endpoint in ``log`` (in order)."""
    entries = log.dump()
    out, pending = [], []
    for e in entries:
        if not e["url"].startswith(MODE_URL):
            continue
        if e["dir"] == "req":
            try:
                body = json.loads(e["body"] or "{}")
            except ValueError:
                body = {}
            pending.append(body)
            out.append([body, None])
        elif e["dir"] == "resp":
            for item in out:
                if item[1] is None:
                    item[1] = e["status"]
                    break
    return [(b, s) for b, s in out]


def writes(log):
    """Non-GET requests of the page other than the Mode endpoint and the background noise."""
    return [e for e in log.dump() if e["dir"] == "req" and not e["url"].startswith(MODE_URL) and not any(n in e["url"] for n in NOISE)]


def pick(page, mode, root="#calendarModeSelector", expect_post=True, timeout=15000):
    """Click a selector option the way a user does.  With ``expect_post`` wait for the Mode response and return it (``None`` otherwise)."""
    opt = page.locator(f'{root} [data-calendar-mode-option="{mode}"]').first
    if not expect_post:
        opt.click(timeout=timeout)
        return None
    with ui.wait_response(page, MODE_URL, method="POST", timeout=timeout) as info:
        opt.click(timeout=timeout)
    return info.value


def check_pick(r, cp, where, resp, f, persona, mode, key_re):
    """A pick that stores: the Mode endpoint answered 204, the calendar key the page carries has the expected shape (``chores:N``, ``onduty:N``,
    ``overview:N``, ``team:N``, ``shifts:N:N``), and that key is stored for the persona with the picked mode (0 regular, 1 quickEntry, 2 freeText).
    ``f`` is the ``facts(page)`` taken BEFORE the pick."""
    key = (f["data"] or {}).get("calendarKey")
    check(cp, resp is not None and resp.status == 204, f"{where}: the pick answered {None if resp is None else resp.status}, expected 204")
    check(cp, bool(key) and re.fullmatch(key_re, key) is not None, f"{where}: the calendar key of the page is {key!r}, expected the shape {key_re!r}")
    stored = r.prefs(persona)
    check(cp, stored.get(key) == mode, f"{where}: stored {stored}, expected {key!r} -> {mode}")           # other keys may hold the Regular rows of earlier picks of the same case
    return key


def server_view(page, url):
    return page.evaluate(SERVER_JS, ui.base() + url if url.startswith("/") else url)


def toasts(page):
    return page.evaluate(TOASTS_JS)


def goto_ready(page, url):
    ui.goto(page, url)
    page.wait_for_function("() => !!document.getElementById('calendarModeSelector') || !!document.querySelector('.excel-calendar__table, .excel-calendar, .cal-toolbar')")
    page.wait_for_function("() => document.readyState === 'complete'")


def expect_selector(cp, where, f):
    """The prerequisite of every case: the page rendered the selector.  False (and a recorded problem) when it did not - the case then stops
    instead of waiting for controls that cannot exist (the RED run on a build without UI-01)."""
    ok = check(cp, f["htmlAttr"] == "on" and f["selector"], f"{where}: no <html data-calendar-modes=\"on\"> / #calendarModeSelector on the page "
                                                         f"(html attribute {f['htmlAttr']!r}, selector {f['selector']})")
    return ok


# The floating cell pencil (UI-02) shows only while the mouse hovers a cell, in the cell's bottom corner (the left one in RTL): the at-rest free point of ``ui.click_cell_body``
# can sit exactly there, so the arriving mouse brings the pencil under itself and the click opens Free Text instead of the Quick Entry input (he-IL, QA-02b1).  The point is therefore
# taken AFTER hovering it, centre-out, and must still be free of buttons / chips / badges.
HOVER_FREE_POINT_JS = """([rowId, date, x, y]) => {
  const cell = document.querySelector('.excel-calendar__cell[data-row-id="' + CSS.escape(rowId) + '"][data-date="' + CSS.escape(date) + '"]');
  const el = cell ? document.elementFromPoint(x, y) : null;
  return !!(el && cell.contains(el) && !el.closest('.excel-calendar__add-btn, .excel-calendar__assignment, button, a, select, .excel-calendar__badges, .excel-calendar__note, .excel-calendar__capacity-badge'));
}"""


def click_free_after_hover(page, row, date):
    ui.reveal_row(page, row)
    box = page.evaluate("""([rowId, date]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + CSS.escape(rowId) + '"][data-date="' + CSS.escape(date) + '"]');
        if (!c) return null; c.scrollIntoView({ block: 'center', inline: 'center' }); const r = c.getBoundingClientRect(); return { l: r.left, t: r.top, w: r.width, h: r.height }; }""", [row, date])
    if not box:
        raise RuntimeError(f"cell not found {row} {date}")
    for fy in (0.5, 0.35, 0.65, 0.25, 0.75, 0.15, 0.85):
        for fx in (0.5, 0.4, 0.6, 0.3, 0.7, 0.2, 0.8):
            x, y = box["l"] + box["w"] * fx, box["t"] + box["h"] * fy
            page.mouse.move(x, y)
            if page.evaluate(HOVER_FREE_POINT_JS, [row, date, x, y]):
                page.mouse.click(x, y)
                return
    raise RuntimeError(f"no free body point in cell {row} {date} after hovering it")


def open_qe_input(page, row, date):
    click_free_after_hover(page, row, date)
    page.locator("input.quick-entry-input").wait_for(state="visible")
    page.wait_for_function("() => { const i = document.querySelector('input.quick-entry-input'); return !!i && i._eligState !== 'loading'; }")


def close_qe_input(page):
    page.keyboard.press("Escape")
    page.wait_for_function("() => !document.querySelector('input.quick-entry-input')")


# ------------------------------------------------------------------------------------------------------------------ C1 - AC 2
def case_c1(r, fl):
    cp, tag, ids = fl.cp("C1"), fl.tag, r.ids
    r.reset_prefs()
    context, page, log = fl.open(MAIN)
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C1", {})
    try:
        with Section(cp, f"{tag}/C1/default"):
            ui.goto(page, r.urls["alhut_shift"])
            page.evaluate("(k) => localStorage.setItem(k, 'true')", LS_KEY)       # a flag a pre-UI-01 session left in this browser
            ui.goto(page, r.urls["alhut_shift"])
            f = facts(page)
            ev["default"] = {k: f[k] for k in ("htmlAttr", "selector", "role", "label", "opts", "cur", "eff", "qeWin", "toggleShown", "ls")}
            if not expect_selector(cp, f"{tag}/C1/default", f):
                return
            check(cp, f["role"] == "radiogroup" and f["label"] == resx("CalendarMode_Label", fl.culture), f"{tag}/C1: the group is {f['role']!r} labelled {f['label']!r}")
            check(cp, present(f) == list(MODES), f"{tag}/C1: the options are {present(f)}, expected {list(MODES)} (the assigner has all three)")
            want = [resx("CalendarMode_Regular", fl.culture), resx("QuickEntry_Toggle", fl.culture), resx("CalendarMode_FreeText", fl.culture)]
            check(cp, [o["text"] for o in f["opts"]] == want, f"{tag}/C1: the labels are {[o['text'] for o in f['opts']]}, expected {want}")
            check(cp, all(o["role"] == "radio" for o in f["opts"]), f"{tag}/C1: an option is not role=radio")
            check(cp, checked_of(f) == "regular" and f["cur"] == "regular" and f["eff"] == "regular", f"{tag}/C1: a user with no stored mode is not on Regular: {checked_of(f)} / {f['cur']} / {f['eff']}")
            check(cp, not f["qeWin"] and not f["qeApi"], f"{tag}/C1: Quick Entry is active although the stored mode is Regular (left-over localStorage flag {f['ls']!r})")
            check(cp, not f["toggleShown"], f"{tag}/C1: today's #quickEntryToggle is still visible next to the selector")
            check(cp, r.prefs(MAIN) == {}, f"{tag}/C1: the load stored a mode: {r.prefs(MAIN)}")
            check(cp, not mode_requests(log), f"{tag}/C1: the page load POSTed to the Mode endpoint: {mode_requests(log)}")
            ui.shot(page, f"ui01_{tag}_C1_default")

        with Section(cp, f"{tag}/C1/free-text-and-views"):
            before = len(mode_requests(log))
            resp = pick(page, "freeText")
            body = json.loads(common.redact(resp.request.post_data or "{}"))
            check(cp, resp.status == 204, f"{tag}/C1: the Mode POST answered {resp.status}, expected 204")
            f = facts(page)
            check(cp, body.get("mode") == "freeText" and body.get("scope") == f["data"].get("scope") and str(body.get("scope", "")).startswith(r.alhut_key),
                  f"{tag}/C1: the POST body is {body}, expected mode freeText and scope {f['data'].get('scope')!r} (a calendar of {r.alhut_key})")
            check(cp, len(mode_requests(log)) - before == 1, f"{tag}/C1: one pick sent {len(mode_requests(log)) - before} Mode requests")
            check(cp, checked_of(f) == "freeText" and f["cur"] == "freeText" and f["eff"] == "freeText", f"{tag}/C1: after the pick: checked {checked_of(f)}, current {f['cur']}, effective {f['eff']}")
            check(cp, [o["tabindex"] for o in f["opts"] if o["checked"]] == ["0"] and all(o["tabindex"] == "-1" for o in f["opts"] if not o["checked"]),
                  f"{tag}/C1: tabindex is not 0 only on the checked option: {[(o['mode'], o['tabindex']) for o in f['opts']]}")
            check(cp, not f["qeWin"], f"{tag}/C1: Quick Entry is on in Free Text mode")
            check(cp, r.prefs(MAIN) == {r.alhut_key: 2}, f"{tag}/C1: stored modes are {r.prefs(MAIN)}, expected {{{r.alhut_key!r}: 2}}")
            check(cp, f["ls"] == "true", f"{tag}/C1: the legacy localStorage flag was rewritten: {f['ls']!r}")

            before = len(mode_requests(log))
            pick(page, "freeText", expect_post=False)
            check(cp, ui.observe(page, "() => false", ms=800) is False and len(mode_requests(log)) == before,
                  f"{tag}/C1: clicking the CHECKED option sent a Mode request")

            nav = page.locator('.cal-toolbar__toggle-group a[href*="Mode=user"]').first
            with page.expect_navigation(wait_until="domcontentloaded"):
                nav.click()
            page.wait_for_load_state("networkidle")
            check(cp, "Mode=user" in page.url, f"{tag}/C1: the By Person link did not open By Person: {page.url}")
            f = facts(page)
            srv = server_view(page, page.url)
            ev["byPerson"] = {"checked": checked_of(f), "server": srv["opts"], "serverMode": srv["mode"]}
            check(cp, checked_of(f) == "freeText" and f["cur"] == "freeText", f"{tag}/C1: By Person lost the mode: checked {checked_of(f)}, current {f['cur']}")
            check(cp, srv["selector"] and [o[0] for o in srv["opts"] if o[1] == "true"] == ["freeText"] and srv["mode"] == "freeText",
                  f"{tag}/C1: the HTML the SERVER sent for By Person does not carry Free Text (a flicker): {srv}")
            check(cp, len(mode_requests(log)) - before == 0, f"{tag}/C1: loading By Person POSTed to the Mode endpoint")

            page.reload(wait_until="domcontentloaded")
            page.wait_for_load_state("networkidle")
            f = facts(page)
            check(cp, checked_of(f) == "freeText", f"{tag}/C1: a reload lost the mode: {checked_of(f)}")

            goto_ready(page, r.urls["alhut_geo"])
            f = facts(page)
            ev["geo"] = {"checked": checked_of(f), "cur": f["cur"], "freeTextAvailable": (f["data"] or {}).get("freeTextAvailable")}
            check(cp, f["cur"] == "freeText", f"{tag}/C1: the tab 'Geo' of the same calendar does not share the stored mode: current {f['cur']}")
            check(cp, (checked_of(f) == "freeText") == ((f["data"] or {}).get("freeTextAvailable") == "true"),
                  f"{tag}/C1: the tab page checks {checked_of(f)} with Free Text available={(f['data'] or {}).get('freeTextAvailable')}: the stored mode must show exactly where it is offered")

        with Section(cp, f"{tag}/C1/other-calendars"):
            goto_ready(page, r.urls["chores"])
            f = facts(page)
            check(cp, checked_of(f) == "regular" and f["cur"] == "regular", f"{tag}/C1: Chores is not Regular for a user who never picked a mode there: {checked_of(f)} / {f['cur']}")
            goto_ready(page, r.urls["text_shift"])
            f = facts(page)
            check(cp, checked_of(f) == "regular", f"{tag}/C1: the Text calendar is not Regular by default: {checked_of(f)}")
            resp = pick(page, "quickEntry")
            check(cp, resp.status == 204, f"{tag}/C1: Quick Entry pick on the Text calendar answered {resp.status}")
            f = facts(page)
            check(cp, checked_of(f) == "quickEntry" and f["qeWin"] and f["qeApi"], f"{tag}/C1: Quick Entry is not active on the Text calendar after the pick: {checked_of(f)} / window {f['qeWin']} / api {f['qeApi']}")
            check(cp, r.prefs(MAIN) == {r.alhut_key: 2, r.text_key: 1}, f"{tag}/C1: stored modes are {r.prefs(MAIN)}, expected Alhut 2 and Text 1")
            check(cp, f["ls"] == "true", f"{tag}/C1: Quick Entry rewrote the legacy localStorage flag: {f['ls']!r}")
            ui.shot(page, f"ui01_{tag}_C1_text_quick_entry")
            goto_ready(page, r.urls["alhut_shift"])
            f = facts(page)
            check(cp, checked_of(f) == "freeText" and not f["qeWin"], f"{tag}/C1: Alhut changed when the Text calendar was set: {checked_of(f)} / QE {f['qeWin']}")
            goto_ready(page, r.urls["text_shift"])
            f = facts(page)
            check(cp, checked_of(f) == "quickEntry" and f["qeWin"], f"{tag}/C1: the Text calendar did not come back as Quick Entry (active={f['qeWin']}): {checked_of(f)}")

        with Section(cp, f"{tag}/C1/second-persona-same-profile"):
            page2, log2 = fl.login_in(context, SECOND)
            goto_ready(page2, r.urls["alhut_shift"])
            f = facts(page2)
            ev["second"] = {"checked": checked_of(f), "offered": present(f), "ls": f["ls"], "qeWin": f["qeWin"]}
            if expect_selector(cp, f"{tag}/C1/second", f):
                check(cp, checked_of(f) == "regular" and f["cur"] == "regular", f"{tag}/C1: a second persona on the same profile does not see Regular: {checked_of(f)}")
                check(cp, not f["qeWin"] and f["ls"] == "true", f"{tag}/C1: the second persona got Quick Entry from the browser's flag (active {f['qeWin']}, flag {f['ls']!r})")
            goto_ready(page2, r.urls["text_shift"])
            f = facts(page2)
            check(cp, checked_of(f) == "regular" and not f["qeWin"], f"{tag}/C1: the second persona sees the first one's Text calendar mode: {checked_of(f)} / QE {f['qeWin']}")
            page3, _ = fl.login_in(context, MAIN)
            goto_ready(page3, r.urls["alhut_shift"])
            f = facts(page3)
            check(cp, checked_of(f) == "freeText", f"{tag}/C1: the first persona's Free Text did not survive a login of another persona: {checked_of(f)}")
            pick(page3, "regular")
            check(cp, r.prefs(MAIN).get(r.alhut_key) == 0 and facts(page3)["eff"] == "regular", f"{tag}/C1: back to Regular was not stored: {r.prefs(MAIN)}")
            check(cp, r.prefs(SECOND) == {}, f"{tag}/C1: the second persona has stored modes: {r.prefs(SECOND)}")
    finally:
        fl.close(context)
        r.reset_prefs()


# ------------------------------------------------------------------------------------------------------------------ C2 - NT-62
def case_c2(r, fl):
    cp, tag, ids = fl.cp("C2"), fl.tag, r.ids
    r.reset_prefs()
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C2", {})
    if tag == "en":
        with Section(cp, f"{tag}/C2/matrix"):
            matrix_rows = {}
            for persona in (MAIN, SECOND, NOTE_WRITER, VIEWER, TRAINEE):
                context, page, _ = fl.open(persona)
                try:
                    for view in ("alhut_shift", "alhut_person", "chores", "oncall", "overview", "team"):
                        ui.goto(page, r.urls[view])
                        f = facts(page)
                        cell = {"selector": f["selector"], "present": present(f), "offered": offered(f), "toggle": f["toggle"], "toggleCanAssign": f["toggleCanAssign"],
                                "selectorCanAssign": (f["data"] or {}).get("canAssign"), "freeText": (f["data"] or {}).get("freeTextAvailable"),
                                "qeAvail": (f["data"] or {}).get("quickEntryAvailable"), "legacy": (f["data"] or {}).get("legacyChoreNoteMode"),
                                "checked": checked_of(f), "hidden": f["hiddenAttr"]}
                        matrix_rows[f"{persona}/{view}"] = cell
                        where = f"{tag}/C2/{persona}/{view}"
                        if not expect_selector(cp, where, f):
                            continue
                        if view == "chores":
                            # R112: with modes on Quick Entry on Chores needs the toggle AND CanEdit
                            want_qe = f["toggle"] and f["toggleCanAssign"] == "true"
                        else:
                            want_qe = f["toggle"]
                        check(cp, ("quickEntry" in present(f)) == want_qe,
                              f"{where}: Quick Entry option {'present' if 'quickEntry' in present(f) else 'absent'}, today's toggle {'renders' if f['toggle'] else 'is absent'} (data-can-assign {f['toggleCanAssign']!r})")
                        if f["toggle"]:
                            check(cp, (f["data"] or {}).get("canAssign") == f["toggleCanAssign"], f"{where}: selector data-can-assign {(f['data'] or {}).get('canAssign')!r} differs from the toggle's {f['toggleCanAssign']!r}")
                        check(cp, (f["data"] or {}).get("legacyChoreNoteMode") == "false", f"{where}: data-legacy-chore-note-mode is {(f['data'] or {}).get('legacyChoreNoteMode')!r} with modes on")
                        check(cp, ("freeText" in present(f)) == ((f["data"] or {}).get("freeTextAvailable") == "true"), f"{where}: the Free Text option and data-free-text-available disagree")
                        if view == "team":
                            check(cp, "freeText" not in present(f), f"{where}: Team offers Free Text")
                        check(cp, bool(f["hiddenAttr"]) == (len(offered(f)) < 2), f"{where}: the group is {'hidden' if f['hiddenAttr'] else 'shown'} with {len(offered(f))} offered option(s) (a one-option group is not offered)")
                finally:
                    fl.close(context)
            ev["matrix"] = matrix_rows
            r.evidence["matrix"] = matrix_rows
            # the viewer: no writable anchor on Shifts / Chores / On-Call -> no Free Text
            for view in ("alhut_shift", "alhut_person", "chores"):
                cell = matrix_rows.get(f"{VIEWER}/{view}") or {}
                check(cp, cell.get("selector") and "freeText" not in cell.get("present", []), f"{tag}/C2: the viewer {VIEWER} is offered Free Text on {view}: {cell.get('present')}")
            for view in ("overview", "team"):
                cell = matrix_rows.get(f"{VIEWER}/{view}") or {}
                check(cp, "quickEntry" not in cell.get("present", []), f"{tag}/C2: the viewer {VIEWER} is offered Quick Entry on {view} where today's toggle is absent: {cell.get('present')}")
            admin = matrix_rows.get(f"{MAIN}/alhut_shift") or {}
            check(cp, admin.get("present") == list(MODES), f"{tag}/C2: the molecule admin is not offered all three modes on Shifts: {admin.get('present')}")

    with Section(cp, f"{tag}/C2/coarse-pointer"):
        # stored Quick Entry (through a normal context, the selector's own pick), then the same page on a touch-only context
        context, page, log = fl.open(MAIN)
        try:
            goto_ready(page, r.urls["text_shift"])
            f = facts(page)
            if not expect_selector(cp, f"{tag}/C2/coarse", f):
                return
            pick(page, "quickEntry")
            check(cp, r.prefs(MAIN) == {r.text_key: 1}, f"{tag}/C2: Quick Entry was not stored for the Text calendar: {r.prefs(MAIN)}")
            page.reload(wait_until="domcontentloaded")
            page.wait_for_load_state("networkidle")
            fine = facts(page)
            ev["fine"] = {"checked": checked_of(fine), "qe": fine["qeWin"], "finePointer": fine["finePointer"]}
            check(cp, checked_of(fine) == "quickEntry" and fine["qeWin"], f"{tag}/C2: with a fine pointer the stored Quick Entry is not active: {checked_of(fine)} / {fine['qeWin']}")
        finally:
            fl.close(context)
        context, page, log = fl.open(MAIN, has_touch=True, is_mobile=True, viewport={"width": 1024, "height": 800})
        try:
            goto_ready(page, r.urls["text_shift"])
            f = facts(page)
            ev["coarse"] = {"finePointer": f["finePointer"], "checked": checked_of(f), "cur": f["cur"], "eff": f["eff"], "present": present(f), "offered": offered(f), "qe": f["qeWin"]}
            if expect_selector(cp, f"{tag}/C2/coarse", f):
                check(cp, not f["finePointer"], f"{tag}/C2: the touch context still reports a fine pointer - the case proves nothing")
                check(cp, f["cur"] == "quickEntry", f"{tag}/C2: the STORED mode is not shown to the router on the touch device: current {f['cur']}")
                check(cp, f["eff"] == "regular" and checked_of(f) == "regular", f"{tag}/C2: stored Quick Entry on a touch-only device: effective {f['eff']}, checked {checked_of(f)}, expected regular")
                check(cp, "quickEntry" not in offered(f), f"{tag}/C2: the Quick Entry option is offered on a touch-only device: {offered(f)}")
                check(cp, not f["qeWin"] and not f["qeApi"], f"{tag}/C2: Quick Entry is active on a touch-only device")
                check(cp, r.prefs(MAIN) == {r.text_key: 1}, f"{tag}/C2: opening the page on the touch device changed the stored mode: {r.prefs(MAIN)}")
                check(cp, not mode_requests(log), f"{tag}/C2: opening the page on the touch device POSTed a mode: {mode_requests(log)}")
                # choosing another mode there is allowed and stored; the stored Quick Entry is replaced only by a deliberate pick
                ui.shot(page, f"ui01_{tag}_C2_touch_selector")
        finally:
            fl.close(context)
    r.reset_prefs()


# ------------------------------------------------------------------------------------------------------------------ C3 - R112
def case_c3(r, fl):
    cp, tag, ids = fl.cp("C3"), fl.tag, r.ids
    r.reset_prefs()
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C3", {})
    row = ids.row_user()
    with Section(cp, f"{tag}/C3/note-writer-chores"):
        context, page, log = fl.open(NOTE_WRITER)
        try:
            goto_ready(page, r.urls["chores"])
            f = facts(page)
            ev["noteWriter"] = {"present": present(f), "toggle": f["toggle"], "toggleCanAssign": f["toggleCanAssign"], "data": f["data"]}
            if expect_selector(cp, f"{tag}/C3/note-writer", f):
                check(cp, f["toggle"] and f["toggleCanAssign"] == "false",
                      f"{tag}/C3: the precondition is gone - {NOTE_WRITER} must be a Chores note writer WITHOUT CanEdit (toggle {f['toggle']}, data-can-assign {f['toggleCanAssign']!r})")
                check(cp, "quickEntry" not in present(f), f"{tag}/C3 (R112): a Chores note writer without CanEdit is offered Quick Entry: {present(f)}")
                check(cp, (f["data"] or {}).get("quickEntryAvailable") == "false" and (f["data"] or {}).get("legacyChoreNoteMode") == "false",
                      f"{tag}/C3: quick-entry-available={(f['data'] or {}).get('quickEntryAvailable')!r}, legacy-chore-note-mode={(f['data'] or {}).get('legacyChoreNoteMode')!r}")
                check(cp, "freeText" in present(f) or (f["data"] or {}).get("freeTextAvailable") == "false", f"{tag}/C3: Free Text option / flag disagree: {present(f)}")
                # no legacy note box on a plain click with modes on (the note writer writes through Free Text / Add note)
                # the absence check below is only worth something if a click was really made: a missed click is a problem, not a pass (its positive control is
                # C9's "chores-note-box": the same click with the switch off opens the note box)
                if check(cp, page.locator(f'tr[data-row-id="{row}"]').count() > 0, f"{tag}/C3: the Chores row {row} is not on the page - the body click could not be made"):
                    try:
                        pt = ui.click_cell_body(page, row, r.w.d(4))
                    except RuntimeError as ex:
                        ev["bodyClick"] = {"clicked": False, "error": str(ex)[:160]}
                        check(cp, False, f"{tag}/C3 (R112): the body click on Chores could not be made, so 'no legacy note box' is unproven: {str(ex)[:160]}")
                    else:
                        opened = ui.observe(page, "() => !!document.querySelector('input.quick-entry-input')", ms=1500)
                        ev["bodyClick"] = {"clicked": True, "at": {k: pt.get(k) for k in ("x", "y")}, "noteBoxOpened": opened}
                        check(cp, not opened, f"{tag}/C3 (R112): a body click on Chores opened the legacy note box with modes on")
                        check(cp, not writes(log), f"{tag}/C3: the body click wrote: {writes(log)}")
            goto_ready(page, r.urls["alhut_shift"])
            f = facts(page)
            if expect_selector(cp, f"{tag}/C3/note-writer-shifts", f):
                check(cp, ("quickEntry" in present(f)) == f["toggle"], f"{tag}/C3: on Shifts the note writer's Quick Entry option does not follow today's toggle ({present(f)}, toggle {f['toggle']})")
        finally:
            fl.close(context)

    with Section(cp, f"{tag}/C3/chore-doer-free-text"):
        # R112's other half: a Chores note writer WITHOUT CanEdit who is on the roster has no Quick Entry but writes through Free Text mode
        context, page, log = fl.open(CHORE_DOER)
        try:
            goto_ready(page, r.urls["chores"])
            f = facts(page)
            ev["choreDoer"] = {"present": present(f), "toggle": f["toggle"], "toggleCanAssign": f["toggleCanAssign"], "data": f["data"]}
            if expect_selector(cp, f"{tag}/C3/chore-doer", f):
                check(cp, f["toggle"] and f["toggleCanAssign"] == "false",
                      f"{tag}/C3: the precondition is gone - {CHORE_DOER} must see today's Chores toggle WITHOUT CanEdit (toggle {f['toggle']}, data-can-assign {f['toggleCanAssign']!r})")
                check(cp, present(f) == ["regular", "freeText"], f"{tag}/C3 (R112): a roster Chores note writer without CanEdit is offered {present(f)}, expected ['regular', 'freeText'] (no Quick Entry)")
                check(cp, (f["data"] or {}).get("quickEntryAvailable") == "false" and (f["data"] or {}).get("legacyChoreNoteMode") == "false",
                      f"{tag}/C3: quick-entry-available={(f['data'] or {}).get('quickEntryAvailable')!r}, legacy-chore-note-mode={(f['data'] or {}).get('legacyChoreNoteMode')!r}")
                if "freeText" in present(f):
                    resp = pick(page, "freeText")
                    key = (f["data"] or {}).get("calendarKey")
                    check(cp, resp.status == 204 and r.prefs(CHORE_DOER) == {key: 2}, f"{tag}/C3: Free Text on Chores answered {resp.status}, stored {r.prefs(CHORE_DOER)} (calendar {key!r})")
                    g = facts(page)
                    check(cp, checked_of(g) == "freeText" and g["eff"] == "freeText" and not g["qeWin"], f"{tag}/C3: Free Text on Chores is not the effective mode: {checked_of(g)} / {g['eff']} / QE {g['qeWin']}")
        finally:
            fl.close(context)
        r.reset_prefs()

    with Section(cp, f"{tag}/C3/assigner-quick-entry"):
        context, page, log = fl.open(MAIN)
        try:
            for name, url, cell_row, has_chore in (("chores", r.urls["chores"], row, True), ("shifts-by-person", r.urls["alhut_person"], row, False)):
                goto_ready(page, url)
                f = facts(page)
                if not expect_selector(cp, f"{tag}/C3/{name}", f):
                    continue
                check(cp, (f["data"] or {}).get("canAssign") == "true" and f["toggleCanAssign"] == "true", f"{tag}/C3/{name}: the assigner's data-can-assign is {(f['data'] or {}).get('canAssign')!r} / toggle {f['toggleCanAssign']!r}")
                resp = pick(page, "quickEntry")
                check_pick(r, cp, f"{tag}/C3/{name}", resp, f, MAIN, 1, r"chores:\d+" if has_chore else r"shifts:\d+:\d+")
                f = facts(page)
                check(cp, f["qeWin"] and f["qeApi"] and checked_of(f) == "quickEntry", f"{tag}/C3/{name}: Quick Entry did not become active: {checked_of(f)} / {f['qeWin']}")
                wl = len(log.entries)
                open_qe_input(page, cell_row, r.w.d(2))
                inp = page.locator("input.quick-entry-input")
                inp.fill("/")
                page.wait_for_function("() => !!document.querySelector('.quick-entry-dropdown')")
                dd = page.evaluate(DROPDOWN_JS)
                cmds = [i["text"] for i in (dd or {"items": []})["items"] if i["command"]]
                ev[f"{name}Palette"] = cmds
                check(cp, len(cmds) >= 1, f"{tag}/C3/{name}: typing '/' offers no command palette to the assigner: {dd}")
                if has_chore:
                    inp.fill("zzqq chore")
                    page.wait_for_function("() => { const i = document.querySelector('input.quick-entry-input'); return !!i && i.value === 'zzqq chore'; }")
                    dd = page.evaluate(DROPDOWN_JS)
                    label = resx("QuickEntry_CreateChore", fl.culture)
                    texts = [i["text"] for i in (dd or {"items": []})["items"] if i["textEntry"] and not i["dayNote"]]
                    ev["createChore"] = texts
                    check(cp, any(label in t for t in texts), f"{tag}/C3/{name}: the 'Create chore' fallback ({label!r}) is not offered to the assigner: {texts}")
                close_qe_input(page)
                check(cp, not [w for w in log.entries[wl:] if w["dir"] == "req" and not w["url"].startswith(MODE_URL) and not any(n in w["url"] for n in NOISE)],
                      f"{tag}/C3/{name}: opening and closing the input wrote something")
                resp = pick(page, "regular")
                check(cp, resp.status == 204, f"{tag}/C3/{name}: the pick back to Regular answered {resp.status}, expected 204")
        finally:
            fl.close(context)

    with Section(cp, f"{tag}/C3/overview-team-no-assign"):
        context, page, log = fl.open(MAIN)
        try:
            for name in ("overview", "team"):
                goto_ready(page, r.urls[name])
                f = facts(page)
                if not expect_selector(cp, f"{tag}/C3/{name}", f):
                    continue
                check(cp, (f["data"] or {}).get("canAssign") == "false", f"{tag}/C3/{name}: data-can-assign is {(f['data'] or {}).get('canAssign')!r}, Overview and Team never assign")
                check(cp, "quickEntry" in present(f), f"{tag}/C3/{name}: the time-off Quick Entry option is missing for the molecule admin: {present(f)}")
                resp = pick(page, "quickEntry")
                check_pick(r, cp, f"{tag}/C3/{name}", resp, f, MAIN, 1, r"team:\d+" if name == "team" else r"overview:\d+")       # Team keys on the desk: team:{desk}
                check(cp, facts(page)["qeWin"], f"{tag}/C3/{name}: Quick Entry did not become active")
                if name == "overview":
                    open_qe_input(page, ids.row_user(), r.w.d(3))
                    page.locator("input.quick-entry-input").fill("/")
                    page.wait_for_function("() => { const i = document.querySelector('input.quick-entry-input'); return !!i && i.value === '/'; }")
                    dd = page.evaluate(DROPDOWN_JS)
                    cmds = [i["text"] for i in (dd or {"items": []})["items"] if i["command"]]
                    ev["overviewSlash"] = {"dropdown": None if dd is None else [i["text"] for i in dd["items"]]}
                    check(cp, not cmds, f"{tag}/C3/overview: Quick Entry on Overview offers assign commands: {cmds}")
                    page.locator("input.quick-entry-input").fill("zzqq chore")
                    page.wait_for_function("() => { const i = document.querySelector('input.quick-entry-input'); return !!i && i.value === 'zzqq chore'; }")
                    dd = page.evaluate(DROPDOWN_JS)
                    label = resx("QuickEntry_CreateChore", fl.culture)
                    check(cp, not any(label in i["text"] for i in (dd or {"items": []})["items"]), f"{tag}/C3/overview: Quick Entry on Overview offers 'Create chore'")
                    close_qe_input(page)
                resp = pick(page, "regular")
                check(cp, resp.status == 204, f"{tag}/C3/{name}: the pick back to Regular answered {resp.status}, expected 204")
            check(cp, not writes(log), f"{tag}/C3/overview-team: wrote something: {writes(log)}")
        finally:
            fl.close(context)

    with Section(cp, f"{tag}/C3/oncall-pick"):
        # On-Call: the pick of the assigner is stored under onduty:{area} (the key shape of CalendarRef.OnDuty)
        r.reset_prefs()
        context, page, log = fl.open(MAIN)
        try:
            goto_ready(page, r.urls["oncall"])
            f = facts(page)
            if expect_selector(cp, f"{tag}/C3/oncall", f):
                check(cp, "quickEntry" in present(f), f"{tag}/C3/oncall: Quick Entry is not offered to the molecule admin on On-Call: {present(f)}")
                resp = pick(page, "quickEntry")
                check_pick(r, cp, f"{tag}/C3/oncall", resp, f, MAIN, 1, r"onduty:\d+")
                resp = pick(page, "regular")
                check(cp, resp.status == 204, f"{tag}/C3/oncall: the pick back to Regular answered {resp.status}, expected 204")
        finally:
            fl.close(context)
    r.reset_prefs()


# ------------------------------------------------------------------------------------------------------------------ C4 - Just Mine
def case_c4(r, fl):
    cp, tag = fl.cp("C4"), fl.tag
    r.reset_prefs()
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C4", {})
    context, page, log = fl.open(MAIN)
    try:
        with Section(cp, f"{tag}/C4/just-mine"):
            goto_ready(page, r.urls["alhut_shift"])
            if not expect_selector(cp, f"{tag}/C4", facts(page)):
                return
            pick(page, "quickEntry")
            check(cp, r.prefs(MAIN) == {r.alhut_key: 1}, f"{tag}/C4: Quick Entry was not stored: {r.prefs(MAIN)}")
            log.clear()
            goto_ready(page, r.urls["alhut_shift"] + "&JustMine=True")
            f = facts(page)
            shown = ui.observe(page, "() => document.querySelectorAll('.toast-container .toast').length > 0", ms=2500)
            ev["load"] = {"checked": checked_of(f), "cur": f["cur"], "eff": f["eff"], "qe": f["qeWin"], "toast": shown, "toasts": toasts(page)}
            check(cp, not shown, f"{tag}/C4: a stored Quick Entry under Just Mine toasted on load (a toast loop): {toasts(page)}")
            check(cp, f["cur"] == "quickEntry" and f["eff"] == "regular" and checked_of(f) == "regular", f"{tag}/C4: under Just Mine the stored mode is {f['cur']}, effective {f['eff']}, checked {checked_of(f)}; expected quickEntry / regular / regular")
            check(cp, not f["qeWin"] and not f["qeApi"], f"{tag}/C4: Quick Entry is active under Just Mine")
            check(cp, r.prefs(MAIN) == {r.alhut_key: 1} and not mode_requests(log), f"{tag}/C4: loading under Just Mine changed or POSTed a mode: {r.prefs(MAIN)} / {mode_requests(log)}")

            pick(page, "quickEntry", expect_post=False)
            page.wait_for_function("() => document.querySelectorAll('.toast-container .toast').length >= 1")
            ts = toasts(page)
            ev["click"] = ts
            want = resx("QuickEntry_DisabledJustMine", fl.culture)
            check(cp, len(ts) == 1 and ts[0]["text"] == want, f"{tag}/C4: clicking Quick Entry under Just Mine shows {ts}, expected one toast {want!r}")
            more = ui.observe(page, "() => document.querySelectorAll('.toast-container .toast').length > 1", ms=1500)
            check(cp, not more, f"{tag}/C4: the Just Mine toast repeats (a loop)")
            f = facts(page)
            check(cp, f["cur"] == "quickEntry" and f["eff"] == "regular" and not f["qeWin"] and r.prefs(MAIN) == {r.alhut_key: 1} and not mode_requests(log),
                  f"{tag}/C4: the refused click changed something: current {f['cur']}, effective {f['eff']}, QE {f['qeWin']}, stored {r.prefs(MAIN)}, requests {mode_requests(log)}")
            # the other modes work under Just Mine
            pick(page, "freeText")
            check(cp, r.prefs(MAIN) == {r.alhut_key: 2} and facts(page)["eff"] == "freeText", f"{tag}/C4: Free Text under Just Mine was not applied / stored: {r.prefs(MAIN)}")
    finally:
        fl.close(context)
        r.reset_prefs()


# ------------------------------------------------------------------------------------------------------------------ C5 - 412 px, contrast
def contrast_check(cp, where, page, minimum=4.5):
    data = page.evaluate(CONTRAST_JS)
    if not data:
        cp.append(f"{where}: no selector to measure")
        return None
    for o in data["options"]:
        check(cp, o["ratio"] >= minimum, f"{where}: {data['theme']} theme, option {o['mode']} (checked={o['checked']}) has contrast {o['ratio']} ({o['color']} on {o['bg']}), minimum {minimum}")
    return data


def case_c5(r, fl):
    cp, tag = fl.cp("C5"), fl.tag
    r.reset_prefs()
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C5", {})
    with Section(cp, f"{tag}/C5/contrast"):
        context, page, log = fl.open(MAIN)
        try:
            goto_ready(page, r.urls["alhut_shift"])
            if expect_selector(cp, f"{tag}/C5/contrast", facts(page)):
                pick(page, "freeText")
                ev["contrast"] = {}
                for theme in ("light", "dark"):
                    page.evaluate("(t) => document.documentElement.setAttribute('data-theme', t)", theme)
                    ev["contrast"][theme] = contrast_check(cp, f"{tag}/C5", page)
                    page.locator("#calendarModeSelector").screenshot(path=os.path.join(common.evid_dir(), f"ui01_{tag}_C5_selector_{theme}.png"))
                    r.evidence["shots"].append(f"ui01_{tag}_C5_selector_{theme}.png")
                page.evaluate("() => document.documentElement.setAttribute('data-theme', 'light')")
        finally:
            fl.close(context)
        r.reset_prefs()

    with Section(cp, f"{tag}/C5/sheet-412"):
        context, page, log = fl.open(MAIN, viewport={"width": 412, "height": 915})
        try:
            for name in ("alhut_shift", "chores", "oncall", "overview"):
                goto_ready(page, r.urls[name])
                f = facts(page)
                if not expect_selector(cp, f"{tag}/C5/{name}", f):
                    continue
                inbar = page.evaluate("() => { const el = document.querySelector('.cal-toolbar #calendarModeSelector'); return el ? { shown: el.offsetParent !== null, display: getComputedStyle(el).display } : null; }")
                check(cp, inbar is not None and not inbar["shown"], f"{tag}/C5/{name}: at 412 px the selector is still in the toolbar: {inbar}")
                check(cp, not f["toggleShown"], f"{tag}/C5/{name}: today's Quick Entry toggle is visible at 412 px")
                page.locator(".cal-toolbar__overflow-trigger").first.click()
                page.wait_for_function("() => { const s = document.getElementById('calendarToolsSheet'); return !!s && !s.hidden && s.classList.contains('bottom-sheet--open'); }")
                sheet = page.evaluate(r"""() => { const b = document.getElementById('calendarToolsSheetBody'); const g = b ? b.querySelector('.cal-mode-selector') : null;
                    return { groups: b ? b.querySelectorAll('.cal-mode-selector').length : 0, shown: !!g && g.offsetParent !== null, ids: b ? b.querySelectorAll('[id]').length : 0,
                             selectorIds: document.querySelectorAll('#calendarModeSelector').length, toggleShown: Array.from(b ? b.querySelectorAll('.quick-entry-toggle') : []).some(e => e.offsetParent !== null),
                             opts: g ? Array.from(g.querySelectorAll('[data-calendar-mode-option]')).map(o => { const r = o.getBoundingClientRect(); return { mode: o.getAttribute('data-calendar-mode-option'), shown: o.offsetParent !== null, h: Math.round(r.height), w: Math.round(r.width), checked: o.getAttribute('aria-checked') === 'true' }; }) : [] }; }""")
                ev.setdefault("sheet", {})[name] = sheet
                check(cp, sheet["groups"] == 1 and sheet["shown"], f"{tag}/C5/{name}: the Tools sheet holds {sheet['groups']} selector(s), shown={sheet['shown']}")
                check(cp, sheet["selectorIds"] == 1 and sheet["ids"] == 0, f"{tag}/C5/{name}: duplicate ids ({sheet['selectorIds']} #calendarModeSelector, {sheet['ids']} ids in the sheet)")
                check(cp, not sheet["toggleShown"], f"{tag}/C5/{name}: a Quick Entry toggle clone is shown in the sheet")
                small = [o for o in sheet["opts"] if o["shown"] and o["h"] < 44]
                check(cp, not small, f"{tag}/C5/{name}: sheet targets under 44 px: {small}")
                if name == "alhut_shift":
                    page.screenshot(path=os.path.join(common.evid_dir(), f"ui01_{tag}_C5_sheet_412.png"))
                    r.evidence["shots"].append(f"ui01_{tag}_C5_sheet_412.png")
                    contrast_check(cp, f"{tag}/C5/sheet", page)
                    resp = pick(page, "freeText", root="#calendarToolsSheetBody")
                    check(cp, resp.status == 204, f"{tag}/C5: a pick in the sheet answered {resp.status}")
                    page.wait_for_function("() => { const s = document.getElementById('calendarToolsSheet'); return !!s && s.hidden && !s.classList.contains('bottom-sheet--open'); }")
                    f = facts(page)
                    check(cp, checked_of(f) == "freeText" and f["eff"] == "freeText" and r.prefs(MAIN) == {r.alhut_key: 2}, f"{tag}/C5: the sheet pick did not apply: {checked_of(f)} / {r.prefs(MAIN)}")
                    page.locator(".cal-toolbar__overflow-trigger").first.click()
                    page.wait_for_function("() => { const s = document.getElementById('calendarToolsSheet'); return !!s && !s.hidden; }")
                    again = page.evaluate("() => Array.from(document.querySelectorAll('#calendarToolsSheetBody [data-calendar-mode-option]')).filter(o => o.getAttribute('aria-checked') === 'true').map(o => o.getAttribute('data-calendar-mode-option'))")
                    check(cp, again == ["freeText"], f"{tag}/C5: the re-opened sheet checks {again}, expected ['freeText']")
                    resp = pick(page, "quickEntry", root="#calendarToolsSheetBody")
                    page.wait_for_function("() => { const s = document.getElementById('calendarToolsSheet'); return !!s && s.hidden; }")
                    f = facts(page)
                    check(cp, f["qeWin"] and checked_of(f) == "quickEntry", f"{tag}/C5: Quick Entry from the sheet is not active: {checked_of(f)} / {f['qeWin']}")
                    page.locator(".cal-toolbar__overflow-trigger").first.click()
                    page.wait_for_function("() => { const s = document.getElementById('calendarToolsSheet'); return !!s && !s.hidden; }")
                    pick(page, "regular", root="#calendarToolsSheetBody")
                    page.wait_for_function("() => { const s = document.getElementById('calendarToolsSheet'); return !!s && s.hidden; }")
                else:
                    page.evaluate("() => window.CalendarToolsOverflow.close()")
        finally:
            fl.close(context)
        r.reset_prefs()

    with Section(cp, f"{tag}/C5/sheet-412-touch"):
        context, page, log = fl.open(MAIN, viewport={"width": 412, "height": 915}, has_touch=True, is_mobile=True)
        try:
            goto_ready(page, r.urls["alhut_shift"])
            f = facts(page)
            if expect_selector(cp, f"{tag}/C5/touch", f):
                page.locator(".cal-toolbar__overflow-trigger").first.tap()
                page.wait_for_function("() => { const s = document.getElementById('calendarToolsSheet'); return !!s && !s.hidden; }")
                opts = page.evaluate("() => Array.from(document.querySelectorAll('#calendarToolsSheetBody [data-calendar-mode-option]')).filter(o => o.offsetParent !== null).map(o => o.getAttribute('data-calendar-mode-option'))")
                ev["touchSheet"] = opts
                check(cp, opts == ["regular", "freeText"], f"{tag}/C5/touch: the touch sheet offers {opts}, expected ['regular', 'freeText'] (no Quick Entry without a fine pointer)")
                page.screenshot(path=os.path.join(common.evid_dir(), f"ui01_{tag}_C5_sheet_412_touch.png"))
                r.evidence["shots"].append(f"ui01_{tag}_C5_sheet_412_touch.png")
        finally:
            fl.close(context)
        r.reset_prefs()


# ------------------------------------------------------------------------------------------------------------------ C7 - failing store
def case_c7(r, fl):
    cp, tag = fl.cp("C7"), fl.tag
    r.reset_prefs()
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C7", {})
    context, page, log = fl.open(MAIN)
    try:
        with Section(cp, f"{tag}/C7/http-500"):
            goto_ready(page, r.urls["alhut_shift"])
            if not expect_selector(cp, f"{tag}/C7", facts(page)):
                return
            handler = lambda route: route.fulfill(status=500, content_type="application/json", body='{"error":"x"}')      # noqa: E731
            page.route(f"**{MODE_URL}", handler)
            try:
                resp = pick(page, "freeText")
            finally:
                page.unroute(f"**{MODE_URL}", handler)
            check(cp, resp.status == 500, f"{tag}/C7: the intercepted request answered {resp.status}")
            f = facts(page)
            check(cp, checked_of(f) == "freeText" and f["cur"] == "freeText" and f["eff"] == "freeText", f"{tag}/C7: a failed store must still change the mode locally: {checked_of(f)} / {f['cur']} / {f['eff']}")
            page.wait_for_function("() => document.querySelectorAll('.toast-container .toast').length >= 1")
            ts = toasts(page)
            ev["http500"] = ts
            want = resx("CalendarMode_SaveFailed", fl.culture)
            check(cp, len(ts) == 1 and ts[0]["text"] == want and "warning" in ts[0]["cls"], f"{tag}/C7: the toast is {ts}, expected one warning toast {want!r}")
            check(cp, r.prefs(MAIN) == {}, f"{tag}/C7: a refused store left a row: {r.prefs(MAIN)}")
            check(cp, len(mode_requests(log)) == 1, f"{tag}/C7: {len(mode_requests(log))} Mode requests for one change")
            # the next change stores ITS mode
            resp = pick(page, "quickEntry")
            check(cp, resp.status == 204, f"{tag}/C7: the next change answered {resp.status}, expected 204")
            check(cp, r.prefs(MAIN) == {r.alhut_key: 1}, f"{tag}/C7: the next change did not store its own mode: {r.prefs(MAIN)}")
            check(cp, mode_requests(log)[-1][0].get("mode") == "quickEntry", f"{tag}/C7: the retry carried {mode_requests(log)[-1][0]}")
            page.reload(wait_until="domcontentloaded")
            page.wait_for_load_state("networkidle")
            check(cp, checked_of(facts(page)) == "quickEntry", "{}/C7: a reload after the retry lost the mode".format(tag))

        with Section(cp, f"{tag}/C7/dropped-request"):
            r.reset_prefs()
            goto_ready(page, r.urls["alhut_shift"])
            abort = lambda route: route.abort()                  # noqa: E731
            page.route(f"**{MODE_URL}", abort)
            try:
                with page.expect_event("requestfailed", timeout=15000):
                    page.locator('#calendarModeSelector [data-calendar-mode-option="freeText"]').click()
            finally:
                page.unroute(f"**{MODE_URL}", abort)
            page.wait_for_function("() => document.querySelectorAll('.toast-container .toast').length >= 1")
            ts = toasts(page)
            f = facts(page)
            ev["dropped"] = ts
            check(cp, checked_of(f) == "freeText" and any(t["text"] == resx("CalendarMode_SaveFailed", fl.culture) for t in ts), f"{tag}/C7: a dropped request: checked {checked_of(f)}, toasts {ts}")
            check(cp, r.prefs(MAIN) == {}, f"{tag}/C7: a dropped request left a row: {r.prefs(MAIN)}")
    finally:
        fl.close(context)
        r.reset_prefs()


# ------------------------------------------------------------------------------------------------------------------ C8 - keyboard
def case_c8(r, fl):
    cp, tag = fl.cp("C8"), fl.tag
    r.reset_prefs()
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C8", {})
    context, page, log = fl.open(MAIN)
    try:
        with Section(cp, f"{tag}/C8/keyboard"):
            goto_ready(page, r.urls["alhut_shift"])
            f = facts(page)
            if not expect_selector(cp, f"{tag}/C8", f):
                return
            tabbable = [o["mode"] for o in f["opts"] if o["tabindex"] == "0"]
            check(cp, tabbable == [checked_of(f)], f"{tag}/C8: tabbable options {tabbable}, expected only the checked one ({checked_of(f)})")
            check(cp, f["dir"] == ("rtl" if fl.rtl else "ltr"), f"{tag}/C8: the page direction is {f['dir']!r}")
            page.locator('#calendarModeSelector [data-calendar-mode-option="regular"]').focus()
            nxt, prv = ("ArrowLeft", "ArrowRight") if fl.rtl else ("ArrowRight", "ArrowLeft")
            steps = []

            def press(key, want, label):
                with ui.wait_response(page, MODE_URL, method="POST") as info:
                    page.keyboard.press(key)
                check(cp, info.value.status == 204, f"{tag}/C8: {label} ({key}) was answered {info.value.status}, expected 204")
                g = facts(page)
                focus = page.evaluate("() => { const a = document.activeElement; return a && a.getAttribute ? a.getAttribute('data-calendar-mode-option') : null; }")
                steps.append({"key": key, "checked": checked_of(g), "focus": focus, "qe": g["qeWin"]})
                check(cp, checked_of(g) == want and focus == want, f"{tag}/C8: {label} ({key}) selected {checked_of(g)} with focus on {focus}, expected {want}")
                return g

            g = press(nxt, "quickEntry", "next")
            check(cp, g["qeWin"] and g["cur"] == "quickEntry", f"{tag}/C8: the arrow onto Quick Entry did not activate it")
            g = press(nxt, "freeText", "next")
            check(cp, not g["qeWin"], f"{tag}/C8: the arrow off Quick Entry left it active")
            g = press(nxt, "regular", "wrap-around next")
            g = press(prv, "freeText", "wrap-around previous")
            g = press("Home", "regular", "Home")
            g = press("End", "freeText", "End")
            g = press("ArrowDown", "regular", "ArrowDown (next)")
            g = press("ArrowUp", "freeText", "ArrowUp (previous)")
            ev["steps"] = steps
            check(cp, r.prefs(MAIN) == {r.alhut_key: 2}, f"{tag}/C8: after the keyboard walk the stored mode is {r.prefs(MAIN)}")
            check(cp, len(mode_requests(log)) == len(steps), f"{tag}/C8: {len(mode_requests(log))} Mode requests for {len(steps)} changes")
            # one tab stop: Tab leaves the group, Shift+Tab comes back to the checked option only
            page.keyboard.press("Tab")
            left = page.evaluate("() => { const a = document.activeElement; return !(a && a.closest && a.closest('#calendarModeSelector')); }")
            check(cp, left, f"{tag}/C8: Tab did not leave the selector (more than one tab stop)")
            page.keyboard.press("Shift+Tab")
            back = page.evaluate("() => { const a = document.activeElement; return a && a.getAttribute ? a.getAttribute('data-calendar-mode-option') : null; }")
            check(cp, back == "freeText", f"{tag}/C8: Shift+Tab returned to {back!r}, expected the checked option (freeText)")
    finally:
        fl.close(context)
        r.reset_prefs()


# ------------------------------------------------------------------------------------------------------------------ C9 - switch OFF
NORMALIZERS = (
    (re.compile(r"(\?v=)[A-Za-z0-9_\-]{16,}"), r"\1<hash>"),                                             # asp-append-version hashes of static files
    (re.compile(r"(Disk space is (?:critically )?low \()\d+(?:\.\d+)?% free\)"), r"\1<pct>% free)"),             # the host's disk-space system alert ("Disk space is [critically] low (N% free)"): HOST state, it moves between runs
    (re.compile(r'(name="__RequestVerificationToken"[^>]*?value=")[^"]*'), r"\1<token>"),
    (re.compile(r'(value=")[A-Za-z0-9_\-]{60,}(" name="__RequestVerificationToken")'), r"\1<token>\2"),
    (re.compile(r'(name="csrf-token"[^>]*?content=")[^"]*'), r"\1<token>"),
    (re.compile(r'(content=")[A-Za-z0-9_\-]{60,}(")'), r"\1<token>\2"),
)


def normalize_html(text):
    for pattern, repl in NORMALIZERS:
        text = pattern.sub(repl, text)
    return text


HTML_JS = r"""async (url) => { const r = await fetch(url, { credentials: 'same-origin', cache: 'no-store' }); return { status: r.status, text: await r.text() }; }"""

OFF_JS = r"""() => ({
  htmlTag: document.documentElement.outerHTML.slice(0, document.documentElement.outerHTML.indexOf('>') + 1),
  htmlAttr: document.documentElement.getAttribute('data-calendar-modes'), hasAttr: document.documentElement.hasAttribute('data-calendar-modes'),
  selector: !!document.getElementById('calendarModeSelector') || !!document.querySelector('.cal-mode-selector'),
  assets: !!document.querySelector('link[href*="calendar-annotations.css"], script[src*="calendar-modes.js"]'),
  modesObj: typeof window.CalendarModes !== 'undefined', toggle: !!document.getElementById('quickEntryToggle'),
  toggleShown: !!document.getElementById('quickEntryToggle') && document.getElementById('quickEntryToggle').offsetParent !== null,
  toggleCanAssign: document.getElementById('quickEntryToggle') ? document.getElementById('quickEntryToggle').dataset.canAssign : null })"""


def baseline_views():
    path = baselines.default_path("personas")
    return baselines.load_json(path)["data"]["personas"]


def case_c9(r, fl):
    cp, tag = fl.cp("C9"), fl.tag
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C9", {})
    r.reset_prefs()
    views = (("shifts_byshift", "alhut_shift"), ("shifts_byperson", "alhut_person"), ("chores", "chores"), ("oncall", "oncall"), ("overview", "overview"), ("team", "team"))
    with Section(cp, f"{tag}/C9/structure"):
        context, page, log = fl.open(MAIN)
        try:
            for _, url in views:
                ui.goto(page, r.urls[url])
                o = page.evaluate(OFF_JS)
                ev.setdefault("structure", {})[url] = o
                check(cp, not o["hasAttr"], f"{tag}/C9/{url}: <html> carries data-calendar-modes={o['htmlAttr']!r} with the switch off: {o['htmlTag'][:200]}")
                check(cp, not o["selector"] and not o["assets"] and not o["modesObj"], f"{tag}/C9/{url}: modes artifacts with the switch off (selector {o['selector']}, assets {o['assets']}, window.CalendarModes {o['modesObj']})")
                check(cp, o["toggle"] and o["toggleShown"], f"{tag}/C9/{url}: today's Quick Entry toggle is not rendered and shown (toggle {o['toggle']}, shown {o['toggleShown']})")
            # the Mode endpoint answers 404 for everything with the switch off, and nothing called it
            res = page.evaluate("""async (u) => { const r = await fetch(u, { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' }, body: JSON.stringify({ scope: 'shifts:1:1', mode: 'freeText' }) });
                const g = await fetch(u, { credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } }); return [r.status, g.status]; }""", MODE_URL)
            ev["endpoint"] = res
            check(cp, res == [404, 404], f"{tag}/C9: the Mode endpoint answers {res} with the switch off, expected [404, 404]")
            check(cp, not mode_requests(log) or all(s == 404 for _, s in mode_requests(log)), f"{tag}/C9: the page called the Mode endpoint: {mode_requests(log)}")
            check(cp, r.prefs(MAIN) == {}, f"{tag}/C9: a mode was stored with the switch off: {r.prefs(MAIN)}")
        finally:
            fl.close(context)

    with Section(cp, f"{tag}/C9/localstorage-toggle"):
        context, page, log = fl.open(MAIN)
        try:
            ui.goto(page, r.urls["alhut_shift"])
            check(cp, page.evaluate("(k) => localStorage.getItem(k)", LS_KEY) is None, f"{tag}/C9: the profile starts with a Quick Entry flag")
            page.locator("#quickEntryToggle").click()
            page.wait_for_function("() => window.quickEntryActive === true")
            st = page.evaluate("(k) => [localStorage.getItem(k), document.getElementById('quickEntryToggle').classList.contains('btn-primary'), window.quickEntryActive]", LS_KEY)
            check(cp, st == ["true", True, True], f"{tag}/C9: the toggle click leaves flag/class/window {st}, expected ['true', True, True]")
            page.reload(wait_until="domcontentloaded")
            page.wait_for_load_state("networkidle")
            page.wait_for_function("() => window.quickEntryActive === true")                 # initFromStorage restores it after 100 ms
            check(cp, ui.qe_active(page), f"{tag}/C9: the stored 'on' flag was not restored on reload")
            ui.goto(page, r.urls["alhut_shift"] + "&JustMine=True")
            # today's behaviour under Just Mine (measured on the build before UI-01, e7a791d): the stored flag does NOT switch Quick Entry on and the page says why with ONE
            # toast on load; once that toast is gone a click on the toggle gives ONE toast again (the same localized text) and changes nothing
            want = resx("QuickEntry_DisabledJustMine", fl.culture)
            on_load = page.evaluate("() => ({ qe: window.quickEntryActive === true, toasts: Array.from(document.querySelectorAll('.toast-container .toast')).map(t => ((t.querySelector('.toast-undo__text') || t).textContent || '').trim().replace(/\\s+/g, ' ')) })")
            check(cp, not on_load["qe"], f"{tag}/C9: loading Just Mine with a stored Quick Entry flag left Quick Entry on: {on_load}")
            check(cp, on_load["toasts"] in ([], [want]), f"{tag}/C9: loading Just Mine toasted {on_load['toasts']}, expected nothing or the one text {want!r}")
            # an error toast stays until it is dismissed and the next one waits behind it: dismiss the load toast the way a user does, so the toast after the click is the click's own
            if on_load["toasts"]:
                page.locator('.toast-container .toast [data-action="dismiss"]').first.click()
            try:
                page.wait_for_function("() => document.querySelectorAll('.toast-container .toast').length === 0", timeout=10000)
                gone = True
            except PlaywrightTimeout:
                gone = False
            check(cp, gone, f"{tag}/C9: the load toast of Just Mine is still on the page after it was dismissed, so the toast of the click cannot be told from it")
            page.locator("#quickEntryToggle").click()
            page.wait_for_function("() => document.querySelectorAll('.toast-container .toast').length >= 1")
            jm = toasts(page)
            ev["justMine"] = {"load": on_load, "loadToastGone": gone, "toasts": jm, "qe": page.evaluate("() => window.quickEntryActive"), "ls": page.evaluate("(k) => localStorage.getItem(k)", LS_KEY)}
            check(cp, len(jm) == 1 and jm[0]["text"] == want, f"{tag}/C9: the toggle under Just Mine (switch off) shows {jm}, expected one toast {want!r}")
            check(cp, ev["justMine"]["qe"] is not True and ev["justMine"]["ls"] == "true", f"{tag}/C9: the refused toggle click changed Quick Entry / the stored flag: {ev['justMine']}")
            ui.goto(page, r.urls["alhut_shift"])
            if ui.qe_active(page) or page.evaluate("() => window.quickEntryActive === true"):
                page.locator("#quickEntryToggle").click()
                page.wait_for_function("() => window.quickEntryActive === false")
            check(cp, page.evaluate("(k) => localStorage.getItem(k)", LS_KEY) == "false", f"{tag}/C9: turning Quick Entry off does not store 'false'")
            check(cp, not mode_requests(log), f"{tag}/C9: the toggle POSTed to the Mode endpoint: {mode_requests(log)}")
            page.evaluate("(k) => localStorage.removeItem(k)", LS_KEY)
        finally:
            fl.close(context)

    with Section(cp, f"{tag}/C9/chores-note-box"):
        context, page, log = fl.open(NOTE_WRITER)
        try:
            ui.goto(page, r.urls["chores"])
            if page.locator(f'tr[data-row-id="{r.ids.row_user()}"]').count():
                ui.click_cell_body(page, r.ids.row_user(), r.w.d(4))
                opened = ui.observe(page, "() => !!document.querySelector('input.quick-entry-input')", ms=3000)
                box = page.evaluate(INPUT_JS) if opened else None
                ev["noteBox"] = box
                check(cp, opened and box and box["max"] == 200, f"{tag}/C9: with the switch off a body click on Chores does not open the note box for a note writer: {box}")
                page.keyboard.press("Escape")
        finally:
            fl.close(context)


def case_c9_baseline(r, fl):
    """The toggle facts of five personas x six views equal the committed persona baseline (a clean compare for the five calendar pages)."""
    cp, tag = fl.cp("C9"), fl.tag
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C9", {})
    views = (("shifts_byshift", "alhut_shift"), ("shifts_byperson", "alhut_person"), ("chores", "chores"), ("oncall", "oncall"), ("overview", "overview"), ("team", "team"))
    with Section(cp, f"{tag}/C9/persona-baseline"):
        base = baseline_views()
        diffs, compared = [], 0
        for persona in (MAIN, SECOND, NOTE_WRITER, VIEWER, TRAINEE):
            context, page, _ = fl.open(persona)
            try:
                for name, url in views:
                    ui.goto(page, r.urls[url])
                    g = scn.grid_info(page)
                    want = base[persona]["views"][name]
                    got = {k: g.get(k) for k in BASELINE_VIEW_KEYS}
                    exp = {k: want.get(k) for k in BASELINE_VIEW_KEYS}
                    got["ds"] = {k: (g.get("ds") or {}).get(k) for k in BASELINE_DS_KEYS}
                    exp["ds"] = {k: (want.get("ds") or {}).get(k) for k in BASELINE_DS_KEYS}
                    compared += 1
                    for k in got:
                        if got[k] != exp[k]:
                            diffs.append(f"{persona}/{name}/{k}: {got[k]!r} (baseline {exp[k]!r})")
            finally:
                fl.close(context)
        ev["personaBaseline"] = {"compared": compared, "differences": diffs[:40], "keys": list(BASELINE_VIEW_KEYS) + ["ds." + k for k in BASELINE_DS_KEYS]}
        check(cp, compared == 30, f"{tag}/C9: compared {compared} persona views, expected 30 (5 personas x 6 views)")
        check(cp, not diffs, f"{tag}/C9: {len(diffs)} difference(s) from the committed persona baseline (switch off): {diffs[:8]}")


def case_c9_html(r, fl):
    """The normalized HTML of the six views of three personas with the switch off: recorded, and compared with another build's run (--arg compare)."""
    cp, tag = fl.cp("C9"), fl.tag
    ev = r.evidence["flows"].setdefault(tag, {}).setdefault("C9", {})
    views = ("alhut_shift", "alhut_person", "chores", "oncall", "overview", "team")
    digests = {}
    with Section(cp, f"{tag}/C9/html"):
        for persona in (MAIN, NOTE_WRITER, VIEWER):
            context, page, _ = fl.open(persona)
            try:
                for url in views:
                    ui.goto(page, r.urls[url])
                    res = page.evaluate(HTML_JS, ui.base() + r.urls[url])
                    text = normalize_html(res["text"])
                    stem = f"ui01_html_{persona}_{url}.txt"
                    with open(os.path.join(common.evid_dir(), stem), "w", encoding="utf-8", newline="") as f:
                        f.write(common.scrub_literals(text))
                    digests[f"{persona}/{url}"] = {"status": res["status"], "sha256": hashlib.sha256(text.encode("utf-8")).hexdigest(), "length": len(text), "file": stem}
                    check(cp, res["status"] == 200, f"{tag}/C9/html: {persona}/{url} answered {res['status']}")
            finally:
                fl.close(context)
        ev["htmlDigests"] = digests
        compare_with(r, cp, tag, digests, ev)


def compare_with(r, cp, tag, digests, ev):
    path = r.ctx.args.get("compare")
    strict = str(r.ctx.args.get("compare_strict", "1")).lower() in ("1", "true", "yes")      # a compare that is asked for GATES the result (``--arg compare_strict=0`` makes it informative)
    if not path:
        ev["htmlCompare"] = "not requested (--arg compare=<the other build's test_ui01_modes_evidence.json>)"
        return
    with open(path, "r", encoding="utf-8") as f:
        other = json.load(f)
    if other.get("test") != NAME and "flows" not in other:
        raise common.ConfigError(f"--arg compare={path}: not an evidence JSON of {NAME}")
    other_build = (other.get("build") or "")[:7]
    if not other_build:
        raise common.ConfigError(f"--arg compare={path}: the evidence records no build")
    if other_build == (r.ctx.cfg.build_sha or "")[:7]:
        raise common.ConfigError(f"--arg compare={path}: the file comes from the SAME build ({other_build}); compare two builds")
    theirs = ((other.get("flows") or {}).get("en") or {}).get("C9", {}).get("htmlDigests")
    if not theirs:
        raise common.ConfigError(f"--arg compare={path}: it holds no C9 html digests (run it from the switch-off section of this test)")
    folder = os.path.dirname(os.path.abspath(path))
    diffs = {}
    for key, mine in digests.items():
        t = theirs.get(key)
        if t is None:
            diffs[key] = "missing in the other run"
            continue
        other_file = os.path.join(folder, t["file"])
        if not os.path.exists(other_file):
            diffs[key] = f"the other run's page {t['file']} is not next to its evidence JSON"
            continue
        # the other run's page is normalized AGAIN with THIS version of the masks (the other run may come from an older version of the test)
        with open(other_file, "r", encoding="utf-8", newline="") as f:
            a = normalize_html(f.read())
        with open(os.path.join(common.evid_dir(), mine["file"]), "r", encoding="utf-8", newline="") as f:
            b = f.read()
        if a != b:
            at = next((i for i, (x, y) in enumerate(zip(a, b)) if x != y), min(len(a), len(b)))
            diffs[key] = {"otherLength": len(a), "length": len(b), "firstDifference": at,
                          "other": a[max(0, at - 60):at + 100], "this": b[max(0, at - 60):at + 100]}
    ev["htmlCompare"] = {"otherBuild": other_build, "compared": len(digests), "differences": diffs, "strict": strict}
    msg = f"{tag}/C9: the normalized HTML (switch off) of {len(diffs)} of {len(digests)} views differs from build {other_build}: {json.dumps(diffs, ensure_ascii=True)[:900]}"
    if strict:
        check(cp, not diffs, msg)
    elif diffs:
        r.evidence["observations"].append({"htmlCompare": msg})


# ------------------------------------------------------------------------------------------------------------------ the run
def run_flow(r, tag):
    fl = Flow(r, tag)
    r.evidence["flows"].setdefault(tag, {})
    for name, fn in (("C1", case_c1), ("C2", case_c2), ("C3", case_c3), ("C4", case_c4), ("C5", case_c5), ("C7", case_c7), ("C8", case_c8)):
        with Section(r.problems[name], f"{tag}/{name}"):
            fn(r, fl)
    return fl


# the tables a mode session must not touch (the Mode endpoint writes UserCalendarModePreferences only, and the test removes those rows again); FeatureFlags is
# compared WITHOUT UpdatedAt, which the Owner page rewrites on every save of the switch (the test flips it and puts it back)
UNTOUCHED = ("UserCalendarModePreferences", "CalendarFreeTexts", "CalendarTextEntries", "CalendarDayNotes", "ShiftAssignments", "Chores")


def flag_rows():
    """FeatureFlags without the time stamps: the switch rows as the test found them."""
    return [dict(x) for x in db.q("SELECT Id, Name, IsEnabled, CompanyId, UserId FROM FeatureFlags ORDER BY Id")]


def run(ctx):
    r = Run(ctx)
    evidence = r.evidence
    evidence["test"] = NAME
    r.initial_switch = r.initial_flag()
    if r.initial_switch is None:
        raise common.ConfigError(f"the database has no {FLAG} row: this build does not know the switch")
    evidence["initialSwitch"] = r.initial_switch
    digest_before, digest_tables, flags_before = None, [], []
    stale = r.all_pref_rows()
    if stale:
        raise common.ConfigError(f"UserCalendarModePreferences holds {stale} row(s): this test needs a FRESH copy (run_isolated.ps1 without -KeepDb)")
    try:
        with Section(r.problems["setup"], "setup/onduty-fixture"):
            # the persona baseline (and the R112 note writer) were captured WITH the BV-11a fixture: areaadmin grants ManageOnDuty to emp.tz.text
            # through the real admin page (idempotent; on the isolated copy only)
            evidence["onDutyFixture"] = bv11_fixtures.ensure_onduty_only_manager(ctx.browser)
        # the "before" of the DB digest: after the fixture (a grant), before anything the test does through the pages
        digest_tables = [t for t in UNTOUCHED if db.table_exists(t)]
        digest_before = db.table_digests(digest_tables)
        flags_before = flag_rows()
        evidence["digestTables"] = digest_tables
        with Section(r.problems["setup"], "setup/switch-on"):
            r.set_switch(True)
        for tag in ("en", "he"):
            run_flow(r, tag)
        with Section(r.problems["C9"], "setup/switch-off"):
            r.set_switch(False)
        fl = Flow(r, "en")
        for fn in (case_c9, case_c9_baseline, case_c9_html):
            with Section(r.problems["C9"], f"en/{fn.__name__}"):
                fn(r, fl)
    finally:
        try:
            if r.initial_flag() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
        except Exception as ex:  # noqa: BLE001 - recorded: the cleanup below must still run
            evidence["observations"].append({"switchRestoreFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
            ctx.notes.append(f"the switch was not put back to {r.initial_switch}: {type(ex).__name__}")
        r.reset_prefs()
        evidence["leftoverPrefRows"] = r.all_pref_rows()
        evidence["finalSwitch"] = r.initial_flag()
        if digest_before is not None:
            evidence["digestDiff"] = db.diff_digests(digest_before, db.table_digests(digest_tables))
            evidence["featureFlagsDiff"] = {"before": flags_before, "after": flag_rows()} if flag_rows() != flags_before else {}
        # PreferredLanguage: every login in a he-IL context taught the app Hebrew; put each persona back (README: close the pages first, one request in the old culture)
        restored = {}
        for persona, uid in r.users.items():
            target = r.lang_before.get(uid) or r.lang_after_login.get(uid)
            if target is None or preferred_language(uid) == target:
                restored[persona] = {"target": target, "after": preferred_language(uid)}
                continue
            try:
                context = ctx.new_context()
                page = ui.login(context, persona)
                after = restore_preferred_language(page, uid, target)
                ctx.close_context(context, f"restore {persona}")
                restored[persona] = {"target": target, "after": after}
            except Exception as ex:  # noqa: BLE001 - recorded below as a problem
                restored[persona] = {"target": target, "error": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:120]}"}
        evidence["preferredLanguage"] = restored

    for persona, rec in evidence["preferredLanguage"].items():
        if rec.get("error") or (rec.get("target") and rec.get("after") != rec.get("target")):
            r.problems["setup"].append(f"restore-language: {persona}: {rec}")
    if evidence["leftoverPrefRows"]:
        r.problems["setup"].append(f"cleanup: {evidence['leftoverPrefRows']} UserCalendarModePreferences row(s) left")
    if digest_before is None:
        r.problems["setup"].append("digest: the 'before' digest was never taken (the setup failed before it)")
    elif evidence.get("digestDiff") or evidence.get("featureFlagsDiff"):
        r.problems["setup"].append(f"digest: the run changed rows it must not: {json.dumps(evidence.get('digestDiff'))[:400]} / flags {json.dumps(evidence.get('featureFlagsDiff'))[:400]}")
    if evidence["finalSwitch"] != r.initial_switch:
        r.problems["setup"].append(f"the switch is {evidence['finalSwitch']}, it was {r.initial_switch} when the run started")
    if r.page_errors:
        r.problems["setup"].append(f"{len(r.page_errors)} uncaught JavaScript error(s): {r.page_errors[:3]}")
    if r.dialogs:
        r.problems["setup"].append(f"{len(r.dialogs)} native dialog(s): {r.dialogs[:3]}")
    evidence["consoleErrors"] = r.console_errors[:30]
    cases = {c: {"result": "PASS" if not p else "FAIL", "problems": p} for c, p in r.problems.items()}
    cases["C6"] = {"result": "DEFERRED", "problems": []}
    evidence["cases"] = cases
    problems = [p for c in CASES for p in r.problems[c]]
    evidence["problems"] = problems
    ctx.save("evidence", evidence)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    summary = ", ".join(f"{c}={v['result']}" for c, v in sorted(cases.items()))
    assert not problems, f"{len(problems)} problem(s) on build {sha} ({summary}):\n  - " + "\n  - ".join(problems[:80])
    return {"build": sha, "cases": {c: v["result"] for c, v in cases.items()}}
