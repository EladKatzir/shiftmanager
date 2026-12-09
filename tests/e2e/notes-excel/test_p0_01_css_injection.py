"""P0-01 (DEF-E, SEC-09 / DEF-TABCSS): an on-duty note and a stored tab colour never reach inline CSS.

Always-on security fix, so this test has no switch: it must be GREEN on the build with P0-01 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each).

What it does, on the ISOLATED instance and its database only:

A. On-duty notes.  ``POST /Api/Calendar/QuickAddOnDuty`` with CSS-like notes (the BV-04 payload verbatim, ``;``, ``}``, ``url(``,
   quotes, Hebrew, a note that is a valid hex colour, a note that is a CSS role token, and no note at all), then reads the On-Call
   page.  Every chip must carry no inline style, no ``data-role-color`` and computed ``outline-style: none``.  The duty-type ROW
   colour (``--row-color``, a valid hex configured on the duty type) is recorded and must still be a strict ``#RRGGBB``.
B. Tab colours.  Direct DB fixture writes (``db.fixture_write``, test DB only) insert QA tabs whose ``Color`` is
   ``red;outline:4px dashed`` (the brief's fixture), a legacy named colour, a ``url(`` payload, a Hebrew payload, a 3-digit hex, and
   one valid ``#1E88E5`` control.  On BOTH the Shifts calendar tab strip and ``/Admin/Organization/Tabs`` the invalid ones must
   render no inline declaration of the payload (Shifts: no dot at all; admin: the page's neutral ``#888`` placeholder), the valid
   one must keep its colour, and nothing may error.
C. Cleanup.  Every on-duty row and every QA tab is deleted again (the app's own endpoint, then a labelled hard delete), and the
   test fails if anything remains.

No silent no-ops (P0-01 phase B review minor M5): a check that has nothing to check is a PROBLEM, never a pass.  The ``--row-color``
check records how many duty-type rows it compared (``dutyTypeRows.checked`` / ``skipped`` in the evidence) and fails when it compared
none (no active duty type with a strict ``#RRGGBB`` color shows a row on the page); and the Shifts tab strip checks the inline style of
the tab LINK itself as well as of every descendant, for every QA tab.

Opt-in (``DEFAULT = False``): it writes fixtures into the isolated DB.  Run it with ``run_e2e.py --only test_p0_01_css_injection``
(or ``--tag p0-01``), never before a baseline capture on the same copy.
"""
import os
import re
import sqlite3
import time

import common
import db
import scn
import ui

TAGS = ("p0-01", "security", "css")
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA
ADMIN_FALLBACK_PERSONA = common.OWNER_PERSONA

# (key, note) - the sad paths of the brief.  A note of None means "no notes field at all".
NOTES = [
    ("bv04_verbatim", "red; outline: 4px dashed rgb(255, 0, 0)"),
    ("semicolon", "x; y"),
    ("brace", "}"),
    ("brace_rule", "a} body{display:none} .x{"),
    ("url", "url(https://example.invalid/x.png)"),
    ("quotes", "\"double\" and 'single'"),
    ("hebrew", "הערה: מחליף את דני; חשוב"),
    ("none", None),
    ("valid_hex_note", "#3b82f6"),     # even a perfectly valid colour typed as a note is data, not a chip colour
    ("token_note", "chore"),           # a role token typed as a note must not select the token's CSS
]

# (key, stored colour or None).  ``valid`` is the control; everything else must not reach CSS.
TABS = [
    ("inj", "red;outline:4px dashed"),                                  # the brief's fixture
    ("named", "red"),                                                   # a legacy non-hex colour
    ("url", "#112233;background-image:url(//evil.invalid/x.png)"),
    ("he", "אדום;outline:2px solid blue"),
    ("short", "#fff"),                                                  # 3-digit hex is not the strict #RRGGBB
    ("valid", "#1E88E5"),                                               # control: must render unchanged
]
VALID_TAB_COLOR = "#1E88E5"
VALID_TAB_RGB = "rgb(30, 136, 229)"

