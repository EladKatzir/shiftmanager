# 15. Justice redesign: final state and merge notes

Written 2026-12-18 by the Justice controller session. Plan: `10_PLAN_JUSTICE_REDESIGN.md`. Decision row: D31/D32 in `06_CONTROLLER_DECISIONS.md`.

## State

- Branch `notes-excel` carries the whole Justice redesign (B1 to B6, the final fix wave and its closeout). Code tip `1bc2948`; the commit that adds this file sits on top of it. There is no separate Justice branch to merge.
- NOT pushed. NOT merged into `dev` or `release`. `FinalProductPublish/` NOT regenerated (still 6.2.1, still holds the old Justice files). No tags. Suggested release version: 6.3.0 (one additive migration, new Justice, new Help).
- One migration: `20261216234657_AddUserOnDutyPool` (table `UserOnDutyPools`). No grant changes.

## Numbers at code tip 1bc2948 (all run in the main checkout, serialized)

| Check | Result |
|---|---|
| `dotnet build -c Release --no-incremental` | 0 errors, 3097 warnings (pre-Justice baseline 3158; 0 groups over baseline) |
| xUnit (`xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1`) | 10154 / 10154 (49 min) |
| Node (`node --test tests/js/`) | 1597 / 1597 (130 suites) |
| Lane 3 e2e, fresh golden database | `test_justice_redesign` PASS (0 problems, 14 contrast probes over 1744 elements, 400 golden cells en + he); four protected tests (`test_ch_chores`, `test_p0_07_onduty_scope`, `test_p0_09_assign_scope`, `test_qa02_gaps_l2`) 4/4 PASS in one run; 22-test regression pass: 21 PASS, 1 FAIL |
| The one failure | `test_evt02fx_chip_layout`: fails identically at `ef7bcde` (pre-Justice). Stale premise (commit e856783 removed the `:not(.chip-home)` chain the test counts). Not a regression |
| Migration check on a copy of the owner's 6.2.0 playtest database | PASS: only `AddUserOnDutyPool` applied, `UserOnDutyPools` empty, all other table counts identical, integrity_check ok, original file hash unchanged |

Baseline for whoever combines the three branches: this branch alone is xUnit 10154, Node 1597.

## Files where a merge will meet Justice (keep-both unless noted)

- `Resources/SharedResources.resx` and `SharedResources.he-IL.resx`: B6 deleted 119 `Justice_*` keys and added about 20 (Help `Help_Cal_Justice`, `Help_Admin_Justice`, `Help_Admin_OnCallPool` `_Q`/`_A`; `Users_OnCallPool_*`; `Justice_Panel_Err_NoScope/NoInstance/OutOfArea`, others). Never bring a deleted `Justice_*` key back. After combining, check for duplicate keys (EN and HE both have 6327 keys here, 0 duplicates, 0 one-sided).
- `Pages/Shared/_LocalizationScript.cshtml`: Justice removed 4 dead entries and added the 3 error keys; the localization-script pins in `LocalizationScriptSwitchTests` are byte pins and will need a deliberate re-capture after combining.
- `Migrations/AppDbContextModelSnapshot.cs`: regenerate after combining (other branches add their own migrations after `AddUserOnDutyPool`); never hand-merge. Old-migration tests that seed a pre-migration database through the current model use `PreP008DatabaseTemplate.OlderSchemaContext`; add a line there if another branch adds a column to a table they seed.
- Calendar host pages `Pages/Calendar/Shifts.cshtml(.cs)`, `Chores.cshtml(.cs)`, `OnCall.cshtml(.cs)`: drawer host markup, `JusticeEligibility` and `JusticePreview` handlers, `JusticeHelperMoleculeId`; Chores lost `ChoreCategoryFilter`, `ChoreCategories`, `catParam`.
- `Pages/Admin/Users.cshtml(.cs)`: on-call pool column and dialog.
- `Services/JusticeService.cs` shrank from about 2066 to about 540 lines (façade); new `Services/Justice/*` frozen contract files.
- `wwwroot/css/justice.css` is DELETED (replaced by `justice-panel.css`, `justice-tabs.css`, `justice-form-controls.css`). Any other branch's pin on a selector that lived only in `justice.css` is dead (plan 11 pins `.drill-chip-branch`, `.drill-menu-item.dm-molecule`, `.ab-period-pill-b`).
- `wwwroot/js/justice-panel.js`, `justice.js`, `feedback-modal.js` (Esc `preventDefault`, root class `feedback-modal-open`).
- Tests: the 11 old Justice test files (93 cases) are gone; e2e golden expectations in `tests/e2e/notes-excel` were not edited (new steps only).

## Open and unverified

- Owner walkthrough (plan 10.4, gate W-O): waived by the owner; replaced by the whole-branch reviews and the golden e2e. Not run.
- `test_qa02_gaps_l2` L2-08 failed 3 times in four-test runs on lane 3 while another full suite ran; passed 6/6 on a quiet lane 5 and in the final run. Cause unproven (load-sensitive).
- Dense-data time-to-first-byte of the Justice fragment not measured; the shift-type name resolution queries are outside the performance budget test. Worth one timed load on a copy of the owner database after release.
- Server review minors left open (review verdict: Ready, 0 Critical, 0 Important): uncounted shift-type-name queries; unused page-model properties `CompanyOptions` and `ThisMonthStart`; unused injected fields; stale comment in `JusticeAvatar.cs`; the CSV handler has no catch/log; `Services/CsvSafe.cs` leading-space formula guard (pre-existing shared helper); on-call preview does not validate the duty type; culture-sensitive vs ordinal sort; hours-suffix formatting triplicated (`JusticeHelperJson.Suffix`); one missing cancellation token.
- Client review minors skipped by ruling: select changes on every arrow key (plan 5.3), Hebrew date order (plan), dark-theme link colour cascade (contrast passes), desk table first column named "Name" (plan says "Desk"; golden tests pin it: owner wording call), two cosmetic.
- Follow-ups outside Justice: FeedbackModal never returns focus app-wide; the eligibility error is silent; `Pages/Admin/Users.cshtml` plain `String.replace` of user names (about lines 1807, 1923, 2144); the on-call-pool dialog loses choices on a retry; a fifth seeded desk `test-company` in the owner database is not hidden by the exact-slug rule; `Justice_Subtitle` and `Justice_LockBadge_Title` are dead keys that `ResxJusticeKeysTests` pins (owner may delete).
- Start-up on a lane takes 75 to 270 s (pre-existing, not Justice).

## Release steps for whoever combines (owner rules, from the 6.2.1 release)

On a clean tree after the three branches are merged and verified: `scripts/Update-FinalProductPublish.ps1 -Version 6.3.0 -SkipTests -SkipGit -Confirm:$false` (exit 255 is normal; read the log; revert `packages.lock.json` changes; never commit `packages/*.zip`); the app is generated and must not be edited by hand. Push only `notes-excel` to `origin/excel-notes`, only when the owner's last-session rule is met.
