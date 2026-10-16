"""BV-11: persona capability matrix across the six views + server-side probes (with cleanup).
usage: python bv11_persona.py <email>      ISOLATED instance only; all text prefixed BV2-."""
import json
import sys
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

EMAIL = sys.argv[1]
TAG = EMAIL.split("@")[0]
START = "2026-11-15"
SUBJ = 74
me = q("select Id, CompanyId, Role, RoleTemplateId from Users where Email=?", (EMAIL,))[0]
ME = me["Id"]
out = {"persona": EMAIL, "user": me, "views": {}, "probes": {}}


def sec(bucket, name, fn):
    try:
        out[bucket][name] = fn()
    except Exception as e:
        out[bucket][name] = {"error": repr(e)[:400]}


GRID_JS = r"""() => { const g = document.querySelector('.excel-calendar');
  const qe = document.getElementById('quickEntryToggle');
  const txt = (document.querySelector('main') || document.body).innerText;
  return { url: location.pathname + location.search, hasGrid: !!g, ds: g ? Object.assign({}, g.dataset) : null,
    qeToggle: !!qe, qeCanAssign: qe ? qe.dataset.canAssign : null,
    addBtns: document.querySelectorAll('.excel-calendar__add-btn').length,
    rows: document.querySelectorAll('tbody tr[data-row-id]').length,
    draftBtn: /Enter Draft Mode|מצב טיוטה/.test(txt),
    accessDenied: /Access Denied|אין הרשאה|Forbidden/.test(document.title + ' ' + txt.slice(0, 400)),
    emptyState: (document.querySelector('.cal-empty__title') || {}).textContent || null,
    cfg: window.CalendarPageConfig || null }; }"""

HEADER_JS = r"""(d) => Array.from(document.querySelectorAll('th[data-date="'+d+'"] .excel-calendar__day-note')).map(e => ({
    t: (e.querySelector('.excel-calendar__day-note-text')||{}).textContent, del: !!e.querySelector('.excel-calendar__day-note-delete') }))"""

CELL_JS = r"""([row, d]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="'+row+'"][data-date="'+d+'"]'); if (!c) return 'NO-CELL';
    return { add: !!c.querySelector('.excel-calendar__add-btn'), readonlyCls: c.classList.contains('excel-calendar__cell--readonly'),
      textChips: Array.from(c.querySelectorAll('[data-entry-type="text"]')).map(e => ({ t: e.textContent.trim().slice(0,40), x: !!e.querySelector('.excel-calendar__remove-btn') })),
      ovChips: Array.from(c.querySelectorAll('[data-role-color="overview-note"]')).map(e => e.textContent.trim().slice(0,40)),
      plainNote: (c.querySelector('.excel-calendar__note') || {}).textContent || null }; }"""

NOTEBOX_JS = r"""() => { const t = Array.from(document.querySelectorAll('textarea, input[type=text]')).find(e => e.offsetParent && /note|הערה/i.test(e.placeholder || ''));
    return t ? {placeholder: t.placeholder, maxlength: t.maxLength} : null; }"""


def grid_info(page):
    return page.evaluate(GRID_JS)


def cell_info(page, row, date):
    reveal_row(page, row)
    return page.evaluate(CELL_JS, [row, date])


