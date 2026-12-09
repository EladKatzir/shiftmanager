"""P0-01b (always on): a stored color reaches inline CSS only as a strict ``#RRGGBB``, at every sink.

Opt-in (``DEFAULT = False``): it writes fixtures into the isolated DB.  RED on a build without P0-01b (``run_isolated.ps1 -Build 4325cff``),
GREEN on a build with it (``-Build <head>``); each run needs a FRESH copy (the test refuses a copy that already holds ``QA-P001B-`` rows).

Fixtures (test DB only, through ``db.fixture_write`` / ``db.fixture_insert_many``; every row is labelled ``QA-P001B-<kind>-<key>``): per payload
key one on-duty type, one shift category + one shift type (row color, in that category), one chore category + one chore type (+ a membership of
the subject user in the category, which makes the Chores category group appear), one (inactive) job type and one calendar tab.  The payloads are the
BV-04 one (``red; outline:4px dashed``), ``}``, ``url(``, quotes, Hebrew, a named color, a 3-digit hex, a valid hex followed by a smuggled
declaration, a payload with ``url(//...)`` and one valid ``#1E88E5`` control.

Sinks checked (page / selector / fallback), every one against every payload; the inline style must hold no fragment of the payload, the computed
``outline-style`` must be ``none``, the sink must show its documented fallback, a valid control must render exactly, and the page must answer 200:

  S1  ``--row-color``    On-Call duty rows (``tr[data-row-id=dutytype-N]``) and Shifts rows (``tr[data-row-id=shift-N]``)  -> no declaration
  S2  ``--group-color``  Chores category groups and Shifts category groups (``tr.excel-calendar__group-header > td``)       -> no declaration
  S3  On-Call legend dot                                                                                                   -> no inline style
  S4  /Admin/Config on-duty type icon (``color:``) and badge (``background:`` + white text)                                -> no inline style
  S5  Chores legend dot (default ``#6B7280``) and the distinct ``chore-pattern-0..5`` classes
  S6  /Owner/Blueprints category dot (default ``#888``) and the rename button's ``data-color``
  S7  the quick-entry ``<option data-color>`` of Chores (default ``#6B7280``), On-Call and Shifts, AND the real JS sink: Quick Entry is driven on
      Chores and On-Call and the color dot of the dropdown item (``calendar-quick-entry.js`` writes the item color into ``style.cssText``) is read
  S8  admin swatches: /Admin/Organization/ChoreTypes (category dot, type dot), DutyTypes (``_ColorSwatch``), JobTypes (``_ColorSwatch`` and
      ``data-color``), Tabs (``data-color``)

Then the client collapse path of a group that holds a colored row (R56 / R58: the server-collapsed path has no producer, so it cannot be
reached; only the Shifts page loads ``excel-calendar-groups.js``): collapse by the group header -> the colored row is hidden; reload -> the
persisted collapse hides it again; expand -> it is shown and its ``--row-color`` is unchanged.  Whether a lazy-row reveal
(``calendar-lazy-rows.js``) shows rows of a collapsed group is RECORDED on the Shifts by-person view (more than 50 rows), never asserted.

Cleanup: every fixture row is deleted again; the test fails if a ``QA-P001B-`` row remains or if the digest of the touched tables differs.
Run with ``run_e2e.py --only test_p0_01b_color_sinks`` (or ``--tag p0-01b``), never before a baseline capture on the same copy.
"""
import re
import time

import common
import db
import scn
import ui

TAGS = ("p0-01b", "security", "css")
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA                                        # the calendars: the molecule admin (assigner)
ADMIN_PERSONAS = (common.DEFAULT_PERSONA, "areaadmin", common.OWNER_PERSONA, "kabar_tzafona")   # the admin pages: first one that gets in

LABEL = "QA-P001B"            # the label of every fixture write; every fixture row name starts with LABEL + "-"
PREFIX = LABEL + "-"

# (key, stored color).  ``valid`` is the control; every other value must never reach CSS.
PAYLOADS = [
    ("inj", "red; outline:4px dashed"),                                 # the BV-04 payload, verbatim
    ("brace", "}"),
    ("url", "url("),
    ("quotes", "\"q\" 'q'"),
    ("hebrew", "אדום;outline:2px solid blue"),
    ("named", "red"),                                                   # a legacy non-hex color
    ("short", "#fff"),                                                  # 3-digit hex is not the strict #RRGGBB
    ("smuggle", "#112233;outline:4px dashed"),                          # a valid hex followed by a smuggled declaration
    ("imgurl", "red;background-image:url(//evil.invalid/x.png)"),
    ("valid", "#1E88E5"),                                               # control: must render exactly
]
KEYS = [k for k, _ in PAYLOADS]
COLOR = dict(PAYLOADS)
VALID_HEX = "#1E88E5"
VALID_RGB = "rgb(30, 136, 229)"
CHORE_DEFAULT = "#6B7280"
CHORE_DEFAULT_RGB = "rgb(107, 114, 128)"
BLUEPRINT_DEFAULT = "#888"

# A fragment of any payload (checked case-insensitively on every inline style and data-color value the sinks produce).
FRAGMENTS = [r"outline", r"url\(", r"\}", r"dashed", r"evil", r"solid", r"\bblue\b", r"\bred\b", r"[\"']", r"[֐-׿]"]
# Fragments that exist nowhere in a legitimate style / data-color of the app: scanned over EVERY such attribute of every visited page.
PAGE_MARKERS = ["4px dashed", "evil.invalid", "solid blue", "אדום"]

