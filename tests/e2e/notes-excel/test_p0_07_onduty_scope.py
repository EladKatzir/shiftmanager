"""P0-07 (DEF-ODX, always on): on-duty writes are scoped to the TARGET person.

Always-on fix, so this test has no switch: it must be GREEN on the build with P0-07 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each, each on a FRESH copy).  It runs on the ISOLATED instance and its database only.
Adapted from ``test_bv13d_isolation.py`` (actor P2 = ``bv2.manager@test``, Project 2, made by ``fixtures/make_second_tenant.py``).

The bug (BV-13d/e): every on-duty write checked only that the actor held SOME on-call grant somewhere (the OR chain ManageOnDuty |
AssignHakamDuties | AssignKatzinDuties | EditOnCallCalendar, any scope).  A Project-2 manager created duties for a Project-1 user, a Project-1
admin deleted a Project-2 user's duty, and the On-Call page offered every person of the area (picker, chip x) to a desk-scoped assigner.

Cases (a failing or crashing section is RECORDED as a problem and the run continues, so a RED run lists everything that is wrong; a harness
safety refusal, ``common.ConfigError``, aborts the run):

 API (culture-free, third week of the clean window):
  api/p2-create-p1       the Project-2 manager creates a duty for the Project-1 subject: 403, no new live OnDuty row.
  api/p1-delete-p2       the Project-1 molecule admin (not Owner, no AdminAccess: checked) deletes a Project-2 user's duty: 403, row still live.
  api/p2-draft-area1     the Project-2 manager enters an On-Call draft in the Project-1 area: 403, no draft session.
  api/all-areas          "all areas" without AdminAccess.  No password persona reaches that page state (every one has a home area and the page
                         falls back to it: recorded); the same rule is proven at its write: EnterDraft with ``areaId: null`` -> 403, no draft.
  api/assigner           the desk-scoped assigner: create + delete for a person of its desk -> 200/200 (the rule is not a blanket refusal);
                         create for a person of another desk in the same area -> 403; delete of such a person's duty -> 403, row still live.
  api/trainee            a Trainee creates a duty: 403.
 UI (LTR en-US on the first week, RTL he-IL on the second; the culture comes from the ``.AspNetCore.Culture`` cookie):
  editor                 an area editor (AreaAdmin): the picker lists every active person of the area (DB), Quick Entry assigns a person of
                         ANOTHER desk of the area (200, row) and the chip x removes it (200, row canceled) - same-area editing is unchanged.
  assigner               the picker lists exactly the active people of the assigner's own desk (DB); a chip of its desk has the x and
                         ``data-removable="true"``, a chip of another desk of the area has neither.
  assigner-draft         Draft Mode: staging a person of its desk -> 200, of another desk -> 403; the staged chip (synthetic id 0) of the
                         in-scope person has the x (review minor 8).
  trainee                read-only: no draft button, Quick Entry cannot assign, the picker is empty, no chip has an x.
  director-other-area    "Area 2's director viewing Area 1": the snapshot has one area per Project, so the mirror case is used - the Area-1
                         Director (ViewAllAreas, the only kind of persona that can select a foreign area) views the Project-2 area: read-only,
                         empty picker, the Project-2 chip has no x.  Its own area stays editable (control).
  justice                Justice "Make it real" (``justice-panel.js`` -> ``quickAddOnDuty``) by the assigner for a candidate of another desk:
                         403 shown as the localized "unauthorized" Toast, no native dialog, no uncaught page error, no new OnDuty row.

The app learns the user's preferred language from the culture cookie, so every persona's stored ``PreferredLanguage`` is put back at the end
(asserted; a persona stored as NULL is put back to what a plain login stores).  Every row and draft the run creates is removed again, and the
run fails when one is left.  Evidence: ``<test>_evidence.json`` (status codes, DB counts, page states) and ``<test>_netlog_<flow>.json``.
Opt-in (``DEFAULT = False``): ``run_e2e.py --only "p0_07*"``.
"""
import json
import re

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import scn
import ui
from fixtures import make_second_tenant

TAGS = ("p0-07", "security", "on-call")
DEFAULT = False

EDITOR = "areaadmin"                   # AreaAdmin: AssignHakam + ManageOnDuty on molecule 1, EditOnCallCalendar on area 1
ASSIGNER = "assigner_oren"             # Assigner: EditOnCallCalendar on its desk (Tzafona) only
P1_ADMIN = common.DEFAULT_PERSONA      # moladmin_oren: Project-1 molecule admin (not Owner, no AdminAccess - checked below)
DIRECTOR = "dir_alhut"                 # Director with ViewAllAreas: can select the Project-2 area
TRAINEE = "trainee_alhut"
UI_TARGET = "emp.hir.hakam@test"       # desk 2 (Hir) of area 1, a unique Latin name: the editor's Quick Entry target, the assigner's foreign chip
HAKAM, ROW = 0, "dutytype-0"           # Hakam needs no officer rank
QUICK_ADD, DELETE = "/Api/Calendar/QuickAddOnDuty", "/Api/Calendar/DeleteOnDuty"
DRAFT = "/Calendar/OnCall?handler="
CULTURES = {"ltr": "en-US", "rtl": "he-IL"}

