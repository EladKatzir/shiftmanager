"""EVT-02-FX browser proof (behind ``FF_CALENDAR_ANNOTATIONS``, switch ON): a chip's shift name keeps a readable start beside a long assignment note, the note gives way first,
no control is pushed out of the chip, and Latin / Hebrew user text on the opposite-direction page is cut at its END (not its head).

The fix is CSS only, in ``wwwroot/css/calendar-annotations.css`` (section "EVT-02-FX", served minified):
  * the name starts from ``flex-basis: 3ch`` (a soft floor: grow 1 / shrink 1 are calendar.css's), the note has ``flex-shrink: 1000`` and ``max-inline-size: 50%``;
    both rules are scoped ``:not(.chip-commitment):not(.chip-home)`` and sit under ``.excel-calendar[data-annotations-enabled]``;
  * ``unicode-bidi: plaintext`` on the chip's name, trainee name and (not on the commitment chip) note.
Before it a long note took the whole row and the name was 0 px wide (``user-74`` 2026-12-22, note ``EVT02 F shift note 'q'``, ~101 px natural).

The test runs on the ISOLATED instance and its database only, on ONE build per run (``--arg role=A|B``; default: from git ancestry of the running build, B = it holds
fix commit ``5aa2714``).  A = the build before the fix (``0da4d64``): every assertion below about the fix FAILS there (that is the RED); B = the head: GREEN.  The same
fixtures, the same measurements, the same assertions on both.

Fixtures (every row carries the run label ``QA-evt02fx-<run id>``; ``d+n`` = ``n`` days after the first clean week's Sunday; Dana = ``alhut1_tzafona``, Avi = ``alhut2_tzafona``,
Alhut job type of molecule "Oren"; the product's own ``AssignEmployee`` creates every assignment, raw labelled writes only set what the product cannot: notes, the trainee, the HOME row):
  d+0  Dana  HOME row with an assignment note                      (the HOME chip: not touched by the fix)
  d+1  Dana  MORNING, long note, IsTraineeShift (the trainee badge), slot Cell Note on MORNING d+1 (its context indicator is lit)
  d+2  Dana  MORNING, long note ``EVT02 F shift note 'q'``, slot Cell Note on MORNING d+2 (indicator lit)     = rr1's chip F
  d+3  Dana  MORNING, long note, no Cell Note (no indicator)       = the hover ``+ x`` chip
  d+4  Dana  AFTERNOON, short note ``Early``                        (name takes the leftover)
  d+5  Dana  AFTERNOON, no note                                     (no-note chip: A and B equal)
  d+6  Dana  MORNING, Hebrew note                                   (plaintext on the English page)
  d+2  Avi   AFTERNOON + a trainee (the two-cube chip), long note
  the two slot Cell Notes go in through ``POST /Api/Calendar/Annotations/Note`` (kind ``slot``)

What is measured, in 4 browser contexts (1440 px fine pointer EN/LTR, 1440 px HE/RTL, 412 px touch (has_touch + is_mobile, ``pointer: coarse``) EN, 412 px touch HE), Chromium:
  P  Served CSS literals (minified): ``flex-basis:3ch``, ``flex-shrink:1000``, ``max-inline-size:50%``, ``unicode-bidi:plaintext``, the ``:not(.chip-commitment):not(.chip-home)`` chains,
     NO ``min-inline-size:3ch``, no ``:hover`` / ``pointer`` / ``@media`` around those rules.  Switch OFF: stylesheet not linked, name ``flexBasis`` ``0%``.
  S  Computed styles of the chips (name grow / shrink / basis = 3ch, note shrink / max), HOME and commitment chips equal calendar.css.
  W  Pixel widths of name / note / spill (a control outside the chip's content box) of REAL chips at the page's real column width and with the column forced to the
     content widths of the rr1 review (week 94 / 66, month 44 / 42, touch 86 / 58): real mouse hover (fine pointer) or no pointer, the real indicator, the real badge.
     Each state is compared (1) with the "today" layout of THE SAME DOM (name ``flexBasis 0%``, note ``flexShrink 1`` / ``maxInlineSize 100%`` set inline): spill <= today's, name >= today's;
     (2) with the CSS Flexbox 9.7 model of the fix built from the measured inputs (ch, the note's natural width, the control widths);
     (3) with the numbers of ``review-EVT-02-FX-rr1.md`` when the inputs match theirs (ch 6.7, note 101 px).
  X  Sweep (in-page, synthetic chips cloned from the real one): widths 30..138, 8 note lengths, the control sets of the context; fix vs today on the same DOM:
     fix spill <= today's, fix name >= today's, note <= 50 % of the content box, name >= min(3ch, room).
  B  Bidi: ``unicodeBidi`` is ``plaintext`` on the name / trainee name / note, an overflowing text keeps its head and loses its tail, its start sits flush at its own side.
  Q  Hygiene: rows removed, DB digests equal, the switch and the users' languages restored; a missing fixture FAILS.

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane N --only "evt02fx*" [--arg role=A|B] [--arg firefox=1] [--arg contexts=fineEN,fineHE,touchEN,touchHE]`` (``contexts`` narrows a debugging run; the runs
of record use all four).  ``firefox=1`` repeats the fine-pointer suite with an installed Firefox binary
(``executable_path`` of the newest ``firefox-*`` under ``%LOCALAPPDATA%\\ms-playwright``; the installed revision may differ from the one this Playwright version expects, which is recorded).
Evidence: ``test_evt02fx_chip_layout_evidence.json`` (+ ``_states.json``), screenshots of the chips.
"""
import glob
import hashlib
import json
import os
import re
import subprocess
import sys

import common
import db
import scn
import ui
from common import ConfigError
from evt_details_kit import GRID_JS, DetailsRun, has_table, now_text
from probe_kit import Section, check, restore_preferred_language, set_culture

TAGS = ("evt-02-fx", "layout", "chip", "rtl", "css")
DEFAULT = False

FIX_COMMIT = "5aa2714"        # EVT-02-FX fix 1 (the soft floor): a build that holds it is role B
LONG_NOTE = "EVT02 F shift note 'q'"          # ~101 px natural at the chip's note font (rr1's note)
SHORT_NOTE = "Early"
HEB_NOTE = "הערה ארוכה מאוד לבדיקת הקיצוץ"
HOME_NOTE = "EVT02FX home note that is long"
CSS_PATH = "/css/calendar-annotations.css"

# rr1 inputs (review-EVT-02-FX-rr1.md): ch 6.7 px, note 101 px natural, name basis 3ch = 20.1, controls indicator 14 (24 coarse), + / x 18 (shrink 0), badge 22 (min 16)
RR1_CH, RR1_NOTE = 6.7, 101.0
GAP = 4.0
BADGE_BASIS, BADGE_MIN = 22.0, 16.0
TOL = 0.6                      # rr1's own tolerance for the week numbers
MODEL_TOL = 0.8                # browser vs the Flexbox model (1/64 px layout units, sub-pixel font metrics)

# rr1 tables (name, note, spill) by (family, content width, state); a tuple of tuples = "either of these" (rr1: the browser round decides)
RR1 = {
    ("week", 94, "none"): (43.0, 47.0, 0.0), ("week", 94, "ind"): (25.0, 47.0, 0.0), ("week", 94, "hover"): (20.1, 25.9, 0.0),
    ("week", 94, "hover_ind"): (20.1, 7.9, 0.0), ("week", 94, "badge_ind"): (20.1, 25.9, 0.0),
    ("week", 66, "none"): (29.0, 33.0, 0.0), ("week", 66, "ind"): (20.1, 23.9, 0.0), ("week", 66, "hover"): (18.0, 0.0, 0.0),
    ("week", 66, "hover_ind"): (0.0, 0.0, 0.0), ("week", 66, "badge_ind"): ((19.1, 0.0, 0.0), (18.0, 0.0, 0.0)),
    ("touch", 86, "touch_ind"): (20.1, 11.9, 0.0), ("touch", 58, "touch_ind"): (4.0, 0.0, 0.0),
    ("month", 44, "ind"): (20.1, 1.9, 0.0), ("month", 42, "ind"): (20.0, 0.0, 0.0),
    ("month", 44, "hover"): (0.0, 0.0, 4.0), ("month", 42, "hover"): (0.0, 0.0, 6.0),
    ("month", 44, "hover_ind"): (0.0, 0.0, 22.0), ("month", 42, "hover_ind"): (0.0, 0.0, 24.0),
    ("month", 44, "badge_ind"): ((2.0, 0.0, 0.0), (0.0, 0.0, 4.0)), ("month", 42, "badge_ind"): ((0.0, 0.0, 0.0), (0.0, 0.0, 4.0)),
    ("monthtouch", 44, "touch_ind"): (0.0, 0.0, 10.0), ("monthtouch", 42, "touch_ind"): (0.0, 0.0, 12.0),
    ("monthtouch", 44, "touch_badge_ind"): (0.0, 0.0, 8.0), ("monthtouch", 42, "touch_badge_ind"): (0.0, 0.0, 10.0),
}

# the controls each state shows, in DOM order after the name and the note: kinds of the chip's visible flex items
STATE_KINDS = {
    "none": ["name", "note"], "ind": ["name", "note", "ind"], "hover": ["name", "note", "plus", "x"], "hover_ind": ["name", "note", "plus", "x", "ind"],
    "badge_ind": ["name", "note", "badge", "ind"], "touch": ["name", "note", "plus"], "touch_ind": ["name", "note", "plus", "ind"],
    "touch_badge_ind": ["name", "note", "badge", "ind"],
}


