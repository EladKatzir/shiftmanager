"""UD-02 (always on, owner decision C12 / R83): the calendar's lazy-row loader keeps collapsed groups hidden.

Always-on fix, so this test has no switch: it must be GREEN on the build with UD-02 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each, each on a FRESH copy).  It runs on the ISOLATED instance and its database only and writes nothing
to the database (the only residue of a login is the persona's stored ``PreferredLanguage``, which is put back and asserted).

The bug: ``calendar-lazy-rows.js`` hides every data row past the 50th (``calendar-lazy-hidden`` + ``display: none``) and reveals them in batches
of 20 as the user scrolls; each reveal did ``row.style.display = ''`` without looking at the row's group.  ``excel-calendar-groups.js``
(``toggleGroup``) hides a collapsed group's rows with the same ``display: none``.  So a collapsed group with rows past the 50th showed those
rows again under a collapsed header (chevron and ``.is-collapsed`` still said "collapsed"), and expanding a group showed rows the loader had
not reached yet.

The view: the Shifts BY-PERSON calendar of the Oren molecule (``PERSONA``, ``scn.Ids.shifts(start, "user")``): 80 person rows in 8 desk
groups.  The probe picks (from the DOM, recorded in the evidence with the persona, url, row and group counts) ``MID``, a group that
straddles the 50th row (some rows shown at load, some lazy-hidden) and is not the last group, and ``TAIL``, the group with the most
lazy-hidden rows.  Every case opens the view on a fresh page load with the persona's collapse state (localStorage
``excel-calendar-collapsed-groups``) removed, and "loads everything" by scrolling the sentinel into view until the loader has removed its
sentinel and loading row (a condition, never a sleep):

 collapse-then-load   collapse MID and TAIL (their headers' own chevrons), load everything: every row of both groups is still hidden, the
                      rows were removed from the lazy set (no ``calendar-lazy-hidden`` left), every other group shows all its rows, the headers
                      keep ``is-collapsed`` and their chevrons the collapsed class.  Then expand MID: all of its rows (lazy-revealed ones
                      included) are shown and TAIL stays collapsed; then expand TAIL.
 expand-while-lazy    collapse and expand both groups BEFORE the loader reaches their rows: the rows past the 50th stay hidden (still marked
                      ``calendar-lazy-hidden``), the others show; loading everything then shows all of them.  The same with
                      ``collapseAllGroups()`` / ``expandAllGroups()`` (the toolbar buttons' functions).
 persisted-reload     both collapses are persisted, the page is reloaded: collapsed right after the load, and still after loading everything.
 grid-refresh         the in-place grid refresh (``triggerCalendarRefresh()``, the function every save calls; both scripts re-run on its
                      ``calendar:grid-refreshed``): the persisted collapse is back at once (header ``is-collapsed``, chevron, every row of
                      both groups hidden), the lazy loader is armed again unless its reach already covered every row (R97: the reach is carried
                      over the refresh), and loading everything keeps both groups hidden.  On the Shifts
                      page another listener of the same event (``applyFilter()`` in ``Pages/Calendar/Shifts.cshtml``) runs after the two
                      scripts and sets ``display`` of EVERY row, so the check also proves that the collapse is what is left once all
                      listeners have run (UD-02: the groups script re-applied it in a microtask; since UD-05 ``applyFilter()`` goes through
                      the same row-visibility rule and keeps it by itself).  What the refresh does to the lazy-pending rows of the groups
                      that are NOT collapsed is deliberately not asserted here (before UD-05 ``applyFilter`` showed them; the UD-05 probe,
                      ``test_ud_05_filter_collapse_lazy.py``, asserts the combined rule).
 keyboard             MID persisted as collapsed, everything loaded: ArrowDown from the last visible row before MID crosses it and lands on
                      the first rows after it (TAIL's); ArrowUp comes back the same way; no row of MID (and no hidden row) is ever focused.
 other-pages          the other calendar pages that load ``calendar-lazy-rows.js`` (Chores, On-Call, Overview, Team) keep working: the loader
                      reveals every row, no group is collapsed, nothing is hidden afterwards.  Recorded: which of them render group headers
                      and whether the group-collapse script (``collapseAllGroups``) is loaded there.
 collapse-all         every group persisted as collapsed, page reloaded, NO scrolling: the loader runs to the end on its own (when a whole
                      batch is hidden the sentinel never leaves the viewport, so no intersection change would call the observer again), every
                      row stays hidden, ``expandAllGroups()`` shows every row.

LTR (en-US) and RTL (he-IL; the ``.AspNetCore.Culture`` cookie, set after the login) each run all cases on a fresh context.  A failing section
is RECORDED as a problem and the run continues, so a RED run lists everything that is wrong.  No native dialogs and no uncaught page errors
are allowed.  The persona's localStorage collapse state is removed at the end of every flow (asserted); the contexts are fresh, so it starts empty.
Evidence: ``<test>_evidence.json`` (the view, per flow and case the group state before / after) and one screenshot per flow.
Opt-in (``DEFAULT = False``): ``run_e2e.py --only "ud_02*"``.
"""
import json

