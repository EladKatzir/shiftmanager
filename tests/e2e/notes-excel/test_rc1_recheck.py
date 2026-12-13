"""RC1 - the browser re-check of the four fixes of fix wave UI-A (FX-UI-A, merged in 2a89e08).  Feature switch ``FF_CALENDAR_ANNOTATIONS`` (ON for every case).

The EXISTING cases that failed before the wave are re-run as they are (``test_b1_shifts --arg cases=UI03f,UI03g,SH02`` and ``test_b2_overview_team --arg cases=OV02f``);
this file adds only what they do not cover.  It subclasses the B1 round (``test_b1_shifts.Run``: personas, the phone helpers, the fixtures and their clean-up).

* ``RC1a`` (FX-UI-A item 1, UI03g) the full-screen Free Text editor on a phone: four screens (412x915 and 375x812, LTR en and RTL he-IL), each with and without a
  SIMULATED on-screen keyboard, each ending in a touch on Cancel (nothing written) and on Save (stored).  The box equals the visual viewport, Save / Cancel are inside it,
  and the point of each button hits the button itself.  The keyboard is simulated by overriding ``visualViewport.height`` on the instance and firing its ``resize`` (the
  event a real keyboard fires): it tests the editor's response to a shrinking visual viewport, it is NOT a real IME.
* ``RC1b`` (item 2, OV02f) Overview ``ViewMode=next7``: the served HTML carries no ``data-cal-nav``, ArrowRight on the last day / ArrowLeft on the first day neither reload nor move
  the focus; control ``ViewMode=week``: the links are there and ArrowRight on the last day goes to the next week.
* ``RC1c`` (item 3) the bottom sheet closed and re-opened 0 / 50 / 100 / 250 ms later (scripted timing, 412 px touch): it is visible and usable (a touch on its close button hides
  it after ONE animation); and an ``open()`` followed by an immediate ``close()`` ends closed.
* ``RC1d`` (item 4) an editor opened from the other view's chip names the shift (By Person -> slot) / the person (By Shift -> person-day), in en and in he-IL, in its header
  and in its accessible name; the pencil / F2 editor of a grid cell still names its row.

Run: ``run_e2e.py --lane N --only "test_rc1*" [--arg cases=RC1a,RC1b]`` (opt-in).  Messages hold ASCII only (the console is not UTF-8).
"""
import hashlib
import os
import time

import common
import db
import test_b1_shifts as B1
import ui
from b1_kit import B1_TABLES, CHIP_IND_JS, WRITER, err_text
from b2_kit import FOCUS_CELL_JS, GRID_FACTS_JS, RELOADED_JS
from probe_kit import check
from ui04_kit import Section, identity

TAGS = ("rc1", "ui-03", "ov-02", "sh-02", "bottom-sheet", "annotations", "shifts", "overview")
DEFAULT = False

RC_CASES = ("RC1a", "RC1b", "RC1c", "RC1d")
DESC = {"RC1a": "UI03g: full-screen editor Save / Cancel on the screen: 412 / 375 px, en / he-IL, without / with a simulated keyboard",
        "RC1b": "OV02f: next7 has no data-cal-nav and ArrowRight / ArrowLeft at the edges stay put; control week still navigates",
        "RC1c": "bottom sheet closed and re-opened within 0.3 s stays visible and usable; open + immediate close ends closed",
        "RC1d": "SH-02 names: editor from the other view's chip names the shift / person (en, he-IL)"}

# a free point of a cell for a TOUCH tap, for a page of either direction.  The helper of test_b1_shifts scrolls the cell clear of the sticky row-label column on the LEFT (LTR); in an
# RTL page that column sits on the RIGHT (and is 246 px wide on a 412 px screen), so the cell must end up on the label's left.  Increasing scrollLeft moves the content left in both
# directions: LTR needs cell.left - (label.right + 6), RTL needs cell.right - (label.left - 6).
TOUCH_POINT_DIR_JS = """([r, d]) => {
  const cell = document.querySelector('td[data-row-id="' + r + '"][data-date="' + d + '"]'); if (!cell) return { found: false };
  cell.scrollIntoView({ block: 'center', inline: 'nearest' });
  const lab = cell.parentElement.querySelector('td.excel-calendar__row-label'); const rtl = getComputedStyle(cell).direction === 'rtl';
  let sc = cell.parentElement; while (sc && !(sc.scrollWidth > sc.clientWidth + 2 && getComputedStyle(sc).overflowX !== 'visible')) sc = sc.parentElement;
  if (sc && lab) { const cb = cell.getBoundingClientRect(), lb = lab.getBoundingClientRect(); sc.scrollLeft += rtl ? cb.right - (lb.left - 6) : cb.left - (lb.right + 6); }
  const b = cell.getBoundingClientRect(); const vv = window.visualViewport;
  const x0 = vv ? vv.offsetLeft : 0, y0 = vv ? vv.offsetTop : 0, vw = vv ? vv.width : window.innerWidth, vh = vv ? vv.height : window.innerHeight;
  const bad = el => !!(el && el.closest && (el.closest('.excel-calendar__add-btn') || el.closest('.excel-calendar__assignment') || el.closest('button') || el.closest('a') || el.closest('.cal-annot__edit')));
  for (let fy = 0.85; fy >= 0.15; fy -= 0.1) for (let fx = 0.15; fx <= 0.85; fx += 0.1) {
    const x = b.left + b.width * fx, y = b.top + b.height * fy; const el = document.elementFromPoint(x, y);
    if (el && cell.contains(el) && !bad(el) && x > x0 && x < x0 + vw && y > y0 && y < y0 + vh) return { found: true, x, y, dx: x - b.left, dy: y - b.top };
  }
  return { found: true, x: null, y: null };
}"""

