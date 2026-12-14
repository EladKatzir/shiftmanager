"""UI-02 phase B kit (NOT a test: no ``run(ctx)``): the fixtures, the DOM probes and the switch helpers that ``test_ui02_rendering.py`` and
``test_ui02_interaction.py`` share.

Fixtures are annotations written through the app's OWN endpoints (``POST /Api/Calendar/Annotations/FreeText`` and ``/Note`` as a writer, a
reader's note as the reader) while ``FF_CALENDAR_ANNOTATIONS`` is on, plus a few ``QA-ui02-`` tabs and the shift assignments / one chore the
chip-indicator cases need (the app's own endpoints again).  Everything a run writes is removed again: the annotation rows by the ids that appeared
after the run started (children first), the QA tabs and the instances by label / id, the assignments and the chore through the app and then
``db.fixture_write``.  ``Fixtures.cleanup`` returns the leftovers (every count must be 0) and ``digest`` / ``diff`` give the before / after
comparison of the domain tables the run can touch.

Nothing here prints a password or a token; the login password comes from ``SM_TEST_PWD`` inside ``ui.login``.
"""
import datetime
import hashlib
import os
import re
import subprocess

import common
import db
import scn
import set_switch
import ui
from probe_kit import Section, check

FLAG = "FF_CALENDAR_ANNOTATIONS"
WRITER = "moladmin_oren"            # MoleculeAdmin: writes header / slot / person-day on Shifts, may assign
READER = "emp_tz_alhut"             # Employee: reads; writes only the own day
OTHER_MOLECULE = "moladmin_ella"    # molecule 2: every annotation endpoint answers 404 for molecule 1's calendars

# the tables a run can write to (the digest compares them before / after the whole run)
TABLES = ("CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions", "ShiftTabs", "ShiftInstances",
          "ShiftAssignments", "Chores", "CalendarDayNotes", "CalendarTextEntries", "OnDuties", "DraftSessions", "DraftAnnotationChanges")
ANNOTATION_TABLES = ("CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions")

# ------------------------------------------------------------------------------------------------------------------ texts
# BMP only and free of HTML-special characters unless the case is about them (the preview is the first 200 characters, normalised).
LONG_TEXT = " ".join(f"alpha{i:03d}" for i in range(1, 200))[:1000]                     # 1000 characters, HasMore, many wrap points
MID_TEXT = "Cover the north gate until the relief arrives at noon, then hand over the keys."   # ~80 chars: overflows two lines of a 100 px column
SHORT_TEXT = "Short"
HTML_TEXT = '<b>bold</b> <img src=x onerror="window.__ui02xss=1"> & "quoted" \'single\''
LINES_TEXT = "\n".join(f"line {i} \U0001F600" for i in range(1, 31))                  # 30 lines with an emoji
MIXED_TEXT = "משמרת לילה with a long token " + "x" * 70 + " ויש עוד טקסט בעברית"      # Hebrew + English + one 70-character token
HE_FIRST = "הערה בעברית עם english words"
NOTE_BIG = ("n" + "ote " * 600)[:2000]                                                 # 2000 characters: the popover must scroll
HEADER_TEXT = "Header text for the whole day"


def day_str(d):
    return d.isoformat()


def week_start(d):
    return common.week_start(d)


# ------------------------------------------------------------------------------------------------------------------ DOM probes
GRID_JS = r"""() => {
  const g = document.querySelector('.excel-calendar');
  if (!g) return null;
  const table = g.querySelector('table.excel-calendar__table');
  const root = {};
  for (const a of g.getAttributeNames()) if (a.startsWith('data-annotation')) root[a] = g.getAttribute(a);
  const floating = Array.from(document.querySelectorAll('.cal-annot__edit--floating'));
  const rows = Array.from(g.querySelectorAll('tbody tr[data-row-id]')).map(tr => ({
    id: tr.getAttribute('data-row-id'), kind: tr.getAttribute('data-anchor-kind'), target: tr.getAttribute('data-anchor-target'),
    writable: tr.getAttribute('data-anchor-writable'), shown: getComputedStyle(tr).display !== 'none' }));
  const hrefs = Array.from(document.querySelectorAll('link[rel=stylesheet]')).map(l => l.getAttribute('href') || '');
  const srcs = Array.from(document.scripts).map(s => s.getAttribute('src') || '');
  return {
    lang: document.documentElement.lang, dir: document.documentElement.dir, theme: document.documentElement.getAttribute('data-theme'),
    path: location.pathname, root: root, hasRootAttr: g.hasAttribute('data-annotations-enabled'),
    calAnnot: document.querySelectorAll('.cal-annot').length, markers: document.querySelectorAll('.cal-notes-marker').length,
    pencils: document.querySelectorAll('.cal-annot__edit').length, ctx: document.querySelectorAll('.cal-ctx-ind').length,
    ctxShown: Array.from(document.querySelectorAll('.cal-ctx-ind')).filter(e => !e.hidden).length,
    ctxTotal: document.querySelectorAll('.cal-ctx-ind').length, assignmentChips: document.querySelectorAll('.excel-calendar__assignment').length,
    expands: document.querySelectorAll('.cal-annot__expand').length, inherited: document.querySelectorAll('.cal-annot--inherited').length,
    floating: floating.map(f => ({ hidden: f.hidden, parentIsRoot: f.parentElement === g, afterTable: !!table && table.nextElementSibling === f,
      label: f.getAttribute('aria-label'), text: f.textContent, type: f.getAttribute('type'), attrs: f.getAttributeNames().filter(n => n.startsWith('data-')) })),
    rows: rows, cells: g.querySelectorAll('.excel-calendar__cell').length,
    cssLinks: hrefs.filter(h => /calendar-annotations\.css/.test(h)), jsSrcs: srcs.filter(s => /calendar-annotation-expand\.js/.test(s)),
    popover: !!document.querySelector('.cal-annot-popover'), addBtns: g.querySelectorAll('.excel-calendar__add-btn').length,
    qeToggle: !!document.getElementById('quickEntryToggle'), htmlModes: document.documentElement.getAttribute('data-calendar-modes'),
    gridHtmlLength: g.outerHTML.length };
}"""

# One cell (td) or date header (th) of the grid: every annotation fact the cases read, plus the geometry the overlap probe needs.
CELL_JS = r"""([rowId, date, header]) => {
  const td = header ? document.querySelector('th.excel-calendar__header-day[data-date="' + date + '"]')
                    : document.querySelector('.excel-calendar__cell[data-row-id="' + rowId + '"][data-date="' + date + '"]');
  if (!td) return { exists: false };
  const R = e => { if (!e) return null; const r = e.getBoundingClientRect(); return { l: r.left, t: r.top, r: r.right, b: r.bottom, w: r.width, h: r.height }; };
  const eff = e => { let o = 1; for (let n = e; n && n.nodeType === 1; n = n.parentElement) { const cs = getComputedStyle(n); o *= parseFloat(cs.opacity);
      const m = /opacity\(([\d.]+)(%?)\)/.exec(cs.filter || ''); if (m) o *= (m[2] === '%' ? parseFloat(m[1]) / 100 : parseFloat(m[1])); } return o; };
  const vis = e => !!e && getComputedStyle(e).display !== 'none' && !e.hidden && e.getBoundingClientRect().width > 0;
  const topAt = e => { if (!e) return null; const r = e.getBoundingClientRect(); const t = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    return t === e || (t && e.contains(t)) ? 'self' : (t ? (t.className || t.tagName) + '' : null); };
  const band = td.querySelector(':scope > .cal-annot, :scope > .cal-annot--header, .cal-annot');
  const text = band ? band.querySelector('.cal-annot__text') : null;
  const expand = band ? band.querySelector('.cal-annot__expand') : null;
  const marker = band ? band.querySelector('.cal-notes-marker') : null;
  const pencil = band ? band.querySelector('.cal-annot__edit') : null;
  const inh = band ? band.querySelector('.cal-annot--inherited') : null;
  const plus = td.querySelector('.excel-calendar__add-btn');
  const badge = td.querySelector('.excel-calendar__capacity-badge');
  const content = td.querySelector('.excel-calendar__cell-content');
  const tcs = text ? getComputedStyle(text) : null;
  const lh = tcs ? (parseFloat(tcs.lineHeight) || parseFloat(tcs.fontSize) * 1.25) : 0;
  const attr = (e, n) => (e ? e.getAttribute(n) : null);
  return {
    exists: true, tag: td.tagName, cls: td.className, rect: R(td), past: /--past/.test(td.className), today: /--today/.test(td.className),
    readonly: /--readonly/.test(td.className), opacity: eff(td), cellOpacityOwn: parseFloat(getComputedStyle(td).opacity),
    band: band ? { cls: band.className, kind: attr(band, 'data-anchor-kind'), target: attr(band, 'data-anchor-target'), writable: attr(band, 'data-anchor-writable'),
                   version: attr(band, 'data-annot-v'), html: band.outerHTML, rect: R(band), effOpacity: eff(band), color: getComputedStyle(band).color } : null,
    text: text ? { text: text.textContent, tag: text.tagName, ariaHidden: text.getAttribute('aria-hidden'), clamp: tcs.webkitLineClamp, display: tcs.display,
                   overflow: tcs.overflow, lineHeight: lh, h: text.getBoundingClientRect().height, scrollH: text.scrollHeight, clientH: text.clientHeight,
                   lineBreaks: (text.textContent.match(/\n/g) || []).length, childElements: text.children.length, rect: R(text) } : null,
    expand: expand ? { hidden: expand.hidden, shown: vis(expand), label: expand.getAttribute('aria-label'), haspopup: expand.getAttribute('aria-haspopup'),
                       tag: expand.tagName, type: expand.getAttribute('type'), rect: R(expand), top: topAt(expand), content: getComputedStyle(expand, '::before').content } : null,
    marker: marker ? { text: marker.textContent.trim(), label: marker.getAttribute('aria-label'), tag: marker.tagName, haspopup: marker.getAttribute('aria-haspopup'),
                       rect: R(marker), top: topAt(marker), color: getComputedStyle(marker).color, bg: getComputedStyle(marker).backgroundColor } : null,
    pencil: pencil ? { label: pencil.getAttribute('aria-label'), tag: pencil.tagName, opacity: parseFloat(getComputedStyle(pencil).opacity), rect: R(pencil), top: topAt(pencil),
                       glyph: getComputedStyle(pencil, '::before').content, shown: vis(pencil) } : null,
    inherited: inh ? { text: inh.textContent.replace(/\s+/g, ' ').trim(), ariaHidden: inh.getAttribute('aria-hidden'), role: inh.getAttribute('role'),
                       label: inh.getAttribute('aria-label'), html: inh.outerHTML, rect: R(inh),
                       dots: Array.from(inh.querySelectorAll('.cal-annot__dot')).map(d => ({ style: d.getAttribute('style'), bg: getComputedStyle(d).backgroundColor })),
                       notesLabel: (inh.querySelector('.cal-annot__inh-notes') || {}).textContent || null,
                       overflowHidden: getComputedStyle(inh).overflow === 'hidden', nowrap: getComputedStyle(inh).whiteSpace === 'nowrap', h: inh.getBoundingClientRect().height } : null,
    draft: !!(band && band.querySelector('.cal-annot__draft')),
    plus: plus ? { rect: R(plus), opacity: parseFloat(getComputedStyle(plus).opacity), eff: eff(plus), filter: getComputedStyle(plus).filter, top: topAt(plus) } : null,
    badge: badge ? { rect: R(badge), text: badge.textContent.trim() } : null,
    content: content ? { rect: R(content), chips: content.querySelectorAll('.excel-calendar__assignment').length, mt: getComputedStyle(content).marginBlockStart } : null,
    ctx: Array.from(td.querySelectorAll('.cal-ctx-ind')).map(b => ({ hidden: b.hidden, shown: vis(b), label: b.getAttribute('aria-label'), rect: R(b),
        chipIsShift: !!b.closest('.excel-calendar__assignment') })),
    chipCount: td.querySelectorAll('.excel-calendar__assignment').length,
    xss: window.__ui02xss === 1, bTags: td.querySelectorAll('b, img[src="x"], script').length,
    headerBand: header ? { h: td.getBoundingClientRect().height, color: getComputedStyle(td).color, bg: getComputedStyle(td).backgroundColor } : null };
}"""