PAGE_JS = r"""() => {
  const grid = document.querySelector('.excel-calendar');
  const sel = document.getElementById('assigneeSelect-oncall');
  const area = document.getElementById('areaSelect');
  const qe = document.getElementById('quickEntryToggle');
  const draft = document.getElementById('enterDraftBtn');
  const chips = Array.from(document.querySelectorAll('tr[data-row-id^="dutytype-"] .excel-calendar__assignment')).filter(a => a.dataset.entryType !== 'text');
  return { lang: document.documentElement.lang, dir: document.documentElement.dir, readonly: grid ? grid.dataset.readonly : null,
           pickerIds: sel ? Array.from(sel.options).map(o => o.value).filter(v => v) : null,
           areaValue: area ? area.value : null, areaOptions: area ? Array.from(area.options).map(o => o.value) : [],
           qeToggle: !!qe, qeCanAssign: qe ? (qe.dataset.canAssign || null) : null,
           enterDraft: draft ? { areaId: draft.dataset.areaId, weekStart: draft.dataset.weekStart, weekEnd: draft.dataset.weekEnd } : null,
           chips: chips.length, chipsWithX: chips.filter(a => a.querySelector('.excel-calendar__remove-btn')).length,
           removableTrue: chips.filter(a => a.getAttribute('data-removable') === 'true').length,
           justice: !!document.querySelector('[data-justice-trigger]'), draftId: window.__draftSessionId || null };
}"""

CELL_CHIPS_JS = r"""([row, date]) => {
  const cell = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]');
  if (!cell) return null;
  return Array.from(cell.querySelectorAll('.excel-calendar__assignment')).filter(a => a.dataset.entryType !== 'text').map(a => ({
    id: a.dataset.assignmentId, user: a.dataset.userId, x: !!a.querySelector('.excel-calendar__remove-btn'),
    removable: a.hasAttribute('data-removable') ? a.getAttribute('data-removable') : null }));
}"""

CHIP_WITH_X_JS = r"""([row, date, user]) => !!document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"] '
  + '.excel-calendar__assignment[data-user-id="' + user + '"] .excel-calendar__remove-btn')"""

QE_ITEM_JS = r"""(name) => { const it = Array.from(document.querySelectorAll('.quick-entry-dropdown .quick-entry-item'))
  .find(e => (e.textContent || '').includes(name)); return it ? it.dataset.index : null; }"""

FOCUS_JS = r"""() => Array.from(document.querySelectorAll('.justice-focus-list__item')).map((b, i) => ({
  i: i, kind: b.dataset.justiceHoleKind, date: b.dataset.justiceHoleDate, duty: b.dataset.justiceHoleDutyType }))"""

TOAST_HAS_JS = r"""(text) => Array.from(document.querySelectorAll('.toast')).some(t => (t.innerText || t.textContent || '').includes(text))"""
TOASTS_JS = r"""() => Array.from(document.querySelectorAll('.toast')).map(t => (t.innerText || t.textContent || '').trim().replace(/\s+/g, ' '))"""


class Section:
    """Run a block of checks; a failed wait or assertion inside it is RECORDED as a problem and the run continues."""

    def __init__(self, problems, name):
        self.problems, self.name = problems, name

    def __enter__(self):
        return self

    def __exit__(self, et, ev, tb):
        if et is None or issubclass(et, common.ConfigError):
            return False          # success, or a harness safety refusal (aborts the run; it is not a finding)
        if issubclass(et, (PlaywrightTimeout, PlaywrightError, AssertionError, RuntimeError, KeyError, TypeError, ValueError)):
            first = " | ".join(l.strip() for l in str(ev).splitlines()[:20] if l.strip())[:1800]
            self.problems.append(f"{self.name}: section stopped by {et.__name__}: {first}")
            return True
        return False


def check(problems, cond, message):
    if not cond:
        problems.append(message)
    return bool(cond)


def has_hebrew(text):
    return bool(re.search(r"[֐-׿]", text or ""))


def oncall(area_id, start, extra=""):
    return f"/Calendar/OnCall?AreaId={area_id}&Start={start}{extra}"


def api(page, url, body):
    """POST from the reload-free Shifts page (the reload rule) -> ``{status, json | body}``."""
    if ui.path_of(page.url).split("?")[0] != ui.ACTOR_PAGE:
        ui.goto_actor_page(page, "?Mode=shift&Tab=0")
    return scn.brief(ui.api_post(page, url, body))


def ok(res):
    return res.get("status") == 200 and isinstance(res.get("json"), dict) and res["json"].get("success") is True


def live_duties(user_id, date):
    return db.q("SELECT Id, UserId, Date, Type, CreatedBy FROM OnDuties WHERE UserId = ? AND Date = ? AND CanceledAt IS NULL ORDER BY Id",
                (user_id, date))


def canceled_at(duty_id):
    return db.scalar("SELECT CanceledAt FROM OnDuties WHERE Id = ?", (duty_id,))


def new_drafts(owner_id, before):
    return [r for r in db.q("SELECT Id, AreaId, WeekStart, Status FROM DraftSessions WHERE OwnerUserId = ? AND Status = 0", (owner_id,))
            if r["Id"] not in before]


def page_state(page):
    st = page.evaluate(PAGE_JS)
    st["pickerIds"] = sorted(int(v) for v in st["pickerIds"]) if st["pickerIds"] is not None else None
    return st


def brief_state(st):
    out = {k: st[k] for k in ("lang", "dir", "readonly", "areaValue", "qeToggle", "qeCanAssign", "enterDraft", "chips", "chipsWithX",
                              "removableTrue", "justice", "draftId")}
    out["pickerCount"] = None if st["pickerIds"] is None else len(st["pickerIds"])
    return out


