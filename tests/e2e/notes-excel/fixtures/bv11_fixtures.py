"""BV-11 fixtures (ported from ``evidence/round2/scripts/bv11_fixtures.py`` + ``bv11a_grant_onduty.py``), relative dates.

Creates, on the ISOLATED instance, through the same endpoints / admin pages the UI uses (never by SQL):

1. ``display``  - one legacy note of each kind written by ``moladmin.oren@test`` on the persona-matrix week:
                  A = day note (Shifts header), B = person text entry (user 74), C = Overview note (user 74).
                  Text ``QA-A fixture`` / ``QA-B fixture`` / ``QA-C fixture`` (rows are recognisable by the ``QA-`` label).
2. ``onduty``   - the "on-duty-only manager" persona: ``areaadmin@test`` grants ``ManageOnDuty`` (area 1) to
                  ``emp.tz.text@test`` through Admin -> Grants -> Assign (BV-11a).
3. ``deptlead`` - the **DepartmentLead** persona (needed by P0-09 / RD-11: the only desk-scoped ``AssignShifts`` template,
                  ``RoleTemplateSeed.cs`` template 9). NO seeded user carries that template, so ``owner2@test`` creates
                  ``qa.deptlead.tz@test`` (desk 1 "Tzafona", job type Alhut, password = ``SM_TEST_PWD`` like every other
                  persona) on Admin -> Users -> Add, picking role "Department Lead" - the supported UI path, which also
                  assigns the template's auto-grants.

Every step is idempotent (it checks the DB first) and returns a small dict of what exists. Importable
(``ensure_all(browser, window)``) or runnable: ``python fixtures\\bv11_fixtures.py [display|onduty|deptlead|all]``.
"""
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import common  # noqa: E402
import db  # noqa: E402
import ui  # noqa: E402

DEPTLEAD_EMAIL = common.PERSONAS["deptlead_tz"]
DEPTLEAD_NAME = "QA DeptLead Tzafona"
DEPTLEAD_TEMPLATE_ID = 9          # RoleTemplates.Id of "DepartmentLead" in the snapshot (verified by key below)
DESK_TZAFONA = 1
JOBTYPE_ALHUT = 1
ONDUTY_TARGET = "emp_tz_text"
ONDUTY_GRANTER = "areaadmin"
AREA_190 = 1

TEXT_A = "QA-A fixture"
TEXT_B = "QA-B fixture"
TEXT_C = "QA-C fixture"


def _subject_user():
    """User 74 (alhut1.tzafona@test): the subject employee of the notes - resolved by e-mail, never by a literal id."""
    return db.user_id("alhut1_tzafona")


def molecule_calendar(page):
    """(moleculeId, jobTypeId) of the calendar the persona's Shifts page shows (from ``window.CalendarPageConfig``)."""
    cfg = page.evaluate("() => window.CalendarPageConfig || null")
    if not cfg or not cfg.get("moleculeId"):
        raise RuntimeError(f"no molecule calendar on {ui.path_of(page.url)} (CalendarPageConfig={cfg})")
    return cfg["moleculeId"], cfg.get("jobTypeId")


def annotations_switch_on():
    row = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = 'FF_CALENDAR_ANNOTATIONS' AND CompanyId IS NULL AND UserId IS NULL")
    return bool(row and row[0]["IsEnabled"])


def _insert_display_fixtures_switch_on(have, window, subject, mol, jt, text_a, text_b, text_c):
    import datetime
    now = datetime.datetime.utcnow().strftime("%Y-%m-%d %H:%M:%S.%f") + "0"
    writer = db.user_id(common.DEFAULT_PERSONA)
    desk = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (writer,))
    subject_desk = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (subject,))
    if not have["A"]:
        db.fixture_write("INSERT INTO CalendarDayNotes (CompanyId, CreatedAt, CreatedByUserId, Date, JobTypeId, MoleculeId, TabId, Text) VALUES (?, ?, ?, ?, ?, ?, NULL, ?)",
                         (desk, now, writer, window.d(1), jt, mol, text_a), label="QA-A")
    if not have["B"]:
        db.fixture_write("INSERT INTO CalendarTextEntries (UserId, Date, Text, CompanyId, CreatedByUserId, CreatedAt, EntryType) VALUES (?, ?, ?, ?, ?, ?, 0)",
                         (subject, window.d(1), text_b, subject_desk, writer, now), label="QA-B")
    if not have["C"]:
        db.fixture_write("INSERT INTO CalendarTextEntries (UserId, Date, Text, CompanyId, CreatedByUserId, CreatedAt, EntryType) VALUES (?, ?, ?, ?, ?, ?, 1)",
                         (subject, window.d(2), text_c, subject_desk, writer, now), label="QA-C")


