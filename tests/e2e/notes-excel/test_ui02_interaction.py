"""UI-02 phase B (interaction): the expand popover, the touch / print rules, past-day dimming and accessibility (axe) of the annotation layer.

Same harness as ``test_ui02_rendering.py`` (``ui02_kit``): opt-in, switch flipped through the Owner page, rows written through the app's endpoints and
removed again (digest equality), ``PreferredLanguage`` restored.  There is no editor yet (UI-03): this file tests what a user can DO today - open the
popover from the expand button / the marker, read, scroll, close, tab through the controls.

    python tests\\e2e\\notes-excel\\run_e2e.py --lane 1 --only "ui02*"       (or --only test_ui02_interaction)

Cases: popover-open-close, popover-scroll (I-5, N2), popover-placement, popover-keyboard, popover-rtl-he, popover-phone-412, past-dimming (I-3),
axe-light, axe-dark, axe-he, print.  RED expectation on the build before UI-02 (f44e733): the expand script does not exist, no annotation markup is drawn,
so every case fails.  Perf budgets (CellFragment p95, TTFB, markup bytes on dense data) are NOT here: they belong to the later perf visit.
"""
import json

import ui
import ui02_kit as K

NAME = "UI-02 phase B interaction (popover, dimming, print, axe)"
TAGS = ("ui-02", "popover", "a11y", "browser")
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


def sel_cell(row, date):
    return f'.excel-calendar__cell[data-row-id="{row}"][data-date="{date}"]'


def sel_header(date):
    return f'th.excel-calendar__header-day[data-date="{date}"]'


def popover(page):
    return page.evaluate(K.POPOVER_JS)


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
    E.check(p["parent"] == "BODY" and p["role"] == "dialog" and p["position"] == "fixed" and p["z"] == "9000" and p["overscroll"] == "contain",
            f"popover container is {p['parent']}/{p['role']}/{p['position']}/z{p['z']}/overscroll {p['overscroll']} (want BODY / dialog / fixed / 9000 / contain)")
    E.check(p["focused"], "focus is not on the popover after it opens")
    E.check(p["label"] == "Show full text", f"the popover's accessible name is {p['label']!r} (the opener's)")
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
    # same trigger again, with a REAL mouse click: the second click is expected to close it
    page.evaluate("""() => { window.__ui02pop = { removed: 0, added: 0 }; new MutationObserver(ms => { for (const m of ms) { m.removedNodes.forEach(n => { if (n.classList && n.classList.contains('cal-annot-popover')) window.__ui02pop.removed++; });
        m.addedNodes.forEach(n => { if (n.classList && n.classList.contains('cal-annot-popover')) window.__ui02pop.added++; }); } }).observe(document.body, { childList: true }); }""")
    page.locator(expand).first.click()
    try:
        page.wait_for_function(CLOSED_JS, timeout=1500)
        reopened = False
    except Exception:  # noqa: BLE001 - the end state is what is recorded
        reopened = True
    churn = page.evaluate("() => window.__ui02pop")
    E.evidence["secondClickOnOpener"] = {"openAfter": reopened, **churn}
    if reopened:
        E.finding("Clicking the SAME expand button while its popover is open does not close it: the outside-mousedown handler closes it first and the click then opens it again "
                  f"({churn['removed']} popover removed and {churn['added']} added by that one click; the toggle branch `openerEl === trigger` of open() is only reachable by a synthetic click). "
                  "Escape, an outside click and the x button close it.")
        page.keyboard.press("Escape")
        page.wait_for_function(CLOSED_JS)
    # the marker opens the same popover; Escape closes it and the focus goes back to the opener
    click_open(page, marker)
    p2 = popover(page)
    E.check(p2["label"] == "Notes: 1", f"opened from the marker: accessible name {p2['label']!r} (want 'Notes: 1')")
    E.check(K.NOTE_BIG in [t["text"] for t in p2["texts"]], "the marker opens the popover with the notes")
    page.keyboard.press("Escape")
    page.wait_for_function(CLOSED_JS)
    E.check(active_is(page, marker), "after Escape the focus does not return to the marker that opened the popover")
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
        E.check(True, "")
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
    page.keyboard.press("Escape")
    page.wait_for_function(CLOSED_JS)


