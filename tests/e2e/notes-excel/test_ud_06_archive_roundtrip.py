"""UD-06 (always on, owner decision C16 / R95): the app re-imports the archives it creates.

Always-on fix, so this test has no switch: it must be GREEN on the build with UD-06 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each, each on a FRESH copy).  It runs on the ISOLATED instance and its database only.

The bug (open-items C16, found by UD-03): ``ArchiveService`` writes ``manifest.json`` camelCase but ``ImportService`` read it case-sensitively,
so every archive the app made failed validation ("Archive is for '' (ID: 0)"); and once that was fixed the exporter still wrote no ``userEmail``
on TimeOffRequest, Chore and OnDuty records, which the importer needs, so those three types failed per record.

The real Owner -> Data lifecycle flow on desk 1 ("Tzafona": every kind of record), with the page's own forms and endpoints:

 create      Preview + Create archive (all five types, cutoff = the day after the frozen snapshot's last row) and DOWNLOAD the re-importable zip
             through ``?handler=DownloadNdjson``.  The downloaded bytes are the zip on disk (same SHA-256).  The manifest is the camelCase,
             indented manifest of before, ``rowCounts`` = the record counts = the rows the database holds for the desk; every record has exactly its
             keys in order, plus ``userEmail`` (the owner's e-mail from the Users table) on TimeOffRequest, Chore and OnDuty, and (C21, R108)
             ``jobTypeKey`` (the Name of the shift type's job type) last on every ShiftInstance, so the importer can tell AFTERNOON under Alhut
             from AFTERNOON under Tech: desk 1's molecule holds such keys twice and an import into it used to die before its first record.
 validate    the downloaded zip, UNMODIFIED, is uploaded on the Import tab: the result panel says "Validation Passed", the company matches, no
             missing user, the Import form is offered.  (RED: "Validation Failed ... Company mismatch: Archive is for '' (ID: 0) ...".)
 duplicates  imported into the same desk while its rows still exist (default policy, skip duplicates): nothing is inserted and every record is
             reported as the importer defines for a duplicate (a ShiftInstance, time-off, chore or on-duty row that already exists = Skipped;
             a ShiftAssignment whose ShiftInstance was skipped is not mapped = Failed; a record without an owner e-mail = Failed); the domain
             tables do not change.
 purge       the app's own Purge (typed confirmation, backup, hard delete of on-duty) removes the archived rows - the lifecycle the page is for.
 restore     the same zip is validated and imported again: every record that has an owner is Inserted, exactly the counts the importer defines
             (a ShiftAssignment with no user - an empty slot - has no ``userEmail`` and is Failed, as before); the restored rows are the
             archived ones (natural keys; the importer-mapped values are asserted; every other column that differs is RECORDED, not asserted).

Why the same desk: validation requires the manifest's company to be the one the Owner manages, so an unmodified archive can only be imported into
the desk it was taken from; the only way to import records (not duplicates) there is the purge-then-restore lifecycle above.
The purge button is rendered disabled on load (the page computes ``HasFreshArchive`` for its default cutoff, six months back), so the form is
submitted with ``requestSubmit()`` as the archive forms of ``output_probes`` are; the POST handler is the real one and checks the fresh archive
and the typed confirmation itself.

On a build without UD-06 the run stops after "validate" (nothing to import, nothing is purged) and lists everything that is wrong.  A failing
section is RECORDED and the run goes on.  No native dialogs, no uncaught page errors.  The probe DESTROYS and restores history of desk 1:
it refuses a copy that is not a fresh copy of the frozen snapshot, and it must never run before a baseline capture on the same copy.
Downloaded zips (personal data of the seeded personas) go to ``%TEMP%\\ud06-roundtrip\\<run id>\\`` only.
Evidence: ``<test>_evidence.json``.  Opt-in (``DEFAULT = False``): ``run_e2e.py --only "ud_06*"``.
"""
import hashlib
import io
import json
import os
import tempfile
import zipfile
from collections import Counter

import common
import db
import output_probes as op
import ui
from probe_kit import Section, check

TAGS = ("ud-06", "archive", "import", "security")
DEFAULT = False

