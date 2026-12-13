"""C30 browser proof: the FIRST login after a cold start of the application, under CPU load, never answers "Invalid email format." for a valid address.

Background (``diag-C30-login-cold-start.md``): on a freshly started process the e-mail validator's compiled regex paid its construction and first-use JIT
cost inside a wall-clock match timeout (100 ms) that a CPU / GC stall could exceed; ``IsValidEmail`` swallowed the ``RegexMatchTimeoutException``, returned
false and the login page said "Invalid email format." for a valid address, with no log line.  The fix (C30, always on, no switch): 2 s timeout, one retry, a
timeout is logged WITHOUT the input (EventId 19300, Warning) and is not reported as an invalid address (``ValidateEmail`` -> ``TimedOut`` -> the generic
"Unexpected error. Please try again."), a startup warm-up of every validator regex (EventId 19301, Information: "Input validators warmed: 4 of 4 in N ms";
19302 / 91060 = a warm-up that failed).

What one TRIAL does (the harness' ``run_isolated.ps1`` publishes on every start, so this test starts the ALREADY PUBLISHED apphost itself, the way the script's
step 4 does - same environment, same arguments, same log redirection - and stops it with ``stop_isolated.ps1``):

  1. stop the lane's instance, make a FRESH copy of the frozen snapshot (as every ``run_isolated.ps1`` start does, so the process migrates and seeds like the
     runs that failed), pre-create the browser context;
  2. launch ``ShiftManager.exe`` on the lane's port; with ``--arg load=full`` (default) a pool of busy-loop processes is switched ON at the launch (``load_from=launch``,
     default; ``load_from=seeded`` = when the log says the migration + seeding finished, which is only a fraction of a second before the listener opens) and stays on until
     the login has answered;
  3. poll ``GET /Auth/Login`` until 200 (the time from launch to that 200 is ``readySeconds``), then AT ONCE log ``moladmin.oren@test`` in through the real form
     (the first POST of the process, as in the failing runs);
  4. classify the answer: success (left ``/Auth/Login``) or the alert text of ``.auth-alert__content`` (the harness' own ``ui.login`` looks for another selector and
     can never show the message) matched against the checkout's English / Hebrew strings;
  5. read the instance log: counts of the warm-up line (19301), timeout lines (19300), warm-up failure lines (19302 / 91060) and whether a timeout line carries an
     address.  The raw lines are NEVER written down (a Development instance logs query parameters, an address among them): only counts, order and the N ms of the warm-up.

Roles (``--arg role=``, checked against the build by git ancestry of the C30 commits):
  ``control``  a build BEFORE C30 (``run_isolated.ps1 -Build fd975eb``): the run must REPRODUCE "Invalid email format." for the valid persona at least once and must show no
               warm-up line.  A control that never reproduced in the cold starts it was given ends INCONCLUSIVE (exit 4), not green.
  ``fixed``    a build with C30 (``-Build 0e5a583``): every trial must log in; exactly one warm-up line "4 of 4" before the startup banner in every log; no 19300 / 19302 /
               91060 line; a timeout line (if one ever appears) holds no address; never "Invalid email format." or the generic failure for the valid persona.
Both roles also run (``--arg refusals`` default on) the refusal checks on the last instance: a malformed address is refused with the normal "Invalid email format." and
a syntactically valid unknown address gets the normal wrong-credentials answer.

Arguments (``--arg KEY=VALUE``):  ``role`` (required), ``starts`` (loaded trials, default 10 fixed / 15 control), ``unloaded`` (extra cold starts without load, run FIRST, for the
start-up time comparison, default 3), ``load`` = ``full`` | ``none`` (default ``full``), ``load_procs`` (busy-loop processes, default = logical CPUs), ``load_from`` = ``launch`` | ``seeded`` | ``ready`` (``ready`` = the application starts unloaded, the load begins when the listener answers), ``pin_cores`` (needs ``load_from=ready``:
the application and the busy-loop pool are squeezed onto the last N logical CPUs for the first login, ``load_procs`` defaults to 8 per pinned CPU, ``settle`` seconds before the request, default 1.5; ``load_prio=above`` raises the pool to ABOVE_NORMAL, allowed only together with pin_cores), ``until_failures`` (stop the loaded
trials once this many first-login failures were seen, default 0 = run all), ``refusals`` = 0|1.

Evidence ``test_c30_login_cold_start_evidence.json``: build, role, harness HEAD, sha256 of this file, the load recipe, every busy-loop PID started / stopped, the trial table, the
refusal checks, whether the other lane was listening before / after every trial.  No password, token or log line is stored.

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane 1 --only "c30*" --arg role=fixed``.  Needs ``SM_TEST_PWD``.
"""
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import time
import urllib.error
import xml.etree.ElementTree as ET

import common
import db
import ui
from common import ConfigError, Inconclusive

TAGS = ("c30", "login", "cold-start", "security")
DEFAULT = False