def jbody(r):
    try:
        return json.loads(r["body"])
    except Exception:
        return None


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    adm_ctx = new_context(b)
    adm = login(adm_ctx, "moladmin.oren@test")
    goto(adm, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")

    ctx = new_context(b)
    try:
        page = login(ctx, EMAIL)
    except Exception as e:
        out["login"] = repr(e)
        report(out)
        sys.exit(0)
    out["landing"] = page.url.replace(BASE, "")

    # ---------------- views ----------------
    def v_byshift():
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
        g = grid_info(page)
        g["headerNotes16"] = page.evaluate(HEADER_JS, "2026-11-16")
        return g
    sec("views", "shifts_byshift", v_byshift)

    def v_byperson():
        goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
        g = grid_info(page)
        g["u74_16"] = cell_info(page, f"user-{SUBJ}", "2026-11-16")
        g["u74_17"] = cell_info(page, f"user-{SUBJ}", "2026-11-17")
        g["ownRow"] = page.evaluate("(id) => !!document.querySelector('tr[data-row-id=\"user-'+id+'\"]')", ME)
        return g
    sec("views", "shifts_byperson", v_byperson)

    def v_chores():
        goto(page, f"/Calendar/Chores?Start={START}")
        g = grid_info(page)
        if g["hasGrid"]:
            qe_off(page)
            try:
                click_cell_body(page, f"user-{SUBJ}", "2026-11-19")
                page.wait_for_timeout(500)
                g["bodyClickQEoff_noteBox"] = page.evaluate(NOTEBOX_JS)
                page.keyboard.press("Escape")
            except Exception as e:
                g["bodyClickQEoff_noteBox"] = repr(e)[:160]
        return g
    sec("views", "chores", v_chores)

    def v_oncall():
        goto(page, f"/Calendar/OnCall?Start={START}")
        return grid_info(page)
    sec("views", "oncall", v_oncall)

    def v_overview():
        goto(page, f"/Calendar/Overview?Start={START}")
        g = grid_info(page)
        g["ownRow"] = page.evaluate("(id) => !!document.querySelector('tr[data-row-id=\"user-'+id+'\"]')", ME)
        g["u74Row"] = page.evaluate("() => !!document.querySelector('tr[data-row-id=\"user-74\"]')")
        if g["u74Row"]:
            qe_off(page)
            try:
                click_cell_body(page, f"user-{SUBJ}", "2026-11-18", dbl=True)
                page.wait_for_timeout(600)
                g["dblclickModal"] = page.evaluate("() => !!document.querySelector('#noteModal.is-open')")
                page.keyboard.press("Escape")
            except Exception as e:
                g["dblclickModal"] = repr(e)[:160]
        return g
    sec("views", "overview", v_overview)

    def v_team():
        goto(page, f"/Calendar/Team?Start={START}")
        return grid_info(page)
    sec("views", "team", v_team)

    # ---------------- probes (from a calendar page so the antiforgery input exists) ----------------
    goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")

    def p_add_A():
        r = api_post(page, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-19", "text": f"BV2-A by {TAG}", "moleculeId": 1, "jobTypeId": 1, "tabId": None})
        row = q("select Id from CalendarDayNotes where Text=?", (f"BV2-A by {TAG}",))
        cl = api_post(page, "/Api/Calendar/DeleteDayNote", {"noteId": row[0]["Id"]}) if row else None
        return {"create": r, "deleteOwn": cl}
    sec("probes", "A_create_header_note", p_add_A)

    def p_del_others_A():
        txt = f"BV2-A target for {TAG}"
        api_post(adm, "/Api/Calendar/QuickAddDayNote", {"date": "2026-11-20", "text": txt, "moleculeId": 1, "jobTypeId": 1, "tabId": None})
        nid = q("select Id from CalendarDayNotes where Text=?", (txt,))[0]["Id"]
        r = api_post(page, "/Api/Calendar/DeleteDayNote", {"noteId": nid})
        left = q("select Id from CalendarDayNotes where Id=?", (nid,))
        if left:
            api_post(adm, "/Api/Calendar/DeleteDayNote", {"noteId": nid})
        return {"delete": r, "stillThere": bool(left)}
    sec("probes", "A_delete_others", p_del_others_A)

    def p_B(target, label):
        txt = f"BV2-B {label} by {TAG}"
        r = api_post(page, "/Api/Calendar/QuickAddTextEntry", {"userId": target, "date": "2026-11-19", "text": txt})
        row = q("select Id from CalendarTextEntries where Text=?", (txt,))
        cl = api_post(page, "/Api/Calendar/DeleteTextEntry", {"id": row[0]["Id"]}) if row else None
        if row and q("select Id from CalendarTextEntries where Id=?", (row[0]["Id"],)):
            api_post(adm, "/Api/Calendar/DeleteTextEntry", {"id": row[0]["Id"]})
        return {"create": r, "deleteOwn": cl}
    sec("probes", "B_on_colleague_74", lambda: p_B(SUBJ, "colleague"))
    sec("probes", "B_on_own_row", lambda: p_B(ME, "own"))

    def p_C():
        txt = f"BV2-C by {TAG}"
        r = api_post(page, "/Calendar/Overview?handler=SaveNote", {"userId": SUBJ, "date": "2026-11-20", "note": txt})
        row = q("select Id, CreatedByUserId from CalendarTextEntries where Text=?", (txt,))
        if row:
            api_post(adm, "/Calendar/Overview?handler=SaveNote", {"userId": SUBJ, "date": "2026-11-20", "note": ""})
        return {"save": r, "stored": row}
    sec("probes", "C_on_colleague_74", p_C)

    def p_onduty():
        r = api_post(page, "/Api/Calendar/QuickAddOnDuty", {"date": "2026-11-21", "assigneeId": SUBJ, "onDutyType": 0})
        rows = q("select Id from OnDuties where Date='2026-11-21' and UserId=?", (SUBJ,))
        for rr in rows:
            api_post(adm, "/Api/Calendar/DeleteOnDuty", {"id": rr["Id"]})
        return {"create": r, "createdIds": [x["Id"] for x in rows]}
    sec("probes", "onduty_assign", p_onduty)

    def p_chore():
        r = api_post(page, "/Api/Calendar/QuickAddChore", {"date": "2026-11-21", "assigneeId": SUBJ, "title": f"BV2 chore by {TAG}", "notes": None})
        rows = q("select Id from Chores where Title=? and CanceledAt is null", (f"BV2 chore by {TAG}",))
        for rr in rows:
            api_post(adm, "/Api/Calendar/DeleteChore", {"id": rr["Id"]})
        return {"create": r, "createdIds": [x["Id"] for x in rows]}
    sec("probes", "chore_assign", p_chore)

    def p_shift():
        r = api_post(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": 2, "date": "2026-11-22", "userId": SUBJ})
        j = jbody(r) or {}
        rows = q("select sa.Id from ShiftAssignments sa join ShiftInstances si on si.Id=sa.ShiftInstanceId where si.ShiftTypeId=2 and si.WorkDate='2026-11-22' and sa.UserId=?", (SUBJ,))
        for rr in rows:
            api_post(adm, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": rr["Id"]})
        return {"status": r["status"], "success": j.get("success"), "requiresOverride": j.get("requiresOverride"), "error": j.get("error"), "createdIds": [x["Id"] for x in rows]}
    sec("probes", "shift_assign", p_shift)

    b.close()
report(out)