# ---------------------------------------------------------------------------------------------------------------------------------
# CSS Flexbox 9.7 model of the fixed chip
# ---------------------------------------------------------------------------------------------------------------------------------
def flex_resolve(items, inner):
    """CSS Flexbox 9.7 "resolve the flexible lengths", single line.  ``items``: dicts with basis, grow, shrink, min, max (None = no max); ``inner`` = the free space the
    items and their gaps share (container content width - gaps).  Returns the target main sizes."""
    n = len(items)
    inf = float("inf")
    base = [float(it["basis"]) for it in items]
    mx = [inf if it.get("max") is None else float(it["max"]) for it in items]
    mn = [float(it.get("min", 0.0)) for it in items]
    hyp = [min(max(base[i], mn[i]), mx[i]) for i in range(n)]
    growing = sum(hyp) < inner
    frozen = [False] * n
    target = list(base)
    for i, it in enumerate(items):
        if (growing and (it["grow"] == 0 or base[i] > hyp[i])) or (not growing and (it["shrink"] == 0 or base[i] < hyp[i])):
            frozen[i] = True
            target[i] = hyp[i]
    initial_free = inner - sum(target[i] if frozen[i] else base[i] for i in range(n))
    for _ in range(n + 2):
        if all(frozen):
            break
        remaining = inner - sum(target[i] if frozen[i] else base[i] for i in range(n))
        key = "grow" if growing else "shrink"
        free_idx = [i for i in range(n) if not frozen[i]]
        fsum = sum(items[i][key] for i in free_idx)
        if fsum < 1:
            v = initial_free * fsum
            if abs(v) < abs(remaining):
                remaining = v
        if remaining != 0 and fsum > 0:
            if growing:
                for i in free_idx:
                    target[i] = base[i] + remaining * items[i]["grow"] / fsum
            else:
                scaled = {i: items[i]["shrink"] * base[i] for i in free_idx}
                ssum = sum(scaled.values())
                for i in free_idx:
                    target[i] = base[i] - (abs(remaining) * scaled[i] / ssum if ssum > 0 else 0.0)
        else:
            for i in free_idx:
                target[i] = base[i]
        total = 0.0
        viol = {}
        for i in free_idx:
            c = min(max(target[i], mn[i]), mx[i])
            viol[i] = c - target[i]
            total += viol[i]
            target[i] = c
        if abs(total) < 1e-9:
            for i in free_idx:
                frozen[i] = True
        elif total > 0:
            for i in free_idx:
                if viol[i] > 1e-9:
                    frozen[i] = True
        else:
            for i in free_idx:
                if viol[i] < -1e-9:
                    frozen[i] = True
    return target


def model_chip(width, ch, note_natural, controls, has_note=True, name_basis_ch=3.0):
    """Name / note / spill of the FIXED chip: ``controls`` = ordered list of ``(kind, width)`` for the shown plus / x / ind and ``("badge", None)``; ``width`` = content width."""
    items = [{"kind": "name", "basis": name_basis_ch * ch, "grow": 1, "shrink": 1, "min": 0.0, "max": None}]
    if has_note:
        items.append({"kind": "note", "basis": note_natural, "grow": 0, "shrink": 1000, "min": 0.0, "max": 0.5 * width})
    for kind, w in controls:
        if kind == "badge":
            items.append({"kind": "badge", "basis": BADGE_BASIS, "grow": 0, "shrink": 1, "min": BADGE_MIN, "max": None})
        else:
            items.append({"kind": kind, "basis": float(w), "grow": 0, "shrink": 0, "min": float(w), "max": None})
    inner = width - GAP * (len(items) - 1)
    sizes = flex_resolve(items, inner)
    total = sum(sizes) + GAP * (len(items) - 1)
    out = {it["kind"]: sizes[i] for i, it in enumerate(items)}
    return {"name": out["name"], "note": out.get("note", 0.0), "spill": max(0.0, total - width), "sizes": {it["kind"] + str(i): round(sizes[i], 3) for i, it in enumerate(items)}}


def rr1_model(width, state, coarse=False):
    """The model at rr1's inputs (ch 6.7, note 101): what the review's table was computed from."""
    ind = 24.0 if coarse else 14.0
    controls = {"none": [], "ind": [("ind", ind)], "hover": [("plus", 18.0), ("x", 18.0)], "hover_ind": [("plus", 18.0), ("x", 18.0), ("ind", ind)],
                "badge_ind": [("badge", None), ("ind", ind)], "touch": [("plus", 18.0)], "touch_ind": [("plus", 18.0), ("ind", ind)],
                "touch_badge_ind": [("badge", None), ("ind", ind)]}[state]
    return model_chip(width, RR1_CH, RR1_NOTE, controls)


def selftest():
    """The model must reproduce the numbers of the rr1 review (computed there by an independent spec implementation) before any browser number is judged by it."""
    bad = []
    for (family, w, state), want in sorted(RR1.items(), key=lambda kv: str(kv[0])):
        coarse = family in ("touch", "monthtouch")
        m = rr1_model(w, state, coarse)
        cands = want if isinstance(want[0], tuple) else (want,)
        ok = any(abs(m["name"] - c[0]) <= 0.15 and abs(m["note"] - c[1]) <= 0.15 and abs(m["spill"] - c[2]) <= 0.15 for c in cands)
        if not ok:
            bad.append(f"{family} {w} {state}: model {m['name']:.2f}/{m['note']:.2f}/{m['spill']:.2f}, rr1 {want}")
    # the two states rr1 itself lists as the implementer's table differing from the review (badge min 22 vs 16) are accepted candidates above; everything else must be exact
    assert not bad, "model != rr1 table: " + "; ".join(bad)
    # the flex algorithm on a hand case: 94 px, name 20.1, note 101 capped 47, + x 18 each: 20.1 + 47 + 36 + 12 = 115.1 -> deficit 21.1 taken by the note
    m = model_chip(94, 6.7, 101, [("plus", 18), ("x", 18)])
    assert abs(m["name"] - 20.09) < 0.02 and abs(m["note"] - 25.9) < 0.05 and m["spill"] < 1e-6, m
    print("selftest ok: the Flexbox model reproduces", len(RR1), "rr1 table rows")


