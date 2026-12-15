"""PT-00: self-test of the playtest repro kit (``pt_kit.py``).

Two halves:

* OFFLINE (no instance, no browser; ``python tests\\e2e\\notes-excel\\test_pt00_kit_selftest.py``): the kit's refusals and its mechanics, on scratch files under
  ``%TEMP%\\pt-s0-selftest-<pid>`` (removed at the end):
    - ``snapshot`` refuses a destination inside ANY lane's folder (lane 1 first: the owner's playtest instance), a publish folder, a build checkout, the frozen
      snapshot or anything outside %TEMP%, before it creates anything; a real snapshot of a scratch WAL database (writer connection still open) is a faithful copy and
      leaves the source untouched;
    - ``set_test_login`` refuses lane 1's database and every path that is not exactly ``app.db`` of lane 2-5 (lookalikes, ``..`` detours, a scratch copy that WOULD
      work), writes nothing for a refused path, and accepts lane 2-5's paths (pure check, nothing opened); its mechanics on an in-memory Users table: the app's
      PBKDF2 scheme (SHA-256, 100,000 iterations, 16-byte salt, 32-byte hash), all-or-none, inactive / missing / duplicate e-mails refused, lock-out cleared, other
      users untouched; the Python scheme verifies a SEEDED persona's stored hash with ``SM_TEST_PWD`` (read from the frozen snapshot, ``immutable``).
* ONLINE (``run_e2e.py --lane N --only test_pt00*``, N = 2..5, on a lane started from the playtest snapshot): ``set_test_login`` on this lane's database, then
  yuval@d360.dom and talia@d360.dom log in through the real form and reach an authenticated page; a wrong password is refused (the control). Skipped (after the
  offline half passed) when this lane's database has no yuval/talia, and refused on lane 1.

Not in the default selection: ``run_e2e.py --lane N --only "test_pt00*"`` or ``--tag pt``.
"""
import json
import os
import shutil
import sqlite3
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

import common  # noqa: E402
import lane as lane_table  # noqa: E402
from common import ConfigError, Skip  # noqa: E402

TAGS = ("pt", "pt00")
DEFAULT = False


def _refused(fn, *needles, what):
    """``fn()`` must raise ConfigError whose message contains every needle (case-insensitive)."""
    try:
        fn()
    except ConfigError as ex:
        missing = [n for n in needles if n.lower() not in str(ex).lower()]
        assert not missing, f"{what}: refused, but the message lacks {missing}: {ex}"
        return str(ex)
    raise AssertionError(f"{what}: was NOT refused")


def _scratch():
    path = os.path.join(common.TEMP_DIR, f"pt-s0-selftest-{os.getpid()}")
    shutil.rmtree(path, ignore_errors=True)
    os.makedirs(path)
    return path


def _users_table(conn):
    conn.execute("CREATE TABLE Users (Id INTEGER PRIMARY KEY, Email TEXT NOT NULL, PasswordHash BLOB NOT NULL, PasswordSalt BLOB NOT NULL, IsActive INTEGER NOT NULL, "
                 "FailedLoginAttempts INTEGER NOT NULL DEFAULT 0, LockoutEnd TEXT NULL, MustChangePassword INTEGER NOT NULL DEFAULT 0)")
    conn.executemany("INSERT INTO Users (Id, Email, PasswordHash, PasswordSalt, IsActive, FailedLoginAttempts, LockoutEnd) VALUES (?, ?, ?, ?, ?, ?, ?)", [
        (1, "yuval@d360.dom", b"old-hash-1", b"old-salt-1-xxxxxx", 1, 4, "2099-01-01 00:00:00"),
        (2, "Talia@D360.dom", b"old-hash-2", b"old-salt-2-xxxxxx", 1, 0, None),
        (3, "other@d360.dom", b"old-hash-3", b"old-salt-3-xxxxxx", 1, 7, None),
        (4, "inactive@d360.dom", b"old-hash-4", b"old-salt-4-xxxxxx", 0, 0, None),
        (5, "dup@d360.dom", b"h", b"s" * 16, 1, 0, None),
        (6, "DUP@d360.dom", b"h", b"s" * 16, 1, 0, None)])
    conn.commit()


