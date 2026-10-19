"""Database helpers for the isolated notes-excel E2E harness.

* Read helpers (``q``, ``scalar``, ``count``, ...) open the ISOLATED instance's DB with ``mode=ro`` and
  ``PRAGMA query_only``. They can never write.
* ``fixture_write`` is the ONLY write path for test fixtures. It refuses any file outside
  ``%TEMP%\\sm-notes-db`` and requires a ``QA-`` label that is written to an audit log in the evidence folder.
* ``backup_db`` / the CLI (``python db.py backup SRC DST``) copy a database with the SQLite ONLINE BACKUP API
  (the source is opened ``mode=ro``). ``run_isolated.ps1`` and ``snapshot.ps1`` use that CLI - it needs no
  running instance, so importing this module never touches the network or the env file.

CLI:
    python db.py backup <src> <dst>     online backup; <dst> must not exist
    python db.py describe <db>          JSON: integrity, latest EF migration, table list
"""
import datetime
import hashlib
import json
import os
import pathlib
import re
import sqlite3
import sys
import time

import common
from common import ConfigError, DB_DIR

QA_LABEL_RE = re.compile(r"^QA-[A-Za-z0-9._-]+$")
_WRITE_VERBS = ("INSERT", "REPLACE", "UPDATE", "DELETE")


def _ro_uri(path):
    return pathlib.Path(os.path.abspath(path)).as_uri() + "?mode=ro"


def db_path():
    """The isolated instance's DB file (validated against the recorded start-up connection string)."""
    return common.load_config(require_running=False).db


def immutable_scalar(path, sql, params=()):
    """First column of the first row of a query against a FROZEN file (the source snapshot), opened ``mode=ro&immutable=1``:
    SQLite then neither locks it nor creates ``-wal`` / ``-shm`` files next to it."""
    uri = pathlib.Path(os.path.abspath(path)).as_uri() + "?mode=ro&immutable=1"
    conn = sqlite3.connect(uri, uri=True, timeout=30)
    try:
        row = conn.execute(sql, params).fetchone()
        return row[0] if row else None
    finally:
        conn.close()


def connect_ro(path=None):
    conn = sqlite3.connect(_ro_uri(path or db_path()), uri=True, timeout=30)
    conn.execute("PRAGMA query_only = ON")
    return conn


def q(sql, params=(), path=None):
    """Read-only query against the isolated instance DB -> list of dicts."""
    conn = connect_ro(path)
    try:
        cur = conn.execute(sql, params)
        cols = [d[0] for d in cur.description] if cur.description else []
        return [dict(zip(cols, r)) for r in cur.fetchall()]
    finally:
        conn.close()


def scalar(sql, params=(), path=None):
    rows = q(sql, params, path)
    if not rows:
        return None
    return list(rows[0].values())[0]


def table_exists(name, path=None):
    return scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=?", (name,), path) == 1


def columns(table, path=None):
    return [r["name"] for r in q(f'PRAGMA table_info("{table}")', (), path)]


def count(table, where="1=1", params=(), path=None):
    """``SELECT COUNT(*) FROM table WHERE ...`` - ``table`` must be an identifier (no quoting tricks)."""
    if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", table):
        raise ValueError(f"not a table identifier: {table!r}")
    return scalar(f'SELECT COUNT(*) FROM "{table}" WHERE {where}', params, path)


def latest_migration(path=None):
    return scalar("SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1", (), path)


def wait_for(predicate, timeout=10.0, interval=0.2, what="condition"):
    """Condition wait on DATABASE state (background workers write after the HTTP response): polls ``predicate()`` until it is truthy
    or ``timeout`` seconds pass. Returns its value; raises ``TimeoutError`` naming ``what``. Not a sleep: it returns as soon as
    the condition holds."""
    deadline = time.monotonic() + timeout
    while True:
        value = predicate()
        if value:
            return value
        if time.monotonic() >= deadline:
            raise TimeoutError(f"timed out after {timeout} s waiting for {what}")
        time.sleep(interval)


