"""LEG-01 phase B - browser E2E of "Legacy Note details for A (day notes)" (feature switch ``FF_CALENDAR_ANNOTATIONS``).

With the switch ON the legacy day-note chips of the Shifts date header and the day-notes panel are labelled as legacy
(class ``excel-calendar__day-note--legacy`` / ``cal-day-notes--legacy``, tooltip first line "Legacy note", panel title "Legacy day
notes", trigger aria-label "Legacy day notes for ..."), a click on a chip opens the panel, and ``GET /Api/Calendar/Annotations/LegacyNote``
(``type=A``) returns one day note's details.  With the switch OFF nothing of the above exists (the markup is today's).

Cases (each is a ``Section`` list: a failure is recorded and the run continues, so a RED build lists everything that is missing):

* ``A`` - switch OFF baseline: chips, trigger and panel are today's (no ``--legacy`` class, no ``data-annotations-enabled``, the
  plain "Day notes" labels), a chip click opens nothing, ``LegacyNote`` answers 404 for everything (malformed included), the five
  calendar pages (Shifts by person / by shift, Chores, On-Call, Overview, Team) load without any annotation marker, and a refused delete
  is refused.  The header / panel / page markup is hashed (``offBaseline``); ``--arg compare=<other build's evidence json>`` compares the
  hashes with the other build's (the OFF markup must be byte-identical across the LEG-01 change).
* ``B`` - switch ON: the chips and trigger are labelled, a chip click opens the "Legacy day notes" panel (dashed rows), Escape returns
  the focus to the trigger, the keyboard path through the trigger works, "+N" overflow, panel scroll with many notes, the deactivated-tab
  badge, the deleted-author label, tab semantics ("All" shows every tab's notes, a real tab only its own), header geometry ON vs OFF.
* ``C`` - the ``LegacyNote`` contract: 200 shape + ``Cache-Control: no-store``, 401 anonymous, 400 malformed, 404 for another
  molecule / Project / tab (never 403), types B and C answer 404 on this head.
* ``D`` - delete rule: the x offered per persona with the switch ON equals the one with the switch OFF, ``canDelete`` equals the
  offered x, the server refuses the others (403, note kept), a real click on the x deletes (author, then an AssignShifts holder).
* ``E`` - review Minor 3: a persona who SWITCHED desk (``group1``: desk 1 -> desk 6; ``mil1`` control: desk 1 -> desk 2): the offered
  action (``LegacyNote`` ``canDelete``) equals the real ``DeleteDayNote`` verdict.
* ``F`` - review Minor 2: a date header with BOTH a new Free Text band (created through ``POST /Api/Calendar/Annotations/FreeText``)
  and legacy chips: the band comes before the chips, both readable, no overlap.
* ``T`` - the Tech calendar (owner decision: a day note WITHOUT a job type is the Tech calendar's note, NULL is a value, not "unkeyed"):
  molecule 6 "Shikma" (Type Tech), notes written through the app by ``lead.pm.yekev`` (AssignShifts on the molecule) and ``emp.tech.pie``
  (note permission only, another desk of the molecule).  Switch OFF: today's chips / panel / 404 / refused delete, the Tech page hashed into
  ``offBaseline`` for ``--arg compare=``.  Switch ON: chips and panel legacy, the grid scope is ``shifts:6:tech``, every desk of the
  molecule sees every note, ``LegacyNote`` answers 200 through the Tech scope only (404 through a job-typed scope of the same molecule, another
  molecule's scope, a tab scope, a viewer who cannot see the molecule, and a job-typed note through a Tech scope), the offered x ON == OFF ==
  the rule (author / AssignShifts holder), ``canDelete`` == offered, refusals (403, note kept), real x clicks as the author and as a non-author
  AssignShifts holder, and ``QuickAddDayNote`` refuses a job type on a Tech molecule and none on a job-typed molecule (400, nothing stored).
* ``H`` - English and Hebrew (RTL), 1440 and 412 px, light and dark: chip look, contrast, panel, axe on the header cell and on the open
  panel, screenshots.

Fixtures: every day note is created through the app's own endpoint ``POST /Api/Calendar/QuickAddDayNote`` (it always inserts; empty
text is rejected, deletion is ``POST /Api/Calendar/DeleteDayNote``).  Raw ``db.fixture_write`` only where no product path exists:
the deactivated tab (a ``QA-`` tab inserted with IsActive = 0), the deleted author (``CreatedByUserId`` set to NULL) and removing the
Free Text rows (the app only clears the text and keeps the row).  Cleanup: the app's delete endpoint, then labelled deletes; a
before/after digest of the seven annotation tables in ``TABLES`` (CalendarDayNotes, ShiftTabs, CalendarFreeTexts, CalendarFreeTextRevisions,
CalendarCellNotes, CalendarCellNoteRevisions, DraftAnnotationChanges) must show no difference.  What the digest does not cover and the run does
not remove: the shared second-tenant fixture of case ``C6`` (``fixtures/make_second_tenant.py``: Project / Area / Molecule / desk / manager;
idempotent, shared with BV-13d and P0-07) - it stays in the throw-away DB copy, like every other row the app itself writes (audit, notifications).

Run: ``run_e2e.py [--lane N] --only "leg01*"`` (opt-in; needs the switch row to be flippable through the Owner page).
Messages hold ASCII only (the console is not UTF-8).
"""
import hashlib
import json
import os
import re
import subprocess
import urllib.parse
import xml.etree.ElementTree as ET

import common
import db
import scn
import set_switch
import ui
from fixtures import make_second_tenant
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

TAGS = ("leg-01", "legacy-notes", "day-notes", "annotations", "axe", "tech-calendar")
DEFAULT = False

FLAG = "FF_CALENDAR_ANNOTATIONS"
REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
TABLES = ["CalendarDayNotes", "ShiftTabs", "CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes",
          "CalendarCellNoteRevisions", "DraftAnnotationChanges"]
CASES = ("setup", "A", "B", "C", "D", "E", "F", "T", "H")
PERSONAS_D = ("moladmin_oren", "emp_tz_alhut", "alhut1_tzafona", "mgr_alhut_tz", "assigner_oren", "kabar_tzafona", "group1", "nogrants")
ENDPOINT = "/Api/Calendar/Annotations/LegacyNote"
# the Tech calendar (molecule 6): seeded personas, each addressed by its e-mail
TECH_LEAD = "lead.pm.yekev@test"          # Manager, desk Yekev: WriteOverviewNotes + AssignShifts on molecule 6
TECH_EMP = "emp.tech.pie@test"            # Employee, desk Pie: WriteOverviewNotes on molecule 6, no AssignShifts
TECH_KABAR = "kabar.yekev@test"           # BRDirector, desk Yekev: AssignShifts on molecule 6
TECH_ASSIGNER = "assigner.pie@test"       # Assigner, desk Pie: WriteOverviewNotes on molecule 6, no AssignShifts there
PERSONAS_T = (TECH_LEAD, TECH_EMP, TECH_KABAR, TECH_ASSIGNER)
TECH_NOTES = ("T1", "T2", "TD1", "TD2")
AA = 4.5      # WCAG AA for normal text


# ------------------------------------------------------------------------------------------------------ resx strings
def _resx(name):
    root = ET.parse(os.path.join(REPO, "Resources", name)).getroot()
    return {d.get("name"): (d.findtext("value") or "") for d in root.iter("data")}


def _fmt_re(fmt):
    """'Legacy day notes for {0} ({1})' -> a regex that matches the formatted text."""
    parts = re.split(r"\{\d\}", fmt)
    return re.compile("^" + ".+?".join(re.escape(p) for p in parts) + "$", re.S)


def _needed(res, key):
    if key not in res:
        raise common.ConfigError(f"the resx of this checkout has no '{key}': run the harness from the LEG-01 checkout")
    return res[key]


# ------------------------------------------------------------------------------------------------------ page scripts
ROWS_JS = r"""() => {
  const out = {};
  document.querySelectorAll('template.excel-calendar__day-notes-template').forEach(t => {
    out[t.dataset.date] = Array.from(t.content.querySelectorAll('li.cal-day-notes__item')).map(li => ({
      id: Number(li.dataset.noteId), del: !!li.querySelector('.cal-day-notes__delete'),
      tab: ((li.querySelector('.cal-day-notes__tab') || {}).textContent || null), inactive: !!li.querySelector('.cal-day-notes__tab--inactive'),
      meta: ((li.querySelector('.cal-day-notes__meta') || {}).textContent || '').trim(),
      text: ((li.querySelector('.cal-day-notes__text') || {}).textContent || '').trim() }));
  });
  const chipX = Array.from(document.querySelectorAll('.excel-calendar__day-note-delete')).map(b => Number(b.dataset.noteId));
  return { rows: out, chipX: chipX, grid: !!document.querySelector('.excel-calendar') };
}"""

# colours: the effective (composited) background of an element, for the WCAG ratio
COLOR_JS = r"""
const parseColor = (s) => { const m = (s || '').match(/rgba?\(([^)]+)\)/); if (!m) return null; const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number);
  return [p[0], p[1], p[2], p.length > 3 ? p[3] : 1]; };
const effBg = (el) => { const layers = []; for (let e = el; e; e = e.parentElement) { const c = parseColor(getComputedStyle(e).backgroundColor);
    if (c && c[3] > 0) { layers.push(c); if (c[3] >= 1) break; } }
  let base = [255, 255, 255]; for (let i = layers.length - 1; i >= 0; i--) { const c = layers[i]; base = [0, 1, 2].map(k => c[k] * c[3] + base[k] * (1 - c[3])); } return base; };
const fgOf = (el, bg) => { const c = parseColor(getComputedStyle(el).color) || [0, 0, 0, 1]; return [0, 1, 2].map(k => c[k] * c[3] + bg[k] * (1 - c[3])); };
const pair = (el) => { if (!el) return null; const bg = effBg(el); return { fg: fgOf(el, bg), bg: bg }; };
"""

HEADER_JS = r"""(d) => {
""" + COLOR_JS + r"""
  const th = document.querySelector('th.excel-calendar__header-day[data-date="' + d + '"]');
  if (!th) return null;
  const rect = (e) => { const b = e.getBoundingClientRect(); return { l: b.left, t: b.top, r: b.right, b: b.bottom, w: b.width, h: b.height }; };
  const chips = Array.from(th.querySelectorAll('.excel-calendar__day-note'));
  const trigger = th.querySelector('.excel-calendar__day-notes-trigger');
  const band = th.querySelector('.cal-annot--header');
  const notes = th.querySelector('.excel-calendar__day-notes');
  const bandText = band && band.querySelector('.cal-annot__text');
  const cs = (e) => getComputedStyle(e);
  return {
    th: rect(th), dir: document.documentElement.dir, theme: document.documentElement.getAttribute('data-theme'),
    chips: chips.map(c => ({ legacy: c.classList.contains('excel-calendar__day-note--legacy'), title: c.getAttribute('title'), ariaHidden: c.getAttribute('aria-hidden'),
      text: ((c.querySelector('.excel-calendar__day-note-text') || {}).textContent || ''), delId: Number((c.querySelector('.excel-calendar__day-note-delete') || { dataset: {} }).dataset.noteId) || null,
      rect: rect(c), border: cs(c).borderTopStyle, borderStart: cs(c).borderInlineStartStyle, fontStyle: cs(c).fontStyle, fontSize: cs(c).fontSize, colors: pair(c.querySelector('.excel-calendar__day-note-text') || c) })),
    trigger: trigger && { aria: trigger.getAttribute('aria-label'), title: trigger.getAttribute('title'), label: trigger.textContent.trim(), tabIndex: trigger.tabIndex, expanded: trigger.getAttribute('aria-expanded') },
    band: band && { rect: rect(band), text: bandText ? bandText.textContent : '', colors: pair(bandText), edit: !!band.querySelector('.cal-annot__edit') },
    notesRect: notes && rect(notes),
    bandBeforeNotes: (band && notes) ? !!(band.compareDocumentPosition(notes) & Node.DOCUMENT_POSITION_FOLLOWING) : null,
    thead: (() => { const t = document.querySelector('.excel-calendar__header') || document.querySelector('thead'); return t ? t.offsetHeight : null; })(),
    token: (() => { const g = document.querySelector('.excel-calendar'); return g ? getComputedStyle(g).getPropertyValue('--excel-calendar-header-height').trim() : null; })(),
    root: (() => { const g = document.querySelector('.excel-calendar'); return g ? { enabled: g.hasAttribute('data-annotations-enabled'), scope: g.getAttribute('data-annotation-scope') } : null; })(),
    legacyClassAnywhere: !!document.querySelector('.excel-calendar__day-note--legacy, .cal-day-notes--legacy')
  };
}"""

