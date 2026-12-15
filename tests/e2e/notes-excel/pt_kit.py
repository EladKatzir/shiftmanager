"""PT-00: playtest repro kit for the browser lanes 2-5 (test-only; never touches lane 1 except one READ-ONLY online backup).

The owner's playtest ran on lane 1 (127.0.0.1:5199, ``%TEMP%\\sm-notes-db\\app.db``). The PT tasks need that data - the users, desks, molecules, shifts and
assignments of the playtest - on a lane of their own, with working logins for the two people the owner played (``yuval@d360.dom``, ``talia@d360.dom``).
``run_isolated.ps1 -SourceDb <lane-1 db>`` is refused on purpose (a lane never starts from another lane's instance database), so the kit does the two
steps the analysis agent did by hand:

    snapshot_lane1_db(dest_dir=None) -> path     a read-only online backup (SQLite backup API, source opened ``mode=ro``) of lane 1's DB into
                                                 ``%TEMP%\\sm-notes-playtest-snap\\playtest_<UTC stamp>.db`` (a folder that belongs to NO lane, so every
                                                 lane may start from it: ``run_isolated.ps1 -Lane N -SourceDb <that file>``). The destination must be under
                                                 %TEMP% and outside every lane's folders, every publish folder, every build checkout and the frozen snapshot.
    set_test_login(db_path, emails=...)          sets the app's own password scheme (PBKDF2-SHA256, 100,000 iterations, 16-byte salt, 32-byte hash) from
                                                 ``SM_TEST_PWD`` for the given e-mails. REFUSES unless ``db_path`` is exactly the ``app.db`` of lane 2, 3, 4
                                                 or 5 (never lane 1, never any other file). The password is never printed, logged or returned.
    login(context, email)                        ``ui.login`` (the real login form); refuses on lane 1.

CLI (the lane of ``set-logins`` comes from ``SM_LANE``, set in the SAME command line):

    python pt_kit.py snapshot [--dest DIR]       -> one JSON line {dst, bytes, sha256, ...}; a ``.json`` sidecar with the same facts sits next to the file
    python pt_kit.py latest   [--dest DIR]       -> the newest snapshot's path (bare, for ``-SourceDb (python ... latest)``)
    $env:SM_LANE='3'; python pt_kit.py set-logins [email ...]      (default: yuval and talia; the lane's DB must exist, the instance may run)

The proof is ``test_pt00_kit_selftest.py`` (``python test_pt00_kit_selftest.py`` = the offline half; ``run_e2e.py --lane N --only test_pt00*`` = with the
logins on a lane that holds the snapshot).
"""
import argparse
import datetime
import hashlib
import json
import os
import re
import sqlite3
import sys

import common
import db
import lane as lane_table
from common import ConfigError

PLAYTEST_EMAILS = ("yuval@d360.dom", "talia@d360.dom")
SNAPSHOT_FOLDER = "sm-notes-playtest-snap"       # %TEMP%\sm-notes-playtest-snap: no lane suffix, not inside any lane's folder
SNAPSHOT_PREFIX = "playtest_"
SNAPSHOT_RE = re.compile(r"^playtest_(\d{8}T\d{6}Z)(?:-(\d+))?\.db$")

# the app's password scheme (Models/PasswordHasher.cs): Rfc2898DeriveBytes(password, salt, 100_000, SHA256) -> 32 bytes, salt 16 random bytes
PBKDF2_ITERATIONS = 100_000
SALT_BYTES = 16
HASH_BYTES = 32

# folders directly under %TEMP% that no snapshot may be written into (a lane's publish folder is written by the app; the checkouts and the frozen
# source snapshot are shared read-only)
_FORBIDDEN_TOP_FOLDER = re.compile(r"^(?:sm-notes-pub|sm-notes-wt|sm-notes-src)", re.IGNORECASE)


# --------------------------------------------------------------------------------------------------
# Paths
# --------------------------------------------------------------------------------------------------
def default_snapshot_dir():
    return os.path.join(common.TEMP_DIR, SNAPSHOT_FOLDER)


