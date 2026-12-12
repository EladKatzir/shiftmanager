"""Shared configuration for the isolated notes-excel E2E harness.

Everything a test needs to know about the ISOLATED instance comes from here:

* ``%TEMP%\\sm-notes-env.json`` (written by ``run_isolated.ps1``) is the single source of truth for the
  base URL, the database file, the evidence folder and the connection string the instance was started with.
* Environment variables ``SM_BASE`` / ``SM_DB`` / ``SM_EVID`` may be set, but only to confirm what the
  instance was started with - a value that differs from the recorded start-up configuration aborts the
  run (``ConfigError``) before any test touches anything.
* Nothing here has import-time side effects other than switching stdout to UTF-8 (no file or network I/O).

Nothing in this harness may ever point at the developer's own app (:5000) or its ``app.db``.
"""
import datetime
import hashlib
import hmac
import json
import os
import re
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

try:
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
except Exception:  # pragma: no cover - only when stdout is not a text stream
    pass

HARNESS_DIR = os.path.dirname(os.path.abspath(__file__))
TEMP_DIR = os.path.realpath(os.environ.get("TEMP") or tempfile.gettempdir())
WORKTREE_DIR = os.path.dirname(os.path.dirname(os.path.dirname(HARNESS_DIR)))   # tests/e2e/notes-excel -> the repository / worktree root

ISOLATED_HOST = "127.0.0.1"
ISOLATED_PORT = 5199
FORBIDDEN_PORTS = (5000, 5001)  # the developer's own app

DB_DIR = os.path.join(TEMP_DIR, "sm-notes-db")  # the only folder a test may write a DB file in
ENV_FILE = os.environ.get("SM_ENV_FILE") or os.path.join(TEMP_DIR, "sm-notes-env.json")
EVID_ROOT_DEFAULT = os.path.join(TEMP_DIR, "sm-notes-evid")
SNAPSHOT_JSON = os.path.join(HARNESS_DIR, "baseline", "source_snapshot.json")

# Seeded dev personas (emails only - the password always comes from SM_TEST_PWD).
PERSONAS = {
    "moladmin_oren": "moladmin.oren@test",      # MoleculeAdmin, Tzafona desk / Oren molecule, assigner
    "moladmin_ella": "moladmin.ella@test",      # MoleculeAdmin, other molecule
    "kabar_tzafona": "kabar.tzafona@test",      # BRDirector, same desk as oren
    "kabar_hir": "kabar.hir@test",              # BRDirector, he-IL, cross-desk viewer
    "emp_tz_alhut": "emp.tz.alhut@test",        # Employee, note-only user
    "alhut1_tzafona": "alhut1.tzafona@test",    # Employee (DoesChores), subject of notes
    "owner2": "owner2@test",                    # Owner (Feature Flags), row-less calendar
}

# Round-2 persona set (BV-11): one account per role template / grant shape, all seeded in the snapshot except the last.
PERSONAS.update({
    "areaadmin": "areaadmin@test",              # AreaAdmin
    "assigner_oren": "assigner.oren@test",      # Assigner (AssignChores area-wide)
    "dir_alhut": "dir.alhut@test",              # Director
    "emp_tz_text": "emp.tz.text@test",          # Employee + ManageOnDuty (on-duty-only manager; granted by fixtures/bv11_fixtures.py)
    "group1": "group1@test",                    # GroupUser
    "mgr_alhut_tz": "mgr.alhut.tz@test",        # Lead
    "mil1": "mil1@test",                        # Mil, member of desks 1 and 2 (desk-switch cases)
    "nogrants": "nogrants@test",                # auto-granted employee baseline
    "trainee_alhut": "trainee.alhut@test",      # Trainee
    "deptlead_tz": "qa.deptlead.tz@test",       # DepartmentLead, desk 1 - NOT in the snapshot: created by fixtures/bv11_fixtures.py
    "alhut2_tzafona": "alhut2.tzafona@test",    # second subject employee (Dana/Avi pair with alhut1)
    "emp_hit_alhut": "emp.hit.alhut@test",      # Hitazmut desk, molecule 2, Alhut (other-molecule subject)
})
SECOND_TENANT_EMAIL = "bv2.manager@test"        # Project 2 manager; password = second_tenant_password() (derived, never stored)
DEFAULT_PERSONA = "moladmin_oren"
OWNER_PERSONA = "owner2"


class ConfigError(RuntimeError):
    """The harness configuration is missing, stale or inconsistent - abort before any test runs."""


class Skip(Exception):
    """Raised by a test (or ``ctx.skip``) to mark itself skipped, with the reason as the message."""


