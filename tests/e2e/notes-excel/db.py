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