def ensure_display_fixtures(browser, window, suffix=""):
    """A/B/C display fixtures on the first week of ``window`` (research: Mon / Mon / Tue of the persona-matrix week).

    ``suffix`` keeps the texts of different callers apart (the persona matrix uses none, the axe capture ``-axe``), so each
    caller finds its notes in ITS window."""
    subject = _subject_user()
    text_a, text_b, text_c = TEXT_A + suffix, TEXT_B + suffix, TEXT_C + suffix
    # "exists" means: exists IN THIS WINDOW - a run that already made the fixtures for an earlier window must make them again here
    have = {
        "A": db.q("SELECT Id, Date FROM CalendarDayNotes WHERE Text = ? AND substr(Date, 1, 10) = ?", (text_a, window.d(1))),
        "B": db.q("SELECT Id, Date FROM CalendarTextEntries WHERE Text = ? AND EntryType = 0 AND substr(Date, 1, 10) = ?", (text_b, window.d(1))),
        "C": db.q("SELECT Id, Date FROM CalendarTextEntries WHERE Text = ? AND EntryType = 1 AND substr(Date, 1, 10) = ?", (text_c, window.d(2))),
    }
    if all(have.values()):
        return {"created": False, "rows": have}
    ctx, page = ui.open_persona(browser, common.DEFAULT_PERSONA)
    try:
        ui.goto_actor_page(page, f"?Start={window.d(0)}&Mode=shift&Tab=0")
        mol, jt = molecule_calendar(page)
        res = {}
        if annotations_switch_on():
            # QA-02b1: with FF_CALENDAR_ANNOTATIONS ON (the release seed) the app refuses every legacy write (400 LEGACY_WRITE_DISABLED), so the three rows a build with
            # older data would hold are INSERTed into the isolated DB copy by labelled ``db.fixture_write`` calls (the columns the endpoints write); the switch-OFF path is unchanged.
            _insert_display_fixtures_switch_on(have, window, subject, mol, jt, text_a, text_b, text_c)
        elif not have["A"]:
            res["A"] = ui.api_post(page, "/Api/Calendar/QuickAddDayNote",
                                   {"date": window.d(1), "text": text_a, "moleculeId": mol, "jobTypeId": jt, "tabId": None})
        if not annotations_switch_on() and not have["B"]:
            res["B"] = ui.api_post(page, "/Api/Calendar/QuickAddTextEntry", {"userId": subject, "date": window.d(1), "text": text_b})
        if not annotations_switch_on() and not have["C"]:
            # Overview reloads itself on live events (reload rule) - the POST is fired from the Shifts page; the
            # SaveNote handler is a page handler of /Calendar/Overview, reachable from any page of the same origin.
            res["C"] = ui.api_post(page, "/Calendar/Overview?handler=SaveNote", {"userId": subject, "date": window.d(2), "note": text_c})
    finally:
        ctx.close()
    bad = {k: (v["status"], v["body"][:200]) for k, v in res.items() if v["status"] != 200}
    if bad:
        raise RuntimeError(f"display fixtures failed: {bad}")
    rows = {
        "A": db.q("SELECT Id, Date FROM CalendarDayNotes WHERE Text = ? AND substr(Date, 1, 10) = ?", (text_a, window.d(1))),
        "B": db.q("SELECT Id, Date FROM CalendarTextEntries WHERE Text = ? AND EntryType = 0 AND substr(Date, 1, 10) = ?", (text_b, window.d(1))),
        "C": db.q("SELECT Id, Date FROM CalendarTextEntries WHERE Text = ? AND EntryType = 1 AND substr(Date, 1, 10) = ?", (text_c, window.d(2))),
    }
    missing = [k for k, v in rows.items() if len(v) != 1]
    if missing:
        raise RuntimeError(f"display fixtures {missing} are not in SM_DB exactly once: {rows}")
    return {"created": True, "rows": rows}


def ensure_onduty_only_manager(browser):
    """``areaadmin`` grants ManageOnDuty (area 1) to ``emp.tz.text`` through the real admin page (BV-11a)."""
    target = db.user_id(ONDUTY_TARGET)
    gt = db.scalar("SELECT Id FROM GrantTypes WHERE Key = 'ManageOnDuty'")
    sql = ("SELECT g.Id, g.AreaId, g.MoleculeId, g.CompanyId FROM Grants g WHERE g.UserId = ? AND g.GrantTypeId = ? "
           "AND g.AreaId = ?")
    have = db.q(sql, (target, gt, AREA_190))
    if have:
        return {"created": False, "grants": have}
    ctx, page = ui.open_persona(browser, ONDUTY_GRANTER)
    try:
        ui.goto(page, f"/Admin/Organization/Grants/Assign?UserId={target}")
        page.select_option("#SelectedGrantTypeId", value=str(gt))
        # the scope selects are filled by script after the grant type is chosen: wait for the area option, then pick it
        page.wait_for_function("(a) => !!document.querySelector('#ScopeAreaId option[value=\"' + a + '\"]')", arg=str(AREA_190))
        page.select_option("#ScopeAreaId", value=str(AREA_190))
        page.fill("#Notes", "QA-onduty-only manager (BV-11a persona)")
        with page.expect_navigation(wait_until="domcontentloaded"):
            page.locator("button[type=submit]").filter(has_text="Assign Grant").click()
        page.wait_for_load_state("networkidle")
    finally:
        ctx.close()
    have = db.q(sql, (target, gt, AREA_190))
    if len(have) != 1:
        raise RuntimeError(f"ManageOnDuty grant for {ONDUTY_TARGET} not in SM_DB exactly once after the admin page: {have}")
    return {"created": True, "grants": have}


