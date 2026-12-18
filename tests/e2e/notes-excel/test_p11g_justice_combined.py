"""Justice panel / drawer on the COMBINED build (``ne/combined``): the Justice redesign next to the hometype sub-label + qualification chip and the plan-11
pieces (custom shift-type colours, audit capture).  Nothing in it is for a single branch: it only means something where all three lines are merged.

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane 3 --only "test_p11g_justice_combined*"``.  Lanes 2-5 only.  It needs the GOLDEN lane of
``fixtures/make_justice_golden.py`` (the same run order as ``test_justice_redesign``: CopyOnly or one start to migrate, the fixture, a start with ``-KeepDb``,
``pt_kit.py set-logins golden-viewer@qa-gen.example golden-viewer-b@qa-gen.example``, ``set_switch.py off --no-probe``) and refuses a manifest of another day.

Fixtures (all removed in a ``finally``; the run fails when something is left; ``QA-p11g-<run id>`` is the label of every direct write):
  * two ``HomeTypes`` of Golden A (one with a Hebrew name, one without: the sub-label falls back to the English name under he-IL), no derived rule, so
    nothing is generated;
  * ``Users.HomeTypeId`` / ``Users.Certifications`` of five golden people (S1: three qualifications -> "Pilot+", S3: one, S4: one very long, L20: the
    120-character name with two, and the first Chores person), restored to their stored values afterwards; S2 is the control row that must carry neither;
  * two custom shift types made through the REAL form of /Owner/Blueprints (yellow #FFFF00 and the dark #202A3A, the two colours plan 11 flags for text
    contrast), their shift instances and assignments in the displayed week (S3: three of the yellow type, S1: one of the dark type) and one OPEN slot of each
    type (the drawer's "Where to focus" list), removed with the type;
  * the on-call pool of one person (ticked off through the Users page, put back to the byte).

Sections (a failing section is RECORDED as a problem and the run continues):
  baseline        the People table of the displayed week and the By User label rows BEFORE any fixture (the control: what the page did without the pieces)
  a-layout/<lang>/<theme>/<width>   Shifts By User at 1280 and 375 px, en and he-IL, light and dark: the hometype sub-label (text, under the name, tooltip), the
                  qualification chip (text, tooltip, first + "+", ellipsis for the long one, dir=auto), nothing outside its cell, nothing overlapping, S2 untouched,
                  WCAG contrast of the label cell; then the Justice drawer opened next to those rows (docked / full screen, no horizontal scroll, contrast of the
                  whole drawer, 375 px not wider than the control)
  a-chores/<lang>/<theme>   Chores By User: the same sub-label + chip on the chore person's row, the Chores drawer opens (tab=chores) with contrast
  a-oncall/<lang>/<theme>   On-Call: the drawer opens (tab=oncall) with contrast
  b-colour/<lang>/<theme>   Shifts By Shift with CapacityMode: the custom types' rows carry their colour (--type-fill), the People table of the SAME week counts
                  the custom assignments (+3 for S3, +1 for S1 against the baseline), the drawer's focus list names both open slots (en / he names), nothing in the
                  drawer takes a type colour, contrast of the drawer and of its candidates view
  b-pages/<lang>/<theme>    the four Analytics pages (People, Desks, Chores, On-call) with the custom assignments present: contrast probe + no horizontal scroll
  b-users/<lang>/<theme>    the Users page: the on-call pool column, the pool dialog, contrast
  c-audit         the pool switch (Users page) and "Make it real" in the drawer on the yellow open slot write audit rows; the audit viewers (/Admin/AuditLog as the
                  viewer, /Owner/Hub/AuditSearch as the Owner) render them in en and he-IL: the action label is the localized words (not the raw key), the automatic rows
                  show their Field / Before / After table, nothing is left raw
Evidence: ``test_p11g_justice_combined_evidence.json`` + screenshots (``p11g_*.png``).

``--arg sections=a,b-colour,b-pages,b-users,c-audit`` runs a subset (a development run: it always ends RED with a ``PARTIAL RUN`` line); ``b-users`` / ``b-pages``
need no combined-build piece and also run on the Justice-only build (``run_isolated.ps1 -Build f8eb2dc``), which is how a finding of them is told from a merge
effect.  The label cell's drag grip (``.excel-calendar__row-grip``, opacity 0 at rest) is left out of the label contrast probe; the "Unspecified" gender badge of
the Users table is another column's and is recorded (``genderBadgeLow``), not asserted.

Known RED at the time of writing (a product finding of the Justice branch, identical at ``f8eb2dc``, ``Users.cshtml`` is unchanged by the merge): ``b-users/*/dark/dialog``
- the Save button of the on-call pool dialog is the global ``.btn-primary`` (white on the dark theme's ``--primary``), 2.96:1 in the dark theme.  Remove this note when fixed.
"""
import datetime
import json
import common
import db
import ui
import test_justice_redesign as jr
from probe_kit import Section, check, has_hebrew, preferred_language, restore_preferred_language, set_culture

TAGS = ("p11g", "justice", "combined", "hometype", "shift-colours", "audit")
DEFAULT = False

VIEWER = jr.VIEWER
OWNER = common.OWNER_PERSONA
CULTURES = jr.CULTURES

ALL_SECTIONS = ("a", "b-colour", "b-pages", "b-users", "c-audit")
LONG_CERT = "קורס מפקדי חטיבה מתקדם בשילוב מבצעים משולבים והדרכה מיוחדת בשטח פתוח ובתנאי לילה"      # 85 characters, one qualification
YELLOW, DARK = "#FFFF00", "#202A3A"

INSTANCE_COLUMNS = ["Id", "CompanyId", "Concurrency", "IsDetached", "Name", "OriginalProgramId", "OverriddenFields", "ShiftTypeId", "StaffingRequired",
                    "UpdatedAt", "WorkDate", "RowVersion"]
ASSIGNMENT_COLUMNS = ["Id", "CompanyId", "CreatedAt", "IsTraineeShift", "Note", "RowVersion", "ShiftInstanceId", "SourceTimeOffRequestId", "TraineeUserId", "UserId"]

assert "low.slice(0, 12)" in jr.CONTRAST_JS, "test_justice_redesign.CONTRAST_JS changed: the uncapped contrast probe of this test needs the new cap text"

