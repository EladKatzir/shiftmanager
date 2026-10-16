"""BV-12: DEF-AES probe. AssignEmployee authorizes AssignShifts against the CALLER's company, not the target
shift's molecule. Molecule-1 admin assigns a molecule-2 user into a molecule-2 shift type. ISOLATED instance only."""
import json
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

import sys
D = sys.argv[1] if len(sys.argv) > 1 else "2026-11-23"
ST_M2 = 9      # MORNING, molecule 2 (Ella), job type Alhut
U_M2 = 35      # emp.hit.alhut@test, desk Hitazmut (6), molecule 2, Alhut
out = {}


def assignments():
    return q("select sa.Id, sa.UserId, si.Id inst, si.CompanyId instCompany, si.ShiftTypeId, si.WorkDate from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.ShiftTypeId=? and si.WorkDate=?", (ST_M2, D))


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    c1 = new_context(b)
    oren = login(c1, "moladmin.oren@test")
    goto(oren, "/Calendar/Shifts?Start=2026-11-22&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    out["oren_grants"] = q("select gt.Key, g.MoleculeId, g.CompanyId from Grants g join GrantTypes gt on gt.Id=g.GrantTypeId where g.UserId=23 and gt.Key in ('AssignShifts','AdminAccess')")
    out["before"] = assignments()
    r = api_post(oren, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ST_M2, "date": D, "userId": U_M2})
    out["oren_assign_m2"] = r
    j = json.loads(r["body"]) if r["body"].startswith("{") else {}
    if j.get("requiresOverride") and j.get("overrideToken"):
        out["oren_assign_m2_override"] = api_post(oren, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ST_M2, "date": D, "userId": U_M2, "overrideToken": j["overrideToken"]})
    out["after_oren"] = assignments()

    # The molecule-1 admin's own UI never offers molecule 2 (falls back) — the write needs a crafted request.
    goto(oren, "/Calendar/Shifts?Start=2026-11-22&Mode=shift&MoleculeId=2&JobTypeId=1")
    out["oren_ui_m2"] = oren.evaluate("() => window.CalendarPageConfig")

    # Sibling handler uses the target scope: can Oren clear what he just created?
    created = [a for a in out["after_oren"] if a["UserId"] == U_M2]
    if created and 'noclear' not in sys.argv:
        goto(oren, "/Calendar/Shifts?Start=2026-11-22&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        out["oren_clear_m2"] = api_post(oren, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": created[0]["Id"]})
        out["after_oren_clear"] = assignments()

    # What molecule 2 sees
    c2 = new_context(b)
    ella = login(c2, "moladmin.ella@test")
    goto(ella, "/Calendar/Shifts?Start=2026-11-22&Mode=shift&MoleculeId=2&JobTypeId=1")
    out["ella_cell"] = ella.evaluate("""(d) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="shift-9"][data-date="' + d + '"]');
        return c ? c.textContent.replace(/\\s+/g,' ').trim() : 'NO-CELL'; }""", D)
    shot(ella, "bv12_AES_ella_sees_cross_molecule_assignment")
    out["audit"] = q("select Id, Action, EntityType, EntityId, UserId, substr(Description,1,160) d from AuditLogs where UserId=23 order by Id desc limit 3") if q("select 1 from sqlite_master where name='AuditLogs'") else "no AuditLogs table"
    # cleanup by the legitimate molecule-2 admin
    for a in assignments():
        if a["UserId"] == U_M2:
            out.setdefault("cleanup", []).append(api_post(ella, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": a["Id"]}))
    out["final"] = assignments()
    b.close()
report(out)