class Inconclusive(Exception):
    """Raised by a test that ran to the end but could not reach a verdict (a performance comparison whose timings sit inside the measured noise,
    or were taken on a machine whose speed differs from the recording's). It is neither a pass nor a failure: ``run_e2e.py`` records the status
    ``inconclusive`` and ends with exit code 4 unless something failed. ``result`` (optional) is the test's result dict, kept in ``summary.json``."""

    def __init__(self, reason, result=None):
        super().__init__(reason)
        self.result = result


# --------------------------------------------------------------------------------------------------
# Instance configuration
# --------------------------------------------------------------------------------------------------
class Config:
    """The recorded start-up configuration of the isolated instance (immutable after load)."""

    def __init__(self, raw, env_file):
        self.raw = raw
        self.env_file = env_file
        self.base = raw["SM_BASE"]
        self.db = raw["SM_DB"]
        self.evid_root = raw["SM_EVID"]
        self.pid = raw.get("pid")
        self.running = bool(raw.get("running"))
        self.build_sha = raw.get("buildSha")
        self.environment = raw.get("environment")
        self.connection_string = raw.get("connectionString")
        self.hmac_secret = raw.get("hmacSecret")
        self.source_sha256 = raw.get("sourceSha256")
        self.mail = raw.get("mail") or {}

    def public_summary(self):
        """Config subset that is safe to store in evidence (no secrets)."""
        return {
            "base": self.base,
            "db": self.db,
            "pid": self.pid,
            "running": self.running,
            "buildSha": self.build_sha,
            "buildDirty": self.raw.get("buildDirty"),
            "environment": self.environment,
            "sourceSha256": self.source_sha256,
            "sourceIsFrozenSnapshot": self.raw.get("sourceIsFrozenSnapshot"),
            "startedAt": self.raw.get("startedAt"),
            "startupSeconds": self.raw.get("startupSeconds"),
            "mail": {k: v for k, v in self.mail.items() if k != "apiKey"},
        }


_CONFIG = None


def _norm_path(p):
    return os.path.normcase(os.path.realpath(os.path.abspath(p)))


def _data_source_of(connection_string):
    m = re.search(r"(?i)(?:^|;)\s*Data Source\s*=\s*([^;]+)", connection_string or "")
    if not m:
        raise ConfigError(f"connection string has no 'Data Source': {connection_string!r}")
    return m.group(1).strip().strip('"')


def is_inside(path, folder):
    """True if ``path`` resolves to a location inside ``folder`` (or is the folder itself)."""
    p, f = _norm_path(path), _norm_path(folder)
    try:
        return os.path.commonpath([p, f]) == f
    except ValueError:  # different drives
        return False


def resolve_out_path(path, roots=None):
    """Validate the ``--out`` path of a capture and return its absolute form.

    * On Windows the path must carry a drive letter: a POSIX-style path (``/c/Users/...``) or a drive-less one is resolved against the
      current drive root by Windows Python and would silently write to ``C:/c/Users/...``;
    * it must resolve inside %TEMP% or the worktree (``roots`` overrides the allowed folders, for the self-test) - never somewhere else
      on the machine (the main checkout, another project, a stray folder that happens to exist).
    """
    if not path or not str(path).strip():
        raise ConfigError("--out is empty")
    if os.name == "nt" and not os.path.splitdrive(path)[0]:
        raise ConfigError(
            f"--out {path!r} has no drive letter: Windows Python resolves a POSIX-style (/c/Users/...) or drive-less path against the drive root "
            "and would write to C:/c/... - give an absolute Windows path such as C:/Users/<you>/AppData/Local/Temp/<folder>")
    allowed = list(roots) if roots is not None else [TEMP_DIR, WORKTREE_DIR]
    if not any(is_inside(path, r) for r in allowed):
        raise ConfigError(f"--out {path!r} resolves to {os.path.realpath(path)!r}, outside the allowed folders ({'; '.join(allowed)})")
    return os.path.abspath(path)


