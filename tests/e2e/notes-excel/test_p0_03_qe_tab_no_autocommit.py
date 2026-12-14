"""P0-03 (DEF-B5b, S1; always on): in Quick Entry, Tab commits only an item the user explicitly navigated to.

Always-on fix, so this test has no switch: it must be GREEN on the build with P0-03 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each).  It runs on the ISOLATED instance and its database only.

The bug (BV-04, DEF-B5b): ``updateDropdown`` auto-selects a FALLBACK item so that Enter can commit it - the "Add day note" option when
nothing else matches (Shifts, any row), the "Create chore" option (Chores), the time-off keyword item, the top eligible user - and the Tab
branch committed whatever ``selectedIndex`` pointed at.  So typing text that matched nobody and pressing Tab (the key that means "go to the
next cell") silently wrote a CALENDAR-WIDE day note ("zzqq unmatched" was created on every BV-04 run).  The Hebrew "יום בים" (DEF-HEQE: the
"day at" keyword needs a space, so it falls through to the day-note fallback) did the same.

The rule after the fix: Tab commits an item only when the user chose it - moved the highlight with ArrowUp / ArrowDown, or moved the pointer
INTO a different option than the one it was last over (a jitter inside the same row is not a new choice, so it never overrides a later arrow
choice); whatever a render auto-selected is not a choice, and a fresh render (typing) forgets the choice.  A pointer choice ends when the pointer
leaves the dropdown (its hover background is its only visible mark); an arrow choice survives that.  Hover never moves the keyboard highlight
(the ``--active`` row, ``aria-activedescendant``) and so never changes what Enter commits.  Without a choice Tab advances to the next cell (the
existing advance, which discards the typed text - DEF-B5a, a separate ticket).  Enter is unchanged (it commits the top match).

What it proves, per flow (LTR en-US and RTL he-IL; a failing or crashing case is recorded as a problem and the run continues, so a RED run on
the base build lists everything that is wrong; a harness safety refusal, ``common.ConfigError``, aborts the run).  Every case is on a fresh
page load of the Shifts By Shift view (the Chores page for case 4), on its own cell:

 1. fallback-latin     unmatched text + Tab: the day-note fallback IS offered, Tab sends no write request, no ``CalendarDayNotes`` row appears,
                       the input moves to the next cell and is empty.
 2. fallback-hebrew    the same with "יום בים" (DEF-HEQE).
 3. matched-no-choice  text that matches people, no arrow / hover, Tab: nothing is assigned (Tab advances).
 4. chore-fallback     Chores page, unmatched text + Tab: the "Create chore" fallback is offered, no request, no ``Chores`` row.
 5. arrow-tab          ArrowDown + Tab on the people list: ONE ``AssignEmployee`` request carrying the id of the highlighted person.
 6. hover-tab          pointer over the 4th person + Tab: ``AssignEmployee`` for THAT person (not the first listed one).
 7. arrow-daynote-tab  unmatched text, ArrowDown (the only item, already the auto-selected one), Tab: now it commits (``QuickAddDayNote``).
 8. hover-daynote-tab  the same with the pointer over the fallback item.
 9. enter-daynote      unmatched text + Enter: still commits the auto-selected fallback (Enter is unchanged).
10. enter-top-match    a person's full name + Enter: still commits the top match (``AssignEmployee`` for that person).
11. reset-on-typing    ArrowDown, then one more character typed (a fresh render), Tab: the earlier choice is forgotten - nothing is assigned.
12. ime-tab            unmatched text, an IME composition in progress, Tab: nothing is sent and the input stays (the existing guard).
13. slash-tab          "/" opens the command palette; Tab alone advances (sends nothing); ArrowDown + Tab still inserts the chosen command chip.
14. hover-arrow-jitter   (fix round 1, ruling R73) pointer over the 3rd person, ArrowDown (the 1st person), a 2 px pointer jitter still inside the
                       3rd row, Tab: commits the HIGHLIGHTED (1st) person, not the one the pointer rests on.
15. arrow-then-pointer-row  ArrowDown (the 1st person), the pointer moves onto the 4th row, Tab: commits the 4th (a pointer choice made after the
                       arrow choice wins); the keyboard highlight stays on the 1st row (hover never moves it).
16. hover-leave-daynote unmatched text, the pointer over the day-note fallback, the pointer leaves the dropdown, Tab: nothing is sent, no
                       ``CalendarDayNotes`` row, the input advances (a pointer choice ends when the pointer leaves).
17. arrow-pointer-leave ArrowDown (1st person), the pointer enters the 4th row and leaves the dropdown, Tab: commits the 1st (the arrow choice is not
                       cleared by the pointer leaving; only the pointer's choice is).
18. served             the minified ``/js/calendar-quick-entry.js`` the instance serves holds the pointer listeners (``mousemove`` and ``mouseleave``).

The app learns the user's preferred language from the culture cookie, so the LTR flow sets en-US explicitly and the run ends by putting the
persona's stored ``PreferredLanguage`` back (asserted; see test_p0_02).  A "write" is any non-GET request except the background noise listed in
``NOISE`` (telemetry, the SignalR hub, the read-only busy lookup); the noise that was seen is recorded as a count.

Evidence: the request log of every case, the dropdown before each key, the DB counts before / after, a screenshot of the fallback dropdown per
flow.  Everything the run creates (day notes, assignments, chores) is removed through the app's own endpoints; any row left fails the run.
Opt-in (``DEFAULT = False``).
"""
import datetime
import json

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import legacy_switch
import scn
import ui