FETCH_JS = r"""async ([url]) => {
  const r = await fetch(url, { credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' }, cache: 'no-store' });
  return { status: r.status, ctype: r.headers.get('content-type') || '', retryAfter: r.headers.get('retry-after'), text: await r.text() };
}"""

POPOVER_JS = r"""() => {
  const p = document.querySelector('.cal-annot-popover');
  if (!p) return null;
  const r = p.getBoundingClientRect();
  const cs = getComputedStyle(p);
  const body = p.querySelector('.cal-annot-popover__body');
  const mid = document.elementFromPoint(r.left + r.width / 2, r.top + Math.min(r.height / 2, 40));
  return { parent: p.parentElement && p.parentElement.tagName, role: p.getAttribute('role'), label: p.getAttribute('aria-label'),
    rect: { l: r.left, t: r.top, r: r.right, b: r.bottom, w: r.width, h: r.height }, position: cs.position, z: cs.zIndex, overscroll: cs.overscrollBehaviorY,
    focused: document.activeElement === p, scrollTop: p.scrollTop, scrollH: p.scrollHeight, clientH: p.clientHeight, overflowY: cs.overflowY,
    texts: Array.from(p.querySelectorAll('.cal-annot-popover__text')).map(t => ({ text: t.textContent, dir: t.getAttribute('dir'), direction: getComputedStyle(t).direction })),
    metas: Array.from(p.querySelectorAll('.cal-annot-popover__meta')).map(t => t.textContent),
    bodyText: body ? body.textContent.trim().slice(0, 120) : null, closeLabel: (p.querySelector('.cal-annot-popover__close') || {}).ariaLabel || null,
    onTop: !!mid && p.contains(mid), color: cs.color, bg: cs.backgroundColor,
    vw: window.innerWidth, vh: window.innerHeight, scrollY: window.scrollY,
    gridScroll: (document.querySelector('.excel-calendar') || {}).scrollTop || 0 };
}"""

# The background a text is really drawn on: an element's own ``background-color`` is ``rgba(0, 0, 0, 0)`` whenever it paints none, and the colour seen
# is an ancestor's.  ``effBg`` composites the ancestors' background colours from the element outwards until the stack is opaque (the canvas is white)
# and returns an opaque ``rgb(...)``; a colour it cannot read (``color(srgb ...)``, a gradient is not looked at) gives ``'unparsed:...'``, which
# ``contrast`` answers with None.  Opacity and background images of the ancestors are not modelled (none on the carriers measured here).
EFF_BG_JS = r"""const parseRgb = c => { const m = /^rgba?\(([^)]+)\)$/.exec((c || '').trim()); if (!m) return null; const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(parseFloat);
    return p.length >= 3 && p.every(isFinite) ? [p[0], p[1], p[2], p.length > 3 ? p[3] : 1] : null; };
  const effBg = e => { let acc = [0, 0, 0, 0];
    for (let n = e; n && n.nodeType === 1; n = n.parentElement) { const raw = getComputedStyle(n).backgroundColor; const c = parseRgb(raw); if (!c) return 'unparsed:' + raw;
      const k = (1 - acc[3]) * c[3]; acc = [acc[0] + c[0] * k, acc[1] + c[1] * k, acc[2] + c[2] * k, acc[3] + k]; if (acc[3] >= 0.999) break; }
    const k = 1 - acc[3]; return 'rgb(' + [0, 1, 2].map(i => Math.round(acc[i] + 255 * k)).join(', ') + ')'; };"""

