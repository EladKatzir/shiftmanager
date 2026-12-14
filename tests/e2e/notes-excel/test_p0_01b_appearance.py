"""P0-01b appearance proof: every VALID stored color must look exactly as it did before the always-on guard.

Run on the base build and on the head build (``run_isolated.ps1 -Build <sha>`` for each, a FRESH copy for each), then compare:

    python run_e2e.py --only test_p0_01b_appearance                                   # on 4325cff -> evidence JSON + element screenshots
    python run_e2e.py --only test_p0_01b_appearance --arg compare=<that JSON path>    # on the head -> diff, fails on any difference

The evidence JSON is ``test_p0_01b_appearance_appearance.json`` in the run's evidence folder.  ``--arg compare=`` REFUSES a file that was
captured from the same build (same ``buildSha``), from an unfinished run, or without a ``buildSha``: a compare of a build with itself
proves nothing (a P0-01 review minor).  The refusal happens before anything is written to the database.

What is captured (one record per element; every list sink is captured in full, keyed ``<sink>[<n>]``): the sinks of the P0-01b map that
render a valid color:

  ``--row-color``      On-Call duty rows, Shifts rows that carry a row color (the molecule's HOME / OFFLINE / After, plus one QA row)
  ``--group-color``    Chores and Shifts category group headers (``td``; the 4px inline-start border draws the color)
  On-Call legend dots, ``/Admin/Config`` type icon and badge, Chores legend dots, ``/Owner/Blueprints`` category dots (+ ``data-color``),
  admin swatches / dots: ChoreTypes (category and type), DutyTypes, JobTypes (+ ``data-color``), Tabs (preview pill dot, table dot, ``data-color``),
  and the ``data-color`` of the quick-entry ``<option>`` lists of Chores and Shifts (by person) (On-Call's was removed with P0-02, R70).

Colors: the frozen snapshot's own where it holds one (the custom duty type ``Backup-hakam`` ``#10b981``, the HOME / OFFLINE row colors, the
four job types, the built-in duty types' compile-time colors), and ``QA-P001B-ap-*`` fixtures with a valid ``#RRGGBB`` (mixed case) only where the
snapshot has none (a non-backup duty type: the On-Call legend skips backup types; shift category + shift type, chore category + chore type,
calendar tab).  Fixtures go in through ``db.fixture_write`` and are deleted again; the digest of the touched
tables must not differ.

Per element: the computed styles a color drives (``color``, ``background-color``, the four border colors and the inline-start/end border colors,
``border-color``, ``outline-style`` / ``outline-color``, ``display``, ``background-image``), the custom properties ``--row-color`` /
``--group-color`` (``getPropertyValue``), the inline ``style`` and ``data-color`` attributes, and an element screenshot (sha256 of the PNG;
``animations="disabled"``, the element centred first so a sticky header cannot cover it).  Every lazy row is revealed first
(``calendar-lazy-rows.js`` hides the rows past the 50th with ``display: none``).

A run on ONE build also asserts that each sink really renders the color the database holds (so two builds that both rendered nothing
cannot compare equal).  With ``--arg compare=<json>`` the result must show 0 differences in the computed styles, custom properties,
``data-color`` and the whitespace/case-normalized inline ``style``; a raw ``style`` difference that disappears under that normalization
is listed (``rawStyleOnlyDifferences``) but is not a failure; every screenshot hash difference is listed (``screenshotsDiffer``) and put
into the run notes - it is evidence that needs an explanation (both PNGs stay in the two evidence folders), never silently accepted.

NOT part of this compare: the colored COLLAPSED row.  R56/R57 deliberately changed its markup (a ``;`` between the two declarations), but no
producer sets ``IsCollapsed`` on a server-rendered row today (R58: the server path is latent; only the client collapse of
``excel-calendar-groups.js`` exists, and the color-sinks test covers that), so there is nothing to compare.

Opt-in (``DEFAULT = False``): it writes fixtures into the isolated DB; it needs a FRESH copy (it refuses one that already holds ``QA-P001B-``
rows).  Run it BEFORE a baseline capture, never on the copy a capture will use.
"""
import hashlib
import json
import os
import re
import time

import common
import db
import legacy_switch
import scn
import ui

TAGS = ("p0-01b", "appearance")
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA                                        # the calendars: the molecule admin
ADMIN_PERSONAS = (common.DEFAULT_PERSONA, "areaadmin", common.OWNER_PERSONA, "kabar_tzafona")   # the admin pages: first one that gets in

LABEL = "QA-P001B"
PREFIX = LABEL + "-"
FORMAT = 1