BROWSER_TIMEOUT_MS = 900000                # a squeezed application answers its first request in minutes, not seconds: the browser must outwait it
PERSONA = "moladmin_oren"                  # the user whose first login failed in the diagnosed runs
FIRST_C30_COMMIT = "d31432b"               # C30 GREEN (timeout + retry + warm-up): an ancestor of the build = the build has C30's validator
LAST_C30_COMMIT = "1dce006"                # C30 review GREEN (the last C30 commit): an ancestor of the build = the build has ALL of C30

RE_WARM = re.compile(r"Input validators warmed: (\d+) of (\d+) in (\d+) ms")
RE_TIMEOUT = re.compile(r"Input validator \w+: regex match timed out after (\d+) ms \(timeout (\d+) ms\), attempt (\d+) of (\d+)")
RE_WARM_FAIL = re.compile(r"Input validator \w+ could not be warmed up|Input validator warm-up failed")
RE_SEEDED = re.compile(r"Database migration \+ seeding completed in (\d+)ms")
RE_STARTED = re.compile(r"ShiftManager started\.")

SPIN_SOURCE = ("import os, sys, time\n"
               "flag, end = sys.argv[1], time.time() + 4 * 3600\n"
               "if len(sys.argv) > 2 and int(sys.argv[2], 16):\n"
               "    import ctypes\n"
               "    k32 = ctypes.windll.kernel32\n"
               "    k32.SetProcessAffinityMask(ctypes.c_void_p(-1), ctypes.c_size_t(int(sys.argv[2], 16)))\n"
               "if len(sys.argv) > 3 and sys.argv[3] == 'above':\n"
               "    import ctypes\n"
               "    ctypes.windll.kernel32.SetPriorityClass(ctypes.c_void_p(-1), 0x8000)\n"
               "while time.time() < end:\n"
               "    if os.path.exists(flag):\n"
               "        t = time.perf_counter() + 0.05\n"
               "        while time.perf_counter() < t:\n"
               "            pass\n"
               "    else:\n"
               "        time.sleep(0.02)\n")


# ---------------------------------------------------------------------------------------------------------------------
# pure helpers (self-tested by ``python test_c30_login_cold_start.py --selftest``)
# ---------------------------------------------------------------------------------------------------------------------
def parse_log(text, email=None):
    """Counts of the C30 log lines in an instance log.  NEVER returns a raw line: only counts, the order of the lines and the numbers inside the warm-up line.

    ``timeoutLineHasAddress`` / ``anyTimeoutLineHasAt``: whether a 19300 line holds ``email`` (case-insensitive) or any ``@`` - the fix's contract is that it holds neither."""
    warm, timeouts, fails = [], [], 0
    seeded_at = started_at = warm_at = None
    timeout_with_address = timeout_with_at = 0
    for n, line in enumerate(text.splitlines()):
        m = RE_WARM.search(line)
        if m:
            warm.append({"warmed": int(m.group(1)), "total": int(m.group(2)), "ms": int(m.group(3))})
            warm_at = n if warm_at is None else warm_at
            continue
        m = RE_TIMEOUT.search(line)
        if m:
            timeouts.append({"elapsedMs": int(m.group(1)), "timeoutMs": int(m.group(2)), "attempt": int(m.group(3)), "of": int(m.group(4))})
            if email and email.lower() in line.lower():
                timeout_with_address += 1
            if "@" in line:
                timeout_with_at += 1
            continue
        if RE_WARM_FAIL.search(line):
            fails += 1
            continue
        if seeded_at is None and RE_SEEDED.search(line):
            seeded_at = n
        elif started_at is None and RE_STARTED.search(line):
            started_at = n
    return {"warmupLines": len(warm), "warmup": warm, "timeoutLines": len(timeouts), "timeouts": timeouts, "warmupFailureLines": fails,
            "timeoutLineHasAddress": timeout_with_address, "anyTimeoutLineHasAt": timeout_with_at,
            "seededBeforeStartedBanner": seeded_at is not None and started_at is not None and seeded_at < started_at,
            "warmupBeforeStartedBanner": warm_at is not None and started_at is not None and warm_at < started_at,
            "startedBanner": started_at is not None}


def read_strings():
    """The login page's messages from the CHECKOUT's resx files (English and Hebrew): key -> {text, ...}."""
    out = {}
    for name in ("SharedResources.resx", "SharedResources.he-IL.resx"):
        root = ET.parse(os.path.join(common.WORKTREE_DIR, "Resources", name)).getroot()
        values = {d.get("name"): " ".join((d.findtext("value") or "").split()) for d in root.findall("data")}
        for key in ("Error_InvalidEmailFormat", "Error_UnexpectedError", "Error_Login_InvalidCredentials", "Error_Login_FieldsRequired", "Error_Login_RateLimitExceeded"):
            if key not in values:
                raise ConfigError(f"{name} holds no '{key}'")
            out.setdefault(key, set()).add(values[key])
    return out


