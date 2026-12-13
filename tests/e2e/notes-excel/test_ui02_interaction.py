"""UI-02 phase B (interaction): the expand popover, the touch / print rules, past-day dimming and accessibility (axe) of the annotation layer.

Same harness as ``test_ui02_rendering.py`` (``ui02_kit``): opt-in, switch flipped through the Owner page, rows written through the app's endpoints and
removed again (digest equality), ``PreferredLanguage`` restored.  There is no editor yet (UI-03): this file tests what a user can DO today - open the
popover from the expand button / the marker, read, scroll, close, tab through the controls.

    python tests\\e2e\\notes-excel\\run_e2e.py --lane 1 --only "ui02*"       (or --only test_ui02_interaction)

Cases: popover-open-close, popover-scroll (I-5, N2), popover-placement, popover-keyboard, popover-rtl-he, popover-phone-412, past-dimming (I-3),
axe-light, axe-dark, axe-he, print.  RED expectation on the build before UI-02 (f44e733): the expand script does not exist, no annotation markup is drawn,
so every case fails.  Fix round 1 (build 0da4d64, the UI-02-FX app fixes) turns what the first run only recorded into assertions: the popover's z-index sits
between the sticky header and the bottom sheet / modals (F8), a second click or tap on the opener closes the popover (F6), the controls' names carry the row and
the day (F9), no annotation node fails axe in the current week (F1), the week-view cell marker meets the 24 px target size on a coarse pointer (C29), the
popover's scroll chaining is tested from a page that can scroll (N2).  Fix round 2 (build e67e360, with UI-02-FX2 / UI-03b / UI-04 / UI-05 merged): the notes
MARKER opens the notes panel (the pinned aside; on a phone the page /Calendar/Notes) and no longer the text popover (UI-04); on a phone no control of the layer
ever opens the cell's bottom sheet (AF-3), the expand control opens exactly one popover, a second tap / an outside tap closes it (F6 on touch), and a tap on the
cell itself still opens the sheet, now with the "Text and notes" entries (UI-05); F8 is also a hit test (the popover over the sticky label column, with a z-index
control); the past day is yesterday (works on a Sunday / Monday); the contrast of today's band is measured against an opaque background.  Perf budgets (CellFragment p95, TTFB, markup bytes on dense data) are NOT here: they belong to the later perf visit.
"""
import json

import ui
import ui02_kit as K

NAME = "UI-02 phase B interaction (popover, dimming, print, axe)"
TAGS = ("ui-02", "popover", "ui02-a11y", "browser")      # not "a11y": that tag would pull this switch-flipping test into the a11y suite
DEFAULT = False

DESKTOP = {"width": 1440, "height": 900}
PHONE = {"width": 412, "height": 915}
LABEL = "ui02i"
OPEN_JS = "() => !!document.querySelector('.cal-annot-popover')"
CLOSED_JS = "() => !document.querySelector('.cal-annot-popover')"


# ------------------------------------------------------------------------------------------------------------------ helpers
def open_grid(page, url, rows=()):
    ui.goto(page, url)
    page.wait_for_selector(".excel-calendar")
    for r in rows:
        ui.reveal_row(page, r)
    K.wait_named(page)


def sel_cell(row, date):
    return f'.excel-calendar__cell[data-row-id="{row}"][data-date="{date}"]'


def sel_header(date):
    return f'th.excel-calendar__header-day[data-date="{date}"]'


def popover(page):
    return page.evaluate(K.POPOVER_JS)


Z_JS = r"""() => { const z = e => (e ? (parseInt(getComputedStyle(e).zIndex, 10) || 0) : null); const q = s => document.querySelector(s); const all = s => Array.from(document.querySelectorAll(s));
  const tok = n => parseInt(getComputedStyle(document.documentElement).getPropertyValue(n), 10);
  const max = a => (a.length ? Math.max(...a) : null);
  return { popover: z(q('.cal-annot-popover')), theadCells: max(all('.excel-calendar thead th').map(z)), rowLabels: max(all('.excel-calendar__row-label').map(z)),
           sheetBackdrop: z(q('.bottom-sheet__backdrop')), sheetContent: z(q('.bottom-sheet__content')), modalBackdrop: z(q('.modal-backdrop')),
           tokens: { stickyCorner: tok('--z-sticky-corner'), fixed: tok('--z-fixed'), modalBackdrop: tok('--z-modal-backdrop'), modal: tok('--z-modal') } }; }"""


def wait_popover_filled(page):
    """The popover appears at once with 'loading' and is filled by GET Cell: wait for the first section."""
    page.wait_for_selector(".cal-annot-popover .cal-annot-popover__section, .cal-annot-popover .cal-annot-popover__body:not(:has(*))", timeout=15000)
    page.wait_for_function("() => { const b = document.querySelector('.cal-annot-popover__body'); return !!b && b.querySelector('.cal-annot-popover__section') !== null; }")


def click_open(page, selector, touch=False, E=None):
    """Click (or tap) the centre of the control and wait for the popover; the point the browser hits must be the control itself."""
    pt = K.click_at(page, selector, touch=touch)
    if E is not None:
        E.check(pt["hit"] == "self", f"the control {selector.split(' ')[-1]} is covered by {pt['hit']!r} at its centre ({pt['x']:.0f},{pt['y']:.0f})")
    page.wait_for_selector(".cal-annot-popover")
    wait_popover_filled(page)


# The notes panel (UI-04): since UI-04 the notes marker opens it (the pinned aside on a wide screen, the page /Calendar/Notes on a narrow one), no
# longer the text popover.
PANEL_JS = r"""() => { const a = document.getElementById('calCellNotesAside'); if (!a) return { exists: false, open: false };
  const r = a.getBoundingClientRect(); const cs = getComputedStyle(a); const title = document.getElementById('calCellNotesTitle');
  return { exists: true, open: !a.hidden && cs.display !== 'none' && r.width > 0 && r.height > 0, hidden: a.hidden, cls: a.className, labelledby: a.getAttribute('aria-labelledby'),
           title: title ? title.textContent.trim() : null, bodyClass: document.body.classList.contains('cal-notes-open'), focusInside: a.contains(document.activeElement),
           text: a.textContent, parent: a.parentElement.tagName }; }"""
