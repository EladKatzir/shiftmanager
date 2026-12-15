"""Baseline files: normalization, storage and comparison (golden / personas / axe / outputs).

A baseline is a JSON file ``{"meta": {...}, "data": {...}}``:

* ``meta`` says what it is and where it came from (kind, build, environment, the SHA-256 of the frozen source snapshot it
  was captured from, capture time, the run's window / anchor / clock threshold). ``meta`` is evidence; only ``kind`` and
  ``snapshotSha256`` take part in a comparison.
* ``data`` is the NORMALIZED payload. The rule for what is masked: **only values that legitimately differ between two correct runs** -
  values derived from the run date, ids of rows created during the run, and secrets. Stable values of the frozen snapshot are NEVER masked.

  - *run-derived timestamps* (at or after the run threshold = the instance's start time minus 3 h) -> ``<ts>``; older ones are frozen
    snapshot values and stay literal;
  - *run-derived dates*: a date from the anchor (the first clean future week of the session) up to the end of the run's window span
    -> ``W+n`` (``n`` = days from the first day of THIS capture's window; negative for dates of earlier captures of the same session,
    e.g. in notification texts); dates before the anchor, and every date up to the last day the frozen snapshot itself covers
    (``db.snapshot_last_date()``, 2026-11-04 for ``app_20261017.db`` - after the anchor of an early run) plus one day (the archive cutoff
    the probes derive from it), are frozen snapshot dates and stay literal. Recognised shapes: ISO ``2026-11-09``,
    ISO with time (the date part becomes ``W+n``, the time stays), iCalendar ``20261109``, ``Sunday 22/11`` (weekday word + dd/MM) and
    ``Nov 17, 2026``;
  - *ids*: keys that name a row the call just created (``dayNoteId``, ``assignmentId`` ...) are always masked; the ambiguous keys
    ``id`` / ``Id`` / ``_rowid`` / ``EntityId`` / ``SourceTimeOffRequestId`` / ``shiftInstanceId`` ... are masked only when their record is
    run-derived (it carries a run timestamp or a window date); ids of seeded rows stay (the snapshot is frozen);
  - *machine / build paths*: the Windows user-profile path -> ``<profile>`` and the isolated publish folder name
    ``sm-notes-pub[-<sha>]`` -> ``sm-notes-pub-<build>`` (values the harness creates and the build under test names, not application
    behaviour);
  - the window itself (``today``, the week list) is recorded in ``meta``, never in ``data``.

Comparison (``compare_baseline.py``) refuses to compare files captured from different snapshots, flattens both payloads
to ``/path -> value`` pairs, and prints only the differences that are not listed in ``baseline/always_on_delta.json``.

``always_on_delta.json`` format (documented in README.md)::

    {"format": 1,
     "entries": [
        {"id": "P0-07-a", "task": "P0-07", "kind": "personas",          # REQUIRED: one baseline kind (no "*")
         "path": "/personas/emp_tz_text/probes/onduty_assign/*",         # REQUIRED: fnmatch glob over the flattened path; it must contain
                                                                         #   at least two literal, wildcard-free segments (no catch-all patterns)
         "change": "changed",                                            # changed | added | removed | any (default any)
         "old": 200, "new": 403,                                         # optional exact values
         "reason": "on-duty writes are authorized against the target user's desk"}]}      # REQUIRED

It ships with NO entries; the always-on tasks (P0-01..04, P0-07..09, P0-11, P0-10's translation fixes) add theirs. An entry that matches
no difference is an error (``compare_baseline.py`` exits 1; ``--allow-unused`` turns that off for exploratory runs).
"""
import copy
import datetime
import fnmatch
import json
import os
import re

import common
import db

BASELINE_DIR = os.path.join(common.HARNESS_DIR, "baseline")
DELTA_FILE = os.path.join(BASELINE_DIR, "always_on_delta.json")
GOLDEN_BUILD = "e02fd55"      # file-name suffix of the committed baselines (``*_e02fd55.json``, ``outputs_e02fd55/``): the BASE the redesign is measured against

