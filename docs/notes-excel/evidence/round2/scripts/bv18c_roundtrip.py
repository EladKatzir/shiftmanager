"""BV-18c: upload the app's OWN, UNMODIFIED export to the import validator (round-trip check)."""
import os
from playwright.sync_api import sync_playwright
from bv_common import *

SRC = os.path.join(SCRATCH, "pub", "Archives", "archive_import_15_20261015_041850.zip")
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), "owner2@test")
    page.on("dialog", lambda d: d.accept())
    goto(page, "/Owner/DataLifecycle?tab=import")
    page.locator("#import-tab").click()
    page.set_input_files("#UploadedArchive", SRC)
    with page.expect_navigation(wait_until="domcontentloaded", timeout=60000):
        page.locator('form[action*="handler=ValidateArchive"]').evaluate("f => f.requestSubmit()")
    page.wait_for_load_state("networkidle")
    res = page.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .card')).map(e => e.innerText.trim().slice(0, 200)).filter(t => /valid|mismatch|import/i.test(t)).slice(0, 4)")
    shot(page, "bv18c_roundtrip_validation")
    report({"uploaded": os.path.basename(SRC), "validation": res, "importFormShown": page.locator('form[action*="handler=Import"]').count()})
    b.close()
