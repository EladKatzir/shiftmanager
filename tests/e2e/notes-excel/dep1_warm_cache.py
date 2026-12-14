"""DEP-1 / RT-15 phase check - a browser that holds the OLD ``site.css`` gets the NEW ``calendar.css`` after the deploy, with a plain navigation.

Not a ``test_*`` file: it needs ONE browser profile (HTTP cache) that survives a restart of the isolated instance, which ``run_e2e.py`` (a fresh context per test) cannot give.
Same shape as ``ui02_warm_cache.py`` (the UI-02 phase B check of ``calendar-annotations.css``), but for the stylesheet DEP-1 is about: ``calendar.css`` is only ever
reached through ``@import url('calendar.css')`` inside ``site.css``, so a returning browser can only learn that it changed when the ``?v=`` of ``site.css`` changes (the stamp
comment ``/* css-bundle: <hash> */`` in ``site.css`` makes it change whenever an imported file does).

    $env:SM_TEST_PWD = [Environment]::GetEnvironmentVariable('SM_TEST_PWD','User')
    python tests\\e2e\\notes-excel\\dep1_warm_cache.py --lane 2 --phase prime --profile %TEMP%\\sm-dep1-warm-1     # on the OLD build (no stamp, old calendar.css)
    ... run_isolated.ps1 -Lane 2 -Build <new sha> ...                                                            # the "deploy"
    python tests\\e2e\\notes-excel\\dep1_warm_cache.py --lane 2 --phase check --profile %TEMP%\\sm-dep1-warm-1     # on the NEW build, plain navigation, no reload

The effect is measured where it matters, in the cascade: a probe element ``.excel-calendar__assignment.chip-home > .chip-time`` is put into the page and its computed
``flex-shrink`` is read: ``1000`` is the D-B1 rule of the NEW ``calendar.css`` (``1`` = the old file).  ``prime`` requires the OLD value and a WARM cache (the second visit takes
``site.css`` from the HTTP cache); ``check`` requires: the ``site.css`` token changed, the new ``calendar.css`` came from the NETWORK (200, not the disk cache) under a ``?v=`` the
profile never saw, and the probe reads ``1000``.  ``--lane N`` as in ``run_e2e.py``.  The profile folder must be inside %TEMP% and its name must start with ``sm-dep1-warm``
(delete it afterwards by its exact name).  The password comes from ``SM_TEST_PWD`` inside ``ui.login`` and is never printed.  Exit 0 = every requirement holds.
"""
import argparse
import json
import os
import re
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

WATCH_RE = re.compile(r"/css/(site|calendar)\.css")
ALL = []                # every watched stylesheet response of the whole run, in order (the sign-in navigations included: they are the profile's FIRST load of the new URLs)
SERVED = set()          # CDP request ids Chrome answered from its memory cache (Network.requestServedFromCache: such a response is reported as status 200, fromDiskCache false)
TIMING_JS = r"""() => performance.getEntriesByType('resource').filter(e => /\/css\/(site|calendar)\.css/.test(e.name))
  .map(e => ({ url: e.name.replace(location.origin, ''), transferSize: e.transferSize, encodedBodySize: e.encodedBodySize, responseStatus: e.responseStatus }))"""
PROBE_JS = r"""() => {
  const wrap = document.createElement('div'); wrap.style.cssText = 'position:absolute;left:-9999px;top:0;width:90px';
  wrap.innerHTML = '<span class="excel-calendar__assignment chip-home"><span class="chip-time">00:00-23:59</span></span>';
  document.body.appendChild(wrap);
  const cs = getComputedStyle(wrap.querySelector('.chip-time'));
  const out = { flexShrink: cs.flexShrink, whiteSpace: cs.whiteSpace, textOverflow: cs.textOverflow };
  wrap.remove();
  const site = Array.from(document.querySelectorAll('link[rel="stylesheet"]')).map(l => l.getAttribute('href')).filter(h => h && h.indexOf('site.css') >= 0);
  out.siteLinks = site;
  const sheet = Array.from(document.styleSheets).find(s => s.href && s.href.indexOf('site.css') >= 0);
  out.imports = [];
  if (sheet) { try { out.imports = Array.from(sheet.cssRules).filter(r => r.href).map(r => r.href.replace(location.origin, '')); } catch (e) { out.imports = ['unreadable: ' + e.name]; } }
  return out;
}"""


def token(url):
    return url.split("?v=", 1)[1] if url and "?v=" in url else None


