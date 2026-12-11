"""UD-05 (always on, owner decision C15 / R95, ruling R96): the Shifts search / group filter respects collapsed groups and the lazy-row window.

Always-on fix, so this test has no switch: it must be GREEN on the build with UD-05 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each, each on a FRESH copy).  It runs on the ISOLATED instance and its database only and writes nothing to the
database (the only residue of a login is the persona's stored ``PreferredLanguage``, which is put back and asserted).

The bug: ``applyFilter()`` of ``Pages/Calendar/Shifts.cshtml`` (the search box, the group checkboxes of the filter modal, Clear and every in-place
grid refresh) set ``row.style.display`` of EVERY data row from the search text and the enabled groups alone.  So a search, a group-filter change
or Clear re-showed the rows of a COLLAPSED group (the header kept ``.is-collapsed``) and the rows the lazy loader (``calendar-lazy-rows.js``, rows past
the 50th carry ``calendar-lazy-hidden``) had not reached, while the sentinel / loading row still claimed "N more rows".

The decided rule (R95): ONE visibility rule - a data row is shown only when (a) it matches the search text, (b) its group is enabled in the group
filter, (c) its group is not collapsed and (d) the lazy loader has reached it - except that while a search text is active the lazy window is
lifted.  R96: the group header's count is the number of the group's rows that match the filter (search AND group enabled), whatever the collapse and
lazy state: ``(total)`` when every row matches, ``(matches/total)`` otherwise.

The probe states that rule once, independently of the app (``oracle`` / ``verify5``), and checks the real page against it after every step: per row the
computed display (and the inline display the keyboard navigation reads), per group header the collapsed class, chevron, visibility and count text, and
the loader's own rows (no sentinel / loading row shown while a search is active; otherwise present, shown and consistent with the rows still
lazy-pending, none left when everything is loaded; the sentinel precedes every lazy row).  The view is UD-02's: the Shifts BY-PERSON calendar of the
Oren molecule (80 person rows, 8 groups, ``MID`` straddling the 50th row, ``TAIL`` wholly lazy).  The probe finds its groups from the DOM and
derives a search text that matches a lazy row of MID, a lazy row of TAIL and a visible row of a third group (recorded in the evidence).

 search-plain       nothing collapsed: a search finds the matching rows past the lazy window (no sentinel / loading row shown), scrolling to the
                    end during the search changes nothing (the loader stays quiet, no row it would have revealed shows), the empty search puts
                    the window back.
 search-collapsed   MID collapsed (its header's chevron), a search typed key by key and Enter: MID stays collapsed with every row hidden and its
                    count shows the matches, TAIL's matching rows past the 50th are shown, the others hidden, no sentinel / loading row; expand MID
                    during the search -> only its matching rows show; collapse it again -> hidden (the toolbar's collapseAllGroups() /
                    expandAllGroups() as well); the empty search -> the state before the search (same lazy-pending rows), then scrolling
                    reveals the rest and MID stays hidden.
 group-filter       MID collapsed, a group disabled / enabled in the filter modal without search text (also MID itself and TAIL): collapsed groups
                    stay collapsed, lazy rows stay lazy, the sentinel / loading row stay; expand MID with a group disabled -> its non-lazy rows show.
 clear-restores     one batch revealed by scrolling, then search + a disabled group: the empty search and the Clear button each bring back the state
                    from before the search (CHOICE for requirement 3: the rows the user had already scrolled into view stay revealed, everything the
                    loader has not reached is lazy-pending again), Clear also enables every group and empties the box; scrolling goes on revealing
                    in batches of 20 up to the end, the collapsed group staying hidden.
 grid-refresh       the in-place refresh (``triggerCalendarRefresh()``) with an active search, a disabled group and a collapsed group: the rule holds,
                    the search text and the disabled group are kept; then without search the loader's reach is carried over (R97), collapse and
                    the group filter kept.
 refresh-reach      (R97, review finding I1) one batch revealed past row 50, a cell of a revealed row focused, then the in-place refresh every save
                    ends with: the same cell is document.activeElement of the swapped-in grid, its row is displayed and on screen, the
                    scroll position is kept (no clamping, not even by the listeners that hide rows again), every row the loader had revealed stays displayed and only the rows past its reach are lazy-pending again
                    (sentinel armed); a refresh whose grid has fewer rows (rows cut out of the fetched HTML, among them the last revealed one) keeps
                    the same rule; and once the loader had reached every row nothing is lazy-pending after a refresh and no sentinel is left.
 keyboard           ArrowDown / ArrowUp across the region with an active search, and across a collapsed + a disabled group without search, land only on
                    the rows the rule shows, in order, never on a hidden one.
 counts             (R96) checked inside every case above: the header count text after search, group filter, Clear, collapse / expand, lazy reveal and
                    refresh.

LTR (en-US) and RTL (he-IL; the ``.AspNetCore.Culture`` cookie, set after the login) each run all cases on a fresh context.  A failing section is
RECORDED as a problem and the run continues, so a RED run lists everything that is wrong.  No native dialogs and no uncaught page errors are allowed.
The persona's localStorage collapse state is removed at the end of every flow (asserted).  Messages hold ASCII only (the console is not UTF-8).
Evidence: ``<test>_evidence.json`` and one screenshot per flow.  Opt-in (``DEFAULT = False``): ``run_e2e.py --only "ud_05*"``.
"""
import re
from urllib.parse import urlparse

from playwright.sync_api import TimeoutError as PlaywrightTimeout

import db
import scn
import ui
import test_ud_02_lazy_collapse as ud02
from probe_kit import Section, check, has_hebrew, preferred_language, restore_preferred_language, set_culture

TAGS = ("ud-05", "calendar", "lazy-rows", "filter")
DEFAULT = False

PERSONA, CULTURES, STORAGE = ud02.PERSONA, ud02.CULTURES, ud02.STORAGE
BATCH = 20                                       # rows the loader reveals per step (calendar-lazy-rows.js BATCH_SIZE)

