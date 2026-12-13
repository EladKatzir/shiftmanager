"""UI-02 phase B - the warm-cache check across a deploy (brief: "calendar-annotations.css loads after a deploy without a hard refresh").

Not a ``test_*`` file: it needs ONE browser profile that survives a restart of the isolated instance, which ``run_e2e.py`` (a fresh
context per test) cannot give.  Two phases, run by hand with the SAME ``--profile`` folder and the instance restarted in between:

    $env:SM_TEST_PWD = [Environment]::GetEnvironmentVariable('SM_TEST_PWD','User')
    $m = 'data-annotations-enabled] .excel-calendar__header-day'                                              # a rule of the NEW stylesheet that the OLD one lacks
    python tests\\e2e\\notes-excel\\ui02_warm_cache.py --lane 2 --phase prime --profile %TEMP%\\sm-ui02-warm-1 --marker $m     # on the OLD build (e5ff956)
    ... run_isolated.ps1 -Lane 2 -Build 0da4d64 ...                                                          # the "deploy"
    python tests\\e2e\\notes-excel\\ui02_warm_cache.py --lane 2 --phase check --profile %TEMP%\\sm-ui02-warm-1 --marker $m     # on the NEW build, plain navigation

``--marker TEXT`` (default ``.cal-annot-popover``, the pre-UI-02 -> UI-02 deploy of phase 1) is the text of one stylesheet rule that the OLD build
lacks and the NEW build has; ``prime`` requires it ABSENT, ``check`` requires it PRESENT in the stylesheet in effect.

``--lane N`` (1 | 2, default 1) picks the isolated instance like ``run_e2e.py`` does (it is read before ``common`` is imported).

* ``prime`` turns the switch on, logs the writer in inside a PERSISTENT Chromium profile, loads the Shifts page twice (the second load must
  serve the stylesheet from the warm HTTP cache: ``transferSize == 0`` is REQUIRED, otherwise the check below would prove nothing about a warm cache),
  records the stylesheet / script URLs, their ``?v=`` tokens, the response headers and whether the stylesheet holds the marker rule, and writes
  ``<profile>.prime.json``.
* ``check`` re-uses the profile with its warm cache (only the cookies are dropped, the instance's keys are new), turns the switch on,
  logs in and navigates plainly - no reload, no hard refresh, no cache bypass - and requires: the stylesheet URL carries a DIFFERENT
  token than before the deploy; the page links the new URL and not the old one; the stylesheet in effect holds the marker rule
  (the old file does not); the new script is linked, answers 200 and defines ``window.CalendarAnnotationExpand``.

Both phases restore the switch to what it was.  The profile folder must be an absolute path inside %TEMP% whose name starts with ``sm-ui02-warm``
(delete it afterwards by its exact name).  The password comes from ``SM_TEST_PWD`` inside ``ui.login`` and is never printed.
Exit 0 = every requirement holds, 1 = a requirement failed (the list is printed and stored in ``ui02_warm_cache_<phase>.json``).
"""
import argparse
import hashlib
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import lane as lane_table  # noqa: E402  (the pure lane table: importing it reads nothing)

try:        # HX-04: ``--lane N`` -> SM_LANE before ``common`` fixes its port and folders at import (as run_e2e.py does)
    _requested = lane_table.lane_from_argv(sys.argv[1:])
    _lane = lane_table.resolve_lane(_requested, os.environ.get("SM_LANE"))
except lane_table.LaneError as _ex:
    print(f"CONFIG ERROR: {_ex}")
    sys.exit(3)
if _requested is not None:
    os.environ["SM_LANE"] = str(_lane)

from playwright.sync_api import sync_playwright  # noqa: E402

import common  # noqa: E402
import ui  # noqa: E402
import ui02_kit as K  # noqa: E402

DEFAULT_MARKER = ".cal-annot-popover"
MARKER = DEFAULT_MARKER
CSS_KEY = "calendar-annotations"
JS_KEY = "calendar-annotation-expand"

