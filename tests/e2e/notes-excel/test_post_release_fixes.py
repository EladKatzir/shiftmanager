"""Post-release fixes (6.3.0 open items L3, L8) and a measurement of L5/L33: three read-only browser sections.

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane 4 --only "test_post_release_fixes*"``.  Lanes 2-5 only, never lane 1, never the live :5000 database.
It writes nothing (no fixtures), so there is nothing to clean up.

Sections (a failing or crashing section is RECORDED and the run continues):
  1 landing cards   /Calendar in every way a page is light or dark (the explicit data-theme choice, and no choice with the system scheme dark / light, and an
                    explicit light choice over a dark system): in the two DARK modes the Shifts, Chores and On-call cards' title, description and action text is
                    >= 4.5 : 1 against BOTH stops of the card's own gradient, at rest and while the pointer is on the card (L3: the shared dark link
                    colour used to win); the light modes are recorded only (white on the pastel gradient is the owner's L4 decision)
  2 header 375 px   MEASURED ONLY (L5 / L33 stay open, owner decision): in English a 375 px wide window scrolls sideways (the shell header's right group is
                    467 px wide and the header has a fixed height, so wrapping it overlaps the page: tried and reverted); Hebrew fits.  The widths go to the
                    notes and the evidence; nothing fails.
  3 custom row      /Calendar/Table (L8): the add-row button is on the page in molecule mode; with the Excel calendar flags on the page is redirected
                    to the Shifts page (L2) and only a note is recorded

Evidence: screenshots and ``evidence.json``.
"""
import re

import common
import scn
import ui
import db
from probe_kit import Section, check, set_culture, preferred_language, restore_preferred_language

TAGS = ("p11", "post-release", "css")
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA

# (name, the data-theme attribute or None = no attribute at all, the emulated prefers-color-scheme)
THEME_MODES = (("light", "light", "light"), ("dark", "dark", "light"), ("system-dark", None, "dark"),
               ("system-light", None, "light"), ("light-over-system-dark", "light", "dark"))
DARK_MODES = ("dark", "system-dark")
CARDS = ("shifts", "chores", "oncall")

CARD_JS = r"""(kind) => {
  const a = document.querySelector('a.calendar-card--' + kind);
  if (!a) return null;
  const rgb = s => (s.match(/rgba?\(([^)]*)\)/) || [null, ''])[1].split(',').slice(0, 3).map(x => parseFloat(x));
  const cs = x => getComputedStyle(x);
  const stops = (cs(a).backgroundImage.match(/rgba?\([^)]*\)/g) || []).map(rgb);
  const part = sel => { const e = a.querySelector(sel); return e ? { color: rgb(cs(e).color), opacity: parseFloat(cs(e).opacity) } : null; };
  return { link: rgb(cs(a).color), title: part('.calendar-card__title'), desc: part('.calendar-card__description'),
           action: part('.calendar-card__action'), stops, bg: cs(a).backgroundImage.slice(0, 160) };
}"""

WIDE_JS = r"""() => Array.from(document.querySelectorAll('.app-header, .app-header *')).map(e => ({ e, r: e.getBoundingClientRect() }))
  .filter(x => x.r.width > 0 && (x.r.right > document.documentElement.clientWidth + 1 || x.e.classList.contains('app-header-right') || x.e.parentElement.classList.contains('app-header-right') || x.e.classList.contains('app-header')))
  .slice(0, 24)
  .map(x => ({ tag: x.e.tagName.toLowerCase(), cls: (x.e.className && x.e.className.baseVal === undefined ? x.e.className : '').toString().slice(0, 60),
               id: x.e.id, left: Math.round(x.r.left), right: Math.round(x.r.right), width: Math.round(x.r.width), text: (x.e.innerText || '').trim().slice(0, 24) }))"""

SCROLL_JS = "() => ({ scroll: document.documentElement.scrollWidth, client: document.documentElement.clientWidth, " \
            "body: document.body.scrollWidth, right: (document.querySelector('.app-header-right')||{getBoundingClientRect:()=>({right:0})}).getBoundingClientRect().right })"


def lum(c):
    def ch(v):
        v /= 255.0
        return v / 12.92 if v <= 0.03928 else ((v + 0.055) / 1.055) ** 2.4
    return 0.2126 * ch(c[0]) + 0.7152 * ch(c[1]) + 0.0722 * ch(c[2])


def contrast(a, b):
    la, lb = lum(a), lum(b)
    return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)