# literal of the UD-05 code in the minified served scripts (a property name survives minification)
SERVED_LITERALS = (("/js/calendar-lazy-rows.js", "CalendarRowVisibility"), ("/js/excel-calendar-groups.js", "CalendarRowVisibility"))

# One read of the whole table: every data row (computed + inline display, lazy class, lower-cased label and assignment names), every group header
# (collapsed class, chevron, display, count text and total) and the loader's sentinel / loading row.
STATE5_JS = r"""() => {
  const tb = document.querySelector('.excel-calendar__table tbody');
  if (!tb) return null;
  const shown = el => getComputedStyle(el).display !== 'none';
  const low = s => (s || '').toLowerCase();
  const kids = Array.from(tb.children).filter(el => el.tagName === 'TR');
  const rows = [], heads = [];
  kids.forEach((tr, pos) => {
    if (tr.classList.contains('excel-calendar__group-header')) {
      const cnt = tr.querySelector('.excel-calendar__group-count');
      heads.push({ id: tr.getAttribute('data-group-id') || '', pos: pos, collapsed: tr.classList.contains('is-collapsed'),
                   chevron: !!tr.querySelector('.excel-calendar__group-chevron--collapsed'), shown: shown(tr),
                   count: cnt ? cnt.textContent.trim() : null, total: cnt ? parseInt(cnt.getAttribute('data-group-total'), 10) : null });
    } else if (tr.hasAttribute('data-row-id')) {
      const lab = tr.querySelector('.excel-calendar__row-label');
      rows.push({ id: tr.getAttribute('data-row-id'), group: tr.getAttribute('data-group-id') || '', pos: pos,
                  label: low(lab ? lab.textContent : ''),
                  names: Array.from(tr.querySelectorAll('.excel-calendar__assignment-name')).map(e => low(e.textContent)).join(' '),
                  shown: shown(tr), inline: tr.style.display !== 'none', lazy: tr.classList.contains('calendar-lazy-hidden') });
    }
  });
  const chrome = cls => { const el = tb.querySelector('tr.' + cls); return el ? { shown: shown(el), pos: kids.indexOf(el), text: el.textContent.trim() } : null; };
  const input = document.getElementById('filterSearchInput');
  return { rows: rows, heads: heads, sentinel: chrome('calendar-lazy-sentinel'), loading: chrome('calendar-lazy-loading'),
           input: input ? input.value : null, lang: document.documentElement.lang, dir: document.documentElement.dir,
           collapseAllButton: (() => { const b = document.querySelector('button[onclick="collapseAllGroups()"]'); return b ? b.textContent.trim() : null; })() };
}"""
MODAL_OPEN_JS = r"""() => { const m = document.getElementById('filterModal'); return !!m && m.classList.contains('is-open') && getComputedStyle(m).display !== 'none'; }"""
MODAL_CLOSED_JS = r"""() => { const m = document.getElementById('filterModal'); return !!m && getComputedStyle(m).display === 'none'; }"""
FRAMES5_JS = r"""() => { window.__ud05Frames = (window.__ud05Frames || 0) + 1; return window.__ud05Frames >= 3; }"""
UNCHECKED_JS = r"""() => document.querySelectorAll('#filterCategoryList input[type=checkbox]:not(:checked)').length"""
# the end of the page and of the grid's own scroll box - where the loader's sentinel would be brought into view if it were displayed
SCROLL_END_JS = r"""() => { const g = document.querySelector('.excel-calendar'); if (g) g.scrollTop = g.scrollHeight; window.scrollTo(0, document.body.scrollHeight); }"""
TOP_JS = r"""() => { const g = document.querySelector('.excel-calendar'); if (g) g.scrollTop = 0; window.scrollTo(0, 0); }"""


# ------------------------------------------------------------------------------------------------------------------ the rule, stated once
def oracle(st, query, collapsed, disabled):
    """R95 / R96 stated independently of the app: per row ``match`` (search AND group enabled) and ``shown`` (match AND not collapsed AND
    (reached by the loader OR a search is active))."""
    q = (query or "").strip().lower()
    exp = {}
    for r in st["rows"]:
        match = (not q or q in r["label"] or q in r["names"]) and r["group"] not in disabled
        exp[r["id"]] = {"match": match, "shown": match and not (r["group"] and r["group"] in collapsed) and (bool(q) or not r["lazy"])}
    return exp


def expected_count(st, exp, head):
    """The header count text R96 asks for, or ``None`` when the group has no count element."""
    if head["count"] is None or head["total"] is None:
        return None
    matches = sum(1 for r in st["rows"] if r["group"] == head["id"] and exp[r["id"]]["match"])
    return f"({head['total']})" if matches == head["total"] else f"({matches}/{head['total']})"


