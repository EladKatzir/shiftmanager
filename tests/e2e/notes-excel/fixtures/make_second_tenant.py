"""Second tenant fixture (ported from ``evidence/round2/scripts/bv13a_project2_create.py`` + ``bv13b_p2_login.py``).

Creates, through the REAL admin UI as ``owner2@test`` (Owner whose grants are scoped to Project 1), on the ISOLATED copy only:

    Project 2 ("bv2proj") -> Area ("bv2area") -> Molecule ("BV2Mol", an HQ desk appears automatically)
        -> desk "BV2Desk" + its manager ``bv2.manager@test``

The manager's password is DERIVED from the run's HMAC secret (``common.second_tenant_password()``): every script of the
run computes the same value, nothing is written to a file, and it is redacted from all evidence. Afterwards the manager
logs in once (that first login is what assigns the BRDirector-template grants scoped to the new molecule - BV-13b).

Idempotent: if ``bv2.manager@test`` already exists nothing is created. Importable (``ensure_second_tenant(browser)``) or
runnable: ``python fixtures\\make_second_tenant.py``.
"""
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import common  # noqa: E402
import db  # noqa: E402
import ui  # noqa: E402

PROJECT = ("bv2proj", "BV2 Project")
AREA = ("bv2area", "BV2 Area")
MOLECULE = ("BV2Mol", "BV2 Molecule")
DESK = {"name": "BV2Desk", "nameHe": "BV2 דסק", "slug": "bv2desk", "display": "BV2 Desk"}
MANAGER_NAME = "BV2 Manager"

_MESSAGES_JS = ("() => Array.from(document.querySelectorAll('.alert, [role=alert], .toast, .validation-summary-errors, .text-danger'))"
                ".map(e => e.textContent.trim()).filter(Boolean).slice(0, 4)")


def facts():
    """What the DB holds for the second tenant ({} when it does not exist)."""
    mgr = db.q("SELECT Id, CompanyId, Role, RoleTemplateId FROM Users WHERE lower(Email) = lower(?)", (common.SECOND_TENANT_EMAIL,))
    if not mgr:
        return {}
    company = mgr[0]["CompanyId"]
    mol = db.scalar("SELECT MoleculeId FROM Companies WHERE Id = ?", (company,))
    area = db.scalar("SELECT AreaId FROM Molecules WHERE Id = ?", (mol,))
    project = db.scalar("SELECT ProjectId FROM Areas WHERE Id = ?", (area,))
    return {"managerId": mgr[0]["Id"], "deskId": company, "moleculeId": mol, "areaId": area, "projectId": project,
            "grantCount": db.scalar("SELECT COUNT(*) FROM Grants WHERE UserId = ?", (mgr[0]["Id"],))}


def _submit(page, form_sel, button_text):
    with page.expect_navigation(wait_until="domcontentloaded"):
        page.locator(form_sel).locator("button[type=submit]").filter(has_text=button_text).first.click()
    page.wait_for_load_state("networkidle")
    return page.evaluate(_MESSAGES_JS)


def ensure_second_tenant(browser):
    """Create Project 2 / Area / Molecule / desk + manager through the admin UI, then log the manager in once."""
    existing = facts()
    if existing:
        return {"created": False, **existing}
    ctx, page = ui.open_persona(browser, common.OWNER_PERSONA)
    net = ui.NetLog(page, "owner2")
    steps = {}
    try:
        ui.goto(page, "/Admin/Organization/Projects")
        page.fill("#ProjectName", PROJECT[0])
        page.fill("#ProjectDisplayName", PROJECT[1])
        steps["project"] = _submit(page, 'form[action*="Projects?handler=Create"]', "Create Project")
        project = db.scalar("SELECT Id FROM Projects WHERE Name = ?", (PROJECT[0],))

        ui.goto(page, "/Admin/Organization/Areas")
        page.select_option("#SelectedProjectId", value=str(project))
        page.fill("#AreaName", AREA[0])
        page.fill("#AreaDisplayName", AREA[1])
        steps["area"] = _submit(page, 'form[action*="Areas?handler=Create"]', "Create Area")
        area = db.scalar("SELECT Id FROM Areas WHERE Name = ?", (AREA[0],))

        ui.goto(page, "/Admin/Organization/Molecules")
        page.select_option("#SelectedAreaId", value=str(area))
        page.fill("#MoleculeName", MOLECULE[0])
        page.fill("#MoleculeDisplayName", MOLECULE[1])
        page.select_option("#SelectedType", value="Workforce")
        steps["molecule"] = _submit(page, 'form[action*="Molecules?handler=Create"]', "Create Molecule")
        molecule = db.scalar("SELECT Id FROM Molecules WHERE Name = ?", (MOLECULE[0],))

        ui.goto(page, "/Admin/Companies")
        form = 'form[action*="handler=AddCompany"]'
        page.select_option(form + " select[name=SelectedMoleculeId]", value=str(molecule))
        page.fill(form + " [name=CompanyName]", DESK["name"])
        page.fill(form + " [name=CompanyNameHe]", DESK["nameHe"])
        page.fill(form + " [name=CompanySlug]", DESK["slug"])
        page.fill(form + " [name=CompanyDisplayName]", DESK["display"])
        page.fill(form + " [name=ManagerEmail]", common.SECOND_TENANT_EMAIL)
        page.fill(form + " [name=ManagerDisplayName]", MANAGER_NAME)
        page.fill(form + " [name=ManagerPassword]", common.second_tenant_password())
        steps["company"] = _submit(page, form, "Create Company")
        network = [e for e in net.dump() if "Telemetry" not in e["url"]]
    finally:
        ctx.close()

    created = facts()
    if not created:
        raise RuntimeError(f"{common.SECOND_TENANT_EMAIL} is not in SM_DB after the admin pages; messages: {steps}")

    # BV-13b: the first login assigns the template grants scoped to the new molecule
    mctx = ui.new_context(browser)
    try:
        mpage = ui.login(mctx, common.SECOND_TENANT_EMAIL, common.second_tenant_password())
        landing = ui.path_of(mpage.url)
    finally:
        mctx.close()
    after = facts()
    if not after["grantCount"]:
        raise RuntimeError(f"the second-tenant manager has no grants after the first login: {after}")
    return {"created": True, **after, "landing": landing, "messages": steps, "network": network}


def login_manager(browser):
    """New context + login as the second-tenant manager. Returns ``(context, page)``."""
    ctx = ui.new_context(browser)
    return ctx, ui.login(ctx, common.SECOND_TENANT_EMAIL, common.second_tenant_password())


def main():
    from playwright.sync_api import sync_playwright
    common.load_config()
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        try:
            result = ensure_second_tenant(browser)
        finally:
            browser.close()
    common.report(result)
    return 0


if __name__ == "__main__":
    sys.exit(main())
