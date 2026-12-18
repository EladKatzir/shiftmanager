"""Plan 11 batch A1 (custom shift colours): the colour preview of /Owner/Blueprints, in the create form and in the "Edit color" dialog.

This is the A1 part of the plan's section 5.6 "test_p11a_shift_colours.py", step 1 (Preview).  Steps 2 to 10 (the painted calendars, past days,
the trainee pair, My Desk and Team, Month / Week / Day, print, palette, user theme colour, regression) belong to batch A2, which paints the
colour; A2 adds them to this file.  It writes NOTHING: it only types into the form and the dialog and never presses Create or Save, so there are
no fixtures and no cleanup.

For each of the colours below (the 5.5.1 golden rows #FFFF00, #777777, #757575, #0000FF, #F8F8F8, #202A3A) it sets the colour input, un-ticks
"No color", fires ``input`` and ``change`` as a person would, and checks, in the create form first and then in the edit dialog:

  * the computed ``color`` of the sample chip in BOTH panes (light and dark) equals the golden text colour of the colour
    (``tests/js/fixtures/shift-type-readable-text.json``, the same file the xUnit and the Node tests read);
  * the readout is visible, names the text colour (Black or White) and shows the contrast ratio with one decimal (within 0.1 of the golden ratio);
  * the light warning shows only for #F8F8F8 and the dark warning only for #202A3A;
  * with "No color" ticked again the readout is hidden, the "No color" line is shown, and neither warning shows.

Run on a lane (the plan assigns lane 2), after ``run_isolated.ps1 -Lane 2``:
    python tests\\e2e\\notes-excel\\run_e2e.py --lane 2 --only test_p11a_shift_colours
Opt-in (``DEFAULT = False``).  Written by batch A1; NOT run by its author (the build policy of that batch forbade starting a lane).
"""
import json
import os
import re

import common
import ui

TAGS = ("p11a", "shift-colours", "css")
DEFAULT = False

PERSONAS = (common.OWNER_PERSONA, common.DEFAULT_PERSONA, "areaadmin")      # the first one that gets /Owner/Blueprints
PAGE = "/Owner/Blueprints"

COLOURS = ("#FFFF00", "#777777", "#757575", "#0000FF", "#F8F8F8", "#202A3A")
WARN_LIGHT = {"#F8F8F8"}
WARN_DARK = {"#202A3A"}

FIXTURE = os.path.join(common.WORKTREE_DIR, "tests", "js", "fixtures", "shift-type-readable-text.json")

# One scope per form: the create block, then the edit dialog (opened through the first "Edit color" button of the list).
SCOPES = {
    "create": {"colour": "#NewShiftColor", "none": "#NewShiftNoColor", "root": '[data-shift-color-preview][data-pv-color-input="NewShiftColor"]'},
    "edit": {"colour": "#editColorValue", "none": "#editColorNone", "root": '#editColorModal [data-shift-color-preview]'},
}

READ_JS = """(rootSel) => {
    const root = document.querySelector(rootSel);
    if (!root) return {found: false};
    const rgb = (el) => el ? getComputedStyle(el).color : null;
    const shown = (role) => { const e = root.querySelector('[data-role="' + role + '"]'); return !!e && !e.hidden && getComputedStyle(e).display !== 'none'; };
    const text = (role) => { const e = root.querySelector('[data-role="' + role + '"]'); return e ? e.textContent.trim() : null; };
    const pane = (name) => root.querySelector('[data-pv-pane="' + name + '"]');
    return {
        found: true,
        chipLight: rgb(pane('light') && pane('light').querySelector('.shift-color-preview__chip')),
        chipDark: rgb(pane('dark') && pane('dark').querySelector('.shift-color-preview__chip')),
        readoutShown: shown('readout'), noneShown: shown('none'),
        warnLight: shown('warn-light'), warnDark: shown('warn-dark'),
        textName: text('text-name'), ratio: text('ratio'),
    };
}"""

SET_JS = """([colourSel, noneSel, hex, none]) => {
    const c = document.querySelector(colourSel), n = document.querySelector(noneSel);
    const fire = (el, type) => el.dispatchEvent(new Event(type, {bubbles: true}));
    n.checked = none; fire(n, 'input'); fire(n, 'change');
    if (hex) { c.value = hex; fire(c, 'input'); fire(c, 'change'); }
}"""