def verify5(problems, where, st, query, collapsed, disabled):
    """The whole page state against the rule.  ``collapsed`` / ``disabled``: the group ids that must be collapsed / disabled in the group filter."""
    if not check(problems, st is not None, f"{where}: the calendar table is not on the page"):
        return False
    q = (query or "").strip().lower()
    exp = oracle(st, query, collapsed, disabled)
    bad, ok = {}, True
    for r in st["rows"]:
        e = exp[r["id"]]
        if r["shown"] and not e["shown"]:
            if r["group"] in collapsed:
                reason = "row(s) of a COLLAPSED group are displayed"
            elif r["group"] in disabled:
                reason = "row(s) of a DISABLED group are displayed"
            elif not e["match"]:
                reason = "row(s) that do not match the search are displayed"
            else:
                reason = "row(s) the lazy loader has not reached are displayed"
        elif not r["shown"] and e["shown"]:
            reason = "row(s) that must be shown are hidden"
        elif r["inline"] != r["shown"]:
            reason = "row(s) whose inline display (the keyboard navigation reads it) disagrees with the computed one"
        else:
            continue
        bad.setdefault(reason, []).append(r["id"])
    for reason, ids in bad.items():
        ok = False
        problems.append(f"{where}: {len(ids)} {reason}: {ids[:4]}")
    for h in st["heads"]:
        gid, label = h["id"], f"group header {h['id']}"
        ok &= check(problems, h["collapsed"] == (gid in collapsed) and h["chevron"] == (gid in collapsed),
                    f"{where}: {label} collapsed={h['collapsed']} chevron={h['chevron']}, expected {gid in collapsed}")
        ok &= check(problems, h["shown"] == (gid not in disabled), f"{where}: {label} displayed={h['shown']}, expected {gid not in disabled}")
        if gid not in disabled:
            want = expected_count(st, exp, h)
            if want is not None:
                ok &= check(problems, h["count"] == want, f"{where}: {label} count reads {h['count']!r}, expected {want!r}")
    lazy = [r for r in st["rows"] if r["lazy"]]
    sent, load = st["sentinel"], st["loading"]
    if q:
        ok &= check(problems, not (sent and sent["shown"]) and not (load and load["shown"]),
                    f"{where}: a search is active, so no sentinel / 'N more rows' row may be displayed: sentinel={sent and sent['shown']}, loading row={load and load['shown']}")
    elif lazy:
        ok &= check(problems, bool(sent and sent["shown"] and load and load["shown"]),
                    f"{where}: {len(lazy)} row(s) are lazy-pending, so the sentinel and the loading row must be displayed: sentinel={sent and sent['shown']}, loading={load and load['shown']}")
        said = re.match(r"\d+", (load or {}).get("text", ""))
        ok &= check(problems, bool(said) and int(said.group(0)) == len(lazy),
                    f"{where}: the loading row says {(load or {}).get('text')!r} but {len(lazy)} row(s) are lazy-pending")
    else:
        ok &= check(problems, sent is None and load is None,
                    f"{where}: nothing is lazy-pending, so no sentinel / loading row may be left: sentinel={sent is not None}, loading={load is not None}")
    if sent:
        ok &= check(problems, all(r["pos"] > sent["pos"] for r in lazy) and all(r["pos"] < sent["pos"] for r in st["rows"] if not r["lazy"]),
                    f"{where}: the sentinel is not between the reached and the lazy-pending rows")
    else:
        ok &= check(problems, not lazy, f"{where}: {len(lazy)} row(s) are lazy-pending but there is no sentinel")
    return bool(ok)


def shown_ids(st):
    return [r["id"] for r in st["rows"] if r["shown"]]


def lazy_ids(st):
    return [r["id"] for r in st["rows"] if r["lazy"]]


def slim5(st):
    """The evidence copy of a state."""
    if not st:
        return None
    return {"rows": len(st["rows"]), "shown": len(shown_ids(st)), "lazy": len(lazy_ids(st)), "input": st["input"],
            "sentinel": st["sentinel"], "loading": st["loading"],
            "heads": [{k: h[k] for k in ("id", "collapsed", "shown", "count", "total")} for h in st["heads"]]}


def snap(page):
    return page.evaluate(STATE5_JS)


# ------------------------------------------------------------------------------------------------------------------ driving the filter modal
def settle(page):
    """Three animation frames (a condition, not a sleep): an IntersectionObserver callback the last action provoked has run by then."""
    page.evaluate("() => { window.__ud05Frames = 0; }")
    page.wait_for_function(FRAMES5_JS, polling="raf", timeout=3000)


def open_modal(page):
    page.locator(".excel-calendar__corner[data-mode]").first.click()
    page.wait_for_function(MODAL_OPEN_JS)


def close_modal(page):
    page.locator("#filterModal .cal-filter-modal__footer .btn-primary").click()
    page.wait_for_function(MODAL_CLOSED_JS)


def type_search(page, text, keys=False):
    """Put ``text`` into the filter modal's search box (an ``input`` event; ``keys``: key by key, then Enter) and close the modal."""
    open_modal(page)
    box = page.locator("#filterSearchInput")
    if keys and text:
        box.fill("")
        box.press_sequentially(text)
        box.press("Enter")
    else:
        box.fill(text)
    close_modal(page)
    settle(page)


def set_group_enabled(page, gid, enabled):
    open_modal(page)
    page.locator(f'#filterCategoryList input[type=checkbox][value="{gid}"]').set_checked(enabled)
    close_modal(page)
    settle(page)


def press_clear(page):
    open_modal(page)
    page.locator("#filterModal .cal-filter-modal__footer .btn-ghost").click()
    close_modal(page)
    settle(page)


def refresh_grid(page):
    """The in-place grid refresh every save ends with; returns when the swapped-in grid is drawn and the refresh is idle."""
    seen = page.evaluate(ud02.REFRESH_WATCH_JS)
    page.evaluate("() => { triggerCalendarRefresh(); }")
    page.wait_for_function(ud02.REFRESHED_JS, arg=seen)
    settle(page)


# ------------------------------------------------------------------------------------------------------------------ the picks
def pick_token(rows, g, h):
    """A search text that matches a lazy row of G, a lazy row of H and a reached row of a third group (3 rows outside G at least), but not every
    row of G or H.  The last two constraints are dropped (in that order) when the view has no such text.  Returns ``(token, level)``."""
    words = set()
    for r in rows:
        for w in re.sub(r"[\s⋮]+", " ", r["label"]).strip().split(" "):
            for n in (3, 4, 5, 6):
                words.update(w[i:i + n] for i in range(len(w) - n + 1))
    total = {gid: sum(1 for r in rows if r["group"] == gid) for gid in (g, h)}
    for level in (0, 1, 2):
        best = None
        for t in sorted(words):
            m = [r for r in rows if t in r["label"] or t in r["names"]]
            in_g = [r for r in m if r["group"] == g]
            in_h = [r for r in m if r["group"] == h]
            if not (any(r["lazy"] for r in in_g) and any(r["lazy"] for r in in_h)):
                continue
            if level < 2 and (len(in_g) == total[g] or len(in_h) == total[h]):
                continue
            visible_others = [r for r in m if r["group"] not in (g, h) and not r["lazy"]]
            if level < 1 and (not visible_others or len(in_h) + len(visible_others) < 3):
                continue
            if best is None or len(m) < best[0]:
                best = (len(m), t)
        if best:
            return best[1], level
    return None, None