# ---------------------------------------------------------------------------------------------------------------------------------
# in-page probes (one object, window.__fx)
# ---------------------------------------------------------------------------------------------------------------------------------
FX_JS = r"""() => {
  if (window.__fx) return Object.keys(window.__fx);
  const r2 = (v) => Math.round(v * 100) / 100;
  const px = (s) => parseFloat(s) || 0;
  const rect = (e) => e.getBoundingClientRect();
  const kindOf = (e) => e.classList.contains('excel-calendar__assignment-name') ? 'name' : e.classList.contains('excel-calendar__assignment-note') ? 'note'
    : e.classList.contains('excel-calendar__add-trainee-btn') ? 'plus' : e.classList.contains('excel-calendar__remove-btn') ? 'x'
    : e.classList.contains('cal-ctx-ind') ? 'ind' : e.classList.contains('excel-calendar__badge--trainee') ? 'badge'
    : (e.className || e.tagName).toString().slice(0, 40);
  const chipOf = (sel, idx) => document.querySelectorAll(sel)[idx || 0] || null;
  const content = (chip) => { const cs = getComputedStyle(chip), r = rect(chip);
    const l = r.left + px(cs.borderLeftWidth) + px(cs.paddingLeft), rr = r.right - px(cs.borderRightWidth) - px(cs.paddingRight);
    return { l, r: rr, w: rr - l, padL: px(cs.paddingLeft), padR: px(cs.paddingRight), bL: px(cs.borderLeftWidth), bR: px(cs.borderRightWidth), gap: px(cs.columnGap), dir: cs.direction }; };
  const chOf = (el) => { const p = document.createElement('span'); p.style.cssText = 'position:absolute;visibility:hidden;padding:0;border:0;inline-size:100ch;block-size:1px'; el.appendChild(p);
    const w = rect(p).width / 100; p.remove(); return w; };
  const natural = (el) => { if (!el) return null; const c = el.cloneNode(true);
    c.style.cssText = 'position:absolute;visibility:hidden;width:max-content;max-width:none;flex:none;white-space:nowrap;overflow:visible'; el.parentNode.appendChild(c);
    const w = rect(c).width; c.remove(); return w; };
  const measure = (chip) => { const c = content(chip), items = [];
    for (const e of Array.from(chip.children)) { const cs = getComputedStyle(e); if (cs.display === 'none') continue; const r = rect(e);
      items.push({ kind: kindOf(e), w: r2(r.width), l: r2(r.left - c.l), r: r2(r.right - c.l) }); }
    const name = items.find(i => i.kind === 'name'), note = items.find(i => i.kind === 'note'); let spill = 0;
    for (const i of items) spill = Math.max(spill, i.r - c.w, -i.l);
    const nameEl = chip.querySelector(':scope > .excel-calendar__assignment-name'), noteEl = chip.querySelector(':scope > .excel-calendar__assignment-note');
    return { contentW: r2(c.w), padL: c.padL, padR: c.padR, gap: c.gap, dir: c.dir, kinds: items.map(i => i.kind), items,
             name: name ? name.w : null, note: note ? note.w : null, spill: r2(spill), ch: nameEl ? r2(chOf(nameEl) * 1000) / 1000 : null,
             noteNatural: noteEl ? r2(natural(noteEl)) : null, noteText: noteEl ? noteEl.textContent : null, nameText: nameEl ? nameEl.textContent : null }; };
  const force = (chip, w) => { const cs = getComputedStyle(chip), extra = px(cs.paddingLeft) + px(cs.paddingRight) + px(cs.borderLeftWidth) + px(cs.borderRightWidth);
    if (chip.__fxSaved === undefined) chip.__fxSaved = chip.getAttribute('style');
    chip.style.width = (w + extra) + 'px'; chip.style.maxWidth = 'none'; chip.style.minWidth = '0'; chip.style.alignSelf = 'flex-start'; chip.style.boxSizing = 'border-box'; };
  const unforce = (chip) => { if (chip.__fxSaved === undefined) return; if (chip.__fxSaved === null) chip.removeAttribute('style'); else chip.setAttribute('style', chip.__fxSaved); delete chip.__fxSaved; };
  const today = (chip, on) => { chip.querySelectorAll('.excel-calendar__assignment-name').forEach(e => { if (on) e.style.setProperty('flex-basis', '0%'); else e.style.removeProperty('flex-basis'); });
    chip.querySelectorAll('.excel-calendar__assignment-note').forEach(e => { if (on) { e.style.setProperty('flex-shrink', '1'); e.style.setProperty('max-inline-size', '100%'); }
      else { e.style.removeProperty('flex-shrink'); e.style.removeProperty('max-inline-size'); } }); };
  const place = (chip) => { chip.scrollIntoView({ block: 'center', inline: 'nearest' }); const r = rect(chip);
    // the pointer goes where the chip and ITS OWN cell overlap (a chip forced wider than its cell overhangs the neighbour - on the left side in an RTL page - and a point there hits the neighbour)
    const td = chip.closest('td, .excel-calendar__cell'), c = td ? rect(td) : r;
    const lo = Math.max(r.left, c.left, 0), hi = Math.min(r.right, c.right, document.documentElement.clientWidth);
    return { x: (lo + hi) / 2, y: r.top + r.height / 2, left: r.left, top: r.top, width: r.width, height: r.height, vw: document.documentElement.clientWidth, vh: document.documentElement.clientHeight }; };
  const styles = (el) => { if (!el) return null; const cs = getComputedStyle(el);
    return { flexGrow: cs.flexGrow, flexShrink: cs.flexShrink, flexBasis: cs.flexBasis, maxWidth: cs.maxWidth, maxInlineSize: cs.maxInlineSize, minWidth: cs.minWidth, unicodeBidi: cs.unicodeBidi,
             direction: cs.direction, textAlign: cs.textAlign, overflow: cs.overflow, textOverflow: cs.textOverflow, width: r2(rect(el).width), fontSize: cs.fontSize }; };
  const clip = (el) => { if (!el) return null; const text = (el.textContent || '').trim(); if (!text) return null; const cs = getComputedStyle(el), box = rect(el);
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT), nodes = []; while (walker.nextNode()) { if (walker.currentNode.nodeValue.trim()) nodes.push(walker.currentNode); }
    const charRect = (node, at) => { const rg = document.createRange(); rg.setStart(node, at); rg.setEnd(node, at + 1); return rg.getBoundingClientRect(); };
    const first = charRect(nodes[0], nodes[0].nodeValue.search(/\S/)), ln = nodes[nodes.length - 1], last = charRect(ln, ln.nodeValue.replace(/\s+$/, '').length - 1);
    const rtl = /[֐-ࣿ]/.test(text), ltr = /[A-Za-z]/.test(text);
    // the HEAD is the first character's START edge (left for Latin, right for Hebrew), the TAIL the last character's END edge: a box too narrow for one character is not "head cut"
    const startOut = (r) => (rtl && !ltr) ? r.right > box.right + 0.5 : r.left < box.left - 0.5, endOut = (r) => (rtl && !ltr) ? r.left < box.left - 0.5 : r.right > box.right + 0.5;
    return { unicodeBidi: cs.unicodeBidi, direction: cs.direction, textAlign: cs.textAlign, overflowing: el.scrollWidth > el.clientWidth + 0.5, headCut: startOut(first), tailCut: endOut(last),
             firstLeftGap: r2(first.left - box.left), firstRightGap: r2(box.right - first.right), script: rtl && !ltr ? 'hebrew' : (ltr && !rtl ? 'latin' : 'mixed'), width: r2(box.width), text }; };
  // the synthetic sweep: clones of one real chip, control sets applied by inline display / hidden, widths forced, fix vs today on the same DOM
  const sweep = (o) => { const proto = chipOf(o.sel, 0); if (!proto) return { error: 'no prototype chip ' + o.sel };
    // an off-screen sandbox with the same ancestors' classes (grid root, cell, cell content) as the real chip: thousands of re-layouts must not touch the real table
    const grid = proto.closest('.excel-calendar'), cellEl = proto.closest('td'), sb = document.createElement('div'), table = document.createElement('table');
    sb.setAttribute('data-fx-sandbox', '1'); sb.style.cssText = 'position:fixed;left:-20000px;top:0;visibility:hidden;pointer-events:none;contain:layout style';
    table.className = grid.className; for (const a of Array.from(grid.attributes)) { if (a.name.startsWith('data-annotation')) table.setAttribute(a.name, a.value); }
    const tbody = document.createElement('tbody'), tr = document.createElement('tr'), td = cellEl.cloneNode(false), host = proto.parentNode.cloneNode(false);
    td.removeAttribute('data-row-id'); td.removeAttribute('data-date'); td.appendChild(host); tr.appendChild(td); tbody.appendChild(tr); table.appendChild(tbody); sb.appendChild(table); document.body.appendChild(sb);
    const out = { cases: 0, violations: [], states_missed: 0, worst: { spill: null, nameLoss: null, noteOver: null, nameFloor: null } };
    const badgeHtml = o.badgeHtml;
    const setKinds = (set) => { const k = ['name', 'note']; if (set.includes('badge')) k.push('badge'); if (set.includes('plus')) k.push('plus'); if (set.includes('x')) k.push('x'); if (set.includes('ind')) k.push('ind'); return k; };
    for (const set of o.sets) for (const len of o.lens) {
      const chip = proto.cloneNode(true); chip.setAttribute('data-fx-synth', '1'); chip.removeAttribute('data-assignment-id');
      const nm = chip.querySelector(':scope > .excel-calendar__assignment-name'); let nt = chip.querySelector(':scope > .excel-calendar__assignment-note');
      if (len === 0) { if (nt) nt.remove(); nt = null; } else { if (!nt) { nt = document.createElement('span'); nt.className = 'excel-calendar__assignment-note'; nm.after(nt); } nt.textContent = 'n'.repeat(len); }
      const plus = chip.querySelector(':scope > .excel-calendar__add-trainee-btn'), xb = chip.querySelector(':scope > .excel-calendar__remove-btn'), ind = chip.querySelector(':scope > .cal-ctx-ind');
      chip.querySelectorAll(':scope > .excel-calendar__badge--trainee').forEach(e => e.remove());
      if (plus) plus.style.display = set.includes('plus') ? 'inline-flex' : 'none';
      if (xb) xb.style.display = set.includes('x') ? 'inline-flex' : 'none';
      if (ind) ind.hidden = !set.includes('ind');
      if (set.includes('badge')) { const t = document.createElement('template'); t.innerHTML = badgeHtml.trim(); const b = t.content.firstElementChild; (plus || xb || ind || null) ? (plus || xb || ind).before(b) : chip.appendChild(b); }
      host.appendChild(chip);
      const want = setKinds(set).filter(k => len > 0 || k !== 'note');
      for (const w of o.widths) { force(chip, w); today(chip, false); const f = measure(chip); today(chip, true); const t = measure(chip); today(chip, false);
        out.cases++;
        const got = f.kinds.join(','), exp = want.join(',');
        if (got !== exp) { out.states_missed++; if (out.violations.length < 40) out.violations.push({ rule: 'state', set: set.join('+') || '-', len, w, got, exp }); continue; }
        const ctrl = f.items.filter(i => ['plus', 'x', 'ind'].includes(i.kind)).reduce((s, i) => s + i.w, 0), hasBadge = f.kinds.includes('badge');
        const nItems = f.kinds.length, room = w - ctrl - (hasBadge ? 22 : 0) - f.gap * (nItems - 1), floor = Math.min(3 * f.ch, Math.max(0, room));
        const rules = [];
        if (f.spill > t.spill + 0.5) rules.push(['spill', f.spill, t.spill]);
        if (f.name < t.name - 0.5) rules.push(['nameLoss', f.name, t.name]);
        if (f.note !== null && f.note > 0.5 * w + 0.5) rules.push(['noteOver', f.note, 0.5 * w]);
        if (f.name < floor - (hasBadge ? 3.6 : 0.6)) rules.push(['nameFloor', f.name, floor]);
        for (const [rule, a, b] of rules) { const key = rule, gap = Math.abs(a - b);
          if (out.worst[key] === null || gap > out.worst[key].gap) out.worst[key] = { gap: r2(gap), set: set.join('+') || '-', len, w, fix: a, ref: b, noteNatural: f.noteNatural, ch: f.ch };
          if (out.violations.length < 40) out.violations.push({ rule, set: set.join('+') || '-', len, w, fix: a, ref: r2(b), todayName: t.name, fixName: f.name, fixNote: f.note, fixSpill: f.spill, todaySpill: t.spill }); }
        out.counts = out.counts || {}; for (const [rule] of rules) out.counts[rule] = (out.counts[rule] || 0) + 1; }
      chip.remove(); }
    sb.remove();
    return out; };
  // the fix's rules are all scoped to `.excel-calendar[data-annotations-enabled]`: the same chip read with and without the attribute is "with the fix" / "without the fix" on the same DOM
  const ab = (chip) => { const grid = chip.closest('.excel-calendar'), had = grid.getAttribute('data-annotations-enabled'), pick = () => { const nm = chip.querySelector('.excel-calendar__assignment-name'), nt = chip.querySelector('.excel-calendar__assignment-note');
      return { name: styles(nm), note: nt ? styles(nt) : null }; };
    const on = pick(); grid.removeAttribute('data-annotations-enabled'); let off; try { off = pick(); } finally { if (had !== null) grid.setAttribute('data-annotations-enabled', had); } return { on, off }; };
  window.__fx = { measure, force, unforce, today, place, styles, clip, sweep, natural, chOf, content, chipOf, ab };
  return Object.keys(window.__fx); }"""


def install(page):
    return page.evaluate(FX_JS)


# ---------------------------------------------------------------------------------------------------------------------------------
# small helpers
# ---------------------------------------------------------------------------------------------------------------------------------
def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 16), b""):
            h.update(chunk)
    return h.hexdigest()


