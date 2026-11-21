"""Outputs baseline (RT-11): everything the app hands to the outside world that the annotation work must NOT change.

    ics_feed                  the personal calendar subscription feed (``/calendar/feed/{token}.ics``, anonymous, token in the URL)
    rest_v1                   REST v1 GETs of chores and on-duty (list + by id) with an API key created for the run
    personal_data_export      Owner hub ``/Owner/Hub/ExportUserData?userId=`` for the subject employee
    archive_export_desk1      Owner -> Data lifecycle -> Preview + Create archive for desk 1 (CSV zip + re-importable NDJSON zip)
    archive_desk15            the same for the Owner's own desk 15 (on-duty only) + validation of the UNMODIFIED export (BV-18c)
    import_handmade           validate + import of a hand-made archive into desk 15 with a before/after DB diff (BV-18b)

Fixture rows (a shift assignment, an on-duty with notes, a chore with notes, one legacy A/B/C) are created through the supported
endpoints in the run's clean window, so the REST / ICS / export outputs are never empty. The archive cutoff is the day after the
LAST row of the frozen snapshot (``snapshot_horizon``), so the desk-1 archive contains the frozen seed data only - independent of
what earlier captures of the same run left behind.

Secrets never reach a file: the API key is random per run and registered for redaction; the ICS token is read from the DB and
registered; the key row is removed again; archive zips are parsed in memory.

``capture(ctx, window)`` -> ``{"baseline": {meta, data}, "write": fn(folder) -> [paths]}``.
"""
import base64
import datetime
import hashlib
import hmac
import io
import json
import os
import re
import secrets
import urllib.error
import urllib.request
import zipfile

import baselines
import common
import db
import scn
import ui

ARCHIVE_TYPE_ONDUTY = 16        # ArchiveDataTypes.OnDuty
OWNER_DESK = 15                 # owner2@test belongs to the SystemAdmins desk


# ----------------------------------------------------------------------------------------------------------------------
# helpers
# ----------------------------------------------------------------------------------------------------------------------
def snapshot_horizon(cfg):
    """The day after the last dated row of the FROZEN source snapshot (shift instances, chores, on-duty, time off, notes)."""
    last = db.snapshot_last_date(cfg.raw.get("sourceDb"))
    if last is None:
        raise common.ConfigError("the frozen source snapshot holds no dated row: there is no horizon for the archive cutoff")
    return last + datetime.timedelta(days=1)


def israel_offset_hours(day):
    """UTC offset of Israel on ``day``: +3 from the Friday before the last Sunday of March to the last Sunday of October, else +2.
    (Python on this machine has no tzdata; the feed stores shifts in UTC, the baseline stores the local clock so a capture made
    in another season compares clean.)"""
    def last_sunday(year, month):
        d = datetime.date(year, month + 1, 1) - datetime.timedelta(days=1) if month < 12 else datetime.date(year, 12, 31)
        return d - datetime.timedelta(days=(d.weekday() + 1) % 7)

    start = last_sunday(day.year, 3) - datetime.timedelta(days=2)
    end = last_sunday(day.year, 10)
    return 3 if start <= day < end else 2