def _check_snapshot_refusals(pt_kit, scratch):
    # The source does not exist: if a destination check ever regressed, the call would still stop at "does not exist" BEFORE it creates a folder or writes a file,
    # and the assertions below (the message names the destination) would fail - the test never litters a lane's folder, lane 1's least of all.
    nothing = os.path.join(scratch, "no-source-for-the-refusal-tests.db")
    forbidden = []
    for lane in lane_table.LANES:
        spec = lane_table.lane_spec(lane, common.TEMP_DIR)
        for folder in (spec.db_dir, spec.evid_root, spec.log_dir, spec.wt_root, spec.dense_dir):
            forbidden.append((lane, folder))
            forbidden.append((lane, os.path.join(folder, "pt-s0-never-created")))
    for lane, folder in forbidden:
        existed = os.path.exists(os.path.join(folder, "pt-s0-never-created"))
        msg = _refused(lambda f=folder: pt_kit._snapshot(nothing, f), "snapshot destination", "a folder of", what=f"snapshot into lane {lane}'s folder {folder}")
        assert ("owner's playtest instance (lane 1)" in msg) is (lane == 1), msg
        assert os.path.exists(os.path.join(folder, "pt-s0-never-created")) is existed, "a refused snapshot created a folder"
    for top in ("sm-notes-pub", "sm-notes-pub-a95ecc1", "sm-notes-pub-a95ecc1-l2", "sm-notes-pub-l3", "sm-notes-wt", "sm-notes-wt-l2", "sm-notes-wt-l5\\abc1234", "sm-notes-src",
                "sm-notes-pub-anything-else"):
        _refused(lambda t=top: pt_kit._snapshot(nothing, os.path.join(common.TEMP_DIR, t, "x")), "snapshot destination", what=f"snapshot into {top}")
    for outside in (common.WORKTREE_DIR, os.path.join(common.WORKTREE_DIR, "tests"), os.path.dirname(common.TEMP_DIR), common.TEMP_DIR, ""):
        _refused(lambda o=outside: pt_kit._snapshot(nothing, o), "snapshot destination", what=f"snapshot into {outside!r}")
    assert pt_kit.default_snapshot_dir() == os.path.join(common.TEMP_DIR, "sm-notes-playtest-snap")
    pt_kit._check_snapshot_destination(pt_kit.default_snapshot_dir())                    # the shared folder itself is fine (nothing created by the check)
    pt_kit._check_snapshot_destination(os.path.join(scratch, "snap"))


def _check_snapshot_copy(pt_kit, scratch):
    """A snapshot of a scratch database that is still open for writing (WAL, like the owner's live lane): a faithful copy, the source untouched."""
    import datetime
    import hashlib
    src = os.path.join(scratch, "source.db")
    writer = sqlite3.connect(src)
    try:
        writer.execute("PRAGMA journal_mode = WAL")
        _users_table(writer)
        writer.execute("INSERT INTO Users (Id, Email, PasswordHash, PasswordSalt, IsActive) VALUES (7, 'wal@d360.dom', x'01', x'02', 1)")      # still in the -wal file
        writer.commit()
        main_before = hashlib.sha256(open(src, "rb").read()).hexdigest()
        dest = os.path.join(scratch, "snap")
        fixed = datetime.datetime(2026, 12, 15, 10, 20, 30, tzinfo=datetime.timezone.utc)
        info = pt_kit._snapshot(src, dest, now=fixed)
        assert os.path.basename(info["dst"]) == "playtest_20261215T102030Z.db" and pt_kit.SNAPSHOT_RE.match(os.path.basename(info["dst"])), info
        info2 = pt_kit._snapshot(src, dest, now=fixed)                                   # the same second: a counter, never an overwrite
        assert os.path.basename(info2["dst"]) == "playtest_20261215T102030Z-2.db", info2
        assert pt_kit.latest_snapshot(dest) == info2["dst"], "latest = the highest stamp"
        later = pt_kit._snapshot(src, dest, now=fixed + datetime.timedelta(seconds=1))
        assert pt_kit.latest_snapshot(dest) == later["dst"]
        copy = sqlite3.connect(info["dst"])
        try:
            assert copy.execute("PRAGMA integrity_check").fetchone()[0] == "ok"
            assert copy.execute("SELECT COUNT(*) FROM Users").fetchone()[0] == 7 and copy.execute("SELECT COUNT(*) FROM Users WHERE Email = 'wal@d360.dom'").fetchone()[0] == 1, \
                "the copy lacks the rows that were still in the source's WAL"
        finally:
            copy.close()
        assert os.path.getsize(info["dst"]) == info["bytes"] and info["sha256"] == hashlib.sha256(open(info["dst"], "rb").read()).hexdigest()
        side = json.load(open(os.path.splitext(info["dst"])[0] + ".json", encoding="utf-8"))
        assert side["sha256"] == info["sha256"] and side["source"] == os.path.abspath(src), side
        assert not [n for n in os.listdir(dest) if n.endswith(("-wal", "-shm"))], "sidecar files left in the snapshot folder"
        assert hashlib.sha256(open(src, "rb").read()).hexdigest() == main_before, "the snapshot changed the source's main file"
        assert writer.execute("SELECT COUNT(*) FROM Users").fetchone()[0] == 7
    finally:
        writer.close()
    _refused(lambda: pt_kit._snapshot(os.path.join(scratch, "no-such.db"), os.path.join(scratch, "snap")), "does not exist", what="snapshot of a missing source")
    _refused(lambda: pt_kit.latest_snapshot(os.path.join(scratch, "empty-snap-folder")), "no playtest snapshot", what="latest in an empty folder")


