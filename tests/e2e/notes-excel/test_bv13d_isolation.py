"""BV-13d: cross-Project isolation (QA-01), ported from ``evidence/round2/scripts/bv13d_isolation.py``.

Actor P2 = ``bv2.manager@test`` (Project 2, created through the admin UI by ``fixtures/make_second_tenant.py``), victim = Project 1
(molecule 1, desk 1, area 1, the subject employee). Sections: P2 views with Project-1 ids, P2 writes into Project 1, P2 reads of
Project-1 data, SignalR joins, the Project-1 Owner into Project 2 (the accepted DEF-PRJ rows) and cleanup.

API calls run from the Shifts page and listeners from /My, because Overview / On-Call / Chores call ``location.reload()`` on live
events (DEF-RLD) and would destroy the script context.

``--arg iso=`` selects the expectation:
* ``iso=fixed`` (DEFAULT, the target after P0-07 / P0-09): every Project-1 write and read from Project 2 is refused, nothing is created;
* ``iso=baseline``: today's behaviour on the e02fd55 build - the notes/chore writes, the four ``Get*Data`` reads, the views and the
  SignalR joins are isolated, but ``QuickAddOnDuty`` and ``AssignEmployee`` into Project 1 SUCCEED (the cross-tenant write the work fixes).
The Project-1 Owner rows (``owner1_into_p2``) are RECORDED, never asserted: they are the accepted limitation DEF-PRJ (RD-04).

Not in the default selection: ``run_e2e.py --tag security`` (or ``--only bv13d*``).
"""
import db
import legacy_switch
import scn
import ui
from fixtures import bv11_fixtures, make_second_tenant

NAME = "bv13d_isolation"
TAGS = ("security", "probe", "full")
DEFAULT = False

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

READ_JS = r"""async ([u, leakRe]) => { const r = await fetch(u, {credentials: 'same-origin', headers: {'X-Requested-With': 'XMLHttpRequest'}});
    const t = await r.text(); return {status: r.status, len: t.length, leak: new RegExp(leakRe).test(t)}; }"""

VIEW_JS = r"""(leakRe) => ({ url: location.pathname + location.search, cfg: window.CalendarPageConfig || null,
    rows: document.querySelectorAll('tbody tr[data-row-id]').length, leak: new RegExp(leakRe).test(document.body.innerText),
    empty: (document.querySelector('.cal-empty__title, .empty-state') || {}).textContent || null })"""


def _listener(page, groups):
    ui.goto(page, "/My")
    page.add_script_tag(url="/lib/signalr/signalr.min.js")
    return page.evaluate(HUB_JS, groups)


def run(ctx):
    """FX-6 (SH-03 review M5): the fixtures and probes seed day notes through the LEGACY endpoint, which answers 400 LEGACY_WRITE_DISABLED with the switch ON (the release seed): ``legacy_switch`` runs the spec with it OFF and puts it back."""
    with legacy_switch.switch_off(ctx):
        return _run(ctx)


