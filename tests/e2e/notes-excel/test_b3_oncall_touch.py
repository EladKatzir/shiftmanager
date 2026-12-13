"""B3 - combined phase-B browser round of OD-01, OD-02, UI-05, LEG-04, UI-06 (Chores and On-Call) and the re-run of the CH-B case R93off.
Feature switch ``FF_CALENDAR_ANNOTATIONS``; build under test = ``notes-excel`` with everything merged.

Cases (a subset is a development run, never a verdict: ``--arg cases=OD01,OD02a``):

* ``OD01``    - On-Call: Free Text on a duty slot, Free Text in a date header (the pencil), a Cell Note on a duty slot; saved through the editor / panel,
  stored under ``onduty:{area}`` (anchor kinds 4 and 1), shown after a reload and to a second person.
* ``C17on`` / ``C17off`` - the filter rule on On-Call (always on, both switch states).  On-Call has 3 duty rows and no group header, so a 57-row QA fixture
  of custom duty types (``OnDutyTypeConfigs``, removed again) gives the page a lazy window (50 rows + 10): a search shows lazy rows, Clear restores the window.
  (Collapsed groups do not exist on On-Call: that half of C17 is covered on Chores / Shifts.)
* ``OD02a`` a dirty Free Text editor survives a peer's duty (``OnCallChanged``): text and caret kept, no reload, no ``GetOnCallData``, no grid fetch, navigation
  type unchanged; the duty is drawn once, in place, after the editor closes.  ``OD02b`` the same with a non-empty Quick Entry input.  ``OD02c`` (switch OFF)
  the page does NOT hear the peer (no ``OnCallChanged`` frame, no refresh); the legacy refresh is ``GetOnCallData`` + a reload.
* ``IME01``   - a Hebrew IME composition (real ``compositionstart`` / ``Input.imeSetComposition``) keeps the refresh deferred and is not interrupted.
* ``UI05a``   - touch (412x915): a tap on a cell opens the bottom sheet with the right entries (44 px high), each entry leads to the right place.
  ``UI05b`` keyboard: Tab reaches the chip of the cell, Enter opens the details, Escape gives the focus back.  ``UI05c`` axe on the touch view (grid, sheet,
  editor) and ``UI05d`` (switch OFF) the same grid without the feature: violations are classified pre-existing / C29 (target size of an annotation
  control) / new.
* ``LEG04``   - "Notify relevant people" on a note of a duty slot: the preview lists the holder (not the sender), one mail to the holder (no note text), one
  in-app notification, a repeat says "already notified" and sends nothing; ``LEG04lim`` the 21st send of the hour is refused with the limit message.
* ``UI06C`` / ``UI06O`` - Draft Mode on Chores / On-Call: the drafter stages a Free Text (ONE ``POST Draft/FreeText``), the colleague does not see it, the
  commit publishes it.
* ``HE01``    - he-IL / RTL: Hebrew + Latin text on a duty slot, the notes panel and the notify dialog in Hebrew.
* ``R93off``  - the CH-B case re-run (fresh browser context per R93 case), switch OFF.

Fixtures: peer duties (``QuickAddOnDuty`` by ``areaadmin``), annotations, drafts, 57 custom duty types for C17; every one is removed (children first) and the
digest of the touched tables must equal its start value.  The notify rate limit is per hour and per process: a counted run starts on a fresh lane
(``run_isolated.ps1 -Lane N -Build <sha> -Mail``).  Needs the mail sink (``-Mail``).  Messages hold ASCII only (the console is not UTF-8).

Run: ``run_e2e.py --lane N --only "test_b3*" [--arg cases=...]``.
"""
import hashlib
import json
import os
import re
import time

import common
import db
import mail_sink
import test_ch_chores as chc
import test_ud_05_filter_collapse_lazy as ud05
import ui
from ch_kit import DOC_JS, GUARD_DEFERRED_JS, NONE_OPEN_JS, WATCH_JS, Net, err_text
from playwright.sync_api import TimeoutError as PlaywrightTimeout
from probe_kit import check, has_hebrew
from ui04_kit import API, ASIDE, POST_JS, TABLES, Section, identity

TAGS = ("b3", "od-01", "od-02", "ui-05", "leg-04", "ui-06", "on-call", "touch", "annotations")
DEFAULT = False

MAIN, READER, AREAADMIN, DOER = "moladmin_oren", "emp_tz_alhut", "areaadmin", "alhut1_tzafona"
PHONE = {"viewport": {"width": 412, "height": 915}, "has_touch": True, "is_mobile": True}
B3_CASES = ("setup", "OD01", "C17on", "OD02a", "OD02b", "IME01", "UI05a", "UI05b", "UI05c", "LEG04", "UI06C", "UI06O", "HE01", "LEG04lim",
            "C17off", "OD02c", "UI05d", "R93off")
ON_CASES = ("OD01", "C17on", "OD02a", "OD02b", "IME01", "UI05a", "UI05b", "UI05c", "LEG04", "UI06C", "UI06O", "HE01", "LEG04lim")
OFF_CASES = ("C17off", "OD02c", "UI05d", "R93off")
ALL = ON_CASES + OFF_CASES
B3_TABLES = TABLES + ["Chores", "DraftSessions", "DraftChoreCells", "DraftDutyCells", "UserCalendarModePreferences", "OnDuties", "OnDutyTypeConfigs"]
ROW = "dutytype-0"                        # Hakam
DAYS = {"header": 1, "slot": 2, "peer_a": 3, "edit_a": 4, "qe": 5, "peer_b": 6, "off": 7, "ime": 8, "ime_peer": 9, "leg": 10, "draft": 11, "he": 12, "empty": 13}
NOTIFY_RATE_LIMIT = 20

FREE_JS = r"""([rowId, date]) => {
  const sel = '.excel-calendar__cell[data-row-id="' + rowId + '"][data-date="' + date + '"]';
  const cell = document.querySelector(sel); if (!cell) return null;
  cell.scrollIntoView({ block: 'center', inline: 'center' });
  const r = cell.getBoundingClientRect();
  const pad = 10;      // a finger is wider than a control: stay clear of every control of the cell by this much
  const boxes = Array.from(cell.querySelectorAll('button, a, select, .cal-annot, .cal-notes-marker, .excel-calendar__assignment, .excel-calendar__add-btn')).map(e => e.getBoundingClientRect())
    .filter(b => b.width > 0 && b.height > 0);
  const inBox = (x, y) => boxes.some(b => x >= b.left - pad && x <= b.right + pad && y >= b.top - pad && y <= b.bottom + pad);
  for (let fy = 0.9; fy >= 0.1; fy -= 0.05) for (let fx = 0.1; fx <= 0.9; fx += 0.05) {
    const x = r.left + r.width * fx, y = r.top + r.height * fy; if (inBox(x, y)) continue;
    const el = document.elementFromPoint(x, y);
    if (el && cell.contains(el)) return { x: r.width * fx, y: r.height * fy };
  }
  return null; }"""
CELL_TEXT_JS = "([s, t]) => { const e = document.querySelector(s + ' .cal-annot__text'); return !!e && e.textContent === t; }"
CELL_CHIP_JS = "(s) => !!document.querySelector(s + ' .excel-calendar__assignment')"
CELL_NOCHIP_JS = "(s) => !document.querySelector(s + ' .excel-calendar__assignment')"
HDR_TEXT_JS = "([d, t]) => { const e = document.querySelector('th.excel-calendar__header-day[data-date=\"' + d + '\"] .cal-annot__text'); return !!e && e.textContent === t; }"
CELL_READ_JS = r"""(s) => { const c = document.querySelector(s); if (!c) return null; const t = c.querySelector('.cal-annot__text');
  return { text: t ? t.textContent : null, draft: !!c.querySelector('.cal-annot--draft'), draftLabel: !!c.querySelector('.cal-annot__draft'), chips: c.querySelectorAll('.excel-calendar__assignment').length }; }"""
SHEET_JS = r"""() => { const s = document.querySelector('.bottom-sheet--open'); if (!s) return null;
  return { entries: Array.from(s.querySelectorAll('.cal-access-sheet__btn')).map(b => ({ kind: b.getAttribute('data-cal-access'),
    text: b.textContent.replace(/\s+/g, ' ').trim(), h: Math.round(b.getBoundingClientRect().height) })) }; }"""
DLG_JS = r"""() => { const d = document.getElementById('js-feedback-confirm'); if (!d || !d.classList.contains('is-open')) return null;
  return (document.getElementById('js-feedback-confirm-body') || d).innerText; }"""
TOAST_RE_JS = r"""(re) => Array.from(document.querySelectorAll('.toast')).some(t => new RegExp(re).test((t.textContent || '').replace(/Dismiss\d*$/, '').replace(/\s+/g, ' ').trim()))"""
AXE_JS = r"""async () => { const r = await window.axe.run(document);
  return r.violations.map(v => ({ id: v.id, impact: v.impact, nodes: v.nodes.map(n => n.target.join(' >> ')) })); }"""
FEATURE_RE = re.compile(r"cal-annot|cal-notes|cal-access|cal-ft-editor|bottom-sheet|cal-note")
EDITOR_JS = chc.EDITOR_JS
QE_JS = chc.QE_JS
RELOADED_JS = chc.RELOADED_JS
FOCUS_CHIP_JS = r"""() => { const e = document.activeElement; if (!e) return null;
  return { stop: e.hasAttribute('data-cal-access-stop'), role: e.getAttribute('role'), label: e.getAttribute('aria-label'), tabindex: e.getAttribute('tabindex'),
           describedby: e.getAttribute('aria-describedby'), cls: typeof e.className === 'string' ? e.className : '' }; }"""


