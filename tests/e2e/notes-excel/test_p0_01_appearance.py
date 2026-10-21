"""P0-01 appearance proof: every legitimate chip and tab dot must look exactly as it did before the fix.

Run on the base build and on the P0-01 build (``run_isolated.ps1 -Build <sha>`` for each), then compare:

    python run_e2e.py --only test_p0_01_appearance                                   # on the base build -> evidence JSON
    python run_e2e.py --only test_p0_01_appearance --arg compare=<that JSON path>    # on the P0-01 build -> diff, fails on any difference

The test seeds one fixture of each chip kind through the app's own endpoints (a shift assignment, an on-duty with a benign note, a
typed and an untyped chore, a text entry "B", an Overview note "C") plus two QA tabs (one valid colour, one without colour), then
captures for the Shifts by-shift and by-person views, Chores, On-Call and Overview:

* for every chip: the inline ``style``, ``data-role-color`` / ``data-entry-type`` and the COMPUTED styles that carry the look
  (all four borders incl. ``border-inline-start`` - the one the R15 ruling protects - font, opacity, background, colour, outline,
  and the ``--_role-color`` custom property);
* an element screenshot of each row that holds chips and of the tab strip, with its SHA-256 (identical bytes = identical pixels);
* every tab dot of the Shifts strip.

A run on ONE build also checks the shape R15 requires: a role-token chip carries ``--_role-color: <token>``, a hex chip carries
``--_role-color: <hex>``, a chip with no role carries neither.  With ``--arg compare=<json>`` the computed styles of the two builds
must be identical; differing screenshot hashes are reported (``screenshotsDiffer``) but are evidence, not a failure.

Opt-in (``DEFAULT = False``): it writes fixtures into the isolated DB (cancelled rows remain), so use a fresh copy for anything else.
For a pixel-identical comparison run it FIRST on a fresh copy of each build, on the same day: the run works in the first clean
window, and a copy that already holds earlier runs' cancelled rows moves that window later (chip keys are window-relative, so the
computed-style comparison does not depend on it; the screenshots do show the dates of the row they cover).
"""
import datetime
import hashlib
import json
import os
import time

import common
import db
import scn
import ui

TAGS = ("p0-01", "appearance")
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA

TOKENS = ("chore", "duty", "text-entry", "overview-note", "shift")
VALID_TAB = ("valid", "#1E88E5")
NO_COLOR_TAB = ("nocolor", None)

PROPS = ["borderInlineStartWidth", "borderInlineStartStyle", "borderInlineStartColor",
         "borderTopWidth", "borderTopStyle", "borderTopColor", "borderRightWidth", "borderRightStyle", "borderRightColor",
         "borderBottomWidth", "borderBottomStyle", "borderBottomColor", "borderLeftWidth", "borderLeftStyle", "borderLeftColor",
         "fontStyle", "fontSize", "fontWeight", "opacity", "backgroundColor", "color",
         "outlineStyle", "outlineWidth", "outlineColor", "paddingInlineStart", "display"]

CHIPS_JS = r"""(props) => {
  const out = [];
  document.querySelectorAll('.excel-calendar__cell[data-row-id][data-date]').forEach(cell => {
    const chips = Array.from(cell.querySelectorAll('.excel-calendar__assignment'));
    chips.forEach((a, idx) => {
      const cs = getComputedStyle(a);
      const p = {};
      props.forEach(k => { p[k] = cs[k]; });
      out.push({ key: cell.dataset.rowId + '|' + cell.dataset.date + '|' + idx,
                 text: a.textContent.trim().replace(/\s+/g, ' '),
                 styleAttr: a.getAttribute('style'), roleColor: a.getAttribute('data-role-color'),
                 entryType: a.getAttribute('data-entry-type'), roleVar: cs.getPropertyValue('--_role-color'), props: p });
    });
  });
  return out;
}"""

STRIP_JS = r"""() => Array.from(document.querySelectorAll('.cal-tabs a.cal-tab')).map(a => {
  const dot = a.querySelector('.cal-tab__dot');
  const cs = dot ? getComputedStyle(dot) : null;
  return { name: ((a.querySelector('bdi') || a).textContent || '').trim(), active: a.classList.contains('cal-tab--active'),
           dotStyle: dot ? dot.getAttribute('style') : null, dotBg: cs ? cs.backgroundColor : null, dotOutline: cs ? cs.outlineStyle : null,
           dotWidth: cs ? cs.width : null, dotHeight: cs ? cs.height : null };
})"""


