import time
from playwright.sync_api import sync_playwright
from bv_common import login, BASE, report, new_context
out = {}
with sync_playwright() as p:
    br = p.chromium.launch(headless=True); ctx = new_context(br); pg = login(ctx, "moladmin.oren@test")
    for name, path in [("shifts_byperson_2w", "/Calendar/Shifts?Start=2026-11-01&Mode=user&ViewMode=2weeks&MoleculeId=1&JobTypeId=1&Tab=0"),
                       ("shifts_byshift_2w", "/Calendar/Shifts?Start=2026-11-01&Mode=shift&ViewMode=2weeks&MoleculeId=1&JobTypeId=1&Tab=0"),
                       ("chores_2w", "/Calendar/Chores?Start=2026-11-01&ViewMode=2weeks"),
                       ("overview_2w", "/Calendar/Overview?Start=2026-11-01&ViewMode=2weeks"),
                       ("shifts_byperson_month", "/Calendar/Shifts?Start=2026-11-01&Mode=user&ViewMode=month&MoleculeId=1&JobTypeId=1&Tab=0")]:
        t0 = time.time(); pg.goto(BASE + path, wait_until="load"); t_load = time.time() - t0
        pg.wait_for_load_state("networkidle")
        m = pg.evaluate("""async () => { const nav = performance.getEntriesByType('navigation')[0];
            const r = await fetch(location.href, { headers: { 'X-Requested-With': 'XMLHttpRequest' }, credentials: 'same-origin', cache: 'no-store' });
            const t1 = performance.now(); const txt = await r.text(); const t2 = performance.now();
            return { cells: document.querySelectorAll('.excel-calendar__cell[data-date]').length, rows: document.querySelectorAll('tbody tr[data-row-id]').length,
                     domNodes: document.getElementsByTagName('*').length, htmlBytes: txt.length, ttfbMs: Math.round(nav.responseStart - nav.requestStart),
                     domContentLoadedMs: Math.round(nav.domContentLoadedEventEnd), loadMs: Math.round(nav.loadEventEnd),
                     lazyHidden: document.querySelectorAll('.calendar-lazy-hidden').length }; }""")
        # measure one in-place refresh (the same path a live update takes on Shifts)
        rt = pg.evaluate("""async () => { if (typeof triggerCalendarRefresh !== 'function') return null; const t = performance.now(); await triggerCalendarRefresh(); return Math.round(performance.now() - t); }""")
        m["playwrightLoadS"] = round(t_load, 2); m["inPlaceRefreshMs"] = rt
        out[name] = m
    report(out); br.close()
