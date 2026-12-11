"""BV-08 / 05 section 14: performance budget of the calendar grids (ported ``bv08_perf.py``, completed by P0-06c).

Procedure (05 section 14): two-week grids of every calendar for one persona; per view **5 warm-up requests, then 30 timed requests**;
the metrics are the **median** HTML size (bytes) and the **median** time to first byte (server time) over the same 30, and the
**p95 = nearest rank (the 29th of the 30 sorted values)**. A request is a plain HTTP GET with the persona's session cookie,
so what is measured is the server's render and the page weight, not the browser.

P0-06c adds two steps to the procedure, because the first minutes of an instance are slower than its steady state (the same e02fd55 build on the
same data file: 217 ms vs 167 ms median for the By-Person page and 45 ms vs 28 ms for On-Call in a run right after a start, against later runs on that
instance; a baseline recorded in such a run makes every later build look faster than it is):

* the **settle** in front of the 5 warm-ups of every view: rounds of 5 untimed requests until two consecutive rounds agree within 15 % (a condition
  wait, at most 40 rounds). The rounds each view needed are recorded; a view that never settles fails a recording and is listed as a caveat in a comparison;
* **sweeps until two consecutive complete sweeps agree**: the first sweep over all views is always discarded (the warm state the settle alone did not
  reach: four recordings that were the first run on a fresh instance put On-Call at 41-46 ms, eight later readings of the same build at 27.4-28.8 ms),
  and sweeping goes on (at most 4) until two consecutive sweeps give the same median TTFB per view within 20 %; the last sweep is the measurement. A
  machine that disturbs the timings *during* the run - another job's test host starting and stopping between the quiet checks put Chores at 416 ms
  and On-Call at 91 ms in a recording whose before / after samples looked quiet - never produces two agreeing sweeps and is listed as a caveat
  (a recording is refused).

Both are part of ``PROCEDURE``: a comparison refuses a baseline recorded without them.

A timing is only worth recording on a quiet machine: the host shares its CPU with other jobs (a parallel ``dotnet test`` run of another worktree
doubled the median of the 28 ms On-Call page and put 60 ms between two recordings of the same build). Before measuring, the test waits (a bounded condition
wait, ``--arg perf_quiet_wait=<seconds>``, default 1200) until no test host / build process of another job is running and the system CPU load of a 5 s
sample is at most 20 %; the load seen is recorded (``host``). A RECORDING on a machine that never became quiet is refused; a comparison goes
ahead and lists the busy machine as a caveat (``--arg perf_strict=1`` fails it).

Neither check sees a machine that is uniformly slower for minutes (a 2.4x slower state, quiet processes, two agreeing sweeps, was recorded once): each run
therefore also measures a fixed CPU workload (``cpu_calibration``: the best of 5 runs of a 1M-iteration loop, before and after the sweeps) and stores it in
``host``. A comparison lists a caveat when the machine is more than 20 % slower or faster than at the recording (``CALIBRATION_TOLERANCE``), and a recording
is refused when the two calibrations of the run differ by more than 20 %; ``--arg perf_calibration_max_ms=<ms>`` additionally refuses a recording slower
than a calibration the operator knows to be this machine's fast state (see the README, "Performance baseline").

Data: ``--arg perf_window=manifest`` measures the window ``fixtures/make_dense_data.py`` filled (``%TEMP%/sm-notes-db/dense_manifest.json``).
The generator's two stages give two data files made from the same frozen snapshot (README, "Performance baseline"):

* ``overhead`` = the dense pre stage on the migrated schema, ZERO annotation rows (file "M0");
* ``annotated`` = M0 + ``--stage post`` (Free Texts, Cell Notes, revisions, staged draft changes; file "M1").

The test works out which one it was started on from the annotation row counts and verifies the copy against the manifest (the generated
users, the site counts, the annotation row counts the post stage recorded).

Thresholds (05 section 14, RD-12), evaluated against a COMPARISON BASELINE (``--arg perf_baseline=default|<file>``; ``default`` is the
committed ``baseline/perf_e02fd55.json``):

* ``overhead`` - (a) feature overhead, switch ON, zero annotation rows: HTML size growth <= 10 %, median TTFB growth <= 15 % per view;
* ``annotated`` - (b) annotated grids: median TTFB growth <= 25 % per view, and annotation markup <= 250 bytes per annotated anchor
  EXCLUDING the annotation text. The inputs come from the post stage's manifest, per view: the annotated anchors of the calendar the view
  renders inside the 14-day window and the UTF-8 bytes of their Free Text previews and of the tab-level lines inherited on the All level
  (``VIEW_CALENDARS`` says which anchor kinds each view shows). Markup per anchor = (HTML growth - preview bytes) / anchors. The check is
  evaluated only when the page shows evidence of rendering annotations at all (HTML growth >= the preview bytes the page must contain);
  until the UI exists it is reported as NOT EVALUATED - never as a pass - and ``--arg perf_strict=1`` turns every not-evaluated
  sub-check into a failure (use it from the first UI task on);
* absolute, when the endpoints exist (they answer 404 on a build without them and are then NOT EVALUATED): ``GET Annotations/Range``
  (2 weeks) <= 200 ms p95; ``GET Annotations/CellFragment`` <= 100 ms p95 and <= 5 KB;
* "annotation queries per grid render = 2" cannot be seen from outside: it is asserted server-side by the xUnit tests
  ``AnnotationQueryBudgetTests`` (a test-only EF interceptor; 2 commands on every calendar kind and level, whatever the data volume).

The comparison goes through the same refusals as every other baseline (``baselines.require_comparable``: same kind, same frozen snapshot hash,
neither side ``freshCopy=false``), through the fresh-copy check (the isolated DB must still equal the data file it was copied from) and
through a data-identity check (same profile, seeds, inserted rows, annotation rows and site counts as the data the baseline was recorded on).
A comparison needs the switch ON (``FF_CALENDAR_ANNOTATIONS``); the e02fd55 build predates the flag.

Recording ``baseline/perf_e02fd55.json`` (once per data set, on plain e02fd55 only): ``--arg perf_record=default`` (``<path>`` writes a session
copy instead - a paired baseline for a later run on the same machine state). Needs ``run_isolated.ps1 -Build e02fd55 -SourceDb <M0|M1>``,
no ``-KeepDb``. Baseline file format::

    {"meta": {"kind": "perf", "build", "snapshotSha256" (the FROZEN snapshot), "freshCopy", "procedure", ...},
     "data": {"sets": {"overhead": SET, "annotated": SET}}}
    SET = {"dataFile": {...identity, sha256, annotation rows...}, "switch", "window",
           "views": {"<persona>/<view>": {"htmlBytesMedian", "ttfbMsMedian", "ttfbMsP95", "htmlBytesSamples": [30], "ttfbMsSamples": [30]}},
           "absolute": {...}}

Without ``perf_baseline`` the test MEASURES and records (``ctx.save('perf_measured')``) and asserts the structural rules: 35 requests per
view, all HTTP 200, p95 computed by nearest rank, no view slower than the 5 s sanity ceiling. The threshold arithmetic and the refusals
are proven by ``_selftest()`` on every run.

Not in the default selection: ``run_e2e.py --tag perf``.
"""
import datetime
import hashlib
import http.client
import json
import math
import os
import re
import statistics
import subprocess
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
PERSONA = "moladmin_oren"
FLAG = "FF_CALENDAR_ANNOTATIONS"
ANNOTATION_TABLES = ("CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions", "DraftAnnotationChanges")
SETTLE = {"round": 5, "tolerance": 0.15, "agreements": 2, "maxRounds": 40}
SWEEPS = {"discardFirst": True, "tolerance": 0.20, "maxSweeps": 4}
PROCEDURE = {"warmups": WARMUPS, "samples": SAMPLES, "p95": "nearest rank (29th of 30)", "viewMode": "2weeks", "persona": PERSONA, "settle": SETTLE,
             "sweeps": SWEEPS}