TAGS = ("p0-03", "quick-entry")
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA                    # the molecule admin: an assigner who can drive Quick Entry on Shifts and Chores
QE_INPUT = "input.quick-entry-input"
HEBREW_DAY_AT = "יום בים"                           # DEF-HEQE: no space after "יום ב", so it is NOT the "day at" keyword
LATIN_FALLBACK = "zzqq unmatched"                   # the BV-04 / golden B5_shifts_tab text
NOISE = ("Telemetry", "/hubs/", "GetBusyStates", "SessionStatus")   # non-GET requests that are not a Quick Entry write
SERVED_LITERALS = ("mousemove", "mouseleave")       # the pointer listeners of the fix (mousemove: P0-03, mouseleave: fix round 1); the file held neither before

DROPDOWN_JS = r"""() => {
  const dd = document.querySelector('.quick-entry-dropdown');
  if (!dd) return null;
  const items = Array.from(dd.querySelectorAll('[role="option"]')).map(el => ({
    index: el.dataset.index, text: el.textContent.trim().replace(/\s+/g, ' '), cls: el.className,
    active: el.classList.contains('quick-entry-item--active'),
    dayNote: el.classList.contains('quick-entry-item--day-note'), textEntry: el.classList.contains('quick-entry-item--text-entry'),
    command: el.classList.contains('quick-entry-item--command') }));
  return { items: items, noMatches: !!dd.querySelector('.quick-entry-no-matches'),
           headers: Array.from(dd.querySelectorAll('.quick-entry-group-header')).map(h => h.textContent.trim()) };
}"""

INPUT_STATE_JS = r"""() => { const i = document.querySelector('input.quick-entry-input'); const c = i && i.closest('.excel-calendar__cell');
  return { inputPresent: !!i, value: i ? i.value : null, cell: c ? c.dataset.rowId + ' ' + c.dataset.date : null,
           chips: document.querySelectorAll('.quick-entry-chip').length, homeChip: document.querySelectorAll('.quick-entry-chip--home').length }; }"""

MOVED_JS = r"""(prev) => { const i = document.querySelector('input.quick-entry-input'); const c = i && i.closest('.excel-calendar__cell');
  return !!c && (c.dataset.rowId + ' ' + c.dataset.date) !== prev; }"""

USERS_JS = r"""() => { const s = document.querySelector('[data-role="assignee-select"]');
  return s ? Array.from(s.options).filter(o => o.value).map(o => ({ id: o.value, text: o.textContent.trim() })) : []; }"""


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
        if issubclass(et, (PlaywrightTimeout, PlaywrightError, AssertionError, RuntimeError, KeyError, TypeError, ValueError, IndexError)):
            first = " | ".join(l.strip() for l in str(ev).splitlines()[:20] if l.strip())[:1800]
            self.problems.append(f"{self.name}: case stopped by {et.__name__}: {first}")
            return True
        return False


def check(problems, cond, message):
    if not cond:
        problems.append(message)
    return bool(cond)


class WriteLog:
    """Every non-GET request of the page since ``clear()``, minus the background noise."""

    def __init__(self, page):
        self.entries = []
        self.noise = 0
        page.on("request", self._on_request)

    def _on_request(self, req):
        if req.method == "GET":
            return
        if any(n in req.url for n in NOISE):
            self.noise += 1
            return
        self.entries.append({"method": req.method, "url": req.url.replace(ui.base(), ""), "body": common.redact(req.post_data)})

    def clear(self):
        self.entries.clear()

    def writes(self):
        return list(self.entries)


def counts():
    return {"dayNotes": db.count("CalendarDayNotes"), "assignments": db.count("ShiftAssignments"), "instances": db.count("ShiftInstances"),
            "chores": db.count("Chores", "CanceledAt IS NULL")}


def maxima():
    return {"CalendarDayNotes": db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarDayNotes"),
            "ShiftAssignments": db.scalar("SELECT COALESCE(MAX(Id), 0) FROM ShiftAssignments"),
            "ShiftInstances": db.scalar("SELECT COALESCE(MAX(Id), 0) FROM ShiftInstances"),
            "Chores": db.scalar("SELECT COALESCE(MAX(Id), 0) FROM Chores")}