def _check_login_refusals(pt_kit, scratch):
    # a scratch database that WOULD work if the path were accepted: the PATH is what refuses, and nothing is written
    for name in ("app.db", "sm-notes-db-l2x.db", "elsewhere.db"):
        path = os.path.join(scratch, name)
        conn = sqlite3.connect(path)
        _users_table(conn)
        conn.close()
    before = {n: open(os.path.join(scratch, n), "rb").read() for n in ("app.db", "sm-notes-db-l2x.db", "elsewhere.db")}
    lane1 = pt_kit.lane_db_path(1)
    assert lane1 == os.path.join(common.TEMP_DIR, "sm-notes-db", "app.db"), lane1
    cases = [
        ("lane 1's database", lane1, "lane 1"),
        ("lane 1 through a ..  detour", os.path.join(common.TEMP_DIR, "sm-notes-db-l2", "..", "sm-notes-db", "app.db"), "lane 1"),
        ("lane 1 in another case", lane1.upper(), "lane 1"),
        ("a scratch app.db", os.path.join(scratch, "app.db"), "not the app.db of lane"),
        ("a lookalike folder sm-notes-db-l2x", os.path.join(common.TEMP_DIR, "sm-notes-db-l2x", "app.db"), "not the app.db of lane"),
        ("sm-notes-db-l6 (no such lane)", os.path.join(common.TEMP_DIR, "sm-notes-db-l6", "app.db"), "not the app.db of lane"),
        ("sm-notes-db-l22", os.path.join(common.TEMP_DIR, "sm-notes-db-l22", "app.db"), "not the app.db of lane"),
        ("a backup of lane 2's database", os.path.join(common.TEMP_DIR, "sm-notes-db-l2", "app.db.bak"), "not the app.db of lane"),
        ("lane 2's backups folder", os.path.join(common.TEMP_DIR, "sm-notes-db-l2", "backups", "app.db"), "not the app.db of lane"),
        ("the frozen snapshot folder", os.path.join(common.TEMP_DIR, "sm-notes-src", "app.db"), "not the app.db of lane"),
        ("the shared playtest snapshot", os.path.join(common.TEMP_DIR, "sm-notes-playtest-snap", "app.db"), "not the app.db of lane"),
        ("the main checkout's dev database", os.path.join(common.WORKTREE_DIR, "app.db"), "not the app.db of lane"),
        ("a directory", common.TEMP_DIR, "not the app.db of lane"),
    ]
    import unittest.mock
    with unittest.mock.patch.object(pt_kit.sqlite3, "connect", side_effect=AssertionError("set_test_login opened a database for a REFUSED path")):
        for what, path, needle in cases:
            _refused(lambda p=path: pt_kit.set_test_login(p, ["yuval@d360.dom"]), needle, what=f"set_test_login on {what}")
    for n in ("app.db", "sm-notes-db-l2x.db", "elsewhere.db"):
        assert open(os.path.join(scratch, n), "rb").read() == before[n], f"a refused set_test_login changed {n}"
    for n in (2, 3, 4, 5):
        assert pt_kit.lane_of_db(pt_kit.lane_db_path(n)) == n, n
        assert pt_kit.lane_of_db(os.path.join(common.TEMP_DIR, f"sm-notes-db-l{n}", "..", f"sm-notes-db-l{n}", "app.db")) == n, f"lane {n} through a detour"
        assert pt_kit.lane_db_path(n) == os.path.join(common.TEMP_DIR, f"sm-notes-db-l{n}", "app.db")


