"""Paired, interleaved performance experiment: is a TTFB difference between e02fd55 and a head build the annotation switch, or always-on work?

P0-06c fix round 1 (review finding I2). The committed ``test_bv08_perf`` compares ONE head instance with ONE recorded baseline, so a difference such as
On-Call +33..50 % can say that the head is slower, but not why, and machine state moves the same build by up to 2.4x. This script is the paired
protocol that can say why: in ONE quiet window, with the CPU calibration of every instance, it starts FRESH instances (fresh copy of the data file,
restart) of the arms below in the order A-B-C-A-B-C-... and takes the same measurement from each (``test_bv08_perf`` helpers: settle, 5 warm-ups,
30 samples, one discarded sweep, the middle of the last three agreeing measured sweeps).

    A  e02fd55 (the baseline's build; predates the flag, ignores the annotation tables)
    B  head, FF_CALENDAR_ANNOTATIONS OFF
    C  head, FF_CALENDAR_ANNOTATIONS ON
    X  optional: a named commit  (--commit <sha>)  \\ both with the flag as stored in the data file (OFF); the pair says whether
    P  optional: that commit's parent                / the commit itself adds always-on time

on BOTH data files (M1 = annotated, M0 = overhead: ``--m1`` / ``--m0``), at least 3 instances per arm and data file (``--rounds``, default 3).
B ~ C >> A means "always-on work, the switch is not the cause"; C >> B means "the switch costs time"; A ~ B ~ C means "no difference beyond the
measured noise". The noise is the spread ``(max - min) / median`` of an arm's instance medians; an instance with a busy machine, disagreeing sweeps or a
CPU calibration more than 20 % off the window's median is listed and EXCLUDED, and an arm with fewer than 3 clean instances makes its row INCONCLUSIVE.

Per-request SQL command count (cross-check that does not depend on the machine's speed), WITHOUT any change to the app: the app logs through Serilog
(console sink -> ``instance.out.log``) with the correlation id in every line, honours an incoming ``X-Correlation-Id`` request header, and EF Core
logs every ``Executed DbCommand`` at Information under ``Microsoft.EntityFrameworkCore.Database.Command`` (``appsettings`` keeps it at Warning). A SEPARATE
set of fresh instances (logging every command slows the app: never time those) is started with the configuration override
``Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command=Information`` (an environment variable, inherited by the instance);
each GET carries its own ``X-Correlation-Id`` and the commands logged under that id are counted (``tagged``; commands logged in the same window without
the id are reported as ``untagged``). Two untimed warm-up requests per view come first (one-time caches), then 3 counted ones; a count that differs
between them is reported as unstable. If no ``Executed DbCommand`` line carries the id the cross-check says UNAVAILABLE (the override did not take
effect) instead of reporting 0. ``--no-sql-count`` skips this phase.

Every figure in the output names the data file it was measured on (label, role, file name, sha256 prefix).

Needs: ``SM_TEST_PWD`` (logins, ``set_switch.py``); the data files and ``dense_manifest.json`` (in the lane's DB folder: lane 1 ``%TEMP%\\sm-notes-db``, lane 2
``%TEMP%\\sm-notes-db-l2``) of ``fixtures/make_dense_data.py`` (README, "Performance baseline"); NOTHING listening on THIS lane's port (lane 1 127.0.0.1:5199,
lane 2 127.0.0.1:5198: each instance start replaces the lane's previous isolated instance, so this refuses to run while another job holds the lane) and the OTHER
lane's instance idle (HX-04: refused at the start and before every instance, like ``test_bv08_perf``: a timing experiment needs the machine quiet); a quiet machine.
Cost: one ``run_isolated.ps1 -Build`` per instance (publish + start-up, about 3-4 minutes each): the default plan
(3 arms x 2 data files x 3 rounds = 18 timed instances + 6 for the SQL counts) takes roughly 1.5 hours. Run it once, in a quiet window, and keep the output.

    python tests\\e2e\\notes-excel\\perf_paired.py --m1 <dense_M1.db> --m0 <dense_M0.db> [--head <sha>] [--commit <sha>] [--rounds 3]
                                                 [--views oncall,shifts_byshift] [--no-sql-count] [--quiet-wait 600] [--dry-run]
    python tests\\e2e\\notes-excel\\perf_paired.py --selftest        # offline: the pure logic only (no instance, no browser)

Lane (HX-04): there is no ``--lane`` option; the script runs on the lane of the environment variable ``SM_LANE`` and no value means lane 1. Set it in the SAME command
line (``$env:SM_LANE='2'; python ...\\perf_paired.py ...``): an environment variable of an earlier command does not survive in an agent's shell. Everything the script starts
gets the lane explicitly: ``run_isolated.ps1 -Lane N`` and ``stop_isolated.ps1 -Lane N`` (never the bare script, which acts on lane 1) and ``SM_LANE=N`` in the child
environment (``set_switch.py``). The data files must not lie in the other lane's dense-data folder (``%TEMP%\\sm-notes-dense`` / ``sm-notes-dense-l2``).

A failed start of a COUNTED instance prints only the exit code of ``run_isolated.ps1``, never log lines: those instances run in Development with EF command logging, so
``instance.out.log`` holds parameter VALUES (review of P0-06c fix round 1, M3).

Exit codes: 0 every row conclusive, 4 at least one row inconclusive, 1 a measurement failed (also: the other lane started an instance while the experiment ran;
the partial evidence is saved), 3 configuration problem (also: the other lane is busy at the start). The evidence is
``<SM_EVID>/<run id>/perf_paired_*.json`` (progress after every instance, then the result).
"""
import argparse
import collections
import datetime
import hashlib
import http.client
import json
import os
import statistics
import subprocess
import sys
import time
import uuid

import baselines
import common
import scn
import test_bv08_perf as perf
import ui

Arm = collections.namedtuple("Arm", "key label sha switch")      # switch: n/a (no flag), off, on, asis (leave the data file's state)

MIN_ROUNDS = 3
DEFAULT_VIEWS = ("oncall", "shifts_byshift")
START_TIMEOUT_SEC = 1800
SQL_WARMUP, SQL_REQUESTS = 2, 3
SQL_LOG_ENV = {"Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command": "Information"}
SQL_MARKER = "Microsoft.EntityFrameworkCore.Database.Command: Executed DbCommand"
PS = ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File"]
RUN_ISOLATED = os.path.join(common.HARNESS_DIR, "run_isolated.ps1")
STOP_ISOLATED = os.path.join(common.HARNESS_DIR, "stop_isolated.ps1")
SET_SWITCH = os.path.join(common.HARNESS_DIR, "set_switch.py")


