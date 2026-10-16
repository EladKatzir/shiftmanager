"""BV-18b: E (OnDuty.Notes) written through the Owner archive IMPORT (validate → import) on /Owner/DataLifecycle.
The upload is the app's own export format with one added OnDuty line. ISOLATED instance only."""
import json
import os
import zipfile
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

SRC = os.path.join(SCRATCH, "pub", "Archives", "archive_import_15_20261015_041850.zip")
DST = os.path.join(SCRATCH, "round2", "bv18_import_onduty.zip")
INJECT = "BV2 import note; outline: 4px dashed magenta"
with zipfile.ZipFile(SRC) as z:
    m = json.loads(z.read("manifest.json"))
# The exporter writes camelCase but the validator deserializes case-sensitively (PascalCase) -> hand-edit the manifest keys
mm = {k[0].upper() + k[1:]: v for k, v in m.items()}
# keep the exporter's own desk (15): desk 1 crashes the importer on duplicate shift-type keys
manifest = json.dumps(mm).encode()
line = {"type": "OnDuty", "data": {"id": 900001, "userId": 14, "userEmail": "owner2@test", "createdByEmail": "owner2@test", "date": "2026-12-03", "type": "Hakam", "notes": INJECT,
                                    "createdBy": 14, "createdAt": "2026-10-15T01:20:00", "canceledAt": None, "canceledBy": None}}
with zipfile.ZipFile(DST, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("manifest.json", manifest)
    z.writestr("data.ndjson", json.dumps(line) + "\n")

out = {}
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), "owner2@test")
    page.on("dialog", lambda d: d.accept())
    goto(page, "/Owner/DataLifecycle")
    sel = page.locator('form[action="/Owner/SelectCompany"] select[name=companyId]')
    sel.select_option(value="15") if sel.locator('option[value="15"]').count() else None
    if page.url.endswith("DataLifecycle"):
        try:
            with page.expect_navigation(wait_until="domcontentloaded", timeout=8000):
                page.locator('form[action="/Owner/SelectCompany"]').evaluate("f => f.requestSubmit()")
        except Exception:
            pass
    page.wait_for_load_state("networkidle")
    out["managingCompany"] = page.evaluate("() => { const s = document.querySelector('form[action=\"/Owner/SelectCompany\"] select'); return s ? s.options[s.selectedIndex].text : null; }")
    goto(page, "/Owner/DataLifecycle?tab=import")
    page.locator("#import-tab").click()
    page.set_input_files("#UploadedArchive", DST)
    vf = page.locator('form[action*="handler=ValidateArchive"]')
    with page.expect_navigation(wait_until="domcontentloaded", timeout=60000):
        vf.evaluate("f => f.requestSubmit()")
    page.wait_for_load_state("networkidle")
    out["afterValidate"] = page.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .validation-summary, .card')).map(e => e.innerText.trim().slice(0, 160)).filter(t => /valid|record|OnDuty|error|warning/i.test(t)).slice(0, 5)")
    imp = page.locator('form[action*="handler=Import"]')
    out["importForm"] = imp.count()
    if imp.count():
        with page.expect_navigation(wait_until="domcontentloaded", timeout=60000):
            imp.first.evaluate("f => f.requestSubmit()")
        page.wait_for_load_state("networkidle")
    out["afterImport"] = page.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .feedback-modal, .card')).map(e => e.innerText.trim().slice(0, 200)).filter(t => /import|OnDuty|created|skipped|fail/i.test(t)).slice(0, 5)")
    shot(page, "bv18b_import_result")
    out["db"] = q("select Id, UserId, Date, Type, Notes, CreatedBy, CanceledAt from OnDuties where Notes like 'BV2 import%'")
    adm = login(new_context(b), "moladmin.oren@test")
    goto(adm, "/Calendar/OnCall?Start=2026-11-29")
    out["oncall_chip"] = adm.evaluate("""() => Array.from(document.querySelectorAll('.excel-calendar__cell[data-date="2026-12-03"] .excel-calendar__assignment')).map(a => ({
        style: a.getAttribute('style'), outline: getComputedStyle(a).outlineStyle + ' ' + getComputedStyle(a).outlineWidth + ' ' + getComputedStyle(a).outlineColor }))""")
    shot(adm, "bv18b_E_import_notes_as_css")
    for r in out["db"]:
        out.setdefault("cleanup", []).append(api_post(adm, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]}))
    b.close()
report(out)