def user_id(email, path=None):
    """Id of the user with this e-mail (case-insensitive) or ``None``."""
    return scalar("SELECT Id FROM Users WHERE lower(Email) = lower(?)", (common.persona_email(email),), path)


def next_id(table, path=None):
    """The next free ``Id`` of ``table`` (``max(Id, sqlite_sequence)+1``) - for generators that assign ids explicitly."""
    if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", table):
        raise ValueError(f"not a table identifier: {table!r}")
    top = scalar(f'SELECT COALESCE(MAX(Id), 0) FROM "{table}"', (), path) or 0
    seq = scalar("SELECT seq FROM sqlite_sequence WHERE name = ?", (table,), path) if table_exists("sqlite_sequence", path) else None
    return max(top, seq or 0) + 1


# Tables whose rows the notes/calendar baselines care about: (table, first-date column, last-date column).
_DATED_TABLES = (
    ("ShiftInstances", "WorkDate", "WorkDate"),
    ("Chores", "Date", "Date"),
    ("OnDuties", "Date", "Date"),
    ("TimeOffRequests", "StartDate", "EndDate"),
    ("CalendarDayNotes", "Date", "Date"),
    ("CalendarTextEntries", "Date", "Date"),
)


def week_is_clean(window_start, days=7, path=None):
    """True when no calendar data (shift instances, chores, on-duty, time off, day notes, text entries) overlaps
    ``window_start .. window_start+days-1`` in the isolated DB."""
    first = window_start.isoformat()
    last = (window_start + datetime.timedelta(days=days - 1)).isoformat()
    for table, start_col, end_col in _DATED_TABLES:
        if not table_exists(table, path):
            continue
        # a row overlaps the window when it starts on/before the last day and ends on/after the first day
        n = scalar(f'SELECT COUNT(*) FROM "{table}" WHERE substr("{start_col}", 1, 10) <= ? AND substr("{end_col}", 1, 10) >= ?',
                   (last, first), path)
        if n:
            return False
    return True


def snapshot_last_date(src=None):
    """Last calendar day (``datetime.date``) any row of the FROZEN source snapshot covers - shift instances, chores, on-duty, time off, day
    notes, text entries - or ``None`` when it holds no dated row. Every date up to it is a frozen snapshot value: it is the same whatever
    day the run happens, so the baseline normalizer never turns it into a window-relative token."""
    if src is None:
        src = common.load_config(require_running=False).raw.get("sourceDb")
    if not src or not os.path.exists(src):
        raise ConfigError(f"source snapshot {src!r} is not readable")
    last = None
    for table, _start_col, end_col in _DATED_TABLES:
        if not immutable_scalar(src, "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?", (table,)):
            continue
        top = immutable_scalar(src, f'SELECT MAX(substr("{end_col}", 1, 10)) FROM "{table}"')
        if top:
            day = datetime.date.fromisoformat(top)
            last = day if last is None or day > last else last
    return last


def first_clean_week(start=None, weeks=2, max_search_weeks=60, path=None):
    """The first Sunday on/after ``start`` (default ``common.future_week_start()``) from which ``weeks`` consecutive
    weeks hold no calendar data at all - the "first clean future week" every baseline and fixture works in.

    The date is computed at run time (never hard-coded) and recorded in the evidence. Raises when none is found."""
    day = start or common.future_week_start()
    for _ in range(max_search_weeks):
        if week_is_clean(day, days=7 * weeks, path=path):
            return day
        day += datetime.timedelta(days=7)
    raise RuntimeError(f"no clean {weeks}-week window within {max_search_weeks} weeks after {start or common.future_week_start()}")


def clean_window(weeks=3, start=None, path=None):
    """``common.Window`` over the first ``weeks`` consecutive clean future weeks (default 3: a, b, c)."""
    return common.Window(first_clean_week(start=start, weeks=weeks, path=path))


