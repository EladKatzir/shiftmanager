"""Compare a fresh capture with a committed baseline and print ONLY the differences the always-on delta does not list.

    python compare_baseline.py GOLDEN.json CURRENT.json [--delta baseline\\always_on_delta.json] [--show-listed] [--show-unused]
    python compare_baseline.py baseline\\outputs_e02fd55 CURRENT_DIR          (the ``outputs`` kind: two folders)

* Refuses (exit 3) to compare files captured from DIFFERENT frozen snapshots (``meta.snapshotSha256``) or of different kinds:
  re-capturing means a new snapshot AND new goldens, explicitly.
* The comparison is on the normalized ``data`` only (ids, timestamps and dates are placeholders), so a capture made on another
  day compares clean.
* ``baseline/always_on_delta.json`` lists the differences that are INTENDED because a task ships always on (P0-01..04,
  P0-07..09, P0-11, P0-10's translation fixes). Format: ``{"format": 1, "entries": [{"id", "task", "kind", "path", "change",
  "old", "new", "reason"}]}`` - ``path`` is an fnmatch glob over the flattened ``/a/b/0/c`` path; see ``baselines.py``.
  It ships empty.

Exit codes: 0 no unlisted difference, 1 unlisted differences, 3 refused / bad input.
"""
import argparse
import datetime
import os
import sys

import baselines
from common import ConfigError


def _load(path):
    """A baseline file, or the ``outputs.json`` index inside a baseline folder."""
    if os.path.isdir(path):
        path = os.path.join(path, "outputs.json")
    return baselines.load_json(path)


def selftest():
    """Offline proof of the comparison rules (no instance needed): ``python compare_baseline.py --selftest``."""
    def mk(sha, data, kind="golden"):
        return {"meta": {"kind": kind, "snapshotSha256": sha, "buildRef": "x", "capturedAt": "t"}, "data": data}

    base = mk("aaa", {"views": {"a": {"rows": 8, "chips": ["x", "y"]}}, "n": 1})
    same = baselines.compare(base, mk("aaa", {"views": {"a": {"rows": 8, "chips": ["x", "y"]}}, "n": 1}), {"format": 1, "entries": []})
    assert same["total"] == 0 and not same["unlisted"], same
    try:
        baselines.compare(base, mk("bbb", base["data"]), {"format": 1, "entries": []})
        raise AssertionError("a different snapshot hash must be refused")
    except baselines.SnapshotMismatch:
        pass
    try:
        baselines.compare(base, mk("aaa", base["data"], kind="personas"), {"format": 1, "entries": []})
        raise AssertionError("a different kind must be refused")
    except baselines.SnapshotMismatch:
        pass
    changed = mk("aaa", {"views": {"a": {"rows": 9, "chips": ["x"]}}, "n": 1, "extra": True})
    res = baselines.compare(base, changed, {"format": 1, "entries": []})
    assert {d["path"] for d in res["unlisted"]} == {"/views/a/rows", "/views/a/chips/1", "/extra"}, res["unlisted"]
    delta = {"format": 1, "entries": [
        {"id": "t1", "task": "T", "kind": "golden", "path": "/views/*/rows", "change": "changed", "old": 8, "new": 9, "reason": "r"},
        {"id": "t2", "task": "T", "kind": "*", "path": "/views/a/chips/*", "change": "removed"},
        {"id": "t3", "task": "T", "kind": "axe", "path": "/extra", "change": "added"},      # wrong kind: must not match
        {"id": "t4", "task": "T", "kind": "*", "path": "/never/*"}]}
    res = baselines.compare(base, changed, delta)
    assert [d["path"] for d in res["unlisted"]] == ["/extra"], res["unlisted"]
    assert {d["path"] for d in res["listed"]} == {"/views/a/rows", "/views/a/chips/1"}
    assert {e["id"] for e in res["unused"]} == {"t4"}, res["unused"]      # t3 is for another kind: neither used nor reported
    wrong_value = {"format": 1, "entries": [{"id": "w", "kind": "*", "path": "/views/a/rows", "old": 7}]}
    assert baselines.compare(base, changed, wrong_value)["unlisted"], "an entry whose old value differs must not match"
    n = baselines.normalize({"id": 7, "u": "/x?Start=2026-11-10&id=5", "ts": "2026-10-17T10:11:12Z", "old": "2020-01-01"}, datetime.date(2026, 11, 8))
    assert n == {"id": "<id>", "u": "/x?Start=W+2&id=<id>", "ts": "<ts>", "old": "<date>"}, n
    d = baselines.normalize(["Name Sunday 22/11 Monday 23/11", "capacity 0/99 and 3/3"], datetime.date(2026, 11, 22))
    assert d == ["Name Sunday W+0 Monday W+1", "capacity 0/99 and 3/3"], d      # display dates after a weekday word only; capacity badges untouched
    print("selftest ok: identical -> no difference; other snapshot / other kind -> refused; delta globs, change, old/new matching; normalization")
    return 0


def main(argv):
    if argv == ["--selftest"]:
        return selftest()
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("golden")
    ap.add_argument("current")
    ap.add_argument("--delta", default=baselines.DELTA_FILE)
    ap.add_argument("--show-listed", action="store_true", help="also print the differences covered by the always-on delta")
    ap.add_argument("--show-unused", action="store_true", help="also print delta entries that matched nothing")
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
    if args.show_unused and res["unused"]:
        print("delta entries that matched no difference:")
        for e in res["unused"]:
            print(f"  {e.get('id')}: {e.get('path')}")
    if not res["unlisted"]:
        print("OK: no difference outside the always-on delta")
        return 0
    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