from playwright.sync_api import TimeoutError as PlaywrightTimeout

import db
import scn
import ui
from probe_kit import Section, check, has_hebrew, preferred_language, restore_preferred_language, set_culture

TAGS = ("ud-02", "calendar", "lazy-rows")
DEFAULT = False

PERSONA = "moladmin_oren"
CULTURES = {"ltr": "en-US", "rtl": "he-IL"}
STORAGE = "excel-calendar-collapsed-groups"      # the key excel-calendar-groups.js persists the collapsed group ids under
LAZY_BATCH_STEPS = 80                            # scroll steps before "load everything" gives up (the view has ~10 batches)

# literals of the UD-02 code in the minified served scripts (string literals survive minification); a file passes when ANY of its literals is
# served: the groups script's expand guard looked for ``calendar-lazy-hidden`` until UD-05 moved it into the shared row-visibility rule
# (``window.CalendarRowVisibility``, calendar-lazy-rows.js), which the groups script now calls
SERVED_LITERALS = (("/js/calendar-lazy-rows.js", ("tr.excel-calendar__group-header.is-collapsed",)),
                   ("/js/excel-calendar-groups.js", ("calendar-lazy-hidden", "CalendarRowVisibility")))

TABLE_READY_JS = "() => !!document.querySelector('.excel-calendar__table tbody tr[data-row-id]')"

# One read of the whole table: per group the rows, how many are shown (computed ``display``) / not hidden inline (what the keyboard navigation
# reads) / still marked lazy-hidden, plus the loader's own elements.
STATE_JS = r"""() => {
  const tb = document.querySelector('.excel-calendar__table tbody');
  if (!tb) return null;
  const rows = Array.from(tb.querySelectorAll('tr[data-row-id]')).filter(r => !r.classList.contains('excel-calendar__group-header'));
  const heads = Array.from(tb.querySelectorAll('tr.excel-calendar__group-header'));
  const shown = r => getComputedStyle(r).display !== 'none';
  const gid = r => r.getAttribute('data-group-id') || '';
  const groups = heads.map(h => {
    const id = h.getAttribute('data-group-id') || '';
    const mine = rows.filter(r => gid(r) === id);
    const name = h.querySelector('.excel-calendar__group-name');
    return { id: id, name: name ? name.textContent.trim() : '',
             headerCollapsed: h.classList.contains('is-collapsed'),
             chevronCollapsed: !!h.querySelector('.excel-calendar__group-chevron--collapsed'),
             rows: mine.length, first: mine.length ? rows.indexOf(mine[0]) : -1, last: mine.length ? rows.indexOf(mine[mine.length - 1]) : -1,
             shown: mine.filter(shown).length, inlineShown: mine.filter(r => r.style.display !== 'none').length,
             lazy: mine.filter(r => r.classList.contains('calendar-lazy-hidden')).length };
  });
  const known = new Set(groups.map(g => g.id));
  const loose = rows.filter(r => !known.has(gid(r)));
  return { rows: rows.length, groups: groups,
           loose: { rows: loose.length, shown: loose.filter(shown).length, lazy: loose.filter(r => r.classList.contains('calendar-lazy-hidden')).length },
           lazyHidden: rows.filter(r => r.classList.contains('calendar-lazy-hidden')).length,
           lazyShown: rows.filter(r => r.classList.contains('calendar-lazy-hidden') && shown(r)).length,
           sentinel: !!tb.querySelector('.calendar-lazy-sentinel'), loading: !!tb.querySelector('.calendar-lazy-loading'),
           lang: document.documentElement.lang, dir: document.documentElement.dir,
           collapseAllButton: (() => { const b = document.querySelector('button[onclick="collapseAllGroups()"]'); return b ? b.textContent.trim() : null; })() };
}"""
ROWS_JS = r"""() => Array.from(document.querySelectorAll('.excel-calendar__table tbody tr[data-row-id]'))
  .filter(r => !r.classList.contains('excel-calendar__group-header'))
  .map(r => ({ id: r.getAttribute('data-row-id'), group: r.getAttribute('data-group-id') || '',
               inline: r.style.display !== 'none', shown: getComputedStyle(r).display !== 'none' }))"""
CHEVRON_JS = r"""(g) => { const h = document.querySelector('tr.excel-calendar__group-header[data-group-id=' + JSON.stringify(g) + ']');
  if (!h) return false; h.querySelector('.excel-calendar__group-chevron').click(); return true; }"""
