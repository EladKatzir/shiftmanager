"""Capture the e02fd55 baselines (or a fresh capture of any build, to compare against them).

    python capture_baselines.py {golden|personas|axe|outputs|all} [--out PATH] [--compare]

* Runs the preflight first (proves that the harness reads the database the instance writes to) and aborts on failure.
* Without ``--out`` the files go to ``baseline/`` (``golden_e02fd55.json``, ``personas_e02fd55.json``, ``axe_e02fd55.json``,
  ``outputs_e02fd55/``) - allowed ONLY on a clean ``e02fd55`` build started with ``run_isolated.ps1 -Build e02fd55`` from a
  fresh copy of the frozen snapshot (verified by row counts against the snapshot). Anything else (the new build, switch off,
  a re-capture to compare) needs ``--out`` (a file for one kind, a FOLDER for ``all``).
* ``all`` captures in the fixed order golden -> axe -> outputs -> personas, so two captures of the same build on two fresh
  copies pass through the same states.
* ``--compare`` compares the fresh capture with the committed baseline right away (same logic as ``compare_baseline.py``).

Every capture works in the first CLEAN future window computed at run time (``db.clean_window``), normalizes ids / timestamps /
dates and stores the SHA-256 of the frozen snapshot it ran on.
"""
import argparse
import os
import sys
import time

import baselines
import common
import db
import run_e2e
from common import ConfigError

GOLDEN_SHA_PREFIX = "e02fd55"
CAPTURE_ORDER = ("golden", "axe", "outputs", "personas")


def _destination(kind, out, cfg, many):
    if out:
        if many:   # ``all``: --out is a folder that receives the default file names
            return os.path.join(out, os.path.basename(baselines.default_path(kind)))
        return out
    if not (cfg.build_sha or "").startswith(GOLDEN_SHA_PREFIX) or cfg.raw.get("buildDirty"):
        raise ConfigError(
            f"refusing to overwrite the committed {GOLDEN_SHA_PREFIX} baselines: the running build is "
            f"{(cfg.build_sha or '?')[:10]}{'+dirty' if cfg.raw.get('buildDirty') else ''}. "
            "Start the golden build (run_isolated.ps1 -Build e02fd55) or pass --out for a comparison capture.")
    if cfg.raw.get("keepDb"):
        raise ConfigError("the instance was started with -KeepDb: a golden must come from a FRESH copy of the frozen snapshot")
    return baselines.default_path(kind)


def assert_fresh_copy(cfg):
    """A committed golden must come from an UNTOUCHED copy of the frozen snapshot: compare row counts of the tables the
    captures write to with the snapshot the copy was made from (the preflight adds and removes one note - net zero)."""
    src = cfg.raw.get("sourceDb")
    if not src or not os.path.exists(src):
        raise ConfigError(f"cannot verify the copy is fresh: the source snapshot {src!r} is not readable")
    tables = ("Users", "Grants", "Companies", "Molecules", "ShiftInstances", "ShiftAssignments", "Chores", "OnDuties",
              "TimeOffRequests", "CalendarDayNotes", "CalendarTextEntries", "DraftSessions", "ApiKeys", "Projects")
    drift = {}
    for t in tables:
        was = db.immutable_scalar(src, f'SELECT COUNT(*) FROM "{t}"')
        now = db.scalar(f'SELECT COUNT(*) FROM "{t}"', (), None)
        if was != now:
            drift[t] = (was, now)
    if drift:
        raise ConfigError(
            "the isolated DB is not a fresh copy of the frozen snapshot any more (table: snapshot -> now) "
            f"{drift}. Restart with run_isolated.ps1 -Build {GOLDEN_SHA_PREFIX} (no -KeepDb) before capturing a committed baseline.")


