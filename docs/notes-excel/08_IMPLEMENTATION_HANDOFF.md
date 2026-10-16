# 08 — Implementation Handoff (read this first)

**Prepared:** 2026-10-14/16 on branch `notes-excel` @ `e02fd55` (research + planning only; no application code changed). **Readiness: READY.**
- All 16 product decisions recorded (`04` §9.2, 2026-10-15); release model: **one go for every desk** (no pilot).
- The security fixes DEF-ODX, DEF-APIKEY and DEF-AES are part of this release (P0-07, P0-08, P0-09).
- **Round 2 (2026-10-15):** the non-product blockers were closed on an isolated copy — see `03` §5 and `04` §1.
- **Final multi-agent plan review (2026-10-16):** five reviewers (spec coverage, code grounding, security, QA/release, front-end/realtime) raised 108 findings.
  - Every finding is resolved in the docs: `09_REVIEW_RESOLUTIONS.md` maps each one to where it was fixed.
  - Twelve review decisions were taken by the user (RD-01…12, `04` §9.3). Among them: the **always-on set**, area-wide shift types, keeping the existing API keys, the synthetic-data rehearsal, and the Owner-scope limitation, which is accepted for now.
  - The plan now has **46 tasks**.

## 1. What this project does
Adds, to every ShiftManager calendar, calendar-local **Free Text** (one multiline value per semantic cell or date header) and multi-author **Cell Notes**, with three interaction modes (Regular / Quick Entry / Free Text), Excel-like keys, autosave, conflict detection, revision history, live updates that never destroy an editor or a Quick Entry input, draft staging, and read-only projections (By Shift ↔ By Person indicators, Overview → Team). Structured events keep their workflows; legacy notes A/B/C stay readable and manageable but are no longer created. Eleven small fixes (security, privacy, translation) ship always on.

## 2. Which documents are authoritative
1. Product spec `C:\Users\katzi\Downloads\ShiftManager_Calendar_Redesign_Product_Spec.md` (Decisions 1–43, AC 1–24) — product intent.
2. The user's **decisions**: PDR-01…16 (`04_GAP_AND_RISK_REGISTER.md` §9.2) and RD-01…12 (`04` §9.3), with the deliberate spec deviations they cause (`05` §16). They override the spec where they differ.
3. `05_PROPOSED_ARCHITECTURE.md` — technical design.
4. `06_IMPLEMENTATION_PLAN.md` — the task list (execute in dependency order, honour gates; each task names its model).
5. `07_ACCEPTANCE_TEST_MATRIX.md` — definition of acceptance (AC 1–24, NT-01…76, RT-01…15).
6. `09_REVIEW_RESOLUTIONS.md` — why the plan looks the way it does after the final review.
7. Evidence (not instructions): `01_CURRENT_VS_TARGET.md`, `02_ARCHITECTURE_AND_WIRING.md`, `03_BROWSER_VERIFICATION.md`, `evidence/`.

## 3. Independently verified (browser, isolated DB copy)
* All six views render from one `ExcelCalendarTable`; row ids `shift-`/`user-`/`dutytype-`; Team uses `data-calendar-type="overview"`.
* Legacy A/B/C create/display/delete paths and their scopes (A per Shifts calendar incl. cross-desk; B molecule-wide with in-app notification; C desk-scoped).
* Defects still present: **B1** (On-Call QE assigns user 1), **B2** both paths, **B5** (On-Call discard; on Shifts Tab **commits a day note**), **B6** help text, dead fill handle, **OnDuty.Notes → CSS injection**, **hidden C with data loss on re-save**, Delete button always visible, touch capture pre-empting every mode, live refresh destroying QE input, `location.reload()` on Overview/On-Call/Chores, Overview QE blocking double-click, cross-desk Team dropping C and time-off, row-less calendars hiding headers.
* Server-side enforcement of A/B/C rules for employee, cross-desk director, other-molecule admin (403/400 as expected); note-only employees can create A; employees can assign on-call.
* Baseline: **2161/2161** tests green (Release, serialized); perf baseline of dense grids.
* **Round 2:** B4 and B3 verified; 9 more personas × 6 views × 8 server probes (note writing is universal); a second Project created through the admin UI — notes, reads, Team and realtime joins isolated, but **on-duty create/delete and `AssignEmployee` leak across Projects** (DEF-ODX, DEF-AES, S1); REST v1 and archive import write `OnDuty.Notes` into the chip style; Draft commit destroys other sessions' open inputs; web swap approval always declines; archive round trip broken; B emails use the writer's language; switched-desk member gets no live update and a wrong Chores projection; touch-capable desktop + mouse hides the QE toggle and routes clicks to the sheet; axe proxy findings; Hebrew "יום בים" falls to "Add day note".