PAGE_JS = r"""async (marker) => {
  const abs = (u) => new URL(u, location.href).href;
  const css = Array.from(document.querySelectorAll('link[rel="stylesheet"]')).map(l => l.getAttribute('href')).filter(h => h && h.includes('%s'));
  const js = Array.from(document.querySelectorAll('script[src]')).map(s => s.getAttribute('src')).filter(h => h && h.includes('%s'));
  const sheet = Array.from(document.styleSheets).find(s => s.href && s.href.includes('%s'));
  let rules = null, popoverRule = false, selectors = 0;
  if (sheet) { try { rules = sheet.cssRules; selectors = rules.length; popoverRule = Array.from(rules).some(r => r.cssText && r.cssText.includes(marker)); } catch (e) { rules = 'unreadable: ' + e.name; } }
  const entry = (u) => { const e = performance.getEntriesByName(abs(u))[0]; return e ? { transferSize: e.transferSize, encodedBodySize: e.encodedBodySize, responseStatus: e.responseStatus } : null; };
  let length = null;
  if (css[0]) { const t = await (await fetch(css[0], { cache: 'force-cache' })).text(); length = t.length; }
  return { css, js, sheetFound: !!sheet, selectors, popoverRule, cssEntries: css.map(entry), jsEntries: js.map(entry), cssLength: length,
           expandApi: typeof window.CalendarAnnotationExpand, annotationGrid: !!document.querySelector('[data-annotations-enabled]') };
}""" % (CSS_KEY, JS_KEY, CSS_KEY)


def token(url):
    return url.split("?v=", 1)[1] if url and "?v=" in url else None


def profile_dir(raw):
    path = os.path.abspath(raw)
    temp = os.path.abspath(os.environ["TEMP"]).rstrip("\\")
    if not path.lower().startswith(temp.lower() + "\\") or not os.path.basename(path).startswith("sm-ui02-warm"):
        raise SystemExit(f"--profile must be an absolute folder inside {temp} whose name starts with 'sm-ui02-warm': {raw!r}")
    return path