# ----------------------------------------------------------------------------------------------------------------------------------
# pure logic (offline self-test)
# ----------------------------------------------------------------------------------------------------------------------------------
def build_arms(head_sha, commits=()):
    """A, B, C, then for every named commit its X (the commit) and P (its parent). ``commits`` = ``[(sha, parent_sha)]``."""
    arms = [Arm("A", "e02fd55", baselines.GOLDEN_BASE, "n/a"), Arm("B", "head, switch OFF", head_sha, "off"), Arm("C", "head, switch ON", head_sha, "on")]
    for i, (sha, parent) in enumerate(commits, 1):
        arms += [Arm(f"X{i}", f"{sha[:7]} (named commit)", sha, "asis"), Arm(f"P{i}", f"{sha[:7]}^ (its parent)", parent, "asis")]
    return arms


def timing_plan(arms, datasets, rounds):
    """Interleaved: round 1 = every arm once per data file in arm order (A-B-C-...), then round 2, ... -> ``[(round, arm, dataset)]``."""
    return [(r, arm, ds) for r in range(1, rounds + 1) for arm in arms for ds in datasets]


def describe_file(ds):
    return f"{ds['label']} ({ds['role']}; {ds['file']}; sha256 {ds['sha256'][:12]})"


def spread(values):
    """``(max - min) / median`` of a list (0 for fewer than two)."""
    return (max(values) - min(values)) / statistics.median(values) if len(values) > 1 else 0.0


def instance_flaws(rec):
    """Pure. Why one timed instance cannot be trusted (an empty list = clean)."""
    flaws = []
    if not rec["quietBefore"]:
        flaws.append(f"machine busy when it started ({rec['host']['before']['busyProcesses']}, CPU {rec['host']['before']['cpuMeanPct']} %)")
    if not perf.is_quiet(rec["host"]["after"]):
        flaws.append(f"machine busy when it ended ({rec['host']['after']['busyProcesses']}, CPU {rec['host']['after']['cpuMeanPct']} %)")
    if not rec["sweeps"]["agreed"]:
        flaws.append("the last three measured sweeps never agreed (timings moved during the instance)")
    cal = rec["calibrationMs"]
    if perf.calibration_deviation(cal["before"], cal["after"]) > perf.CALIBRATION_TOLERANCE:
        flaws.append(f"CPU speed changed during the instance ({cal['before']} -> {cal['after']} ms)")
    for view, v in rec["views"].items():
        if not v.get("settled", True):
            flaws.append(f"{view} never settled")
    return flaws


def mark_flaws(instances):
    """Sets ``rec['flaws']`` on every instance: its own flaws plus a CPU calibration more than 20 % off the median of the whole window."""
    cals = [c for rec in instances for c in (rec["calibrationMs"]["before"], rec["calibrationMs"]["after"])]
    ref = statistics.median(cals) if cals else None
    for rec in instances:
        rec["flaws"] = instance_flaws(rec)
        for label in ("before", "after"):
            if ref and perf.calibration_deviation(ref, rec["calibrationMs"][label]) > perf.CALIBRATION_TOLERANCE:
                rec["flaws"].append(f"CPU calibration {label} ({rec['calibrationMs'][label]} ms) is more than {perf.CALIBRATION_TOLERANCE:.0%} off the window's median ({ref} ms)")
    return ref


def arm_stats(instances, dataset, arm_key, view):
    """Clean instances only: ``{"n", "values" (each instance's median TTFB), "median", "spread"}``."""
    vals = [i["views"][view]["ttfbMsMedian"] for i in instances if i["dataset"] == dataset and i["arm"] == arm_key and not i["flaws"] and view in i["views"]]
    return {"n": len(vals), "values": vals, "median": statistics.median(vals) if vals else None, "spread": spread(vals)}


def classify_trio(a, b, c, min_n=MIN_ROUNDS):
    """Pure. ``a`` / ``b`` / ``c`` = ``arm_stats`` of e02fd55, head OFF, head ON -> ``(verdict, text)``; verdict one of ``switch``, ``always-on``, ``faster``,
    ``no-difference``, ``inconclusive``."""
    if min(a["n"], b["n"], c["n"]) < min_n:
        return "inconclusive", f"fewer than {min_n} clean instances in an arm (A {a['n']}, B {b['n']}, C {c['n']})"
    noise = max(a["spread"], b["spread"], c["spread"])
    off, on, sw = b["median"] / a["median"] - 1, c["median"] / a["median"] - 1, c["median"] / b["median"] - 1
    figures = (f"A {a['median']:.1f} ms, B {b['median']:.1f} ms ({off:+.1%} vs A), C {c['median']:.1f} ms ({on:+.1%} vs A), C vs B {sw:+.1%}; "
               f"noise {noise:.1%} (largest spread of an arm's instance medians)")
    if abs(sw) > noise:
        return "switch", f"ON differs from OFF beyond the noise: the annotation switch itself {'costs' if sw > 0 else 'saves'} time. {figures}"
    if off > noise:
        return "always-on", (f"head is slower than e02fd55 with the switch OFF and ON alike and ON = OFF inside the noise: the switch is not the cause, "
                             f"the work is always on. {figures}")
    if off < -noise:
        return "faster", f"head is faster than e02fd55 beyond the noise. {figures}"
    return "no-difference", f"no difference beyond the noise. {figures}"


def classify_pair(x, p, min_n=MIN_ROUNDS):
    """Pure. A named commit ``x`` against its parent ``p`` (both ``arm_stats``) -> ``(verdict, text)``: ``adds-time`` / ``saves-time`` / ``no-difference`` / ``inconclusive``."""
    if min(x["n"], p["n"]) < min_n:
        return "inconclusive", f"fewer than {min_n} clean instances (commit {x['n']}, parent {p['n']})"
    noise = max(x["spread"], p["spread"])
    d = x["median"] / p["median"] - 1
    figures = f"commit {x['median']:.1f} ms vs parent {p['median']:.1f} ms ({d:+.1%}); noise {noise:.1%}"
    if abs(d) <= noise:
        return "no-difference", f"the commit does not move the page beyond the noise. {figures}"
    return ("adds-time" if d > 0 else "saves-time"), f"the commit {'adds' if d > 0 else 'saves'} always-on time. {figures}"