def load_config(require_running=True, reload=False):
    """Load and validate ``sm-notes-env.json``; cached per process.

    Aborts (ConfigError) when:
      * the file is missing or unreadable;
      * SM_BASE is not http://127.0.0.1:5199 (and never :5000);
      * SM_DB is not inside %TEMP%\\sm-notes-db, or differs from the 'Data Source' of the connection string
        the instance was started with, or an SM_DB/SM_BASE/SM_EVID environment variable disagrees with it;
      * ``require_running`` and the instance is not recorded as running.
    """
    global _CONFIG
    if _CONFIG is not None and not reload:
        if require_running and not _CONFIG.running:
            raise ConfigError("the isolated instance is recorded as stopped; start it with run_isolated.ps1")
        return _CONFIG

    if not os.path.exists(ENV_FILE):
        raise ConfigError(
            f"{ENV_FILE} not found - start the isolated instance first: "
            "powershell -ExecutionPolicy Bypass -File tests\\e2e\\notes-excel\\run_isolated.ps1")
    try:
        with open(ENV_FILE, "r", encoding="utf-8-sig") as f:
            raw = json.load(f)
    except (OSError, ValueError) as ex:
        raise ConfigError(f"cannot read {ENV_FILE}: {ex}") from ex
    for key in ("SM_BASE", "SM_DB", "SM_EVID", "connectionString"):
        if not raw.get(key):
            raise ConfigError(f"{ENV_FILE} lacks '{key}'")

    base = raw["SM_BASE"].rstrip("/")
    m = re.fullmatch(r"http://([^:/]+):(\d+)", base)
    if not m or m.group(1) != ISOLATED_HOST or int(m.group(2)) != ISOLATED_PORT or int(m.group(2)) in FORBIDDEN_PORTS:
        raise ConfigError(f"SM_BASE must be http://{ISOLATED_HOST}:{ISOLATED_PORT}, got {base!r}")

    db = raw["SM_DB"]
    if not is_inside(db, DB_DIR):
        raise ConfigError(f"SM_DB {db!r} is outside {DB_DIR}")
    started_with = _data_source_of(raw["connectionString"])
    if _norm_path(started_with) != _norm_path(db):
        raise ConfigError(
            f"SM_DB {db!r} differs from the connection string the instance was started with ({started_with!r})")

    # Environment overrides may only CONFIRM the recorded values.
    for var, recorded, cmp in (
        ("SM_BASE", base, lambda a, b: a.rstrip("/") == b),
        ("SM_DB", db, lambda a, b: _norm_path(a) == _norm_path(b)),
        ("SM_EVID", raw["SM_EVID"], lambda a, b: _norm_path(a) == _norm_path(b)),
    ):
        override = os.environ.get(var)
        if override and not cmp(override, recorded):
            raise ConfigError(
                f"environment {var}={override!r} differs from what the instance was started with ({recorded!r}); "
                "unset it or restart the instance with run_isolated.ps1")

    raw["SM_BASE"] = base
    cfg = Config(raw, ENV_FILE)
    if require_running and not cfg.running:
        raise ConfigError("the isolated instance is recorded as stopped; start it with run_isolated.ps1")
    _CONFIG = cfg
    return cfg


def listening_pids(port=ISOLATED_PORT):
    """PIDs that LISTEN on 127.0.0.1:<port> according to ``netstat -ano`` (raises if netstat fails)."""
    out = subprocess.run(["netstat", "-ano", "-p", "TCP"], capture_output=True, text=True, timeout=30)
    if out.returncode != 0:
        raise ConfigError(f"netstat failed: {out.stderr.strip()}")
    pids = []
    for line in out.stdout.splitlines():
        parts = line.split()
        # A listening socket has the wildcard foreign address 0.0.0.0:0 (language-independent: the state column
        # is localised on non-English Windows).
        if len(parts) >= 5 and parts[0] == "TCP" and parts[1] == f"{ISOLATED_HOST}:{port}" and parts[2] == "0.0.0.0:0":
            pids.append(int(parts[4]))
    return pids


def verify_instance(cfg=None, timeout=20):
    """Prove the recorded instance is the one answering on :5199. Raises ConfigError otherwise.

    * the PID in sm-notes-env.json is the process LISTENING on 127.0.0.1:5199;
    * ``/Auth/Login`` answers 200.
    """
    cfg = cfg or load_config()
    pids = listening_pids()
    if not pids:
        raise ConfigError(f"nothing is listening on {ISOLATED_HOST}:{ISOLATED_PORT}; run run_isolated.ps1")
    if cfg.pid not in pids:
        raise ConfigError(
            f"{ISOLATED_HOST}:{ISOLATED_PORT} is held by PID(s) {pids}, but sm-notes-env.json records PID {cfg.pid} "
            "- stale environment file or a foreign process; restart with run_isolated.ps1")
    status = http_status(cfg.base + "/Auth/Login", timeout=timeout)
    if status != 200:
        raise ConfigError(f"GET /Auth/Login returned {status}, expected 200")
    return {"pid": cfg.pid, "loginStatus": status}


