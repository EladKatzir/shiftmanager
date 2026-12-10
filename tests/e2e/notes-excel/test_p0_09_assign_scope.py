"""P0-09 (DEF-AES, always on): shift assignment is authorized by the SHIFT TYPE's own scope and job type, in every path.

Always-on fix, so this test has no switch: it must be GREEN on the build with P0-09 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each, each on a FRESH copy).  It runs on the ISOLATED instance and its database only.
Re-runs the BV-12 scenario of ``test_bv12_aes_probe.py`` and adds the brief's browser cases (NT-53, RT-01, RT-06).

The bug (BV-12): ``AssignEmployee`` checked AssignShifts against the CALLER's desk, so the Oren (molecule-1) admin assigned an Ella
(molecule-2) employee into an Ella shift; the new instance was stamped with the caller's desk and Ella's own admin got 403 when clearing it.
Draft Mode accepted any molecule and re-authorized the commit by the committer's desk; ``/Assignments/Manage`` let anyone of the type's
"effective desk" (always the caller's own desk for a molecule type) in, created a per-desk duplicate instance and only offered that desk.

Cases (a failing or crashing section is RECORDED as a problem and the run continues, so a RED run lists everything that is wrong; a harness
safety refusal, ``common.ConfigError``, aborts the run).  Personas: ``moladmin_oren`` (molecule 1, desk Tzafona), ``moladmin_ella``
(molecule 2, desk Hitazmut), ``areaadmin`` (area 1 + molecule 1, desk Tzafona), ``kabar_hir`` (molecule 1, desk Hir), ``deptlead_tz``
(DepartmentLead, desk-scoped AssignShifts on Tzafona; created by ``fixtures/bv11_fixtures.py``).

 API (culture-free, third week of the clean window):
  api/bv12                 Oren assigns the Ella employee into the Ella MORNING shift: 403, no instance, no assignment (DB counts before/after).
  api/draft-enter-foreign  Oren enters a Draft on Ella's molecule: 403, no draft session.
  api/draft-commit-cross   Oren's own-molecule draft holds a cell of an Ella shift type (staged through the API where the build accepts it,
                           else written straight into ``DraftCells`` = "a draft entered before the fix"): the commit reports the cell
                           Unauthorized, applies nothing for it and creates no instance; staging it through the API is refused.
  api/manage-cross         Oren opens ``/Assignments/Manage`` for an Ella shift type: AccessDenied, no instance; a forged POST (antiforgery
                           token of his own session) creates no instance and no assignment.
  api/justice-cross        Justice "make it real" shape (explicit ``shiftInstanceId``) by Oren on an Ella instance with a hole: 403, the hole stays empty.
  api/areaadmin            The AreaAdmin assigns across molecules of its area (Ella shift): 200 + row, the new instance is stamped INSIDE the
                           Ella molecule (R81 class 3); the foreign Oren admin's clear is refused, the owning Ella admin's clear works.
  api/legacy-foreign-clear A legacy mis-stamped Ella instance (fixture, stamped on Oren's desk): Oren's clear is refused, Ella's works.
  api/deptlead             RD-11: the DepartmentLead assigns a person of ANOTHER desk of its molecule to a molecule-wide Alhut shift and to the
                           molecule's null-job-type (shared, "Tech") shift and clears both: 200 each; an Ella shift: 403, no instance.
 UI (LTR en-US on the first week, RTL he-IL on the second; the culture comes from the ``.AspNetCore.Culture`` cookie):
  ella-sheet               RT-01: Ella assigns through the ``+`` sheet (request body + row, instance stamped on her desk) and clears through the sheet.
  ella-sheet-other-desk    Ella clears through the sheet a slot on an instance stamped on ANOTHER desk of her molecule (fixture): 200.
  ella-sheet-legacy        Ella clears through the sheet a slot on a legacy MIS-STAMPED instance (fixture, stamped on Oren's desk): 200.
  ella-draft               RT-06: Enter Draft, stage through the ``+`` sheet, Commit: applied, nothing skipped/unauthorized, instance stamped on her desk.
  manage-other-desk        ``/Assignments/Manage`` by the desk-Hir admin on a Tzafona-stamped instance of an Oren shift (made through the app by
                           the Oren admin; capacity raised by a labelled fixture UPDATE, because Manage counts empty slot rows and every app
                           path that raises capacity also creates them): the picker lists exactly Hir's active non-trainee people, the Add
                           creates the row ON that instance (no duplicate instance).
  manage-outside-scope     The AreaAdmin (desk Tzafona) on an Ella shift: the ``AssignmentManage_DeskOutsideScope`` text (EN / HE from the
                           .resx) instead of the picker, no Add button; a forged POST is refused with the same text and creates no assignment;
                           the instance the GET creates is stamped inside the Ella molecule.
  justice                  Justice "Make it real" by the Oren admin on a hole of his own molecule: the request names THAT instance, 200, the
                           row lands in it; no native dialog, no uncaught page error.

Every persona's stored ``PreferredLanguage`` is put back at the end (asserted).  Every assignment, instance and draft the run creates is removed
again (assignments cleared through the app by an authorized admin and active drafts discarded through the app, then the run's instances - and
their slots - and draft sessions - and their cells - deleted with a labelled ``db.fixture_write``); the run fails when one is left.  The
DepartmentLead persona is the shared harness fixture (``ensure_deptlead``, idempotent) and stays.  Evidence: ``<test>_evidence.json`` and ``<test>_netlog_<flow>.json``.
Opt-in (``DEFAULT = False``): ``run_e2e.py --only "p0_09*"``.
"""
import datetime
import json
import os
import xml.etree.ElementTree as ET

import common
import db
import scn
import ui
from fixtures import bv11_fixtures
from probe_kit import Section, check, has_hebrew, preferred_language, restore_preferred_language, set_culture

TAGS = ("p0-09", "security", "shifts")
DEFAULT = False

OREN, ELLA, AREA, HIR, DEPT = "moladmin_oren", "moladmin_ella", "areaadmin", "kabar_hir", "deptlead_tz"
TABLE = "/Calendar/Table?handler="
ASSIGN, CLEAR = TABLE + "AssignEmployee", TABLE + "ClearAssignment"
CULTURES = {"ltr": "en-US", "rtl": "he-IL"}
OUTSIDE_KEY = "AssignmentManage_DeskOutsideScope"

SHEET = ".bottom-sheet.bottom-sheet--open"
SHEET_CLOSED_JS = "() => { const s = document.querySelector('.bottom-sheet'); return !s || s.hasAttribute('hidden'); }"
CHIP_JS = r"""([row, date, user]) => !!document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"] '
  + '.excel-calendar__assignment[data-user-id="' + user + '"]')"""
NO_CHIP_JS = "(a) => !(" + CHIP_JS + ")(a)"
CELL_CHIPS_JS = r"""([row, date]) => { const c = document.querySelector('.excel-calendar__cell[data-row-id="' + row + '"][data-date="' + date + '"]');
  if (!c) return null;
  return Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => ({ id: a.dataset.assignmentId || null, user: a.dataset.userId || null,
    name: ((a.querySelector('.excel-calendar__assignment-name') || a).textContent || '').trim().slice(0, 40), x: !!a.querySelector('.excel-calendar__remove-btn') })); }"""