PANEL_OPEN_JS = "() => { const a = document.getElementById('calCellNotesAside'); return !!a && !a.hidden && a.getBoundingClientRect().width > 0; }"
PANEL_HAS_JS = "(t) => { const a = document.getElementById('calCellNotesAside'); return !!a && !a.hidden && a.textContent.includes(t); }"
PANEL_CLOSED_JS = "() => { const a = document.getElementById('calCellNotesAside'); return !a || a.hidden || a.getBoundingClientRect().width === 0; }"
# F8 where it can be SEEN (review rr1): a point that lies inside the popover AND inside a sticky part of the grid (a thead cell / the row-label
# column) -> what the browser hits there, with the popover's own z-index and with it forced down to 1 (the negative control), then restored
OVER_STICKY_JS = r"""() => { const p = document.querySelector('.cal-annot-popover'); if (!p) return null; const pr = p.getBoundingClientRect();
  const sticky = Array.from(document.querySelectorAll('.excel-calendar thead th, .excel-calendar__row-label')).filter(e => getComputedStyle(e).position === 'sticky');
  let best = null; for (const e of sticky) { const r = e.getBoundingClientRect(); const l = Math.max(r.left, pr.left), t = Math.max(r.top, pr.top), rr = Math.min(r.right, pr.right), b = Math.min(r.bottom, pr.bottom);
    if (rr - l >= 4 && b - t >= 4 && (!best || (rr - l) * (b - t) > best.area)) best = { area: (rr - l) * (b - t), x: (l + rr) / 2, y: (t + b) / 2, el: e, what: e.tagName + '.' + (e.className + '').split(' ')[0], z: getComputedStyle(e).zIndex }; }
  if (!best) return { overlap: false, popover: [pr.left, pr.top, pr.right, pr.bottom], sticky: sticky.length };
  const hit = () => { const t = document.elementFromPoint(best.x, best.y); return !t ? null : (p.contains(t) ? 'popover' : (best.el.contains(t) ? 'sticky' : (t.className || t.tagName) + '')); };
  const own = hit(); const keep = p.style.zIndex; p.style.zIndex = '1'; const forced = hit(); p.style.zIndex = keep; const again = hit();
  return { overlap: true, x: best.x, y: best.y, area: best.area, sticky: best.what, stickyZ: best.z, hitOwn: own, hitWithZ1: forced, hitRestored: again, popoverZ: getComputedStyle(p).zIndex }; }"""


def in_viewport(r, vw, vh, m=0):
    return r["l"] >= m - 0.5 and r["t"] >= m - 0.5 and r["r"] <= vw - m + 0.5 and r["b"] <= vh - m + 0.5


def active_is(page, selector):
    return page.evaluate("(s) => { const e = document.querySelector(s); return !!e && document.activeElement === e; }", selector)


def annot_nodes(result):
    """The axe nodes (violations / incomplete) that belong to the annotation layer."""
    marks = ("cal-annot", "cal-notes-marker", "cal-ctx-ind")
    out = []
    for kind in ("violations", "incomplete"):
        for v in result[kind]:
            for n in v["nodes"]:
                if any(m in n["html"] or m in n["target"] for m in marks):
                    out.append({"set": kind, "rule": v["id"], "impact": v["impact"], "target": n["target"], "html": n["html"], "msg": n.get("msg", "")})
    return out