# ------------------------------------------------------------------------------------------------------------------ the cases
def case_search_collapsed(page, url, flow, g, h, token, problems, rec):
    w, tok = f"{flow}/search-collapsed", ascii(token)
    ud02.open_fresh(page, url)
    ud02.toggle(page, g, True)
    st0 = snap(page)
    rec["collapsed"] = slim5(st0)
    lazy0 = set(lazy_ids(st0))                                    # the rows past the lazy window at this point
    verify5(problems, f"{w}: MID collapsed, no search", st0, "", {g}, set())

    type_search(page, token, keys=True)
    st = snap(page)
    rec["search"] = slim5(st)
    verify5(problems, f"{w}: search {tok} over a collapsed group", st, token, {g}, set())
    exp = oracle(st, token, {g}, set())
    in_g = [r for r in st["rows"] if r["group"] == g]
    in_h = [r for r in st["rows"] if r["group"] == h]
    check(problems, not any(r["shown"] for r in in_g), f"{w}: search {tok}: {sum(1 for r in in_g if r['shown'])} of {len(in_g)} rows of the collapsed group {g} are displayed")
    check(problems, all(r["shown"] for r in in_h if exp[r["id"]]["match"]) and any(r["shown"] and r["id"] in lazy0 for r in in_h),
          f"{w}: search {tok}: the matching rows of {h} past the lazy window must be displayed")
    check(problems, st["input"] == token, f"{w}: the search box reads {st['input']!r}")
    ui.shot(page, f"ud_05_{flow}_search_collapsed")

    ud02.toggle(page, g, False)                                   # expand MID while the search is active
    st = snap(page)
    rec["searchExpanded"] = slim5(st)
    verify5(problems, f"{w}: MID expanded during the search", st, token, set(), set())
    exp = oracle(st, token, set(), set())
    check(problems, sorted(r["id"] for r in st["rows"] if r["group"] == g and r["shown"]) == sorted(r["id"] for r in st["rows"] if r["group"] == g and exp[r["id"]]["match"]),
          f"{w}: expanding {g} during the search must show exactly its matching rows")
    ud02.toggle(page, g, True)
    st = snap(page)
    verify5(problems, f"{w}: MID collapsed again during the search", st, token, {g}, set())
    everything = {hd["id"] for hd in st["heads"]}                 # the toolbar's functions go through the same rule
    page.evaluate("() => expandAllGroups()")
    verify5(problems, f"{w}: expandAllGroups() during the search", snap(page), token, set(), set())
    page.evaluate("() => collapseAllGroups()")
    verify5(problems, f"{w}: collapseAllGroups() during the search", snap(page), token, everything, set())
    page.evaluate("() => expandAllGroups()")
    verify5(problems, f"{w}: expandAllGroups() again during the search", snap(page), token, set(), set())
    ud02.toggle(page, g, True)

    type_search(page, "")                                         # the empty search
    st = snap(page)
    rec["searchCleared"] = slim5(st)
    verify5(problems, f"{w}: the search emptied, MID still collapsed", st, "", {g}, set())
    check(problems, lazy_ids(st) == lazy_ids(st0) and shown_ids(st) == shown_ids(st0),
          f"{w}: the empty search must bring back the state before the search: lazy-pending {len(lazy_ids(st))} / {len(lazy_ids(st0))}, shown {len(shown_ids(st))} / {len(shown_ids(st0))}")
    check(problems, ud02.load_all(page, rec), f"{w}: the lazy loader did not finish after the search was emptied ({rec.get('load')})")
    st = snap(page)
    rec["afterLoad"] = slim5(st)
    verify5(problems, f"{w}: after loading everything", st, "", {g}, set())


def case_search_plain(page, url, flow, g, h, token, problems, rec):
    """Nothing collapsed: a search finds the rows past the lazy window, and the empty search puts the window back."""
    w, tok = f"{flow}/search-plain", ascii(token)
    ud02.open_fresh(page, url)
    st0 = snap(page)
    verify5(problems, f"{w}: fresh load", st0, "", set(), set())
    type_search(page, token)
    st = snap(page)
    rec["search"] = slim5(st)
    verify5(problems, f"{w}: search {tok}", st, token, set(), set())
    exp = oracle(st, token, set(), set())
    past = [r["id"] for r in st["rows"] if r["id"] in set(lazy_ids(st0)) and exp[r["id"]]["match"]]
    check(problems, len(past) >= 2 and all(r["shown"] for r in st["rows"] if r["id"] in past),
          f"{w}: search {tok}: the matching rows past the lazy window ({len(past)}) must all be displayed")
    page.evaluate(SCROLL_END_JS)                                  # scroll to the very end during the search: the loader must stay quiet
    settle(page)
    st2 = snap(page)
    verify5(problems, f"{w}: search {tok}, scrolled to the end", st2, token, set(), set())
    check(problems, lazy_ids(st2) == lazy_ids(st) and shown_ids(st2) == shown_ids(st),
          f"{w}: scrolling to the end during the search changed the rows: lazy-pending {len(lazy_ids(st2))} / {len(lazy_ids(st))}, shown {len(shown_ids(st2))} / {len(shown_ids(st))}")
    page.evaluate(TOP_JS)
    type_search(page, "")
    st = snap(page)
    rec["cleared"] = slim5(st)
    verify5(problems, f"{w}: the search emptied", st, "", set(), set())
    check(problems, lazy_ids(st) == lazy_ids(st0) and shown_ids(st) == shown_ids(st0), f"{w}: the empty search must give the fresh-load state back: lazy {len(lazy_ids(st))} / {len(lazy_ids(st0))}, shown {len(shown_ids(st))} / {len(shown_ids(st0))}")
    check(problems, ud02.load_all(page, rec), f"{w}: the lazy loader did not finish ({rec.get('load')})")
    verify5(problems, f"{w}: after loading everything", snap(page), "", set(), set())