## 4. Not verified (do not assume)
* Real touch hardware (emulation only, BV-20); real screen readers (axe-core proxy only, BV-21).
* The exact reported direction of B3 (needs 00:00–03:00 Israel time — root cause verified).
* Production legacy-note volumes and first-start time on production-size data. Both are handled by the synthetic rehearsal (RD-07).
* SignalR transport on production IIS (on-site checklist).
* WebOptimizer cache headers (handled by the CSS cache rule plus a warm-cache check).
* Found by the final review **in code only, not reproduced at runtime** (the review was read-only):
  * the Draft Mode and `/Assignments/Manage` paths of DEF-AES;
  * the unscoped REST/public/rotation duty writers of DEF-ODX;
  * the On-Call area list crossing Projects.

  P0-07/P0-09 write failing tests for them first.

## 5. Chosen architecture (one paragraph)
**Identity and storage**
* `CalendarRef` + canonical `ScopeKey`: `shifts:{m}:{jt|tech}[:tab{id}]`, `chores:{m}`, `onduty:{area}`, `overview:{desk}`, plus `CalendarKey`, which drops the tab part.
* `CellAnchor`: header / person-day / shift-slot / duty-slot, with a date and a target id.
* A **Project-bounded resolver** keeps annotations isolated, even from Project-scoped grants.
* Tables: `CalendarFreeTexts` (+ revisions), `CalendarCellNotes` (+ revisions), `UserCalendarModePreferences` and `DraftAnnotationChanges`. Each has a unique non-null anchor key and an integer `Version` for concurrency.

**Rules and endpoints**
* One validator and one authorizer; the authorizer's pure rules feed both the endpoints and the view models.
* Endpoints live under `/Api/Calendar/Annotations/*`, following the row-id invariant (scope comes from the row: 404 before 403).
* Rights: Free Text on shared cells is for assigners, and on person-days for the person or an assigner. Cell Notes are open to every viewer with note permission. Overview Free Text follows spec D21.

**Live updates and front end**
* A content-free `AnnotationChanged` event patches cells with server-rendered `GET CellFragment`.
* Hub joins follow view rights (switch on).
* Body-portaled editor and notes panel; one `CalendarEditGuard` protects every open input, including Quick Entry. A per-anchor save queue handles saves, and a writer ignores its own echo.
* Reload-based pages switch to in-place refresh (switch on). Legacy create endpoints return 400 `LEGACY_WRITE_DISABLED` while the switch is on.
* In Draft Mode, annotation edits are staged and published on commit after a clash dialog (FND-07, UI-06).

**Release**
* **One release for every desk**, controlled by a single global switch `FF_CALENDAR_ANNOTATIONS`: dark during development, `F(...)` at release.
* An approved always-on set ships regardless of the switch: P0-01..04, P0-07..09, P0-11, and the P0-10 fixes for existing JS translation gaps (RD-09).
* Three startup migrations, applied in this order: API keys, a VACUUM-only migration (safe to re-run), then annotations.