# THE approved golden build (controller rulings R22 / R39 / R41): e02fd55 + the P0-ARC archive fixes, the local branch ``ne/p0-arc-e02fd55`` (e02fd55
# plus cherry-picks of cecbc6f + 805cda6 = hash each zip only after it is written, and fc38d30 + 2980e71 = name the zips from the stored UTC
# creation time so the Owner downloads find them; never merged). On plain e02fd55 every archive creation fails (a ZipArchive is still open while its
# SHA-256 is read) and, once that is fixed, every download answers 404 on a machine whose zone is not UTC (local-time file name vs the UTC
# CreatedAt of the audit row), so a baseline captured there would record the failures instead of real, downloadable archives. The committed
# baselines are written ONLY from this build (``capture_baselines._destination``: the exact full sha, no prefix match) and ``make_baseline``
# records it in ``meta``. One place, used by both.
GOLDEN_BRANCH = "ne/p0-arc-e02fd55"
GOLDEN_BASE = "e02fd55fd94734809ace24ccfcfe7af49abcfba6"
GOLDEN_PATCHES = [{"task": "P0-ARC",
                   "commits": ["885ebc97d7d763211c380cbc73ec0435ee7e7eed", "52d33ab7d5e71537cea5b647d1ffe8b975e130c3",
                               "f215449e7e45471a70588d80881ea94a61af9f37", "2ae1cd8b7a548bd5f3c397aed105aaf265915526"],   # the picks on GOLDEN_BRANCH, in order
                   "from": ["cecbc6f5162a62a35f9fc4ab8c7506b8b1107e29", "805cda695366ccde5e6f358683845b832e07592d",
                            "fc38d300da3d65803652c6e76cc51fb5bfb7ac3d", "2980e7128b9e29437153ab4947743b252a8e9ecc"]}]      # the commits on ne/p0-arc they came from
GOLDEN_BUILD_SHA = GOLDEN_PATCHES[-1]["commits"][-1]       # the tip of GOLDEN_BRANCH


def is_golden_build(build_sha, dirty=False):
    """True only for the exact full sha of the golden build's tip, not dirty. No prefix match: plain e02fd55 is NOT the golden build."""
    return build_sha == GOLDEN_BUILD_SHA and not dirty


KINDS = ("golden", "personas", "axe", "outputs")
HARNESS_ERROR_KEY = "_harnessError"

# --- normalization ---------------------------------------------------------------------------------------------------
_MONTHS = {m: i for i, m in enumerate(("jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"), 1)}
_RE_ISO_TS = re.compile(r"(\d{4})-(\d{2})-(\d{2})[T ](\d{2}):(\d{2})(?::(\d{2})(?:\.(\d+))?)?(Z|[+-]\d{2}:?\d{2})?")
_RE_COMPACT_TS = re.compile(r"(?<![\d])(\d{4})(\d{2})(\d{2})T(\d{2})(\d{2})(\d{2})(Z?)(?![\d])")           # iCalendar 20261109T080000Z
_RE_DATE = re.compile(r"(?<![\d-])(\d{4})-(\d{2})-(\d{2})(?![\d-])")
_RE_ICS_DATE = re.compile(r"(?<=[:=])(\d{4})(\d{2})(\d{2})(?=\r?\n|$|;|,)")
_RE_LONG_DATE = re.compile(r"\b(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\.? (\d{1,2}), (\d{4})\b")  # "Dec 02, 2026"
# the calendars print day headers as "Sunday 22/11" / a Hebrew weekday + "22/11": only that shape (weekday word, two-digit day / month) is a date
_RE_DISPLAY_DATE = re.compile(r"(?<=[A-Za-z\u0590-\u05FF] )(\d{2})/(\d{2})(?![\d/])")
_RE_WIN_PROFILE = re.compile(r"[A-Za-z]:\\Users\\[^\\'\"\s]+")      # C:\Users\<name> - a machine-specific path
# The isolated instance's PUBLISH FOLDER, a folder the harness itself creates and names after the build under test (run_isolated.ps1:
# %TEMP%\sm-notes-pub for the current checkout, %TEMP%\sm-notes-pub-<7-hex short sha> for -Build <sha>). An error message that embeds the
# path therefore differs between two correct runs of DIFFERENT builds, exactly like <profile> does between two machines. Since the P0-ARC
# fixes no committed baseline holds such a message; the rule stays for any path-bearing failure, and the archive-creation failure of plain
# e02fd55 is the historical example (it is the normalizer fixture ``archiveMessage`` in ``compare_baseline.py``). Only the folder NAME is
# masked, and only as a whole path segment (preceded by a separator, followed by neither a letter,
# a digit nor a hyphen): sm-notes-db, sm-notes-evid, or a longer name that merely starts like it stay untouched. HX-04: lane 2's publish folder
# (sm-notes-pub[-<sha>]-l2) is the same folder under another lane, so it gets the same placeholder - a lane-2 capture compares like a lane-1 one
# (PT-S0: the same for the publish folders of lanes 3-5, -l3 / -l4 / -l5).
_RE_PUB_FOLDER = re.compile(r"(?<=[\\/])sm-notes-pub(?:-[0-9a-f]{7})?(?:-l[2-5])?(?![0-9A-Za-z-])")
PUB_FOLDER_PLACEHOLDER = "sm-notes-pub-<build>"
_RE_FILE_STAMP = re.compile(r"(\d{4})(\d{2})(\d{2})_(\d{2})(\d{2})(\d{2})")       # archive_import_1_20261017_154055.zip (run clock)
_RE_ISO_DATE_FULL = re.compile(r"\d{4}-\d{2}-\d{2}")