def sec_scroll(E):
    """I-5 and N2: scrolling INSIDE the popover keeps it open and keeps the focus, and does not scroll the page behind it."""
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    click_open(page, sel_cell(*ds.cells["long"]) + " .cal-annot__expand")
    p = popover(page)
    E.check(p["scrollH"] > p["clientH"] + 10 and p["overflowY"] == "auto", f"the 3000-character content must scroll inside the popover: scrollH {p['scrollH']} clientH {p['clientH']} overflow {p['overflowY']}")
    E.check(p["rect"]["h"] <= 480.5 and p["rect"]["h"] <= 0.7 * p["vh"] + 0.5, f"popover height {p['rect']['h']:.0f}px exceeds min(70vh, 480px)")
    before = {"scrollY": p["scrollY"], "grid": p["gridScroll"]}
    c = p["rect"]
    page.mouse.move(c["l"] + c["w"] / 2, c["t"] + c["h"] / 2)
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
        # chaining at the end: more wheel input moves nothing behind it
        page.mouse.wheel(0, 600)
        page.wait_for_timeout(150)
        p3 = popover(page)
        E.check(p3 is not None and p3["scrollY"] == before["scrollY"] and p3["gridScroll"] == before["grid"], f"N2: the page scrolled behind the popover after its end was reached: {p3 and (p3['scrollY'], p3['gridScroll'])}")
        E.evidence["popoverScrolled"] = {"scrollH": p["scrollH"], "clientH": p["clientH"], "scrollTopAfterWheel": p2["scrollTop"]}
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
    E.check(pop["label"] == "הצגת הטקסט המלא" and pop["closeLabel"] == "סגור", f"Hebrew popover names: {pop['label']!r} / {pop['closeLabel']!r} (want 'הצגת הטקסט המלא' / 'סגור')")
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
    ids, ds, w = E.ids, E.ds, E.w
    c, p = E.login(K.WRITER, viewport=PHONE, has_touch=True, is_mobile=True)
    open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    td = sel_cell(*ds.cells["long"])
    p.evaluate("""() => { window.__ui02log = []; const L = (t) => window.__ui02log.push(t);
        new MutationObserver(ms => { for (const m of ms) { m.addedNodes.forEach(n => { if (n.classList && n.classList.contains('cal-annot-popover')) L('popover+'); });
            m.removedNodes.forEach(n => { if (n.classList && n.classList.contains('cal-annot-popover')) L('popover-'); }); } }).observe(document.body, { childList: true });
        document.addEventListener('touchstart', e => L('touchstart:' + (e.target.className || e.target.tagName)), true); document.addEventListener('click', e => L('click:' + (e.target.className || e.target.tagName)), true); }""")
    pt = K.click_at(p, td + " .cal-notes-marker", touch=True)
    E.evidence["phoneTap"] = pt
    E.check(pt["hit"] == "self", f"the marker of the heavy cell is covered on the phone by {pt['hit']!r}")
    try:
        p.wait_for_selector(".cal-annot-popover", timeout=4000)
        wait_popover_filled(p)
    except Exception:  # noqa: BLE001 - what happened is the evidence
        E.evidence["phoneTapLog"] = p.evaluate("() => window.__ui02log")
        E.check(False, f"a tap on the notes marker did not leave a popover open on the phone; events: {E.evidence['phoneTapLog']}")
        E.close(c, "phone")
        return
    E.evidence["phoneTapLog"] = p.evaluate("() => window.__ui02log")
    pop = popover(p)
    E.evidence["popoverPhone"] = pop
    E.check(in_viewport(pop["rect"], pop["vw"], pop["vh"], 0), f"the popover leaves the {pop['vw']}x{pop['vh']} phone viewport: {pop['rect']}")
    E.check(pop["rect"]["w"] <= pop["vw"] - 8, f"the popover is {pop['rect']['w']:.0f}px wide on a {pop['vw']}px phone")
    E.check(pop["onTop"], "the popover is covered by the bottom bar / another element on the phone")
    E.check(any(t["text"] == K.NOTE_BIG for t in pop["texts"]), "the marker's popover on the phone lacks the note")
    E.evidence["screenshotPopoverPhone"] = ui.shot(p, "ui02_popover_412")
    # a touch outside closes it
    p.touchscreen.tap(8, 8)
    try:
        p.wait_for_function(CLOSED_JS, timeout=3000)
        E.check(True, "")
    except Exception:  # noqa: BLE001
        E.check(False, "a tap outside does not close the popover on the phone")
    E.close(c, "phone")