# The fixtures' valid colors (mixed case on purpose: the guard must keep the stored text as it is).
FIXTURE_COLORS = {"duty": "#7c3aed", "shiftcat": "#1E88E5", "shifttype": "#43a047", "chorecat": "#8E24AA", "choretype": "#fb8c00", "tab": "#00ACC1"}
# The On-Call built-in duty types carry compile-time colors (``OnCall.cshtml.cs`` LoadDutyTypesAsync: Hakam, Lead); a custom type whose
# name contains "Backup" is left out of the legend, so the legend and its option list need a non-backup QA duty type for a STORED color.
BUILTIN_DUTY = {0: "#8B4513", 1: "#1E3A5F"}

TABLES = ["OnDutyTypeConfigs", "ShiftCategories", "ShiftTypes", "ChoreCategories", "ChoreTypes", "UserChoreCategories", "ShiftTabs"]
NAME_COLUMNS = {"OnDutyTypeConfigs": "NameEn", "ShiftCategories": "Name", "ShiftTypes": "NameEn", "ChoreCategories": "Name", "ChoreTypes": "Name", "ShiftTabs": "NameEn"}

# The computed properties a color drives (camelCase for ``getComputedStyle``).
PROPS = ["color", "backgroundColor", "backgroundImage", "borderTopColor", "borderRightColor", "borderBottomColor", "borderLeftColor",
         "borderInlineStartColor", "borderInlineEndColor", "outlineStyle", "outlineColor", "display"]
VARS = ["--row-color", "--group-color"]

# (group, selector of the items, inner selector of the element that carries the color or None, ``closest()`` selector the label is read
#  from or None (the item itself), element screenshot?)
PAGES = {
    "oncall": [
        ("oncall-row", 'tr[data-row-id^="dutytype-"]', None, None, True),
        ("oncall-legend", ".cal-toolbar__legend-item", ".cal-toolbar__legend-color", None, True),
        # P0-02 / R70: On-Call no longer renders ``#dutyTypeSelect-quickentry`` (its duty rows offer people only), so the ``oncall-option`` group
        # (the ``data-color`` of that option list) was retired with the sink; a run against a build before P0-02 simply has one group more.
    ],
    "chores": [
        ("chores-group", 'tr.excel-calendar__group-header[data-group-id^="chorecategory-"]', "td", None, True),
        ("chores-legend", ".cal-toolbar__legend-item", ".cal-toolbar__legend-color", None, True),
        ("chores-option", "#choreTypeSelect-quickentry option", None, None, False),
    ],
    "shifts": [
        ("shifts-row", 'tr[data-row-id^="shift-"][style*="--row-color"]', None, None, True),
        ("shifts-group", 'tr.excel-calendar__group-header[data-group-id^="category-"]', "td", None, True),
    ],
    "shifts-user": [
        ("shifts-chore-option", '[data-role="quickentry-choretype"] option', None, None, False),
        ("shifts-duty-option", '[data-role="quickentry-dutytype"] option', None, None, False),
    ],
    "config": [
        ("config-icon", ".type-item", ".type-icon", None, True),
        ("config-badge", ".type-badge-custom", None, ".type-item", True),
    ],
    "blueprints": [
        ("blueprints-dot", "tr[data-category-id]", ".cat-color-dot", None, True),
        ("blueprints-data-color", "tr[data-category-id]", ".js-rename-cat", None, False),
    ],
    "choretypes": [
        ("choretypes-category-dot", 'tr[id^="cat-row-"]', ".color-dot", None, True),
        ("choretypes-type-dot", 'tr[id^="row-"]', ".color-dot", None, True),
    ],
    "dutytypes": [
        ("dutytypes-swatch", ".color-swatch", None, "tr", True),
    ],
    "jobtypes": [
        ("jobtypes-swatch", ".color-swatch", None, "tr", True),
        ("jobtypes-data-color", "button[data-color]", None, "tr", False),
    ],
    "tabs": [
        ("tabs-pill-dot", ".cal-tab__dot", None, ".cal-tab", True),
        ("tabs-table-dot", ".tab-color-dot", None, "tr", True),
        ("tabs-data-color", ".js-edit-tab", None, "tr", False),
    ],
}
READY_JS = {
    "oncall": "() => !!document.querySelector('.excel-calendar__table')",
    "chores": "() => !!document.querySelector('.excel-calendar__table')",
    "shifts": "() => !!document.querySelector('.excel-calendar__table')",
    "shifts-user": "() => !!document.querySelector('.excel-calendar__table')",
    "config": "() => !!document.querySelector('.type-item')",
    "blueprints": "() => !!document.querySelector('tr[data-category-id]')",
    "choretypes": "() => !!document.querySelector('tr[id^=\"cat-row-\"]')",
    "dutytypes": "() => !!document.querySelector('.color-swatch')",
    "jobtypes": "() => !!document.querySelector('.color-swatch')",
    "tabs": "() => !!document.querySelector('.js-edit-tab')",
}
CALENDAR_PAGES = ("oncall", "chores", "shifts", "shifts-user")
# Groups that existed in captures of builds before P0-02 and are gone on purpose (On-Call's ``#dutyTypeSelect-quickentry``, R70): the compare
# skips their keys (``<group>[<n>]``) instead of listing them as "present on one build only".
RETIRED_GROUPS = ("oncall-option[",)

