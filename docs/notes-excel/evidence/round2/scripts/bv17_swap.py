"""BV-17: swap request (employee, /My/Requests) → approval (manager, /Requests) through the web UI.
Fixture: moladmin assigns user 74 to Morning on 2026-12-02 through the same endpoint the grid uses. ISOLATED only."""
import json
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

D = "2026-12-02"
out = {}
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    adm = login(new_context(b), "moladmin.oren@test")
    goto(adm, "/Calendar/Shifts?Start=2026-11-29&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    r = api_post(adm, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": 1, "date": D, "userId": 74})
    j = json.loads(r["body"])
    if j.get("requiresOverride"):
        r = api_post(adm, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": 1, "date": D, "userId": 74, "overrideToken": j["overrideToken"]})
    out["fixture_assign"] = r
    aid = q("select sa.Id from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.ShiftTypeId=1 and si.WorkDate=? and sa.UserId=74", (D,))[0]["Id"]

    emp = login(new_context(b), "alhut1.tzafona@test")
    goto(emp, "/My/Requests")
    form = emp.locator('form[action*="handler=Swap"]')
    out["swap_form_fields"] = emp.evaluate("""() => { const f = document.querySelector('form[action*="handler=Swap"]'); return f ? Array.from(f.querySelectorAll('input,select,textarea')).filter(e => e.name !== '__RequestVerificationToken').map(e => ({name: e.name, type: e.type, opts: e.options ? Array.from(e.options).map(o => o.value + '=' + o.textContent.trim().slice(0, 50)) : null})) : null; }""")
    form.locator('select[name="SwapRequest.ShiftId"]').select_option(value=str(aid))
    with emp.expect_navigation(wait_until="domcontentloaded"):
        form.locator('button[type=submit]').click()
    emp.wait_for_load_state("networkidle")
    sw = q("select Id, Status, ShiftAssignmentId, FromUserId, ToUserId, Reason, CompanyId from SwapRequests order by Id desc limit 1")
    out["swap_created"] = sw

    mgr = login(new_context(b), "kabar.tzafona@test")
    goto(mgr, "/Requests")
    sid = sw[0]["Id"]
    btn = mgr.locator(f'form[action*="handler=ApproveSwap"]:has(input[value="{sid}"]) button, form[action*="handler=ApproveSwap"][action*="id={sid}"] button')
    out["approve_button_found"] = btn.count()
    if btn.count():
        with mgr.expect_navigation(wait_until="domcontentloaded"):
            btn.first.click()
        mgr.wait_for_load_state("networkidle")
    else:
        forms = mgr.evaluate("() => Array.from(document.querySelectorAll('form[action*=\"ApproveSwap\"]')).map(f => f.outerHTML.slice(0, 300))")
        out["approve_forms"] = forms
    out["messages"] = mgr.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .feedback-modal')).map(e => e.textContent.trim().slice(0, 200)).filter(Boolean).slice(0, 3)")
    out["swap_after"] = q("select Id, Status, ToUserId, DeclineReason from SwapRequests where Id=?", (sid,))
    out["assignment_after"] = q("select Id, UserId from ShiftAssignments where Id=?", (aid,))
    shot(mgr, "bv17_swap_after_approve")
    out["cleanup"] = api_post(adm, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": aid})
    b.close()
report(out)