def http_status(url, timeout=20):
    """GET ``url`` without cookies; return the HTTP status (no redirects followed)."""
    class _NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, *a, **k):
            return None

    opener = urllib.request.build_opener(_NoRedirect)
    try:
        with opener.open(url, timeout=timeout) as r:
            return r.status
    except urllib.error.HTTPError as ex:
        return ex.code


# --------------------------------------------------------------------------------------------------
# Credentials and redaction
# --------------------------------------------------------------------------------------------------
def get_password():
    """The seeded-persona password from SM_TEST_PWD (never read from disk, never printed)."""
    pwd = os.environ.get("SM_TEST_PWD", "")
    if not pwd:
        raise ConfigError(
            "SM_TEST_PWD is not set. The seeded @test personas' password is the TEST_PASSWORD constant in "
            "Data/SeedData/BulkTestUserSeed.cs - export it in your shell, do not commit it.")
    return pwd


def persona_email(name_or_email):
    """``'moladmin_oren'`` -> ``'moladmin.oren@test'``; an e-mail address passes through."""
    if "@" in name_or_email:
        return name_or_email
    try:
        return PERSONAS[name_or_email]
    except KeyError as ex:
        raise ConfigError(f"unknown persona {name_or_email!r}; known: {sorted(PERSONAS)}") from ex


_RE_FORM = re.compile(r"((?:__RequestVerificationToken|[A-Za-z]*[Pp]assword|[Aa]pi[Kk]ey)=)[^&\s]*")
_RE_JSON = re.compile(
    r'("(?:token|overrideToken|__RequestVerificationToken|apiKey|[A-Za-z]*[Pp]assword)"\s*:\s*")[^"]*')
_RE_HEADER = re.compile(r"(?i)((?:apikey|authorization|x-api-key|cookie|set-cookie)\s*[:=]\s*)[^\r\n]*")
# Python reprs (assertion messages, `f"{ex}"`): {'token': 'abc'} / {'password': "it's"} - single-quoted keys, either quote style
_RE_PYREPR = re.compile(
    r"""('(?:token|overrideToken|__RequestVerificationToken|apiKey|[A-Za-z]*[Pp]assword)'\s*:\s*)"""
    r"""(?:'(?:[^'\\]|\\.)*'|"(?:[^"\\]|\\.)*")""")


def _secret_literals():
    lits = []
    pwd = os.environ.get("SM_TEST_PWD")
    if pwd:
        lits.append(pwd)
    if _CONFIG is not None and _CONFIG.hmac_secret:
        lits.append(_CONFIG.hmac_secret)
        lits.append("Qa" + derived_secret("second-tenant-manager", 20) + "9!")
    lits.extend(_EXTRA_SECRETS)
    return [s for s in lits if len(s) >= 4]


_EXTRA_SECRETS = []


def register_secret(value):
    """Add a run-time secret (e.g. a generated API key) to the redaction list; it never reaches a file or log."""
    if value and value not in _EXTRA_SECRETS:
        _EXTRA_SECRETS.append(value)
    return value


def derived_secret(purpose, length=24):
    """A per-run secret derived from the run's HMAC secret (``hmacSecret`` in sm-notes-env.json), so every script of
    the run computes the SAME value without anything being written down: ``HMAC-SHA256(secret, purpose)``, hex.

    Needs a loaded config (the secret changes with every fresh copy; ``-KeepDb`` keeps it)."""
    cfg = load_config(require_running=False)
    if not cfg.hmac_secret:
        raise ConfigError("sm-notes-env.json has no hmacSecret - restart the instance with run_isolated.ps1")
    digest = hmac.new(cfg.hmac_secret.encode("utf-8"), purpose.encode("utf-8"), hashlib.sha256).hexdigest()
    return digest[:length]


def second_tenant_password():
    """Password of the second-tenant manager ``bv2.manager@test``: derived per run, never stored, redacted from evidence.
    Mixed case + digit + symbol so the app's password policy accepts it."""
    return "Qa" + derived_secret("second-tenant-manager", 20) + "9!"


def redact(text):
    """Strip antiforgery tokens, override tokens, password/api-key fields and the known secret literals."""
    if text is None:
        return text
    if not isinstance(text, str):
        text = str(text)
    text = _RE_FORM.sub(lambda m: m.group(1) + "<redacted>", text)
    text = _RE_JSON.sub(lambda m: m.group(1) + "<redacted>", text)
    text = _RE_PYREPR.sub(lambda m: m.group(1) + "'<redacted>'", text)
    text = _RE_HEADER.sub(lambda m: m.group(1) + "<redacted>", text)
    for lit in _secret_literals():
        text = text.replace(lit, "<redacted>")
    return text


