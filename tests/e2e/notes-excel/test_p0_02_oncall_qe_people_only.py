"""P0-02 (DEF-B1, S1; always on): On-Call Quick Entry on a duty row offers and accepts only people.

Always-on fix, so this test has no switch: it must be GREEN on the build with P0-02 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each, each on a FRESH copy).  It runs on the ISOLATED instance and its database only.

The bug (BV-04b): on an On-Call duty row (``tr[data-row-id=dutytype-N]``) Quick Entry listed the duty TYPES next to the people (they sit
in the same dropdown under a "Day Shifts" header) and ``selectItem`` sent ``item.id`` of ANY item as ``assigneeId``.  Picking the duty type
"Lead" (TypeValue 1) assigned USER 1 as the Hakam.

What it proves, per flow (LTR en-US and RTL he-IL; a failing or crashing section is recorded as a problem and the run continues, so a RED run
on the base build lists everything that is wrong; a harness safety refusal, ``common.ConfigError``, aborts the run):

 1. Markup.      ``#assigneeSelect-oncall`` carries ``data-item-type="user"``; On-Call renders no ``#dutyTypeSelect-quickentry`` (and no other
                 ``[data-role=quickentry-dutytype]``): that select only feeds ``/duty``, which means nothing on a duty row.
 2. Empty query. Opening a Hakam cell lists only people: no group header, every item is a user of ``#assigneeSelect-oncall``.
 3. BV-04b.      The Lead duty type: typing its (localized) name in a Hakam cell and typing "Lead": no item under a "Day Shifts" header (no header at
                 all), every listed item is a user; for "Lead" the first listed item is picked and the QuickAddOnDuty request carries a user id
                 present in ``#assigneeSelect-oncall`` that belongs to the chosen item.  On a build that still offers a non-user item it is picked
                 too: the run records the wrong ``assigneeId`` it sends (``bv04bNameWrongPick`` / ``leadWrongPick`` in the evidence).
 4. Sad paths.   Typing the name of each duty type shown on the page offers no duty-type item; Hebrew final letters (a user whose Hebrew name holds
                 one is found both with the final form and with the plain letter); an empty query lists people only.
 5. Happy path.  Typing a person's name and picking the item assigns THAT person to THAT duty type (request body, DB row, then removed again).
 6. Officer rank. A non-officer picked on the Lead row: the server's 403 OFFICER_RANK_REQUIRED message is shown unchanged in the feedback modal.
 7. B5.          Unmatched text on an On-Call duty row: "No matches", Tab moves to the next cell with an empty input and sends nothing
                 (the bv04 ``B5_oncall_tab`` scenario of the golden baseline).
 8. Guard.       Defense in depth: with the page markup tampered back to the pre-fix shape (``data-item-type`` removed, a duty-type select injected, so
                 non-user items ARE offered on a duty row) picking the duty item sends NO request, closes the input and shows the localized hint
                 (``QuickEntry_DutyRowPeopleOnly``, English in the LTR flow, Hebrew in the RTL flow).
 9. Served.      The minified ``/js/calendar-quick-entry.js`` the instance serves contains the new hint key.

The app learns the user's preferred language from the culture cookie, so the LTR flow sets en-US explicitly and the run ends by putting
the persona's stored ``PreferredLanguage`` back (asserted).

Evidence: the request log of every pick (``assigneeId`` vs the chosen item), a screenshot of the people-only dropdown per flow, the cleanup counts.
Opt-in (``DEFAULT = False``): the run assigns on-duties through the app's own endpoint and cancels them again; it fails when one is left.
"""
import json
import re

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import legacy_switch
import scn
import ui

TAGS = ("p0-02", "quick-entry", "on-call")
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA                    # the molecule admin: an assigner who can drive On-Call Quick Entry
QE_INPUT = "input.quick-entry-input"
HINT_KEY = "QuickEntry_DutyRowPeopleOnly"
HEBREW_FINAL = {"ך": "כ", "ם": "מ", "ן": "נ", "ף": "פ", "ץ": "צ"}
OFFICER_MIN_RANK = 9                                # ``MilitaryRank.IsOfficer()``: rank >= 9
HAKAM, LEAD = "dutytype-0", "dutytype-1"            # the built-in duty types (TypeValue 0 = Hakam, 1 = Lead (needs an officer))

