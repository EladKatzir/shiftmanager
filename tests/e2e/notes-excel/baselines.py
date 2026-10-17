"""Baseline files: normalization, storage and comparison (golden / personas / axe / outputs).

A baseline is a JSON file ``{"meta": {...}, "data": {...}}``:

* ``meta`` says what it is and where it came from (kind, build, environment, the SHA-256 of the frozen source snapshot it
  was captured from, capture time, the relative week the data refers to). ``meta`` is evidence; only ``kind`` and
  ``snapshotSha256`` take part in a comparison.
* ``data`` is the NORMALIZED payload: ids of generated rows, timestamps and calendar dates are replaced by placeholders so
  two runs of the same build on the same frozen snapshot produce the same ``data`` even though they ran on different days
  (dates inside the run's relative window become ``W+n`` = "n days after the first day of the fixture week").

Comparison (``compare_baseline.py``) refuses to compare files captured from different snapshots, flattens both payloads
to ``/path -> value`` pairs, and prints only the differences that are not listed in ``baseline/always_on_delta.json``.

``always_on_delta.json`` format (documented in README.md)::

    {"format": 1,
     "entries": [
        {"id": "P0-07-a", "task": "P0-07", "kind": "personas",      # baseline kind, or "*" for all
         "path": "/personas/emp.tz.text/probes/onduty_assign/*",      # fnmatch glob over the flattened path
         "change": "changed",                                         # changed | added | removed | any
         "old": 200, "new": 403,                                      # optional exact values
         "reason": "on-duty writes are authorized against the target user's desk"}]}

It ships with NO entries; the always-on tasks (P0-01..04, P0-07..09, P0-11, P0-10's translation fixes) add theirs.
"""
import datetime
import fnmatch
import json
import os
import re

import common

BASELINE_DIR = os.path.join(common.HARNESS_DIR, "baseline")
DELTA_FILE = os.path.join(BASELINE_DIR, "always_on_delta.json")
GOLDEN_BUILD = "e02fd55"

KINDS = ("golden", "personas", "axe", "outputs")

# --- normalization ---------------------------------------------------------------------------------------------------
_RE_ISO_TS = re.compile(r"\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?")
_RE_ICS_TS = re.compile(r"\d{8}T\d{6}Z?")
_RE_DATE = re.compile(r"(?<![\d-])(\d{4})-(\d{2})-(\d{2})(?![\d-])")
_RE_ICS_DATE = re.compile(r"(?<=[:=])(\d{4})(\d{2})(\d{2})(?=\r?\n|$|;|,)")
_RE_WIN_PROFILE = re.compile(r"[A-Za-z]:\\Users\\[^\\'\"\s]+")      # C:\Users\<name> - a machine-specific path
_RE_FILE_STAMP = re.compile(r"\d{8}_\d{6}")                                # archive_import_1_20261017_154055.zip
# the calendars print day headers as "Sunday 22/11" / Hebrew weekday + "22/11": only that shape (weekday word, two-digit day / month) is a date
_RE_DISPLAY_DATE = re.compile(r"(?<=[A-Za-z֐-׿] )(\d{2})/(\d{2})(?![\d/])")
_RE_GUID = re.compile(r"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")
_RE_TOKENISH = re.compile(r"\b[A-Za-z0-9_-]{40,}\b")

# JSON/DB keys whose value is the id of a row the run CREATED (auto-increment: differs between runs)
MASK_KEYS = frozenset({
    "id", "Id", "noteId", "dayNoteId", "entryId", "textEntryId", "assignmentId", "instanceId", "shiftInstanceId",
    "requestId", "timeOffRequestId", "draftId", "sessionId", "draftSessionId", "choreId", "onDutyId", "keyId", "apiKeyId",
    "_rowid", "LeaveGroupId", "leaveGroupId", "createdId", "newId", "EntityId",
})


def day_offset(day_str, week_start, span=28):
    """``'2026-11-10'`` relative to ``week_start`` -> ``'W+2'`` when inside ``[-7, span)`` days, else ``'<date>'``."""
    try:
        d = datetime.date.fromisoformat(day_str)
    except ValueError:
        return day_str
    n = (d - week_start).days
    return f"W{n:+d}" if -7 <= n < span else "<date>"


_ID_KEYS_RE = "|".join(sorted(re.escape(k) for k in ("id", "Id", "noteId", "dayNoteId", "entryId", "textEntryId", "assignmentId",
                                                       "instanceId", "shiftInstanceId", "requestId", "timeOffRequestId", "draftId",
                                                       "sessionId", "choreId", "onDutyId", "keyId", "apiKeyId", "createdId")))
_RE_JSON_ID = re.compile(r'("(?:' + _ID_KEYS_RE + r')"\s*:\s*)\d+')
_RE_FORM_ID = re.compile(r"([?&](?:" + _ID_KEYS_RE + r")=)\d+")


