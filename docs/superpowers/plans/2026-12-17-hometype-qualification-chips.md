# Hometype Sub-label, Qualification Chip and Auto Home Sync Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Show each user's hometype as the sub-label under their name, and their qualifications as a chip next to the name, in every By User calendar view; keep each user's HOME shifts in step with their hometype automatically; let מפ"צ (and the roles above them) create, edit, delete and assign hometypes, bounded by role rank.

**Architecture:** Two independent lanes. **Lane A** (Tasks 1-5, 8, 9) adds a provenance marker on generated HOME rows so "non-manual" is provable, a sync service that deletes a user's future rotation rows and regenerates them, hooks on every event that changes a rotation, a daily top-up job, the `ManageHomeTypes` grant for מפ"צ/קב"ר/מ"מ with a rank guard, and a usability pass on `/Admin/HomeTypes`. **Lane B** (Tasks 6-7) builds one shared per-user data object and renders it from the shared calendar row partial: hometype into the existing sub-label, qualifications into a chip outside the name span.

**Tech Stack:** ASP.NET Core 8 Razor Pages, EF Core + SQLite, xUnit + FluentAssertions + Moq, SignalR, vanilla JS and CSS tokens.

**Spec:** Owner's Phase 1 brief and answers of 2026-12-17, revised the same day (Decisions D1-D14). The code facts used here were re-verified for this plan.

## Decisions

Owner answers: D1 branch is `notes-excel`; work starts after the other sessions finish unless files are disjoint. D2 molecule-wide scope is acceptable. D3 the **current** `RoleRankGuard` stays as is (own rank or below; equal rank allowed). D4 מפ"צ assigns hometypes to roles at or below their own; higher roles likewise. D5 hometype auto-creates HOME shifts, never overwrites manual HOME, and on a hometype change deletes all non-manual HOME and assigns the new ones. D6 all By User views get it, By Shift does not, long text truncates. **D7 the hometype is shown as the sub-label, not a chip; the chip is for qualifications only.** **D8 מפ"צ may create, edit and delete rotation rules, not only assign; the page must be simple, with an explanation added where it is not.** **D9 horizon is 4 months.**

