"""BV-12 / DEF-AES probe (ported ``bv12_aes_probe.py``): ``AssignEmployee`` authorizes AssignShifts against the CALLER's desk, not
the target shift's molecule scope. A molecule-1 admin assigns a molecule-2 employee into a molecule-2 shift type.

Two expectations, selected with ``--arg aes=``:

* ``aes=fixed`` (DEFAULT, the target after P0-09): HTTP 403, no assignment row, no new shift instance. (The Draft Mode path of
  DEF-AES is covered by P0-09's own tests.)
* ``aes=baseline``: asserts TODAY's behaviour so the probe itself is proven on the e02fd55 build - HTTP 200, one assignment
  row, the new instance stamped with the CALLER's desk, the owning molecule-2 admin locked out (403) and the caller able to clear it.

Both modes clean up (the legitimate molecule-2 admin first, then the molecule-1 admin, then a labelled fixture DELETE).
Dates are offsets of the run's clean window. Not in the default selection: ``run_e2e.py --tag security`` (or ``--only bv12*``).
"""
import db
import scn
import ui

NAME = "bv12_aes_probe"
TAGS = ("security", "probe", "full")
DEFAULT = False


def _assignments(st, day):
    return db.q("SELECT sa.Id, sa.UserId, si.Id AS inst, si.CompanyId AS instCompany, si.ShiftTypeId, si.WorkDate "
                "FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE si.ShiftTypeId = ? AND si.WorkDate = ?", (st, day))


def run(ctx):
    mode = ctx.args.get("aes", "fixed")
    assert mode in ("fixed", "baseline"), f"--arg aes={mode!r}: use 'fixed' or 'baseline'"
    ids = scn.Ids()
    window = db.clean_window(weeks=2)
    day = window.d(1)
    st, user = ids.st_m2_morning, ids.other_molecule_user
    out = {"mode": mode, "window": window.record(), "shiftType": st, "assignee": user}

    _, oren = ctx.login("moladmin_oren")
    ui.goto_actor_page(oren, f"?Start={window.d(0)}&Mode=shift&Tab=0")
    out["oren_grants"] = db.q("SELECT t.Key, g.MoleculeId, g.CompanyId FROM Grants g JOIN GrantTypes t ON t.Id = g.GrantTypeId WHERE g.UserId = ? AND t.Key IN ('AssignShifts', 'AdminAccess')",
                              (db.user_id("moladmin_oren"),))
    before_rows = _assignments(st, day)
    before_instances = db.count("ShiftInstances", "ShiftTypeId = ? AND WorkDate = ?", (st, day))
    r = ui.api_post(oren, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": day, "userId": user})
    out["oren_assign_m2"] = scn.brief(r)
    if scn.needs_override(r):
        out["oren_assign_m2_override"] = scn.brief(ui.api_post(oren, "/Calendar/Table?handler=AssignEmployee",
                                                               {"shiftTypeId": st, "date": day, "userId": user, "overrideToken": r["json"]["overrideToken"]}))
    after = _assignments(st, day)
    created = [a for a in after if a["UserId"] == user]
    out["created"] = created
    out["instancesCreated"] = db.count("ShiftInstances", "ShiftTypeId = ? AND WorkDate = ?", (st, day)) - before_instances

    # the molecule-1 admin's own UI never offers molecule 2: exploiting this needs a crafted request
    ui.goto(oren, f"/Calendar/Shifts?Start={window.d(0)}&Mode=shift&MoleculeId={ids.mol2}&JobTypeId={ids.jt}")
    out["oren_ui_m2_config"] = oren.evaluate("() => window.CalendarPageConfig")
    ui.goto_actor_page(oren, f"?Start={window.d(0)}&Mode=shift&Tab=0")

    _, ella = ctx.login("moladmin_ella")
    ui.goto(ella, f"/Calendar/Shifts?Start={window.d(0)}&Mode=shift&MoleculeId={ids.mol2}&JobTypeId={ids.jt}")
    out["ella_cell"] = ella.evaluate("""([row, d]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + d + '"]');
        return c ? c.textContent.replace(/\\s+/g, ' ').trim() : 'NO-CELL'; }""", [ids.row_shift(st), day])
    ui.shot(ella, "bv12_AES_ella_sees_cross_molecule_assignment")

    cleanup = []
    for who, page in (("molecule-2 admin", ella), ("molecule-1 admin", oren)):
        for a in _assignments(st, day):
            if a["UserId"] == user:
                cleanup.append({"who": who, **scn.brief(ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": a["Id"]}))})
    leftovers = [a for a in _assignments(st, day) if a["UserId"] == user]
    if leftovers:
        label = db.qa_label("aes-cleanup")
        for a in leftovers:
            db.fixture_write("DELETE FROM ShiftAssignments WHERE Id = ?", (a["Id"],), label=label)
        out["fixtureCleanup"] = len(leftovers)
    out["cleanup"] = cleanup
    out["finalRows"] = [a for a in _assignments(st, day) if a["UserId"] == user]
    ctx.save("aes", out)

    if mode == "fixed":
        assert out["oren_assign_m2"]["status"] == 403, f"DEF-AES still open: molecule-1 admin got HTTP {out['oren_assign_m2']['status']} assigning into molecule 2"
        assert not created, f"an assignment row was created despite the refusal: {created}"
        assert out["instancesCreated"] == 0, "a shift instance was created by a refused request"
    else:
        assert out["oren_assign_m2"]["status"] == 200 and created, f"baseline expectation: the cross-molecule assignment succeeds today; got {out['oren_assign_m2']}"
        assert created[0]["instCompany"] == ids.desk, f"baseline expectation: the instance carries the CALLER's desk {ids.desk}, got {created[0]['instCompany']}"
        who403 = [c for c in cleanup if c["who"] == "molecule-2 admin"]
        assert who403 and who403[0]["status"] == 403, f"baseline expectation: the owning admin is locked out (403), got {who403}"
        assert any(c["who"] == "molecule-1 admin" and c["status"] == 200 for c in cleanup), "baseline expectation: the caller can clear it"
    assert not out["finalRows"], f"cleanup left rows: {out['finalRows']}"
    return {"mode": mode, "assignStatus": out["oren_assign_m2"]["status"], "created": len(created), "cleanup": [c["who"] + ":" + str(c["status"]) for c in cleanup]}