# JSON keys that name a row THE CALL JUST CREATED: always masked (also inside JSON / query strings)
CREATED_ID_KEYS = frozenset({
    "noteId", "dayNoteId", "entryId", "textEntryId", "assignmentId", "requestId", "timeOffRequestId", "draftId", "sessionId",
    "draftSessionId", "choreId", "onDutyId", "keyId", "apiKeyId", "createdId", "newId",
})
# Keys that may name a seeded row (stable) or a row created in this run: masked only when their record is run-derived
AMBIGUOUS_ID_KEYS = frozenset({
    "id", "Id", "_rowid", "EntityId", "SourceTimeOffRequestId", "shiftInstanceId", "ShiftInstanceId", "instanceId", "LeaveGroupId", "leaveGroupId",
})
# ids embedded in text / URLs of calls on rows the harness has JUST created: "approved request #36", /Api/TimeOffRequest/36?handler=Cancel
_RE_URL_ID = re.compile(r"(/(?:Api/TimeOffRequest|api/v1/(?:chores|on-duty))/)\d+")
_RE_REQUEST_HASH = re.compile(r"((?:request|Request) )#\d+")
_ID_KEYS_RE = "|".join(sorted(re.escape(k) for k in CREATED_ID_KEYS))
_RE_JSON_ID = re.compile(r'("(?:' + _ID_KEYS_RE + r')"\s*:\s*)\d+')
_RE_FORM_ID = re.compile(r"([?&](?:" + _ID_KEYS_RE + r")=)\d+")


_ONE_DAY = datetime.timedelta(days=1)


