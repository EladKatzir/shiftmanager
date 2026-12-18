# PT-26 (plan 11, B2) - design note: automatic change capture

Status: DRAFT for the Opus review, 2026-12-18. Branch `ne/audit-capture-core` from `ne/plan11` @ `4bc640f`. No product code yet.
Evidence: `ShiftManager.Tests/Spikes/PT26ReentrantSaveSpike.cs` (throw-away; 14 tests; real SQLite via `SqliteDbContextFixture`; EF Core 9.0.9; `CompanyIdInterceptor` registered first, as `Program.cs:156`). **The re-entrant save works in every case the plan names; the fallback (second context) was not needed.** (S) = proven by a spike test; the rest is design.

## 1. Mechanism
- `AuditChangeCaptureInterceptor`: singleton, registered after `CompanyIdInterceptor`; takes only singletons (`IHttpContextAccessor`, `IAuditCaptureSwitch`, logger), never a scope.
- **SavingChanges(+Async).** First `pending.Remove(ctx)` (never replay a stale snapshot, S). Return early if the guard is set, the switch is off, or the request has no authenticated user (before walking the tracker). Else walk `ChangeTracker.Entries()` (runs DetectChanges) and, for allow-listed CLR types in Added/Modified/Deleted, copy now: op, key (Modified/Deleted), classified original/current scalars. Added entries keep their `EntityEntry` for the store-generated key (S). Over 200 entries: keep counts only. Store in `ConditionalWeakTable<DbContext, Pending>`.
- **SavedChanges(+Async).** Take and remove the pending. If a snapshot entry is still Added/Modified/Deleted the caller used `acceptAllChangesOnSuccess:false`: write nothing, Warning (S; a nested save would re-insert; no production caller does it). Else set the `AsyncLocal` guard, resolve the actor, `Set<AuditLog>().AddRange`, ONE `SaveChanges(Async)`, clear the guard in `finally`. On failure: detach the rows, Error log, never throw (S). Return the outer `result` unchanged (S). The sync overloads mirror this (S).
- **Drop hooks.** The plan names `SaveChangesFailed`. **Spike finding: EF 9 does not raise it for `DbUpdateConcurrencyException`** (it raises `ThrowingConcurrencyException`); `SaveChangesCanceled` fires for a cancelled save. B2 overrides all three AND resets at every SavingChanges, so a missed hook cannot replay a snapshot (S: conflict, then the caller's retry, writes one set of rows). The hooks also fire for a failing NESTED audit save: keep them idempotent (S).

## 2. Spike matrix (all run; 14/14 pass)
| Case | Result | Evidence |
|---|---|---|
| 1 implicit tx, async (Added+Modified+Deleted) | works | 3 rows, right keys, 1 extra save, nested `SavingChanges` skipped by the guard |
| 2 explicit `BeginTransactionAsync` + commit | works, ONE tx | 1 begin, 1 commit, audit INSERT before the commit, same `TransactionId` |
| 3 explicit + rollback | works | audit rows roll back with the business rows (all stay tracked as Unchanged, like the business rows) |
| 4 `SaveWithConcurrencyHandlingAsync` | works | conflict: no row; caller's retry: one row; token not in `changed` |
| 5 sync `SaveChanges()` (implicit; explicit + rollback) | works | as 1 and 3 |
| audit save fails (implicit / explicit) | fail-open | business committed, no audit row; EF 9 savepoints keep the explicit tx usable |
| business save fails / cancelled / `acceptAll:false` | handled | snapshot dropped by the hooks; `acceptAll:false` detected and skipped |

## 3. Transactions: the plan's "same transaction" holds only for explicit ones
- **Explicit transaction** (Draft commit, approvals; 46 call sites in 29 files): the extra save joins it; commit and rollback are shared (S).
- **Implicit save: TWO transactions** (S): the business save commits, then the audit save does. If the audit save fails (S) or the process dies between them, the business change stays and its audit row is lost; the second write can also wait up to the 5 s busy timeout.
- Variant spiked (S, not the plan): the interceptor opens a transaction in SavingChanges when the caller has none and commits after the nested save (rolled back by the Failed / ThrowingConcurrency hooks; no leak seen). It makes implicit saves atomic, but every capture-list save then holds a transaction across two hooks. Recommendation: **ship the plan's simple form and state the gap** (Q1).

## 4. Actor, desk, row
- Actor: request principal (`NameIdentifier`, else an API principal's `UserId`, `AuditLogServiceExtensions.cs:50`). One lookup per request cached in `HttpContext.Items`; `AsNoTracking` + `IgnoreQueryFilters` on the SAME context with `// SECURITY-AUDITED:` (S: runs inside SavedChanges). Missing user: `UserId` null, `User #n (deleted)`, as `AuditLogService.cs:146-155`; IP and User-Agent as `:163-165`.
- Desk: the entity's `CompanyId` when `IBelongsToCompany` and > 0 (15 of the 45 types), else the tenant from `HttpContext.RequestServices.GetService<ITenantResolver>()` (not a new scope: it would lose a request's `SetCurrentTenantId`), asked once per save and only when needed (it logs at Information). 0: drop the row, Error log.
- Row shape and golden values: plan B2 and 5.5.2. Strings cut at 200 chars without splitting a surrogate pair; `Details` over 4000 chars drops the longest values first (`truncated:true`); `Description` never holds a value.

## 5. The switch
- `IAuditCaptureSwitch` (singleton, volatile, starts ON) + `AuditCaptureSwitchRefresher : BackgroundService`; 30 s tick, own scope, every read in try/catch (keep the last value, Warning).
- **The refresher reads the `FeatureFlags` table directly** (global row: `CompanyId == null && UserId == null`, `IgnoreQueryFilters`, `AsNoTracking`, `bool?`), not `IsEnabledAsync`: that returns **false** for a missing row (`FeatureFlagService.cs:72-75`), so "missing row = ON" cannot be built on it, and it caches 1 minute (30 s tick + 60 s cache = up to 90 s; `SetFlagAsync` invalidates in-process only). No flag query runs inside a save (command-counter test).

## 6. Bulk scope (API in B2, callers in B3)
- `IAuditBulkScope` (scoped) over a static `AsyncLocal` frame, restored in `DisposeAsync` even after an exception. While a frame is active the interceptor still snapshots (it needs counts) but SKIPS the nested save and adds counts to the frame. `summaryAction == null` = suppress-only (counts dropped); else `Complete()` + dispose writes one summary row.

## 7. Catalog, redaction, limits
- Static catalog per CLR type: catalog name, key kind (composite links: `EntityId` null), desk and `SubjectUserId` source, and a class per property: **Recorded / Redacted / ChangedOnly / Ignored** (`AppUser`: allow-list of 7). Redacted by name (plan list, never `...Key`); ChangedOnly = `Announcement.Content`, `EmailTemplateCustomization.CustomMessage`; Ignored = bookkeeping names + every `IsConcurrencyToken` (S).
- The frozen `AuditCaptureInventory.txt` (a person classifies every captured property) is the real secret guard; the name patterns are a net. Over 200 captured entries in one unscoped save -> one `Auto:Bulk` row.

## 8. Not captured
- Saves with no authenticated request user: startup seeders (incl. the 543-user one), migrations, hosted/background jobs, the anonymous sign-in flow, SignalR hub methods (no `HttpContext` there; unverified), a save that outlives its request (unverified).
- `ExecuteUpdate/ExecuteDelete` (~150 call sites) and raw SQL; database-side cascades of untracked dependents (EF behaviour, not re-verified); `AuditLog` itself; excluded entity families; changes touching only ignored properties; switch off; `acceptAll:false` saves.

## 9. Coexistence with B1 (R168)
- Hand-written rows go through `PersistAsync`: added to the caller's context and saved with the business change, or alone when nothing else is pending. `AuditLog` is not on the list: no recursion. In a mixed save both rows land (S); an audit-row-only save triggers no extra save (S). Both rows are intended; B3's viewer can hide `Auto:`.

## 10. Risks -> tests
| Risk | Test |
|---|---|
| nested save recurses or deadlocks | guard + explicit-tx test `< 5 s` (spike now; then `AuditChangeCaptureInterceptorTests`) |
| stale snapshot replayed | failed / conflict / cancelled / retry tests |
| secret stored | redaction tests, frozen inventory, sentinel scan |
| saves slow down | `AuditCaptureWritePathBudgetTests` (1 extra save, <= 1 actor SELECT) |
| flag read stops the host | `AuditCaptureSwitchTests` (throwing flag source) |
| implicit-save gap | a test that names it (audit failure keeps the business change) |

## 11. Open questions
1. Implicit saves: accept two transactions (recommended) or own the transaction (spiked variant)?
2. `AppUser` moved to another desk: the row lands on the new desk only (current `CompanyId`). Also the old desk?
3. `ShiftInstance.CompanyId` is provenance, not ownership: an instance edited by another desk lands on the creator's audit page. Accept?
4. `FeatureFlag` (no desk): the row lands on the Owner's selected desk. Accept?
5. Delete the spike when B2's tests land (keeps the plan's +103 exact)? Assumed yes.