def case_group_filter(page, url, flow, g, h, x, problems, rec):
    w = f"{flow}/group-filter"
    ud02.open_fresh(page, url)
    ud02.toggle(page, g, True)
    def step(label, toggles, collapsed, disabled):
        for gid, enabled in toggles:
            set_group_enabled(page, gid, enabled)
        st = snap(page)
        rec[label] = slim5(st)
        verify5(problems, f"{w}: {label} (no search text)", st, "", collapsed, disabled)

    step(f"disable {x}", [(x, False)], {g}, {x})
    step(f"disable {h} as well", [(h, False)], {g}, {x, h})
    step("enable both again", [(x, True), (h, True)], {g}, set())
    step(f"disable the collapsed {g}", [(g, False)], {g}, {g})
    step(f"enable the collapsed {g} again", [(g, True)], {g}, set())
    set_group_enabled(page, x, False)
    ud02.toggle(page, g, False)                                   # expand MID while a group is disabled: its reached rows show, the lazy ones stay lazy
    st = snap(page)
    rec["expandWithDisabled"] = slim5(st)
    verify5(problems, f"{w}: expand {g} while {x} is disabled", st, "", set(), {x})
    check(problems, ud02.load_all(page, rec), f"{w}: the lazy loader did not finish with a disabled group ({rec.get('load')})")
    verify5(problems, f"{w}: after loading everything with {x} disabled", snap(page), "", set(), {x})
    set_group_enabled(page, x, True)
    verify5(problems, f"{w}: {x} enabled again, everything loaded", snap(page), "", set(), set())


def case_clear_restores(page, url, flow, g, h, x, token, problems, rec):
    w, tok = f"{flow}/clear-restores", ascii(token)
    ud02.open_fresh(page, url)
    ud02.toggle(page, g, True)
    first_lazy = len(lazy_ids(snap(page)))
    before = page.evaluate(ud02.LAZY_COUNT_JS)
    page.evaluate(ud02.SCROLL_JS)                                 # the user scrolls to the sentinel: one batch is revealed
    page.wait_for_function(ud02.PROGRESS_JS, arg=before, timeout=5000, polling="raf")
    settle(page)
    st0 = snap(page)
    rec["afterOneBatch"] = slim5(st0)
    rec["batch"] = {"lazyAtLoad": first_lazy, "lazyAfterScroll": len(lazy_ids(st0))}
    check(problems, 0 < len(lazy_ids(st0)) < first_lazy, f"{w}: precondition: one scroll must reveal some but not all of the {first_lazy} lazy rows, {len(lazy_ids(st0))} are left")
    verify5(problems, f"{w}: after one batch, MID collapsed", st0, "", {g}, set())

    for how in ("empty search", "Clear button"):
        type_search(page, token)
        set_group_enabled(page, x, False)                         # a search AND a disabled group
        st = snap(page)
        verify5(problems, f"{w}/{how}: search {tok} and {x} disabled", st, token, {g}, {x})
        if how == "empty search":
            type_search(page, "")
            st = snap(page)
            verify5(problems, f"{w}/{how}: the search emptied, {x} still disabled", st, "", {g}, {x})
            set_group_enabled(page, x, True)
        else:
            press_clear(page)
        st = snap(page)
        rec[how] = slim5(st)
        verify5(problems, f"{w}/{how}: back to the state before the search", st, "", {g}, set())
        check(problems, lazy_ids(st) == lazy_ids(st0) and shown_ids(st) == shown_ids(st0),
              f"{w}/{how}: the rows scrolled into view stay revealed and the rest is lazy-pending again: lazy {len(lazy_ids(st))} / {len(lazy_ids(st0))}, shown {len(shown_ids(st))} / {len(shown_ids(st0))}")
        check(problems, st["input"] == "", f"{w}/{how}: the search box reads {st['input']!r}")
        if how == "Clear button":
            open_modal(page)
            unchecked = page.evaluate(UNCHECKED_JS)
            close_modal(page)
            check(problems, unchecked == 0, f"{w}/{how}: Clear must enable every group, {unchecked} checkbox(es) are unchecked")

    before = len(lazy_ids(snap(page)))                            # scrolling goes on revealing in batches
    page.evaluate(ud02.SCROLL_JS)
    page.wait_for_function(ud02.PROGRESS_JS, arg=before, timeout=5000, polling="raf")
    settle(page)
    st = snap(page)
    left = len(lazy_ids(st))
    rec["nextBatch"] = {"before": before, "after": left}
    check(problems, 0 < before - left and ((before - left) % BATCH == 0 or left == 0),
          f"{w}: one more scroll must reveal whole batches of {BATCH} (or the rest): {before} -> {left}")
    verify5(problems, f"{w}: one more batch", st, "", {g}, set())
    check(problems, ud02.load_all(page, rec), f"{w}: the lazy loader did not finish ({rec.get('load')})")
    st = snap(page)
    rec["afterLoad"] = slim5(st)
    verify5(problems, f"{w}: after loading everything", st, "", {g}, set())
    ud02.toggle(page, g, False)
    verify5(problems, f"{w}: MID expanded after everything is loaded", snap(page), "", set(), set())


