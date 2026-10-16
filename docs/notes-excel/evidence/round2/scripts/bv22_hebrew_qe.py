"""BV-22: Hebrew Quick Entry keywords (he-IL persona kabar.hir). Only inspects the suggestion list (Escape, no commit),
so no leave/chore is created. ISOLATED instance only."""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
out = {"byperson": {}, "chores": {}}


def suggest(page, row, date, text):
    click_cell_body(page, row, date)
    page.wait_for_selector(".quick-entry-input", timeout=5000)
    page.keyboard.type(text)
    page.wait_for_timeout(600)
    items = dropdown_items(page)
    page.keyboard.press("Escape")
    page.wait_for_timeout(300)
    return items


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), "kabar.hir@test")
    goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
    out["lang"] = page.evaluate("() => [document.documentElement.lang, document.documentElement.dir]")
    qe_on(page)
    for t in ["חופש", "חופשה", "אפטר", "יום ב ים", "יום בים", "vacation", "day at beach"]:
        try:
            out["byperson"][t] = suggest(page, "user-74", "2026-11-19", t)
        except Exception as e:
            out["byperson"][t] = repr(e)[:160]
    goto(page, f"/Calendar/Chores?Start={START}")
    qe_on(page)
    for t in ["מטבח", "BV Kit"]:
        try:
            out["chores"][t] = suggest(page, "user-74", "2026-11-20", t)
        except Exception as e:
            out["chores"][t] = repr(e)[:160]
    shot(page, "bv22_he_chores_qe")
    b.close()
report(out)