# ---------------------------------------------------------------------------------------------------------------- in-page probes
LABEL_JS = r"""(rowId) => {
  const tr = document.querySelector('tr[data-row-id="' + rowId + '"]');
  if (!tr) return { found: false };
  const cell = tr.querySelector('td.excel-calendar__row-label');
  if (!cell) return { found: true, visible: false, noCell: true };
  const visible = !!tr.offsetParent;
  if (visible) tr.scrollIntoView({ block: 'center', inline: 'nearest' });
  const R = (e) => { if (!e) return null; const r = e.getBoundingClientRect(); return { l: r.left, r: r.right, t: r.top, b: r.bottom, w: r.width, h: r.height }; };
  const name = cell.querySelector('.excel-calendar__row-label-name');
  const chip = cell.querySelector('.user-chip--qual');
  const sub = cell.querySelector('.excel-calendar__row-sublabel');
  const cs = (e, p) => (e ? getComputedStyle(e)[p] : null);
  return { found: true, visible: visible, cell: R(cell), name: R(name), chip: R(chip), sub: R(sub),
    nameText: name ? name.textContent.replace(/\s+/g, ' ').trim() : null,
    chipText: chip ? chip.textContent.trim() : null, chipTitle: chip ? chip.getAttribute('title') : null, chipAria: chip ? chip.getAttribute('aria-label') : null,
    chipDir: chip ? chip.getAttribute('dir') : null, chipOverflow: cs(chip, 'overflow'), chipTextOverflow: cs(chip, 'textOverflow'),
    chipScroll: chip ? [chip.scrollWidth, chip.clientWidth] : null, chipCount: cell.querySelectorAll('.user-chip').length,
    subText: sub ? sub.textContent.trim() : null, subClass: sub ? sub.className : null, subTitle: sub ? sub.getAttribute('title') : null,
    cellScroll: [cell.scrollWidth, cell.clientWidth], dir: document.documentElement.dir, rowHeight: R(tr).h };
}"""

PAGE_WIDTH_JS = r"""() => ({ scrollW: document.documentElement.scrollWidth, innerW: window.innerWidth })"""

TYPE_ROW_JS = r"""(ids) => ids.map((id) => {
  // plan 11 (A2): a coloured By Shift row writes --row-color / --row-text onto its <tr> (StoredColorStyle.RowTypeStyle); its chips carry --type-fill / --type-text
  const tr = document.querySelector('tr[data-row-id="shift-' + id + '"]');
  if (!tr) return { id: id, found: false };
  const fill = tr.style.getPropertyValue('--row-color');
  const text = tr.style.getPropertyValue('--row-text');
  const chips = Array.from(tr.querySelectorAll('.excel-calendar__assignment'));
  const chipFill = chips.length ? chips[0].style.getPropertyValue('--type-fill') : null;
  return { id: id, found: true, colored: tr.hasAttribute('data-type-colored'), fill: (fill || '').trim(), text: (text || '').trim(), chips: chips.length,
           chipFill: chipFill === null ? null : chipFill.trim(), visible: !!tr.offsetParent };
})"""

SETTLED_JS = r"""() => document.getAnimations().filter((a) => typeof CSSTransition !== 'undefined' && a instanceof CSSTransition && a.playState === 'running').length === 0"""

LEAK_JS = r"""() => { const d = document.querySelector('[data-justice-drawer]'); if (!d) return { missing: true, colored: 0, withFill: 0 };
  const all = [d].concat(Array.from(d.querySelectorAll('*')));
  return { missing: false, colored: all.filter((e) => e.hasAttribute('data-type-colored')).length,
           withFill: all.filter((e) => (getComputedStyle(e).getPropertyValue('--type-fill') || '').trim() !== '').length, nodes: all.length }; }"""

AUDIT_PAGE_JS = r"""() => { const q = (s) => Array.from(document.querySelectorAll(s));
  return { badges: q('.action-badge').map((e) => e.textContent.trim()), rows: q('table.audit-table > tbody > tr:not(.details-row)').length,
           toggles: q('.audit-details-toggle').length, lang: document.documentElement.lang, dir: document.documentElement.dir,
           changeTables: q('table.audit-change-table').length, thText: q('table.audit-change-table thead th').slice(0, 3).map((e) => e.textContent.trim()),
           raw: q('body *').filter((e) => e.children.length === 0 && /^AuditAction_|^AuditEntity_|\[Missing/.test((e.textContent || '').trim())).slice(0, 5).map((e) => e.textContent.trim()),
           scrollW: document.documentElement.scrollWidth, innerW: window.innerWidth,
           text: document.body.innerText.slice(0, 20000) }; }"""

OPEN_ALL_JS = r"""() => { let n = 0; for (const b of document.querySelectorAll('.audit-details-toggle')) { if (b.getAttribute('aria-expanded') !== 'true') { b.click(); n++; } } return n; }"""


# ---------------------------------------------------------------------------------------------------------------- helpers
def inside(inner, outer, tol=1.5):
    return bool(inner and outer and inner["l"] >= outer["l"] - tol and inner["r"] <= outer["r"] + tol and inner["t"] >= outer["t"] - tol and inner["b"] <= outer["b"] + tol)


def overlaps(a, b, tol=1.0):
    return bool(a and b and min(a["r"], b["r"]) - max(a["l"], b["l"]) > tol and min(a["b"], b["b"]) - max(a["t"], b["t"]) > tol)


def monday_of(day):
    return day - datetime.timedelta(days=day.weekday())


def viewport(page, width):
    page.set_viewport_size({"width": width, "height": 900 if width > 500 else 800})


def load(sess, flow, url, theme, width):
    page = sess.page(VIEWER, flow)
    viewport(page, width)
    jr.go(page, url)
    ok = jr.set_theme(page, theme)
    return page, ok


def cert_json(items):
    return json.dumps(items, ensure_ascii=False)


def settle(page):
    """Wait until no CSS transition runs: the drawer slides in, and a rectangle read mid-slide is not where it ends."""
    ui.wait_fn(page, SETTLED_JS, timeout=5000)
    page.wait_for_timeout(100)


def label_contrast(page, row_id):
    """The WCAG probe of one label cell.  The drag grip (``.excel-calendar__row-grip``) is a hover / focus-only control that rests at opacity 0 (and fades in
    under the pointer), so it is not text a person reads at rest: it is counted in ``grips`` and left out of ``low``; everything else must pass."""
    res = page.evaluate(jr.CONTRAST_JS.replace("low.slice(0, 12)", "low"), f'tr[data-row-id="{row_id}"] td.excel-calendar__row-label')
    grips = [x for x in res["low"] if "row-grip" in x["tag"]]
    res = dict(res)
    res["low"] = [x for x in res["low"] if "row-grip" not in x["tag"]]
    res["grips"] = len(grips)
    return res