PANEL_JS = r"""() => {
""" + COLOR_JS + r"""
  const p = document.getElementById('calDayNotesPanel'); if (!p) return null;
  const b = p.getBoundingClientRect(); const list = document.getElementById('calDayNotesList');
  const body = list ? (list.closest('.modal__body') || list.parentElement) : null;
  const rows = list ? Array.from(list.children) : [];
  const first = rows[0];
  return { cls: p.className, open: p.classList.contains('is-open'), rect: { l: b.left, t: b.top, r: b.right, b: b.bottom }, vw: innerWidth, vh: innerHeight,
    title: (document.getElementById('calDayNotesTitle') || {}).textContent, dateLabel: (document.getElementById('calDayNotesDate') || {}).textContent,
    role: p.getAttribute('role'), ariaModal: p.getAttribute('aria-modal'), labelledby: p.getAttribute('aria-labelledby'),
    rows: rows.map(li => ({ id: Number(li.dataset.noteId), dash: getComputedStyle(li).borderInlineStartStyle, del: !!li.querySelector('.cal-day-notes__delete'),
       tab: ((li.querySelector('.cal-day-notes__tab') || {}).textContent || null), inactive: !!li.querySelector('.cal-day-notes__tab--inactive'),
       meta: ((li.querySelector('.cal-day-notes__meta') || {}).textContent || '').trim(), text: ((li.querySelector('.cal-day-notes__text') || {}).textContent || '').trim() })),
    body: body ? { sh: body.scrollHeight, ch: body.clientHeight, oy: getComputedStyle(body).overflowY } : null,
    textColors: first ? pair(first.querySelector('.cal-day-notes__text')) : null, metaColors: first ? pair(first.querySelector('.cal-day-notes__meta')) : null,
    active: document.activeElement ? (document.activeElement.id || document.activeElement.className || document.activeElement.tagName) : null,
    bodyOverflow: document.body.style.overflow };
}"""

MARKERS_JS = r"""() => ({ enabled: !!document.querySelector('[data-annotations-enabled]'),
  legacy: !!document.querySelector('.excel-calendar__day-note--legacy, .cal-day-notes--legacy'),
  grid: !!document.querySelector('.excel-calendar'),
  html: (document.querySelector('.excel-calendar') || document.querySelector('main') || document.body).outerHTML })"""

GET_JS = """async (u) => { const r = await fetch(u, { credentials: 'same-origin', redirect: 'manual', headers: { 'X-Requested-With': 'XMLHttpRequest' } });
  return { status: r.status, cc: r.headers.get('cache-control'), ct: r.headers.get('content-type'), text: await r.text() }; }"""

DESK_JS = """async ([cid, ret]) => { const h = { 'Content-Type': 'application/x-www-form-urlencoded', 'X-Requested-With': 'XMLHttpRequest' };
  const tok = document.querySelector('input[name="__RequestVerificationToken"]'); if (tok) h['RequestVerificationToken'] = tok.value;
  const r = await fetch('/Api/SelectMemberCompany', { method: 'POST', headers: h, credentials: 'same-origin', redirect: 'manual', body: 'companyId=' + cid + '&returnUrl=' + encodeURIComponent(ret) });
  return { status: r.status, type: r.type }; }"""

STICKY_JS = r"""() => { const g = document.querySelector('.excel-calendar'); const td = document.querySelector('.excel-calendar__group-header td');
  const thead = g && g.querySelector('.excel-calendar__header');
  return td && thead ? { top: getComputedStyle(td).top, token: getComputedStyle(g).getPropertyValue('--excel-calendar-header-height').trim(), thead: thead.offsetHeight } : null; }"""

HIDE_BAND_CSS = ".cal-annot--header{display:none !important}"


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


def _ids_of(rows_by_date, date):
    return [r["id"] for r in rows_by_date.get(date, [])]


