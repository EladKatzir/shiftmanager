"""UI-02 phase B (rendering): the server-rendered annotation layer of the calendar grids, in a real browser.

UI-02 = previews, note markers, inherited levels and the standalone ``GET /Api/Calendar/Annotations/CellFragment`` (the popover, print, axe and the
dimming are in ``test_ui02_interaction.py``).  Opt-in (``DEFAULT = False``): it flips ``FF_CALENDAR_ANNOTATIONS`` through the Owner page, writes annotations
through the app's own endpoints (``ui02_kit.Dataset``: the writer, then a reader's note) and removes every row it created (the DB digest of the touched
tables is compared before / after; the switch and the personas' ``PreferredLanguage`` are put back and asserted).

    python tests\\e2e\\notes-excel\\run_e2e.py --lane 1 --only "ui02*"          # both files;   --only test_ui02_rendering for this one

Cases (each is recorded and the run goes on; ``findings`` are app defects found, reported in the result but not failing the run):
  served-assets, structure-en-1440, previews-geometry-en-1440, tabs-levels, chip-indicators, cell-fragment, other-calendars, reader, rtl-he-1440,
  mobile-412-coarse, month-view, views-768-2weeks, row-heights, switch-off (the five pages with the stored rows still in the DB).
RED expectation on the build before UI-02 (f44e733): every switch-on case fails (no ``.cal-annot`` markup, no expand script, CellFragment answers 404);
``switch-off`` passes there too - it shows today's behaviour.  Fix round 1 (build 0da4d64, the UI-02-FX app fixes): the findings of the first run are
hard assertions (the date header is as high with the switch on as off, the controls of one cell do not intrude into each other, the month marker keeps
clear of the ``+``, a cleared-only slot's fragment is empty, the names carry the row and the day); on the build before the fixes (e5ff956) ``row-heights``
and the F2 / F5 / names checks fail.  ``row-heights`` and ``switch-off`` also pass on f44e733 for the parts that do not depend on the layer.
"""
import json
import re
import urllib.error
import urllib.request

import ui
import ui02_kit as K

NAME = "UI-02 phase B rendering (previews, markers, inherited levels, CellFragment)"
TAGS = ("ui-02", "rendering", "annotations", "browser")
DEFAULT = False

DESKTOP = {"width": 1440, "height": 900}
PHONE = {"width": 412, "height": 915}
LABEL = "ui02r"
FORBIDDEN_OFF = ("cal-annot", "cal-notes-marker", "data-annotations-enabled", "data-annotation-scope", "calendar-annotation-expand.js", "cal-ctx-ind")


# ------------------------------------------------------------------------------------------------------------------ helpers
def served(path):
    """-> (status, text) of a static file, anonymous."""
    try:
        with urllib.request.urlopen(ui.base() + path, timeout=20) as r:
            return r.status, r.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as ex:
        return ex.code, ""


def open_grid(page, url, rows=()):
    ui.goto(page, url)
    page.wait_for_selector(".excel-calendar")
    for r in rows:
        ui.reveal_row(page, r)
    K.wait_named(page)


def cell(page, row, date, header=False):
    return page.evaluate(K.CELL_JS, [row, date, header or row is None])


def grid(page):
    return page.evaluate(K.GRID_JS)


RATE_LIMITED = []          # (url, waited seconds): /Api/Calendar answers 429 above 60 requests a minute; the dataset build and the earlier cases count


def jget(page, url):
    """GET through the page's session.  A 429 (the app's rate limiter) is waited out - Retry-After when the server sends one, else 5 s - and asked again
    (at most 14 times); every wait is recorded in ``RATE_LIMITED``.  Any other status is the answer."""
    for _ in range(14):
        r = page.evaluate(K.FETCH_JS, [url])
        if r["status"] != 429:
            break
        wait = int(r["retryAfter"]) if (r.get("retryAfter") or "").isdigit() else 5
        RATE_LIMITED.append((url.split("?")[0][-40:], wait))
        page.wait_for_timeout(wait * 1000)
    try:
        r["json"] = json.loads(r["text"])
    except ValueError:
        r["json"] = None
    return r


def frag_url(scope, kind, date, target, extra=""):
    return f"/Api/Calendar/Annotations/CellFragment?scope={scope}&kind={kind}&date={date}&target={target}{extra}"


def cell_url(scope, kind, date, target):
    return f"/Api/Calendar/Annotations/Cell?scope={scope}&kind={kind}&date={date}&target={target}"


def strip_anchor(html):
    """Fragment html -> comparable text: the data-anchor-* attributes are dropped (a grid carries them on the row), whitespace squeezed."""
    return K.norm_html(re.sub(r'\sdata-anchor-(?:kind|target|writable)="[^"]*"', "", html or ""))


# ------------------------------------------------------------------------------------------------------------------ cases
def sec_served(E):
    s_css, css = served("/css/calendar-annotations.css")
    s_js, js = served("/js/calendar-annotation-expand.js")
    E.evidence["served"] = {"css": {"status": s_css, "bytes": len(css)}, "js": {"status": s_js, "bytes": len(js)}}
    E.check(s_css == 200 and all(t in css for t in (".cal-annot", ".cal-notes-marker", ".cal-annot-popover")),
            f"/css/calendar-annotations.css answered {s_css} and lacks the UI-02 rules (.cal-annot / .cal-notes-marker / .cal-annot-popover)")
    E.check(s_js == 200 and "CalendarAnnotationExpand" in js, f"/js/calendar-annotation-expand.js answered {s_js}, has CalendarAnnotationExpand: {'CalendarAnnotationExpand' in js}")


