"""UI-02 phase B, fix round 1: the browser proof of the UI-02-FX app fixes (task UI-02-FX, merged at 0da4d64) and the review's other demands.

Every finding the first phase B run recorded is a HARD assertion here, with the measured numbers in the evidence JSON: a rect intersection is a
number in pixels, a contrast is a ratio, a height is the thead's height with the switch on against off, a name is what Chromium's accessibility
tree computes (CDP), a focus ring is looked at in pixels.  Opt-in (``DEFAULT = False``); the same skeleton as ``test_ui02_rendering.py``: the switch
flipped through the Owner page, annotations written through the app's own endpoints (plus 99 / 100 / 250 / 1234 notes cloned in the DB, ``QA-``
labelled, removed by id), the DB digest of the touched tables compared before / after, ``PreferredLanguage`` put back.

    python tests\\e2e\\notes-excel\\run_e2e.py --lane 2 --only test_ui02_fixround  [--arg sections=a,b]    # --arg: dev runs only; the evidence runs are whole

Sections (each is recorded and the run goes on):
  header-empty-band (F7, N1: geometry in EN / HE, fine and touch, column widths, hover / focus, the focus ring in pixels), header-height (F7: thead
  height with the switch on against off, the published ``--excel-calendar-header-height``, the +22 px of a touch month), cell-controls (F2, R128,
  R131, C29, F5: pairwise intersections, last-line ``Range`` rects, EN / HE, fine / coarse, week / month, the mixed-direction probe), crowded-cell
  (NT-16), names (F9 / R127), count-cap (``99+``), contrast (F1, light and dark, axe), pencil-inert (Plan A section 8 case 5), today-header.
Rulings that override a check: R131 (a fine pointer's pencil may overlap the last line; a coarse pointer's may not), R131b (columns the user resizes
below about 80 / 92 px: recorded, not failed), the month header on touch is +22 px in flow (asserted as that number), C29 (24 px box only for the
week-view cell marker on a coarse pointer).
RED expectation on the build before the fixes (e5ff956): F1 / F2 / F5 / F7 / F8 / F9 / C29 / 99+ assertions fail (the build has none of them).
"""
import datetime
import re

import ui
import ui02_kit as K

NAME = "UI-02 phase B fix round 1 (header band, cell controls, names, 99+, contrast, focus ring)"
TAGS = ("ui-02", "fix-round", "ui02-a11y", "browser")      # not "a11y": that tag would pull this switch-flipping test into the a11y suite
DEFAULT = False

DESKTOP = {"width": 1440, "height": 900}
PHONE = {"width": 412, "height": 915}
TABLET = {"width": 768, "height": 1024}
TOUCH = {"has_touch": True, "is_mobile": True}
LABEL = "ui02f"
TOL = 0.5                      # px: sub-pixel layout noise

# the short labels the server writes (the composed name starts with them)
EN = {"marker": "Notes: {n}", "expand": "Show full text", "pencil": "Edit free text", "ctx": "Has notes or text for this day or shift"}
HE = {"marker": "הערות: {n}", "expand": "הצגת הטקסט המלא", "pencil": "עריכת טקסט חופשי"}

ROWTEXT_JS = r"""(rowId) => { const tr = document.querySelector('tr[data-row-id="' + rowId + '"]'); const l = tr && tr.querySelector('.excel-calendar__row-label-name'); if (!l) return null;
  let own = ''; l.childNodes.forEach(n => { if (n.nodeType === 3) own += n.nodeValue; }); return own.replace(/\s+/g, ' ').trim(); }"""
WIDTH_JS = r"""(w) => { const g = document.querySelector('.excel-calendar'); const cols = Array.from(g.querySelectorAll('col[data-col-key]')).filter(c => c.getAttribute('data-col-key') !== 'label');
  cols.forEach(c => { c.style.width = w + 'px'; }); return cols.length; }"""
REFRESH_JS = r"""async () => { const r = await fetch(window.location.href, { headers: { 'X-Requested-With': 'XMLHttpRequest' }, credentials: 'same-origin', cache: 'no-store' });
  const doc = new DOMParser().parseFromString(await r.text(), 'text/html'); const fresh = doc.querySelector('.excel-calendar');
  document.querySelector('.excel-calendar').replaceWith(fresh); document.dispatchEvent(new CustomEvent('calendar:grid-refreshed', { detail: { grid: fresh } })); return r.status; }"""
# previews whose text overflows the two-line clamp while their expand control is still hidden: after a measuring pass there must be none
_CLAMPED_BODY = r"""Array.from(document.querySelectorAll('.cal-annot:not(.cal-annot--header):not(.cal-annot--compact) .cal-annot__text')).map(t => {
  const b = t.parentElement && t.parentElement.querySelector('.cal-annot__expand'); const td = t.closest('td');
  return { cell: td ? (td.getAttribute('data-row-id') || '') + '/' + (td.getAttribute('data-date') || '') : '?', sh: t.scrollHeight, ch: t.clientHeight, w: Math.round(t.getBoundingClientRect().width * 10) / 10,
           hidden: !!(b && b.hidden), over: t.scrollHeight > t.clientHeight + 1 }; }).filter(x => x.over && x.hidden)"""
CLAMPED_JS = "() => " + _CLAMPED_BODY
CLAMPED_NONE_JS = "() => (" + _CLAMPED_BODY + ").length === 0"
SETTLE_JS = "() => new Promise(res => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(res, 0))))"
NAMED_JS = r"""() => { const c = Array.from(document.querySelectorAll('.excel-calendar .cal-annot button[aria-label], .excel-calendar .cal-ctx-ind')).filter(b => !b.classList.contains('cal-annot__edit--floating'));
  return c.every(b => b.hasAttribute('data-annot-name')); }"""


# ------------------------------------------------------------------------------------------------------------------ helpers
UNNAMED = []          # the pages whose controls never got a composed name: reported once per section (a build without F9 must not stop every section at its first page)


def open_grid(page, url, rows=()):
    ui.goto(page, url)
    page.wait_for_selector(".excel-calendar")
    for r in rows:
        ui.reveal_row(page, r)
    try:
        page.wait_for_function(NAMED_JS, timeout=4000)          # calendar-annotation-expand.js composes the names from rAF after the load
    except Exception:  # noqa: BLE001 - recorded, the section goes on
        UNNAMED.append(url)


def hd(page, date):
    return page.evaluate(K.HEAD_JS, [date])


def ctl(page, row, date):
    return page.evaluate(K.CTRL_JS, [row, date])


def park(page):
    page.mouse.move(1, 1)


def opacity_is(page, selector, lo, hi):
    page.wait_for_function("([s, lo, hi]) => { const e = document.querySelector(s); if (!e) return false; const o = parseFloat(getComputedStyle(e).opacity); return o >= lo && o <= hi; }",
                           arg=[selector, lo, hi])


def th_sel(date):
    return f'th.excel-calendar__header-day[data-date="{date}"]'


def td_sel(row, date):
    return f'.excel-calendar__cell[data-row-id="{row}"][data-date="{date}"]'


def inside(inner, outer, tol=TOL):
    return inner["l"] >= outer["l"] - tol and inner["r"] <= outer["r"] + tol and inner["t"] >= outer["t"] - tol and inner["b"] <= outer["b"] + tol


def fmt(r):
    return None if not r else f"[{r['l']:.1f},{r['t']:.1f},{r['r']:.1f},{r['b']:.1f}]"


def sections_wanted(E):
    raw = E.ctx.args.get("sections")
    return None if not raw else {s.strip() for s in raw.split(",") if s.strip()}