def _check_login_mechanics(pt_kit):
    password = "pt00-unit-test-password-not-the-real-one"
    conn = sqlite3.connect(":memory:")
    _users_table(conn)
    others = conn.execute("SELECT * FROM Users WHERE Id IN (3, 4, 5, 6)").fetchall()
    res = pt_kit._apply_login(conn, ["yuval@d360.dom", "talia@d360.dom"], password)
    assert [r["userId"] for r in res] == [1, 2] and [r["email"] for r in res] == ["yuval@d360.dom", "talia@d360.dom"], res      # Talia@D360.dom matches case-insensitively
    assert password not in json.dumps(res) and all(set(r) == {"email", "userId", "mustChangePassword"} for r in res), "the result must carry no secret"
    for uid in (1, 2):
        h, s, failed, lock = conn.execute("SELECT PasswordHash, PasswordSalt, FailedLoginAttempts, LockoutEnd FROM Users WHERE Id = ?", (uid,)).fetchone()
        assert isinstance(h, bytes) and isinstance(s, bytes) and len(h) == 32 and len(s) == 16, (uid, len(h), len(s))
        import hashlib
        assert h == hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), s, 100000, 32), "the app's scheme: PBKDF2-SHA256, 100,000 iterations, 32 bytes"
        assert pt_kit.password_matches(password, h, s) and not pt_kit.password_matches(password + "x", h, s) and not pt_kit.password_matches("", h, s)
        assert failed == 0 and lock is None, "a failed-login count / lock-out must be cleared or the login is refused"
    salts = {conn.execute("SELECT PasswordSalt FROM Users WHERE Id = ?", (u,)).fetchone()[0] for u in (1, 2)}
    assert len(salts) == 2, "each user gets its own random salt"
    assert conn.execute("SELECT * FROM Users WHERE Id IN (3, 4, 5, 6)").fetchall() == others, "users that were not named must stay untouched"
    # all or none: a missing / inactive / duplicated e-mail refuses the whole call and writes nothing
    state = conn.execute("SELECT Id, PasswordHash, PasswordSalt FROM Users ORDER BY Id").fetchall()
    for what, emails, needle in (("missing", ["yuval@d360.dom", "nobody@d360.dom"], "no user"), ("inactive", ["yuval@d360.dom", "inactive@d360.dom"], "inactive"),
                                 ("duplicate", ["yuval@d360.dom", "dup@d360.dom"], "2 users match")):
        _refused(lambda e=emails: pt_kit._apply_login(conn, e, "another-password"), needle, what=f"{what} e-mail")
        assert conn.execute("SELECT Id, PasswordHash, PasswordSalt FROM Users ORDER BY Id").fetchall() == state, f"the {what} case changed a row"
    _refused(lambda: pt_kit._apply_login(conn, ["yuval@d360.dom"], ""), "no test password", what="an empty password")
    bad = sqlite3.connect(":memory:")
    bad.execute("CREATE TABLE Users (Id INTEGER, Email TEXT)")
    _refused(lambda: pt_kit._apply_login(bad, ["x"], password), "not an application database", what="a Users table without the password columns")
    # SSO users have no local password: they never match
    assert not pt_kit.password_matches(password, b"", b"") and not pt_kit.password_matches(password, b"x" * 32, b"short")