DESK = 1
ALL_TYPES = {"Shifts", "SwapRequests", "TimeOff", "Chores", "OnDuty"}
TYPE_FLAGS = 31                                   # ArchiveDataTypes.All

MANIFEST_KEYS = ["archiveId", "companyName", "companyId", "cutoffDate", "types", "createdAt", "createdBy", "rowCounts", "schemaVersion"]
RECORD_KEYS = {                                   # the keys of ``data``, in the order the exporter writes them (userEmail = UD-06, jobTypeKey = C21)
    "ShiftInstance": ["id", "companyId", "shiftTypeKey", "workDate", "name", "staffingRequired", "updatedAt", "jobTypeKey"],
    "ShiftAssignment": ["id", "companyId", "shiftInstanceId", "userId", "userEmail", "traineeUserId", "traineeEmail", "createdAt"],
    "SwapRequest": ["id", "companyId", "fromAssignmentId", "toAssignmentId", "fromUserId", "toUserId", "status", "reason", "declineReason", "createdAt", "reviewedAt"],
    "TimeOffRequest": ["id", "companyId", "userId", "userEmail", "startDate", "endDate", "type", "reason", "status", "createdAt"],
    "Chore": ["id", "companyId", "userId", "userEmail", "date", "title", "notes", "createdBy", "createdAt", "canceledAt", "canceledBy"],
    "OnDuty": ["id", "userId", "userEmail", "date", "type", "notes", "createdBy", "createdAt", "canceledAt", "canceledBy"],
}
COUNT_KEY = {"ShiftInstance": "ShiftInstances", "ShiftAssignment": "ShiftAssignments", "SwapRequest": "SwapRequests", "TimeOffRequest": "TimeOffRequests",
             "Chore": "Chores", "OnDuty": "OnDuty"}
OWNED = ("TimeOffRequest", "Chore", "OnDuty")     # the three types UD-06 gives a userEmail

STATS_JS = r"""() => { const out = {};
  for (const card of document.querySelectorAll('.import-results .stat-card')) {
    const name = card.querySelector('.stat-header').textContent.trim();
    const n = cls => { const m = (card.querySelector('.' + cls) || {textContent: ''}).textContent.match(/\d+/); return m ? Number(m[0]) : null; };
    out[name] = { inserted: n('stat-inserted'), skipped: n('stat-skipped'), failed: n('stat-failed') };
  }
  return out; }"""
# the page's verdict for an accepted archive: ``output_probes._validate_upload`` returns the first of its alternatives that the page shows, and the
# Import tab shows the result panel's "Validation Passed" (the "Archive validated successfully" flash is not in the page after the redirect).
VALIDATED = ("Validation Passed", "Archive validated successfully")

VALIDATION_JS = r"""() => { const v = document.querySelector('.validation-results');
  if (!v) return null;
  const text = v.innerText.replace(/\s+/g, ' ').trim();
  return { failed: !!v.querySelector('.alert-danger'), passed: !!v.querySelector('.alert-success'), text: text.slice(0, 600),
           missingUsers: !!v.querySelector('.alert-warning'), importForm: !!v.querySelector('form[action*="handler=Import"]') }; }"""