# One date header (th) of the grid with everything the F7 / N1 / names cases measure: boxes, the band's computed layout, the pencil, the day-note
# chip row, the resizer, the thead height and the published ``--excel-calendar-header-height``.  ``Range`` rects are the TEXT's own extent.
HEAD_JS = r"""([date]) => {
  const th = document.querySelector('th.excel-calendar__header-day[data-date="' + date + '"]');
  if (!th) return { exists: false };
  const R = e => { if (!e) return null; const r = e.getBoundingClientRect(); return { l: r.left, t: r.top, r: r.right, b: r.bottom, w: r.width, h: r.height }; };
  const RR = e => { if (!e) return null; const g = document.createRange(); g.selectNodeContents(e); const r = g.getBoundingClientRect(); return { l: r.left, t: r.top, r: r.right, b: r.bottom, w: r.width, h: r.height }; };
  const grid = th.closest('.excel-calendar'), thead = th.closest('thead');
  const band = th.querySelector(':scope > .cal-annot');
  const q = s => band ? band.querySelector(s) : null;
  const pencil = q('.cal-annot__edit'), marker = q('.cal-notes-marker'), expand = q('.cal-annot__expand'), inh = q('.cal-annot--inherited'), draft = q('.cal-annot__draft');
  const name = th.querySelector('.excel-calendar__day-name'), dd = th.querySelector('.excel-calendar__day-date');
  const bcs = band ? getComputedStyle(band) : null, tcs = getComputedStyle(th), pcs = pencil ? getComputedStyle(pencil) : null;
  const chips = Array.from(th.querySelectorAll('.excel-calendar__day-note')).map(R);
  const trigger = th.querySelector('.excel-calendar__day-notes-trigger');
  const px = v => parseFloat(v) || 0;
  """ + EFF_BG_JS + r"""
  const pair = e => ({ color: getComputedStyle(e).color, bg: effBg(e), bgOwn: getComputedStyle(e).backgroundColor,
                       shown: !e.hidden && getComputedStyle(e).display !== 'none' && e.getBoundingClientRect().width > 0 });
  const topAt = e => { if (!e) return null; const r = e.getBoundingClientRect(); const t = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    return t === e || (t && e.contains(t)) ? 'self' : (t ? (t.className || t.tagName) + '' : null); };
  const clipChain = e => { const out = []; for (let n = e && e.parentElement; n && n !== document.documentElement; n = n.parentElement) { const cs = getComputedStyle(n);
      if (cs.overflowX !== 'visible' || cs.overflowY !== 'visible') out.push({ tag: n.tagName, cls: (n.className + '').slice(0, 40), ox: cs.overflowX, oy: cs.overflowY, rect: R(n),
        padding: { l: n.getBoundingClientRect().left + n.clientLeft, t: n.getBoundingClientRect().top + n.clientTop, r: n.getBoundingClientRect().left + n.clientLeft + n.clientWidth, b: n.getBoundingClientRect().top + n.clientTop + n.clientHeight } }); }
    return out; };
  return {
    exists: true, cls: th.className, dir: getComputedStyle(grid).direction, compact: grid.classList.contains('excel-calendar--compact'),
    th: R(th), thBorderStart: tcs.borderInlineStartWidth, thBorderLeft: tcs.borderLeftWidth, thBorderRight: tcs.borderRightWidth, thPaddingTop: tcs.paddingTop, thPaddingBottom: tcs.paddingBottom,
    theadH: thead.getBoundingClientRect().height, theadOffsetH: thead.offsetHeight, varH: grid.style.getPropertyValue('--excel-calendar-header-height') || null,
    varComputed: getComputedStyle(grid).getPropertyValue('--excel-calendar-header-height').trim() || null,
    dayName: R(name), dayDate: R(dd), dayDateText: RR(dd), dayNameText: RR(name),
    nameText: name ? name.textContent.trim() : null, dateText: dd ? dd.textContent.trim() : null,
    band: band ? { cls: band.className, position: bcs.position, overflow: bcs.overflow, overflowX: bcs.overflowX, marginBlockStart: bcs.marginBlockStart, insetInlineEnd: bcs.insetInlineEnd,
                   insetBlockStart: bcs.insetBlockStart, rect: R(band), empty: !band.querySelector(':scope > .cal-notes-marker, :scope > .cal-annot__expand, :scope > .cal-annot--inherited, :scope > .cal-annot__draft') } : null,
    pencil: pencil ? { rect: R(pencil), opacity: parseFloat(pcs.opacity), tag: pencil.tagName, hiddenAttr: pencil.hidden, tabIndex: pencil.tabIndex, display: pcs.display, visibility: pcs.visibility,
                       label: pencil.getAttribute('aria-label'), borderTop: pcs.borderTopWidth, bg: pcs.backgroundColor, bgClip: pcs.backgroundClip, top: topAt(pencil), clip: clipChain(pencil),
                       outline: pcs.outlineStyle + ' ' + pcs.outlineWidth + ' ' + pcs.outlineOffset + ' ' + pcs.outlineColor, focused: document.activeElement === pencil,
                       focusVisible: pencil.matches(':focus-visible') } : null,
    marker: marker ? { rect: R(marker), text: marker.textContent.trim(), label: marker.getAttribute('aria-label'), tag: marker.tagName } : null,
    expand: expand ? Object.assign({ rect: R(expand), label: expand.getAttribute('aria-label'), tag: expand.tagName }, pair(expand)) : null,
    inherited: inh ? Object.assign({ rect: R(inh), text: inh.textContent.replace(/\s+/g, ' ').trim() }, pair(inh)) : null,
    draft: draft ? pair(draft) : null, dayNamePair: name ? pair(name) : null, text: q('.cal-annot__text') ? pair(q('.cal-annot__text')) : null,
    chips: chips, trigger: R(trigger), resizer: R(th.querySelector('.excel-calendar__col-resizer')),
    todayEdge: th.classList.contains('excel-calendar__header-day--today'),
    ctrlTags: band ? Array.from(band.querySelectorAll('button')).map(b => b.tagName + '.' + b.className) : [] };
}"""

# One cell (td) of the grid with every control's box and the preview's last visible line (``Range`` rects of the text node's lines), for the
# pairwise-intersection / reserve cases (F2, R128, R131, C29, F5).
CTRL_JS = r"""([rowId, date]) => {
  const td = document.querySelector('.excel-calendar__cell[data-row-id="' + rowId + '"][data-date="' + date + '"]');
  if (!td) return { exists: false };
  const R = e => { if (!e) return null; const r = e.getBoundingClientRect(); return { l: r.left, t: r.top, r: r.right, b: r.bottom, w: r.width, h: r.height }; };
  const grid = td.closest('.excel-calendar'), band = td.querySelector(':scope > .cal-annot');
  const q = s => band ? band.querySelector(s) : null;
  const shown = e => !!e && !e.hidden && getComputedStyle(e).display !== 'none' && e.getBoundingClientRect().width > 0;
  const text = q('.cal-annot__text'), expand = q('.cal-annot__expand'), marker = q('.cal-notes-marker'), pencil = q('.cal-annot__edit'), inh = q('.cal-annot--inherited');
  const plus = td.querySelector(':scope > .excel-calendar__add-btn'), badge = td.querySelector(':scope > .excel-calendar__capacity-badge');
  const lines = el => { if (!el) return null; const box = el.getBoundingClientRect(); const g = document.createRange(); g.selectNodeContents(el);
    const rs = Array.from(g.getClientRects()).filter(r => r.width > 0 && r.height > 0 && r.top < box.bottom - 1 && r.bottom > box.top + 1);
    if (!rs.length) return null; const tops = Array.from(new Set(rs.map(r => Math.round(r.top)))).sort((a, b) => a - b); const last = rs.filter(r => Math.round(r.top) === tops[tops.length - 1]);
    return { n: tops.length, last: { l: Math.min(...last.map(r => r.left)), r: Math.max(...last.map(r => r.right)), t: Math.min(...last.map(r => r.top)), b: Math.max(...last.map(r => r.bottom)) } }; };
  const cs = e => e ? getComputedStyle(e) : null;
  const tcs = cs(text), mcs = cs(marker), pcs = cs(pencil), icsx = cs(inh), tdcs = cs(td);
  const topAt = e => { if (!e) return null; const r = e.getBoundingClientRect(); const t = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    return t === e || (t && e.contains(t)) ? 'self' : (t ? (t.className || t.tagName) + '' : null); };
  const dotsOf = inh ? Array.from(inh.querySelectorAll('.cal-annot__dot')).map(R) : [];
  const inhText = inh ? (() => { const g = document.createRange(); g.selectNodeContents(inh); const r = g.getBoundingClientRect(); return { l: r.left, t: r.top, r: r.right, b: r.bottom, w: r.width, h: r.height }; })() : null;
  const chips = Array.from(td.querySelectorAll('.excel-calendar__assignment')).map(R);
  const ctx = Array.from(td.querySelectorAll('.cal-ctx-ind')).map(e => ({ rect: R(e), hidden: e.hidden, top: topAt(e) }));
  return {
    exists: true, dir: tdcs.direction, compact: grid.classList.contains('excel-calendar--compact'), coarse: matchMedia('(pointer: coarse)').matches,
    td: R(td), tdPad: { l: td.getBoundingClientRect().left + td.clientLeft, t: td.getBoundingClientRect().top + td.clientTop, r: td.getBoundingClientRect().left + td.clientLeft + td.clientWidth, b: td.getBoundingClientRect().top + td.clientTop + td.clientHeight },
    band: band ? { cls: band.className, rect: R(band), position: cs(band).position, padL: cs(band).paddingLeft, padR: cs(band).paddingRight, padStart: cs(band).paddingInlineStart,
                   padEnd: cs(band).paddingInlineEnd, direction: cs(band).direction, dirAttr: band.getAttribute('dir') } : null,
    htmlDir: document.documentElement.dir || getComputedStyle(document.documentElement).direction, cellH: td.getBoundingClientRect().height,
    text: text ? { rect: R(text), padL: tcs.paddingLeft, padR: tcs.paddingRight, padStart: tcs.paddingInlineStart, padEnd: tcs.paddingInlineEnd, direction: tcs.direction,
                   h: text.getBoundingClientRect().height, clientH: text.clientHeight, scrollH: text.scrollHeight, lineHeight: parseFloat(tcs.lineHeight) || parseFloat(tcs.fontSize) * 1.25,
                   lines: lines(text), str: text.textContent.slice(0, 40), tag: text.tagName, dirAttr: text.getAttribute('dir'),
                   strong: (() => { const m = /[A-Za-z\u0590-\u08FF]/.exec(text.textContent); return m ? (/[\u0590-\u08FF]/.test(m[0]) ? 'rtl' : 'ltr') : null; })() } : null,
    expand: expand ? { rect: R(expand), shown: shown(expand), hidden: expand.hidden, label: expand.getAttribute('aria-label'), top: topAt(expand) } : null,
    marker: marker ? { rect: R(marker), text: marker.textContent.trim(), label: marker.getAttribute('aria-label'), top: topAt(marker), borderTop: mcs.borderTopWidth, bgClip: mcs.backgroundClip,
                       position: mcs.position, insetStart: mcs.insetInlineStart, direction: mcs.direction, unicodeBidi: mcs.unicodeBidi, minInline: mcs.minInlineSize, blockSize: mcs.blockSize,
                       paddingInline: mcs.paddingInlineStart, scrollW: marker.scrollWidth, clientW: marker.clientWidth } : null,
    pencil: pencil ? { rect: R(pencil), opacity: parseFloat(pcs.opacity), label: pencil.getAttribute('aria-label'), top: topAt(pencil) } : null,
    inherited: inh ? { rect: R(inh), text: inhText, dots: dotsOf, marginStart: icsx.marginInlineStart, marginEnd: icsx.marginInlineEnd, marginLeft: icsx.marginLeft, marginRight: icsx.marginRight } : null,
    plus: plus ? { rect: R(plus), opacity: parseFloat(cs(plus).opacity), top: topAt(plus), insetEnd: cs(plus).insetInlineEnd } : null,
    badge: badge ? { rect: R(badge), text: badge.textContent.trim(), top: topAt(badge) } : null,
    chips: chips, chipCount: chips.length, ctx: ctx };
}"""

