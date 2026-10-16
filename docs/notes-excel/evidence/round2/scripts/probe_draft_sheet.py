"""Probe: what the + sheet looks like in Shifts Draft Mode (active draft session already exists for moladmin)."""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    s1 = login(new_context(b), "moladmin.oren@test")
    goto(s1, "/Calendar/Shifts?Start=2026-11-29&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    info = {"url": s1.url.replace(BASE, ""), "commitBtn": s1.locator("#commitDraftBtn").count(), "enterBtn": s1.locator("#enterDraftBtn").count(),
            "banner": s1.evaluate("() => (document.querySelector('.draft-banner, [class*=draft-banner], [data-draft-id]') || {}).outerHTML?.slice(0, 300) || null")}
    if info["enterBtn"] and not info["commitBtn"]:
        with s1.expect_navigation(wait_until="domcontentloaded"):
            s1.click("#enterDraftBtn")
        s1.wait_for_load_state("networkidle")
        info["afterEnterUrl"] = s1.url.replace(BASE, "")
        info["commitBtn2"] = s1.locator("#commitDraftBtn").count()
    cell = s1.locator(cell_selector("shift-2", "2026-11-30"))
    cell.scroll_into_view_if_needed(); cell.hover()
    info["addBtnInCell"] = cell.locator(".excel-calendar__add-btn").count()
    cell.locator(".excel-calendar__add-btn").click(force=True)
    s1.wait_for_timeout(1200)
    info["sheet"] = s1.evaluate("""() => { const sh = Array.from(document.querySelectorAll('.bottom-sheet')).find(e => e.getBoundingClientRect().height > 0);
        if (!sh) return null;
        return { cls: sh.className, selects: Array.from(sh.querySelectorAll('select, input')).map(e => ({tag: e.tagName, id: e.id, type: e.type, n: e.options ? e.options.length : null, has74: e.options ? Array.from(e.options).some(o => o.value === '74') : null})),
                 buttons: Array.from(sh.querySelectorAll('button')).filter(x => x.offsetParent).map(x => x.textContent.trim().slice(0, 30)) }; }""")
    shot(s1, "probe_draft_sheet")
    report(info)
    b.close()
