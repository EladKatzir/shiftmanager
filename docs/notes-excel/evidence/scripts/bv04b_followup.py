"""BV-04b: B1 with the exact duty-type item, B5 on On-Call (no auto-selected fallback), B6 help text, touch taps."""
from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context, q, NetLog
from bv_ui import click_cell_body, qe_on, dropdown_items, api_post, cell_selector, reveal_row, FIND_BODY_POINT

START = "2026-11-01"
out = {"steps": []}


def step(name, **kw):
    kw["step"] = name
    out["steps"].append(kw)


def sheet_state(pg):
    return pg.evaluate("""() => ({ bodyFlag: document.body.classList.contains('bottom-sheet-open'),
        openSheets: document.querySelectorAll('.bottom-sheet--open').length,
        qeInput: !!document.querySelector('.quick-entry-input') })""")


with sync_playwright() as p:
    browser = p.chromium.launch(headless=True)
    ctx = new_context(browser)
    page = login(ctx, "moladmin.oren@test")
    net = NetLog(page, "moladmin")

    # ---------- B1 (exact duty-type item under the "Day Shifts" group) ----------
    try:
        goto(page, f"/Calendar/OnCall?Start={START}")
        qe_on(page)
        click_cell_body(page, "dutytype-0", "2026-11-02")
        page.wait_for_selector(".quick-entry-input", timeout=5000)
        page.keyboard.type("Lead")
        page.wait_for_timeout(500)
        items = dropdown_items(page)
        idx = page.evaluate("""() => { const all = Array.from(document.querySelectorAll('.quick-entry-dropdown > *'));
            let inDuty = false;
            for (const el of all) {
              if (el.classList.contains('quick-entry-group-header')) { inDuty = /Day Shifts|כוננ/.test(el.textContent); continue; }
              if (inDuty && el.classList.contains('quick-entry-item')) return el.dataset.index; }
            return null; }""")
        before_ids = [r["Id"] for r in q("select Id from OnDuties")] or [0]
        b1 = {"dropdown": items, "dutyItemIndex": idx}
        if idx is not None:
            with page.expect_response(lambda r: "QuickAddOnDuty" in r.url, timeout=8000) as ri:
                page.locator(f'.quick-entry-dropdown .quick-entry-item[data-index="{idx}"]').dispatch_event("mousedown")
            b1.update(status=ri.value.status, requestBody=ri.value.request.post_data, responseBody=ri.value.text()[:300])
            page.wait_for_timeout(2500)
            created = q("select o.Id, o.UserId, u.Email, u.DisplayName, o.Type, o.Date from OnDuties o join Users u on u.Id=o.UserId where o.Id not in (%s)" % ",".join(map(str, before_ids)))
            b1["createdRows"] = created
            shot(page, "bv04b_B1_wrong_assignee")
            b1["cleanup"] = [api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]}) for r in created]
        step("B1.exact", **b1)
        page.keyboard.press("Escape")
    except Exception as ex:
        step("SECTION-FAILED", section="B1", error=str(ex)[:600])

    # ---------- B5 on On-Call (unmatched text → "No matches", no auto-selection) ----------
    try:
        goto(page, f"/Calendar/OnCall?Start={START}")
        qe_on(page)
        net.clear()
        click_cell_body(page, "dutytype-1", "2026-11-03")
        page.wait_for_selector(".quick-entry-input", timeout=5000)
        page.keyboard.type("qqzz nothing")
        page.wait_for_timeout(400)
        dd = dropdown_items(page)
        page.keyboard.press("Tab")
        page.wait_for_timeout(800)
        st = page.evaluate("""() => { const i = document.querySelector('.quick-entry-input'); const c = i && i.closest('.excel-calendar__cell');
            return { inputPresent: !!i, value: i ? i.value : null, cell: c ? c.dataset.rowId + ' ' + c.dataset.date : null }; }""")
        step("B5.oncall", dropdown=dd, after=st, posts=[e for e in net.dump() if e["dir"] == "req" and "Telemetry" not in e["url"]])
        page.keyboard.press("Escape")
    except Exception as ex:
        step("SECTION-FAILED", section="B5.oncall", error=str(ex)[:600])

    # ---------- B6 help text ----------
    try:
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        page.click("#quickEntryHelp")
        page.wait_for_timeout(600)
        txt = page.evaluate("() => { const m = document.querySelector('.quick-entry-help-modal'); return m ? m.innerText.replace(/\\s+/g,' ').slice(0, 3000) : null; }")
        step("B6.help", text=txt)
        shot(page, "bv04b_B6_help")
    except Exception as ex:
        step("SECTION-FAILED", section="B6", error=str(ex)[:600])

    # ---------- Touch taps at a verified free point inside the cell ----------
    def tap_cell(tp, row, date):
        reveal_row(tp, row)
        pt = tp.evaluate(FIND_BODY_POINT, [row, date])
        if pt.get("x") is None:
            # cell hidden under the sticky row label: scroll the grid so the cell is right of the label
            tp.evaluate("""([row, date]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="'+row+'"][data-date="'+date+'"]');
                const g = document.querySelector('.excel-calendar'); if (c && g) { g.scrollLeft = Math.max(0, c.offsetLeft - 160); } }""", [row, date])
            tp.wait_for_timeout(300)
            pt = tp.evaluate(FIND_BODY_POINT, [row, date])
        if pt.get("x") is None:
            return {"tapped": False, "pt": pt}
        top = tp.evaluate("([x,y]) => { const e = document.elementFromPoint(x,y); return e ? (e.className || e.tagName) : null; }", [pt["x"], pt["y"]])
        tp.touchscreen.tap(pt["x"], pt["y"])
        tp.wait_for_timeout(900)
        return {"tapped": True, "pt": pt, "topElementAtPoint": top}

    try:
        tctx = new_context(browser, viewport={"width": 412, "height": 915}, has_touch=True, is_mobile=True)
        tp = login(tctx, "moladmin.oren@test")
        tp.evaluate("() => localStorage.setItem('quickEntryActive', 'true')")
        goto(tp, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        tp.wait_for_timeout(600)
        r = tap_cell(tp, "shift-1", "2026-11-05")
        step("touch.shifts_qe_on_tap", qeActive=tp.evaluate("() => window.quickEntryActive === true"), tap=r, state=sheet_state(tp))
        shot(tp, "bv04b_touch_shifts_qe_on")
        tp.evaluate("() => localStorage.setItem('quickEntryActive', 'false')")
        goto(tp, f"/Calendar/Chores?Start={START}")
        r = tap_cell(tp, "user-74", "2026-11-06")
        st = sheet_state(tp)
        st["sheetFields"] = tp.evaluate("() => Array.from(document.querySelectorAll('.bottom-sheet--open input, .bottom-sheet--open textarea, .bottom-sheet--open select')).map(e => e.tagName + ':' + (e.placeholder || e.name || e.id || ''))")
        step("touch.chores_note_mode_tap", tap=r, state=st)
        shot(tp, "bv04b_touch_chores")
        goto(tp, f"/Calendar/Overview?Start={START}")
        reveal_row(tp, "user-74")
        pt = tp.evaluate(FIND_BODY_POINT, ["user-74", "2026-11-07"])
        if pt.get("x") is not None:
            tp.touchscreen.tap(pt["x"], pt["y"])
            tp.wait_for_timeout(120)
            tp.touchscreen.tap(pt["x"], pt["y"])
            tp.wait_for_timeout(900)
        step("touch.overview_double_tap", pt=pt, state=sheet_state(tp), modalOpen=tp.evaluate("() => !!document.querySelector('#noteModal.is-open')"))
        shot(tp, "bv04b_touch_overview")
        tctx.close()
    except Exception as ex:
        step("SECTION-FAILED", section="touch", error=str(ex)[:600])

    report(out)
    browser.close()