PROBE_JS = r"""(a) => Array.from(document.querySelectorAll(a.sel)).map((item, idx) => {
  const t = a.inner ? item.querySelector(a.inner) : item;
  const lab = a.up ? (item.closest(a.up) || item) : item;
  const tr = item.closest('tr');
  const rec = { idx, target: !!t, label: (lab.textContent || '').replace(/\s+/g, ' ').trim().slice(0, 60),
                ident: tr ? (tr.getAttribute('data-row-id') || tr.getAttribute('data-group-id') || tr.getAttribute('data-category-id') || tr.id || null) : null };
  if (t) {
    const cs = getComputedStyle(t);
    rec.props = {}; a.props.forEach(k => { rec.props[k] = cs[k]; });
    rec.vars = {}; a.vars.forEach(v => { rec.vars[v] = cs.getPropertyValue(v).trim(); });
    rec.borderColor = cs.getPropertyValue('border-color');
    rec.style = t.getAttribute('style');
    rec.dataColor = t.hasAttribute('data-color') ? t.getAttribute('data-color') : null;
  }
  return rec;
})"""

LAST_HIDDEN_JS = r"""() => { const r = Array.from(document.querySelectorAll('tr.calendar-lazy-hidden[data-row-id]')); return r.length ? r[r.length - 1].getAttribute('data-row-id') : null; }"""


# ----------------------------------------------------------------------------------------------------------------- helpers
def norm_style(s):
    """Whitespace, a trailing ';' and case are layout, not content: ``'--row-color: #1E88E5 '`` == ``'--row-color:#1e88e5;'``."""
    return re.sub(r"\s+", "", s or "").rstrip(";").lower()


def rgb(hex_color):
    h = hex_color.lstrip("#")
    return f"rgb({int(h[0:2], 16)}, {int(h[2:4], 16)}, {int(h[4:6], 16)})"


def sha256_file(path):
    with open(path, "rb") as f:
        return hashlib.sha256(f.read()).hexdigest()


def describe(ex):
    return f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:240]}"


def now_text():
    return time.strftime("%Y-%m-%d %H:%M:%S")


def page_path(name, ids, start):
    return {"oncall": f"/Calendar/OnCall?Start={start}",
            "chores": f"/Calendar/Chores?Start={start}&MoleculeId={ids.mol}",
            "shifts": ids.shifts(start, "shift"),
            "shifts-user": ids.shifts(start, "user"),
            "config": "/Admin/Config",
            "blueprints": f"/Owner/Blueprints?SelectedMoleculeId={ids.mol}",
            "choretypes": f"/Admin/Organization/ChoreTypes?MoleculeId={ids.mol}",
            "dutytypes": "/Admin/Organization/DutyTypes",
            "jobtypes": "/Admin/Organization/JobTypes",
            "tabs": f"/Admin/Organization/Tabs?MoleculeId={ids.mol}&JobTypeId={ids.jt}"}[name]


# ----------------------------------------------------------------------------------------------------------------- the compare file
def load_base(ctx, path):
    """Read the other build's evidence JSON.  Refuses (AssertionError) BEFORE anything is written: unreadable, unfinished, no ``buildSha``,
    or captured from the build this run is testing."""
    here = ctx.cfg.build_sha
    assert here, "compare refused: this instance records no buildSha, so it cannot be told apart from the other build"
    try:
        with open(path, encoding="utf-8") as f:
            base = json.load(f)
    except (OSError, ValueError) as ex:
        raise AssertionError(f"compare refused: cannot read {path!r}: {describe(ex)}") from ex
    assert isinstance(base, dict) and base.get("format") == FORMAT and isinstance(base.get("elements"), dict), \
        f"compare refused: {path!r} is not a test_p0_01b_appearance evidence file of format {FORMAT}"
    assert base.get("complete") is True and not base.get("aborted"), \
        f"compare refused: {path!r} comes from an unfinished run (complete={base.get('complete')!r}, aborted={base.get('aborted')!r})"
    other = base.get("buildSha")
    assert other, f"compare refused: {path!r} records no buildSha"
    assert other != here, f"compare refused: {path!r} was captured from this very build ({here[:7]}); compare a DIFFERENT build"
    return base