# the browser's own accessible name of an element, from the accessibility tree (CDP), for the computed-name cases

COMPARE_JS = r"""([rowId, date, header, html]) => {
  const norm = el => { const c = el.cloneNode(true);
    for (const n of ['data-anchor-kind', 'data-anchor-target', 'data-anchor-writable']) c.removeAttribute(n);
    c.querySelectorAll('[aria-haspopup]').forEach(e => e.removeAttribute('aria-haspopup'));
    // calendar-annotation-expand.js composes the names in the grid (data-annot-label = the server's short label): put the server's label back
    c.querySelectorAll('[data-annot-label]').forEach(e => { e.setAttribute('aria-label', e.getAttribute('data-annot-label')); e.removeAttribute('data-annot-label'); e.removeAttribute('data-annot-name'); });
    c.querySelectorAll('.cal-annot__expand').forEach(e => { e.removeAttribute('hidden'); e.removeAttribute('aria-label'); });
    return c.outerHTML.replace(/>\s+</g, '><').replace(/\s+/g, ' ').trim(); };
  const sel = header ? 'th.excel-calendar__header-day[data-date="' + date + '"] .cal-annot'
                     : '.excel-calendar__cell[data-row-id="' + rowId + '"][data-date="' + date + '"] .cal-annot';
  const g = document.querySelector(sel);
  const t = document.createElement('template'); t.innerHTML = html;
  const f = t.content.firstElementChild;
  return { grid: g ? norm(g) : null, frag: f ? norm(f) : null };
}"""

AXE_JS = r"""async ([sel, opts]) => {
  const root = sel ? document.querySelector(sel) : document;
  const r = await window.axe.run(root, opts || {});
  const pick = v => ({ id: v.id, impact: v.impact, nodes: v.nodes.map(n => ({ target: n.target.join(' ').slice(0, 160), html: n.html.slice(0, 120), msg: ((n.any && n.any[0]) || (n.all && n.all[0]) || (n.none && n.none[0]) || {}).message || '' })) });
  return { version: window.axe.version, violations: r.violations.map(pick), incomplete: r.incomplete.map(pick) };
}"""


def axe(page, selector=None, rules=None):
    """axe on ``selector`` (the page when None).  The context must be a ``bypass_csp`` one (``ui.inject_axe`` checks)."""
    if not page.evaluate("() => !!window.axe"):
        ui.inject_axe(page)
    opts = {"rules": {r: {"enabled": True} for r in (rules or [])}} if rules else {}
    return page.evaluate(AXE_JS, [selector, opts])






# ------------------------------------------------------------------------------------------------------------------ small helpers
def rects_overlap(a, b, pad=0.0):
    """Do two ``{l,t,r,b}`` rectangles overlap (touching edges do not)?"""
    if not a or not b:
        return False
    return a["l"] < b["r"] - pad and b["l"] < a["r"] - pad and a["t"] < b["b"] - pad and b["t"] < a["b"] - pad


def overlap_px(a, b):
    """How far two ``{l,t,r,b}`` rectangles intrude into each other: min(dx, dy) when both are positive, else 0."""
    if not a or not b:
        return 0.0
    dx = min(a["r"], b["r"]) - max(a["l"], b["l"])
    dy = min(a["b"], b["b"]) - max(a["t"], b["t"])
    return min(dx, dy) if dx > 0 and dy > 0 else 0.0


# Scroll a cell into the middle of the viewport and clear the sticky row-label column (which sits on the LEFT in LTR and on the RIGHT in RTL):
# ``scrollBy`` is physical, so a positive dx moves the viewport right (the content left) in both directions.
ADJUST_JS = r"""
  const scroller = (from) => { let n = from; while (n && !(n.scrollWidth > n.clientWidth + 1 && /(auto|scroll)/.test(getComputedStyle(n).overflowX))) n = n.parentElement; return n; };
  const clearLabel = (td) => {
    const label = document.querySelector('.excel-calendar__row-label');
    const sc = scroller(td.parentElement);
    let moved = 0;
    if (!sc) return { hasScroller: false, moved: 0 };
    const r = td.getBoundingClientRect(), l = label ? label.getBoundingClientRect() : null, iw = document.documentElement.clientWidth;
    if (l && Math.min(r.right, l.right) - Math.max(r.left, l.left) > 0) {
      moved = (l.left + l.right) / 2 < iw / 2 ? -((l.right + 4) - r.left) : (r.right - (l.left - 4));      // label on the left: content right; on the right: content left
    } else if (r.right > iw - 4) moved = r.right - (iw - 4);
    else if (r.left < 4) moved = r.left - 4;
    if (moved) sc.scrollBy(moved, 0);
    return { hasScroller: true, moved: moved };
  };
  const settle = () => new Promise(res => requestAnimationFrame(() => requestAnimationFrame(res)));
"""

BRING_JS = r"""async ([rowId, date]) => {
  """ + ADJUST_JS + r"""
  const td = document.querySelector('.excel-calendar__cell[data-row-id="' + rowId + '"][data-date="' + date + '"]');
  if (!td) return { found: false };
  td.scrollIntoView({ block: 'center', inline: 'nearest' });
  const m = clearLabel(td);
  await settle();
  const r2 = td.getBoundingClientRect();
  const probe = document.elementFromPoint(r2.left + r2.width / 2, r2.top + 4);
  return { found: true, moved: m.moved, hasScroller: m.hasScroller, topCovered: !!probe && !td.contains(probe) && probe !== td };
}"""


POINT_JS = r"""async (sel) => {
  """ + ADJUST_JS + r"""
  const el = document.querySelector(sel);
  if (!el) return null;
  const td = el.closest('.excel-calendar__cell, th') || el;
  td.scrollIntoView({ block: 'center', inline: 'nearest' });
  clearLabel(td);
  await settle();
  const r = el.getBoundingClientRect(), x = r.left + r.width / 2, y = r.top + r.height / 2, t = document.elementFromPoint(x, y), vv = window.visualViewport;
  // input events are in VISUAL-viewport coordinates, getBoundingClientRect() in layout-viewport ones (they differ on an emulated phone that has panned)
  return { x: x - (vv ? vv.offsetLeft : 0), y: y - (vv ? vv.offsetTop : 0), hit: (t === el || el.contains(t)) ? 'self' : (t ? (t.className || t.tagName) + '' : null), rect: [r.left, r.top, r.right, r.bottom],
           visual: vv ? { l: vv.offsetLeft, t: vv.offsetTop, w: vv.width, h: vv.height, scale: vv.scale } : null };
}"""


def point_of(page, selector):
    """Bring the element's cell to the middle of the viewport (clear of the sticky row-label column) and -> where its centre is and what the
    browser hits there (``'self'`` when the element itself)."""
    return page.evaluate(POINT_JS, selector)


def click_at(page, selector, touch=False):
    """Click / tap the CENTRE of ``selector`` after ``point_of``; -> the point record (``hit`` != ``'self'`` means something covers the control)."""
    pt = point_of(page, selector)
    if pt is None:
        raise AssertionError(f"click_at: {selector!r} matches nothing")
    if touch:
        page.touchscreen.tap(pt["x"], pt["y"])
    else:
        page.mouse.click(pt["x"], pt["y"])
    return pt


# The cell's bottom sheet (calendar-bottom-sheet.js): open = the sheet carries ``bottom-sheet--open`` / the body ``bottom-sheet-open``.  The latch
# remembers an opening that came and went between two reads ("at every moment after the tap", UI-02-FX2 AF-3).
SHEET_OPEN_JS = "() => !!document.querySelector('.bottom-sheet--open') || document.body.classList.contains('bottom-sheet-open')"
SHEET_LATCH_JS = r"""() => { const open = () => !!document.querySelector('.bottom-sheet--open') || document.body.classList.contains('bottom-sheet-open');
  window.__ui02sheet = { seen: open() }; if (window.__ui02sheetObs) window.__ui02sheetObs.disconnect();
  window.__ui02sheetObs = new MutationObserver(() => { if (open()) window.__ui02sheet.seen = true; });
  window.__ui02sheetObs.observe(document.documentElement, { subtree: true, childList: true, attributes: true, attributeFilter: ['class'] }); }"""


def sheet_after(page, act, ms=600):
    """Run ``act()`` (a tap / key press) and watch for the cell's bottom sheet for ``ms`` of the page's clock: -> True when it was open at ANY moment
    (a latch set by a MutationObserver plus a bounded observation; a document that navigated away has no sheet and answers False)."""
    page.evaluate(SHEET_LATCH_JS)
    origin = page.evaluate("() => performance.timeOrigin")
    act()
    try:
        seen = ui.observe(page, SHEET_OPEN_JS, ms=ms)
        if page.evaluate("() => performance.timeOrigin") != origin:
            return seen
        return bool(seen or page.evaluate("() => !!(window.__ui02sheet && window.__ui02sheet.seen)"))
    except Exception:  # noqa: BLE001 - the tap navigated (the Notes page of a narrow screen): the old document is gone, and with it any sheet
        return False


def bring_into_view(page, row, date):
    """Scroll the grid so the cell is in the middle of the viewport and clear of the sticky row-label column; -> what the script found."""
    return page.evaluate(BRING_JS, [row, date])