def redact_obj(obj):
    """Recursively redact every string inside dicts/lists/tuples."""
    if isinstance(obj, str):
        return redact(obj)
    if isinstance(obj, dict):
        return {k: redact_obj(v) for k, v in obj.items()}
    if isinstance(obj, (list, tuple)):
        return [redact_obj(v) for v in obj]
    return obj


# --------------------------------------------------------------------------------------------------
# Evidence folder
# --------------------------------------------------------------------------------------------------
_RUN_ID = None
_EVID_DIR = None


def run_id():
    """One id per harness run: ``SM_RUN_ID`` (set by run_e2e.py for its tests) or a timestamp."""
    global _RUN_ID
    if _RUN_ID is None:
        _RUN_ID = os.environ.get("SM_RUN_ID") or time.strftime("%Y%m%d-%H%M%S")
    return _RUN_ID


def evid_dir():
    """The evidence folder of this run (created on first use): ``<SM_EVID>/<run id>``."""
    global _EVID_DIR
    if _EVID_DIR is None:
        path = os.path.join(load_config(require_running=False).evid_root, run_id())
        os.makedirs(path, exist_ok=True)
        _EVID_DIR = path
    return _EVID_DIR


def write_json(name, obj):
    """Write ``obj`` (redacted) to ``<evidence>/<name>.json`` and return the path."""
    path = os.path.join(evid_dir(), name if name.endswith(".json") else name + ".json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(redact_obj(obj), f, ensure_ascii=False, indent=1, default=str)
    return path


def scrub_literals(text):
    """Replace the known secret literals (password, HMAC secret, generated keys) in already-serialised text."""
    for lit in _secret_literals():
        text = text.replace(lit, "<redacted>")
    return text


def report(obj):
    """Print ``obj`` as redacted JSON. The structure is redacted field by field (``redact_obj``) BEFORE it is serialised;
    the serialised text only gets the literal-secret scrub, so a form-body redaction cannot eat a JSON closing quote."""
    print(scrub_literals(json.dumps(redact_obj(obj), ensure_ascii=False, indent=1, default=str)))


# --------------------------------------------------------------------------------------------------
# Relative dates (fixed dates go stale; calendars start on Sunday)
# --------------------------------------------------------------------------------------------------
def week_start(day):
    """The Sunday on or before ``day``."""
    return day - datetime.timedelta(days=(day.weekday() + 1) % 7)


def window_shift_weeks():
    """``SM_WINDOW_SHIFT_WEEKS`` (default 0): moves EVERY window of a run that many weeks into the future. It exists to PROVE that the
    baselines do not depend on the run date: a capture with a shift of 3 must compare clean with one without it."""
    raw = os.environ.get("SM_WINDOW_SHIFT_WEEKS", "").strip()
    if not raw:
        return 0
    try:
        weeks = int(raw)
    except ValueError as ex:
        raise ConfigError(f"SM_WINDOW_SHIFT_WEEKS must be a whole number of weeks, got {raw!r}") from ex
    if not 0 <= weeks <= 12:
        raise ConfigError("SM_WINDOW_SHIFT_WEEKS must be between 0 and 12 (the REST/ICS windows must stay inside the feed horizon)")
    return weeks


def future_week_start(min_days_ahead=7, today=None):
    """First Sunday that is at least ``min_days_ahead`` days after today (+ ``SM_WINDOW_SHIFT_WEEKS`` weeks, see above)."""
    today = today or datetime.date.today()
    return week_start(today + datetime.timedelta(days=min_days_ahead + 6 + 7 * window_shift_weeks()))


def iso(day):
    return day.isoformat()


class Window:
    """The relative calendar window one run works in: ``a`` is the first Sunday of three consecutive CLEAN weeks
    (see ``db.first_clean_week``), ``b`` and ``c`` the two after it. ``a.iso(n)`` style access is ``w.d(n)``:
    ``w.d(0)`` = first day of week a, ``w.d(8)`` = Monday of week b, ... Every research date maps to an offset:
    research weeks 11-01 / 11-08 / 11-15 are a / b / c."""

    def __init__(self, start):
        self.start = start
        self.a = start
        self.b = start + datetime.timedelta(days=7)
        self.c = start + datetime.timedelta(days=14)

    def day(self, n):
        return self.start + datetime.timedelta(days=n)

    def d(self, n):
        """ISO string of ``start + n days``."""
        return self.day(n).isoformat()

    def record(self):
        return {"weekStart": self.start.isoformat(), "weeks": [self.a.isoformat(), self.b.isoformat(), self.c.isoformat()],
                "today": datetime.date.today().isoformat()}