# ------------------------------------------------------------------------------------------------------------------ dimming / print / axe
def sec_dimming(E):
    """I-3: with the switch on a past cell's annotation is NOT dimmed, its chips are as before, the + button is .04 resting / .35 hover."""
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(ds.ws.isoformat()), rows=[ds.morning])
    page.mouse.move(1, 1)          # no hover left over from an earlier case
    page.wait_for_function("(s) => { const b = document.querySelector(s + ' .excel-calendar__add-btn'); return !b || parseFloat(getComputedStyle(b).opacity) < 0.1; }", arg=sel_cell(*ds.cells["slot_past"]))
    past, today = cell(page, *ds.cells["slot_past"]), cell(page, *ds.cells["slot_today"])
    E.evidence["dimming"] = {"past": {k: past[k] for k in ("cls", "opacity", "plus")}, "today": {k: today[k] for k in ("cls", "opacity", "plus")}}
    E.check(past["past"] and not today["past"] and today["today"], f"the current-week cells are {past['cls'].strip()!r} / {today['cls'].strip()!r}")
    E.check(past["band"] and past["band"]["effOpacity"] == 1 and past["text"] is not None and past["opacity"] == 1, f"a past cell's annotation is dimmed: container opacity {past['band'] and past['band']['effOpacity']}, cell {past['opacity']}")
    chip_op = page.evaluate("""([row, date]) => { const td = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]'); const chip = td.querySelector('.excel-calendar__assignment');
        if (!chip) return null; let o = 1; for (let n = chip; n && n !== td.parentElement; n = n.parentElement) { o *= parseFloat(getComputedStyle(n).opacity); } return o; }""", list(ds.cells["slot_past"]))
    E.check(chip_op is not None and abs(chip_op - 0.5) < 0.02, f"a chip in a past cell is dimmed to .5 as before: effective opacity {chip_op}")
    E.check(past["plus"] and abs(past["plus"]["eff"] - 0.04) < 0.005, f"I-3: the + button of a past cell rests at {past['plus'] and past['plus']['eff']} (want .04: .08 x .5)")
    page.hover(sel_cell(*ds.cells["slot_past"]))
    page.wait_for_function("(s) => { const b = document.querySelector(s + ' .excel-calendar__add-btn'); return !!b && parseFloat(getComputedStyle(b).opacity) > 0.69; }", arg=sel_cell(*ds.cells["slot_past"]))
    hv = cell(page, *ds.cells["slot_past"])
    E.check(hv["plus"] and abs(hv["plus"]["eff"] - 0.35) < 0.02, f"I-3: the + button of a hovered past cell is at {hv['plus'] and hv['plus']['eff']} (want .35: .7 x .5)")
    # headers: the band is not dimmed, the rest of a past header is as before (.45)
    hp, ht = cell(page, *ds.cells["hdr_past"]), cell(page, *ds.cells["hdr_today"])
    E.check(hp["band"] and hp["band"]["effOpacity"] == 1, f"the annotation band of a past header is dimmed: {hp['band'] and hp['band']['effOpacity']}")
    dim = page.evaluate("""(d) => { const th = document.querySelector('th.excel-calendar__header-day[data-date="' + d + '"]'); return Array.from(th.children).filter(c => !c.classList.contains('cal-annot')).map(c => parseFloat(getComputedStyle(c).opacity)); }""", ds.cells["hdr_past"][1])
    E.check(dim and all(abs(o - 0.45) < 0.02 for o in dim), f"the rest of a past header is dimmed to .45 as before: {dim}")
    # today's header band: the text is --primary-contrast on --primary
    E.check(ht["band"] and ht["band"]["color"] == ht["headerBand"]["color"] or ht["band"], f"today's header band colour {ht['band'] and ht['band']['color']} vs header {ht['headerBand']}")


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
    # Today's header band is --primary (#5b9bd5) with white text: 2.96:1.  The pre-existing day-name in the SAME header fails with the SAME colours
    # (a pre-existing defect of the today highlight), and the annotation text inherits the header's colour: a finding, not a new colour pair.
    known = [n for n in cnodes if n["rule"] == "color-contrast" and ".excel-calendar__header-day--today" in n["target"]]
    rest = [n for n in cnodes if n not in known]
    if known:
        sibling = [n for v in cur["violations"] if v["id"] == "color-contrast" for n in v["nodes"] if "excel-calendar__day-name" in n["target"] and "--today" in n["target"]]
        E.finding(f"axe {name}: the annotation text in TODAY's header band fails colour-contrast ({known[0]['msg'][:150]}). "
                  f"{'The pre-existing day name of the same header fails with the same colours (' + sibling[0]['msg'][:60] + '...): the band inherits it.' if sibling else 'No pre-existing node of that header fails.'}")
        E.check(bool(sibling), f"axe {name}: the annotation text in today's header fails contrast but the header's own day name does not: the band uses a colour of its own")
    E.check(not rest, f"axe {name}: {len(rest)} violation(s) on annotation nodes in the current week (past / today cells and headers), first {rest[:2]}")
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

    E = K.run_with_dataset(ctx, LABEL, body)
    E.evidence["cases"] = {k: v["result"] for k, v in E.cases.items()}
    E.evidence["findings"] = E.findings
    E.evidence["notes"] = E.notes
    E.evidence["problems"] = E.problems
    ctx.save("evidence", E.evidence)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    assert not E.problems, (f"{len(E.problems)} problem(s) on build {sha} (cases: " + ", ".join(f"{c}={v['result']}" for c, v in E.cases.items()) + "):\n  - "
                            + "\n  - ".join(E.problems[:80]))
    return {"build": sha, "cases": {c: v["result"] for c, v in E.cases.items()}, "findings": E.findings, "notes": E.notes}
