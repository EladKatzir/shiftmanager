"""B1 kit (NOT a test: no ``run(ctx)``): the plumbing of ``test_b1_shifts.py`` - the combined phase-B round for the SHIFTS calendar (SH-01, SH-02, SH-03, UI-03,
UI-06).  Feature switch ``FF_CALENDAR_ANNOTATIONS``.

It reuses ``ch_kit.ChBase`` (-> ``ui04_kit.Base``): personas / pages with every console error, page error, native dialog and failed response recorded, the
rate-limit pacing, the switch and its restore, the language restore, the mode selector (``select_mode``), ``Net`` (navigations / grid fetches), the stored
mode preferences clean-up and the draft-session floor; and ``ui02_kit.Fixtures`` (assignments through the app's own endpoint, the clean-up of every annotation
row by id floor).  What is added here: the Free Text editor probes, ``ApiLog`` (every non-GET request and every annotation request of a page with its status),
the FreeText row reader, the ``beforeunload`` handling (an unload prompt is a EXPECTED event of a dirty editor: it is recorded and accepted, never silently
dismissed), the peer (a second real session of another persona), and the clean-up of the Draft staging rows.

Messages hold ASCII only (the console is not UTF-8).
"""
import re

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import ui
import ui02_kit as K
from ch_kit import ChBase, Net
from ui04_kit import API, FLAG, need

WRITER = "moladmin_oren"      # MoleculeAdmin of Oren, desk Tzafona: writes everything on the Alhut calendar, assigns, drafts
PEER = "kabar_tzafona"        # BRDirector, desk Tzafona: writes Free Text and assigns on the same calendar (assigner_oren cannot: 403)
OWNER = "owner2"              # Owner: the row-less calendar (molecule 9 System / job type 2 BR) and the switch
OTHER = "mgr_alhut_tz"        # Lead, desk Tzafona: writes on the calendar; the he-IL (RTL) persona
KIND = {"header": 1, "person": 2, "slot": 3}      # CalendarFreeTexts.AnchorKind

# the tables a run can write to: the digest compares them before / after the whole run
B1_TABLES = list(dict.fromkeys(list(K.TABLES) + ["DraftCells", "UserCalendarModePreferences", "CalendarDayNotes", "CalendarTextEntries", "TimeOffRequests"]))
LEGACY = ("ShiftInstances", "ShiftAssignments", "CalendarDayNotes", "CalendarTextEntries", "TimeOffRequests")      # NT-26: an annotation writes none of these

# ----------------------------------------------------------------------------------------------------------------------- probes
VIS_JS = "const vis = e => { const r = e.getBoundingClientRect(); const cs = getComputedStyle(e); return r.width > 0 && r.height > 0 && cs.visibility !== 'hidden' && cs.display !== 'none'; };"
# the visible Free Text editor (UI-03b): the overlay on <body>, the textarea, the panel (conflict / recovery / tray / pending), the notices, the buttons
ED_JS = "() => {" + VIS_JS + r"""
  const e = Array.from(document.querySelectorAll('.cal-ft-editor')).filter(vis)[0] || null; if (!e) return null;
  const t = e.querySelector('.cal-ft-editor__input'); const p = e.querySelector('.cal-ft-editor__panel'); const n = e.querySelector('.cal-ft-editor__notices');
  const al = e.querySelector('.cal-ft-editor__alert'); const act = e.querySelector('.cal-ft-editor__actions');
  const r = e.getBoundingClientRect();
  return { label: e.getAttribute('aria-label'), where: ((e.querySelector('.cal-ft-editor__where') || {}).textContent || '').trim(), level: ((e.querySelector('.cal-ft-editor__level') || {}).textContent || '').trim(),
    value: t ? t.value : null, ro: t ? t.readOnly : null, focused: !!t && document.activeElement === t, start: t ? t.selectionStart : null, end: t ? t.selectionEnd : null,
    active: document.activeElement ? ((document.activeElement.getAttribute('data-ft-action')) || document.activeElement.tagName) : null,
    panel: p && !p.hidden ? (p.textContent || '').replace(/\s+/g, ' ').trim() : null,
    notices: n && !n.hidden ? (n.textContent || '').replace(/\s+/g, ' ').trim() : '', alert: al && !al.hidden ? (al.textContent || '').replace(/\s+/g, ' ').trim() : '',
    actions: Array.from(e.querySelectorAll('[data-ft-action]')).filter(vis).map(b => b.getAttribute('data-ft-action')), actionsHidden: !!act && act.hidden,
    draft: !!e.querySelector('.cal-ft-editor__draft') && !e.querySelector('.cal-ft-editor__draft').hidden, fullscreen: e.classList.contains('cal-ft-editor--fullscreen'), rect: { l: r.left, t: r.top, w: r.width, h: r.height } }; }"""
