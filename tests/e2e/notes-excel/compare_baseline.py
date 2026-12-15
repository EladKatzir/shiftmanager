"""Compare a fresh capture with a committed baseline and print ONLY the differences the always-on delta does not list.

    python compare_baseline.py GOLDEN.json CURRENT.json [--delta baseline\\always_on_delta.json] [--show-listed] [--allow-unused]
    python compare_baseline.py baseline\\outputs_e02fd55 CURRENT_DIR          (the ``outputs`` kind: two folders)
    python compare_baseline.py --selftest                                    (offline proof of the rules, no instance needed)

* Refuses (exit 3) to compare files captured from DIFFERENT frozen snapshots (``meta.snapshotSha256``) or of different kinds
  (re-capturing means a new snapshot AND new goldens, explicitly), and a file whose ``meta.freshCopy`` is false (a development capture
  made with ``--allow-dirty`` on a copy that was not fresh).
* The comparison is on the normalized ``data`` only. What the normalizer masks - and, as important, what it never touches - is
  described in ``baselines.py``: run-derived timestamps / dates and ids created during the run are masked, stable values of the frozen
  snapshot are not. ``--selftest`` proves it by normalizing the same capture under several run dates.
* ``baseline/always_on_delta.json`` lists the differences that are INTENDED because a task ships always on (P0-01..04,
  P0-07..09, P0-11, P0-10's translation fixes). It is validated strictly (id / task / kind / path / reason, no catch-all path) and each
  task adds its own entries. **A delta entry that matches no difference is an error** (exit 1): either the intended change did not happen or the
  baseline moved; ``--allow-unused`` is for exploratory runs only.

Exit codes: 0 no unlisted difference and no unused entry, 1 otherwise, 3 refused / bad input.
"""
import argparse
import contextlib
import datetime
import os
import sys

import baselines
import common
from common import ConfigError


def _load(path):
    """A baseline file, or the ``outputs.json`` index inside a baseline folder."""
    if os.path.isdir(path):
        path = os.path.join(path, "outputs.json")
    return baselines.load_json(path)


# --------------------------------------------------------------------------------------------------------------------------
# self-test
# --------------------------------------------------------------------------------------------------------------------------
FROZEN_LAST_DATA_DAY = datetime.date(2026, 11, 4)        # the real frozen snapshot's last dated row
FROZEN_LATE_ROWS = (datetime.date(2026, 11, 3), FROZEN_LAST_DATA_DAY)   # the real snapshot's two shift instances after the first clean week


def _first_clean_sunday(today, frozen_rows=FROZEN_LATE_ROWS):
    """What ``db.first_clean_week(weeks=1)`` yields for a run on ``today``: the first Sunday on/after ``future_week_start`` whose week holds no
    frozen row. For a run on 2026-10-18 that is 2026-10-25 - a week BEFORE the snapshot's last rows (the real situation the anchor is in)."""
    w = common.future_week_start(7, today)
    while any(w <= r < w + datetime.timedelta(days=7) for r in frozen_rows):
        w += datetime.timedelta(days=7)
    return w


