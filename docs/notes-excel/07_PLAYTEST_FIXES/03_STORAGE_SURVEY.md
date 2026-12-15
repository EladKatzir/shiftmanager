# Storage survey — where data grows on the host, and what to zip / compact (2026-12-15, controller)

Owner ask: the hosting machine has 70 GB. Find every place the app stores data that grows over time, and where monthly zipping / compaction would help. Owner decision already made for the audit log (R170: current + previous month in the DB, older months zipped).

Evidence: code at `a95ecc1`; table payload sizes measured read-only on the playtest DB copy (9.4 MB file; small, so the numbers below show *which* tables grow, not production volume).

## A. Inside the SQLite database (`C:\ShiftManager\Data\app.db`)

| # | Table(s) | Growth driver | Retention today | Finding | Proposal |
|---|---|---|---|---|---|
| A1 | `ApiRequestLogs` | one row per `/api` request (`ApiRequestLoggingMiddleware.cs:137`) | **none** | Unbounded. Already the 2nd-largest table in the playtest DB (4,631 rows, ~1.1 MB of payload in a few weeks of light use). | Monthly zip + keep current + previous month (same mechanism as audit). |
| A2 | `EmailApiLogs`, `GriffinApiLogs` | one row per mail / SSO API call | `CleanupOldLogsAsync(90)` exists (`EmailApiLogService.cs:140`, `GriffinApiLogService.cs:132`) but **is never called** | Unbounded (dead cleanup code). | Wire into the nightly job; 90 days, or monthly zip like A1. |
| A3 | `AuditLogs` | every audited action; will grow much faster with R168 automatic change capture | `DatabaseBackupService.CleanupOldAuditLogsAsync` **deletes** rows older than `AuditLog:RetentionDays` (default 365) with no archive | Conflicts with R170 (rows would be deleted, not zipped). | Replace with R170: monthly zip, keep current + previous month; the delete-after-365 path removed or made to run only after a verified archive. |
| A4 | `ClientAnalyticsEvents`, `ClientErrors`, `PerformanceMetrics` | client telemetry | 30 days, run from `DailyNotificationJob.cs:115` | OK, but piggy-backs on the daily-notification loop (stops if that job is off/broken). | Move into one nightly "data housekeeping" job with the others. |
| A5 | `UserNotifications` | every in-app notification | **none** (only on desk transfer) | Unbounded; read notifications are kept forever. | Delete read notifications older than N days (e.g. 90); unread kept. Owner choice of N. |
| A6 | `CalendarCellNoteRevisions`, `CalendarFreeTextRevisions` | one row per note/free-text edit (notes-excel feature) | **none found** | Grows per keystroke-save over years. | Keep the last N revisions per note + all revisions of the last M days; or monthly zip. Needs the owner's call (restore/undo window — check the notes-excel spec for the promised history window first). |
| A7 | `Draft*` tables (`DraftSessions`, `DraftCells`, `DraftChoreCells`, `DraftDutyCells`, `DraftAnnotationChanges`) | abandoned drafts | check `DraftLifecycle` expiry | Not measured. | Planner verifies abandoned drafts expire; if not, add expiry. |
| A8 | `DutyRotationLogs`, `Feedbacks`, `ProfileChangeAudits`, `RoleAssignmentAudits` | low volume | none | Low risk. | Fold the two audit-like tables into the audit archive policy (owner: same rule as AuditLogs?). |
| A9 | Whole DB file | deleted rows leave free pages; SQLite never shrinks the file | no `VACUUM` except one migration | After a large archive/delete the file stays the same size (free pages are reused, so growth slows, but space is not returned). | After each monthly archive run, a scheduled `VACUUM` at night (needs ~1× DB size free disk and an exclusive lock for its duration) — or `PRAGMA incremental_vacuum` if auto_vacuum is switched on (that needs one full VACUUM to enable). Owner/ops choice; RUNBOOK note. |

Business data (shifts, assignments, chores, on-call, time-off) is already covered by the Owner **Archive** feature (`ArchiveService` writes a CSV zip to `<app>\Archives`) and **Purge**. Not changed here (archive/import contract is owner-protected).