def git_ancestor(commit, sha):
    r = subprocess.run(["git", "-C", common.WORKTREE_DIR, "merge-base", "--is-ancestor", commit, sha], capture_output=True, text=True, timeout=60)
    if r.returncode not in (0, 1):
        raise ConfigError(f"git merge-base --is-ancestor {commit} {sha[:7]} failed: {r.stderr.strip()[:200]}")
    return r.returncode == 0


def f1(v):
    return None if v is None else round(float(v), 2)


def near(a, b, tol):
    return a is not None and b is not None and abs(float(a) - float(b)) <= tol


def unminified(css):
    """Strip comments and whitespace noise so literals can be searched whatever the minifier did."""
    return re.sub(r"\s+", "", re.sub(r"/\*.*?\*/", "", css, flags=re.S))


def rr1_candidates(family, width, state):
    want = RR1.get((family, width, state))
    if want is None:
        return None
    return list(want) if isinstance(want[0], tuple) else [want]


# ---------------------------------------------------------------------------------------------------------------------------------
# the run
# ---------------------------------------------------------------------------------------------------------------------------------
DIGEST_TABLES = ["ShiftAssignments", "ShiftInstances", "CalendarCellNotes", "CalendarCellNoteRevisions", "CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarDayNotes",
                 "DraftAnnotationChanges", "UserCalendarModePreferences", "UserCalendarRowOrders"]
SWEEP_LENS = [0, 1, 2, 4, 7, 12, 20, 32, 50]
SWEEP_WIDTHS = list(range(30, 139, 2))
SETS_FINE = [[], ["ind"], ["plus"], ["x"], ["plus", "x"], ["plus", "ind"], ["plus", "x", "ind"], ["badge"], ["badge", "ind"], ["badge", "x", "ind"]]
SETS_COARSE = [[], ["ind"], ["plus"], ["plus", "ind"], ["badge"], ["badge", "ind"]]

# the chips: key -> (row owner, day offset, what it is)
CHIPS = {"F": ("dana", 2, "long note, indicator lit (rr1's chip F)"), "J": ("dana", 3, "long note, no indicator"), "TR": ("dana", 1, "long note, trainee badge, indicator lit"),
         "G": ("dana", 4, "short note"), "H": ("dana", 5, "no note"), "K": ("dana", 6, "Hebrew note"), "HOME": ("dana", 0, "HOME chip with a note"),
         "TC": ("avi", 2, "two-cube chip (worker + trainee), long note")}