PERF_FILE = baselines.default_path("perf")         # baseline/perf_e02fd55.json
CALIBRATION_TOLERANCE = 0.20
CALIBRATION_ITERATIONS = 1_000_000
QUIET_CPU_PCT = 20.0
QUIET_POLL_SEC = 5
BUSY_PS = ("Get-CimInstance Win32_Process | Where-Object { $_.Name -in 'testhost.exe','testhost.x86.exe','vstest.console.exe','MSBuild.exe' -or "
           "($_.Name -eq 'dotnet.exe' -and $_.CommandLine -match '\\s(test|build|publish|msbuild|vstest)(\\s|$)') } | "
           "ForEach-Object { '{0} {1}' -f $_.Name, $_.ProcessId }")


# ----------------------------------------------------------------------------------------------------------------------------------
# arithmetic
# ----------------------------------------------------------------------------------------------------------------------------------
def p95_nearest_rank(values):
    """Nearest rank: the ceil(0.95 * n)-th smallest value (29th of 30)."""
    v = sorted(values)
    return v[math.ceil(0.95 * len(v)) - 1]


def summarize(html_bytes, ttfb_ms):
    return {"htmlBytesMedian": statistics.median(html_bytes), "ttfbMsMedian": round(statistics.median(ttfb_ms), 2),
            "ttfbMsP95": round(p95_nearest_rank(ttfb_ms), 2), "htmlBytesSamples": list(html_bytes), "ttfbMsSamples": [round(x, 2) for x in ttfb_ms]}


def growth(cur, base):
    return (cur - base) / base if base else float("inf")


def evaluate(phase, current, baseline, annotation_inputs=None):
    """Pure. ``current`` / ``baseline`` are ``{view: summary}``; ``annotation_inputs`` (phase ``annotated``) is
    ``{view: {"anchors": n, "previewBytes": m}}`` for the views that show annotation anchors.

    -> ``{"problems": [violations], "notEvaluated": [sub-checks that could not be judged and why], "markupPerAnchor": {view: bytes}}``.
    A sub-check that cannot be judged is NEVER a pass: it is listed in ``notEvaluated``."""
    problems, skipped, per_anchor, lim = [], [], {}, LIMITS[phase]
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
            continue
        info = (annotation_inputs or {}).get(view)
        if info and info.get("na"):          # a page that is not an annotation calendar: nothing to judge, nothing missing
            continue
        if not info or not info.get("anchors"):
            skipped.append(f"{view}: markup per annotated anchor - this view shows no annotated anchors in the window")
            continue
        grew = cur["htmlBytesMedian"] - base["htmlBytesMedian"]
        previews = info.get("previewBytes", 0)
        if previews <= 0 or grew < previews:
            skipped.append(f"{view}: markup per annotated anchor - the page does not render the annotation previews yet (HTML grew {grew:g} bytes over the "
                           f"baseline, the {info['anchors']} annotated anchors' previews alone are {previews} bytes)")
            continue
        per = (grew - previews) / info["anchors"]
        per_anchor[view] = round(per, 1)
        if per > lim["markup_bytes_per_anchor"]:
            problems.append(f"{view}: {per:.0f} bytes of markup per annotated anchor (limit {lim['markup_bytes_per_anchor']})")
    return {"problems": problems, "notEvaluated": skipped, "markupPerAnchor": per_anchor}