def profile_dir(raw):
    path = os.path.abspath(raw)
    temp = os.path.abspath(os.environ["TEMP"]).rstrip("\\")
    if not path.lower().startswith(temp.lower() + "\\") or not os.path.basename(path).startswith("sm-dep1-warm"):
        raise SystemExit(f"--profile must be an absolute folder inside {temp} whose name starts with 'sm-dep1-warm': {raw!r}")
    return path


def annotate(entries, timings):
    """A stylesheet came from the HTTP cache when CDP says so or the resource timing of the document that loaded it shows no bytes over the wire (a 304 revalidation still shows its headers)."""
    for e in entries:
        e["servedFromCache"] = bool(e["fromDiskCache"] or e["requestId"] in SERVED)
        e["transferSize"] = next((t["transferSize"] for t in timings if t["url"] == e["url"]), e.get("transferSize"))
        e["fromCache"] = e["servedFromCache"] or e["transferSize"] == 0


def sign_in(page, persona):
    """``ui.login`` on a page that already has its CDP listeners (so the first stylesheet requests of the profile after a deploy, made by the sign-in navigations, are seen)."""
    page.goto(ui.base() + "/Auth/Login", wait_until="domcontentloaded")
    page.fill('input[name="Email"]', ui.persona_email(persona))
    page.fill('input[name="Password"]', common.get_password())
    with page.expect_navigation(wait_until="domcontentloaded"):
        page.evaluate("() => document.querySelector('form.auth-form').submit()")
    page.wait_for_load_state("networkidle")
    if "/Auth/Login" in page.url:
        raise RuntimeError(f"sign-in failed for {persona}: still on the login page")


