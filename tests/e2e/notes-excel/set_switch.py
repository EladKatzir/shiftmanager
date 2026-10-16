"""Flip a feature flag on the ISOLATED instance through the real Owner -> Feature Flags page, without a restart.

    python set_switch.py on|off [--flag FF_CALENDAR_ANNOTATIONS] [--owner owner2]
                         [--probe-persona moladmin_oren] [--probe-path /Calendar/Shifts]
                         [--attr data-calendar-modes] [--expect-on on] [--no-probe] [--timeout 30]

* Saving the page invalidates and re-warms the flag cache IN THE SAME PROCESS (FeatureFlagService.SetFlagAsync),
  so no restart is needed - and none is allowed: a restart would lose the database unless ``-KeepDb`` is used.
* After saving, a second logged-in browser context polls ``--probe-path`` (condition wait inside the page, no
  sleeps) until ``<html data-calendar-modes>`` shows the expected state: ON = the attribute equals ``--expect-on``,
  OFF = the attribute is absent. The time from "save acknowledged" to "state visible" is the time-to-effect
  recorded for RT-13 (``set_switch_<flag>_<state>.json`` in the evidence folder).
* ``--no-probe`` only toggles and verifies the flag row in SM_DB (used to prove the Owner-page driver on a flag
  whose effect is not visible in the calendar HTML).

STATUS: ``FF_CALENDAR_ANNOTATIONS`` does not exist yet - P0-05 appends it to FeatureFlagSeed.cs and adds
``data-calendar-modes`` to the calendar pages. Until then this script is proven only for the Owner-page toggle
(``--no-probe`` on an existing flag); the ``data-calendar-modes`` probe is unproven.

Exit codes: 0 done, 1 failed, 3 configuration problem.
"""
import argparse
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


def set_flag(browser, flag, want_on, owner=common.OWNER_PERSONA):
    """Toggle ``flag`` via the Owner page. Returns ``{flag, want, wasChecked, changed, savedMonotonic}``."""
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
        return {"flag": flag, "want": want_on, "wasChecked": was, "changed": changed, "savedMonotonic": saved}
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
            t = set_flag(browser, args.flag, want_on, args.owner)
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