def annotation_inputs(manifest, calendars, window_first):
    """Per view: the annotated anchors and the preview bytes of its calendar inside the 14-day window, from the post stage's manifest.
    ``calendars`` = ``VIEW_CALENDARS`` resolved for the persona (``{view: (calendar key, anchor kinds)}``)."""
    post = manifest["post"]
    if post["window"]["perfFirst"] != str(window_first):
        raise common.ConfigError(f"the post stage computed its anchor counts for the window starting {post['window']['perfFirst']}, the test measures {window_first}")
    out = {}
    for view, (cal, kinds) in calendars.items():
        per = post["annotated"].get(cal, {})
        anchors = sum(per.get(k, {}).get("cells", 0) for k in kinds)
        previews = sum(per.get(k, {}).get("previewBytes", 0) + per.get(k, {}).get("inheritedPreviewBytes", 0) for k in kinds)
        if anchors:
            out[view] = {"calendar": cal, "anchorKinds": list(kinds), "anchors": anchors, "previewBytes": previews}
    return out


def view_calendars(ids):
    """The calendar (scope key without a tab) each view renders and the anchor kinds it shows annotations on. The Team page has no
    annotations (05 section 3)."""
    shifts = f"shifts:{ids.mol}:{ids.jt}"
    return {"shifts_byperson": (shifts, ("header", "person")), "shifts_byshift": (shifts, ("header", "slot")),
            "chores": (f"chores:{ids.mol}", ("header", "person")), "oncall": (f"onduty:{ids.area}", ("header", "duty")),
            "overview": (f"overview:{ids.desk}", ("header", "person"))}


# ----------------------------------------------------------------------------------------------------------------------------------
# data identity, switch, fresh copy
# ----------------------------------------------------------------------------------------------------------------------------------
def annotation_rows():
    return {t: (db.count(t) if db.table_exists(t) else None) for t in ANNOTATION_TABLES}


def dataset_of(rows):
    if any(v is None for v in rows.values()):
        raise common.ConfigError("the database copy has no annotation tables: the performance data files are made from a copy migrated by a build that carries "
                                 "AddCalendarAnnotations (README, 'Performance baseline'); both builds are measured on a copy of that same file")
    return "overhead" if sum(rows.values()) == 0 else "annotated"


def frozen_snapshot_sha():
    with open(common.SNAPSHOT_JSON, encoding="utf-8-sig") as f:
        return json.load(f)["sha256"]


def load_dense_manifest():
    """``dense_manifest.json`` of the generator, verified to belong to THIS database copy -> ``(manifest, dataset, identity)``.

    ``dataset`` is ``overhead`` (zero annotation rows) or ``annotated`` (exactly the rows the post stage recorded); ``identity`` is what a baseline
    section records about the data it was measured on. The checks: the generated ``qa-gen-*`` users exist in the number the manifest recorded, the
    site counts (``fixtures/site_counts.sql``) are the ones recorded for that state, the annotation row counts are the recorded ones, and the
    generator started from the committed frozen snapshot."""
    path = os.path.join(common.DB_DIR, "dense_manifest.json")
    if not os.path.exists(path):
        raise common.ConfigError(f"{path} does not exist: run fixtures/make_dense_data.py on a stopped copy first")
    with open(path, encoding="utf-8") as f:
        manifest = json.load(f)
    users, want = db.count("Users", "Email LIKE 'qa-gen-%'"), manifest.get("insertedRows", {}).get("Users")
    if not users or users != want:
        raise common.ConfigError(f"dense_manifest.json does not belong to this database copy: {users} generated users here, the manifest recorded {want}")
    frozen = frozen_snapshot_sha()
    if manifest.get("snapshotSha256") != frozen:
        raise common.ConfigError(f"the dense data was not generated from the committed frozen snapshot (manifest {str(manifest.get('snapshotSha256'))[:16]}..., "
                                 f"snapshot {frozen[:16]}...): regenerate it with run_isolated.ps1 -CopyOnly + make_dense_data.py --stage pre")
    rows = annotation_rows()
    dataset = dataset_of(rows)
    post = manifest.get("post")
    if dataset == "annotated":
        if not post or rows != post["annotationRows"]:
            raise common.ConfigError(f"the copy holds annotation rows {rows} but the manifest recorded {post and post['annotationRows']}: not the data --stage post wrote")
        want_sites, seeds = post["siteCounts"], [manifest["seed"], post["seed"]]
    else:
        want_sites, seeds = (post["siteCountsBeforePost"] if post else manifest["siteCounts"]), [manifest["seed"]]
    with open(os.path.join(common.HARNESS_DIR, "fixtures", "site_counts.sql"), encoding="utf-8") as f:
        counts = db.q(f.read().strip())[0]
    if counts != want_sites:
        raise common.ConfigError(f"dense_manifest.json does not belong to this database copy: site counts differ ({counts} vs {want_sites}); "
                                 "something wrote to the copy after the generator ran")
    identity = {"profile": manifest["profile"], "snapshotSha256": frozen, "seeds": seeds, "insertedRows": manifest["insertedRows"],
                "annotationRows": rows, "siteCounts": want_sites}
    return manifest, dataset, identity


def switch_state(cfg):
    """The ``FF_CALENDAR_ANNOTATIONS`` switch the build under test sees: ``n/a`` for the e02fd55 build (it predates the flag; the row a head-migrated
    file carries means nothing to it), otherwise ``on`` / ``off`` / ``absent`` from the global flag row."""
    if cfg.build_sha == baselines.GOLDEN_BASE:
        return "n/a"
    rows = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
    return "absent" if not rows else ("on" if rows[0]["IsEnabled"] else "off")


