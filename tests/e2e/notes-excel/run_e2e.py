"""Plain-Python E2E runner for the notes-excel harness (no pytest).

    python tests\\e2e\\notes-excel\\run_e2e.py [--lane 1..5] [--only GLOB]... [--tag NAME]... [--list] [--headed]

Lanes (HX-04, lanes 3-5 added by PT-S0): without ``--lane`` / ``SM_LANE`` the run is on lane 1, the instance on 127.0.0.1:5199 (exactly as before).
``--lane N`` (or the environment variable ``SM_LANE=N``) runs against isolated instance N (lane 2 = 127.0.0.1:5198, lane 3 = 5197, lane 4 = 5196,
lane 5 = 5195) with its own env file, DB copy and evidence root; the two must agree when both are given, only 1 to 5 exist, and a lane never talks
to another lane's instance or database.

Order of events
  1. PREFLIGHT - proves the DB wiring before any test runs:
       * the lane's env file (sm-notes-env.json / sm-notes-env-l2.json ... -l5.json) is valid; SM_DB equals the connection string the instance was started with;
       * the recorded PID is the process LISTENING on the lane's port (lane 1: 127.0.0.1:5199, lane N: 5200-N) and /Auth/Login answers 200;
       * a ``QA-`` row written through the instance's own API appears in SM_DB (read ``mode=ro``) and is removed again: with the switch
         FF_CALENDAR_ANNOTATIONS OFF a legacy day note (POST /Api/Calendar/QuickAddDayNote), with it ON a header Free Text
         (POST /Api/Calendar/Annotations/FreeText) - the DB row says which is tried first, the other only on its own refusal (QA-02b1).
     Any failure aborts with exit code 2 - no test runs against an instance whose DB we are not reading.
  2. DISCOVERY - every ``test_*.py`` next to this file (and in ``tests/``) that defines ``run(ctx)``.
     Optional module attributes: ``TAGS = ("smoke", ...)``, ``NAME = "..."``, ``DEFAULT = False``.
     ``DEFAULT = False`` keeps a test OUT of the default selection (no ``--only`` / ``--tag`` given): used for the
     self-check of the harness helpers (``--tag harness``), the heavy probes that mutate the isolated DB
     (``--tag probe``) and the baseline captures. A test selected with ``--only`` / ``--tag`` always runs.
     ``--only`` is an fnmatch glob on the file stem / name (``smoke*``, ``test_smoke_recon``); ``--tag`` selects
     tests carrying that tag; both may be repeated and are combined with AND between the two kinds.
     ``--arg KEY=VALUE`` (repeatable) hands a free-form input to the tests (``ctx.args``), e.g.
     ``--arg perf_baseline=<file>`` for ``test_bv08_perf``.
  3. RUN - each ``run(ctx)`` is isolated: AssertionError -> fail, ``Skip`` -> skipped, ``Inconclusive`` -> inconclusive
     (ran to the end, no verdict possible: neither a pass nor a failure), anything else -> error.
     A returned dict is stored as the test's result.
  4. SUMMARY - ``<SM_EVID>/<run id>/summary.json`` (redacted). Exit code 0 only when nothing failed, errored or was
     inconclusive and at least one test ran.

Exit codes: 0 green, 1 test failure/error or nothing selected, 2 preflight failed, 3 configuration problem,
4 nothing failed but at least one test was inconclusive (P0-06c: a performance comparison that cannot be judged).
"""
import argparse
import fnmatch
import importlib.util
import json
import os
import sqlite3
import sys
import time
import traceback

import lane as lane_table      # the pure lane table: importing it reads nothing


def _select_lane():
    """HX-04: map ``--lane N`` to ``SM_LANE`` and validate the lane - BEFORE ``common`` is imported, because ``common`` (and ``db``, ``ui``) fix their
    port and folders at import. Runs only when this file is the program (capture_baselines / golden_scenarios import it for ``Ctx``)."""
    try:
        requested = lane_table.lane_from_argv(sys.argv[1:])
        lane = lane_table.resolve_lane(requested, os.environ.get("SM_LANE"))
    except lane_table.LaneError as ex:
        print(f"CONFIG ERROR: {ex}")
        sys.exit(3)
    if requested is not None:
        os.environ["SM_LANE"] = str(lane)


if __name__ == "__main__":
    _select_lane()

from playwright.sync_api import Error as PlaywrightError  # noqa: E402
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import ui
from common import ConfigError, Inconclusive, Skip

HERE = common.HARNESS_DIR