# ------------------------------------------------------------------------------------------------------------------ F7 / N1: the header band
def check_empty_header(E, page, date, label, rtl=False, touch=False, chip=False, compact=False, fine_hover=True):
    """The empty writable header band of ONE date header (a band with only the pencil): out of flow, in the date line, clear of the date text, the
    resizer and the legacy chip row, hidden at rest on a fine pointer / shown on touch, in the tab order, with a focus ring that can be seen.
    -> the measured record (also stored in the evidence by the caller)."""
    park(page)
    page.evaluate(SETTLE_JS)
    h = hd(page, date)
    if not E.check(h["exists"] and h["band"] and h["pencil"], f"{label}: the header {date} has no band / pencil: {h.get('band')}"):
        return h
    b, p, th = h["band"], h["pencil"], h["th"]
    E.check(b["empty"], f"{label}: the band of {date} is not an empty one (only the pencil): {h['ctrlTags']}")
    E.check(p["tag"] == "BUTTON" and not p["hiddenAttr"] and p["tabIndex"] >= 0 and p["display"] != "none" and p["visibility"] == "visible",
            f"{label}: the header pencil must be a real, focusable button (tag {p['tag']}, hidden {p['hiddenAttr']}, tabIndex {p['tabIndex']}, display {p['display']})")
    name = p["label"] or ""
    E.check(name.startswith("Edit free text") or name.startswith("עריכת טקסט חופשי"), f"{label}: the pencil's accessible name is {name!r}")
    # F7: out of flow, in every layout except the touch month column
    if compact and touch:
        E.check(b["position"] == "static", f"{label}: the touch month header band is in flow (position {b['position']!r}; the contract's +22 px)")
    else:
        E.check(b["position"] == "absolute", f"{label}: the empty band must be out of flow (position {b['position']!r})")
    E.check(b["overflow"] == "visible" or (compact and touch and b["overflow"] == "visible"),
            f"{label}: N1 - the empty band must not clip its pencil's focus ring (overflow {b['overflow']!r}, want 'visible')")
    # the pencil box
    if touch and not compact:
        E.check(abs(p["rect"]["w"] - 24) <= TOL and abs(p["rect"]["h"] - 24) <= TOL, f"{label}: touch week header pencil box is {p['rect']['w']:.1f}x{p['rect']['h']:.1f} (want 24x24)")
        E.check(p["borderTop"] == "2px" and p["bgClip"] == "padding-box", f"{label}: the 24px box holds a 20px pill (border {p['borderTop']}, background-clip {p['bgClip']})")
        pill = {"l": p["rect"]["l"] + 2, "t": p["rect"]["t"] + 2, "r": p["rect"]["r"] - 2, "b": p["rect"]["b"] - 2}
    elif touch:
        E.check(abs(p["rect"]["w"] - 20) <= TOL and abs(p["rect"]["h"] - 20) <= TOL, f"{label}: touch month header pencil is {p['rect']['w']:.1f}x{p['rect']['h']:.1f} (want 20x20)")
        pill = p["rect"]
    else:
        E.check(abs(p["rect"]["w"] - 16) <= TOL and abs(p["rect"]["h"] - 16) <= TOL, f"{label}: fine pointer header pencil is {p['rect']['w']:.1f}x{p['rect']['h']:.1f} (want 16x16)")
        pill = p["rect"]
    E.check(inside(p["rect"], th), f"{label}: the pencil {fmt(p['rect'])} leaves its header cell {fmt(th)}")
    cx = (th["l"] + th["r"]) / 2
    pc = (p["rect"]["l"] + p["rect"]["r"]) / 2
    y0 = h["dayDate"]["b"]                                      # the bottom of the date line = the band's static position
    geo = {"y0": round(y0 - th["t"], 2), "boxTop": round(p["rect"]["t"] - th["t"], 2), "boxBottom": round(p["rect"]["b"] - th["t"], 2)}
    if compact and touch:
        # in flow, below the date, a flex row that starts at the inline-start padding: 2px margin + the 20px pencil
        gap = p["rect"]["t"] - y0
        geo["gapBelowDate"] = round(gap, 2)
        E.check(abs(gap - 2) <= 1, f"{label}: the in-flow touch month pencil starts {gap:.1f}px below the date line (the margin is 2)")
    else:
        E.check((pc < cx) if rtl else (pc > cx), f"{label}: the pencil must sit on the inline-END edge ({'left' if rtl else 'right'} half): centre {pc:.1f} vs cell centre {cx:.1f}")
        edge = (p["rect"]["l"] - th["l"]) if rtl else (th["r"] - p["rect"]["r"])
        geo["edgeInset"] = round(edge, 2)
        if not compact:
            want = 4 if touch else 6            # the box (touch: 24px incl. the 2px border, so the pill is at 6) / the 16px pencil at 6
            E.check(abs(edge - want) <= 1, f"{label}: the pencil is {edge:.1f}px from the inline-end edge (want {want}: clear of the 4px resizer)")
    if not compact:
        # week / day, the date line: the box [y0 - 17, y0 - 1] (fine, 16px) or [y0 - 20, y0 + 4] with the pill at [y0 - 18, y0 + 2] (touch, 24px box)
        want_t, want_b = (y0 - 20, y0 + 4) if touch else (y0 - 17, y0 - 1)
        E.check(abs(p["rect"]["t"] - want_t) <= 1 and abs(p["rect"]["b"] - want_b) <= 1,
                f"{label}: the pencil's box is {p['rect']['t'] - th['t']:.1f}..{p['rect']['b'] - th['t']:.1f} in the cell, the contract has {want_t - th['t']:.1f}..{want_b - th['t']:.1f} (y0 {y0 - th['t']:.1f} = the bottom of the date line)")
        E.check(pill["t"] >= h["dayName"]["b"] - TOL, f"{label}: the pencil's top {pill['t']:.1f} is above the day-name line's bottom {h['dayName']['b']:.1f}")
        E.check(K.overlap_px(pill, h["dayDateText"]) <= TOL, f"{label}: the pencil {fmt(pill)} intrudes {K.overlap_px(pill, h['dayDateText']):.1f}px into the date text {fmt(h['dayDateText'])}")
        E.check(K.overlap_px(pill, h["dayNameText"]) <= TOL, f"{label}: the pencil {fmt(pill)} intrudes {K.overlap_px(pill, h['dayNameText']):.1f}px into the day name {fmt(h['dayNameText'])}")
        if touch:
            E.check(K.overlap_px(p["rect"], h["dayDateText"]) <= TOL,
                    f"{label}: the 24px touch box {fmt(p['rect'])} intrudes {K.overlap_px(p['rect'], h['dayDateText']):.1f}px into the date text (column {th['w']:.0f}px; the box fits from 92px up)")
    elif not touch:
        top = p["rect"]["t"] - th["t"]
        E.check(1.5 <= top <= 3.5, f"{label}: month / fine: the pencil sits in the top corner, {top:.1f}px below the cell's top (want 2)")
    h["geometry"] = geo
    if chip:
        rows = h["chips"] + ([h["trigger"]] if h["trigger"] else [])
        E.check(rows, f"{label}: the legacy day-note chip row of {date} is missing")
        for c in rows:
            E.check(p["rect"]["b"] <= c["t"] + TOL, f"{label}: the pencil's bottom {p['rect']['b']:.1f} is not above the legacy chip row's top {c['t']:.1f}")
            E.check(K.overlap_px(p["rect"], c) <= TOL, f"{label}: the pencil intrudes into the legacy chip {fmt(c)}")
    if h["resizer"]:
        E.check(K.overlap_px(p["rect"], h["resizer"]) <= TOL, f"{label}: the pencil {fmt(p['rect'])} intrudes into the column resizer {fmt(h['resizer'])}")
    E.check(p["top"] == "self", f"{label}: elementFromPoint at the pencil's centre hits {p['top']!r}")
    # rest / hover / focus
    sel = th_sel(date) + " .cal-annot__edit"
    if touch:
        E.check(p["opacity"] == 1, f"{label}: on a coarse pointer the pencil is always shown (opacity {p['opacity']})")
    else:
        E.check(p["opacity"] == 0, f"{label}: a fine pointer's header pencil rests at opacity 0 (got {p['opacity']})")
        if fine_hover:
            page.hover(th_sel(date))
            opacity_is(page, sel, 0.99, 1.01)
            park(page)
            opacity_is(page, sel, -0.01, 0.01)
    # in the tab order: focusable by the keyboard
    page.focus(sel)
    E.check(page.evaluate("(s) => document.activeElement === document.querySelector(s)", sel), f"{label}: the header pencil cannot take the keyboard focus")
    opacity_is(page, sel, 0.99, 1.01)
    return h


def ring_pixels(E, page, date, label, rtl=False, selector=None):
    """N1 in pixels: reach the pencil by the KEYBOARD (Tab away, Shift+Tab back: :focus-visible), then look at the four sides of the ring: the pixel
    1.5px outside the pencil's border box, in the middle of every side, must be the outline's colour; the ring must be inside every clipping ancestor
    (or, where a scroller clips it, at least 1px of it stays - recorded as a number)."""
    from PIL import Image
    import io
    sel = selector or (th_sel(date) + " .cal-annot__edit")
    page.focus(sel)
    page.keyboard.press("Tab")
    page.keyboard.press("Shift+Tab")
    page.evaluate(SETTLE_JS)
    h = hd(page, date)
    p = h["pencil"]
    out = {"focused": p["focused"], "focusVisible": p["focusVisible"], "outline": p["outline"], "bandOverflow": h["band"]["overflow"], "pencil": p["rect"]}
    E.check(p["focused"] and p["focusVisible"], f"{label}: keyboard focus did not land on the pencil with :focus-visible (focused {p['focused']}, focus-visible {p['focusVisible']})")
    m = re.match(r"(\w+) ([\d.]+)px ([-\d.]+)px (rgba?\([^)]*\))", p["outline"])
    if not E.check(bool(m) and m.group(1) != "none", f"{label}: the focused pencil has no outline: {p['outline']!r}"):
        return out
    width, offset, color = float(m.group(2)), float(m.group(3)), m.group(4)
    rgb = [int(float(x)) for x in re.findall(r"[\d.]+", color)[:3]]
    ring = {"l": p["rect"]["l"] - offset - width, "t": p["rect"]["t"] - offset - width, "r": p["rect"]["r"] + offset + width, "b": p["rect"]["b"] + offset + width}
    out["ring"] = ring
    clipped = []
    for c in p["clip"]:
        pad = c["padding"]
        lost = {s: round(max(0.0, (pad["l"] - ring["l"]) if s == "l" else (ring["r"] - pad["r"]) if s == "r" else (pad["t"] - ring["t"]) if s == "t" else (ring["b"] - pad["b"])), 2) for s in "lrtb"}
        if any(v > 0 for v in lost.values()):
            clipped.append({"by": f"{c['tag']}.{c['cls']}", "overflow": f"{c['ox']}/{c['oy']}", "lostPx": lost})
    out["clippedBy"] = clipped
    E.check(all(max(c["lostPx"].values()) <= width - 1 for c in clipped),
            f"{label}: the focus ring {fmt(ring)} is clipped to less than 1px by an ancestor: {clipped}")
    vx, vy = page.evaluate("() => [visualViewport ? visualViewport.offsetLeft : 0, visualViewport ? visualViewport.offsetTop : 0]")     # a panned phone viewport
    ox, oy = max(0, ring["l"] - 6 - vx), max(0, ring["t"] - 6 - vy)
    shot = page.screenshot(clip={"x": ox, "y": oy, "width": ring["r"] - ring["l"] + 12, "height": ring["b"] - ring["t"] + 12})
    img = Image.open(io.BytesIO(shot)).convert("RGB")
    ox, oy = ox + vx, oy + vy
    cx, cy = (p["rect"]["l"] + p["rect"]["r"]) / 2, (p["rect"]["t"] + p["rect"]["b"]) / 2
    dist = offset + width / 2
    samples = {"left": (p["rect"]["l"] - dist, cy), "right": (p["rect"]["r"] + dist, cy), "top": (cx, p["rect"]["t"] - dist), "bottom": (cx, p["rect"]["b"] + dist)}
    seen = {}
    for side, (x, y) in samples.items():
        px = img.getpixel((min(img.width - 1, max(0, int(round(x - ox)))), min(img.height - 1, max(0, int(round(y - oy))))))
        seen[side] = {"pixel": list(px), "diff": max(abs(px[i] - rgb[i]) for i in range(3))}
    out["pixels"] = seen
    out["outlineRgb"] = rgb
    path = ui.shot(page, f"ui02f_ring_{label.replace(' ', '_')}")
    out["screenshot"] = path
    for side, v in seen.items():
        E.check(v["diff"] <= 48, f"{label}: the focus ring is not visible on the {side} side: pixel {v['pixel']} vs the outline colour {rgb} (screenshot {path})")
    return out