class Fixtures:
    """Everything the run writes, with what is needed to put it back."""

    def __init__(self, m, label):
        self.m, self.label = m, label
        self.user_before = {}                  # uid -> (HomeTypeId, Certifications)
        self.floors = {t: db.scalar(f"SELECT COALESCE(MAX(Id), 0) FROM {t}") or 0 for t in ("HomeTypes", "ShiftTypes", "ShiftInstances", "ShiftAssignments", "AuditLogs")}
        self.pool_uid = m["people"]["L8"]
        self.pool_before = db.q("SELECT Id, UserId, TypeValue, Mode, SetAt, SetByUserId FROM UserOnDutyPools WHERE UserId = ? AND TypeValue = 0", (self.pool_uid,))
        self.ht = {}                           # "HT1"/"HT2" -> id
        self.types = {}                        # "yellow"/"dark" -> id
        self.instances = {}                    # name -> id
        self.fixture_people = {}               # key -> uid
        self.lang_before = {}

    # ---- hometypes and the people's columns
    def hometypes_and_people(self):
        m = self.m
        now = datetime.datetime.utcnow().strftime("%Y-%m-%d %H:%M:%S.%f")
        viewer_id = db.user_id(VIEWER)
        for key, name, name_he in (("HT1", f"{self.label} Rotation A", f"{self.label} סבב א"), ("HT2", f"{self.label} Rotation B", None)):
            hid = db.next_id("HomeTypes")
            db.fixture_write("INSERT INTO HomeTypes (Id, CompanyId, CreatedAt, CreatedBy, DerivedRule, IsActive, MoleculeId, Name, NameHe, PatternJson, LastGeneratedAt, UpdatedAt) "
                             "VALUES (?, ?, ?, ?, NULL, 1, ?, ?, ?, NULL, NULL, ?)",
                             (hid, m["desks"]["S"], now, viewer_id, m["moleculeA"], name, name_he, now), label=self.label)
            self.ht[key] = hid
        spec = {   # key: (uid, hometype, qualifications)
            "S1": (m["people"]["S1"], "HT1", ["Pilot", "Medic", "Sniper"]),
            "S3": (m["people"]["S3"], "HT2", ["Medic"]),
            "S4": (m["people"]["S4"], "HT1", [LONG_CERT]),
            "L20": (m["people"]["L20"], "HT2", ["First Aid", "קורס מפקדים"]),
            "CH_A": (m["choreDoers"]["A"], "HT1", ["Medic"]),
        }
        for key, (uid, ht, certs) in spec.items():
            row = db.q("SELECT HomeTypeId, Certifications FROM Users WHERE Id = ?", (uid,))[0]
            self.user_before[uid] = (row["HomeTypeId"], row["Certifications"])
            db.fixture_write("UPDATE Users SET HomeTypeId = ?, Certifications = ? WHERE Id = ?", (self.ht[ht], cert_json(certs), uid), label=self.label)
            self.fixture_people[key] = {"uid": uid, "ht": ht, "certs": certs}
        return self.fixture_people

    # ---- the instances / assignments of the custom types (the types themselves come from the Blueprints form)
    def custom_shifts(self, start):
        m = self.m
        now = datetime.datetime.utcnow().strftime("%Y-%m-%d %H:%M:%S.%f")
        desk = m["desks"]["S"]
        inst_id, asg_id = db.next_id("ShiftInstances"), db.next_id("ShiftAssignments")
        inst_rows, asg_rows = [], []
        plan = [("yellow", "S3", 0, True), ("yellow", "S3", 1, True), ("yellow", "S3", 2, True), ("dark", "S1", 3, True),
                ("yellow", None, 5, False), ("dark", None, 6, False)]        # (type, person, day offset in the week, assigned)
        for kind, who, off, assigned in plan:
            date = (start + datetime.timedelta(days=off)).isoformat()
            name = f"{self.label}-{kind}"
            inst_rows.append((inst_id, desk, 0, 0, name, None, None, self.types[kind], 1, now, date, None))
            if assigned:
                asg_rows.append((asg_id, desk, now, 0, None, None, inst_id, None, None, m["people"][who]))
                asg_id += 1
            else:
                self.instances[kind + "_hole"] = inst_id
            inst_id += 1
        db.fixture_insert_many("ShiftInstances", INSTANCE_COLUMNS, inst_rows, label=self.label)
        db.fixture_insert_many("ShiftAssignments", ASSIGNMENT_COLUMNS, asg_rows, label=self.label)
        return {"instances": len(inst_rows), "assignments": len(asg_rows), "holes": {k: v for k, v in self.instances.items()}}

    def cleanup(self, ev):
        out = ev.setdefault("cleanup", {})
        out["assignmentsRemoved"] = db_delete_above("ShiftAssignments", self.floors["ShiftAssignments"])
        out["instancesRemoved"] = db_delete_above("ShiftInstances", self.floors["ShiftInstances"])
        out["shiftTypesRemoved"] = db_delete_above("ShiftTypes", self.floors["ShiftTypes"])
        for uid, (ht, certs) in self.user_before.items():
            db.fixture_write("UPDATE Users SET HomeTypeId = ?, Certifications = ? WHERE Id = ?", (ht, certs, uid), label=self.label)
        out["homeTypesRemoved"] = db_delete_above("HomeTypes", self.floors["HomeTypes"])
        now = db.q("SELECT Id, UserId, TypeValue, Mode, SetAt, SetByUserId FROM UserOnDutyPools WHERE UserId = ? AND TypeValue = 0", (self.pool_uid,))
        if now != self.pool_before:
            jr.db_restore_pool(self.pool_uid, self.pool_before)
            out["poolRestored"] = True
        left = {"shiftTypes": db.scalar("SELECT COUNT(*) FROM ShiftTypes WHERE Id > ?", (self.floors["ShiftTypes"],)),
                "instances": db.scalar("SELECT COUNT(*) FROM ShiftInstances WHERE Id > ?", (self.floors["ShiftInstances"],)),
                "assignments": db.scalar("SELECT COUNT(*) FROM ShiftAssignments WHERE Id > ?", (self.floors["ShiftAssignments"],)),
                "homeTypes": db.scalar("SELECT COUNT(*) FROM HomeTypes WHERE Id > ?", (self.floors["HomeTypes"],)),
                "usersNotRestored": [uid for uid, (ht, certs) in self.user_before.items()
                                     if db.q("SELECT HomeTypeId, Certifications FROM Users WHERE Id = ?", (uid,))[0] != {"HomeTypeId": ht, "Certifications": certs}],
                "poolRestored": db.q("SELECT Id, UserId, TypeValue, Mode, SetAt, SetByUserId FROM UserOnDutyPools WHERE UserId = ? AND TypeValue = 0", (self.pool_uid,)) == self.pool_before}
        out["left"] = left
        return left


def db_delete_above(table, floor):
    import sqlite3
    conn = sqlite3.connect(db.db_path(), timeout=30)
    try:
        conn.execute("PRAGMA busy_timeout=30000")
        conn.execute("PRAGMA foreign_keys=ON")
        n = conn.execute(f"DELETE FROM {table} WHERE Id > ?", (floor,)).rowcount
        conn.commit()
        return n
    finally:
        conn.close()


def shifts_user_url(m, start):
    return f"/Calendar/Shifts?Mode=user&MoleculeId={m['moleculeA']}&JobTypeId={m['jobType']}&Start={start}"


def shifts_shift_url(m, start):
    return f"/Calendar/Shifts?Mode=shift&MoleculeId={m['moleculeA']}&JobTypeId={m['jobType']}&Start={start}&CapacityMode=true"


