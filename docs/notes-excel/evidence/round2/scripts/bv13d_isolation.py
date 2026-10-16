"""BV-13d: cross-Project isolation (QA-01), saved after every section. Actor P2 = bv2.manager@test (Project 2,
desk 39, molecule 11, area 2). Victim = Project 1 (molecule 1, desk 1, area 1, user 74). ISOLATED instance only.
API calls run from the Shifts page (in-place refresh) and listeners from /My, because Overview/On-Call/Chores
call location.reload() on live events (DEF-RLD) and would destroy the script context."""
import json
import os
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
OUTF = os.path.join(SCRATCH, "round2", "bv13d.json")
out = {}


def save():
    with open(OUTF, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=1, default=str)


def sec(name, fn):
    try:
        out[name] = fn()
    except Exception as e:
        out[name] = {"error": repr(e)[:500]}
    save()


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

READ_JS = r"""async (u) => { const r = await fetch(u, {credentials: 'same-origin', headers: {'X-Requested-With': 'XMLHttpRequest'}});
    const t = await r.text(); return {status: r.status, len: t.length, head: t.slice(0, 240), leak: /BV2-[ABC] fixture|alhut1|74/.test(t)}; }"""


def listener(ctx_page, groups):
    goto(ctx_page, "/My")
    ctx_page.add_script_tag(url="/lib/signalr/signalr.min.js")
    return ctx_page.evaluate(HUB_JS, groups)


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    adm = login(new_context(b), "moladmin.oren@test")
    goto(adm, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    p2 = login(new_context(b), "bv2.manager@test", os.environ["SM_BV2_PWD"])

    def views():
        res = {}
        for name, path in [("shifts_m1", f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0"),
                           ("team_desk1", f"/Calendar/Team?Start={START}&SelectedCompanyId=1&SelectedJobTypeId=1"),
                           ("chores_m1", f"/Calendar/Chores?Start={START}&MoleculeId=1"),
                           ("oncall_area1", f"/Calendar/OnCall?Start={START}&AreaId=1"),
                           ("overview_desk1", f"/Calendar/Overview?Start={START}&CompanyId=1")]:
            goto(p2, path)
            res[name] = p2.evaluate("""() => ({ url: location.pathname + location.search, cfg: window.CalendarPageConfig || null,
                rows: document.querySelectorAll('tbody tr[data-row-id]').length, leak: /BV2-[ABC] fixture|alhut1|יובל/.test(document.body.innerText),
                empty: (document.querySelector('.cal-empty__title, .empty-state') || {}).textContent || null })""")
        return res
    sec("p2_views_with_p1_ids", views)

    goto(p2, f"/Calendar/Shifts?Start={START}")

    def writes():
        fa = q("select Id from CalendarDayNotes where Text='BV2-A fixture'")[0]["Id"]
        fb = q("select Id from CalendarTextEntries where Text='BV2-B fixture'")[0]["Id"]
        w = {
            "A_add_m1": api_post(p2, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-19", "text": "BV2 P2 cross-tenant A", "moleculeId": 1, "jobTypeId": 1, "tabId": None}),
            "A_delete_p1_fixture": api_post(p2, "/Api/Calendar/DeleteDayNote", {"noteId": fa}),
            "B_on_p1_user74": api_post(p2, "/Api/Calendar/QuickAddTextEntry", {"userId": 74, "date": "2026-11-19", "text": "BV2 P2 cross-tenant B"}),
            "B_delete_p1_fixture": api_post(p2, "/Api/Calendar/DeleteTextEntry", {"id": fb}),
            "C_on_p1_user74": api_post(p2, "/Calendar/Overview?handler=SaveNote", {"userId": 74, "date": "2026-11-20", "note": "BV2 P2 cross-tenant C"}),
            "chore_p1_user74": api_post(p2, "/Api/Calendar/QuickAddChore", {"date": "2026-11-21", "assigneeId": 74, "title": "BV2 P2 cross-tenant chore", "notes": None}),
            "onduty_p1_user74": api_post(p2, "/Api/Calendar/QuickAddOnDuty", {"date": "2026-11-23", "assigneeId": 74, "onDutyType": 0}),
            "assign_p1_shift_user74": api_post(p2, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": 2, "date": "2026-11-26", "userId": 74}),
        }
        w["db"] = {
            "A": q("select Id, Text from CalendarDayNotes where Text like 'BV2 P2%' or Text='BV2-A fixture'"),
            "BC": q("select Id, EntryType, Text from CalendarTextEntries where Text like 'BV2 P2%' or Text like 'BV2-% fixture'"),
            "chore": q("select Id, Title, CompanyId, CreatedBy from Chores where Title like 'BV2 P2%'"),
            "onduty_by_p2": q("select Id, Date, UserId, CreatedBy, CanceledAt from OnDuties where CreatedBy=618"),
            "assign_by_p2": q("select sa.Id, sa.UserId, si.Id inst, si.ShiftTypeId st, si.CompanyId instCompany, si.WorkDate from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.CompanyId=39 or (si.ShiftTypeId=2 and si.WorkDate='2026-11-26')"),
        }
        return w
    sec("p2_writes_into_p1", writes)

    def reads():
        return {
            "GetShiftsData_m1": p2.evaluate(READ_JS, f"/Api/Calendar/GetShiftsData?moleculeId=1&jobTypeId=1&startDate={START}&endDate=2026-11-21"),
            "GetOverviewData_desk1": p2.evaluate(READ_JS, f"/Api/Calendar/GetOverviewData?companyId=1&startDate={START}&endDate=2026-11-21"),
            "GetChoresData_m1": p2.evaluate(READ_JS, f"/Api/Calendar/GetChoresData?moleculeId=1&startDate={START}&endDate=2026-11-21"),
            "GetOnCallData_area1": p2.evaluate(READ_JS, f"/Api/Calendar/GetOnCallData?areaId=1&startDate={START}&endDate=2026-11-21"),
        }
    sec("p2_reads_of_p1", reads)

    def realtime():
        lp2 = login(new_context(b), "bv2.manager@test", os.environ["SM_BV2_PWD"])
        lctl = login(new_context(b), "kabar.tzafona@test")
        r = {"p2_listener": listener(lp2, ["overview-1", "shifts-1-1", "shifts-1-0", "chores-1", "oncall-1", "overview-39"]),
             "p1_control_listener": listener(lctl, ["overview-1", "shifts-1-1", "shifts-1-0", "chores-1", "oncall-1"])}
        r["p1_writes"] = {
            "C": api_post(adm, "/Calendar/Overview?handler=SaveNote", {"userId": 74, "date": "2026-11-18", "note": "BV2 realtime C2 secret"}),
            "B": api_post(adm, "/Api/Calendar/QuickAddTextEntry", {"userId": 74, "date": "2026-11-17", "text": "BV2 realtime B2 secret"}),
            "A": api_post(adm, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-18", "text": "BV2 realtime A secret", "moleculeId": 1, "jobTypeId": 1, "tabId": None}),
            "duty": api_post(adm, "/Api/Calendar/QuickAddOnDuty", {"date": "2026-11-20", "assigneeId": 74, "onDutyType": 0}),
        }
        adm.wait_for_timeout(3500)
        r["p2_received"] = lp2.evaluate("() => window.__bvEvents")
        r["p1_control_received"] = lctl.evaluate("() => window.__bvEvents")
        return r
    sec("realtime_cross_project", realtime)

    def owner_into_p2():
        own = login(new_context(b), "owner2@test")
        goto(own, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=11")
        o = {"shifts_m11_cfg": own.evaluate("() => window.CalendarPageConfig"),
             "A_add_m11": api_post(own, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-19", "text": "BV2 owner1 into P2 A", "moleculeId": 11, "jobTypeId": None, "tabId": None}),
             "B_on_p2_manager": api_post(own, "/Api/Calendar/QuickAddTextEntry", {"userId": 618, "date": "2026-11-19", "text": "BV2 owner1 into P2 B"}),
             "onduty_p2_manager": api_post(own, "/Api/Calendar/QuickAddOnDuty", {"date": "2026-11-19", "assigneeId": 618, "onDutyType": 0}),
             "GetShiftsData_m11": own.evaluate(READ_JS, f"/Api/Calendar/GetShiftsData?moleculeId=11&startDate={START}&endDate=2026-11-21")}
        goto(own, f"/Calendar/Team?Start={START}&SelectedCompanyId=39")
        o["team_desk39"] = own.evaluate("() => ({url: location.pathname + location.search, rows: document.querySelectorAll('tbody tr[data-row-id]').length, empty: (document.querySelector('.cal-empty__title, .empty-state') || {}).textContent || null})")
        o["db"] = {"A": q("select Id, MoleculeId, Text, CompanyId from CalendarDayNotes where Text like 'BV2 owner1%'"),
                   "B": q("select Id, UserId, CompanyId, Text from CalendarTextEntries where Text like 'BV2 owner1%'"),
                   "duty": q("select Id, UserId, Date, CreatedBy, CanceledAt from OnDuties where UserId=618")}
        return o
    sec("owner1_into_p2", owner_into_p2)

    def cleanup():
        c = {"onduty": [], "assign": []}
        goto(adm, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        for r in q("select Id from OnDuties where CreatedBy=618 and CanceledAt is null"):
            c["onduty"].append({"id": r["Id"], "byP1Admin": api_post(adm, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]})})
        for r in q("select sa.Id from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.CompanyId=39 and sa.UserId is not null"):
            res = {"id": r["Id"], "byP1Admin": api_post(adm, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]})}
            if q("select 1 from ShiftAssignments where Id=? and UserId is not null", (r["Id"],)):
                goto(p2, f"/Calendar/Shifts?Start={START}")
                res["byP2Manager"] = api_post(p2, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]})
            c["assign"].append(res)
        c["left"] = {"onduty": q("select Id, CanceledAt from OnDuties where CreatedBy=618"),
                     "assign": q("select sa.Id, sa.UserId, si.CompanyId from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.CompanyId=39")}
        return c
    sec("cleanup", cleanup)
    b.close()
print("saved", OUTF)
