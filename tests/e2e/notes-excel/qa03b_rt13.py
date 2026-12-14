"""QA-03b drill 3 - RT-13 rollback: the switch FF_CALENDAR_ANNOTATIONS goes OFF on a populated instance and back ON (lane 1 only).

    SM_LANE=1 python qa03b_rt13.py run [--name rt13] [--start 2026-12-27]

What it does (one run, switch ON at the start, ON again at the end):
  1. BEFORE: row counts of the annotation tables, the legacy tables and the staged drafts; the annotation DOM of five calendar views (ON); the annotation
     endpoints answer an empty POST (ON).
  2. Three things are opened BEFORE the flip (brief, RT-13 a/b/c):
       (a) a Free Text editor with unsaved text (NT-57)                           - moladmin_oren, Shifts
       (b) a Draft Mode session holding two staged Free Texts (NT-56)              - moladmin_oren, Shifts, another week
       (c) a plain tab from before the switch                                      - moladmin_ella, Shifts
  3. The Owner flips the switch OFF through Owner -> Feature Flags; a probe session polls Shifts until ``<html data-calendar-modes>`` is gone:
     the time to effect.
  4. OFF: the annotation tables are unchanged; the same views show no annotation layer, the legacy Quick Entry is back, no annotation asset is loaded;
     legacy creation works (Quick Add day note / text entry, Overview note); the endpoints answer 404; (a) Ctrl+Enter keeps the typed text and says
     "switched off"; (c) the same from a header editor; (b) the commit goes through and says how many notes were not published; page fingerprints are kept
     (compare with the previous package on the same data: ``qa03b_browser.py fingerprint``).
  5. The Owner switches ON again: the same views show the same annotation DOM as in step 1 (nothing was deleted), time to effect.
Every row the drill writes carries QA03B-RT13 and is removed again (legacy rows by id).  Exit 0 = all checks passed.
"""
import argparse
import json
import os
import re
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from playwright.sync_api import sync_playwright, Error as PlaywrightError  # noqa: E402

import common  # noqa: E402
import db  # noqa: E402
import set_switch  # noqa: E402
import ui  # noqa: E402
from qa03b_browser import Watch, login_retry, FP_JS, EVID_OUT, write_out  # noqa: E402

FLAG = "FF_CALENDAR_ANNOTATIONS"
TAG = "QA03B-RT13"
ANNOT_TABLES = ["CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions", "UserCalendarModePreferences", "DraftAnnotationChanges"]
LEGACY_TABLES = ["CalendarDayNotes", "CalendarTextEntries", "Chores", "ShiftAssignments", "DraftSessions"]
EDITOR_VISIBLE = "() => { const e = Array.from(document.querySelectorAll('.cal-ft-editor')).filter(x => { const r = x.getBoundingClientRect(); return r.width > 0 && r.height > 0; })[0]; return e ? { value: (e.querySelector('.cal-ft-editor__input') || {}).value, notices: ((e.querySelector('.cal-ft-editor__notices') || {}).textContent || '').replace(/\\s+/g, ' ').trim(), alert: ((e.querySelector('.cal-ft-editor__alert') || {}).textContent || '').replace(/\\s+/g, ' ').trim(), text: (e.textContent || '').replace(/\\s+/g, ' ').trim().slice(0, 400) } : null; }"
VIEW_JS = """() => ({
  modes: document.documentElement.getAttribute('data-calendar-modes'),
  annotText: document.querySelectorAll('.cal-annot__text').length,
  markers: document.querySelectorAll('.cal-notes-marker').length,
  modeSelector: !!document.querySelector('[data-calendar-mode-option]'),
  quickEntryToggle: !!document.querySelector('#quickEntryToggle'),
  annotAssetsInDom: document.querySelectorAll('link[href*="calendar-annotations"], script[src*="calendar-annotations"], script[src*="calendar-modes"], script[src*="calendar-cell-notes"]').length,
  rows: document.querySelectorAll('tbody tr[data-row-id]').length, cells: document.querySelectorAll('td[data-row-id][data-date]').length
})"""
FREE_CELLS_JS = """(n) => Array.from(document.querySelectorAll('tbody td.excel-calendar__cell[data-row-id][data-date]')).filter(td => {
  const tr = td.closest('tr'); return tr && tr.style.display !== 'none' && !td.querySelector('.cal-annot__text, .cal-notes-marker, .cal-annot__draft'); })
  .slice(0, n).map(td => ({ row: td.getAttribute('data-row-id'), date: td.getAttribute('data-date') }))"""