class Sessions:
    """One logged-in page per (persona, culture), each with a NetLog, a page-error and a dialog listener.  Remembers each persona's stored
    ``PreferredLanguage`` before the run and what a plain login stores, for the restore at the end."""

    def __init__(self, ctx, page_errors, dialogs):
        self.ctx, self.page_errors, self.dialogs = ctx, page_errors, dialogs
        self.pages, self.nets, self.lang_before, self.lang_login = {}, {}, {}, {}

    def page(self, persona, flow):
        key = (persona, flow)
        if key not in self.pages:
            uid = db.user_id(persona)
            self.lang_before.setdefault(persona, db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (uid,)))
            context = self.ctx.new_context()
            page = ui.login(context, persona)
            self.lang_login.setdefault(persona, db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (uid,)))
            # the login rewrites the culture cookie from the user's preference: set the flow's culture AFTER it (the README's cookie recipe)
            context.add_cookies([{"name": ".AspNetCore.Culture", "value": f"c={CULTURES[flow]}|uic={CULTURES[flow]}", "url": ui.base()}])
            tag = f"{persona}/{flow}"
            page.on("pageerror", lambda e, tag=tag: self.page_errors.append(f"{tag}: {e}"))
            page.on("dialog", lambda d, tag=tag: (self.dialogs.append(f"{tag}: {d.type}: {d.message}"), d.dismiss()))
            self.nets[key] = ui.NetLog(page, tag)
            self.pages[key] = (context, page)
        return self.pages[key][1]

    def close_flow(self, flow):
        for (persona, f), (context, _) in list(self.pages.items()):
            if f == flow:
                self.ctx.close_context(context, f"close {persona}/{flow}")
                del self.pages[(persona, f)]

    def netlogs(self, flow):
        return {f"{p}/{f}": n.dump() for (p, f), n in self.nets.items() if f == flow}