PAGE_JS = r"""() => ({ lang: document.documentElement.lang, dir: document.documentElement.dir, path: location.pathname,
  draftId: window.__draftSessionId || null, enterDraft: !!document.getElementById('enterDraftBtn'), commitDraft: !!document.getElementById('commitDraftBtn'),
  readonly: (document.querySelector('.excel-calendar') || {dataset: {}}).dataset.readonly || null })"""
MANAGE_JS = r"""() => { const sel = document.querySelector('select[name="SelectedUserId"]');
  const forms = Array.from(document.querySelectorAll('form')).filter(f => (f.getAttribute('method') || '').toLowerCase() === 'post');
  const add = forms.find(f => f.querySelector('input[name="ShiftTypeId"]') && !(f.getAttribute('action') || '').includes('handler='));
  const err = Array.from(document.querySelectorAll('.card div.small[style*="--danger"]')).map(e => (e.textContent || '').replace(/\s+/g, ' ').trim()).filter(t => t);
  return { path: location.pathname, lang: document.documentElement.lang, dir: document.documentElement.dir,
           picker: sel ? Array.from(sel.options).map(o => o.value).filter(v => v) : null,
           addButton: !!(add && add.querySelector('button[type="submit"]')), addForm: !!add, errors: err,
           assigned: Array.from(document.querySelectorAll('ul.list > li strong')).map(e => (e.textContent || '').trim()) }; }"""
FORGE_MANAGE_JS = r"""async ([uid]) => {
  const forms = Array.from(document.querySelectorAll('form')).filter(f => (f.getAttribute('method') || '').toLowerCase() === 'post');
  const f = forms.find(x => x.querySelector('input[name="ShiftTypeId"]') && !(x.getAttribute('action') || '').includes('handler='));
  if (!f) return { error: 'no add form on the page' };
  const fd = new FormData(f); fd.set('SelectedUserId', String(uid));
  const r = await fetch(location.href, { method: 'POST', body: new URLSearchParams(fd), credentials: 'same-origin' });
  const html = await r.text();
  const doc = new DOMParser().parseFromString(html, 'text/html');
  return { status: r.status, url: r.url.replace(location.origin, ''), redirected: r.redirected,
           errors: Array.from(doc.querySelectorAll('.card div.small[style*="--danger"]')).map(e => (e.textContent || '').replace(/\s+/g, ' ').trim()).filter(t => t),
           picker: !!doc.querySelector('select[name="SelectedUserId"]') }; }"""
FORGE_POST_JS = r"""async ([url, fields]) => {
  const tok = document.querySelector('input[name="__RequestVerificationToken"]');
  const p = new URLSearchParams(fields); if (tok) p.set('__RequestVerificationToken', tok.value);
  const r = await fetch(url, { method: 'POST', body: p, credentials: 'same-origin' });
  return { status: r.status, url: r.url.replace(location.origin, ''), redirected: r.redirected, token: !!tok }; }"""
COMMIT_STASH_JS = r"""() => { if (window.__p009Stash) return; window.__p009Stash = true; const orig = window.fetch;
  window.fetch = async function (input, init) {
    const r = await orig.apply(this, arguments);
    const u = typeof input === 'string' ? input : (input && input.url) || '';
    if (u.indexOf('handler=CommitDraft') >= 0) { try { sessionStorage.setItem('p009-commit', await r.clone().text()); } catch (e) { /* recorded as empty */ } }
    return r; }; }"""
FOCUS_JS = r"""() => Array.from(document.querySelectorAll('.justice-focus-list__item')).map((b, i) => ({
  i: i, kind: b.dataset.justiceHoleKind, date: b.dataset.justiceHoleDate, instance: b.dataset.justiceHoleShiftInstance }))"""


# ------------------------------------------------------------------------------------------------------------------ small helpers
def resx(key, culture):
    """The value of ``key`` in the checkout's English or Hebrew .resx (the harness checkout must hold the key: else ConfigError)."""
    name = "SharedResources.resx" if culture.startswith("en") else "SharedResources.he-IL.resx"
    path = os.path.join(common.WORKTREE_DIR, "Resources", name)
    for d in ET.parse(path).getroot().findall("data"):
        if d.get("name") == key:
            return " ".join((d.findtext("value") or "").split())
    raise common.ConfigError(f"{name} holds no '{key}' - run the harness from a checkout that has it")


def shifts_url(mol, jt, start, extra=""):
    return f"/Calendar/Shifts?Start={start}&Mode=shift&MoleculeId={mol}&JobTypeId={jt}&Tab=0{extra}"


def manage_url(st, date):
    return f"/Assignments/Manage?ShiftTypeId={st}&Date={date}"


def api(page, url, body):
    """POST from the reload-free Shifts page (the reload rule) -> ``{status, json | body}``."""
    if ui.path_of(page.url).split("?")[0] != ui.ACTOR_PAGE:
        ui.goto_actor_page(page, "?Mode=shift&Tab=0")
    return scn.brief(ui.api_post(page, url, body))


def ok(res):
    return res.get("status") == 200 and isinstance(res.get("json"), dict) and res["json"].get("success") is True


def assign(page, st, date, user, **extra):
    """AssignEmployee; when the app asks for an override (busy / eligibility warning) repeat once with its token."""
    body = dict({"shiftTypeId": st, "date": date, "userId": user}, **extra)
    if ui.path_of(page.url).split("?")[0] != ui.ACTOR_PAGE:
        ui.goto_actor_page(page, "?Mode=shift&Tab=0")
    return scn.post_override(page, ASSIGN, body)


def instances(st, date):
    return db.q("SELECT Id, CompanyId, StaffingRequired FROM ShiftInstances WHERE ShiftTypeId = ? AND WorkDate = ? ORDER BY Id", (st, date))


def filled(st, date, user=None):
    sql = ("SELECT sa.Id, sa.UserId, sa.CompanyId AS slotDesk, si.Id AS inst, si.CompanyId AS instDesk FROM ShiftAssignments sa "
           "JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE si.ShiftTypeId = ? AND si.WorkDate = ? AND sa.UserId IS NOT NULL")
    rows = db.q(sql + " ORDER BY sa.Id", (st, date))
    return [r for r in rows if user is None or r["UserId"] == user]


def now_text():
    return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%d %H:%M:%S.%f0")


def fixture_instance(label, st, date, desk, user, staffing=1):
    """A labelled fixture instance stamped on ``desk`` with one slot of ``user`` (the legacy / other-desk shapes the app no longer makes)."""
    _, inst = db.fixture_write(
        "INSERT INTO ShiftInstances (CompanyId, Concurrency, IsDetached, Name, ShiftTypeId, StaffingRequired, UpdatedAt, WorkDate) "
        f"VALUES (?, 0, 0, '', ?, ?, ?, ?) /* {label} */", (desk, st, staffing, now_text(), date), label=label)
    _, slot = db.fixture_write(
        "INSERT INTO ShiftAssignments (CompanyId, CreatedAt, IsTraineeShift, ShiftInstanceId, UserId) "
        f"VALUES (?, ?, 0, ?, ?) /* {label} */", (desk, now_text(), inst, user), label=label)
    return {"instance": inst, "slot": slot, "desk": desk, "user": user, "shiftTypeId": st, "date": date}


