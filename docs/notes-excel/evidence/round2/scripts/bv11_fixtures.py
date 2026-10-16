"""BV-11 fixtures: A/B/C display fixtures created by moladmin through the same endpoints the UI calls
(the UI create paths themselves were browser-verified in BV-02)."""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    ctx = new_context(b)
    page = login(ctx, "moladmin.oren@test")
    goto(page, "/Calendar/Shifts?Start=2026-11-15&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    r = {
        "A": api_post(page, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-16", "text": "BV2-A fixture", "moleculeId": 1, "jobTypeId": 1, "tabId": None}),
        "B": api_post(page, "/Api/Calendar/QuickAddTextEntry", {"userId": 74, "date": "2026-11-16", "text": "BV2-B fixture"}),
    }
    goto(page, "/Calendar/Overview?Start=2026-11-15")
    r["C"] = api_post(page, "/Calendar/Overview?handler=SaveNote", {"userId": 74, "date": "2026-11-17", "note": "BV2-C fixture"})
    r["db"] = {
        "A": q("select Id, Date, Text, MoleculeId, JobTypeId, TabId from CalendarDayNotes where Text='BV2-A fixture'"),
        "BC": q("select Id, EntryType, UserId, Date, Text, CompanyId, CreatedByUserId from CalendarTextEntries where Text like 'BV2-% fixture'"),
    }
    report(r)
    b.close()
