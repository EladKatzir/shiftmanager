"""LEG-03 phase B - browser E2E of "Legacy person text entries (type B, QuickEntry): read-only details + the existing manage actions, from every calendar view"
(feature switch ``FF_CALENDAR_ANNOTATIONS``).

With the switch ON a click on the BODY of a legacy person note - the grey text chip of Shifts By Person and Chores, the note badge of Shifts By Shift
(also under a tab), On-Call (one area and "all areas"), Overview (also the "inactive" filter) and Team - opens the read-only details popover (titled "Legacy
note" / "הערה ישנה"), from ``GET /Api/Calendar/Annotations/LegacyNote?type=B&id=&scope=`` with the grid's own scope (``data-legacy-note-scope``) or the badge's
own (``data-legacy-scope``, On-Call "all areas").  The popover holds a Delete button (two steps) only when the server says ``actions.canDelete``, and the chip's
own x is offered by the same per-viewer rule.  With the switch OFF nothing of this exists.

Cases (each is a ``Section`` list: a failure is recorded and the run continues, so a RED build lists everything that is missing):

* ``A``  switch OFF: no ``data-legacy-*`` anywhere, a click on a chip / badge opens nothing and requests nothing, Overview and Team load no details script,
         ``LegacyNote`` answers 404 for everything, the delete RULE of the server (``DeleteTextEntry``: own row, own note, assign tier) per persona.  The
         grid markup of nine views is hashed (``offBaseline``); ``--arg compare=<other build's evidence json>`` compares it with a run on the build BEFORE
         LEG-03 (strict: the OFF markup must be byte-identical).
* ``B``  switch ON, per view (By Person, By Shift, By Shift under a tab, Chores, On-Call area, On-Call all areas, Overview, Overview "inactive", Team): the
         element carries the note id (and, in "all areas", its own scope); a press requests ``LegacyNote?type=B&id=&scope=`` with the right scope -> 200 +
         ``Cache-Control: no-store``; the popover shows the subject, the text (hostile markup as TEXT), the author and the time, titled "Legacy note"; no
         other editor / panel opens next to it; a chip's own x deletes without opening it.
* ``C``  the four ways out (Escape, close button, a press outside, a grid refresh - synthetic and a real in-place one) for a chip and a badge of every view:
         ``document.activeElement`` is the opener (``lastFocusReturn()`` only as an extra).
* ``D``  delete parity per persona (Employee, Lead, BRDirector, Assigner as the "not offered" control, a switched GroupUser / Mil member, a Director of
         another desk on Team): the chip x, the popover Delete and ``canDelete`` are offered exactly when the real ``DeleteTextEntry`` allows it (the verdict
         is probed on a twin note) and never answer 403 after an offered action.
* ``E``  delete from a badge: confirmation step, toast, the note is gone, the focus after the refresh; a failed delete; a double click on the confirming
         Delete over other chips; the Enter key held on the confirm.
* ``F``  non-live holders: On-Call and By Shift with an active Draft (a staged-only holder's note is plain text, By Person opens the same note), a note
         under a deactivated tab (readable, read-only).
* ``G``  security probes through the browser session: ``onduty:all`` 400, an edited ``data-legacy-scope`` 404 like an unknown id, a viewer of one area, another
         molecule / desk / Project 404 (never 403), anonymous 401.
* ``H``  legacy look: the box of the chip and the badge unchanged against the switch OFF, in light, dark and RTL, contrast, axe on the popover and a cell, English
         and Hebrew, 1440 and 412 px; touch emulation (the bottom sheet's x follows ``data-removable``).
* ``I``  the served minified script holds the new code's string literals.

Fixtures: every note is created through the app (``POST /Api/Calendar/QuickAddTextEntry``), a live assignment through ``AssignEmployee``, a duty through
``QuickAddOnDuty``, a Draft through ``EnterDraft`` + the staging handlers.  Raw ``db.fixture_write`` only where the product has no path: the note on a
deactivated person (the app refuses to write one), the deactivated tab, and the labelled deletes of the cleanup.  Everything the run creates is removed
again; the digest of the tables it can write (``TABLES``) is the same before and after.

Run: ``run_e2e.py [--lane N] --only "leg03*" [--arg compare=<evidence json of the other build>] [--arg cases=A,B]`` (opt-in; ``cases`` is for development:
a run that names cases is not a verdict).  Messages hold ASCII only (the console is not UTF-8).
"""
import hashlib
import json
import os
import re
import subprocess
import urllib.parse

import common
import db
import evt_details_kit as K
import scn
import ui
from playwright.sync_api import TimeoutError as PlaywrightTimeout

from probe_kit import Section as _Section
from probe_kit import check, preferred_language, restore_preferred_language, set_culture


