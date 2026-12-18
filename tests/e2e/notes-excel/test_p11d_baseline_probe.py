"""Baseline comparison probe for the findings of ``test_p11d_hometype_combined``: is the problem there on the Justice-only baseline too?

Run it on a lane started on the build to compare (``run_isolated.ps1 -Lane 2 -Build f8eb2dc``) and on the merged build, and compare the two
evidence files.  It measures three things on ``/Admin/HomeTypes`` of the molecule that exist on BOTH builds:

  * the override editor: does it become visible after "Edit override pattern" (``visibility`` / ``opacity`` of ``#override-editor``)?
  * the out-of-date banner (``.alert--warning.regen-banner``): contrast of its text in light, and of its blue button in dark;
  * the blue primary button of the page in dark.

It never fails on what it measures (it is a probe: the numbers go to the evidence); it fails only when the page or the fixture does not work.
Fixture (labelled ``QA-p11dprobe-<run id>``, removed in a ``finally``): one HomeTypes row with ``LastGeneratedAt`` NULL and one person pointed at it
by ``Users.HomeTypeId`` (the build under test may not have the rotation sync, and the probe must not depend on it).  ``DEFAULT = False``.
"""
import json

import common
import db
import scn
import ui
from probe_kit import set_culture

TAGS = ("p11d", "baseline-probe")
DEFAULT = False

ACTOR = "moladmin_oren"
PERSON = 78          # an Alhut person of desk Tzafona (Users.Id), no rotation at the start


def run(ctx):
    import test_p11d_hometype_combined as P   # the measuring scripts are shared on purpose

    ids = scn.Ids()
    label = db.qa_label("p11dprobe")
    actor = db.user_id(common.persona_email(ACTOR))
    person_before = db.q("SELECT HomeTypeId FROM Users WHERE Id = ?", (PERSON,))[0]["HomeTypeId"]
    pref_before = db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (actor,))
    ev = {"label": label, "person": PERSON}      # the build sha is in the run's summary.json (config.buildSha)
    ht = None
    problems = []
    try:
        db.fixture_write(
            "INSERT INTO HomeTypes (CompanyId, CreatedAt, CreatedBy, DerivedRule, IsActive, MoleculeId, Name, NameHe, PatternJson, LastGeneratedAt, UpdatedAt) "
            "VALUES (?, '2026-12-18 08:00:00', ?, ?, 1, ?, ?, NULL, NULL, NULL, '2026-12-18 08:00:00')",
            (ids.desk, actor, json.dumps({"CycleWeeks": 2, "HomeDays": [1, 2], "WeekOffsets": [0], "Anchor": "2026-11-30"}), ids.mol, label), label=label)
        ht = db.scalar("SELECT Id FROM HomeTypes WHERE Name = ?", (label,))
        db.fixture_write("UPDATE Users SET HomeTypeId = ? WHERE Id = ?", (ht, PERSON), label=label)
        context, page = ctx.login(ACTOR)
        set_culture(context, "en-US")
        try:
            resp = ui.goto(page, f"/Admin/HomeTypes?MoleculeId={ids.mol}", expect_ok=False)
            ev["status"] = resp.status if resp else None
            if not resp or resp.status != 200:
                problems.append(f"the page did not open: {ev['status']}")
            else:
                ev["banners"] = page.locator(".regen-banner").count()
                for theme in ("light", "dark"):
                    page.evaluate(P.THEME_JS, theme)
                    got = page.evaluate(P.TEXTS_JS, ".regen-banner")
                    ev[f"banner-{theme}"] = [{"text": g["text"][:30], "ratio": g["ratio"], "color": g["color"], "bg": g["bg"]} for g in got]
                    ev[f"bannerMin-{theme}"] = min([g["ratio"] for g in got] or [0])
                    ui.shot(page, f"p11d_probe_banner_{theme}")
                page.evaluate(P.THEME_JS, "light")
                # the people row of the rotation, then the override editor
                page.evaluate("""(id) => { const s = document.getElementById('user-section-' + id); if (s) { s.hidden = false; s.style.display = ''; } }""", ht)
                btn = page.locator(f"#user-section-{ht} [data-home-type-override], #user-section-{ht} [onclick^='openOverrideEditor']").first
                ev["overrideButtons"] = page.locator(f"#user-section-{ht} [data-home-type-override], #user-section-{ht} [onclick^='openOverrideEditor']").count()
                if ev["overrideButtons"]:
                    btn.click()
                    ui.poll_until(page, """async () => { const e = document.getElementById('override-editor'); return !!e && !e.hidden && getComputedStyle(e).display !== 'none'; }""", timeout=8000)
                    ev["overrideEditor"] = page.evaluate("""() => { const e = document.getElementById('override-editor'), cs = getComputedStyle(e), r = document.getElementById('override-dates').getBoundingClientRect();
                        return {hidden: e.hidden, className: e.className, inlineStyle: e.getAttribute('style'), display: cs.display, visibility: cs.visibility, opacity: cs.opacity, textareaW: Math.round(r.width), textareaH: Math.round(r.height)}; }""")
                    ev["overrideEditorVisible"] = ev["overrideEditor"]["visibility"] == "visible" and float(ev["overrideEditor"]["opacity"]) > 0.9
                    ui.shot(page, "p11d_probe_override_editor")
                else:
                    problems.append("no override button on the rotation's people row")
        finally:
            ctx.close_context(context, "probe")
    finally:
        if ht is not None:
            db.fixture_write("UPDATE Users SET HomeTypeId = ? WHERE Id = ?", (person_before, PERSON), label=label)
            db.fixture_write("DELETE FROM HomeTypes WHERE Id = ?", (ht,), label=label)
        # the page's requests learned en-US for the actor: put the stored language back
        if pref_before and db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (actor,)) != pref_before:
            context, page = ctx.login(ACTOR)
            try:
                set_culture(context, pref_before)
                ui.goto(page, "/My")
            finally:
                ctx.close_context(context, "probe-lang")
        ev["cleanup"] = {"homeTypeLeft": db.count("HomeTypes", "Name = ?", (label,)), "personHomeType": db.scalar("SELECT HomeTypeId FROM Users WHERE Id = ?", (PERSON,)),
                         "prefAfter": db.scalar("SELECT PreferredLanguage FROM Users WHERE Id = ?", (actor,)), "prefBefore": pref_before}
    ev["problems"] = problems
    ctx.save("evidence", ev)
    if problems:
        raise AssertionError("; ".join(problems))
    return ev
