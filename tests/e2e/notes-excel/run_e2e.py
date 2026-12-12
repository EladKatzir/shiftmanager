"""Plain-Python E2E runner for the notes-excel harness (no pytest).

    python tests\\e2e\\notes-excel\\run_e2e.py [--only GLOB]... [--tag NAME]... [--list] [--headed]

Order of events
  1. PREFLIGHT - proves the DB wiring before any test runs:
       * sm-notes-env.json is valid; SM_DB equals the connection string the instance was started with;
       * the recorded PID is the process LISTENING on 127.0.0.1:5199 and /Auth/Login answers 200;
       * a ``QA-`` day note written through the instance's own API (POST /Api/Calendar/QuickAddDayNote) appears
         in SM_DB (read ``mode=ro``) and is removed again through the API (and is gone from SM_DB).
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

from playwright.sync_api import Error as PlaywrightError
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
    """Prove that the instance answering on :5199 reads and writes SM_DB. Raises PreflightError otherwise.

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
    note_id = None
    context, page = ctx.login(common.DEFAULT_PERSONA)
    try:
        ui.goto_actor_page(page, f"?Start={common.iso(week)}&Mode=shift")
        pcfg = page.evaluate("() => window.CalendarPageConfig || null")
        if not pcfg or not pcfg.get("moleculeId"):
            raise PreflightError(f"{common.DEFAULT_PERSONA} has no molecule calendar (CalendarPageConfig={pcfg})")
        body = {"date": common.iso(week), "text": text, "moleculeId": pcfg["moleculeId"],
                "jobTypeId": pcfg.get("jobTypeId"), "tabId": None}
        res = ui.api_post(page, "/Api/Calendar/QuickAddDayNote", body)
        if res["status"] != 200 or not res["json"] or not res["json"].get("success"):
            raise PreflightError(f"QuickAddDayNote failed: HTTP {res['status']} {res['body'][:300]}")
        note_id = res["json"]["dayNoteId"]

        rows = db.q("SELECT Id, Text, MoleculeId FROM CalendarDayNotes WHERE Text = ?", (text,))
        if len(rows) != 1 or rows[0]["Id"] != note_id:
            raise PreflightError(
                f"the instance reported note {note_id} saved, but SM_DB ({cfg.db}) holds {rows!r} - "
                "the harness is NOT reading the database the instance writes to")
    finally:
        # Always try to remove what we created, even when an assertion above failed. A failing cleanup must not
        # replace the failure that brought us here, so it is recorded instead of raised.
        removed = None
        if note_id is not None:
            try:
                res = ui.api_post(page, "/Api/Calendar/DeleteDayNote", {"noteId": note_id})
                removed = res["status"]
            except Exception as cleanup_ex:  # noqa: BLE001 - reported below / by the original error
                removed = f"cleanup raised {type(cleanup_ex).__name__}"
        ctx.close_context(context, "preflight")

    if removed != 200:
        raise PreflightError(f"DeleteDayNote answered HTTP {removed}; the QA- note {note_id} may remain in SM_DB")
    left = db.count("CalendarDayNotes", "Text = ?", (text,))
    if left != 0:
        raise PreflightError(f"{left} QA- row(s) remain in SM_DB after DeleteDayNote")

    return {"ok": True, "elapsedSec": round(time.monotonic() - t0, 1), "pid": alive["pid"],
            "latestMigration": migration, "noteId": note_id, "wroteAndReadBack": True, "removed": True,
            "persona": common.DEFAULT_PERSONA, "date": common.iso(week)}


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
    ap = argparse.ArgumentParser(description="notes-excel E2E runner (isolated instance on 127.0.0.1:5199)")
    ap.add_argument("--only", action="append", default=[], metavar="GLOB", help="run tests whose name matches this glob (repeatable)")
    ap.add_argument("--tag", action="append", default=[], metavar="NAME", help="run tests carrying this tag (repeatable)")
    ap.add_argument("--arg", action="append", default=[], metavar="KEY=VALUE", help="free-form input for the tests (ctx.args), repeatable")
    ap.add_argument("--list", action="store_true", help="list the selected tests and exit")
    ap.add_argument("--headed", action="store_true", help="show the browser window")
    args = ap.parse_args(argv)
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
    evid = common.evid_dir()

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