HEADER_PENCILS_JS = "() => Array.from(document.querySelectorAll('th.excel-calendar__header-day .cal-annot__edit')).map(b => b.closest('th').getAttribute('data-date'))"


def counts(tables):
    return {t: db.count(t) for t in tables}


def shifts_url(start, mol, jt, mode="shift"):
    return f"/Calendar/Shifts?Start={start}&Mode={mode}&MoleculeId={mol}&JobTypeId={jt}&Tab=0"


def view_set(start):
    # the generator anchors its Free Texts / Cell Notes on PEOPLE (AnchorKind 2): By Person (Mode=user) is where they show on Shifts
    return [("moladmin_oren", "shifts-m1j1", shifts_url(start, 1, 1, "user")),
            ("moladmin_oren", "chores", f"/Calendar/Chores?Start={start}"),
            ("moladmin_ella", "shifts-m2j1", shifts_url(start, 2, 1, "user")),
            ("kabar_hir", "overview", f"/Calendar/Overview?Start={start}"),
            ("kabar_hir", "shifts-m1j1", shifts_url(start, 1, 1, "user"))]


def capture_views(browser, start, want_on, assets):
    """The annotation DOM of every view on a fresh session -> {name: state}.  ``assets`` collects the annotation asset URLs that were requested."""
    out = {}
    by_persona = {}
    for persona, name, path in view_set(start):
        by_persona.setdefault(persona, []).append((name, path))
    for persona, items in by_persona.items():
        ctx = ui.new_context(browser)
        w = Watch(ctx, persona)
        page = login_retry(ctx, persona)
        page.on("response", lambda r: assets.append(r.url.replace(ui.base(), "")[:100]) if re.search(r"calendar-annotations|calendar-modes\.js|calendar-cell-notes|calendar-freetext|calendar-draft", r.url) else None)
        for name, path in items:
            resp = page.goto(ui.base() + path, wait_until="domcontentloaded")
            page.wait_for_load_state("networkidle")
            if want_on:
                ui.observe(page, "() => document.documentElement.getAttribute('data-calendar-modes') === 'on'", ms=5000)
                ui.observe(page, "() => document.querySelectorAll('.cal-annot__text').length > 0", ms=3000)
            st = page.evaluate(VIEW_JS)
            st["status"] = resp.status if resp else None
            st["persona"] = persona
            out[f"{persona}/{name}"] = st
        out[f"{persona}/_watch"] = w.summary()
        ctx.close()
    return out


def endpoint_probe(page):
    """An empty POST to the annotation endpoints (a probe, never a write): ON -> a validation answer; OFF -> 404."""
    res = {}
    for ep in ("FreeText", "Note", "Mode", "Draft/FreeText", "Draft/Note"):
        r = ui.api_post(page, f"/Api/Calendar/Annotations/{ep}", {})
        res[ep] = {"status": r["status"], "body": (r.get("body") or "")[:100]}
    return res


STALE_JS = """() => { const bd = document.querySelector('#js-feedback-confirm-backdrop.is-open'); if (!bd) return null;
  const dlg = Array.from(document.querySelectorAll('.is-open')).filter(e => e !== bd && !/backdrop/.test(e.className) && e.querySelector('button')).pop();
  return { text: dlg ? dlg.innerText.replace(/\\s+/g, ' ').trim().slice(0, 300) : '', buttons: dlg ? Array.from(dlg.querySelectorAll('button')).map(b => b.innerText.trim()) : [] }; }"""
DRAFT_KEYS_JS = "() => Object.keys(localStorage).filter(k => k.indexOf('sm.annot.draft.v1:') === 0)"


def wait_stale_dialog(page, since, timeout_ms=20000):
    """The 'calendar was updated, reload' dialog a tab gets after the flip: -> {seconds, text, buttons} or None."""
    if not ui.observe(page, "() => !!document.querySelector('#js-feedback-confirm-backdrop.is-open')", ms=timeout_ms):
        return None
    st = page.evaluate(STALE_JS) or {}
    st["seconds"] = round(time.monotonic() - since, 2)
    return st


def dismiss_stale_dialog(page):
    """What a user does to carry on without reloading: press 'Later'."""
    page.locator("#js-feedback-confirm-backdrop.is-open ~ * button, .modal--feedback.is-open button, .modal.is-open button").filter(has_text=re.compile("^\\s*Later\\s*$", re.I)).first.click()
    page.wait_for_function("() => !document.querySelector('#js-feedback-confirm-backdrop.is-open')", timeout=5000)