# ------------------------------------------------------------------------------------------------------------------ popover
def sec_open_close(E):
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    td = sel_cell(*ds.cells["long"])
    expand, marker = td + " .cal-annot__expand", td + " .cal-notes-marker"
    E.check(page.evaluate("() => window.CalendarAnnotationExpand && typeof window.CalendarAnnotationExpand.open === 'function'"), "window.CalendarAnnotationExpand is not exposed")
    click_open(page, expand)
    p = popover(page)
    E.evidence["popoverExpand"] = p
    E.check(p["parent"] == "BODY" and p["role"] == "dialog" and p["position"] == "fixed" and p["overscroll"] == "contain",
            f"popover container is {p['parent']}/{p['role']}/{p['position']}/overscroll {p['overscroll']} (want BODY / dialog / fixed / contain)")
    zz = page.evaluate(Z_JS)
    E.evidence["zOrder"] = zz
    below = [v for v in (zz["modalBackdrop"], zz["sheetBackdrop"], zz["sheetContent"], zz["tokens"]["modalBackdrop"], zz["tokens"]["modal"]) if v]
    above = [v for v in (zz["theadCells"], zz["rowLabels"], zz["tokens"]["stickyCorner"]) if v]
    E.check(zz["popover"] is not None and 1 < zz["popover"] < 1040 and all(zz["popover"] > v for v in above) and all(zz["popover"] < v for v in below),
            f"F8: the popover's z-index is {zz['popover']}; it must sit above the sticky header / corner / label column ({above}) and below the bottom sheet and the modals ({below}), "
            f"05 section 9: 'editor overlay and expand popover, bottom sheet, modal dialogs'")
    E.check(p["focused"], "focus is not on the popover after it opens")
    opener_label = page.evaluate("(s) => document.querySelector(s).getAttribute('aria-label')", expand)
    E.check(p["label"] == opener_label and (p["label"] or "").startswith("Show full text, "), f"the popover's accessible name is {p['label']!r} (the opener's: {opener_label!r}; the short label, then the row and the day)")
    E.check(p["closeLabel"] == "Close", f"close button name is {p['closeLabel']!r}")
    texts = [t["text"] for t in p["texts"]]
    E.check(K.LONG_TEXT in texts, f"the popover shows the FULL 1000-character text ({[len(t) for t in texts]})")
    E.check(K.NOTE_BIG in texts, "the popover shows the 2000-character note in full")
    E.check("Geo only text" in texts and "Col only text" in texts and "No colour text" in texts and "Geo note" in texts, f"the popover shows the other (tab) levels: {[t[:20] for t in texts]}")
    names = [m for m in p["metas"] if m]
    E.check("MolAdmin Oren" in names or any("Oren" in m for m in names), f"the note shows its author: {p['metas']}")
    E.check(any("Geo" == m for m in names) and E.fx.tabs["col"]["nameEn"] in names, f"the tab levels are labelled with the tab name: {p['metas']}")
    E.check(all(t["dir"] == "auto" for t in p["texts"]), f"every popover text must be dir=auto: {[t['dir'] for t in p['texts']]}")
    E.check(p["onTop"], "the popover is covered by another element at its centre")
    E.evidence["screenshotPopover"] = ui.shot(page, "ui02_popover_en")
    # F6: the SAME opener again, with a REAL mouse click: the second click closes the popover (no close-then-reopen)
    page.evaluate("""() => { window.__ui02pop = { removed: 0, added: 0 }; new MutationObserver(ms => { for (const m of ms) { m.removedNodes.forEach(n => { if (n.classList && n.classList.contains('cal-annot-popover')) window.__ui02pop.removed++; });
        m.addedNodes.forEach(n => { if (n.classList && n.classList.contains('cal-annot-popover')) window.__ui02pop.added++; }); } }).observe(document.body, { childList: true }); }""")
    count_open = lambda: page.evaluate("() => document.querySelectorAll('.cal-annot-popover').length")
    E.check(count_open() == 1, f"F6: {count_open()} popover(s) open before the second click (want 1)")
    page.locator(expand).first.click()
    try:
        page.wait_for_function(CLOSED_JS, timeout=1500)
    except Exception:  # noqa: BLE001 - the end state is what is recorded
        pass
    page.evaluate("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))")
    churn = page.evaluate("() => window.__ui02pop")
    after_click = count_open()
    E.evidence["secondClickOnOpener"] = {"popoversAfter": after_click, **churn}
    E.check(after_click == 0 and churn["added"] == 0 and churn["removed"] == 1,
            f"F6: a second click on the opener leaves {after_click} popover(s) open ({churn['removed']} removed and {churn['added']} added by that one click; want 0 open, 1 removed, 0 added)")
    E.check(active_is(page, expand), "F6: after the second click closed it the focus is not on the opener")
    if after_click:
        page.keyboard.press("Escape")
        page.wait_for_function(CLOSED_JS)
    # UI-04 (replaces "the marker opens the same popover"): the notes marker opens the NOTES PANEL - the pinned aside on this wide screen - and never
    # the text popover; a text popover that is open is closed by that click; Escape closes the panel and the focus goes back to the marker
    before = page.evaluate(PANEL_JS)
    E.check(not before["open"], f"the notes panel is open before the marker was clicked: {before}")
    pt = K.click_at(page, marker)
    E.check(pt["hit"] == "self", f"the marker is covered by {pt['hit']!r} at its centre")
    opened = ui.observe(page, PANEL_OPEN_JS, ms=5000)
    ui.observe(page, PANEL_HAS_JS, arg=K.NOTE_BIG[:200], ms=8000)                 # the panel opens at once and is filled by its own GET
    panel = page.evaluate(PANEL_JS)
    E.evidence["notesPanelFromMarker"] = {k: panel.get(k) for k in ("exists", "open", "cls", "labelledby", "title", "bodyClass", "focusInside", "parent")}
    E.evidence["notesPanelFromMarker"]["popoversOpen"] = count_open()
    E.check(opened and panel["open"] and panel["parent"] == "BODY" and "cal-notes-panel--aside" in panel["cls"] and panel["labelledby"] == "calCellNotesTitle" and panel["bodyClass"],
            f"UI-04: a click on the notes marker must open the pinned notes panel (aside#calCellNotesAside on <body>, labelled by its title, body.cal-notes-open): {E.evidence['notesPanelFromMarker']}")
    E.check(panel["open"] and K.NOTE_BIG in (panel.get("text") or ""), "UI-04: the notes panel opened from the marker does not show the cell's 2000-character note in full")
    E.check(count_open() == 0, f"UI-04: the marker click opened {count_open()} text popover(s) (the panel takes the click, the popover is the expand control's)")
    E.check(panel.get("focusInside"), "UI-04: the focus is not inside the notes panel after it opened")
    E.evidence["screenshotNotesPanel"] = ui.shot(page, "ui02_notes_panel_en")
    page.keyboard.press("Escape")
    closed = ui.observe(page, PANEL_CLOSED_JS, ms=3000)
    E.check(closed and not page.evaluate(PANEL_JS)["bodyClass"], "UI-04: Escape (focus inside the panel, nothing typed) does not close the notes panel")
    E.check(active_is(page, marker), "after Escape closed the notes panel the focus does not return to the marker that opened it")
    if not closed:
        open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    # a text popover that is OPEN when the marker is activated is closed by it.  The open popover lies over the marker (it is anchored at the cell's
    # start), so a pointer cannot reach the marker then - the keyboard can: focus the marker, Enter
    click_open(page, expand)
    page.focus(marker)
    still = count_open()
    page.keyboard.press("Enter")
    opened2 = ui.observe(page, PANEL_OPEN_JS, ms=5000)
    ui.observe(page, CLOSED_JS, ms=3000)
    E.evidence["markerWhilePopoverOpen"] = {"popoversBeforeEnter": still, "panelOpened": opened2, "popoversAfter": count_open()}
    E.check(still == 1, f"the text popover did not stay open while the marker took the focus ({still} open): 'the marker closes an open popover' is unexercised")
    E.check(opened2 and count_open() == 0, f"UI-04: Enter on the marker with a text popover open must open the notes panel and close the popover: {E.evidence['markerWhilePopoverOpen']}")
    page.keyboard.press("Escape")
    if not ui.observe(page, PANEL_CLOSED_JS, ms=3000) or count_open():
        open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    # outside mousedown, the close button, the refresh event, resize, scroll
    for how, act in (("outside mousedown", lambda: page.mouse.click(5, 450)), ("close button", lambda: page.locator(".cal-annot-popover__close").click()),
                     ("calendar:grid-refreshed", lambda: page.evaluate("() => document.dispatchEvent(new CustomEvent('calendar:grid-refreshed'))")),
                     ("viewport resize", lambda: page.set_viewport_size({"width": 1380, "height": 880}))):
        click_open(page, expand)
        act()
        try:
            page.wait_for_function(CLOSED_JS, timeout=3000)
            ok = True
        except Exception:  # noqa: BLE001 - recorded as a problem below
            ok = False
        E.check(ok, f"the popover stays open after: {how}")
        if not ok:
            page.keyboard.press("Escape")
    page.set_viewport_size(DESKTOP)
    # a real scroll of the page / grid while it is open
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    click_open(page, expand)
    moved = page.evaluate("""() => { const se = document.scrollingElement; const room = se.scrollHeight - se.clientHeight; if (room < 2) return {room, moved: 0};
        const before = se.scrollTop; se.scrollTop = before + (before + 60 <= room ? 60 : -60); return {room, moved: se.scrollTop - before}; }""")
    E.evidence["pageScrollWhileOpen"] = moved
    E.check(moved["moved"] != 0, f"the page cannot scroll in this viewport ({moved}): the scroll-closes-the-popover rule is untested")
    try:
        page.wait_for_function(CLOSED_JS, timeout=3000)
    except Exception:  # noqa: BLE001
        E.check(False, f"the popover stays open after the page scrolls by {moved['moved']}px (it is anchored to a cell that moved)")
        page.keyboard.press("Escape")
    # a cell with only an inherited (tab) level has nothing to open
    only = E.ds.cells["gone"]
    E.check(page.locator(sel_cell(*only) + " .cal-annot__expand, " + sel_cell(*only) + " .cal-notes-marker").count() == 0,
            "a cell with only an inherited level has an expand / marker control, but nothing of its own to show")
    # header band: the expand opens the header's text and note
    click_open(page, sel_header(ds.cells["hdr"][1]) + " .cal-annot__expand")
    ph = popover(page)
    E.check(K.HEADER_TEXT in ph["texts"][0]["text"] and "Header note" in [t["text"] for t in ph["texts"]], f"header popover content: {[t['text'][:30] for t in ph['texts']]}")
    E.check(ph["onTop"], "the header popover is covered by the sticky header / another element")
    # F8 in the browser's own hit test (review rr1: "numeric z only").  On this wide screen the popover is placed clear of the sticky header and the
    # label column (measured: no common point), so the contested point is looked for - and asserted - on the phone (sec_phone), where the popover
    # spans the viewport; here it is recorded, and asserted only if there is one
    over = page.evaluate(OVER_STICKY_JS)
    E.evidence["popoverOverStickyDesktop"] = over
    if over and over.get("overlap"):
        E.check(over["hitOwn"] == "popover" and over["hitWithZ1"] != "popover", f"F8: where the popover lies over {over['sticky']} the browser hits {over['hitOwn']!r} (with z-index 1: {over['hitWithZ1']!r})")
    page.keyboard.press("Escape")
    page.wait_for_function(CLOSED_JS)