def case_grid_refresh(page, url, flow, g, h, x, token, problems, rec):
    w, tok = f"{flow}/grid-refresh", ascii(token)
    ud02.open_fresh(page, url)
    ud02.toggle(page, g, True)
    set_group_enabled(page, x, False)
    type_search(page, token)
    verify5(problems, f"{w}: before the refresh (search {tok}, {x} disabled, MID collapsed)", snap(page), token, {g}, {x})
    refresh_grid(page)
    st = snap(page)
    rec["refreshWithSearch"] = slim5(st)
    verify5(problems, f"{w}: right after the refresh with the search kept", st, token, {g}, {x})
    check(problems, st["input"] == token, f"{w}: the refresh must keep the search text, the box reads {st['input']!r}")

    type_search(page, "")
    reach = snap(page)                                            # the loader has reached nothing past row 50 yet
    refresh_grid(page)                                            # no search: R97 - the loader's reach is carried over, so the same rows are lazy-pending
    st = snap(page)
    rec["refreshNoSearch"] = slim5(st)
    verify5(problems, f"{w}: right after a refresh without search", st, "", {g}, {x})
    check(problems, len(lazy_ids(st)) > 0 and st["sentinel"] is not None, f"{w}: rows remain past the loader's reach, so it must be armed again on the swapped-in grid: {slim5(st)}")
    check(problems, lazy_ids(st) == lazy_ids(reach), f"{w}: the refresh must carry the loader's reach: lazy-pending {len(lazy_ids(st))} / {len(lazy_ids(reach))} before it")
    check(problems, ud02.load_all(page, rec), f"{w}: the lazy loader did not finish after the refresh ({rec.get('load')})")
    verify5(problems, f"{w}: after loading everything", snap(page), "", {g}, {x})
    set_group_enabled(page, x, True)
    verify5(problems, f"{w}: {x} enabled again", snap(page), "", {g}, set())


# One read of the keyboard focus (which cell, is its row displayed and inside the grid's visible area) and the scroll position (the grid's own
# scroll box, the page, the horizontal offset).
CELL_STATE_JS = r"""() => {
  const a = document.activeElement, c = a && a.closest ? a.closest('.excel-calendar__cell') : null;
  const tr = c ? c.closest('tr[data-row-id]') : null, g = document.querySelector('.excel-calendar');
  const inView = () => { const r = tr.getBoundingClientRect(), b = g.getBoundingClientRect(); return r.bottom > b.top && r.top < b.bottom && r.height > 0; };
  return { row: c ? c.getAttribute('data-row-id') : null, date: c ? c.getAttribute('data-date') : null,
           inGrid: !!(c && g && g.contains(c)), shown: !!tr && getComputedStyle(tr).display !== 'none', inView: !!(tr && g) && inView(),
           top: g ? g.scrollTop : 0, left: g ? g.scrollLeft : 0, wtop: window.scrollY };
}"""
SCROLL_TOLERANCE = 4                             # px: rounding, not a clamp


def not_lazy_ids(st):
    return [r["id"] for r in st["rows"] if not r["lazy"]]


def drop_rows_in_refresh(page, drop_ids):
    """Cut the rows ``drop_ids`` out of the HTML the in-place refresh fetches (an XHR to the view's own URL): the server's row set changed between
    two renders.  Returns ``(hits, undo)``: how many row elements were cut, and the function that removes the interception again."""
    hits = {"rows": 0}

    def handler(route, request):
        if request.headers.get("x-requested-with") != "XMLHttpRequest":
            route.continue_()
            return
        resp = route.fetch()
        body = resp.text()
        for rid in drop_ids:
            body, n = re.subn(r'<tr\b[^>]*\bdata-row-id="' + re.escape(rid) + r'"[^>]*>.*?</tr>', "", body, flags=re.S)
            hits["rows"] += n
        route.fulfill(response=resp, body=body, headers={k: v for k, v in resp.headers.items() if k.lower() not in ("content-length", "content-encoding")})

    def matcher(u):
        return urlparse(u).path == "/Calendar/Shifts"

    page.route(matcher, handler)
    return hits, (lambda: page.unroute(matcher, handler))


def verify_carried(problems, where, page, before, reached, lazy, st):
    """After an in-place refresh: the focused cell, the scroll position and the loader's reach are what they were.  ``before``: ``CELL_STATE_JS``
    before the refresh; ``reached``: the ids of the rows the loader had let through; ``lazy``: the ids it had not.  Returns ``CELL_STATE_JS`` after it."""
    after = page.evaluate(CELL_STATE_JS)
    check(problems, after["row"] == before["row"] and after["date"] == before["date"] and after["inGrid"],
          f"{where}: the cell that had focus ({before['row']} {before['date']}) must still be document.activeElement in the swapped-in grid: "
          f"now {after['row']} {after['date']}, inside the grid {after['inGrid']}")
    check(problems, after["shown"], f"{where}: the row of the focused cell ({before['row']}) is hidden")
    check(problems, after["inView"], f"{where}: the row of the focused cell ({before['row']}) is not inside the grid's visible area")
    check(problems, all(abs(after[k] - before[k]) <= SCROLL_TOLERANCE for k in ("top", "left", "wtop")),
          f"{where}: the scroll position must be kept: grid top {before['top']} -> {after['top']}, left {before['left']} -> {after['left']}, "
          f"page {before['wtop']} -> {after['wtop']}")
    present = {r["id"] for r in st["rows"]}
    shown = {r["id"] for r in st["rows"] if r["shown"]}
    gone = [i for i in reached if i in present and i not in shown]
    check(problems, not gone, f"{where}: {len(gone)} row(s) the loader had already revealed are hidden again: {gone[:4]}")
    check(problems, lazy_ids(st) == lazy, f"{where}: only the rows past the loader's reach may be lazy-pending again: {len(lazy_ids(st))} are, expected the same {len(lazy)} as before")
    return after


