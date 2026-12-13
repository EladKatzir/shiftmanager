"""UI-04 phase B kit (NOT a test: no ``run(ctx)``): the shared plumbing of ``test_ui04_cell_notes.py`` and its case modules.

Feature switch ``FF_CALENDAR_ANNOTATIONS``.  The Cell Notes panel (``aside#calCellNotesAside``, ``calendar-cell-notes.js``), the full-screen
page ``/Calendar/Notes`` and the endpoints ``GET /Api/Calendar/Annotations/CellLabels`` / ``Cell`` / ``NoteHistory`` and
``POST .../Note`` ``NoteEdit`` ``NoteDelete`` ``NoteRestore`` are what the cases exercise.

What lives here: constants, the in-page probes, ``Section`` (a failed check is recorded and the run goes on), the browser personas
(``Base.page``: one context per persona and key, every console error / page error / native dialog / failed response is recorded), the
rate-limit pacing (``/Api/Calendar`` is 60 requests per user per minute: ``Base.pace`` waits until the trailing minute has room),
the fixtures (notes written through the app's OWN endpoints, each id remembered), the switch and its restore, the language restore
of every persona that was switched, and the clean-up (rows by id and by label, children first).  Nothing here prints or stores a
password: the login password comes from ``SM_TEST_PWD`` inside ``ui.login``.

Messages hold ASCII only (the console is not UTF-8): ``ascii()`` wraps every text of the page that may carry Hebrew.
"""
import collections
import hashlib
import json
import os
import re
import subprocess
import time
import traceback
import xml.etree.ElementTree as ET

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import scn
import set_switch
import ui
from probe_kit import Section as _Section
from probe_kit import check, preferred_language, restore_preferred_language, set_culture

FLAG = "FF_CALENDAR_ANNOTATIONS"
REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
API = "/Api/Calendar/Annotations/"
TABLES = ["CalendarDayNotes", "ShiftTabs", "CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes",
          "CalendarCellNoteRevisions", "DraftAnnotationChanges"]
CASES = ("setup", "A", "B", "C", "D", "E", "F", "G", "H", "I")
AA = 4.5
ASIDE = "#calCellNotesAside"
SCRIPT = "/js/calendar-cell-notes.js"
# string literals of the panel script that survive the build's minifier (names of ids / classes / routes / events)
SCRIPT_LITERALS = ("calCellNotesAside", "calNotesPageRoot", "/Api/Calendar/Annotations/", "CellLabels", "calCellNotes.pending",
                   "cal-notes-open", "calendar:cell-notes-opened", "calendar:cell-notes-closed", "NoteHistory", "/Calendar/Notes")
RATE_LIMIT = 60            # /Api/Calendar requests per user per minute (Middleware/RateLimitingMiddleware.cs)
RATE_SOFT = 50             # the pacing keeps the trailing minute at or below this many (the page's own reads count too)

PERSONAS = {
    "writer": "moladmin_oren",          # MoleculeAdmin of Oren, desk Tzafona (1): writes, moderates Shifts and the own desk's Overview
    "author2": "emp_tz_alhut",          # Employee, desk Tzafona: adds notes, edits / deletes only his own, no moderation
    "third": "alhut1_tzafona",          # Employee, desk Tzafona: neither author nor moderator of the fixture notes
    "teamonly": "kabar_hir",            # BRDirector of desk Hir (2): sees desk Tzafona (1) only as a read-only Team projection
    "other": "emp_hit_alhut",           # Employee, desk Hitazmut (6), molecule Ella (2): another desk and another molecule
    "other_mod": "moladmin_ella",       # MoleculeAdmin of molecule Ella (2)
}

# The language each persona's pages are asserted in (the Team-only viewer is the Hebrew one).  A persona whose stored language differs at the start (left behind
# by an earlier run on a development database) is put back for the run through the app's own language mechanism and restored to its initial value at the end.
EXPECTED_LANG = {"kabar_hir": "he-IL"}
DEFAULT_LANG = "en-US"

# ------------------------------------------------------------------------------------------------------ strings
_RESX_CACHE = {}


def resx(culture):
    """The checkout's own ``SharedResources`` strings of ``en`` or ``he`` (``{key: text}``)."""
    name = "SharedResources.resx" if culture.lower().startswith("en") else "SharedResources.he-IL.resx"
    if name not in _RESX_CACHE:
        root = ET.parse(os.path.join(REPO, "Resources", name)).getroot()
        _RESX_CACHE[name] = {d.get("name"): " ".join((d.findtext("value") or "").split()) for d in root.iter("data")}
    return _RESX_CACHE[name]


def need(res, *keys):
    absent = [k for k in keys if k not in res]
    if absent:
        raise common.ConfigError(f"the resx of this checkout lacks {absent}: run the harness from the UI-04 checkout")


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
    return hashlib.sha1((text or "").encode("utf-8", "replace")).hexdigest()[:16]


def err1(ex):
    return f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:240]}"


def a(text):
    """ASCII-safe rendering of a page text for a message."""
    return ascii(text)


class Section(_Section):
    """``probe_kit.Section`` that also records an AttributeError / IndexError / OSError / TypeError of a check (a RED build lacks the markup
    a check reads): the run continues and lists everything that is wrong.  A harness refusal (ConfigError), a Skip and an Inconclusive abort."""

    def __exit__(self, et, ev, tb):
        if et is not None and issubclass(et, Exception) and not issubclass(et, (common.ConfigError, common.Skip, common.Inconclusive)):
            first = " | ".join(l.strip() for l in str(ev).splitlines()[:20] if l.strip())[:1800]
            frames = [f for f in traceback.extract_tb(tb) if os.path.basename(f.filename).startswith(("ui04_", "test_ui04"))]
            where = f" at {os.path.basename(frames[-1].filename)}:{frames[-1].lineno}" if frames else ""
            self.problems.append(f"{self.name}: section stopped by {et.__name__}{where}: {first}")
            return True
        return super().__exit__(et, ev, tb)