class NormCtx:
    """What the normalizer needs to know about THIS run: ``window_start`` (first day of the capture's own window), ``anchor`` (first day
    of the session's first clean week; dates before it are frozen snapshot values), ``frozen_end`` (the last calendar day the frozen
    snapshot itself covers; neither it nor the day after it - the snapshot "horizon" the probes derive the archive cutoff from - is ever
    run-derived, even when it lies after the anchor), ``run_start`` (naive UTC datetime:
    timestamps at or after it were produced during the run) and ``span_days`` (how far past the window start the run creates data)."""

    def __init__(self, window_start, anchor=None, run_start=None, span_days=42, frozen_end=None):
        self.w = window_start
        self.anchor = anchor or window_start
        self.frozen_end = frozen_end
        self.run_start = run_start
        self.span = datetime.timedelta(days=span_days)

    @classmethod
    def for_run(cls, window_start, anchor=None, cfg=None, span_days=42):
        cfg = cfg or common.load_config(require_running=False)
        started = (cfg.raw.get("startedAt") or "").replace("Z", "")
        run_start = None
        if started:
            run_start = datetime.datetime.fromisoformat(started) - datetime.timedelta(hours=3)   # 3 h: local-time renderings of run stamps
        return cls(window_start, anchor, run_start, span_days, frozen_end=db.snapshot_last_date(cfg.raw.get("sourceDb")))

    def in_run_dates(self, d):
        """True for a date the run itself derived from the run date: from the anchor on, inside the span, and after the snapshot horizon
        (the day after the last day the frozen snapshot covers). A snapshot row dated after the anchor of an early run - the snapshot's
        last shift on 2026-11-04 - and the archive cutoff derived from it (2026-11-05) are stable values."""
        return self.anchor <= d < self.w + self.span and (self.frozen_end is None or d > self.frozen_end + _ONE_DAY)

    def date_token(self, d):
        return f"W{(d - self.w).days:+d}"

    def is_run_stamp(self, dt):
        """True for a datetime produced during the run: at or after the run threshold."""
        return self.run_start is not None and dt >= self.run_start

    def map_date(self, d, original):
        """``W+n`` for a run-derived date, the original text for anything else (a frozen snapshot value)."""
        return self.date_token(d) if self.in_run_dates(d) else original

    def record(self):
        return {"windowStart": self.w.isoformat(), "anchor": self.anchor.isoformat(), "spanDays": self.span.days,
                "frozenEnd": self.frozen_end.isoformat() if self.frozen_end else None,
                "runThresholdUtc": self.run_start.isoformat(timespec="seconds") if self.run_start else None}


def _parse_iso_ts(m):
    """-> naive UTC datetime of an ISO timestamp match, or None when it is not a valid one."""
    y, mo, d, h, mi, sec, frac, tz = m.groups()
    try:
        dt = datetime.datetime(int(y), int(mo), int(d), int(h), int(mi), int(sec or 0), int((frac or "0")[:6].ljust(6, "0")))
    except ValueError:
        return None
    if tz and tz != "Z":
        sign = 1 if tz[0] == "+" else -1
        digits = tz[1:].replace(":", "")
        dt -= sign * datetime.timedelta(hours=int(digits[:2]), minutes=int(digits[2:4] or 0))
    return dt


def normalize_text(text, nctx):
    """Placeholders for run-derived timestamps / dates / ids and machine-specific paths (the user profile, the build-named publish
    folder) in one string (see the module doc)."""
    def _iso_ts(m):
        dt = _parse_iso_ts(m)
        if dt is None:
            return m.group(0)
        if nctx.in_run_dates(dt.date()):                        # a scheduled time inside the window: relative date, same time of day
            return f"{nctx.date_token(dt.date())}T{dt:%H:%M:%S}"
        return "<ts>" if nctx.is_run_stamp(dt) else m.group(0)

    def _compact_ts(m):
        try:
            dt = datetime.datetime(*(int(x) for x in m.groups()[:6]))
        except ValueError:
            return m.group(0)
        if nctx.in_run_dates(dt.date()):
            return f"{nctx.date_token(dt.date())}T{dt:%H%M%S}{m.group(7)}"
        return "<ts>" if nctx.is_run_stamp(dt) else m.group(0)

    def _file_stamp(m):
        try:
            dt = datetime.datetime(*(int(x) for x in m.groups()))
        except ValueError:
            return m.group(0)
        return "<stamp>" if nctx.is_run_stamp(dt) else m.group(0)

    def _date(m):
        try:
            d = datetime.date(int(m.group(1)), int(m.group(2)), int(m.group(3)))
        except ValueError:
            return m.group(0)
        return nctx.map_date(d, m.group(0))

    def _display(m):
        day, month = int(m.group(1)), int(m.group(2))
        for year in (nctx.w.year - 1, nctx.w.year, nctx.w.year + 1):
            try:
                d = datetime.date(year, month, day)
            except ValueError:
                continue
            if nctx.in_run_dates(d):
                return nctx.date_token(d)
        return m.group(0)

    def _long(m):
        try:
            d = datetime.date(int(m.group(3)), _MONTHS[m.group(1).lower()], int(m.group(2)))
        except ValueError:
            return m.group(0)
        return nctx.map_date(d, m.group(0))

    text = _RE_WIN_PROFILE.sub("<profile>", text)
    text = _RE_PUB_FOLDER.sub(PUB_FOLDER_PLACEHOLDER, text)       # before the date rules: a short sha can be all digits
    text = _RE_FILE_STAMP.sub(_file_stamp, text)
    text = _RE_URL_ID.sub(lambda m: m.group(1) + "<id>", text)
    text = _RE_REQUEST_HASH.sub(lambda m: m.group(1) + "#<id>", text)
    text = _RE_JSON_ID.sub(lambda m: m.group(1) + '"<id>"', text)
    text = _RE_FORM_ID.sub(lambda m: m.group(1) + "<id>", text)
    text = _RE_ISO_TS.sub(_iso_ts, text)
    text = _RE_COMPACT_TS.sub(_compact_ts, text)
    text = _RE_LONG_DATE.sub(_long, text)
    text = _RE_DISPLAY_DATE.sub(_display, text)
    text = _RE_DATE.sub(_date, text)
    text = _RE_ICS_DATE.sub(_date, text)
    return text