# Tables that change on every request / login and carry no domain meaning for a before/after diff.
DIFF_NOISE_TABLES = frozenset({
    # SQLite / EF bookkeeping
    "sqlite_sequence", "__EFMigrationsHistory", "__EFMigrationsLock",
    # request, telemetry and audit logs: written by every page load
    "ApiRequestLogs", "EmailApiLogs", "GriffinApiLogs", "PerformanceMetrics", "ClientAnalyticsEvents", "ClientErrors", "AuditLogs",
    # written asynchronously by the notification worker after the request that caused them: an earlier step's rows can land inside a later
    # before/after window (the archive import itself creates none)
    "UserNotifications",
})
# An EXPLICIT list on purpose: suffix rules ("...Sessions", "...Logs") would hide the domain tables DraftSessions and DutyRotationLogs.


def is_diff_noise(table):
    """Request / audit / telemetry tables change with every page load: never part of a domain DB diff."""
    return table in DIFF_NOISE_TABLES


_SNAPSHOT_MAX_IDS = {}


def snapshot_max_id(table):
    """Highest ``Id`` of ``table`` in the FROZEN source snapshot (0 when empty). A row with a higher id was created after the snapshot."""
    if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", table):
        raise ValueError(f"not a table identifier: {table!r}")
    if table not in _SNAPSHOT_MAX_IDS:
        src = common.load_config(require_running=False).raw.get("sourceDb")
        if not src or not os.path.exists(src):
            raise ConfigError(f"source snapshot {src!r} is not readable")
        _SNAPSHOT_MAX_IDS[table] = immutable_scalar(src, f'SELECT COALESCE(MAX(Id), 0) FROM "{table}"') or 0
    return _SNAPSHOT_MAX_IDS[table]


def is_new_row(table, row_id):
    """True when ``row_id`` of ``table`` was created after the frozen snapshot (i.e. during the run)."""
    return row_id is not None and row_id > snapshot_max_id(table)


def table_digests(tables=None, ignore=DIFF_NOISE_TABLES, path=None):
    """``{table: {rowid: sha1(row)}}`` of the isolated DB - the "before" and "after" of a DB diff.

    Every table (except SQLite internals and ``ignore``) is read ``mode=ro``; a row is identified by its rowid."""
    conn = connect_ro(path)
    try:
        names = tables or [r[0] for r in conn.execute(
            "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name")]
        out = {}
        for name in names:
            if name in ignore:
                continue
            rows = {}
            for r in conn.execute(f'SELECT rowid, * FROM "{name}"'):
                rows[r[0]] = hashlib.sha1(repr(r[1:]).encode("utf-8", "replace")).hexdigest()
            out[name] = rows
        return out
    finally:
        conn.close()


def diff_digests(before, after):
    """Compare two ``table_digests`` results -> ``{table: {"added": [rowid], "removed": [rowid], "changed": [rowid]}}``
    for the tables that differ only."""
    result = {}
    for table in sorted(set(before) | set(after)):
        b, a = before.get(table, {}), after.get(table, {})
        added = sorted(k for k in a if k not in b)
        removed = sorted(k for k in b if k not in a)
        changed = sorted(k for k in a if k in b and a[k] != b[k])
        if added or removed or changed:
            result[table] = {"added": added, "removed": removed, "changed": changed}
    return result


_SENSITIVE_COLUMN = re.compile(r"(?i)password|salt|keyhash|plaintextkey|secret|token")


def rows_by_rowid(table, rowids, path=None):
    """Full rows of ``table`` for the given rowids (``mode=ro``) as dicts; secret-looking columns are withheld."""
    if not rowids:
        return []
    if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", table):
        raise ValueError(f"not a table identifier: {table!r}")
    marks = ",".join("?" for _ in rowids)
    rows = q(f'SELECT rowid AS _rowid, * FROM "{table}" WHERE rowid IN ({marks}) ORDER BY rowid', tuple(rowids), path)
    for r in rows:
        for col in list(r):
            if _SENSITIVE_COLUMN.search(col):
                r[col] = "<withheld>"
    return rows


# --------------------------------------------------------------------------------------------------
# Fixture writes (test-only data on the isolated copy)
# --------------------------------------------------------------------------------------------------
_fixture_seq = 0


