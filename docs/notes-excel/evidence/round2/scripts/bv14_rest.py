"""BV-14: REST v1 writers of D (Chore.Notes) and E (OnDuty.Notes) through the SUPPORTED channel:
API key requested by moladmin on /My/ApiKeys, approved by areaadmin in the UI, then REST calls with X-API-Key.
The key value is held in memory only (never printed or saved). ISOLATED instance only."""
import json
import urllib.request
import urllib.error
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

out = {}
INJECT = "BV2 REST note; outline: 4px dotted lime"


def rest(method, path, key, body=None):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(BASE + path, data=data, method=method, headers={"X-API-Key": key, "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=20) as r:
            return {"status": r.status, "body": r.read().decode("utf-8", "replace")[:500]}
    except urllib.error.HTTPError as e:
        return {"status": e.code, "body": e.read().decode("utf-8", "replace")[:500]}


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    req_page = login(new_context(b), "moladmin.oren@test")
    goto(req_page, "/My/ApiKeys")
    req_page.evaluate("() => { if (typeof showRequestModal === 'function') showRequestModal(); }")
    req_page.wait_for_timeout(300)
    form = req_page.locator('form[action*="handler=Request"]')
    form.locator('[name=name]').fill("BV2 REST probe 3")
    form.locator('[name=description]').fill("BV2 isolated verification of REST note writers")
    form.locator('input[name=scopes][value="shift:read"]').check()
    with req_page.expect_navigation(wait_until="domcontentloaded"):
        form.locator('button[type=submit]').click()
    rid = q("select Id, RequestedScopes, Status from ApiKeyRequests where Name='BV2 REST probe 3' order by Id desc limit 1")
    out["request"] = rid

    appr = login(new_context(b), "areaadmin@test")
    goto(appr, "/My/ApiKeys")
    appr.evaluate("([id]) => showApproveModal(id, 'BV2 REST probe 3', 'shift:read')", [rid[0]["Id"]])
    appr.wait_for_timeout(300)
    af = appr.locator('form[action*="handler=Approve"]')
    af.locator('[name=approvedScopes]').fill("onduty:write,onduty:read,chore:write,chore:read")
    with appr.expect_navigation(wait_until="domcontentloaded"):
        af.locator('button[type=submit]').first.click()
    appr.wait_for_load_state("networkidle")
    # the one-time key display is shown to the APPROVER (GeneratedApiKey TempData) — read it, never print it
    key = appr.evaluate("() => { const b = document.getElementById('copyApiKeyBtn'); return b ? b.dataset.apiKey : null; }")
    out["approverPageMessages"] = appr.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .feedback-modal, .toast')).map(e => e.textContent.trim().slice(0, 160)).filter(Boolean).slice(0, 3)")
    shot(appr, "bv14_approver_after_approve")
    out["keyShownToApprover"] = bool(key)
    goto(req_page, "/My/ApiKeys")
    out["keyShownToRequester"] = req_page.evaluate("() => !!document.getElementById('copyApiKeyBtn')")
    out["keyRow"] = q("select Id, CompanyId, CreatedBy, Scopes, IsActive from ApiKeys order by Id desc limit 1")

    if key:
        out["rest_onduty_create"] = rest("POST", "/api/v1/on-duty", key, {"userId": 74, "date": "2026-11-24", "type": "Hakam", "notes": INJECT})
        out["rest_chore_create"] = rest("POST", "/api/v1/chores", key, {"userId": 74, "date": "2026-11-24", "title": "BV2 REST chore", "notes": "BV2 REST chore details"})
        out["db"] = {"onduty": q("select Id, UserId, Date, Type, Notes, CreatedBy from OnDuties where Notes like 'BV2 REST%'"),
                     "chore": q("select Id, Title, Notes, UserId, Date from Chores where Title='BV2 REST chore'")}
        goto(req_page, "/Calendar/OnCall?Start=2026-11-22")
        out["oncall_chip"] = req_page.evaluate("""() => Array.from(document.querySelectorAll('.excel-calendar__cell[data-date="2026-11-24"] .excel-calendar__assignment')).map(a => ({
            text: a.textContent.replace(/\\s+/g,' ').trim().slice(0,60), style: a.getAttribute('style'), outline: getComputedStyle(a).outlineStyle + ' ' + getComputedStyle(a).outlineWidth + ' ' + getComputedStyle(a).outlineColor }))""")
        shot(req_page, "bv14_E_rest_notes_as_css")
        goto(req_page, "/Calendar/Chores?Start=2026-11-22")
        reveal_row(req_page, "user-74")
        out["chores_cell"] = req_page.evaluate("""() => { const c = document.querySelector('.excel-calendar__cell[data-row-id="user-74"][data-date="2026-11-24"]');
            return c ? {text: c.textContent.replace(/\\s+/g,' ').trim().slice(0,120), notesInHtml: c.outerHTML.includes('BV2 REST chore details')} : null; }""")
        # cleanup through REST
        for r in out["db"]["onduty"]:
            out.setdefault("cleanup", []).append(rest("DELETE", f"/api/v1/on-duty/{r['Id']}", key))
        for r in out["db"]["chore"]:
            out.setdefault("cleanup", []).append(rest("DELETE", f"/api/v1/chores/{r['Id']}", key))
    # revoke every BV2 key through the admin revoke handler (form post with the page's antiforgery token)
    goto(appr, "/My/ApiKeys")
    tok = appr.evaluate("() => (document.querySelector('input[name=__RequestVerificationToken]') || {}).value")
    out["revoke"] = []
    for k in q("select Id from ApiKeys where IsActive=1 and Name like 'BV2 REST probe%'") or q("select Id from ApiKeys where IsActive=1"):
        r = appr.request.post(BASE + "/My/ApiKeys?handler=RevokeAdmin", form={"keyId": str(k["Id"]), "reason": "BV2 cleanup", "__RequestVerificationToken": tok}, max_redirects=0)
        out["revoke"].append({"id": k["Id"], "status": r.status})
    out["keysAfterRevoke"] = q("select Id, IsActive from ApiKeys")
    b.close()
report(out)