def people_table(page, m, start, end):
    """The People table of the Analytics page for [start, end]: row id -> cells (the same snapshot the Justice test compares)."""
    jr.go(page, f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&period=custom&from={start}&to={end}")
    out = {}
    for t in jr.tables(page):
        if t["id"].startswith("shifts"):
            for r in t["rows"]:
                out[r["row"]] = r["cells"]
    return out


# ---------------------------------------------------------------------------------------------------------------- sections
def label_expectations(fx, flow):
    """Per fixture person: (row id, expected sub-label, expected chip text, expected chip title) for a culture."""
    out = {}
    for key, p in fx.fixture_people.items():
        certs = p["certs"]
        ht = p["ht"]
        if ht == "HT1":
            sub = f"{fx.label} סבב א" if flow == "he" else f"{fx.label} Rotation A"
        else:
            sub = f"{fx.label} Rotation B"            # no Hebrew name: the English one under he-IL too
        chip = certs[0] + ("+" if len(certs) > 1 else "")
        out[key] = {"row": f"user-{p['uid']}", "sub": sub, "chip": chip, "title": ", ".join(certs), "long": certs[0] == LONG_CERT}
    return out


def check_label(problems, tag, probe, exp, base):
    """One fixture row: sub-label and chip are there, say the right thing, sit inside the label cell and do not overlap the name or each other."""
    if not check(problems, probe.get("found") and probe.get("visible"), f"{tag}: the row {exp['row']} is {'missing' if not probe.get('found') else 'hidden'}"):
        return
    c, nm, ch, sb = probe["cell"], probe["name"], probe["chip"], probe["sub"]
    check(problems, probe["subText"] == exp["sub"], f"{tag}: the sub-label reads {probe['subText']!r}, expected {exp['sub']!r}")
    check(problems, probe["subClass"] and "excel-calendar__row-sublabel--hometype" in probe["subClass"], f"{tag}: the sub-label has no --hometype modifier ({probe['subClass']!r})")
    check(problems, bool(probe["subTitle"]) and exp["sub"] in probe["subTitle"], f"{tag}: the sub-label tooltip is {probe['subTitle']!r}")
    check(problems, probe["chipText"] == exp["chip"], f"{tag}: the chip reads {probe['chipText']!r}, expected {exp['chip']!r}")
    check(problems, probe["chipTitle"] == exp["title"], f"{tag}: the chip tooltip is {probe['chipTitle']!r}, expected {exp['title']!r}")
    check(problems, bool(probe["chipAria"]), f"{tag}: the chip has no accessible name")
    check(problems, probe["chipDir"] == "auto", f"{tag}: the chip dir is {probe['chipDir']!r}, expected 'auto'")
    check(problems, probe["chipCount"] == 1, f"{tag}: {probe['chipCount']} chips in the label cell, expected 1")
    if ch and probe["chipScroll"] and probe["chipScroll"][0] > probe["chipScroll"][1] + 1:
        check(problems, probe["chipTextOverflow"] == "ellipsis" and probe["chipOverflow"] != "visible",
              f"{tag}: the chip text is cut ({probe['chipScroll']}) without an ellipsis (overflow {probe['chipOverflow']}, text-overflow {probe['chipTextOverflow']})")
    if exp["long"]:
        check(problems, ch and ch["w"] <= c["w"] + 1, f"{tag}: the long qualification chip is wider than the label cell ({ch and ch['w']} > {c['w']})")
    check(problems, inside(ch, c), f"{tag}: the chip {ch} lies outside the label cell {c}")
    check(problems, inside(sb, c), f"{tag}: the sub-label {sb} lies outside the label cell {c}")
    check(problems, not overlaps(ch, nm), f"{tag}: the chip {ch} overlaps the name {nm}")
    check(problems, not overlaps(sb, nm), f"{tag}: the sub-label {sb} overlaps the name {nm}")
    check(problems, not overlaps(sb, ch), f"{tag}: the sub-label {sb} overlaps the chip {ch}")
    check(problems, sb and nm and sb["t"] >= nm["t"] + 1, f"{tag}: the sub-label is not below the name ({sb} / {nm})")
    # the name itself: held to what it did WITHOUT the pieces (the 120-character name of L20 may overflow in the baseline too)
    base_ok = bool(base and base.get("found") and base.get("visible") and inside(base["name"], base["cell"]))
    if base_ok:
        check(problems, inside(nm, c), f"{tag}: the name {nm} lies outside the label cell {c} (it did not before the sub-label / chip: {base['name']} in {base['cell']})")


def a_layout(sess, m, fx, flow, theme, width, problems, ev, start, base_labels, base_width):
    tag = f"a-layout/{flow}/{theme}/{width}"
    with Section(problems, tag):
        page, ok = load(sess, flow, shifts_user_url(m, start), theme, width)
        check(problems, ok, f"{tag}: data-theme did not take")
        exps = label_expectations(fx, flow)
        rec = ev.setdefault("layout", {}).setdefault(f"{flow}/{theme}/{width}", {})
        for key, exp in exps.items():
            if key == "CH_A":
                continue
            ui.reveal_row(page, exp["row"])
            probe = page.evaluate(LABEL_JS, exp["row"])
            rec[key] = {k: probe.get(k) for k in ("subText", "chipText", "chipTitle", "cell", "name", "chip", "sub", "chipScroll", "rowHeight")}
            check_label(problems, f"{tag}/{key}", probe, exp, base_labels.get((flow, width, key)))
            res = label_contrast(page, exp["row"])
            rec[key]["contrast"] = res
            jr.probe_ok(problems, f"{tag}/{key}/contrast", res, 3)
        # the control row: no hometype, no qualification -> neither piece in its markup
        ctrl = f"user-{m['people']['S2']}"
        ui.reveal_row(page, ctrl)
        cp = page.evaluate(LABEL_JS, ctrl)
        rec["control_S2"] = {k: cp.get(k) for k in ("subText", "subClass", "chipCount")}
        if check(problems, cp.get("found") and cp.get("visible"), f"{tag}: the control row {ctrl} is missing"):
            check(problems, cp["chipCount"] == 0, f"{tag}: the control row S2 carries {cp['chipCount']} chip(s)")
            check(problems, not cp["subClass"] or "--hometype" not in cp["subClass"], f"{tag}: the control row S2 carries a hometype sub-label ({cp['subText']!r})")
        w = page.evaluate(PAGE_WIDTH_JS)
        rec["pageWidth"] = w
        check(problems, w["scrollW"] <= max(w["innerW"], (base_width.get((flow, width)) or {}).get("scrollW", 0)),
              f"{tag}: the page scrolls horizontally ({w['scrollW']} > {w['innerW']}; before the fixtures {base_width.get((flow, width))})")
        ui.shot(page, f"p11g_{flow}_{theme}_{width}_by_user")
        # the Justice drawer next to those rows
        jr.open_drawer(page)
        settle(page)
        st = jr.drawer_state(page)
        rec["drawer"] = {k: st[k] for k in ("open", "root", "scrollW", "clientW", "docScrollW", "innerW", "rect")}
        check(problems, st["open"] and st["root"] and st["root"].get("fairTab") == "shifts", f"{tag}: the drawer is {st['open']}, root {st['root']}")
        check(problems, st["scrollW"] <= st["clientW"] + 1, f"{tag}: the drawer scrolls horizontally ({st['scrollW']} > {st['clientW']})")
        check(problems, st["docScrollW"] <= max(st["innerW"], (base_width.get((flow, width)) or {}).get("scrollW", 0)),
              f"{tag}: with the drawer open the page scrolls horizontally ({st['docScrollW']} > {st['innerW']})")
        if width <= 380:
            r = st["rect"]
            check(problems, r and r["l"] <= 1 and abs(r["r"] - st["innerW"]) <= 1, f"{tag}: the drawer is not full screen ({r}, window {st['innerW']})")
        res = page.evaluate(jr.CONTRAST_JS, "[data-justice-drawer]")
        rec["drawerContrast"] = res
        jr.probe_ok(problems, f"{tag}/drawer", res, 21)
        ui.shot(page, f"p11g_{flow}_{theme}_{width}_by_user_drawer")
        page.keyboard.press("Escape")


def a_chores(sess, m, fx, flow, theme, problems, ev, start):
    tag = f"a-chores/{flow}/{theme}"
    with Section(problems, tag):
        page, ok = load(sess, flow, f"/Calendar/Chores?MoleculeId={m['moleculeA']}&Start={start}", theme, 1280)
        check(problems, ok, f"{tag}: data-theme did not take")
        exp = label_expectations(fx, flow)["CH_A"]
        ui.reveal_row(page, exp["row"])
        probe = page.evaluate(LABEL_JS, exp["row"])
        ev.setdefault("chores", {})[f"{flow}/{theme}"] = {k: probe.get(k) for k in ("subText", "chipText", "chipTitle", "cell", "name", "chip", "sub")}
        check_label(problems, tag, probe, exp, None)
        res = label_contrast(page, exp["row"])
        ev["chores"][f"{flow}/{theme}"]["labelContrast"] = res
        jr.probe_ok(problems, f"{tag}/label-contrast", res, 3)
        jr.open_drawer(page)
        st = jr.drawer_state(page)
        check(problems, st["root"] and st["root"].get("fairTab") == "chores", f"{tag}: the drawer shows tab {st['root'] and st['root'].get('fairTab')}")
        res = page.evaluate(jr.CONTRAST_JS, "[data-justice-drawer]")
        ev["chores"][f"{flow}/{theme}"]["drawerContrast"] = res
        jr.probe_ok(problems, f"{tag}/drawer", res, 21)
        ui.shot(page, f"p11g_{flow}_{theme}_chores_drawer")
        page.keyboard.press("Escape")


def a_oncall(sess, m, flow, theme, problems, ev, start):
    tag = f"a-oncall/{flow}/{theme}"
    with Section(problems, tag):
        page, ok = load(sess, flow, f"/Calendar/OnCall?AreaId={m['area']}&Start={start}", theme, 1280)
        check(problems, ok, f"{tag}: data-theme did not take")
        jr.open_drawer(page)
        st = jr.drawer_state(page)
        check(problems, st["root"] and st["root"].get("fairTab") == "oncall", f"{tag}: the drawer shows tab {st['root'] and st['root'].get('fairTab')}")
        res = page.evaluate(jr.CONTRAST_JS, "[data-justice-drawer]")
        ev.setdefault("oncall", {})[f"{flow}/{theme}"] = {"drawerContrast": res, "tables": st["tables"]}
        jr.probe_ok(problems, f"{tag}/drawer", res, 21)
        ui.shot(page, f"p11g_{flow}_{theme}_oncall_drawer")
        page.keyboard.press("Escape")


def b_colour(sess, m, fx, flow, theme, problems, ev, start, week_end, people_before):
    tag = f"b-colour/{flow}/{theme}"
    with Section(problems, tag):
        page, ok = load(sess, flow, shifts_shift_url(m, start), theme, 1280)
        check(problems, ok, f"{tag}: data-theme did not take")
        rec = ev.setdefault("colour", {}).setdefault(f"{flow}/{theme}", {})
        rows = page.evaluate(TYPE_ROW_JS, [fx.types["yellow"], fx.types["dark"]])
        rec["typeRows"] = rows
        for row, want in zip(rows, (YELLOW, DARK)):
            if check(problems, row["found"], f"{tag}: the row of the custom type {row['id']} is not on the By Shift calendar"):
                check(problems, row["colored"] and row["fill"].lower() == want.lower(), f"{tag}: the row of type {row['id']} carries --row-color {row['fill']!r} (colored={row['colored']}), expected {want}")
                check(problems, bool(row["text"]), f"{tag}: the row of type {row['id']} carries no --row-text")
                if row["chips"]:
                    check(problems, (row["chipFill"] or "").lower() == want.lower(), f"{tag}: the first chip of type {row['id']} carries --type-fill {row['chipFill']!r}, expected {want}")
        # the drawer: the open slots of the custom types are named in the focus list
        jr.open_drawer(page)
        st = jr.drawer_state(page)
        rec["focus"] = st["focus"]
        names = {"yellow": ("QA-P11G Yellow", "QA-P11G צהוב"), "dark": ("QA-P11G Ink", "QA-P11G דיו")}
        for kind in ("yellow", "dark"):
            iid = fx.instances[kind + "_hole"]
            item = page.locator(f'.justice-focus-list__item[data-justice-hole-shift-instance="{iid}"]')
            if check(problems, item.count() == 1, f"{tag}: the open slot of the {kind} type (instance {iid}) is not in the focus list ({len(st['focus'])} items)"):
                text = jr.norm(item.first.inner_text())
                rec.setdefault("focusText", {})[kind] = text
                want = names[kind][1 if flow == "he" else 0]
                check(problems, want in text, f"{tag}: the focus item of the {kind} slot reads {text!r}, expected it to name {want!r}")
        leak = page.evaluate(LEAK_JS)
        rec["leak"] = leak
        check(problems, not leak["missing"] and leak["colored"] == 0 and leak["withFill"] == 0, f"{tag}: a type colour reached the drawer: {leak}")
        res = page.evaluate(jr.CONTRAST_JS, "[data-justice-drawer]")
        rec["drawerContrast"] = res
        jr.probe_ok(problems, f"{tag}/drawer", res, 21)
        ui.shot(page, f"p11g_{flow}_{theme}_by_shift_drawer")
        # the candidates view of the yellow open slot
        item = page.locator(f'.justice-focus-list__item[data-justice-hole-shift-instance="{fx.instances["yellow_hole"]}"]')
        if item.count() == 1:
            item.first.click()
            ui.wait_fn(page, "() => { const v = document.querySelector('[data-justice-candidates-view]'); return v && !v.hidden && document.querySelectorAll('.justice-candidate').length > 0; }", timeout=30000)
            res = page.evaluate(jr.CONTRAST_JS, "[data-justice-drawer]")
            rec["candidatesContrast"] = res
            jr.probe_ok(problems, f"{tag}/candidates", res, 11)
            leak = page.evaluate(LEAK_JS)
            check(problems, leak["colored"] == 0 and leak["withFill"] == 0, f"{tag}/candidates: a type colour reached the candidates view: {leak}")
            ui.shot(page, f"p11g_{flow}_{theme}_by_shift_candidates")
        page.keyboard.press("Escape")
        # the numbers: the SAME week on the Analytics page counts the custom assignments (only checked once, in the first culture and theme)
        if (flow, theme) == ("en", "light"):
            after = people_table(page, m, start, week_end)
            s3, s1 = f"p{m['people']['S3']}", f"p{m['people']['S1']}"
            rec["people"] = {"before": {k: people_before.get(k) for k in (s3, s1)}, "after": {k: after.get(k) for k in (s3, s1)}}
            for key, delta in ((s3, 3), (s1, 1)):
                b, a = jr.first_int((people_before.get(key) or {}).get("total", "")), jr.first_int((after.get(key) or {}).get("total", ""))
                check(problems, b is not None and a is not None and a - b == delta, f"{tag}: the People table total of {key} went {b} -> {a}, expected +{delta}")


def b_pages(sess, m, flow, theme, problems, ev, start, week_end):
    tag = f"b-pages/{flow}/{theme}"
    with Section(problems, tag):
        page = sess.page(VIEWER, flow)
        viewport(page, 1600)
        w = f"period=custom&from={start}&to={week_end}"
        pages = {"people": f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&{w}",
                 "desks": f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&rows=desks&{w}",
                 "chores": f"/Admin/Analytics?tab=chores&area={m['area']}&cjt={m['jobType']}&cmol={m['moleculeA']}&cdesk={m['desks']['Z']}&{w}",
                 "oncall": f"/Admin/Analytics?tab=oncall&area={m['area']}&{w}"}
        rec = ev.setdefault("pages", {}).setdefault(f"{flow}/{theme}", {})
        for name, url in pages.items():
            jr.go(page, url)
            check(problems, jr.set_theme(page, theme), f"{tag}/{name}: data-theme did not take")
            res = page.evaluate(jr.CONTRAST_JS, ".justice-tabs")
            rec[name] = {"contrast": res, "width": page.evaluate(PAGE_WIDTH_JS), "dir": page.evaluate("() => document.documentElement.dir")}
            jr.probe_ok(problems, f"{tag}/{name}", res, 21)
            check(problems, rec[name]["dir"] == ("rtl" if flow == "he" else "ltr"), f"{tag}/{name}: page direction {rec[name]['dir']}")
        ui.shot(page, f"p11g_{flow}_{theme}_analytics_oncall", full=True)


def b_users(sess, m, flow, theme, problems, ev):
    tag = f"b-users/{flow}/{theme}"
    with Section(problems, tag):
        page = sess.page(VIEWER, flow)
        viewport(page, 1600)
        jr.go(page, f"/Admin/Users?UserFilterCompanyId={m['desks']['L']}")
        check(problems, jr.set_theme(page, theme), f"{tag}: data-theme did not take")
        uid = m["people"]["L8"]
        button = page.locator(f'.js-edit-oncall-pool[data-user-id="{uid}"]')
        if not check(problems, button.count() == 1, f"{tag}: the Users page has no pool button for L8 ({button.count()})"):
            return
        head = page.evaluate("() => { const b = document.querySelector('.js-edit-oncall-pool'); const t = b && b.closest('table'); if (!t) return null;"
                             " const i = Array.from(b.closest('tr').children).indexOf(b.closest('td')); const th = t.querySelectorAll('thead th')[i];"
                             " return { column: i, header: th ? th.textContent.trim() : null }; }")
        ev.setdefault("users", {}).setdefault(f"{flow}/{theme}", {})["column"] = head
        check(problems, head and head["header"], f"{tag}: the on-call pool column has no header ({head})")
        if flow == "he":
            check(problems, head and has_hebrew(head["header"]), f"{tag}: the pool column header {head and head['header']!r} is not Hebrew")
        page.evaluate("() => { const b = document.querySelector('.js-edit-oncall-pool'); const t = b && b.closest('table'); if (t) t.setAttribute('data-p11g-probe', '1'); }")
        res = page.evaluate(jr.CONTRAST_JS.replace("low.slice(0, 12)", "low"), "[data-p11g-probe]")
        other = [x for x in res["low"] if "gender-badge" not in x["tag"]]
        badges = [x for x in res["low"] if "gender-badge" in x["tag"]]
        res = dict(res, low=other, genderBadgeLow=len(badges), genderBadgeRatio=(badges[0]["ratio"] if badges else None))
        ev["users"][f"{flow}/{theme}"]["tableContrast"] = res
        jr.probe_ok(problems, f"{tag}/table", res, 20)
        # the "Unspecified" gender badge (Users.cshtml, unchanged since the Justice baseline) belongs to another column: recorded in the evidence, see the module docstring
        # evidence for the dialog's Save button below: are the other primary buttons of this page (outside the closed dialog) the same?  (recorded, not asserted)
        whole = page.evaluate(jr.CONTRAST_JS.replace("low.slice(0, 12)", "low"), "body")
        ev["users"][f"{flow}/{theme}"]["otherPrimaryButtons"] = [{"text": x["text"], "ratio": x["ratio"]} for x in whole["low"] if "btn-primary" in x["tag"]]
        button.evaluate("el => el.click()")
        dialog = page.locator("#onCallPoolDialog")
        dialog.wait_for(state="visible")
        res = page.evaluate(jr.CONTRAST_JS, "#onCallPoolDialog")
        ev["users"][f"{flow}/{theme}"]["dialogContrast"] = res
        jr.probe_ok(problems, f"{tag}/dialog", res, 3)
        ui.shot(page, f"p11g_{flow}_{theme}_users_pool_dialog")
        page.keyboard.press("Escape")


def make_custom_types(sess, m, fx, problems, ev):
    """The two custom types through the REAL Blueprints form (the viewer first: it holds the area's CreateShiftTypes; the Owner when the viewer is refused)."""
    created = ev.setdefault("blueprints", {})
    spec = (("yellow", "QA-P11G Yellow", "QA-P11G צהוב", YELLOW, "12:00", "20:00"), ("dark", "QA-P11G Ink", "QA-P11G דיו", DARK, "20:00", "23:00"))
    for persona in (VIEWER, common.persona_email(OWNER)):
        page = sess.page(persona, "en")
        viewport(page, 1600)
        for kind, en, he, colour, start, end in spec:
            if kind in fx.types:
                continue
            with Section(problems, f"blueprints/{kind}/{persona.split('@')[0]}"):
                jr.go(page, f"/Owner/Blueprints?SelectedMoleculeId={m['moleculeA']}")
                page.fill("#NewShiftNameEn", en)
                page.fill("#NewShiftNameHe", he)
                page.fill("#NewShiftStart", start)
                page.fill("#NewShiftEnd", end)
                if page.locator("#scopeSelector option[value='1']").count():
                    page.select_option("#scopeSelector", "1")
                if page.locator("#NewShiftMoleculeId").count():
                    page.select_option("#NewShiftMoleculeId", str(m["moleculeA"]))
                    page.select_option("#NewShiftJobTypeId", str(m["jobType"]))
                page.locator("#NewShiftNoColor").uncheck()
                page.fill("#NewShiftColor", colour)
                page.locator("#NewShiftColor").dispatch_event("input")
                page.locator("#NewShiftColor").dispatch_event("change")
                with page.expect_navigation(wait_until="domcontentloaded"):
                    page.locator("form:has(#NewShiftNameEn) button[type=submit]").click()
                page.wait_for_load_state("networkidle")
                row = db.q("SELECT Id, RowColor, MoleculeId, JobTypeId FROM ShiftTypes WHERE NameEn = ? AND Id > ?", (en, fx.floors["ShiftTypes"]))
                created[kind] = {"by": persona, "rows": row}
                if len(row) == 1:
                    fx.types[kind] = row[0]["Id"]
                    check(problems, (row[0]["RowColor"] or "").upper() == colour, f"blueprints/{kind}: the stored colour is {row[0]['RowColor']!r}, expected {colour}")
        if len(fx.types) == 2:
            return
    check(problems, len(fx.types) == 2, f"blueprints: only {sorted(fx.types)} of the two custom types could be created ({created})")


def make_it_real_on_yellow(sess, m, fx, problems, ev, start):
    """'Make it real' in the drawer on the yellow open slot: a real AssignEmployee, so the audit capture of plan 11 sees a Justice-initiated assignment."""
    tag = "c-audit/make-it-real"
    out = ev.setdefault("makeItReal", {})
    with Section(problems, tag):
        page = sess.page(VIEWER, "en")
        viewport(page, 1400)
        jr.go(page, shifts_shift_url(m, start))
        jr.set_theme(page, "light")
        jr.open_drawer(page)
        item = page.locator(f'.justice-focus-list__item[data-justice-hole-shift-instance="{fx.instances["yellow_hole"]}"]')
        if not check(problems, item.count() == 1, f"{tag}: the yellow open slot is not in the focus list"):
            return
        item.first.click()
        ui.wait_fn(page, "() => { const v = document.querySelector('[data-justice-candidates-view]'); return v && !v.hidden && document.querySelectorAll('.justice-candidate').length > 0; }", timeout=30000)
        row = page.locator('.justice-candidate[data-justice-candidate-blocked="0"] .justice-candidate__row').first
        if not check(problems, row.count() == 1, f"{tag}: no candidate that can be assigned"):
            return
        row.click()
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-make-real]:not([disabled])')", timeout=30000)
        with page.expect_response(lambda r: "handler=AssignEmployee" in r.url, timeout=30000) as ri:
            page.locator("[data-justice-make-real]:not([disabled])").first.click()
        body = ri.value.json()
        out["answer"] = {"status": ri.value.status, "success": body.get("success"), "requiresOverride": body.get("requiresOverride")}
        if body.get("requiresOverride"):
            ui.wait_fn(page, "() => !!document.querySelector('.modal--feedback.is-open')", timeout=15000)
            page.locator('.modal--feedback.is-open [data-action="ok"]').click()
            out["confirmed"] = True
        ui.wait_fn(page, "() => { const c = document.querySelector('[data-justice-content]'); const r = document.querySelector('[data-justice-fragment-root]');"
                            " return c && !c.hidden && r && !document.querySelector('.modal--feedback.is-open'); }", timeout=30000)
        page.wait_for_timeout(800)
        made = db.q("SELECT Id, ShiftInstanceId, UserId FROM ShiftAssignments WHERE ShiftInstanceId = ?", (fx.instances["yellow_hole"],))
        out["assignments"] = made
        check(problems, len(made) == 1, f"{tag}: {len(made)} assignment(s) on the yellow open slot after Make it real, expected 1")
        page.keyboard.press("Escape")