# ------------------------------------------------------------------------------------------------------ in-page probes
COLOR_JS = r"""
const parseColor = (s) => { const m = (s || '').match(/rgba?\(([^)]+)\)/); if (!m) return null; const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number);
  return [p[0], p[1], p[2], p.length > 3 ? p[3] : 1]; };
const effBg = (el) => { const layers = []; for (let e = el; e; e = e.parentElement) { const c = parseColor(getComputedStyle(e).backgroundColor);
    if (c && c[3] > 0) { layers.push(c); if (c[3] >= 1) break; } }
  let base = [255, 255, 255]; for (let i = layers.length - 1; i >= 0; i--) { const c = layers[i]; base = [0, 1, 2].map(k => c[k] * c[3] + base[k] * (1 - c[3])); } return base; };
const fgOf = (el, bg) => { const c = parseColor(getComputedStyle(el).color) || [0, 0, 0, 1]; return [0, 1, 2].map(k => c[k] * c[3] + bg[k] * (1 - c[3])); };
const pairOf = (el) => { if (!el) return null; const bg = effBg(el); return { fg: fgOf(el, bg), bg: bg }; };
"""

DESC_JS = r"""
const desc = (e) => !e ? null : (e.tagName + (e.id ? '#' + e.id : '') + (typeof e.className === 'string' && e.className.trim() ? '.' + e.className.trim().split(/\s+/).slice(0, 2).join('.') : '')
  + (e.getAttribute && e.getAttribute('data-act') ? '[' + e.getAttribute('data-act') + ']' : ''));
"""

PANEL_JS = r"""() => {
""" + DESC_JS + r"""
  const aside = document.getElementById('calCellNotesAside');
  const pageRoot = document.getElementById('calNotesPageRoot');
  const root = (aside && !aside.hidden) ? aside : (pageRoot || null);
  const rect = (e) => { const b = e.getBoundingClientRect(); return { l: b.left, t: b.top, r: b.right, b: b.bottom, w: b.width, h: b.height }; };
  const out = { asideCount: document.querySelectorAll('.cal-notes-panel--aside').length, asideVisible: document.querySelectorAll('.cal-notes-panel--aside:not([hidden])').length,
    pageRoot: !!pageRoot, surface: root ? (root === aside ? 'aside' : 'page') : null, bodyOpen: document.body.classList.contains('cal-notes-open'),
    url: location.pathname + location.search, vw: window.innerWidth, vh: window.innerHeight, docSW: document.documentElement.scrollWidth, docCW: document.documentElement.clientWidth,
    active: desc(document.activeElement), lang: document.documentElement.lang, dir: document.documentElement.dir,
    popovers: document.querySelectorAll('.cal-annot-popover').length, sheetOpen: document.body.classList.contains('bottom-sheet-open'),
    sheets: document.querySelectorAll('.bottom-sheet--open').length, details: document.querySelectorAll('.assignment-details').length,
    modals: document.querySelectorAll('.modal--feedback.is-open, .modal.is-open').length, api: typeof window.CalendarCellNotes,
    apiOpen: window.CalendarCellNotes && typeof window.CalendarCellNotes.isOpen === 'function' ? window.CalendarCellNotes.isOpen() : null };
  if (!root) return out;
  const q = (s) => root.querySelector(s);
  const text = (e) => e ? e.textContent.replace(/\s+/g, ' ').trim() : null;
  out.rect = rect(root);
  out.activeInside = root.contains(document.activeElement);
  out.title = text(q('.cal-notes-panel__title')) || text(document.getElementById('calNotesPageTitle'));
  const idRoot = q('.cal-notes-panel__identity') || document.querySelector('.cal-notes-page__identity');
  out.identity = idRoot ? { calendar: text(idRoot.querySelector('.cal-notes-panel__calendar')), level: text(idRoot.querySelector('.cal-notes-panel__level')),
    date: text(idRoot.querySelector('.cal-notes-panel__date')), row: text(idRoot.querySelector('.cal-notes-panel__row')) } : null;
  out.status = text(q('.cal-notes-status'));
  out.state = text(q('.cal-notes-state'));
  out.stateRole = q('.cal-notes-state') ? q('.cal-notes-state').getAttribute('role') : null;
  out.empty = !!q('.cal-notes-empty');
  out.emptyText = text(q('.cal-notes-empty'));
  out.banners = Array.from(root.querySelectorAll('.cal-notes-banner')).map(text);
  out.leftover = text(q('.cal-notes-leftover__text'));
  out.source = q('a.cal-notes-source') ? q('a.cal-notes-source').getAttribute('href') : null;
  out.sections = Array.from(root.querySelectorAll('.cal-notes-section')).map(s => ({ cls: s.className, title: text(s.querySelector('.cal-notes-section__title')) }));
  out.add = !!q('[data-act="add"]');
  out.close = q('.cal-notes-panel__close') ? { label: q('.cal-notes-panel__close').getAttribute('aria-label'), text: q('.cal-notes-panel__close').textContent.trim() } : null;
  out.freeText = text(q('.cal-notes-freetext__text'));
  out.notes = Array.from(root.querySelectorAll('li.cal-note')).map(li => ({
    id: Number(li.getAttribute('data-note-id')), mine: li.classList.contains('cal-note--mine'), deleted: li.classList.contains('cal-note--deleted'), other: li.classList.contains('cal-note--other'),
    section: li.closest('.cal-notes-section') ? (li.closest('.cal-notes-section').classList.contains('cal-notes-section--other') ? 'other' : 'own') : null,
    author: text(li.querySelector('.cal-note__author')), authorTag: li.querySelector('.cal-note__author') ? li.querySelector('.cal-note__author').tagName : null,
    you: !!li.querySelector('.cal-note__you'), time: li.querySelector('time') ? li.querySelector('time').getAttribute('datetime') : null,
    timeText: text(li.querySelector('.cal-note__time')), edited: text(li.querySelector('.cal-note__edited')),
    text: li.querySelector('.cal-note__text') ? li.querySelector('.cal-note__text').textContent : null,
    textDir: li.querySelector('.cal-note__text') ? li.querySelector('.cal-note__text').getAttribute('dir') : null,
    textChildren: li.querySelector('.cal-note__text') ? li.querySelector('.cal-note__text').querySelectorAll('*').length : null,
    deletedLabel: text(li.querySelector('.cal-note__deleted')), hiddenLabel: text(li.querySelector('.cal-note__hidden')),
    actions: Array.from(li.querySelectorAll('.cal-note__actions button')).map(b => (b.getAttribute('data-act') || '').split(':')[0]), editing: !!li.querySelector('.cal-note-editor') }));
  const ed = q('.cal-note-editor');
  out.editor = ed ? { mode: ed.getAttribute('data-editor-mode'), value: ed.querySelector('textarea') ? ed.querySelector('textarea').value : null,
    maxlength: ed.querySelector('textarea') ? ed.querySelector('textarea').getAttribute('maxlength') : null, counter: text(ed.querySelector('.cal-note-editor__counter')),
    error: text(ed.querySelector('.cal-note-editor__error')), changed: text(ed.querySelector('.cal-note-editor__changed')),
    conflict: !!ed.querySelector('.cal-note-conflict'), conflictTheirs: text(ed.querySelector('.cal-note-conflict__text')), gone: !!ed.querySelector('.cal-note-gone'),
    saveDisabled: ed.querySelector('[data-act="save"]') ? ed.querySelector('[data-act="save"]').disabled : null,
    focused: document.activeElement === ed.querySelector('textarea') } : null;
  const hs = q('.cal-notes-history');
  out.history = hs ? { title: text(hs.querySelector('.cal-notes-history__title')), state: text(hs.querySelector('.cal-notes-history__state')),
    rows: Array.from(hs.querySelectorAll('li.cal-rev')).map(r => ({ version: Number(r.getAttribute('data-version')), kind: text(r.querySelector('.cal-rev__kind')), editor: text(r.querySelector('.cal-rev__editor')),
      time: r.querySelector('time') ? r.querySelector('time').getAttribute('datetime') : null, text: r.querySelector('.cal-rev__text') ? r.querySelector('.cal-rev__text').textContent : null,
      hidden: !!r.querySelector('.cal-rev__hidden'), restore: !!r.querySelector('[data-act^="restoreRev"]') })) } : null;
  out.buttons = Array.from(root.querySelectorAll('button')).map(b => desc(b));
  return out;
}"""