def sec_structure(E):
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    g = grid(page)
    E.evidence["structure"] = {k: g[k] for k in ("root", "calAnnot", "markers", "pencils", "expands", "inherited", "floating", "cssLinks", "jsSrcs", "cells")}
    root = g["root"]
    E.check(g["hasRootAttr"], "the grid root has no bare data-annotations-enabled with the switch on")
    E.check(root.get("data-annotation-scope") == f"shifts:{ids.mol}:{ids.jt}" and root.get("data-annotation-calendar") == f"shifts:{ids.mol}:{ids.jt}"
            and root.get("data-annotation-tab") == "", f"root scope / calendar / tab attributes are {root}")
    t = E.today
    E.check(root.get("data-annotation-write-from") == "2000-01-01" and root.get("data-annotation-write-to") == f"{t.year + 2}-{t.month:02d}-{t.day:02d}",
            f"write window on the root is {root.get('data-annotation-write-from')}..{root.get('data-annotation-write-to')} (want 2000-01-01..today+2y, N3)")
    fl = g["floating"]
    E.check(len(fl) == 1 and fl[0]["hidden"] and fl[0]["afterTable"] and fl[0]["parentIsRoot"] and fl[0]["type"] == "button" and fl[0]["label"] == "Edit free text",
            f"want exactly one hidden shared pencil directly after </table> named 'Edit free text', got {fl}")
    by_id = {r["id"]: r for r in g["rows"]}
    for st in (ids.st_morning, ids.st_afternoon, ids.st_night):
        r = by_id.get(f"shift-{st}")
        E.check(r and r["kind"] == "slot" and r["target"] == str(st) and r["writable"] == "true", f"row shift-{st} anchor attributes are {r}")
    lg, hd, sh = cell(page, *ds.cells["long"]), cell(page, *ds.cells["hdr"]), cell(page, *ds.cells["short"])
    E.evidence["cellLong"], E.evidence["cellHeader"], E.evidence["cellShort"] = lg, hd, sh
    if E.check(lg["exists"] and lg["band"] is not None, "the annotated slot cell has no .cal-annot container"):
        b = lg["band"]
        E.check(b["cls"] == "cal-annot" and b["version"] == "1" and b["kind"] is None,
                f"cell container class / version / data-anchor-kind are {b['cls']!r} / {b['version']!r} / {b['kind']!r} (grid cells omit data-anchor-*, version is the stored one)")
        E.check(lg["text"] and 0 < len(lg["text"]["text"]) <= 200 and lg["text"]["text"].startswith("alpha001 alpha002"),
                f"the preview of the 1000-character text is {len(lg['text']['text']) if lg['text'] else None} characters (want 1..200, the start of the text)")
        E.check(lg["marker"] and lg["marker"]["text"] == "1" and (lg["marker"]["label"] or "").startswith("Notes: 1, "), f"marker is {lg['marker'] and (lg['marker']['text'], lg['marker']['label'])} (the name starts with the short label, then the row and the day)")
        E.check(lg["expand"] and lg["expand"]["shown"] and (lg["expand"]["label"] or "").startswith("Show full text, "), f"expand of a text longer than its preview: {lg['expand']}")
        E.check(lg["pencil"] and (lg["pencil"]["label"] or "").startswith("Edit free text, "), f"a writer's annotated cell has a pencil named 'Edit free text, <row>, <day>': {lg['pencil']}")
    E.check(sh["band"] is not None and sh["expand"] and sh["expand"]["hidden"] and sh["expand"]["label"] is None,
            f"a short text keeps the expand hidden and unnamed: {sh['expand']}")
    hb = hd["band"]
    E.check(hb and hb["cls"] == "cal-annot cal-annot--header" and hb["kind"] == "header" and hb["target"] == "0" and hb["writable"] == "true" and hb["version"] == "1",
            f"header container is {hb and {k: hb[k] for k in ('cls', 'kind', 'target', 'writable', 'version')}}")
    E.check(hd["marker"] and (hd["marker"]["label"] or "").startswith("Notes: 1, ") and hd["expand"] and (hd["expand"]["label"] or "").startswith("Show full text, ")
            and hd["text"] and hd["text"]["ariaHidden"] == "true" and K.HEADER_TEXT in hd["text"]["text"],
            f"the header band needs marker + named expand + aria-hidden preview: {hd['marker']}, {hd['expand']}, {hd['text'] and hd['text']['ariaHidden']}")
    hc = cell(page, *ds.cells["hdr_cleared"])
    E.check(hc["band"] and hc["band"]["version"] == "2" and hc["pencil"], f"N1: header with only a cleared Free Text has container version {hc['band'] and hc['band']['version']!r} (want '2') and a pencil")
    eh = cell(page, None, K.day_str(ds.d(6)), header=True)
    E.check(eh["band"] and eh["band"]["version"] == "0" and eh["pencil"] and eh["marker"] is None and eh["expand"] is None,
            f"a writer's untouched header has an empty container (v0) with its own pencil: {eh['band'] and eh['band']['version']}, {eh['pencil']}")
    ec = cell(page, ds.morning, K.day_str(ds.d(6)))
    E.check(ec["band"] is None and ec["pencil"] is None, f"I-2: an empty writable cell has no container and no per-cell pencil: {ec['band']}")
    cl = cell(page, *ds.cells["cleared"])
    E.check(cl["band"] is None, f"a cleared-only slot draws no container in the grid, got {cl['band'] and cl['band']['html']!r}")
    ht = cell(page, *ds.cells["html"])
    E.evidence["cellHtml"] = ht
    E.check(ht["text"] and "<b>bold</b>" in ht["text"]["text"] and ht["text"]["childElements"] == 0 and ht["bTags"] == 0 and not ht["xss"],
            f"HTML in a Free Text must be literal text: {ht['text'] and ht['text']['text'][:60]!r}, injected elements {ht['bTags']}, script ran {ht['xss']}")
    E.check(g["pencils"] == g["calAnnot"] + 1, f"I-2: {g['pencils']} pencils vs {g['calAnnot']} containers (+1 shared floating one): a writable empty cell must not carry one")
    E.check(len(g["cssLinks"]) == 1 and "?v=" in g["cssLinks"][0] and len(g["jsSrcs"]) == 1 and "?v=" in g["jsSrcs"][0],
            f"stylesheet / script must be linked once each with a ?v= token: {g['cssLinks']} {g['jsSrcs']}")
    in_head = page.evaluate("() => !!document.head.querySelector('link[href*=\"calendar-annotations.css\"]')")
    E.check(in_head, "the annotations stylesheet is not linked from <head> (UI-02 moved it to the page's Styles section)")


def sec_previews(E):
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    page.mouse.move(1, 1)                    # no hover left over from the case before: the rest state is what is read
    page.evaluate("() => { if (document.activeElement && document.activeElement !== document.body) document.activeElement.blur(); }")
    cells = {k: cell(page, *ds.cells[k]) for k in ("long", "short", "mid", "html", "lines", "mixed", "token", "he", "cleared")}
    E.evidence["previewCells"] = {k: {"text": v.get("text"), "expand": v.get("expand"), "rect": v.get("rect")} for k, v in cells.items()}
    for k in ("long", "short", "mid", "lines", "mixed", "token", "he"):
        t = cells[k]["text"]
        if not E.check(t is not None, f"{k} has no .cal-annot__text"):
            continue
        E.check(t["h"] <= 2 * t["lineHeight"] + 1 and t["clamp"] == "2", f"{k} text is {t['h']}px high with line-clamp {t['clamp']!r}: more than the 2-line clamp ({2 * t['lineHeight']}px)")
        tr, cr = t["rect"], cells[k]["rect"]
        E.check(tr["l"] >= cr["l"] - 0.5 and tr["r"] <= cr["r"] + 0.5, f"{k} text [{tr['l']:.0f},{tr['r']:.0f}] leaves its cell [{cr['l']:.0f},{cr['r']:.0f}]")
    for k in ("long", "mid", "lines", "mixed", "token"):
        e = cells[k]["expand"]
        E.check(e and e["shown"] and (e["label"] or "").startswith("Show full text, ") and e["haspopup"] == "dialog", f"{k} overflows its clamp but its expand is {e}")
    for k in ("short", "he"):
        e = cells[k]["expand"]
        E.check(e and not e["shown"], f"{k} fits two lines but its expand is shown: {e}")
    widths = [cells[k]["rect"]["w"] for k in ("long", "short", "mid", "lines", "token")]
    E.check(max(widths) - min(widths) <= 1.5, f"day-column widths differ with the content: {widths}")
    for k in ("long", "lines", "token"):
        E.check(cells[k]["rect"]["h"] <= cells["short"]["rect"]["h"] + 90, f"{k} cell is {cells[k]['rect']['h']:.0f}px high vs {cells['short']['rect']['h']:.0f}px for the short one: the clamp must bound it")
    E.check(cells["lines"]["text"] and cells["lines"]["text"]["text"].startswith("line 1") and len(cells["lines"]["text"]["text"]) <= 200,
            f"the 30-line text's preview is {cells['lines']['text'] and len(cells['lines']['text']['text'])} characters (want 1..200, starting 'line 1')")
    ws_mode = page.evaluate("(s) => { const e = document.querySelector(s); return e ? getComputedStyle(e).whiteSpace : null; }",
                            f'.excel-calendar__cell[data-row-id="{ds.morning}"][data-date="{ds.cells["lines"][1]}"] .cal-annot__text')
    E.check(ws_mode == "pre-line", f"the preview keeps line breaks through CSS (white-space {ws_mode!r}, want pre-line), never through markup")
    E.check("\U0001F600" in (cells["lines"]["text"] or {"text": ""})["text"], "the emoji of the 30-line text is missing from the preview")
    he_dir = page.evaluate("(s) => { const e = document.querySelector(s); return e ? getComputedStyle(e).direction : null; }",
                           f'.excel-calendar__cell[data-row-id="{ds.morning}"][data-date="{ds.cells["he"][1]}"] .cal-annot__text')
    E.check(he_dir == "rtl", f"a Hebrew-first text on an English page resolves to direction {he_dir!r} (want rtl: <bdi> isolates with dir=auto)")
    lg = cells["long"]
    # the per-cell pencil of a FINE pointer rests at opacity 0 (it shows on hover / keyboard focus only: R131 rests on that) - every annotated cell
    # of the week, read with the pointer parked and nothing focused.  The hover below is this check's own control: the same read gives > 0.5 there.
    rest = {k: (v.get("pencil") or {}).get("opacity") for k, v in cells.items() if v.get("pencil")}
    E.evidence["cellPencilRestOpacity"] = rest
    E.check(len(rest) >= 5, f"only {len(rest)} annotated cells of the week have a pencil to read at rest: {rest}")
    E.check(all(o == 0 for o in rest.values()), f"fine pointer: a cell pencil must rest at opacity 0 (hover / focus only), measured {rest}")
    rects = {n: (lg[n] or {}).get("rect") for n in ("marker", "expand", "pencil")}
    for n, r in rects.items():
        if r:
            cr = lg["rect"]
            E.check(r["l"] >= cr["l"] - 0.5 and r["r"] <= cr["r"] + 0.5 and r["t"] >= cr["t"] - 0.5 and r["b"] <= cr["b"] + 0.5, f"the {n} leaves its cell: {r} vs {cr}")
    E.check(not K.rects_overlap(rects["marker"], rects["expand"]) and not K.rects_overlap(rects["expand"], rects["pencil"]) and not K.rects_overlap(rects["marker"], rects["pencil"]),
            f"marker / expand / pencil overlap each other: {rects}")
    td = f'.excel-calendar__cell[data-row-id="{ds.morning}"][data-date="{ds.cells["long"][1]}"]'
    page.hover(td)
    page.wait_for_function("(s) => { const td = document.querySelector(s); const b = td && td.querySelector('.excel-calendar__add-btn'); return !b || parseFloat(getComputedStyle(b).opacity) > 0.5; }", arg=td)
    hv = cell(page, *ds.cells["long"])
    E.evidence["longHovered"] = {"plus": hv["plus"], "marker": hv["marker"], "pencil": hv["pencil"]}
    if hv["plus"] and hv["marker"]:
        E.check(not K.rects_overlap(hv["plus"]["rect"], hv["marker"]["rect"]), f"the + button overlaps the notes marker: {hv['plus']['rect']} vs {hv['marker']['rect']}")
        E.check(hv["plus"]["top"] == "self" and hv["marker"]["top"] == "self", f"elementFromPoint: + -> {hv['plus']['top']}, marker -> {hv['marker']['top']}")
    E.check(hv["pencil"] and hv["pencil"]["opacity"] > 0.5, f"the pencil is not shown on cell hover (opacity {hv['pencil'] and hv['pencil']['opacity']})")
    inh, ex = lg.get("inherited"), (lg.get("expand") or {}).get("rect")
    if E.check(inh is not None and ex is not None, f"the heavy cell has no inherited line / expand to compare: {inh}, {ex}"):
        ov = K.overlap_px(inh["rect"], ex)
        gap = inh["rect"]["l"] - ex["r"]
        E.evidence["f2"] = {"inherited": inh["rect"], "expand": ex, "intrusionPx": round(ov, 2), "gapPx": round(gap, 2)}
        E.check(ov <= 0.5 and gap >= 2 - 0.5,
                f"F2: on a cell that has both an inherited-levels line and an expand button (desktop, week) the expand button [{ex['l']:.1f},{ex['t']:.1f},{ex['r']:.1f},{ex['b']:.1f}] "
                f"intrudes {ov:.1f}px into the inherited line [{inh['rect']['l']:.1f},{inh['rect']['t']:.1f},{inh['rect']['r']:.1f},{inh['rect']['b']:.1f}] (gap {gap:.1f}px, want >= 2)")
    E.evidence["screenshotWeek"] = ui.shot(page, "ui02_week_en_1440")


