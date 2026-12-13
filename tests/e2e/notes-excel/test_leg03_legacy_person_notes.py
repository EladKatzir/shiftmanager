"""LEG-03 phase B - browser E2E of "Legacy person text entries (type B, QuickEntry): read-only details + the existing manage actions, from every calendar view"
(feature switch ``FF_CALENDAR_ANNOTATIONS``).

With the switch ON a click on the BODY of a legacy person note - the grey text chip of Shifts By Person and Chores, the note badge of Shifts By Shift
(also under a tab), On-Call (one area and "all areas"), Overview (also the "inactive" filter) and Team - opens the read-only details popover (titled "Legacy
note", resx key Annotation_LegacyNote, in Hebrew too), from ``GET /Api/Calendar/Annotations/LegacyNote?type=B&id=&scope=`` with the grid's own scope (``data-legacy-note-scope``) or the badge's
own (``data-legacy-scope``, On-Call "all areas").  The popover holds a Delete button (two steps) only when the server says ``actions.canDelete``, and the chip's
own x is offered by the same per-viewer rule.  With the switch OFF nothing of this exists.

Cases (each is a ``Section`` list: a failure is recorded and the run continues, so a RED build lists everything that is missing):

* ``A``  switch OFF: no ``data-legacy-*`` anywhere, a click on a chip / badge opens nothing and requests nothing, Overview and Team load no details script,
         ``LegacyNote`` answers 404 for everything (the per-persona ``DeleteTextEntry`` rule is probed in ``D``, not here).  The
         grid markup of nine views is hashed (``offBaseline``); ``--arg compare=<other build's evidence json>`` compares it with a run on the build BEFORE
         LEG-03 (strict: the OFF markup must be byte-identical).
* ``B``  switch ON, per view (By Person, By Shift, By Shift under a tab, Chores, On-Call area, On-Call all areas, Overview, Overview "inactive", Team): the
         element carries the note id (and, in "all areas", its own scope); a press requests ``LegacyNote?type=B&id=&scope=`` with the right scope -> 200 +
         ``Cache-Control: no-store``; the popover shows the subject, the text (hostile markup as TEXT), the author and the time, titled "Legacy note"; no
         other editor / panel opens next to it; a chip's own x deletes without opening it.
* ``C``  the four ways out (Escape, close button, a press outside, a grid refresh - synthetic and a real in-place one) for a chip and a badge of every view:
         ``document.activeElement`` is the opener (``lastFocusReturn()`` only as an extra).
* ``D``  delete parity per persona (Employee, Lead, BRDirector, Assigner, a switched GroupUser / Mil member, a Director of
         another desk on Team): the chip x, the popover Delete and ``canDelete`` are offered exactly when the real ``DeleteTextEntry`` allows it (the verdict
         is probed on a twin note) and never answer 403 after an offered action.
* ``E``  delete from a badge: confirmation step, toast, the note is gone, the focus after the refresh; a failed delete; a double click on the confirming
         Delete over other chips; the Enter key held on the confirm.
* ``F``  non-live holders: On-Call and By Shift with an active Draft (a staged-only holder's note is plain text, By Person opens the same note), a note
         under a deactivated tab (readable, read-only).
* ``G``  security probes through the browser session: ``onduty:all`` 400, an edited ``data-legacy-scope`` 404 like an unknown id, a viewer of one area, another
         molecule / desk / Project 404 (never 403), anonymous 401.
* ``H``  legacy look: the BOX of the chip and the badge unchanged against the switch OFF (the colours and the name's dashed underline are the intended
         change), in light, dark and RTL; UI-02-FX2 AF-4: the chip has no border on any side, ON and OFF; contrast, axe on the popover and a cell, English and
         Hebrew, 1440 and 412 px; touch emulation (a read-only cell's sheet opens without an x; UI-05: the sheet's "Details" entry opens the popover).
* ``I``  the served minified script holds the new code's string literals.

Fixtures: every note is created through the app (``POST /Api/Calendar/QuickAddTextEntry``), a live assignment through ``AssignEmployee``, a duty through
``QuickAddOnDuty``, a Draft through ``EnterDraft`` + the staging handlers.  Raw ``db.fixture_write`` only where the product has no path: the note on a
deactivated person (the app refuses to write one), the deactivated tab, and the labelled deletes of the cleanup.  Everything the run creates is removed
again; the digest of the tables it can write (``TABLES``) is the same before and after.

Run: ``run_e2e.py [--lane N] --only "leg03*" [--arg compare=<evidence json of the other build>] [--arg cases=A,B]`` (opt-in; ``cases`` is for development:
a run that names cases is not a verdict: it is tagged ``partial`` and FAILS).  Messages hold ASCII only (the console is not UTF-8).

Fix round 1 (GREEN build e67e360): review-LEG-03-B I-1 (F1's live-holder control asserted), I-2 (the shown time against the DB ``CreatedAt``), I-3 (the By
Shift / On-Call badge delete as the desk's Lead), I-4 (``retry_report``), M-1 (same 404 = body + content type + cache-control), M-2 (G4's before-move
control), M-3, M-4; case H asserts UI-02-FX2 AF-4 with the pre-fix border style injected as its negative control; the touch case follows UI-05.
"""
import hashlib
import json
import os
import re
import subprocess
import time
import urllib.parse

import common
import db
import evt_details_kit as K
import scn
import ui
from playwright.sync_api import TimeoutError as PlaywrightTimeout

from probe_kit import Section as _Section
from probe_kit import check, preferred_language, restore_preferred_language, set_culture


def trace(msg):
    """Development aid: ``LEG03_TRACE=<file>`` appends a timestamped line per step (where a run that stops answering is stuck)."""
    path = os.environ.get("LEG03_TRACE")
    if path:
        with open(path, "a", encoding="utf-8") as f:
            f.write(time.strftime("%H:%M:%S ") + msg + "\n")


class Section(_Section):
    """``probe_kit.Section`` that also records an AttributeError / IndexError / OSError of a check (a RED build lacks the markup the check reads):
    the run continues and lists everything that is wrong.  A harness refusal (ConfigError) and a Skip / Inconclusive still abort."""

    def __enter__(self):
        trace(f"section {self.name}")
        return super().__enter__()

    def __exit__(self, et, ev, tb):
        if et is not None and issubclass(et, Exception) and not issubclass(et, (common.ConfigError, common.Skip, common.Inconclusive)):
            first = " | ".join(l.strip() for l in str(ev).splitlines()[:20] if l.strip())[:1800]
            self.problems.append(f"{self.name}: section stopped by {et.__name__}: {first}")
            return True
        return super().__exit__(et, ev, tb)


TAGS = ("leg-03", "legacy-notes", "person-notes", "details", "annotations", "axe")
DEFAULT = False

FLAG = "FF_CALENDAR_ANNOTATIONS"
REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
ENDPOINT = "/Api/Calendar/Annotations/LegacyNote"
SCRIPT = "/js/calendar-assignment-details.js"
SCRIPT_LITERALS = (ENDPOINT, "data-legacy-note", "data-legacy-id", "assignment-details__confirm")      # string literals the minifier keeps
CASES = ("setup", "A", "B", "C", "D", "E", "F", "G", "H", "I")
# the tables the run can write (digest before / after must be equal): notes, live assignments + their instances, duties, the deactivated tab, the Drafts
TABLES = ["CalendarTextEntries", "ShiftAssignments", "ShiftInstances", "OnDuties", "ShiftTabs", "DraftSessions", "DraftCells", "DraftDutyCells",
          "DraftChoreCells", "CalendarDayNotes", "CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions",
          "DraftAnnotationChanges", "Chores", "Projects", "Areas", "Molecules"]
FLOOR_TABLES = ("CalendarTextEntries", "ShiftAssignments", "ShiftInstances", "OnDuties", "ShiftTabs", "DraftSessions", "DraftCells", "DraftDutyCells")
AA = 4.5
HOSTILE = "<img src=x onerror=\"window.__qaLeg03=1\"> <b>b</b> & \"dq\" 'sq' &amp; <script>window.__qaLeg03=2</script>"
TOAST_JS = r"""() => Array.from(document.querySelectorAll('.toast')).map(t => ({ cls: t.className, text: (t.textContent || '').trim().replace(/\s+/g, ' ') }))"""


# ------------------------------------------------------------------------------------------------------ page scripts
ITEMS_JS = r"""() => Array.from(document.querySelectorAll('[data-legacy-note]')).map(e => {
  const g = e.closest('.excel-calendar'), cell = e.closest('.excel-calendar__cell'), rm = e.querySelector('.excel-calendar__remove-btn');
  return { id: e.getAttribute('data-legacy-id'), kind: e.getAttribute('data-legacy-note'), tag: e.tagName.toLowerCase(), cls: e.className, own: e.getAttribute('data-legacy-scope'),
           row: cell ? cell.getAttribute('data-row-id') : null, date: cell ? cell.getAttribute('data-date') : null, removable: e.getAttribute('data-removable'),
           x: !!rm, role: e.getAttribute('data-role-color'), text: (e.textContent || '').replace(/\s+/g, ' ').trim(), gridScope: g ? g.getAttribute('data-legacy-note-scope') : null }; })"""

PLAIN_BADGES_JS = r"""() => Array.from(document.querySelectorAll('.excel-calendar__text-entry:not([data-legacy-note])')).map(e => {
  const cell = e.closest('.excel-calendar__cell');
  return { row: cell ? cell.getAttribute('data-row-id') : null, date: cell ? cell.getAttribute('data-date') : null, text: (e.textContent || '').replace(/\s+/g, ' ').trim(),
           attrs: Array.from(e.attributes).map(a => a.name).filter(n => n.startsWith('data-legacy')) }; })"""

FACTS_JS = r"""() => { const g = document.querySelector('.excel-calendar');
  return { lang: document.documentElement.lang, dir: document.documentElement.dir, grid: !!g, legacyScope: g ? g.getAttribute('data-legacy-note-scope') : null,
           annScope: g ? g.getAttribute('data-annotation-scope') : null, enabled: g ? g.hasAttribute('data-annotations-enabled') : false,
           legacyAttrs: document.querySelectorAll('[data-legacy-note], [data-legacy-id], [data-legacy-scope], [data-legacy-note-scope]').length,
           detailsObject: typeof window.CalendarAssignmentDetails, popovers: document.querySelectorAll('.assignment-details').length,
           scripts: Array.from(document.scripts).map(s => s.src).filter(s => /calendar-assignment-details/.test(s)).length,
           chips: document.querySelectorAll('.excel-calendar__assignment[data-entry-type="text"]').length, badges: document.querySelectorAll('.excel-calendar__text-entry').length,
           qa: window.__qaLeg03 === undefined ? null : window.__qaLeg03, draft: window.__draftSessionId || null }; }"""

LEGPOP_JS = r"""() => { const p = document.querySelector('.assignment-details'); if (!p) return null;
  const it = p.querySelector('.assignment-details__item'), q = (s) => it ? it.querySelector(s) : null, tx = (e) => e ? e.textContent : null;
  const r = p.getBoundingClientRect(), note = q('.assignment-details__note-text');
  return { count: document.querySelectorAll('.assignment-details').length, label: p.getAttribute('aria-label'), role: p.getAttribute('role'), modal: p.getAttribute('aria-modal'),
    kind: tx(p.querySelector('.assignment-details__header .assignment-details__kind')), closeLabel: (p.querySelector('.assignment-details__close') || { getAttribute: () => null }).getAttribute('aria-label'),
    items: p.querySelectorAll('.assignment-details__item').length, title: tx(q('.assignment-details__title')), date: tx(q('dd')), dateLabel: tx(q('dt')),
    noteLabel: tx(q('.assignment-details__note-label')), note: tx(note), noteDir: note ? note.getAttribute('dir') : null, noteHtml: note ? note.innerHTML : null,
    authors: Array.from(p.querySelectorAll('.assignment-details__author')).map(e => e.textContent),
    buttons: Array.from(p.querySelectorAll('button')).map(b => ({ cls: b.className, text: b.textContent.trim() })),
    del: Array.from(p.querySelectorAll('.assignment-details__actions .assignment-details__button--danger')).map(b => b.textContent.trim()),
    confirm: tx(p.querySelector('.assignment-details__confirm')), status: tx(p.querySelector('.assignment-details__status')), statusError: !!p.querySelector('.assignment-details__status--error'),
    kids: p.querySelectorAll('.assignment-details__note-text *').length, foreign: p.querySelectorAll('img, script, iframe, svg, a').length, inputs: p.querySelectorAll('input, select, textarea').length,
    rect: { l: r.left, r: r.right, t: r.top, b: r.bottom, w: r.width, h: r.height }, vw: document.documentElement.clientWidth, vh: document.documentElement.clientHeight,
    focusInside: p.contains(document.activeElement), docOverflowX: document.documentElement.scrollWidth > document.documentElement.clientWidth, docScrollW: document.documentElement.scrollWidth }; }"""

# what is open on the page besides the details popover: a descriptor list that must be the same before and after a press
OTHER_OPEN_JS = r"""() => {
  const vis = (e) => { const r = e.getBoundingClientRect(), cs = getComputedStyle(e); return r.width > 0 && r.height > 0 && cs.visibility !== 'hidden' && cs.display !== 'none'; };
  const sel = '.is-open, [aria-expanded="true"], dialog[open], [role="dialog"], [role="alertdialog"], textarea, input.quick-entry-input, .excel-calendar__trainee-picker, .bottom-sheet, [class*="bottom-sheet"], [class*="cal-annot-editor"]';
  return Array.from(document.querySelectorAll(sel)).filter(e => !e.closest('.assignment-details') && vis(e)).map(e => e.tagName.toLowerCase() + '.' + String(e.className).slice(0, 60) + (e.id ? '#' + e.id : ''));
}"""

# the point of an element (a note chip / badge) where a real pointer presses its BODY: never a control
PICK_JS = r"""(sel) => {
  const el = document.querySelector(sel); if (!el) return null;
  const ok = (h) => !!h && el.contains(h) && !h.closest('button, a, input, select, textarea, [role="button"]');
  const r = el.getBoundingClientRect(), name = el.querySelector('.excel-calendar__assignment-name'), nr = name ? name.getBoundingClientRect() : null, tries = [];
  if (nr && nr.width >= 8) tries.push(['name', nr.left + nr.width / 2, nr.top + nr.height / 2]);
  for (const dx of [10, 24, r.width / 2, r.width - 24, r.width - 10]) tries.push(['body', r.left + Math.max(2, Math.min(dx, r.width - 2)), r.top + Math.min(Math.max(r.height / 2, 3), r.height - 1)]);
  for (const [kind, x, y] of tries) { const h = document.elementFromPoint(x, y); if (ok(h)) return { kind, x, y, hit: String(h.className || '').slice(0, 60), w: Math.round(r.width), hh: Math.round(r.height) }; }
  return { kind: 'none', w: Math.round(r.width), hh: Math.round(r.height) }; }"""

FOCUS_JS = r"""(nid) => { const a = document.activeElement, el = document.querySelector('[data-legacy-note][data-legacy-id="' + nid + '"]');
  const desc = (e) => e ? (e.tagName.toLowerCase() + '.' + String(e.className || '').slice(0, 50) + (e.id ? '#' + e.id : '')) : null;
  const cell = el ? el.closest('.excel-calendar__cell') : null, g = document.querySelector('.excel-calendar'), api = window.CalendarAssignmentDetails;
  return { onOpener: !!el && a === el, openerFound: !!el, active: desc(a), tabindex: el ? el.getAttribute('tabindex') : null, onCell: !!cell && a === cell, onGrid: !!g && a === g,
           onBody: a === document.body, last: api && api.lastFocusReturn ? api.lastFocusReturn() : 'no-api' }; }"""

FOCUS_CELL_JS = r"""([row, date]) => { const a = document.activeElement, g = document.querySelector('.excel-calendar'), api = window.CalendarAssignmentDetails,
  cell = document.querySelector('.excel-calendar__cell[data-row-id="' + CSS.escape(row) + '"][data-date="' + date + '"]');
  const d = (e) => e ? e.tagName.toLowerCase() + '.' + String(e.className || '').slice(0, 50) : null;
  return { cellThere: !!cell, onCell: !!cell && a === cell, onGrid: !!g && a === g, onBody: a === document.body, active: d(a), last: api && api.lastFocusReturn ? api.lastFocusReturn() : 'no-api' }; }"""

COLOR_JS = r"""
const parseColor = (s) => { const m = (s || '').match(/rgba?\(([^)]+)\)/); if (!m) return null; const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number);
  return [p[0], p[1], p[2], p.length > 3 ? p[3] : 1]; };
const effBg = (el) => { const layers = []; for (let e = el; e; e = e.parentElement) { const c = parseColor(getComputedStyle(e).backgroundColor);
    if (c && c[3] > 0) { layers.push(c); if (c[3] >= 1) break; } }
  let base = [255, 255, 255]; for (let i = layers.length - 1; i >= 0; i--) { const c = layers[i]; base = [0, 1, 2].map(k => c[k] * c[3] + base[k] * (1 - c[3])); } return base; };
const fgOf = (el, bg) => { const c = parseColor(getComputedStyle(el).color) || [0, 0, 0, 1]; return [0, 1, 2].map(k => c[k] * c[3] + bg[k] * (1 - c[3])); };
const pair = (el) => { if (!el) return null; const bg = effBg(el); return { fg: fgOf(el, bg), bg: bg }; };
"""

UNCOVER_JS = r"""(sel) => { const el = document.querySelector(sel); if (!el) return null;
  const head = document.querySelector('.excel-calendar__header'), g = document.querySelector('.excel-calendar');
  for (let i = 0; i < 4; i++) { el.scrollIntoView({ block: 'center', inline: 'nearest' });
    const r = el.getBoundingClientRect(), hb = head ? head.getBoundingClientRect().bottom : 0, over = hb + 14 - r.top;
    if (over > 0) { if (g && g.scrollHeight > g.clientHeight) g.scrollTop -= over; window.scrollBy(0, -over); } else break; }
  const r = el.getBoundingClientRect(); return { top: r.top, left: r.left, w: r.width, h: r.height }; }"""

UNDER_JS = r"""([x, y]) => Array.from(document.elementsFromPoint(x, y)).filter(e => !e.closest('.assignment-details')).slice(0, 5).map(e => {
  const c = e.closest('[data-legacy-note]'); return { tag: e.tagName.toLowerCase(), cls: String(e.className || '').slice(0, 60), legacy: !!c, x: e.classList.contains('excel-calendar__remove-btn'),
    nid: c ? c.getAttribute('data-legacy-id') : null }; })"""

LOOK_JS = "(sel) => {" + COLOR_JS + r"""
  const e = document.querySelector(sel); if (!e) return null; const cs = getComputedStyle(e), r = e.getBoundingClientRect(), num = (v) => Math.round(parseFloat(v) * 100) / 100;
  const bg = effBg(e), fg = fgOf(e, bg);
  return { w: Math.round(r.width * 100) / 100, h: Math.round(r.height * 100) / 100, mt: num(cs.marginTop), mr: num(cs.marginRight), mb: num(cs.marginBottom), ml: num(cs.marginLeft),
           pt: num(cs.paddingTop), pr: num(cs.paddingRight), pb: num(cs.paddingBottom), pl: num(cs.paddingLeft), bw: [cs.borderTopWidth, cs.borderRightWidth, cs.borderBottomWidth, cs.borderLeftWidth].join(' '),
           bs: [cs.borderTopStyle, cs.borderRightStyle, cs.borderBottomStyle, cs.borderLeftStyle].join(' '), fs: cs.fontSize + '/' + cs.fontWeight, fst: cs.fontStyle, td: cs.textDecorationLine + ' ' + cs.textDecorationStyle, ff: cs.fontFamily.slice(0, 40),
           disp: cs.display, pos: cs.position, dir: cs.direction, radius: cs.borderRadius, fg: fg.map(Math.round), bg: bg.map(Math.round),
           nameTd: (() => { const n = e.querySelector('.excel-calendar__assignment-name'); if (!n) return null; const c = getComputedStyle(n); return c.textDecorationLine + ' ' + c.textDecorationStyle; })() }; }"""

