"""Lane table of the notes-excel E2E harness (HX-04).

Up to five isolated ShiftManager instances can run side by side, one per agent (lanes 1 and 2 since HX-04; lanes 3 to 5 added by PT-S0 on the
owner's ruling R174, "open as many browser lanes as you need"). A LANE fixes everything that must not be shared between them:

    lane 1 = today's instance: 127.0.0.1:5199, mail sink 5299, the unsuffixed folders under %TEMP% (``sm-notes-db``, ``sm-notes-env.json``,
             ``sm-notes-evid``, ``sm-notes-logs``, ``sm-notes-wt``, ``sm-notes-pub[-<sha>]``, and the dense performance data files in
             ``sm-notes-dense``). Used when no lane is given: nothing changes.
    lane 2 = 127.0.0.1:5198, mail sink 5298, the same folders with the suffix ``-l2`` (``sm-notes-db-l2``, ``sm-notes-env-l2.json``, ...,
             ``sm-notes-pub[-<sha>]-l2``).
    lane 3 = 127.0.0.1:5197, mail sink 5297, suffix ``-l3``;   lane 4 = 127.0.0.1:5196, mail sink 5296, suffix ``-l4``;
    lane 5 = 127.0.0.1:5195, mail sink 5295, suffix ``-l5``.   (lane N: port 5200-N, mail sink 5300-N, suffix ``-lN``; lane 1 has no suffix.)

Shared READ-ONLY between the lanes: the frozen source snapshot ``%TEMP%\\sm-notes-src`` (each lane copies it with the SQLite online-backup API,
``mode=ro``). Nothing else is shared; in particular every lane publishes its OWN copy of a build (the app writes into its publish folder: archives).

This module is PURE (no file or network I/O, nothing happens at import): ``lane_spec`` derives every name from the lane number, ``resolve_lane``
validates what the caller asked for. ``common.py`` applies it at import (``SM_LANE`` env), ``run_e2e.py`` maps ``--lane N`` to ``SM_LANE`` before
importing ``common``, and ``lane.ps1`` is the PowerShell mirror used by ``run_isolated.ps1`` / ``stop_isolated.ps1``.

    python lane.py --selftest        offline proof: derivation table, defaults == today's constants, PowerShell parity, cross-lane refusals

Only lanes 1 to 5 exist. A port is never given free-form: it always comes from the lane.
"""
import collections
import os
import re
import sys

HOST = "127.0.0.1"
LANES = (1, 2, 3, 4, 5)
DEFAULT_LANE = 1

_SUFFIX = {1: "", 2: "-l2", 3: "-l3", 4: "-l4", 5: "-l5"}
_PORT = {1: 5199, 2: 5198, 3: 5197, 4: 5196, 5: 5195}
_MAIL_PORT = {1: 5299, 2: 5298, 3: 5297, 4: 5296, 5: 5295}

# "1, 2, 3, 4 or 5": the text of every refusal that names the valid lanes (lane.ps1 spells the same text)
LANE_LIST_TEXT = ", ".join(str(n) for n in LANES[:-1]) + f" or {LANES[-1]}"
_LANE_DIGITS = "[" + "".join(str(n) for n in LANES) + "]"

# a lane-N publish folder (N = 2..5): sm-notes-pub-lN (current checkout) / sm-notes-pub-<7 hex>-lN (-Build <sha>). Group 1 = the lane number.
_LANE_N_PUB = re.compile(r"^sm-notes-pub(?:-[0-9a-f]{7})?-l([" + "".join(str(n) for n in LANES if n != 1) + r"])$", re.IGNORECASE)

LaneSpec = collections.namedtuple("LaneSpec", [
    "lane", "suffix", "host", "port", "mail_port", "base", "db_dir", "backup_dir", "env_file", "evid_root", "log_dir", "wt_root", "dense_dir"])


class LaneError(ValueError):
    """The requested lane does not exist or two sources name different lanes."""


def _clean(value):
    value = None if value is None else str(value).strip()
    return value or None


def resolve_lane(requested=None, env_value=None):
    """The lane number from what the caller asked for (``--lane`` / ``-Lane``) and the ``SM_LANE`` environment value.

    * neither given -> lane 1 (today's behaviour);
    * both given and different -> refused (an exported ``SM_LANE=2`` must not be silently overridden by ``--lane 1``, or the reverse);
    * anything but exactly ``1``, ``2``, ``3``, ``4`` or ``5`` -> refused (no ``0``, ``6``, ``02``, ``1,2``, free-form text). An EMPTY value counts as not given."""
    req, env = _clean(requested), _clean(env_value)
    if req is not None and env is not None and req != env:
        raise LaneError(f"lane {req!r} was requested but SM_LANE={env!r} is set - they must agree (unset SM_LANE or repeat the same lane)")
    chosen = req if req is not None else env if env is not None else str(DEFAULT_LANE)
    if not re.fullmatch(_LANE_DIGITS, chosen):
        raise LaneError(f"lane must be {LANE_LIST_TEXT}, got {chosen!r} (only lanes {LANES[0]}-{LANES[-1]} exist)")
    return int(chosen)


def lane_from_argv(argv):
    """The value of ``--lane N`` / ``--lane=N`` in ``argv`` (a list of strings), or ``None`` when absent. Raises ``LaneError`` for a missing
    value or two different values."""
    found = None
    i = 0
    while i < len(argv):
        arg = argv[i]
        if arg == "--lane":
            if i + 1 >= len(argv) or argv[i + 1].startswith("-"):
                raise LaneError(f"--lane needs a value ({LANE_LIST_TEXT})")
            value, i = argv[i + 1], i + 2
        elif arg.startswith("--lane="):
            value, i = arg[len("--lane="):], i + 1
        else:
            i += 1
            continue
        if found is not None and found != value:
            raise LaneError(f"--lane given twice with different values ({found!r}, {value!r})")
        found = value
    return found


def lane_spec(lane, temp):
    """Every lane-dependent name, derived from the lane number and the %TEMP% folder. Lane 1 yields today's constants exactly."""
    if lane not in LANES:
        raise LaneError(f"lane must be {LANE_LIST_TEXT}, got {lane!r}")
    suffix = _SUFFIX[lane]
    db_dir = os.path.join(temp, "sm-notes-db" + suffix)
    return LaneSpec(
        lane=lane, suffix=suffix, host=HOST, port=_PORT[lane], mail_port=_MAIL_PORT[lane], base=f"http://{HOST}:{_PORT[lane]}",
        db_dir=db_dir, backup_dir=os.path.join(db_dir, "backups"), env_file=os.path.join(temp, f"sm-notes-env{suffix}.json"),
        evid_root=os.path.join(temp, "sm-notes-evid" + suffix), log_dir=os.path.join(temp, "sm-notes-logs" + suffix),
        wt_root=os.path.join(temp, "sm-notes-wt" + suffix),
        # the dense performance data files (README, "Performance baseline"): files a lane writes with ``db.py backup`` and starts from with ``-SourceDb``
        dense_dir=os.path.join(temp, "sm-notes-dense" + suffix))


def publish_dir_name(lane, short_sha=None):
    """Name of the lane's publish folder: ``sm-notes-pub`` / ``sm-notes-pub-<sha>`` plus the lane suffix."""
    return "sm-notes-pub" + (f"-{short_sha}" if short_sha else "") + _SUFFIX[lane]


def publish_dir_name_ok(name, lane):
    """Does a publish-folder NAME belong to ``lane``? Lanes 2-5: exactly ``sm-notes-pub[-<7 hex>]-l<lane>``. Lane 1: what it has always accepted
    (``sm-notes-pub*``) EXCEPT the publish folder of lanes 2-5. A stop script only kills a ShiftManager.exe whose folder passes this for ITS lane."""
    match = _LANE_N_PUB.match(name)
    if lane != 1:
        return bool(match) and int(match.group(1)) == lane
    return name.lower().startswith("sm-notes-pub") and not match


def foreign_dense_lane(path, lane, temp):
    """The OTHER lane whose dense-data folder (``%TEMP%\\sm-notes-dense[-l<N>]``) holds ``path``, or ``None``. A lane starts only from its own dense files
    (or from files outside all lanes' folders): another lane may regenerate or delete its folder at any time. Pure; the path is compared as written
    (real path, case-insensitive on Windows); a folder that merely starts like the other lane's name (``sm-notes-dense-l2x``) is not inside it."""
    full = os.path.normcase(os.path.realpath(path))
    for other in LANES:
        if other == lane:
            continue
        folder = os.path.normcase(os.path.realpath(lane_spec(other, temp).dense_dir))
        try:
            if os.path.commonpath([full, folder]) == folder:
                return other
        except ValueError:          # another drive
            continue
    return None