def capture_kind(kind, ctx):
    """-> ``(baseline_dict_or_None, window)``; ``outputs`` returns its own file set (see ``output_probes``)."""
    if kind == "personas":
        import persona_matrix
        from fixtures import bv11_fixtures
        window = db.clean_window(weeks=2)
        fixtures = bv11_fixtures.ensure_all(ctx.browser, window)
        matrix = persona_matrix.run_matrix(ctx.browser, window)
        return baselines.make_baseline("personas", baselines.normalize(matrix, window.start), window.start,
                                       {"fixtures": "bv11_fixtures", "fixtureFacts": baselines.normalize(fixtures, window.start)}), window
    if kind == "golden":
        import golden_scenarios
        window = db.clean_window(weeks=3)
        data = golden_scenarios.capture(ctx, window)
        return baselines.make_baseline("golden", baselines.normalize(data, window.start), window.start), window
    if kind == "axe":
        import axe_views
        window = db.clean_window(weeks=2)
        data = axe_views.capture(ctx, window)
        info = data.pop("_informational", None)     # depends on the data of the day: evidence in meta, never compared
        return baselines.make_baseline("axe", baselines.normalize(data, window.start), window.start,
                                       {"informational": baselines.normalize(info, window.start)}), window
    if kind == "outputs":
        import output_probes
        window = db.clean_window(weeks=3)
        return output_probes.capture(ctx, window), window
    raise ValueError(kind)


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("kind", choices=list(baselines.KINDS) + ["all"])
    ap.add_argument("--out", help="destination file (folder for 'outputs'); required unless this is the clean e02fd55 build")
    ap.add_argument("--compare", action="store_true", help="compare the fresh capture with the committed baseline")
    args = ap.parse_args(argv)

    try:
        cfg = common.load_config()
        kinds = list(CAPTURE_ORDER) if args.kind == "all" else [args.kind]
        dests = {k: _destination(k, args.out, cfg, args.kind == "all") for k in kinds}
        if not args.out:
            assert_fresh_copy(cfg)
        common.get_password()
        baselines.snapshot_sha256(cfg)
    except ConfigError as ex:
        print(f"CONFIG ERROR: {ex}")
        return 3
    os.environ["SM_RUN_ID"] = common.run_id()

    from playwright.sync_api import sync_playwright
    exit_code = 0
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        ctx = run_e2e.Ctx(cfg, pw, browser)
        try:
            ctx.current = "preflight"
            try:
                pf = run_e2e.preflight(ctx)
                print(f"PREFLIGHT ok in {pf['elapsedSec']} s")
            except run_e2e.PreflightError as ex:
                print(f"PREFLIGHT FAILED: {common.redact(str(ex))}")
                return 2
            finally:
                ctx.close_contexts()

            for kind in kinds:
                ctx.current = f"capture_{kind}"
                t0 = time.monotonic()
                try:
                    result, window = capture_kind(kind, ctx)
                finally:
                    ctx.close_contexts()
                dest = dests[kind]
                if kind == "outputs":
                    written = result["write"](dest)
                    print(f"[{kind}] {len(written)} file(s) -> {dest}  window {window.start}  ({time.monotonic() - t0:.0f} s)")
                    fresh = result["baseline"]
                else:
                    baselines.save_json(dest, result)
                    print(f"[{kind}] -> {dest}  window {window.start}  ({time.monotonic() - t0:.0f} s)")
                    fresh = result
                if args.compare:
                    committed = baselines.default_path(kind)
                    if kind == "outputs":
                        committed = os.path.join(committed, "outputs.json")
                    if not os.path.exists(committed):
                        print(f"  --compare: {committed} does not exist")
                        exit_code = 1
                        continue
                    try:
                        res = baselines.compare(baselines.load_json(committed), fresh)
                    except baselines.SnapshotMismatch as ex:
                        print(f"  --compare REFUSED: {ex}")
                        exit_code = 1
                        continue
                    print(f"  --compare: {len(res['unlisted'])} unlisted difference(s), {len(res['listed'])} covered by the always-on delta")
                    for d in res["unlisted"][:60]:
                        print(baselines.format_diff(d))
                    exit_code = exit_code or (1 if res["unlisted"] else 0)
        finally:
            ctx.close_contexts()
            browser.close()
    return exit_code


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
