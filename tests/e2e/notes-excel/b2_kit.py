"""B2 kit (NOT a test: no ``run(ctx)``): the shared plumbing of ``test_b2_overview_team.py`` - the combined phase-B browser round of OV-01, OV-02, TM-01
and LEG-02 (Overview and Team).  Feature switch ``FF_CALENDAR_ANNOTATIONS``.

It reuses ``ui04_kit.Base`` (personas / pages with every console error, page error, native dialog and failed response recorded, rate-limit pacing, the
switch and its restore, the language restore) and ``ch_kit`` (the Playwright-level request recorder ``Net``, the held / failed fetch route, the
"what is open" probe), and adds what Overview / Team need: the in-page probes, the fixtures (legacy C notes through the app's own SaveNote with the switch
OFF, an assignment with a note, a peer that edits a legacy note by id = a REAL ``NoteChanged`` realtime event) and the clean-up by id floor / label.

The peer event.  With the switch on, ``NoteChanged`` on group ``overview-{desk}`` is published by one writer: ``POST /Calendar/Overview?handler=SaveLegacyNote``
(edit / delete of an EXISTING legacy C note by its id).  The peer is a real second session (``kabar_tzafona``, parked on the reload-free Shifts page) that
edits a seeded note; S1 (``moladmin_oren``) is on the Overview of the same desk and joined the group.

Messages hold ASCII only (the console is not UTF-8).
"""
import os

import db
import ui
from ch_kit import ANY_OPEN_JS, DOC_JS, GUARD_DEFERRED_JS, NONE_OPEN_JS, STATE_JS, Net, PageFetchRoute  # noqa: F401 - re-exported for the test file
from probe_kit import check  # noqa: F401
from ui04_kit import Base

B2_CASES = ("setup", "OV01a", "OV01b", "OV01c", "OV01d", "LEG02a", "LEG02b", "LEG02c", "LEG02d", "TM01a", "TM01b", "TM01c", "TM01d", "TM01e",
            "OV02a", "OV02b", "OV02c", "OV02d", "OV02e", "OV02f", "OV02g", "OV02h", "OV02i", "OV02j", "OV02off", "S1", "S2", "S3")

OREN = "moladmin_oren"        # writer + time-off (MoleculeAdmin, desk 1): the actor under test (S1)
PEER = "kabar_tzafona"        # second writer, desk 1: the peer that fires the realtime event
NOTE_ONLY = "emp_tz_alhut"    # Employee, desk 1: writes notes, no time off, no Quick Entry
TEAM_X = "kabar_hir"          # BRDirector of desk 2 (he-IL): a cross-desk Team viewer of desk 1, no write right on desk 1
SWITCHED = "mil1"             # switched member (desk 1 + desk 2): the second-tab desk switch (M3)

PHONE = {"viewport": {"width": 412, "height": 915}, "has_touch": True, "is_mobile": True}

# ------------------------------------------------------------------------------------------------------------------ probes
# One cell: the Free Text of the band, the stored legacy note (C), the chips, and the whole text.
CELL_JS = r"""([row, date]) => {
  const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]');
  if (!c) return null;
  const t = c.querySelector('.cal-annot__text'), n = c.querySelector('.excel-calendar__note');
  return { ft: t ? t.textContent : null, legacy: n ? n.textContent : null, legacyId: n ? n.getAttribute('data-legacy-id') : null,
           chips: c.querySelectorAll('.excel-calendar__assignment').length, text: c.textContent.replace(/\s+/g, ' ').trim(),
           writable: (c.closest('tr') || {getAttribute: () => null}).getAttribute('data-anchor-writable') };
}"""
# The date header's band text.
HEADER_JS = r"""(date) => { const th = document.querySelector('th.excel-calendar__header-day[data-date="' + date + '"]'); if (!th) return null;
  const t = th.querySelector('.cal-annot__text'); return { ft: t ? t.textContent : null, pencil: !!th.querySelector('.cal-annot__edit'), text: th.textContent.replace(/\s+/g, ' ').trim() }; }"""
