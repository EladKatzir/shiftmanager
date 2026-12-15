"""Capture the golden baselines - the build e02fd55 + the P0-ARC archive fixes (or a fresh capture of any build, to compare against them).

    python capture_baselines.py {golden|personas|axe|outputs|all} [--out PATH] [--compare] [--allow-dirty]

* Runs the preflight first (proves that the harness reads the database the instance writes to) and aborts on failure.
* **Every capture - committed or ``--out`` - must run on a FRESH copy of the frozen snapshot**, which is verified by comparing row counts
  with the snapshot (``assert_fresh_copy``). A comparison against the baselines is only meaningful when both sides went through the same
  states. ``--allow-dirty`` is the explicit opt-out for development experiments: it REQUIRES ``--out`` (it can never write the committed
  files), the file is marked ``freshCopy: false`` and ``--compare`` is refused; ``baselines.compare`` refuses such a file on either side.
* Without ``--out`` the files go to ``baseline/`` (``golden_e02fd55.json``, ``personas_e02fd55.json``, ``axe_e02fd55.json``,
  ``outputs_e02fd55/``) - allowed ONLY on the approved golden build (``baselines.GOLDEN_BUILD_SHA`` = the tip of the branch
  ``baselines.GOLDEN_BRANCH`` = e02fd55 + the P0-ARC archive fixes, exact full sha, clean) started with ``run_isolated.ps1 -Build <that sha>``.
  Plain e02fd55 is refused: its archive creation fails, so it would record the failure. Anything else (the new build, switch off, a
  re-capture to compare) needs ``--out`` (a file for one kind, a FOLDER for ``all``). ``--out`` must be an
  absolute Windows path with a drive letter that lies inside %TEMP% or the worktree (``common.resolve_out_path``: a POSIX-style
  ``/c/Users/...`` would land on ``C:/c/...``) and never inside the committed ``baseline/`` folder.
* ``all`` captures in the fixed order golden -> axe -> outputs -> personas, so two captures of the same build on two fresh
  copies pass through the same states. Outputs and personas depend on what the earlier captures left behind (notification texts,
  persona fixtures): compare them with ``all``, not kind by kind.
* ``--compare`` compares the fresh capture with the committed baseline right away (same logic as ``compare_baseline.py``): differences
  outside ``baseline/always_on_delta.json`` AND delta entries that matched nothing both fail.

Every capture works in the first CLEAN future window computed at run time (``db.clean_window``). The session ANCHOR (the first clean
week, computed once before the first capture) bounds the dates that count as run-derived; ``SM_WINDOW_SHIFT_WEEKS=n`` moves every window
n weeks later - the proof that the baselines do not depend on the run date. A capture that contains a ``_harnessError`` marker (a step of
the harness itself failed) is refused.

Every capture is also independent of the host's free disk space (HX-03, controller ruling R74): while a kind is captured, every browser
context drops the app's two disk-space system alerts ("WARNING: Disk space is low" / "CRITICAL: Disk space is critically low", English and
Hebrew) before any probe reads the page - see ``host_alerts.py``. Every other system alert stays. What was removed is recorded in the capture's
``meta.hostAlerts`` (``[]`` when the host showed none) and ``meta.hostAlertsContexts``.
"""
import argparse
import contextlib
import os
import sys
import time

import baselines
import common
import db
import host_alerts
import legacy_switch
import run_e2e
from common import ConfigError

CAPTURE_ORDER = ("golden", "axe", "outputs", "personas")