def sec_scroll(E):
    """I-5 and N2: scrolling INSIDE the popover keeps it open and keeps the focus, and does not scroll the page behind it - tested from a page that CAN
    scroll in the direction of the wheel (room > 0 and not at that end), at the popover's own end: down at its bottom, up at its top."""
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    click_open(page, sel_cell(*ds.cells["long"]) + " .cal-annot__expand")
    p = popover(page)
    room = page.evaluate("() => { const se = document.scrollingElement; return { room: se.scrollHeight - se.clientHeight, top: se.scrollTop }; }")
    E.evidence["pageRoom"] = room
    can_down, can_up = room["top"] < room["room"] - 1, room["top"] > 1
    E.check(room["room"] >= 10 and (can_down or can_up), f"N2 premise: the page cannot scroll behind the popover (room {room['room']}px, scrollTop {room['top']}): the chaining check would prove nothing")
    E.check(p["scrollH"] > p["clientH"] + 10 and p["overflowY"] == "auto", f"the 3000-character content must scroll inside the popover: scrollH {p['scrollH']} clientH {p['clientH']} overflow {p['overflowY']}")
    E.check(p["rect"]["h"] <= 480.5 and p["rect"]["h"] <= 0.7 * p["vh"] + 0.5, f"popover height {p['rect']['h']:.0f}px exceeds min(70vh, 480px)")
    before = {"scrollY": p["scrollY"], "grid": p["gridScroll"]}
    c = p["rect"]
    page.mouse.move(c["l"] + c["w"] / 2, c["t"] + c["h"] / 2)
    if can_up:
        # at the popover's TOP: a wheel UP would chain to the page, which has room above
        page.mouse.wheel(0, -400)
        page.evaluate("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(r, 120))))")
        pu = popover(page)
        E.check(pu is not None and pu["scrollY"] == before["scrollY"] and pu["gridScroll"] == before["grid"],
                f"N2: a wheel UP at the popover's top scrolled the page behind it: scrollY {before['scrollY']} -> {pu and pu['scrollY']} (room above {room['top']}px), or the popover closed")
    for _ in range(4):
        page.mouse.wheel(0, 120)
        page.wait_for_timeout(60)
    page.wait_for_function("() => { const p = document.querySelector('.cal-annot-popover'); return !p || p.scrollTop > 0; }")
    p2 = popover(page)
    E.check(p2 is not None, "I-5: the popover closed when its own content scrolled")
    if p2:
        E.check(p2["scrollTop"] > 0, f"the popover did not scroll (scrollTop {p2['scrollTop']})")
        E.check(p2["scrollY"] == before["scrollY"] and p2["gridScroll"] == before["grid"], f"N2: the page / grid scrolled behind the popover: scrollY {before['scrollY']}->{p2['scrollY']}, grid {before['grid']}->{p2['gridScroll']}")
        E.check(p2["focused"] or page.evaluate("() => !!document.activeElement && !!document.activeElement.closest('.cal-annot-popover')"), "the focus left the popover while it scrolled")
        # scroll to the end with the keyboard: it still stays open
        page.keyboard.press("End")
        page.wait_for_timeout(150)
        E.check(page.evaluate(OPEN_JS), "I-5: pressing End inside the popover closed it")
        # chaining at the end: more wheel input moves nothing behind it (the page has room below when it was not scrolled to its end)
        page.mouse.wheel(0, 600)
        page.wait_for_timeout(150)
        p3 = popover(page)
        E.check(p3 is not None and p3["scrollY"] == before["scrollY"] and p3["gridScroll"] == before["grid"], f"N2: the page scrolled behind the popover after its end was reached: {p3 and (p3['scrollY'], p3['gridScroll'])}")
        E.evidence["popoverScrolled"] = {"scrollH": p["scrollH"], "clientH": p["clientH"], "scrollTopAfterWheel": p2["scrollTop"], "wheeledDownWithRoomBelow": can_down, "wheeledUpWithRoomAbove": can_up}
    page.keyboard.press("Escape")
    page.wait_for_function(CLOSED_JS)


def sec_placement(E):
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    vw, vh = page.evaluate("() => [window.innerWidth, window.innerHeight]")
    out = {}
    # the heavy cell, the last visible day column (right edge) and the header of the last day, a cell near the bottom of the viewport
    last_date = K.day_str(E.ds.d(6))
    targets = [("heavy cell", sel_cell(*ds.cells["long"]) + " .cal-annot__expand"), ("header", sel_header(ds.cells["hdr"][1]) + " .cal-annot__expand")]
    for name, sel in targets:
        click_open(page, sel)
        p = popover(page)
        out[name] = p["rect"]
        E.check(in_viewport(p["rect"], vw, vh, 0), f"{name}: the popover [{p['rect']['l']:.0f},{p['rect']['t']:.0f},{p['rect']['r']:.0f},{p['rect']['b']:.0f}] leaves the {vw}x{vh} viewport")
        E.check(p["onTop"], f"{name}: the popover is covered by another element (sticky header / sidebar)")
        a = page.evaluate("(s) => { const r = document.querySelector(s).getBoundingClientRect(); return {l: r.left, t: r.top, r: r.right, b: r.bottom}; }", sel)
        E.check(not K.rects_overlap(p["rect"], a) or p["rect"]["t"] >= a["b"] - 1 or p["rect"]["b"] <= a["t"] + 1, f"{name}: the popover covers its own opener {a} vs {p['rect']}")
        page.keyboard.press("Escape")
        page.wait_for_function(CLOSED_JS)
    # the page scrolled so the opener is near the bottom edge: the popover flips above
    page.evaluate("(s) => { const e = document.querySelector(s); e.scrollIntoView({block: 'end'}); }", targets[0][1])
    page.locator(targets[0][1]).first.click()
    page.wait_for_selector(".cal-annot-popover")
    wait_popover_filled(page)
    p = popover(page)
    E.check(in_viewport(p["rect"], vw, vh, 0), f"bottom edge: the popover [{p['rect']['t']:.0f},{p['rect']['b']:.0f}] leaves the viewport height {vh}")
    page.keyboard.press("Escape")
    page.wait_for_function(CLOSED_JS)
    E.evidence["placement"] = out