# the geometry of the visible editor: its box against the visual viewport, the two buttons, and what a touch at each button's centre would hit
GEO_JS = """() => {
  const vis = e => { const r = e.getBoundingClientRect(); const cs = getComputedStyle(e); return r.width > 0 && r.height > 0 && cs.visibility !== 'hidden' && cs.display !== 'none'; };
  const ov = Array.from(document.querySelectorAll('.cal-ft-editor')).filter(vis)[0] || null;
  const R = e => { if (!e) return null; const b = e.getBoundingClientRect(); return { l: Math.round(b.left), r: Math.round(b.right), t: Math.round(b.top), b: Math.round(b.bottom), w: Math.round(b.width), h: Math.round(b.height) }; };
  const btn = a => ov ? ov.querySelector('[data-ft-action="' + a + '"]') : null;
  const hit = e => { if (!e) return null; const b = e.getBoundingClientRect(); const x = b.left + b.width / 2, y = b.top + b.height / 2; const el = document.elementFromPoint(x, y);
    return { x: Math.round(x), y: Math.round(y), ok: !!el && (el === e || e.contains(el)), under: el ? (el.tagName + '.' + String(el.className).slice(0, 40)) : null }; };
  const vv = window.visualViewport;
  return { dir: document.documentElement.getAttribute('dir'), layoutW: innerWidth, layoutH: innerHeight, docScrollW: document.documentElement.scrollWidth,
    vv: vv ? { w: vv.width, h: vv.height, ox: vv.offsetLeft, oy: vv.offsetTop, scale: vv.scale } : null, fullscreen: !!ov && ov.classList.contains('cal-ft-editor--fullscreen'),
    overlay: R(ov), commit: R(btn('commit')), escape: R(btn('escape')), commitHit: hit(btn('commit')), escapeHit: hit(btn('escape')), textarea: R(ov && ov.querySelector('.cal-ft-editor__input')) };
}"""
# the centre of a Save / Cancel button: where it is in the layout, where it is on the screen (minus the visual viewport's offset), and whether it is what is there
BTN_POINT_JS = """(a) => { const ov = Array.from(document.querySelectorAll('.cal-ft-editor')).find(e => e.getBoundingClientRect().height > 0); const b = ov && ov.querySelector('[data-ft-action="' + a + '"]'); if (!b) return null;
  const r = b.getBoundingClientRect(); const vv = window.visualViewport; const lx = r.left + r.width / 2, ly = r.top + r.height / 2; const el = document.elementFromPoint(lx, ly); const ox = vv ? vv.offsetLeft : 0, oy = vv ? vv.offsetTop : 0;
  return { sx: lx - ox, sy: ly - oy, lx, ly, ox, oy, vw: vv ? vv.width : innerWidth, vh: vv ? vv.height : innerHeight, hit: !!el && (el === b || b.contains(el)) }; }"""
# what is at the centre of each button, and the editor's pieces, at the moment a tap missed
GEO_DIAG_JS = """() => { const ov = Array.from(document.querySelectorAll('.cal-ft-editor')).find(e => e.getBoundingClientRect().height > 0) || null; const vv = window.visualViewport;
  const R = e => { if (!e) return null; const b = e.getBoundingClientRect(); return [Math.round(b.left), Math.round(b.top), Math.round(b.right), Math.round(b.bottom)]; };
  const at = a => { const b = ov && ov.querySelector('[data-ft-action="' + a + '"]'); if (!b) return null; const r = b.getBoundingClientRect(); return document.elementsFromPoint(r.left + r.width / 2, r.top + r.height / 2).slice(0, 4).map(e => e.tagName + '.' + String(e.className).slice(0, 36)); };
  return { vv: vv ? [vv.offsetLeft, vv.offsetTop, vv.width, vv.height, vv.scale] : null, scroll: [scrollX, scrollY], overlay: R(ov), children: ov ? Array.from(ov.children).map(c => [c.tagName + '.' + String(c.className).slice(0, 30), R(c)]) : null,
    textarea: R(ov && ov.querySelector('textarea')), commit: R(ov && ov.querySelector('[data-ft-action="commit"]')), escape: R(ov && ov.querySelector('[data-ft-action="escape"]')), atCommit: at('commit'), atEscape: at('escape') }; }"""
# the overlay has taken the (simulated) visual viewport height
BOX_FOLLOWS_JS = """() => { const e = Array.from(document.querySelectorAll('.cal-ft-editor')).find(x => x.getBoundingClientRect().height > 0); const vv = window.visualViewport;
  return !!e && !!vv && Math.abs(e.getBoundingClientRect().height - vv.height) <= 1 && Math.abs(e.getBoundingClientRect().width - vv.width) <= 1; }"""
# a simulated on-screen keyboard: the visual viewport is k px shorter (own property on the instance shadows the prototype getter), and its resize event fires as a real one does
KB_ON_JS = """(k) => { const vv = window.visualViewport; if (!vv) return null; if (window.__rc1kb === undefined) window.__rc1kb = vv.height; const base = window.__rc1kb;
  Object.defineProperty(vv, 'height', { configurable: true, get: () => base - k }); vv.dispatchEvent(new Event('resize')); return vv.height; }"""
KB_OFF_JS = """() => { const vv = window.visualViewport; if (!vv) return null; delete vv.height; delete window.__rc1kb; vv.dispatchEvent(new Event('resize')); return vv.height; }"""