# the loaded state: sections drawn, or a final state text (not the "Loading" text)
LOADED_JS = r"""() => {
  const aside = document.getElementById('calCellNotesAside'), pageRoot = document.getElementById('calNotesPageRoot');
  const root = (aside && !aside.hidden) ? aside : pageRoot;
  if (!root) return false;
  if (root.querySelector('.cal-notes-section')) return true;
  const st = root.querySelector('.cal-notes-state');
  const loading = (window.AppLocalizer && window.AppLocalizer.CellNotes_Loading) || 'Loading notes...';
  return !!st && st.textContent.trim() !== loading;
}"""

CLOSED_JS = r"""() => { const a = document.getElementById('calCellNotesAside'); return !a || a.hidden; }"""

MARKERS_JS = r"""() => Array.from(document.querySelectorAll('.cal-notes-marker')).map(m => {
  const b = m.getBoundingClientRect(); const td = m.closest('td, th');
  return { text: m.textContent.trim(), label: m.getAttribute('aria-label'), w: b.width, h: b.height, l: b.left, t: b.top,
    date: td ? td.getAttribute('data-date') : null, row: td && td.getAttribute('data-row-id') ? td.getAttribute('data-row-id') : null,
    header: !!(td && td.tagName === 'TH') }; })"""

GRID_JS = r"""() => { const g = document.querySelector('.excel-calendar'); if (!g) return null; const o = {};
  for (const n of g.getAttributeNames()) if (n.startsWith('data-annot')) o[n] = g.getAttribute(n);
  return { attrs: o, scope: g.getAttribute('data-annotation-scope'), enabled: g.hasAttribute('data-annotations-enabled'), lang: document.documentElement.lang,
    dir: document.documentElement.dir, theme: document.documentElement.getAttribute('data-theme'), modes: document.documentElement.getAttribute('data-calendar-modes'),
    api: typeof window.CalendarCellNotes, markers: document.querySelectorAll('.cal-notes-marker').length,
    rows: Array.from(g.querySelectorAll('tbody tr[data-row-id]')).map(t => ({ id: t.getAttribute('data-row-id'), kind: t.getAttribute('data-anchor-kind'), target: t.getAttribute('data-anchor-target'),
      writable: t.getAttribute('data-anchor-writable') })),
    dates: Array.from(g.querySelectorAll('th.excel-calendar__header-day')).map(t => t.getAttribute('data-date')) }; }"""

# what the page looks like with the switch OFF: only things a page of the old build also has
OFF_JS = r"""() => ({
  enabled: !!document.querySelector('[data-annotations-enabled]'), annotAttrs: document.querySelectorAll('[data-annotation-scope], [data-annotation-calendar], [data-annotation-tab]').length,
  markers: document.querySelectorAll('.cal-notes-marker').length, annot: document.querySelectorAll('.cal-annot').length, aside: !!document.getElementById('calCellNotesAside'),
  notesPage: !!document.getElementById('calNotesPage'), api: typeof window.CalendarCellNotes, modes: document.documentElement.getAttribute('data-calendar-modes'),
  scripts: Array.from(document.scripts).map(s => (s.getAttribute('src') || '').split('?')[0]).filter(Boolean),
  links: Array.from(document.querySelectorAll('link[rel=stylesheet]')).map(l => (l.getAttribute('href') || '').split('?')[0]),
  cellNotesCss: !!document.querySelector('.cal-notes-panel'), bodyClass: document.body.className,
  html: (document.querySelector('.excel-calendar') || document.querySelector('main') || document.body).outerHTML })"""