ED_OPEN_JS = "() => {" + VIS_JS + " return Array.from(document.querySelectorAll('.cal-ft-editor')).some(vis); }"
ED_GONE_JS = "() => {" + VIS_JS + " return !Array.from(document.querySelectorAll('.cal-ft-editor')).some(vis); }"
# the editor is open, its textarea has the focus and the stored text is read (the "Loading the saved text" notice is gone)
ED_READY_JS = "(loading) => {" + VIS_JS + r"""
  const e = Array.from(document.querySelectorAll('.cal-ft-editor')).filter(vis)[0]; if (!e) return false; const t = e.querySelector('.cal-ft-editor__input');
  const n = e.querySelector('.cal-ft-editor__notices'); return !!t && document.activeElement === t && !(n && n.textContent.indexOf(loading) >= 0); }"""
ED_PANEL_JS = "(kind) => {" + VIS_JS + r"""
  const e = Array.from(document.querySelectorAll('.cal-ft-editor')).filter(vis)[0]; if (!e) return false; const p = e.querySelector('.cal-ft-editor__panel');
  if (!p || p.hidden) return false; return kind ? !!p.querySelector('[data-ft-action="' + kind + '"]') : true; }"""
ED_WHERE_JS = "(w) => {" + VIS_JS + r"""
  const e = Array.from(document.querySelectorAll('.cal-ft-editor')).filter(vis)[0]; if (!e) return false; const x = e.querySelector('.cal-ft-editor__where');
  return !!x && x.textContent.replace(/\s+/g, ' ').trim() === w; }"""
ED_NOTICE_JS = "(text) => { const n = document.querySelector('.cal-ft-editor .cal-ft-editor__notices'); return !!n && !n.hidden && n.textContent.indexOf(text) >= 0; }"
# the text a cell / header shows (the annotation layer only), and the markers
CELL_TEXT_JS = r"""([row, date]) => { const c = row ? document.querySelector('td[data-row-id="' + row + '"][data-date="' + date + '"]') : document.querySelector('th.excel-calendar__header-day[data-date="' + date + '"]');
  if (!c) return null; const t = c.querySelector('.cal-annot__text'); const m = c.querySelector('.cal-notes-marker');
  return { text: t ? t.textContent : null, marker: m ? m.textContent.trim() : null, draft: !!c.querySelector('.cal-annot__draft'), liveChanged: !!c.querySelector('.cal-annot__draft--live-changed'),
           chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => a.getAttribute('data-user-id')) }; }"""
CELL_HAS_JS = "([row, date, text]) => { const c = document.querySelector('td[data-row-id=\"' + row + '\"][data-date=\"' + date + '\"]'); return !!c && c.textContent.indexOf(text) >= 0; }"
HEADER_HAS_JS = "([date, text]) => { const c = document.querySelector('th.excel-calendar__header-day[data-date=\"' + date + '\"]'); return !!c && c.textContent.indexOf(text) >= 0; }"
# the labels the editor names a cell by: "<row label>, <day name dd/MM>" (a header: the day label only)
LABELS_JS = r"""(rowId) => { const r = rowId ? document.querySelector('tr[data-row-id="' + rowId + '"] .excel-calendar__row-label-name') : null;
  return { row: r ? r.textContent.replace(/\s+/g, ' ').trim() : null }; }"""
ROW_IDS_JS = "() => Array.from(document.querySelectorAll('tbody tr[data-row-id]')).filter(t => getComputedStyle(t).display !== 'none').map(t => t.getAttribute('data-row-id'))"
CHIP_IND_JS = r"""([row, date]) => Array.from(document.querySelectorAll('td[data-row-id="' + row + '"][data-date="' + date + '"] .cal-ctx-ind')).map(b => ({ hidden: b.hidden, name: b.getAttribute('data-annot-name') || b.getAttribute('aria-label') }))"""
DRAFT_KEYS_JS = "(a) => Object.keys(localStorage).filter(k => k.indexOf('sm.annot.draft.v1:') === 0 && (!a || k.indexOf(a) >= 0))"
# a point of the page that no control owns (a press there is "outside" the editor and the grid)
QUIET_POINT_JS = r"""() => { const bad = el => !el || !!el.closest('a, button, input, select, textarea, label, [tabindex], [role=button], .excel-calendar, .cal-ft-editor, nav, header, aside, .bottom-dock, .modal, [onclick]');
  for (let y = 120; y < window.innerHeight - 40; y += 24) for (let x = 40; x < window.innerWidth - 40; x += 40) { const el = document.elementFromPoint(x, y); if (!bad(el)) return { x, y, tag: el.tagName + '.' + (el.className || '') }; }
  return null; }"""