HEADER_COLLAPSED_JS = r"""([g, want]) => { const h = document.querySelector('tr.excel-calendar__group-header[data-group-id=' + JSON.stringify(g) + ']');
  return !!h && h.classList.contains('is-collapsed') === want; }"""
ALL_HEADERS_COLLAPSED_JS = r"""(want) => { const hs = Array.from(document.querySelectorAll('tr.excel-calendar__group-header'));
  return hs.length > 0 && hs.every(h => h.classList.contains('is-collapsed') === want); }"""
STORED_JS = "(k) => localStorage.getItem(k)"

SCROLL_JS = r"""() => { const s = document.querySelector('.calendar-lazy-sentinel'); if (s) s.scrollIntoView({ block: 'end' }); }"""
AWAY_JS = r"""() => { const g = document.querySelector('.excel-calendar'); if (g) g.scrollTop = 0; window.scrollTo(0, 0); window.__ud02Frames = 0; }"""
FRAMES_JS = r"""() => { window.__ud02Frames = (window.__ud02Frames || 0) + 1; return window.__ud02Frames >= 3; }"""
LOADED_JS = r"""() => !document.querySelector('.calendar-lazy-sentinel') && !document.querySelector('.calendar-lazy-loading')
  && !document.querySelector('tr.calendar-lazy-hidden')"""
LAZY_COUNT_JS = "() => document.querySelectorAll('tr.calendar-lazy-hidden').length"
PROGRESS_JS = "(n) => document.querySelectorAll('tr.calendar-lazy-hidden').length < n || !document.querySelector('.calendar-lazy-sentinel')"

REFRESH_WATCH_JS = r"""() => { if (window.__ud02Refreshes === undefined) { window.__ud02Refreshes = 0;
  document.addEventListener('calendar:grid-refreshed', () => { window.__ud02Refreshes++; }); } return window.__ud02Refreshes; }"""
REFRESHED_JS = "(n) => window.__ud02Refreshes > n && " + ui.GRID_REFRESH_IDLE_EXPR
ACTIVE_ROW_JS = r"""() => { const a = document.activeElement; const tr = a && a.closest ? a.closest('tr[data-row-id]') : null;
  return tr ? tr.getAttribute('data-row-id') : null; }"""
FOCUS_ROW_JS = r"""(id) => { const tr = document.querySelector('tr[data-row-id=' + JSON.stringify(id) + ']');
  const c = tr ? tr.querySelector('.excel-calendar__cell[data-date]') : null; if (!c) return false; c.focus(); return document.activeElement === c; }"""


# ------------------------------------------------------------------------------------------------------------------ helpers
def read_state(page):
    return page.evaluate(STATE_JS)


def slim(st):
    """The evidence copy of a state: totals and the groups that are not plain (collapsed, holding lazy rows, or partly shown)."""
    if not st:
        return None
    return {"rows": st["rows"], "lazyHidden": st["lazyHidden"], "lazyShown": st["lazyShown"], "sentinel": st["sentinel"], "loading": st["loading"],
            "groups": [{k: g[k] for k in ("id", "rows", "shown", "inlineShown", "lazy", "headerCollapsed", "chevronCollapsed")} for g in st["groups"]],
            "loose": st["loose"]}


def verify(problems, where, st, collapsed, loaded):
    """The invariants of the combined lazy-load / collapse state.  ``collapsed``: the group ids that must be collapsed; ``loaded``: the loader has
    finished (no sentinel, no loading row, no row still marked lazy-hidden)."""
    if not check(problems, st is not None, f"{where}: the calendar table is not on the page"):
        return False
    ok = check(problems, st["lazyShown"] == 0, f"{where}: {st['lazyShown']} row(s) still marked calendar-lazy-hidden are displayed")
    for g in st["groups"]:
        label = f"group {g['id']} ({g['rows']} rows, {g['lazy']} still lazy-hidden)"
        if g["id"] in collapsed:
            ok &= check(problems, g["headerCollapsed"] and g["chevronCollapsed"],
                        f"{where}: {label} must be collapsed, header is-collapsed={g['headerCollapsed']}, chevron collapsed={g['chevronCollapsed']}")
            ok &= check(problems, g["shown"] == 0 and g["inlineShown"] == 0,
                        f"{where}: {label} is collapsed but {g['shown']} of its rows are displayed ({g['inlineShown']} not hidden inline)")
        else:
            ok &= check(problems, not g["headerCollapsed"] and not g["chevronCollapsed"],
                        f"{where}: {label} must be expanded, header is-collapsed={g['headerCollapsed']}, chevron collapsed={g['chevronCollapsed']}")
            ok &= check(problems, g["shown"] == g["rows"] - g["lazy"] and g["inlineShown"] == g["rows"] - g["lazy"],
                        f"{where}: {label} is expanded and must show {g['rows'] - g['lazy']} rows, shows {g['shown']} ({g['inlineShown']} not hidden inline)")
    loose = st["loose"]
    ok &= check(problems, loose["shown"] == loose["rows"] - loose["lazy"], f"{where}: {loose['rows']} row(s) outside any group show {loose['shown']} ({loose['lazy']} lazy-hidden)")
    if loaded:
        ok &= check(problems, st["lazyHidden"] == 0 and not st["sentinel"] and not st["loading"],
                    f"{where}: the loader is not finished: {st['lazyHidden']} rows still lazy-hidden, sentinel={st['sentinel']}, loading row={st['loading']}")
    return bool(ok)