def diff_captures(base, head):
    """-> (differences, rawStyleOnly, screenshotsDiffer)."""
    diffs, raw_only, shots = [], [], []
    if base.get("actors") != head.get("actors"):
        diffs.append(f"actors differ (the pages were opened by different personas): {base.get('actors')!r} -> {head.get('actors')!r}")
    be, he = base["elements"], head["elements"]
    for key in sorted(set(be) | set(he)):
        if key.startswith(RETIRED_GROUPS):       # a sink P0-02 removed: a capture of a build from before P0-02 still holds it
            continue
        b, h = be.get(key), he.get(key)
        if b is None or h is None:
            diffs.append(f"{key}: element present on one build only (base {'yes' if b else 'no'}, head {'yes' if h else 'no'})")
            continue
        for field in ("label", "target"):
            if b.get(field) != h.get(field):
                diffs.append(f"{key}: {field} {b.get(field)!r} -> {h.get(field)!r}")
        if not (b.get("target") and h.get("target")):
            continue
        for prop in PROPS:
            if b["props"].get(prop) != h["props"].get(prop):
                diffs.append(f"{key}: computed {prop} {b['props'].get(prop)!r} -> {h['props'].get(prop)!r}")
        for var in VARS:
            if b["vars"].get(var) != h["vars"].get(var):
                diffs.append(f"{key}: custom property {var} {b['vars'].get(var)!r} -> {h['vars'].get(var)!r}")
        if b.get("borderColor") != h.get("borderColor"):
            diffs.append(f"{key}: computed border-color {b.get('borderColor')!r} -> {h.get('borderColor')!r}")
        if b.get("dataColor") != h.get("dataColor"):
            diffs.append(f"{key}: data-color {b.get('dataColor')!r} -> {h.get('dataColor')!r}")
        if norm_style(b.get("style")) != norm_style(h.get("style")):
            diffs.append(f"{key}: inline style {b.get('style')!r} -> {h.get('style')!r}")
        elif b.get("style") != h.get("style"):
            raw_only.append(f"{key}: {b.get('style')!r} -> {h.get('style')!r}")
        bs, hs = b.get("shot") or {}, h.get("shot") or {}
        if bs.get("sha256") != hs.get("sha256") or bs.get("skipped") != hs.get("skipped"):
            shots.append(f"{key}: base {bs.get('file') or bs.get('skipped')} {str(bs.get('sha256'))[:12]} -> head {hs.get('file') or hs.get('skipped')} {str(hs.get('sha256'))[:12]}")
    return diffs, raw_only, shots


# ----------------------------------------------------------------------------------------------------------------- fixtures
def snapshot_colors(ids):
    """The valid colors the frozen snapshot already holds (no fixture): the custom duty type, the molecule's HOME / OFFLINE shift types and
    the job types.  Raises when the snapshot no longer holds them (the test would prove nothing)."""
    hexp = "#" + "[0-9A-Fa-f]" * 6                     # GLOB pattern of a strict #RRGGBB
    duty = db.q("SELECT TypeValue, NameEn, Color FROM OnDutyTypeConfigs WHERE IsActive = 1 AND NameEn NOT LIKE 'QA-%' AND length(Color) = 7 AND Color GLOB ? "
                "ORDER BY TypeValue LIMIT 1", (hexp,))
    assert duty, "the snapshot holds no active custom duty type with a strict #RRGGBB color"
    shifts = {}
    for key in ("HOME", "OFFLINE"):
        rows = db.q("SELECT Id, RowColor FROM ShiftTypes WHERE MoleculeId = ? AND Key = ? AND JobTypeId IS NULL AND length(RowColor) = 7 AND RowColor GLOB ?",
                    (ids.mol, key, hexp))
        assert rows, f"the snapshot holds no {key} shift type with a strict #RRGGBB RowColor in molecule {ids.mol}"
        shifts[key] = {"id": rows[0]["Id"], "color": rows[0]["RowColor"]}
    jobs = [{"name": r["Name"], "color": r["Color"]} for r in db.q(
        "SELECT Name, Color FROM JobTypes WHERE IsActive = 1 AND length(Color) = 7 AND Color GLOB ? ORDER BY Id", (hexp,))]
    assert jobs, "the snapshot holds no active job type with a strict #RRGGBB color"
    return {"duty": {"typeValue": duty[0]["TypeValue"], "name": duty[0]["NameEn"], "color": duty[0]["Color"]}, "shifts": shifts, "jobs": jobs}


def leftover_counts():
    return {table: db.count(table, f"{col} LIKE ?", (PREFIX + "%",)) for table, col in NAME_COLUMNS.items()}