def run(ctx):
    ids = scn.Ids()
    problems, notes, evidence = [], [], {}
    page_errors = []
    context, page = ctx.login(PERSONA)
    page.on("pageerror", lambda e: page_errors.append(str(e)))
    uid = db.user_id(PERSONA)
    pref_before = preferred_language(uid)                # section 2 pins the English culture: the stored preference is put back at the end

    # ---------------------------------------------------------------------------------------------------------- 1. landing cards
    with Section(problems, "1/landing-cards"):
        ui.goto(page, "/Calendar")
        found = [k for k in CARDS if page.evaluate(CARD_JS, k)]
        check(problems, len(found) == 3, f"1: the landing page should offer the three cards, found {found!r}")
        lowest = {}
        for mode, attr, scheme in THEME_MODES:
            page.emulate_media(color_scheme=scheme)
            page.wait_for_timeout(400)                   # site.js re-sets data-theme when the scheme CHANGES: let that settle, then set / clear the attribute
            page.evaluate("(a) => { const r = document.documentElement; if (a === null) r.removeAttribute('data-theme'); else r.setAttribute('data-theme', a); }", attr)
            page.wait_for_timeout(200)
            for kind in found:
                for state in ("rest", "hover"):
                    if state == "hover":
                        page.hover(f"a.calendar-card--{kind}")
                        page.wait_for_timeout(350)       # the card transitions
                    else:
                        page.mouse.move(2, 2)
                        page.wait_for_timeout(350)
                    d = page.evaluate(CARD_JS, kind)
                    if not d or len(d["stops"]) < 2:
                        check(problems, False, f"1/{mode}/{kind}/{state}: the card has no two-stop gradient: {d!r}")
                        continue
                    for part in ("title", "desc", "action"):
                        p = d[part]
                        if not p:
                            continue
                        worst = min(contrast(p["color"], s) for s in d["stops"])
                        lowest[f"{mode}/{kind}/{state}/{part}"] = round(worst, 2)
                        # the description is drawn at opacity .9: the rest of the ink shows the stop through, so the floor is measured on the blend
                        if p["opacity"] < 1:
                            blend = [[round(c * p["opacity"] + s * (1 - p["opacity"])) for c, s in zip(p["color"], stop)] for stop in d["stops"]]
                            worst = min(contrast(b, s) for b, s in zip(blend, d["stops"]))
                            lowest[f"{mode}/{kind}/{state}/{part}"] = round(worst, 2)
                        if mode in DARK_MODES:                               # the light theme's white-on-gradient look is the owner's L4 decision: recorded, not judged here
                            check(problems, worst >= 4.5, f"1/{mode}/{kind}/{state}/{part}: contrast {worst:.2f} : 1 < 4.5 (color {p['color']}, stops {d['stops']})")
            if mode == "dark":
                page.mouse.move(2, 2)
                ui.shot(page, "post_release_landing_dark")
        page.emulate_media(color_scheme="light")
        page.evaluate("() => document.documentElement.setAttribute('data-theme', 'dark')")
        page.mouse.move(2, 2)
        evidence["landingContrast"] = lowest
        evidence["landingLowestDark"] = min((v for k, v in lowest.items() if k.split("/")[0] in DARK_MODES), default=None)

    # ---------------------------------------------------------------------------------------------------------- 2. header at 375 px
    with Section(problems, "2/header-375"):
        page.set_viewport_size({"width": 375, "height": 812})
        measured = {}
        for culture in ("en-US", "he-IL"):
            set_culture(context, culture)
            for name, path in (("overview", "/Calendar/Overview"), ("team", "/Calendar/Team")):
                ui.goto(page, path, expect_ok=False)
                m = page.evaluate(SCROLL_JS)
                m["title"] = page.evaluate("() => { const t = document.querySelector('.app-header .app-header-left'); return t ? Math.round(t.getBoundingClientRect().width) : null; }")
                m["wide"] = page.evaluate(WIDE_JS)
                measured[f"{culture}/{name}"] = m
                ui.shot(page, f"post_release_header_{name}_{culture}_375")
        evidence["header375"] = measured
        page.set_viewport_size({"width": 1280, "height": 900})
        set_culture(context, "en-US")
        ui.goto(page, "/Calendar/Team", expect_ok=False)
        wide = page.evaluate(SCROLL_JS)
        evidence["header1280"] = wide
        check(problems, wide["scroll"] <= wide["client"] + 1, f"2/desktop: the 1280 px page must not scroll sideways: {wide!r}")
        notes.append("2: L5/L33 measured, scrollWidth at 375 px: " + ", ".join(f"{k} {v['scroll']}" for k, v in measured.items()))

    # ---------------------------------------------------------------------------------------------------------- 3. custom row button
    with Section(problems, "3/custom-row-button"):
        resp = ui.goto(page, f"/Calendar/Table?MoleculeId={ids.mol}&JobTypeId={ids.jt}", expect_ok=False)
        landed = ui.path_of(page.url)
        buttons = page.locator("button.add-shift-row-btn").count()
        evidence["customRow"] = {"landedOn": landed, "buttons": buttons}
        if landed.lower().startswith("/calendar/table"):
            check(problems, buttons == 1, f"3: in molecule mode the Add custom shift row button should be on the page: {buttons}")
            ui.goto(page, "/Calendar/Table", expect_ok=False)
            if ui.path_of(page.url).lower().startswith("/calendar/table"):
                outside = page.locator("button.add-shift-row-btn").count()
                evidence["customRow"]["outside"] = outside
                notes.append(f"3: /Calendar/Table without a molecule shows {outside} add-row button(s)")
        else:
            notes.append(f"3: /Calendar/Table is redirected to {landed} while the Excel calendar flags are on (L2), so the page and its button are not reachable here; the handler guard is covered by the unit test")

    try:
        restored = restore_preferred_language(page, uid, pref_before or "en-US")
        check(problems, restored == (pref_before or "en-US"), f"cleanup: the stored preferred language is {restored!r}, expected {(pref_before or 'en-US')!r}")
    except Exception as ex:  # noqa: BLE001
        notes.append(f"could not restore the preferred language: {type(ex).__name__}")
    if page_errors:
        problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
    evidence["notes"], evidence["problems"] = notes, problems
    ctx.save("evidence", evidence)
    ctx.notes.extend(notes)
    assert not problems, f"{len(problems)} problem(s):\n  - " + "\n  - ".join(problems)
    return {"notes": len(notes)}