def _run_derived_value(value, nctx):
    """Does this scalar prove that its record was created / scheduled during the run? (a run timestamp or a run-window date)"""
    if not isinstance(value, str):
        return False
    v = value.strip()
    m = _RE_ISO_TS.fullmatch(v)
    if m:
        dt = _parse_iso_ts(m)
        return dt is not None and (nctx.is_run_stamp(dt) or nctx.in_run_dates(dt.date()))
    if _RE_ISO_DATE_FULL.fullmatch(v):
        try:
            return nctx.in_run_dates(datetime.date.fromisoformat(v))
        except ValueError:
            return False
    return False


def _is_id_value(v):
    return isinstance(v, (int, str)) and not isinstance(v, bool) and v not in (0, "", "0")


def normalize(obj, nctx, _key=None):
    """Recursively normalize ``obj`` (see the module doc). Pure: returns a new structure."""
    if isinstance(obj, dict):
        run_derived = None
        out = {}
        for k, v in obj.items():
            if k in CREATED_ID_KEYS and _is_id_value(v):
                out[k] = "<id>"
            elif k in AMBIGUOUS_ID_KEYS and _is_id_value(v):
                if run_derived is None:
                    run_derived = any(_run_derived_value(x, nctx) for x in obj.values())
                out[k] = "<id>" if run_derived else v
            else:
                out[k] = normalize(v, nctx, k)
        return out
    if isinstance(obj, (list, tuple)):
        return [normalize(v, nctx, _key) for v in obj]
    if isinstance(obj, str):
        return normalize_text(common.redact(obj), nctx)
    return obj


def find_harness_errors(obj, path=""):
    """Paths of every ``_harnessError`` marker in a payload. The marker is written ONLY by the harness when one of its own steps
    failed (login, a missing element ...); it cannot collide with an application ``error`` field."""
    found = []
    if isinstance(obj, dict):
        for k, v in obj.items():
            if k == HARNESS_ERROR_KEY:
                found.append(f"{path}/{k}: {v}")
            else:
                found += find_harness_errors(v, f"{path}/{k}")
    elif isinstance(obj, (list, tuple)):
        for i, v in enumerate(obj):
            found += find_harness_errors(v, f"{path}/{i}")
    return found


def assert_no_harness_errors(data, what="payload"):
    errors = find_harness_errors(data)
    if errors:
        raise AssertionError(f"the harness itself failed while capturing the {what} ({len(errors)} marker(s)); first: {errors[0]}")


# --- storage ----------------------------------------------------------------------------------------------------------
def snapshot_sha256(cfg=None):
    """SHA-256 of the frozen source snapshot the running isolated copy was made from (``sm-notes-env.json``)."""
    cfg = cfg or common.load_config(require_running=False)
    sha = cfg.source_sha256
    if not sha:
        raise common.ConfigError("sm-notes-env.json has no sourceSha256 - baselines need a copy made from a snapshot")
    return sha


