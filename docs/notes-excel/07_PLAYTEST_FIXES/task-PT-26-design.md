# PT-26 (plan 11, B2) - design note: automatic change capture

Status: v2, 2026-12-18. v1 reviewed by Opus: GO WITH CHANGES; this version applies the review and the controller's rulings. Branch `ne/audit-capture-core`.
Evidence: `ShiftManager.Tests/Spikes/PT26ReentrantSaveSpike.cs` (throw-away, 14 tests, real SQLite, EF Core 9.0.9; deleted in the commit that adds `AuditChangeCaptureInterceptorTests`, after porting its explicit-tx audit failure, cancelled save, `acceptAll:false` and concurrency-hook cases). **The re-entrant save works in every case the plan names; the fallback (second context) is not needed.** (S) = proven by a spike test.

## 1. Mechanism
- `AuditChangeCaptureInterceptor`: singleton, registered after `CompanyIdInterceptor`; takes only singletons (`IHttpContextAccessor`, `IAuditCaptureSwitch`, logger).
- **Fail-open everywhere.** ALL of SavingChanges (switch and HttpContext reads, `Entries()`, classification, formatting) and every part of SavedChanges before the nested save (actor, desk, row building) run in try/catch: on any exception -> Error log (entity types, operations, counts, the exception TYPE; never a value or a message), drop the snapshot, return `result`. A bug here can never fail a business save.
- **SavingChanges.** `pending.Remove(ctx)` first (S). Return early if the guard is set, the switch is off, or the request has no authenticated user. Else walk `ChangeTracker.Entries()` and, for catalog CLR types in Added/Modified/Deleted, copy now what SavedChanges cannot read later: for Modified/Deleted the original values and the key (accepted away after the save); Added entries keep their `EntityEntry` (store-generated key, S). Modified compares original and current with `IProperty.GetValueComparer()` (byte[], converters), so `DbSet.Update` on a tracked entity (every property flagged) records only what really changed. Over 200 entries: counts only. Store in a `ConditionalWeakTable<DbContext, Pending>`.
- **SavedChanges.** Take and remove the pending. Active bulk frame -> add counts to it and stop. Else set the `AsyncLocal` guard, resolve actor and desk, build rows, `Set<AuditLog>().AddRange`, then **nested-save hygiene**: with `AutoDetectChangesEnabled=false` (restored in `finally`) an entry other than our own rows that is Added/Modified/Deleted (this generalises `acceptAll:false`, S) means we must not save somebody else's pending work: Warning, detach our rows, stop. Else ONE `SaveChanges(Async)` with `CancellationToken.None` (also for the actor lookup). Failure: detach rows, Error log, never throw (S). Return the outer `result` unchanged (S). Sync overloads mirror it (S).
- **Drop hooks.** `SaveChangesFailed` is NOT raised for `DbUpdateConcurrencyException` (S): B2 overrides `SaveChangesFailed`, `ThrowingConcurrencyException`, `SaveChangesCanceled` AND resets at every SavingChanges. Hooks also fire for a failing nested save: idempotent (S).

## 2. Spike matrix (14/14 pass)
| Case | Result | Evidence |
|---|---|---|
| implicit tx, async (Added+Modified+Deleted) | works | 3 rows, right keys, 1 extra save, nested `SavingChanges` skipped by the guard |
| explicit tx + commit | works, ONE tx | 1 begin, 1 commit, audit INSERT before the commit, same `TransactionId` |
| explicit + rollback | works | audit rows roll back with the business rows |
| `SaveWithConcurrencyHandlingAsync` | works | conflict: no row; caller's second call: one row; token not in `changed` |
| sync `SaveChanges()` | works | implicit, and explicit + rollback |
| audit save fails (implicit / explicit) | fail-open | business committed, no audit row; EF 9 savepoints keep the explicit tx usable |
| business save fails / cancelled / `acceptAll:false` | handled | hooks drop the snapshot; `acceptAll:false` detected |

## 3. Transactions (controller ruling Q1)
- One extra `SaveChanges` per captured save: **inside the caller's transaction when there is one; otherwise a second short transaction after the business commit.** An audit failure or a crash in between loses the audit row, never the business change. The lost-row Error log carries entity types, operations and counts, never values.
- **The wait for a busy database is bounded to 5 s** (see section 10): the audit write outside a caller's transaction uses a 5 s command timeout, so a request is never held for the 30 s default by a lost-row situation.
- The owned-transaction variant (spiked: atomic implicit saves, hooks roll it back, no leak seen) stays documented as a FALLBACK only; not built.

