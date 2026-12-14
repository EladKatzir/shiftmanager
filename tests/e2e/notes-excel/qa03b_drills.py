"""QA-03b release drills - data-side helpers (lane 1 only; SM_LANE must be 1 or unset).

    python qa03b_drills.py sentinels                    # stopped lane DB: plant a plaintext sentinel in every ApiKeys.PlainTextKey (pre-migration state)
    python qa03b_drills.py plainscan FILE [FILE ...]    # count sentinel occurrences (bytes, UTF-8 + UTF-16LE) per file; never prints a sentinel
    python qa03b_drills.py state NAME [--db PATH]       # one JSON line + file <out>/state_<NAME>.json: counts, history, flag row, plaintext count, sizes
    python qa03b_drills.py ballast SRC DST MB           # copy SRC to DST and add a QA_Ballast table of ~MB megabytes (widens the VACUUM window; DST is scratch)
    python qa03b_drills.py killwatch --pub DIR ...      # interrupted-VACUUM drill: wait for ApiKeyVacuum to be running, then hard-kill the app (see --help)
    python qa03b_drills.py logs NAME --pub DIR          # copy App_Data/logs of a publish folder + the lane's instance logs into <out>/logs_<NAME>/

The synthetic generator (make_dense_data.py) writes ApiKeys with PlainTextKey NULL, so the byte-level "no plaintext left after the
VACUUM" check would be vacuous on its own; ``sentinels`` plants recognisable plaintext BEFORE the release build starts, ``plainscan``
looks for it afterwards.  Sentinels live only in ``%TEMP%\\sm-qa03b\\sentinels.json`` and the DB copies - never printed, never committed.
"""
import argparse
import hashlib
import json
import os
import shutil
import sqlite3
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
if os.environ.get("SM_LANE", "1") not in ("1", ""):
    raise SystemExit("qa03b_drills.py works on lane 1 only (QA-03b); refusing")
os.environ["SM_LANE"] = "1"

import common  # noqa: E402
import db  # noqa: E402

TEMP = common.TEMP_DIR
SCRATCH = os.path.join(TEMP, "sm-qa03b")
SENTINELS = os.path.join(SCRATCH, "sentinels.json")
EVID_OUT = os.environ.get("QA03B_OUT") or os.path.join(common.TEMP_DIR, "sm-qa03b", "evidence")


def _out(*parts):
    p = os.path.join(EVID_OUT, *parts)
    os.makedirs(os.path.dirname(p) if os.path.splitext(p)[1] else p, exist_ok=True)
    return p


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def cmd_sentinels(args):
    os.environ.setdefault("SM_RUN_ID", "qa03b-sentinels")
    rows = db.q("SELECT Id FROM ApiKeys ORDER BY Id")
    label = db.qa_label("qa03b-sentinel")
    out = {}
    for r in rows:
        s = "QA03B-SENTINEL-%d-%s" % (r["Id"], os.urandom(12).hex())
        db.fixture_write("UPDATE ApiKeys SET PlainTextKey = ? WHERE Id = ?", (s, r["Id"]), label=label)
        out[str(r["Id"])] = s
    os.makedirs(SCRATCH, exist_ok=True)
    with open(SENTINELS, "w", encoding="utf-8") as f:
        json.dump(out, f)
    n = db.scalar("SELECT COUNT(*) FROM ApiKeys WHERE PlainTextKey IS NOT NULL")
    print(json.dumps({"sentinelsPlanted": len(out), "rowsWithPlainText": n}))


def _sentinel_values():
    with open(SENTINELS, encoding="utf-8") as f:
        return list(json.load(f).values())


def scan_file(path, needles):
    """-> (distinct sentinels found, total hits) over the whole file (chunked, overlap-safe)."""
    pats = []
    for s in needles:
        pats.append((s, s.encode("utf-8")))
        pats.append((s, s.encode("utf-16-le")))
    maxlen = max(len(p[1]) for p in pats)
    found, hits = set(), 0
    with open(path, "rb") as f:
        tail = b""
        while True:
            chunk = f.read(8 << 20)
            if not chunk:
                break
            buf = tail + chunk
            for s, b in pats:
                c = buf.count(b)
                if c:
                    found.add(s)
                    hits += c
            tail = buf[-(maxlen - 1):]
    return len(found), hits


