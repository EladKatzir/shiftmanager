"""BV-06: structured-event behaviour the redesign must project, plus B2 and assignment side effects.
Isolated instance only. Records created here are disposable (BV-) and cleaned where a supported path exists."""
import json as _j
from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context, q, NetLog
from bv_ui import click_cell_body, qe_on, qe_off, dropdown_items, api_post, cell_selector, reveal_row

START = "2026-11-08"   # next clean week
U = 74
out = {"steps": []}


def step(name, **kw):
    kw["step"] = name
    out["steps"].append(kw)


def badges(page, row, date):
    reveal_row(page, row)
    return page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector(row, date)}'); if (!c) return 'NO-CELL';
        return {{ vacation: !!c.querySelector('.excel-calendar__badge--vacation'),
                 dayAt: (c.querySelector('.excel-calendar__badge--dayat') || {{}}).textContent || null,
                 chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({{ name: (a.querySelector('.excel-calendar__assignment-name')||a).textContent.trim().slice(0,40), home: a.dataset.isHome, src: a.dataset.sourceRequestId, id: a.dataset.assignmentId }})) }}; }}""")


with sync_playwright() as p:
    browser = p.chromium.launch(headless=True)
    ctx = new_context(browser)
    page = login(ctx, "moladmin.oren@test")
    net = NetLog(page, "moladmin")

    # ---------- 1) Assignment write-path side effects (By Shift) ----------
    try:
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        inst0 = q("select count(*) n from ShiftInstances where ShiftTypeId=1 and WorkDate='2026-11-09'")[0]["n"]
        # A warning-producing attempt that the user then cancels (no override token sent): user 23 (job-type/eligibility warnings expected).
        r1 = api_post(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": 1, "date": "2026-11-09", "userId": 23})
        inst1 = q("select Id, StaffingRequired, CompanyId from ShiftInstances where ShiftTypeId=1 and WorkDate='2026-11-09'")
        asg1 = q("select count(*) n from ShiftAssignments a join ShiftInstances i on i.Id=a.ShiftInstanceId where i.ShiftTypeId=1 and i.WorkDate='2026-11-09'")[0]["n"]
        step("assign.cancelled_attempt", instancesBefore=inst0, resp=r1, instancesAfter=inst1, assignmentsAfter=asg1)
        # Real assignment (user 74) through the same endpoint the sheet/Quick Entry use, override if asked.
        body = {"shiftTypeId": 1, "date": "2026-11-09", "userId": U}
        r2 = api_post(page, "/Calendar/Table?handler=AssignEmployee", body)
        if '"requiresOverride":true' in (r2.get("body") or "").replace(" ", ""):
            body["overrideToken"] = _j.loads(r2["body"]).get("overrideToken")
            r2 = {"first": r2, "withOverride": api_post(page, "/Calendar/Table?handler=AssignEmployee", body)}
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        chip = page.evaluate(f"""() => {{ const c = document.querySelector('{cell_selector("shift-1", "2026-11-09")}');
            return c ? Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({{ id: a.dataset.assignmentId, user: a.dataset.userId }})) : null; }}""")
        step("assign.real", resp=r2, chips=chip)
        # Remove through the chip × (two clicks within 3 s), the normal UI path.
        aid = chip[0]["id"] if chip else None
        if aid:
            btn = page.locator(f'{cell_selector("shift-1", "2026-11-09")} .excel-calendar__remove-btn[data-assignment-id="{aid}"]')
            net.clear()
            btn.dispatch_event("click")
            page.wait_for_timeout(400)
            btn.dispatch_event("click")
            page.wait_for_timeout(2000)
            step("assign.remove_via_chip_x", posts=[(e["method"], e["url"], e.get("status"), e.get("body")) for e in net.dump() if "Telemetry" not in e["url"]],
                 instancesAfter=q("select Id, StaffingRequired from ShiftInstances where ShiftTypeId=1 and WorkDate='2026-11-09'"),
                 assignmentsAfter=q("select a.Id, a.UserId from ShiftAssignments a join ShiftInstances i on i.Id=a.ShiftInstanceId where i.ShiftTypeId=1 and i.WorkDate='2026-11-09'"))
    except Exception as ex:
        step("SECTION-FAILED", section="assign", error=str(ex)[:600])

    # ---------- 2) Day at X via Quick Entry on a person row (By Person) ----------
    try:
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
        qe_on(page)
        click_cell_body(page, f"user-{U}", "2026-11-10")
        page.wait_for_selector(".quick-entry-input", timeout=5000)
        page.keyboard.type("day at BV-beach")
        page.wait_for_timeout(500)
        items = dropdown_items(page)
        with page.expect_response(lambda r: "QuickAddTimeOff" in r.url) as ri:
            page.keyboard.press("Enter")
        page.wait_for_timeout(2000)
        tor = q("select Id, UserId, StartDate, EndDate, Type, Status, Label, Reason, CompanyId, ApproverId from TimeOffRequests where UserId=? and StartDate='2026-11-10'", (U,))
        step("dayat.create", items=items, status=ri.value.status, body=ri.value.text()[:300], db=tor, byPerson=badges(page, f"user-{U}", "2026-11-10"))
        goto(page, f"/Calendar/Overview?Start={START}")
        step("dayat.overview", cell=badges(page, f"user-{U}", "2026-11-10"))
        goto(page, f"/Calendar/Chores?Start={START}")
        step("dayat.chores", cell=badges(page, f"user-{U}", "2026-11-10"))
        goto(page, f"/Calendar/Team?Start={START}&SelectedCompanyId=1&SelectedJobTypeId=1")
        step("dayat.team_own_desk", cell=badges(page, f"user-{U}", "2026-11-10"))
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        step("dayat.byshift_no_row_expected", headerOrCells=page.evaluate("() => document.querySelectorAll('.excel-calendar__badge--dayat').length"))
    except Exception as ex:
        step("SECTION-FAILED", section="dayat", error=str(ex)[:600])

    # ---------- 3) Vacation via Quick Entry (materialised HOME/After) + B2 repro A (calendar cancel) ----------
    try:
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
        qe_on(page)
        click_cell_body(page, f"user-{U}", "2026-11-11")
        page.wait_for_selector(".quick-entry-input", timeout=5000)
        page.keyboard.type("vacation")
        page.wait_for_timeout(500)
        with page.expect_response(lambda r: "QuickAddTimeOff" in r.url) as ri:
            page.keyboard.press("Enter")
        page.wait_for_timeout(2500)
        vac = q("select Id, StartDate, EndDate, Type, Status, Reason from TimeOffRequests where UserId=? and StartDate='2026-11-11'", (U,))
        mats = q("select a.Id, i.WorkDate, st.Key, a.SourceTimeOffRequestId from ShiftAssignments a join ShiftInstances i on i.Id=a.ShiftInstanceId join ShiftTypes st on st.Id=i.ShiftTypeId where a.UserId=? and i.WorkDate between '2026-11-11' and '2026-11-12'", (U,))
        step("vacation.create", status=ri.value.status, db=vac, materialised=mats, d11=badges(page, f"user-{U}", "2026-11-11"), d12=badges(page, f"user-{U}", "2026-11-12"))
        shot(page, "bv06_vacation_byperson")
        # B2 repro A: click the HOME chip × twice → dialog → "Cancel entire request"
        reveal_row(page, f"user-{U}")
        home_btn = page.locator(f'{cell_selector(f"user-{U}", "2026-11-11")} .excel-calendar__assignment[data-is-home="1"] .excel-calendar__remove-btn').first
        net.clear()
        if home_btn.count():
            home_btn.dispatch_event("click"); page.wait_for_timeout(400); home_btn.dispatch_event("click"); page.wait_for_timeout(1500)
            dlg = page.locator(".cancel-or-shorten-dialog")
            dialog_text = dlg.inner_text()[:600] if dlg.count() else None
            cancel_btn = dlg.locator("button").filter(has_text="Cancel entire request")
            if cancel_btn.count():
                cancel_btn.first.click()
                page.wait_for_timeout(2000)
            fb = page.evaluate("() => { const m = document.querySelector('.feedback-modal, .feedback-modal__message, [class*=feedback]'); return m ? m.innerText.slice(0,300) : null; }")
            step("B2.repro_A_calendar_cancel", dialogText=dialog_text, posts=[(e["method"], e["url"], e.get("status"), (e.get("body") or "")[:200]) for e in net.dump() if "Telemetry" not in e["url"]],
                 feedback=fb, requestAfter=q("select Id, Status from TimeOffRequests where UserId=? and StartDate='2026-11-11'", (U,)))
            shot(page, "bv06_B2_repro_A")
            page.keyboard.press("Escape")
        else:
            step("B2.repro_A_calendar_cancel", error="no HOME chip remove button found", cell=badges(page, f"user-{U}", "2026-11-11"))
    except Exception as ex:
        step("SECTION-FAILED", section="vacation", error=str(ex)[:600])

    # ---------- 4) B2 repro B: delete the approved vacation from /Requests (Approved tab) ----------
    try:
        vac = q("select Id from TimeOffRequests where UserId=? and StartDate='2026-11-11' and Status=1", (U,))
        if vac:
            goto(page, "/Requests")
            form = page.locator(f'form:has(input[name="id"][value="{vac[0]["Id"]}"])')
            found = form.count()
            if found:
                # Submit the real form natively (its data-confirm-modal interceptor is a UI confirmation step).
                with page.expect_navigation(wait_until="domcontentloaded"):
                    form.first.evaluate("f => f.submit()")
                page.wait_for_load_state("networkidle")
            step("B2.repro_B_requests_delete", formFound=found,
                 requestAfter=q("select Id, Status from TimeOffRequests where Id=?", (vac[0]["Id"],)),
                 orphanShifts=q("select a.Id, i.WorkDate, st.Key, a.SourceTimeOffRequestId from ShiftAssignments a join ShiftInstances i on i.Id=a.ShiftInstanceId join ShiftTypes st on st.Id=i.ShiftTypeId where a.UserId=? and i.WorkDate between '2026-11-11' and '2026-11-12'", (U,)))
            # Cleanup orphans via the calendar chip × (normal UI path).
            goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
            reveal_row(page, f"user-{U}")
            for d in ("2026-11-11", "2026-11-12"):
                for b in page.locator(f'{cell_selector(f"user-{U}", d)} .excel-calendar__remove-btn').all():
                    b.dispatch_event("click"); page.wait_for_timeout(300); b.dispatch_event("click"); page.wait_for_timeout(1500)
            step("B2.cleanup", remaining=q("select a.Id, i.WorkDate from ShiftAssignments a join ShiftInstances i on i.Id=a.ShiftInstanceId where a.UserId=? and i.WorkDate between '2026-11-11' and '2026-11-12'", (U,)))
    except Exception as ex:
        step("SECTION-FAILED", section="B2B", error=str(ex)[:600])

    # ---------- 5) Pending request is not shown as approved leave ----------
    try:
        c74 = new_context(browser)
        p74 = login(c74, "alhut1.tzafona@test")
        goto(p74, "/My/Requests")
        p74.select_option("#tof-type", index=0)
        p74.fill("#tof-start", "2026-11-13")
        p74.fill("#tof-end", "2026-11-13")
        p74.fill("#tof-reason", "BV pending")
        with p74.expect_navigation(wait_until="domcontentloaded"):
            p74.locator('form[action*="handler=TimeOff"]').first.evaluate("f => f.submit()")
        p74.wait_for_load_state("networkidle")
        step("pending.create_via_my_requests_form", typeOptions=p74.evaluate("() => Array.from(document.querySelectorAll('#tof-type option')).map(o => o.value + ':' + o.textContent.trim())"),
             db=q("select Id, Status, Type, Reason, CompanyId, LeaveGroupId from TimeOffRequests where UserId=? and StartDate='2026-11-13'", (U,)))
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
        step("pending.byperson", cell=badges(page, f"user-{U}", "2026-11-13"))
        goto(page, f"/Calendar/Overview?Start={START}")
        step("pending.overview", cell=badges(page, f"user-{U}", "2026-11-13"))
        c74.close()
    except Exception as ex:
        step("SECTION-FAILED", section="pending", error=str(ex)[:600])

    # ---------- 6) Cross-desk Team view (company-2 BR director looking at company 1) ----------
    try:
        ck = new_context(browser)
        pk = login(ck, "kabar.hir@test")
        goto(pk, f"/Calendar/Team?Start={START}&SelectedCompanyId=1&SelectedJobTypeId=1")
        step("team.cross_desk_dayat", cell=badges(pk, f"user-{U}", "2026-11-10"))
        ck.close()
    except Exception as ex:
        step("SECTION-FAILED", section="team-cross-desk", error=str(ex)[:600])

    report(out)
    browser.close()
