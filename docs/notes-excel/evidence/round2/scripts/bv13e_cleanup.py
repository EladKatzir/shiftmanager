"""BV-13e: cancel the remaining BV-13 on-duty rows (19 = P1 admin realtime write, 20 = Project-1 Owner into Project 2)."""
import os
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    adm = login(new_context(b), "moladmin.oren@test")
    goto(adm, "/Calendar/Shifts?Start=2026-11-15&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    p2 = login(new_context(b), "bv2.manager@test", os.environ["SM_BV2_PWD"])
    goto(p2, "/Calendar/Shifts?Start=2026-11-15")
    own = login(new_context(b), "owner2@test")
    goto(own, "/Calendar/Shifts?Start=2026-11-15")
    out = {"d19_byP1Admin": api_post(adm, "/Api/Calendar/DeleteOnDuty", {"id": 19}),
           "d20_byP1Admin": api_post(adm, "/Api/Calendar/DeleteOnDuty", {"id": 20})}
    if q("select 1 from OnDuties where Id=20 and CanceledAt is null"):
        out["d20_byOwner1"] = api_post(own, "/Api/Calendar/DeleteOnDuty", {"id": 20})
    if q("select 1 from OnDuties where Id=20 and CanceledAt is null"):
        out["d20_byP2Manager"] = api_post(p2, "/Api/Calendar/DeleteOnDuty", {"id": 20})
    out["left"] = q("select Id, UserId, CreatedBy, CanceledAt, CanceledBy from OnDuties where Id in (19, 20)")
    report(out)
    b.close()