def cmd_plainscan(args):
    needles = _sentinel_values()
    res = []
    for p in args.files:
        if not os.path.exists(p):
            res.append({"file": p, "exists": False})
            continue
        d, h = scan_file(p, needles)
        res.append({"file": p, "exists": True, "bytes": os.path.getsize(p), "distinctSentinelsFound": d, "totalHits": h, "of": len(needles)})
    print(json.dumps(res, indent=1))
    if args.out:
        with open(_out(args.out), "w", encoding="utf-8") as f:
            json.dump(res, f, indent=1)


def cmd_state(args):
    path = args.db or db.db_path()
    q = lambda sql: db.q(sql, path=path)    # noqa: E731
    sc = lambda sql: db.scalar(sql, path=path)    # noqa: E731
    tables = ["Users", "Companies", "ShiftInstances", "ShiftAssignments", "Chores", "OnDuties", "TimeOffRequests", "CalendarDayNotes",
              "CalendarTextEntries", "ApiKeys", "DraftSessions"]
    ann = ["CalendarFreeTexts", "CalendarCellNotes", "UserCalendarModePreferences", "DraftAnnotationChanges"]
    st = {"name": args.name, "db": path, "bytes": os.path.getsize(path)}
    for ext in ("-wal", "-shm"):
        st["bytes" + ext] = os.path.getsize(path + ext) if os.path.exists(path + ext) else None
    st["counts"] = {t: sc(f"SELECT COUNT(*) FROM {t}") for t in tables}
    st["annotationCounts"] = {t: (sc(f"SELECT COUNT(*) FROM {t}") if db.table_exists(t, path) else None) for t in ann}
    st["historyTop"] = [r["MigrationId"] for r in q("SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 4")]
    st["flagRow"] = q("SELECT Name, IsEnabled, CompanyId, UserId FROM FeatureFlags WHERE Name = 'FF_CALENDAR_ANNOTATIONS'")
    st["flagsTotal"] = sc("SELECT COUNT(*) FROM FeatureFlags")
    st["plainTextKeys"] = sc("SELECT COUNT(*) FROM ApiKeys WHERE PlainTextKey IS NOT NULL") if "PlainTextKey" in db.columns("ApiKeys", path) else "column absent"
    st["integrity"] = q("PRAGMA integrity_check")[0]["integrity_check"]
    st["pageCount"] = sc("PRAGMA page_count")
    st["freelistCount"] = sc("PRAGMA freelist_count")
    st["journalMode"] = sc("PRAGMA journal_mode")
    with open(_out("state_%s.json" % args.name), "w", encoding="utf-8") as f:
        json.dump(st, f, indent=1)
    print(json.dumps(st))


def cmd_ballast(args):
    shutil.copyfile(args.src, args.dst)
    con = sqlite3.connect(args.dst, timeout=60)
    con.execute("PRAGMA journal_mode=DELETE")
    con.execute("CREATE TABLE QA_Ballast (Id INTEGER PRIMARY KEY, Pad BLOB NOT NULL)")
    chunk = os.urandom(1 << 20)
    for i in range(args.mb):
        con.execute("INSERT INTO QA_Ballast (Pad) VALUES (?)", (chunk[:-8] + i.to_bytes(8, "little"),))
        if i % 100 == 99:
            con.commit()
    con.commit()
    con.close()
    print(json.dumps({"dst": args.dst, "bytes": os.path.getsize(args.dst), "sha256": sha256(args.dst)}))


