# Hometype sub-label + qualification chip + auto HOME sync: merge handoff

For the session that combines the three parallel lanes (this one, the Tabs/colours/audit lane, the Justice lane) and verifies the result.
Written 2026-12-18 by the session that built `feat/hometype-sync`. Everything below was checked against the branch, not recalled.

## 1. What this branch is

| | |
|---|---|
| Branch | `feat/hometype-sync` (worktree `C:\Users\katzi\Downloads\sm-wt\hometype`) |
| Base | `notes-excel` @ `2829c15` |
| Tip | see `git log -1 feat/hometype-sync` (13 plan/impl commits `61bff09..2a7877e`, plus any later review-fix or handoff commits) |
| State | committed, **not merged, not pushed**; working tree clean |
| Plan (spec + tasks + review focus) | `docs/superpowers/plans/2026-12-17-hometype-qualification-chips.md` |
| Ledger of rulings (git-ignored) | `.superpowers/sdd/2026-12-17-hometype-qualification-chips/progress.md` in the worktree |

Delivers, per the owner's three requests:
1. **Hometype** shown as the grey sub-label under the name on every By User calendar view (Shifts list + category grouping, Chores, Overview, Team). By Shift views carry nothing new. HOME shifts auto-sync with the hometype.
2. **Qualifications (הסמכות)** as a chip next to the name: none = no chip, one = shown, several = first + `+`, `title` = full list, long text truncated with an ellipsis.
3. **מפ"צ and every role above** create/edit/delete/assign hometypes, bounded by `RoleRankGuard`. `/Admin/HomeTypes` rebuilt: explanation panel, one editor, Edit button, localized messages, generator moved to a collapsed "Advanced" section.

## 2. Preview merge into current `notes-excel`

Dry run on 2026-12-18 with `git merge-tree --write-tree notes-excel feat/hometype-sync` against `notes-excel` @ `1bc2948`: **clean, no textual conflicts.**
Files changed on both sides since the base: only `Resources/SharedResources.resx` and `Resources/SharedResources.he-IL.resx` (git merged them; no key was added by both sides: mine +32 keys each, theirs +4 each).
This only covers what exists on `notes-excel` today. Re-run it before merging; the Tabs/colours lane may not have landed yet.

```powershell
git merge-tree --write-tree --name-only notes-excel feat/hometype-sync
```

## 3. Collision points to check after (or while) merging the other lanes