def sec_tabs(E):
    ids, ds, w, page, fx = E.ids, E.ds, E.w, E.writer, E.fx
    date = ds.cells["long"][1]
    # On a tab: the calendar level ("All") is the inherited line; the tab's own text is the preview and the tab's own note is the marker.
    open_grid(page, ids.shifts(w.d(0), tab=ids.tab_geo), rows=[ds.morning])
    g = grid(page)
    E.check(g["root"].get("data-annotation-tab") == str(ids.tab_geo) and g["root"].get("data-annotation-scope") == f"shifts:{ids.mol}:{ids.jt}:tab{ids.tab_geo}"
            and g["root"].get("data-annotation-calendar") == f"shifts:{ids.mol}:{ids.jt}", f"Geo tab root attributes are {g['root']}")
    c = cell(page, ds.morning, date)
    E.evidence["cellOnGeo"] = c
    if E.check(c["band"] is not None, "the Geo tab shows no container on the day it has text for"):
        E.check(c["text"] and c["text"]["text"] == "Geo only text", f"on the Geo tab the preview is the tab's own text: {c['text'] and c['text']['text']!r}")
        E.check(c["marker"] and c["marker"]["text"] == "1", f"the tab's own note count is the marker: {c['marker']}")
        i = c["inherited"]
        E.check(i and i["text"].startswith("All: alpha001") and (i["notesLabel"] or "") == "from All" and len(i["dots"]) == 1 and i["dots"][0]["style"] is None,
                f"on a tab the calendar level is one 'All: ...' line with 'from All' (no dot colour): {i and {k: i[k] for k in ('text', 'notesLabel', 'dots')}}")
        E.check(i and i["overflowHidden"] and i["nowrap"] and i["h"] < 20, f"the inherited line must be ONE clipped line: {i and (i['h'], i['nowrap'], i['overflowHidden'])}")
    # On All: the tab levels are the inherited line, with the stored dot colour; the note on a tab is 'from tabs (1)'
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning])
    c = cell(page, ds.morning, date)
    i = c["inherited"]
    E.evidence["cellOnAll"] = c
    if E.check(i is not None, "the All view shows no inherited-levels line for a cell with tab text"):
        t = i["text"]
        names = {"geo": "Geo", "col": fx.tabs["col"]["nameEn"], "nocol": fx.tabs["nocol"]["nameEn"]}
        E.check(f"Geo: Geo only text" in t and f"{names['col']}: Col only text" in t and f"{names['nocol']}: No colour text" in t, f"inherited line lists the three tab levels: {t!r}")
        styles = [d["style"] for d in i["dots"]]
        E.check(styles.count("background:#e11d48") == 1 and styles.count(None) == len(styles) - 1 and len(styles) == 3, f"dots: the coloured tab has background:#e11d48, the others no style: {styles}")
        E.check((i["notesLabel"] or "") == "from tabs (1)", f"the tab note shows as {i['notesLabel']!r} (want 'from tabs (1)')")
    gone = cell(page, *ds.cells["gone"])
    gi = gone["inherited"]
    E.check(gi and "(removed tab)" in gi["text"] and "Gone tab text" in gi["text"] and fx.tabs["gone"]["nameEn"] in gi["text"],
            f"a deleted tab's level keeps its name and says so: {gi and gi['text']!r}")
    E.check(gi and all(d["style"] is None for d in gi["dots"]), f"a removed tab has no dot colour: {gi and gi['dots']}")
    E.check(gone["text"] is None and gone["marker"] is None, "a cell with only a tab's text has no own text / marker on the All view")