def _sha(path):
    with open(path, "rb") as f:
        return hashlib.sha256(f.read()).hexdigest()


def _shot_row(page, row_id, name):
    """Element screenshot of a row (or None when the row is not on the page) -> {file, sha256}."""
    loc = page.locator(f'tr[data-row-id="{row_id}"]')
    if loc.count() == 0:
        return None
    ui.reveal_row(page, row_id)
    path = os.path.join(common.evid_dir(), name + ".png")
    loc.first.screenshot(path=path)
    return {"file": os.path.basename(path), "sha256": _sha(path)}


def _capture_pages(page, ids, start, sha, colored_rows):
    pages = {}
    spec = [
        ("shifts_byshift", ids.shifts(start, "shift"), [ids.row_shift(ids.st_morning)] + list(colored_rows)),
        ("shifts_byperson", ids.shifts(start, "user"), [ids.row_user()]),
        ("chores", f"/Calendar/Chores?Start={start}", [ids.row_user()]),
        ("oncall", f"/Calendar/OnCall?Start={start}", ["dutytype-0"]),
        ("overview", f"/Calendar/Overview?Start={start}", [ids.row_user()]),
    ]
    for key, url, rows in spec:
        ui.goto(page, url)
        for r in rows:
            ui.reveal_row(page, r)
        chips = page.evaluate(CHIPS_JS, PROPS)
        for c in chips:                       # <row>|<date>|<n> -> <row>|W+<days>|<n>: the two builds may run in different windows
            row_id, day, n = c["key"].split("|")
            c["key"] = f"{row_id}|W+{(datetime.date.fromisoformat(day) - datetime.date.fromisoformat(start)).days}|{n}"
        shots = {r: _shot_row(page, r, f"p0_01_{sha}_{key}_{r.replace('-', '_')}") for r in rows}
        if key == "shifts_byshift":
            shots["tab_strip"] = None
            if page.locator(".cal-tabs").count():
                path = os.path.join(common.evid_dir(), f"p0_01_{sha}_shifts_tab_strip_appearance.png")
                page.locator(".cal-tabs").first.screenshot(path=path)
                shots["tab_strip"] = {"file": os.path.basename(path), "sha256": _sha(path)}
        pages[key] = {"url": url, "chips": chips, "screenshots": shots}
        if key == "shifts_byshift":
            pages[key]["tabStrip"] = page.evaluate(STRIP_JS)
    return pages


def _shape_problems(pages):
    """R15: a token chip carries ``--_role-color: <token>``, a hex chip ``--_role-color: <hex>``, a role-less chip neither."""
    import re
    out = []
    for key, p in pages.items():
        for c in p["chips"]:
            rc, style = c["roleColor"] or "", (c["styleAttr"] or "").strip()
            if rc in TOKENS:
                want = f"--_role-color: {rc}"
            elif re.fullmatch(r"#[0-9A-Fa-f]{6}", rc):
                want = f"--_role-color: {rc}"
            else:
                want = ""
            if style != want:
                out.append(f"{key} {c['key']}: data-role-color={rc!r} but style={style!r}, expected {want!r}")
    return out


def _diff(base, head):
    """Property-level differences between two captures -> list of strings."""
    out = []
    for key in sorted(set(base["pages"]) | set(head["pages"])):
        b, h = base["pages"].get(key), head["pages"].get(key)
        if b is None or h is None:
            out.append(f"{key}: page captured on one build only")
            continue
        bm, hm = {c["key"]: c for c in b["chips"]}, {c["key"]: c for c in h["chips"]}
        for ck in sorted(set(bm) | set(hm)):
            if ck not in bm or ck not in hm:
                out.append(f"{key} {ck}: chip present on one build only")
                continue
            for field in ("text", "styleAttr", "roleColor", "entryType", "roleVar"):
                if bm[ck][field] != hm[ck][field]:
                    out.append(f"{key} {ck}: {field} {bm[ck][field]!r} -> {hm[ck][field]!r}")
            for prop in PROPS:
                if bm[ck]["props"][prop] != hm[ck]["props"][prop]:
                    out.append(f"{key} {ck}: computed {prop} {bm[ck]['props'][prop]!r} -> {hm[ck]['props'][prop]!r}")
        if b.get("tabStrip") != h.get("tabStrip"):
            out.append(f"{key}: tab strip {b.get('tabStrip')!r} -> {h.get('tabStrip')!r}")
    return out


