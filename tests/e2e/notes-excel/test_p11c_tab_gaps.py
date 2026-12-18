"""Plan 11, batch C1 (section 5.6 "test_p11c_tab_gaps.py"): the Calendar Tabs editor gaps, in a real browser.

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane 4 --only "test_p11c_tab_gaps*"``.  Lanes 2-5 only, never lane 1, never the live :5000 database.
WRITE-ONLY at the time of writing: the controller runs it (the batch builder never starts a lane).

It writes ``QA-`` fixtures into the isolated DB only (labelled ``db.fixture_write``; every one is removed again, and the three tabs' neighbours get
their ``SortOrder`` back because a move normalises the whole group to 0..n-1):  three tabs of the Oren / Alhut calendar, one area-wide shift type of
a SIBLING molecule of the same area (job type Alhut, so it is a row of the calendar), and one live Free Text on the first tab.

Sections (a failing or crashing section is RECORDED as a problem and the run continues, so one run lists everything that is wrong):
  1 area-wide row     the sibling molecule's area-wide shift is listed in the editor as "name - Area", ticking it and saving stores it on the tab
                      (ShiftTabShiftTypes row), and the tab's chips name it the same way
  2 always-on rows    HOME / OFFLINE / shared rows are rendered disabled with the "Always shown on every tab" note; an ordinary row is not
  3 move              the earlier / later buttons change the order on the admin list AND on the Shifts strip; the first row's earlier button and the
                      last row's later button are disabled; an RTL page puts the first button's arrow on the right
  4 hide / show       Hide: the tab leaves the Shifts strip, the admin row is greyed with the "Hidden" badge and the preview pill is dimmed; the person
                      whose last tab it was lands on All; Show brings it back and the person is on it again
  5 second desk       gap 5 belongs to batch C2: a person whose HOME desk is one of the molecule's desks and who holds a LIVE membership of ANOTHER desk of
                      the same molecule appears on the By Person roster of a tab whose only desk is that second desk.  Runs only with ``--arg c2=1`` (the
                      controller passes it on a build that contains C2); without it a note says so.  The person is an active, non-group person of the
                      calendar's job type; a snapshot without one gets a labelled membership for an ordinary person.  The week is one in which the person
                      has NO assignment (so no cross-over row can put them on the tab: HOME / OFFLINE / shared rows count).  NEGATIVE CONTROL first: with
                      the membership deleted the row is absent; live, it is present on the tab and on All; a tab of a third desk does not list them
  6 delete message    the delete confirmation of the tab with a note says "1 calendar note(s) written on this tab stay, read-only, on the All view."
                      (read from the CheckTabUsage answer and seen in the confirmation dialog); a tab without notes gets the unchanged message
  7 Hebrew            he-IL: the Tabs page says "דסקים" and the preview strip "הכל" (never "הכול" / "חברות"), the off-tab warning of the localization
                      script reads "משתמש זה אינו מהדסקים של לשונית זו.", the area-wide row ends in "אזור"

Evidence: screenshots of the editor (LTR and RTL) and ``evidence.json``.
"""
import datetime
import os
import re

import common
import db
import scn
import ui
from probe_kit import Section, check, preferred_language, restore_preferred_language, set_culture

TAGS = ("p11", "p11c", "tabs", "audit")
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA
ADMIN_FALLBACK_PERSONA = common.OWNER_PERSONA

NOTE_EN = "Always shown on every tab"
NOTE_HE = "מוצג תמיד בכל הלשוניות"
HIDDEN_EN = "Hidden"
HIDDEN_HE = "מוסתרת"
DELETE_NOTES_EN = "1 calendar note(s) written on this tab stay, read-only, on the All view."
OFF_TAB_HE = "משתמש זה אינו מהדסקים של לשונית זו."

ADMIN = "/Admin/Organization/Tabs"

# ---- page probes ---------------------------------------------------------------------------------------------------------
ROWS_JS = r"""() => Array.from(document.querySelectorAll('section[aria-labelledby="tabsConfiguredHeading"] tbody tr')).map(tr => {
  const edit = tr.querySelector('.js-edit-tab');
  const bdi = tr.querySelector('td bdi');
  const move = Array.from(tr.querySelectorAll('form[action*="handler=Move"] button'));
  const act = tr.querySelector('form[action*="handler=SetActive"] button');
  const chips = Array.from(tr.querySelectorAll('.tab-chip bdi')).map(x => x.textContent.trim());
  return { id: edit ? edit.dataset.id : null, nameEn: bdi ? bdi.textContent.trim() : '',
           hidden: tr.classList.contains('tab-row--hidden'),
           badge: (tr.querySelector('.tab-chip--hidden') || {}).textContent || null,
           earlier: move[0] ? { disabled: move[0].disabled, label: move[0].getAttribute('aria-label'), glyph: move[0].textContent.trim() } : null,
           later: move[1] ? { disabled: move[1].disabled, label: move[1].getAttribute('aria-label'), glyph: move[1].textContent.trim() } : null,
           toggle: act ? act.textContent.trim() : null, chips };
})"""