# --------------------------------------------------------------------------------------------------
# Offline self-test
# --------------------------------------------------------------------------------------------------
# The lanes that must exist and the text of every refusal that names them (PT-S0): literals, NOT derived from the table above.
_EXPECT_LANES = (1, 2, 3, 4, 5)
_EXPECT_LANE_TEXT = "1, 2, 3, 4 or 5"

# What lane 1 was before HX-04 (copied from the old common.py / run_isolated.ps1 literals; the test compares against THESE, not against the table).
_TODAY = {"port": 5199, "mail_port": 5299, "base": "http://127.0.0.1:5199", "db": "sm-notes-db", "env": "sm-notes-env.json", "evid": "sm-notes-evid",
          "logs": "sm-notes-logs", "wt": "sm-notes-wt", "dense": "sm-notes-dense"}


def _expect_refused(fn, *needles, what):
    """``fn()`` must raise ``LaneError`` / ``ConfigError`` whose message contains every needle."""
    import common
    try:
        fn()
    except (LaneError, common.ConfigError) as ex:
        missing = [n for n in needles if n.lower() not in str(ex).lower()]
        assert not missing, f"{what}: refused, but the message lacks {missing}: {ex}"
        return str(ex)
    raise AssertionError(f"{what}: was NOT refused")


def _check_table():
    temp = os.path.join(os.path.abspath(os.sep), "lane-selftest", "Temp")
    one, two = lane_spec(1, temp), lane_spec(2, temp)
    # (1) lane 1 == today's constants, exactly
    assert (one.port, one.mail_port, one.base, one.suffix) == (_TODAY["port"], _TODAY["mail_port"], _TODAY["base"], ""), one
    assert one.db_dir == os.path.join(temp, _TODAY["db"]) and one.backup_dir == os.path.join(temp, _TODAY["db"], "backups"), one
    assert one.env_file == os.path.join(temp, _TODAY["env"]) and one.evid_root == os.path.join(temp, _TODAY["evid"]), one
    assert one.log_dir == os.path.join(temp, _TODAY["logs"]) and one.wt_root == os.path.join(temp, _TODAY["wt"]), one
    assert one.dense_dir == os.path.join(temp, _TODAY["dense"]), one
    assert publish_dir_name(1) == "sm-notes-pub" and publish_dir_name(1, "f44e733") == "sm-notes-pub-f44e733"
    # (2) the lane-2 table
    assert (two.port, two.mail_port, two.base, two.suffix) == (5198, 5298, "http://127.0.0.1:5198", "-l2"), two
    assert os.path.basename(two.db_dir) == "sm-notes-db-l2" and os.path.basename(two.env_file) == "sm-notes-env-l2.json", two
    assert os.path.basename(two.evid_root) == "sm-notes-evid-l2" and os.path.basename(two.log_dir) == "sm-notes-logs-l2", two
    assert os.path.basename(two.wt_root) == "sm-notes-wt-l2" and os.path.basename(two.backup_dir) == "backups", two
    assert os.path.basename(two.dense_dir) == "sm-notes-dense-l2" and os.path.dirname(two.dense_dir) == temp, two
    assert publish_dir_name(2) == "sm-notes-pub-l2" and publish_dir_name(2, "f44e733") == "sm-notes-pub-f44e733-l2"
    # (3) nothing is shared: no equal value, and no lane-2 folder inside a lane-1 folder (or the reverse): the DB guard (is_inside) tells them apart
    import common
    for field in ("port", "mail_port", "base", "db_dir", "env_file", "evid_root", "log_dir", "wt_root", "dense_dir"):
        assert getattr(one, field) != getattr(two, field), f"lane 1 and 2 share {field}"
    for field in ("db_dir", "evid_root", "log_dir", "wt_root", "dense_dir"):
        assert not common.is_inside(getattr(two, field), getattr(one, field)), f"lane-2 {field} lies inside lane 1's"
        assert not common.is_inside(getattr(one, field), getattr(two, field)), f"lane-1 {field} lies inside lane 2's"
    assert not common.is_inside(os.path.join(two.db_dir, "app.db"), one.db_dir) and not common.is_inside(os.path.join(one.db_dir, "app.db"), two.db_dir)
    # (3b) lanes 3-5 (PT-S0): lane N = port 5200-N, mail sink 5300-N, suffix -lN, and every name derives from it
    assert LANES == _EXPECT_LANES, f"the lane table holds lanes {LANES}, expected {_EXPECT_LANES}"
    specs = {n: lane_spec(n, temp) for n in _EXPECT_LANES}
    for n in (3, 4, 5):
        s = specs[n]
        assert (s.port, s.mail_port, s.base, s.suffix) == (5200 - n, 5300 - n, f"http://127.0.0.1:{5200 - n}", f"-l{n}"), s
        for field, stem in (("db_dir", "sm-notes-db"), ("evid_root", "sm-notes-evid"), ("log_dir", "sm-notes-logs"), ("wt_root", "sm-notes-wt"),
                            ("dense_dir", "sm-notes-dense")):
            assert os.path.basename(getattr(s, field)) == f"{stem}-l{n}" and os.path.dirname(getattr(s, field)) == temp, (n, field, s)
        assert os.path.basename(s.env_file) == f"sm-notes-env-l{n}.json" and os.path.dirname(s.env_file) == temp, s
        assert s.backup_dir == os.path.join(s.db_dir, "backups"), s
        assert publish_dir_name(n) == f"sm-notes-pub-l{n}" and publish_dir_name(n, "f44e733") == f"sm-notes-pub-f44e733-l{n}"
    # (3c) nothing is shared between ANY two lanes: no equal value, no folder inside another lane's folder (the DB guard is_inside tells them apart)
    for a in _EXPECT_LANES:
        for b in _EXPECT_LANES:
            if a >= b:
                continue
            for field in ("port", "mail_port", "base", "db_dir", "env_file", "evid_root", "log_dir", "wt_root", "dense_dir"):
                assert getattr(specs[a], field) != getattr(specs[b], field), f"lane {a} and {b} share {field}"
            for field in ("db_dir", "evid_root", "log_dir", "wt_root", "dense_dir"):
                assert not common.is_inside(getattr(specs[a], field), getattr(specs[b], field)), f"lane-{a} {field} lies inside lane {b}'s"
                assert not common.is_inside(getattr(specs[b], field), getattr(specs[a], field)), f"lane-{b} {field} lies inside lane {a}'s"
            assert not common.is_inside(os.path.join(specs[a].db_dir, "app.db"), specs[b].db_dir)
            assert not common.is_inside(os.path.join(specs[b].db_dir, "app.db"), specs[a].db_dir)
    # (3d) the ports are the ones the plan names and never the owner's app (:5000 / :5001), and the lane table has no gaps
    assert [specs[n].port for n in _EXPECT_LANES] == [5199, 5198, 5197, 5196, 5195] and [specs[n].mail_port for n in _EXPECT_LANES] == [5299, 5298, 5297, 5296, 5295]
    assert not {s.port for s in specs.values()} & set(common.FORBIDDEN_PORTS) and not {s.mail_port for s in specs.values()} & set(common.FORBIDDEN_PORTS)
    assert not {s.port for s in specs.values()} & {s.mail_port for s in specs.values()}, "an app port equals a mail sink port"
    # (4) only lanes 1 to 5 exist
    for bad in (0, 6, -1, 99, "1", None):
        _expect_refused(lambda b=bad: lane_spec(b, temp), "lane", what=f"lane_spec({bad!r})")
    return one, two, temp