class Sessions:
    """One logged-in page per (persona, flow), each with a NetLog, a page-error and a dialog listener; remembers each persona's stored
    ``PreferredLanguage`` before the run and what a plain login stores, for the restore at the end."""

    def __init__(self, ctx, page_errors, dialogs):
        self.ctx, self.page_errors, self.dialogs = ctx, page_errors, dialogs
        self.pages, self.nets, self.lang_before, self.lang_login = {}, {}, {}, {}
        self.section = ""      # the running section, for the page-error record

    def page(self, persona, flow="ltr"):
        key = (persona, flow)
        if key not in self.pages:
            uid = db.user_id(persona)
            self.lang_before.setdefault(persona, preferred_language(uid))
            context = self.ctx.new_context()
            page = ui.login(context, persona)
            self.lang_login.setdefault(persona, preferred_language(uid))
            set_culture(context, CULTURES[flow])      # AFTER the login: the login rewrites the cookie from the stored preference
            tag = f"{persona}/{flow}"
            page.on("pageerror", lambda e, tag=tag, page=page: self.page_errors.append(
                f"{tag}: {e} @ {ui.path_of(page.url)} [{self.section}] " + " | ".join((getattr(e, 'stack', '') or '').splitlines()[1:4])))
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


def sec(sess, problems, name):
    """``probe_kit.Section`` that also tells the page-error listener which section is running."""
    sess.section = name
    return Section(problems, name)


# ------------------------------------------------------------------------------------------------------------------ UI building blocks
def wait_grid_idle(page):
    ui.wait_fn(page, "() => " + ui.GRID_REFRESH_IDLE_EXPR, timeout=20000)


def open_sheet(page, row, date):
    if ui.reveal_row(page, row) != "visible":
        raise RuntimeError(f"row {row} is not visible on {ui.path_of(page.url)}")
    ui.wait_fn(page, SHEET_CLOSED_JS)
    btn = page.locator(ui.cell_selector(row, date) + " .excel-calendar__add-btn").first
    btn.scroll_into_view_if_needed()
    btn.click()
    page.wait_for_selector(SHEET + " .bottom-sheet__content", state="visible")   # the root has no box of its own (fixed children)


def close_sheet(page):
    if page.locator(SHEET).count():
        page.keyboard.press("Escape")
    ui.wait_fn(page, SHEET_CLOSED_JS)


def post_body(resp):
    try:
        return json.loads(common.redact(resp.request.post_data or "{}") or "{}")
    except ValueError:
        return {"unparsed": (resp.request.post_data or "")[:200]}


def resp_json(resp):
    try:
        return resp.json()
    except Exception:  # noqa: BLE001 - recorded as None (a non-JSON answer)
        return None


def click_and_wait_assign(page, click, problems, where):
    """Run ``click`` (which sends AssignEmployee), confirm an override modal once if the app asks, return what was sent and answered."""
    with page.expect_response(lambda r: "handler=AssignEmployee" in r.url, timeout=20000) as ri:
        click()
    first = ri.value
    out = {"status": first.status, "body": post_body(first), "json": resp_json(first)}
    if isinstance(out["json"], dict) and out["json"].get("requiresOverride"):
        with page.expect_response(lambda r: "handler=AssignEmployee" in r.url, timeout=20000) as r2:
            page.locator('.modal--feedback.is-open [data-action="ok"]').click()
        out["override"] = {"status": r2.value.status, "body": post_body(r2.value), "json": resp_json(r2.value)}
        out["status"], out["json"] = r2.value.status, out["override"]["json"]
    check(problems, isinstance(out["json"], dict), f"{where}: AssignEmployee answered no JSON ({out['status']})")
    return out


def sheet_assign(page, row, date, user_id, query, problems, where):
    open_sheet(page, row, date)
    ui.search_select(page, "#bottom-sheet-user-select", query, option_value=str(user_id))
    return click_and_wait_assign(page, lambda: page.locator(SHEET + " .bottom-sheet__action-btn.btn-primary").first.click(), problems, where)


def sheet_remove(page, row, date, name, handler="ClearAssignment"):
    """Clear the chip named ``name`` through the ``+`` sheet's remove button (tap-to-confirm) -> what was sent and answered."""
    open_sheet(page, row, date)
    items = page.locator(SHEET + " .bottom-sheet__assignment-item")
    items.first.wait_for(state="visible")
    item = items.filter(has_text=name).first if items.filter(has_text=name).count() else items.first
    if items.count() != 1 and not items.filter(has_text=name).count():
        raise RuntimeError(f"the sheet of {row} {date} lists no assignment named {name!r}")
    btn = item.locator(".bottom-sheet__remove-btn:not(.bottom-sheet__remove-btn--small)").first
    btn.click()
    page.wait_for_function("(el) => el.dataset.confirming === 'true'", arg=btn.element_handle())
    with page.expect_response(lambda r: f"handler={handler}" in r.url, timeout=20000) as rc:
        btn.click()
    res = {"status": rc.value.status, "body": post_body(rc.value), "json": resp_json(rc.value)}
    if res["status"] == 200 and isinstance(res["json"], dict) and res["json"].get("success"):
        ui.wait_fn(page, SHEET_CLOSED_JS)
    else:
        res["sheetError"] = page.evaluate("() => { const s = document.querySelector('.bottom-sheet--open'); return s ? (s.innerText || '').replace(/\\s+/g, ' ').slice(0, 300) : null; }")
        close_sheet(page)
    return res


