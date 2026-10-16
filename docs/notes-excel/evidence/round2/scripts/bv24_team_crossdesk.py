"""BV-24: cross-desk Team (kabar.hir, desk 2) viewing desk 1 vs own-desk Team (kabar.tzafona, desk 1) for user 74:
chores (typed/untyped), B, C on 2026-11-16..18."""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
CELL = r"""([row, d]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="'+row+'"][data-date="'+d+'"]');
  return c ? c.textContent.replace(/\s+/g, ' ').trim().slice(0, 160) : 'NO-CELL'; }"""
out = {}
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    for label, email in [("own_desk_kabar_tzafona", "kabar.tzafona@test"), ("cross_desk_kabar_hir", "kabar.hir@test")]:
        page = login(new_context(b), email)
        goto(page, f"/Calendar/Team?Start={START}&SelectedCompanyId=1&SelectedJobTypeId=1")
        reveal_row(page, "user-74")
        out[label] = {"url": page.url.replace(BASE, ""), **{d: page.evaluate(CELL, ["user-74", d]) for d in ["2026-11-16", "2026-11-17", "2026-11-18"]}}
        shot(page, f"bv24_team_{label}")
    b.close()
report(out)