def _fake_capture(today, session_offset_weeks=3):
    """The SAME logical capture as produced on run date ``today``: every run-derived value follows the date, every frozen value does not.
    -> ``(raw_data, NormCtx)``. ``session_offset_weeks``: this capture's window lies that many weeks after the session's first window (an
    earlier capture of the same session happened there)."""
    anchor = _first_clean_sunday(today)
    # the session's first WINDOW (db.clean_window) needs consecutive clean weeks: it starts after the snapshot's last row
    first_window = max(anchor, common.week_start(FROZEN_LAST_DATA_DAY) + datetime.timedelta(days=7))
    w = first_window + datetime.timedelta(weeks=session_offset_weeks)
    now = datetime.datetime.combine(today, datetime.time(14, 5, 9))
    run_start = now - datetime.timedelta(minutes=40)
    d = lambda n: w + datetime.timedelta(days=n)     # noqa: E731
    earlier = first_window + datetime.timedelta(days=3)    # a date of an EARLIER capture of the same session (notification text)
    stamp = now.strftime("%Y-%m-%dT%H:%M:%S.%f")[:-3] + "Z"
    raw = {
        "windowDates": [d(0).isoformat(), d(13).isoformat()],
        "url": f"/Calendar/Shifts?Start={d(0)}&Mode=user",
        "header": f"Name People Sunday {d(0):%d/%m} Monday {d(1):%d/%m}",
        "notification": f"Shift on {d(3):%b %d, %Y} and {d(10):%b %d, %Y}; earlier capture {earlier:%b %d, %Y}",
        "scheduled": f"{d(2).isoformat()}T08:00:00",
        "ics": f"DTSTART;VALUE=DATE:{d(4):%Y%m%d}\r\nDTSTAMP:{now:%Y%m%dT%H%M%S}Z",
        "runStamp": stamp,
        "fileName": f"archive_import_1_{now:%Y%m%d_%H%M%S}.zip",
        "created": {"id": 900 + today.toordinal() % 50, "createdAt": stamp, "date": d(2).isoformat(), "dayNoteId": 40 + today.toordinal() % 7},
        "createdByWindowDate": {"Id": 700 + today.toordinal() % 9, "WorkDate": d(5).isoformat()},
        "requestText": f"approved request #{300 + today.toordinal() % 11} (Vacation)",
        # a message that embeds the isolated PUBLISH FOLDER, which is named after the build under test (here: a "different build" per run date)
        # and the user profile of the machine. The text is the archive-creation failure of plain e02fd55 (fixed by P0-ARC, so no current build
        # prints it): it stays as the normalizer fixture because it is a real message with both kinds of machine-specific path in it
        "archiveMessage": ("Archive creation failed: The process cannot access the file "
                           f"'C:\\Users\\someone\\AppData\\Local\\Temp\\sm-notes-pub-{today.toordinal():07x}\\Archives\\archive_import_1_{now:%Y%m%d_%H%M%S}.zip'."),
        # --- frozen snapshot values: identical whatever the run date, and they must come out untouched ---
        "frozen": {
            "id": 12, "Id": 31, "createdAt": "2026-07-15 01:38:46.7913625", "date": "2026-07-18", "cutoff": FROZEN_LAST_DATA_DAY.isoformat(),
            "lateRows": [{"WorkDate": FROZEN_LATE_ROWS[0].isoformat()}, {"workDate": FROZEN_LATE_ROWS[1].isoformat()}],
            "horizon": (FROZEN_LAST_DATA_DAY + datetime.timedelta(days=1)).isoformat(),
            "lateText": f"Shift on {FROZEN_LATE_ROWS[0]:%b %d, %Y}",
            "hireDate": "2020-05-01", "text": "Jul 20, 2026 and Sunday 05/07", "ts": "2026-10-15T07:33:57Z", "userId": 74,
        },
    }
    return raw, baselines.NormCtx(w, anchor, run_start, frozen_end=FROZEN_LAST_DATA_DAY)


@contextlib.contextmanager
def _lane_pinned(lane):
    """HX-04: run a block as ``lane`` whatever ``SM_LANE`` the self-test was started under (``common.LANE`` is fixed at import; the capture destination reads it)."""
    saved = common.LANE
    common.LANE = lane
    try:
        yield
    finally:
        common.LANE = saved