def sec_chips(E):
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    # By Shift: the chip links to the person's day (anchor person-day of Dana). Current week: annotated on the past day, not on the quiet day.
    ws = ds.past_ws.isoformat()              # the week of the past day (= the current week, except on a Sunday)
    open_grid(page, ids.shifts(ws, mode="shift"), rows=[ds.morning])
    past, quiet = cell(page, ds.morning, K.day_str(ds.past)), cell(page, ds.morning, K.day_str(ds.quiet))
    E.evidence["chipsByShift"] = {"past": past["ctx"], "quiet": quiet["ctx"]}
    E.check(past["chipCount"] >= 1 and len(past["ctx"]) == 1 and not past["ctx"][0]["hidden"] and past["ctx"][0]["chipIsShift"],
            f"By Shift: the chip of a person whose day is annotated must show its indicator: {past['ctx']}")
    E.check(quiet["chipCount"] >= 1 and len(quiet["ctx"]) == 1 and quiet["ctx"][0]["hidden"], f"By Shift: a chip whose person-day is not annotated keeps its indicator hidden: {quiet['ctx']}")
    # By Person: the chip links to the shift slot (anchor slot of MORNING that day): annotated past, not annotated quiet.
    open_grid(page, ids.shifts(ws, mode="user"), rows=[ds.dana])
    past, quiet = cell(page, ds.dana, K.day_str(ds.past)), cell(page, ds.dana, K.day_str(ds.quiet))
    E.evidence["chipsByPerson"] = {"past": past["ctx"], "quiet": quiet["ctx"]}
    E.check(len(past["ctx"]) == 1 and not past["ctx"][0]["hidden"] and past["ctx"][0]["shown"] and past["ctx"][0]["rect"]["w"] >= 14,
            f"By Person: the chip of an annotated shift slot must show its indicator (visible, >= 14px): {past['ctx']}")
    E.check(len(quiet["ctx"]) == 1 and quiet["ctx"][0]["hidden"], f"By Person: a chip whose slot is not annotated keeps its indicator hidden: {quiet['ctx']}")
    lab = past["ctx"][0]["label"] if past["ctx"] else None
    E.check((lab or "").startswith("Has notes or text for this day or shift, "), f"the indicator's accessible name is {lab!r} (the short label, then the row and the day)")
    # the indicator sits inside the chip
    ctx_in_chip = page.evaluate("""([row, date]) => { const td = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]');
        const chip = td && td.querySelector('.excel-calendar__assignment'); const ind = chip && chip.querySelector('.cal-ctx-ind:not([hidden])');
        if (!chip || !ind) return null; const a = chip.getBoundingClientRect(), b = ind.getBoundingClientRect();
        return { inside: b.left >= a.left - 1 && b.right <= a.right + 1 && b.top >= a.top - 1 && b.bottom <= a.bottom + 1, chip: [a.left, a.top, a.right, a.bottom], ind: [b.left, b.top, b.right, b.bottom] }; }""",
                                [ds.dana, K.day_str(ds.past)])
    E.check(ctx_in_chip and ctx_in_chip["inside"], f"the indicator must sit inside its chip: {ctx_in_chip}")
    # Chores and duties never carry the indicator
    # (the clean test window has no chores / duties: the weeks of the DB snapshot that do (Chores: 2026-10-04 has chores on the 9th; On-Call:
    # 2026-07-19 has an on-duty on the 24th) are used, so the check looks at real chips - an empty page proves nothing)
    for url, name in ((f"/Calendar/Chores?MoleculeId={ids.mol}&Start=2026-10-04", "Chores"), (f"/Calendar/OnCall?AreaId={ids.area}&Start=2026-07-19", "On-Call")):
        open_grid(page, url)
        g = grid(page)
        E.evidence[f"noCtx{name}"] = {"chips": g["assignmentChips"], "ctxShown": g["ctxShown"], "ctxTotal": g["ctxTotal"]}
        E.check(g["assignmentChips"] > 0, f"{name}: the week {url[-10:]} shows no chip at all, so 'no indicator' would prove nothing (needs the snapshot's chores / duties)")
        E.check(g["ctxShown"] == 0 and g["ctxTotal"] == 0, f"{name}: {g['ctxShown']} chip indicator(s) shown, {g['ctxTotal']} in the DOM, on {g['assignmentChips']} chips (never on chores / duties)")