# ------------------------------------------------------------------------------------------------------------------ API cases
def api_cases(sess, p2, t, problems, ev):
    w = t["window"]
    d = lambda n: w.d(14 + n)  # noqa: E731 - the third clean week
    adm, asg, edt, trn = (sess.page(p, "ltr") for p in (P1_ADMIN, ASSIGNER, EDITOR, TRAINEE))

    with Section(problems, "api/preconditions"):
        pre = {"p1AdminAdminAccess": db.scalar("SELECT COUNT(*) FROM Grants g JOIN GrantTypes gt ON gt.Id = g.GrantTypeId WHERE g.UserId = ? AND gt.Key = 'AdminAccess'",
                                               (t["p1_admin"],)),
               "p1AdminRole": db.scalar("SELECT Role FROM Users WHERE Id = ?", (t["p1_admin"],)),
               "assignerOnCallGrants": db.q("SELECT gt.Key, g.ProjectId, g.AreaId, g.MoleculeId, g.CompanyId FROM Grants g JOIN GrantTypes gt ON gt.Id = g.GrantTypeId "
                                            "WHERE g.UserId = ? AND gt.Key IN ('AdminAccess','AssignHakamDuties','AssignKatzinDuties','ManageOnDuty','EditOnCallCalendar')",
                                            (t["assigner"],)),
               "secondTenant": {k: t["tenant"].get(k) for k in ("managerId", "deskId", "moleculeId", "areaId", "projectId")}}
        ev["preconditions"] = pre
        check(problems, pre["p1AdminAdminAccess"] == 0 and pre["p1AdminRole"] != 0,
              f"api/preconditions: {P1_ADMIN} must be a non-Owner without AdminAccess (AdminAccess={pre['p1AdminAdminAccess']}, Role={pre['p1AdminRole']})")
        check(problems, t["tenant"].get("projectId") not in (None, t["project1"]), f"api/preconditions: the second tenant is not in another Project ({pre['secondTenant']})")

    with Section(problems, "api/p2-create-p1"):
        date = d(1)
        before = live_duties(t["subject"], date)
        res = api(p2, QUICK_ADD, {"date": date, "assigneeId": t["subject"], "onDutyType": HAKAM})
        after = live_duties(t["subject"], date)
        ev["api_p2_create_p1"] = {"date": date, "resp": res, "liveBefore": len(before), "liveAfter": len(after)}
        check(problems, res["status"] == 403, f"api/p2-create-p1: the Project-2 manager creating a Project-1 duty answered {res['status']}, expected 403")
        check(problems, len(after) == len(before), f"api/p2-create-p1: live OnDuty rows of the subject on {date}: {len(before)} -> {len(after)}")

    with Section(problems, "api/p1-delete-p2"):
        date = d(2)
        setup = api(p2, QUICK_ADD, {"date": date, "assigneeId": t["p2_user"], "onDutyType": HAKAM})
        rows = live_duties(t["p2_user"], date)
        ev["api_p1_delete_p2"] = {"date": date, "setup": setup, "rows": rows}
        if not check(problems, ok(setup) and rows, f"api/p1-delete-p2: setup - the Project-2 manager could not create his own duty ({setup})"):
            raise RuntimeError("no Project-2 duty to delete")
        res = api(adm, DELETE, {"id": rows[-1]["Id"]})
        still = canceled_at(rows[-1]["Id"])
        ev["api_p1_delete_p2"].update({"resp": res, "canceledAtAfter": still})
        check(problems, res["status"] == 403, f"api/p1-delete-p2: the Project-1 admin deleting a Project-2 duty answered {res['status']}, expected 403")
        check(problems, still is None, f"api/p1-delete-p2: the Project-2 duty {rows[-1]['Id']} was canceled at {still}")

    with Section(problems, "api/p2-draft-area1"):
        res = api(p2, DRAFT + "EnterDraft", {"areaId": t["area"], "weekStart": d(0), "weekEnd": d(6)})
        made = new_drafts(t["p2_user"], t["drafts_before"])
        ev["api_p2_draft_area1"] = {"resp": res, "newDrafts": made}
        check(problems, res["status"] == 403, f"api/p2-draft-area1: the Project-2 manager entering a Project-1 draft answered {res['status']}, expected 403")
        check(problems, not made, f"api/p2-draft-area1: draft session(s) created: {made}")

    with Section(problems, "api/all-areas"):
        resp = ui.goto(adm, f"/Calendar/OnCall?AreaId=&Start={d(0)}")
        st = page_state(adm)
        landed_all = st["areaValue"] == ""
        ev["api_all_areas_page"] = {"http": resp.status if resp else None, "state": brief_state(st), "landedOnAllAreas": landed_all}
        if landed_all:      # not expected (the page falls back to the home area) - if it does land there it must be read-only
            check(problems, st["readonly"] == "true" and not st["enterDraft"], f"api/all-areas: 'all areas' is editable without AdminAccess ({brief_state(st)})")
        res = api(adm, DRAFT + "EnterDraft", {"areaId": None, "weekStart": d(0), "weekEnd": d(6)})
        made = new_drafts(t["p1_admin"], t["drafts_before"])
        ev["api_all_areas_draft"] = {"resp": res, "newDrafts": made}
        check(problems, res["status"] == 403, f"api/all-areas: EnterDraft for all areas without AdminAccess answered {res['status']}, expected 403")
        check(problems, not made, f"api/all-areas: draft session(s) created: {made}")

    with Section(problems, "api/assigner"):
        out = ev.setdefault("api_assigner", {})
        date = d(3)
        res = api(asg, QUICK_ADD, {"date": date, "assigneeId": t["subject"], "onDutyType": HAKAM})
        rows = live_duties(t["subject"], date)
        out["ownDeskCreate"] = {"date": date, "resp": res, "rows": len(rows)}
        check(problems, ok(res) and rows, f"api/assigner: creating a duty for a person of its own desk answered {res}")
        if rows:
            res = api(asg, DELETE, {"id": rows[-1]["Id"]})
            out["ownDeskDelete"] = {"resp": res, "canceledAt": canceled_at(rows[-1]["Id"])}
            check(problems, res["status"] == 200 and out["ownDeskDelete"]["canceledAt"], f"api/assigner: deleting its own desk's duty answered {res}")
        before = live_duties(t["ui_target"], date)
        res = api(asg, QUICK_ADD, {"date": date, "assigneeId": t["ui_target"], "onDutyType": HAKAM})
        after = live_duties(t["ui_target"], date)
        out["otherDeskCreate"] = {"date": date, "resp": res, "liveBefore": len(before), "liveAfter": len(after)}
        check(problems, res["status"] == 403, f"api/assigner: creating a duty for a person of another desk answered {res['status']}, expected 403")
        check(problems, len(after) == len(before), f"api/assigner: live rows of the other-desk person on {date}: {len(before)} -> {len(after)}")
        date = d(4)
        setup = api(edt, QUICK_ADD, {"date": date, "assigneeId": t["ui_target"], "onDutyType": HAKAM})
        rows = live_duties(t["ui_target"], date)
        out["otherDeskDelete"] = {"date": date, "setup": setup}
        if check(problems, ok(setup) and rows, f"api/assigner: setup - the area editor could not create a duty for the other-desk person ({setup})"):
            res = api(asg, DELETE, {"id": rows[-1]["Id"]})
            out["otherDeskDelete"].update({"resp": res, "canceledAt": canceled_at(rows[-1]["Id"])})
            check(problems, res["status"] == 403, f"api/assigner: deleting another desk's duty answered {res['status']}, expected 403")
            check(problems, out["otherDeskDelete"]["canceledAt"] is None, f"api/assigner: the other desk's duty {rows[-1]['Id']} was canceled")
            if out["otherDeskDelete"]["canceledAt"] is None:
                out["otherDeskDelete"]["editorCleanup"] = api(edt, DELETE, {"id": rows[-1]["Id"]})

    with Section(problems, "api/trainee"):
        date = d(5)
        res = api(trn, QUICK_ADD, {"date": date, "assigneeId": t["subject"], "onDutyType": HAKAM})
        ev["api_trainee"] = {"date": date, "resp": res, "live": len(live_duties(t["subject"], date))}
        check(problems, res["status"] == 403, f"api/trainee: a Trainee creating a duty answered {res['status']}, expected 403")


