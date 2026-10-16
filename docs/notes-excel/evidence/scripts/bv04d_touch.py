from playwright.sync_api import sync_playwright
from bv_common import login, goto, report, new_context
out = {}
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    c = new_context(b, viewport={"width": 412, "height": 915}, has_touch=True, is_mobile=True)
    tp = login(c, "moladmin.oren@test")
    for name, url, row, date, qe in [("shifts_qe_on", "/Calendar/Shifts?Start=2026-11-01&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0", "shift-1", "2026-11-05", "true"),
                                     ("shifts_qe_off", "/Calendar/Shifts?Start=2026-11-01&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0", "shift-1", "2026-11-05", "false"),
                                     ("overview", "/Calendar/Overview?Start=2026-11-01", "user-74", "2026-11-07", "false")]:
        tp.evaluate(f"() => localStorage.setItem('quickEntryActive', '{qe}')")
        goto(tp, url); tp.wait_for_timeout(800)
        events = tp.evaluate("""([row, date]) => new Promise(res => {
            const c = document.querySelector('.excel-calendar__cell[data-row-id="'+row+'"][data-date="'+date+'"]');
            const log = []; ['touchstart','touchend','pointerdown','pointerup','click'].forEach(t => document.addEventListener(t, e => log.push(t + ':' + (e.target.className || e.target.tagName).toString().slice(0,40)), true));
            c.scrollIntoView({block:'center', inline:'center'});
            setTimeout(() => res({ log, touchHandler: !!window.CalendarBottomSheet, maxTouch: navigator.maxTouchPoints, coarse: matchMedia('(pointer: coarse)').matches, ontouch: 'ontouchstart' in window }), 300);
        })""", [row, date])
        box = tp.locator(f'.excel-calendar__cell[data-row-id="{row}"][data-date="{date}"]').bounding_box()
        tp.touchscreen.tap(box["x"] + box["width"] * 0.5, box["y"] + box["height"] * 0.85)
        tp.wait_for_timeout(900)
        after_tap = tp.evaluate("() => ({ sheet: document.querySelectorAll('.bottom-sheet--open').length, qe: !!document.querySelector('.quick-entry-input'), modal: !!document.querySelector('#noteModal.is-open') })")
        log_after = tp.evaluate("() => (window.__dummy, null)")
        # Now a direct DOM click on the cell (bypasses touch synthesis)
        tp.evaluate("""([row, date]) => document.querySelector('.excel-calendar__cell[data-row-id="'+row+'"][data-date="'+date+'"]').click()""", [row, date])
        tp.wait_for_timeout(900)
        after_click = tp.evaluate("() => ({ sheet: document.querySelectorAll('.bottom-sheet--open').length, qe: !!document.querySelector('.quick-entry-input'), modal: !!document.querySelector('#noteModal.is-open') })")
        out[name] = {"env": events, "box": box, "afterTap": after_tap, "afterDomClick": after_click}
    report(out)
    b.close()