def lane_db_path(lane):
    """The ``app.db`` of a lane (derived from the lane table; no I/O)."""
    return os.path.join(lane_table.lane_spec(lane, common.TEMP_DIR).db_dir, "app.db")


def _lane_folders(lane):
    spec = lane_table.lane_spec(lane, common.TEMP_DIR)
    return [spec.db_dir, spec.evid_root, spec.log_dir, spec.wt_root, spec.dense_dir]


def _top_folder_under_temp(path):
    rel = os.path.relpath(os.path.realpath(os.path.abspath(path)), common.TEMP_DIR)
    return rel.split(os.sep, 1)[0]


def _check_snapshot_destination(dest_dir):
    """A snapshot is written into %TEMP%, never into a folder of any lane (lane 1 is the owner's playtest instance; lanes 2-5 belong to other agents), a
    publish folder, a build checkout or the frozen source snapshot. Raises ConfigError BEFORE anything is created."""
    if not dest_dir or not str(dest_dir).strip():
        raise ConfigError("the snapshot destination is empty")
    if os.name == "nt" and not os.path.splitdrive(dest_dir)[0]:
        raise ConfigError(f"the snapshot destination {dest_dir!r} has no drive letter (Windows Python would resolve it against the drive root)")
    if not common.is_inside(dest_dir, common.TEMP_DIR) or common._norm_path(dest_dir) == common._norm_path(common.TEMP_DIR):
        raise ConfigError(f"the snapshot destination {dest_dir!r} must be a folder inside {common.TEMP_DIR}")
    for lane in lane_table.LANES:
        for folder in _lane_folders(lane):
            if common.is_inside(dest_dir, folder):
                owner = "the owner's playtest instance (lane 1)" if lane == 1 else f"lane {lane}"
                raise ConfigError(f"the snapshot destination {dest_dir!r} lies inside {folder}, a folder of {owner}; use {default_snapshot_dir()}")
    top = _top_folder_under_temp(dest_dir)
    if _FORBIDDEN_TOP_FOLDER.match(top):
        raise ConfigError(f"the snapshot destination {dest_dir!r} lies inside {os.path.join(common.TEMP_DIR, top)} (a publish folder, build checkout or the frozen snapshot); "
                          f"use {default_snapshot_dir()}")


# --------------------------------------------------------------------------------------------------
# 1. The snapshot of lane 1's database (read-only)
# --------------------------------------------------------------------------------------------------
def _snapshot(source, dest_dir, now=None):
    """Online backup of ``source`` (opened ``mode=ro``) into ``<dest_dir>\\playtest_<UTC stamp>.db``; -> info dict. The destination is checked first."""
    _check_snapshot_destination(dest_dir)
    if not os.path.isfile(source):
        raise ConfigError(f"{source} does not exist (is lane 1's database where the README says?)")
    now = now or datetime.datetime.now(datetime.timezone.utc)
    stamp = now.strftime("%Y%m%dT%H%M%SZ")
    os.makedirs(dest_dir, exist_ok=True)
    dst, n = os.path.join(dest_dir, f"{SNAPSHOT_PREFIX}{stamp}.db"), 1
    while os.path.exists(dst):                                  # db.backup_db refuses to overwrite: two snapshots in one second get a counter
        n += 1
        dst = os.path.join(dest_dir, f"{SNAPSHOT_PREFIX}{stamp}-{n}.db")
    st = os.stat(source)
    info = db.backup_db(source, dst)                           # source opened mode=ro; integrity_check on the copy; no -wal/-shm left behind
    info.update({"source": os.path.abspath(source), "sourceBytesAtStart": st.st_size, "createdUtc": now.isoformat(timespec="seconds"),
                 "note": "read-only online backup; the source was opened mode=ro"})
    sidecar = os.path.splitext(dst)[0] + ".json"
    with open(sidecar, "w", encoding="utf-8") as f:
        json.dump(info, f, indent=1)
    return info


def snapshot_lane1_db(dest_dir=None):
    """Snapshot lane 1's database (``%TEMP%\\sm-notes-db\\app.db``, read-only) into ``dest_dir`` (default ``%TEMP%\\sm-notes-playtest-snap``). -> the path."""
    return snapshot_lane1_db_info(dest_dir)["dst"]