# the columns the importer sets from the archive: asserted equal after the restore (every other column that differs is only recorded)
SNAPSHOTS = {
    "ShiftInstances": dict(
        sql="SELECT si.*, st.Key AS _typeKey, jt.Name AS _jobType FROM ShiftInstances si JOIN ShiftTypes st ON st.Id = si.ShiftTypeId "
            "LEFT JOIN JobTypes jt ON jt.Id = st.JobTypeId WHERE si.CompanyId = ? AND si.WorkDate < ? AND st.Key <> 'OFFLINE'",
        params=lambda cutoff: (DESK, cutoff),
        key=lambda r: (r["_jobType"], r["_typeKey"], r["WorkDate"]), mapped=("Name", "StaffingRequired"), skip=("Id", "UpdatedAt", "ShiftTypeId")),
    "ShiftAssignments": dict(
        sql="SELECT sa.*, si.WorkDate AS _workDate, st.Key AS _typeKey, jt.Name AS _jobType FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId "
            "JOIN ShiftTypes st ON st.Id = si.ShiftTypeId LEFT JOIN JobTypes jt ON jt.Id = st.JobTypeId "
            "WHERE sa.CompanyId = ? AND si.CompanyId = ? AND si.WorkDate < ? AND st.Key <> 'OFFLINE'",
        params=lambda cutoff: (DESK, DESK, cutoff),
        key=lambda r: (r["_jobType"], r["_typeKey"], r["_workDate"], r["UserId"], r["TraineeUserId"]), mapped=(), skip=("Id", "ShiftInstanceId")),
    "TimeOffRequests": dict(
        sql="SELECT * FROM TimeOffRequests WHERE CompanyId = ? AND EndDate < ?", params=lambda cutoff: (DESK, cutoff),
        key=lambda r: (r["UserId"], r["StartDate"], r["EndDate"]), mapped=("Reason", "Status"), skip=("Id",)),
    "Chores": dict(
        sql="SELECT c.* FROM Chores c JOIN Users u ON u.Id = c.UserId WHERE c.CompanyId = ? AND c.Date < ? AND u.CompanyId = ?",
        params=lambda cutoff: (DESK, cutoff, DESK),
        key=lambda r: (r["UserId"], r["Date"], r["Title"]), mapped=("_cancelled",), skip=("Id",)),
    "OnDuties": dict(
        sql="SELECT od.* FROM OnDuties od JOIN Users u ON u.Id = od.UserId WHERE u.CompanyId = ? AND od.Date < ?", params=lambda cutoff: (DESK, cutoff),
        key=lambda r: (r["UserId"], r["Date"], r["Type"]), mapped=("Notes", "_cancelled"), skip=("Id",)),
}


# ----------------------------------------------------------------------------------------------------------------------
# archive reading (independent of the app)
# ----------------------------------------------------------------------------------------------------------------------
def read_archive(data):
    """-> ``(entry names, manifest text, manifest dict, [(type, data dict)])`` of a re-importable zip; JSON key order is kept."""
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        names = z.namelist()
        manifest_text = z.read("manifest.json").decode("utf-8")
        lines = z.read("data.ndjson").decode("utf-8").splitlines()
    records = []
    for line in lines:
        if line.strip():
            rec = json.loads(line)
            records.append((rec["type"], rec["data"]))
    return names, manifest_text, json.loads(manifest_text), records


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def email_of(user_id):
    rows = db.q("SELECT Email FROM Users WHERE Id = ?", (user_id,))
    return rows[0]["Email"] if rows else None


def job_type_of_instance(instance_id):
    """The Name of the job type of the shift type a ShiftInstance points at (None = the shift type has no job type): what ``jobTypeKey`` must say."""
    rows = db.q("SELECT jt.Name AS Name FROM ShiftInstances si JOIN ShiftTypes st ON st.Id = si.ShiftTypeId "
                "LEFT JOIN JobTypes jt ON jt.Id = st.JobTypeId WHERE si.Id = ?", (instance_id,))
    return rows[0]["Name"] if rows else None


def db_counts(cutoff):
    """What the database holds for desk 1 before the cutoff, by the archive's own rules (tenant filter, the user join of chores and on-duty,
    OFFLINE shifts left out) - written independently of the app's code."""
    c = cutoff
    return {
        "ShiftInstances": db.scalar("SELECT COUNT(*) FROM ShiftInstances si JOIN ShiftTypes st ON st.Id = si.ShiftTypeId "
                                    "WHERE si.CompanyId = ? AND si.WorkDate < ? AND st.Key <> 'OFFLINE'", (DESK, c)),
        "ShiftAssignments": db.scalar("SELECT COUNT(*) FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId "
                                      "JOIN ShiftTypes st ON st.Id = si.ShiftTypeId "
                                      "WHERE sa.CompanyId = ? AND si.CompanyId = ? AND si.WorkDate < ? AND st.Key <> 'OFFLINE'", (DESK, DESK, c)),
        "SwapRequests": db.scalar("SELECT COUNT(*) FROM SwapRequests sr JOIN ShiftAssignments sa ON sa.Id = sr.FromAssignmentId "
                                  "JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE sr.CompanyId = ? AND si.WorkDate < ?", (DESK, c)),
        "TimeOffRequests": db.scalar("SELECT COUNT(*) FROM TimeOffRequests WHERE CompanyId = ? AND EndDate < ?", (DESK, c)),
        "Chores": db.scalar("SELECT COUNT(*) FROM Chores c JOIN Users u ON u.Id = c.UserId WHERE c.CompanyId = ? AND c.Date < ? AND u.CompanyId = ?", (DESK, c, DESK)),
        "OnDuty": db.scalar("SELECT COUNT(*) FROM OnDuties od JOIN Users u ON u.Id = od.UserId WHERE u.CompanyId = ? AND od.Date < ?", (DESK, c)),
        "OfflineShifts": db.scalar("SELECT COUNT(*) FROM ShiftInstances si JOIN ShiftTypes st ON st.Id = si.ShiftTypeId "
                                   "WHERE si.CompanyId = ? AND si.WorkDate < ? AND st.Key = 'OFFLINE'", (DESK, c)),
    }