FRESH_COPY_TABLES = ("Users", "Grants", "Companies", "Molecules", "ShiftInstances", "ShiftAssignments", "Chores", "OnDuties",
                     "TimeOffRequests", "CalendarDayNotes", "CalendarTextEntries", "DraftSessions", "ApiKeys", "Projects")


def assert_fresh_copy(cfg, tables=FRESH_COPY_TABLES, restart_hint="Restart with run_isolated.ps1 (no -KeepDb)."):
    """The isolated DB must still be an UNTOUCHED copy of the file it was made from: compare the row counts of ``tables`` with that
    source (``sourceDb`` of ``sm-notes-env.json``; the frozen snapshot, or the dense data file of a ``-SourceDb`` run). A comparison
    against a baseline is only meaningful when both sides went through the same states. Raises ``ConfigError``."""
    src = cfg.raw.get("sourceDb")
    if not src or not os.path.exists(src):
        raise common.ConfigError(f"cannot verify the copy is fresh: the source database {src!r} is not readable")
    drift = {}
    for t in tables:
        was = db.immutable_scalar(src, f'SELECT COUNT(*) FROM "{t}"')
        now = db.scalar(f'SELECT COUNT(*) FROM "{t}"', (), None)
        if was != now:
            drift[t] = (was, now)
    if drift:
        raise common.ConfigError(
            "the isolated DB is not a fresh copy of its source any more (table: source -> now) "
            f"{drift}. {restart_hint}")


def make_baseline(kind, data, window, nctx, extra_meta=None):
    """Wrap a NORMALIZED payload with its ``meta`` (the run's window / anchor / threshold live here, not in ``data``)."""
    cfg = common.load_config(require_running=False)
    meta = {
        "kind": kind,
        "build": cfg.build_sha,
        "buildRef": cfg.raw.get("buildRef"),
        "buildDirty": cfg.raw.get("buildDirty"),
        "environment": cfg.environment,
        "snapshotSha256": snapshot_sha256(cfg),
        "sourceIsFrozenSnapshot": cfg.raw.get("sourceIsFrozenSnapshot"),
        "capturedAt": datetime.datetime.now().isoformat(timespec="seconds"),
        "weekStart": window.start.isoformat(),
        "window": window.record(),
        "normalization": nctx.record(),
        "note": "data is normalized (see baselines.py): run-derived timestamps -> <ts>, run-derived dates -> W+n, ids created in the run -> <id>, "
                "the user profile -> <profile>, the publish folder name -> sm-notes-pub-<build>; frozen snapshot values are untouched",
    }
    if is_golden_build(cfg.build_sha, cfg.raw.get("buildDirty")):      # a capture of the approved golden build says what it is made of
        meta["goldenBase"] = GOLDEN_BASE
        meta["goldenPatches"] = copy.deepcopy(GOLDEN_PATCHES)
    meta.update(extra_meta or {})
    return {"meta": meta, "data": data}


def save_json(path, obj):
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(common.redact_obj(obj), f, ensure_ascii=False, indent=1, sort_keys=False)
        f.write("\n")
    return path