def need(problems, value, message):
    """Record ``message`` when ``value`` is falsy / None; returns whether the case may read ``value`` on."""
    return check(problems, value is not None and value is not False, message)



# every annotation control carries its composed name (UI-02-FX F9): calendar-annotation-expand.js writes them from a rAF after the load, so a page
# that is read straight after ``goto`` may still show the server's short labels.  An empty set passes (a reader on a clean week has no control).
NAMED_JS = r"""() => { const c = Array.from(document.querySelectorAll('.excel-calendar .cal-annot button[aria-label], .excel-calendar .cal-ctx-ind')).filter(b => !b.classList.contains('cal-annot__edit--floating'));
  return c.every(b => b.hasAttribute('data-annot-name')); }"""


def wait_named(page, timeout=4000):
    """Wait until the controls of the grid are named; -> whether they were (a build without F9 never gets there: the caller's assertions then say what is missing)."""
    try:
        page.wait_for_function(NAMED_JS, timeout=timeout)
        return True
    except Exception:  # noqa: BLE001
        return False


def ax_name(page, selector, nth=0):
    """The ACCESSIBLE NAME the browser computes for the ``nth`` element matching ``selector`` (Chromium's accessibility tree through CDP; an
    aria-label, a content name, the dialog label ...) -> ``(name, role)`` or ``(None, None)`` when the element is not in the tree."""
    session = page.context.new_cdp_session(page)
    try:
        session.send("DOM.enable")
        doc = session.send("DOM.getDocument", {"depth": 0})
        ids = session.send("DOM.querySelectorAll", {"nodeId": doc["root"]["nodeId"], "selector": selector})["nodeIds"]
        if nth >= len(ids):
            return None, None
        tree = session.send("Accessibility.getPartialAXTree", {"nodeId": ids[nth], "fetchRelatives": False})["nodes"]
        if not tree or tree[0].get("ignored"):
            return None, None
        node = tree[0]
        return (node.get("name") or {}).get("value"), (node.get("role") or {}).get("value")
    finally:
        session.detach()


def pairwise(rects, tol=0.5):
    """``rects``: ``{name: {l,t,r,b} | None}`` -> ``[(a, b, px)]`` for every pair that intrudes into each other by more than ``tol`` px (the smaller of the
    two overlaps); the pairs that were measured are returned by ``measured``."""
    names = [n for n, r in rects.items() if r]
    out = []
    for i, a in enumerate(names):
        for b in names[i + 1:]:
            px = overlap_px(rects[a], rects[b])
            if px > tol:
                out.append((a, b, round(px, 2)))
    return out


def parse_rgba(c):
    """``rgb(a)`` string -> ``(r, g, b, a)`` or None when it is not one."""
    m = re.match(r"^\s*rgba?\(([^)]+)\)\s*$", c or "")
    if not m:
        return None
    try:
        nums = [float(x) for x in re.split(r"[ ,/]+", m.group(1).strip()) if x]
    except ValueError:
        return None
    if len(nums) < 3:
        return None
    return nums[0], nums[1], nums[2], (nums[3] if len(nums) > 3 else 1.0)


def contrast(fg, bg):
    """WCAG 2.x contrast ratio of two ``rgb(a)`` strings, or **None** when it cannot be judged: ``bg`` must be OPAQUE (alpha 1) - an element that
    paints no background answers ``rgba(0, 0, 0, 0)``, which is not black (review rr1, Important 1: the old helper read it as black and gave white
    text 21:1).  Pass the composited background (``effBg`` in ``HEAD_JS``).  A translucent ``fg`` is composited over ``bg``."""
    f, b = parse_rgba(fg), parse_rgba(bg)
    if f is None or b is None or b[3] < 0.999:
        return None
    f = tuple(f[i] * f[3] + b[i] * (1 - f[3]) for i in range(3))

    def lum(c):
        lin = [(v / 255) / 12.92 if v / 255 <= 0.03928 else (((v / 255) + 0.055) / 1.055) ** 2.4 for v in c[:3]]
        return 0.2126 * lin[0] + 0.7152 * lin[1] + 0.0722 * lin[2]
    x, y = lum(f), lum(b)
    hi, lo = max(x, y), min(x, y)
    return round((hi + 0.05) / (lo + 0.05), 2)


def norm_html(html):
    return re.sub(r">\s+<", "><", re.sub(r"\s+", " ", html or "")).strip()


# ------------------------------------------------------------------------------------------------------------------ switch
def switch_row():
    rows = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
    return None if not rows else bool(rows[0]["IsEnabled"])


def set_switch_to(browser, on, log):
    """Flip the flag through the Owner page (the real thing) and prove SM_DB agrees."""
    res = set_switch.set_flag(browser, FLAG, on)
    row = switch_row()
    log.append({"want": on, "changed": res["changed"], "dbIsEnabled": row})
    if row != on:
        raise AssertionError(f"SM_DB says {FLAG} IsEnabled={row} after the Owner page saved {on}")
    return row


def other_lane():
    """-> ``{lane: [pids]}`` of the OTHER lane's listener(s), read from the socket table (``netstat -ano``, through the harness): never a connect to
    its port.  ``{}`` = the other lane's port is free.  Recorded before and after every run (a timing result taken beside a busy lane is re-run)."""
    return {str(k): v for k, v in common.other_lane_listeners().items()}


REPO = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."))


def _sha256(path):
    with open(path, "rb") as f:
        return hashlib.sha256(f.read()).hexdigest()


def identity(test_file):
    """Who ran: the sha256 of the test file and of this kit, and the HEAD of the harness checkout, so that a green / red run is provable as one of
    a given code state (``summary.json`` only names the app build).  ``harnessDirty`` = a tracked file differs from HEAD."""
    out = {"testFile": os.path.basename(test_file), "testSha256": _sha256(test_file), "kitSha256": _sha256(os.path.abspath(__file__))}
    try:
        head = subprocess.run(["git", "-C", REPO, "rev-parse", "HEAD"], capture_output=True, text=True, timeout=30)
        dirty = subprocess.run(["git", "-C", REPO, "status", "--porcelain", "--untracked-files=no"], capture_output=True, text=True, timeout=30)
        out["harnessHead"] = head.stdout.strip() or None
        out["harnessDirty"] = bool(dirty.stdout.strip()) if dirty.returncode == 0 else None
    except (OSError, subprocess.SubprocessError) as ex:
        out["harnessHead"] = None
        out["harnessIdentityError"] = f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"
    return out


# ------------------------------------------------------------------------------------------------------------------ fixtures
RATE_WAITS = []          # every wait for the app's /Api/Calendar budget (60 requests a minute per client key, shared by all the tests of a minute): recorded


def api_post(page, url, body):
    """``ui.api_post``, waiting out the limiter with a bound: a 429 is not the answer of the endpoint under test (fix round 2: the fix-round test, run
    right after another one, met the budget while it was still building its fixtures).  At most 8 waits of the server's own ``retryAfterSeconds``
    (capped at 12 s each); the waits are recorded in the evidence (``rateLimitWaits``)."""
    import time
    r = ui.api_post(page, url, body)
    for _ in range(8):
        if r["status"] != 429:
            break
        retry = (((r.get("json") or {}).get("error") or {}).get("details") or {}).get("retryAfterSeconds") or 5
        RATE_WAITS.append({"url": url[:60], "retryAfterSeconds": retry})
        time.sleep(min(float(retry), 12.0) + 0.5)
        r = ui.api_post(page, url, body)
    return r