def verify_collapse(problems, where, st, collapsed):
    """Only the collapse state, for a moment when the lazy-pending rows of the other groups may legitimately be shown or hidden (right after an
    in-place refresh on a page whose own listener rewrites every row's display).  ``collapsed``: the group ids that must be collapsed - header
    ``is-collapsed``, chevron, and not one of their rows (lazy-pending ones included) displayed; every other group must be expanded (header and
    chevron) and must show at least the rows that are not lazy-pending."""
    if not check(problems, st is not None, f"{where}: the calendar table is not on the page"):
        return False
    ok = True
    for g in st["groups"]:
        label = f"group {g['id']} ({g['rows']} rows, {g['lazy']} still lazy-hidden)"
        if g["id"] in collapsed:
            ok &= check(problems, g["headerCollapsed"] and g["chevronCollapsed"],
                        f"{where}: {label} must be collapsed, header is-collapsed={g['headerCollapsed']}, chevron collapsed={g['chevronCollapsed']}")
            ok &= check(problems, g["shown"] == 0 and g["inlineShown"] == 0,
                        f"{where}: {label} is collapsed but {g['shown']} of its rows are displayed ({g['inlineShown']} not hidden inline)")
        else:
            ok &= check(problems, not g["headerCollapsed"] and not g["chevronCollapsed"],
                        f"{where}: {label} must be expanded, header is-collapsed={g['headerCollapsed']}, chevron collapsed={g['chevronCollapsed']}")
            ok &= check(problems, g["shown"] >= g["rows"] - g["lazy"],
                        f"{where}: {label} is expanded and must show at least its {g['rows'] - g['lazy']} rows that are not lazy-pending, shows {g['shown']}")
    return bool(ok)


def load_all(page, rec):
    """Scroll the sentinel into view until the loader has revealed everything.  Each step waits (condition) for progress; when a scroll reveals
    nothing (the observer only calls back when the sentinel's intersection CHANGES: README, "Lazy rows") the sentinel is taken out of its range
    and the next step brings it back.  Records the steps and stalls; returns whether the loader finished."""
    steps = stalls = 0
    while steps < LAZY_BATCH_STEPS and not page.evaluate(LOADED_JS):
        before = page.evaluate(LAZY_COUNT_JS)
        page.evaluate(SCROLL_JS)
        try:
            page.wait_for_function(PROGRESS_JS, arg=before, timeout=3000, polling="raf")
        except PlaywrightTimeout:
            stalls += 1
            page.evaluate(AWAY_JS)
            page.wait_for_function(FRAMES_JS, timeout=3000, polling="raf")
        steps += 1
    done = bool(page.evaluate(LOADED_JS))
    rec["load"] = {"steps": steps, "stalls": stalls, "finished": done}
    return done


def open_fresh(page, url, storage=None):
    """Open the view with the collapse state removed (or set to ``storage``, a dict) - a fresh page load every time."""
    page.evaluate("(k) => localStorage.removeItem(k)", STORAGE)
    if storage is not None:
        page.evaluate("([k, v]) => localStorage.setItem(k, v)", [STORAGE, json.dumps(storage)])
    ui.goto(page, url)
    page.wait_for_function(TABLE_READY_JS)


def reload_view(page):
    page.reload(wait_until="domcontentloaded")
    page.wait_for_load_state("networkidle")
    page.wait_for_function(TABLE_READY_JS)


def toggle(page, group, want_collapsed):
    """Click the group's chevron (the delegated handler a user's click reaches) and wait for the header to show the new state."""
    if not page.evaluate(CHEVRON_JS, group):
        raise RuntimeError(f"the group header {group!r} is not on the page")
    page.wait_for_function(HEADER_COLLAPSED_JS, arg=[group, want_collapsed])