def parse_ics(text, lo, hi):
    """Events of an ICS body whose start date is in ``[lo, hi)`` -> list of dicts; header lines kept separately."""
    lines = text.replace("\r\n", "\n").split("\n")
    header, events, cur = [], [], None
    for ln in lines:
        if ln == "BEGIN:VEVENT":
            cur = {}
        elif ln == "END:VEVENT":
            events.append(cur)
            cur = None
        elif cur is not None:
            k, _, v = ln.partition(":")
            cur[k] = v
        elif ln and not ln.startswith(("END:VCALENDAR",)):
            header.append(ln)
    out = []
    for e in events:
        uid_kind = re.sub(r"-\d+@.*$", "", e.get("UID", ""))
        start_key = next((k for k in e if k.startswith("DTSTART")), None)
        end_key = next((k for k in e if k.startswith("DTEND")), None)
        if not start_key:
            continue
        sv, ev = e[start_key], e.get(end_key, "") if end_key else ""
        if "VALUE=DATE" in start_key:
            day = datetime.datetime.strptime(sv, "%Y%m%d").date()
            rec = {"allDay": True, "startDate": day.isoformat(), "endDateExclusive": datetime.datetime.strptime(ev, "%Y%m%d").date().isoformat() if ev else None}
        else:
            s = datetime.datetime.strptime(sv, "%Y%m%dT%H%M%SZ") + datetime.timedelta(hours=israel_offset_hours(datetime.datetime.strptime(sv[:8], "%Y%m%d").date()))
            en = datetime.datetime.strptime(ev, "%Y%m%dT%H%M%SZ") + datetime.timedelta(hours=israel_offset_hours(datetime.datetime.strptime(ev[:8], "%Y%m%d").date())) if ev else None
            day = s.date()
            rec = {"allDay": False, "startDate": day.isoformat(), "startTime": s.strftime("%H:%M"),
                   "endDate": en.date().isoformat() if en else None, "endTime": en.strftime("%H:%M") if en else None}
        if not (lo <= day < hi):
            continue
        rec.update(uidKind=uid_kind, summary=e.get("SUMMARY"), otherFields=sorted(k for k in e if not k.startswith(("UID", "DTSTAMP", "DTSTART", "DTEND", "SUMMARY"))))
        out.append(rec)
    out.sort(key=lambda r: (r["startDate"], r.get("startTime", ""), r["uidKind"], r["summary"] or ""))
    return [h for h in header if not h.startswith("DTSTAMP")], out


def http_get(url, headers=None, timeout=30):
    req = urllib.request.Request(url, headers=headers or {})
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return r.status, r.read(), dict(r.headers)
    except urllib.error.HTTPError as ex:
        return ex.code, ex.read(), dict(ex.headers)


def hash_api_key(key, secret):
    """Exactly ``ApiAuthenticationMiddleware.HashApiKey``: base64(HMAC-SHA256(UTF8(secret), UTF8(key)))."""
    return base64.b64encode(hmac.new(secret.encode("utf-8"), key.encode("utf-8"), hashlib.sha256).digest()).decode("ascii")


def json_or_text(raw):
    text = raw.decode("utf-8", "replace")
    try:
        return json.loads(text)
    except ValueError:
        return {"_text": text[:500]}