# ------------------------------------------------------------------------------------------------------ the run
class Run:
    def __init__(self, ctx):
        self.ctx = ctx
        self.ids = scn.Ids()
        i = self.ids
        self.w = db.clean_window(weeks=2)
        self.start = self.w.d(0)
        self.label = db.qa_label("leg01")
        self.en = _resx("SharedResources.resx")
        self.he = _resx("SharedResources.he-IL.resx")
        for key in ("Annotation_LegacyNote", "Annotation_LegacyDayNotes_PanelTitle", "Annotation_LegacyDayNotes_TriggerAriaLabel",
                    "Calendar_DayNotes_PanelTitle", "Calendar_DayNotes_TriggerAriaLabel", "Calendar_DayNote_UnknownAuthor", "Calendar_DayNote_TabInactive"):
            _needed(self.en, key)
            _needed(self.he, key)
        self.tab_geo = i.tab_geo
        self.tab_tacti = db.scalar("SELECT Id FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ? AND NameEn = 'Tacti'", (i.mol, i.jt))
        if self.tab_tacti is None:
            raise RuntimeError("the snapshot has no 'Tacti' tab in Oren / Alhut")
        self.uid = {a: db.user_id(a) for a in ("moladmin_oren", "emp_tz_alhut", "moladmin_ella", "group1", "mil1")}
        self.tech_mol = db.scalar("SELECT Id FROM Molecules WHERE Name = 'Shikma' AND Type = 1")
        self.tech_jt = db.scalar("SELECT Id FROM JobTypes WHERE Name = 'ProjectManager' AND MoleculeId = ?", (self.tech_mol,))
        if self.tech_mol is None or self.tech_jt is None:
            raise RuntimeError("the snapshot has no Tech molecule 'Shikma' with its 'ProjectManager' job type")
        absent = [p for p in PERSONAS_T if db.user_id(p) is None]
        if absent:
            raise RuntimeError(f"the snapshot lacks the Tech personas {absent}")
        self.problems = {c: [] for c in CASES}
        self.ev = {"build": ctx.cfg.build_sha, "window": self.w.record(), "label": self.label, "lane": common.LANE,
                   "otherLaneListening": bool(common.other_lane_listeners()) if hasattr(common, "other_lane_listeners") else None,
                   "cases": {}, "observations": [], "findings": [], "shots": [], "off": {}, "on": {}, "endpoint": {}, "matrix": {}, "desk": {},
                   "offBaseline": {}, "cleanup": {}}
        self.notes = {}              # name -> note id (created through the app's endpoint)
        self.extra_notes = []        # ids to remove in cleanup
        self.cleaner = {}            # note id -> the persona whose delete the cleanup uses (default moladmin_oren)
        self.tab_qa = None
        self.free_text_ids = []
        self.pages, self.page_errors, self.dialogs = {}, [], []
        self.contexts = []
        self.d = {n: self.w.d(k) for n, k in (("d1", 1), ("d2", 2), ("d3", 3), ("d4", 4), ("d5", 5), ("d6", 6), ("w2", 9), ("w3", 10))}
        self.switch_on = False
        self.initial_switch = None
        self.off_header_metrics = None

    # ---- logging / pages ---------------------------------------------------------------------------------
    def note(self, what, **kw):
        self.ev["observations"].append({"what": what, **kw})

    def finding(self, text, **kw):
        self.ev["findings"].append({"text": text, **kw})

    def url(self, tab=0, mode="user", mol=None, jt=None, start=None):
        i = self.ids
        return f"/Calendar/Shifts?Start={start or self.start}&Mode={mode}&MoleculeId={mol or i.mol}&JobTypeId={jt or i.jt}&Tab={tab}"

    def tech_url(self, mode="user", start=None, tab=0):
        """The Tech calendar (molecule 6): no JobTypeId - a Tech molecule resolves none."""
        return f"/Calendar/Shifts?Start={start or self.start}&Mode={mode}&MoleculeId={self.tech_mol}&Tab={tab}"

    def page(self, persona, **ctx_kw):
        key = (persona, tuple(sorted(ctx_kw.items())))
        if key not in self.pages:
            context, page = self.ctx.login(persona, **ctx_kw)
            page.on("pageerror", lambda e, p=persona: self.page_errors.append(f"{p}: {common.redact(str(e))[:200]}"))
            page.on("dialog", lambda d, p=persona: (self.dialogs.append(f"{p}: {d.type}: {common.redact(d.message)[:120]}"), d.dismiss()))
            self.pages[key] = (context, page)
        return self.pages[key][1]

    def actor(self, persona):
        """The persona's page parked on the (reload-free) Shifts calendar, for API calls."""
        page = self.page(persona)
        if ui.path_of(page.url) != "/Calendar/Shifts":
            ui.goto(page, self.tech_url() if persona in PERSONAS_T else self.url())
        return page

    def api(self, persona, url, body):
        return ui.api_post(self.actor(persona), url, body)

    def get(self, page, path):
        raw = page.evaluate(GET_JS, path)
        res = {"status": raw["status"], "cc": raw["cc"], "ct": raw["ct"], "text": raw["text"], "json": None}
        try:
            res["json"] = json.loads(raw["text"]) if raw["text"].strip() else None
        except ValueError:
            pass
        return res

    def legacy(self, page, nid, scope=None, type_="A"):
        scope = scope if scope is not None else f"shifts:{self.ids.mol}:{self.ids.jt}"
        return self.get(page, f"{ENDPOINT}?type={type_}&id={nid}&scope={scope}")

    def read(self, persona, tab=0, mol=None, start=None, mode="user", tech=False):
        page = self.page(persona)
        path = self.tech_url(mode=mode, start=start, tab=tab) if tech else self.url(tab=tab, mol=mol, start=start, mode=mode)
        resp = ui.goto(page, path, expect_ok=False)
        data = page.evaluate(ROWS_JS)
        data["status"] = resp.status if resp is not None else None
        return page, data

    def offered(self, data):
        ids = {r["id"] for rows in data["rows"].values() for r in rows if r["del"]}
        ids |= {x for x in data["chipX"] if x}
        return sorted(ids)

    # ---- switch ------------------------------------------------------------------------------------------
    @staticmethod
    def switch_row():
        rows = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
        return None if not rows else bool(rows[0]["IsEnabled"])

    def set_switch(self, on):
        res = set_switch.set_flag(self.ctx.browser, FLAG, on)
        row = self.switch_row()
        self.note("switch", want=on, changed=res.get("changed"), dbIsEnabled=row)
        if row != on:
            raise AssertionError(f"SM_DB says {FLAG} IsEnabled={row} after the Owner page saved {on}")
        self.switch_on = on

    # ---- fixtures ----------------------------------------------------------------------------------------
    def add_note(self, name, persona, date, text, tab=None, mol=None, jt="x"):
        i = self.ids
        res = self.api(persona, "/Api/Calendar/QuickAddDayNote",
                       {"date": date, "text": f"{self.label} {text}", "moleculeId": mol or i.mol, "jobTypeId": i.jt if jt == "x" else jt, "tabId": tab})
        nid = (res["json"] or {}).get("dayNoteId")
        if res["status"] != 200 or not nid:
            raise AssertionError(f"QuickAddDayNote '{name}' as {persona} answered {res['status']}: {res['body'][:160]}")
        self.notes[name] = nid
        self.extra_notes.append(nid)
        self.cleaner[nid] = TECH_LEAD if (mol or i.mol) == self.tech_mol else "moladmin_oren"
        return nid

    def make_fixtures(self):
        d = self.d
        i = self.ids
        long_text = "all-level note by oren with a fairly long text so that the chip preview has to truncate it"
        self.add_note("N1", "moladmin_oren", d["d1"], "N1 " + long_text)
        self.add_note("N2", "moladmin_oren", d["d1"], "N2 Geo tab note", tab=self.tab_geo)
        self.add_note("N3", "emp_tz_alhut", d["d1"], "N3 Tacti tab note by the employee", tab=self.tab_tacti)
        self.add_note("N4", "moladmin_oren", d["d2"], "N4 Geo only", tab=self.tab_geo)
        now = "2026-12-12 00:00:00"
        rc, tid = db.fixture_write(
            "INSERT INTO ShiftTabs (Color, CreatedAt, CreatedByUserId, IsActive, JobTypeId, MoleculeId, NameEn, NameHe, PrioritizeCompanyUsers, SortOrder, UpdatedAt) "
            "VALUES (NULL, ?, NULL, 0, ?, ?, ?, ?, 0, 99, NULL)", (now, i.jt, i.mol, f"{self.label}-tab", f"{self.label}-tab"), label=self.label)
        self.tab_qa = tid
        self.add_note("N5", "moladmin_oren", d["d3"], "N5 on a deactivated tab", tab=self.tab_qa)
        self.add_note("N6", "emp_tz_alhut", d["d4"], "N6 by a user who is gone")
        db.fixture_write("UPDATE CalendarDayNotes SET CreatedByUserId = NULL WHERE Id = ?", (self.notes["N6"],), label=self.label)
        self.add_note("N7", "moladmin_oren", d["d4"], "N7 plain")
        for k in range(1, 9):
            self.add_note(f"P{k}", "moladmin_oren", d["d5"], f"P{k} many notes on one day")
        self.add_note("D1", "emp_tz_alhut", d["d6"], "D1 own note, deleted by its author")
        self.add_note("D2", "emp_tz_alhut", d["d6"], "D2 deleted by an AssignShifts holder")
        self.add_note("M2", "moladmin_ella", d["d1"], "M2 other molecule", mol=i.mol2)
        self.ev["fixtures"] = dict(self.notes, qaTab=self.tab_qa)

    def remove_fixtures(self):
        answers = []
        existing = {r["Id"] for r in db.q("SELECT Id FROM CalendarDayNotes WHERE Text LIKE ?", (f"{self.label}%",))}
        mine = [n for n in self.extra_notes if n in existing]
        if mine:
            try:
                for nid in mine:
                    r = self.api(self.cleaner.get(nid, "moladmin_oren"), "/Api/Calendar/DeleteDayNote", {"noteId": nid})
                    answers.append({"delete": nid, "status": r["status"]})
            except Exception as ex:  # noqa: BLE001 - recorded: the labelled deletes below still run
                answers.append({"appCleanupFailed": err1(ex)})
        for nid in sorted({r["Id"] for r in db.q("SELECT Id FROM CalendarDayNotes WHERE Text LIKE ?", (f"{self.label}%",))}):
            db.fixture_write("DELETE FROM CalendarDayNotes WHERE Id = ?", (nid,), label=self.label)
        for fid in self.free_text_ids:
            db.fixture_write("DELETE FROM CalendarFreeTexts WHERE Id = ?", (fid,), label=self.label)       # revisions cascade
        if self.tab_qa is not None:
            db.fixture_write("DELETE FROM ShiftTabs WHERE Id = ?", (self.tab_qa,), label=self.label)
        self.ev["cleanupAnswers"] = answers
        return {"dayNotes": db.count("CalendarDayNotes", "Text LIKE ?", (f"{self.label}%",)),
                "tabs": db.count("ShiftTabs", "NameEn LIKE ?", (f"{self.label}%",)),
                "freeTexts": db.count("CalendarFreeTexts", "Text LIKE ?", (f"{self.label}%",)) + sum(
                    db.count("CalendarFreeTexts", "Id = ?", (f,)) for f in self.free_text_ids)}

    # ---- A: switch OFF baseline -----------------------------------------------------------------------------
    def case_a(self):
        P = self.problems["A"]
        i, d = self.ids, self.d
        en = self.en
        with Section(P, "A1/header-off"):
            page, data = self.read("moladmin_oren")
            check(P, data["status"] == 200 and data["grid"], f"A1: the Shifts grid did not load ({data['status']})")
            h = page.evaluate(HEADER_JS, d["d1"])
            self.ev["off"]["header"] = h
            check(P, h is not None, "A1: no header cell for d1")
            check(P, h["chips"] and not any(c["legacy"] for c in h["chips"]), "A1: a header chip carries the legacy class with the switch OFF")
            check(P, not h["legacyClassAnywhere"], "A1: a legacy class exists somewhere on the page with the switch OFF")
            check(P, not (h["root"] or {}).get("enabled"), "A1: data-annotations-enabled is on the grid root with the switch OFF")
            check(P, all(not (c["title"] or "").startswith(en["Annotation_LegacyNote"]) for c in h["chips"]), "A1: a chip tooltip starts with 'Legacy note' with the switch OFF")
            check(P, h["trigger"] is not None and re.match(r"^Day notes for ", h["trigger"]["aria"] or ""), f"A1: the trigger aria-label is not the plain one: {h['trigger']}")
            check(P, h["band"] is None, "A1: a Free Text band is rendered with the switch OFF")
            sticky = page.evaluate(STICKY_JS)
            check(P, sticky is not None and sticky["top"] == sticky["token"] == f"{round(sticky['thead'])}px", f"A1: the sticky group-header offset is not the header height: {sticky}")
            self.off_header_metrics = {"thead": h["thead"], "token": h["token"], "chipH": h["chips"][0]["rect"]["h"] if h["chips"] else None,
                                       "chipW": h["chips"][0]["rect"]["w"] if h["chips"] else None, "sticky": sticky}
        with Section(P, "A2/panel-off"):
            page = self.page("moladmin_oren")
            page.click(f'.excel-calendar__day-notes-trigger[data-date="{d["d1"]}"]')
            page.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
            pn = page.evaluate(PANEL_JS)
            self.ev["off"]["panel"] = pn
            check(P, pn["title"] == en["Calendar_DayNotes_PanelTitle"], f"A2: panel title '{pn['title']}' is not '{en['Calendar_DayNotes_PanelTitle']}'")
            check(P, "cal-day-notes--legacy" not in pn["cls"], "A2: the panel has the legacy class with the switch OFF")
            check(P, all(r["dash"] != "dashed" for r in pn["rows"]), "A2: a panel row has a dashed start border with the switch OFF")
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => !document.getElementById('calDayNotesPanel').classList.contains('is-open')", timeout=4000)
        with Section(P, "A3/chip-click-off"):
            page = self.page("moladmin_oren")
            page.click(".excel-calendar__day-note .excel-calendar__day-note-text")
            opened = ui.observe(page, "() => document.getElementById('calDayNotesPanel').classList.contains('is-open')", ms=1500)
            check(P, not opened, "A3: a click on a plain chip opened the panel with the switch OFF")
        with Section(P, "A4/endpoint-off"):
            page = self.page("moladmin_oren")
            n1 = self.notes["N1"]
            cases = {"valid": f"{ENDPOINT}?type=A&id={n1}&scope=shifts:{i.mol}:{i.jt}", "typeB": f"{ENDPOINT}?type=B&id={n1}&scope=shifts:{i.mol}:{i.jt}",
                     "malformedId": f"{ENDPOINT}?type=A&id=abc&scope=shifts:{i.mol}:{i.jt}", "noParams": ENDPOINT, "badType": f"{ENDPOINT}?type=Z&id={n1}&scope=shifts:{i.mol}:{i.jt}"}
            got = {}
            for k, u in cases.items():
                r = self.get(page, u)
                got[k] = r["status"]
                check(P, r["status"] == 404, f"A4: LegacyNote '{k}' answered {r['status']} with the switch OFF (expected 404)")
            self.ev["off"]["endpoint"] = got
            anon = self.ctx.new_context()
            try:
                a = anon.request.get(self.ctx.base + f"{ENDPOINT}?type=A&id={n1}&scope=shifts:{i.mol}:{i.jt}", max_redirects=0)
                self.ev["off"]["endpointAnonymous"] = a.status
                check(P, a.status == 401, f"A4: an anonymous LegacyNote request answered {a.status} with the switch OFF (expected 401)")
            finally:
                self.ctx.close_context(anon, "anonymous OFF")
        with Section(P, "A5/pages-off"):
            self.off_pages()
        with Section(P, "A6/refused-delete-off"):
            self.refused_delete("OFF", P)

    PAGES_OFF = ("shifts_user", "shifts_shift", "chores", "oncall", "overview", "team")

    def page_paths(self):
        i, s = self.ids, self.start
        return {"shifts_user": self.url(mode="user"), "shifts_shift": self.url(mode="shift"), "chores": f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}",
                "oncall": f"/Calendar/OnCall?Start={s}", "overview": f"/Calendar/Overview?Start={s}", "team": f"/Calendar/Team?Start={s}"}

    def norm_html(self, html):
        html = re.sub(r"QA-leg01-[A-Za-z0-9._-]+", "QA-leg01-RUN", html or "")
        html = re.sub(r'data-note-id="\d+"', 'data-note-id="N"', html)
        html = re.sub(r'(?i)nonce="[^"]*"', 'nonce=""', html)
        return re.sub(r"\s+", " ", html)

    def digest_page(self, page, path):
        """-> (markers, sha of the normalized grid markup, stable flag): the page is read twice; a volatile page is not compared across builds."""
        out = []
        for _ in range(2):
            resp = ui.goto(page, path, expect_ok=False)
            m = page.evaluate(MARKERS_JS)
            m["status"] = resp.status if resp is not None else None
            out.append(m)
        h1, h2 = sha(self.norm_html(out[0]["html"])), sha(self.norm_html(out[1]["html"]))
        m = out[1]
        return {"status": m["status"], "grid": m["grid"], "enabled": m["enabled"], "legacy": m["legacy"], "sha": h2, "stable": h1 == h2, "len": len(m["html"])}

    def off_pages(self):
        P = self.problems["A"]
        page = self.page("moladmin_oren")
        out = {}
        for key, path in self.page_paths().items():
            try:
                out[key] = self.digest_page(page, path)
            except Exception as ex:  # noqa: BLE001 - a reload-prone page may reload under the read: recorded
                out[key] = {"error": err1(ex)}
            r = out[key]
            check(P, r.get("status") == 200, f"A5: page '{key}' answered {r.get('status')} {r.get('error', '')}")
            check(P, not r.get("enabled") and not r.get("legacy"), f"A5: page '{key}' carries annotation/legacy markers with the switch OFF")
        self.ev["offBaseline"]["pages"] = out
        # header / panel markup of the Shifts week (by person) as OFF baseline
        ui.goto(page, self.url())
        hdr = page.evaluate("() => Array.from(document.querySelectorAll('th.excel-calendar__header-day')).map(t => t.outerHTML).join('\\n')")
        pnl = page.evaluate("() => { const p = document.getElementById('calDayNotesPanel'); return p ? p.outerHTML : ''; }")
        self.ev["offBaseline"]["headerSha"] = sha(self.norm_html(hdr))
        self.ev["offBaseline"]["panelSha"] = sha(self.norm_html(pnl))

    def compare_baseline(self, other_path):
        P = self.problems["A"]
        with open(other_path, "r", encoding="utf-8") as f:
            other = json.load(f)
        theirs = (other.get("offBaseline") or {})
        if not theirs:
            raise common.ConfigError(f"--arg compare={other_path}: no offBaseline in that file")
        self.ev["compare"] = {"file": os.path.basename(other_path), "otherBuild": other.get("build")}
        if other.get("build") == self.ev["build"]:
            raise common.ConfigError("--arg compare= names an evidence file of the SAME build")
        mine = self.ev["offBaseline"]
        for key in ("headerSha", "panelSha"):
            check(P, mine.get(key) == theirs.get(key), f"A7: OFF baseline '{key}' differs from build {str(other.get('build'))[:7]}: {mine.get(key)} vs {theirs.get(key)}")
        for page, m in (mine.get("pages") or {}).items():
            t = (theirs.get("pages") or {}).get(page)
            if t is None or "error" in m or "error" in t:
                self.note("compare-skipped", page=page, why="missing or errored on one side")
            elif not (m.get("stable") and t.get("stable")):
                self.note("compare-skipped", page=page, why="the page's markup is not stable between two reads")
            else:
                check(P, m["sha"] == t["sha"], f"A7: OFF markup of page '{page}' differs from build {str(other.get('build'))[:7]} ({m['sha']} vs {t['sha']})")
        self.ev["compare"]["done"] = True

    # ---- delete helpers ------------------------------------------------------------------------------------
    def refused_delete(self, state, P):
        """One server-side refusal per non-offering persona: 403 and the note is still there."""
        n1 = self.notes["N1"]
        out = {}
        for persona in ("emp_tz_alhut", "alhut1_tzafona"):
            r = self.api(persona, "/Api/Calendar/DeleteDayNote", {"noteId": n1})
            still = db.count("CalendarDayNotes", "Id = ?", (n1,))
            out[persona] = {"status": r["status"], "stillThere": still}
            check(P, r["status"] == 403, f"{state}: DeleteDayNote of N1 by {persona} answered {r['status']} (expected 403)")
            check(P, still == 1, f"{state}: N1 was deleted by {persona}")
        self.ev.setdefault("refusedDelete", {})[state] = out

    # ---- B: switch ON ----------------------------------------------------------------------------------------
    def case_b(self):
        P = self.problems["B"]
        i, d = self.ids, self.d
        en = self.en
        trig_re = _fmt_re(en["Annotation_LegacyDayNotes_TriggerAriaLabel"])
        page, data = self.read("moladmin_oren")
        with Section(P, "B1/labels"):
            h = page.evaluate(HEADER_JS, d["d1"])
            self.ev["on"]["header"] = h
            check(P, bool((h["root"] or {}).get("enabled")), "B1: data-annotations-enabled missing with the switch ON")
            check(P, bool(h["chips"]) and all(c["legacy"] for c in h["chips"]), "B1: a header chip lacks the legacy class with the switch ON")
            check(P, all((c["title"] or "").split("\n")[0].strip() == en["Annotation_LegacyNote"] for c in h["chips"]),
                  f"B1: the chip tooltip's first line is not '{en['Annotation_LegacyNote']}': {[c['title'] for c in h['chips']][:2]}")
            check(P, all(c["border"] == "dashed" and c["borderStart"] == "dashed" and c["fontStyle"] == "italic" for c in h["chips"]),
                  f"B1: chip style is not dashed/italic: {[(c['border'], c['borderStart'], c['fontStyle']) for c in h['chips']][:2]}")
            check(P, all(c["ariaHidden"] == "true" for c in h["chips"]), "B1: a legacy chip is not aria-hidden (the trigger is the accessible name)")
            tr = h["trigger"]
            check(P, tr is not None and bool(trig_re.match(tr["aria"] or "")), f"B1: trigger aria-label '{tr and tr['aria']}' does not match '{en['Annotation_LegacyDayNotes_TriggerAriaLabel']}'")
            check(P, tr is not None and "(3)" in (tr["aria"] or ""), f"B1: the trigger count of d1 is not (3): {tr and tr['aria']}")
            check(P, tr is not None and tr["tabIndex"] >= 0 and tr["title"] == tr["aria"], "B1: the trigger is not tabbable or its title differs from its aria-label")
            for c in h["chips"]:
                r = ratio(c["colors"])
                check(P, r is not None and r >= AA, f"B1: chip text contrast {r} < {AA}")
        with Section(P, "B2/panel-and-keyboard"):
            self.panel_flow(page, d["d1"], P)
        with Section(P, "B3/chip-click"):
            ui.goto(page, self.url())
            chips = page.locator(".excel-calendar__day-note--legacy .excel-calendar__day-note-text").count()
            check(P, chips > 0, "B3: no legacy chip on the page to click")
            if chips:
                page.click(".excel-calendar__day-note--legacy .excel-calendar__day-note-text")
                page.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
                pn = page.evaluate(PANEL_JS)
                check(P, "cal-day-notes--legacy" in pn["cls"] and pn["title"] == en["Annotation_LegacyDayNotes_PanelTitle"], f"B3: chip click panel: '{pn['title']}' / '{pn['cls']}'")
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => !document.getElementById('calDayNotesPanel').classList.contains('is-open')", timeout=4000)
        with Section(P, "B4/overflow-and-labels"):
            ui.goto(page, self.url())
            for date, total, expect_tab, expect_meta in ((d["d5"], 8, None, None), (d["d3"], 1, "inactive", None), (d["d4"], 2, None, en["Calendar_DayNote_UnknownAuthor"])):
                h = page.evaluate(HEADER_JS, date)
                shown = len(h["chips"])
                label = (h["trigger"] or {}).get("label", "")
                hidden = total - shown
                if hidden > 0:
                    m = re.search(r"\+\s*(\d+)", label)
                    check(P, bool(m) and int(m.group(1)) == hidden, f"B4: day {date}: '{label}' is not '+{hidden}' ({shown} of {total} chips shown)")
                check(P, f"({total})" in ((h["trigger"] or {}).get("aria") or ""), f"B4: day {date}: trigger count is not {total}: {(h['trigger'] or {}).get('aria')}")
            rows = page.evaluate(ROWS_JS)["rows"]
            r3 = rows.get(d["d3"], [])
            check(P, len(r3) == 1 and r3[0]["inactive"] and (self.en["Calendar_DayNote_TabInactive"] in (r3[0]["tab"] or "")), f"B4: the deactivated-tab badge is wrong: {r3}")
            r4 = {r["id"]: r for r in rows.get(d["d4"], [])}
            check(P, en["Calendar_DayNote_UnknownAuthor"] in r4.get(self.notes["N6"], {}).get("meta", ""), f"B4: the deleted-author row says '{r4.get(self.notes['N6'], {}).get('meta')}'")
            self.ev["on"]["d3Rows"] = r3
        with Section(P, "B5/panel-scroll"):
            small = self.page("moladmin_oren")
            try:
                small.set_viewport_size({"width": 1440, "height": 560})
                ui.goto(small, self.url())
                small.click(f'.excel-calendar__day-notes-trigger[data-date="{d["d5"]}"]')
                small.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
                pn = small.evaluate(PANEL_JS)
                check(P, len(pn["rows"]) == 8, f"B5: the panel lists {len(pn['rows'])} rows, expected 8")
                b = pn["body"]
                check(P, b is not None and b["sh"] > b["ch"] and b["oy"] in ("auto", "scroll"), f"B5: the panel body does not scroll with 8 notes at 560 px: {b}")
                check(P, pn["rect"]["t"] >= 0 and pn["rect"]["b"] <= pn["vh"] + 1, f"B5: the panel leaves the viewport: {pn['rect']} vh={pn['vh']}")
                small.evaluate("() => document.getElementById('calDayNotesList').lastElementChild.scrollIntoView({block: 'nearest'})")
                last = small.evaluate("""() => { const li = document.getElementById('calDayNotesList').lastElementChild.getBoundingClientRect(); const p = document.getElementById('calDayNotesPanel').getBoundingClientRect();
                    return li.bottom <= p.bottom + 1 && li.top >= p.top - 1; }""")
                check(P, bool(last), "B5: the last of 8 rows cannot be scrolled into the panel")
                small.keyboard.press("Escape")
                ui.wait_fn(small, "() => !document.getElementById('calDayNotesPanel').classList.contains('is-open')", timeout=4000)
            finally:
                small.set_viewport_size({"width": 1600, "height": 1000})
        with Section(P, "B6/tab-semantics"):
            self.tab_semantics(P)
        with Section(P, "B7/header-geometry"):
            self.header_geometry(P)
        with Section(P, "B8/pages-on"):
            out = {}
            pg = self.page("moladmin_oren")
            for key, path in self.page_paths().items():
                try:
                    resp = ui.goto(pg, path, expect_ok=False)
                    m = pg.evaluate(MARKERS_JS)
                    out[key] = {"status": resp.status if resp is not None else None, "enabled": m["enabled"], "legacy": m["legacy"], "grid": m["grid"]}
                except Exception as ex:  # noqa: BLE001 - recorded
                    out[key] = {"error": err1(ex)}
                check(P, out[key].get("status") == 200, f"B8: page '{key}' answered {out[key].get('status')} {out[key].get('error', '')} with the switch ON")
                if key.startswith("shifts"):
                    check(P, out[key].get("enabled"), f"B8: page '{key}' lacks data-annotations-enabled with the switch ON")
                else:
                    check(P, not out[key].get("legacy"), f"B8: page '{key}' carries a legacy class (legacy chips are a Shifts-only surface)")
            self.ev["on"]["pages"] = out

    def panel_flow(self, page, date, P):
        """Trigger click / keyboard path / Escape / focus return, on the page of ``moladmin_oren`` (switch ON)."""
        en = self.en
        ui.goto(page, self.url())
        sel = f'.excel-calendar__day-notes-trigger[data-date="{date}"]'
        # keyboard path: focus the trigger, Enter opens, focus moves into the panel, Escape closes and returns the focus
        page.focus(sel)
        page.keyboard.press("Enter")
        page.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
        pn = page.evaluate(PANEL_JS)
        self.ev["on"]["panel"] = pn
        check(P, pn["title"] == en["Annotation_LegacyDayNotes_PanelTitle"], f"B2: panel title '{pn['title']}'")
        check(P, "cal-day-notes--legacy" in pn["cls"], f"B2: panel class lacks --legacy: '{pn['cls']}'")
        check(P, pn["role"] in ("dialog", "alertdialog") and pn["ariaModal"] == "true" and bool(pn["labelledby"]), f"B2: panel semantics: {pn['role']} {pn['ariaModal']} {pn['labelledby']}")
        check(P, len(pn["rows"]) == 3 and all(r["dash"] == "dashed" for r in pn["rows"]), f"B2: panel rows: {[(r['id'], r['dash']) for r in pn['rows']]}")
        check(P, pn["active"] == "calDayNotesClose", f"B2: focus did not move into the panel (active: {pn['active']})")
        check(P, pn["bodyOverflow"] == "hidden", f"B2: the page scroll is not locked while the panel is open ({pn['bodyOverflow']})")
        trig_expanded = page.evaluate("(s) => document.querySelector(s).getAttribute('aria-expanded')", sel)
        check(P, trig_expanded == "true", f"B2: trigger aria-expanded is '{trig_expanded}' while open")
        for r in pn["rows"]:
            check(P, bool(r["text"]) and r["meta"].startswith("Written by"), f"B2: row {r['id']} text/meta: '{r['text'][:20]}' / '{r['meta']}'")
        tabs = {r["id"]: r["tab"] for r in pn["rows"]}
        check(P, tabs.get(self.notes["N2"]) == "Geo" and tabs.get(self.notes["N3"]) == "Tacti" and tabs.get(self.notes["N1"]) is None, f"B2: tab pills: {tabs}")
        for key in ("textColors", "metaColors"):
            rr = ratio(pn[key])
            check(P, rr is not None and rr >= AA, f"B2: panel {key} contrast {rr} < {AA}")
        page.keyboard.press("Escape")
        ui.wait_fn(page, "() => !document.getElementById('calDayNotesPanel').classList.contains('is-open')", timeout=4000)
        back = page.evaluate("(s) => document.activeElement === document.querySelector(s)", sel)
        check(P, bool(back), "B2: Escape did not return the focus to the trigger")
        check(P, page.evaluate("() => document.body.style.overflow") != "hidden", "B2: the page scroll lock stays after Escape")
        # pointer path on the trigger as well
        page.click(sel)
        page.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
        page.click("#calDayNotesClose")
        ui.wait_fn(page, "() => !document.getElementById('calDayNotesPanel').classList.contains('is-open')", timeout=4000)

    def tab_semantics(self, P):
        d = self.d
        for tab, label, expect in (
                (0, "All", {d["d1"]: {"N1", "N2", "N3"}, d["d2"]: {"N4"}, d["d3"]: {"N5"}}),
                (self.tab_geo, "Geo", {d["d1"]: {"N2"}, d["d2"]: {"N4"}, d["d3"]: set()}),
                (self.tab_tacti, "Tacti", {d["d1"]: {"N3"}, d["d2"]: set(), d["d3"]: set()})):
            page, data = self.read("moladmin_oren", tab=tab)
            for date, names in expect.items():
                got = {n for n, nid in self.notes.items() if nid in _ids_of(data["rows"], date)}
                check(P, got == names, f"B6: tab {label} day {date}: notes {sorted(got)} != {sorted(names)}")
        # molecule scope: a second-molecule note never shows on the Oren calendar, and the Ella calendar shows it
        page, data = self.read("moladmin_oren")
        check(P, self.notes["M2"] not in sum(([r["id"] for r in v] for v in data["rows"].values()), []), "B6: the Ella note shows on the Oren calendar")

    def header_geometry(self, P):
        """Header height ON vs OFF.  The Free Text edit affordance of UI-02 (writers only, switch ON) adds its own row; LEG-01 itself must add
        nothing: with that row hidden the header equals the OFF one, and the legacy chip box equals the plain chip box."""
        d = self.d
        page, _ = self.read("moladmin_oren")
        h = page.evaluate(HEADER_JS, d["d1"])
        off = self.off_header_metrics
        if off is None:
            raise AssertionError("B7: the OFF header metrics were not recorded (case A1 failed)")
        self.ev["on"]["geometry"] = {"on": {"thead": h["thead"], "token": h["token"]}, "off": off}
        check(P, h["token"] == f"{round(h['thead'])}px", f"B7: --excel-calendar-header-height '{h['token']}' != thead height {h['thead']}")
        check(P, off["token"] == f"{round(off['thead'])}px", f"B7: (OFF) --excel-calendar-header-height '{off['token']}' != thead height {off['thead']}")
        c = h["chips"][0]["rect"] if h["chips"] else None
        check(P, c is not None and off["chipH"] is not None and abs(c["h"] - off["chipH"]) < 0.5 and abs(c["w"] - off["chipW"]) < 0.5,
              f"B7: chip box ON {c and (c['w'], c['h'])} != OFF {(off['chipW'], off['chipH'])}")
        sticky_on = page.evaluate(STICKY_JS)
        check(P, sticky_on is not None and sticky_on["top"] == sticky_on["token"] == f"{round(sticky_on['thead'])}px", f"B7: the sticky group-header offset is not the header height with the switch ON: {sticky_on}")
        page.add_style_tag(content=HIDE_BAND_CSS)
        page.wait_for_function("() => !document.querySelector('.cal-annot--header') || getComputedStyle(document.querySelector('.cal-annot--header')).display === 'none'")
        hidden = page.evaluate("() => (document.querySelector('.excel-calendar__header') || document.querySelector('thead')).offsetHeight")
        # the header-height publisher (ResizeObserver) follows the change; the sticky offset then equals the OFF one
        page.wait_for_function("() => { const g = document.querySelector('.excel-calendar'); const t = g.querySelector('.excel-calendar__header'); return getComputedStyle(g).getPropertyValue('--excel-calendar-header-height').trim() === t.offsetHeight + 'px'; }", timeout=5000)
        sticky_hidden = page.evaluate(STICKY_JS)
        check(P, sticky_hidden is not None and off.get("sticky") is not None and sticky_hidden["top"] == off["sticky"]["top"], f"B7: sticky offset with the Free Text row hidden {sticky_hidden} != OFF {off.get('sticky')}")
        self.ev["on"]["geometry"].update({"stickyOn": sticky_on, "stickyHiddenRow": sticky_hidden})
        delta = round(h["thead"] - off["thead"], 2)
        self.ev["on"]["geometry"].update({"theadWithoutFreeTextRow": hidden, "deltaOnVsOff": delta})
        check(P, abs(hidden - off["thead"]) < 1.0, f"B7: with the Free Text row hidden the header is {hidden}px, OFF is {off['thead']}px (LEG-01 must add no height)")
        if delta:
            self.finding(f"With the switch ON a writer's date header is {delta}px taller than OFF: the empty Free Text edit row of UI-02, not LEG-01 "
                         f"(hiding .cal-annot--header gives {hidden}px = OFF).", kind="info", source="UI-02")
        # a non-writer persona: no affordance row -> ON == OFF exactly
        pg, _ = self.read("nogrants")
        hn = pg.evaluate(HEADER_JS, d["d1"])
        self.ev["on"]["geometry"]["nogrants"] = {"thead": hn["thead"], "band": hn["band"] is not None}

    # ---- C: the endpoint -------------------------------------------------------------------------------------
    def case_c(self):
        P = self.problems["C"]
        i, d, n = self.ids, self.d, self.notes
        scope = f"shifts:{i.mol}:{i.jt}"
        page = self.page("moladmin_oren")
        ui.goto(page, self.url())
        res = {}

        def call(name, path, expect, page_=None, note=""):
            r = self.get(page_ or page, path)
            res[name] = {"status": r["status"], "cc": r["cc"]}
            check(P, r["status"] == expect, f"C: {name}: answered {r['status']}, expected {expect} {note}")
            return r

        with Section(P, "C1/contract"):
            r = call("200-all-level", f"{ENDPOINT}?type=A&id={n['N1']}&scope={scope}", 200)
            j = r["json"] or {}
            check(P, "no-store" in (r["cc"] or ""), f"C1: Cache-Control is '{r['cc']}', expected no-store")
            check(P, j.get("type") == "A" and j.get("id") == n["N1"] and j.get("scope") == scope and j.get("date") == d["d1"], f"C1: identity fields: {j}")
            check(P, j.get("text", "").endswith("N1 all-level note by oren with a fairly long text so that the chip preview has to truncate it"), f"C1: text: {j.get('text')}")
            check(P, j.get("authorName") == "MolAdmin Oren" and j.get("authorDeleted") is False and j.get("tab") is None, f"C1: author/tab: {j.get('authorName')} {j.get('authorDeleted')} {j.get('tab')}")
            check(P, isinstance(j.get("createdAt"), str) and re.match(r"^\d{4}-\d\d-\d\dT", j["createdAt"]), f"C1: createdAt: {j.get('createdAt')}")
            check(P, j.get("actions") == {"canDelete": True, "canEdit": False}, f"C1: actions: {j.get('actions')}")
            check(P, "application/json" in (r["ct"] or ""), f"C1: content type {r['ct']}")
            r = call("200-tab-note", f"{ENDPOINT}?type=A&id={n['N2']}&scope={scope}", 200)
            check(P, (r["json"] or {}).get("tab") == {"id": self.tab_geo, "name": "Geo", "active": True}, f"C1: tab object: {(r['json'] or {}).get('tab')}")
            r = call("200-inactive-tab", f"{ENDPOINT}?type=A&id={n['N5']}&scope={scope}", 200)
            check(P, ((r["json"] or {}).get("tab") or {}).get("active") is False, f"C1: inactive tab object: {(r['json'] or {}).get('tab')}")
            r = call("200-deleted-author", f"{ENDPOINT}?type=A&id={n['N6']}&scope={scope}", 200)
            jj = r["json"] or {}
            check(P, jj.get("authorDeleted") is True and jj.get("authorName") == self.en["Calendar_DayNote_UnknownAuthor"], f"C1: deleted author: {jj.get('authorDeleted')} / {jj.get('authorName')}")
            call("200-tab-scope-own-note", f"{ENDPOINT}?type=A&id={n['N2']}&scope={scope}:tab{self.tab_geo}", 200)
        with Section(P, "C2/not-shown-404"):
            call("404-other-tab", f"{ENDPOINT}?type=A&id={n['N2']}&scope={scope}:tab{self.tab_tacti}", 404)
            call("404-all-level-on-real-tab", f"{ENDPOINT}?type=A&id={n['N1']}&scope={scope}:tab{self.tab_geo}", 404)
            call("404-tab-of-nowhere", f"{ENDPOINT}?type=A&id={n['N1']}&scope={scope}:tab999999", 404)
            call("404-other-molecule-scope", f"{ENDPOINT}?type=A&id={n['N1']}&scope=shifts:{i.mol2}:{i.jt}", 404)
            call("404-note-of-other-molecule", f"{ENDPOINT}?type=A&id={n['M2']}&scope={scope}", 404)
            call("404-unknown-id", f"{ENDPOINT}?type=A&id=99999999&scope={scope}", 404)
            call("404-type-B", f"{ENDPOINT}?type=B&id={n['N1']}&scope={scope}", 404)
            call("404-type-C", f"{ENDPOINT}?type=C&id={n['N1']}&scope={scope}", 404)
            ella = self.page("moladmin_ella")
            ui.goto(ella, self.url(mol=i.mol2))
            r = call("200-ella-own-molecule", f"{ENDPOINT}?type=A&id={n['M2']}&scope=shifts:{i.mol2}:{i.jt}", 200, page_=ella)
            call("404-ella-on-oren-note", f"{ENDPOINT}?type=A&id={n['N1']}&scope={scope}", 404, page_=ella, note="(an Ella desk user must not read an Oren note)")
        with Section(P, "C3/malformed-400"):
            bad = {"no-id": f"{ENDPOINT}?type=A&scope={scope}", "id-zero": f"{ENDPOINT}?type=A&id=0&scope={scope}", "id-negative": f"{ENDPOINT}?type=A&id=-1&scope={scope}",
                   "id-text": f"{ENDPOINT}?type=A&id=abc&scope={scope}", "id-repeated": f"{ENDPOINT}?type=A&id={n['N1']}&id={n['N2']}&scope={scope}",
                   "id-fullwidth": f"{ENDPOINT}?type=A&id=%EF%BC%91&scope={scope}", "id-overflow": f"{ENDPOINT}?type=A&id=99999999999999999999&scope={scope}",
                   "no-type": f"{ENDPOINT}?id={n['N1']}&scope={scope}", "type-lower": f"{ENDPOINT}?type=a&id={n['N1']}&scope={scope}", "type-D": f"{ENDPOINT}?type=D&id={n['N1']}&scope={scope}",
                   "type-empty": f"{ENDPOINT}?type=&id={n['N1']}&scope={scope}", "no-scope": f"{ENDPOINT}?type=A&id={n['N1']}", "scope-garbage": f"{ENDPOINT}?type=A&id={n['N1']}&scope=foo",
                   "scope-short": f"{ENDPOINT}?type=A&id={n['N1']}&scope=shifts:{i.mol}", "scope-leading-zero": f"{ENDPOINT}?type=A&id={n['N1']}&scope=shifts:0{i.mol}:{i.jt}",
                   "type-B-bad-id": f"{ENDPOINT}?type=B&id=abc&scope={scope}"}
            for name, path in bad.items():
                r = call("400-" + name, path, 400)
                check(P, r["status"] != 403, f"C3: {name}: 403 must never be answered")
        with Section(P, "C4/never-403"):
            bad_status = [k for k, v in res.items() if v["status"] == 403]
            check(P, not bad_status, f"C4: the endpoint answered 403 for {bad_status}")
        with Section(P, "C5/anonymous-401"):
            anon = self.ctx.new_context()
            try:
                a = anon.request.get(self.ctx.base + f"{ENDPOINT}?type=A&id={n['N1']}&scope={scope}", max_redirects=0)
                res["401-anonymous"] = {"status": a.status}
                check(P, a.status == 401, f"C5: anonymous answered {a.status}, expected 401")
                a = anon.request.get(self.ctx.base + f"{ENDPOINT}?type=A&id=abc&scope=foo", max_redirects=0)
                res["401-anonymous-malformed"] = {"status": a.status}
                check(P, a.status == 401, f"C5: anonymous + malformed answered {a.status}, expected 401")
            finally:
                self.ctx.close_context(anon, "anonymous ON")
        with Section(P, "C6/project-boundary"):
            facts = make_second_tenant.ensure_second_tenant(self.ctx.browser)
            facts = make_second_tenant.facts() or facts
            mgr_ctx, mgr = make_second_tenant.login_manager(self.ctx.browser)
            self.contexts.append(mgr_ctx)
            ui.goto(mgr, "/Calendar/Shifts", expect_ok=False)
            r = self.get(mgr, f"{ENDPOINT}?type=A&id={n['N1']}&scope={scope}")
            res["404-project2-manager-reads-project1-note"] = {"status": r["status"]}
            check(P, r["status"] == 404, f"C6: a Project-2 manager reading a Project-1 note answered {r['status']}, expected 404")
            r = self.get(mgr, f"{ENDPOINT}?type=A&id={n['N1']}&scope=shifts:{facts.get('moleculeId')}:{i.jt}")
            res["404-project2-scope-project1-note"] = {"status": r["status"]}
            check(P, r["status"] == 404, f"C6: a Project-2 scope with a Project-1 note answered {r['status']}, expected 404")
            r = self.get(page, f"{ENDPOINT}?type=A&id={n['N1']}&scope=shifts:{facts.get('moleculeId')}:{i.jt}")
            res["404-project1-reads-project2-scope"] = {"status": r["status"]}
            check(P, r["status"] == 404, f"C6: a Project-1 user asking a Project-2 scope answered {r['status']}, expected 404")
            self.ev["endpoint"]["secondTenant"] = {"molecule": facts.get("moleculeId"), "project": facts.get("projectId")}
        with Section(P, "C7/persona-reads"):
            for persona, name, expect in (("emp_tz_alhut", "N1", False), ("emp_tz_alhut", "N3", True), ("alhut1_tzafona", "N3", False)):
                pg = self.actor(persona)
                r = self.legacy(pg, n[name])
                can = ((r["json"] or {}).get("actions") or {}).get("canDelete")
                res[f"{persona}-{name}"] = {"status": r["status"], "canDelete": can}
                check(P, r["status"] == 200 and can is expect, f"C7: {persona} reading {name}: {r['status']} canDelete={can}, expected {expect}")
        self.ev["endpoint"]["results"] = res

    # ---- D: delete matrix --------------------------------------------------------------------------------------
    def read_matrix(self, state):
        out = {}
        for persona in PERSONAS_D:
            try:
                page, data = self.read(persona)
                out[persona] = {"status": data["status"], "grid": data["grid"], "offered": self.offered(data),
                                "listed": sorted({r["id"] for rows in data["rows"].values() for r in rows})}
            except Exception as ex:  # noqa: BLE001 - recorded in the evidence, the compare below names it
                out[persona] = {"error": err1(ex)}
        self.ev["matrix"][state] = out
        return out

    def case_d_off(self):
        """Switch OFF: record the offered x per persona (compared in case_d_on)."""
        P = self.problems["D"]
        with Section(P, "D1/matrix-off"):
            self.read_matrix("OFF")

    def case_d(self):
        P = self.problems["D"]
        n = self.notes
        with Section(P, "D2/matrix-on"):
            on = self.read_matrix("ON")
            off = self.ev["matrix"].get("OFF", {})
            for persona in PERSONAS_D:
                a, b = off.get(persona, {}), on.get(persona, {})
                check(P, "error" not in a and "error" not in b, f"D2: {persona}: {a.get('error') or b.get('error')}")
                check(P, a.get("offered") == b.get("offered"), f"D2: {persona}: the offered x differs OFF {a.get('offered')} vs ON {b.get('offered')}")
                check(P, a.get("listed") == b.get("listed"), f"D2: {persona}: the listed notes differ OFF vs ON")
            # by construction
            fx = {n[k] for k in ("N1", "N2", "N3", "N4", "N5", "N6", "N7")}
            o = lambda p: set(on.get(p, {}).get("offered", [])) & fx
            check(P, o("moladmin_oren") == fx, f"D2: moladmin_oren is not offered x on every note: {sorted(o('moladmin_oren'))}")
            check(P, o("emp_tz_alhut") == {n["N3"]}, f"D2: emp_tz_alhut is offered x on {sorted(o('emp_tz_alhut'))}, expected only its own N3 (N6's author is gone)")
            check(P, not o("alhut1_tzafona") and not o("nogrants") and not o("assigner_oren"), "D2: a plain / non-assigning persona is offered an x")
        with Section(P, "D3/canDelete-vs-offered"):
            on = self.ev["matrix"].get("ON", {})
            per = {}
            for persona in PERSONAS_D:
                pg = self.actor(persona)
                offered = set(on.get(persona, {}).get("offered", []))
                per[persona] = {}
                for name in ("N1", "N2", "N3", "N4", "N5", "N6", "N7"):
                    r = self.legacy(pg, n[name])
                    can = ((r["json"] or {}).get("actions") or {}).get("canDelete") if r["status"] == 200 else None
                    per[persona][name] = {"status": r["status"], "canDelete": can, "offered": n[name] in offered}
                    check(P, r["status"] == 200, f"D3: {persona} {name}: LegacyNote answered {r['status']} for a note the persona can see on the calendar")
                    if r["status"] == 200:
                        check(P, can == (n[name] in offered), f"D3: {persona} {name}: canDelete={can} but the x is {'offered' if n[name] in offered else 'not offered'}")
            self.ev["matrix"]["canDelete"] = per
        with Section(P, "D4/refused-delete-on"):
            self.refused_delete("ON", P)
        with Section(P, "D5/server-verdicts"):
            # every persona that is NOT offered an x on N1 is refused by the server (403) and N1 is kept
            on = self.ev["matrix"].get("ON", {})
            verdicts = {}
            for persona in PERSONAS_D:
                if n["N1"] in on.get(persona, {}).get("offered", []):
                    continue
                r = self.api(persona, "/Api/Calendar/DeleteDayNote", {"noteId": n["N1"]})
                verdicts[persona] = r["status"]
                check(P, r["status"] in (403, 404) and db.count("CalendarDayNotes", "Id = ?", (n["N1"],)) == 1, f"D5: {persona} (no x offered) got {r['status']} and N1 {'is gone' if not db.count('CalendarDayNotes', 'Id = ?', (n['N1'],)) else 'is kept'}")
            self.ev["matrix"]["serverVerdicts"] = verdicts
        with Section(P, "D6/real-click-author"):
            self.click_delete("emp_tz_alhut", "D1", via="chip", P=P)
        with Section(P, "D7/real-click-assign-shifts"):
            self.click_delete("moladmin_oren", "D2", via="panel", P=P)

    def click_delete(self, persona, name, via, P, tech=False):
        d, nid = self.d["d6"], self.notes[name]
        tag = "T" if tech else "D6"
        page, data = self.read(persona, tech=tech)
        before = db.count("CalendarDayNotes", "Id = ?", (nid,))
        check(P, before == 1, f"{tag}: {name} does not exist before the click")
        if via == "chip":
            sel = f'.excel-calendar__day-note--legacy .excel-calendar__day-note-delete[data-note-id="{nid}"]'
            if not page.locator(f'th[data-date="{d}"] .excel-calendar__day-note--legacy').count():
                raise AssertionError(f"{tag}: no legacy chip on {d} to hover and click the x of {name}")
            page.hover(f'th[data-date="{d}"] .excel-calendar__day-note--legacy')
            with page.expect_response(lambda r: "/Api/Calendar/DeleteDayNote" in r.url, timeout=10000) as ri:
                page.click(sel, force=True)
            status = ri.value.status
        else:
            page.click(f'.excel-calendar__day-notes-trigger[data-date="{d}"]')
            page.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
            with page.expect_response(lambda r: "/Api/Calendar/DeleteDayNote" in r.url, timeout=10000) as ri:
                page.click(f'#calDayNotesList .cal-day-notes__delete[data-note-id="{nid}"]')
            status = ri.value.status
        check(P, status == 200, f"{tag}: the x click ({via}) by {persona} answered {status}")
        db.wait_for(lambda: db.count("CalendarDayNotes", "Id = ?", (nid,)) == 0, timeout=8, what=f"{name} deleted by the click")
        if nid in self.extra_notes:
            self.extra_notes.remove(nid)
        self.note("click-delete", persona=persona, note=name, via=via, status=status)

    # ---- E: switched desk (review Minor 3) -----------------------------------------------------------------------
    def select_desk(self, page, company_id):
        res = page.evaluate(DESK_JS, [company_id, "/My"])
        cookies = {c["name"]: c["value"] for c in page.context.cookies()}
        return res, cookies.get("member_selected_company")

    def desk_verdicts(self, persona, page, tag, tests, P):
        """tests = [(noteName, noteId, molecule)] - all authored by ``persona``: compare the offered action with the real verdict (the note is deleted when allowed)."""
        i = self.ids
        out = []
        for name, nid, mol in tests:
            r = self.legacy(page, nid, scope=f"shifts:{mol}:{i.jt}")
            offered = bool(r["status"] == 200 and ((r["json"] or {}).get("actions") or {}).get("canDelete"))
            ui.goto(page, self.url(mol=mol), expect_ok=False)          # park on a Shifts page of the same desk for the POST
            v = ui.api_post(page, "/Api/Calendar/DeleteDayNote", {"noteId": nid}, allow_reload_prone=True)
            allowed = v["status"] == 200
            if allowed and nid in self.extra_notes:
                self.extra_notes.remove(nid)
            out.append({"note": name, "molecule": mol, "legacyStatus": r["status"], "offered": offered, "deleteStatus": v["status"]})
            if offered != allowed:
                msg = f"E: {persona} at {tag}: note {name} (molecule {mol}) - offered action canDelete={offered} (LegacyNote {r['status']}) but DeleteDayNote answered {v['status']}"
                P.append(msg)
                self.finding(msg, kind="offered-vs-actual", persona=persona, desk=tag)
        return out

    def case_e(self):
        P = self.problems["E"]
        i = self.ids
        desk6 = db.scalar("SELECT Id FROM Companies WHERE Name = 'Hitazmut' AND MoleculeId = ?", (i.mol2,))
        desk2 = i.desk2
        plan = (("group1", i.desk, desk6, i.mol, i.mol2), ("mil1", i.desk, desk2, i.mol, i.mol))
        for persona, home, other, mol_home, mol_other in plan:
            with Section(P, f"E/{persona}"):
                page = self.page(persona)
                ui.goto(page, self.url(), expect_ok=False)
                made = {}
                # QA-02b1: the legacy day-note write is refused while the switch is ON (LEGACY_WRITE_DISABLED), so the four notes of the persona are written with the switch OFF
                # (as LEG1's other fixtures are) and the switch is put back ON before the verdicts, which are the case's subject.
                self.set_switch(False)
                try:
                    for name, mol in (("h1", mol_home), ("h2", mol_home)):
                        try:
                            made[name] = (self.add_note(f"E-{persona}-{name}", persona, self.d["w2"], f"E {persona} {name}", mol=mol), mol)
                        except AssertionError as ex:
                            self.note("E-create-refused", persona=persona, name=name, why=err1(ex))
                    sw, cookie = self.select_desk(page, other)
                    self.note("desk-switch", persona=persona, to=other, status=sw, cookie=cookie)
                    check(P, cookie is not None, f"E: {persona}: no member_selected_company cookie after the switch to desk {other}")
                    for name, mol in (("o1", mol_other), ("o2", mol_other)):
                        try:
                            made[name] = (self.add_note(f"E-{persona}-{name}", persona, self.d["w2"], f"E {persona} {name}", mol=mol), mol)
                        except AssertionError as ex:
                            self.note("E-create-refused", persona=persona, name=name, why=err1(ex))
                finally:
                    self.set_switch(True)
                ids = {k: v for k, v in made.items()}
                tests_other = [(k, ids[k][0], ids[k][1]) for k in ("h1", "o1") if k in ids]
                # the negative direction: a note of another author (N1, Oren / Alhut) - the persona holds no AssignShifts, so neither the offered action nor the server may allow it
                other_author = [("N1", self.notes["N1"], i.mol)] if persona == "group1" else []
                res_other = self.desk_verdicts(persona, page, f"desk {other}", tests_other + other_author, P)
                sw, cookie = self.select_desk(page, home)
                tests_home = [(k, ids[k][0], ids[k][1]) for k in ("h2", "o2") if k in ids]
                res_home = self.desk_verdicts(persona, page, f"desk {home}", tests_home + other_author, P)
                self.ev["desk"][persona] = {"home": home, "other": other, "atOther": res_other, "atHome": res_home}
                want = 3 if persona == "group1" else 2          # h + o + (N1 of another author, group1 only) per desk
                check(P, len(made) == 4 and len(res_other) == want and len(res_home) == want,
                      f"E: {persona}: {len(made)} of 4 notes were created and {len(res_other)} / {len(res_home)} rows compared, expected 4 and {want} / {want}")
                if persona != "group1":
                    self.note("E-control", persona=persona, compared=len(res_other) + len(res_home))

    # ---- F: Free Text band + legacy chips (review Minor 2) ---------------------------------------------------------------
    def case_f(self):
        P = self.problems["F"]
        i, d = self.ids, self.d
        with Section(P, "F1/create-band"):
            before = {r["Id"] for r in db.q("SELECT Id FROM CalendarFreeTexts")}
            r = self.api("moladmin_oren", "/Api/Calendar/Annotations/FreeText",
                         {"scope": f"shifts:{i.mol}:{i.jt}", "kind": "header", "date": d["d1"], "target": 0, "text": f"{self.label} free text band", "baseVersion": 0})
            check(P, r["status"] == 200, f"F1: FreeText answered {r['status']}: {r['body'][:160]}")
            self.free_text_ids = [x["Id"] for x in db.q("SELECT Id FROM CalendarFreeTexts") if x["Id"] not in before]
            check(P, len(self.free_text_ids) == 1, f"F1: {len(self.free_text_ids)} new Free Text rows, expected 1")
        with Section(P, "F2/band-before-chips"):
            page, _ = self.read("moladmin_oren")
            h = page.evaluate(HEADER_JS, d["d1"])
            self.ev["on"]["bandHeader"] = h
            check(P, h["band"] is not None and self.label in h["band"]["text"], f"F2: the band text is missing: {h['band'] and h['band']['text']}")
            check(P, h["bandBeforeNotes"] is True, "F2: the Free Text band does not come before the legacy chips in the DOM")
            check(P, bool(h["chips"]) and all(c["legacy"] for c in h["chips"]), "F2: the chips are not legacy-styled next to the band")
            if h["band"] and h["notesRect"]:
                check(P, h["band"]["rect"]["b"] <= h["notesRect"]["t"] + 1, f"F2: the band overlaps the chips: band bottom {h['band']['rect']['b']} > chips top {h['notesRect']['t']}")
                check(P, h["band"]["rect"]["h"] > 8 and h["notesRect"]["h"] > 8, "F2: the band or the chips have no height")
            br = ratio(h["band"]["colors"]) if h["band"] else None
            check(P, br is not None and br >= AA, f"F2: band text contrast {br} < {AA}")
            for c in h["chips"]:
                check(P, c["rect"]["l"] >= h["th"]["l"] - 1 and c["rect"]["r"] <= h["th"]["r"] + 1, f"F2: a chip leaves its header cell: {c['rect']['l']}..{c['rect']['r']} vs {h['th']['l']}..{h['th']['r']}")
            check(P, h["token"] == f"{round(h['thead'])}px", f"F2: --excel-calendar-header-height '{h['token']}' != thead {h['thead']} with a band")
            ui.shot(page, "leg01_band_and_legacy_chips")
            # the trigger still opens the legacy panel with the band present
            page.click(f'.excel-calendar__day-notes-trigger[data-date="{d["d1"]}"]')
            page.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
            pn = page.evaluate(PANEL_JS)
            check(P, "cal-day-notes--legacy" in pn["cls"] and len(pn["rows"]) == 3, f"F2: panel with a band: {pn['cls']} / {len(pn['rows'])} rows")
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => !document.getElementById('calDayNotesPanel').classList.contains('is-open')", timeout=4000)

    # ---- T: the Tech calendar (owner decision C6: ``JobTypeId IS NULL`` is a VALUE - the Tech calendar's notes) ---------------------
    @property
    def tech_scope(self):
        return f"shifts:{self.tech_mol}:tech"

    def need_tech(self):
        missing = [k for k in TECH_NOTES if k not in self.notes]
        if missing:
            raise AssertionError(f"the Tech fixtures are missing: {missing}")

    def make_tech_fixtures(self):
        """Day notes of the Tech calendar (molecule 6, job type NULL), written through the app by the Tech personas themselves: the author is
        a desk-Yekev lead (AssignShifts on the molecule) and a desk-Pie employee (note permission only) - two desks of the same molecule."""
        d = self.d
        for name, persona, date, text in (
                ("T1", TECH_LEAD, d["d1"], "T1 Tech note by the lead"),
                ("T2", TECH_EMP, d["d1"], "T2 Tech note by an employee of another desk"),
                ("TD1", TECH_EMP, d["d6"], "TD1 Tech note, deleted by its author"),
                ("TD2", TECH_EMP, d["d6"], "TD2 Tech note, deleted by an AssignShifts holder")):
            self.add_note(name, persona, date, text, mol=self.tech_mol, jt=None)
        self.ev.setdefault("fixtures", {}).update({k: self.notes[k] for k in TECH_NOTES})

    def read_tech_matrix(self, state):
        out = {}
        for persona in PERSONAS_T:
            try:
                page, data = self.read(persona, tech=True)
                out[persona] = {"status": data["status"], "grid": data["grid"], "offered": self.offered(data),
                                "listed": sorted({r["id"] for rows in data["rows"].values() for r in rows})}
            except Exception as ex:  # noqa: BLE001 - recorded in the evidence, the checks below name it
                out[persona] = {"error": err1(ex)}
        self.ev["matrix"]["tech" + state] = out
        return out

    def refused_tech(self, state, P):
        """The Tech calendar's refusals: a note-only author and an assigner-less Tech persona may not delete the lead's note T1 (403, note kept)."""
        t1 = self.notes["T1"]
        out = {}
        for persona in (TECH_EMP, TECH_ASSIGNER):
            r = self.api(persona, "/Api/Calendar/DeleteDayNote", {"noteId": t1})
            still = db.count("CalendarDayNotes", "Id = ?", (t1,))
            out[persona] = {"status": r["status"], "stillThere": still}
            check(P, r["status"] == 403, f"T-{state}: DeleteDayNote of T1 by {persona} answered {r['status']} (expected 403)")
            check(P, still == 1, f"T-{state}: T1 was deleted by {persona}")
        self.ev.setdefault("refusedDelete", {})["tech" + state] = out

    def case_t_off(self):
        """Switch OFF: the Tech calendar is today's (no legacy class, plain labels, ``LegacyNote`` 404, markup hashed for ``--arg compare=``)."""
        P = self.problems["T"]
        d, n, en = self.d, self.notes, self.en
        with Section(P, "T1/tech-header-off"):
            self.need_tech()
            page, data = self.read(TECH_LEAD, tech=True)
            check(P, data["status"] == 200 and data["grid"], f"T1: the Tech Shifts grid did not load with the switch OFF ({data['status']})")
            h = page.evaluate(HEADER_JS, d["d1"])
            self.ev["off"]["techHeader"] = h
            check(P, h is not None and bool(h["chips"]), "T1: the Tech calendar shows no day-note chip on d1 (OFF)")
            check(P, not any(c["legacy"] for c in h["chips"]) and not h["legacyClassAnywhere"], "T1: a legacy class on the Tech calendar with the switch OFF")
            check(P, not (h["root"] or {}).get("enabled"), "T1: data-annotations-enabled on the Tech grid with the switch OFF")
            check(P, all(not (c["title"] or "").startswith(en["Annotation_LegacyNote"]) for c in h["chips"]), "T1: a Tech chip tooltip starts with 'Legacy note' with the switch OFF")
            tr = h["trigger"]
            check(P, tr is not None and bool(_fmt_re(en["Calendar_DayNotes_TriggerAriaLabel"]).match(tr["aria"] or "")) and "(2)" in (tr["aria"] or ""),
                  f"T1: the Tech trigger aria-label is not the plain one with (2): {tr and tr['aria']}")
            check(P, h["band"] is None, "T1: a Free Text band is rendered on the Tech calendar with the switch OFF")
        with Section(P, "T2/tech-panel-off"):
            page = self.page(TECH_LEAD)
            page.click(f'.excel-calendar__day-notes-trigger[data-date="{d["d1"]}"]')
            page.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
            pn = page.evaluate(PANEL_JS)
            check(P, pn["title"] == en["Calendar_DayNotes_PanelTitle"] and "cal-day-notes--legacy" not in pn["cls"], f"T2: Tech panel OFF: '{pn['title']}' / '{pn['cls']}'")
            check(P, all(r["dash"] != "dashed" for r in pn["rows"]), "T2: a Tech panel row is dashed with the switch OFF")
            check(P, sorted(r["id"] for r in pn["rows"]) == sorted([n["T1"], n["T2"]]), f"T2: the Tech panel lists {sorted(r['id'] for r in pn['rows'])}, expected T1 and T2")
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => !document.getElementById('calDayNotesPanel').classList.contains('is-open')", timeout=4000)
        with Section(P, "T3/tech-endpoint-off"):
            r = self.legacy(self.actor(TECH_LEAD), n["T1"], scope=self.tech_scope)
            check(P, r["status"] == 404, f"T3: LegacyNote of a Tech note answered {r['status']} with the switch OFF (expected 404)")
        with Section(P, "T4/tech-matrix-off"):
            self.read_tech_matrix("OFF")
        with Section(P, "T5/tech-refused-delete-off"):
            self.refused_tech("OFF", P)
        with Section(P, "T6/tech-page-baseline-off"):
            page = self.page(TECH_LEAD)
            r = self.digest_page(page, self.tech_url())
            self.ev["offBaseline"].setdefault("pages", {})["shifts_tech"] = r
            check(P, r.get("status") == 200 and not r.get("enabled") and not r.get("legacy"), f"T6: the Tech page OFF: {r}")

    def case_t(self):
        """Switch ON: the Tech calendar's (JobTypeId NULL) notes are labelled legacy, listed in the panel, readable through the Tech scope only,
        and the delete rule is the one of the switch OFF."""
        P = self.problems["T"]
        i, d, n, en = self.ids, self.d, self.notes, self.en
        tm, pm = self.tech_mol, self.tech_jt
        tx = {n[k] for k in TECH_NOTES}
        by_construction = {TECH_LEAD: tx, TECH_KABAR: tx, TECH_EMP: {n["T2"], n["TD1"], n["TD2"]}, TECH_ASSIGNER: set()}
        with Section(P, "T7/tech-labels-on"):
            self.need_tech()
            page, data = self.read(TECH_LEAD, tech=True)
            h = page.evaluate(HEADER_JS, d["d1"])
            self.ev["on"]["techHeader"] = h
            root = h["root"] or {}
            check(P, bool(root.get("enabled")) and root.get("scope") == self.tech_scope, f"T7: the Tech grid root is {root}, expected enabled with scope {self.tech_scope}")
            check(P, bool(h["chips"]) and all(c["legacy"] for c in h["chips"]), "T7: a Tech header chip lacks the legacy class with the switch ON")
            check(P, all((c["title"] or "").split("\n")[0].strip() == en["Annotation_LegacyNote"] for c in h["chips"]), f"T7: a Tech chip tooltip's first line is not '{en['Annotation_LegacyNote']}'")
            check(P, all(c["border"] == "dashed" and c["fontStyle"] == "italic" for c in h["chips"]), f"T7: Tech chip style: {[(c['border'], c['fontStyle']) for c in h['chips']][:2]}")
            tr = h["trigger"]
            check(P, tr is not None and bool(_fmt_re(en["Annotation_LegacyDayNotes_TriggerAriaLabel"]).match(tr["aria"] or "")) and "(2)" in (tr["aria"] or ""),
                  f"T7: the Tech trigger aria-label '{tr and tr['aria']}' is not the legacy one with (2)")
            for c in h["chips"]:
                r = ratio(c["colors"])
                check(P, r is not None and r >= AA, f"T7: Tech chip text contrast {r} < {AA}")
            ui.shot(page, "leg01_tech_header")
        with Section(P, "T8/tech-panel-on"):
            page = self.page(TECH_LEAD)
            page.click(f'.excel-calendar__day-notes-trigger[data-date="{d["d1"]}"]')
            page.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
            pn = page.evaluate(PANEL_JS)
            self.ev["on"]["techPanel"] = pn
            check(P, pn["title"] == en["Annotation_LegacyDayNotes_PanelTitle"] and "cal-day-notes--legacy" in pn["cls"], f"T8: Tech panel: '{pn['title']}' / '{pn['cls']}'")
            check(P, sorted(r["id"] for r in pn["rows"]) == sorted([n["T1"], n["T2"]]), f"T8: the Tech panel lists {sorted(r['id'] for r in pn['rows'])}, expected T1 and T2")
            check(P, all(r["dash"] == "dashed" and r["tab"] is None and r["meta"].startswith("Written by") and bool(r["text"]) for r in pn["rows"]), f"T8: Tech panel rows: {[(r['id'], r['dash'], r['tab'], r['meta']) for r in pn['rows']]}")
            for key in ("textColors", "metaColors"):
                rr = ratio(pn[key])
                check(P, rr is not None and rr >= AA, f"T8: Tech panel {key} contrast {rr} < {AA}")
            ax = ui.run_axe(page, "#calDayNotesPanel")
            serious = [v for v in ax["violations"] if v["impact"] in ("serious", "critical")]
            check(P, not serious, f"T8: axe serious/critical violations on the Tech panel: {serious}")
            ui.shot(page, "leg01_tech_panel")
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => !document.getElementById('calDayNotesPanel').classList.contains('is-open')", timeout=4000)
            hax = ui.run_axe(page, f'th.excel-calendar__header-day[data-date="{d["d1"]}"]')
            serious = [v for v in hax["violations"] if v["impact"] in ("serious", "critical")]
            check(P, not serious, f"T8: axe serious/critical violations on the Tech header cell: {serious}")
        with Section(P, "T9/tech-matrix-on"):
            on = self.read_tech_matrix("ON")
            off = self.ev["matrix"].get("techOFF", {})
            for persona in PERSONAS_T:
                m, o = on.get(persona, {}), off.get(persona, {})
                check(P, "error" not in m and m.get("status") == 200, f"T9: {persona}: the Tech calendar did not load with the switch ON: {m}")
                check(P, tx <= set(m.get("listed", [])), f"T9: {persona} lists {sorted(set(m.get('listed', [])) & tx)} of the Tech notes {sorted(tx)} (molecule-scoped: every desk of the molecule sees them all)")
                check(P, sorted(set(m.get("offered", [])) & tx) == sorted(set(o.get("offered", [])) & tx), f"T9: {persona}: the offered x differs ON {sorted(set(m.get('offered', [])) & tx)} vs OFF {sorted(set(o.get('offered', [])) & tx)}")
                check(P, set(m.get("offered", [])) & tx == by_construction[persona], f"T9: {persona} is offered x on {sorted(set(m.get('offered', [])) & tx)}, expected {sorted(by_construction[persona])}")
        with Section(P, "T10/tech-endpoint-200"):
            on = self.ev["matrix"].get("techON", {})
            per, res = {}, {}
            for persona in PERSONAS_T:
                pg = self.actor(persona)
                offered = set(on.get(persona, {}).get("offered", []))
                per[persona] = {}
                for name in TECH_NOTES:
                    r = self.legacy(pg, n[name], scope=self.tech_scope)
                    can = ((r["json"] or {}).get("actions") or {}).get("canDelete") if r["status"] == 200 else None
                    per[persona][name] = {"status": r["status"], "canDelete": can, "offered": n[name] in offered}
                    check(P, r["status"] == 200, f"T10: {persona} {name}: LegacyNote through the Tech scope answered {r['status']}")
                    if r["status"] == 200:
                        check(P, can == (n[name] in offered), f"T10: {persona} {name}: canDelete={can} but the x is {'offered' if n[name] in offered else 'not offered'}")
            self.ev["tech"] = {"scope": self.tech_scope, "molecule": tm, "canDelete": per}
            r = self.legacy(self.actor(TECH_LEAD), n["T1"], scope=self.tech_scope)
            j = r["json"] or {}
            check(P, "no-store" in (r["cc"] or "") and "application/json" in (r["ct"] or ""), f"T10: T1 headers: {r['cc']} / {r['ct']}")
            check(P, j.get("type") == "A" and j.get("id") == n["T1"] and j.get("scope") == self.tech_scope and j.get("date") == d["d1"], f"T10: T1 identity fields: {j}")
            check(P, j.get("text", "").endswith("T1 Tech note by the lead"), f"T10: T1 text: {j.get('text')}")
            check(P, isinstance(j.get("authorName"), str) and bool(j.get("authorName")) and j.get("authorDeleted") is False and j.get("tab") is None, f"T10: T1 author/tab: {j.get('authorName')} {j.get('authorDeleted')} {j.get('tab')}")
            check(P, j.get("actions") == {"canDelete": True, "canEdit": False}, f"T10: T1 actions: {j.get('actions')}")
        with Section(P, "T11/tech-endpoint-404"):
            lead = self.actor(TECH_LEAD)
            oren = self.actor("moladmin_oren")
            probes = (
                ("404-job-typed-scope-of-the-tech-molecule", lead, n["T1"], f"shifts:{tm}:{pm}"),
                ("404-oren-job-typed-scope", lead, n["T1"], f"shifts:{i.mol}:{i.jt}"),
                ("404-other-molecule-tech-spelling", lead, n["T1"], f"shifts:{i.mol}:tech"),
                ("404-tech-scope-with-a-tab", lead, n["T1"], f"{self.tech_scope}:tab{self.tab_geo}"),
                ("404-viewer-cannot-see-the-tech-molecule", oren, n["T1"], self.tech_scope),
                ("404-job-typed-note-through-its-molecules-tech-spelling", oren, n["N1"], f"shifts:{i.mol}:tech"),
                ("404-job-typed-note-through-the-tech-molecule", lead, n["N1"], self.tech_scope))
            res = {}
            for name, pg, nid, scope in probes:
                r = self.legacy(pg, nid, scope=scope)
                res[name] = r["status"]
                check(P, r["status"] == 404, f"T11: {name}: answered {r['status']}, expected 404")
            emp = self.actor(TECH_EMP)
            r = self.legacy(emp, n["T2"], scope=self.tech_scope)
            res["200-other-desk-same-molecule"] = r["status"]
            check(P, r["status"] == 200, f"T11: an employee of another desk of the Tech molecule reading T2 answered {r['status']}, expected 200")
            self.ev.setdefault("tech", {})["notFound"] = res
        with Section(P, "T12/tech-refused-delete-on"):
            self.refused_tech("ON", P)
        with Section(P, "T13/tech-real-click-author"):
            self.click_delete(TECH_EMP, "TD1", via="chip", P=P, tech=True)
        with Section(P, "T14/tech-real-click-assign-shifts"):
            self.click_delete(TECH_KABAR, "TD2", via="panel", P=P, tech=True)
        with Section(P, "T15/tech-job-type-rule"):
            # the structure that makes NULL a value: a Tech molecule names no job type, any other molecule must (both answer 400, nothing is stored)
            before = db.count("CalendarDayNotes", "Text LIKE ?", (f"{self.label}%",))
            r1 = self.api(TECH_LEAD, "/Api/Calendar/QuickAddDayNote", {"date": d["d2"], "text": f"{self.label} T-bad1 job type on a Tech molecule", "moleculeId": tm, "jobTypeId": pm, "tabId": None})
            r2 = self.api("moladmin_oren", "/Api/Calendar/QuickAddDayNote", {"date": d["d2"], "text": f"{self.label} T-bad2 no job type on a job-typed molecule", "moleculeId": i.mol, "jobTypeId": None, "tabId": None})
            check(P, r1["status"] == 400, f"T15: QuickAddDayNote with a job type on the Tech molecule answered {r1['status']}, expected 400")
            check(P, r2["status"] == 400, f"T15: QuickAddDayNote without a job type on a job-typed molecule answered {r2['status']}, expected 400")
            check(P, db.count("CalendarDayNotes", "Text LIKE ?", (f"{self.label}%",)) == before, "T15: a refused QuickAddDayNote stored a row")

    # ---- H: language x viewport x theme --------------------------------------------------------------------------------
    def case_h(self):
        P = self.problems["H"]
        d = self.d
        uid = self.uid["moladmin_oren"]
        context, page = self.ctx.login("moladmin_oren", bypass_csp=True)
        page.on("pageerror", lambda e: self.page_errors.append(f"H: {common.redact(str(e))[:200]}"))
        page.on("dialog", lambda dlg: (self.dialogs.append(f"H: {dlg.type}: {common.redact(dlg.message)[:120]}"), dlg.dismiss()))
        initial_lang = preferred_language(uid) or "en-US"
        self.ev["matrix"]["initialLanguage"] = initial_lang
        results = {}
        try:
            for lang, res in (("en-US", self.en), ("he-IL", self.he)):
                set_culture(context, lang)
                trig_re = _fmt_re(res["Annotation_LegacyDayNotes_TriggerAriaLabel"])
                for vp_name, vp in (("desktop", (1440, 900)), ("mobile", (412, 915))):
                    for theme in ("light", "dark"):
                        key = f"{lang}/{vp_name}/{theme}"
                        with Section(P, f"H/{key}"):
                            page.set_viewport_size({"width": vp[0], "height": vp[1]})
                            ui.goto(page, self.url(), expect_ok=False)
                            page.evaluate("(t) => localStorage.setItem('theme', t)", theme)
                            page.reload(wait_until="domcontentloaded")
                            page.wait_for_load_state("networkidle")
                            h = page.evaluate(HEADER_JS, d["d1"])
                            r = {"dir": h["dir"], "theme": h["theme"], "chips": len(h["chips"]), "th": h["th"]}
                            check(P, h["dir"] == ("rtl" if lang == "he-IL" else "ltr"), f"H {key}: document dir is '{h['dir']}'")
                            check(P, h["theme"] == theme, f"H {key}: data-theme is '{h['theme']}'")
                            check(P, bool(h["chips"]) and all(c["legacy"] and c["border"] == "dashed" and c["fontStyle"] == "italic" for c in h["chips"]), f"H {key}: legacy chip look missing")
                            check(P, all((c["title"] or "").split("\n")[0].strip() == res["Annotation_LegacyNote"] for c in h["chips"]), f"H {key}: tooltip first line is not '{res['Annotation_LegacyNote']}'")
                            check(P, h["trigger"] is not None and bool(trig_re.match(h["trigger"]["aria"] or "")), f"H {key}: trigger aria '{h['trigger'] and ascii(h['trigger']['aria'])}'")
                            ratios = [ratio(c["colors"]) for c in h["chips"]]
                            r["chipContrast"] = ratios
                            check(P, all(x is not None and x >= AA for x in ratios), f"H {key}: chip text contrast {ratios} < {AA}")
                            if h["band"]:
                                br = ratio(h["band"]["colors"])
                                r["bandContrast"] = br
                                check(P, br is not None and br >= AA, f"H {key}: band text contrast {br} < {AA}")
                                check(P, h["bandBeforeNotes"] is True, f"H {key}: band is not before the chips")
                                check(P, h["band"]["rect"]["b"] <= h["notesRect"]["t"] + 1, f"H {key}: band overlaps the chips")
                            for c in h["chips"]:
                                check(P, c["rect"]["l"] >= h["th"]["l"] - 1 and c["rect"]["r"] <= h["th"]["r"] + 1, f"H {key}: a chip leaves its header cell")
                            # RTL: the chip's start border is on the right
                            if lang == "he-IL" and h["chips"]:
                                sides = page.evaluate("""() => { const c = document.querySelector('.excel-calendar__day-note'); const s = getComputedStyle(c);
                                    return { l: s.borderLeftWidth, r: s.borderRightWidth }; }""")
                                r["rtlBorders"] = sides
                                check(P, float(sides["r"].replace("px", "")) >= float(sides["l"].replace("px", "")), f"H {key}: the RTL start border is not on the right: {sides}")
                            # axe on the header cell
                            ax = ui.run_axe(page, f'th.excel-calendar__header-day[data-date="{d["d1"]}"]')
                            r["axeHeader"] = ax["violations"]
                            ui.shot(page, f"leg01_{lang}_{vp_name}_{theme}_header")
                            # the panel
                            page.click(f'.excel-calendar__day-notes-trigger[data-date="{d["d1"]}"]')
                            page.wait_for_selector("#calDayNotesPanel.is-open", timeout=5000)
                            pn = page.evaluate(PANEL_JS)
                            check(P, pn["title"] == res["Annotation_LegacyDayNotes_PanelTitle"], f"H {key}: panel title {ascii(pn['title'])}")
                            check(P, "cal-day-notes--legacy" in pn["cls"] and all(x["dash"] == "dashed" for x in pn["rows"]), f"H {key}: panel legacy look")
                            check(P, pn["rect"]["l"] >= -1 and pn["rect"]["r"] <= pn["vw"] + 1 and pn["rect"]["t"] >= -1 and pn["rect"]["b"] <= pn["vh"] + 1, f"H {key}: panel outside the viewport {pn['rect']} {pn['vw']}x{pn['vh']}")
                            pr = [ratio(pn["textColors"]), ratio(pn["metaColors"])]
                            r["panelContrast"] = pr
                            check(P, all(x is not None and x >= AA for x in pr), f"H {key}: panel text contrast {pr} < {AA}")
                            ax2 = ui.run_axe(page, "#calDayNotesPanel")
                            r["axePanel"] = ax2["violations"]
                            ui.shot(page, f"leg01_{lang}_{vp_name}_{theme}_panel")
                            page.keyboard.press("Escape")
                            ui.wait_fn(page, "() => !document.getElementById('calDayNotesPanel').classList.contains('is-open')", timeout=4000)
                            serious = [v for v in ax["violations"] + ax2["violations"] if v["impact"] in ("serious", "critical")]
                            check(P, not serious, f"H {key}: axe serious/critical violations on the header cell or the panel: {serious}")
                            results[key] = r
        finally:
            try:
                page.evaluate("() => localStorage.removeItem('theme')")
            except Exception:  # noqa: BLE001 - the page may be closed already; the context is closed by the harness
                pass
            self.ev["matrix"]["cells"] = results
            try:
                page.set_viewport_size({"width": 1600, "height": 1000})
                stored = restore_preferred_language(page, uid, initial_lang)
                self.ev["matrix"]["restoredLanguage"] = stored
                check(P, stored == initial_lang, f"H: PreferredLanguage of moladmin_oren is '{stored}', it was '{initial_lang}'")
            except Exception as ex:  # noqa: BLE001 - recorded
                P.append(f"H: PreferredLanguage restore failed: {err1(ex)}")