# the bottom sheet as a user sees it (the CELL sheet is the .bottom-sheet that holds #bottom-sheet-title; the Tools sheet of the toolbar is another .bottom-sheet)
SHEET_JS = """() => { const tt = document.getElementById('bottom-sheet-title'); const s = tt ? tt.closest('.bottom-sheet') : null; const api = window.CalendarBottomSheet; const body = document.body.classList.contains('bottom-sheet-open');
  if (!s) return { exists: false, isOpen: api ? api.isOpen() : null, body };
  const c = s.querySelector('.bottom-sheet__content'); const r = c ? c.getBoundingClientRect() : null; const cs = getComputedStyle(s);
  const btn = s.querySelector('.bottom-sheet__close-btn') || s.querySelector('.bottom-sheet__close'); const br = btn ? btn.getBoundingClientRect() : null;
  const el = br ? document.elementFromPoint(br.left + br.width / 2, br.top + br.height / 2) : null;
  return { exists: true, hiddenAttr: s.hasAttribute('hidden'), cls: s.className, visibility: cs.visibility, display: cs.display, isOpen: api ? api.isOpen() : null, body,
    content: r ? { t: Math.round(r.top), b: Math.round(r.bottom), l: Math.round(r.left), r: Math.round(r.right) } : null, transform: c ? getComputedStyle(c).transform : null,
    vh: innerHeight, vw: innerWidth, title: ((s.querySelector('.bottom-sheet__title') || {}).textContent || '').trim(), closeBtn: !!btn,
    closeBtnHit: !!btn && !!el && (el === btn || btn.contains(el)) }; }"""
SHEET_SHOWN_JS = """() => { const tt = document.getElementById('bottom-sheet-title'); const s = tt ? tt.closest('.bottom-sheet--open') : null; if (!s || s.hasAttribute('hidden')) return false; const c = s.querySelector('.bottom-sheet__content'); if (!c) return false;
  const r = c.getBoundingClientRect(); return getComputedStyle(s).visibility !== 'hidden' && r.height > 0 && r.top < innerHeight && r.bottom > 0 && document.body.classList.contains('bottom-sheet-open'); }"""
# the slide-in has finished (the content is not translated any more): only then is a touch on its controls a fair test
SHEET_SETTLED_JS = """() => { const tt = document.getElementById('bottom-sheet-title'); const s = tt ? tt.closest('.bottom-sheet--open') : null; if (!s) return false; const c = s.querySelector('.bottom-sheet__content');
  return !!c && ['none', 'matrix(1, 0, 0, 1, 0, 0)'].includes(getComputedStyle(c).transform) && c.getBoundingClientRect().bottom <= innerHeight + 1; }"""
SHEET_GONE_JS = """() => { const tt = document.getElementById('bottom-sheet-title'); const s = tt ? tt.closest('.bottom-sheet') : null; const api = window.CalendarBottomSheet;
  return !!s && s.hasAttribute('hidden') && !s.classList.contains('bottom-sheet--open') && !s.classList.contains('bottom-sheet--closing') && !document.body.classList.contains('bottom-sheet-open') && !(api && api.isOpen()); }"""
# close() then open() with the same cell data `gap` ms later: the timing a quick second tap has
SHEET_REOPEN_JS = """async ([gap, sel]) => { const api = window.CalendarBottomSheet; const cell = document.querySelector(sel); const data = api.extractCellData(cell);
  const t0 = performance.now(); api.close(); await new Promise(r => setTimeout(r, gap)); const waited = Math.round(performance.now() - t0); api.open(data); return { waited, hasData: !!data }; }"""
SHEET_OPEN_CLOSE_JS = """([sel]) => { const api = window.CalendarBottomSheet; const cell = document.querySelector(sel); const data = api.extractCellData(cell); api.open(data); api.close(); return true; }"""

VIEWPORTS = {"412": {"width": 412, "height": 915}, "375": {"width": 375, "height": 812}}
KEYBOARD_PX = 340