def visit(page, cdp, log, label):
    """A plain navigation to the Shifts calendar (never reload / hard refresh); what the browser asked the server for site.css and calendar.css and what the cascade says."""
    log.clear()
    resp = page.goto(ui.base() + "/Calendar/Shifts", wait_until="domcontentloaded")
    page.wait_for_load_state("networkidle")
    info = page.evaluate(PROBE_JS)
    timings = page.evaluate(TIMING_JS)
    annotate(log, timings)
    info.update({"label": label, "pageStatus": resp.status if resp else None, "responses": [dict(e) for e in log], "timings": timings,
                 "siteTokens": [token(h) for h in info["siteLinks"]]})
    return info


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--phase", choices=("prime", "check"), required=True)
    ap.add_argument("--profile", required=True)
    ap.add_argument("--lane", metavar="1|2", help="the isolated instance (default lane 1); read before common is imported")
    args = ap.parse_args()
    profile = profile_dir(args.profile)
    prime_file = profile + ".prime.json"
    cfg = common.load_config()
    problems = []
    out = {"phase": args.phase, "build": getattr(cfg, "build_sha", None), "lane": common.LANE}

    def check(ok, msg):
        if not ok:
            problems.append(msg)
        return ok

    with sync_playwright() as pw:
        context = pw.chromium.launch_persistent_context(profile, headless=True, viewport={"width": 1600, "height": 1000})
        context.set_default_timeout(20000)
        try:
            if args.phase == "check":
                context.clear_cookies()       # the new instance's keys are new; the HTTP cache is what this check is about
            page = context.new_page()
            cdp = context.new_cdp_session(page)
            cdp.send("Network.enable")
            log = []

            def on_resp(p):
                r = p["response"]
                if WATCH_RE.search(r["url"]):
                    entry = {"requestId": p["requestId"], "url": r["url"].replace(ui.base(), ""), "status": r["status"], "fromDiskCache": bool(r.get("fromDiskCache")),
                             "cacheControl": (r.get("headers") or {}).get("Cache-Control") or (r.get("headers") or {}).get("cache-control")}
                    log.append(entry)
                    ALL.append(entry)
            cdp.on("Network.responseReceived", on_resp)
            cdp.on("Network.requestServedFromCache", lambda p: SERVED.add(p["requestId"]))
            sign_in(page, "moladmin_oren")
            landing_timings = page.evaluate(TIMING_JS)      # the document the sign-in landed on: the first one of this run that is built on the (new) stylesheets
            annotate(ALL, landing_timings)
            first_loads = {}
            for e in ALL:
                first_loads.setdefault(e["url"], dict(e))
            out["signInLoads"] = list(first_loads.values())
            out["landingTimings"] = landing_timings
            if args.phase == "prime":
                first = visit(page, cdp, log, "first visit")
                second = visit(page, cdp, log, "second visit (same URL again)")
                out.update({"first": first, "second": second})
                cold = [e for e in out["signInLoads"] if "/css/site.css" in e["url"]]
                check(bool(cold) and not any(e["fromCache"] for e in cold), f"prime: the profile was not cold (site.css was already in its cache at the sign-in): {cold}")
                check(first["flexShrink"] != "1000", f"prime: the OLD build already has the D-B1 rule (flex-shrink {first['flexShrink']}): this is not the old build")
                check(len(first["siteTokens"]) == 1 and first["siteTokens"][0], f"prime: site.css is linked without a ?v= token: {first['siteLinks']}")
                site2 = [e for e in second["responses"] if "/css/site.css" in e["url"]] or [dict(t, fromCache=t["transferSize"] == 0) for t in second["timings"] if "/css/site.css" in t["url"]]
                check(bool(site2) and all(e["fromCache"] for e in site2),
                      f"prime: the second visit did not take site.css from the warm HTTP cache ({site2}): the check phase would not exercise a warm cache")
                with open(prime_file, "w", encoding="utf-8") as fh:
                    json.dump({"siteTokens": first["siteTokens"], "flexShrink": first["flexShrink"], "calendarUrls": [u for u in first["imports"] if "calendar.css" in u]}, fh)
            else:
                if not os.path.exists(prime_file):
                    raise SystemExit(f"no {prime_file}: run --phase prime on the old build first")
                with open(prime_file, encoding="utf-8") as fh:
                    old = json.load(fh)
                now = visit(page, cdp, log, "first plain visit after the deploy")
                out.update({"before": old, "after": now})
                check(now["pageStatus"] == 200, f"check: the Shifts page answered {now['pageStatus']}")
                check(len(now["siteTokens"]) == 1 and now["siteTokens"][0] and now["siteTokens"][0] != (old["siteTokens"] or [None])[0],
                      f"check: the site.css token did not change across the deploy ({old['siteTokens']} -> {now['siteTokens']}): a warm cache keeps the old site.css and with it the old calendar.css")
                # the FIRST time this profile saw each stylesheet URL after the deploy (made by the sign-in navigations; a later visit is a cache hit by design)
                firsts = {e["url"]: e for e in out["signInLoads"]}
                for e in now["responses"]:
                    firsts.setdefault(e["url"], e)
                cal = [e for u, e in firsts.items() if "/css/calendar.css" in u]
                site = [e for u, e in firsts.items() if "/css/site.css" in u]
                check(bool(cal), f"check: the browser never requested calendar.css after the deploy ({list(firsts)})")
                check(cal and all(e["status"] == 200 and not e["fromCache"] for e in cal), f"check: calendar.css was not fetched from the network with a 200 on its first load: {cal}")
                check(site and all(e["status"] == 200 and not e["fromCache"] for e in site), f"check: the new site.css was not fetched from the network with a 200 on its first load: {site}")
                check(not any(e["url"] in (old["siteTokens"] and ["/css/site.css?v=" + t for t in old["siteTokens"]]) for e in cal + site),
                      f"check: the browser asked for the OLD site.css URL after the deploy: {[e['url'] for e in site]}")
                now_cal = [u for u in now["imports"] if "calendar.css" in u]
                check(bool(old["calendarUrls"]) and bool(now_cal) and not (set(now_cal) & set(old["calendarUrls"])),
                      f"check: the @import of calendar.css carries the same URL as before the deploy: {now_cal} vs {old['calendarUrls']}")
                check(now["flexShrink"] == "1000" and now["whiteSpace"] == "nowrap", f"check: the cascade still has the OLD calendar.css (chip-time flex-shrink {now['flexShrink']}, white-space {now['whiteSpace']})")
        finally:
            context.close()
    out["problems"] = problems
    path = common.write_json(f"dep1_warm_cache_{args.phase}", out)
    print(f"dep1_warm_cache {args.phase}: {'PASS' if not problems else 'FAIL'}; evidence {path}")
    print("  sign-in loads: " + str([(e["url"], e["status"], "cache" if e["fromCache"] else "network", e["transferSize"]) for e in out.get("signInLoads", [])]))
    for key in ("first", "second", "after"):
        if key in out:
            o = out[key]
            print(f"  {o['label']}: site tokens {o['siteTokens']} flex-shrink {o['flexShrink']} responses {[(e['url'], e['status'], 'cache' if e['fromCache'] else 'network', e['transferSize']) for e in o['responses']]}")
    for p in problems:
        print("  - " + p)
    return 0 if not problems else 1


if __name__ == "__main__":
    sys.exit(main())