## 6. Implementation order
1. **Phase 0:** test infrastructure, harness and golden baseline, the always-on fixes, the switch, the security fixes (P0-08 before P0-07).
2. **Phase 1:** foundation — identity, schema, service, authorizer, API/realtime, mode preferences, draft staging.
3. **Phase 2:** interaction layer on Shifts By Shift, including the draft UI (UI-06).
4. **Phase 3:** slices — Shifts → Chores → On-Duty → Overview → EVT-03 → Team.
5. **Phase 4:** projections (EVT-01, EVT-04 → EVT-02).
6. **Phase 5:** legacy, notify, export.
7. **Phase 6:** QA and the synthetic-data rehearsal, then the on-site check.

Calendars are built one at a time but **released together in one cutover**. Details, dependencies and gates are in the `06` "Phase map".

## 7. First concrete tasks
1. **P0-10** (Razor partial renderer, second fixture context, JS localization test) and **P0-06** (E2E harness: PowerShell 5.1 runner, plain-Python runner, fresh DB copy per run, `SM_DB` assertion, golden baseline at `e02fd55` with relative dates).
2. **P0-01, P0-02, P0-03, P0-04, P0-11** (always-on fixes), **P0-05** (switch).
3. **P0-08** (API keys, migrations 1–2), then **P0-07** (on-duty scope) and **P0-09** (shift-assign scope incl. Draft Mode and `/Assignments/Manage`).
4. All decisions are recorded (`04` §9.2/§9.3) — no task is gated and no expected result is left open.

