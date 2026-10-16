import json as _j
from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context, q
from bv_ui import api_post, cell_selector
U = 74
out = {}
with sync_playwright() as p:
    br = p.chromium.launch(headless=True); ctx = new_context(br); pg = login(ctx, "moladmin.oren@test")
    goto(pg, "/Calendar/Shifts?Start=2026-11-01&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")  # a page that does not reload on OnCallChanged
    made = []
    for d in ("2026-11-02", "2026-11-03"):
        body = {"date": d, "assigneeId": U, "onDutyType": 0}
        r = api_post(pg, "/Api/Calendar/QuickAddOnDuty", body)
        if '"requiresOverride":true' in (r.get("body") or "").replace(" ", ""):
            body["overrideToken"] = _j.loads(r["body"]).get("overrideToken"); r = {"first": r, "withOverride": api_post(pg, "/Api/Calendar/QuickAddOnDuty", body)}
        made.append(r)
    goto(pg, "/Calendar/OnCall?Start=2026-11-01"); pg.wait_for_timeout(1500)
    def onc(d): return pg.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector("dutytype-0", d)}');
        return {{ chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => a.textContent.trim().slice(0,20)), textBadges: Array.from(c.querySelectorAll('.excel-calendar__text-entry')).map(e => e.textContent), ovBadge: Array.from(c.querySelectorAll('.excel-calendar__badge--note')).map(e => e.getAttribute('title')) }}; }}""")
    out = {"created": made, "d02": onc("2026-11-02"), "d03": onc("2026-11-03")}
    shot(pg, "bv07c_oncall_badges")
    goto(pg, "/Calendar/Shifts?Start=2026-11-01&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    out["cleanup"] = [api_post(pg, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]}) for r in q("select Id from OnDuties where UserId=? and Date in ('2026-11-02','2026-11-03') and CanceledAt is null", (U,))]
    report(out); br.close()
