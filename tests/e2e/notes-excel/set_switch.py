"""Flip a feature flag on the ISOLATED instance through the real Owner -> Feature Flags page, without a restart.

    python set_switch.py on|off [--flag FF_CALENDAR_ANNOTATIONS] [--owner owner2]
                         [--probe-persona moladmin_oren] [--probe-path /Calendar/Shifts]
                         [--attr data-calendar-modes] [--expect-on on] [--no-probe] [--screenshot NAME] [--timeout 30]

* Saving the page invalidates and re-warms the flag cache IN THE SAME PROCESS (FeatureFlagService.SetFlagAsync),
  so no restart is needed - and none is allowed: a restart would lose the database unless ``-KeepDb`` is used.
* After saving, a second logged-in browser context polls ``--probe-path`` (condition wait inside the page, no
  sleeps) until ``<html data-calendar-modes>`` shows the expected state: ON = the attribute equals ``--expect-on``,
  OFF = the attribute is absent. The time from "save acknowledged" to "state visible" is the time-to-effect
  recorded for RT-13 (``set_switch_<flag>_<state>.json`` in the evidence folder).
* ``--no-probe`` only toggles and verifies the flag row in SM_DB (used to prove the Owner-page driver on a flag
  whose effect is not visible in the calendar HTML).

STATUS: ``FF_CALENDAR_ANNOTATIONS`` exists (P0-05 appended it to FeatureFlagSeed.cs, seeded dark), and the Owner-page toggle is
proven on it with ``--no-probe`` (DB row 0 -> 1 -> 0, card text Disabled -> Enabled -> Disabled; see ``--screenshot``).
No page renders ``<html data-calendar-modes>`` yet (nothing reads ``IAnnotationFeature``), so the probe path is still unproven;
until the task that adds the attribute, run it with ``--no-probe``.

Exit codes: 0 done, 1 failed, 3 configuration problem.
"""
import argparse
import os
import sys
import time

from playwright.sync_api import sync_playwright

import common
import db
import ui
from common import ConfigError

FLAGS_PAGE = "/Owner/FeatureFlags"

_POLL_JS = """async ([url, attr, expected]) => {
  const r = await fetch(url, { credentials: 'same-origin', cache: 'no-store' });
  const html = await r.text();
  const v = new DOMParser().parseFromString(html, 'text/html').documentElement.getAttribute(attr);
  return { ok: expected === null ? v === null : v === expected, seen: v, status: r.status };
}"""


def _flag_row(flag):
    rows = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (flag,))
    return None if not rows else bool(rows[0]["IsEnabled"])


def _shot_flag(page, flag, name):
    """Screenshots of the flag's card on the Feature Flags page (the category is expanded first) -> ``{files, cardStatus}``.

    ``cardStatus`` is the card's own Enabled / Disabled text, i.e. what an Owner reads on the page after the save."""
    dialog = page.locator(".modal--feedback.is-open")
    if dialog.count():                    # the "1 flag(s) updated" confirmation covers the card until it is dismissed
        dialog.locator(".modal__footer button").first.click()
        page.wait_for_function("() => !document.querySelector('.modal--feedback.is-open')")
    box = page.locator(f'input[name="flag_{flag}"]')
    category = box.locator("xpath=ancestor::div[contains(@class,'feature-category')][1]")
    if "collapsed" in (category.get_attribute("class") or ""):
        category.locator(".category-header").click()
        page.wait_for_function("(n) => !document.querySelector('input[name=\"' + n + '\"]').closest('.feature-category').classList.contains('collapsed')", arg=f"flag_{flag}")
    card = page.locator(f'.feature-flag-card:has(input[name="flag_{flag}"])')
    card.scroll_into_view_if_needed()
    card_png = os.path.join(common.evid_dir(), f"{name}_card.png")
    card.screenshot(path=card_png)
    page_png = os.path.join(common.evid_dir(), f"{name}_page.png")
    page.screenshot(path=page_png)
    status = card.locator(".flag-status").inner_text().strip()
    return {"files": [os.path.basename(card_png), os.path.basename(page_png)], "cardStatus": status}