def _check_resolve():
    ok = (((None, None), 1), (("1", None), 1), (("2", None), 2), ((None, "2"), 2), (("2", "2"), 2), ((" 2 ", None), 2), (("", None), 1),
          ((None, ""), 1), (("", ""), 1), ((None, "  "), 1), ((2, None), 2),
          (("3", None), 3), (("4", None), 4), (("5", None), 5), ((None, "3"), 3), ((None, "5"), 5), (("4", "4"), 4), ((" 5 ", None), 5), ((5, None), 5))
    for (req, env), want in ok:
        assert resolve_lane(req, env) == want, (req, env)
    for req, env in (("6", None), ("0", None), ("02", None), ("1,2", None), ("two", None), ("-1", None), ("1.0", None), ("2 2", None), ("12", None), ("15", None),
                     ("7", None), ("9", None), ("03", None), ("5.0", None), (None, "6"), (None, "02"), (None, "0"), ("1", "2"), ("2", "1"), ("3", "2"), ("5", "4"),
                     ("3", "03"), (None, "x")):
        _expect_refused(lambda r=req, e=env: resolve_lane(r, e), "lane", what=f"resolve_lane({req!r}, {env!r})")
    assert lane_from_argv([]) is None and lane_from_argv(["--only", "x"]) is None
    assert lane_from_argv(["--lane", "2"]) == "2" and lane_from_argv(["--only", "a*", "--lane=2"]) == "2" and lane_from_argv(["--lane", "2", "--lane=2"]) == "2"
    assert lane_from_argv(["--lane", "3"]) == "3" and lane_from_argv(["--lane=5", "--only", "x"]) == "5"
    for bad in (["--lane"], ["--lane", "--only", "x"], ["--lane", "1", "--lane=2"], ["--lane", "3", "--lane=4"]):
        _expect_refused(lambda b=bad: lane_from_argv(b), "lane", what=f"lane_from_argv({bad!r})")
    assert publish_dir_name_ok("sm-notes-pub", 1) and publish_dir_name_ok("sm-notes-pub-f44e733", 1) and publish_dir_name_ok("sm-notes-pub-2ae1cd8", 1)
    assert not publish_dir_name_ok("sm-notes-pub-l2", 1) and not publish_dir_name_ok("sm-notes-pub-f44e733-l2", 1) and not publish_dir_name_ok("sm-notes-db", 1)
    assert publish_dir_name_ok("sm-notes-pub-l2", 2) and publish_dir_name_ok("sm-notes-pub-f44e733-l2", 2)
    assert not publish_dir_name_ok("sm-notes-pub", 2) and not publish_dir_name_ok("sm-notes-pub-f44e733", 2) and not publish_dir_name_ok("sm-notes-pub-xyz-l2", 2)
    assert not publish_dir_name_ok("sm-notes-pub-f44e733-l2x", 2) and not publish_dir_name_ok("sm-notes-pub-f44e733-l3", 2)
    # lanes 3-5 (PT-S0): a lane accepts exactly its own publish folder; lane 1 accepts none of lanes 2-5's; no lane accepts the lookalikes
    for n in (2, 3, 4, 5):
        own = (f"sm-notes-pub-l{n}", f"sm-notes-pub-f44e733-l{n}", f"sm-notes-pub-2ae1cd8-l{n}", f"SM-NOTES-PUB-F44E733-L{n}")
        for name in own:
            assert publish_dir_name_ok(name, n), (name, n)
            assert not publish_dir_name_ok(name, 1), f"lane 1 accepts the publish folder {name} of lane {n}"
            for other in (2, 3, 4, 5):
                if other != n:
                    assert not publish_dir_name_ok(name, other), f"lane {other} accepts the publish folder {name} of lane {n}"
        for lookalike in (f"sm-notes-pub-f44e733-l{n}x", f"sm-notes-pub-xyz-l{n}", f"sm-notes-pub-f44e73-l{n}", f"sm-notes-pub-f44e733-l{n}0", f"sm-notes-db-l{n}",
                          f"sm-notes-pub-f44e733-l{n}\\x", f"sm-notes-pub-f44e733-l{n}-l{n}"):
            assert not publish_dir_name_ok(lookalike, n), f"lane {n} accepts the lookalike {lookalike}"
    for name in ("sm-notes-pub", "sm-notes-pub-f44e733", "sm-notes-pub-2ae1cd8", "sm-notes-pub-a95ecc1"):
        assert publish_dir_name_ok(name, 1) and not any(publish_dir_name_ok(name, n) for n in (2, 3, 4, 5)), name
    assert not publish_dir_name_ok("sm-notes-pub-f44e733-l6", 2) and not publish_dir_name_ok("sm-notes-pub-f44e733-l1", 2), "only lanes 2-5 carry a suffix"


def _run_python(code, **env_set):
    """Run ``code`` in a fresh interpreter in the harness folder; SM_LANE / SM_ENV_FILE are removed unless given. -> (exit code, stdout, stderr)."""
    import subprocess
    env = {k: v for k, v in os.environ.items() if k not in ("SM_LANE", "SM_ENV_FILE")}
    env.update({k: v for k, v in env_set.items() if v is not None})
    done = subprocess.run([sys.executable, "-c", code], cwd=os.path.dirname(os.path.abspath(__file__)), env=env, capture_output=True, text=True, timeout=120)
    return done.returncode, done.stdout, done.stderr


_DUMP = ("import json, common; print(json.dumps({'lane': common.LANE, 'port': common.ISOLATED_PORT, 'mail': common.MAIL_PORT, 'host': common.ISOLATED_HOST, "
         "'db': common.DB_DIR, 'env': common.ENV_FILE, 'evid': common.EVID_ROOT_DEFAULT, 'temp': common.TEMP_DIR, 'forbidden': list(common.FORBIDDEN_PORTS)}))")


def _check_common_constants():
    """The real module constants of ``common`` in fresh interpreters: no lane -> today's values exactly; SM_LANE=2 -> lane 2; bad lane -> refused."""
    import json
    code, out, err = _run_python(_DUMP)
    assert code == 0, f"import common without a lane failed: {err[-400:]}"
    d = json.loads(out)
    temp = d["temp"]
    assert (d["lane"], d["port"], d["mail"], d["host"]) == (1, 5199, 5299, "127.0.0.1"), d
    assert d["db"] == os.path.join(temp, "sm-notes-db") and d["env"] == os.path.join(temp, "sm-notes-env.json"), d
    assert d["evid"] == os.path.join(temp, "sm-notes-evid") and d["forbidden"] == [5000, 5001], d
    code, out, err = _run_python(_DUMP, SM_LANE="1")
    assert code == 0 and json.loads(out) == d, "SM_LANE=1 must equal the default"
    code, out, err = _run_python(_DUMP, SM_LANE="2")
    assert code == 0, f"import common with SM_LANE=2 failed: {err[-400:]}"
    d2 = json.loads(out)
    assert (d2["lane"], d2["port"], d2["mail"]) == (2, 5198, 5298), d2
    assert d2["db"] == os.path.join(temp, "sm-notes-db-l2") and d2["env"] == os.path.join(temp, "sm-notes-env-l2.json"), d2
    assert d2["evid"] == os.path.join(temp, "sm-notes-evid-l2"), d2
    for n in (3, 4, 5):
        code, out, err = _run_python(_DUMP, SM_LANE=str(n))
        assert code == 0, f"import common with SM_LANE={n} failed: {err[-400:]}"
        dn = json.loads(out)
        assert (dn["lane"], dn["port"], dn["mail"], dn["host"]) == (n, 5200 - n, 5300 - n, "127.0.0.1"), dn
        assert dn["db"] == os.path.join(temp, f"sm-notes-db-l{n}") and dn["env"] == os.path.join(temp, f"sm-notes-env-l{n}.json"), dn
        assert dn["evid"] == os.path.join(temp, f"sm-notes-evid-l{n}") and dn["forbidden"] == [5000, 5001], dn
    code, out, err = _run_python(_DUMP, SM_LANE="2", SM_ENV_FILE=os.path.join(temp, "elsewhere.json"))
    assert code == 0 and json.loads(out)["env"] == os.path.join(temp, "elsewhere.json"), "SM_ENV_FILE is still honoured (its CONTENT is validated per lane)"
    for bad in ("6", "0", "02", "1,2", "two", "15"):
        code, out, err = _run_python(_DUMP, SM_LANE=bad)
        assert code != 0 and f"lane must be {_EXPECT_LANE_TEXT}" in err, f"SM_LANE={bad!r} was not refused at import (exit {code}): {err[-300:]}"
    return d, d2


def _good_raw(spec, temp):
    """A valid env-file record of ``spec``'s lane (what run_isolated.ps1 writes)."""
    raw = {"SM_BASE": spec.base, "SM_DB": os.path.join(spec.db_dir, "app.db"), "SM_EVID": spec.evid_root, "pid": 4242, "running": True,
           "buildSha": "f" * 40, "environment": "Development", "connectionString": f"Data Source={os.path.join(spec.db_dir, 'app.db')}",
           "publishDir": os.path.join(temp, publish_dir_name(spec.lane, "f44e733")), "mail": {"pid": 4343, "port": spec.mail_port, "out": "x.jsonl"}}
    if spec.lane != 1:
        raw["lane"] = spec.lane           # the lane-1 record never carried the key (byte-identical to before HX-04)
    return raw