def assert_unmodified_copy(cfg, when):
    try:
        baselines.assert_fresh_copy(cfg, tables=baselines.FRESH_COPY_TABLES + ANNOTATION_TABLES,
                                    restart_hint="Restart with run_isolated.ps1 -SourceDb <the data file> (no -KeepDb).")
    except common.ConfigError as ex:
        raise common.ConfigError(f"{when}: {ex}") from None


def check_comparable(base_meta, cur_meta, base_set, cur_identity, phase):
    """Every refusal of a performance comparison -> ``AssertionError`` (what ``compare_baseline`` does for the other kinds, plus the data identity)."""
    try:
        baselines.require_comparable(base_meta, cur_meta)
    except baselines.SnapshotMismatch as ex:
        raise AssertionError(f"performance comparison refused: {ex}") from None
    if base_meta.get("procedure") != cur_meta.get("procedure"):
        raise AssertionError(f"performance comparison refused: the baseline was measured with {base_meta.get('procedure')}, this run with {cur_meta.get('procedure')}")
    if base_set is None:
        raise AssertionError(f"performance comparison refused: the baseline file has no '{phase}' data set (record it with --arg perf_record=default on e02fd55)")
    if base_set["dataFile"]["identity"] != cur_identity:
        diff = sorted(k for k in set(base_set["dataFile"]["identity"]) | set(cur_identity) if base_set["dataFile"]["identity"].get(k) != cur_identity.get(k))
        raise AssertionError("performance comparison refused: the data differs from what the baseline was recorded on (" + ", ".join(diff) + "); regenerate the "
                             "same data (same seeds / profile / snapshot) or record a session baseline with --arg perf_record=<path> on e02fd55")


def merge_set(existing, meta, phase, section):
    """The file content after recording ``section`` as data set ``phase``: other sets stay; a file of another build / snapshot is refused."""
    if existing is not None:
        em = existing["meta"]
        if em.get("build") != meta["build"] or em.get("snapshotSha256") != meta["snapshotSha256"]:
            raise common.ConfigError("the perf file already holds data sets recorded on another build or snapshot: delete it first (a baseline is one build)")
        sets = dict(existing["data"]["sets"])
    else:
        sets = {}
    sets[phase] = section
    return {"meta": meta, "data": {"sets": sets}}