# ------------------------------------------------------------------------------------------------------------------ API cases
def api_cases(sess, t, problems, ev):
    w = t["window"]
    d = lambda n: w.d(14 + n)  # noqa: E731 - the third clean week
    oren, ella, area, dept = (sess.page(p) for p in (OREN, ELLA, AREA, DEPT))
    out = ev.setdefault("api", {})

    with sec(sess, problems, "api/preconditions"):
        pre = {"assignShifts": db.q("SELECT u.Email, g.ProjectId, g.AreaId, g.MoleculeId, g.CompanyId, g.JobTypeId FROM Grants g "
                                    "JOIN GrantTypes gt ON gt.Id = g.GrantTypeId JOIN Users u ON u.Id = g.UserId "
                                    "WHERE gt.Key IN ('AssignShifts', 'AdminAccess') AND u.Id IN (?, ?, ?, ?, ?) ORDER BY u.Email, g.Id",
                                    (t["oren"], t["ella"], t["areaadmin"], t["hir"], t["deptlead"])),
               "deptlead": t["deptleadFacts"], "mol2Desks": t["mol2_desks"]}
        out["preconditions"] = pre
        check(problems, not any(r["Email"].lower() == "moladmin.oren@test" and r["MoleculeId"] not in (None, t["mol"]) for r in pre["assignShifts"]),
              f"api/preconditions: the Oren admin holds AssignShifts outside molecule {t['mol']}: {pre['assignShifts']}")
        check(problems, (t["deptleadFacts"] or {}).get("roleTemplateKey") == "DepartmentLead",
              f"api/preconditions: the DepartmentLead persona is not set up ({t['deptleadFacts']})")

    with sec(sess, problems, "api/bv12"):
        st, date, user = t["st_m2_morning"], d(1), t["emp_hit"]
        before_i, before_f = instances(st, date), filled(st, date)
        res = api(oren, ASSIGN, {"shiftTypeId": st, "date": date, "userId": user})
        after_i, after_f = instances(st, date), filled(st, date)
        out["bv12"] = {"shiftTypeId": st, "date": date, "assignee": user, "resp": res, "instancesBefore": len(before_i), "instancesAfter": after_i,
                       "filledBefore": len(before_f), "filledAfter": after_f}
        check(problems, res["status"] == 403, f"api/bv12: the Oren admin assigning into an Ella shift answered {res['status']}, expected 403")
        check(problems, len(after_i) == len(before_i), f"api/bv12: shift instances of ({st}, {date}): {len(before_i)} -> {after_i}")
        check(problems, len(after_f) == len(before_f), f"api/bv12: assignments of ({st}, {date}): {len(before_f)} -> {after_f}")

    with sec(sess, problems, "api/draft-enter-foreign"):
        res = api(oren, TABLE + "EnterDraft", {"moleculeId": t["mol2"], "jobTypeId": t["jt"], "weekStart": d(0), "weekEnd": d(6)})
        made = [r for r in db.q("SELECT Id, MoleculeId, Status FROM DraftSessions WHERE OwnerUserId = ?", (t["oren"],)) if r["Id"] not in t["drafts_before"]
                and r["MoleculeId"] == t["mol2"]]
        out["draftEnterForeign"] = {"resp": res, "newDrafts": made}
        check(problems, res["status"] == 403, f"api/draft-enter-foreign: the Oren admin entering a draft on Ella's molecule answered {res['status']}, expected 403")
        check(problems, not made, f"api/draft-enter-foreign: draft session(s) created on molecule {t['mol2']}: {made}")

    with sec(sess, problems, "api/draft-commit-cross"):
        st, date, user = t["st_m2_afternoon"], d(2), t["emp_hit"]
        o = out.setdefault("draftCommitCross", {"shiftTypeId": st, "date": date})
        enter = api(oren, TABLE + "EnterDraft", {"moleculeId": t["mol"], "jobTypeId": t["jt"], "weekStart": d(0), "weekEnd": d(6)})
        draft_id = (enter.get("json") or {}).get("draftSessionId")
        o["enter"] = enter
        if not check(problems, ok(enter) and draft_id, f"api/draft-commit-cross: the Oren admin could not enter a draft on his own molecule ({enter})"):
            raise RuntimeError("no draft session")
        stage = api(oren, ASSIGN, {"shiftTypeId": st, "date": date, "userId": user, "draftSessionId": draft_id})
        o["stageViaApi"] = stage
        check(problems, stage["status"] in (403, 404), f"api/draft-commit-cross: staging an Ella shift into the Oren draft answered {stage['status']}, expected 403/404")
        cell = db.q("SELECT Id, StagedUserIds FROM DraftCells WHERE DraftSessionId = ? AND ShiftTypeId = ? AND WorkDate = ?", (draft_id, st, date))
        if cell:
            o["stagedVia"] = "api"
        else:     # the shape of a draft staged before the fix and committed after it
            label = db.qa_label("p009-draftcell")
            db.fixture_write("INSERT INTO DraftCells (DraftSessionId, ShiftTypeId, WorkDate, BaselineUserIds, StagedUserIds, BaselineTrainees, StagedTrainees) "
                             f"VALUES (?, ?, ?, '', ?, '', '') /* {label} */", (draft_id, st, date, str(user)), label=label)
            o["stagedVia"] = "fixture DraftCells row (" + label + ")"
        before_i = instances(st, date)
        commit = api(oren, TABLE + "CommitDraft", {"draftSessionId": draft_id})
        j = commit.get("json") or {}
        unauth = [c for c in j.get("unauthorized") or [] if c.get("date") == date]
        applied = [c for c in j.get("applied") or [] if c.get("date") == date]
        after_i, after_f = instances(st, date), filled(st, date, user)
        o.update({"commit": commit, "unauthorizedForCell": unauth, "appliedForCell": applied, "instancesBefore": len(before_i), "instancesAfter": after_i,
                  "filledAfter": after_f, "draftStatus": db.scalar("SELECT Status FROM DraftSessions WHERE Id = ?", (draft_id,))})
        check(problems, commit["status"] == 200, f"api/draft-commit-cross: CommitDraft answered {commit['status']}")
        check(problems, unauth and not applied, f"api/draft-commit-cross: the Ella cell is not reported Unauthorized (unauthorized={j.get('unauthorized')}, applied={j.get('applied')})")
        check(problems, len(after_i) == len(before_i), f"api/draft-commit-cross: the commit created an instance of ({st}, {date}): {after_i}")
        check(problems, not after_f, f"api/draft-commit-cross: the commit assigned {user} into the Ella shift: {after_f}")

    with sec(sess, problems, "api/manage-cross"):
        st, date = t["st_m2_night"], d(3)
        o = out.setdefault("manageCross", {"shiftTypeId": st, "date": date})
        before_i = instances(st, date)
        resp = ui.goto(oren, manage_url(st, date), expect_ok=False)
        o["get"] = {"http": resp.status if resp else None, "landedOn": ui.path_of(oren.url), "instancesAfterGet": instances(st, date)}
        check(problems, ui.path_of(oren.url).lower() == "/accessdenied", f"api/manage-cross: the Oren admin opening Manage for an Ella shift landed on {ui.path_of(oren.url)}, expected /AccessDenied")
        check(problems, len(o["get"]["instancesAfterGet"]) == len(before_i), f"api/manage-cross: the GET created an instance: {o['get']['instancesAfterGet']}")
        ui.goto_actor_page(oren, "?Mode=shift&Tab=0")
        forged = oren.evaluate(FORGE_POST_JS, [manage_url(st, date), {"Date": date, "ShiftTypeId": str(st), "SelectedUserId": str(t["emp_hit"])}])
        o["forgedPost"] = {**forged, "instancesAfter": instances(st, date), "filledAfter": filled(st, date)}
        check(problems, forged.get("token"), "api/manage-cross: no antiforgery token on the Shifts page - the forged POST proves nothing")
        check(problems, len(o["forgedPost"]["instancesAfter"]) == len(before_i) and not o["forgedPost"]["filledAfter"],
              f"api/manage-cross: the forged POST wrote: instances {o['forgedPost']['instancesAfter']}, assignments {o['forgedPost']['filledAfter']}")

    with sec(sess, problems, "api/justice-cross"):
        st, date = t["st_m2_morning"], d(4)
        o = out.setdefault("justiceCross", {"shiftTypeId": st, "date": date})
        setup = api(ella, TABLE + "EnsureShiftInstance", {"shiftTypeId": st, "date": date, "staffingRequired": 1})
        inst = (setup.get("json") or {}).get("instanceId")
        o["setup"] = setup
        if not check(problems, ok(setup) and inst, f"api/justice-cross: setup - the Ella admin could not create her own instance ({setup})"):
            raise RuntimeError("no Ella instance")
        res = api(oren, ASSIGN, {"shiftTypeId": st, "date": date, "userId": t["emp_hit"], "shiftInstanceId": inst})
        o.update({"instance": inst, "resp": res, "filledAfter": filled(st, date)})
        check(problems, res["status"] == 403, f"api/justice-cross: the Oren admin filling Ella's instance {inst} answered {res['status']}, expected 403")
        check(problems, not o["filledAfter"], f"api/justice-cross: the hole was filled: {o['filledAfter']}")

    with sec(sess, problems, "api/areaadmin"):
        st, date, user = t["st_m2_afternoon"], d(5), t["emp_hit"]
        o = out.setdefault("areaAdmin", {"shiftTypeId": st, "date": date, "assignee": user})
        res = assign(area, st, date, user)
        rows = filled(st, date, user)
        o.update({"resp": res, "rows": rows, "instances": instances(st, date)})
        check(problems, ok(res) and rows, f"api/areaadmin: the AreaAdmin assigning across molecules of its area answered {res}")
        if rows:
            check(problems, rows[-1]["instDesk"] in t["mol2_desks"],
                  f"api/areaadmin: the new instance is stamped on desk {rows[-1]['instDesk']}, outside the Ella molecule's desks {t['mol2_desks']}")
            o["orenClear"] = api(oren, CLEAR, {"assignmentId": rows[-1]["Id"]})
            check(problems, o["orenClear"]["status"] == 403, f"api/areaadmin: the foreign Oren admin clearing the Ella slot answered {o['orenClear']['status']}, expected 403")
            if filled(st, date, user):
                o["ellaClear"] = api(ella, CLEAR, {"assignmentId": rows[-1]["Id"]})
                check(problems, ok(o["ellaClear"]) and not filled(st, date, user), f"api/areaadmin: the owning Ella admin could not clear it ({o['ellaClear']})")

    with sec(sess, problems, "api/legacy-foreign-clear"):
        st, date, user = t["st_m2_night"], d(6), t["hit3"]
        fx = fixture_instance(t["label"], st, date, t["desk1"], user)
        o = out.setdefault("legacyForeignClear", {"fixture": fx})
        o["orenClear"] = api(oren, CLEAR, {"assignmentId": fx["slot"]})
        o["afterOren"] = filled(st, date, user)
        check(problems, o["orenClear"]["status"] == 403, f"api/legacy-foreign-clear: the Oren admin clearing a mis-stamped Ella slot answered {o['orenClear']['status']}, expected 403")
        if o["afterOren"]:
            o["ellaClear"] = api(ella, CLEAR, {"assignmentId": fx["slot"]})
            check(problems, ok(o["ellaClear"]) and not filled(st, date, user), f"api/legacy-foreign-clear: the owning Ella admin could not clear it ({o['ellaClear']})")

    with sec(sess, problems, "api/deptlead"):
        o = out.setdefault("deptLead", {})
        for name, st, date in (("moleculeWideAlhut", t["st_afternoon"], d(1)), ("moleculeNullJobType", t["st_shared"], d(3))):
            res = assign(dept, st, date, t["hir_user"])
            rows = filled(st, date, t["hir_user"])
            o[name] = {"shiftTypeId": st, "date": date, "assignee": t["hir_user"], "resp": res, "rows": rows}
            check(problems, ok(res) and rows, f"api/deptlead: the DepartmentLead assigning a person of another desk of its molecule ({name}) answered {res}")
            if rows:
                o[name]["clear"] = api(dept, CLEAR, {"assignmentId": rows[-1]["Id"]})
                check(problems, ok(o[name]["clear"]) and not filled(st, date, t["hir_user"]), f"api/deptlead: the DepartmentLead could not clear its own {name} assignment ({o[name]['clear']})")
        st, date = t["st_m2_morning"], d(6)
        before_i = instances(st, date)
        res = api(dept, ASSIGN, {"shiftTypeId": st, "date": date, "userId": t["emp_hit"]})
        o["otherMolecule"] = {"shiftTypeId": st, "date": date, "resp": res, "instancesAfter": instances(st, date), "filledAfter": filled(st, date)}
        check(problems, res["status"] == 403, f"api/deptlead: the DepartmentLead assigning into an Ella shift answered {res['status']}, expected 403")
        check(problems, len(o["otherMolecule"]["instancesAfter"]) == len(before_i) and not o["otherMolecule"]["filledAfter"],
              f"api/deptlead: the refused write left {o['otherMolecule']['instancesAfter']} / {o['otherMolecule']['filledAfter']}")


