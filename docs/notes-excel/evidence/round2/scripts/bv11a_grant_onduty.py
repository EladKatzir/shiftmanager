"""BV-11a: create the 'on-duty-only manager' persona through the real admin UI:
areaadmin@test grants ManageOnDuty (area 1) to emp.tz.text@test (Employee). ISOLATED instance only."""
from playwright.sync_api import sync_playwright
from bv_common import *
gt = q("select Id from GrantTypes where Key='ManageOnDuty'")[0]["Id"]
with sync_playwright() as p:
    b = p.chromium.launch(headless=True); ctx = new_context(b); page = login(ctx, "areaadmin@test")
    net = NetLog(page, "areaadmin")
    goto(page, "/Admin/Organization/Grants/Assign?UserId=28")
    opts = page.evaluate("() => Array.from(document.querySelectorAll('#SelectedGrantTypeId option')).map(o => ({v:o.value, t:o.textContent.trim().slice(0,60)}))")
    page.select_option('#SelectedGrantTypeId', value=str(gt))
    page.wait_for_timeout(300)
    area_opts = page.evaluate("() => Array.from(document.querySelectorAll('#ScopeAreaId option')).map(o => ({v:o.value, t:o.textContent.trim()}))")
    page.select_option('#ScopeAreaId', value="1")
    page.fill('#Notes', 'BV2 persona: on-duty-only manager')
    with page.expect_navigation(wait_until="domcontentloaded"):
        page.locator('button[type=submit]').filter(has_text="Assign Grant").click()
    page.wait_for_load_state("networkidle")
    msgs = page.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .toast')).map(e => e.textContent.trim()).filter(Boolean).slice(0,3)")
    shot(page, "bv11a_grant_onduty")
    report({"grantTypeOptionFound": any(o["v"] == str(gt) for o in opts), "areaOptions": area_opts, "url": page.url, "messages": msgs,
            "db": q("select g.Id, gt.Key, g.AreaId, g.MoleculeId, g.CompanyId, g.GrantedByUserId, g.Notes from Grants g join GrantTypes gt on gt.Id=g.GrantTypeId where g.UserId=28 and gt.Key='ManageOnDuty'"),
            "net": [e for e in net.dump() if "Telemetry" not in e["url"]]})
    b.close()
