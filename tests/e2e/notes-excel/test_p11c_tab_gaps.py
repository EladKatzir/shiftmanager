"""Plan 11, batches C1 + C2 (section 5.6 "test_p11c_tab_gaps.py"): the Calendar Tabs editor gaps, in a real browser.

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane 4 --only "test_p11c_tab_gaps*" --arg c2=1``.  Lanes 2-5 only, never lane 1, never the live :5000
database.  (First run by the controller's e2e verifier on lane 4 at ``baf32d6``; the selectors, the SQL fixtures and the row counting were fixed then.)

It writes ``QA-`` fixtures into the isolated DB only (labelled ``db.fixture_write``; every one is removed again, the tabs' neighbours get their
``SortOrder`` AND ``IsActive`` back because a move normalises the whole group to 0..n-1 and section 9 hides the snapshot's own tabs):  QA tabs of the
Oren / Alhut calendar, one area-wide shift type of a SIBLING molecule of the same area, three same-named types (the molecule's own, a desk's, an
area-wide one), Free Texts and Cell Notes on a tab (one emptied Free Text and one soft-deleted Cell Note, which must not be counted).

Sections (a failing or crashing section is RECORDED as a problem and the run continues, so one run lists everything that is wrong):
  1 area-wide row     the sibling molecule's area-wide shift is listed in the editor as "name - Area", ticking it and saving stores it on the tab
                      (ShiftTabShiftType row), and the tab's chips name it the same way
  2 always-on rows    HOME / OFFLINE / shared rows are rendered disabled with the "Always shown on every tab" note; an ordinary row is not
  3 move              the earlier / later buttons change the order on the admin list AND on the Shifts strip; the first row's earlier button and the
                      last row's later button are disabled
  4 hide / show       Hide: the tab leaves the Shifts strip, the admin row is greyed with the "Hidden" badge and the preview pill is dimmed; the person
                      whose last tab it was lands on All; Show brings it back and the person is on it again.  The hidden look (dashed outline, the muted
                      token as text colour, no opacity, contrast >= 4.5) is read from computed styles in the LIGHT and the DARK theme, with the CSS rules
                      that decide the colour recorded when the muted token does not show
  5 second desk       gap 5 belongs to batch C2: a person whose HOME desk is one of the molecule's desks and who holds a LIVE membership of ANOTHER desk of
                      the same molecule appears on the By Person roster of a tab whose only desk is that second desk, the By Shift picker groups them with
                      the tab (``data-in-tab="1"``), and the anchor validator accepts a Cell Note on their day at that tab's level (POST Annotations/Note,
                      kind person).  Runs only with ``--arg c2=1`` (the controller passes it on a build that contains C2); without it a note says so.
                      The person is an active, non-group person of the calendar's job type; a snapshot without one gets a labelled membership for an
                      ordinary person.  The week is one in which the person has NO assignment within the validator's +-30 days (so no cross-over row can
                      put them on the tab: HOME / OFFLINE / shared rows count).  NEGATIVE CONTROL first: with the membership deleted the row is absent,
                      the picker flag is 0 and the note is refused, while a person of the tab's HOME desk is on all three (the controls that the
                      probes can say yes); live: present on the tab and on All, flag 1, note accepted; a tab of a third desk: absent, 0, refused
  6 delete message    the delete confirmation of the tab with 1 Free Text + 1 live Cell Note (and an emptied Free Text and a soft-deleted Cell Note that
                      must not count) says "2 calendar note(s) written on this tab stay, read-only, on the All view." (read from the CheckTabUsage answer
                      and seen in the confirmation dialog); a tab without notes gets the unchanged message
  7 Hebrew            he-IL: the Tabs page says "דסקים" and the preview strip "הכל" (never "הכול" / "חברות"), the off-tab warning of the localization
                      script reads "משתמש זה אינו מהדסקים של לשונית זו.", the area-wide row ends in "אזור"; in RTL the earlier arrow points right, is drawn
                      right of the later one and both carry the non-directional Hebrew names; a REAL move in each direction (the later button posts
                      delta=1, the earlier button delta=-1: the Hebrew culture writes its minus sign as LRM + hyphen) and the Hebrew Shifts strip follows
                      the stored order, starting at the right edge
  8 gap 9             same-named custom types: "name", "name - {desk}", "name - Area" in the checklist (EN, and HE with "אזור") and on the tab's chips
  9 coverage          the coverage warning lists the ordinary rows no visible tab covers and never an always-on row; the Hebrew warning says "הכל";
                      with no visible tab there is no warning

Evidence: screenshots of the editor (LTR and RTL), the hidden look in both themes, the coverage warning, the delete confirmation, and ``evidence.json``.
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
DELETE_NOTES_EN = "{} calendar note(s) written on this tab stay, read-only, on the All view."
OFF_TAB_HE = "משתמש זה אינו מהדסקים של לשונית זו."

ADMIN = "/Admin/Organization/Tabs"
# (name, the data-theme attribute or None = no attribute at all, the emulated prefers-color-scheme): a page is dark by the person's explicit choice,
# or - with no choice - by the system.  "light-over-system-dark" is the control that an explicit light choice beats a dark system.
THEME_MODES = (("light", "light", "light"), ("dark", "dark", "light"), ("system-dark", None, "dark"),
               ("system-light", None, "light"), ("light-over-system-dark", "light", "dark"))
DARK_MODES = ("dark", "system-dark")
DARK_MUTED = "rgb(148, 163, 184)"    # the dark theme's --text-muted
OK_WRITE = (200, 201)                # the Note endpoint answers 201 Created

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
           earlier: move[0] ? { disabled: move[0].disabled, label: move[0].getAttribute('aria-label'), glyph: move[0].textContent.trim(), x: move[0].getBoundingClientRect().x } : null,
           later: move[1] ? { disabled: move[1].disabled, label: move[1].getAttribute('aria-label'), glyph: move[1].textContent.trim(), x: move[1].getBoundingClientRect().x } : null,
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
  href: a.getAttribute('href'), x: a.getBoundingClientRect().x, top: a.getBoundingClientRect().top }))"""

# The admin page's checkbox label of one desk (the text the desk suffix of gap 9 must repeat).
DESK_LABEL_JS = r"""(id) => { const i = document.querySelector('#tabForm input.js-company-chk[value="' + id + '"]');
  return i ? i.closest('label').textContent.replace(/\s+/g, ' ').trim() : null; }"""

# POST one row's Move form with a chosen ``delta`` text and report the status the app answered (used on the FIRST row, where "earlier" is a no-op).
POST_MOVE_JS = r"""async ([tabId, delta]) => {
  const form = document.querySelector('tr:has(.js-edit-tab[data-id="' + tabId + '"]) form[action*="handler=Move"]');
  const fd = new FormData(form); fd.set('delta', delta);
  const r = await fetch(form.getAttribute('action'), {method: 'POST', body: new URLSearchParams(fd), credentials: 'same-origin', redirect: 'follow'});
  return r.status;
}"""