# ------------------------------------------------------------------------------------------------------------------ UI flows
def ui_flow(sess, p2, t, flow, problems, ev):
    rtl = flow == "rtl"
    off = 7 if rtl else 0
    day = lambda n: t["window"].d(off + n)  # noqa: E731
    start = day(0)
    out = ev.setdefault(flow, {"start": start})
    edt_api = sess.page(EDITOR, "ltr")       # API calls of the area editor (the LTR page; the culture plays no part in them)

    def culture_ok(where, st):
        return check(problems, st["lang"].startswith("he") == rtl and (st["dir"] == "rtl") == rtl,
                     f"{flow}/{where}: page lang/dir is {st['lang']!r}/{st['dir']!r}, the flow is {CULTURES[flow]}")

    # ------------------------------------------------------------------------------------------ editor: same-area editing is unchanged
    with Section(problems, f"{flow}/editor"):
        page = sess.page(EDITOR, flow)
        ui.goto(page, oncall(t["area"], start))
        st = page_state(page)
        out["editor"] = {"state": brief_state(st)}
        culture_ok("editor", st)
        check(problems, st["readonly"] == "false" and st["enterDraft"] and st["qeCanAssign"] == "true",
              f"{flow}/editor: the area editor's On-Call page is not editable ({brief_state(st)})")
        missing = sorted(set(t["area_people"]) - set(st["pickerIds"] or []))
        extra = sorted(set(st["pickerIds"] or []) - set(t["area_people"]))
        out["editor"].update({"pickerMissing": missing, "pickerExtra": extra})
        check(problems, not missing and not extra, f"{flow}/editor: picker != active people of area {t['area']}: missing {missing[:10]}, extra {extra[:10]}")
        if not ui.qe_on(page):
            raise RuntimeError("Quick Entry could not be switched on")
        ui.click_cell_body(page, ROW, day(1))
        ui.qe_type(page, t["ui_target_name"])
        idx = page.evaluate(QE_ITEM_JS, t["ui_target_name"])
        if idx is None:
            raise RuntimeError(f"Quick Entry lists no item for {t['ui_target_name']!r}: {ui.qe_dropdown_items(page)[:8]}")
        with page.expect_response(lambda r: QUICK_ADD in r.url, timeout=15000) as ri:
            page.locator(f'.quick-entry-dropdown .quick-entry-item[data-index="{idx}"]').dispatch_event("mousedown")
        body = json.loads(common.redact(ri.value.request.post_data or "{}") or "{}")
        rows = live_duties(t["ui_target"], day(1))
        out["editor"]["create"] = {"status": ri.value.status, "assigneeId": body.get("assigneeId"), "date": body.get("date"), "rows": [r["Id"] for r in rows]}
        check(problems, ri.value.status == 200 and body.get("assigneeId") == t["ui_target"] and rows,
              f"{flow}/editor: Quick Entry for the other-desk person: {out['editor']['create']}")
        if rows:
            ui.wait_fn(page, CHIP_WITH_X_JS, [ROW, day(1), str(t["ui_target"])])
            out["editor"]["chips"] = page.evaluate(CELL_CHIPS_JS, [ROW, day(1)])
            btn = page.locator(ui.cell_selector(ROW, day(1)) + f' .excel-calendar__assignment[data-user-id="{t["ui_target"]}"] .excel-calendar__remove-btn').first
            with page.expect_response(lambda r: DELETE in r.url, timeout=15000) as rd:
                ui.confirm_remove(btn)
            gone = canceled_at(rows[-1]["Id"])
            out["editor"]["remove"] = {"status": rd.value.status, "canceledAt": gone}
            check(problems, rd.value.status == 200 and gone, f"{flow}/editor: the chip x did not remove the duty ({out['editor']['remove']})")
        ui.shot(page, f"p0_07_{flow}_editor")

    # ------------------------------------------------------------------------------------------ fixtures of this week: one duty per desk on day 2
    seeded = []
    with Section(problems, f"{flow}/seed"):
        for uid in (t["subject"], t["ui_target"]):
            res = api(edt_api, QUICK_ADD, {"date": day(2), "assigneeId": uid, "onDutyType": HAKAM})
            rows = live_duties(uid, day(2))
            check(problems, ok(res) and rows, f"{flow}/seed: the area editor could not create the day-2 duty of user {uid} ({res})")
            seeded += [r["Id"] for r in rows]
        out["seededDutyIds"] = seeded

    # ------------------------------------------------------------------------------------------ assigner: picker + chip x follow its desk
    with Section(problems, f"{flow}/assigner"):
        page = sess.page(ASSIGNER, flow)
        ui.goto(page, oncall(t["area"], start))
        st = page_state(page)
        out["assigner"] = {"state": brief_state(st)}
        culture_ok("assigner", st)
        check(problems, st["readonly"] == "false" and st["enterDraft"], f"{flow}/assigner: the assigner cannot edit its own area ({brief_state(st)})")
        missing = sorted(set(t["desk_people"]) - set(st["pickerIds"] or []))
        extra = sorted(set(st["pickerIds"] or []) - set(t["desk_people"]))
        out["assigner"].update({"pickerMissing": missing, "pickerExtraCount": len(extra), "pickerExtra": extra[:20]})
        check(problems, not missing and not extra,
              f"{flow}/assigner: picker != active people of desk {t['assigner_desk']}: missing {missing[:10]}, {len(extra)} extra (e.g. {extra[:5]})")
        chips = page.evaluate(CELL_CHIPS_JS, [ROW, day(2)]) or []
        own = [c for c in chips if c["user"] == str(t["subject"])]
        other = [c for c in chips if c["user"] == str(t["ui_target"])]
        out["assigner"]["day2Chips"] = chips
        check(problems, own and own[0]["x"] and own[0]["removable"] == "true", f"{flow}/assigner: the own-desk chip has no x / data-removable=true ({own})")
        check(problems, other and not other[0]["x"] and other[0]["removable"] != "true",
              f"{flow}/assigner: the other-desk chip offers removal ({other})")
        ui.shot(page, f"p0_07_{flow}_assigner_chips")

    # ------------------------------------------------------------------------------------------ assigner, Draft Mode: staging per person; staged chip x
    with Section(problems, f"{flow}/assigner-draft"):
        page = sess.page(ASSIGNER, flow)
        eb = (out.get("assigner", {}).get("state") or {}).get("enterDraft")
        if not eb:
            raise RuntimeError("no Enter-draft button on the assigner's page")
        res = api(page, DRAFT + "EnterDraft", {"areaId": int(eb["areaId"]), "weekStart": eb["weekStart"], "weekEnd": eb["weekEnd"]})
        draft_id = (res.get("json") or {}).get("draftSessionId")
        out["assignerDraft"] = {"enter": res}
        if not check(problems, ok(res) and draft_id, f"{flow}/assigner-draft: EnterDraft answered {res}"):
            raise RuntimeError("no draft session")
        stage_own = api(page, DRAFT + "DraftDutyAssign", {"draftSessionId": draft_id, "dutyTypeValue": HAKAM, "date": day(3), "userId": t["subject"]})
        stage_other = api(page, DRAFT + "DraftDutyAssign", {"draftSessionId": draft_id, "dutyTypeValue": HAKAM, "date": day(4), "userId": t["ui_target"]})
        out["assignerDraft"].update({"stageOwnDesk": stage_own, "stageOtherDesk": stage_other})
        check(problems, ok(stage_own), f"{flow}/assigner-draft: staging a person of its own desk answered {stage_own}")
        check(problems, stage_other["status"] == 403, f"{flow}/assigner-draft: staging a person of another desk answered {stage_other['status']}, expected 403")
        ui.goto(page, oncall(t["area"], start, "&DraftMode=true"))
        st = page_state(page)
        staged = [c for c in (page.evaluate(CELL_CHIPS_JS, [ROW, day(3)]) or []) if c["user"] == str(t["subject"])]
        out["assignerDraft"].update({"state": brief_state(st), "stagedChip": staged})
        check(problems, str(st["draftId"]) == str(draft_id), f"{flow}/assigner-draft: the page is not in draft {draft_id} (draftId={st['draftId']})")
        check(problems, staged and staged[0]["id"] == "0" and staged[0]["x"],
              f"{flow}/assigner-draft: the staged chip (id 0) of the in-scope person has no x ({staged})")
        ui.shot(page, f"p0_07_{flow}_assigner_draft")
        disc = api(page, DRAFT + "DiscardDraft", {"draftSessionId": draft_id})
        out["assignerDraft"]["discard"] = disc
        check(problems, disc["status"] == 200, f"{flow}/assigner-draft: DiscardDraft answered {disc}")

    # ------------------------------------------------------------------------------------------ trainee: read-only
    with Section(problems, f"{flow}/trainee"):
        page = sess.page(TRAINEE, flow)
        ui.goto(page, oncall(t["area"], start))
        st = page_state(page)
        out["trainee"] = {"state": brief_state(st)}
        culture_ok("trainee", st)
        check(problems, st["readonly"] == "true" and not st["enterDraft"] and st["qeCanAssign"] != "true",
              f"{flow}/trainee: the Trainee's On-Call page is editable ({brief_state(st)})")
        check(problems, st["pickerIds"] == [], f"{flow}/trainee: the Trainee's picker lists {len(st['pickerIds'] or [])} people, expected none")
        check(problems, st["chips"] > 0 and st["chipsWithX"] == 0, f"{flow}/trainee: {st['chipsWithX']} of {st['chips']} duty chips offer removal")

    # ------------------------------------------------------------------------------------------ director viewing another Project's area: read-only
    with Section(problems, f"{flow}/director-other-area"):
        own_duty = api(p2, QUICK_ADD, {"date": day(5), "assigneeId": t["p2_user"], "onDutyType": HAKAM})
        out["director"] = {"p2Duty": own_duty}
        page = sess.page(DIRECTOR, flow)
        ui.goto(page, oncall(t["area"], start))
        home = page_state(page)
        out["director"]["homeArea"] = brief_state(home)
        check(problems, home["readonly"] == "false", f"{flow}/director: control - the Director cannot edit its own area ({brief_state(home)})")
        if not check(problems, str(t["p2_area"]) in home["areaOptions"],
                     f"{flow}/director: the Project-2 area {t['p2_area']} is not selectable ({home['areaOptions']}) - the case cannot be reached"):
            raise RuntimeError("Project-2 area not selectable")
        ui.goto(page, oncall(t["p2_area"], start))
        st = page_state(page)
        chips = page.evaluate(CELL_CHIPS_JS, [ROW, day(5)]) or []
        p2chip = [c for c in chips if c["user"] == str(t["p2_user"])]
        out["director"].update({"otherArea": brief_state(st), "p2Chip": p2chip})
        culture_ok("director", st)
        check(problems, st["areaValue"] == str(t["p2_area"]), f"{flow}/director: the page fell back to area {st['areaValue']!r}")
        check(problems, st["readonly"] == "true" and not st["enterDraft"] and st["qeCanAssign"] != "true",
              f"{flow}/director: another Project's area is editable for the Director ({brief_state(st)})")
        check(problems, st["pickerIds"] == [], f"{flow}/director: the picker lists {st['pickerIds']} in another Project's area, expected none")
        check(problems, p2chip and not p2chip[0]["x"], f"{flow}/director: the Project-2 chip offers removal ({p2chip})")
        ui.shot(page, f"p0_07_{flow}_director_other_area")

    # ------------------------------------------------------------------------------------------ Justice "Make it real" for a candidate of another desk
    with Section(problems, f"{flow}/justice"):
        page = sess.page(ASSIGNER, flow)
        ui.goto(page, oncall(t["area"], start))
        expected = page.evaluate("() => typeof getErrorMessage === 'function' ? getErrorMessage('unauthorized') : null")
        out["justice"] = {"expectedToast": expected}
        check(problems, expected and has_hebrew(expected) == rtl, f"{flow}/justice: the page's 'unauthorized' text {expected!r} is not in the flow's culture")
        page.locator("[data-justice-trigger]").first.click()
        ui.wait_fn(page, "() => document.querySelectorAll('.justice-focus-list__item, .justice-focus-list__empty').length > 0", timeout=30000)
        holes = [h for h in page.evaluate(FOCUS_JS) if h["kind"] == "onduty" and h["duty"] == str(HAKAM)]
        pick, tried = None, []
        for h in holes[:6]:
            with page.expect_response(lambda r: "handler=JusticeEligibility" in r.url, timeout=20000) as ri:
                page.locator(".justice-focus-list__item").nth(h["i"]).click()
            data = ri.value.json() if ri.value.status == 200 else {}
            for c in data.get("candidates") or []:
                company = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (c.get("userId"),))
                if not c.get("hardBlockReason") and not c.get("warnings") and company != t["assigner_desk"] and company in t["area_desks"]:
                    pick = {"hole": h, "userId": c["userId"], "company": company}
                    break
            tried.append({"hole": h, "status": ri.value.status, "candidates": len(data.get("candidates") or [])})
            if pick:
                break
            page.keyboard.press("Escape")       # candidates view -> main view
            ui.wait_fn(page, "() => { const v = document.querySelector('[data-justice-candidates-view]'); return !v || v.hidden; }")
        out["justice"].update({"tried": tried, "pick": pick})
        if not check(problems, pick, f"{flow}/justice: no on-duty hole offers a candidate of another desk ({tried}) - the API case api/assigner covers the write"):
            raise RuntimeError("no out-of-scope candidate")
        uid, date = pick["userId"], pick["hole"]["date"]
        with page.expect_response(lambda r: "handler=JusticePreview" in r.url, timeout=20000):
            page.locator(f'.justice-candidate[data-justice-candidate-user="{uid}"] .justice-candidate__row').click()
        btn = page.locator(f'[data-justice-make-real][data-justice-user="{uid}"]').first
        btn.wait_for(state="visible")
        before = live_duties(uid, date)
        dialogs_before, errors_before = len(sess.dialogs), len(sess.page_errors)
        with page.expect_response(lambda r: QUICK_ADD in r.url, timeout=15000) as rq:
            btn.click()
        status = rq.value.status
        try:
            ui.wait_fn(page, TOAST_HAS_JS, expected, timeout=10000)
            toast_shown = True
        except PlaywrightTimeout:
            toast_shown = False
        after = live_duties(uid, date)
        out["justice"].update({"status": status, "toastShown": toast_shown, "toasts": page.evaluate(TOASTS_JS), "liveBefore": len(before),
                               "liveAfter": len(after), "dialogs": sess.dialogs[dialogs_before:], "pageErrors": sess.page_errors[errors_before:]})
        ui.shot(page, f"p0_07_{flow}_justice")
        check(problems, status == 403, f"{flow}/justice: Make it real for a candidate of another desk answered {status}, expected 403")
        check(problems, toast_shown, f"{flow}/justice: the 403 is not shown as the 'unauthorized' toast ({out['justice']['toasts']})")
        check(problems, len(after) == len(before), f"{flow}/justice: live rows of user {uid} on {date}: {len(before)} -> {len(after)}")
        check(problems, not out["justice"]["dialogs"], f"{flow}/justice: native dialog(s): {out['justice']['dialogs']}")

    # ------------------------------------------------------------------------------------------ remove this week's fixtures
    with Section(problems, f"{flow}/unseed"):
        out["unseed"] = [api(edt_api, DELETE, {"id": i}) for i in seeded if canceled_at(i) is None]
        p2_rows = live_duties(t["p2_user"], day(5))
        out["unseed"] += [api(p2, DELETE, {"id": r["Id"]}) for r in p2_rows]