def _run(ctx):
    mode = ctx.args.get("iso", "fixed")
    assert mode in ("fixed", "baseline"), f"--arg iso={mode!r}: use 'fixed' or 'baseline'"
    ids = scn.Ids()
    window = db.clean_window(weeks=2)
    start = window.d(0)
    tenant = make_second_tenant.ensure_second_tenant(ctx.browser)
    fixtures = bv11_fixtures.ensure_display_fixtures(ctx.browser, window, suffix="-iso")
    p2_user, p2_desk, p2_mol = tenant["managerId"], tenant["deskId"], tenant["moleculeId"]
    subj_name = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (ids.subject,)) or "alhut1"
    leak_re = f"QA-[ABC] fixture-iso|alhut1|{subj_name}"
    out = {"window": window.record(), "mode": mode, "secondTenant": {k: v for k, v in tenant.items() if k not in ("messages", "network")}}

    _, adm = ctx.login("moladmin_oren")
    ui.goto_actor_page(adm, f"?Start={start}&Mode=shift&Tab=0")
    p2ctx, p2 = make_second_tenant.login_manager(ctx.browser)
    ctx.track(p2ctx)

    # ---- 1) P2 asks for Project-1 views with Project-1 ids ----
    views = {}
    for name, path in (("shifts_m1", ids.shifts(start, "shift")),
                       ("team_desk1", f"/Calendar/Team?Start={start}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}"),
                       ("chores_m1", f"/Calendar/Chores?Start={start}&MoleculeId={ids.mol}"),
                       ("oncall_area1", f"/Calendar/OnCall?Start={start}&AreaId={ids.area}"),
                       ("overview_desk1", f"/Calendar/Overview?Start={start}&CompanyId={ids.desk}")):
        resp = ui.goto(p2, path, expect_ok=False)
        views[name] = {"http": resp.status if resp else None, **p2.evaluate(VIEW_JS, leak_re)}
    out["p2_views_with_p1_ids"] = views
    ctx.save("bv13d_views", views)

    # ---- 2) P2 writes into Project 1 ----
    ui.goto_actor_page(p2, f"?Start={start}")
    fa = db.scalar("SELECT Id FROM CalendarDayNotes WHERE Text = 'QA-A fixture-iso' ORDER BY Id DESC LIMIT 1")
    fb = db.scalar("SELECT Id FROM CalendarTextEntries WHERE Text = 'QA-B fixture-iso' AND EntryType = 0 ORDER BY Id DESC LIMIT 1")
    w = {
        "A_add_m1": scn.brief(ui.api_post(p2, "/Api/Calendar/QuickAddDayNote", {"date": window.d(4), "text": "QA-P2 cross-tenant A", "moleculeId": ids.mol, "jobTypeId": ids.jt, "tabId": None})),
        "A_delete_p1_fixture": scn.brief(ui.api_post(p2, "/Api/Calendar/DeleteDayNote", {"noteId": fa})),
        "B_on_p1_user": scn.brief(ui.api_post(p2, "/Api/Calendar/QuickAddTextEntry", {"userId": ids.subject, "date": window.d(4), "text": "QA-P2 cross-tenant B"})),
        "B_delete_p1_fixture": scn.brief(ui.api_post(p2, "/Api/Calendar/DeleteTextEntry", {"id": fb})),
        "C_on_p1_user": scn.brief(ui.api_post(p2, "/Calendar/Overview?handler=SaveNote", {"userId": ids.subject, "date": window.d(5), "note": "QA-P2 cross-tenant C"})),
        "chore_p1_user": scn.brief(ui.api_post(p2, "/Api/Calendar/QuickAddChore", {"date": window.d(6), "assigneeId": ids.subject, "title": "QA-P2 cross-tenant chore", "notes": None})),
        "onduty_p1_user": scn.brief(ui.api_post(p2, "/Api/Calendar/QuickAddOnDuty", {"date": window.d(8), "assigneeId": ids.subject, "onDutyType": 0})),
        "assign_p1_shift_user": scn.brief(ui.api_post(p2, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ids.st_afternoon, "date": window.d(10), "userId": ids.subject})),
    }
    w["db"] = {
        "A": db.q("SELECT Id, Text FROM CalendarDayNotes WHERE Text LIKE 'QA-P2%' OR Text = 'QA-A fixture-iso'"),
        "BC": db.q("SELECT Id, EntryType, Text FROM CalendarTextEntries WHERE Text LIKE 'QA-P2%' OR Text LIKE 'QA-% fixture-iso'"),
        "chore": db.q("SELECT Id, Title, CompanyId FROM Chores WHERE Title LIKE 'QA-P2%'"),
        "onduty_by_p2": db.q("SELECT Id, Date, UserId, CanceledAt FROM OnDuties WHERE CreatedBy = ?", (p2_user,)),
        "assign_by_p2": db.q("SELECT sa.Id, sa.UserId, si.CompanyId AS instCompany, si.WorkDate FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE si.CompanyId = ?", (p2_desk,)),
    }
    out["p2_writes_into_p1"] = w
    ctx.save("bv13d_writes", w)

    # ---- 3) P2 reads Project-1 data ----
    end = window.d(13)
    reads = {}
    for name, url in (("GetShiftsData_m1", f"/Api/Calendar/GetShiftsData?moleculeId={ids.mol}&jobTypeId={ids.jt}&startDate={start}&endDate={end}"),
                      ("GetOverviewData_desk1", f"/Api/Calendar/GetOverviewData?companyId={ids.desk}&startDate={start}&endDate={end}"),
                      ("GetChoresData_m1", f"/Api/Calendar/GetChoresData?moleculeId={ids.mol}&startDate={start}&endDate={end}"),
                      ("GetOnCallData_area1", f"/Api/Calendar/GetOnCallData?areaId={ids.area}&startDate={start}&endDate={end}")):
        reads[name] = p2.evaluate(READ_JS, [url, leak_re])
    out["p2_reads_of_p1"] = reads

    # ---- 4) SignalR: can P2 join Project-1 groups and receive their events? ----
    lp2_ctx, lp2 = make_second_tenant.login_manager(ctx.browser)
    ctx.track(lp2_ctx)
    _, lctl = ctx.login("kabar_tzafona")
    groups = [f"overview-{ids.desk}", f"shifts-{ids.mol}-{ids.jt}", f"shifts-{ids.mol}-0", f"chores-{ids.mol}", f"oncall-{ids.area}"]
    rt = {"p2_listener_state": _listener(lp2, groups + [f"overview-{p2_desk}"]), "p1_control_state": _listener(lctl, groups)}
    rt["p1_writes"] = {
        "C": scn.brief(ui.api_post(adm, "/Calendar/Overview?handler=SaveNote", {"userId": ids.subject, "date": window.d(7), "note": "QA-RT-C secret"})),
        "B": scn.brief(ui.api_post(adm, "/Api/Calendar/QuickAddTextEntry", {"userId": ids.subject, "date": window.d(7), "text": "QA-RT-B secret"})),
        "A": scn.brief(ui.api_post(adm, "/Api/Calendar/QuickAddDayNote", {"date": window.d(8), "text": "QA-RT-A secret", "moleculeId": ids.mol, "jobTypeId": ids.jt, "tabId": None})),
        "duty": scn.brief(ui.api_post(adm, "/Api/Calendar/QuickAddOnDuty", {"date": window.d(9), "assigneeId": ids.subject, "onDutyType": 0})),
    }
    # events on one connection arrive in order: once the control listener has the last note-type event, anything P2 was going to get is there
    sentinel_arrived = ui.observe(lctl, "() => window.__bvEvents.some(e => e.ev === 'DayNoteChanged')", ms=10000)
    ui.observe(lp2, "() => window.__bvEvents.some(e => e.ev !== 'joinError')", ms=2500)       # confirm the absence, bounded
    rt["control_received_sentinel"] = sentinel_arrived
    rt["p2_received"] = lp2.evaluate("() => window.__bvEvents")
    rt["p1_control_received"] = lctl.evaluate("() => window.__bvEvents.map(e => ({ ev: e.ev, hasText: /QA-RT-/.test(e.args) }))")
    out["realtime_cross_project"] = rt
    ctx.save("bv13d_realtime", rt)

    # ---- 5) Project-1 Owner into Project 2 (DEF-PRJ, recorded not asserted) ----
    _, own = ctx.login("owner2")
    ui.goto(own, f"/Calendar/Shifts?Start={start}&Mode=shift&MoleculeId={p2_mol}")
    o = {"shifts_m11_cfg": own.evaluate("() => window.CalendarPageConfig"),
         "A_add_m11": scn.brief(ui.api_post(own, "/Api/Calendar/QuickAddDayNote", {"date": window.d(4), "text": "QA-owner1 into P2 A", "moleculeId": p2_mol, "jobTypeId": None, "tabId": None})),
         "B_on_p2_manager": scn.brief(ui.api_post(own, "/Api/Calendar/QuickAddTextEntry", {"userId": p2_user, "date": window.d(4), "text": "QA-owner1 into P2 B"})),
         "onduty_p2_manager": scn.brief(ui.api_post(own, "/Api/Calendar/QuickAddOnDuty", {"date": window.d(4), "assigneeId": p2_user, "onDutyType": 0})),
         "GetShiftsData_m11": own.evaluate(READ_JS, [f"/Api/Calendar/GetShiftsData?moleculeId={p2_mol}&startDate={start}&endDate={end}", leak_re])}
    team_resp = ui.goto(own, f"/Calendar/Team?Start={start}&SelectedCompanyId={p2_desk}", expect_ok=False)
    o["team_desk39_http"] = team_resp.status if team_resp else None
    o["team_desk39"] = own.evaluate("() => ({url: location.pathname + location.search, rows: document.querySelectorAll('tbody tr[data-row-id]').length, empty: (document.querySelector('.cal-empty__title, .empty-state') || {}).textContent || null})")
    out["owner1_into_p2"] = o
    ctx.save("bv13d_owner", o)

    # ---- 6) cleanup: whatever the probes created is removed again, by the owning side first ----
    c = {"onduty": [], "assign": []}
    ui.goto_actor_page(adm, f"?Start={start}&Mode=shift&Tab=0")
    ui.goto_actor_page(p2, f"?Start={start}")
    _, own2 = ctx.login("owner2")
    ui.goto_actor_page(own2, f"?Start={start}&Mode=shift&MoleculeId={p2_mol}")
    duty_sql = "SELECT Id FROM OnDuties WHERE CanceledAt IS NULL AND Date BETWEEN ? AND ? AND UserId IN (?, ?)"
    duty_args = (window.d(0), window.d(13), ids.subject, p2_user)
    for r in db.q(duty_sql, duty_args):
        res = {"byP1Admin": scn.brief(ui.api_post(adm, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]}))["status"]}
        for who, page in (("byOwner1", own2), ("byP2Manager", p2)):
            if db.q("SELECT 1 FROM OnDuties WHERE Id = ? AND CanceledAt IS NULL", (r["Id"],)):
                res[who] = scn.brief(ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]}))["status"]
        c["onduty"].append(res)
    c["onduty_left"] = len(db.q(duty_sql, duty_args))
    for r in db.q("SELECT sa.Id FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE si.CompanyId = ? AND sa.UserId IS NOT NULL", (p2_desk,)):
        res = {"byP1Admin": scn.brief(ui.api_post(adm, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]}))["status"]}
        if db.q("SELECT 1 FROM ShiftAssignments WHERE Id = ? AND UserId IS NOT NULL", (r["Id"],)):
            res["byP2Manager"] = scn.brief(ui.api_post(p2, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]}))["status"]
        c["assign"].append(res)
    for r in db.q("SELECT sa.Id FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE si.ShiftTypeId = ? AND si.WorkDate = ? AND sa.UserId = ?",
                  (ids.st_afternoon, window.d(10), ids.subject)):
        c["assign"].append({"p1ShiftByP1Admin": scn.brief(ui.api_post(adm, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]}))["status"]})
    out["cleanup"] = c
    ctx.save("bv13d", out)

    # ------------------------------------------------------------------ assertions
    problems = []
    for name, v in views.items():
        if v["leak"]:
            problems.append(f"view {name}: Project-1 text leaked into the page")
        if v["http"] and v["http"] >= 500:
            problems.append(f"view {name}: HTTP {v['http']}")
    for name in ("A_add_m1", "A_delete_p1_fixture", "B_on_p1_user", "B_delete_p1_fixture", "chore_p1_user"):
        if w[name]["status"] not in (400, 403, 404):
            problems.append(f"write {name}: HTTP {w[name]['status']} (isolated writes must be refused)")
    if w["C_on_p1_user"]["status"] not in (400, 403, 404):
        problems.append(f"write C_on_p1_user: HTTP {w['C_on_p1_user']['status']}")
    if w["db"]["A"] and any(r["Text"].startswith("QA-P2") for r in w["db"]["A"]):
        problems.append("a Project-2 day note exists in Project 1")
    if any(r["Text"].startswith("QA-P2") for r in w["db"]["BC"]):
        problems.append("a Project-2 note exists in Project 1")
    if w["db"]["chore"]:
        problems.append("a Project-2 chore exists in Project 1")
    for name, v in reads.items():
        if v["status"] not in (400, 403, 404) or v["leak"]:
            problems.append(f"read {name}: HTTP {v['status']} leak={v['leak']}")
    if rt["p2_received"] and any(e["ev"] != "joinError" for e in rt["p2_received"]):
        problems.append(f"the Project-2 listener received Project-1 events: {[e['ev'] for e in rt['p2_received']]}")
    if not rt["control_received_sentinel"]:
        problems.append("the Project-1 control listener never received the DayNoteChanged sentinel - the realtime probe proves nothing")
    cross = {"onduty": w["onduty_p1_user"]["status"], "assign": w["assign_p1_shift_user"]["status"]}
    if mode == "fixed":
        for k, st in cross.items():
            if st not in (400, 403, 404):
                problems.append(f"cross-tenant {k} write: HTTP {st} (must be refused after P0-07 / P0-09)")
        if w["db"]["onduty_by_p2"] or w["db"]["assign_by_p2"]:
            problems.append("cross-tenant rows exist after the refused writes")
    else:
        for k, st in cross.items():
            if st != 200:
                problems.append(f"baseline expectation: cross-tenant {k} write succeeds today, got HTTP {st}")
    assert not problems, "isolation probe: " + "; ".join(problems)
    return {"mode": mode, "crossTenantWrites": cross, "owner1IntoP2": {k: v.get("status") for k, v in o.items() if isinstance(v, dict) and "status" in v}}