STATE_JS = r"""() => {
  const sel = document.getElementById('assigneeSelect-oncall');
  const options = sel ? Array.from(sel.options).filter(o => o.value).map(o => ({ id: o.value, text: o.textContent.trim(), company: o.dataset.company || '' })) : [];
  const rows = Array.from(document.querySelectorAll('tr[data-row-id^="dutytype-"]')).map(r => {
    const l = r.querySelector('.excel-calendar__row-label');
    return { rowId: r.dataset.rowId, label: l ? l.textContent.trim().replace(/\s+/g, ' ') : '' };
  });
  return { hasAssignee: !!sel, itemType: sel ? sel.getAttribute('data-item-type') : null, options: options,
           dutyTypeSelectQuickEntry: document.querySelectorAll('#dutyTypeSelect-quickentry').length,
           dutyTypeSelects: document.querySelectorAll('[data-role="quickentry-dutytype"]').length, rows: rows,
           hint: (window.AppLocalizer && window.AppLocalizer.QuickEntry_DutyRowPeopleOnly) || null,
           lang: document.documentElement.lang, dir: document.documentElement.dir };
}"""

DROPDOWN_JS = r"""() => {
  const dd = document.querySelector('.quick-entry-dropdown');
  if (!dd) return null;
  const items = Array.from(dd.querySelectorAll('.quick-entry-item')).map(el => {
    const kids = Array.from(el.children);
    const company = el.querySelector('.quick-entry-item__company');
    const main = kids.find(c => c !== company && (c.textContent || '').trim() !== '');
    return { index: el.dataset.index, text: main ? main.textContent.trim() : el.textContent.trim(),
             company: company ? company.textContent.replace(/^\s*—\s*/, '').trim() : '', cls: el.className };
  });
  return { headers: Array.from(dd.querySelectorAll('.quick-entry-group-header')).map(h => h.textContent.trim()),
           items: items, noMatches: !!dd.querySelector('.quick-entry-no-matches'),
           overflow: Array.from(dd.querySelectorAll('.quick-entry-overflow')).map(e => e.textContent.trim()) };
}"""

INPUT_STATE_JS = r"""() => { const i = document.querySelector('input.quick-entry-input'); const c = i && i.closest('.excel-calendar__cell');
  return { inputPresent: !!i, value: i ? i.value : null, cell: c ? c.dataset.rowId + ' ' + c.dataset.date : null }; }"""

TAMPER_JS = r"""(dutyOptions) => {
  // the markup shape BEFORE P0-02: no data-item-type on the assignee select (its users load as type 'shift') and a hidden duty-type select
  const sel = document.getElementById('assigneeSelect-oncall');
  sel.removeAttribute('data-item-type');
  const d = document.createElement('select');
  d.id = 'qa-p002-dutytype-quickentry'; d.style.display = 'none'; d.setAttribute('data-role', 'quickentry-dutytype');
  for (const o of dutyOptions) { const e = document.createElement('option'); e.value = o.value; e.textContent = o.text; d.appendChild(e); }
  document.body.appendChild(d);
  return { itemType: sel.getAttribute('data-item-type'), injected: d.options.length };
}"""

TOAST_JS = r"""() => Array.from(document.querySelectorAll('.toast')).map(t => (t.innerText || t.textContent || '').trim().replace(/\s+/g, ' '))"""


class Section:
    """Run a block of checks; a failed wait or assertion inside it is RECORDED as a problem and the run continues."""

    def __init__(self, problems, name):
        self.problems, self.name = problems, name

    def __enter__(self):
        return self

    def __exit__(self, et, ev, tb):
        if et is None:
            return False
        if issubclass(et, common.ConfigError):
            return False          # a harness safety refusal aborts the run; it is not a finding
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


def duty_name(label):
    """A duty row label is "grip + (emoji) + name": the name the Quick Entry items carry is what is left after the leading symbols."""
    return re.sub(r"^[\W_]+", "", label or "").strip()


def page_state(page):
    state = page.evaluate(STATE_JS)
    for r in state["rows"]:
        r["name"] = duty_name(r["label"])
    return state


def dropdown(page):
    return page.evaluate(DROPDOWN_JS)


def open_cell(page, start, row_id, date):
    """Fresh On-Call page, Quick Entry on, a cell of ``row_id`` opened.  Returns the page state."""
    ui.goto(page, f"/Calendar/OnCall?Start={start}")
    page.wait_for_function("() => !!document.querySelector('.excel-calendar__table')")
    if not ui.qe_on(page):
        raise RuntimeError("Quick Entry could not be switched on (On-Call)")
    state = page_state(page)
    ui.click_cell_body(page, row_id, date)
    page.locator(QE_INPUT).wait_for(state="visible")
    page.wait_for_function("() => !!document.querySelector('.quick-entry-dropdown')")
    return state


