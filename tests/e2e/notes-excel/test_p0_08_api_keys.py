"""P0-08 (RD-05, DEF-APIKEY): API keys are stored as a hash only and are revealed once, to their owner.

Always-on fix, so this test has no switch: it must be GREEN on the build with P0-08 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each, a FRESH DB copy before each build's run - the test refuses a copy that already holds
its fixtures).  It runs on the ISOLATED instance and its database only.  Port of ``docs/notes-excel/evidence/round2/scripts/
bv25_rest_chore.py`` (request -> approve -> REST chore write), extended with the reveal flow.

Names, checked in source before this test was written
 * Page ``/My/ApiKeys`` (``Pages/My/ApiKeys.cshtml(.cs)``).  Handlers (all POST, antiforgery): ``Request`` (name, description,
   scopes[]), ``Approve`` (requestId, approvedScopes, rateLimitPerMinute, expiresInDays, reviewNotes; admin only), ``Reveal``
   (keyId; owner only), ``Refresh`` (= regenerate, keyId; owner), ``RevokeAdmin`` (keyId, reason; admin).  Every handler answers
   with a 302 to ``/My/ApiKeys``; the message travels in TempData and ``_Layout`` renders it as ``<body data-toast-error=...>``
   and a blocking ``#js-feedback-modal`` (``modal--feedback-<kind>``, ``[data-action="ok"]``).
 * The one-time key: ``#copyApiKeyBtn[data-api-key]`` (rendered only while TempData ``GeneratedApiKey`` is set, i.e. on the
   response that follows a successful Reveal; that response carries ``Cache-Control: no-store``).  The Reveal control of an
   unrevealed key is ``button[data-reveal-key-id]`` in a ``form[action$="handler=Reveal"]`` (partial ``_ApiKeyRevealState``); a
   revealed key shows the mask ``sk_`` + 8 bullets (U+2022); an unrevealed key whose ``ExpiresAt`` is past shows
   ``ApiKey_Error_RevealExpired`` and no form.
 * Key shape (``ApiKeyService.GenerateApiKey``): ``sk_`` + 48 base64 characters without ``+ / =``.
 * REST: ``POST /api/v1/chores`` (``Controllers/Api/V1/ChoresController.cs``), header ``X-API-Key``, body
   ``{userId, date, title, notes}``, scope ``chore:write``; ``GET /api/v1/chores/{id}``, scope ``chore:read``.  The creator is
   the ``UserId`` claim = the key's ``CreatedBy`` (the OWNER since P0-08) and is stored in ``Chores.CreatedBy`` (also returned as
   ``createdBy``).
 * Personas: ``moladmin_oren`` (user 23, requester and key owner), ``areaadmin`` (user 25, approver: grant
   ``AccessAdminNavigation``), ``alhut1_tzafona`` (user 74, the chore's assignee).  All three belong to desk 1 (Tzafona).

What it asserts (every label needs at least one executed check, so nothing can pass by not running):
 (a) The approver never sees a key: after the approval the response body and the DOM hold no ``sk_`` token and no
     ``#copyApiKeyBtn``; the key row belongs to the requester (``CreatedBy``), records the approver (``ApprovedByUserId``) and is
     unrevealed.  After the owner's reveal, the approver's page still shows no key.
 (b) The requester reveals the key once: the reveal response carries the key (non-vacuity of the detector) and ``Cache-Control:
     no-store``; the key is held in memory only and registered with the harness as a secret; a reload shows no key.
 (c) A REST chore write with that key is credited to the requester: ``Chores.CreatedBy`` and the response's ``createdBy`` equal
     the requester's id and differ from the approver's.
 (d) A second reveal is refused: the Reveal form is gone, and a direct POST of the Reveal handler gives the localized refusal
     (``ApiKey_Error_AlreadyRevealed``), no key, and changes nothing (same hash; the key still authenticates).
 (e) The approver POSTing Reveal for the (still unrevealed) key is refused (``ApiKey_Error_NotOwner``), no key, nothing changes.
 (f) "Closed the page before copying": the owner's page is closed, a new page shows no key, the owner regenerates (no key in that
     response), the old key gets 401, the owner reveals once more, the new key works and the old one still does not.
 (g) The DB holds no plaintext: ``PlainTextKey`` is NULL in every ``ApiKeys`` row, the bytes of every revealed key appear 0 times
     in ``app.db`` and ``app.db-wal`` (control: the new key's hash IS found there, and no audit row holds a key).
 (h) The real page renders the partial ``_ApiKeyRevealState`` by name for real keys in every state: unrevealed (status 200, the
     Reveal form, no key), revealed (the mask, no form) and expired-unrevealed (the expiry line, no form; created through the
     app: the approver approves with ``expiresInDays = -1``).
 (i) A revoked key is refused (the approver revokes both keys through the page's own revoke control; the owner's key then gets 401).

On a build without P0-08 the base shows the key to the approver, stores the plaintext and credits REST to the approver, and has no
Reveal flow: steps that need the revealed key use the key the approval page showed (recorded as ``keySource``), every other
assertion records the base behaviour as its RED.

Cleanup (always): the keys are revoked through the app (i), then the run's own requests, keys, chores and audit rows are removed with
labelled DB deletes; a before/after digest of every domain table must show no difference, else the run fails.

Opt-in (``DEFAULT = False``): it writes QA fixtures (requests, keys, one chore, audit rows) into the isolated DB.
"""
import html as html_lib
import json
import os
import re
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import output_probes
import scn
import ui