def analyze(instances, arms, datasets, views, min_n=MIN_ROUNDS):
    """Pure. -> ``(rows, excluded, calibration median)``; one row per data file and view, each naming its data file."""
    ref = mark_flaws(instances)
    rows, extras = [], arms[3:]
    for ds in datasets:
        for view in views:
            stats = {arm.key: arm_stats(instances, ds["label"], arm.key, view) for arm in arms}
            verdict, text = classify_trio(stats["A"], stats["B"], stats["C"], min_n)
            row = {"dataFile": describe_file(ds), "dataset": ds["label"], "view": view, "verdict": verdict, "text": text,
                   "arms": {arm.key: dict(stats[arm.key], label=arm.label, build=arm.sha[:10], switch=arm.switch) for arm in arms}, "pairs": []}
            for i in range(0, len(extras), 2):
                pv, pt = classify_pair(stats[extras[i].key], stats[extras[i + 1].key], min_n)
                row["pairs"].append({"commit": extras[i].label, "parent": extras[i + 1].label, "verdict": pv, "text": pt})
            rows.append(row)
    excluded = [{"order": i["order"], "round": i["round"], "arm": i["arm"], "dataFile": i["dataFileText"], "flaws": i["flaws"]} for i in instances if i["flaws"]]
    return rows, excluded, ref


def count_commands(log_text, correlation_id=None):
    """Pure. ``Executed DbCommand`` lines in ``log_text``; with ``correlation_id`` only those whose line carries it (the id is a random token, so a plain
    substring test is enough whether the console template quotes it or not)."""
    return sum(1 for line in log_text.splitlines() if SQL_MARKER in line and (correlation_id is None or correlation_id in line))


def classify_counts(a, b, c):
    """Pure. ``a`` / ``b`` / ``c`` = ``{"tagged": [counts of the counted requests]}`` of e02fd55, head OFF, head ON -> ``(verdict, text)``."""
    arms = {"A": a, "B": b, "C": c}
    if all(sum(x["tagged"]) == 0 for x in arms.values()):
        return "unavailable", "no Executed DbCommand line carries the request's correlation id (the Serilog override did not take effect, or the build logs differently)"
    unstable = {k: v["tagged"] for k, v in arms.items() if len(set(v["tagged"])) != 1}
    if unstable:
        return "unstable", f"the count differs between identical requests {unstable}: not usable as a cross-check"
    na, nb, nc = a["tagged"][-1], b["tagged"][-1], c["tagged"][-1]
    figures = f"A {na}, B {nb}, C {nc} commands per request"
    if nb == na and nc == nb:
        return "same", f"the same number of SQL commands on all three arms. {figures}"
    return "differs", f"head sends {nb - na:+d} commands against e02fd55 with the switch OFF and {nc - nb:+d} more with it ON. {figures}"


# ----------------------------------------------------------------------------------------------------------------------------------
# instances
# ----------------------------------------------------------------------------------------------------------------------------------
def git_resolve(ref):
    out = subprocess.run(["git", "-C", common.WORKTREE_DIR, "rev-parse", "--verify", "--quiet", f"{ref}^{{commit}}"], capture_output=True, text=True)
    if out.returncode != 0 or not out.stdout.strip():
        raise common.ConfigError(f"{ref!r} does not resolve to a commit in {common.WORKTREE_DIR}")
    return out.stdout.strip()


def data_file(label, role, path):
    foreign = common.foreign_dense_lane(path)
    if foreign is not None:
        raise common.ConfigError(f"data file {path!r} lies in the dense data folder of lane {foreign}; lane {common.LANE} uses its own ({common.DENSE_DIR}) - the other lane may "
                                 "regenerate or delete its files while this experiment reads them (README, 'Browser lanes')")
    if not os.path.isfile(path):
        raise common.ConfigError(f"data file {path!r} does not exist (README, 'Performance baseline': make_dense_data.py, db.py backup)")
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return {"label": label, "role": role, "path": os.path.abspath(path), "file": os.path.basename(path), "sha256": h.hexdigest(), "bytes": os.path.getsize(path)}


def lane_args():
    """HX-04: the lane of THIS process as explicit script arguments. A bare ``run_isolated.ps1`` / ``stop_isolated.ps1`` acts on lane 1 (the other agent's instance)
    unless the environment says otherwise: nothing is left to what a child happens to inherit."""
    return ["-Lane", str(common.LANE)]


def child_env(extra=None):
    """The environment of every child process: this process's, with ``SM_LANE`` pinned to this lane (so ``set_switch.py`` and the scripts agree with ``-Lane``)."""
    env = dict(os.environ)
    env["SM_LANE"] = str(common.LANE)
    env.update(extra or {})
    return env


def run_isolated_command(sha, data_path):
    return PS + [RUN_ISOLATED] + lane_args() + ["-Build", sha, "-SourceDb", data_path]


def stop_isolated_command():
    return PS + [STOP_ISOLATED] + lane_args() + ["-Quiet"]


def require_quiet_machine(what):
    """HX-04: a timing experiment needs the machine quiet - refuse (ConfigError) while the OTHER lane's instance is listening (README, 'Browser lanes')."""
    common.require_other_lane_idle(f"the paired performance experiment ({what})")


def start_failure_message(sha, ds, code, output, counted):
    """Pure. Why ``run_isolated.ps1`` failed. A COUNTED instance (Development, EF command logging at Information, sensitive-data logging on) writes parameter VALUES
    into the log the script echoes on a failed start: for it the message holds the exit code only (P0-06c fix round 1, review M3); a timed instance keeps the redacted tail."""
    head = f"run_isolated.ps1 -Lane {common.LANE} -Build {sha[:7]} -SourceDb {ds['file']} exited {code} (5 = BLOCKED by a locked file: never retried around)"
    if counted:
        return head + ": no output is shown - this instance logs SQL commands with their parameter values; read the lane's instance log yourself if you need it"
    tail = "\n".join(output.strip().splitlines()[-15:])
    return f"{head}:\n{common.redact(tail)}"


