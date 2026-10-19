"""BV-11 persona capability matrix (ported from ``evidence/round2/scripts/bv11_persona.py``), relative dates.

For one persona: what each of the six calendar views offers (grid, read-only flag, ``+`` buttons, Quick Entry, draft button,
header day-note delete ``x``, text-entry ``x``, note box on Chores, Overview double-click modal ...) plus server-side probes:

    A_create_header_note, A_delete_others, B_on_colleague, B_on_own_row, C_on_colleague,
    onduty_assign, chore_assign, shift_assign, shift_assign_other_molecule   (last one = DEF-AES / P0-09, RD-03/RD-11)

Every probe cleans up after itself (through the molecule admin or, when the app refuses, a labelled ``fixture_write``).
The result is the payload of ``personas_e02fd55.json`` (normalized by ``baselines.normalize`` before it is stored).

Dates are offsets of the run's clean window (``common.Window``): the matrix week is week ``a``; probes use days +4..+7.
"""
import baselines
import common
import db
import scn
import ui
from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

# Personas of the matrix, in the order of the research summary (+ the admin baseline and the DepartmentLead of RD-11)
MATRIX_PERSONAS = [
    "moladmin_oren", "areaadmin", "assigner_oren", "dir_alhut", "emp_tz_text", "group1", "mgr_alhut_tz", "mil1",
    "nogrants", "trainee_alhut", "deptlead_tz",
]

NOTEBOX_JS = r"""() => { const t = Array.from(document.querySelectorAll('textarea, input[type=text]')).find(e => e.offsetParent && /note|הערה/i.test(e.placeholder || ''));
    return t ? {placeholder: t.placeholder, maxlength: t.maxLength} : null; }"""

NEGATIVE_WAIT_MS = 2000   # upper bound for "nothing opens" observations (a condition wait with a deadline, not a sleep)


def _err(ex):
    """Deterministic one-line description of a caught exception (class + first line, ids/numbers kept short)."""
    return f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:120]}"


def _section(bucket, name, fn):
    try:
        bucket[name] = fn()
    except (RuntimeError, AssertionError, PlaywrightError, PlaywrightTimeout, ValueError, KeyError, TypeError) as ex:
        bucket[name] = {baselines.HARNESS_ERROR_KEY: _err(ex)}      # a harness step failed: the capture / test refuses a payload with this marker


def _wait_visible(page, selector, ms=NEGATIVE_WAIT_MS):
    """True when ``selector`` becomes visible within ``ms`` (bounded condition wait)."""
    try:
        page.wait_for_selector(selector, state="visible", timeout=ms)
        return True
    except PlaywrightTimeout:
        return False


def _clear_shift_assignments(adm, ella, where, params, fixture_label):
    """Remove the assignments matched by ``where`` the way the app allows; falls back to a labelled DELETE. -> report dict."""
    sql = ("SELECT sa.Id AS Id FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE " + where)
    report = {"cleared_by": []}
    for who, page in (("molecule-1 admin", adm), ("molecule-2 admin", ella)):
        for row in db.q(sql, params):
            r = ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": row["Id"]})
            report["cleared_by"].append({"who": who, "status": r["status"]})
    left = db.q(sql, params)
    if left:
        for row in left:
            db.fixture_write("DELETE FROM ShiftAssignments WHERE Id = ?", (row["Id"],), label=fixture_label)
        report["fixture_cleanup"] = len(left)
    return report