def _check_guards(one, two, temp):
    import copy
    import common
    env_file = os.path.join(temp, "the-env-file.json")

    def check(raw, spec, environ=None):
        return common.validate_env_record(copy.deepcopy(raw), spec, env_file, environ if environ is not None else {})

    r1, r2 = _good_raw(one, temp), _good_raw(two, temp)
    assert check(r1, one) == one.base and check(r2, two) == two.base, "a lane's own record must be accepted"
    assert "lane" not in r1, "the lane-1 env record must not gain a key"
    # a record without any of the optional fields is still fine (older env files)
    bare = {k: v for k, v in r1.items() if k not in ("publishDir", "mail")}
    assert check(bare, one) == one.base
    # cross-lane: the other lane's whole record
    _expect_refused(lambda: check(r2, one), "lane 2", what="lane-2 record under lane 1")
    _expect_refused(lambda: check(r1, two), "lane 1", what="lane-1 record under lane 2")
    # cross-lane: the marker alone is not what protects - each field is refused on its own as well (the marker removed / forged)
    forged = copy.deepcopy(r2)
    del forged["lane"]
    _expect_refused(lambda: check(forged, two), "lane 1", what="lane-2 record with the marker removed, under lane 2")
    forged["lane"] = 1
    _expect_refused(lambda: check(forged, one), "SM_BASE", what="lane-2 record forging marker 1, under lane 1")
    for field, value, needle in (
            ("SM_BASE", one.base, "SM_BASE"),
            ("SM_DB", os.path.join(one.db_dir, "app.db"), "SM_DB"),
            ("SM_EVID", one.evid_root, "SM_EVID"),
            ("publishDir", os.path.join(temp, publish_dir_name(1, "f44e733")), "publish"),
            ("mail", {"pid": 1, "port": one.mail_port}, "mail")):
        rec = copy.deepcopy(r2)
        rec[field] = value
        if field == "SM_DB":
            rec["connectionString"] = f"Data Source={value}"      # consistent with SM_DB: only the folder is wrong
        _expect_refused(lambda rec=rec: check(rec, two), needle, what=f"lane-2 record with lane-1 {field}")
        rec = copy.deepcopy(r1)
        rec[field] = {"SM_BASE": two.base, "SM_DB": os.path.join(two.db_dir, "app.db"), "SM_EVID": two.evid_root,
                      "publishDir": os.path.join(temp, publish_dir_name(2, "f44e733")), "mail": {"pid": 1, "port": two.mail_port}}[field]
        if field == "SM_DB":
            rec["connectionString"] = f"Data Source={rec[field]}"
        _expect_refused(lambda rec=rec: check(rec, one), needle, what=f"lane-1 record with lane-2 {field}")
    # the instance was started on the other lane's DB although the file says otherwise
    rec = copy.deepcopy(r2)
    rec["connectionString"] = f"Data Source={os.path.join(one.db_dir, 'app.db')}"
    _expect_refused(lambda: check(rec, two), "connection string", what="lane-2 record whose instance used lane 1's DB")
    # the owner's app is never a lane
    for port in (5000, 5001):
        rec = copy.deepcopy(r1)
        rec["SM_BASE"] = f"http://127.0.0.1:{port}"
        _expect_refused(lambda rec=rec: check(rec, one), "SM_BASE", what=f"SM_BASE :{port}")
    # SM_BASE / SM_DB / SM_EVID in the environment may only CONFIRM the record
    assert check(r2, two, {"SM_BASE": two.base, "SM_DB": os.path.join(two.db_dir, "app.db"), "SM_EVID": two.evid_root}) == two.base
    for var, other in (("SM_BASE", one.base), ("SM_DB", os.path.join(one.db_dir, "app.db")), ("SM_EVID", one.evid_root)):
        _expect_refused(lambda var=var, other=other: check(r2, two, {var: other}), var, "differs", what=f"environment {var}=<lane 1> under lane 2")
    for var, other in (("SM_BASE", two.base), ("SM_DB", os.path.join(two.db_dir, "app.db")), ("SM_EVID", two.evid_root)):
        _expect_refused(lambda var=var, other=other: check(r1, one, {var: other}), var, "differs", what=f"environment {var}=<lane 2> under lane 1")
    # missing keys
    for key in ("SM_BASE", "SM_DB", "SM_EVID", "connectionString"):
        rec = copy.deepcopy(r1)
        del rec[key]
        _expect_refused(lambda rec=rec: check(rec, one), key, what=f"record without {key}")


def _check_guards_all_lanes(temp):
    """PT-S0: the guards of ``common.validate_env_record`` hold for EVERY pair of lanes 1-5 (the lane 1 / lane 2 pair is spelled out in ``_check_guards``)."""
    import copy
    import common
    env_file = os.path.join(temp, "the-env-file.json")
    specs = {n: lane_spec(n, temp) for n in _EXPECT_LANES}
    records = {n: _good_raw(specs[n], temp) for n in _EXPECT_LANES}
    for n in _EXPECT_LANES:
        assert common.validate_env_record(copy.deepcopy(records[n]), specs[n], env_file, {}) == specs[n].base, f"lane {n} must accept its own record"
        assert ("lane" in records[n]) is (n != 1), "only lanes 2-5 record their number (the lane-1 env record stays byte-identical to before HX-04)"
    fields = (("SM_BASE", "base"), ("SM_DB", "db"), ("SM_EVID", "evid_root"), ("publishDir", "publish"), ("mail", "mail"))
    for a in _EXPECT_LANES:                                         # the process is lane a ...
        for b in _EXPECT_LANES:                                     # ... and meets lane b's record
            if a == b:
                continue
            _expect_refused(lambda a=a, b=b: common.validate_env_record(copy.deepcopy(records[b]), specs[a], env_file, {}), f"lane {b}",
                            what=f"lane-{b} record under lane {a}")
            for field, kind in fields:                      # each field of lane b on its own (marker / connection string consistent with lane a)
                rec = copy.deepcopy(records[a])
                if kind == "base":
                    rec["SM_BASE"] = specs[b].base
                elif kind == "db":
                    rec["SM_DB"] = os.path.join(specs[b].db_dir, "app.db")
                    rec["connectionString"] = f"Data Source={rec['SM_DB']}"
                elif kind == "evid_root":
                    rec["SM_EVID"] = specs[b].evid_root
                elif kind == "publish":
                    rec["publishDir"] = os.path.join(temp, publish_dir_name(b, "f44e733"))
                else:
                    rec["mail"] = {"pid": 1, "port": specs[b].mail_port}
                needle = {"SM_BASE": "SM_BASE", "SM_DB": "SM_DB", "SM_EVID": "SM_EVID", "publishDir": "publish", "mail": "mail"}[field]
                _expect_refused(lambda rec=rec, a=a: common.validate_env_record(rec, specs[a], env_file, {}), needle,
                                what=f"lane-{a} record with lane-{b} {field}")
            rec = copy.deepcopy(records[a])                  # the instance was started on lane b's database although the file says lane a
            rec["connectionString"] = f"Data Source={os.path.join(specs[b].db_dir, 'app.db')}"
            _expect_refused(lambda rec=rec, a=a: common.validate_env_record(rec, specs[a], env_file, {}), "connection string",
                            what=f"lane-{a} record whose instance used lane {b}'s DB")
            for var, other in (("SM_BASE", specs[b].base), ("SM_DB", os.path.join(specs[b].db_dir, "app.db")), ("SM_EVID", specs[b].evid_root)):
                _expect_refused(lambda var=var, other=other, a=a: common.validate_env_record(copy.deepcopy(records[a]), specs[a], env_file, {var: other}), var, "differs",
                                what=f"environment {var}=<lane {b}> under lane {a}")
    # a forged / out-of-range marker is refused too
    for marker in (0, 6, "x", None):
        rec = copy.deepcopy(records[3])
        rec["lane"] = marker
        _expect_refused(lambda rec=rec: common.validate_env_record(rec, specs[3], env_file, {}), "lane", what=f"lane marker {marker!r} under lane 3")
    # the owner's app is never a lane, whichever lane the process is
    for n in _EXPECT_LANES:
        for port in (5000, 5001):
            rec = copy.deepcopy(records[n])
            rec["SM_BASE"] = f"http://127.0.0.1:{port}"
            _expect_refused(lambda rec=rec, n=n: common.validate_env_record(rec, specs[n], env_file, {}), "SM_BASE", what=f"SM_BASE :{port} under lane {n}")


_NETSTAT = """
Active Connections

  Proto  Local Address          Foreign Address        State           PID
  TCP    0.0.0.0:135            0.0.0.0:0              LISTENING       1111
  TCP    127.0.0.1:5199         0.0.0.0:0              LISTENING       27920
  TCP    127.0.0.1:5199         127.0.0.1:60001        ESTABLISHED     27920
  TCP    127.0.0.1:60001        127.0.0.1:5199         ESTABLISHED     3333
  TCP    127.0.0.1:5000         0.0.0.0:0              LISTENING       5000
  TCP    [::]:5198              [::]:0                 LISTENING       4444
  TCP    127.0.0.1:55198        0.0.0.0:0              LISTENING       6666
"""


