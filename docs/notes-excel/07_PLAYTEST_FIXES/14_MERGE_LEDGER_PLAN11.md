# 14 — Merge ledger for plan 11 (colours, audit, tabs) + T0 (parallel tests)

Written by the plan-11 controller session, started 2026-12-18. **Audience: the future session that verifies every branch was merged correctly.** The controller updates this file at every merge; if a row is still `TBD`, that step has not happened yet. Facts in this file are what the controller observed; each "recipe" in §8 lets you re-prove them without trusting the controller.

## 0. Start here (verifier)

1. Read §1 (sources of truth) and §2 (who else wrote to `notes-excel`), then §3 (the rules the controller followed).
2. Fill the **expected merge list** from §4 and run the recipes of §8 top to bottom. Each recipe says what "pass" looks like.
3. Compare §5 (stage suite results) with a fresh full run on the final tip: **count, not just green**.
4. Read §6 (conflict log): for each resolved conflict, confirm that no value from either side was lost.
5. Read §7 (deviations) and §9 (open items); the owner decided every deviation, the "unverified" list is what nobody has seen yet.
6. Clean up (§10) only when the owner says so.

If `scripts/Verify-Plan11Merge.ps1` exists (see §8.0), run it first: it automates recipes 8.1-8.9.

## 1. Sources of truth (all under `docs/notes-excel/07_PLAYTEST_FIXES/`)

| File | What it is |
|---|---|
| `11_PLAN_COLOURS_AUDIT_TAB_GAPS.md` | The approved plan: batches A1, B1, B2, C1, A2, B3, C2, R; §5.2 lists the new test files and case counts per batch; §6 the win criteria and the owner's 15-step checklist |
| `13_HANDOFF_IMPLEMENT_COLOURS_AUDIT_TABS.md` | The controller's handoff (rules, wave table) |
| `10_PLAN_JUSTICE_REDESIGN.md`, `12_HANDOFF_IMPLEMENT_JUSTICE.md` | The parallel Justice plan; it merged first |
| `06_CONTROLLER_DECISIONS.md` | The controller's decision rows (a plan-11 D-row is added at the end) |

## 2. Who else wrote to `notes-excel` (read before judging a conflict)

Three sessions ran at the same time on this repo (the owner confirmed on 2026-12-18):

| Session | Branches | Touches that overlap plan 11 |
|---|---|---|
| Justice redesign | `justice/b1-core` .. `b6-retire`, `justice/final-fix` | The three calendar host pages, the resx pair, `_LocalizationScript.cshtml`, `Users.cshtml(.cs)`; deleted `wwwroot/css/justice.css`. B1-B6 merged before plan 11 started (base `2829c15`); `final-fix` (`a5de8ff` at the time of writing) merged later: see §4 |
| Plan 11 (this ledger) | `ne/colour-blueprints`, `ne/audit-d27`, `ne/test-parallel`, then the later batches | n/a |
| Hometype sub-label + qualification chips + auto Home sync | `feat/hometype-sync` (plan: `docs/superpowers/plans/2026-12-17-hometype-qualification-chips.md`) | **Overlap map below** |

