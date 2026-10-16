"""BV-20: touchscreen LAPTOP emulation — desktop viewport, fine pointer, has_touch (maxTouchPoints>0), MOUSE clicks.
Does the touch capture handler pre-empt mouse users too (DEF-TOUCH laptop inference)?"""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
out = {}
SHEET_JS = "() => !!document.querySelector('.bottom-sheet--open')"
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    for label, kw in [("laptop_touch", {"has_touch": True, "is_mobile": False}), ("desktop_control", {})]:
        ctx = new_context(b, **kw)
        page = login(ctx, "moladmin.oren@test")
        r = {"env": page.evaluate("() => ({maxTouchPoints: navigator.maxTouchPoints, ontouchstart: 'ontouchstart' in window, coarse: matchMedia('(pointer: coarse)').matches, fine: matchMedia('(pointer: fine)').matches})")}
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        r["qeToggleVisible"] = page.locator("#quickEntryToggle").is_visible() if page.locator("#quickEntryToggle").count() else None
        if r["qeToggleVisible"]:
            qe_on(page)
        else:
            page.evaluate("() => localStorage.setItem('quickEntryActive', 'true')")
            goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        r["qeActive"] = page.evaluate("() => localStorage.getItem('quickEntryActive')")
        click_cell_body(page, "shift-3", "2026-11-17")   # mouse click
        page.wait_for_timeout(700)
        r["shifts_qe_mouse_click"] = {"qeInput": page.evaluate("() => !!document.querySelector('.quick-entry-input')"), "sheet": page.evaluate(SHEET_JS)}
        page.keyboard.press("Escape"); page.wait_for_timeout(300)
        page.evaluate("() => localStorage.setItem('quickEntryActive', 'false')")
        goto(page, f"/Calendar/Overview?Start={START}")
        click_cell_body(page, "user-74", "2026-11-19", dbl=True)
        page.wait_for_timeout(700)
        r["overview_dblclick_mouse"] = {"noteModal": page.evaluate("() => !!document.querySelector('#noteModal.is-open')"), "sheet": page.evaluate(SHEET_JS)}
        shot(page, f"bv20_{label}_overview_dblclick")
        goto(page, f"/Calendar/Chores?Start={START}")
        click_cell_body(page, "user-74", "2026-11-19")
        page.wait_for_timeout(700)
        r["chores_click_qe_off"] = {"noteBox": page.evaluate("() => !!Array.from(document.querySelectorAll('textarea, input[type=text]')).find(e => e.offsetParent && /note|הערה/i.test(e.placeholder || ''))"), "sheet": page.evaluate(SHEET_JS)}
        out[label] = r
        ctx.close()
    b.close()
report(out)