class Section(_Section):
    """``probe_kit.Section`` that also records an AttributeError / IndexError / OSError of a check (a RED build lacks the markup the check reads):
    the run continues and lists everything that is wrong.  A harness refusal (ConfigError) and a Skip / Inconclusive still abort."""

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
          "DraftAnnotationChanges", "Chores"]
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
    focusInside: p.contains(document.activeElement), docOverflowX: document.documentElement.scrollWidth > document.documentElement.clientWidth }; }"""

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
        page = self.actor(persona)
        if override:
            return scn.post_override(page, url, body)
        return scn.brief(ui.api_post(page, url, body))

    def open_page(self, persona, key, page=None, expect_ok=True, url=None):
        """Navigate ``persona``'s view page to the view ``key``; -> (served html, facts).  ``expect_ok=False``: a persona without the page / grid gets ``facts['grid']`` False."""
        page = page or self.page(persona)
        resp = ui.goto(page, url or self.view_url(key), expect_ok=expect_ok)
        html = resp.text() if resp is not None else ""
        try:
            page.wait_for_selector(".excel-calendar__cell", state="attached", timeout=30000 if expect_ok else 12000)
        except PlaywrightTimeout:
            if expect_ok:
                raise
        return html, page.evaluate(FACTS_JS)

    def items(self, page):
        return page.evaluate(ITEMS_JS)

    # ---- fixtures --------------------------------------------------------------------------------------------------
    def add_note(self, name, author, user_id, date, text=None, hostile=False):
        body = f"{self.label} {name}" + (f" {text}" if text else "") + (f" {HOSTILE}" if hostile else "")
        assert len(body) <= 200, f"note text of '{name}' is {len(body)} characters (the endpoint's limit is 200)"
        res = self.api(author, "/Api/Calendar/QuickAddTextEntry", {"userId": user_id, "date": date, "text": body})
        nid = (res.get("json") or {}).get("textEntryId")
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
        """The persona's view page; ``owner_all`` is the Test Company owner with a selected desk (the only way to the On-Call "all areas" view, see ``case_b``)."""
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
            raise AssertionError(f"no point of {selector} can be pressed: {pick}")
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
        check(P, st["tabindex"] == "-1", f"{tag}: the opener carries tabindex={st['tabindex']!r}, the temporary tabindex=-1 is what keeps the focus on a plain element")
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
        self.ev["cleanupAnswers"] = answers
        out = {"notes": db.count("CalendarTextEntries", "Text LIKE ?", (like,)), "tabs": db.count("ShiftTabs", "NameEn LIKE ?", (like,))}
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
    def expect_popover(self, P, tag, got, t, nid, lang="en-US", delete=None):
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
        check(P, "T" in (j.get("createdAt") or "") and not re.search(r"(Z|[+-]\d\d:\d\d)$", j.get("createdAt") or ""), f"{tag}: createdAt {j.get('createdAt')!r} is not the UTC-without-offset form")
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
        for t in self.targets():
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
                self.expect_popover(PB, f"B {key}", got, t, nid, lang=facts["lang"], delete=(None if t["persona"] == "owner_all" else True))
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
                    self.case = "B"
                else:
                    page.keyboard.press("Escape")
                    self.wait_closed(page)
            if t["kind"] == "chip":
                with Section(PB, f"B/{key}/x"):
                    self.x_without_popover(PB, key, t, page)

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
    def insert_note(self, name, user_id, date, author_id, text=None):
        """A note the app would not let that author write (no note permission): a labelled insert, recorded in the evidence."""
        body = f"{self.label} {name}" + (f" {text}" if text else "")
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
                check(P, fs["onCell"], f"{tag}: after the refresh the focus is on {fs['active']} (cell present={fs['cellThere']}), expected the cell {focus_cell}")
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
            check(P, real["status"] in (200, 404) and (real["status"] == 200 or real["text"] == unknown["text"]),
                  f"D team_cross_desk: the cross-desk viewer's request answered {real['status']} {real['text'][:80]!r}, expected 200 or the same 404 as an unknown id")
    # ==== NEXT: more fixtures / cases are added below this line ====

    # ---- switch ----------------------------------------------------------------------------------------------------
    # (set_switch / switch_row come from the kit: they flip the flag through the Owner page and read the FeatureFlags row)


def counts():
    return {t: db.count(t) for t in TABLES}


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
    ev["port5198ListeningAtStart"] = bool(common.listening_pids(5198))
    before = after = None
    leftovers = None
    try:
        with Section(r.problems["setup"], "setup"):
            if initial:
                r.set_switch(False)
            before = db.table_digests(TABLES)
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
        after = db.table_digests(TABLES) if before is not None else None
        for context in r.contexts:
            ctx.close_context(context, "leg03 context")
        ev["finalSwitch"] = r.switch_row()
        ev["port5198ListeningAtEnd"] = bool(common.listening_pids(5198))
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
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
    ev["problems"] = problems
    ev["pageErrors"] = r.page_errors
    ev["dialogs"] = r.dialogs
    ctx.save("evidence", ev)
    sha7 = (ctx.cfg.build_sha or "unknown")[:7]
    summary = {c: v["result"] for c, v in cases.items()}
    assert not problems, f"{len(problems)} problem(s) on build {sha7} (cases: " + ", ".join(f"{c}={s}" for c, s in summary.items()) + "):\n  - " + "\n  - ".join(problems[:90])
    return {"build": sha7, "cases": summary, "cleanup": leftovers, "findings": len(ev["findings"])}