# ----------------------------------------------------------------------------------------------------------------------
# fixtures
# ----------------------------------------------------------------------------------------------------------------------
def make_fixtures(g_page, ids, window):
    """Through the supported endpoints, as the molecule admin on the Shifts page: assignment, on-duty + notes, chore + notes, A/B/C."""
    w, subj = window, ids.subject
    res = {}
    res["assign"] = scn.post_override(g_page, "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ids.st_morning, "date": w.d(1), "userId": subj})
    res["onduty"] = scn.post_override(g_page, "/Api/Calendar/QuickAddOnDuty", {"date": w.d(2), "assigneeId": subj, "onDutyType": 0, "notes": "QA-ONDUTY-NOTE"})
    ct = db.q("SELECT Id FROM ChoreTypes WHERE MoleculeId = ? AND IsActive = 1 ORDER BY Id LIMIT 1", (ids.mol,))
    body = {"date": w.d(3), "assigneeId": subj, "title": "QA-CHORE-TITLE", "notes": "QA-CHORE-NOTES", "moleculeId": ids.mol}
    if ct:
        body["choreTypeId"] = ct[0]["Id"]
    res["chore"] = scn.post_override(g_page, "/Api/Calendar/QuickAddChore", body)
    res["A"] = scn.brief(ui.api_post(g_page, "/Api/Calendar/QuickAddDayNote", {"date": w.d(4), "text": "QA-OUT-A", "moleculeId": ids.mol, "jobTypeId": ids.jt, "tabId": None}))
    res["B"] = scn.brief(ui.api_post(g_page, "/Api/Calendar/QuickAddTextEntry", {"userId": subj, "date": w.d(4), "text": "QA-OUT-B"}))
    res["C"] = scn.brief(ui.api_post(g_page, "/Calendar/Overview?handler=SaveNote", {"userId": subj, "date": w.d(5), "note": "QA-OUT-C"}))
    bad = {k: v["status"] for k, v in res.items() if v["status"] != 200}
    if bad:
        raise RuntimeError(f"outputs fixtures failed: {bad}")
    res["rows"] = {
        "shiftAssignmentId": db.scalar("SELECT a.Id FROM ShiftAssignments a JOIN ShiftInstances i ON i.Id = a.ShiftInstanceId WHERE a.UserId = ? AND i.ShiftTypeId = ? AND i.WorkDate = ?", (subj, ids.st_morning, w.d(1))),
        "onDutyId": db.scalar("SELECT Id FROM OnDuties WHERE UserId = ? AND Date = ? AND CanceledAt IS NULL", (subj, w.d(2))),
        "choreId": db.scalar("SELECT Id FROM Chores WHERE UserId = ? AND Date = ? AND CanceledAt IS NULL", (subj, w.d(3)))}
    return res


# ----------------------------------------------------------------------------------------------------------------------
# outputs
# ----------------------------------------------------------------------------------------------------------------------
def ics_output(g, ids, window):
    ctx, page = g.login("alhut1_tzafona")
    ui.goto(page, "/My/NotificationCenter")          # the page creates the subscription token on first load
    token = db.scalar("SELECT Token FROM CalendarFeedTokens WHERE UserId = ? ORDER BY Id DESC LIMIT 1", (ids.subject,))
    if not token:
        raise RuntimeError("no calendar feed token after visiting /My/NotificationCenter")
    common.register_secret(token)
    status, raw, headers = http_get(f"{ui.base()}/calendar/feed/{token}.ics")
    bad = http_get(f"{ui.base()}/calendar/feed/{'0' * 48}.ics")[0]
    text = raw.decode("utf-8", "replace")
    lo, hi = window.start, window.start + datetime.timedelta(days=21)
    horizon = datetime.date.today() + datetime.timedelta(days=120)
    if hi > horizon + datetime.timedelta(days=1):
        raise common.ConfigError(
            f"the run's window ({lo}..{hi}) reaches beyond the feed horizon (today+120 = {horizon}): earlier work consumed the near weeks - "
            "capture the outputs baseline on a fresh copy of the snapshot")
    header, events = parse_ics(text, lo, hi)
    return {"status": status, "contentType": headers.get("Content-Type"), "unknownTokenStatus": bad, "header": header, "eventsInWindow": events,
            "eventCountTotalIsSeasonal": "the feed covers today-7 .. today+120; only the run's window is compared"}


# The two statements of the REST probe's key fixture.  The fixture means "a usable key of an active owner".  ApiAuthenticationMiddleware
# (P0-08) refuses a key whose RevealedAt is NULL (401 "API key has not been revealed"), so on a build whose ApiKeys table has the
# column a usable key is a REVEALED one; without the column (the golden build and every build before P0-08) the statement is exactly
# what the golden outputs were captured with.  RevealedAt = CreatedAt is the value the P0-08 migration gives every legacy key
# (ApiKeyOwnerHashOnly, "UPDATE ApiKeys SET RevealedAt = CreatedAt").  CreatedBy is the key's owner on every build (the middleware
# reads it as the REST identity), so it needs no other column: ApprovedByUserId is nullable and the middleware does not read it.
_REST_KEY_INSERT_BASE = ("INSERT INTO ApiKeys (KeyHash, CompanyId, Name, Scopes, IsActive, RateLimitPerMinute, CreatedBy, CreatedAt{extra}) "
                         "VALUES (?, ?, ?, ?, 1, 1000, ?, ?{marks})")
_REST_KEY_PARAMS = ("keyHash", "companyId", "name", "scopes", "createdBy", "createdAt")


def rest_key_insert(table_columns):
    """The ApiKeys INSERT of the REST probe's key and the order of its bound parameters, for a table with ``table_columns``.

    Pure: no I/O.  -> ``(sql, names)``; ``names`` are the keys of the caller's value dict, in placeholder order.  Without a
    ``RevealedAt`` column the statement is byte-identical to the one the golden outputs were captured with; with it, the key is
    inserted revealed (``RevealedAt`` = the row's ``CreatedAt``)."""
    if "RevealedAt" in table_columns:
        return _REST_KEY_INSERT_BASE.format(extra=", RevealedAt", marks=", ?"), _REST_KEY_PARAMS + ("createdAt",)
    return _REST_KEY_INSERT_BASE.format(extra="", marks=""), _REST_KEY_PARAMS


def rest_output(ctx, g, ids, window, fixture_rows):
    cfg = ctx.cfg
    key = common.register_secret(secrets.token_urlsafe(32))
    secret = cfg.hmac_secret
    if not secret:
        raise common.ConfigError("no hmacSecret in sm-notes-env.json - the REST key cannot be hashed like the instance does")
    label = db.qa_label("restkey")
    created_at = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%d %H:%M:%S.%f")
    # The statement is chosen from the LIVE schema of the instance's ApiKeys table (db.columns = PRAGMA table_info through the
    # read-only path): a build whose table has RevealedAt (P0-08) needs a REVEALED key, every other build gets today's statement.
    sql, order = rest_key_insert(db.columns("ApiKeys"))
    values = {"keyHash": common.register_secret(hash_api_key(key, secret)), "companyId": ids.desk, "name": label,
              "scopes": "chore:read,onduty:read", "createdBy": g.admin_id, "createdAt": created_at}
    db.fixture_write(sql, tuple(values[name] for name in order), label=label)
    try:
        hdr = {"X-API-Key": key}
        rng = f"startDate={window.d(0)}&endDate={window.d(20)}&pageSize=100&includeRelated=true&includeCanceled=true"
        out = {}
        out["no_key_status"] = http_get(f"{ui.base()}/api/v1/chores?{rng}")[0]
        out["wrong_scope_status"] = http_get(f"{ui.base()}/api/v1/users", hdr)[0]       # key has no user:read
        for name, path in (("chores_list", f"/api/v1/chores?{rng}"), ("onduty_list", f"/api/v1/on-duty?{rng}")):
            st, raw, _ = http_get(ui.base() + path, hdr)
            out[name] = {"status": st, "body": json_or_text(raw)}
        cid, oid = fixture_rows["choreId"], fixture_rows["onDutyId"]
        for name, path in (("chore_get", f"/api/v1/chores/{cid}?includeRelated=true"), ("onduty_get", f"/api/v1/on-duty/{oid}?includeRelated=true"),
                           ("chore_get_missing", "/api/v1/chores/99999999")):
            st, raw, _ = http_get(ui.base() + path, hdr)
            out[name] = {"status": st, "body": json_or_text(raw)}
        return out
    finally:
        db.fixture_write("DELETE FROM ApiKeys WHERE Name = ?", (label,), label=label)


def personal_export_output(g, ids):
    ctx, page = g.login("owner2")
    resp = page.request.get(f"{ui.base()}/Owner/Hub/ExportUserData?userId={ids.subject}")
    body = json_or_text(resp.body())
    keys = sorted(body) if isinstance(body, dict) else None
    return {"status": resp.status, "contentType": resp.headers.get("content-type"), "contentDisposition": re.sub(r"\d{8}[_-]?\d{4,6}", "<stamp>", resp.headers.get("content-disposition", "")),
            "topLevelKeys": keys, "export": body}


def _managed_company(page):
    """(value, label) of the company the Owner is managing on the current page: the option carrying ``selected`` or - no cookie -
    the Owner's home desk (the option labelled "(Home)")."""
    return page.evaluate(r"""() => { const s = document.querySelector('form[action="/Owner/SelectCompany"] select'); if (!s) return null;
        const o = Array.from(s.options).find(x => x.hasAttribute('selected')) || Array.from(s.options).find(x => /\(Home\)/.test(x.text)) || s.options[s.selectedIndex];
        return [o.value, o.text.trim()]; }""")


def _select_company(page, company_id):
    """Owner company selector (cookie per browser context; 10 switches per 15 minutes per user): choosing an option submits the form
    and the app redirects to the Owner hub, so the Data lifecycle page is opened again afterwards. Returns the managed company label."""
    ui.goto(page, "/Owner/DataLifecycle")
    value, _label = _managed_company(page)
    if str(value) != str(company_id):
        with page.expect_navigation(wait_until="domcontentloaded"):
            page.locator('form[action="/Owner/SelectCompany"] select[name=companyId]').select_option(value=str(company_id))  # onchange submits
        page.wait_for_load_state("networkidle")
        ui.goto(page, "/Owner/DataLifecycle")
    value, label = _managed_company(page)
    if str(value) != str(company_id):
        raise RuntimeError(f"could not select company {company_id}; the page manages {value} ({label})")
    return label


_RE_ARCHIVE_SIZE = re.compile(r"((?:CSV|Re-importable): )\d[\d.,]* (?:B|KB|MB|GB)\b")


def neutralise(text):
    """Values in a page message that legitimately differ between two correct runs: the duration of a step (``Duration: 1.2s``) and the
    size of an archive zip in the creation message (``CSV: 2.23 KB, Re-importable: 1.42 KB``). The zip size moves by a few bytes from run
    to run: the deflated ``manifest.json`` holds the run's ``createdAt`` (7 fractional digits, trailing zeros dropped), so the compressed
    size of one and the same archive varied by 4 bytes over random ``createdAt`` values. What the baseline records of an archive is its
    CONTENT (entries, manifest, records, CSV lines), read from the zips themselves - not their byte size."""
    text = re.sub(r"Duration: [\d.]+s", "Duration: <s>", text)
    return _RE_ARCHIVE_SIZE.sub(r"\1<size>", text)


def _match_text(page, pattern, ms=4000):
    """First match of regex ``pattern`` in the visible page text (bounded condition wait for it to appear), whitespace collapsed and
    run-dependent values neutralised (``neutralise``); ``None`` when it never shows. TempData feedback is shown by the layout bridge."""
    ui.observe(page, "(p) => new RegExp(p).test(document.body.innerText)", arg=pattern, ms=ms)
    text = page.evaluate("(p) => { const m = document.body.innerText.replace(/\\s+/g, ' ').match(new RegExp(p)); return m ? m[0] : null; }", pattern)
    return neutralise(text) if text else None


def _messages(page):
    return page.evaluate("() => Array.from(document.querySelectorAll('.alert, [role=alert], .feedback-modal, .toast')).map(e => e.textContent.trim().replace(/\\s+/g, ' ').slice(0, 220)).filter(Boolean).slice(0, 4)")


def archive_dir():
    """The instance's ``Archives`` folder (content root of the published build) - the harness reads the zips from disk."""
    return os.path.join(common.load_config().raw["publishDir"], "Archives")


def _create_archive(page, cutoff, types):
    """Preview + Create archive on the Archive tab. ``types`` = subset of {Shifts, SwapRequests, TimeOff, Chores, OnDuty}.

    -> ``{previewCounts, createMessage, newFileNames, files: {csv: path|None, ndjson: path|None}}``. ``createMessage`` is the page's
    "Archive created successfully! CSV: <size>, Re-importable: <size>" / "Archive creation failed: ..." text (sizes neutralised), ``files``
    the zips the click added to the instance's ``Archives`` folder (the harness reads them from disk, not through the download handlers).
    History: plain e02fd55 hashed the NDJSON zip while its ZipArchive was still open, so on Windows every creation failed ("file in use")
    and no archive row was saved, although both zips were complete on disk. P0-ARC fixed that (``ArchiveService.GenerateNdjsonZipAsync``).
    A second defect then showed: the zips were named with the local clock while the Owner download handlers rebuild the file name from the
    UTC ``CreatedAt`` of the audit row, so on a machine whose zone is not UTC every download answered 404; P0-ARC fixed that too (the zip
    names are formatted from the stored UTC creation time). The committed baselines are captured on the golden build = e02fd55 + both
    fixes (``baselines.GOLDEN_BRANCH``), where the download handler answers 200 (recorded as ``downloadNdjsonStatus``)."""
    folder = archive_dir()
    before = set(os.listdir(folder)) if os.path.isdir(folder) else set()
    ui.goto(page, "/Owner/DataLifecycle")
    page.fill("#ArchiveCutoffDate", cutoff.isoformat())
    for cb in ("IncludeShifts", "IncludeSwapRequests", "IncludeTimeOff", "IncludeChores", "IncludeOnDuty"):
        want = cb[len("Include"):] in types
        box = page.locator(f"#{cb}")
        if box.is_checked() != want:
            box.check() if want else box.uncheck()
    preview_form = page.locator('form[action*="handler=Preview"]')
    with page.expect_navigation(wait_until="domcontentloaded"):
        preview_form.evaluate("f => f.requestSubmit()")
    page.wait_for_load_state("networkidle")
    counts = page.evaluate(r"""() => { const t = document.body.innerText.replace(/\s+/g, ' ');
        const m = t.match(/Preview Results (.*?) Total Records: (\d+)/); return m ? { counts: m[1], total: Number(m[2]) } : null; }""")
    create = page.locator('form[action*="handler=CreateArchive"]')
    box = create.locator("input[type=checkbox][name=ArchiveConfirmed]")
    if box.count():
        box.check()
    with page.expect_navigation(wait_until="domcontentloaded", timeout=120000):
        create.evaluate("f => f.requestSubmit()")
    page.wait_for_load_state("networkidle")
    # the success text holds decimal sizes ("CSV: 2.23 KB"), so it is matched whole, not up to the first full stop
    create_message = _match_text(page, r"Archive creation failed[^.]*\.?|Archive created successfully! CSV: \d[\d.,]* \w+, Re-importable: \d[\d.,]* \w+")
    new = sorted(set(os.listdir(folder)) - before) if os.path.isdir(folder) else []
    files = {"csv": next((os.path.join(folder, n) for n in new if n.startswith("archive_csv_")), None),
             "ndjson": next((os.path.join(folder, n) for n in new if n.startswith("archive_import_")), None)}
    return {"previewCounts": counts, "createMessage": create_message, "newFileNames": [re.sub(r"\d{8}_\d{6}", "<stamp>", n) for n in new], "files": files}


def _read_ndjson_zip(data):
    """-> (entry names, manifest dict, per-type summary with every record sorted) from a re-importable archive."""
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        names = sorted(z.namelist())
        manifest = json.loads(z.read("manifest.json"))
        records = []
        for line in z.read("data.ndjson").decode("utf-8").splitlines():
            if line.strip():
                records.append(json.loads(line))
    by_type = {}
    for r in records:
        by_type.setdefault(r.get("type"), []).append(r.get("data"))
    summary = {t: {"count": len(rows), "fields": sorted({k for row in rows for k in row}),
                   "rows": sorted(rows, key=lambda x: json.dumps(x, sort_keys=True, default=str))} for t, rows in by_type.items()}
    return names, manifest, summary


def _read_csv_zip(data):
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        out = {}
        for n in sorted(z.namelist()):
            raw = z.read(n).decode("utf-8-sig", "replace")
            lines = [ln for ln in raw.splitlines() if ln.strip()]
            out[n] = {"lines": len(lines), "header": lines[0] if lines else None}
        return out


def _read_file(path):
    with open(path, "rb") as f:
        return f.read()


def archive_export_output(g, ids, horizon):
    ctx, page = g.login("owner2")
    company = _select_company(page, ids.desk)
    flow = _create_archive(page, horizon, {"Shifts", "SwapRequests", "TimeOff", "Chores", "OnDuty"})
    files = flow.pop("files")
    out = {"managedCompany": company, "cutoff": horizon.isoformat(), "flow": flow,
           "downloadNdjsonStatus": page.request.get(f"{ui.base()}/Owner/DataLifecycle?handler=DownloadNdjson").status}
    if files["ndjson"]:
        names, manifest, summary = _read_ndjson_zip(_read_file(files["ndjson"]))
        out["ndjson"] = {"entries": names, "manifest": manifest, "records": summary}
    if files["csv"]:
        out["csv"] = _read_csv_zip(_read_file(files["csv"]))
    return out


def desk15_roundtrip_output(g, ids, horizon):
    """On-duty-only export of the Owner's own desk, then the UNMODIFIED file is offered to the validator (BV-18c)."""
    ctx, page = g.login("owner2")
    company = _select_company(page, OWNER_DESK)
    flow = _create_archive(page, horizon, {"OnDuty"})
    files = flow.pop("files")
    out = {"managedCompany": company, "flow": flow}
    if not files["ndjson"]:
        return out
    names, manifest, summary = _read_ndjson_zip(_read_file(files["ndjson"]))
    out["ndjson"] = {"entries": names, "manifest": manifest, "records": summary}
    out["validationOfUnmodifiedExport"] = _validate_upload(page, files["ndjson"])
    return out


def _validate_upload(page, zip_path):
    ui.goto(page, "/Owner/DataLifecycle?tab=import")
    page.locator("#import-tab").click()
    page.set_input_files("#UploadedArchive", zip_path)
    with page.expect_navigation(wait_until="domcontentloaded", timeout=120000):
        page.locator('form[action*="handler=ValidateArchive"]').evaluate("f => f.requestSubmit()")
    page.wait_for_load_state("networkidle")
    return {"result": _match_text(page, r"Archive validated successfully[^.]*\.?|Archive validation failed:[^.]*\.?|Validation (Passed|Failed)"),
            "messages": _messages(page), "importFormShown": page.locator('form[action*="handler=Import"]').count()}


def handmade_import_output(g, ids, window, horizon):
    """A hand-made archive (the exporter's manifest with PascalCase keys + one OnDuty line) validated and imported into desk 15."""
    owner_id = db.user_id("owner2")
    if g.ctx.cfg.environment is None:
        raise common.ConfigError("environment unknown")
    manifest = {"ArchiveId": 0, "CompanyName": db.scalar("SELECT Name FROM Companies WHERE Id = ?", (OWNER_DESK,)), "CompanyId": OWNER_DESK,
                "CutoffDate": horizon.isoformat(), "Types": ARCHIVE_TYPE_ONDUTY, "CreatedAt": "2026-01-01T00:00:00Z", "CreatedBy": owner_id,
                "RowCounts": {"OnDuty": 1}, "SchemaVersion": 1}
    inject = "QA-IMPORT-NOTE; outline: 4px dashed magenta"
    line = {"type": "OnDuty", "data": {"id": 900001, "userId": owner_id, "userEmail": "owner2@test", "createdByEmail": "owner2@test", "date": window.d(6),
                                       "type": "Hakam", "notes": inject, "createdBy": owner_id, "createdAt": "2026-01-01T00:00:00", "canceledAt": None, "canceledBy": None}}
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("manifest.json", json.dumps(manifest))
        z.writestr("data.ndjson", json.dumps(line) + "\n")
    path = os.path.join(common.evid_dir(), "p006_handmade_import.zip")
    with open(path, "wb") as f:
        f.write(buf.getvalue())

    ctx, page = g.login("owner2")
    company = _select_company(page, OWNER_DESK)
    before = db.table_digests()
    ui.goto(page, "/Owner/DataLifecycle?tab=import")
    page.locator("#import-tab").click()
    page.set_input_files("#UploadedArchive", path)
    with page.expect_navigation(wait_until="domcontentloaded", timeout=120000):
        page.locator('form[action*="handler=ValidateArchive"]').evaluate("f => f.requestSubmit()")
    page.wait_for_load_state("networkidle")
    after_validate = {"result": _match_text(page, r"Archive validated successfully[^.]*\.?|Archive validation failed:[^.]*\.?"), "messages": _messages(page)}
    imp = page.locator('form[action*="handler=Import"]')
    out = {"managedCompany": company, "afterValidate": after_validate, "importFormShown": imp.count()}
    if imp.count():
        with page.expect_navigation(wait_until="domcontentloaded", timeout=120000):
            imp.first.evaluate("f => f.requestSubmit()")
        page.wait_for_load_state("networkidle")
        out["afterImport"] = {"result": _match_text(page, r"Import completed! Inserted: \d+, Skipped: \d+, Failed: \d+|Import failed[^.]*\.?"), "messages": _messages(page)}
    after = db.table_digests()
    diff = db.diff_digests(before, after)
    out["dbDiff"] = {t: {"added": len(d["added"]), "removed": len(d["removed"]), "changed": len(d["changed"]),
                         "addedRows": db.rows_by_rowid(t, d["added"]) if t != "AuditLogs" else "<omitted>"} for t, d in diff.items()}
    # how the imported on-duty looks on the On-Call calendar (BV-18b: OnDuty.Notes reaches the style attribute)
    mctx, mp = g.login("moladmin_oren")
    ui.goto(mp, f"/Calendar/OnCall?Start={window.d(0)}")
    out["oncallChip"] = mp.evaluate("""(d) => Array.from(document.querySelectorAll('.excel-calendar__cell[data-date="' + d + '"] .excel-calendar__assignment')).map(a => ({
        style: a.getAttribute('style'), dataRoleColor: a.dataset.roleColor, outline: getComputedStyle(a).outlineStyle + ' ' + getComputedStyle(a).outlineWidth }))""", window.d(6))
    ui.goto_actor_page(mp, f"?Start={window.d(0)}&Mode=shift&Tab=0")
    out["cleanup"] = [scn.brief(ui.api_post(mp, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]}))
                      for r in db.q("SELECT Id FROM OnDuties WHERE Notes LIKE 'QA-IMPORT-NOTE%' AND CanceledAt IS NULL")]
    return out