RAWPOST_JS = r"""async ([url, body]) => { const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
  credentials: 'same-origin', body: JSON.stringify(body) }); const text = await r.text(); let j = null; try { j = JSON.parse(text); } catch (e) { }
  return { status: r.status, json: j, text: text.slice(0, 300) }; }"""

CONFIRM_JS = r"""() => { const p = document.querySelector('.assignment-details'); if (!p) return null; const c = p.querySelector('.assignment-details__confirm'), a = document.activeElement;
  return { text: c ? c.textContent : null, role: c ? c.getAttribute('role') : null, buttons: Array.from(p.querySelectorAll('.assignment-details__actions button')).map(b => b.textContent.trim()),
           active: a ? (a.tagName.toLowerCase() + ':' + (a.textContent || '').trim().slice(0, 24)) : null, activeText: a ? (a.textContent || '').trim() : null, activeInside: p.contains(a) }; }"""

MARKERS_JS = r"""() => ({ grid: !!document.querySelector('.excel-calendar'), legacy: document.querySelectorAll('[data-legacy-note], [data-legacy-id], [data-legacy-scope], [data-legacy-note-scope]').length,
  enabled: !!document.querySelector('[data-annotations-enabled]'), html: (document.querySelector('.excel-calendar') || document.querySelector('main') || document.body).outerHTML })"""

DESK_JS = """async ([cid, ret]) => { const h = { 'Content-Type': 'application/x-www-form-urlencoded', 'X-Requested-With': 'XMLHttpRequest' };
  const tok = document.querySelector('input[name="__RequestVerificationToken"]'); if (tok) h['RequestVerificationToken'] = tok.value;
  const r = await fetch('/Api/SelectMemberCompany', { method: 'POST', headers: h, credentials: 'same-origin', redirect: 'manual', body: 'companyId=' + cid + '&returnUrl=' + encodeURIComponent(ret) });
  return { status: r.status, type: r.type }; }"""


# ------------------------------------------------------------------------------------------------------ small helpers
def lum(rgb):
    def chan(v):
        v = v / 255.0
        return v / 12.92 if v <= 0.03928 else ((v + 0.055) / 1.055) ** 2.4
    r, g, b = (chan(x) for x in rgb[:3])
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def ratio(pair):
    if not pair:
        return None
    a, b = lum(pair["fg"]), lum(pair["bg"])
    hi, lo = max(a, b), min(a, b)
    return round((hi + 0.05) / (lo + 0.05), 2)


def sha(text):
    return hashlib.sha1(text.encode("utf-8", "replace")).hexdigest()[:16]


def err1(ex):
    return f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"


def seed_password(email):
    """The password the project's own dev seed (``Data/TestDataSeeder.cs`` of THIS checkout) gives a seeded Test Company account: read from the seed, not written here."""
    path = os.path.join(common.WORKTREE_DIR, "Data", "TestDataSeeder.cs")
    with open(path, "r", encoding="utf-8") as f:
        m = re.search(r'CreateTestUser\(\s*"' + re.escape(email) + r'"\s*,\s*"([^"]+)"', f.read())
    if not m:
        raise common.ConfigError(f"{path} holds no CreateTestUser(\"{email}\", ...) - the 'all areas' view cannot be reached")
    common.register_secret(m.group(1))
    return m.group(1)


def identity():
    """Who ran: the sha256 of THIS file and the HEAD of the harness checkout, so that a green run is provable as one of the final code
    (``summary.json`` only names the app build).  ``harnessDirty`` = a tracked file differs from HEAD."""
    out = {"testFile": os.path.basename(__file__)}
    with open(__file__, "rb") as f:
        out["testSha256"] = hashlib.sha256(f.read()).hexdigest()
    try:
        head = subprocess.run(["git", "-C", REPO, "rev-parse", "HEAD"], capture_output=True, text=True, timeout=30)
        dirty = subprocess.run(["git", "-C", REPO, "status", "--porcelain", "--untracked-files=no"], capture_output=True, text=True, timeout=30)
        out["harnessHead"] = head.stdout.strip() or None
        out["harnessDirty"] = bool(dirty.stdout.strip()) if dirty.returncode == 0 else None
    except (OSError, subprocess.SubprocessError) as ex:
        out["harnessHead"] = None
        out["harnessIdentityError"] = err1(ex)
    return out


