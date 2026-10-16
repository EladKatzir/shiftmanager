"""BV-13b: first login of the Project-2 manager; what grants/landing/calendars it gets."""
import os
from playwright.sync_api import sync_playwright
from bv_common import *

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), "bv2.manager@test", os.environ["SM_BV2_PWD"])
    out = {"landing": page.url.replace(BASE, "")}
    shot(page, "bv13b_p2_manager_landing")
    out["grantsAfterLogin"] = q("select gt.Key, g.ProjectId p, g.AreaId a, g.MoleculeId m, g.CompanyId c, g.IsAutoGrant auto from Grants g join GrantTypes gt on gt.Id=g.GrantTypeId where g.UserId=618 order by gt.Key")
    for path in ["/Calendar/Shifts", "/Calendar/Overview", "/Calendar/Chores", "/Calendar/OnCall", "/Calendar/Team"]:
        goto(page, path)
        out[path] = page.evaluate("""() => ({ url: location.pathname + location.search, title: document.title,
            hasGrid: !!document.querySelector('.excel-calendar'), rows: document.querySelectorAll('tbody tr[data-row-id]').length,
            empty: (document.querySelector('.cal-empty__title, .empty-state') || {}).textContent || null, cfg: window.CalendarPageConfig || null,
            h1: (document.querySelector('h1') || {}).textContent || null })""")
    report(out)
    b.close()