def snapshot(cutoff):
    """The archived rows of desk 1 as they are in the database now: ``{table: [row dict]}`` (plus ``_cancelled`` = CanceledAt is set)."""
    out = {}
    for table, spec in SNAPSHOTS.items():
        rows = db.q(spec["sql"], spec["params"](cutoff))
        for r in rows:
            r["_cancelled"] = r.get("CanceledAt") is not None
        out[table] = rows
    return out


def assert_fresh_copy(cfg):
    """The probe purges and restores desk 1's history: it runs on an UNTOUCHED copy of the frozen snapshot only (same row counts as the snapshot)."""
    src = cfg.raw.get("sourceDb")
    if not src or not os.path.exists(src):
        raise common.ConfigError(f"cannot verify the copy is fresh: the source snapshot {src!r} is not readable")
    drift = {}
    for t in ("Users", "Companies", "ShiftInstances", "ShiftAssignments", "Chores", "OnDuties", "TimeOffRequests", "SwapRequests", "CalendarDayNotes"):
        was = db.immutable_scalar(src, f'SELECT COUNT(*) FROM "{t}"')
        now = db.scalar(f'SELECT COUNT(*) FROM "{t}"', ())
        if was != now:
            drift[t] = (was, now)
    if drift:
        raise common.ConfigError(f"the isolated DB is not a fresh copy of the frozen snapshot (table: snapshot -> now) {drift}: restart with run_isolated.ps1 (no -KeepDb)")


# ----------------------------------------------------------------------------------------------------------------------
# what the importer does with a record (read from ImportService; used to PREDICT the page's counts)
# ----------------------------------------------------------------------------------------------------------------------
def predict(records, existing):
    """The per-type ``{inserted, skipped, failed}`` the importer reports for ``records`` (skip duplicates, nobody missing).

    ``existing`` = the rows that are already in the desk when the import starts (``True``: all of them: the duplicates import; ``False``: none).
    A record without an owner e-mail fails (the importer reads ``userEmail`` of every ShiftAssignment, TimeOffRequest, Chore and OnDuty record,
    and a null one throws inside the record's own try/catch); a duplicate of an existing row is skipped, and so is the second of two records with
    the same natural key; a ShiftAssignment whose ShiftInstance was not inserted is never mapped and fails."""
    out = {t: {"inserted": 0, "skipped": 0, "failed": 0} for t in {t for t, _ in records}}
    seen = set()
    inserted_instances = set()
    for t, d in records:
        bucket = out[t]
        email = (d.get("userEmail") or "").lower() or None
        if t == "ShiftInstance":
            job_type = d.get("jobTypeKey")                  # C21: the shift type is (job type, key); a null job type is a shift type that has none
            key = (t, job_type.lower() if isinstance(job_type, str) else None, d["shiftTypeKey"].lower(), d["workDate"])
            if existing or key in seen:
                bucket["skipped"] += 1
            else:
                seen.add(key)
                inserted_instances.add(d["id"])
                bucket["inserted"] += 1
        elif t == "ShiftAssignment":
            key = (t, d["shiftInstanceId"], email)
            if d["shiftInstanceId"] not in inserted_instances or email is None:
                bucket["failed"] += 1
            elif key in seen:
                bucket["skipped"] += 1
            else:
                seen.add(key)
                bucket["inserted"] += 1
        elif t in OWNED:
            natural = {"TimeOffRequest": (d.get("startDate"), d.get("endDate")), "Chore": (d.get("date"), d.get("title")),
                       "OnDuty": (d.get("date"), d.get("type"))}[t]
            key = (t, email) + natural
            if email is None:
                bucket["failed"] += 1
            elif existing or key in seen:
                bucket["skipped"] += 1
            else:
                seen.add(key)
                bucket["inserted"] += 1
        else:
            raise RuntimeError(f"predict(): no rule for a {t} record (desk 1 holds none; extend the probe)")
    return out