def created_rows(base):
    """The rows the run created since ``base`` (= ``maxima()``).  ``assignments`` are the ones that still HOLD A PERSON: clearing an
    assignment empties its slot (``UserId`` NULL) and keeps the slot and the shift instance the assignment created, so those are listed
    apart (``instances``) and removed by ``remove_created`` through the harness's labelled fixture write."""
    return {"notes": db.q("SELECT Id, Date, Text FROM CalendarDayNotes WHERE Id > ? ORDER BY Id", (base["CalendarDayNotes"],)),
            "assignments": db.q("SELECT sa.Id, sa.UserId, si.WorkDate, si.ShiftTypeId FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId "
                                "WHERE sa.Id > ? AND sa.UserId IS NOT NULL ORDER BY sa.Id", (base["ShiftAssignments"],)),
            "instances": db.q("SELECT Id, ShiftTypeId, WorkDate FROM ShiftInstances WHERE Id > ? ORDER BY Id", (base["ShiftInstances"],)),
            "chores": db.q("SELECT Id, Date, Title, UserId, CanceledAt FROM Chores WHERE Id > ? ORDER BY Id", (base["Chores"],))}


def nothing_left(rows):
    return not (rows["notes"] or rows["assignments"] or rows["instances"] or [c for c in rows["chores"] if c["CanceledAt"] is None])


def remove_created(page, base):
    """Remove what ``created_rows`` finds: day notes, assigned people and live chores through the app's own endpoints (from the reload-free
    Shifts page); then the empty shift instances / slots an assignment leaves behind and the cancelled chores through ``db.fixture_write``
    (labelled, audited), so the database ends exactly as it began.  -> list of answers."""
    rows = created_rows(base)
    if not (rows["notes"] or rows["assignments"] or rows["instances"] or rows["chores"]):
        return []
    answers = []
    ui.goto_actor_page(page, "?Mode=shift&Tab=0")
    for r in rows["notes"]:
        answers.append({"note": r["Id"], **scn.brief(ui.api_post(page, "/Api/Calendar/DeleteDayNote", {"noteId": r["Id"]}))})
    for r in rows["assignments"]:
        answers.append({"assignment": r["Id"], **scn.brief(ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]}))})
    for r in rows["chores"]:
        if r["CanceledAt"] is None:
            answers.append({"chore": r["Id"], **scn.brief(ui.api_post(page, "/Api/Calendar/DeleteChore", {"id": r["Id"]}))})
    label = db.qa_label("p003-cleanup")
    for r in db.q("SELECT si.Id FROM ShiftInstances si WHERE si.Id > ? AND NOT EXISTS "
                  "(SELECT 1 FROM ShiftAssignments a WHERE a.ShiftInstanceId = si.Id AND a.UserId IS NOT NULL)", (base["ShiftInstances"],)):
        db.fixture_write("DELETE FROM ShiftInstances WHERE Id = ?", (r["Id"],), label=label)      # FK cascade removes its (empty) slots
        answers.append({"fixtureDeletedInstance": r["Id"]})
    for r in db.q("SELECT Id FROM Chores WHERE Id > ? AND CanceledAt IS NOT NULL", (base["Chores"],)):
        db.fixture_write("DELETE FROM Chores WHERE Id = ?", (r["Id"],), label=label)             # the app cancels a chore, it never deletes the row
        answers.append({"fixtureDeletedChore": r["Id"]})
    return answers


def dropdown(page):
    return page.evaluate(DROPDOWN_JS)


def input_state(page):
    return page.evaluate(INPUT_STATE_JS)


def open_cell(page, url, row, date):
    """Fresh page load, Quick Entry on, a cell of ``row`` opened (input visible, dropdown rendered)."""
    ui.goto(page, url)
    page.wait_for_function("() => !!document.querySelector('.excel-calendar__table')")
    if not ui.qe_on(page):
        raise RuntimeError("Quick Entry could not be switched on")
    ui.click_cell_body(page, row, date)
    page.locator(QE_INPUT).wait_for(state="visible")
    page.wait_for_function("() => { const i = document.querySelector('input.quick-entry-input'); return !!i && i._eligState !== 'loading' && !!document.querySelector('.quick-entry-dropdown'); }")
    return input_state(page)


def type_query(page, text):
    """Replace the input's text (one ``input`` event; the handler re-renders synchronously) and return the dropdown."""
    inp = page.locator(QE_INPUT)
    inp.wait_for(state="visible")
    inp.fill(text)
    page.wait_for_function("(q) => { const i = document.querySelector('input.quick-entry-input'); return !!i && i.value === q; }", arg=text)
    return dropdown(page)