## 8. How to run the app (never touch the user's :5000 instance or `app.db`)
```powershell
# isolated instance on 127.0.0.1:5199 with a fresh DB copy (scripts created in P0-06; Windows PowerShell 5.1 — pwsh is not installed)
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1      # stop (LISTENING on 127.0.0.1:5199, path-checked) → publish → copy the frozen snapshot → start the apphost
#   modes: -Build <sha> (git worktree, e.g. e02fd55 baselines) · -KeepDb · -CopyOnly · -Environment Production (release-state steps) · -Mail
# manual equivalent (what the research used):
dotnet publish ShiftManager.csproj -c Release -o $env:TEMP\sm-notes-pub
#   copy the DB with the SQLite online-backup API (python: sqlite3 'file:app.db?mode=ro' → backup)
#   cd $env:TEMP\sm-notes-pub; $env:ASPNETCORE_ENVIRONMENT='Development'
#   $env:ConnectionStrings__Default='Data Source=<copy>'; $env:Backup__Directory='<temp dir>'
#   dotnet ShiftManager.dll --urls http://127.0.0.1:5199   (startup ≈ 45 s; migrations + seeders run on the copy)
```
Stop the isolated instance before every publish (never publish into a running instance's folder — CLAUDE.md §3). After any JS/CSS edit: stop → republish → start, and confirm a **string literal** you added appears in `curl http://127.0.0.1:5199/js/<file>.js` (served files are minified; names/comments are stripped).

## 9. How to run tests
```powershell
dotnet test ShiftManager.Tests/ShiftManager.Tests.csproj -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1
# one class: add --filter "FullyQualifiedName~CalendarAnnotationServiceTests" before the "--"
```
* **Count rule:** ≥ 2161 plus new tests, minus only tests a task names as rewritten or removed (no unexplained drop).
* Debug builds fail while the user's `bin\Debug` app runs. Use Release, or ask the user to stop it (CLAUDE.md §3; never kill it).
* E2E, against the isolated instance:

  ```powershell
  $env:SM_TEST_PWD = '<dev seed password from Data/SeedData/BulkTestUserSeed.cs>'; python tests\e2e\notes-excel\run_e2e.py
  ```

  This is a plain-Python runner (pytest is not installed and not needed). It refuses to run if `SM_DB` is not the instance's database.

## 10. Browser-testing requirements
A UI-affecting task is done only when its browser test passes on the isolated instance with evidence (network log, DB before/after, screenshot). Every run must cover:
* **Sessions and personas:** two concurrent sessions where collaboration matters.
* **Hebrew:** `kabar.hir@test`, PreferredLanguage he-IL — the culture cookie is ignored when logged in. Hebrew runs assert that no English fallback strings appear.
* **Devices:** 412 px touch emulation, plus a touch-capable desktop context used with the mouse; keyboard-only.
* **Accessibility:** local axe (`tests/e2e/notes-excel/lib/axe.min.js`) injected with `bypass_csp=True` in the test context only. The app's CSP blocks CDNs; never relax the CSP itself.
* **Switch-off check:** `compare_baseline.py` must show only the always-on delta.
* **Mixed browsers:** old JS served through route interception (NT-66).
* **Warm cache:** new CSS loads without a hard refresh.

Harness rules are in the P0-06 harness README (the evidence is in `03` BV-03/BV-07):
* With the switch off, Overview/On-Call/Chores reload themselves on live events. Run API calls from the Shifts page and listeners from `/My`.
* Wait on conditions, never fixed sleeps.
* Lazy rows hide everything past row 50 until scrolled (the harness reveals them).
* Use relative future dates, and prefix data with `QA-`.
* DB fixtures go only through `db.py fixture_write()`.

## 11. Known blockers and risks
* All product and review decisions are recorded (`04` §9.2/§9.3).
* **Security fixes are in this release and always on:**
  * P0-07: every on-duty writer scoped to the target person, including REST, the public page, drafts and rotation.
  * P0-08: API keys stored as a hash only, revealed once to the owner, REST credited to the owner, existing keys kept (incl. keys without a request row, RD-08); keys of deactivated owners refused until reactivation (RD-10).
  * P0-09: shift assignment authorized by the shift type's scope in the live, Draft Mode and `/Assignments/Manage` paths, including area-wide types.
* **Accepted limitation:** Owner/Project-scoped grants and unscoped `AdminAccess` in existing write paths (DEF-PRJ, RD-04). Annotation endpoints and views are isolated regardless; the Owner Hub personal-data export (AdminAccess) is not.
* Separate tickets: DEF-B2 (AC 11 tests must not depend on cancel/delete of approved leave), DEF-SWAP, DEF-OCAREA, DEF-ODREAD, DEF-IMPORT, DEF-HEQE, DEF-MAIL, DEF-B3, DEF-AUDTXT-AB.
* Startup migrations on production: rehearsed on full synthetic data and timed against IIS's 120 s limit (MIG-01/11).
* Mixed old/new browsers after deploy: legacy endpoints return 400 with a reload message (MIG-04).
* The app's own pre-migration backup is not a release backup (MIG-10).

## 12. Never change without explicit approval
* Scheduling rules: BusyService, approvals, cancellation, capacity, eligibility.
* Draft commit, except the approved P0-09 (scope and stamping) and FND-07 (annotation pass, 409) changes.
* Grant definitions, role templates and `GrantService` semantics.
* ICS/REST/archive/import contracts.
* Personal-data export beyond the approved PDR-07 change.
* Destructive migrations or down-migrations, other than the approved P0-08 plaintext nulling.
* Existing legacy data (no conversion or deletion).
* `calendar.css`/`components.css` for this release's styles (CSS cache rule).
* `FinalProductPublish/`.
* The CSP.
* Pushing or merging branches.

## 13. When is a phase finished?
When its gate in `06` holds:
* tests failed first, then pass;
* the full suite is green under the count rule;
* the phase's AC/NT rows in `07` pass on the isolated instance, with stored evidence;
* with the switch off, `compare_baseline.py` shows only the always-on delta;
* the summary lists **Deferred Items** explicitly (CLAUDE.md §5).

Final ship requires the Opus validation "Did we do everything correctly?" and the user's go decision after the synthetic rehearsal and the on-site check.