def snapshot_lane1_db_info(dest_dir=None):
    return _snapshot(lane_db_path(1), dest_dir or default_snapshot_dir())


def latest_snapshot(dest_dir=None):
    """The newest ``playtest_*.db`` of the snapshot folder (by its UTC stamp)."""
    folder = dest_dir or default_snapshot_dir()
    found = []
    for name in (os.listdir(folder) if os.path.isdir(folder) else []):
        m = SNAPSHOT_RE.match(name)
        if m:
            found.append(((m.group(1), int(m.group(2) or 1)), name))       # the stamp, then the counter of a same-second snapshot
    if not found:
        raise ConfigError(f"no playtest snapshot in {folder}; run: python tests\\e2e\\notes-excel\\pt_kit.py snapshot")
    return os.path.join(folder, max(found)[1])


# --------------------------------------------------------------------------------------------------
# 2. The test logins (lanes 2-5 only)
# --------------------------------------------------------------------------------------------------
def pbkdf2_hash(password, salt):
    return hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, PBKDF2_ITERATIONS, HASH_BYTES)


def password_matches(password, hash_bytes, salt_bytes):
    """The app's ``PasswordHasher.Verify`` (an SSO user with an empty hash / salt never matches)."""
    if not hash_bytes or not salt_bytes or len(salt_bytes) < 8:
        return False
    import hmac
    return hmac.compare_digest(bytes(hash_bytes), pbkdf2_hash(password, bytes(salt_bytes)))


def lane_of_db(db_path):
    """2..5 when ``db_path`` is exactly that lane's ``app.db``; ConfigError for lane 1 (the owner's playtest instance) and for every other path.
    Pure: the file is not opened."""
    given = common._norm_path(db_path)
    for lane in lane_table.LANES:
        if given == common._norm_path(lane_db_path(lane)):
            if lane == 1:
                raise ConfigError(f"refusing to write {db_path}: it is lane 1's database - the owner's live playtest instance. Test logins are set on a COPY "
                                  "in lane 2-5 only (README, 'Playtest repro')")
            return lane
    raise ConfigError(f"refusing to write {db_path}: it is not the app.db of lane 2, 3, 4 or 5 "
                      f"({', '.join(lane_db_path(n) for n in lane_table.LANES if n != 1)})")


def _apply_login(conn, emails, password):
    """Set the PBKDF2 password of every e-mail in ``conn``'s Users table, all or none (every e-mail must exist exactly once and be active); clears a failed-login
    count / lock-out so the login works. -> ``[{email, userId, mustChangePassword}]`` (no secret)."""
    if not password:
        raise ConfigError("no test password")
    columns = {r[1] for r in conn.execute("PRAGMA table_info(Users)")}
    missing = {"Id", "Email", "PasswordHash", "PasswordSalt", "IsActive"} - columns
    if missing:
        raise ConfigError(f"the Users table lacks the column(s) {sorted(missing)}: not an application database")
    plan = []
    for email in emails:
        rows = conn.execute("SELECT Id, IsActive FROM Users WHERE lower(Email) = lower(?)", (email,)).fetchall()
        if not rows:
            raise ConfigError(f"no user {email!r} in this database - it is not the playtest snapshot (README, 'Playtest repro')")
        if len(rows) > 1:
            raise ConfigError(f"{len(rows)} users match {email!r}")
        if not rows[0][1]:
            raise ConfigError(f"user {email!r} (id {rows[0][0]}) is inactive: the login would be refused")
        plan.append((email, rows[0][0]))
    extra = [c for c in ("FailedLoginAttempts", "LockoutEnd") if c in columns]
    sets = ", ".join(["PasswordHash = ?", "PasswordSalt = ?"] + (["FailedLoginAttempts = 0"] if "FailedLoginAttempts" in extra else [])
                     + (["LockoutEnd = NULL"] if "LockoutEnd" in extra else []))
    results = []
    with conn:                                                  # one transaction: all or none
        for email, user_id in plan:
            salt = os.urandom(SALT_BYTES)
            cur = conn.execute(f"UPDATE Users SET {sets} WHERE Id = ?", (pbkdf2_hash(password, salt), salt, user_id))
            if cur.rowcount != 1:
                raise ConfigError(f"updating user {user_id} changed {cur.rowcount} rows")
    for email, user_id in plan:                                 # read back: the app's own check passes
        row = conn.execute("SELECT PasswordHash, PasswordSalt" + (", MustChangePassword" if "MustChangePassword" in columns else "")
                           + " FROM Users WHERE Id = ?", (user_id,)).fetchone()
        if not password_matches(password, row[0], row[1]):
            raise ConfigError(f"user {user_id}: the stored password does not verify after the update")
        results.append({"email": email, "userId": user_id, "mustChangePassword": bool(row[2]) if len(row) > 2 else None})
    return results


