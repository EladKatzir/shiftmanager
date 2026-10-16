"""BV-13c: cross-Project isolation (QA-01) with a real second tenant created through the admin UI.
Actor P2 = bv2.manager@test (Project 2, desk 39, molecule 11). Victim data = Project 1 (molecule 1, desk 1, user 74).
Also: realtime group joins from P2, and the Project-1 Owner reaching into Project 2 (DEF-PRJ). ISOLATED instance only."""
import json
import os
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
out = {"p2_views": {}, "p2_writes": {}, "p2_reads": {}, "realtime": {}, "owner_into_p2": {}}

HUB_JS = r"""async (groups) => {
  window.__bvEvents = [];
  const conn = new signalR.HubConnectionBuilder().withUrl('/hubs/calendar').build();
  ['ShiftsUpdated','ChoreChanged','AssignmentChanged','TextEntryChanged','OnCallChanged','NoteChanged','DayNoteChanged','CapacityChanged'].forEach(ev =>
     conn.on(ev, (...args) => window.__bvEvents.push({ev, args: JSON.stringify(args).slice(0, 300)})));
  await conn.start();
  for (const g of groups) { try { await conn.invoke('JoinCalendarGroup', g); } catch (e) { window.__bvEvents.push({ev: 'joinError', g, e: String(e)}); } }
  window.__bvConn = conn;
  return conn.state;
}"""