# --------------------------------------------------------------------------------------------------
# Test context
# --------------------------------------------------------------------------------------------------
class Ctx:
    """Passed to every ``run(ctx)``."""

    def __init__(self, cfg, playwright, browser, args=None):
        self.cfg = cfg
        self.args = dict(args or {})
        self.base = cfg.base
        self.playwright = playwright
        self.browser = browser
        self.db = db
        self.ui = ui
        self.common = common
        self.evid = common.evid_dir()
        self.current = None
        self._contexts = []
        self.notes = []          # harness-level observations that must not be lost (a context that failed to close ...): summary.json + stdout

    def new_context(self, **kw):
        c = ui.new_context(self.browser, **kw)
        return self.track(c)

    def track(self, context):
        """Register a browser context for closing after the test (public API for tests that create their own). Returns it."""
        self._contexts.append(context)
        return context

    def close_context(self, context, where=""):
        """Close one context; a failure is RECORDED in ``notes`` (never swallowed)."""
        try:
            context.close()
        except Exception as ex:  # noqa: BLE001 - recorded below
            self.notes.append(f"{where or self.current or 'run'}: context.close() failed: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")

    def login(self, persona=common.DEFAULT_PERSONA, **ctx_kw):
        """New browser context + real login. Returns ``(context, page)``; closed after the test."""
        c = self.new_context(**ctx_kw)
        return c, ui.login(c, persona)

    def skip(self, reason):
        raise Skip(reason)

    def save(self, name, obj):
        """Store redacted JSON evidence as ``<test>_<name>.json`` in the run's evidence folder."""
        return common.write_json(f"{self.current or 'run'}_{name}", obj)

    def close_contexts(self):
        for c in self._contexts:
            self.close_context(c)
        self._contexts = []


# --------------------------------------------------------------------------------------------------
# Preflight
# --------------------------------------------------------------------------------------------------
class PreflightError(Exception):
    pass


def preflight(ctx):
    """Prove that the instance answering on this lane's port (lane 1: :5199, lane N: :5200-N) reads and writes SM_DB. Raises PreflightError otherwise.

    EVERY failure of the proof - configuration, login, a Playwright timeout/error, an API error, a database error -
    is reported as PreflightError (documented exit code 2, with a summary.json), never as a traceback.
    """
    try:
        return _preflight(ctx)
    except PreflightError:
        raise
    except ConfigError as ex:
        raise PreflightError(str(ex)) from ex
    except PlaywrightTimeout as ex:
        raise PreflightError(f"browser timeout during the preflight: {str(ex).splitlines()[0]}") from ex
    except (PlaywrightError, RuntimeError, sqlite3.Error, OSError, ValueError, KeyError, TypeError) as ex:
        first = (str(ex).splitlines() or [""])[0]
        raise PreflightError(f"{type(ex).__name__} during the preflight: {first}") from ex


def _preflight(ctx):
    """The preflight proof itself (see ``preflight`` for the error mapping)."""
    t0 = time.monotonic()
    cfg = ctx.cfg
    try:
        alive = common.verify_instance(cfg)
        common.get_password()
        migration = db.latest_migration()
        if not migration:
            raise PreflightError("SM_DB has no __EFMigrationsHistory rows - not an application database")
    except ConfigError as ex:
        raise PreflightError(str(ex)) from ex

    week = common.future_week_start()
    text = f"QA-preflight-{common.run_id()}"
    # The write the proof makes depends on the switch FF_CALENDAR_ANNOTATIONS (QA-02b1): with it OFF the legacy day note endpoint accepts a write, with it ON that
    # endpoint answers 400 LEGACY_WRITE_DISABLED (a release DB copy seeds the switch ON) and the annotation endpoint is the one that writes.  The probe starts with the
    # one the DB row says is live and falls back to the other ONLY on that endpoint's own refusal (the app's flag cache may lag the row by a moment), so a start in
    # either state works; the preflight never changes the switch.
    flag = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", ("FF_CALENDAR_ANNOTATIONS",))
    switch_row = bool(flag[0]["IsEnabled"]) if flag else None
    order = ("annotation", "legacy") if switch_row else ("legacy", "annotation")
    outcome = None
    tried = []
    context, page = ctx.login(common.DEFAULT_PERSONA)
    try:
        ui.goto_actor_page(page, f"?Start={common.iso(week)}&Mode=shift")
        pcfg = page.evaluate("() => window.CalendarPageConfig || null")
        if not pcfg or not pcfg.get("moleculeId"):
            raise PreflightError(f"{common.DEFAULT_PERSONA} has no molecule calendar (CalendarPageConfig={pcfg})")
        for kind in order:
            probe = _probe_annotation if kind == "annotation" else _probe_legacy
            outcome = probe(page, week, text, pcfg)
            tried.append(kind)
            if outcome is not None:
                break
        if outcome is None:
            raise PreflightError(f"neither write probe was accepted (tried {tried}, switch row {switch_row}): the instance refused both the legacy day note and the Free Text write")
    finally:
        ctx.close_context(context, "preflight")

    return {"ok": True, "elapsedSec": round(time.monotonic() - t0, 1), "pid": alive["pid"],
            "latestMigration": migration, "noteId": outcome.get("noteId"), "wroteAndReadBack": True, "removed": True,
            "persona": common.DEFAULT_PERSONA, "date": common.iso(week), "probe": outcome["probe"], "probesTried": tried, "switchRow": switch_row}