def case_refresh_reach(page, url, flow, problems, rec):
    w = f"{flow}/refresh-reach"
    ud02.open_fresh(page, url)
    settle(page)
    lazy0 = lazy_ids(snap(page))
    if not check(problems, len(lazy0) >= 25, f"{w}: the view needs at least 25 lazy-pending rows, it has {len(lazy0)}"):
        return
    before_n = page.evaluate(ud02.LAZY_COUNT_JS)
    page.evaluate(ud02.SCROLL_JS)                                 # the loader reveals ONE batch
    page.wait_for_function(ud02.PROGRESS_JS, arg=before_n, timeout=3000, polling="raf")
    settle(page)
    target = lazy0[2]                                             # a row the loader revealed, well above its sentinel
    check(problems, page.evaluate(ud02.FOCUS_ROW_JS, target), f"{w}: could not focus a cell of {target}")
    settle(page)
    st1 = snap(page)
    before = page.evaluate(CELL_STATE_JS)
    rec["before"] = {"cell": before, "state": slim5(st1)}
    verify5(problems, f"{w}: before the refresh (one batch revealed, a cell of {target} focused)", st1, "", set(), set())
    lazy_b, reached_b = lazy_ids(st1), not_lazy_ids(st1)
    if not check(problems, bool(lazy_b) and before["row"] == target and before["top"] + before["wtop"] > 0,
                  f"{w}: the set-up needs rows left lazy-pending, the focus on {target} and a scrolled view: lazy {len(lazy_b)}, focus {before['row']}, "
                  f"scroll {before['top']} / {before['wtop']}"):
        return

    refresh_grid(page)                                            # the in-place refresh every save ends with
    st2 = snap(page)
    verify5(problems, f"{w}: right after the in-place refresh", st2, "", set(), set())
    after = verify_carried(problems, f"{w}: right after the in-place refresh", page, before, reached_b, lazy_b, st2)
    rec["afterRefresh"] = {"cell": after, "state": slim5(st2)}
    check(problems, st2["sentinel"] is not None and st2["loading"] is not None, f"{w}: rows remain past the loader's reach, so it must be armed again")

    order = not_lazy_ids(st2)                                     # rows cut from the next refresh: three of the first rows and the last revealed one
    drop = order[3:6] + [order[-1]]
    hits, undo = drop_rows_in_refresh(page, drop)
    try:
        refresh_grid(page)
    finally:
        undo()
    st3 = snap(page)
    rec["afterShorterRefresh"] = {"dropped": drop, "cut": hits["rows"], "state": slim5(st3)}
    check(problems, hits["rows"] >= len(drop) and not ({r["id"] for r in st3["rows"]} & set(drop)),
          f"{w}: set-up: the intercepted refresh must have cut {drop} out of the grid, it cut {hits['rows']} row element(s)")
    verify5(problems, f"{w}: after a refresh whose grid has {len(drop)} rows fewer", st3, "", set(), set())
    verify_carried(problems, f"{w}: after a refresh whose grid has {len(drop)} rows fewer", page, after, [i for i in reached_b if i not in drop], lazy_b, st3)

    check(problems, ud02.load_all(page, rec), f"{w}: the lazy loader did not finish ({rec.get('load')})")
    refresh_grid(page)                                            # the loader had reached every row: nothing to arm
    st4 = snap(page)
    rec["afterFullLoadRefresh"] = slim5(st4)
    verify5(problems, f"{w}: after a refresh once the loader had reached every row", st4, "", set(), set())
    check(problems, not lazy_ids(st4) and st4["sentinel"] is None and st4["loading"] is None,
          f"{w}: the loader had reached every row, so nothing may be lazy-pending after a refresh and no sentinel may be left: {slim5(st4)}")


def walk(page, st, expected, region, w, problems, rec, key):
    """ArrowDown, then ArrowUp, across the rows of ``region`` (a group the rule hides): from the last shown row before it, up to 4 rows past it.
    ``expected``: the ids of the rows the rule shows, in order; every landing must be the next row of ``expected`` - never a hidden row."""
    first = min((r["pos"] for r in st["rows"] if r["group"] == region), default=None)
    pos = {r["id"]: r["pos"] for r in st["rows"]}
    before = [i for i, rid in enumerate(expected) if first is not None and pos[rid] < first]
    if not check(problems, bool(before) and len(expected) - 1 - before[-1] >= 1,
                 f"{w}: the walk needs a shown row before {region} and one after it: {len(before)} before, {len(expected)} shown"):
        return
    start = before[-1]
    check(problems, page.evaluate(ud02.FOCUS_ROW_JS, expected[start]), f"{w}: could not focus a cell of {expected[start]}")
    idx, path = start, []
    steps = min(len(expected) - 1 - start, 4)
    for press, k in enumerate(["ArrowDown"] * steps + ["ArrowUp"] * steps):
        page.keyboard.press(k)
        landed = page.evaluate(ud02.ACTIVE_ROW_JS)
        idx = max(0, min(len(expected) - 1, idx + (1 if k == "ArrowDown" else -1)))
        path.append({"key": k, "landed": landed, "expected": expected[idx]})
        check(problems, landed == expected[idx], f"{w}: press {press + 1} ({k}) landed on {landed!r}, expected {expected[idx]!r}")
    rec[key] = path


def case_keyboard(page, url, flow, g, h, x, token, problems, rec):
    w, tok = f"{flow}/keyboard", ascii(token)
    ud02.open_fresh(page, url)
    ud02.toggle(page, g, True)
    type_search(page, token)
    st = snap(page)
    exp = oracle(st, token, {g}, set())
    walk(page, st, [r["id"] for r in st["rows"] if exp[r["id"]]["shown"]], g, f"{w}: search {tok}, MID collapsed", problems, rec, "searchPath")

    type_search(page, "")
    set_group_enabled(page, x, False)
    st = snap(page)
    exp = oracle(st, "", {g}, {x})
    walk(page, st, [r["id"] for r in st["rows"] if exp[r["id"]]["shown"]], x, f"{w}: no search, MID collapsed, {x} disabled", problems, rec, "filterPath")
    check(problems, ud02.load_all(page, rec), f"{w}: the lazy loader did not finish ({rec.get('load')})")
    st = snap(page)
    exp = oracle(st, "", {g}, {x})
    walk(page, st, [r["id"] for r in st["rows"] if exp[r["id"]]["shown"]], g, f"{w}: everything loaded, MID collapsed, {x} disabled", problems, rec, "loadedPath")