def start_instance(sha, ds, env_extra=None, counted=False):
    """``run_isolated.ps1 -Lane N -Build <sha> -SourceDb <file>``: publish, FRESH copy of the data file, start. No retry: a non-zero exit ends the experiment."""
    p = subprocess.run(run_isolated_command(sha, ds["path"]), env=child_env(env_extra), capture_output=True, text=True, timeout=START_TIMEOUT_SEC)
    if p.returncode != 0:
        raise common.ConfigError(start_failure_message(sha, ds, p.returncode, p.stdout + p.stderr, counted))
    cfg = common.load_config(reload=True)
    common.verify_instance(cfg)
    problems = []
    if cfg.build_sha != sha or cfg.raw.get("buildDirty"):
        problems.append(f"the running build is {(cfg.build_sha or '?')[:10]}{'+dirty' if cfg.raw.get('buildDirty') else ''}, expected {sha[:10]}")
    if cfg.raw.get("keepDb"):
        problems.append("started with -KeepDb: not a fresh copy")
    if cfg.source_sha256 != ds["sha256"]:
        problems.append(f"the instance copied a file with sha256 {str(cfg.source_sha256)[:12]}, expected {ds['sha256'][:12]} ({ds['file']})")
    if problems:
        raise common.ConfigError("; ".join(problems))
    return cfg


def stop_instance():
    subprocess.run(stop_isolated_command(), env=child_env(), capture_output=True, text=True, timeout=300)


def ensure_switch(cfg, arm):
    """Brings ``FF_CALENDAR_ANNOTATIONS`` to the arm's state through the Owner page (``set_switch.py``, no restart) -> the state the build sees."""
    state = perf.switch_state(cfg)
    if arm.switch in ("n/a", "asis"):
        return state
    if state == "absent":
        raise common.ConfigError(f"{arm.label}: build {arm.sha[:10]} has no {perf.FLAG} row in this copy (the data files must be migrated by a build that carries it)")
    if state != arm.switch:
        p = subprocess.run([sys.executable, SET_SWITCH, arm.switch, "--no-probe"], env=child_env({"SM_RUN_ID": common.run_id()}), capture_output=True, text=True, timeout=300)
        if p.returncode != 0:
            raise common.ConfigError(f"set_switch.py {arm.switch} --no-probe exited {p.returncode}: {common.redact((p.stdout + p.stderr).strip()[-600:])}")
        state = perf.switch_state(cfg)
    if state != arm.switch:
        raise common.ConfigError(f"{arm.label}: the switch is '{state}' after set_switch.py, expected '{arm.switch}'")
    return state


def login_cookie(browser):
    context = ui.new_context(browser)
    try:
        ui.login(context, perf.PERSONA)
        cookie = "; ".join(f"{c['name']}={c['value']}" for c in context.cookies())
    finally:
        context.close()
    return common.register_secret(cookie)


def prepare(browser, cfg, arm, ds, views_wanted):
    """Checks shared by both phases -> ``(switch, cookie, {view key: path}, window)``: the copy is the data file's role, still unmodified, the switch is in the arm's state."""
    manifest, role, _identity = perf.load_dense_manifest()
    if role != ds["role"]:
        raise common.ConfigError(f"the copy of {ds['file']} is the '{role}' data set, expected '{ds['role']}' (--m1 / --m0 swapped?)")
    perf.assert_unmodified_copy(cfg, "after the start")
    switch = ensure_switch(cfg, arm)
    window = common.Window(datetime.date.fromisoformat(manifest["perfWindowStart"]))
    all_views = perf.views(scn.Ids(), window.d(0))
    paths = {f"{perf.PERSONA}/{name}": all_views[name] for name in views_wanted}
    return switch, paths, window


def timed_instance(browser, order, rnd, arm, ds, views_wanted, quiet_wait):
    require_quiet_machine(f"timed instance #{order}, arm {arm.key}, round {rnd}")
    cfg = start_instance(arm.sha, ds)
    switch, paths, _window = prepare(browser, cfg, arm, ds, views_wanted)
    quiet, load_before, waited = perf.wait_until_quiet(quiet_wait)
    cal_before = perf.cpu_calibration()
    cookie = login_cookie(browser)
    got = perf.collect_sweeps(lambda: {key: perf.measure(cookie, path) for key, path in paths.items()})
    load_after = perf.host_load()
    cal_after = perf.cpu_calibration()
    perf.assert_unmodified_copy(cfg, "after the measurement")
    return {"order": order, "round": rnd, "arm": arm.key, "armLabel": arm.label, "build": cfg.build_sha, "switch": switch, "dataset": ds["label"],
            "dataFile": {k: ds[k] for k in ("label", "role", "file", "sha256", "bytes")}, "dataFileText": describe_file(ds),
            "startupSeconds": cfg.raw.get("startupSeconds"), "quietBefore": quiet, "waitedSec": waited,
            "host": {"before": load_before, "after": load_after}, "calibrationMs": {"before": cal_before, "after": cal_after}, "sweeps": got["sweeps"],
            "views": {key.split("/", 1)[1]: {"ttfbMsMedian": v["ttfbMsMedian"], "ttfbMsP95": v["ttfbMsP95"], "htmlBytesMedian": v["htmlBytesMedian"], "noise": v["noise"],
                                              "sweepMedians": v["sweepMedians"], "settled": v["settle"]["settled"]} for key, v in got["views"].items()}}


def read_new_log(path, offset, interval=0.25, quiet_polls=2, max_wait=10.0):
    """The log text written after ``offset``, read once the file has stopped growing (a bounded condition wait: ``quiet_polls`` equal sizes in a row)."""
    t0, last, stable = time.monotonic(), -1, 0
    while True:
        size = os.path.getsize(path)
        stable = stable + 1 if size == last else 0
        last = size
        if stable >= quiet_polls or time.monotonic() - t0 > max_wait:
            break
        time.sleep(interval)
    with open(path, "rb") as f:
        f.seek(offset)
        return f.read().decode("utf-8", errors="replace")


def counted_get(cookie, path, log_path):
    """One GET with its own ``X-Correlation-Id`` -> the commands logged under that id (``tagged``) and the other commands logged in the same window (``untagged``)."""
    cid = "pq" + uuid.uuid4().hex[:10]
    before = os.path.getsize(log_path)
    conn = http.client.HTTPConnection(common.ISOLATED_HOST, common.ISOLATED_PORT, timeout=60)
    try:
        conn.request("GET", path, headers={"Cookie": cookie, "Accept": "text/html,application/json", "X-Requested-With": "XMLHttpRequest", "X-Correlation-Id": cid})
        resp = conn.getresponse()
        resp.read()
        status, echoed = resp.status, resp.getheader("X-Correlation-Id")
    finally:
        conn.close()
    assert status == 200, f"GET {path} -> HTTP {status}"
    assert echoed == cid, f"GET {path}: the app did not echo the correlation id ({echoed!r}): the per-request attribution is not possible"
    text = read_new_log(log_path, before)
    tagged = count_commands(text, cid)
    return {"tagged": tagged, "untagged": count_commands(text) - tagged}