# ------------------------------------------------------------------------------------------------------------------ UI flows
def ui_flow(sess, t, flow, problems, ev):
    rtl = flow == "rtl"
    off = 7 if rtl else 0
    day = lambda n: t["window"].d(off + n)  # noqa: E731
    start = day(0)
    out = ev.setdefault(flow, {"start": start})
    culture = CULTURES[flow]

    def culture_ok(where, st):
        return check(problems, (st.get("lang") or "").startswith("he") == rtl and (st.get("dir") == "rtl") == rtl,
                     f"{flow}/{where}: page lang/dir is {st.get('lang')!r}/{st.get('dir')!r}, the flow is {culture}")

    # -------------------------------------------------------------------------------- RT-01: Ella assigns and clears through the + sheet
    with sec(sess, problems, f"{flow}/ella-sheet"):
        page = sess.page(ELLA, flow)
        ui.goto(page, shifts_url(t["mol2"], t["jt"], start))
        st_page = page.evaluate(PAGE_JS)
        culture_ok("ella-sheet", st_page)
        st, date, user, row = t["st_m2_afternoon"], day(1), t["emp_hit"], f"shift-{t['st_m2_afternoon']}"
        o = out.setdefault("ellaSheet", {"shiftTypeId": st, "date": date, "page": st_page})
        res = sheet_assign(page, row, date, user, t["emp_hit_name"], problems, f"{flow}/ella-sheet")
        rows = filled(st, date, user)
        o.update({"assign": res, "rows": rows})
        check(problems, res["status"] == 200 and (res["json"] or {}).get("success") is True and res["body"].get("shiftTypeId") == st
              and res["body"].get("userId") == user and rows,
              f"{flow}/ella-sheet: the + sheet assign sent {res['body']} and got {res['status']} {res['json']}; rows {rows}")
        if rows:
            check(problems, rows[-1]["instDesk"] == t["ella_desk"], f"{flow}/ella-sheet: the new instance is stamped on desk {rows[-1]['instDesk']}, expected Ella's desk {t['ella_desk']}")
            ui.wait_fn(page, CHIP_JS, [row, date, str(user)], timeout=20000)
            wait_grid_idle(page)
            o["chips"] = page.evaluate(CELL_CHIPS_JS, [row, date])
            rem = sheet_remove(page, row, date, t["emp_hit_name"])
            o["clear"] = {**rem, "filledAfter": filled(st, date, user)}
            check(problems, rem["status"] == 200 and (rem["json"] or {}).get("success") is True and not o["clear"]["filledAfter"],
                  f"{flow}/ella-sheet: the + sheet clear answered {rem['status']} {rem['json']} (left {o['clear']['filledAfter']})")
            if rem["status"] == 200:
                ui.wait_fn(page, NO_CHIP_JS, [row, date, str(user)], timeout=20000)
        ui.shot(page, f"p0_09_{flow}_ella_sheet")

    # -------------------------------------------------------------------------------- clears through the sheet on other desks' / mis-stamped instances
    for case, st, n, desk, user, name_key in (("ella-sheet-other-desk", t["st_m2_night"], 2, t["gap_desk"], t["gap_user"], "gap_user_name"),
                                              ("ella-sheet-legacy", t["st_m2_morning"], 3, t["desk1"], t["hit2"], "hit2_name")):
        with sec(sess, problems, f"{flow}/{case}"):
            page = sess.page(ELLA, flow)
            date, row = day(n), f"shift-{st}"
            fx = fixture_instance(t["label"], st, date, desk, user)
            ui.goto(page, shifts_url(t["mol2"], t["jt"], start))
            o = out.setdefault(case, {"fixture": fx})
            o["chipsBefore"] = page.evaluate(CELL_CHIPS_JS, [row, date])
            if not check(problems, any(c["user"] == str(user) for c in o["chipsBefore"] or []),
                         f"{flow}/{case}: Ella's board does not show the fixture slot of user {user} on {date} ({o['chipsBefore']})"):
                raise RuntimeError("fixture slot not rendered")
            rem = sheet_remove(page, row, date, t[name_key])
            o["clear"] = {**rem, "filledAfter": filled(st, date, user)}
            check(problems, rem["status"] == 200 and (rem["json"] or {}).get("success") is True and not o["clear"]["filledAfter"],
                  f"{flow}/{case}: Ella clearing the slot on an instance stamped on desk {desk} answered {rem['status']} {rem['json']}"
                  f"{' / ' + rem['sheetError'] if rem.get('sheetError') else ''} (left {o['clear']['filledAfter']})")
            ui.shot(page, f"p0_09_{flow}_{case.replace('-', '_')}")

    # -------------------------------------------------------------------------------- RT-06: a same-molecule draft commit works as today
    with sec(sess, problems, f"{flow}/ella-draft"):
        page = sess.page(ELLA, flow)
        st, date, user, row = t["st_m2_afternoon"], day(4), t["emp_hit"], f"shift-{t['st_m2_afternoon']}"
        ui.goto(page, shifts_url(t["mol2"], t["jt"], start))
        o = out.setdefault("ellaDraft", {"shiftTypeId": st, "date": date})
        with page.expect_response(lambda r: "handler=EnterDraft" in r.url, timeout=20000) as re_:
            page.locator("#enterDraftBtn").click()
        o["enter"] = {"status": re_.value.status, "body": post_body(re_.value)}
        page.wait_for_url("**DraftMode=true**", timeout=20000)
        page.wait_for_load_state("networkidle")
        draft = page.evaluate(PAGE_JS)
        o["draftPage"] = draft
        if not check(problems, draft["draftId"] and draft["commitDraft"], f"{flow}/ella-draft: the page is not in Draft Mode after Enter ({draft})"):
            raise RuntimeError("not in draft mode")
        res = sheet_assign(page, row, date, user, t["emp_hit_name"], problems, f"{flow}/ella-draft")
        o["stage"] = res
        check(problems, res["status"] == 200 and (res["json"] or {}).get("draft") is True and str(res["body"].get("draftSessionId")) == str(draft["draftId"]),
              f"{flow}/ella-draft: staging through the sheet sent {res['body']} and got {res['status']} {res['json']}")
        check(problems, not filled(st, date, user), f"{flow}/ella-draft: staging wrote live: {filled(st, date, user)}")
        ui.wait_fn(page, CHIP_JS, [row, date, str(user)], timeout=20000)
        wait_grid_idle(page)
        # the page navigates away as soon as a clean commit answers, which discards the response body: the page's own fetch keeps a
        # copy in sessionStorage (same origin, survives the navigation) BEFORE the page's code reads the answer
        page.evaluate(COMMIT_STASH_JS)
        with page.expect_response(lambda r: "handler=CommitDraft" in r.url, timeout=30000) as rc:
            page.locator("#commitDraftBtn").click()
        page.wait_for_url(lambda u: "DraftMode=true" not in u, timeout=20000)
        page.wait_for_load_state("networkidle")
        stash = page.evaluate("() => { const t = sessionStorage.getItem('p009-commit'); sessionStorage.removeItem('p009-commit'); return t; }")
        try:
            cj = json.loads(stash) if stash else {}
        except ValueError:
            cj = {"unparsed": stash[:200]}
        o["commit"] = {"status": rc.value.status, "json": cj}
        check(problems, rc.value.status == 200 and cj.get("success") is True and cj.get("appliedCount", 0) >= 1
              and not cj.get("skipped") and not cj.get("unauthorized") and not cj.get("issues"),
              f"{flow}/ella-draft: the commit answered {rc.value.status} {cj}")
        rows = filled(st, date, user)
        o["rows"] = rows
        check(problems, rows and rows[-1]["instDesk"] == t["ella_desk"], f"{flow}/ella-draft: after the commit the rows are {rows}, expected one on Ella's desk {t['ella_desk']}")
        ui.shot(page, f"p0_09_{flow}_ella_draft_committed")

    # -------------------------------------------------------------------------------- Manage: the desk-Hir admin on a Tzafona-stamped instance
    with sec(sess, problems, f"{flow}/manage-other-desk"):
        st, date = t["st_night"], day(5)
        o = out.setdefault("manageOtherDesk", {"shiftTypeId": st, "date": date})
        setup = assign(sess.page(OREN), st, date, t["subject"])
        inst_rows = instances(st, date)
        o["setup"] = {"resp": setup, "instances": inst_rows}
        if not check(problems, ok(setup) and len(inst_rows) == 1 and inst_rows[0]["CompanyId"] == t["desk1"],
                     f"{flow}/manage-other-desk: setup - the Oren admin's assign did not make one Tzafona instance ({setup}, {inst_rows})"):
            raise RuntimeError("no Tzafona instance")
        inst = inst_rows[0]["Id"]
        db.fixture_write("UPDATE ShiftInstances SET StaffingRequired = 2 WHERE Id = ?", (inst,), label=t["label"])
        page = sess.page(HIR, flow)
        ui.goto(page, manage_url(st, date))
        ms = page.evaluate(MANAGE_JS)
        culture_ok("manage-other-desk", ms)
        expected = t["hir_desk_people"]
        picker = sorted(int(v) for v in ms["picker"] or [])
        o.update({"instance": inst, "state": {k: v for k, v in ms.items() if k != "picker"}, "pickerCount": len(picker),
                  "pickerMissing": sorted(set(expected) - set(picker)), "pickerExtra": sorted(set(picker) - set(expected))})
        check(problems, ms["path"].lower() == "/assignments/manage" and ms["picker"] is not None and ms["addButton"],
              f"{flow}/manage-other-desk: the desk-Hir admin got no picker / Add button ({o['state']})")
        check(problems, not o["pickerMissing"] and not o["pickerExtra"],
              f"{flow}/manage-other-desk: picker != active non-trainee people of desk {t['desk2']}: missing {o['pickerMissing'][:8]}, extra {o['pickerExtra'][:8]}")
        check(problems, not any(t["outside_msg"][c] in " ".join(ms["errors"]) for c in t["outside_msg"]),
              f"{flow}/manage-other-desk: the desk-outside-scope message is shown ({ms['errors']})")
        if ms["picker"] is not None and str(t["hir_user"]) in (ms["picker"] or []):
            ui.search_select(page, "#SelectedUserId", t["hir_user_name"], option_value=str(t["hir_user"]))
            with page.expect_navigation(wait_until="domcontentloaded", timeout=20000):
                page.locator('form:has(select[name="SelectedUserId"]) button[type="submit"]').first.click()
            page.wait_for_load_state("networkidle")
            after = page.evaluate(MANAGE_JS)
            rows = filled(st, date, t["hir_user"])
            o["post"] = {"landedOn": ui.path_of(page.url), "errors": after["errors"], "assigned": after["assigned"], "rows": rows,
                         "instancesAfter": instances(st, date)}
            check(problems, rows and rows[-1]["inst"] == inst and rows[-1]["slotDesk"] == t["desk2"],
                  f"{flow}/manage-other-desk: the Add did not create the row on instance {inst} with desk {t['desk2']} ({rows}; page errors {after['errors']})")
            check(problems, len(o["post"]["instancesAfter"]) == 1, f"{flow}/manage-other-desk: a duplicate instance exists: {o['post']['instancesAfter']}")
        else:
            problems.append(f"{flow}/manage-other-desk: the picker does not offer {t['hir_user']} - the Add cannot be driven")
        ui.shot(page, f"p0_09_{flow}_manage_other_desk")

    # -------------------------------------------------------------------------------- Manage: an assigner whose active desk is outside the type's scope
    with sec(sess, problems, f"{flow}/manage-outside-scope"):
        st, date = t["st_m2_afternoon"], day(5)
        o = out.setdefault("manageOutsideScope", {"shiftTypeId": st, "date": date, "expectedText": t["outside_msg"][culture]})
        page = sess.page(AREA, flow)
        ui.goto(page, manage_url(st, date))
        ms = page.evaluate(MANAGE_JS)
        culture_ok("manage-outside-scope", ms)
        o["state"] = ms
        o["instancesAfterGet"] = instances(st, date)
        check(problems, ms["path"].lower() == "/assignments/manage", f"{flow}/manage-outside-scope: the AreaAdmin landed on {ms['path']}")
        check(problems, t["outside_msg"][culture] in ms["errors"],
              f"{flow}/manage-outside-scope: the page does not show the {culture} '{OUTSIDE_KEY}' text ({ms['errors']})")
        check(problems, has_hebrew(" ".join(ms["errors"])) == rtl, f"{flow}/manage-outside-scope: the message language does not match {culture} ({ms['errors']})")
        check(problems, ms["picker"] is None and not ms["addButton"], f"{flow}/manage-outside-scope: a picker ({len(ms['picker'] or [])} people) or the Add button is offered")
        check(problems, o["instancesAfterGet"] and all(i["CompanyId"] in t["mol2_desks"] for i in o["instancesAfterGet"]),
              f"{flow}/manage-outside-scope: the instance(s) of ({st}, {date}) are stamped outside the Ella molecule: {o['instancesAfterGet']}")
        forged = page.evaluate(FORGE_MANAGE_JS, [t["subject2"]])
        o["forgedPost"] = dict(forged)
        o["forgedPost"]["showsMessage"] = t["outside_msg"][culture] in (forged.get("errors") or [])
        o["forgedPost"]["filledAfter"] = filled(st, date)
        check(problems, forged.get("status") == 200 and o["forgedPost"]["showsMessage"] and not forged.get("picker"),
              f"{flow}/manage-outside-scope: the forged POST answered {forged.get('status')} {forged.get('url')} without the refusal text or with a picker"
              f" (errors {forged.get('errors')}, picker {forged.get('picker')}{', ' + forged['error'] if forged.get('error') else ''})")
        check(problems, not o["forgedPost"]["filledAfter"], f"{flow}/manage-outside-scope: the forged POST assigned: {o['forgedPost']['filledAfter']}")
        ui.shot(page, f"p0_09_{flow}_manage_outside_scope")

    # -------------------------------------------------------------------------------- Justice "Make it real" on an own-molecule hole (explicit instance)
    with sec(sess, problems, f"{flow}/justice"):
        st, date = t["st_afternoon"], day(6)
        o = out.setdefault("justice", {"shiftTypeId": st, "date": date})
        page = sess.page(OREN, flow)
        setup = api(page, TABLE + "EnsureShiftInstance", {"shiftTypeId": st, "date": date, "staffingRequired": 1})
        inst = (setup.get("json") or {}).get("instanceId")
        o["setup"] = setup
        if not check(problems, ok(setup) and inst, f"{flow}/justice: setup - the Oren admin could not create the hole ({setup})"):
            raise RuntimeError("no hole")
        ui.goto(page, shifts_url(t["mol"], t["jt"], start))
        culture_ok("justice", page.evaluate(PAGE_JS))
        page.locator("[data-justice-trigger]").first.click()
        ui.wait_fn(page, "() => document.querySelectorAll('.justice-focus-list__item, .justice-focus-list__empty').length > 0", timeout=30000)
        holes = [h for h in page.evaluate(FOCUS_JS) if h["kind"] == "shift" and h["instance"] == str(inst)]
        o["focusItem"] = holes
        if not check(problems, holes, f"{flow}/justice: the focus list has no item for instance {inst} ({page.evaluate(FOCUS_JS)[:8]})"):
            raise RuntimeError("hole not listed")
        with page.expect_response(lambda r: "handler=JusticeEligibility" in r.url, timeout=20000) as ri:
            page.locator(".justice-focus-list__item").nth(holes[0]["i"]).click()
        data = ri.value.json() if ri.value.status == 200 else {}
        usable = [c for c in data.get("candidates") or [] if not c.get("isHardBlocked")]
        pick = next((c for c in usable if not c.get("warnings")), usable[0] if usable else None)
        o["candidates"] = {"status": ri.value.status, "count": len(data.get("candidates") or []), "pick": pick and pick.get("userId")}
        if not check(problems, pick, f"{flow}/justice: no unblocked candidate for the hole ({o['candidates']})"):
            raise RuntimeError("no candidate")
        uid = pick["userId"]
        with page.expect_response(lambda r: "handler=JusticePreview" in r.url, timeout=20000):
            page.locator(f'.justice-candidate[data-justice-candidate-user="{uid}"] .justice-candidate__row').click()
        btn = page.locator(f'[data-justice-make-real][data-justice-user="{uid}"]').first
        btn.wait_for(state="visible")
        dialogs_before, errors_before = len(sess.dialogs), len(sess.page_errors)
        res = click_and_wait_assign(page, btn.click, problems, f"{flow}/justice")
        rows = [r for r in filled(st, date, uid) if r["inst"] == inst]
        o.update({"makeReal": res, "rows": rows, "dialogs": sess.dialogs[dialogs_before:], "pageErrors": sess.page_errors[errors_before:]})
        check(problems, res["body"].get("shiftInstanceId") == inst, f"{flow}/justice: Make it real did not name instance {inst} ({res['body']})")
        check(problems, res["status"] == 200 and (res["json"] or {}).get("success") is True and rows,
              f"{flow}/justice: Make it real answered {res['status']} {res['json']}; rows in instance {inst}: {rows}")
        check(problems, not o["dialogs"], f"{flow}/justice: native dialog(s): {o['dialogs']}")
        ui.shot(page, f"p0_09_{flow}_justice")