def classify_alert(text, strings):
    """Which of the known login messages ``text`` is (``None`` / empty = no alert)."""
    t = " ".join((text or "").split())
    if not t:
        return "none"
    for key, label in (("Error_InvalidEmailFormat", "invalid_email_format"), ("Error_UnexpectedError", "unexpected_error"),
                       ("Error_Login_InvalidCredentials", "invalid_credentials"), ("Error_Login_FieldsRequired", "fields_required"),
                       ("Error_Login_RateLimitExceeded", "rate_limited")):
        if t in strings[key]:
            return label
    return "other"


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 16), b""):
            h.update(chunk)
    return h.hexdigest()


def build_has_c30(sha):
    """(has the validator fix, has all of C30) by git ancestry in the harness checkout (the worktree holds every commit)."""
    def anc(c):
        r = subprocess.run(["git", "-C", common.WORKTREE_DIR, "merge-base", "--is-ancestor", c, sha], capture_output=True, text=True, timeout=60)
        if r.returncode not in (0, 1):
            raise ConfigError(f"git merge-base --is-ancestor {c} {sha[:7]} failed: {r.stderr.strip()[:200]}")
        return r.returncode == 0
    return anc(FIRST_C30_COMMIT), anc(LAST_C30_COMMIT)


def selftest():
    sample = ("[10:00:01 INF] [] Program: Database migration + seeding completed in 1234ms\n"
              "[10:00:02 INF] [] ShiftManager.Services.ValidationService: Input validators warmed: 4 of 4 in 12 ms\n"
              "[10:00:02 INF] [] Program: ShiftManager started. Version=1.0.0.0, Environment=Development\n"
              "[10:00:09 WRN] [] ShiftManager.Services.ValidationService: Input validator Email: regex match timed out after 2003 ms (timeout 2000 ms), attempt 1 of 2\n"
              "[10:00:09 DBG] [] EF: @__email_0='moladmin.oren@test'\n")
    p = parse_log(sample, "moladmin.oren@test")
    assert p["warmupLines"] == 1 and p["warmup"][0] == {"warmed": 4, "total": 4, "ms": 12}, p
    assert p["timeoutLines"] == 1 and p["timeoutLineHasAddress"] == 0 and p["anyTimeoutLineHasAt"] == 0, p
    assert p["warmupBeforeStartedBanner"] and p["seededBeforeStartedBanner"] and p["warmupFailureLines"] == 0, p
    bad = parse_log(sample.replace("attempt 1 of 2", "attempt 1 of 2 for moladmin.oren@test"), "moladmin.oren@test")
    assert bad["timeoutLineHasAddress"] == 1 and bad["anyTimeoutLineHasAt"] == 1, bad
    none = parse_log("[10:00:01 INF] [] Program: ShiftManager started.\n", None)
    assert none["warmupLines"] == 0 and not none["warmupBeforeStartedBanner"] and none["startedBanner"], none
    s = {"Error_InvalidEmailFormat": {"Invalid email format."}, "Error_UnexpectedError": {"Unexpected error. Please try again."},
         "Error_Login_InvalidCredentials": {"Invalid credentials."}, "Error_Login_FieldsRequired": {"Email and password are required."},
         "Error_Login_RateLimitExceeded": {"Too many attempts."}}
    assert classify_alert("  Invalid   email format. ", s) == "invalid_email_format" and classify_alert("", s) == "none" and classify_alert("x", s) == "other"
    assert classify_alert("Unexpected error. Please try again.", s) == "unexpected_error"
    print("selftest ok")


# ---------------------------------------------------------------------------------------------------------------------
# the instance: stop / fresh copy / start (what run_isolated.ps1 does in its steps 3-5, without the publish)
# ---------------------------------------------------------------------------------------------------------------------
class StartFailed(Exception):
    pass


def powershell_file(script, *args, timeout=300):
    return subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", os.path.join(common.HARNESS_DIR, script), *args],
                          capture_output=True, text=True, timeout=timeout)


def stop_instance():
    """``stop_isolated.ps1 -Lane N -Quiet``: stops only the listener of THIS lane's port, after the executable / folder check; anything else = exit != 0 = abort."""
    r = powershell_file("stop_isolated.ps1", "-Lane", str(common.LANE), "-Quiet")
    if r.returncode != 0:
        raise ConfigError(f"stop_isolated.ps1 -Lane {common.LANE} exited {r.returncode}: {(r.stdout or r.stderr).strip()[:300]}")
    if common.listening_pids():
        raise ConfigError(f"port {common.ISOLATED_PORT} is still listening after stop_isolated.ps1")


def fresh_db_copy(cfg):
    """A fresh copy of the frozen snapshot over the lane's DB file (the online-backup API), like ``run_isolated.ps1`` step 3 without -KeepDb."""
    with open(common.SNAPSHOT_JSON, encoding="utf-8-sig") as f:
        rec = json.load(f)
    src = os.path.join(common.TEMP_DIR, "sm-notes-src", rec["snapshotFile"])
    if sha256_file(src) != rec["sha256"]:
        raise ConfigError("the frozen snapshot does not match baseline/source_snapshot.json - refusing to run on a drifted snapshot")
    for path in (cfg.db, cfg.db + "-wal", cfg.db + "-shm"):
        if os.path.exists(path):
            os.remove(path)              # a locked file raises: never worked around
    return db.backup_db(src, cfg.db)


