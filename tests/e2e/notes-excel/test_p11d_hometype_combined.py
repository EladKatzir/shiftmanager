"""Plan 11 + hometype sync + Justice, COMBINED build: the browser pass of the hometype / qualification-chip line on the merged tree
(``docs/superpowers/plans/2026-12-17-hometype-qualification-chips-MERGE-HANDOFF.md`` sections 5 and 6) together with the points where the
three lines meet (custom shift colours x hometype rows, audit capture x the home-rotation sync).

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane 2 --only "test_p11d_hometype_combined*"``.  Lanes 2-5 only, never lane 1, never the live :5000 DB.
``--arg sections=a,b`` runs only the named sections (a development run; later sections need the earlier ones' data, so a subset ends RED with a
``PARTIAL RUN`` line).  Sections, in the order they run:

  setup        the actors, the stored PreferredLanguage of each, id floors, the premise "no home type in this molecule yet" (a first-time user)
  first_time   /Admin/HomeTypes with no rotation: explanation panel (open, readable, EN + HE), the ONE editor with only Create visible, the preview chips
               readable in light / dark, no Advanced section yet, the empty state
  create       a rotation made through the editor card (audit HomeTypeCreated); New / Edit toggle exactly one of Create / Save; Advanced appears
  assign       four people assigned through the page, one at a time (audit HomeTypeUsersAssigned each); the HOME rows are stamped and reach 4 months
  matrix       By User Shifts / Chores / Overview / Team x EN + HE x light + dark x desktop + 375 px: sub-label, qualification chip (none / one / several
               / very long / hostile / Hebrew acronym), nothing for people with neither; By Shift views carry neither; contrast of both >= 4.5 measured
               over the composited ancestor backgrounds
  colours      COMBINED-ONLY: custom shift types WITH a colour (made through the Blueprints form), assigned to people with and without sub-label / chip:
               By Shift name cell and boxes readable, By User rows not recoloured and not broken, chips keep contrast in dark
  live         two tabs: the calendar is open in tab A, tab B assigns / unassigns a person: the sub-label appears / goes in A (SignalR)
  manual_home  a HOME row with no stamp (made through the calendar's own assign endpoint) survives a rule change; the old stamped days are replaced
  lifecycle    edit (HomeTypeUpdated), deactivate / activate (HomeTypeActiveChanged x2, the sub-label goes and comes back), override (HomeTypeOverrideSaved),
               Advanced generate (HomeTypeGenerated Mode=KeepManualChanges), banner + Resync (HomeTypeGenerated Mode=Resync), unassign (HomeTypeUserUnassigned)
  lead         the Squad-Leader-class test user (template Lead): the page opens, the assign list holds only Lead-or-lower people (control: the molecule admin's
               list holds the senior ones), assigning generates stamped HOME rows up to 4 months; a rotation holding a senior person is locked (note, no Edit /
               Deactivate / Delete) and a direct POST Delete is refused with the Hebrew message
  delete       HomeTypeDeleted for both rotations (and every HOME row of the rotation leaves)
  audit_pages  /Admin/AuditLog and /Owner/Hub/AuditSearch show the named rows (EN, HE, light, dark)

Audit rule checked at EVERY write step: exactly ONE hand-written row of the step's action, no other hand-written ``HomeType*`` row, and NO
``Auto:ShiftAssignment:*`` / ``Auto:ShiftInstance:*`` row (the sync runs inside a suppress-only scope).  ``Auto:AppUser:Modified`` (the person's
HomeTypeId) is legitimate; any other automatic row is listed in the evidence (``autoKinds``) and the run notes, not failed.

Fixtures (labelled ``QA-p11d-<run id>``): the home types and their HOME rows are made through the page itself; fixture writes are used ONLY where
the product has no UI path or a UI path would be disproportionate, and each is listed in the evidence (``fixtureWrites``): the qualifications of seven people
(the real UI is the Admin profile form, a full-page save; the chip needs none / one / several / very long / hostile values), the "banner" state (the product
only raises the banner when a sync could not run, which the UI cannot make happen), the senior person on a rotation (assigned through the page by the
molecule admin, no fixture), and the clean-up.  Everything is removed in a ``finally``.

Evidence: ``test_p11d_hometype_combined_evidence.json`` and screenshots ``p11d_*.png`` in the run's evidence folder.
"""
import calendar
import contextlib
import datetime
import html
import io
import json
import os
import re
import time
import xml.etree.ElementTree as ET

import common
import db
import scn
import ui
from playwright.sync_api import TimeoutError as PlaywrightTimeout
from probe_kit import Section, check, preferred_language, set_culture

TAGS = ("p11", "p11d", "hometype", "colours", "audit", "combined")
DEFAULT = False

ACTOR = "moladmin_oren"            # MoleculeAdmin (rank 3) of the Oren molecule, desk Tzafona: the page, the calendars
LEAD = "lead.alhut.tzafona@test"   # template Lead (rank 20), desk Tzafona
OWNER = common.OWNER_PERSONA       # owner2: Blueprints, Owner audit search
SENIOR_EMAIL = "kabar.tzafona@test"   # BRDirector (rank 10): senior to the Lead, junior to the molecule admin

PAGE = "/Admin/HomeTypes"
LONG_QUAL = "Advanced Wilderness Search And Rescue Instructor Certified Maritime Evacuation Specialist"
HOSTILE_QUAL = "<img src=x onerror=alert(1)>"
HE_ACRONYM = 'מ"כ'

# The people: (key) -> user id (alhut5..alhut10 + alhut3 of desk Tzafona, none of them a harness "subject" person), whether the rotation holds them, their qualifications.
PEOPLE = {
    "none":    {"uid": 82, "rotation": False, "certs": None},
    "ht_only": {"uid": 78, "rotation": True, "certs": None},
    "one":     {"uid": 79, "rotation": True, "certs": json.dumps(["First Aid"]), "chip": ("First Aid", "First Aid")},
    "several": {"uid": 80, "rotation": True, "certs": json.dumps(["Pilot", "Medic", "Driver"]), "chip": ("Pilot+", "Pilot, Medic, Driver")},
    "long":    {"uid": 81, "rotation": False, "certs": json.dumps([LONG_QUAL]), "chip": (LONG_QUAL, LONG_QUAL)},
    "hostile": {"uid": 83, "rotation": True, "certs": json.dumps([HOSTILE_QUAL, HE_ACRONYM], ensure_ascii=False),
                "chip": (HOSTILE_QUAL + "+", HOSTILE_QUAL + ", " + HE_ACRONYM)},
    "legacy":  {"uid": 76, "rotation": False, "certs": HE_ACRONYM + ", חובש", "chip": (HE_ACRONYM + "+", HE_ACRONYM + ", חובש")},
}
CONTROL_UID = 77                   # no rotation, no qualification, no coloured shift: the control row; the Lead assigns this person later
LEAD_ASSIGNEE = CONTROL_UID

# ---- viewports / cultures / themes -----------------------------------------------------------------------------------------
CONTEXTS = (("en", "en-US", None), ("he", "he-IL", None), ("en-375", "en-US", {"width": 375, "height": 812}), ("he-375", "he-IL", {"width": 375, "height": 812}))
THEMES = ("light", "dark")
MIN_CONTRAST = 4.5

# ---- page probes ---------------------------------------------------------------------------------------------------------------
COLOR_LIB = r"""
  const parse = (c) => {
    if (!c) return null;
    let m = c.match(/^rgba?\(([^)]+)\)$/);
    if (m) { const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number); return {r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1}; }
    m = c.match(/^color\(srgb ([^)]+)\)$/);
    if (m) { const p = m[1].split(/[ \/]+/).filter(Boolean).map(Number); return {r: p[0] * 255, g: p[1] * 255, b: p[2] * 255, a: p.length > 3 ? p[3] : 1}; }
    return null;
  };
  const lin = (v) => { v /= 255; return v <= 0.04045 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
  const lum = (c) => 0.2126 * lin(c.r) + 0.7152 * lin(c.g) + 0.0722 * lin(c.b);
  const ratio = (a, b) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };
  const over = (top, bottom, alpha) => { const a = alpha === undefined ? top.a : alpha;
    return {r: top.r * a + bottom.r * (1 - a), g: top.g * a + bottom.g * (1 - a), b: top.b * a + bottom.b * (1 - a), a: 1}; };
  // the colour behind an element: its own background and every translucent ancestor background composited down to the first opaque one
  const surface = (el) => {
    const layers = []; let base = null;
    for (let e = el; e; e = e.parentElement) {
      const c = parse(getComputedStyle(e).backgroundColor);
      if (c && c.a > 0) { layers.push(c); if (c.a >= 0.99) { base = c; break; } }
    }
    let bg = base ? {r: base.r, g: base.g, b: base.b, a: 1} : {r: 255, g: 255, b: 255, a: 1};
    for (let i = (base ? layers.length - 2 : layers.length - 1); i >= 0; i--) bg = over(layers[i], bg);
    return {bg: bg, assumed: !base};
  };
  const effOpacity = (el) => { let o = 1; for (let e = el; e && e !== document.documentElement; e = e.parentElement) o *= parseFloat(getComputedStyle(e).opacity); return o; };
  // the rgb() stops of a gradient painted behind the element (the nearest painted layer decides: a gradient, or an opaque colour)
  const stops = (el) => {
    for (let e = el; e; e = e.parentElement) {
      const cs = getComputedStyle(e);
      if (cs.backgroundImage && cs.backgroundImage.indexOf('gradient(') >= 0) { const m = cs.backgroundImage.match(/rgba?\([^)]*\)/g); return m ? m.map(parse).filter(Boolean) : null; }
      const c = parse(cs.backgroundColor); if (c && c.a >= 0.99) return null;
    }
    return null;
  };
  const contrastOf = (el) => {
    const cs = getComputedStyle(el), fg = parse(cs.color); if (!fg) return null;
    const a = fg.a * effOpacity(el);
    if (a < 0.05) return null;                                       // invisible (a hover-only drag handle, transparent text): not text
    const g = stops(el);
    if (g && g.length) {
      const rs = g.map((st) => ratio(over(fg, st, a), st));
      return {ratio: Math.round(Math.min.apply(null, rs) * 100) / 100, color: cs.color, bg: 'gradient ' + g.map((st) => 'rgb(' + Math.round(st.r) + ',' + Math.round(st.g) + ',' + Math.round(st.b) + ')').join(' -> '), assumed: false, gradient: true};
    }
    const s = surface(el), fgc = over(fg, s.bg, a);
    return {ratio: Math.round(ratio(fgc, s.bg) * 100) / 100, color: cs.color, bg: 'rgb(' + Math.round(s.bg.r) + ', ' + Math.round(s.bg.g) + ', ' + Math.round(s.bg.b) + ')', assumed: s.assumed};
  };
  const visible = (n) => { const r = n.getBoundingClientRect(); const cs = getComputedStyle(n); return r.width > 0 && r.height > 0 && cs.visibility !== 'hidden' && cs.display !== 'none'; };
  const hasText = (n) => Array.from(n.childNodes).some((c) => c.nodeType === 3 && c.textContent.trim());
"""

THEME_JS = r"""async (theme) => {
  if (!document.getElementById('p11d-no-transition')) {
    const s = document.createElement('style'); s.id = 'p11d-no-transition'; s.textContent = '*,*::before,*::after{transition:none !important;animation:none !important}';
    document.head.appendChild(s);
  }
  try { localStorage.setItem('theme', theme); } catch (e) { /* storage may be refused */ }
  document.documentElement.setAttribute('data-theme', theme);
  await new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)));
  return document.documentElement.getAttribute('data-theme');
}"""

# For every row id: the label cell of its first drawn row - the name, the hometype sub-label and the qualification chip with their measured contrast,
# the geometry (does the chip sit inside the cell, is it truncated) and what the row would look like if a shift colour had reached it.
ROWS_JS = r"""(rowIds) => {""" + COLOR_LIB + r"""
  const out = {};
  for (const id of rowIds) {
    const all = Array.from(document.querySelectorAll('tr[data-row-id="' + id + '"]'));
    const tr = all.find((r) => r.style.display !== 'none') || all[0];
    if (!tr) { out[id] = {found: false}; continue; }
    const td = tr.querySelector('td.excel-calendar__row-label');
    const content = td && td.querySelector('.excel-calendar__row-label-content');
    const name = td && td.querySelector('.excel-calendar__row-label-name');
    const sub = td && td.querySelector('.excel-calendar__row-sublabel');
    const subHt = td && td.querySelector('.excel-calendar__row-sublabel--hometype');
    const chips = td ? Array.from(td.querySelectorAll('.user-chip--qual')) : [];
    const chip = chips[0] || null;
    const tdr = td ? td.getBoundingClientRect() : null;
    const info = {found: true, rowCount: all.length, drawn: !!(td && visible(td)),
      rowAttrs: {typeColored: tr.hasAttribute('data-type-colored'), style: tr.getAttribute('style') || ''},
      name: name ? name.textContent.replace(/\s+/g, ' ').trim() : null, nameContrast: name ? contrastOf(name) : null,
      cellBg: td ? getComputedStyle(td).backgroundColor : null, cellOverflowX: td ? td.scrollWidth > td.clientWidth + 1 : null,
      chipCount: chips.length, chipsContainer: td ? td.querySelectorAll('.excel-calendar__row-chips').length : 0,
      contentClass: content ? content.className : null, imgInRow: tr.querySelectorAll('img').length, dir: getComputedStyle(td || tr).direction};
    if (sub) {
      const r = sub.getBoundingClientRect(), cs = getComputedStyle(sub);
      info.sub = {text: sub.textContent.trim(), hometype: !!subHt, cls: sub.className, title: sub.getAttribute('title'), contrast: contrastOf(sub),
        unicodeBidi: cs.unicodeBidi, inside: !!tdr && r.left >= tdr.left - 1 && r.right <= tdr.right + 1, w: Math.round(r.width), visible: visible(sub)};
    }
    if (chip) {
      const r = chip.getBoundingClientRect(), cs = getComputedStyle(chip);
      info.chip = {text: chip.textContent, title: chip.getAttribute('title'), aria: chip.getAttribute('aria-label'), dirAttr: chip.getAttribute('dir'),
        children: chip.children.length, contrast: contrastOf(chip), borderColor: cs.borderTopColor, textOverflow: cs.textOverflow,
        maxWidth: cs.maxWidth, truncated: chip.scrollWidth > chip.clientWidth + 1, w: Math.round(r.width), h: Math.round(r.height), visible: visible(chip),
        inside: !!tdr && r.left >= tdr.left - 1 && r.right <= tdr.right + 1, fontSize: cs.fontSize};
    }
    out[id] = info;
  }
  return {rows: out, overflowX: document.documentElement.scrollWidth > window.innerWidth + 1, theme: document.documentElement.getAttribute('data-theme'),
          dir: document.documentElement.getAttribute('dir'), lang: document.documentElement.getAttribute('lang'),
          gridSub: document.querySelectorAll('.excel-calendar__row-sublabel--hometype').length, gridChip: document.querySelectorAll('.user-chip--qual').length};
}"""

# Contrast of every drawn text element under a root (an explanation panel, the preview, a banner).
TEXTS_JS = r"""(sel) => {""" + COLOR_LIB + r"""
  const out = [];
  for (const root of Array.from(document.querySelectorAll(sel))) {
    for (const n of [root].concat(Array.from(root.querySelectorAll('*')))) {
      if (!hasText(n) || !visible(n)) continue;
      const c = contrastOf(n);
      if (c) out.push({tag: n.tagName.toLowerCase(), cls: String(n.className || '').split(' ')[0], text: n.textContent.trim().slice(0, 40), ratio: c.ratio, color: c.color, bg: c.bg, prim: !!n.closest('.btn--primary'), when: !!n.closest('.regen-banner__when'), gradient: !!c.gradient});
    }
  }
  return out;
}"""

# The action badges of the audit viewers: text contrast against the badge's own (opaque) background, and what makes the badge stand out from its cell.
BADGES_JS = r"""(sel) => {""" + COLOR_LIB + r"""
  const rgbs = (c) => 'rgb(' + Math.round(c.r) + ', ' + Math.round(c.g) + ', ' + Math.round(c.b) + ')';
  const out = [];
  for (const el of Array.from(document.querySelectorAll(sel))) {
    if (!visible(el)) continue;
    const cs = getComputedStyle(el), td = el.closest('td') || el.parentElement;
    const c = contrastOf(el), s = surface(el), cell = surface(td), bcol = parse(cs.borderTopColor);
    out.push({text: el.textContent.trim().slice(0, 36), ratio: c ? c.ratio : null, gradientBg: cs.backgroundImage.indexOf('gradient(') >= 0, bg: rgbs(s.bg), cellBg: rgbs(cell.bg),
      bgVsCell: Math.round(ratio(s.bg, cell.bg) * 100) / 100, borderW: parseFloat(cs.borderTopWidth), borderStyle: cs.borderTopStyle, borderColor: cs.borderTopColor,
      borderAlpha: bcol ? bcol.a : null, borderVsCell: bcol ? Math.round(ratio(over(bcol, cell.bg), cell.bg) * 100) / 100 : null});
  }
  return out;
}"""