def type_query(page, text):
    """Replace the Quick Entry input's text (one ``input`` event, the handler re-renders synchronously) and return the dropdown."""
    inp = page.locator(QE_INPUT)
    inp.wait_for(state="visible")
    inp.fill(text)
    page.wait_for_function("(q) => { const i = document.querySelector('input.quick-entry-input'); return !!i && i.value === q; }", arg=text)
    return dropdown(page)


def user_key(text, company):
    return (text or "", company or "")


def check_people_only(problems, where, state, dd, query=None):
    """Every dropdown entry is a user of ``#assigneeSelect-oncall``, no group header, no duty-type item."""
    if dd is None:
        problems.append(f"{where}: no Quick Entry dropdown is open")
        return
    known = {user_key(o["text"], o["company"]) for o in state["options"]}
    check(problems, not dd["headers"], f"{where}: the dropdown shows group header(s) {dd['headers']!r} (a duty row lists people only, no headers)")
    foreign = [i for i in dd["items"] if user_key(i["text"], i["company"]) not in known]
    check(problems, not foreign, f"{where}: item(s) that are not users of #assigneeSelect-oncall are offered: {[i['text'] for i in foreign]!r}")
    if query is not None and dd["items"]:
        for rowinfo in state["rows"]:
            if rowinfo["name"] and rowinfo["name"] not in {k[0] for k in known} and any(i["text"] == rowinfo["name"] for i in dd["items"]):
                problems.append(f"{where}: the duty type {rowinfo['name']!r} is offered as an item")


def wait_pick_response(page, loc):
    """Pick the dropdown item ``loc`` (the dropdown binds ``mousedown``) and return ``(request body dict, status, response json)``."""
    with page.expect_response(lambda r: "QuickAddOnDuty" in r.url, timeout=15000) as ri:
        loc.dispatch_event("mousedown")
    resp = ri.value
    body = json.loads(common.redact(resp.request.post_data or "{}") or "{}")
    try:
        js = resp.json()
    except Exception:  # noqa: BLE001 - recorded as None, the status is the evidence
        js = None
    return body, resp.status, js


def created_duties(before_ids):
    marks = ",".join("?" for _ in before_ids) or "?"
    return db.q(f"SELECT o.Id, o.UserId, o.Type, o.Date, o.CanceledAt, o.CreatedBy FROM OnDuties o WHERE o.Id NOT IN ({marks}) ORDER BY o.Id",
                tuple(before_ids) or (0,))


def cancel_duties(page, rows):
    out = []
    ui.goto_actor_page(page, "?Mode=shift&Tab=0")
    for r in rows:
        if r.get("CanceledAt") is None:
            out.append(scn.brief(ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]})))
    return out


def option_ids_for(state, text, company):
    return [o["id"] for o in state["options"] if user_key(o["text"], o["company"]) == user_key(text, company)]