def sec_keyboard(E):
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    td = sel_cell(*ds.cells["long"])
    marker, expand, pencil = td + " .cal-notes-marker", td + " .cal-annot__expand", td + " .cal-annot__edit"
    # DOM order = tab order: marker, expand, pencil (the inherited line is not focusable)
    order = page.evaluate("""([m, e, p]) => { const a = document.querySelector(m), b = document.querySelector(e), c = document.querySelector(p);
        const f = (x, y) => !!(x.compareDocumentPosition(y) & Node.DOCUMENT_POSITION_FOLLOWING);
        return { markerBeforeExpand: f(a, b), expandBeforePencil: f(b, c), tabindexes: [a, b, c].map(n => n.tabIndex) }; }""", [marker, expand, pencil])
    E.check(order["markerBeforeExpand"] and order["expandBeforePencil"] and all(t >= 0 for t in order["tabindexes"]), f"tab order of the cell's controls is {order}")
    page.focus(marker)
    page.keyboard.press("Tab")
    E.check(active_is(page, expand), "Tab from the marker does not reach the expand button")
    page.keyboard.press("Tab")
    E.check(active_is(page, pencil), "Tab from the expand button does not reach the pencil")
    op = page.evaluate("(s) => parseFloat(getComputedStyle(document.querySelector(s)).opacity)", pencil)
    E.check(op == 1, f"a keyboard-focused pencil must be visible (opacity {op})")
    # Enter opens, Escape closes and the focus returns
    page.focus(expand)
    page.keyboard.press("Enter")
    page.wait_for_selector(".cal-annot-popover")
    wait_popover_filled(page)
    E.check(page.evaluate("() => document.activeElement === document.querySelector('.cal-annot-popover')"), "after Enter the focus is not on the popover")
    # Tab inside the popover reaches the close button, Enter on it closes and returns the focus
    page.keyboard.press("Tab")
    E.check(page.evaluate("() => !!document.activeElement && document.activeElement.classList.contains('cal-annot-popover__close')"), "Tab inside the popover does not reach the close button")
    page.keyboard.press("Enter")
    page.wait_for_function(CLOSED_JS)
    E.check(active_is(page, expand), "after closing with the keyboard the focus does not return to the opener")
    page.keyboard.press("Space")
    page.wait_for_selector(".cal-annot-popover")
    page.keyboard.press("Escape")
    page.wait_for_function(CLOSED_JS)
    E.check(active_is(page, expand), "Space opens, Escape closes: the focus does not return to the opener")
    # the visible focus ring
    ring = page.evaluate("(s) => { const e = document.querySelector(s); e.focus({focusVisible: true}); const cs = getComputedStyle(e); return {style: cs.outlineStyle, width: cs.outlineWidth}; }", expand)
    E.check(ring["style"] != "none" and ring["width"] not in ("0px", ""), f"the focused expand button shows no outline: {ring}")


def sec_rtl(E):
    ids, ds, w = E.ids, E.ds, E.w
    c, p = E.login(K.WRITER, culture="he-IL")
    open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    td = sel_cell(*ds.cells["long"])
    click_open(p, td + " .cal-annot__expand")
    pop = popover(p)
    E.evidence["popoverHe"] = pop
    opener_he = p.evaluate("(s) => document.querySelector(s).getAttribute('aria-label')", td + " .cal-annot__expand")
    E.check(pop["label"] == opener_he and (pop["label"] or "").startswith("הצגת הטקסט המלא, ") and pop["closeLabel"] == "סגור",
            f"Hebrew popover names: {pop['label']!r} (the opener's {opener_he!r}) / {pop['closeLabel']!r} (want 'הצגת הטקסט המלא, <row>, <day>' / 'סגור')")
    E.check(in_viewport(pop["rect"], pop["vw"], pop["vh"], 0), f"the Hebrew popover leaves the viewport: {pop['rect']}")
    E.check(any(t["text"] == K.LONG_TEXT and t["direction"] == "ltr" for t in pop["texts"]), "an English text keeps direction ltr inside the Hebrew page's popover (dir=auto)")
    # anchored at the inline-start edge of the opener in RTL: the popover's right edge is the opener's right edge (clamped to the viewport)
    a = p.evaluate("(s) => { const r = document.querySelector(s).getBoundingClientRect(); return {l: r.left, r: r.right}; }", td + " .cal-annot__expand")
    E.check(abs(pop["rect"]["r"] - a["r"]) <= 24 or pop["rect"]["l"] <= 12, f"RTL: the popover's right edge {pop['rect']['r']:.0f} is not at the opener's right edge {a['r']:.0f}")
    E.check(any("Geo" in m or "גאו" in m for m in pop["metas"]), f"the tab level is labelled with the Hebrew tab name: {pop['metas']}")
    E.evidence["screenshotPopoverHe"] = ui.shot(p, "ui02_popover_he")
    p.keyboard.press("Escape")
    p.wait_for_function(CLOSED_JS)
    # a Hebrew-first long text: its paragraph resolves to rtl (dir=auto) inside the popover
    click_open(p, sel_cell(*ds.cells["mixed"]) + " .cal-annot__expand")
    pm = popover(p)
    E.check(any(t["text"] == K.MIXED_TEXT and t["direction"] == "rtl" for t in pm["texts"]), f"a Hebrew-first text must resolve to rtl in the popover: {[(t['text'][:12], t['direction']) for t in pm['texts']]}")
    E.check(in_viewport(pm["rect"], pm["vw"], pm["vh"], 0), f"the popover of the mixed text leaves the viewport: {pm['rect']}")
    p.keyboard.press("Escape")
    p.wait_for_function(CLOSED_JS)
    E.close(c, "he")