TAGS = ("p0-08", "security", "api-keys")
DEFAULT = False

REQUESTER = common.DEFAULT_PERSONA          # moladmin.oren@test: requests the key and owns it
APPROVER = "areaadmin"                      # areaadmin@test: approves (grant AccessAdminNavigation)
ASSIGNEE = scn.SUBJECT_ALIAS                # alhut1.tzafona@test: the user the REST chore is assigned to

REQUESTED_SCOPE = "shift:read"              # what the requester asks for (one of the request modal's boxes)
APPROVED_SCOPES = "chore:read,chore:write"  # what the approver grants (typed into the approval's scopes field)
KEY_TOKEN = re.compile(r"sk_[A-Za-z0-9]{40,}")
KEY_SHAPE = re.compile(r"sk_[A-Za-z0-9]{48}")
MASKED = "sk_" + "•" * 8
RESX = os.path.normpath(os.path.join(common.HARNESS_DIR, "..", "..", "..", "Resources", "SharedResources.resx"))
LABELS = ("setup", "a", "b", "c", "d", "e", "f", "g", "h", "i", "cleanup")


# ----------------------------------------------------------------------------------------------------------------------
# result recording: every label is a named assertion; a RED run lists everything that fails
# ----------------------------------------------------------------------------------------------------------------------
class Checks:
    def __init__(self):
        self.ran = {label: 0 for label in LABELS}
        self.failures = {label: [] for label in LABELS}

    def check(self, label, cond, message):
        self.ran[label] += 1
        if not cond:
            self.failures[label].append(message)
        return bool(cond)

    def fail(self, label, message):
        self.ran[label] += 1
        self.failures[label].append(message)

    def results(self):
        out = {}
        for label in LABELS:
            out[label] = "FAIL" if self.failures[label] else ("PASS" if self.ran[label] else "NOT RUN")
        return out

    def problems(self):
        out = [f"{label}: {m}" for label in LABELS for m in self.failures[label]]
        out += [f"{label}: no check ran" for label in LABELS if not self.ran[label]]
        return out


class Section:
    """Run a block of checks under one label; a failed wait or assertion inside it is RECORDED against the label and the run
    continues, so a RED run lists everything.  A harness safety refusal (``common.ConfigError``) and unexpected exception types
    still abort the run."""

    def __init__(self, checks, label, name):
        self.checks, self.label, self.name = checks, label, name

    def __enter__(self):
        return self

    def __exit__(self, et, ev, tb):
        if et is None:
            return False
        if issubclass(et, common.ConfigError):
            return False
        if issubclass(et, (PlaywrightTimeout, PlaywrightError, AssertionError, RuntimeError)):
            first = " | ".join(l.strip() for l in str(ev).splitlines()[:20] if l.strip())[:900]
            self.checks.fail(self.label, f"{self.name}: section stopped by {et.__name__}: {first}")
            return True
        return False


# ----------------------------------------------------------------------------------------------------------------------
# helpers
# ----------------------------------------------------------------------------------------------------------------------
def message(key):
    """The English text of a SharedResources key, read from the checkout's resx (one source of truth; the contexts are pinned to en-US)."""
    root = ET.parse(RESX).getroot()
    for d in root.iter("data"):
        if d.get("name") == key:
            return (d.findtext("value") or "").strip()
    raise common.ConfigError(f"resource key {key!r} not found in {RESX}")


def key_tokens(text):
    """Every ``sk_`` key in ``text``; each one is registered as a secret first, so it can never reach an artefact."""
    found = sorted(set(KEY_TOKEN.findall(text or "")))
    for token in found:
        common.register_secret(token)
    return found