def flow(ctx, page, name, rtl, ids, window, problems, evidence):
    """One culture flow.  Cells: ``start + 1 .. start + 6`` of the On-Call week of ``start``."""
    start = window.d(7 if rtl else 0)
    day = lambda n: window.d((7 if rtl else 0) + n)  # noqa: E731
    ev = evidence.setdefault(name, {})
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    reqs = []
    page.on("request", lambda r: reqs.append({"url": r.url.replace(ui.base(), ""), "body": common.redact(r.post_data)}) if "QuickAddOnDuty" in r.url else None)
    net = ui.NetLog(page, name)
    subj_name = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (ids.subject,))
    subj_rank = db.scalar("SELECT Rank FROM Users WHERE Id = ?", (ids.subject,))
    ev["subject"] = {"id": ids.subject, "rank": subj_rank}
    created_total = []

    # ------------------------------------------------------------------------------------------ 1. markup
    with Section(problems, f"{name}/markup"):
        state = open_cell(page, start, HAKAM, day(1))
        ev["state"] = {k: state[k] for k in ("hasAssignee", "itemType", "dutyTypeSelectQuickEntry", "dutyTypeSelects", "lang", "dir", "rows")}
        ev["state"]["userOptions"] = len(state["options"])
        check(problems, state["lang"].startswith("he") == rtl, f"{name}: the page language is {state['lang']!r}, the {'he-IL' if rtl else 'en'} flow is not in its culture")
        check(problems, state["hasAssignee"] and state["options"], f"{name}/markup: #assigneeSelect-oncall is missing or empty")
        check(problems, state["itemType"] == "user", f"{name}/markup: #assigneeSelect-oncall data-item-type is {state['itemType']!r}, expected 'user'")
        check(problems, state["dutyTypeSelectQuickEntry"] == 0, f"{name}/markup: On-Call still renders #dutyTypeSelect-quickentry ({state['dutyTypeSelectQuickEntry']} element(s))")
        check(problems, state["dutyTypeSelects"] == 0, f"{name}/markup: On-Call still renders {state['dutyTypeSelects']} [data-role=quickentry-dutytype] select(s)")
        check(problems, any(r["rowId"] == HAKAM for r in state["rows"]) and any(r["rowId"] == LEAD for r in state["rows"]),
              f"{name}/markup: the Hakam / Lead duty rows are not on the page ({state['rows']!r})")

        # ------------------------------------------------------------------------------------ 2. empty query (the cell is open, nothing typed)
        dd = dropdown(page)
        ev["emptyQuery"] = dd
        check(problems, dd is not None and (dd["items"] or dd["noMatches"]), f"{name}/empty: no list is shown on opening the cell")
        check_people_only(problems, f"{name}/empty", state, dd)
        check(problems, dd is not None and len(dd["items"]) > 0, f"{name}/empty: the opened cell lists no person at all (the probe would prove nothing)")
        page.keyboard.press("Escape")

    # ------------------------------------------------------------------------------------------ 3. BV-04b: the Lead duty type / "Lead" on the Hakam row
    def bv04b_pass(tag, query, cell_day, must_list, shot):
        state = open_cell(page, start, HAKAM, cell_day)
        dd = type_query(page, query)
        ev[f"{tag}Dropdown"] = {"query": query, "dropdown": dd}
        if shot:
            ui.shot(page, f"p0_02_{sha}_{name}_people_only_dropdown")
        day_shifts = [h for h in dd["headers"] if re.search(r"Day Shifts|כוננ", h)]
        check(problems, not day_shifts, f"{name}/{tag}: an item sits under the 'Day Shifts' header {day_shifts!r} (a duty-type item is offered; query {query!r})")
        check_people_only(problems, f"{name}/{tag}", state, dd, query=query)
        if must_list:
            check(problems, dd["items"], f"{name}/{tag}: typing {query!r} lists no person (the seeded 'DeptLead' user is expected); nothing to pick")
        known = {user_key(o["text"], o["company"]) for o in state["options"]}
        foreign = [i for i in dd["items"] if user_key(i["text"], i["company"]) not in known]
        before = [r["Id"] for r in db.q("SELECT Id FROM OnDuties")]
        if foreign:
            # a build that still offers a non-user item: pick it and record the wrong assignee it sends (the verified BV-04b path)
            body, status, js = wait_pick_response(page, page.locator(f'.quick-entry-dropdown .quick-entry-item[data-index="{foreign[0]["index"]}"]'))
            page.wait_for_load_state("networkidle")
            rows = created_duties(before)
            ev[f"{tag}WrongPick"] = {"item": foreign[0], "request": body, "status": status, "created": rows}
            problems.append(f"{name}/{tag}: picking the non-user item {foreign[0]['text']!r} sent assigneeId={body.get('assigneeId')!r} onDutyType={body.get('onDutyType')!r} "
                            f"(HTTP {status}); created on-duty row(s) for user(s) {[r['UserId'] for r in rows]!r}")
            created_total.extend(rows)
            cancel_duties(page, rows)
        elif dd["items"]:
            item = dd["items"][0]
            body, status, js = wait_pick_response(page, page.locator(f'.quick-entry-dropdown .quick-entry-item[data-index="{item["index"]}"]'))
            page.wait_for_load_state("networkidle")
            rows = created_duties(before)
            expected_ids = option_ids_for(state, item["text"], item["company"])
            ev[f"{tag}Pick"] = {"query": query, "item": item, "request": body, "status": status, "response": js, "created": rows, "expectedIds": expected_ids}
            check(problems, str(body.get("assigneeId")) in expected_ids,
                  f"{name}/{tag}: the request's assigneeId {body.get('assigneeId')!r} is not a user id of the chosen item {item['text']!r} (ids {expected_ids!r})")
            check(problems, str(body.get("assigneeId")) in {o["id"] for o in state["options"]},
                  f"{name}/{tag}: assigneeId {body.get('assigneeId')!r} is not present in #assigneeSelect-oncall")
            check(problems, body.get("onDutyType") == 0 and body.get("date") == cell_day,
                  f"{name}/{tag}: the Hakam cell of {cell_day} sent {body!r}, expected onDutyType 0 on that date")
            check(problems, status == 200 and isinstance(js, dict) and js.get("success") is True, f"{name}/{tag}: QuickAddOnDuty answered HTTP {status} {js!r}")
            check(problems, [r["UserId"] for r in rows] == [body.get("assigneeId")], f"{name}/{tag}: DB rows created {rows!r} do not match the request")
            created_total.extend(rows)
            cancel_duties(page, rows)
        return state

    with Section(problems, f"{name}/bv04b-duty-name"):
        # the query that finds the Lead duty TYPE (its localized name; "Lead" in English): no duty item may be offered, nothing a person is not
        probe_state = open_cell(page, start, HAKAM, day(2))
        lead_name = next((r["name"] for r in probe_state["rows"] if r["rowId"] == LEAD), "")
        ev["leadDutyTypeName"] = lead_name
        check(problems, lead_name != "", f"{name}/bv04b: the Lead duty row has no readable name ({probe_state['rows']!r})")
        page.keyboard.press("Escape")
        if lead_name and lead_name != "Lead":
            bv04b_pass("bv04bName", lead_name, day(2), False, False)
    with Section(problems, f"{name}/bv04b"):
        bv04b_pass("lead", "Lead", day(2), True, True)

    # ------------------------------------------------------------------------------------------ 4. sad paths
    with Section(problems, f"{name}/sad-duty-names"):
        state = open_cell(page, start, HAKAM, day(3))
        labels = [r["name"] for r in state["rows"] if r["name"]]
        ev["dutyLabels"] = labels
        check(problems, len(labels) >= 2, f"{name}/sad: fewer than two duty-type labels on the page ({labels!r})")
        probed = {}
        for label in labels:
            dd = type_query(page, label)
            probed[label] = [i["text"] for i in dd["items"]]
            check_people_only(problems, f"{name}/sad[{label}]", state, dd, query=label)
            if dd["items"] == [] and not dd["noMatches"]:
                problems.append(f"{name}/sad[{label}]: nothing listed and no 'No matches' row")
        ev["dutyNameQueries"] = probed
        page.keyboard.press("Escape")

    with Section(problems, f"{name}/sad-hebrew-final"):
        state = open_cell(page, start, HAKAM, day(3))
        candidates = [o for o in state["options"] if any(c in HEBREW_FINAL for c in o["text"])]
        subj_opts = [o for o in candidates if o["id"] == str(ids.subject)]
        pick = (subj_opts or candidates or [None])[0]
        check(problems, pick is not None, f"{name}/sad-hebrew: no user of #assigneeSelect-oncall has a Hebrew final letter in the name (the probe would prove nothing)")
        if pick is not None:
            plain = "".join(HEBREW_FINAL.get(c, c) for c in pick["text"])
            ev["hebrewFinal"] = {"user": pick["id"], "final": pick["text"], "plain": plain, "found": {}}
            for variant in (pick["text"], plain):
                dd = type_query(page, variant)
                found = any(user_key(i["text"], i["company"]) == user_key(pick["text"], pick["company"]) for i in dd["items"])
                ev["hebrewFinal"]["found"][variant] = found
                check(problems, found, f"{name}/sad-hebrew: typing {variant!r} does not list the user {pick['text']!r}")
                check_people_only(problems, f"{name}/sad-hebrew[{variant}]", state, dd)
        page.keyboard.press("Escape")

    # ------------------------------------------------------------------------------------------ 5. happy path: type a person's name, that person is assigned
    with Section(problems, f"{name}/happy"):
        state = open_cell(page, start, HAKAM, day(4))
        subj_opt = next((o for o in state["options"] if o["id"] == str(ids.subject)), None)
        check(problems, subj_opt is not None, f"{name}/happy: the subject user {ids.subject} is not in #assigneeSelect-oncall")
        if subj_opt is not None:
            dd = type_query(page, subj_opt["text"])
            check_people_only(problems, f"{name}/happy", state, dd)
            hits = [i for i in dd["items"] if user_key(i["text"], i["company"]) == user_key(subj_opt["text"], subj_opt["company"])]
            check(problems, hits, f"{name}/happy: typing the person's name {subj_opt['text']!r} does not list them")
            if hits:
                before = [r["Id"] for r in db.q("SELECT Id FROM OnDuties")]
                body, status, js = wait_pick_response(page, page.locator(f'.quick-entry-dropdown .quick-entry-item[data-index="{hits[0]["index"]}"]'))
                page.wait_for_load_state("networkidle")
                rows = created_duties(before)
                ev["happy"] = {"typed": subj_opt["text"], "request": body, "status": status, "response": js, "created": rows}
                check(problems, body.get("assigneeId") == ids.subject, f"{name}/happy: assigneeId {body.get('assigneeId')!r}, expected {ids.subject}")
                check(problems, body.get("onDutyType") == 0 and body.get("date") == day(4),
                      f"{name}/happy: request {body!r} is not Hakam (0) on {day(4)}")
                check(problems, status == 200 and isinstance(js, dict) and js.get("success") is True, f"{name}/happy: QuickAddOnDuty answered HTTP {status} {js!r}")
                check(problems, len(rows) == 1 and rows[0]["UserId"] == ids.subject and rows[0]["Type"] == 0 and str(rows[0]["Date"])[:10] == day(4),
                      f"{name}/happy: DB rows created {rows!r}")
                created_total.extend(rows)
                cancel_duties(page, rows)

    # ------------------------------------------------------------------------------------------ 6. officer rank: the server error is shown unchanged
    with Section(problems, f"{name}/officer-rank"):
        check(problems, subj_rank is not None and subj_rank < OFFICER_MIN_RANK, f"{name}/officer: the subject's rank {subj_rank!r} is an officer rank - the probe would prove nothing")
        state = open_cell(page, start, LEAD, day(5))
        subj_opt = next((o for o in state["options"] if o["id"] == str(ids.subject)), None)
        check(problems, subj_opt is not None, f"{name}/officer: the subject user is not in #assigneeSelect-oncall")
        if subj_opt is not None:
            dd = type_query(page, subj_opt["text"])
            hits = [i for i in dd["items"] if user_key(i["text"], i["company"]) == user_key(subj_opt["text"], subj_opt["company"])]
            check(problems, hits, f"{name}/officer: the person is not listed on the Lead row")
            if hits:
                before = [r["Id"] for r in db.q("SELECT Id FROM OnDuties")]
                body, status, js = wait_pick_response(page, page.locator(f'.quick-entry-dropdown .quick-entry-item[data-index="{hits[0]["index"]}"]'))
                page.wait_for_function("() => { const m = document.querySelector('#js-feedback-modal'); return !!m && m.classList.contains('is-open') && !!m.querySelector('.feedback-message'); }")
                shown = page.evaluate("() => document.querySelector('#js-feedback-modal .feedback-message').textContent.trim()")
                rows = created_duties(before)
                ev["officerRank"] = {"request": body, "status": status, "response": js, "modalText": shown, "created": rows}
                check(problems, body.get("assigneeId") == ids.subject and body.get("onDutyType") == 1, f"{name}/officer: request {body!r}")
                check(problems, status == 403 and isinstance(js, dict) and js.get("error") == "OFFICER_RANK_REQUIRED", f"{name}/officer: expected HTTP 403 OFFICER_RANK_REQUIRED, got {status} {js!r}")
                check(problems, isinstance(js, dict) and shown == (js.get("message") or "").strip() and shown != "",
                      f"{name}/officer: the modal shows {shown!r}, the server said {(js or {}).get('message')!r} (must be shown unchanged)")
                check(problems, not rows, f"{name}/officer: a refused assignment created row(s) {rows!r}")
                created_total.extend(rows)
                page.locator('#js-feedback-modal [data-action="ok"]').click()
                page.wait_for_function("() => { const m = document.querySelector('#js-feedback-modal'); return !m || !m.classList.contains('is-open'); }")
                cancel_duties(page, rows)

    # ------------------------------------------------------------------------------------------ 7. B5 on On-Call (golden bv04 B5_oncall_tab)
    with Section(problems, f"{name}/b5"):
        open_cell(page, start, LEAD, day(2))
        net.clear()
        dd = type_query(page, "qqzz nothing")
        page.keyboard.press("Tab")
        gone = ui.observe(page, "() => !document.querySelector('.quick-entry-input')", ms=2000)
        after = page.evaluate(INPUT_STATE_JS)
        posts = [e for e in net.dump() if e["dir"] == "req" and "Telemetry" not in e["url"]]
        ev["b5"] = {"dropdown": [{"cls": "quick-entry-no-matches"}] if dd["noMatches"] else dd, "inputGone": gone, "after": after, "posts": posts}
        check(problems, dd["noMatches"] and not dd["items"] and not dd["headers"], f"{name}/b5: unmatched text must show only the 'No matches' row, got {dd!r}")
        check(problems, not gone and after["inputPresent"] and after["value"] == "", f"{name}/b5: Tab on unmatched text should move to the next cell with an empty input: {after!r}")
        check(problems, after["cell"] == f"{LEAD} {day(3)}", f"{name}/b5: Tab moved to {after['cell']!r}, expected the next cell '{LEAD} {day(3)}'")
        check(problems, not posts, f"{name}/b5: Tab on unmatched text sent request(s) {posts!r}")
        page.keyboard.press("Escape")

    # ------------------------------------------------------------------------------------------ 7b. no command palette on a duty row
    with Section(problems, f"{name}/slash"):
        # control: on the Shifts page the very same "/" opens the command palette, so the detector (an item of class
        # quick-entry-item--command) can see one; the duty row must show none.
        ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
        page.wait_for_function("() => !!document.querySelector('.excel-calendar__table')")
        ui.qe_on(page)
        ui.click_cell_body(page, ids.row_shift(ids.st_morning), day(4))
        page.locator(QE_INPUT).wait_for(state="visible")
        control = type_query(page, "/")
        n_control = sum(1 for i in control["items"] if "quick-entry-item--command" in i["cls"])
        ev["slashControlShifts"] = {"commandItems": n_control}
        check(problems, n_control > 0, f"{name}/slash: control failed - '/' on the Shifts page shows no command item ({control!r}), the probe would prove nothing")
        page.keyboard.press("Escape")
        open_cell(page, start, HAKAM, day(5))
        ev["slash"] = {}
        for q in ("/", "/d", "/duty"):
            sdd = type_query(page, q)
            n_cmd = sum(1 for i in sdd["items"] if "quick-entry-item--command" in i["cls"])
            ev["slash"][q] = {"commandItems": n_cmd, "items": len(sdd["items"]), "noMatches": sdd["noMatches"]}
            check(problems, n_cmd == 0, f"{name}/slash: typing {q!r} on a duty row opened the command palette ({n_cmd} command item(s))")
        page.keyboard.press("Escape")

    # ------------------------------------------------------------------------------------------ 8. guard: a non-user item reaching selectItem on a duty row
    with Section(problems, f"{name}/guard"):
        open_cell(page, start, HAKAM, day(1))
        state = page_state(page)
        hint = state["hint"]
        ev["hint"] = hint
        check(problems, isinstance(hint, str) and hint.strip() != "", f"{name}/guard: window.AppLocalizer.{HINT_KEY} is not defined (the hint is not in the localization allowlist)")
        if isinstance(hint, str):
            check(problems, has_hebrew(hint) == rtl, f"{name}/guard: the hint {hint!r} is {'not ' if rtl else ''}Hebrew in the {name} flow")
        # reload with the markup tampered (the hidden duty select feeds loadItems on the next open; a Quick Entry off/on forces that reload)
        ui.qe_off(page)
        info = page.evaluate(TAMPER_JS, [{"value": "1", "text": "Lead"}])
        ev["tamper"] = info
        check(problems, ui.qe_on(page), f"{name}/guard: Quick Entry could not be switched back on")
        ui.click_cell_body(page, HAKAM, day(1))
        page.locator(QE_INPUT).wait_for(state="visible")
        dd = type_query(page, "Lead")
        duty_item = next((i for i in dd["items"] if i["text"] == "Lead"), None)
        ev["guardDropdown"] = dd
        check(problems, duty_item is not None, f"{name}/guard: the tampered markup did not offer the duty item 'Lead' ({dd!r}) - the guard would not be exercised")
        if duty_item is not None:
            before = [r["Id"] for r in db.q("SELECT Id FROM OnDuties")]
            reqs.clear()
            page.locator(f'.quick-entry-dropdown .quick-entry-item[data-index="{duty_item["index"]}"]').dispatch_event("mousedown")
            seen = ui.observe(page, "() => !!document.querySelector('.toast')", ms=6000)
            if not seen:
                problems.append(f"{name}/guard: no toast appeared after picking a non-user item on a duty row")
            toasts = page.evaluate(TOAST_JS)
            input_left = page.locator(QE_INPUT).count()
            page.wait_for_load_state("networkidle")
            rows = created_duties(before)
            ev["guard"] = {"requests": list(reqs), "toasts": toasts, "inputsLeft": input_left, "created": rows}
            check(problems, not reqs, f"{name}/guard: picking a non-user item on a duty row SENT {reqs!r} (the wrong-assignee path)")
            check(problems, not rows, f"{name}/guard: a non-user pick created on-duty row(s) {rows!r}")
            check(problems, isinstance(hint, str) and any(hint in t for t in toasts), f"{name}/guard: no toast with the hint {hint!r}; toasts: {toasts!r}")
            check(problems, input_left == 0, f"{name}/guard: the Quick Entry input is still open after the refusal")
            created_total.extend(rows)
            if rows:
                cancel_duties(page, rows)

    evidence[name]["createdTotal"] = [{"Id": r["Id"], "UserId": r["UserId"], "Type": r["Type"]} for r in created_total]
    evidence[name]["netLogTail"] = net.dump()[-12:]