## 4. Actor, desk, subject, row
- Actor: request principal (`NameIdentifier`, else an API principal's `UserId`). One lookup per request, cached in `HttpContext.Items`, `AsNoTracking` + `IgnoreQueryFilters` on the same context with `// SECURITY-AUDITED:` (S). Missing user: `UserId` null, `User #n (deleted)`. IP and User-Agent as `AuditLogService.cs:163-165`.
- **Desk and subject are per-type catalog rules** (not "IBelongsToCompany else tenant"). Own desk: `ShiftAssignment, ShiftInstance, Chore, TimeOffRequest, SwapRequest, AppUser, CompanySettings, DeskHiddenShiftType, HomeType, HomeTypeOverride, DutyRotation, VacationApprovalRule, DistributionList, Announcement, EmailTemplateCustomization` (their `CompanyId`) plus `ShiftProgram`, `MasterProgram` (int `CompanyId`, not `IBelongsToCompany`), `CompanyMembership`, `ShiftTabCompany` (membership of that desk), `Company` (its own `Id`). Optional own desk (`CompanyId`/`DeskCompanyId` when set, else tenant): `ShiftType` (desk-scoped), `FeatureFlag` (company flag lands on THAT desk, a global flag on the tenant), `SidebarHideRule`. Everything else: the tenant from `HttpContext.RequestServices.GetService<ITenantResolver>()` (not a new scope), asked once per save and only when needed. 0 -> drop the row, Error log.
- Subject: `UserId` for ShiftAssignment, Chore, OnDuty, TimeOffRequest, Grant, CompanyMembership, HomeTypeOverride, DutyRotationEntry, DistributionListMember, FeatureFlag; `FromUserId` for SwapRequest (no `UserId`); `Id` for AppUser.
- Description: `"{Type} {label} added|changed: A, B|deleted"`, label = `AuditText.Entity(id, name)` when the type has a name column and it is not blank, else the NEW no-name form `AuditText.Unnamed(id)` = `"#31"` (an Added `ShiftAssignment` never reads "deleted"). Never a value. B2's own tests enforce this (`AuditDescriptionsNoBareIdsSourceTests` cannot see the interceptor).
- Details: plan B2 shape. JSON encoder `JavaScriptEncoder.Create(UnicodeRanges.All)` (Hebrew stays literal, HTML characters and U+2028/2029 stay escaped, tested). Strings cut at 200 chars without splitting a surrogate pair; `Details` over 4000 chars drops the longest values first (`truncated:true`); ordinal order. `DateTime` of Kind Unspecified is written as stored, NOT converted to UTC (the server runs on local time); Kind Utc is ISO with `Z`.

## 5. Catalog: fail-closed, one source of truth
- `Services/Audit/AuditCaptureInventory.txt` is an EMBEDDED RESOURCE of the main project and the catalog's only source of per-property classes: `Type.Property: recorded | redacted | changed-only | ignored`. It lists EVERY EF property of the 45 types, shadow ones and `AppUser`'s non-allow-listed ones (`ignored`) included. **A property missing from it is `changed-only` at runtime (one Warning), never recorded.** A test asserts catalog, file and EF model agree; its failure message gives the full path, each missing line pre-formatted in ordinal order, each stale line to delete and the rule: secrets -> redacted, free text written for a restricted reader -> changed-only (a label or annotation everyone on the page sees stays recorded), bookkeeping -> ignored, `AppUser` stays ignored unless allow-listed.
- Redacted by name too (plan list and suffixes, never `...Key`): a name match forces redacted even if the file says recorded. `redacted` and `changed-only` both write `"<changed>"` on both sides.
- **Audience test** (controller ruling after the Opus review): free text written for a RESTRICTED reader (a reason to an approver, a message or e-mail body, a private note, admin-only text) is changed-only; a label or annotation already shown to everyone who sees that page stays recorded (cut at 200). The audit log is read by admins and the row lands on the actor's desk, so the question is who may read the text WHERE IT IS SHOWN, not whether it is "free text".
- Changed-only (text never stored), eight: `Announcement.Content`, `EmailTemplateCustomization.CustomMessage`, `TimeOffRequest.Reason`, `SwapRequest.Reason`, `SwapRequest.DeclineReason`, `Company.SettingsJson`, `TimeOffRequest.Label`, `Grant.Notes` (admin-only text; the row lands on the actor's desk). `ShiftAssignment.Note`, `Chore.Notes` and `OnDuty.Notes` stay recorded (shown to everyone who sees that calendar or list; controller ruling, agreed with the reviewer).
- **Private leave** (`TimeOffRequest.Private`, original or current true; controller ruling, owner may relax): only the operation and the `Status` change are logged (no dates, no reason, no free text); a Modified private row without a `Status` change writes nothing.
- Shadow FKs `Announcement.CreatorId` and `SwapRequest.ReviewerId` are `ignored` (latent bug: same class as the old Trainee shadow FK; reported separately).
- AppUser allow-list stays the plan's 7 (`CompanyId, Role, RoleTemplateId, JobTypeId, IsActive, DisplayName, Email`); the optional extras (AccountType, Rank, DoesShifts, DoesChores, DepartmentId, HomeTypeId) are NOT added.
- Cap: over 200 captured entries in one unscoped save -> one `Auto:Bulk` row with summed counts. Hometype branch: `ShiftAssignment.GeneratedByHomeTypeId` (recorded) and `AppUser.HomeGeneratedThrough` (ignored) are added by whichever branch merges second.

## 6. The switch
- `IAuditCaptureSwitch` (singleton, starts ON) + `AuditCaptureSwitchRefresher : BackgroundService`: **reads once immediately at start, then every 30 s**, own scope, every read in try/catch (keep the last value, Warning). It reads the `FeatureFlags` table directly: only the GLOBAL row (`CompanyId == null && UserId == null`) counts; company or user rows are ignored; a missing row = ON. (`IsEnabledAsync` returns false for a missing row and caches 1 minute.)
- **Hard off without the DB:** `Audit:ChangeCapture:Enabled=false` in `appsettings` (re-read on every tick) forces the switch off; for when the database itself is the problem. No flag query ever runs inside a save.

## 7. Bulk scope (API in B2, callers in B3)
- `Begin(...)` is synchronous and sets a static `AsyncLocal` frame in the caller's context. The frame is mutable with a `Closed` flag; the interceptor walks past closed frames, and `DisposeAsync` closes the frame and restores the parent synchronously BEFORE the async summary write (so the restore is visible to the caller after `await using`, also after an exception). Counts go to the innermost open frame: suppress-only drops them, a summary frame sums. `Complete()` + dispose writes ONE row through `IAuditLogService` (it never saves other pending work); `{changes}` in the description is replaced by the total.

## 8. Not captured
- Saves with no authenticated request user (seeders incl. the 543-user one, migrations, hosted jobs, anonymous sign-in, hub methods: unverified), a save outliving its request (unverified); `ExecuteUpdate/ExecuteDelete` (~150 sites) and raw SQL; database cascades of untracked dependents (not re-verified); `AuditLog`; the excluded families; changes touching only ignored properties; switch off.
- **A detached `DbSet.Update(entity)` or `Attach` + `State = Modified`** records nothing: EF takes the current values as the original ones, so there is nothing to compare and no row (the database row does change). Today's two `Update` sites, `HomeTypeService.UpdateHomeTypeAsync` and `AnnouncementService.UpdateAsync`, receive entities their callers loaded with tracking (verified: no `AsNoTracking` on `GetHomeTypeAsync` / `GetByIdAsync`), where the originals are real. Pinned by `ADetachedUpdate_ChangesTheRow_ButRecordsNothing...`.
- **Deleting the desk the actor currently works in:** the row of a deleted desk falls back to the tenant, which is that very desk, so its id is no longer a valid foreign key for the audit row; the audit save fails, the delete stays committed, the row is lost and one Error is logged (types, operations, counts). Pinned by `DeletingTheDeskThePersonWorksIn_LosesTheAuditRow...`.
- **API-key requests:** the automatic rows name the key's owner as the actor but carry no `apiKeyId`, unlike the hand-written API rows (`AuditLogServiceExtensions`: `{"apiKeyId":N}` in Details). Pinned by `AnApiKeyRow_CarriesNoApiKeyId...`.
- The hand-written `TimeOffRequestCreated` row (private-leave dates) is outside B2 and is logged as an owner item.

## 9. B1 coexistence (R168)
- Hand-written rows go through `PersistAsync` (added to the caller's context, or saved alone). `AuditLog` is not on the list: no recursion. In a mixed save both rows land (S); an audit-row-only save triggers no extra save (S).

## 10. Risks -> tests
| Risk | Test |
|---|---|
| recursion or deadlock | guard + explicit-tx test `< 5 s` |
| stale snapshot replayed | failed / conflict / cancelled / retry / an exception inside the snapshot code |
| a bug breaks a business save | fail-open tests (SavingChanges throw, audit save fails implicit and explicit) |
| secret or free text stored | redaction, changed-only, Private leave, inventory-vs-model, sentinel scan |
| SQLite busy on the second write | FILE-backed WAL tests: a second connection holds `BEGIN IMMEDIATE` across the audit save. The production connection strings are a bare `Data Source=...` (no timeout), so the wait would be Microsoft.Data.Sqlite's 30 s default command timeout (the `PRAGMA busy_timeout=5000` in `Program.cs` covers one startup connection only). Outside a caller's transaction the nested audit save therefore runs with `Database.SetCommandTimeout(5)` (restored in `finally`); a test with the production connection string proves the wait is about 5 s (lock released by a timer at 12 s, so an unbounded wait fails the test instead of hanging). Inside the caller's transaction no bound is set (the write lock is already the caller's). |
| saves slow down | `AuditCaptureWritePathBudgetTests` |
| flag read stops the host | `AuditCaptureSwitchTests` (throwing source, first read at start) |
| `AsyncLocal` bulk-scope traps | restore in the same method, after an exception, nested, two parallel flows |

## 11. Rulings applied
Q1 two transactions (explicit = one), win criterion reworded; Q2/Q3 as documented (a moved `AppUser` lands on the new desk; a `ShiftInstance` on its `CompanyId` desk); Q4 a desk flag on that desk; Q5 the spike is deleted with the interceptor tests.