class Fixtures:
    """Annotations (and the few calendar rows the chip cases need) written through the app's own endpoints; removed again by id.

    ``scopes`` names the calendars: ``all`` = ``shifts:{mol}:{jt}``, ``geo`` / ``col`` / ``nocol`` / ``gone`` = the tab levels."""

    def __init__(self, ids, window, label, today=None):
        self.ids, self.w, self.label = ids, window, label
        self.today = today or datetime.date.today()
        self.mol, self.jt = ids.mol, ids.jt
        self.scopes = {"all": f"shifts:{ids.mol}:{ids.jt}", "geo": f"shifts:{ids.mol}:{ids.jt}:tab{ids.tab_geo}",
                       "chores": f"chores:{ids.mol}", "onduty": f"onduty:{ids.area}", "overview": f"overview:{ids.desk}"}
        self.tabs = {}                 # key -> {id, nameEn, nameHe, color}
        self.versions = {}             # (scope, kind, date, target) -> last version the app answered
        self.written = []              # what the run wrote: {key, scope, kind, date, target, op, status}
        self.baseline = {t: (db.scalar(f'SELECT COALESCE(MAX(Id), 0) FROM "{t}"') or 0) for t in ANNOTATION_TABLES}
        self.instances, self.assignments, self.chores, self.day_notes = [], [], [], []
        self.day_note_paths = []
        self.digest_before = None

    # ---- tabs (QA- rows through fixture_write, like the P0-01 probes) --------------------------------------------------
    def insert_tabs(self, specs):
        """``specs``: ``[(key, color)]`` -> ``self.tabs``.  A tab with color None has no stored colour."""
        top = db.scalar("SELECT COALESCE(MAX(SortOrder), 0) FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (self.mol, self.jt)) or 0
        created = db.scalar("SELECT CreatedAt FROM ShiftTabs ORDER BY Id LIMIT 1") or "2026-01-01 00:00:00.0000000"
        for n, (key, color) in enumerate(specs, start=1):
            en, he = f"{self.label}-{key}", f"{self.label}-{key}-he"
            _, rid = db.fixture_write(
                "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) "
                "VALUES (?, ?, ?, ?, 1, ?, ?, 1, ?)", (self.mol, self.jt, en, he, color, top + n, created), label=self.label)
            self.tabs[key] = {"id": rid, "nameEn": en, "nameHe": he, "color": color}
            self.scopes[key] = f"shifts:{self.mol}:{self.jt}:tab{rid}"

    def delete_tab(self, key):
        """Delete one QA tab row (its annotation rows stay: a deleted tab nulls their TabId, the level is then 'removed')."""
        db.fixture_write("DELETE FROM ShiftTabs WHERE Id = ?", (self.tabs[key]["id"],), label=self.label)

    # ---- annotations ------------------------------------------------------------------------------------------------
    def save_text(self, page, key, scope, kind, date, target, text):
        sk = (self.scopes[scope], kind, day_str(date), target)
        body = {"scope": sk[0], "kind": kind, "date": sk[2], "target": target, "text": text, "baseVersion": self.versions.get(sk, 0)}
        r = api_post(page, "/Api/Calendar/Annotations/FreeText", body)
        self.written.append({"key": key, "scope": scope, "kind": kind, "date": sk[2], "target": target, "op": "freeText", "status": r["status"]})
        if r["status"] != 200 or not isinstance(r["json"], dict) or "version" not in r["json"]:
            raise AssertionError(f"fixture {key}: POST FreeText {sk[0]} {kind} {sk[2]} target {target} -> {r['status']} {r['body'][:160]!r}")
        self.versions[sk] = r["json"]["version"]
        return r["json"]["version"]

    def clear_text(self, page, key, scope, kind, date, target):
        return self.save_text(page, key, scope, kind, date, target, "")

    def add_note(self, page, key, scope, kind, date, target, text):
        body = {"scope": self.scopes[scope], "kind": kind, "date": day_str(date), "target": target, "text": text}
        r = api_post(page, "/Api/Calendar/Annotations/Note", body)
        self.written.append({"key": key, "scope": scope, "kind": kind, "date": day_str(date), "target": target, "op": "note", "status": r["status"]})
        if r["status"] != 201:
            raise AssertionError(f"fixture {key}: POST Note {self.scopes[scope]} {kind} {day_str(date)} target {target} -> {r['status']} {r['body'][:160]!r}")
        return r["json"]

    NOTE_COLUMNS = ("ScopeKey, CalendarKey, TabId, TabNameEn, TabNameHe, CalendarKind, MoleculeId, JobTypeId, AreaId, DeskCompanyId, AnchorKind, Date, "
                    "TargetId, SubjectUserId, ShiftTypeId, AuthorUserId, Version, CreatedAt, UpdatedAt, DeletedAt, DeletedByUserId, DeletionKind")

    def bulk_notes(self, page, key, scope, kind, date, target, count):
        """``count`` live notes on ONE anchor: the first through the app's endpoint, the rest cloned from that row straight in the DB (a ``QA-`` row each,
        removed with the rest by id).  The marker's count is the number of live notes of the anchor, so this is what a busy day looks like; writing
        1234 notes through the rate-limited endpoint would take a quarter of an hour."""
        self.add_note(page, key, scope, kind, date, target, f"{self.label}-{key} note 1")
        note_id = db.scalar("SELECT MAX(Id) FROM CalendarCellNotes")
        if count > 1:
            db.fixture_write(f"INSERT INTO CalendarCellNotes ({self.NOTE_COLUMNS}, Text) WITH RECURSIVE n(i) AS (SELECT 2 UNION ALL SELECT i + 1 FROM n WHERE i < ?) "
                             f"SELECT {self.NOTE_COLUMNS}, ? || ' note ' || n.i FROM CalendarCellNotes, n WHERE CalendarCellNotes.Id = ?",
                             (count, f"{self.label}-{key}", note_id), label=self.label)
        live = db.scalar("SELECT COUNT(*) FROM CalendarCellNotes WHERE Id >= ? AND TargetId = ? AND Date = ? AND DeletedAt IS NULL", (note_id, target, day_str(date)))
        if live != count:
            raise AssertionError(f"fixture {key}: wanted {count} live notes on {scope} {kind} {day_str(date)} target {target}, the DB holds {live}")
        return count

    def add_day_note(self, page, key, date, text):
        """A legacy day note (the chip in a date header); removed again by id in ``cleanup``.

        QA-02b1: with ``FF_CALENDAR_ANNOTATIONS`` ON the app refuses the legacy write (``QuickAddDayNote`` answers 400 ``LEGACY_WRITE_DISABLED``, a release DB copy
        starts with the switch ON), so the row is then INSERTed into the isolated DB copy by a labelled ``db.fixture_write`` (the columns the endpoint writes: the
        writer's desk and id, the calendar's molecule / job type, tab NULL = the All view) - the chip a build with older rows renders.  With the switch OFF it goes
        through the app's own endpoint as before.  The seeding path of each call is recorded in ``self.day_note_paths``."""
        full = f"{self.label}-{key} {text}"
        if switch_row():
            _, rid = db.fixture_write(
                "INSERT INTO CalendarDayNotes (CompanyId, CreatedAt, CreatedByUserId, Date, JobTypeId, MoleculeId, TabId, Text) VALUES (?, ?, ?, ?, ?, ?, NULL, ?)",
                (self.ids.desk, datetime.datetime.utcnow().strftime("%Y-%m-%d %H:%M:%S.%f") + "0", db.user_id(WRITER), day_str(date), self.jt, self.mol, full), label=self.label)
            self.day_notes.append(rid)
            self.day_note_paths.append({"key": key, "path": "db-insert (switch ON)"})
            return rid
        self.day_note_paths.append({"key": key, "path": "endpoint (switch OFF)"})
        r = api_post(page, "/Api/Calendar/QuickAddDayNote", {"date": day_str(date), "text": full, "moleculeId": self.mol, "jobTypeId": self.jt, "tabId": None})
        if r["status"] != 200 or not r["json"] or not r["json"].get("success"):
            raise AssertionError(f"fixture {key}: QuickAddDayNote {day_str(date)} -> {r['status']} {r['body'][:160]!r}")
        self.day_notes.append(r["json"]["dayNoteId"])
        return r["json"]["dayNoteId"]

    # ---- calendar rows for the chip cases -----------------------------------------------------------------------------
    def assign(self, page, key, shift_type, date, user):
        res = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": shift_type, "date": day_str(date), "userId": user})
        row = db.q("SELECT a.Id AS assignment, a.ShiftInstanceId AS instance FROM ShiftAssignments a JOIN ShiftInstances si ON si.Id = a.ShiftInstanceId "
                   "WHERE a.UserId = ? AND si.ShiftTypeId = ? AND si.WorkDate = ?", (user, shift_type, day_str(date)))
        if res["status"] != 200 or len(row) != 1:
            raise AssertionError(f"fixture {key}: AssignEmployee user {user} type {shift_type} {day_str(date)}: {res}, rows {row}")
        self.assignments.append(row[0]["assignment"])
        if row[0]["instance"] not in self.instances:
            self.instances.append(row[0]["instance"])
        return row[0]

    def add_chore(self, page, key, date, user):
        title = f"{self.label}-{key}"
        res = scn.post_override(page, "/Api/Calendar/QuickAddChore", {"date": day_str(date), "assigneeId": user, "title": title, "moleculeId": self.mol})
        row = db.q("SELECT Id FROM Chores WHERE Title = ? AND CanceledAt IS NULL", (title,))
        if res["status"] != 200 or len(row) != 1:
            raise AssertionError(f"fixture {key}: QuickAddChore {res}, rows {row}")
        self.chores.append(row[0]["Id"])
        return row[0]["Id"]

    # ---- the before / after digest ------------------------------------------------------------------------------------
    def take_digest(self):
        return db.table_digests(list(TABLES))

    # ---- cleanup ------------------------------------------------------------------------------------------------------
    def cleanup(self, page):
        """Remove everything this run created; -> leftover counts (all must be 0).  ``page`` = a logged-in writer parked on the Shifts actor page
        (the app's own ClearAssignment / DeleteChore first; labelled deletes for the rest).  Never raises: the answers are recorded."""
        answers = []
        try:
            for a in self.assignments:
                answers.append({"clear": a, **scn.brief(api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": a}))})
            for c in self.chores:
                answers.append({"delete": c, **scn.brief(api_post(page, "/Api/Calendar/DeleteChore", {"id": c}))})
            for n in self.day_notes:
                answers.append({"deleteDayNote": n, **scn.brief(api_post(page, "/Api/Calendar/DeleteDayNote", {"noteId": n}))})
        except Exception as ex:  # noqa: BLE001 - recorded: the labelled deletes below still run
            answers.append({"appCleanupFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
        for i in self.instances:
            db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (i,), label=self.label)
        for c in self.chores:
            db.fixture_write("DELETE FROM Chores WHERE Id = ?", (c,), label=self.label)
        for n in self.day_notes:
            db.fixture_write("DELETE FROM CalendarDayNotes WHERE Id = ?", (n,), label=self.label)
        b = self.baseline
        # children first: revisions, then notes / free texts (ids that appeared after the run started: every annotation row of this run)
        db.fixture_write('DELETE FROM CalendarFreeTextRevisions WHERE Id > ?', (b["CalendarFreeTextRevisions"],), label=self.label)
        db.fixture_write('DELETE FROM CalendarCellNoteRevisions WHERE Id > ?', (b["CalendarCellNoteRevisions"],), label=self.label)
        db.fixture_write('DELETE FROM CalendarCellNotes WHERE Id > ?', (b["CalendarCellNotes"],), label=self.label)
        db.fixture_write('DELETE FROM CalendarFreeTexts WHERE Id > ?', (b["CalendarFreeTexts"],), label=self.label)
        db.fixture_write("DELETE FROM ShiftTabs WHERE NameEn LIKE ?", (self.label + "-%",), label=self.label)
        left = {"annotationRows": sum(db.scalar(f'SELECT COUNT(*) FROM "{t}" WHERE Id > ?', (b[t],)) or 0 for t in ANNOTATION_TABLES),
                "tabs": db.count("ShiftTabs", "NameEn LIKE ?", (self.label + "-%",)),
                "instances": sum(db.count("ShiftInstances", "Id = ?", (i,)) for i in self.instances),
                "chores": sum(db.count("Chores", "Id = ?", (c,)) for c in self.chores),
                "dayNotes": sum(db.count("CalendarDayNotes", "Id = ?", (n,)) for n in self.day_notes)}
        left["answers"] = answers
        return left


# ------------------------------------------------------------------------------------------------------------------ the shared dataset
class Dataset:
    """The annotated cells both UI-02 tests read.  Built once per test with the switch ON, as the writer, through the app's endpoints.

    Future window ``w`` (three clean weeks): ``d(n)`` = ``w.day(n)``.  ``today`` is in the week ``ws`` (Sunday).  ``past`` = YESTERDAY, in the week
    ``past_ws`` - the current week from Monday on, the week before on a Sunday (fix round 2: ``past`` used to be "the Monday of the current week",
    which is not a past day on a Sunday and IS today on a Monday, so every dimming / chip-indicator case failed on those two days of the week).
    ``quiet`` = a day of ``past_ws`` that is neither (a chip with nothing annotated around it).  ``cells`` maps a short name to ``(rowId, isoDate)``
    on the By Shift grid; ``person`` rows are ``user-{Dana}``."""

    def __init__(self, fx, ids, w, today=None):
        self.fx, self.ids, self.w = fx, ids, w
        self.today = today or datetime.date.today()
        self.ws = week_start(self.today)
        self.past = self.today - datetime.timedelta(days=1)
        self.past_ws = week_start(self.past)
        self.quiet = next(self.past_ws + datetime.timedelta(days=n) for n in (2, 3, 4, 1) if self.past_ws + datetime.timedelta(days=n) not in (self.past, self.today))
        self.d = w.day
        self.morning, self.afternoon, self.night = (f"shift-{ids.st_morning}", f"shift-{ids.st_afternoon}", f"shift-{ids.st_night}")
        self.dana = f"user-{ids.subject}"
        self.cells = {}

    def build(self, page):
        fx, ids, d = self.fx, self.ids, self.d
        st_m, st_a, st_n = ids.st_morning, ids.st_afternoon, ids.st_night
        fx.insert_tabs([("col", "#e11d48"), ("nocol", None), ("gone", "#10b981")])
        # header of d(1): text + one note; header of d(2): written, then cleared (version 2: N1)
        fx.save_text(page, "hdr", "all", "header", d(1), 0, f"{HEADER_TEXT} {fx.label}")
        fx.add_note(page, "hdr_note", "all", "header", d(1), 0, "Header note")
        fx.save_text(page, "hdr_cleared", "all", "header", d(2), 0, "to be cleared")
        fx.clear_text(page, "hdr_cleared", "all", "header", d(2), 0)
        # d(1) morning: the heavy cell - 1000 characters, a 2000-character note, a tab level with a note, three more tab levels
        fx.save_text(page, "long", "all", "slot", d(1), st_m, LONG_TEXT)
        fx.add_note(page, "long_note", "all", "slot", d(1), st_m, NOTE_BIG)
        fx.save_text(page, "long_geo", "geo", "slot", d(1), st_m, "Geo only text")
        fx.add_note(page, "long_geo_note", "geo", "slot", d(1), st_m, "Geo note")
        fx.save_text(page, "long_col", "col", "slot", d(1), st_m, "Col only text")
        fx.save_text(page, "long_nocol", "nocol", "slot", d(1), st_m, "No colour text")
        self.cells.update(long=(self.morning, day_str(d(1))), hdr=(None, day_str(d(1))), hdr_cleared=(None, day_str(d(2))))
        # d(2): short / mid / html
        for key, text, row, st in (("short", SHORT_TEXT, self.morning, st_m), ("mid", MID_TEXT, self.afternoon, st_a), ("html", HTML_TEXT, self.night, st_n)):
            fx.save_text(page, key, "all", "slot", d(2), st, text)
            self.cells[key] = (row, day_str(d(2)))
        # d(3): 30 lines + emoji / mixed Hebrew-English with a 70-character token / one 80-character token
        for key, text, row, st in (("lines", LINES_TEXT, self.morning, st_m), ("mixed", MIXED_TEXT, self.afternoon, st_a), ("token", "x" * 80, self.night, st_n)):
            fx.save_text(page, key, "all", "slot", d(3), st, text)
            self.cells[key] = (row, day_str(d(3)))
        # d(4): Hebrew first / a cleared-only slot (version 2, nothing to draw)
        fx.save_text(page, "he", "all", "slot", d(4), st_m, HE_FIRST)
        fx.save_text(page, "cleared", "all", "slot", d(4), st_a, "to be cleared")
        fx.clear_text(page, "cleared", "all", "slot", d(4), st_a)
        self.cells.update(he=(self.morning, day_str(d(4))), cleared=(self.afternoon, day_str(d(4))))
        # d(5): a level of a tab that is then deleted ("removed tab")
        fx.save_text(page, "gone", "gone", "slot", d(5), st_m, "Gone tab text")
        fx.delete_tab("gone")
        self.cells["gone"] = (self.morning, day_str(d(5)))
        # people / chores / on-duty
        fx.save_text(page, "person", "all", "person", d(1), ids.subject, "Dana day text")
        fx.add_note(page, "person_note", "all", "person", d(1), ids.subject, "Dana day note")
        fx.save_text(page, "chores", "chores", "person", d(1), ids.subject, "Chore day text")
        fx.add_note(page, "chores_note", "chores", "person", d(1), ids.subject, "Chore day note")
        fx.save_text(page, "duty", "onduty", "duty", d(1), 0, "Duty day text")
        fx.add_note(page, "duty_note", "onduty", "duty", d(1), 0, "Duty day note")
        # the current week: past / today header + slot + note; Dana assigned on the past, the quiet and a future day
        for name, day in (("past", self.past), ("today", self.today)):
            fx.save_text(page, f"hdr_{name}", "all", "header", day, 0, f"Header {name}")
            fx.save_text(page, f"slot_{name}", "all", "slot", day, st_m, f"Slot {name} text that is a bit longer than one line")
            fx.add_note(page, f"slot_{name}_note", "all", "slot", day, st_m, f"Note {name}")
            self.cells[f"slot_{name}"] = (self.morning, day_str(day))
            self.cells[f"hdr_{name}"] = (None, day_str(day))
        fx.save_text(page, "person_past", "all", "person", self.past, ids.subject, "Dana past day")
        for key, day in (("chip_past", self.past), ("chip_quiet", self.quiet), ("chip_future", d(1))):
            fx.assign(page, key, st_m, day, ids.subject)
        return self


COUNT_CELLS = (("c99", 99), ("c100", 100), ("c250", 250))      # morning / afternoon / night of d(0): the marker's cap
CROWD_TEXT = "Hold the east gate and sign the log"
# one text in EACH direction, long enough to fill two lines of a 100 px column and overflow, for the mixed-direction probe (the text's own direction
# against the page's): a Hebrew text on the English page and an English one on the Hebrew page put the preview's reserve on the wrong side if it follows
# the text instead of the page
DIR_HE_LONG = "שלום וברוכים הבאים למשמרת הלילה, נא להעביר את המפתחות של השער המזרחי לקצין התורן לפני ההחלפה ולנעול את היומן"
DIR_EN_LONG = "Bring the east gate keys to the duty officer before the evening handover and lock the log when the relief arrives"


def build_fx(env):
    """What only the fix-round test needs, on top of ``Dataset.build`` (the same writer, the same endpoints):

    * d(0): three slot cells with 99 / 100 / 250 notes and the date header with 1234 (the marker shows at most ``99+``);
    * d(2) header was cleared by the base dataset (version 2, an empty band); d(4) gets a legacy day-note chip above an EMPTY band; d(5) (a Friday in
      the month view's weekend column) gets a header text; d(5) afternoon is the crowded cell (four chips, a capacity badge, a text, a note, an
      inherited tab level, so the badge / marker / ``+`` / pencil / expand all sit in one cell);
    * the inherited level of a header: d(1)'s header text is written on All, so the Geo tab's header shows it as an inherited line."""
    fx, ds, ids, page = env.fx, env.ds, env.ids, env.writer
    d = ds.d
    for (key, count), (row, st) in zip(COUNT_CELLS, ((ds.morning, ids.st_morning), (ds.afternoon, ids.st_afternoon), (ds.night, ids.st_night))):
        fx.bulk_notes(page, key, "all", "slot", d(0), st, count)
        ds.cells[key] = (row, day_str(d(0)))
    fx.bulk_notes(page, "hdr1234", "all", "header", d(0), 0, 1234)
    ds.cells["hdr1234"] = (None, day_str(d(0)))
    fx.add_day_note(page, "legacy", d(4), "legacy chip")
    ds.cells["hdr_legacy"] = (None, day_str(d(4)))
    fx.add_day_note(page, "legacy_c", d(16), "legacy chip c")          # week c: the thead's height on / off on a week WITH a legacy chip (review rr1, F7 gap)
    ds.cells["hdr_legacy_c"] = (None, day_str(d(16)))
    fx.save_text(page, "hdr_fri", "all", "header", d(5), 0, "Friday header text")
    ds.cells["hdr_fri"] = (None, day_str(d(5)))
    # the mixed-direction probe: week c, two rows that hold nothing else, so each cell's content decides its row's height (the expand control sits at
    # the cell's bottom edge, beside the preview's last line)
    fx.save_text(page, "rtl_long", "all", "slot", d(14), ids.st_afternoon, DIR_HE_LONG)
    fx.save_text(page, "ltr_long", "all", "slot", d(14), ids.st_night, DIR_EN_LONG)
    ds.cells["rtl_long"], ds.cells["ltr_long"] = (ds.afternoon, day_str(d(14))), (ds.night, day_str(d(14)))
    # the crowded cell
    st_a = ids.st_afternoon
    fx.save_text(page, "crowd", "all", "slot", d(5), st_a, CROWD_TEXT + " and then hand over the keys to the next shift")
    fx.add_note(page, "crowd_note", "all", "slot", d(5), st_a, "Crowd note")
    fx.save_text(page, "crowd_geo", "geo", "slot", d(5), st_a, "Geo level of the crowded cell")
    users = [r["Id"] for r in db.q("SELECT Id FROM Users WHERE Email IN ('alhut1.tzafona@test', 'alhut2.tzafona@test', 'alhut3.tzafona@test', 'alhut4.tzafona@test') ORDER BY Email")]
    if len(users) != 4:
        raise AssertionError(f"the crowded cell needs four Alhut users of the Tzafona desk, found {users}")
    for n, user in enumerate(users):
        row = fx.assign(page, f"crowd{n}", st_a, d(5), user)
        if n == 0:       # the slot's own staffing is one person: raise it on this QA instance (deleted with it) so that four chips fit and the badge reads 4/6
            db.fixture_write("UPDATE ShiftInstances SET StaffingRequired = 6 WHERE Id = ?", (row["instance"],), label=fx.label)
    ds.cells["crowd"] = (ds.afternoon, day_str(d(5)))
    env.evidence["fxCells"] = {k: v for k, v in ds.cells.items() if k in ("c99", "c100", "c250", "hdr1234", "hdr_legacy", "hdr_fri", "crowd", "rtl_long", "ltr_long")}


def shifts_url(ids, start, mode="shift", tab=0, view="week"):
    return ids.shifts(start, mode=mode, tab=tab, extra=f"&ViewMode={view}" if view != "week" else "")


# ------------------------------------------------------------------------------------------------------------------ the test harness
class LangGuard:
    """A persona's stored ``PreferredLanguage`` is the only residue of using a ``he-IL`` page: record it, put it back, assert it."""

    def __init__(self, personas):
        self.uid = {p: db.user_id(p) for p in personas}
        self.before = {p: probe_kit_preferred(u) for p, u in self.uid.items()}
        self.after_login = {}
        self.used = set()

    def note_login(self, persona):
        self.after_login.setdefault(persona, probe_kit_preferred(self.uid[persona]))

    def restore(self, ctx, problems):
        out = {}
        for persona in sorted(self.used):
            target = self.before[persona] or self.after_login.get(persona) or "en-US"
            context = ctx.new_context(viewport={"width": 1000, "height": 700})
            try:
                page = ui.login(context, persona)
                import probe_kit
                got = probe_kit.restore_preferred_language(page, self.uid[persona], target)
            finally:
                ctx.close_context(context, "restore-language")
            out[persona] = {"before": self.before[persona], "afterLogin": self.after_login.get(persona), "target": target, "after": got}
            check(problems, got == target, f"restore-language: {persona} PreferredLanguage is {got!r}, expected {target!r}")
        return out


def probe_kit_preferred(uid):
    import probe_kit
    return probe_kit.preferred_language(uid)


class Env:
    """What the sections share."""

    def __init__(self, ctx, label_name, personas=(WRITER, READER, OTHER_MOLECULE)):
        self.ctx = ctx
        self.problems, self.findings, self.evidence, self.notes = [], [], {}, []
        self.cases, self.cur = {}, ""
        self.ids = scn.Ids()
        self.w = db.clean_window(weeks=3)
        self.label = db.qa_label(label_name)
        self.fx = Fixtures(self.ids, self.w, self.label)
        self.ds = Dataset(self.fx, self.ids, self.w)
        self.switch_log = []
        self.lang = LangGuard(personas)
        self.writer = None          # the writer's page (desktop, EN) once the dataset is built
        self.today = datetime.date.today()

    # ---- conveniences ------------------------------------------------------------------------------------------------
    def run_section(self, name, fn):
        """Run ``fn(self)`` as the section ``name``: a failed wait / assertion inside is RECORDED and the run goes on; the section's own
        problems are kept apart (``cases``)."""
        start, self.cur = len(self.problems), name
        with Section(self.problems, name):
            fn(self)
        new = self.problems[start:]
        self.cases[name] = {"result": "PASS" if not new else "FAIL", "problems": new}
        self.cur = ""

    def check(self, cond, msg):
        return check(self.problems, cond, f"{self.cur}: {msg}" if self.cur else msg)

    def finding(self, msg):
        self.findings.append(msg)

    def login(self, persona, culture="en-US", **kw):
        """New context + real login + ``culture`` pinned AFTER the login (default en-US: a Hebrew case earlier in the run makes the app learn
        he-IL for the persona, and a later plain login would inherit it).  -> (context, page)"""
        kw.setdefault("viewport", {"width": 1440, "height": 900})
        context, page = self.ctx.login(persona, **kw)
        self.lang.note_login(persona)
        import probe_kit
        probe_kit.set_culture(context, culture)
        if culture != "en-US":
            self.lang.used.add(persona)
        return context, page

    def close(self, context, where=""):
        self.ctx.close_context(context, where)


def run_with_dataset(ctx, label_name, body, pre=None, tables=TABLES, test_file=None, extra=None):
    """The shared skeleton: switch off -> ``pre(env)`` -> switch on -> writer logs in, dataset built -> ``body(env)`` -> cleanup (always), switch back,
    digest equality, PreferredLanguage restored.  Returns the dict the runner stores; the caller asserts nothing else."""
    env = Env(ctx, label_name)
    del RATE_WAITS[:]
    env.evidence.update({"build": ctx.cfg.build_sha, "window": env.w.record(), "label": env.label, "lane": common.LANE, "otherLaneAtStart": other_lane()})
    if test_file:
        env.evidence.update(identity(test_file))
    original = switch_row()
    env.evidence["switchAtStart"] = original
    digest_before = db.table_digests(list(tables))
    cleanup_page = None
    try:
        if original:
            set_switch_to(ctx.browser, False, env.switch_log)
        if pre is not None:
            pre(env)
        set_switch_to(ctx.browser, True, env.switch_log)
        context, env.writer = env.login(WRITER)
        ui.goto_actor_page(env.writer)
        env.ds.build(env.writer)
        if extra is not None:
            extra(env)
        env.evidence["written"] = env.fx.written
        env.evidence["tabs"] = env.fx.tabs
        body(env)
    except (AssertionError, RuntimeError) as ex:
        env.problems.append(f"run stopped: {type(ex).__name__}: {' | '.join(l.strip() for l in str(ex).splitlines()[:6])[:600]}")
    finally:
        # cleanup always runs, on a fresh page of the writer (the section pages may be anywhere)
        left = None
        try:
            context, cleanup_page = env.login(WRITER, viewport={"width": 1000, "height": 700})
            ui.goto_actor_page(cleanup_page)
            left = env.fx.cleanup(cleanup_page)
            env.close(context, "cleanup")
        except Exception as ex:  # noqa: BLE001 - recorded
            env.problems.append(f"cleanup could not run through the app: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}")
            left = {"annotationRows": "unknown"}
        env.evidence["leftover"] = left
        try:
            set_switch_to(ctx.browser, bool(original), env.switch_log)
        except Exception as ex:  # noqa: BLE001
            env.problems.append(f"the switch could not be restored to {original}: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}")
        env.evidence["switchLog"] = env.switch_log
        env.evidence["language"] = env.lang.restore(ctx, env.problems)
        digest_after = db.table_digests(list(tables))
        diff = db.diff_digests(digest_before, digest_after)
        env.evidence["digestDiff"] = diff
        if left and any(v not in (0, []) for k, v in left.items() if k != "answers"):
            env.problems.append(f"cleanup: leftovers {left}")
        if diff:
            env.problems.append(f"the DB digest of the touched tables differs before / after the run: {diff}")
        env.evidence["otherLaneAtEnd"] = other_lane()
        env.evidence["rateLimitWaits"] = list(RATE_WAITS)
    return env