def qa_label(name):
    """``qa_label('freetext')`` -> ``'QA-freetext-<run id>'`` - the label every fixture row must carry."""
    label = f"QA-{name}-{common.run_id()}"
    if not QA_LABEL_RE.match(label):
        raise ValueError(f"label contains characters outside [A-Za-z0-9._-]: {label!r}")
    return label


def _assert_fixture_path(path):
    if not path.lower().endswith(".db"):
        raise ConfigError(f"fixture_write refuses {path!r}: not a .db file")
    if not common.is_inside(path, DB_DIR):
        raise ConfigError(f"fixture_write refuses {path!r}: outside {DB_DIR}")


def fixture_write(sql, params=(), *, label, path=None):
    """Execute ONE INSERT/REPLACE/UPDATE/DELETE on a database under ``%TEMP%\\sm-notes-db``.

    * ``label`` (required) must look like ``QA-<name>``; every write is appended to
      ``<evidence>/fixture_writes.jsonl`` with the label, so a run's fixtures can be found and removed.
    * INSERT/REPLACE statements must carry the label themselves (in the SQL text or in a bound parameter),
      so the created rows are recognisable in the DB. UPDATE/DELETE are label-logged only.
    * Anything else (DDL, PRAGMA, ATTACH, several statements) is refused.

    Returns ``(rowcount, lastrowid)``.
    """
    if not QA_LABEL_RE.match(label or ""):
        raise ValueError(f"fixture_write needs a label like 'QA-<name>', got {label!r}")
    target = path or db_path()
    _assert_fixture_path(target)

    verb = (sql.lstrip().split(None, 1) or [""])[0].upper()
    if verb not in _WRITE_VERBS:
        raise ValueError(f"fixture_write accepts only {_WRITE_VERBS}, got {verb!r}")
    if verb in ("INSERT", "REPLACE"):
        carries = label in sql or any(isinstance(p, str) and label in p for p in params)
        if not carries:
            raise ValueError(f"INSERT does not carry its label {label!r} in the SQL text or a bound parameter")

    conn = sqlite3.connect(target, timeout=30)
    try:
        conn.execute("PRAGMA busy_timeout = 30000")
        conn.execute("PRAGMA foreign_keys = ON")
        cur = conn.execute(sql, params)  # sqlite3 refuses a second statement here
        conn.commit()
        result = (cur.rowcount, cur.lastrowid)
    finally:
        conn.close()

    global _fixture_seq
    _fixture_seq += 1
    entry = {"seq": _fixture_seq, "t": time.strftime("%Y-%m-%dT%H:%M:%S"), "label": label, "db": target,
             "sql": sql, "params": [common.redact(str(p)) for p in params], "rowcount": result[0],
             "lastrowid": result[1]}
    with open(os.path.join(common.evid_dir(), "fixture_writes.jsonl"), "a", encoding="utf-8") as f:
        f.write(json.dumps(entry, ensure_ascii=False) + "\n")
    return result