_NETSTAT_MANY = """
Active Connections

  Proto  Local Address          Foreign Address        State           PID
  TCP    127.0.0.1:5199         0.0.0.0:0              LISTENING       101
  TCP    0.0.0.0:5198           0.0.0.0:0              LISTENING       102
  TCP    127.0.0.1:5197         0.0.0.0:0              LISTENING       103
  TCP    [::]:5196              [::]:0                 LISTENING       104
  TCP    127.0.0.1:5195         0.0.0.0:0              LISTENING       105
  TCP    127.0.0.1:5297         0.0.0.0:0              LISTENING       203
  TCP    127.0.0.1:50000        127.0.0.1:5197         ESTABLISHED     300
"""


def _check_listeners_all_lanes():
    """PT-S0: ``other_lane_listeners`` / ``require_other_lane_idle`` look at every OTHER lane of the five (a mail sink port is not an app port)."""
    import common
    for me in _EXPECT_LANES:
        busy = common.other_lane_listeners(_NETSTAT_MANY, lane=me)
        want = {n: [pid] for n, pid in ((1, 101), (2, 102), (3, 103), (4, 104), (5, 105)) if n != me}
        assert busy == want, f"lane {me} sees {busy}, expected {want}"
        msg = _expect_refused(lambda me=me: common.require_other_lane_idle("the performance test", _NETSTAT_MANY, lane=me), "quiet", what=f"perf under lane {me}")
        for n, pid in want.items():
            assert f"lane {n} is listening on port {5200 - n} (PID {pid[0]})" in msg and f"stop_isolated.ps1 -Lane {n}" in msg, msg
        assert f"lane {me} is listening" not in msg, "a lane must not name itself as the other lane"
    quiet = "  TCP    127.0.0.1:5000         0.0.0.0:0              LISTENING       5000\n  TCP    127.0.0.1:5297         0.0.0.0:0              LISTENING       9\n"
    for me in _EXPECT_LANES:
        assert common.other_lane_listeners(quiet, lane=me) == {}, "only an app port counts, not a mail sink port or :5000"
        common.require_other_lane_idle("the performance test", quiet, lane=me)


def _check_listeners():
    import common
    # exact loopback listener of a port (what verify_instance / stop use): only that port, only the wildcard foreign address
    assert common.parse_listeners(_NETSTAT, 5199, host="127.0.0.1") == [27920]
    assert common.parse_listeners(_NETSTAT, 5198, host="127.0.0.1") == []           # lane 2's port is held on [::], not on 127.0.0.1
    assert common.parse_listeners(_NETSTAT, 5198) == [4444]                         # ... any address counts for the "other lane" question
    assert common.parse_listeners(_NETSTAT, 5299) == [] and common.parse_listeners(_NETSTAT, 5000) == [5000]
    # the other lane
    assert common.other_lane_listeners(_NETSTAT, lane=2) == {1: [27920]}            # lane 2 sees lane 1's instance
    assert common.other_lane_listeners(_NETSTAT, lane=1) == {2: [4444]}             # lane 1 sees lane 2's (IPv6 wildcard) listener
    quiet = "  TCP    127.0.0.1:5000         0.0.0.0:0              LISTENING       5000\n"
    assert common.other_lane_listeners(quiet, lane=1) == {} and common.other_lane_listeners(quiet, lane=2) == {}
    msg = _expect_refused(lambda: common.require_other_lane_idle("the performance test", _NETSTAT, lane=2), "lane 1", "5199", "27920", "quiet", what="perf under lane 2")
    assert "stop_isolated.ps1 -Lane 1" in msg, msg
    _expect_refused(lambda: common.require_other_lane_idle("the performance test", _NETSTAT, lane=1), "lane 2", "5198", "4444", what="perf under lane 1")
    common.require_other_lane_idle("the performance test", quiet, lane=1)
    common.require_other_lane_idle("the performance test", quiet, lane=2)
    # test_bv08_perf refuses BEFORE it touches anything (its ctx raises on any access)
    import test_bv08_perf as perf

    class _Untouched:
        def __getattr__(self, name):
            raise AssertionError(f"test_bv08_perf.run used ctx.{name} before the lane guard stopped it")

    saved = common.other_lane_listeners
    common.other_lane_listeners = lambda netstat_text=None, lane=None: {2 if common.LANE == 1 else 1: [999]}
    try:
        _expect_refused(lambda: perf.run(_Untouched()), "quiet", what="test_bv08_perf.run with the other lane listening")
    finally:
        common.other_lane_listeners = saved


def _check_warm_marker(tmp_root):
    """The HTTP-cache profile of P0-04's warm check is per origin (host AND port) and holds cookies on disk: its marker is keyed by lane."""
    import common
    import test_p0_04_overview_legacy_note as p004
    folder = os.path.join(tmp_root, "warm-profile")
    os.makedirs(folder, exist_ok=True)
    saved = common.LANE
    try:
        common.LANE = 1
        p004.write_warm_marker(folder, "a" * 40)
        with open(os.path.join(folder, p004.WARM_MARKER_FILE), encoding="utf-8") as f:
            assert f.read() == "a" * 40, "the lane-1 marker must stay the bare build sha (as before HX-04)"
        assert p004.read_warm_marker(folder, "b" * 40) == ("a" * 40, None)
        common.LANE = 2
        primed, problem = p004.read_warm_marker(folder, "b" * 40)
        assert problem and "lane 1" in problem and "lane 2" in problem, (primed, problem)
        p004.write_warm_marker(folder, "a" * 40)
        assert p004.read_warm_marker(folder, "b" * 40) == ("a" * 40, None), "a lane-2 marker read on lane 2"
        common.LANE = 1
        primed, problem = p004.read_warm_marker(folder, "b" * 40)
        assert problem and "lane 2" in problem and "lane 1" in problem, (primed, problem)
        # PT-S0: a profile belongs to ONE lane of the five (lane 2's marker is refused on lane 3 and the reverse; lane 3's own marker is accepted)
        common.LANE = 3
        primed, problem = p004.read_warm_marker(folder, "b" * 40)
        assert problem and "lane 2" in problem and "lane 3" in problem, (primed, problem)
        p004.write_warm_marker(folder, "c" * 40)
        assert p004.read_warm_marker(folder, "d" * 40) == ("c" * 40, None), "a lane-3 marker read on lane 3"
        common.LANE = 2
        primed, problem = p004.read_warm_marker(folder, "d" * 40)
        assert problem and "lane 3" in problem and "lane 2" in problem, (primed, problem)
    finally:
        common.LANE = saved


def _check_capture_guard():
    """The committed baselines are lane 1's: ``capture_baselines`` refuses to write them from another lane (``--out`` stays possible)."""
    import baselines
    import capture_baselines
    import common

    class _GoldenCfg:
        build_sha = baselines.GOLDEN_BUILD_SHA
        raw = {"buildDirty": False, "keepDb": False}

    saved = common.LANE
    try:
        common.LANE = 1
        assert capture_baselines._destination("golden", None, _GoldenCfg(), False) == baselines.default_path("golden"), "lane 1 must still reach the committed file"
        common.LANE = 2
        _expect_refused(lambda: capture_baselines._destination("golden", None, _GoldenCfg(), False), "lane 2", "--out", what="committed baseline write from lane 2")
        out = os.path.join(common.TEMP_DIR, "lane_selftest_capture.json")
        assert capture_baselines._destination("golden", out, _GoldenCfg(), False) == out, "a lane-2 capture with --out is allowed"
        for n in (3, 4, 5):                                                        # PT-S0: the committed files stay lane 1's
            common.LANE = n
            msg = _expect_refused(lambda: capture_baselines._destination("golden", None, _GoldenCfg(), False), f"lane {n}", "--out", what=f"committed baseline write from lane {n}")
            assert f"A lane-{n} capture needs --out" in msg, msg
            assert capture_baselines._destination("golden", out, _GoldenCfg(), False) == out, f"a lane-{n} capture with --out is allowed"
    finally:
        common.LANE = saved