Overlap map with the hometype session (from its plan's file list; check each at merge time):

| File | Plan-11 batch | Hometype change |
|---|---|---|
| `Pages/Admin/HomeTypes/Index.cshtml(.cs)` | B1 (home-type audit rows) | usability pass, create/edit/delete for מפ"צ |
| `Services/IHomeTypeService.cs` (+ `HomeTypeService`, `HomeMaterialiserService`) | B3 (bulk capture) | hooks that regenerate HOME rows |
| `Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml`, `ViewComponents/ExcelCalendarTableViewComponent.cs` | A2 (solid fill) | sub-label + qualification chip |
| `Models/ShiftAssignment.cs` + new migration `AddHomeRotationProvenance` | B2 (capture inventory: every captured property must be classified) | new column `GeneratedByHomeTypeId` |
| `Program.cs` | B2 (interceptor registration) | registers `HomeRotationTopUpJob` |
| `Data/SeedData/RoleTemplateSeed.cs`, `RoleTemplateAutoGrantTests.cs` | none | grant `ManageHomeTypes` to templates 2, 3, 5 |

Whichever branch lands second merges the other in, resolves keep-both, and re-runs its focused tests plus the affected classes. If the hometype session lands first, the capture-inventory test of B2 must classify `GeneratedByHomeTypeId` (a person signs the classification).

## 3. Rules the controller followed (so you can check them)

- **Branches:** one worktree branch per batch, cut from the `notes-excel` tip, merged with `--no-ff`; never merged into `dev` or `release`; nothing pushed; `FinalProductPublish/` untouched; no version bump (decided once after both plans are merged; 6.3.0 was suggested).
- **Models:** Sonnet builders, Opus reviews (A1, B1, B2 design note + code, A2, B3, C1, T0; C2 Sonnet). 3 builders at once.
- **Tests:** RED test first. Builders ran **focused** tests + the switch-off pins only (owner decision 2026-12-18, overrides plan §0). **One full serialized suite per stage**, run by the controller in its own worktree. After a stage-suite failure: fix, re-run only the failed tests plus the classes the fix could affect (wider when shared code was touched); if the last verification of the final tip was such a targeted run, the final report says "no full green run on the final tip".
- **E2E / browser:** run once per stage by the controller on lanes 4 or 5 only; no flake re-runs when the baseline control passes. Lane 1 (:5199) is the owner's playtest, lane 3 was Justice's, :5000 never touched.
- **No merge into `notes-excel`** while another session was merging or running a suite in the main checkout (owner rule). The merge dates in §4 reflect that.
- **Commits:** no attribution lines, no amend, `packages.lock.json` restored before each commit, no `packages/*.zip`.

## 4. Batch ledger (one row per merge; the controller fills it in)

Plan deltas are the plan §5.2 figures. "Actual" is what the builder reported and the controller confirmed. Any difference needs a reason in the last column; an unexplained one blocks the merge.

| Batch | Branch | Cut from | Branch tip | Review (model, verdict) | Merge commit on `notes-excel` | xUnit Δ plan / actual | Node Δ plan / actual | Notes |
|---|---|---|---|---|---|---|---|---|
| Justice `final-fix` (other session) | `justice/final-fix` | `2829c15` | TBD | n/a | TBD | n/a | n/a | merged before plan-11 stage 1 |
| T0 parallel tests | `ne/test-parallel` | `2829c15` | TBD | TBD | TBD | 0 / TBD | 0 / TBD | owner request, not in plan 11 |
| A1 colours: helper, storage, Blueprints, preview | `ne/colour-blueprints` | `2829c15` | TBD | TBD | TBD | +196 / TBD | +48 / TBD | |
| B1 audit D27 + ADFS sign-ins | `ne/audit-d27` | `2829c15` | TBD | TBD | TBD | +123 / TBD | 0 / TBD | parity tests live in `PlanElevenAuditResxParityTests` (own file, to avoid an add/add conflict with A1's `PlanElevenResxParityTests`) |
| C1 tabs editor: gaps 1-4, 7-9 | `ne/tabs-editor` | TBD | TBD | TBD | TBD | +68 / TBD | 0 / TBD | started in stage 2 (T0 took its stage-1 slot) |
| A2 colours paint: every view, print, keys, palette fixes | `ne/colour-paint` | TBD | TBD | TBD | TBD | +152 / TBD | TBD | |
| B2 audit capture core | `ne/audit-capture-core` | TBD | TBD | TBD | TBD | +103 / TBD | 0 / TBD | design note reviewed before code |
| B3 audit bulk + viewer | `ne/audit-capture-bulk-viewer` | TBD | TBD | TBD | TBD | +80 / TBD | 0 / TBD | |
| C2 tabs roster (gap 5) | `ne/tabs-roster` | TBD | TBD | TBD | TBD | +10 / TBD | 0 / TBD | |
| Ledger (this file) | `ne/controller-ledger` | `2829c15` | TBD | n/a | TBD | 0 | 0 | docs only |
| R release (Help, notes, version, FinalProductPublish) | none yet | | | | | | | only when the owner asks |

Expected total after all merges = (baseline on the post-Justice tip) + 732 xUnit (T0 adds none) and baseline Node + 48. The plan's own total was 9638 -> 10370 (+732); the Justice B6 commit message expects 10144 for the base, so the plan-11 final figure is expected near 10876, **to be confirmed by the baseline run** (§5).

## 5. Stage suite log (one full serialized run per stage, in a controller worktree)

| Stage | Contents | Tip tested | Command | xUnit passed / failed / total | Node | Wall time | Failures and how they were closed |
|---|---|---|---|---|---|---|---|
| Baseline | post-Justice, before plan 11 | TBD | `dotnet test --no-build -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1` | TBD | TBD | TBD | |
| 1 | T0, A1, B1 | TBD | same | TBD | TBD | TBD | |
| 2 | C1, A2, B2 | TBD | same (or the parallel default if T0 landed) | TBD | TBD | TBD | |
| 3 | B3, C2 | TBD | same | TBD | TBD | TBD | |
| Browser/e2e | per stage | TBD | `tests\e2e\notes-excel\run_isolated.ps1 -Lane 4|5` + the batch scripts | TBD | | | |

## 6. Conflict-resolution log

Every merge that conflicted: file, which two sides, how it was resolved, and how "no value lost" was checked (resx: key counts and a diff of keys before/after; code: both sides' tests green).

| Merge | File | Sides | Resolution | Check |
|---|---|---|---|---|
| TBD | | | | |

## 7. Deviations from the plan (all decided by the owner or recorded here)

1. **T0 added** (owner request 2026-12-18): make the shared `:memory:` SQLite test setup safe for parallel runs; takes the stage-1 slot of C1; C1 starts with stage 2.
2. **Stages instead of waves**: Stage 1 = A1, B1, T0; Stage 2 = C1, A2, B2; Stage 3 = B3, C2. Three agents at once, one full suite per stage (owner 2026-12-17/18), focused tests for builders.
3. **Work started before "Justice is done"** with the owner's OK (2026-12-18); worktrees cut from `2829c15` (Justice B6); merges into `notes-excel` wait for the owner's go and for `justice/final-fix`.
4. **B1 parity-test file** is `PlanElevenAuditResxParityTests.cs` instead of appending to `PlanElevenResxParityTests.cs` (parallel batches, avoids an add/add conflict).
5. **Expected baseline** is 10144 (B6 commit message), not the 10137 the owner estimated; the real figure is whatever §5 says.
6. **B1 review (Opus, 2026-12-18): REQUEST CHANGES, then fixed** (M1 ADFS audit-spam: rows only when Griffin is enabled + rate limit 10 per 15 min per IP; M2 duty-rotation AddUser/RemoveUser/Reorder now load the rotation through the desk filter before calling the service, closing an old cross-desk hole; M3 wrong "no tenant filter" comments/notes; plus F3, F4, F7, F9). Open from that review (not fixed, for the owner/merger): F1 ADFS failures of a known user other than a deactivated one are filed as "unknown account"; F2 the HomeTypes assign row counts people with the same molecule filter as the service (re-check after the hometype branch adds its rank filter, or make `AssignUsersAsync` return the changed ids); F5 a person outside the desk is written "#id (deleted)" and `SaveUserOverrideAsync` accepts any user id (pre-existing); F6 test gaps (service Fail after the guard passes, HomeTypes delete returning false); F8 name lookups run outside the audit service's never-throw boundary.
7. **A1 builder report (b9e40db, 17 commits):** xUnit +196 and Node +48 exactly as planned per file; focused run 1199/1199; build warnings identical to base (3091). Builder-reported deviations/findings: (a) pre-existing authz quirk: `GrantService.MatchesAnyGrant`'s own-molecule fallback ignores areaId, so a molecule-scoped EditShiftTypes holder can edit an AREA-scope shift type of another area (all Blueprints edit handlers); (b) the plan's premise "a Schedule-Table type made outside molecule mode has MoleculeId null and cannot be coloured" cannot occur because `CK_ShiftType_Molecule_Scope` makes the row unstorable, so the Help text/release notes must not claim it; (c) own partial `_ShiftColorCreateFields.cshtml` and class `ShiftColorPreviewViewModel`; (d) EventId 17071 for `LogShiftColorFailed`. Commit `9fece52` alone does not build page tests green (a mistyped `git add`), `34a4830` completes it; HEAD is whole.
8. **C1 builder report (f76d0cd):** xUnit +75 (plan rows sum 72, plan header +68; extra Facts: coverage hidden-tab test, two resx-parity Facts; the `AuditEntity_ShiftTab` row moved to its own parity file `PlanElevenTabsResxParityTests`). One unplanned existing-test edit: `LocalizationScriptSwitchTests.PinHebrew` re-captured (gap 8 changes a Hebrew key written into every page by `_LocalizationScript.cshtml`; new SHA starts `B71E53E0`; **re-take it after every merge that changes Hebrew keys that script emits**). Behaviour change to judge: with no visible tab the coverage warning is silent. `AuditAction_ShiftTabCreated/Updated/Deleted` have no resx labels (pre-existing), Moved/Hidden/Shown do.
9. **A1 review (Opus): APPROVE WITH MINORS, conditional; fix round sent** (Edit-color button was `btn-ghost` = black text on dark rows -> `btn-secondary`; Help last sentence rewritten without "molecule mode"; Hebrew wording; preview time trimmed to HH:mm; EventId moved out of the Griffin band 17000-17099). **OPEN ITEM, HIGH PRIORITY, PRE-EXISTING SECURITY (owner decision, not in plan 11):** `GrantService.MatchesAnyGrant`'s own-molecule fallback (~GrantService.cs:323-326) ignores areaId, and `ShiftTypeEditPolicy` (~:39-40) passes only areaId for an Area-scope type, so any molecule-scoped `EditShiftTypes` holder (role templates 2, 3, 5) can edit/rename/re-time/colour/**delete**/hide the Area-scope shift types of ANY area or project through the Blueprints handlers (~Blueprints.cshtml.cs:484,548,594,646,809,897) and the legacy Table page. Same area-only call pattern in `AreaPalette/Index.cshtml.cs:40` and `Admin/Settings/Index.cshtml.cs:104` (not verified exploitable). Reviewer's narrow fix (narrows only): in `ShiftTypeEditPolicy` Area branch also require a CanOwn EditShiftTypes grant that really reaches the type's area (own area via area grant, project grant of the area's project, or molecule grant whose molecule is in that area), +4 tests (EditorAll colouring/renaming/deleting an Area-2 type -> 403 and unchanged, own-area type still 200). Do not change `GrantService` itself without a separate audited batch. Also open: Table page "Add custom shift row" outside molecule mode fails at save (`CK_ShiftType_Molecule_Scope`, pre-existing) -> release-notes known limitation; A1's e2e `test_p11a_shift_colours.py` not run yet (plan §6.2 A1 criterion unmet until it runs on a lane); the A1 Help FAQ describes A2 behaviour (paler past days, print edge): do not release A1 without A2.
10. **C1 review (Opus): APPROVE WITH MINORS; fix round sent** (CS0108 new warning from a `Redirect(string?)` helper hiding `PageModel.Redirect`; +2 coverage tests for the no-visible-tab behaviour change; labels for ShiftTabCreated/Updated/Deleted; Help and Hebrew wording). **MERGE INSTRUCTION FOR THE FINAL MERGE INTO `notes-excel`:** `notes-excel` has moved on from 2829c15 (Justice closeout, tip 1bc2948 or later): commit `9dd25c2` re-captured `LocalizationScriptSwitchTests.PinHebrew` (`D033557C...`) and the final-fix wave changed `PinEnglish` (`9E10256B...`) and edited `_LocalizationScript.cshtml`. C1's own `PinHebrew` change (gap 8 rewords `CalendarTab_OffTabWarning`, a Hebrew key that script writes into every page; new SHA starts `B71E53E0` on the 2829c15 base) WILL CONFLICT in `LocalizationScriptSwitchTests.cs`: keep both comment blocks, take notes-excel's `PinEnglish`, and RE-CAPTURE `PinHebrew` on the merged tree (run the test, take the SHA it prints); any other batch that changes a Hebrew key this script emits needs the same. **Ruling (controller):** the PinHebrew re-capture is ACCEPTED: it is forced by the planned gap-8 wording change and the changed key is the only one the script writes that differs; `LocalizationScriptSwitchTests` is not one of the four named switch-off pins of plan §0/§5.8. Open follow-ups (outside C1's files): hidden tabs are now reachable from the UI but `QuickAddDayNote.cshtml.cs:~238` still accepts a day note on a hidden tab and `GetShiftsData.cshtml.cs:~112-123` still filters by a hidden tab and keeps a third copy of the always-on rule.
11. **B2 design (Opus review: GO WITH CHANGES; accepted).** Spike proved the re-entrant save works (14/14, explicit tx, rollback, concurrency helper, sync, fail-open). Rulings: implicit saves are TWO transactions (win criterion reworded: an audit failure or a crash between loses the audit row, never the business change); `SaveChangesFailed` is NOT raised for a concurrency conflict (clear the snapshot also in `ThrowingConcurrencyException` and `SaveChangesCanceled`); fail-open also inside SavingChanges; catalog fail-closed (unclassified property = changed-only); inventory = embedded resource (one source of truth); `TimeOffRequest.Private` rows log operation + status only (controller ruling, owner may relax); reasons and `Company.SettingsJson` changed-only; shadow FKs `Announcement.CreatorId`, `SwapRequest.ReviewerId` are a latent EF bug class (no fluent mapping), reported separately; the capture switch has an appsettings hard-off key. **For the final merge:** (a) the hometype branch adds `ShiftAssignment.GeneratedByHomeTypeId` (classify recorded) and `AppUser.HomeGeneratedThrough` (ignored) in the capture inventory: whichever branch merges second must add those two lines, and the frozen-inventory test will fail until it does; (b) hometype's sync hooks (`HomeTypeService.GenerateHomeShiftsAsync`, `RemoveGeneratedHomeAsync`) save ~120 rows per user per save: the 200 cap applies per SaveChanges, so a rename re-sync writes up to 199 auto rows per user: B3's suppress-only bulk scope must be placed INSIDE `GenerateHomeShiftsAsync` (and `RemoveGeneratedHomeAsync`) on the merged tree, not at the page call site; the hometype top-up job has no request user and is never captured; (c) `Program.cs` is touched by B2 AND the hometype plan (a hosted job): keep both.
12. **Hometype session facts (its message, status not final; its tip 2a7877e on base 2829c15, 13 commits, ETA ~1-1.5 h):** it adds migration `20261218010221_AddHomeRotationProvenance`; the model snapshot `Migrations/AppDbContextModelSnapshot.cs` must be REGENERATED (not hand-merged) after Justice's `20261216234657_AddUserOnDutyPool` is in; its `site.css` bundle stamp is `73a62736d066` because it appended to `calendar.css`: **whoever merges last recomputes the stamp** (`SiteCssBundleStampTests` prints the value). Plan 11's `shift-type-colors.css` is linked directly by `_Layout.cshtml:158`, NOT `@import`ed by `site.css`, so it does not enter the stamp (verified by grep on `ne/plan11`). Plan 11 itself has NO migration. The hometype session agreed to the protocol (done-report to both, then stop; last only if it already holds both reports) and noted its `IAuditLogService` ctor param stays LAST, Program.cs keep-both, A2 additive on `_CalendarRow`.
13. **A2 builder report (tip 6f7ea99, cut from eed64c7, 8 commits):** xUnit +149 vs plan +152: the three Justice dark-text pins (`.drill-chip-branch`, `.drill-menu-item.dm-molecule`, `.ab-period-pill-b`) were DROPPED (-3, selectors exist nowhere in the product; `justice.css` is dead); the product has six palette text uses (calendar.css:3481 onduty, components.css:2337-2340 busy badges, site.css:7308 rank-badge.officer), all pinned in both dark forms in `shift-type-colors.css`. Known and not fixable here: dark `--chore` and `--chore-text` are BOTH #F4D35E (chore badge in dark mode has no contrast). Focused: 235/235 (A2 classes + all SwitchOffPin classes + SiteCssBundleStamp + LocalizationScriptSwitch) and 1171/1171 (touched-file classes); pins NOT re-captured; e2e steps 2-10 written, NOT run. Other deviations are in the builder report (pale-contrast tolerance 1%+0.01, effective v2 re-dim values, a text-entry chip in a past cell next to a coloured chip is re-dimmed). Merge will conflict (keep-both) in both resx, `Shifts.cshtml(.cs)`, `Team.cshtml`, `_CalendarRow.cshtml`, `ExcelCalendarTableViewComponent.cs`, `OverviewCalendarBuilder.cs`, `_Layout.cshtml`. **The hometype session's new sub-label and qualification-chip classes are unknown to `ShiftTypeColorDescendantCoverageTests` and to the `--stc-ink` descendant list: after both are merged, add those selectors to the `:is(...)` ink list and re-run that test.**
14. **B2 builder report (tip 0d57a62, includes ne/plan11 @ 6592ab9):** xUnit +275 vs plan +103 (golden theory rows 45 types x 2 + extras; the spike's 14 deleted; per-file table in the builder report); focused: all 275 pass, `FullyQualifiedName~Audit` 967/967, `IntegrationTests` 170/170, resx 6399=6399 with no resx edits. Deviations: AppUser optional allow-list extras NOT added; entity-type names lowercase `company`/`molecule`/`area` + `AppUser`/`EmailTemplate`; `ShiftAssignment.Note`, `Chore.Notes`, `OnDuty.Notes`, `Grant.Notes` recorded (review to rule); extra changed-only: `TimeOffRequest.Label`, `Announcement.Content`, `EmailTemplateCustomization.CustomMessage`; seam `IAuditCaptureFlagSource`. Latent bug found: shadow FKs `Announcement.CreatorId`, `SwapRequest.ReviewerId` (no CLR property, no fluent mapping): needs its own task. Opus review of the code in progress.
15. **T0 builder report (tip 746ace2 on 2263a42 on 2829c15):** the owner's `:memory:` contention hypothesis was WRONG. Root cause: xunit v2 with `MaxParallelThreads=N` installs a FIFO `MaxConcurrencySyncContext` and posts every collection start up front, so awaiting tests resume behind all unstarted collections (a 2x`Task.Delay(30)` test took 1198 s; the 6 failures of a baseline 8-thread run were all `HttpClient.Timeout 100 s` in WebApplicationFactory tests). Fix 1 `2263a42`: `Helpers/BoundedParallelTestFramework.cs` (assembly `[TestFramework]`, semaphore around `RunTestCollectionAsync`, no sync context). Fix 2 `746ace2` (revertable alone): `Helpers/SchemaTemplate.cs`, a template DB copied with the SQLite backup API, wired into 9 shared helpers. Serialized full runs: 10144/10144 in 45m49 (before Fix 2) and 10144/10144 in 29m31 (after); identical outcomes; NO full parallel run yet (held; expected ~16-17 min at 8 threads). Opus review in progress.
16. **T0 review (Opus): APPROVE WITH MINORS for both fixes; fix round sent.** Verified by decompiling xunit 2.5.3: root cause correct (FIFO `MaxConcurrencySyncContext`; the semaphore-style "conservative" algorithm only arrived in xunit 2.8); serialized runs take the identical code path as before; the `SchemaTemplate` copy is text-identical to `EnsureCreated` (448 objects: 113 tables, 335 indexes; no `HasData`; all tables empty) for plain, tenant-aware and `Foreign Keys=False` contexts. Findings fixed in the round: cancelled-run crash (`OperationCanceledException` not caught: must catch), N now means collections in flight (always pass an explicit `xUnit.MaxParallelThreads`; a bare `dotnet test` would run 32 at once), rename guard test (+1), `SchemaTemplate` subclass fallback, doc numbers, connection leak, equivalence guard test (+1). **Expected xUnit total on the T0 tip: 10144 + 2 = 10146 (T0 adds 2 guard tests, not 0).** Reviewer's recommended stage command stays serialized (`xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1`, expect ~30 min); a parallel full run (`xUnit.MaxParallelThreads=4`, then 8) only on an idle machine and only adopted if names and outcomes equal the serialized run. Alternative to the custom framework: upgrade xunit to >= 2.8 (bigger change, analyzer package moves too).
17. **B2 code review (Opus): APPROVE WITH MINORS, fix round sent.** No blocker/major: fail-open traced on every path, no recursion, no flag query inside a save, no capture without an HttpContext (seeders incl. the 543-user seeder run before `app.Run()`), actor not spoofable, 275/275 focused re-run. Round: (1) production busy wait is Microsoft.Data.Sqlite's 30 s default, not 5 s (`PRAGMA busy_timeout` at `Program.cs:741` covers one startup connection; its comment at `:726` about a connection-string key is wrong; NOT B2's lines, not edited): the nested audit save now uses `SetCommandTimeout(5)` when there is no caller transaction; (2) interceptor-level Added-row theory; (3) desk/subject of Added rows recomputed after the save; (4) the catalog rule restated as an audience test, `Grant.Notes` -> changed-only (7 -> 8), `ShiftAssignment.Note`/`Chore.Notes`/`OnDuty.Notes` stay recorded (controller ruling); (5)-(7) nits. **Open owner items from this review:** (a) the hand-written `TimeOffRequestCreated` row (`Pages/My/Requests.cshtml.cs:338-341`) writes dates and person for PRIVATE leave requests, undermining the private-leave ruling: B2's Auto row adds no exposure, but the hand-written row does; (b) B3 must normalise the entity-type spellings (Auto rows use `company`/`molecule`/`area`, hand-written rows use `Company`/`Molecule`/`Area`, 10 sites) with a case-insensitive label and filter; (c) the shift-history popover shows Description only, so until B3 it shows Auto rows without values: **do not release B2 without B3**. **For B3:** the request-time hometype hooks (`SyncUserHomeAsync`, `SyncHomeTypeUsersAsync`, `RemoveGeneratedHomeAsync`, assign/unassign/edit/override page hooks) write up to ~120 `Auto:ShiftAssignment` rows per person per save: B3's suppress-only list must name them all (on the merged tree), and a summary scope should be disposed on the same context as the operation's transaction (or after it). **For the final merge with hometype:** `Program.cs` auto-merges (different hunks); add `AppUser.HomeGeneratedThrough: ignored` (after `AppUser.HireDate`) and `ShiftAssignment.GeneratedByHomeTypeId: recorded` (after `ShiftAssignment.CreatedAt`) to `Services/Audit/AuditCaptureInventory.txt`, add `GeneratedByHomeTypeId` to the expected keys in `ShiftAssignment_Added_HoldsTheValues_AndNoStampsNoRowVersion` (`AuditCaptureCatalogGoldenTests.cs:~184`), rebuild (embedded resource), run `FullyQualifiedName~AuditCapture`.
18. TBD (the controller appends here).

## 8. Verification recipes (run in a clean worktree of the final tip; `BASE` = the tip before the first plan-11 merge, recorded in §4/§5)

Replace `BASE` and `FINAL`. All commands are read-only.

**8.0** `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Verify-Plan11Merge.ps1 -Base <BASE> -Final <FINAL> -PlanTips ne/test-parallel,ne/colour-blueprints,ne/audit-d27,ne/tabs-editor,ne/colour-paint,ne/audit-capture-core,ne/audit-capture-bulk-viewer,ne/tabs-roster` (read-only; automates 8.1-8.5 and 8.7-8.9 and prints PASS/WARN/FAIL per recipe; 8.6 tests only with `-RunTests -ExpectedXunit N -ExpectedNode M`; 8.10 stays manual). Exit code 1 = at least one FAIL. A WARN on 8.7 for `LocalizationScriptSwitchTests` is expected (the PinHebrew re-capture, see §7 item 10). Tested on `ne/plan11` @ d86b43d: 0 FAIL, 1 WARN.

**8.1 Every batch is in, once, as a merge commit.**
`git log --first-parent --merges --format='%h %s' BASE..FINAL` lists one `--no-ff` merge per row of §4 (plus the other sessions' merges). Pass: each plan-11 branch tip from §4 satisfies `git merge-base --is-ancestor <tip> FINAL` and no plan-11 branch tip is missing.

**8.2 Nothing the plan forbids.**
For each plan-11 merge M: `git diff --name-only M^1 M -- wwwroot/css/calendar.css wwwroot/css/components.css Pages/Admin/Users.cshtml Pages/Admin/Users.cshtml.cs Migrations Data/SeedData/GrantTypeSeed.cs FinalProductPublish` is empty. (The other sessions may legitimately touch some of these; judge per merge, not over `BASE..FINAL`.)

**8.3 No attribution lines, no build artefacts.**
`git log BASE..FINAL -i --grep='co-authored-by' --grep='generated with' --format='%h %s'` is empty; `git diff --name-only BASE FINAL | grep -E 'packages/.*\.(zip|sha256)$|packages\.lock\.json'` is empty.

**8.4 `justice.css` stays dead.** `git ls-files wwwroot/css/justice.css` is empty and `git grep -n "justice.css" -- Pages wwwroot ':!wwwroot/lib'` finds nothing; `wwwroot/css/shift-type-colors.css` carries its own three dark-mode text pins (plan A.3.8).

**8.5 resx parity (EN = HE, nothing lost).**
PowerShell, in the repo root:
```powershell
$en=([xml](Get-Content Resources/SharedResources.resx -Raw -Encoding UTF8)).root.data.name
$he=([xml](Get-Content Resources/SharedResources.he-IL.resx -Raw -Encoding UTF8)).root.data.name
$d = Compare-Object $en $he
"EN keys: $($en.Count) HE keys: $($he.Count)"
"EN-only: " + (($d | Where-Object SideIndicator -eq '<=' | ForEach-Object InputObject) -join ', ')
"HE-only: " + (($d | Where-Object SideIndicator -eq '=>' | ForEach-Object InputObject) -join ', ')
```
Pass: both lists empty. At `2829c15` (the post-Justice base) the files hold 6323 keys each with no one-sided key, so any one-sided key on `FINAL` is a finding. Also: no new Hebrew value contains חברה/חברות (the word is "דסק").

**8.6 Tests.**
Build `dotnet build -c Release`, then `dotnet test --no-build -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1` (or the parallel default if T0 landed and the owner accepted it). **Pass = zero failures and the passed count equals §4's expected total.** `node --test tests/js/` passes with the §4 Node total. A stale assembly can pass: check the count.

**8.7 Switch-off byte pins unchanged.** `git diff BASE FINAL -- ShiftManager.Tests/**/CalendarGridSwitchOffPinTests.cs ShiftManager.Tests/**/LegacyNote*SwitchOffPinTests.cs ShiftManager.Tests/**/OnCallSwitchOffPinTests.cs ShiftManager.Tests/**/ShiftsDeskHideSwitchOffPinTests.cs` shows no changed expected bytes/fixtures (only the one test the plan names as changing on purpose, tab gap 1, may differ elsewhere).

**8.8 No migration or grant from plan 11.** `git diff --stat M^1 M -- Migrations Data/SeedData/GrantTypeSeed.cs` is empty for each plan-11 merge M; the `HasPendingModelChanges()` tests are green.

**8.9 Nothing pushed.** `git log origin/excel-notes..notes-excel --oneline` lists the unpushed merges; the owner pushes `notes-excel` to `excel-notes` only when asked.

**8.10 Overlap spot checks (§2).** For each overlap file that both plan 11 and the hometype branch touched, open the file on `FINAL` and confirm both sides' changes are present (grep for one signature from each side), and that each side's focused tests are green.

## 9. Open items and what nobody has verified yet

The controller keeps this list current. At the start: browser look of Month/Week/Day with custom colours, the `RowColor` e2e snapshot, B2's re-entrant-save spike, the owner's 15-step checklist (plan §6.6), the version bump, FinalProductPublish (R).

## 10. Clean-up list (only when the owner says so)

- Worktrees `C:\Users\katzi\Downloads\sm-wt-p11\{a1,b1,t0,ctl,...}`; remove with `git worktree remove <path>`; delete merged branches `ne/*` with `git branch -d` (never `-D` before checking they are ancestors of `notes-excel`).
- Lanes 4 and 5: `tests\e2e\notes-excel\run_isolated` stop script with `-Lane N -RemoveWorktrees`.
- Never delete the other sessions' branches or worktrees.

## 11. Last-session duties (owner instruction 2026-12-18)

The owner decided that the LAST of the three sessions to finish (Justice, hometype/qualification chips, plan 11) merges everything into `notes-excel`, sends agents to confirm everything is perfect, ensures release readiness, regenerates `FinalProductPublish/` and pushes to GitHub. Protocol agreed between the sessions: a finishing session checks the other two (`list_sessions`); if another is still working it sends that session a done-report (branch, tip, counts, hot files, unverified items) and stops; the session that finds both others done does the following.

1. **Merge order into `notes-excel`** (one `--no-ff` merge each, resx conflicts keep-both with a before/after key check, never `tail` merge output): Justice (`justice/final-fix*` as reported), then plan 11 (`ne/plan11`), then hometype (`feat/hometype-sync`); the later merges re-run their focused tests. Record each merge in §4/§6.
2. **Overlap spot checks:** §2 and recipe 8.10. Classify `ShiftAssignment.GeneratedByHomeTypeId` in the audit-capture inventory (B2) when the hometype migration lands.
3. **Confirmation by agents:** full serialized suite (or the parallel default if T0 landed and was accepted), Node, `dotnet build -c Release` warnings vs base, `scripts/Verify-Plan11Merge.ps1` (§8.0), a lane pass (lanes 2/4/5; lane 3 belongs to Justice, lane 1 to the owner) running the three `test_p11*.py` scripts plus the Justice and hometype e2e scripts, `SiteCssBundleStampTests` (RUNBOOK A.0 #2), and the owner's 15-step checklist prepared on a spare lane.
4. **Release readiness** per `docs/notes-excel/release/RUNBOOK.md` and `GO_NO_GO.md`: version bump decided once (6.3.0 suggested; the version lives where `scripts/Update-FinalProductPublish.ps1 -Version` expects it), `RELEASE_NOTES.en.md` / `.he.md` / `RELEASE_NOTES_PLAYTEST.en.md` consolidated (B1 added "## 10"; renumber), Help pages, `docs/notes-excel/07_PLAYTEST_FIXES/06_CONTROLLER_DECISIONS.md` D-row.
5. **Regenerate the package** on a CLEAN tree: `scripts/Update-FinalProductPublish.ps1 -Version <x> -SkipTests -SkipGit -Confirm:$false`. Known gotchas (memory of the 6.2.0 / 6.2.1 releases): VERIFY_FILES.bat always exits 255 non-interactively (read the log, do not treat as failure); revert `packages.lock.json`; Build-Release's "Validate EF migration state" opens the repo-root `app.db` and wrongly reports "no pending"; never commit `packages/*.zip` or `.sha256`; `FinalProductPublish/` is generated, never hand-edited. Commit the regenerated folder as its own commit.
6. **Push:** `git push origin notes-excel:excel-notes` (this is how 6.2.0 / 6.2.1 went out); no tags; nothing to `dev` or `release`.