GET_JS = r"""async (u) => { const r = await fetch(u, { credentials: 'same-origin', redirect: 'manual', headers: { 'X-Requested-With': 'XMLHttpRequest' } });
  return { status: r.status, cc: r.headers.get('cache-control'), ct: r.headers.get('content-type'), pragma: r.headers.get('pragma'), expires: r.headers.get('expires'),
    retry: r.headers.get('retry-after'), type: r.type, text: await r.text() }; }"""

POST_JS = r"""async ([u, body]) => { const h = { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' };
  const tok = document.querySelector('input[name="__RequestVerificationToken"]'); if (tok) h['RequestVerificationToken'] = tok.value;
  const r = await fetch(u, { method: 'POST', headers: h, credentials: 'same-origin', redirect: 'manual', body: JSON.stringify(body) });
  return { status: r.status, cc: r.headers.get('cache-control'), ct: r.headers.get('content-type'), pragma: r.headers.get('pragma'), expires: r.headers.get('expires'),
    retry: r.headers.get('retry-after'), type: r.type, text: await r.text() }; }"""

FOCUS_JS = r"""() => { const e = document.activeElement; if (!e) return null; const cell = e.closest('td, th');
  return { tag: e.tagName, cls: typeof e.className === 'string' ? e.className : '', id: e.id || null, label: e.getAttribute('aria-label'), marker: e.classList.contains('cal-notes-marker'),
    date: cell ? cell.getAttribute('data-date') : null, row: cell && cell.getAttribute('data-row-id') ? cell.getAttribute('data-row-id') : null,
    inAside: !!e.closest('#calCellNotesAside'), isBody: e === document.body, isCell: !!cell && e === cell, tabindex: e.getAttribute('tabindex') }; }"""