def toggle_many(page, groups, collapse_first):
    """Collapse ``groups`` and then expand them again in ONE page task: no frame (and so no lazy-loader callback) runs in between, so the
    rows past the 50th are certainly still lazy-hidden when the groups are expanded."""
    done = page.evaluate("""([ids, first]) => { const click = (g) => { const h = document.querySelector('tr.excel-calendar__group-header[data-group-id=' + JSON.stringify(g) + ']');
          if (!h) return false; h.querySelector('.excel-calendar__group-chevron').click(); return true; };
        const ok = ids.map(click); const mid = ids.map(g => document.querySelector('tr.excel-calendar__group-header[data-group-id=' + JSON.stringify(g) + ']').classList.contains('is-collapsed'));
        ids.forEach(click); return { clicked: ok, collapsedBetween: mid }; }""", [list(groups), collapse_first])
    if not all(done["clicked"]) or not all(done["collapsedBetween"]):
        raise RuntimeError(f"collapse + expand of {list(groups)!r} did not go through the groups' own handler: {done}")


def pick_groups(st):
    """``(mid, tail)``: MID = the group that straddles the 50th row (rows shown AND rows lazy-hidden at load; the one with the most lazy rows) and has a
    group after it, TAIL = the group with the most lazy-hidden rows other than MID.  Either is ``None`` when the view has no such group."""
    groups = st["groups"]
    mid = None
    for i, g in enumerate(groups[:-1]):
        if 0 < g["lazy"] < g["rows"] and (mid is None or g["lazy"] > mid["lazy"]):
            mid = g
    tail = None
    for g in groups:
        if g is not mid and g["lazy"] > 0 and (tail is None or g["lazy"] > tail["lazy"]):
            tail = g
    return mid, tail


# ------------------------------------------------------------------------------------------------------------------ the cases
# ``mid`` / ``tail``: the two groups the probe picked (see ``pick_groups``); ``both`` = {mid id, tail id}.
def case_collapse_then_load(page, url, flow, mid, tail, problems, rec):
    w = f"{flow}/collapse-then-load"
    both = {mid["id"], tail["id"]}
    open_fresh(page, url)
    toggle(page, mid["id"], True)
    toggle(page, tail["id"], True)
    st = read_state(page)
    rec["afterCollapse"] = slim(st)
    verify(problems, f"{w}: right after the collapse", st, both, False)
    check(problems, load_all(page, rec), f"{w}: the lazy loader did not finish ({rec['load']})")
    st = read_state(page)
    rec["afterLoad"] = slim(st)
    verify(problems, f"{w}: after loading everything", st, both, True)
    ui.shot(page, f"ud_02_{flow}_collapsed_after_load")
    toggle(page, mid["id"], False)
    st = read_state(page)
    rec["afterExpandMid"] = slim(st)
    verify(problems, f"{w}: after expanding {mid['id']} (its lazy-revealed rows included)", st, {tail["id"]}, True)
    toggle(page, tail["id"], False)
    st = read_state(page)
    rec["afterExpandBoth"] = slim(st)
    verify(problems, f"{w}: after expanding both groups", st, set(), True)


def case_expand_while_lazy(page, url, flow, mid, tail, problems, rec):
    w = f"{flow}/expand-while-lazy"
    open_fresh(page, url)
    st = read_state(page)
    check(problems, st["lazyHidden"] > 0 and st["sentinel"], f"{w}: precondition: a fresh load must still hold lazy-hidden rows and the sentinel: {slim(st)}")
    toggle_many(page, [mid["id"], tail["id"]], True)       # collapse + expand before any frame: the loader cannot reach the rows in between
    st = read_state(page)
    rec["afterCollapseExpand"] = slim(st)
    now = {g["id"]: g for g in st["groups"]}
    for g in (mid, tail):
        check(problems, g["id"] in now and now[g["id"]]["lazy"] == g["lazy"],
              f"{w}: {g['id']}: the rows past the 50th must still be lazy-hidden after collapse + expand: "
              f"{now.get(g['id'], {}).get('lazy')} of {g['lazy']}")
    verify(problems, f"{w}: after collapse + expand before the loader reached the rows", st, set(), False)
    check(problems, load_all(page, rec), f"{w}: the lazy loader did not finish ({rec['load']})")
    st = read_state(page)
    rec["afterLoad"] = slim(st)
    verify(problems, f"{w}: after loading everything", st, set(), True)

    # the same through the toolbar functions (every group)
    open_fresh(page, url)
    page.evaluate("() => { collapseAllGroups(); expandAllGroups(); }")      # one task: the loader (a frame callback) cannot run in between
    page.wait_for_function(ALL_HEADERS_COLLAPSED_JS, arg=False)
    st = read_state(page)
    rec["afterCollapseAllExpandAll"] = slim(st)
    check(problems, st["lazyHidden"] > 0, f"{w}/expandAllGroups: the lazy rows must still be pending, {st['lazyHidden']} left")
    verify(problems, f"{w}/expandAllGroups: before the loader reached the rows", st, set(), False)
    check(problems, load_all(page, rec), f"{w}/expandAllGroups: the lazy loader did not finish ({rec['load']})")
    verify(problems, f"{w}/expandAllGroups: after loading everything", read_state(page), set(), True)