def counts():
    return {t: db.count(t) for t in TABLES}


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


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity())
    compare = ctx.args.get("compare")
    if compare:
        if not os.path.isfile(compare):
            raise common.ConfigError(f"--arg compare={compare}: no such file")
    r.initial_switch = r.switch_row()
    ev["initialSwitch"] = r.initial_switch
    ev["port5199ListeningAtStart"] = bool(common.listening_pids(5199)) if hasattr(common, "listening_pids") else None
    before = after = None
    leftovers = None
    try:
        with Section(r.problems["setup"], "setup"):
            if r.initial_switch:
                r.set_switch(False)
            before = db.table_digests(TABLES)
            r.make_fixtures()
        if "N1" not in r.notes or "M2" not in r.notes:
            raise AssertionError(f"the fixtures were not completed: {sorted(r.notes)}")
        with Section(r.problems["T"], "T0/fixtures"):
            r.make_tech_fixtures()
        # ---- switch OFF
        r.switch_on = False
        r.case_a()
        r.case_t_off()
        r.case_d_off()
        if compare:
            with Section(r.problems["A"], "A7/compare"):
                r.compare_baseline(compare)
        # ---- switch ON
        r.set_switch(True)
        r.case_b()
        r.case_c()
        r.case_d()
        r.case_e()
        r.case_f()
        r.case_t()
        r.case_h()
        after_probe = True
    finally:
        try:
            if r.switch_row() != r.initial_switch and r.initial_switch is not None:
                r.set_switch(bool(r.initial_switch))
            elif r.initial_switch is None and r.switch_row():
                r.set_switch(False)
        except Exception as ex:  # noqa: BLE001 - recorded: the cleanup must still run
            ev["observations"].append({"what": "switch-restore-failed", "why": err1(ex)})
            ctx.notes.append(f"the switch was not put back to {r.initial_switch}: {type(ex).__name__}")
        try:
            leftovers = r.remove_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err1(ex)}
        after = db.table_digests(TABLES)
        for context, _page in list(r.pages.values()):
            ctx.close_context(context, "leg01 persona")
        for context in r.contexts:
            ctx.close_context(context, "leg01 second tenant")
        ev["finalSwitch"] = r.switch_row()
        ev["port5199ListeningAtEnd"] = bool(common.listening_pids(5199)) if hasattr(common, "listening_pids") else None
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    cases = {}
    for case, probs in r.problems.items():
        cases[case] = {"result": "PASS" if not probs else "FAIL", "problems": probs}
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
    if r.switch_row() != r.initial_switch and not (r.initial_switch is None and r.switch_row() is False):
        problems.append(f"the switch is {r.switch_row()}, it was {r.initial_switch} when the run started")
    ev["problems"] = problems
    ev["pageErrors"] = r.page_errors
    ev["dialogs"] = r.dialogs
    ctx.save("evidence", ev)
    sha7 = (ctx.cfg.build_sha or "unknown")[:7]
    summary = {c: v["result"] for c, v in cases.items()}
    assert not problems, f"{len(problems)} problem(s) on build {sha7} (cases: " + ", ".join(f"{c}={s}" for c, s in summary.items()) + "):\n  - " + "\n  - ".join(problems[:80])
    return {"build": sha7, "cases": summary, "cleanup": leftovers, "findings": len(ev["findings"])}