def _probe_legacy(page, week, text, pcfg):
    """Write a QA- legacy day note through ``POST /Api/Calendar/QuickAddDayNote``, find it in SM_DB, remove it again through the API.

    -> ``{"probe": "legacy", "noteId": id}``, or ``None`` when the endpoint refused the write because the switch is ON (400 LEGACY_WRITE_DISABLED)."""
    body = {"date": common.iso(week), "text": text, "moleculeId": pcfg["moleculeId"],
            "jobTypeId": pcfg.get("jobTypeId"), "tabId": None}
    res = ui.api_post(page, "/Api/Calendar/QuickAddDayNote", body)
    if res["status"] == 400 and (res["json"] or {}).get("error") == "LEGACY_WRITE_DISABLED":
        return None
    if res["status"] != 200 or not res["json"] or not res["json"].get("success"):
        raise PreflightError(f"QuickAddDayNote failed: HTTP {res['status']} {res['body'][:300]}")
    note_id = res["json"]["dayNoteId"]
    try:
        rows = db.q("SELECT Id, Text, MoleculeId FROM CalendarDayNotes WHERE Text = ?", (text,))
        if len(rows) != 1 or rows[0]["Id"] != note_id:
            raise PreflightError(
                f"the instance reported note {note_id} saved, but SM_DB ({db.db_path()}) holds {rows!r} - "
                "the harness is NOT reading the database the instance writes to")
    finally:
        # Always try to remove what we created, even when an assertion above failed. A failing cleanup must not
        # replace the failure that brought us here, so it is recorded instead of raised.
        removed = None
        try:
            removed = ui.api_post(page, "/Api/Calendar/DeleteDayNote", {"noteId": note_id})["status"]
        except Exception as cleanup_ex:  # noqa: BLE001 - reported below / by the original error
            removed = f"cleanup raised {type(cleanup_ex).__name__}"
    if removed != 200:
        raise PreflightError(f"DeleteDayNote answered HTTP {removed}; the QA- note {note_id} may remain in SM_DB")
    left = db.count("CalendarDayNotes", "Text = ?", (text,))
    if left != 0:
        raise PreflightError(f"{left} QA- row(s) remain in SM_DB after DeleteDayNote")
    return {"probe": "legacy", "noteId": note_id}


def _probe_annotation(page, week, text, pcfg):
    """Write a QA- header Free Text through ``POST /Api/Calendar/Annotations/FreeText`` (the switch-ON write), find it in SM_DB, and remove its rows again
    (the app's own write can only clear the text to an empty row, so the QA- rows are deleted by their id floor with a labelled ``fixture_write``).

    -> ``{"probe": "annotation", "noteId": id}``, or ``None`` when the endpoint answered 404 because the switch is OFF."""
    label = f"QA-preflight-{common.run_id()}"
    floor_ft = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarFreeTexts") or 0
    floor_rev = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM CalendarFreeTextRevisions") or 0
    scope = f"shifts:{pcfg['moleculeId']}:{pcfg.get('jobTypeId')}"
    body = {"scope": scope, "kind": "header", "date": common.iso(week), "target": 0, "text": text, "baseVersion": 0}
    res = ui.api_post(page, "/Api/Calendar/Annotations/FreeText", body)
    if res["status"] == 404:
        return None
    try:
        if res["status"] != 200 or not isinstance(res["json"], dict) or "version" not in res["json"]:
            raise PreflightError(f"POST Annotations/FreeText failed: HTTP {res['status']} {res['body'][:300]}")
        rows = db.q("SELECT Id, Text, ScopeKey FROM CalendarFreeTexts WHERE Text = ?", (text,))
        if len(rows) != 1 or rows[0]["Id"] <= floor_ft:
            raise PreflightError(
                f"the instance reported the Free Text saved, but SM_DB ({db.db_path()}) holds {rows!r} - "
                "the harness is NOT reading the database the instance writes to")
    finally:
        db.fixture_write("DELETE FROM CalendarFreeTextRevisions WHERE Id > ?", (floor_rev,), label=label)
        db.fixture_write("DELETE FROM CalendarFreeTexts WHERE Id > ?", (floor_ft,), label=label)
    left = db.count("CalendarFreeTexts", "Text = ?", (text,))
    if left != 0:
        raise PreflightError(f"{left} QA- Free Text row(s) remain in SM_DB after the preflight's clean-up")
    return {"probe": "annotation", "noteId": rows[0]["Id"]}