def case_persisted_reload(page, url, flow, mid, tail, problems, rec):
    w = f"{flow}/persisted-reload"
    both = {mid["id"], tail["id"]}
    open_fresh(page, url)
    toggle(page, mid["id"], True)
    toggle(page, tail["id"], True)
    stored = page.evaluate(STORED_JS, STORAGE)
    check(problems, stored is not None and json.loads(stored) == {g: True for g in both}, f"{w}: the collapse was not persisted for {sorted(both)}: {stored!r}")
    reload_view(page)
    st = read_state(page)
    rec["afterReload"] = slim(st)
    verify(problems, f"{w}: right after the reload", st, both, False)
    check(problems, load_all(page, rec), f"{w}: the lazy loader did not finish ({rec['load']})")
    st = read_state(page)
    rec["afterLoad"] = slim(st)
    verify(problems, f"{w}: after loading everything", st, both, True)
    return page.evaluate(STORED_JS, STORAGE)


def case_grid_refresh(page, url, flow, mid, tail, problems, rec):
    w = f"{flow}/grid-refresh"
    both = {mid["id"], tail["id"]}
    open_fresh(page, url, storage={g: True for g in both})
    check(problems, load_all(page, rec), f"{w}: the lazy loader did not finish before the refresh ({rec['load']})")
    verify(problems, f"{w}: before the refresh", read_state(page), both, True)
    covered = bool(page.evaluate(LOADED_JS))                      # R97: did the loader's reach cover every row before the refresh?
    rec["reachCovered"] = covered
    seen = page.evaluate(REFRESH_WATCH_JS)
    if not page.evaluate("() => typeof triggerCalendarRefresh === 'function'"):
        raise RuntimeError("triggerCalendarRefresh is not defined on the page (calendar-inline-edit.js)")
    page.evaluate("() => { triggerCalendarRefresh(); }")
    page.wait_for_function(REFRESHED_JS, arg=seen)
    st = read_state(page)
    rec["afterRefresh"] = slim(st)
    if covered:
        check(problems, st["lazyHidden"] == 0 and not st["sentinel"] and not st["loading"],
              f"{w}: the loader's reach already covered every row, so nothing may be lazy-pending after the refresh and no sentinel may be left: {slim(st)}")
    else:
        check(problems, st["lazyHidden"] > 0 and st["sentinel"], f"{w}: rows remain past the loader's reach, so it must be armed again on the swapped-in grid: {slim(st)}")
    verify_collapse(problems, f"{w}: right after the in-place refresh", st, both)
    check(problems, load_all(page, rec), f"{w}: the lazy loader did not finish after the refresh ({rec['load']})")
    st = read_state(page)
    rec["afterLoad"] = slim(st)
    verify(problems, f"{w}: after loading everything", st, both, True)


def case_keyboard(page, url, flow, mid, tail, problems, rec):
    w = f"{flow}/keyboard"
    group = mid["id"]
    open_fresh(page, url, storage={group: True})
    check(problems, load_all(page, rec), f"{w}: the lazy loader did not finish ({rec['load']})")
    rows = page.evaluate(ROWS_JS)
    expected = [r["id"] for r in rows if r["group"] != group and r["inline"]]       # what the keyboard may land on: every row outside the group
    in_group = {r["id"] for r in rows if r["group"] == group}
    first = next((i for i, r in enumerate(rows) if r["group"] == group), None)
    last = max((i for i, r in enumerate(rows) if r["group"] == group), default=None)
    if not check(problems, first is not None, f"{w}: the group {group} has no row on the page"):
        return
    before = [r["id"] for r in rows[:first] if r["group"] != group and r["inline"]]
    after = [r["id"] for r in rows[last + 1:] if r["group"] != group and r["inline"]]
    if not (check(problems, before, f"{w}: no visible row precedes {group} - the probe cannot cross it downwards")
            and check(problems, after, f"{w}: no visible row follows {group} - the probe cannot cross it")):
        return
    start = before[-1]
    rec.update(start=start, group=group, groupRows=len(in_group), firstAfter=after[0])
    check(problems, page.evaluate(FOCUS_ROW_JS, start), f"{w}: could not focus a cell of {start}")
    idx = expected.index(start)
    path = []
    for press, key in enumerate(["ArrowDown"] * 3 + ["ArrowUp"] * 3):
        page.keyboard.press(key)
        landed = page.evaluate(ACTIVE_ROW_JS)
        idx = max(0, min(len(expected) - 1, idx + (1 if key == "ArrowDown" else -1)))
        path.append({"key": key, "landed": landed, "expected": expected[idx]})
        check(problems, landed not in in_group, f"{w}: press {press + 1} ({key}) landed on {landed!r}, a row of the collapsed group {group}")
        check(problems, landed == expected[idx], f"{w}: press {press + 1} ({key}) landed on {landed!r}, expected {expected[idx]!r}")
    rec["path"] = path
    check(problems, path[0]["landed"] == after[0], f"{w}: ArrowDown from {start} must land on {after[0]!r}, the first row after {group}: {path[0]['landed']!r}")
    hidden = page.evaluate("(id) => { const tr = document.querySelector('tr[data-row-id=' + JSON.stringify(id) + ']'); return !tr || getComputedStyle(tr).display === 'none'; }",
                           page.evaluate(ACTIVE_ROW_JS))
    check(problems, not hidden, f"{w}: the focused row is hidden at the end")


