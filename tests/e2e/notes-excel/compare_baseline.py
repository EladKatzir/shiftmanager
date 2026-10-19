"""Compare a fresh capture with a committed baseline and print ONLY the differences the always-on delta does not list.

    python compare_baseline.py GOLDEN.json CURRENT.json [--delta baseline\\always_on_delta.json] [--show-listed] [--allow-unused]
    python compare_baseline.py baseline\\outputs_e02fd55 CURRENT_DIR          (the ``outputs`` kind: two folders)
    python compare_baseline.py --selftest                                    (offline proof of the rules, no instance needed)

* Refuses (exit 3) to compare files captured from DIFFERENT frozen snapshots (``meta.snapshotSha256``) or of different kinds:
  re-capturing means a new snapshot AND new goldens, explicitly.
* The comparison is on the normalized ``data`` only. What the normalizer masks - and, as important, what it never touches - is
  described in ``baselines.py``: run-derived timestamps / dates and ids created during the run are masked, stable values of the frozen
  snapshot are not. ``--selftest`` proves it by normalizing the same capture under several run dates.
* ``baseline/always_on_delta.json`` lists the differences that are INTENDED because a task ships always on (P0-01..04,
  P0-07..09, P0-11, P0-10's translation fixes). It is validated strictly (id / task / kind / path / reason, no catch-all path) and it
  ships empty. **A delta entry that matches no difference is an error** (exit 1): either the intended change did not happen or the
  baseline moved; ``--allow-unused`` is for exploratory runs only.

Exit codes: 0 no unlisted difference and no unused entry, 1 otherwise, 3 refused / bad input.
"""
import argparse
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
    assert f["horizon"] == "2026-11-05", f                                          # the archive cutoff derived from the snapshot stays literal   # snapshot rows after the anchor stay
    assert f["text"] == "Jul 20, 2026 and Sunday 05/07" and f["ts"] == "2026-10-15T07:33:57Z", f      # frozen text dates / stamps stay
    assert ref["created"]["id"] == "<id>" and ref["created"]["dayNoteId"] == "<id>" and ref["created"]["createdAt"] == "<ts>", ref["created"]
    assert ref["createdByWindowDate"]["Id"] == "<id>" and ref["createdByWindowDate"]["WorkDate"] == "W+5", ref["createdByWindowDate"]
    assert ref["windowDates"] == ["W+0", "W+13"] and ref["url"].endswith("Start=W+0&Mode=user"), ref
    assert ref["header"].endswith("Sunday W+0 Monday W+1") and ref["scheduled"] == "W+2T08:00:00", ref
    assert ref["notification"] == "Shift on W+3 and W+10; earlier capture W-18", ref["notification"]
    assert ref["requestText"] == "approved request #<id> (Vacation)" and ref["fileName"] == "archive_import_1_<stamp>.zip", ref
    # a frozen value that DID move would be noticed:
    raw, nctx = _fake_capture(todays[0])
    raw["frozen"]["date"] = "2026-07-19"
    assert baselines.diff_data(ref, baselines.normalize(raw, nctx)), "a changed frozen date must show up as a difference"
    print(f"selftest ok: comparison rules; strict delta validation; harness-error markers; clock shift over {len(todays)} run dates "
          f"({', '.join(t.isoformat() for t in todays)}) normalizes the same capture identically and leaves frozen snapshot values untouched")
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