def sec_header_empty_band(E):
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    d = ds.d
    ev = E.evidence.setdefault("headerEmptyBand", {})
    # ---- EN, 1440, fine pointer: week
    open_grid(page, ids.shifts(w.d(0)))
    for key, date, chip in (("empty", d(6), False), ("legacyChip", d(4), True), ("cleared", d(2), False)):
        ev[f"en-week-{key}"] = check_empty_header(E, page, K.day_str(date), f"EN week 1440 {key}", chip=chip)
    ev["en-week-ring"] = ring_pixels(E, page, K.day_str(d(6)), "EN week 1440 fine")
    # the widths a user can drag the columns to: the pencil keeps clear of the date text from 100px up; below, R131b: recorded
    series = {}
    for width in (140, 100, 80, 60, 40):
        page.evaluate(WIDTH_JS, width)
        park(page)
        page.evaluate(SETTLE_JS)
        h = hd(page, K.day_str(d(6)))
        p, th = h["pencil"], h["th"]
        rec = {"column": round(th["w"], 1), "pencilInsideCell": inside(p["rect"], th), "dateIntrusionPx": round(K.overlap_px(p["rect"], h["dayDateText"]), 2),
               "dayNameIntrusionPx": round(K.overlap_px(p["rect"], h["dayNameText"]), 2), "pencilBelowDayName": p["rect"]["t"] >= h["dayName"]["b"] - TOL}
        series[str(width)] = rec
        if width >= 100:
            E.check(rec["pencilInsideCell"] and rec["dateIntrusionPx"] <= TOL and rec["dayNameIntrusionPx"] <= TOL and rec["pencilBelowDayName"],
                    f"column {width}px (measured {rec['column']}): the empty header pencil must be inside the cell, in the date line and clear of the date text: {rec}")
        else:
            E.notes.append(f"R131b (recorded, not failed): at a column of {rec['column']}px the empty header pencil intrudes {rec['dateIntrusionPx']}px into the date text")
    ev["widthSeries"] = series
    # ---- EN, 1440: month (fine pointer: the top corner)
    open_grid(page, K.shifts_url(ids, w.d(14), view="month"))
    ev["en-month-fine"] = check_empty_header(E, page, w.d(15), "EN month 1440 fine", compact=True)
    ring = ring_pixels(E, page, w.d(15), "EN month 1440 fine top edge")
    ev["en-month-fine-ring"] = ring
    # ---- HE (RTL), 1440, fine pointer: week
    c, p = E.login(K.WRITER, culture="he-IL")
    open_grid(p, ids.shifts(w.d(0)))
    ev["he-week-empty"] = check_empty_header(E, p, K.day_str(d(6)), "HE week 1440 empty", rtl=True)
    ev["he-week-legacyChip"] = check_empty_header(E, p, K.day_str(d(4)), "HE week 1440 legacy chip", rtl=True, chip=True)
    ev["he-week-ring"] = ring_pixels(E, p, K.day_str(d(6)), "HE week 1440 fine", rtl=True)
    E.close(c, "he")
    # ---- EN, 412, coarse pointer: week (24px box, in the date line) and month (in flow)
    c, p = E.login(K.WRITER, viewport=PHONE, **TOUCH)
    open_grid(p, ids.shifts(w.d(0)))
    K.point_of(p, th_sel(K.day_str(d(6))) + " .cal-annot__edit")
    ev["en-week-touch-empty"] = check_empty_header(E, p, K.day_str(d(6)), "EN week 412 touch empty", touch=True)
    K.point_of(p, th_sel(K.day_str(d(4))) + " .cal-annot__edit")
    ev["en-week-touch-legacyChip"] = check_empty_header(E, p, K.day_str(d(4)), "EN week 412 touch legacy chip", touch=True, chip=True)
    K.point_of(p, th_sel(K.day_str(d(6))) + " .cal-annot__edit")
    ev["en-week-touch-ring"] = ring_pixels(E, p, K.day_str(d(6)), "EN week 412 touch")
    open_grid(p, K.shifts_url(ids, w.d(14), view="month"))
    K.point_of(p, th_sel(w.d(15)) + " .cal-annot__edit")
    ev["en-month-touch"] = check_empty_header(E, p, w.d(15), "EN month 412 touch", touch=True, compact=True)
    E.close(c, "phone")
    E.evidence["screenshotHeaderEmpty"] = ui.shot(page, "ui02f_header_empty_en")


def sec_today_header(E):
    """The today marker (3px border on the inline-START edge) is on the opposite edge from the pencil; today's band is made empty here (its text is
    cleared through the app: the contrast case needed it first)."""
    ids, ds, page = E.ids, E.ds, E.writer
    E.fx.clear_text(page, "hdr_today", "all", "header", ds.today, 0)
    open_grid(page, ids.shifts(ds.ws.isoformat()))
    h = check_empty_header(E, page, K.day_str(ds.today), "EN week 1440 today header")
    E.evidence["todayHeader"] = h
    E.check(h["todayEdge"], f"the header of {ds.today} does not carry the today class: {h['cls']!r}")
    E.check(h["thBorderStart"] == "3px", f"the today header's inline-start border is {h['thBorderStart']!r} (want the 3px marker)")
    p, th = h["pencil"]["rect"], h["th"]
    E.check(p["l"] - th["l"] > (th["r"] - th["l"]) / 2, f"the pencil must be on the edge opposite the today marker: it is {p['l'] - th['l']:.1f}px from the marker's edge of a {th['w']:.0f}px cell")


def sec_header_height(E):
    """F7: the date header costs no height. The thead's height with the switch ON against OFF for the same clean week / month, as writer and reader,
    fine pointer and touch; the published ``--excel-calendar-header-height`` equals the thead's measured height in both states. The touch month is
    +22 px (the contract: the empty pencil stays in flow there)."""
    ids, ds, w = E.ids, E.ds, E.w
    probe = """() => { const g = document.querySelector('.excel-calendar'); const thead = g.querySelector('thead');
      return { thead: thead.getBoundingClientRect().height, theadOffset: thead.offsetHeight, varStyle: g.style.getPropertyValue('--excel-calendar-header-height'),
               rows: Array.from(g.querySelectorAll('tbody tr[data-row-id]')).filter(r => r.style.display !== 'none').map(r => [r.getAttribute('data-row-id'), Math.round(r.getBoundingClientRect().height * 10) / 10]) }; }"""
    variants = (("writer-week-1440-fine", K.WRITER, DESKTOP, {}, "week", w.d(7), 0.0), ("reader-week-1440-fine", K.READER, DESKTOP, {}, "week", w.d(7), 0.0),
                ("writer-month-1440-fine", K.WRITER, DESKTOP, {}, "month", w.d(14), 0.0), ("writer-week-768-fine", K.WRITER, TABLET, {}, "week", w.d(7), 0.0),
                ("writer-week-412-touch", K.WRITER, PHONE, TOUCH, "week", w.d(7), 0.0), ("writer-month-412-touch", K.WRITER, PHONE, TOUCH, "month", w.d(14), 22.0))
    held = []
    for name, persona, vp, kw, view, start, _ in variants:
        c, p = E.login(persona, viewport=vp, **kw)
        held.append((name, c, p, K.shifts_url(ids, start, view=view)))
    on, off = {}, {}
    for name, c, p, url in held:
        open_grid(p, url)
        p.evaluate(SETTLE_JS)
        on[name] = p.evaluate(probe)
    K.set_switch_to(E.ctx.browser, False, E.switch_log)
    try:
        for name, c, p, url in held:
            ui.goto(p, url)
            p.wait_for_selector(".excel-calendar")
            p.evaluate(SETTLE_JS)
            off[name] = p.evaluate(probe)
    finally:
        K.set_switch_to(E.ctx.browser, True, E.switch_log)
        for name, c, p, url in held:
            E.close(c, "header-height")
    rec = {}
    for name, persona, vp, kw, view, start, expected in variants:
        a, b = on[name], off[name]
        delta = round(a["thead"] - b["thead"], 2)
        rec[name] = {"theadOn": a["thead"], "theadOff": b["thead"], "delta": delta, "expected": expected, "varOn": a["varStyle"], "varOff": b["varStyle"],
                     "offsetOn": a["theadOffset"], "offsetOff": b["theadOffset"]}
        E.check(abs(delta - expected) <= TOL, f"{name}: the thead is {a['thead']:.1f}px with the switch on and {b['thead']:.1f}px off: {delta:+.1f}px (want {expected:+.0f})")
        for state, v in (("on", a), ("off", b)):
            E.check(v["varStyle"] == f"{v['theadOffset']}px", f"{name} {state}: --excel-calendar-header-height is {v['varStyle']!r}, the thead's offsetHeight is {v['theadOffset']}px")
        if view == "week" and name.startswith(("writer-week-1440", "reader")):
            E.check(a["rows"] == b["rows"], f"{name}: row heights differ with the switch on: on {a['rows'][:4]}, off {b['rows'][:4]}")
    E.evidence["headerHeight"] = rec