# --------------------------------------------------------------------------------------------------
# Discovery
# --------------------------------------------------------------------------------------------------
def discover():
    """-> list of dicts {name, file, tags, run}. Raises on a test file that fails to import or lacks run(ctx)."""
    files = []
    for folder in (HERE, os.path.join(HERE, "tests")):
        if os.path.isdir(folder):
            files += [os.path.join(folder, f) for f in sorted(os.listdir(folder)) if f.startswith("test_") and f.endswith(".py")]
    found = []
    for path in files:
        stem = os.path.splitext(os.path.basename(path))[0]
        spec = importlib.util.spec_from_file_location(stem, path)
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        fn = getattr(mod, "run", None)
        if not callable(fn):
            raise ConfigError(f"{path} does not define run(ctx)")
        found.append({"name": getattr(mod, "NAME", stem), "stem": stem, "file": os.path.relpath(path, HERE),
                      "tags": tuple(getattr(mod, "TAGS", ())), "default": bool(getattr(mod, "DEFAULT", True)), "run": fn})
    return found


def select(tests, only, tags):
    """Apply --only / --tag. Without either, tests marked ``DEFAULT = False`` are left out."""
    out = []
    for t in tests:
        if not only and not tags and not t["default"]:
            continue
        names = {t["name"], t["stem"], t["stem"][5:] if t["stem"].startswith("test_") else t["stem"]}
        if only and not any(fnmatch.fnmatch(n, g) for g in only for n in names):
            continue
        if tags and not (set(tags) & set(t["tags"])):
            continue
        out.append(t)
    return out


