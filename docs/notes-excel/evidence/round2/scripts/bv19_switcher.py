"""BV-19: multi-desk member (mil1@test: home Tzafona=1, member of Hir=2) switches desk with the real context
switcher. Checks DEF-CCL (Chores C chips by claim desk) and DEF-HUB (live updates for the switched desk).
Fixture C notes: desk 1 'BV2-C fixture' (user 74, 11-17, exists); desk 2 created here by kabar.hir for user 98."""
import os
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
out = {}
CELL_JS = r"""([row, d]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="'+row+'"][data-date="'+d+'"]');
  if (!c) return 'NO-CELL'; return {ov: Array.from(c.querySelectorAll('[data-role-color="overview-note"]')).map(e => e.textContent.trim().slice(0,40)),
  plain: (c.querySelector('.excel-calendar__note') || {}).textContent || null}; }"""

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    kh = login(new_context(b), "kabar.hir@test")
    goto(kh, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    out["fixture_desk2_C"] = api_post(kh, "/Calendar/Overview?handler=SaveNote", {"userId": 98, "date": "2026-11-17", "note": "BV2-C desk2 fixture"})

    m = login(new_context(b), "mil1@test")
    goto(m, f"/Calendar/Chores?Start={START}")
    out["before_switch"] = {"chores_u74": m.evaluate(CELL_JS, ["user-74", "2026-11-17"]) if reveal_row(m, "user-74") else None,
                            "chores_u98": m.evaluate(CELL_JS, ["user-98", "2026-11-17"]) if reveal_row(m, "user-98") else None}
    goto(m, f"/Calendar/Overview?Start={START}")
    out["before_switch"]["overview_rows"] = m.evaluate("() => document.querySelectorAll('tbody tr[data-row-id]').length")
    # real switcher UI
    m.click("#contextSwitcherTrigger")
    m.wait_for_timeout(400)
    opt = m.locator('[data-context-id="2"]').first
    out["switch_option_found"] = opt.count()
    with m.expect_navigation(wait_until="domcontentloaded", timeout=15000):
        opt.click()
    m.wait_for_load_state("networkidle")
    out["after_switch_current"] = m.evaluate("() => (document.querySelector('.context-switcher__name') || {}).textContent || null")
    goto(m, f"/Calendar/Overview?Start={START}")
    out["after_switch"] = {"overview_rows": m.evaluate("() => document.querySelectorAll('tbody tr[data-row-id]').length"),
                           "overview_has_u98": m.evaluate("() => !!document.querySelector('tr[data-row-id=\"user-98\"]')"),
                           "overview_u98_17": m.evaluate(CELL_JS, ["user-98", "2026-11-17"]) if reveal_row(m, "user-98") else None}
    goto(m, f"/Calendar/Chores?Start={START}")
    out["after_switch"]["chores_u74"] = m.evaluate(CELL_JS, ["user-74", "2026-11-17"]) if reveal_row(m, "user-74") else None
    out["after_switch"]["chores_u98"] = m.evaluate(CELL_JS, ["user-98", "2026-11-17"]) if reveal_row(m, "user-98") else None
    shot(m, "bv19_mil1_switched_chores")

    # DEF-HUB: live update for the switched desk. mil1 (switched to desk 2) and a native desk-2 control on Overview.
    goto(m, f"/Calendar/Overview?Start={START}")
    ctl = login(new_context(b), "emp.hir.alhut@test")
    goto(ctl, f"/Calendar/Overview?Start={START}")
    for pg in (m, ctl):
        pg.evaluate("() => { window.__bvMarker = 'alive'; }")
    m.wait_for_timeout(1500)
    out["live_write"] = api_post(kh, "/Calendar/Overview?handler=SaveNote", {"userId": 98, "date": "2026-11-18", "note": "BV2-C desk2 live"})
    m.wait_for_timeout(5000)
    out["live_result"] = {
        "mil1_switched_reloaded": m.evaluate("() => window.__bvMarker !== 'alive'"),
        "mil1_sees_new_note": m.evaluate("() => document.body.innerText.includes('BV2-C desk2 live')"),
        "native_desk2_reloaded": ctl.evaluate("() => window.__bvMarker !== 'alive'"),
        "native_sees_new_note": ctl.evaluate("() => document.body.innerText.includes('BV2-C desk2 live')"),
    }
    # switch mil1 back to the home desk (leave the persona as found)
    m.click("#contextSwitcherTrigger"); m.wait_for_timeout(300)
    try:
        with m.expect_navigation(wait_until="domcontentloaded", timeout=15000):
            m.locator('[data-context-id="1"]').first.click()
    except Exception as e:
        out["switch_back_error"] = repr(e)[:160]
    b.close()
report(out)