def _screens_differ(base, head):
    out = []
    for key in sorted(set(base["pages"]) & set(head["pages"])):
        bs, hs = base["pages"][key]["screenshots"], head["pages"][key]["screenshots"]
        for name in sorted(set(bs) & set(hs)):
            if (bs[name] or {}).get("sha256") != (hs[name] or {}).get("sha256"):
                out.append(f"{key}/{name}")
    return out


def run(ctx):
    ids = scn.Ids()
    window = db.clean_window(weeks=2)
    start = window.d(0)
    label = db.qa_label("appearance")
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    notes = []
    context, page = ctx.login(PERSONA)
    ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
    made = {}
    colored = {}      # {"home": id, "offline": id} - shift types with a hex RowColor
    tabs = []
    try:
        subj = ids.subject
        made["assign"] = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ids.st_morning, "date": window.d(1), "userId": subj})
        # Shift types that carry a hex RowColor (the molecule's HOME #F8E7B1 and OFFLINE #E0E0E0): these chips get --_role-color: <hex>.
        for tag, key, day in (("home", "HOME", window.d(0)), ("offline", "OFFLINE", window.d(5))):
            st = db.scalar("SELECT Id FROM ShiftTypes WHERE MoleculeId = ? AND Key = ? AND JobTypeId IS NULL", (ids.mol, key))
            assert st, f"the molecule has no {key} shift type"
            colored[tag] = st
            made["assign_" + tag] = scn.post_override(page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": st, "date": day, "userId": subj})
        # No on-duty note anywhere here: a note IS the defect (it became the chip's role on the base build), and test_p0_01_css_injection
        # owns that case.  This test compares only chips whose role is legitimate.
        made["onduty"] = scn.post_override(page, "/Api/Calendar/QuickAddOnDuty", {"date": window.d(2), "assigneeId": subj, "onDutyType": 0})
        # no notes at all (the Lead type needs an officer rank the subject does not have, so this is Hakam on another day)
        made["onduty_nonote"] = scn.post_override(page, "/Api/Calendar/QuickAddOnDuty", {"date": window.d(6), "assigneeId": subj, "onDutyType": 0})
        ct = db.q("SELECT Id FROM ChoreTypes WHERE MoleculeId = ? AND IsActive = 1 ORDER BY Id LIMIT 1", (ids.mol,))
        typed = {"date": window.d(3), "assigneeId": subj, "title": "QA-APPEARANCE-CHORE-TYPED", "notes": None, "moleculeId": ids.mol}
        if ct:
            typed["choreTypeId"] = ct[0]["Id"]
        made["chore_typed"] = scn.post_override(page, "/Api/Calendar/QuickAddChore", typed)
        made["chore_plain"] = scn.post_override(page, "/Api/Calendar/QuickAddChore",
                                                {"date": window.d(5), "assigneeId": subj, "title": "QA-APPEARANCE-CHORE-PLAIN", "notes": None, "moleculeId": ids.mol})
        made["textB"] = scn.brief(ui.api_post(page, "/Api/Calendar/QuickAddTextEntry", {"userId": subj, "date": window.d(4), "text": "QA-APPEARANCE-B"}))
        made["noteC"] = scn.brief(ui.api_post(page, "/Calendar/Overview?handler=SaveNote", {"userId": subj, "date": window.d(4), "note": "QA-APPEARANCE-C"}))
        bad = {k: v["status"] for k, v in made.items() if v["status"] != 200}
        assert not bad, f"appearance fixtures failed: {bad}"

        top_sort = db.scalar("SELECT COALESCE(MAX(SortOrder), 0) FROM ShiftTabs WHERE MoleculeId = ? AND JobTypeId = ?", (ids.mol, ids.jt)) or 0
        created_at = db.scalar("SELECT CreatedAt FROM ShiftTabs ORDER BY Id LIMIT 1") or time.strftime("%Y-%m-%d %H:%M:%S.0000000")
        for n, (key, color) in enumerate((VALID_TAB, NO_COLOR_TAB), start=1):
            # The names are the same on every build (the tab strip is compared); the run's label rides in a SQL comment, which
            # satisfies fixture_write's "an INSERT carries its label" rule without changing what the page shows.
            _, rid = db.fixture_write(
                "INSERT INTO ShiftTabs (MoleculeId, JobTypeId, NameEn, NameHe, PrioritizeCompanyUsers, Color, SortOrder, IsActive, CreatedAt) "
                f"VALUES (?, ?, ?, ?, 1, ?, ?, 1, ?) /* {label} */",
                (ids.mol, ids.jt, f"QA-appearance-{key}", f"QA-appearance-{key}-he", color, top_sort + n, created_at), label=label)
            tabs.append(rid)

        pages = _capture_pages(page, ids, start, sha, [ids.row_shift(s) for s in colored.values()])
        capture = {"build": ctx.cfg.build_sha, "window": window.record(), "fixtures": {k: v["status"] for k, v in made.items()}, "pages": pages}
        path = ctx.save("appearance", capture)

        problems = _shape_problems(pages)
        roles = {}
        for p in pages.values():
            for c in p["chips"]:
                roles[c["roleColor"] or ""] = roles.get(c["roleColor"] or "", 0) + 1
        for needed in ("text-entry", "overview-note"):
            if not roles.get(needed):
                problems.append(f"coverage: no chip with data-role-color={needed!r} was captured (roles seen: {roles})")
        for want in ("#F8E7B1", "#E0E0E0"):
            if not roles.get(want):
                problems.append(f"coverage: no shift-type chip with RowColor {want} was captured (roles seen: {roles})")
        if not any(r.startswith("#") and r not in ("#F8E7B1", "#E0E0E0") for r in roles):
            problems.append(f"coverage: no chore-type hex chip was captured (roles seen: {roles})")
        strip = pages["shifts_byshift"].get("tabStrip") or []
        by_name = {t["name"]: t for t in strip}
        valid = next((t for n, t in by_name.items() if n in ("QA-appearance-valid", "QA-appearance-valid-he")), None)
        if not valid or valid["dotStyle"] is None or valid["dotBg"] != "rgb(30, 136, 229)":
            problems.append(f"coverage: the valid-colour QA tab dot is missing or wrong in the strip: {valid!r}")

        result = {"build": sha, "evidenceJson": path, "rolesSeen": roles, "chips": sum(len(p["chips"]) for p in pages.values())}
        cmp_path = ctx.args.get("compare")
        if cmp_path:
            with open(cmp_path, encoding="utf-8") as f:
                base = json.load(f)
            diffs = _diff(base, capture)
            result["comparedWith"] = {"build": base.get("build"), "file": cmp_path, "differences": len(diffs),
                                      "screenshotsDiffer": _screens_differ(base, capture)}
            problems += [f"differs from {str(base.get('build'))[:7]}: {d}" for d in diffs[:60]]
        assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:80])
        return result
    finally:
        # cleanup through the app's own endpoints (the page is on a calendar view: go back to the reload-free actor page first)
        try:
            ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
            for r in db.q("SELECT Id FROM OnDuties WHERE UserId = ? AND Date >= ? AND Date <= ? AND CanceledAt IS NULL", (ids.subject, window.d(0), window.d(6))):
                ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]})
            for r in db.q("SELECT Id FROM Chores WHERE UserId = ? AND Date >= ? AND Date <= ? AND CanceledAt IS NULL AND Title LIKE 'QA-APPEARANCE-%'", (ids.subject, window.d(0), window.d(6))):
                ui.api_post(page, "/Api/Calendar/DeleteChore", {"id": r["Id"]})
            for r in db.q("SELECT Id FROM CalendarTextEntries WHERE Text LIKE 'QA-APPEARANCE-%'"):
                ui.api_post(page, "/Api/Calendar/DeleteTextEntry", {"id": r["Id"]})
            ui.api_post(page, "/Calendar/Overview?handler=SaveNote", {"userId": ids.subject, "date": window.d(4), "note": ""})
            for r in db.q("SELECT sa.Id FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE sa.UserId = ? AND substr(si.WorkDate, 1, 10) >= ? AND substr(si.WorkDate, 1, 10) <= ?",
                          (ids.subject, window.d(0), window.d(6))):
                ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]})
        except Exception as ex:  # noqa: BLE001 - recorded in the run notes (the fixtures stay labelled QA-)
            notes.append(f"appearance cleanup through the app failed: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        db.fixture_write("DELETE FROM ShiftTabs WHERE NameEn LIKE ?", ("QA-appearance-%",), label=label)
        ctx.notes.extend(notes)