## B. Files on disk next to the app

| # | Location | Growth driver | Retention today | Finding | Proposal |
|---|---|---|---|---|---|
| B1 | `Backups\app.db.backup-*` (nightly, `DatabaseBackupService`) | one full DB copy per night (`VACUUM INTO`, compact) | keeps **2** (`MaxBackupsRetained = 2`, hard-coded); `Backup:RetentionDays: 14` in `appsettings.Production.json` is **ignored** | Uncompressed copies; config and code disagree. | Zip each backup (SQLite files typically shrink 3–5×); make the count/days come from config; keep e.g. 7 daily + 4 weekly + monthly. Owner choice. |
| B2 | `Backups\backup_*.db` (Owner → Backup page, manual), `pre_restore_*.db`, `pre_purge_*.db` (`PurgeService.cs:576`) | each manual backup / restore / purge | **never deleted** — the cleanup only matches `app.db.backup-*` and `app.db.pre-migration-*` | Unbounded full-size copies. Biggest silent disk risk on a 70 GB host. | Include them in retention (e.g. keep the last 5 manual, last 3 pre-restore/pre-purge), zip them, show disk use on the Backup page. |
| B3 | `App_Data\logs\shiftmanager-*.log` (Serilog) | daily, roll at 50 MB | 14 files max (≤ ~700 MB worst case) | Bounded. | Optional: zip rolled files (Serilog hook) — low priority. |
| B4 | `Archives\` (ArchiveService CSV zips) | per archive run | none | Already zipped; grows only when the Owner archives. | Show size on the page; no auto-delete (owner-controlled data). |
| B5 | `wwwroot\avatars\{companyId}\`, `wwwroot\feedback\` | uploads | orphan cleanup on transfer only | Check: avatar replace deletes the old file? feedback screenshots kept forever? | Planner checks; delete orphans; cap feedback attachments by age. |
| B6 | Deployment folders (release zips, rollback copies per RUNBOOK, `DeploymentExportService` temp dirs) | each release | manual | Each release keeps a full copy for rollback. | RUNBOOK: keep last 2 releases; delete export temp dirs after use (check `DeploymentExportService.cs:154`). |
| B7 | Windows Event Log | warnings+ | Windows-managed | OK. | — |

## C. Suggested shape (for the planner)
One nightly **housekeeping job** (after the 03:00 backup) that, per policy row: writes the month's rows to `Archives\housekeeping\<table>\<yyyy-MM>.zip` (JSON lines + manifest with row count and SHA-256), re-reads and verifies the zip, then deletes the rows in one transaction; then backup-file retention; then an optional `VACUUM` window. An Owner page (or a section of Data Lifecycle) lists archives with size and download, shows DB and Backups folder sizes and free disk, and lets the Owner change retention numbers. Every deletion here is a legacy-data change → each policy needs the owner's explicit OK in the plan.

## Owner decisions needed (planner lists them in the plan)
1. A1/A2 API logs: monthly zip like audit (recommended), or plain 90-day delete?
2. A5 read notifications: delete after 90 days?
3. A6 note/free-text revisions: keep how much history?
4. B1 backup schedule: how many daily/weekly/monthly; zip yes?
5. B2 manual/pre-restore/pre-purge backups: how many to keep?
6. A9 monthly VACUUM at night: yes/no?

## Owner decisions (R171, 2026-12-15)
1. A1/A2 API logs (`ApiRequestLogs`, `EmailApiLogs`, `GriffinApiLogs`): **same as audit** — current + previous month in the DB, older months zipped (verified before delete).
2. A5 read notifications: **deleted after 90 days** (unread always kept).
3. A6 Cell Note / Free Text revisions: **keep the last 20 per note + every revision from the last 90 days**; older ones zipped monthly with the logs.
4. B1 nightly backups: **zipped; keep 7 daily + 4 weekly + 3 monthly** (config-driven, replaces the hard-coded 2).
5. B2 manual backups: **keep the last 5**; pre-restore / pre-purge: **keep the last 3**; all zipped.
6. A9 VACUUM: not decided — planner proposes (default recommendation: monthly at night after the archive run, only when free disk ≥ 2× DB size).