def load_json(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def default_path(kind):
    if kind == "outputs":
        return os.path.join(BASELINE_DIR, f"outputs_{GOLDEN_BUILD}")
    return os.path.join(BASELINE_DIR, f"{kind}_{GOLDEN_BUILD}.json")


# --- comparison ------------------------------------------------------------------------------------------------------
def flatten(obj, prefix=""):
    """``{"/a/0/b": value}`` for every leaf (empty containers are leaves too)."""
    out = {}
    if isinstance(obj, dict):
        if not obj:
            out[prefix or "/"] = {}
        for k, v in obj.items():
            out.update(flatten(v, f"{prefix}/{k}"))
    elif isinstance(obj, list):
        if not obj:
            out[prefix or "/"] = []
        for i, v in enumerate(obj):
            out.update(flatten(v, f"{prefix}/{i}"))
    else:
        out[prefix or "/"] = obj
    return out


def diff_data(golden, current):
    """-> list of ``{"path", "change": changed|added|removed, "old", "new"}`` between two normalized payloads."""
    g, c = flatten(golden), flatten(current)
    diffs = []
    for path in sorted(set(g) | set(c)):
        if path in g and path in c:
            if g[path] != c[path]:
                diffs.append({"path": path, "change": "changed", "old": g[path], "new": c[path]})
        elif path in g:
            diffs.append({"path": path, "change": "removed", "old": g[path], "new": None})
        else:
            diffs.append({"path": path, "change": "added", "old": None, "new": c[path]})
    return diffs


_CHANGES = ("changed", "added", "removed", "any")


def validate_delta(delta, source="always_on_delta.json"):
    """Strict check of the always-on delta: every entry has id / task / kind / path / reason, ``kind`` is one real kind (no ``*``), the
    path is rooted and contains at least two literal (wildcard-free) segments (no catch-all patterns - fnmatch's ``*`` spans ``/``),
    ``change`` is known, ids are unique. Raises ``ConfigError``."""
    if delta.get("format") != 1 or not isinstance(delta.get("entries"), list):
        raise common.ConfigError(f"{source}: expected {{\"format\": 1, \"entries\": [...]}}")
    seen = set()
    for i, e in enumerate(delta["entries"]):
        where = f"{source} entry #{i} ({e.get('id', '?')})"
        for key in ("id", "task", "kind", "path", "reason"):
            if not isinstance(e.get(key), str) or not e[key].strip():
                raise common.ConfigError(f"{where}: '{key}' is required (a non-empty string)")
        if e["id"] in seen:
            raise common.ConfigError(f"{where}: duplicate id")
        seen.add(e["id"])
        if e["kind"] not in KINDS:
            raise common.ConfigError(f"{where}: 'kind' must be one of {KINDS} (no '*': an entry belongs to one baseline)")
        if not e["path"].startswith("/"):
            raise common.ConfigError(f"{where}: 'path' must start with '/'")
        literal = [seg for seg in e["path"].strip("/").split("/") if seg and not any(ch in seg for ch in "*?[")]
        if len(literal) < 2:
            raise common.ConfigError(f"{where}: 'path' {e['path']!r} is a catch-all - it must name at least two literal (wildcard-free) segments")
        if e.get("change", "any") not in _CHANGES:
            raise common.ConfigError(f"{where}: 'change' must be one of {_CHANGES}")


def load_delta(path=DELTA_FILE):
    if not os.path.exists(path):
        return {"format": 1, "entries": []}
    delta = load_json(path)
    validate_delta(delta, os.path.basename(path))
    return delta


def _entry_matches(entry, kind, d):
    if entry["kind"] != kind:
        return False
    if not fnmatch.fnmatchcase(d["path"], entry["path"]):
        return False
    if entry.get("change", "any") not in ("any", d["change"]):
        return False
    if "old" in entry and entry["old"] != d["old"]:
        return False
    if "new" in entry and entry["new"] != d["new"]:
        return False
    return True


def filter_delta(diffs, kind, delta):
    """-> ``(unlisted, listed, unused_entries)``: differences NOT covered by the always-on delta, the ones that are,
    and the delta entries of this kind that matched nothing."""
    used = set()
    unlisted, listed = [], []
    for d in diffs:
        hit = None
        for i, e in enumerate(delta["entries"]):
            if _entry_matches(e, kind, d):
                hit = i
                used.add(i)
                break
        (listed if hit is not None else unlisted).append(d)
    unused = [e for i, e in enumerate(delta["entries"]) if i not in used and e["kind"] == kind]
    return unlisted, listed, unused


class SnapshotMismatch(Exception):
    """The comparison is refused: the two baselines come from different frozen snapshots / kinds, or one of them did not come from a fresh
    copy (``meta.freshCopy`` is false) - comparing them would be meaningless."""


def require_comparable(golden_meta, current_meta):
    """The refusals every comparison against a baseline file goes through: same ``kind``, same frozen snapshot hash, neither side a
    ``freshCopy=false`` development capture. Raises ``SnapshotMismatch``. ``compare`` (golden / personas / axe / outputs) and the
    performance test (``test_bv08_perf``, which compares numbers instead of a flattened payload) both call it, so there is ONE place
    that decides whether two baseline files may be compared."""
    gm, cm = golden_meta, current_meta
    if gm.get("kind") != cm.get("kind"):
        raise SnapshotMismatch(f"different kinds: golden is {gm.get('kind')!r}, current is {cm.get('kind')!r}")
    if gm.get("snapshotSha256") != cm.get("snapshotSha256"):
        raise SnapshotMismatch(
            f"snapshot hash differs: golden {str(gm.get('snapshotSha256'))[:16]}..., current {str(cm.get('snapshotSha256'))[:16]}... - "
            "refusing to compare. Re-capturing = a new snapshot AND new goldens, explicitly.")
    for side, meta in (("golden", gm), ("current", cm)):
        if meta.get("freshCopy") is False:       # --allow-dirty development capture: its states differ from a fresh run's
            raise SnapshotMismatch(f"the {side} baseline is marked freshCopy=false (a development capture on a copy that was not fresh) - "
                                   "refusing to compare; capture it again on a fresh copy of the frozen snapshot")


def compare(golden, current, delta=None):
    """Compare two baseline files (dicts with ``meta`` + ``data``). Raises ``SnapshotMismatch`` across snapshots/kinds.

    -> ``{"kind", "unlisted": [...], "listed": [...], "unused": [...], "total": n}``"""
    gm, cm = golden["meta"], current["meta"]
    require_comparable(gm, cm)
    diffs = diff_data(golden["data"], current["data"])
    unlisted, listed, unused = filter_delta(diffs, gm["kind"], delta if delta is not None else load_delta())
    return {"kind": gm["kind"], "unlisted": unlisted, "listed": listed, "unused": unused, "total": len(diffs)}


def format_diff(d, limit=200):
    def short(v):
        s = json.dumps(v, ensure_ascii=False, default=str)
        return s if len(s) <= limit else s[:limit] + "..."
    if d["change"] == "changed":
        return f"  ~ {d['path']}\n      golden : {short(d['old'])}\n      current: {short(d['new'])}"
    if d["change"] == "removed":
        return f"  - {d['path']}   (only in golden: {short(d['old'])})"
    return f"  + {d['path']}   (only in current: {short(d['new'])})"


def check(kind, data, window, golden_path=None, extra_meta=None, anchor=None):
    """Normalize ``data`` captured NOW, wrap it, and compare it with the committed baseline of ``kind``.

    -> ``(current_baseline, result)`` where ``result`` is the ``compare`` dict, or ``None`` when no baseline file exists
    (``SnapshotMismatch`` propagates: a baseline from another snapshot is never compared)."""
    nctx = NormCtx.for_run(window.start, anchor)
    assert_no_harness_errors(data, kind)
    current = make_baseline(kind, normalize(data, nctx), window, nctx, extra_meta)
    path = golden_path or default_path(kind)
    if not os.path.exists(path):
        return current, None
    return current, compare(load_json(path), current)


def assert_matches(kind, result):
    """Raise ``AssertionError`` listing every difference that is not covered by the always-on delta, and every delta entry that matched nothing."""
    if result is None:
        return "no baseline file"
    problems = []
    if result["unlisted"]:
        shown = "\n".join(format_diff(d) for d in result["unlisted"][:40])
        more = f"\n  ... and {len(result['unlisted']) - 40} more" if len(result["unlisted"]) > 40 else ""
        problems.append(f"{len(result['unlisted'])} difference(s) from the {kind} baseline are not in the always-on delta:\n{shown}{more}")
    if result["unused"]:
        problems.append("always-on delta entries that matched no difference: " + ", ".join(e["id"] for e in result["unused"]))
    if problems:
        raise AssertionError("\n".join(problems))
    return f"matches ({len(result['listed'])} difference(s) covered by the always-on delta)"