def start_env(cfg):
    drop = {"ASPNETCORE_URLS", "DOTNET_ENVIRONMENT", "URLS", "SM_TEST_PWD"}
    env = {k: v for k, v in os.environ.items() if k.upper() not in drop and not k.upper().startswith("SM_")}
    env.update({"ASPNETCORE_ENVIRONMENT": cfg.environment or "Development", "ConnectionStrings__Default": cfg.connection_string,
                "Backup__Directory": cfg.raw["backupDirectory"], "ApiKeyHmacSecret": cfg.hmac_secret, "EnableHttpsRedirection": "false", "Email__Enabled": "false"})
    return env


def launch_app(cfg, out_log, err_log):
    """``cmd.exe /S /C ""<publish>\\ShiftManager.exe" --urls <base> > out 2> err < NUL"`` with the start-up environment of ``run_isolated.ps1``; no window, no inherited pipes."""
    pub = os.path.normpath(cfg.raw["publishDir"])
    if not common.is_inside(pub, common.TEMP_DIR) or not os.path.basename(pub).startswith("sm-notes-pub"):
        raise ConfigError(f"publishDir {pub!r} is not a publish folder of the harness")
    exe = os.path.join(pub, "ShiftManager.exe")
    if not os.path.isfile(exe):
        raise ConfigError(f"{exe} does not exist - publish the build first (run_isolated.ps1 -Lane {common.LANE} -Build <sha>)")
    comspec = os.environ.get("ComSpec") or r"C:\Windows\System32\cmd.exe"
    cmdline = f'"{comspec}" /S /C ""{exe}" --urls {cfg.base} > "{out_log}" 2> "{err_log}" < NUL"'
    proc = subprocess.Popen(cmdline, cwd=pub, env=start_env(cfg), stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                            creationflags=subprocess.CREATE_NO_WINDOW, close_fds=True)
    return proc, exe


def kill_started_tree(proc):
    """The abort path: only the cmd.exe WE started and its children, by PID."""
    subprocess.run(["taskkill", "/PID", str(proc.pid), "/T", "/F"], capture_output=True, text=True, timeout=60)


def listener_identity(cmd_pid, exe):
    pids = common.listening_pids()
    out = {"listeners": pids, "ours": False}
    if len(pids) != 1:
        return out
    r = subprocess.run(["powershell.exe", "-NoProfile", "-Command",
                        f"$p = Get-CimInstance Win32_Process -Filter 'ProcessId={int(pids[0])}'; \"$($p.ParentProcessId)|$($p.ExecutablePath)\""],
                       capture_output=True, text=True, timeout=60)
    parent, _, path = r.stdout.strip().partition("|")
    out.update({"pid": pids[0], "parentIsOurCmd": parent == str(cmd_pid), "exeIsPublished": os.path.normcase(path) == os.path.normcase(exe)})
    out["ours"] = out["parentIsOurCmd"] and out["exeIsPublished"]
    return out


def update_env_file(cfg, pid, ready_seconds, out_log, err_log):
    """Keep the lane's env file true after a start of ours (``verify_instance`` compares its PID with the listener): same keys the script writes, nothing else changed."""
    with open(cfg.env_file, encoding="utf-8-sig") as f:
        raw = json.load(f)
    raw.update({"pid": pid, "running": True, "startedAt": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()), "startupSeconds": round(ready_seconds, 1),
                "logOut": out_log, "logErr": err_log, "keepDb": False})
    raw.pop("stoppedAt", None)
    tmp = cfg.env_file + ".tmp"
    with open(tmp, "w", encoding="utf-8", newline="\n") as f:
        json.dump(raw, f, indent=2)
        f.write("\n")
    os.replace(tmp, cfg.env_file)


def raise_own_priority():
    """The driver (this process) runs at ABOVE_NORMAL while the busy-loop pool is on, so its readiness polling is not starved; the application, the browser and the pool stay at
    normal priority.  Best effort, recorded in the evidence.  Windows only."""
    try:
        import ctypes
        k32 = ctypes.windll.kernel32
        h = k32.GetCurrentProcess()
        return bool(k32.SetPriorityClass(h, 0x00008000))      # ABOVE_NORMAL_PRIORITY_CLASS
    except Exception:  # noqa: BLE001 - recorded as False
        return False


def cpu_masks(n_pinned):
    """(full mask, mask of the LAST ``n_pinned`` logical CPUs) - the cores the pinned regime squeezes the application and the busy-loop pool onto."""
    n = os.cpu_count() or 8
    full = (1 << n) - 1
    return full, (((1 << n_pinned) - 1) << (n - n_pinned)) if n_pinned else 0