def visit(page, label, reload=False):
    """Plain navigation to the Shifts calendar (``reload=True``: a second navigation to the same URL); -> what the page links and how it was fetched."""
    seen = {}

    def on_response(resp):
        if CSS_KEY in resp.url or JS_KEY in resp.url:
            h = resp.headers
            seen[resp.url] = {"status": resp.status, "cacheControl": h.get("cache-control"), "etag": h.get("etag"), "contentType": h.get("content-type"), "length": h.get("content-length")}

    page.on("response", on_response)
    try:
        resp = page.goto(ui.base() + ui.ACTOR_PAGE, wait_until="domcontentloaded")
        page.wait_for_load_state("networkidle")
        status = resp.status if resp else None
        if reload:
            resp = page.goto(ui.base() + ui.ACTOR_PAGE, wait_until="domcontentloaded")
            page.wait_for_load_state("networkidle")
            status = resp.status if resp else None
        info = page.evaluate(PAGE_JS, MARKER)
    finally:
        page.remove_listener("response", on_response)
    info.update({"label": label, "pageStatus": status, "networkResponses": seen, "cssTokens": [token(u) for u in info["css"]], "jsTokens": [token(u) for u in info["js"]]})
    return info


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--phase", choices=("prime", "check"), required=True)
    ap.add_argument("--profile", required=True)
    ap.add_argument("--lane", metavar="1|2", help="the isolated instance (default lane 1); read before common is imported")
    ap.add_argument("--marker", default=DEFAULT_MARKER, help=f"text of a stylesheet rule the OLD build lacks and the NEW build has (default {DEFAULT_MARKER!r}: the pre-UI-02 -> UI-02 deploy); "
                                                              "the same value in both phases")
    args = ap.parse_args()
    global MARKER
    MARKER = args.marker
    profile = profile_dir(args.profile)
    prime_file = profile + ".prime.json"
    cfg = common.load_config()
    problems, log = [], []
    out = {"phase": args.phase, "build": getattr(cfg, "build_sha", None), "lane": common.LANE, "otherLaneAtStart": K.other_lane()}

    def check(ok, msg):
        if not ok:
            problems.append(msg)
        return ok

    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        original = K.switch_row()
        out["switchAtStart"] = original
        try:
            K.set_switch_to(browser, True, log)
            context = pw.chromium.launch_persistent_context(profile, headless=True, viewport={"width": 1600, "height": 1000})
            context.set_default_timeout(15000)
            try:
                if args.phase == "check":
                    context.clear_cookies()       # the new instance's keys are new; the HTTP cache is what this check is about
                page = ui.login(context, K.WRITER)
                if args.phase == "prime":
                    first = visit(page, "first visit", reload=False)
                    second = visit(page, "second visit (same URL again)", reload=True)
                    out.update({"first": first, "second": second})
                    check(first["css"] and first["css"][0], "prime: the old build links no calendar-annotations stylesheet with the switch on")
                    entry = (second["cssEntries"] or [None])[0]
                    check(entry is not None and entry["transferSize"] == 0, f"prime: the second visit did not take the stylesheet from the warm HTTP cache (transferSize {entry and entry['transferSize']}, want 0): the check phase would not exercise a warm cache")
                    check(not first["popoverRule"], "prime: the OLD stylesheet already holds the marker rule (--marker) - this is not the old build for this marker")
                    with open(prime_file, "w", encoding="utf-8") as fh:
                        json.dump({"css": first["css"], "js": first["js"], "cssTokens": first["cssTokens"], "popoverRule": first["popoverRule"], "cssLength": first["cssLength"]}, fh)
                else:
                    if not os.path.exists(prime_file):
                        raise SystemExit(f"no {prime_file}: run --phase prime on the old build first")
                    with open(prime_file, encoding="utf-8") as fh:
                        old = json.load(fh)
                    now = visit(page, "first plain visit after the deploy", reload=False)
                    out.update({"before": old, "after": now})
                    check(now["pageStatus"] == 200, f"check: the Shifts page answered {now['pageStatus']}")
                    check(len(now["css"]) == 1, f"check: the page links {len(now['css'])} calendar-annotations stylesheet(s): {now['css']}")
                    if now["css"]:
                        check(now["cssTokens"][0] and now["cssTokens"][0] != (old["cssTokens"] or [None])[0],
                              f"check: the stylesheet token did not change across the deploy ({old['cssTokens']} -> {now['cssTokens']}): a warm cache would keep the old file")
                        check(old["css"][0] not in now["css"], "check: the page still links the pre-deploy stylesheet URL")
                    check(now["sheetFound"] and now["popoverRule"], f"check: the stylesheet in effect does not hold the marker rule (found {now['sheetFound']}, {now['selectors']} rules): the old cached file is in use")
                    check(len(now["js"]) == 1 and now["jsTokens"][0], f"check: the page links {len(now['js'])} expand script(s) (want 1 with a ?v= token): {now['js']}")
                    js_resp = [v for k, v in now["networkResponses"].items() if JS_KEY in k]
                    check(js_resp and all(r["status"] == 200 for r in js_resp), f"check: the expand script response is {js_resp}")
                    check(now["expandApi"] == "object", f"check: window.CalendarAnnotationExpand is {now['expandApi']!r}")
                    check(now["annotationGrid"], "check: the grid is not annotated (data-annotations-enabled missing) with the switch on")
            finally:
                context.close()
        finally:
            try:
                K.set_switch_to(browser, bool(original), log)
            finally:
                browser.close()
    out.update({"switchLog": log, "problems": problems, "otherLaneAtEnd": K.other_lane()})
    path = common.write_json(f"ui02_warm_cache_{args.phase}", out)
    print(f"ui02_warm_cache {args.phase}: {'PASS' if not problems else 'FAIL'}; evidence {path}")
    for key in ("first", "second", "after"):
        if key in out:
            o = out[key]
            print(f"  {o['label']}: css {o['css']} popoverRule={o['popoverRule']} js {o['js']} cssEntries {o['cssEntries']} api={o['expandApi']}")
    for p in problems:
        print("  - " + p)
    return 0 if not problems else 1


if __name__ == "__main__":
    sys.exit(main())