def _destination(kind, out, cfg, many, allow_dirty=False):
    if out:
        out = common.resolve_out_path(out)      # drive letter + inside %TEMP% or the worktree: never a path that Windows Python resolves on the drive root
        if common.is_inside(out, baselines.BASELINE_DIR):
            raise ConfigError(f"--out {out!r} lies inside the committed baseline folder: the committed files are written only by a capture WITHOUT --out "
                              f"on the golden build {baselines.GOLDEN_BRANCH} (which checks the build, -KeepDb and the fresh copy)")
        parent = os.path.dirname(out)
        if not os.path.isdir(parent):
            raise ConfigError(f"--out {out!r}: the parent folder {parent!r} does not exist (create it first)")
        if many:   # ``all``: --out is a folder that receives the default file names
            return os.path.join(out, os.path.basename(baselines.default_path(kind)))
        return out
    if allow_dirty:
        raise ConfigError("--allow-dirty needs --out: a capture on a copy that is not fresh must never become a committed baseline")
    if common.LANE != 1:
        raise ConfigError(f"refusing to overwrite the committed baselines from lane {common.LANE}: they are captured on lane 1 (the protocol of the golden build and "
                          "the fresh copy is a lane-1 protocol, and two lanes must not write the same files). A lane-" + str(common.LANE) + " capture needs --out.")
    if not baselines.is_golden_build(cfg.build_sha, cfg.raw.get("buildDirty")):
        raise ConfigError(
            f"refusing to overwrite the committed baselines: the running build is "
            f"{(cfg.build_sha or '?')[:10]}{'+dirty' if cfg.raw.get('buildDirty') else ''}, the approved golden build is "
            f"{baselines.GOLDEN_BUILD_SHA[:10]} (branch {baselines.GOLDEN_BRANCH} = e02fd55 + the P0-ARC archive fixes; plain e02fd55 is refused: "
            "its archive creation fails, so a baseline captured there would record the failure). "
            f"Start the golden build with: run_isolated.ps1 -Build {baselines.GOLDEN_BUILD_SHA} (no -KeepDb), or pass --out for a comparison capture.")
    if cfg.raw.get("keepDb"):
        raise ConfigError("the instance was started with -KeepDb: a golden must come from a FRESH copy of the frozen snapshot")
    return baselines.default_path(kind)


def assert_fresh_copy(cfg):
    """A capture must start from an UNTOUCHED copy of the frozen snapshot: compare row counts of the tables the captures write to
    with the snapshot the copy was made from (the preflight adds and removes one note - net zero)."""
    baselines.assert_fresh_copy(
        cfg, restart_hint=f"Restart with run_isolated.ps1 (no -KeepDb; -Build {baselines.GOLDEN_BUILD_SHA} for the golden build), "
                          "or pass --allow-dirty for a development experiment.")


def capture_kind(kind, ctx, anchor, fresh):
    """-> ``(baseline dict, window)`` for one kind (outputs: the baseline whose ``data`` holds every section). The browser contexts of the
    capture drop the host's disk-space alerts (``host_alerts``); ``meta.hostAlerts`` says what was dropped."""
    with host_alerts.exclude_disk_alerts() as host:
        baseline, window = _capture_kind(kind, ctx, anchor, fresh)
    baseline["meta"].update(host.meta_fields())
    return baseline, window