# ------------------------------------------------------------------------------------------------------------------ F2 / R128 / R131 / C29 / F5: the controls of a cell
RESERVE_JS = r"""(sel) => { const e = document.querySelector(sel); if (!e) return null; const h1 = e.getBoundingClientRect().height, keep = e.style.cssText;
  e.style.paddingInline = '0'; const h2 = e.getBoundingClientRect().height; e.style.cssText = keep; return [h1, h2]; }"""


def strip_px(coarse):
    return 16 if coarse else 12


def check_cell(E, page, key, row, date, label, rtl, coarse, month=False):
    """The controls of ONE cell: pairwise intersections (marker, expand, pencil, inherited line, ``+``, capacity badge); the preview's reserve beside
    the expand control (R128) and, on a coarse pointer, beside the pencil (R131), measured against the LAST visible line's ``Range`` rect; the
    inherited line's strips (F2); the 24px marker box (C29, week view, coarse); the month's marker / ``+`` gap (F5).  ``probe`` names a
    mixed-direction case (the text's own direction differs from the page's: tagged in the message).  -> the measured record."""
    K.bring_into_view(page, row, date)
    page.evaluate(SETTLE_JS)
    c = ctl(page, row, date)
    tag = f"{label} {key}"
    rec = {"key": key, "label": label}
    if not E.check(c["exists"] and c["band"], f"{tag}: the cell has no annotation band"):
        return rec
    td = c["td"]
    tcx = (td["l"] + td["r"]) / 2
    ex = c["expand"] if c["expand"] and c["expand"]["shown"] else None
    mk, pc, inh, pl, bd = c["marker"], c["pencil"], c["inherited"], c["plus"], c["badge"]
    rects = {"marker": mk and mk["rect"], "expand": ex and ex["rect"], "pencil": pc and pc["rect"], "inherited": inh and inh["rect"], "plus": pl and pl["rect"], "badge": bd and bd["rect"]}
    bad = K.pairwise(rects, TOL)
    rec.update({"rects": {k: fmt(v) for k, v in rects.items() if v}, "intersections": bad, "column": round(td["w"], 1)})
    base = [b_ for b_ in bad if {b_[0], b_[1]} == {"plus", "badge"}]
    if base:
        # not the annotation layer: the grid's capacity badge (calendar.css: top 2px, inline-end 4px, pointer-events none) and the + button (top 2px, inline-end 2px) share a corner
        bad = [b_ for b_ in bad if b_ not in base]
        rec["baseGridPlusBadgeOverlapPx"] = base[0][2]
        msg = f"base grid, capacity mode (pre-existing, outside UI-02): the capacity badge overlaps the + button by {base[0][2]}px ({rects['badge']} vs {rects['plus']}): the badge never receives a hit"
        if msg not in E.findings:
            E.finding(msg)
    if c["compact"] and not coarse:
        # R131 in the month column: a fine pointer's pencil shows on hover / focus only, so its overlap with the inherited line is accepted (recorded)
        accepted = [b_ for b_ in bad if "pencil" in b_[:2]]
        bad = [b_ for b_ in bad if b_ not in accepted]
        if accepted:
            E.notes.append(f"R131 (accepted on a fine pointer): {tag} - the hover-only pencil overlaps {accepted}")
    E.check(not bad, f"{tag}: controls intrude into each other (pairs, px): {bad}; rects {rec['rects']}")
    strip = strip_px(coarse)
    if c["compact"]:
        # ---- F5, the month column
        if mk:
            rec["marker"] = {"w": round(mk["rect"]["w"], 1), "h": round(mk["rect"]["h"], 1), "insetStart": mk["insetStart"], "text": mk["text"], "scrollW": mk["scrollW"], "clientW": mk["clientW"]}
            if coarse:
                E.check(mk["insetStart"] == "0px", f"{tag}: F5 - the month marker starts at the edge (inset-inline-start {mk['insetStart']!r}, want 0px)")
                E.check(abs(mk["rect"]["h"] - 20) <= TOL and mk["rect"]["w"] <= 20 + TOL, f"{tag}: F5 - the month marker is {mk['rect']['w']:.1f}x{mk['rect']['h']:.1f} (want 20x20, at most 20 wide)")
            if pl:
                gap = (pl["rect"]["l"] - mk["rect"]["r"]) if not rtl else (mk["rect"]["l"] - pl["rect"]["r"])
                rec["markerPlusGap"] = round(gap, 2)
                if coarse:
                    E.check(gap >= -TOL, f"{tag}: F5 - the month marker and the + button touch / overlap: gap {gap:.2f}px (want >= 0; the contract says 2)")
                    E.check(abs(gap - 2) <= 1, f"{tag}: F5 - the month marker / + gap is {gap:.2f}px (the arithmetic is 2)")
    else:
        # ---- C29: the 24px box of the week-view cell marker on a coarse pointer
        if mk:
            m = mk["rect"]
            rec["marker"] = {"w": round(m["w"], 1), "h": round(m["h"], 1), "borderTop": mk["borderTop"], "bgClip": mk["bgClip"], "position": mk["position"], "text": mk["text"]}
            if coarse:
                E.check(abs(m["w"] - 24) <= TOL and abs(m["h"] - 24) <= TOL, f"{tag}: C29 - the week-view cell marker's box is {m['w']:.1f}x{m['h']:.1f} on a coarse pointer (want 24x24)")
                E.check(mk["borderTop"] == "2px" and mk["bgClip"] == "padding-box" and mk["position"] == "absolute",
                        f"{tag}: C29 - the 24px box is a 2px transparent border (border {mk['borderTop']}, background-clip {mk['bgClip']}, position {mk['position']})")
                pillt = (m["t"] + 2) - c["tdPad"]["t"]
                pilll = ((m["l"] + 2) - c["tdPad"]["l"]) if not rtl else (c["tdPad"]["r"] - (m["r"] - 2))
                rec["marker"].update({"pillFromTop": round(pillt, 2), "pillFromStart": round(pilll, 2)})
                E.check(abs(pillt - 2) <= TOL and abs(pilll - 2) <= TOL, f"{tag}: C29 - the painted 20px pill is {pilll:.1f}px from the inline-start and {pillt:.1f}px from the top of the cell (it was at 2 / 2)")
            else:
                E.check(abs(m["h"] - 16) <= TOL, f"{tag}: the fine-pointer cell marker is {m['w']:.1f}x{m['h']:.1f} (want a 16px-high pill)")
        # ---- R128 / R131 / F2 on the preview and the inherited line
        t = c["text"]
        if t:
            lines = t["lines"]
            mixed = t["direction"] != ("rtl" if rtl else "ltr")
            if mixed:
                tag += " [mixed-direction: the text is " + t["direction"] + " on a " + ("rtl" if rtl else "ltr") + " page]"
            rec["mixedDirection"] = mixed
            rec["text"] = {"padStart": t["padStart"], "padL": t["padL"], "padR": t["padR"], "direction": t["direction"], "lines": lines and lines["n"], "last": lines and fmt(lines["last"]),
                           "h": round(t["h"], 2), "lineHeight": round(t["lineHeight"], 2)}
            E.check(t["h"] <= 2 * t["lineHeight"] + 1, f"{tag}: the preview is {t['h']:.1f}px high (more than the two-line clamp of {2 * t['lineHeight']:.1f}px)")
            h1h2 = page.evaluate(RESERVE_JS, td_sel(row, date) + " .cal-annot__text")
            rec["text"]["heightWithAndWithoutReserve"] = h1h2
            E.check(h1h2 and abs(h1h2[0] - h1h2[1]) <= TOL, f"{tag}: R128 - the reserve changes the preview's height: {h1h2}")
            pad = {"left": float(t["padL"][:-2]), "right": float(t["padR"][:-2])}
            if ex:
                side = "left" if (ex["rect"]["l"] + ex["rect"]["r"]) / 2 < tcx else "right"
                rec["text"]["expandSide"], rec["text"]["padAtExpandSide"] = side, pad[side]
                E.check(pad[side] >= strip - TOL, f"{tag}: R128 - the preview's padding on the expand control's side ({side}) is {pad[side]:.1f}px (want {strip}); padding left {pad['left']:.1f} / right {pad['right']:.1f}, "
                        f"the text's own direction is {t['direction']} on a {'rtl' if rtl else 'ltr'} page")
                if lines:
                    ov = K.overlap_px(lines["last"], ex["rect"])
                    rec["text"]["lastLineVsExpandPx"] = round(ov, 2)
                    rec["text"]["expandBesideLastLine"] = min(lines["last"]["b"], ex["rect"]["b"]) - max(lines["last"]["t"], ex["rect"]["t"]) > 0
                    E.check(ov <= TOL, f"{tag}: R128 - the expand control {fmt(ex['rect'])} intrudes {ov:.1f}px into the preview's last line {fmt(lines['last'])}")
            else:
                rec["text"]["expandShown"] = False
            if pc:
                pside = "left" if (pc["rect"]["l"] + pc["rect"]["r"]) / 2 < tcx else "right"
                rec["text"]["pencilSide"], rec["text"]["padAtPencilSide"] = pside, pad[pside]
                if lines:
                    ov = K.overlap_px(lines["last"], pc["rect"])
                    rec["text"]["lastLineVsPencilPx"] = round(ov, 2)
                    if coarse:
                        E.check(pad[pside] >= strip - TOL, f"{tag}: R131 - the preview's padding on the pencil's side ({pside}) is {pad[pside]:.1f}px on a coarse pointer (want {strip})")
                        E.check(ov <= TOL, f"{tag}: R131 - the pencil {fmt(pc['rect'])} intrudes {ov:.1f}px into the preview's last line {fmt(lines['last'])} on a coarse pointer")
                    elif ov > TOL:
                        E.notes.append(f"R131 (accepted on a fine pointer): {tag} - the pencil (hover / focus only) overlaps the last line by {ov:.1f}px")
        if inh and (ex or pc):
            ms, me = float(inh["marginLeft"][:-2]), float(inh["marginRight"][:-2])
            rec["inherited"] = {"marginLeft": ms, "marginRight": me, "rect": fmt(inh["rect"])}
            if ex:
                side = "left" if (ex["rect"]["l"] + ex["rect"]["r"]) / 2 < tcx else "right"
                gap = (inh["rect"]["l"] - ex["rect"]["r"]) if side == "left" else (ex["rect"]["l"] - inh["rect"]["r"])
                rec["inherited"]["gapToExpand"] = round(gap, 2)
                E.check((ms if side == "left" else me) >= strip - TOL, f"{tag}: F2 - the inherited line's margin on the expand control's side is {(ms if side == 'left' else me):.1f}px (want {strip})")
                E.check(gap >= 2 - TOL, f"{tag}: F2 - the inherited line starts {gap:.1f}px from the expand control (want >= 2)")
            if pc:
                side = "left" if (pc["rect"]["l"] + pc["rect"]["r"]) / 2 < tcx else "right"
                gap = (inh["rect"]["l"] - pc["rect"]["r"]) if side == "left" else (pc["rect"]["l"] - inh["rect"]["r"])
                rec["inherited"]["gapToPencil"] = round(gap, 2)
                E.check((ms if side == "left" else me) >= strip - TOL, f"{tag}: F2 - the inherited line's margin on the pencil's side is {(ms if side == 'left' else me):.1f}px (want {strip})")
                E.check(gap >= 2 - TOL, f"{tag}: F2 - the inherited line ends {gap:.1f}px from the pencil (want >= 2)")
    return rec