def rest(method, path, key, body=None):
    data = json.dumps(body).encode("utf-8") if body is not None else None
    req = urllib.request.Request(ui.base() + path, data=data, method=method, headers={"X-API-Key": key, "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=20) as r:
            status, raw = r.status, r.read()
    except urllib.error.HTTPError as ex:
        status, raw = ex.code, ex.read()
    text = raw.decode("utf-8", "replace")
    try:
        parsed = json.loads(text)
    except ValueError:
        parsed = None
    return {"status": status, "json": parsed, "text": text[:240]}


def acknowledge(page, kind):
    """The blocking feedback modal that follows a POST: check its kind, close it with OK.  -> its message text."""
    modal = page.locator("#js-feedback-modal")
    modal.wait_for(state="visible")
    classes = modal.get_attribute("class") or ""
    text = modal.locator(".feedback-message").first.inner_text().strip()      # the message itself (not the title or the OK label)
    if f"modal--feedback-{kind}" not in classes:
        raise AssertionError(f"expected a {kind} feedback modal, the page showed: {common.redact(text)[:200]!r}")
    modal.locator('[data-action="ok"]').click()
    modal.wait_for(state="hidden")
    return text


def csrf(page):
    return page.evaluate("() => (document.querySelector('input[name=__RequestVerificationToken]') || {}).value || null")


def post_form(page, path, fields):
    """A direct form POST from ``page``'s session (cookies + antiforgery token), redirects NOT followed; the 302 is then followed by
    hand so the TempData message is read.  -> status, location, the localized error shown (None when none), the body (never stored)."""
    token = csrf(page)
    if not token:
        raise AssertionError("no antiforgery token on the page")
    r = page.request.post(ui.base() + path, form=dict(fields, __RequestVerificationToken=token), max_redirects=0)
    out = {"status": r.status, "location": r.headers.get("location")}
    if r.status in (301, 302, 303) and out["location"]:
        loc = out["location"]
        g = page.request.get(loc if loc.startswith("http") else ui.base() + loc)
        out["followStatus"] = g.status
        body = g.text()
    else:
        body = r.text()
    m = re.search(r'data-toast-error="([^"]*)"', body)
    out["error"] = html_lib.unescape(m.group(1)).strip() if m else None
    out["body"] = body
    return out


def owner_row(page, name):
    """The row of the signed-in user's OWN key table.  Anchored on the owner's Revoke form (``handler=Revoke``, ends-with, so the
    admin's ``handler=RevokeAdmin`` modal never matches), the one control every owner row carries whatever the key's state:
    Refresh is not a safe anchor, it may be removed from expired keys (open item E) and the lookup must not break then."""
    return page.locator("tr", has=page.locator('form[action$="handler=Revoke"]'), has_text=name)


def row_state(page, name):
    row = owner_row(page, name)
    n = row.count()
    if n != 1:
        return {"rows": n}
    buttons = row.locator("button[data-reveal-key-id]")
    forms = row.locator('form[action*="handler=Reveal"]')
    text = row.inner_text()
    return {"rows": 1, "revealButtons": buttons.count(), "revealKeyIds": [buttons.nth(i).get_attribute("data-reveal-key-id") for i in range(buttons.count())],
            "revealFormAction": forms.first.get_attribute("action") if forms.count() else None, "masked": MASKED in text,
            "expiryLine": message("ApiKey_Error_RevealExpired") in text}


def key_row(name):
    rows = db.q("SELECT * FROM ApiKeys WHERE Name = ?", (name,))
    return rows[0] if len(rows) == 1 else None


def safe_row(row):
    """A key row without its secret-bearing columns (hash, plaintext), for the evidence."""
    return None if row is None else {k: v for k, v in row.items() if k not in ("KeyHash", "PlainTextKey")}


def _read_pair(paths):
    """One read of the files that exist: ``({file name: bytes}, {file name: ((size, mtime_ns) before the read, (size, mtime_ns)
    after it)})``, both stats taken from the open handle."""
    blobs, stamps = {}, {}
    for path in paths:
        if os.path.exists(path):
            with open(path, "rb") as f:
                before = os.fstat(f.fileno())
                data = f.read()
                after = os.fstat(f.fileno())
            blobs[os.path.basename(path)] = data
            stamps[os.path.basename(path)] = ((before.st_size, before.st_mtime_ns), (after.st_size, after.st_mtime_ns))
    return blobs, stamps


def db_bytes(attempts=5):
    """The raw bytes of the isolated DB and its WAL: every committed page is in one of the two (checkpointed pages in app.db, the
    rest in app.db-wal), so a value that is stored anywhere is found by a byte search over both.

    The instance is live and NO flush is done here: a ``wal_checkpoint`` from the harness would write to the instance's database
    and change the very state being searched.  What a live read can get wrong is a checkpoint or a commit landing BETWEEN the two
    file reads: a page that has just moved from the WAL into app.db, with later writes overwriting the freed WAL frames, could then
    be missed in both blobs.  A pair of files is therefore read twice and used only if (1) each file had the same size and mtime
    before and after its own read, (2) both reads saw the same files with the same sizes and mtimes, and (3) the two reads returned
    the same bytes (a stat cannot see an in-place overwrite that keeps size and mtime, the bytes can).  Then nothing was written to
    either file from the start of the first read to the end of the second, the first read is one consistent state, and the union
    of its two blobs holds every committed page.  Otherwise the read is repeated, at most ``attempts`` times; a pair that never
    settles fails loudly (RuntimeError, recorded against the label by ``Section``) instead of being searched.  A byte search over an
    inconsistent read would make "0 occurrences" meaningless; the hash control in (g) still exposes a systematic miss."""
    base = db.db_path()
    paths = (base, base + "-wal")
    for _ in range(attempts):
        blobs, stamps = _read_pair(paths)
        again_blobs, again_stamps = _read_pair(paths)
        if all(a == b for a, b in stamps.values()) and stamps == again_stamps and blobs == again_blobs:
            return blobs
    raise RuntimeError(f"the DB files kept changing: {attempts} reads of {[os.path.basename(p) for p in paths]} never saw the same sizes and mtimes twice")


def occurrences(blobs, needle):
    return sum(blob.count(needle.encode("utf-8")) for blob in blobs.values())


# ----------------------------------------------------------------------------------------------------------------------
# run
# ----------------------------------------------------------------------------------------------------------------------
def run(ctx):
    ids = scn.Ids()
    window = db.clean_window(weeks=2)
    chore_day = window.d(2)
    rid = common.run_id()
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    label = db.qa_label("p008")
    prefix = f"QA-P008-{rid}"
    name_key, name_expired = f"{prefix}-key", f"{prefix}-expired"
    chore_title = f"{prefix}-chore"
    secret = ctx.cfg.hmac_secret
    if not secret:
        raise common.ConfigError("no hmacSecret in sm-notes-env.json - the stored hash cannot be recomputed")

    checks = Checks()
    notes = []
    evidence = {"build": ctx.cfg.build_sha, "label": label, "names": {"key": name_key, "expired": name_expired}, "choreDay": chore_day, "keySource": None}

    requester, approver, assignee = db.user_id(common.persona_email(REQUESTER)), db.user_id(common.persona_email(APPROVER)), db.user_id(common.persona_email(ASSIGNEE))
    if None in (requester, approver, assignee) or len({requester, approver, assignee}) != 3:
        raise common.ConfigError(f"precondition: three distinct seeded personas needed (requester={requester}, approver={approver}, assignee={assignee})")
    stale = (db.count("ApiKeyRequests", "Name LIKE 'QA-P008-%'") + db.count("ApiKeys", "Name LIKE 'QA-P008-%'") + db.count("Chores", "Title LIKE 'QA-P008-%'"))
    if stale:
        raise common.ConfigError(f"precondition: {stale} QA-P008 rows are already in the DB (a failed earlier run?): make a fresh copy")
    audit_before = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM AuditLogs") or 0

    columns = db.columns("ApiKeys")
    evidence["apiKeyColumns"] = columns
    state = {"ids": {}, "key1": None, "key2": None, "approver_key": None, "chore_id": None, "before": None}

    def save_evidence(escaping=None):
        evidence["results"] = checks.results()
        evidence["problems"] = checks.problems()
        evidence["notes"] = notes
        if escaping is not None:
            evidence["aborted"] = f"{type(escaping).__name__}: {(str(escaping).splitlines() or [''])[0][:300]}"
        ctx.save("evidence", evidence)

    rctx = actx = None
    try:
        try:
            # ------------------------------------------------------------------------------------------------ setup: two sessions, English
            with Section(checks, "setup", "login"):
                rctx = ctx.new_context()
                rpage = ui.login(rctx, REQUESTER)
                actx = ctx.new_context()
                apage = ui.login(actx, APPROVER)
                for c in (rctx, actx):      # the login rewrites the culture cookie from the user's preference: pin en-US AFTER it
                    c.add_cookies([{"name": ".AspNetCore.Culture", "value": "c=en-US|uic=en-US", "url": ui.base()}])
                ui.goto(rpage, "/My/ApiKeys")
                lang = rpage.evaluate("() => document.documentElement.lang")
                checks.check("setup", lang == "en", f"the requester's page is not English (lang={lang!r}); the expected texts are English")
                ui.goto(apage, "/My/ApiKeys")
                state["before"] = db.table_digests()     # AFTER the logins: only what this test does can differ at the end
            if state["before"] is None:
                raise common.ConfigError("the setup did not complete (no login): nothing can run")

            # ------------------------------------------------------------------------------------------------ requests (the requester, through the page)
            def request_key(name, desc):
                ui.goto(rpage, "/My/ApiKeys")
                rpage.locator('button[onclick="showRequestModal()"]').click()
                form = rpage.locator('form[action*="handler=Request"]')
                form.wait_for(state="visible")
                form.locator("[name=name]").fill(name)
                form.locator("[name=description]").fill(desc)
                form.locator(f'input[name=scopes][value="{REQUESTED_SCOPE}"]').check()
                with rpage.expect_navigation(wait_until="domcontentloaded"):
                    form.locator("button[type=submit]").click()
                rpage.wait_for_load_state("networkidle")
                return acknowledge(rpage, "success")

            with Section(checks, "setup", "requests"):
                for name, desc in ((name_key, f"{prefix} REST chore probe"), (name_expired, f"{prefix} expired key probe")):
                    text = request_key(name, desc)
                    checks.check("setup", text == message("ApiKey_Success_Submitted"), f"the request for {name} answered {text!r}")
                    row = db.q("SELECT Id, Status, RequestedBy, RequestedScopes FROM ApiKeyRequests WHERE Name = ?", (name,))
                    checks.check("setup", len(row) == 1 and row[0]["Status"] == 0 and row[0]["RequestedBy"] == requester and row[0]["RequestedScopes"] == REQUESTED_SCOPE,
                                 f"the request row for {name} is not one Pending row of the requester: {row}")

            # ------------------------------------------------------------------------------------------------ approvals (the approver, through the page)
            def approve(name, scopes, expires_in_days=None):
                ui.goto(apage, "/My/ApiKeys")
                apage.locator(f'button[data-request-scopes][data-request-name="{name}"]').click()
                form = apage.locator('form[action*="handler=Approve"]')
                form.wait_for(state="visible")
                form.locator("[name=approvedScopes]").fill(scopes)
                if expires_in_days is not None:
                    form.locator("[name=expiresInDays]").fill(str(expires_in_days))
                with apage.expect_navigation(wait_until="domcontentloaded") as nav:
                    form.locator("button[type=submit]").first.click()
                response = nav.value
                body = response.text()
                apage.wait_for_load_state("networkidle")
                dom = apage.content()
                buttons = apage.locator("#copyApiKeyBtn").count()
                text = acknowledge(apage, "success")
                return {"status": response.status, "bodyTokens": key_tokens(body), "domTokens": key_tokens(dom), "oneTimeElements": buttons, "ack": text}

            with Section(checks, "a", "approve"):
                res = approve(name_key, APPROVED_SCOPES)
                evidence["approvalOfKey"] = {k: (len(v) if isinstance(v, list) else v) for k, v in res.items() if k != "ack"}
                checks.check("a", res["status"] == 200, f"the page after the approval answered {res['status']}")
                checks.check("a", not res["bodyTokens"], f"the approval's response body holds {len(res['bodyTokens'])} sk_ key(s): the approver was shown a key")
                checks.check("a", not res["domTokens"], f"the approver's page after the approval holds {len(res['domTokens'])} sk_ key(s)")
                checks.check("a", res["oneTimeElements"] == 0, f"the approver's page after the approval has {res['oneTimeElements']} one-time key element(s) (#copyApiKeyBtn)")
                checks.check("a", res["ack"] == message("ApiKey_Success_Approved"), f"the approval's confirmation reads {res['ack']!r}, expected the reveal-once text")
                if res["bodyTokens"] or res["domTokens"]:
                    state["approver_key"] = (res["bodyTokens"] or res["domTokens"])[0]
                row = key_row(name_key)
                evidence["keyRowAfterApproval"] = safe_row(row)
                if checks.check("a", row is not None, f"no single ApiKeys row named {name_key}"):
                    state["ids"]["key"] = row["Id"]
                    checks.check("a", row["Scopes"] == APPROVED_SCOPES, f"the key's scopes are {row['Scopes']!r}, expected the approved {APPROVED_SCOPES!r}")
                    checks.check("a", row["CreatedBy"] == requester, f"the key's owner (CreatedBy) is user {row['CreatedBy']}, expected the requester {requester} (the approver is {approver})")
                    checks.check("a", "ApprovedByUserId" in row and row["ApprovedByUserId"] == approver, "the key does not record the approver in ApprovedByUserId")
                    checks.check("a", "RevealedAt" in row and row["RevealedAt"] is None, "the new key is not unrevealed (no RevealedAt column, or it is set)")
            if state["ids"].get("key") is None:
                row = key_row(name_key)
                state["ids"]["key"] = row["Id"] if row else None

            with Section(checks, "h", "approve with an expiry in the past"):
                res = approve(name_expired, REQUESTED_SCOPE, expires_in_days=-1)
                evidence["approvalOfExpiredKey"] = {k: (len(v) if isinstance(v, list) else v) for k, v in res.items() if k != "ack"}
                row = key_row(name_expired)
                evidence["expiredKeyRow"] = safe_row(row)
                if checks.check("h", row is not None, f"no single ApiKeys row named {name_expired}"):
                    state["ids"]["expired"] = row["Id"]
                    checks.check("h", row["ExpiresAt"] is not None and row["ExpiresAt"] < db.scalar("SELECT strftime('%Y-%m-%d %H:%M:%f', 'now')"),
                                 f"the expired key's ExpiresAt is {row['ExpiresAt']!r}, not in the past")
                    checks.check("h", "RevealedAt" in row and row["RevealedAt"] is None, "the expired key is not unrevealed")

            key_id = state["ids"].get("key")
            expired_id = state["ids"].get("expired")

            # ------------------------------------------------------------------------------------------------ (e) the approver POSTs Reveal (key still unrevealed)
            with Section(checks, "e", "approver reveal"):
                if key_id is None:
                    checks.fail("e", "skipped: the key was not created")
                else:
                    before = key_row(name_key)
                    ui.goto(apage, "/My/ApiKeys")
                    res = post_form(apage, "/My/ApiKeys?handler=Reveal", {"keyId": str(key_id)})
                    evidence["approverReveal"] = {k: v for k, v in res.items() if k != "body"}
                    after = key_row(name_key)
                    checks.check("e", res["error"] == message("ApiKey_Error_NotOwner"), f"the approver's Reveal was answered with status {res['status']} and error {res['error']!r}, expected the refusal {message('ApiKey_Error_NotOwner')!r}")
                    checks.check("e", not key_tokens(res["body"]) and "copyApiKeyBtn" not in res["body"], "the approver's Reveal returned a key")
                    checks.check("e", after is not None and before is not None and after["KeyHash"] == before["KeyHash"] and after.get("RevealedAt") == before.get("RevealedAt"),
                                 "the approver's Reveal changed the key (hash or RevealedAt)")
                    checks.check("e", after is not None and "RevealedAt" in after and after["RevealedAt"] is None, "the key is no longer unrevealed after the approver's Reveal attempt (or there is no RevealedAt column)")

            # ------------------------------------------------------------------------------------------------ (h) the real page, key unrevealed / expired
            with Section(checks, "h", "page states before the reveal"):
                response = ui.goto(rpage, "/My/ApiKeys")
                checks.check("h", response.status == 200, f"/My/ApiKeys answered {response.status}")
                page_tokens = key_tokens(rpage.content())
                checks.check("h", not page_tokens, f"the requester's page holds {len(page_tokens)} sk_ key(s) before any reveal")
                unrevealed = row_state(rpage, name_key)
                evidence["pageUnrevealed"] = unrevealed
                checks.check("h", unrevealed.get("rows") == 1 and unrevealed.get("revealButtons") == 1 and unrevealed.get("revealKeyIds") == [str(key_id)],
                             f"the unrevealed key's row does not show exactly its Reveal button: {unrevealed}")
                checks.check("h", unrevealed.get("revealFormAction") == "/My/ApiKeys?handler=Reveal", f"the Reveal form posts to {unrevealed.get('revealFormAction')!r}")
                checks.check("h", unrevealed.get("masked") is False, "the unrevealed key's row shows the mask")
                expired = row_state(rpage, name_expired)
                evidence["pageExpired"] = expired
                checks.check("h", expired.get("rows") == 1 and expired.get("revealButtons") == 0 and expired.get("revealFormAction") is None,
                             f"the expired, unrevealed key's row must have no Reveal form: {expired}")
                checks.check("h", expired.get("expiryLine") is True and expired.get("masked") is False, f"the expired key's row does not show the expiry line: {expired}")
                checks.check("h", rpage.locator(f'button[data-reveal-key-id="{expired_id}"]').count() == 0, "a Reveal button exists for the expired key")

            # ------------------------------------------------------------------------------------------------ (b) the requester reveals the key once
            with Section(checks, "b", "reveal"):
                button = rpage.locator(f'button[data-reveal-key-id="{key_id}"]')
                if button.count() != 1:
                    checks.fail("b", f"the requester's page has {button.count()} Reveal button(s) for key {key_id}: no key can be revealed")
                else:
                    with rpage.expect_navigation(wait_until="domcontentloaded") as nav:
                        button.click()
                    response = nav.value
                    body = response.text()
                    rpage.wait_for_load_state("networkidle")
                    shown = rpage.locator("#copyApiKeyBtn")
                    checks.check("b", shown.count() == 1, f"the reveal response has {shown.count()} one-time key element(s), expected 1")
                    candidate = shown.first.get_attribute("data-api-key") if shown.count() == 1 else None
                    if candidate:
                        state["key1"] = common.register_secret(candidate)
                    checks.check("b", state["key1"] is not None and KEY_SHAPE.fullmatch(state["key1"]) is not None, "the one-time key element does not hold an sk_ key of the expected shape")
                    checks.check("b", state["key1"] is not None and state["key1"] in body, "the reveal's response body does not contain the key (the detector would be vacuous)")
                    cache = response.headers.get("cache-control", "")
                    evidence["revealCacheControl"] = cache
                    checks.check("b", "no-store" in cache.lower(), f"the reveal response's Cache-Control is {cache!r}, expected no-store")
                    ui.goto(rpage, "/My/ApiKeys")        # the page again (a reload): the key must be gone
                    again = rpage.content()
                    checks.check("b", state["key1"] is not None and state["key1"] not in again and not key_tokens(again) and rpage.locator("#copyApiKeyBtn").count() == 0,
                                 "the key is still shown on the next load: it is not shown once")

            # ------------------------------------------------------------------------------------------------ (h) revealed state; (a) the approver still sees no key
            with Section(checks, "h", "page state after the reveal"):
                revealed = row_state(rpage, name_key)
                evidence["pageRevealed"] = revealed
                checks.check("h", revealed.get("rows") == 1 and revealed.get("masked") is True and revealed.get("revealButtons") == 0,
                             f"the revealed key's row must show the mask and no Reveal form: {revealed}")
            with Section(checks, "a", "approver after the reveal"):
                response = ui.goto(apage, "/My/ApiKeys")
                text = apage.content()
                checks.check("a", not key_tokens(text) and apage.locator("#copyApiKeyBtn").count() == 0, "the approver's page holds a key after the owner revealed it")

            # ------------------------------------------------------------------------------------------------ (c) REST write credited to the requester
            key_for_rest = state["key1"]
            if key_for_rest is None and state["approver_key"] is not None:
                key_for_rest = state["approver_key"]
                evidence["keySource"] = "approval page shown to the approver (this build has no reveal flow)"
            elif key_for_rest is not None:
                evidence["keySource"] = "the requester's reveal"
            with Section(checks, "c", "rest write"):
                if key_for_rest is None:
                    checks.fail("c", "skipped: no key could be obtained (no reveal, and the approval did not show one)")
                else:
                    created = rest("POST", "/api/v1/chores", key_for_rest, {"userId": assignee, "date": chore_day, "title": chore_title, "notes": f"{prefix} notes"})
                    evidence["restCreate"] = {"status": created["status"], "createdBy": (created["json"] or {}).get("createdBy") if isinstance(created["json"], dict) else None}
                    checks.check("c", created["status"] == 201, f"POST /api/v1/chores answered {created['status']}: {created['text'][:160]}")
                    chore = db.q("SELECT Id, Title, UserId, CreatedBy, CompanyId FROM Chores WHERE Title = ?", (chore_title,))
                    evidence["choreRow"] = chore
                    if checks.check("c", len(chore) == 1, f"{len(chore)} chore row(s) with the REST title"):
                        state["chore_id"] = chore[0]["Id"]
                        checks.check("c", chore[0]["UserId"] == assignee, f"the chore is assigned to user {chore[0]['UserId']}, expected {assignee}")
                        checks.check("c", chore[0]["CreatedBy"] == requester, f"Chores.CreatedBy is user {chore[0]['CreatedBy']}, expected the requester {requester} (the approver is {approver})")
                        checks.check("c", chore[0]["CreatedBy"] != approver, "the REST write is credited to the approver")
                        body = created["json"] if isinstance(created["json"], dict) else {}
                        checks.check("c", body.get("createdBy") == requester, f"the response's createdBy is {body.get('createdBy')!r}, expected the requester {requester}")
                        got = rest("GET", f"/api/v1/chores/{state['chore_id']}", key_for_rest)
                        checks.check("c", got["status"] == 200, f"GET /api/v1/chores/{{id}} with the key answered {got['status']}")

            # ------------------------------------------------------------------------------------------------ (d) a second reveal is refused
            with Section(checks, "d", "second reveal"):
                ui.goto(rpage, "/My/ApiKeys")
                after_reveal = row_state(rpage, name_key)
                evidence["pageAfterReveal"] = after_reveal
                checks.check("d", after_reveal.get("rows") == 1 and after_reveal.get("masked") is True and after_reveal.get("revealButtons") == 0,
                             f"the revealed key's row is not rendered masked with no Reveal button (an empty page would also show no button): {after_reveal}")
                hash_before = key_row(name_key)
                res = post_form(rpage, "/My/ApiKeys?handler=Reveal", {"keyId": str(key_id)})
                evidence["secondReveal"] = {k: v for k, v in res.items() if k != "body"}
                hash_after = key_row(name_key)
                checks.check("d", res["error"] == message("ApiKey_Error_AlreadyRevealed"), f"the second reveal was answered with status {res['status']} and error {res['error']!r}, expected the refusal {message('ApiKey_Error_AlreadyRevealed')!r}")
                checks.check("d", not key_tokens(res["body"]) and "copyApiKeyBtn" not in res["body"], "the second reveal returned a key")
                checks.check("d", hash_before is not None and hash_after is not None and hash_after["KeyHash"] == hash_before["KeyHash"], "the refused second reveal changed the stored hash")
                if key_for_rest is not None:
                    alive = rest("GET", f"/api/v1/chores/{state['chore_id']}" if state["chore_id"] else "/api/v1/chores?pageSize=1", key_for_rest)
                    checks.check("d", alive["status"] == 200, f"the key stopped working after the refused second reveal ({alive['status']})")

            # ------------------------------------------------------------------------------------------------ (f) closed the page before copying: regenerate, reveal again
            with Section(checks, "f", "regenerate and reveal again"):
                old_key = state["key1"] or key_for_rest
                rpage.close()                                   # the owner closes the page that showed the key, before copying it
                rpage = rctx.new_page()
                ui.goto(rpage, "/My/ApiKeys")
                gone = rpage.content()
                checks.check("f", (old_key is None or old_key not in gone) and not key_tokens(gone), "a new page of the owner still shows the key: it cannot have been closed")
                row = owner_row(rpage, name_key)
                if checks.check("f", row.count() == 1, f"{row.count()} owner row(s) for the key"):
                    hash_old = key_row(name_key)["KeyHash"]
                    with rpage.expect_navigation(wait_until="domcontentloaded") as nav:
                        row.locator('form[action*="handler=Refresh"] button[type=submit]').click()
                    response = nav.value
                    body = response.text()
                    rpage.wait_for_load_state("networkidle")
                    ack = acknowledge(rpage, "success")
                    checks.check("f", ack == message("ApiKey_Success_Refreshed"), f"the regenerate confirmation reads {ack!r}")
                    checks.check("f", not key_tokens(body) and rpage.locator("#copyApiKeyBtn").count() == 0, "the regenerate response shows a key: the key must only appear on the owner's Reveal")
                    after = key_row(name_key)
                    checks.check("f", after is not None and after["KeyHash"] != hash_old, "the regenerate did not replace the stored hash")
                    checks.check("f", after is not None and "RevealedAt" in after and after["RevealedAt"] is None, "the regenerated key is not unrevealed")
                    if old_key is not None:
                        old = rest("GET", "/api/v1/chores?pageSize=1", old_key)
                        checks.check("f", old["status"] == 401, f"the old key answered {old['status']} after the regenerate, expected 401")
                    ui.goto(rpage, "/My/ApiKeys")
                    button = rpage.locator(f'button[data-reveal-key-id="{key_id}"]')
                    if checks.check("f", button.count() == 1, f"{button.count()} Reveal button(s) after the regenerate, expected 1"):
                        with rpage.expect_navigation(wait_until="domcontentloaded") as nav:
                            button.click()
                        shown = rpage.locator("#copyApiKeyBtn")
                        if checks.check("f", shown.count() == 1, f"{shown.count()} one-time key element(s) on the second reveal"):
                            state["key2"] = common.register_secret(shown.first.get_attribute("data-api-key"))
                        checks.check("f", state["key2"] is not None and KEY_SHAPE.fullmatch(state["key2"]) is not None and state["key2"] != state["key1"], "the second reveal did not show a new sk_ key")
                        checks.check("f", "no-store" in nav.value.headers.get("cache-control", "").lower(), "the second reveal response is not no-store")
                        if state["key2"] is not None and state["chore_id"] is not None:
                            new = rest("GET", f"/api/v1/chores/{state['chore_id']}", state["key2"])
                            checks.check("f", new["status"] == 200, f"the new key answered {new['status']}, expected 200")
                            body = new["json"] if isinstance(new["json"], dict) else {}
                            checks.check("f", body.get("createdBy") == requester, "the new key reads the chore as someone other than its creator")
                        if old_key is not None:
                            checks.check("f", rest("GET", "/api/v1/chores?pageSize=1", old_key)["status"] == 401, "the old key works again after the second reveal")

            # ------------------------------------------------------------------------------------------------ (g) no plaintext in the DB
            with Section(checks, "g", "database holds no plaintext"):
                revealed_keys = [k for k in (state["key1"], state["key2"]) if k]
                evidence["revealedKeys"] = len(revealed_keys)
                if not revealed_keys:
                    checks.fail("g", "no key was revealed, so there is no revealed key string to search for")
                checks.check("g", "PlainTextKey" in columns, "ApiKeys has no PlainTextKey column: the NULL check below would be vacuous")
                rows = db.count("ApiKeys")
                filled = db.count("ApiKeys", "PlainTextKey IS NOT NULL")
                evidence["plainTextKey"] = {"rows": rows, "notNull": filled}
                checks.check("g", rows > 0 and filled == 0, f"{filled} of {rows} ApiKeys rows hold a PlainTextKey")
                blobs = db_bytes()
                evidence["dbFiles"] = {name: len(blob) for name, blob in blobs.items()}
                checks.check("g", "app.db" in blobs, "app.db was not read")
                for i, k in enumerate(revealed_keys + ([state["approver_key"]] if state["approver_key"] else []), 1):
                    n = occurrences(blobs, k)
                    evidence.setdefault("keyOccurrences", []).append(n)
                    checks.check("g", n == 0, f"key #{i} appears {n} time(s) in the DB files {sorted(blobs)}")
                stored = state["key2"] or state["key1"]
                if stored:       # control: the search finds a value that IS stored (the key's hash)
                    h = common.register_secret(output_probes.hash_api_key(stored, secret))
                    control = occurrences(blobs, h)
                    evidence["hashControlOccurrences"] = control
                    checks.check("g", control >= 1, "the stored hash of the current key was not found in the DB files: the byte search cannot see stored values")
                leaked = 0
                for k in revealed_keys:
                    leaked += db.scalar("SELECT COUNT(*) FROM AuditLogs WHERE Id > ? AND (Description LIKE ? OR Details LIKE ?)", (audit_before, f"%{k}%", f"%{k}%"))
                checks.check("g", leaked == 0, f"{leaked} audit row(s) hold a revealed key")

            # ------------------------------------------------------------------------------------------------ (i) a revoked key is refused (also the cleanup of the keys)
            def revoke(name):
                ui.goto(apage, "/My/ApiKeys")
                apage.locator(f'button[data-key-name="{name}"]').click()
                form = apage.locator('form[action*="handler=RevokeAdmin"]')
                form.wait_for(state="visible")
                with apage.expect_navigation(wait_until="domcontentloaded"):
                    form.locator("button[type=submit]").click()
                apage.wait_for_load_state("networkidle")
                return acknowledge(apage, "success")

            with Section(checks, "i", "revoke"):
                for name in (name_key, name_expired):
                    text = revoke(name)
                    checks.check("i", text == message("ApiKey_Success_AdminRevoked"), f"revoking {name} answered {text!r}")
                    row = key_row(name)
                    checks.check("i", row is not None and row["IsActive"] == 0, f"the key {name} is still active after the revoke")
                live = state["key2"] or state["key1"] or state["approver_key"]
                if live is None:
                    checks.fail("i", "no key to try after the revoke")
                else:
                    res = rest("GET", "/api/v1/chores?pageSize=1", live)
                    checks.check("i", res["status"] == 401, f"the revoked key answered {res['status']}, expected 401")
        finally:
            # -------------------------------------------------------------------------------------------- cleanup: labelled DB deletes of this run's rows
            with Section(checks, "cleanup", "labelled deletes"):
                db.fixture_write("DELETE FROM ApiKeyRequests WHERE Name LIKE ?", (f"{prefix}%",), label=label)
                db.fixture_write("DELETE FROM ApiKeys WHERE Name LIKE ?", (f"{prefix}%",), label=label)
                db.fixture_write("DELETE FROM Chores WHERE Title = ?", (chore_title,), label=label)
                for r in db.q("SELECT Id FROM AuditLogs WHERE Id > ? AND (Action LIKE 'ApiKey%' OR Description LIKE ? OR Details LIKE ?)", (audit_before, f"%{prefix}%", f"%{prefix}%")):
                    db.fixture_write("DELETE FROM AuditLogs WHERE Id = ?", (r["Id"],), label=label)
                leftovers = {"requests": db.count("ApiKeyRequests", "Name LIKE ?", (f"{prefix}%",)), "keys": db.count("ApiKeys", "Name LIKE ?", (f"{prefix}%",)),
                             "chores": db.count("Chores", "Title = ?", (chore_title,)),
                             "apiKeyAuditRows": db.scalar("SELECT COUNT(*) FROM AuditLogs WHERE Id > ? AND Action LIKE 'ApiKey%'", (audit_before,))}
                evidence["leftovers"] = leftovers
                checks.check("cleanup", not any(leftovers.values()), f"cleanup left rows behind: {leftovers}")
                if state["before"] is not None:
                    diff = db.diff_digests(state["before"], db.table_digests())
                    evidence["tableDiff"] = diff
                    checks.check("cleanup", not diff, f"the domain tables differ from the state before the test: {json.dumps(diff)[:600]}")
    except Exception as ex:
        # An exception escaped the sections (a common.ConfigError, or an unexpected type): the cleanup above has already run; keep what
        # was gathered, then let the exception propagate unchanged.
        try:
            save_evidence(ex)
        except Exception as save_ex:  # noqa: BLE001 - recorded; a failure to save must not hide the original exception
            ctx.notes.append(f"evidence not saved after {type(ex).__name__}: {type(save_ex).__name__}: {(str(save_ex).splitlines() or [''])[0][:160]}")
        ctx.notes.extend(notes)
        raise

    save_evidence()
    ctx.notes.extend(notes)
    problems = checks.problems()
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "results": checks.results(), "cleanup": evidence.get("leftovers"), "keySource": evidence.get("keySource")}