| File | What I changed | What to do on conflict / what to check |
|---|---|---|
| `Resources/SharedResources.resx`, `.he-IL.resx` | +32 keys each, inserted after anchor `<data>` blocks | Keep both sides. Then run the duplicate-key check (section 5). Never `tail` merge output. |
| `Migrations/20261218010221_AddHomeRotationProvenance.*` + `AppDbContextModelSnapshot.cs` | adds nullable `ShiftAssignments.GeneratedByHomeTypeId`, `Users.HomeGeneratedThrough`, index `(GeneratedByHomeTypeId, UserId)` | Latest migration before mine at base: `20261216234657_AddUserOnDutyPool`. No migration landed on `notes-excel` after the base (checked). If another lane adds one: keep both files; if the snapshot conflicts, take the other side's snapshot, delete my `.cs` + `.Designer.cs`, and run `dotnet ef migrations add AddHomeRotationProvenance` so the snapshot matches. Then test the migration on a COPY of a populated database (both columns are nullable, no backfill). |
| `Data/SeedData/RoleTemplateSeed.cs` | appended `G(3,125,ETM)`, `G(2,125,ETM)`, `G(5,125,ETM)` at the very END of `GetRoleTemplateGrants()` | Append-only, ids are sequential `id++`: if another lane also appends at the end, keep both, mine after theirs or the reverse, but never insert mid-list. Grant count stays 138 (125 = `ManageHomeTypes` already existed). |
| `ShiftManager.Tests/MasterTests/GrantAuthorization/RoleTemplateAutoGrantTests.cs` | `InlineData` per-template counts for templates 2, 3, 5 each +1 | If another lane also adds grants to those templates, ADD the two increments. |
| `Program.cs` | `templateIdsToRepair = { 2, 3, 5, 7 }` (5 added) and registration of `HomeRotationTopUpJob` | Keep both sides. |
| `Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml` | label block: sub-label class/title, chip (built with `HtmlEncoder`, `dir="auto"`) glued to the name span | The Tabs/colours lane edits this file too. Keep both. Byte-identity for rows with no chip is pinned by `CalendarGridSwitchOffPinTests`: a failure there after merging means somebody's markup changed, not necessarily mine. |
| `wwwroot/css/calendar.css` + `wwwroot/css/site.css` | appended block (`.excel-calendar__row-sublabel--hometype`, `--chip`, `.excel-calendar__row-chips`, `.user-chip`); site.css stamp `css-bundle: 73a62736d066` | **Recompute the stamp last**, after the final merge: run `SiteCssBundleStampTests`; its failure message prints the value. `notes-excel` stamp today is `01a0913171ca`. `justice-*.css` are not imported by site.css. |
| `wwwroot/js/calendar-column-resize.js` | `autoFitLabel` adds the chip width (capped by its computed max-width, +6) | Old file with `function` declarations (kept its style); new JS elsewhere uses `const` arrow expressions because of NUglify hoisting. |
| `Pages/Calendar/Shifts.cshtml.cs`, `Pages/Calendar/Chores.cshtml.cs`, `Services/OverviewCalendarBuilder.cs`, `ViewComponents/ExcelCalendarTableViewComponent.cs` | row builders fill `SubLabel` + `Qualification` from `UserRowExtrasBuilder`; `ExcelCalendarRow.Qualification` added; Chores user projection now includes `HomeTypeId` and `Certifications` | Shared with the colours/tabs/justice lanes. After merging, confirm each By User row path still calls the extras builder (tests `UserRowExtrasWiringTests`). |
| `ShiftManager.Tests/UnitTests/Security/HomeTypesIdorTests.cs` | the two "StillWorks" tests got `RuleHomeDays = { Monday }` | New validation refuses a rotation with no home day. |
| `docs/superpowers/plans/2026-12-17-hometype-qualification-chips.md` | committed on this branch | An identical UNTRACKED copy may sit in the main checkout `C:\Users\katzi\Downloads\ShiftManager`; delete it before merging or git refuses ("untracked working tree files would be overwritten"). I did not touch that checkout. |

### Overlaps announced by the plan-11 session (shift colours / audit / calendar tabs; branch `ne/plan11`, ledger `docs/notes-excel/07_PLAYTEST_FIXES/14_MERGE_LEDGER_PLAN11.md` on `ne/controller-ledger`)

That session said it will not merge this branch; the combining happens afterwards. Its stated overlaps with this branch:

| Their batch | File(s) | Merge note |
|---|---|---|
| B1 | `Pages/Admin/HomeTypes/Index.cshtml(.cs)`: audit rows (create/edit/delete/assign) added to the page model | My version rewrote this page (new handlers `OnPostResyncAsync`, localized messages, rank guard, `BuildRule`). Re-apply their audit calls onto my handlers by hand (keep-both is not enough: handler bodies changed). |
| B3 | `Services/IHomeTypeService.cs`, `HomeTypeService`, `HomeMaterialiserService`: bulk audit capture | I changed `HomeTypeDto` (new optional rule fields), added `SyncUser/SyncHomeTypeUsers/RemoveGenerated/TopUp` and hooks. Keep both; check their bulk capture also covers the stamped-row deletes in `RemoveGeneratedHomeAsync`. |
| A2 | `_CalendarRow.cshtml`, `ExcelCalendarTableViewComponent.cs`: coloured custom shift types (`--type-fill` / `--type-text`) | My chip and sub-label markup is additive (sub-label span, chip glued to the name span). Keep both. |
| B2 | `Models/ShiftAssignment.cs` + my migration: automatic before/after audit capture with a field-inventory test | **Needs one classification line in `AuditCaptureInventory` for `ShiftAssignment.GeneratedByHomeTypeId`**, and the same for `AppUser.HomeGeneratedThrough` (system-maintained bookkeeping, not a user edit). Their ledger names the file. The inventory test will fail until both are classified. |
| B2 | `Program.cs`: EF interceptor registration | I register `HomeRotationTopUpJob` and extend `templateIdsToRepair`. Keep both. |