def controls_matrix(E, page, ctxlabel, rtl, coarse, ids, cells, month_url):
    ev = E.evidence.setdefault("cellControls", {})
    ds = E.ds
    by_week = {}
    for key in cells:
        by_week.setdefault(K.week_start(datetime.date.fromisoformat(ds.cells[key][1])).isoformat(), []).append(key)
    for start, keys in by_week.items():
        open_grid(page, ids.shifts(start), rows=[ds.morning, ds.afternoon, ds.night])
        for key in keys:
            row, date = ds.cells[key]
            ev[f"{ctxlabel}-week-{key}"] = check_cell(E, page, key, row, date, f"{ctxlabel} week", rtl, coarse)
    open_grid(page, month_url, rows=[ds.morning, ds.afternoon, ds.night])
    for key in ("long", "c250"):
        row, date = ds.cells[key]
        ev[f"{ctxlabel}-month-{key}"] = check_cell(E, page, key, row, date, f"{ctxlabel} month", rtl, coarse)


def sec_cell_controls(E):
    ids, ds, w = E.ids, E.ds, E.w
    month = K.shifts_url(ids, w.d(0), view="month")
    cells = ("long", "mid", "short", "mixed", "rtl_long", "ltr_long")
    for ctxlabel, culture, vp, kw, rtl, coarse in (("en-1440", None, DESKTOP, {}, False, False), ("he-1440", "he-IL", DESKTOP, {}, True, False),
                                                   ("en-412", None, PHONE, TOUCH, False, True), ("he-412", "he-IL", PHONE, TOUCH, True, True)):
        c, p = E.login(K.WRITER, culture=culture or "en-US", viewport=vp, **kw)
        try:
            controls_matrix(E, p, ctxlabel, rtl, coarse, ids, cells, month)
        finally:
            E.close(c, ctxlabel)


def sec_crowded(E):
    """NT-16: the capacity badge, the marker, the + and the pencil together in a cell with four chips, a text, a note and an inherited level: each is
    where it should be and each can be hit."""
    ids, ds, w = E.ids, E.ds, E.w
    ev = E.evidence.setdefault("crowded", {})
    for ctxlabel, vp, kw, coarse in (("1440-fine", DESKTOP, {}, False), ("412-touch", PHONE, TOUCH, True)):
        c, p = E.login(K.WRITER, viewport=vp, **kw)
        try:
            open_grid(p, ids.shifts(w.d(0), extra="&CapacityMode=true"), rows=[ds.morning, ds.afternoon, ds.night])       # the badge is drawn in the page's capacity mode only
            row, date = ds.cells["crowd"]
            K.bring_into_view(p, row, date)
            if not coarse:
                p.hover(td_sel(row, date))
                opacity_is(p, td_sel(row, date) + " .excel-calendar__add-btn", 0.5, 1.01)
            p.evaluate(SETTLE_JS)
            rec = check_cell(E, p, "crowd", row, date, f"crowded {ctxlabel}", False, coarse)
            cc = ctl(p, row, date)
            hits = {n: (cc[n] or {}).get("top") for n in ("marker", "plus", "pencil", "expand") if cc[n]}       # the badge is pointer-events: none by design: not hit-tested
            rec["chips"], rec["hits"] = cc["chipCount"], hits
            rec["badge"] = cc["badge"] and cc["badge"]["text"]
            E.check(cc["chipCount"] >= 4, f"crowded {ctxlabel}: the cell has {cc['chipCount']} chips (want 4)")
            E.check(cc["badge"] is not None, f"crowded {ctxlabel}: no capacity badge in the crowded cell")
            E.check(cc["marker"] and cc["plus"] and cc["pencil"], f"crowded {ctxlabel}: marker {bool(cc['marker'])}, + {bool(cc['plus'])}, pencil {bool(cc['pencil'])}: the cell lacks a control")
            for n, hit in hits.items():
                E.check(hit == "self", f"crowded {ctxlabel}: elementFromPoint at the {n}'s centre hits {hit!r}, not the control")
            ev[ctxlabel] = rec
            E.evidence[f"screenshotCrowded{ctxlabel}"] = ui.shot(p, f"ui02f_crowded_{ctxlabel}")
        finally:
            E.close(c, ctxlabel)


# ------------------------------------------------------------------------------------------------------------------ F9 / R127: the names
def expected_names(page, row, date):
    th = hd(page, date)
    rowtext = page.evaluate(ROWTEXT_JS, row) if row else None
    return th, rowtext, f"{th['nameText']} {th['dateText']}"


def check_name(E, page, selector, short, expected, label, role="button", nth=0):
    """One control: the browser's accessible name, the aria-label attribute, ``data-annot-label`` (the short label) and ``data-annot-name`` (the composed one)."""
    ax, got_role = K.ax_name(page, selector, nth)
    attrs = page.evaluate("""([s, n]) => { const e = document.querySelectorAll(s)[n]; return e ? { label: e.getAttribute('aria-label'), dl: e.getAttribute('data-annot-label'), dn: e.getAttribute('data-annot-name') } : null; }""", [selector, nth])
    E.check(attrs is not None, f"{label}: {selector} matches nothing")
    if attrs is None:
        return None
    E.check(ax == expected, f"{label}: the accessible name is {ax!r}, want {expected!r}")
    E.check(got_role == role, f"{label}: the role is {got_role!r}, want {role!r}")
    E.check(attrs["label"] == expected and attrs["dn"] == expected and attrs["dl"] == short,
            f"{label}: aria-label {attrs['label']!r}, data-annot-name {attrs['dn']!r}, data-annot-label {attrs['dl']!r}; want {expected!r} / {expected!r} / {short!r}")
    return {"name": ax, **attrs}


def names_for(E, page, lang, label, view_row, view_date, hdr_date, month=False):
    t = HE if lang == "he" else EN
    th, rowtext, daytext = expected_names(page, view_row, view_date)
    d = datetime.date.fromisoformat(view_date)
    E.check(re.sub(r"\D", "", th["dateText"] or "") == f"{d.day:02d}{d.month:02d}", f"{label}: the date header's date text is {th['dateText']!r}, want the day and month {d.day:02d}/{d.month:02d} (separator: / in English, . in Hebrew)")
    if lang == "en":
        E.check((th["nameText"] or "").lower().startswith(d.strftime("%a").lower()), f"{label}: the day name {th['nameText']!r} does not start with {d.strftime('%a')!r}")
    else:
        E.check(bool(re.search("[֐-׿]", th["nameText"] or "")), f"{label}: the day name {th['nameText']!r} is not Hebrew")
    E.check(bool(rowtext), f"{label}: the row {view_row} has no label text")
    out = {"row": rowtext, "day": daytext}
    td = td_sel(view_row, view_date)
    for kind, cls, short in (("marker", ".cal-notes-marker", t["marker"].format(n=1)), ("expand", ".cal-annot__expand", t["expand"]), ("pencil", ".cal-annot__edit", t["pencil"])):
        if month and kind == "pencil":
            continue
        out[kind] = check_name(E, page, f"{td} {cls}", short, f"{short}, {rowtext}, {daytext}", f"{label} cell {kind}")
    if hdr_date:
        _, _, daytext2 = expected_names(page, None, hdr_date)
        out["headerDay"] = daytext2
        for kind, cls, short in (("marker", ".cal-notes-marker", t["marker"].format(n=1)), ("expand", ".cal-annot__expand", t["expand"]), ("pencil", ".cal-annot__edit", t["pencil"])):
            if month and kind == "pencil":
                continue
            out["header-" + kind] = check_name(E, page, f"{th_sel(hdr_date)} {cls}", short, f"{short}, {daytext2}", f"{label} header {kind}")
    return out