# The override editor: is it really on screen and usable (a modal needs .is-open), and what it holds.
OVERRIDE_STATE_JS = r"""() => {
  const e = document.getElementById('override-editor'), cs = getComputedStyle(e), t = document.getElementById('override-dates'), tr = t.getBoundingClientRect();
  const rect = (el) => { const r = el.getBoundingClientRect(); return {w: Math.round(r.width), h: Math.round(r.height)}; };
  const vis = (el) => { const c = getComputedStyle(el), r = el.getBoundingClientRect(); return c.visibility === 'visible' && parseFloat(c.opacity) > 0.9 && r.width > 0 && r.height > 0; };
  const top = document.elementFromPoint(tr.left + tr.width / 2, tr.top + tr.height / 2);
  const card = e.querySelector('.modal-content'), cr = card.getBoundingClientRect(), vw = document.documentElement.clientWidth, vh = document.documentElement.clientHeight;
  const sb = document.getElementById('appSidebar'), sbr = sb ? sb.getBoundingClientRect() : null;
  const cardCentre = document.elementFromPoint(Math.min(Math.max(cr.left + cr.width / 2, 0), vw - 1), Math.min(Math.max(cr.top + cr.height / 2, 0), vh - 1));
  const sk = (el) => !el ? null : (el.id ? '#' + el.id : el.tagName.toLowerCase() + (el.className && String(el.className).split(' ')[0] ? '.' + String(el.className).split(' ')[0] : ''));
  return {card: {left: Math.round(cr.left), top: Math.round(cr.top), right: Math.round(cr.right), bottom: Math.round(cr.bottom)}, viewport: [vw, vh],
          cardInViewport: cr.left >= 0 && cr.top >= 0 && cr.right <= vw && cr.bottom <= vh, textareaCentre: [Math.round(tr.left + tr.width / 2), Math.round(tr.top + tr.height / 2)], textareaHit: sk(top), cardCentreHit: sk(cardCentre),
          editorTransform: cs.transform, editorZ: cs.zIndex, sidebarZ: sb ? getComputedStyle(sb).zIndex : null, sidebarRight: sbr ? Math.round(sbr.right) : null,
          hidden: e.hidden, className: e.className, isOpen: e.classList.contains('is-open'), display: cs.display, visibility: cs.visibility, opacity: cs.opacity, editor: rect(e), textarea: rect(t),
          textareaVisible: vis(t), saveVisible: vis(document.getElementById('override-save-btn')), cancelVisible: vis(document.getElementById('override-cancel-btn')),
          hitIsEditor: !!top && e.contains(top), value: t.value, userName: (document.getElementById('override-user-name') || {}).textContent};
}"""

# Does the page itself overflow the viewport (a mobile browser then widens the layout viewport, and a fixed overlay centres on that wider box), and what overflows.
LAYOUT_JS = r"""() => {
  const cw = document.documentElement.clientWidth, vv = window.visualViewport;
  const sk = (el) => (el.id ? '#' + el.id : el.tagName.toLowerCase() + (el.className && String(el.className).split(' ')[0] ? '.' + String(el.className).split(' ')[0] : ''));
  const off = [];
  for (const el of document.querySelectorAll('body *')) {
    if (el.closest('#override-editor') || el.closest('#appSidebar')) continue;       // the closed sidebar drawer sits off-canvas by design
    const cs = getComputedStyle(el); if (cs.position === 'fixed' || cs.display === 'none' || cs.visibility === 'hidden') continue;
    const r = el.getBoundingClientRect(); if (r.width === 0 || r.height === 0) continue;
    const by = Math.max(r.right - cw, 0 - r.left);
    if (by > 1) off.push({el: sk(el), by: Math.round(by), left: Math.round(r.left), right: Math.round(r.right)});
  }
  off.sort((a, b) => b.by - a.by);
  return {clientW: cw, innerW: window.innerWidth, scrollW: document.documentElement.scrollWidth, vvW: vv ? Math.round(vv.width) : null, vvScale: vv ? vv.scale : null, vvLeft: vv ? Math.round(vv.offsetLeft) : null,
          dir: getComputedStyle(document.documentElement).direction, offenders: off.slice(0, 8), offenderCount: off.length};
}"""

# The open override editor as a user meets it: what a click on each control, on each card corner and on each viewport corner reaches (the sidebar must not
# cover the card; the backdrop must cover everything else), what the backdrop and the card are painted with, and the reading direction.
OVERRIDE_REACH_JS = r"""() => {
  const e = document.getElementById('override-editor'), card = e.querySelector('.modal-content'), cr = card.getBoundingClientRect(), ecs = getComputedStyle(e), ccs = getComputedStyle(card);
  const vw = document.documentElement.clientWidth, vh = document.documentElement.clientHeight, er = e.getBoundingClientRect();
  const sk = (el) => !el ? null : (el.id ? '#' + el.id : el.tagName.toLowerCase() + (el.className && String(el.className).split(' ')[0] ? '.' + String(el.className).split(' ')[0] : ''));
  const at = (x, y) => document.elementFromPoint(Math.min(Math.max(Math.round(x), 0), vw - 1), Math.min(Math.max(Math.round(y), 0), vh - 1));
  const hits = {};
  for (const id of ['override-dates', 'override-save-btn', 'override-cancel-btn', 'override-user-name']) {
    const el = document.getElementById(id); if (!el) { hits[id] = {ok: false, hit: 'missing'}; continue; }
    const r = el.getBoundingClientRect(), t = at(r.left + r.width / 2, r.top + r.height / 2);
    hits[id] = {ok: !!t && (t === el || el.contains(t)), hit: sk(t)};
  }
  const cornerPts = [[cr.left + 16, cr.top + 16], [cr.right - 16, cr.top + 16], [cr.left + 16, cr.bottom - 16], [cr.right - 16, cr.bottom - 16]];   // inside the rounded corners
  const cardCorners = cornerPts.map((p) => { const t = at(p[0], p[1]); return {ok: !!t && card.contains(t), hit: sk(t)}; });
  const vpPts = [[2, 12], [vw - 3, 12], [2, vh - 3], [vw - 3, vh - 3], [vw / 2, 12], [2, vh / 2]];   // y = 12: the dark skip link (z-max, app-wide) peeks 4px at the top
  const backdrop = vpPts.map((p) => { const t = at(p[0], p[1]); return {ok: t === e, hit: sk(t)}; });
  const grid = [];     // a 16 x 9 grid over the viewport (below the skip link's peek): anything that is not the editor sits ABOVE the backdrop (it would not be dimmed)
  for (let gy = 0; gy < 9; gy++) for (let gx = 0; gx < 16; gx++) { const t = at(2 + gx * (vw - 5) / 15, 12 + gy * (vh - 15) / 8); if (!t || !e.contains(t)) grid.push(sk(t)); }
  const alpha = (c) => { const m = c.match(/rgba?\(([^)]+)\)/); if (!m) return null; const p = m[1].split(/[ ,\/]+/).filter(Boolean); return p.length > 3 ? parseFloat(p[3]) : 1; };
  const sb = document.getElementById('appSidebar'), sbr = sb ? sb.getBoundingClientRect() : null;
  const skip = document.querySelector('.skip-link'), skr = skip ? skip.getBoundingClientRect() : null;
  return {gridUncovered: Array.from(new Set(grid)), skipLinkPeek: skr ? Math.round(skr.bottom) : null, hits: hits, cardCorners: cardCorners, backdrop: backdrop, viewport: [vw, vh], editorRect: [Math.round(er.left), Math.round(er.top), Math.round(er.width), Math.round(er.height)],
          position: ecs.position, backdropBg: ecs.backgroundColor, cardBg: ccs.backgroundColor, cardAlpha: alpha(ccs.backgroundColor), cardOpacity: ccs.opacity,
          cardW: Math.round(cr.width), cardH: Math.round(cr.height), editorZ: ecs.zIndex, sidebarZ: sb ? getComputedStyle(sb).zIndex : null,
          sidebarRect: sbr ? [Math.round(sbr.left), Math.round(sbr.top), Math.round(sbr.right), Math.round(sbr.bottom)] : null,
          sidebarOverlapsCardRect: !!sbr && sbr.width > 0 && !(sbr.right <= cr.left || sbr.left >= cr.right || sbr.bottom <= cr.top || sbr.top >= cr.bottom),
          dir: getComputedStyle(document.documentElement).direction, activeId: document.activeElement ? document.activeElement.id : null};
}"""

# By Shift view of one coloured row + By User view of one person's cells: what is drawn, how readable.
SHIFT_ROW_JS = r"""(rowId) => {""" + COLOR_LIB + r"""
  const tr = document.querySelector('tr[data-row-id="' + rowId + '"]');
  if (!tr) return {found: false};
  tr.scrollIntoView({block: 'center'});
  const td = tr.querySelector('td.excel-calendar__row-label');
  const texts = (root) => { const o = []; for (const n of [root].concat(Array.from(root.querySelectorAll('*')))) { if (!hasText(n) || !visible(n)) continue; const c = contrastOf(n); if (c) o.push({cls: String(n.className || '').split(' ')[0], text: n.textContent.trim().slice(0, 30), ratio: c.ratio}); } return o; };
  const chips = Array.from(tr.querySelectorAll('.excel-calendar__assignment')).map((a) => ({style: a.getAttribute('style') || '', texts: texts(a), bg: getComputedStyle(a).backgroundColor}));
  return {found: true, typeColored: tr.hasAttribute('data-type-colored'), rowStyle: tr.getAttribute('style') || '',
          label: td ? {style: td.getAttribute('style') || '', bg: getComputedStyle(td).backgroundColor, texts: texts(td)} : null, chips: chips};
}"""

CELL_CHIPS_JS = r"""([rowId, date]) => {""" + COLOR_LIB + r"""
  const cell = document.querySelector('.excel-calendar__cell[data-row-id="' + rowId + '"][data-date="' + date + '"]');
  if (!cell) return {found: false};
  const chips = Array.from(cell.querySelectorAll('.excel-calendar__assignment')).map((a) => {
    const o = []; for (const n of [a].concat(Array.from(a.querySelectorAll('*')))) { if (!hasText(n) || !visible(n)) continue; const c = contrastOf(n); if (c) o.push({cls: String(n.className || '').split(' ')[0], text: n.textContent.trim().slice(0, 30), ratio: c.ratio}); }
    return {style: a.getAttribute('style') || '', home: a.dataset.isHome || null, colored: /--type-fill/.test(a.getAttribute('style') || ''), texts: o};
  });
  return {found: true, chips: chips};
}"""

FORM_POST_JS = r"""async ([url, fields]) => {
  const tok = document.querySelector('input[name="__RequestVerificationToken"]');
  const p = new URLSearchParams();
  if (tok) p.append('__RequestVerificationToken', tok.value);
  for (const [k, v] of fields) p.append(k, v);
  const r = await fetch(url, {method: 'POST', headers: {'Content-Type': 'application/x-www-form-urlencoded'}, credentials: 'same-origin', body: p, redirect: 'follow'});
  return {status: r.status, url: r.url, text: await r.text()};
}"""

ALERTS_JS = r"""() => Array.from(document.querySelectorAll('.alert')).map((a) => ({cls: a.className, text: a.textContent.replace(/\s+/g, ' ').trim()}))"""

DROPDOWN_JS = r"""(htId) => { const s = document.querySelector('#user-section-' + htId + ' select[name=AssignUserIds]');
  return s ? Array.from(s.options).map((o) => o.value).filter(Boolean).map(Number) : null; }"""

EDITOR_STATE_JS = r"""() => { const vis = (id) => { const e = document.getElementById(id); if (!e) return null; const r = e.getBoundingClientRect(); const cs = getComputedStyle(e);
    return !e.hidden && r.width > 0 && r.height > 0 && cs.display !== 'none' && cs.visibility !== 'hidden'; };
  return {editor: vis('home-type-editor'), create: vis('home-type-create-btn'), save: vis('home-type-save-btn'), cancel: vis('home-type-cancel-btn'),
          newBtn: vis('home-type-new-btn'), title: (document.getElementById('home-type-editor-title') || {}).textContent, editId: (document.getElementById('home-type-edit-id') || {}).value,
          name: (document.getElementById('home-type-name') || {}).value, advanced: !!document.querySelector('details.home-types-advanced'),
          banners: document.querySelectorAll('.regen-banner').length, locked: document.querySelectorAll('.home-types-table__locked').length,
          editBtns: document.querySelectorAll('[data-home-type-edit]').length, previewChips: document.querySelectorAll('#rule-preview-calendar .preview-date').length}; }"""


# ---- small helpers -------------------------------------------------------------------------------------------------------------
_RESX = {}


def resx(key, lang="en"):
    """The value of a resx key of THIS checkout (the harness runs from the checkout under test), or None."""
    path = os.path.join(common.WORKTREE_DIR, "Resources", "SharedResources.resx" if lang == "en" else "SharedResources.he-IL.resx")
    if path not in _RESX:
        root = ET.parse(path).getroot()
        _RESX[path] = {d.get("name"): (d.findtext("value") or "") for d in root.iter("data")}
    return _RESX[path].get(key)


def add_months(d, n):
    """``DateOnly.AddMonths``: the day is clamped to the month's length."""
    y, m = divmod(d.month - 1 + n, 12)
    y, m = d.year + y, m + 1
    return datetime.date(y, m, min(d.day, calendar.monthrange(y, m)[1]))


def dotnet_dow(d):
    """``DayOfWeek``: Sunday 0 ... Saturday 6."""
    return (d.weekday() + 1) % 7