### Overlaps announced by the Justice session (its branch is `notes-excel` itself; B1-B6 merged)

- **Resx:** Justice B6 deleted 119 `Justice_*` keys and added about 20 (`Help_*`, `Users_OnCallPool_*`, `Justice_Panel_Err_*`...). Keep both on conflict; never resurrect a deleted `Justice_*` key.
- **Migration:** theirs is `20261216234657_AddUserOnDutyPool` (table `UserOnDutyPools`). Mine (`20261218010221_AddHomeRotationProvenance`) must come AFTER it on the final tip and the model snapshot must be REGENERATED, not hand-merged.
- **Calendar pages:** they changed `Pages/Calendar/Shifts.cshtml(.cs)`, `Chores.cshtml(.cs)`, `OnCall.cshtml(.cs)` (drawer host markup, `JusticeEligibility`/`JusticePreview` handlers, `JusticeHelperMoleculeId`; Chores lost `ChoreCategoryFilter`/`ChoreCategories`/`catParam`). They did not touch `_CalendarRow.cshtml` or `calendar.css`. My edits to those pages are row-builder code only (the dry-run merge was textually clean).
- Also changed by them: `Services/JusticeService.cs` (2066 -> ~540 lines), `Pages/Admin/Users.cshtml(.cs)` (on-call pool column), hot client files `justice-panel.js`, `justice.js`, `feedback-modal.js`, `justice-panel.css`, `justice-tabs.css` (not imported by `site.css`).

### Release protocol agreed between the three sessions (2026-12-18)

When a session finishes it sends a done-report (branch, tip, test counts, hot files, unverified items, handoff path) to BOTH others and stops. The LAST session is the one that has already RECEIVED both other done-reports (decided by messages, not idle state; on a tie the lowest session id wins: hometype `local_23dd...`, colours `local_3488...`, Justice `local_a6f9...`). The last one asks the others "anything changed since your report?", merges the three into `notes-excel`, verifies with agents, checks release readiness, regenerates `FinalProductPublish` and pushes, per the release instructions. A push is outward-facing and hard to reverse: confirm with the owner first.

Guard tests that are byte-pinned and that this branch deliberately does NOT disturb: `LocalizationScriptSwitchTests` (`_LocalizationScript.cshtml` is unchanged; JS strings travel as `data-` attributes) and `JsLocalizationAllowlistTests`.

## 4. How it works (so a reviewer can reason about it)

- **Provenance:** every auto-generated HOME row is stamped `ShiftAssignment.GeneratedByHomeTypeId`. Unstamped rows (manual, vacation/After, pre-change HOME) are never auto-deleted. A hometype change removes only stamped FUTURE rows, then regenerates. `AppUser.HomeGeneratedThrough` records how far a user is generated; `Services/HomeRotationTopUpJob.cs` (daily hosted job) keeps every assigned user 4 months ahead (`HomeTypeService.HorizonMonths = 4`).
- **Rule:** `DerivedRotationRule(CycleWeeks, HomeDays, WeekOffsets, Anchor, StartTime, EndTime)` stored as JSON; week index = `(date - Anchor).days / 7 % CycleWeeks`, counted from the anchor (a Monday). The page snaps a new anchor to its Monday unless unchanged; malformed stored rules are inert (`DeserializeRule` returns null).
- **Calendar rows:** `Services/UserRowExtrasBuilder.cs` -> `UserRowExtras(HomeTypeLabel, Qualification)`; label is `NameHe ?? Name` under a Hebrew UI, only for an ACTIVE hometype; `QualificationsParser` tolerates malformed JSON, a legacy comma string, empty, duplicates and padding.
- **Live update:** no new broadcast code path: sync ends with `NotifyPersonAsync` + one `NotifyCompanyCalendarsAsync` per desk; the calendar re-fetches the grid, so the sub-label changes without a reload (verified with two tabs).
- **Rank rules:** `RoleRankGuard.GetUserRanksAsync` (bulk) feeds the assign dropdown and the assign/unassign/override handlers; `EditProfile` now applies `CanActOnUserAsync`/`CanAssignTemplateAsync`. Template rank (lower = more senior): Owner 11 (1), AreaAdmin 10 (2), MoleculeAdmin 7 (3), Director 5 (5), BRDirector 2 (10), Lead 3 (20), DepartmentLead 9 (25), Assigner 8 (30), Employee 1 (100), Trainee 12 (101).