def _capture_kind(kind, ctx, anchor, fresh):
    meta_extra = {"freshCopy": fresh}
    if kind == "personas":
        import persona_matrix
        from fixtures import bv11_fixtures
        window = db.clean_window(weeks=2)
        nctx = baselines.NormCtx.for_run(window.start, anchor, ctx.cfg)
        fixtures = bv11_fixtures.ensure_all(ctx.browser, window)
        matrix = persona_matrix.run_matrix(ctx.browser, window)
        baselines.assert_no_harness_errors(matrix, kind)
        meta_extra.update(fixtures="bv11_fixtures", fixtureFacts=baselines.normalize(fixtures, nctx))
        return baselines.make_baseline(kind, baselines.normalize(matrix, nctx), window, nctx, meta_extra), window
    if kind == "golden":
        import golden_scenarios
        window = db.clean_window(weeks=3)
        nctx = baselines.NormCtx.for_run(window.start, anchor, ctx.cfg)
        data = golden_scenarios.capture(ctx, window)
        probe_meta = data.pop("_meta", None)       # what a probe chose from the run date (the bv08 month): evidence in meta, never compared
        baselines.assert_no_harness_errors(data, kind)
        if probe_meta:
            meta_extra["probeChoices"] = probe_meta
        return baselines.make_baseline(kind, baselines.normalize(data, nctx), window, nctx, meta_extra), window
    if kind == "axe":
        import axe_views
        window = db.clean_window(weeks=2)
        nctx = baselines.NormCtx.for_run(window.start, anchor, ctx.cfg)
        data = axe_views.capture(ctx, window)
        info = data.pop("_informational", None)     # depends on the data of the day: evidence in meta, never compared
        baselines.assert_no_harness_errors(data, kind)
        meta_extra["informational"] = baselines.normalize(info, nctx)
        return baselines.make_baseline(kind, baselines.normalize(data, nctx), window, nctx, meta_extra), window
    if kind == "outputs":
        import output_probes
        window = db.clean_window(weeks=3)
        nctx = baselines.NormCtx.for_run(window.start, anchor, ctx.cfg)
        data = output_probes.capture(ctx, window)
        baselines.assert_no_harness_errors(data, kind)
        return baselines.make_baseline(kind, baselines.normalize(data, nctx), window, nctx, meta_extra), window
    raise ValueError(kind)


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("kind", choices=list(baselines.KINDS) + ["all"])
    ap.add_argument("--out", help="destination file (folder for 'all' / 'outputs'); required unless this is the clean golden build (e02fd55 + P0-ARC)")
    ap.add_argument("--compare", action="store_true", help="compare the fresh capture with the committed baseline")
    ap.add_argument("--allow-dirty", action="store_true", help="development only: do not require a fresh copy (file marked freshCopy=false; no --compare)")
    args = ap.parse_args(argv)
    if args.allow_dirty and args.compare:
        print("--compare needs a fresh copy; it cannot be combined with --allow-dirty")
        return 3

    try:
        cfg = common.load_config()
        kinds = list(CAPTURE_ORDER) if args.kind == "all" else [args.kind]
        dests = {k: _destination(k, args.out, cfg, args.kind == "all", args.allow_dirty) for k in kinds}
        if not args.allow_dirty:
            assert_fresh_copy(cfg)
        common.get_password()
        baselines.snapshot_sha256(cfg)
        host_alerts.patterns()               # the disk-alert matchers come from the checkout's .resx files: an unreadable file fails HERE
        common.window_shift_weeks()          # validates SM_WINDOW_SHIFT_WEEKS before anything runs
    except ConfigError as ex:
        print(f"CONFIG ERROR: {ex}")
        return 3
    os.environ["SM_RUN_ID"] = common.run_id()
    if common.window_shift_weeks():
        print(f"NOTE: SM_WINDOW_SHIFT_WEEKS={common.window_shift_weeks()}: every window is moved that many weeks later (date-independence proof)")

    from playwright.sync_api import sync_playwright
    exit_code = 0
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        ctx = run_e2e.Ctx(cfg, pw, browser)
        stack = contextlib.ExitStack()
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

            # FX-6: the baselines are the LEGACY surface (switch off). The release seed ships FF_CALENDAR_ANNOTATIONS ON, so it is switched off for
            # the captures and put back when this run ends (a database without the flag - the golden build - is left alone; see legacy_switch.py).
            stack.enter_context(legacy_switch.switch_off(ctx))
            anchor = db.first_clean_week(weeks=1)        # the session's first clean week: dates before it are frozen snapshot values
            print(f"session anchor (first clean future week): {anchor}")
            for kind in kinds:
                ctx.current = f"capture_{kind}"
                t0 = time.monotonic()
                try:
                    fresh, window = capture_kind(kind, ctx, anchor, not args.allow_dirty)
                finally:
                    ctx.close_contexts()
                dest = dests[kind]
                if kind == "outputs":
                    import output_probes
                    written = output_probes.write_files(dest, fresh)
                    print(f"[{kind}] {len(written)} file(s) -> {dest}  window {window.start}  ({time.monotonic() - t0:.0f} s)")
                else:
                    baselines.save_json(dest, fresh)
                    print(f"[{kind}] -> {dest}  window {window.start}  ({time.monotonic() - t0:.0f} s)")
                excluded = fresh["meta"].get("hostAlerts") or []
                print(f"  host disk-space alerts excluded (HX-03): {sum(e['count'] for e in excluded)} in {fresh['meta'].get('hostAlertsContexts')} context(s)")
                for e in excluded:
                    print(f"    {e['count']} x {e['key']}: {e['text']}")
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
                    print(f"  --compare: {len(res['unlisted'])} unlisted difference(s), {len(res['listed'])} covered by the always-on delta, "
                          f"{len(res['unused'])} unused delta entr{'y' if len(res['unused']) == 1 else 'ies'}")
                    for d in res["unlisted"][:60]:
                        print(baselines.format_diff(d))
                    for e in res["unused"]:
                        print(f"  unused always-on delta entry: {e['id']} ({e['path']})")
                    if res["unlisted"] or res["unused"]:
                        exit_code = 1
        finally:
            try:
                # puts the switch back; it needs the browser, so before the browser is closed. The error in flight (if any) goes to the stack, so a
                # failed restore is recorded and printed and never replaces the capture's own error (review FX-6 M-6).
                legacy_switch.close_stack(stack, ctx, sys.exc_info())
            finally:
                ctx.close_contexts()
                browser.close()
    for note in ctx.notes:
        print(f"NOTE: {note}")
    return exit_code


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