def run_persona(browser, adm, ella, alias, ids, window):
    """Capture the matrix row of ``alias``. ``adm`` / ``ella`` are logged-in PAGES of the molecule-1 / molecule-2 admins,
    parked on the Shifts calendar (reload-free)."""
    email = common.persona_email(alias)
    tag = alias
    me = db.q("SELECT Id, CompanyId, Role, RoleTemplateId FROM Users WHERE lower(Email) = lower(?)", (email,))[0]
    # RoleTemplateId is left out on purpose: the FIRST login of some personas assigns their template (nogrants: NULL -> Employee), so the
    # field depends on whether the persona has logged in before - the persona regression diff is meant for a fresh copy, but this keeps
    # it from failing on a reused one for a reason that has nothing to do with the app's behaviour.
    user = {k: v for k, v in me.items() if k != "RoleTemplateId"}
    if db.is_new_row("Users", user["Id"]):      # created by a fixture in this run (the DepartmentLead): its id depends on the order of creation
        user["Id"] = "<new>"
    out = {"persona": email, "user": user, "views": {}, "probes": {}}
    start = window.d(0)
    subj = ids.subject
    cal = lambda mode: ids.shifts(start, mode)  # noqa: E731

    ctx = ui.new_context(browser)
    try:
        try:
            page = ui.login(ctx, alias)
        except RuntimeError as ex:
            out[baselines.HARNESS_ERROR_KEY] = "login failed: " + _err(ex)
            return out
        out["landing"] = ui.path_of(page.url)

        # ---------------- views ----------------
        def v_byshift():
            ui.goto(page, cal("shift"))
            g = scn.grid_info(page)
            g["headerNotes_d1"] = scn.header_notes(page, window.d(1))
            return g

        def v_byperson():
            ui.goto(page, cal("user"))
            g = scn.grid_info(page)
            g["subject_d1"] = scn.cell_info(page, ids.row_user(subj), window.d(1))
            g["subject_d2"] = scn.cell_info(page, ids.row_user(subj), window.d(2))
            g["ownRow"] = page.evaluate("(id) => !!document.querySelector('tr[data-row-id=\"user-' + id + '\"]')", me["Id"])
            return g

        def v_chores():
            ui.goto(page, f"/Calendar/Chores?Start={start}")
            g = scn.grid_info(page)
            if g["hasGrid"]:
                ui.qe_off(page)
                try:
                    ui.click_cell_body(page, ids.row_user(subj), window.d(4))
                    g["bodyClickQEoff_noteBox"] = page.evaluate(NOTEBOX_JS) if _wait_visible(page, ".quick-entry-input") else None
                    page.keyboard.press("Escape")
                except (RuntimeError, PlaywrightError, PlaywrightTimeout) as ex:
                    g["bodyClickQEoff_noteBox"] = {baselines.HARNESS_ERROR_KEY: _err(ex)}
            return g

        def v_oncall():
            ui.goto(page, f"/Calendar/OnCall?Start={start}")
            return scn.grid_info(page)

        def v_overview():
            ui.goto(page, f"/Calendar/Overview?Start={start}")
            g = scn.grid_info(page)
            g["ownRow"] = page.evaluate("(id) => !!document.querySelector('tr[data-row-id=\"user-' + id + '\"]')", me["Id"])
            g["subjectRow"] = page.evaluate("(id) => !!document.querySelector('tr[data-row-id=\"user-' + id + '\"]')", subj)
            if g["subjectRow"]:
                ui.qe_off(page)
                try:
                    ui.click_cell_body(page, ids.row_user(subj), window.d(3), dbl=True)
                    g["dblclickModal"] = _wait_visible(page, "#noteModal.is-open")
                    page.keyboard.press("Escape")
                except (RuntimeError, PlaywrightError, PlaywrightTimeout) as ex:
                    g["dblclickModal"] = {baselines.HARNESS_ERROR_KEY: _err(ex)}
            return g

        def v_team():
            ui.goto(page, f"/Calendar/Team?Start={start}")
            return scn.grid_info(page)

        for name, fn in (("shifts_byshift", v_byshift), ("shifts_byperson", v_byperson), ("chores", v_chores),
                         ("oncall", v_oncall), ("overview", v_overview), ("team", v_team)):
            _section(out["views"], name, fn)

        # ---------------- probes (from the Shifts page: it never reloads itself on live events) ----------------
        ui.goto(page, cal("shift"))
        pr = out["probes"]

        def p_add_a():
            text = f"QA-A by {tag}"
            r = ui.api_post(page, "/Api/Calendar/QuickAddDayNote",
                            {"date": window.d(4), "text": text, "moleculeId": ids.mol, "jobTypeId": ids.jt, "tabId": None})
            row = db.q("SELECT Id FROM CalendarDayNotes WHERE Text = ?", (text,))
            cl = ui.api_post(page, "/Api/Calendar/DeleteDayNote", {"noteId": row[0]["Id"]}) if row else None
            for left in db.q("SELECT Id FROM CalendarDayNotes WHERE Text = ?", (text,)):
                ui.api_post(adm, "/Api/Calendar/DeleteDayNote", {"noteId": left["Id"]})
            return {"create": scn.brief(r), "deleteOwn": scn.brief(cl) if cl else None}

        def p_delete_others_a():
            text = f"QA-A target for {tag}"
            ui.api_post(adm, "/Api/Calendar/QuickAddDayNote",
                        {"date": window.d(5), "text": text, "moleculeId": ids.mol, "jobTypeId": ids.jt, "tabId": None})
            nid = db.q("SELECT Id FROM CalendarDayNotes WHERE Text = ?", (text,))[0]["Id"]
            r = ui.api_post(page, "/Api/Calendar/DeleteDayNote", {"noteId": nid})
            still = bool(db.q("SELECT Id FROM CalendarDayNotes WHERE Id = ?", (nid,)))
            if still:
                ui.api_post(adm, "/Api/Calendar/DeleteDayNote", {"noteId": nid})
            return {"delete": scn.brief(r), "stillThere": still}

        def p_b(target, label):
            text = f"QA-B {label} by {tag}"
            r = ui.api_post(page, "/Api/Calendar/QuickAddTextEntry", {"userId": target, "date": window.d(4), "text": text})
            row = db.q("SELECT Id FROM CalendarTextEntries WHERE Text = ?", (text,))
            cl = ui.api_post(page, "/Api/Calendar/DeleteTextEntry", {"id": row[0]["Id"]}) if row else None
            for left in db.q("SELECT Id FROM CalendarTextEntries WHERE Text = ?", (text,)):
                ui.api_post(adm, "/Api/Calendar/DeleteTextEntry", {"id": left["Id"]})
            return {"create": scn.brief(r), "deleteOwn": scn.brief(cl) if cl else None}

        def p_c():
            text = f"QA-C by {tag}"
            r = ui.api_post(page, "/Calendar/Overview?handler=SaveNote", {"userId": subj, "date": window.d(5), "note": text})
            row = db.q("SELECT Id, CreatedByUserId FROM CalendarTextEntries WHERE Text = ?", (text,))
            if row:  # an empty note deletes it (the legacy contract)
                ui.api_post(adm, "/Calendar/Overview?handler=SaveNote", {"userId": subj, "date": window.d(5), "note": ""})
            return {"save": scn.brief(r), "stored": len(row)}

        def p_onduty():
            r = ui.api_post(page, "/Api/Calendar/QuickAddOnDuty", {"date": window.d(6), "assigneeId": subj, "onDutyType": 0})
            rows = db.q("SELECT Id FROM OnDuties WHERE Date = ? AND UserId = ? AND CanceledAt IS NULL", (window.d(6), subj))
            for rr in rows:
                ui.api_post(adm, "/Api/Calendar/DeleteOnDuty", {"id": rr["Id"]})
            return {"create": scn.brief(r), "createdRows": len(rows)}

        def p_chore():
            title = f"QA-chore by {tag}"
            r = ui.api_post(page, "/Api/Calendar/QuickAddChore", {"date": window.d(6), "assigneeId": subj, "title": title, "notes": None})
            rows = db.q("SELECT Id FROM Chores WHERE Title = ? AND CanceledAt IS NULL", (title,))
            for rr in rows:
                ui.api_post(adm, "/Api/Calendar/DeleteChore", {"id": rr["Id"]})
            return {"create": scn.brief(r), "createdRows": len(rows)}

        def p_shift(shift_type_id, user_id, date, label):
            where = "si.ShiftTypeId = ? AND si.WorkDate = ? AND sa.UserId = ?"
            params = (shift_type_id, date, user_id)
            r = ui.api_post(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": shift_type_id, "date": date, "userId": user_id})
            j = r.get("json") or {}
            made = db.q("SELECT sa.Id FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE " + where, params)
            cleanup = _clear_shift_assignments(adm, ella, where, params, db.qa_label("persona-" + label)) if made else None
            return {"status": r["status"], "success": j.get("success"), "requiresOverride": j.get("requiresOverride"),
                    "error": j.get("error"), "createdRows": len(made), "cleanupMethods": sorted({c["who"] for c in cleanup["cleared_by"]}) if cleanup else None,
                    "fixtureCleanup": (cleanup or {}).get("fixture_cleanup")}

        _section(pr, "A_create_header_note", p_add_a)
        _section(pr, "A_delete_others", p_delete_others_a)
        _section(pr, "B_on_colleague", lambda: p_b(subj, "colleague"))
        _section(pr, "B_on_own_row", lambda: p_b(me["Id"], "own"))
        _section(pr, "C_on_colleague", p_c)
        _section(pr, "onduty_assign", p_onduty)
        _section(pr, "chore_assign", p_chore)
        _section(pr, "shift_assign", lambda: p_shift(ids.st_afternoon, subj, window.d(7), "own-molecule"))
        _section(pr, "shift_assign_other_molecule",
                 lambda: p_shift(ids.st_m2_morning, ids.other_molecule_user, window.d(7), "other-molecule"))
    finally:
        ctx.close()
    return out


def run_matrix(browser, window, personas=None):
    """The whole matrix -> ``{"personas": {alias: row}}`` (raw; normalize before storing). The window is recorded in the baseline ``meta``."""
    ids = scn.Ids()
    actx = ui.new_context(browser)
    ectx = ui.new_context(browser)
    try:
        adm = ui.login(actx, "moladmin_oren")
        ui.goto_actor_page(adm, f"?Start={window.d(0)}&Mode=shift&Tab=0")
        ella = ui.login(ectx, "moladmin_ella")
        ui.goto_actor_page(ella, f"?Start={window.d(0)}")
        rows = {}
        for alias in personas or MATRIX_PERSONAS:
            rows[alias] = run_persona(browser, adm, ella, alias, ids, window)
    finally:
        actx.close()
        ectx.close()
    return {"personas": rows}