def counted_instance(browser, order, arm, ds, views_wanted):
    require_quiet_machine(f"counted instance #{order}, arm {arm.key}")
    cfg = start_instance(arm.sha, ds, SQL_LOG_ENV, counted=True)
    switch, paths, _window = prepare(browser, cfg, arm, ds, views_wanted)
    log_path = cfg.raw.get("logOut")
    if not log_path or not os.path.exists(log_path):
        raise common.ConfigError(f"the env file names no readable instance log ({log_path!r})")
    cookie = login_cookie(browser)
    views = {}
    for key, path in paths.items():
        for _ in range(SQL_WARMUP):
            counted_get(cookie, path, log_path)
        reqs = [counted_get(cookie, path, log_path) for _ in range(SQL_REQUESTS)]
        views[key.split("/", 1)[1]] = {"tagged": [r["tagged"] for r in reqs], "untaggedInWindow": [r["untagged"] for r in reqs]}
    return {"order": order, "arm": arm.key, "armLabel": arm.label, "build": cfg.build_sha, "switch": switch, "dataset": ds["label"],
            "dataFile": {k: ds[k] for k in ("label", "role", "file", "sha256", "bytes")}, "dataFileText": describe_file(ds), "views": views}


# ----------------------------------------------------------------------------------------------------------------------------------
# report
# ----------------------------------------------------------------------------------------------------------------------------------
def render(rows, excluded, ref, sql_rows, instances, counted):
    lines = ["", "=" * 100, "PAIRED RESULT (every figure names its data file)", "=" * 100]
    lines.append(f"timed instances: {len(instances)} ({len(excluded)} excluded); window CPU calibration median {ref} ms")
    for e in excluded:
        lines.append(f"  excluded #{e['order']} (round {e['round']}, arm {e['arm']}, {e['dataFile']}): {'; '.join(e['flaws'])}")
    for r in rows:
        lines.append(f"\n[{r['verdict'].upper()}] {r['view']} on {r['dataFile']}")
        lines.append(f"    {r['text']}")
        for k, a in r["arms"].items():
            lines.append(f"      {k} {a['label']:<28} n={a['n']} values {[round(v, 1) for v in a['values']]} ms")
        for p in r["pairs"]:
            lines.append(f"    commit pair [{p['verdict'].upper()}] {p['commit']} vs {p['parent']} on {r['dataFile']}: {p['text']}")
    if sql_rows is not None:
        lines += ["", "SQL COMMANDS PER REQUEST (separate instances with command logging; not timings)"]
        if not sql_rows:
            lines.append("  (no counted instances)")
        for r in sql_rows:
            lines.append(f"[{r['verdict'].upper()}] {r['view']} on {r['dataFile']}: {r['text']}")
    elif counted is None:
        lines.append("\n(SQL count cross-check skipped: --no-sql-count)")
    return "\n".join(lines)


def sql_analysis(counted, arms, datasets, views):
    rows = []
    for ds in datasets:
        for view in views:
            by_arm = {c["arm"]: c["views"][view] for c in counted if c["dataset"] == ds["label"] and view in c["views"]}
            if not all(k in by_arm for k in ("A", "B", "C")):
                continue
            verdict, text = classify_counts(by_arm["A"], by_arm["B"], by_arm["C"])
            rows.append({"dataFile": describe_file(ds), "dataset": ds["label"], "view": view, "verdict": verdict, "text": text,
                         "perArm": {k: v for k, v in by_arm.items()}})
    return rows