def _check_perf_record_guard():
    """``test_bv08_perf --arg perf_record=...`` writes the committed ``baseline/perf_e02fd55.json``: lane 1 only (HX-04 fix round 1, F1). Refused up front on
    another lane - ``default`` and an explicit path to that file alike; a session baseline in a file under %TEMP% stays possible on any lane."""
    import common
    import test_bv08_perf as perf

    session_file = os.path.join(common.TEMP_DIR, "lane_selftest_perf_session.json")
    saved = common.LANE
    try:
        common.LANE = 1
        for arg in (None, "", "default", perf.PERF_FILE, session_file):
            perf.assert_record_lane(arg)                                           # lane 1: nothing changes (no refusal, not even a path check)
        for n in (2, 3, 4, 5):                                                     # lanes 3-5: PT-S0 (the committed baseline has one canonical writer, lane 1)
            common.LANE = n
            for arg in (None, "", session_file):
                perf.assert_record_lane(arg)                                       # no record / a session baseline elsewhere is fine
            for arg in ("default", perf.PERF_FILE):
                _expect_refused(lambda a=arg: perf.assert_record_lane(a), f"lane {n}", "lane 1", "perf_e02fd55.json", "perf_record", what=f"perf_record={arg!r} from lane {n}")
        common.LANE = 2

        class _OnlyArgs:                                                           # ctx stub: ``run`` may read ``args`` and nothing else before it refuses
            def __init__(self, args):
                self.args = args

            def __getattr__(self, name):
                raise AssertionError(f"test_bv08_perf.run used ctx.{name} before it refused the committed-baseline record from lane 2")

        saved_idle = common.other_lane_listeners
        common.other_lane_listeners = lambda netstat_text=None, lane=None: {}      # the other lane is idle: only the lane rule can refuse
        try:
            _expect_refused(lambda: perf.run(_OnlyArgs({"perf_window": "manifest", "perf_record": "default"})), "lane 2", "canonical writer",
                            what="test_bv08_perf.run --arg perf_record=default from lane 2")
        finally:
            common.other_lane_listeners = saved_idle
    finally:
        common.LANE = saved


def _dense_paths(temp):
    """Paths whose owner folder is decided by ``foreign_dense_lane`` (both languages are run over the same list)."""
    return [os.path.join(temp, "sm-notes-dense", "dense_M0.db"), os.path.join(temp, "sm-notes-dense-l2", "dense_M0.db"),
            os.path.join(temp, "sm-notes-dense"), os.path.join(temp, "sm-notes-dense-l2"), os.path.join(temp, "SM-NOTES-DENSE-L2", "Dense_M1.DB"),
            os.path.join(temp, "sm-notes-dense", "sub", "x.db"), os.path.join(temp, "sm-notes-dense-l2x", "x.db"), os.path.join(temp, "sm-notes-dense2", "x.db"),
            os.path.join(temp, "sm-notes-dense-l3", "x.db"), os.path.join(temp, "sm-notes-db", "app.db"), os.path.join(temp, "sm-notes-db-l2", "app.db"),
            os.path.join(temp, "sm-notes-dense-l4", "dense_M0.db"), os.path.join(temp, "sm-notes-dense-l5"), os.path.join(temp, "sm-notes-dense-l5", "sub", "y.db"),
            os.path.join(temp, "SM-NOTES-DENSE-L3", "Dense_M1.DB"), os.path.join(temp, "sm-notes-dense-l6", "x.db"), os.path.join(temp, "sm-notes-dense-l33", "x.db"),
            os.path.join(temp, "sm-notes-dense-l3x", "x.db"), os.path.join(temp, "sm-notes-db-l3", "app.db"),
            os.path.join(temp, "other", "sm-notes-dense", "x.db"), os.path.join(temp, "sm-notes-src", "app.db"), os.path.join(temp, "dense_M0.db")]


def _check_dense_guard(temp):
    """A lane starts only from its own dense performance data files: the folder of the OTHER lane is refused (``common.foreign_dense_lane``)."""
    import common
    one, two = lane_spec(1, temp), lane_spec(2, temp)           # built on the real %TEMP%: the module-level helper of ``common`` uses it
    own1, own2 = os.path.join(one.dense_dir, "dense_M0.db"), os.path.join(two.dense_dir, "dense_M0.db")
    assert foreign_dense_lane(own1, 1, temp) is None and foreign_dense_lane(own2, 2, temp) is None, "a lane's own dense files are fine"
    assert foreign_dense_lane(own2, 1, temp) == 2 and foreign_dense_lane(own1, 2, temp) == 1, "the other lane's dense files are refused"
    assert foreign_dense_lane(two.dense_dir, 1, temp) == 2, "the other lane's dense folder itself"
    for fine in (os.path.join(temp, "sm-notes-dense-l2x", "x.db"), os.path.join(temp, "sm-notes-dense2", "x.db"), os.path.join(temp, "sm-notes-db", "app.db"),
                 os.path.join(temp, "elsewhere", "dense_M0.db"), os.path.join(temp, "sm-notes-src", "app.db"), os.path.join(temp, "sm-notes-dense-l6", "x.db"),
                 os.path.join(temp, "sm-notes-dense-l33", "x.db"), os.path.join(temp, "sm-notes-dense-l3x", "x.db"), os.path.join(temp, "sm-notes-db-l3", "app.db")):
        for n in _EXPECT_LANES:
            assert foreign_dense_lane(fine, n, temp) is None, f"{fine} is in no lane's dense folder (asked as lane {n})"
    # PT-S0: every lane refuses the dense folder of every OTHER lane and accepts its own
    for n in _EXPECT_LANES:
        own = lane_spec(n, temp).dense_dir
        for m in _EXPECT_LANES:
            for path in (os.path.join(own, "dense_M0.db"), os.path.join(own, "sub", "x.db"), own):
                assert foreign_dense_lane(path, m, temp) == (None if m == n else n), f"dense path {path} asked as lane {m}"
    # the module-level helper of ``common`` is the lane of THIS process
    assert common.DENSE_DIR == (one if common.LANE == 1 else two).dense_dir
    mine, theirs = (own1, own2) if common.LANE == 1 else (own2, own1)
    assert common.foreign_dense_lane(mine) is None and common.foreign_dense_lane(theirs) == (2 if common.LANE == 1 else 1)


def _check_lane1_messages():
    """Lane 1 prints what it printed before HX-04 (review M3): ``common.verify_instance`` with nothing listening, and the stop script's mail-sink NOTE."""
    code = ("import common\n"
            "common.listening_pids = lambda port=None: []\n"
            "try:\n    common.verify_instance(object())\n"
            "except common.ConfigError as ex:\n    print(ex)\n")
    rc, out, err = _run_python(code)
    assert rc == 0 and out.strip() == "nothing is listening on 127.0.0.1:5199; run run_isolated.ps1", f"lane 1 message changed (exit {rc}): {out!r} {err[-200:]}"
    rc, out, err = _run_python(code, SM_LANE="2")
    assert rc == 0 and "127.0.0.1:5198" in out and "run_isolated.ps1 -Lane 2" in out, f"lane 2 message: {out!r} {err[-200:]}"
    for n in (3, 4, 5):                                                                    # PT-S0
        rc, out, err = _run_python(code, SM_LANE=str(n))
        assert rc == 0 and f"127.0.0.1:{5200 - n}" in out and f"run_isolated.ps1 -Lane {n}" in out, f"lane {n} message: {out!r} {err[-200:]}"
    here = os.path.dirname(os.path.abspath(__file__))
    with open(os.path.join(here, "stop_isolated.ps1"), encoding="ascii") as f:
        stop = f.read()
    assert "$sinkName = if ($LaneNo -eq 1) { 'the mail sink' } else { \"the mail sink of lane $LaneNo (port $MailPort)\" }" in stop, "stop_isolated.ps1: the lane-1 NOTE text"
    assert 'Write-Host "NOTE: PID $sinkPid from $(Split-Path -Leaf $EnvFile) is not $sinkName any more ($($si.ExecutablePath)); leaving it alone."' in stop, "stop_isolated.ps1: NOTE"