def run(ctx):
    """FX-6: the legacy steps below need ``FF_CALENDAR_ANNOTATIONS`` OFF (the release seed ships it ON): ``legacy_switch`` flips it for the run and puts it back."""
    with legacy_switch.switch_off(ctx):
        return _run(ctx)


def _run(ctx):
    ids = scn.Ids()
    ids.persona_user = db.user_id(PERSONA)
    window = db.clean_window(weeks=2)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    problems, notes, page_errors = [], [], []
    evidence = {"build": ctx.cfg.build_sha, "window": window.record()}
    before_ids = [r["Id"] for r in db.q("SELECT Id FROM OnDuties")]
    evidence["onDutiesBefore"] = len(before_ids)

    # the app LEARNS the user's preferred language from the culture cookie (PreferredLanguageLearningMiddleware), so the RTL flow of an earlier
    # run leaves the persona on he-IL: the LTR flow sets en-US explicitly and the run ends with an en-US request that puts the stored value back
    lang_before = db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (ids.persona_user,))
    evidence["preferredLanguageBefore"] = lang_before
    ltr_ctx, ltr = ctx.login(PERSONA)
    ltr_ctx.add_cookies([{"name": ".AspNetCore.Culture", "value": "c=en-US|uic=en-US", "url": ui.base()}])
    ltr.on("pageerror", lambda e: page_errors.append(str(e)))
    rtl_ctx = ctx.new_context()
    rtl = ui.login(rtl_ctx, PERSONA)
    # the login rewrites the culture cookie from the user's preference: set he-IL AFTER it (the README's cookie recipe)
    rtl_ctx.add_cookies([{"name": ".AspNetCore.Culture", "value": "c=he-IL|uic=he-IL", "url": ui.base()}])
    rtl.on("pageerror", lambda e: page_errors.append(str(e)))

    try:
        flow(ctx, ltr, "ltr", False, ids, window, problems, evidence)
        flow(ctx, rtl, "rtl", True, ids, window, problems, evidence)
        with Section(problems, "restore-language"):
            # The RTL page is still open and keeps making requests with the he-IL cookie (the live refresh): while it lives it re-learns he-IL
            # AFTER any restore.  Close its context first, then make ONE request in the culture the persona started with.
            rtl_ctx.close()
            target = lang_before or "en-US"
            ltr_ctx.add_cookies([{"name": ".AspNetCore.Culture", "value": f"c={target}|uic={target}", "url": ui.base()}])
            ui.goto(ltr, "/My")                                  # the learning middleware stores the cookie's culture again
            lang_after = db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (ids.persona_user,))
            evidence["preferredLanguageAfter"] = lang_after
            check(problems, lang_after == target, f"restore-language: the persona's PreferredLanguage is {lang_after!r}, it was {lang_before!r}")

        with Section(problems, "served"):
            served = ui.served_literal("/js/calendar-quick-entry.js", HINT_KEY)
            evidence["servedHintKey"] = served
            check(problems, served, f"served: /js/calendar-quick-entry.js does not contain {HINT_KEY} (stale or pre-P0-02 build)")
    finally:
        # whatever a failed section left behind: cancel every on-duty row this run created, then count what is still live
        leftover = created_duties(before_ids)
        live = [r for r in leftover if r["CanceledAt"] is None]
        if live:
            with Section(problems, "cleanup"):
                evidence["cleanupResponses"] = cancel_duties(ltr, live)
        after_live = [r for r in created_duties(before_ids) if r["CanceledAt"] is None]
        evidence["onDutiesCreatedByRun"] = [{"Id": r["Id"], "UserId": r["UserId"], "Type": r["Type"], "CanceledAt": r["CanceledAt"]} for r in leftover]
        evidence["liveLeftovers"] = len(after_live)
        lang_end = db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (ids.persona_user,))     # the last word: nothing re-learned a culture
        evidence["preferredLanguageEnd"] = lang_end
        if lang_end != (lang_before or "en-US"):
            problems.append(f"the persona's PreferredLanguage ends the run as {lang_end!r}, it started as {lang_before!r}")
        if after_live:
            problems.append(f"cleanup left {len(after_live)} live on-duty row(s) behind: {after_live!r}")
        if page_errors:
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
        evidence["pageErrors"] = page_errors[:10]
        evidence["problems"] = problems
        ctx.save("evidence", evidence)
        ctx.notes.extend(notes)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "problems": 0, "onDutiesCreated": len(evidence.get("onDutiesCreatedByRun", [])), "liveLeftovers": evidence["liveLeftovers"]}