# The coverage warning (the one alert that talks about shift types in no tab; the host's disk-space alerts are alerts too).
COVERAGE_JS = r"""() => (Array.from(document.querySelectorAll('.alert-warning')).map(a => a.textContent.replace(/\s+/g, ' ').trim())
  .find(t => /are in no tab|אינם באף לשונית/.test(t))) || null"""

# Theme switch for the look checks: no transitions (a computed colour read mid-transition is a lie), two frames to settle; returns the old value.
SET_THEME_JS = r"""async (theme) => {
  if (!document.getElementById('p11c-no-transition')) {
    const s = document.createElement('style'); s.id = 'p11c-no-transition'; s.textContent = '*,*::before,*::after{transition:none !important}';
    document.head.appendChild(s);
  }
  const root = document.documentElement, was = root.getAttribute('data-theme');
  if (theme === null) root.removeAttribute('data-theme'); else root.setAttribute('data-theme', theme);
  await new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
  return was;
}"""

# The look of a HIDDEN tab on the Tabs admin page: the dimmed preview pill, its "Hidden" note, the row's badge and the row's text.
# `muted` = what var(--text-muted) resolves to in the current theme; ratio = WCAG contrast of the text against the first opaque background.
LOOK_JS = r"""() => {
  const rgb = (c) => { const m = /rgba?\(([^)]+)\)/.exec(c || ''); if (!m) return null;
    const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number); return { r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1 }; };
  const lum = (c) => { const f = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
    return 0.2126 * f(c.r) + 0.7152 * f(c.g) + 0.0722 * f(c.b); };
  const bgOf = (el) => { for (let e = el; e; e = e.parentElement) { const c = rgb(getComputedStyle(e).backgroundColor); if (c && c.a > 0.99) return c; }
    return { r: 255, g: 255, b: 255, a: 1 }; };
  const ratio = (a, b) => { const l1 = lum(a), l2 = lum(b); return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05); };
  const probe = document.createElement('span'); probe.style.color = 'var(--text-muted)'; document.body.appendChild(probe);
  const muted = getComputedStyle(probe).color; probe.remove();
  // every CSS rule that matches the element and declares a colour (evidence for WHICH rule wins when the muted token does not show)
  const colorRules = (el) => { const out = [];
    const walk = (list, sheet) => { for (const r of list) {
      if (r.styleSheet) { walk(r.styleSheet.cssRules, (r.href || sheet).split('/').slice(-2).join('/')); continue; }
      if (r.cssRules && !r.selectorText) { walk(r.cssRules, sheet); continue; }
      if (!r.selectorText || !r.style || !r.style.color) continue;
      try { if (el.matches(r.selectorText)) out.push({ sheet, selector: r.selectorText.slice(0, 140), color: r.style.color, important: r.style.getPropertyPriority('color') }); } catch (e) { /* unmatchable selector */ }
    } };
    for (const sh of document.styleSheets) { let rules; try { rules = sh.cssRules; } catch (e) { continue; } walk(rules, (sh.href || 'inline').split('/').slice(-2).join('/')); }
    return out.slice(-8); };
  const one = (sel) => { const el = document.querySelector(sel); if (!el) return null; const cs = getComputedStyle(el);
    const fg = rgb(cs.color), bg = bgOf(el);
    const o = { color: cs.color, borderStyle: cs.borderTopStyle, borderWidth: cs.borderTopWidth, background: cs.backgroundColor, opacity: cs.opacity,
             muted: cs.color === muted, ratio: fg ? Math.round(ratio(fg, bg) * 100) / 100 : null };
    if (!o.muted) o.colorRules = colorRules(el);
    return o; };
  return { theme: document.documentElement.getAttribute('data-theme'), muted,
           pill: one('#tabsPreviewStrip .cal-tab--hidden'), pillNote: one('#tabsPreviewStrip .cal-tab--hidden .cal-tab__hidden-note'),
           badge: one('tr.tab-row--hidden .tab-chip--hidden'), rowText: one('tr.tab-row--hidden td'),
           normalPill: one('#tabsPreviewStrip .cal-tab[data-preview-tab-id]:not(.cal-tab--hidden)') };
}"""


# The hidden row's text while the pointer is on it: the table's hover rule paints the row --surface-soft, a darker ground than the idle row's.
HOVER_JS = r"""() => {
  const rgb = (c) => { const m = /rgba?\(([^)]+)\)/.exec(c || ''); if (!m) return null;
    const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number); return { r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1 }; };
  const lum = (c) => { const f = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
    return 0.2126 * f(c.r) + 0.7152 * f(c.g) + 0.0722 * f(c.b); };
  const td = document.querySelector('tr.tab-row--hidden td'); if (!td) return null;
  let bg = { r: 255, g: 255, b: 255, a: 1 }, from = null;
  for (let e = td; e; e = e.parentElement) { const c = rgb(getComputedStyle(e).backgroundColor); if (c && c.a > 0.99) { bg = c; from = e.tagName + (e.className ? '.' + String(e.className).split(' ')[0] : ''); break; } }
  const fg = rgb(getComputedStyle(td).color), l1 = lum(fg), l2 = lum(bg);
  return { hovered: td.closest('tr').matches(':hover'), color: getComputedStyle(td).color, background: 'rgb(' + bg.r + ', ' + bg.g + ', ' + bg.b + ')', backgroundFrom: from,
           ratio: Math.round(((Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05)) * 100) / 100 };
}"""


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