def set_flag(browser, flag, want_on, owner=common.OWNER_PERSONA, shot=None):
    """Toggle ``flag`` via the Owner page. Returns ``{flag, want, wasChecked, changed, savedMonotonic[, screenshot]}``.

    ``shot`` (an evidence file prefix) also saves screenshots of the flag's card AFTER the save."""
    context, page = ui.open_persona(browser, owner)
    try:
        ui.goto(page, FLAGS_PAGE)
        box = page.locator(f'input[name="flag_{flag}"]')
        if box.count() == 0:
            raise RuntimeError(
                f"flag {flag} is not on {FLAGS_PAGE} for this database. FF_CALENDAR_ANNOTATIONS is appended to "
                "FeatureFlagSeed.cs by P0-05 - publish a build that contains it (seeding inserts missing flags at start-up).")
        was = box.is_checked()
        changed = was != want_on
        if changed:
            category = box.locator("xpath=ancestor::div[contains(@class,'feature-category')][1]")
            if "collapsed" in (category.get_attribute("class") or ""):
                category.locator(".category-header").click()
                page.wait_for_function("(n) => !document.querySelector('input[name=\"' + n + '\"]').closest('.feature-category').classList.contains('collapsed')", arg=f"flag_{flag}")
            page.locator(f'label.toggle-switch:has(input[name="flag_{flag}"])').click()
            if box.is_checked() != want_on:
                raise AssertionError(f"clicking the toggle did not set {flag} to {want_on}")
            with ui.wait_response(page, FLAGS_PAGE, method="POST", status=200):
                page.locator('.feature-flags-container .form-actions button[type="submit"]').click()
            saved = time.monotonic()
            page.wait_for_load_state("networkidle")
        else:
            saved = time.monotonic()
        after = page.locator(f'input[name="flag_{flag}"]').is_checked()
        if after != want_on:
            raise AssertionError(f"after saving, the page shows {flag} = {after}, expected {want_on}")
        out = {"flag": flag, "want": want_on, "wasChecked": was, "changed": changed, "savedMonotonic": saved}
        if shot:
            out["screenshot"] = _shot_flag(page, flag, shot)
        return out
    finally:
        context.close()


def probe(page, path, attr, expected, timeout_ms, since):
    """Poll ``path`` from the already logged-in ``page`` until ``<html attr>`` equals ``expected`` (None = absent).

    Returns the seconds elapsed since ``since`` (a ``time.monotonic()`` value taken when the save was acknowledged).
    The probe session is opened BEFORE the flag is flipped, so login time never inflates the time-to-effect.
    """
    ui.poll_until(page, _POLL_JS, arg=[ui.base() + path, attr, expected], timeout=timeout_ms, interval=250)
    return time.monotonic() - since


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("state", choices=["on", "off"])
    ap.add_argument("--flag", default="FF_CALENDAR_ANNOTATIONS")
    ap.add_argument("--owner", default=common.OWNER_PERSONA)
    ap.add_argument("--probe-persona", default=common.DEFAULT_PERSONA)
    ap.add_argument("--probe-path", default="/Calendar/Shifts")
    ap.add_argument("--attr", default="data-calendar-modes")
    ap.add_argument("--expect-on", default="on", help="attribute value that means ON (OFF = attribute absent)")
    ap.add_argument("--no-probe", action="store_true")
    ap.add_argument("--screenshot", metavar="NAME", help="also save screenshots of the flag's card after the save (<NAME>_<state>_card.png / _page.png in the evidence folder)")
    ap.add_argument("--timeout", type=float, default=30.0)
    args = ap.parse_args(argv)

    try:
        cfg = common.load_config()
        common.verify_instance(cfg)
    except ConfigError as ex:
        print(f"CONFIG ERROR: {ex}")
        return 3

    want_on = args.state == "on"
    result = {"flag": args.flag, "state": args.state, "build": cfg.build_sha, "probe": None}
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        probe_ctx = None
        try:
            probe_page = None
            if not args.no_probe:
                probe_ctx, probe_page = ui.open_persona(browser, args.probe_persona)
                ui.goto(probe_page, "/My")  # settled session, parked on a page that never reloads itself
            t = set_flag(browser, args.flag, want_on, args.owner, shot=f"{args.screenshot}_{args.state}" if args.screenshot else None)
            result.update({k: v for k, v in t.items() if k != "savedMonotonic"})
            row = _flag_row(args.flag)
            result["dbIsEnabled"] = row
            if row != want_on:
                raise AssertionError(f"SM_DB says {args.flag} IsEnabled={row}, expected {want_on}")
            if probe_page is not None:
                expected = args.expect_on if want_on else None
                secs = probe(probe_page, args.probe_path, args.attr, expected, int(args.timeout * 1000), t["savedMonotonic"])
                result["probe"] = {"path": args.probe_path, "attr": args.attr, "expected": expected,
                                   "timeToEffectSeconds": round(secs, 2)}
        except Exception as ex:  # noqa: BLE001 - reported with a non-zero exit, never swallowed
            result["error"] = common.redact(f"{type(ex).__name__}: {ex}")
            common.write_json(f"set_switch_{args.flag}_{args.state}", result)
            common.report(result)
            return 1
        finally:
            if probe_ctx is not None:
                probe_ctx.close()
            browser.close()
    common.write_json(f"set_switch_{args.flag}_{args.state}", result)
    common.report(result)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