def stats_problems(label, got, want):
    """Differences between the page's stat cards and the prediction (exact numbers per type; the same set of types)."""
    problems = []
    if sorted(got) != sorted(want):
        problems.append(f"{label}: the page reports the types {sorted(got)}, expected {sorted(want)}")
    for t in sorted(set(got) & set(want)):
        if got[t] != want[t]:
            problems.append(f"{label}: {t} is {got[t]}, expected {want[t]}")
    return problems


# ----------------------------------------------------------------------------------------------------------------------
# page flows
# ----------------------------------------------------------------------------------------------------------------------
def validate_upload(page, zip_path):
    """The Import tab: upload ``zip_path``, press Validate. -> the page's own verdict (``output_probes._validate_upload`` plus the result panel)."""
    out = op._validate_upload(page, zip_path)
    out["panel"] = page.evaluate(VALIDATION_JS)
    return out


def import_via_page(page):
    """Press Import on the validated archive (default conflict policy: skip duplicates) -> the page's message and its per-type stat cards."""
    form = page.locator('form[action*="handler=Import"]')
    if not form.count():
        return None
    with page.expect_navigation(wait_until="domcontentloaded", timeout=180000):
        form.first.evaluate("f => f.requestSubmit()")
    page.wait_for_load_state("networkidle")
    result = op._match_text(page, r"Import completed! Inserted: \d+, Skipped: \d+, Failed: \d+|Import failed[^.]*\.?")
    return {"result": result, "stats": page.evaluate(STATS_JS), "messages": op._messages(page)}


def purge_via_page(page, cutoff, company_name):
    """The Purge tab, the page's own form: this cutoff, all five types, archive confirmed, typed confirmation, hard delete of on-duty."""
    ui.goto(page, "/Owner/DataLifecycle?tab=purge")
    page.locator("#purge-tab").click()
    form = page.locator('form[action*="handler=Purge"]')
    form.locator("input[name=PurgeCutoffDate]").fill(cutoff.isoformat())
    for name in ("PurgeShifts", "PurgeSwapRequests", "PurgeTimeOff", "PurgeChores", "PurgeOnDuty", "ArchiveConfirmed", "HardDeleteOnDuty"):
        form.locator(f"input[type=checkbox][name={name}]").check()
    form.locator("input[name=TypedConfirmation]").fill(f"DELETE {company_name.upper()} BEFORE {cutoff.isoformat()}")
    with page.expect_navigation(wait_until="domcontentloaded", timeout=180000):
        form.evaluate("f => f.requestSubmit()")
    page.wait_for_load_state("networkidle")
    return {"result": op._match_text(page, r"Purge completed! Deleted \d+ records|Purge failed[^.]*\.?"), "messages": op._messages(page)}