def insert_extra_tab(ids, label, key):
    """One more QA tab at the end of the calendar's strip (a visible one, no desk, no shift type) -> {id, nameEn, nameHe}."""
    top = db.scalar("SELECT COALESCE(MAX(SortOrder), 0) FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt)) or 0
    en, he = f"{label}-{key}", f"{label}-{key}-he"
    _, rid = db.fixture_write(
        "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) "
        "VALUES (?, ?, ?, ?, 1, NULL, ?, 1, ?)", (ids.mol, ids.jt, en, he, top + 1, _fresh_created_at()), label=label)
    return {"id": rid, "nameEn": en, "nameHe": he}


def insert_area_type(ids, sibling, label):
    """An area-wide shift type CREATED in a sibling molecule of the same area, of the calendar's job type (so it is a row of the calendar)."""
    _, rid = db.fixture_write(
        "INSERT INTO ShiftTypes (Key, Scope, AreaId, MoleculeId, JobTypeId, Start, End, CountsTowardHourLimits, IsBlocking, RequiresOfficerRank, NameEn) "
        "VALUES (?, 2, ?, ?, ?, '09:00', '17:00', 0, 0, 0, ?)", (f"{label}-AREA", ids.area, sibling, ids.jt, f"{label}-area-type"), label=label)
    return rid


def insert_free_text(ids, tab_id, label, day_offset=1, text=None):
    """One Free Text on the tab's level (rows written the way the unit tests write them; enum values are the stored integers).  ``text`` None =
    a live one (``<label> note``); ``""`` = the emptied row an author leaves behind when they clear the text (nothing a person wrote)."""
    scope = f"shifts:{ids.mol}:{ids.jt}:tab{tab_id}"
    calendar = f"shifts:{ids.mol}:{ids.jt}"
    day = db.scalar("SELECT date('now', ?)", (f"+{day_offset} day",))
    now = db.scalar("SELECT strftime('%Y-%m-%d %H:%M:%f0000', 'now')")
    _, rid = db.fixture_write(
        "INSERT INTO CalendarFreeTexts (ScopeKey, CalendarKey, TabId, CalendarKind, MoleculeId, JobTypeId, AnchorKind, Date, TargetId, Text, Version, CreatedAt, UpdatedAt) "
        f"VALUES (?, ?, ?, 1, ?, ?, 1, ?, 0, ?, 1, ?, ?) /* {label} */",
        (scope, calendar, tab_id, ids.mol, ids.jt, day, f"{label} note" if text is None else text, now, now), label=label)
    return rid


def insert_cell_note(ids, tab_id, label, day_offset, deleted=False):
    """One Cell Note on the tab's date header (anchor DateHeader = 1); ``deleted`` = soft-deleted by its author (DeletedAt + DeletionKind 1)."""
    scope = f"shifts:{ids.mol}:{ids.jt}:tab{tab_id}"
    calendar = f"shifts:{ids.mol}:{ids.jt}"
    day = db.scalar("SELECT date('now', ?)", (f"+{day_offset} day",))
    now = db.scalar("SELECT strftime('%Y-%m-%d %H:%M:%f0000', 'now')")
    _, rid = db.fixture_write(
        "INSERT INTO CalendarCellNotes (ScopeKey, CalendarKey, TabId, CalendarKind, MoleculeId, JobTypeId, AnchorKind, Date, TargetId, Text, Version, "
        "CreatedAt, UpdatedAt, DeletedAt, DeletionKind) VALUES (?, ?, ?, 1, ?, ?, 1, ?, 0, ?, 1, ?, ?, ?, ?)",
        (scope, calendar, tab_id, ids.mol, ids.jt, day, f"{label} cell note{' (deleted)' if deleted else ''}", now, now,
         now if deleted else None, 1 if deleted else None), label=label)
    return rid


def insert_twin_types(ids, sibling, desk, label):
    """Gap 9: three rows of the calendar with the SAME name - the molecule's own, a desk's own (``desk``) and an area-wide one created in the
    sibling molecule -> (name, {mol, desk, area: id}).  Deleted by their Key (``<label>-TWIN-*``)."""
    name = f"{label}-twin"
    kinds = {"mol": (1, None, ids.mol, None), "desk": (0, None, ids.mol, desk), "area": (2, ids.area, sibling, None)}
    out = {}
    for kind, (scope, area, mol, company) in kinds.items():
        _, rid = db.fixture_write(
            "INSERT INTO ShiftTypes (Key, Scope, AreaId, MoleculeId, CompanyId, JobTypeId, Start, End, CountsTowardHourLimits, IsBlocking, RequiresOfficerRank, NameEn) "
            "VALUES (?, ?, ?, ?, ?, ?, '10:00', '18:00', 0, 0, 0, ?)", (f"{label}-TWIN-{kind.upper()}", scope, area, mol, company, ids.jt, name), label=label)
        out[kind] = rid
    return name, out


def insert_coverage_tab(ids, label, shift_type):
    """A QA tab that ticks ONE shift type and no desk (so, with every other tab hidden, the editor's coverage warning has something to say)."""
    top = db.scalar("SELECT COALESCE(MAX(SortOrder), 0) FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt)) or 0
    en = f"{label}-e"
    _, tab_id = db.fixture_write(
        "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) "
        "VALUES (?, ?, ?, ?, 0, NULL, ?, 1, ?)", (ids.mol, ids.jt, en, f"{en}-he", top + 1, _fresh_created_at()), label=label)
    db.fixture_write(f"INSERT INTO ShiftTabShiftTypes (ShiftTabId, ShiftTypeId) VALUES (?, ?) /* {label} */", (tab_id, shift_type), label=label)
    return {"id": tab_id, "nameEn": en}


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


CROSS_OVER_WINDOW_DAYS = 30        # CalendarAnchorValidator.CrossOverWindowDays: the validator looks this far around the date for a cross-over row


def week_without_assignments(user_id, margin_days=0):
    """The first Sunday on/after ``common.future_week_start()`` whose seven days, widened by ``margin_days`` on both sides, hold NO assignment of
    ``user_id`` on any shift type: no cross-over row (an assignment on a type the tab shows - HOME / OFFLINE / shared rows included) can put the person
    on a tab by itself.  The page looks at the week, the anchor validator at +-``CROSS_OVER_WINDOW_DAYS`` around the date: pass the window for a note."""
    day = common.future_week_start()
    for _ in range(80):
        n = db.scalar(
            "SELECT COUNT(*) FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId "
            "WHERE sa.UserId = ? AND substr(si.WorkDate, 1, 10) >= ? AND substr(si.WorkDate, 1, 10) <= ?",
            (user_id, (day - datetime.timedelta(days=margin_days)).isoformat(), (day + datetime.timedelta(days=6 + margin_days)).isoformat()))
        if not n:
            return day
        day += datetime.timedelta(days=7)
    raise RuntimeError(f"no week within 80 weeks of {common.future_week_start()} without an assignment of user {user_id}")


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
    """Open By Person (a week from ``start``) on ``tab_id`` (0 = All) -> (rows drawn, rows of ``user_id``, the active pill's text).  A person's ROW is
    the ``tr`` (its seven day cells carry the same ``data-row-id``), so only ``tbody tr`` counts."""
    ui.goto(page, f"/Calendar/Shifts?MoleculeId={ids.mol}&JobTypeId={ids.jt}&Mode=user&ViewMode=week&Start={start.isoformat()}&Tab={tab_id}")
    drawn = page.locator('tbody tr[data-row-id^="user-"]').count()
    mine = page.locator(f'tbody tr[data-row-id="user-{user_id}"]').count()
    active = next((s["text"] for s in page.evaluate(STRIP_JS) if s["active"]), None)
    return drawn, mine, active


def picker_flags(page, ids, tab_id, user_ids):
    """Open By Shift on ``tab_id``: the ``data-in-tab`` of each person's option in the hidden assignee picker ("1" = in the tab's group, "0" = not,
    None = the person is not offered at all).  The flag is only computed when the tab prioritises its desks (``TabPrioritizeActive``)."""
    ui.goto(page, f"/Calendar/Shifts?MoleculeId={ids.mol}&JobTypeId={ids.jt}&Mode=shift&ViewMode=week&Tab={tab_id}")
    return page.evaluate(
        """(uids) => Object.fromEntries(uids.map(u => { const o = document.querySelector('#assigneeSelect-shifts option[value="' + u + '"]');
                                                       return [String(u), o ? o.dataset.inTab : null]; }))""", list(user_ids))


def person_note(page, ids, tab_id, user_id, day, text):
    """The anchor validator through the real endpoint: a Cell Note on the person's day, at the tab's level -> brief answer (status + json).
    Called from the Shifts page the caller is on (the reload rule)."""
    return scn.brief(ui.api_post(page, "/Api/Calendar/Annotations/Note",
                                 {"scope": f"shifts:{ids.mol}:{ids.jt}:tab{tab_id}", "kind": "person", "date": day.isoformat(), "target": user_id, "text": text}))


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
    """Click one of a row's POST buttons and wait for the redirect back to the list -> the HTTP status of the page the click ended on
    (200 after the redirect back to the list; the handler's own 400 / 403 / 404 when it refused)."""
    sel = f'tr:has(.js-edit-tab[data-id="{tab_id}"]) form[action*="handler={handler}"] '
    sel += f'button[value="{value}"]' if value is not None else "button"
    with page.expect_navigation(wait_until="domcontentloaded") as nav:
        page.click(sel)
    page.wait_for_load_state("networkidle")
    return nav.value.status if nav.value is not None else None


def db_order(label, ids):
    """The QA tabs of the calendar in the order the database stores (SortOrder, then Id): the order the strip must show."""
    return [r["NameEn"] for r in db.q("SELECT NameEn FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ? AND NameEn LIKE ? ORDER BY SortOrder, Id",
                                      (ids.mol, ids.jt, label + "-%"))]


# ---- the run -------------------------------------------------------------------------------------------------------------
def check_twins(problems, boxes, twins, desk_label, area_word, where):
    """Gap 9 on a rendered checklist: the molecule's own row keeps its plain name, the desk's own row carries the desk, the area-wide row of
    another molecule carries the word Area.  -> the three names read."""
    by_id = {b["value"]: b["name"] for b in boxes}
    got = {k: by_id.get(str(v)) for k, v in twins.items()}
    base = got["mol"]
    check(problems, base is not None and "-twin" in base, f"{where}: the molecule's own row is not listed (or lost its name): {got!r}")
    if base:
        want_desk, want_area = f"{base} — {desk_label}", f"{base} — {area_word}"
        check(problems, got["desk"] == want_desk, f"{where}: the desk's own row should read {want_desk!r}: {got['desk']!r}")
        check(problems, got["area"] == want_area, f"{where}: the area-wide row of another molecule should read {want_area!r}: {got['area']!r}")
        check(problems, len(set(got.values())) == 3, f"{where}: the three same-named rows must be told apart: {got!r}")
    return got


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
    sort_before = db.q("SELECT Id, SortOrder, IsActive FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt))
    last_before = db.q("SELECT Id, TabId FROM UserShiftTabPreferences WHERE UserId = ? AND MoleculeId = ? AND JobTypeId = ?", (uid, ids.mol, ids.jt))
    evidence.update({"adminActor": admin_actor, "sibling": sibling, "sortBefore": sort_before, "lastTabBefore": last_before, "preferredLanguage": pref_before})

    tabs, area_type, free_text = {}, None, None
    qa_tab_ids = []                                                          # every QA tab (their notes are removed by scope before the tabs)
    membership = None                                                        # section 5's membership row: {id, created, deletedAt}
    try:
        tabs = insert_tabs(ids, label)
        qa_tab_ids.extend(t["id"] for t in tabs.values())
        area_type = insert_area_type(ids, sibling, label)
        free_text = insert_free_text(ids, tabs["a"]["id"], label)
        # gap 7's count: tab a holds 1 Free Text with text + 1 live Cell Note = 2; an EMPTIED Free Text and a soft-deleted Cell Note are nothing a person wrote
        insert_free_text(ids, tabs["a"]["id"], label, day_offset=2, text="")
        insert_cell_note(ids, tabs["a"]["id"], label, day_offset=1)
        insert_cell_note(ids, tabs["a"]["id"], label, day_offset=2, deleted=True)
        desk = ids.desk                                                      # Tzafona: a desk of the Oren molecule
        twin_name, twins = insert_twin_types(ids, sibling, desk, label)
        evidence.update({"tabs": tabs, "areaType": area_type, "freeText": free_text, "twins": twins})
        names = {t["nameEn"] for t in tabs.values()}
        names_he = {t["nameHe"] for t in tabs.values()}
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

            # the muted, dashed look in every way a page is dark or light: the explicit data-theme choice, AND no choice at all with the system
            # preference (prefers-color-scheme) deciding; computed styles, no opacity on text: the muted token on the page's own background
            looks = {}
            orig_attr = page.evaluate("() => document.documentElement.getAttribute('data-theme')")
            try:
                for mode, attr, scheme in THEME_MODES:
                    page.emulate_media(color_scheme=scheme)
                    page.wait_for_timeout(400)                               # site.js re-sets data-theme when the system scheme CHANGES: let that settle, THEN set / clear the attribute
                    was = page.evaluate(SET_THEME_JS, attr)
                    looks[mode] = page.evaluate(LOOK_JS)
                    looks[mode].update({"attribute": attr, "systemScheme": scheme, "systemDarkSeen": page.evaluate("() => matchMedia('(prefers-color-scheme: dark)').matches")})
                    if mode in ("light", "dark"):                            # the pointer on the hidden row: measured and reported, not a pass / fail line
                        page.hover("tr.tab-row--hidden td")
                        looks[mode]["rowHover"] = page.evaluate(HOVER_JS)
                        page.mouse.move(2, 2)
                        notes.append(f"4: hidden row text under the pointer, {mode}: {looks[mode]['rowHover']!r}")
                    ui.shot(page, f"p11c_hidden_{mode}")
                    page.locator("#tabsPreviewStrip").screenshot(path=os.path.join(common.evid_dir(), f"p11c_hidden_strip_{mode}.png"))
                    page.evaluate(SET_THEME_JS, was)
                    lk, dark = looks[mode], mode in DARK_MODES
                    where = f"4/{mode}"
                    check(problems, lk["theme"] == attr, f"{where}: the page should be read with data-theme {attr!r} (nothing re-set it): {lk['theme']!r}")
                    check(problems, lk["systemDarkSeen"] == (scheme == "dark"), f"{where}: the emulated system scheme should be {scheme!r} (matchMedia dark = {lk['systemDarkSeen']!r})")
                    check(problems, (lk["muted"] == DARK_MUTED) == dark,
                          f"{where}: the muted token should be {'the dark' if dark else 'the light'} one ({DARK_MUTED!r} is the dark value): {lk['muted']!r}")
                    check(problems, bool(lk["pill"]) and lk["pill"]["borderStyle"] == "dashed", f"{where}: the hidden preview pill's border should be dashed: {lk['pill']!r}")
                    check(problems, bool(lk["pill"]) and lk["pill"]["muted"], f"{where}: the hidden preview pill's text should be the muted token {lk['muted']!r}: {lk['pill']!r}")
                    check(problems, bool(lk["normalPill"]) and lk["normalPill"]["borderStyle"] != "dashed",
                          f"{where}: a visible pill must NOT be dashed (the control that dashed means hidden): {lk['normalPill']!r}")
                    check(problems, bool(lk["badge"]) and lk["badge"]["borderStyle"] == "dashed", f"{where}: the row's Hidden badge should be dashed: {lk['badge']!r}")
                    check(problems, bool(lk["badge"]) and lk["badge"]["muted"], f"{where}: the Hidden badge's text should be the muted token: {lk['badge']!r}")
                    check(problems, bool(lk["rowText"]) and lk["rowText"]["muted"], f"{where}: the hidden row's text should be the muted token: {lk['rowText']!r}")
                    if dark:                                                 # the literal value the controller asked for, not only "equals the token"
                        for part in ("pill", "pillNote", "badge", "rowText"):
                            one = lk[part]
                            check(problems, bool(one) and one["color"] == DARK_MUTED, f"{where}: the {part} text colour should be {DARK_MUTED!r}: {one!r}")
                    for part in ("pill", "pillNote", "badge", "rowText"):
                        one = lk[part]
                        check(problems, bool(one) and one["opacity"] == "1", f"{where}: {part} must not use opacity to look muted (contrast rule): {one!r}")
                        check(problems, bool(one) and one["ratio"] is not None and one["ratio"] >= 4.5, f"{where}: {part} text contrast should be >= 4.5: {one!r}")
            finally:
                page.emulate_media(color_scheme="light")                     # the context's own default
                page.evaluate(SET_THEME_JS, orig_attr)
            evidence["hiddenLook"] = looks
            notes.append("4: measured contrast (text vs first opaque background) per look - " + "; ".join(
                f"{m}: " + ", ".join(f"{part} {looks[m][part]['ratio']}" for part in ("pill", "pillNote", "badge", "rowText") if looks[m][part])
                for m, _, _ in THEME_MODES))
            check(problems, looks["light"]["muted"] != looks["dark"]["muted"], "4: the muted token should differ between the themes (else the theme switch did not take effect)")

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
                    # a week no assignment of the person comes near (the page looks at the week, the validator +-30 days around the date), so only
                    # the desk rule can put them on the tab
                    start = week_without_assignments(uid2, CROSS_OVER_WINDOW_DAYS)
                    note_day = start + datetime.timedelta(days=3)
                    tab_d = insert_second_desk_tab(ids, label, second, ids.st_morning)
                    qa_tab_ids.append(tab_d["id"])
                    # the control: someone whose HOME desk is the tab's desk is on the tab by the oldest rule (roster, picker and validator all say yes)
                    control = db.scalar(
                        "SELECT u.Id FROM Users u WHERE u.CompanyId = ? AND u.IsActive = 1 AND u.AccountType <> 2 AND u.JobTypeId = ? AND u.Id <> ? ORDER BY u.Id LIMIT 1",
                        (second, ids.jt, uid2))
                    evidence["secondDesk"] = {"user": uid2, "home": home, "tabDesk": second, "thirdDesk": third, "week": start.isoformat(), "noteDay": note_day.isoformat(),
                                              "control": control, "membership": membership, "tab": tab_d, "states": {}}

                    def surfaces(state):
                        """The three surfaces of the rule on the tab: the By Person roster, the picker's data-in-tab, the anchor validator (a Cell Note)."""
                        drawn, mine, active = by_person_rows(page, ids, start, tab_d["id"], uid2)
                        check(problems, active == tab_d["nameEn"], f"5/{state}: the tab {tab_d['nameEn']!r} should be the active pill: {active!r}")
                        flags = picker_flags(page, ids, tab_d["id"], [uid2] + ([control] if control else []))
                        note = person_note(page, ids, tab_d["id"], uid2, note_day, f"{label} validator {state}")
                        ctl_note = person_note(page, ids, tab_d["id"], control, note_day, f"{label} validator control {state}") if control else None
                        evidence["secondDesk"]["states"][state] = {"rowsDrawn": drawn, "rows": mine, "pickerFlags": flags, "note": note,
                                                                   "controlNote": ctl_note}
                        return mine, flags, note, ctl_note

                    # NEGATIVE CONTROL: the membership soft-deleted, nothing else puts the person on the tab (home desk is not its desk, no assignment near)
                    set_membership_deleted(membership["id"], True, label)
                    mine, flags, note, ctl_note = surfaces("negative")
                    check(problems, mine == 0, f"5/negative: {name!r} (home desk {home}) must NOT be listed By Person on the tab of desk {second} while the membership is deleted: {mine} row(s)")
                    check(problems, flags.get(str(uid2)) == "0", f"5/negative: the picker must not group {name!r} with the tab's desk while the membership is deleted (data-in-tab {flags.get(str(uid2))!r})")
                    check(problems, note["status"] >= 400, f"5/negative: the validator must refuse a Cell Note on {name!r}'s day at the tab of desk {second} while the membership is deleted: {note!r}")
                    if control:
                        check(problems, flags.get(str(control)) == "1", f"5/negative: the control person {control} (home desk {second}) should be grouped with the tab (data-in-tab {flags.get(str(control))!r}): the picker flag works")
                        check(problems, ctl_note["status"] in OK_WRITE, f"5/negative: the control person's Cell Note on the same tab/day must be accepted (else the refusal above proves nothing): {ctl_note!r}")
                    else:
                        notes.append(f"5: no other active person of the calendar has desk {second} as HOME desk: the picker / validator control was skipped")

                    # the membership LIVE: the person is on the tab of the second desk (all three surfaces), and still on All
                    set_membership_deleted(membership["id"], False, label)
                    mine, flags, note, ctl_note = surfaces("live")
                    check(problems, mine == 1, f"5/live: {name!r} (home desk {home}, live membership of desk {second}) should be listed By Person on the tab of desk {second}: {mine} row(s)")
                    check(problems, flags.get(str(uid2)) == "1", f"5/live: the picker should group {name!r} with the tab's desk (data-in-tab {flags.get(str(uid2))!r})")
                    check(problems, note["status"] in OK_WRITE, f"5/live: the validator should accept a Cell Note on {name!r}'s day at the tab of desk {second}: {note!r}")
                    drawn_all, mine_all, _ = by_person_rows(page, ids, start, 0, uid2)
                    check(problems, mine_all == 1, f"5/live: {name!r} should be listed on All (the control that the person is on the calendar's roster): {mine_all} row(s) of {drawn_all}")

                    # a tab whose only desk is a THIRD desk: neither the home desk nor the membership is one of its desks
                    if third is None:
                        notes.append("5: the molecule has no third desk: the check that a tab of another desk does not list the person was skipped")
                    else:
                        db.fixture_write("UPDATE ShiftTabCompanies SET CompanyId = ? WHERE ShiftTabId = ?", (third, tab_d["id"]), label=label)
                        mine, flags, note, ctl_note = surfaces("third-desk")
                        check(problems, mine == 0, f"5/third: {name!r} must NOT be listed on a tab whose only desk is the third desk {third}: {mine} row(s)")
                        check(problems, flags.get(str(uid2)) == "0", f"5/third: the picker must not group {name!r} with a tab whose only desk is {third} (data-in-tab {flags.get(str(uid2))!r})")
                        check(problems, note["status"] >= 400, f"5/third: the validator must refuse a Cell Note on {name!r}'s day at a tab whose only desk is {third}: {note!r}")

        # ------------------------------------------------------------------------------------------ 6. the delete confirmation counts notes
        with Section(problems, "6/delete-notes"):
            admin(page, ids)
            counted = 2                                                      # 1 Free Text with text + 1 live Cell Note; the emptied Free Text and the deleted Cell Note do not count
            expect = DELETE_NOTES_EN.format(counted)
            with_notes = page.evaluate("async (id) => (await (await fetch('?handler=CheckTabUsage&tabId=' + id, {credentials: 'same-origin'})).json())", tabs["a"]["id"])
            check(problems, with_notes.get("ok") is True and expect in (with_notes.get("message") or ""),
                  f"6: tab a holds 1 Free Text + 1 live Cell Note (+ an emptied Free Text and a deleted Cell Note that must not count): its message should contain {expect!r}: {with_notes!r}")
            without = page.evaluate("async (id) => (await (await fetch('?handler=CheckTabUsage&tabId=' + id, {credentials: 'same-origin'})).json())", tabs["b"]["id"])
            check(problems, without.get("ok") is True and "calendar note(s)" not in (without.get("message") or ""),
                  f"6: a tab without notes keeps the unchanged message: {without!r}")
            page.click(f'.js-delete-tab[data-id="{tabs["a"]["id"]}"]')
            shown = page.locator(f"text={expect}").first
            shown.wait_for(state="visible", timeout=10000)
            check(problems, shown.is_visible(), f"6: the confirmation dialog shows {expect!r}")
            ui.shot(page, "p11c_delete_confirm")
            page.keyboard.press("Escape")                                    # cancel: the tab is kept (the cleanup removes it)
            check(problems, db.count("ShiftTabs", "Id = ?", (tabs["a"]["id"],)) == 1, "6: cancelling the confirmation must keep the tab")
            evidence["deleteMessage"] = {"withNotes": with_notes.get("message"), "without": without.get("message")}

            # a REAL delete, clicked through: a dedicated QA tab with one Free Text and one Cell Note; the notes outlive it, read-only, on All
            real = insert_extra_tab(ids, label, "z")
            qa_tab_ids.append(real["id"])
            real_free = insert_free_text(ids, real["id"], label, day_offset=3)
            real_cell = insert_cell_note(ids, real["id"], label, day_offset=3)
            real_day = db.scalar("SELECT date('now', '+3 day')")
            scope_tab, scope_all = f"shifts:{ids.mol}:{ids.jt}:tab{real['id']}", f"shifts:{ids.mol}:{ids.jt}"
            admin(page, ids)
            before = {"freeTexts": db.count("CalendarFreeTexts", "ScopeKey = ?", (scope_tab,)), "cellNotes": db.count("CalendarCellNotes", "ScopeKey = ?", (scope_tab,))}
            check(problems, before == {"freeTexts": 1, "cellNotes": 1}, f"6/real: the QA tab should start with 1 Free Text and 1 Cell Note: {before!r}")
            page.click(f'.js-delete-tab[data-id="{real["id"]}"]')
            confirm_ok = page.locator('.modal--feedback [data-action="ok"]:visible').first
            confirm_ok.wait_for(state="visible", timeout=10000)
            dialog = page.locator(".modal--feedback:visible").first.inner_text()
            check(problems, DELETE_NOTES_EN.format(2) in " ".join(dialog.split()), f"6/real: the dialog should say {DELETE_NOTES_EN.format(2)!r}: {dialog!r}")
            check(problems, confirm_ok.inner_text().strip() == "Delete", f"6/real: the confirm button should read 'Delete': {confirm_ok.inner_text()!r}")
            ui.shot(page, "p11c_delete_real_dialog")
            with page.expect_navigation(wait_until="domcontentloaded") as nav:
                confirm_ok.click()                                           # the real click: the page posts the delete form
            page.wait_for_load_state("networkidle")
            check(problems, nav.value is not None and nav.value.status == 200, f"6/real: the delete should end on the list (HTTP 200): {nav.value and nav.value.status!r}")
            check(problems, db.count("ShiftTabs", "Id = ?", (real["id"],)) == 0, "6/real: the tab row should be gone")
            check(problems, page.locator(f'.js-edit-tab[data-id="{real["id"]}"]').count() == 0, "6/real: the tab should be gone from the admin list")
            ui.shot(page, "p11c_delete_real_after")
            kept_free = db.q("SELECT Id, TabId, ScopeKey, CalendarKey, Text FROM CalendarFreeTexts WHERE Id = ?", (real_free,))
            kept_cell = db.q("SELECT Id, TabId, ScopeKey, CalendarKey, Text, DeletedAt FROM CalendarCellNotes WHERE Id = ?", (real_cell,))
            check(problems, len(kept_free) == 1 and kept_free[0]["TabId"] is None and kept_free[0]["Text"] != "", f"6/real: the Free Text must survive with TabId NULL: {kept_free!r}")
            check(problems, len(kept_cell) == 1 and kept_cell[0]["TabId"] is None and kept_cell[0]["DeletedAt"] is None, f"6/real: the Cell Note must survive with TabId NULL: {kept_cell!r}")
            # read-only on All: the calendar-level cell answers with the deleted tab's notes as an INHERITED, removed level and no write flag
            cell = page.evaluate("""async ([scope, date]) => { const r = await fetch('/Api/Calendar/Annotations/Cell?scope=' + encodeURIComponent(scope) + '&kind=header&date=' + date + '&target=0', {credentials: 'same-origin'});
                                    return {status: r.status, body: r.ok ? await r.json() : await r.text()}; }""", [scope_all, real_day])
            body = cell["body"] if isinstance(cell["body"], dict) else {}
            levels = body.get("inherited") or []
            mine = next((l for l in levels if l.get("tabId") == real["id"]), None)
            check(problems, cell["status"] == 200 and bool(mine), f"6/real: All's cell on {real_day} should list the deleted tab's level as inherited: HTTP {cell['status']}, inherited={levels!r}")
            check(problems, bool(mine) and mine.get("removed") is True, f"6/real: the deleted tab's level should be marked removed: {mine!r}")
            texts = [mine.get("freeText", {}) and mine["freeText"].get("text")] + [n.get("text") for n in mine.get("notes", [])] if mine else []
            check(problems, f"{label} note" in texts and f"{label} cell note" in texts, f"6/real: both notes should still be readable on All (inherited): {texts!r}")
            flags = [k for n in (mine or {}).get("notes", []) for k in n if k in ("canEdit", "canDelete", "canRestore")]
            check(problems, cell["status"] == 200 and not body.get("notes") and not flags and not ((body.get("freeText") or {}).get("text") or "").startswith(label),
                  f"6/real: they are read-only on All: shown as an inherited level (no edit / delete flags {flags!r}), not as the viewed level's own notes {body.get('notes')!r} / {body.get('freeText')!r}")
            evidence["realDelete"] = {"tab": real, "free": kept_free, "cell": kept_cell, "allCell": cell, "dialog": " ".join(dialog.split())}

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
            evidence["twinsHe"] = check_twins(problems, boxes, twins, page.evaluate(DESK_LABEL_JS, desk), "אזור", "7/gap 9")
            rows = page.evaluate(ROWS_JS)
            hebrew_row = rows[0] if rows else None
            if hebrew_row and hebrew_row["earlier"]:
                # the move buttons are logical: "earlier" is the FIRST button and points the way the strip starts (right in RTL)
                check(problems, hebrew_row["earlier"]["glyph"] == "▶" and hebrew_row["later"]["glyph"] == "◀",
                      f"7: in RTL the earlier arrow points right and the later arrow left: {hebrew_row['earlier']!r} / {hebrew_row['later']!r}")
                check(problems, hebrew_row["earlier"]["x"] > hebrew_row["later"]["x"],
                      f"7: in RTL the earlier button should be drawn to the RIGHT of the later one: x {hebrew_row['earlier']['x']} vs {hebrew_row['later']['x']}")
                check(problems, hebrew_row["earlier"]["label"] == "הזזה למקום הקודם" and hebrew_row["later"]["label"] == "הזזה למקום הבא",
                      f"7: the move buttons' accessible names should be the Hebrew 'הזזה למקום הקודם' / 'הזזה למקום הבא' (not directional): {hebrew_row['earlier']!r} / {hebrew_row['later']!r}")
            ui.shot(page, "p11c_editor_he")
            # a real move in Hebrew, both directions (the order is b, c, a): LATER posts delta=1, EARLIER posts delta=-1 (the Hebrew culture writes its
            # own minus sign - LRM + hyphen - so a plain "-1" is not a number there); each must be accepted and move the tab
            hebrew_move = {}
            hebrew_move["laterStatus"] = press(page, tabs["b"]["id"], "Move", "1")                  # b c a -> c b a
            hebrew_move["afterLater"] = qa_order(page.evaluate(ROWS_JS), names)
            check(problems, hebrew_move["laterStatus"] == 200 and hebrew_move["afterLater"] == [tabs[k]["nameEn"] for k in "cba"],
                  f"7: in Hebrew the later button of tab b should move it after c (HTTP 200, order c, b, a): {hebrew_move!r}")
            hebrew_move["earlierStatus"] = press(page, tabs["a"]["id"], "Move", "-1")               # c b a -> c a b
            hebrew_move["url"] = page.url
            ui.shot(page, "p11c_he_after_earlier")
            admin(page, ids)                                                                          # a 400 leaves the page without rows
            hebrew_move["afterEarlier"] = [n for n in db_order(label, ids) if n in names]
            # why: the FIRST row's earlier move is a no-op, so the same POST can be sent with the two spellings of "-1" without changing anything
            first_id = page.evaluate("() => document.querySelector('.js-edit-tab').dataset.id")
            hebrew_move["noopProbe"] = {"plain -1": page.evaluate(POST_MOVE_JS, [first_id, "-1"]), "LRM + -1 (the Hebrew culture's own)": page.evaluate(POST_MOVE_JS, [first_id, "\u200e-1"])}
            check(problems, hebrew_move["earlierStatus"] == 200 and hebrew_move["afterEarlier"] == [tabs[k]["nameEn"] for k in "cab"],
                  f"7: in Hebrew the earlier button of tab a should move it before b (HTTP 200, order c, a, b); the form's delta=-1 ended on HTTP "
                  f"{hebrew_move['earlierStatus']} and the stored order is {hebrew_move['afterEarlier']!r}; probe on the first row (a no-op): {hebrew_move['noopProbe']!r}")
            evidence["hebrewMove"] = hebrew_move
            order_he = [n + "-he" for n in db_order(label, ids) if n in names]                                      # what the strip must show, whatever the moves did
            ui.goto(page, f"/Calendar/Shifts?MoleculeId={ids.mol}&JobTypeId={ids.jt}")
            warning = page.evaluate("() => (window.AppLocalizer || {}).CalendarTab_OffTabWarning || null")
            check(problems, warning == OFF_TAB_HE, f"7: the off-tab warning should read {OFF_TAB_HE!r}: {warning!r}")
            all_pill = page.evaluate(STRIP_JS)
            check(problems, bool(all_pill) and all_pill[0]["text"] == "הכל", f"7: the Shifts strip's first pill should read 'הכל': {all_pill[:1]!r}")
            qa_pills = [p for p in all_pill if p["text"] in names_he]
            check(problems, [p["text"] for p in qa_pills] == order_he, f"7: the Hebrew Shifts strip should follow the stored order {order_he!r}: {[p['text'] for p in qa_pills]!r}")
            same_line = [p for p in all_pill if abs(p["top"] - all_pill[0]["top"]) < 4] if all_pill else []
            check(problems, len(same_line) < 2 or all(all_pill[0]["x"] > p["x"] for p in same_line[1:]),
                  f"7: in RTL the strip starts at the RIGHT edge ('הכל' drawn right of the other pills): {[(p['text'], round(p['x'])) for p in same_line]!r}")
            set_culture(page.context, "en-US")

        # ------------------------------------------------------------------------------------------ 8. gap 9: same-named rows are told apart
        with Section(problems, "8/same-names"):
            admin(page, ids)
            boxes = page.evaluate(CHECKLIST_JS)
            desk_label = page.evaluate(DESK_LABEL_JS, desk)
            check(problems, bool(desk_label), f"8: the desk {desk} has no checkbox in the editor: {desk_label!r}")
            got = check_twins(problems, boxes, twins, desk_label, "Area", "8/checklist")
            # the chips of a tab that ticks all three carry the same names
            page.click(f'.js-edit-tab[data-id="{tabs["b"]["id"]}"]')
            for kind in ("mol", "desk", "area"):
                page.check(f'#tabForm input.js-shifttype-chk[value="{twins[kind]}"]')
            with page.expect_navigation(wait_until="domcontentloaded"):
                page.click("#tabForm button[type=submit]")
            page.wait_for_load_state("networkidle")
            row = row_of(page.evaluate(ROWS_JS), tabs["b"])
            check(problems, bool(row) and all(n in row["chips"] for n in got.values() if n),
                  f"8: the tab's chips should carry the three told-apart names {list(got.values())!r}: {row and row['chips']!r}")
            evidence["twinsEn"] = {"names": got, "chips": row and row["chips"]}

        # ------------------------------------------------------------------------------------------ 9. the coverage warning
        with Section(problems, "9/coverage"):
            set_culture(page.context, "en-US")
            tab_e = insert_coverage_tab(ids, label, ids.st_morning)
            qa_tab_ids.append(tab_e["id"])
            # only tab e visible: every other tab of the calendar (the snapshot's own included; restored by the cleanup) is hidden by a labelled write
            db.fixture_write("UPDATE ShiftTabs SET IsActive = 0 WHERE MoleculeId = ? AND JobTypeId = ? AND Id <> ?", (ids.mol, ids.jt, tab_e["id"]), label=label)
            admin(page, ids)
            boxes = page.evaluate(CHECKLIST_JS)
            always_names = [b["name"] for b in boxes if b["note"] is not None]
            uncovered = [b["name"] for b in boxes if b["note"] is None and b["value"] != str(ids.st_morning)]
            check(problems, bool(always_names) and bool(uncovered), f"9: the calendar needs always-on rows AND uncovered ordinary rows for the check to prove anything: {[b['name'] for b in boxes]!r}")
            text = page.evaluate(COVERAGE_JS)
            check(problems, text is not None, "9: with one visible tab that ticks only MORNING the editor should warn about the rows in no tab")
            if text:
                lead = re.match(r"\s*(\d+) ", text)
                check(problems, bool(lead) and int(lead.group(1)) == len(uncovered), f"9: the warning should count {len(uncovered)} rows (the ordinary rows MORNING does not cover): {text!r}")
                for n in uncovered:
                    check(problems, n in text, f"9: the ordinary row {n!r} is in no visible tab and should be named: {text!r}")
                for n in always_names:
                    check(problems, n not in text, f"9: the always-on row {n!r} is on every tab and must not be listed as uncovered: {text!r}")
            ui.shot(page, "p11c_coverage_en")
            evidence["coverage"] = {"warning": text, "uncovered": uncovered, "alwaysOn": always_names}

            set_culture(page.context, "he-IL")
            admin(page, ids)
            text_he = page.evaluate(COVERAGE_JS)
            check(problems, text_he is not None and '"הכל"' in text_he and "הכול" not in text_he, f"9: the Hebrew warning should say \"הכל\" (never 'הכול'): {text_he!r}")
            evidence["coverage"]["warningHe"] = text_he
            set_culture(page.context, "en-US")

            # no VISIBLE tab: nothing to cover, so no warning (hide the last visible tab through its own button)
            admin(page, ids)
            press(page, tab_e["id"], "SetActive")
            check(problems, db.scalar("SELECT IsActive FROM ShiftTabs WHERE Id = ?", (tab_e["id"],)) == 0, "9: Hide must clear IsActive on the last visible tab")
            check(problems, page.evaluate("() => document.querySelectorAll('#tabsPreviewStrip .cal-tab[data-preview-tab-id]:not(.cal-tab--hidden)').length") == 0,
                  "9: no tab of this calendar should be visible now")
            text_none = page.evaluate(COVERAGE_JS)
            check(problems, text_none is None, f"9: with no visible tab there is no strip to cover, so no coverage warning: {text_none!r}")
            evidence["coverage"]["noVisibleTab"] = text_none
    finally:
        # ------------------------------------------------------------------------------------------ cleanup (every fixture, then the neighbours)
        leftovers = {}
        try:
            scopes = [f"shifts:{ids.mol}:{ids.jt}:tab{tid}" for tid in qa_tab_ids]
            for scope in scopes:                                             # the notes of every QA tab first (a tab's delete only nulls their TabId)
                db.fixture_write("DELETE FROM CalendarFreeTexts WHERE ScopeKey = ?", (scope,), label=label)
                db.fixture_write("DELETE FROM CalendarCellNotes WHERE ScopeKey = ?", (scope,), label=label)
            db.fixture_write("DELETE FROM CalendarFreeTexts WHERE Text LIKE ?", (label + "%",), label=label)
            db.fixture_write("DELETE FROM CalendarCellNotes WHERE Text LIKE ?", (label + "%",), label=label)
            db.fixture_write("DELETE FROM ShiftTabs WHERE NameEn LIKE ?", (label + "-%",), label=label)
            db.fixture_write("DELETE FROM ShiftTypes WHERE Key LIKE ?", (label + "-%",), label=label)
            if membership is not None:
                if membership["created"]:
                    db.fixture_write("DELETE FROM CompanyMemberships WHERE Id = ?", (membership["id"],), label=label)
                else:                                                       # a real row the run soft-deleted and revived: back to what it was
                    db.fixture_write("UPDATE CompanyMemberships SET IsDeleted = 0, DeletedAt = ? WHERE Id = ?", (membership["deletedAt"], membership["id"]), label=label)
            # a move normalised the whole group to 0..n-1 and section 9 hid the snapshot's own tabs: put every pre-existing tab back
            for r in sort_before:
                db.fixture_write("UPDATE ShiftTabs SET SortOrder = ?, IsActive = ? WHERE Id = ?", (r["SortOrder"], r["IsActive"], r["Id"]), label=label)
            # the remembered-tab row: put it back (or remove the one this run created)
            if last_before:
                db.fixture_write("UPDATE UserShiftTabPreferences SET TabId = ? WHERE Id = ?", (last_before[0]["TabId"], last_before[0]["Id"]), label=label)
            else:
                db.fixture_write("DELETE FROM UserShiftTabPreferences WHERE UserId = ? AND MoleculeId = ? AND JobTypeId = ?", (uid, ids.mol, ids.jt), label=label)
            holes = ",".join("?" * len(scopes)) if scopes else "NULL"
            leftovers = {
                "tabs": db.count("ShiftTabs", "NameEn LIKE ?", (label + "-%",)),
                "shiftTypes": db.count("ShiftTypes", "Key LIKE ?", (label + "-%",)),
                "freeTexts": db.count("CalendarFreeTexts", f"Text LIKE ? OR ScopeKey IN ({holes})", (label + "%", *scopes)),
                "cellNotes": db.count("CalendarCellNotes", f"Text LIKE ? OR ScopeKey IN ({holes})", (label + "%", *scopes)),
            }
            if membership is not None:
                leftovers["membership"] = (db.count("CompanyMemberships", "Id = ?", (membership["id"],)) if membership["created"]
                                           else db.count("CompanyMemberships", "Id = ? AND IsDeleted = 1", (membership["id"],)))
            now_rows = {r["Id"]: r for r in db.q("SELECT Id, SortOrder, IsActive FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt))}
            leftovers["tabsNotRestored"] = sum(1 for r in sort_before if now_rows.get(r["Id"]) != r)
        except Exception as ex:  # noqa: BLE001 - reported as a failed cleanup below, never swallowed
            leftovers = {"cleanupRaised": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"}
        try:
            restored = restore_preferred_language(page, uid, pref_before or "en-US")
            check(problems, restored == (pref_before or "en-US"), f"cleanup: the stored preferred language is {restored!r}, expected {(pref_before or 'en-US')!r}")
        except Exception as ex:  # noqa: BLE001
            notes.append(f"could not restore the preferred language: {type(ex).__name__}")
        evidence["cleanup"] = leftovers

    if any(v for v in evidence["cleanup"].values()):
        problems.append(f"cleanup left fixtures behind: {evidence['cleanup']!r}")
    if page_errors:
        problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
    evidence["notes"], evidence["problems"] = notes, problems
    ctx.save("evidence", evidence)
    ctx.notes.extend(notes)
    assert not problems, f"{len(problems)} problem(s):\n  - " + "\n  - ".join(problems)
    return {"adminActor": admin_actor, "tabs": len(tabs), "notes": len(notes)}