# ------------------------------------------------------------------------------------------------------------------ cleanup
def cleanup(sess, t, ev, problems):
    """Clear every live assignment the run created through the app (the owning molecule's admin; the other one only if that fails), discard the
    run's active drafts, then delete the run's instances (and their slots) with a labelled fixture DELETE; count what is left."""
    out = ev.setdefault("cleanup", {"clears": [], "drafts": [], "deletedInstances": []})
    owners = {t["mol"]: (OREN, ELLA), t["mol2"]: (ELLA, OREN)}
    rows = db.q("SELECT sa.Id, sa.UserId, si.Id AS inst, st.MoleculeId FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId "
                "JOIN ShiftTypes st ON st.Id = si.ShiftTypeId WHERE sa.UserId IS NOT NULL AND (si.Id > ? OR sa.Id > ?)", (t["inst_max"], t["slot_max"]))
    for r in rows:
        for who in owners.get(r["MoleculeId"], (OREN, ELLA)):
            res = api(sess.page(who), CLEAR, {"assignmentId": r["Id"]})
            out["clears"].append({"assignment": r["Id"], "by": who, "status": res["status"]})
            if ok(res):
                break
    pages = {t["oren"]: OREN, t["ella"]: ELLA}
    for r in db.q("SELECT Id, OwnerUserId FROM DraftSessions WHERE Status = 0"):
        if r["Id"] not in t["drafts_before"] and r["OwnerUserId"] in pages:
            out["drafts"].append({"id": r["Id"], "resp": api(sess.page(pages[r["OwnerUserId"]]), TABLE + "DiscardDraft", {"draftSessionId": r["Id"]})})
    for r in db.q("SELECT Id FROM ShiftInstances WHERE Id > ? ORDER BY Id", (t["inst_max"],)):
        n, _ = db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (r["Id"],), label=t["label"])
        out["deletedInstances"].append({"id": r["Id"], "rows": n})
    # the run's draft sessions (committed / discarded through the app above) and their cells (ON DELETE CASCADE)
    out["deletedDrafts"] = []
    for r in db.q("SELECT Id, OwnerUserId, Status FROM DraftSessions ORDER BY Id"):
        if r["Id"] not in t["drafts_before"]:
            n, _ = db.fixture_write("DELETE FROM DraftSessions WHERE Id = ?", (r["Id"],), label=t["label"])
            out["deletedDrafts"].append({**r, "rows": n})
    left = {"instances": db.count("ShiftInstances", "Id > ?", (t["inst_max"],)),
            "assignments": db.count("ShiftAssignments", "Id > ?", (t["slot_max"],)),
            "liveOnOldInstances": db.count("ShiftAssignments", "Id <= ? AND UserId IS NOT NULL", (t["slot_max"],)) - t["live_old"],
            "drafts": len([r for r in db.q("SELECT Id FROM DraftSessions") if r["Id"] not in t["drafts_before"]])}
    out["left"] = left
    if any(left.values()):
        problems.append(f"cleanup left rows behind: {left}")