def _check_scheme_against_seeded_persona(pt_kit):
    """The Python scheme IS the app's: a seeded persona's hash (written by the app's PasswordHasher) verifies with SM_TEST_PWD (frozen snapshot, immutable)."""
    password = os.environ.get("SM_TEST_PWD")
    if not password:
        raise ConfigError("SM_TEST_PWD is not set (the password of the seeded @test personas); load it in the same command line, see the README")
    with open(common.SNAPSHOT_JSON, encoding="utf-8") as f:
        rec = json.load(f)
    path = os.path.join(common.TEMP_DIR, "sm-notes-src", rec["snapshotFile"])
    if not os.path.isfile(path):
        return {"seededPersonaCheck": f"skipped: {path} is missing"}
    import pathlib
    conn = sqlite3.connect(pathlib.Path(path).as_uri() + "?mode=ro&immutable=1", uri=True)
    try:
        row = conn.execute("SELECT PasswordHash, PasswordSalt FROM Users WHERE lower(Email) = lower(?)", (common.PERSONAS[common.DEFAULT_PERSONA],)).fetchone()
    finally:
        conn.close()
    assert row and pt_kit.password_matches(password, row[0], row[1]), "the seeded persona's stored hash does not verify with the kit's PBKDF2 scheme"
    assert not pt_kit.password_matches(password + "x", row[0], row[1])
    return {"seededPersonaCheck": f"{common.DEFAULT_PERSONA} verifies with SM_TEST_PWD"}


def offline_checks():
    """The half that needs no instance. -> a small result dict."""
    import pt_kit
    result = {"lane": common.LANE}
    scratch = _scratch()
    try:
        _check_snapshot_refusals(pt_kit, scratch)
        _check_snapshot_copy(pt_kit, scratch)
        _check_login_refusals(pt_kit, scratch)
        _check_login_mechanics(pt_kit)
        result.update(_check_scheme_against_seeded_persona(pt_kit))
    finally:
        shutil.rmtree(scratch, ignore_errors=True)
    assert not os.path.exists(scratch)
    result["offline"] = "ok"
    return result


def run(ctx):
    import pt_kit
    result = offline_checks()
    if common.LANE == 1:
        raise Skip("offline checks passed; the online half never runs on lane 1 (the owner's playtest instance): use --lane 2..5")
    db_path = ctx.cfg.db
    assert pt_kit.lane_of_db(db_path) == common.LANE, f"{db_path} is not lane {common.LANE}'s database"
    present = [e for e in pt_kit.PLAYTEST_EMAILS if ctx.db.q("SELECT Id FROM Users WHERE lower(Email) = lower(?)", (e,))]
    if len(present) != len(pt_kit.PLAYTEST_EMAILS):
        raise Skip(f"offline checks passed; lane {common.LANE}'s database has no {sorted(set(pt_kit.PLAYTEST_EMAILS) - set(present))}: it is not the playtest snapshot "
                   "(README, 'Playtest repro': pt_kit.py snapshot, then run_isolated.ps1 -Lane N -SourceDb <that file>)")
    users = pt_kit.set_test_login(db_path, pt_kit.PLAYTEST_EMAILS)
    result["users"] = users
    logins = {}
    for email in pt_kit.PLAYTEST_EMAILS:
        context = ctx.new_context()
        page = pt_kit.login(context, email)
        resp = ctx.ui.goto(page, "/Calendar/Shifts")
        assert resp.status == 200 and "/Auth/Login" not in page.url, f"{email}: /Calendar/Shifts -> {resp.status} {page.url}"
        logins[email] = {"status": resp.status, "path": ctx.ui.path_of(page.url)}
        ctx.close_context(context, email)
    result["logins"] = logins
    # the control: a wrong password stays on the login form (the login check is not vacuous)
    context = ctx.new_context()
    try:
        ctx.ui.login(context, pt_kit.PLAYTEST_EMAILS[0], password="not-the-password-" + common.run_id())
    except RuntimeError as ex:
        assert "login failed" in str(ex), ex
        result["wrongPassword"] = "refused"
    else:
        raise AssertionError("a wrong password was accepted")
    ctx.close_context(context, "control")
    # the audit line of set_test_login carries ids, never a secret
    audit = os.path.join(lane_table.lane_spec(common.LANE, common.TEMP_DIR).evid_root, "pt_kit_audit.jsonl")
    text = open(audit, encoding="utf-8").read()
    assert "set_test_login" in text and os.environ.get("SM_TEST_PWD", "\0") not in text
    result["audit"] = os.path.basename(audit)
    return result


if __name__ == "__main__":
    print(json.dumps(offline_checks(), indent=1))