KEYED_JS = r"""() => { const seen = {}; const out = {};
  document.querySelectorAll('[data-annot-name]').forEach(e => { const c = e.closest('td, th'); const cls = ['cal-notes-marker', 'cal-annot__expand', 'cal-annot__edit', 'cal-ctx-ind'].find(x => e.classList.contains(x)) || e.className;
    const cell = c ? (c.getAttribute('data-row-id') || '') + '/' + (c.getAttribute('data-date') || '') + '/' + c.tagName : '?'; const k0 = cell + '|' + cls; seen[k0] = (seen[k0] || 0) + 1; out[k0 + '#' + seen[k0]] = e.getAttribute('aria-label'); });
  return out; }"""
PROBE_JS = r"""([row, date]) => { const td = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]'); const t = td && td.querySelector('.cal-annot:not(.cal-annot--header) .cal-annot__text'); if (!t) return null;
  const b = t.parentElement.querySelector('.cal-annot__expand'); const cs = getComputedStyle(t);
  return { tdWidth: Math.round(td.getBoundingClientRect().width * 100) / 100, textWidth: Math.round(t.getBoundingClientRect().width * 100) / 100, scrollHeight: t.scrollHeight, clientHeight: t.clientHeight, expandHidden: !!(b && b.hidden),
           padL: cs.paddingLeft, padR: cs.paddingRight, pageScrollbar: window.innerWidth - document.documentElement.clientWidth }; }"""


def all_names(page):
    """{cell|control#n: accessible name} - keyed, so a control that is revealed / hidden by a measuring pass does not shift the others."""
    return page.evaluate(KEYED_JS)


def compare_names(E, ev, a, b, what, slot):
    """Names must be the same for every control both states have (composed once, never appended to); controls only one state has (an expand that the measuring pass revealed or not) are recorded."""
    diff = [(k, a[k], b[k]) for k in a if k in b and a[k] != b[k]]
    only = sorted(set(a) ^ set(b))
    ev[slot] = {"controlsA": len(a), "controlsB": len(b), "differentNames": diff[:3], "onlyInOne": only[:6]}
    E.check(not diff and len(a) > 0, f"{what}: {len(diff)} control(s) changed their accessible name (first: {diff[:1]}); {len(a)} vs {len(b)} named controls")
    return only


def sec_names(E):
    ids, ds, w = E.ids, E.ds, E.w
    ev = E.evidence.setdefault("names", {})
    page = E.writer
    long_row, long_date = ds.cells["long"]
    hdr_date = ds.cells["hdr"][1]
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    ev["en-week"] = names_for(E, page, "en", "EN week", long_row, long_date, hdr_date)
    # the popover dialog takes its opener's name
    expand_sel = td_sel(long_row, long_date) + " .cal-annot__expand"
    opener_name = page.evaluate("(s) => document.querySelector(s).getAttribute('aria-label')", expand_sel)
    pt = K.click_at(page, expand_sel)
    page.wait_for_selector(".cal-annot-popover")
    pop_label = page.evaluate("() => document.querySelector('.cal-annot-popover').getAttribute('aria-label')")
    ax, role = K.ax_name(page, ".cal-annot-popover")
    ev["en-popover"] = {"opener": opener_name, "dialogLabel": pop_label, "axName": ax, "role": role, "hit": pt["hit"]}
    E.check(pop_label == opener_name and ax == opener_name and role == "dialog", f"the popover dialog's name is {ax!r} / aria-label {pop_label!r} (role {role!r}); its opener's is {opener_name!r}")
    page.keyboard.press("Escape")
    page.wait_for_function("() => !document.querySelector('.cal-annot-popover')")
    # idempotence: the same names after calendar:grid-refreshed (x3), after the app's own in-place refresh, and read twice from the accessibility tree.
    # First a SETTLED grid: the fonts are loaded and one measuring pass has run (a preview that overflows only once the web font is in gets its expand
    # revealed - and named - by that pass; that is a layout change, not a naming one).
    page.evaluate("() => document.fonts.ready.then(() => 0)")
    first_pass = all_names(page)
    ev["clampedAtLoad"] = page.evaluate(CLAMPED_JS)               # what the load's own measuring pass left behind (fonts loaded)
    he_cell = list(ds.cells["he"])                                # the Thursday morning slot with the mixed Hebrew / English text: the borderline one
    ev["heCellProbe"] = {"load": page.evaluate(PROBE_JS, he_cell)}
    passes = []
    for i in range(6):                       # what each measuring pass reveals: it must converge (a reveal changes the preview's padding, the next pass must not undo / redo it)
        page.evaluate("() => document.dispatchEvent(new CustomEvent('calendar:grid-refreshed'))")
        page.evaluate(SETTLE_JS)
        passes.append(page.evaluate("() => ({ shown: document.querySelectorAll('.cal-annot__expand:not([hidden])').length, named: document.querySelectorAll('[data-annot-name]').length })"))
        if i < 2:
            ev["heCellProbe"][f"pass{i + 1}"] = page.evaluate(PROBE_JS, he_cell)
    ev["measuringPasses"] = passes
    E.check(passes[-1] == passes[-2] == passes[-3], f"the measuring pass does not converge: {passes} (shown expand buttons / named controls after each calendar:grid-refreshed)")
    page.evaluate("() => document.dispatchEvent(new CustomEvent('calendar:grid-refreshed'))")
    page.evaluate(SETTLE_JS)
    page.wait_for_function(NAMED_JS)
    before = all_names(page)
    ev["settle"] = {"namedAtLoad": len(first_pass), "namedAfterSettling": len(before), "revealedByThePasses": [k for k in before if k not in first_pass][:3]}
    for _ in range(3):
        page.evaluate("() => document.dispatchEvent(new CustomEvent('calendar:grid-refreshed'))")
        page.evaluate(SETTLE_JS)
    after = all_names(page)
    compare_names(E, ev, before, after, "calendar:grid-refreshed x3 on the same DOM", "eventsCompare")      # the names themselves; the set of revealed expands follows the column width, see below
    ev["heCellProbe"]["afterThreeMoreEvents"] = page.evaluate(PROBE_JS, he_cell)
    widths = [ev["heCellProbe"][k]["tdWidth"] for k in ("load", "pass1", "pass2")]
    if widths[0] > widths[1] > widths[2]:
        E.finding(f"outside the annotation layer (not attributed to UI-02, same DOM, synthetic repeat of an event the app fires once per fresh DOM): every calendar:grid-refreshed narrows the columns - the borderline cell's column went {widths} px "
                  "(a narrower column reveals an expand control the first pass did not)")
    status = page.evaluate(REFRESH_JS)
    page.wait_for_function(NAMED_JS)
    page.evaluate(SETTLE_JS)
    ev["heCellProbe"]["afterSwap"] = page.evaluate(PROBE_JS, he_cell)
    ev["clampedAfterSwap"] = page.evaluate(CLAMPED_JS)            # the app's own refresh dispatches calendar:grid-refreshed: one measuring pass has run
    E.check(not ev["clampedAfterSwap"], f"after the app's own grid refresh and its measuring pass {len(ev['clampedAfterSwap'])} preview(s) clamp their text with the expand control hidden: {ev['clampedAfterSwap'][:2]}")
    swapped = all_names(page)
    E.check(status == 200, f"the app's own in-place grid refresh answered {status}")
    # a freshly rendered grid is compared with the fresh grid of the load (same column widths, one measuring pass each): the same controls with the same names
    compare_names(E, ev, first_pass, swapped, "after the app's own in-place grid refresh", "swapCompare")
    E.check(swapped == first_pass, f"after the app's own in-place grid refresh the named controls are not the ones of the loaded page: {len(first_pass)} vs {len(swapped)}, only in one: {sorted(set(first_pass) ^ set(swapped))[:3]}")
    daytext = ev["en-week"]["day"]
    E.check(all(n.count(", ") <= 2 for n in swapped.values()), f"a name carries more than the three parts after the refresh: {[n for n in swapped.values() if n.count(', ') > 2][:2]}")
    first = K.ax_name(page, expand_sel)
    second = K.ax_name(page, expand_sel)
    E.check(first == second, f"the accessibility tree answers {first} then {second} for the same control")
    # a week change and back: the page is rebuilt, every name is composed once
    open_grid(page, ids.shifts(w.d(7)), rows=[ds.morning])
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    again = all_names(page)
    compare_names(E, ev, first_pass, again, "after a week change and back", "weekBackCompare")
    E.check(again == first_pass, f"after a week change and back the named controls are not the ones of the first load: {len(first_pass)} vs {len(again)}, only in one: {sorted(set(first_pass) ^ set(again))[:3]}")
    # a chip's context indicator (a person's annotated day seen from the shift chip): composed too
    open_grid(page, ids.shifts(ds.ws.isoformat()), rows=[ds.morning])
    prow, pdate = ds.cells["slot_past"]
    ptext = page.evaluate(ROWTEXT_JS, prow)
    pth = hd(page, pdate)
    ctx_sel = f"{td_sel(prow, pdate)} .excel-calendar__assignment .cal-ctx-ind:not([hidden])"
    ev["en-ctx"] = check_name(E, page, ctx_sel, EN["ctx"], f"{EN['ctx']}, {ptext}, {pth['nameText']} {pth['dateText']}", "EN chip context indicator")
    # month view (compact controls)
    open_grid(page, K.shifts_url(ids, w.d(0), view="month"), rows=[ds.morning, ds.afternoon, ds.night])
    ev["en-month"] = names_for(E, page, "en", "EN month", long_row, long_date, hdr_date, month=True)
    # Hebrew
    c, p = E.login(K.WRITER, culture="he-IL")
    try:
        open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
        ev["he-week"] = names_for(E, p, "he", "HE week", long_row, long_date, hdr_date)
        hexp = td_sel(long_row, long_date) + " .cal-annot__expand"
        hname = p.evaluate("(s) => document.querySelector(s).getAttribute('aria-label')", hexp)
        K.click_at(p, hexp)
        p.wait_for_selector(".cal-annot-popover")
        hax, hrole = K.ax_name(p, ".cal-annot-popover")
        ev["he-popover"] = {"opener": hname, "axName": hax, "role": hrole}
        E.check(hax == hname and hrole == "dialog", f"HE: the popover dialog's name is {hax!r} (role {hrole!r}); its opener's is {hname!r}")
        p.keyboard.press("Escape")
        open_grid(p, K.shifts_url(ids, w.d(0), view="month"), rows=[ds.morning, ds.afternoon, ds.night])
        ev["he-month"] = names_for(E, p, "he", "HE month", long_row, long_date, hdr_date, month=True)
    finally:
        E.close(c, "he names")
    # a reader's controls are composed too (and there is no pencil)
    c, p = E.login(K.READER)
    try:
        open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
        _, rrow, rday = expected_names(p, long_row, long_date)
        ev["reader-week"] = {"marker": check_name(E, p, f"{td_sel(long_row, long_date)} .cal-notes-marker", "Notes: 1", f"Notes: 1, {rrow}, {rday}", "reader cell marker"),
                             "expand": check_name(E, p, f"{td_sel(long_row, long_date)} .cal-annot__expand", "Show full text", f"Show full text, {rrow}, {rday}", "reader cell expand")}
        E.check(p.locator(".cal-annot__edit").count() == 0, "a reader has a pencil")
    finally:
        E.close(c, "reader names")


