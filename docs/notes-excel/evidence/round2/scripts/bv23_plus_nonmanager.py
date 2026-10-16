"""BV-23: what the + does for a NON-manager on Overview and on read-only Team (employee nogrants@test ≈ Employee)."""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
out = {}
SHEET = "() => { const s = document.querySelector('.bottom-sheet--open'); return s ? s.innerText.replace(/\\s+/g, ' ').trim().slice(0, 400) : null; }"
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), "nogrants@test")
    net = NetLog(page, "nogrants")
    for name, path, row in [("overview", f"/Calendar/Overview?Start={START}", "user-74"), ("team", f"/Calendar/Team?Start={START}", "user-74")]:
        goto(page, path)
        r = {"readonly": page.evaluate("() => (document.querySelector('.excel-calendar') || {dataset: {}}).dataset.readonly"),
             "plusCount": page.evaluate("() => document.querySelectorAll('.excel-calendar__add-btn').length"),
             "rowPresent": page.evaluate("(r) => !!document.querySelector('tr[data-row-id=\"' + r + '\"]')", row)}
        if r["rowPresent"]:
            reveal_row(page, row)
            cell = page.locator(cell_selector(row, "2026-11-19"))
            cell.scroll_into_view_if_needed(); cell.hover()
            btn = cell.locator(".excel-calendar__add-btn")
            r["plusInCell"] = btn.count()
            if btn.count():
                btn.click(force=True)
                page.wait_for_timeout(800)
                r["sheet"] = page.evaluate(SHEET)
                shot(page, f"bv23_{name}_plus_nonmanager")
                page.keyboard.press("Escape")
        out[name] = r
    out["net"] = [e for e in net.dump() if "Telemetry" not in e["url"]]
    b.close()
report(out)
