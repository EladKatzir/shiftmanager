"""BV-15: D (Chore.Notes) written through the real UI path — Admin → Chore Templates: create a template with notes,
then Stamp it onto user 74. Where do the notes show? ISOLATED instance only."""
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

D = "2026-11-29"   # a Sunday
out = {}
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b), "moladmin.oren@test")
    net = NetLog(page, "moladmin")
    goto(page, "/Admin/Organization/ChoreTemplates?MoleculeId=1")
    if not q("select Id from ChoreTemplates where Name='BV2 template'"):
        f = page.locator('form[action*="handler=Create"]').filter(has=page.locator('[name=TemplateName]'))
        f.locator('[name=TemplateName]').fill("BV2 template")
        f.locator('[name=TemplateDefaultTitle]').fill("BV2 stamped chore")
        f.locator('[name=TemplateNotes]').fill("BV2 template notes: bring the keys")
        with page.expect_navigation(wait_until="domcontentloaded"):
            f.locator('button[type=submit]').first.click()
        page.wait_for_load_state("networkidle")
    out["stampButtonVisible"] = page.locator('.js-stamp').first.is_visible()
    tpl = q("select Id, Name, DefaultTitle, Notes, MoleculeId from ChoreTemplates where Name='BV2 template'")
    out["template"] = tpl
    btn = page.locator(f'.js-stamp[data-template-id="{tpl[0]["Id"]}"]')
    btn.scroll_into_view_if_needed()
    shot(page, "bv15_templates_list")
    btn.dispatch_event("click")
    page.wait_for_selector('#stampDialog[open]', timeout=5000)
    page.fill('#stampFrom', D)
    page.fill('#stampTo', D)
    page.locator('.stamp-assignee[value="74"]').check()
    with page.expect_response(lambda r: "handler=Stamp" in r.url) as ri:
        page.click('#stampSubmitBtn')
    out["stamp"] = {"status": ri.value.status, "body": ri.value.text()[:300]}
    page.wait_for_timeout(800)
    shot(page, "bv15_D_stamp_result")
    out["chores"] = q("select Id, Title, Notes, UserId, Date, CanceledAt from Chores where Title='BV2 stamped chore'")
    goto(page, "/Calendar/Chores?Start=2026-11-29")
    reveal_row(page, "user-74")
    out["chores_calendar_cell"] = page.evaluate("""() => { const c = document.querySelector('.excel-calendar__cell[data-row-id="user-74"][data-date="2026-11-29"]');
        return c ? {text: c.textContent.replace(/\\s+/g,' ').trim(), notesInHtml: c.outerHTML.includes('bring the keys'),
                    titles: Array.from(c.querySelectorAll('[title]')).map(e => e.getAttribute('title'))} : null; }""")
    goto(page, "/Calendar/Shifts?Start=2026-11-29&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
    reveal_row(page, "user-74")
    out["byperson_cell"] = page.evaluate("""() => { const c = document.querySelector('.excel-calendar__cell[data-row-id="user-74"][data-date="2026-11-29"]');
        return c ? {text: c.textContent.replace(/\\s+/g,' ').trim(), notesInHtml: c.outerHTML.includes('bring the keys')} : null; }""")
    emp = login(new_context(b), "alhut1.tzafona@test")
    goto(emp, "/My")
    out["my_page_has_notes"] = emp.evaluate("() => document.body.innerText.includes('bring the keys')")
    # cleanup: cancel the stamped chore through the calendar delete endpoint
    goto(page, "/Calendar/Chores?Start=2026-11-29")
    out["cleanup"] = [api_post(page, "/Api/Calendar/DeleteChore", {"id": c["Id"]}) for c in out["chores"]]
    out["net"] = [e for e in net.dump() if "Telemetry" not in e["url"]]
    b.close()
report(out)