DOC_JS = "() => ({ origin: performance.timeOrigin, nav: performance.getEntriesByType('navigation')[0].type })"


class ApiLog:
    """Every request of a page that is not a GET (minus telemetry / the hub), plus the GETs of ``/Api/Calendar/Annotations/``, with the final status.
    ``mark()`` / ``since(mark, ...)`` / ``posts(...)`` read it; a record is ``{m, p, q, status}`` (method, path, query, status or None while pending)."""

    NOISE = ("Telemetry", "/hubs/", "SessionStatus", "GetBusyStates")

    def __init__(self, page):
        self.items = []
        self._pending = {}
        page.on("request", self._on_request)
        page.on("response", self._on_response)

    def _on_request(self, req):
        url = req.url
        if any(n in url for n in self.NOISE) or req.resource_type == "document":
            return
        if req.method != "GET" or "/Api/Calendar/Annotations/" in url:
            path = url.replace(ui.base(), "")
            rec = {"m": req.method, "p": path.split("?")[0][:110], "q": path.partition("?")[2][:160], "status": None}
            self.items.append(rec)
            self._pending[id(req)] = rec

    def _on_response(self, resp):
        rec = self._pending.pop(id(resp.request), None)
        if rec is not None:
            rec["status"] = resp.status

    def mark(self):
        return len(self.items)

    def since(self, mark, method=None, contains=None):
        return [r for r in self.items[mark:] if (method is None or r["m"] == method) and (contains is None or contains in r["p"])]

    def posts(self, mark, contains=None):
        return self.since(mark, "POST", contains)

    def writes(self, mark):
        return [r for r in self.items[mark:] if r["m"] != "GET"]