# ------------------------------------------------------------------------------------------------------------------ 99+
GLYPH_JS = r"""(sel) => { const e = document.querySelector(sel); if (!e || !e.firstChild) return null; const t = e.firstChild; const n = t.nodeValue.length; const g = document.createRange();
  const box = (a, b) => { g.setStart(t, a); g.setEnd(t, b); const r = g.getBoundingClientRect(); return { l: r.left, r: r.right, w: r.width }; };
  return { text: t.nodeValue, chars: Array.from({ length: n }, (_, i) => box(i, i + 1)), whole: box(0, n), unicodeBidi: getComputedStyle(e).unicodeBidi }; }"""
LABELS_JS = "(s) => { const e = document.querySelector(s); return [e.getAttribute('aria-label'), e.getAttribute('data-annot-label')]; }"


def sec_count_cap(E):
    ids, ds, w = E.ids, E.ds, E.w
    ev = E.evidence.setdefault("countCap", {})
    wanted = (("c99", 99, "99"), ("c100", 100, "99+"), ("c250", 250, "99+"))
    for ctxlabel, culture, vp, kw, rtl in (("en-1440", None, DESKTOP, {}, False), ("he-1440", "he-IL", DESKTOP, {}, True)):
        c, p = E.login(K.WRITER, culture=culture or "en-US", viewport=vp, **kw)
        try:
            open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
            short = HE["marker"] if rtl else EN["marker"]
            for key, n, shown in wanted:
                row, date = ds.cells[key]
                sel = td_sel(row, date) + " .cal-notes-marker"
                g = p.evaluate(GLYPH_JS, sel)
                lab = p.evaluate(LABELS_JS, sel)
                ev[f"{ctxlabel}-{key}"] = {"shown": g and g["text"], "label": lab, "glyphLefts": g and [round(x["l"], 1) for x in g["chars"]], "unicodeBidi": g and g["unicodeBidi"]}
                E.check(g and g["text"] == shown, f"{ctxlabel} {key}: the marker shows {g and g['text']!r} for {n} notes (want {shown!r})")
                E.check(lab[1] == short.format(n=n) and (lab[0] or "").startswith(short.format(n=n) + ", "), f"{ctxlabel} {key}: the accessible name keeps the full count: {lab} (want it to start with {short.format(n=n)!r})")
                if g and len(g["chars"]) == 3:
                    nines, plus = g["chars"][1], g["chars"][2]
                    E.check(plus["l"] >= nines["r"] - TOL, f"{ctxlabel} {key}: the + is drawn left of the 9s (x {plus['l']:.1f} vs {nines['r']:.1f}): it reads '+99', not '99+'")
                    E.check(g["unicodeBidi"] == "plaintext", f"{ctxlabel} {key}: the marker's unicode-bidi is {g['unicodeBidi']!r} (want plaintext)")
            hrow, hdate = ds.cells["hdr1234"]
            hsel = th_sel(hdate) + " .cal-notes-marker"
            hg = p.evaluate(GLYPH_JS, hsel)
            hlab = p.evaluate(LABELS_JS, hsel)
            ev[f"{ctxlabel}-hdr1234"] = {"shown": hg and hg["text"], "label": hlab}
            E.check(hg and hg["text"] == "99+" and hlab[1] == short.format(n=1234), f"{ctxlabel}: the header marker for 1234 notes shows {hg and hg['text']!r}, label {hlab}")
            if hg and len(hg["chars"]) == 3:
                E.check(hg["chars"][2]["l"] >= hg["chars"][1]["r"] - TOL, f"{ctxlabel} header: the + is drawn left of the 9s")
            html = p.evaluate("async () => (await (await fetch(location.href, { credentials: 'same-origin', cache: 'no-store' })).text())")
            capped, bare = html.count(">99&#x2B;</button>"), html.count(">99</button>")
            ev[f"{ctxlabel}-bytes"] = {"capped8bytes": capped, "bare99": bare, "plusLiteral": html.count(">99+</button>")}
            E.check(capped == 3 and bare == 1, f"{ctxlabel}: the page carries {capped} capped markers as 99&#x2B; (want 3: the 100 and 250 slots and the 1234 header) and {bare} bare 99 (want 1)")
        finally:
            E.close(c, ctxlabel)
    # the month column on touch: the capped marker still fits and clears the +
    for ctxlabel, culture, rtl in (("en-412", None, False), ("he-412", "he-IL", True)):
        c, p = E.login(K.WRITER, culture=culture or "en-US", viewport=PHONE, **TOUCH)
        try:
            open_grid(p, K.shifts_url(ids, w.d(0), view="month"), rows=[ds.morning, ds.afternoon, ds.night])
            for key in ("c99", "c100", "c250"):
                row, date = ds.cells[key]
                rec = check_cell(E, p, key, row, date, f"count {ctxlabel} month", rtl, True, month=True)
                ev[f"{ctxlabel}-month-{key}"] = rec
                mk = rec.get("marker") or {}
                E.check(mk.get("w", 99) <= 20 + TOL and mk.get("scrollW", 0) <= mk.get("clientW", 99) + 1, f"count {ctxlabel} month {key}: the marker is {mk.get('w')}px wide, its text {mk.get('scrollW')} vs the box {mk.get('clientW')}")
        finally:
            E.close(c, ctxlabel)


# ------------------------------------------------------------------------------------------------------------------ F1: contrast
THEME_JS = "(m) => { localStorage.setItem('theme', m); document.documentElement.setAttribute('data-theme', m); }"


def header_carriers(E, page, date, label, ev):
    """The text carriers of one date-header band: their own colour pair's contrast (computed), against the 4.5:1 of WCAG 1.4.3."""
    h = hd(page, date)
    if not E.check(h["exists"] and h["band"], f"{label}: no header band on {date}"):
        return
    rec = {"cls": h["cls"].strip()}
    for kind in ("expand", "inherited", "draft"):
        v = h[kind]
        if not v:
            continue
        ratio = K.contrast(v["color"], v["bg"])
        rec[kind] = {"color": v["color"], "bg": v["bg"], "ratio": ratio}
        E.check(ratio >= 4.5, f"{label}: F1 - the header band's {kind} text is {v['color']} on {v['bg']}: {ratio}:1 (WCAG 1.4.3 wants 4.5)")
    ev[label] = rec


def sec_contrast(E):
    ids, ds, w = E.ids, E.ds, E.w
    ev = E.evidence.setdefault("contrast", {})
    c, p = E.login(K.WRITER, bypass_csp=True)
    try:
        for mode in ("light", "dark"):
            axe_nodes = {}
            for view, url, dates in (("week-all", ids.shifts(w.d(0)), (K.day_str(ds.d(1)), K.day_str(ds.d(5)))),
                                     ("week-geo-tab", ids.shifts(w.d(0), tab=ids.tab_geo), (K.day_str(ds.d(1)),)),
                                     ("week-current", ids.shifts(ds.ws.isoformat()), (K.day_str(ds.today), K.day_str(ds.past))),
                                     ("month", K.shifts_url(ids, w.d(0), view="month"), (K.day_str(ds.d(1)), K.day_str(ds.d(5))))):
                open_grid(p, url)
                p.evaluate(THEME_JS, mode)
                p.wait_for_function("(m) => document.documentElement.getAttribute('data-theme') === m", arg=mode)
                for date in dates:
                    header_carriers(E, p, date, f"{mode} {view} {date}", ev)
                if view == "month":
                    wk = [hd(p, d_)["cls"] for d_ in dates]
                    E.check(any("--weekend" in x for x in wk), f"{mode} month: none of the annotated headers {dates} is a weekend header: {wk}")
                if view == "week-geo-tab":
                    E.check(hd(p, dates[0])["inherited"] is not None, f"{mode} {view}: the Geo tab's header {dates[0]} shows no inherited line to measure")
                res = K.axe(p, ".excel-calendar", rules=["color-contrast"])
                nodes = [n for v in res["violations"] if v["id"] == "color-contrast" for n in v["nodes"]]
                on_annot = [n for n in nodes if "cal-annot" in n["target"] or "cal-annot" in n["html"] or "cal-notes-marker" in n["target"]]
                others = [n for n in nodes if n not in on_annot]
                axe_nodes[view] = {"annotation": [(n["target"], n["msg"][:100]) for n in on_annot], "others": len(others), "otherFirst": [(n["target"], n["msg"][:100]) for n in others[:2]]}
                E.check(not on_annot, f"{mode} {view}: axe color-contrast fails on {len(on_annot)} annotation node(s): {[(n['target'], n['msg'][:90]) for n in on_annot[:3]]}")
                if others:
                    E.finding(f"axe {mode} {view}: {len(others)} colour-contrast node(s) outside the annotation layer (pre-existing, e.g. the today header's day name): {[(n['target'][:60], n['msg'][:70]) for n in others[:2]]}")
            ev[f"axe-{mode}"] = axe_nodes
    finally:
        E.close(c, "contrast")