TABLES = ["OnDutyTypeConfigs", "ShiftCategories", "ShiftTypes", "ChoreCategories", "ChoreTypes", "UserChoreCategories", "JobTypes", "ShiftTabs"]
NAME_COLUMNS = {"OnDutyTypeConfigs": "NameEn", "ShiftCategories": "Name", "ShiftTypes": "NameEn", "ChoreCategories": "Name",
                "ChoreTypes": "Name", "JobTypes": "Name", "ShiftTabs": "NameEn"}

# ----------------------------------------------------------------------------------------------------------------- page JS
SPECS_JS = r"""(specs) => specs.map(s => {
  let cands = Array.from(document.querySelectorAll(s.sel));
  if (s.re) { const re = new RegExp(s.re); cands = cands.filter(c => re.test(c.textContent || '')); }
  if (cands.length !== 1) return { found: false, count: cands.length };
  const c = cands[0];
  const t = s.inner ? c.querySelector(s.inner) : c;
  if (!t) return { found: true, count: 1, target: false };
  const o = { found: true, count: 1, target: true, attrs: {}, outline: getComputedStyle(t).outlineStyle,
              bg: getComputedStyle(t).backgroundColor, cls: t.getAttribute('class') };
  for (const a of (s.attrs || [])) o.attrs[a] = t.hasAttribute(a) ? t.getAttribute(a) : null;
  return o;
})"""

MARKER_SCAN_JS = r"""(markers) => {
  const bad = [];
  for (const e of document.querySelectorAll('[style], [data-color]')) {
    for (const a of ['style', 'data-color']) {
      const v = e.getAttribute(a);
      if (v && markers.some(m => v.toLowerCase().indexOf(m.toLowerCase()) !== -1)) bad.push({ tag: e.tagName, attr: a, value: v.slice(0, 160) });
    }
  }
  return bad;
}"""

LEGEND_JS = r"""() => Array.from(document.querySelectorAll('.cal-toolbar__legend-item')).map(e => {
  const dot = e.querySelector('.cal-toolbar__legend-color');
  return { label: (e.textContent || '').replace(/\s+/g, ' ').trim(), cls: dot ? dot.getAttribute('class') : null };
})"""

QE_ITEM_JS = r"""(label) => Array.from(document.querySelectorAll('.quick-entry-dropdown .quick-entry-item'))
  .filter(el => (el.textContent || '').indexOf(label) !== -1)
  .map(el => {
    const first = el.children[0];
    const dot = first && first.tagName === 'SPAN' && (first.textContent || '') === '' ? first : null;
    return { text: (el.textContent || '').trim(), dot: !!dot, style: dot ? dot.getAttribute('style') : null,
             bg: dot ? getComputedStyle(dot).backgroundColor : null, outline: dot ? getComputedStyle(dot).outlineStyle : null };
  })"""

ROWS_JS = r"""() => {
  const rows = Array.from(document.querySelectorAll('.excel-calendar__table tbody tr[data-row-id]'));
  return { rows: rows.length, lazyHidden: rows.filter(r => r.classList.contains('calendar-lazy-hidden')).length,
           firstUserRow: (rows.find(r => /^user-/.test(r.getAttribute('data-row-id'))) || {getAttribute: () => null}).getAttribute('data-row-id') };
}"""

ROW_STATE_JS = r"""(rowId) => {
  const r = document.querySelector('tr[data-row-id="' + rowId + '"]');
  if (!r) return null;
  const cs = getComputedStyle(r);
  return { styleAttr: r.getAttribute('style'), display: cs.display, rowColorComputed: cs.getPropertyValue('--row-color').trim(),
           rowColorInline: r.style.getPropertyValue('--row-color').trim() };
}"""


# ----------------------------------------------------------------------------------------------------------------- helpers
def norm_style(s):
    """``'background-color: #1E88E5 ;'`` -> ``'background-color:#1e88e5'`` (whitespace, a trailing ';' and case are layout, not content)."""
    return re.sub(r"\s+", "", s or "").rstrip(";").lower()


def label_re(prefix, key):
    """Regex source that matches the name of one fixture row in either language and nothing else (``-he`` is the Hebrew name)."""
    return re.escape(f"{PREFIX}{prefix}-{key}") + r"(?:-he)?(?![A-Za-z0-9-])"


def now_text():
    return time.strftime("%Y-%m-%d %H:%M:%S")


def sink_fragments(value):
    """The fragments of a payload found in ``value`` (empty list = none)."""
    return [f for f in FRAGMENTS if value and re.search(f, value, re.IGNORECASE)]


