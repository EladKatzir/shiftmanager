"""BV-17b: manager approves the web-created swap request (ToUserId is NULL because the web form has no target field)."""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

out = {"swap_before": q("select Id, Status, FromAssignmentId, FromUserId, ToUserId, Reason from SwapRequests order by Id desc limit 1")}
sid = out["swap_before"][0]["Id"]
aid = out["swap_before"][0]["FromAssignmentId"]
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    emp = login(new_context(b), "alhut1.tzafona@test")
    goto(emp, "/My/Requests")
    out["swap_form_fields"] = emp.evaluate("""() => { const f = document.querySelector('form[action*="handler=Swap"]'); return f ? Array.from(f.querySelectorAll('input,select,textarea')).filter(e => e.name !== '__RequestVerificationToken').map(e => e.name + ':' + e.type) : null; }""")
    mgr = login(new_context(b), "kabar.tzafona@test")
    goto(mgr, "/Requests")
    mgr.locator('[data-tab="swaps"], button:has-text("Pending Swaps"), a:has-text("Pending Swaps")').first.click()
    mgr.wait_for_timeout(500)
    out["approve_forms"] = mgr.evaluate("() => Array.from(document.querySelectorAll('form[action*=\"ApproveSwap\"]')).map(f => ({action: f.getAttribute('action'), id: (f.querySelector('input[name=id]') || {}).value || null}))")
    form = mgr.locator('form[action*="ApproveSwap"]').filter(has=mgr.locator(f'input[name=id][value="{sid}"]'))
    if not form.count():
        form = mgr.locator(f'form[action*="ApproveSwap"][action*="id={sid}"]')
    out["form_found"] = form.count()
    if form.count():
        with mgr.expect_navigation(wait_until="domcontentloaded"):
            form.first.locator("button").first.click()
        mgr.wait_for_load_state("networkidle")
        shot(mgr, "bv17b_after_approve")
    out["messages"] = mgr.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .feedback-modal, .toast')).map(e => e.textContent.trim().slice(0, 200)).filter(Boolean).slice(0, 3)")
    out["swap_after"] = q("select Id, Status, ToUserId, DeclineReason, ReviewedBy from SwapRequests where Id=?", (sid,))
    out["assignment_after"] = q("select Id, UserId from ShiftAssignments where Id=?", (aid,))
    adm = login(new_context(b), "moladmin.oren@test")
    goto(adm, "/Calendar/Shifts?Start=2026-11-29&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    out["cleanup"] = api_post(adm, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": aid})
    b.close()
report(out)
