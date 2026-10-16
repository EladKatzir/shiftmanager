"""BV-04: re-check reported defects B1, B4, B5, B6, OnDuty.Notes-as-CSS (E), Chore.Notes display (D), touch.
Isolated instance only; every created record is deleted again where an API exists."""
import json as _j
from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context, q, NetLog
from bv_ui import click_cell_body, qe_on, dropdown_items, api_post, cell_selector, reveal_row

START = "2026-11-01"
out = {"steps": []}


def step(name, **kw):
    kw["step"] = name
    out["steps"].append(kw)


def failed(section, ex):
    step("SECTION-FAILED", section=section, error=str(ex)[:600])


def post_with_override(page, url, body):
    r = api_post(page, url, body)
    if '"requiresOverride":true' in (r.get("body") or "").replace(" ", ""):
        body = dict(body, overrideToken=_j.loads(r["body"]).get("overrideToken"))
        return {"first": r, "withOverride": api_post(page, url, body)}
    return r


def visible_sheet(pg):
    return pg.evaluate("""() => Array.from(document.querySelectorAll('.bottom-sheet')).some(e => getComputedStyle(e).display !== 'none'
        && getComputedStyle(e).visibility !== 'hidden' && e.getBoundingClientRect().height > 0)""")


with sync_playwright() as p:
    browser = p.chromium.launch(headless=True)
    ctx = new_context(browser)
    page = login(ctx, "moladmin.oren@test")
    net = NetLog(page, "moladmin")

    # ---------- B1 ----------
    try:
        goto(page, f"/Calendar/OnCall?Start={START}")
        qe_on(page)
        click_cell_body(page, "dutytype-0", "2026-11-02")
        page.wait_for_selector(".quick-entry-input", timeout=5000)
        page.keyboard.type("Lea")
        page.wait_for_timeout(500)
        items = dropdown_items(page)
        duty_items = page.locator(".quick-entry-dropdown .quick-entry-item").filter(has_text="Lead")
        step("B1.dropdown", items=items, dutyItemCount=duty_items.count())
        before_ids = [r["Id"] for r in q("select Id from OnDuties")] or [0]
        b1 = {"attempted": False}
        if duty_items.count() > 0:
            net.clear()
            try:
                with page.expect_response(lambda r: "QuickAddOnDuty" in r.url, timeout=8000) as ri:
                    duty_items.first.dispatch_event("mousedown")
                b1 = {"attempted": True, "status": ri.value.status, "requestBody": ri.value.request.post_data,
                      "responseBody": ri.value.text()[:400]}
            except Exception as e:
                b1 = {"attempted": True, "error": str(e)[:300], "net": net.dump()}
            page.wait_for_timeout(2500)
            created = q("select o.Id, o.UserId, u.Email, u.DisplayName, o.Type, o.Date, o.CreatedBy from OnDuties o join Users u on u.Id=o.UserId where o.Id not in (%s)" % ",".join(map(str, before_ids)))
            b1["createdRows"] = created
            shot(page, "bv04_B1_oncall_after_pick")
            b1["cleanup"] = [api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]}) for r in created]
        step("B1.result", **b1)
        page.keyboard.press("Escape")
    except Exception as ex:
        failed("B1", ex)

    # ---------- E ----------
    try:
        payload = "red; outline: 4px dashed rgb(255, 0, 0)"
        created = post_with_override(page, "/Api/Calendar/QuickAddOnDuty", {"date": "2026-11-03", "assigneeId": 74, "onDutyType": 0, "notes": payload})
        step("E.seed_via_existing_api", resp=created)
        goto(page, f"/Calendar/OnCall?Start={START}")
        chip = page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector("dutytype-0", "2026-11-03")}');
            const a = c && c.querySelector('.excel-calendar__assignment'); if (!a) return null;
            const cs = getComputedStyle(a);
            return {{ styleAttr: a.getAttribute('style'), dataRoleColor: a.dataset.roleColor, outlineStyle: cs.outlineStyle, outlineWidth: cs.outlineWidth, text: a.textContent.trim() }}; }}""")
        step("E.render", chip=chip)
        shot(page, "bv04_E_oncall_notes_as_css")
        od = q("select Id from OnDuties where Date='2026-11-03' and UserId=74 and CanceledAt is null")
        step("E.cleanup", resp=[api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]}) for r in od])
    except Exception as ex:
        failed("E", ex)

    # ---------- D + B4 ----------
    try:
        ct = q("select Id, NameEn, MoleculeId, IsActive from ChoreTypes where MoleculeId=1 and IsActive=1 limit 1")
        body = {"date": "2026-11-04", "assigneeId": 74, "title": "BV-D chore title", "notes": "BV-D chore notes text", "moleculeId": 1}
        if ct:
            body["choreTypeId"] = ct[0]["Id"]
        resp = post_with_override(page, "/Api/Calendar/QuickAddChore", body)
        goto(page, f"/Calendar/Chores?Start={START}")
        reveal_row(page, "user-74")
        chorechip = page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector("user-74", "2026-11-04")}');
            return c ? Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({{ text: a.textContent.trim(), title: a.getAttribute('title') }})) : null; }}""")
        step("D_B4.chore", choreTypeUsed=ct, resp=resp, chips=chorechip,
             db=q("select Id, Title, Notes, ChoreTypeId, MoleculeId, CompanyId from Chores where Date='2026-11-04' and UserId=74 and CanceledAt is null"))
        shot(page, "bv04_D_B4_chores")
        # D on the assignee's own timeline (My home page) — logged in as the assignee
        c74 = new_context(browser)
        p74 = login(c74, "alhut1.tzafona@test")
        goto(p74, "/My")
        step("D.my_timeline", hasNotes=p74.evaluate("() => document.body.innerText.includes('BV-D chore notes text')"),
             hasTitle=p74.evaluate("() => document.body.innerText.includes('BV-D chore title')"), url=p74.url)
        shot(p74, "bv04_D_my_timeline")
        c74.close()
        for r in q("select Id from Chores where Date='2026-11-04' and UserId=74 and CanceledAt is null"):
            api_post(page, "/Api/Calendar/DeleteChore", {"id": r["Id"]})
    except Exception as ex:
        failed("D_B4", ex)

    # ---------- B5 ----------
    try:
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        qe_on(page)
        net.clear()
        click_cell_body(page, "shift-1", "2026-11-05")
        page.wait_for_selector(".quick-entry-input", timeout=5000)
        page.keyboard.type("zzqq unmatched")
        page.wait_for_timeout(300)
        page.keyboard.press("Tab")
        page.wait_for_timeout(1200)
        st = page.evaluate("""() => { const i = document.querySelector('.quick-entry-input'); const c = i && i.closest('.excel-calendar__cell');
            return { inputPresent: !!i, value: i ? i.value : null, cell: c ? c.dataset.rowId + ' ' + c.dataset.date : null }; }""")
        step("B5.tab_discard", state=st, posts=[e for e in net.dump() if e["dir"] == "req" and "Telemetry" not in e["url"]])
        page.keyboard.press("Escape")
    except Exception as ex:
        failed("B5", ex)

    # ---------- B6 ----------
    try:
        page.click("#quickEntryHelp")
        page.wait_for_timeout(500)
        help_text = page.evaluate("() => { const m = document.querySelector('.quick-entry-help-modal, .quick-entry-help, [class*=quick-entry-help]'); return m ? m.textContent.replace(/\\s+/g,' ').slice(0, 2500) : null; }")
        step("B6.help", helpText=help_text, fillHandles=page.evaluate("() => document.querySelectorAll('.fill-handle').length"))
        shot(page, "bv04_B6_help")
    except Exception as ex:
        failed("B6", ex)

    # ---------- Touch ----------
    try:
        tctx = new_context(browser, viewport={"width": 412, "height": 915}, has_touch=True, is_mobile=True)
        tp = login(tctx, "moladmin.oren@test")
        tp.evaluate("() => localStorage.setItem('quickEntryActive', 'true')")
        goto(tp, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        tp.wait_for_timeout(600)
        step("touch.toggle_visibility", toggleVisible=tp.locator('#quickEntryToggle').is_visible(),
             qeActive=tp.evaluate("() => window.quickEntryActive === true"), maxTouchPoints=tp.evaluate("() => navigator.maxTouchPoints"))
        sel = cell_selector("shift-1", "2026-11-05")
        reveal_row(tp, "shift-1")
        tp.locator(sel).scroll_into_view_if_needed()
        box = tp.locator(sel).bounding_box()
        tp.touchscreen.tap(box["x"] + box["width"] * 0.3, box["y"] + box["height"] * 0.8)
        tp.wait_for_timeout(800)
        step("touch.qe_tap", sheetVisible=visible_sheet(tp), qeInput=tp.evaluate("() => !!document.querySelector('.quick-entry-input')"))
        shot(tp, "bv04_touch_qe_tap")
        tp.evaluate("() => localStorage.setItem('quickEntryActive', 'false')")
        goto(tp, f"/Calendar/Chores?Start={START}")
        reveal_row(tp, "user-74")
        sel = cell_selector("user-74", "2026-11-06")
        tp.locator(sel).scroll_into_view_if_needed()
        box = tp.locator(sel).bounding_box()
        tp.touchscreen.tap(box["x"] + box["width"] * 0.3, box["y"] + box["height"] * 0.8)
        tp.wait_for_timeout(800)
        step("touch.chores_note_mode_tap", sheetVisible=visible_sheet(tp), qeInput=tp.evaluate("() => !!document.querySelector('.quick-entry-input')"),
             sheetHasNoteField=tp.evaluate("() => !!document.querySelector('.bottom-sheet textarea, .bottom-sheet input[placeholder*=note i]')"))
        shot(tp, "bv04_touch_chores_tap")
        tctx.close()
    except Exception as ex:
        failed("touch", ex)

    out["network"] = [e for e in net.dump() if "Telemetry" not in e["url"]]
    report(out)
    browser.close()