# ------------------------------------------------------------------------------------------------------------------ run
def run(ctx):
    ids = scn.Ids()
    window = db.clean_window(weeks=3)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    problems, page_errors, dialogs = [], [], []
    tenant = make_second_tenant.ensure_second_tenant(ctx.browser)
    area_desks = [r["Id"] for r in db.q("SELECT c.Id FROM Companies c JOIN Molecules m ON m.Id = c.MoleculeId WHERE m.AreaId = ?", (ids.area,))]
    marks = ",".join("?" for _ in area_desks)
    assigner = db.user_id(ASSIGNER)
    assigner_desk = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (assigner,))
    ui_target = db.user_id(UI_TARGET)
    t = {"window": window, "area": ids.area, "subject": ids.subject, "tenant": tenant, "p2_user": tenant["managerId"], "p2_desk": tenant["deskId"],
         "p2_area": tenant["areaId"], "project1": db.scalar("SELECT ProjectId FROM Areas WHERE Id = ?", (ids.area,)),
         "p1_admin": db.user_id(P1_ADMIN), "assigner": assigner, "assigner_desk": assigner_desk, "area_desks": area_desks,
         "ui_target": ui_target, "ui_target_name": db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (ui_target,)),
         "area_people": sorted(r["Id"] for r in db.q(f"SELECT Id FROM Users WHERE IsActive = 1 AND CompanyId IN ({marks})", tuple(area_desks))),
         "desk_people": sorted(r["Id"] for r in db.q("SELECT Id FROM Users WHERE IsActive = 1 AND CompanyId = ?", (assigner_desk,))),
         "drafts_before": {r["Id"] for r in db.q("SELECT Id FROM DraftSessions")}}
    if None in (ui_target, assigner, t["p1_admin"]) or db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (ui_target,)) == assigner_desk:
        raise RuntimeError(f"the snapshot lacks the personas this test needs (or {UI_TARGET} is on the assigner's desk)")
    duties_before = {r["Id"] for r in db.q("SELECT Id FROM OnDuties")}
    evidence = {"build": ctx.cfg.build_sha, "window": window.record(), "onDutiesBefore": len(duties_before), "draftsBefore": len(t["drafts_before"]),
                "areaDesks": area_desks, "areaPeople": len(t["area_people"]), "assignerDesk": assigner_desk, "deskPeople": len(t["desk_people"]),
                "uiTarget": {"id": ui_target, "company": db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (ui_target,))}}
    sess = Sessions(ctx, page_errors, dialogs)
    p2ctx, p2 = make_second_tenant.login_manager(ctx.browser)
    ctx.track(p2ctx)
    p2.on("pageerror", lambda e: page_errors.append(f"p2: {e}"))

    try:
        api_cases(sess, p2, t, problems, evidence)
        for flow in ("ltr", "rtl"):
            ui_flow(sess, p2, t, flow, problems, evidence)
            ctx.save(f"netlog_{flow}", sess.netlogs(flow))
        with Section(problems, "restore-language"):
            # A page that lives on keeps re-learning its cookie's culture: close the RTL pages first, then make ONE request per persona in
            # the culture it started with (NULL cannot be stored through the app: it goes back to what a plain login stores).
            sess.close_flow("rtl")
            restored = {}
            for persona, before in sess.lang_before.items():
                target = before or sess.lang_login.get(persona)
                page = sess.page(persona, "ltr")
                page.context.add_cookies([{"name": ".AspNetCore.Culture", "value": f"c={target}|uic={target}", "url": ui.base()}])
                ui.goto(page, "/My")
                restored[persona] = {"before": before, "afterLogin": sess.lang_login.get(persona), "target": target,
                                     "after": db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (db.user_id(persona),))}
                check(problems, restored[persona]["after"] == target, f"restore-language: {persona} PreferredLanguage is {restored[persona]['after']!r}, expected {target!r}")
            evidence["preferredLanguage"] = restored
    finally:
        # whatever a failed section left behind: cancel every on-duty row and discard every draft this run created, then count what is left
        with Section(problems, "cleanup"):
            p2_people = {r["Id"] for r in db.q("SELECT Id FROM Users WHERE CompanyId = ?", (t["p2_desk"],))}
            live = [r for r in db.q("SELECT Id, UserId, Date, CanceledAt FROM OnDuties WHERE CanceledAt IS NULL") if r["Id"] not in duties_before]
            evidence["cleanupDuties"] = [{"id": r["Id"], "user": r["UserId"], "date": r["Date"],
                                          "resp": api(p2 if r["UserId"] in p2_people else sess.page(EDITOR, "ltr"), DELETE, {"id": r["Id"]})} for r in live]
            owners = {t["p2_user"]: lambda: p2, assigner: lambda: sess.page(ASSIGNER, "ltr"), t["p1_admin"]: lambda: sess.page(P1_ADMIN, "ltr")}
            drafts = [r for r in db.q("SELECT Id, OwnerUserId FROM DraftSessions WHERE Status = 0") if r["Id"] not in t["drafts_before"]]
            evidence["cleanupDrafts"] = [{"id": r["Id"], "owner": r["OwnerUserId"],
                                          "resp": api(owners[r["OwnerUserId"]](), DRAFT + "DiscardDraft", {"draftSessionId": r["Id"]})
                                          if r["OwnerUserId"] in owners else "no page for this owner"} for r in drafts]
        created = [r for r in db.q("SELECT Id, UserId, Date, Type, CanceledAt, CreatedBy FROM OnDuties") if r["Id"] not in duties_before]
        left_duties = [r for r in created if r["CanceledAt"] is None]
        left_drafts = [r for r in db.q("SELECT Id, OwnerUserId, Status FROM DraftSessions WHERE Status = 0") if r["Id"] not in t["drafts_before"]]
        evidence["onDutiesCreatedByRun"] = created
        evidence["draftsCreatedByRun"] = [r for r in db.q("SELECT Id, OwnerUserId, AreaId, Status FROM DraftSessions") if r["Id"] not in t["drafts_before"]]
        evidence["liveLeftovers"] = {"duties": len(left_duties), "drafts": len(left_drafts)}
        if left_duties or left_drafts:
            problems.append(f"cleanup left {len(left_duties)} live on-duty row(s) and {len(left_drafts)} active draft(s): {left_duties} {left_drafts}")
        if page_errors:
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
        evidence["pageErrors"], evidence["dialogs"] = page_errors[:10], dialogs[:10]
        evidence["problems"] = problems
        ctx.save("evidence", evidence)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "problems": 0, "onDutiesCreated": len(evidence["onDutiesCreatedByRun"]), "liveLeftovers": evidence["liveLeftovers"]}