def selftest():
    def mk(sha, data, kind="golden"):
        return {"meta": {"kind": kind, "snapshotSha256": sha, "buildRef": "x", "capturedAt": "t"}, "data": data}

    def entry(**kw):
        e = {"id": "t1", "task": "T", "kind": "golden", "path": "/views/a/rows", "reason": "r"}
        e.update(kw)
        return e

    # --- 1. comparison rules -----------------------------------------------------------------------------------------------
    base = mk("aaa", {"views": {"a": {"rows": 8, "chips": ["x", "y"]}}, "n": 1})
    none = {"format": 1, "entries": []}
    same = baselines.compare(base, mk("aaa", {"views": {"a": {"rows": 8, "chips": ["x", "y"]}}, "n": 1}), none)
    assert same["total"] == 0 and not same["unlisted"], same
    for other, what in ((mk("bbb", base["data"]), "snapshot hash"), (mk("aaa", base["data"], kind="personas"), "kind")):
        try:
            baselines.compare(base, other, none)
            raise AssertionError(f"a different {what} must be refused")
        except baselines.SnapshotMismatch:
            pass
    changed = mk("aaa", {"views": {"a": {"rows": 9, "chips": ["x"]}}, "n": 1, "extra": True})
    res = baselines.compare(base, changed, none)
    assert {d["path"] for d in res["unlisted"]} == {"/views/a/rows", "/views/a/chips/1", "/extra"}, res["unlisted"]
    delta = {"format": 1, "entries": [
        entry(id="t1", path="/views/*/rows", change="changed", old=8, new=9),
        entry(id="t2", kind="golden", path="/views/a/chips/*", change="removed"),
        entry(id="t3", kind="axe", path="/extra/more", change="added"),            # wrong kind: must not match and must not be reported for golden
        entry(id="t4", path="/never/seen/*")]}
    baselines.validate_delta(delta)
    res = baselines.compare(base, changed, delta)
    assert [d["path"] for d in res["unlisted"]] == ["/extra"], res["unlisted"]
    assert {d["path"] for d in res["listed"]} == {"/views/a/rows", "/views/a/chips/1"}
    assert {e["id"] for e in res["unused"]} == {"t4"}, res["unused"]                   # unused entries are reported (and fail the CLI)
    wrong_value = {"format": 1, "entries": [entry(id="w", path="/views/a/rows", old=7)]}
    assert baselines.compare(base, changed, wrong_value)["unlisted"], "an entry whose old value differs must not match"

    # --- 2. strict validation of the always-on delta ----------------------------------------------------------------------
    for bad, why in ((entry(path="/*"), "catch-all path"), (entry(path="/views/*"), "one literal segment only"), (entry(path="/*/a/*"), "one literal segment only"),
                     (entry(path="views/a/rows"), "not rooted"),
                     (entry(kind="*"), "kind *"), (entry(kind="nope"), "unknown kind"), (entry(reason=""), "empty reason"),
                     (entry(change="sometimes"), "unknown change"), ({k: v for k, v in entry().items() if k != "task"}, "missing task")):
        try:
            baselines.validate_delta({"format": 1, "entries": [bad]})
            raise AssertionError(f"delta entry must be rejected: {why}")
        except ConfigError:
            pass
    try:
        baselines.validate_delta({"format": 1, "entries": [entry(id="d"), entry(id="d", path="/views/a/chips")]})
        raise AssertionError("duplicate ids must be rejected")
    except ConfigError:
        pass

    # --- 3. harness-error markers are refused ------------------------------------------------------------------------------
    assert baselines.find_harness_errors({"a": [{"x": 1}, {"b": {baselines.HARNESS_ERROR_KEY: "boom"}}], "error": "an app error field"}) == ["/a/1/b/_harnessError: boom"]

    # --- 4. clock shift: the SAME capture, run on different days, normalizes to the same data ------------------------------
    # Run dates: a Sunday, the days around the end of the frozen data (2026-11-04), a Sunday after it, and far-away dates.
    todays = [datetime.date(2026, 10, 18), datetime.date(2026, 11, 1), datetime.date(2026, 11, 2), datetime.date(2026, 11, 8),
              datetime.date(2026, 11, 15), datetime.date(2027, 2, 14), datetime.date(2027, 7, 4)]
    assert {t.weekday() for t in todays} >= {6}, "the list must contain Sundays"
    results = {}
    for t in todays:
        raw, nctx = _fake_capture(t)
        results[t] = baselines.normalize(raw, nctx)
    ref = results[todays[0]]
    for t, got in results.items():
        diffs = baselines.diff_data(ref, got)
        assert not diffs, f"normalizing the same capture under today={t} differs from today={todays[0]}: {diffs[:3]}"
    f = ref["frozen"]
    assert f["createdAt"] == "2026-07-15 01:38:46.7913625" and f["date"] == "2026-07-18" and f["cutoff"] == "2026-11-04" and f["hireDate"] == "2020-05-01", f
    assert f["id"] == 12 and f["Id"] == 31 and f["userId"] == 74, f                   # seeded ids stay
    assert f["lateRows"] == [{"WorkDate": "2026-11-03"}, {"workDate": "2026-11-04"}] and f["lateText"] == "Shift on Nov 03, 2026", f
    assert f["horizon"] == "2026-11-05", f                                          # the archive cutoff derived from the snapshot stays literal
    assert f["text"] == "Jul 20, 2026 and Sunday 05/07" and f["ts"] == "2026-10-15T07:33:57Z", f      # frozen text dates / stamps stay
    assert ref["created"]["id"] == "<id>" and ref["created"]["dayNoteId"] == "<id>" and ref["created"]["createdAt"] == "<ts>", ref["created"]
    assert ref["createdByWindowDate"]["Id"] == "<id>" and ref["createdByWindowDate"]["WorkDate"] == "W+5", ref["createdByWindowDate"]
    assert ref["windowDates"] == ["W+0", "W+13"] and ref["url"].endswith("Start=W+0&Mode=user"), ref
    assert ref["header"].endswith("Sunday W+0 Monday W+1") and ref["scheduled"] == "W+2T08:00:00", ref
    assert ref["notification"] == "Shift on W+3 and W+10; earlier capture W-18", ref["notification"]
    assert ref["requestText"] == "approved request #<id> (Vacation)" and ref["fileName"] == "archive_import_1_<stamp>.zip", ref
    assert ref["archiveMessage"] == ("Archive creation failed: The process cannot access the file "
                                     "'<profile>\\AppData\\Local\\Temp\\sm-notes-pub-<build>\\Archives\\archive_import_1_<stamp>.zip'."), ref["archiveMessage"]
    # the publish folder name: the default folder and any short sha become the same placeholder; only a whole path segment is masked
    raw, nctx = _fake_capture(todays[0])
    norm = lambda s: baselines.normalize_text(s, nctx)   # noqa: E731
    pub = baselines.PUB_FOLDER_PLACEHOLDER
    for given, want in (
            ("C:\\Temp\\sm-notes-pub-e02fd55\\Archives\\a.zip", f"C:\\Temp\\{pub}\\Archives\\a.zip"),          # -Build e02fd55
            ("C:\\Temp\\sm-notes-pub-edcbe6d\\Archives\\a.zip", f"C:\\Temp\\{pub}\\Archives\\a.zip"),          # another build: same placeholder
            ("C:\\Temp\\sm-notes-pub-1234567\\Archives", f"C:\\Temp\\{pub}\\Archives"),                       # an all-digit sha is not mistaken for a date
            ("C:\\Temp\\sm-notes-pub\\Archives\\a.zip", f"C:\\Temp\\{pub}\\Archives\\a.zip"),                   # the current-checkout folder
            ("C:/Temp/sm-notes-pub-e02fd55/Archives", f"C:/Temp/{pub}/Archives"),                              # forward slashes
            ("C:\\Temp\\sm-notes-pub-e02fd55", f"C:\\Temp\\{pub}"),                                            # at the end of the string
            ("C:\\Temp\\sm-notes-pub-e02fd55-l2\\Archives\\a.zip", f"C:\\Temp\\{pub}\\Archives\\a.zip"),   # HX-04: lane 2's publish folder (-Build)
            ("C:\\Temp\\sm-notes-pub-l2\\Archives\\a.zip", f"C:\\Temp\\{pub}\\Archives\\a.zip"),           # HX-04: lane 2, current checkout
            ("C:/Temp/sm-notes-pub-edcbe6d-l2/Archives", f"C:/Temp/{pub}/Archives"),                          # HX-04: lane 2, forward slashes
            ("C:\\Temp\\sm-notes-pub-e02fd55-l2x\\a", "C:\\Temp\\sm-notes-pub-e02fd55-l2x\\a"),                 # HX-04: not a lane suffix
            ("C:\\Temp\\sm-notes-pub-e02fd55-l3\\Archives\\a.zip", f"C:\\Temp\\{pub}\\Archives\\a.zip"),   # PT-S0: lane 3's publish folder (-Build)
            ("C:\\Temp\\sm-notes-pub-l4\\Archives\\a.zip", f"C:\\Temp\\{pub}\\Archives\\a.zip"),           # PT-S0: lane 4, current checkout
            ("C:/Temp/sm-notes-pub-edcbe6d-l5/Archives", f"C:/Temp/{pub}/Archives"),                          # PT-S0: lane 5, forward slashes
            ("C:\\Temp\\sm-notes-pub-e02fd55-l6\\a", "C:\\Temp\\sm-notes-pub-e02fd55-l6\\a"),                   # PT-S0: only lanes 1-5 exist
            ("C:\\Temp\\sm-notes-pub-e02fd55-l1\\a", "C:\\Temp\\sm-notes-pub-e02fd55-l1\\a"),                   # PT-S0: lane 1 carries no suffix
            ("C:\\Temp\\sm-notes-db-l3\\app.db", "C:\\Temp\\sm-notes-db-l3\\app.db"),                           # PT-S0: other lane-3 folders stay untouched
            ("C:\\Temp\\sm-notes-db-l2\\app.db", "C:\\Temp\\sm-notes-db-l2\\app.db"),                           # HX-04: other lane-2 folders stay untouched
            ("C:\\Temp\\sm-notes-evid-l2\\run1", "C:\\Temp\\sm-notes-evid-l2\\run1"),
            # NOT the publish folder: other harness folders, longer names, a non-hex suffix, no separator before the name
            ("C:\\Temp\\sm-notes-db\\app.db", "C:\\Temp\\sm-notes-db\\app.db"),
            ("C:\\Temp\\sm-notes-evid\\run1", "C:\\Temp\\sm-notes-evid\\run1"),
            ("C:\\Temp\\sm-notes-pub-e02fd55x\\a", "C:\\Temp\\sm-notes-pub-e02fd55x\\a"),
            ("C:\\Temp\\sm-notes-pub-notes\\a", "C:\\Temp\\sm-notes-pub-notes\\a"),
            ("C:\\Temp\\sm-notes-pubx\\a", "C:\\Temp\\sm-notes-pubx\\a"),
            ("the sm-notes-pub-e02fd55 build", "the sm-notes-pub-e02fd55 build")):
        assert norm(given) == want, (given, norm(given), want)
    # a frozen value that DID move would be noticed:
    raw, nctx = _fake_capture(todays[0])
    raw["frozen"]["date"] = "2026-07-19"
    assert baselines.diff_data(ref, baselines.normalize(raw, nctx)), "a changed frozen date must show up as a difference"
    # --- 5. capture guards, fresh-copy refusal, the golden dev entry (pure Python: no instance, no browser) ------------------
    import contextlib
    import io
    import json
    import types

    import axe_views
    import capture_baselines
    import db
    import golden_scenarios
    import run_e2e

    # 5a. --out: a drive letter, inside %TEMP% or the worktree
    drive = os.path.splitdrive(common.TEMP_DIR)[0]
    for ok in (os.path.join(common.TEMP_DIR, "sm-out"), os.path.join(common.WORKTREE_DIR, "out")):
        assert common.resolve_out_path(ok) == os.path.abspath(ok), ok
    refused = [(drive + "/c/Users/x/out", "a stray folder on the same drive (C:/c/... left by a foreign session)"),
               (os.path.join(common.TEMP_DIR, "..", "outside"), "a .. escape out of %TEMP%"),
               (os.path.dirname(common.WORKTREE_DIR), "the folder above the worktree"), ("", "empty")]
    if os.name == "nt":
        refused += [("/c/Users/x/out", "POSIX-style, no drive letter"), ("rel/out", "drive-less relative path")]
    for p, why in refused:
        try:
            common.resolve_out_path(p)
        except ConfigError:
            continue
        raise AssertionError(f"--out {p!r} must be refused: {why}")

    # 5b. the capture destination: --allow-dirty can never reach the committed files, --out never points into them
    golden_cfg = types.SimpleNamespace(build_sha=baselines.GOLDEN_BUILD_SHA, raw={})      # the approved golden build: e02fd55 + the P0-ARC archive fixes
    # the EARLIER golden tip (the first two picks only, before the download fix): refused like plain e02fd55. Asserted to be 52d33ab, so the cases below cannot test another sha
    earlier_golden_tip = baselines.GOLDEN_PATCHES[0]["commits"][1]
    assert earlier_golden_tip.startswith("52d33ab") and earlier_golden_tip != baselines.GOLDEN_BUILD_SHA, earlier_golden_tip
    out_file = os.path.join(common.TEMP_DIR, "p006b_selftest_out.json")
    # HX-04: the committed files are written from lane 1 only (capture_baselines refuses any other lane), so these assertions are made AS lane 1
    # whatever SM_LANE this self-test runs under; the lane-2 rows below prove the refusal itself.
    with _lane_pinned(1):
        assert capture_baselines._destination("golden", out_file, golden_cfg, False) == os.path.abspath(out_file)
        assert capture_baselines._destination("golden", None, golden_cfg, False) == baselines.default_path("golden")
        for call, why in (
                (lambda: capture_baselines._destination("golden", None, golden_cfg, False, allow_dirty=True), "--allow-dirty without --out"),
                (lambda: capture_baselines._destination("golden", baselines.default_path("golden"), golden_cfg, False), "--out = a committed file"),
                (lambda: capture_baselines._destination("golden", baselines.BASELINE_DIR, golden_cfg, True, allow_dirty=True), "--out = the committed folder"),
                (lambda: capture_baselines._destination("golden", os.path.join(common.TEMP_DIR, "no_such_p006b", "x.json"), golden_cfg, False), "missing parent"),
                (lambda: capture_baselines._destination("golden", None, types.SimpleNamespace(build_sha="1234567" + "0" * 33, raw={}), False), "another build"),
                (lambda: capture_baselines._destination("golden", None, types.SimpleNamespace(build_sha=baselines.GOLDEN_BASE, raw={}), False), "plain e02fd55 (its archive creation fails)"),
                (lambda: capture_baselines._destination("golden", None, types.SimpleNamespace(build_sha=earlier_golden_tip, raw={}), False), "the earlier golden tip 52d33ab (the downloads answer 404)"),
                (lambda: capture_baselines._destination("golden", None, types.SimpleNamespace(build_sha=baselines.GOLDEN_BUILD_SHA[:7], raw={}), False), "a short prefix of the golden sha"),
                (lambda: capture_baselines._destination("golden", None, types.SimpleNamespace(build_sha=golden_cfg.build_sha, raw={"buildDirty": True}), False), "a dirty golden build"),
                (lambda: capture_baselines._destination("golden", None, types.SimpleNamespace(build_sha=golden_cfg.build_sha, raw={"keepDb": True}), False), "-KeepDb")):
            try:
                call()
            except ConfigError:
                continue
            raise AssertionError(f"the capture destination must be refused: {why}")
    with _lane_pinned(2):
        try:
            capture_baselines._destination("golden", None, golden_cfg, False)
        except ConfigError as ex:
            assert "lane 2" in str(ex) and "--out" in str(ex), ex
        else:
            raise AssertionError("the committed baselines must not be written from lane 2")
        assert capture_baselines._destination("golden", out_file, golden_cfg, False) == os.path.abspath(out_file), "a lane-2 capture with --out stays possible"

    # 5b2. the golden build is described in ONE place (baselines.GOLDEN_*): consistent, and only a capture of exactly that build records it in ``meta``
    assert len(baselines.GOLDEN_BASE) == 40 and baselines.GOLDEN_BASE.startswith(baselines.GOLDEN_BUILD), "GOLDEN_BASE must be the full e02fd55 sha"
    golden_patch = baselines.GOLDEN_PATCHES[0]
    assert golden_patch["task"] == "P0-ARC" and len(golden_patch["commits"]) == len(golden_patch["from"]) == 4 and baselines.GOLDEN_BUILD_SHA == golden_patch["commits"][-1]
    assert all(len(s) == 40 and set(s) <= set("0123456789abcdef") for s in [baselines.GOLDEN_BASE] + golden_patch["commits"] + golden_patch["from"]), "full shas only"
    assert baselines.is_golden_build(baselines.GOLDEN_BUILD_SHA) and not baselines.is_golden_build(baselines.GOLDEN_BUILD_SHA, True)
    assert not baselines.is_golden_build(baselines.GOLDEN_BASE) and not baselines.is_golden_build(baselines.GOLDEN_BUILD_SHA[:7]) and not baselines.is_golden_build(None)
    assert not baselines.is_golden_build(earlier_golden_tip), "the earlier golden tip 52d33ab is not the golden build"
    _, meta_nctx = _fake_capture(todays[0])
    meta_window = types.SimpleNamespace(start=todays[0], record=lambda: {})
    real_load_config = common.load_config
    try:
        for build, dirty, golden in ((baselines.GOLDEN_BUILD_SHA, False, True), (baselines.GOLDEN_BUILD_SHA, True, False),
                                     (baselines.GOLDEN_BASE, False, False), (earlier_golden_tip, False, False), ("1234567" + "0" * 33, False, False)):
            common.load_config = lambda require_running=True, reload=False, _b=build, _d=dirty: types.SimpleNamespace(
                build_sha=_b, raw={"buildDirty": _d}, environment="Development", source_sha256="a" * 64)
            meta = baselines.make_baseline("golden", {}, meta_window, meta_nctx)["meta"]
            assert meta["build"] == build, meta["build"]
            if golden:
                assert meta["goldenBase"] == baselines.GOLDEN_BASE and meta["goldenPatches"] == baselines.GOLDEN_PATCHES, meta
            else:
                assert "goldenBase" not in meta and "goldenPatches" not in meta, f"{build[:7]} dirty={dirty}: only the clean golden build records its patches"
    finally:
        common.load_config = real_load_config

    # 5b3. the archive-creation message of a SUCCESSFUL archive is recorded without the zip sizes (they move by bytes between correct runs)
    import output_probes
    for given, want in (
            ("Archive created successfully! CSV: 2.23 KB, Re-importable: 1.42 KB", "Archive created successfully! CSV: <size>, Re-importable: <size>"),
            ("Archive created successfully! CSV: 847 B, Re-importable: 537 B", "Archive created successfully! CSV: <size>, Re-importable: <size>"),
            ("Archive created successfully! CSV: 1.5 MB, Re-importable: 1,024 B", "Archive created successfully! CSV: <size>, Re-importable: <size>"),
            ("Archive creation failed: no archive could be written. Duration: 1.2s", "Archive creation failed: no archive could be written. Duration: <s>"),
            ("Import completed! Inserted: 1, Skipped: 0, Failed: 0", "Import completed! Inserted: 1, Skipped: 0, Failed: 0")):
        assert output_probes.neutralise(given) == want, (given, output_probes.neutralise(given))

    # 5b4. the REST probe's key fixture (P0-08): a table without RevealedAt gets EXACTLY the statement the golden outputs were captured with
    # (the literal below is that statement, copied from the pre-P0-08 output_probes.py); a table with it gets the revealed variant
    todays_literal = ('INSERT INTO ApiKeys (KeyHash, CompanyId, Name, Scopes, IsActive, RateLimitPerMinute, CreatedBy, CreatedAt) '
                      'VALUES (?, ?, ?, ?, 1, 1000, ?, ?)')
    legacy_columns = ["Id", "KeyHash", "CompanyId", "Name", "Scopes", "IsActive", "RateLimitPerMinute", "CreatedBy", "CreatedAt", "ExpiresAt",
                      "LastUsedAt", "PlainTextKey"]
    sql_legacy, names_legacy = output_probes.rest_key_insert(legacy_columns)
    assert sql_legacy == todays_literal, sql_legacy
    assert names_legacy == ("keyHash", "companyId", "name", "scopes", "createdBy", "createdAt"), names_legacy
    sql_p008, names_p008 = output_probes.rest_key_insert(legacy_columns + ["ApprovedByUserId", "RevealedAt"])
    assert sql_p008 == ('INSERT INTO ApiKeys (KeyHash, CompanyId, Name, Scopes, IsActive, RateLimitPerMinute, CreatedBy, CreatedAt, RevealedAt) '
                        'VALUES (?, ?, ?, ?, 1, 1000, ?, ?, ?)'), sql_p008
    assert names_p008 == names_legacy + ("createdAt",) and names_p008[-1] == names_p008[-2], names_p008      # RevealedAt = the row's CreatedAt
    assert sql_p008.count("?") == len(names_p008) and sql_legacy.count("?") == len(names_legacy)
    assert "RevealedAt" in sql_p008 and "RevealedAt" not in sql_legacy
    for cols in ([], ["KeyHash"], ["revealedat"]):            # only the exact column name selects the revealed variant
        assert output_probes.rest_key_insert(cols)[0] == todays_literal, cols
    # ... and each statement is EXECUTED against a real table of its shape, with the parameters in the order the function names them
    # (the strings above cannot see a wrong name-to-column mapping): every value is distinct, so a swapped pair lands in the wrong column
    import sqlite3
    fixture_values = {"keyHash": "hash-value", "companyId": 7, "name": "key-name", "scopes": "chore:read,onduty:read", "createdBy": 3,
                      "createdAt": "2026-01-02 03:04:05.000006"}
    expected_row = {"KeyHash": "hash-value", "CompanyId": 7, "Name": "key-name", "Scopes": "chore:read,onduty:read", "IsActive": 1,
                    "RateLimitPerMinute": 1000, "CreatedBy": 3, "CreatedAt": "2026-01-02 03:04:05.000006"}
    for columns, sql, names in ((legacy_columns, sql_legacy, names_legacy), (legacy_columns + ["ApprovedByUserId", "RevealedAt"], sql_p008, names_p008)):
        conn = sqlite3.connect(":memory:")
        try:
            conn.execute("CREATE TABLE ApiKeys (Id INTEGER PRIMARY KEY AUTOINCREMENT, " + ", ".join(c for c in columns if c != "Id") + ")")
            conn.row_factory = sqlite3.Row
            conn.execute(sql, tuple(fixture_values[n] for n in names))
            rows = [dict(r) for r in conn.execute("SELECT * FROM ApiKeys")]
        finally:
            conn.close()
        assert len(rows) == 1, (columns, rows)
        row = rows[0]
        assert {k: row[k] for k in expected_row} == expected_row, row                      # the legacy row is complete, column by column
        assert all(row[c] is None for c in ("ExpiresAt", "LastUsedAt", "PlainTextKey")), row  # nothing else is written
        if "RevealedAt" in columns:
            assert row["RevealedAt"] == row["CreatedAt"] == fixture_values["createdAt"], row   # P0-08: revealed at creation, like the migration's backfill
            assert row["ApprovedByUserId"] is None, row
        else:
            assert "RevealedAt" not in row, row

    # 5c. a baseline that did not come from a fresh copy is never compared (either side)
    def mkf(fresh):
        meta = {"kind": "golden", "snapshotSha256": "aaa", "buildRef": "x", "capturedAt": "t"}
        if fresh is not None:
            meta["freshCopy"] = fresh
        return {"meta": meta, "data": {"n": 1}}

    assert baselines.compare(mkf(True), mkf(True), none)["total"] == 0 and baselines.compare(mkf(None), mkf(None), none)["total"] == 0
    for g_fresh, c_fresh in ((False, True), (True, False)):
        try:
            baselines.compare(mkf(g_fresh), mkf(c_fresh), none)
        except baselines.SnapshotMismatch as ex:
            assert "freshCopy=false" in str(ex), ex
        else:
            raise AssertionError("a freshCopy=false baseline must be refused")

    # 5d. `python golden_scenarios.py bv02 bv03`: the normalizer call resolves and uses the NormCtx (instance and browser replaced by stubs)
    raw, nctx = _fake_capture(todays[0])
    parsed = json.loads(golden_scenarios.normalized_dump({"scenarios": {"bv02": raw}}, nctx))
    assert parsed["scenarios"]["bv02"]["windowDates"] == ["W+0", "W+13"], parsed

    class _Browser:
        def close(self):
            pass

    class _Playwright:
        chromium = types.SimpleNamespace(launch=lambda headless=True: _Browser())

        def __enter__(self):
            return self

        def __exit__(self, *exc):
            return False

    class _Ctx:
        def __init__(self, cfg, pw, browser):
            self.notes = ["a note"]

        def close_contexts(self):
            pass

    import playwright.sync_api as pw_api
    capture_fn = golden_scenarios.capture
    stubs = [(common, "load_config", lambda *a, **k: types.SimpleNamespace(raw={"startedAt": "2026-10-20T10:00:00Z", "sourceDb": None})),
             (db, "first_clean_week", lambda *a, **k: nctx.anchor), (db, "clean_window", lambda *a, **k: common.Window(nctx.w)),
             (db, "snapshot_last_date", lambda *a, **k: FROZEN_LAST_DATA_DAY), (run_e2e, "Ctx", _Ctx),
             (pw_api, "sync_playwright", _Playwright)]
    saved = [(o, n, getattr(o, n)) for o, n, _v in stubs]
    try:
        for o, n, v in stubs:
            setattr(o, n, v)
        for payload, want_exit in (({"scenarios": {"bv02": raw}}, 0), ({"scenarios": {"bv02": {baselines.HARNESS_ERROR_KEY: "boom"}}}, 1)):
            golden_scenarios.capture = lambda ctx, window, only=None, _p=payload: _p
            out, err = io.StringIO(), io.StringIO()
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = golden_scenarios.main(["bv02", "bv03"])
            assert code == want_exit and "NOTE: a note" in err.getvalue(), (code, err.getvalue())
            if want_exit == 0:
                assert json.loads(out.getvalue())["scenarios"]["bv02"]["windowDates"] == ["W+0", "W+13"], out.getvalue()[:300]
            else:
                assert "HARNESS ERROR" in err.getvalue(), err.getvalue()
    finally:
        for o, n, v in saved:
            setattr(o, n, v)
        golden_scenarios.capture = capture_fn

    # 5e. harness failures are RECORDED, never swallowed or stored as data: a context that fails to close; an aria snapshot that fails
    class _BadContext:
        def close(self):
            raise RuntimeError("Target closed\nsecond line")

    g = object.__new__(golden_scenarios.G)
    g.ctx = types.SimpleNamespace(notes=[], current="capture_golden")
    g.ctx.close_context = lambda c, where="": run_e2e.Ctx.close_context(g.ctx, c, where)
    g._contexts = [_BadContext()]
    g.close()
    assert g._contexts == [] and len(g.ctx.notes) == 1 and "golden scenario: context.close() failed: RuntimeError: Target closed" in g.ctx.notes[0], g.ctx.notes

    class _Page:
        def __init__(self, fail):
            self.fail = fail

        def locator(self, selector):
            return types.SimpleNamespace(aria_snapshot=self._snapshot)

        def _snapshot(self):
            if self.fail:
                raise RuntimeError("Timeout 30000ms exceeded.\nCall log: ...")
            return '- row "x":\n  - gridcell'

    assert axe_views.aria_snapshot(_Page(False), "tr") == '- row "x":\n  - gridcell'
    marked = axe_views.aria_snapshot(_Page(True), "tr")
    assert list(marked) == [baselines.HARNESS_ERROR_KEY] and "RuntimeError: Timeout 30000ms exceeded." in marked[baselines.HARNESS_ERROR_KEY], marked
    try:
        baselines.assert_no_harness_errors({"names": {"chores_aria_snapshot_row": marked}}, "axe")
    except AssertionError:
        pass
    else:
        raise AssertionError("an aria-snapshot failure must fail the capture")
    print(f"selftest ok: comparison rules; strict delta validation; harness-error markers; clock shift over {len(todays)} run dates "
          f"({', '.join(t.isoformat() for t in todays)}) normalizes the same capture identically and leaves frozen snapshot values untouched; "
          "--out guard, committed-file protection, freshCopy refusal, the golden dev entry, the REST probe's key fixture (legacy statement byte-identical, "
          "revealed variant with RevealedAt, both statements executed on in-memory tables and read back) and recorded harness failures")
    return 0