# The Free Text editor: value, caret, focus.
EDITOR_JS = r"""() => { const t = document.querySelector('.cal-ft-editor .cal-ft-editor__input'); return t ? { value: t.value, start: t.selectionStart, end: t.selectionEnd,
  focused: document.activeElement === t, where: ((document.querySelector('.cal-ft-editor__where') || {}).textContent || '').trim() } : null; }"""
QE_JS = r"""() => { const i = document.querySelector('input.quick-entry-input'); return i ? { value: i.value, focused: document.activeElement === i, inGrid: !!i.closest('.excel-calendar') } : null; }"""
# The cell that holds the keyboard focus.
FOCUS_CELL_JS = r"""() => { const e = document.activeElement; if (!e || e === document.body) return { body: true };
  const c = e.closest ? e.closest('.excel-calendar__cell') : null;
  return { body: false, isCell: !!c && c === e, row: c ? c.getAttribute('data-row-id') : null, date: c ? c.getAttribute('data-date') : null,
           tag: e.tagName, cls: (typeof e.className === 'string' ? e.className : '').slice(0, 60) }; }"""
# The assignment-details popover: loaded text, buttons, the labelled facts.
POP_JS = r"""() => { const p = document.querySelector('.assignment-details'); if (!p) return null;
  const txt = p.textContent.replace(/\s+/g, ' ').trim();
  return { text: txt, loading: /Loading/.test(txt) && !p.querySelector('.assignment-details__title'), buttons: Array.from(p.querySelectorAll('button')).map(b => b.textContent.trim()),
           noteLabel: !!p.querySelector('.assignment-details__note-label'), noteText: Array.from(p.querySelectorAll('.assignment-details__note-text')).map(e => e.textContent),
           authors: Array.from(p.querySelectorAll('.assignment-details__author')).map(e => e.textContent.trim()), title: (p.querySelector('.assignment-details__title') || {}).textContent || null,
           role: p.getAttribute('role'), label: p.getAttribute('aria-label') }; }"""
POP_LOADED_JS = "() => { const p = (" + POP_JS + ")(); return !!p && !!p.title; }"
GRID_FACTS_JS = r"""() => { const g = document.querySelector('.excel-calendar'); if (!g) return null;
  return { scope: g.getAttribute('data-annotation-scope'), surface: g.getAttribute('data-calendar-surface'), wf: g.getAttribute('data-annotation-write-from'),
    wt: g.getAttribute('data-annotation-write-to'), modes: document.documentElement.getAttribute('data-calendar-modes'), dir: document.documentElement.dir,
    rows: Array.from(g.querySelectorAll('tbody tr[data-row-id]')).map(t => ({ id: t.getAttribute('data-row-id'), w: t.getAttribute('data-anchor-writable') })),
    dates: Array.from(g.querySelectorAll('th.excel-calendar__header-day')).map(t => t.getAttribute('data-date')),
    label: ((document.querySelector('.cal-from-overview') || {}).textContent || '').trim(), pencils: g.querySelectorAll('.cal-annot__edit').length,
    legacyNotes: g.querySelectorAll('[data-legacy-note="C"]').length }; }"""
TOOLBAR_JS = r"""() => ({ picker: (document.getElementById('datePickerInput') || {}).value || null, viewMode: (document.getElementById('viewModeSelect') || {}).value || null,
  prev: (document.querySelector('[data-cal-nav="prev"]') || {}).href || null, next: (document.querySelector('[data-cal-nav="next"]') || {}).href || null,
  scope: ((document.querySelector('.excel-calendar') || {}).getAttribute || (() => null)).call(document.querySelector('.excel-calendar') || {}, 'data-annotation-scope') })"""
RELOADED_JS = "(o) => performance.timeOrigin !== o"
SERVED_JS = r"""() => ({ scripts: Array.from(document.scripts).map(s => (s.getAttribute('src') || '').split('?')[0]).filter(Boolean), navAttrs: document.querySelectorAll('[data-cal-nav]').length,
  modes: document.documentElement.getAttribute('data-calendar-modes') })"""