# ----------------------------------------------------------------------------------------------------------------------------------
# self-test
# ----------------------------------------------------------------------------------------------------------------------------------
def _selftest():
    ds1 = {"label": "M1", "role": "annotated", "file": "dense_M1.db", "sha256": "ab" * 32}
    ds0 = {"label": "M0", "role": "overhead", "file": "dense_M0.db", "sha256": "cd" * 32}
    arms = build_arms("h" * 40, [("c" * 40, "p" * 40)])
    assert [a.key for a in arms] == ["A", "B", "C", "X1", "P1"] and [a.switch for a in arms] == ["n/a", "off", "on", "asis", "asis"]
    assert arms[0].sha == baselines.GOLDEN_BASE and arms[1].sha == arms[2].sha == "h" * 40
    plan = timing_plan(arms[:3], [ds1, ds0], 3)
    assert len(plan) == 18 and [(a.key, d["label"]) for _r, a, d in plan[:6]] == [("A", "M1"), ("A", "M0"), ("B", "M1"), ("B", "M0"), ("C", "M1"), ("C", "M0")]
    assert [r for r, _a, _d in plan] == [1] * 6 + [2] * 6 + [3] * 6                     # A-B-C-A-B-C-A-B-C: every arm once per round, never twice in a row
    assert "M1 (annotated; dense_M1.db; sha256 abababababab)" == describe_file(ds1)
    assert spread([100, 104, 102]) == 4 / 102 and spread([5]) == 0.0

    def inst(order, rnd, arm, ds, ttfb, quiet=True, agreed=True, cal=(58.0, 58.5), busy_after=False):
        return {"order": order, "round": rnd, "arm": arm, "dataset": ds["label"], "dataFileText": describe_file(ds), "quietBefore": quiet,
                "host": {"before": {"busyProcesses": [], "cpuMeanPct": 3.0}, "after": {"busyProcesses": ["testhost.exe 1"] if busy_after else [], "cpuMeanPct": 3.0}},
                "sweeps": {"agreed": agreed}, "calibrationMs": {"before": cal[0], "after": cal[1]}, "views": {"oncall": {"ttfbMsMedian": ttfb, "settled": True}}}

    def build(a, b, c, ds=ds1, extra=()):
        out, order = [], 0
        for rnd in range(3):
            for key, vals in (("A", a), ("B", b), ("C", c)) + tuple(extra):
                order += 1
                out.append(inst(order, rnd + 1, key, ds, vals[rnd]))
        return out

    # always-on: B ~ C >> A
    rows, excluded, ref = analyze(build([28.0, 28.4, 28.2], [38.0, 38.5, 37.8], [38.4, 38.2, 38.9]), arms[:3], [ds1], ["oncall"])
    assert rows[0]["verdict"] == "always-on" and "M1 (annotated; dense_M1.db" in rows[0]["dataFile"] and "switch is not the cause" in rows[0]["text"] and excluded == [] and ref == 58.25, rows[0]
    # the switch costs time: C >> B ~ A
    assert analyze(build([28.0, 28.4, 28.2], [28.1, 28.3, 28.2], [38.0, 38.5, 37.8]), arms[:3], [ds1], ["oncall"])[0][0]["verdict"] == "switch"
    # nothing beyond the noise
    assert analyze(build([28.0, 29.0, 28.5], [28.2, 28.9, 28.4], [28.1, 28.8, 28.6]), arms[:3], [ds1], ["oncall"])[0][0]["verdict"] == "no-difference"
    # a head that is faster
    assert analyze(build([40.0, 40.4, 40.2], [30.0, 30.2, 30.1], [30.1, 30.3, 30.2]), arms[:3], [ds1], ["oncall"])[0][0]["verdict"] == "faster"
    # the noise decides: a 33 % difference between arms whose instances spread by 28-40 % among themselves is not a finding
    assert analyze(build([28.0, 40.0, 30.0], [38.0, 52.0, 40.0], [38.4, 50.0, 41.0]), arms[:3], [ds1], ["oncall"])[0][0]["verdict"] == "no-difference"
    # a flawed instance is excluded; an arm left with fewer than 3 clean instances is INCONCLUSIVE, and the excluded one is listed with its reason
    inst_list = build([28.0, 28.4, 28.2], [38.0, 38.5, 37.8], [38.4, 38.2, 38.9])
    inst_list[1]["quietBefore"] = False                      # arm B round 1: the machine was busy when it started
    rows, excluded, _ref = analyze(inst_list, arms[:3], [ds1], ["oncall"])
    assert rows[0]["verdict"] == "inconclusive" and len(excluded) == 1 and excluded[0]["arm"] == "B" and "busy when it started" in excluded[0]["flaws"][0], (rows, excluded)
    for mutate, needle in ((lambda r: r["sweeps"].update(agreed=False), "never agreed"), (lambda r: r["calibrationMs"].update(after=80.0), "changed during"),
                           (lambda r: r["host"]["after"].update(busyProcesses=["testhost.exe 9"]), "busy when it ended")):
        one = inst(1, 1, "A", ds1, 28.0)
        mutate(one)
        assert any(needle in f for f in instance_flaws(one)), needle
    slow = build([28.0, 28.4, 28.2], [38.0, 38.5, 37.8], [38.4, 38.2, 38.9])
    for r_ in slow[6:9]:
        r_["calibrationMs"] = {"before": 90.0, "after": 91.0}      # round 3 ran in a slow machine state: more than 20 % off the window's median -> excluded
    rows, excluded, _ref = analyze(slow, arms[:3], [ds1], ["oncall"])
    assert len(excluded) == 3 and all("off the window's median" in e["flaws"][0] for e in excluded) and rows[0]["verdict"] == "inconclusive"
    # both data files get a row each, every one naming its file
    both = analyze(build([28.0, 28.4, 28.2], [38.0, 38.5, 37.8], [38.4, 38.2, 38.9], ds1) + [dict(i, dataset="M0", dataFileText=describe_file(ds0)) for i in
                                                                                                    build([28.0, 28.4, 28.2], [28.1, 28.3, 28.2], [28.2, 28.5, 28.1], ds0)],
                   arms[:3], [ds1, ds0], ["oncall"])[0]
    assert [(r["dataset"], r["verdict"]) for r in both] == [("M1", "always-on"), ("M0", "no-difference")] and all("sha256" in r["dataFile"] for r in both)
    # the named commit and its parent
    extra = (("X1", [38.0, 38.4, 38.2]), ("P1", [28.0, 28.3, 28.1]))
    rows, _e, _r = analyze(build([28.0, 28.4, 28.2], [38.0, 38.5, 37.8], [38.4, 38.2, 38.9], extra=extra), arms, [ds1], ["oncall"])
    assert rows[0]["pairs"][0]["verdict"] == "adds-time" and "always-on time" in rows[0]["pairs"][0]["text"]
    rows, _e, _r = analyze(build([28.0, 28.4, 28.2], [38.0, 38.5, 37.8], [38.4, 38.2, 38.9], extra=(("X1", [28.0, 28.4, 28.2]), ("P1", [28.1, 28.3, 28.1]))), arms, [ds1], ["oncall"])
    assert rows[0]["pairs"][0]["verdict"] == "no-difference"
    # the SQL command count: tagged lines only, with or without quotes around the id
    log = ("[10:00:01 INF] [pqabc1] Microsoft.EntityFrameworkCore.Database.Command: Executed DbCommand (1ms) [Parameters=[], CommandType='Text']\n      SELECT 1\n"
           "[10:00:01 INF] [\"pqabc1\"] Microsoft.EntityFrameworkCore.Database.Command: Executed DbCommand (2ms) [Parameters=[], CommandType='Text']\n"
           "[10:00:01 INF] [pqother] Microsoft.EntityFrameworkCore.Database.Command: Executed DbCommand (1ms) [Parameters=[], CommandType='Text']\n"
           "[10:00:01 INF] [pqabc1] Microsoft.AspNetCore.Hosting.Diagnostics: Request finished\n")
    assert count_commands(log, "pqabc1") == 2 and count_commands(log) == 3 and count_commands(log, "nothere") == 0
    same = classify_counts({"tagged": [14, 14, 14]}, {"tagged": [14, 14, 14]}, {"tagged": [14, 14, 14]})
    assert same[0] == "same"
    more = classify_counts({"tagged": [14, 14, 14]}, {"tagged": [32, 32, 32]}, {"tagged": [33, 33, 33]})
    assert more[0] == "differs" and "+18" in more[1] and "+1 more" in more[1], more
    assert classify_counts({"tagged": [14, 14, 14]}, {"tagged": [32, 33, 32]}, {"tagged": [33, 33, 33]})[0] == "unstable"
    assert classify_counts({"tagged": [0, 0, 0]}, {"tagged": [0, 0, 0]}, {"tagged": [0, 0, 0]})[0] == "unavailable"
    rows = sql_analysis([{"arm": k, "dataset": "M1", "views": {"oncall": {"tagged": [n] * 3}}} for k, n in (("A", 14), ("B", 32), ("C", 32))], arms[:3], [ds1], ["oncall"])
    assert rows[0]["verdict"] == "differs" and "M1 (annotated" in rows[0]["dataFile"]
    assert perf.PROCEDURE["revision"] == perf.PROCEDURE_REVISION >= 2           # the measurement is the one the recorded baseline's procedure names
    _selftest_lanes()