# ----------------------------------------------------------------------------------------------------------------------------------
# self-test (offline)
# ----------------------------------------------------------------------------------------------------------------------------------
def _selftest():
    assert p95_nearest_rank(list(range(1, 31))) == 29
    assert p95_nearest_rank([5] * 30) == 5
    cur = {"v": {"ttfbMsMedian": 114, "htmlBytesMedian": 1100}}
    base = {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 1000}}
    assert evaluate("overhead", cur, base)["problems"] == []          # +14 % TTFB, +10 % size: inside the limits
    assert len(evaluate("overhead", {"v": {"ttfbMsMedian": 116, "htmlBytesMedian": 1101}}, base)["problems"]) == 2
    assert evaluate("overhead", {"w": cur["v"]}, base)["problems"] == ["w: not in the baseline file"]
    inputs = {"v": {"anchors": 10, "previewBytes": 1000}}
    # (3000 - 1000 - 1000) / 10 = 100 bytes of markup per anchor: inside the 250 limit; (5000 - 1000 - 1000) / 10 = 300: outside
    ok = evaluate("annotated", {"v": {"ttfbMsMedian": 125, "htmlBytesMedian": 3000}}, base, inputs)
    assert ok["problems"] == [] and ok["notEvaluated"] == [] and ok["markupPerAnchor"] == {"v": 100.0}
    assert evaluate("annotated", {"v": {"ttfbMsMedian": 126, "htmlBytesMedian": 3000}}, base, inputs)["problems"]            # +26 % TTFB
    assert evaluate("annotated", {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 5000}}, base, inputs)["problems"]            # 300 bytes per anchor
    # the page that renders nothing yet (HTML grew by 100 bytes, the previews alone are 1000) is NOT a pass: it is not evaluated
    none = evaluate("annotated", {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 1100}}, base, inputs)
    assert none["problems"] == [] and len(none["notEvaluated"]) == 1 and none["markupPerAnchor"] == {}
    assert len(evaluate("annotated", {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 3000}}, base, None)["notEvaluated"]) == 1       # no inputs -> not evaluated
    assert len(evaluate("annotated", {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 3000}}, base, {"v": {"anchors": 10, "previewBytes": 0}})["notEvaluated"]) == 1
    na = evaluate("annotated", {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 3000}}, base, {"v": {"anchors": 0, "na": "not a calendar"}})
    assert na["problems"] == [] and na["notEvaluated"] == []                       # a page without annotations is not "missing" evidence
    assert evaluate("annotated", {"v": {"ttfbMsMedian": 130, "htmlBytesMedian": 1000}}, base, {"v": {"anchors": 0, "na": "x"}})["problems"]   # but its TTFB still counts
    # inputs from a manifest
    man = {"post": {"window": {"perfFirst": "2026-12-20"}, "annotated": {"shifts:1:1": {"header": {"cells": 6, "previewBytes": 700, "inheritedPreviewBytes": 100},
                                                                                            "person": {"cells": 4, "previewBytes": 300, "inheritedPreviewBytes": 0},
                                                                                            "slot": {"cells": 2, "previewBytes": 50, "inheritedPreviewBytes": 0}}}}}
    got = annotation_inputs(man, {"a": ("shifts:1:1", ("header", "person")), "b": ("shifts:1:1", ("header", "slot")), "c": ("chores:1", ("header", "person"))}, "2026-12-20")
    assert got == {"a": {"calendar": "shifts:1:1", "anchorKinds": ["header", "person"], "anchors": 10, "previewBytes": 1100},
                   "b": {"calendar": "shifts:1:1", "anchorKinds": ["header", "slot"], "anchors": 8, "previewBytes": 850}}, got
    try:
        annotation_inputs(man, {}, "2026-12-27")
    except common.ConfigError:
        pass
    else:
        raise AssertionError("a window mismatch must be refused")
    # the refusals of a comparison
    ident = {"profile": "dense", "snapshotSha256": "s", "seeds": [1], "insertedRows": {"Users": 5}, "annotationRows": {"CalendarFreeTexts": 0}, "siteCounts": {"Users": 9}}
    bm = {"kind": "perf", "snapshotSha256": "s", "procedure": PROCEDURE}
    bs = {"dataFile": {"identity": ident}}
    check_comparable(bm, dict(bm), bs, dict(ident), "overhead")
    for label, cm, bset, ci in (("snapshot", dict(bm, snapshotSha256="t"), bs, ident), ("kind", dict(bm, kind="golden"), bs, ident), ("fresh", dict(bm, freshCopy=False), bs, ident),
                                ("baseline fresh", dict(bm), bs, ident), ("procedure", dict(bm, procedure={}), bs, ident), ("missing set", dict(bm), None, ident),
                                ("data", dict(bm), bs, dict(ident, seeds=[2]))):
        try:
            check_comparable(dict(bm, freshCopy=False) if label == "baseline fresh" else bm, cm, bset, ci, "overhead")
        except AssertionError:
            continue
        raise AssertionError(f"check_comparable accepted a {label} mismatch")
    # recording keeps the other data set and refuses another build
    meta = {"build": "b1", "snapshotSha256": "s"}
    first = merge_set(None, meta, "overhead", {"x": 1})
    both = merge_set(first, meta, "annotated", {"y": 2})
    assert both["data"]["sets"] == {"overhead": {"x": 1}, "annotated": {"y": 2}}
    assert merge_set(both, meta, "overhead", {"x": 3})["data"]["sets"]["annotated"] == {"y": 2}
    try:
        merge_set(both, dict(meta, build="b2"), "overhead", {})
    except common.ConfigError:
        pass
    else:
        raise AssertionError("another build must be refused")
    # the settle: a slow start settles when two consecutive rounds agree; a drifting series never does
    assert settle_rounds([45, 30, 28, 28]) == 4 and settle_rounds([28, 28, 28]) == 3 and settle_rounds([50, 40, 32, 26, 21]) is None
    calls = iter([120.0] * 5 + [100.0] * 5 + [99.0] * 5 + [98.0] * 5)
    st = settle("c", "/p", getter=lambda c, p: (200, 1, next(calls)))
    assert st == {"rounds": 4, "settled": True, "medianMs": 98.0}, st
    flip = iter(([100.0] * 5 + [200.0] * 5) * SETTLE["maxRounds"])
    st = settle("c", "/p", getter=lambda c, p: (200, 1, next(flip)))                  # every round differs by 100 % from the one before: never settles
    assert st["settled"] is False and st["rounds"] == SETTLE["maxRounds"], st
    assert parse_typeperf('"(PDH-CSV 4.0)","\\\\H\\Processor(_Total)\\% Processor Time"\n"12/12/2026 00:10:01.123","7.5"\n"12/12/2026 00:10:02.123","12.5"\nThe command completed successfully.\n') == 10.0
    assert parse_typeperf("nothing") is None
    assert is_quiet({"busyProcesses": [], "cpuMeanPct": 12.0}) and not is_quiet({"busyProcesses": ["testhost.exe 1"], "cpuMeanPct": 1.0})
    assert not is_quiet({"busyProcesses": [], "cpuMeanPct": 35.0}) and not is_quiet({"busyProcesses": [], "cpuMeanPct": None})
    a = {"v": {"ttfbMsMedian": 100.0}, "w": {"ttfbMsMedian": 30.0}}
    assert sweeps_agree(a, {"v": {"ttfbMsMedian": 115.0}, "w": {"ttfbMsMedian": 33.0}}) == (True, 0.15)
    assert sweeps_agree(a, {"v": {"ttfbMsMedian": 100.0}, "w": {"ttfbMsMedian": 41.0}})[0] is False         # one view moved by 37 %
    assert calibration_deviation(100.0, 119.0) < CALIBRATION_TOLERANCE < calibration_deviation(100.0, 125.0)
    assert 20 < cpu_calibration(1) < 3000
    assert dataset_of({t: 0 for t in ANNOTATION_TABLES}) == "overhead"
    assert dataset_of(dict({t: 0 for t in ANNOTATION_TABLES}, CalendarCellNotes=3)) == "annotated"


# ----------------------------------------------------------------------------------------------------------------------------------
# measurement
# ----------------------------------------------------------------------------------------------------------------------------------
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


def sweeps_agree(prev, cur, tolerance=SWEEPS["tolerance"]):
    """Pure: ``prev`` / ``cur`` are ``{view: summary}`` of two consecutive sweeps -> ``(agree, worst relative deviation of a view's median TTFB)``."""
    worst = max(abs(cur[k]["ttfbMsMedian"] - prev[k]["ttfbMsMedian"]) / prev[k]["ttfbMsMedian"] for k in cur)
    return worst <= tolerance, round(worst, 3)


def settle_rounds(round_medians, cfg=SETTLE):
    """Pure: the index (1-based round count) at which ``cfg['agreements']`` consecutive rounds agree within ``cfg['tolerance']`` of the round before
    them, or ``None`` when they never do."""
    agree = 0
    for i in range(1, len(round_medians)):
        prev = round_medians[i - 1]
        agree = agree + 1 if abs(round_medians[i] - prev) <= cfg["tolerance"] * prev else 0
        if agree >= cfg["agreements"]:
            return i + 1
    return None