# ------------------------------------------------------------------------------------------------------------------ the pencil is inert until UI-03
STATE_JS = r"""() => { const vis = e => { const r = e.getBoundingClientRect(); const cs = getComputedStyle(e); return r.width > 0 && r.height > 0 && cs.visibility !== 'hidden' && cs.display !== 'none'; };
  const q = s => Array.from(document.querySelectorAll(s)).filter(vis).map(e => (e.id ? '#' + e.id : '') + '.' + (e.className + '').split(' ').filter(Boolean).slice(0, 2).join('.'));
  return { href: location.href, sheetOpen: !!document.querySelector('.bottom-sheet--open'), dialogs: q('[role="dialog"], dialog[open]'), sheets: q('.bottom-sheet, [class*="bottom-sheet"], [class*="sheet--open"], .sheet.is-open'), modals: q('.modal, .modal--fullscreen-wrapper.is-open, .feedback-modal'),
           popovers: q('.cal-annot-popover, .assignment-details, [class*="details-popover"]'), active: document.activeElement ? document.activeElement.tagName + '.' + (document.activeElement.className + '').split(' ')[0] : null,
           floating: Array.from(document.querySelectorAll('.cal-annot__edit--floating')).map(f => ({ hidden: f.hidden, display: getComputedStyle(f).display })) }; }"""
STATIC_RE = re.compile(r"\.(js|css|png|svg|woff2?|ico)(\?|$)")


def observe_click(page, do_click):
    """One click, with every request and every newly visible dialog / sheet / popover / modal recorded."""
    seen = []

    def handler(req):
        if not STATIC_RE.search(req.url) and "/Api/Telemetry" not in req.url:       # the app's own performance beacon fires on its own schedule: not an answer to the click
            seen.append((req.method, req.url.replace(ui.base(), "")[:120]))

    before = page.evaluate(STATE_JS)
    page.on("request", handler)
    try:
        do_click()
        page.evaluate(SETTLE_JS)
        page.wait_for_load_state("networkidle")
        page.evaluate(SETTLE_JS)
    finally:
        page.remove_listener("request", handler)
    after = page.evaluate(STATE_JS)
    new = {k: [x for x in after[k] if x not in before[k]] for k in ("dialogs", "sheets", "modals", "popovers")}
    if after["sheetOpen"] and not before["sheetOpen"]:
        new["sheets"].append("bottom-sheet--open")
    return {"requests": seen, "new": new, "hrefChanged": after["href"] != before["href"]}


def inert_click(E, page, label, do_click):
    """A click on an annotation control: the annotation layer must do nothing yet (UI-03) - nothing opens, nothing is requested, nothing navigates."""
    rec = observe_click(page, do_click)
    seen, new = rec["requests"], rec["new"]
    E.check(not seen, f"{label}: the click sent request(s) {seen}")
    E.check(not any(new.values()) and not rec["hrefChanged"], f"{label}: the click opened something: {new} (href changed {rec['hrefChanged']}); in Regular mode it bubbles to the cell's add-assignment flow")
    return rec


def sec_pencil_inert(E):
    ids, ds, w = E.ids, E.ds, E.w
    ev = E.evidence.setdefault("pencilInert", {})
    page = E.writer
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    mode = page.evaluate("() => ({ html: document.documentElement.getAttribute('data-calendar-modes'), checked: (document.querySelector('.cal-mode-selector__option[aria-checked=\"true\"]') || {}).textContent || null })")
    ev["mode"] = mode
    E.check(mode["html"] == "on" and (mode["checked"] or "").strip().lower().startswith("regular"), f"the page is not in Regular mode with the selector on: {mode}")
    row, date = ds.cells["long"]
    pencil = td_sel(row, date) + " .cal-annot__edit"
    # calibration (a detector that cannot see anything proves nothing): the + button of an EMPTY writable cell opens the add-assignment flow in the
    # same Regular mode; the probe must see it (nothing is saved: the flow is closed again)
    crow, cdate = ds.morning, K.day_str(ds.d(6))
    K.bring_into_view(page, crow, cdate)
    page.hover(td_sel(crow, cdate))
    opacity_is(page, td_sel(crow, cdate) + " .excel-calendar__add-btn", 0.5, 1.01)
    cal = observe_click(page, lambda: K.click_at(page, td_sel(crow, cdate) + " .excel-calendar__add-btn"))
    ev["calibration"] = cal
    E.check(any(cal["new"].values()) or bool(cal["requests"]), f"calibration: the + button of an empty writable cell opened nothing the probe can see ({cal}): the pencil check below would be blind")
    page.keyboard.press("Escape")
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])        # a clean page again, whatever the flow left open
    ev["cellPencil"] = inert_click(E, page, "the cell pencil", lambda: K.click_at(page, pencil))
    # the shared floating pencil: nothing shows it before UI-03; a hover over an empty writable cell must not either
    erow, edate = ds.morning, K.day_str(ds.d(6))
    K.bring_into_view(page, erow, edate)
    page.hover(td_sel(erow, edate))
    page.evaluate(SETTLE_JS)
    st = page.evaluate(STATE_JS)
    ev["floatingAfterHover"] = st["floating"]
    E.check(len(st["floating"]) == 1 and st["floating"][0]["hidden"] and st["floating"][0]["display"] == "none", f"hovering an empty writable cell shows the shared pencil: {st['floating']}")
    ev["floatingClick"] = inert_click(E, page, "the shared pencil (a synthetic click on the hidden button)", lambda: page.evaluate("() => document.querySelector('.cal-annot__edit--floating').click()"))
    # the chip's context indicator, in the current week
    open_grid(page, ids.shifts(ds.ws.isoformat()), rows=[ds.morning])
    prow, pdate = ds.cells["slot_past"]
    ctx = td_sel(prow, pdate) + " .excel-calendar__assignment .cal-ctx-ind:not([hidden])"
    E.check(page.locator(ctx).count() == 1, f"the current week's annotated chip has {page.locator(ctx).count()} visible context indicator(s) (want 1)")
    ev["ctxIndicator"] = inert_click(E, page, "the chip's context indicator", lambda: K.click_at(page, ctx))
    # the same on a phone (touch): the cell's tap handler (calendar-bottom-sheet.js, a capture-phase listener on the document) opens the cell's bottom
    # sheet for any tap inside the cell - the annotation controls must not do that (A-review Minor: the pencil "bubbles" to the add-assignment flow)
    c, p = E.login(K.WRITER, viewport=PHONE, **TOUCH)
    try:
        open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
        crow, cdate = ds.morning, K.day_str(ds.d(6))
        K.bring_into_view(p, crow, cdate)
        cal = observe_click(p, lambda: K.click_at(p, td_sel(crow, cdate), touch=True))
        ev["touchCalibration"] = cal
        E.check(any(cal["new"].values()) or bool(cal["requests"]), f"touch calibration: a tap on an empty writable cell opened nothing the probe can see ({cal}): the checks below would be blind")
        open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
        ev["touchCellPencil"] = inert_click(E, p, "the cell pencil (tap, phone)", lambda: K.click_at(p, pencil, touch=True))
        open_grid(p, ids.shifts(ds.ws.isoformat()), rows=[ds.morning])
        # the chip's context indicator: a tap on a chip opens the cell's sheet in the base grid (chips have no own handler here), so the indicator inherits that: recorded, not asserted
        ev["touchCtxIndicator"] = observe_click(p, lambda: K.click_at(p, ctx, touch=True))
        E.notes.append("a tap on the chip's context indicator opens the cell's bottom sheet on a phone (as a tap on the chip does in the base grid): recorded, not asserted")
    finally:
        E.close(c, "pencil inert touch")


# ------------------------------------------------------------------------------------------------------------------ the run
SECTIONS = (("header-empty-band", sec_header_empty_band), ("header-height", sec_header_height), ("cell-controls", sec_cell_controls), ("crowded-cell", sec_crowded),
            ("names", sec_names), ("count-cap", sec_count_cap), ("contrast", sec_contrast), ("pencil-inert", sec_pencil_inert), ("today-header", sec_today_header))


def run(ctx):
    only = None
    raw = ctx.args.get("sections")
    if raw:
        only = {s.strip() for s in raw.split(",") if s.strip()}

    def tracked(fn):
        def inner(E):
            del UNNAMED[:]
            try:
                fn(E)
            finally:
                if UNNAMED:
                    E.check(False, f"F9: on {len(UNNAMED)} page(s) the annotation controls never got a composed name (no data-annot-name after 4 s), first {UNNAMED[0]}")
        return inner

    def body(E):
        for name, fn in SECTIONS:
            if only is None or name in only:
                E.run_section(name, tracked(fn))

    E = K.run_with_dataset(ctx, LABEL, body, test_file=__file__, extra=K.build_fx)
    E.evidence["cases"] = {k: v["result"] for k, v in E.cases.items()}
    E.evidence["findings"] = E.findings
    E.evidence["notes"] = E.notes
    E.evidence["problems"] = E.problems
    ctx.save("evidence", E.evidence)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    assert not E.problems, (f"{len(E.problems)} problem(s) on build {sha} (cases: " + ", ".join(f"{c}={v['result']}" for c, v in E.cases.items()) + "):\n  - "
                            + "\n  - ".join(E.problems[:120]))
    return {"build": sha, "cases": {c: v["result"] for c, v in E.cases.items()}, "findings": E.findings, "notes": E.notes}