def _check_powershell_parity(temp):
    """``lane.ps1`` (used by run_isolated.ps1 / stop_isolated.ps1) must derive the SAME table and make the same ownership decisions as Python."""
    import json
    import subprocess
    specs = {n: lane_spec(n, temp) for n in _EXPECT_LANES}
    here = os.path.dirname(os.path.abspath(__file__))
    ps1 = os.path.join(here, "lane.ps1")
    publish_cases = [[lane, name] for lane in _EXPECT_LANES for name in (
        "sm-notes-pub", "sm-notes-pub-f44e733", "sm-notes-pub-2ae1cd8", "sm-notes-pub-l2", "sm-notes-pub-f44e733-l2", "sm-notes-pub-xyz-l2",
        "sm-notes-pub-f44e733-l2x", "sm-notes-db", "sm-notes-db-l2", "SM-NOTES-PUB-F44E733-L2", "ShiftManager",
        "sm-notes-pub-l3", "sm-notes-pub-f44e733-l3", "sm-notes-pub-l4", "sm-notes-pub-f44e733-l4", "sm-notes-pub-l5", "sm-notes-pub-f44e733-l5",
        "SM-NOTES-PUB-F44E733-L5", "sm-notes-pub-f44e733-l3x", "sm-notes-pub-xyz-l4", "sm-notes-pub-f44e733-l6", "sm-notes-pub-f44e733-l1", "sm-notes-pub-f44e733-l22",
        "sm-notes-pub-f44e733-l3-l3", "sm-notes-db-l3", "sm-notes-pub-f44e733-l5\\x")]
    base = os.path.join(temp, "pub")
    exe_cases = [[lane, p] for lane in _EXPECT_LANES for p in (
        os.path.join(temp, "sm-notes-pub", "ShiftManager.exe"), os.path.join(temp, "sm-notes-pub-f44e733", "ShiftManager.exe"),
        os.path.join(temp, "sm-notes-pub-l2", "ShiftManager.exe"), os.path.join(temp, "sm-notes-pub-f44e733-l2", "ShiftManager.exe"),
        os.path.join(temp, "sm-notes-pub-f44e733-l2", "Other.exe"), os.path.join(temp, "sub", "sm-notes-pub-f44e733", "ShiftManager.exe"),
        os.path.join(temp, "ShiftManager.exe"), os.path.join(os.path.dirname(temp), "sm-notes-pub-f44e733", "ShiftManager.exe"),
        os.path.join("C:\\", "Users", "x", "Downloads", "ShiftManager", "bin", "Release", "ShiftManager.exe"), base,
        os.path.join(temp, "sm-notes-pub-l3", "ShiftManager.exe"), os.path.join(temp, "sm-notes-pub-f44e733-l3", "ShiftManager.exe"),
        os.path.join(temp, "sm-notes-pub-f44e733-l4", "ShiftManager.exe"), os.path.join(temp, "sm-notes-pub-l5", "ShiftManager.exe"),
        os.path.join(temp, "sm-notes-pub-f44e733-l5", "ShiftManager.exe"), os.path.join(temp, "sm-notes-pub-f44e733-l5", "Other.exe"),
        os.path.join(temp, "sub", "sm-notes-pub-f44e733-l4", "ShiftManager.exe"), os.path.join(temp, "sm-notes-pub-f44e733-l6", "ShiftManager.exe"))]
    resolve_cases = [[r, e] for r, e in (("", ""), ("1", ""), ("2", ""), ("", "2"), ("2", "2"), ("1", "2"), ("3", ""), ("", "3"), ("02", ""), ("0", ""), ("  2 ", ""),
                                         ("4", ""), ("5", ""), ("", "4"), ("", "5"), ("3", "3"), ("3", "4"), ("5", "1"), ("6", ""), ("", "6"), ("15", ""), ("12", ""),
                                         ("1,2", ""), ("03", ""), ("two", ""), ("-1", ""), ("  5 ", ""))]
    dense_cases = [[lane, p] for lane in _EXPECT_LANES for p in _dense_paths(temp)]
    cases = {"temp": temp, "publish": publish_cases, "exe": exe_cases, "resolve": resolve_cases, "dense": dense_cases}
    cases_file = os.path.join(os.environ.get("TEMP") or "", "lane_selftest_cases.json")
    with open(cases_file, "w", encoding="ascii") as f:
        json.dump(cases, f)
    try:
        command = f". '{ps1}'; Invoke-LaneDump -CasesFile '{cases_file}'"
        done = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", command], capture_output=True, text=True, timeout=120)
    finally:
        os.remove(cases_file)
    assert done.returncode == 0, f"lane.ps1 Invoke-LaneDump failed ({done.returncode}): {done.stderr[-400:]} {done.stdout[-400:]}"
    got = json.loads(done.stdout)
    for spec in specs.values():
        want = dict(spec._asdict())
        have = got["lanes"][str(spec.lane)]
        assert have == want, f"lane.ps1 and lane.py disagree on lane {spec.lane}: {have} != {want}"
    assert sorted(got["lanes"]) == [str(n) for n in _EXPECT_LANES], f"lane.ps1 knows lanes {sorted(got['lanes'])}, lane.py knows {_EXPECT_LANES}"
    assert got["publish"] == [publish_dir_name_ok(n, lane) for lane, n in publish_cases], f"publish-folder decision differs: {got['publish']}"
    for (lane, path), decision in zip(exe_cases, got["exe"]):
        name = os.path.basename(os.path.dirname(path))
        expect = (os.path.basename(path).lower() == "shiftmanager.exe" and os.path.dirname(os.path.dirname(path)).rstrip("\\").lower() == temp.rstrip("\\").lower()
                  and publish_dir_name_ok(name, lane))
        assert decision == expect, f"exe-path decision differs for lane {lane} {path}: ps={decision} py={expect}"
    want_resolve = []
    for req, env in resolve_cases:
        try:
            want_resolve.append(resolve_lane(req, env))
        except LaneError:
            want_resolve.append(None)
    assert got["resolve"] == want_resolve, f"lane resolution differs: ps={got['resolve']} py={want_resolve}"
    want_dense = [foreign_dense_lane(p, lane, temp) or 0 for lane, p in dense_cases]
    assert got["dense"] == want_dense, f"dense-folder decision differs: ps={got['dense']} py={want_dense}"
    # the decisions the stop script relies on, spelled out (so a wrong mirror cannot hide behind an equally wrong Python copy)
    named = {(lane, path): d for (lane, path), d in zip(exe_cases, got["exe"])}
    assert named[(1, os.path.join(temp, "sm-notes-pub-f44e733", "ShiftManager.exe"))] is True
    assert named[(1, os.path.join(temp, "sm-notes-pub-f44e733-l2", "ShiftManager.exe"))] is False        # lane 1 never stops lane 2's instance
    assert named[(2, os.path.join(temp, "sm-notes-pub-f44e733", "ShiftManager.exe"))] is False           # lane 2 never stops lane 1's instance
    assert named[(2, os.path.join(temp, "sm-notes-pub-f44e733-l2", "ShiftManager.exe"))] is True
    assert named[(1, os.path.join("C:\\", "Users", "x", "Downloads", "ShiftManager", "bin", "Release", "ShiftManager.exe"))] is False      # the owner's app
    assert named[(2, os.path.join("C:\\", "Users", "x", "Downloads", "ShiftManager", "bin", "Release", "ShiftManager.exe"))] is False
    # lanes 3-5 (PT-S0): spelled out the same way - a lane stops only the ShiftManager.exe of ITS publish folder, and lane 1 never one of lanes 2-5
    for n in (3, 4, 5):
        for other in _EXPECT_LANES:
            for exe_dir in (f"sm-notes-pub-l{n}", f"sm-notes-pub-f44e733-l{n}"):
                path = os.path.join(temp, exe_dir, "ShiftManager.exe")
                if (other, path) in named:
                    assert named[(other, path)] is (other == n), f"lane {other} on {path}: {named[(other, path)]}"
    assert named[(3, os.path.join(temp, "sm-notes-pub-f44e733-l3", "ShiftManager.exe"))] is True
    assert named[(1, os.path.join(temp, "sm-notes-pub-f44e733-l3", "ShiftManager.exe"))] is False
    assert named[(2, os.path.join(temp, "sm-notes-pub-f44e733-l3", "ShiftManager.exe"))] is False
    assert named[(3, os.path.join(temp, "sm-notes-pub-f44e733", "ShiftManager.exe"))] is False
    assert named[(3, os.path.join(temp, "sm-notes-pub-f44e733-l2", "ShiftManager.exe"))] is False
    assert named[(5, os.path.join(temp, "sm-notes-pub-f44e733-l5", "Other.exe"))] is False
    assert named[(5, os.path.join(temp, "sub", "sm-notes-pub-f44e733-l4", "ShiftManager.exe"))] is False
    for n in _EXPECT_LANES:
        assert named[(n, os.path.join("C:\\", "Users", "x", "Downloads", "ShiftManager", "bin", "Release", "ShiftManager.exe"))] is False      # the owner's app
    return len(publish_cases), len(exe_cases), len(resolve_cases), len(dense_cases)


