"""BV-08 / 05 section 14: performance budget of the calendar grids (ported ``bv08_perf.py``, completed by P0-06c).

Procedure (05 section 14): two-week grids of every calendar for one persona; per view **5 warm-up requests, then 30 timed requests**;
the metrics are the **median** HTML size (bytes) and the **median** time to first byte (server time) over the same 30, and the
**p95 = nearest rank (the 29th of the 30 sorted values)**. A request is a plain HTTP GET with the persona's session cookie,
so what is measured is the server's render and the page weight, not the browser.

P0-06c adds two steps to the procedure, because the first minutes of an instance are slower than its steady state (the same e02fd55 build on the
same data file: 217 ms vs 167 ms median for the By-Person page and 45 ms vs 28 ms for On-Call in a run right after a start, against later runs on that
instance; a baseline recorded in such a run makes every later build look faster than it is):

* the **settle** in front of the 5 warm-ups of every view: untimed rounds of 5 requests until a round has agreed with the round before it twice in a row
  (each within 15 % of its predecessor, i.e. three rounds in a row; a condition wait, at least 3 and at most 40 rounds). The rounds each view needed are
  recorded; a view that never settles fails a recording and is listed as a caveat in a comparison;
* **the sweeps** (fix round 1: the discarded sweep is no longer an agreement partner): the first complete sweep over all views only warms the instance and is
  thrown away - it is never compared with a later sweep (four recordings that were the first run on a fresh instance put On-Call at 41-46 ms, eight
  later readings of the same build at 27.4-28.8 ms). Measured sweeps follow (at most 6, so at most 7 in all) until the LAST THREE measured sweeps agree:
  per view their three median TTFBs lie within 7 % of each other (``(max - min) / median``, ``SWEEPS['tolerance']``). What is recorded per view is the
  sweep with the MIDDLE median of those three (so ``ttfbMsMedian`` is the median of three sweep medians, and the samples, p95 and sizes belong to one real
  sweep), together with the three medians (``sweepMedians``) and their spread (``noise``). A machine that disturbs the timings *during* the run - another
  job's test host starting and stopping between the quiet checks put Chores at 416 ms and On-Call at 91 ms in a recording whose before / after samples
  looked quiet - never produces three agreeing sweeps and is listed as a caveat (a recording is refused).

Both are part of ``PROCEDURE`` (``revision`` 2): a comparison refuses a baseline recorded with another procedure, and says which revision it was.

Verdicts of a COMPARISON (fix round 1): ``pass``, ``fail`` or **INCONCLUSIVE**. A median TTFB growth is judged against its limit with the measured noise
band of that view (the larger of the ``noise`` of this run and of the baseline): beyond the limit by more than the band = fail, below it by at least the
band = pass, inside the band = inconclusive (By-Shift sits at +10..14 % against a 15 % limit: a verdict on it is not decided by the app alone). HTML size,
markup per anchor and the structural rules are deterministic and stay strict. A CPU calibration more than 20 % off in EITHER direction from the recording
(a faster machine hides a regression, a slower one invents one), a machine whose speed changed by more than 20 % during the run, or a baseline without a
calibration make the whole timing verdict inconclusive. Inconclusive is its own state, never a pass: the test raises ``common.Inconclusive``
(``run_e2e.py``: status ``inconclusive``, exit code 4); ``--arg perf_strict=1`` treats it as a failure, like every not-evaluated sub-check and caveat.

A timing is only worth recording on a quiet machine: the host shares its CPU with other jobs (a parallel ``dotnet test`` run of another worktree
doubled the median of the 28 ms On-Call page and put 60 ms between two recordings of the same build). Before measuring, the test waits (a bounded condition
wait, ``--arg perf_quiet_wait=<seconds>``, default 1200) until no test host / build process of another job is running and the system CPU load of a 5 s
sample is at most 20 %; the load seen is recorded (``host``). A RECORDING on a machine that never became quiet is refused; a comparison goes
ahead and lists the busy machine as a caveat (``--arg perf_strict=1`` fails it).

Neither check sees a machine that is uniformly slower for minutes (a 2.4x slower state, quiet processes, two agreeing sweeps, was recorded once): each run
therefore also measures a fixed CPU workload (``cpu_calibration``: the best of 5 runs of a 1M-iteration loop, before and after the sweeps) and stores it in
``host``. A comparison is INCONCLUSIVE when the machine is more than 20 % slower or faster than at the recording (``CALIBRATION_TOLERANCE``,
``calibration_reasons``), and a recording is refused when the two calibrations of the run differ by more than 20 %; ``--arg perf_calibration_max_ms=<ms>``
additionally refuses a recording slower than a calibration the operator knows to be this machine's fast state (see the README, "Performance baseline").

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
  (``VIEW_CALENDARS`` says which anchor kinds each view shows). Markup per anchor = (HTML growth - preview bytes) / anchors. LIVE since SH-01
  (the first page that draws annotations): the check is gated on what the page itself says - after the sweeps each view is fetched once more,
  untimed, and ``annotation_surface`` reads the grid root's ``data-annotations-enabled`` and counts the annotation layers
  (``class="cal-annot``, one per drawn anchor) and, among them, the layers with stored content (``data-annot-v``). A view without the
  attribute, with no CONTENT layer (a writer's empty headers draw a pencil layer each: layers alone prove nothing), or whose HTML grew by
  less than the preview bytes it must contain, is NOT EVALUATED - never a pass - and says which it is; otherwise it is judged. (A summary without ``annotationSurface`` - a record older
  than SH-01 - falls back to the old byte heuristic: HTML growth >= preview bytes.) The growth is taken against the SAME build on the M0
  data when ``--arg perf_head_m0=<a perf_measured file of this build, phase overhead, same switch state>`` is given (head-M1 minus
  head-M0: only the annotations differ); without it the growth is against the baseline build, which also contains every always-on change
  since then - an over-estimate, so a pass is still a pass and a failure says that the exact figure needs ``perf_head_m0``.
  ``--arg perf_strict=1`` turns every not-evaluated sub-check into a failure;
* absolute, when the endpoints exist (they answer 404 on a build without them and are then NOT EVALUATED): ``GET Annotations/Range``
  (2 weeks) <= 200 ms p95; ``GET Annotations/CellFragment`` <= 100 ms p95 and <= 5 KB;
* "annotation queries per grid render = 2" cannot be seen from outside; it is asserted in xUnit with a test-only EF interceptor
  (``AnnotationQueryCounter``): ``AnnotationQueryBudgetTests`` pin the SERVICE (``GetRangeAsync`` = 2 commands on every calendar kind and level,
  whatever the data volume) and, since SH-01, ``ShiftsPageAnnotationQueryCountTests`` pin the PAGE (one render of the Shifts page - page model,
  mode configuration, grid component - on one counted context: exactly 2 commands on the annotation content tables; the mode preference is 1
  command of its own and a render without an active draft reads nothing staged). The entry that kept ``perf_strict=1`` from passing without the
  page-level test (``PAGE_QUERIES_NOT_EVALUATED``) was removed together with that test. The remaining deferred checks and their owners are in
  the README ("Performance baseline", "Deferred checks").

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
           "views": {"<persona>/<view>": {"htmlBytesMedian", "ttfbMsMedian", "ttfbMsP95", "htmlBytesSamples": [30], "ttfbMsSamples": [30],
                                          "sweepMedians": [3], "noise"}},
           "absolute": {...}}

Without ``perf_baseline`` the test MEASURES and records (``ctx.save('perf_measured')``) and asserts the structural rules: 35 requests per
view, all HTTP 200, p95 computed by nearest rank, no view slower than the 5 s sanity ceiling. The threshold arithmetic and the refusals
are proven by ``_selftest()`` on every run.

Two lanes (HX-04): the test REFUSES to run (``ConfigError`` before any request) while the other lane's instance is listening - a timing result taken
next to another running instance (and its builds, tests, browsers) does not count. ``timed_get`` talks to this lane's port (``common.ISOLATED_PORT``).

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
ANNOTATION_ROOT_ATTRIBUTE = "data-annotations-enabled"     # the grid root says the annotation surface is on for this render (Default.cshtml, R109)
ANNOTATION_LAYER = re.compile(r'class="cal-annot[ "]')       # one annotation layer per drawn anchor (_CellAnnotation.cshtml); not its inner elements
ANNOTATION_CONTENT = 'data-annot-v="'                        # a layer that carries a STORED Free Text version; a writer's empty header (pencil only) has none
PERSONA = "moladmin_oren"
FLAG = "FF_CALENDAR_ANNOTATIONS"
ANNOTATION_TABLES = ("CalendarFreeTexts", "CalendarFreeTextRevisions", "CalendarCellNotes", "CalendarCellNoteRevisions", "DraftAnnotationChanges")
SETTLE = {"round": 5, "tolerance": 0.15, "agreements": 2, "maxRounds": 40}
# Sweep 1 is thrown away and is no partner of any later sweep; ``measured`` sweeps must agree within ``tolerance`` (a spread, see ``sweeps_agree``); the
# record is the median of those; ``maxSweeps`` counts the discarded one. 7 % = about half the smallest budget (15 %).
SWEEPS = {"discardFirst": True, "discardedIsPartner": False, "measured": 3, "tolerance": 0.07, "maxSweeps": 7, "record": "middle of the 3 agreeing sweeps"}
PROCEDURE_REVISION = 2
PROCEDURE = {"revision": PROCEDURE_REVISION, "warmups": WARMUPS, "samples": SAMPLES, "p95": "nearest rank (29th of 30)", "viewMode": "2weeks",
             "persona": PERSONA, "settle": SETTLE, "sweeps": SWEEPS}
# The procedure of the first recording (``baseline/perf_e02fd55.json`` as committed at c8f0ee5): no ``revision``, the discarded sweep was the partner of
# the next one, two sweeps within 20 % agreed. Kept so the refusal of such a baseline stays under test after the file has been re-recorded.
PROCEDURE_REVISION_1 = {"warmups": 5, "samples": 30, "p95": "nearest rank (29th of 30)", "viewMode": "2weeks", "persona": "moladmin_oren",
                        "settle": {"round": 5, "tolerance": 0.15, "agreements": 2, "maxRounds": 40},
                        "sweeps": {"discardFirst": True, "tolerance": 0.2, "maxSweeps": 4}}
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


def ttfb_verdict(growth_value, limit, noise):
    """Pure. A median TTFB growth against its limit, with the measured noise band of the view: ``fail`` when it is beyond the limit by more than the
    band, ``pass`` when it is below the limit by at least the band, ``inconclusive`` inside the band (the app does not decide it alone). With a zero
    band this is the plain ``growth > limit`` rule."""
    if growth_value > limit + noise:
        return "fail"
    if growth_value <= limit - noise:
        return "pass"
    return "inconclusive"


def annotation_surface(html):
    """Pure. What a calendar page says about its annotation surface -> ``{"enabled": the grid root carries data-annotations-enabled,
    "layers": the number of annotation layers drawn, "contentLayers": those of them that carry stored text (``data-annot-v``)}``. The gate of the
    markup-per-anchor check (SH-01, P0-06c review M1). ``layers`` alone proves nothing: a WRITER's date headers always draw a layer (the pencil),
    stored content or not (SH-01 fix round 1) - only ``contentLayers`` says that stored annotations are drawn."""
    return {"enabled": ANNOTATION_ROOT_ATTRIBUTE in html, "layers": len(ANNOTATION_LAYER.findall(html)),
            "contentLayers": html.count(ANNOTATION_CONTENT)}


def evaluate(phase, current, baseline, annotation_inputs=None, same_build_overhead=None):
    """Pure. ``current`` / ``baseline`` are ``{view: summary}``; ``annotation_inputs`` (phase ``annotated``) is
    ``{view: {"anchors": n, "previewBytes": m}}`` for the views that show annotation anchors; ``same_build_overhead`` (optional) is
    ``{view: summary}`` of THIS build on the M0 data: the markup growth is then taken against it instead of against the baseline build.

    -> ``{"problems": [violations], "timingProblems": [the TTFB ones among them], "inconclusive": [TTFB growths inside the noise band],
    "notEvaluated": [sub-checks that could not be judged and why], "markupPerAnchor": {view: bytes}}``.
    The noise band of a view is the larger of the ``noise`` (spread of the agreeing sweeps) of the two summaries; a summary without one counts as 0.
    A sub-check that cannot be judged is NEVER a pass: it is listed in ``notEvaluated`` (or, for a TTFB inside the band, in ``inconclusive``)."""
    problems, timing, inconclusive, skipped, per_anchor, lim = [], [], [], [], {}, LIMITS[phase]
    for view, cur in current.items():
        base = baseline.get(view)
        if base is None:
            problems.append(f"{view}: not in the baseline file")
            continue
        t = growth(cur["ttfbMsMedian"], base["ttfbMsMedian"])
        noise = max(cur.get("noise") or 0.0, base.get("noise") or 0.0)
        verdict = ttfb_verdict(t, lim["ttfb_growth"], noise)
        if verdict == "fail":
            msg = (f"{view}: median TTFB grew {t:.1%} (limit {lim['ttfb_growth']:.0%}, noise band {noise:.1%}): "
                   f"{base['ttfbMsMedian']} -> {cur['ttfbMsMedian']} ms")
            problems.append(msg)
            timing.append(msg)
        elif verdict == "inconclusive":
            inconclusive.append(f"{view}: median TTFB grew {t:.1%} against the {lim['ttfb_growth']:.0%} limit, inside the measured noise band of "
                                f"{noise:.1%}: {base['ttfbMsMedian']} -> {cur['ttfbMsMedian']} ms")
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
        own = (same_build_overhead or {}).get(view)
        grew = cur["htmlBytesMedian"] - (own if own is not None else base)["htmlBytesMedian"]
        previews = max(info.get("previewBytes", 0), 0)
        surface = cur.get("annotationSurface")
        if surface is not None:              # SH-01: gated on what the page itself says, not on a byte heuristic
            if not surface.get("enabled"):
                skipped.append(f"{view}: markup per annotated anchor - the page's grid carries no {ANNOTATION_ROOT_ATTRIBUTE} (the annotation surface is "
                               f"off for this view), although the data has {info['anchors']} annotated anchors in the window")
                continue
            content = surface.get("contentLayers") or 0
            if not content:                  # layers alone do not count: a writer's empty headers draw one each (fix round 1)
                skipped.append(f"{view}: markup per annotated anchor - the annotation surface is on but the page draws no layer with stored content "
                               f"({surface.get('layers') or 0} layers, none with data-annot-v) for the {info['anchors']} annotated anchors of the window "
                               "(this view does not render its annotations yet)")
                continue
            if grew < previews:              # the stored previews cannot be in a page that grew by less than their own bytes: never a pass
                skipped.append(f"{view}: markup per annotated anchor - the page draws {content} content layers for {info['anchors']} annotated anchors but its "
                               f"HTML grew {grew:g} bytes, less than the {previews} bytes of the previews it must contain (the view renders only part of its "
                               "annotations, or the growth is measured against the wrong record)")
                continue
        elif previews <= 0 or grew < previews:  # a record from before SH-01: the old heuristic
            skipped.append(f"{view}: markup per annotated anchor - the page does not render the annotation previews yet (HTML grew {grew:g} bytes over the "
                           f"baseline, the {info['anchors']} annotated anchors' previews alone are {previews} bytes)")
            continue
        per = (grew - previews) / info["anchors"]
        per_anchor[view] = round(per, 1)
        if per > lim["markup_bytes_per_anchor"]:
            against = ("" if own is not None else " - measured against the BASELINE build, which includes every always-on change since then: "
                       "pass --arg perf_head_m0=<perf_measured of this build on the M0 data> for the exact figure")
            problems.append(f"{view}: {per:.0f} bytes of markup per annotated anchor (limit {lim['markup_bytes_per_anchor']}){against}")
    return {"problems": problems, "timingProblems": timing, "inconclusive": inconclusive, "notEvaluated": skipped, "markupPerAnchor": per_anchor}


def judge(hard, timing, machine_state, inconclusive, strict=False, not_evaluated=(), caveats=()):
    """Pure. The outcome of a run -> ``(outcome, failures)``, ``outcome`` one of ``pass`` / ``fail`` / ``inconclusive``.

    ``hard`` = failures that do not depend on the machine's speed (HTML size, markup per anchor, structural rules, a missing baseline view);
    ``timing`` = failures that do (TTFB beyond the noise band, absolute p95 limits); ``machine_state`` = reasons the timings cannot be compared with the
    recording at all (CPU calibration off in either direction, speed changed during the run, no calibration at the recording); ``inconclusive`` = TTFB
    growths inside the noise band. A hard failure always fails; otherwise a machine-state reason makes the whole timing verdict inconclusive (a failure
    on a machine 25 % slower than at the recording may be the machine, a pass on a faster one may hide a regression); otherwise a timing failure fails
    and a growth inside the band is inconclusive. ``strict`` (``--arg perf_strict=1``) fails on a sub-check that was not evaluated, on any caveat
    and on an inconclusive outcome - inconclusive is never a pass."""
    hard = list(hard)
    if strict and (not_evaluated or caveats):
        hard.append("perf_strict=1 and sub-checks could not be evaluated / caveats exist: " + "; ".join(list(not_evaluated) + list(caveats)))
    if strict and (machine_state or inconclusive):
        hard.append("perf_strict=1 treats an inconclusive comparison as not-pass: " + "; ".join(list(machine_state) + list(inconclusive)))
    if hard:
        return "fail", hard + list(timing)
    if machine_state:
        return "inconclusive", []
    if timing:
        return "fail", list(timing)
    if inconclusive:
        return "inconclusive", []
    return "pass", []


def procedure_revision(procedure):
    """The revision of a recorded procedure: the first recording (c8f0ee5) predates the field and counts as 1."""
    return (procedure or {}).get("revision", 1)


def calibration_reasons(base_cal, cal_before, cal_after):
    """Pure. Why the timings of a COMPARISON cannot be compared with the recording's (each reason makes the run inconclusive): the machine's speed
    (CPU calibration) differs from the recording's by more than ``CALIBRATION_TOLERANCE`` in EITHER direction - slower invents a regression, faster
    hides one - or changed by more than that during the run, or the baseline recorded no calibration. ``base_cal`` = ``{"before", "after"}`` or ``None``."""
    reasons = []
    if calibration_deviation(cal_before, cal_after) > CALIBRATION_TOLERANCE:
        reasons.append(f"the machine's speed changed during the run (CPU calibration {cal_before} ms before, {cal_after} ms after)")
    if not base_cal:
        reasons.append("the baseline set carries no CPU calibration: the machine's speed at the recording is unknown")
        return reasons
    for label, value in (("before", cal_before), ("after", cal_after)):
        dev = calibration_deviation(base_cal["before"], value)
        if dev > CALIBRATION_TOLERANCE:
            reasons.append(f"the machine is {dev:.0%} {'slower' if value > base_cal['before'] else 'faster'} than at the recording "
                           f"(CPU calibration {base_cal['before']} ms then, {value} ms {label} this run): the timings are not comparable")
    return reasons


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
        raise AssertionError(f"performance comparison refused: the baseline was recorded with procedure revision {procedure_revision(base_meta.get('procedure'))} "
                             f"({base_meta.get('procedure')}), this run measures with revision {procedure_revision(cur_meta.get('procedure'))} ({cur_meta.get('procedure')}); "
                             "re-record the baseline with this procedure (plain e02fd55 on each data file: --arg perf_record=default, README 'Performance baseline')")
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
    # SH-01: the gate is what the page says. No root attribute -> not evaluated, whatever the bytes; attribute but no layer -> not evaluated;
    # layers drawn -> judged, also when the growth is smaller than the preview bytes would suggest (the old heuristic would have skipped it)
    def with_surface(html, enabled, layers, content=None):
        return {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": html,
                      "annotationSurface": {"enabled": enabled, "layers": layers, "contentLayers": layers if content is None else content}}}
    off = evaluate("annotated", with_surface(3000, False, 0), base, inputs)
    assert off["problems"] == [] and len(off["notEvaluated"]) == 1 and "data-annotations-enabled" in off["notEvaluated"][0] and off["markupPerAnchor"] == {}
    bare = evaluate("annotated", with_surface(3000, True, 0), base, inputs)
    assert bare["problems"] == [] and len(bare["notEvaluated"]) == 1 and "no layer with stored content" in bare["notEvaluated"][0]
    # fix round 1: a WRITER's page draws a pencil layer on every header although no stored annotation is rendered - 14 layers, none with content.
    # That was judged (and passed with a small or negative figure); it is not evaluated, whatever the bytes
    for html in (1100, 1500, 3000):
        pencils = evaluate("annotated", with_surface(html, True, 14, content=0), base, inputs)
        assert pencils["problems"] == [] and pencils["markupPerAnchor"] == {} and len(pencils["notEvaluated"]) == 1, pencils
        assert "none with data-annot-v" in pencils["notEvaluated"][0]
    assert judge([], [], [], [], strict=True, not_evaluated=evaluate("annotated", with_surface(1500, True, 14, content=0), base, inputs)["notEvaluated"])[0] == "fail"
    live = evaluate("annotated", with_surface(3000, True, 10), base, inputs)
    assert live["problems"] == [] and live["notEvaluated"] == [] and live["markupPerAnchor"] == {"v": 100.0}
    # fix round 1: content layers exist but the page grew by less than the previews it must contain (500 < 1000): the old false pass (-50 bytes
    # per anchor) is NOT EVALUATED now, and strict fails on it; at exactly the preview bytes it is judged (0 bytes of markup per anchor)
    part = evaluate("annotated", with_surface(1500, True, 10), base, inputs)
    assert part["problems"] == [] and part["markupPerAnchor"] == {} and len(part["notEvaluated"]) == 1 and "less than the 1000 bytes" in part["notEvaluated"][0], part
    assert judge([], [], [], [], strict=True, not_evaluated=part["notEvaluated"])[0] == "fail"
    assert evaluate("annotated", with_surface(2000, True, 10), base, inputs)["markupPerAnchor"] == {"v": 0.0}
    over = evaluate("annotated", with_surface(5000, True, 10), base, inputs)
    assert len(over["problems"]) == 1 and "perf_head_m0" in over["problems"][0]                # against the baseline build: says how to get the exact figure
    # head-M1 minus head-M0 on the same build: 5000 - 2400 - 1000 previews = 160 per anchor, inside the limit; and a failure there is plain
    m0 = {"v": {"ttfbMsMedian": 100, "htmlBytesMedian": 2400}}
    same = evaluate("annotated", with_surface(5000, True, 10), base, inputs, m0)
    assert same["problems"] == [] and same["markupPerAnchor"] == {"v": 160.0}
    worse = evaluate("annotated", with_surface(7000, True, 10), base, inputs, m0)
    assert len(worse["problems"]) == 1 and "perf_head_m0" not in worse["problems"][0]
    assert annotation_surface('<div class="excel-calendar" data-annotations-enabled><div class="cal-annot" data-annot-v="1"><bdi class="cal-annot__text">x</bdi>'
                              '<div class="cal-annot--inherited"></div></div><div class="cal-annot cal-annot--header"></div>') == {"enabled": True, "layers": 2, "contentLayers": 1}
    assert annotation_surface('<div class="excel-calendar"><button class="cal-annot__edit"></button>') == {"enabled": False, "layers": 0, "contentLayers": 0}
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
    # the settle: a slow start settles when a round has agreed with its predecessor twice in a row (three rounds in a row); a drifting series never does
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
    assert calibration_deviation(100.0, 119.0) < CALIBRATION_TOLERANCE < calibration_deviation(100.0, 125.0)
    assert 20 < cpu_calibration(1) < 3000
    # the rate-limited /Api/Calendar/* endpoints: a 429 is no sample - wait Retry-After and ask again; the timing is that of the served request
    served, slept = iter([(429, 90, 0.4, 2.0), (429, 90, 0.4, None), (200, 1234, 21.5, None)]), []
    assert timed_get_limited("c", "/p", raw=lambda *a: next(served), sleep=slept.append) == (200, 1234, 21.5) and slept == [2.0, 1.0], slept
    assert timed_get_limited("c", "/p", raw=lambda *a: (404, 0, 3.0, None), sleep=slept.append) == (404, 0, 3.0)
    try:
        timed_get_limited("c", "/p", raw=lambda *a: (429, 0, 0.1, 10.0), sleep=lambda s: None)
    except AssertionError as ex:
        assert "rate limited" in str(ex)
    else:
        raise AssertionError("a permanently rate-limited endpoint must fail, not loop")
    assert dataset_of({t: 0 for t in ANNOTATION_TABLES}) == "overhead"
    assert dataset_of(dict({t: 0 for t in ANNOTATION_TABLES}, CalendarCellNotes=3)) == "annotated"
    _selftest_fix_round_1()
    _selftest_sh01()


def _sweep(**ttfb):
    """A fake sweep ``{view: summary}`` for the self-test (only the fields the sweep logic reads, plus empty samples)."""
    return {k: {"ttfbMsMedian": float(v), "htmlBytesMedian": 1000, "ttfbMsP95": float(v), "htmlBytesSamples": [], "ttfbMsSamples": [],
                "settle": {"rounds": 3, "settled": True, "medianMs": float(v)}} for k, v in ttfb.items()}


def _selftest_sh01():
    """SH-01: a head-M0 record is accepted only from the same build, the overhead phase and the same switch state."""
    good = {"meta": {"kind": "perf", "build": "abc"}, "data": {"phase": "overhead", "switch": "on", "views": {"v": {"htmlBytesMedian": 1}}}}
    assert head_m0_views(good, "abc", "on") == {"v": {"htmlBytesMedian": 1}}
    for bad, build, switch in ((good, "other", "on"), (good, None, "on"), (good, "abc", "off"),
                               ({"meta": {"kind": "perf", "build": "abc"}, "data": {"phase": "annotated", "switch": "on", "views": {}}}, "abc", "on"),
                               ({"meta": {"kind": "golden", "build": "abc"}, "data": {"phase": "overhead", "switch": "on", "views": {}}}, "abc", "on"),
                               ({}, "abc", "on")):
        try:
            head_m0_views(bad, build, switch)
        except common.ConfigError:
            continue
        raise AssertionError(f"head_m0_views accepted {bad!r} for build {build!r}, switch {switch!r}")
    assert load_head_m0(None, "abc", "on") is None


def _selftest_fix_round_1():
    """P0-06c fix round 1 (review I1 / I3): the discarded sweep is no partner, the record is the median of 3 agreeing measured sweeps, a difference inside
    the measured noise is INCONCLUSIVE, a calibration off in either direction makes the run inconclusive, a baseline of the old procedure is refused."""
    assert SWEEPS["tolerance"] == 0.07 and SWEEPS["measured"] == 3 and SWEEPS["maxSweeps"] == 7 and SWEEPS["discardedIsPartner"] is False
    # (a) the discarded sweep is NOT an agreement partner. Sweep 1 (100) and sweep 2 (100) would have agreed under the old pair rule and ended the run
    # at sweep 2; now the first window judged is sweeps 2-4 (100, 130, 100: spread 30 %), and the run goes on until three MEASURED sweeps agree.
    series = iter([_sweep(v=100), _sweep(v=100), _sweep(v=130), _sweep(v=100), _sweep(v=101), _sweep(v=100)])
    called = []
    got = collect_sweeps(lambda: (called.append(1), next(series))[1])
    assert len(called) == 6 and got["sweeps"]["count"] == 6 and got["sweeps"]["agreed"] is True, got["sweeps"]
    assert all(1 not in e["sweeps"] for e in got["sweeps"]["log"]), got["sweeps"]["log"]              # sweep 1 is in no window
    assert [e["sweeps"] for e in got["sweeps"]["log"]] == [[2, 3, 4], [3, 4, 5], [4, 5, 6]] and [e["agreed"] for e in got["sweeps"]["log"]] == [False, False, True]
    assert got["views"]["v"]["ttfbMsMedian"] == 100.0 and got["views"]["v"]["sweepMedians"] == [100.0, 101.0, 100.0]
    # (a2) a wildly different discarded sweep changes nothing; the record is the MEDIAN of the three agreeing measured sweeps (and one real sweep)
    series = iter([_sweep(v=999), _sweep(v=100), _sweep(v=104), _sweep(v=102)])
    got = collect_sweeps(lambda: next(series))
    assert got["sweeps"]["count"] == 4 and got["sweeps"]["agreed"] is True and got["views"]["v"]["ttfbMsMedian"] == 102.0, got
    assert got["views"]["v"]["sweepMedians"] == [100.0, 104.0, 102.0] and got["views"]["v"]["noise"] == round(4 / 102, 4)
    # (a3) per view: each view's record is its own middle sweep; one disagreeing view keeps the window from agreeing
    series = iter([_sweep(a=10, b=20), _sweep(a=10, b=20), _sweep(a=11, b=40), _sweep(a=10, b=20), _sweep(a=10, b=21), _sweep(a=10, b=20)])
    got = collect_sweeps(lambda: next(series))
    assert got["sweeps"]["count"] == 6 and got["views"]["a"]["ttfbMsMedian"] == 10.0 and got["views"]["b"]["ttfbMsMedian"] == 20.0, got
    # (a4) no three measured sweeps agree: all sweeps are used, the record is the last window's middle, and "agreed" says so
    series = iter([_sweep(v=100)] + [_sweep(v=100 if i % 2 else 150) for i in range(SWEEPS["maxSweeps"])])
    got = collect_sweeps(lambda: next(series))
    assert got["sweeps"]["count"] == SWEEPS["maxSweeps"] and got["sweeps"]["agreed"] is False and len(got["sweeps"]["log"]) == 4, got["sweeps"]
    # (a5) about 7 %: a 5.8 % spread agrees, a 7.7 % spread does not
    assert sweeps_agree([_sweep(v=100), _sweep(v=106), _sweep(v=103)]) == (True, 0.058)
    assert sweeps_agree([_sweep(v=100), _sweep(v=108), _sweep(v=104)])[0] is False
    # (b) the noise band: inside it the verdict is inconclusive, outside it fail / pass; the deterministic checks ignore it
    assert ttfb_verdict(0.14, 0.15, 0.0) == "pass" and ttfb_verdict(0.16, 0.15, 0.0) == "fail" and ttfb_verdict(0.25, 0.25, 0.0) == "pass"
    base = {"v": {"ttfbMsMedian": 100.0, "htmlBytesMedian": 1000, "noise": 0.04}}

    def cur(ms, noise=0.02, html=1000):
        return {"v": {"ttfbMsMedian": ms, "htmlBytesMedian": html, "noise": noise}}

    inside = evaluate("overhead", cur(114.0), base)          # +14 %: the 15 % limit lies inside the band 14 % +- 4 %
    assert inside["problems"] == [] and len(inside["inconclusive"]) == 1 and "noise band" in inside["inconclusive"][0], inside
    assert evaluate("overhead", cur(116.0), base)["problems"] == [] and len(evaluate("overhead", cur(116.0), base)["inconclusive"]) == 1   # beyond the limit, inside the band
    clear_fail = evaluate("overhead", cur(120.0), base)      # +20 % > 15 % + 4 %
    assert len(clear_fail["problems"]) == 1 and clear_fail["timingProblems"] == clear_fail["problems"] and clear_fail["inconclusive"] == []
    clear_pass = evaluate("overhead", cur(110.0), base)      # +10 % <= 15 % - 4 %
    assert clear_pass["problems"] == [] and clear_pass["inconclusive"] == []
    assert evaluate("overhead", cur(114.0, noise=0.0), {"v": dict(base["v"], noise=0.0)})["inconclusive"] == []             # no band: the plain rule
    html = evaluate("overhead", cur(100.0, noise=0.5, html=1101), base)            # a wide band does not soften the size check
    assert len(html["problems"]) == 1 and html["timingProblems"] == [] and "HTML size" in html["problems"][0], html
    na = {"v": {"anchors": 0, "na": "x"}}                  # the annotated phase (limit 25 %) uses the same band
    assert len(evaluate("annotated", cur(124.0), base, na)["inconclusive"]) == 1 and evaluate("annotated", cur(120.0), base, na)["inconclusive"] == []
    assert len(evaluate("annotated", cur(130.0), base, na)["timingProblems"]) == 1
    # (b2) the run-level judgement: hard failures win, a machine-state reason makes the timings inconclusive, strict never passes an inconclusive run
    assert judge([], [], [], []) == ("pass", [])
    assert judge([], [], [], ["band"]) == ("inconclusive", [])
    assert judge([], ["ttfb"], [], ["band"]) == ("fail", ["ttfb"])
    assert judge([], ["ttfb"], ["cal"], []) == ("inconclusive", []) and judge([], [], ["cal"], []) == ("inconclusive", [])
    assert judge(["html"], ["ttfb"], ["cal"], [])[0] == "fail" and judge(["html"], [], [], [])[1] == ["html"]
    assert judge([], [], ["cal"], [], strict=True)[0] == "fail" and judge([], [], [], ["band"], strict=True)[0] == "fail"
    assert judge([], [], [], [], strict=True, not_evaluated=["a sub-check"])[0] == "fail"       # I3: perf_strict never passes with a sub-check not evaluated
    assert judge([], [], [], [], strict=True)[0] == "pass" and judge([], [], [], [], strict=False, not_evaluated=["a sub-check"])[0] == "pass"
    # SH-01: the page-level query count has its xUnit test now (ShiftsPageAnnotationQueryCountTests); the entry that stood in for it is gone, and the
    # test that replaced it must exist in this checkout - without it the entry would have to come back
    import inspect
    assert "abs_res, not_evaluated = {}, []" in inspect.getsource(run) and "PAGE_QUERIES_NOT_EVALUATED" not in inspect.getsource(run)
    page_test = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "ShiftManager.Tests", "UnitTests", "Pages", "ShiftsPageAnnotationQueryCountTests.cs")
    assert os.path.exists(page_test), "the page-level '2 annotation queries per render' test is missing: " + os.path.normpath(page_test)
    # (c) the CPU calibration, both directions, in-run drift, and a baseline without one
    rec = {"before": 58.0, "after": 58.6}
    assert calibration_reasons(rec, 58.5, 59.0) == [] and calibration_reasons(rec, 69.0, 69.0) == [] and calibration_reasons(rec, 47.0, 47.0) == []   # 19 % either way
    slow = calibration_reasons(rec, 70.5, 71.0)            # 21.6 % / 22.4 % slower
    assert len(slow) == 2 and all("slower" in r for r in slow), slow
    fast = calibration_reasons(rec, 45.0, 45.5)            # 22.4 % / 21.6 % faster
    assert len(fast) == 2 and all("faster" in r for r in fast), fast
    assert any("changed during the run" in r for r in calibration_reasons(rec, 57.0, 70.0))
    assert len(calibration_reasons(None, 58.0, 58.0)) == 1 and "no CPU calibration" in calibration_reasons(None, 58.0, 58.0)[0]
    # (d) a baseline recorded with the old procedure (the discarded sweep as a partner, 20 %) is refused, and says which revision it was
    assert procedure_revision(PROCEDURE_REVISION_1) == 1 and procedure_revision(PROCEDURE) == PROCEDURE_REVISION == 2 and PROCEDURE_REVISION_1 != PROCEDURE
    bm = {"kind": "perf", "snapshotSha256": "s", "procedure": PROCEDURE}
    ident = {"profile": "dense", "seeds": [1]}
    bs = {"dataFile": {"identity": ident}}
    check_comparable(bm, dict(bm), bs, dict(ident), "overhead")
    try:
        check_comparable(dict(bm, procedure=PROCEDURE_REVISION_1), dict(bm), bs, dict(ident), "overhead")
    except AssertionError as ex:
        assert "revision 1" in str(ex) and "revision 2" in str(ex) and "re-record" in str(ex), str(ex)
    else:
        raise AssertionError("a baseline recorded with the old procedure must be refused")
    # (e) the runner state exists
    assert common.Inconclusive("x", {"a": 1}).result == {"a": 1} and issubclass(common.Inconclusive, Exception) and not issubclass(common.Inconclusive, AssertionError)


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


API_LIMIT_MAX_WAIT_SEC = 120


def _timed_get_with_retry_after(cookie, path, host="127.0.0.1", port=common.ISOLATED_PORT):
    """-> (status, body bytes, ttfb ms, Retry-After seconds or None): ``timed_get`` that also hands back the ``Retry-After`` header of a 429."""
    conn = http.client.HTTPConnection(host, port, timeout=60)
    try:
        t0 = time.perf_counter()
        conn.request("GET", path, headers={"Cookie": cookie, "Accept": "text/html,application/json", "X-Requested-With": "XMLHttpRequest"})
        resp = conn.getresponse()
        ttfb = (time.perf_counter() - t0) * 1000
        body = resp.read()
        retry = resp.getheader("Retry-After")
        return resp.status, len(body), ttfb, (float(retry) if retry and retry.replace(".", "", 1).isdigit() else None)
    finally:
        conn.close()


def timed_get_limited(cookie, path, host="127.0.0.1", port=common.ISOLATED_PORT, raw=None, sleep=time.sleep):
    """-> (status, body bytes, ttfb ms) for an ``/Api/Calendar/*`` endpoint (``GET Annotations/Range`` / ``CellFragment``). The UI limiter
    (``RateLimitingMiddleware``) gives ALL ``/Api/Calendar/*`` requests of one user ONE bucket of 60 tokens a minute, refilled one a second, and answers
    429 with ``Retry-After`` before the handler runs. ``measure`` sends 50+ requests (settle, 5 warm-ups, 30 samples) in a burst, so the first live run of
    the Range measurement (P0-06c B, build 7d9e043 / 0ca5f0f) died on HTTP 429 after the nine minutes of page sweeps and lost them. A 429 is not a
    sample: wait for the server's own ``Retry-After`` (a bounded condition wait on the server's state, at most ``API_LIMIT_MAX_WAIT_SEC`` per request) and
    ask again; the timing returned is that of the request the handler served. ``raw`` / ``sleep`` are injectable for the offline self-test."""
    raw = raw or _timed_get_with_retry_after
    waited = 0.0
    while True:
        status, n, ttfb, retry = raw(cookie, path, host, port)
        if status != 429:
            return status, n, ttfb
        wait = min(max(retry if retry is not None else 1.0, 1.0), 10.0)
        waited += wait
        assert waited <= API_LIMIT_MAX_WAIT_SEC, f"GET {path} stayed rate limited (HTTP 429) for {waited:g} s"
        sleep(wait)


def sweep_spreads(sweeps):
    """Pure: ``sweeps`` is a list of ``{view: summary}`` (measured sweeps) -> ``{view: (max - min) / median}`` of the sweeps' median TTFBs."""
    out = {}
    for view in sweeps[0]:
        medians = [s[view]["ttfbMsMedian"] for s in sweeps]
        out[view] = (max(medians) - min(medians)) / statistics.median(medians)
    return out


def sweeps_agree(sweeps, tolerance=SWEEPS["tolerance"]):
    """Pure: do these measured sweeps (the window of ``SWEEPS['measured']``) agree? -> ``(agree, worst spread of any view's median TTFB)``."""
    worst = max(sweep_spreads(sweeps).values())
    return worst <= tolerance, round(worst, 3)


def middle_sweep(sweeps):
    """Pure: the record of an agreeing window of sweeps. Per view the summary of the sweep whose median TTFB is the MIDDLE one (for three sweeps the
    median of the three, with its samples, p95 and sizes from that one real sweep), plus ``sweepMedians`` (in sweep order) and ``noise`` (their spread)."""
    spreads = sweep_spreads(sweeps)
    out = {}
    for view in sweeps[0]:
        ranked = sorted(sweeps, key=lambda s: s[view]["ttfbMsMedian"])
        out[view] = dict(ranked[(len(ranked) - 1) // 2][view], sweepMedians=[s[view]["ttfbMsMedian"] for s in sweeps], noise=round(spreads[view], 4))
    return out


def collect_sweeps(run_sweep, cfg=SWEEPS):
    """The sweep procedure (module doc) with the sweep itself injected: ``run_sweep() -> {view: summary}`` is called for sweep 1 (discarded, warms the
    instance, never compared with any later sweep), then for measured sweeps until the last ``cfg['measured']`` of them agree (at most ``cfg['maxSweeps']``
    sweeps in all). -> ``{"views": record of the last window (``middle_sweep``), "sweeps": {"count", "agreed", "measured", "log"}}``; ``log`` has one entry
    per window judged: the sweep numbers in it (1 = the discarded one), the worst spread, whether it agreed."""
    need = cfg["measured"]
    assert cfg["maxSweeps"] >= 1 + need, "SWEEPS: maxSweeps must leave room for the discarded sweep and the measured ones"
    run_sweep()
    measured, log, agreed = [], [], False
    while len(measured) + 1 < cfg["maxSweeps"]:
        measured.append(run_sweep())
        if len(measured) >= need:
            ok, worst = sweeps_agree(measured[-need:], cfg["tolerance"])
            last = len(measured) + 1
            log.append({"sweeps": list(range(last - need + 1, last + 1)), "worstSpread": worst, "agreed": ok})
            if ok:
                agreed = True
                break
    return {"views": middle_sweep(measured[-need:]), "sweeps": {"count": len(measured) + 1, "agreed": agreed, "measured": need, "log": log}}


def settle_rounds(round_medians, cfg=SETTLE):
    """Pure: the 1-based round count at which ``cfg['agreements']`` agreements in a row have happened (an agreement = a round within ``cfg['tolerance']``
    of the round BEFORE it, so two agreements = three rounds in a row), or ``None`` when that never happens."""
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


def measure(cookie, path, getter=None):
    """5 warm-ups + 30 timed requests after the settle. ``getter`` (default ``timed_get``) is ``timed_get_limited`` for the rate-limited ``/Api/Calendar/*``."""
    getter = getter or timed_get
    state = settle(cookie, path, getter=getter)
    for _ in range(WARMUPS):
        st, _n, _t = getter(cookie, path)
        assert st == 200, f"warm-up GET {path} -> HTTP {st}"
    sizes, times = [], []
    for _ in range(SAMPLES):
        st, n, t = getter(cookie, path)
        assert st == 200, f"GET {path} -> HTTP {st}"
        sizes.append(n)
        times.append(t)
    return dict(summarize(sizes, times), settle=state)


def fetch_surface(cookie, path, host="127.0.0.1", port=common.ISOLATED_PORT):
    """One untimed GET of a view -> ``annotation_surface`` of its HTML."""
    conn = http.client.HTTPConnection(host, port, timeout=60)
    try:
        conn.request("GET", path, headers={"Cookie": cookie, "Accept": "text/html", "X-Requested-With": "XMLHttpRequest"})
        resp = conn.getresponse()
        body = resp.read()
        assert resp.status == 200, f"GET {path} -> HTTP {resp.status}"
        return annotation_surface(body.decode("utf-8", "replace"))
    finally:
        conn.close()


def head_m0_views(record, build_sha, switch):
    """Pure. The views of a ``perf_measured`` record usable as "this build on the M0 data" -> ``{view: summary}``; ``ConfigError`` when the record is
    not a measurement of the SAME build, of the overhead phase (M0 data), with the same switch state."""
    meta, data = (record or {}).get("meta") or {}, (record or {}).get("data") or {}
    if meta.get("kind") != "perf" or not isinstance(data.get("views"), dict):
        raise common.ConfigError("perf_head_m0: not a perf_measured record (kind 'perf' with data.views)")
    if not build_sha or meta.get("build") != build_sha:
        raise common.ConfigError(f"perf_head_m0: recorded on build {str(meta.get('build'))[:10]}, this instance is build {str(build_sha)[:10]} - "
                                 "markup per anchor is head-M1 minus head-M0 of the SAME build")
    if data.get("phase") != "overhead":
        raise common.ConfigError(f"perf_head_m0: the record is the '{data.get('phase')}' phase; it must be this build on the M0 data (phase 'overhead')")
    if data.get("switch") != switch:
        raise common.ConfigError(f"perf_head_m0: the record was measured with the switch {data.get('switch')}, this run has it {switch}")
    return data["views"]


def load_head_m0(arg, build_sha, switch):
    return head_m0_views(baselines.load_json(common.resolve_out_path(arg)), build_sha, switch) if arg else None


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


def assert_record_lane(record_arg):
    """HX-04 fix round 1 (F1): the committed ``baseline/perf_e02fd55.json`` has ONE canonical writer, lane 1 (the same rule ``capture_baselines`` applies to
    the other committed baselines). Refuses - before anything is measured - a ``perf_record`` that would write that file from any other lane: ``default``,
    or an explicit path that resolves to it. A session baseline in another file (``--arg perf_record=<a file under %TEMP%>``) stays possible on any lane."""
    if not record_arg or common.LANE == 1:
        return
    dest = PERF_FILE if record_arg == "default" else common.resolve_out_path(record_arg)
    if os.path.normcase(os.path.abspath(dest)) == os.path.normcase(os.path.abspath(PERF_FILE)):
        raise common.ConfigError(
            f"refusing to record the committed performance baseline from lane {common.LANE} (--arg perf_record={record_arg}): "
            f"baseline/perf_{baselines.GOLDEN_BUILD}.json has one canonical writer, lane 1, and two lanes must not write the same committed file. "
            f"From lane {common.LANE} record a session baseline with --arg perf_record=<a file under %TEMP%>.")


def run(ctx):
    # HX-04: a performance run needs the machine quiet - refuse before anything is measured when the OTHER lane's instance is listening
    common.require_other_lane_idle("the performance test (test_bv08_perf)")
    _selftest()
    args = ctx.args
    use_manifest = args.get("perf_window") == "manifest"
    record_arg, base_arg = args.get("perf_record"), args.get("perf_baseline")
    head_m0_arg = args.get("perf_head_m0")      # SH-01: a perf_measured record of THIS build on the M0 data, for markup per anchor = head-M1 minus head-M0
    if head_m0_arg and not base_arg:
        raise common.ConfigError("perf_head_m0 belongs to a comparison (perf_baseline) of the annotated phase")
    strict = args.get("perf_strict") == "1"
    if (record_arg or base_arg) and not use_manifest:
        raise common.ConfigError("perf_record / perf_baseline need --arg perf_window=manifest: a baseline is tied to the generated data it was measured on")
    if record_arg and base_arg:
        raise common.ConfigError("perf_record and perf_baseline are two different runs")
    assert_record_lane(record_arg)          # HX-04 fix round 1 (F1): the committed baseline is written from lane 1 only - refused here, before anything is measured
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
    view_paths = views(ids, window.d(0))
    # sweep 1 warms the instance and is discarded (no agreement partner); the record is the middle of the last three agreeing measured sweeps
    measured = collect_sweeps(lambda: {f"{PERSONA}/{name}": measure(cookie, path) for name, path in view_paths.items()})
    out["views"], out["sweeps"] = measured["views"], measured["sweeps"]
    # SH-01: what each page says about its annotation surface (one more GET per view, untimed, after the sweeps: no timing sample is touched)
    for name, path in view_paths.items():
        out["views"][f"{PERSONA}/{name}"]["annotationSurface"] = fetch_surface(cookie, path)
    sweeps_agreed = out["sweeps"]["agreed"]
    unsettled = [k for k, v in out["views"].items() if not v["settle"]["settled"]]
    load_after = host_load()
    cal_after = cpu_calibration()
    out["host"] = {"quietBefore": quiet, "waitedSec": waited, "before": load_before, "after": load_after, "calibrationMs": {"before": cal_before, "after": cal_after}}

    # annotation endpoints: absolute budgets when they exist
    scope = f"shifts:{ids.mol}:{ids.jt}"
    # the page-level "2 annotation queries per grid render" is asserted in xUnit since SH-01 (ShiftsPageAnnotationQueryCountTests, next to the service-level
    # AnnotationQueryBudgetTests); the entry that stood in for it until then is gone (the self-test checks that the xUnit test exists)
    abs_res, not_evaluated = {}, []
    rng = f"/Api/Calendar/Annotations/Range?scope={scope}&from={window.d(0)}&to={window.d(13)}"
    abs_errors = []        # an endpoint measurement that could not be taken is a FAILURE, never a pass - but it must not throw the page sweeps away
    probe, _n, _t = timed_get_limited(cookie, rng)
    if probe == 404:
        abs_res["range"] = "not evaluated: GET Annotations/Range answers 404 on this build / switch state"
        not_evaluated.append("GET Annotations/Range p95 (endpoint answers 404)")
    else:
        try:
            r = measure(cookie, rng, getter=timed_get_limited)
            abs_res["range"] = {"ttfbMsP95": r["ttfbMsP95"], "bytesMedian": r["htmlBytesMedian"], "limit": ABS["range_p95_ms"]}
        except AssertionError as ex:
            abs_res["range"] = {"error": str(ex)}
            abs_errors.append(f"GET Annotations/Range could not be measured: {ex}")
    frag = f"/Api/Calendar/Annotations/CellFragment?scope={scope}&kind=person&date={window.d(1)}&target={ids.subject}"
    probe, _n, _t = timed_get_limited(cookie, frag)
    if probe == 404:
        abs_res["cellFragment"] = "not evaluated: GET Annotations/CellFragment answers 404 on this build (UI-02 adds it)"
        not_evaluated.append("GET Annotations/CellFragment p95 and size (endpoint answers 404)")
    else:
        try:
            f = measure(cookie, frag, getter=timed_get_limited)
            abs_res["cellFragment"] = {"ttfbMsP95": f["ttfbMsP95"], "bytesMedian": f["htmlBytesMedian"], "limits": {"ms": ABS["fragment_p95_ms"], "bytes": ABS["fragment_bytes"]}}
        except AssertionError as ex:
            abs_res["cellFragment"] = {"error": str(ex)}
            abs_errors.append(f"GET Annotations/CellFragment could not be measured: {ex}")
    abs_res["annotationQueriesPerRender"] = ("asserted server-side in xUnit, not measurable from outside: AnnotationQueryBudgetTests (the service: 2 commands on every "
                                             "calendar kind and level, independent of the data volume) and ShiftsPageAnnotationQueryCountTests (one render of the Shifts page: 2)")
    out["absolute"] = abs_res

    meta_extra = {"procedure": PROCEDURE, "switch": switch}
    if use_manifest:
        src = ctx.cfg.raw.get("sourceDb")
        out["dataFile"] = {"role": dataset, "file": os.path.basename(src) if src else None, "sha256": ctx.cfg.source_sha256,
                           "bytes": os.path.getsize(src) if src and os.path.exists(src) else None, "migration": db.latest_migration(), "identity": identity}
        meta_extra.update({"snapshotSha256": identity["snapshotSha256"], "freshCopy": True})        # the FROZEN snapshot, not the hash of the data file
    ctx.save("perf_measured", baselines.make_baseline("perf", out, window, baselines.NormCtx.for_run(window.start, cfg=ctx.cfg), meta_extra))

    # hard = failures that do not depend on the machine's speed; timing = failures that do; machine_state = why the timings cannot be compared with the
    # recording (comparison only); inconclusive = TTFB growths inside the measured noise band. ``judge`` turns them into pass / fail / inconclusive.
    hard, timing, machine_state, inconclusive = [], [], [], []
    hard += abs_errors
    for key, v in out["views"].items():
        assert len(v["htmlBytesSamples"]) == SAMPLES and len(v["ttfbMsSamples"]) == SAMPLES, f"{key}: expected {SAMPLES} samples"
        if v["ttfbMsP95"] > SANITY_CEILING_MS:
            hard.append(f"{key}: p95 TTFB {v['ttfbMsP95']} ms exceeds the {SANITY_CEILING_MS} ms sanity ceiling")
    r = abs_res.get("range")
    if isinstance(r, dict) and "ttfbMsP95" in r and r["ttfbMsP95"] > ABS["range_p95_ms"]:
        timing.append(f"GET Range p95 {r['ttfbMsP95']} ms > {ABS['range_p95_ms']} ms")
    f = abs_res.get("cellFragment")
    if isinstance(f, dict) and "ttfbMsP95" in f:
        if f["ttfbMsP95"] > ABS["fragment_p95_ms"]:
            timing.append(f"GET CellFragment p95 {f['ttfbMsP95']} ms > {ABS['fragment_p95_ms']} ms")
        if f["bytesMedian"] > ABS["fragment_bytes"]:
            hard.append(f"GET CellFragment {f['bytesMedian']} bytes > {ABS['fragment_bytes']} bytes")

    verdict, result = "no comparison baseline given (measured only)", {}
    caveats = [f"{k}: did not reach a steady state in {SETTLE['maxRounds']} settle rounds (a busy machine?); its numbers are less reliable" for k in unsettled]
    if not base_arg and calibration_deviation(cal_before, cal_after) > CALIBRATION_TOLERANCE:        # a comparison judges this in calibration_reasons
        caveats.append(f"the machine's speed changed during the run (CPU calibration {cal_before} ms before, {cal_after} ms after)")
    cal_max = args.get("perf_calibration_max_ms")
    if record_arg and cal_max and max(cal_before, cal_after) > float(cal_max):
        caveats.append(f"the machine is slower than its fast state (CPU calibration {cal_before} / {cal_after} ms, perf_calibration_max_ms={cal_max})")
    if not sweeps_agreed:
        caveats.append(f"the last {SWEEPS['measured']} measured sweeps never agreed within {SWEEPS['tolerance']:.0%} in {out['sweeps']['count']} sweeps (the timings moved during the run: "
                       "another job on the machine?); the record is the middle of the last three and its noise band is that wide")
    if not quiet:
        caveats.append(f"the machine was busy when the measurement started (processes {load_before['busyProcesses']}, CPU {load_before['cpuMeanPct']} %)")
    if not is_quiet(load_after):
        caveats.append(f"the machine was busy when the measurement ended (processes {load_after['busyProcesses']}, CPU {load_after['cpuMeanPct']} %)")
    if record_arg or base_arg:
        assert_unmodified_copy(ctx.cfg, "after the measurement")
    if record_arg:
        problems = hard + timing + caveats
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
        machine_state += calibration_reasons((base_set.get("host") or {}).get("calibrationMs"), cal_before, cal_after)
        result = evaluate(phase, out["views"], base_set["views"], inputs, load_head_m0(head_m0_arg, ctx.cfg.build_sha, switch) if phase == "annotated" else None)
        hard += [p for p in result["problems"] if p not in result["timingProblems"]]
        timing += result["timingProblems"]
        inconclusive += result["inconclusive"]
        not_evaluated += result["notEvaluated"]
        if base_set["dataFile"].get("sha256") == out["dataFile"]["sha256"]:
            data_note = "the very file the baseline was recorded on"
        else:
            data_note = "regenerated data with the same identity"
        verdict = f"compared with {os.path.basename(path)} ({phase}; baseline build {str(base['meta'].get('build'))[:10]}, this build {str(ctx.cfg.build_sha)[:10]}, switch {switch}; {data_note})"
        out["comparison"] = {"inputs": inputs, **result}
        ctx.save("perf_comparison", out["comparison"])
    outcome, failures = judge(hard, timing, machine_state, inconclusive, strict=strict, not_evaluated=not_evaluated, caveats=caveats)
    summary = {"phase": phase, "outcome": outcome, "verdict": verdict, "switch": switch, "settleRounds": {k: v["settle"]["rounds"] for k, v in out["views"].items()},
               "caveats": caveats, "machineState": machine_state, "inconclusive": inconclusive, "host": out["host"], "sweeps": out["sweeps"],
               "views": {k: {"htmlBytesMedian": v["htmlBytesMedian"], "ttfbMsMedian": v["ttfbMsMedian"], "ttfbMsP95": v["ttfbMsP95"], "noise": v["noise"]} for k, v in out["views"].items()},
               "absolute": abs_res, "markupPerAnchor": result.get("markupPerAnchor"), "notEvaluated": not_evaluated}
    if outcome == "fail":
        raise AssertionError("performance budget: " + "; ".join(failures) + (f" [caveats: {'; '.join(caveats)}]" if caveats else "")
                             + (f" [timings not comparable with the recording: {'; '.join(machine_state)}]" if machine_state else ""))
    if outcome == "inconclusive":
        # neither a pass nor a failure: either the machine's state differs from the recording's (the timings, whatever they say, prove nothing) or a growth
        # lies inside the measured noise band. run_e2e.py records status "inconclusive" (exit 4); re-run on a quiet machine or re-record a session baseline.
        reasons = machine_state + inconclusive
        raise common.Inconclusive("INCONCLUSIVE, not a pass: " + "; ".join(reasons)
                                  + (f" [the timings would have failed: {'; '.join(timing)}]" if timing else ""), summary)
    return summary


if __name__ == "__main__":      # offline: no instance, no browser, no database - ``python test_bv08_perf.py --selftest``
    import sys
    if sys.argv[1:] == ["--selftest"]:
        _selftest()
        print("test_bv08_perf self-test: OK")
        sys.exit(0)
    print("usage: python test_bv08_perf.py --selftest   (the test itself runs through run_e2e.py --tag perf)")
    sys.exit(3)