My calls (flagged, tell me if wrong):
- **D10 grant, no new grant type.** Add the existing `ManageHomeTypes` (125) to template 3 (מפ"צ) at molecule scope. I also add it to templates 2 (קב"ר) and 5 (מ"מ), because both rank above מפ"צ and "higher roles assign to the roles beneath them" needs them to hold it. **Approved by the owner on 2026-12-17 together with the plan, including every role above מפ"צ:** Owner, AreaAdmin and MoleculeAdmin already hold it; קב"ר and מ"מ are added here. Roles below מפ"צ (DepartmentLead, Assigner, Employee, Trainee) do not get it.
- **D11 assignment lives on `/Admin/HomeTypes` only.** With the grant, מפ"צ can use that page, so the Users-page hometype column from the first draft is dropped (one place, less code).
- **D12 "non-manual" means "stamped".** New `ShiftAssignment.GeneratedByHomeTypeId`. A HOME-family row without it is manual (this includes vacation/After rows and every row generated before this change). Never delete what we cannot prove we made.
- **D13 only the future is rewritten.** Sync deletes stamped rows from today onward; past rows stay (Justice and hours history). `AppUser.HomeGeneratedThrough` records how far each user is generated, so the daily top-up only fills beyond it and never resurrects a row someone deleted by hand.
- **D14 qualification chip.** None: no chip. One: that text. Several: first text plus `+`. Tooltip (native `title`, like `.company-badge`): the full list. "First" is the first one typed. The hometype shows only for an existing, active hometype.

## Global Constraints

- Work on branch `notes-excel`; do not touch `FinalProductPublish/` (generated). Commits carry no attribution lines.
- No new grant type: grant count stays 138. Template-grant counts change and are pinned by `RoleTemplateAutoGrantTests`. Any new `IgnoreQueryFilters()` gets a `// SECURITY-AUDITED:` comment.
- Every new UI string goes in both `Resources/SharedResources.resx` and `SharedResources.he-IL.resx`; grep the key first (a duplicate key broke 6 localization tests before).
- CSS: only tokens already used in `calendar.css`; every coloured background sets an explicit text colour; verify light, dark and Hebrew RTL. Text must measure at least 4.5:1 against its background in both themes.
- Source files are CRLF; keep it. CSS/JS are minified at build time and the dev app serves stale static files until restarted: rebuild and restart before any browser check.
- Test runs: targeted `dotnet test ShiftManager.Tests --filter "FullyQualifiedName~<Name>"`; the full suite with `-- xUnit.ParallelizeTestCollections=false`. A pass can come from a stale assembly: compare the test count with the baseline recorded in Task 1.
- Today means `DateOnly.FromDateTime(DateTime.Today)` (as the HomeTypes page does). Broadcast only outside an open transaction.

## Review Focus

1. A qualification list that is malformed JSON, a legacy comma string, empty, or has duplicates and padding: no crash, no empty chip (Task 6).
2. A user whose `HomeTypeId` points at a deleted, inactive or other-molecule hometype: no sub-label, no generated rows (Tasks 2, 6).
3. A day carrying a manual HOME, a vacation/After row, a pre-change unstamped row, a real shift or a chore when the hometype changes: only stamped future rows go, nothing else is touched, conflicts are reported (Task 2).
4. A מפ"צ assigning a hometype to a more senior user, or to a user of another molecule, or managing rules of another molecule: refused, nothing written, and the senior user is not even offered in the dropdown (Task 5).
5. A long Hebrew hometype or qualification, the same user mirrored under several category accordions, and a hometype change made while someone else has the calendar open: truncated with the full text in the tooltip, the sub-label and chip on every mirrored row, readable in both themes and RTL, and the open calendar updates without a reload (Tasks 2, 7).

## Lanes and collisions with the other sessions

| Lane | Files | Collision risk |
|---|---|---|
| A (Tasks 1-5, 8, 9) | `Models/AppUser.cs`, `Models/ShiftAssignment.cs`, `Data/AppDbContext.cs`, new migration + snapshot, `Data/SeedData/RoleTemplateSeed.cs`, `Services/HomeTypeService.cs`, `Services/IHomeTypeService.cs`, `Services/RoleRankGuard.cs`, `Pages/Admin/HomeTypes/Index.cshtml(.cs)`, `Pages/Admin/EditProfile.cshtml.cs`, `Program.cs`, two transfer services, both resx | Low. Only the model snapshot, `Program.cs` and the resx files are shared. Re-check the snapshot before generating the migration. |
| B (Tasks 6-7) | `Pages/Calendar/Shifts.cshtml.cs`, `Pages/Calendar/Chores.cshtml.cs`, `Services/OverviewCalendarBuilder.cs`, `ViewComponents/ExcelCalendarTableViewComponent.cs`, `_CalendarRow.cshtml`, `calendar.css`, `calendar-column-resize.js`, both resx | **High.** The same calendar files the Tabs and shift-colour sessions edit, and `justice/b6-retire` has uncommitted edits in `Chores.cshtml(.cs)`. |

Recommendation: start Lane A now. Start Lane B only after those sessions have merged to `notes-excel`, then rebase.

---

### Task 1: Provenance columns and migration

**Files:**
- Modify: `Models/ShiftAssignment.cs`, `Models/AppUser.cs`, `Data/AppDbContext.cs` (ShiftAssignment config near :354-374)
- Create: `Migrations/<timestamp>_AddHomeRotationProvenance.cs` (+ Designer, snapshot update) via `dotnet ef migrations add AddHomeRotationProvenance`
- Test: `ShiftManager.Tests/UnitTests/Models/HomeRotationProvenanceTests.cs`

**Interfaces:**
- Produces: `ShiftAssignment.GeneratedByHomeTypeId : int?` (no FK), `AppUser.HomeGeneratedThrough : DateOnly?`, index on `ShiftAssignments (GeneratedByHomeTypeId, UserId)`.

- [ ] **Step 1:** Run the full suite once and write the pass count at the top of this task as the baseline.
- [ ] **Step 2: Write the failing tests** `ShiftAssignment_GeneratedByHomeTypeId_RoundTrips_AndDefaultsToNull` (new row has null; set 7, save, reload: 7) and `AppUser_HomeGeneratedThrough_RoundTrips` (2027-06-30 survives a reload). Use the SQLite in-memory fixture of `HomeTypeServiceTests`.
- [ ] **Step 3:** Run them: expect a compile error (members missing).
- [ ] **Step 4:** Add the two properties with XML docs saying "null = manual / not generated"; add the index in `AppDbContext`.
- [ ] **Step 5:** `dotnet ef migrations add AddHomeRotationProvenance`. Open the file: it must contain only the two `AddColumn` calls and one `CreateIndex`. If `git log -3 -- Migrations/AppDbContextModelSnapshot.cs` shows another session's migration landed since `20261216234657_AddUserOnDutyPool`, regenerate on top of it.
- [ ] **Step 6:** Run the two tests: pass. Commit `feat(home): provenance columns for generated HOME rows`.

---

### Task 2: Stamp generated rows and sync service

**Files:**
- Modify: `Services/IHomeTypeService.cs`, `Services/HomeTypeService.cs`
- Test: `ShiftManager.Tests/UnitTests/Services/HomeTypeSyncTests.cs` (new; same fixture as `HomeTypeServiceTests`)

**Interfaces:**
- Consumes: Task 1 columns.
- Produces (all on `IHomeTypeService`):
  - `record HomeSyncResult(int Removed, int Created, int Skipped, List<GenerationConflict> Conflicts)`
  - `Task<int> RemoveGeneratedHomeAsync(int userId, DateOnly fromDate)`: deletes rows where `UserId == userId && GeneratedByHomeTypeId != null && WorkDate >= fromDate`; returns the count.
  - `Task<HomeSyncResult> SyncUserHomeAsync(int userId, int actorUserId, DateOnly? fromDate = null)`
  - `Task<HomeSyncResult> SyncHomeTypeUsersAsync(int homeTypeId, int actorUserId)`: every active user currently on that hometype.
  - `Task<int> TopUpHorizonAsync(DateOnly today)`: rows created.
  - `public const int HorizonMonths = 4` on `HomeTypeService`.

- [ ] **Step 1: Write the failing tests** in `HomeTypeSyncTests`:
  - `Generate_StampsEveryCreatedRow_WithTheHomeTypeId`
  - `Sync_ChangingHomeType_RemovesOldStampedFutureRows_KeepsManualPastAndTimeOffRows_AndCreatesNewStampedRows` (assert survivors by id, new rows all `GeneratedByHomeTypeId == B`, `HomeGeneratedThrough == today + 4 months`)
  - `Sync_NullHomeType_RemovesStampedFutureRows_AndClearsHomeGeneratedThrough`
  - `Sync_InactiveHomeType_BehavesAsNone`
  - `Sync_LegacyUnstampedHomeRow_IsTreatedAsManual` (survives, and its day is skipped, not duplicated)
  - `Sync_DayWithRealShiftOrChore_IsSkippedAndReportedAsConflict`
  - `Sync_HomeTypeOfAnotherMolecule_GeneratesNothing`
  - `Sync_AlwaysBroadcasts_EvenWhenNoRowChanged` (mock `IShiftBroadcaster`: `NotifyPersonAsync` and `NotifyCompanyCalendarsAsync` called, so the sub-label refreshes on open calendars)
  - `AssignUsersAsync_SyncsAssignedUsers`, `UnassignUserAsync_RemovesStampedFutureRows`, `DeleteHomeTypeAsync_RemovesItsUsersStampedFutureRows`
  - `TopUp_FillsOnlyBeyondHomeGeneratedThrough_AndDoesNotRecreateAManuallyDeletedRow`
- [ ] **Step 2:** Run: all fail (members missing).
- [ ] **Step 3: Stamp.** In `GenerateHomeShiftsAsync` set `GeneratedByHomeTypeId = homeTypeId` on each new `ShiftAssignment` (:385-391). `RestoreRotationHomeAsync` goes through the same method, so restored rows are stamped too.
- [ ] **Step 4: Implement** `RemoveGeneratedHomeAsync`, `SyncUserHomeAsync`, `SyncHomeTypeUsersAsync`, `TopUpHorizonAsync`. Approach for `SyncUserHomeAsync`: remove stamped rows from `fromDate` (default today); if the user has an active hometype in the user's own molecule, call `GenerateHomeShiftsAsync(..., KeepManualChanges)` for `[fromDate, today + HorizonMonths]` and set `HomeGeneratedThrough`; otherwise set it null. Use the `ownsTransaction` pattern of `GenerateHomeShiftsAsync` (:343-344). After commit, when this method owns the transaction, always broadcast `NotifyPersonAsync(userId, fromDate, ShiftChange.Updated)` and `NotifyCompanyCalendarsAsync(companyId, ShiftChange.Updated)` once per distinct company: the open calendars refresh by re-fetching the page, so this is what updates the sub-label live. Set the hometype's `LastGeneratedAt` so the page's "needs regenerate" banner clears. `TopUpHorizonAsync` groups users by hometype and generates `[max(HomeGeneratedThrough + 1, today), today + HorizonMonths]`.
- [ ] **Step 5:** Make `AssignUsersAsync` (:161), `UnassignUserAsync` (:201) and `DeleteHomeTypeAsync` (:77) call the sync for the affected users after their own save (actor id 0 where the caller has none).
- [ ] **Step 6:** Run `HomeTypeSyncTests` plus the existing `HomeTypeServiceTests`, `HomeTypesIdorTests`, `HomeTypesListScopeTests`: all pass. Commit `feat(home): sync HOME rows when a user's hometype changes`.

---

### Task 3: Hooks on every event that changes a rotation or its name

**Files:**
- Modify: `Pages/Admin/HomeTypes/Index.cshtml.cs` (`OnPostEditAsync` :286, `OnPostToggleActiveAsync` :335, `OnPostSaveOverrideAsync` :455), `Services/UserCompanyTransferService.cs` (:195), `Services/CompanyMoleculeTransferService.cs` (:149, :161), both resx
- Test: `ShiftManager.Tests/UnitTests/Services/HomeRotationHooksTests.cs`; extend `UserCompanyTransferServiceTests`, `CompanyMoleculeTransferServiceTests`

**Interfaces:**
- Consumes: `SyncHomeTypeUsersAsync`, `SyncUserHomeAsync`, `RemoveGeneratedHomeAsync` (Task 2).
- Produces: resx key `HomeTypes_SyncSummary` ("{0} removed, {1} created, {2} skipped") in en and he-IL, used for the page's success message.

- [ ] **Step 1: Write the failing tests:** `EditRule_ResyncsEveryAssignedUser`, `EditNameOnly_StillBroadcastsSoSubLabelsRefresh`, `ToggleInactive_RemovesStampedFutureRows_ToggleActive_RegeneratesThem`, `SaveOverride_ResyncsThatUser`, `UserCompanyTransfer_RemovesStampedFutureRows`, `MoleculeTransfer_RemovesStampedFutureRowsOfMovedUsers`. Page handlers are tested the way `HomeTypesIdorTests` drives them.
- [ ] **Step 2:** Run: fail.
- [ ] **Step 3:** Call the sync after each page handler saves (a rename changes the sub-label of every assigned user, so it syncs too); show the `HomeTypes_SyncSummary` text, plus a conflict count when `Conflicts.Count > 0`. The transfer services call `RemoveGeneratedHomeAsync` after their transaction commits (the molecule transfer uses a bulk `ExecuteUpdate`, so delete the affected users' stamped future rows the same bulk way inside its transaction).
- [ ] **Step 4:** Run the new and extended tests, then `HomeTypes*` tests: pass. Commit `feat(home): resync on rule edit, rename, toggle, override and transfers`.

---

### Task 4: Daily top-up job

**Files:**
- Create: `Services/HomeRotationTopUpJob.cs` (a `BackgroundService`, same shape as `StaleRequestReaperJob`)
- Modify: `Program.cs` (register next to :473)
- Test: `ShiftManager.Tests/UnitTests/Services/HomeRotationTopUpJobTests.cs`

**Interfaces:**
- Consumes: `IHomeTypeService.TopUpHorizonAsync(DateOnly today)`.

- [ ] **Step 1: Write the failing test** `RunOnce_CallsTopUpWithToday_AndSurvivesAnException` (extract the loop body as `internal Task RunOnceAsync(CancellationToken)`; assert the call, and that a thrown exception is logged, not rethrown).
- [ ] **Step 2:** Run: fail.
- [ ] **Step 3:** Implement: run once shortly after startup, then every 24 h, each run in its own scope.
- [ ] **Step 4:** Register in `Program.cs`. Run the test: pass. Commit `feat(home): daily horizon top-up for generated HOME rows`.

---

### Task 5: Grant `ManageHomeTypes` to מפ"צ and the roles above, with a rank guard

**Files:**
- Modify: `Data/SeedData/RoleTemplateSeed.cs` (LATE ADDITIONS block, next to the template 7/10 lines for 125), `Program.cs` (`templateIdsToRepair` at ~:1685), `Services/RoleRankGuard.cs`, `Pages/Admin/HomeTypes/Index.cshtml.cs` (`OnGetAsync` :119, `OnPostAssignUsersAsync` :351, `OnPostUnassignUserAsync` :379), both resx
- Test: `ShiftManager.Tests/MasterTests/GrantAuthorization/RoleTemplateAutoGrantTests.cs` (update the InlineData counts), `ShiftManager.Tests/UnitTests/Services/RoleRankGuardBulkTests.cs`, `ShiftManager.Tests/UnitTests/Security/HomeTypesRankTests.cs`

**Interfaces:**
- Produces: `G(3, 125, ETM)`, `G(2, 125, ETM)`, `G(5, 125, ETM)` in the seed; `static Task<Dictionary<int,int>> RoleRankGuard.GetUserRanksAsync(AppDbContext db, IReadOnlyCollection<int> userIds)` (same fallback rules as `GetUserRankAsync`, two queries total, no per-user loop).

Existing מפ"צ users receive the grant at the next startup: the seed adds new mappings, which triggers the repair loop at `Program.cs` ~:1680, but only for templates `{2, 3, 7}`. Add 5 (Director). No Owner-Hub backfill is needed.

- [ ] **Step 1: Write the failing tests:**
  - `GetUserRanksAsync_MatchesGetUserRankAsync_ForEveryUser` (including a user with no template, which falls back to the role key)
  - `LeadTemplate_HoldsManageHomeTypes_AtMoleculeScope`, `BRDirectorAndDirector_HoldManageHomeTypes_AtMoleculeScope`
  - `AssignUsers_LeadAssignsEmployeeInOwnMolecule_Succeeds`
  - `AssignUsers_TargetAboveCaller_IsSkipped_AndReportedWithCount` (a מפק"מ target)
  - `Unassign_TargetAboveCaller_IsRefused`
  - `OnGet_AvailableUsers_ExcludesUsersAboveTheCaller`
  - `Lead_CannotManageHomeTypesOfAnotherMolecule` (the existing `CallerCoversAsync` path)
  - update the `RoleTemplateAutoGrantTests` counts for templates 2, 3 and 5
- [ ] **Step 2:** Run: fail.
- [ ] **Step 3:** Add the three seed lines; add template 5 to the repair list; implement `GetUserRanksAsync`.
- [ ] **Step 4:** On the HomeTypes page, filter `AvailableUsersInMolecule` to targets the caller may act on (one `GetUserRanksAsync` call, compared with the caller's rank), and re-check each target on assign and unassign with `RoleRankGuard.CanActOnUserAsync`. Skipped targets are counted in the flash message (new key `HomeTypes_SkippedSenior`).
- [ ] **Step 5:** Run the tests above plus `HomeTypesIdorTests`, `HomeTypesListScopeTests`, `RoleRankGuardTests`, `AuditCoveragePermissionsTests`: pass. Update the template/holder lists in `docs/reference/GRANTS-AND-PERMISSIONS-DEEP-DIVE.md` if it names the `ManageHomeTypes` holders (grep first). Commit `feat(access): ManageHomeTypes for מפ"צ, קב"ר and מ"מ, bounded by role rank`.

---

### Task 6: Shared per-user data and the five row builders  (Lane B, start after the calendar sessions merge)

**Files:**
- Create: `Services/UserRowExtrasBuilder.cs` (records, static `QualificationsParser`, `IUserRowExtrasBuilder` + implementation)
- Modify: `ViewComponents/ExcelCalendarTableViewComponent.cs` (`ExcelCalendarRow.Qualification`), `Program.cs` (scoped registration), `Pages/Calendar/Shifts.cshtml.cs` (row sites :996, :1039, :1085 and the hometype `SubLabel` local function at :1137-1145), `Pages/Calendar/Chores.cshtml.cs` (:455), `Services/OverviewCalendarBuilder.cs` (:97, serves Overview and Team)
- Test: `ShiftManager.Tests/UnitTests/Services/UserRowExtrasBuilderTests.cs`

**Interfaces:**
- Produces:
  - `record QualificationChip(string First, int Extra, string All)` with `string Text => Extra > 0 ? First + "+" : First`
  - `record UserRowExtras(string? HomeTypeLabel, QualificationChip? Qualification)`
  - `static IReadOnlyList<string> QualificationsParser.Parse(string? stored)`: tolerates a JSON array, legacy comma text, null and bad JSON; trims, drops blanks, removes case-insensitive duplicates, keeps first-typed order
  - `Task<IReadOnlyDictionary<int, UserRowExtras>> IUserRowExtrasBuilder.BuildAsync(IEnumerable<AppUser> users)`: one hometype query for all users; label is `NameHe ?? Name` under a Hebrew UI culture, else `Name`; only for an existing, active hometype
  - `ExcelCalendarRow.Qualification : QualificationChip?`; the hometype goes into the existing `ExcelCalendarRow.SubLabel`; `BuildUserRow(..., UserRowExtras? extras = null)` (new last parameter, so the existing by-user test keeps compiling)

Today only the Shifts category grouping fills the sub-label. After this task every user row does: Shifts (both groupings), Chores, Overview, Team.

- [ ] **Step 1: Write the failing tests:** `Parse_JsonArray_ReturnsTrimmedDistinctInOrder`, `Parse_LegacyCommaString_Works`, `Parse_NullEmptyOrBrokenJson_ReturnsEmpty`, `Build_NoQualifications_NoChip`, `Build_One_FirstOnly_NoPlus`, `Build_Three_FirstPlusAndFullList`, `Build_InactiveDeletedOrMissingHomeType_NoLabel`, `Build_HebrewCulture_UsesNameHe`. Use `CultureScope` for the culture.
- [ ] **Step 2:** Run: fail.
- [ ] **Step 3:** Implement the parser and builder; register scoped.
- [ ] **Step 4:** In the five row sites call the builder once per page build; set `row.SubLabel = extras.HomeTypeLabel` and `row.Qualification`. Mirrored category rows get the same values by user id. Replace the local `SubLabel(AppUser)` function in `BuildCategoryGroupedRowsAsync` with the builder.
- [ ] **Step 5:** Add builder-level tests: `ShiftsByUser_CategoryAndListGroupings_RowsCarrySubLabelAndChip`, `ChoresRows_CarrySubLabelAndChip`, `OverviewAndTeamRows_CarrySubLabelAndChip`. Run them plus `ShiftsCategoryFallbackTests` and the by-user `ShiftCount` test: pass. Commit `feat(calendar): hometype sub-label and qualification data on every By User row`.

---

### Task 7: Rendering, CSS, column sizing, live-update check  (Lane B)

**Files:**
- Modify: `Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml` (:117-140), `wwwroot/css/calendar.css` (near :4574-4595 and the `.company-badge` block :3167), `wwwroot/js/calendar-column-resize.js` (:171), both resx
- Test: `ShiftManager.Tests/UnitTests/ViewComponents/CalendarRowExtrasRenderTests.cs` (same render approach as `CalendarGridSwitchOffPinTests`)

**Interfaces:**
- Consumes: `ExcelCalendarRow.SubLabel`, `ExcelCalendarRow.Qualification` (Task 6).
- Produces: markup `<div class="excel-calendar__row-label-line"><span class="excel-calendar__row-label-name">…</span><span class="excel-calendar__row-chips"><span class="user-chip user-chip--qual" title="<all, comma-joined>" aria-label="…">First+</span></span></div>`; for rows whose id starts with `user-` the existing sub-label span also gets the class `excel-calendar__row-sublabel--hometype` and `title="Hometype: {0}"`; resx keys `Calendar_QualificationsChipLabel`, `Calendar_HomeTypeSubLabelTitle`. The chips span sits **outside** the name span (four scripts read the name span's `textContent` into dialog titles); no chips markup when there is no qualification. By Shift rows keep today's sub-label unchanged.

- [ ] **Step 1: Write the failing tests:** `Row_WithQualification_RendersChipOutsideTheNameSpan`, `Row_WithSeveralQualifications_ShowsFirstPlusAndFullTitle`, `Row_WithoutQualification_RendersNoChipMarkup`, `UserRow_SubLabel_GetsHometypeModifierAndTitle`, `ShiftRow_SubLabel_IsUnchanged`, `NameSpanText_IsUnchangedByChip`.
- [ ] **Step 2:** Run: fail.
- [ ] **Step 3:** Wrap the name span and the chips span in `.excel-calendar__row-label-line` (flex row, `min-width:0`; the name shrinks first). `.user-chip`: small pill like `.company-badge`, `max-width` about 7rem, `overflow:hidden; text-overflow:ellipsis; white-space:nowrap`, `flex-shrink:0` on the strip, explicit text colour with a dark-theme override. `.excel-calendar__row-sublabel--hometype`: `font-size: 11px` (today's 10px is small), `color: var(--text-muted)`; it keeps the ellipsis and `white-space:nowrap`.
- [ ] **Step 4:** Point `calendar-column-resize.js` at the new line wrapper instead of the name span when measuring, so the label column fits name plus chip.
- [ ] **Step 5:** Run the render tests, `CellAnnotationShortLabelPinTests`, the calendar JS node tests; rebuild; restart the dev app.
- [ ] **Step 6: Browser check** (built-in browser, Hebrew culture cookie `c=he-IL|uic=he-IL`): seed one user with a long Hebrew hometype name and three qualifications, another with neither. In Shifts By User (category and list groupings), Chores, Overview and Team: the sub-label shows under the name for every user with a hometype, the chip sits beside the name, both truncate, hover shows the full list, users without data show nothing, mirrored rows both carry both, By Shift unchanged. Light, dark and RTL: measure the computed contrast of the sub-label and chip text against their background (target 4.5:1; if the sub-label falls short, switch it to the next stronger text token already used in `calendar.css`). Click a user's name cell and open the bottom sheet: its title must not contain chip text.
- [ ] **Step 7: Live update.** Open Shifts By User and Chores in two tabs, change a user's hometype on `/Admin/HomeTypes` in a third, and confirm both tabs update the sub-label and HOME cells within a few seconds without a reload. If a view does not update, report which one and add the missing group to the Task 2 broadcast.
- [ ] **Step 8:** Commit `feat(calendar): qualification chip and readable hometype sub-label on By User rows`.

---

### Task 8: Pin Request 3 and close the EditProfile rank-guard gap

**Files:**
- Modify: `Pages/Admin/EditProfile.cshtml.cs` (:460-470 role-template/active/email application; no rank check today)
- Test: `ShiftManager.Tests/UnitTests/Security/LeadUserManagementScopeTests.cs`, `ShiftManager.Tests/UnitTests/Pages/EditProfileRankGuardTests.cs`

**Interfaces:**
- Consumes: `RoleRankGuard.CanActOnUserAsync`, `RoleRankGuard.CanAssignTemplateAsync`.

Request 3 needs no scope change on `notes-excel`: מפ"צ (template 3) already hold `EditCompanyUsers` (118) molecule-wide through the seed and the startup role-scope migration, and the dev DB shows all 50 מפ"צ users with it. The pin test stops a regression. The `EditProfile` guard is the one real gap; you did not answer that question, so this half is **optional: say "drop Task 8 guard" to cut it**.

- [ ] **Step 1: Write the failing tests:** `LeadTemplate_HoldsEditCompanyUsers_AtMoleculeScope` (seed: template 3, grant 118, `ExpandToMolecule`; passes immediately, it is the pin), `EditProfile_LeadChangesRoleOfSeniorUser_IsRefused`, `EditProfile_LeadAssignsMoreSeniorTemplate_IsRefused`, `EditProfile_LeadEditsEqualRankPeer_IsAllowed` (the current guard allows equal rank).
- [ ] **Step 2:** Run: the guard tests fail, the pin passes.
- [ ] **Step 3:** In `EditProfile.cshtml.cs`, before applying the role template, active flag or email to someone other than self, require `CanActOnUserAsync` on the target and `CanAssignTemplateAsync` on a changed template; refuse with the existing rank-error message.
- [ ] **Step 4:** Run all four tests plus `ProfileServiceTests` and `UsersRankRuleTests`: pass. Commit `fix(access): EditProfile respects the role rank rule`.

---

### Task 9: Make `/Admin/HomeTypes` simple for מפ"צ

What the page does today (read in full): it lists hometypes with Deactivate, Generate and Delete buttons; users are added one at a time from a dropdown inside an expandable row; the create form sits at the very bottom, below the list. Findings that matter once מפ"צ use it:
- There is **no Edit button**. `OnPostEditAsync` exists and works, but nothing in the view calls it, so changing a rule means deleting the hometype (which unassigns everyone) and recreating it.
- The rule form uses jargon ("Cycle length", "Active weeks of the cycle", "Anchor date (Monday of week 1)") with a one-line help each and no worked example, though it does have a live 60-day preview.
- The rotation summary in the list ("4-week cycle, Sun/Mon") is English-only, and several strings are hard-coded English: "Week N", "Last generated:", and the success and error messages in the page handlers.
- After this plan the user list adds themselves to the calendar automatically, so the Generate button and the "needs regenerate" banner are mostly noise.

**Files:**
- Modify: `Pages/Admin/HomeTypes/Index.cshtml`, `Pages/Admin/HomeTypes/Index.cshtml.cs`, `Services/IHomeTypeService.cs` and `HomeTypeService.cs` (`HomeTypeDto` gains optional trailing `CycleWeeks`, `HomeDays`, `WeekOffsets`), `wwwroot/css/home-types.css`, both resx
- Test: `ShiftManager.Tests/UnitTests/Pages/HomeTypesPageUsabilityTests.cs`

**Interfaces:**
- Consumes: the `OnPostEditAsync` handler (Task 3 hooks the sync into it).
- Produces: resx keys `HomeTypes_HowItWorks_Title`, `HomeTypes_HowItWorks_Body`, `HomeType_Edit`, `HomeType_NewButton`, `HomeType_WeekN` ("Week {0}"), `HomeType_Advanced`, `HomeType_CycleSummary`, plus localized replacements for every hard-coded handler message.

- [ ] **Step 1: Write the failing tests:** `Page_RendersAnEditButtonPerHomeType`, `Page_RendersHowItWorksPanel_InBothLanguages` (key present in en and he-IL), `CycleSummary_IsLocalized` (Hebrew culture gives Hebrew day names), `Handlers_UseLocalizedMessages` (no English literal in `TempData` for Hebrew culture), `Edit_PrefillsTheRuleEditor`.
- [ ] **Step 2:** Run: fail.
- [ ] **Step 3: Edit.** Add an Edit button per row that opens the same rule editor card prefilled (name, Hebrew name, cycle, days, weeks, anchor), posting to the existing `Edit` handler; add a "New home type" button at the top that opens the same card empty and scrolls to it. One editor, two modes.
- [ ] **Step 4: Explain.** Add a collapsible "How it works" panel under the page title, both languages, in plain words with one worked example (for instance: "Four-week cycle, home on Sunday and Monday of week 2 → the person is home on Sunday and Monday of every second week. The anchor is the Monday on which week 1 starts. The preview shows the next 60 days."), plus three sentences on behaviour: assigning a user fills their HOME days automatically (4 months ahead, kept topped up); manual HOME days are never overwritten; changing a user's hometype replaces the automatic days from today onward. Replace the anchor and week help texts with sentences that say what to pick.
- [ ] **Step 5: Tidy.** Localize the cycle summary from the new `HomeTypeDto` fields; localize "Week N", "Last generated:" and all handler messages; wrap Generate and Overwrite in a collapsed "Advanced: generate a custom date range" section; keep the regen banner only for the case where sync could not run.
- [ ] **Step 6:** Run the new tests, `HomeTypes*`, and the localization parity tests: pass. Rebuild, restart, then in the browser as a מפ"צ: create, edit, assign a user, delete; read the page once as a first-time user and fix anything unclear. Commit `feat(home-types): edit, explanation and localization on the HomeTypes page`.

---

### Final verification (after all chosen tasks)

- [ ] Full suite: `dotnet test ShiftManager.Tests -- xUnit.ParallelizeTestCollections=false`. Pass count is at least the Task 1 baseline plus the new tests, and zero failures.
- [ ] Manual auto-sync check as a מפ"צ on `/Admin/HomeTypes`: assign a hometype to an Employee; the Shifts By User row shows HOME days and the hometype sub-label. Add a manual HOME on another day. Change the hometype: old rotation days vanish, the manual day stays, new days appear, sub-label changes. Unassign: rotation days vanish, manual day stays, sub-label disappears. A מפק"מ is not offered in the dropdown.
- [ ] Review the combined diff for unintended edits, then run `/code-review`.
- [ ] Update the project memory with the final commit range.

## Self-review notes

- Coverage: hometype sub-label in all By User views (T6-7), qualification rules (T6-7), auto-assign without overwriting manual (T2), delete non-manual and reassign on change (T2), live update (T2, T7), מפ"צ create/edit/delete/assign rank-bounded (T5, T9), page simplicity (T9), 4-month horizon (T2, T4), Request 3 closure (T8).
- Names are consistent across tasks: `GeneratedByHomeTypeId`, `HomeGeneratedThrough`, `HomeSyncResult`, `SyncUserHomeAsync`, `SyncHomeTypeUsersAsync`, `RemoveGeneratedHomeAsync`, `TopUpHorizonAsync`, `GetUserRanksAsync`, `UserRowExtras`, `QualificationChip`, `IUserRowExtrasBuilder`.
- Known limits: HOME rows generated before this change carry no stamp, so they count as manual and are never auto-deleted (a one-off cleanup would need the Generate page's Overwrite mode, which also deletes vacation HOME rows, so it is not part of this plan). The generate-on-assign window is 4 months, so a hometype change drops stamped rows beyond that until the daily top-up refills them.