def _selftest_lanes():
    """HX-04 fix round 1 (review F2) and P0-06c fix round 1 (review M3), nothing started: every child gets the lane explicitly, the other lane must be idle before
    an instance starts, the other lane's dense data files are refused, and a failed COUNTED start prints the exit code only."""
    import types

    import lane as lane_table
    ds = {"label": "M1", "role": "annotated", "file": "dense_M1.db", "sha256": "ab" * 32, "path": os.path.join(common.TEMP_DIR, "no-such-dense", "dense_M1.db")}
    arm = build_arms("h" * 40)[0]
    secret_line = "Executed DbCommand (1ms) [Parameters=[@p0='QA-secret-parameter-value']] SELECT 1"
    saved = (common.LANE, common.other_lane_listeners, subprocess.run, globals()["start_instance"], os.environ.get("SM_LANE"))
    try:
        for lane in (1, 2, 3, 4, 5):                                 # PT-S0: every lane of the five passes its own number to every child
            other = 2 if lane == 1 else 1
            common.LANE = lane
            os.environ["SM_LANE"] = str(other)                       # an environment that disagrees: the explicit lane still wins in every child
            # (1) the commands name the lane explicitly, the environment pins it
            cmd, stop = run_isolated_command("a" * 40, ds["path"]), stop_isolated_command()
            assert cmd[cmd.index(RUN_ISOLATED) + 1:cmd.index(RUN_ISOLATED) + 3] == ["-Lane", str(lane)], cmd
            assert stop[stop.index(STOP_ISOLATED) + 1:stop.index(STOP_ISOLATED) + 3] == ["-Lane", str(lane)] and stop[-1] == "-Quiet", stop
            assert child_env({"X": "1"})["SM_LANE"] == str(lane) and child_env({"X": "1"})["X"] == "1" and child_env()["SM_LANE"] == str(lane)
            # (2) the real start / stop go out with it (subprocess.run is replaced: nothing is started); the failed COUNTED start shows no output
            calls = []

            def fake_run(args, **kw):
                calls.append((list(args), kw.get("env")))
                return types.SimpleNamespace(returncode=5, stdout="line one\n" + secret_line, stderr="")

            subprocess.run = fake_run
            for counted, env_extra in ((False, None), (True, SQL_LOG_ENV)):
                del calls[:]
                try:
                    start_instance("b" * 40, ds, env_extra, counted=counted)
                except common.ConfigError as ex:
                    msg = str(ex)
                else:
                    raise AssertionError("a failed start must raise")
                assert calls[0][0][calls[0][0].index(RUN_ISOLATED) + 1:][:2] == ["-Lane", str(lane)] and calls[0][1]["SM_LANE"] == str(lane), calls
                assert f"-Lane {lane}" in msg and "exited 5" in msg and "BLOCKED" in msg, msg
                if counted:
                    assert "QA-secret-parameter-value" not in msg and "Executed DbCommand" not in msg and "line one" not in msg, f"a counted instance's log lines were printed: {msg}"
                    assert calls[0][1]["Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command"] == "Information"
                else:
                    assert "line one" in msg and "QA-secret-parameter-value" in msg, msg           # a timed instance keeps its (redacted) tail
            # the same through the real entry points: a COUNTED instance shows no log line, a timed one keeps the tail (the other lane is idle here)
            common.other_lane_listeners = lambda netstat_text=None, lane=None: {}
            for call, counted in ((lambda: counted_instance(None, 1, arm, ds, ["oncall"]), True), (lambda: timed_instance(None, 1, 1, arm, ds, ["oncall"], 0), False)):
                try:
                    call()
                except common.ConfigError as ex:
                    msg = str(ex)
                else:
                    raise AssertionError("a failed start must raise")
                assert ("QA-secret-parameter-value" in msg) is (not counted) and "exited 5" in msg, f"counted={counted}: {msg}"
            del calls[:]
            stop_instance()
            assert calls[0][0][calls[0][0].index(STOP_ISOLATED) + 1:][:2] == ["-Lane", str(lane)] and calls[0][1]["SM_LANE"] == str(lane), calls
            subprocess.run = saved[2]
            # (3) the other lane listening: refused before any instance starts, naming the lane and the stop command
            common.other_lane_listeners = lambda netstat_text=None, lane=None, _o=other: {_o: [4242]}

            def must_not_start(*a, **k):
                raise AssertionError("an instance was started although the other lane is listening")

            globals()["start_instance"] = must_not_start
            for call in (lambda: timed_instance(None, 1, 1, arm, ds, ["oncall"], 0), lambda: counted_instance(None, 1, arm, ds, ["oncall"]),
                         lambda: require_quiet_machine("start")):
                try:
                    call()
                except common.ConfigError as ex:
                    assert f"lane {other} is listening" in str(ex) and f"stop_isolated.ps1 -Lane {other}" in str(ex) and "quiet" in str(ex), ex
                else:
                    raise AssertionError("the other lane is listening: must be refused")
            globals()["start_instance"] = saved[3]
            common.other_lane_listeners = lambda netstat_text=None, lane=None: {}
            require_quiet_machine("start")                          # nothing listening: no refusal
            # (4) the other lane's dense data files are refused before the file is even looked at
            foreign = os.path.join(lane_table.lane_spec(other, common.TEMP_DIR).dense_dir, "dense_M1.db")
            try:
                data_file("M1", "annotated", foreign)
            except common.ConfigError as ex:
                assert f"lane {other}" in str(ex) and "dense data folder" in str(ex), ex
            else:
                raise AssertionError("another lane's dense data file must be refused")
            try:
                data_file("M1", "annotated", os.path.join(lane_table.lane_spec(lane, common.TEMP_DIR).dense_dir, "does-not-exist.db"))
            except common.ConfigError as ex:
                assert "does not exist" in str(ex), ex                  # the lane's own folder passes the lane check (and then the file test)
            else:
                raise AssertionError("a missing data file must be refused")
    finally:
        common.LANE, common.other_lane_listeners, subprocess.run, globals()["start_instance"] = saved[:4]
        if saved[4] is None:
            os.environ.pop("SM_LANE", None)
        else:
            os.environ["SM_LANE"] = saved[4]