class Run(DetailsRun):
    def __init__(self, ctx):
        super().__init__(ctx, "evt02fx", "evt02fx")
        self.args = ctx.args
        self.build = ctx.cfg.build_sha or ""
        role = (self.args.get("role") or "auto").upper()
        self.has_fix = git_ancestor(FIX_COMMIT, self.build) if self.build else None
        if role == "AUTO":
            if self.has_fix is None:
                raise ConfigError("the running build is unknown: pass --arg role=A or role=B")
            role = "B" if self.has_fix else "A"
        if role not in ("A", "B"):
            raise ConfigError(f"role must be A or B (got {role!r})")
        self.role = role
        self.trainee = db.user_id("trainee_alhut")
        self.avi = self.ids.subject2
        self.company = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (self.dana,))
        self.problems = {c: [] for c in ("setup", "P", "S", "W", "X", "B", "Q")}
        self.rows = {}
        self.note_ids = []
        self.note_floor = None
        self.states = []
        self.sweeps = []
        self.bidi = []
        self.contexts = {}
        self.pref_before = {}
        self.shots_taken = 0
        self.failed = []                           # responses >= 400 seen by the measured pages: status + path only (no query string)

    # ---- fixtures ---------------------------------------------------------------------------------------------------
    def owner_id(self, who):
        return {"dana": self.dana, "avi": self.avi}[who]

    def row_of(self, who):
        return f"user-{self.owner_id(who)}"

    def assign(self, page, key, user, st, day, note=None, trainee=None, trainee_shift=False):
        res = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": self.w.d(day), "userId": user})
        rows = db.q("SELECT a.Id AS assignment, a.ShiftInstanceId AS instance FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId "
                    "WHERE a.UserId = ? AND si.ShiftTypeId = ? AND si.WorkDate = ?", (user, st, self.w.d(day)))
        if res["status"] != 200 or len(rows) != 1:
            raise AssertionError(f"AssignEmployee {key}: {res}, rows {rows}")
        self.rows[key] = {"assignment": rows[0]["assignment"], "instance": rows[0]["instance"]}
        if note is not None:
            db.fixture_write("UPDATE ShiftAssignments SET Note = ? WHERE Id = ?", (note, rows[0]["assignment"]), label=self.label)
        if trainee is not None:
            db.fixture_write("UPDATE ShiftAssignments SET TraineeUserId = ? WHERE Id = ?", (trainee, rows[0]["assignment"]), label=self.label)
        if trainee_shift:
            db.fixture_write("UPDATE ShiftAssignments SET IsTraineeShift = 1 WHERE Id = ?", (rows[0]["assignment"],), label=self.label)

    def make_fixtures(self):
        i = self.ids
        page = self.page("moladmin_oren")
        ui.goto_actor_page(page, f"?Start={self.start}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0")
        self.assign(page, "TR", self.dana, i.st_morning, 1, LONG_NOTE, trainee_shift=True)
        self.assign(page, "F", self.dana, i.st_morning, 2, LONG_NOTE)
        self.assign(page, "J", self.dana, i.st_morning, 3, LONG_NOTE)
        self.assign(page, "TC", self.avi, i.st_afternoon, 2, LONG_NOTE, trainee=self.trainee)
        self.assign(page, "G", self.dana, i.st_afternoon, 4, SHORT_NOTE)
        self.assign(page, "H", self.dana, i.st_afternoon, 5)
        self.assign(page, "K", self.dana, i.st_morning, 6, HEB_NOTE)
        home_type = db.scalar("SELECT Id FROM ShiftTypes WHERE Key = 'HOME' AND MoleculeId = ?", (i.mol,))
        if home_type is None:
            raise ConfigError(f"molecule {i.mol} has no HOME shift type")
        _, inst = db.fixture_write("INSERT INTO ShiftInstances (CompanyId, Concurrency, IsDetached, Name, ShiftTypeId, StaffingRequired, UpdatedAt, WorkDate) VALUES (?, 0, 0, ?, ?, 1, ?, ?)",
                                   (self.company, f"{self.label}-home", home_type, now_text(), self.w.d(0)), label=self.label)
        self.rows["HOME"] = {"instance": inst}
        _, asg = db.fixture_write(f"INSERT INTO ShiftAssignments (CompanyId, CreatedAt, IsTraineeShift, Note, ShiftInstanceId, UserId) VALUES (?, ?, 0, ?, ?, ?) /* {self.label} */",
                                  (self.company, now_text(), HOME_NOTE, inst, self.dana), label=self.label)
        self.rows["HOME"]["assignment"] = asg
        # the two slot Cell Notes that light the context indicator of the MORNING chips of d+1 and d+2 (product endpoint, V and N on a writable level)
        self.note_floor = (db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarCellNotes") or 0, db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarCellNoteRevisions") or 0)
        for day in (1, 2):
            res = ui.api_post(page, "/Api/Calendar/Annotations/Note", {"scope": self.scope("user"), "kind": "slot", "date": self.w.d(day), "target": i.st_morning,
                                                                        "text": f"{self.label} slot note d+{day}"})
            nid = ((res.get("json") or {}).get("note") or {}).get("id") if isinstance(res.get("json"), dict) else None
            if res["status"] not in (200, 201) or nid is None:
                raise AssertionError(f"the slot Cell Note of d+{day} was not created: {res['status']} {str(res.get('body'))[:200]}")
            self.note_ids.append(nid)
        self.evidence["fixtures"] = {k: dict(v) for k, v in self.rows.items()}
        self.evidence["slotNotes"] = list(self.note_ids)

    def remove_fixtures(self):
        answers = []
        try:
            page = self.page("moladmin_oren")
            ui.goto_actor_page(page, "?Mode=user")
            for nid in self.note_ids:
                answers.append({"noteDelete": nid, **scn.brief(ui.api_post(page, "/Api/Calendar/Annotations/NoteDelete", {"noteId": nid}))})
            for key, row in self.rows.items():
                if key != "HOME" and db.count("ShiftAssignments", "Id = ?", (row["assignment"],)):
                    answers.append({"clear": key, **scn.brief(ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": row["assignment"]}))})
        except Exception as ex:  # noqa: BLE001 - recorded: the labelled deletes below still run
            answers.append({"appCleanupFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
        for row in self.rows.values():
            if "assignment" in row and db.count("ShiftAssignments", "Id = ?", (row["assignment"],)):
                db.fixture_write("DELETE FROM ShiftAssignments WHERE Id = ?", (row["assignment"],), label=self.label)
            if "instance" in row and db.count("ShiftInstances", "Id = ?", (row["instance"],)):
                db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (row["instance"],), label=self.label)
        if self.note_floor is not None:
            db.fixture_write("DELETE FROM CalendarCellNoteRevisions WHERE Id > ? AND CellNoteId IN (SELECT Id FROM CalendarCellNotes WHERE Id > ? AND Text LIKE ?)",
                             (self.note_floor[1], self.note_floor[0], f"{self.label}%"), label=self.label)
            db.fixture_write("DELETE FROM CalendarCellNotes WHERE Id > ? AND Text LIKE ?", (self.note_floor[0], f"{self.label}%"), label=self.label)
        self.evidence["cleanupAnswers"] = answers
        return {"assignments": sum(db.count("ShiftAssignments", "Id = ?", (r["assignment"],)) for r in self.rows.values() if "assignment" in r),
                "instances": sum(db.count("ShiftInstances", "Id = ?", (r["instance"],)) for r in self.rows.values() if "instance" in r),
                "cellNotes": db.count("CalendarCellNotes", "Id > ? AND Text LIKE ?", (self.note_floor[0], f"{self.label}%")) if self.note_floor is not None else 0,
                "cellNoteRevisions": db.count("CalendarCellNoteRevisions", "Id > ?", (self.note_floor[1],)) if self.note_floor is not None else 0}

    # ---- contexts ----------------------------------------------------------------------------------------------------
    def open_context(self, key, culture, viewport, touch, browser=None, persona="moladmin_oren"):
        kw = {"viewport": viewport}
        if touch:
            kw.update(has_touch=True, is_mobile=True)
        c = ui.new_context(browser or self.ctx.browser, **kw)
        self.ctx.track(c)
        page = ui.login(c, persona)
        if culture != "en-US":
            set_culture(c, culture)
        self.hook(page, key)
        page.on("response", lambda resp, k=key: self.failed.append({"ctx": k, "status": resp.status, "path": ui.path_of(resp.url)}) if resp.status >= 400 else None)
        self.contexts[key] = {"context": c, "page": page, "culture": culture, "touch": touch, "viewport": viewport}
        return page

    def load(self, page, view="user", month=False, start=None):
        path = self.url(view)
        if start:
            path = path.replace(f"Start={self.start}", f"Start={start}")
        if month:
            path += "&ViewMode=month"
        ui.goto(page, path)
        page.wait_for_selector(".excel-calendar__cell", state="attached")
        install(page)
        return page.evaluate(GRID_JS)

    def sel(self, who, day):
        return ui.cell_selector(self.row_of(who), self.w.d(day)) + " .excel-calendar__assignment"

    # ---- one state: a real chip, optionally at a forced content width, optionally under a real hover ---------------------
    def probe(self, page, ck, key, W, state, family, hover, tag, shot=None):
        who, day, _ = CHIPS[key]
        row = self.row_of(who)
        sel = self.sel(who, day)
        if ui.reveal_row(page, row) != "visible":
            raise AssertionError(f"{tag}: row {row} is not visible")
        n = page.evaluate("(s) => document.querySelectorAll(s).length", sel)
        if n < 1:
            raise AssertionError(f"{tag}: fixture {key} has no chip in {row} {self.w.d(day)}")
        if W is not None:
            page.evaluate("([s, w]) => window.__fx.force(window.__fx.chipOf(s, 0), w)", [sel, W])
        try:
            place = page.evaluate("(s) => window.__fx.place(window.__fx.chipOf(s, 0))", sel)
            if hover:
                page.mouse.move(place["x"], place["y"])
            else:
                page.mouse.move(2, 2)
            self.settle_frames(page)
            hovered = page.evaluate("(s) => window.__fx.chipOf(s, 0).matches(':hover')", sel)
            fix = page.evaluate("(s) => window.__fx.measure(window.__fx.chipOf(s, 0))", sel)
            page.evaluate("(s) => window.__fx.today(window.__fx.chipOf(s, 0), true)", sel)
            today = page.evaluate("(s) => window.__fx.measure(window.__fx.chipOf(s, 0))", sel)
            page.evaluate("(s) => window.__fx.today(window.__fx.chipOf(s, 0), false)", sel)
            if shot:
                path = os.path.join(common.evid_dir(), f"evt02fx_{self.role}_{shot}.png")
                page.locator(sel).first.screenshot(path=path)
                self.evidence["shots"].append(os.path.basename(path))
        finally:
            if W is not None:
                page.evaluate("(s) => { const c = window.__fx.chipOf(s, 0); if (c) window.__fx.unforce(c); }", sel)
            page.mouse.move(2, 2)
        st = {"ctx": ck, "tag": tag, "chip": key, "family": family, "state": state, "forcedW": W, "hover": hover, "hovered": hovered, "view": tag.split()[1], "fix": fix, "today": today}
        self.judge(st)
        self.states.append(st)
        return st

    def judge(self, st):
        probs = self.problems["W"]
        fix, today, tag, W = st["fix"], st["today"], st["tag"], st["forcedW"]
        wc = fix["contentW"]
        if W is not None:
            check(probs, abs(wc - W) <= 0.2, f"{tag}: the content width is {wc}, not the forced {W} (the probe does not control the width)")
        if st["hover"] is not None:
            check(probs, bool(st["hovered"]) == bool(st["hover"]), f"{tag}: the chip is {'not ' if st['hover'] else ''}under the pointer ({st['hovered']}), state not reached")
        want = STATE_KINDS.get(st["state"])
        if want is not None:
            check(probs, fix["kinds"] == want, f"{tag}: visible flex items {fix['kinds']}, the state {st['state']} shows {want} (state not reached)")
        check(probs, fix["spill"] <= today["spill"] + 0.5, f"{tag}: spill {fix['spill']} px is more than today's {today['spill']} on the same DOM")
        if fix["name"] is not None and today["name"] is not None:
            check(probs, fix["name"] >= today["name"] - 0.5, f"{tag}: name {fix['name']} px is narrower than today's {today['name']}")
        if fix["note"] is not None:
            check(probs, fix["note"] <= 0.5 * wc + 0.5, f"{tag}: note {fix['note']} px is more than half of the content box {wc}")
        if fix["note"] is None:
            return
        controls = [(k, next(i["w"] for i in fix["items"] if i["kind"] == k)) if k != "badge" else ("badge", None) for k in fix["kinds"] if k not in ("name", "note")]
        model = model_chip(wc, fix["ch"], fix["noteNatural"], controls, has_note=True)
        st["model"] = {"name": f1(model["name"]), "note": f1(model["note"]), "spill": f1(model["spill"])}
        slack = 3.6 if "badge" in fix["kinds"] else 0.0         # rr1: the shrinkable badge shares the squeeze, the name can sit up to ~3 px under the formula
        check(probs, near(fix["name"], model["name"], MODEL_TOL + slack),
              f"{tag}: name {fix['name']} px, the Flexbox model of the fix says {model['name']:.2f} (content {wc}, ch {fix['ch']}, note {fix['noteNatural']}, controls {controls})")
        check(probs, near(fix["note"], model["note"], MODEL_TOL + slack), f"{tag}: note {fix['note']} px, the model says {model['note']:.2f}")
        check(probs, near(fix["spill"], model["spill"], MODEL_TOL + (4.0 if slack else 0.0)), f"{tag}: spill {fix['spill']} px, the model says {model['spill']:.2f}")
        cands = rr1_candidates(st["family"], W, st["state"]) if W is not None else None
        inputs_match = near(fix["ch"], RR1_CH, 0.25) and near(fix["noteNatural"], RR1_NOTE, 3.0)
        # a state whose outcome the page's ch / note width cannot move (the note is capped at 50 % and the name takes the rest, ...): the model at the PAGE's inputs equals the model at rr1's
        # inputs, so rr1's number is a hard expectation here too
        insensitive = False
        if cands and W is not None and st["family"] in ("week", "touch", "month", "monthtouch"):
            m_rr1 = rr1_model(W, st["state"], st["family"] in ("touch", "monthtouch"))
            insensitive = near(model["name"], m_rr1["name"], 0.15) and near(model["note"], m_rr1["note"], 0.15) and near(model["spill"], m_rr1["spill"], 0.15)
        applicable = bool(inputs_match or insensitive)
        st["rr1"] = {"applicable": applicable, "why": "inputs match rr1's (ch, note width)" if inputs_match else ("outcome independent of ch / note width (model at the page's inputs = model at rr1's)" if insensitive else None),
                     "candidates": cands}
        if cands and applicable:
            hit = next((c for c in cands if near(fix["name"], c[0], TOL) and near(fix["note"], c[1], TOL) and near(fix["spill"], c[2], TOL)), None)
            st["rr1"]["match"] = list(hit) if hit else None
            check(probs, hit is not None, f"{tag}: name/note/spill {fix['name']}/{fix['note']}/{fix['spill']} px, rr1 table {cands} (+-{TOL}; ch {fix['ch']}, note {fix['noteNatural']})")

    # ---- the suite of one context ------------------------------------------------------------------------------------
    def run_states(self, page, ck, coarse, month=False):
        """Fine pointer: the real hover states; touch: the states without a pointer.  Real width first, then the rr1 widths."""
        if month:
            widths, fam_fine, fam_touch = [None, 44, 42], "month", "monthtouch"
        else:
            widths, fam_fine, fam_touch = ([None, 86, 58], "week", "touch") if coarse else ([None, 94, 66], "week", "week")
        view = "month" if month else "week"
        if not coarse:
            plan = [("J", "none", False), ("F", "ind", False), ("J", "hover", True), ("F", "hover_ind", True), ("TR", "badge_ind", False)]
            family = fam_fine
        else:
            plan = [("J", "touch", False), ("F", "touch_ind", False), ("TR", "touch_badge_ind", False)]
            family = fam_touch
        for W in widths:
            for key, state, hover in plan:
                tag = f"{ck} {view} {key} {state} W={'real' if W is None else W}"
                shot = None
                if W == (94 if not coarse else 86) and not month and key == "F" and self.shots_taken < 14:
                    shot, self.shots_taken = f"{ck}_{view}_{state}_{W}", self.shots_taken + 1
                with Section(self.problems["W"], tag):
                    self.probe(page, ck, key, W, state, family if W is not None else "real", hover if not coarse else None, tag, shot)

    def run_sweep(self, page, ck, coarse, view):
        who, day, _ = CHIPS["F"]
        tr_who, tr_day, _ = CHIPS["TR"]
        with Section(self.problems["X"], f"{ck} {view} sweep"):
            ui.reveal_row(page, self.row_of(who))
            badge = page.evaluate("(s) => { const b = window.__fx.chipOf(s, 0).querySelector(':scope > .excel-calendar__badge--trainee'); return b ? b.outerHTML : null; }", self.sel(tr_who, tr_day))
            if not check(self.problems["X"], badge is not None, f"{ck} {view} sweep: the trainee-shift chip carries no badge to clone (fixture TR)"):
                return
            res = page.evaluate("(o) => window.__fx.sweep(o)", {"sel": self.sel(who, day), "badgeHtml": badge, "sets": SETS_COARSE if coarse else SETS_FINE, "lens": SWEEP_LENS, "widths": SWEEP_WIDTHS})
            if res.get("error"):
                raise AssertionError(res["error"])
            self.sweeps.append({"ctx": ck, "view": view, "cases": res["cases"], "counts": res.get("counts") or {}, "statesMissed": res["states_missed"], "worst": res["worst"],
                                "firstViolations": res["violations"][:12]})
            check(self.problems["X"], res["states_missed"] == 0, f"{ck} {view} sweep: {res['states_missed']} of {res['cases']} cases did not reach their control set")
            for rule, n in (res.get("counts") or {}).items():
                check(self.problems["X"], False, f"{ck} {view} sweep: {n} of {res['cases']} cases break '{rule}' (worst: {json.dumps(res['worst'].get(rule))})")

    def run_bidi(self, page, ck, grid):
        probs = self.problems["B"]
        cases = [("K note (Hebrew)", "K", 130, ":scope > .excel-calendar__assignment-note"), ("F note (Latin)", "F", 130, ":scope > .excel-calendar__assignment-note"),
                 ("H name", "H", 40, ":scope > .excel-calendar__assignment-name"), ("J name beside its note", "J", 100, ":scope > .excel-calendar__assignment-name"),
                 ("TC trainee name", "TC", 70, ".excel-calendar__trainee-name"), ("TC worker name", "TC", 70, ".excel-calendar__worker-cube .excel-calendar__assignment-name")]
        for label, key, W, q in cases:
            tag = f"{ck} bidi {label}"
            with Section(probs, tag):
                who, day, _ = CHIPS[key]
                ui.reveal_row(page, self.row_of(who))
                facts = page.evaluate("""([s, w, q]) => { const c = window.__fx.chipOf(s, 0); if (!c) return { error: 'no chip' }; window.__fx.force(c, w);
                    try { const el = c.querySelector(q); return el ? window.__fx.clip(el) : { error: 'no element ' + q }; } finally { window.__fx.unforce(c); } }""", [self.sel(who, day), W, q])
                if not check(probs, facts is not None and not facts.get("error"), f"{tag}: not measurable ({facts})"):
                    continue
                facts = dict(facts, ctx=ck, label=label)
                self.bidi.append(facts)
                check(probs, facts["unicodeBidi"] == "plaintext", f"{tag}: unicode-bidi is '{facts['unicodeBidi']}', expected plaintext (text {facts['text'][:30]!r}, page dir {grid['dir']})")
                if facts["overflowing"]:
                    check(probs, facts["headCut"] is False, f"{tag}: the HEAD of the overflowing {facts['script']} text is cut (headCut {facts['headCut']}, first char {facts['firstLeftGap']} px from the left / {facts['firstRightGap']} from the right, direction {facts['direction']})")
                    check(probs, facts["tailCut"] is True, f"{tag}: the overflowing {facts['script']} text is not cut at its tail (tailCut {facts['tailCut']})")
                    if facts["script"] == "latin":
                        check(probs, abs(facts["firstLeftGap"]) <= 1.5, f"{tag}: Latin text does not start flush LEFT ({facts['firstLeftGap']} px)")
                    elif facts["script"] == "hebrew":
                        check(probs, abs(facts["firstRightGap"]) <= 1.5, f"{tag}: Hebrew text does not start flush RIGHT ({facts['firstRightGap']} px)")

    def run_computed(self, page, ck):
        probs = self.problems["S"]
        with Section(probs, f"{ck} computed"):
            ui.reveal_row(page, self.row_of("dana"))
            got = page.evaluate("""([f, h]) => { const q = (s, c) => { const e = window.__fx.chipOf(s, 0); return e ? e.querySelector(c) : null; };
                const home = window.__fx.chipOf(h, 0);
                return { f: { name: window.__fx.styles(q(f, ':scope > .excel-calendar__assignment-name')), note: window.__fx.styles(q(f, ':scope > .excel-calendar__assignment-note')),
                              ch: window.__fx.chOf(q(f, ':scope > .excel-calendar__assignment-name')) },
                         home: { name: window.__fx.styles(q(h, '.excel-calendar__assignment-name')), note: window.__fx.styles(q(h, '.excel-calendar__assignment-note')), cls: home ? home.className : null,
                                 ab: home ? window.__fx.ab(home) : null } }; }""",
                              [self.sel("dana", 2), self.sel("dana", 0)])
            self.evidence["computed"] = got
            nm, nt, ch = got["f"]["name"], got["f"]["note"], got["f"]["ch"]
            check(probs, nm["flexGrow"] == "1" and nm["flexShrink"] == "1", f"S: name flex-grow/shrink {nm['flexGrow']}/{nm['flexShrink']}, expected 1/1 (calendar.css's)")
            basis = nm["flexBasis"]
            basis_px = 3 * ch if basis == "3ch" else (float(basis[:-2]) if basis.endswith("px") else None)
            check(probs, basis_px is not None and near(basis_px, 3 * ch, 0.5), f"S: name flex-basis '{basis}', expected 3ch = {3 * ch:.2f} px")
            check(probs, nt["flexShrink"] == "1000", f"S: note flex-shrink '{nt['flexShrink']}', expected 1000")
            check(probs, nt["maxWidth"] == "50%" and nt["maxInlineSize"] == "50%", f"S: note max-width/max-inline-size '{nt['maxWidth']}'/'{nt['maxInlineSize']}', expected 50%")
            check(probs, nm["unicodeBidi"] == "plaintext" and nt["unicodeBidi"] == "plaintext", f"S: name/note unicode-bidi '{nm['unicodeBidi']}'/'{nt['unicodeBidi']}', expected plaintext")
            home = got["home"]
            if check(probs, home["cls"] is not None and "chip-home" in home["cls"], f"S: Dana's d+0 chip is not a HOME chip ({home['cls']})"):
                check(probs, home["name"]["flexBasis"] == "0%" and home["name"]["flexGrow"] == "1", f"S: HOME name flex-basis/grow '{home['name']['flexBasis']}'/'{home['name']['flexGrow']}', expected 0% / 1 (calendar.css's)")
                if home["note"]:
                    check(probs, home["note"]["flexShrink"] == "1" and home["note"]["maxWidth"] == "100%", f"S: HOME note flex-shrink/max-width '{home['note']['flexShrink']}'/'{home['note']['maxWidth']}', expected 1 / 100% (calendar.css's)")
                if home.get("ab"):
                    for part in ("name", "note"):
                        on, off = home["ab"]["on"][part], home["ab"]["off"][part]
                        if on is not None and off is not None:
                            keys = ("flexGrow", "flexShrink", "flexBasis", "maxWidth", "maxInlineSize", "minWidth")      # geometry only: the plaintext rules also name the HOME chip's text (by design)
                            diff = {k: (off[k], on[k]) for k in keys if on[k] != off[k]}
                            check(probs, not diff, f"S: the HOME chip's {part} differs with the fix's rules on / off (off -> on): {diff}")

    def run_commitment(self, page, ck):
        probs = self.problems["S"]
        with Section(probs, f"{ck} commitment"):
            self.load(page, "chores")
            sel = ui.cell_selector(self.row_of("dana"), self.w.d(2)) + " .chip-commitment"
            got = page.evaluate("""(s) => { const c = document.querySelector(s); if (!c) return null; const nm = c.querySelector('.excel-calendar__assignment-name'), nt = c.querySelector('.excel-calendar__assignment-note');
                return { cls: c.className, name: window.__fx.styles(nm), note: nt ? window.__fx.styles(nt) : null, ab: window.__fx.ab(c) }; }""", sel)
            self.evidence["commitment"] = got
            if not check(probs, got is not None, "S: no commitment chip in Dana's d+2 cell on the Chores page (fixture F)"):
                return
            for part in ("name", "note"):
                on, off = got["ab"]["on"][part], got["ab"]["off"][part]
                if on is None or off is None:
                    continue
                keys = ("flexGrow", "flexShrink", "flexBasis", "maxWidth", "maxInlineSize", "minWidth", "direction") + (("unicodeBidi",) if part == "note" else ())     # the fix's plaintext rule names every ``assignment-name`` (by design)
                diff = {k: (off[k], on[k]) for k in keys if on[k] != off[k]}
                check(probs, not diff, f"S: the commitment chip's {part} differs with the fix's rules on / off (off -> on): {diff}")
            if got["note"]:
                check(probs, got["note"]["flexShrink"] == "1" and got["note"]["maxWidth"] == "100%", f"S: commitment note flex-shrink/max-width '{got['note']['flexShrink']}'/'{got['note']['maxWidth']}', expected 1 / 100%")
                check(probs, got["note"]["direction"] == "ltr" and got["note"]["unicodeBidi"] in ("isolate", "isolate-override"), f"S: commitment note direction/unicode-bidi '{got['note']['direction']}'/'{got['note']['unicodeBidi']}', expected ltr / isolate (the time range stays LTR)")

    def run_dark(self, page, ck):
        """Colour changes no geometry: the fine-pointer week states at 94 px read the same in the dark theme."""
        probs = self.problems["W"]
        light = [s for s in self.states if s["ctx"] == ck and s["forcedW"] == 94 and s["view"] == "week"]
        if not light:
            return
        page.evaluate("() => document.documentElement.setAttribute('data-theme', 'dark')")
        try:
            for s in light:
                with Section(probs, f"{ck} dark {s['chip']} {s['state']}"):
                    st = self.probe(page, ck, s["chip"], 94, s["state"], "week-dark", s["hover"], f"{ck} week-dark {s['chip']} {s['state']} W=94",
                                    shot=f"{ck}_dark_{s['state']}_94" if s["state"] == "ind" else None)
                    for k in ("name", "note", "spill"):
                        check(probs, near(st["fix"][k], s["fix"][k], 0.3), f"{ck} dark {s['chip']} {s['state']}: {k} {st['fix'][k]} px in the dark theme, {s['fix'][k]} px in the light one")
        finally:
            page.evaluate("() => document.documentElement.removeAttribute('data-theme')")

    def run_context(self, ck, culture, viewport, touch, computed=False, dark=False, month=True, browser=None, bidi=True, sweep=True):
        coarse = touch
        page = self.open_context(ck, culture, viewport, touch, browser=browser)
        grid = self.load(page, "user")
        info = page.evaluate("() => ({ coarse: matchMedia('(pointer: coarse)').matches, fine: matchMedia('(pointer: fine)').matches, hover: matchMedia('(hover: hover)').matches, "
                             "innerWidth: innerWidth, dpr: devicePixelRatio, scrollW: document.documentElement.scrollWidth, ua: navigator.userAgent.slice(0, 60) })")
        rec = {"culture": culture, "viewport": viewport, "touch": touch, "grid": {k: v for k, v in grid.items() if k != "qa"}, "media": info}
        self.evidence["contexts"][ck] = rec
        sp = self.problems["setup"]
        check(sp, grid["enabled"], f"{ck}: the grid root carries no data-annotations-enabled with the switch on")
        check(sp, (grid["dir"] == "rtl") == culture.startswith("he"), f"{ck}: page dir {grid['dir']!r} for culture {culture}")
        check(sp, info["coarse"] == coarse and info["fine"] != coarse, f"{ck}: pointer media {info}, expected {'coarse' if coarse else 'fine'}")
        with Section(sp, f"{ck} fixtures"):
            seen = {}
            for key, (who, day, what) in CHIPS.items():
                ui.reveal_row(page, self.row_of(who))
                seen[key] = page.evaluate("""(s) => { const c = document.querySelector(s); if (!c) return null; const i = c.querySelector(':scope > .cal-ctx-ind');
                    return { cls: c.className.toString().slice(0, 80), ind: i ? !i.hidden : null, badge: !!c.querySelector('.excel-calendar__badge--trainee'), cubes: !!c.querySelector('.excel-calendar__worker-cube'),
                             plus: !!c.querySelector('.excel-calendar__add-trainee-btn'), x: !!c.querySelector('.excel-calendar__remove-btn') }; }""", self.sel(who, day))
            rec["chips"] = seen
            for key in CHIPS:
                check(sp, seen[key] is not None, f"{ck}: fixture {key} ({CHIPS[key][2]}) has no chip on the page")
            if all(seen.values()):
                check(sp, seen["F"]["ind"] is True and seen["TR"]["ind"] is True, f"{ck}: the context indicator is not lit on F / TR ({seen['F']} / {seen['TR']}): the slot Cell Notes did not reach the grid")
                check(sp, seen["J"]["ind"] is False, f"{ck}: the context indicator of J is lit although its slot has no note ({seen['J']})")
                check(sp, seen["TR"]["badge"] and not seen["TR"]["plus"], f"{ck}: TR has no trainee badge / still has the trainee + ({seen['TR']})")
                check(sp, seen["TC"]["cubes"], f"{ck}: TC is not a two-cube chip ({seen['TC']})")
                check(sp, seen["F"]["plus"] and seen["J"]["plus"], f"{ck}: F / J carry no trainee + ({seen['F']} / {seen['J']})")
                if not coarse:
                    check(sp, seen["F"]["x"] and seen["J"]["x"], f"{ck}: F / J carry no remove x ({seen['F']} / {seen['J']})")
        with Section(self.problems["W"], f"{ck} real widths"):
            ui.reveal_row(page, self.row_of("dana"))
            rec["realWeek"] = page.evaluate("""(s) => { const c = window.__fx.chipOf(s, 0), m = window.__fx.measure(c), td = c.closest('td'); return { contentW: m.contentW, cellW: Math.round(td.getBoundingClientRect().width * 10) / 10,
                padL: m.padL, ch: m.ch, noteNatural: m.noteNatural, nameText: m.nameText }; }""", self.sel("dana", 2))
        if computed:
            self.run_computed(page, ck)
        self.run_states(page, ck, coarse)
        if sweep:
            self.run_sweep(page, ck, coarse, "week")
        if bidi:
            self.run_bidi(page, ck, grid)
        if dark:
            self.run_dark(page, ck)
        if month:
            have = [False]
            for start_day in (2, 1, 3):
                self.load(page, "user", month=True, start=self.w.d(start_day))
                have = page.evaluate("(sels) => sels.map(s => !!document.querySelector(s))", [self.sel("dana", 2), self.sel("dana", 3), self.sel("dana", 1)])
                if all(have):
                    break
            rec["monthStart"] = self.w.d(start_day)
            if check(sp, all(have), f"{ck}: the month view of {self.w.d(2)} / {self.w.d(1)} / {self.w.d(3)} does not show chips F, J and TR"):
                with Section(self.problems["W"], f"{ck} month real widths"):
                    ui.reveal_row(page, self.row_of("dana"))
                    rec["realMonth"] = page.evaluate("""(s) => { const c = window.__fx.chipOf(s, 0), m = window.__fx.measure(c), td = c.closest('td'); return { contentW: m.contentW, cellW: Math.round(td.getBoundingClientRect().width * 10) / 10, padL: m.padL, ch: m.ch }; }""", self.sel("dana", 2))
                self.run_states(page, ck, coarse, month=True)
                if sweep:
                    self.run_sweep(page, ck, coarse, "month")
        return page

    # ---- served CSS --------------------------------------------------------------------------------------------------
    def check_served_css(self):
        probs = self.problems["P"]
        with Section(probs, "P served css"):
            raw = ui.served_text(CSS_PATH)
            css = unminified(raw)
            lits = {"flex-basis:3ch": "flex-basis:3ch" in css, "flex-shrink:1000": "flex-shrink:1000" in css, "max-inline-size:50%": "max-inline-size:50%" in css,
                    "unicode-bidi:plaintext": "unicode-bidi:plaintext" in css}
            chains = css.count(":not(.chip-commitment):not(.chip-home)")
            hard_floor = "min-inline-size:3ch" in css
            around = []
            for lit in ("flex-basis:3ch", "flex-shrink:1000", "unicode-bidi:plaintext"):
                at = 0
                while True:                                                       # every rule holding the literal: the one of the fix names ``assignment-name`` / ``assignment-note``
                    at = css.find(lit, at)
                    if at < 0:
                        break
                    open_at = css.rfind("{", 0, at)                               # the brace that opens the rule holding the literal
                    depth = css[:open_at].count("{") - css[:open_at].count("}")    # 0 = a top-level rule, 1+ = inside @media / @supports / @layer ...
                    start = max(css.rfind("}", 0, open_at), css.rfind("{", 0, open_at), css.rfind(";", 0, open_at)) + 1
                    selector = css[start:open_at]
                    at += len(lit)
                    if "assignment-name" in selector or "assignment-note" in selector:
                        around.append({"literal": lit, "braceDepth": depth, "selector": selector[:300]})
            check(probs, {r["literal"] for r in around} == {"flex-basis:3ch", "flex-shrink:1000", "unicode-bidi:plaintext"},
                  f"P: the fix's rules (flex-basis:3ch / flex-shrink:1000 / unicode-bidi:plaintext on assignment-name / assignment-note) were not all found: {[r['literal'] for r in around]}")
            self.evidence["servedCss"] = {"path": CSS_PATH, "bytes": len(raw), "sha256": hashlib.sha256(raw.encode("utf-8")).hexdigest(), "literals": lits, "notChainCount": chains,
                                          "hardFloorPresent": hard_floor, "rules": around}
            for lit, ok in lits.items():
                check(probs, ok, f"P: the served {CSS_PATH} lacks '{lit}'")
            check(probs, chains >= 2, f"P: the served css has {chains} ':not(.chip-commitment):not(.chip-home)' chain(s), expected both flex rules")
            check(probs, not hard_floor, "P: the served css holds 'min-inline-size:3ch' (the hard floor of the first version, superseded)")
            for r in around:
                check(probs, r["braceDepth"] == 0, f"P: the rule with '{r['literal']}' is nested (brace depth {r['braceDepth']}: @media / @supports?)")
                check(probs, ":hover" not in r["selector"] and "pointer" not in r["selector"], f"P: the rule with '{r['literal']}' selects on hover/pointer: {r['selector'][:120]}")

    def check_switch_off(self, page):
        probs = self.problems["P"]
        with Section(probs, "P switch off"):
            self.set_switch(False)
            self.load(page, "user")
            ui.reveal_row(page, self.row_of("dana"))
            off = page.evaluate("""(s) => { const c = window.__fx.chipOf(s, 0); const nm = c.querySelector(':scope > .excel-calendar__assignment-name'), nt = c.querySelector(':scope > .excel-calendar__assignment-note');
                return { linked: !!document.querySelector('link[href*="calendar-annotations.css"]'), enabled: !!document.querySelector('.excel-calendar[data-annotations-enabled]'),
                         name: window.__fx.styles(nm), note: nt ? window.__fx.styles(nt) : null, measure: window.__fx.measure(c) }; }""", self.sel("dana", 2))
            self.evidence["switchOff"] = off
            check(probs, not off["linked"] and not off["enabled"], f"P switch off: the annotation stylesheet is linked ({off['linked']}) / the grid is enabled ({off['enabled']})")
            check(probs, off["name"]["flexBasis"] == "0%", f"P switch off: name flex-basis '{off['name']['flexBasis']}', expected 0% (today)")
            if off["note"]:
                check(probs, off["note"]["flexShrink"] == "1" and off["note"]["maxWidth"] == "100%", f"P switch off: note flex-shrink/max-width '{off['note']['flexShrink']}'/'{off['note']['maxWidth']}', expected 1 / 100%")

    # ---- Firefox (optional) ------------------------------------------------------------------------------------------
    def firefox_suite(self):
        rec = {"requested": True}
        self.evidence["firefox"] = rec
        base = os.path.join(os.environ.get("LOCALAPPDATA", ""), "ms-playwright")
        found = sorted(glob.glob(os.path.join(base, "firefox-*", "firefox", "firefox.exe")))
        rec["installed"] = [os.path.relpath(p, base) for p in found]
        rec["expectedByPlaywright"] = "firefox-1509 (playwright 1.58.0, browsers.json)"
        if not found:
            rec["ran"] = False
            rec["reason"] = "no installed Firefox binary"
            return
        try:
            fx = self.ctx.playwright.firefox.launch(executable_path=found[-1], headless=True)
        except Exception as ex:  # noqa: BLE001 - recorded: an engine that cannot be launched is a limit, not a failure of the app
            rec["ran"] = False
            rec["reason"] = f"launch failed: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"
            return
        try:
            rec["version"] = fx.version
            before = len(self.states)
            self.run_context("ffEN", "en-US", {"width": 1440, "height": 900}, False, month=False, browser=fx)
            self.run_context("ffHE", "he-IL", {"width": 1440, "height": 900}, False, month=False, browser=fx)
            rec["ran"] = True
            rec["states"] = len(self.states) - before
        except Exception as ex:  # noqa: BLE001 - recorded
            rec["ran"] = False
            rec["reason"] = f"suite failed: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:300]}"
        finally:
            try:
                fx.close()
            except Exception:  # noqa: BLE001
                pass

    def cross_checks(self):
        probs = self.problems["W"]

        def pick(ck):
            return {(s["chip"], s["state"], s["forcedW"], s["view"]): s for s in self.states if s["ctx"] == ck and s["forcedW"] is not None}
        en, he = pick("fineEN"), pick("fineHE")
        for k, a in en.items():
            b = he.get(k)
            if b is None:
                continue
            for field in ("name", "note", "spill"):
                check(probs, near(a["fix"][field], b["fix"][field], 0.6), f"RTL mirror {k}: {field} {a['fix'][field]} px on the LTR page, {b['fix'][field]} px on the RTL page")
        self.evidence["rtlMirrorCompared"] = len(set(en) & set(he))


def tables():
    return [t for t in DIGEST_TABLES if has_table(t)]


def run(ctx):
    r = Run(ctx)
    ev = r.evidence
    ev.update({"role": r.role, "build": r.build[:7], "buildHasFix": r.has_fix, "testSha256": sha256_file(os.path.abspath(__file__)),
               "harnessHead": subprocess.run(["git", "-C", common.WORKTREE_DIR, "rev-parse", "HEAD"], capture_output=True, text=True, timeout=60).stdout.strip(),
               "engines": {"chromium": ctx.browser.version}, "contexts": {}, "limits": []})
    r.initial_switch = r.switch_row()
    r.switch_on = bool(r.initial_switch)
    ev["initialSwitch"] = r.initial_switch
    r.pref_before = {"moladmin_oren": db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (r.creator,))}
    ev["preferredLanguageBefore"] = dict(r.pref_before)
    tabs = tables()
    digest_start, digest_read_before, digest_read_after, digest_end, leftovers = None, None, None, None, None
    try:
        digest_start = db.table_digests(tabs)
        with Section(r.problems["setup"], "setup/fixtures"):
            if not r.initial_switch:
                r.set_switch(True)
            r.make_fixtures()
        if len(r.rows) != 8 or len(r.note_ids) != 2:
            raise AssertionError(f"only {len(r.rows)} of 8 chips and {len(r.note_ids)} of 2 slot notes were created: {sorted(r.rows)}; setup problems: {r.problems['setup']}")
        digest_read_before = db.table_digests(tabs)
        r.check_served_css()
        wanted = [c.strip() for c in (r.args.get("contexts") or "fineEN,touchEN,fineHE,touchHE").split(",") if c.strip()]
        ev["contextsRequested"] = wanted
        if "fineEN" in wanted or "switchoff" in wanted:
            page = r.run_context("fineEN", "en-US", {"width": 1440, "height": 900}, False, computed=True, dark=True) if "fineEN" in wanted else r.open_context("fineEN", "en-US", {"width": 1440, "height": 900}, False)
            if "fineEN" in wanted:
                r.run_commitment(page, "fineEN")
        if "touchEN" in wanted:                    # both English contexts BEFORE the first Hebrew one: a Hebrew request stores he-IL as the user's language, and every later login would start in it
            r.run_context("touchEN", "en-US", {"width": 412, "height": 915}, True)
        if r.args.get("firefox"):                  # an English context too: before the first Hebrew request
            r.firefox_suite()
        else:
            ev["firefox"] = {"requested": False, "ran": False, "reason": "not requested (--arg firefox=1)"}
        if "fineHE" in wanted:
            r.run_context("fineHE", "he-IL", {"width": 1440, "height": 900}, False)
        if "touchHE" in wanted:
            r.run_context("touchHE", "he-IL", {"width": 412, "height": 915}, True)
        r.cross_checks()
        digest_read_after = db.table_digests(tabs)
        if "fineEN" in r.contexts:
            r.check_switch_off(r.contexts["fineEN"]["page"])
    finally:
        try:
            if r.initial_switch is not None and r.switch_row() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
        except Exception as ex:  # noqa: BLE001 - recorded: the run must still clean its fixtures
            ev["observations"].append({"switchRestoreFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
            ctx.notes.append(f"the switch was not put back to {r.initial_switch}: {type(ex).__name__}")
        try:
            for ck in [k for k in r.contexts if k.endswith("HE")]:
                ctx.close_context(r.contexts[ck]["context"], ck)
            en_page = (r.contexts.get("fineEN") or {}).get("page") or r.page("moladmin_oren")
            target = r.pref_before.get("moladmin_oren")
            if target and db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (r.creator,)) != target:
                restore_preferred_language(en_page, r.creator, target)
        except Exception as ex:  # noqa: BLE001 - recorded
            ev["observations"].append({"languageRestoreFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
        leftovers = r.remove_fixtures()
        digest_end = db.table_digests(tabs) if digest_start is not None else None
        ev["cleanup"] = leftovers
        ev["finalSwitch"] = r.switch_row()
        ev["preferredLanguageAfter"] = {"moladmin_oren": db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (r.creator,))}
        ev["problemsSoFar"] = {c: list(p) for c, p in r.problems.items()}
        ctx.save("evidence_partial", ev)           # kept even when the run stops early (the verdict below writes the final file)

    q = r.problems["Q"]
    if digest_read_before is not None and digest_read_after is not None:
        diff = db.diff_digests(digest_read_before, digest_read_after)
        ev["readOnlyDiff"] = diff
        check(q, not diff, f"Q: the measurement phase wrote to the database: {json.dumps(diff)[:300]}")
    else:
        q.append("Q: the run did not reach the end of its reads - no read-only digest comparison")
    if digest_start is not None and digest_end is not None:
        diff = db.diff_digests(digest_start, digest_end)
        ev["endDiff"] = diff
        check(q, not diff, f"Q: the database differs from its start after the cleanup: {json.dumps(diff)[:300]}")
    check(q, not any(v for v in (leftovers or {}).values()), f"Q: cleanup left fixtures behind: {leftovers}")
    check(q, r.switch_row() == r.initial_switch, f"Q: the switch is {r.switch_row()}, it was {r.initial_switch} when the run started")
    check(q, ev.get("preferredLanguageAfter") == r.pref_before, f"Q: stored languages {ev.get('preferredLanguageAfter')}, were {r.pref_before}")
    check(q, not r.page_errors, f"Q: uncaught page errors: {r.page_errors[:5]}")
    check(q, not r.dialogs, f"Q: native dialogs opened: {r.dialogs[:5]}")
    ev["states"] = len(r.states)
    ev["sweeps"] = r.sweeps
    ev["bidi"] = r.bidi
    ev["consoleErrors"] = r.console_errors[:30]
    ev["failedResponses"] = r.failed[:40]
    premise = [s for s in r.states if s["chip"] == "F" and s["state"] == "ind" and s["forcedW"] == 94 and s["ctx"] == "fineEN"]
    ev["premise"] = {"nameAtF94Indicator": premise[0]["fix"]["name"] if premise else None, "noteAtF94Indicator": premise[0]["fix"]["note"] if premise else None,
                     "defectReproduced": bool(premise) and premise[0]["fix"]["name"] is not None and premise[0]["fix"]["name"] <= 0.5}
    ev["limits"] += ["Chromium only unless firefox=1 ran (see 'firefox')",
                     "the 16,940-case sweep of the review is re-run in-page on synthetic clones of one real chip (control sets x note lengths x widths 30-138 px)",
                     "the rr1 table is asserted where the page's ch and the note's natural width match rr1's (ch 6.7, note 101 px) AND where the state's outcome does not depend on them (the Flexbox model at the page's inputs equals the model at rr1's); the other states are asserted against the model (which reproduces all 24 rr1 rows) at the page's measured inputs"]
    cases = {c: {"result": "PASS" if not p else "FAIL", "problems": p} for c, p in r.problems.items()}
    ev["cases"] = cases
    problems = [p for ps in r.problems.values() for p in ps]
    ev["problems"] = problems
    ctx.save("evidence", ev)
    ctx.save("states", r.states)
    summary = ", ".join(f"{c}={v['result']}" for c, v in cases.items())
    assert not problems, f"{len(problems)} problem(s) on build {r.build[:7]} (role {r.role}; cases: {summary}):\n  - " + "\n  - ".join(problems[:80])
    return {"build": r.build[:7], "role": r.role, "cases": {c: v["result"] for c, v in cases.items()}, "states": len(r.states), "cleanup": leftovers}


if __name__ == "__main__" and "--selftest" in sys.argv:
    selftest()
