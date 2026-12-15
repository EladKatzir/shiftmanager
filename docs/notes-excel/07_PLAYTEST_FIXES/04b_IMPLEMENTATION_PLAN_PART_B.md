# Playtest fixes (O1–O9) Implementation Plan — Part B

> Continuation of `04_IMPLEMENTATION_PLAN.md` (Part A: header, Global Constraints, Review Focus, §0 dispatch, §1 planner decisions PD-1…PD-9, §2 tasks PT-00…PT-26). Part A's Global Constraints and Review Focus apply to every task here. Split only because one file passed ~120 KB.

Part B: §2 (cont.) tasks PT-27…PT-40 · §3 owner questions Q1…Q35 · §4 sweep N1–N12, VACUUM, audit-capture risks · §5 traceability · §6 execution waves.

---

## 2. Tasks (continued)

### PT-27 — Housekeeping engine: monthly zip of audit and API logs, verified before delete (R170, R171 rows 1–2, survey A1–A4)

- **Owner items:** R170 (audit: current + previous month in the DB, older zipped, verified before delete), R171 (ApiRequestLogs, EmailApiLogs, GriffinApiLogs the same), survey A2 (dead `CleanupOldLogsAsync(90)`), A3 (365-day raw delete without archive), A4 (telemetry cleanup piggy-backs on the notification job); PD-9. **Size:** L. **Switch:** Q1 (recommended: own config `Housekeeping:Mode` = `Off | DryRun | Apply`, shipped `DryRun`; the owner flips to `Apply` after reading the first dry-run report). **Security review:** **Opus** (deletes legacy rows, writes files with personal data, new download endpoint). **Lane 2:** yes (Owner page). **Depends:** PT-22 merged (audit rows of the run use the new entry); PT-26 not required. **Blocked by:** Q25, Q26 (defaults below are applied if the owner approves the plan without changing them). **Protected:** legacy data deletion — authorised by R170/R171 for exactly these tables, only after verification; `ArchiveCreated` rows are never deleted (they index the existing Owner archives, `Services/ArchiveService.cs:212, 238` ✔).
- **Root cause / current state (✔):** `Services/DatabaseBackupService.cs:88` calls `CleanupOldAuditLogsAsync` after the nightly backup; `:264-289` runs `DELETE FROM AuditLogs WHERE Timestamp < @cutoff` (`AuditLog:RetentionDays`, default 365) with a comment claiming anonymisation it does not do; `EmailApiLogService.cs:140` / `GriffinApiLogService.cs:132` ⚑ cleanups never called; `DailyNotificationJob.cs:115` ⚑ telemetry 30-day cleanup; `ApiRequestLogs` no cleanup (survey A1).
- **Design:**
  - `Services/Housekeeping/IMonthlyArchiver.cs` + `MonthlyArchiver.cs`: `Task<ArchiveMonthResult> ArchiveMonthAsync(HousekeepingTable table, int year, int month, HousekeepingMode mode, CancellationToken ct)`. Steps per (table, month): select ids in `[monthStartUtc, nextMonthStartUtc)` (`IgnoreQueryFilters`, `// SECURITY-AUDITED:` bounded by table + time window, system job, no tenant context); stream rows ordered by id to `rows.jsonl` in a temp file next to the target; write `manifest.json` (PD-9); zip to `<target>.tmp`, fsync, atomic rename to `<yyyy-MM>.zip`; reopen + verify (count, min/max id, SHA-256); only then (Apply mode) delete exactly those ids in batches of 1,000 in one transaction per batch; re-run safe (PD-9 restart rule). DryRun: writes the zip and verifies, deletes nothing, reports counts.
  - `Services/Housekeeping/HousekeepingTable.cs`: enum + per-table descriptor (timestamp column, exclusions): `AuditLogs` (`Timestamp`, excludes `Action == "ArchiveCreated"`), `ApiRequestLogs`, `EmailApiLogs`, `GriffinApiLogs` (their timestamp columns ⚑ read the models), later PT-28 adds revisions; `RoleAssignmentAudits` / `ProfileChangeAudits` only if Q30 = yes.
  - `Services/Housekeeping/DataHousekeepingJob.cs : BackgroundService` — one nightly run at `Housekeeping:RunAt` (default `03:30`, after the 03:00 backup), on the 1st..7th of a month archives every month older than the previous month (catch-up after downtime), runs the 30-day telemetry cleanup (moved from `DailyNotificationJob`, which keeps nothing of it) and writes one `AuditLogs` row `HousekeepingRun` with counts per table (`LogSystemActionAsync`).
  - Removes `CleanupOldAuditLogsAsync` and its call; `AuditLog:RetentionDays` is no longer read (Q26: retired; RUNBOOK + `appsettings` comment say so).
  - Root: `Housekeeping:ArchiveDirectory` (default `<ContentRoot>\Archives\housekeeping`, next to the existing `Archives\` of `ArchiveService.cs:168` ✔).
  - `Pages/Owner/Housekeeping.cshtml(.cs)` (`[Authorize(Policy = "Grant:AdminAccess")]`, linked from the System hub next to `Nav2_DataLifecycle`, `NavRegistry.cs:127` ⚑): mode, last run, per-table rows in DB / oldest row date, list of zips (table, month, rows, size, sha256) with download (`OnGetDownloadAsync(string table, string month)` — table from the enum, month `^\d{4}-\d{2}$`, path built server-side, never from the request string; audit `HousekeepingArchiveDownloaded`), disk free / DB size / Backups size / Archives size, a "Run dry-run now" button (antiforgery; audit row).
  - `ShiftHistory` (`Pages/Api/Calendar/ShiftHistory.cshtml.cs`): when the requested range starts before the oldest kept audit row, the response carries `olderArchived: true` and the popover shows "Older history is in the monthly archive" (resx `ShiftHistory_OlderArchived`).
- **Files:** Create the files above + `ShiftManager.Tests/UnitTests/Services/Housekeeping/MonthlyArchiverTests.cs`, `MonthlyArchiverCrashSafetyTests.cs`, `DataHousekeepingJobTests.cs`, `ShiftManager.Tests/UnitTests/Pages/OwnerHousekeepingPageTests.cs`, `ShiftManager.Tests/UnitTests/Pages/ShiftHistoryOlderArchivedTests.cs`. Modify `Services/DatabaseBackupService.cs`, `Services/DailyNotificationJob.cs`, `Program.cs` (DI + hosted service), `Services/Navigation/NavRegistry.cs`, `appsettings.json` (section `Housekeeping`: `Mode`, `RunAt`, `ArchiveDirectory`), resx.
- **Interfaces:** Produces `HousekeepingTable`, `HousekeepingMode`, `public sealed record ArchiveMonthResult(HousekeepingTable Table, string Month, int Rows, string? ZipPath, bool Verified, int Deleted, string? Error)`, `IMonthlyArchiver.ArchiveMonthAsync(...)`, `IMonthlyArchiver.ListArchivesAsync()`; PT-28 adds tables through the same descriptor.
- **Steps:**
  - [ ] RED `MonthlyArchiverTests` (real SQLite + temp dir): 3 months of audit rows → archive the oldest: zip exists, manifest count/sha correct, rows of that month deleted (Apply), other months untouched, `ArchiveCreated` rows of that month kept; DryRun deletes nothing; current + previous month never selected by the job.
  - [ ] RED `MonthlyArchiverCrashSafetyTests`: verification failure (tamper the zip between write and verify via a test hook) → no delete, zip renamed `.bad-*`; a re-run after a "crash" between zip and delete reuses the verified zip and deletes once; a re-run with rows added to the month since → zip rewritten, not mixed; rows inserted DURING the run with a later id are not deleted (delete by the selected id set only).
  - [ ] RED `DataHousekeepingJobTests`: catch-up of 3 missed months; telemetry cleanup runs from this job and no longer from `DailyNotificationJob`; `Mode=Off` does nothing; one `HousekeepingRun` row.
  - [ ] RED page tests (AdminAccess only; download path traversal `..\` and an unknown table → 400; audit row on download).
  - [ ] FAIL → implement → GREEN → full suite → commit `feat(housekeeping): PT-27 - monthly zip of audit and API logs, verified before delete (R170/R171)`.
- **Acceptance:** with `Apply`, after the run the DB keeps current + previous month of the four tables (+ all `ArchiveCreated`); every removed row is in exactly one verified zip; the Owner page lists and serves them.
- **Browser proof (lane 2, scratch copy with back-dated rows inserted by `pt_kit`):** Owner page → dry-run → counts; switch config to `Apply` (lane-2 appsettings override), run → zips listed, download one, open it (rows.jsonl line count = manifest).

---

### PT-28 — Read notifications after 90 days; note/free-text revisions keep 20 + 90 days, older zipped (R171 rows 3–4, survey A5–A6)

- **Owner items:** R171 (read notifications deleted after 90 days, unread kept; revisions keep the last 20 per note + all of the last 90 days, older zipped monthly). **Size:** M. **Switch:** same as PT-27 (`Housekeeping:Mode`). **Security review:** **Opus** (deletion, note text in zips). **Lane 2:** no (tests; PT-27's proof covers the page). **Depends:** PT-27 merged. **Protected:** legacy data deletion authorised by R171 for these tables only.
- **Facts (✔):** `Models/UserNotification.cs:28-33` `IsRead`, `CreatedAt`, `ReadAt?`. Revision tables `CalendarFreeTextRevisions` (`FreeTextId`, `Version`, `EditedAt`, `Text`) and `CalendarCellNoteRevisions` (`CellNoteId`, …) have no tenant filter; the history drawer lists every revision (`Services/Annotations/CalendarAnnotationService.cs:213-219`) and restore reads one by version (`:315-318`) — an archived version is no longer listed and cannot be restored from the UI (Q25 note).
- **Rules:** notifications: `IsRead && (ReadAt ?? CreatedAt) < now − 90 d` → plain delete (no zip, R171), batches of 1,000. Revisions: a revision is KEPT if it is among the 20 highest `Version` of its note OR `EditedAt >= now − 90 d`; the current version is always kept (it is the highest); the rest are archived by the month of `EditedAt` through `IMonthlyArchiver` (table descriptors `FreeTextRevisions`, `CellNoteRevisions` with a "kept-set" predicate) and deleted after verification.
- **Files:** Modify `Services/Housekeeping/HousekeepingTable.cs`, `MonthlyArchiver.cs` (optional per-table candidate predicate), `DataHousekeepingJob.cs`. Test: Create `ShiftManager.Tests/UnitTests/Services/Housekeeping/NotificationCleanupTests.cs`, `RevisionRetentionTests.cs` (25 revisions, 3 within 90 days → exactly the 20 newest + the recent ones kept; the history list of the note shows the kept ones; restore of a kept version works; the note's current text unchanged; draft-staged revisions (`ViaDraftSessionId` of an open session ⚑) are never archived).
- **Steps:** RED → FAIL → implement → GREEN → commit `feat(housekeeping): PT-28 - read notifications after 90 days; revisions keep 20 + 90 days, older zipped`.
- **Acceptance:** unread notifications never deleted; each note keeps ≥ 20 revisions and every revision of the last 90 days; archived revisions are in verified zips.

---

### PT-29 — Backups zipped with 7 daily / 4 weekly / 3 monthly; manual and safety copies capped (R171 rows 5–6, survey B1–B2)

- **Owner items:** R171 (nightly backups zipped, 7 daily + 4 weekly + 3 monthly, config-driven, replaces the hard-coded 2; manual backups keep the last 5; pre-restore / pre-purge keep the last 3; all zipped). **Size:** M. **Switch:** always on per R171? — no: Q1 (recommended: active by default, because the current behaviour keeps only 2 backups and never deletes manual copies — both owner-confirmed problems); config keys make every count adjustable. **Security review:** **Opus** (deletes backup files, restore path change). **Lane 2:** yes (Backup page). **Depends:** PT-27 merged (shared Owner page conventions, not code). **Blocked by:** Q27 (pre-migration backups). **Protected:** backup/restore is an admin safety net: restore must keep accepting existing `.db` / `.enc` files.
- **Facts (✔):** nightly name `app.db.backup-{timestamp}-{reason}` (`Services/DatabaseBackupService.cs:129`), made with `VACUUM INTO` (`:136-146`), optional AES encryption to `.enc` when `Backup:EncryptionPassphrase` is set (`:214-225`); `MaxBackupsRetained = 2` (`:292`) applied to `app.db.backup-*` and `app.db.pre-migration-*`; `Backup:RetentionDays: 14` in `appsettings.Production.json:20` is never read; manual `backup_{ts}.db` (`Pages/Owner/Backup.cshtml.cs:88` ⚑), `pre_restore_*.db` (`:208` ⚑), `pre_purge_*.db` (`Services/PurgeService.cs:579` ⚑) never deleted; the Backup page lists `*.db` only (`:353` ⚑).
- **Rules:** after a backup file is complete (and encrypted, if configured) it is zipped (`.zip`, `CompressionLevel.Optimal`; for `.enc` files the zip holds the encrypted file — compression gains little; Q27 note) and the uncompressed copy deleted after the zip verifies (entry length + SHA-256 equal). Retention, evaluated after each nightly run, per class: nightly — keep the newest per day for the last `Backup:Retention:Daily` (7) days, the newest per ISO week for the last `Weekly` (4) weeks, the newest per month for the last `Monthly` (3) months (a file kept by any rule stays); manual — last `Backup:Retention:Manual` (5); pre-restore and pre-purge — last `Backup:Retention:Safety` (3) each; pre-migration — Q27 (default: zipped, last 3). Never delete the newest file of any class; never delete when the newest nightly backup of today failed (log + audit `BackupRetentionSkipped`).
- **Files:** Create `Services/Backup/BackupRetentionPolicy.cs` (pure: `IReadOnlyList<string> SelectForDeletion(IReadOnlyList<BackupFileInfo> files, BackupRetentionOptions o, DateTime nowLocal)`), `Services/Backup/BackupZipper.cs`. Modify `Services/DatabaseBackupService.cs` (remove `MaxBackupsRetained`, call zipper + policy), `Pages/Owner/Backup.cshtml(.cs)` (list `*.db`, `*.enc`, `*.zip`; sizes + total; restore from `.zip` extracts to a temp file in the Backups dir, then the existing restore path), `Services/PurgeService.cs` (zip its pre-purge copy through `BackupZipper`), `appsettings.json` (`Backup:Retention` block), `appsettings.Production.json` (remove the dead `RetentionDays` with a comment pointing at the new block — config file edit, not data). Test: Create `ShiftManager.Tests/UnitTests/Services/Backup/BackupRetentionPolicyTests.cs` (calendar walk of 120 days → exactly the expected survivors; each class independent; newest never deleted), `BackupZipperTests.cs`, `ShiftManager.Tests/UnitTests/Pages/OwnerBackupZipRestoreTests.cs` (restore from `.zip`, `.db` and `.enc` all work; zip-slip entry name rejected).
- **Steps:** RED → FAIL → implement → GREEN → commit `feat(backup): PT-29 - zipped backups with 7/4/3 rotation; manual and safety copies capped (R171)`.
- **Acceptance:** after 120 simulated nights the Backups folder holds ≤ 7 + 4 + 3 nightly zips, ≤ 5 manual, ≤ 3 per safety class; every one restores.
- **Browser proof (lane 2):** Owner `/Owner/Backup`: create a manual backup → appears as `.zip` with size; restore it on the lane-2 DB copy → app comes back with the same data (spot check a known row).

---

### PT-30 — Monthly VACUUM after the archive run — BLOCKED (Q28)

- **Owner items:** R171 ("VACUUM undecided: planner proposes"), survey A9. **Size:** S. **Switch:** `Housekeeping:Vacuum` = `Off | Monthly` (default per Q28). **Security review:** no (ops). **Lane 2:** no. **Depends:** PT-27 merged. **Blocked by:** Q28.
- **Proposal (Q28 = A):** on the night the monthly archive run deleted rows, after it finishes and only if free disk on the DB volume ≥ 2 × DB file size and the time is inside `Housekeeping:VacuumWindow` (default 03:30–05:00), run `VACUUM` on a dedicated connection with `busy_timeout` 30 s; log duration and before/after size; write a `HousekeepingVacuum` audit row; skip (log why) otherwise. The app keeps serving: requests wait on the lock for the duration (seconds for a DB of the playtest's size; measure on the playtest copy and put the number in the report).
- **Files:** Modify `Services/Housekeeping/DataHousekeepingJob.cs`; Create `ShiftManager.Tests/UnitTests/Services/Housekeeping/VacuumStepTests.cs` (runs only after a deleting run; skipped when free space is short — free space through an injectable `IDiskSpace`; file shrinks after deletes on a temp DB). Commit `feat(housekeeping): PT-30 - monthly VACUUM after the archive run when disk allows`.

---

### PT-32 — Dead clicks: Chores/On-Call corner, admin stat cards (N8)

- **Owner items:** sweep N8 / §5 (cursor or hover that promises an action that never comes). **Size:** S. **Switch:** always on (bug). **Security review:** no. **Lane 2:** yes. **Depends:** PT-01 merged (same Chores/On-Call pages' scripts). **Protected:** `components.css` / `calendar.css` NOT edited (the cursor rules that live there stay; the fix gives them an action, or overrides in page CSS / `site.css`).
- **Sites (⚑):** Chores and On-Call corner cell (`.excel-calendar__corner` with `cursor:pointer`, no handler; Shifts opens the filter modal from it) → open the page's existing filter modal (each page's JS, same call Shifts uses — read `Pages/Calendar/Shifts.cshtml` for the handler); admin dashboard stat cards (`.stat-card` hover lift + pointer, not links) → remove the pointer/lift in `wwwroot/css/site.css` (page-level) or make them links where a target page exists (list each card and its decision in the report). Team/Overview corner: left as is (no filter modal on those pages) — note only.
- **Files:** the page scripts/views above; Test: Create `tests/js/corner-opens-filter.test.js` (real page scripts in `page_dom.js`: click on the corner opens the modal on Chores and On-Call), `ShiftManager.Tests/UnitTests/Css/AdminStatCardCursorTests.cs` (no `cursor:pointer` on non-link `.stat-card`).
- **Steps:** RED → FAIL → implement → GREEN → commit `fix(ui): PT-32 - corner opens the filter on Chores and On-Call; stat cards stop pretending to be links`.
- **Browser proof (lane 2):** click the Chores and On-Call corner → filter modal opens.

---

### PT-34 — O8 Justice drawer simplification — DEFERRED (awaiting owner brainstorm)

- **Owner items:** O8 (deferred by the owner: "awaiting owner brainstorm"). **No design here.** When the owner runs the brainstorm, a new spec + plan section is written; until then nothing is dispatched.
- **Facts collected for that brainstorm (no fix proposed):** the drawer hides with `[hidden]` while `justice-panel.css:402` ⚑ sets `display:flex` (hidden state may leak); resx key `Justice_Widget_EquityRibbon` ⚑ missing; enum names render as raw chips; E2E test desks appear as rows on the playtest copy. Whether the cheap defects are fixed now = Q32.

---

### PT-35 — Busy markers judge the assignee's desk rules (N5) — conditional on Q10

- **Owner items:** sweep N5 (`BusyService.cs:502`, `:717-718` ⚑ read the weekly cap / rest settings and `WeekStartDay` of `shiftInstance.CompanyId`, so the same person is capped differently depending on which desk created the instance). **Size:** S. **Switch:** always on. **Security review:** **Opus**. **Protected:** `BusyService` is the busy authority (scheduling rule) → only with Q10 = A. **Depends:** PT-13b merged.
- **Fix (Q10 = A):** the desk whose weekly-cap / rest / week-start settings apply = the candidate's home desk (as `ShiftAssignmentService` stamps), not `ShiftInstance.CompanyId`. Test: Create `ShiftManager.Tests/UnitTests/Services/BusyServiceAssigneeDeskRulesTests.cs` (desk A cap 3, desk B cap 5; a desk-B person with 4 shifts on an A-stamped instance is not over cap; week start from B). Commit `fix(busy): PT-35 - busy rules come from the assignee's desk`. If Q10 = defer: nothing dispatched; release notes list it.

---

### PT-36 — ShiftGroupings / HomeTypes handlers re-check scope (N7 part 1) — conditional on Q12

- **Owner items:** sweep N7 (IDOR: POST handlers act on ids without re-checking the caller's scope). **Size:** S. **Switch:** always on (security bug). **Security review:** **Opus**. **Protected:** endpoint authorization outside the feature → Q12 (recommended fix now). **Depends:** none.
- **Sites (⚑, sweep Target 6):** `Pages/Admin/Organization/ShiftGroupings/Index.cshtml.cs:121-262` and `Pages/Admin/HomeTypes/Index.cshtml.cs:216-420` (+ `Services/HomeTypeService.cs:56-89`: `DeleteHomeTypeAsync(id)` also nulls `HomeTypeId` on all users) create/edit/toggle/delete by id with `IgnoreQueryFilters()` and no check that the target's molecule is covered by the caller's grant (MoleculeAdmin of A can change B). Fix: each handler loads the entity, then checks `entity.MoleculeId ∈ await _grantService.GetAccessibleMoleculeIdsForGrantAsync(userId, <the page's policy grant key>)` (`Services/IGrantService.cs:71` ✔; HomeTypes policy `Grant:ManageHomeTypes` ✔ `Index.cshtml.cs:17`; ShiftGroupings: read its policy); a create checks the posted molecule id the same way; out of scope → `Forbid()`, nothing changed; audit unchanged. Global (molecule-less) rows, if any, stay Owner-only (AdminAccess). DutyTypes / chore-type grant semantics = Q12 part 2 (defer).
- **Test:** Create `ShiftManager.Tests/UnitTests/Security/ShiftGroupingsIdorTests.cs`, `HomeTypesIdorTests.cs` (caller of molecule A posts an id of molecule B → 403, entity unchanged). Commit `fix(security): PT-36 - grouping and home-type handlers re-check the caller's scope`.

---

### PT-37 — Legacy Table page cannot rename or re-time a molecule-wide shift type through the assign grant (O1 class) — BLOCKED (Q36)

- **Owner items:** O1 class (the same "who may edit a shift type" rule, R164), sweep Target 6 (2) (S2). **Size:** S. **Switch:** always on (authorization bug). **Security review:** **Opus**. **Lane 2:** no. **Depends:** PT-05 merged (reuses the Blueprints edit check). **Blocked by:** Q36 (endpoint authorization outside the feature = protected).
- **Root cause (✔ start of handler `Pages/Calendar/Table.cshtml.cs:1715`; rest ⚑ `:1713-1779`):** `OnPostUpdateShiftMetadataAsync` loads the shared `ShiftType` row by id and, after an assign-grant check (`CanAssignForShiftTypeAsync`), writes `NameEn`, `Start`, `End` for every desk of the molecule; the Hebrew name is not touched (the rename is invisible in Hebrew while the times change for all desks).
- **Fix (Q36 = A):** extract the Blueprints rule into `Services/ShiftTypeEditPolicy.cs` (`Task<(bool Allowed, string? Reason)> CanEditAsync(int userId, ShiftType st)` — the body of `Blueprints.cshtml.cs:683-726` ✔ moved, Blueprints calls it unchanged) and require it in this handler; without it → the existing error JSON with the Blueprints message; audit row `ShiftTypeRetimed`/`ShiftTypeRenamed` as PT-05.
- **Test:** Create `ShiftManager.Tests/UnitTests/Pages/TableShiftMetadataAuthorizationTests.cs` (assign-grant holder without `EditShiftTypes` → refused, row unchanged; editor → applied + audit row) and keep `BlueprintsEditableFilterTests` green. Commit `fix(security): PT-37 - legacy table page needs the shift-type edit right to rename or re-time a shift type`.

---

### PT-40 — Release readiness (per `PLAYTEST_SESSION_PROMPT.md`)

- **Owner items:** the session's exit gate. **Size:** M. **Who:** the controller (gates) + one lane-2 agent (checklist re-run) + the owner (decisions). **Depends:** every dispatched PT task merged (BLOCKED tasks either answered and merged, or explicitly deferred by the owner).
- **Steps:**
  - [ ] **Gate suite** on the `notes-excel` tip, nothing else running: `dotnet build ShiftManager.sln -c Release` (0 errors; warnings count reported against `a95ecc1`'s), serialized xUnit (command in Global Constraints) — report the count (baseline 7591 + new) and the `ShiftManager.Tests.dll` timestamp; `node --test tests/js/` — count (baseline 1296 + new); rule diff `git diff a95ecc1..HEAD -- wwwroot/css/calendar.css wwwroot/css/components.css FinalProductPublish/ Program.cs` reviewed: CSS changes only those approved in Q13, no FinalProductPublish change, Program.cs only DI/hosted-service lines and no CSP change; `git diff a95ecc1..HEAD --stat -- Migrations/` lists only the additive migrations of PT-07, PT-19, PT-22 (+PT-26 if it added none, nothing) with their SQL scanned.
  - [ ] **Switch-off pins**: the pins named in Global Constraints green; if any was re-captured, the ruling number is cited.
  - [ ] **Manual checklist re-run** (`.superpowers/sdd/06_IMPLEMENTATION_PLAN/MANUAL_TEST_CHECKLIST.md`) on lane 2 for the changed areas: **15-minute smoke**; **A.1** page smoke switch OFF; **A.2** security fixes; **A.3** Quick Entry always on (arrows with switch off = today's keys); **A.5** archive/purge/import/backup (PT-16, PT-29); **A.7** Shifts filter/collapse/lazy rows (PT-01, PT-04); **A.8** Overview; **A.9** translations (PT-12a/12b); **B.1** flip; **B.3** Free Text editor (PT-08); **B.6** Shifts (PT-04, PT-07); **B.7** Chores; **B.8** On-Call (PT-04); **B.9** Overview; **B.10** Team (PT-10); **B.13** Draft staging (PT-07 hidden rows, PT-18); **B.16** touch/keyboard/print/themes (PT-08/09); **B.17** persona check; **C** cross-cutting; **D** owner-approved fixes 2026-12-14. Add a new **Part E "Playtest fixes 2026-12"** to the checklist with one line per PT task's browser proof (the lane-2 agent writes it from the task reports; the owner runs Part E on lane 1).
  - [ ] **Open owner decisions resolved or explicitly deferred:** C42 Hebrew terminology review (`open-items.md:182`, `HE-1-hebrew-review-list.md`; add the new resx keys of this plan to that list); golden branch `ne/p0-arc-e02fd55` (R44a: kept until the owner decides); worktree cleanup — list every worktree under `C:\Users\katzi\Downloads\ShiftManager-wt\` (~43, ~32 GB) and the new `ne/pt-*` ones with "merged into notes-excel? yes/no" (`git branch --merged notes-excel`), propose deletion of merged ones only, owner OKs, never `rm -rf` (use `git worktree remove`); open Q-items of §3 not answered.
  - [ ] **Merge proposal for the owner** (written into `docs/notes-excel/07_PLAYTEST_FIXES/05_MERGE_PROPOSAL.md`; nobody runs it without the owner's OK):
    ```
    git fetch --all --prune                       # read-only
    git switch dev && git merge --ff-only origin/dev      # local dev = origin/dev? (today local dev is AHEAD of origin: a6bd05e etc. — the owner first decides whether local dev is pushed)
    git merge --no-ff notes-excel -m "merge: notes-excel (calendar annotations + playtest fixes)"
    dotnet build -c Release && <serialized suite> && node --test tests/js/
    git switch release && git merge --no-ff dev -m "merge: dev into release (<version>)"
    <serialized suite again on release>
    pwsh scripts/Update-FinalProductPublish.ps1 -Version <x.y.z>   # regenerates FinalProductPublish (clean tree; never hand-edit)
    git push origin dev release    # owner decision, not the agents'
    ```
    Expected conflicts (from `git merge-tree $(git merge-base dev notes-excel) dev notes-excel`, run read-only when writing the proposal and pasted): `Resources/SharedResources*.resx` (keep-both, then a duplicate-key test run), `Program.cs` (DI lines, keep-both), `Data/AppDbContext.cs` (DbSets/config, keep-both), `Migrations/AppDbContextModelSnapshot.cs` (regenerate from the merged model — never hand-merge; `dotnet ef migrations` check reports no pending model change), `Services/Navigation/NavRegistry.cs`, any page touched on both sides (list them). Version number: the owner picks (last publish v5.2.7 on `dev`, memory).
  - [ ] Report: gate numbers, checklist result per section, decisions table, proposal path.
- **Acceptance:** all gates green with counts; every changed area re-checked on lane 2; the owner has a written merge proposal and a decision list; nothing pushed or merged into `dev`/`release`.

---
## 3. Owner questions

Format: question · options · **recommendation** · tasks it blocks or shapes. "Default applied" = the task is written with the recommendation and runs unless the owner answers otherwise at plan approval. The most urgent five are marked ★.

**Feature switches (non-annotation features)**

- **★ Q1 — Which switch for the three non-annotation features?** (a) Sidebar rules (PT-19/20/21): A always on (zero rules = byte-identical sidebar, pinned by `NavSidebarNoRulesPinTests`) · B behind `FF_CALENDAR_ANNOTATIONS` · C own flag. **Rec A.** (b) Audit change capture (PT-26): A own flag `FF_AUDIT_CHANGE_CAPTURE`, seeded ON (a kill switch if writes get slow) · B always on · C behind `FF_CALENDAR_ANNOTATIONS`. **Rec A.** (c) Storage housekeeping (PT-27/28/30): A config `Housekeeping:Mode` shipped `DryRun`, owner flips to `Apply` after reading the first report · B on (`Apply`) from the first night. **Rec A.** (d) Backups (PT-29): A active at once (today keeps only 2 nightly copies and never deletes manual ones) · B config off by default. **Rec A.** Blocks PT-26 (b); shapes PT-19/20/21/27/28/29/30.
- **Q2 — Command palette (PT-21):** A rebuild it from the visible navigation (removes stale entries and 403s; the palette then lists exactly the sidebar) · B keep the hard-coded list and only remove hidden items · C leave the palette alone (R167 says it must honour hiding, so C contradicts R167). **Rec A.** Blocks PT-21.
- **Q3 — Help → Navigation page:** should it list hidden items? A no filtering (it is a help map of the app) · B honour the rules. **Rec A** (default applied in PT-19).
- **Q4 — Rule matching for a person with several desks:** A match on the home desk/molecule (stable; the sidebar does not change when the desk switcher changes) · B match on the currently viewed desk. **Rec A** (default applied).

**Scheduling data / O4c class**

- **Q5 — Home "my shifts" for a multi-desk user:** A all of the person's own shifts, any desk · B only shifts of the viewed desk. **Rec A** (default applied in PT-13a).
- **Q6 — Stamping rule for a FILLED slot (N4, PT-18):** A slot fill and Draft commit stamp the assignment with the assignee's home desk (as the assign service already does), forward only, no repair of old rows · B leave as is (readers are fixed by PD-1 anyway). **Rec A** (one rule app-wide; touches one line of the Draft commit). Blocks PT-18.
- **★ Q7 — N1 (S1 data loss): desk delete / molecule move deletes OTHER desks' assignments through the cascade.** A fix now with the purge rule C19-1 (keep instances that carry another desk's assignment, re-stamp them to the R78 fallback desk; one shared implementation with purge) · B block desk delete/move while other desks' assignments exist · C defer (data loss stays possible). **Rec A, fix before the merge.** Blocks PT-16.
- **★ Q8 — N2 (S1 data loss): Blueprints delete of a shift type cascades every desk's instances and assignments; system types deletable.** A refuse delete when any assignment or program exists (all desks counted), system HOME/HOME_AM/HOME_PM/OFFLINE never deletable, "hide from my calendar" offered instead; empty instances may be deleted after a confirmation that counts all desks · B soft delete (a new `IsArchived` column; bigger change, every reader filters it) · C only fix the counts in the dialog. **Rec A, fix before the merge.** Blocks PT-06.
- **Q9 — N3 duplicate instances from weekly programs:** A program generation reuses the molecule's existing instance for (type, date) whatever desk stamped it; existing duplicates reported, not repaired · B defer. **Rec A.** Blocks PT-17.
- **Q10 — N5 busy rules (weekly cap, rest, week start) of the instance's creator desk:** A use the candidate's home desk · B defer (documented in release notes). **Rec A if desks really have different caps today; else B.** Blocks PT-35.
- **Q11 — N6 English names in REST v1 / ICS feed / schedule export / archive CSV:** A defer (contracts; list in release notes) · B add localized fields next to the existing ones. **Rec A.** No task.
- **Q12 — N7 authorization:** (1) ShiftGroupings / HomeTypes IDOR → A fix now (PT-36) · B defer. **Rec A** (S2 security bug, small). (2) DutyTypes global table editable by desk Leads; chore types/templates molecule-wide for a desk Lead → grant semantics: A defer to a grants review · B restrict now. **Rec A.** Blocks PT-36.
- **Q36 — Legacy `/Calendar/Table` lets an assign-grant holder rename and re-time a molecule-wide shift type for all desks:** A require the same edit right as Blueprints (PT-37) · B remove the metadata edit from that page · C leave. **Rec A.** Blocks PT-37.

**Calendars / keyboard / Justice**

- **★ Q13 — Weekly-total header (O2 third finding, PT-03) needs an edit in `calendar.css` (protected) and the default width 80 → 112 px in `CalendarColumnPlanner.cs:31`.** A approve both · B page-level override in each page's styles instead of `calendar.css` (duplicated in five pages) · C width only, keep the current colours. **Rec A.** Blocks PT-03.
- **Q14 — R165 details (PD-5):** confirm (a) Left/Right in an empty input = Tab/Shift+Tab incl. wrap to the next row, (b) Up/Down stop at the grid edge, (c) a saved note counts as "not empty" in Free Text (arrows edit its text), (d) a slash-command chip counts as typed. **Rec: confirm all** (default applied).
- **Q15 — Team calendar keyboard navigation (switch on, PT-10):** A add it now (same script as the other grids) · B defer. **Rec A.** Blocks PT-10.
- **Q16 — O6 "Just mine" in By Shift (PD-6):** confirm: shows rows where I am the assignee or the trainee; empty rows and groups hidden; totals of what is shown. **Rec confirm** (default applied).
- **Q17 — Justice (R166) details:** (a) "today" = server local date (PD-7) · (b) default period = the whole current month · (c) chores and day shifts split done/planned like shifts · (d) Expected capacity is attributed to the desk that created the instance while Actual is by the person's desk — A defer (d) to the O8 brainstorm · B fix now. **Rec (a)(b)(c) yes, (d) A.** Shapes PT-14.
- **Q18 — Analytics CSV:** A displayed (localized) name in "Name" + a trailing `Key` column · B keep English. **Rec A** (default applied in PT-12a).
- **Q19 — Names on `/My` and the two "after" Home types:** (a) `/My` lists in the viewer's language → **yes** (default). (b) HOME_AM and HOME_PM both show "אפטר": proposed Hebrew "אפטר (בוקר)" / "אפטר (ערב)", English "After (AM)" / "After (PM)" — owner wording. Shapes PT-12b.
- **Q20 — Admin/Owner CRUD screens (~60 places print English names):** A defer (admin-only, low priority) · B include now. **Rec A.**

**Audit**

- **Q21 — N10 audit write rule (PT-22):** A the audit row joins the caller's own save when the caller has pending work (never saves someone else's half-done work); fail-open kept with an Error log · B audit on a separate scope/connection (on SQLite this can deadlock against the caller's open transaction). **Rec A** (default applied).
- **★ Q22 — Change capture (PT-26) scope:** confirm the allow-list (PT-26 "Design", 30 entities: shifts, chores, on-duty, requests, grants/role templates/memberships, org structure, flags, settings, user role/desk/active fields) and the always-redacted fields (password hash/salt, API-key hash, tokens, encrypted keys, anything named *Hash/*Salt/*Secret/*Token/*ApiKey/*Password); bulk changes (`ExecuteUpdate/Delete`, ~150 places) are NOT captured (their hand-written rows stay). A approve · B add/remove entities. **Rec A.** Blocks PT-26.
- **Q23 — Draft commit and change capture:** A one summary row per commit ("Draft committed: N assignments, M notes …") instead of one row per cell · B one row per cell. **Rec A.** Blocks PT-26.
- **Q24 — Which desk's audit page shows a row:** today rows are stored under the viewed desk; no change proposed. **Rec: no change** (note only).

**Storage (R170/R171)**

- **Q25 — Archives:** one zip per table per month for all desks (not per desk), downloadable by AdminAccess only, UTC month boundaries, kept indefinitely; zips contain personal data and note texts (revisions) → erasure requests (PDR-07) must also cover the zips (manual for now; RUNBOOK). An archived note revision can no longer be restored from the history drawer. **Rec approve.** Blocks PT-27/28 defaults.
- **Q26 — `AuditLog:RetentionDays` (365-day plain delete):** A retire it (R170 replaces it) · B keep as a second, later limit on the DB only. **Rec A.** Also: the history popover shows "older history is in the monthly archive". Blocks PT-27 default.
- **Q27 — Pre-migration backups (`app.db.pre-migration-*`, taken on app start before a migration):** A zip them, keep the last 3 · B leave uncompressed, keep the last 3 (fast rollback after a failed upgrade). **Rec B.** Encrypted backups (`.enc`) are zipped too (little gain; consistent handling). Blocks PT-29 detail.
- **Q28 — VACUUM (survey A9):** A monthly, at night, right after a deleting archive run, only if free disk ≥ 2 × DB size (requests wait during it; measured seconds on the playtest copy) · B never (free pages are reused; the file just stops growing) · C manual button on the Housekeeping page. **Rec A with C as well.** Blocks PT-30.
- **Q29 — Abandoned drafts (survey A7):** no expiry was found; A defer (rows are small) · B add an expiry. **Rec A.**
- **Q30 — `RoleAssignmentAudits`, `ProfileChangeAudits` (survey A8):** A same rule as `AuditLogs` (zip, keep 2 months) · B keep forever (low volume). **Rec B** (they are the only record of role changes before PT-25a).
- **Q31 — Disk items B3–B6 (Serilog logs, Owner archives, avatars/feedback uploads, deployment folders):** A RUNBOOK notes only (avatars/feedback orphan check not done by this plan) · B tasks now. **Rec A.**

**Deferred / release**

- **Q32 — O8 drawer:** fix the cheap defects listed in PT-34 now (hidden-state CSS, missing resx key, raw enum chips), or keep everything for the brainstorm? **Rec: keep for the brainstorm** (avoid double work).
- **Q33 — `FF_CALENDAR_ANNOTATIONS` in the first release:** A ship with the switch, default as on the playtest · B remove the switch. **Rec A.**
- **Q34 — Release decisions (PT-40):** C42 Hebrew terminology sign-off; golden branch `ne/p0-arc-e02fd55` (keep/delete); deleting merged worktrees under `C:\Users\katzi\Downloads\ShiftManager-wt\` (~43, ~32 GB); whether local `dev` (ahead of `origin/dev`) is pushed before the merge; the release version number.
- **Q35 — N11 dead code (`AnalyticsService`, `ShiftCalendarService.AssignUserAsync`):** A delete in a later clean-up · B now. **Rec A.**

---

## 4. Sweep findings N1–N12, VACUUM, audit-capture risks

| N | Severity | Disposition |
|---|---|---|
| N1 desk delete/move cascades other desks' assignments | **S1** | **Fix now** — PT-16, needs Q7 (rec A). Not deferrable silently: if the owner defers, the release notes and the delete dialog must say so. |
| N2 shift-type delete cascades; system types deletable | **S1** | **Fix now** — PT-06, needs Q8 (rec A). Same rule as N1 if deferred. |
| N3 duplicate instances from programs | S2 | PT-17, Q9 (rec fix). |
| N4 slot-fill stamp ≠ assign-service stamp | S2 | PT-18, Q6 (rec fix, forward only). |
| N5 busy rules from the creator desk | S2 | PT-35, Q10 (owner decision; scheduling rule). |
| N6 English names in REST/ICS/export/archive | S3 | Defer, Q11 (contracts); release notes. |
| N7 DutyTypes global; ShiftGroupings/HomeTypes IDOR; chore types for desk Leads | S2 | IDOR part → PT-36 (Q12 rec fix now); grant-semantics part → defer (Q12). |
| N8 dead corner / stat cards | S3 | PT-32 (always on). |
| N9 logins not audited; LockedUsers reads a never-written action | S2 | PT-25a. |
| N10 audit flushes the caller's pending changes; fail-open | S2 | PT-22 (Q21 default applied). |
| N11 dead code | S4 | Defer, Q35. |
| N12 audit CSV escaping / formula injection | S3 | PT-24. |

**VACUUM proposal (survey A9):** Q28 = A + C (PT-30). Why not `auto_vacuum=INCREMENTAL`: switching it on needs one full VACUUM anyway and adds per-commit bookkeeping; a monthly VACUUM after the only large delete of the month gives the space back at a predictable time. Risks: exclusive lock for the duration (requests wait; measure on the playtest copy), needs free disk ≈ DB size (guard 2×), must never run during the nightly backup (`VACUUM INTO`) — the job runs after it, sequentially, in the same nightly window.

**Audit change capture — design risks the owner asked to see (PT-26):**
1. **Sensitive fields** — allow-list of entities (not deny-list) + redaction by name pattern + a test that fails when a captured entity gains a secret-looking property without redaction. `Details` never holds password hash/salt, API-key hash, ICS feed tokens, encrypted mail keys.
2. **Bulk `ExecuteUpdate/ExecuteDelete` (~150 sites) and DB cascades are invisible** to an interceptor. They keep their hand-written rows; the audit page explains it; PT-25a/b add hand-written rows where important flows had none.
3. **Write-path cost** — one extra INSERT batch per save that touches catalog entities (pinned by `AuditCaptureWritePathBudgetTests`); bulk generators use the bulk scope (one row). Kill switch = Q1(b).
4. **Draft commit / purge / archive / import** — run inside an `IAuditBulkScope` (one summary row each, Q23); their transactions, results and existing rows unchanged. Housekeeping deletes of audit rows are never captured (AuditLog is never captured).
5. **Fail-open + shared context (N10)** — PT-22 first: the audit row joins the caller's own save when the caller has pending work; capture writes inside the same connection and ambient transaction (rolled back with the business change), never on a second connection (SQLite single-writer deadlock). An audit failure never fails the user's action; it logs an Error.

---

## 5. Traceability

| Item | Where |
|---|---|
| O1 Blueprints (rows of other job types, labels, edit refusal, per-desk hide) | PT-05, PT-07 (R164); delete safety PT-06 (Q8); legacy rename route PT-37 (Q36) |
| O2 calendar layout (lazy-row colspan, squeezed tabs, total header) | PT-01, PT-02, PT-03 (Q13) |
| O3 Excel-like arrows (R165) | PT-08 (Free Text), PT-09 (Quick Entry), PT-10 Team keyboard (Q15); details Q14 |
| O4a Analytics drill row dead | PT-11 |
| O4b English desk/molecule names | PT-12a (+ Q18, Q20 for admin screens) |
| O4c talia sees 1 of 3 shifts | PT-13a (Home, /My, swaps), PT-13b (digest, reminders, guards, pickers), PT-15 (desk views); PD-1; stamping Q6/PT-18; N1 PT-16; N3 PT-17 |
| O4d Justice whole period, done/planned (R166) | PT-14 (+ Q17) |
| O4e English shift names on Home / spine | PT-12b (+ Q19) |
| O5 sidebar rules (R167) | PT-19, PT-20, PT-21 (Q1, Q2, Q3, Q4) |
| O6 Just mine in By Shift | PT-04 (PD-6, Q16) |
| O7 lazy rows / colspan (same class as O2) | PT-01 |
| O8 Justice drawer simplification | **Deferred by owner** — PT-34 placeholder (Q32) |
| O9a audit names | PT-22 (structure), PT-23 (write time), PT-24 (old rows) |
| O9b automatic change capture (R168) | PT-26 (Q1, Q22, Q23); hand-written gaps PT-25a, PT-25b |
| O9c audit retention (R170) | PT-27 (Q25, Q26) |
| R171 row 1 — API logs same as audit | PT-27 |
| R171 row 2 — read notifications 90 d | PT-28 |
| R171 row 3 — revisions 20 + 90 d, older zipped | PT-28 (Q25 restore note) |
| R171 row 4 — nightly backups zipped 7/4/3, config | PT-29 |
| R171 row 5 — manual last 5, pre-restore/pre-purge last 3, zipped | PT-29 (pre-migration Q27) |
| R171 row 6 — VACUUM undecided | PT-30 (Q28) |
| Survey A2 dead API-log cleanup | PT-27 (replaced by the archive) |
| Survey A4 telemetry cleanup on the notification job | PT-27 (moved) |
| Survey A7 abandoned drafts | Q29 (defer) |
| Survey A8 RoleAssignment/ProfileChange audits | Q30 |
| Survey B3–B6 disk items | Q31 (RUNBOOK) |
| Survey B7 Event Log | no action |
| N1 … N12 | §4 table |
| Release readiness | PT-40 (Q33, Q34) |

(R171 rows numbered as in `03_STORAGE_SURVEY.md` "Owner decisions (R171)" ✔: 1 API logs, 2 notifications, 3 revisions, 4 nightly backups, 5 manual/safety backups, 6 VACUUM.)

---
## 6. Execution waves

Rules: at most **2 Sonnet agents at once** (an implementation agent or the lane-2 browser agent each take a slot); no two agents in a wave touch the same file; **never two migration tasks in flight** (PT-07, PT-19, PT-22 each alone among migration tasks; PT-26 adds no migration); a BLOCKED task enters its wave only when its question is answered — otherwise the wave runs its other task alone and the blocked one moves to the end (before PT-40). After every wave: Opus reviews (where marked) → fixes → controller merges `--no-ff` one branch at a time → **controller runs the full serialized Release suite + `node --test tests/js/`** and records the counts (never merge while the suite runs) → next wave.

**Hot files (one task at a time, in this order):** `wwwroot/js/calendar-quick-entry.js` (PT-09 only) · `Pages/Calendar/Shifts.cshtml(.cs)` (PT-02 → PT-04 → PT-07) · `Data/AppDbContext.cs` + snapshot (PT-22 → PT-07 → PT-19) · `Pages/Owner/Blueprints.cshtml(.cs)` (PT-05 → PT-06 → PT-07 → PT-37) · `Services/JusticeService.cs` / `Pages/Admin/Analytics.cshtml(.cs)` (PT-11 → PT-12a → PT-14) · `Pages/Home/Index.cshtml(.cs)`, `Services/PersonalTimelineService.cs` (PT-13a → PT-12b → PT-15) · `Pages/Calendar/Table.cshtml.cs` (PT-15 → PT-23 → PT-18 → PT-37) · `Services/VacationApprovalService.cs` (PT-23 → PT-25a) · `Services/DatabaseBackupService.cs` (PT-27 → PT-29) · `Services/PurgeService.cs` (PT-16 → PT-29 → PT-26) · `Services/Navigation/*` (PT-19 → PT-20 → PT-21 → PT-27 link) · `Pages/Admin/AuditLog.cshtml(.cs)` (PT-24 → PT-26) · resx and `Program.cs`: any task, merge keep-both.

| Wave | Agent 1 | Agent 2 | Opus review | Notes |
|---|---|---|---|---|
| W0 | PT-00 harness | PT-01 lazy-row colspan | — | |
| W1 | PT-16 desk delete/move (Q7) | PT-11 drill row | PT-16 | S1 first |
| W2 | PT-02 tab strip | PT-12a org names | — | then **BX1** (PT-01, PT-02, PT-11, PT-12a) |
| W3 | PT-04 Just mine | PT-13a person's shifts | PT-13a | |
| W4 | PT-05 Blueprints list | PT-13b digests/pickers | PT-13b | |
| W5 | PT-06 shift-type delete (Q8) | PT-14 Justice split | PT-06 | then **BX2** (PT-04, PT-13a, PT-05, PT-06, PT-14) |
| W6 | PT-12b shift names | PT-36 IDOR (Q12) | PT-36 | |
| W7 | PT-15 desk views | PT-22 audit foundation (migration) | PT-15, PT-22 | |
| W8 | PT-07 per-desk hide (migration) | PT-08 Free Text arrows | PT-07 | then **BX3** (PT-12b, PT-15, PT-07, PT-08) |
| W9 | PT-09 Quick Entry arrows | PT-23 audit write-time names | — | |
| W10 | PT-19 sidebar rules data (migration) | PT-24 audit pages | PT-19, PT-24 | |
| W11 | PT-20 rules editor + preview | PT-25a audit gaps 1 | PT-20, PT-25a | then **BX4** (PT-09, PT-24, PT-20) |
| W12 | PT-21 palette (Q2) | PT-25b audit gaps 2 | PT-21, PT-25b | |
| W13 | PT-17 programs (Q9) | PT-18 slot stamp (Q6) | PT-17, PT-18 | |
| W14 | PT-27 housekeeping engine | PT-37 Table rename route (Q36) | PT-27 (design + code), PT-37 | |
| W15 | PT-28 notifications/revisions | PT-03 total header (Q13) | PT-28 | |
| W16 | PT-29 backups | PT-10 Team keyboard (Q15) | PT-29 | then **BX5** (PT-21, PT-27, PT-03, PT-29, PT-10) |
| W17 | PT-26 change capture (Q1/Q22/Q23) | PT-35 busy rules (Q10) | PT-26 (design note BEFORE code, then code), PT-35 | |
| W18 | PT-30 VACUUM (Q28) | PT-32 dead clicks | — | then **BX6** (PT-32, PT-26 spot check, anything left) |
| W19 | PT-40 release readiness | lane-2 checklist agent | — | owner decisions Q33/Q34 |

**Lane-2 batches (BX):** one browser agent on lane 2 (127.0.0.1:5198), rebuilt from the `notes-excel` tip after the wave's merges, playtest data from PT-00's kit (a read-only snapshot of the lane-1 DB through `db.py`, never lane 1 itself). Each BX runs the listed tasks' "Browser proof" sections, with RED evidence taken on `a95ecc1` where the task names one (a scratch worktree at `a95ecc1` on the same lane, rebuilt). A BX agent takes one of the two slots: the next wave starts with one implementation agent until the BX finishes.

**Totals:** 40 task blocks (39 dispatchable + the PT-34 placeholder), 20 waves (W0–W19), 6 browser batches, 22 tasks with an Opus review (PT-06, 07, 13a, 13b, 15, 16, 17, 18, 19, 20, 21, 22, 24, 25a, 25b, 26, 27, 28, 29, 35, 36, 37 — PT-26 twice).

---

## 7. Self-review (planner)

- **Coverage:** every O-item, R164–R171 row, survey row and N1–N12 is mapped in §5; O8 deferred by the owner with a placeholder only.
- **Unverified (⚑) and must be re-read by the implementer:** all sweep-report line numbers marked ⚑ (notably PT-15, PT-23, PT-25a/b, PT-32, PT-36, PT-37 handler body); the Analytics HTML-encoding mechanism of PT-11 was inferred from the Razor source, not observed in a browser; whether EF Core 9 accepts a re-entrant `SaveChanges` from `SavedChangesAsync` (PT-26 has a RED test and a named fallback); survey B5 avatars/feedback orphans not checked (Q31).
- **Interfaces used across tasks:** `PersonShiftQueries.AssignmentsOf / ShadowingOf / AssignmentsOfUsers / AssignmentsOfDesk` (PT-13a, PT-15 → PT-13b, PT-17, PT-18), `AuditEntry` + `IAuditLogService.LogAsync(AuditEntry)` + `AuditText` (PT-22 → PT-23, PT-25a/b, PT-26, PT-27), `NavTreeFilter.FilterAsync / IsNeverHide`, `ISidebarRuleService` (PT-19 → PT-20, PT-21), `IMonthlyArchiver` / `HousekeepingTable` (PT-27 → PT-28, PT-30), `ShiftTypeEditPolicy` (PT-37, extracted from Blueprints), `arrow_rule_cases.js` (PT-08 → PT-09), `ShiftTypeUsage` (PT-06). PT-05 runs before PT-22: its audit lines use the existing `LogUserActionAsync`; PT-23 converts them to `AuditText` with the rest.