class Run:
    """The state of one run: problems, evidence, pages by persona."""

    def __init__(self, ctx):
        self.ctx = ctx
        self.problems = []
        self.evidence = {"sinks": {}, "pages": {}, "actors": {}, "pageMarkers": {}, "qe": {}}
        self.notes = []
        self.console = []
        self.page_errors = []
        self._pages = {}
        self.sha = (ctx.cfg.build_sha or "unknown")[:7]

    def page_for(self, persona):
        if persona not in self._pages:
            _, page = self.ctx.login(persona)
            page.on("console", lambda m: self.console.append(m.text) if m.type == "error" else None)
            page.on("pageerror", lambda e: self.page_errors.append(f"{persona}: {e}"))
            self._pages[persona] = page
        return self._pages[persona]

    def problem(self, sink, text):
        self.problems.append(f"{sink}: {text}")

    def visit(self, name, path, personas, ready_js=None, shot=True):
        """Open ``path`` as the first persona that gets the page (HTTP 200, no redirect, ``ready_js`` true).  -> (page, persona) or (None, None)."""
        want = ui.path_of(path)
        tried = []
        for persona in personas:
            page = self.page_for(persona)
            resp = ui.goto(page, path, expect_ok=False)
            status = resp.status if resp is not None else None
            landed = ui.path_of(page.url)
            ready = bool(page.evaluate(ready_js)) if (status == 200 and landed == want and ready_js) else (status == 200 and landed == want)
            tried.append({"persona": persona, "status": status, "landed": landed, "ready": ready})
            if ready:
                self.evidence["actors"][name] = persona
                self.evidence["pages"][name] = {"path": path, "tried": tried}
                if shot:
                    ui.shot(page, f"p0_01b_{self.sha}_{name}")
                bad = page.evaluate(MARKER_SCAN_JS, PAGE_MARKERS)
                self.evidence["pageMarkers"][name] = bad
                for b in bad:
                    self.problem(f"page/{name}", f"a payload fragment reached an inline {b['attr']}: <{b['tag']}> {b['value']!r}")
                return page, persona
        self.evidence["pages"][name] = {"path": path, "tried": tried}
        self.problem(f"page/{name}", f"no persona could open {path} ({tried!r}) - its sinks were NOT driven")
        return None, None

    def specs(self, page, sink, specs):
        """Evaluate the specs ([{key, sel, re?, inner?, attrs?}]) on ``page``.  -> {key: record}"""
        results = page.evaluate(SPECS_JS, specs)
        out = {}
        for s, r in zip(specs, results):
            out[s["key"]] = r
            self.evidence["sinks"].setdefault(sink, {})[s["key"]] = r
        return out

    # --- the checks -------------------------------------------------------------------------------------------------
    def check_style(self, sink, recs, expected_for, attr="style", norm=norm_style, absent_ok=False):
        """Each record's ``attr`` must equal ``expected_for(key)`` (normalized), hold no payload fragment, and its computed outline must be none.
        ``expected_for`` returns ``None`` when the whole element must be absent (``absent_ok``: the dot of ChoreTypes for an invalid color)."""
        for key in KEYS:
            r = recs.get(key)
            want = expected_for(key)
            if r is None or not r.get("found"):
                self.problem(sink, f"{key}: sink element not found (matches: {None if r is None else r.get('count')}) - the probe would prove nothing")
                continue
            if want is None:
                if r.get("target"):
                    self.problem(f"{sink}", f"{key}: stored color {COLOR[key]!r} still renders an element ({r['attrs']!r})")
                continue
            if not r.get("target"):
                self.problem(sink, f"{key}: the element inside the row is missing (stored color {COLOR[key]!r})")
                continue
            raw = r["attrs"].get(attr)
            frags = sink_fragments(raw)
            if frags:
                self.problem(sink, f"{key}: {attr} {raw!r} holds payload fragment(s) {frags!r} (stored color {COLOR[key]!r})")
            if norm(raw) != norm(want):
                self.problem(sink, f"{key}: {attr} is {raw!r}, expected {want!r} (stored color {COLOR[key]!r})")
            if r.get("outline") != "none":
                self.problem(sink, f"{key}: computed outline-style is {r.get('outline')!r}, expected 'none' (stored color {COLOR[key]!r})")