def set_test_login(db_path, emails=PLAYTEST_EMAILS):
    """Set the password from ``SM_TEST_PWD`` (never printed or returned) for ``emails`` in the lane-2..5 database ``db_path``. -> ``[{email, userId, ...}]``."""
    lane = lane_of_db(db_path)                                   # the path decides first: nothing is opened for a refused file
    password = common.get_password()
    if not os.path.isfile(db_path):
        raise ConfigError(f"{db_path} does not exist - start lane {lane} first (run_isolated.ps1 -Lane {lane} -SourceDb <snapshot>)")
    conn = sqlite3.connect(db_path, timeout=30)
    try:
        conn.execute("PRAGMA busy_timeout = 30000")
        results = _apply_login(conn, list(emails), password)
    finally:
        conn.close()
    _audit(lane, {"event": "set_test_login", "db": db_path, "users": [{"email": r["email"], "userId": r["userId"]} for r in results]})
    return results


def _audit(lane, entry):
    """One line in the lane's evidence root (``pt_kit_audit.jsonl``): who was given the test password, when. No password, hash or salt."""
    folder = lane_table.lane_spec(lane, common.TEMP_DIR).evid_root
    os.makedirs(folder, exist_ok=True)
    entry = dict(entry, t=datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds"))
    with open(os.path.join(folder, "pt_kit_audit.jsonl"), "a", encoding="utf-8") as f:
        f.write(json.dumps(entry) + "\n")


def login(context, email):
    """Log ``email`` in through the real login form (``ui.login``: ``SM_TEST_PWD``); returns the page. Refuses on lane 1."""
    if common.LANE == 1:
        raise ConfigError("pt_kit.login: lane 1 is the owner's playtest instance; log in on lane 2-5 (--lane N / SM_LANE=N)")
    import ui                                                    # lazily: the CLI needs no browser library
    return ui.login(context, email)


# --------------------------------------------------------------------------------------------------
# CLI
# --------------------------------------------------------------------------------------------------
def main(argv):
    ap = argparse.ArgumentParser(prog="pt_kit.py", description="PT-00 playtest repro kit (README, 'Playtest repro')")
    sub = ap.add_subparsers(dest="cmd", required=True)
    p = sub.add_parser("snapshot", help="read-only online backup of lane 1's DB into the shared snapshot folder; prints one JSON line")
    p.add_argument("--dest", help=f"destination folder (default {default_snapshot_dir()})")
    p = sub.add_parser("latest", help="print the path of the newest snapshot")
    p.add_argument("--dest")
    p = sub.add_parser("set-logins", help="set the test password of the playtest users in THIS lane's DB (lane from SM_LANE; never lane 1)")
    p.add_argument("emails", nargs="*", default=list(PLAYTEST_EMAILS))
    args = ap.parse_args(argv)
    try:
        if args.cmd == "snapshot":
            print(json.dumps(snapshot_lane1_db_info(args.dest)))
        elif args.cmd == "latest":
            print(latest_snapshot(args.dest))
        else:
            results = set_test_login(lane_db_path(common.LANE), args.emails or list(PLAYTEST_EMAILS))
            print(json.dumps({"lane": common.LANE, "db": lane_db_path(common.LANE), "users": results}))
    except ConfigError as ex:
        print(f"CONFIG ERROR: {ex}")
        return 3
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