class Run(B1.Run):
    def __init__(self, ctx):
        super().__init__(ctx)
        for c in RC_CASES:
            self.problems.setdefault(c, [])

    # ------------------------------------------------------------------------------------------------------------ RC1a
    def rc_tap(self, page, row, d, rtl):
        """A touch tap on a free point of a cell -> the ready editor state (the LTR path is the proven helper of UI03f)."""
        if not rtl:
            return self.phone_tap(page, row, d)
        ui.reveal_row(page, row)
        pt = page.evaluate(TOUCH_POINT_DIR_JS, [row, d])
        if not pt.get("found") or pt.get("x") is None:
            diag = page.evaluate("""([r, d]) => { const c = document.querySelector('td[data-row-id="' + r + '"][data-date="' + d + '"]'); if (!c) return null; const b = c.getBoundingClientRect(); const vv = window.visualViewport;
              let sc = c.parentElement; while (sc && !(sc.scrollWidth > sc.clientWidth + 2 && getComputedStyle(sc).overflowX !== 'visible')) sc = sc.parentElement; const lab = c.parentElement.querySelector('td.excel-calendar__row-label');
              const el = document.elementFromPoint(b.left + b.width / 2, b.top + b.height / 2);
              return { cell: [Math.round(b.left), Math.round(b.top), Math.round(b.right), Math.round(b.bottom)], vv: vv ? [vv.offsetLeft, vv.offsetTop, vv.width, vv.height] : null, layout: [innerWidth, innerHeight],
                scroller: sc ? [sc.className.slice(0, 40), Math.round(sc.scrollLeft), sc.scrollWidth, sc.clientWidth] : null, label: lab ? [Math.round(lab.getBoundingClientRect().left), Math.round(lab.getBoundingClientRect().right)] : null,
                atCentre: el ? el.tagName + '.' + String(el.className).slice(0, 40) : null }; }""", [row, d])
            raise AssertionError(f"no free point in {row} {d}: {pt}; {diag}")
        page.locator(ui.cell_selector(row, d)).first.tap(position={"x": pt["dx"], "y": pt["dy"]})
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
        return self.wait_ed_ready(page)

    def tap_action(self, page, action, tag, vrec):
        """A finger on the editor's Save / Cancel, at the place where the button is DRAWN: the layout position of its centre minus the offset of the visual viewport (the screen is
        the visual viewport; after typing, the browser may have panned it sideways on a page that overflows - Playwright's Locator.tap then misses, measured: it reports the textarea
        as intercepting although elementFromPoint at the layout position is the button).  The element that receives the resulting click is recorded and must be the button."""
        pt = page.evaluate(BTN_POINT_JS, action)
        vrec[tag + "/touch"] = pt
        if pt is None:
            raise AssertionError(f"{tag}: no {action} button to touch")
        check(self.problems["RC1a"], pt["hit"] and 0 <= pt["sx"] <= pt["vw"] and 0 <= pt["sy"] <= pt["vh"], f"{tag}: the {action} button is not under a point of the screen: {pt}")
        page.evaluate("() => { window.__rc1hit = null; document.addEventListener('click', e => { const b = e.target.closest && e.target.closest('[data-ft-action]');"
                      " window.__rc1hit = b ? b.getAttribute('data-ft-action') : (e.target.tagName + '.' + String(e.target.className).slice(0, 30)); }, { capture: true, once: true }); }")
        page.touchscreen.tap(pt["sx"], pt["sy"])
        got = ui.observe(page, "() => window.__rc1hit !== null && window.__rc1hit !== undefined", ms=3000)
        hit = page.evaluate("() => window.__rc1hit") if got else None
        vrec[tag + "/clickTarget"] = hit
        if hit != action:
            vrec[tag + "/tapDiag"] = page.evaluate(GEO_DIAG_JS)
        check(self.problems["RC1a"], hit == action, f"{tag}: the touch at screen ({pt['sx']:.0f}, {pt['sy']:.0f}) clicked {hit!r}, expected the {action} button (visual viewport offset {pt['ox']}, {pt['oy']})")

    @staticmethod
    def box_problems(geo):
        """What is wrong with the editor's box: it must be the visual viewport, and Save / Cancel must lie inside it and be what a touch at their centre hits."""
        out = []
        vv, ov = geo["vv"], geo["overlay"]
        if vv is None or ov is None:
            return [f"no visual viewport / no editor: vv={vv} overlay={ov}"]
        x0, y0, x1, y1 = round(vv["ox"]), round(vv["oy"]), round(vv["ox"] + vv["w"]), round(vv["oy"] + vv["h"])
        if not geo["fullscreen"]:
            out.append("the editor is not the full-screen one")
        if abs(ov["l"] - x0) > 1 or abs(ov["t"] - y0) > 1 or abs(ov["r"] - x1) > 1 or abs(ov["b"] - y1) > 1:
            out.append(f"the editor box {ov} is not the visual viewport ({x0},{y0})-({x1},{y1})")
        for k, label in (("commit", "Save"), ("escape", "Cancel")):
            b, h = geo[k], geo[k + "Hit"]
            if b is None:
                out.append(f"the {label} button is missing")
                continue
            if b["l"] < x0 - 1 or b["r"] > x1 + 1 or b["t"] < y0 - 1 or b["b"] > y1 + 1:
                out.append(f"{label} {b} is not inside the visual viewport ({x0},{y0})-({x1},{y1})")
            if not h or not h["ok"]:
                out.append(f"a touch at the centre of {label} hits {h and h['under']} instead of the button")
        return out

    def variant(self, P, rec, name, persona, vkey, culture, row, st_id, d):
        rtl = culture == "he-IL"
        vp = VIEWPORTS[vkey]
        vrec = rec.setdefault(name, {})
        self.pace(persona, 25)
        page, net, log = self.shifts(persona, f"rc1a-{name}", start=self.e(0), culture=culture, **dict(self.PHONE, viewport=vp))
        with Section(P, f"RC1a/{name}/page"):
            facts = page.evaluate("() => ({ dir: document.documentElement.getAttribute('dir'), layoutW: innerWidth, vvW: visualViewport.width, vvH: visualViewport.height, "
                                  "docScrollW: document.documentElement.scrollWidth, touch: navigator.maxTouchPoints })")
            vrec["page"] = facts
            check(P, facts["dir"] == ("rtl" if rtl else "ltr"), f"{name}: page dir is {facts['dir']!r}")
            check(P, abs(facts["vvW"] - vp["width"]) <= 1 and facts["touch"] > 0, f"{name}: the emulated screen is {facts}")
        with Section(P, f"RC1a/{name}/free-text-mode"):
            self.phone_mode(page, "freeText", P)
        stored = None                                           # what the cell holds in the DB (None = no row)
        for kb in (False, True):
            for action in ("escape", "commit"):
                tag = f"{name}/{'kb' if kb else 'nokb'}/{action}"
                with Section(P, f"RC1a/{tag}"):
                    page.evaluate(KB_OFF_JS)                    # a failed earlier iteration may have left the simulated keyboard / an open editor behind
                    self.close_all(page)
                    st = self.rc_tap(page, row, d, rtl)
                    check(P, st["fullscreen"], f"{tag}: a tap did not open the full-screen editor: {st['rect']}")
                    want = f"{self.rlabel(page, row)}, {self.day_label(page, d)}"
                    vrec[tag + "/where"] = st["where"]
                    check(P, st["where"] == want, f"{tag}: the tap opened the editor of {st['where']!r}, expected {want!r}")
                    if kb:
                        h = page.evaluate(KB_ON_JS, KEYBOARD_PX)
                        check(P, ui.observe(page, BOX_FOLLOWS_JS, ms=4000), f"{tag}: the editor did not follow the simulated keyboard (visual viewport height {h})")
                    geo = page.evaluate(GEO_JS)
                    vrec[tag] = geo
                    for m in self.box_problems(geo):
                        check(P, False, f"{tag}: {m}")
                    ui.shot(page, "rc1a-" + tag.replace("/", "-"))
                    mark = log.mark()
                    if action == "escape":
                        page.keyboard.type("zzz")
                        self.tap_action(page, "escape", tag, vrec)
                        check(P, self.wait_ed_gone(page, ms=4000), f"{tag}: Cancel by touch did not close the editor: {self.ed(page)}")
                        check(P, not log.posts(mark), f"{tag}: Cancel wrote {log.posts(mark)}")
                    else:
                        text = f"rc1a {name} {'kb' if kb else 'nokb'}"
                        page.keyboard.press("Control+a")
                        page.keyboard.type(text)
                        with ui.wait_response(page, "Annotations/FreeText", method="POST") as info:
                            self.tap_action(page, "commit", tag, vrec)
                        check(P, info.value.status == 200, f"{tag}: the Save button answered {info.value.status}")
                        check(P, self.wait_ed_gone(page, ms=6000), f"{tag}: the editor did not close after Save")
                        stored = text
                    row_db = self.ft("slot", d, st_id)
                    check(P, (row_db["Text"] if row_db else None) == stored, f"{tag}: stored text {row_db} expected {stored!r}")
                    if kb:
                        page.evaluate(KB_OFF_JS)
                        ui.observe(page, "() => !document.querySelector('.cal-ft-editor') || Array.from(document.querySelectorAll('.cal-ft-editor')).every(e => e.getBoundingClientRect().height === 0 || getComputedStyle(e).display === 'none')", ms=2000)
                    self.idle(page)
        with Section(P, f"RC1a/{name}/restore-mode"):
            page.evaluate(KB_OFF_JS)
            self.close_all(page)
            self.phone_mode(page, "regular", P)

    def case_rc1a(self):
        P, rec = self.problems["RC1a"], self.ev["cases"].setdefault("RC1a", {})
        i = self.ids
        # one cell per screen (week b, days 5 / 6; the existing UI03f / UI03g use day 3 / 4 of the night row).  The he-IL screens use OTHER, the persona of the he-IL case UI03e, and come
        # last: a he-IL page stores the persona's language (the run's language restore puts it back), and a later en page of the same persona would then be RTL
        only = [v.strip() for v in str(self.ctx.args.get("variants") or "").split(",") if v.strip()]       # a development filter: --arg variants=412-en,375-he
        for name, persona, vkey, culture, row, st_id, d in (("412-en", WRITER, "412", None, self.MOR, i.st_morning, self.e(5)),
                                                           ("375-en", B1.OTHER, "375", None, self.AFT, i.st_afternoon, self.e(5)),
                                                           ("412-he", B1.OTHER, "412", "he-IL", self.NIG, i.st_night, self.e(5)),
                                                           ("375-he", B1.OTHER, "375", "he-IL", self.MOR, i.st_morning, self.e(6))):
            if not only or name in only:
                self.variant(P, rec, name, persona, vkey, culture, row, st_id, d)

    # ------------------------------------------------------------------------------------------------------------ RC1b
    def case_rc1b(self):
        P, rec = self.problems["RC1b"], self.ev["cases"].setdefault("RC1b", {})
        i = self.ids
        row = f"user-{i.employee}"
        self.pace(WRITER, 20)
        page = self.page(WRITER, "rc1b")
        with Section(P, "RC1b/next7"):
            ui.goto(page, f"/Calendar/Overview?Start={self.w.d(0)}&ViewMode=next7")
            ui.wait_realtime(page)
            self.ensure_regular(page)
            facts = page.evaluate(GRID_FACTS_JS)
            first, last = facts["dates"][0], facts["dates"][-1]
            served = page.evaluate("() => fetch(location.href, { credentials: 'same-origin' }).then(r => r.text()).then(t => ({ n: (t.match(/data-cal-nav=/g) || []).length, len: t.length }))")
            dom_n = page.evaluate("() => document.querySelectorAll('[data-cal-nav]').length")
            rec["next7"] = {"dates": [first, last], "servedHtml": served, "domNavAttrs": dom_n, "url": ui.path_of(page.url)}
            check(P, len(facts["dates"]) == 7, f"next7 shows {len(facts['dates'])} days: {facts['dates']}")
            check(P, served["n"] == 0 and dom_n == 0, f"next7: the served HTML carries data-cal-nav {served['n']}x, the DOM {dom_n}x (expected none)")
            ui.reveal_row(page, row)
            for label, date, key in (("last day / ArrowRight", last, "ArrowRight"), ("first day / ArrowLeft", first, "ArrowLeft")):
                page.focus(ui.cell_selector(row, date))
                origin, url0 = ui.doc_origin(page), page.url
                page.keyboard.press(key)
                moved = ui.observe(page, RELOADED_JS, arg=origin, ms=3000)
                focus = page.evaluate(FOCUS_CELL_JS)
                rec["next7"][label] = {"reloaded": moved, "focus": focus, "urlSame": page.url == url0}
                check(P, not moved and page.url == url0 and focus.get("date") == date and focus.get("row") == row,
                      f"next7 {label}: reloaded={moved}, url changed={page.url != url0}, focus={ascii(focus)}")
        with Section(P, "RC1b/week-control"):
            ui.goto(page, f"/Calendar/Overview?Start={self.w.d(0)}&ViewMode=week")
            ui.wait_realtime(page)
            facts = page.evaluate(GRID_FACTS_JS)
            first, last = facts["dates"][0], facts["dates"][-1]
            served = page.evaluate("() => fetch(location.href, { credentials: 'same-origin' }).then(r => r.text()).then(t => ({ n: (t.match(/data-cal-nav=/g) || []).length }))")
            tb = page.evaluate("() => ({ prev: (document.querySelector('[data-cal-nav=\"prev\"]') || {}).href || null, next: (document.querySelector('[data-cal-nav=\"next\"]') || {}).href || null })")
            rec["week"] = {"dates": [first, last], "servedNav": served["n"], "toolbar": tb}
            check(P, served["n"] == 2 and tb["prev"] and tb["next"], f"week: the period links lost their data-cal-nav ({served['n']}x): {tb}")
            ui.reveal_row(page, row)
            page.focus(ui.cell_selector(row, last))
            origin = ui.doc_origin(page)
            page.keyboard.press("ArrowRight")
            moved = ui.observe(page, RELOADED_JS, arg=origin, ms=10000)
            ui.wait_new_document(page, origin) if moved else None
            facts2 = page.evaluate(GRID_FACTS_JS) if moved else None
            focus = page.evaluate(FOCUS_CELL_JS) if moved else None
            rec["week"]["afterArrow"] = {"reloaded": moved, "dates": facts2 and [facts2["dates"][0], facts2["dates"][-1]], "focus": focus, "url": ui.path_of(page.url) + "?" + page.url.partition("?")[2]}
            check(P, moved, "week: ArrowRight on the last day did not go to the next period (no new document)")
            if moved:
                check(P, facts2 is not None and facts2["dates"][0] > last, f"week: after ArrowRight the grid still starts on {facts2 and facts2['dates'][0]} (last day was {last})")
                check(P, bool(focus) and focus.get("isCell") and focus.get("date") == facts2["dates"][0], f"week: the focus after the crossing is {ascii(focus)}, expected a cell of the first day {facts2['dates'][0]}")

    # ------------------------------------------------------------------------------------------------------------ RC1c
    def sheet(self, page):
        return page.evaluate(SHEET_JS)

    def case_rc1c(self):
        P, rec = self.problems["RC1c"], self.ev["cases"].setdefault("RC1c", {})
        row, d = self.MOR, self.e(5)
        sel = ui.cell_selector(row, d)
        self.pace(WRITER, 20)
        page, net, log = self.shifts(WRITER, "rc1c", start=self.e(0), **self.PHONE)
        rec["gaps"] = {}

        def tap_open():
            ui.reveal_row(page, row)
            pt = page.evaluate(B1.TOUCH_POINT_JS, [row, d])
            if not pt.get("found") or pt.get("x") is None:
                raise AssertionError(f"no free point in {row} {d}: {pt}")
            page.locator(sel).first.tap(position={"x": pt["dx"], "y": pt["dy"]})
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
            check(P, ui.observe(page, SHEET_SHOWN_JS, ms=4000), f"the sheet opened by a tap is not shown: {self.sheet(page)}")
            check(P, ui.observe(page, SHEET_SETTLED_JS, ms=4000), f"the sheet opened by a tap did not finish sliding in: {self.sheet(page)}")

        def close_by_touch(tag):
            st = self.sheet(page)
            check(P, st["closeBtn"] and st["closeBtnHit"], f"{tag}: the sheet's close button is not what a touch at its centre hits: {st}")
            page.locator(".bottom-sheet--open .bottom-sheet__close-btn, .bottom-sheet--open .bottom-sheet__close").first.tap()
            t0 = time.monotonic()
            gone = ui.observe(page, SHEET_GONE_JS, ms=3000)
            rec.setdefault("closeSeconds", []).append(round(time.monotonic() - t0, 2))
            check(P, gone, f"{tag}: after a touch on the close button the sheet did not hide / unlock the page: {self.sheet(page)}")

        with Section(P, "RC1c/baseline-open-close"):
            tap_open()
            rec["opened"] = self.sheet(page)
            close_by_touch("baseline")
        for gap in (0, 50, 100, 250):
            with Section(P, f"RC1c/reopen-{gap}ms"):
                tap_open()
                timing = page.evaluate(SHEET_REOPEN_JS, [gap, sel])
                check(P, timing["hasData"], f"gap {gap}: extractCellData returned nothing")
                shown_at_once = ui.observe(page, SHEET_SHOWN_JS, ms=1500)
                page.wait_for_timeout(700)                       # a sleep on purpose: the stale hide of the old close() was due 300 ms after it - the sheet must still be there
                st = self.sheet(page)
                rec["gaps"][str(gap)] = {"timing": timing, "shownBeforeStaleTimer": shown_at_once, "after700": st}
                check(P, shown_at_once, f"gap {gap}: the re-opened sheet was not shown")
                check(P, ui.observe(page, SHEET_SHOWN_JS, ms=300) and st["isOpen"] and st["body"] and not st["hiddenAttr"] and "bottom-sheet--open" in st["cls"] and "bottom-sheet--closing" not in st["cls"],
                      f"gap {gap}: 0.7 s after the re-open the sheet is not shown / open / page-locked: {st}")
                check(P, st["content"] is not None and st["content"]["t"] < st["vh"] and st["content"]["b"] > 0 and st["transform"] in ("none", "matrix(1, 0, 0, 1, 0, 0)"),
                      f"gap {gap}: the sheet content is off screen or still translated: {st}")
                close_by_touch(f"gap {gap}")
                self.idle(page)
        with Section(P, "RC1c/open-then-close-at-once"):
            ui.reveal_row(page, row)
            page.evaluate(SHEET_OPEN_CLOSE_JS, [sel])
            page.wait_for_timeout(700)                           # a sleep on purpose: the opening frame must not have opened it, the hide timer must have run
            st = self.sheet(page)
            rec["openThenClose"] = st
            check(P, ui.observe(page, SHEET_GONE_JS, ms=1500), f"open() + immediate close() left the sheet open / page locked: {st}")
        with Section(P, "RC1c/after-the-races"):
            tap_open()
            close_by_touch("after the races")

    # ------------------------------------------------------------------------------------------------------------ RC1d
    def day_label(self, page, date):
        return page.evaluate("(d) => { const h = document.querySelector('th.excel-calendar__header-day[data-date=\"' + d + '\"]'); if (!h) return null;"
                             " const t = e => e ? e.textContent.replace(/\\s+/g, ' ').trim() : ''; return (t(h.querySelector('.excel-calendar__day-name')) + ' ' + t(h.querySelector('.excel-calendar__day-date'))).trim(); }", date)

    def chip_name(self, page, row, date):
        return page.evaluate("([r, d]) => { const n = document.querySelector('td[data-row-id=\"' + r + '\"][data-date=\"' + d + '\"] .excel-calendar__assignment .excel-calendar__assignment-name');"
                             " return n ? n.textContent.replace(/\\s+/g, ' ').trim() : null; }", [row, date])

    def chip_editor(self, page, row, date, expect_text, expect_where, P, tag, rec):
        """Click the indicator of the chip in ``row`` / ``date``: the editor shows ``expect_text`` and is named ``expect_where`` (header and accessible name)."""
        ui.reveal_row(page, row)
        chips = page.evaluate(CHIP_IND_JS, [row, date])
        check(P, len(chips) == 1 and not chips[0]["hidden"], f"{tag}: the cell shows the indicator(s) {chips}")
        page.locator(f'td[data-row-id="{row}"][data-date="{date}"] .cal-ctx-ind').first.click()
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
        st = self.wait_ed_ready(page)
        rec[tag] = {"where": st["where"], "label": st["label"], "level": st["level"]}
        check(P, st["value"] == expect_text, f"{tag}: the editor holds {st['value']!r}, expected the linked text")
        check(P, st["where"] == expect_where, f"{tag}: the editor header reads {st['where']!r}, expected {expect_where!r}")
        check(P, expect_where in (st["label"] or ""), f"{tag}: the accessible name {st['label']!r} lacks {expect_where!r}")
        page.keyboard.press("Escape")
        check(P, self.wait_ed_gone(page), f"{tag}: the editor did not close on Escape")

    def case_rc1d(self):
        P, rec = self.problems["RC1d"], self.ev["cases"].setdefault("RC1d", {})
        i = self.ids
        d_slot, d_person = self.e(1), self.e(2)
        dana = f"user-{i.subject}"
        slot_text, person_text = self.tag("rc1 slot text"), self.tag("rc1 person day text")
        self.pace(WRITER, 40)
        page, net, log = self.shifts(WRITER, "rc1d-en", mode="shift", start=self.e(0))
        with Section(P, "RC1d/fixtures"):
            self.fx.assign(page, "rc1d-a", i.st_morning, self.w.day(8), i.subject)
            self.fx.assign(page, "rc1d-b", i.st_morning, self.w.day(9), i.subject)
            self.fresh(page)
            st = self.open_cell_editor(page, self.MOR, d_slot)
            check(P, self.type_save(page, slot_text) == 200, "saving the slot text did not answer 200")
            self.wait_ed_gone(page)
            page, net, log = self.shifts(WRITER, "rc1d-en", mode="user", start=self.e(0))
            ui.reveal_row(page, dana)
            st = self.open_cell_editor(page, dana, d_person)
            check(P, self.type_save(page, person_text) == 200, "saving the person-day text did not answer 200")
            self.wait_ed_gone(page)
            check(P, (self.ft("slot", d_slot, i.st_morning) or {}).get("Text") == slot_text and (self.ft("person", d_person, i.subject) or {}).get("Text") == person_text,
                  "the two texts are not stored")
        for lang, culture, key in (("en", None, "rc1d-en"), ("he", "he-IL", "rc1d-he")):
            with Section(P, f"RC1d/{lang}/by-person-chip-names-the-shift"):
                if culture:
                    self.pace(WRITER, 25)
                page, net, log = self.shifts(WRITER, key, mode="user", start=self.e(0), culture=culture)
                if culture:
                    check(P, page.evaluate("() => document.documentElement.getAttribute('dir')") == "rtl", f"{lang}: the page is not RTL")
                shift_name = self.chip_name(page, dana, d_slot)
                day = self.day_label(page, d_slot)
                rec[f"{lang}ByPerson"] = {"chipName": shift_name, "day": day}
                check(P, bool(shift_name) and bool(day), f"{lang}: no shift name / day label read ({shift_name!r}, {day!r})")
                self.chip_editor(page, dana, d_slot, slot_text, f"{shift_name}, {day}", P, f"{lang}ByPersonChipEditor", rec)
            with Section(P, f"RC1d/{lang}/by-person-pencil-still-names-the-row"):
                st = self.open_cell_editor(page, dana, d_person)
                row_label = self.rlabel(page, dana)
                day2 = self.day_label(page, d_person)
                rec[f"{lang}PersonCell"] = {"where": st["where"]}
                check(P, st["where"] == f"{row_label}, {day2}", f"{lang}: the person's own cell editor reads {st['where']!r}, expected {row_label!r}, {day2!r}")
                page.keyboard.press("Escape")
                self.wait_ed_gone(page)
            with Section(P, f"RC1d/{lang}/by-shift-chip-names-the-person"):
                page, net, log = self.shifts(WRITER, key, mode="shift", start=self.e(0), culture=culture)
                person = self.chip_name(page, self.MOR, d_person)
                day2 = self.day_label(page, d_person)
                rec[f"{lang}ByShift"] = {"chipName": person, "day": day2}
                check(P, bool(person) and bool(day2), f"{lang}: no person name / day label read ({person!r}, {day2!r})")
                self.chip_editor(page, self.MOR, d_person, person_text, f"{person}, {day2}", P, f"{lang}ByShiftChipEditor", rec)
            with Section(P, f"RC1d/{lang}/by-shift-slot-cell-still-names-the-row"):
                st = self.open_cell_editor(page, self.MOR, d_slot)
                row_label = self.rlabel(page, self.MOR)
                day1 = self.day_label(page, d_slot)
                check(P, st["where"] == f"{row_label}, {day1}", f"{lang}: the slot cell editor reads {st['where']!r}, expected {row_label!r}, {day1!r}")
                page.keyboard.press("Escape")
                self.wait_ed_gone(page)