def item_loc(page, index):
    return page.locator(f'.quick-entry-dropdown [role="option"][data-index="{index}"]')


def cell_key(row, date):
    return f"{row} {date}"


def plus_day(date_iso, n):
    return (datetime.date.fromisoformat(date_iso) + datetime.timedelta(days=n)).isoformat()


def press_expect(page, key, url_part, ms=5000):
    """Press ``key`` and wait (bounded) for a request whose URL holds ``url_part``, then for its response (the commit is in the database
    when it arrives). -> ``(body dict, status)``; ``(None, None)`` when no such request was sent within ``ms`` (the expected outcome of a
    no-commit Tab: a condition wait with a deadline, not a sleep)."""
    try:
        with page.expect_request(lambda r: url_part in r.url, timeout=ms) as ri:
            page.keyboard.press(key)
    except PlaywrightTimeout:
        return None, None
    req = ri.value
    try:
        body = json.loads(common.redact(req.post_data or "{}") or "{}")
    except ValueError:
        body = {}
    resp = req.response()                                       # waits for the response
    return body, (resp.status if resp is not None else None)


def user_ids(users, text):
    return [u["id"] for u in users if u["text"] == text]


def flow(ctx, page, name, rtl, ids, window, problems, evidence, wlog):
    """One culture flow.  Cells: ``start + 1 .. start + 5`` of the week of ``start`` on the three shift-type rows."""
    off = 7 if rtl else 0
    start = window.d(off)
    day = lambda n: window.d(off + n)  # noqa: E731
    shifts_url = ids.shifts(start, "shift")
    chores_url = f"/Calendar/Chores?Start={start}"
    ev = evidence.setdefault(name, {})
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    M, A, N = (ids.row_shift(ids.st_morning), ids.row_shift(ids.st_afternoon), ids.row_shift(ids.st_night))
    base = maxima()
    users = []

    def snap(case, **extra):
        ev.setdefault(case, {}).update(extra)

    def drive(steps):
        """Pointer / key gestures on the open dropdown, one entry of ``steps`` each: ``("arrow",)`` ArrowDown, ``("hover", index)`` the pointer
        moves onto that option, ``("jitter", index)`` two 2 px pointer moves that stay inside the option it is already over, ``("leave",)`` the
        pointer moves out of the dropdown.  -> a trace: after every step the highlighted (``--active``) options and ``aria-activedescendant``."""
        trace = []
        for st in steps:
            if st[0] == "arrow":
                page.keyboard.press("ArrowDown")
            elif st[0] == "hover":
                item_loc(page, st[1]).hover()
            elif st[0] == "jitter":
                box = item_loc(page, st[1]).bounding_box()
                cx, cy = box["x"] + box["width"] / 2, box["y"] + box["height"] / 2
                page.mouse.move(cx + 2, cy + 1)
                page.mouse.move(cx - 2, cy)
            elif st[0] == "leave":
                box = page.locator(".quick-entry-dropdown").bounding_box()
                width = page.evaluate("() => window.innerWidth")
                x = box["x"] - 40 if box["x"] > 60 else min(width - 2, box["x"] + box["width"] + 40)
                page.mouse.move(x, box["y"] + box["height"] / 2)
            else:
                raise RuntimeError(f"unknown gesture {st!r}")
            trace.append({"step": list(st), "active": [i["index"] for i in dropdown(page)["items"] if i["active"]],
                          "aria": page.evaluate(f"() => document.querySelector('{QE_INPUT}').getAttribute('aria-activedescendant')")})
        return trace

    def check_highlight_untouched(case, steps, trace):
        """The pointer never moves the keyboard highlight: after the last step the ``--active`` row and ``aria-activedescendant`` are what the last arrow left."""
        arrows = [i for i, st in enumerate(steps) if st[0] == "arrow"]
        if arrows:
            check(problems, trace[-1]["active"] == trace[arrows[-1]]["active"] and trace[-1]["aria"] == trace[arrows[-1]]["aria"],
                  f"{name}/{case}: a pointer gesture moved the keyboard highlight: after the arrow {trace[arrows[-1]]!r}, at the end {trace[-1]!r}")

    def no_commit_tab(case, url, row, d, text, expect_item, shot=False, gestures=None):
        """Type ``text`` (None = nothing), Tab with no choice (``gestures(dropdown, offered items)`` -> steps for ``drive``, ending without one): no
        write request, no new row, the input is on the next cell and empty."""
        nonlocal users
        open_cell(page, url, row, d)
        if not users:
            users = page.evaluate(USERS_JS)
        dd = type_query(page, text) if text is not None else dropdown(page)
        offered = [i for i in dd["items"] if expect_item(i)]
        check(problems, offered, f"{name}/{case}: the fallback item the case is about is not offered ({dd['items']!r}) - the probe would prove nothing")
        if shot:
            ui.shot(page, f"p0_03_{sha}_{name}_{case}_dropdown")
        trace = None
        if gestures is not None:
            steps = gestures(dd, offered)
            trace = drive(steps)
        before_counts, before_state = counts(), input_state(page)
        wlog.clear()
        page.keyboard.press("Tab")
        moved = ui.observe(page, MOVED_JS, arg=cell_key(row, d), ms=3000)
        writes, after_state, after_counts = wlog.writes(), input_state(page), counts()
        snap(case, query=text, dropdown=dd, trace=trace, before=before_counts, after=after_counts, writes=writes, moved=moved, state=after_state)
        check(problems, not writes, f"{name}/{case}: Tab sent write request(s) {writes!r} (an auto-selected fallback or a withdrawn pointer choice was committed)")
        check(problems, after_counts == before_counts, f"{name}/{case}: the DB counts changed on Tab: {before_counts!r} -> {after_counts!r}")
        next_day = plus_day(d, 1)
        check(problems, moved and after_state["inputPresent"] and after_state["value"] == "" and after_state["cell"] == cell_key(row, next_day),
              f"{name}/{case}: Tab should move to the next cell {cell_key(row, next_day)!r} with an empty input, got {after_state!r}")
        remove_created(page, base)          # whatever a (wrongly) committed Tab wrote: the next case counts from a clean state
        return dd

    def committed_assign(case, row, d, how, query, pick_item, steps=None):
        """``how``: 'arrow' | 'hover' | 'enter' | 'gestures' (``steps(dropdown)`` -> the steps for ``drive``, then Tab).  Exactly one AssignEmployee
        request, for the person ``pick_item(dropdown)`` names."""
        nonlocal users
        open_cell(page, shifts_url, row, d)
        if not users:
            users = page.evaluate(USERS_JS)
        dd = type_query(page, query) if query else dropdown(page)
        listed = [i for i in dd["items"] if not i["dayNote"]]
        need = 4 if how in ("hover", "gestures") else 1
        check(problems, len(listed) >= need, f"{name}/{case}: fewer than {need} people listed ({len(listed)}) - the probe would prove nothing")
        target = pick_item(dd)
        if target is None:
            problems.append(f"{name}/{case}: no item to act on in {dd['items']!r}")
            return
        key = "Enter"
        if how == "arrow":
            page.keyboard.press("ArrowDown")
            dd = dropdown(page)
            active = [i for i in dd["items"] if i["active"]]
            check(problems, len(active) == 1 and active[0]["index"] == target["index"], f"{name}/{case}: after ArrowDown the active item is {active!r}, expected index {target['index']}")
            key = "Tab"
        elif how == "hover":
            item_loc(page, target["index"]).hover()
            key = "Tab"
        elif how == "gestures":
            gestures = steps(dd)
            trace = drive(gestures)
            snap(case, steps=[list(g) for g in gestures], trace=trace)
            check_highlight_untouched(case, gestures, trace)
            key = "Tab"
        wlog.clear()
        body, status = press_expect(page, key, "handler=AssignEmployee")
        rows = created_rows(base)["assignments"]
        want_ids = user_ids(users, target["text"])
        snap(case, how=how, query=query, target=target, request=body, status=status, writes=wlog.writes(), wantIds=want_ids, created=rows)
        if body is None:
            problems.append(f"{name}/{case}: {how} + {key} on {target['text']!r} sent no AssignEmployee request (writes seen: {wlog.writes()!r})")
        else:
            check(problems, str(body.get("userId")) in want_ids, f"{name}/{case}: the request assigns user {body.get('userId')!r}, expected {target['text']!r} (ids {want_ids!r})")
            check(problems, body.get("date") == d and str(body.get("shiftTypeId")) == row.replace("shift-", ""),
                  f"{name}/{case}: the request is for {body.get('shiftTypeId')!r} on {body.get('date')!r}, expected {row} on {d}")
        check(problems, len([w for w in wlog.writes() if "handler=AssignEmployee" in w["url"]]) <= 1,
              f"{name}/{case}: more than one AssignEmployee request: {wlog.writes()!r}")
        if body is not None:
            check(problems, status == 200 and [r["UserId"] for r in rows] == [body.get("userId")] and rows[0]["WorkDate"] == d,
                  f"{name}/{case}: AssignEmployee answered HTTP {status}, the DB holds {rows!r} (expected one row for user {body.get('userId')!r} on {d})")
        remove_created(page, base)

    def committed_daynote(case, row, d, how, text):
        """``how``: 'arrow' | 'hover' | 'enter' on the (only) day-note fallback item: exactly one QuickAddDayNote with ``text``."""
        open_cell(page, shifts_url, row, d)
        dd = type_query(page, text)
        fallback = next((i for i in dd["items"] if i["dayNote"]), None)
        if fallback is None:
            problems.append(f"{name}/{case}: the day-note fallback is not offered ({dd['items']!r})")
            return
        key = "Enter"
        if how == "arrow":
            page.keyboard.press("ArrowDown")
            check(problems, [i["index"] for i in dropdown(page)["items"] if i["active"]] == [fallback["index"]], f"{name}/{case}: ArrowDown did not highlight the fallback item")
            key = "Tab"
        elif how == "hover":
            item_loc(page, fallback["index"]).hover()
            key = "Tab"
        wlog.clear()
        body, status = press_expect(page, key, "QuickAddDayNote")
        rows = created_rows(base)["notes"]
        snap(case, how=how, query=text, request=body, status=status, writes=wlog.writes(), created=rows)
        if body is None:
            problems.append(f"{name}/{case}: {how} + {key} on the day-note item sent no QuickAddDayNote request (writes seen: {wlog.writes()!r})")
        else:
            check(problems, body.get("text") == text and body.get("date") == d, f"{name}/{case}: the request is {body!r}, expected text {text!r} on {d}")
        check(problems, [r["Text"] for r in rows] == [text], f"{name}/{case}: DB day notes created {rows!r}, expected exactly one with {text!r}")
        remove_created(page, base)

    # ---------------------------------------------------------------------------------------------- 1, 2: the day-note fallback + Tab
    with Section(problems, f"{name}/fallback-latin"):
        no_commit_tab("fallback-latin", shifts_url, M, day(1), LATIN_FALLBACK, lambda i: i["dayNote"], shot=True)
    with Section(problems, f"{name}/fallback-hebrew"):
        no_commit_tab("fallback-hebrew", shifts_url, A, day(1), HEBREW_DAY_AT, lambda i: i["dayNote"])

    # ---------------------------------------------------------------------------------------------- 3: people listed, no choice made
    with Section(problems, f"{name}/matched-no-choice"):
        open_cell(page, shifts_url, N, day(1))
        users = page.evaluate(USERS_JS)
        first = dropdown(page)["items"][0]["text"]
        page.keyboard.press("Escape")
        no_commit_tab("matched-no-choice", shifts_url, N, day(1), first[:4], lambda i: not i["dayNote"] and not i["textEntry"])

    # ---------------------------------------------------------------------------------------------- 4: the Chores fallback
    with Section(problems, f"{name}/chore-fallback"):
        no_commit_tab("chore-fallback", chores_url, ids.row_user(), day(2), "zzqq chore", lambda i: i["textEntry"] and not i["dayNote"])

    # ---------------------------------------------------------------------------------------------- 5, 6: an explicit choice commits it
    with Section(problems, f"{name}/arrow-tab"):
        committed_assign("arrow-tab", M, day(3), "arrow", None, lambda dd: dd["items"][0])
    with Section(problems, f"{name}/hover-tab"):
        committed_assign("hover-tab", A, day(3), "hover", None, lambda dd: dd["items"][3])

    # ---------------------------------------------------------------------------------------------- 7, 8: explicit choice of the fallback itself
    with Section(problems, f"{name}/arrow-daynote-tab"):
        committed_daynote("arrow-daynote-tab", N, day(3), "arrow", "zzqq arrow")
    with Section(problems, f"{name}/hover-daynote-tab"):
        committed_daynote("hover-daynote-tab", M, day(4), "hover", "zzqq hover")

    # ---------------------------------------------------------------------------------------------- 9, 10: Enter is unchanged
    with Section(problems, f"{name}/enter-daynote"):
        committed_daynote("enter-daynote", A, day(4), "enter", "zzqq enter")
    with Section(problems, f"{name}/enter-top-match"):
        open_cell(page, shifts_url, N, day(4))
        top = dropdown(page)["items"][0]
        page.keyboard.press("Escape")
        committed_assign("enter-top-match", N, day(4), "enter", top["text"], lambda dd: dd["items"][0])

    # ---------------------------------------------------------------------------------------------- 11: a fresh render forgets the choice
    with Section(problems, f"{name}/reset-on-typing"):
        open_cell(page, shifts_url, M, day(5))
        users = page.evaluate(USERS_JS)
        page.keyboard.press("ArrowDown")
        chosen = [i for i in dropdown(page)["items"] if i["active"]]
        check(problems, len(chosen) == 1, f"{name}/reset-on-typing: ArrowDown highlighted {chosen!r}")
        letter = chosen[0]["text"][0] if chosen else "C"
        page.locator(QE_INPUT).press_sequentially(letter)                     # a real keystroke: the input handler re-renders the list
        page.wait_for_function("(q) => { const i = document.querySelector('input.quick-entry-input'); return !!i && i.value === q; }", arg=letter)
        after_type = dropdown(page)
        check(problems, not any(i["active"] for i in after_type["items"]), f"{name}/reset-on-typing: the highlight survived the re-render: {after_type['items']!r}")
        before_counts = counts()
        wlog.clear()
        page.keyboard.press("Tab")
        moved = ui.observe(page, MOVED_JS, arg=cell_key(M, day(5)), ms=3000)
        writes, state, after_counts = wlog.writes(), input_state(page), counts()
        snap("reset-on-typing", letter=letter, writes=writes, moved=moved, state=state, before=before_counts, after=after_counts)
        check(problems, not writes, f"{name}/reset-on-typing: Tab after typing sent {writes!r} (the earlier arrow choice was committed)")
        check(problems, after_counts == before_counts, f"{name}/reset-on-typing: DB counts changed {before_counts!r} -> {after_counts!r}")
        check(problems, moved and state["cell"] == cell_key(M, day(6)), f"{name}/reset-on-typing: Tab should advance to {cell_key(M, day(6))!r}, got {state!r}")
        remove_created(page, base)

    # ---------------------------------------------------------------------------------------------- 14-17: pointer vs keyboard choices (ruling R73)
    def idx(dd, n):
        return dd["items"][n]["index"]

    with Section(problems, f"{name}/hover-arrow-jitter"):
        committed_assign("hover-arrow-jitter", A, day(5), "gestures", None, lambda dd: dd["items"][0],
                         steps=lambda dd: [("hover", idx(dd, 2)), ("arrow",), ("jitter", idx(dd, 2))])
    with Section(problems, f"{name}/arrow-then-pointer-row"):
        committed_assign("arrow-then-pointer-row", N, day(5), "gestures", None, lambda dd: dd["items"][3],
                         steps=lambda dd: [("arrow",), ("hover", idx(dd, 3))])
    with Section(problems, f"{name}/hover-leave-daynote"):
        no_commit_tab("hover-leave-daynote", shifts_url, M, day(2), LATIN_FALLBACK, lambda i: i["dayNote"],
                      gestures=lambda dd, offered: [("hover", offered[0]["index"]), ("leave",)])
    with Section(problems, f"{name}/arrow-pointer-leave"):
        committed_assign("arrow-pointer-leave", A, day(2), "gestures", None, lambda dd: dd["items"][0],
                         steps=lambda dd: [("arrow",), ("hover", idx(dd, 3)), ("leave",)])

    # ---------------------------------------------------------------------------------------------- 12: IME composition (existing guard)
    with Section(problems, f"{name}/ime-tab"):
        open_cell(page, shifts_url, A, day(5))
        dd = type_query(page, LATIN_FALLBACK)
        check(problems, any(i["dayNote"] for i in dd["items"]), f"{name}/ime-tab: the day-note fallback is not offered")
        page.evaluate("() => document.querySelector('input.quick-entry-input').dispatchEvent(new CompositionEvent('compositionstart'))")
        before_counts = counts()
        wlog.clear()
        page.keyboard.press("Tab")
        # nothing may happen: condition wait with a deadline for the input to LEAVE the cell (it must not)
        left = ui.observe(page, MOVED_JS, arg=cell_key(A, day(5)), ms=1500)
        state, writes, after_counts = input_state(page), wlog.writes(), counts()
        snap("ime-tab", writes=writes, left=left, state=state, before=before_counts, after=after_counts)
        check(problems, not writes and after_counts == before_counts, f"{name}/ime-tab: Tab during a composition sent {writes!r} / changed the DB {before_counts!r} -> {after_counts!r}")
        check(problems, not left and state["inputPresent"] and state["cell"] == cell_key(A, day(5)) and state["value"] == LATIN_FALLBACK,
              f"{name}/ime-tab: Tab during a composition must leave the input alone, got {state!r}")
        page.evaluate("() => document.querySelector('input.quick-entry-input').dispatchEvent(new CompositionEvent('compositionend'))")
        remove_created(page, base)

    # ---------------------------------------------------------------------------------------------- 13: the slash command palette
    with Section(problems, f"{name}/slash-tab"):
        open_cell(page, shifts_url, N, day(5))
        dd = type_query(page, "/")
        commands = [i for i in dd["items"] if i["command"]]
        check(problems, commands and not any(i["active"] for i in dd["items"]), f"{name}/slash-tab: the palette is not open or has a highlighted item: {dd['items']!r}")
        before_counts = counts()
        wlog.clear()
        page.keyboard.press("Tab")
        moved = ui.observe(page, MOVED_JS, arg=cell_key(N, day(5)), ms=3000)
        state = input_state(page)
        snap("slash-tab-plain", writes=wlog.writes(), moved=moved, state=state)
        check(problems, not wlog.writes() and counts() == before_counts, f"{name}/slash-tab: Tab on the palette sent {wlog.writes()!r}")
        check(problems, moved and state["cell"] == cell_key(N, window.d(off + 6)) and state["chips"] == 0,
              f"{name}/slash-tab: Tab on the palette without a choice should advance to the next cell, got {state!r}")
        open_cell(page, shifts_url, A, day(5))
        dd = type_query(page, "/")
        page.keyboard.press("ArrowDown")
        wlog.clear()
        page.keyboard.press("Tab")
        page.wait_for_function("() => document.querySelectorAll('.quick-entry-chip--home').length > 0")
        state = input_state(page)
        snap("slash-arrow-tab", writes=wlog.writes(), state=state)
        check(problems, not wlog.writes() and state["homeChip"] == 1 and state["cell"] == cell_key(A, day(5)),
              f"{name}/slash-tab: ArrowDown + Tab should insert the /home chip in the same cell with no request, got {state!r} / {wlog.writes()!r}")
        page.keyboard.press("Escape")
        remove_created(page, base)

    ev["createdByFlow"] = created_rows(base)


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
    initial = maxima()
    initial_counts = counts()
    evidence["countsBefore"] = initial_counts

    # the app LEARNS the user's preferred language from the culture cookie (PreferredLanguageLearningMiddleware): the LTR flow sets en-US
    # explicitly and the run ends with an en-US request that puts the stored value back (the recipe of test_p0_02)
    lang_before = db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (ids.persona_user,))
    evidence["preferredLanguageBefore"] = lang_before
    ltr_ctx, ltr = ctx.login(PERSONA)
    ltr_ctx.add_cookies([{"name": ".AspNetCore.Culture", "value": "c=en-US|uic=en-US", "url": ui.base()}])
    ltr.on("pageerror", lambda e: page_errors.append(str(e)))
    ltr_log = WriteLog(ltr)
    rtl_ctx = ctx.new_context()
    rtl = ui.login(rtl_ctx, PERSONA)
    rtl_ctx.add_cookies([{"name": ".AspNetCore.Culture", "value": "c=he-IL|uic=he-IL", "url": ui.base()}])   # AFTER the login (it rewrites the cookie)
    rtl.on("pageerror", lambda e: page_errors.append(str(e)))
    rtl_log = WriteLog(rtl)

    try:
        flow(ctx, ltr, "ltr", False, ids, window, problems, evidence, ltr_log)
        flow(ctx, rtl, "rtl", True, ids, window, problems, evidence, rtl_log)
        evidence["noiseSeen"] = {"ltr": ltr_log.noise, "rtl": rtl_log.noise}
        with Section(problems, "restore-language"):
            rtl_ctx.close()                                     # its open page keeps re-learning he-IL while it lives
            target = lang_before or "en-US"
            ltr_ctx.add_cookies([{"name": ".AspNetCore.Culture", "value": f"c={target}|uic={target}", "url": ui.base()}])
            ui.goto(ltr, "/My")                                 # the learning middleware stores the cookie's culture again
            lang_after = db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (ids.persona_user,))
            evidence["preferredLanguageAfter"] = lang_after
            check(problems, lang_after == target, f"restore-language: the persona's PreferredLanguage is {lang_after!r}, it was {lang_before!r}")
        with Section(problems, "served"):
            served = {lit: ui.served_literal("/js/calendar-quick-entry.js", lit) for lit in SERVED_LITERALS}
            evidence["servedLiterals"] = served
            for lit, present in served.items():
                check(problems, present, f"served: /js/calendar-quick-entry.js does not contain {lit!r} (stale or pre-fix build)")
    finally:
        with Section(problems, "cleanup"):
            evidence["cleanupAnswers"] = remove_created(ltr, initial)
        left = created_rows(initial)
        evidence["rowsLeft"] = left
        evidence["countsAfter"] = counts()
        lang_end = db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (ids.persona_user,))
        evidence["preferredLanguageEnd"] = lang_end
        if lang_end != (lang_before or "en-US"):
            problems.append(f"the persona's PreferredLanguage ends the run as {lang_end!r}, it started as {lang_before!r}")
        if not nothing_left(left):
            problems.append(f"cleanup left rows behind: {left!r}")
        if evidence["countsAfter"] != initial_counts:
            problems.append(f"the DB counts differ after the run: {initial_counts!r} -> {evidence['countsAfter']!r}")
        if page_errors:
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
        evidence["pageErrors"] = page_errors[:10]
        evidence["problems"] = problems
        ctx.save("evidence", evidence)
        ctx.notes.extend(notes)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:80])
    return {"build": sha, "problems": 0, "countsBefore": initial_counts, "countsAfter": evidence["countsAfter"]}