def settle(cookie, path, getter=None):
    """Untimed rounds of ``SETTLE['round']`` requests until the instance is in its steady state for this view (see the module doc). Bounded condition
    wait, no sleeps -> ``{"rounds": n, "settled": bool, "medianMs": last round's median}``."""
    getter = getter or timed_get
    medians = []
    while len(medians) < SETTLE["maxRounds"]:
        times = []
        for _ in range(SETTLE["round"]):
            st, _n, t = getter(cookie, path)
            assert st == 200, f"settle GET {path} -> HTTP {st}"
            times.append(t)
        medians.append(statistics.median(times))
        done = settle_rounds(medians)
        if done:
            return {"rounds": done, "settled": True, "medianMs": round(medians[-1], 2)}
    return {"rounds": len(medians), "settled": False, "medianMs": round(medians[-1], 2)}


def measure(cookie, path):
    state = settle(cookie, path)
    for _ in range(WARMUPS):
        st, _n, _t = timed_get(cookie, path)
        assert st == 200, f"warm-up GET {path} -> HTTP {st}"
    sizes, times = [], []
    for _ in range(SAMPLES):
        st, n, t = timed_get(cookie, path)
        assert st == 200, f"GET {path} -> HTTP {st}"
        sizes.append(n)
        times.append(t)
    return dict(summarize(sizes, times), settle=state)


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


def parse_typeperf(text):
    """Mean of the numeric samples in ``typeperf`` CSV output (header line, then ``"time","value"`` lines), or ``None`` when there are none."""
    values = []
    for line in text.splitlines():
        m = re.match(r'^"[^"]*","(-?\d+(?:\.\d+)?)"\s*$', line.strip())
        if m:
            values.append(float(m.group(1)))
    return round(statistics.mean(values), 1) if values else None


def host_load():
    """What else runs on this machine right now: ``{"busyProcesses": [...], "cpuMeanPct": x}`` (a test host / build of another job; the system CPU
    over a 5 s sample). Read-only: nothing is stopped."""
    ps = subprocess.run(["powershell", "-NoProfile", "-NonInteractive", "-Command", BUSY_PS], capture_output=True, text=True, timeout=120)
    busy = [ln.strip() for ln in ps.stdout.splitlines() if ln.strip()]
    tp = subprocess.run(["typeperf", r"\Processor(_Total)\% Processor Time", "-sc", "5"], capture_output=True, text=True, timeout=120)
    return {"busyProcesses": busy, "cpuMeanPct": parse_typeperf(tp.stdout)}


def cpu_calibration(runs=5):
    """The best of ``runs`` timings (ms) of a fixed pure-Python CPU loop: a measure of how fast this machine is RIGHT NOW (a throttled or shared CPU is
    slower). Not a benchmark of anything in the app."""
    best = None
    for _ in range(runs):
        t0 = time.perf_counter()
        acc = 0
        for i in range(CALIBRATION_ITERATIONS):
            acc += i * i % 7
        took = (time.perf_counter() - t0) * 1000
        best = took if best is None else min(best, took)
    return round(best, 1)


def calibration_deviation(a, b):
    """Relative difference of two calibrations (``b`` against ``a``)."""
    return abs(b - a) / a


def is_quiet(load):
    return not load["busyProcesses"] and load["cpuMeanPct"] is not None and load["cpuMeanPct"] <= QUIET_CPU_PCT


def wait_until_quiet(timeout_sec):
    """Bounded condition wait (polls every few seconds, never a fixed sleep before the work) -> ``(quiet, load, waited_sec)``."""
    t0 = time.monotonic()
    load = host_load()
    while not is_quiet(load) and time.monotonic() - t0 < timeout_sec:
        time.sleep(QUIET_POLL_SEC)
        load = host_load()
    return is_quiet(load), load, round(time.monotonic() - t0, 1)


def assert_recordable(cfg):
    """``baseline/perf_e02fd55.json`` is the e02fd55 build measured on a data file: plain e02fd55 (not dirty, not the P0-ARC golden tip - perf is unaffected
    by its archive-only picks, but the file is named for the base and the build is recorded in it), started fresh from a data file."""
    if cfg.build_sha != baselines.GOLDEN_BASE or cfg.raw.get("buildDirty"):
        raise common.ConfigError(f"perf_record needs plain e02fd55 ({baselines.GOLDEN_BASE[:10]}), not dirty; the running build is "
                                 f"{(cfg.build_sha or '?')[:10]}{'+dirty' if cfg.raw.get('buildDirty') else ''}. Start it with run_isolated.ps1 -Build e02fd55 -SourceDb <data file>")
    if cfg.raw.get("keepDb"):
        raise common.ConfigError("the instance was started with -KeepDb: a baseline must come from a FRESH copy of its data file")
    if not cfg.raw.get("sourceDb") or cfg.raw.get("sourceIsFrozenSnapshot"):
        raise common.ConfigError("perf_record needs a dense data file as the source (run_isolated.ps1 -SourceDb <file>), not the bare frozen snapshot")