# ----------------------------------------------------------------------------------------------------------------------------------
# main
# ----------------------------------------------------------------------------------------------------------------------------------
def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--m1", help="the annotated data file (M1: M0 + make_dense_data.py --stage post)")
    ap.add_argument("--m0", help="the overhead data file (M0: zero annotation rows)")
    ap.add_argument("--head", default="HEAD", help="the head build (default: HEAD of the checkout this script lives in)")
    ap.add_argument("--commit", action="append", default=[], metavar="SHA", help="also measure this commit and its parent (repeatable), flag as stored in the data file")
    ap.add_argument("--rounds", type=int, default=MIN_ROUNDS, help=f"fresh instances per arm and data file (at least {MIN_ROUNDS})")
    ap.add_argument("--views", default=",".join(DEFAULT_VIEWS), help="comma list of: shifts_byperson, shifts_byshift, chores, oncall, overview, team")
    ap.add_argument("--no-sql-count", action="store_true", help="skip the per-request SQL command count phase")
    ap.add_argument("--quiet-wait", type=int, default=600, help="seconds to wait for a quiet machine before each timed instance")
    ap.add_argument("--dry-run", action="store_true", help="print the plan and stop (nothing is started)")
    ap.add_argument("--selftest", action="store_true", help="offline check of the pure logic")
    args = ap.parse_args(argv)
    if args.selftest:
        _selftest()
        print("perf_paired self-test: OK")
        return 0
    try:
        if not args.m1 or not args.m0:
            raise common.ConfigError("--m1 and --m0 are required")
        if args.rounds < MIN_ROUNDS:
            raise common.ConfigError(f"--rounds {args.rounds}: a paired comparison needs at least {MIN_ROUNDS} fresh instances per arm and data file")
        views_wanted = [v.strip() for v in args.views.split(",") if v.strip()]
        unknown = [v for v in views_wanted if v not in ("shifts_byperson", "shifts_byshift", "chores", "oncall", "overview", "team")]
        if unknown or not views_wanted:
            raise common.ConfigError(f"--views: unknown {unknown}")
        datasets = [data_file("M1", "annotated", args.m1), data_file("M0", "overhead", args.m0)]
        if datasets[0]["sha256"] == datasets[1]["sha256"]:
            raise common.ConfigError("--m1 and --m0 are the same file")
        head = git_resolve(args.head)
        commits = [(git_resolve(c), git_resolve(c + "^")) for c in args.commit]
        arms = build_arms(head, commits)
        common.get_password()
        held = common.listening_pids()
        if held and not args.dry_run:
            raise common.ConfigError(f"something listens on 127.0.0.1:{common.ISOLATED_PORT} (PID {held}): another job holds isolated lane {common.LANE} and every instance start here "
                                     "would replace it. Wait until it is done.")
        if not args.dry_run:
            require_quiet_machine("start")
    except common.ConfigError as ex:
        print(f"CONFIG ERROR: {ex}")
        return 3

    plan = timing_plan(arms, datasets, args.rounds)
    sql_plan = [] if args.no_sql_count else [(arm, ds) for arm in arms[:3] for ds in datasets]
    print(f"head {head[:10]}; arms: " + "; ".join(f"{a.key} {a.label} {a.sha[:10]} (switch {a.switch})" for a in arms))
    for ds in datasets:
        print(f"data file {describe_file(ds)}")
    print(f"views {views_wanted}; {len(plan)} timed instances (interleaved, {args.rounds} rounds) + {len(sql_plan)} counted instances; "
          f"about {(len(plan) + len(sql_plan)) * 4} minutes")
    if args.dry_run:
        for n, (rnd, arm, ds) in enumerate(plan, 1):
            print(f"  timed #{n}: round {rnd} arm {arm.key} on {ds['label']}")
        return 0

    from playwright.sync_api import sync_playwright
    instances, counted = [], None if args.no_sql_count else []
    exit_code = 0
    try:
        with sync_playwright() as pw:
            browser = pw.chromium.launch(headless=True)
            try:
                for n, (rnd, arm, ds) in enumerate(plan, 1):
                    rec = timed_instance(browser, n, rnd, arm, ds, views_wanted, args.quiet_wait)
                    instances.append(rec)
                    print(f"[{n}/{len(plan)}] round {rnd} arm {arm.key} ({arm.label}, switch {rec['switch']}) on {describe_file(ds)}: "
                          + ", ".join(f"{v} {x['ttfbMsMedian']:.1f} ms (noise {x['noise']:.1%})" for v, x in rec["views"].items())
                          + f"; CPU calibration {rec['calibrationMs']['before']}/{rec['calibrationMs']['after']} ms")
                    common.write_json("perf_paired_progress", {"procedure": perf.PROCEDURE, "arms": [a._asdict() for a in arms], "instances": instances})
                for n, (arm, ds) in enumerate(sql_plan, 1):
                    rec = counted_instance(browser, n, arm, ds, views_wanted)
                    counted.append(rec)
                    print(f"[sql {n}/{len(sql_plan)}] arm {arm.key} on {describe_file(ds)}: " + ", ".join(f"{v} {x['tagged']}" for v, x in rec["views"].items()))
            finally:
                browser.close()
    except Exception as ex:  # noqa: BLE001 - reported with the partial evidence and a non-zero exit, never swallowed
        print(f"FAILED after {len(instances)} timed instance(s): {type(ex).__name__}: {common.redact(str(ex))}")
        exit_code = 1
    finally:
        stop_instance()
    if exit_code:
        if instances:
            common.write_json("perf_paired_partial", {"procedure": perf.PROCEDURE, "instances": instances, "counted": counted})
        return exit_code
    rows, excluded, ref = analyze(instances, arms, datasets, views_wanted)
    sql_rows = None if counted is None else sql_analysis(counted, arms, datasets, views_wanted)
    print(render(rows, excluded, ref, sql_rows, instances, counted))
    path = common.write_json("perf_paired_result", {"procedure": perf.PROCEDURE, "head": head, "arms": [a._asdict() for a in arms], "views": views_wanted,
                                                    "dataFiles": [{k: ds[k] for k in ("label", "role", "file", "sha256", "bytes")} for ds in datasets],
                                                    "rows": rows, "excluded": excluded, "calibrationMedianMs": ref, "sqlCounts": sql_rows, "instances": instances, "counted": counted})
    print(f"\nevidence: {path}")
    return 4 if any(r["verdict"] == "inconclusive" for r in rows) else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
