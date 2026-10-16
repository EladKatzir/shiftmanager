"""BV-25: D (Chore.Notes) written through REST v1 — the deferred item from BV-14. API key requested on /My/ApiKeys by
moladmin, approved by areaadmin with chore scopes; key held in memory only; key revoked at the end. ISOLATED instance only."""
import json
import os
import urllib.error
import urllib.request
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

D = "2026-12-08"
NOTES = "BV2 REST chore details: bring the radio"
OUTF = os.path.join(SCRATCH, "round2", "bv25.json")
out = {}


def save():
    with open(OUTF, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=1, default=str)


def rest(method, path, key, body=None):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(BASE + path, data=data, method=method, headers={"X-API-Key": key, "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=20) as r:
            return {"status": r.status, "body": r.read().decode("utf-8", "replace")[:600]}
    except urllib.error.HTTPError as e:
        return {"status": e.code, "body": e.read().decode("utf-8", "replace")[:600]}


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    req_page = login(new_context(b), "moladmin.oren@test")
    goto(req_page, "/My/ApiKeys")
    req_page.evaluate("() => { if (typeof showRequestModal === 'function') showRequestModal(); }")
    req_page.wait_for_timeout(300)
    form = req_page.locator('form[action*="handler=Request"]')
    form.locator('[name=name]').fill("BV2 REST chore probe")
    form.locator('[name=description]').fill("BV2 isolated verification of the REST chore-notes writer")
    form.locator('input[name=scopes][value="shift:read"]').check()
    with req_page.expect_navigation(wait_until="domcontentloaded"):
        form.locator('button[type=submit]').click()
    rq = q("select Id, Status from ApiKeyRequests where Name='BV2 REST chore probe' order by Id desc limit 1")
    out["request"] = rq

    appr = login(new_context(b), "areaadmin@test")
    goto(appr, "/My/ApiKeys")
    appr.evaluate("([id]) => showApproveModal(id, 'BV2 REST chore probe', 'shift:read')", [rq[0]["Id"]])
    appr.wait_for_timeout(300)
    af = appr.locator('form[action*="handler=Approve"]')
    af.locator('[name=approvedScopes]').fill("chore:write,chore:read")
    with appr.expect_navigation(wait_until="domcontentloaded"):
        af.locator('button[type=submit]').first.click()
    appr.wait_for_load_state("networkidle")
    key = appr.evaluate("() => { const b = document.getElementById('copyApiKeyBtn'); return b ? b.dataset.apiKey : null; }")
    out["keyShownToApprover"] = bool(key)
    out["keyRow"] = q("select Id, CompanyId, CreatedBy, Scopes, IsActive from ApiKeys order by Id desc limit 1")
    save()

    if key:
        created = rest("POST", "/api/v1/chores", key, {"userId": 74, "date": D, "title": "BV2 REST chore", "notes": NOTES})
        out["rest_create"] = created
        cid = None
        try:
            cid = json.loads(created["body"]).get("id")
        except Exception:
            pass
        out["db_after_create"] = q("select Id, Title, Notes, UserId, Date, ChoreTypeId, CreatedBy, CompanyId, MoleculeId, CanceledAt from Chores where Title='BV2 REST chore'")
        if cid:
            out["rest_get"] = rest("GET", f"/api/v1/chores/{cid}", key)
        save()

        goto(req_page, "/Calendar/Chores?Start=2026-12-06")
        reveal_row(req_page, "user-74")
        out["chores_grid_cell"] = req_page.evaluate("""([d, n]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="user-74"][data-date="' + d + '"]');
            return c ? {text: c.textContent.replace(/\\s+/g, ' ').trim().slice(0, 120), notesInHtml: c.outerHTML.includes(n),
                        titles: Array.from(c.querySelectorAll('[title]')).map(e => e.getAttribute('title'))} : null; }""", [D, "bring the radio"])
        shot(req_page, "bv25_rest_chore_grid")
        goto(req_page, "/Calendar/Shifts?Start=2026-12-06&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
        reveal_row(req_page, "user-74")
        out["byperson_overlay_cell"] = req_page.evaluate("""([d, n]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="user-74"][data-date="' + d + '"]');
            return c ? {text: c.textContent.replace(/\\s+/g, ' ').trim().slice(0, 120), notesInHtml: c.outerHTML.includes(n)} : null; }""", [D, "bring the radio"])
        emp = login(new_context(b), "alhut1.tzafona@test")
        goto(emp, "/My")
        out["assignee_my_page_has_notes"] = emp.evaluate("(n) => document.body.innerText.includes(n)", "bring the radio")
        save()

        if cid:
            out["rest_delete"] = rest("DELETE", f"/api/v1/chores/{cid}", key)
        out["db_after_delete"] = q("select Id, CanceledAt, CanceledBy from Chores where Title='BV2 REST chore'")

    goto(appr, "/My/ApiKeys")
    tok = appr.evaluate("() => (document.querySelector('input[name=__RequestVerificationToken]') || {}).value")
    out["revoke"] = []
    for k in q("select Id from ApiKeys where IsActive=1"):
        r = appr.request.post(BASE + "/My/ApiKeys?handler=RevokeAdmin", form={"keyId": str(k["Id"]), "reason": "BV2 cleanup", "__RequestVerificationToken": tok}, max_redirects=0)
        out["revoke"].append({"id": k["Id"], "status": r.status})
    out["keysAfterRevoke"] = q("select Id, IsActive from ApiKeys")
    save()
    b.close()
print("saved", OUTF)