def sec_phone(E):
    """A phone (412 px, real touch).  UI-02-FX2 AF-3 + R137: a tap on a control of the annotation layer is that control's own action and NEVER opens the
    cell's bottom sheet; the expand control opens exactly one text popover (F6 on touch: a second tap closes it, a tap outside closes it, a tap inside
    it opens no sheet); the notes marker opens the notes surface of a narrow screen, the page /Calendar/Notes (UI-04; the first rounds asserted "the
    marker opens the popover"); a tap on the cell itself still opens the sheet, which now carries the "Text and notes" entries (UI-05)."""
    ids, ds, w = E.ids, E.ds, E.w
    c, p = E.login(K.WRITER, viewport=PHONE, has_touch=True, is_mobile=True)
    try:
        grid_url = ids.shifts(w.d(0))
        open_grid(p, grid_url, rows=[ds.morning, ds.afternoon, ds.night])
        row, date = ds.cells["long"]
        td = sel_cell(row, date)
        expand, marker = td + " .cal-annot__expand", td + " .cal-notes-marker"
        ev = E.evidence.setdefault("phone", {})
        count_open = lambda: p.evaluate("() => document.querySelectorAll('.cal-annot-popover').length")
        # ---- calibration: a tap on the cell itself (its first chip-free pixel row is the preview text) opens the sheet - the detector sees a sheet
        box = {}
        opened = K.sheet_after(p, lambda: box.update(pt=K.click_at(p, td + " .cal-annot__text", touch=True)), ms=3000)
        entries = p.evaluate("""() => Array.from(document.querySelectorAll('.bottom-sheet--open .cal-access-sheet .cal-access-sheet__btn')).map(b => ({ action: b.getAttribute('data-cal-access'), text: b.textContent.trim(), h: b.getBoundingClientRect().height }))""")
        chips = p.evaluate("(s) => document.querySelectorAll(s + ' .excel-calendar__assignment').length", td)
        ev["cellTap"] = {"sheetOpened": opened, "hit": box["pt"]["hit"], "entries": entries, "chips": chips}
        E.check(opened, f"calibration: a tap on the preview text of a cell did not open the cell's bottom sheet ({ev['cellTap']}): the 'no sheet' checks below would be blind")
        acts = [e["action"] for e in entries]
        E.check(acts[:2] == ["freeText", "notes"] and acts.count("details") == chips and all(e["h"] >= 43.5 for e in entries) and any("1" in e["text"] for e in entries if e["action"] == "notes"),
                f"UI-05: the sheet of this cell (text, 1 note, {chips} chip(s)) must offer 'Edit free text', 'Notes (1)' and one 'Details: name' per chip, 44 px each: {entries}")
        open_grid(p, grid_url, rows=[ds.morning, ds.afternoon, ds.night])                    # a clean page again
        # ---- the expand control: one popover, never the sheet
        box = {}
        sheet = K.sheet_after(p, lambda: box.update(pt=K.click_at(p, expand, touch=True)), ms=600)
        E.check(box["pt"]["hit"] == "self", f"the expand control of the heavy cell is covered on the phone by {box['pt']['hit']!r}")
        got = ui.observe(p, OPEN_JS, ms=4000)
        if not E.check(got, "a tap on the expand control did not open the text popover on the phone"):
            return
        wait_popover_filled(p)
        try:                                       # let every transition finish before looking at what covers what
            p.wait_for_function("() => document.getAnimations().length === 0", timeout=3000)
        except Exception:  # noqa: BLE001
            pass
        pop = popover(p)
        ev["popover"] = pop
        ev["expandTap"] = {"hit": box["pt"]["hit"], "sheetAtAnyMoment": sheet, "popovers": count_open()}
        E.check(not sheet and not p.evaluate(K.SHEET_OPEN_JS), "AF-3: a tap on the expand control also opened the cell's bottom sheet (z 1050, over the popover's 1031)")
        E.check(count_open() == 1, f"AF-3 / F6: a tap on the expand control left {count_open()} popovers open (want exactly 1)")
        E.check(in_viewport(pop["rect"], pop["vw"], pop["vh"], 0), f"the popover leaves the {pop['vw']}x{pop['vh']} phone viewport: {pop['rect']}")
        E.check(pop["rect"]["w"] <= pop["vw"] - 8, f"the popover is {pop['rect']['w']:.0f}px wide on a {pop['vw']}px phone")
        E.check(pop["onTop"], "the popover is covered by the bottom bar / another element on the phone")
        E.check(any(t["text"] == K.LONG_TEXT for t in pop["texts"]) and any(t["text"] == K.NOTE_BIG for t in pop["texts"]), "the popover on the phone lacks the full text / the note")
        E.evidence["screenshotPopoverPhone"] = ui.shot(p, "ui02_popover_412")
        # F8 in the browser's own hit test (review rr1: "numeric z only"): at a point where the popover lies over a sticky part of the grid (a header
        # cell / the label column) the browser must hit the popover; with the popover's z-index forced to 1 the SAME point hits the sticky cell (the
        # negative control: the point really is contested), and with the z-index restored the popover again
        over = p.evaluate(OVER_STICKY_JS)
        ev["popoverOverSticky"] = over
        if E.check(bool(over and over.get("overlap")), f"F8: no point where the open popover lies over a sticky header cell / the sticky label column was found on the phone ({over}): the hit test is unexercised"):
            E.check(over["hitOwn"] == "popover" and over["hitRestored"] == "popover",
                    f"F8: at ({over['x']:.0f},{over['y']:.0f}), where the popover (z {over['popoverZ']}) lies over {over['sticky']} (z {over['stickyZ']}), the browser hits {over['hitOwn']!r} (want the popover)")
            E.check(over["hitWithZ1"] != "popover", f"F8 negative control: with the popover's z-index forced to 1 the same point still hits {over['hitWithZ1']!r}: the point is not contested, the check above proves nothing")
        # a tap INSIDE the popover is not a tap on the cell behind it
        inside_sheet = K.sheet_after(p, lambda: p.touchscreen.tap(pop["rect"]["l"] + pop["rect"]["w"] / 2, pop["rect"]["t"] + min(pop["rect"]["h"] / 2, 60)), ms=600)
        E.check(not inside_sheet and count_open() == 1, f"AF-3: a tap inside the open popover opened the sheet ({inside_sheet}) or closed the popover ({count_open()} open)")
        # F6 on touch: a second tap on the same opener closes it
        pt2 = K.point_of(p, expand)
        if E.check(pt2["hit"] == "self", f"F6 touch: the expand control is covered by {pt2['hit']!r} while its popover is open on the phone: a second tap cannot reach it"):
            sheet2 = K.sheet_after(p, lambda: p.touchscreen.tap(pt2["x"], pt2["y"]), ms=600)
            closed = ui.observe(p, CLOSED_JS, ms=3000)
            p.evaluate("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))")
            ev["secondTap"] = {"closed": closed, "popovers": count_open(), "sheetAtAnyMoment": sheet2}
            E.check(closed and count_open() == 0 and not sheet2, f"F6 touch: a second tap on the opener must close the popover and open nothing: {ev['secondTap']}")
        if count_open():
            p.keyboard.press("Escape")
            p.wait_for_function(CLOSED_JS)
        # a tap outside closes it (the top-left corner of the page: no cell there)
        K.click_at(p, expand, touch=True)
        if E.check(ui.observe(p, OPEN_JS, ms=4000), "the popover did not open again for the outside-tap check"):
            wait_popover_filled(p)
            outside_sheet = K.sheet_after(p, lambda: p.touchscreen.tap(8, 8), ms=600)
            E.check(ui.observe(p, CLOSED_JS, ms=3000), "a tap outside does not close the popover on the phone")
            ev["outsideTap"] = {"sheetAtAnyMoment": outside_sheet, "popovers": count_open()}
        # ---- the notes marker: the narrow screen's notes surface (the page), never the sheet, never the text popover
        open_grid(p, grid_url, rows=[ds.morning, ds.afternoon, ds.night])
        box = {}
        msheet = K.sheet_after(p, lambda: box.update(pt=K.click_at(p, marker, touch=True)), ms=600)
        E.check(box["pt"]["hit"] == "self", f"the marker of the heavy cell is covered on the phone by {box['pt']['hit']!r}")
        on_page = ui.observe(p, "() => location.pathname.toLowerCase() === '/calendar/notes' && !!document.getElementById('calNotesPage')", ms=10000)
        shown = on_page and ui.observe(p, "(t) => document.getElementById('calNotesPage').textContent.includes(t)", arg=K.NOTE_BIG[:200], ms=8000)
        ev["markerTap"] = {"hit": box["pt"]["hit"], "sheetAtAnyMoment": msheet, "path": p.evaluate("() => location.pathname + location.search"), "onNotesPage": on_page, "noteShown": bool(shown),
                           "popovers": count_open()}
        E.check(not msheet, "AF-3: a tap on the notes marker opened the cell's bottom sheet")
        E.check(on_page and shown and f"date={date}" in ev["markerTap"]["path"] and "kind=slot" in ev["markerTap"]["path"],
                f"UI-04: on a narrow screen a tap on the notes marker must open the Notes page of that cell with its note: {ev['markerTap']}")
        E.evidence["screenshotNotesPagePhone"] = ui.shot(p, "ui02_notes_page_412")
    finally:
        E.close(c, "phone")