def rule_dates(cycle, days, offsets, anchor, start, end):
    """The dates ``HomeTypeService.GenerateDatesFromRule`` yields (days are .NET day numbers; a date before the anchor has no rotation)."""
    out, d = [], start
    while d <= end:
        if dotnet_dow(d) in days and d >= anchor and (((d - anchor).days // 7) % cycle) in offsets:
            out.append(d)
        d += datetime.timedelta(days=1)
    return out


def monday_of(d):
    return d - datetime.timedelta(days=d.weekday())


def sunday_of(d):
    return d - datetime.timedelta(days=(d.weekday() + 1) % 7)


def iso(d):
    return d.isoformat()


def home_rows(user_id, frm=None, stamped=None, ht=None):
    """HOME-family assignments of a person: [{id, date, stamp}], optionally from a date on, only stamped / only unstamped, only one rotation's."""
    sql = ("SELECT sa.Id AS id, substr(si.WorkDate, 1, 10) AS date, sa.GeneratedByHomeTypeId AS stamp, sa.SourceTimeOffRequestId AS tor "
           "FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId JOIN ShiftTypes st ON st.Id = si.ShiftTypeId "
           "WHERE sa.UserId = ? AND st.Key IN ('HOME', 'HOME_PM', 'HOME_AM')")
    params = [user_id]
    if frm is not None:
        sql += " AND substr(si.WorkDate, 1, 10) >= ?"
        params.append(iso(frm))
    if stamped is True:
        sql += " AND sa.GeneratedByHomeTypeId IS NOT NULL"
    elif stamped is False:
        sql += " AND sa.GeneratedByHomeTypeId IS NULL"
    if ht is not None:
        sql += " AND sa.GeneratedByHomeTypeId = ?"
        params.append(ht)
    return db.q(sql + " ORDER BY date", tuple(params))


def dates_of(rows):
    return sorted({r["date"] for r in rows})


AUDIT_COLS = "Id, Action, CompanyId, EntityType, EntityId, Description, Details, UserId, SubjectUserId, Timestamp"


def audit_floor():
    return db.scalar("SELECT COALESCE(MAX(Id), 0) FROM AuditLogs")


def audit_rows_after(floor):
    return [dict(r) for r in db.q(f"SELECT {AUDIT_COLS} FROM AuditLogs WHERE Id > ? ORDER BY Id", (floor,))]


def compact(r):
    return f"#{r['Id']} {r['Action']} [{r['EntityType']} {r['EntityId']}] desk={r['CompanyId']} user={r['UserId']} subj={r['SubjectUserId']} | {r['Description']} | {(r['Details'] or '')[:200]}"


def post_form(page, url, fields):
    return page.evaluate(FORM_POST_JS, [url, fields])


def alert_texts(page):
    return page.evaluate(ALERTS_JS)


def error_alert_text(html_text):
    m = re.search(r'alert--danger">(.*?)</div>', html_text, re.S)
    return html.unescape(re.sub(r"\s+", " ", m.group(1))).strip() if m else None


def goto_ht(page, ids, extra=""):
    return ui.goto(page, f"{PAGE}?MoleculeId={ids.mol}{extra}")


def goto_wait_theme(page, theme):
    page.evaluate(THEME_JS, theme)


FEEDBACK_SEEN = []


def dismiss_feedback(page):
    """The layout opens a blocking FeedbackModal for the TempData message of the request just made (Created / Assigned / ...): read it, press OK.
    Returns its text, or None when no modal opened."""
    modal = page.locator("#js-feedback-modal.is-open")
    try:
        modal.wait_for(state="visible", timeout=3000)
    except PlaywrightTimeout:
        return None
    text = " ".join((modal.locator(".feedback-message").first.inner_text() if modal.locator(".feedback-message").count() else modal.inner_text()).split())
    FEEDBACK_SEEN.append(text[:200])
    page.locator('#js-feedback-modal [data-action="ok"]').click()
    page.wait_for_function("() => { const m = document.querySelector('#js-feedback-modal'); return !m || !m.classList.contains('is-open'); }")
    page.wait_for_function("() => !document.querySelector('.modal-backdrop.is-open')")
    return text


def submit_nav(page, selector):
    """Click a submit control and wait for the page the handler redirects to (and dismiss the message modal it opens)."""
    with page.expect_navigation(wait_until="domcontentloaded"):
        page.click(selector)
    page.wait_for_load_state("networkidle")
    dismiss_feedback(page)


def confirm_nav(page, selector):
    """Click a control whose form carries ``data-confirm-modal`` and confirm it in the modal."""
    page.click(selector)
    btn = page.locator('#js-confirm-modal [data-action="confirm"]')
    btn.wait_for(state="visible")
    with page.expect_navigation(wait_until="domcontentloaded"):
        btn.click()
    page.wait_for_load_state("networkidle")
    dismiss_feedback(page)


def week_url(ids, view, start, mode="user"):
    if view == "shifts":
        return f"/Calendar/Shifts?MoleculeId={ids.mol}&JobTypeId={ids.jt}&Mode={mode}&ViewMode=week&Start={iso(start)}"
    if view == "chores":
        return f"/Calendar/Chores?MoleculeId={ids.mol}&ViewMode=week&Start={iso(start)}"
    if view == "overview":
        return f"/Calendar/Overview?ViewMode=week&Start={iso(start)}"
    return f"/Calendar/Team?ViewMode=week&Start={iso(start)}"


VIEWS = ("shifts", "chores", "overview", "team")


# ---- the run -------------------------------------------------------------------------------------------------------------------
class Run:
    def __init__(self, ctx):
        self.ctx = ctx
        self.ids = scn.Ids()
        self.label = db.qa_label("p11d")
        self.problems, self.notes = [], []
        self.ev = {"label": self.label, "lane": common.LANE, "audit": {}, "matrix": {}, "fixtureWrites": [], "cover": {}}
        self.page_errors, self.dialogs = [], []
        self.cleanups = []
        self.uid = {}
        self.pref_before = {}
        self.names = {"ht1": f"{self.label}-A", "ht1he": f"{self.label}-סבב", "lock": f"{self.label}-LOCK", "lockhe": f"{self.label}-נעול"}
        self.state = {}
        self.today = datetime.date.today()
        self.week = sunday_of(self.today)
        wanted = (ctx.args.get("sections") or "").strip()
        self.only = {s for s in re.split(r"[,\s]+", wanted) if s}
        self.cover = self.ev["cover"]

    # -- plumbing --
    def want(self, name):
        return not self.only or name in self.only

    def cov(self, key, n=1):
        self.cover[key] = self.cover.get(key, 0) + n

    def login(self, persona, culture=None, viewport=None):
        kw = {}
        if viewport:
            kw = {"viewport": viewport, "is_mobile": True, "has_touch": True, "device_scale_factor": 2}
        context, page = self.ctx.login(persona, **kw)
        page.on("pageerror", lambda e: self.page_errors.append(f"{persona}: {e}"))
        page.on("dialog", lambda d: (self.dialogs.append(f"{persona}: {d.type} {d.message[:80]}"), d.dismiss()))
        # the stored PreferredLanguage follows the last request of the user (an earlier section may have left he-IL): every login pins its culture
        set_culture(context, culture or "en-US")
        return context, page

    def fixture(self, sql, params=()):
        self.ev["fixtureWrites"].append(re.sub(r"\s+", " ", sql)[:160])
        return db.fixture_write(sql, params, label=self.label)

    def shot(self, page, name):
        try:
            return ui.shot(page, f"p11d_{name}")
        except Exception as ex:  # a screenshot is evidence, never a verdict
            self.notes.append(f"screenshot {name} failed: {type(ex).__name__}")
            return None

    def check_texts(self, where, got, key=None):
        """Every drawn text in ``got`` reads at MIN_CONTRAST or more, except the text of a primary (blue) button: its white-on-#5B9BD5 token is an app-wide
        known limitation (2.96:1 in dark, identical on the Justice-only baseline), measured apart: recorded in the evidence and the notes, never silently dropped."""
        plain = [g for g in got if not g.get("prim")]
        prim = [g for g in got if g.get("prim")]
        low = [g for g in plain if g["ratio"] < MIN_CONTRAST]
        check(self.problems, bool(plain) and not low, f"{where}: text below {MIN_CONTRAST}:1: {low[:3]} (measured {len(plain)})")
        if key:
            self.ev.setdefault("contrast", {})[key] = {"n": len(plain), "min": min([g["ratio"] for g in plain] or [0]), "primaryButtonN": len(prim), "primaryButtonMin": min([g["ratio"] for g in prim] or [0])}
        lowp = [g for g in prim if g["ratio"] < MIN_CONTRAST]
        if lowp:
            self.notes.append(f"KNOWN LIMITATION (app-wide .btn--primary, not asserted): {where}: primary button text {min(g['ratio'] for g in lowp)}:1")
        return plain

    def check_preview(self, page, where):
        """The preview chips of the rule editor, the weekday <em> in particular, in light and dark."""
        n = page.locator("#rule-preview-calendar .preview-date").count()
        for theme in THEMES:
            goto_wait_theme(page, theme)
            got = page.evaluate(TEXTS_JS, "#rule-preview-calendar")
            ems = [g for g in got if g["tag"] == "em"]
            check(self.problems, n > 0 and len(ems) == n, f"{where} {theme}: {n} preview chips but {len(ems)} weekday <em> measured")
            low = [g for g in ems if g["ratio"] < MIN_CONTRAST]
            check(self.problems, not low, f"{where} {theme}: preview weekday <em> below {MIN_CONTRAST}:1: {low[:3]}")
            self.check_texts(f"{where} {theme}", got, key=f"{where}-{theme}")
            self.ev.setdefault("contrast", {})[f"{where}-{theme}"]["weekdayEmMin"] = min([g["ratio"] for g in ems] or [0])
            self.shot(page, f"{where.replace(' ', '-')}-{theme}")
        goto_wait_theme(page, "light")
        self.cov("preview/weekday-em")

    def check_banner(self, page, variant, expect_when):
        """The out-of-date banner: every text, and the 'when' line (never / last generated) in particular, in light and dark."""
        st = page.evaluate(EDITOR_STATE_JS)
        check(self.problems, st["banners"] == 1, f"banner {variant}: the out-of-date banner should show once: {st['banners']}")
        for theme in THEMES:
            goto_wait_theme(page, theme)
            got = page.evaluate(TEXTS_JS, ".regen-banner")
            when = [g for g in got if g.get("when")]          # the text inside .regen-banner__when (the tag helper may wrap it in an inner element)
            when_text = " ".join(g["text"] for g in when)
            check(self.problems, bool(when) and expect_when in when_text, f"banner {variant} {theme}: the 'when' line reads {when_text!r}, expected it to carry {expect_when!r}")
            lowwhen = [g for g in when if g["ratio"] < MIN_CONTRAST]
            check(self.problems, not lowwhen, f"banner {variant} {theme}: the 'when' line is below {MIN_CONTRAST}:1: {lowwhen}")
            self.check_texts(f"banner {variant} {theme}", got, key=f"banner-{variant}-{theme}")
            self.ev.setdefault("contrast", {})[f"banner-{variant}-{theme}"]["whenMin"] = min([g["ratio"] for g in when] or [0])
            self.shot(page, f"banner-{variant}-{theme}")
        goto_wait_theme(page, "light")
        self.cov(f"banner/{variant}")

    def ui_click(self, page, selector, where):
        """A REAL click (Playwright hit-tests it). When something else is on top of the control the click is recorded as a problem and the control's own click
        handler is run from script, so the rest of the section still runs; the fallback is listed in the notes."""
        try:
            page.click(selector, timeout=4000)
            return True
        except PlaywrightTimeout as ex:
            first = " | ".join(l.strip() for l in str(ex).splitlines()[:8] if l.strip() and "waiting" not in l)[:260]
            self.problems.append(f"{where}: a real click on {selector} is blocked: {first}")
            self.notes.append(f"{where}: {selector} could not be clicked for real; its click handler was run from script to let the section go on")
            page.evaluate("(s) => document.querySelector(s).click()", selector)
            return False

    def override_fix_candidate(self, page):
        """Diagnostic only (never an assertion, never a product edit): the same state with a CSS rule injected by the test that undoes the .modal geometry
        (transform / width / max-height / z-index) on the override editor, to show what a fix must achieve."""
        before = page.evaluate(OVERRIDE_STATE_JS)
        page.evaluate("""() => { const s = document.createElement('style'); s.id = 'p11d-fix-candidate';
            s.textContent = '.modal.home-types-override.is-open { transform: none; width: auto; max-width: none; max-height: none; z-index: var(--z-modal); }'; document.head.appendChild(s); }""")
        with contextlib.suppress(PlaywrightTimeout):
            page.wait_for_function("() => getComputedStyle(document.getElementById('override-editor')).transform === 'none'", timeout=3000)
        after = page.evaluate(OVERRIDE_STATE_JS)
        real_click_ok = True
        try:
            page.hover("#override-cancel-btn", timeout=3000)
        except PlaywrightTimeout:
            real_click_ok = False
        shot = self.shot(page, "override-editor-fix-candidate")
        page.evaluate("() => { const s = document.getElementById('p11d-fix-candidate'); if (s) s.remove(); }")
        self.ev["overrideFixCandidate"] = {"before": {k: before[k] for k in ("card", "cardInViewport", "hitIsEditor", "textareaHit", "editorTransform", "editorZ", "sidebarZ")},
                                           "after": {k: after[k] for k in ("card", "cardInViewport", "hitIsEditor", "textareaHit", "editorTransform", "editorZ", "sidebarZ")}, "cancelHoverable": real_click_ok}

    def open_override(self, page, ht, uid, where, diag=False):
        """Click 'Edit override pattern' of a person of the rotation (their people list open already) and assert the editor is REALLY on screen."""
        page.click(f'[data-home-type-override][data-user-id="{uid}"]')
        page.wait_for_function("() => !document.getElementById('override-editor').hidden")
        with contextlib.suppress(PlaywrightTimeout):
            page.wait_for_function("() => getComputedStyle(document.getElementById('override-editor')).opacity === '1'", timeout=4000)
        st = page.evaluate(OVERRIDE_STATE_JS)
        check(self.problems, st["isOpen"] and st["visibility"] == "visible" and float(st["opacity"]) > 0.99, f"{where}: the override editor is not visible after the click (is-open={st['isOpen']}, visibility={st['visibility']}, opacity={st['opacity']}): {st}")
        check(self.problems, st["editor"]["w"] > 200 and st["editor"]["h"] > 100 and st["textarea"]["w"] > 100 and st["textarea"]["h"] > 40, f"{where}: the override editor has no size: {st['editor']} / {st['textarea']}")
        check(self.problems, st["cardInViewport"], f"{where}: the override card is not inside the viewport (card {st['card']} in {st['viewport']}; the editor is transformed {st['editorTransform']}): it sits half off-screen")
        check(self.problems, st["textareaVisible"] and st["saveVisible"] and st["cancelVisible"] and st["hitIsEditor"],
              f"{where}: the textarea is not what a click at its centre {st['textareaCentre']} reaches (it reaches {st['textareaHit']}; the editor's z-index is {st['editorZ']}, the sidebar's {st['sidebarZ']}): {st}")
        check(self.problems, page.locator("#override-dates").is_visible() and page.locator("#override-save-btn").is_visible(), f"{where}: Playwright does not see the textarea / Save as visible")
        if diag:
            self.override_fix_candidate(page)
        return st

    def close_override(self, page, where):
        self.ui_click(page, "#override-cancel-btn", where)
        st = page.evaluate(OVERRIDE_STATE_JS)
        check(self.problems, not st["isOpen"] and st["hidden"] and st["visibility"] == "hidden", f"{where}: Cancel did not close the override editor: {st}")
        check(self.problems, not page.locator("#override-dates").is_visible(), f"{where}: the textarea is still visible after Cancel")
        return st

    def pixels(self, page):
        """The colour of the rendered page at three points outside the override card (the bottom corners and the middle of the trailing edge)."""
        from PIL import Image
        vw, vh = page.evaluate("() => [document.documentElement.clientWidth, document.documentElement.clientHeight]")
        im = Image.open(io.BytesIO(page.screenshot())).convert("RGB")
        k = im.width / vw
        return [im.getpixel((int(x * k), int(y * k))) for x, y in ((vw - 4, vh - 4), (4, vh - 4), (vw - 4, vh // 2))]

    def override_combo(self, page, ht, uid, tag, lang, theme):
        """The override editor opened for real at the current viewport / language / theme, then closed with a real Cancel click: on screen, reachable (the sidebar
        does not cover it), the textarea takes focus and text, Save and Cancel pass Playwright's hit-test, the backdrop dims the page, the card is opaque and
        every text of it reads at MIN_CONTRAST (the primary Save button apart: listed), a screenshot."""
        where = f"override {tag} {lang} {theme}"
        sel = f'[data-home-type-override][data-user-id="{uid}"]'
        goto_wait_theme(page, theme)
        page.locator(sel).scroll_into_view_if_needed()
        before = self.pixels(page)
        layout_closed = page.evaluate(LAYOUT_JS)
        st = self.open_override(page, ht, uid, where)
        after = self.pixels(page)
        rc = page.evaluate(OVERRIDE_REACH_JS)
        res = {"state": {k: st[k] for k in ("card", "viewport", "cardInViewport", "hitIsEditor", "editorTransform", "editorZ", "sidebarZ", "isOpen")}, "reach": rc, "pixelsBefore": before, "pixelsAfter": after,
               "layoutEditorClosed": layout_closed, "layoutEditorOpen": page.evaluate(LAYOUT_JS)}
        if rc.get("skipLinkPeek") is not None and rc["skipLinkPeek"] > 0:
            self.notes.append(f"{where}: the skip link peeks {rc['skipLinkPeek']}px at the top of the page above the backdrop (app-wide dark-theme rule, components.css .skip-link; not the editor)")
        bad = {k: h for k, h in rc["hits"].items() if not h["ok"]}
        check(self.problems, not bad, f"{where}: a click at the centre of these controls does not reach them (the card is covered): {bad}")
        covered = [c for c in rc["cardCorners"] if not c["ok"]]
        check(self.problems, not covered, f"{where}: a card corner is covered by something that is not the card (the sidebar?): {rc['cardCorners']} (sidebar {rc['sidebarRect']}, z {rc['sidebarZ']}; editor z {rc['editorZ']})")
        check(self.problems, int(rc["editorZ"]) > int(rc["sidebarZ"] or 0), f"{where}: the editor's layer {rc['editorZ']} is not above the sidebar's {rc['sidebarZ']}")
        # the backdrop: a full-viewport fixed layer, rgba(0,0,0,.4), above everything else (every viewport corner / edge point hits the editor itself) and it really dims the pixels
        check(self.problems, rc["position"] == "fixed" and rc["editorRect"] == [0, 0, rc["viewport"][0], rc["viewport"][1]], f"{where}: the editor does not cover the viewport: {rc['position']} {rc['editorRect']} in {rc['viewport']}")
        check(self.problems, all(b["ok"] for b in rc["backdrop"]) and not rc["gridUncovered"], f"{where}: the backdrop does not cover the whole page (these sit above it: {rc['gridUncovered']}): {rc['backdrop']}")
        check(self.problems, rc["backdropBg"].replace(" ", "") == "rgba(0,0,0,0.4)", f"{where}: the backdrop colour is {rc['backdropBg']!r}, expected rgba(0, 0, 0, 0.4)")
        dim = [all(abs(a - round(b * 0.6)) <= 6 for a, b in zip(pa, pb)) for pa, pb in zip(after, before)]
        res["dimmed"] = dim
        check(self.problems, all(dim), f"{where}: the page is not dimmed by the backdrop: pixels before {before}, after {after} (expected 60% of each)")
        check(self.problems, (rc["cardAlpha"] or 0) >= 0.99 and float(rc["cardOpacity"]) > 0.99, f"{where}: the card is translucent ({rc['cardBg']}, opacity {rc['cardOpacity']}): the page shows through the text")
        check(self.problems, rc["dir"] == ("rtl" if lang == "he" else "ltr"), f"{where}: the page reads {rc['dir']}, expected {'rtl' if lang == 'he' else 'ltr'}")
        # Playwright's own hit-test of a real click on Save and Cancel (nothing is pressed)
        for btn in ("#override-save-btn", "#override-cancel-btn"):
            try:
                page.click(btn, trial=True, timeout=4000)
            except PlaywrightTimeout as ex:
                self.problems.append(f"{where}: a real click on {btn} would be blocked: {' | '.join(l.strip() for l in str(ex).splitlines()[:8] if l.strip() and 'waiting' not in l)[:240]}")
        # the textarea takes a click (focus) and text; nothing is saved
        orig = page.input_value("#override-dates")
        try:
            page.click("#override-dates", timeout=4000)
            focus = page.evaluate("() => document.activeElement ? document.activeElement.id : null")
            check(self.problems, focus == "override-dates", f"{where}: a click in the textarea does not focus it (the focus is on {focus!r})")
            page.keyboard.type("9")
            typed = page.input_value("#override-dates")
            check(self.problems, len(typed) == len(orig) + 1 and "9" in typed, f"{where}: a typed character did not land in the textarea: {orig!r} -> {typed!r}")
            res["textarea"] = {"focus": focus, "before": orig, "afterTyping": typed}
        except PlaywrightTimeout:
            self.problems.append(f"{where}: the textarea cannot be clicked for real")
        page.fill("#override-dates", orig)
        got = self.check_texts(where, page.evaluate(TEXTS_JS, "#override-editor"), key=f"override-editor-{tag}-{lang}-{theme}")
        res["texts"] = len(got)
        self.shot(page, f"override-open-{tag}-{lang}-{theme}")
        self.close_override(page, f"{where} cancel")
        gone = page.evaluate("() => { const e = document.getElementById('override-editor'); const t = document.elementFromPoint(2, 2); return {isOpen: e.classList.contains('is-open'), hidden: e.hidden, cornerHitsEditor: t === e}; }")
        check(self.problems, not gone["isOpen"] and gone["hidden"] and not gone["cornerHitsEditor"], f"{where}: after Cancel the editor is still open / still covers the page: {gone}")
        self.ev.setdefault("overrideMatrix", {})[f"{tag}/{lang}/{theme}"] = res
        self.cov(f"override/matrix/{tag}")

    def override_sizes(self, page, context, ht, uid):
        """The editor at 1600x1000, 1280x720 and 375x812 as a narrow desktop window (the same page, resized), and at 375x812 as a touch phone (mobile emulation,
        its own context), in English and Hebrew, light and dark."""
        for tag, vp in (("1600x1000", {"width": 1600, "height": 1000}), ("1280x720", {"width": 1280, "height": 720}), ("375x812-window", {"width": 375, "height": 812})):
            page.set_viewport_size(vp)
            for lang, culture in (("en", "en-US"), ("he", "he-IL")):
                set_culture(context, culture)
                goto_ht(page, self.ids)
                page.click(f'[data-home-type-users="{ht}"]')
                for theme in THEMES:
                    self.override_combo(page, ht, uid, tag, lang, theme)
                goto_wait_theme(page, "light")
        page.set_viewport_size({"width": 1600, "height": 1000})
        set_culture(context, "en-US")
        # the phone: its own context (mobile emulation, touch, 2x), one per language
        for lang, culture in (("en", "en-US"), ("he", "he-IL")):
            mctx, mpage = self.login(ACTOR, culture=culture, viewport={"width": 375, "height": 812})
            try:
                goto_ht(mpage, self.ids)
                mpage.click(f'[data-home-type-users="{ht}"]')
                for theme in THEMES:
                    self.override_combo(mpage, ht, uid, "375x812-phone", lang, theme)
                goto_wait_theme(mpage, "light")
            finally:
                self.ctx.close_context(mctx, f"override-375-{lang}")
        # the idle desktop context's culture goes back to what its next request will learn
        set_culture(context, "en-US")

    def shot_at(self, page, name, row_id):
        """A screenshot with the given calendar row scrolled to the middle of the viewport (the label cell is what the evidence is about)."""
        with contextlib.suppress(Exception):
            page.evaluate("(id) => { const r = document.querySelector('tr[data-row-id=\"' + id + '\"]'); if (r) r.scrollIntoView({block: 'center'}); }", row_id)
        return self.shot(page, name)

    # -- audit --
    @contextlib.contextmanager
    def audited(self, step, action, text_re=None, allow_auto=("Auto:AppUser:Modified",), expect=1, details=None, subject=None, actor="actor"):
        """Run a write; afterwards the rows it caused: exactly ``expect`` hand-written row(s) of ``action`` (0 = none at all), no other HomeType* hand-written row,
        no Auto:ShiftAssignment / Auto:ShiftInstance row; other automatic rows are only listed."""
        floor = audit_floor()
        box = {}
        yield box
        rows = audit_rows_after(floor)
        # a row of the write may land a moment after the redirect (the automatic capture is saved with the request): settle once
        if expect and not [r for r in rows if r["Action"] == action]:
            try:
                db.wait_for(lambda: [r for r in audit_rows_after(floor) if r["Action"] == action], timeout=4, what=f"audit row {action}")
            except TimeoutError:
                pass
            rows = audit_rows_after(floor)
        box["rows"] = rows
        named = [r for r in rows if r["Action"] == action]
        hand_ht = [r for r in rows if not r["Action"].startswith("Auto:") and r["Action"].startswith("HomeType")]
        autos = [r for r in rows if r["Action"].startswith("Auto:")]
        shiftish = [r for r in autos if r["Action"].startswith(("Auto:ShiftAssignment:", "Auto:ShiftInstance:"))]
        kinds = {}
        for r in autos:
            kinds[r["Action"]] = kinds.get(r["Action"], 0) + 1
        self.ev["audit"][step] = {"floor": floor, "rows": [compact(r) for r in rows if not r["Action"].startswith("Auto:")] + [f"auto: {k} x{n}" for k, n in sorted(kinds.items())],
                                  "autoKinds": kinds}
        check(self.problems, len(named) == expect, f"audit {step}: expected exactly {expect} {action} row(s), found {len(named)}: {[compact(r) for r in rows][:6]}")
        extra = [r for r in hand_ht if r["Action"] != action]
        check(self.problems, not extra, f"audit {step}: other hand-written HomeType rows were written: {[compact(r) for r in extra]}")
        check(self.problems, not shiftish, f"audit {step}: the sync wrote automatic shift rows (it must be suppressed): {sorted({r['Action'] for r in shiftish})} x{len(shiftish)}")
        other = {k: n for k, n in kinds.items() if k not in allow_auto and not k.startswith(("Auto:ShiftAssignment:", "Auto:ShiftInstance:"))}
        if other:
            self.notes.append(f"audit {step}: additional automatic rows (not failed): {other}")
        if expect and named:
            r = named[0]
            if text_re is not None:
                check(self.problems, re.search(text_re, r["Description"] or ""), f"audit {step}: description {r['Description']!r} does not match {text_re!r}")
            if details is not None:
                check(self.problems, (r["Details"] or "") == details, f"audit {step}: details {r['Details']!r}, expected {details!r}")
            if subject is not None:
                check(self.problems, r["SubjectUserId"] == subject, f"audit {step}: subject user {r['SubjectUserId']!r}, expected {subject!r}")
            check(self.problems, r["EntityType"] == "HomeType", f"audit {step}: entity type {r['EntityType']!r}, expected 'HomeType'")
            check(self.problems, r["CompanyId"] is not None, f"audit {step}: the row names no desk")
            check(self.problems, r["UserId"] == self.uid[actor], f"audit {step}: the row names user {r['UserId']!r}, expected the acting user {self.uid[actor]} ({actor})")
        self.cov(f"audit/{step}")

    # -- top level --
    def go(self):
        steps = (("setup", self.s_setup), ("first_time", self.s_first_time), ("create", self.s_create), ("assign", self.s_assign), ("matrix", self.s_matrix),
                 ("colours", self.s_colours), ("live", self.s_live), ("manual_home", self.s_manual_home), ("lifecycle", self.s_lifecycle), ("lead", self.s_lead),
                 ("delete", self.s_delete), ("audit_pages", self.s_audit_pages))
        for name, fn in steps:
            if name != "setup" and not self.want(name):
                continue
            with Section(self.problems, name):
                fn()
                self.cov(f"section/{name}")

    # ======================================================================================================================
    def s_setup(self):
        ids = self.ids
        for key, email in (("actor", common.persona_email(ACTOR)), ("lead", LEAD), ("owner", common.persona_email(OWNER)), ("senior", SENIOR_EMAIL)):
            uid = db.user_id(email)
            if uid is None:
                raise common.ConfigError(f"the snapshot lacks the user {email}")
            self.uid[key] = uid
        for k in ("actor", "lead", "owner"):
            self.pref_before[k] = preferred_language(self.uid[k])
        self.ev["prefBefore"] = dict(self.pref_before)
        self.floors = {t: db.scalar(f'SELECT COALESCE(MAX(Id), 0) FROM "{t}"') for t in ("ShiftAssignments", "ShiftInstances", "ShiftTypes", "HomeTypes", "HomeTypeOverrides")}
        self.digest_before = db.table_digests(["HomeTypes", "HomeTypeOverrides", "ShiftAssignments", "ShiftInstances", "ShiftTypes"])
        # qualification and rotation columns of every person must end as they start
        self.users_before = {r["Id"]: (r["HomeTypeId"], r["Certifications"], r["HomeGeneratedThrough"]) for r in db.q("SELECT Id, HomeTypeId, Certifications, HomeGeneratedThrough FROM Users")}
        self.home_type_id = db.scalar("SELECT Id FROM ShiftTypes WHERE Key = 'HOME' AND MoleculeId = ?", (ids.mol,))
        self.ev["ids"] = {"mol": ids.mol, "jt": ids.jt, "desk": ids.desk, "homeShiftType": self.home_type_id, "actor": self.uid["actor"], "lead": self.uid["lead"]}
        n = db.count("HomeTypes", "MoleculeId = ?", (ids.mol,))
        check(self.problems, n == 0, f"setup: the molecule already has {n} home type(s): this is not a first-time user's view")
        for key, p in PEOPLE.items():
            row = db.q("SELECT Id, IsActive, HomeTypeId, Certifications, CompanyId, JobTypeId FROM Users WHERE Id = ?", (p["uid"],))
            check(self.problems, bool(row) and row[0]["IsActive"] and row[0]["CompanyId"] == ids.desk and row[0]["JobTypeId"] == ids.jt, f"setup: person {key} ({p['uid']}) is not an active Alhut person of desk Tzafona: {row}")
        # the qualifications: no UI path short of the admin profile form (a full-page save) per person
        for key, p in PEOPLE.items():
            if p["certs"] is not None:
                self.fixture("UPDATE Users SET Certifications = ? WHERE Id = ?", (p["certs"], p["uid"]))
        self.cleanups.append(("qualifications", self.undo_certs))
        self.ev["people"] = {k: {"uid": v["uid"], "rotation": v["rotation"], "certs": v["certs"]} for k, v in PEOPLE.items()}

    def undo_certs(self):
        for key, p in PEOPLE.items():
            self.fixture("UPDATE Users SET Certifications = ? WHERE Id = ?", (self.users_before[p["uid"]][1], p["uid"]))

    # ======================================================================================================================
    def s_first_time(self):
        ids = self.ids
        ev = self.ev.setdefault("firstTime", {})
        for lang, culture, viewport in (("en", "en-US", None), ("he", "he-IL", None), ("en-375", "en-US", {"width": 375, "height": 812})):
            context, page = self.login(ACTOR, culture, viewport)
            try:
                resp = goto_ht(page, ids)
                check(self.problems, resp is not None and resp.status == 200 and ui.path_of(page.url) == PAGE, f"first_time {lang}: the page did not open for {ACTOR} (HTTP {resp.status if resp else None}, {ui.path_of(page.url)})")
                st = page.evaluate(EDITOR_STATE_JS)
                ev[lang] = {"state": st}
                for theme in THEMES:
                    goto_wait_theme(page, theme)
                    key = f"{lang}-{theme}"
                    # the explanation panel: a closed <details>, opened by its summary; its text readable
                    details = page.locator("details.home-types-help")
                    check(self.problems, details.count() == 1, f"first_time {key}: one explanation panel expected, found {details.count()}")
                    if details.count():
                        opened = page.evaluate("() => document.querySelector('details.home-types-help').open")
                        if not opened:
                            page.click("details.home-types-help summary")
                        body = page.locator(".home-types-help__body")
                        check(self.problems, body.is_visible(), f"first_time {key}: the explanation body is not visible after opening")
                        txt = body.inner_text() if body.count() else ""
                        check(self.problems, len(txt) > 40 and "HomeTypes_" not in txt and "[Missing" not in txt, f"first_time {key}: the explanation text is missing or a raw key: {txt[:100]!r}")
                        want = resx("HomeTypes_HowItWorks_Body", "he" if lang.startswith("he") else "en")
                        check(self.problems, bool(want) and want.strip()[:30] in txt, f"first_time {key}: the explanation does not carry the resx text of its language")
                        got = page.evaluate(TEXTS_JS, "details.home-types-help")
                        low = [g for g in got if g["ratio"] < MIN_CONTRAST]
                        check(self.problems, bool(got) and not low, f"first_time {key}: explanation text below {MIN_CONTRAST}:1: {low[:3]} (measured {len(got)})")
                        ev.setdefault("contrast", {})[f"panel-{key}"] = {"n": len(got), "min": min([g["ratio"] for g in got] or [0])}
                        self.cov("firstTime/panel")
                    st = page.evaluate(EDITOR_STATE_JS)
                    # a first-time user sees the editor open (no rotation yet), with Create and not Save
                    check(self.problems, st["editor"] is True and st["create"] is True and st["save"] is False,
                          f"first_time {key}: with no rotation the editor must show Create only (editor={st['editor']} create={st['create']} save={st['save']})")
                    check(self.problems, st["advanced"] is False, f"first_time {key}: the Advanced section must not show before a rotation exists")
                    check(self.problems, page.locator(".empty-state").count() == 1, f"first_time {key}: the empty state is missing")
                    check(self.problems, ev[lang]["state"]["editId"] == "0", f"first_time {key}: edit id {st['editId']!r}")
                    ov = page.evaluate("() => document.documentElement.scrollWidth > window.innerWidth + 1")
                    check(self.problems, not ov, f"first_time {key}: the page overflows horizontally")
                    self.shot(page, f"first-{key}")
                # tick days: the preview draws chips; measure them in both themes
                for d in (1, 2):
                    page.locator(f'input[name=RuleHomeDays][value="{d}"]').check()
                page.fill("[name=RuleAnchor]", iso(monday_of(self.today) - datetime.timedelta(days=14)))
                page.locator("[name=RuleAnchor]").dispatch_event("change")
                page.wait_for_function("() => document.querySelectorAll('#rule-preview-calendar .preview-date').length > 0")
                self.check_preview(page, f"first_time preview {lang}")
                self.cov("firstTime/preview")
            finally:
                self.ctx.close_context(context, "first_time")

    # ======================================================================================================================
    def fill_editor(self, page, name, name_he, cycle, days, offsets, anchor):
        page.fill("#home-type-name", name)
        page.fill("#home-type-name-he", name_he)
        page.fill("[name=RuleCycleWeeks]", str(cycle))
        page.locator("[name=RuleCycleWeeks]").dispatch_event("input")
        page.wait_for_function("(n) => document.querySelectorAll('input[name=RuleWeekOffsets]').length === n", arg=cycle)
        for v in range(7):
            page.locator(f'input[name=RuleHomeDays][value="{v}"]').set_checked(v in days)
        for i in range(cycle):
            page.locator(f'input[name=RuleWeekOffsets][value="{i}"]').set_checked(i in offsets)
        page.fill("[name=RuleAnchor]", iso(anchor))
        page.locator("[name=RuleAnchor]").dispatch_event("change")

    def create_ht(self, page, step, name, name_he, cycle, days, offsets, anchor):
        goto_ht(page, self.ids)
        st = page.evaluate(EDITOR_STATE_JS)
        if not st["editor"]:
            page.click("#home-type-new-btn")
        self.fill_editor(page, name, name_he, cycle, days, offsets, anchor)
        with self.audited(step, "HomeTypeCreated", text_re=re.escape(name)):
            submit_nav(page, "#home-type-create-btn")
        ht = db.scalar("SELECT Id FROM HomeTypes WHERE Name = ?", (name,))
        check(self.problems, ht is not None, f"{step}: the rotation {name!r} was not stored")
        return ht

    def s_create(self):
        ids = self.ids
        context, page = self.login(ACTOR)
        self.state["actor_ctx"] = context
        try:
            anchor = monday_of(self.today) - datetime.timedelta(days=14)
            self.state["rule1"] = {"cycle": 2, "days": [1, 2], "offsets": [0], "anchor": anchor}
            ht = self.create_ht(page, "create", self.names["ht1"], self.names["ht1he"], 2, [1, 2], [0], anchor)
            self.state["ht1"] = ht
            self.cleanups.append(("home types", self.undo_home_types))
            row = db.q("SELECT Name, NameHe, MoleculeId, IsActive, DerivedRule FROM HomeTypes WHERE Id = ?", (ht,))[0]
            rule = json.loads(row["DerivedRule"])
            self.ev["rule1Stored"] = rule
            check(self.problems, row["Name"] == self.names["ht1"] and row["NameHe"] == self.names["ht1he"] and row["MoleculeId"] == ids.mol and row["IsActive"] == 1, f"create: stored row {row}")
            check(self.problems, rule["CycleWeeks"] == 2 and sorted(rule["HomeDays"]) == [1, 2] and rule["WeekOffsets"] == [0] and rule["Anchor"] == iso(anchor), f"create: stored rule {rule}")
            alerts = alert_texts(page)
            self.ev["createAlerts"] = alerts
            check(self.problems, any("alert--success" in a["cls"] and self.names["ht1"] in a["text"] for a in alerts), f"create: no success message naming the rotation: {alerts}")
            # the list now: one row, Edit / Deactivate / Delete, the editor hidden, Advanced present; New and Edit show exactly one of Create / Save
            st = page.evaluate(EDITOR_STATE_JS)
            check(self.problems, st["editor"] is False and st["advanced"] is True and st["editBtns"] == 1 and st["locked"] == 0, f"create: list state {st}")
            page.click("#home-type-new-btn")
            st = page.evaluate(EDITOR_STATE_JS)
            check(self.problems, st["editor"] and st["create"] is True and st["save"] is False and st["name"] == "" and st["editId"] == "0", f"create: New should show Create only: {st}")
            page.click("#home-type-cancel-btn")
            page.click("[data-home-type-edit]")
            st = page.evaluate(EDITOR_STATE_JS)
            check(self.problems, st["editor"] and st["save"] is True and st["create"] is False and st["name"] == self.names["ht1"] and st["editId"] == str(ht),
                  f"create: Edit should show Save only, prefilled: {st}")
            fields = page.evaluate("() => ({cycle: document.querySelector('[name=RuleCycleWeeks]').value, days: Array.from(document.querySelectorAll('input[name=RuleHomeDays]:checked')).map(c => c.value), offs: Array.from(document.querySelectorAll('input[name=RuleWeekOffsets]:checked')).map(c => c.value), anchor: document.querySelector('[name=RuleAnchor]').value, he: document.getElementById('home-type-name-he').value})")
            check(self.problems, fields["cycle"] == "2" and fields["days"] == ["1", "2"] and fields["offs"] == ["0"] and fields["anchor"] == iso(anchor) and fields["he"] == self.names["ht1he"], f"create: Edit prefill {fields}")
            # the preview chips in dark
            page.wait_for_function("() => document.querySelectorAll('#rule-preview-calendar .preview-date').length > 0")
            self.check_preview(page, "create edit-mode preview en")
            # the Advanced section: collapsed, opens, its form readable in dark
            adv = page.locator("details.home-types-advanced")
            check(self.problems, adv.count() == 1 and not page.evaluate("() => document.querySelector('details.home-types-advanced').open"), "create: the Advanced section should be present and collapsed")
            page.click("details.home-types-advanced summary")
            check(self.problems, page.locator("details.home-types-advanced form[action*='handler=Generate']").is_visible(), "create: the Advanced generate form is not visible after opening")
            goto_wait_theme(page, "dark")
            self.check_texts("create: Advanced section dark", page.evaluate(TEXTS_JS, "details.home-types-advanced"), key="advanced-dark")
            self.shot(page, "advanced-dark")
            goto_wait_theme(page, "light")
            self.cov("create/new-edit-toggle")
        finally:
            self.ctx.close_context(context, "create")

    # ======================================================================================================================
    def assign_via_ui(self, page, ht, uid, step):
        goto_ht(page, self.ids)
        page.click(f'[data-home-type-users="{ht}"]')
        sel = page.locator(f"#user-section-{ht} select[name=AssignUserIds]")
        sel.select_option(str(uid))
        with self.audited(step, "HomeTypeUsersAssigned", text_re=r"^Assigned .* to home type ", subject=uid):
            submit_nav(page, f"#user-section-{ht} .home-types-users__add button[type=submit]")

    def check_generated(self, step, uid, ht, rule, extra_skip=()):
        """The HOME rows of the person from today on: every one is stamped with the rotation, except the manual rows this run made (``state['manual']``,
        which the sync keeps and does not double); the stamped dates equal the rule's dates up to today + 4 months."""
        end = add_months(self.today, 4)
        want = rule_dates(rule["cycle"], rule["days"], rule["offsets"], rule["anchor"], self.today, end)
        rows = home_rows(uid, frm=self.today)
        got = dates_of(rows)
        stamped = [r for r in rows if r["stamp"] == ht]
        manual = set(self.state.get("manual", {}).get(uid, ()))
        unstamped = [r for r in rows if r["stamp"] is None]
        foreign = [r for r in rows if r["stamp"] not in (None, ht)]
        check(self.problems, bool(rows) and not foreign, f"{step}: person {uid}: {len(rows)} HOME rows, {len(foreign)} stamped with another rotation")
        check(self.problems, set(dates_of(unstamped)) == manual, f"{step}: person {uid}: unstamped HOME rows {dates_of(unstamped)}, expected exactly the manual ones {sorted(manual)}")
        extra_skip = set(extra_skip) | manual
        want_s = sorted(iso(d) for d in want if iso(d) not in extra_skip)
        check(self.problems, sorted(dates_of(stamped)) == want_s, f"{step}: person {uid}: stamped dates differ from the rule's {len(want_s)} dates up to {iso(end)}: extra {sorted(set(dates_of(stamped)) - set(want_s))[:5]}, missing {sorted(set(want_s) - set(dates_of(stamped)))[:5]}")
        through = db.scalar("SELECT HomeGeneratedThrough FROM Users WHERE Id = ?", (uid,))
        check(self.problems, bool(through) and str(through)[:10] == iso(end), f"{step}: person {uid}: HomeGeneratedThrough {through!r}, expected {iso(end)}")
        if got:
            self.ev.setdefault("generated", {})[f"{step}-{uid}"] = {"count": len(rows), "first": got[0], "last": got[-1], "through": str(through)[:10]}
        self.cov("generated/people")

    def s_assign(self):
        ids = self.ids
        ht = self.state.get("ht1")
        if not ht:
            raise AssertionError("assign: no rotation was created, nothing to assign to")
        context, page = self.login(ACTOR)
        try:
            for key, p in PEOPLE.items():
                if p["rotation"]:
                    self.assign_via_ui(page, ht, p["uid"], f"assign-{key}")
                    check(self.problems, db.scalar("SELECT HomeTypeId FROM Users WHERE Id = ?", (p["uid"],)) == ht, f"assign {key}: HomeTypeId not set")
                    self.check_generated(f"assign-{key}", p["uid"], ht, self.state["rule1"])
            alerts = alert_texts(page)
            check(self.problems, any("alert--success" in a["cls"] for a in alerts), f"assign: no success message: {alerts}")
            # the people on the list; the page shows the rotation's people with their buttons
            goto_ht(page, ids)
            names = page.evaluate("(id) => Array.from(document.querySelectorAll('#user-section-' + id + ' .home-types-users__list li > span')).map(s => s.textContent.trim())", ht)
            check(self.problems, len(names) == sum(1 for p in PEOPLE.values() if p["rotation"]), f"assign: the rotation lists {len(names)} people")
        finally:
            self.ctx.close_context(context, "assign")

    # ======================================================================================================================
    def expect_person(self, tag, key, info, culture_he, theme, page_name):
        """One person's row in one view: what must show and how readable."""
        p = PEOPLE.get(key)
        where = f"{page_name} {tag} {theme} {key}"
        if not info.get("found"):
            self.problems.append(f"matrix {where}: the row user-{p['uid']} is not on the page")
            return
        check(self.problems, info["drawn"], f"matrix {where}: the label cell is not drawn")
        ht_label = self.names["ht1he"] if culture_he else self.names["ht1"]
        has_sub = p["rotation"] and self.state.get("ht_active", True)
        sub = info.get("sub")
        if has_sub:
            ok = bool(sub) and sub["hometype"] and sub["text"] == ht_label
            check(self.problems, ok, f"matrix {where}: sub-label {sub and sub['text']!r}, expected {ht_label!r} (hometype modifier {sub and sub['hometype']})")
            if sub:
                check(self.problems, bool(sub["title"]) and ht_label in sub["title"], f"matrix {where}: sub-label tooltip {sub['title']!r}")
                check(self.problems, sub["contrast"] is not None and sub["contrast"]["ratio"] >= MIN_CONTRAST, f"matrix {where}: sub-label contrast {sub['contrast']}")
                check(self.problems, sub["visible"] and sub["inside"], f"matrix {where}: sub-label not drawn inside the label cell: {sub}")
                self.note_min(f"sub-{theme}", sub["contrast"])
                self.cov("matrix/sub-label")
        else:
            check(self.problems, not (sub and sub["hometype"]), f"matrix {where}: a person without a rotation shows a hometype sub-label {sub}")
            check(self.problems, not sub or not sub["text"], f"matrix {where}: a person without a rotation shows a sub-label {sub}")
        chip = info.get("chip")
        if "chip" in p:
            want_text, want_title = p["chip"]
            check(self.problems, chip is not None and info["chipCount"] == 1, f"matrix {where}: expected ONE qualification chip, found {info['chipCount']}")
            if chip:
                check(self.problems, chip["text"] == want_text, f"matrix {where}: chip text {chip['text']!r}, expected {want_text!r}")
                check(self.problems, chip["title"] == want_title, f"matrix {where}: chip tooltip {chip['title']!r}, expected {want_title!r}")
                check(self.problems, chip["children"] == 0, f"matrix {where}: the chip holds {chip['children']} child element(s): injected markup")
                check(self.problems, chip["dirAttr"] == "auto", f"matrix {where}: chip dir attribute {chip['dirAttr']!r}")
                check(self.problems, chip["contrast"] is not None and chip["contrast"]["ratio"] >= MIN_CONTRAST, f"matrix {where}: chip contrast {chip['contrast']}")
                check(self.problems, chip["visible"] and chip["inside"], f"matrix {where}: chip not drawn inside the label cell: {chip}")
                check(self.problems, bool(chip["aria"]) and want_title in chip["aria"], f"matrix {where}: chip aria-label {chip['aria']!r}")
                self.note_min(f"chip-{theme}", chip["contrast"])
                self.cov("matrix/chip")
                if key == "long":
                    check(self.problems, chip["truncated"] and chip["textOverflow"] == "ellipsis", f"matrix {where}: a very long qualification should be cut with an ellipsis: {chip}")
                    self.cov("matrix/chip-long-truncated")
                if key == "several":
                    check(self.problems, chip["text"].endswith("+"), f"matrix {where}: several qualifications should show first + '+'")
            check(self.problems, info["imgInRow"] == 0, f"matrix {where}: an <img> sits in the row (the hostile qualification became markup)")
        else:
            check(self.problems, chip is None and info["chipCount"] == 0 and info["chipsContainer"] == 0, f"matrix {where}: a person without qualifications shows a chip: {chip}")
        # not recoloured: a By User row of this feature carries no type colour
        check(self.problems, not info["rowAttrs"]["typeColored"] and "--type-fill" not in info["rowAttrs"]["style"], f"matrix {where}: the person row is type-coloured: {info['rowAttrs']}")

    def note_min(self, key, contrast):
        if contrast is None:
            return
        cur = self.ev["matrix"].setdefault("minContrast", {})
        cur[key] = min(cur.get(key, 99), contrast["ratio"])

    def s_matrix(self):
        ids = self.ids
        keys = list(PEOPLE) + ["control"]
        row_ids = [f"user-{PEOPLE[k]['uid']}" for k in PEOPLE] + [f"user-{CONTROL_UID}"]
        res = self.ev["matrix"].setdefault("pages", {})
        for tag, culture, viewport in CONTEXTS:
            he = culture.startswith("he")
            context, page = self.login(ACTOR, culture, viewport)
            try:
                for view in VIEWS:
                    url = week_url(ids, view, self.week)
                    resp = ui.goto(page, url, expect_ok=False)
                    if resp is None or resp.status != 200:
                        self.problems.append(f"matrix {view} {tag}: GET {url} -> {resp.status if resp else None}")
                        continue
                    for rid in row_ids:
                        ui.reveal_row(page, rid)
                    for theme in THEMES:
                        goto_wait_theme(page, theme)
                        got = page.evaluate(ROWS_JS, row_ids)
                        res[f"{view}/{tag}/{theme}"] = {"overflowX": got["overflowX"], "theme": got["theme"], "dir": got["dir"], "gridSub": got["gridSub"], "gridChip": got["gridChip"]}
                        check(self.problems, got["theme"] == theme, f"matrix {view} {tag}: theme {got['theme']!r}, expected {theme}")
                        check(self.problems, got["dir"] == ("rtl" if he else "ltr"), f"matrix {view} {tag}: dir {got['dir']!r}")
                        check(self.problems, not got["overflowX"], f"matrix {view} {tag} {theme}: the page overflows horizontally at this width")
                        for key, rid in zip(keys, row_ids):
                            info = got["rows"][rid]
                            if key == "control":
                                check(self.problems, info.get("found") and not info.get("sub") and not info.get("chip") and info["rowAttrs"]["typeColored"] is False,
                                      f"matrix {view} {tag} {theme} control: the plain row shows extras or is coloured: {info}")
                                continue
                            self.expect_person(tag, key, info, he, theme, view)
                        self.cov(f"matrix/{view}")
                        if theme == "dark" or (tag in ("en", "he-375") and view in ("shifts", "overview")):
                            self.shot_at(page, f"matrix-{view}-{tag}-{theme}", f"user-{PEOPLE['several']['uid']}")
                    goto_wait_theme(page, "light")
                # By Shift: no extras anywhere
                resp = ui.goto(page, week_url(ids, "shifts", self.week, mode="shift"), expect_ok=False)
                if resp is None or resp.status != 200:
                    self.problems.append(f"matrix by-shift {tag}: HTTP {resp.status if resp else None}")
                else:
                    rows = page.evaluate("() => ({rows: document.querySelectorAll('tbody tr[data-row-id]').length, sub: document.querySelectorAll('.excel-calendar__row-sublabel--hometype').length, chip: document.querySelectorAll('.user-chip--qual').length, qualBox: document.querySelectorAll('.row-chips, .excel-calendar__row-chips').length})")
                    check(self.problems, rows["rows"] > 0 and rows["sub"] == 0 and rows["chip"] == 0 and rows["qualBox"] == 0, f"matrix by-shift {tag}: By Shift must carry neither: {rows}")
                    res[f"shift-by-shift/{tag}"] = rows
                    self.cov("matrix/by-shift")
                    if tag in ("en", "he-375"):
                        self.shot(page, f"matrix-by-shift-{tag}")
            finally:
                self.ctx.close_context(context, "matrix")
        self.ev["matrix"]["dialogs"] = list(self.dialogs)
        check(self.problems, not self.dialogs, f"matrix: a native dialog opened (hostile qualification executed?): {self.dialogs[:3]}")

    # ======================================================================================================================
    def create_blueprint(self, page, name, colour):
        ids = self.ids
        ui.goto(page, f"/Owner/Blueprints?SelectedMoleculeId={ids.mol}")
        page.fill("#NewShiftNameEn", name)
        page.fill("#NewShiftNameHe", name + "-he")
        if page.locator("#scopeSelector option[value='1']").count():
            page.select_option("#scopeSelector", "1")
        if page.locator("#NewShiftMoleculeId").count():
            page.select_option("#NewShiftMoleculeId", str(ids.mol))
            page.select_option("#NewShiftJobTypeId", str(ids.jt))
        page.locator("#NewShiftNoColor").uncheck()
        page.fill("#NewShiftColor", colour)
        page.locator("#NewShiftColor").dispatch_event("input")
        page.locator("#NewShiftColor").dispatch_event("change")
        with page.expect_navigation(wait_until="domcontentloaded"):
            page.locator("form:has(#NewShiftNameEn) button[type=submit]").click()
        page.wait_for_load_state("networkidle")
        return db.scalar("SELECT Id FROM ShiftTypes WHERE NameEn = ?", (name,))

    def s_colours(self):
        ids = self.ids
        ev = self.ev.setdefault("colours", {})
        # two custom shift types WITH a colour, made through the real Blueprints form (a dark colour: white ink; a light one: black ink)
        types = {}
        context, page = self.login(OWNER)
        try:
            for key, name, colour in (("dark", f"{self.label}-cdark", "#3D5A80"), ("light", f"{self.label}-clight", "#FFD54F")):
                sid = self.create_blueprint(page, name, colour)
                check(self.problems, sid is not None, f"colours: the Blueprints form did not create {name}")
                if sid is None:
                    continue
                row = db.q('SELECT RowColor, "Key" AS K, MoleculeId, JobTypeId FROM ShiftTypes WHERE Id = ?', (sid,))[0]
                check(self.problems, str(row["K"]).startswith("CUSTOM_") and row["RowColor"] == colour, f"colours: stored {row}")
                types[key] = {"id": sid, "name": name, "colour": colour}
        finally:
            self.ctx.close_context(context, "colours-create")
        if len(types) < 2:
            raise AssertionError("colours: the custom shift types were not created")
        self.state["types"] = types
        self.cleanups.append(("custom shift types", self.undo_types))
        ev["types"] = types
        # assign through the calendar's own endpoint: people WITH sub-label + chip (79, 80), with sub-label only (78), with neither (82); two days
        # a new custom shift type needs ONE person per instance, so each assignment gets its own day; Wed / Thu / Fri / Sun of the week AFTER this one
        # (the rotation's own HOME days are Mon / Tue at this point)
        week2 = self.week + datetime.timedelta(days=7)
        day = lambda n: week2 + datetime.timedelta(days=n)  # noqa: E731
        plan = [("dark", day(3), 79), ("dark", day(4), 78), ("dark", day(5), 82), ("light", day(3), 80), ("light", day(4), 79), ("light", day(0), 82)]
        context, page = self.login(ACTOR)
        try:
            ui.goto_actor_page(page, f"?MoleculeId={ids.mol}&JobTypeId={ids.jt}&Start={iso(week2)}&Mode=shift")
            ev["assignResults"] = []
            for tkey, dd, uid in plan:
                r = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": types[tkey]["id"], "date": iso(dd), "userId": uid})
                j = r.get("json") if isinstance(r.get("json"), dict) else {}
                ok = r["status"] == 200 and j.get("success") is not False and not j.get("error")
                ev["assignResults"].append({"type": tkey, "date": iso(dd), "user": uid, "status": r["status"], "success": j.get("success"), "override": r.get("override"), "message": str(j.get("message") or j.get("error") or "")[:120]})
                check(self.problems, ok, f"colours: AssignEmployee {tkey} {dd} user {uid} was not accepted: {r}")
            ev["assigned"] = [(t, iso(d), u) for t, d, u in plan]
            for lang, culture in (("en", "en-US"), ("he", "he-IL")):
                set_culture(context, culture)
                for theme in THEMES:
                    # --- By Shift: the coloured rows
                    ui.goto(page, week_url(ids, "shifts", week2, mode="shift"))
                    goto_wait_theme(page, theme)
                    for tkey, t in types.items():
                        ui.reveal_row(page, f"shift-{t['id']}")
                        got = page.evaluate(SHIFT_ROW_JS, f"shift-{t['id']}")
                        key = f"by-shift/{lang}/{theme}/{tkey}"
                        ev[key] = {k: got.get(k) for k in ("found", "typeColored", "rowStyle")}
                        check(self.problems, got.get("found") and got["typeColored"] and t["colour"].lower() in got["rowStyle"].lower(), f"colours {key}: the type row is not painted with {t['colour']}: {got.get('rowStyle')!r}")
                        if got.get("found") and got.get("label"):
                            low = [x for x in got["label"]["texts"] if x["ratio"] < MIN_CONTRAST]
                            check(self.problems, got["label"]["texts"] and not low, f"colours {key}: the coloured name cell text is below {MIN_CONTRAST}:1: {low}")
                            ev[key]["nameMin"] = min([x["ratio"] for x in got["label"]["texts"]] or [0])
                        chips = got.get("chips") or []
                        check(self.problems, len(chips) == 3, f"colours {key}: expected the 3 assigned chips of the coloured row, found {len(chips)}")
                        lowc = [x for c in chips for x in c["texts"] if x["ratio"] < MIN_CONTRAST]
                        check(self.problems, not lowc, f"colours {key}: chip text below {MIN_CONTRAST}:1: {lowc[:4]}")
                        ev[key]["chipMin"] = min([x["ratio"] for c in chips for x in c["texts"]] or [0])
                        self.cov("colours/by-shift")
                    counts = page.evaluate("() => ({sub: document.querySelectorAll('.excel-calendar__row-sublabel--hometype').length, chip: document.querySelectorAll('.user-chip--qual').length})")
                    check(self.problems, counts["sub"] == 0 and counts["chip"] == 0, f"colours by-shift {lang} {theme}: hometype extras on a By Shift grid: {counts}")
                    self.shot(page, f"colours-by-shift-{lang}-{theme}")
                    # --- By User: the people rows are untouched, their coloured chips readable
                    ui.goto(page, week_url(ids, "shifts", week2, mode="user"))
                    goto_wait_theme(page, theme)
                    rids = [f"user-{PEOPLE[k]['uid']}" for k in ("one", "several", "ht_only", "none")] + [f"user-{CONTROL_UID}"]
                    for rid in rids:
                        ui.reveal_row(page, rid)
                    got = page.evaluate(ROWS_JS, rids)
                    base_bg = got["rows"][f"user-{CONTROL_UID}"].get("cellBg")
                    for k in ("one", "several", "ht_only", "none"):
                        info = got["rows"][f"user-{PEOPLE[k]['uid']}"]
                        self.expect_person(f"colours-{lang}", k, info, lang == "he", theme, "by-user")
                        check(self.problems, info.get("cellBg") == base_bg, f"colours by-user {lang} {theme} {k}: the label cell background {info.get('cellBg')!r} differs from a plain row's {base_bg!r}")
                    for tkey, dd, uid in plan:
                        ui.reveal_row(page, f"user-{uid}")
                        cc = page.evaluate(CELL_CHIPS_JS, [f"user-{uid}", iso(dd)])
                        k = f"by-user/{lang}/{theme}/{uid}/{tkey}"
                        coloured = [c for c in cc.get("chips", []) if c["colored"] and types[tkey]["colour"].lower() in c["style"].lower()]
                        check(self.problems, cc.get("found") and coloured, f"colours {k}: the cell shows no chip painted {types[tkey]['colour']}: {cc}")
                        low = [x for c in coloured for x in c["texts"] if x["ratio"] < MIN_CONTRAST]
                        check(self.problems, not low, f"colours {k}: chip text below {MIN_CONTRAST}:1: {low[:3]}")
                        ev[k] = {"found": cc.get("found"), "colouredChips": len(coloured), "min": min([x["ratio"] for c in coloured for x in c["texts"]] or [0])}
                        self.cov("colours/by-user-chip")
                    self.shot_at(page, f"colours-by-user-{lang}-{theme}", f"user-{PEOPLE['one']['uid']}")
                goto_wait_theme(page, "light")
        finally:
            self.ctx.close_context(context, "colours")

    def undo_types(self):
        types = self.state.get("types") or {}
        for t in types.values():
            sid = t["id"]
            self.fixture("DELETE FROM ShiftAssignments WHERE ShiftInstanceId IN (SELECT Id FROM ShiftInstances WHERE ShiftTypeId = ?)", (sid,))
            self.fixture("DELETE FROM ShiftInstances WHERE ShiftTypeId = ?", (sid,))
            self.fixture("DELETE FROM ShiftTypes WHERE Id = ?", (sid,))

    # ======================================================================================================================
    def s_live(self):
        ids = self.ids
        ht = self.state["ht1"]
        uid = PEOPLE["none"]["uid"]
        ev = self.ev.setdefault("live", {})
        context, a = self.login(ACTOR)
        try:
            b = context.new_page()
            b.on("pageerror", lambda e: self.page_errors.append(f"live-b: {e}"))
            ui.goto(a, week_url(ids, "shifts", self.week))
            ui.reveal_row(a, f"user-{uid}")
            ui.wait_realtime(a)
            origin = ui.doc_origin(a)
            before = a.evaluate(ROWS_JS, [f"user-{uid}"])["rows"][f"user-{uid}"]
            check(self.problems, before.get("found") and not before.get("sub"), f"live: the premise (no sub-label on tab A) is false: {before.get('sub')}")
            self.assign_via_ui(b, ht, uid, "live-assign")
            self.state["live_uid"] = uid
            a.wait_for_function("(id) => { const r = document.querySelector('tr[data-row-id=\"' + id + '\"] .excel-calendar__row-sublabel--hometype'); return !!r; }", arg=f"user-{uid}", timeout=20000)
            same = ui.doc_origin(a) == origin
            ev["appeared"] = {"inPlace": same}
            if not same:
                self.notes.append("live: tab A reloaded itself to show the sub-label (the label did appear without a manual reload)")
            self.cov("live/appears")
            after = a.evaluate(ROWS_JS, [f"user-{uid}"])["rows"][f"user-{uid}"]
            check(self.problems, after.get("sub") and after["sub"]["text"] == self.names["ht1"], f"live: tab A sub-label {after.get('sub')}")
            self.shot(a, "live-tab-a-after-assign")
            # and the way back: tab B removes the person
            origin = ui.doc_origin(a)
            goto_ht(b, ids)
            b.click(f'[data-home-type-users="{ht}"]')
            with self.audited("live-unassign", "HomeTypeUserUnassigned", text_re=r"^Removed .* from home type ", subject=uid):
                confirm_nav(b, f'#user-section-{ht} form:has(input[name=UnassignUserId][value="{uid}"]) button[type=submit]')
            a.wait_for_function("(id) => !document.querySelector('tr[data-row-id=\"' + id + '\"] .excel-calendar__row-sublabel--hometype')", arg=f"user-{uid}", timeout=20000)
            ev["gone"] = {"inPlace": ui.doc_origin(a) == origin}
            self.cov("live/gone")
            check(self.problems, home_rows(uid, frm=self.today, stamped=True) == [], "live: the unassigned person keeps stamped HOME rows")
            self.state.pop("live_uid", None)
        finally:
            self.ctx.close_context(context, "live")

    # ======================================================================================================================
    def s_manual_home(self):
        ids = self.ids
        ht = self.state["ht1"]
        rule = self.state["rule1"]
        uid = PEOPLE["ht_only"]["uid"]
        ev = self.ev.setdefault("manualHome", {})
        # the new rule: Wednesday + Thursday in the same weeks (cycle 2, week 1, same anchor)
        new = {"cycle": 2, "days": [3, 4], "offsets": [0], "anchor": rule["anchor"]}
        # M2: a Thursday (the NEW rule wants it) in an "on" week; M1: the Friday after it (neither rule wants it); both in the future
        thu = next(d for d in rule_dates(2, [4], [0], rule["anchor"], self.today + datetime.timedelta(days=9), self.today + datetime.timedelta(days=60)))
        fri = thu + datetime.timedelta(days=1)
        context, page = self.login(ACTOR)
        try:
            ui.goto_actor_page(page, f"?MoleculeId={ids.mol}&JobTypeId={ids.jt}&Start={iso(sunday_of(thu))}&Mode=shift")
            made = {}
            for key, day in (("thu", thu), ("fri", fri)):
                r = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": self.home_type_id, "date": iso(day), "userId": uid})
                check(self.problems, r["status"] == 200, f"manual_home: AssignEmployee HOME {key} {day}: {r}")
                row = [x for x in home_rows(uid, frm=day) if x["date"] == iso(day) and x["stamp"] is None]
                check(self.problems, len(row) == 1, f"manual_home: the manual HOME row of {day} is missing or stamped: {home_rows(uid, frm=day)}")
                if row:
                    made[key] = row[0]["id"]
            ev["manualRows"] = made
            self.state.setdefault("manual", {})[uid] = {iso(thu), iso(fri)}
            old_stamped = home_rows(uid, frm=self.today, stamped=True, ht=ht)
            check(self.problems, old_stamped and all(dotnet_dow(datetime.date.fromisoformat(r["date"])) in (1, 2) for r in old_stamped), "manual_home: the premise (stamped Mon/Tue rows) is false")
            # edit the rule through the page: Wed + Thu
            goto_ht(page, ids)
            page.click("[data-home-type-edit]")
            for v in range(7):
                page.locator(f'input[name=RuleHomeDays][value="{v}"]').set_checked(v in new["days"])
            with self.audited("edit", "HomeTypeUpdated", text_re=r"^Updated home type .*\(changed: Rule\)$"):
                submit_nav(page, "#home-type-save-btn")
            alerts = alert_texts(page)
            ev["alerts"] = alerts
            check(self.problems, any("alert--success" in a["cls"] and "removed" in a["text"] and "created" in a["text"] for a in alerts), f"manual_home: the edit message does not carry the sync summary: {alerts}")
            # an ordinary edit leaves no banner
            st = page.evaluate(EDITOR_STATE_JS)
            check(self.problems, st["banners"] == 0, f"manual_home: a banner shows right after a normal edit: {st['banners']}")
            # the manual rows stay, unstamped, same ids
            for key, rid in made.items():
                r = db.q("SELECT Id, GeneratedByHomeTypeId AS g FROM ShiftAssignments WHERE Id = ?", (rid,))
                check(self.problems, len(r) == 1 and r[0]["g"] is None, f"manual_home: the manual {key} row {rid} is gone or stamped now: {r}")
            # the old stamped days are replaced by the new ones; the manual Thursday is not doubled
            self.state["rule1"] = new
            rows = home_rows(uid, frm=self.today)
            stamped = [r for r in rows if r["stamp"] == ht]
            check(self.problems, stamped and all(dotnet_dow(datetime.date.fromisoformat(r["date"])) in (3, 4) for r in stamped), f"manual_home: stamped rows of old days remain: {sorted({r['date'] for r in stamped if dotnet_dow(datetime.date.fromisoformat(r['date'])) not in (3, 4)})[:5]}")
            self.check_generated("manual_home", uid, ht, new)
            all_dates = dates_of(rows)
            want_all = sorted(set(iso(d) for d in rule_dates(2, [3, 4], [0], new["anchor"], self.today, add_months(self.today, 4))) | {iso(fri)})
            check(self.problems, all_dates == want_all, f"manual_home: HOME days of the person are not (new rule + the manual Friday): extra {sorted(set(all_dates) - set(want_all))[:4]}, missing {sorted(set(want_all) - set(all_dates))[:4]}")
            check(self.problems, sum(1 for r in rows if r["date"] == iso(thu)) == 1, "manual_home: the manual Thursday was doubled by the sync")
            ev["summary"] = {"thu": iso(thu), "fri": iso(fri), "oldStamped": len(old_stamped), "newStamped": len(stamped)}
            self.cov("manualHome/survives")
            # the calendar shows it: the HOME chip of the manual Friday on By User
            ui.goto(page, week_url(ids, "shifts", sunday_of(fri)))
            ui.reveal_row(page, f"user-{uid}")
            cc = page.evaluate(CELL_CHIPS_JS, [f"user-{uid}", iso(fri)])
            check(self.problems, cc.get("found") and cc["chips"], f"manual_home: the calendar shows no chip on the manual Friday {fri}: {cc}")
        finally:
            self.ctx.close_context(context, "manual_home")

    # ======================================================================================================================
    def s_lifecycle(self):
        ids = self.ids
        ht = self.state["ht1"]
        rule = self.state["rule1"]
        ev = self.ev.setdefault("lifecycle", {})
        p_ht, p_one = PEOPLE["ht_only"]["uid"], PEOPLE["one"]["uid"]
        context, page = self.login(ACTOR)
        try:
            # --- deactivate: the rotation's rows leave, the sub-label goes
            goto_ht(page, ids)
            with self.audited("deactivate", "HomeTypeActiveChanged", text_re=r"^Deactivated home type "):
                submit_nav(page, f'form[action*="handler=ToggleActive"] button[type=submit]')
            check(self.problems, db.scalar("SELECT IsActive FROM HomeTypes WHERE Id = ?", (ht,)) == 0, "lifecycle: the rotation is still active")
            check(self.problems, home_rows(p_ht, frm=self.today, stamped=True, ht=ht) == [], "lifecycle: an inactive rotation keeps stamped rows")
            ui.goto(page, week_url(ids, "shifts", self.week))
            ui.reveal_row(page, f"user-{p_ht}")
            got = page.evaluate(ROWS_JS, [f"user-{p_ht}", f"user-{PEOPLE['one']['uid']}"])["rows"]
            check(self.problems, not got[f"user-{p_ht}"].get("sub"), f"lifecycle: an inactive rotation still labels a person: {got[f'user-{p_ht}'].get('sub')}")
            check(self.problems, got[f"user-{PEOPLE['one']['uid']}"].get("chip") is not None, "lifecycle: the qualification chip disappeared with the rotation")
            self.cov("lifecycle/inactive-no-label")
            # --- activate: back
            goto_ht(page, ids)
            with self.audited("activate", "HomeTypeActiveChanged", text_re=r"^Activated home type "):
                submit_nav(page, f'form[action*="handler=ToggleActive"] button[type=submit]')
            self.check_generated("activate", p_ht, ht, rule)
            ui.goto(page, week_url(ids, "shifts", self.week))
            ui.reveal_row(page, f"user-{p_ht}")
            got = page.evaluate(ROWS_JS, [f"user-{p_ht}"])["rows"][f"user-{p_ht}"]
            check(self.problems, got.get("sub") and got["sub"]["text"] == self.names["ht1"], f"lifecycle: the sub-label did not come back: {got.get('sub')}")
            # --- override, through the REAL UI: open, (cancel), type dates, Save, the dates come back, the calendar shows them
            o1, o2 = self.today + datetime.timedelta(days=20), self.today + datetime.timedelta(days=27)
            goto_ht(page, ids)
            override_floor = audit_floor()
            page.click(f'[data-home-type-users="{ht}"]')
            st0 = self.open_override(page, ht, p_one, "override open")
            ev["overrideEditorOpen"] = st0
            check(self.problems, st0["value"] == "" and (st0["userName"] or "").strip() != "", f"override open: a person without an override should open an empty editor naming them: {st0['value']!r} / {st0['userName']!r}")
            self.shot(page, "override-editor-open")
            for theme in THEMES:
                goto_wait_theme(page, theme)
                self.check_texts(f"override editor {theme}", page.evaluate(TEXTS_JS, "#override-editor"), key=f"override-editor-{theme}")
                self.shot(page, f"override-editor-{theme}")
            goto_wait_theme(page, "light")
            self.close_override(page, "override cancel")
            self.cov("override/cancel")
            self.open_override(page, ht, p_one, "override reopen")
            page.fill("#override-dates", f"{iso(o1)}, {iso(o2)}")
            check(self.problems, page.input_value("#override-dates") == f"{iso(o1)}, {iso(o2)}", "override: the typed dates did not land in the textarea")
            with self.audited("override", "HomeTypeOverrideSaved", text_re=r"^Saved 2 override dates of ", subject=p_one):
                with page.expect_navigation(wait_until="domcontentloaded"):
                    self.ui_click(page, "#override-save-btn", "override save")
                page.wait_for_load_state("networkidle")
            got_dates = dates_of(home_rows(p_one, frm=self.today, stamped=True, ht=ht))
            check(self.problems, got_dates == sorted([iso(o1), iso(o2)]), f"lifecycle: after the override the person's stamped days are {got_dates}, expected {[iso(o1), iso(o2)]}")
            check(self.problems, not page.evaluate("() => document.getElementById('override-editor').classList.contains('is-open')"), "override: the editor is still open after the page reloaded")
            # the saved dates reload into the editor
            page.click(f'[data-home-type-users="{ht}"]')
            st1 = self.open_override(page, ht, p_one, "override saved")
            ev["overrideEditorSaved"] = st1
            check(self.problems, sorted(x.strip() for x in st1["value"].split(",") if x.strip()) == sorted([iso(o1), iso(o2)]), f"override: the editor shows {st1['value']!r} after saving, expected {iso(o1)}, {iso(o2)}")
            self.shot(page, "override-editor-saved")
            self.close_override(page, "override cancel 2")
            self.cov("override/saved-dates-reload")
            # Hebrew: the same editor opens and closes
            set_culture(context, "he-IL")
            goto_ht(page, ids)
            page.click(f'[data-home-type-users="{ht}"]')
            self.open_override(page, ht, p_one, "override he")
            self.shot(page, "override-editor-he")
            self.close_override(page, "override he cancel")
            set_culture(context, "en-US")
            self.cov("override/he")
            # the same editor, opened for real and closed with a real Cancel, at three viewports x two languages x two themes (the person's saved dates are in it)
            goto_ht(page, ids)
            self.override_sizes(page, context, ht, p_one)
            goto_ht(page, ids)
            saved_rows = [r for r in audit_rows_after(override_floor) if r["Action"] == "HomeTypeOverrideSaved"]
            check(self.problems, len(saved_rows) == 1, f"override: exactly ONE HomeTypeOverrideSaved row is expected for the whole override flow (the matrix only opens and cancels): {[compact(r) for r in saved_rows]}")
            ev["overrideSavedRows"] = len(saved_rows)
            # the calendar shows the override's HOME rows (and none of the rotation's other days of those weeks)
            for d in (o1, o2):
                ui.goto(page, week_url(ids, "shifts", sunday_of(d)))
                ui.reveal_row(page, f"user-{p_one}")
                cc = page.evaluate(CELL_CHIPS_JS, [f"user-{p_one}", iso(d)])
                check(self.problems, cc.get("found") and any(c["home"] == "1" for c in cc["chips"]), f"override: the calendar shows no HOME chip on the override date {d}: {cc}")
                wk = sunday_of(d)
                others = [x for x in rule_dates(rule["cycle"], rule["days"], rule["offsets"], rule["anchor"], wk, wk + datetime.timedelta(days=6)) if x not in (o1, o2)]
                for x in others:
                    c2 = page.evaluate(CELL_CHIPS_JS, [f"user-{p_one}", iso(x)])
                    check(self.problems, c2.get("found") and not any(c["home"] == "1" for c in c2["chips"]), f"override: the calendar still shows a HOME chip on {x}, a rotation day the override replaced: {c2}")
                self.shot_at(page, f"override-calendar-{iso(d)}", f"user-{p_one}")
                self.cov("override/calendar-home-chip")
            self.cov("lifecycle/override")
            # --- Advanced generate beyond the horizon (a keep-mode run that creates rows writes a row)
            far_start = add_months(self.today, 5)
            far_start = far_start + datetime.timedelta(days=(7 - far_start.weekday()) % 7)      # a Monday
            far_end = far_start + datetime.timedelta(days=13)
            goto_ht(page, ids)
            page.click("details.home-types-advanced summary")
            page.select_option("#generate-ht-id", str(ht))
            page.fill('input[name=GenerateStartDate]', iso(far_start))
            page.fill('input[name=GenerateEndDate]', iso(far_end))
            page.select_option('select[name=GenerateMode]', "keep")
            with self.audited("generate", "HomeTypeGenerated", text_re=r"^Generated \d+ HOME shifts for home type ", details="Mode=KeepManualChanges", allow_auto=()):
                confirm_nav(page, 'details.home-types-advanced form[action*="handler=Generate"] button[type=submit]')
            ev["generateAlerts"] = alert_texts(page)
            self.cov("lifecycle/advanced-generate")
            # --- banner: the product raises it only when a sync could not run; simulate that state (fixture writes, no UI path): first "never generated", then "last updated <date>"
            self.fixture("UPDATE HomeTypes SET LastGeneratedAt = NULL WHERE Id = ?", (ht,))
            goto_ht(page, ids)
            self.check_banner(page, "never", resx("HomeType_NeverGenerated"))
            self.fixture("UPDATE HomeTypes SET LastGeneratedAt = '2026-12-10 08:00:00', UpdatedAt = '2026-12-17 08:00:00' WHERE Id = ?", (ht,))
            goto_ht(page, ids)
            self.check_banner(page, "last", "2026-12-10")
            set_culture(context, "he-IL")
            goto_ht(page, ids)
            self.check_banner(page, "last-he", "2026-12-10")
            set_culture(context, "en-US")
            goto_ht(page, ids)
            btn = page.locator(".regen-banner form button")
            check(self.problems, btn.is_visible() and btn.inner_text().strip() == resx("HomeType_UpdateCalendarsNow"), f"lifecycle: banner button text {btn.inner_text().strip() if btn.count() else None!r}")
            with self.audited("resync", "HomeTypeGenerated", text_re=r"^Updated the calendars of home type .* \(HOME rows removed \d+, created \d+\)$", details="Mode=Resync", allow_auto=("Auto:AppUser:Modified",)):
                submit_nav(page, ".regen-banner form button")
            check(self.problems, page.evaluate(EDITOR_STATE_JS)["banners"] == 0, "lifecycle: the banner is still there after Resync")
            self.cov("lifecycle/banner-resync")
            # the Resync restored the override person's days (a re-sync of the rotation keeps the override)
            self.check_override_after_resync(p_one, ht, [iso(o1), iso(o2)])
        finally:
            self.ctx.close_context(context, "lifecycle")

    def check_override_after_resync(self, uid, ht, want):
        got = [d for d in dates_of(home_rows(uid, frm=self.today, stamped=True, ht=ht)) if d <= iso(add_months(self.today, 4))]
        check(self.problems, got == sorted(want), f"lifecycle: after Resync the override person's stamped days (to 4 months) are {got}, expected {sorted(want)}")

    # ======================================================================================================================
    def s_lead(self):
        ids = self.ids
        ht = self.state["ht1"]
        ev = self.ev.setdefault("lead", {})
        # --- the senior person on a second rotation, assigned through the page by the molecule admin
        context, page = self.login(ACTOR)
        try:
            lock = self.create_ht(page, "create-lock", self.names["lock"], self.names["lockhe"], 1, [0], [0], monday_of(self.today) - datetime.timedelta(days=7))
            self.state["lock"] = lock
            senior = self.uid["senior"]
            ranks = {r["Id"]: r["SortOrder"] for r in db.q("SELECT u.Id, rt.SortOrder FROM Users u JOIN RoleTemplates rt ON rt.Id = u.RoleTemplateId WHERE u.Id IN (?, ?)", (senior, self.uid["lead"]))}
            check(self.problems, ranks.get(senior, 99) < ranks.get(self.uid["lead"], 0), f"lead: the premise (the senior person outranks the Lead) is false: {ranks}")
            self.assign_via_ui(page, lock, senior, "assign-senior")
            # the molecule admin's own assign list is the positive control: it holds the senior people the Lead's must not
            goto_ht(page, ids)
            admin_opts = set(page.evaluate(DROPDOWN_JS, ht) or [])
            ev["adminOptions"] = len(admin_opts)
            ev["seniorIds"] = {"BRDirector": senior}
        finally:
            self.ctx.close_context(context, "lead-admin")
        rank_of = {r["Id"]: r["SortOrder"] for r in db.q("SELECT u.Id AS Id, rt.SortOrder AS SortOrder FROM Users u JOIN RoleTemplates rt ON rt.Id = u.RoleTemplateId WHERE u.IsActive = 1")}
        lead_rank = rank_of[self.uid["lead"]]
        seniors = sorted(uid for uid in admin_opts if rank_of.get(uid, 999) < lead_rank)
        check(self.problems, bool(seniors) and bool(admin_opts - set(seniors)), f"lead: the molecule admin's list should hold senior and junior people: {len(admin_opts)} options, {len(seniors)} senior")
        named = {"BRDirector": db.user_id("kabar.tzafona@test"), "MoleculeAdmin": db.user_id("moladmin.oren@test"), "Director": db.user_id("dir.alhut@test"), "AreaAdmin": db.user_id("areaadmin@test")}
        ev["namedSeniors"] = named
        # --- the Lead
        context, page = self.login(LEAD)
        try:
            resp = goto_ht(page, ids)
            check(self.problems, resp.status == 200 and ui.path_of(page.url) == PAGE, f"lead: the page did not open for {LEAD}")
            st = page.evaluate(EDITOR_STATE_JS)
            ev["state"] = st
            opts = set(page.evaluate(DROPDOWN_JS, ht) or [])
            ev["leadOptions"] = len(opts)
            leaked = sorted(u for u in opts if rank_of.get(u, 999) < lead_rank)
            check(self.problems, opts and not leaked, f"lead: the assign list offers people senior to the Lead: {leaked[:8]}")
            for role, uid in named.items():
                if uid is not None and uid in admin_opts:
                    check(self.problems, uid not in opts, f"lead: the assign list offers the {role} {uid}")
            check(self.problems, opts < admin_opts or opts == admin_opts - set(seniors), f"lead: the Lead's list is not exactly the admin's list minus the senior people (diff {sorted(opts ^ (admin_opts - set(seniors)))[:6]})")
            check(self.problems, LEAD_ASSIGNEE in opts, f"lead: the Lead's list lacks an ordinary person {LEAD_ASSIGNEE}")
            self.cov("lead/dropdown")
            # the locked rotation: a note, no Edit / Deactivate / Delete; the rotation of ordinary people keeps its buttons
            rows = page.evaluate("""() => Array.from(document.querySelectorAll('table.home-types-table > tbody > tr:not([hidden])')).filter(tr => tr.querySelector('td strong')).map(tr => ({
                name: tr.querySelector('td strong').textContent.trim(), locked: !!tr.querySelector('.home-types-table__locked'), lockedText: (tr.querySelector('.home-types-table__locked') || {}).textContent,
                edit: !!tr.querySelector('[data-home-type-edit]'), toggle: !!tr.querySelector('form[action*="ToggleActive"]'), del: !!tr.querySelector('form[action*="handler=Delete"]')}))""")
            ev["rows"] = rows
            lock_row = next((r for r in rows if r["name"] == self.names["lock"]), None)
            main_row = next((r for r in rows if r["name"] == self.names["ht1"]), None)
            check(self.problems, lock_row and lock_row["locked"] and not (lock_row["edit"] or lock_row["toggle"] or lock_row["del"]), f"lead: the rotation holding a senior person is not locked: {lock_row}")
            check(self.problems, lock_row and (lock_row["lockedText"] or "").strip() == resx("HomeType_LockedBySenior"), f"lead: the lock note reads {lock_row and lock_row['lockedText']!r}")
            check(self.problems, main_row and not main_row["locked"] and main_row["edit"] and main_row["toggle"] and main_row["del"], f"lead: the ordinary rotation lost its buttons: {main_row}")
            self.cov("lead/locked-ui")
            self.shot(page, "lead-page")
            # --- assign an ordinary person through the Lead's own page: HOME rows stamped, 4 months ahead
            pre = set(dates_of(db.q("SELECT substr(si.WorkDate,1,10) AS date FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE sa.UserId = ? AND substr(si.WorkDate, 1, 10) >= ?", (LEAD_ASSIGNEE, iso(self.today)))))
            with self.audited("lead-assign", "HomeTypeUsersAssigned", text_re=r"^Assigned .* to home type ", subject=LEAD_ASSIGNEE, actor="lead"):
                page.click(f'[data-home-type-users="{ht}"]')
                page.locator(f"#user-section-{ht} select[name=AssignUserIds]").select_option(str(LEAD_ASSIGNEE))
                submit_nav(page, f"#user-section-{ht} .home-types-users__add button[type=submit]")
            self.check_generated("lead-assign", LEAD_ASSIGNEE, ht, self.state["rule1"], extra_skip=pre)
            # --- a direct POST of Delete on the locked rotation, in Hebrew: refused with the Hebrew message, nothing deleted, no audit row
            set_culture(context, "he-IL")
            goto_ht(page, ids)
            floor = audit_floor()
            res = post_form(page, f"{PAGE}?handler=Delete", [("id", str(self.state["lock"]))])
            msg = error_alert_text(res["text"])
            want = resx("HomeTypes_RotationHasSeniorUsers", "he")
            ev["directDelete"] = {"status": res["status"], "message": msg}
            check(self.problems, msg is not None and msg.strip() == (want or "").strip(), f"lead: the refused Delete showed {msg!r}, expected the Hebrew {want!r}")
            check(self.problems, db.scalar("SELECT COUNT(*) FROM HomeTypes WHERE Id = ?", (self.state["lock"],)) == 1, "lead: the locked rotation was deleted by a direct POST")
            check(self.problems, not [r for r in audit_rows_after(floor) if r["Action"] == "HomeTypeDeleted"], "lead: a refused Delete wrote a HomeTypeDeleted row")
            for handler, fields in (("ToggleActive", [("id", str(self.state["lock"]))]), ):
                r2 = post_form(page, f"{PAGE}?handler={handler}", fields)
                check(self.problems, error_alert_text(r2["text"]) is not None and db.scalar("SELECT IsActive FROM HomeTypes WHERE Id = ?", (self.state["lock"],)) == 1,
                      f"lead: a direct POST {handler} on the locked rotation was not refused")
            self.cov("lead/direct-post-refused")
            self.shot(page, "lead-direct-delete-he")
            set_culture(context, "en-US")
        finally:
            self.ctx.close_context(context, "lead")

    # ======================================================================================================================
    def s_delete(self):
        ids = self.ids
        context, page = self.login(ACTOR)
        try:
            for key, step in (("lock", "delete-lock"), ("ht1", "delete-ht1")):
                ht = self.state.get(key)
                if not ht:
                    continue
                goto_ht(page, ids)
                rows = page.evaluate("""() => Array.from(document.querySelectorAll('table.home-types-table > tbody > tr:not([hidden])')).filter(tr => tr.querySelector('td strong')).map(tr => ({name: tr.querySelector('td strong').textContent.trim(), id: (tr.querySelector('form[action*="handler=Delete"] input[name=id]') || {}).value}))""")
                name = self.names[key]
                row = next((r for r in rows if r["name"] == name), None)
                check(self.problems, row and row["id"] == str(ht), f"delete {key}: the list row {row}")
                users = [r["Id"] for r in db.q("SELECT Id FROM Users WHERE HomeTypeId = ?", (ht,))]
                with self.audited(step, "HomeTypeDeleted", text_re=r"^Deleted home type ", allow_auto=("Auto:AppUser:Modified", "Auto:HomeType:Deleted", "Auto:HomeType:Modified")):
                    confirm_nav(page, f'tr:has(form[action*="handler=Delete"] input[name=id][value="{ht}"]) form[action*="handler=Delete"] button[type=submit]')
                check(self.problems, db.scalar("SELECT COUNT(*) FROM HomeTypes WHERE Id = ?", (ht,)) == 0, f"delete {key}: the rotation is still stored")
                check(self.problems, db.scalar("SELECT COUNT(*) FROM Users WHERE HomeTypeId = ?", (ht,)) == 0, f"delete {key}: people still point at the deleted rotation")
                left = db.scalar("SELECT COUNT(*) FROM ShiftAssignments WHERE GeneratedByHomeTypeId = ? AND ShiftInstanceId IN (SELECT si.Id FROM ShiftInstances si WHERE substr(si.WorkDate,1,10) >= ?)", (ht, iso(self.today)))
                check(self.problems, left == 0, f"delete {key}: {left} stamped HOME rows of the deleted rotation are left from today on")
                self.cov("delete/removes-rows")
            # nobody on any rotation: the sub-label is gone everywhere
            ui.goto(page, week_url(ids, "shifts", self.week))
            n = page.evaluate("() => document.querySelectorAll('.excel-calendar__row-sublabel--hometype').length")
            check(self.problems, n == 0, f"delete: {n} hometype sub-labels remain on the calendar after both rotations are gone")
            chips = page.evaluate("() => document.querySelectorAll('.user-chip--qual').length")
            check(self.problems, chips > 0, "delete: the qualification chips vanished with the rotations (they are independent of them)")
        finally:
            self.ctx.close_context(context, "delete")

    # ======================================================================================================================
    def s_audit_pages(self):
        ev = self.ev.setdefault("auditPages", {})
        want_actions = ["HomeTypeCreated", "HomeTypeUpdated", "HomeTypeActiveChanged", "HomeTypeUsersAssigned", "HomeTypeUserUnassigned", "HomeTypeGenerated", "HomeTypeOverrideSaved", "HomeTypeDeleted"]
        stored = {a: db.scalar("SELECT COUNT(*) FROM AuditLogs WHERE Action = ? AND Description LIKE ?", (a, f"%{self.label}%")) for a in want_actions}
        ev["stored"] = stored
        for a in want_actions:
            check(self.problems, stored[a] >= 1, f"audit_pages: no {a} row in the database for this run")
        prefs = {OWNER: self.pref_before["owner"]}
        for kind, persona, path in (("admin", ACTOR, "/Admin/AuditLog"), ("owner", OWNER, "/Owner/Hub/AuditSearch")):
            for mode, culture, theme in (("light", "en-US", "light"), ("dark", "en-US", "dark"), ("he", "he-IL", "light")):
                context, page = self.login(persona, culture)
                try:
                    resp = ui.goto(page, f"{path}?SearchTerm={self.label}", expect_ok=False)
                    if resp is None or resp.status != 200 or ui.path_of(page.url) != path:
                        self.problems.append(f"audit_pages {kind} {mode}: {path} did not open for {persona} (HTTP {resp.status if resp else None}, {ui.path_of(page.url)})")
                        continue
                    goto_wait_theme(page, theme)
                    # every page of the result: read the Action column of each row
                    seen, labels_missing = {}, []
                    lang = "he" if culture.startswith("he") else "en"
                    for pageno in range(1, 6):
                        if pageno > 1:
                            ui.goto(page, f"{path}?SearchTerm={self.label}&PageNumber={pageno}", expect_ok=False)
                            goto_wait_theme(page, theme)
                        txt = page.evaluate("() => Array.from(document.querySelectorAll('table tbody tr')).map(tr => tr.innerText.replace(/\\s+/g, ' ').trim())")
                        if not txt:
                            break
                        for a in want_actions:
                            label = resx("AuditAction_" + a, lang)
                            if not label:
                                labels_missing.append(a)
                                continue
                            seen[a] = seen.get(a, 0) + sum(1 for t in txt if label in t and self.label in t)
                        if not page.locator(f'.pagination-buttons a[href*="PageNumber={pageno + 1}"]').count():
                            break
                    ev[f"{kind}-{mode}"] = {"seenByLabel": seen, "labelsMissingInResx": labels_missing, "rawActionLeaked": page.evaluate("(names) => names.filter((n) => (document.querySelector('table tbody') || document.body).innerText.includes(n))", want_actions)}
                    check(self.problems, not labels_missing, f"audit_pages {kind} {mode}: no AuditAction_* label in the {lang} resx for {labels_missing}")
                    missing = [a for a in want_actions if not seen.get(a)]
                    check(self.problems, not missing, f"audit_pages {kind} {mode}: the viewer does not list {missing} (by their {lang} label) for the run's rows")
                    check(self.problems, not ev[f"{kind}-{mode}"]["rawActionLeaked"], f"audit_pages {kind} {mode}: a raw action key shows instead of its label: {ev[f'{kind}-{mode}']['rawActionLeaked']}")
                    # contrast: the text of the cells, and every action badge against its own opaque background; the badge keeps a border so it stands out
                    contrast = page.evaluate(TEXTS_JS, "table tbody td")
                    plain = [g for g in contrast if g["cls"] != "action-badge"]
                    low = [g for g in plain if g["ratio"] < MIN_CONTRAST]
                    check(self.problems, bool(plain) and not low, f"audit_pages {kind} {mode}: {len(low)} text(s) below {MIN_CONTRAST}:1: {low[:3]}")
                    badges = page.evaluate(BADGES_JS, ".action-badge")
                    check(self.problems, len(badges) >= 10, f"audit_pages {kind} {mode}: only {len(badges)} action badges measured")
                    lowb = [b for b in badges if b["ratio"] is None or b["ratio"] < MIN_CONTRAST]
                    check(self.problems, not lowb, f"audit_pages {kind} {mode}: {len(lowb)} action badge(s) below {MIN_CONTRAST}:1: {lowb[:3]}")
                    grad = [b for b in badges if b["gradientBg"]]
                    check(self.problems, not grad, f"audit_pages {kind} {mode}: {len(grad)} action badge(s) still sit on a gradient: {grad[:2]}")
                    noborder = [b for b in badges if not (b["borderW"] >= 1 and b["borderStyle"] == "solid" and (b["borderAlpha"] or 0) > 0 and (b["borderVsCell"] or 1) > 1.0)]
                    check(self.problems, not noborder, f"audit_pages {kind} {mode}: {len(noborder)} action badge(s) have no visible border: {noborder[:2]}")
                    ev.setdefault("contrast", {})[f"{kind}-{mode}"] = {"cells": len(plain), "minCells": min([g["ratio"] for g in plain] or [0]), "badges": len(badges), "minBadge": min([b["ratio"] or 0 for b in badges] or [0]),
                                                                       "minBorderVsCell": min([b["borderVsCell"] or 0 for b in badges] or [0]), "minBgVsCell": min([b["bgVsCell"] for b in badges] or [0]), "borderW": sorted({b["borderW"] for b in badges}),
                                                                       "bgs": sorted({b["bg"] for b in badges})[:3]}
                    self.cov("auditPages/badges", len(badges))
                    self.shot(page, f"audit-{kind}-{mode}")
                    self.cov("auditPages/viewer")
                finally:
                    self.ctx.close_context(context, "audit_pages")

    # ======================================================================================================================
    # clean-up: runs in a finally, every step recorded
    def undo_home_types(self):
        ids_ = [r["Id"] for r in db.q("SELECT Id FROM HomeTypes WHERE Name LIKE ?", (f"{self.label}-%",))]
        for ht in ids_:
            self.fixture("UPDATE Users SET HomeTypeId = NULL, HomeGeneratedThrough = NULL WHERE HomeTypeId = ?", (ht,))
            self.fixture("DELETE FROM ShiftAssignments WHERE GeneratedByHomeTypeId = ?", (ht,))
            self.fixture("DELETE FROM HomeTypeOverrides WHERE HomeTypeId = ?", (ht,))
            self.fixture("DELETE FROM HomeTypes WHERE Id = ?", (ht,))

    def cleanup(self):
        done = {}
        for name, fn in reversed(self.cleanups):
            try:
                fn()
                done[name] = "ok"
            except Exception as ex:  # noqa: BLE001 - a clean-up failure is a finding, recorded below
                done[name] = f"FAILED: {type(ex).__name__}: {str(ex)[:160]}"
                self.problems.append(f"cleanup {name} failed: {type(ex).__name__}: {str(ex)[:200]}")
        # every row this run made: the manual / created assignments and the instances above the start floors, then the person columns
        floors = getattr(self, "floors", None)
        if floors:
            try:
                n_sa = db.scalar("SELECT COUNT(*) FROM ShiftAssignments WHERE Id > ?", (floors["ShiftAssignments"],))
                if n_sa:
                    self.fixture("DELETE FROM ShiftAssignments WHERE Id > ?", (floors["ShiftAssignments"],))
                n_si = db.scalar("SELECT COUNT(*) FROM ShiftInstances WHERE Id > ?", (floors["ShiftInstances"],))
                if n_si:
                    self.fixture("DELETE FROM ShiftInstances WHERE Id > ?", (floors["ShiftInstances"],))
                made = [dict(r) for r in db.q("SELECT Id, Key FROM ShiftTypes WHERE Id > ?", (floors["ShiftTypes"],))]
                if made:
                    # the sync creates the missing HOME-family shift types of the molecule (HOME_PM) on first use: a product side effect, not a fixture
                    self.notes.append(f"the rotation sync created shift types {[m['Key'] for m in made]} in the molecule (product side effect, removed again)")
                    self.fixture("DELETE FROM ShiftTypes WHERE Id > ?", (floors["ShiftTypes"],))
                done["floors"] = f"removed {n_sa} assignments, {n_si} instances, {len(made)} shift types above the start ids"
            except Exception as ex:  # noqa: BLE001
                done["floors"] = f"FAILED: {type(ex).__name__}: {str(ex)[:160]}"
                self.problems.append(f"cleanup floors failed: {type(ex).__name__}: {str(ex)[:200]}")
            try:
                for uid, (hid, cert, through) in self.users_before.items():
                    now = db.q("SELECT HomeTypeId, Certifications, HomeGeneratedThrough FROM Users WHERE Id = ?", (uid,))
                    if now and (now[0]["HomeTypeId"], now[0]["Certifications"], now[0]["HomeGeneratedThrough"]) != (hid, cert, through):
                        self.fixture("UPDATE Users SET HomeTypeId = ?, Certifications = ?, HomeGeneratedThrough = ? WHERE Id = ?", (hid, cert, through, uid))
                after = db.table_digests(["HomeTypes", "HomeTypeOverrides", "ShiftAssignments", "ShiftInstances", "ShiftTypes"])
                diff = db.diff_digests(self.digest_before, after)
                done["digestDiff"] = diff
                if diff:
                    self.problems.append(f"cleanup: the touched tables differ from their start state: { {t: {k: len(v) for k, v in d.items()} for t, d in diff.items()} }")
                left = db.q("SELECT COUNT(*) n FROM Users WHERE HomeTypeId IS NOT NULL OR HomeGeneratedThrough IS NOT NULL OR Certifications IS NOT NULL")[0]["n"]
                start_left = sum(1 for v in self.users_before.values() if v[0] is not None or v[1] is not None or v[2] is not None)
                done["usersWithRotationOrQualification"] = {"start": start_left, "end": left}
                if left != start_left:
                    self.problems.append(f"cleanup: {left} users carry a rotation / qualification, {start_left} did at the start")
            except Exception as ex:  # noqa: BLE001
                done["verify"] = f"FAILED: {type(ex).__name__}: {str(ex)[:160]}"
                self.problems.append(f"cleanup verification failed: {type(ex).__name__}: {str(ex)[:200]}")
        self.ev["cleanup"] = done
        # the stored language of each persona goes back (one request in that culture; every page of the user is closed first)
        for key, persona in (("actor", ACTOR), ("lead", LEAD), ("owner", OWNER)):
            try:
                target = self.pref_before.get(key) or "en-US"
                context, page = self.ctx.login(persona)
                try:
                    set_culture(context, target)
                    ui.goto(page, "/My")
                    got = preferred_language(self.uid[key])
                    self.ev.setdefault("prefAfter", {})[key] = got
                    if self.pref_before.get(key) and got != self.pref_before[key]:
                        self.problems.append(f"cleanup: {persona}'s stored language is {got!r}, was {self.pref_before[key]!r}")
                    elif not self.pref_before.get(key):
                        self.notes.append(f"{persona}: PreferredLanguage was NULL at the start (never learned); it is {got!r} now (the app cannot store NULL)")
                finally:
                    self.ctx.close_context(context, "cleanup-lang")
            except Exception as ex:  # noqa: BLE001
                self.problems.append(f"cleanup language of {persona} failed: {type(ex).__name__}: {str(ex)[:160]}")

    def finish(self):
        seen, uniq = {}, []
        for pr in self.problems:
            if pr in seen:
                seen[pr] += 1
            else:
                seen[pr] = 1
                uniq.append(pr)
        self.problems[:] = [pr + (f"  [x{seen[pr]}]" if seen[pr] > 1 else "") for pr in uniq]
        self.ev["notes"] = list(dict.fromkeys(self.notes))
        self.ev["feedbackModals"] = list(FEEDBACK_SEEN)
        self.ev["pageErrors"] = self.page_errors
        self.ev["dialogs"] = self.dialogs
        self.ev["problems"] = self.problems
        if self.page_errors:
            self.problems.append(f"{len(self.page_errors)} uncaught page error(s): {self.page_errors[:3]}")
        if self.only:
            self.problems.append(f"PARTIAL RUN: only {sorted(self.only)} ran; this is a development run, not a verdict")
        self.ctx.save("evidence", self.ev)
        for n in self.notes:
            print("NOTE:", n)
        if self.problems:
            raise AssertionError(f"{len(self.problems)} problem(s):\n" + "\n".join(f"  - {p}" for p in self.problems[:60]))
        return {"coverage": self.cover, "minContrast": self.ev["matrix"].get("minContrast"), "notes": self.notes}


def run(ctx):
    r = Run(ctx)
    try:
        r.go()
    finally:
        r.cleanup()
    return r.finish()