def set_affinity(pid, mask):
    """SetProcessAffinityMask on a process of ours (PROCESS_SET_INFORMATION | PROCESS_QUERY_INFORMATION); False when it did not take."""
    try:
        import ctypes
        k32 = ctypes.windll.kernel32
        h = k32.OpenProcess(0x0200 | 0x0400, False, int(pid))
        if not h:
            return False
        try:
            return bool(k32.SetProcessAffinityMask(h, ctypes.c_size_t(mask)))
        finally:
            k32.CloseHandle(h)
    except Exception:  # noqa: BLE001 - recorded as False
        return False


class Load:
    """A pool of busy-loop processes (python, started and stopped by PID by this test) switched on and off through a flag file: ON = every process spins in 50 ms slices at
    normal priority; OFF = they sleep.  The pool lives for the whole run (its PIDs are recorded) and is terminated in ``close``."""

    def __init__(self, n, scratch, mask=0, prio="normal"):
        self.flag = os.path.join(scratch, "c30-load.flag")
        self.procs, self.started, self.stopped = [], [], []
        if os.path.exists(self.flag):
            os.remove(self.flag)
        for _ in range(n):
            p = subprocess.Popen([sys.executable, "-c", SPIN_SOURCE, self.flag, format(mask, "x"), prio], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                 creationflags=subprocess.CREATE_NO_WINDOW)
            self.procs.append(p)
            self.started.append(p.pid)

    def on(self):
        with open(self.flag, "w") as f:
            f.write("1")

    def off(self):
        if os.path.exists(self.flag):
            os.remove(self.flag)

    def close(self):
        self.off()
        for p in self.procs:
            try:
                p.terminate()
            except OSError:
                pass
        for p in self.procs:
            try:
                p.wait(timeout=30)
            except subprocess.TimeoutExpired:
                subprocess.run(["taskkill", "/PID", str(p.pid), "/F"], capture_output=True, text=True, timeout=60)
                p.wait(timeout=30)
            self.stopped.append(p.pid)
        self.procs = []


# ---------------------------------------------------------------------------------------------------------------------
# one login through the real form
# ---------------------------------------------------------------------------------------------------------------------
def submit_login(page, base, email, password, strings, timeout_ms):
    """GET the form, fill, submit natively (the form has a JS submit interceptor; ``ui.login`` does the same), read the answer.  -> (outcome, seconds); never raises for an app answer."""
    t0 = time.monotonic()
    page.goto(base + "/Auth/Login", wait_until="domcontentloaded", timeout=timeout_ms)
    page.fill('input[name="Email"]', email, timeout=timeout_ms)
    page.fill('input[name="Password"]', password, timeout=timeout_ms)
    with page.expect_navigation(wait_until="domcontentloaded", timeout=timeout_ms):
        page.evaluate("() => document.querySelector('form.auth-form').submit()")
    path = ui.path_of(page.url)
    if "/Auth/Login" not in path:
        return {"result": "success", "landedOn": path}, time.monotonic() - t0
    text = page.evaluate("() => { const e = document.querySelector('.auth-alert--error .auth-alert__content, .auth-alert__content'); return e ? e.textContent.trim() : ''; }")
    kind = classify_alert(text, strings)
    out = {"result": "refused", "alert": kind}
    if kind == "other":
        out["alertText"] = common.redact(text)[:120]
    return out, time.monotonic() - t0