## 5. Verification to run on the merged result

1. Build, then the full xUnit suite one-process-at-a-time: `dotnet test ShiftManager.Tests/ShiftManager.Tests.csproj -- xUnit.ParallelizeTestCollections=false` (about an hour; **do not build in the same worktree meanwhile**; `dotnet test` can pass from a stale assembly, so check the count). Node suite if the other lanes changed JS.
2. Counts: see section 7 for this branch's own result; the merged total should equal base + each lane's delta.
3. `SiteCssBundleStampTests` (stamp), `CalendarGridSwitchOffPinTests`, `LocalizationScriptSwitchTests`, `JsLocalizationAllowlistTests`, `RoleTemplateAutoGrantTests`, resx completeness/duplicate tests: these are the ones that fail first when lanes meet.
4. Duplicate resx keys across both files after the merge:

```powershell
python - <<'EOF'
import re,collections
for p in ('Resources/SharedResources.resx','Resources/SharedResources.he-IL.resx'):
    k=re.findall(r'<data name="([^"]+)"',open(p,encoding='utf-8').read())
    print(p,[x for x,n in collections.Counter(k).items() if n>1])
EOF
```

5. Browser pass (the author did this on the branch alone; repeat on the merged build), Hebrew culture cookie `.AspNetCore.Culture` = `c=he-IL|uic=he-IL` (the `?culture=` query has no effect):
   - Shifts `?Mode=user` (list and category grouping), Chores, Overview, Team: sub-label for users with a hometype, chip for users with qualifications (none / one / several / very long), nothing for users with neither; By Shift views unchanged.
   - Light + dark + RTL + a 375 px viewport: text contrast at least 4.5:1 (measured on the branch: chip 11.9 dark / 14.4 light, sub-label 6.2 dark / 4.8 light).
   - `/Admin/HomeTypes` as a first-time user: explanation panel, New and Edit editor (only ONE of Create/Save visible), preview chips readable in dark, Advanced section, banner after a rule change then Resync.
   - As a מפ"צ test user: page opens, the assign dropdown contains only Lead-or-lower users (no BRDirector, no MoleculeAdmin, no Director/Area/Owner), assign generates stamped HOME rows to 4 months ahead.
   - Manual-HOME scenario: give a user a HOME row with no stamp (manual), change the rotation's home days, save: the manual row stays, the old stamped rows are replaced by the new days.
   - Two tabs: calendar open in tab A, assign a hometype in tab B: the sub-label appears in A with no reload.
6. Seeded data for it: `Data/SeedData/BulkTestUserSeed.cs` (543 `@test` users, dev only; the shared test password is in that file) and `QaTestUserSeed` (`moladmin.*@test`). Lead users in the first molecule: `lead.alhut.tzafona@test`. The dev app serves STALE static files until restarted and minifies CSS/JS at build time: restart it before browser-testing a frontend change.

## 6. Rulings, known limits and deferred items

Rulings made while building (full text in the ledger):
- The existing `RoleRankGuard` is kept: own rank or below, equal rank allowed (owner decision).
- Auto-sync never overwrites manual HOME; stamped rows only.
- `_LocalizationScript.cshtml` is NOT changed; JS strings come through `data-` attributes (keeps two byte-pinned tests untouched).
- Overview/Team pass no molecule to the extras builder; instead the builder checks each person's OWN desk molecule against the rotation's (a desk that is unknown is given the benefit of the doubt) - the same per-person rule the sync and the daily top-up use (`HomeTypeService.OnTheirOwnRotation`).
- Rotation-level actions (Edit, Deactivate, Delete, Advanced Generate) are refused when the rotation holds an active person ABOVE the caller under the rank rule (AdminAccess holders exempt; Resync stays allowed): they act on everybody on the rotation, so the rule that refuses "Remove" for a senior must cover them too. The page hides those buttons for locked rotations and hides Override/Remove for people the caller may not act on. Cost if wrong: a מפ"צ cannot edit a rotation that holds a more senior person; a higher role must.
- "Overwrite all" in Advanced Generate no longer deletes rows that come from an approved vacation / After request (`SourceTimeOffRequestId`); it still replaces hand-added HOME days, and the form now asks for confirmation (warning modal).

