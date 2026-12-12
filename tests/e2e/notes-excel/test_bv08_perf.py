"""BV-08 / 05 section 14: performance budget of the calendar grids (ported ``bv08_perf.py``).

Procedure (05 section 14): two-week grids of every calendar for one persona; per view **5 warm-up requests, then 30 timed requests**;
the metrics are the **median** HTML size (bytes) and the **median** time to first byte (server time) over the same 30, and the
**p95 = nearest rank (the 29th of the 30 sorted values)**. A request is a plain HTTP GET with the persona's session cookie,
so what is measured is the server's render and the page weight, not the browser.

Thresholds (05 section 14, RD-12) - evaluated against a COMPARISON BASELINE FILE that is an input of this test
(``--arg perf_baseline=<file>``; the e02fd55 file itself is produced by P0-06c on the post-migration ``dense`` data):

* ``perf_phase=overhead`` (default) - (a) feature overhead, switch ON, zero annotation rows: HTML size growth <= 10 %,
  median TTFB growth <= 15 % per view;
* ``perf_phase=annotated`` - (b) annotated grids: median TTFB growth <= 25 %, and annotation markup <= 250 bytes per annotated
  anchor EXCLUDING the annotation text (``--arg annotated_anchors=N --arg preview_bytes=M`` supply the two numbers the page does
  not expose yet; without them that sub-check is reported as not evaluated);
* absolute, when the endpoints exist (they answer 404 on a build without annotations and are then reported as not applicable):
  ``GET Annotations/Range`` (2 weeks) <= 200 ms p95; ``GET Annotations/CellFragment`` <= 100 ms p95 and <= 5 KB.
  "Annotation queries per grid render = 2" needs a server-side counter and is not measurable from outside (reported).

Without a baseline file the test MEASURES and records (``ctx.save('perf_measured')`` has the baseline file format - P0-06c adopts it
as ``perf_e02fd55.json``) and asserts the structural rules: 35 requests per view, all HTTP 200, p95 computed by nearest rank, no view
slower than the 5 s sanity ceiling. The threshold arithmetic is proven by ``_selftest()`` on every run.

Baseline file format: ``{"meta": {...}, "data": {"views": {"<persona>/<view>": {"htmlBytesMedian", "ttfbMsMedian", "ttfbMsP95",
"htmlBytesSamples": [30], "ttfbMsSamples": [30]}}}}``.

``--arg perf_window=manifest`` measures the window that ``fixtures/make_dense_data.py`` filled (read from ``%TEMP%/sm-notes-db/dense_manifest.json``)
instead of the first clean window.

Two lanes (HX-04): the test REFUSES to run (``ConfigError`` before any request) while the other lane's instance is listening - a timing result taken
next to another running instance (and its builds, tests, browsers) does not count. ``timed_get`` talks to this lane's port (``common.ISOLATED_PORT``).

Not in the default selection: ``run_e2e.py --tag perf``.
"""
import datetime
import http.client
import json
import math
import os
import statistics
import time

import baselines
import common
import db
import scn

NAME = "bv08_perf"
TAGS = ("perf", "full")
DEFAULT = False

WARMUPS, SAMPLES = 5, 30
SANITY_CEILING_MS = 5000
LIMITS = {"overhead": {"html_growth": 0.10, "ttfb_growth": 0.15}, "annotated": {"ttfb_growth": 0.25, "markup_bytes_per_anchor": 250}}
ABS = {"range_p95_ms": 200, "fragment_p95_ms": 100, "fragment_bytes": 5 * 1024}


def p95_nearest_rank(values):
    """Nearest rank: the ceil(0.95 * n)-th smallest value (29th of 30)."""
    v = sorted(values)
    return v[math.ceil(0.95 * len(v)) - 1]


def summarize(html_bytes, ttfb_ms):
    return {"htmlBytesMedian": statistics.median(html_bytes), "ttfbMsMedian": round(statistics.median(ttfb_ms), 2),
            "ttfbMsP95": round(p95_nearest_rank(ttfb_ms), 2), "htmlBytesSamples": list(html_bytes), "ttfbMsSamples": [round(x, 2) for x in ttfb_ms]}


def growth(cur, base):
    return (cur - base) / base if base else float("inf")