def untick_pool(sess, m, fx, problems, ev):
    tag = "c-audit/pool"
    with Section(problems, tag):
        page = sess.page(VIEWER, "en")
        viewport(page, 1600)
        jr.go(page, f"/Admin/Users?UserFilterCompanyId={m['desks']['L']}")
        page.locator(f'.js-edit-oncall-pool[data-user-id="{fx.pool_uid}"]').evaluate("el => el.click()")
        page.locator("#onCallPoolDialog").wait_for(state="visible")
        box = page.locator('#onCallPoolDialog .js-oncall-type[value="0"]')
        check(problems, box.is_checked(), f"{tag}: the Hakam box of L8 is not ticked")
        box.uncheck()
        with page.expect_response(lambda r: "handler=UserOnCallPool" in r.url, timeout=15000) as ri:
            page.locator("#onCallPoolSaveBtn").click()
        ev.setdefault("pool", {})["untick"] = ri.value.status
        check(problems, ri.value.status == 200, f"{tag}: the untick answered {ri.value.status}")


def audit_viewers(sess, m, fx, problems, ev):
    """The new audit rows, then the viewers in en / he-IL (light and dark)."""
    new_rows = db.q("SELECT Id, Action, EntityType, EntityId, Description FROM AuditLogs WHERE Id > ? ORDER BY Id", (fx.floors["AuditLogs"],))
    ev["auditRows"] = new_rows
    actions = sorted({r["Action"] for r in new_rows})
    ev["auditActions"] = actions
    check(problems, "OnCallPoolChanged" in actions, f"c-audit: no OnCallPoolChanged row after the pool switch (new actions {actions})")
    check(problems, any(r["Action"].startswith("Auto:ShiftAssignment") or r["Action"] == "ShiftAssigned" for r in new_rows),
          f"c-audit: no assignment audit row after Make it real (new actions {actions})")
    owner_email = common.persona_email(OWNER)
    cases = ((VIEWER, "/Admin/AuditLog", "admin"), (owner_email, "/Owner/Hub/AuditSearch", "owner"))
    for persona, path, kind in cases:
        for flow, theme in (("en", "light"), ("he", "light"), ("en", "dark"), ("he", "dark")):
            tag = f"c-audit/{kind}/{flow}/{theme}"
            with Section(problems, tag):
                page = sess.page(persona, flow)
                viewport(page, 1600)
                resp = jr.go(page, f"{path}?HideAutomatic=false", expect_ok=False)
                rec = ev.setdefault("auditViewer", {}).setdefault(f"{kind}/{flow}/{theme}", {"status": resp.status if resp else None})
                if not check(problems, resp is not None and resp.status == 200, f"{tag}: GET {path} answered {resp and resp.status} for {persona}"):
                    continue
                check(problems, jr.set_theme(page, theme), f"{tag}: data-theme did not take")
                page.evaluate(OPEN_ALL_JS)
                page.wait_for_timeout(250)
                st = page.evaluate(AUDIT_PAGE_JS)
                rec.update({k: st[k] for k in ("badges", "rows", "toggles", "changeTables", "thText", "raw", "scrollW", "innerW", "dir")})
                check(problems, st["rows"] > 0, f"{tag}: the viewer lists no rows")
                check(problems, not st["raw"], f"{tag}: raw keys on the page: {st['raw']}")
                check(problems, st["dir"] == ("rtl" if flow == "he" else "ltr"), f"{tag}: page direction {st['dir']}")
                want = "מאגר הכוננות שונה" if flow == "he" else "On-call pool changed"
                check(problems, any(want in b for b in st["badges"]), f"{tag}: no row is labelled {want!r} (badges {st['badges'][:8]})")
                check(problems, all(not b.startswith("Auto:") for b in st["badges"]), f"{tag}: an automatic row shows its raw action: {[b for b in st['badges'] if b.startswith('Auto:')][:3]}")
                if flow == "he":
                    auto = [b for b in st["badges"] if b and not has_hebrew(b)]
                    rec["badgesWithoutHebrew"] = auto[:6]
                if st["changeTables"]:
                    check(problems, len(st["thText"]) == 3 and all(t.strip() for t in st["thText"]), f"{tag}: the change table headers are {st['thText']}")
                check(problems, st["scrollW"] <= st["innerW"] + 1, f"{tag}: the viewer scrolls horizontally ({st['scrollW']} > {st['innerW']})")
                res = page.evaluate(jr.CONTRAST_JS, "table.audit-table")
                rec["contrast"] = {"checked": res["checked"], "low": res["low"][:6], "skipped": res["skipped"]}
                check(problems, not res["low"], f"{tag}: text below the WCAG ratio in the viewer: {res['low'][:4]}")
                if (flow, theme) in (("en", "light"), ("he", "dark")):
                    ui.shot(page, f"p11g_{kind}_{flow}_{theme}_audit")