# ------------------------------------------------------------------------------------------------------ the run
class Run(K.DetailsRun):
    """The plumbing of the two assignment-details tests (personas' pages, the switch, evidence) with the LEG-03 endpoint, fixtures and cases."""

    def __init__(self, ctx):
        super().__init__(ctx, "leg03", "leg03")
        self.w = db.clean_window(weeks=2)
        self.start = self.w.d(0)
        i = self.ids
        self.d = {f"d{n}": self.w.d(n) for n in range(0, 7)}
        self.S1, self.S2, self.E = i.subject, i.subject2, i.employee                      # two Alhut colleagues of desk 1, the note-only employee
        self.D = db.user_id("deactivated@test")                                           # a deactivated person of desk 1
        self.H = i.other_molecule_user                                                    # a person of another molecule (desk 6)
        self.uid = {a: db.user_id(a) for a in ("moladmin_oren", "moladmin_ella", "emp_tz_alhut", "mgr_alhut_tz", "kabar_tzafona", "kabar_hir", "assigner_oren",
                                               "group1", "mil1", "owner2")}
        absent = [k for k, v in {"deactivated@test": self.D, **self.uid}.items() if v is None]
        if absent:
            raise RuntimeError(f"the snapshot lacks the personas {absent}")
        self.problems = {c: [] for c in CASES}
        self.ev = self.evidence
        self.ev.update({"lane": common.LANE, "cases": {}, "fixtures": {}, "offBaseline": {}, "on": {}, "delete": {}, "closing": {}, "security": {}, "look": {},
                        "cleanup": {}})
        self.ev["window"] = self.w.record()
        self.en = {k: K.resx(k, "en-US") for k in self.resx_keys()}
        self.he = {k: K.resx(k, "he-IL") for k in self.resx_keys()}
        self.notes, self.note_info = {}, {}           # name -> note id, id -> {user, date, author, text}
        self.assignments, self.duties, self.drafts = [], [], []
        self.floors = {}
        self.actors, self.contexts = {}, []
        self.page_errors = []
        self.qa_tab = None
        self.qa = None
        self.owner_page = None

    @staticmethod
    def resx_keys():
        return ("Annotation_LegacyNote", "LegacyNote_WrittenBy", "LegacyNote_AddedOn", "LegacyNote_Delete", "LegacyNote_DeleteConfirm", "QuickEntry_TextDeleted",
                "Cancel", "Delete", "Note", "Date", "Close")

    # ---- evidence / bookkeeping ------------------------------------------------------------------------------------
    def note(self, what, **kw):
        self.ev["observations"].append({"what": what, **kw})

    def finding(self, text, **kw):
        self.ev["findings"].append({"text": text, **kw})

    # ---- request recording (the kit's hook watches the AssignmentDetails endpoint: this test watches LegacyNote) -------
    def hook(self, page, persona):
        page.add_init_script("(" + self.REFRESH_COUNTER_JS + ")()")
        page.on("pageerror", lambda e, p=persona: self.page_errors.append(f"{p}: {common.redact(str(e))[:200]}"))
        page.on("dialog", lambda d, p=persona: (self.dialogs.append(f"{p}: {d.type}: {common.redact(d.message)[:120]}"), d.dismiss()))
        page.on("request", lambda r, p=persona: self.requests.append((p, r.method, r.url.replace(ui.base(), ""))) if (ENDPOINT in r.url or r.method != "GET") else None)

    def details_requests_since(self, mark):
        return [r for r in self.requests[mark:] if ENDPOINT in r[2]]

    def delete_posts_since(self, mark):
        return [r for r in self.requests[mark:] if r[1] == "POST" and "/Api/Calendar/DeleteTextEntry" in r[2]]

    # ---- urls ------------------------------------------------------------------------------------------------------
    def view_url(self, key):
        i, s = self.ids, self.start
        return {"user": f"/Calendar/Shifts?Start={s}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0",
                "shift": f"/Calendar/Shifts?Start={s}&Mode=shift&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0",
                "shift_tab": f"/Calendar/Shifts?Start={s}&Mode=shift&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab={i.tab_geo}",
                "user_tab": f"/Calendar/Shifts?Start={s}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab={i.tab_geo}",
                "chores": f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}",
                "oncall": f"/Calendar/OnCall?AreaId={i.area}&Start={s}",
                "oncall_all": f"/Calendar/OnCall?AreaId=&Start={s}",
                "overview": f"/Calendar/Overview?Start={s}",
                "overview_inactive": f"/Calendar/Overview?Start={s}&UsersFilter=inactive",
                "team": f"/Calendar/Team?Start={s}&SelectedCompanyId={i.desk}&SelectedJobTypeId={i.jt}"}[key]

    def scope_of(self, key):
        i = self.ids
        return {"user": f"shifts:{i.mol}:{i.jt}", "shift": f"shifts:{i.mol}:{i.jt}", "shift_tab": f"shifts:{i.mol}:{i.jt}:tab{i.tab_geo}",
                "user_tab": f"shifts:{i.mol}:{i.jt}:tab{i.tab_geo}", "chores": f"chores:{i.mol}", "oncall": f"onduty:{i.area}", "oncall_all": "onduty:all",
                "overview": f"overview:{i.desk}", "overview_inactive": f"overview:{i.desk}", "team": f"overview:{i.desk}"}[key]

    # ---- pages -----------------------------------------------------------------------------------------------------
    def actor(self, persona):
        """A page of ``persona`` parked on the reload-free Shifts calendar, for API calls (a view page keeps its own state)."""
        if persona not in self.actors:
            context, page = self.ctx.login(persona)
            page.on("pageerror", lambda e, p=persona: self.page_errors.append(f"actor {p}: {common.redact(str(e))[:200]}"))
            page.on("dialog", lambda d, p=persona: (self.dialogs.append(f"actor {p}: {d.type}"), d.dismiss()))
            self.actors[persona] = page
        page = self.actors[persona]
        if ui.path_of(page.url) != ui.ACTOR_PAGE:
            ui.goto(page, self.view_url("user"))
        return page

    def api(self, persona, url, body, override=False):
        trace(f"api {persona} {url}")
        page = self.actor(persona)
        if override:
            return scn.post_override(page, url, body)
        return scn.brief(ui.api_post(page, url, body))

    def open_page(self, persona, key, page=None, expect_ok=True, url=None):
        """Navigate ``persona``'s view page to the view ``key``; -> (served html, facts).  ``expect_ok=False``: a persona without the page / grid gets ``facts['grid']`` False."""
        page = page or self.page(persona)
        trace(f"open_page {persona} {key} {url or ''}")
        resp = ui.goto(page, url or self.view_url(key), expect_ok=expect_ok)
        html = resp.text() if resp is not None and resp.status == 200 else ""
        try:
            page.wait_for_selector(".excel-calendar__cell", state="attached", timeout=30000 if expect_ok else 12000)
        except PlaywrightTimeout:
            if expect_ok:
                raise
        return html, page.evaluate(FACTS_JS)

    def items(self, page):
        return page.evaluate(ITEMS_JS)

    # ---- fixtures --------------------------------------------------------------------------------------------------
    # UI-05: the bottom sheet of a cell lists, under "Text and notes", one "Details: <name>" entry per chip that has details - a legacy type B note included
    ENTRY_JS = """(sel) => { const chip = document.querySelector(sel); const cell = chip && chip.closest('.excel-calendar__cell'); if (!cell) return null;
        const chips = Array.from(cell.querySelectorAll('.excel-calendar__assignment[data-details-type], [data-legacy-note="B"]')); const idx = chips.indexOf(chip);
        const all = Array.from(document.querySelectorAll('.bottom-sheet--open .cal-access-sheet [data-cal-access]')).map(b => ({ action: b.getAttribute('data-cal-access'), text: b.textContent.trim(), h: Math.round(b.getBoundingClientRect().height) }));
        const b = document.querySelector('.bottom-sheet--open .cal-access-sheet [data-cal-access="details"][data-cal-access-index="' + idx + '"]'); const r = b ? b.getBoundingClientRect() : null;
        return { index: idx, chipsWithDetails: chips.length, entries: all, entry: b ? { text: b.textContent.trim(), x: r.left + r.width / 2, y: r.top + r.height / 2, h: r.height } : null }; }"""

    def tap_sheet_details(self, P, tag, page, selector, nid):
        """UI-05 on touch (replaces "the details popover on touch is the documented limit"): a tap on the legacy chip opens the cell's bottom sheet, the sheet
        offers a "Details" entry for THAT chip, and a tap on it closes the sheet and opens the read-only legacy popover with exactly one LegacyNote request
        for the note.  The popover is closed again.  -> the record."""
        self.wait_sheet_gone(page, "before the details tap")        # the sheet of the tap before (tap_sheet) animates out for 300 ms
        self.grid_quiet(page, 700)
        try:
            pick = self.aim(page, selector)
        except AssertionError:
            cover = page.evaluate("""(sel) => { const el = document.querySelector(sel); if (!el) return null; const r = el.getBoundingClientRect();
                return { rect: [r.left, r.top, r.width, r.height].map(Math.round), vw: innerWidth, vh: innerHeight, covers: Array.from(document.elementsFromPoint(r.left + r.width / 2, r.top + r.height / 2)).slice(0, 4).map(e => e.tagName.toLowerCase() + '.' + String(e.className || '').slice(0, 50)) }; }""", selector)
            self.ev["look"].setdefault("touchAimFailure", {})[tag] = cover
            raise AssertionError(f"{tag}: the chip cannot be pressed on the phone after the sheet was closed: {cover}")
        mark = len(self.requests)
        page.touchscreen.tap(pick["x"], pick["y"])
        rec = {"sheet": False}
        try:
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=5000)
            rec["sheet"] = True
        except PlaywrightTimeout:
            pass
        if not check(P, rec["sheet"], f"{tag}: tapping the legacy chip opened no bottom sheet"):
            return rec
        try:
            page.wait_for_function("() => document.getAnimations().length === 0", timeout=3000)
        except PlaywrightTimeout:
            pass
        info = page.evaluate(self.ENTRY_JS, selector)
        rec.update({"entries": (info or {}).get("entries"), "index": (info or {}).get("index"), "entry": (info or {}).get("entry"), "requestsBeforeEntry": len(self.details_requests_since(mark))})
        check(P, rec["requestsBeforeEntry"] == 0 and not self.popover_open(page), f"{tag}: the tap on the chip itself already asked for / opened the details (the sheet is what a tap opens)")
        if not check(P, info is not None and info["entry"] is not None, f"{tag}: UI-05 - the sheet offers no 'Details' entry for the legacy note {nid} (entries {(info or {}).get('entries')})"):
            page.evaluate("() => { const b = document.querySelector('.bottom-sheet--open .bottom-sheet__close-btn'); if (b) b.click(); }")
            return rec
        check(P, info["entry"]["h"] >= 43.5, f"{tag}: UI-05 - the 'Details' entry is {info['entry']['h']}px high (want a 44 px target)")
        page.touchscreen.tap(info["entry"]["x"], info["entry"]["y"])
        opened = ui.observe(page, "() => !!document.querySelector('.assignment-details')", ms=6000)
        ui.observe(page, "() => !document.querySelector('.bottom-sheet--open')", ms=3000)
        reqs = self.details_requests_since(mark)
        rec.update({"popover": opened, "sheetStillOpen": page.evaluate("() => !!document.querySelector('.bottom-sheet--open')"), "legacyGets": [r[2] for r in reqs]})
        check(P, opened and not rec["sheetStillOpen"], f"{tag}: UI-05 - a tap on the sheet's 'Details' entry must close the sheet and open the legacy popover: {rec}")
        check(P, len(reqs) == 1 and f"id={nid}&" in reqs[0][2] + "&" and "type=B" in reqs[0][2], f"{tag}: UI-05 - the entry must ask for exactly this note (type=B&id={nid}) once: {rec['legacyGets']}")
        if opened:
            pop = page.evaluate("() => { const p = document.querySelector('.assignment-details'); return { text: p.textContent, inputs: p.querySelectorAll('input, textarea, select').length }; }")
            rec["popoverHasNote"] = self.note_info[nid]["text"] in pop["text"]
            check(P, rec["popoverHasNote"] and pop["inputs"] == 0, f"{tag}: the popover opened from the sheet does not show the note read-only (text there {rec['popoverHasNote']}, inputs {pop['inputs']})")
            page.keyboard.press("Escape")
            ui.observe(page, "() => !document.querySelector('.assignment-details')", ms=3000)
        return rec

    def add_note(self, name, author, user_id, date, text=None, hostile=False):
        body = f"{self.label} {name}" + (f" {text}" if text else "") + (f" {HOSTILE}" if hostile else "")
        assert len(body) <= 200, f"note text of '{name}' is {len(body)} characters (the endpoint's limit is 200)"
        for attempt in range(6):
            res = self.api(author, "/Api/Calendar/QuickAddTextEntry", {"userId": user_id, "date": date, "text": body})
            if res["status"] != 429:
                break
            retry = ((res.get("json") or {}).get("error") or {}).get("details", {}).get("retryAfterSeconds") or 1
            self.ev["observations"].append({"what": "rate-limited", "name": name, "retryAfterSeconds": retry})
            time.sleep(min(float(retry), 5.0) + 0.3)
        nid = (res.get("json") or {}).get("textEntryId")
        if res["status"] == 400 and (res.get("json") or {}).get("error") == "LEGACY_WRITE_DISABLED":
            # CH-01 / MIG-04: with the switch ON the app writes no new type B note (400 LEGACY_WRITE_DISABLED).  A note that must exist while the switch is ON
            # is what an earlier build or the migration left there: a labelled insert with the same author and text, recorded in the evidence
            self.ev["observations"].append({"what": "legacy-write-disabled-insert", "name": name, "author": author})
            return self.insert_note(name, user_id, date, self.uid[author], body=body)
        if res["status"] != 200 or not nid:
            raise AssertionError(f"QuickAddTextEntry '{name}' as {author} for user {user_id} answered {res}")
        self.notes[name] = nid
        self.note_info[nid] = {"name": name, "user": user_id, "date": date, "author": author, "text": body}
        return nid

    def add_inactive_note(self, name, date):
        """The app refuses to write a note on a deactivated person (403, outside the accessible scope): a labelled insert, as the note an earlier
        build or an import left there."""
        text = f"{self.label} {name} on a deactivated person"
        now = "2026-12-12 00:00:00"
        rc, nid = db.fixture_write(
            "INSERT INTO CalendarTextEntries (UserId, Date, Text, CompanyId, CreatedByUserId, CreatedAt, EntryType, UpdatedAt) VALUES (?, ?, ?, ?, ?, ?, 0, NULL)",
            (self.D, date, text, self.ids.desk, self.uid["moladmin_oren"], now), label=self.label)
        self.notes[name] = nid
        self.note_info[nid] = {"name": name, "user": self.D, "date": date, "author": "moladmin_oren", "text": text}
        return nid

    def assign(self, user_id, date, shift_type):
        res = self.api("moladmin_oren", "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": shift_type, "date": date, "userId": user_id}, override=True)
        aid = (res.get("json") or {}).get("assignmentId")
        if res["status"] != 200 or not aid:
            raise AssertionError(f"AssignEmployee {user_id} {date}: {res}")
        self.assignments.append(aid)
        return aid

    def duty(self, user_id, date):
        res = self.api("moladmin_oren", "/Api/Calendar/QuickAddOnDuty", {"date": date, "assigneeId": user_id, "onDutyType": 0}, override=True)
        did = (res.get("json") or {}).get("onDutyId")
        if res["status"] != 200 or not did:
            raise AssertionError(f"QuickAddOnDuty {user_id} {date}: {res}")
        self.duties.append(did)
        return did

    def make_fixtures(self):
        i, d = self.ids, self.d
        self.floors = {t: db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {t}") or 0 for t in FLOOR_TABLES}
        self.ev["floors"] = dict(self.floors)
        # S1 d1: the note every view opens (hostile markup), with a live assignment (By Shift badge, Geo tab) and a duty (On-Call badge) the same day
        self.add_note("main", "moladmin_oren", self.S1, d["d1"], hostile=True)
        self.assign(self.S1, d["d1"], i.st_morning)
        self.duty(self.S1, d["d1"])
        # S2 d2: the notes whose own x is pressed (By Person, Chores)
        self.add_note("x_user", "moladmin_oren", self.S2, d["d2"], "x of the By Person chip")
        self.add_note("x_chores", "moladmin_oren", self.S2, d["d2"], "x of the Chores chip")
        # the deactivated person (Overview "inactive")
        self.add_inactive_note("inactive", d["d4"])
        self.ev["fixtures"] = {"notes": dict(self.notes), "assignments": list(self.assignments), "duties": list(self.duties), "label": self.label}

    # ---- the views of the cases ------------------------------------------------------------------------------------
    def targets(self):
        """One entry per view the note ``main`` (or ``inactive``) is pressed on: ``kind`` chip | badge, the cell, the scope the request must carry."""
        i, d = self.ids, self.d
        S1 = f"user-{self.S1}"
        T = [dict(key="user", view="user", persona="moladmin_oren", kind="chip", note="main", row=S1, date=d["d1"], x_note="x_user", x_row=f"user-{self.S2}", x_date=d["d2"]),
             dict(key="shift", view="shift", persona="moladmin_oren", kind="badge", note="main", row=f"shift-{i.st_morning}", date=d["d1"]),
             dict(key="shift_tab", view="shift_tab", persona="moladmin_oren", kind="badge", note="main", row=f"shift-{i.st_morning}", date=d["d1"]),
             dict(key="chores", view="chores", persona="moladmin_oren", kind="chip", note="main", row=S1, date=d["d1"], x_note="x_chores", x_row=f"user-{self.S2}", x_date=d["d2"]),
             dict(key="oncall", view="oncall", persona="moladmin_oren", kind="badge", note="main", row="dutytype-0", date=d["d1"]),
             dict(key="oncall_all", view="oncall_all", persona="owner_all", kind="badge", note="main", row="dutytype-0", date=d["d1"], own=f"onduty:{i.area}"),
             dict(key="overview", view="overview", persona="moladmin_oren", kind="badge", note="main", row=S1, date=d["d1"]),
             dict(key="overview_inactive", view="overview_inactive", persona="moladmin_oren", kind="badge", note="inactive", row=f"user-{self.D}", date=d["d4"]),
             dict(key="team", view="team", persona="moladmin_oren", kind="badge", note="main", row=S1, date=d["d1"])]
        for t in T:
            t["scope"] = self.scope_of(t["view"])
        return T

    def view_page(self, persona):
        """The persona's view page; ``owner_all`` is the Test Company owner with a selected desk (the only way to the On-Call "all areas" view, see ``targets``)."""
        if persona != "owner_all":
            return self.page(persona)
        if persona not in self.pages:
            email = "owner@test.com"
            context = self.ctx.new_context()
            self.contexts.append(context)
            page = ui.login(context, email, password=seed_password(email))
            context.add_cookies([{"name": "owner_selected_company", "value": str(self.ids.desk), "url": ui.base()}])
            self.hook(page, persona)
            self.pages[persona] = page
        return self.pages[persona]

    def sel(self, nid):
        return f'[data-legacy-note][data-legacy-id="{nid}"]'

    def item(self, page, nid):
        return next((x for x in self.items(page) if x["id"] == str(nid)), None)

    # ---- pressing a note -------------------------------------------------------------------------------------------
    def aim(self, page, selector):
        """Scroll the element to the middle of the viewport, bring a real pointer over it (the hover-revealed controls take their room), pick a point of its body."""
        loc = page.locator(selector).first
        if not loc.count():
            raise K.ChipReplaced(f"{selector} is not in the page")
        loc.evaluate("e => e.scrollIntoView({ block: 'center', inline: 'nearest' })")
        box = loc.bounding_box()
        if box is None:
            raise K.ChipReplaced(f"{selector} has no box")
        page.mouse.move(box["x"] + min(10, box["width"] / 2), box["y"] + min(12, box["height"] / 2))
        self.settle_frames(page)
        pick = page.evaluate(PICK_JS, selector)
        if pick is None or pick["kind"] == "none":
            cover = page.evaluate("""(sel) => { const el = document.querySelector(sel); if (!el) return null; const r = el.getBoundingClientRect();
                const at = (x, y) => Array.from(document.elementsFromPoint(x, y)).slice(0, 4).map(e => e.tagName.toLowerCase() + '.' + String(e.className || '').slice(0, 50));
                return { rect: [r.left, r.top, r.width, r.height].map(Math.round), vw: innerWidth, vh: innerHeight, sheetOpen: !!document.querySelector('.bottom-sheet--open'),
                         popover: !!document.querySelector('.assignment-details'), centre: at(r.left + r.width / 2, r.top + r.height / 2), left: at(r.left + 10, r.top + r.height / 2) }; }""", selector)
            raise AssertionError(f"no point of {selector} can be pressed: {pick}; what is there: {cover}")
        return pick

    def open_note(self, page, nid, tag):
        """A real press on the BODY of note ``nid`` (chip or badge); waits for the LegacyNote answer and the popover.  A press that met an in-place grid refresh is
        repeated (counted; more than one repeat in a case fails it).  -> {url, status, cc, ct, json, pop, pick}."""
        selector = self.sel(nid)
        for attempt in (1, 2, 3):
            it = self.item(page, nid)
            if it is None:
                raise AssertionError(f"{tag}: note {nid} has no legacy element in the page")
            ui.reveal_row(page, it["row"])
            self.grid_quiet(page, 700)
            try:
                pick = self.aim(page, selector)
                with page.expect_response(lambda r: ENDPOINT in r.url, timeout=12000) as info:
                    page.mouse.click(pick["x"], pick["y"])
            except (K.ChipReplaced, PlaywrightTimeout) as ex:
                self.ev["observations"].append({"pressRetry": {"tag": tag, "nid": nid, "attempt": attempt, "why": err1(ex), "refreshes": page.evaluate("() => window.__qaRefreshes")}})
                if attempt == 3:
                    raise AssertionError(f"{tag}: the press on note {nid} never reached the note: {err1(ex)}") from ex
                self.count_retry()
                self.settle_frames(page)
                continue
            break
        resp = info.value
        page.wait_for_function("() => { const p = document.querySelector('.assignment-details'); return !!p && !!p.querySelector('.assignment-details__item, .assignment-details__status--error'); }")
        body = None
        if resp.status == 200:                       # Response.body()/text() of a 4xx fetch answer does not return here: the status is all that is read of those
            try:
                body = resp.json()
            except Exception:  # noqa: BLE001 - a non-JSON answer is a finding of the case that asks
                body = None
        return {"url": resp.url.replace(ui.base(), ""), "status": resp.status, "cc": resp.headers.get("cache-control"), "ct": resp.headers.get("content-type"),
                "json": body, "pop": page.evaluate(LEGPOP_JS), "pick": pick}

    def press_plain(self, page, selector, tag):
        """A real press on an element that must NOT open anything (switch off, a plain badge).  -> the request mark taken before the press."""
        ui.reveal_row(page, (page.locator(selector).first.evaluate("e => (e.closest('.excel-calendar__cell') || { getAttribute: () => null }).getAttribute('data-row-id')")))
        self.grid_quiet(page, 700)
        pick = self.aim(page, selector)
        mark = len(self.requests)
        page.mouse.click(pick["x"], pick["y"])
        return mark

    def close_popover(self, page, how):
        """Close the open popover one of the four ways (the grid refresh as the synthetic event and as a real in-place refresh)."""
        if how == "escape":
            page.keyboard.press("Escape")
        elif how == "button":
            page.locator(".assignment-details__close").click()
        elif how == "outside":
            blank = page.evaluate(K.BLANK_POINT_JS)
            if blank is None:
                raise AssertionError("the page has no point outside the content, the controls and the popover where a press takes no focus")
            page.mouse.click(blank["x"], blank["y"])
        elif how == "refresh-event":
            page.evaluate("() => document.dispatchEvent(new Event('calendar:grid-refreshed'))")
        elif how == "refresh-real":
            before = page.evaluate("() => window.__qaRefreshes")
            page.evaluate("() => window.triggerCalendarRefresh()")
            page.wait_for_function("(n) => window.__qaRefreshes > n", arg=before, timeout=15000)
        else:
            raise ValueError(how)
        self.wait_closed(page)
        if how == "outside":
            page.wait_for_function("() => !window.CalendarAssignmentDetails || window.CalendarAssignmentDetails.lastFocusReturn() !== null", timeout=5000)
        self.settle_frames(page)

    def focus_on_opener(self, P, tag, page, nid, want_last=("opener",)):
        """The focus contract after a close: ``document.activeElement`` IS the chip / badge that opened the popover (read from the page, two animation frames after the
        close) and stays there for a second; ``lastFocusReturn()`` only as an extra."""
        st = page.evaluate(FOCUS_JS, nid)
        if not check(P, st["openerFound"], f"{tag}: the note {nid} is not in the page after the close - the focus check has nothing to look at"):
            return st
        check(P, st["onOpener"], f"{tag}: after the close the focus is on {st['active']}, not on the note that opened the popover (body={st['onBody']})")
        # UI-05 (calendar-annotation-access.js): with the switch ON every chip / badge is a keyboard stop of its own (tabindex 0); the details module leaves an
        # element that has a tabindex as it is (it was a temporary -1 on a plain element before), so the focus stays on the opener with tabindex 0
        check(P, st["tabindex"] == "0", f"{tag}: the opener carries tabindex={st['tabindex']!r} (UI-05: every note chip / badge is a keyboard stop, tabindex 0)")
        if want_last is not None:
            check(P, st["last"] in want_last, f"{tag} (extra): lastFocusReturn() is {st['last']!r}, expected one of {want_last}")
        hold = page.evaluate(K.FOCUS_HOLD_JS, [self.sel(nid), 0, 800])
        check(P, hold["lost"] is None, f"{tag}: the focus left the note within the next 800 ms of the close: {hold['lost']}")
        return st

    def others(self, page):
        return page.evaluate(OTHER_OPEN_JS)

    # ---- cleanup ---------------------------------------------------------------------------------------------------
    def remove_fixtures(self):
        """The app's own endpoints first (a note deleted through ``DeleteTextEntry``, an assignment cleared, a duty canceled, a Draft discarded), then labelled deletes of every row
        the run created: the notes by label, the rows above the floors recorded before the first write."""
        answers = []
        like = f"{self.label}%"
        try:
            page = self.actor("moladmin_oren")
            for r in db.q("SELECT Id FROM CalendarTextEntries WHERE Text LIKE ?", (like,)):
                answers.append({"deleteNote": r["Id"], **scn.brief(ui.api_post(page, "/Api/Calendar/DeleteTextEntry", {"id": r["Id"]}))})
            for aid in self.assignments:
                if db.count("ShiftAssignments", "Id = ? AND UserId IS NOT NULL", (aid,)):
                    answers.append({"clear": aid, **scn.brief(ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": aid}))})
            for did in self.duties:
                if db.count("OnDuties", "Id = ? AND CanceledAt IS NULL", (did,)):
                    answers.append({"deleteDuty": did, **scn.brief(ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": did}))})
        except Exception as ex:  # noqa: BLE001 - recorded: the labelled deletes below still run
            answers.append({"appCleanupFailed": err1(ex)})
        w = lambda sql, params=(): db.fixture_write(sql, params, label=self.label)
        for r in db.q("SELECT Id FROM CalendarTextEntries WHERE Text LIKE ?", (like,)):
            w("DELETE FROM CalendarTextEntries WHERE Id = ?", (r["Id"],))
        fl = self.floors
        if fl:
            for table, col in (("DraftCells", "Id"), ("DraftDutyCells", "Id")):
                w(f"DELETE FROM {table} WHERE {col} > ?", (fl[table],))
            w("DELETE FROM DraftSessions WHERE Id > ?", (fl["DraftSessions"],))
            w("DELETE FROM OnDuties WHERE Id > ?", (fl["OnDuties"],))
            w("DELETE FROM ShiftAssignments WHERE Id > ? OR ShiftInstanceId IN (SELECT Id FROM ShiftInstances WHERE Id > ?)", (fl["ShiftAssignments"], fl["ShiftInstances"]))
            w("DELETE FROM ShiftInstances WHERE Id > ?", (fl["ShiftInstances"],))
        if self.qa_tab is not None:
            w("DELETE FROM ShiftTabs WHERE Id = ?", (self.qa_tab,))
        if self.qa:
            w("UPDATE Molecules SET AreaId = ? WHERE Id = 2", (self.qa["mol2Area"],))
            w("DELETE FROM Molecules WHERE Id = ?", (self.qa["projectMolecule"],))
            w("DELETE FROM Areas WHERE Id IN (?, ?)", (self.qa["area"], self.qa["projectArea"]))
            w("DELETE FROM Projects WHERE Id = ?", (self.qa["project"],))
        self.ev["cleanupAnswers"] = answers
        out = {"notes": db.count("CalendarTextEntries", "Text LIKE ?", (like,)), "tabs": db.count("ShiftTabs", "NameEn LIKE ?", (like,)),
               "qaAreas": db.count("Areas", "Name LIKE ?", (like,)), "qaProjects": db.count("Projects", "Name LIKE ?", (like,)), "qaMolecules": db.count("Molecules", "Name LIKE ?", (like,))}
        if fl:
            out.update({"assignments": db.count("ShiftAssignments", "Id > ?", (fl["ShiftAssignments"],)), "instances": db.count("ShiftInstances", "Id > ?", (fl["ShiftInstances"],)),
                        "duties": db.count("OnDuties", "Id > ?", (fl["OnDuties"],)), "drafts": db.count("DraftSessions", "Id > ?", (fl["DraftSessions"],))})
        return out

    # ---- A: the switch is OFF -----------------------------------------------------------------------------------------
    OFF_PROBES = ("type=B&id={id}&scope={scope}", "type=B&id={id}&scope=INVALID_SCOPE", "type=B&id=abc&scope={scope}", "type=B&id=0&scope={scope}", "type=A&id={id}&scope={scope}",
                  "type=C&id={id}&scope={scope}", "type=B&id={id}&scope=onduty:all", "type=B&id=99999999&scope={scope}", "type=B", "")

    def plain_selector(self, t, nid):
        """The note's chip / badge WITHOUT the LEG-03 attributes (the switch-off markup has none): a chip by its entry id, a badge by its cell."""
        cell = ui.cell_selector(t["row"], t["date"])
        if t["kind"] == "chip":
            return f'{cell} .excel-calendar__assignment[data-entry-type="text"][data-assignment-id="{nid}"]'
        return f"{cell} .excel-calendar__text-entry"

    def norm_html(self, html):
        html = re.sub(r"QA-leg03-[A-Za-z0-9._-]+", "QA-leg03-RUN", html or "")
        html = re.sub(r'(data-assignment-id|data-note-id|data-text-entry-id|data-entry-id)="\d+"', r'\1="N"', html)
        html = re.sub(r'(?i)nonce="[^"]*"', 'nonce=""', html)
        html = re.sub(r"\d{4}-\d{2}-\d{2}T[\d:.]+", "TS", html)
        return re.sub(r"\s+", " ", html)

    def digest_page(self, page, path):
        out = []
        for _ in range(2):
            resp = ui.goto(page, path, expect_ok=False)
            m = page.evaluate(MARKERS_JS)
            m["status"] = resp.status if resp is not None else None
            out.append(m)
        h1, h2 = sha(self.norm_html(out[0]["html"])), sha(self.norm_html(out[1]["html"]))
        return {"status": out[1]["status"], "grid": out[1]["grid"], "legacy": out[1]["legacy"], "sha": h2, "stable": h1 == h2, "len": len(out[1]["html"])}

    def case_a(self, compare):
        P = self.problems["A"]
        self.case = "A"
        i = self.ids
        base = self.ev["offBaseline"]
        base["window"] = self.w.record()
        base["pages"] = {}
        for t in self.targets():
            nid = self.notes[t["note"]]
            with Section(P, f"A1/{t['key']}"):
                page = self.view_page(t["persona"])
                html, facts = self.open_page(t["persona"], t["view"], page=page)
                check(P, not re.search(r"data-legacy-(note|id|scope)", html), f"A1 {t['key']}: the served HTML holds data-legacy-note / -id / -scope with the switch OFF")
                check(P, "calendar-assignment-details" not in html, f"A1 {t['key']}: the served HTML loads the details script with the switch OFF")
                check(P, facts["legacyAttrs"] == 0 and not facts["enabled"] and facts["detailsObject"] == "undefined" and facts["scripts"] == 0,
                      f"A1 {t['key']}: switch OFF but the page has legacy attributes / the details object / the script: {facts}")
                sel = self.plain_selector(t, nid)
                ui.reveal_row(page, t["row"])
                present = page.locator(sel).count()
                if check(P, present >= 1, f"A1 {t['key']}: no plain {t['kind']} for note {nid} in {t['row']} {t['date']} - the press check would be vacuous"):
                    mark = self.press_plain(page, sel, f"A1 {t['key']}")
                    check(P, self.never_opens(page, ms=900), f"A1 {t['key']}: a press on the {t['kind']} body opened a popover with the switch OFF")
                    check(P, not self.details_requests_since(mark), f"A1 {t['key']}: the press sent {self.details_requests_since(mark)}")
                    check(P, not self.writes_since(mark), f"A1 {t['key']}: the press wrote: {self.writes_since(mark)}")
                base["pages"][t["key"]] = self.digest_page(page, self.view_url(t["view"]))
                check(P, base["pages"][t["key"]]["status"] == 200 and base["pages"][t["key"]]["legacy"] == 0, f"A1 {t['key']}: {base['pages'][t['key']]}")
        # the endpoint answers 404 for everything with the switch OFF (malformed too), as JSON never
        with Section(P, "A2/endpoint"):
            page = self.page("moladmin_oren")
            ui.goto(page, self.view_url("user"))
            nid = self.notes["main"]
            for probe in self.OFF_PROBES:
                q = probe.format(id=nid, scope=self.scope_of("user"))
                got = self.get(page, f"{ENDPOINT}?{q}" if q else ENDPOINT)
                check(P, got["status"] == 404, f"A2 LegacyNote?{q}: HTTP {got['status']}, expected 404 with the switch OFF")
                check(P, got["json"] is None, f"A2 LegacyNote?{q}: the answer is JSON: {got['text'][:100]!r}")
        self.ev["off"] = {"window": self.w.record(), "build": self.ctx.cfg.build_sha}
        with Section(P, "A4/look-off"):
            self.look_matrix("off")
        if compare:
            with Section(P, "A3/compare"):
                self.compare_baseline(compare)

    def compare_baseline(self, other_path):
        P = self.problems["A"]
        with open(other_path, "r", encoding="utf-8") as f:
            other = json.load(f)
        theirs = other.get("offBaseline") or {}
        if not theirs.get("pages"):
            raise common.ConfigError(f"--arg compare={other_path}: no offBaseline in that file")
        self.ev["compare"] = {"file": os.path.basename(other_path), "otherBuild": other.get("build"), "otherTestSha256": other.get("testSha256")}
        if other.get("build") == self.ev["build"]:
            raise common.ConfigError("--arg compare= names an evidence file of the SAME build")
        if (theirs.get("window") or {}).get("weekStart") != self.w.record()["weekStart"]:
            raise common.ConfigError(f"--arg compare=: the other run used the week {(theirs.get('window') or {}).get('weekStart')}, this one {self.w.record()['weekStart']} - the markup is dated, not comparable")
        mine = self.ev["offBaseline"]["pages"]
        compared = 0
        for key, m in mine.items():
            t = theirs["pages"].get(key)
            if t is None or "sha" not in m or "sha" not in t:
                self.note("compare-skipped", page=key, why="missing on one side")
            elif not (m.get("stable") and t.get("stable")):
                self.note("compare-skipped", page=key, why="the markup is not stable between two reads")
            else:
                compared += 1
                check(P, m["sha"] == t["sha"], f"A3: OFF markup of the view '{key}' differs from build {str(other.get('build'))[:7]} ({m['sha']} vs {t['sha']})")
        check(P, compared >= 6, f"A3: only {compared} of {len(mine)} views could be compared (stable on both sides)")
        self.ev["compare"]["compared"] = compared

    # ---- B + C: switch ON, per view -----------------------------------------------------------------------------------
    # the popover formats the note's time as the app does (calendar-assignment-details.js: a zone-less server timestamp is UTC, shown in the browser's zone
    # with the page's language) - computed here from the DATABASE value, in the same page, so a UTC / local slip shows as another hour
    TIME_JS = "(iso) => ({ text: new Date(iso).toLocaleString(document.documentElement.lang || undefined, { dateStyle: 'medium', timeStyle: 'short' }), offsetMinutes: new Date(iso).getTimezoneOffset(), lang: document.documentElement.lang })"

    def expect_popover(self, P, tag, got, t, nid, lang="en-US", delete=None, page=None):
        """The facts of one opened popover: request, answer, content (text only), the author and the time, no other editor."""
        res = self.en if lang.startswith("en") else self.he
        info = self.note_info[nid]
        want_scope = t.get("own") or t["scope"]
        q = urllib.parse.parse_qs(urllib.parse.urlparse(got["url"]).query)
        check(P, q.get("type") == ["B"] and q.get("id") == [str(nid)] and q.get("scope") == [want_scope],
              f"{tag}: the request was {got['url']}, expected type=B&id={nid}&scope={want_scope}")
        check(P, got["status"] == 200, f"{tag}: LegacyNote answered {got['status']}")
        check(P, "no-store" in (got["cc"] or ""), f"{tag}: Cache-Control is {got['cc']!r}, expected no-store")
        j = got["json"] or {}
        check(P, j.get("type") == "B" and j.get("id") == nid and j.get("scope") == want_scope, f"{tag}: the answer says {({k: j.get(k) for k in ('type', 'id', 'scope')})}")
        check(P, j.get("text") == info["text"] and (j.get("subject") or {}).get("id") == info["user"], f"{tag}: the answer holds another note: {str(j)[:200]}")
        pop = got["pop"]
        if not check(P, pop is not None, f"{tag}: no popover after the press"):
            return
        check(P, pop["count"] == 1 and pop["items"] == 1, f"{tag}: {pop['count']} popover(s) / {pop['items']} item(s), expected exactly one")
        check(P, pop["role"] == "dialog" and pop["modal"] == "false", f"{tag}: role={pop['role']} aria-modal={pop['modal']}")
        check(P, pop["label"] == res["Annotation_LegacyNote"] and pop["kind"] == res["Annotation_LegacyNote"],
              f"{tag}: titled {pop['label']!r} / {pop['kind']!r}, expected {res['Annotation_LegacyNote']!r}")
        check(P, pop["closeLabel"] == res["Close"], f"{tag}: the close button is labelled {pop['closeLabel']!r}")
        subject = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (info["user"],))
        check(P, pop["title"] == subject, f"{tag}: the subject shown is {pop['title']!r}, expected {subject!r}")
        check(P, pop["date"] == info["date"] and pop["dateLabel"] == res["Date"], f"{tag}: the date shown is {pop['dateLabel']!r} {pop['date']!r}, expected {info['date']}")
        check(P, pop["note"] == info["text"] and pop["noteLabel"] == res["Note"], f"{tag}: the note shown is {str(pop['note'])[:80]!r}, expected {info['text'][:80]!r}")
        check(P, pop["noteDir"] == "auto", f"{tag}: the note's dir is {pop['noteDir']!r}")
        check(P, pop["kids"] == 0 and pop["foreign"] == 0 and pop["inputs"] == 0, f"{tag}: the popover holds elements in the note ({pop['kids']}) / img-script-svg-a ({pop['foreign']}) / inputs ({pop['inputs']})")
        author = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (self.uid[info["author"]],))
        check(P, len(pop["authors"]) == 2 and pop["authors"][0] == f"{res['LegacyNote_WrittenBy']}: {author}",
              f"{tag}: the author line is {pop['authors'][:1]}, expected '{res['LegacyNote_WrittenBy']}: {author}'")
        added = pop["authors"][1] if len(pop["authors"]) == 2 else ""
        check(P, added.startswith(f"{res['LegacyNote_AddedOn']}: ") and re.search(r"\d", added) is not None, f"{tag}: the time line is {added!r}")
        if page is not None:
            # review I-2: not "any digit" - the very minute the row was created, from the DB (UTC), as this browser shows it
            created = str(db.scalar("SELECT CreatedAt FROM CalendarTextEntries WHERE Id = ?", (nid,)) or "")
            m = re.match(r"(\d{4}-\d{2}-\d{2})[ T](\d{2}:\d{2}:\d{2})(\.\d{1,3})?", created)
            if check(P, m is not None, f"{tag}: CreatedAt of note {nid} in the DB is {created!r}: not a timestamp"):
                want = page.evaluate(self.TIME_JS, f"{m.group(1)}T{m.group(2)}{m.group(3) or ''}Z")
                wrong = page.evaluate(self.TIME_JS, f"{m.group(1)}T{m.group(2)}{m.group(3) or ''}")          # the same digits read as LOCAL time: what a UTC slip would show
                self.ev.setdefault("timeChecks", []).append({"tag": tag, "db": created, "shown": added, "expected": want["text"], "asLocalWouldBe": wrong["text"], "offsetMinutes": want["offsetMinutes"]})
                check(P, added == f"{res['LegacyNote_AddedOn']}: {want['text']}",
                      f"{tag}: the time line is {added!r}, expected '{res['LegacyNote_AddedOn']}: {want['text']}' (DB CreatedAt {created} UTC, browser offset {want['offsetMinutes']} min, page lang {want['lang']!r})")
                if want["offsetMinutes"] == 0:
                    self.note("time-check-utc-browser", tag=tag, why="the browser's zone is UTC: the UTC and the local reading of the timestamp are the same text, a slip would not show here")
        # UI-04 fix 1 (UtcDateTimeJsonConverter on the annotation endpoint family): the wire says what the value is - a UTC instant ending in Z (it was a zone-less
        # string, which a browser reads as LOCAL time); the popover's time line is compared with the DB value as UTC in expect_popover
        check(P, re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z", j.get("createdAt") or "") is not None, f"{tag}: createdAt {j.get('createdAt')!r} is not a UTC instant ending in Z")
        if delete is not None:
            check(P, bool(pop["del"]) == delete and bool(j.get("actions", {}).get("canDelete")) == delete,
                  f"{tag}: Delete offered={bool(pop['del'])} canDelete={j.get('actions')} expected {delete}")
        check(P, (j.get("actions") or {}).get("canEdit") is False, f"{tag}: canEdit is {(j.get('actions') or {}).get('canEdit')!r}")
        check(P, not pop["statusError"], f"{tag}: the popover shows an error: {pop['status']!r}")

    def case_b(self):
        PB, PC = self.problems["B"], self.problems["C"]
        self.case = "B"
        want_c = "C" in self.ev["casesRequested"]
        ev_views = self.ev["on"].setdefault("views", {})
        closed = set()                                   # the views whose four ways out were exercised: one that was not (no element to open, B stopped) is a C problem, not a pass
        targets = self.targets()
        for t in targets:
            nid = self.notes[t["note"]]
            key = t["key"]
            with Section(PB, f"B/{key}"):
                page = self.view_page(t["persona"])
                html, facts = self.open_page(t["persona"], t["view"], page=page)
                check(PB, facts["legacyScope"] == t["scope"], f"B {key}: the grid scope is {facts['legacyScope']!r}, expected {t['scope']!r}")
                check(PB, "calendar-assignment-details" in html and facts["detailsObject"] == "object", f"B {key}: the details script is not loaded (script tags {facts['scripts']}, object {facts['detailsObject']})")
                ui.reveal_row(page, t["row"])
                it = self.item(page, nid)
                ev_views[key] = {"facts": facts, "item": it}
                if not check(PB, it is not None, f"B {key}: note {nid} carries no data-legacy-* in {t['row']} {t['date']} (items {[(x['id'], x['row'], x['date']) for x in self.items(page)][:6]})"):
                    continue
                check(PB, it["tag"] == ("div" if t["kind"] == "chip" else "span") and it["kind"] == "B" and it["row"] == t["row"] and it["date"] == t["date"],
                      f"B {key}: the element is {it['tag']} kind={it['kind']} row={it['row']} date={it['date']}")
                check(PB, (it["own"] or None) == t.get("own"), f"B {key}: its own scope is {it['own']!r}, expected {t.get('own')!r}")
                if t["kind"] == "chip":
                    check(PB, it["role"] == "text-entry" and it["removable"] in ("true", "false"), f"B {key}: chip role={it['role']} data-removable={it['removable']!r}")
                before = self.others(page)
                mark = len(self.requests)
                got = self.open_note(page, nid, f"B {key}")
                self.expect_popover(PB, f"B {key}", got, t, nid, lang=facts["lang"], delete=(None if t["persona"] == "owner_all" else True), page=page)
                check(PB, self.others(page) == before, f"B {key}: opening the popover also opened/changed something else: {before} -> {self.others(page)}")
                check(PB, not self.writes_since(mark), f"B {key}: the press wrote: {self.writes_since(mark)}")
                check(PB, len(self.details_requests_since(mark)) == 1, f"B {key}: the press sent {len(self.details_requests_since(mark))} LegacyNote requests")
                check(PB, page.evaluate("() => window.__qaLeg03 === undefined"), f"B {key}: the hostile note text ran script (window.__qaLeg03 is set)")
                if t["note"] == "main":
                    check(PB, "<img" not in (got["pop"] or {}).get("noteHtml", "") and "&lt;img" in (got["pop"] or {}).get("noteHtml", ""), f"B {key}: the hostile markup is not shown as text: {(got['pop'] or {}).get('noteHtml', '')[:120]!r}")
                self.shot(page, f"B_{key}")
                ev_views[key]["popup"] = {"url": got["url"], "status": got["status"], "pop": got["pop"]}
                # C: the four ways out
                if want_c:
                    self.case = "C"
                    self.closing_paths(PC, key, page, nid)
                    closed.add(key)
                    self.case = "B"
                else:
                    page.keyboard.press("Escape")
                    self.wait_closed(page)
            if t["kind"] == "chip":
                with Section(PB, f"B/{key}/x"):
                    self.x_without_popover(PB, key, t, page)
        if want_c:
            for t in targets:
                check(PC, t["key"] in closed, f"C {t['key']}: the four ways out were not exercised (the view has no openable note, or B stopped before them)")

    def x_without_popover(self, P, key, t, page):
        """The chip's own x (a real pointer, the two-click confirmation) deletes the note and opens no details."""
        nid = self.notes[t["x_note"]]
        it = self.item(page, nid)
        if not check(P, it is not None and it["x"], f"B {key}/x: the chip of note {nid} has no x ({it})"):
            return
        mark = len(self.requests)
        resp = self.press_x(page, nid)
        check(P, resp.status == 200, f"B {key}/x: DeleteTextEntry answered {resp.status}")
        check(P, not self.details_requests_since(mark), f"B {key}/x: the x sent {self.details_requests_since(mark)}")
        check(P, self.never_opens(page, ms=900), f"B {key}/x: a popover opened on the x")
        check(P, db.count("CalendarTextEntries", "Id = ?", (nid,)) == 0, f"B {key}/x: note {nid} is still stored after the x")

    def closing_paths(self, P, key, page, nid):
        """Escape, the close button, a press outside and a grid refresh (the synthetic event and a real in-place refresh) for the note ``nid`` of view ``key``."""
        res = {}
        for how in ("escape", "button", "outside", "refresh-event", "refresh-real"):
            tag = f"C {key} / {how}"
            if how != "escape":
                got = self.open_note(page, nid, tag)
                check(P, got["status"] == 200, f"{tag}: re-opening answered {got['status']}")
            self.close_popover(page, how)
            want = ("chip",) if how == "refresh-real" else ("opener",)
            res[how] = self.focus_on_opener(P, tag, page, nid, want_last=want)
            check(P, not self.popover_open(page), f"{tag}: the popover is still open")
        self.ev["closing"][key] = res
    # ---- more fixtures + the shared delete mechanics ---------------------------------------------------------------------------
    def insert_note(self, name, user_id, date, author_id, text=None, body=None):
        """A note the app would not let that author write (no note permission, or the switch is ON and the legacy write is refused): a labelled insert,
        recorded in the evidence."""
        body = body or f"{self.label} {name}" + (f" {text}" if text else "")
        company = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (user_id,))
        rc, nid = db.fixture_write(
            "INSERT INTO CalendarTextEntries (UserId, Date, Text, CompanyId, CreatedByUserId, CreatedAt, EntryType, UpdatedAt) VALUES (?, ?, ?, ?, ?, ?, 0, NULL)",
            (user_id, date, body, company, author_id, "2026-12-12 00:00:00"), label=self.label)
        self.notes[name] = nid
        author = next((k for k, v in self.uid.items() if v == author_id), str(author_id))
        self.note_info[nid] = {"name": name, "user": user_id, "date": date, "author": author, "text": body}
        return nid

    def make_note(self, name, author, user_id, date):
        """Through the app (QuickAddTextEntry as ``author``); when the app refuses the author, a labelled insert with that author.  -> (id, 'api' | 'insert')."""
        try:
            return self.add_note(name, author, user_id, date), "api"
        except AssertionError as ex:
            self.ev["fixtures"].setdefault("inserted", []).append({"name": name, "author": author, "why": err1(ex)})
            return self.insert_note(name, user_id, date, self.uid[author]), "insert"

    def raw_post(self, page, url, body):
        return page.evaluate(RAWPOST_JS, [url, body])

    def select_desk(self, page, company_id):
        res = page.evaluate(DESK_JS, [company_id, "/My"])
        cookies = {c["name"]: c["value"] for c in page.context.cookies()}
        return res, cookies.get("member_selected_company")

    DANGER = ".assignment-details__actions .assignment-details__button--danger"

    def click_el(self, page, selector, tag):
        """A real pointer press at the centre of ``selector`` once nothing (the sticky header) covers it: the pointer must hit the element or one of its children."""
        box = page.evaluate(UNCOVER_JS, selector)
        if box is None:
            raise AssertionError(f"{tag}: {selector} is not in the page")
        self.settle_frames(page)
        loc = page.locator(selector).first
        bb = loc.bounding_box()
        x, y = bb["x"] + bb["width"] / 2, bb["y"] + bb["height"] / 2
        hit = page.evaluate("([sel, x, y]) => { const e = document.querySelector(sel), h = document.elementFromPoint(x, y); return !!e && !!h && (e === h || e.contains(h)); }", [selector, x, y])
        if not hit:
            under = page.evaluate("([x, y]) => { const h = document.elementFromPoint(x, y); return h ? h.tagName + '.' + h.className : null; }", [x, y])
            raise AssertionError(f"{tag}: the pointer at ({x:.0f},{y:.0f}) does not hit {selector}: it hits {under}")
        page.mouse.move(x, y)
        page.mouse.click(x, y)

    def press_x(self, page, nid):
        """The chip's own x with a real pointer and the two-click confirmation -> the DeleteTextEntry response."""
        it = self.item(page, nid)
        if it is None or not it["x"]:
            raise AssertionError(f"the chip of note {nid} has no x ({it})")
        ui.reveal_row(page, it["row"])
        self.grid_quiet(page, 700)
        chip = page.locator(self.sel(nid)).first
        chip.evaluate("e => e.scrollIntoView({ block: 'center', inline: 'nearest' })")
        chip.hover(position={"x": 10, "y": 10})
        xsel = self.sel(nid) + " .excel-calendar__remove-btn"
        with page.expect_response(lambda r: "/Api/Calendar/DeleteTextEntry" in r.url, timeout=15000) as info:
            self.click_el(page, xsel, f"x of note {nid}")
            page.wait_for_function("(sel) => { const b = document.querySelector(sel); return !!b && b.dataset.confirming === 'true'; }", arg=xsel)
            self.click_el(page, xsel, f"confirming x of note {nid}")
        return info.value

    def toasts(self, page, wait=True):
        if wait:
            try:
                page.wait_for_function("() => !!document.querySelector('.toast')", timeout=5000)
            except PlaywrightTimeout:
                pass
        return page.evaluate(TOAST_JS)

    def popover_delete(self, P, tag, page, nid, lang, expect=200, focus_cell=None):
        """The popover's Delete: the first press only asks (confirmation text, Cancel focused), the second deletes: ONE DeleteTextEntry POST, the answer, the toast,
        the grid refresh and (``focus_cell`` = (row, date)) where the focus is after it.  -> the status."""
        res = self.en if lang.startswith("en") else self.he
        page.locator(self.DANGER).first.click()
        page.wait_for_selector(".assignment-details__confirm")
        st = page.evaluate(CONFIRM_JS)
        check(P, st["text"] == res["LegacyNote_DeleteConfirm"] and st["role"] == "alert", f"{tag}: the confirmation says {st['text']!r} role={st['role']!r}")
        check(P, st["buttons"] == [res["Delete"], res["Cancel"]], f"{tag}: the confirmation offers {st['buttons']}, expected {[res['Delete'], res['Cancel']]}")
        check(P, st["activeInside"] and st["activeText"] == res["Cancel"], f"{tag}: the focus on the confirmation is on {st['active']!r}, expected the Cancel button")
        check(P, db.count("CalendarTextEntries", "Id = ?", (nid,)) == 1, f"{tag}: the first press on Delete (only asking) already deleted note {nid}")
        mark, refreshes = len(self.requests), page.evaluate("() => window.__qaRefreshes")
        with page.expect_response(lambda r: "/Api/Calendar/DeleteTextEntry" in r.url, timeout=15000) as info:
            page.locator(self.DANGER).first.click()
        status = info.value.status
        self.wait_closed(page)
        check(P, len(self.delete_posts_since(mark)) == 1, f"{tag}: {len(self.delete_posts_since(mark))} DeleteTextEntry POSTs for one confirmed delete")
        if expect is not None:
            check(P, status == expect, f"{tag}: DeleteTextEntry answered {status} after an OFFERED action, expected {expect}")
        if status == 200:
            toasts = self.toasts(page)
            check(P, any(t["text"].startswith(res["QuickEntry_TextDeleted"]) and "success" in t["cls"] for t in toasts),
                  f"{tag}: no success toast {res['QuickEntry_TextDeleted']!r} (toasts: {toasts})")
            page.wait_for_function("(n) => window.__qaRefreshes > n", arg=refreshes, timeout=15000)
            self.settle_frames(page)
            check(P, db.count("CalendarTextEntries", "Id = ?", (nid,)) == 0, f"{tag}: note {nid} is still stored after the delete")
            check(P, page.locator(self.sel(nid)).count() == 0, f"{tag}: the note's chip / badge is still in the grid after the refresh")
            if focus_cell:
                fs = page.evaluate(FOCUS_CELL_JS, list(focus_cell))
                if fs["cellThere"]:
                    check(P, fs["onCell"], f"{tag}: after the refresh the focus is on {fs['active']}, expected the cell {focus_cell}")
                else:
                    check(P, fs["onGrid"], f"{tag}: the row is gone after the refresh, the focus is on {fs['active']}, expected the grid root")
                self.ev["delete"].setdefault("focusAfter", {})[tag] = fs
        return status

    # ---- D: delete parity ------------------------------------------------------------------------------------------------------
    def parity_kind(self, P, tag, persona, row_user, author, date, expect, chip=True, badge_key="overview", badge_url=None, switched_desk=None):
        """One (persona, note kind): the verdict of the real handler (a twin note deleted by the persona) against what the page offers: chip x + data-removable,
        popover Delete, canDelete.  An offered action is performed for real (never 403); a refused one is refused when sent directly and the note stays."""
        page = self.page(persona)
        na, _ = self.make_note(f"{tag}_a", author, row_user, date)
        na2, _ = self.make_note(f"{tag}_b", author, row_user, date)
        nb, _ = self.make_note(f"{tag}_oracle", author, row_user, date)
        orc = self.raw_post(page, "/Api/Calendar/DeleteTextEntry", {"id": nb})
        rec = {"oracle": orc["status"], "notes": {"a": na, "b": na2, "oracle": nb}}
        check(P, orc["status"] in (200, 403), f"{tag}: the verdict probe (DeleteTextEntry of a twin note) answered {orc['status']} {orc['text'][:80]!r}, expected 200 or 403")
        allowed = orc["status"] == 200
        rec["allowed"] = allowed
        check(P, (db.count("CalendarTextEntries", "Id = ?", (nb,)) == 0) == allowed, f"{tag}: the probe answered {orc['status']} but the twin note is {'gone' if not db.count('CalendarTextEntries', 'Id = ?', (nb,)) else 'still stored'}")
        if expect is not None:
            check(P, allowed == expect, f"{tag}: the server's rule gave {allowed} for {persona}, the documented rule says {expect}")
        if chip:
            html, facts = self.open_page(persona, "user", page=page, expect_ok=False)
            if not check(P, facts["grid"], f"{tag}: {persona} has no By Person grid"):
                pass
            elif not page.locator(f'tr[data-row-id="user-{row_user}"]').count():
                self.note("chip-skipped", tag=tag, why=f"the row user-{row_user} is not on {persona}'s By Person roster (e.g. the persona's own row of a director who does no shifts)")
            else:
                ui.reveal_row(page, f"user-{row_user}")
                it = self.item(page, na)
                if check(P, it is not None, f"{tag}: no legacy chip for note {na} in {persona}'s By Person view"):
                    rec["chip"] = {"x": it["x"], "removable": it["removable"]}
                    check(P, it["x"] == allowed and (it["removable"] == "true") == allowed, f"{tag}: chip x={it['x']} data-removable={it['removable']!r}, the real rule says allowed={allowed}")
                    got = self.open_note(page, na, f"{tag}/chip")
                    j = got["json"] or {}
                    rec["chipPopover"] = {"status": got["status"], "canDelete": (j.get("actions") or {}).get("canDelete"), "delete": (got["pop"] or {}).get("del")}
                    check(P, got["status"] == 200, f"{tag}: LegacyNote for the chip answered {got['status']}")
                    check(P, bool((j.get("actions") or {}).get("canDelete")) == allowed and bool((got["pop"] or {}).get("del")) == allowed,
                          f"{tag}: chip popover canDelete={(j.get('actions') or {}).get('canDelete')} Delete={(got['pop'] or {}).get('del')}, the real rule says allowed={allowed}")
                    page.keyboard.press("Escape")
                    self.wait_closed(page)
                    if allowed:
                        resp = self.press_x(page, na)
                        rec["chipDelete"] = resp.status
                        check(P, resp.status == 200, f"{tag}: the chip x (offered) answered {resp.status}, expected 200")
                        check(P, db.count("CalendarTextEntries", "Id = ?", (na,)) == 0, f"{tag}: the chip x answered {resp.status} but note {na} is still stored")
                    else:
                        direct = self.raw_post(page, "/Api/Calendar/DeleteTextEntry", {"id": na})
                        rec["chipDirect"] = direct["status"]
                        check(P, direct["status"] == 403, f"{tag}: a direct delete of the not-offered note answered {direct['status']}, expected 403")
                        check(P, db.count("CalendarTextEntries", "Id = ?", (na,)) == 1, f"{tag}: the refused delete removed note {na}")
        if switched_desk:
            res, cookie = self.select_desk(page, switched_desk)
            rec["desk"] = {"post": res, "cookie": cookie}
            check(P, res["status"] in (200, 302, 0), f"{tag}: selecting desk {switched_desk} answered {res}")
        html, facts = self.open_page(persona, badge_key, page=page, expect_ok=False, url=badge_url)
        rec["badgeGrid"] = {"scope": facts["legacyScope"], "lang": facts["lang"]}
        if check(P, facts["grid"], f"{tag}: {persona} has no {badge_key} grid"):
            ui.reveal_row(page, f"user-{row_user}")
            it = self.item(page, na2)
            if check(P, it is not None, f"{tag}: no legacy badge for note {na2} in {persona}'s {badge_key} (scope {facts['legacyScope']})"):
                got = self.open_note(page, na2, f"{tag}/badge")
                j = got["json"] or {}
                rec["badgePopover"] = {"status": got["status"], "canDelete": (j.get("actions") or {}).get("canDelete"), "delete": (got["pop"] or {}).get("del")}
                check(P, got["status"] == 200, f"{tag}: LegacyNote for the badge answered {got['status']}")
                check(P, bool((j.get("actions") or {}).get("canDelete")) == allowed and bool((got["pop"] or {}).get("del")) == allowed,
                      f"{tag}: badge popover canDelete={(j.get('actions') or {}).get('canDelete')} Delete={(got['pop'] or {}).get('del')}, the real rule says allowed={allowed}")
                if allowed:
                    status = self.popover_delete(P, f"{tag}/badge-delete", page, na2, facts["lang"], expect=200, focus_cell=(it["row"], it["date"]))
                    rec["badgeDelete"] = status
                else:
                    page.keyboard.press("Escape")
                    self.wait_closed(page)
                    direct = self.raw_post(page, "/Api/Calendar/DeleteTextEntry", {"id": na2})
                    rec["badgeDirect"] = direct["status"]
                    check(P, direct["status"] == 403, f"{tag}: a direct delete of the not-offered badge note answered {direct['status']}, expected 403")
                    check(P, db.count("CalendarTextEntries", "Id = ?", (na2,)) == 1, f"{tag}: the refused delete removed note {na2}")
        self.ev["delete"].setdefault("parity", {})[tag] = rec
        return rec

    def case_d(self):
        P = self.problems["D"]
        self.case = "D"
        d = self.d
        plan = [("employee", "emp_tz_alhut", d["d3"], {"foreign": False, "own_note": True, "own_row": True}),
                ("lead", "mgr_alhut_tz", d["d5"], {"foreign": True, "own_note": True, "own_row": True}),
                ("brdirector", "kabar_tzafona", d["d6"], {"foreign": True, "own_note": True, "own_row": True}),
                ("assigner_template", "assigner_oren", d["d0"], {"foreign": None, "own_note": None, "own_row": None})]
        for key, persona, date, expect in plan:
            own = self.uid[persona]
            for kind, row_user, author in (("foreign", self.S1, "moladmin_oren"), ("own_note", self.S2, persona), ("own_row", own, "moladmin_oren")):
                with Section(P, f"D/{key}/{kind}"):
                    self.parity_kind(P, f"D {key}/{kind}", persona, row_user, author, date, expect[kind])
        # a persona on a switched desk: Overview of the active desk (group user home desk 1 -> 6, Mil member 1 -> 2)
        for key, persona, desk, subject, author, date in (("group_user_desk6", "group1", 6, self.H, "moladmin_ella", d["d3"]),
                                                          ("mil_member_desk2", "mil1", 2, db.user_id("emp.hir.hakam@test"), "moladmin_oren", d["d5"])):
            with Section(P, f"D/{key}"):
                self.parity_kind(P, f"D {key}", persona, subject, author, date, None, chip=False, switched_desk=desk,
                                 badge_url=self.view_url("overview"))
        # a Director of another desk on Team (cross-desk): the endpoint answers 200 or the same 404 as an unknown id, and an offered delete works
        with Section(P, "D/team_cross_desk"):
            self.parity_kind(P, "D team_cross_desk", "kabar_hir", self.S1, "moladmin_oren", d["d6"], None, chip=False, badge_key="team")
            page = self.page("kabar_hir")
            nid = self.notes["D team_cross_desk_oracle"]
            unknown = self.get(page, f"{ENDPOINT}?type=B&id=99999999&scope={self.scope_of('team')}")
            real = self.get(page, f"{ENDPOINT}?type=B&id={self.notes['D team_cross_desk_a']}&scope={self.scope_of('team')}")
            self.ev["delete"]["teamCrossDesk"] = {"unknown": {"status": unknown["status"], "text": unknown["text"][:80]}, "real": {"status": real["status"]}}
            check(P, unknown["status"] == 404, f"D team_cross_desk: an unknown id answered {unknown['status']}")
            same = (K.norm(real["text"]), real["ct"], real["cc"]) == (K.norm(unknown["text"]), unknown["ct"], unknown["cc"])
            check(P, real["status"] in (200, 404) and (real["status"] == 200 or same),
                  f"D team_cross_desk: the cross-desk viewer's request answered {real['status']} {real['text'][:80]!r}, expected 200 or the same 404 as an unknown id")
    # ---- E: delete from a badge -----------------------------------------------------------------------------------------------
    CANCEL = ".assignment-details__actions button:not(.assignment-details__button--danger)"

    def cancel_path(self, P, tag, page, nid, lang):
        """Delete -> Cancel: the popover closes, no request, the note stays, the focus is back on the opener."""
        res = self.en if lang.startswith("en") else self.he
        page.locator(self.DANGER).first.click()
        page.wait_for_selector(".assignment-details__confirm")
        mark = len(self.requests)
        page.locator(self.CANCEL).first.click()
        self.wait_closed(page)
        self.settle_frames(page)
        check(P, not self.writes_since(mark), f"{tag}: Cancel sent {self.writes_since(mark)}")
        check(P, db.count("CalendarTextEntries", "Id = ?", (nid,)) == 1, f"{tag}: Cancel deleted note {nid}")
        self.focus_on_opener(P, f"{tag} (after Cancel)", page, nid, want_last=("opener",))

    def case_e(self):
        P = self.problems["E"]
        self.case = "E"
        d, i = self.d, self.ids
        out = self.ev["delete"].setdefault("badge", {})
        with Section(P, "E/setup"):
            self.assign(self.S2, d["d3"], i.st_morning)
            self.duty(self.S2, d["d3"])
        # E1: every badge view - the confirmation step, Cancel, the toast, the note gone, the focus on the cell of the refreshed grid
        for key, row in (("shift", f"shift-{i.st_morning}"), ("oncall", "dutytype-0"), ("overview", f"user-{self.S2}"), ("team", f"user-{self.S2}")):
            tag = f"E1 {key}"
            with Section(P, tag):
                # review I-3: By Shift and On-Call as the desk's LEAD (a foreign note he may delete, case D), not only as the molecule admin
                persona = {"team": "kabar_hir", "shift": "mgr_alhut_tz", "oncall": "mgr_alhut_tz"}.get(key, "moladmin_oren")
                out.setdefault("personas", {})[key] = persona
                nid = self.add_note(f"e_del_{key}", "moladmin_oren", self.S2, d["d3"])
                page = self.page(persona)
                html, facts = self.open_page(persona, key, page=page)
                ui.reveal_row(page, row)
                it = self.item(page, nid)
                if not check(P, it is not None and it["kind"] == "B", f"{tag}: note {nid} has no badge in {row} {d['d3']}"):
                    continue
                got = self.open_note(page, nid, tag)
                check(P, got["status"] == 200 and bool((got["pop"] or {}).get("del")), f"{tag}: the popover of {nid} answered {got['status']} / Delete={(got['pop'] or {}).get('del')}")
                self.cancel_path(P, tag, page, nid, facts["lang"])
                got = self.open_note(page, nid, tag)
                out[key] = {"status": self.popover_delete(P, tag, page, nid, facts["lang"], expect=200, focus_cell=(row, d["d3"]))}
        # E2: the row is gone after the delete (a deactivated person's row on the "inactive" Overview, its only note): the focus goes to the grid
        with Section(P, "E2/row-gone"):
            self.row_gone_case(P)
        # E3: a delete that FAILS (the note was deleted by another session): the error toast, the focus stays on the note; after a press on empty space and a refresh
        # triggered from another session the focus stays on the body
        with Section(P, "E3/failed-delete"):
            self.failed_delete_case(P)
        # E4: a double click on the confirming Delete (over other chips): one POST, nothing underneath opens or changes
        with Section(P, "E4/double-click"):
            self.double_click_case(P)
        # E5: the Enter key held on the confirming Delete: one POST
        with Section(P, "E5/enter-hold"):
            self.enter_hold_case(P)

    def row_gone_case(self, P):
        d = self.d
        page = self.page("moladmin_oren")
        # the fixture note of the deactivated person is the only one on its row: delete it (the case before made it the focus-cell test of B / C already)
        nid = self.notes["inactive"]
        html, facts = self.open_page("moladmin_oren", "overview_inactive", page=page)
        row = f"user-{self.D}"
        ui.reveal_row(page, row)
        if not check(P, self.item(page, nid) is not None, f"E2: the deactivated person's note {nid} has no badge on the 'inactive' Overview"):
            return
        got = self.open_note(page, nid, "E2")
        status = self.popover_delete(P, "E2 inactive-overview", page, nid, facts["lang"], expect=200)
        fs = page.evaluate(FOCUS_CELL_JS, [row, d["d4"]])
        self.ev["delete"]["rowGone"] = {"status": status, **fs}
        if fs["cellThere"]:
            check(P, fs["onCell"], f"E2: the row of the deactivated person is still in the grid, the focus is on {fs['active']}, expected the cell")
        else:
            check(P, fs["onGrid"], f"E2: the row is gone after the delete, the focus is on {fs['active']} (body={fs['onBody']}), expected the grid root")
        self.add_inactive_note("inactive", d["d4"])           # the fixture the later cases read again

    def failed_delete_case(self, P):
        d, i = self.d, self.ids
        res = self.en
        page = self.page("moladmin_oren")
        nid = self.add_note("e_fail", "moladmin_oren", self.S1, d["d1"])
        row = f"shift-{i.st_morning}"
        html, facts = self.open_page("moladmin_oren", "shift", page=page)
        ui.reveal_row(page, row)
        self.grid_quiet(page, 900)
        if not check(P, self.item(page, nid) is not None, f"E3: note {nid} has no badge on By Shift"):
            return
        got = self.open_note(page, nid, "E3")
        page.locator(self.DANGER).first.click()
        page.wait_for_selector(".assignment-details__confirm")
        # the other session deletes the note while the confirmation is open
        other = self.actor("moladmin_oren")
        gone = self.raw_post(other, "/Api/Calendar/DeleteTextEntry", {"id": nid})
        check(P, gone["status"] == 200, f"E3: the other session's delete answered {gone}")
        refreshes = page.evaluate("() => window.__qaRefreshes")
        self.ev["delete"]["failed"] = {"popoverOpenBeforeConfirm": self.popover_open(page), "refreshesAfterOtherDelete": refreshes}
        if not self.popover_open(page):
            self.note("failed-delete-preempted", why="the other session's delete refreshed the grid and closed the popover before the confirmation")
            raise AssertionError("E3: the popover was closed by a grid refresh before the confirming press (the failed-delete flow cannot be driven this way)")
        mark = len(self.requests)
        with page.expect_response(lambda r: "/Api/Calendar/DeleteTextEntry" in r.url, timeout=15000) as info:
            page.locator(self.DANGER).first.click()
        status = info.value.status
        self.wait_closed(page)
        self.settle_frames(page)
        self.ev["delete"]["failed"].update({"status": status, "toasts": self.toasts(page)})
        check(P, status == 404, f"E3: confirming the delete of a note another session deleted answered {status}, expected 404")
        check(P, len(self.delete_posts_since(mark)) == 1, f"E3: {len(self.delete_posts_since(mark))} DeleteTextEntry POSTs")
        toasts = self.ev["delete"]["failed"]["toasts"]
        check(P, any(re.search(r"error|danger", t["cls"]) for t in toasts) and not any("success" in t["cls"] for t in toasts), f"E3: the failed delete shows no error toast (toasts: {toasts})")
        check(P, page.evaluate("() => window.__qaRefreshes") == refreshes, "E3: a failed delete refreshed the grid")
        self.focus_on_opener(P, "E3 (after the failed delete)", page, nid, want_last=("opener",))
        # a press on empty space, then a refresh triggered from another session
        blank = page.evaluate(K.BLANK_POINT_JS)
        if not check(P, blank is not None, "E3: no blank point to press"):
            return
        page.mouse.click(blank["x"], blank["y"])
        self.settle_frames(page)
        st = page.evaluate("() => ({ body: document.activeElement === document.body, active: document.activeElement ? document.activeElement.tagName : null })")
        check(P, st["body"], f"E3: after the press on empty space the focus is on {st['active']}, not the body")
        before = page.evaluate("() => window.__qaRefreshes")
        aid = self.assign(self.S2, d["d5"], i.st_morning)               # another session's write: the page is refreshed in place
        try:
            page.wait_for_function("(n) => window.__qaRefreshes > n", arg=before, timeout=15000)
            source = "pushed refresh"
        except PlaywrightTimeout:
            page.evaluate("() => window.triggerCalendarRefresh()")
            page.wait_for_function("(n) => window.__qaRefreshes > n", arg=before, timeout=15000)
            source = "no push arrived: triggerCalendarRefresh() fallback"
            self.note("failed-delete-refresh-source", source=source)
        self.settle_frames(page)
        fs = page.evaluate(FOCUS_CELL_JS, [row, d["d1"]])
        self.ev["delete"]["failed"].update({"refreshSource": source, "afterRefresh": fs})
        check(P, fs["onBody"], f"E3: after the refresh ({source}) the focus is on {fs['active']}, expected the body: a failed delete must not pull it back later")

    def double_click_case(self, P):
        """The popover's confirming Delete is double-clicked.  Notes on the first rows of the By Person grid on every day of the week put a chip under the Delete button (the popover
        covers the cells around its opener): candidates are tried until the button's centre lies over another note's x, or over another note's chip when no x is ever under it
        (recorded).  Without the echo guard the second click would land on that chip: it would open it (a LegacyNote request) or arm its x."""
        d = self.d
        page = self.page("moladmin_oren")
        html, facts = self.open_page("moladmin_oren", "user", page=page)
        rows = page.evaluate("() => Array.from(document.querySelectorAll('.excel-calendar tr[data-row-id^=\"user-\"]')).filter(t => t.style.display !== 'none').slice(0, 7).map(t => t.getAttribute('data-row-id'))")
        if not check(P, len(rows) >= 5, f"E4: the By Person grid shows {len(rows)} rows"):
            return
        days = [d[f"d{n}"] for n in (1, 2, 3, 4)]
        nids = {}
        for dt in days:
            for r in rows:
                uid = int(r.split("-", 1)[1])
                nids[(r, dt)] = self.add_note(f"e_dbl_{uid}_{dt}", "moladmin_oren", uid, dt)
                time.sleep(0.3)                                    # the write endpoint is rate limited
        html, facts = self.open_page("moladmin_oren", "user", page=page)       # the notes were written by another session: the page is loaded again
        self.grid_quiet(page, 900)
        rec = self.ev["delete"]["doubleClick"] = {"rows": rows, "notes": len(nids), "attempts": []}

        def arm(cand):
            r, dt = cand
            nid = nids[cand]
            ui.reveal_row(page, r)
            self.grid_quiet(page, 700)
            self.open_note(page, nid, "E4")
            page.locator(self.DANGER).first.click()
            page.wait_for_selector(".assignment-details__confirm")
            btn = page.locator(self.DANGER).first.bounding_box()
            x, y = btn["x"] + btn["width"] / 2, btn["y"] + btn["height"] / 2
            return nid, x, y, page.evaluate(UNDER_JS, [x, y])

        chosen, fallback = None, None
        for cand in [(r, dt) for dt in days for r in rows[:-1]][:12]:
            nid, x, y, under = arm(cand)
            others = [u for u in under if u["legacy"] and u["nid"] != str(nid)]
            rec["attempts"].append({"opener": nid, "button": [round(x), round(y)], "underChip": bool(others), "underX": any(u["x"] for u in others)})
            page.locator(self.CANCEL).first.click()
            self.wait_closed(page)
            if any(u["x"] for u in others):
                chosen = cand
                break
            if others and fallback is None:
                fallback = cand
        if chosen is None:
            chosen = fallback
            self.note("double-click-no-x-under-button", why="no candidate had another note's x under the confirming Delete: the chip body was under it", attempts=len(rec["attempts"]))
        if not check(P, chosen is not None, f"E4: no candidate had another note's chip under the confirming Delete ({rec['attempts']}): the echo guard was not exercised"):
            return
        nid, x, y, under = arm(chosen)
        over = [u for u in under if u["legacy"] and u["nid"] != str(nid)]
        check(P, bool(over), f"E4: the chosen candidate has no chip under the Delete button on the second look: {under}")
        before_notes = {n: db.count("CalendarTextEntries", "Id = ?", (n,)) for n in nids.values()}
        mark, refreshes = len(self.requests), page.evaluate("() => window.__qaRefreshes")
        page.mouse.move(x, y)
        page.mouse.dblclick(x, y)
        page.wait_for_function("(n) => window.__qaRefreshes > n", arg=refreshes, timeout=15000)
        page.wait_for_timeout(900)
        self.settle_frames(page)
        posts = self.delete_posts_since(mark)
        rec.update({"chosen": {"opener": nid, "button": [round(x), round(y)], "under": under, "overX": any(u["x"] for u in over)}, "posts": len(posts),
                    "legacyGets": len(self.details_requests_since(mark))})
        check(P, len(posts) == 1, f"E4: a double click on the confirming Delete sent {len(posts)} DeleteTextEntry POSTs, expected exactly one")
        check(P, not self.details_requests_since(mark), f"E4: the chip under the Delete button was opened by the second click: {self.details_requests_since(mark)}")
        check(P, not self.popover_open(page), "E4: a popover is open after the double click")
        check(P, not page.evaluate("() => document.querySelectorAll('.excel-calendar__remove-btn[data-confirming=\"true\"]').length"), "E4: an x under the Delete button went into its confirming state")
        after_notes = {n: db.count("CalendarTextEntries", "Id = ?", (n,)) for n in nids.values()}
        lost = [n for n in nids.values() if before_notes[n] == 1 and after_notes[n] == 0]
        check(P, lost == [nid], f"E4: the notes deleted by the double click are {lost}, expected only the opened note {nid}")

    def enter_hold_case(self, P):
        d = self.d
        page = self.page("moladmin_oren")
        nid = self.add_note("e_enter", "moladmin_oren", self.S2, d["d3"])
        html, facts = self.open_page("moladmin_oren", "overview", page=page)
        ui.reveal_row(page, f"user-{self.S2}")
        self.grid_quiet(page, 900)
        others_before = self.others(page)
        got = self.open_note(page, nid, "E5")
        page.locator(self.DANGER).first.click()
        page.wait_for_selector(".assignment-details__confirm")
        page.evaluate("() => { window.__qaKeys = []; document.addEventListener('keydown', e => window.__qaKeys.push({ key: e.key, repeat: e.repeat }), true); }")
        page.locator(self.DANGER).first.focus()
        mark, refreshes = len(self.requests), page.evaluate("() => window.__qaRefreshes")
        for _ in range(8):
            page.keyboard.down("Enter")
            page.wait_for_timeout(40)
        page.keyboard.up("Enter")
        page.wait_for_function("(n) => window.__qaRefreshes > n", arg=refreshes, timeout=15000)
        page.wait_for_timeout(700)
        self.settle_frames(page)
        keys = page.evaluate("() => window.__qaKeys")
        posts = self.delete_posts_since(mark)
        self.ev["delete"]["enterHold"] = {"keydowns": len(keys), "repeats": sum(1 for k in keys if k["repeat"]), "posts": len(posts), "legacyGets": len(self.details_requests_since(mark)),
                                          "other": self.others(page)}
        check(P, len(keys) >= 6 and any(k["repeat"] for k in keys), f"E5: the held key produced {len(keys)} keydowns, {sum(1 for k in keys if k['repeat'])} of them repeats: the auto-repeat is not emulated")
        check(P, len(posts) == 1, f"E5: the held Enter sent {len(posts)} DeleteTextEntry POSTs, expected exactly one")
        check(P, not self.details_requests_since(mark) and not self.popover_open(page), f"E5: the held Enter opened details: {self.details_requests_since(mark)}")
        check(P, self.others(page) == others_before, f"E5: the held Enter opened something else: {others_before} -> {self.others(page)}")
        check(P, db.count("CalendarTextEntries", "Id = ?", (nid,)) == 0, f"E5: note {nid} is still stored")
    # ---- F: holders that are not live ---------------------------------------------------------------------------------------
    def case_f(self):
        P = self.problems["F"]
        self.case = "F"
        d, i = self.d, self.ids
        oren = "moladmin_oren"
        out = self.ev.setdefault("nonLive", {})
        nid = self.add_note("f_note", oren, self.S2, d["d5"])
        # F1: On-Call with an active Draft - the person who is staged (not on duty yet) has a plain badge; nothing opens
        with Section(P, "F1/oncall-draft"):
            draft = None
            try:
                res = self.api(oren, "/Calendar/OnCall?handler=EnterDraft", {"areaId": i.area, "weekStart": d["d0"], "weekEnd": d["d6"]})
                draft = (res.get("json") or {}).get("draftSessionId")
                if not check(P, res["status"] == 200 and draft, f"F1: EnterDraft (On-Call) answered {res}"):
                    raise AssertionError("no On-Call draft")
                st = self.api(oren, "/Calendar/OnCall?handler=DraftDutyAssign", {"draftSessionId": draft, "dutyTypeValue": 0, "date": d["d5"], "userId": self.S2})
                check(P, st["status"] == 200, f"F1: DraftDutyAssign answered {st}")
                page = self.page(oren)
                html, facts = self.open_page(oren, "oncall", page=page, url=self.view_url("oncall") + "&DraftMode=true")
                ui.reveal_row(page, "dutytype-0")
                cell = ui.cell_selector("dutytype-0", d["d5"])
                badges = page.evaluate("(sel) => Array.from(document.querySelectorAll(sel + ' .excel-calendar__text-entry')).map(e => ({ text: e.textContent.trim(), attrs: Array.from(e.attributes).map(a => a.name).filter(n => n.startsWith('data-legacy')) }))", cell)
                out["oncallDraft"] = {"badges": badges, "draftOnPage": page.evaluate("() => !!document.querySelector('[data-draft-session-id], .draft-banner, .draft-mode-bar')")}
                if check(P, any(self.note_info[nid]["text"][:30] in b["text"] for b in badges), f"F1: the staged holder's note is not shown in the On-Call draft cell: {badges}"):
                    check(P, all(not b["attrs"] for b in badges), f"F1: the staged-only holder's badge carries data-legacy-*: {badges}")
                    check(P, not page.locator(self.sel(nid)).count(), f"F1: note {nid} has a legacy-note element in the draft On-Call view")
                    mark = self.press_plain(page, cell + " .excel-calendar__text-entry", "F1")
                    check(P, self.never_opens(page, ms=900) and not self.details_requests_since(mark), f"F1: a press on the plain badge opened details / sent {self.details_requests_since(mark)}")
                # the holder who IS on duty (the live duty of S1, day 1) is still a legacy badge in the same draft view
                live = self.item(page, self.notes["main"])
                out["oncallDraft"]["liveHolderBadge"] = live
                # review I-1: the control - without it "the staged holder's badge is plain" also passes on a page that draws NO legacy badge at all
                check(P, live is not None and live["kind"] == "B" and facts["legacyScope"] == f"onduty:{i.area}",
                      f"F1: in the same draft view the holder who IS on duty must keep the openable legacy badge (kind B, grid scope onduty:{i.area}): badge {live}, grid scope {facts['legacyScope']!r}")
                check(P, out["oncallDraft"]["draftOnPage"], "F1: the On-Call page shows no sign of the draft (no draft bar / session id): the view measured is not the draft view")
            finally:
                if draft:
                    out["oncallDraftDiscard"] = self.api(oren, "/Calendar/OnCall?handler=DiscardDraft", {"draftSessionId": draft})
        # F2: By Shift with an active Draft - the staged person is on the roster, the badge is plain; By Person (same draft) opens the same note
        with Section(P, "F2/shift-draft"):
            draft = None
            try:
                res = self.api(oren, "/Calendar/Table?handler=EnterDraft", {"moleculeId": i.mol, "jobTypeId": i.jt, "weekStart": d["d0"], "weekEnd": d["d6"]})
                draft = (res.get("json") or {}).get("draftSessionId")
                if not check(P, res["status"] == 200 and draft, f"F2: EnterDraft (Shifts) answered {res}"):
                    raise AssertionError("no Shifts draft")
                st = self.api(oren, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": i.st_morning, "date": d["d5"], "userId": self.S2, "draftSessionId": draft}, override=True)
                check(P, st["status"] == 200 and (st.get("json") or {}).get("success", True), f"F2: staging answered {st}")
                page = self.page(oren)
                html, facts = self.open_page(oren, "shift", page=page, url=self.view_url("shift") + "&DraftMode=true")
                ui.reveal_row(page, f"shift-{i.st_morning}")
                cell = ui.cell_selector(f"shift-{i.st_morning}", d["d5"])
                badges = page.evaluate("(sel) => Array.from(document.querySelectorAll(sel + ' .excel-calendar__text-entry')).map(e => ({ text: e.textContent.trim(), attrs: Array.from(e.attributes).map(a => a.name).filter(n => n.startsWith('data-legacy')) }))", cell)
                out["shiftDraft"] = {"byShiftBadges": badges}
                if check(P, any(self.note_info[nid]["text"][:30] in b["text"] for b in badges), f"F2: the staged person's note is not shown on By Shift in the draft: {badges}"):
                    check(P, all(not b["attrs"] for b in badges), f"F2: the staged-only person's By Shift badge carries data-legacy-*: {badges}")
                    mark = self.press_plain(page, cell + " .excel-calendar__text-entry", "F2")
                    check(P, self.never_opens(page, ms=900) and not self.details_requests_since(mark), f"F2: a press on the plain badge opened details / sent {self.details_requests_since(mark)}")
                html, facts = self.open_page(oren, "user", page=page, url=self.view_url("user") + "&DraftMode=true")
                ui.reveal_row(page, f"user-{self.S2}")
                it = self.item(page, nid)
                out["shiftDraft"]["byPersonChip"] = it
                if check(P, it is not None, f"F2: By Person in the same draft has no legacy chip for note {nid}"):
                    got = self.open_note(page, nid, "F2/by-person")
                    check(P, got["status"] == 200 and (got["json"] or {}).get("id") == nid and (got["pop"] or {}).get("note") == self.note_info[nid]["text"],
                          f"F2: By Person opened {got['status']} {(got['pop'] or {}).get('note')!r}, expected the same note {nid}")
                    page.keyboard.press("Escape")
                    self.wait_closed(page)
            finally:
                if draft:
                    out["shiftDraftDiscard"] = self.api(oren, "/Calendar/Table?handler=DiscardDraft", {"draftSessionId": draft})
        # F3: a note under a deactivated tab: readable through the endpoint, never written (the page does not draw such a badge)
        with Section(P, "F3/inactive-tab"):
            rc, tid = db.fixture_write(
                "INSERT INTO ShiftTabs (Color, CreatedAt, CreatedByUserId, IsActive, JobTypeId, MoleculeId, NameEn, NameHe, PrioritizeCompanyUsers, SortOrder, UpdatedAt) "
                "VALUES (NULL, ?, NULL, 0, ?, ?, ?, ?, 0, 99, NULL)", ("2026-12-12 00:00:00", i.jt, i.mol, f"{self.label}-tab", f"{self.label}-tab"), label=self.label)
            self.qa_tab = tid
            page = self.page(oren)
            ui.goto(page, self.view_url("user"))
            main = self.notes["main"]
            digest_before = db.table_digests(["CalendarTextEntries", "ShiftTabs", "ShiftAssignments"])
            ok = self.get(page, f"{ENDPOINT}?type=B&id={main}&scope=shifts:{i.mol}:{i.jt}:tab{tid}")
            plain = self.get(page, f"{ENDPOINT}?type=B&id={main}&scope=shifts:{i.mol}:{i.jt}")
            missing = self.get(page, f"{ENDPOINT}?type=B&id={main}&scope=shifts:{i.mol}:{i.jt}:tab9999999")
            unknown = self.get(page, f"{ENDPOINT}?type=B&id=99999999&scope=shifts:{i.mol}:{i.jt}")
            posted = self.raw_post(page, f"{ENDPOINT}?type=B&id={main}&scope=shifts:{i.mol}:{i.jt}:tab{tid}", {})
            digest_after = db.table_digests(["CalendarTextEntries", "ShiftTabs", "ShiftAssignments"])
            out["inactiveTab"] = {"tab": tid, "status": ok["status"], "json": ok["json"], "missingTab": missing["status"], "post": posted["status"]}
            check(P, ok["status"] == 200 and (ok["json"] or {}).get("id") == main and (ok["json"] or {}).get("text") == self.note_info[main]["text"],
                  f"F3: the note under the deactivated tab answered {ok['status']} {str(ok['json'])[:160]}")
            check(P, (ok["json"] or {}).get("scope") == f"shifts:{i.mol}:{i.jt}:tab{tid}" and ((ok["json"] or {}).get("actions") or {}).get("canEdit") is False,
                  f"F3: scope / canEdit of the answer: {(ok['json'] or {}).get('scope')} {(ok['json'] or {}).get('actions')}")
            check(P, plain["status"] == 200, f"F3: the same note at the calendar level answered {plain['status']}")
            check(P, missing["status"] == 404 and K.norm(missing["text"]) == K.norm(unknown["text"]), f"F3: a tab that does not exist answered {missing['status']}, expected the same 404 as an unknown id")
            check(P, posted["status"] < 500 and "QA-leg03" not in posted["text"], f"F3: a POST to the read-only endpoint answered {posted['status']} {posted['text'][:80]!r}")
            diff = db.diff_digests(digest_before, digest_after)
            check(P, not diff, f"F3: reading through the deactivated tab (and a POST) changed the data: {diff}")
            # the page itself draws no legacy element for a deactivated tab (the tab is not selectable: the page shows the calendar level)
            html, facts = self.open_page(oren, "user", page=page, url=self.view_url("user").replace("Tab=0", f"Tab={tid}"), expect_ok=False)
            out["inactiveTab"]["pageTabParam"] = {"legacyScope": facts["legacyScope"], "grid": facts["grid"]}

    # ---- G: security probes ---------------------------------------------------------------------------------------------------
    def make_areas(self):
        """A second Area (the molecule of another desk is moved into it for the case) and, in another Project, an Area + Molecule: labelled inserts, restored / removed by the cleanup."""
        now = "2026-12-12 00:00:00"
        w = lambda sql, params: db.fixture_write(sql, params, label=self.label)[1]
        qa = {"mol2Area": db.scalar("SELECT AreaId FROM Molecules WHERE Id = 2")}
        self.qa = qa                                 # before the inserts (review M-3): a failure half-way must leave the cleanup something to read
        qa["area"] = w("INSERT INTO Areas (ProjectId, Name, DisplayName, IsActive, CreatedAt, SortOrder) VALUES (1, ?, ?, 1, ?, 99)", (f"{self.label}-a", f"{self.label}-a", now))
        qa["project"] = w("INSERT INTO Projects (Name, DisplayName, IsActive, CreatedAt) VALUES (?, ?, 1, ?)", (f"{self.label}-p", f"{self.label}-p", now))
        qa["projectArea"] = w("INSERT INTO Areas (ProjectId, Name, DisplayName, IsActive, CreatedAt, SortOrder) VALUES (?, ?, ?, 1, ?, 99)", (qa["project"], f"{self.label}-pa", f"{self.label}-pa", now))
        qa["projectMolecule"] = w("INSERT INTO Molecules (AreaId, Name, DisplayName, Type, IsActive, CreatedAt, SortOrder) VALUES (?, ?, ?, 0, 1, ?, 99)",
                                  (qa["projectArea"], f"{self.label}-pm", f"{self.label}-pm", now))
        self.qa = qa
        return qa

    def get(self, page, path):
        """The kit's same-origin GET, waiting out the app's per-user /Api/Calendar budget (60 requests a minute, shared by the reads and the writes): a 429 is not an answer of the
        endpoint under test.  The waits are counted (``rate429``) and every one is recorded."""
        got = super().get(page, path)
        for _ in range(8):
            if got["status"] != 429:
                break
            retry = ((got.get("json") or {}).get("error") or {}).get("details", {}).get("retryAfterSeconds") or 5
            self.ev["observations"].append({"what": "rate-limited-read", "path": path[:90], "retryAfterSeconds": retry})
            time.sleep(min(float(retry), 12.0) + 0.5)
            got = super().get(page, path)
        return got

    def probe(self, page, nid, scope, type_="B"):
        got = self.get(page, f"{ENDPOINT}?type={type_}&id={nid}&scope={scope}")
        # ``norm``: what "the same answer" compares (review M-1) - the body without the antiforgery token, the content type and the cache-control header
        return {"status": got["status"], "norm": (K.norm(got["text"]), got["ct"], got["cc"]), "ct": got["ct"], "cc": got["cc"], "json": got["json"]}

    def case_g(self):
        P = self.problems["G"]
        self.case = "G"
        d, i = self.d, self.ids
        out = self.ev["security"]
        main = self.notes["main"]
        with Section(P, "G0/areas"):
            self.make_areas()
        # G1: the shape of the request: 400 (never a read), whatever the stored data is
        with Section(P, "G1/shape"):
            page = self.page("moladmin_oren")
            ui.goto(page, self.view_url("user"))
            ok_scope = self.scope_of("user")
            bad = [("onduty:all hand-made", f"type=B&id={main}&scope=onduty:all"), ("onduty: empty id", f"type=B&id={main}&scope=onduty:"), ("onduty:01", f"type=B&id={main}&scope=onduty:01"),
                   ("scope missing", f"type=B&id={main}"), ("scope empty", f"type=B&id={main}&scope="), ("scope junk", f"type=B&id={main}&scope=shifts:x:y"),
                   ("type missing", f"id={main}&scope={ok_scope}"), ("type lower case", f"type=b&id={main}&scope={ok_scope}"), ("type Z", f"type=Z&id={main}&scope={ok_scope}"),
                   ("id missing", f"type=B&scope={ok_scope}"), ("id abc", f"type=B&id=abc&scope={ok_scope}"), ("id 0", f"type=B&id=0&scope={ok_scope}"),
                   ("id negative", f"type=B&id=-3&scope={ok_scope}"), ("id padded", f"type=B&id=%20{main}&scope={ok_scope}")]
            out["shape"] = {}
            for label, q in bad:
                got = self.get(page, f"{ENDPOINT}?{q}")
                out["shape"][label] = got["status"]
                check(P, got["status"] == 400, f"G1 {label}: LegacyNote?{q} answered {got['status']}, expected 400")
                check(P, "json" in (got["ct"] or "") or got["status"] != 400, f"G1 {label}: the 400 is not JSON ({got['ct']})")
            # a kind without a branch is the same 404 as no such note
            unknown = self.probe(page, 99999999, ok_scope)
            check(P, self.probe(page, main, ok_scope, type_="C")["norm"] == unknown["norm"], "G1: type=C is not the same 404 as an unknown id")
        # G2: the other calendars: another molecule / desk / Project -> the same 404 as an unknown id, never 403
        with Section(P, "G2/other-calendars"):
            page = self.page("moladmin_oren")
            ui.goto(page, self.view_url("user"))
            qa = self.qa
            unknown = self.probe(page, 99999999, self.scope_of("user"))
            check(P, unknown["status"] == 404, f"G2: an unknown id answered {unknown['status']}")
            tests = [("molecule 2 of the same area", f"shifts:2:{i.jt}"), ("the molecule of another Project", f"shifts:{qa['projectMolecule']}:{i.jt}"),
                     ("a molecule that does not exist", f"shifts:99999:{i.jt}"), ("desk 2 (same molecule, another desk)", "overview:2"), ("desk 6 (another molecule)", "overview:6"),
                     ("a desk that does not exist", "overview:99999"), ("chores of molecule 2", "chores:2"), ("chores of the other Project's molecule", f"chores:{qa['projectMolecule']}"),
                     ("an area of another Project", f"onduty:{qa['projectArea']}"), ("an area that does not exist", "onduty:99999"),
                     ("a job type that does not exist", f"shifts:{i.mol}:99999"), ("a tab that does not exist", f"shifts:{i.mol}:{i.jt}:tab99999")]
            out["otherCalendars"] = {}
            for label, scope in tests:
                got = self.probe(page, main, scope)
                out["otherCalendars"][label] = got["status"]
                check(P, got["status"] != 403, f"G2 {label}: answered 403 (a refusal that tells the note exists)")
                check(P, got["status"] == 404 and got["norm"] == unknown["norm"], f"G2 {label}: scope {scope} answered {got['status']}, expected the same 404 as an unknown id")
            # the same from the other side: a person of another molecule / another desk reading desk 1's note
            for persona, scopes in (("moladmin_ella", (f"shifts:{i.mol}:{i.jt}", "overview:1", f"chores:{i.mol}", f"onduty:{i.area}", "shifts:2:1")),
                                    ("kabar_hir", (f"shifts:{i.mol}:{i.jt}",))):
                pg = self.page(persona)
                ui.goto(pg, self.view_url("user"), expect_ok=False)
                unk = self.probe(pg, 99999999, self.scope_of("user"))
                for scope in scopes:
                    got = self.probe(pg, main, scope)
                    out["otherCalendars"][f"{persona} {scope}"] = got["status"]
                    check(P, got["status"] != 403, f"G2 {persona} {scope}: answered 403")
                    check(P, got["status"] in (200, 404) and (got["status"] == 200 or got["norm"] == unk["norm"]), f"G2 {persona} {scope}: answered {got['status']}")
                    if persona == "moladmin_ella":
                        # On-Call is the one AREA-wide calendar (R91): a person who may open Area 1's On-Call (ViewAllAreas, EditOnCallCalendar on Area 1) reads its holders whatever their desk - 200 by design
                        want = 200 if scope == f"onduty:{i.area}" else 404
                        check(P, got["status"] == want and (want == 200 or got["norm"] == unk["norm"]),
                              f"G2 {persona} (another molecule) reading desk 1's note under {scope} answered {got['status']}, expected {want}" + ("" if want == 200 else " (the same 404 as an unknown id)"))
        # G3: an edited data-legacy-scope / data-legacy-note-scope: the request carries the edited scope and is answered like an unknown id
        with Section(P, "G3/edited-scope"):
            page = self.view_page("owner_all")
            html, facts = self.open_page("owner_all", "oncall_all", page=page)
            it = self.item(page, main)
            if check(P, it is not None and it["own"], f"G3: the all-areas On-Call badge of note {main} has no data-legacy-scope ({it})"):
                for label, edited in (("an area that does not exist", "onduty:99999"), ("onduty:all", "onduty:all")):
                    page.evaluate("([n, v]) => document.querySelector('[data-legacy-note][data-legacy-id=\"' + n + '\"]').setAttribute('data-legacy-scope', v)", [main, edited])
                    mark = len(self.requests)
                    trace(f"G3 {label}: aim")
                    pick = self.aim(page, self.sel(main))
                    trace(f"G3 {label}: click")
                    with page.expect_response(lambda r: ENDPOINT in r.url, timeout=12000) as info:
                        page.mouse.click(pick["x"], pick["y"])
                    trace(f"G3 {label}: settle")
                    self.settle_frames(page)
                    q = urllib.parse.parse_qs(urllib.parse.urlparse(info.value.url).query)
                    want = 404 if edited != "onduty:all" else 400
                    unk = self.probe(page, 99999999, "onduty:1")
                    same = self.probe(page, main, edited)                      # the same request again, read in the page (Response.text() of a 4xx does not return)
                    out.setdefault("editedScope", {})[label] = info.value.status
                    check(P, q.get("scope") == [edited], f"G3 {label}: the request carried scope {q.get('scope')}, expected the edited {edited}")
                    check(P, info.value.status == want, f"G3 {label}: answered {info.value.status}, expected {want}")
                    if want == 404:
                        check(P, same["status"] == 404 and same["norm"] == unk["norm"], f"G3 {label}: the 404 differs from the answer to an unknown id")
                    trace(f"G3 {label}: popover read")
                    pop = page.evaluate(LEGPOP_JS)
                    check(P, pop is not None and pop["statusError"] and pop["items"] == 0, f"G3 {label}: the popover after the refused read: {pop and (pop['statusError'], pop['items'], pop['status'])}")
                    page.keyboard.press("Escape")
                    self.wait_closed(page)
            # a grid whose root scope is edited (By Person of molecule 1 -> molecule 2): the same refusal
            page = self.page("moladmin_oren")
            html, facts = self.open_page("moladmin_oren", "user", page=page)
            ui.reveal_row(page, f"user-{self.S1}")
            page.evaluate("() => document.querySelector('.excel-calendar').setAttribute('data-legacy-note-scope', 'shifts:2:1')")
            pick = self.aim(page, self.sel(main))
            with page.expect_response(lambda r: ENDPOINT in r.url, timeout=12000) as info:
                page.mouse.click(pick["x"], pick["y"])
            unk = self.probe(page, 99999999, "shifts:1:1")
            out.setdefault("editedScope", {})["grid root shifts:2:1"] = info.value.status
            same = self.probe(page, main, "shifts:2:1")
            check(P, info.value.status == 404 and same["status"] == 404 and same["norm"] == unk["norm"], f"G3 grid root edited to shifts:2:1: answered {info.value.status}, probe {same['status']}")
            page.keyboard.press("Escape")
            self.wait_closed(page)
        # G4: a viewer of ONE area gets scopes only for that area's holders (the molecule of desk 6 is moved to a second Area for the probes, restored at once)
        with Section(P, "G4/one-area-viewer"):
            self.area_viewer_case(P, out)
        # G5: anonymous
        with Section(P, "G5/anonymous"):
            for label, q in (("valid", f"type=B&id={main}&scope={self.scope_of('user')}"), ("malformed", "type=B&id=x&scope=onduty:all"), ("no query", "")):
                status, text = K.anonymous_get(ui.base() + ENDPOINT + ("?" + q if q else ""))
                out.setdefault("anonymous", {})[label] = status
                check(P, status == 401, f"G5 {label}: an anonymous request answered {status}, expected 401")
                check(P, "QA-leg03" not in text and "hostile" not in text.lower(), f"G5 {label}: the answer leaks note text")

    def area_viewer_case(self, P, out):
        d, i, qa = self.d, self.ids, self.qa
        day = d["d4"]
        ella = "moladmin_ella"                       # ViewAllAreas + EditOnCallCalendar(Area 1): reads every Area of the Project
        viewer = "mgr_alhut_tz"                      # Lead of desk 1: EditOnCallCalendar(Area 1) and his home Area only - NOT ViewAllAreas
        res = self.api(ella, "/Api/Calendar/QuickAddOnDuty", {"date": day, "assigneeId": self.H, "onDutyType": 0}, override=True)
        did = (res.get("json") or {}).get("onDutyId")
        if not check(P, res["status"] == 200 and did, f"G4: {ella} could not put the person of desk 6 on duty: {res}"):
            return
        self.duties.append(did)
        nid = self.add_note("g_holder", ella, self.H, day)
        viewer_page, ella_page = self.page(viewer), self.page(ella)
        for pg in (viewer_page, ella_page):
            ui.goto(pg, self.view_url("user"), expect_ok=False)
        unknown = {"viewer": self.probe(viewer_page, 99999999, f"onduty:{i.area}"), "ella": self.probe(ella_page, 99999999, f"onduty:{i.area}")}
        before = {"viewer area1": self.probe(viewer_page, nid, f"onduty:{i.area}")["status"], "ella area1": self.probe(ella_page, nid, f"onduty:{i.area}")["status"]}
        out["areaViewer"] = {"before": before}
        # review M-2: the positive control - BEFORE the move the same viewer's On-Call page draws an openable badge for that holder (so "no openable badge"
        # after the move is something that changed, not something that never was)
        html, facts = self.open_page(viewer, "oncall", page=viewer_page)
        ui.reveal_row(viewer_page, "dutytype-0")
        out["areaViewer"]["viewerPageBefore"] = {"legacyForHolder": viewer_page.locator(self.sel(nid)).count(), "gridScope": facts["legacyScope"]}
        check(P, viewer_page.locator(self.sel(nid)).count() >= 1, f"G4: before the move the viewer of Area {i.area} sees no openable badge of the holder's note {nid} on On-Call: the after-move check would prove nothing")
        moved = False
        try:
            db.fixture_write("UPDATE Molecules SET AreaId = ? WHERE Id = 2", (qa["area"],), label=self.label)
            moved = True
            after = {"viewer area1": self.probe(viewer_page, nid, f"onduty:{i.area}"), "viewer qa-area": self.probe(viewer_page, nid, f"onduty:{qa['area']}"),
                     "ella qa-area": self.probe(ella_page, nid, f"onduty:{qa['area']}"), "ella area1": self.probe(ella_page, nid, f"onduty:{i.area}")}
            out["areaViewer"]["after"] = {k: v["status"] for k, v in after.items()}
            check(P, after["viewer area1"]["status"] == 404 and after["viewer area1"]["norm"] == unknown["viewer"]["norm"],
                  f"G4: after the holder's molecule moved to another Area, a viewer of Area {i.area} still reads its note under onduty:{i.area} ({after['viewer area1']['status']})")
            check(P, after["viewer qa-area"]["status"] == 404 and after["viewer qa-area"]["norm"] == unknown["viewer"]["norm"],
                  f"G4: a viewer of Area {i.area} reads under another Area's scope onduty:{qa['area']} ({after['viewer qa-area']['status']})")
            check(P, after["ella area1"]["status"] == 404, f"G4: the holder's own molecule's admin reads the note under the OLD area's scope ({after['ella area1']['status']})")
            check(P, after["ella qa-area"]["status"] == 200, f"G4: the holder's molecule admin cannot read it under the holder's own Area onduty:{qa['area']} ({after['ella qa-area']['status']})")
            check(P, all(v["status"] != 403 for v in after.values()), "G4: a 403 was answered")
            # the page of the viewer: no openable badge for that holder
            html, facts = self.open_page(viewer, "oncall", page=viewer_page)
            plain = viewer_page.evaluate(PLAIN_BADGES_JS)
            out["areaViewer"]["viewerPage"] = {"legacyForHolder": viewer_page.locator(self.sel(nid)).count(), "plainBadgesOnDay": [b for b in plain if b["date"] == day]}
            check(P, viewer_page.locator(self.sel(nid)).count() == 0, f"G4: the viewer of Area {i.area} sees an openable badge of a holder of another Area")
        finally:
            if moved:
                db.fixture_write("UPDATE Molecules SET AreaId = ? WHERE Id = 2", (qa["mol2Area"],), label=self.label)
        again = self.probe(viewer_page, nid, f"onduty:{i.area}")["status"]
        out["areaViewer"]["restored"] = again
        check(P, again == before["viewer area1"], f"G4: after the molecule went back to Area {i.area} the read answers {again}, it answered {before['viewer area1']} before")
        check(P, before["viewer area1"] == 200 and before["ella area1"] == 200, f"G4: before the move the holder's note is not readable under onduty:{i.area}: {before}")

    # ---- I: the served script -------------------------------------------------------------------------------------------------------
    def case_i(self):
        P = self.problems["I"]
        self.case = "I"
        found = {lit: K.served_has(SCRIPT, lit) for lit in SCRIPT_LITERALS}
        self.ev["servedCode"] = {SCRIPT: found}
        check(P, all(found.values()), f"I: the served {SCRIPT} lacks the string literals {[k for k, v in found.items() if not v]}")
    # ---- H: the legacy look, contrast, axe, touch -----------------------------------------------------------------------------------
    LOOK_VIEWS = ("user", "chores", "overview", "shift", "oncall", "team")

    def look_selector(self, t):
        cell = ui.cell_selector(t["row"], t["date"])
        return cell + (' .excel-calendar__assignment[data-entry-type="text"]' if t["kind"] == "chip" else " .excel-calendar__text-entry")

    def look_matrix(self, state):
        """The computed box of the B chip / badge of every view that has one, in English LTR and Hebrew RTL, light and dark (``state`` = off | on; the case compares them)."""
        P = self.problems["H" if state == "on" else "A"]
        uid = self.uid["moladmin_oren"]
        context, page = self.ctx.login("moladmin_oren")
        self.contexts.append(context)
        self.hook(page, f"look-{state}")
        initial = preferred_language(uid) or "en-US"
        cells = self.ev["look"].setdefault(state, {})
        targets = {t["key"]: t for t in self.targets() if t["key"] in self.LOOK_VIEWS}
        try:
            for lang in ("en-US", "he-IL"):
                set_culture(context, lang)
                for theme in ("light", "dark"):
                    ui.goto(page, self.view_url("user"), expect_ok=False)
                    page.evaluate("(t) => localStorage.setItem('theme', t)", theme)
                    for key in self.LOOK_VIEWS:
                        t = targets[key]
                        tag = f"{lang}/{theme}/{key}"
                        with Section(P, f"look {state} {tag}"):
                            ui.goto(page, self.view_url(t["view"]), expect_ok=False)
                            page.wait_for_selector(".excel-calendar__cell", state="attached")
                            ui.reveal_row(page, t["row"])
                            sel = self.look_selector(t)
                            m = page.evaluate(LOOK_JS, sel)
                            if not check(P, m is not None, f"look {state} {tag}: no {t['kind']} at {t['row']} {t['date']}"):
                                continue
                            m["lang"], m["theme"], m["kind"] = lang, theme, t["kind"]
                            cells[tag] = m
                            if state == "on" and t["kind"] == "chip" and key == "user":
                                if lang == "en-US":
                                    page.locator(ui.cell_selector(t["row"], t["date"])).first.screenshot(path=os.path.join(common.evid_dir(), f"leg03_chip_zoom_{theme}.png"), scale="device")
                                    self.ev["look"].setdefault("zoom", {})[theme] = f"leg03_chip_zoom_{theme}.png"
                                if lang == "en-US" and theme == "light":
                                    # the negative control of the AF-4 assertions (new in fix round 1): the PRE-FIX declaration (calendar-annotations.css gave the
                                    # chip `border-inline-start-style: dashed`, which revived the 3px `medium` edge) is put on the live chip, measured, and removed
                                    page.evaluate("(s) => document.querySelector(s).style.setProperty('border-inline-start-style', 'dashed')", sel)
                                    bad = page.evaluate(LOOK_JS, sel)
                                    page.evaluate("(s) => document.querySelector(s).style.removeProperty('border-inline-start-style')", sel)
                                    back = page.evaluate(LOOK_JS, sel)
                                    self.ev["look"]["af4NegativeControl"] = {"injected": "border-inline-start-style: dashed", "bw": bad["bw"], "w": bad["w"], "bwAfterRemoval": back["bw"], "wAfterRemoval": back["w"]}
                                    check(P, bad["bw"] != "0px 0px 0px 0px" and back["bw"] == m["bw"] and back["w"] == m["w"],
                                          f"H1 negative control: with the pre-fix border style injected the chip measures border widths {bad['bw']!r} (after removal {back['bw']!r}, it was {m['bw']!r}): the AF-4 assertion cannot fail")
        finally:
            try:
                page.evaluate("() => localStorage.removeItem('theme')")
                stored = restore_preferred_language(page, uid, initial)
                self.ev["look"][f"{state}RestoredLanguage"] = stored
                check(P, stored == initial, f"look {state}: PreferredLanguage of moladmin_oren is '{stored}', it was '{initial}'")
            except Exception as ex:  # noqa: BLE001 - recorded
                P.append(f"look {state}: PreferredLanguage restore failed: {err1(ex)}")

    def case_h(self):
        P = self.problems["H"]
        self.case = "H"
        with Section(P, "H1/box"):
            self.look_matrix("on")
            on, off = self.ev["look"].get("on", {}), self.ev["look"].get("off", {})
            check(P, bool(off), "H1: there is no switch-OFF look measurement (case A did not run in this run): the comparison is not possible")
            # The BOX: size, margins, padding, border WIDTHS, font size and weight, display, position, direction, radius.  What the new CSS is meant to change - the surface and text
            # colour, the italic style, the dashed edge / underline style - is not part of the box: it is recorded (bs, fst, td, fg, bg) and its contrast is checked below.
            fields = ("w", "h", "mt", "mr", "mb", "ml", "pt", "pr", "pb", "pl", "bw", "fs", "ff", "disp", "pos", "dir", "radius")
            compared = 0
            for tag, m in on.items():
                o = off.get(tag)
                if o is None:
                    continue
                compared += 1
                diff = {f: (o.get(f), m.get(f)) for f in fields if o.get(f) != m.get(f)}
                check(P, not diff, f"H1 {tag}: the box differs between the switch OFF and ON: {diff}")
                r_on = ratio({"fg": m["fg"], "bg": m["bg"]})
                m["ratio"] = r_on
                m["ratioOff"] = ratio({"fg": o["fg"], "bg": o["bg"]})
                if r_on is not None and r_on < AA:
                    if o.get("fg") == m.get("fg") and o.get("bg") == m.get("bg"):
                        self.note("contrast-preexisting", tag=tag, ratio=r_on, why="the legacy chip/badge colours are unchanged by the switch: a pre-existing contrast, recorded")
                    else:
                        P.append(f"H1 {tag}: contrast {r_on} < {AA} on a colour the switch changed")
            check(P, compared >= 20, f"H1: only {compared} of {len(on)} ON measurements could be compared with the OFF ones")
            # UI-02-FX2 AF-4 (the app fix for this test's finding F1): the type B chip declares NO border - 0px on all four sides with the switch ON and OFF,
            # in both directions and themes; its box is the OFF box within half a pixel; the legacy mark is the dashed underline of the NAME (ON only)
            chips = {tag: m for tag, m in on.items() if m.get("kind") == "chip"}
            check(P, len(chips) >= 8, f"H1 AF-4: only {len(chips)} chip measurements (two chip views x two languages x two themes = 8 expected)")
            for tag, m in chips.items():
                o = off.get(tag) or {}
                check(P, m.get("bw") == "0px 0px 0px 0px" and o.get("bw") == "0px 0px 0px 0px", f"H1 AF-4 {tag}: the chip's border widths are ON {m.get('bw')!r} / OFF {o.get('bw')!r} (want 0px on all four sides in both)")
                gap = {f: round(abs((m.get(f) or 0) - (o.get(f) or 0)), 2) for f in ("w", "h", "mt", "mr", "mb", "ml") if o}
                check(P, bool(o) and all(v <= 0.5 for v in gap.values()), f"H1 AF-4 {tag}: the chip's box differs from the switch-OFF one by {gap} px (want <= 0.5)")
                check(P, m.get("nameTd") == "underline dashed", f"H1 AF-4 {tag}: the chip name's text-decoration is {m.get('nameTd')!r} with the switch ON (want 'underline dashed')")
                check(P, o.get("nameTd") != "underline dashed", f"H1 AF-4 {tag}: the chip name is already 'underline dashed' with the switch OFF ({o.get('nameTd')!r}): the mark is not the switch's")
                check(P, m.get("fst") == "italic", f"H1 AF-4 {tag}: the chip's font-style is {m.get('fst')!r} (want italic)")
            for tag, m in on.items():
                if tag.startswith("he-IL/"):
                    check(P, m.get("dir") == "rtl", f"H1 {tag}: the element's direction is {m.get('dir')!r}")
        with Section(P, "H2/popover-axe-contrast"):
            self.popover_a11y(P)
        with Section(P, "H3/touch"):
            self.touch_case(P)

    def popover_a11y(self, P):
        uid = self.uid["moladmin_oren"]
        context, page = self.ctx.login("moladmin_oren", bypass_csp=True)
        self.contexts.append(context)
        self.hook(page, "axe")
        initial = preferred_language(uid) or "en-US"
        main = self.notes["main"]
        results = self.ev["look"].setdefault("a11y", {})
        try:
            for lang, res in (("en-US", self.en), ("he-IL", self.he)):
                set_culture(context, lang)
                for vp_name, vp in (("desktop", (1440, 900)), ("mobile", (412, 915))):
                    for theme in ("light", "dark"):
                        key = f"{lang}/{vp_name}/{theme}"
                        with Section(P, f"H2 {key}"):
                            page.set_viewport_size({"width": vp[0], "height": vp[1]})
                            ui.goto(page, self.view_url("user"), expect_ok=False)
                            page.evaluate("(t) => localStorage.setItem('theme', t)", theme)
                            page.reload(wait_until="domcontentloaded")
                            page.wait_for_selector(".excel-calendar__cell", state="attached")
                            ui.reveal_row(page, f"user-{self.S1}")
                            self.grid_quiet(page, 900)
                            base_w = page.evaluate("() => document.documentElement.scrollWidth")      # the page may be wider than the phone before any popover (the grid): the popover must not widen it
                            got = self.open_note(page, main, f"H2 {key}")
                            pop = got["pop"] or {}
                            r = {"status": got["status"], "rect": pop.get("rect"), "vw": pop.get("vw"), "docOverflowX": pop.get("docOverflowX")}
                            check(P, got["status"] == 200 and pop.get("label") == res["Annotation_LegacyNote"], f"H2 {key}: popover titled {pop.get('label')!r}, expected {res['Annotation_LegacyNote']!r}")
                            rect = pop.get("rect") or {}
                            check(P, rect.get("l", 0) >= -1 and rect.get("r", 0) <= pop.get("vw", 0) + 1 and rect.get("t", 0) >= -1 and rect.get("b", 0) <= pop.get("vh", 0) + 1,
                                  f"H2 {key}: the popover is outside the viewport {rect} in {pop.get('vw')}x{pop.get('vh')}")
                            r["docScrollBefore"], r["docScrollWith"] = base_w, pop.get("docScrollW")
                            check(P, (pop.get("docScrollW") or 0) <= base_w + 1, f"H2 {key}: the popover widens the page from {base_w}px to {pop.get('docScrollW')}px")
                            colors = page.evaluate("() => {" + COLOR_JS + """
                                const q = (s) => pair(document.querySelector(s));
                                return { title: q('.assignment-details__title'), note: q('.assignment-details__note-text'), author: q('.assignment-details__author'),
                                         kind: q('.assignment-details__kind'), button: q('.assignment-details__button--danger') }; }""")
                            ratios = {k: ratio(v) for k, v in colors.items()}
                            r["contrast"] = ratios
                            check(P, all(v is not None and v >= AA for v in ratios.values()), f"H2 {key}: popover text contrast {ratios} < {AA}")
                            ax = ui.run_axe(page, ".assignment-details")
                            r["axePopover"] = ax["violations"]
                            serious = [v for v in ax["violations"] if v["impact"] in ("serious", "critical")]
                            check(P, not serious, f"H2 {key}: axe serious/critical violations on the popover: {serious}")
                            ui.shot(page, f"leg03_{lang}_{vp_name}_{theme}_popover")
                            page.keyboard.press("Escape")
                            self.wait_closed(page)
                            ax2 = ui.run_axe(page, ui.cell_selector(f"user-{self.S1}", self.d["d1"]))
                            r["axeCell"] = ax2["violations"]
                            serious = [v for v in ax2["violations"] if v["impact"] in ("serious", "critical")]
                            check(P, not serious, f"H2 {key}: axe serious/critical violations on the cell with the chip: {serious}")
                            results[key] = r
        finally:
            try:
                page.evaluate("() => localStorage.removeItem('theme')")
                page.set_viewport_size({"width": 1600, "height": 1000})
                stored = restore_preferred_language(page, uid, initial)
                check(P, stored == initial, f"H2: PreferredLanguage of moladmin_oren is '{stored}', it was '{initial}'")
            except Exception as ex:  # noqa: BLE001 - recorded
                P.append(f"H2: PreferredLanguage restore failed: {err1(ex)}")

    SHEET_JS = """() => ({ removes: document.querySelectorAll('.bottom-sheet--open .bottom-sheet__remove-btn').length, items: document.querySelectorAll('.bottom-sheet--open .bottom-sheet__assignment-item').length,
        names: Array.from(document.querySelectorAll('.bottom-sheet--open .bottom-sheet__assignment-name')).map(e => e.textContent.trim()) })"""

    SHEET_GONE_JS = """() => !document.querySelector('.bottom-sheet--open, .bottom-sheet--closing') && Array.from(document.querySelectorAll('.bottom-sheet__content, .bottom-sheet__backdrop')).every(e => {
        const cs = getComputedStyle(e), r = e.getBoundingClientRect(); return cs.visibility === 'hidden' || cs.display === 'none' || r.top >= innerHeight - 1 || (e.classList.contains('bottom-sheet__backdrop') && parseFloat(cs.opacity) === 0); })"""

    def wait_sheet_gone(self, page, tag):
        """A closed bottom sheet is on the screen until its 300 ms transition has ended: wait until none of it can take a press, record what is left when it never goes."""
        if not ui.observe(page, self.SHEET_GONE_JS, ms=5000):
            left = page.evaluate("""() => Array.from(document.querySelectorAll('[class*="bottom-sheet"]')).slice(0, 8).map(e => { const cs = getComputedStyle(e), r = e.getBoundingClientRect();
                return { cls: String(e.className).slice(0, 70), vis: cs.visibility, op: cs.opacity, top: Math.round(r.top), tr: cs.transform.slice(0, 40) }; })""")
            self.ev["look"].setdefault("sheetNotGone", []).append({"tag": tag, "left": left})
            self.note("bottom-sheet-not-gone", tag=tag, left=left)

    def tap_sheet(self, page, selector):
        """A real touch tap on the body of ``selector``; -> what the bottom sheet that opens offers (None when none opens), and the sheet is closed again."""
        self.wait_sheet_gone(page, "before the tap")
        self.grid_quiet(page, 700)
        pick = self.aim(page, selector)                              # a point of the chip's body, measured just before the tap (lazy rows move the cells)
        page.touchscreen.tap(pick["x"], pick["y"])
        try:
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=5000)     # the sheet element itself has no box (its content is fixed): not "visible" for Playwright
            sheet = page.evaluate(self.SHEET_JS)
        except PlaywrightTimeout:
            sheet = None
        page.evaluate("() => { const b = document.querySelector('.bottom-sheet--open .bottom-sheet__close-btn'); if (b) b.click(); }")
        page.wait_for_timeout(500)
        return sheet

    def touch_case(self, P):
        """Touch emulation: a tap on a legacy chip opens the cell's bottom sheet (never the popover directly); a READ-ONLY cell's sheet offers no delete x
        (what is asserted is "the sheet opens, no x" - the sheet's own rule; the x never follows data-removable there, review LEG-03-B).  UI-05 (replaces
        the first round's "the details popover on touch is the documented limit"): the sheet's "Details" entry of the chip opens the legacy popover."""
        d = self.d
        out = self.ev["look"].setdefault("touch", {})
        foreign = self.add_note("h_touch_foreign", "moladmin_oren", self.S1, d["d4"])
        own = self.add_note("h_touch_own", "emp_tz_alhut", self.S2, d["d4"])
        context, page = self.ctx.login("emp_tz_alhut", has_touch=True, is_mobile=True, viewport={"width": 412, "height": 915})
        self.contexts.append(context)
        self.hook(page, "touch-emp")
        ui.goto(page, self.view_url("user"))
        page.wait_for_selector(".excel-calendar__cell", state="attached")
        for label, nid, row, want_removable in (("employee, foreign note", foreign, f"user-{self.S1}", False), ("employee, own note", own, f"user-{self.S2}", True)):
            ui.reveal_row(page, row)
            it = self.item(page, nid)
            if not check(P, it is not None, f"H3 {label}: no legacy chip for note {nid} on the touch page"):
                continue
            check(P, (it["removable"] == "true") == want_removable, f"H3 {label}: data-removable={it['removable']!r}, expected {want_removable}")
            mark = len(self.requests)
            sheet = self.tap_sheet(page, self.sel(nid))
            out[label] = {"sheet": sheet, "popover": self.popover_open(page), "legacyGets": len(self.details_requests_since(mark))}
            if check(P, sheet is not None, f"H3 {label}: tapping the cell opened no bottom sheet"):
                check(P, sheet["items"] >= 1, f"H3 {label}: the bottom sheet lists no entry")
                if not want_removable:
                    check(P, sheet["removes"] == 0, f"H3 {label}: the read-only cell's bottom sheet offers {sheet['removes']} x button(s) (want: the sheet opens, no x)")
                else:
                    self.note("touch-readonly-cell", label=label, removes=sheet["removes"], why="a read-only cell's bottom sheet never offers a delete x (the sheet's own rule, unchanged by LEG-03), whatever the chip says")
            out[label]["details"] = self.tap_sheet_details(P, f"H3 {label}", page, self.sel(nid), nid)
        # An EDITABLE cell (molecule admin): its sheet is the add-assignment sheet, which does not list a type B note at all - with the switch OFF as well (measured here, both ways).
        context, page = self.ctx.login("moladmin_oren", has_touch=True, is_mobile=True, viewport={"width": 412, "height": 915})
        self.contexts.append(context)
        self.hook(page, "touch-oren")
        row = f"user-{self.S1}"
        chip = ui.cell_selector(row, d["d4"]) + ' .excel-calendar__assignment[data-entry-type="text"]'
        seen = {}
        try:
            for state in ("on", "off"):
                if state == "off":
                    self.set_switch(False)
                ui.goto(page, self.view_url("user"))
                page.wait_for_selector(".excel-calendar__cell", state="attached")
                ui.reveal_row(page, row)
                seen[state] = {"removableAttr": page.evaluate("(s) => { const e = document.querySelector(s); return e ? e.getAttribute('data-removable') : null; }", chip), "sheet": self.tap_sheet(page, chip)}
        finally:
            self.set_switch(True)
        out["editableCell"] = seen
        if check(P, all(v["sheet"] is not None for v in seen.values()), f"H3 molecule admin: tapping an editable cell opened no bottom sheet {seen}"):
            check(P, seen["on"]["sheet"] == seen["off"]["sheet"] or seen["on"]["sheet"]["removes"] == seen["off"]["sheet"]["removes"] and seen["on"]["sheet"]["items"] == seen["off"]["sheet"]["items"],
                  f"H3 molecule admin: the switch changes what the editable cell's sheet offers: {seen}")
            self.note("touch-editable-sheet", sheetItems=seen["on"]["sheet"]["items"], removes=seen["on"]["sheet"]["removes"], removableAttr=seen["on"]["removableAttr"],
                      why="the editable cell's sheet is the add-assignment sheet: it offers the same with the switch off; a type B note is not listed in it, so the x rule cannot be exercised on an editable cell")
    # ==== NEXT: more fixtures / cases are added below this line ====

    # ---- switch ----------------------------------------------------------------------------------------------------
    # (set_switch / switch_row come from the kit: they flip the flag through the Owner page and read the FeatureFlags row)


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity())
    wanted = [c for c in (ctx.args.get("cases") or "").split(",") if c] or list(CASES)
    ev["casesRequested"] = wanted
    compare = ctx.args.get("compare")
    if compare and not os.path.isfile(compare):
        raise common.ConfigError(f"--arg compare={compare}: no such file")
    initial = r.switch_row()
    ev["initialSwitch"] = initial
    tables = [t for t in TABLES if K.has_table(t)]           # a build before the annotation tables lacks some of them
    ev["digestTables"] = tables
    ev["lane"] = common.LANE
    ev["otherLanesListeningAtStart"] = common.other_lane_listeners()          # {lane: [pids]} read from the socket table: nothing of another lane is touched
    before = after = None
    leftovers = None
    try:
        with Section(r.problems["setup"], "setup"):
            if initial:
                r.set_switch(False)
            before = db.table_digests(tables)
            r.make_fixtures()
        r.switch_on = False
        if "A" in wanted:
            r.case_a(compare)
        r.set_switch(True)
        for c in ("B", "D", "E", "F", "G", "H", "I"):
            if (c in wanted or (c == "B" and "C" in wanted)) and hasattr(r, f"case_{c.lower()}"):
                getattr(r, f"case_{c.lower()}")()
    finally:
        try:
            if r.switch_row() != initial and initial is not None:
                r.set_switch(bool(initial))
            elif initial is None and r.switch_row():
                r.set_switch(False)
        except Exception as ex:  # noqa: BLE001 - recorded: the cleanup must still run
            ev["observations"].append({"what": "switch-restore-failed", "why": err1(ex)})
            ctx.notes.append(f"the switch was not put back to {initial}: {type(ex).__name__}")
        try:
            leftovers = r.remove_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err1(ex)}
        after = db.table_digests(tables) if before is not None else None
        for context in r.contexts:
            ctx.close_context(context, "leg03 context")
        ev["finalSwitch"] = r.switch_row()
        ev["otherLanesListeningAtEnd"] = common.other_lane_listeners()
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    # review I-4: the press retries of the run go into the evidence (zero included) and a case that needed more than one repeat is a problem of that case
    r.retry_report(r.problems)
    cases = {c: {"result": "PASS" if not probs else "FAIL", "problems": probs} for c, probs in r.problems.items() if c in wanted or c == "setup"}
    ev["cases"] = cases
    problems = [p for probs in r.problems.values() for p in probs]
    if r.page_errors:
        problems.append(f"uncaught page errors: {r.page_errors[:5]}")
    if r.dialogs:
        problems.append(f"native dialogs opened: {r.dialogs[:5]}")
    if leftovers and "cleanupFailed" in leftovers:
        problems.append(f"the cleanup itself failed: {leftovers['cleanupFailed']}")
    if leftovers and any(v for v in leftovers.values() if isinstance(v, int)):
        problems.append(f"cleanup left fixtures behind: {leftovers}")
    if diff:
        problems.append(f"the DB digest of the touched tables differs after the cleanup: {diff}")
    if r.switch_row() != initial and not (initial is None and r.switch_row() is False):
        problems.append(f"the switch is {r.switch_row()}, it was {initial} when the run started")
    # review M-4: a run of some cases only (--arg cases=) is a development run - it is tagged and never ends like a verdict
    partial = sorted(set(CASES) - set(wanted))
    ev["partial"] = partial
    if partial:
        problems.append(f"PARTIAL run (--arg cases={','.join(wanted)}): the cases {partial} did not run - not a verdict on the build")
    ev["problems"] = problems
    ev["pageErrors"] = r.page_errors
    ev["dialogs"] = r.dialogs
    ctx.save("evidence", ev)
    sha7 = (ctx.cfg.build_sha or "unknown")[:7]
    summary = {c: v["result"] for c, v in cases.items()}
    assert not problems, f"{len(problems)} problem(s) on build {sha7} (cases: " + ", ".join(f"{c}={s}" for c, s in summary.items()) + "):\n  - " + "\n  - ".join(problems[:90])
    return {"build": sha7, "cases": summary, "cleanup": leftovers, "findings": len(ev["findings"])}
