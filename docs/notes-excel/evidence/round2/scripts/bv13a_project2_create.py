"""BV-13a: second-tenant fixture through the real admin UI, as owner2@test (Owner, grants scoped to Project 1):
Project -> Area -> Molecule -> Desk (+ manager account). ISOLATED instance only. The manager password comes
from the SM_BV2_PWD environment variable (generated per run, never written to the docs)."""
import os
from playwright.sync_api import sync_playwright
from bv_common import *

BV2_PWD = os.environ["SM_BV2_PWD"]
out = {"steps": []}


def submit(page, form_sel, btn_text):
    with page.expect_navigation(wait_until="domcontentloaded"):
        page.locator(form_sel).locator("button[type=submit]").filter(has_text=btn_text).first.click()
    page.wait_for_load_state("networkidle")
    return page.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .toast, .validation-summary-errors, .text-danger')).map(e => e.textContent.trim()).filter(Boolean).slice(0,4)")


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), "owner2@test")
    net = NetLog(page, "owner2")

    goto(page, "/Admin/Organization/Projects")
    page.fill("#ProjectName", "bv2proj")
    page.fill("#ProjectDisplayName", "BV2 Project")
    out["steps"].append({"project": submit(page, 'form[action*="Projects?handler=Create"]', "Create Project")})
    proj = q("select Id from Projects where Name='bv2proj'")[0]["Id"]

    goto(page, "/Admin/Organization/Areas")
    page.select_option("#SelectedProjectId", value=str(proj))
    page.fill("#AreaName", "bv2area")
    page.fill("#AreaDisplayName", "BV2 Area")
    out["steps"].append({"area": submit(page, 'form[action*="Areas?handler=Create"]', "Create Area")})
    area = q("select Id from Areas where Name='bv2area'")[0]["Id"]

    goto(page, "/Admin/Organization/Molecules")
    opts = page.evaluate("() => Array.from(document.querySelectorAll('#SelectedAreaId option')).map(o => o.value + '=' + o.textContent.trim())")
    out["steps"].append({"areaOptionsOnMoleculePage": opts})
    page.select_option("#SelectedAreaId", value=str(area))
    page.fill("#MoleculeName", "BV2Mol")
    page.fill("#MoleculeDisplayName", "BV2 Molecule")
    page.select_option("#SelectedType", value="Workforce")
    out["steps"].append({"molecule": submit(page, 'form[action*="Molecules?handler=Create"]', "Create Molecule")})
    mol = q("select Id from Molecules where Name='BV2Mol'")[0]["Id"]

    goto(page, "/Admin/Companies")
    mopts = page.evaluate("() => Array.from(document.querySelectorAll('#SelectedMoleculeId option, select[name=SelectedMoleculeId] option')).map(o => o.value + '=' + o.textContent.trim())")
    out["steps"].append({"moleculeOptionsOnCompaniesPage": mopts})
    f = 'form[action*="handler=AddCompany"]'
    page.select_option(f + ' select[name=SelectedMoleculeId]', value=str(mol))
    page.fill(f + ' [name=CompanyName]', "BV2Desk")
    page.fill(f + ' [name=CompanyNameHe]', "BV2 דסק")
    page.fill(f + ' [name=CompanySlug]', "bv2desk")
    page.fill(f + ' [name=CompanyDisplayName]', "BV2 Desk")
    page.fill(f + ' [name=ManagerEmail]', "bv2.manager@test")
    page.fill(f + ' [name=ManagerDisplayName]', "BV2 Manager")
    page.fill(f + ' [name=ManagerPassword]', BV2_PWD)
    out["steps"].append({"company": submit(page, f, "Create Company")})
    shot(page, "bv13a_companies_after_create")

    out["db"] = {
        "project": q("select Id, Name, DisplayName from Projects where Id=?", (proj,)),
        "area": q("select Id, Name, ProjectId from Areas where Id=?", (area,)),
        "molecules": q("select Id, Name, AreaId, Type from Molecules where AreaId=?", (area,)),
        "companies": q("select c.Id, c.Name, c.MoleculeId from Companies c join Molecules m on m.Id=c.MoleculeId where m.AreaId=?", (area,)),
        "manager": q("select Id, Email, Role, CompanyId, RoleTemplateId, IsActive from Users where Email='bv2.manager@test'"),
        "managerGrants": q("select gt.Key, g.ProjectId, g.AreaId, g.MoleculeId, g.CompanyId from Grants g join GrantTypes gt on gt.Id=g.GrantTypeId join Users u on u.Id=g.UserId where u.Email='bv2.manager@test' and gt.Key in ('AssignShifts','AdminAccess','AssignChores','ManageOnDuty','EditOnCallCalendar','WriteOverviewNotes','ViewAllShifts','ViewShifts','AssignGrants','EditUsers')"),
    }
    out["net"] = [e for e in net.dump() if "Telemetry" not in e["url"]]
    b.close()
report(out)