CHIPS_JS = r"""(sel) => {
  const cell = document.querySelector(sel);
  if (!cell) return null;
  return Array.from(cell.querySelectorAll('.excel-calendar__assignment')).map(a => {
    const cs = getComputedStyle(a);
    return { styleAttr: a.getAttribute('style'), dataRoleColor: a.getAttribute('data-role-color'),
             outlineStyle: cs.outlineStyle, outlineWidth: cs.outlineWidth,
             text: a.textContent.trim().replace(/\s+/g, ' ') };
  });
}"""

ROWS_JS = r"""() => Array.from(document.querySelectorAll('tr[data-row-id^="dutytype-"]')).map(r => (
  { id: r.getAttribute('data-row-id'), styleAttr: r.getAttribute('style') }))"""

STRIP_JS = r"""(pairs) => {
  const links = Array.from(document.querySelectorAll('.cal-tabs a.cal-tab'));
  const text = x => ((x.querySelector('bdi') || x).textContent || '').trim();
  return pairs.map(([n, he]) => {
    const a = links.find(x => text(x) === n || text(x) === he);   // the strip shows the name of the current UI language
    if (!a) return { name: n, found: false };
    const dots = Array.from(a.querySelectorAll('.cal-tab__dot'));
    return { name: n, found: true, dotCount: dots.length, linkStyle: a.getAttribute('style'),
             dotStyles: dots.map(d => d.getAttribute('style')),
             dotBg: dots.map(d => getComputedStyle(d).backgroundColor),
             dotOutline: dots.map(d => getComputedStyle(d).outlineStyle),
             styledDescendants: Array.from(a.querySelectorAll('[style]')).map(e => e.getAttribute('style')) };
  });
}"""

ADMIN_JS = r"""(pairs) => {
  const pills = Array.from(document.querySelectorAll('#tabsPreviewStrip .cal-tab[data-preview-tab-id]'));
  const rows = Array.from(document.querySelectorAll('tbody tr'));
  const text = x => ((x.querySelector('bdi') || x).textContent || '').trim();
  const info = d => d ? { style: d.getAttribute('style'), bg: getComputedStyle(d).backgroundColor,
                          outline: getComputedStyle(d).outlineStyle } : null;
  return pairs.map(([n, he]) => {
    const pill = pills.find(x => text(x) === n || text(x) === he);   // the preview pill shows the current UI language's name
    const row = rows.find(r => { const b = r.querySelector('td bdi'); return b && b.textContent.trim() === n; });
    return { name: n, pill: pill ? info(pill.querySelector('.cal-tab__dot')) : 'MISSING',
             tableDot: row ? info(row.querySelector('.tab-color-dot')) : 'MISSING' };
  });
}"""


def _norm_style(s):
    """``'background: #888;'`` -> ``'background:#888'`` (whitespace and a trailing ';' are layout, not content)."""
    return re.sub(r"\s+", "", s or "").rstrip(";")


def _shot_element(page, selector, name):
    path = os.path.join(common.evid_dir(), name + ".png")
    page.locator(selector).first.screenshot(path=path)
    return path


def _fresh_created_at():
    """A ``CreatedAt`` in the format EF writes, copied from an existing tab row so the app can read it back."""
    sample = db.scalar("SELECT CreatedAt FROM ShiftTabs ORDER BY Id LIMIT 1")
    return sample or time.strftime("%Y-%m-%d %H:%M:%S.0000000")