# ---------------------------------------------------------------------------------------------------------------- run
def run(ctx):
    import pt_kit
    pt_kit.lane_of_db(db.db_path())
    m = jr.load_manifest()
    problems, page_errors, dialogs, bad_responses = [], [], [], []
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    if None in (db.user_id(VIEWER), db.user_id(OWNER)):
        raise common.ConfigError("the golden viewer or the Owner persona is missing: run the golden fixture and pt_kit.py set-logins first")
    today = datetime.date.fromisoformat(m["today"])
    start_d = monday_of(today)
    start, week_end = start_d.isoformat(), (start_d + datetime.timedelta(days=6)).isoformat()
    label = db.qa_label("p11g")
    fx = Fixtures(m, label)
    ev = {"build": ctx.cfg.build_sha, "label": label, "today": m["today"], "week": [start, week_end], "floors": dict(fx.floors)}
    sess = jr.Sessions(ctx, page_errors, dialogs)
    digest_tables = ("ShiftTypes", "ShiftInstances", "ShiftAssignments", "HomeTypes", "UserOnDutyPools")
    digest_before = db.table_digests(digest_tables)
    base_labels, base_width = {}, {}
    wanted = [x.strip() for x in (ctx.args.get("sections") or ",".join(ALL_SECTIONS)).split(",") if x.strip()]
    bad = [x for x in wanted if x not in ALL_SECTIONS]
    if bad:
        raise common.ConfigError(f"--arg sections={ctx.args.get('sections')}: unknown section(s) {bad}; known: {list(ALL_SECTIONS)}")
    partial = set(wanted) != set(ALL_SECTIONS)
    need_fixtures = bool(set(wanted) & {"a", "b-colour", "c-audit"})
    people_before = {}
    try:
        # ---- baseline: the page as it was before any piece of the fixtures
        with Section(problems, "baseline"):
            people_before = people_table(sess.page(VIEWER, "en"), m, start, week_end)
            ev["baselinePeople"] = {f"p{m['people'][k]}": people_before.get(f"p{m['people'][k]}") for k in ("S1", "S3")}
            for flow in ("en", "he"):
                for width in (1280, 375):
                    page, _ = load(sess, flow, shifts_user_url(m, start), "light", width)
                    base_width[(flow, width)] = page.evaluate(PAGE_WIDTH_JS)
                    for key, uid in (("S1", m["people"]["S1"]), ("S3", m["people"]["S3"]), ("S4", m["people"]["S4"]), ("L20", m["people"]["L20"])):
                        ui.reveal_row(page, f"user-{uid}")
                        base_labels[(flow, width, key)] = page.evaluate(LABEL_JS, f"user-{uid}")
            ev["baselineWidth"] = {f"{k[0]}/{k[1]}": v for k, v in base_width.items()}
            ev["baselineRows"] = {f"{k[0]}/{k[1]}/{k[2]}": {"found": v.get("found"), "visible": v.get("visible")} for k, v in base_labels.items()}
        for flow in ("en", "he"):
            sess.page(VIEWER, flow)
        # ---- fixtures
        if need_fixtures:
            with Section(problems, "fixtures"):
                ev["people"] = fx.hometypes_and_people()
                make_custom_types(sess, m, fx, problems, ev)
                if len(fx.types) == 2:
                    ev["customShifts"] = fx.custom_shifts(start_d)
                ev["types"] = fx.types
        fixtures_ok = len(fx.types) == 2 and bool(fx.instances)
        if need_fixtures and not fixtures_ok:
            problems.append("fixtures: the custom shift types / their shifts were not created, the layout / colour / audit sections did not run")
        for flow in ("en", "he"):
            for theme in ("light", "dark"):
                if "a" in wanted and fixtures_ok:
                    for width in (1280, 375):
                        a_layout(sess, m, fx, flow, theme, width, problems, ev, start, base_labels, base_width)
                    a_chores(sess, m, fx, flow, theme, problems, ev, start)
                    a_oncall(sess, m, flow, theme, problems, ev, start)
                if "b-colour" in wanted and fixtures_ok:
                    b_colour(sess, m, fx, flow, theme, problems, ev, start, week_end, people_before)
                if "b-pages" in wanted:
                    b_pages(sess, m, flow, theme, problems, ev, start, week_end)
                if "b-users" in wanted:
                    b_users(sess, m, flow, theme, problems, ev)
        if "c-audit" in wanted and fixtures_ok:
            untick_pool(sess, m, fx, problems, ev)
            make_it_real_on_yellow(sess, m, fx, problems, ev, start)
            audit_viewers(sess, m, fx, problems, ev)
        with Section(problems, "restore-language"):
            sess.close_flow("he")
            restored = {}
            for persona, before in sess.lang_before.items():
                target = before or sess.lang_login.get(persona)
                after = restore_preferred_language(sess.page(persona, "en"), db.user_id(persona), target)
                restored[persona] = {"before": before, "afterLogin": sess.lang_login.get(persona), "target": target, "after": after}
                check(problems, after == target, f"restore-language: {persona} PreferredLanguage is {after!r}, expected {target!r}")
            ev["preferredLanguage"] = restored
    finally:
        with Section(problems, "cleanup"):
            left = fx.cleanup(ev)
            check(problems, not any(left[k] for k in ("shiftTypes", "instances", "assignments", "homeTypes")) and not left["usersNotRestored"] and left["poolRestored"],
                  f"cleanup: something is left behind: {left}")
            digest_after = db.table_digests(digest_tables)
            diff = db.diff_digests(digest_before, digest_after)
            ev["digestDiff"] = diff
            check(problems, not diff, f"cleanup: the digest of the touched tables changed: {diff}")
        if page_errors:
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
        if dialogs:
            problems.append(f"{len(dialogs)} native dialog(s): {dialogs[:3]!r}")
        ev["pageErrors"], ev["dialogs"] = page_errors[:10], dialogs[:10]
        if partial:
            problems.append(f"PARTIAL RUN (--arg sections={','.join(wanted)}): a development run is not a verdict")
        ev["problems"] = problems
        ctx.save("evidence", ev)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:80])
    return {"build": sha, "problems": 0, "layoutCombos": len(ev.get("layout", {})), "auditActions": ev.get("auditActions")}