# ------------------------------------------------------------------------------------------------------------------ the flows
def run_flow(ctx, flow, url, problems, ev, page_errors, dialogs, langs, uid):
    culture, rtl = CULTURES[flow], flow == "rtl"
    out = ev.setdefault(flow, {"culture": culture, "cases": {}})
    cases = out["cases"]
    context = ctx.new_context()
    page = ui.login(context, PERSONA)
    langs.setdefault("afterLogin", preferred_language(uid))
    set_culture(context, culture)                    # AFTER the login: the login rewrites the cookie from the stored preference
    page.on("pageerror", lambda e: page_errors.append(f"{flow}: {e}"))
    page.on("dialog", lambda d: (dialogs.append(f"{flow}: {d.type}: {d.message}"), d.dismiss()))
    picks = None
    try:
        with Section(problems, f"{flow}/start"):
            ui.goto(page, url)
            page.wait_for_function(ud02.TABLE_READY_JS)
            out["storageAtStart"] = page.evaluate(ud02.STORED_JS, STORAGE)
            check(problems, out["storageAtStart"] is None, f"{flow}/start: the context starts with a collapse state: {out['storageAtStart']!r}")
            st = snap(page)
            out["start"] = slim5(st)
            check(problems, st["lang"].startswith("he") == rtl and (st["dir"] == "rtl") == rtl, f"{flow}/start: page lang/dir is {st['lang']!r}/{st['dir']!r}, the flow is {culture}")
            check(problems, st["collapseAllButton"] is not None and has_hebrew(st["collapseAllButton"]) == rtl,
                  f"{flow}/start: the localized 'collapse all' button reads {st['collapseAllButton']!r} in {culture}")
            old = ud02.read_state(page)
            check(problems, old["rows"] > 50 and old["lazyHidden"] == old["rows"] - 50 and old["sentinel"] and old["loading"],
                  f"{flow}/start: the view needs more than 50 rows and an armed lazy loader: {ud02.slim(old)}")
            mid, tail = ud02.pick_groups(old)
            if check(problems, mid is not None and tail is not None,
                     f"{flow}/start: the view needs a group straddling the 50th row and a second group with lazy-hidden rows: {ud02.slim(old)}"):
                token, level = pick_token(st["rows"], mid["id"], tail["id"])
                # X: a group without lazy rows that is not the first group of the view (so shown rows come before it too), the biggest one
                cands = [hd for i, hd in enumerate(old["groups"]) if i > 0 and hd["id"] not in (mid["id"], tail["id"]) and hd["lazy"] == 0 and hd["rows"] > 0]
                other = max(cands, key=lambda hd: hd["rows"])["id"] if cands else None
                if check(problems, token is not None and other is not None,
                         f"{flow}/start: the view needs a search text that matches a lazy row of {mid['id']} and of {tail['id']}, and a group without lazy rows: token={token is not None}, group={other}"):
                    picks = (mid["id"], tail["id"], other, token)
                    out["picks"] = {"mid": {k: mid[k] for k in ("id", "name", "rows", "first", "last", "lazy")},
                                    "tail": {k: tail[k] for k in ("id", "name", "rows", "first", "last", "lazy")}, "other": other,
                                    "token": token, "tokenLevel": level, "tokenAscii": ascii(token)}
        if picks is None:
            return
        g, h, x, token = picks
        for name, fn, args in (("search-plain", case_search_plain, (g, h, token)), ("search-collapsed", case_search_collapsed, (g, h, token)),
                               ("group-filter", case_group_filter, (g, h, x)),
                               ("clear-restores", case_clear_restores, (g, h, x, token)), ("grid-refresh", case_grid_refresh, (g, h, x, token)),
                               ("refresh-reach", case_refresh_reach, ()), ("keyboard", case_keyboard, (g, h, x, token))):
            with Section(problems, f"{flow}/{name}"):
                fn(page, url, flow, *args, problems, cases.setdefault(name, {}))
    finally:
        with Section(problems, f"{flow}/cleanup"):
            page.evaluate("(k) => localStorage.removeItem(k)", STORAGE)
            out["storageAtEnd"] = page.evaluate(ud02.STORED_JS, STORAGE)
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
    ev = {"build": ctx.cfg.build_sha, "persona": PERSONA, "userId": uid, "url": url}
    langs = {"before": preferred_language(uid)}
    try:
        with Section(problems, "served-code"):
            # JS is minified at BUILD time and the instance serves its own published copy: a literal of the new code proves the browser flows below
            # ran against a build that has it (and, on the base build, that it is absent).
            ev["servedCode"] = {f"{path} {literal}": ui.served_literal(path, literal) for path, literal in SERVED_LITERALS}
            for key, found in ev["servedCode"].items():
                check(problems, found, f"served-code: the instance does not serve the UD-05 code: {key} is missing")
        for flow in ("ltr", "rtl"):
            run_flow(ctx, flow, url, problems, ev, page_errors, dialogs, langs, uid)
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
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {[ascii(e) for e in page_errors[:3]]!r}")
        if dialogs:
            problems.append(f"{len(dialogs)} native dialog(s): {[ascii(d) for d in dialogs[:3]]!r}")
        ev["pageErrors"], ev["dialogs"], ev["problems"] = page_errors[:10], dialogs[:10], problems
        ctx.save("evidence", ev)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "problems": 0, "cases": {f: sorted(ev[f]["cases"]) for f in CULTURES if f in ev}}