# ------------------------------------------------------------------------------------------------------------------ run
def run(ctx):
    ids = scn.Ids()
    window = db.clean_window(weeks=3)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    problems, page_errors, dialogs = [], [], []
    deptlead = bv11_fixtures.ensure_deptlead(ctx.browser)

    def st_of(mol, jt, key):
        return db.scalar("SELECT Id FROM ShiftTypes WHERE MoleculeId = ? AND JobTypeId IS ? AND Key = ?", (mol, jt, key))

    def uid(email):
        return db.user_id(email)

    def name(user_id):
        return db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (user_id,))

    hir_desk = ids.desk2
    t = {"window": window, "mol": ids.mol, "mol2": ids.mol2, "jt": ids.jt, "desk1": ids.desk, "desk2": hir_desk,
         "oren": uid(OREN), "ella": uid(ELLA), "areaadmin": uid(AREA), "hir": uid(HIR), "deptlead": uid(DEPT), "deptleadFacts": deptlead,
         "st_afternoon": ids.st_afternoon, "st_night": ids.st_night, "st_m2_morning": ids.st_m2_morning,
         "st_m2_afternoon": st_of(ids.mol2, ids.jt, "AFTERNOON"), "st_m2_night": st_of(ids.mol2, ids.jt, "NIGHT"),
         "st_shared": st_of(ids.mol, None, "CUSTOM_TACTICAL_MORNING"),
         "emp_hit": ids.other_molecule_user, "gap_user": uid("alhut1.gap@test"), "hit2": uid("alhut2.hitazmut@test"), "hit3": uid("alhut3.hitazmut@test"),
         "hir_user": uid("emp.hir.alhut@test"), "subject": ids.subject, "subject2": ids.subject2,
         "gap_desk": db.scalar("SELECT Id FROM Companies WHERE Name = 'GAP' AND MoleculeId = ?", (ids.mol2,)),
         "mol2_desks": [r["Id"] for r in db.q("SELECT Id FROM Companies WHERE MoleculeId = ? ORDER BY Id", (ids.mol2,))],
         "hir_desk_people": sorted(r["Id"] for r in db.q("SELECT Id FROM Users WHERE IsActive = 1 AND CompanyId = ? AND Role <> 4", (hir_desk,))),
         "outside_msg": {c: resx(OUTSIDE_KEY, c) for c in CULTURES.values()},
         "label": db.qa_label("p009"),
         "drafts_before": {r["Id"] for r in db.q("SELECT Id FROM DraftSessions")},
         "inst_max": db.scalar("SELECT COALESCE(MAX(Id), 0) FROM ShiftInstances"),
         "slot_max": db.scalar("SELECT COALESCE(MAX(Id), 0) FROM ShiftAssignments"),
         "live_old": db.count("ShiftAssignments", "UserId IS NOT NULL")}
    t["ella_desk"] = db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (t["ella"],))
    for k in ("emp_hit", "gap_user", "hit2", "hir_user"):
        t[k + "_name"] = name(t[k])
    missing = [k for k, v in t.items() if v is None]
    if missing:
        raise RuntimeError(f"the snapshot lacks entities this test needs: {missing}")
    if t["ella_desk"] not in t["mol2_desks"] or t["gap_desk"] == t["ella_desk"] or db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (t["hir"],)) != hir_desk:
        raise RuntimeError("the personas / desks this test relies on moved (Ella's desk, GAP, the Hir admin's desk)")
    evidence = {"build": ctx.cfg.build_sha, "window": window.record(), "label": t["label"],
                "entities": {k: v for k, v in t.items() if k not in ("window", "drafts_before", "hir_desk_people", "deptleadFacts")},
                "hirDeskPeople": len(t["hir_desk_people"]), "draftsBefore": len(t["drafts_before"])}
    sess = Sessions(ctx, page_errors, dialogs)
    try:
        api_cases(sess, t, problems, evidence)
        ctx.save("netlog_api", sess.netlogs("ltr"))
        for flow in ("ltr", "rtl"):
            ui_flow(sess, t, flow, problems, evidence)
            ctx.save(f"netlog_{flow}", sess.netlogs(flow))
        with sec(sess, problems, "restore-language"):
            # A page that lives on keeps re-learning its cookie's culture: close the RTL pages first, then make ONE request per persona in
            # the culture it started with (NULL cannot be stored through the app: it goes back to what a plain login stores).
            sess.close_flow("rtl")
            restored = {}
            for persona, before in sess.lang_before.items():
                target = before or sess.lang_login.get(persona)
                after = restore_preferred_language(sess.page(persona, "ltr"), db.user_id(persona), target)
                restored[persona] = {"before": before, "afterLogin": sess.lang_login.get(persona), "target": target, "after": after}
                check(problems, after == target, f"restore-language: {persona} PreferredLanguage is {after!r}, expected {target!r}")
            evidence["preferredLanguage"] = restored
    finally:
        with sec(sess, problems, "cleanup"):
            cleanup(sess, t, evidence, problems)
        if page_errors:
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
        if dialogs:
            problems.append(f"{len(dialogs)} native dialog(s): {dialogs[:3]!r}")
        evidence["pageErrors"], evidence["dialogs"] = page_errors[:10], dialogs[:10]
        evidence["problems"] = problems
        ctx.save("evidence", evidence)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "problems": 0, "cleanup": evidence.get("cleanup", {}).get("left")}