def sink_rows(path, since_len):
    """The mails the sink recorded after the first ``since_len`` (a flat list of ``{to, subject, html}``)."""
    out = []
    for rec in mail_sink.read_mail(path)[since_len:]:
        body = rec.get("body")
        mail = (body.get("mail") if "mail" in body else body) if isinstance(body, dict) else None      # /v1/mail/send is flat, the all-day-event route nests it
        if isinstance(mail, dict) and "subject" in mail:
            out.append({"to": str(mail.get("to")), "subject": str(mail.get("subject")), "html": str(mail.get("html")), "t": rec.get("t")})
    return out


class Run(chc.Run):
    def __init__(self, ctx):
        super().__init__(ctx)
        self.problems = {c: [] for c in B3_CASES}
        self.scope_oc = f"onduty:{self.ids.area}"
        self.oc = {}                                   # id(page) -> {"frames": [...], "data": [...]}
        self.pool_users = [db.user_id(f"alhut{n}.tzafona@test") for n in (2, 3, 4, 5, 6)]
        if None in self.pool_users:
            raise RuntimeError("the snapshot lacks the duty assignees alhut2..6.tzafona@test")
        self.duties = []
        self.mail_out = ctx.cfg.mail.get("out")
        if not self.mail_out:
            raise common.ConfigError("the lane has no mail sink: start it with run_isolated.ps1 -Lane N -Build <sha> -Mail")
        self.mail_floor = len(mail_sink.read_mail(self.mail_out))
        self.floors = {t: db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {t}") or 0
                       for t in ("CalendarFreeTexts", "CalendarFreeTextRevisions", "OnDuties", "UserNotifications", "AuditLogs", "DraftAnnotationChanges", "OnDutyTypeConfigs")}
        self.t_ft, self.t_hdr, self.t_note = self.tag("duty text"), self.tag("header text"), self.tag("duty note")
        self.axe_on, self.axe_off = {}, {}
        self.leg = {}

    # ------------------------------------------------------------------------------------------------------------ pages
    def oc_url(self, day=0):
        return f"/Calendar/OnCall?Start={self.w.d(0) if day < 7 else self.w.d(7)}"

    def sel(self, day, row=ROW):
        return ui.cell_selector(row, self.w.d(day))

    def _frame(self, rec, payload):
        text = payload if isinstance(payload, str) else payload.decode("utf-8", "replace")
        for part in text.split("\x1e"):
            if part.startswith("{"):
                try:
                    msg = json.loads(part)
                except ValueError:
                    continue
                if msg.get("type") == 1:
                    rec["frames"].append({"target": msg.get("target"), "args": msg.get("arguments")})

    def open_oc(self, persona, key, day=0, culture=None, realtime=True, regular=True, **ctx_kw):
        """The persona's On-Call page on a fresh load: realtime joined, the in-page refresh counter installed, the request recorder (``Net`` + ``GetOnCallData``) and the
        SignalR frame recorder attached (once per page, BEFORE the first On-Call load: the socket opens with the page)."""
        page = self.page(persona, key, culture=culture, **ctx_kw)
        rec = self.oc.get(id(page))
        if rec is None:
            rec = self.oc[id(page)] = {"frames": [], "data": []}
            page.on("websocket", lambda ws, r=rec: ws.on("framereceived", lambda p: self._frame(r, p)))
            page.on("request", lambda q, r=rec: r["data"].append(q.url.replace(ui.base(), "")[:100]) if "GetOnCallData" in q.url else None)
        self.pace(persona, 8)
        ui.goto(page, self.oc_url(day))
        if realtime:
            ui.wait_realtime(page)
        if id(page) not in self.nets:
            self.nets[id(page)] = Net(page)
        net = self.nets[id(page)]
        net.url = page.url.split("#")[0]
        if realtime and not page.evaluate(WATCH_JS):
            raise AssertionError("window.refreshCalendarData is not a function on the On-Call page: the event counter cannot be installed")
        if regular and self.switch_on:
            self.ensure_regular(page)
        return page, net, rec

    def duty_peer(self, day, tag=""):
        """A REAL peer event: ``areaadmin`` (parked on the reload-free Shifts page) assigns a Hakam duty on ``w.d(day)`` through ``QuickAddOnDuty``; the app
        broadcasts ``OnCallChanged`` (switch ON).  Assignees rotate over the pool."""
        uid = self.pool_users[len(self.duties) % len(self.pool_users)]
        date = self.w.d(day)
        page = self.actor(AREAADMIN)
        self.pace(AREAADMIN, 3)
        res = ui.api_post(page, "/Api/Calendar/QuickAddOnDuty", {"assigneeId": uid, "date": date, "onDutyType": 0, "notes": None})
        if res["status"] != 200:
            raise AssertionError(f"peer duty {tag or day}: QuickAddOnDuty answered {res['status']}: {res['body'][:160]}")
        rec = {"day": day, "date": date, "uid": uid, "sel": ui.cell_selector(ROW, date), "tag": tag}
        self.duties.append(rec)
        return rec

    def frames_of(self, rec, target="OnCallChanged", since=0):
        return [f for f in rec["frames"][since:] if f["target"] == target]

    def wait_frame(self, rec, since, ms=10):
        try:
            return bool(db.wait_for(lambda: self.frames_of(rec, since=since), timeout=ms, interval=0.2, what="an OnCallChanged frame"))
        except TimeoutError:
            return False

    # ------------------------------------------------------------------------------------------------------------ editor / panel helpers
    def ft_open(self, page, row, date):
        ui.reveal_row(page, row)
        sel = ui.cell_selector(row, date)
        page.locator(sel).first.scroll_into_view_if_needed()
        page.focus(sel)
        page.keyboard.press("F2")
        page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
        return sel

    def ft_save(self, page, text):
        """Type ``text`` (the editor opens with the stored text: it is appended) and Ctrl+Enter; -> the status of the FreeText POST."""
        page.locator(".cal-ft-editor__input").press_sequentially(text)
        with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/" in r.url and "FreeText" in r.url) as info:
            page.keyboard.press("Control+Enter")
        status = info.value.status
        page.wait_for_function(NONE_OPEN_JS, timeout=8000)
        return status

    def db_ft(self, kind, date, target=0):
        return db.q("SELECT Text, Version FROM CalendarFreeTexts WHERE ScopeKey = ? AND AnchorKind = ? AND Date = ? AND TargetId = ?", (self.scope_oc, kind, date, target))

    def oc_untouched(self, page, net, orec, mark, dmark, origin, P, what, grids=0, nav="navigate"):
        """The page lived through the event untouched: no reload, no new document, no GetOnCallData, no grid fetch, navigation type unchanged."""
        reloaded = ui.observe(page, RELOADED_JS, arg=origin, ms=2000)
        since = net.since(mark)
        check(P, not reloaded and ui.doc_origin(page) == origin, f"{what}: the page loaded a new document")
        check(P, since["navs"] == 0 and since["doc"] == 0, f"{what}: navigations {since['navs']}, document requests {since['doc']}")
        check(P, len(orec["data"]) == dmark, f"{what}: GetOnCallData was requested {len(orec['data']) - dmark} time(s)")
        check(P, since["grid"] == grids, f"{what}: {since['grid']} in-place grid fetch(es) while an input held text, expected {grids}")
        if not reloaded:
            check(P, page.evaluate(DOC_JS)["nav"] == nav, f"{what}: navigation type is {page.evaluate(DOC_JS)['nav']!r}, expected {nav!r}")
        return since

    def oc_replayed(self, page, net, orec, mark, dmark, origin, duty, P, what, grids=1):
        """After the input closed / turned clean: ONE in-place refresh draws the peer's duty; still no reload and no GetOnCallData."""
        check(P, ui.observe(page, CELL_CHIP_JS, arg=duty["sel"], ms=8000), f"{what}: the peer's duty never appeared in place")
        since = net.since(mark)
        check(P, since["grid"] == grids, f"{what}: {since['grid']} in-place grid fetch(es), expected {grids}")
        check(P, since["navs"] == 0 and since["doc"] == 0 and len(orec["data"]) == dmark and ui.doc_origin(page) == origin,
              f"{what}: the replay reloaded or asked for GetOnCallData: {since}, GetOnCallData {len(orec['data']) - dmark}")
        return since

    def arrival(self, page, orec, fmark, origin, P, what):
        """The peer event reached the page: an ``OnCallChanged`` frame came in AND the page's refreshCalendarData ran (or the document is a new one)."""
        check(P, self.wait_frame(orec, fmark), f"{what}: no OnCallChanged frame reached the page in 10 s")
        check(P, self.wait_event(page, origin), f"{what}: the page's refreshCalendarData did not run in 10 s")

    def composer(self, page):
        """The note composer: already open when the cell has no note yet (the panel opens it), else a press on Add."""
        ui.observe(page, "() => !!document.getElementById('calNoteText') || !!document.querySelector('#calCellNotesAside [data-act=add]')", ms=8000)
        if not page.evaluate("() => !!document.getElementById('calNoteText')"):
            self.press_add(page)
        page.wait_for_selector("#calNoteText", timeout=8000)

    # ------------------------------------------------------------------------------------------------------------ OD01
    def case_od01(self):
        P = self.problems["OD01"]
        rec = self.ev["cases"].setdefault("OD01", {})
        d1, d2 = self.w.d(DAYS["header"]), self.w.d(DAYS["slot"])
        sel = ui.cell_selector(ROW, d2)
        duty = self.duty_peer(DAYS["slot"], "od01")
        with Section(P, "OD01/duty-slot-free-text"):
            page, net, orec = self.open_oc(MAIN, "s1", day=DAYS["slot"])
            self.close_all(page)
            check(P, ui.observe(page, CELL_CHIP_JS, arg=sel, ms=4000), "OD01: the holder's chip is not in the slot")
            self.ft_open(page, ROW, d2)
            status = self.ft_save(page, self.t_ft)
            check(P, status == 200, f"OD01: saving the duty-slot text answered {status}")
            got = self.db_ft(4, d2)
            check(P, len(got) == 1 and got[0]["Text"] == self.t_ft and got[0]["Version"] == 1, f"OD01: stored duty-slot text {[ascii(g['Text']) for g in got]} v{[g['Version'] for g in got]}")
            check(P, ui.observe(page, CELL_TEXT_JS, arg=[sel, self.t_ft], ms=8000), "OD01: the saved text is not shown in the duty slot")
            check(P, not self.db_ft(4, d2, 1), "OD01: a text was stored for the Lead row too")
            check(P, ui.observe(page, "(s) => !document.querySelector(s + ' .cal-annot__text')", arg=self.sel(DAYS["slot"], "dutytype-1"), ms=1500), "OD01: the Lead row of that day shows a text")
            ui.goto(page, self.oc_url(DAYS["slot"]))
            check(P, page.evaluate(CELL_TEXT_JS, [sel, self.t_ft]), "OD01: after a reload the duty-slot text is gone")
            rpage, _, _ = self.open_oc(READER, "r1", day=DAYS["slot"])
            check(P, rpage.evaluate(CELL_TEXT_JS, [sel, self.t_ft]), "OD01: a second person does not see the duty-slot text")
            rec["slot"] = {"status": status, "db": [{"v": g["Version"]} for g in got]}
        with Section(P, "OD01/header-free-text"):
            page, net, orec = self.open_oc(MAIN, "s1", day=DAYS["header"])
            th = f'th.excel-calendar__header-day[data-date="{d1}"]'
            page.hover(th)
            page.locator(th + " .cal-annot__edit").click()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            status = self.ft_save(page, self.t_hdr)
            check(P, status == 200, f"OD01: saving the header text answered {status}")
            got = self.db_ft(1, d1)
            check(P, len(got) == 1 and got[0]["Text"] == self.t_hdr, f"OD01: stored header text {[ascii(g['Text']) for g in got]}")
            check(P, ui.observe(page, HDR_TEXT_JS, arg=[d1, self.t_hdr], ms=8000), "OD01: the saved header text is not shown in the date header")
            ui.goto(page, self.oc_url(DAYS["header"]))
            check(P, page.evaluate(HDR_TEXT_JS, [d1, self.t_hdr]), "OD01: after a reload the header text is gone")
            rpage, _, _ = self.open_oc(READER, "r1", day=DAYS["header"])
            check(P, rpage.evaluate(HDR_TEXT_JS, [d1, self.t_hdr]), "OD01: a second person does not see the header text")
        with Section(P, "OD01/cell-note-on-duty-slot"):
            page, net, orec = self.open_oc(MAIN, "s1", day=DAYS["slot"])
            self.open_by_key(page, ROW, d2)
            self.composer(page)
            page.locator("#calNoteText").press_sequentially(self.t_note)
            with page.expect_response(lambda r: r.request.method == "POST" and r.url.endswith("/Annotations/Note")) as info:
                page.click(ASIDE + " [data-act=save]")
            check(P, info.value.status == 201, f"OD01: adding the note answered {info.value.status}")
            ui.wait_fn(page, "(t) => Array.from(document.querySelectorAll('#calCellNotesAside li.cal-note .cal-note__text')).some(e => e.textContent === t)", arg=self.t_note)
            st = self.panel(page)
            check(P, any(n["text"] == self.t_note and n["mine"] for n in st["notes"]), f"OD01: the panel does not list the new note: {[ascii(n['text']) for n in st['notes']]}")
            check(P, st["freeText"] == self.t_ft, f"OD01: the panel's Free Text reads {ascii(st['freeText'])}, expected the slot's text")
            self.close_panel(page)
            rows = db.q("SELECT Text, AnchorKind, Date, TargetId FROM CalendarCellNotes WHERE ScopeKey = ? AND Text = ?", (self.scope_oc, self.t_note))
            check(P, len(rows) == 1 and rows[0]["AnchorKind"] == 4 and rows[0]["Date"] == d2 and rows[0]["TargetId"] == 0, f"OD01: stored note rows {rows}")
            check(P, ui.observe(page, "(s) => !!document.querySelector(s + ' .cal-notes-marker')", arg=sel, ms=8000), "OD01: no notes marker on the slot after the save")
            rpage, _, _ = self.open_oc(READER, "r1", day=DAYS["slot"])
            rst = self.open_by_marker(rpage, "duty", d2, ROW)
            check(P, any(n["text"] == self.t_note for n in rst["notes"]), f"OD01: a second person's panel does not list the note: {[ascii(n['text']) for n in rst['notes']]}")
            self.close_panel(rpage)
            rec["note"] = {"rows": len(rows)}
        self.close_all(page)

    # ------------------------------------------------------------------------------------------------------------ C17
    def case_c17oc(self, tag, on):
        P = self._cur = self.problems[tag]
        rec = self.ev["cases"].setdefault(tag, {})
        label = db.qa_label("b3duty")
        now = time.strftime("%Y-%m-%d %H:%M:%S")
        vals, params = [], []
        for n in range(1, 58):
            vals.append("(?, ?, ?, 'shield', '#336699', 1, ?, 1, 0)")
            params += [100 + n, f"{label} Z{n:02d}", f"{label} Z{n:02d}", now]
        db.fixture_write("INSERT INTO OnDutyTypeConfigs (TypeValue, NameEn, NameHe, Icon, Color, IsActive, CreatedAt, CreatedBy, RequiresOfficerRank) VALUES " + ",".join(vals),
                         tuple(params), label=label)
        try:
            with Section(P, f"{tag}/filter"):
                page, net, orec = self.open_oc(MAIN, f"c17{tag}", day=0, realtime=False)
                st0 = ud05.snap(page)
                lazy0 = [r["id"] for r in st0["rows"] if r["lazy"]]
                if not check(P, len(st0["rows"]) == 60 and len(lazy0) == 10, f"{tag}: the view has {len(st0['rows'])} rows, {len(lazy0)} lazy; expected 60 and 10 (3 duty rows + the 57 QA types)"):
                    return
                ud05.verify5(P, f"{tag}/initial", st0, "", set(), set())
                token = "z4"                                   # Z40..Z49: 8 rows inside the window, Z48 and Z49 past it
                self.filter_apply(page, token)
                st1 = ud05.snap(page)
                ud05.verify5(P, f"{tag}/search", st1, token, set(), set())
                shown1 = [r["id"] for r in st1["rows"] if r["shown"]]
                found_lazy = [i for i in shown1 if i in lazy0]
                check(P, len(shown1) == 10 and len(found_lazy) == 2, f"{tag}: the search shows {len(shown1)} rows ({len(found_lazy)} past the window), expected 10 and 2")
                rec["search"] = {"shown": len(shown1), "foundPastWindow": len(found_lazy)}
                if on:
                    ud05.refresh_grid(page)
                    st2 = ud05.snap(page)
                    ud05.verify5(P, f"{tag}/after-swap", st2, token, set(), set())
                    check(P, [r["id"] for r in st2["rows"] if r["shown"]] == shown1, f"{tag}: the filter result changed across an in-place grid swap")
                self.filter_clear(page)
                st3 = ud05.snap(page)
                ud05.verify5(P, f"{tag}/cleared", st3, "", set(), set())
                check(P, [r["id"] for r in st3["rows"] if r["lazy"]] == lazy0, f"{tag}: Clear did not restore the lazy window ({len(lazy0)} rows)")
                check(P, bool(st3["loading"] and st3["loading"]["shown"]), f"{tag}: Clear did not restore the 'N more rows' row")
                rec["cleared"] = ud05.slim5(st3)
        finally:
            db.fixture_write("DELETE FROM OnDutyTypeConfigs WHERE NameEn LIKE ?", (label + "%",), label=label)

    # ------------------------------------------------------------------------------------------------------------ OD02
    def case_od02a(self):
        P = self.problems["OD02a"]
        rec = self.ev["cases"].setdefault("OD02a", {})
        d4 = self.w.d(DAYS["edit_a"])
        with Section(P, "OD02a/dirty-free-text-editor"):
            page, net, orec = self.open_oc(MAIN, "s2a", day=DAYS["edit_a"])
            self.close_all(page)
            self.ft_open(page, ROW, d4)
            page.locator(".cal-ft-editor__input").press_sequentially("abc def")
            page.keyboard.press("Home")
            page.keyboard.press("ArrowRight")
            page.keyboard.press("ArrowRight")
            before = page.evaluate(EDITOR_JS)
            origin, mark, dmark, fmark = ui.doc_origin(page), net.mark(), len(orec["data"]), len(orec["frames"])
            duty = self.duty_peer(DAYS["peer_a"], "od02a")
            self.arrival(page, orec, fmark, origin, P, "OD02a")
            ev = self.frames_of(orec, since=fmark)
            rec["frame"] = ev[0] if ev else None
            check(P, bool(ev) and ev[0]["args"] and ev[0]["args"][0].get("onDutyTypeId") == 0 and self.label not in json.dumps(ev[0]["args"], ensure_ascii=False),
                  f"OD02a: the OnCallChanged frame is not a plain duty event: {json.dumps(ev[0]['args'])[:200] if ev else None}")
            check(P, page.evaluate(GUARD_DEFERRED_JS), "OD02a: CalendarEditGuard holds no deferred refresh (the dirty editor did not defer it)")
            since = self.oc_untouched(page, net, orec, mark, dmark, origin, P, "OD02a")
            after = page.evaluate(EDITOR_JS)
            rec["editor"] = {"before": before, "after": after, "since": since}
            check(P, after == before, f"OD02a: the editor changed across the event: {before} -> {after}")
            check(P, not page.evaluate(CELL_CHIP_JS, duty["sel"]), "OD02a: the peer's duty was drawn while the editor held text")
            page.keyboard.press("Escape")
            check(P, self.close_all(page), "OD02a: the editor did not close on Escape")
            self.oc_replayed(page, net, orec, mark, dmark, origin, duty, P, "OD02a after Escape")
            check(P, not self.db_ft(4, d4), "OD02a: the discarded text was stored")

    def case_od02b(self):
        P = self.problems["OD02b"]
        rec = self.ev["cases"].setdefault("OD02b", {})
        with Section(P, "OD02b/non-empty-quick-entry-input"):
            page, net, orec = self.open_oc(MAIN, "s2b", day=DAYS["qe"])
            self.close_all(page)
            self.select_mode(page, "quickEntry")
            self.press(page, ROW, self.w.d(DAYS["qe"]))
            page.wait_for_selector("input.quick-entry-input", timeout=8000)
            page.locator("input.quick-entry-input").press_sequentially("zz")
            before = page.evaluate(QE_JS)
            origin, mark, dmark, fmark = ui.doc_origin(page), net.mark(), len(orec["data"]), len(orec["frames"])
            duty = self.duty_peer(DAYS["peer_b"], "od02b")
            self.arrival(page, orec, fmark, origin, P, "OD02b")
            check(P, page.evaluate(GUARD_DEFERRED_JS), "OD02b: CalendarEditGuard holds no deferred refresh (the non-empty input did not defer it)")
            since = self.oc_untouched(page, net, orec, mark, dmark, origin, P, "OD02b")
            after = page.evaluate(QE_JS)
            rec["input"] = {"before": before, "after": after, "since": since}
            check(P, after is not None and after["value"] == "zz" and after["inGrid"], f"OD02b: the Quick Entry input did not survive: {before} -> {after}")
            page.locator("input.quick-entry-input").press("Control+a")
            page.keyboard.press("Backspace")              # clean again, still open: the watch replays the deferred refresh
            self.oc_replayed(page, net, orec, mark, dmark, origin, duty, P, "OD02b once the input is empty")
            check(P, page.evaluate("() => window.quickEntryActive === true"), "OD02b: Quick Entry is no longer active after the replay")
            self.close_all(page)
            self.select_mode(page, "regular")

    def case_od02c(self):
        P = self.problems["OD02c"]
        rec = self.ev["cases"].setdefault("OD02c", {})
        with Section(P, "OD02c/switch-off-baseline"):
            page, net, orec = self.open_oc(MAIN, "off", day=DAYS["off"])
            origin, mark, dmark, fmark = ui.doc_origin(page), net.mark(), len(orec["data"]), len(orec["frames"])
            duty = self.duty_peer(DAYS["off"], "od02c")
            heard = ui.observe(page, "() => !!(window.__ch && window.__ch.evt > 0)", ms=4000)       # bounded observation of an absence
            frames = self.frames_of(orec, since=fmark)
            rec["quiet"] = {"frames": len(frames), "heard": heard, "dataRequests": len(orec["data"]) - dmark}
            check(P, not frames, f"OD02c: with the switch OFF an OnCallChanged frame reached the page: {json.dumps(frames[0]['args'])[:160] if frames else None}")
            check(P, not heard, "OD02c: with the switch OFF the page's refreshCalendarData ran for the peer's duty")
            check(P, ui.doc_origin(page) == origin and len(orec["data"]) == dmark and net.since(mark)["navs"] == 0, "OD02c: the page moved although nothing was broadcast")
            check(P, not page.evaluate(CELL_CHIP_JS, duty["sel"]), "OD02c: the peer's duty is on the page without a refresh")
            page.evaluate("() => { refreshCalendarData(); return true; }")             # the legacy refresh a peer event used to run: GetOnCallData, then a reload
            ui.wait_new_document(page, origin, timeout=15000)
            nav = page.evaluate(DOC_JS)
            since = net.since(mark)
            rec["legacy"] = {"nav": nav, "since": since, "dataRequests": len(orec["data"]) - dmark}
            check(P, nav["nav"] == "reload", f"OD02c: the legacy refresh ended with navigation type {nav['nav']!r}, expected the reload baseline")
            check(P, len(orec["data"]) - dmark >= 1, "OD02c: the legacy refresh did not ask for GetOnCallData")
            check(P, since["grid"] == 0, f"OD02c: with the switch OFF an in-place grid fetch happened ({since})")
            check(P, ui.observe(page, CELL_CHIP_JS, arg=duty["sel"], ms=8000), "OD02c: the duty is not on the reloaded page")

    def case_ime01(self):
        P = self.problems["IME01"]
        rec = self.ev["cases"].setdefault("IME01", {})
        d8, text = self.w.d(DAYS["ime"]), "של"
        with Section(P, "IME01/composition-defers-refresh"):
            page, net, orec = self.open_oc(MAIN, "ime", day=DAYS["ime"])
            self.close_all(page)
            sel = self.ft_open(page, ROW, d8)
            page.evaluate("""() => { window.__ime = []; const t = document.querySelector('.cal-ft-editor__input');
              ['compositionstart', 'compositionupdate', 'compositionend'].forEach(n => t.addEventListener(n, () => window.__ime.push(n))); }""")
            cdp = page.context.new_cdp_session(page)
            cdp.send("Input.imeSetComposition", {"text": "ש", "selectionStart": 1, "selectionEnd": 1})
            check(P, "compositionstart" in page.evaluate("() => window.__ime"), "IME01: the IME composition did not start in the editor")
            origin, mark, dmark, fmark = ui.doc_origin(page), net.mark(), len(orec["data"]), len(orec["frames"])
            duty = self.duty_peer(DAYS["ime_peer"], "ime01")
            self.arrival(page, orec, fmark, origin, P, "IME01")
            check(P, page.evaluate(GUARD_DEFERRED_JS), "IME01: CalendarEditGuard holds no deferred refresh while a composition is running")
            since = self.oc_untouched(page, net, orec, mark, dmark, origin, P, "IME01")
            live = page.evaluate("() => ({ events: window.__ime, value: document.querySelector('.cal-ft-editor__input').value })")
            rec["during"] = {"live": live, "since": since}
            check(P, "compositionend" not in live["events"] and live["value"] == "ש", f"IME01: the composition was interrupted: {live}")
            cdp.send("Input.insertText", {"text": text})                                # the IME commits
            check(P, page.evaluate("() => window.__ime").count("compositionend") == 1, "IME01: the composition did not end on commit")
            status = None
            with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/" in r.url and "FreeText" in r.url) as info:
                page.keyboard.press("Control+Enter")
            status = info.value.status
            page.wait_for_function(NONE_OPEN_JS, timeout=8000)
            check(P, status == 200, f"IME01: saving the composed text answered {status}")
            got = self.db_ft(4, d8)
            check(P, len(got) == 1 and got[0]["Text"] == text, f"IME01: stored text {[ascii(g['Text']) for g in got]}, expected the committed Hebrew text")
            check(P, ui.observe(page, CELL_TEXT_JS, arg=[sel, text], ms=8000), "IME01: the committed Hebrew text is not shown in the slot")
            check(P, ui.observe(page, CELL_CHIP_JS, arg=duty["sel"], ms=8000), "IME01: the peer's duty never appeared after the composition ended")
            check(P, ui.doc_origin(page) == origin and len(orec["data"]) == dmark and net.since(mark)["navs"] == 0, "IME01: the replay reloaded or asked for GetOnCallData")

    # ------------------------------------------------------------------------------------------------------------ UI05
    def tap_cell(self, page, row, date):
        """A real tap on a free point of the cell (the three duty rows are never lazy; ``reveal_row`` before a tap leaves the page where the sheet does not open)."""
        sel = ui.cell_selector(row, date)
        pos = page.evaluate(FREE_JS, [row, date])
        if not pos:
            raise AssertionError(f"no free point in {row} {date}")
        under = page.evaluate("""([s, p]) => { const r = document.querySelector(s).getBoundingClientRect(); const e = document.elementFromPoint(r.left + p.x, r.top + p.y);
          return { under: e ? e.tagName + '.' + e.className : null, rect: [r.left, r.top, r.width, r.height] }; }""", [sel, pos])
        page.evaluate("() => { window.__tapClicks = []; document.addEventListener('click', e => window.__tapClicks.push(e.target.tagName + '.' + e.target.className), true); }")
        page.locator(sel).tap(position=pos)
        try:
            page.wait_for_selector(".bottom-sheet--open", state="attached", timeout=8000)
        except PlaywrightTimeout:
            clicks = None
            try:
                clicks = page.evaluate("() => window.__tapClicks")
            except Exception:  # noqa: BLE001 - the page may have navigated away: that is part of the diagnosis
                pass
            raise AssertionError(f"the tap on {row} {date} at {pos} opened no sheet: {under}; click targets {clicks}; now on {ui.path_of(page.url)}; open: {self.state(page)}")
        page.wait_for_selector(".bottom-sheet--open .cal-access-sheet__btn", state="attached", timeout=8000)
        return page.evaluate(SHEET_JS)

    def case_ui05a(self):
        P = self.problems["UI05a"]
        rec = self.ev["cases"].setdefault("UI05a", {})
        d2, d13 = self.w.d(DAYS["slot"]), self.w.d(DAYS["empty"])
        with Section(P, "UI05a/touch-sheet"):
            page, net, orec = self.open_oc(MAIN, "t1", day=DAYS["slot"], regular=False, **PHONE)
            check(P, page.evaluate("() => matchMedia('(pointer: coarse)').matches"), "UI05a: the context is not a coarse pointer")
            sheet = self.tap_cell(page, ROW, d2)
            kinds = [e["kind"] for e in sheet["entries"]]
            rec["entries"] = sheet["entries"]
            check(P, sorted(kinds) == ["details", "freeText", "notes"], f"UI05a: the sheet of a cell with a chip, a text and a note offers {kinds}, expected freeText + notes + details")
            check(P, all(e["h"] >= 44 for e in sheet["entries"]), f"UI05a: an entry is lower than 44 px: {[e['h'] for e in sheet['entries']]}")
            notes = next((e for e in sheet["entries"] if e["kind"] == "notes"), None)
            check(P, bool(notes) and "(1)" in notes["text"], f"UI05a: the notes entry does not count the note: {notes and ascii(notes['text'])}")
            page.locator('.cal-access-sheet__btn[data-cal-access="details"]').tap()
            check(P, ui.observe(page, "() => !!document.querySelector('.assignment-details')", ms=8000), "UI05a: Details did not open the assignment details")
            check(P, ui.observe(page, "() => !document.querySelector('.bottom-sheet--open')", ms=4000), "UI05a: the sheet stayed open after Details")
            page.keyboard.press("Escape")
            ui.goto(page, self.oc_url(DAYS["slot"]))
            self.tap_cell(page, ROW, d2)
            page.locator('.cal-access-sheet__btn[data-cal-access="notes"]').tap()
            page.wait_for_url("**/Calendar/Notes**", timeout=10000)
            q = page.url.split("?", 1)[1] if "?" in page.url else ""
            check(P, f"kind=duty" in q and f"date={d2}" in q and "target=0" in q and "onduty" in q, f"UI05a: the notes page opened with {q}")
            ui.wait_fn(page, "() => !!document.getElementById('calNotesPageRoot') && document.getElementById('calNotesPageRoot').innerText.length > 40")
            txt = page.evaluate("() => document.getElementById('calNotesPageRoot').innerText")
            check(P, self.t_note in txt and self.t_ft in txt, "UI05a: the notes page lacks the slot's note or text")
            ui.goto(page, self.oc_url(DAYS["slot"]))
            self.tap_cell(page, ROW, d2)
            page.locator('.cal-access-sheet__btn[data-cal-access="freeText"]').tap()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            st = self.state(page)
            rec["editor"] = st["editor"]
            check(P, bool(st["editor"]) and st["editor"]["fullscreen"] and self.t_ft in (st["editor"]["value"] or ""), f"UI05a: the Edit free text entry did not open the full-screen editor with the text: {st['editor'] and {k: v for k, v in st['editor'].items() if k != 'value'}}")
            page.keyboard.press("Escape")
            self.close_all(page)
            ui.goto(page, self.oc_url(DAYS["empty"]))
            sheet = self.tap_cell(page, ROW, d13)
            rec["emptyEntries"] = sheet["entries"]
            check(P, "freeText" in [e["kind"] for e in sheet["entries"]] and "details" not in [e["kind"] for e in sheet["entries"]],
                  f"UI05a: the sheet of an empty cell offers {[e['kind'] for e in sheet['entries']]}")
            self.close_all(page)

    def case_ui05b(self):
        P = self.problems["UI05b"]
        rec = self.ev["cases"].setdefault("UI05b", {})
        d2 = self.w.d(DAYS["slot"])
        with Section(P, "UI05b/keyboard-chip-details"):
            page, net, orec = self.open_oc(MAIN, "k1", day=DAYS["slot"])
            self.close_all(page)
            sel = ui.cell_selector(ROW, d2)
            ui.reveal_row(page, ROW)
            page.focus(sel)
            seq, found = [], None
            for _ in range(8):
                page.keyboard.press("Tab")
                f = page.evaluate(FOCUS_CHIP_JS)
                seq.append(f)
                if f and f["stop"]:
                    found = f
                    break
            rec["tabSequence"] = seq
            if not check(P, found is not None, f"UI05b: Tab from the cell never reached the chip (8 presses): {[s and s['cls'][:30] for s in seq]}"):
                return
            check(P, found["role"] == "group" and (found["label"] or "").startswith("Details:") and found["tabindex"] == "0" and bool(found["describedby"]),
                  f"UI05b: the chip's role / name / tabindex / description are {found}")
            page.keyboard.press("Enter")
            check(P, ui.observe(page, "() => !!document.querySelector('.assignment-details')", ms=6000), "UI05b: Enter on the chip did not open the details")
            check(P, page.evaluate("() => !!document.activeElement && !!document.activeElement.closest('.assignment-details')"), "UI05b: the focus did not move into the details")
            page.keyboard.press("Escape")
            check(P, ui.observe(page, "() => !document.querySelector('.assignment-details')", ms=4000), "UI05b: Escape did not close the details")
            back = page.evaluate(FOCUS_CHIP_JS)
            check(P, bool(back and back["stop"]), f"UI05b: the focus did not return to the chip after Escape: {back}")
            other = ui.cell_selector(ROW, self.w.d(DAYS["header"]))
            page.focus(other)
            disarmed = page.evaluate("(s) => { const c = document.querySelector(s + ' .excel-calendar__assignment'); return c ? c.getAttribute('tabindex') : 'none'; }", sel)
            rec["afterLeaving"] = disarmed
            check(P, disarmed != "0", f"UI05b: the chip stayed a tab stop (tabindex={disarmed}) after the focus left its cell")

    def axe(self, page):
        with self.allow_axe(page):
            ui.inject_axe(page)
            return page.evaluate(AXE_JS)

    def case_ui05c(self):
        P = self.problems["UI05c"]
        rec = self.ev["cases"].setdefault("UI05c", {})
        with Section(P, "UI05c/axe-on"):
            page, net, orec = self.open_oc(MAIN, "axe", day=DAYS["slot"], regular=False, bypass_csp=True, **PHONE)
            self.axe_on["grid"] = self.axe(page)
            self.tap_cell(page, ROW, self.w.d(DAYS["slot"]))
            self.axe_on["sheet"] = self.axe(page)
            page.locator('.cal-access-sheet__btn[data-cal-access="freeText"]').tap()
            page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", timeout=8000)
            self.axe_on["editor"] = self.axe(page)
            self.close_all(page)
            rec["on"] = {k: [{"id": v["id"], "impact": v["impact"], "nodes": len(v["nodes"])} for v in vs] for k, vs in self.axe_on.items()}

    def classify_axe(self, on_vios, off_vios):
        off_keys = {(v["id"], n) for v in off_vios for n in v["nodes"]}
        off_count = {v["id"]: len(v["nodes"]) for v in off_vios}
        out = {"preExisting": [], "c29": [], "new": []}
        for v in on_vios:
            for n in v["nodes"]:
                item = {"rule": v["id"], "impact": v["impact"], "node": n[:160]}
                if (v["id"], n) in off_keys or (v["id"] in off_count and len(v["nodes"]) <= off_count[v["id"]]):
                    out["preExisting"].append(item)
                elif v["id"] == "target-size" and FEATURE_RE.search(n):
                    out["c29"].append(item)
                else:
                    out["new"].append(item)
        return out

    def case_ui05d(self):
        P = self.problems["UI05d"]
        rec = self.ev["cases"].setdefault("UI05d", {})
        with Section(P, "UI05d/axe-off-and-classification"):
            page, net, orec = self.open_oc(MAIN, "axeoff", day=DAYS["slot"], realtime=False, regular=False, bypass_csp=True, **PHONE)
            self.axe_off["grid"] = self.axe(page)
            rec["off"] = [{"id": v["id"], "impact": v["impact"], "nodes": len(v["nodes"])} for v in self.axe_off["grid"]]
            check(P, bool(self.axe_on), "UI05d: UI05c recorded no axe result to compare with (UI05c did not run)")
            report = {}
            for state, vios in self.axe_on.items():
                report[state] = self.classify_axe(vios, self.axe_off["grid"])
            rec["classification"] = report
            for state, cl in report.items():
                bad = [i for i in cl["new"] if i["impact"] in ("serious", "critical")]
                check(P, not bad, f"UI05d: the {state} view has NEW serious/critical axe violations (not in the switch-OFF grid): {bad[:4]}")
                if cl["new"] and not bad:
                    self.limit(f"UI05d: {state} view: {len(cl['new'])} new minor/moderate axe node(s) recorded, not failed: {[(i['rule'], i['node'][:60]) for i in cl['new'][:3]]}")
                if cl["c29"]:
                    self.limit(f"UI05d: {state} view: {len(cl['c29'])} target-size node(s) of annotation controls (C29 class): {[i['node'][:70] for i in cl['c29'][:3]]}")

    # ------------------------------------------------------------------------------------------------------------ LEG04
    def notify_click(self, page):
        page.locator(ASIDE + ' [data-act="notify"]').first.click()

    def case_leg04(self):
        P = self.problems["LEG04"]
        rec = self.ev["cases"].setdefault("LEG04", {})
        day = DAYS["leg"]
        d, sel = self.w.d(day), ui.cell_selector(ROW, self.w.d(day))
        duty = self.duty_peer(day, "leg04")
        holder = duty["uid"]
        email = db.scalar("SELECT Email FROM Users WHERE Id = ?", (holder,))
        sender = db.user_id(MAIN)
        title = self.en["CalendarNotify_Title"]
        note = self.tag("notify note")
        sent_re = re.escape(self.en["CalendarNotify_Sent"]).replace(r"\{0\}", "1")
        already = re.escape(self.en["CalendarNotify_AlreadySent"])
        with Section(P, "LEG04/notify"):
            page, net, orec = self.open_oc(MAIN, "s1", day=day)
            self.close_all(page)
            self.open_by_key(page, ROW, d)
            self.composer(page)
            page.locator("#calNoteText").press_sequentially(note)
            with page.expect_response(lambda r: r.request.method == "POST" and r.url.endswith("/Annotations/Note")) as info:
                page.click(ASIDE + " [data-act=save]")
            check(P, info.value.status == 201, f"LEG04: adding the note answered {info.value.status}")
            nid = (info.value.json().get("note") or {}).get("id")
            self.leg.update({"noteId": nid, "text": note, "date": d})
            ui.wait_fn(page, "(t) => Array.from(document.querySelectorAll('#calCellNotesAside li.cal-note .cal-note__text')).some(e => e.textContent === t)", arg=note)
            prev = self.page_get(page, f"/Api/Calendar/Annotations/NotifyPreview?scope={self.scope_oc}&kind=duty&date={d}&target=0&noteId={nid}")
            pj = prev["json"] or {}
            ids = [r["id"] for r in pj.get("recipients", [])]
            rec["preview"] = {"recipients": ids, "cannotSee": len(pj.get("cannotSee", [])), "hasToken": bool(pj.get("token")), "channels": pj.get("channels")}
            check(P, prev["status"] == 200 and ids == [holder], f"LEG04: the preview lists {ids}, expected only the holder {holder} (the sender {sender} excluded)")
            names = [r["name"] for r in pj.get("recipients", [])]
            mail0, n0 = len(mail_sink.read_mail(self.mail_out)), db.count("UserNotifications", "Type = 33 AND Id > ?", (self.floors["UserNotifications"],))
            self.notify_click(page)
            page.wait_for_function(DLG_JS, timeout=8000)
            body = page.evaluate(DLG_JS)
            check(P, self.en["CalendarNotify_WillNotify"] in body and all(n in body for n in names), f"LEG04: the confirmation does not list the holder: {ascii(body)[:200]}")
            check(P, note not in body, "LEG04: the confirmation shows the note text")
            page.locator('#js-feedback-confirm [data-action="ok"]').click()
            check(P, ui.observe(page, TOAST_RE_JS, arg=sent_re, ms=10000), f"LEG04: no success toast '{self.en['CalendarNotify_Sent']}' for 1 person: {self.state(page)['toasts']}")
            try:
                mails = db.wait_for(lambda: [m for m in sink_rows(self.mail_out, mail0) if m["subject"] == title], timeout=20, interval=0.5, what="the notification mail")
            except TimeoutError:
                mails = []
            rec["mail"] = [{"to": m["to"], "subject": m["subject"]} for m in mails]
            check(P, len(mails) == 1 and email.lower() in mails[0]["to"].lower(), f"LEG04: {len(mails)} notification mail(s) to {[m['to'] for m in mails]}, expected one to the holder")
            if mails:
                html = mails[0]["html"]
                check(P, note not in html and self.en["CalendarNotify_NoText"] in html, "LEG04: the mail carries the note text or lacks the privacy sentence")
                check(P, f"/Calendar/NoteLink?note={nid}" in html, "LEG04: the mail does not link to the note")
            rows = db.q("SELECT UserId, RelatedEntityType FROM UserNotifications WHERE Type = 33 AND Id > ? ORDER BY Id", (self.floors["UserNotifications"],))
            check(P, len(rows) - n0 == 1 and rows[-1]["UserId"] == holder and rows[-1]["RelatedEntityType"] == f"CellNote:v1:s{sender}",
                  f"LEG04: in-app notifications {rows[n0:]}, expected one to the holder from sender {sender}")
            audit = db.count("AuditLogs", "Action = 'CalendarAnnotationNotifySent' AND Id > ?", (self.floors["AuditLogs"],))
            check(P, audit == 1, f"LEG04: {audit} audit row(s) for the send, expected 1")
            # repeat: nothing new for the same text
            mail1 = len(mail_sink.read_mail(self.mail_out))
            self.notify_click(page)
            page.wait_for_function("() => !!document.querySelector('#js-feedback-confirm.is-open') || Array.from(document.querySelectorAll('.toast')).some(t => /already notified/.test(t.textContent))", timeout=8000)
            if page.evaluate(DLG_JS) is not None:
                page.locator('#js-feedback-confirm [data-action="ok"]').click()
            check(P, ui.observe(page, TOAST_RE_JS, arg=already, ms=10000), f"LEG04: a repeat did not say '{self.en['CalendarNotify_AlreadySent']}': {self.state(page)['toasts']}")
            quiet = not ui.observe(page, "() => false", ms=3000)
            again = [m for m in sink_rows(self.mail_out, mail1) if m["subject"] == title]
            rec["repeat"] = {"newMails": len(again)}
            check(P, quiet and not again, f"LEG04: a repeat sent {len(again)} more mail(s)")
            check(P, db.count("UserNotifications", "Type = 33 AND Id > ?", (self.floors["UserNotifications"],)) - n0 == 1, "LEG04: a repeat created another in-app notification")
            check(P, db.count("AuditLogs", "Action = 'CalendarAnnotationNotifySent' AND Id > ?", (self.floors["AuditLogs"],)) == 1, "LEG04: a repeat wrote another audit row")
            self.close_panel(page)

    def raw_post(self, persona, route, body, deliberate=()):
        """A POST of the persona's parked page WITHOUT the kit's 429 retry: here a 429 is the answer under test (the hourly limit), not the request rate limit."""
        page = self.actor(persona)
        self.pace(persona, 2)
        with self.allow(page, *deliberate):
            raw = page.evaluate(POST_JS, [API + route, body])
        self.hits[persona].append(time.monotonic())
        res = {"status": raw["status"], "text": raw["text"], "json": None}
        try:
            res["json"] = json.loads(raw["text"]) if raw["text"].strip() else None
        except ValueError:
            pass
        return res

    def case_leg04lim(self):
        P = self.problems["LEG04lim"]
        rec = self.ev["cases"].setdefault("LEG04lim", {})
        if not self.leg.get("noteId"):
            P.append("LEG04lim: LEG04 stored no note to send about (LEG04 did not run or failed early)")
            return
        nid, d = self.leg["noteId"], self.leg["date"]
        refused_msg = self.en["ANNOTATION_NOTIFY_RATE_LIMITED"]
        with Section(P, "LEG04lim/hourly-limit"):
            sends, version = 1, 1                                    # the UI send of LEG04
            version = db.scalar("SELECT Version FROM CalendarCellNotes WHERE Id = ?", (nid,))
            refused = None
            q = f"scope={self.scope_oc}&kind=duty&date={d}&target=0&noteId={nid}"
            for i in range(NOTIFY_RATE_LIMIT + 2):
                edit = self.post(MAIN, "NoteEdit", {"noteId": nid, "text": f"{self.leg['text']} v{i}", "baseVersion": version})
                if edit["status"] != 200:
                    raise AssertionError(f"LEG04lim: NoteEdit answered {edit['status']}: {edit['text'][:160]}")
                version = (edit["json"] or {}).get("note", {}).get("version", version + 1)
                prev = self.get(MAIN, API + "NotifyPreview?" + q)
                token = (prev["json"] or {}).get("token")
                if prev["status"] != 200 or not token:
                    raise AssertionError(f"LEG04lim: NotifyPreview answered {prev['status']} token={bool(token)}")
                res = self.raw_post(MAIN, "Notify", {"token": token}, deliberate=(429,))
                if res["status"] == 429:
                    refused = res
                    break
                if res["status"] != 200 or (res["json"] or {}).get("sent") != 1:
                    raise AssertionError(f"LEG04lim: Notify answered {res['status']}: {res['text'][:160]}")
                sends += 1
            audit = db.count("AuditLogs", "Action = 'CalendarAnnotationNotifySent' AND Id > ?", (self.floors["AuditLogs"],))
            rec["sends"], rec["audit"] = sends, audit
            check(P, refused is not None, f"LEG04lim: {sends} sends and still no refusal")
            check(P, sends == NOTIFY_RATE_LIMIT and audit == NOTIFY_RATE_LIMIT, f"LEG04lim: {sends} sends accepted ({audit} audit rows) before the refusal, expected exactly {NOTIFY_RATE_LIMIT}")
            if refused:
                j = refused["json"] or {}
                rec["refusal"] = {"status": refused["status"], "code": j.get("code") or j.get("error"), "message": j.get("message")}
                check(P, j.get("error") == "ANNOTATION_NOTIFY_RATE_LIMITED" and j.get("message") == refused_msg, f"LEG04lim: the 429 answer is {ascii(refused['text'])[:200]}")
            # the sender sees the limit message in the panel
            page, net, orec = self.open_oc(MAIN, "s1", day=DAYS["leg"])
            self.post(MAIN, "NoteEdit", {"noteId": nid, "text": f"{self.leg['text']} last", "baseVersion": version})
            st = self.open_by_marker(page, "duty", d, ROW)          # (Shift+F2 opens the panel on a NEW note: the notify button only shows while no editor is open)
            if not check(P, '"notify"' in json.dumps(st["buttons"]) or any("[notify]" in b for b in st["buttons"]), f"LEG04lim: the panel offers no notify button: {st['buttons']} editor={st['editor'] and st['editor']['mode']} banners={st['banners']}"):
                return
            with self.allow(page, 429):
                self.notify_click(page)
                page.wait_for_function(DLG_JS, timeout=8000)
                page.locator('#js-feedback-confirm [data-action="ok"]').click()
                shown = ui.observe(page, TOAST_RE_JS, arg=re.escape(refused_msg), ms=10000)
            check(P, shown, f"LEG04lim: the panel did not show the limit message: {self.state(page)['toasts']}")
            self.close_panel(page)

    # ------------------------------------------------------------------------------------------------------------ UI06
    def enter_draft(self, page):
        with page.expect_navigation(wait_until="domcontentloaded"):
            page.locator("#enterDraftBtn").click()
        page.wait_for_load_state("networkidle")
        check(self._cur, "DraftMode=true" in page.url, f"the draft page is not in draft mode: {ui.path_of(page.url)}")

    def stage_ft(self, page, row, date, text, P, what):
        """Type ``text`` in the cell's Free Text editor in a draft and save: ONE write request, ``POST Annotations/Draft/FreeText``, and no live FreeText write."""
        posts = []
        page.on("request", lambda q: posts.append(f"{q.method} {q.url.replace(ui.base(), '').split('?')[0]}") if q.method != "GET" and "Telemetry" not in q.url else None)
        sel = self.ft_open(page, row, date)
        page.locator(".cal-ft-editor__input").press_sequentially(text)
        with page.expect_response(lambda r: r.request.method == "POST" and "Draft/FreeText" in r.url) as info:
            page.keyboard.press("Control+Enter")
        check(P, info.value.status == 200, f"{what}: staging answered {info.value.status}")
        page.wait_for_function(NONE_OPEN_JS, timeout=8000)
        check(P, ui.observe(page, CELL_TEXT_JS, arg=[sel, text], ms=8000), f"{what}: the staged text is not shown in the drafter's cell")
        cell = page.evaluate(CELL_READ_JS, sel)
        check(P, cell["draft"] and cell["draftLabel"], f"{what}: the drafter's cell does not mark the text as a draft: {cell}")
        writes = [p for p in posts if "/Annotations/" in p]
        check(P, writes == ["POST /Api/Calendar/Annotations/Draft/FreeText"], f"{what}: the save made these write requests {writes}, expected exactly one POST Draft/FreeText")
        return sel

    def commit(self, page, handler, P, what):
        with page.expect_response(lambda r: handler in r.url and r.request.method == "POST") as info:
            page.locator("#commitDraftBtn").click()
        check(P, info.value.status == 200, f"{what}: the commit answered {info.value.status}")

    def case_ui06c(self):
        P = self._cur = self.problems["UI06C"]
        rec = self.ev["cases"].setdefault("UI06C", {})
        text = self.tag("chores draft text")
        date = self.w.d(5)
        with Section(P, "UI06C/chores-draft"):
            a, _ = self.open_chores(MAIN, "da")
            b, _ = self.open_chores(DOER, "db")
            row = self.own
            self.enter_draft(a)
            sel = self.stage_ft(a, row, date, text, P, "UI06C")
            check(P, db.count("CalendarFreeTexts", "Text = ?", (text,)) == 0, "UI06C: the staged text is already a live text")
            ui.goto(b, self.chores_url())
            ui.reveal_row(b, row)
            seen = b.evaluate(CELL_READ_JS, ui.cell_selector(row, date))
            check(P, seen is not None and seen["text"] is None, f"UI06C: the colleague sees the staged text before the commit: {seen}")
            with self.allow(a, 409):                       # the page's reads of the now-committed session answer 409 DRAFT_INACTIVE and fall back to the live cell (calendar-draft-commit.js)
                self.commit(a, "CommitChoreDraft", P, "UI06C")
                check(P, bool(db.wait_for(lambda: db.count("CalendarFreeTexts", "Text = ?", (text,)) == 1, timeout=15, interval=0.3, what="the committed Free Text")), "UI06C: the commit did not publish the text")
                ui.observe(a, "() => false", ms=2500)
            ui.goto(b, self.chores_url())
            ui.reveal_row(b, row)
            seen = b.evaluate(CELL_READ_JS, ui.cell_selector(row, date))
            check(P, seen is not None and seen["text"] == text and not seen["draft"], f"UI06C: the colleague does not see the committed text: {seen}")
            rec["rows"] = db.q("SELECT ScopeKey, AnchorKind, TargetId, Date FROM CalendarFreeTexts WHERE Text = ?", (text,))

    def case_ui06o(self):
        P = self._cur = self.problems["UI06O"]
        rec = self.ev["cases"].setdefault("UI06O", {})
        text = self.tag("on-call draft text")
        day = DAYS["draft"]
        date = self.w.d(day)
        with Section(P, "UI06O/on-call-draft"):
            a, _, arec = self.open_oc(MAIN, "da", day=day)
            b, _, brec = self.open_oc(READER, "db", day=day)
            self.enter_draft(a)
            fmark = len(brec["frames"])
            sel = self.stage_ft(a, ROW, date, text, P, "UI06O")
            check(P, db.count("CalendarFreeTexts", "Text = ?", (text,)) == 0, "UI06O: the staged text is already a live text")
            ui.goto(b, self.oc_url(day))
            seen = b.evaluate(CELL_READ_JS, sel)
            check(P, seen is not None and seen["text"] is None, f"UI06O: the colleague sees the staged text before the commit: {seen}")
            check(P, not any(text in json.dumps(f["args"], ensure_ascii=False) for f in brec["frames"][fmark:]), "UI06O: a realtime frame carried the staged text")
            with self.allow(a, 409):                       # see UI06C
                self.commit(a, "CommitDraft", P, "UI06O")
                check(P, bool(db.wait_for(lambda: db.count("CalendarFreeTexts", "Text = ?", (text,)) == 1, timeout=15, interval=0.3, what="the committed Free Text")), "UI06O: the commit did not publish the text")
                ui.observe(a, "() => false", ms=2500)
            ui.goto(b, self.oc_url(day))
            seen = b.evaluate(CELL_READ_JS, sel)
            check(P, seen is not None and seen["text"] == text and not seen["draft"], f"UI06O: the colleague does not see the committed text: {seen}")
            rec["rows"] = db.q("SELECT ScopeKey, AnchorKind, TargetId, Date FROM CalendarFreeTexts WHERE Text = ?", (text,))

    # ------------------------------------------------------------------------------------------------------------ HE01
    def case_he01(self):
        P = self.problems["HE01"]
        rec = self.ev["cases"].setdefault("HE01", {})
        day = DAYS["he"]
        d = self.w.d(day)
        text = f"גיבוי B3 דחוף {self.label}"
        note = f"הערה בעברית {self.label}"
        duty = self.duty_peer(day, "he01")
        with Section(P, "HE01/hebrew-rtl"):
            page, net, orec = self.open_oc(MAIN, "he", day=day, culture="he-IL")
            self.close_all(page)
            st = page.evaluate("() => ({ dir: document.documentElement.dir, lang: document.documentElement.lang })")
            check(P, st["dir"] == "rtl" and st["lang"].startswith("he"), f"HE01: the page is {st}, expected rtl / he")
            sel = self.ft_open(page, ROW, d)
            status = self.ft_save(page, text)
            check(P, status == 200, f"HE01: saving the Hebrew text answered {status}")
            got = self.db_ft(4, d)
            check(P, len(got) == 1 and got[0]["Text"] == text, f"HE01: the stored text differs from the typed one: {[ascii(g['Text']) for g in got]}")
            check(P, ui.observe(page, CELL_TEXT_JS, arg=[sel, text], ms=8000), "HE01: the Hebrew text is not shown in the slot")
            tag = page.evaluate("(s) => document.querySelector(s + ' .cal-annot__text').tagName", sel)
            check(P, tag == "BDI", f"HE01: the preview is a {tag}, expected a bdi (mixed Hebrew / Latin text)")
            self.open_by_key(page, ROW, d)
            self.composer(page)
            page.locator("#calNoteText").press_sequentially(note)
            with page.expect_response(lambda r: r.request.method == "POST" and r.url.endswith("/Annotations/Note")) as info:
                page.click(ASIDE + " [data-act=save]")
            check(P, info.value.status == 201, f"HE01: adding the Hebrew note answered {info.value.status}")
            ui.wait_fn(page, "(t) => Array.from(document.querySelectorAll('#calCellNotesAside li.cal-note .cal-note__text')).some(e => e.textContent === t)", arg=note)
            panel = self.panel(page)
            check(P, panel["dir"] == "rtl" and has_hebrew(panel["title"] or ""), f"HE01: the panel is dir={panel['dir']} title={ascii(panel['title'])}")
            self.notify_click(page)
            page.wait_for_function(DLG_JS, timeout=8000)
            body = page.evaluate(DLG_JS)
            rec["dialog"] = ascii(body)[:160]
            check(P, self.he["CalendarNotify_WillNotify"] in body and has_hebrew(body), f"HE01: the notify confirmation is not the Hebrew one: {ascii(body)[:160]}")
            page.locator('#js-feedback-confirm [data-action="cancel"]').click()
            page.wait_for_function("() => !document.querySelector('#js-feedback-confirm.is-open')", timeout=5000)
            self.close_panel(page)
        # The app learns a person's language from the culture cookie: put MAIN back to English NOW (the Hebrew context is closed first - an open page keeps
        # re-learning he-IL), or every later answer of the app to MAIN (the limit message, the pages) would be Hebrew.
        self.drop(MAIN, "he")
        self.restore_languages()

    # ------------------------------------------------------------------------------------------------------------ clean-up
    def remove_b3_fixtures(self):
        label, f = self.label, self.floors
        out = {}
        out["draftAnnotations"] = db.fixture_write("DELETE FROM DraftAnnotationChanges WHERE DraftSessionId > ?", (self.sess_floor,), label=label)[0]
        out["draftDutyCells"] = db.fixture_write("DELETE FROM DraftDutyCells WHERE DraftSessionId > ?", (self.sess_floor,), label=label)[0]
        out["freeTextRevisions"] = db.fixture_write("DELETE FROM CalendarFreeTextRevisions WHERE Id > ? OR FreeTextId IN (SELECT Id FROM CalendarFreeTexts WHERE Id > ?)",
                                                     (f["CalendarFreeTextRevisions"], f["CalendarFreeTexts"]), label=label)[0]
        out["freeTexts"] = db.fixture_write("DELETE FROM CalendarFreeTexts WHERE Id > ?", (f["CalendarFreeTexts"],), label=label)[0]
        out["onDuties"] = db.fixture_write("DELETE FROM OnDuties WHERE Id > ?", (f["OnDuties"],), label=label)[0]
        out["dutyTypes"] = db.fixture_write("DELETE FROM OnDutyTypeConfigs WHERE Id > ?", (f["OnDutyTypeConfigs"],), label=label)[0]
        out["notifications"] = db.fixture_write("DELETE FROM UserNotifications WHERE Id > ?", (f["UserNotifications"],), label=label)[0]
        out["auditNotify"] = db.fixture_write("DELETE FROM AuditLogs WHERE Action = 'CalendarAnnotationNotifySent' AND Id > ?", (f["AuditLogs"],), label=label)[0]
        self.ev["cleanupB3"] = out
        left = self.remove_chb_fixtures()
        left.update({"freeTexts": db.count("CalendarFreeTexts", "Id > ?", (f["CalendarFreeTexts"],)), "onDuties": db.count("OnDuties", "Id > ?", (f["OnDuties"],)),
                     "draftAnnotations": db.count("DraftAnnotationChanges", "DraftSessionId > ?", (self.sess_floor,)),
                     "dutyTypes": db.count("OnDutyTypeConfigs", "Id > ?", (f["OnDutyTypeConfigs"],))})
        return left


