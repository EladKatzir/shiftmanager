"""Clear the BV-12 cross-molecule assignment (only the molecule-1 admin can, because the instance carries desk 1)."""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), "moladmin.oren@test")
    goto(page, "/Calendar/Shifts?Start=2026-11-22&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    rows = q("select sa.Id from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.ShiftTypeId=9 and sa.UserId=35 and si.WorkDate in ('2026-11-23','2026-11-24')")
    report({"cleared": [api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]}) for r in rows],
            "left": q("select sa.Id, sa.UserId, si.Id inst, si.CompanyId, si.WorkDate from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.ShiftTypeId=9 and si.WorkDate in ('2026-11-23','2026-11-24')")})
    b.close()