def _app_pids(pub_dir):
    """PIDs of ShiftManager.exe whose image lives in ``pub_dir`` (verified identity before any kill)."""
    ps = ("Get-CimInstance Win32_Process -Filter \"Name='ShiftManager.exe'\" | Select-Object ProcessId,ExecutablePath | ConvertTo-Json -Compress")
    out = subprocess.run(["powershell.exe", "-NoProfile", "-Command", ps], capture_output=True, text=True).stdout.strip()
    if not out:
        return []
    rows = json.loads(out)
    rows = rows if isinstance(rows, list) else [rows]
    want = os.path.normcase(os.path.join(pub_dir, "ShiftManager.exe"))
    return [r["ProcessId"] for r in rows if r.get("ExecutablePath") and os.path.normcase(r["ExecutablePath"]) == want]


def cmd_killwatch(args):
    """Poll (read-only, short-lived connections) until ``__EFMigrationsHistory`` holds ApiKeyOwnerHashOnly but not ApiKeyVacuum - i.e. the
    VACUUM migration is the one running - then wait until WAL growth / SQLite temp-file growth shows the VACUUM is mid-way (or --max-wait),
    and kill ONLY the ShiftManager.exe image of --pub (PID verified by image path)."""
    dbp = args.db or db.db_path()
    t0 = time.time()
    tl = []
    if args.log_trigger:
        return _killwatch_on_log(args, t0)
    first = None
    wal = dbp + "-wal"
    wal0 = None
    deadline = t0 + args.timeout
    while time.time() < deadline:
        try:
            con = sqlite3.connect("file:%s?mode=ro" % dbp.replace("\\", "/"), uri=True, timeout=0.2)
            try:
                hist = {r[0] for r in con.execute("SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE '202610211615%' OR MigrationId LIKE '202610211619%' OR MigrationId LIKE '202612111905%'")}
            finally:
                con.close()
        except sqlite3.Error:
            time.sleep(0.01)
            continue
        have_hash = any(h.endswith("ApiKeyOwnerHashOnly") for h in hist)
        have_vac = any(h.endswith("ApiKeyVacuum") for h in hist)
        have_ann = any(h.endswith("AddCalendarAnnotations") for h in hist)
        now = time.time() - t0
        if have_hash and first is None:
            first = now
            wal0 = os.path.getsize(wal) if os.path.exists(wal) else 0
            tl.append({"t": round(now, 3), "event": "ApiKeyOwnerHashOnly recorded; ApiKeyVacuum not yet", "walBytes": wal0})
        if have_vac or have_ann:
            tl.append({"t": round(now, 3), "event": "ApiKeyVacuum already recorded - too late to interrupt", "walBytes": os.path.getsize(wal) if os.path.exists(wal) else 0})
            print(json.dumps({"killed": False, "reason": "vacuum already finished", "timeline": tl}))
            return 3
        if have_hash:
            w = os.path.getsize(wal) if os.path.exists(wal) else 0
            grew = w - (wal0 or 0)
            if grew >= args.min_wal_growth or (now - first) >= args.max_wait:
                pids = _app_pids(args.pub)
                tl.append({"t": round(now, 3), "event": "kill", "walBytes": w, "walGrowth": grew, "sinceHashOnly": round(now - first, 3), "pids": pids})
                if not pids:
                    print(json.dumps({"killed": False, "reason": "no ShiftManager.exe of --pub found", "timeline": tl}))
                    return 4
                for pid in pids:
                    subprocess.run(["taskkill", "/F", "/T", "/PID", str(pid)], capture_output=True)
                time.sleep(1.0)
                alive = _app_pids(args.pub)
                tl.append({"t": round(time.time() - t0, 3), "event": "after kill", "stillAlive": alive})
                print(json.dumps({"killed": not alive, "timeline": tl}))
                return 0 if not alive else 5
        time.sleep(0.005)
    print(json.dumps({"killed": False, "reason": "timeout waiting for the migration", "timeline": tl}))
    return 2