TABLES_B2 = ["CalendarTextEntries", "CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions", "DraftAnnotationChanges",
             "CalendarDayNotes", "ShiftTabs", "TimeOffRequests", "ShiftAssignments", "ShiftInstances", "UserCalendarModePreferences"]


class B2Base(Base):
    """``ui04_kit.Base`` + the Overview / Team pieces.  ``problems`` is keyed by ``B2_CASES``."""

    def __init__(self, ctx):
        super().__init__(ctx)
        self.problems = {c: [] for c in B2_CASES}
        self.label = db.qa_label("b2")
        self.nets = {}                                # id(page) -> Net
        self.seed = {}                                # name -> {"id", "uid", "date", "text"}: the legacy C notes seeded with the switch OFF
        self.peer_n = 0
        self.fl = {t: db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {t}") or 0 for t in
                   ("CalendarTextEntries", "CalendarFreeTexts", "CalendarFreeTextRevisions", "TimeOffRequests", "ShiftAssignments", "ShiftInstances",
                    "UserCalendarModePreferences")}
        self.pref_before = db.q("SELECT Id, Mode, UpdatedAt FROM UserCalendarModePreferences")
        self.ev.update({"label": self.label, "peers": [], "limits": [], "observed": []})

    # ---- urls / pages ------------------------------------------------------------------------------------------------
    def overview_url(self, start=None, view="2weeks", extra=""):
        return f"/Calendar/Overview?Start={start or self.start}&ViewMode={view}{extra}"

    def team_url(self, desk=None, jt=None, start=None, view=None):
        i = self.ids
        u = f"/Calendar/Team?SelectedCompanyId={desk or i.desk}" + ("" if jt == 0 else f"&SelectedJobTypeId={jt or i.jt}") + f"&Start={start or self.start}"
        return u + (f"&ViewMode={view}" if view else "")

    def attach_net(self, page):
        if id(page) not in self.nets:
            self.nets[id(page)] = Net(page)
        net = self.nets[id(page)]
        net.url = page.url.split("#")[0]
        return net

    def open_overview(self, persona, key="main", start=None, view="2weeks", culture=None, regular=True, realtime=True, extra="", **ctx_kw):
        """The persona's Overview on a fresh load (realtime joined, recorder attached); the mode is put back to Regular (a stored preference)."""
        page = self.page(persona, key, culture=culture, **ctx_kw)
        self.pace(persona, 8)
        ui.goto(page, self.overview_url(start, view, extra))
        if realtime:
            ui.wait_realtime(page)
        net = self.attach_net(page)
        if regular and self.switch_on:
            self.ensure_regular(page)
        return page, net

    def open_team(self, persona, key="main", desk=None, jt=None, start=None, view=None, culture=None, expect_ok=True, **ctx_kw):
        page = self.page(persona, key, culture=culture, **ctx_kw)
        self.pace(persona, 8)
        resp = ui.goto(page, self.team_url(desk, jt, start, view), expect_ok=expect_ok)
        net = self.attach_net(page)
        return page, net, resp

    def ensure_regular(self, page):
        if page.evaluate("() => !!window.CalendarModes && window.CalendarModes.effective() !== 'regular'"):
            self.select_mode(page, "regular")

    def select_mode(self, page, mode):
        page.locator(f'[data-calendar-mode-option="{mode}"]').click()
        page.wait_for_function("(m) => window.CalendarModes && window.CalendarModes.effective() === m", arg=mode)
        if mode == "quickEntry":
            page.wait_for_function("() => window.quickEntryActive === true")

    def drop(self, persona, key):
        k = (persona, key)
        if k in self.pages:
            self.nets.pop(id(self.pages[k][1]), None)
        self.drop_page(persona, key)

    def state(self, page):
        return page.evaluate(STATE_JS)

    SHEET_SETTLED_JS = "() => !document.querySelector('.bottom-sheet--open, .bottom-sheet--closing') && !document.body.classList.contains('bottom-sheet-open')"

    def close_all(self, page, tries=5):
        """Close whatever is open.  A bottom sheet is waited out until its own close timer has run (calendar-bottom-sheet.js ``close()`` hides the sheet 300 ms
        later: opening it again inside that window gets it hidden again by the stale timer - a harness pacing rule, see the report)."""
        for _ in range(tries):
            if not page.evaluate(ANY_OPEN_JS):
                break
            if page.evaluate("() => !!document.querySelector('.bottom-sheet--open')"):
                page.evaluate("() => { const s = document.querySelector('.bottom-sheet--open'); const c = s && (s.querySelector('.bottom-sheet__close-btn') || s.querySelector('.bottom-sheet__close')); if (c) c.click(); }")
            else:
                page.keyboard.press("Escape")
            ui.observe(page, NONE_OPEN_JS, ms=1200)
        ui.observe(page, self.SHEET_SETTLED_JS, ms=3000)
        return not page.evaluate(ANY_OPEN_JS)

    def cell(self, page, row, date):
        return page.evaluate(CELL_JS, [row, date])

    def wait_cell(self, page, row, date, field, text, ms=8000):
        """Condition: the cell's ``field`` ('ft' / 'legacy') equals ``text`` (the swap drew it)."""
        return ui.observe(page, "([r, d, f, t]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id=\"' + r + '\"][data-date=\"' + d + '\"]'); if (!c) return false;"
                          " const e = f === 'ft' ? c.querySelector('.cal-annot__text') : c.querySelector('.excel-calendar__note'); return !!e && e.textContent === t; }",
                          arg=[row, date, field, text], ms=ms)

    def wait_event(self, page, origin, n=1, ms=10000):
        """The event reached the page: ``refreshCalendarData`` ran ``n`` time(s) (the in-page counter) - or the document is a new one."""
        return ui.observe(page, "([o, n]) => performance.timeOrigin !== o || (window.__b2 && window.__b2.evt >= n)", arg=[origin, n], ms=ms)

    def watch(self, page):
        """Count the calls of ``refreshCalendarData`` (what a NoteChanged event runs: the handler looks the name up at call time)."""
        return page.evaluate("""() => { if (window.__b2) return true; const st = window.__b2 = { evt: 0 }; const orc = window.refreshCalendarData;
          if (typeof orc === 'function') window.refreshCalendarData = function () { st.evt++; return orc.apply(this, arguments); }; return typeof orc === 'function'; }""")

    def doc(self, page):
        return page.evaluate(DOC_JS)

    def idle(self, page, ms=10000):
        return ui.observe(page, "() => " + ui.GRID_REFRESH_IDLE_EXPR, ms=ms)

    # ---- fixtures -----------------------------------------------------------------------------------------------------
    def tag(self, text):
        return f"{self.label} {text}"

    def seed_legacy(self, name, uid, date, text, persona=PEER):
        """A legacy C note through the app's own SaveNote (switch OFF only: with it on a new C is refused)."""
        full = self.tag(text)
        page = self.actor(persona)
        res = ui.api_post(page, "/Calendar/Overview?handler=SaveNote", {"userId": uid, "date": date, "note": full})
        if res["status"] != 200 or not (res["json"] or {}).get("success"):
            raise AssertionError(f"seed {name}: SaveNote as {persona} answered {res['status']}: {res['body'][:160]}")
        row = db.q("SELECT Id, CreatedByUserId FROM CalendarTextEntries WHERE EntryType = 1 AND UserId = ? AND Date = ? AND Text = ?", (uid, date, full))
        if len(row) != 1:
            raise AssertionError(f"seed {name}: expected one stored note, found {row}")
        self.seed[name] = {"id": row[0]["Id"], "uid": uid, "date": date, "text": full, "creator": row[0]["CreatedByUserId"]}
        return self.seed[name]

    def peer_edit(self, name, text, persona=PEER):
        """A REAL NoteChanged event: the peer edits the seeded legacy note by its id (SaveLegacyNote, switch ON).  Returns the new full text."""
        s = self.seed[name]
        full = self.tag(text)
        page = self.actor(persona)
        res = ui.api_post(page, "/Calendar/Overview?handler=SaveLegacyNote", {"id": s["id"], "note": full})
        if res["status"] != 200 or not (res["json"] or {}).get("success"):
            raise AssertionError(f"peer {text}: SaveLegacyNote as {persona} answered {res['status']}: {res['body'][:160]}")
        s["text"] = full
        self.peer_n += 1
        self.ev["peers"].append({"n": self.peer_n, "note": name, "id": s["id"], "text": text})
        return full

    def free_text(self, persona, scope, kind, date, target, text, base_version=0, deliberate=None):
        """The Free Text endpoint (fixture / probe); -> ``(status, json)``."""
        res = self.post(persona, "FreeText", {"scope": scope, "kind": kind, "date": date, "target": target, "text": text, "baseVersion": base_version}, deliberate=deliberate)
        return res["status"], res["json"]

    # ---- clean-up ------------------------------------------------------------------------------------------------------
    def remove_b2_fixtures(self):
        """Every row this run wrote, children first: the legacy C notes, Free Text rows + revisions, the time-off / assignment / instance rows,
        the stored mode preferences (a pre-existing one that the run changed goes back).  -> the counts of what is left."""
        label, f = self.label, self.fl
        out = {}
        out["revisions"] = db.fixture_write("DELETE FROM CalendarFreeTextRevisions WHERE Id > ?", (f["CalendarFreeTextRevisions"],), label=label)[0]
        out["freeTexts"] = db.fixture_write("DELETE FROM CalendarFreeTexts WHERE Id > ?", (f["CalendarFreeTexts"],), label=label)[0]
        out["textEntries"] = db.fixture_write("DELETE FROM CalendarTextEntries WHERE Id > ?", (f["CalendarTextEntries"],), label=label)[0]
        out["assignments"] = db.fixture_write("DELETE FROM ShiftAssignments WHERE Id > ?", (f["ShiftAssignments"],), label=label)[0]
        out["instances"] = db.fixture_write("DELETE FROM ShiftInstances WHERE Id > ?", (f["ShiftInstances"],), label=label)[0]
        out["timeOff"] = db.fixture_write("DELETE FROM TimeOffRequests WHERE Id > ?", (f["TimeOffRequests"],), label=label)[0]
        out["modePreferences"] = db.fixture_write("DELETE FROM UserCalendarModePreferences WHERE Id > ?", (f["UserCalendarModePreferences"],), label=label)[0]
        restored = 0
        for row in self.pref_before:
            now = db.q("SELECT Mode, UpdatedAt FROM UserCalendarModePreferences WHERE Id = ?", (row["Id"],))
            if now and (now[0]["Mode"], now[0]["UpdatedAt"]) != (row["Mode"], row["UpdatedAt"]):
                db.fixture_write("UPDATE UserCalendarModePreferences SET Mode = ?, UpdatedAt = ? WHERE Id = ?", (row["Mode"], row["UpdatedAt"], row["Id"]), label=label)
                restored += 1
        out["modePreferencesRestored"] = restored
        self.ev["cleanupRemoved"] = out
        base = super().remove_fixtures()
        return {"textEntries": db.count("CalendarTextEntries", "Id > ?", (f["CalendarTextEntries"],)),
                "freeTexts": db.count("CalendarFreeTexts", "Id > ?", (f["CalendarFreeTexts"],)),
                "revisions": db.count("CalendarFreeTextRevisions", "Id > ?", (f["CalendarFreeTextRevisions"],)),
                "assignments": db.count("ShiftAssignments", "Id > ?", (f["ShiftAssignments"],)),
                "instances": db.count("ShiftInstances", "Id > ?", (f["ShiftInstances"],)),
                "timeOff": db.count("TimeOffRequests", "Id > ?", (f["TimeOffRequests"],)),
                "modePreferences": db.count("UserCalendarModePreferences", "Id > ?", (f["UserCalendarModePreferences"],)),
                "cellNotes": base.get("notes", 0), "cellNoteRevisions": base.get("revisions", 0)}


def err_text(ex):
    return f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:240]}"


def kit_sha():
    import hashlib
    with open(os.path.abspath(__file__), "rb") as fh:
        return hashlib.sha256(fh.read()).hexdigest()