CASE_FN = {c: f"case_{c.lower()}" for c in RC_CASES}


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity(__file__))
    here = os.path.dirname(os.path.abspath(__file__))
    with open(os.path.join(here, "b1_kit.py"), "rb") as f:
        ev["b1KitSha256"] = hashlib.sha256(f.read()).hexdigest()
    by_lower = {c.lower(): c for c in RC_CASES}
    wanted = [by_lower.get(c.strip().lower(), c.strip()) for c in (ctx.args.get("cases") or ",".join(RC_CASES)).split(",") if c.strip()]
    bad = [c for c in wanted if c not in RC_CASES]
    if bad:
        raise common.ConfigError(f"--arg cases={ctx.args.get('cases')}: unknown case(s) {bad}; known: {list(RC_CASES)}")
    partial = set(wanted) != set(RC_CASES)
    ev["casesRequested"], ev["partialRun"] = wanted, partial
    r.initial_switch = r.switch_row()
    ev["initialSwitch"] = r.initial_switch
    ev["otherLaneBefore"] = B1.K.other_lane()
    before = after = leftovers = None
    timing = {}
    try:
        with Section(r.problems["setup"], "setup"):
            before = db.table_digests(B1_TABLES)
            ev["auditBefore"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
            # minified at build time: property names and string literals stay (the two exports below are new in FX-UI-A items 1 and 4)
            served = {"calendar-freetext-editor.js:fullscreenBox": ui.served_literal("/js/calendar-freetext-editor.js", "fullscreenBox"),
                      "calendar-freetext-editor.js:linkedNameOf": ui.served_literal("/js/calendar-freetext-editor.js", "linkedNameOf")}
            ev["servedLiterals"] = served
            check(r.problems["setup"], all(served.values()), f"setup: the served scripts lack the literals of this build: {served}")
        with Section(r.problems["setup"], "setup/switch-on"):
            if r.switch_row() is not True:
                r.set_switch(True)
            r.switch_on = True
        for c in wanted:
            t0 = time.monotonic()
            with Section(r.problems[c], f"{c}/case"):
                getattr(r, CASE_FN[c])()
            timing[c] = round(time.monotonic() - t0, 1)
            try:
                r.reset_page_state()
            except Exception as ex:  # noqa: BLE001 - recorded
                r.problems[c].append(f"{c}: closing what the case left open failed: {err_text(ex)}")
    finally:
        ev["timingSeconds"] = timing
        for k in list(r.pages):
            r.drop_page(*k)
        try:
            if r.initial_switch is not None and r.switch_row() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
            elif r.initial_switch is None and r.switch_row():
                r.set_switch(False)
        except Exception as ex:  # noqa: BLE001 - recorded: the cleanup must still run
            r.problems["setup"].append(f"the switch was not put back to {r.initial_switch}: {err_text(ex)}")
        try:
            leftovers = r.remove_b1_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err_text(ex)}
        try:
            r.restore_languages()
        except Exception as ex:  # noqa: BLE001 - recorded
            r.problems["setup"].append(f"the language restore failed: {err_text(ex)}")
        after = db.table_digests(B1_TABLES)
        ev["finalSwitch"] = r.switch_row()
        ev["auditAfter"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
        ev["otherLaneAfter"] = B1.K.other_lane()
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    cases = {}
    for case in ("setup",) + RC_CASES:
        probs = r.problems[case]
        ran = case == "setup" or case in wanted
        cases[case] = {"result": ("PASS" if not probs else "FAIL") if ran else "NOT RUN", "problems": probs, "what": DESC.get(case)}
    for c, v in cases.items():
        r.ev["cases"].setdefault(c, {}).update(v)
    problems = [p for c, probs in r.problems.items() if c in cases for p in probs]
    if r.page_errors:
        problems.append(f"uncaught page errors: {r.page_errors[:5]}")
    if r.dialogs:
        problems.append(f"native dialogs opened: {r.dialogs[:5]}")
    stray = [u for u in r.unloads if not u["expected"]]
    if stray:
        problems.append(f"unexpected beforeunload prompts: {stray[:5]}")
    if r.console_errors:
        problems.append(f"console errors: {r.console_errors[:5]}")
    if r.unexpected:
        problems.append(f"unexpected failed requests ({len(r.unexpected)}): {r.unexpected[:6]}")
    if r.csp:
        problems.append(f"CSP reports: {r.csp[:3]}")
    if leftovers and "cleanupFailed" in leftovers:
        problems.append(f"the cleanup itself failed: {leftovers['cleanupFailed']}")
    elif leftovers and any(v for k, v in leftovers.items() if isinstance(v, int)):
        problems.append(f"cleanup left fixtures behind: {leftovers}")
    if diff:
        problems.append(f"the DB digest of the touched tables differs after the clean-up: {diff}")
    if r.initial_switch is not None and r.switch_row() != r.initial_switch:
        problems.append(f"the switch is {r.switch_row()}, it was {r.initial_switch} when the run started")
    for persona, rec in (ev.get("languages") or {}).items():
        if rec.get("error") or rec.get("after") != rec.get("target"):
            problems.append(f"the stored language of {persona} is {rec.get('after')}, expected {rec.get('target')} ({rec.get('error', '')})")
    if partial:
        problems.append(f"PARTIAL RUN ({wanted}): a development run, not a verdict")
    ev["problems"] = problems
    ev["pageErrors"], ev["dialogs"], ev["consoleErrors"] = r.page_errors, r.dialogs, r.console_errors
    ev["unexpectedFailures"] = r.unexpected
    ev["deliberateFailures"] = {f"{m} {p} {s}": n for (m, p, s), n in r.deliberate.items()}
    ev["abortedRequests"] = {"count": r.aborted, "first": r.aborted_urls}
    ev["rateLimited429"] = r.rate_limited
    ctx.save("evidence", ev)
    sha7 = (ctx.cfg.build_sha or "unknown")[:7]
    summary = {c: v["result"] for c, v in cases.items()}
    assert not problems, f"{len(problems)} problem(s) on build {sha7} (cases: " + ", ".join(f"{c}={s}" for c, s in summary.items()) + "):\n  - " + "\n  - ".join(problems[:150])
    return {"build": sha7, "cases": summary, "cleanup": leftovers}