# ----------------------------------------------------------------------------------------------------------------- fixtures
def insert_fixtures(ids):
    """INSERT every QA row (test DB only).  -> the ids of what was created."""
    created_at = now_text()
    fx = {"duty": {}, "shiftcat": {}, "shifttype": {}, "chorecat": {}, "choretype": {}, "jobtype": {}, "tab": {}}
    top_tv = db.scalar("SELECT COALESCE(MAX(TypeValue), 0) FROM OnDutyTypeConfigs") or 0
    tv0 = max(top_tv, 9000) + 1
    top_tab = db.scalar("SELECT COALESCE(MAX(SortOrder), 0) FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt)) or 0
    for n, (key, color) in enumerate(PAYLOADS):
        order = 9000 + n
        # on-duty type: a row of the On-Call calendar, a legend dot, an option, an admin row
        _, rid = db.fixture_write(
            "INSERT INTO OnDutyTypeConfigs (TypeValue, NameEn, NameHe, Icon, Color, IsActive, CreatedAt, CreatedBy, RequiresOfficerRank) "
            "VALUES (?, ?, ?, 'shield-check', ?, 1, ?, 0, 0)",
            (tv0 + n, f"{PREFIX}duty-{key}", f"{PREFIX}duty-{key}-he", color, created_at), label=LABEL)
        fx["duty"][key] = {"id": rid, "typeValue": tv0 + n}
        # shift category + a shift type in it (the by-shift Shifts calendar: a group band and a row)
        _, cid = db.fixture_write(
            "INSERT INTO ShiftCategories (MoleculeId, Name, DisplayName, SortOrder, IsActive, Color, CreatedAt) VALUES (?, ?, ?, ?, 1, ?, ?)",
            (ids.mol, f"{PREFIX}cat-{key}", f"{PREFIX}cat-{key}", order, color, created_at), label=LABEL)
        fx["shiftcat"][key] = cid
        _, sid = db.fixture_write(
            "INSERT INTO ShiftTypes (AreaId, CategoryId, CompanyId, CountsTowardHourLimits, EligibleCompanyIds, \"End\", IsBlocking, JobTypeId, \"Key\", MoleculeId, "
            "NameEn, NameHe, NameKey, RequiresOfficerRank, RowColor, Scope, ShiftGroupingId, \"Start\", TechShiftType) "
            "VALUES (NULL, ?, NULL, 0, NULL, '10:00', 0, ?, ?, ?, ?, ?, NULL, 0, ?, 1, NULL, '09:00', NULL)",
            (cid, ids.jt, f"QAP001B_{key.upper()}", ids.mol, f"{PREFIX}shift-{key}", f"{PREFIX}shift-{key}-he", color), label=LABEL)
        fx["shifttype"][key] = sid
        # chore category + chore type
        _, ccid = db.fixture_write(
            "INSERT INTO ChoreCategories (MoleculeId, Name, DisplayName, NameEn, NameHe, Color, SortOrder, IsActive, CreatedAt) VALUES (?, ?, ?, ?, ?, ?, ?, 1, ?)",
            (ids.mol, f"{PREFIX}ccat-{key}", f"{PREFIX}ccat-{key}", f"{PREFIX}ccat-{key}", f"{PREFIX}ccat-{key}-he", color, order, created_at), label=LABEL)
        fx["chorecat"][key] = ccid
        _, ctid = db.fixture_write(
            "INSERT INTO ChoreTypes (ChoreCategoryId, Color, CreatedAt, CreatedByUserId, DefaultWeightMinutes, DisplayName, IsActive, MoleculeId, Name, "
            "NameEn, NameHe, SortOrder) VALUES (?, ?, ?, ?, NULL, ?, 1, ?, ?, ?, ?, ?)",
            (ccid, color, created_at, ids.subject, f"{PREFIX}chore-{key}", ids.mol, f"{PREFIX}chore-{key}", f"{PREFIX}chore-{key}",
             f"{PREFIX}chore-{key}-he", order), label=LABEL)
        fx["choretype"][key] = ctid
        # job type (inactive: the admin list shows it, no calendar selector does) and a calendar tab
        _, jid = db.fixture_write(
            "INSERT INTO JobTypes (AreaId, Color, CreatedAt, DisplayName, IsActive, MoleculeId, Name, SortOrder) VALUES (?, ?, ?, ?, 0, NULL, ?, ?)",
            (ids.area, color, created_at, f"{PREFIX}jt-{key}", f"{PREFIX}jt-{key}", order), label=LABEL)
        fx["jobtype"][key] = jid
        _, tid = db.fixture_write(
            "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) VALUES (?, ?, ?, ?, 1, ?, ?, 1, ?)",
            (ids.mol, ids.jt, f"{PREFIX}tab-{key}", f"{PREFIX}tab-{key}-he", color, top_tab + n + 1, created_at), label=LABEL)
        fx["tab"][key] = tid
    # the subject user is a member of every QA chore category: that is what makes the Chores category groups appear
    db.fixture_insert_many("UserChoreCategories", ["UserId", "ChoreCategoryId"], [(ids.subject, fx["chorecat"][k]) for k in KEYS], label=LABEL)
    return fx


def remove_fixtures(notes):
    """Delete every QA row of this test (child rows first); -> {table: remaining rows} (all must be 0)."""
    steps = [
        ("DELETE FROM UserChoreCategories WHERE ChoreCategoryId IN (SELECT Id FROM ChoreCategories WHERE Name LIKE ?)", PREFIX + "%"),
        ("DELETE FROM ShiftTypes WHERE NameEn LIKE ?", PREFIX + "%"),
        ("DELETE FROM ChoreTypes WHERE Name LIKE ?", PREFIX + "%"),
        ("DELETE FROM ChoreCategories WHERE Name LIKE ?", PREFIX + "%"),
        ("DELETE FROM ShiftCategories WHERE Name LIKE ?", PREFIX + "%"),
        ("DELETE FROM OnDutyTypeConfigs WHERE NameEn LIKE ?", PREFIX + "%"),
        ("DELETE FROM JobTypes WHERE Name LIKE ?", PREFIX + "%"),
        ("DELETE FROM ShiftTabs WHERE NameEn LIKE ?", PREFIX + "%"),
    ]
    for sql, arg in steps:
        try:
            db.fixture_write(sql, (arg,), label=LABEL)
        except Exception as ex:  # noqa: BLE001 - recorded; the remaining deletes still run and the count below reports what is left
            notes.append(f"cleanup step failed: {sql[:60]}...: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
    return leftover_counts()


def leftover_counts():
    out = {}
    for table, col in NAME_COLUMNS.items():
        out[table] = db.count(table, f"{col} LIKE ?", (PREFIX + "%",))
    return out


# ----------------------------------------------------------------------------------------------------------------- the sinks
def spec(key, sel, re_=None, inner=None, attrs=("style",)):
    s = {"key": key, "sel": sel, "attrs": list(attrs)}
    if re_:
        s["re"] = re_
    if inner:
        s["inner"] = inner
    return s


def want_decl(prop, fallback=None):
    """expected inline declaration for key: the valid hex rendered exactly, otherwise the sink's fallback (None = no declaration)."""
    def f(key):
        if key == "valid":
            return f"{prop}: {VALID_HEX}"
        return f"{prop}: {fallback}" if fallback else ""
    return f


def want_attr(fallback=""):
    def f(key):
        return VALID_HEX if key == "valid" else fallback
    return f


def check_oncall(run, fx, window):
    start = window.d(0)
    page, _ = run.visit("oncall", f"/Calendar/OnCall?Start={start}", [PERSONA], "() => !!document.querySelector('.excel-calendar__table')")
    if page is None:
        return
    tv = {k: fx["duty"][k]["typeValue"] for k in KEYS}
    recs = run.specs(page, "S1-oncall-row", [spec(k, f'tr[data-row-id="dutytype-{tv[k]}"]') for k in KEYS])
    run.check_style("S1-oncall-row", recs, want_decl("--row-color"))
    recs = run.specs(page, "S3-oncall-legend", [spec(k, ".cal-toolbar__legend-item", label_re("duty", k), ".cal-toolbar__legend-color") for k in KEYS])
    run.check_style("S3-oncall-legend", recs, want_decl("background-color"))
    recs = run.specs(page, "S7-oncall-option", [spec(k, "#dutyTypeSelect-quickentry option", label_re("duty", k), attrs=("data-color",)) for k in KEYS])
    run.check_style("S7-oncall-option", recs, want_attr(), attr="data-color", norm=lambda s: s or "")
    # the real JS sink: Quick Entry on a duty row
    drive_quick_entry(run, page, "oncall", "dutytype-0", window.d(1), "duty", expect_default=None)


def check_chores(run, fx, window, ids):
    start = window.d(0)
    page, _ = run.visit("chores", f"/Calendar/Chores?Start={start}&MoleculeId={ids.mol}", [PERSONA], "() => !!document.querySelector('.excel-calendar__table')")
    if page is None:
        return
    recs = run.specs(page, "S2-chores-group", [spec(k, f'tr.excel-calendar__group-header[data-group-id="chorecategory-{fx["chorecat"][k]}"]', inner="td") for k in KEYS])
    run.check_style("S2-chores-group", recs, want_decl("--group-color"))
    recs = run.specs(page, "S5-chores-legend", [spec(k, ".cal-toolbar__legend-item", label_re("chore", k), ".cal-toolbar__legend-color") for k in KEYS])
    run.check_style("S5-chores-legend", recs, want_decl("background-color", CHORE_DEFAULT))
    # the legend keeps distinct chore-pattern-0..5 classes (phase A review warning 1)
    legend = page.evaluate(LEGEND_JS)
    run.evidence["choresLegend"] = legend
    patterns = []
    for i, item in enumerate(legend):
        m = re.search(r"\bchore-pattern-(\d+)\b", item["cls"] or "")
        patterns.append(int(m.group(1)) if m else None)
        if not m or int(m.group(1)) != i % 6:
            run.problem("S5-chores-pattern", f"legend item {i} ({item['label']!r}) has class {item['cls']!r}, expected chore-pattern-{i % 6}")
    if len(legend) >= 6 and set(patterns) != set(range(6)):
        run.problem("S5-chores-pattern", f"the legend ({len(legend)} items) does not use all of chore-pattern-0..5: {patterns!r}")
    if len(legend) < len(KEYS):
        run.problem("S5-chores-pattern", f"the legend lists {len(legend)} items, expected at least the {len(KEYS)} fixture types")
    recs = run.specs(page, "S7-chores-option", [spec(k, "#choreTypeSelect-quickentry option", label_re("chore", k), attrs=("data-color",)) for k in KEYS])
    run.check_style("S7-chores-option", recs, want_attr(CHORE_DEFAULT), attr="data-color", norm=lambda s: s or "")
    info = page.evaluate(ROWS_JS)
    run.evidence["choresRows"] = info
    if info["firstUserRow"]:
        drive_quick_entry(run, page, "chores", info["firstUserRow"], window.d(1), "chore", expect_default=CHORE_DEFAULT_RGB)
    else:
        run.problem("S7-chores-qe", "the Chores calendar has no user row to open Quick Entry on")


def check_shifts(run, fx, window, ids):
    start = window.d(0)
    page, _ = run.visit("shifts", ids.shifts(start, "shift"), [PERSONA], "() => !!document.querySelector('.excel-calendar__table')")
    if page is None:
        return None
    recs = run.specs(page, "S1-shifts-row", [spec(k, f'tr[data-row-id="shift-{fx["shifttype"][k]}"]') for k in KEYS])
    run.check_style("S1-shifts-row", recs, want_decl("--row-color"))
    recs = run.specs(page, "S2-shifts-group", [spec(k, f'tr.excel-calendar__group-header[data-group-id="category-{fx["shiftcat"][k]}"]', inner="td") for k in KEYS])
    run.check_style("S2-shifts-group", recs, want_decl("--group-color"))
    # the quick-entry option lists exist only in the by-person view (Mode=user: ``Shifts.cshtml`` renders them when Model.Mode == "user")
    page, _ = run.visit("shifts-user", ids.shifts(start, "user"), [PERSONA], "() => !!document.querySelector('.excel-calendar__table')")
    if page is None:
        return
    recs = run.specs(page, "S7-shifts-chore-option", [spec(k, '[data-role="quickentry-choretype"] option', label_re("chore", k), attrs=("data-color",)) for k in KEYS])
    run.check_style("S7-shifts-chore-option", recs, want_attr(), attr="data-color", norm=lambda s: s or "")
    recs = run.specs(page, "S7-shifts-duty-option", [spec(k, '[data-role="quickentry-dutytype"] option', label_re("duty", k), attrs=("data-color",)) for k in KEYS])
    run.check_style("S7-shifts-duty-option", recs, want_attr(), attr="data-color", norm=lambda s: s or "")
    # more than ~50 rows here (lazy rows) and the group-collapse script is loaded: record the lazy reveal of a collapsed group
    observe_lazy(run, page, "shifts-user")


def check_admin(run, fx, ids):
    # S4: /Admin/Config
    page, _ = run.visit("config", "/Admin/Config", ADMIN_PERSONAS, "() => !!document.querySelector('.type-item')")
    if page is not None:
        item = ".type-item"
        recs = run.specs(page, "S4-config-icon", [spec(k, item, label_re("duty", k), ".type-icon") for k in KEYS])
        run.check_style("S4-config-icon", recs, want_decl("color"))
        recs = run.specs(page, "S4-config-badge", [spec(k, item, label_re("duty", k), ".type-badge-custom") for k in KEYS])
        run.check_style("S4-config-badge", recs, lambda k: f"background: {VALID_HEX}; color: var(--primary-contrast)" if k == "valid" else "")
    # S6: /Owner/Blueprints
    page, _ = run.visit("blueprints", f"/Owner/Blueprints?SelectedMoleculeId={ids.mol}", ADMIN_PERSONAS, "() => !!document.querySelector('tr[data-category-id]')")
    if page is not None:
        dot_prefix = "display:inline-block; width:12px; height:12px; border-radius:50%; margin-inline-end:6px; vertical-align:middle; background:"
        recs = run.specs(page, "S6-blueprints-dot", [spec(k, f'tr[data-category-id="{fx["shiftcat"][k]}"]', inner=".cat-color-dot") for k in KEYS])
        run.check_style("S6-blueprints-dot", recs, lambda k: dot_prefix + (VALID_HEX if k == "valid" else BLUEPRINT_DEFAULT) + ";")
        recs = run.specs(page, "S6-blueprints-data-color", [spec(k, f'tr[data-category-id="{fx["shiftcat"][k]}"]', inner=".js-rename-cat", attrs=("data-color",)) for k in KEYS])
        run.check_style("S6-blueprints-data-color", recs, want_attr(), attr="data-color", norm=lambda s: s or "")
    # S8: ChoreTypes
    page, _ = run.visit("choretypes", f"/Admin/Organization/ChoreTypes?MoleculeId={ids.mol}", ADMIN_PERSONAS, "() => !!document.querySelector('tr[id^=\"cat-row-\"]')")
    if page is not None:
        recs = run.specs(page, "S8-choretypes-category-dot", [spec(k, f"tr#cat-row-{fx['chorecat'][k]}", inner=".color-dot") for k in KEYS])
        run.check_style("S8-choretypes-category-dot", recs, lambda k: f"background-color: {VALID_HEX}" if k == "valid" else None)
        recs = run.specs(page, "S8-choretypes-type-dot", [spec(k, f"tr#row-{fx['choretype'][k]}", inner=".color-dot") for k in KEYS])
        run.check_style("S8-choretypes-type-dot", recs, lambda k: f"background-color: {VALID_HEX}" if k == "valid" else None)
    # S8: DutyTypes (_ColorSwatch)
    page, _ = run.visit("dutytypes", "/Admin/Organization/DutyTypes", ADMIN_PERSONAS, "() => !!document.querySelector('.color-swatch')")
    if page is not None:
        recs = run.specs(page, "S8-dutytypes-swatch", [spec(k, "tbody tr", label_re("duty", k), ".color-swatch") for k in KEYS])
        run.check_style("S8-dutytypes-swatch", recs, want_decl("background-color"))
    # S8: JobTypes (_ColorSwatch and data-color)
    page, _ = run.visit("jobtypes", "/Admin/Organization/JobTypes", ADMIN_PERSONAS, "() => !!document.querySelector('.color-swatch')")
    if page is not None:
        recs = run.specs(page, "S8-jobtypes-swatch", [spec(k, "tbody tr", label_re("jt", k), ".color-swatch") for k in KEYS])
        run.check_style("S8-jobtypes-swatch", recs, want_decl("background-color"))
        recs = run.specs(page, "S8-jobtypes-data-color", [spec(k, "tbody tr", label_re("jt", k), "button[data-color]", attrs=("data-color",)) for k in KEYS])
        run.check_style("S8-jobtypes-data-color", recs, want_attr(), attr="data-color", norm=lambda s: s or "")
    # S8: Tabs (data-color)
    page, _ = run.visit("tabs", f"/Admin/Organization/Tabs?MoleculeId={ids.mol}&JobTypeId={ids.jt}", ADMIN_PERSONAS, "() => !!document.querySelector('.js-edit-tab')")
    if page is not None:
        recs = run.specs(page, "S8-tabs-data-color", [spec(k, "tbody tr", label_re("tab", k), ".js-edit-tab", attrs=("data-color",)) for k in KEYS])
        run.check_style("S8-tabs-data-color", recs, want_attr(), attr="data-color", norm=lambda s: s or "")


def drive_quick_entry(run, page, name, row_id, date, kind, expect_default):
    """S7, the real JS sink: open Quick Entry on a cell and read the color dot of each fixture item in the dropdown.
    ``expect_default``: the rgb of the dot a bad color falls back to (Chores: the default grey), or None = a bad color shows no dot."""
    sink = f"S7-{name}-qe-dot"
    rec = {}
    run.evidence["qe"][name] = rec
    try:
        if not ui.qe_available(page):
            run.problem(sink, "Quick Entry is not available on this page for this persona - the JS sink was NOT driven")
            return
        if not ui.qe_on(page):
            run.problem(sink, "Quick Entry could not be switched on")
            return
        ui.click_cell_body(page, row_id, date)
        inp = page.locator("input.quick-entry-input")
        inp.wait_for(state="visible")
        for key in KEYS:
            query = f"{PREFIX}{kind}-{key}"
            inp.press("Control+A")
            inp.press_sequentially(query)
            page.wait_for_function("(l) => Array.from(document.querySelectorAll('.quick-entry-dropdown .quick-entry-item')).some(e => (e.textContent || '').indexOf(l) !== -1)",
                                   arg=query)
            items = page.evaluate(QE_ITEM_JS, query)
            # the item whose text is exactly this label (either language)
            exact = [i for i in items if re.fullmatch(r"\W*" + label_re(kind, key) + r"\W*", i["text"])]
            rec[key] = exact
            if len(exact) != 1:
                run.problem(sink, f"{key}: expected exactly one dropdown item for {query!r}, found {items!r} - the probe would prove nothing")
                continue
            it = exact[0]
            frags = sink_fragments(it["style"])
            if frags:
                run.problem(sink, f"{key}: the dot's style {it['style']!r} holds payload fragment(s) {frags!r} (stored color {COLOR[key]!r})")
            if it["dot"] and it["outline"] != "none":
                run.problem(sink, f"{key}: the dot's computed outline-style is {it['outline']!r}, expected 'none' (stored color {COLOR[key]!r})")
            if key == "valid":
                if not it["dot"] or it["bg"] != VALID_RGB:
                    run.problem(sink, f"valid: the dot must render {VALID_HEX} ({VALID_RGB}), got {it!r}")
            elif expect_default is None:
                if it["dot"]:
                    run.problem(sink, f"{key}: stored color {COLOR[key]!r} still renders a dot ({it['style']!r})")
            else:
                if not it["dot"] or it["bg"] != expect_default:
                    run.problem(sink, f"{key}: expected the default dot {expect_default}, got {it!r} (stored color {COLOR[key]!r})")
    finally:
        try:
            page.keyboard.press("Escape")
            ui.qe_off(page)
        except Exception as ex:  # noqa: BLE001 - recorded, not swallowed
            run.notes.append(f"{name}: could not switch Quick Entry off: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:120]}")


def check_collapse(run, fx, window, ids):
    """The client collapse path of a group that holds a colored row (the server-collapsed path has no producer: R58)."""
    start = window.d(0)
    key = "valid"
    group_id = f"category-{fx['shiftcat'][key]}"
    row_id = f"shift-{fx['shifttype'][key]}"
    page = run.page_for(PERSONA)
    rec = {"group": group_id, "row": row_id}
    run.evidence["collapse"] = rec
    storage = "excel-calendar-collapsed-groups"
    chevron = f'.excel-calendar__group-header[data-group-id="{group_id}"] .excel-calendar__group-chevron'
    hidden_js = "(id) => { const r = document.querySelector('tr[data-row-id=\"' + id + '\"]'); return !!r && getComputedStyle(r).display === 'none'; }"
    shown_js = "(id) => { const r = document.querySelector('tr[data-row-id=\"' + id + '\"]'); return !!r && getComputedStyle(r).display !== 'none'; }"
    try:
        ui.goto(page, ids.shifts(start, "shift"))
        page.evaluate("(k) => localStorage.removeItem(k)", storage)
        ui.goto(page, ids.shifts(start, "shift"))                       # a clean load: nothing persisted
        before = page.evaluate(ROW_STATE_JS, row_id)
        rec["before"] = before
        if not before or before["rowColorComputed"].lower() != VALID_HEX.lower() or before["display"] == "none":
            run.problem("collapse", f"the colored row {row_id} is not shown with --row-color {VALID_HEX} before the collapse: {before!r}")
            return
        page.locator(chevron).click()
        page.wait_for_function(hidden_js, arg=row_id)
        rec["collapsed"] = page.evaluate(ROW_STATE_JS, row_id)
        if not page.evaluate("(g) => document.querySelector('.excel-calendar__group-header[data-group-id=\"' + g + '\"]').classList.contains('is-collapsed')", group_id):
            run.problem("collapse", "the group header did not get is-collapsed after the click")
        ui.goto(page, ids.shifts(start, "shift"))                       # reload: the persisted collapse must hide the row again
        try:
            page.wait_for_function(hidden_js, arg=row_id, timeout=8000)
        except Exception as ex:  # noqa: BLE001 - recorded as the problem below
            run.problem("collapse", f"after a reload the persisted collapse did not hide the colored row ({type(ex).__name__})")
        rec["reloaded"] = page.evaluate(ROW_STATE_JS, row_id)
        page.locator(chevron).click()
        page.wait_for_function(shown_js, arg=row_id)
        after = page.evaluate(ROW_STATE_JS, row_id)
        rec["expanded"] = after
        if not after or after["display"] == "none":
            run.problem("collapse", f"expanding the group did not show the colored row: {after!r}")
        elif after["rowColorComputed"].lower() != before["rowColorComputed"].lower() or after["rowColorInline"].lower() != before["rowColorInline"].lower():
            run.problem("collapse", f"--row-color changed over collapse/expand: before {before!r}, after {after!r}")
    finally:
        try:
            page.evaluate("(k) => localStorage.removeItem(k)", storage)
        except Exception as ex:  # noqa: BLE001
            run.notes.append(f"could not clear the persisted collapse state: {type(ex).__name__}")


def observe_lazy(run, page, name):
    """RECORD (never assert) whether a lazy-row reveal shows rows of a collapsed group.  Only on a page with more than ~50 rows."""
    rec = {"page": name}
    run.evidence.setdefault("lazyReveal", {})[name] = rec
    storage = "excel-calendar-collapsed-groups"
    try:
        info = page.evaluate(ROWS_JS)
        rec.update(rows=info["rows"], lazyHidden=info["lazyHidden"])
        if not info["lazyHidden"]:
            rec["applicable"] = False
            return
        rec["applicable"] = True
        group = page.evaluate("() => { const r = document.querySelector('tr.calendar-lazy-hidden[data-row-id]'); return r ? r.getAttribute('data-group-id') : null; }")
        rec["group"] = group
        if not group:
            rec["note"] = "the first lazy-hidden row has no group"
            return
        # A DOM click on the chevron (the same delegated handler a user's click reaches) - not a Playwright click, which scrolls the header
        # into view first and so may trigger the lazy reveal BEFORE the collapse is applied.
        page.evaluate("(g) => document.querySelector('.excel-calendar__group-header[data-group-id=\"' + g + '\"] .excel-calendar__group-chevron').click()", group)
        count_js = ("(g) => { const rows = Array.from(document.querySelectorAll('tr[data-group-id=\"' + g + '\"]:not(.excel-calendar__group-header)'));"
                    " const h = document.querySelector('.excel-calendar__group-header[data-group-id=\"' + g + '\"]');"
                    " return { rows: rows.length, visible: rows.filter(r => getComputedStyle(r).display !== 'none').length,"
                    " headerCollapsed: !!h && h.classList.contains('is-collapsed'),"
                    " lazyHidden: document.querySelectorAll('tr.calendar-lazy-hidden').length }; }")
        rec["afterCollapse"] = page.evaluate(count_js, group)
        if rec["afterCollapse"]["visible"] != 0 or not rec["afterCollapse"]["headerCollapsed"]:
            rec["note"] = "the header click did not collapse the group (no group-collapse script on this page?): no observation"
            return
        page.evaluate("() => { const s = document.querySelector('.calendar-lazy-sentinel'); if (s) s.scrollIntoView(); }")
        before_hidden = rec["afterCollapse"]["lazyHidden"]
        try:
            page.wait_for_function("(n) => document.querySelectorAll('tr.calendar-lazy-hidden').length < n", arg=before_hidden, timeout=5000)
            rec["revealTriggered"] = True
        except Exception:  # noqa: BLE001 - an observation: no reveal happened
            rec["revealTriggered"] = False
        rec["afterReveal"] = page.evaluate(count_js, group)
        rec["showsRowsOfACollapsedGroup"] = rec["afterReveal"]["visible"] > 0
    except Exception as ex:  # noqa: BLE001 - an observation only: recorded, never a failure
        rec["error"] = f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"
    finally:
        try:
            page.evaluate("(k) => localStorage.removeItem(k)", storage)
        except Exception as ex:  # noqa: BLE001
            run.notes.append(f"could not clear the persisted collapse state: {type(ex).__name__}")


# ----------------------------------------------------------------------------------------------------------------- the test
def run(ctx):
    ids = scn.Ids()
    window = db.clean_window(weeks=2)
    run_ = Run(ctx)
    ev = run_.evidence
    ev.update(build=ctx.cfg.build_sha, window=window.record(), label=LABEL, payloads=PAYLOADS)

    pre = leftover_counts()
    if any(pre.values()):
        raise AssertionError(f"this database already holds {PREFIX} rows ({pre!r}): run the test on a FRESH copy (run_isolated.ps1)")
    before = db.table_digests(TABLES)
    fx = {}
    leftovers = {}
    try:
        fx = insert_fixtures(ids)
        ev["fixtures"] = fx
        # An area that raises (a Playwright timeout on a page that is broken on this build) is recorded as a problem of that area; the other
        # areas still run, so one broken page never hides the rest of the report.
        for area, fn in (("oncall", lambda: check_oncall(run_, fx, window)),
                         ("chores", lambda: check_chores(run_, fx, window, ids)),
                         ("shifts", lambda: check_shifts(run_, fx, window, ids)),
                         ("admin", lambda: check_admin(run_, fx, ids)),
                         ("collapse", lambda: check_collapse(run_, fx, window, ids))):
            try:
                fn()
            except Exception as ex:  # noqa: BLE001 - recorded as a problem, never swallowed
                run_.problem(f"{area}/raised", f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:240]}")
    finally:
        leftovers = remove_fixtures(run_.notes)
    after = db.table_digests(TABLES)
    diff = db.diff_digests(before, after)
    ev["cleanup"] = leftovers
    ev["digestDiff"] = diff
    ev["consoleErrors"] = run_.console[:20]          # recorded only: the app logs console errors on healthy pages too
    ev["pageErrors"] = run_.page_errors[:20]
    ev["notes"] = run_.notes

    if any(leftovers.values()):
        run_.problem("cleanup", f"fixtures remain: {leftovers!r}")
    if diff:
        run_.problem("cleanup", f"the digest of the touched tables differs after cleanup: {diff!r}")
    if run_.page_errors:
        run_.problem("page", f"{len(run_.page_errors)} uncaught JavaScript error(s): {run_.page_errors[:3]!r}")
    ev["problems"] = run_.problems
    ctx.save("evidence", ev)
    ctx.notes.extend(run_.notes)
    assert not run_.problems, f"{len(run_.problems)} problem(s) on build {run_.sha}:\n  - " + "\n  - ".join(run_.problems)
    return {"build": run_.sha, "payloads": len(PAYLOADS), "actors": ev["actors"], "cleanup": leftovers, "digestDiff": diff}