# ----------------------------------------------------------------------------------------------------------------------
# the probe
# ----------------------------------------------------------------------------------------------------------------------
def run(ctx):
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    assert_fresh_copy(ctx.cfg)
    problems, page_errors, dialogs = [], [], []
    horizon = op.snapshot_horizon(ctx.cfg)
    run_id = os.path.basename(common.evid_dir())
    scratch = os.path.join(os.environ.get("TEMP") or tempfile.gettempdir(), "ud06-roundtrip" + common.SPEC.suffix, run_id)   # HX-04: per lane (lane 1: unchanged)
    os.makedirs(scratch, exist_ok=True)
    ev = {"build": ctx.cfg.build_sha, "desk": DESK, "cutoff": horizon.isoformat(), "scratch": scratch}
    context, page = ctx.login(common.OWNER_PERSONA)
    page.on("pageerror", lambda e: page_errors.append(str(e)))
    page.on("dialog", lambda d: (dialogs.append(f"{d.type}: {d.message}"), d.dismiss()))
    try:
        expected_db = db_counts(horizon)
        ev["dbBefore"] = expected_db
        company = op._select_company(page, DESK)
        company_name = db.scalar("SELECT Name FROM Companies WHERE Id = ?", (DESK,))
        records, zip_path = [], None

        # ------------------------------------------------------------------------------------------ create + download
        with Section(problems, "create"):
            flow = op._create_archive(page, horizon, ALL_TYPES)
            files = flow.pop("files")
            ev["create"] = {"managedCompany": company, "flow": flow}
            check(problems, flow["createMessage"] and flow["createMessage"].startswith("Archive created successfully!"),
                  f"create: the page answered {flow['createMessage']!r}")
            check(problems, files["ndjson"] and files["csv"], f"create: the instance wrote {files}")
            on_disk = op._read_file(files["ndjson"])
            resp = page.request.get(f"{ui.base()}/Owner/DataLifecycle?handler=DownloadNdjson")
            body = resp.body()
            disposition = resp.headers.get("content-disposition", "")
            ev["create"]["download"] = {"status": resp.status, "contentType": resp.headers.get("content-type"), "bytes": len(body), "sha256": sha256(body),
                                        "onDiskSha256": sha256(on_disk), "contentDisposition": disposition}
            check(problems, resp.status == 200 and resp.headers.get("content-type", "").startswith("application/zip"),
                  f"create: the NDJSON download answered {resp.status} {resp.headers.get('content-type')}")
            check(problems, body == on_disk, "create: the downloaded zip is not the zip the instance wrote")
            check(problems, "archive_import_%d_" % DESK in disposition, f"create: the download is named {disposition!r}")
            zip_path = os.path.join(scratch, f"ud06_download_{DESK}.zip")
            with open(zip_path, "wb") as f:
                f.write(body)

            names, manifest_text, manifest, records = read_archive(body)
            counts = Counter(t for t, _ in records)
            ev["create"]["entries"] = sorted(names)
            ev["create"]["manifest"] = {k: manifest[k] for k in manifest if k not in ("createdAt",)}
            ev["create"]["recordCounts"] = dict(counts)
            check(problems, sorted(names) == ["data.ndjson", "manifest.json"], f"create: the zip holds {names}")
            check(problems, list(manifest) == MANIFEST_KEYS, f"create: the manifest keys are {list(manifest)}")
            check(problems, manifest_text.startswith('{\n  "archiveId"') or manifest_text.startswith('{\r\n  "archiveId"'),
                  "create: the manifest is no longer the indented camelCase text of before")
            check(problems, manifest.get("companyId") == DESK and manifest.get("companyName") == company_name
                  and manifest.get("cutoffDate") == horizon.isoformat() and manifest.get("types") == TYPE_FLAGS and manifest.get("schemaVersion") == 1,
                  f"create: the manifest says {manifest}")
            rc = manifest.get("rowCounts", {})
            check(problems, {COUNT_KEY[t]: n for t, n in counts.items()} == {k: v for k, v in rc.items() if k in COUNT_KEY.values() and v},
                  f"create: manifest rowCounts {rc} differ from the records {dict(counts)}")
            for key in ("ShiftInstances", "ShiftAssignments", "TimeOffRequests", "Chores", "OnDuty"):
                check(problems, rc.get(key) == expected_db[key], f"create: rowCounts[{key}] = {rc.get(key)}, the database holds {expected_db[key]}")
            check(problems, set(counts) >= set(OWNED) | {"ShiftInstance", "ShiftAssignment"},
                  f"create: desk 1 must archive shifts, assignments, time-off, chores and on-duty; the zip holds {dict(counts)}")

            bad_keys, no_email, wrong_email = Counter(), Counter(), Counter()
            with_email, null_email = Counter(), Counter()
            for t, d in records:
                if list(d) != RECORD_KEYS[t]:
                    bad_keys[t] += 1
                if t in OWNED or t == "ShiftAssignment":
                    if "userEmail" not in d:
                        no_email[t] += 1
                    elif d["userEmail"] is None:
                        null_email[t] += 1
                        if d.get("userId") is not None and t in OWNED:
                            wrong_email[t] += 1
                    else:
                        with_email[t] += 1
                        if d["userEmail"] != email_of(d["userId"]):
                            wrong_email[t] += 1
            ev["create"]["userEmail"] = {"present": dict(with_email), "null": dict(null_email), "missing": dict(no_email), "wrong": dict(wrong_email)}
            wrong_job_type = [d["id"] for t, d in records if t == "ShiftInstance" and d.get("jobTypeKey") != job_type_of_instance(d["id"])]
            ev["create"]["jobTypeKey"] = {"shiftInstanceRecords": counts["ShiftInstance"], "wrong": wrong_job_type[:20]}
            check(problems, not wrong_job_type, f"create: ShiftInstance records whose jobTypeKey is not the Name of their shift type's job type (ids): {wrong_job_type[:10]}")
            check(problems, not bad_keys, f"create: records whose keys are not exactly {RECORD_KEYS} in order: {dict(bad_keys)}")
            check(problems, not no_email, f"create: records without a userEmail key (TimeOffRequest, Chore, OnDuty must carry the owner's e-mail): {dict(no_email)}")
            check(problems, not wrong_email, f"create: userEmail is not the owner's e-mail from the Users table: {dict(wrong_email)}")
            check(problems, all(with_email[t] == counts[t] for t in OWNED), f"create: every TimeOffRequest, Chore and OnDuty record needs an owner e-mail: {dict(with_email)} of {dict(counts)}")
            check(problems, null_email["ShiftAssignment"] == sum(1 for t, d in records if t == "ShiftAssignment" and d["userId"] is None),
                  "create: a ShiftAssignment has a null userEmail although it has a user")

        # ------------------------------------------------------------------------------------------ validate the unmodified download
        validated = False
        with Section(problems, "validate"):
            verdict = validate_upload(page, zip_path)
            ev["validate"] = verdict
            panel = verdict.get("panel") or {}
            validated = bool(check(problems, (verdict["result"] or "").startswith(VALIDATED),
                                   f"validate: the unmodified download is not accepted; the page says {verdict['result']!r} / {panel.get('text')!r}"))
            check(problems, verdict["importFormShown"] == 1 and panel.get("importForm"), f"validate: the Import form is not offered ({verdict['importFormShown']})")
            check(problems, panel.get("passed") and not panel.get("failed") and "Company mismatch" not in (panel.get("text") or "")
                  and not panel.get("missingUsers"), f"validate: the result panel says {panel}")
            check(problems, company_name in (panel.get("text") or ""), f"validate: the panel does not show the archive's company {company_name!r}: {panel.get('text')!r}")
            ui.shot(page, "ud_06_validated")
        validated = validated and not problems

        if not validated:
            ev["stoppedAfter"] = "validate: the archive is not accepted, so there is nothing to import and nothing is purged"
        else:
            # -------------------------------------------------------------------------------------- duplicates: same desk, rows still there
            with Section(problems, "duplicates"):
                before = db.table_digests()
                result = import_via_page(page)
                ev["duplicates"] = result
                check(problems, result is not None, "duplicates: no Import form after the validation")
                if result:
                    want = predict(records, existing=True)
                    ev["duplicates"]["predicted"] = want
                    check(problems, (result["result"] or "").startswith("Import completed!"), f"duplicates: the page says {result['result']!r}")
                    problems.extend(stats_problems("duplicates", result["stats"], want))
                    check(problems, sum(v["inserted"] for v in result["stats"].values()) == 0, f"duplicates: records were inserted: {result['stats']}")
                diff = db.diff_digests(before, db.table_digests())
                ev["duplicates"]["dbDiff"] = {t: {k: len(v) for k, v in d.items()} for t, d in diff.items()}
                check(problems, not diff, f"duplicates: importing duplicates changed the database: {ev['duplicates']['dbDiff']}")
                ui.shot(page, "ud_06_duplicates")

            # -------------------------------------------------------------------------------------- the lifecycle: purge, then restore
            archived = snapshot(horizon.isoformat())
            ev["archivedRows"] = {t: len(r) for t, r in archived.items()}
            purged = False
            with Section(problems, "purge"):
                res = purge_via_page(page, horizon, company_name)
                ev["purge"] = res
                purged = bool(check(problems, (res["result"] or "").startswith("Purge completed!"), f"purge: the page says {res['result']!r} {res['messages']}"))
                left = db_counts(horizon)
                ev["dbAfterPurge"] = left
                check(problems, all(left[k] == 0 for k in ("ShiftInstances", "ShiftAssignments", "TimeOffRequests", "Chores", "OnDuty")),
                      f"purge: rows of the archived scope are still there: {left}")
                ui.shot(page, "ud_06_purged")

            if purged:
                with Section(problems, "restore"):
                    verdict = validate_upload(page, zip_path)
                    ev["restoreValidate"] = verdict
                    check(problems, (verdict["result"] or "").startswith(VALIDATED) and verdict["importFormShown"] == 1,
                          f"restore: the archive is not accepted after the purge: {verdict['result']!r}")
                    result = import_via_page(page)
                    ev["restore"] = result
                    check(problems, result is not None, "restore: no Import form after the validation")
                    if result:
                        want = predict(records, existing=False)
                        ev["restore"]["predicted"] = want
                        check(problems, (result["result"] or "").startswith("Import completed!"), f"restore: the page says {result['result']!r}")
                        problems.extend(stats_problems("restore", result["stats"], want))
                        for t in ("ShiftInstance", "TimeOffRequest", "Chore", "OnDuty"):
                            check(problems, result["stats"].get(t, {}).get("failed") == 0 and result["stats"].get(t, {}).get("inserted") == Counter(x for x, _ in records)[t],
                                  f"restore: every {t} record must be inserted: {result['stats'].get(t)}")
                        check(problems, result["stats"].get("ShiftAssignment", {}).get("inserted", 0) > 0,
                              f"restore: no ShiftAssignment was inserted: {result['stats'].get('ShiftAssignment')}")
                    ui.shot(page, "ud_06_restored")

                    # the restored rows are the archived ones
                    now = snapshot(horizon.isoformat())
                    ev["restoredRows"] = {t: len(r) for t, r in now.items()}
                    fidelity = {}
                    for table, spec in SNAPSHOTS.items():
                        was_rows, now_rows = archived[table], now[table]
                        key = spec["key"]
                        want_keys = Counter(key(r) for r in was_rows if table != "ShiftAssignments" or r["UserId"] is not None)
                        got_keys = Counter(key(r) for r in now_rows)
                        check(problems, want_keys == got_keys,
                              f"restore: {table}: the archived rows (that have an owner) and the restored rows differ: lost {dict(want_keys - got_keys)}, extra {dict(got_keys - want_keys)}")
                        by_key = {key(r): r for r in now_rows}
                        differing, mapped_wrong = Counter(), Counter()
                        for r in was_rows:
                            back = by_key.get(key(r))
                            if back is None:
                                continue
                            for col in r:
                                if col in spec["skip"] or col.startswith("_") and col != "_cancelled":
                                    continue
                                if r[col] != back.get(col):
                                    differing[col] += 1
                                    if col in spec["mapped"]:
                                        mapped_wrong[col] += 1
                            if "_cancelled" in spec["mapped"] and r["_cancelled"] != back["_cancelled"]:
                                mapped_wrong["_cancelled"] += 1
                        check(problems, not mapped_wrong, f"restore: {table}: values the importer maps differ after the restore: {dict(mapped_wrong)}")
                        fidelity[table] = {"archivedRows": len(was_rows), "restoredRows": len(now_rows),
                                           "notRestoredBecauseNoOwner": sum(1 for r in was_rows if table == "ShiftAssignments" and r["UserId"] is None),
                                           "columnsThatDifferAfterTheRestore (recorded, not asserted)": dict(differing)}
                    ev["fidelity"] = fidelity
    finally:
        ctx.close_context(context, "close owner")
        if page_errors:
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
        if dialogs:
            problems.append(f"{len(dialogs)} native dialog(s): {dialogs[:3]!r}")
        ev["pageErrors"], ev["dialogs"], ev["problems"] = page_errors[:10], dialogs[:10], problems
        ctx.save("evidence", ev)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "problems": 0, "created": ev["create"]["recordCounts"], "restore": (ev.get("restore") or {}).get("stats")}