def trial(ctx, cfg, index, label, loaded, load, load_from, strings, persona_email, password, ready_timeout, pin_mask=0, settle=1.5):
    """One cold start + first login.  -> the trial record (no raw log line, no secret)."""
    rec = {"index": index, "kind": label, "loaded": loaded, "otherLaneListeningAtStart": sorted(common.other_lane_listeners())}
    out_log, err_log = os.path.join(common.SPEC.log_dir, "instance.out.log"), os.path.join(common.SPEC.log_dir, "instance.err.log")
    stop_instance()
    copy = fresh_db_copy(cfg)
    rec["dbCopySha256"] = copy["sha256"][:16]
    os.makedirs(os.path.dirname(out_log), exist_ok=True)
    for p in (out_log, err_log):
        if os.path.exists(p):
            os.remove(p)
    context = ctx.new_context()
    context.set_default_timeout(BROWSER_TIMEOUT_MS)
    page = context.new_page()                      # created BEFORE the process starts: the first request is not delayed by the browser
    backups = cfg.raw["backupDirectory"]
    before_backups = set(os.listdir(backups)) if os.path.isdir(backups) else set()
    proc, exe = launch_app(cfg, out_log, err_log)
    t0 = time.monotonic()
    seeded_seen, offset, ready, load_on_at = False, 0, None, None
    if loaded and load_from == "launch":
        load.on()
        load_on_at = 0.0
    try:
        deadline = t0 + ready_timeout
        while ready is None:
            if time.monotonic() > deadline:
                raise StartFailed(f"no 200 from {cfg.base}/Auth/Login within {ready_timeout} s")
            if proc.poll() is not None:
                raise StartFailed(f"the process we started exited with code {proc.returncode} before the login page answered")
            if not seeded_seen and os.path.exists(out_log):
                with open(out_log, "rb") as f:
                    f.seek(offset)
                    chunk = f.read()
                offset += len(chunk)
                if RE_SEEDED.search(chunk.decode("utf-8", "replace")):
                    seeded_seen = True
                    rec["seededSeenAtSeconds"] = round(time.monotonic() - t0, 2)
                    if loaded and load_on_at is None and load_from == "seeded":
                        load.on()
                        load_on_at = time.monotonic() - t0
            try:
                if common.http_status(cfg.base + "/Auth/Login", timeout=5) == 200:
                    ready = time.monotonic() - t0
                    break
            except (urllib.error.URLError, OSError):
                pass
            time.sleep(0.2)
        if loaded and load_on_at is None:
            # load_from=ready: the application started unloaded; the load (and, with pin_cores, the squeeze onto a few CPUs) begins when the listener answers, so the FIRST request
            # of the process - the login - is the one that meets it
            if pin_mask:
                ident0 = listener_identity(proc.pid, exe)
                if not ident0["ours"]:
                    raise ConfigError(f"the process answering on port {common.ISOLATED_PORT} is not the one this test started: {ident0}")
                pinned_pid = ident0["pid"]
                rec["pinned"] = {"pid": pinned_pid, "mask": hex(pin_mask), "ok": set_affinity(pinned_pid, pin_mask)}
            load.on()
            load_on_at = time.monotonic() - t0
            time.sleep(settle)
        rec["readySeconds"] = round(ready, 2)
        rec["loadOnAtSeconds"] = None if load_on_at is None else round(load_on_at, 2)
        try:
            outcome, secs = submit_login(page, cfg.base, persona_email, password, strings, BROWSER_TIMEOUT_MS)
            rec["firstLogin"] = outcome
            rec["firstLoginSeconds"] = round(secs, 2)
        except Exception as ex:  # noqa: BLE001 - recorded: a browser-side failure is not an app answer
            rec["firstLogin"] = {"result": "harness-error", "error": common.redact(f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}")}
    except StartFailed as ex:
        rec["startFailed"] = str(ex)
        kill_started_tree(proc)
    finally:
        if loaded:
            load.off()
        if rec.get("pinned"):
            rec["pinned"]["restored"] = set_affinity(rec["pinned"]["pid"], cpu_masks(0)[0])
        ctx.close_context(context, f"c30 trial {index}")
    if "startFailed" not in rec:
        ident = listener_identity(proc.pid, exe)
        rec["listener"] = {k: v for k, v in ident.items() if k != "listeners"}
        if not ident["ours"]:
            raise ConfigError(f"the process answering on port {common.ISOLATED_PORT} is not the one this test started: {ident}")
        update_env_file(cfg, ident["pid"], ready, out_log, err_log)
        time.sleep(1.0)                                      # let the log writer flush the last request's lines
        with open(out_log, "rb") as f:
            text = f.read().decode("utf-8", "replace")
        rec["log"] = parse_log(text, persona_email)
        rec["logBytes"] = len(text)
    rec["otherLaneListeningAtEnd"] = sorted(common.other_lane_listeners())
    if os.path.isdir(backups):                               # the pre-migration backups this start made (7 MB each) are ours: removed by exact name
        for name in set(os.listdir(backups)) - before_backups:
            if name.startswith("app.db.pre-migration-"):
                os.remove(os.path.join(backups, name))
    return rec


def refusal_checks(ctx, cfg, strings):
    """On the running (last) instance: a malformed address is refused with the normal message, a valid-syntax unknown address with the normal wrong-credentials answer."""
    out = {}
    for name, email, want in (("malformed", "not-an-email", "invalid_email_format"), ("malformedNoDomain", "qa.c30@", "invalid_email_format"),
                              ("unknownValidSyntax", "qa.c30.nobody@test", "invalid_credentials")):
        context = ctx.new_context()
        try:
            page = context.new_page()
            outcome, _ = submit_login(page, cfg.base, email, "qa-c30-not-a-password", strings, 60000)
            out[name] = {"expected": want, "got": outcome.get("alert", outcome["result"]), "ok": outcome.get("alert") == want}
        finally:
            ctx.close_context(context, f"c30 refusal {name}")
    return out


# ---------------------------------------------------------------------------------------------------------------------
def run(ctx):
    role = ctx.args.get("role")
    if role not in ("control", "fixed"):
        raise ConfigError("--arg role=control|fixed is required")
    cfg = ctx.cfg
    sha = cfg.build_sha or ""
    has_validator, has_all = build_has_c30(sha)
    if role == "control" and has_validator:
        raise ConfigError(f"role=control needs a build BEFORE C30; {sha[:7]} contains {FIRST_C30_COMMIT} (run_isolated.ps1 -Lane {common.LANE} -Build fd975eb)")
    if role == "fixed" and not has_all:
        raise ConfigError(f"role=fixed needs a build with all of C30 ({LAST_C30_COMMIT}); {sha[:7]} lacks it (run_isolated.ps1 -Lane {common.LANE} -Build 0e5a583)")
    load_mode = ctx.args.get("load", "full")
    if load_mode not in ("full", "none"):
        raise ConfigError("--arg load=full|none")
    starts = int(ctx.args.get("starts", 10 if role == "fixed" else 15))
    unloaded = int(ctx.args.get("unloaded", 3))
    until_failures = int(ctx.args.get("until_failures", 0))
    pin_cores = int(ctx.args.get("pin_cores", 0))
    n_procs = int(ctx.args.get("load_procs", (pin_cores * 8) if pin_cores else (os.cpu_count() or 8)))
    load_from = ctx.args.get("load_from", "launch")
    if load_from not in ("launch", "seeded", "ready"):
        raise ConfigError("--arg load_from=launch|seeded|ready")
    settle = float(ctx.args.get("settle", 1.5))
    if pin_cores and load_from != "ready":
        raise ConfigError("--arg pin_cores needs load_from=ready (the squeeze starts when the listener answers)")
    full_mask, pin_mask = cpu_masks(pin_cores)
    load_prio = ctx.args.get("load_prio", "normal")
    if load_prio not in ("normal", "above") or (load_prio == "above" and not pin_cores):
        raise ConfigError("--arg load_prio=normal|above (above needs pin_cores: an above-normal pool is only ever confined to a few CPUs, never machine-wide)")
    refusals_on = ctx.args.get("refusals", "1") != "0"
    ready_timeout = int(ctx.args.get("ready_timeout", 900))
    password = common.get_password()
    email = common.persona_email(PERSONA)
    strings = read_strings()

    other_lane_start = sorted(common.other_lane_listeners())
    evidence = {"role": role, "build": sha, "buildShort": sha[:7], "environment": cfg.environment, "lane": common.LANE,
                "buildHasValidatorFix": has_validator, "buildHasAllOfC30": has_all,
                "testFile": os.path.basename(__file__), "testSha256": sha256_file(os.path.abspath(__file__)),
                "harnessHead": subprocess.run(["git", "-C", common.WORKTREE_DIR, "rev-parse", "HEAD"], capture_output=True, text=True, timeout=60).stdout.strip(),
                "params": {"starts": starts, "unloaded": unloaded, "load": load_mode, "loadProcs": n_procs, "loadFrom": load_from, "untilFailures": until_failures, "readyTimeoutSec": ready_timeout,
                           "pinCores": pin_cores, "pinMask": hex(pin_mask), "settleSec": settle, "loadPriority": load_prio},
                "loadRecipe": f"{n_procs} python busy-loop processes (50 ms spin slices, {load_prio} priority"
                              f"{', pinned with the application to the last ' + str(pin_cores) + ' logical CPU(s)' if pin_cores else ''}), flag-file switched ON "
                              f"{'at the launch of the application' if load_from == 'launch' else ('when the log shows the migration + seeding finished' if load_from == 'seeded' else 'when the listener answers (the application started unloaded)')}"
                              f"{' and held for ' + str(settle) + ' s before the first request' if load_from == 'ready' else ''} and OFF as soon as the first "
                              f"login has answered; the logical CPU count is {os.cpu_count()}",
                "cpuCount": os.cpu_count(), "otherLaneListeningAtRunStart": other_lane_start, "trials": [], "problems": []}
    problems = evidence["problems"]
    scratch = os.path.join(common.TEMP_DIR, "proofsb")
    os.makedirs(scratch, exist_ok=True)
    load = Load(n_procs, scratch, pin_mask, load_prio) if load_mode == "full" and starts > 0 else None
    evidence["driverPriorityRaisedToAboveNormal"] = raise_own_priority() if load is not None else False
    if load is not None and pin_mask:
        evidence["driverAffinityOffThePinnedCpus"] = set_affinity(os.getpid(), full_mask & ~pin_mask)       # this process (and so the driver's polling) stays off the squeezed CPUs
    if load is not None:
        evidence["loadPidsStarted"] = list(load.started)
    plan = [("unloaded", False)] * unloaded + [("loaded" if load_mode == "full" else "unloaded-plain", load_mode == "full")] * starts
    failures = 0
    try:
        for i, (label, loaded) in enumerate(plan, start=1):
            rec = trial(ctx, cfg, i, label, loaded, load, load_from, strings, email, password, ready_timeout, pin_mask if loaded else 0, settle)
            evidence["trials"].append(rec)
            fl = rec.get("firstLogin") or {}
            bad = fl.get("result") != "success"
            if label != "unloaded" and bad:
                failures += 1
            print(f"c30 trial {i}/{len(plan)} {label}: ready {rec.get('readySeconds')} s, first login {fl.get('result')}/{fl.get('alert', '-')}, "
                  f"warm-up lines {(rec.get('log') or {}).get('warmupLines')}, timeout lines {(rec.get('log') or {}).get('timeoutLines')}")
            common.write_json(f"{ctx.current}_evidence_partial", evidence)
            if until_failures and failures >= until_failures and label != "unloaded":
                evidence["stoppedEarly"] = f"{failures} first-login failure(s) after {i} trial(s)"
                break
        if refusals_on:
            evidence["refusals"] = refusal_checks(ctx, cfg, strings)
    finally:
        if load is not None:
            load.close()
            evidence["loadPidsStopped"] = list(load.stopped)
            if pin_mask:
                evidence["driverAffinityRestored"] = set_affinity(os.getpid(), full_mask)
        evidence["otherLaneListeningAtRunEnd"] = sorted(common.other_lane_listeners())
        common.load_config(reload=True)

    # ---- verdict ------------------------------------------------------------------------------------------------------------
    trials = evidence["trials"]
    counted = [t for t in trials if t["kind"] != "unloaded"]
    first_ok = lambda t: (t.get("firstLogin") or {}).get("result") == "success"
    invalid_email = [t["index"] for t in trials if (t.get("firstLogin") or {}).get("alert") == "invalid_email_format"]
    unexpected = [t["index"] for t in trials if (t.get("firstLogin") or {}).get("alert") == "unexpected_error"]
    harness_errors = [t["index"] for t in trials if (t.get("firstLogin") or {}).get("result") == "harness-error" or "startFailed" in t]
    evidence["summary"] = {"trials": len(trials), "loadedTrials": len(counted), "firstLoginSuccess": sum(1 for t in trials if first_ok(t)),
                           "invalidEmailFormat": invalid_email, "unexpectedError": unexpected, "harnessErrorsOrStartFailures": harness_errors,
                           "readySecondsUnloaded": [t.get("readySeconds") for t in trials if t["kind"] == "unloaded"],
                           "readySecondsLoaded": [t.get("readySeconds") for t in counted]}
    if harness_errors:
        msg = f"trial(s) {harness_errors} did not reach an app answer (start failure or a browser-side error): not counted as an app verdict"
        if role == "fixed":
            problems.append(msg)                   # a fixed build that is not proven to answer in every trial is not green
        else:
            evidence.setdefault("notes", []).append(msg)     # the control needs reproductions, not a complete set of answers
    for t in trials:
        lg = t.get("log") or {}
        if role == "fixed":
            if not first_ok(t):
                problems.append(f"trial {t['index']} ({t['kind']}): the first login of the valid persona did not succeed: {t.get('firstLogin')}")
            if lg and (lg["warmupLines"] != 1 or [(w["warmed"], w["total"]) for w in lg["warmup"]] != [(4, 4)]):
                problems.append(f"trial {t['index']}: warm-up lines {lg['warmupLines']} {lg['warmup']}, expected exactly one 'warmed: 4 of 4'")
            if lg and not lg["warmupBeforeStartedBanner"]:
                problems.append(f"trial {t['index']}: the warm-up line is not before the 'ShiftManager started' banner")
            if lg and (lg["timeoutLines"] or lg["warmupFailureLines"]):
                problems.append(f"trial {t['index']}: {lg['timeoutLines']} timeout line(s) {lg['timeouts']}, {lg['warmupFailureLines']} warm-up failure line(s)")
        if lg and (lg["timeoutLineHasAddress"] or lg["anyTimeoutLineHasAt"]):
            problems.append(f"trial {t['index']}: a timeout log line carries an address / '@' (the input must never be logged)")
        if role == "control" and lg and lg["warmupLines"]:
            problems.append(f"trial {t['index']}: the control build logged a warm-up line - it is not a pre-C30 build")
    if evidence.get("refusals"):
        for name, r in evidence["refusals"].items():
            if not r["ok"]:
                problems.append(f"refusal check {name}: expected {r['expected']}, the page answered {r['got']}")
    elif refusals_on:
        problems.append("the refusal checks did not run")
    reproduced = bool(invalid_email)
    evidence["reproducedOnControl"] = reproduced if role == "control" else None
    other = evidence["otherLaneListeningAtRunStart"] or evidence["otherLaneListeningAtRunEnd"]
    evidence["otherLaneListeningDuringRun"] = bool(other or any(t["otherLaneListeningAtStart"] or t["otherLaneListeningAtEnd"] for t in trials))
    common.write_json(f"{ctx.current}_evidence", evidence)
    sha7 = sha[:7]
    if role == "fixed" or reproduced or problems:
        assert not problems, f"{len(problems)} problem(s) on build {sha7}:\n  - " + "\n  - ".join(problems[:40])
    if role == "control" and not reproduced:
        raise Inconclusive(f"the control build {sha7} did not reproduce 'Invalid email format.' in {len(counted)} loaded cold start(s) (and {len(trials) - len(counted)} unloaded)",
                           evidence["summary"])
    return {"build": sha7, "role": role, "trials": len(trials), "loadedTrials": len(counted), "invalidEmailFormat": invalid_email, "unexpectedError": unexpected,
            "readySecondsUnloaded": evidence["summary"]["readySecondsUnloaded"], "readySecondsLoaded": evidence["summary"]["readySecondsLoaded"]}


if __name__ == "__main__":
    if "--selftest" in sys.argv:
        selftest()