# ------------------------------------------------------------------------------------------------------------------ dimming / print / axe
def sec_dimming(E):
    """I-3: with the switch on a past cell's annotation is NOT dimmed, its chips are as before, the + button is .04 resting / .35 hover.
    Fix round 2: the past day is YESTERDAY (``Dataset.past``; the old "Monday of the current week" is not a past day on a Sunday and is today on a
    Monday), so on a Sunday the past cells and today's cells are on two pages."""
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(ds.past_ws.isoformat()), rows=[ds.morning])
    page.mouse.move(1, 1)          # no hover left over from an earlier case
    ui.observe(page, "(s) => { const b = document.querySelector(s + ' .excel-calendar__add-btn'); return !b || parseFloat(getComputedStyle(b).opacity) < 0.1; }", arg=sel_cell(*ds.cells["slot_past"]), ms=3000)
    past = cell(page, *ds.cells["slot_past"])
    E.check(past["past"], f"the cell of {ds.cells['slot_past'][1]} is not a past cell: {past['cls'].strip()!r}")
    E.check(past["band"] and past["band"]["effOpacity"] == 1 and past["text"] is not None and past["opacity"] == 1, f"a past cell's annotation is dimmed: container opacity {past['band'] and past['band']['effOpacity']}, cell {past['opacity']}")
    chip_op = page.evaluate("""([row, date]) => { const td = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]'); const chip = td.querySelector('.excel-calendar__assignment');
        if (!chip) return null; let o = 1; for (let n = chip; n && n !== td.parentElement; n = n.parentElement) { o *= parseFloat(getComputedStyle(n).opacity); } return o; }""", list(ds.cells["slot_past"]))
    E.check(chip_op is not None and abs(chip_op - 0.5) < 0.02, f"a chip in a past cell is dimmed to .5 as before: effective opacity {chip_op}")
    E.check(past["plus"] and abs(past["plus"]["eff"] - 0.04) < 0.005, f"I-3: the + button of a past cell rests at {past['plus'] and past['plus']['eff']} (want .04: .08 x .5)")
    page.hover(sel_cell(*ds.cells["slot_past"]))
    ui.observe(page, "(s) => { const b = document.querySelector(s + ' .excel-calendar__add-btn'); return !!b && parseFloat(getComputedStyle(b).opacity) > 0.69; }", arg=sel_cell(*ds.cells["slot_past"]), ms=3000)
    hv = cell(page, *ds.cells["slot_past"])
    E.check(hv["plus"] and abs(hv["plus"]["eff"] - 0.35) < 0.02, f"I-3: the + button of a hovered past cell is at {hv['plus'] and hv['plus']['eff']} (want .35: .7 x .5)")
    page.mouse.move(1, 1)
    # headers: the band is not dimmed, the rest of a past header is as before (.45)
    hp = cell(page, *ds.cells["hdr_past"])
    E.check(hp["band"] and hp["band"]["effOpacity"] == 1, f"the annotation band of a past header is dimmed: {hp['band'] and hp['band']['effOpacity']}")
    dim = page.evaluate("""(d) => { const th = document.querySelector('th.excel-calendar__header-day[data-date="' + d + '"]'); return Array.from(th.children).filter(c => !c.classList.contains('cal-annot')).map(c => parseFloat(getComputedStyle(c).opacity)); }""", ds.cells["hdr_past"][1])
    E.check(dim and all(abs(o - 0.45) < 0.02 for o in dim), f"the rest of a past header is dimmed to .45 as before: {dim}")
    # today (its own page on a Sunday): not a past cell
    if ds.ws != ds.past_ws:
        open_grid(page, ids.shifts(ds.ws.isoformat()), rows=[ds.morning])
        page.mouse.move(1, 1)
    today = cell(page, *ds.cells["slot_today"])
    E.evidence["dimming"] = {"past": {k: past[k] for k in ("cls", "opacity", "plus")}, "today": {k: today[k] for k in ("cls", "opacity", "plus")}, "pastDay": ds.cells["slot_past"][1], "twoPages": ds.ws != ds.past_ws}
    E.check(not today["past"] and today["today"], f"today's cell is {today['cls'].strip()!r} (want today, not past)")
    # today's header band (UI-02-FX F1): the text carriers have a colour pair of their own.  Fix round 2 (review rr1 Important 1): the background is
    # the first opaque one behind the carrier, a ratio that cannot be computed fails, and the negative control repaints the carrier in its own
    # background's colour (the same measurement must then fail), then removes it
    th_now = page.evaluate(K.HEAD_JS, [ds.cells["hdr_today"][1]])
    kinds = [k for k in ("text", "expand", "inherited", "draft") if th_now.get(k) and th_now[k]["shown"]]
    rec = {"cls": th_now["cls"], "carriers": {}}
    for k in kinds:
        v = th_now[k]
        rec["carriers"][k] = {"color": v["color"], "bg": v["bg"], "bgOwn": v["bgOwn"], "ratio": K.contrast(v["color"], v["bg"])}
    E.check("--today" in th_now["cls"] and kinds, f"today's header {ds.cells['hdr_today'][1]} (class {th_now['cls'].strip()!r}) shows no text carrier to measure")
    for k, v in rec["carriers"].items():
        E.check(v["ratio"] is not None and v["ratio"] >= 4.5, f"today's header band {k} text is {v['color']} on {v['bg']}: {v['ratio']}:1 (want >= 4.5; header class {th_now['cls'].strip()!r})")
    if kinds:
        k = kinds[0]
        sel = {"text": ".cal-annot__text", "expand": ".cal-annot__expand", "inherited": ".cal-annot--inherited", "draft": ".cal-annot__draft"}[k]
        paint = "([d, s, c]) => { const e = document.querySelector('th.excel-calendar__header-day[data-date=\"' + d + '\"] > .cal-annot ' + s); if (c === null) e.style.removeProperty('color'); else e.style.setProperty('color', c, 'important'); }"
        page.evaluate(paint, [ds.cells["hdr_today"][1], sel, th_now[k]["bg"]])
        try:
            bad = page.evaluate(K.HEAD_JS, [ds.cells["hdr_today"][1]])[k]
        finally:
            page.evaluate(paint, [ds.cells["hdr_today"][1], sel, None])
        r_bad = K.contrast(bad["color"], bad["bg"])
        rec["negativeControl"] = {"carrier": k, "injectedColour": th_now[k]["bg"], "ratio": r_bad}
        E.check(r_bad is not None and r_bad < 4.5, f"negative control: today's {k} carrier painted in its own background's colour measures {r_bad}:1 - the contrast assertion cannot fail")
    E.evidence["todayBand"] = rec


def sec_print(E):
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    n_screen = page.evaluate("() => document.querySelectorAll('.cal-notes-marker, .cal-annot__expand, .cal-annot__edit, .cal-ctx-ind').length")
    page.emulate_media(media="print")
    shown = page.evaluate("""() => Array.from(document.querySelectorAll('.cal-notes-marker, .cal-annot__expand, .cal-annot__edit, .cal-ctx-ind')).filter(e => getComputedStyle(e).display !== 'none').length""")
    texts = page.evaluate("""() => Array.from(document.querySelectorAll('.cal-annot__text')).filter(e => getComputedStyle(e).display !== 'none' && e.getBoundingClientRect().width > 0).length""")
    page.emulate_media(media="screen")
    E.evidence["print"] = {"controls": n_screen, "shownInPrint": shown, "textsShownInPrint": texts}
    E.check(n_screen > 0 and shown == 0, f"print: {shown} of {n_screen} annotation controls stay visible (markers, expand buttons, pencils and chip indicators are hidden in print)")
    E.check(texts >= 5, f"print: only {texts} annotation previews are drawn (the text itself must print)")