def case_other_pages(page, flow, pages, problems, rec):
    """The other calendar pages that load calendar-lazy-rows.js: the loader still reveals every row and nothing is collapsed or left hidden.
    Recorded per page: rows, group headers, whether the group-collapse script is loaded (README requirement 6)."""
    for name, url in pages:
        w = f"{flow}/other-pages/{name}"
        open_fresh(page, url)
        info = page.evaluate("() => ({ path: location.pathname, headers: document.querySelectorAll('tr.excel-calendar__group-header').length,"
                             " groupScript: typeof collapseAllGroups === 'function', lazyScript: !!document.querySelector('script[src*=\"calendar-lazy-rows\"]') })")
        st = read_state(page)
        info.update(rows=st["rows"] if st else None, lazyArmed=bool(st and st["sentinel"]), before=slim(st))
        rec[name] = info
        if not check(problems, st is not None and info["lazyScript"], f"{w}: the page shows no calendar table or does not load calendar-lazy-rows.js: {info}"):
            continue
        check(problems, load_all(page, info), f"{w}: the lazy loader did not finish ({info.get('load')})")
        st = read_state(page)
        info["after"] = slim(st)
        verify(problems, f"{w}: after loading everything", st, set(), True)
        check(problems, st["rows"] == info["rows"] and sum(g["shown"] for g in st["groups"]) + st["loose"]["shown"] == st["rows"],
              f"{w}: every one of the {info['rows']} rows must be displayed once loaded: {info['after']}")


def case_collapse_all(page, url, flow, problems, rec):
    w = f"{flow}/collapse-all"
    open_fresh(page, url)
    page.evaluate("() => collapseAllGroups()")
    page.wait_for_function(ALL_HEADERS_COLLAPSED_JS, arg=True)
    reload_view(page)
    # no scrolling at all: with every row hidden the table is short, the sentinel stays in the viewport and only the loader itself can finish
    try:
        page.wait_for_function(LOADED_JS, timeout=10000, polling="raf")
        rec["unattended"] = True
    except PlaywrightTimeout:
        rec["unattended"] = False
    st = read_state(page)
    rec["afterReload"] = slim(st)
    check(problems, rec["unattended"], f"{w}: the lazy loader did not finish on its own with every group collapsed (no scrolling): {slim(st)}")
    verify(problems, f"{w}: after the reload", st, {g["id"] for g in st["groups"]}, rec["unattended"])
    page.evaluate("() => expandAllGroups()")
    page.wait_for_function(ALL_HEADERS_COLLAPSED_JS, arg=False)
    if not rec["unattended"]:
        load_all(page, rec)
    st = read_state(page)
    rec["afterExpandAll"] = slim(st)
    verify(problems, f"{w}: after expandAllGroups()", st, set(), True)