class Base:
    """Everything the cases share.  A case module adds methods to a subclass; ``run`` in the test file drives the order."""

    def __init__(self, ctx):
        self.ctx = ctx
        self.ids = scn.Ids()
        i = self.ids
        self.w = db.clean_window(weeks=2)
        self.start = self.w.d(0)
        self.d = {n: self.w.d(k) for n, k in (("d1", 1), ("d2", 2), ("d3", 3), ("d4", 4), ("d5", 5), ("d6", 6), ("w2", 9), ("w3", 10))}
        self.label = db.qa_label("ui04")
        self.en, self.he = resx("en"), resx("he")
        for res in (self.en, self.he):
            need(res, "CellNotes_Title", "CellNotes_Close", "CellNotes_AddNote", "CellNotes_Edit", "CellNotes_Delete", "CellNotes_Restore", "CellNotes_History",
                 "CellNotes_ConfirmDeleteTitle", "CellNotes_DeletedNote", "CellNotes_DeletedHidden", "CellNotes_RowUnavailable", "CellNotes_ReadOnly",
                 "CellNotes_OpenInOverview", "CellNotes_BackToCalendar", "CellNotes_NoNotes", "CellNotes_ConflictTitle", "CellNotes_ErrTooLong", "Annotation_NotesCount",
                 "CellNotes_Saved", "CellNotes_DeletedAnnounce", "CellNotes_RestoredAnnounce", "CellNotes_ConfirmDiscardTitle", "CellNotes_Discard", "CellNotes_KeepEditing",
                 "CellNotes_ErrEmpty", "CellNotes_Save", "CellNotes_Cancel", "CellNotes_Overwrite", "CellNotes_UseTheirs", "CellNotes_ChangedElsewhere", "CellNotes_ConfirmDeleteOwn",
                 "CellNotes_ConfirmDeleteOther", "CellNotes_TextHidden", "CellNotes_HistoryTitle", "CellNotes_HideHistory", "CellNotes_RevCreated", "CellNotes_RevEdited",
                 "CellNotes_RevDeleted", "CellNotes_RevModeratorDeleted", "CellNotes_RevRestored", "CellNotes_RestoreVersion", "CellNotes_ErrForbidden", "CellNotes_Gone",
                 "CellNotes_AddAsNew", "CellNotes_Edited", "CellNotes_You", "CellNotes_NewNote", "CellNotes_EditNote", "CellNotes_ThisAll", "CellNotes_Loading", "CellNotes_CellGone")
        self.uid = {p: db.user_id(p) for p in set(PERSONAS.values())}
        absent = [p for p, u in self.uid.items() if u is None]
        if absent:
            raise RuntimeError(f"the snapshot lacks the personas {absent}")
        self.problems = {c: [] for c in CASES}
        self.ev = {"build": ctx.cfg.build_sha, "window": self.w.record(), "label": self.label, "lane": common.LANE, "cases": {}, "observations": [], "findings": [],
                   "limits": [], "off": {}, "offBaseline": {}, "cleanup": {}, "personas": {}, "switchLog": []}
        self.pages = {}                       # (persona, key) -> (context, page)
        self.page_persona = {}                # id(page) -> persona (rate-limit accounting)
        self.hits = collections.defaultdict(collections.deque)   # persona -> monotonic times of /Api/Calendar requests
        self.page_errors, self.dialogs, self.console_errors, self.csp, self.unexpected = [], [], [], [], []
        self.allowed = {}                     # id(page) -> set of statuses a deliberate probe expects right now
        self.allowed_paths = {}               # id(page) -> compiled patterns: a failed response whose path matches is deliberate while the block runs
        self._site_imports = None
        self.deliberate = collections.Counter()
        self.rate_limited = 0
        self.aborted = 0
        self.aborted_urls = []
        self.notes = {}                       # name -> note id (created through the app's endpoint)
        self.note_ids = []
        self.switch_on = False
        self.initial_switch = None
        self.langs = {}                       # persona -> {"initial": ..., "afterLogin": ...}
        self.max_note = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarCellNotes") or 0
        self.max_rev = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarCellNoteRevisions") or 0
        self.feature = None                   # does the build serve the panel script at all (set by ``probe_feature``)

    # ---- logging -----------------------------------------------------------------------------------------------------
    def note(self, what, **kw):
        self.ev["observations"].append({"what": what, **kw})

    def finding(self, fid, severity, text, **kw):
        for f in self.ev["findings"]:
            if f["id"] == fid:
                f["count"] = f.get("count", 1) + 1          # the same finding seen again: counted, not repeated
                return
        self.ev["findings"].append({"id": fid, "severity": severity, "text": text, **kw})

    def limit(self, text):
        self.ev["limits"].append(text)

    # ---- urls ---------------------------------------------------------------------------------------------------------
    def shifts_url(self, mode="user", tab=0, start=None, extra=""):
        i = self.ids
        return f"/Calendar/Shifts?Start={start or self.start}&Mode={mode}&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab={tab}{extra}"

    scope = property(lambda self: f"shifts:{self.ids.mol}:{self.ids.jt}")

    def notes_url(self, scope, kind, date, target, add=False):
        return f"/Calendar/Notes?scope={scope}&kind={kind}&date={date}&target={target}" + ("&add=1" if add else "")

    def anchor_q(self, scope, kind, date, target):
        return f"scope={scope}&kind={kind}&date={date}&target={target}"

    # ---- pages -------------------------------------------------------------------------------------------------------
    DOCK_OFF_JS = """(() => { const add = () => { if (document.getElementById('ui04-dock-off')) return; const st = document.createElement('style'); st.id = 'ui04-dock-off';
        st.textContent = '.bottom-dock, .bottom-dock * { pointer-events: none !important; }'; (document.head || document.documentElement).appendChild(st); };
        if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', add); else add(); })();"""

    def page(self, persona, key="main", culture=None, dock=False, **ctx_kw):
        """The persona's page for ``key`` (one browser context per (persona, key)), logged in through the real form.

        ``dock=False`` (the default) lets pointer events pass through the shell's ``.bottom-dock`` (R135: in LTR it overlaps the lower part of the aside and its toggle
        intercepts presses on the controls below it; known, recorded by case H6 with the dock real).  ``dock=True`` keeps the dock as the app serves it."""
        k = (persona, key)
        if k not in self.pages:
            if persona not in self.langs:
                self.langs[persona] = {"initial": preferred_language(db.user_id(persona))}
            context, page = self.ctx.login(persona, **ctx_kw)
            context.set_default_timeout(30000)          # the host may be busy (another lane): every wait of this session gets twice the harness default
            self.langs[persona].setdefault("afterLogin", preferred_language(db.user_id(persona)))
            want = EXPECTED_LANG.get(persona, DEFAULT_LANG)
            if not culture and self.langs[persona]["afterLogin"] != want:
                uid = db.user_id(persona)
                set_culture(context, want)
                page.goto(ui.base() + "/My", wait_until="domcontentloaded", timeout=60000)
                db.wait_for(lambda: preferred_language(uid) == want, timeout=20.0, interval=0.5, what=f"the stored language of {persona} to read {want}")
                self.langs[persona]["normalised"] = f"{self.langs[persona]['afterLogin']} -> {want}"
            if not dock:
                context.add_init_script(self.DOCK_OFF_JS)
            context.add_init_script("""document.addEventListener('securitypolicyviolation', e => { try { console.warn('UI04-CSP ' + e.violatedDirective + ' ' + e.blockedURI); } catch (x) {} });""")
            self._hook(page, persona)
            self.pages[k] = (context, page)
            if culture:
                set_culture(context, culture)
        return self.pages[k][1]

    def context_of(self, persona, key="main"):
        return self.pages[(persona, key)][0]

    def drop_page(self, persona, key="main"):
        k = (persona, key)
        if k in self.pages:
            context, page = self.pages.pop(k)
            self.ctx.close_context(context, f"ui04 {persona}/{key}")

    def _hook(self, page, persona):
        self.page_persona[id(page)] = persona
        page.on("pageerror", lambda e, p=persona: self.page_errors.append(f"{p}: {common.redact(str(e))[:240]}"))
        page.on("dialog", lambda d, p=persona, pg=page: (self.dialogs.append(f"{p}: {d.type}: {common.redact(d.message)[:120]} (on {ui.path_of(pg.url)})"), d.dismiss()))

        def on_console(m, p=persona):
            text = common.redact(m.text)
            if text.startswith("UI04-CSP"):
                self.csp.append(f"{p}: {text[:200]}")
            elif m.type == "error" and not text.startswith("Failed to load resource"):
                self.console_errors.append(f"{p}: {text[:240]}")
            elif m.type == "error" and ("Content Security Policy" in text or "Refused to" in text):
                self.csp.append(f"{p}: {text[:200]}")
        page.on("console", on_console)

        def on_request(r, p=persona):
            if "/Api/Calendar" in r.url or "/api/calendar" in r.url:
                self.hits[p].append(time.monotonic())
        page.on("request", on_request)

        def on_response(r, p=persona, pg=page):
            if r.status >= 400 and r.request.resource_type in ("fetch", "xhr", "document", "script", "stylesheet", "image", "font", "other"):
                if r.status == 429:
                    self.rate_limited += 1
                allowed = self.allowed.get(id(pg), set())
                path = r.url.replace(ui.base(), "")
                if r.status in allowed or "*" in allowed or (r.status == 404 and any(p.search(path.split("?")[0]) for p in self.allowed_paths.get(id(pg), ()))):
                    self.deliberate[(r.request.method, path.split("?")[0], r.status)] += 1
                else:
                    self.unexpected.append(f"{p}: {r.request.method} {path[:140]} -> {r.status}")
        page.on("response", on_response)
        def on_failed(r, p=persona):
            failure = (r.failure or "")
            if "/hubs/" in r.url or "favicon" in r.url:
                return
            if "ERR_ABORTED" in failure:
                self.aborted += 1        # a navigation cancels the page's own in-flight requests / beacons: counted and listed in the evidence, not a failure of the feature
                if len(self.aborted_urls) < 40:
                    self.aborted_urls.append(f"{p}: {r.method} {r.url.replace(ui.base(), '')[:100]}")
                return
            self.unexpected.append(f"{p}: request failed {r.method} {r.url.replace(ui.base(), '')[:120]} ({failure[:60]})")
        page.on("requestfailed", on_failed)

    class _Allow:
        def __init__(self, run, page, statuses):
            self.run, self.page, self.statuses = run, page, set(statuses)

        def __enter__(self):
            self.prev = self.run.allowed.get(id(self.page), set())
            self.run.allowed[id(self.page)] = self.prev | self.statuses
            return self

        def __exit__(self, *exc):
            self.run.allowed[id(self.page)] = self.prev
            return False

    def allow(self, page, *statuses):
        """``with run.allow(page, 404, 409):`` - failed responses with these statuses are deliberate while the block runs."""
        return Base._Allow(self, page, statuses)

    class _AllowAxe:
        def __init__(self, run, page):
            self.run, self.page = run, page

        def __enter__(self):
            import re as _re
            if self.run._site_imports is None:
                css = ui.served_text("/css/site.css")
                names = _re.findall(r"@import\s+url\(['\"]?([A-Za-z0-9_.-]+\.css)", css)
                if not names:
                    raise AssertionError("site.css holds no @import url('x.css') lines: the axe stylesheet allowance has nothing to name")
                self.run._site_imports = names
            self.prev = self.run.allowed_paths.get(id(self.page), ())
            self.run.allowed_paths[id(self.page)] = tuple(self.prev) + (_re.compile(r"/(" + "|".join(_re.escape(n) for n in self.run._site_imports) + r")$"),)
            return self

        def __exit__(self, *exc):
            self.run.allowed_paths[id(self.page)] = self.prev
            return False

    def allow_axe(self, page):
        """``with run.allow_axe(page):`` around ``ui.run_axe``: axe-core re-reads the stylesheets of the page, resolves the ``@import`` lines of site.css against the PAGE's
        path instead of /css/ and so asks for ``/<page dir>/calendar.css`` and the like - a 404 on EVERY page (proved on /My, /Calendar/Shifts and an admin page, scratch
        run of this task).  Only a 404 whose last path segment is one of site.css's own @import files is deliberate; any other 404 stays an unexpected failure."""
        return Base._AllowAxe(self, page)

    # ---- rate-limit pacing -------------------------------------------------------------------------------------------
    def pace(self, persona, need=8):
        """Wait (a condition: the trailing minute holds room) until ``persona`` may send ``need`` more /Api/Calendar requests."""
        q = self.hits[persona]

        def room():
            now = time.monotonic()
            while q and now - q[0] > 61:
                q.popleft()
            return len(q) + need <= RATE_SOFT
        if room():
            return
        t0 = time.monotonic()
        db.wait_for(room, timeout=75.0, interval=0.5, what=f"rate-limit room for {persona}")
        self.note("paced", persona=persona, waitedS=round(time.monotonic() - t0, 1))

    # ---- raw requests ------------------------------------------------------------------------------------------------
    def actor(self, persona, key="main"):
        """The persona's page parked on the (reload-free) Shifts calendar of Oren / Alhut for API calls."""
        page = self.page(persona, key)
        if ui.path_of(page.url) != "/Calendar/Shifts":
            resp = ui.goto(page, self.shifts_url(), expect_ok=False)      # a persona of another desk / molecule may be sent elsewhere: the API calls only need a session
            if resp is not None and resp.status >= 400:
                self.note("actor-park-refused", persona=persona, status=resp.status)
        return page

    def _call(self, page, js, arg, persona, tries=4):
        raw = None
        for n in range(tries):
            self.pace(persona, 2)
            raw = page.evaluate(js, arg)
            self.hits[persona].append(time.monotonic())
            if raw["status"] != 429:
                break
            self.rate_limited += 1
            self.note("429", persona=persona, attempt=n + 1, retryAfter=raw.get("retry"))
            db.wait_for(lambda: self.hits_clear(persona), timeout=70.0, interval=1.0, what="rate limit clear")
        res = {"status": raw["status"], "cc": raw["cc"], "ct": raw["ct"], "pragma": raw.get("pragma"), "expires": raw.get("expires"), "text": raw["text"], "json": None,
               "retry": raw.get("retry"), "type": raw.get("type")}
        try:
            res["json"] = json.loads(raw["text"]) if raw["text"].strip() else None
        except ValueError:
            pass
        return res

    def hits_clear(self, persona):
        q = self.hits[persona]
        now = time.monotonic()
        while q and now - q[0] > 61:
            q.popleft()
        return len(q) <= 5

    def get(self, persona, path, key="main", deliberate=None):
        """GET ``path`` as ``persona`` from its parked page -> ``{status, cc, ct, text, json}``.  ``deliberate`` = statuses expected."""
        page = self.actor(persona, key)
        with self.allow(page, *(deliberate or ())):
            return self._call(page, GET_JS, path, persona)

    def post(self, persona, route, body, key="main", deliberate=None):
        page = self.actor(persona, key)
        with self.allow(page, *(deliberate or ())):
            return self._call(page, POST_JS, [API + route, body], persona)

    def page_get(self, page, path, deliberate=None):
        persona = self.page_persona[id(page)]
        with self.allow(page, *(deliberate or ())):
            return self._call(page, GET_JS, path, persona)

    # ---- fixtures: notes through the app's own endpoints ---------------------------------------------------------------
    def tag(self, text):
        return f"{self.label} {text}"

    def new_note(self, persona, scope, kind, date, target, text, name=None, label_last=False):
        """A note through ``POST Note``.  The text starts with the run label, or ENDS with it when ``label_last`` (a text whose first strong character matters)."""
        full = f"{text} {self.label}" if label_last else self.tag(text)
        res = self.post(persona, "Note", {"scope": scope, "kind": kind, "date": date, "target": target, "text": full})
        nid = ((res["json"] or {}).get("note") or {}).get("id")
        if res["status"] != 201 or not nid:
            raise AssertionError(f"fixture {name or text[:30]!r}: POST Note as {persona} answered {res['status']}: {res['text'][:200]}")
        self.note_ids.append(nid)
        if name:
            self.notes[name] = nid
        return nid

    def api_delete(self, persona, nid):
        return self.post(persona, "NoteDelete", {"noteId": nid})

    def api_cell(self, persona, scope, kind, date, target, key="main", deliberate=None):
        return self.get(persona, API + "Cell?" + self.anchor_q(scope, kind, date, target), key, deliberate)

    def cell_notes(self, persona, scope, kind, date, target):
        res = self.api_cell(persona, scope, kind, date, target)
        if res["status"] != 200:
            raise AssertionError(f"GET Cell as {persona} answered {res['status']}")
        return {n["id"]: n for n in res["json"]["notes"]}

    # ---- the switch ---------------------------------------------------------------------------------------------------
    @staticmethod
    def switch_row():
        rows = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
        return None if not rows else bool(rows[0]["IsEnabled"])

    def set_switch(self, on):
        res = set_switch.set_flag(self.ctx.browser, FLAG, on)
        row = self.switch_row()
        self.ev["switchLog"].append({"want": on, "changed": res.get("changed"), "dbIsEnabled": row})
        if row != on:
            raise AssertionError(f"SM_DB says {FLAG} IsEnabled={row} after the Owner page saved {on}")
        self.switch_on = on

    # ---- the panel ----------------------------------------------------------------------------------------------------
    def panel(self, page):
        return page.evaluate(PANEL_JS)

    def wait_loaded(self, page, timeout=15000):
        ui.wait_fn(page, LOADED_JS, timeout=timeout)
        return self.panel(page)

    def probe_feature(self):
        """Does THIS build have a Cell Notes panel at all (switch ON)?  One probe of the Shifts page, the script, the notes page and CellLabels; ``self.feature`` is the answer.
        A build without it (the RED build) fails every case that needs it with ONE clear message instead of a trail of follow-up errors."""
        w = PERSONAS["writer"]
        page = self.page(w, "probe")
        ui.goto(page, self.shifts_url())
        facts = page.evaluate("""() => ({ api: typeof window.CalendarCellNotes, enabled: !!document.querySelector('[data-annotations-enabled]'), markers: document.querySelectorAll('.cal-notes-marker').length,
            scripts: Array.from(document.scripts).map(s => (s.getAttribute('src') || '').split('?')[0]).filter(x => x.indexOf('calendar-') >= 0 && x.indexOf('annotation') >= 0 || x.indexOf('cell-notes') >= 0) })""")
        q = self.anchor_q(self.scope, "header", self.d["d1"], 0)
        facts["notesPageStatus"] = self.page_get(page, self.notes_url(self.scope, "header", self.d["d1"], 0), deliberate=(404,))["status"]
        facts["cellLabelsStatus"] = self.page_get(page, API + "CellLabels?" + q, deliberate=(404,))["status"]
        try:
            facts["scriptBytes"] = len(ui.served_text(SCRIPT))
        except RuntimeError as ex:
            facts["scriptBytes"] = str(ex)
        self.feature = facts["api"] == "object"
        self.ev["featureProbe"] = facts
        self.drop_page(w, "probe")
        return self.feature

    def require_feature(self, page):
        """Fail fast (one clear message) on a build whose page has no panel script: every ON case would otherwise wait for nothing."""
        t = page.evaluate("() => typeof window.CalendarCellNotes")
        if t != "object":
            raise AssertionError(f"the Cell Notes script is not on the page (typeof window.CalendarCellNotes is '{t}'): this build has no Cell Notes panel")

    def marker_sel(self, kind, date, row=None):
        if kind == "header":
            return f'th.excel-calendar__header-day[data-date="{date}"] .cal-notes-marker'
        return f'.excel-calendar__cell[data-row-id="{row}"][data-date="{date}"] .cal-notes-marker'

    def cell_sel(self, row, date):
        return ui.cell_selector(row, date)

    def open_by_marker(self, page, kind, date, row=None, timeout=10000):
        """A real press on the marker of a cell (it exists only where the cell already has notes).  -> the loaded panel state."""
        self.require_feature(page)
        sel = self.marker_sel(kind, date, row)
        if row:
            ui.reveal_row(page, row)
        for attempt in (1, 2):
            try:
                loc = page.locator(sel).first
                loc.scroll_into_view_if_needed()
                loc.click()
                page.wait_for_selector(ASIDE + ":not([hidden])", timeout=timeout if attempt == 2 else 5000)
                break
            except (PlaywrightTimeout, PlaywrightError) as ex:
                if attempt == 2:
                    raise AssertionError(f"a press on the marker {sel} opened no panel (the grid may have refreshed under the press twice): {str(ex)[:120]}")
                self.note("marker-press-retry", sel=sel)
        return self.wait_loaded(page)

    def press_add(self, page):
        """A real press on the panel's add button; waits for the editor.  The grid / panel refresh that follows a save can replace the button under a press
        (the harness has met this before: 'a refresh swallows a press'): ONE more press is made when no editor appeared, and each swallowed press is recorded."""
        for attempt in (1, 2):
            page.click(ASIDE + " [data-act=add]")
            try:
                page.wait_for_selector("#calNoteText", timeout=6000 if attempt == 1 else 15000)
                return
            except PlaywrightTimeout:
                if attempt == 2:
                    raise
                self.note("press-swallowed", what="add", attempt=attempt)

    def open_by_key(self, page, row, date, timeout=10000):
        """Shift+F2 with the keyboard focus on a grid cell (a td has tabindex 0)."""
        self.require_feature(page)
        ui.reveal_row(page, row)
        sel = self.cell_sel(row, date)
        page.locator(sel).first.scroll_into_view_if_needed()
        page.focus(sel)
        page.keyboard.press("Shift+F2")
        page.wait_for_selector(ASIDE + ":not([hidden])", timeout=timeout)
        return self.wait_loaded(page)

    def close_panel(self, page):
        """Escape inside the panel until it is closed (a dirty editor would ask: the callers that make one dismiss it themselves)."""
        if page.evaluate("() => !!document.getElementById('calCellNotesAside') && !document.getElementById('calCellNotesAside').hidden"):
            page.keyboard.press("Escape")
            try:
                ui.wait_fn(page, CLOSED_JS, timeout=4000)
            except PlaywrightTimeout:
                page.evaluate("() => { const a = document.getElementById('calCellNotesAside'); const b = a && a.querySelector('[data-act=close]'); if (b) b.click(); }")
                ui.wait_fn(page, CLOSED_JS, timeout=4000)

    def note_by_id(self, state, nid):
        for n in state["notes"]:
            if n["id"] == nid:
                return n
        return None

    # ---- languages ------------------------------------------------------------------------------------------------------
    def restore_languages(self):
        """Put every persona's stored language back to what it was before the run (None cannot be stored: a plain login stores what ``afterLogin`` shows)."""
        out = {}
        for persona, rec in self.langs.items():
            uid = db.user_id(persona)
            target = rec.get("initial") or rec.get("afterLogin") or "en-US"
            now = preferred_language(uid)
            out[persona] = {"initial": rec.get("initial"), "target": target, "before": now}
            if now != target:
                for attempt in (1, 2, 3):                 # a busy host may time a request out: up to three tries, each a fresh session
                    try:
                        context, page = self.ctx.login(persona)
                        try:
                            set_culture(context, target)
                            page.goto(ui.base() + "/My", wait_until="domcontentloaded", timeout=60000)
                            db.wait_for(lambda: preferred_language(uid) == target, timeout=20.0, interval=0.5, what=f"the stored language of {persona} to read {target}")
                        finally:
                            self.ctx.close_context(context, f"ui04 language restore {persona}")
                        out[persona].pop("error", None)
                        break
                    except Exception as ex:  # noqa: BLE001 - recorded; the run fails below when it did not work out
                        out[persona]["error"] = f"attempt {attempt}: {err1(ex)}"
                out[persona]["after"] = preferred_language(uid)
            else:
                out[persona]["after"] = now
        self.ev["languages"] = out
        return out

    # ---- clean-up --------------------------------------------------------------------------------------------------------
    def remove_fixtures(self):
        """Every row this run wrote: the notes and revisions created after the run started (ids above the starting maximum), children first."""
        label = self.label
        new_notes = db.q("SELECT Id, Text FROM CalendarCellNotes WHERE Id > ?", (self.max_note,))
        foreign = [n["Id"] for n in new_notes if label not in str(n["Text"])]
        ids = [n["Id"] for n in new_notes]
        removed = {"revisions": 0, "notes": 0}
        if ids:
            marks = ",".join("?" for _ in ids)
            removed["revisions"] = db.fixture_write(f"DELETE FROM CalendarCellNoteRevisions WHERE CellNoteId IN ({marks})", tuple(ids), label=label)[0]
        new_revs = db.q("SELECT Id FROM CalendarCellNoteRevisions WHERE Id > ?", (self.max_rev,))
        if new_revs:
            db.fixture_write("DELETE FROM CalendarCellNoteRevisions WHERE Id > ?", (self.max_rev,), label=label)
        if ids:
            marks = ",".join("?" for _ in ids)
            removed["notes"] = db.fixture_write(f"DELETE FROM CalendarCellNotes WHERE Id IN ({marks})", tuple(ids), label=label)[0]
        self.ev["cleanupRemoved"] = removed
        return {"notes": db.count("CalendarCellNotes", "Id > ?", (self.max_note,)),
                "revisions": db.count("CalendarCellNoteRevisions", "Id > ?", (self.max_rev,)),
                "unlabelledNotes": len(foreign)}