def normalize_text(text, week_start):
    """Placeholders for timestamps, GUIDs, long token-like strings, ids of created rows (inside JSON / query strings) and
    calendar dates in one string."""
    def _display(m):
        day, month = int(m.group(1)), int(m.group(2))
        for year in (week_start.year - 1, week_start.year, week_start.year + 1):
            try:
                n = (datetime.date(year, month, day) - week_start).days
            except ValueError:
                continue
            if -7 <= n < 28:
                return f"W{n:+d}"
        return "<date>"

    text = _RE_DISPLAY_DATE.sub(_display, text)
    text = _RE_WIN_PROFILE.sub("<profile>", text)
    text = _RE_FILE_STAMP.sub("<stamp>", text)
    text = _RE_JSON_ID.sub(lambda m: m.group(1) + '"<id>"', text)
    text = _RE_FORM_ID.sub(lambda m: m.group(1) + "<id>", text)
    text = _RE_ISO_TS.sub("<ts>", text)
    text = _RE_ICS_TS.sub("<ts>", text)
    text = _RE_GUID.sub("<guid>", text)
    text = _RE_TOKENISH.sub("<token>", text)

    def _d(m):
        return day_offset(f"{m.group(1)}-{m.group(2)}-{m.group(3)}", week_start)

    text = _RE_DATE.sub(_d, text)
    text = _RE_ICS_DATE.sub(_d, text)
    return text


def normalize(obj, week_start, _key=None):
    """Recursively normalize ``obj`` (see the module doc). Pure: returns a new structure."""
    if isinstance(obj, dict):
        return {k: normalize(v, week_start, k) for k, v in obj.items()}
    if isinstance(obj, (list, tuple)):
        return [normalize(v, week_start, _key) for v in obj]
    if _key in MASK_KEYS and obj not in (None, "", 0, False):
        return "<id>"
    if isinstance(obj, str):
        return normalize_text(common.redact(obj), week_start)
    return obj


# --- storage ----------------------------------------------------------------------------------------------------------
def snapshot_sha256(cfg=None):
    """SHA-256 of the frozen source snapshot the running isolated copy was made from (``sm-notes-env.json``)."""
    cfg = cfg or common.load_config(require_running=False)
    sha = cfg.source_sha256
    if not sha:
        raise common.ConfigError("sm-notes-env.json has no sourceSha256 - baselines need a copy made from a snapshot")
    return sha


def make_baseline(kind, data, week_start, extra_meta=None):
    """Wrap a NORMALIZED payload with its ``meta``."""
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
        "weekStart": week_start.isoformat(),
        "note": "data is normalized: generated ids -> <id>, timestamps -> <ts>, dates inside the run's window -> W+n, other dates -> <date>",
    }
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


def load_delta(path=DELTA_FILE):
    if not os.path.exists(path):
        return {"format": 1, "entries": []}
    delta = load_json(path)
    if delta.get("format") != 1 or not isinstance(delta.get("entries"), list):
        raise common.ConfigError(f"{path}: expected {{\"format\": 1, \"entries\": [...]}}")
    return delta


def _entry_matches(entry, kind, d):
    if entry.get("kind", "*") not in ("*", kind):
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
    and the delta entries that matched nothing."""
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
    unused = [e for i, e in enumerate(delta["entries"]) if i not in used and e.get("kind", "*") in ("*", kind)]
    return unlisted, listed, unused


class SnapshotMismatch(Exception):
    """The two baselines come from different frozen snapshots - comparing them would be meaningless."""


def compare(golden, current, delta=None):
    """Compare two baseline files (dicts with ``meta`` + ``data``). Raises ``SnapshotMismatch`` across snapshots/kinds.

    -> ``{"kind", "unlisted": [...], "listed": [...], "unused": [...], "total": n}``"""
    gm, cm = golden["meta"], current["meta"]
    if gm.get("kind") != cm.get("kind"):
        raise SnapshotMismatch(f"different kinds: golden is {gm.get('kind')!r}, current is {cm.get('kind')!r}")
    if gm.get("snapshotSha256") != cm.get("snapshotSha256"):
        raise SnapshotMismatch(
            f"snapshot hash differs: golden {str(gm.get('snapshotSha256'))[:16]}..., current {str(cm.get('snapshotSha256'))[:16]}... - "
            "refusing to compare. Re-capturing = a new snapshot AND new goldens, explicitly.")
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


def check(kind, data, window, golden_path=None, extra_meta=None):
    """Normalize ``data`` captured NOW, wrap it, and compare it with the committed baseline of ``kind``.

    -> ``(current_baseline, result)`` where ``result`` is the ``compare`` dict, or ``None`` when no baseline file exists
    (``SnapshotMismatch`` propagates: a baseline from another snapshot is never compared)."""
    current = make_baseline(kind, normalize(data, window.start), window.start, extra_meta)
    path = golden_path or default_path(kind)
    if not os.path.exists(path):
        return current, None
    return current, compare(load_json(path), current)


def assert_matches(kind, result):
    """Raise ``AssertionError`` listing every difference that is not covered by the always-on delta."""
    if result is None:
        return "no baseline file"
    if result["unlisted"]:
        shown = "\n".join(format_diff(d) for d in result["unlisted"][:40])
        more = f"\n  ... and {len(result['unlisted']) - 40} more" if len(result["unlisted"]) > 40 else ""
        raise AssertionError(f"{len(result['unlisted'])} difference(s) from the {kind} baseline are not in the always-on delta:\n{shown}{more}")
    return f"matches ({len(result['listed'])} difference(s) covered by the always-on delta)"