# ------------------------------------------------------------------------------------------------------------------ the flows
def run_flow(ctx, flow, url, pages, problems, ev, page_errors, dialogs, langs, uid):
    culture, rtl = CULTURES[flow], flow == "rtl"
    out = ev.setdefault(flow, {"culture": culture, "cases": {}})
    cases = out["cases"]
    context = ctx.new_context()
    page = ui.login(context, PERSONA)
    langs.setdefault("afterLogin", preferred_language(uid))
    set_culture(context, culture)                    # AFTER the login: the login rewrites the cookie from the stored preference
    page.on("pageerror", lambda e: page_errors.append(f"{flow}: {e}"))
    page.on("dialog", lambda d: (dialogs.append(f"{flow}: {d.type}: {d.message}"), d.dismiss()))
    mid = tail = None
    try:
        with Section(problems, f"{flow}/start"):
            ui.goto(page, url)
            page.wait_for_function(TABLE_READY_JS)
            out["storageAtStart"] = page.evaluate(STORED_JS, STORAGE)
            check(problems, out["storageAtStart"] is None, f"{flow}/start: the context starts with a collapse state: {out['storageAtStart']!r}")
            st = read_state(page)
            out["start"] = slim(st)
            check(problems, st["lang"].startswith("he") == rtl and (st["dir"] == "rtl") == rtl,
                  f"{flow}/start: page lang/dir is {st['lang']!r}/{st['dir']!r}, the flow is {culture}")
            check(problems, st["collapseAllButton"] is not None and has_hebrew(st["collapseAllButton"]) == rtl,
                  f"{flow}/start: the localized 'collapse all' button reads {st['collapseAllButton']!r} in {culture}")
            check(problems, st["rows"] > 50 and st["lazyHidden"] == st["rows"] - 50 and st["sentinel"] and st["loading"],
                  f"{flow}/start: the view needs more than 50 rows and an armed lazy loader: {slim(st)}")
            found_mid, found_tail = pick_groups(st)
            if check(problems, found_mid is not None and found_tail is not None,
                     f"{flow}/start: the view needs a group straddling the 50th row and a second group with lazy-hidden rows: {slim(st)}"):
                mid, tail = found_mid, found_tail
                keep = ("id", "name", "rows", "first", "last", "lazy")
                out["groups"] = {"mid": {k: mid[k] for k in keep}, "tail": {k: tail[k] for k in keep}}
        if mid is None:
            return
        for name, fn in (("collapse-then-load", case_collapse_then_load), ("expand-while-lazy", case_expand_while_lazy),
                         ("persisted-reload", case_persisted_reload), ("grid-refresh", case_grid_refresh), ("keyboard", case_keyboard)):
            with Section(problems, f"{flow}/{name}"):
                result = fn(page, url, flow, mid, tail, problems, cases.setdefault(name, {}))
                if name == "persisted-reload":
                    out["storageAfterPersisted"] = result
        with Section(problems, f"{flow}/other-pages"):
            case_other_pages(page, flow, pages, problems, cases.setdefault("other-pages", {}))
        with Section(problems, f"{flow}/collapse-all"):
            case_collapse_all(page, url, flow, problems, cases.setdefault("collapse-all", {}))
    finally:
        with Section(problems, f"{flow}/cleanup"):
            page.evaluate("(k) => localStorage.removeItem(k)", STORAGE)
            out["storageAtEnd"] = page.evaluate(STORED_JS, STORAGE)
            check(problems, out["storageAtEnd"] is None, f"{flow}/cleanup: the collapse state could not be removed: {out['storageAtEnd']!r}")
        ctx.close_context(context, f"close {flow}")


def run(ctx):
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    problems, page_errors, dialogs = [], [], []
    uid = db.user_id(PERSONA)
    if uid is None:
        raise RuntimeError(f"the snapshot lacks the persona {PERSONA}")
    ids = scn.Ids()
    start = db.clean_window(weeks=2).d(0)
    url = ids.shifts(start, "user")
    pages = (("chores", f"/Calendar/Chores?Start={start}&ViewMode=2weeks"), ("oncall", f"/Calendar/OnCall?Start={start}"),
             ("overview", f"/Calendar/Overview?Start={start}"),
             ("team", f"/Calendar/Team?Start={start}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}"))
    ev = {"build": ctx.cfg.build_sha, "persona": PERSONA, "userId": uid, "url": url, "otherPages": [p for _, p in pages]}
    langs = {"before": preferred_language(uid)}
    try:
        with Section(problems, "served-code"):
            # JS is minified at BUILD time and the instance serves its own published copy: a literal of the new code proves the browser flows below
            # ran against a build that has it (and, on the base build, that the literals are absent).
            ev["servedCode"] = {f"{path} {' | '.join(literals)}": any(ui.served_literal(path, literal) for literal in literals)
                                for path, literals in SERVED_LITERALS}
            for key, found in ev["servedCode"].items():
                check(problems, found, f"served-code: the instance does not serve the UD-02 code: {key} is missing")
        for flow in ("ltr", "rtl"):
            run_flow(ctx, flow, url, pages, problems, ev, page_errors, dialogs, langs, uid)
        with Section(problems, "restore-language"):
            # Every flow page is closed: make ONE request per persona in the culture it started with (NULL goes back to what a plain login stores).
            target = langs["before"] or langs["afterLogin"]
            context = ctx.new_context()
            page = ui.login(context, PERSONA)
            after = restore_preferred_language(page, uid, target)
            ctx.close_context(context, "close restore-language")
            ev["preferredLanguage"] = {"before": langs["before"], "afterLogin": langs["afterLogin"], "target": target, "after": after}
            check(problems, after == target, f"restore-language: {PERSONA} PreferredLanguage is {after!r}, expected {target!r}")
    finally:
        if page_errors:
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
        if dialogs:
            problems.append(f"{len(dialogs)} native dialog(s): {dialogs[:3]!r}")
        ev["pageErrors"], ev["dialogs"], ev["problems"] = page_errors[:10], dialogs[:10], problems
        ctx.save("evidence", ev)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "problems": 0, "cases": {f: sorted(ev[f]["cases"]) for f in CULTURES if f in ev}}