def fixture_insert_many(table, columns, rows, *, label, label_column=None, path=None, chunk=5000):
    """Bulk INSERT for the synthetic-data generator (``fixtures/make_dense_data.py``) - same guards as ``fixture_write``.

    * the database must be a ``.db`` file under ``%TEMP%\\sm-notes-db``; the CALLER guarantees the instance is stopped;
    * ``table`` / ``columns`` must be plain identifiers; values are always bound parameters;
    * ``label`` (``QA-<name>``) is written to ``<evidence>/fixture_writes.jsonl`` with the table and the row count.
      When ``label_column`` is given, EVERY row must carry the label in that column (users, titles, notes), so the
      generated rows are recognisable in the DB; tables without a free-text column are label-logged only.

    Returns the number of rows inserted."""
    if not QA_LABEL_RE.match(label or ""):
        raise ValueError(f"fixture_insert_many needs a label like 'QA-<name>', got {label!r}")
    ident = re.compile(r"[A-Za-z_][A-Za-z0-9_]*")
    if not ident.fullmatch(table) or not all(ident.fullmatch(c) for c in columns):
        raise ValueError("table and column names must be plain identifiers")
    target = path or db_path()
    _assert_fixture_path(target)
    if label_column is not None:
        idx = list(columns).index(label_column)
        for r in rows:
            if label not in str(r[idx]):
                raise ValueError(f"row does not carry the label {label!r} in {label_column}: {r[idx]!r}")
    quoted = ",".join('"' + c + '"' for c in columns)
    sql = f'INSERT INTO "{table}" ({quoted}) VALUES ({",".join("?" for _ in columns)})'
    conn = sqlite3.connect(target, timeout=60)
    total = 0
    try:
        conn.execute("PRAGMA busy_timeout = 60000")
        conn.execute("PRAGMA foreign_keys = ON")
        for i in range(0, len(rows), chunk):
            part = rows[i:i + chunk]
            conn.executemany(sql, part)
            total += len(part)
        conn.commit()
    finally:
        conn.close()
    global _fixture_seq
    _fixture_seq += 1
    entry = {"seq": _fixture_seq, "t": time.strftime("%Y-%m-%dT%H:%M:%S"), "label": label, "db": target, "bulk": True,
             "table": table, "rows": total, "labelColumn": label_column}
    with open(os.path.join(common.evid_dir(), "fixture_writes.jsonl"), "a", encoding="utf-8") as f:
        f.write(json.dumps(entry, ensure_ascii=False) + "\n")
    return total


# --------------------------------------------------------------------------------------------------
# Online backup (used by run_isolated.ps1 / snapshot.ps1 through the CLI below)
# --------------------------------------------------------------------------------------------------
def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def backup_db(src, dst):
    """Copy ``src`` -> ``dst`` with the SQLite online-backup API; ``src`` is opened ``mode=ro``.

    ``dst`` must not exist (callers delete the stale file and its -wal/-shm first, so a failure to delete
    - a locked file - is reported where it happens). Verifies ``PRAGMA integrity_check`` on the result.
    """
    src = os.path.abspath(src)
    dst = os.path.abspath(dst)
    if not os.path.exists(src):
        raise FileNotFoundError(src)
    if os.path.exists(dst):
        raise FileExistsError(f"{dst} already exists; remove it (and its -wal/-shm) first")
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    s = sqlite3.connect(_ro_uri(src), uri=True, timeout=60)
    d = sqlite3.connect(dst)
    try:
        s.backup(d)
    finally:
        d.close()
        s.close()
    chk = sqlite3.connect(dst)
    try:
        verdict = chk.execute("PRAGMA integrity_check").fetchone()[0]
    finally:
        chk.close()
    if verdict != "ok":
        raise RuntimeError(f"integrity_check on the copy failed: {verdict}")
    for suffix in ("-wal", "-shm"):  # a clean backup leaves no sidecar files; make sure none was left behind
        if os.path.exists(dst + suffix):
            raise RuntimeError(f"unexpected sidecar after backup: {dst + suffix}")
    return {"dst": dst, "bytes": os.path.getsize(dst), "sha256": sha256_file(dst)}


def describe(path):
    conn = sqlite3.connect(_ro_uri(path), uri=True, timeout=30)
    try:
        conn.execute("PRAGMA query_only = ON")
        tables = [r[0] for r in conn.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name")]
        last = None
        if "__EFMigrationsHistory" in tables:
            row = conn.execute("SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1").fetchone()
            last = row[0] if row else None
        users = conn.execute("SELECT COUNT(*) FROM Users").fetchone()[0] if "Users" in tables else None
        return {"integrity": conn.execute("PRAGMA quick_check").fetchone()[0], "latestMigration": last,
                "tableCount": len(tables), "userCount": users, "sha256": sha256_file(path),
                "bytes": os.path.getsize(path)}
    finally:
        conn.close()


def _main(argv):
    if len(argv) == 4 and argv[1] == "backup":
        print(json.dumps(backup_db(argv[2], argv[3])))
        return 0
    if len(argv) == 3 and argv[1] == "describe":
        print(json.dumps(describe(argv[2])))
        return 0
    print(__doc__, file=sys.stderr)
    return 64


if __name__ == "__main__":
    sys.exit(_main(sys.argv))