Known limits (stated honestly, not defects of this branch):
- Pre-change HOME rows are unstamped and therefore count as manual: they are never auto-deleted.
- A hometype change drops stamped rows beyond the 4-month horizon until the daily top-up refills them.
- A Note on a generated row is kept; the row is un-stamped.
- Under an English UI the sub-label now shows `Name` only (it used to show `NameHe ?? Name` always).

Deferred minors (from the independent whole-branch review, none blocks a merge):
- M1 an After/vacation HOME_AM row is not restored after a stamped row is removed; M2 conflicts are not shown on assign/override; M3 a rename-only Edit re-syncs and re-adds days a person hand-deleted; M5 live update for Chores/Overview/Team depends on `FF_CALENDAR_ANNOTATIONS`; M6 the qualification chip wraps instead of shrinking at very narrow widths (fine at 224 px and 375 px mobile); M9 stale class-level SECURITY-AUDITED comment in `HomeTypeService`, no CancellationToken, assigning to a nonexistent hometype still says "Users assigned".
- M8 (pre-existing, out of scope): `ProfileService.UpdateProfileAsync` applies `dto.Role` with no rank check, so the EditProfile guard does not cover the hidden Role field.

## 7. Results on this branch

Final results (author, 2026-12-18; branch `feat/hometype-sync`, final tip `3b12b11`, base `notes-excel` 2829c15, 16 commits, nothing pushed or merged):

- Full xUnit suite on the final tip: 10305 / 10305 passed, 0 failed, 0 skipped (`dotnet test ShiftManager.Tests/ShiftManager.Tests.csproj -- xUnit.ParallelizeTestCollections=false`, 39 min). The first run on `2a7877e` had 6 failures, all old-migration tests that seeded a pre-provenance database through the current model; fixed with `PreP008DatabaseTemplate.OlderSchemaContext` (add a line there whenever a migration adds a column to a table those tests seed).
- Node tests (`node --test tests/js/`): 1568 / 1568 (the baseline).
- Independent whole-branch review (opus, read-only) found 4 Important issues: I1 top-up horizon lost after a failed rotation, I2 per-rotation instead of per-person molecule check, I3 rotation-level actions not rank-limited, I4 Overwrite-all deleting vacation rows with no confirmation. All fixed with tests; plus M4 (Hebrew acronym qualifications) and M7 (duplicate HOME instances). Mutation check: with the fixes removed, the 7 new service/builder tests and the 4 new lock tests fail; restored.
- Browser verification (dev app, worktree DB, Hebrew + English, light + dark, RTL, 375 px): By User sub-label + chip on Shifts, Chores, Overview, Team; By Shift unchanged; none / one / several / long chip; tooltip; contrast; two-tab live update; מפ"צ page and rank-limited assign list; manual HOME survives a rule change; locked rotation (note, no Edit/Deactivate/Delete, no Override/Remove for the senior); direct POST Delete on a locked rotation refused with the Hebrew message; Overwrite confirm modal. Not tested end to end: the bottom-sheet title (code reads only `.excel-calendar__row-label-name`).
- Open for the merging session: recompute the `site.css` bundle stamp after combining the CSS (mine: `73a62736d066`), add the two audit inventory lines and the golden-test key listed in section 3, regenerate (never hand-merge) the model snapshot after combining migrations, then run the checklist in section 5 on the merged build. The colours session asked for these class names for its ink / own-surface tests: `excel-calendar__row-sublabel--hometype`, `user-chip user-chip--qual` (inside `excel-calendar__row-chips`), `excel-calendar__row-label-content--chip`. The chip uses opaque tokens (`--primary-soft`, `--text`, `--border`), no `!important`, no opacity; the sub-label sets no colour of its own.
- The push to GitHub and the release are the owner's decision and were not done.
