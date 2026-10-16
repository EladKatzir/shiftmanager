"""BV-16: Shifts Draft Mode commit through the real UI (enter → stage via + sheet → commit), with a second
manager typing in a Quick Entry input on the same calendar. ISOLATED instance only."""
import json
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-29"
D = "2026-11-30"
URL = f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0"
out = {}


def live_assign():
    return q("select sa.Id, sa.UserId from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.ShiftTypeId=2 and si.WorkDate=? and sa.UserId=74", (D,))


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    s1 = login(new_context(b), "moladmin.oren@test")
    net = NetLog(s1, "s1")
    goto(s1, URL)
    if s1.locator("#enterDraftBtn").count():
        with s1.expect_navigation(wait_until="domcontentloaded"):
            s1.click("#enterDraftBtn")
        s1.wait_for_load_state("networkidle")
    out["afterEnter"] = {"url": s1.url.replace(BASE, ""), "drafts": q("select Id, OwnerUserId, Status from DraftSessions order by Id desc limit 1"),
                         "commitBtn": s1.locator("#commitDraftBtn").count()}
    cell = s1.locator(cell_selector("shift-2", D))
    cell.scroll_into_view_if_needed(); cell.hover()
    cell.locator(".excel-calendar__add-btn").click(force=True)
    s1.wait_for_function("() => Array.from(document.querySelectorAll('select')).some(s => Array.from(s.options).some(o => o.value === '74'))", timeout=10000)
    # drive the SearchableSelect like a person: open, type the name, pick the option
    name74 = q("select DisplayName from Users where Id=74")[0]["DisplayName"]
    ctl = s1.locator(".bottom-sheet .ss-control").last
    ctl.click()
    s1.locator(".ss-panel .ss-search").last.fill(name74.split()[0])
    s1.wait_for_timeout(500)
    s1.locator(".ss-panel .ss-option").filter(has_text=name74).first.click()
    sid = s1.evaluate("() => { const s = Array.from(document.querySelectorAll('select')).find(s => Array.from(s.options).some(o => o.value === '74')); return s ? s.id + '=' + s.value : null; }")
    shot(s1, "bv16_sheet_user_selected")
    s1.locator(".bottom-sheet__action-btn").filter(has_text="Assign").first.click()
    s1.wait_for_timeout(2500)
    shot(s1, "bv16_after_assign_click")
    dlg = s1.evaluate("() => Array.from(document.querySelectorAll('.feedback-modal, [role=dialog], [role=alertdialog], .modal.is-open')).filter(e => e.offsetParent).map(e => e.innerText.trim().slice(0, 300))")
    out["stage"] = {"select": sid, "dialogs": dlg, "liveRowsWhileDraft": live_assign(),
                    "draftTables": q("select name from sqlite_master where type='table' and name like 'Draft%'")}
    if dlg:
        for txt in ["Proceed anyway", "Assign anyway", "Continue", "OK", "Confirm"]:
            bb = s1.locator(".feedback-modal button, [role=dialog] button, [role=alertdialog] button, .modal.is-open button").filter(has_text=txt)
            if bb.count() and bb.first.is_visible():
                bb.first.click(); s1.wait_for_timeout(1500); out["stage"]["dialogAction"] = txt; break
    s1.wait_for_timeout(1200)

    # second manager typing on the same live calendar
    s2 = login(new_context(b), "kabar.tzafona@test")
    goto(s2, URL)
    qe_on(s2)
    click_cell_body(s2, "shift-1", "2026-12-01")
    s2.wait_for_selector(".quick-entry-input", timeout=5000)
    s2.keyboard.type("S2 typing during commit")
    s2.evaluate("() => { window.__bvRefreshes = 0; document.addEventListener('calendar:grid-refreshed', () => window.__bvRefreshes++); }")

    # commit (accept the confirm modal if one appears)
    s1.click("#commitDraftBtn")
    s1.wait_for_timeout(800)
    for txt in ["Commit", "Confirm", "OK", "Yes", "אישור"]:
        btn = s1.locator(".feedback-modal button, [role=dialog] button, .modal.is-open button").filter(has_text=txt)
        if btn.count() and btn.first.is_visible():
            btn.first.click()
            break
    s1.wait_for_timeout(3500)
    out["afterCommit"] = {"s1url": s1.url.replace(BASE, ""), "liveRows": live_assign(),
                          "drafts": q("select Id, OwnerUserId, Status from DraftSessions order by Id desc limit 1")}
    out["s2"] = s2.evaluate("""() => ({ refreshes: window.__bvRefreshes, inputStillOpen: !!document.querySelector('.quick-entry-input'),
        inputValue: (document.querySelector('.quick-entry-input') || {}).value || null,
        seesAssignment: !!document.querySelector('.excel-calendar__cell[data-row-id="shift-2"][data-date="2026-11-30"] .excel-calendar__assignment') })""")
    shot(s2, "bv16_s2_after_draft_commit")
    for r in live_assign():
        out.setdefault("cleanup", []).append(api_post(s1, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]}))
    out["net"] = [e for e in net.dump() if "Telemetry" not in e["url"] and "GetBusy" not in e["url"]]
    b.close()
report(out)