def _insert_tabs(ids, label, problems):
    """INSERT the QA tabs (test DB only).  -> {key: {id, nameEn, nameHe, color}}"""
    top_sort = db.scalar("SELECT COALESCE(MAX(SortOrder), 0) FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt)) or 0
    created_at = _fresh_created_at()
    out = {}
    for n, (key, color) in enumerate(TABS, start=1):
        name_en = f"{label}-{key}"
        name_he = f"{label}-{key}-he"
        rowcount, rid = db.fixture_write(
            "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) "
            "VALUES (?, ?, ?, ?, 1, ?, ?, 1, ?)",
            (ids.mol, ids.jt, name_en, name_he, color, top_sort + n, created_at), label=label)
        if rowcount != 1:
            problems.append(f"tab fixture {key}: INSERT affected {rowcount} rows")
        out[key] = {"id": rid, "nameEn": name_en, "nameHe": name_he, "color": color}
    return out


def _remove_tabs(label):
    """Hard-delete every QA tab of this run (cascades to the join tables); -> remaining count."""
    db.fixture_write("DELETE FROM ShiftTabs WHERE NameEn LIKE ?", (label + "-%",), label=label)
    return db.count("ShiftTabs", "NameEn LIKE ?", (label + "-%",))


def _remove_duties(page, created, label, notes):
    """Cancel through the app's endpoint, then hard-delete (restores the table's row count)."""
    for row in created:
        try:
            ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": row["id"]})
        except Exception as ex:  # noqa: BLE001 - recorded; the hard delete below still runs
            notes.append(f"DeleteOnDuty {row['id']} failed: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:120]}")
    for row in created:
        try:
            db.fixture_write("DELETE FROM OnDuties WHERE Id = ?", (row["id"],), label=label)
        except sqlite3.Error as ex:
            notes.append(f"hard delete of OnDuties {row['id']} failed: {ex}")
    ids = [r["id"] for r in created]
    if not ids:
        return 0
    marks = ",".join("?" for _ in ids)
    return db.count("OnDuties", f"Id IN ({marks})", tuple(ids))


def run(ctx):
    ids = scn.Ids()
    window = db.clean_window(weeks=2)
    start = window.d(0)
    label = db.qa_label("css")
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    problems = []
    notes = []
    console = []
    created = []         # [{id, key, date, type}]
    tabs = {}
    subject_name = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (ids.subject,))
    evidence = {"build": ctx.cfg.build_sha, "window": window.record(), "label": label}

    page_errors = []     # uncaught JavaScript exceptions: a legacy tab colour must render "without error"
    context, page = ctx.login(PERSONA)
    page.on("console", lambda m: console.append(m.text) if m.type == "error" else None)
    page.on("pageerror", lambda e: page_errors.append(str(e)))
    leftovers = {}
    try:
        # ------------------------------------------------------------------------------------------ A. on-duty notes
        ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
        for n, (key, note) in enumerate(NOTES):
            # Hakam (type 0) on a different day per payload: the Lead type (1) needs an officer rank the subject does not have
            # (OFFICER_RANK_REQUIRED), so the ten payloads span the two clean weeks instead.
            duty_type, day, week = 0, window.d(n), window.d(0 if n < 7 else 7)
            body = {"date": day, "assigneeId": ids.subject, "onDutyType": duty_type}
            if note is not None:
                body["notes"] = note
            res = scn.post_override(page, "/Api/Calendar/QuickAddOnDuty", body)
            row = db.q("SELECT Id, Notes FROM OnDuties WHERE Date = ? AND UserId = ? AND Type = ? AND CanceledAt IS NULL ORDER BY Id DESC LIMIT 1",
                       (day, ids.subject, duty_type))
            if res["status"] != 200 or not row:
                problems.append(f"A/{key}: QuickAddOnDuty did not create the duty (HTTP {res['status']}, rows={row!r}, body={res.get('json') or res.get('body')!r})")
                continue
            created.append({"id": row[0]["Id"], "key": key, "date": day, "week": week, "type": duty_type, "note": note, "stored": row[0]["Notes"]})
            if note is not None and (row[0]["Notes"] or "").strip() != note.strip():
                problems.append(f"A/{key}: the note was not stored verbatim (sent {note!r}, stored {row[0]['Notes']!r}) - the probe would prove nothing")

        chips = {}
        rows = []
        for week in (window.d(0), window.d(7)):
            ui.goto(page, f"/Calendar/OnCall?Start={week}")
            for item in [i for i in created if i["week"] == week]:
                found = page.evaluate(CHIPS_JS, ui.cell_selector(f"dutytype-{item['type']}", item["date"]))
                chips[item["key"]] = found
                key = item["key"]
                if not found or len(found) != 1:
                    problems.append(f"A/{key}: expected exactly one chip in dutytype-{item['type']} on {item['date']}, found {found!r}")
                    continue
                c = found[0]
                if (c["styleAttr"] or "").strip():
                    problems.append(f"A/{key}: chip carries an inline style {c['styleAttr']!r}")
                if (c["dataRoleColor"] or "").strip():
                    problems.append(f"A/{key}: chip carries data-role-color={c['dataRoleColor']!r}")
                if c["outlineStyle"] != "none":
                    problems.append(f"A/{key}: computed outline-style is {c['outlineStyle']!r} ({c['outlineWidth']}), expected 'none'")
                if subject_name and subject_name not in c["text"]:
                    problems.append(f"A/{key}: the chip does not show the user's name ({subject_name!r}): {c['text']!r}")
            ui.shot(page, f"p0_01_{sha}_oncall_{'a' if week == window.d(0) else 'b'}")
            rows = rows or page.evaluate(ROWS_JS)
        evidence["onDutyChips"] = chips

        # The duty-type ROW colour is a different sink (--row-color) that this task leaves alone: a valid hex must stay a valid hex.
        configs = {f"dutytype-{r['TypeValue']}": r["Color"] for r in db.q("SELECT TypeValue, Color FROM OnDutyTypeConfigs WHERE IsActive = 1")}
        checked, skipped = [], []
        for r in rows:
            m = re.search(r"--row-color:\s*([^;]+)", r["styleAttr"] or "")
            want = configs.get(r["id"])
            if not (want and re.fullmatch(r"#[0-9A-Fa-f]{6}", want)):
                skipped.append(r["id"])         # nothing configured to compare this row with: recorded, and it must not be ALL of them
                continue
            checked.append(r["id"])
            if not m or m.group(1).strip().lower() != want.lower():
                problems.append(f"A/rows: {r['id']} should render --row-color: {want}, style is {r['styleAttr']!r}")
        evidence["dutyTypeRows"] = {"rows": rows, "configured": configs, "checked": checked, "skipped": skipped}
        if not checked:
            problems.append(f"A/rows: the --row-color check compared no duty-type row (page rows {[r['id'] for r in rows]!r}, "
                            f"configured colors {configs!r}): it needs an active duty type with a strict #RRGGBB color that shows a row - the check would prove nothing")

        # ------------------------------------------------------------------------------------------ B. tab colours
        tabs = _insert_tabs(ids, label, problems)
        evidence["tabs"] = tabs

        resp = ui.goto(page, ids.shifts(start, "shift"), expect_ok=False)
        if resp is None or resp.status != 200:
            problems.append(f"B/shifts: HTTP {resp.status if resp else None}")
        pairs = [[t["nameEn"], t["nameHe"]] for t in tabs.values()]
        strip = page.evaluate(STRIP_JS, pairs)
        evidence["shiftsStrip"] = strip
        for (key, color), s in zip(TABS, strip):
            if not s["found"]:
                problems.append(f"B/shifts/{key}: the tab is not in the strip (looked for {pairs!r}) - the probe would prove nothing")
                continue
            if (s["linkStyle"] or "").strip():
                problems.append(f"B/shifts/{key}: the tab link itself carries an inline style {s['linkStyle']!r} (stored colour {color!r})")
            if key == "valid":
                if s["dotCount"] != 1 or _norm_style(s["dotStyles"][0]) != f"background:{VALID_TAB_COLOR}" or s["dotBg"][0] != VALID_TAB_RGB:
                    problems.append(f"B/shifts/valid: the valid colour {VALID_TAB_COLOR} must render unchanged, got {s!r}")
            else:
                if s["dotCount"] != 0:
                    problems.append(f"B/shifts/{key}: stored colour {color!r} still renders a dot with style {s['dotStyles']!r}")
                if s["styledDescendants"]:
                    problems.append(f"B/shifts/{key}: stored colour {color!r} reaches an inline style: {s['styledDescendants']!r}")
        if page.locator(".cal-tabs").count():
            _shot_element(page, ".cal-tabs", f"p0_01_{sha}_shifts_tab_strip")

        admin_url = f"/Admin/Organization/Tabs?MoleculeId={ids.mol}&JobTypeId={ids.jt}"
        admin_page = page
        resp = ui.goto(admin_page, admin_url, expect_ok=False)
        admin_actor = PERSONA
        if resp is None or resp.status != 200 or ui.path_of(admin_page.url) != "/Admin/Organization/Tabs":
            admin_actor = ADMIN_FALLBACK_PERSONA          # the molecule admin may lack ManageCalendarTabs on this snapshot
            _, admin_page = ctx.login(ADMIN_FALLBACK_PERSONA)
            admin_page.on("console", lambda m: console.append(m.text) if m.type == "error" else None)
            admin_page.on("pageerror", lambda e: page_errors.append(str(e)))
            resp = ui.goto(admin_page, admin_url, expect_ok=False)
        evidence["adminActor"] = admin_actor
        if resp is None or resp.status != 200 or ui.path_of(admin_page.url) != "/Admin/Organization/Tabs":
            problems.append(f"B/admin: {admin_actor} could not open the Tabs admin page (HTTP {resp.status if resp else None}, ended on {ui.path_of(admin_page.url)})")
        else:
            admin = admin_page.evaluate(ADMIN_JS, pairs)
            evidence["adminTabs"] = admin
            for (key, color), a in zip(TABS, admin):
                for where in ("pill", "tableDot"):
                    d = a[where]
                    if d == "MISSING" or d is None:
                        problems.append(f"B/admin/{key}: {where} not found on the Tabs admin page ({d!r})")
                        continue
                    want = f"background:{VALID_TAB_COLOR}" if key == "valid" else "background:#888"
                    if _norm_style(d["style"]) != want:
                        problems.append(f"B/admin/{key}/{where}: style is {d['style']!r}, expected {want!r} (stored colour {color!r})")
                    if d["outline"] != "none":
                        problems.append(f"B/admin/{key}/{where}: computed outline-style {d['outline']!r}")
            if admin_page.locator("#tabsPreviewStrip").count():
                _shot_element(admin_page, "#tabsPreviewStrip", f"p0_01_{sha}_admin_tabs_preview")
            ui.shot(admin_page, f"p0_01_{sha}_admin_tabs")
    finally:
        # ------------------------------------------------------------------------------------------ C. cleanup
        try:
            ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")   # the reload-free page the API calls run from
        except Exception as ex:  # noqa: BLE001 - recorded; cleanup below still uses what it can
            notes.append(f"could not park the page before cleanup: {type(ex).__name__}")
        try:
            leftovers["onDuties"] = _remove_duties(page, created, label, notes)
        except Exception as ex:  # noqa: BLE001 - reported as a failed cleanup below, never swallowed
            leftovers["onDuties"] = f"cleanup raised {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"
        try:
            leftovers["tabs"] = _remove_tabs(label)
        except Exception as ex:  # noqa: BLE001
            leftovers["tabs"] = f"cleanup raised {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"
    evidence["cleanup"] = leftovers
    evidence["consoleErrors"] = console[:20]          # recorded only: the app logs console errors on healthy pages too
    evidence["pageErrors"] = page_errors[:20]
    evidence["notes"] = notes

    if leftovers.get("onDuties") != 0 or leftovers.get("tabs") != 0:
        problems.append(f"cleanup left fixtures behind: {leftovers!r}")
    if page_errors:
        problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
    evidence["problems"] = problems
    ctx.save("evidence", evidence)
    ctx.notes.extend(notes)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems)
    return {"build": sha, "dutyChips": len(created), "tabs": len(tabs), "adminActor": evidence.get("adminActor"), "cleanup": leftovers}