# ----------------------------------------------------------------------------------------------------------------------
# entry point
# ----------------------------------------------------------------------------------------------------------------------
def capture(ctx, window):
    """-> the RAW outputs payload (the caller normalizes it and wraps it with its ``meta``)."""
    import golden_scenarios as gs
    g = gs.G(ctx, window)
    ids = g.ids
    horizon = snapshot_horizon(ctx.cfg)
    data = {"archiveCutoff": horizon.isoformat()}      # derived from the FROZEN snapshot: stable, so it stays literal
    try:
        _, admin = g.login("moladmin_oren")
        ui.goto_actor_page(admin, f"?Start={window.d(0)}&Mode=shift&Tab=0")
        fixtures = make_fixtures(admin, ids, window)
        data["fixtures"] = {k: v for k, v in fixtures.items() if k != "rows"}
        data["ics_feed"] = ics_output(g, ids, window)
        data["rest_v1"] = rest_output(ctx, g, ids, window, fixtures["rows"])
        data["personal_data_export"] = personal_export_output(g, ids)
        data["archive_export_desk1"] = archive_export_output(g, ids, horizon)
        data["archive_desk15"] = desk15_roundtrip_output(g, ids, horizon)
        data["import_handmade"] = handmade_import_output(g, ids, window, horizon)
    finally:
        g.close()
    return data


SECTION_FILES = (("ics_feed", "ics_feed.json"), ("rest_v1", "rest_v1.json"), ("personal_data_export", "personal_data_export.json"),
                 ("archive_export_desk1", "archive_export_desk1.json"), ("archive_desk15", "archive_desk15.json"),
                 ("import_handmade", "import_handmade.json"))


def write_files(folder, baseline):
    """``outputs.json`` (the compared index = the whole baseline) plus one readable file per section."""
    os.makedirs(folder, exist_ok=True)
    paths = [baselines.save_json(os.path.join(folder, "outputs.json"), baseline)]
    for key, name in SECTION_FILES:
        paths.append(baselines.save_json(os.path.join(folder, name), {"meta": baseline["meta"], "data": baseline["data"][key]}))
    return paths