def insert_fixtures(ids, fx):
    """INSERT one QA row of each kind that the snapshot has no valid color for (test DB only, one ``db.fixture_write`` per row); ids go into
    ``fx`` as they are created so an aborted run's evidence shows how far it got.

    NOTE: the INSERT column lists mirror the schema at the head of this branch (the same lists as ``test_p0_01b_color_sinks``); a NOT NULL
    column that a later migration adds without a default must be added here."""
    created_at = now_text()
    top_tv = db.scalar("SELECT COALESCE(MAX(TypeValue), 0) FROM OnDutyTypeConfigs") or 0
    fx["dutyTypeValue"] = max(top_tv, 9000) + 1
    _, fx["duty"] = db.fixture_write(
        "INSERT INTO OnDutyTypeConfigs (TypeValue, NameEn, NameHe, Icon, Color, IsActive, CreatedAt, CreatedBy, RequiresOfficerRank) "
        "VALUES (?, ?, ?, 'shield-check', ?, 1, ?, 0, 0)",
        (fx["dutyTypeValue"], f"{PREFIX}ap-duty", f"{PREFIX}ap-duty-he", FIXTURE_COLORS["duty"], created_at), label=LABEL)
    top_tab = db.scalar("SELECT COALESCE(MAX(SortOrder), 0) FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt)) or 0
    _, fx["shiftcat"] = db.fixture_write(
        "INSERT INTO ShiftCategories (MoleculeId, Name, DisplayName, SortOrder, IsActive, Color, CreatedAt) VALUES (?, ?, ?, 9000, 1, ?, ?)",
        (ids.mol, f"{PREFIX}ap-cat", f"{PREFIX}ap-cat", FIXTURE_COLORS["shiftcat"], created_at), label=LABEL)
    _, fx["shifttype"] = db.fixture_write(
        "INSERT INTO ShiftTypes (AreaId, CategoryId, CompanyId, CountsTowardHourLimits, EligibleCompanyIds, \"End\", IsBlocking, JobTypeId, \"Key\", MoleculeId, "
        "NameEn, NameHe, NameKey, RequiresOfficerRank, RowColor, Scope, ShiftGroupingId, \"Start\", TechShiftType) "
        "VALUES (NULL, ?, NULL, 0, NULL, '10:00', 0, ?, 'QAP001B_AP', ?, ?, ?, NULL, 0, ?, 1, NULL, '09:00', NULL)",
        (fx["shiftcat"], ids.jt, ids.mol, f"{PREFIX}ap-shift", f"{PREFIX}ap-shift-he", FIXTURE_COLORS["shifttype"]), label=LABEL)
    _, fx["chorecat"] = db.fixture_write(
        "INSERT INTO ChoreCategories (MoleculeId, Name, DisplayName, NameEn, NameHe, Color, SortOrder, IsActive, CreatedAt) VALUES (?, ?, ?, ?, ?, ?, 9000, 1, ?)",
        (ids.mol, f"{PREFIX}ap-ccat", f"{PREFIX}ap-ccat", f"{PREFIX}ap-ccat", f"{PREFIX}ap-ccat-he", FIXTURE_COLORS["chorecat"], created_at), label=LABEL)
    _, fx["choretype"] = db.fixture_write(
        "INSERT INTO ChoreTypes (ChoreCategoryId, Color, CreatedAt, CreatedByUserId, DefaultWeightMinutes, DisplayName, IsActive, MoleculeId, Name, "
        "NameEn, NameHe, SortOrder) VALUES (?, ?, ?, ?, NULL, ?, 1, ?, ?, ?, ?, 9000)",
        (fx["chorecat"], FIXTURE_COLORS["choretype"], created_at, ids.subject, f"{PREFIX}ap-chore", ids.mol, f"{PREFIX}ap-chore",
         f"{PREFIX}ap-chore", f"{PREFIX}ap-chore-he"), label=LABEL)
    _, fx["tab"] = db.fixture_write(
        "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) VALUES (?, ?, ?, ?, 1, ?, ?, 1, ?)",
        (ids.mol, ids.jt, f"{PREFIX}ap-tab", f"{PREFIX}ap-tab-he", FIXTURE_COLORS["tab"], top_tab + 1, created_at), label=LABEL)
    # the subject user is a member of the QA chore category: that is what makes the Chores category group appear (no text column: the label rides in a comment)
    db.fixture_write(f"INSERT INTO UserChoreCategories (UserId, ChoreCategoryId) VALUES (?, ?) /* {LABEL} */", (ids.subject, fx["chorecat"]), label=LABEL)


def remove_fixtures(notes):
    """Delete every QA row of this test (child rows first) -> {table: remaining rows} (all must be 0)."""
    steps = [
        ("DELETE FROM OnDutyTypeConfigs WHERE NameEn LIKE ?", PREFIX + "%"),
        ("DELETE FROM UserChoreCategories WHERE ChoreCategoryId IN (SELECT Id FROM ChoreCategories WHERE Name LIKE ?)", PREFIX + "%"),
        ("DELETE FROM ShiftTypes WHERE NameEn LIKE ?", PREFIX + "%"),
        ("DELETE FROM ChoreTypes WHERE Name LIKE ?", PREFIX + "%"),
        ("DELETE FROM ChoreCategories WHERE Name LIKE ?", PREFIX + "%"),
        ("DELETE FROM ShiftCategories WHERE Name LIKE ?", PREFIX + "%"),
        ("DELETE FROM ShiftTabs WHERE NameEn LIKE ?", PREFIX + "%"),
    ]
    for sql, arg in steps:
        try:
            db.fixture_write(sql, (arg,), label=LABEL)
        except Exception as ex:  # noqa: BLE001 - recorded; the remaining deletes still run and the count reports what is left
            notes.append(f"cleanup step failed: {sql[:60]}...: {describe(ex)}")
    return leftover_counts()


# ----------------------------------------------------------------------------------------------------------------- capture
class State:
    def __init__(self, ctx):
        self.ctx = ctx
        self.sha = (ctx.cfg.build_sha or "unknown")[:7]
        self.elements = {}
        self.actors = {}
        self.pages = {}
        self.problems = []
        self.notes = []
        self._pages = {}
        self.page_errors = []

    def problem(self, where, text):
        self.problems.append(f"{where}: {text}")

    def page_for(self, persona):
        if persona not in self._pages:
            _, page = self.ctx.login(persona)
            page.on("pageerror", lambda e: self.page_errors.append(f"{persona}: {e}"))
            self._pages[persona] = page
        return self._pages[persona]

    def visit(self, name, path, personas):
        """Open ``path`` as the first persona that gets the page (HTTP 200, no redirect, the page's ready marker) -> page or None."""
        want = ui.path_of(path)
        tried = []
        for persona in personas:
            page = self.page_for(persona)
            resp = ui.goto(page, path, expect_ok=False)
            status = resp.status if resp is not None else None
            landed = ui.path_of(page.url)
            ready = bool(status == 200 and landed == want and page.evaluate(READY_JS[name]))
            tried.append({"persona": persona, "status": status, "landed": landed, "ready": ready})
            if ready:
                self.actors[name] = persona
                self.pages[name] = {"path": path, "tried": tried}
                return page
        self.pages[name] = {"path": path, "tried": tried}
        self.problem(f"page/{name}", f"no persona could open {path} ({tried!r}): its sinks were NOT captured")
        return None


def reveal_all(page):
    """Reveal every lazy row (``calendar-lazy-rows.js``); -> True when none is left hidden."""
    for _ in range(8):
        last = page.evaluate(LAST_HIDDEN_JS)
        if not last:
            return True
        ui.reveal_row(page, last)
    return not page.evaluate(LAST_HIDDEN_JS)


def shoot(st, page, group, sel, inner, idx):
    """Element screenshot of item ``idx`` (its colored element) -> {file, sha256} or {skipped: reason}."""
    loc = page.locator(sel).nth(idx)
    if inner:
        loc = loc.locator(inner).first
    if not loc.is_visible():
        return {"skipped": "not visible"}
    loc.evaluate("e => e.scrollIntoView({ block: 'center', inline: 'nearest' })")
    path = os.path.join(common.evid_dir(), f"p0_01b_{st.sha}_{group}_{idx}.png")
    loc.screenshot(path=path, animations="disabled", caret="hide")
    return {"file": os.path.basename(path), "sha256": sha256_file(path)}


def capture_page(st, name, page):
    if name in CALENDAR_PAGES and not reveal_all(page):
        st.problem(f"page/{name}", "lazy rows could not all be revealed")
    for group, sel, inner, up, want_shot in PAGES[name]:
        recs = page.evaluate(PROBE_JS, {"sel": sel, "inner": inner, "up": up, "props": PROPS, "vars": VARS})
        for rec in recs:
            if want_shot and rec["target"]:
                rec["shot"] = shoot(st, page, group, sel, inner, rec["idx"])
            st.elements[f"{group}[{rec['idx']}]"] = dict(rec, group=group)
        if not recs:
            st.problem(group, f"no element matched {sel!r} on {name}: the sink was not captured")


# ----------------------------------------------------------------------------------------------------------------- the single-build expectations
def field_of(rec, field):
    if not rec.get("target"):
        return None
    if field.startswith("var:"):
        return (rec["vars"].get(field[4:]) or "").lower()
    if field == "data":
        return (rec.get("dataColor") or "").lower()
    return {"bg": rec["props"]["backgroundColor"], "color": rec["props"]["color"], "bisc": rec["props"]["borderInlineStartColor"]}[field]


def expect(st, group, field, hex_color, ident=None, label=None):
    """Some element of ``group`` (with this ident / a label containing ``label``) must carry ``hex_color`` in ``field``."""
    want = hex_color.lower() if (field.startswith("var:") or field == "data") else rgb(hex_color)
    for rec in st.elements.values():
        if rec["group"] != group:
            continue
        if ident is not None and rec.get("ident") != ident:
            continue
        if label is not None and label.lower() not in (rec.get("label") or "").lower():
            continue
        if field_of(rec, field) == want:
            return
    where = f"ident={ident!r} " if ident is not None else ""
    where += f"label~{label!r} " if label is not None else ""
    st.problem(f"expect/{group}", f"no element {where}shows {field} = {want} (the sink does not render the stored valid color {hex_color})")


def check_expectations(st, fx, snap):
    duty, shifts = snap["duty"], snap["shifts"]
    for tv, color in BUILTIN_DUTY.items():
        expect(st, "oncall-row", "var:--row-color", color, ident=f"dutytype-{tv}")
        expect(st, "oncall-legend", "bg", color)
    expect(st, "oncall-row", "var:--row-color", duty["color"], ident=f"dutytype-{duty['typeValue']}")
    fdt = f"dutytype-{fx['dutyTypeValue']}"
    expect(st, "oncall-row", "var:--row-color", FIXTURE_COLORS["duty"], ident=fdt)
    expect(st, "oncall-legend", "bg", FIXTURE_COLORS["duty"], label=f"{PREFIX}ap-duty")
    expect(st, "shifts-duty-option", "data", FIXTURE_COLORS["duty"], label=f"{PREFIX}ap-duty")
    expect(st, "config-icon", "color", FIXTURE_COLORS["duty"], label=f"{PREFIX}ap-duty")
    expect(st, "config-badge", "bg", FIXTURE_COLORS["duty"], label=f"{PREFIX}ap-duty")
    expect(st, "dutytypes-swatch", "bg", FIXTURE_COLORS["duty"], label=f"{PREFIX}ap-duty")
    expect(st, "shifts-row", "var:--row-color", shifts["HOME"]["color"], ident=f"shift-{shifts['HOME']['id']}")
    expect(st, "shifts-row", "var:--row-color", shifts["OFFLINE"]["color"], ident=f"shift-{shifts['OFFLINE']['id']}")
    expect(st, "shifts-row", "var:--row-color", FIXTURE_COLORS["shifttype"], ident=f"shift-{fx['shifttype']}")
    expect(st, "shifts-group", "var:--group-color", FIXTURE_COLORS["shiftcat"], ident=f"category-{fx['shiftcat']}")
    expect(st, "shifts-group", "bisc", FIXTURE_COLORS["shiftcat"], ident=f"category-{fx['shiftcat']}")
    expect(st, "chores-group", "var:--group-color", FIXTURE_COLORS["chorecat"], ident=f"chorecategory-{fx['chorecat']}")
    expect(st, "chores-group", "bisc", FIXTURE_COLORS["chorecat"], ident=f"chorecategory-{fx['chorecat']}")
    expect(st, "chores-legend", "bg", FIXTURE_COLORS["choretype"], label=f"{PREFIX}ap-chore")
    expect(st, "chores-option", "data", FIXTURE_COLORS["choretype"], label=f"{PREFIX}ap-chore")
    expect(st, "shifts-chore-option", "data", FIXTURE_COLORS["choretype"], label=f"{PREFIX}ap-chore")
    expect(st, "shifts-duty-option", "data", duty["color"])
    expect(st, "config-icon", "color", duty["color"])
    expect(st, "config-badge", "bg", duty["color"])
    expect(st, "blueprints-dot", "bg", FIXTURE_COLORS["shiftcat"], ident=str(fx["shiftcat"]))
    expect(st, "blueprints-data-color", "data", FIXTURE_COLORS["shiftcat"], ident=str(fx["shiftcat"]))
    expect(st, "choretypes-category-dot", "bg", FIXTURE_COLORS["chorecat"], ident=f"cat-row-{fx['chorecat']}")
    expect(st, "choretypes-type-dot", "bg", FIXTURE_COLORS["choretype"], ident=f"row-{fx['choretype']}")
    expect(st, "dutytypes-swatch", "bg", duty["color"])
    for job in snap["jobs"]:
        expect(st, "jobtypes-swatch", "bg", job["color"])
        expect(st, "jobtypes-data-color", "data", job["color"])
    expect(st, "tabs-pill-dot", "bg", FIXTURE_COLORS["tab"], label=f"{PREFIX}ap-tab")
    expect(st, "tabs-table-dot", "bg", FIXTURE_COLORS["tab"], label=f"{PREFIX}ap-tab")
    expect(st, "tabs-data-color", "data", FIXTURE_COLORS["tab"], label=f"{PREFIX}ap-tab")
    for key, rec in st.elements.items():
        if rec.get("target") and rec["props"]["outlineStyle"] != "none":
            st.problem(key, f"computed outline-style is {rec['props']['outlineStyle']!r}: a valid color must not draw an outline")


# ----------------------------------------------------------------------------------------------------------------- the test
def run(ctx):
    """FX-6: the legacy steps below need ``FF_CALENDAR_ANNOTATIONS`` OFF (the release seed ships it ON): ``legacy_switch`` flips it for the run and puts it back."""
    with legacy_switch.switch_off(ctx):
        return _run(ctx)


def _run(ctx):
    cmp_path = ctx.args.get("compare")
    base = load_base(ctx, cmp_path) if cmp_path else None          # refusals happen here, before any write
    st = State(ctx)
    ev = {"format": FORMAT, "complete": False, "aborted": None, "buildSha": ctx.cfg.build_sha, "build": st.sha, "label": LABEL,
          "fixtureColors": FIXTURE_COLORS, "fixtures": {}}
    result = {"build": st.sha}
    try:
        ids = scn.Ids()
        window = db.clean_window(weeks=2)
        start = window.d(0)
        ev["window"] = window.record()
        snap = snapshot_colors(ids)
        ev["snapshotColors"] = snap
        pre = leftover_counts()
        if any(pre.values()):                # nothing was written and the rows are not ours: no cleanup
            raise AssertionError(f"this database already holds {PREFIX} rows ({pre!r}): run the test on a FRESH copy (run_isolated.ps1)")
        before = db.table_digests(TABLES)
        try:
            insert_fixtures(ids, ev["fixtures"])
            for name in PAGES:
                personas = [PERSONA] if name in CALENDAR_PAGES else list(ADMIN_PERSONAS)
                try:
                    page = st.visit(name, page_path(name, ids, start), personas)
                    if page is not None:
                        capture_page(st, name, page)
                except Exception as ex:  # noqa: BLE001 - recorded as a problem of this page; the other pages still run
                    st.problem(f"{name}/raised", describe(ex))
            check_expectations(st, ev["fixtures"], snap)
        finally:
            try:
                ev["cleanup"] = remove_fixtures(st.notes)
            finally:
                ev["digestDiff"] = db.diff_digests(before, db.table_digests(TABLES))
        if any(ev["cleanup"].values()):
            st.problem("cleanup", f"fixtures remain: {ev['cleanup']!r}")
        if ev["digestDiff"]:
            st.problem("cleanup", f"the digest of the touched tables differs after cleanup: {ev['digestDiff']!r}")
        if st.page_errors:
            st.problem("page", f"{len(st.page_errors)} uncaught JavaScript error(s): {st.page_errors[:3]!r}")
        ev["complete"] = True
        ev["elements"], ev["actors"], ev["pages"] = st.elements, st.actors, st.pages
        ev["elementCount"] = len(st.elements)
        ev["screenshots"] = sum(1 for r in st.elements.values() if (r.get("shot") or {}).get("sha256"))
        ev["screenshotsSkipped"] = sorted(k for k, r in st.elements.items() if (r.get("shot") or {}).get("skipped"))
        result.update(elements=len(st.elements), screenshots=ev["screenshots"], actors=st.actors, cleanup=ev["cleanup"], digestDiff=ev["digestDiff"])
        if base is not None:
            diffs, raw_only, shots = diff_captures(base, ev)
            ev["comparedWith"] = {"buildSha": base["buildSha"], "file": cmp_path, "differences": len(diffs), "rawStyleOnlyDifferences": raw_only,
                                  "screenshotsDiffer": shots, "elementsCompared": len(set(base["elements"]) & set(st.elements))}
            result["comparedWith"] = ev["comparedWith"]
            for d in diffs[:80]:
                st.problem(f"differs from {base['buildSha'][:7]}", d)
            if shots:
                st.notes.append(f"{len(shots)} element screenshot(s) differ from {base['buildSha'][:7]} (computed styles: {len(diffs)} difference(s)): {shots[:10]!r}")
    except BaseException as ex:  # noqa: BLE001 - recorded in the evidence, then re-raised (an aborted run still fails)
        ev["aborted"] = describe(ex)
        if ex.__context__ is not None:
            ev["abortedContext"] = describe(ex.__context__)
        raise
    finally:
        ev["pageErrors"] = st.page_errors[:20]
        ev["notes"] = st.notes
        ev["problems"] = st.problems
        ev["evidenceJson"] = ctx.save("appearance", ev)
        ctx.notes.extend(st.notes)
    result["evidenceJson"] = ev["evidenceJson"]
    assert not st.problems, f"{len(st.problems)} problem(s) on build {st.sha}:\n  - " + "\n  - ".join(st.problems[:80])
    return result