PILLS_JS = r"""() => Array.from(document.querySelectorAll('#tabsPreviewStrip .cal-tab')).map(p => ({
  id: p.dataset.previewTabId || null, text: p.textContent.replace(/\s+/g, ' ').trim(), hidden: p.classList.contains('cal-tab--hidden') }))"""

CHECKLIST_JS = r"""() => Array.from(document.querySelectorAll('#tabForm input.js-shifttype-chk')).map(i => {
  const label = i.closest('label');
  const note = label ? label.querySelector('.tab-always-on-note') : null;
  return { value: i.value, disabled: i.disabled, checked: i.checked,
           name: label ? label.textContent.replace(note ? note.textContent : '', '').replace(/\s+/g, ' ').trim() : '',
           note: note ? note.textContent.trim() : null };
})"""

STRIP_JS = r"""() => Array.from(document.querySelectorAll('.cal-tabs a.cal-tab')).map(a => ({
  text: ((a.querySelector('bdi') || a).textContent || '').trim(), active: a.classList.contains('cal-tab--active'),
  href: a.getAttribute('href') }))"""


# ---- fixtures ------------------------------------------------------------------------------------------------------------
def _fresh_created_at():
    sample = db.scalar("SELECT CreatedAt FROM ShiftTabs ORDER BY Id LIMIT 1")
    return sample or "2026-01-01 00:00:00.0000000"