# --------------------------------------------------------------------------------------------------
# Main
# --------------------------------------------------------------------------------------------------
def main(argv):
    ap = argparse.ArgumentParser(description="notes-excel E2E runner (isolated instance on 127.0.0.1:5199; lane N = 127.0.0.1:5200-N, N = 2..5)")
    ap.add_argument("--lane", metavar="1..5", help="which isolated instance (lane) to run against; default lane 1 (127.0.0.1:5199). The environment variable "
                                                   "SM_LANE does the same; when both are given they must agree. Lane N = 127.0.0.1:5200-N, own env file / DB copy / evidence root")
    ap.add_argument("--only", action="append", default=[], metavar="GLOB", help="run tests whose name matches this glob (repeatable)")
    ap.add_argument("--tag", action="append", default=[], metavar="NAME", help="run tests carrying this tag (repeatable)")
    ap.add_argument("--arg", action="append", default=[], metavar="KEY=VALUE", help="free-form input for the tests (ctx.args), repeatable")
    ap.add_argument("--list", action="store_true", help="list the selected tests and exit")
    ap.add_argument("--headed", action="store_true", help="show the browser window")
    args = ap.parse_args(argv)
    if args.lane is not None and str(args.lane).strip() != str(common.LANE):
        # only reachable when the option was NOT recognised by the early scan (an argparse abbreviation such as ``--la 2``) or main() was called
        # directly: ``common`` has already fixed its lane, so a different request cannot be honoured here
        print(f"CONFIG ERROR: --lane {args.lane} was not seen before the harness configuration was loaded (this process is lane {common.LANE}); "
              "write the option in full ('--lane 2') or set SM_LANE")
        return 3
    test_args = {}
    for item in args.arg:
        if "=" not in item:
            print(f"--arg expects KEY=VALUE, got {item!r}")
            return 3
        k, v = item.split("=", 1)
        test_args[k.strip()] = v

    try:
        tests = select(discover(), args.only, args.tag)
    except ConfigError as ex:
        print(f"CONFIG ERROR: {ex}")
        return 3
    if args.list:
        for t in tests:
            print(f"{t['name']:<28} {t['file']:<34} tags={','.join(t['tags']) or '-'}{'' if t['default'] else '  (not in the default selection)'}")
        return 0
    if not tests:
        print("No test matches the given --only/--tag filters.")
        return 1

    try:
        cfg = common.load_config()
    except ConfigError as ex:
        print(f"CONFIG ERROR: {ex}")
        return 3
    os.environ["SM_RUN_ID"] = common.run_id()  # child processes (set_switch.py, ...) share the evidence folder
    os.environ["SM_LANE"] = str(common.LANE)   # ... and the lane (they import common afresh)
    evid = common.evid_dir()
    if common.LANE != 1:
        print(f"LANE {common.LANE}: {cfg.base}  DB {cfg.db}  evidence {evid}")

    from playwright.sync_api import sync_playwright

    started = time.time()
    summary = {"runId": common.run_id(), "startedAt": time.strftime("%Y-%m-%dT%H:%M:%S"),
               "config": cfg.public_summary(), "filters": {"only": args.only, "tag": args.tag, "arg": sorted(test_args)},
               "preflight": None, "tests": [], "totals": {}}
    try:
        with open(common.SNAPSHOT_JSON, encoding="utf-8-sig") as f:
            summary["snapshot"] = json.load(f)
    except OSError:
        summary["snapshot"] = None  # no frozen snapshot recorded (a custom -SourceDb run)

    exit_code = 0
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=not args.headed)
        summary["browser"] = browser.version
        ctx = Ctx(cfg, pw, browser, test_args)
        try:
            ctx.current = "preflight"
            try:
                summary["preflight"] = preflight(ctx)
                print(f"PREFLIGHT ok in {summary['preflight']['elapsedSec']} s: QA- note {summary['preflight']['noteId']} "
                      f"written through the API, found in {cfg.db}, removed again.")
            except PreflightError as ex:
                summary["preflight"] = {"ok": False, "error": str(ex)}
                print(f"PREFLIGHT FAILED: {common.redact(str(ex))}")
                exit_code = 2
            finally:
                ctx.close_contexts()

            if exit_code == 0:
                for t in tests:
                    ctx.current = t["name"]
                    rec = {"name": t["name"], "file": t["file"], "tags": list(t["tags"])}
                    t0 = time.monotonic()
                    try:
                        result = t["run"](ctx)
                        rec["status"] = "passed"
                        rec["result"] = common.redact_obj(result) if isinstance(result, (dict, list)) else None
                    except Skip as ex:
                        rec["status"], rec["reason"] = "skipped", common.redact(str(ex))
                    except Inconclusive as ex:
                        rec["status"], rec["reason"] = "inconclusive", common.redact(str(ex))
                        rec["result"] = common.redact_obj(ex.result) if isinstance(ex.result, (dict, list)) else None
                    except AssertionError as ex:
                        rec["status"], rec["error"] = "failed", common.redact(f"{ex}\n{traceback.format_exc()}")
                    except Exception as ex:  # noqa: BLE001 - a test crash is reported, never swallowed
                        rec["status"], rec["error"] = "error", common.redact(f"{type(ex).__name__}: {ex}\n{traceback.format_exc()}")
                    finally:
                        ctx.close_contexts()
                    rec["seconds"] = round(time.monotonic() - t0, 1)
                    summary["tests"].append(rec)
                    print(f"[{rec['status'].upper():>7}] {t['name']} ({rec['seconds']} s)" + (f" - {rec.get('reason')}" if rec["status"] in ("skipped", "inconclusive") else ""))
                    if rec["status"] in ("failed", "error"):
                        print("          " + rec["error"].strip().splitlines()[-1][:300])
                        exit_code = 1
        finally:
            ctx.close_contexts()
            browser.close()

    counts = {k: sum(1 for t in summary["tests"] if t["status"] == k) for k in ("passed", "failed", "error", "skipped", "inconclusive")}
    summary["totals"] = counts
    summary["notes"] = ctx.notes
    for note in ctx.notes:
        print(f"NOTE: {note}")
    summary["finishedAt"] = time.strftime("%Y-%m-%dT%H:%M:%S")
    summary["elapsedSec"] = round(time.time() - started, 1)
    if exit_code == 0 and counts["inconclusive"]:
        print(f"{counts['inconclusive']} test(s) inconclusive (no verdict possible) - not green, not a failure: exit 4.")
        exit_code = 4
    if exit_code == 0 and counts["passed"] == 0:
        print("No test passed (all skipped?) - not green.")
        exit_code = 1
    summary["exitCode"] = exit_code
    path = common.write_json("summary", summary)
    print(f"SUMMARY {counts} exit={exit_code}  ->  {path}")
    return exit_code


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