def run(ctx):
    _selftest()
    args = ctx.args
    use_manifest = args.get("perf_window") == "manifest"
    record_arg, base_arg = args.get("perf_record"), args.get("perf_baseline")
    strict = args.get("perf_strict") == "1"
    if (record_arg or base_arg) and not use_manifest:
        raise common.ConfigError("perf_record / perf_baseline need --arg perf_window=manifest: a baseline is tied to the generated data it was measured on")
    if record_arg and base_arg:
        raise common.ConfigError("perf_record and perf_baseline are two different runs")
    ids = scn.Ids()
    manifest = dataset = identity = None
    if use_manifest:       # synthetic data: the generator recorded the window it filled
        manifest, dataset, identity = load_dense_manifest()
        window = common.Window(datetime.date.fromisoformat(manifest["perfWindowStart"]))
        phase = args.get("perf_phase", dataset)
        if phase != dataset:
            raise common.ConfigError(f"--arg perf_phase={phase}: this copy is the '{dataset}' data set ({identity['annotationRows']})")
    else:
        window = db.clean_window(weeks=2)
        phase = args.get("perf_phase", "overhead")
    assert phase in LIMITS, f"--arg perf_phase={phase!r}: use one of {sorted(LIMITS)}"
    if record_arg:
        assert_recordable(ctx.cfg)
    if record_arg or base_arg:
        assert_unmodified_copy(ctx.cfg, "before the measurement")
    switch = switch_state(ctx.cfg)
    if base_arg and switch == "off":
        raise common.ConfigError(f"the comparison needs the {FLAG} switch ON (05 section 14 (a)/(b)): set it with set_switch.py on --no-probe, then run again")

    quiet, load_before, waited = wait_until_quiet(int(args.get("perf_quiet_wait", 1200)))
    cal_before = cpu_calibration()
    if record_arg and not quiet:
        raise common.ConfigError(f"the machine did not become quiet within {waited} s (busy: {load_before['busyProcesses']}, CPU {load_before['cpuMeanPct']} %): "
                                 "a baseline recorded now would carry another job's noise. Run again when the other jobs are done")
    context, page = ctx.login(PERSONA)
    cookie = "; ".join(f"{c['name']}={c['value']}" for c in context.cookies())
    common.register_secret(cookie)
    out = {"window": window.record(), "phase": phase, "switch": switch, "views": {}}
    previous, sweep_log = None, []
    for _sweep in range(SWEEPS["maxSweeps"]):          # the first sweep warms the instance and is discarded; the last one is the measurement
        out["views"] = {}
        for name, path in views(ids, window.d(0)).items():
            out["views"][f"{PERSONA}/{name}"] = measure(cookie, path)
        if previous is not None:
            agreed, worst = sweeps_agree(previous, out["views"])
            sweep_log.append({"sweep": len(sweep_log) + 2, "agreesWithPrevious": agreed, "worstViewDeviation": worst})
            if agreed:
                break
        previous = out["views"]
    sweeps_agreed = bool(sweep_log) and sweep_log[-1]["agreesWithPrevious"]
    out["sweeps"] = {"count": len(sweep_log) + 1, "agreed": sweeps_agreed, "log": sweep_log}
    unsettled = [k for k, v in out["views"].items() if not v["settle"]["settled"]]
    load_after = host_load()
    cal_after = cpu_calibration()
    out["host"] = {"quietBefore": quiet, "waitedSec": waited, "before": load_before, "after": load_after, "calibrationMs": {"before": cal_before, "after": cal_after}}

    # annotation endpoints: absolute budgets when they exist
    scope = f"shifts:{ids.mol}:{ids.jt}"
    abs_res, not_evaluated = {}, []
    rng = f"/Api/Calendar/Annotations/Range?scope={scope}&from={window.d(0)}&to={window.d(13)}"
    probe, _n, _t = timed_get(cookie, rng)
    if probe == 404:
        abs_res["range"] = "not evaluated: GET Annotations/Range answers 404 on this build / switch state"
        not_evaluated.append("GET Annotations/Range p95 (endpoint answers 404)")
    else:
        r = measure(cookie, rng)
        abs_res["range"] = {"ttfbMsP95": r["ttfbMsP95"], "bytesMedian": r["htmlBytesMedian"], "limit": ABS["range_p95_ms"]}
    frag = f"/Api/Calendar/Annotations/CellFragment?scope={scope}&kind=person&date={window.d(1)}&target={ids.subject}"
    probe, _n, _t = timed_get(cookie, frag)
    if probe == 404:
        abs_res["cellFragment"] = "not evaluated: GET Annotations/CellFragment answers 404 on this build (UI-02 adds it)"
        not_evaluated.append("GET Annotations/CellFragment p95 and size (endpoint answers 404)")
    else:
        f = measure(cookie, frag)
        abs_res["cellFragment"] = {"ttfbMsP95": f["ttfbMsP95"], "bytesMedian": f["htmlBytesMedian"], "limits": {"ms": ABS["fragment_p95_ms"], "bytes": ABS["fragment_bytes"]}}
    abs_res["annotationQueriesPerRender"] = ("asserted server-side by the xUnit tests AnnotationQueryBudgetTests (2 commands on every calendar kind and level, "
                                             "independent of the data volume); not measurable from outside")
    out["absolute"] = abs_res

    meta_extra = {"procedure": PROCEDURE, "switch": switch}
    if use_manifest:
        src = ctx.cfg.raw.get("sourceDb")
        out["dataFile"] = {"role": dataset, "file": os.path.basename(src) if src else None, "sha256": ctx.cfg.source_sha256,
                           "bytes": os.path.getsize(src) if src and os.path.exists(src) else None, "migration": db.latest_migration(), "identity": identity}
        meta_extra.update({"snapshotSha256": identity["snapshotSha256"], "freshCopy": True})        # the FROZEN snapshot, not the hash of the data file
    ctx.save("perf_measured", baselines.make_baseline("perf", out, window, baselines.NormCtx.for_run(window.start, cfg=ctx.cfg), meta_extra))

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

    verdict, result = "no comparison baseline given (measured only)", {}
    caveats = [f"{k}: did not reach a steady state in {SETTLE['maxRounds']} settle rounds (a busy machine?); its numbers are less reliable" for k in unsettled]
    if calibration_deviation(cal_before, cal_after) > CALIBRATION_TOLERANCE:
        caveats.append(f"the machine's speed changed during the run (CPU calibration {cal_before} ms before, {cal_after} ms after)")
    cal_max = args.get("perf_calibration_max_ms")
    if record_arg and cal_max and max(cal_before, cal_after) > float(cal_max):
        caveats.append(f"the machine is slower than its fast state (CPU calibration {cal_before} / {cal_after} ms, perf_calibration_max_ms={cal_max})")
    if not sweeps_agreed:
        caveats.append(f"no two consecutive sweeps agreed within {SWEEPS['tolerance']:.0%} in {out['sweeps']['count']} sweeps (the timings moved during the run: another job on the machine?)")
    if not quiet:
        caveats.append(f"the machine was busy when the measurement started (processes {load_before['busyProcesses']}, CPU {load_before['cpuMeanPct']} %)")
    if not is_quiet(load_after):
        caveats.append(f"the machine was busy when the measurement ended (processes {load_after['busyProcesses']}, CPU {load_after['cpuMeanPct']} %)")
    if record_arg and caveats:
        problems += caveats
    if record_arg or base_arg:
        assert_unmodified_copy(ctx.cfg, "after the measurement")
    if record_arg:
        assert not problems, "refusing to record a baseline that fails the structural rules: " + "; ".join(problems)
        dest = PERF_FILE if record_arg == "default" else common.resolve_out_path(record_arg)
        if common.is_inside(dest, baselines.BASELINE_DIR) and os.path.normcase(os.path.abspath(dest)) != os.path.normcase(os.path.abspath(PERF_FILE)):
            raise common.ConfigError(f"--arg perf_record={record_arg}: only baseline/perf_{baselines.GOLDEN_BUILD}.json may be written inside the baseline folder")
        full = baselines.make_baseline("perf", out, window, baselines.NormCtx.for_run(window.start, cfg=ctx.cfg), meta_extra)
        section = {"capturedAt": full["meta"]["capturedAt"], "window": out["window"], "switch": switch, "dataFile": out["dataFile"], "host": out["host"], "sweeps": out["sweeps"], "views": out["views"], "absolute": abs_res}
        existing = baselines.load_json(dest) if os.path.exists(dest) else None
        baselines.save_json(dest, merge_set(existing, full["meta"], dataset, section))
        verdict = f"recorded the '{dataset}' data set of {os.path.relpath(dest, common.WORKTREE_DIR) if common.is_inside(dest, common.WORKTREE_DIR) else dest}"
    elif base_arg:
        path = PERF_FILE if base_arg == "default" else common.resolve_out_path(base_arg)
        base = baselines.load_json(path)
        cur_meta = baselines.make_baseline("perf", out, window, baselines.NormCtx.for_run(window.start, cfg=ctx.cfg), meta_extra)["meta"]
        base_set = base["data"]["sets"].get(phase)
        check_comparable(base["meta"], cur_meta, base_set, identity, phase)
        inputs = annotation_inputs(manifest, view_calendars(ids), window.d(0)) if phase == "annotated" and "post" in manifest else {}
        inputs = {f"{PERSONA}/{k}": v for k, v in inputs.items()}
        inputs[f"{PERSONA}/team"] = {"anchors": 0, "na": "the Team page is not an annotation calendar (no CalendarKind)"}
        base_cal = (base_set.get("host") or {}).get("calibrationMs")
        if base_cal:
            for label, value in (("before", cal_before), ("after", cal_after)):
                if calibration_deviation(base_cal["before"], value) > CALIBRATION_TOLERANCE:
                    caveats.append(f"the machine's speed differs from the recording (CPU calibration {base_cal['before']} ms then, {value} ms {label} this run): the timings are not comparable")
        else:
            caveats.append("the baseline set carries no CPU calibration: the machine's speed at the recording is unknown")
        result = evaluate(phase, out["views"], base_set["views"], inputs)
        problems += result["problems"]
        not_evaluated += result["notEvaluated"]
        if base_set["dataFile"].get("sha256") == out["dataFile"]["sha256"]:
            data_note = "the very file the baseline was recorded on"
        else:
            data_note = "regenerated data with the same identity"
        verdict = f"compared with {os.path.basename(path)} ({phase}; baseline build {str(base['meta'].get('build'))[:10]}, this build {str(ctx.cfg.build_sha)[:10]}, switch {switch}; {data_note})"
        out["comparison"] = {"inputs": inputs, **result}
        ctx.save("perf_comparison", out["comparison"])
    if strict and (not_evaluated or caveats):
        problems.append("perf_strict=1 and sub-checks could not be evaluated / caveats exist: " + "; ".join(not_evaluated + caveats))
    assert not problems, "performance budget: " + "; ".join(problems) + (f" [caveats: {'; '.join(caveats)}]" if caveats else "")
    return {"phase": phase, "verdict": verdict, "switch": switch, "settleRounds": {k: v["settle"]["rounds"] for k, v in out["views"].items()}, "caveats": caveats, "host": out["host"], "sweeps": out["sweeps"],
            "views": {k: {"htmlBytesMedian": v["htmlBytesMedian"], "ttfbMsMedian": v["ttfbMsMedian"], "ttfbMsP95": v["ttfbMsP95"]} for k, v in out["views"].items()},
            "absolute": abs_res, "markupPerAnchor": result.get("markupPerAnchor"), "notEvaluated": not_evaluated}