def _check_scripts_parse():
    import subprocess
    here = os.path.dirname(os.path.abspath(__file__))
    scripts = [os.path.join(here, n) for n in ("lane.ps1", "run_isolated.ps1", "stop_isolated.ps1", "snapshot.ps1")]
    listing = ",".join("'" + p.replace("'", "''") + "'" for p in scripts)
    probe = (f"$bad = 0; foreach ($f in @({listing})) {{ $e = $null; $t = $null; [void][System.Management.Automation.Language.Parser]::ParseFile($f, [ref]$t, [ref]$e); "
             "if ($e -and $e.Count) { $bad++; Write-Output ('PARSE ERROR ' + $f + ': ' + $e[0].Message) } }; exit $bad")
    done = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", probe], capture_output=True, text=True, timeout=120)
    assert done.returncode == 0, f"PowerShell parse errors: {done.stdout[-500:]} {done.stderr[-300:]}"
    for path in scripts:
        with open(path, "rb") as f:
            data = f.read()
        assert all(b < 128 for b in data), f"{os.path.basename(path)} is not plain ASCII (Windows PowerShell 5.1 reads BOM-less files in the ANSI code page)"
    return len(scripts)


def _check_run_e2e_cli():
    """``run_e2e.py --lane`` end to end in a fresh interpreter (``--list`` needs no instance)."""
    import subprocess
    here = os.path.dirname(os.path.abspath(__file__))
    base_env = {k: v for k, v in os.environ.items() if k not in ("SM_LANE", "SM_ENV_FILE")}

    def run(args, **env_set):
        env = dict(base_env)
        env.update(env_set)
        return subprocess.run([sys.executable, os.path.join(here, "run_e2e.py")] + args, cwd=here, env=env, capture_output=True, text=True, timeout=120)

    for args, env_set in (([], {}), (["--lane", "1"], {}), (["--lane", "2"], {}), (["--lane=2"], {}), ([], {"SM_LANE": "2"}), (["--lane", "2"], {"SM_LANE": "2"}),
                          (["--lane", "3"], {}), (["--lane=4"], {}), (["--lane", "5"], {}), ([], {"SM_LANE": "5"}), (["--lane", "3"], {"SM_LANE": "3"})):
        done = run(args + ["--list", "--only", "smoke*"], **env_set)
        assert done.returncode == 0 and "test_smoke_recon" in done.stdout, f"run_e2e {args} {env_set}: exit {done.returncode} {done.stdout[-200:]} {done.stderr[-300:]}"
    must_be = f"lane must be {_EXPECT_LANE_TEXT}"
    for args, env_set, needle in ((["--lane", "6"], {}, must_be), (["--lane", "1"], {"SM_LANE": "2"}, "must agree"),
                                  (["--lane", "2"], {"SM_LANE": "1"}, "must agree"), (["--lane"], {}, "needs a value"), ([], {"SM_LANE": "9"}, must_be),
                                  (["--lane", "0"], {}, must_be), (["--lane=15"], {}, must_be), (["--lane", "3"], {"SM_LANE": "4"}, "must agree"),
                                  (["--lane", "5"], {"SM_LANE": "2"}, "must agree"), ([], {"SM_LANE": "6"}, must_be)):
        done = run(args + ["--list"], **env_set)
        assert done.returncode == 3 and needle in done.stdout + done.stderr, f"run_e2e {args} {env_set} was not refused with exit 3 ({needle}): exit {done.returncode} {done.stdout[-200:]} {done.stderr[-300:]}"
    # an abbreviation argparse would accept (--la 2) is caught after parsing: the lane was not selected before ``common`` was imported
    done = run(["--la", "2", "--list"])
    assert done.returncode == 3 and "before" in (done.stdout + done.stderr), f"--la 2 was not refused: exit {done.returncode} {done.stdout[-200:]} {done.stderr[-300:]}"


def selftest():
    import shutil
    import tempfile
    import common
    one, two, temp = _check_table()
    print("table: lane 1 == today's constants (5199 / 5299, sm-notes-db, sm-notes-env.json, sm-notes-evid, sm-notes-logs, sm-notes-wt, sm-notes-pub[-sha]); "
          "lane N (2-5) = 5200-N / 5300-N with the suffix -lN everywhere; no shared value between any two lanes, no lane folder inside another lane's folder; "
          "lanes 0/6/'1'/None refused")
    _check_resolve()
    print("resolve: no lane -> 1; SM_LANE / --lane / -Lane must agree; only exactly '1'..'5' (an empty value = not given); argv scan; publish-folder names per lane")
    d1, d2 = _check_common_constants()
    print(f"common (fresh interpreters): no lane -> port {d1['port']}, mail {d1['mail']}, DB {os.path.basename(d1['db'])}, env {os.path.basename(d1['env'])}, "
          f"evidence {os.path.basename(d1['evid'])}; SM_LANE=2 -> port {d2['port']}, mail {d2['mail']}, {os.path.basename(d2['db'])}, {os.path.basename(d2['env'])}, "
          f"{os.path.basename(d2['evid'])}; SM_LANE=3/4/5 -> 5197/5196/5195, mail 5297/5296/5295, suffix -l3/-l4/-l5; SM_LANE=6/0/02/'1,2'/two/15 refused at import")
    _check_guards(one, two, common.TEMP_DIR)
    print("guards: each lane accepts its own env record, refuses the other lane's whole record, and each field on its own (SM_BASE, SM_DB, SM_EVID, "
          "publishDir, mail port, connection string, lane marker); :5000/:5001 refused; SM_BASE/SM_DB/SM_EVID in the environment may only confirm")
    _check_guards_all_lanes(common.TEMP_DIR)
    print("guards, lanes 1-5 (PT-S0): the same refusals for every ordered pair of lanes (20 pairs x whole record, 5 fields, connection string, environment "
          "overrides), a forged lane marker, :5000/:5001 under every lane")
    _check_listeners()
    print("listeners: lane-exact netstat parse; the other lane is seen on any address (IPv4 loopback, IPv6 wildcard); require_other_lane_idle refuses naming "
          "lane, port, PID; test_bv08_perf.run refuses before it touches its context")
    _check_listeners_all_lanes()
    print("listeners, lanes 1-5 (PT-S0): every lane sees exactly the OTHER four lanes' app listeners (a mail sink port or :5000 is no lane), "
          "require_other_lane_idle names each busy lane with its port, PID and stop command")
    tmp_root = tempfile.mkdtemp(prefix="lane_selftest_")
    try:
        _check_warm_marker(tmp_root)
    finally:
        shutil.rmtree(tmp_root, ignore_errors=True)
    print("warm profile marker (P0-04): lane 1 stays the bare build sha; a profile primed on another lane is refused (lanes 1, 2 and 3 exercised)")
    _check_capture_guard()
    print("capture_baselines: the committed baseline files are written from lane 1 only (lanes 2-5 need --out)")
    _check_lane1_messages()
    print("lane 1 messages: common.verify_instance and the stop script's mail-sink NOTE print the exact pre-HX-04 text (lane 2 names its lane and port)")
    _check_perf_record_guard()
    print("test_bv08_perf: --arg perf_record=default (or a path to baseline/perf_e02fd55.json) is refused up front on lanes 2-5; lane 1 and a session file stay possible")
    _check_dense_guard(common.TEMP_DIR)
    print("dense data files: lane 1 = %TEMP%\\sm-notes-dense (as the README always said), lane N = sm-notes-dense-lN; a lane refuses every other lane's folder, "
          "lookalike names (-l2x, -l3x, -l6, -l33, dense2) and other folders stay free")
    n_pub, n_exe, n_res, n_dense = _check_powershell_parity(common.TEMP_DIR)
    print(f"lane.ps1 == lane.py: both tables (lanes 1-5) identical; {n_pub} publish-folder cases, {n_exe} executable paths, {n_res} lane resolutions, {n_dense} dense-data cases "
          "give the same decisions (a lane never accepts another lane's ShiftManager.exe, lane 1 none of lanes 2-5's, nobody the owner's app)")
    n_scripts = _check_scripts_parse()
    print(f"PowerShell: {n_scripts} scripts parse without errors and are plain ASCII")
    _check_run_e2e_cli()
    print("run_e2e.py: --lane 2..5 / --lane=N / SM_LANE=N select the lane; --lane 0 or 6, a missing value, --lane against a different SM_LANE and an abbreviation are refused (exit 3)")
    print("selftest ok: lanes 1-5 (table, defaults, resolution, guards, listeners, perf guard, perf record guard, warm marker, capture guard, PowerShell parity, CLI)")
    return 0


def main(argv):
    if argv == ["--selftest"]:
        return selftest()
    print(__doc__)
    return 0 if argv in ([], ["-h"], ["--help"]) else 3


if __name__ == "__main__":
    import lane as _canonical      # common.py imports `lane` by name: run THAT copy, so the LaneError class the self-test catches is the one common raises
    sys.exit(_canonical.main(sys.argv[1:]))