def rgb_of(hex_):
    h = hex_.lstrip("#")
    return "rgb(%d, %d, %d)" % (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16))


def run(ctx):
    problems, evidence = [], {"fixture": FIXTURE, "scopes": {}}
    with open(FIXTURE, encoding="utf-8") as f:
        golden = {g["hex"].upper(): g for g in json.load(f)["golden"]}
    for hx in COLOURS:
        if hx not in golden:
            problems.append(f"fixture: no golden row for {hx}")
    page = None
    for persona in PERSONAS:
        _, page = ctx.login(persona)
        resp = ui.goto(page, PAGE, expect_ok=False)
        if resp is not None and resp.status == 200 and ui.path_of(page.url) == PAGE:
            evidence["actor"] = persona
            break
        page = None
    assert page is not None, f"no persona could open {PAGE}"
    page_errors = []
    page.on("pageerror", lambda e: page_errors.append(str(e)))

    for scope, sel in SCOPES.items():
        if scope == "edit":
            btn = page.locator(".edit-color-btn").first
            if btn.count() == 0:
                problems.append("edit: the list shows no 'Edit color' button (no custom shift type this persona may edit) - the dialog was NOT driven")
                continue
            btn.click()
            page.wait_for_selector("#editColorModal.is-open")
        rec = evidence["scopes"].setdefault(scope, {})
        root = sel["root"]
        for hx in COLOURS:
            page.evaluate(SET_JS, [sel["colour"], sel["none"], hx, False])
            got = page.evaluate(READ_JS, root)
            rec[hx] = got
            if not got.get("found"):
                problems.append(f"{scope} {hx}: the preview root {root!r} was not found")
                continue
            g = golden.get(hx)
            if g is None:
                continue
            want = rgb_of(g["text"])
            for pane_name, key in (("light", "chipLight"), ("dark", "chipDark")):
                if got[key] != want:
                    problems.append(f"{scope} {hx}: the {pane_name} chip text is {got[key]!r}, expected {want} ({g['text']})")
            if not got["readoutShown"] or got["noneShown"]:
                problems.append(f"{scope} {hx}: the readout must show and the 'No color' line must not (readout={got['readoutShown']}, none={got['noneShown']})")
            name_ok = (got["textName"] or "").lower() in (("black", "שחור") if g["text"] == "#000000" else ("white", "לבן"))
            if not name_ok:
                problems.append(f"{scope} {hx}: the readout names {got['textName']!r}, expected the {g['text']} text colour")
            m = re.fullmatch(r"(\d+\.\d):1", got["ratio"] or "")
            if not m or abs(float(m.group(1)) - g["solid"]) > 0.1:
                problems.append(f"{scope} {hx}: the ratio reads {got['ratio']!r}, expected {g['solid']:.1f}:1")
            if got["warnLight"] != (hx in WARN_LIGHT):
                problems.append(f"{scope} {hx}: the light-mode warning is {'shown' if got['warnLight'] else 'hidden'}, expected {'shown' if hx in WARN_LIGHT else 'hidden'}")
            if got["warnDark"] != (hx in WARN_DARK):
                problems.append(f"{scope} {hx}: the dark-mode warning is {'shown' if got['warnDark'] else 'hidden'}, expected {'shown' if hx in WARN_DARK else 'hidden'}")
        # "No color" ticked again: the readout goes, the line comes back, no warning.
        page.evaluate(SET_JS, [sel["colour"], sel["none"], None, True])
        off = page.evaluate(READ_JS, root)
        rec["none"] = off
        if off.get("found") and (off["readoutShown"] or not off["noneShown"] or off["warnLight"] or off["warnDark"]):
            problems.append(f"{scope} none: ticking 'No color' must hide the readout and both warnings and show the 'No color' line ({off!r})")
        ui.shot(page, f"p11a_preview_{scope}")
        if scope == "edit":
            page.evaluate("() => { const m = document.getElementById('editColorModal'); m.classList.remove('is-open'); m.style.display = 'none'; }")

    if page_errors:
        problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
    evidence["problems"] = problems
    ctx.save("evidence", evidence)
    assert not problems, f"{len(problems)} problem(s):\n  - " + "\n  - ".join(problems)
    return {"actor": evidence.get("actor"), "colours": len(COLOURS), "scopes": list(evidence["scopes"])}