def _killwatch_on_log(args, t0):
    """Trigger on the app's own file log instead of the database: EF writes the warning "The migration operation 'VACUUM;' from migration 'ApiKeyVacuum' cannot be
    executed in a transaction" immediately BEFORE it runs the statement, so that line marks the start of the VACUUM; kill ``--delay`` seconds later (the VACUUM of a
    large database is then mid-way).  Works whatever the journal mode is (a rollback-journal VACUUM locks the database for readers, so polling the history table cannot)."""
    import glob
    marker = "from migration 'ApiKeyVacuum'"
    pattern = os.path.join(args.pub, "App_Data", "logs", "shiftmanager-*.log")
    tl = []
    while time.time() - t0 < args.timeout:
        for f in glob.glob(pattern):
            try:
                with open(f, "r", encoding="utf-8", errors="replace") as fh:
                    txt = fh.read()
            except OSError:
                continue
            if marker in txt:
                tl.append({"t": round(time.time() - t0, 3), "event": "VACUUM warning in the app log; kill in %.1fs" % args.delay})
                time.sleep(args.delay)
                pids = _app_pids(args.pub)
                tl.append({"t": round(time.time() - t0, 3), "event": "kill", "pids": pids})
                if not pids:
                    print(json.dumps({"killed": False, "reason": "no ShiftManager.exe of --pub found", "timeline": tl}))
                    return 4
                for pid in pids:
                    subprocess.run(["taskkill", "/F", "/T", "/PID", str(pid)], capture_output=True)
                time.sleep(1.0)
                alive = _app_pids(args.pub)
                tl.append({"t": round(time.time() - t0, 3), "event": "after kill", "stillAlive": alive})
                print(json.dumps({"killed": not alive, "timeline": tl}))
                return 0 if not alive else 5
        time.sleep(0.05)
    print(json.dumps({"killed": False, "reason": "timeout waiting for the VACUUM warning", "timeline": tl}))
    return 2


def cmd_logs(args):
    dst = _out("logs_%s" % args.name)
    os.makedirs(dst, exist_ok=True)
    src = os.path.join(args.pub, "App_Data", "logs")
    n = 0
    if os.path.isdir(src):
        for f in os.listdir(src):
            shutil.copy2(os.path.join(src, f), os.path.join(dst, f))
            n += 1
    cfg = common.load_config(require_running=False)
    for p in (cfg.raw.get("logOut"), cfg.raw.get("logErr")):
        if p and os.path.exists(p):
            shutil.copy2(p, os.path.join(dst, "%s_%s" % (args.name, os.path.basename(p))))
            n += 1
    print(json.dumps({"copied": n, "to": dst}))


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("sentinels").set_defaults(fn=cmd_sentinels)
    p = sub.add_parser("plainscan")
    p.add_argument("files", nargs="+")
    p.add_argument("--out")
    p.set_defaults(fn=cmd_plainscan)
    p = sub.add_parser("state")
    p.add_argument("name")
    p.add_argument("--db")
    p.set_defaults(fn=cmd_state)
    p = sub.add_parser("ballast")
    p.add_argument("src")
    p.add_argument("dst")
    p.add_argument("mb", type=int)
    p.set_defaults(fn=cmd_ballast)
    p = sub.add_parser("killwatch")
    p.add_argument("--pub", required=True)
    p.add_argument("--db")
    p.add_argument("--timeout", type=float, default=600.0)
    p.add_argument("--min-wal-growth", type=int, default=2 << 20)
    p.add_argument("--max-wait", type=float, default=3.0)
    p.add_argument("--log-trigger", action="store_true", help="trigger on the 'VACUUM;' warning of the app's file log instead of polling the database")
    p.add_argument("--delay", type=float, default=3.0, help="with --log-trigger: seconds between the warning and the kill")
    p.set_defaults(fn=cmd_killwatch)
    p = sub.add_parser("logs")
    p.add_argument("name")
    p.add_argument("--pub", required=True)
    p.set_defaults(fn=cmd_logs)
    a = ap.parse_args(argv)
    return a.fn(a) or 0


if __name__ == "__main__":
    sys.exit(main())