def main(argv):
    if argv == ["--selftest"]:
        return selftest()
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("golden")
    ap.add_argument("current")
    ap.add_argument("--delta", default=baselines.DELTA_FILE)
    ap.add_argument("--show-listed", action="store_true", help="also print the differences covered by the always-on delta")
    ap.add_argument("--allow-unused", action="store_true", help="do not fail on delta entries that matched no difference (exploratory runs)")
    args = ap.parse_args(argv)
    try:
        golden, current = _load(args.golden), _load(args.current)
        delta = baselines.load_delta(args.delta)
        res = baselines.compare(golden, current, delta)
    except baselines.SnapshotMismatch as ex:
        print(f"REFUSED: {ex}")
        return 3
    except (OSError, ValueError, KeyError, ConfigError) as ex:
        print(f"ERROR: {type(ex).__name__}: {ex}")
        return 3

    gm, cm = golden["meta"], current["meta"]
    print(f"kind {res['kind']}: golden {gm.get('buildRef') or gm.get('build', '?')[:10]} ({gm.get('capturedAt')}) vs current "
          f"{cm.get('buildRef') or cm.get('build', '?')[:10]} ({cm.get('capturedAt')}); snapshot {str(gm['snapshotSha256'])[:12]}")
    print(f"{res['total']} difference(s) in total: {len(res['listed'])} covered by the always-on delta, {len(res['unlisted'])} not")
    if args.show_listed:
        for d in res["listed"]:
            print(baselines.format_diff(d))
    for d in res["unlisted"]:
        print(baselines.format_diff(d))
    unused_fail = bool(res["unused"]) and not args.allow_unused
    if res["unused"]:
        print("always-on delta entries that matched no difference:" + ("" if unused_fail else " (ignored: --allow-unused)"))
        for e in res["unused"]:
            print(f"  {e['id']} ({e['task']}): {e['path']}")
    if not res["unlisted"] and not unused_fail:
        print("OK: no difference outside the always-on delta")
        return 0
    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