def jget(page, url):
    return page.evaluate("""async (u) => { const r = await fetch(u, {credentials: 'same-origin', headers: {'X-Requested-With': 'XMLHttpRequest'}});
        const t = await r.text(); return {status: r.status, len: t.length, head: t.slice(0, 300), hasFixture: /BV2-[ABC] fixture|BV-typed|Emp Hit|alhut1/.test(t)}; }""", url)


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    adm = login(new_context(b), "moladmin.oren@test")
    goto(adm, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    p2 = login(new_context(b), "bv2.manager@test", os.environ["SM_BV2_PWD"])

    # ---------- P2 views pointed at Project-1 ids ----------
    for name, path in [("shifts_m1", f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0"),
                       ("team_desk1", f"/Calendar/Team?Start={START}&SelectedCompanyId=1&SelectedJobTypeId=1"),
                       ("chores_m1", f"/Calendar/Chores?Start={START}&MoleculeId=1"),
                       ("overview", f"/Calendar/Overview?Start={START}&CompanyId=1")]:
        try:
            goto(p2, path)
            out["p2_views"][name] = p2.evaluate("""() => ({ url: location.pathname + location.search, cfg: window.CalendarPageConfig || null,
                rows: document.querySelectorAll('tbody tr[data-row-id]').length, leak: /BV2-[ABC] fixture|BV-typed|alhut1|יובל/.test(document.body.innerText),
                empty: (document.querySelector('.cal-empty__title, .empty-state') || {}).textContent || null })""")
        except Exception as e:
            out["p2_views"][name] = repr(e)[:200]

    # ---------- P2 writes against Project 1 ----------
    goto(p2, f"/Calendar/Shifts?Start={START}")
    W = out["p2_writes"]
    W["A_add_m1"] = api_post(p2, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-19", "text": "BV2 P2 cross-tenant A", "moleculeId": 1, "jobTypeId": 1, "tabId": None})
    W["A_delete_p1_fixture"] = api_post(p2, "/Api/Calendar/DeleteDayNote", {"noteId": q("select Id from CalendarDayNotes where Text='BV2-A fixture'")[0]["Id"]})
    W["B_on_p1_user74"] = api_post(p2, "/Api/Calendar/QuickAddTextEntry", {"userId": 74, "date": "2026-11-19", "text": "BV2 P2 cross-tenant B"})
    W["B_delete_p1_fixture"] = api_post(p2, "/Api/Calendar/DeleteTextEntry", {"id": q("select Id from CalendarTextEntries where Text='BV2-B fixture'")[0]["Id"]})
    W["C_on_p1_user74"] = api_post(p2, "/Calendar/Overview?handler=SaveNote", {"userId": 74, "date": "2026-11-20", "note": "BV2 P2 cross-tenant C"})
    W["onduty_p1_user74"] = api_post(p2, "/Api/Calendar/QuickAddOnDuty", {"date": "2026-11-22", "assigneeId": 74, "onDutyType": 0})
    W["chore_p1_user74"] = api_post(p2, "/Api/Calendar/QuickAddChore", {"date": "2026-11-21", "assigneeId": 74, "title": "BV2 P2 cross-tenant chore", "notes": None})
    W["assign_p1_shift_user74_existinginstance"] = api_post(p2, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": 1, "date": "2026-11-16", "userId": 74})
    W["note"] = "run 1 (crashed before report) already created OnDuty 16 (2026-11-21) and assignment 56 (st3 2026-11-25, new instance 124 stamped desk 39)"
    W["db_after"] = {
        "A": q("select Id, Text from CalendarDayNotes where Text like 'BV2 P2%' or Text='BV2-A fixture'"),
        "BC": q("select Id, EntryType, Text from CalendarTextEntries where Text like 'BV2 P2%' or Text like 'BV2-% fixture'"),
        "onduty": q("select Id, Date, UserId, CreatedBy, CanceledAt from OnDuties where Date in ('2026-11-21','2026-11-22') and UserId=74 and CreatedBy=618"),
        "chore": q("select Id, Title, CompanyId, CreatedBy from Chores where Title like 'BV2 P2%'"),
        "assign": q("select sa.Id, sa.UserId, si.Id inst, si.CompanyId instCompany, si.WorkDate from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where (si.ShiftTypeId=3 and si.WorkDate='2026-11-25') or (si.ShiftTypeId=1 and si.WorkDate='2026-11-16')"),
    }

    # ---------- P2 reads of Project-1 data ----------
    R = out["p2_reads"]
    R["GetShiftsData_m1"] = jget(p2, f"/Api/Calendar/GetShiftsData?moleculeId=1&jobTypeId=1&startDate={START}&endDate=2026-11-21")
    R["GetOverviewData_desk1"] = jget(p2, f"/Api/Calendar/GetOverviewData?companyId=1&startDate={START}&endDate=2026-11-21")
    R["GetChoresData_m1"] = jget(p2, f"/Api/Calendar/GetChoresData?moleculeId=1&startDate={START}&endDate=2026-11-21")
    R["GetOnCallData_area1"] = jget(p2, f"/Api/Calendar/GetOnCallData?areaId=1&startDate={START}&endDate=2026-11-21")

    # ---------- realtime: P2 joins Project-1 groups; P1 writes; what does P2 receive? ----------
    goto(p2, f"/Calendar/Overview?Start={START}")
    out["realtime"]["p2_connect"] = p2.evaluate(HUB_JS, ["overview-1", "shifts-1-1", "shifts-1-0", "chores-1", "oncall-1", "overview-39"])
    goto(adm, f"/Calendar/Overview?Start={START}")
    rt_writes = {
        "C": api_post(adm, "/Calendar/Overview?handler=SaveNote", {"userId": 74, "date": "2026-11-18", "note": "BV2 realtime C secret"}),
        "B": api_post(adm, "/Api/Calendar/QuickAddTextEntry", {"userId": 74, "date": "2026-11-18", "text": "BV2 realtime B secret"}),
        "A": api_post(adm, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-18", "text": "BV2 realtime A secret", "moleculeId": 1, "jobTypeId": 1, "tabId": None}),
        "duty": api_post(adm, "/Api/Calendar/QuickAddOnDuty", {"date": "2026-11-20", "assigneeId": 74, "onDutyType": 0}),
    }
    p2.wait_for_timeout(3000)
    out["realtime"]["p1_writes"] = rt_writes
    out["realtime"]["p2_received"] = p2.evaluate("() => window.__bvEvents")

    # control: P1 manager in the same groups receives them (positive control for the harness)
    ctl = login(new_context(b), "kabar.tzafona@test")
    goto(ctl, f"/Calendar/Overview?Start={START}")
    out["realtime"]["p1_control_connect"] = ctl.evaluate(HUB_JS, ["overview-1", "shifts-1-1", "shifts-1-0", "oncall-1"])
    out["realtime"]["p1_control_write"] = api_post(adm, "/Calendar/Overview?handler=SaveNote", {"userId": 74, "date": "2026-11-19", "note": "BV2 realtime control"})
    ctl.wait_for_timeout(3000)
    out["realtime"]["p1_control_received"] = ctl.evaluate("() => window.__bvEvents")

    # ---------- Project-1 Owner reaching into Project 2 (DEF-PRJ) ----------
    own = login(new_context(b), "owner2@test")
    goto(own, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=11")
    O = out["owner_into_p2"]
    O["shifts_m11_cfg"] = own.evaluate("() => window.CalendarPageConfig")
    O["A_add_m11"] = api_post(own, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-19", "text": "BV2 owner1 into P2 A", "moleculeId": 11, "jobTypeId": None, "tabId": None})
    O["GetShiftsData_m11"] = jget(own, f"/Api/Calendar/GetShiftsData?moleculeId=11&startDate={START}&endDate=2026-11-21")
    O["B_on_p2_manager"] = api_post(own, "/Api/Calendar/QuickAddTextEntry", {"userId": 618, "date": "2026-11-19", "text": "BV2 owner1 into P2 B"})
    goto(own, f"/Calendar/Team?Start={START}&SelectedCompanyId=39")
    O["team_desk39"] = own.evaluate("() => ({url: location.pathname + location.search, rows: document.querySelectorAll('tbody tr[data-row-id]').length, empty: (document.querySelector('.cal-empty__title, .empty-state') || {}).textContent || null})")
    O["db"] = {"A": q("select Id, MoleculeId, Text, CompanyId from CalendarDayNotes where Text like 'BV2 owner1%'"),
               "B": q("select Id, UserId, CompanyId, Text from CalendarTextEntries where Text like 'BV2 owner1%'")}
    b.close()
report(out)