def run_case(r, name):
    if name == "C17on":
        r.case_c17oc("C17on", True)
    elif name == "C17off":
        r.case_c17oc("C17off", False)
    elif name == "R93off":
        r.case_r93("R93off", False)
    else:
        getattr(r, "case_" + name.lower())()


def run(ctx):
    r = Run(ctx)
    ev = r.ev
    ev.update(identity(__file__))
    here = os.path.dirname(os.path.abspath(__file__))
    ev["kitSha256"] = {n: hashlib.sha256(open(os.path.join(here, n), "rb").read()).hexdigest() for n in ("ch_kit.py", "test_ch_chores.py")}
    by_lower = {c.lower(): c for c in ALL}
    wanted = [by_lower.get(c.strip().lower(), c.strip()) for c in (ctx.args.get("cases") or ",".join(ALL)).split(",") if c.strip()]
    bad = [c for c in wanted if c not in ALL]
    if bad:
        raise common.ConfigError(f"--arg cases={ctx.args.get('cases')}: unknown case(s) {bad}; known: {list(ALL)}")
    partial = set(wanted) != set(ALL)
    ev["casesRequested"], ev["partialRun"] = wanted, partial
    r.initial_switch = r.switch_row()
    ev["initialSwitch"] = r.initial_switch
    before = after = leftovers = None
    timing = {}

    def go(names, on):
        todo = [c for c in names if c in wanted]
        if not todo:
            return
        with Section(r.problems["setup"], f"setup/switch-{'on' if on else 'off'}"):
            if r.switch_row() != on:
                r.set_switch(on)
            r.switch_on = on
        for c in todo:
            t0 = time.monotonic()
            with Section(r.problems[c], f"{c}/case"):
                run_case(r, c)
            timing[c] = round(time.monotonic() - t0, 1)

    try:
        with Section(r.problems["setup"], "setup"):
            before = db.table_digests(B3_TABLES)
            ev["auditBefore"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
            ev["window"] = r.w.record()
            busy = db.q("SELECT Date FROM OnDuties WHERE Date >= ? AND Date <= ? AND CanceledAt IS NULL", (r.w.d(0), r.w.d(13)))
            check(r.problems["setup"], not busy, f"setup: the window already holds on-duty rows {busy[:3]}")
        go(ON_CASES, True)
        go(OFF_CASES, False)
    finally:
        ev["timingSeconds"] = timing
        for k in list(r.pages):
            r.drop(*k)
        try:
            if r.initial_switch is not None and r.switch_row() != r.initial_switch:
                r.set_switch(bool(r.initial_switch))
            elif r.initial_switch is None and r.switch_row():
                r.set_switch(False)
        except Exception as ex:  # noqa: BLE001 - recorded: the cleanup must still run
            r.problems["setup"].append(f"the switch was not put back to {r.initial_switch}: {err_text(ex)}")
        try:
            leftovers = r.remove_b3_fixtures()
        except Exception as ex:  # noqa: BLE001 - recorded; the run fails below
            leftovers = {"cleanupFailed": err_text(ex)}
        try:
            r.restore_languages()
        except Exception as ex:  # noqa: BLE001 - recorded
            r.problems["setup"].append(f"the language restore failed: {err_text(ex)}")
        after = db.table_digests(B3_TABLES)
        ev["finalSwitch"] = r.switch_row()
        ev["auditAfter"] = {t: db.count(t) for t in ("AuditLogs", "UserNotifications")}
    ev["cleanup"] = leftovers
    diff = db.diff_digests(before, after) if before is not None and after is not None else {"unknown": True}
    ev["digestDiff"] = diff
    ev["mailsAfterFloor"] = len(sink_rows(r.mail_out, r.mail_floor))
    cases = {}
    for case in B3_CASES:
        probs = r.problems[case]
        ran = case == "setup" or case in wanted
        cases[case] = {"result": ("PASS" if not probs else "FAIL") if ran else "NOT RUN", "problems": probs}
    for c, v in cases.items():
        r.ev["cases"].setdefault(c, {}).update(v)
    problems = [p for c, probs in r.problems.items() for p in probs]
    if r.page_errors:
        problems.append(f"uncaught page errors: {r.page_errors[:5]}")
    if r.dialogs:
        problems.append(f"native dialogs opened: {r.dialogs[:5]}")
    known = [c for c in r.console_errors if c.startswith(("mil1:", "group1:")) and "Shadow refresh failed" in c]      # switch OFF, GetChoresData 403 (review-CH-01 I-1 / C35)
    ev["knownConsoleErrors"] = known
    other = [c for c in r.console_errors if c not in known]
    if other:
        problems.append(f"console errors: {other[:5]}")
    if r.unexpected:
        problems.append(f"unexpected failed requests ({len(r.unexpected)}): {r.unexpected[:6]}")
    if r.csp:
        problems.append(f"CSP reports: {r.csp[:3]}")
    if leftovers and "cleanupFailed" in leftovers:
        problems.append(f"the cleanup itself failed: {leftovers['cleanupFailed']}")
    elif leftovers and any(v for k, v in leftovers.items() if isinstance(v, int) and k != "unlabelledNotes"):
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
    ev["axe"] = {"on": {k: [{"id": v["id"], "impact": v["impact"], "nodes": len(v["nodes"])} for v in vs] for k, vs in r.axe_on.items()},
                 "off": {k: [{"id": v["id"], "impact": v["impact"], "nodes": len(v["nodes"])} for v in vs] for k, vs in r.axe_off.items()}}
    ctx.save("evidence", ev)
    sha7 = (ctx.cfg.build_sha or "unknown")[:7]
    summary = {c: v["result"] for c, v in cases.items()}
    assert not problems, f"{len(problems)} problem(s) on build {sha7} (cases: " + ", ".join(f"{c}={s}" for c, s in summary.items()) + "):\n  - " + "\n  - ".join(problems[:150])
    return {"build": sha7, "cases": summary, "cleanup": leftovers, "duties": len(r.duties)}