def evaluate(phase, current, baseline, annotated_anchors=None, preview_bytes=None):
    """-> list of violation strings (empty = within budget). Pure: ``current`` / ``baseline`` are ``{view: summary}``."""
    problems, lim = [], LIMITS[phase]
    for view, cur in current.items():
        base = baseline.get(view)
        if base is None:
            problems.append(f"{view}: not in the baseline file")
            continue
        t = growth(cur["ttfbMsMedian"], base["ttfbMsMedian"])
        if t > lim["ttfb_growth"]:
            problems.append(f"{view}: median TTFB grew {t:.1%} (limit {lim['ttfb_growth']:.0%}): {base['ttfbMsMedian']} -> {cur['ttfbMsMedian']} ms")
        if phase == "overhead":
            h = growth(cur["htmlBytesMedian"], base["htmlBytesMedian"])
            if h > lim["html_growth"]:
                problems.append(f"{view}: HTML size grew {h:.1%} (limit {lim['html_growth']:.0%}): {base['htmlBytesMedian']} -> {cur['htmlBytesMedian']} bytes")
        elif annotated_anchors:
            per = (cur["htmlBytesMedian"] - base["htmlBytesMedian"] - (preview_bytes or 0)) / annotated_anchors
            if per > lim["markup_bytes_per_anchor"]:
                problems.append(f"{view}: {per:.0f} bytes of markup per annotated anchor (limit {lim['markup_bytes_per_anchor']})")
    return problems


def _selftest():
    assert p95_nearest_rank(list(range(1, 31))) == 29
    assert p95_nearest_rank([5] * 30) == 5
    cur = {"v": {"ttfbMsMedian": 114, "htmlBytesMedian": 1100}}
    base = {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 1000}}
    assert evaluate("overhead", cur, base) == []                      # +14 % TTFB, +10 % size: inside the limits
    assert len(evaluate("overhead", {"v": {"ttfbMsMedian": 116, "htmlBytesMedian": 1101}}, base)) == 2
    assert evaluate("annotated", {"v": {"ttfbMsMedian": 125, "htmlBytesMedian": 1100}}, base) == []
    assert evaluate("annotated", {"v": {"ttfbMsMedian": 126, "htmlBytesMedian": 1000}}, base)
    # (3000 - 1000 - 1000) / 10 = 100 bytes of markup per anchor: inside the 250 limit; (5000 - 1000 - 1000) / 10 = 300: outside
    assert not evaluate("annotated", {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 3000}}, base, annotated_anchors=10, preview_bytes=1000)
    assert evaluate("annotated", {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 5000}}, base, annotated_anchors=10, preview_bytes=1000)


def timed_get(cookie, path, host="127.0.0.1", port=common.ISOLATED_PORT):
    """-> (status, body bytes, ttfb ms). TTFB = until the response headers (status line) arrive."""
    conn = http.client.HTTPConnection(host, port, timeout=60)
    try:
        t0 = time.perf_counter()
        conn.request("GET", path, headers={"Cookie": cookie, "Accept": "text/html,application/json", "X-Requested-With": "XMLHttpRequest"})
        resp = conn.getresponse()
        ttfb = (time.perf_counter() - t0) * 1000
        body = resp.read()
        return resp.status, len(body), ttfb
    finally:
        conn.close()


def measure(cookie, path):
    for _ in range(WARMUPS):
        st, _n, _t = timed_get(cookie, path)
        assert st == 200, f"warm-up GET {path} -> HTTP {st}"
    sizes, times = [], []
    for _ in range(SAMPLES):
        st, n, t = timed_get(cookie, path)
        assert st == 200, f"GET {path} -> HTTP {st}"
        sizes.append(n)
        times.append(t)
    return summarize(sizes, times)


def views(ids, start):
    two = "&ViewMode=2weeks"
    return {
        "shifts_byperson": ids.shifts(start, "user", extra=two),
        "shifts_byshift": ids.shifts(start, "shift", extra=two),
        "chores": f"/Calendar/Chores?Start={start}{two}",
        "oncall": f"/Calendar/OnCall?Start={start}{two}",
        "overview": f"/Calendar/Overview?Start={start}{two}",
        "team": f"/Calendar/Team?Start={start}{two}",
    }


def load_dense_manifest():
    """``dense_manifest.json`` of the generator - verified to belong to THIS database copy: the generated ``qa-gen-*`` users exist in the
    number the manifest recorded, and the site counts (``fixtures/site_counts.sql``) are the ones it recorded."""
    path = os.path.join(common.DB_DIR, "dense_manifest.json")
    if not os.path.exists(path):
        raise common.ConfigError(f"{path} does not exist: run fixtures/make_dense_data.py on a stopped copy first")
    with open(path, encoding="utf-8") as f:
        manifest = json.load(f)
    users = db.count("Users", "Email LIKE 'qa-gen-%'")
    want = manifest.get("insertedRows", {}).get("Users")
    if not users or users != want:
        raise common.ConfigError(f"dense_manifest.json does not belong to this database copy: {users} generated users here, the manifest recorded {want}")
    with open(os.path.join(common.HARNESS_DIR, "fixtures", "site_counts.sql"), encoding="utf-8") as f:
        counts = db.q(f.read().strip())[0]
    if counts != manifest.get("siteCounts"):
        raise common.ConfigError(f"dense_manifest.json does not belong to this database copy: site counts differ ({counts} vs {manifest.get('siteCounts')}); "
                                 "something wrote to the copy after the generator ran")
    return manifest