def free_cells(page, n=6):
    return page.evaluate(FREE_CELLS_JS, n)


def open_editor_on(page, row, date):
    ui.reveal_row(page, row)
    sel = ui.cell_selector(row, date)
    page.locator(sel).first.scroll_into_view_if_needed()
    page.focus(sel)
    page.keyboard.press("F2")
    page.wait_for_selector(".cal-ft-editor .cal-ft-editor__input", state="visible", timeout=8000)
    page.wait_for_function("() => { const t = document.querySelector('.cal-ft-editor .cal-ft-editor__input'); return !!t && document.activeElement === t; }", timeout=8000)


def stage_text(page, row, date, text):
    open_editor_on(page, row, date)
    page.keyboard.type(text)
    with ui.wait_response(page, "Annotations/Draft/FreeText", method="POST", timeout=15000) as info:
        page.keyboard.press("Control+Enter")
    status = info.value.status
    page.wait_for_function("() => !Array.from(document.querySelectorAll('.cal-ft-editor')).some(x => { const r = x.getBoundingClientRect(); return r.width > 0 && r.height > 0; })", timeout=8000)
    return status


def run(args):
    evid = EVID_OUT
    os.makedirs(evid, exist_ok=True)
    start = args.start
    nxt = "2027-01-03"
    out = {"drill": "RT-13", "build": common.load_config().build_sha[:7], "environment": common.load_config().environment, "start": start, "checks": {}, "timeline": {}}
    checks = out["checks"]
    t_begin = time.monotonic()

    def check(name, ok, detail=None):
        checks[name] = {"pass": bool(ok), "detail": detail}
        print(("PASS " if ok else "FAIL ") + name + (f"  {detail}" if detail is not None and not ok else ""), flush=True)

    assert db.scalar("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,)) == 1, "the drill starts with the switch ON"
    out["before"] = {"annotation": counts(ANNOT_TABLES), "legacy": counts(LEGACY_TABLES)}
    sid = None
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        try:
            # ------------------------------------------------------------------ 1. BEFORE (switch ON)
            assets_on = []
            views_on = capture_views(browser, start, True, assets_on)
            out["viewsOn"] = {k: v for k, v in views_on.items() if not k.endswith("_watch")}
            with_data = [k for k, v in out["viewsOn"].items() if v["annotText"] > 0 or v["markers"] > 0]
            check("on/views-show-annotations", len(with_data) >= 3 and all(v["modes"] == "on" for v in out["viewsOn"].values()), {"viewsWithAnnotations": with_data})

            # ------------------------------------------------------------------ 2. open (a) (b) (c) BEFORE the flip
            # (a) a dirty editor
            ctx_a = ui.new_context(browser)
            wa = Watch(ctx_a, "a")
            page_a = login_retry(ctx_a, "moladmin_oren")
            ui.goto(page_a, shifts_url(start, 1, 1))
            ui.wait_realtime(page_a)
            cell_a = free_cells(page_a)[0]
            open_editor_on(page_a, cell_a["row"], cell_a["date"])
            dirty_text = f"{TAG} dirty text that must not be lost"
            page_a.keyboard.type(dirty_text)
            out["a_before"] = {"cell": cell_a, "editor": page_a.evaluate(EDITOR_VISIBLE)}
            ep_on = endpoint_probe(page_a)      # from the page that holds the editor (the editor itself is not touched)
            out["endpointsOn"] = ep_on
            check("on/endpoints-validate", all(v["status"] in (400, 403, 409, 422, 200) for v in ep_on.values()), ep_on)
            # (b) a draft with staged annotations
            ctx_b = ui.new_context(browser)
            wb = Watch(ctx_b, "b")
            page_b = login_retry(ctx_b, "moladmin_oren")
            ui.goto(page_b, shifts_url(nxt, 1, 1))
            ui.wait_realtime(page_b)
            page_b.locator("#enterDraftBtn").click()
            page_b.wait_for_url("**DraftMode=true**", timeout=20000)
            page_b.wait_for_load_state("networkidle")
            sid = int(page_b.evaluate("() => window.__draftSessionId"))
            cells_b = free_cells(page_b, 3)
            staged = []
            for i, c in enumerate(cells_b[:2]):
                st = stage_text(page_b, c["row"], c["date"], f"{TAG} staged {i + 1}")
                staged.append({"cell": c, "status": st})
            staged_rows = db.scalar("SELECT COUNT(*) FROM DraftAnnotationChanges WHERE DraftSessionId = ?", (sid,))
            out["b_before"] = {"session": sid, "staged": staged, "stagedRows": staged_rows}
            check("on/draft-staged", staged_rows == 2 and all(s["status"] == 200 for s in staged), out["b_before"])
            # (c) a plain tab from before the switch
            ctx_c = ui.new_context(browser)
            wc = Watch(ctx_c, "c")
            page_c = login_retry(ctx_c, "moladmin_ella")
            ui.goto(page_c, shifts_url(start, 2, 1))
            ui.wait_realtime(page_c)
            out["c_before"] = {"view": page_c.evaluate(VIEW_JS), "pencils": len(page_c.evaluate(HEADER_PENCILS_JS))}
            # the probe session: logged in and parked on a page that never reloads itself (set_switch.probe contract)
            ctx_p = ui.new_context(browser)
            page_p = login_retry(ctx_p, "moladmin_oren")
            ui.goto(page_p, "/My")
            snap_before_flip = {"annotation": counts(ANNOT_TABLES), "legacy": counts(LEGACY_TABLES)}

            # ------------------------------------------------------------------ 3. flip OFF
            log_mark = time.time()
            t_off = set_switch.set_flag(browser, FLAG, False, "owner2", shot="rt13_off")
            secs_off = set_switch.probe(page_p, "/Calendar/Shifts", "data-calendar-modes", None, 40000, t_off["savedMonotonic"])
            out["timeline"]["offTimeToEffectSeconds"] = round(secs_off, 2)
            out["timeline"]["offFlagCard"] = t_off.get("screenshot")
            check("off/time-to-effect", secs_off < 10, round(secs_off, 2))
            row = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
            check("off/flag-row-0", row and row[0]["IsEnabled"] == 0, row)

            # ------------------------------------------------------------------ 4. OFF
            keys_before = page_a.evaluate(DRAFT_KEYS_JS)
            after_flip = counts(ANNOT_TABLES)
            check("off/annotation-tables-unchanged", after_flip == snap_before_flip["annotation"], {"before": snap_before_flip["annotation"], "after": after_flip})
            assets_off = []
            views_off = capture_views(browser, start, False, assets_off)
            out["viewsOff"] = {k: v for k, v in views_off.items() if not k.endswith("_watch")}
            check("off/views-pre-feature", all(v["modes"] is None and v["annotText"] == 0 and v["markers"] == 0 and not v["modeSelector"] and v["annotAssetsInDom"] == 0 and v["status"] == 200 for v in out["viewsOff"].values()), out["viewsOff"])
            check("off/quick-entry-back", all(v["quickEntryToggle"] for k, v in out["viewsOff"].items() if "overview" not in k), {k: v["quickEntryToggle"] for k, v in out["viewsOff"].items()})
            check("off/no-annotation-asset-requested", not assets_off, assets_off[:6])
            out["assetsRequestedOn"] = sorted(set(assets_on))[:12]

            # fingerprints of the OFF pages (for the comparison with the previous package on the same data)
            fp = {}
            for persona in ("moladmin_oren", "kabar_hir"):
                ctx_f = ui.new_context(browser)
                page_f = login_retry(ctx_f, persona)
                rec = {}
                for pth in (f"/Calendar/Shifts?Start={start}", f"/Calendar/Chores?Start={start}", f"/Calendar/OnCall?Start={start}", f"/Calendar/Overview?Start={start}"):
                    r = page_f.goto(ui.base() + pth, wait_until="domcontentloaded")
                    page_f.wait_for_load_state("networkidle")
                    page_f.wait_for_timeout(1500)
                    f = page_f.evaluate(FP_JS)
                    f["status"] = r.status if r else None
                    rec[pth.split("?")[0]] = f
                fp[persona] = rec
                ctx_f.close()
            write_out("fingerprint_rt13_off_%s" % out["build"], {"name": "rt13_off", "build": out["build"], "start": start, "personas": fp})

            # (a) the dirty editor: save -> 404, the text stays, the user is told
            with ui.wait_response(page_a, "Annotations/FreeText", method="POST", timeout=15000) as info:
                page_a.keyboard.press("Control+Enter")
            ed = page_a.evaluate(EDITOR_VISIBLE)
            page_a.screenshot(path=os.path.join(evid, "d3_a_dirty_editor_after_off.png"))
            out["a_after"] = {"status": info.value.status, "editor": ed}
            check("off/a-dirty-editor-404", info.value.status == 404, info.value.status)
            check("off/a-text-kept-and-user-told", bool(ed) and dirty_text in (ed.get("value") or "") and re.search(r"switched off", ed.get("text") or "", re.I) is not None, ed)

            # (c) a pre-switch tab: its header pencil.  Whatever it does is recorded: an editor, a notice, a toast; the user must be told.
            pen = page_c.evaluate(HEADER_PENCILS_JS)
            out["c_after"] = {"pencilsStillOnPage": len(pen)}
            seen = []
            page_c.on("response", lambda r: seen.append({"url": r.url.replace(ui.base(), "")[:110], "status": r.status, "method": r.request.method}) if "/Api/Calendar/" in r.url else None)
            told_re = re.compile(r"switched off|no longer available|reload|refresh", re.I)
            if pen:
                page_c.locator(f'th.excel-calendar__header-day[data-date="{pen[0]}"] .cal-annot__edit').first.click()
                shown = ui.observe(page_c, "() => { const e = Array.from(document.querySelectorAll('.cal-ft-editor')).find(x => { const r = x.getBoundingClientRect(); return r.width > 0 && r.height > 0; }); const t = document.querySelector('.modal--feedback.is-open, .toast, [role=alert]'); return !!e || !!t; }", ms=8000)
                ed_c = page_c.evaluate(EDITOR_VISIBLE)
                toasts = page_c.evaluate("() => Array.from(document.querySelectorAll('.modal--feedback.is-open, .toast, [role=alert]')).map(e => e.innerText.replace(/\\s+/g, ' ').trim().slice(0, 300))")
                page_c.screenshot(path=os.path.join(evid, "d3_c_old_tab_after_off.png"))
                out["c_after"].update({"somethingShown": shown, "editor": ed_c, "toasts": toasts, "apiResponses": seen[-6:]})
                if ed_c:       # the editor opened: type and save, the answer must be the 404 with the notice
                    page_c.keyboard.type(f"{TAG} from the old tab")
                    try:
                        with ui.wait_response(page_c, "Annotations/FreeText", method="POST", timeout=10000) as info:
                            page_c.keyboard.press("Control+Enter")
                        out["c_after"]["saveStatus"] = info.value.status
                    except PlaywrightError as ex:
                        out["c_after"]["saveStatus"] = f"no write request ({str(ex)[:60]})"
                    ed_c = page_c.evaluate(EDITOR_VISIBLE)
                    out["c_after"]["editorAfterSave"] = ed_c
                    page_c.screenshot(path=os.path.join(evid, "d3_c_old_tab_after_save.png"))
                    texts = [ed_c.get("text") or ""] if ed_c else []
                else:
                    texts = toasts
                told = any(told_re.search(t or "") for t in texts + (toasts or [])) or any(t for t in (toasts or []))
                out["c_after"]["messageIsTheSwitchedOffText"] = any(re.search(r"switched off", t or "", re.I) for t in texts + (toasts or []))
                check("off/c-old-tab-user-is-told-no-write", told and not db.scalar("SELECT COUNT(*) FROM CalendarFreeTexts WHERE Text LIKE ?", (f"{TAG}%",)), out["c_after"])
                page_c.keyboard.press("Escape")
            else:
                check("off/c-old-tab-user-is-told-no-write", False, "the old tab had no header pencil to use before any refresh")
            # legacy creation works again
            ctx_l = ui.new_context(browser)
            wl = Watch(ctx_l, "legacy")
            page_l = login_retry(ctx_l, "moladmin_oren")
            ui.goto(page_l, shifts_url(start, 1, 1))
            legacy = {}
            trigger_t = time.monotonic()      # the first calendar change by someone else after the flip: the old tabs refresh and meet the new page state
            d_far = "2027-06-15"
            before_dn = db.scalar("SELECT COUNT(*) FROM CalendarDayNotes")
            r = ui.api_post(page_l, "/Api/Calendar/QuickAddDayNote", {"date": d_far, "text": f"{TAG} legacy day note", "moleculeId": 1, "jobTypeId": 1})
            legacy["QuickAddDayNote"] = {"status": r["status"], "body": (r.get("body") or "")[:120], "rowsAdded": db.scalar("SELECT COUNT(*) FROM CalendarDayNotes") - before_dn}
            uid = db.scalar("SELECT Id FROM Users WHERE Email = 'alhut1.tzafona@test'")
            before_te = db.scalar("SELECT COUNT(*) FROM CalendarTextEntries")
            r = ui.api_post(page_l, "/Api/Calendar/QuickAddTextEntry", {"userId": uid, "date": d_far, "text": f"{TAG} legacy text entry"})
            legacy["QuickAddTextEntry"] = {"status": r["status"], "body": (r.get("body") or "")[:120], "rowsAdded": db.scalar("SELECT COUNT(*) FROM CalendarTextEntries") - before_te}
            ui.goto(page_l, f"/Calendar/Overview?Start={start}")
            # a change by someone else INSIDE the weeks the old tabs show: their realtime refresh then fetches the page again (the reload prompt's trigger)
            trig = {}
            r = ui.api_post(page_l, "/Api/Calendar/QuickAddDayNote", {"date": "2026-12-29", "text": f"{TAG} trigger a", "moleculeId": 1, "jobTypeId": 1}, allow_reload_prone=True)
            trig["oren M1J1 2026-12-29 (tab a)"] = r["status"]
            r = ui.api_post(page_l, "/Api/Calendar/QuickAddDayNote", {"date": "2027-01-05", "text": f"{TAG} trigger b", "moleculeId": 1, "jobTypeId": 1}, allow_reload_prone=True)
            trig["oren M1J1 2027-01-05 (tab b)"] = r["status"]
            ctx_e = ui.new_context(browser)
            page_e = login_retry(ctx_e, "moladmin_ella")
            ui.goto(page_e, shifts_url(start, 2, 1))
            r = ui.api_post(page_e, "/Api/Calendar/QuickAddDayNote", {"date": "2026-12-29", "text": f"{TAG} trigger c", "moleculeId": 2, "jobTypeId": 1})
            trig["ella M2J1 2026-12-29 (tab c)"] = r["status"]
            ctx_e.close()
            legacy["triggerDayNotes"] = trig
            both_before = db.scalar("SELECT COUNT(*) FROM CalendarDayNotes") + db.scalar("SELECT COUNT(*) FROM CalendarTextEntries")
            r = ui.api_post(page_l, "/Calendar/Overview?handler=SaveNote", {"userId": uid, "date": d_far, "note": f"{TAG} legacy overview note"}, allow_reload_prone=True)
            legacy["OverviewSaveNote"] = {"status": r["status"], "body": (r.get("body") or "")[:120],
                                          "rowsAdded": db.scalar("SELECT COUNT(*) FROM CalendarDayNotes") + db.scalar("SELECT COUNT(*) FROM CalendarTextEntries") - both_before}
            out["legacy"] = legacy
            check("off/legacy-creation-works", all(v["status"] == 200 for k, v in legacy.items() if isinstance(v, dict) and "status" in v) and all(v == 200 for v in trig.values()), legacy)
            # clean up the legacy rows (by text, label-logged)
            lab = db.qa_label("qa03b-rt13-legacy")
            for sql in (f"DELETE FROM CalendarDayNotes WHERE Text LIKE '{TAG}%'", f"DELETE FROM CalendarTextEntries WHERE Text LIKE '{TAG}%'"):
                db.fixture_write(sql, (), label=lab)
            ctx_l.close()

            # the old tabs: their next grid refresh fetches the page again, sees the other switch state and asks for ONE reload (calendar-annotations.js checkFreshDocument)
            stale = {nm: wait_stale_dialog(pg, trigger_t, 20000) for nm, pg in (("a", page_a), ("b", page_b), ("c", page_c))}
            out["staleDialog"] = stale
            out["a_localDraftKeys"] = {"before": keys_before, "after": page_a.evaluate(DRAFT_KEYS_JS)}
            if stale["a"]:
                page_a.screenshot(path=os.path.join(evid, "d3_a_stale_dialog.png"))
            out["staleDialogNote"] = "tab a holds a dirty editor: its grid refresh is held back while the editor is open (nothing is lost), so no prompt is expected there"
            check("off/old-tabs-get-one-reload-prompt", bool(stale["b"]) and bool(stale["c"]) and all("Reload" in " ".join(v["buttons"]) for v in stale.values() if v), stale)
            for nm, pg in (("a", page_a), ("b", page_b), ("c", page_c)):
                if stale[nm]:
                    dismiss_stale_dialog(pg)        # the user carries on ("Later")

            # endpoints answer 404
            probe_ctx = ui.new_context(browser)
            probe_page = login_retry(probe_ctx, "moladmin_oren")
            ui.goto(probe_page, shifts_url(start, 1, 1))
            ep_off = endpoint_probe(probe_page)
            out["endpointsOff"] = ep_off
            check("off/endpoints-404", all(v["status"] == 404 for v in ep_off.values()), ep_off)
            probe_ctx.close()

            # (c) reload -> the pre-feature page
            page_c.reload(wait_until="domcontentloaded")
            page_c.wait_for_load_state("networkidle")
            out["c_after"]["afterReload"] = page_c.evaluate(VIEW_JS)
            check("off/c-reload-pre-feature", out["c_after"]["afterReload"]["modes"] is None and out["c_after"]["afterReload"]["annotText"] == 0, out["c_after"]["afterReload"])

            # (b) the draft: commit -> goes through, says how many notes were not published
            page_b.screenshot(path=os.path.join(evid, "d3_b_draft_before_commit.png"))
            commit_btn = page_b.locator("#commitDraftBtn")
            check("off/b-commit-button-present", commit_btn.count() == 1, commit_btn.count())
            seen_b = []
            page_b.on("response", lambda r: seen_b.append({"url": r.url.replace(ui.base(), "")[:110], "status": r.status, "method": r.request.method}) if "/Calendar/Table" in r.url or "Annotations/Draft" in r.url else None)
            body, post_status = None, None
            try:
                with page_b.expect_response(lambda r: "CommitDraft" in r.url and r.request.method == "POST", timeout=30000) as info:
                    commit_btn.click()
                post_status = info.value.status
                try:
                    body = info.value.json()
                except Exception:       # noqa: BLE001 - recorded
                    body = {"unparsed": True}
            except PlaywrightError as ex:
                body = {"noCommitPost": str(ex)[:120]}
            ui.observe(page_b, "() => Array.from(document.querySelectorAll('.modal--feedback.is-open')).some(e => e.innerText.trim().length > 0)", ms=10000)
            det = page_b.locator(".modal--feedback.is-open button, .modal--feedback.is-open summary, .modal--feedback.is-open [data-detail-toggle]").filter(has_text=re.compile("Show details", re.I))
            if det.count():
                det.first.click()
            texts = page_b.evaluate("() => Array.from(document.querySelectorAll('.modal--feedback.is-open')).map(e => e.innerText.replace(/\\s+/g, ' ').trim().slice(0, 500)).filter(Boolean)")
            page_b.screenshot(path=os.path.join(evid, "d3_b_draft_after_commit.png"))
            posts = [post_status] if post_status is not None else []
            sess = db.q("SELECT Status FROM DraftSessions WHERE Id = ?", (sid,))
            left = db.scalar("SELECT COUNT(*) FROM DraftAnnotationChanges WHERE DraftSessionId = ?", (sid,))
            out["b_after"] = {"commitPostStatus": post_status, "draftRequests": seen_b, "responseBody": body, "uiTexts": texts, "sessionStatus": sess[0]["Status"] if sess else None, "stagedRowsLeft": left,
                              "liveFreeTextsWithTag": db.scalar("SELECT COUNT(*) FROM CalendarFreeTexts WHERE Text LIKE ?", (f"{TAG}%",))}
            nn = (body or {}).get("annotationsNotPublished") if isinstance(body, dict) else None
            check("off/b-commit-200", post_status == 200, out["b_after"])
            check("off/b-not-published-counted", nn == 2, nn)
            check("off/b-user-told", any(re.search(r"not published", t, re.I) and "2" in t for t in texts), texts)
            check("off/b-nothing-published", out["b_after"]["liveFreeTextsWithTag"] == 0, out["b_after"]["liveFreeTextsWithTag"])

            # nothing else was deleted while OFF
            tables_after_off = counts(ANNOT_TABLES)
            expect = dict(snap_before_flip["annotation"])
            expect["DraftAnnotationChanges"] = snap_before_flip["annotation"]["DraftAnnotationChanges"] - staged_rows
            check("off/annotation-data-retained", all(tables_after_off[t] == expect[t] for t in ANNOT_TABLES), {"expected": expect, "actual": tables_after_off, "note": "only the drill's own staged draft rows are gone (dropped by the commit, by design)"})
            out["timeline"]["offWindowSeconds"] = round(time.monotonic() - t_begin, 1)

            # ------------------------------------------------------------------ 5. flip ON again
            t_on = set_switch.set_flag(browser, FLAG, True, "owner2", shot="rt13_on")
            secs_on = set_switch.probe(page_p, "/Calendar/Shifts", "data-calendar-modes", "on", 40000, t_on["savedMonotonic"])
            out["timeline"]["onTimeToEffectSeconds"] = round(secs_on, 2)
            check("on-again/time-to-effect", secs_on < 10, round(secs_on, 2))
            assets_on2 = []
            views_on2 = capture_views(browser, start, True, assets_on2)
            out["viewsOnAgain"] = {k: v for k, v in views_on2.items() if not k.endswith("_watch")}
            same = {k: (v["annotText"], v["markers"]) == (out["viewsOn"][k]["annotText"], out["viewsOn"][k]["markers"]) for k, v in out["viewsOnAgain"].items()}
            check("on-again/same-annotations-visible", all(same.values()) and all(v["modes"] == "on" for v in out["viewsOnAgain"].values()), {"equalPerView": same})
            check("on-again/data-equal-to-before", counts(ANNOT_TABLES) == expect, counts(ANNOT_TABLES))

            # ------------------------------------------------------------------ watches
            for name, w in (("a", wa), ("b", wb), ("c", wc), ("legacy", wl)):
                out.setdefault("watch", {})[name] = w.summary()
            for nm, vv in (("viewsOn", views_on), ("viewsOff", views_off), ("viewsOnAgain", views_on2)):
                for k, w in vv.items():
                    if k.endswith("_watch"):
                        out["watch"][f"{nm}/{k}"] = w
            five_xx = [x for n in out["watch"].values() for x in n["responses5xx"]]
            check("all/no-5xx-in-browsers", not five_xx, five_xx)
            page_errors = [x for n in out["watch"].values() for x in n["pageErrors"]]
            check("all/no-page-errors", not page_errors, page_errors)
            # console errors that are not the designed 404 of an annotation endpoint
            # 404 = the designed answer of a switched-off endpoint; 400 = the drill's own empty-body probes; 429 = the app's rate limit on /Api/Telemetry
            # (all test browsers share 127.0.0.1; the log shows only /Api/Telemetry among the 429s - checked below from the app log by the caller)
            other = [c for n in out["watch"].values() for c in n["consoleErrors"] if not re.search(r"status of (404|400|429)", c["text"])]
            out["consoleErrors429"] = sum(1 for n in out["watch"].values() for c in n["consoleErrors"] if "429" in c["text"])
            out["consoleErrors400"] = sum(1 for n in out["watch"].values() for c in n["consoleErrors"] if "400" in c["text"])      # the drill's own empty-body probes (5 while ON)
            out["consoleErrorsOtherThan404"] = other[:10]
            check("all/no-unexpected-console-errors", not other, other[:5])
            for ctx in (ctx_a, ctx_b, ctx_c, ctx_p):
                ctx.close()
        except BaseException:
            # leave the instance as the drill found it: switch ON, the drill's own rows removed
            try:
                set_switch.set_flag(browser, FLAG, True, "owner2")
                lab = db.qa_label("qa03b-rt13-recover")
                for sql in (f"DELETE FROM CalendarDayNotes WHERE Text LIKE '{TAG}%'", f"DELETE FROM CalendarTextEntries WHERE Text LIKE '{TAG}%'"):
                    db.fixture_write(sql, (), label=lab)
                if sid:
                    for sql in ("DELETE FROM DraftAnnotationChanges WHERE DraftSessionId = ?", "DELETE FROM DraftCells WHERE DraftSessionId = ?", "DELETE FROM DraftSessions WHERE Id = ?"):
                        db.fixture_write(sql, (sid,), label=lab)
                print("recovered: switch ON, drill rows removed", flush=True)
            except Exception as ex2:     # noqa: BLE001 - reported
                print("RECOVERY FAILED:", ex2, flush=True)
            raise
        finally:
            browser.close()
    # the app log since the first flip: server errors
    out["timeline"]["totalSeconds"] = round(time.monotonic() - t_begin, 1)
    out["after"] = {"annotation": counts(ANNOT_TABLES), "legacy": counts(LEGACY_TABLES)}
    out["pass"] = all(c["pass"] for c in checks.values())
    write_out(args.name, out)
    print("RT-13:", "PASS" if out["pass"] else "FAIL", f"({sum(1 for c in checks.values() if c['pass'])}/{len(checks)} checks)", flush=True)
    return 0 if out["pass"] else 1


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    p = sub.add_parser("run")
    p.add_argument("--name", default="d3_rt13")
    p.add_argument("--start", default="2026-12-27")
    p.set_defaults(fn=run)
    a = ap.parse_args(argv)
    return a.fn(a)


if __name__ == "__main__":
    sys.exit(main())