class B1Base(ChBase):
    """``ChBase`` + the Shifts / Free Text pieces.  ``problems`` is keyed by the cases of the test file."""

    def __init__(self, ctx, cases):
        super().__init__(ctx)
        self.problems = {c: [] for c in cases}
        self.label = db.qa_label("b1")
        self.fx = K.Fixtures(self.ids, self.w, self.label)
        self.logs = {}                    # id(page) -> ApiLog
        self.unloads = []                 # every beforeunload prompt the run met: (persona, page url path)
        self.unload_ok = set()            # id(page) of the pages that may meet one right now
        need(self.en, "FreeText_Loading", "FreeText_ChangedElsewhere", "FreeText_Conflict_Title", "FreeText_Conflict_Theirs", "FreeText_KeepMine", "FreeText_UseTheirs",
             "FreeText_Recovery_Offer", "FreeText_Recovery_Use", "FreeText_Recovery_Discard", "FreeText_Pending_Title", "FreeText_Pending_Append", "FreeText_Pending_Replace",
             "FreeText_Pending_Addition", "FreeText_StoredNow", "FreeText_Level_Calendar", "FreeText_Level_SharedCalendar", "FreeText_Empty", "FreeText_DraftLabel",
             "DraftClash_Title", "DraftClash_KindFreeText", "LegacyWrite_Disabled", "Draft_Commit", "Draft_Enter")
        self.leg_before = {t: db.count(t) for t in LEGACY}
        self.ev.update({"label": self.label, "fixtures": {}, "unloadPrompts": self.unloads, "deferred": []})

    # ---- dialogs: a beforeunload prompt is the app's own warning of a dirty editor -------------------------------------------
    def _hook(self, page, persona):
        """``Base._hook`` with its dialog handler swapped for one that knows ``beforeunload`` (the base one dismisses every dialog - for a prompt that means
        "stay on the page", which would turn every reload with a dirty editor into a hang).  The other listeners are the base class's own."""
        real_on = page.on

        def on(event, handler=None):
            if event == "dialog":
                return None
            return real_on(event, handler)
        page.on = on
        try:
            super()._hook(page, persona)
        finally:
            del page.on
        real_on("dialog", lambda d, p=persona, pg=page: self._on_dialog(d, p, pg))

    def _on_dialog(self, d, persona, page):
        if d.type == "beforeunload":
            self.unloads.append({"persona": persona, "url": ui.path_of(page.url), "expected": id(page) in self.unload_ok})
            d.accept()
            return
        self.dialogs.append(f"{persona}: {d.type}: {common.redact(d.message)[:120]} (on {ui.path_of(page.url)})")
        d.dismiss()

    # ---- pages ------------------------------------------------------------------------------------------------------------
    def shifts(self, persona, key, mode="shift", start=None, tab=0, mol=None, jt=None, culture=None, realtime=True, regular=True, **ctx_kw):
        """The persona's Shifts calendar on a fresh load (By Shift ``mode='shift'``, By Person ``mode='user'``): realtime joined, the request recorders attached
        (once per page); with the switch ON the mode is put back to Regular.  -> ``(page, net, log)``."""
        page = self.page(persona, key, culture=culture, **ctx_kw)
        self.pace(persona, 8)
        i = self.ids
        ui.goto(page, f"/Calendar/Shifts?Start={start or self.w.d(0)}&Mode={mode}&MoleculeId={mol or i.mol}&JobTypeId={jt or i.jt}&Tab={tab}")
        return self._attach(page, persona, realtime, regular)

    def shifts_url_of(self, persona, key, url, realtime=True, regular=True, **ctx_kw):
        page = self.page(persona, key, **ctx_kw)
        self.pace(persona, 8)
        ui.goto(page, url)
        return self._attach(page, persona, realtime, regular)

    def _attach(self, page, persona, realtime, regular):
        if realtime and self.switch_on:
            ui.wait_realtime(page)
        if id(page) not in self.nets:
            self.nets[id(page)] = Net(page)
            self.logs[id(page)] = ApiLog(page)
        net = self.nets[id(page)]
        net.url = page.url.split("#")[0]
        if regular and self.switch_on:
            self.ensure_regular(page)
        return page, net, self.logs[id(page)]

    def log_of(self, page):
        return self.logs[id(page)]

    # ---- the Free Text editor -----------------------------------------------------------------------------------------------
    def ed(self, page):
        return page.evaluate(ED_JS)

    def wait_ed_ready(self, page, timeout=10000):
        page.wait_for_function(ED_READY_JS, arg=self.en["FreeText_Loading"], timeout=timeout)
        return self.ed(page)

    def wait_where(self, page, where, timeout=10000):
        """The editor now names ``where`` (the move of Enter / Tab retargets the SAME overlay: the old state is still there until the answer arrives) and is ready."""
        page.wait_for_function(ED_WHERE_JS, arg=where, timeout=timeout)
        return self.wait_ed_ready(page, timeout)

    def wait_panel(self, page, action, timeout=10000):
        """A panel of the editor (conflict / recovery / pending) with the button ``data-ft-action=action`` is showing.  -> the editor state."""
        page.wait_for_function(ED_PANEL_JS, arg=action, timeout=timeout)
        return self.ed(page)

    def press_action(self, page, action):
        page.locator(f'.cal-ft-editor [data-ft-action="{action}"]').first.click()

    def wait_ed_gone(self, page, ms=6000):
        return ui.observe(page, ED_GONE_JS, ms=ms)

    def open_cell_editor(self, page, row, date, key="F2"):
        """The editor on a grid cell (a ``td`` has ``tabindex=0``): F2 with the focus on it.  -> the ready editor state."""
        ui.reveal_row(page, row)
        sel = ui.cell_selector(row, date)
        page.locator(sel).first.scroll_into_view_if_needed()
        page.focus(sel)
        page.keyboard.press(key)
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
        return self.wait_ed_ready(page)

    def open_header_editor(self, page, date):
        """The editor on a date header: a real click on its pencil (the header is not a focus stop).  -> the ready editor state."""
        loc = page.locator(f'th.excel-calendar__header-day[data-date="{date}"] .cal-annot__edit').first
        loc.scroll_into_view_if_needed()
        loc.click()
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
        return self.wait_ed_ready(page)

    def save(self, page, key="Control+Enter", route="Annotations/FreeText", timeout=15000):
        """Press ``key`` and wait for the answer of the write it causes.  -> the HTTP status."""
        with ui.wait_response(page, route, method="POST", timeout=timeout) as info:
            page.keyboard.press(key)
        return info.value.status

    def quiet_press(self, page):
        """A real press on a spot of the page that nothing owns (outside the editor and the grid).  -> the point."""
        pt = page.evaluate(QUIET_POINT_JS)
        if pt is None:
            raise AssertionError("no quiet point on the page for an outside press")
        page.mouse.click(pt["x"], pt["y"])
        return pt

    # ---- the stored rows ------------------------------------------------------------------------------------------------------
    def scope_key(self, mol=None, jt=None):
        return f"shifts:{mol or self.ids.mol}:{jt or self.ids.jt}"

    def ft(self, kind, date, target, mol=None, jt=None):
        """The stored Free Text of an anchor of the calendar: ``{Text, Version}`` or None."""
        rows = db.q("SELECT Text, Version FROM CalendarFreeTexts WHERE ScopeKey = ? AND AnchorKind = ? AND Date = ? AND TargetId = ?",
                    (self.scope_key(mol, jt), KIND[kind], date, target))
        return rows[0] if rows else None

    def ft_text(self, kind, date, target, mol=None, jt=None):
        row = self.ft(kind, date, target, mol, jt)
        return None if row is None else row["Text"]

    def legacy_counts(self):
        return {t: db.count(t) for t in LEGACY}

    def draft_rows(self):
        """The staged annotation changes of the sessions this run created."""
        return db.q("SELECT Id, DraftSessionId, Op, AnchorKind, Date, TargetId, Text FROM DraftAnnotationChanges WHERE DraftSessionId > ? ORDER BY Id", (self.sess_floor,))

    # ---- the peer: a second real session ---------------------------------------------------------------------------------------
    def peer_text(self, kind, date, target, text, base=0, persona=PEER, scope=None):
        """``POST FreeText`` as the peer through its own session (the realtime event reaches every other page of the calendar).  -> the response record."""
        body = {"scope": scope or self.scope_key(), "kind": kind, "date": date, "target": target, "text": text, "baseVersion": base}
        res = self.post(persona, "FreeText", body)
        if res["status"] != 200:
            raise AssertionError(f"peer {persona}: POST FreeText {kind} {date} target {target} answered {res['status']}: {res['text'][:160]}")
        return res

    # ---- clean-up --------------------------------------------------------------------------------------------------------------------
    def remove_b1_fixtures(self):
        """Every row this run wrote: the app's own clean-up of assignments / chores / day notes and the labelled delete of the annotation rows above the starting
        floors (``Fixtures.cleanup``), then the Draft staging rows of the sessions the run created (children first), then ``ChBase``'s own (draft sessions, stored mode
        preferences, notes).  -> the counts of what is left."""
        page = self.actor(WRITER)
        left = self.fx.cleanup(page)
        label = self.label
        out = {}
        out["draftAnnotationChanges"] = db.fixture_write("DELETE FROM DraftAnnotationChanges WHERE DraftSessionId > ?", (self.sess_floor,), label=label)[0]
        out["draftCells"] = db.fixture_write("DELETE FROM DraftCells WHERE DraftSessionId > ?", (self.sess_floor,), label=label)[0]
        self.ev["cleanupB1"] = out
        base = self.remove_chb_fixtures()
        left.pop("answers", None)
        left.update({"draftAnnotationChanges": db.count("DraftAnnotationChanges", "DraftSessionId > ?", (self.sess_floor,)),
                     "draftCells": db.count("DraftCells", "DraftSessionId > ?", (self.sess_floor,)),
                     "draftSessions": base["draftSessions"], "modePreferences": base["modePreferences"], "notes": base["notes"], "revisions": base["revisions"]})
        return left


def err_text(ex):
    return f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:240]}"


__all__ = ["B1Base", "ApiLog", "WRITER", "PEER", "OWNER", "OTHER", "KIND", "B1_TABLES", "LEGACY", "ED_JS", "ED_OPEN_JS", "ED_GONE_JS", "ED_READY_JS", "ED_PANEL_JS",
           "ED_NOTICE_JS", "CELL_TEXT_JS", "CELL_HAS_JS", "HEADER_HAS_JS", "LABELS_JS", "ED_WHERE_JS", "ROW_IDS_JS", "CHIP_IND_JS", "DRAFT_KEYS_JS", "DOC_JS",
           "PlaywrightTimeout", "PlaywrightError", "err_text", "FLAG", "API"]