def insert_tabs(ids, label):
    """Three QA tabs at the END of the calendar's strip -> {key: {id, nameEn, nameHe}}."""
    top = db.scalar("SELECT COALESCE(MAX(SortOrder), 0) FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt)) or 0
    out = {}
    for n, key in enumerate(("a", "b", "c"), start=1):
        en, he = f"{label}-{key}", f"{label}-{key}-he"
        _, rid = db.fixture_write(
            "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) "
            "VALUES (?, ?, ?, ?, 1, NULL, ?, 1, ?)", (ids.mol, ids.jt, en, he, top + n, _fresh_created_at()), label=label)
        out[key] = {"id": rid, "nameEn": en, "nameHe": he}
    return out


def insert_area_type(ids, sibling, label):
    """An area-wide shift type CREATED in a sibling molecule of the same area, of the calendar's job type (so it is a row of the calendar)."""
    _, rid = db.fixture_write(
        "INSERT INTO ShiftTypes (Key, Scope, AreaId, MoleculeId, JobTypeId, Start, End, CountsTowardHourLimits, IsBlocking, RequiresOfficerRank, NameEn) "
        "VALUES (?, 2, ?, ?, ?, '09:00', '17:00', 0, 0, 0, ?)", (f"{label}-AREA", ids.area, sibling, ids.jt, f"{label}-area-type"), label=label)
    return rid


def insert_free_text(ids, tab_id, label):
    """One live Free Text on the tab's level (rows written the way the unit tests write them; enum values are the stored integers)."""
    scope = f"shifts:{ids.mol}:{ids.jt}:tab{tab_id}"
    calendar = f"shifts:{ids.mol}:{ids.jt}"
    day = db.scalar("SELECT date('now', '+1 day')")
    now = db.scalar("SELECT strftime('%Y-%m-%d %H:%M:%f0000', 'now')")
    _, rid = db.fixture_write(
        "INSERT INTO CalendarFreeTexts (ScopeKey, CalendarKey, TabId, CalendarKind, MoleculeId, JobTypeId, AnchorKind, Date, TargetId, Text, Version, CreatedAt, UpdatedAt) "
        "VALUES (?, ?, ?, 1, ?, ?, 1, ?, 0, ?, 1, ?, ?)", (scope, calendar, tab_id, ids.mol, ids.jt, day, f"{label} note", now, now), label=label)
    return rid


def pick_second_desk_person(ids):
    """An active, non-group person of the calendar's job type whose HOME desk is a desk of the molecule and who holds a LIVE membership of a
    DIFFERENT desk of the same molecule (h = the home desk, c = the membership's desk), or None."""
    rows = db.q(
        "SELECT u.Id AS UserId, u.DisplayName AS Name, u.CompanyId AS Home, m.Id AS MembershipId, m.CompanyId AS Second, m.DeletedAt AS DeletedAt "
        "FROM Users u JOIN CompanyMemberships m ON m.UserId = u.Id "
        "JOIN Companies c ON c.Id = m.CompanyId JOIN Companies h ON h.Id = u.CompanyId "
        "WHERE m.CompanyId <> u.CompanyId AND m.IsDeleted = 0 AND c.MoleculeId = ? AND h.MoleculeId = ? "
        "AND u.IsActive = 1 AND u.AccountType <> 2 AND u.JobTypeId = ? ORDER BY u.Id, m.CompanyId LIMIT 1", (ids.mol, ids.mol, ids.jt))
    return rows[0] if rows else None


def insert_second_desk_membership(ids, label):
    """The snapshot has no such person: give an ordinary one (active, non-group, the calendar's job type, home desk in the molecule) a membership of
    another desk of the molecule.  Inserted DELETED (the negative control's state); the run deletes the row again.  -> (person row, membership id)"""
    people = db.q(
        "SELECT u.Id AS UserId, u.DisplayName AS Name, u.CompanyId AS Home FROM Users u JOIN Companies h ON h.Id = u.CompanyId "
        "WHERE h.MoleculeId = ? AND u.IsActive = 1 AND u.AccountType <> 2 AND u.JobTypeId = ? ORDER BY u.Id LIMIT 1", (ids.mol, ids.jt))
    if not people:
        return None, None
    person = people[0]
    second = db.scalar("SELECT Id FROM Companies WHERE MoleculeId = ? AND Id <> ? ORDER BY Id LIMIT 1", (ids.mol, person["Home"]))
    if second is None:
        return None, None
    stamp = db.scalar("SELECT strftime('%Y-%m-%d %H:%M:%f0000', 'now')")
    _, mid = db.fixture_write(
        "INSERT INTO CompanyMemberships (UserId, CompanyId, DoesShifts, IsPrimary, IsDeleted, DeletedAt, JoinedAt, GrantedBy) "
        f"VALUES (?, ?, 1, 0, 1, ?, ?, 0) /* {label} */", (person["UserId"], second, stamp, stamp), label=label)
    return dict(person, Second=second, MembershipId=mid, DeletedAt=None), mid


def set_membership_deleted(membership_id, deleted, label):
    """Soft-delete (``deleted``) or revive one membership row, the way the application does (IsDeleted + DeletedAt)."""
    stamp = db.scalar("SELECT strftime('%Y-%m-%d %H:%M:%f0000', 'now')") if deleted else None
    db.fixture_write("UPDATE CompanyMemberships SET IsDeleted = ?, DeletedAt = ? WHERE Id = ?", (1 if deleted else 0, stamp, membership_id), label=label)


def week_without_assignments(user_id):
    """The first Sunday on/after ``common.future_week_start()`` whose seven days hold NO assignment of ``user_id`` on any shift type: no cross-over
    row (an assignment on a type the tab shows - HOME / OFFLINE / shared rows included) can put the person on a tab by itself."""
    day = common.future_week_start()
    for _ in range(60):
        n = db.scalar(
            "SELECT COUNT(*) FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId "
            "WHERE sa.UserId = ? AND substr(si.WorkDate, 1, 10) >= ? AND substr(si.WorkDate, 1, 10) <= ?",
            (user_id, day.isoformat(), (day + datetime.timedelta(days=6)).isoformat()))
        if not n:
            return day
        day += datetime.timedelta(days=7)
    raise RuntimeError(f"no week within 60 weeks of {common.future_week_start()} without an assignment of user {user_id}")


def insert_second_desk_tab(ids, label, desk, shift_type):
    """A QA tab at the end of the strip that ticks ONE desk and ONE shift type (deleted with the other QA tabs; its children cascade)."""
    top = db.scalar("SELECT COALESCE(MAX(SortOrder), 0) FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt)) or 0
    en = f"{label}-d"
    _, tab_id = db.fixture_write(
        "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) "
        "VALUES (?, ?, ?, ?, 1, NULL, ?, 1, ?)", (ids.mol, ids.jt, en, f"{en}-he", top + 1, _fresh_created_at()), label=label)
    db.fixture_write(f"INSERT INTO ShiftTabCompanies (ShiftTabId, CompanyId) VALUES (?, ?) /* {label} */", (tab_id, desk), label=label)
    db.fixture_write(f"INSERT INTO ShiftTabShiftTypes (ShiftTabId, ShiftTypeId) VALUES (?, ?) /* {label} */", (tab_id, shift_type), label=label)
    return {"id": tab_id, "nameEn": en}


def by_person_rows(page, ids, start, tab_id, user_id):
    """Open By Person (a week from ``start``) on ``tab_id`` (0 = All) -> (rows drawn, rows of ``user_id``, the active pill's text)."""
    ui.goto(page, f"/Calendar/Shifts?MoleculeId={ids.mol}&JobTypeId={ids.jt}&Mode=user&ViewMode=week&Start={start.isoformat()}&Tab={tab_id}")
    drawn = page.locator('[data-row-id^="user-"]').count()
    mine = page.locator(f'[data-row-id="user-{user_id}"]').count()
    active = next((s["text"] for s in page.evaluate(STRIP_JS) if s["active"]), None)
    return drawn, mine, active


def remember_tab(page, ids, tab_id):
    """Open the Shifts calendar on ``tab_id``: the page remembers it as the person's last tab for (molecule, job type)."""
    ui.goto(page, f"/Calendar/Shifts?MoleculeId={ids.mol}&JobTypeId={ids.jt}&Tab={tab_id}")


def strip(page, ids):
    """The Shifts strip with NO tab parameter: what a person lands on (remembered tab, else All)."""
    ui.goto(page, f"/Calendar/Shifts?MoleculeId={ids.mol}&JobTypeId={ids.jt}")
    return page.evaluate(STRIP_JS)


def admin(page, ids):
    return ui.goto(page, f"{ADMIN}?MoleculeId={ids.mol}&JobTypeId={ids.jt}", expect_ok=False)


def qa_order(items, names):
    """The QA tab names of ``items`` (dicts with ``text`` or ``nameEn``) in page order."""
    key = "text" if items and "text" in items[0] else "nameEn"
    return [i[key] for i in items if i[key] in names]


def row_of(rows, tab):
    return next((r for r in rows if str(r["id"]) == str(tab["id"])), None)


def press(page, tab_id, handler, value=None):
    """Click one of a row's POST buttons and wait for the redirect back to the list."""
    sel = f'tr:has(.js-edit-tab[data-id="{tab_id}"]) form[action*="handler={handler}"] '
    sel += f'button[value="{value}"]' if value is not None else "button"
    with page.expect_navigation(wait_until="domcontentloaded"):
        page.click(sel)
    page.wait_for_load_state("networkidle")


# ---- the run -------------------------------------------------------------------------------------------------------------
def run(ctx):
    ids = scn.Ids()
    label = db.qa_label("tabgaps")
    problems, notes, evidence = [], [], {"label": label}
    page_errors = []

    sibling = db.scalar("SELECT Id FROM Molecules WHERE AreaId = ? AND Id <> ? AND IsActive = 1 ORDER BY Id LIMIT 1", (ids.area, ids.mol))
    if sibling is None:
        raise common.ConfigError("the snapshot has no second active molecule in the Oren area: gap 1 (an area-wide shift of a sibling molecule) cannot be tested")

    # Who runs the sections: the molecule admin, else the owner (the molecule admin may lack ManageCalendarTabs on this snapshot).  Decided BEFORE any
    # fixture is written, because the rows this run must put back (remembered tab, preferred language) are the ACTOR's.
    admin_actor = PERSONA
    context, page = ctx.login(PERSONA)
    page.on("pageerror", lambda e: page_errors.append(str(e)))
    resp = admin(page, ids)
    if resp is None or resp.status != 200 or ui.path_of(page.url) != ADMIN:
        admin_actor = ADMIN_FALLBACK_PERSONA
        context, page = ctx.login(ADMIN_FALLBACK_PERSONA)
        page.on("pageerror", lambda e: page_errors.append(str(e)))
        resp = admin(page, ids)
    if resp is None or resp.status != 200 or ui.path_of(page.url) != ADMIN:
        raise AssertionError(f"{admin_actor} could not open the Tabs page (HTTP {resp.status if resp else None}, ended on {ui.path_of(page.url)})")

    uid = db.user_id(admin_actor)
    pref_before = preferred_language(uid)
    sort_before = db.q("SELECT Id, SortOrder FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt))
    last_before = db.q("SELECT Id, TabId FROM UserShiftTabPreferences WHERE UserId = ? AND MoleculeId = ? AND JobTypeId = ?", (uid, ids.mol, ids.jt))
    evidence.update({"adminActor": admin_actor, "sibling": sibling, "sortBefore": sort_before, "lastTabBefore": last_before, "preferredLanguage": pref_before})

    tabs, area_type, free_text = {}, None, None
    membership = None                                                        # section 5's membership row: {id, created, deletedAt}
    try:
        tabs = insert_tabs(ids, label)
        area_type = insert_area_type(ids, sibling, label)
        free_text = insert_free_text(ids, tabs["a"]["id"], label)
        evidence.update({"tabs": tabs, "areaType": area_type, "freeText": free_text})
        names = {t["nameEn"] for t in tabs.values()}
        area_name_en = f"{label}-area-type — Area"

        # ------------------------------------------------------------------------------------------ 1. an area-wide row of a sibling molecule
        with Section(problems, "1/area-wide"):
            admin(page, ids)
            boxes = page.evaluate(CHECKLIST_JS)
            mine = next((b for b in boxes if b["value"] == str(area_type)), None)
            check(problems, mine is not None, f"1: the sibling molecule's area-wide shift ({area_type}) is not listed in the editor: {[b['name'] for b in boxes]!r}")
            if mine:
                check(problems, mine["name"] == area_name_en, f"1: the row should read {area_name_en!r}, reads {mine['name']!r}")
                check(problems, not mine["disabled"], "1: an area-wide row of the calendar's job type is an ordinary row (not always-on): it must be tickable")
                page.click(f'.js-edit-tab[data-id="{tabs["b"]["id"]}"]')
                page.check(f'#tabForm input.js-shifttype-chk[value="{area_type}"]')
                with page.expect_navigation(wait_until="domcontentloaded"):
                    page.click("#tabForm button[type=submit]")
                page.wait_for_load_state("networkidle")
                stored = db.count("ShiftTabShiftTypes", "ShiftTabId = ? AND ShiftTypeId = ?", (tabs["b"]["id"], area_type))
                check(problems, stored == 1, f"1: ticking the area-wide row and saving must store it on the tab (ShiftTabShiftTypes rows: {stored})")
                row = row_of(page.evaluate(ROWS_JS), tabs["b"])
                check(problems, bool(row) and area_name_en in row["chips"], f"1: the tab's chips should name the row {area_name_en!r}: {row and row['chips']!r}")
            evidence["areaWide"] = {"listed": bool(mine), "boxes": len(boxes)}

        # ------------------------------------------------------------------------------------------ 2. always-on rows
        with Section(problems, "2/always-on"):
            admin(page, ids)
            boxes = page.evaluate(CHECKLIST_JS)
            always = [b for b in boxes if b["note"] is not None]
            check(problems, len(always) > 0,
                  f"2: no always-on row (HOME / OFFLINE / a shared row) carries the note in this snapshot: {[b['name'] for b in boxes]!r} - the check would prove nothing")
            for b in always:
                check(problems, b["disabled"], f"2: the always-on row {b['name']!r} must be rendered disabled")
                check(problems, b["note"] == NOTE_EN, f"2: its note should read {NOTE_EN!r}, reads {b['note']!r}")
            ordinary = [b for b in boxes if b["note"] is None]
            check(problems, ordinary and all(not b["disabled"] for b in ordinary), "2: an ordinary row must stay tickable")
            ui.shot(page, "p11c_editor_en")
            evidence["alwaysOn"] = {"rows": [b["name"] for b in always], "ordinary": len(ordinary)}

        # ------------------------------------------------------------------------------------------ 3. move
        with Section(problems, "3/move"):
            admin(page, ids)
            rows = page.evaluate(ROWS_JS)
            check(problems, qa_order(rows, names) == [tabs[k]["nameEn"] for k in "abc"], f"3: the QA tabs should start in order a, b, c: {qa_order(rows, names)!r}")
            first, last = rows[0], rows[-1]
            check(problems, first["earlier"] and first["earlier"]["disabled"], f"3: the earlier button of the first row must be disabled: {first['earlier']!r}")
            check(problems, last["later"] and last["later"]["disabled"], f"3: the later button of the last row must be disabled: {last['later']!r}")

            press(page, tabs["a"]["id"], "Move", "1")                       # a later: b a c
            rows = page.evaluate(ROWS_JS)
            check(problems, qa_order(rows, names) == [tabs[k]["nameEn"] for k in "bac"], f"3: after moving a later the order should be b, a, c: {qa_order(rows, names)!r}")
            press(page, tabs["c"]["id"], "Move", "-1")                      # c earlier: b c a
            rows = page.evaluate(ROWS_JS)
            want = [tabs[k]["nameEn"] for k in "bca"]
            check(problems, qa_order(rows, names) == want, f"3: after moving c earlier the order should be b, c, a: {qa_order(rows, names)!r}")
            others = [r["nameEn"] for r in rows if r["nameEn"] not in names]
            check(problems, [r["nameEn"] for r in rows[:len(others)]] == others, "3: the tabs that existed keep their place before the QA tabs")

            shifts_strip = strip(page, ids)
            check(problems, qa_order(shifts_strip, names) == want, f"3: the Shifts strip should follow: {qa_order(shifts_strip, names)!r}")
            evidence["move"] = {"admin": qa_order(rows, names), "strip": qa_order(shifts_strip, names)}

        # ------------------------------------------------------------------------------------------ 4. hide / show
        with Section(problems, "4/hide-show"):
            target = tabs["c"]
            remember_tab(page, ids, target["id"])
            landed = strip(page, ids)
            check(problems, any(s["active"] and s["text"] == target["nameEn"] for s in landed),
                  f"4: before hiding, the person who chose {target['nameEn']!r} should land on it: {landed!r}")

            admin(page, ids)
            press(page, target["id"], "SetActive")                           # Hide
            check(problems, db.scalar("SELECT IsActive FROM ShiftTabs WHERE Id = ?", (target["id"],)) == 0, "4: Hide must clear IsActive")
            row = row_of(page.evaluate(ROWS_JS), target)
            check(problems, bool(row) and row["hidden"], f"4: the admin row of a hidden tab is greyed (tab-row--hidden): {row!r}")
            check(problems, bool(row) and (row["badge"] or "").strip() == HIDDEN_EN, f"4: the hidden badge should read {HIDDEN_EN!r}: {row and row['badge']!r}")
            pill = next((p for p in page.evaluate(PILLS_JS) if str(p["id"]) == str(target["id"])), None)
            check(problems, bool(pill) and pill["hidden"], f"4: the preview pill of a hidden tab is dimmed: {pill!r}")
            check(problems, bool(row) and (row["toggle"] or "").strip() == "Show", f"4: the toggle of a hidden tab should read 'Show': {row and row['toggle']!r}")

            after = strip(page, ids)
            check(problems, target["nameEn"] not in [s["text"] for s in after], f"4: a hidden tab must leave the strip: {after!r}")
            check(problems, any(s["active"] and s["text"] in ("All", "הכל") for s in after),
                  f"4: the person whose last tab was hidden must land on All: {after!r}")
            evidence["hide"] = {"strip": [s["text"] for s in after]}

            admin(page, ids)
            press(page, target["id"], "SetActive")                           # Show
            check(problems, db.scalar("SELECT IsActive FROM ShiftTabs WHERE Id = ?", (target["id"],)) == 1, "4: Show must set IsActive")
            back = strip(page, ids)
            check(problems, any(s["active"] and s["text"] == target["nameEn"] for s in back),
                  f"4: shown again, the person is back on {target['nameEn']!r}: {back!r}")

        # ------------------------------------------------------------------------------------------ 5. a multi-desk person (batch C2)
        with Section(problems, "5/second-desk"):
            if ctx.args.get("c2") not in ("1", "true", "yes"):
                notes.append("5: skipped - gap 5 (a multi-desk person on the second desk's tab in By Person) belongs to batch C2; run with --arg c2=1 on a build that has it")
            else:
                person = pick_second_desk_person(ids)
                if person is not None:
                    membership = {"id": person["MembershipId"], "created": False, "deletedAt": person["DeletedAt"]}
                else:
                    person, created_id = insert_second_desk_membership(ids, label)
                    if person is not None:
                        membership = {"id": created_id, "created": True, "deletedAt": None}
                if person is None:
                    notes.append("5: skipped - the snapshot has no active, non-group person of this calendar with a home desk and a second desk in the molecule")
                else:
                    uid2, home, second, name = person["UserId"], person["Home"], person["Second"], person["Name"]
                    third = db.scalar("SELECT Id FROM Companies WHERE MoleculeId = ? AND Id NOT IN (?, ?) ORDER BY Id LIMIT 1", (ids.mol, home, second))
                    start = week_without_assignments(uid2)
                    tab_d = insert_second_desk_tab(ids, label, second, ids.st_morning)
                    evidence["secondDesk"] = {"user": uid2, "home": home, "tabDesk": second, "thirdDesk": third, "week": start.isoformat(),
                                              "membership": membership, "tab": tab_d}

                    # NEGATIVE CONTROL: the membership soft-deleted, nothing else puts the person on the tab (home desk is not its desk, no assignment this week)
                    set_membership_deleted(membership["id"], True, label)
                    drawn, mine, active = by_person_rows(page, ids, start, tab_d["id"], uid2)
                    check(problems, active == tab_d["nameEn"], f"5: the tab {tab_d['nameEn']!r} should be the active pill: {active!r}")
                    check(problems, mine == 0, f"5: {name!r} (home desk {home}) must NOT be listed By Person on the tab of desk {second} while the membership is deleted: {mine} row(s) of {drawn}")

                    # the membership LIVE: the person is on the tab of the second desk, and still on All
                    set_membership_deleted(membership["id"], False, label)
                    drawn, mine, active = by_person_rows(page, ids, start, tab_d["id"], uid2)
                    check(problems, mine == 1, f"5: {name!r} (home desk {home}, live membership of desk {second}) should be listed By Person on the tab of desk {second}: {mine} row(s) of {drawn}")
                    drawn_all, mine_all, _ = by_person_rows(page, ids, start, 0, uid2)
                    check(problems, mine_all == 1, f"5: {name!r} should be listed on All (the control that the person is on the calendar's roster): {mine_all} row(s) of {drawn_all}")

                    # a tab whose only desk is a THIRD desk: neither the home desk nor the membership is one of its desks
                    if third is None:
                        notes.append("5: the molecule has no third desk: the check that a tab of another desk does not list the person was skipped")
                    else:
                        db.fixture_write("UPDATE ShiftTabCompanies SET CompanyId = ? WHERE ShiftTabId = ?", (third, tab_d["id"]), label=label)
                        drawn, mine, active = by_person_rows(page, ids, start, tab_d["id"], uid2)
                        check(problems, active == tab_d["nameEn"], f"5: the tab {tab_d['nameEn']!r} should be the active pill: {active!r}")
                        check(problems, mine == 0, f"5: {name!r} must NOT be listed on a tab whose only desk is the third desk {third}: {mine} row(s) of {drawn}")

        # ------------------------------------------------------------------------------------------ 6. the delete confirmation counts notes
        with Section(problems, "6/delete-notes"):
            admin(page, ids)
            with_notes = page.evaluate("async (id) => (await (await fetch('?handler=CheckTabUsage&tabId=' + id, {credentials: 'same-origin'})).json())", tabs["a"]["id"])
            check(problems, with_notes.get("ok") is True and DELETE_NOTES_EN in (with_notes.get("message") or ""),
                  f"6: the message of the tab with a Free Text should contain {DELETE_NOTES_EN!r}: {with_notes!r}")
            without = page.evaluate("async (id) => (await (await fetch('?handler=CheckTabUsage&tabId=' + id, {credentials: 'same-origin'})).json())", tabs["b"]["id"])
            check(problems, without.get("ok") is True and "calendar note(s)" not in (without.get("message") or ""),
                  f"6: a tab without notes keeps the unchanged message: {without!r}")
            page.click(f'.js-delete-tab[data-id="{tabs["a"]["id"]}"]')
            shown = page.locator("text=calendar note(s) written on this tab").first
            shown.wait_for(state="visible", timeout=10000)
            check(problems, shown.is_visible(), "6: the confirmation dialog shows the notes sentence")
            ui.shot(page, "p11c_delete_confirm")
            page.keyboard.press("Escape")                                    # cancel: the tab is kept (the cleanup removes it)
            evidence["deleteMessage"] = with_notes.get("message")

        # ------------------------------------------------------------------------------------------ 7. Hebrew
        with Section(problems, "7/hebrew"):
            set_culture(page.context, "he-IL")
            admin(page, ids)
            body = page.inner_text("body")
            check(problems, "דסקים" in body, "7: the Tabs page should say 'דסקים' (the desks column / checklist title)")
            for bad in ("הכול", "חברות", "חברה"):
                check(problems, bad not in body, f"7: the Tabs page must not say {bad!r}")
            pills = page.evaluate(PILLS_JS)
            check(problems, bool(pills) and pills[0]["text"] == "הכל", f"7: the preview strip's first pill should read 'הכל': {pills[:1]!r}")
            boxes = page.evaluate(CHECKLIST_JS)
            mine = next((b for b in boxes if b["value"] == str(area_type)), None)
            check(problems, mine is not None and mine["name"].endswith("— אזור"), f"7: the area-wide row should end in '— אזור': {mine!r}")
            always = [b for b in boxes if b["note"] is not None]
            check(problems, always and all(b["note"] == NOTE_HE for b in always), f"7: the always-on note should read {NOTE_HE!r}: {[b['note'] for b in always]!r}")
            rows = page.evaluate(ROWS_JS)
            hebrew_row = rows[0] if rows else None
            if hebrew_row and hebrew_row["earlier"]:
                # the move buttons are logical: "earlier" is the FIRST button and points the way the strip starts (right in RTL)
                check(problems, hebrew_row["earlier"]["glyph"] == "▶" and hebrew_row["later"]["glyph"] == "◀",
                      f"7: in RTL the earlier arrow points right and the later arrow left: {hebrew_row['earlier']!r} / {hebrew_row['later']!r}")
            ui.shot(page, "p11c_editor_he")
            ui.goto(page, f"/Calendar/Shifts?MoleculeId={ids.mol}&JobTypeId={ids.jt}")
            warning = page.evaluate("() => (window.AppLocalizer || {}).CalendarTab_OffTabWarning || null")
            check(problems, warning == OFF_TAB_HE, f"7: the off-tab warning should read {OFF_TAB_HE!r}: {warning!r}")
            all_pill = page.evaluate(STRIP_JS)
            check(problems, bool(all_pill) and all_pill[0]["text"] == "הכל", f"7: the Shifts strip's first pill should read 'הכל': {all_pill[:1]!r}")
    finally:
        # ------------------------------------------------------------------------------------------ cleanup (every fixture, then the neighbours)
        leftovers = {}
        try:
            if free_text is not None:
                db.fixture_write("DELETE FROM CalendarFreeTexts WHERE Id = ?", (free_text,), label=label)
            db.fixture_write("DELETE FROM CalendarFreeTexts WHERE Text LIKE ?", (label + "%",), label=label)
            db.fixture_write("DELETE FROM ShiftTabs WHERE NameEn LIKE ?", (label + "-%",), label=label)
            if area_type is not None:
                db.fixture_write("DELETE FROM ShiftTypes WHERE Id = ?", (area_type,), label=label)
            if membership is not None:
                if membership["created"]:
                    db.fixture_write("DELETE FROM CompanyMemberships WHERE Id = ?", (membership["id"],), label=label)
                else:                                                       # a real row the run soft-deleted and revived: back to what it was
                    db.fixture_write("UPDATE CompanyMemberships SET IsDeleted = 0, DeletedAt = ? WHERE Id = ?", (membership["deletedAt"], membership["id"]), label=label)
            # a move normalised the whole group to 0..n-1: put every pre-existing tab's SortOrder back
            for r in sort_before:
                db.fixture_write("UPDATE ShiftTabs SET SortOrder = ? WHERE Id = ?", (r["SortOrder"], r["Id"]), label=label)
            # the remembered-tab row: put it back (or remove the one this run created)
            if last_before:
                db.fixture_write("UPDATE UserShiftTabPreferences SET TabId = ? WHERE Id = ?", (last_before[0]["TabId"], last_before[0]["Id"]), label=label)
            else:
                db.fixture_write("DELETE FROM UserShiftTabPreferences WHERE UserId = ? AND MoleculeId = ? AND JobTypeId = ?", (uid, ids.mol, ids.jt), label=label)
            leftovers = {
                "tabs": db.count("ShiftTabs", "NameEn LIKE ?", (label + "-%",)),
                "areaType": db.count("ShiftTypes", "Key = ?", (f"{label}-AREA",)),
                "freeTexts": db.count("CalendarFreeTexts", "Text LIKE ?", (label + "%",)),
            }
            if membership is not None:
                leftovers["membership"] = (db.count("CompanyMemberships", "Id = ?", (membership["id"],)) if membership["created"]
                                           else db.count("CompanyMemberships", "Id = ? AND IsDeleted = 1", (membership["id"],)))
        except Exception as ex:  # noqa: BLE001 - reported as a failed cleanup below, never swallowed
            leftovers = {"cleanupRaised": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"}
        try:
            restored = restore_preferred_language(page, uid, pref_before or "en-US")
            check(problems, restored == (pref_before or "en-US"), f"cleanup: the stored preferred language is {restored!r}, expected {(pref_before or 'en-US')!r}")
        except Exception as ex:  # noqa: BLE001
            notes.append(f"could not restore the preferred language: {type(ex).__name__}")
        evidence["cleanup"] = leftovers

    sort_after = {r["Id"]: r["SortOrder"] for r in db.q("SELECT Id, SortOrder FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt))}
    check(problems, all(sort_after.get(r["Id"]) == r["SortOrder"] for r in sort_before), f"cleanup: the pre-existing tabs' SortOrder was not restored: {sort_after!r}")
    if any(v for v in evidence["cleanup"].values()):
        problems.append(f"cleanup left fixtures behind: {evidence['cleanup']!r}")
    if page_errors:
        problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
    evidence["notes"], evidence["problems"] = notes, problems
    ctx.save("evidence", evidence)
    ctx.notes.extend(notes)
    assert not problems, f"{len(problems)} problem(s):\n  - " + "\n  - ".join(problems)
    return {"adminActor": admin_actor, "tabs": len(tabs), "notes": len(notes)}