def theme(page, mode):
    page.evaluate("(m) => { localStorage.setItem('theme', m); document.documentElement.setAttribute('data-theme', m); }", mode)


def run_axe_case(E, name, persona_kw, culture, mode):
    ids, ds, w = E.ids, E.ds, E.w
    c, p = E.login(K.WRITER, culture=culture, bypass_csp=True, **persona_kw)
    open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    theme(p, mode)
    p.wait_for_function("(m) => document.documentElement.getAttribute('data-theme') === m", arg=mode)
    res = K.axe(p, ".excel-calendar", rules=["target-size"])
    nodes = annot_nodes(res)
    E.evidence[f"axe_{name}"] = {"annotation": nodes, "totals": {k: len(res[k]) for k in ("violations", "incomplete")}, "all": [(v["id"], v["impact"], len(v["nodes"])) for v in res["violations"]]}
    contrast = [n for n in nodes if n["rule"] == "color-contrast" and n["set"] == "violations"]
    other = [n for n in nodes if n["set"] == "violations" and n["rule"] not in ("color-contrast", "target-size")]
    size = [n for n in nodes if n["rule"] == "target-size" and n["set"] == "violations"]
    E.check(not contrast, f"axe {name}: {len(contrast)} colour-contrast violation(s) on annotation nodes, first {contrast[:1]}")
    E.check(not other, f"axe {name}: {len(other)} other violation(s) on annotation nodes, first {other[:2]}")
    if persona_kw.get("has_touch"):
        # C29 (WCAG 2.5.8): the week-view CELL marker has a 24x24 hit area on a coarse pointer; the header marker, the month marker and the other 20 px
        # controls are outside that ruling (recorded below)
        body = annot_nodes(K.axe(p, ".excel-calendar tbody", rules=["target-size"]))
        marker_nodes = [n for n in body if n["set"] == "violations" and n["rule"] == "target-size" and ("cal-notes-marker" in n["target"] or "cal-notes-marker" in n["html"])]
        E.evidence[f"axe_{name}_cellMarkerTargetSize"] = marker_nodes
        E.check(not marker_nodes, f"axe {name}: C29 - the week-view cell marker fails target-size on a coarse pointer: {[(n['target'][:70], n['msg'][:100]) for n in marker_nodes[:2]]}")
    if size:
        by = {}
        for n in size:
            key = ("expand" if "cal-annot__expand" in n["target"] else "pencil" if "cal-annot__edit" in n["target"] else "marker" if "cal-notes-marker" in n["target"]
                   else "chip indicator" if "cal-ctx-ind" in n["target"] else "other")
            by[key] = by.get(key, 0) + 1
        E.finding(f"axe {name}: target-size (WCAG 2.5.8, minimum 24x24 CSS px unless spaced) fails on {len(size)} annotation node(s): {by}; example {size[0]['msg'][:140]!r}")
    # the open popover, same context
    click_open(p, sel_cell(*ds.cells["long"]) + " .cal-annot__expand", touch=bool(persona_kw.get("has_touch")), E=E)
    pres = K.axe(p, ".cal-annot-popover")
    E.evidence[f"axe_{name}_popover"] = [(v["id"], v["impact"], len(v["nodes"])) for v in pres["violations"]]
    E.check(not pres["violations"], f"axe {name}: the open popover has violations: {[(v['id'], v['impact']) for v in pres['violations']]}")
    p.keyboard.press("Escape")
    # the current week (past / today dimming): the annotation text must keep its contrast
    open_grid(p, ids.shifts(ds.ws.isoformat()), rows=[ds.morning])
    theme(p, mode)
    p.wait_for_function("(m) => document.documentElement.getAttribute('data-theme') === m", arg=mode)
    cur = K.axe(p, ".excel-calendar")
    cnodes = [n for n in annot_nodes(cur) if n["set"] == "violations"]
    E.evidence[f"axe_{name}_currentWeek"] = cnodes
    # UI-02-FX F1: the annotation text of every column (past, today, future) has its own colour pair: no annotation node fails, today's header included.
    # The pre-existing day name of today's header (white on the accent, 2.96:1) is NOT an annotation node: recorded as a finding of the base grid.
    day_names = [n for v in cur["violations"] if v["id"] == "color-contrast" for n in v["nodes"] if "excel-calendar__day-name" in n["target"]]
    if day_names:
        E.finding(f"axe {name}: the pre-existing day name of the grid's own header fails colour-contrast ({day_names[0]['msg'][:90]}); outside the annotation layer, unchanged by UI-02")
    E.check(not cnodes, f"axe {name}: {len(cnodes)} violation(s) on annotation nodes in the current week (past / today cells and headers), first {cnodes[:2]}")
    E.close(c, f"axe {name}")


def sec_axe_light(E):
    run_axe_case(E, "light-en-1440", {"viewport": DESKTOP}, None, "light")


def sec_axe_dark(E):
    run_axe_case(E, "dark-en-1440", {"viewport": DESKTOP}, None, "dark")


def sec_axe_he(E):
    run_axe_case(E, "light-he-1440", {"viewport": DESKTOP}, "he-IL", "light")


def sec_axe_phone(E):
    run_axe_case(E, "light-en-412", {"viewport": PHONE, "has_touch": True, "is_mobile": True}, None, "light")


def cell(page, row, date, header=False):
    return page.evaluate(K.CELL_JS, [row, date, header or row is None])


CASES = (("popover-open-close", sec_open_close), ("popover-scroll", sec_scroll), ("popover-placement", sec_placement), ("popover-keyboard", sec_keyboard),
         ("popover-rtl-he", sec_rtl), ("popover-phone-412", sec_phone), ("past-dimming", sec_dimming), ("print", sec_print),
         ("axe-light", sec_axe_light), ("axe-dark", sec_axe_dark), ("axe-he", sec_axe_he), ("axe-phone", sec_axe_phone))


def run(ctx):
    def body(E):
        for name, fn in CASES:
            E.run_section(name, fn)

    E = K.run_with_dataset(ctx, LABEL, body, test_file=__file__)
    E.evidence["cases"] = {k: v["result"] for k, v in E.cases.items()}
    E.evidence["findings"] = E.findings
    E.evidence["notes"] = E.notes
    E.evidence["problems"] = E.problems
    ctx.save("evidence", E.evidence)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    assert not E.problems, (f"{len(E.problems)} problem(s) on build {sha} (cases: " + ", ".join(f"{c}={v['result']}" for c, v in E.cases.items()) + "):\n  - "
                            + "\n  - ".join(E.problems[:80]))
    return {"build": sha, "cases": {c: v["result"] for c, v in E.cases.items()}, "findings": E.findings, "notes": E.notes}