def sec_fragment(E):
    ids, ds, w, page, fx = E.ids, E.ds, E.w, E.writer, E.fx
    sc = fx.scopes
    open_grid(page, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    out = {}
    cases = (("long", sc["all"], "slot", ids.st_morning, ds.cells["long"], False), ("short", sc["all"], "slot", ids.st_morning, ds.cells["short"], False),
             ("html", sc["all"], "slot", ids.st_night, ds.cells["html"], False), ("hdr", sc["all"], "header", 0, ds.cells["hdr"], True),
             ("cleared", sc["all"], "slot", ids.st_afternoon, ds.cells["cleared"], False), ("hdr_cleared", sc["all"], "header", 0, ds.cells["hdr_cleared"], True))
    for key, scope, kind, target, (row, date), is_header in cases:
        fr = jget(page, frag_url(scope, kind, date, target))
        cl = jget(page, cell_url(scope, kind, date, target))
        c = cell(page, row, date, header=is_header)
        out[key] = {"fragment": {"status": fr["status"], "keys": sorted((fr["json"] or {}).keys()) if isinstance(fr["json"], dict) else None},
                    "cell": {"status": cl["status"]}, "gridVersion": c["band"] and c["band"]["version"]}
        if not E.check(fr["status"] == 200 and isinstance(fr["json"], dict), f"{key}: CellFragment answered {fr['status']} {fr['text'][:80]!r}"):
            continue
        j = fr["json"]
        E.check(sorted(j.keys()) == ["html", "indicators", "version"] and isinstance(j["version"], int) and isinstance(j["html"], str) and isinstance(j["indicators"], list),
                f"{key}: fragment shape is {sorted(j.keys())}")
        E.check("application/json" in fr["ctype"], f"{key}: fragment content type {fr['ctype']!r}")
        cell_version = ((cl["json"] or {}).get("freeText") or {}).get("version")
        grid_version = int(c["band"]["version"]) if c["band"] else None
        out[key]["versions"] = {"fragment": j["version"], "cell": cell_version, "grid": grid_version}
        if key == "cleared":
            # UI-02-FX F3: a cleared-only slot is drawn by no grid render, and the fragment says the same - empty html, the cleared row's stored version
            E.check(j["version"] == 2 and j["html"].strip() == "" and grid_version is None,
                    f"{key}: fragment version {j['version']}, html {len(j['html'])} chars, grid container version {grid_version} (want 2, an empty html, no grid container)")
            continue
        E.check(grid_version == j["version"] and (cell_version is None or cell_version == j["version"]),
                f"{key}: versions differ - grid data-annot-v {grid_version}, fragment {j['version']}, GET Cell {cell_version}")
        if c["band"]:
            cmp_ = page.evaluate(K.COMPARE_JS, [row, date, is_header, j["html"]])
            E.check(cmp_["grid"] is not None and cmp_["grid"] == cmp_["frag"],
                    f"{key}: the fragment's markup differs from the grid's container (after dropping data-anchor-*, the script-added aria-haspopup / expand name):\n   grid {str(cmp_['grid'])[:260]!r}\n   frag {str(cmp_['frag'])[:260]!r}")
            E.check(('data-anchor-kind="' + kind + '"') in j["html"] and f'data-anchor-target="{target}"' in j["html"] and 'data-anchor-writable="true"' in j["html"],
                    f"{key}: a fragment must carry all four anchor attributes: {j['html'][:160]!r}")
            if key in ("long", "hdr"):
                E.check('aria-label="Show full text"' in j["html"], f"{key}: the server must name the expand of a text with more than the preview shows (fragment): {j['html'][:200]!r}")
    # F3 (review rr1, coverage): a slot NOBODY ever wrote, as the writer - no layer in the grid, so an empty html with version 0 (the cleared slot above
    # answers version 2: the two differ, which is what shows the read is not vacuous); the same writer's untouched HEADER is drawn (the pencil-only
    # container); a READER's untouched header is not drawn at all, in the grid and in the fragment
    never_row, never_date = ds.morning, K.day_str(ds.d(6))
    nv = jget(page, frag_url(sc["all"], "slot", never_date, ids.st_morning))
    nc = cell(page, never_row, never_date)
    out["never_written"] = {"status": nv["status"], "json": nv["json"], "gridContainer": nc["band"] is not None}
    E.check(nv["status"] == 200 and isinstance(nv["json"], dict) and sorted(nv["json"].keys()) == ["html", "indicators", "version"],
            f"F3 never-written slot: CellFragment answered {nv['status']} {nv['text'][:100]!r}")
    if isinstance(nv["json"], dict):
        E.check(nv["json"].get("version") == 0 and (nv["json"].get("html") or "").strip() == "" and nc["band"] is None,
                f"F3 never-written slot: version {nv['json'].get('version')}, html {len(nv['json'].get('html') or '')} chars, grid container {nc['band'] is not None} (want 0, an empty html, no container)")
        E.check(nv["json"].get("version") != (out.get("cleared", {}).get("versions") or {}).get("fragment"),
                f"F3: the never-written slot and the cleared slot answer the same version ({nv['json'].get('version')}): the two reads cannot be told apart")
    wh = jget(page, frag_url(sc["all"], "header", never_date, 0))
    out["writer_empty_header"] = {"status": wh["status"], "version": (wh["json"] or {}).get("version"), "html": ((wh["json"] or {}).get("html") or "")[:200]}
    E.check(wh["status"] == 200 and wh["json"] and wh["json"].get("version") == 0 and "cal-annot--header" in wh["json"]["html"] and "cal-annot__edit" in wh["json"]["html"]
            and "cal-notes-marker" not in wh["json"]["html"] and "cal-annot__text" not in wh["json"]["html"],
            f"F3 a writer's untouched header: the fragment must be the pencil-only container (version 0): {wh['status']} {wh['text'][:160]!r}")
    cr, pr = E.login(K.READER)
    try:
        open_grid(pr, ids.shifts(w.d(0)), rows=[ds.morning])
        rh = jget(pr, frag_url(sc["all"], "header", never_date, 0))
        rg = cell(pr, None, never_date, header=True)
        out["reader_empty_header"] = {"status": rh["status"], "json": rh["json"], "gridContainer": rg["band"] is not None}
        E.check(rh["status"] == 200 and isinstance(rh["json"], dict) and rh["json"].get("version") == 0 and (rh["json"].get("html") or "").strip() == "" and rg["band"] is None,
                f"F3 a reader's untouched header: the fragment must be empty like the grid (no container): {rh['status']} {rh['text'][:160]!r}, grid container {rg['band'] is not None}")
        rf = jget(pr, frag_url(sc["all"], "header", ds.cells["hdr"][1], 0))
        E.check(rf["status"] == 200 and rf["json"] and 'data-anchor-writable="false"' in rf["json"]["html"] and "cal-annot__edit" not in rf["json"]["html"] and K.HEADER_TEXT in rf["json"]["html"],
                f"F3 a reader's header WITH text: the fragment is the read-only container with the text: {rf['status']} {rf['text'][:160]!r}")
    finally:
        E.close(cr, "reader fragment")
    # compact variant, and a staged-less call with the draft parameter absent
    cf = jget(page, frag_url(sc["all"], "slot", ds.cells["long"][1], ids.st_morning, "&compact=1"))
    E.check(cf["status"] == 200 and cf["json"] and "cal-annot--compact" in cf["json"]["html"] and "cal-annot__text" not in cf["json"]["html"],
            f"compact=1 must return the compact variant (no text): {cf['status']} {cf['text'][:120]!r}")
    # status codes
    bad = {
        "malformed date": frag_url(sc["all"], "slot", "2026-13-45", ids.st_morning), "unknown kind": frag_url(sc["all"], "bogus", w.d(1), 1),
        "missing target": f"/Api/Calendar/Annotations/CellFragment?scope={sc['all']}&kind=slot&date={w.d(1)}", "bad scope": frag_url("shifts:x:y", "slot", w.d(1), 1),
        "malformed draftSessionId": frag_url(sc["all"], "slot", w.d(1), 1, "&draftSessionId=abc")}
    codes = {name: jget(page, url)["status"] for name, url in bad.items()}
    E.evidence["fragmentBadRequests"] = codes
    for name, st in codes.items():
        E.check(st in (400, 404), f"CellFragment with a {name} answered {st} (want 400 / 404, never 200 / 5xx)")
    E.check(codes["malformed date"] == 400 and codes["unknown kind"] == 400 and codes["malformed draftSessionId"] == 400, f"malformed input must be 400: {codes}")
    # another molecule's persona, a calendar the caller cannot view
    c2, p2 = E.login(K.OTHER_MOLECULE)
    ui.goto_actor_page(p2)
    r = jget(p2, frag_url(sc["all"], "slot", ds.cells["long"][1], ids.st_morning))
    E.check(r["status"] == 404, f"{K.OTHER_MOLECULE} reading molecule {ids.mol}'s fragment got {r['status']} (want 404)")
    # a draft session of another user
    drafts = db_drafts()
    E.evidence["drafts"] = drafts
    writer_id = db_user(K.WRITER)
    other = [d for d in drafts if d["OwnerUserId"] != writer_id]
    if other:
        r = jget(page, frag_url(sc["all"], "slot", ds.cells["long"][1], ids.st_morning, f"&draftSessionId={other[0]['Id']}"))
        E.check(r["status"] == 404, f"another user's draftSessionId answered {r['status']} (want 404: owner-only)")
    else:
        E.notes.append("no draft session of another user in the DB: the 404 for a foreign draftSessionId is covered by the unit tests only")
    E.close(c2, "other molecule")
    # no login at all
    c3 = E.ctx.new_context()
    p3 = c3.new_page()
    p3.goto(ui.base() + "/Auth/Login", wait_until="domcontentloaded")
    r = p3.evaluate(K.FETCH_JS, [frag_url(sc["all"], "slot", ds.cells["long"][1], ids.st_morning)])
    E.check(r["status"] == 401, f"CellFragment without a login answered {r['status']} (want 401)")
    E.close(c3, "anonymous")
    E.evidence["fragments"] = out


def db_drafts():
    import db
    return db.q("SELECT Id, OwnerUserId, Status FROM DraftSessions")


def db_user(persona):
    import db
    return db.user_id(persona)


def sec_other_calendars(E):
    ids, ds, w, page = E.ids, E.ds, E.w, E.writer
    # Chores: PersonDay rows; On-Call: DutySlot rows
    for name, url, row, kind, scope, text, date in (
            ("Chores", f"/Calendar/Chores?MoleculeId={ids.mol}&Start={w.d(0)}", ds.dana, "person", E.fx.scopes["chores"], "Chore day text", K.day_str(ds.d(1))),
            ("On-Call", f"/Calendar/OnCall?AreaId={ids.area}&Start={w.d(0)}", "dutytype-0", "duty", E.fx.scopes["onduty"], "Duty day text", K.day_str(ds.d(1)))):
        open_grid(page, url, rows=[row])
        # UI-03b: the one shared pencil is shown in whichever empty writable cell the pointer is over (the mouse rests where the case before left it),
        # so the REST state is read with the pointer parked outside the grid: there the pencil is hidden
        page.mouse.move(1, 1)
        ui.observe(page, "() => Array.from(document.querySelectorAll('.cal-annot__edit--floating')).every(f => f.hidden)", ms=2000)
        g = grid(page)
        E.evidence[f"grid{name}"] = {k: g[k] for k in ("root", "calAnnot", "floating", "cssLinks", "jsSrcs")}
        E.check(g["root"].get("data-annotation-scope") == scope and g["hasRootAttr"], f"{name}: root annotation attributes are {g['root']}")
        rr = {r["id"]: r for r in g["rows"]}.get(row)
        E.check(rr and rr["kind"] == kind and rr["writable"] == "true", f"{name}: row {row} anchor attributes are {rr}")
        c = cell(page, row, date)
        E.evidence[f"cell{name}"] = c
        E.check(c["band"] is not None and c["text"] and c["text"]["text"] == text and c["marker"] and c["marker"]["text"] == "1", f"{name}: the annotated cell shows {c['text'] and c['text']['text']!r}, marker {c['marker']}")
        E.check(len(g["floating"]) == 1 and g["floating"][0]["hidden"], f"{name}: with the pointer outside the grid the one shared pencil must be hidden: {g['floating']}")
    # Overview draws its own annotation layer since OV-01 (desk-scoped, scope "overview:{desk}"; it was "no layer yet" in the first rounds); since TM-01 Team
    # draws the desk's Overview text as a READ-ONLY projection (scope "overview:{desk}", surface "team", every row writable=false, no pencil; QA-02b1 updated the
    # old "Team draws no layer" assertion): for both the stylesheet / script are linked once each
    for path in ("/Calendar/Overview", "/Calendar/Team"):
        ui.goto(page, path)
        g = grid(page)
        info = g or {}
        if path == "/Calendar/Overview":
            scope = (info.get("root") or {}).get("data-annotation-scope") or ""
            E.evidence["gridOverview"] = {k: info.get(k) for k in ("root", "calAnnot", "hasRootAttr", "cssLinks", "jsSrcs")}
            E.check(info.get("calAnnot", 0) > 0 and info.get("hasRootAttr") and re.fullmatch(r"overview:\d+", scope),
                    f"{path}: OV-01 - the Overview must draw its annotation layer with the grid scope 'overview:<desk>': containers {info.get('calAnnot')}, root {info.get('root')}")
        else:
            surface = page.evaluate("() => (document.querySelector('.excel-calendar') || {getAttribute: () => null}).getAttribute('data-calendar-surface')")
            scope = (info.get("root") or {}).get("data-annotation-scope") or ""
            E.evidence["gridTeam"] = {k: info.get(k) for k in ("root", "calAnnot", "pencils", "hasRootAttr", "cssLinks", "jsSrcs")} | {"surface": surface, "rows": len(info.get("rows") or [])}
            E.check(info.get("hasRootAttr") and surface == "team" and re.fullmatch(r"overview:\d+", scope),
                    f"{path}: TM-01 - Team must draw the desk's Overview text as a projection with the grid scope 'overview:<desk>' and surface 'team': root {info.get('root')}, surface {surface!r}")
            E.check(info.get("rows") and all(r["writable"] == "false" for r in info["rows"]) and info.get("pencils", 0) == 0,
                    f"{path}: the Team projection is read-only: every row writable=false and no pencil, got pencils {info.get('pencils')}, rows {[r['writable'] for r in (info.get('rows') or [])][:5]}")
        E.check(len(info.get("cssLinks", [])) == 1 and len(info.get("jsSrcs", [])) == 1, f"{path}: with the switch on the stylesheet / script should be linked once each: {info.get('cssLinks')} {info.get('jsSrcs')}")


def sec_reader(E):
    ids, ds, w = E.ids, E.ds, E.w
    c, p = E.login(K.READER)
    open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    g = grid(p)
    E.evidence["readerGrid"] = {k: g[k] for k in ("root", "calAnnot", "pencils", "floating", "expands", "markers")}
    E.check(g["calAnnot"] >= 3 and g["markers"] >= 1, f"a reader sees the annotations: {g['calAnnot']} containers, {g['markers']} markers")
    E.check(g["pencils"] == 0 and not g["floating"], f"a reader has no pencil: {g['pencils']} pencils, floating {g['floating']}")
    E.check("data-annotation-write-from" not in g["root"], f"a reader's root carries a write window: {g['root']}")
    E.check(all(r["writable"] == "false" for r in g["rows"] if r["writable"] is not None), f"a reader's rows are writable: {[r for r in g['rows'] if r['writable'] != 'false'][:3]}")
    lg = cell(p, *ds.cells["long"])
    E.check(lg["band"] is not None and lg["text"] and lg["marker"], f"the reader sees text and marker of the heavy cell: {lg['band'] is not None}")
    hd = cell(p, *ds.cells["hdr"])
    E.check(hd["band"] is not None and hd["band"]["writable"] == "false" and hd["pencil"] is None, f"the reader's header container: {hd['band'] and hd['band']['writable']}, pencil {hd['pencil']}")
    eh = cell(p, None, K.day_str(ds.d(6)), header=True)
    E.check(eh["band"] is None, f"a reader's empty header draws no container: {eh['band'] and eh['band']['html']}")
    fr = jget(p, frag_url(E.fx.scopes["all"], "slot", ds.cells["long"][1], ids.st_morning))
    E.check(fr["status"] == 200 and fr["json"] and 'data-anchor-writable="false"' in fr["json"]["html"] and "cal-annot__edit" not in fr["json"]["html"],
            f"a reader's fragment is writable=false and has no pencil: {fr['status']}")
    E.close(c, "reader")


def sec_rtl(E):
    ids, ds, w = E.ids, E.ds, E.w
    c, p = E.login(K.WRITER, culture="he-IL")
    open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    g = grid(p)
    E.check(g["lang"].startswith("he") and g["dir"] == "rtl", f"the page is {g['lang']!r} / dir {g['dir']!r}, not Hebrew / rtl")
    lg = cell(p, *ds.cells["long"])
    E.evidence["cellLongHe"] = lg
    E.check(lg["marker"] and (lg["marker"]["label"] or "").startswith("הערות: 1, "), f"the marker's accessible name is {lg['marker'] and lg['marker']['label']!r} (want the Hebrew 'הערות: 1, <row>, <day>')")
    E.check(lg["expand"] and (lg["expand"]["label"] or "").startswith("הצגת הטקסט המלא, "), f"the expand's accessible name is {lg['expand'] and lg['expand']['label']!r}")
    E.check(lg["pencil"] and (lg["pencil"]["label"] or "").startswith("עריכת טקסט חופשי, "), f"the pencil's accessible name is {lg['pencil'] and lg['pencil']['label']!r}")
    E.check(g["floating"] and g["floating"][0]["label"] == "עריכת טקסט חופשי", f"the shared pencil's accessible name is {g['floating'] and g['floating'][0]['label']!r}")
    # inline-start is the right edge: the marker is on the right of its cell, the pencil on the left, the expand on the right
    cr, mr, er, pr = lg["rect"], (lg["marker"] or {}).get("rect"), (lg["expand"] or {}).get("rect"), (lg["pencil"] or {}).get("rect")
    if mr and er and pr:
        E.check(cr["r"] - mr["r"] < mr["l"] - cr["l"], f"RTL: the marker should sit at the inline-start (right) edge: gap right {cr['r'] - mr['r']:.0f}, gap left {mr['l'] - cr['l']:.0f}")
        E.check(cr["r"] - er["r"] < er["l"] - cr["l"], f"RTL: the expand should sit at the inline-start (right) edge: gap right {cr['r'] - er['r']:.0f}, gap left {er['l'] - cr['l']:.0f}")
        E.check(pr["l"] - cr["l"] < cr["r"] - pr["r"], f"RTL: the pencil should sit at the inline-end (left) edge: gap left {pr['l'] - cr['l']:.0f}, gap right {cr['r'] - pr['r']:.0f}")
    i = lg["inherited"]
    E.check(i and "גאו: Geo only text" in i["text"] and ("מלשוניות (1)" in (i["notesLabel"] or "")), f"the inherited line is Hebrew (tab name and 'מלשוניות (1)'): {i and (i['text'][:80], i['notesLabel'])}")
    he_dir = p.evaluate("(s) => { const e = document.querySelector(s); return e ? getComputedStyle(e).direction : null; }",
                        f'.excel-calendar__cell[data-row-id="{ds.morning}"][data-date="{ds.cells["long"][1]}"] .cal-annot__text')
    E.check(he_dir == "ltr", f"English-first text on a Hebrew page isolates as ltr, got {he_dir!r}")
    gone = cell(p, *ds.cells["gone"])
    E.check(gone["inherited"] and "(לשונית שהוסרה)" in gone["inherited"]["text"], f"the removed-tab suffix is Hebrew: {gone['inherited'] and gone['inherited']['text']!r}")
    E.evidence["screenshotHe"] = ui.shot(p, "ui02_week_he_1440")
    E.close(c, "he")


def sec_mobile(E):
    ids, ds, w = E.ids, E.ds, E.w
    c, p = E.login(K.WRITER, viewport=PHONE, has_touch=True, is_mobile=True)
    open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
    E.evidence["phoneBring"] = K.bring_into_view(p, *ds.cells["long"])
    lg = cell(p, *ds.cells["long"])
    E.evidence["cellLongPhone"] = lg
    coarse = p.evaluate("() => window.matchMedia('(pointer: coarse)').matches")
    E.check(coarse, "the phone context does not report (pointer: coarse): the touch rules cannot be tested")
    if E.check(lg["marker"] is not None and lg["pencil"] is not None, "the heavy cell has no marker or pencil on the phone"):
        E.check(lg["marker"]["rect"]["w"] >= 20 and lg["marker"]["rect"]["h"] >= 20, f"coarse pointer: marker is {lg['marker']['rect']['w']:.0f}x{lg['marker']['rect']['h']:.0f}px (want >= 20)")
        E.check(lg["pencil"]["opacity"] == 1, f"coarse pointer: the pencil must always be visible, opacity {lg['pencil']['opacity']}")
        E.check(lg["pencil"]["rect"]["w"] >= 20 and lg["pencil"]["rect"]["h"] >= 20, f"coarse pointer: pencil is {lg['pencil']['rect']['w']:.0f}x{lg['pencil']['rect']['h']:.0f}px")
        E.check(lg["marker"]["rect"]["w"] >= 24 - 0.5 and lg["marker"]["rect"]["h"] >= 24 - 0.5,
                f"C29 / WCAG 2.5.8: on a coarse pointer the week-view cell marker is {lg['marker']['rect']['w']:.1f}x{lg['marker']['rect']['h']:.1f}px (want a 24x24 hit area)")
    if lg["plus"] and lg["marker"]:
        E.check(lg["plus"]["rect"]["w"] >= 36, f"coarse pointer: + button is {lg['plus']['rect']['w']:.0f}px (want 36)")
        E.check(not K.rects_overlap(lg["plus"]["rect"], lg["marker"]["rect"]), f"the + button overlaps the notes marker on the phone: {lg['plus']['rect']} vs {lg['marker']['rect']}")
        E.check(lg["plus"]["top"] == "self" and lg["marker"]["top"] == "self", f"elementFromPoint on the phone: + -> {lg['plus']['top']}, marker -> {lg['marker']['top']}")
    dx = p.evaluate("() => document.documentElement.scrollWidth - window.innerWidth")
    E.evidence["phoneHorizontalOverflow"] = dx
    E.evidence["screenshotPhone"] = ui.shot(p, "ui02_week_en_412")
    E.close(c, "phone")


def sec_month(E):
    ids, ds, w = E.ids, E.ds, E.w
    for name, vp, kw, culture in (("1440", DESKTOP, {}, "en-US"), ("412", PHONE, {"has_touch": True, "is_mobile": True}, "en-US"), ("1440-he", DESKTOP, {}, "he-IL"),
                                  ("412-he", PHONE, {"has_touch": True, "is_mobile": True}, "he-IL")):
        coarse, rtl = bool(kw), culture == "he-IL"
        c, p = E.login(K.WRITER, viewport=vp, culture=culture, **kw)
        open_grid(p, K.shifts_url(ids, w.d(0), view="month"), rows=[ds.morning, ds.afternoon, ds.night])
        E.evidence[f"month{name}Bring"] = K.bring_into_view(p, *ds.cells["long"])
        g = grid(p)
        if not coarse:
            p.hover(f'.excel-calendar__cell[data-row-id="{ds.cells["long"][0]}"][data-date="{ds.cells["long"][1]}"]')       # the + shows on hover with a fine pointer
            p.wait_for_function("([r, d]) => { const b = document.querySelector('.excel-calendar__cell[data-row-id=\"' + r + '\"][data-date=\"' + d + '\"] .excel-calendar__add-btn'); return !!b && parseFloat(getComputedStyle(b).opacity) > 0.5; }", arg=list(ds.cells["long"]))
        lg = cell(p, *ds.cells["long"])
        E.evidence[f"month{name}"] = {"calAnnot": g["calAnnot"], "cell": lg}
        if not E.check(lg["band"] is not None, f"month {name}: the annotated cell has no container"):
            E.close(c, "month")
            continue
        E.check("cal-annot--compact" in lg["band"]["cls"] and lg["text"] is None, f"month {name}: cell variant is {lg['band']['cls']!r} with text {lg['text'] and lg['text']['text'][:20]!r} (compact draws no text)")
        E.check(lg["expand"] is not None and lg["marker"] is not None and lg["marker"]["text"] == "1", f"month {name}: compact cell needs the expand and the marker: {lg['expand']}, {lg['marker']}")
        E.check(lg["plus"] is not None and lg["plus"]["opacity"] > 0.5, f"month {name}: the + button is {lg['plus']} (it must be there, drawn on touch and on hover)")
        rects = [r for r in ((lg["marker"] or {}).get("rect"), (lg["expand"] or {}).get("rect")) if r]
        E.check(not any(K.overlap_px(a_, b_) > 0.5 for i, a_ in enumerate(rects) for b_ in rects[i + 1:]), f"month {name}: marker / expand overlap: {rects}")
        if lg["plus"] and lg["marker"]:
            # F5: the marker and the + clear each other (inline gap >= 0; the arithmetic says 2 on touch)
            m, pl = lg["marker"]["rect"], lg["plus"]["rect"]
            gap = (m["l"] - pl["r"]) if rtl else (pl["l"] - m["r"])
            ov = K.overlap_px(pl, m)
            E.evidence[f"month{name}Gap"] = {"gap": round(gap, 2), "intrusion": round(ov, 2), "marker": [round(m["w"], 1), round(m["h"], 1)]}
            E.check(ov <= 0.5, f"month {name}: the + button intrudes {ov:.1f}px into the notes marker: {pl} vs {m}")
            if coarse:
                E.check(gap >= -0.5 and abs(m["w"] - 20) <= 0.5 and abs(m["h"] - 20) <= 0.5,
                        f"F5: month {name}, coarse pointer: the marker/+ gap is {gap:.2f}px (want >= 0) and the marker is {m['w']:.1f}x{m['h']:.1f} (want 20x20)")
            E.check(lg["plus"]["top"] == "self" and lg["marker"]["top"] == "self", f"month {name}: elementFromPoint: + -> {lg['plus']['top']}, marker -> {lg['marker']['top']}")
        E.check(lg["rect"]["w"] >= 55, f"month {name}: the day column is {lg['rect']['w']:.0f}px wide")
        tk = cell(p, *ds.cells["token"])
        E.check(tk["rect"]["w"] <= lg["rect"]["w"] + 1.5, f"month {name}: an 80-character token widens its column: {tk['rect']['w']:.0f} vs {lg['rect']['w']:.0f}")
        E.evidence[f"screenshotMonth{name}"] = ui.shot(p, f"ui02_month_{name}")
        if name == "412-he":                                         # the RTL month on touch, in the dark theme: the one screenshot of each
            p.evaluate("() => { localStorage.setItem('theme', 'dark'); document.documentElement.setAttribute('data-theme', 'dark'); }")
            p.wait_for_function("() => document.documentElement.getAttribute('data-theme') === 'dark'")
            E.evidence["screenshotMonthDarkRtl412"] = ui.shot(p, "ui02_month_412_he_dark")
        E.close(c, "month")


def sec_switch_off(E):
    """With the switch off the stored rows must change nothing on any of the five pages; today's behaviour is what the page shows."""
    ids, ds, w = E.ids, E.ds, E.w
    K.set_switch_to(E.ctx.browser, False, E.switch_log)
    c, p = E.login(K.WRITER)
    seen = {}
    secrets = [K.LONG_TEXT[:40], K.HEADER_TEXT, "Dana day text", "Geo only text", "Chore day text", "Duty day text", "Gone tab text", "Header note"]
    for path, url in (("/Calendar/Shifts", ids.shifts(w.d(0))), ("/Calendar/Shifts?by-person", ids.shifts(w.d(0), mode="user")),
                      ("/Calendar/Chores", f"/Calendar/Chores?MoleculeId={ids.mol}&Start={w.d(0)}"), ("/Calendar/OnCall", f"/Calendar/OnCall?AreaId={ids.area}&Start={w.d(0)}"),
                      ("/Calendar/Overview", "/Calendar/Overview"), ("/Calendar/Team", "/Calendar/Team")):
        ui.goto(p, url)
        g = grid(p)
        html = p.evaluate("() => document.documentElement.outerHTML")
        hits = [t for t in FORBIDDEN_OFF if t in html]
        leaked = [s[:24] for s in secrets if s in html]
        seen[path] = {"calAnnot": g and g["calAnnot"], "forbiddenHits": hits, "leaked": leaked, "cssLinks": g and g["cssLinks"], "jsSrcs": g and g["jsSrcs"], "grid": g is not None}
        E.check(not hits, f"{path}: markup that belongs to the annotation layer is on the page with the switch off: {hits}")
        E.check(not leaked, f"{path}: stored annotation text leaked into the page with the switch off: {leaked}")
        E.check(not (g or {}).get("cssLinks") and not (g or {}).get("jsSrcs"), f"{path}: stylesheet / script linked with the switch off: {(g or {}).get('cssLinks')} {(g or {}).get('jsSrcs')}")
        E.check(not (g or {}).get("popover") and not (g or {}).get("floating"), f"{path}: popover / shared pencil exists with the switch off")
        if path == "/Calendar/Shifts":
            E.check(g["qeToggle"], "/Calendar/Shifts: the legacy #quickEntryToggle is missing with the switch off (today's behaviour)")
            ui.goto(p, ids.shifts(ds.past_ws.isoformat()))     # the week of YESTERDAY: it has a past day (the test window is in the future and has none; on a Sunday the current week has none either)
            past = p.evaluate("() => { const e = document.querySelector('.excel-calendar__cell--past'); return e ? parseFloat(getComputedStyle(e).opacity) : null; }")
            seen[path]["pastCellOpacity"] = past
            E.check(past == 0.5, f"/Calendar/Shifts: with the switch off a past cell keeps today's dimming (opacity 0.5 from calendar.css); measured {past}")
    E.evidence["switchOff"] = seen
    # the endpoints answer as if the feature did not exist
    ui.goto_actor_page(p)
    for name, url in (("CellFragment", frag_url(E.fx.scopes["all"], "slot", ds.cells["long"][1], ids.st_morning)), ("Cell", cell_url(E.fx.scopes["all"], "slot", ds.cells["long"][1], ids.st_morning))):
        r = jget(p, url)
        E.evidence[f"off{name}Status"] = r["status"]
        if name == "CellFragment":
            E.check(r["status"] == 404, f"CellFragment with the switch off answered {r['status']} (want 404)")
    E.close(c, "switch off")
    # in the same state the served assets are still there (they are static), the pages just do not link them
    K.set_switch_to(E.ctx.browser, True, E.switch_log)


def sec_views(E):
    """The same heavy cell at 768 px (tablet, fine pointer) and in the two-week view at 1440 px: inside its cell, apart from each other, 2-line clamp."""
    ids, ds, w = E.ids, E.ds, E.w
    for name, vp, kw, view in (("768-week", {"width": 768, "height": 1024}, {}, "week"), ("1440-2weeks", DESKTOP, {}, "2weeks")):
        c, p = E.login(K.WRITER, viewport=vp, **kw)
        open_grid(p, K.shifts_url(ids, w.d(0), view=view), rows=[ds.morning, ds.afternoon, ds.night])
        E.evidence[f"views{name}Bring"] = K.bring_into_view(p, *ds.cells["long"])
        lg = cell(p, *ds.cells["long"])
        E.evidence[f"views{name}"] = {"rect": lg.get("rect"), "text": lg.get("text"), "marker": lg.get("marker"), "expand": lg.get("expand"), "pencil": lg.get("pencil")}
        if not E.check(lg["band"] is not None and lg["text"] is not None and lg["marker"] is not None, f"{name}: the heavy cell lacks its container / text / marker"):
            E.close(c, "views")
            continue
        t = lg["text"]
        E.check(t["h"] <= 2 * t["lineHeight"] + 1, f"{name}: text is {t['h']}px high (> the 2-line clamp)")
        cr = lg["rect"]
        rects = {n: (lg[n] or {}).get("rect") for n in ("marker", "expand", "pencil")}
        for n, r in rects.items():
            if r:
                E.check(r["l"] >= cr["l"] - 0.5 and r["r"] <= cr["r"] + 0.5 and r["t"] >= cr["t"] - 0.5 and r["b"] <= cr["b"] + 0.5, f"{name}: the {n} leaves its cell {r} vs {cr}")
        E.check(not K.rects_overlap(rects["marker"], rects["expand"]) and not K.rects_overlap(rects["expand"], rects["pencil"]) and not K.rects_overlap(rects["marker"], rects["pencil"]),
                f"{name}: marker / expand / pencil overlap: {rects}")
        E.check(lg["marker"]["top"] == "self" and (lg["expand"] or {}).get("top") == "self", f"{name}: elementFromPoint: marker -> {lg['marker']['top']}, expand -> {(lg['expand'] or {}).get('top')}")
        E.evidence[f"screenshotViews{name}"] = ui.shot(p, f"ui02_{name}")
        E.close(c, "views")


def sec_row_heights(E):
    """Rows do not change height because the switch is on: a week with no annotation is measured with the switch on and again off (the date header
    included: UI-02-FX F7 - the empty writable header band is out of flow), the annotated week's rows grow by their preview only, and the published
    ``--excel-calendar-header-height`` is the thead's height in both states."""
    ids, ds, w = E.ids, E.ds, E.w
    start = w.d(7)             # the second clean week: nothing was written there
    probe = """() => ({ rows: Array.from(document.querySelectorAll('tbody tr[data-row-id]')).filter(r => r.style.display !== 'none').map(r => [r.getAttribute('data-row-id'), Math.round(r.getBoundingClientRect().height * 10) / 10]),
        header: Math.round(document.querySelector('thead').getBoundingClientRect().height * 10) / 10, cell: Math.round(document.querySelector('.excel-calendar__cell').getBoundingClientRect().width * 10) / 10,
        headerVar: document.querySelector('.excel-calendar').style.getPropertyValue('--excel-calendar-header-height') || null,
        lineHeight: (() => { const t = document.querySelector('.cal-annot__text'); return t ? parseFloat(getComputedStyle(t).lineHeight) : null; })() })"""
    c, p = E.login(K.WRITER)
    seen = {}
    for state in ("on", "off"):
        K.set_switch_to(E.ctx.browser, state == "on", E.switch_log)
        open_grid(p, ids.shifts(start))
        p.wait_for_function("() => { const t = document.querySelector('thead'); const v = document.querySelector('.excel-calendar').style.getPropertyValue('--excel-calendar-header-height'); return !!v && Math.abs(parseFloat(v) - t.offsetHeight) <= 0.5; }")
        seen["clean-" + state] = p.evaluate(probe)
        open_grid(p, ids.shifts(w.d(0)), rows=[ds.morning, ds.afternoon, ds.night])
        seen["annotated-" + state] = p.evaluate(probe)
    K.set_switch_to(E.ctx.browser, True, E.switch_log)
    E.close(c, "row heights")
    E.evidence["rowHeights"] = seen
    on, off = seen["clean-on"], seen["clean-off"]
    E.check(on["rows"] == off["rows"] and on["cell"] == off["cell"], f"row heights / column width differ with the switch on: on {on['rows'][:4]} cell {on['cell']}, off {off['rows'][:4]} cell {off['cell']}")
    E.check(on["header"] == off["header"], f"F7: the date header is {on['header']}px high with the switch on and {off['header']}px with it off (a writer's untouched headers carry only a pencil: no height)")
    for state in ("on", "off"):
        hv = seen["clean-" + state]["headerVar"]
        E.check(hv is not None and abs(float(hv[:-2]) - seen["clean-" + state]["header"]) <= 0.5, f"--excel-calendar-header-height is {hv!r} with the switch {state}, the thead is {seen['clean-' + state]['header']}px")
    # the annotated week: a row grows by its preview (two lines), the marker's strip and the inherited line - nothing else
    lh = seen["annotated-on"]["lineHeight"] or 15
    allowed = 2 * lh + 18 + 16
    grew = {r[0]: round(r[1] - dict(seen["annotated-off"]["rows"]).get(r[0], 0), 1) for r in seen["annotated-on"]["rows"]}
    E.evidence["rowGrowth"] = {"perRow": grew, "allowedPx": round(allowed, 1), "lineHeight": lh}
    E.check(all(0 <= g <= allowed for g in grew.values()), f"an annotated week's rows grew by {grew} px (allowed at most {allowed:.0f}: two preview lines {2 * lh:.0f} + the marker strip 18 + the inherited line 16; none may shrink)")
    E.evidence["annotatedHeader"] = {"on": seen["annotated-on"]["header"], "off": seen["annotated-off"]["header"]}      # recorded: a header WITH content grows by design


# ------------------------------------------------------------------------------------------------------------------ the run
CASES = (("served-assets", sec_served), ("structure-en-1440", sec_structure), ("previews-geometry-en-1440", sec_previews), ("tabs-levels", sec_tabs),
         ("chip-indicators", sec_chips), ("cell-fragment", sec_fragment), ("other-calendars", sec_other_calendars), ("reader", sec_reader),
         ("rtl-he-1440", sec_rtl), ("mobile-412-coarse", sec_mobile), ("month-view", sec_month), ("views-768-2weeks", sec_views),
         ("row-heights", sec_row_heights), ("switch-off", sec_switch_off))


def run(ctx):
    def body(E):
        for name, fn in CASES:
            E.run_section(name, fn)

    E = K.run_with_dataset(ctx, LABEL, body, test_file=__file__)
    E.evidence["cases"] = {k: v["result"] for k, v in E.cases.items()}
    E.evidence["rateLimited429Waits"] = list(RATE_LIMITED)
    E.evidence["findings"] = E.findings
    E.evidence["notes"] = E.notes
    E.evidence["problems"] = E.problems
    ctx.save("evidence", E.evidence)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    assert not E.problems, (f"{len(E.problems)} problem(s) on build {sha} (cases: " + ", ".join(f"{c}={v['result']}" for c, v in E.cases.items()) + "):\n  - "
                            + "\n  - ".join(E.problems[:80]))
    return {"build": sha, "cases": {c: v["result"] for c, v in E.cases.items()}, "findings": E.findings, "notes": E.notes}
