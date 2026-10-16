"""BV-18a: create a re-importable archive (On-Duty only, cutoff 2027-01-01) through /Owner/DataLifecycle as owner2.
Archive files land in the ISOLATED instance's content root (scratch pub/Archives). No purge is run."""
from playwright.sync_api import sync_playwright
from bv_common import *

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), "owner2@test")
    page.on("dialog", lambda d: (print("dialog:", d.type, d.message[:120], file=__import__("sys").stderr, flush=True), d.accept()))
    goto(page, "/Owner/DataLifecycle")
    f = page.locator('form[action*="handler=Preview"]')
    page.fill("#ArchiveCutoffDate", "2027-01-01")
    for cb in ["IncludeShifts", "IncludeSwapRequests", "IncludeTimeOff", "IncludeChores"]:
        if page.locator(f"#{cb}").is_checked():
            page.locator(f"#{cb}").uncheck()
    if not page.locator("#IncludeOnDuty").is_checked():
        page.locator("#IncludeOnDuty").check()
    pbtn = f.locator("button[type=submit]")
    import sys as _s; print("preview buttons:", pbtn.count(), "enabled:", pbtn.first.is_enabled(), file=_s.stderr, flush=True)
    pbtn.first.scroll_into_view_if_needed()
    with page.expect_navigation(wait_until="domcontentloaded"):
        pbtn.first.click()
    page.wait_for_load_state("networkidle")
    print("after preview", page.url, file=_s.stderr, flush=True)
    forms = page.evaluate("() => Array.from(document.querySelectorAll('form')).map(f => f.getAttribute('action')).filter(a => a && a.includes('DataLifecycle'))")
    create = page.locator('form[action*="handler=CreateArchive"]')
    out = {"formsAfterPreview": forms, "createForm": create.count()}
    if create.count():
        cbx = create.locator('input[type=checkbox][name=ArchiveConfirmed]')
        if cbx.count():
            cbx.check()
        cb2 = create.locator("button[type=submit]").first
        cb2.scroll_into_view_if_needed()
        print("create enabled:", cb2.is_enabled(), "visible:", cb2.is_visible(), file=_s.stderr, flush=True)
        with page.expect_navigation(wait_until="domcontentloaded", timeout=60000):
            create.evaluate("f => f.requestSubmit()")
        page.wait_for_load_state("networkidle")
    out["messages"] = page.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .feedback-modal, .toast')).map(e => e.textContent.trim().slice(0, 200)).filter(Boolean).slice(0, 3)")
    shot(page, "bv18a_archive_created")
    report(out)
    b.close()