def counts():
    return {t: db.count(t) for t in TABLES}


def identity(test_file):
    """Who ran: the sha256 of the test file and the HEAD of the harness checkout (``summary.json`` only names the app build)."""
    out = {"testFile": os.path.basename(test_file)}
    with open(test_file, "rb") as f:
        out["testSha256"] = hashlib.sha256(f.read()).hexdigest()
    here = os.path.dirname(test_file)
    out["moduleSha256"] = {}
    for name in ("ui04_kit.py", "ui04_cases_ab.py", "ui04_cases_cde.py", "ui04_cases_fghi.py"):
        path = os.path.join(here, name)
        if os.path.isfile(path):
            with open(path, "rb") as f:
                out["moduleSha256"][name] = hashlib.sha256(f.read()).hexdigest()
    try:
        head = subprocess.run(["git", "-C", REPO, "rev-parse", "HEAD"], capture_output=True, text=True, timeout=30)
        dirty = subprocess.run(["git", "-C", REPO, "status", "--porcelain", "--untracked-files=no"], capture_output=True, text=True, timeout=30)
        out["harnessHead"] = head.stdout.strip() or None
        out["harnessDirty"] = bool(dirty.stdout.strip()) if dirty.returncode == 0 else None
    except (OSError, subprocess.SubprocessError) as ex:
        out["harnessHead"] = None
        out["harnessIdentityError"] = err1(ex)
    return out