def run(ctx):
    # HX-04: a performance run needs the machine quiet - refuse before anything is measured when the OTHER lane's instance is listening
    common.require_other_lane_idle("the performance test (test_bv08_perf)")
    _selftest()
    phase = ctx.args.get("perf_phase", "overhead")
    assert phase in LIMITS, f"--arg perf_phase={phase!r}: use one of {sorted(LIMITS)}"
    ids = scn.Ids()
    if ctx.args.get("perf_window") == "manifest":      # synthetic data: the generator recorded the window it filled
        manifest = load_dense_manifest()
        window = common.Window(datetime.date.fromisoformat(manifest["perfWindowStart"]))
    else:
        window = db.clean_window(weeks=2)
    context, page = ctx.login("moladmin_oren")
    cookie = "; ".join(f"{c['name']}={c['value']}" for c in context.cookies())
    common.register_secret(cookie)
    out = {"window": window.record(), "phase": phase, "views": {}}
    for name, path in views(ids, window.d(0)).items():
        out["views"][f"moladmin_oren/{name}"] = measure(cookie, path)

    # annotation endpoints: absolute budgets when they exist
    scope = f"shifts:{ids.mol}:{ids.jt}"
    abs_res = {}
    rng = f"/Api/Calendar/Annotations/Range?scope={scope}&from={window.d(0)}&to={window.d(13)}"
    probe, _n, _t = timed_get(cookie, rng)
    if probe == 404:
        abs_res["range"] = abs_res["cellFragment"] = "not applicable: the annotation endpoints answer 404 on this build"
    else:
        r = measure(cookie, rng)
        abs_res["range"] = {"ttfbMsP95": r["ttfbMsP95"], "limit": ABS["range_p95_ms"]}
        frag = f"/Api/Calendar/Annotations/CellFragment?scope={scope}&kind=person&date={window.d(1)}&target={ids.subject}"
        f = measure(cookie, frag)
        abs_res["cellFragment"] = {"ttfbMsP95": f["ttfbMsP95"], "bytesMedian": f["htmlBytesMedian"], "limits": {"ms": ABS["fragment_p95_ms"], "bytes": ABS["fragment_bytes"]}}
    abs_res["annotationQueriesPerRender"] = "not measurable from outside (needs a server-side counter)"
    out["absolute"] = abs_res
    ctx.save("perf_measured", baselines.make_baseline("perf", out, window, baselines.NormCtx.for_run(window.start, cfg=ctx.cfg)))

    problems = []
    for key, v in out["views"].items():
        assert len(v["htmlBytesSamples"]) == SAMPLES and len(v["ttfbMsSamples"]) == SAMPLES, f"{key}: expected {SAMPLES} samples"
        if v["ttfbMsP95"] > SANITY_CEILING_MS:
            problems.append(f"{key}: p95 TTFB {v['ttfbMsP95']} ms exceeds the {SANITY_CEILING_MS} ms sanity ceiling")
    r = abs_res.get("range")
    if isinstance(r, dict) and r["ttfbMsP95"] > ABS["range_p95_ms"]:
        problems.append(f"GET Range p95 {r['ttfbMsP95']} ms > {ABS['range_p95_ms']} ms")
    f = abs_res.get("cellFragment")
    if isinstance(f, dict) and (f["ttfbMsP95"] > ABS["fragment_p95_ms"] or f["bytesMedian"] > ABS["fragment_bytes"]):
        problems.append(f"GET CellFragment p95 {f['ttfbMsP95']} ms / {f['bytesMedian']} bytes over budget")

    path = ctx.args.get("perf_baseline")
    verdict = "no comparison baseline given (measured only)"
    if path:
        base = baselines.load_json(path)
        cur_sha, base_sha = baselines.snapshot_sha256(ctx.cfg), base.get("meta", {}).get("snapshotSha256")
        assert base_sha in (None, cur_sha), "perf baseline comes from a different frozen snapshot - refusing to compare"
        anchors = int(ctx.args["annotated_anchors"]) if "annotated_anchors" in ctx.args else None
        problems += evaluate(phase, out["views"], base["data"]["views"], anchors, int(ctx.args.get("preview_bytes", 0)))
        verdict = f"compared with {os.path.basename(path)} ({phase})" + ("" if anchors or phase == "overhead" else "; markup-per-anchor not evaluated (no --arg annotated_anchors)")
    assert not problems, "performance budget: " + "; ".join(problems)
    return {"phase": phase, "verdict": verdict, "views": {k: {"htmlBytesMedian": v["htmlBytesMedian"], "ttfbMsMedian": v["ttfbMsMedian"], "ttfbMsP95": v["ttfbMsP95"]} for k, v in out["views"].items()},
            "absolute": abs_res}