def deptlead_facts():
    """What the DB says about the DepartmentLead persona (empty dict when it does not exist yet)."""
    row = db.q("SELECT Id, CompanyId, Role, RoleTemplateId, JobTypeId, IsActive FROM Users WHERE lower(Email) = lower(?)", (DEPTLEAD_EMAIL,))
    if not row:
        return {}
    u = row[0]
    key = db.scalar("SELECT Key FROM RoleTemplates WHERE Id = ?", (u["RoleTemplateId"],)) if u["RoleTemplateId"] else None
    assign = db.q("SELECT g.CompanyId, g.MoleculeId, g.AreaId, g.ProjectId FROM Grants g JOIN GrantTypes t ON t.Id = g.GrantTypeId "
                  "WHERE g.UserId = ? AND t.Key = 'AssignShifts'", (u["Id"],))
    return {"userId": u["Id"], "company": u["CompanyId"], "roleTemplateKey": key, "role": u["Role"], "jobTypeId": u["JobTypeId"],
            "grantCount": db.scalar("SELECT COUNT(*) FROM Grants WHERE UserId = ?", (u["Id"],)), "assignShiftsGrants": assign}


def ensure_deptlead(browser):
    """Create the DepartmentLead persona through Admin -> Users -> Add (Owner). Idempotent."""
    facts = deptlead_facts()
    if facts:
        return {"created": False, **facts}
    tmpl = db.scalar("SELECT Id FROM RoleTemplates WHERE Key = 'DepartmentLead'")
    if tmpl != DEPTLEAD_TEMPLATE_ID:
        raise RuntimeError(f"RoleTemplates 'DepartmentLead' has Id {tmpl}, expected {DEPTLEAD_TEMPLATE_ID}")
    ctx, page = ui.open_persona(browser, common.OWNER_PERSONA)
    try:
        ui.goto(page, "/Admin/Users")
        page.fill('[name="NewEmail"]', DEPTLEAD_EMAIL)
        page.fill('[name="NewDisplayName"]', DEPTLEAD_NAME)
        ui.search_select(page, '[name="NewRoleTemplateId"]', "Department", option_value=str(DEPTLEAD_TEMPLATE_ID))
        ui.search_select(page, '[name="NewUserCompanyId"]', "", option_value=str(DESK_TZAFONA))
        # the job-type list is re-filtered by script when the company changes: wait until Alhut is offered
        page.wait_for_function("(v) => !!document.querySelector('#addUserJobType option[value=\"' + v + '\"]')", arg=str(JOBTYPE_ALHUT))
        ui.search_select(page, "#addUserJobType", "", option_value=str(JOBTYPE_ALHUT))
        page.fill('[name="NewPassword"]', common.get_password())
        with page.expect_navigation(wait_until="domcontentloaded"):
            page.locator('form:has([name="NewEmail"]) button[type=submit]').click()
        page.wait_for_load_state("networkidle")
    finally:
        ctx.close()
    facts = deptlead_facts()
    if not facts:
        raise RuntimeError(f"{DEPTLEAD_EMAIL} is not in SM_DB after Admin -> Users -> Add")
    if facts["roleTemplateKey"] != "DepartmentLead" or not facts["assignShiftsGrants"]:
        raise RuntimeError(f"DepartmentLead persona is wrong: {facts}")
    return {"created": True, **facts}


def ensure_all(browser, window):
    """All three fixtures; returns one dict (safe to store as evidence)."""
    return {
        "window": window.record(),
        "onduty": ensure_onduty_only_manager(browser),
        "deptlead": ensure_deptlead(browser),
        "display": ensure_display_fixtures(browser, window),
    }


def main(argv=None):
    from playwright.sync_api import sync_playwright
    what = (argv or sys.argv[1:] or ["all"])[0]
    cfg = common.load_config()
    window = db.clean_window()
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        try:
            if what == "display":
                result = ensure_display_fixtures(browser, window)
            elif what == "onduty":
                result = ensure_onduty_only_manager(browser)
            elif what == "deptlead":
                result = ensure_deptlead(browser)
            elif what == "all":
                result = ensure_all(browser, window)
            else:
                print(__doc__)
                return 64
        finally:
            browser.close()
    common.report({"build": cfg.build_sha, "result": result})
    return 0


if __name__ == "__main__":
    sys.exit(main())
