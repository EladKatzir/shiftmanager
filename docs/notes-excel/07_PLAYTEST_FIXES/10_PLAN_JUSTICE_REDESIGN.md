# 10 — Plan: Justice redesign (three tabs, one comparison)

## Owner brief

**What changes for users**
- The ⚖ drawer on the calendars and the Analytics page become **one design with three tabs: Shifts, Chores, On-call** (wide on the page, a narrow panel in the drawer, full screen on phones).
- **People** are compared with the average of the people who could do the work. **Groups** (desks, molecules, job types) are compared with their **fair share**.
- **Every row shows exact numbers:** "9 = 6 + 3" (total = done + planned), the average or fair share, the difference (+2.7) and % (+43%); chores in hours with one decimal plus the number of chores; on-call in days. The bar and the small "▲ +4 / ▼ −3" tag are only a quick visual. Tags need ≥ 25% **and** ≥ 2 shifts/days (1 hour for chores), at least 4 people in the table, and at least 4 people in a tagged group.
- **Shifts tab:** week / two weeks / month / custom (≤ 92 days), job type, and a new switch **People | Desks**. Desks mode: one row per desk with eligible people, total, per person, fair share, difference, % and the Morning / Afternoon / Middle / Night / Other columns; click a desk to see its people.
- **Chores tab:** job type › molecule › desk › person. People who don't do chores are listed in grey and never count.
- **On-call tab:** one table per duty type. A person joins a duty's pool when first assigned it, or when ticked on Admin ▸ Users (new column).
- **Kept and improved:** **"By size / Equal share"** (now: by size = share in proportion to *eligible people*, so a 7-person desk is expected to carry 7/27 of what a 7 + 20 molecule did; equal share = every group the same; by size is the default), and **"Compare with"** another period (previous period, the same dates a month earlier, or custom), showing *then → now* with both numbers, on all three tabs and in the drawer.
- **Kept:** Where to focus, ranked candidates (same people as today, fewest-first), the what-if preview, Make it real, CSV (now with the same exact columns), the same permission and 🔒 rows.
- **Removed:** spread index, gauge, donut, 6-month sparkline (optional later), targets button, category filters, equity ribbon.

**What you should know**
- **Numbers will differ from today.** The old "by size" measured desks against their own slot counts and fixed quotas (3 chores, 2 duties per person per month). Now groups are compared with each other by eligible headcount. Consequence: "everyone did too little" is no longer shown. The quota data stays in the database, unused; nothing is deleted.
- Compare counts **today's** eligible people in both periods (the app keeps no history of who did shifts or chores).
- One new table (on-call pool switches); no existing table changes. HQ and the four seeded test desks are left out.

**Your decisions:** D1, D2, D3 are recorded as you decided (§11). **No open questions.**

**How we will know it works (tests and win criteria)**
- **Hand-checked examples** ("golden data") are written as tests before any code: shift time ranges incl. overnight / 23:59 / ties; the 3-vs-4-people tag rule; a 7-person and a 20-person desk under both bases; then → now changes; not-doing-chores; who is in the on-call pool (first assignment, switched off, re-assigned, cancelled, draft). The code must reproduce those exact numbers.
- **Test count** goes from **9,638 to 10,106** (Node tests 1,520 → 1,547); every batch reports the exact count and the new test names, and any unexplained difference stops the work.
- **Permission tests try to break in:** other molecules, other desks, locked desks, a hand-typed or malformed link, the CSV and the compare option; each must be refused (or fall back to the default) and show nothing extra. Names with HTML or Excel formulas are shown as plain text.
- An independent reviewer asked "which bugs would still pass these tests?" and found 28 gaps (e.g. compare rows matched by name, the on-call rule using the wrong date column); each now has a test that would catch it.
- The **new table is tried on a copy of your playtest database** (read-only copy, never your live data) and the old data must come out byte-for-byte identical.
- **Hebrew, right-to-left, dark theme and colour contrast** are checked by tests and screenshots; **60 people** must load quickly (a fixed number of database queries whatever the size; on a test lane the page answers in under 0.5 s, under 0.9 s with compare).
- **Not done** means, for example: a count that doesn't add up, a test weakened to pass, a new build warning, one language only, or the drawer hiding a number the page shows.
- At the end you get a **15-step click-through** (§10.4) on a spare lane with its own test area of known numbers, e.g. desk S shows "35 = 30 + 5, fair share 28.0, +7.0, +25% ▲".

**Batches** (each: tests first, review, merge into notes-excel): **B0** baseline (S) · **B1** rules, maths, compare and basis (L) · then side by side **B2** table look (L), **B3** Shifts People/Desks + Chores (L), **B4** on-call pool + new table (L) · **B5** wire-up, permissions, CSV, browser tests (L) · **B6** clean-up, Help, release notes (M).

---

## 0. How to use this plan

- The implementer reads only this file plus the code it names. Every `file:line` here was read on `notes-excel` @ `59bdf44` (2026-12-16). Line numbers drift; re-grep before editing.
- **UNVERIFIED** marks a claim the plan relies on but did not prove.
- **Project rules hold for every batch** (from `08_HANDOFF_PLANNED_LATER.md` §"Rules that held this round"):
  - Write the RED test first.
  - Build with `dotnet build -c Release`, then run `dotnet test --no-build -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1`. **Check the test count** against §7.3: a stale DLL can pass.
  - Run the Node tests with `node --test tests/js/`.
  - Work in a worktree branch, review each batch, then merge `--no-ff` into `notes-excel`. Never merge while a test run is using the main checkout.
  - resx: grep a key before adding it; add it to **both** `SharedResources.resx` and `SharedResources.he-IL.resx`. Hebrew "Company" = **דסק**. On a merge conflict keep both sides and check that no value was lost.
  - Never edit `FinalProductPublish/` by hand.
  - Migrations are additive only.
  - Grants are append-only; never insert a GrantType mid-seed.
  - Every `IgnoreQueryFilters()` gets a `// SECURITY-AUDITED:` comment.
  - Every POST that takes ids re-verifies scope.
  - Colours are strict `#RRGGBB`.
  - Follow the CSS text-contrast rules.
  - No native `alert()`; use `FeedbackModal` / `Toast`.
  - Never touch the owner's :5000 app or its `app.db`.
  - The test password lives only in `SM_TEST_PWD` and is never printed.
  - Browser checks run on **lanes 2–5 only** (`run_isolated.ps1 -Lane N`). **Lane 1 (127.0.0.1:5199) is the owner's live playtest** (`08_HANDOFF_PLANNED_LATER.md:12-13`).
- **Extra rules for this work:**
  - **New or rewritten JS** follows the ES5 style of `justice-panel.js`: `var`, `function`, no arrow functions, **no destructuring defaults**.
    - Reason: the served files are minified by NUglify (`Program.cs:55-62`), which breaks destructuring defaults.
    - Guards: `tests/js/minifier-safe-defaults.test.js` and `ShiftManager.Tests/IntegrationTests/ServedMinifiedDefaultsTests.cs`. Both must stay green.
  - **Repo-wide scanners** in `ShiftManager.Tests` (CSS contrast, localization keys used by cshtml/JS, no native dialogs …) pick up the new files automatically. A failure there is a real finding, not noise.
  - **Page-model tests use `Mock.Of<IStringLocalizer<SharedResources>>()`**, whose indexer returns `null` (e.g. `AnalyticsDefaultPeriodTests.cs:81`).
    - So `AnalyticsModel.OnGetAsync`, `OnGetFragmentAsync` and `OnGetExportCsvAsync` must **not** dereference `_localizer[...]` on the success path.
    - Localize in the partials (`@Localizer`) and keep CSV headers English.
- Default agent budget from memory: ask the owner for the model and agent count; default is at most 2 agents at once.

## 1. Goal, decided requirements, non-goals

**Goal.** Replace the drawer (`Pages/Shared/_JusticePanel.cshtml` + `wwwroot/js/justice-panel.js`) and `/Admin/Analytics` with three tabs (Shifts, Chores, On-call). They are built on **one** view-model and drawn by **one** server-side renderer. Each person or group is compared only with the average of eligible peers.

**Decided requirements (owner, fixed)**

- **R1 — One design (Approach A).**
  - The full page is the wide layout. The drawer shows the same tabs at 380px (full screen on phones).
  - The drawer opens on the tab that matches the calendar, carrying the calendar's job type and period.
  - "Open full view" keeps that state.
- **R2 — One comparison rule.**
  - A **person** is compared with the average of the eligible people: Σ total ÷ eligible count.
  - A **group** row (desk, molecule, job type) is compared with its **fair share** under the chosen basis (R9).
  - Dropped: deviation bands, spread index, gauge, donut, sparklines, targets table and button, and the old capacity / target-weighted "expected" (§4.4 "Basis").
  - **Kept and redesigned:** the A/B period comparison (R11) and the "By size / Equal share" basis (R9).
  - Grants 133/134 stay seeded. JusticeTarget and grant 134 are left dormant (§6.1). No destructive migration.
- **R3 — Visuals.**
  - Total column = a bar with a thin tick at the row's average / fair share. Solid fill = done, dashed outline = planned. The compared figure is done + planned.
  - Outliers get a chip with glyph + number, never colour alone. Chip text uses `--text`.
  - The bar and chip are the quick visual only; every row also shows the exact numbers (R12).
  - Flag rule:
    - flag when |total − expected| ≥ 25% of expected **and** ≥ 2 units (60 min for chores), where expected = the average (person) or the fair share (group);
    - no flags when fewer than 4 eligible people in the table;
    - a group row is tagged only when the group itself has ≥ 4 eligible people (D3, all group rows).
  - 1–2 sentences above the table name the outliers.
  - Breakdown cells use the same tint + glyph rule. Headers are sortable.
  - RTL-safe layout; numbers carry `dir="ltr"`.
  - 🔒 rows can be read but are not links (A5 stays).
  - Greyed rows use `--text-muted` + a glyph + a written label, never `opacity`.
- **R4 — Shifts tab.**
  - Periods: week / 2 weeks / month / custom, capped at 92 days.
  - Job-type picker.
  - Pool = DoesShifts, no GroupUser, matching the job type.
  - Columns: Total, Average, Difference, %, Morning, Afternoon, Middle, Night, Other (exact set in §5.3). Buckets come from the shift's whole time span (§4.3).
  - HOME / HOME_AM / HOME_PM / OFFLINE are excluded.
  - Totals show as "9 = 6 + 3" (total = done + planned). Expanding a row shows the exact shift-type names.
  - Rows switch **People | Desks** (R10).
- **R5 — Chores tab.**
  - Duration-weighted, shown in hours.
  - Hierarchy: job type (null → "No job type") › molecule › desk › people. Each group level is compared with its siblings by the chosen basis (R9); groups show total hours, hours per person and the fair share.
  - People with DoesChores = false:
    - are listed greyed under "Not doing chores (n) · not in the average" with ⊘ + a label + "—";
    - are in no average and no headcount at any level.
  - A chore-doer with no chores shows `0.0` hours.
  - A waiver holder still counts as a chore-doer.
- **R6 — On-call tab.**
  - One table per duty type: built-ins Hakam=0 and Lead=1, plus active `OnDutyTypeConfig` types.
  - Counts days. Average = total ÷ pool size.
  - The pool is derived from a new additive table plus assignment history (§3, §4.6).
  - Manual per-type checkboxes on Admin ▸ Users, with a grant check and IDOR re-verification.
  - People switched off appear in a collapsed "not counted" row.
- **R9 — Basis for group rows: "By size" (default) / "Equal share".**
  - Applies only where a row is a group: Shifts in Desks mode, and Chores at the job-type, molecule and desk levels.
  - **By size:** a group's fair share = level total × (its eligible people ÷ all eligible people). Same as comparing its per-person figure with the level's per-person average.
  - **Equal share:** every group that has eligible people has the same fair share = level total ÷ number of such groups.
  - "Eligible" is the same rule as the person tables: DoesShifts + job type (Shifts), DoesChores (Chores).
  - On person tables the control is **not rendered**; the line `Justice_Basis_PersonNote` ("Each row is one person, so everyone is compared with the same average.") appears only when `basis` is in the query (§5.3).
  - The old capacity / target-weighted "by size" is retired (§4.4 "Basis").
- **R10 — Shifts rows switch: People | Desks** (default People).
  - Desks mode: one row per counted desk of the molecule, with eligible people, total, per person, fair share, difference, % and the five time-range columns, compared by the basis.
  - A desk row opens its people (People mode filtered to that desk, still compared with the whole molecule's average).
  - Read-vs-drill (A5): a desk the viewer can read but not open shows 🔒, as today's per-desk view.
  - On-call has no desk mode (optional extra X2, §9.6).
- **R11 — Compare with another period** (all three tabs, full page and drawer).
  - Presets: previous period (what **this page's own** "previous" arrow shows, `JusticeUrls.Prev()`; not the calendar's arrow), the same dates a month earlier, custom dates (≤ 92 days).
  - Every compared figure shows both exact numbers and the signed change: "then 9 → now 12 (+3)".
  - Both periods are measured on **today's** group of eligible people (the app keeps no history of who did shifts or chores, or who was in a pool).
  - The 6-month sparkline stays removed (optional extra X1, §9.6).
- **R12 — Exact numbers everywhere.** Every row shows the real figures (total = done + planned, average or fair share, signed difference, %, breakdown counts; hours with 1 decimal; days), in compare mode also the other period's figure and the change. The drawer shows the same numbers in two-line rows plus an expandable details line (§5.3). The CSV carries the same columns (§9.2).
- **R7 — Keep the drawer helper, re-based.**
  - "Where to focus", ranked candidates, what-if preview and Make-it-real all stay.
  - Ranking = fewest vs the average.
  - Preview = the candidate's before → after against the average.
- **R8 — Keep:**
  - the done/planned split, with today = server local date (PD-7);
  - the default period, the whole current month (PT-14 / Q17 b);
  - CSV export (simpler columns, still through `CsvSafe`);
  - `ViewJusticeTable` and all scope gating.
- **R8 — Fix:**
  - the drawer's UTC dates;
  - the missing key `Justice_Widget_EquityRibbon`;
  - raw enum chips;
  - e2e test desks shown as rows on the playtest copy;
  - the hidden-state leak of the candidates view (§2.3 F4).

**Non-goals**
- No new grants. No change to who can open `/Admin/Analytics` or the drawer.
- The calendar's own tab (לשונית) does not narrow the Shifts tab. Calendar tabs prioritise but never limit (memory "Calendar Tabs + Selectors").
- Desk "Hide from my calendar" (PT-07) does not hide counted work.
- Trainee shadow slots (`ShiftAssignment.TraineeUserId`) are not counted, same as today (`JusticeService.cs:651` counts `UserId` only). `IsTraineeShift` rows are counted because the trainee is the `UserId`.
- Membership in a second desk (`CompanyMembership`) does not add a person to another molecule's pool. The pool uses the home desk, the same rule as the calendar roster (`ShiftCalendarQueries.cs:106-119`).
- On-call pool rows are not included in Import/Export (`ImportService`). They are configuration, so Archive/Purge leave them alone. They go away only through user delete (explicit step, plus the FK cascade).
- `Generated` in the CSV header stays a UTC timestamp with a "UTC" label (unchanged).
- **The drawer helper's candidate reach is unchanged per kind** (§2.3):
  - shift = people of the instance's desk;
  - chore = people of the target person's desk;
  - on-call = people of the caller's active-desk molecule.

  Only the ranking, the numbers and the "outside the average" divider change. Widening the reach would list people the caller may not be able to assign (e2e `test_p0_09` relies on the first unblocked candidate being assignable).
- Assignments on **area-scoped shift types with no molecule** are not counted. This matches the calendar's own read rule (`ShiftCalendarQueries.cs:121-141`, "Area-scoped shift types without a molecule are not read").
- The Shifts-tab person list is deliberately narrower than the calendar's "By person" roster: it adds `DoesShifts` and excludes HQ and seeded test desks.
- **Unchanged exposure on Shifts:** a desk-scoped `ViewJusticeTable` grant resolves to that desk's whole molecule (`GrantService.cs:557-569`). Today's `/Admin/Analytics` "UsersInMolecule" level already shows that molecule's people under the same gate (`Analytics.cshtml.cs:564-577`). The Shifts People mode keeps that rule, and narrowing it is out of scope.
  - Desks mode keeps today's **per-desk** rule instead (`CompaniesInMolecule`, `Analytics.cshtml.cs:613-627`): a desk outside the viewer's accessible desks is 🔒.
  - Every role template grants `ViewJusticeTable` molecule-wide or wider (`RoleTemplateSeed.cs:994-1000`), so inside a viewer's own molecule no desk is 🔒 in practice. Only a hand-made single-desk grant sees 🔒 desks whose people People mode still lists (today's behaviour; §9.1).
- Sparklines and an On-call per-desk view are not in scope (optional extras X1 / X2, §9.6).

## 2. Verified current state (file:line)

### 2.1 Service and models
- `Services/IJusticeService.cs` (101 lines). Methods:
  - `GetJusticeViewAsync` ×3 (16, 26, 34);
  - `GetComparisonViewAsync` (49);
  - `GetSparklineSeriesAsync` (67);
  - `GetTargetsAsync` (74);
  - `GetInContextViewAsync` (85);
  - `GetEligibleCandidatesAsync` (93);
  - `PreviewImpactAsync` (100).
  - The only implementer is `Services/JusticeService.cs:27`. Tests use `Mock.Of<IJusticeService>()` (18 files, plus kits `ShiftsPageKit.cs:155`, `ChoresPageHarness.cs:78`, `OnCallPageKit.cs:114`). Adding interface members compiles; removing them only breaks callers.
- `Services/JusticeService.cs` (1835 lines):
  - Constructor `(db, IShiftAssignmentService, IChoreService, IOnDutyService, TimeProvider? time, ICompanyLocalizationService? names, ITenantResolver? tenantResolver)` (53-69).
  - `Today()` = server local date (72).
  - Done/planned split (620-630).
  - Per-user counter (640-717):
    - shifts filter `a.CompanyId in companyIds` (652);
    - exempt keys (657-660);
    - chores Σ `WeightMinutes` (678-695);
    - on-duty joined to the home desk (703-711).
  - `BuildShiftHolesAsync` (1288) filters `si.CompanyId in companyIds` (1300). This is the provenance column PD-1 says never to filter by.
  - `BuildChoreHolesAsync` (1365).
  - `BuildOnDutyHolesAsync` (1487) is **global**, not per area (1506-1514). It labels with raw `"Hakam"`/`"Lead"`/`"Type N"` (1516).
  - `GetEligibleCandidatesAsync` (1591): job-type rule `u.JobTypeId == null || == jt` (1621); orders by `DeviationPercent` (1665-1668).
  - Eligibility checks (1673-1730) delegate to:
    - `ValidateShiftAssignmentAsync`;
    - `ChoreService.ValidateChoreAssignmentAsync(userId, date, moleculeId, choreTypeId: null, overrideToken: null, ct)` (1697);
    - `OnDutyService.ValidateOnDutyAssignmentAsync` (1718).
  - `PreviewImpactAsync` (1756) is spread-based.
  - Shift-type names resolve through `ShiftTypeNames.ResolveAsync(_names, types, _tenantResolver.GetCurrentTenantId(), culture)` only when both optional services exist (1333-1341).
- `Services/JusticeViewModels.cs`:
  - `JusticeQuery` (10), `JusticeRow` (49), `InContextJusticeViewModel` (177), `UnfilledHole` (193-202);
  - `HoleSelector` (212-220, carries `JusticeQuery ParentScope`);
  - `RankedCandidate` (232-240), `CandidateEligibility` (248-251), `SimulatedAssignment` (256), `ImpactPreviewViewModel` (260-268).
- `Models/JusticeEnums.cs`: `JusticeScope`, `JusticeLevel`, `JusticeWorkType`, `PeriodKind`, `FairnessBasis` (68).
  - `Models/JusticeTarget.cs:35,40,58` uses `JusticeWorkType`, `JusticeScope` and `PeriodKind`, and the migration designers name them, so **the enums file stays**.
- JusticeTarget:
  - `AppDbContext.cs:116` (DbSet), 1140-1142 (filter), 2508-2519 (config).
  - `Users.cshtml.cs:2629-2631` nulls `JusticeTarget.CreatedByUserId` on user delete. Keep the table.
- Grants:
  - `Data/SeedData/GrantTypeSeed.cs:327-333` (133 `ViewJusticeTable`, 134 `EditJusticeTargets`).
  - `RoleTemplateSeed.cs:989,1003`.
  - Pinned counts in `RoleTemplateAutoGrantTests.cs:186-200` and `GrantServiceTests.cs:1042-1049,1098` (`HaveCount(138)`).
  - `EditJusticeTargets` is used only by `Pages/Admin/Analytics.cshtml:73` (disabled button) and the seeds.

### 2.2 Shared calendar rules (reuse, do not re-invent)
`Services/ShiftCalendarQueries.cs`:
- `ShiftTypesForCalendar(shiftTypes, moleculeId, areaId, jobTypeId)` (28-38): typed-or-null; Tech (null) = only null.
- `ShiftTypesOfMolecule` (50-59): the molecule's types plus the area overlay.
- `ChoresOfMolecule(chores, companies, moleculeId)` (71-80): `c.MoleculeId == m || (c.MoleculeId == null && desk of c.CompanyId in m)`.
- `UsersForCalendar(users, companies, moleculeId, jobTypeId)` (106-119): active, not GroupUser, home desk in the molecule, and `u.JobTypeId == jobTypeId` when set. **No DoesShifts filter.**
- `AssignmentsForCalendar(assignments, moleculeId, jobTypeId)` (130-141): `ShiftType.MoleculeId == m`, typed-or-null. Area-scoped types with no molecule are **not** read.

`Services/PersonShiftQueries.cs:62-67` `AssignmentsOfUsers(db, userIds)`: IgnoreQueryFilters (already security-audited), by `UserId`.

Other facts:
- `ShiftInstance` has `CompanyId`, `ShiftTypeId`, `WorkDate`, `StaffingRequired` and no time columns (`Models/ShiftInstance.cs:8-62`).
- `ShiftAssignment` has `UserId?`, `TraineeUserId?`, `IsTraineeShift` and no draft flag (`Models/ShiftAssignment.cs:8-25`). Drafts live in separate tables, so `ShiftAssignments`, `Chores` and `OnDuties` hold only published rows.
- `Models/ShiftType.cs:149-150` `TimeOnly Start` / `End` ("if End <= Start => wraps"). Keys at 9-18 (HOME, HOME_AM, HOME_PM, OFFLINE …).
- Seeded times:
  - `TechShiftTypeSeed`: MORNING 08-16, AFTERNOON 16-00, NIGHT 00-08, HOME 00:00-23:59, OFFLINE 00:00-00:00;
  - HOME_PM 16:00-23:59 and HOME_AM 00:00-13:00 are created by `Services/HomeTypeService.cs:235-238` (`EnsureHomeShiftTypeAsync`).
- Custom types 06-14 and 22-06 were seen in a read-only look at a dev DB (Helper 2). This is data, not code, so it is not re-verifiable here.
- **Nothing buckets shift times today**; colours go by key.
- Job types:
  - `JobTypeService.GetJobTypesForMoleculeAsync(moleculeId)` (`Services/JobTypeService.cs:45-61`): active, same area, molecule null or equal, workforce-only rule.
  - The Shifts page defaults the job type to the viewer's own (`Shifts.cshtml.cs:248-251`), validates it against the list (279-284), and forces null on Tech (271-276).
- Chores:
  - `ChoreService.ResolveWeightMinutes(start, end, typeDefault)` is `internal static` (`ChoreService.cs:72-81`).
  - `DEFAULT_CHORE_WEIGHT_MINUTES = 480` (21).
  - `ChoreType.DefaultWeightMinutes` (`Models/ChoreType.cs:19`).
- On-call:
  - `OnDuty` is global, with `UserId`, `Date`, `Type`, `CreatedAt` (UTC default), `CanceledAt`. No query filter.
  - Every write path sets `CreatedAt = UtcNow`, except `ImportService.cs:1004`, which keeps the imported value.
  - `OnDutyType` enum: Hakam=0, Lead=1 (`Models/Support/Enums.cs:103`). Custom types are `OnDutyTypeConfig` from TypeValue 2 (`Data/SeedData/OnDutyTypeSeed.cs:13`).
  - Officer rule:
    - Lead is always officer-only;
    - a custom type is officer-only when `RequiresOfficerRank` is set (`OnDutyService.cs:716-727`);
    - officer = `(int)Rank >= 9` (704-705);
    - `IsValidDutyTypeAsync` (729-737).
  - Duty-type list with localized names: `OnCall.cshtml.cs:269-315` (`LoadDutyTypesAsync`). Built-ins use the resx keys `Hakam`/`Lead`; custom types use `NameHe`/`NameEn` by UI culture.
  - Viewing the on-call calendar is `[Authorize]` only. `OnCallCalendarAccess.GetViewableAreasAsync` / `GetViewableAreaIdsAsync` (`Services/OnCallCalendarAccess.cs:19-82`) give:
    - `ViewAllAreas` holders: every active area;
    - everyone else: the home desk's area plus the area of any grant row carrying an `AreaId` (43-75).

    So per-person on-call duties of those areas are already visible on that calendar. **They are not visible for other areas**, even ones that contain a molecule the viewer has `ViewJusticeTable` on.
  - Today's on-call Justice drawer shows only per-molecule aggregates: `JusticeLevel.MoleculesInArea` at `OnCall.cshtml.cs:726-733`.
- Seeded e2e desks:
  - `TestDataSeed.TestCompanies` slugs `test-company-empty`, `test-company-full`, `multi-test-a`, `multi-test-b` (`Data/SeedData/TestDataSeed.cs:63-76`), stored in `Company.Slug` (`Models/Company.cs:14`, nullable).
  - Seeded only when `IsTestEnvironment()` (87-94). They never exist in production.
  - The e2e fixtures already exclude them by name (`tests/e2e/notes-excel/fixtures/make_dense_data.py:116`).

### 2.3 Pages, partials, JS, CSS

**Host handlers** (all three hosts are `[Authorize]` only; the Justice handlers gate on `GetAccessibleMoleculeIdsForGrantAsync(…,"ViewJusticeTable")`):

| | Shifts.cshtml.cs | Chores.cshtml.cs | OnCall.cshtml.cs |
|---|---|---|---|
| `OnGetJusticeAsync` | 1650 | 830 | 703 (+ its own inline UTC period at 720-724) |
| JSON builder | `BuildJusticeJson` 1702 | `BuildJusticeJson` 864 | `BuildJusticeJson` 739 |
| `OnGetJusticeEligibilityAsync` | 1736 | 911 | 781 |
| `OnGetJusticePreviewAsync` | 1823 | 978 | 845 |
| `ResolveJusticePeriod` (**`DateTime.UtcNow` bug**, ±15 days) | 1688 | 1035 | 899 |
| eligibility JSON builder | `BuildEligibilityJson` 1881 | `BuildChoreEligibilityJson` 1044 | `BuildOnDutyEligibilityJson` 908 |
| `BuildPreviewJson` | 1912 | 1075 | 939 |

- `TryParseRowId`: Chores 895, OnCall 766.

**Candidate reach today (keep it):**
- **Shift:** the people of the instance's desk.
  - The handler passes `ParentScope = UsersInCompany(instance.CompanyId)` (`Shifts.cshtml.cs:1796-1813`).
  - The service keeps rows of that view with `JobTypeId == null || == jt` (`JusticeService.cs:1602-1622`).
  - **The preview handler passes `JobTypeId: null`** (`Shifts.cshtml.cs:1872`), unlike eligibility (1810). Fix it in B5.
- **Chore:** the people of the target person's desk (`Chores.cshtml.cs:952-969`, `UsersInCompany(targetCompanyId)`). The handler verifies that the target's molecule equals the page's `MoleculeId` (930-947).
- **On-call:** the active users of the non-HQ desks of the caller's **active-desk** molecule.
  - The molecule comes from `_companyContext.CompanyId` (`OnCall.cshtml.cs:796-814`).
  - Scope is `Molecule` with `UsersInCompany`, which yields no rows. The service then falls back to `ResolveUsersInScopeAsync` → `ResolveScopeCompanyIdsAsync` (`JusticeService.cs:1737-1750`).
  - e2e `test_p0_07` (426-453) relies on this: it picks an unblocked candidate of **another desk** of the area and expects Make-it-real → 403.

**Eligibility JSON keys today (e2e reads `userId`, `hardBlockReason`, `warnings`, `isHardBlocked`):**

| Host | top level | `candidates[]` | `hardBlocked[]` |
|---|---|---|---|
| Shifts | `shiftInstanceId, shiftTypeId, date, kind` | `userId, displayName, avatarUrl, actual, expected, deviationPercent, band, isHardBlocked, warnings` | `userId, displayName, avatarUrl, band, hardBlockReason` |
| Chores | `kind, date, moleculeId, targetUserId` | same as Shifts | same |
| OnCall | `kind, date, dutyTypeValue, moleculeId` | same as Shifts | same |

- Shifts `warnings` are localized server-side (1899); Chores and OnCall send keys.
- `CalendarKind` values passed to the drawer are `"shifts"`, `"chores"`, `"onduty"` (`Shifts.cshtml:131`, `Chores.cshtml:131`, `OnCall.cshtml:125`).
- Each page also has its own local-date period method:
  - `CalculateDateRange()`: Shifts 467-512 (uses `DateTime.Today`, local; `ViewMode` week/2weeks/month/next7; `Start` taken as-is), Chores 248, OnCall 210;
  - bound `Start` and `ViewMode`: Shifts 105-111, Chores 85, OnCall 77.
- Partial use and assets:
  - partial invoked at `Shifts.cshtml:129-138`, `Chores.cshtml:124-138`, `OnCall.cshtml:122-131`;
  - assets at `Shifts.cshtml:612-613`, `Chores.cshtml:369-370`, `OnCall.cshtml:318-319`.
- Chores page:
  - `Chores.cshtml:45` emits `data-justice-molecule-id` (read by e2e `ch_kit.py:63`; **keep**);
  - `Chores.cshtml:140-157` is the Justice chore-category selector (**remove**);
  - `ChoreCategoryFilter` is Justice-only:
    - property `Chores.cshtml.cs:92`, read only at 858 (`OnGetJusticeAsync`);
    - threaded through `catParam` (`Chores.cshtml:32,86,106,175`) and the endpoint (125-128);
    - pinned by `CalendarToolbarLinksKeepTogglesTests.cs:141-158`.
  - `Model.ChoreCategories` (`Chores.cshtml.cs:119,195`) is read only by that selector.

**Drawer partial and its JS** (`Pages/Shared/_JusticePanel.cshtml`, 184 lines):
- Trigger in `<require-grant key="ViewJusticeTable">` with `data-justice-trigger` / `-endpoint` / `-kind` (28-40).
- Shell `aside#justice-panel-drawer[data-justice-drawer][hidden]` (43-48); `[data-justice-close]` (55-60).
- States:
  - loading `[data-justice-loading]` (70);
  - error `[data-justice-error]` (79);
  - candidates view `[data-justice-candidates-view]` (88) with the chore form (103-127);
  - content `[data-justice-content]` (134).
- Equity ribbon `<details>` with the missing key `Justice_Widget_EquityRibbon` (168-172).
- `Pages/Shared/JusticePanelModel.cs` is built only by the three host `.cshtml` files.

`wwwroot/js/justice-panel.js` (921 lines):
- `setHidden` (64);
- `fetchPayload` (125, JSON);
- `renderScopeChip` (167, **raw enum names**);
- `renderFocusList` (230-269), which emits the e2e hooks `.justice-focus-list__item` and `data-justice-hole-shift-instance/-date/-kind/-rowid/-molecule-id/-duty-type`;
- `openForHole` (291);
- `buildEligibilityUrl` / `buildPreviewUrl` (339-365): replace `handler=Justice`, or append it when absent;
- `candidateRowHtml` (398-438), with hooks `.justice-candidate[data-justice-candidate-user]` and `.justice-candidate__row`;
- `renderPreview` (482-543), spread-based, with a hard-coded chore 480 (511);
- `makeItReal` (553), which calls `window.quickAddShift` / `quickAddOnDuty` / `quickAddChore`;
- `activateChoreHoles(holes)` (691-705). It sets `data-justice-hole="1"` on Chores grid cells (`[data-row-id="user-N"][data-date][data-justice-cell-eligible="1"]`) for the JSON focus items, and resets earlier ones. `_CalendarRow.cshtml:186-187` documents this. **Without it, chore holes never highlight on the grid.**
- `init` (766-877):
  - portals the drawer to `<body>`;
  - one delegated `document` click handler routes:
    - grid cells `[data-justice-hole="1"]` (outside the drawer) → `openForHole(rowId, date)`;
    - focus items → `openForHoleByInstance` (shift) or `openForHole` (chore / onduty, via `data-justice-hole-rowid`);
    - candidate rows → preview;
    - `[data-justice-make-real]` and the back button.
- `openForHoleByInstance` (883-914) has its **own copy** of the `handler=Justice` → `JusticeEligibility` URL rewrite (888-892).
- **No test parses `handler=Justice` JSON** (grep over `tests/e2e`, `ShiftManager.Tests`, `tests/js`). Only the Eligibility / Preview JSON is consumed by e2e.

**F4 — hidden-state leak (verified).** `justice-panel.css:402-410` gives `.justice-drawer__candidates` `display:flex`. Author CSS beats the browser's `[hidden]{display:none}`, and no global `[hidden]` reset exists in `wwwroot/css`. So the candidates view stays laid out while `hidden`. The drawer shell itself is deliberately kept `display:flex !important` while `[hidden]` (68-73, a visibility-only hide).

**Analytics page.** `Pages/Admin/Analytics.cshtml.cs` (636 lines):
- `[Authorize(Policy = "Grant:ViewJusticeTable")]` (25).
- Constructor `(localizer, justiceService, grantService, db, logger, TimeProvider? time = null)` (34-48). **Keep it.** `AnalyticsDefaultPeriodTests` constructs it.
- Query params (52-90). `OnGetAsync` (140-242): read gate (171), drill gate (182), drillable children (191).
- `OnGetExportCsvAsync` (244-318) checks **only** the read gate (262-265), not the drill gate, and writes 11 columns (295).
- `LocalToday` / `ThisMonthStart` / `ThisMonthEnd` (324-330); `CsvText` → `CsvSafe.Field` (338).
- `PopulateScopeOptionsAsync` (342); `NormalizeScopeAndLevelDefaults` (478).
- Gates: `UserCanAccessScopeAsync` (521; Area = contains an accessible molecule), `CanDrillScopeAsync` (564; Area = `GetAccessibleAreaIdsForGrantAsync`), `ComputeDrillableChildIdsAsync` (594).

`Analytics.cshtml`:
- CSS/JS links at 36/40;
- disabled targets button at 73-78;
- rows at 741-931 (`tr.locked` / `drillable[data-drill-href]`, the 🔒 badge keys `Justice_LockBadge*` at 804-812).

`justice.js` drill handler detail: `DRILL_INNER_SELECTOR = 'a, button, input, select, label, textarea'` (532). A click inside any of those inside the row is left to that control and is **not** a drill (561-562). So a drillable row must not rely on an inner button for its own action.

**Other front-end pieces:**
- `wwwroot/js/justice.js` (587 lines). The drill-row section (521-579) is delegated on `document`: `tr.drillable[data-drill-href]` plus the same-site path guard. `tests/js/justice-drill-row.test.js` (10 cases) runs the real file.
- Grid cells keep their markers: `Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml:188-210` (`data-justice-hole`, `-row-kind`, `-cell-eligible`), pinned by `CalendarRowNoteRenderingTests.cs:299-302`. `calendar-quick-entry.js:1202-1211` reads them. **Unchanged.**
- JS localization:
  - `Pages/Shared/_LocalizationScript.cshtml:328-343` lists the `Justice_Panel_*` keys;
  - `ShiftManager.Tests/UnitTests/Localization/JsLocalizationAllowlistTests.cs:39` registers `["justice-panel.js"] = { "loc" }`;
  - every `loc('Key')` read must be in that list and in both resx files.
- Static assets are minified by WebOptimizer from globs (`Program.cs:56-62`), so a new `js/*.js` or `css/*.css` needs no registration.
- Render-test harness: `ShiftManager.Tests/Helpers/RazorPartialRenderer.cs` renders a real partial anonymously in xUnit collection `RazorPartialRenderer.CollectionName`. `<require-grant>` does not render for an anonymous user, so keep grant checks **out** of shared partials.
- `.sr-only` / `.visually-hidden` exist (`wwwroot/css/components.css:11,1562`).
- Tokens, verified in `wwwroot/css/tokens.css`, light / dark:
  - `--text` 39 / 170;
  - `--text-muted` 40 / 171;
  - `--surface` 32 / 163;
  - `--border` 45 / 176;
  - `--info` 78 / 209;
  - `--info-soft` 80 / 211;
  - `--warning-soft` 68 / 199;
  - `--danger` 72 / 203.

### 2.4 Users page
`Pages/Admin/Users.cshtml.cs` (3638 lines), `[Authorize(Policy="Grant:ManagerHomeAccess")]` (23):
- Constructor (48-70) ends with three optional broadcasters. 13 test files call `new UsersModel(`.
- `UserVM` is a positional record whose trailing parameters have defaults (96), so a new trailing defaulted parameter keeps every caller compiling. `PageSize = 50` (136).
- `AuthorizeUserEditAsync(id)` (1900-1919): AdminAccess OR `HasGrantForCompanyAsync("EditCompanyUsers", u.CompanyId)`.
- Pattern to copy: `OnPostUserChoreCategoriesAsync([FromBody] …)` (2090-2118). It validates ids, writes, audits (`LogUserActionAsync`) and returns JSON with 403 on failure.
- User delete cleanup steps, e.g. 3j `UserShiftCategories` (2563-2567).

`Users.cshtml`:
- headers (919-936): **14** `<th>` (Name … Actions). The membership expander row uses `var colSpan = 11;` "match the number of `<th>` columns" (1213), which is already wrong (pre-existing);
- DoesChores cell with the `.js-edit-chore-cats` button (1077-1100);
- `choreCategoriesDialog` (1554-1564);
- JS (1906-1964): posts `?handler=UserChoreCategories` with `RequestVerificationToken`; errors go to `window.FeedbackModal.show('error', …)`.

### 2.5 Tests and e2e that touch Justice (Helper 1 inventory, 168 direct cases)

| File (cases) | Fate | Batch |
|---|---|---|
| `JusticeAuthorizationTests` (10) | keep (GrantService only) | — |
| `JusticeChoreWeightingTests` (8) | port intents → Chores builder tests; delete old | B3 / B6 |
| `JusticeHoleLabelNamesTests` (4) | port → where-to-focus label tests | B3 / B4, delete B6 |
| `JusticeLocalizedNamesTests` (6) | port → builder name tests | B3 / B4, delete B6 |
| `JusticeServiceAccountTypeAndDoesShiftsTests` (7) | port → Shifts pool tests | B3, delete B6 |
| `JusticeServiceBugfixTests` (3) | review each; port what still applies | B3, delete B6 |
| `JusticeServiceCategoryTests` (5) | delete (category filters dropped) | B6 |
| `JusticeServiceChoreOnDutyEligibilityTests` (4) | rewrite for the re-based helper | B5 |
| `JusticeServiceFairnessBasisTests` (6) | **5 port** (same 2 / 4 / 6 fixture) → `GroupBasisTests` (B1 maths) + Chores desk-level basis tests (B3): by size scales with eligible headcount; equal share = same fair share per group; equal-share differences; the two bases differ for unequal sizes; default = by size. **1 delete:** `BySize_Deviations_ReflectCapacityWeighting` (capacity / target expectation retired) | B1 / B3, delete old B6 |
| `JusticeServiceSharesAndDrillTests` (19) | 7 port (A5 / drill) → Chores A5 tests and Shifts Desks-mode lock tests; **4 port** (basis intents: equal-share expected per group, by-size expected per group, the active basis drives the flag, default by size) → `GroupBasisTests`; **8 delete** (share-of-total columns and the "both bases precomputed for a client-side toggle" contract; the toggle is now a server link) | B1 / B3, delete old B6 |
| `JusticeServiceSparklineComparisonTests` (10) | **4 port** (`GetComparisonViewAsync_*`: delta correct, rows keep order and fields, the "delta is four" example, a row with no work in the other period) → `FairnessCompareMergeTests` (B1) + per-tab compare tests (B3 / B4); **6 delete** (sparkline) | B1 / B3 / B4, delete old B6 |
| `JusticeServiceUsersInMoleculeTests` (11) | 4 delete; 7 port → Shifts tab | B3, delete B6 |
| `JusticeWholePeriodSplitTests` (14) | 2 delete; 12 port → done/planned per tab + helper | B3 / B4 / B5, delete B6 |
| `AnalyticsActualSplitMarkupTests` (3) | new "9 = 6 + 3" render tests in B2 replace it; old file (scans `Analytics.cshtml`) deleted in B5 | B2 / B5 |
| `AnalyticsDefaultPeriodTests` (9) | 8 keep unchanged; `Csv_EndsWithDoneAndPlanned_AfterKey_…` (141-169, sets `Level`/`WorkType`, asserts old columns) rewritten for the Shifts CSV | B5 |
| `AnalyticsDrillRowMarkupTests` (5) | new drill-row render tests in B2 replace it; old file deleted in B5 | B2 / B5 |
| `AnalyticsExportGuardsTests` (16) | 10 `CsvText` cases (101-112) and 2 `ScopeOptions_…BlankDisplayName` (159-170) keep, with `BuildModel` edited mechanically; `Export_GuardsBoth…` (117) rewritten for the new CSV (formula-named desk → Name / Desk / Key cells guarded); `JusticeRow_OfADeskWithABlankDisplayName…` (146, 2 cases) and `UsersInMolecule_GroupTag…` (172) rewritten as desk-name tests of the Chores desk rows and the Shifts desk tag | B5 |
| `AnalyticsPeriodPresetsMarkupTests` (3) | rewrite (week / 2 weeks / month / custom) | B5 |
| `AnalyticsScopeOptionsNamesTests` (3) | 2 keep with a mechanical `BuildModel` edit (72-96 sets `Level`/`ScopeId`/`WorkType`; replace with `Tab`/`Mol`; the `CompanyOptions`/`MoleculeOptions`/`AreaOptions` assertions stay); `Csv_NameColumnIsTheDisplayedName_AndTheLastColumnIsTheEnglishKey` (125-143) rewritten for the Chores CSV desk rows (Name = displayed, last column `Key` = the English `Company.Name`) | B5 |
| `Css/JusticeLockedRowDimTests` (8) | new `JusticeTabsContrastTests` in B2 cover its intents; old file (reads `Analytics.cshtml` + `justice.css`) deleted in B5 | B2 / B5 |
| `AuditCsvSafeTests.TheJusticeExportUsesTheSameGuard` (4) | keep (needs `AnalyticsModel.CsvText`) | — |
| `tests/js/justice-drill-row.test.js` (10) | keep (the drill section of `justice.js` is unchanged) | — |
| `CalendarToolbarLinksKeepTogglesTests` (`catParam` cases, 141-158) | rewritten when `ChoreCategoryFilter`/`catParam` are removed | B6 |

Totals (Helper 1, the 168 direct cases), **revised for compare + basis:** keep 47 / mechanical rewrite 57 / substantive rewrite **34** (was 21: +5 basis, +4 basis-in-shares, +4 compare) / delete **30** (was 43). The 13 moved cases are ported intents: the old file is still deleted in B6, after the new test exists.

**Batch rule:**
- Every test that reads `Analytics.cshtml`, `justice.css` or `AnalyticsModel` properties is handled **in B5**, because B5 rewrites those files and the test project must compile and pass at every merge. The files are `JusticeLockedRowDimTests`, `AnalyticsActualSplitMarkupTests`, `AnalyticsDrillRowMarkupTests`, `AnalyticsPeriodPresetsMarkupTests`, `AnalyticsExportGuardsTests`, `AnalyticsScopeOptionsNamesTests` and `AnalyticsDefaultPeriodTests`.
- Old **service** tests (`Justice*Tests` under `UnitTests/Services`) keep compiling until B6, because the old service members stay until B6.
- The exception is `JusticeServiceChoreOnDutyEligibilityTests`. It constructs `HoleSelector`, which B5 changes, so it is rewritten in B5. Of all the tests, only it and the three host pages construct `HoleSelector` / `RankedCandidate` / `SimulatedAssignment` / `ImpactPreviewViewModel`.

**Missing tests to add** (Citation check):
- No `JobTypeService` test file exists, so the predicate extraction in B3 needs its own tests.
- No C# test exercises the host `OnGetJustice*` handlers; only e2e `p0_07` / `p0_09` do. The B5 host-handler tests are new work, not re-runs.

**e2e** (`tests/e2e/notes-excel`; none touch `/Admin/Analytics`):
- `test_p0_07_onduty_scope.py:98-99,426-476`:
  - focus items `kind=onduty`, `duty=Hakam`;
  - picks a candidate of **another desk in the area** with no `hardBlockReason` / `warnings`;
  - preview response, then `[data-justice-make-real][data-justice-user]` → expects 403 + toast.
- `test_p0_09_assign_scope.py:115-116,619-658`:
  - the focus list must contain the hole instance the test created (`data-justice-hole-shift-instance`);
  - picks an unblocked candidate; Make-it-real = 200.
- `test_qa02_gaps_l2.py:858-865`: the trigger opens the drawer (`width > 0 && !hidden`) and the close button works.
- `test_ch_chores.py:382,391` + `ch_kit.py:63`: `[data-justice-molecule-id]`.

### 2.6 Compare, basis and per-desk code today (what to reuse)

**A/B compare**
- `GetComparisonViewAsync(periodA, periodB, drillableChildIds)` (`JusticeService.cs:89-126`):
  - builds both views **sequentially** (95: "AppDbContext is NOT thread-safe");
  - delta per row id = Actual(A) − Actual(B) over the **union** of ids (99-113);
  - only period A's rows are returned, each with `DeltaVsCompare` (`JusticeViewModels.cs:105`); a row missing in B gets delta = its A total (110-112: `GetValueOrDefault(id, 0m)` over the union of ids; the fallback at 117 never fires).
- Page: bound `cmpFrom` / `cmpTo` → `CompareFrom` / `CompareTo` (`Analytics.cshtml.cs:85,90`); compare runs only when both are set and `to ≥ from` (213-228). There is **no length cap** on the compare range today.
- Tests: 4 `GetComparisonViewAsync_*` cases in `JusticeServiceSparklineComparisonTests.cs:379-556`.
- **Reuse:** the sequential double build, "delta = now − then", and "a row missing in the other period counts 0". **Change:** rows are matched by the new `DomId`, the table average is compared too, both exact numbers are shown (not only Δ), the range is capped at 92 days, and presets are added.

**Basis**
- `FairnessBasis { BySize = 0, EqualShare = 1 }` (`Models/JusticeEnums.cs:68`), bound as `basis` (`Analytics.cshtml.cs:66`); toggle markup `Analytics.cshtml:179-196`.
- `ComputeSharesAndBothBases` (`JusticeService.cs:1102-1158`): Equal share = Σ Actual ÷ row count (over **all** rows, including empty ones); By size = the row's as-built `Expected`.
- As-built `Expected` today (`ResolveExpectedForCompanyOrMolecule` → `ResolveSingleWorkTypeExpected`, 1020-1061):
  - **shifts:** `SumShiftCapacityPerCompanyAsync` (750-774) = Σ `StaffingRequired` of the instances **created on that desk** (`si.CompanyId`, the provenance column PD-1 says not to use);
  - **chores / on-call:** a `JusticeTarget` row, else the global per-user target × headcount × period length. The migration seeds global targets of 3 chores and 2 on-duties per user per month (`Migrations/20260503002411_AddJusticeTarget.cs:56-68`). Targets cannot be edited in the UI (the button is disabled, `Analytics.cshtml:73-78`).
  - Headcount = active, non-GroupUser users of the desk, **without** DoesShifts / DoesChores (369-375).
- Tests: `JusticeServiceFairnessBasisTests` (6 cases; fixture 3 desks with 2 / 4 / 6 people and 12 / 6 / 6 chores, 191-345) and the basis / share cases of `JusticeServiceSharesAndDrillTests`.

**Per-desk view**
- `BuildCompaniesInMoleculeAsync` (`JusticeService.cs:343-411`):
  - desks of the molecule minus HQ (352);
  - work attributed to the person's **home desk** (`CountActualPerCompanySplitAsync`, 360; the user → company map at 730-734);
  - done / planned split; `Key = c.Name` (405); localized `DeskLabel` (397);
  - `IsDrillable` from `ComputeDrillableChildIdsAsync` = accessible desks ∩ desks of the molecule (`Analytics.cshtml.cs:613-627`).
- **Carry over:** HQ exclusion, home-desk attribution, the done / planned split, the English `Key`, the localized name, the A5 rule. **Change:** eligible headcount (DoesShifts + job type), fair share by the new basis instead of capacity, test desks excluded, exact columns.

**Sparkline:** `GetSparklineSeriesAsync` (`JusticeService.cs:796`) is keyed to the old levels and work types; reusing it would mean a new per-tab version plus SVG and a11y work. It is **not** nearly free, so it stays out (optional extra X1).

## 3. Data model

**New entity** `Models/UserOnDutyPool.cs`. It is global like `OnDuty`: **not** `IBelongsToCompany` and no query filter.

```csharp
public enum OnCallPoolMode { Off = 0, On = 1 }

public class UserOnDutyPool
{
    public int Id { get; set; }
    public int UserId { get; set; }            // FK Users(Id) ON DELETE CASCADE
    public AppUser User { get; set; } = null!;
    public int TypeValue { get; set; }         // OnDutyType value (0 Hakam, 1 Lead) or OnDutyTypeConfig.TypeValue; NOT an FK (built-ins have no config row)
    public OnCallPoolMode Mode { get; set; }   // explicit switch
    public DateTime SetAt { get; set; }        // UTC, compared with OnDuty.CreatedAt (UTC)
    public int? SetByUserId { get; set; }      // FK Users(Id) ON DELETE SET NULL (audit only)
}
```

- **DbSet:** `UserOnDutyPools` in `Data/AppDbContext.cs` next to `OnDuties`.
- **Config:**
  - unique index `(UserId, TypeValue)`;
  - FK `UserId` cascade;
  - FK `SetByUserId` `DeleteBehavior.SetNull` (EF also creates its index).
- **Migration** `AddUserOnDutyPool`:
  - `dotnet ef migrations add AddUserOnDutyPool`; check the tool first with `dotnet ef --version`;
  - expected file `Migrations/2026MMDDhhmmss_AddUserOnDutyPool.cs` + Designer + snapshot change.
- **Why it is additive:** one `CreateTable` plus indexes. No existing column, index or row changes. With no rows, the pool is derived purely from assignment history, so the feature works on day one without a backfill.
- **Rollback:**
  - `Down()` drops the table;
  - in practice, revert the B4 merge commit. Code that reads the table is in the same merge;
  - the data only contains switches, and losing them returns everyone to "derived from history".
- **User delete:** add an explicit step next to 3j (`Users.cshtml.cs:2563-2567`): delete rows `UserId == id`; null `SetByUserId == id`. This is belt and braces over the FK.
- **Molecule transfer:** no change. Duty types are global, not molecule-scoped (compare `CompanyMoleculeTransferService.cs:139-149`).
- **Not touched:** `JusticeTarget` (table, DbSet, config). It is no longer read after B6.
- **Indexes for reads:**
  - on-call counts filter `OnDuties` by `UserId IN roster` and `CanceledAt IS NULL`; the existing indexes (`AppDbContext.cs:1033-1075, 2523-2528`, including the unique filtered `(UserId, Date, Type, CanceledAt)`) cover it;
  - the pool table is tiny (≤ people × types).

## 4. Service and view-model design

### 4.1 Files (namespace `ShiftManager.Services`, folder `Services/Justice/`)
- `FairnessModels.cs`: records and enums (4.2).
- `ShiftBuckets.cs`: pure bucketing (4.3).
- `FairnessMath.cs`: average, basis (`Expected`), flag, chip text, summary (4.4).
- `FairnessFormat.cs`: the exact-number display strings (4.4 "Exact-number formats").
- `FairnessPeriods.cs`: period resolution, cap, prev / next, `ResolveCompare` (4.5).
- `FairnessTokens.cs`: the URL tokens ↔ enums map (`period=week|2weeks|month|custom`, `cmp=prev|month|custom`, `basis=bysize|equalshare`, `rows=people|desks`, `tab=shifts|chores|oncall`); case-insensitive; an unknown value → the default (§5.1). The enum names are never parsed directly, because `2weeks` / `prev` / `month` are not enum names.
- `FairnessCompareMerge.cs`: the pure compare merge (4.2).
- `IFairnessBuilder.cs`: the internal builder interface (below).
- `JusticeAvatar.cs`: the shared `ThumbUrl` static (4.7 Shifts step 6).
- `JusticeScopeRules.cs` (`internal static`): the desks counted in a molecule or area.
  - Exclude `IsHeadquarters`, as today (`JusticeService.cs:1572,1578` comments, Issue 12).
  - Exclude the four seeded test desks by exact slug: `c.Slug == null || !TestDeskSlugs.Contains(c.Slug)`, where `TestDeskSlugs` holds the four `TestDataSeed.TestCompanies.*Slug` constants. This fixes the playtest finding and is harmless in production, where those slugs never exist.
  - Signatures (all return `IQueryable<Company>`, so callers compose them in SQL):
    - `CountedDesks(IQueryable<Company> companies)` — the two exclusions above;
    - `DesksOfMolecule(IQueryable<Company> companies, int moleculeId)`;
    - `DesksOfMolecules(IQueryable<Company> companies, IReadOnlyCollection<int> moleculeIds)`;
    - `DesksOfArea(IQueryable<Company> companies, IQueryable<Molecule> molecules, int areaId)`.
  - B1 tests (`JusticeScopeRulesTests`, real SQLite): HQ out, each test slug out, a null slug in, another molecule / area out.
- `ShiftsFairnessBuilder.cs`, `ChoresFairnessBuilder.cs`, `OnCallFairnessBuilder.cs`:
  - `internal sealed` classes taking `(AppDbContext db, TimeProvider time, ICompanyLocalizationService? names, ITenantResolver? tenantResolver)`;
  - each implements one internal interface, **created in B1 together with the three stub files** (stubs return `FairnessView.Empty(q)` and an empty list), so B3 and B4 only fill method bodies:

    ```csharp
    internal interface IFairnessBuilder
    {
        Task<FairnessView> BuildAsync(FairnessQuery q, FairnessAccess access, CancellationToken ct);
        Task<IReadOnlyList<FocusItem>> FocusAsync(FairnessQuery q, int? hostMoleculeId, CancellationToken ct);
    }
    ```
  - `JusticeService` news them up in its constructor, so there are **no DI / `Program.cs` changes and no constructor signature change**. `GetFairnessViewAsync` / `GetWhereToFocusAsync` switch on `q.Tab` and call the matching builder.
  - **No localizer in the service or builders.** Everything user-visible leaves the service as data (`FairnessName`, numbers, dates), and the partials localize it. This keeps page-model tests that use `Mock.Of<IStringLocalizer>` working (§0).
- `Services/OnCallPool.cs`: static pool rules (4.6), shared by the on-call builder and the Users page.

### 4.2 Query and view-model

```csharp
public enum FairnessTab { Shifts = 0, Chores = 1, OnCall = 2 }
public enum FairnessPeriodKind { Week, TwoWeeks, Month, Custom }      // PeriodKind name is taken (JusticeTarget)
public enum FairnessUnit { Shifts, Minutes, Days }                    // Minutes rendered as hours
public enum ShiftBucket { Morning, Afternoon, Middle, Night, Other }   // = column order of R4
public enum FlagDirection { None, Over, Under }
public enum FairnessRowKind { Person, JobType, Molecule, Desk }
public enum FairnessSummaryKind { NoPeople, NoWork, TooFew, OneGroup, Even, Outliers }   // checked in this order (§4.4, §7.5)
public enum FairnessCompareKind { Previous, MonthEarlier, Custom }   // R11, §4.5
public enum FairnessRowsMode { People, Desks }                       // R10, Shifts tab only
// Reused, not new: Models/JusticeEnums.cs:68  public enum FairnessBasis { BySize = 0, EqualShare = 1 }  (R9)

public sealed record FairnessPeriod(FairnessPeriodKind Kind, DateOnly From, DateOnly To, bool WasCapped);
public sealed record FairnessCompare(FairnessCompareKind Kind, DateOnly From, DateOnly To, bool WasCapped);
public sealed record ChoresPath(int? JobType /* null = area level; 0 = "No job type"; else JobType.Id */,
                                int? MoleculeId, int? CompanyId);
public sealed record FairnessQuery(FairnessTab Tab, FairnessPeriod Period,
    int? MoleculeId, int? JobTypeId,          // Shifts: scope + RESOLVED job type (§4.7 Shifts step 0)
    int? AreaId, ChoresPath? Chores,          // Chores / On-call scope
    int? PreferredMoleculeId = null,          // Chores drawer start (fmol), §4.7 Chores step 0
    int? ViewerJobTypeId = null,              // the viewer's own AppUser.JobTypeId, for defaults
    FairnessBasis Basis = FairnessBasis.BySize,       // R9: used by group tables only
    FairnessRowsMode Rows = FairnessRowsMode.People,  // R10: Shifts only
    int? DeskId = null,                       // R10: Shifts People mode filtered to one desk (a Desks-mode drill)
    FairnessCompare? Compare = null);         // R11: null = no comparison
public sealed record FairnessAccess(IReadOnlySet<int> DrillableMoleculeIds, IReadOnlySet<int> DrillableCompanyIds,
    bool AllPeopleVisible)   // On-call: the area is one the On-call calendar shows this viewer (§6.2)
{ public static readonly FairnessAccess None = new(new HashSet<int>(), new HashSet<int>(), false); }

public sealed record FairnessName(string? ResourceKey, string? Text, string? TextHe); // localized by the partial:
    // ResourceKey wins; else TextHe under a Hebrew UI culture when not empty; else Text.
public sealed record FairnessView(FairnessQuery Query, FairnessName ScopeName,
    IReadOnlyList<FairnessTable> Tables,           // Shifts 1 · Chores 1 (the current level) · On-call 1 per duty type
    IReadOnlyList<FairnessCrumb> Breadcrumb,       // Chores only (includes auto-skipped levels, §4.7)
    IReadOnlyList<FairnessOption> JobTypeOptions,  // Shifts only; empty on Tech
    bool IsTech)
{ public static FairnessView Empty(FairnessQuery q) => new(q, new FairnessName(null, "", null), [], [], [], false); }
// Where-to-focus item: the hole plus what the partial needs to localize its label.
public sealed record FocusItem(UnfilledHole Hole, FairnessName What, int? MoleculeId);
public sealed record FairnessTable(string Id, FairnessName Title, FairnessUnit Unit, FairnessRowKind RowKind,
    IReadOnlyList<ShiftBucket> BreakdownColumns,   // Shifts (both modes): all five; else empty
    IReadOnlyList<FairnessRow> Rows,               // counted (eligible) rows; group rows with People = 0 are greyed here too
    IReadOnlyList<FairnessRow> NotCounted,         // greyed people: non-chore-doers (people level) / explicit-Off (on-call)
    int NotCountedPeople,                          // group levels: count only, shown as a caption
    bool NotCountedCollapsed,                      // on-call true; chores false
    decimal LevelTotal,                            // Σ Total of the counted rows (raw base unit)
    int CountedPeople,                             // Σ eligible people (person tables: number of counted people)
    int GroupsWithPeople,                          // group tables: rows with People > 0; person tables: = CountedPeople
    decimal Average,                               // per-person average = LevelTotal ÷ CountedPeople (0 when none)
    decimal? EqualShare,                           // group tables: LevelTotal ÷ GroupsWithPeople; null on person tables
    bool BasisApplies,                             // true only on group tables (R9)
    FairnessBasis Basis,                           // the basis the Expected values use (BySize on person tables)
    bool FlagsEnabled, decimal ScaleMax, FairnessSummary Summary,
    FairnessTableThen? Then);                      // compare mode only (R11)
public sealed record FairnessTableThen(FairnessCompare Period, decimal LevelTotal, decimal Average, decimal? EqualShare);
public sealed record FairnessRow(string DomId /* "p{userId}" | "j{jobTypeId or 0}" | "m{id}" | "d{id}" */,
    string? ExportKey /* Company.Name / Molecule.Name (the English name, as JusticeViewModels.cs:117-121 today); null on person and job-type rows */,
    int Id, FairnessRowKind Kind, string Name, FairnessName? Tag,
    decimal Done, decimal Planned,                 // RAW base unit; a group row holds its WHOLE total (not per person)
    int People,                                    // person rows 1; group rows = the group's eligible people
    int? ItemCount,                                // Chores only: number of chores (exact count next to the hours)
    decimal Expected,                              // person rows: the table Average; group rows: the fair share under the basis (raw)
    decimal Difference,                            // Total − Expected (raw)
    decimal? DifferencePercent,                    // Difference ÷ Expected × 100; null when Expected = 0
    FlagDirection Flag,
    IReadOnlyList<FairnessCell> Breakdown, IReadOnlyList<FairnessDetail> Details,
    bool IsDrillable, bool IsLocked, string? AvatarUrl,
    FairnessRowThen? Then)                         // compare mode only
{
    public decimal Total => Done + Planned;
    public decimal PerPerson => People > 0 ? Total / People : 0m;
}
public sealed record FairnessRowThen(decimal Total, decimal Expected, decimal Change /* now Total − then Total */,
    IReadOnlyList<FairnessCell> Breakdown);
public sealed record FairnessCell(ShiftBucket Bucket, int Done, int Planned, decimal Expected, decimal Difference, FlagDirection Flag)
{ public int Total => Done + Planned; }
public sealed record FairnessDetail(ShiftBucket Bucket, string Name, int Done, int Planned);
public sealed record FairnessCrumb(FairnessRowKind Level, int? Id, FairnessName Name, bool AutoSkipped);
public sealed record FairnessOption(int Id, string Name);
public sealed record FairnessSummary(FairnessSummaryKind Kind, IReadOnlyList<FairnessMention> Over,
    IReadOnlyList<FairnessMention> Under, int MoreOver, int MoreUnder);
public sealed record FairnessMention(string Name, decimal Difference);
```

- The service never builds URLs. The page or partial builds them (`JusticeTabsViewModel` + `JusticeUrls`, §5.1). So `BuildFullViewUrl` (`JusticeService.cs:1547`) leaves the service.
- **Locked group rows inside a person table (On-call only, §4.7):**
  - `Kind = Molecule`, `IsLocked = true`, `People = n`;
  - `Done` / `Planned` are the molecule's raw totals; `PerPerson` is shown next to them; no `Details`;
  - `Expected = n × Average` (always by size: they sit in a person table, so no basis toggle), flaggable only under the group-row rule (§4.4).
- **Group rows hold raw totals.** `PerPerson`, `Expected`, `Difference` and `%` are all derived from the raw figures, so the page, the drawer and the CSV print the same numbers.
- `FairnessQuery.Period` is echoed by the partial on the fragment root as `data-fair-from` / `data-fair-to` (and `data-fair-jt` on the Shifts tab). The drawer helper sends the **same** period and job type (§5.2), so the ranking never drifts from the table.
- **`IJusticeService` additions (B1):**
  - `Task<FairnessView> GetFairnessViewAsync(FairnessQuery q, FairnessAccess access, CancellationToken ct = default);`
  - `Task<IReadOnlyList<FocusItem>> GetWhereToFocusAsync(FairnessQuery q, int? hostMoleculeId, CancellationToken ct = default);`
  - Both dispatch on `q.Tab` to the builders.
- **Compare lives in the façade, not in the builders (R11):**

  ```csharp
  var now = await builder.BuildAsync(q with { Compare = null }, access, ct);
  if (q.Compare is null) return now;
  // Sequential on purpose: AppDbContext is not thread-safe (the old A/B build ran sequentially for the same reason).
  var then = await builder.BuildAsync(q with { Period = new FairnessPeriod(FairnessPeriodKind.Custom, q.Compare.From, q.Compare.To, false), Compare = null }, access, ct);
  return FairnessCompareMerge.Merge(now, then, q.Compare);   // pure, B1
  ```
  - `Merge` matches tables by `Id` and rows by `DomId` (in `Rows` and `NotCounted`). Each `now` row gets `Then = (then.Total, then.Expected, now.Total − then.Total, then.Breakdown)`; a row missing in `then` gets `Then = (0, 0, now.Total, zero cells)`; a row only in `then` is dropped (today's rule, `JusticeService.cs:110-112`). Each table gets `Then = (compare, then.LevelTotal, then.Average, then.EqualShare)`.
  - **Rows line up by construction:** every eligibility input is today's state (DoesShifts, DoesChores, job type, home desk, pool state), not period-dependent, so both builds produce the same people and groups. A B1 test pins `Merge`; B3 / B4 tests pin "same `DomId`s in both builds" per tab.
  - Flags, chips and sentences use the **now** period only; the compare figures are information.
  - The builders stay compare-agnostic, so B3 and B4 get compare for free.
- **`FairnessAccess.Unrestricted`** (`AllPeopleVisible = true`, used **only inside the service** by the helper re-base, §4.9, never rendered): the helper needs every group member's total to compute an average. Add it next to `None`.
- **`FairnessRow.DomId`** builds the detail-row id (`fair-detail-{tableId}-{DomId}`), so it is unique per table. **`ExportKey`** is only the CSV's last column (§9.2). The word "slug" in older notes means this English name, not `Company.Slug`.
- **Chores unit:** always weighted minutes (`Chore.WeightMinutes`), shown as hours. There is no count basis any more.

### 4.3 Shift bucketing (pure, `ShiftBuckets.Bucket(TimeOnly start, TimeOnly end)`)
Minutes run on a 48-hour line.

Windows: Night [0, 480], Morning [480, 960], Afternoon [960, 1440], plus their +1440 copies for overlap. Middle zone [720, 1260].

1. `S = start.Hour*60 + start.Minute`; `E = end.Hour*60 + end.Minute`. Seconds are ignored; stored values are "HH:mm".
2. If `E >= 1439`, then `E = 1440`. This treats 23:59 as 24:00.
3. If `E <= S`, then `E += 1440`. This covers wrap, and End 00:00 = 24:00.
4. `D = E − S`. If `D >= 1440`, return **Other** (all-day: 00:00-00:00, 00:00-23:59, 08:00-08:00).
5. If `[S, E]` lies inside Night, Morning or Afternoon on day 0, return that window. (`S < 1440` always, so a +1440 copy can never contain the whole shift.)
6. If `S >= 720 && E <= 1260`, return **Middle**.
7. Otherwise compute the overlap with Night (`[0,480] ∪ [1440,1920]`), Morning (`[480,960] ∪ [1920,2400]`) and Afternoon (`[960,1440] ∪ [2400,2880]`). The unique maximum wins. A tie for the maximum returns **Other**.

Unit-test table (`ShiftBucketsTests`, `[Theory]`). Every row was traced by hand through the rules above.

| Start–End | Bucket | Why |
|---|---|---|
| 08:00–16:00 | Morning | fits |
| 16:00–00:00 | Afternoon | E=1440, fits |
| 00:00–08:00 | Night | fits |
| 22:00–06:00 | Night | 120 vs 360 |
| 06:00–14:00 | Morning | 120 vs 360 |
| 12:00–16:00 | Morning | fits (before the Middle rule) |
| 16:00–20:00 | Afternoon | fits |
| 12:00–20:00 | Middle | inside 12–21 |
| 13:00–21:00 | Middle | |
| 12:00–21:00 | Middle | edges inclusive |
| 12:30–20:30 | Middle | |
| 11:00–19:00 | Morning | 300 vs 180 |
| 14:00–22:00 | Afternoon | 120 vs 360 |
| 10:00–18:00 | Morning | 360 vs 120 |
| 15:00–23:00 | Afternoon | 60 vs 420 |
| 12:00–00:00 | Afternoon | 240 vs 480 |
| 04:00–12:00 | Other | tie 240 / 240 |
| 20:00–04:00 | Other | tie 240 / 240 |
| 23:30–00:30 | Other | tie 30 / 30 |
| 08:00–20:00 | Morning | 480 vs 240 |
| 20:00–08:00 | Night | 240 vs 480 |
| 07:00–19:00 | Morning | 60 / 480 / 180 |
| 19:00–07:00 | Night | 300 vs 420 |
| 00:00–00:00 | Other | D = 1440 |
| 00:00–23:59 | Other | E → 1440, D = 1440 |
| 08:00–08:00 | Other | D = 1440 |
| 23:00–23:59 | Afternoon | E → 1440, fits |
| 16:00–23:59 | Afternoon | fits |
| 21:00–23:00 | Afternoon | fits |

- Plus property facts:
  - every pair on a 30-minute grid returns a defined bucket without throwing;
  - `Bucket(s, e)` depends only on `(s, e)`.
- HOME / HOME_AM / HOME_PM / OFFLINE never reach the bucketer; they are filtered out before counting.

### 4.4 Average, basis, flags, numbers, sentences (`FairnessMath` + `FairnessFormat`, pure)
- **Average:** `Average(sum, people) = people > 0 ? sum / people : 0`. Decimal maths is done in memory, because SQLite cannot `SUM` decimals.
- **Basis (R9) — `Expected(FairnessBasis basis, decimal levelTotal, int levelPeople, int groupsWithPeople, int groupPeople)`:**
  - `groupPeople == 0` → 0 (the greyed "no one here does …" row; it is in no average and no headcount);
  - **BySize:** `levelPeople > 0 ? levelTotal × groupPeople ÷ levelPeople : 0`;
  - **EqualShare:** `groupsWithPeople > 0 ? levelTotal ÷ groupsWithPeople : 0`. Groups with no eligible people are left out of the division (today's equal share divides by **all** rows, `JusticeService.cs:1106-1108`; an empty desk is not expected to carry anything);
  - person rows: `Expected = Average`, whatever the basis.
  - **Plain meaning:** By size asks "does this desk carry its share for its number of eligible people?" — the same as comparing its per-person figure with the level's per-person average, and the same % either way. Equal share asks "does this desk carry as much as every other desk?", whatever its size.
  - **Worked example** (the `JusticeServiceFairnessBasisTests` fixture, chores, one job type, one molecule): desks A / B / C with 2 / 4 / 6 chore-doers and 96.0h / 48.0h / 48.0h. Level total 192.0h, 12 people, average 16.0h per person, 3 groups, equal share 64.0h.

    | Desk | People | Hours | Per person | By size: fair share · difference · % | Equal share: fair share · difference · % |
    |---|---|---|---|---|---|
    | A | 2 | 96.0 | 48.0 | 32.0 · +64.0 · +200% (no tag: 2 < 4 people) | 64.0 · +32.0 · +50% (no tag: 2 < 4) |
    | B | 4 | 48.0 | 12.0 | 64.0 · −16.0 · −25% ▼ | 64.0 · −16.0 · −25% ▼ |
    | C | 6 | 48.0 | 8.0 | 96.0 · −48.0 · −50% ▼ | 64.0 · −16.0 · −25% ▼ |
- **Why the old "by size" is retired** (`ResolveExpectedForCompanyOrMolecule`, `SumShiftCapacityPerCompanyAsync`, `JusticeTarget`, §2.6). Recommendation: **retire it; keep the targets table dormant; delete no data.**
  - For shifts it measured a desk against the slots of the instances **created on that desk** (`si.CompanyId`, the provenance column PD-1 forbids). A desk that creates more instances is "expected" to work more, which is circular and ignores who is eligible.
  - For chores and on-call it used a fixed quota (3 chores, 2 duties per person per month, seeded once, no edit screen). That answers "did they meet a quota?", not "is the work spread fairly?".
  - Headcount weighting answers the owner's question directly: a desk with 7 eligible people should carry 7/27 of the work that a 7 + 20 molecule did.
  - **Consequence:** the old desk figures change (shift desks: share of the molecule's real work instead of their own slot count; chore / on-call groups: compared with each other instead of against a quota). A group-wide shortfall (everyone did too little) is no longer visible, because nothing is measured against a quota any more. If that is wanted later, the `JusticeTargets` rows are still there.
- **`MinUnits(unit)`:** Shifts 2, Days 2, Minutes 60.
- **`Flag(total, expected, unit, enabled)`** (raw values, unrounded):
  - `None` when `!enabled || expected <= 0`;
  - otherwise `d = total − expected`;
  - `Over` / `Under` when `|d| >= 0.25m × expected && |d| >= MinUnits(unit)`.
  - For a group row the floor applies to the **raw** gap ("at least 2 shifts more or less than its fair share"); the 25% test gives the same answer whether you look at raw totals or per-person figures.
- **`Percent(total, expected)`** = `expected > 0 ? (total − expected) ÷ expected × 100 : null`.
- **`FlagsEnabled`:**
  - Person tables: `CountedPeople >= 4`.
  - Group tables (Shifts Desks mode, Chores group levels): `CountedPeople >= 4` and `GroupsWithPeople >= 2`.
  - **A group row is tagged only when its own `People >= 4`** (D3, now every group row: desks, molecules, job types, On-call 🔒 rows). This matters **more** under By size, not less: in a 2-person desk one person's extra week swings the per-person figure by half. The exact numbers and the % are still shown for small groups; only the ▲/▼ tag is withheld. Under Equal share a small desk would almost always look "under", so the same rule stays.
  - Breakdown cells inherit their table's flag rule, **including** the group-row rule: a cell of a group row with `People < 4` is never flagged. A person cell's expected = `Σ cell ÷ CountedPeople`; a group cell's expected = `Expected(basis, Σ cell over the level, levelPeople, groupsWithPeople, groupPeople)`.
  - **A cell renders only its count** plus, when flagged, a tint, the glyph and the hidden text (§5.3). Its `Expected` / `Difference` live in `FairnessCell` for the flag and for tests; its % is never rendered (the G3 cell percentages in §7.4 are test-side checks of the flag rule).
- **`ChipText(decimal d, FairnessUnit unit)`** — called by the partial / host handler, so it runs under the request's UI culture:
  - sign: `"+"` when `d > 0`, `"−"` (U+2212) when `d < 0`, prefixed in every unit;
  - shifts and days: `Math.Round(Math.Abs(d), 0, MidpointRounding.AwayFromZero)` → `"+4"` / `"−3"`;
  - minutes: `DurationFormat.FormatHours((int)Math.Round(Math.Abs(d), MidpointRounding.AwayFromZero))` → `"+1.5h"` / `"−1.5ש׳"`. `FormatHours(int)` (`Services/DurationFormat.cs:33-39`) picks h / ש׳ from `CultureInfo.CurrentUICulture` itself, so no culture parameter is added;
  - the glyph (▲ / ▼) is added by the partial. The chip is short on purpose; the exact figures are in the columns.
  - Tests set `CultureInfo.CurrentUICulture` explicitly (en-US and he-IL) and restore it.
- **Exact-number formats (`FairnessFormat`, R12; invariant digits, `dir="ltr"` in markup):**

  | What | Shifts / Days | Chores (minutes stored) |
  |---|---|---|
  | Total, Done, Planned, Then | whole number: `9`, `6`, `3` | hours, 1 decimal: `12.5` |
  | Total cell | `9 = 6 + 3` | `12.5 = 8.0 + 4.5` |
  | Average, Per person, Fair share | 1 decimal: `6.3` | 1 decimal: `4.2` |
  | Difference, Change | signed, 1 decimal: `+2.7`, `−3.0` (U+2212); Change of whole numbers `+3` | signed, 1 decimal: `+1.5` |
  | % | signed whole number, away from zero: `+43%`; `—` when `DifferencePercent` is null | same |
  | Breakdown cell | whole number `3` | — |
  | Chores count | — | whole number `4` |
  - Every one-decimal value is `Math.Round(v, 1, MidpointRounding.AwayFromZero).ToString("0.0", InvariantCulture)`; % is `Math.Round(p, 0, AwayFromZero)` (so +12.5% → `+13%`, −12.5% → `−13%`). Rounding happens **only** for display: flags and sorting use the unrounded value.
  - **The sign is decided after rounding:** a value that rounds to zero prints without a sign (`0.0`, `0%`, `0`), never `−0.0` / `-0.0` / `+0%`. The CSV follows the same rule.
  - **Each figure is rounded on its own** (total, done, planned): the total is never recomputed from the rounded parts, so a chores total can differ from the sum of its printed parts by 0.1 (40 min = 20 + 20 → `0.7 = 0.3 + 0.3`). This is pinned, not a bug: the total is the compared figure, so it stays exact.
  - Hours = minutes ÷ 60, then the rule above; the unit is in the column header ("Hours" / "שעות") and in the drawer line ("h" / "ש׳").
  - The CSV writes the same values with `.` decimals and no sign glyphs other than `-` (§9.2).
  - **`ValueText(v, unit)`** (used in sentences) = the "Average" format above plus the unit for hours. Sentences therefore read "Above the average (8.0h): Dana (+8h)." — the chip keeps `FormatHours`' short form ("+8h", "+1.5h") on purpose; both are pinned (§7.7 B1).
- **`Summarize(rows, countedPeople, groupsWithPeople, levelTotal, isGroupTable)`:**
  - `NoPeople` when `countedPeople == 0`;
  - `NoWork` when `levelTotal == 0` ("Nothing was done or planned in this period.");
  - `TooFew` when `countedPeople < 4`;
  - `OneGroup` when `isGroupTable && groupsWithPeople < 2` ("Only one group here, so there is nothing to compare it with.");
  - `Even` when nobody is flagged;
  - otherwise `Outliers`: Over ordered by `d` descending, Under ascending, up to 3 names each, plus `More*` counts.
- **Sentence rendering (partial), placeholders fixed:**
  - `Justice_Summary_TooFew` `{0}` = the counted people number → "Too few people to compare (3).";
  - `Justice_Summary_Even` `{0}` = `ValueText(Average)` → "Everyone is close to the average (6.2).";
  - `Justice_Summary_Over` / `_Under` `{0}` = `ValueText(Average)`, `{1}` = the mention list → "Above the average (6.2): Dana (+4), Avi (+3), and 2 more." / "Below the average (6.2): Noa (−3).";
  - mention = `<bdi>{encoded Name}</bdi> (<span dir="ltr">{encoded ChipText}</span>)`, joined by ", "; when `More* > 0`, append ", " + `Justice_Summary_AndMore` ("and {0} more").
  - **Encoding:** the partial HTML-encodes the localized template, every name and every chip **before** it assembles the sentence; only its own `<bdi>` / `<span dir="ltr">` wrappers are raw. No `Html.Raw` ever receives a name (a name is user-entered data).
  - **Bidi:** every number in a sentence, a compact line or a caption sits in its own `dir="ltr"` element, so "+4", "−3" and "9 = 6 + 3" keep their order inside Hebrew text.
  - `Outliers` with both lists renders two sentences, Over first.
  - On group tables the sentences say "fair share" instead of "average", because each group has its own fair share under By size: `Justice_Summary_Even_Group` (no placeholder), `Justice_Summary_Over_Group` / `_Under_Group` (`{0}` = the mention list; each mention's chip is the group's raw difference from its own fair share). `TooFew` / `NoPeople` are shared.
- **`ScaleMax`** = max over all rows (including NotCounted) of max(Total, Expected), and 1. Bar widths are `value / ScaleMax`; the tick sits at the row's own `Expected` (the same place on every person row; per row on group rows under By size).

### 4.5 Periods (`FairnessPeriods.Resolve(kind?, from?, to?, today)`)
- `today` comes from `TimeProvider.GetLocalNow()` (PD-7).
- **No kind and no dates** → Month of today. This is the PT-14 default.
- **Week:** start = `from` (the drawer passes the calendar's StartDate as-is) or the Sunday on/before today; end = start + 6.
- **TwoWeeks:** same start rule; end = start + 13.
- **Month:** start = `from` ?? the 1st of today's month; end = start + `DaysInMonth(start.Year, start.Month)` − 1.
  - This is **exactly** the calendar's own month view (`Shifts.cshtml.cs:498`, `Chores.cshtml.cs:277`, `OnCall.cshtml.cs:239`), so a drawer opened on a month view that starts mid-month shows the same days. Started on the 1st (the full-page default), it is the calendar month.
- **Custom:**
  - `from..to`;
  - if `to` is missing → Month from `from`; if `from` is missing → Month of today;
  - if `to < from`, then `to = from`;
  - if length > **92 days**, then `to = from + 91` and `WasCapped = true`.
  - Why 92: it is the longest three-calendar-month span (Oct–Dec).
- **Kind absent:** `from` + `to` → Custom; only `from` → Month from `from`. Old `/Admin/Analytics?from=…&to=…` links keep working; unknown old params (`scope`, `level`, `basis` …) are ignored.
- **`to` with Week / TwoWeeks / Month is ignored** (the kind decides the end).
- **Prev / next:** Week ±7 days, TwoWeeks ±14, Month `start.AddMonths(±1)` (end recomputed), Custom ± its length. The kind is kept. If the new range would leave `DateOnly`'s range (`from=0001-01-01` + Previous, `9999-12-31` + Next), `Prev()` / `Next()` return null and the arrow is not rendered; nothing throws. Likewise `Resolve` clamps a `to` beyond `DateOnly.MaxValue`.
- **Calendar view → drawer period** (§5.2):

| Calendar `ViewMode` | Calendar range | Drawer query | Same days? |
|---|---|---|---|
| `week` | StartDate..+6 | `period=week&from=StartDate` | yes |
| `2weeks` | StartDate..+13 | `period=2weeks&from=StartDate` | yes |
| `month` | StartDate..+DaysInMonth−1 | `period=month&from=StartDate` | yes |
| `next7` | today..+6 | `period=week&from=StartDate` | yes (shown as Week) |

**Compare period (R11) — `FairnessPeriods.ResolveCompare(cmp?, cmpFrom?, cmpTo?, FairnessPeriod now)`:**

| `cmp` | Compare range | Example (now = Dec 14–20, Week) |
|---|---|---|
| absent, no `cmpFrom`/`cmpTo` | none | — |
| `prev` | what **this page's** Previous arrow (`JusticeUrls.Prev()`, the prev rule above; same kind and length) shows — not the calendar's own arrow, whose Month step is `Start.AddDays(−DaysInMonth(Start))` (`Shifts.cshtml.cs` ~505) | Dec 7–13 |
| `month` | `now.From.AddMonths(−1)` .. `now.To.AddMonths(−1)` (`DateOnly.AddMonths` clamps the day: Mar 31 → Feb 28/29) | Nov 14–20 |
| `custom` + `cmpFrom` + `cmpTo` | Custom rules (`to < from` → `to = from`; > 92 days → capped, `WasCapped`) | as given |
| `custom` with a date missing | none | — |
| absent, `cmpFrom` + `cmpTo` set | `custom` (old `/Admin/Analytics?cmpFrom=…&cmpTo=…` links keep working) | as given |

- When `prev` and `month` give the **same computed range**, the control lists only "Previous period". The check compares the two ranges, not the kind: a Month starting on day 1–28 gives equal ranges, but a Month from 2027-01-31 gives prev = 2026-12-31..2027-01-30 and month earlier = 2026-12-31..2027-02-02, so both are offered.
- When the two periods differ in length, the caption says so (`Justice_Compare_LengthNote`, "31 vs 28 days"). Totals are **not** scaled: they are exact counts.
- The compare period may overlap the current one or lie in the future; the same done / planned rule (today) applies to it.
- The compare dates only shape numbers, never access (§6.2).

### 4.6 On-call pool rule (`Services/OnCallPool.cs`, static)

```csharp
public sealed record PoolState(bool InPool, bool ExplicitOff, OnCallPoolMode? Mode, DateTime? SetAt, DateTime? LastAssignedAt);

public static Task<Dictionary<(int UserId, int TypeValue), PoolState>> GetStatesAsync(
    AppDbContext db, IReadOnlyCollection<int> userIds, IReadOnlyCollection<int> typeValues, CancellationToken ct);
public static Task<IReadOnlyList<DutyTypeRef>> KnownTypesAsync(AppDbContext db, CancellationToken ct);

public sealed record DutyTypeRef(int TypeValue, FairnessName Name, bool OfficerOnly);
// Built-ins:  (0, FairnessName("Hakam", null, null), false), (1, FairnessName("Lead", null, null), true)
// Custom:     every OnDutyTypeConfig with IsActive (Models/OnDutyTypeConfig.cs:25,30,35,52,58):
//             (TypeValue, FairnessName(null, NameEn, NameHe), RequiresOfficerRank). Ordered by TypeValue.
// Officer test: reuse MilitaryRankExtensions.IsOfficer(u.Rank) (Models/Support/MilitaryRankExtensions.cs:5, rank >= 9);
//               do not add a second copy.
```

- `OnDuty.Type` is an enum (`Models/Support/Enums.cs:103`). In every projection and `GroupBy`, cast it: `(int)d.Type`. The real-SQLite test pins this.

- **`LastAssignedAt(u, t)`** = `MAX(OnDuty.CreatedAt)` over rows with `UserId = u`, `Type = t`, `CanceledAt IS NULL`, **any date**, future rows included. Drafts never appear here (separate tables).
- **Derived state:**
  - explicit **On** → in the pool;
  - explicit **Off** → in the pool only when `LastAssignedAt > SetAt`;
  - no row → in the pool when `LastAssignedAt != null`.
- **Query:**
  - one `GroupBy(UserId, Type).Select(Max(CreatedAt))` over `OnDuties` filtered by `userIds` (no query filter on `OnDuty`; add the `SECURITY-AUDITED` note "bounded by an authorized roster");
  - plus one read of `UserOnDutyPools` for the same ids.
  - **Prove with a real-SQLite test** that `Max(DateTime)` translates and compares correctly. Memory warns that `UseInMemoryDatabase` hides translation bugs. If it does not translate, select `(UserId, Type, CreatedAt)` and reduce in memory.
- **Known limitation (documented):** an imported duty keeps its original `CreatedAt` (`ImportService.cs:1004`), so it does not override a newer Off.
- **Writes (Users page, §6.4):**
  - `SetAsync(db, userId, IReadOnlyDictionary<int,bool> desired, int actorId, DateTime nowUtc)` writes an explicit row **only** where desired ≠ current derived state;
  - it upserts on `(UserId, TypeValue)`;
  - it returns the changed types for the audit text.

### 4.7 Per-tab computation

All three builders return an **empty view, never throw**, when the scope row (molecule / area) does not exist or has no people. Page-model tests run against near-empty databases.

**Shifts (`ShiftsFairnessBuilder`)**

Scope = molecule `MoleculeId` + `JobTypeId`.

0. **Job type resolution — done by the page model before the query is built, the same order as the calendar (`Shifts.cshtml.cs:250, 272-285`):**
   - Tech molecule → `null`;
   - else the requested `jt` if it is in `JobTypesOfMolecule(M)`;
   - else the viewer's own `JobTypeId` if it is in that list;
   - else the first of that list;
   - else `null` (a non-Tech molecule with no job types).
   - `null` then means exactly what it means on the calendar: the pool is **every** job type (`UsersForCalendar`, `ShiftCalendarQueries.cs:116-118`), and only shift types of **no** job type count (`ShiftTypesForCalendar` / `AssignmentsForCalendar`, 35-37 / 137-140). The builder does not reinterpret it.
1. Load the molecule with `IgnoreQueryFilters` and an audit comment: `AreaId` and `Type`. On Tech, force `JobTypeId = null` (defensive; step 0 already did).
2. Desks = `JusticeScopeRules.DesksOfMolecule` (non-HQ, non-seeded-test).
3. Pool = `ShiftCalendarQueries.UsersForCalendar(db.Users.IgnoreQueryFilters(), db.Companies, mol, jt)`, then `.Where(u => u.DoesShifts && desks.Contains(u.CompanyId))`.
4. Assignment rows:
   - `AssignmentsForCalendar(PersonShiftQueries.AssignmentsOfUsers(db, poolIds), mol, jt)` where `WorkDate ∈ [From, To]`;
   - exempt keys out;
   - select `(UserId, ShiftTypeId, WorkDate)`;
   - aggregate in memory, with done = `WorkDate <= today`.
   - **Nothing filters by `ShiftInstance.CompanyId`** (PD-1). That also fixes `JusticeService.cs:652`.
5. Load the distinct shift types (`Start`, `End`, names) and compute `ShiftBuckets.Bucket` once per type. Names come from `ShiftTypeNames.ResolveAsync` when both optional services exist (as at `JusticeService.cs:1333`), else `ShiftType.Name`.
6. Build each row:
   - Done / Planned / Total;
   - five `FairnessCell`s;
   - `Details` = (bucket, type name, done, planned), ordered by bucket then name;
   - Tag = home-desk name (`OrgNames.Desk`, `Models/OrgNames.cs:24`);
   - avatar URL via the existing `BuildAvatarThumbUrl` rule (`JusticeService.cs:1221`, `/avatars/{companyId}/{userId}_thumb.jpg`), through the shared `JusticeAvatar.ThumbUrl` static that B1 adds.
7. Average over the pool. Then flags, cell flags, summary and `ScaleMax`. Rows are ordered by Total descending, then name.
   - **`q.DeskId` set (a Desks-mode drill, R10):** keep only pool members whose home desk = `DeskId`, but compute `Average`, `CountedPeople`, `FlagsEnabled` and the cell averages over the **whole** pool first. The table caption says "people of {desk}, compared with the whole molecule". The page has already checked `DeskId ∈ DrillableCompanyIds ∩ DesksOfMolecule(M)` (§6.2).
7b. **Desks mode (`q.Rows == Desks`, R10).** Steps 0-5 are unchanged (same pool, same assignments, same buckets). Then:
   - one row per desk of `DesksOfMolecule(M)` (the HQ / test-desk exclusion of `BuildCompaniesInMoleculeAsync:352`, plus the seeded test desks), `Kind = Desk`, `DomId = "d{id}"`, `ExportKey = Company.Name` (as today's `Key`, 405), `Name` = `OrgNames.Desk` (localized, as `DeskLabel` at 397);
   - `People` = pool members whose **home desk** is this desk (DoesShifts + job type, the same people as People mode); `Done` / `Planned` / cells = the sums of those members' rows (home-desk attribution, as `CountActualPerCompanySplitAsync`; never `ShiftInstance.CompanyId`);
   - `LevelTotal` = Σ desk totals = the People-mode Σ (every pool member has exactly one home desk among the counted desks — step 3 filters on it);
   - `Expected` = `FairnessMath.Expected(q.Basis, …)` (§4.4); cells likewise per bucket;
   - a desk with `People == 0` stays in `Rows`, greyed, `Justice_NoShiftDoers` ("No one here does shifts of this type"), out of `GroupsWithPeople`;
   - `IsDrillable` = `People > 0 && access.DrillableCompanyIds.Contains(id)`; `IsLocked = People > 0 && !IsDrillable`; locked rows still show their numbers (today's `CompaniesInMolecule` also shows a non-drillable desk's numbers);
   - `Details` on a desk row = per shift type, the desk's totals (same shape as a person's details);
   - `RowKind = Desk`, `BasisApplies = true`, `Basis = q.Basis`, `EqualShare` set. Order: Total descending, then name.
8. `JobTypeOptions`:
   - extract the predicate of `JobTypeService.GetJobTypesForMoleculeAsync` (45-61) into `internal static IQueryable<JobType> JobTypesOfMolecule(IQueryable<JobType>, Molecule)` and call it from both places;
   - this is a behaviour-preserving refactor, but **no JobTypeService test exists**. Add real-SQLite tests in B3 for:
     - active only;
     - same area;
     - `MoleculeId` null vs equal vs other;
     - the Workforce/Helper vs `IsWorkforceOnly` rule;
     - the `SortOrder`, `Name` order.
   - Empty on Tech.

**Chores (`ChoresFairnessBuilder`)**

Scope = area `AreaId` + `ChoresPath`.

0. **Start path.** Used only when `q.Chores` is null or empty **and** `q.PreferredMoleculeId` (= `fmol`, already gated) is set — the drawer's first load and a drawer tab switch to Chores:
   - doers of M = active, non-GroupUser, `DoesChores` people whose home desk ∈ `DesksOfMolecule(M)`;
   - `cjt` = `ViewerJobTypeId` if at least one doer of M has it; else the job type (null → 0) with the most doers of M (tie: lower `JobType.SortOrder`, then lower id; 0 last); M with no doers → stay at the area level (empty path);
   - path = `(cjt, M, null)`; then step 8 (single-child skip) runs from the desk level.
   - Crumbs: "All job types" › job type › M are **not** auto-skipped (they were chosen); only levels step 8 descends are `AutoSkipped = true`.
   - On the full page with no `cjt`, the path is empty (area level), and step 8 runs from there.
1. Molecules of the area with `IgnoreQueryFilters` + comment. Desks = `JusticeScopeRules.DesksOfMolecules`.
2. People: active, not GroupUser, home desk in those desks. Load `Id, DisplayName, CompanyId, JobTypeId, DoesChores, AvatarFileName`.
3. Minutes per person:
   - add `ShiftCalendarQueries.ChoresOfMolecules(chores, companies, IReadOnlyCollection<int> moleculeIds)`, the set form of `ChoresOfMolecule` (71-80), with its own tests;
   - filter `UserId ∈ people`, `CanceledAt == null`, `Date ∈ [From, To]`;
   - select `(UserId, Date, WeightMinutes)` and split done/planned in memory.
   - Waivers (`UserChoreExemption`) and chore categories (`UserChoreCategory`) **do not** change who counts. A waiver only blocks one chore type.
4. Levels:
   - path empty → job-type rows (`JobTypeId` null → key 0, name "No job type");
   - `JobType` set → molecule rows;
   - `+MoleculeId` → desk rows;
   - `+CompanyId` → people rows.
   - A group row holds the **raw** Σ minutes of its doers (`Done` / `Planned`), `ItemCount` = their chores, `People` = its doers; `PerPerson` is derived. `Expected` = `FairnessMath.Expected(q.Basis, LevelTotal, CountedPeople, GroupsWithPeople, People)` (§4.4). `BasisApplies = true`.
   - A group with 0 doers stays in **`Rows`** with `People = 0`, `Expected = 0`, `Flag = None`, `IsDrillable = false`, shown greyed with `Justice_NoChoreDoers` and "—". It is not in the average or in `GroupsWithPeople`. It is **not** put in `NotCounted` (that holds people only).
   - People level: `BasisApplies = false`, `Expected = Average`.
5. Average of a level = Σ doer minutes ÷ Σ doers over the level's rows. This equals the parent's per-person value.
6. People level:
   - doers → `Rows`; a doer with no chores shows 0;
   - non-doers → `NotCounted` (greyed, ⊘, label, "—"; `NotCountedCollapsed = false`).
   - Group levels: `NotCountedPeople` = non-doers under that node (shown as a caption).
7. A5 (`FairnessAccess`):
   - job-type rows: `IsDrillable = true`;
   - molecule rows: drillable iff the id is in `DrillableMoleculeIds`;
   - desk rows: drillable iff the id is in `DrillableCompanyIds`;
   - `IsLocked = !IsDrillable` for molecule and desk rows.
8. Single-child skip:
   - while a level has exactly one row **and** that row is drillable, descend automatically and add a `FairnessCrumb(AutoSkipped: true)`;
   - stop at the people level or at a locked row.
   - Without this, a one-desk molecule would show a useless one-row table.

**On-call (`OnCallFairnessBuilder`)**

Scope = area `AreaId`.
1. People = active, not GroupUser, home desk in `DesksOfArea(area)`. This is the calendar roster of `OnCall.cshtml.cs:326-340` (home desk in the area's molecules) **minus** HQ and seeded test desks, on purpose (R8 test-desk fix; HQ as in every other Justice count).
2. Types = `OnCallPool.KnownTypesAsync`:
   - built-ins named by resx key (`Hakam` / `Lead`, which exist at `SharedResources.resx:2217,2220`);
   - custom types use `NameEn` / `NameHe`;
   - this fixes the raw names.
3. States = `OnCallPool.GetStatesAsync(people, types)`.
4. Counts: `OnDuties` with `UserId ∈ people`, `CanceledAt == null`, `Date ∈ [From, To]`; select `(UserId, Type, Date)` and split done/planned.
5. Per type:
   - `Average` = Σ over **all** pool members ÷ pool size.
   - **Visibility (A5, fixes the review BLOCKER).** A pool member is shown by name iff `access.AllPeopleVisible`, or their home molecule ∈ `access.DrillableMoleculeIds`.
     - `AllPeopleVisible` = the area is in `OnCallCalendarAccess.GetViewableAreaIdsAsync(viewer)`, i.e. the On-call calendar already shows this viewer every duty of the area.
     - Pool members of any other molecule are folded into **one locked row per molecule**: name = molecule display name, `People` = its pool members, the molecule's raw days (with per person shown), `Expected = People × Average`, 🔒, no expansion.
     - Folded members still count in `Average` and `CountedPeople`.
   - `Rows` = visible pool members plus the locked molecule rows, in days.
   - `NotCounted` = explicit-Off people of the area **who are visible by the same rule**, with their counts, greyed, label "Switched off", `NotCountedCollapsed = true`.
   - `NotCountedPeople` = explicit-Off people who are not visible. The caption shows only their number.
   - People never in the pool are not shown.
   - An empty pool shows the "nobody in the pool yet" text.
   - `BasisApplies = false` (person tables; the 🔒 molecule rows are by size, as above). No desk mode (X2).

### 4.8 Where to focus (drawer, host tab only)

`GetWhereToFocusAsync(q, hostMoleculeId)`, top 5, as today (`WhereToFocusTopN`, `JusticeService.cs:51`).

`hostMoleculeId` is the molecule the drawer helper will use for candidates:
- Shifts: the calendar's `MoleculeId`;
- Chores: the calendar's `MoleculeId` (`fmol`);
- On-call: the caller's **active-desk** molecule, the same lookup as `OnCall.cshtml.cs:800-808`.
  - The OnCall host passes it as `fmol`, via a new page property `JusticeHelperMoleculeId` set in `OnGetAsync`.
  - When it is null or its area ≠ the viewed area, the on-call list is empty and the partial shows `Justice_Panel_FocusOwnArea` instead.

Each item keeps today's markup contract (§5.1 `_JusticeFocusList`), which e2e `test_p0_07_onduty_scope.py` reads:
- classes `.justice-focus-list`, `.justice-focus-list__item`, `.justice-focus-list__empty`;
- attributes `data-justice-hole-kind`, `-date`, `-shift-instance`, `-rowid` (`user-N` / `dutytype-N`), `-molecule-id` (= `FocusItem.MoleculeId` = `hostMoleculeId`), `-duty-type`.

**Labels:** builders return `FocusItem(Hole, What, MoleculeId)`. `What` = the shift type's resolved name (`ShiftTypeNames`, Text/TextHe), the duty name (`DutyTypeRef.Name`), or the person's name (chores). The partial renders `{Hole.Date:ddd d MMM in CurrentCulture} — {localized What}`. `UnfilledHole.Label` gets an English fallback only; it is not rendered.

- **Shift holes:**
  - instances whose shift type has **`MoleculeId == M`** and is in `ShiftTypesForCalendar(M, area, jt)` (so area-overlay types without a molecule are out — the same rule as the counts, `AssignmentsForCalendar` 135), minus the exempt keys;
  - and whose desk ∈ `DesksOfMolecule(M)`, so the eligibility handler's molecule check (`Shifts.cshtml.cs:1771-1780`) never forbids a listed hole;
  - `WorkDate ∈ [max(today, From), To]`;
  - `StaffingRequired > filled` (filled = assignments with `UserId != null`, as at 1321-1323);
  - order by `WorkDate`, then deficit descending.
  - Fixes the PD-1 desk filter at 1300 (any desk of M, not one desk).
- **Chore holes (molecule = `hostMoleculeId`):**
  - the molecule's chore-doers whose Total is below the average of **their own people-level group** (same job type, same desk; the group of §4.9), ordered by difference ascending;
  - each paired with the next date in `[max(today, From), To]` on which they have no chore (the shape of 1440-1477);
  - one item per person, top 5.
- **On-call holes:**
  - (date, type) pairs with **no uncancelled duty by a person of the area**. This makes them area-aware like the calendar's own hole markers (`_CalendarRow.cshtml:194-195` look at the area-filtered rows).
  - Order: date ascending, then `TypeValue` ascending (Hakam = 0 first, as today at `JusticeService.cs:1520-1537`); top 5. e2e `test_p0_07` needs Hakam items.
  - Types and names come from `KnownTypesAsync`:
    - built-ins use resx `Hakam` / `Lead`;
    - custom types use `NameHe` under a Hebrew UI culture, else `NameEn`, as `OnCall.cshtml.cs:269-315` does.

    So the raw "Hakam"/"Type N" labels are gone.
- **Empty-list texts** (update the existing values in **B1** with all other resx work, both files):
  - `Justice_Panel_NoHolesChores` → "No one below the average has a free day in this period." | "אין בתקופה זו מישהו מתחת לממוצע עם יום פנוי.";
  - `Justice_Panel_NoHolesOnDuty` → "Every on-call day in this period is covered." | "כל ימי הכוננות בתקופה זו מאוישים.". The old Hebrew said תורנויות, which means chores.

### 4.9 Helper re-base (eligibility + preview)

**Records (`JusticeViewModels.cs`)**

Kept unchanged:
- `UnfilledHole` (193);
- `EligibleCandidatesViewModel(HoleSelector Hole, List<RankedCandidate> Candidates, List<RankedCandidate> HardBlocked)` (227);
- `CandidateEligibility` (248).

Changed in B5:
- `HoleSelector(string Kind, int? ShiftInstanceId, DateOnly Date, int? CompanyId, int? JobTypeId, int? GroupJobTypeId, int? DutyTypeValue, int? MoleculeId, int? AreaId, int? TargetUserId, FairnessPeriod Period)`.
  - It replaces `ParentScope`.
  - `CompanyId` is the reach desk (shift: the instance's desk; chore: the target's desk).
  - `JobTypeId` is the **reach** filter (shift: `ShiftType.JobTypeId`, exactly as today at `Shifts.cshtml.cs:1810`).
  - `GroupJobTypeId` is the **comparison-group** job type (shift only): `ShiftType.JobTypeId` ?? the calendar's validated `JobTypeId` (§6.3) ?? null.
  - `TargetUserId` is the chore hole's person.
- Signatures are unchanged: `GetEligibleCandidatesAsync(HoleSelector hole, CancellationToken ct = default)` and `PreviewImpactAsync(SimulatedAssignment sim, CancellationToken ct = default)` (`IJusticeService.cs:100`).

**What each host handler puts in `HoleSelector`** (`—` = null):

| Kind / handler | CompanyId | JobTypeId | GroupJobTypeId | DutyTypeValue | MoleculeId | AreaId | TargetUserId |
|---|---|---|---|---|---|---|---|
| shift eligibility | instance desk | ShiftType.JobTypeId | see above | — | page `MoleculeId` (= the instance desk's molecule, checked at 1771-1780) | molecule's area | — |
| shift preview | instance desk | ShiftType.JobTypeId | see above | — | page `MoleculeId` | molecule's area | — |
| chore eligibility | target's desk | — | — | — | page `MoleculeId` | molecule's area | parsed `user-N` |
| chore preview | — | — | — | — | page `MoleculeId` | molecule's area | — |
| onduty eligibility | — | — | — | `dutyTypeValue` | caller's active-desk molecule (as 800-808) | the page `AreaId` (= that molecule's area, else `other_area`) | — |
| onduty preview | — | — | — | `dutyTypeValue` | caller's active-desk molecule | the page `AreaId` | — |

- `SimulatedAssignment.UserId` is the candidate; the preview needs no target because each candidate is compared with **their own** group.
- `RankedCandidate(int UserId, string DisplayName, string? AvatarUrl, decimal Total, decimal Average, decimal Difference, FlagDirection Flag, FairnessUnit Unit, bool InPool, CandidateEligibility Eligibility)`.
- `SimulatedAssignment(int UserId, HoleSelector Hole, int? ChoreTypeId)`.
- `ImpactPreviewViewModel(decimal TotalBefore, decimal TotalAfter, decimal AverageBefore, decimal AverageAfter, FlagDirection FlagBefore, FlagDirection FlagAfter, decimal DifferenceAfter, FairnessUnit Unit, bool InPool)`.

Removed in B6: `JusticeQuery`, `JusticeViewModel`, `JusticeRow`, `JusticeComparisonViewModel`, `DeviationBand`, `InContextJusticeViewModel`.

**Reach (who is listed) — exactly today's, including the fallback** (`JusticeService.cs:1601-1622`, `222-250`, `1737-1750`). Move today's logic into one private `ResolveReachAsync(hole)` and keep its behaviour:
- `shift`:
  - primary = active, **non-GroupUser, `DoesShifts`** users whose home desk = `hole.CompanyId` (today: the `UsersInCompany` rows of a `WorkType.Shift` view, 238-243);
  - if that is empty → fallback = **all active** users of that desk (1737-1750; GroupUser and `DoesShifts = false` included, as today);
  - then `JobTypeId == null || == hole.JobTypeId` when `hole.JobTypeId` is set (1619-1622).
- `chore`:
  - primary = active, non-GroupUser users of the target's desk (a `WorkType.Chore` view does not filter `DoesShifts` or `DoesChores`);
  - if empty → the same all-active fallback.
- `onduty`: today's view is molecule-scoped, so its rows are always empty and the fallback always runs: **all active** users of the non-HQ desks of `hole.MoleculeId` (`ResolveScopeCompanyIdsAsync`, ~1560-1580). Keep it.
- A `ReachTests` set in B5 pins all five cases (shift primary / fallback / jt cut, chore, onduty) against today's code **before** the rewrite; after it, only the `HoleSelector` construction in those tests changes, never the expected user sets.

**Comparison group (which average each candidate is measured against)**
- `shift`: the Shifts-tab pool of (`hole.MoleculeId`, `hole.GroupJobTypeId`). `InPool` = member.
- `chore`: the candidate's own people-level group (same `JobTypeId`, null → 0; same desk), i.e. the people table the Chores tab shows at path (jt, molecule, desk). `InPool` = `DoesChores` (and a counted desk).
- `onduty`: the area pool of `DutyTypeValue` (§4.6), where the area = the molecule's area. `InPool` = derived pool state.
- **How the group is computed:** call the same builder with `FairnessAccess.Unrestricted` and the hole's period — Shifts `(M, GroupJobTypeId)`; Chores the people level `(jt, M, desk)` of each **candidate's** own job type and desk (one build per distinct (jt, desk) among the candidates); On-call the area table of `DutyTypeValue`. The group's rows give `Σ` and `N`; a candidate outside the group still gets their own `Total` from the same period's counts.
- `Total` = the candidate's own done + planned in `hole.Period`, in the group's unit.
- `Average` = the group's average.
- `Difference` = `Total − Average`.
- `Flag` = `FairnessMath.Flag` with the group's `FlagsEnabled`.

**Ranking:**
1. `InPool` descending (non-members after the divider, D2);
2. then `Difference` ascending (fewest vs the average first);
3. then name (current culture).

Eligibility checks are unchanged (1673-1730). Hard-blocked candidates stay in their own list.

**Preview** (`add` = +1 for shift and on-duty; for a chore `ChoreService.ResolveWeightMinutes(null, null, choreType?.DefaultWeightMinutes)`, which is 480 with no type. This replaces the JS hard-code at `justice-panel.js:511`.)
- `InPool`:
  - `TotalAfter = Total + add`;
  - `AverageAfter = (Σ + add) / N`.
- Not in pool, `onduty`: assigning the duty puts the person in the pool (§4.6 derived rule).
  - `TotalAfter = Total + add`;
  - `AverageAfter = (Σ + Total + add) / (N + 1)`.
- Not in pool, `shift` / `chore`: their work does not count in this group.
  - `TotalAfter = Total + add`;
  - `AverageAfter = AverageBefore`;
  - `FlagAfter = None`.
  - The UI says "Not counted in this average".
- Flags use the same `FairnessMath`. Done vs planned does not matter for the preview total.

**JSON contract (B5; host handlers build it):**
- Top-level keys stay exactly as in the §2.3 table.
- `candidates[]` keep `userId, displayName, avatarUrl, isHardBlocked, warnings` (Shifts warnings stay localized; Chores/OnCall stay keys).
  - They drop `actual, expected, deviationPercent, band`.
  - They add:
    - `total` (number, base unit), `totalLabel` ("7" / "12.5h", server-formatted);
    - `average`, `averageLabel`;
    - `difference`, `differenceLabel` (U+2212 minus);
    - `flag` (`"none"|"over"|"under"`);
    - `inPool` (bool).
- `hardBlocked[]` keep `userId, displayName, avatarUrl, hardBlockReason`, drop `band`, add `inPool`.
- Preview JSON:
  - `totalBefore, totalAfter, averageBefore, averageAfter` (numbers);
  - `totalText` ("Total 6 → 7", from `Justice_Panel_TotalNow`);
  - `averageText` ("Average 6.2 → 6.3", from `Justice_Panel_AverageNow`, or `Justice_Panel_OutsideAverage` when not counted);
  - `flagAfter` (`"none"|"over"|"under"`), `chipAfter` (e.g. "+3" or "");
  - `inPool`.
  - All text is server-formatted, so the JS needs no number formatting.

### 4.10 Fate of each current `IJusticeService` member

| Member | Fate | When |
|---|---|---|
| `GetJusticeViewAsync` ×3 | removed (replaced by `GetFairnessViewAsync`) | B6 |
| `GetComparisonViewAsync` | **replaced** by `FairnessQuery.Compare` inside `GetFairnessViewAsync` + the pure `FairnessCompareMerge` (§4.2). Its rules carry over: sequential builds, Δ = now − then, a row with nothing in the other period counts 0. Its 4 tests port first (§2.5). `JusticeRow.DeltaVsCompare` → `FairnessRow.Then.Change` | B1 (merge) → B3 / B4 (per tab); old member removed B6 |
| `GetSparklineSeriesAsync` | removed (optional extra X1) | B6 |
| `GetTargetsAsync` | removed (JusticeTarget no longer read; the rows stay, dormant) | B6 |
| `GetInContextViewAsync` | removed (the drawer loads the HTML fragment) | B6 |
| `GetEligibleCandidatesAsync` | kept, re-based (4.9) | B5 |
| `PreviewImpactAsync` | kept, re-based (4.9) | B5 |
| *new* `GetFairnessViewAsync`, `GetWhereToFocusAsync` | added | B1 (skeleton) → B3 / B4 |

- B6 also deletes the private helpers that only served the removed members:
  - `Build*`, `CountActual*`, `Resolve*` targets;
  - `ComputeSharesAndBothBases`, `ComputeDeviation`, `ComputeSpreadIndex`, `MapSpreadToSeverity`, `SumShiftCapacityPerCompanyAsync`, `ResolveExpectedForCompanyOrMolecule`, `ResolveSingleWorkTypeExpected`, `PeriodMultiplier` (the capacity / target "by size" is retired, §4.4; `FairnessBasis` itself stays and is reused);
  - the old records in `JusticeViewModels.cs` (`JusticeQuery`, `JusticeViewModel`, `JusticeRow`, `JusticeComparisonViewModel`, `DeviationBand`, `InContextJusticeViewModel`).
- `Models/JusticeEnums.cs` keeps every type and value (§2.1).
  - Its XML doc comment at 30 has `<see cref="ShiftManager.Services.JusticeRow.GroupLabel"/>`, and 32 names `JusticeQuery`.
  - `GenerateDocumentationFile` is on (`ShiftManager.csproj:8`), so deleting `JusticeRow` turns that cref into a CS1574 warning.
  - In B6, change the cref to plain `<c>…</c>` text. This is a comment-only edit.

## 5. UI

### 5.1 Files

**New**
- `Pages/Shared/Justice/_JusticeTabs.cshtml`: the shell.
  - Tab nav, scope picker (full page), job-type select (Shifts), period controls, Chores breadcrumb.
  - For each table: title, sentences, `_JusticeTable`.
  - The where-to-focus list (drawer only), the CSV link (full page), and "Open full view" (drawer).
- `Pages/Shared/Justice/_JusticeTable.cshtml`: one `FairnessTable`. This is the **only** table renderer.
- `Pages/Shared/Justice/_JusticeFocusList.cshtml`: server-rendered focus list. It keeps the exact classes and `data-justice-hole-*` attributes of `justice-panel.js:253-263` and the `.justice-focus-list__empty` state.
- `Pages/Shared/Justice/JusticeTabsViewModel.cs` (namespace `ShiftManager.Pages.Shared.Justice`):

  ```csharp
  public sealed record JusticeScopeOption(int Id, string Name, bool Selected);
  public sealed class JusticeTabsViewModel
  {
      public required FairnessView View { get; init; }
      public required bool ForDrawer { get; init; }
      public required JusticeUrls Urls { get; init; }
      public IReadOnlyList<FocusItem> Focus { get; init; } = [];        // drawer + host tab only
      public bool FocusOwnAreaOnly { get; init; }                        // on-call note (§4.8)
      public string? HostKind { get; init; }                             // "shifts|chores|onduty"; null on the full page
      public IReadOnlyList<JusticeScopeOption> MoleculeOptions { get; init; } = [];  // Shifts picker (full page)
      public IReadOnlyList<JusticeScopeOption> AreaOptions { get; init; } = [];      // Chores / On-call picker (full page)
      public bool NoScope { get; init; }                                 // no accessible molecule / area → Justice_NoScope
  }
  ```
  `Name` in the options is the localized display name (`OrgNames.Display`), as `PopulateScopeOptionsAsync` already builds it.
- `Pages/Shared/Justice/JusticeUrls.cs` — the **only** place links are built (all values ints, fixed tokens or `yyyy-MM-dd` invariant dates; never displayed text). One instance per request, holding the resolved state (tab, period, mol, jt, area, path, host, fmol, **basis, rows, desk, cmp, cmpFrom, cmpTo**) and `ForDrawer`. Every link keeps `basis` and the compare state, so switching tab, period or level never drops them; `rows` / `desk` are kept only on the Shifts tab:

  | Method | Returns |
  |---|---|
  | `static FairnessTab TabOfHost(string host)` | `shifts→Shifts`, `chores→Chores`, `onduty→OnCall` |
  | `string Tab(FairnessTab t)` | the tab switch link (§5.2 rules) |
  | `string Period(FairnessPeriodKind k)` | same state, new kind, same `from` |
  | `string Prev()` / `string Next()` | §4.5 prev / next |
  | `string FormAction()` | the base for the period / job-type / scope `<form method="get">` (hidden inputs carry the rest) |
  | `string Drill(FairnessRow r)` | Chores: the next level (`cjt` / `cmol` / `cdesk`); Shifts Desks mode: `rows=people&desk={id}` |
  | `string Rows(FairnessRowsMode m)` | Shifts: same state, `rows=people|desks`, no `desk` |
  | `string Basis(FairnessBasis b)` | same state, `basis=bysize|equalshare` (`FairnessTokens`; parsing is case-insensitive, so old links carrying `BySize` / `EqualShare` from `Analytics.cshtml:85,235` still work; an unknown value → BySize — pinned by `FairnessTokensTests` and a page-model test) |
  | `string Compare(FairnessCompareKind? k)` | same state, `cmp=prev|month` or none (custom goes through the form) |
  | `string? Prev()` / `string? Next()` | null when the range would leave `DateOnly` (§4.5); the arrow is then not rendered |
  | `string Crumb(FairnessCrumb c)` | the Chores level of that crumb |
  | `string FullView()` | `/Admin/Analytics?…` from the resolved state, no `handler` / `host` / `fmol` |
  | `string Csv()` | `?handler=ExportCsv&…` (full page only) |

  - Every link is `/Admin/Analytics?…` on the full page and `/Admin/Analytics?handler=Fragment&host=…&fmol=…&…` in the drawer.
  - Every token is written by `FairnessTokens` (`period=2weeks`, `cmp=prev`, …), never by `enum.ToString()`.
  - `cjt=0` ("No job type") is a real value, distinct from "no `cjt`": every link and every check uses `HasValue`, never `> 0` / `!= 0`.
  - Unit-tested in B2 (`JusticeUrlsTests`): round-trip of every parameter (including `basis`, `rows`, `desk`, `cmp`, `cmpFrom`, `cmpTo`, `period=2weeks`, `cjt=0`), `basis` + compare kept across Tab / Period / Prev / Next / Drill / Crumb / FullView / Csv, `rows` / `desk` dropped when leaving Shifts, no `handler` in `FullView`, `onduty` mapping.
- `wwwroot/css/justice-tabs.css`: tabs, table, bar, chip, greyed / locked rows, compact mode.
- Tests (§7).

**Changed**
- `Pages/Admin/Analytics.cshtml(.cs)`:
  - rewritten to render `_JusticeTabs`;
  - CSS link `justice.css` → `justice-tabs.css`;
  - `justice.js` stays.
  - **`AnalyticsModel` surface:**
    - **Keep** (tests depend on them):
      - the constructor (34-48);
      - `PeriodStart` (`from`) / `PeriodEnd` (`to`);
      - `EffectivePeriodStart` / `EffectivePeriodEnd`;
      - `LocalToday`, `ThisMonthStart`, `ThisMonthEnd`;
      - `CsvText`;
      - `ScopeOption`;
      - `PopulateScopeOptionsAsync` **unchanged**, filling `CompanyOptions` / `MoleculeOptions` / `AreaOptions` (`CompanyOptions` is no longer rendered but stays, cheap);
      - `UserCanAccessScopeAsync` / `CanDrillScopeAsync` (reused by the gates).
    - **Add** bound GET properties:
      - `Tab` (`tab`), `PeriodKind` (`period`) — **bound as `string?`** and parsed by `FairnessTokens` (`2weeks` is not an enum name);
      - `Mol` (`mol`), `Jt` (`jt`), `Area` (`area`);
      - `Cjt` (`cjt`), `Cmol` (`cmol`), `Cdesk` (`cdesk`);
      - `Host` (`host`), `Fmol` (`fmol`);
      - `Rows` (`rows`, `people|desks`), `Desk` (`desk`), `Cmp` (`cmp`, `prev|month|custom`) — `Rows` and `Cmp` also `string?` + `FairnessTokens`;
      - plus `JusticeTabsViewModel Tabs`.
    - **Keep and re-use** (R9 / R11): `Basis` (`basis`, `Analytics.cshtml.cs:66`), `CompareFrom` (`cmpFrom`, 85), `CompareTo` (`cmpTo`, 90). Their names stay, so old links keep working; `Basis` changes from the enum to `string?` + `FairnessTokens` (old `BySize` / `EqualShare` still parse; unknown → BySize). `JusticeTabsViewModel.BasisInQuery` = a `basis` value was present in the request (drives `Justice_Basis_PersonNote`, §5.3).
    - **One resolver for all three handlers (F10 of the test review):** `OnGetAsync`, `OnGetFragmentAsync` and `OnGetExportCsvAsync` all call one private `ResolveRequestAsync()` that parses the tokens, resolves the period (incl. the `to < from` rule and the cap), the compare period, `jt`, the scope and `FairnessAccess`, and returns the `FairnessQuery`. No handler recomputes a date, a default or a cap on its own (today the CSV path at `Analytics.cshtml.cs:255-256` recomputes the default period without the page's `end < start` clamp at 153-156). Pinned by `AnalyticsQueryParityTests` (§7.7 B5).
    - **Remove:**
      - `Scope`, `ScopeId`, `Level`, `WorkType`, `ExcludeExemptShifts`, `ShiftCategoryId`, `ChoreCategoryId`;
      - `View`, `Comparison` (the compare figures now live inside `Tabs.View`);
      - `CategoryOptions`, `ChoreCategoryOptions`;
      - `NormalizeScopeAndLevelDefaults`, `PopulateCategoryOptionsAsync`, `PopulateChoreCategoryOptionsAsync`, `ComputeDrillableChildIdsAsync` (its logic moves into building `FairnessAccess`).
    - **Defaults with no query:**
      - tab = Shifts;
      - `mol` = the viewer's home molecule if accessible, else the first `MoleculeOptions` entry;
      - no accessible molecule → `Page()` with the empty state (not `Forbid`).
      - `Effective*` are set **before** any scope check, so `AnalyticsDefaultPeriodTests` keeps passing.
- `wwwroot/js/justice.js`:
  - keep the drill-row section (521-579) **byte-for-byte**, so `justice-drill-row.test.js` stays green;
  - **B2** adds sort, expand, not-counted toggle and auto-submit (5.3), in ES5 style;
  - **B5** removes the old page's basis / donut / ribbon / A-B / drill-menu sections, together with the old `Analytics.cshtml` markup they drive;
  - **no `AppLocalizer` reads** (all text is server-rendered), so no allowlist entry is needed.
- `Pages/Shared/_JusticePanel.cshtml`:
  - keep the trigger, shell, close, loading, error, candidates view and chore form, with **all** their `data-justice-*` hooks;
  - `[data-justice-content]` becomes the fragment target;
  - delete the verdict, callouts, ribbon and scope chip (167-178 in JS).
- `Pages/Shared/JusticePanelModel.cs`:
  - `DataEndpoint` → `FragmentUrl` + `HelperUrl`, rendered on the trigger as `data-justice-fragment-url` / `data-justice-helper-url` (the old `data-justice-endpoint` goes);
  - drop `RibbonAria`;
  - keep `CalendarKind`, `ButtonTitle`, `CloseLabel`.
- `wwwroot/js/justice-panel.js` (ES5 style, §0):
  - **Init:** read `data-justice-fragment-url` and `data-justice-helper-url` from the trigger instead of `data-justice-endpoint`. Keep `data-justice-kind` and the `<body>` portal.
  - **Fragment loading:**
    - `fetchPayload` → `loadFragment(url)` with `Accept: text/html` and `credentials: 'same-origin'`, then one `setContent(html)` that does `content.innerHTML = html`;
    - **insert only a real fragment:** if `!resp.ok`, or `resp.redirected` (an expired session or a `Forbid()` is answered with a 302 to the login / AccessDenied page, which `fetch` follows to a 200), or the text does not contain `data-justice-fragment-root`, show `[data-justice-error]` and leave the content untouched (the old `resp.json()` threw on HTML; `innerHTML` would not);
    - remember `currentFragmentUrl`;
    - `refreshPayload` reloads `currentFragmentUrl` (after Make-it-real).
  - **Delete:**
    - `renderPayload`, `renderScopeChip`, `renderVerdict`, `renderCallouts`, `renderEquityRibbon`, `renderFocusList`, `renderFullViewLink` (the server renders all of it);
    - `formatDeviation`, `isChoreWorkType`, `formatHoursFromMinutes`.
  - **Keep the one delegated `document` click handler (810-876) and add two branches:**
    - `[data-justice-fragment-link]` inside the drawer → `preventDefault`, `loadFragment(link.href)`. Covers tabs, period arrows, drill links and breadcrumb.
    - `change` on `[data-justice-fragment-select]` → `loadFragment(select.form action + serialized fields)`. Covers period kind, job type and compare; the custom ranges have an Apply button inside the same form. The serializer walks `form.elements` and includes every named `input` (hidden ones too: `handler`, `host`, `fmol`, `tab`, `basis`, `rows`, …) and `select`, encoded with `encodeURIComponent`; it is ES5 (no `FormData` / `URLSearchParams` dependence in the fake DOM). Proven in a real browser by the e2e (§7.7, the fake DOM cannot).
  - **Keep unchanged:**
    - the grid-cell branch (`[data-justice-hole="1"]` → `openForHole`);
    - the focus-item branch (it reads the same `data-justice-hole-*` attributes the server partial now renders);
    - the candidate-row, make-it-real and back branches;
    - the Esc handler.
  - **One `helperUrl(handler, params)`** replaces `buildEligibilityUrl`, `buildPreviewUrl` **and** the copy inside `openForHoleByInstance` (888-892). It returns `HelperUrl + '&handler=' + handler + params + period/jt`, where period/jt are read from the fragment root's `data-fair-from` / `data-fair-to` / `data-fair-jt` (§4.2). When no fragment has loaded yet (a grid-cell click before ⚖ is opened), it sends none of them and the handler falls back to the page's own range (§6.3); never `undefined` in the URL.
  - **`activateChoreHoles()`** now takes no argument. It resets every `[data-justice-row-kind="chore"][data-justice-hole="1"]`, then promotes the cells matching the rendered `.justice-focus-list__item[data-justice-hole-kind="chore"]` items (`data-justice-hole-rowid` + `-date`). Call it after every `setContent`, and reset the markers in `close()`.
  - `candidateRowHtml` / `renderCandidates` / `renderPreview` re-based on the §4.9 JSON:
    - a heading `loc('Justice_Panel_FewestFirst')` above the candidate list;
    - show `totalLabel`, `differenceLabel` and the chip;
    - a divider `loc('Justice_Panel_OutsideAverage')` before the first `inPool === false` candidate;
    - the preview shows `totalText`, `averageText` and `chipAfter` + `loc('Justice_Panel_AfterThis')`.
    - **Keep every hook the e2e tests read** (`test_p0_07`, `test_p0_09`, `test_qa02_gaps_l2`): `#justice-panel-drawer` (`_JusticePanel.cshtml:43`), `[data-justice-drawer]`, `[data-justice-trigger]`, `[data-justice-close]`, `[data-justice-candidates-view]`, `li.justice-candidate[data-justice-candidate-user]`, `button.justice-candidate__row`, `[data-justice-make-real][data-justice-user]` (today at `justice-panel.js:422-424, 538`), and on focus items `dataset.justiceHoleKind / Date / DutyType / ShiftInstance`.
    - Read `window.fetch` at call time (do not cache it at init), so the Node tests can replace it.
  - The chore preview passes `&choreTypeId=` when a type is selected.
  - Return focus to the trigger on close.
- `wwwroot/css/justice-panel.css`:
  - delete the verdict / callout / ribbon / spread rules;
  - add `.justice-drawer [hidden] { display: none !important; }`. It is a descendant selector, so it does **not** match the drawer itself and keeps the visibility-only hide at 68-73. This fixes F4.
- `Pages/Calendar/Shifts.cshtml`, `Chores.cshtml`, `OnCall.cshtml`:
  - build `JusticePanelModel` with the two URLs (§5.2 table);
  - add `justice-tabs.css` and `justice.js` next to the panel assets;
  - Chores: remove the category selector (140-157) and the `ChoreCategoryFilter` endpoint suffix (125-128).
- `Pages/Calendar/*.cshtml.cs`:
  - delete `OnGetJusticeAsync`, `BuildJusticeJson` and `ResolveJusticePeriod`;
  - re-base the eligibility and preview handlers and their JSON builders (§4.9, §6.3);
  - OnCall: add `public int? JusticeHelperMoleculeId`, set in `OnGetAsync` with the same lookup as 800-808 (§4.8).
- `Pages/Shared/_LocalizationScript.cshtml`: drop the `Justice_Panel_Spread/Better/Worse/Unchanged` entries and add the new helper keys (5.6).
- `Pages/Admin/Users.cshtml(.cs)`: on-call pool column + dialog (§6.4).
- `Resources/SharedResources.resx` + `.he-IL.resx` (5.6).
- `Pages/My/HelpCalendar.cshtml`, `Pages/My/HelpAdmin.cshtml` (B6).

**Deleted (B6)**
- `wwwroot/css/justice.css` (after B5 stops linking it and deletes `JusticeLockedRowDimTests`, its last reader).
- `Chores.cshtml.cs` `ChoreCategoryFilter` and `ChoreCategories` (+ their load at 195, if grep finds no other reader), plus `catParam` (`Chores.cshtml:32,86,106,175`), with the matching `CalendarToolbarLinksKeepTogglesTests` cases rewritten.
- Dead code listed in 4.10.

### 5.2 One renderer, two layouts
- **Full page:** `Analytics.cshtml` → `<partial name="Justice/_JusticeTabs" model="Model.Tabs" />` with `ForDrawer = false`.
  - Every control is a plain GET link or form, so the page works without JS.
- **Drawer:** `GET /Admin/Analytics?handler=Fragment&host=shifts|chores|onduty&...` → `Partial("/Pages/Shared/Justice/_JusticeTabs.cshtml", vm)` with `ForDrawer = true`.
  - The `host` values are the `CalendarKind` values (§2.3); `tab` values are `shifts|chores|oncall`. They differ for on-call, so compare them only through `JusticeUrls.TabOfHost` (below).
  - It sits on the same page model as the full page, so authorization has one path: the page policy plus the per-tab gates (§6.2).
  - There is no `/Admin` folder rule (`Program.cs:113` only `AuthorizeFolder("/")`).
- **Compact mode (the 380px drawer only):** the same `FairnessTable`, rendered by the same partial with `ForDrawer = true`, as **two-line rows** (§5.3 "Compact rows"). The server cannot see the viewport, so the full page never switches to compact rows: below 560 px its table scrolls sideways **inside its own wrapper** (`.fair-scroll { overflow-x: auto }`), and the page itself never scrolls sideways (e2e at 375 px). Nothing the full page shows is dropped from the drawer:
  - line 1: name (+ tag, 🔒) and the chip;
  - line 2: the exact numbers in one sentence-like line, each number in its own `dir="ltr"` span:
    - Shifts person `9 = 6 + 3 · avg 6.3 · +2.7 (+43%)`;
    - Shifts desk `12 people · 30 = 22 + 8 · 2.5 each · fair share 27.0 · +3.0 (+11%)`;
    - Chores person `12.5h (4 chores) · avg 9.0h · +3.5h (+39%)`;
    - Chores group `5 doers · 40.0h (5 chores) · 8.0h each · fair share 32.0h · +8.0h (+25%)`;
    - On-call person `5 = 3 + 2 days · avg 3.2 · +1.8 (+56%)`;
    - On-call 🔒 molecule row `🔒 4 people · 6 = 4 + 2 days · 1.5 each · expected 4.0 · +2.0 (+50%)`;
  - in compare mode, a third line with the same figures as the full page's compare columns: person rows `then 9 → now 12 (+3)`; group rows also the then-per-person figure, `then 28 (4.0 each) → now 35 (+7)`;
  - **completeness rule (tested):** every number printed in a row's `data-fair-col` cells on the full page appears in that row's compact text (lines 1–3 + detail) — `JusticeTableRenderTests.Compact_CarriesEveryFullPageNumber` over all five tables, with and without compare;
  - every Shifts row (person or desk) has the expand button; its detail lists the five time-range counts with their cell chips, the shift-type names and (compare mode) the then-counts. So the breakdown columns are not lost, only moved into the detail. Chores and On-call rows have no breakdown, so line 2 (and line 3) already carry every figure and there is no expand button, as on the full page;
  - the column header row is replaced by one "Sort by" `<select data-fair-sort-select>` (Total / Name / Difference), handled by the same delegated `justice.js` sort code, so no hidden header is focusable.
  - Group rows in the drawer stay drill links (`data-justice-fragment-link`); the expand button sits at the end of line 1, so the name link and the button never overlap.
- **Drawer start state** (built in the host `.cshtml` from page-model values already computed):

| Host | `JusticePanelModel.FragmentUrl` | `JusticePanelModel.HelperUrl` |
|---|---|---|
| Shifts | `/Admin/Analytics?handler=Fragment&host=shifts&tab=shifts&mol={MoleculeId}[&jt={JobTypeId}]&{period}` (`jt` omitted on Tech) | `/Calendar/Shifts?MoleculeId={MoleculeId}&ViewMode={ViewMode}&Start={StartDate:yyyy-MM-dd}` |
| Chores | `/Admin/Analytics?handler=Fragment&host=chores&tab=chores&fmol={MoleculeId}&{period}` | `/Calendar/Chores?MoleculeId={MoleculeId}&ViewMode={ViewMode}&Start={StartDate:yyyy-MM-dd}` |
| OnCall | `/Admin/Analytics?handler=Fragment&host=onduty&tab=oncall&area={AreaId}[&fmol={JusticeHelperMoleculeId}]&{period}` | `/Calendar/OnCall?AreaId={AreaId}&ViewMode={ViewMode}&Start={StartDate:yyyy-MM-dd}` |

- **Chores without `area`:** the fragment handler derives `area` from `fmol` (the molecule's `AreaId`), but only after `fmol` passes the molecule read gate. So the host needs no area lookup. It passes `PreferredMoleculeId = fmol` and `ViewerJobTypeId` in the `FairnessQuery`; the start path is §4.7 Chores step 0.
- **Helper URLs** carry no handler. JS appends `&handler=JusticeEligibility|JusticePreview`, the per-kind ids (`rowId`, `shiftInstanceId`, `date`, `userId`, `dutyTypeValue`, `choreTypeId`), `&from=&to=` from the fragment root, and on Shifts `&JobTypeId=` from `data-fair-jt`. The base omits `JobTypeId`, so the value is never sent twice.

- `{period}` in the table = the §4.5 "Calendar view → drawer period" row for the host's `ViewMode` (`period=week|2weeks|month&from={StartDate:yyyy-MM-dd}`), so the drawer shows exactly the calendar's days and its period control shows Week / Two weeks / Month, not Custom.
- These two URLs replace the hand-built `DataEndpoint` strings at `Shifts.cshtml:132`, `Chores.cshtml:124`, `OnCall.cshtml:125`. Build them with `Url.Page("/Admin/Analytics", "Fragment", new { … })` and `Url.Page(null, new { … })` so encoding is right.
- **`host` ↔ `tab`:** `host` takes the `CalendarKind` values (`shifts|chores|onduty`) and `tab` takes `shifts|chores|oncall`. One helper `JusticeUrls.TabOfHost(host)` maps `onduty → OnCall`; every "is this the host tab?" check (focus list, §6.2) goes through it.
- **Tab switch inside the drawer** (links built by `JusticeUrls`, all keep `host`, `fmol` and the period):
  - to **Shifts**: `mol` = `fmol` if it passes the Shifts read gate, else the first accessible molecule of the current area; `jt` resolved by §4.7 Shifts step 0;
  - to **Chores**: `fmol` as is → §4.7 Chores step 0 start state;
  - to **On-call**: `area` = the current molecule's area (Shifts / Chores) — `fmol` is kept, so the focus list still works if the host is On-call.
- **"Open full view"** is built by `JusticeUrls` from the **resolved** state, without `handler` / `host` / `fmol`:
  - tab and period;
  - `mol` / `jt`, or `area` with `cjt` / `cmol` / `cdesk` after the auto-skip.

### 5.3 Markup contract (`_JusticeTable.cshtml`)

**Columns per table (R12, full page).** Formats are §4.4 "Exact-number formats". "Expected" is headed **Average** on person tables and **Fair share** on group tables. Every row prints every column; the bar and chip sit inside the Total cell and never replace a number.

| Table | Columns, in order |
|---|---|
| Shifts · People | Name (+ desk tag) · Total `9 = 6 + 3` (bar + chip) · Average · Difference · % · Morning · Afternoon · Middle · Night · Other |
| Shifts · Desks | Desk · Eligible people · Total `30 = 22 + 8` (bar + chip) · Per person · Fair share · Difference · % · Morning · Afternoon · Middle · Night · Other |
| Chores · group level (job type / molecule / desk) | Name · Chore-doers · Hours `12.5 = 8.0 + 4.5` (bar + chip) · Chores (count) · Hours per person · Fair share (hours) · Difference (hours) · % |
| Chores · people | Name (+ desk tag) · Hours `12.5 = 8.0 + 4.5` (bar + chip) · Chores (count) · Average (hours) · Difference (hours) · % |
| On-call · per duty type | Name (+ desk tag) · Days `5 = 3 + 2` (bar + chip) · Average (days) · Difference (days) · % ; 🔒 molecule rows add "n people · x.x each" in the name cell |

- **Compare mode adds**, right after the Total column: **Then** (the other period's exact total) and **Change** (signed, `+3`). On group tables also **Then per person**. The table caption gains "Compared with {from}–{to}: average then {x} → now {y}" (group tables: "fair share then → now" under Equal share, "per person then → now" under By size). The breakdown cells keep "now" values; the then-counts are in the row's detail (Shifts).
- Greyed rows (`People == 0` groups, not-counted people) print their real numbers where they have them (not-counted people: their total), and "—" for Average / Fair share / Difference / %, because they are not compared.

**Controls above the tables (`_JusticeTabs.cshtml`):**
- **Rows switch (Shifts only):** a two-link segmented control `People | Desks` (`aria-current="true"` on the active one), links from `JusticeUrls.Rows`. When `desk` is set, a "← All desks" link (`JusticeUrls.Rows(Desks)`) and the caption "People of {desk}, compared with the whole molecule".
- **Basis (group tables only):** a two-link segmented control `By size | Equal share` (`Justice_Basis_BySize` / `Justice_Basis_EqualShare`, label `Justice_FairnessBasis`), links from `JusticeUrls.Basis`, plus a one-line explanation of the active basis (`Justice_Basis_BySize_Help` / `_EqualShare_Help`). On person tables it is **not rendered**; instead the line `Justice_Basis_PersonNote` ("Each row is one person, so everyone is compared with the same average.") appears only when `basis` is in the query (so a kept `basis=equalshare` is never silently "lost"). The value is still carried by `JusticeUrls`, so switching to Desks or a Chores group level comes back with the chosen basis.
- **Compare:** a `<form method="get">` with a `<select name="cmp">` (None / Previous period / Same dates a month earlier / Custom dates; "month earlier" omitted when it equals the previous period, §4.5) and, shown for Custom, `cmpFrom` / `cmpTo` date inputs and an Apply button. Full page: `data-fair-autosubmit` on the select's form (the custom dates wait for Apply). Drawer: `data-justice-fragment-select`, custom dates inside a `<details>` ("Custom dates…"). When active, a chip `Justice_Compare_Active` ("Compared with {0}–{1}") with a clear link `Justice_Compare_Clear` (`JusticeUrls.Compare(null)`), and under the table caption the line `Justice_Compare_SameGroup` ("Both periods count today's eligible people."). The old `Justice_AB_*` keys are not reused (their values carry no dates); B6 removes them with the old markup if grep finds no other reader.

**Compact rows (drawer only):** `ForDrawer = true` renders each row as a `<li class="fair-crow">` inside `<ol class="fair-clist">` (an ordered list keeps the sort order meaningful to screen readers) with `<div class="fair-crow__l1">` (name, tag, 🔒, chip, expand button) and `<div class="fair-crow__l2">` (the numbers line, §5.2; no `dir="auto"`, each number in its own `<span dir="ltr">`), optional `fair-crow__l3` (compare, same rule), and the detail `<div id="fair-detail-{tableId}-{domId}" hidden>`. Sorting moves `li.fair-crow` elements with their detail inside them.

```html
<section class="fair-block" aria-labelledby="fair-title-{id}">
  <h3 id="fair-title-{id}">{title}</h3>
  <p class="fair-summary">{1–2 sentences}</p>
  <div class="fair-scroll">   ← full page only: the table scrolls inside it below 560 px
  <table class="fair-table jt" data-fair-unit="shifts|hours|days">
    <caption class="visually-hidden">{title} — {average label}</caption>
    <thead><tr>
      <th scope="col" aria-sort="none"><button type="button" class="fair-sort" data-sort-key="name">{Name}</button></th>
      <th scope="col" aria-sort="descending"><button … data-sort-key="total">{Total}</button></th>
      <th scope="col" class="fair-col--breakdown" aria-sort="none"><button … data-sort-key="b-morning">{Morning}</button></th> …
    </tr></thead>
    <tbody class="fair-item" data-sort-name="…" data-sort-total="7" data-sort-b-morning="3" …>
      <tr class="fair-row [drillable] [fair-row--locked]" [tabindex="0" data-drill-href="/Admin/Analytics?…"]>   ← full page, drillable group rows only
        <th scope="row">
          PERSON row with Details (Shifts):  <button type="button" class="fair-expand" aria-expanded="false" aria-controls="fair-detail-{tableId}-{domId}">…name…</button>
          PERSON row without Details (Chores / On-call):  <span>…name…</span>
          GROUP row (drillable):  <a href="…" [data-justice-fragment-link]>…name…</a>   ← data-justice-fragment-link only in the drawer
          GROUP row (locked):     <span>…name…</span>
          <span class="fair-tag">{desk}</span> [<span class="fair-lock" aria-hidden="true">🔒</span><span class="visually-hidden">{Justice_LockBadge_Aria}</span>]
        </th>
        <td class="fair-total">
          <span class="fair-bar" aria-hidden="true" style="--done:42.5;--plan:7.1;--avg:38.0">
            <span class="fair-bar__done"></span><span class="fair-bar__plan"></span><span class="fair-bar__avg"></span></span>
          <span class="fair-num" dir="ltr">9 = 6 + 3</span>
          <span class="visually-hidden">{Justice_TotalCell_Aria: "9 in total: 6 done, 3 planned"}</span>
          [<span class="fair-chip fair-chip--over"><span aria-hidden="true">▲</span> <span dir="ltr">+3</span><span class="visually-hidden">{Justice_Chip_Over_Aria}</span></span>]
        </td>
        [compare mode: <td class="fair-then" dir="ltr">7</td><td class="fair-change" dir="ltr">+2</td>]
        [group tables: <td class="fair-people" dir="ltr">12</td> … <td class="fair-perperson" dir="ltr">2.5</td>]
        <td class="fair-expected" dir="ltr">6.3</td>
        <td class="fair-diff" dir="ltr">+2.7</td>
        <td class="fair-pct" dir="ltr">+43%</td>
        <td class="fair-col--breakdown fair-cell [fair-cell--over]"><span dir="ltr">3</span> [glyph]</td> …
      </tr>
      <tr id="fair-detail-{tableId}-{domId}" class="fair-detail" hidden><td colspan="N">{breakdown list + shift-type names ×count}</td></tr>
    </tbody>
    <tbody class="fair-notcounted" data-collapsed="true|false">
      <tr class="fair-divider"><th colspan="N" scope="rowgroup">
        <button type="button" class="fair-toggle" aria-expanded="…" aria-controls="…">⊘ {Not doing chores (n) · not in the average}</button></th></tr>
      <tr class="fair-row fair-row--muted" [hidden]><th scope="row">⊘ {name} <span class="fair-muted-label">{label}</span></th><td>—</td>…</tr>
    </tbody>
  </table>
  </div>
</section>
```

- **Inline style values:** numbers formatted with `CultureInfo.InvariantCulture`, 0–100, one decimal. They are the only inline styles; `style=` attributes are already used across the app.
- **Fragment root:** the outermost element of `_JusticeTabs` carries:
  - `data-justice-fragment-root`;
  - `data-fair-tab`;
  - `data-fair-from` / `data-fair-to` (`yyyy-MM-dd`);
  - on Shifts, `data-fair-jt` (empty on Tech).
- Each numeric `<td>` has `data-fair-col="total|then|change|people|perperson|expected|diff|pct|b-morning…"` so markup tests can read exact values by column without parsing layout.
- **Drill (Chores group rows and Shifts desk rows are drillable):**
  - every drill target is a **real `<a href>` in the name cell**, so it works by keyboard and without JS;
  - full page: the row also gets `tr.drillable[data-drill-href]` with the same URL, so `justice.js`'s existing handler makes the whole row clickable. A click on the `<a>` itself is the link's own, because `a` is in `DRILL_INNER_SELECTOR`.
  - drawer: the `<a>` carries `data-justice-fragment-link` and the row gets **no** `drillable` class, so only `justice-panel.js` handles it;
  - locked rows: `fair-row--locked`, a plain `<span>` name, no href, no tabindex.
- **Person rows are never drillable.** Shifts **desk** rows are drillable **and** have an expand `<button>` (their per-type details) placed in the Total cell, not the name cell. The drill handler's "click inside a button is not a drill" rule (`justice.js:561-562`) means: a click on the expand button expands, a click on the name `<a>` follows the link, a click anywhere else on the row drills. Pin all three with a `justice-drill-row.test.js`-style Node test in B2.
- **Sorting:**
  - `justice.js` sorts the `tbody.fair-item` blocks inside one table (detail rows move with their row); in compact mode it sorts `li.fair-crow` inside the `ol`. Sort keys come from `data-sort-*` (raw invariant numbers: `total`, `diff`, `pct`, `then`, `change`, `perperson`, `people`, buckets), never from the displayed text;
  - it toggles `aria-sort` on the active `th` and resets the others;
  - `tbody.fair-notcounted` is never reordered.
- **Expand:** toggles `hidden` on the detail row and `aria-expanded` on the button.
- **Auto-submit:** only `form[data-fair-autosubmit]` (full page only) submits on `change`, with a visible submit button for no-JS. The drawer's forms never carry that attribute; they use `[data-justice-fragment-select]` instead (§5.1), and the `justice.js` handler also returns early for any form inside `.justice-drawer`. Without this, loading `justice.js` on the calendar pages (B5) would navigate the calendar away.
- **All new `justice.js` handlers (sort, expand, not-counted toggle, auto-submit) are delegated on `document`**, not bound per element at load time. The fragment arrives after load, and the Node fake DOM (`tests/js/helpers/page_dom.js:9-12`) dispatches only to listeners on the target's ancestors, `document` and `window`.
- **`[hidden]` must win:** add `.justice-tabs [hidden] { display: none !important; }` to `justice-tabs.css` (detail rows and the collapsed not-counted rows live outside `.justice-drawer` on the full page; the F4 rule in `justice-panel.css` covers only the drawer).

### 5.4 a11y, RTL, tokens
- **Keyboard:** sort buttons, expand buttons, toggle buttons, drill links, and (full page) drill rows (`tabindex=0`, Enter / Space; existing handler) are all keyboard-operable.
- **Focus:** a visible focus ring from global button styles.
- **Bar:** `aria-hidden`; its meaning is repeated in visually-hidden text.
- **Chips:** glyph + number + hidden text, so meaning never relies on colour.
- **RTL:**
  - only logical properties (`inset-inline-start` for the average tick and the planned segment, `margin-inline-*`, `padding-inline-*`, `border-inline-*`, `text-align: start`);
  - the bar is a flex row, so in RTL it grows from the right;
  - numbers, chips and dates carry `dir="ltr"`;
  - Hebrew sentences put names inside `<bdi>`.
- **Tokens** (all verified, light and dark):
  - bar done fill `--info`; planned `1px dashed var(--info)` with transparent fill; average tick `2px` `--text`;
  - over chip `background: var(--warning-soft); color: var(--text)`; under chip `background: var(--info-soft); color: var(--text)`; `1px solid var(--border)`;
  - the same tints for breakdown cells;
  - greyed / locked rows `color: var(--text-muted)`, **no `opacity`**;
  - `--warning` is never text.
- **Contrast** is checked by tests (§7, B2 `JusticeTabsContrastTests`, built with the same AA helpers as `JusticeLockedRowDimTests`):
  - text carriers must pass AA in both themes;
  - by hand: `--text-muted` #64748B on #FFFFFF ≈ 4.8:1; #94A3B8 on #1A2332 dark ≈ 6:1. The test is the authority.
- **Colours:** no stored colour (`OnDutyTypeConfig.Color`, shift-type `RowColor`) is rendered, so no new colour input exists.

### 5.5 Users page UI (B4)
- A new column after `Users_DoesChores` (`Users.cshtml:930`): `Users_OnCallPool`. The header then has 15 `<th>`.
  - Set the membership expander's `colSpan` (1213) to 15. It says 11 today, which is already wrong.
  - Add a source-scan test that the number of header `<th>` equals that `colSpan`.
- The page's pool states come from **one** `OnCallPool.GetStatesAsync(pageUserIds, knownTypes)` call for the ≤ 50 users on the page (`PageSize`, 136).
  - `UserVM` (`Users.cshtml.cs:96`) gets two new **trailing optional** parameters: `bool IsOfficer = false` (from `u.Rank.IsOfficer()`) and `IReadOnlyList<int>? OnCallPoolTypes = null`. Fill them at both construction sites (795, 834); existing tests compile unchanged.
  - A new page property `IReadOnlyList<DutyTypeRef> KnownDutyTypes { get; private set; } = [];` feeds the dialog's checkboxes and the cell's names.
- The cell shows the pool's duty names (comma-separated) or `Users_OnCallPool_None`, plus an Edit button `.js-edit-oncall-pool` with:
  - `data-user-id`, `data-user-name`;
  - `data-selected` (type values in the pool);
  - `data-officer="1|0"`.
- `<dialog id="onCallPoolDialog">`, rendered once:
  - one checkbox per known type;
  - officer-only types carry `data-officer-only` and the visible text "Officers only";
  - JS disables them when `data-officer="0"`, and posts them with their **current** state (the server ignores them anyway, §6.4 step 3).
- The JS copies `Users.cshtml:1906-1964`:
  - POST `?handler=UserOnCallPool`, JSON `{ userId, typeValues }`, header `RequestVerificationToken`;
  - on success, update the cell text + `Toast`;
  - on error, `window.FeedbackModal.show('error', msg)`.

### 5.6 New resx keys (both files; **grep each first** — on 2026-12-16 none of these exist)

Reused keys (already exist in both files, verified):
- `Justice_Period` (Period | תקופה), `Justice_From` (From | מ-), `Justice_To` (To | עד) for the period controls;
- `Name`, `Total`, `People`, `Molecule`, `Area`, `Week`, `Month`, `Custom`, `Previous`, `Next`, `JobType`;
- `ShiftType_MORNING` / `_AFTERNOON` / `_MIDDLE` / `_NIGHT`;
- `Hakam`, `Lead`;
- `Justice_LockBadge`, `Justice_LockBadge_Aria`, `Justice_LockBadge_Title`;
- `Justice_Done`, `Justice_Planned`, `Justice_PageTitle`, `Justice_ExportCsv`, `Justice_Error_LoadFailed`;
- `Justice_Panel_*` (keep the ones still used), `Nav_Chores`;
- **basis and compare (R9 / R11):** `Justice_FairnessBasis` (Fairness basis | בסיס הוגנות), `Justice_Basis_BySize` (value updated in B1, below), `Justice_Basis_EqualShare` (Equal share | חלק שווה), `Justice_Apply` (Apply | החל). Verified in both files (EN `SharedResources.resx:15675, 15733-15735`; HE `.he-IL.resx:15639, 15697-15699`). `Justice_AB_*` (incl. `Justice_AB_Vs`, EN 15759) are **not** reused (§5.3).

**All resx work lands in B1** (new keys and value updates, both files), so later batches never touch the resx files except Help (B6) and cleanup (B6).

| Key | EN | HE |
|---|---|---|
| Justice_NoScope | You have no molecule or area to view here. | אין לך מולקולה או אזור לצפייה כאן. |
| Justice_Tab_Shifts | Shifts | משמרות |
| Justice_Tab_Chores | Chores | תורנויות |
| Justice_Tab_OnCall | On-call | כוננויות |
| Justice_Tabs_Aria | Justice views | תצוגות צדק |
| Justice_Period_TwoWeeks | Two weeks | שבועיים |
| Justice_Period_Capped | The range was shortened to {0} days. | הטווח קוצר ל־{0} ימים. |
| Justice_Bucket_Other | Other | אחר |
| Justice_Col_Hours | Hours | שעות |
| Justice_Col_Days | Days | ימים |
| Justice_Col_PerPerson | Hours per person | שעות לאדם |
| Justice_Average | Average | ממוצע |
| Justice_Col_AverageDays | Average (days) | ממוצע (ימים) |
| Justice_TotalCell_Aria | {0} in total: {1} done, {2} planned | סה״כ {0}: {1} בוצעו, {2} מתוכננים |
| Justice_Chip_Over_Aria | {0} above the average | {0} מעל הממוצע |
| Justice_Chip_Under_Aria | {0} below the average | {0} מתחת לממוצע |
| Justice_Chip_Over_Group_Aria | {0} above its fair share | {0} מעל החלק ההוגן |
| Justice_Chip_Under_Group_Aria | {0} below its fair share | {0} מתחת לחלק ההוגן |
| Justice_Summary_NoPeople | No one to compare in this view. | אין את מי להשוות בתצוגה זו. |
| Justice_Summary_TooFew | Too few people to compare ({0}). | מעט מדי אנשים להשוואה ({0}). |
| Justice_Summary_Even | Everyone is close to the average ({0}). | כולם קרובים לממוצע ({0}). |
| Justice_Summary_Over | Above the average ({0}): {1}. | מעל הממוצע ({0}): {1}. |
| Justice_Summary_Under | Below the average ({0}): {1}. | מתחת לממוצע ({0}): {1}. |
| Justice_Summary_AndMore | and {0} more | ועוד {0} |
| Justice_Row_Expand_Aria | Show details for {0} | הצגת פירוט עבור {0} |
| Justice_Row_ShiftTypes | Shift types | סוגי משמרות |
| Justice_NoJobType | No job type | ללא סוג עבודה |
| Justice_NotDoingChores | Not doing chores ({0}) · not in the average | לא משתתפים בתורנויות ({0}) · לא נכללים בממוצע |
| Justice_NotDoingChores_Label | Not doing chores | לא משתתף/ת בתורנויות |
| Justice_NoChoreDoers | No one here does chores | אף אחד כאן לא משתתף בתורנויות |
| Justice_NotCounted | Not counted ({0}) · switched off for this duty | לא נספרים ({0}) · הוצאו מהמאגר של כוננות זו |
| Justice_NotCounted_Label | Switched off | הוצא/ה מהמאגר |
| Justice_OnCall_EmptyPool | No one is in the pool for {0} yet. Assigning someone, or ticking them on the Users page, adds them. | עדיין אין אף אחד במאגר של {0}. שיבוץ של מישהו, או סימון בדף המשתמשים, מוסיף אותו. |
| Justice_Level_JobTypes | Job types | סוגי עבודה |
| Justice_Level_Molecules | Molecules | מולקולות |
| Justice_Level_Desks | Desks | דסקים |
| Justice_Breadcrumb_Aria | Where you are | מיקום נוכחי |
| Justice_Breadcrumb_All | All job types | כל סוגי העבודה |
| Justice_Panel_FewestFirst | Fewest vs the average first | הכי מעט ביחס לממוצע — ראשונים |
| Justice_Panel_OutsideAverage | Not counted in this average | לא נכללים בממוצע הזה |
| Justice_Panel_AverageNow | Average {0} → {1} | ממוצע {0} ← {1} |
| Justice_Panel_TotalNow | Total {0} → {1} | סה״כ {0} ← {1} |
| Justice_Panel_AfterThis | after this | אחרי השיבוץ |
| Justice_Panel_FocusOwnArea | Gaps are listed for your own area only. | פערים מוצגים רק עבור האזור שלך. |
| Justice_LockedGroup_Label | {0} people · you can't open this molecule | {0} אנשים · אין לך גישה לפתוח מולקולה זו |
| Justice_Rows_Label | Show | הצגה |
| Justice_Rows_People | People | אנשים |
| Justice_Rows_Desks | Desks | דסקים |
| Justice_Rows_AllDesks | All desks | כל הדסקים |
| Justice_Rows_DeskCaption | People of {0}, compared with the whole molecule | אנשי {0}, בהשוואה למולקולה כולה |
| Justice_NoShiftDoers | No one here does these shifts | אף אחד כאן לא משובץ למשמרות אלה |
| Justice_Basis_BySize_Help | Each group's fair share follows its number of eligible people. | החלק ההוגן של כל קבוצה נקבע לפי מספר האנשים שיכולים לבצע את העבודה בה. |
| Justice_Basis_EqualShare_Help | Each group is expected to carry the same total, whatever its size. | כל קבוצה צפויה לשאת אותו סך, בלי קשר לגודלה. |
| Justice_Basis_PersonNote | Each row is one person, so everyone is compared with the same average. | כל שורה היא אדם אחד, ולכן כולם מושווים לאותו ממוצע. |
| Justice_Col_Eligible | Eligible people | משתתפים |
| Justice_Col_ChoreDoers | Chore-doers | משתתפים בתורנויות |
| Justice_Col_ChoreCount | Chores | מספר תורנויות |
| Justice_Col_PerPersonCount | Per person | לאדם |
| Justice_Col_FairShare | Fair share | חלק הוגן |
| Justice_Col_Difference | Difference | הפרש |
| Justice_Col_Percent | % | % |
| Justice_Col_Then | Then | קודם |
| Justice_Col_Change | Change | שינוי |
| Justice_Col_ThenPerPerson | Then per person | קודם לאדם |
| Justice_SortBy | Sort by | מיון לפי |
| Justice_Compare_Label | Compare with | השוואה עם |
| Justice_Compare_None | No comparison | ללא השוואה |
| Justice_Compare_Previous | Previous period | התקופה הקודמת |
| Justice_Compare_MonthEarlier | Same dates a month earlier | אותם תאריכים חודש קודם |
| Justice_Compare_Custom | Custom dates | תאריכים לבחירה |
| Justice_Compare_Active | Compared with {0}–{1} | בהשוואה ל־{0}–{1} |
| Justice_Compare_Clear | Clear the comparison | ביטול ההשוואה |
| Justice_Compare_AverageCaption | Average then {0} → now {1} | ממוצע קודם {0} ← עכשיו {1} |
| Justice_Compare_FairShareCaption | Fair share then {0} → now {1} | חלק הוגן קודם {0} ← עכשיו {1} |
| Justice_Compare_PerPersonCaption | Per person then {0} → now {1} | לאדם קודם {0} ← עכשיו {1} |
| Justice_Compare_Line | then {0} → now {1} ({2}) | קודם {0} ← עכשיו {1} ({2}) |
| Justice_Compare_LengthNote | The two periods differ in length ({0} vs {1} days); totals are not scaled. | התקופות שונות באורכן ({0} לעומת {1} ימים); הסכומים אינם מותאמים. |
| Justice_Compare_SameGroup | Both periods count today's eligible people. | שתי התקופות סופרות את מי שזמין היום. |
| Justice_Summary_Even_Group | Every group is close to its fair share. | כל הקבוצות קרובות לחלק ההוגן שלהן. |
| Justice_Summary_NoWork | Nothing was done or planned in this period. | לא בוצעה ולא תוכננה עבודה בתקופה זו. |
| Justice_Summary_OneGroup | Only one group here, so there is nothing to compare it with. | יש כאן קבוצה אחת בלבד, ולכן אין למה להשוות אותה. |
| Justice_Summary_Over_Group | Above their fair share: {0}. | מעל החלק ההוגן: {0}. |
| Justice_Summary_Under_Group | Below their fair share: {0}. | מתחת לחלק ההוגן: {0}. |
| Justice_Short_Avg | avg {0} | ממוצע {0} |
| Justice_Short_FairShare | fair share {0} | חלק הוגן {0} |
| Justice_Short_Each | {0} each | {0} לאדם |
| Justice_Short_People | {0} people | {0} אנשים |
| Justice_Short_Days | {0} days | {0} ימים |
| Justice_Short_Chores | ({0} chores) | ({0} תורנויות) |
| Users_OnCallPool | On-call pool | מאגר כוננות |
| Users_OnCallPool_Hint | Who is counted for each duty type. Assigning a duty adds the person automatically. | מי נספר בכל סוג כוננות. שיבוץ לכוננות מוסיף את האדם אוטומטית. |
| Users_OnCallPool_Title | On-call pool for {0} | מאגר כוננות עבור {0} |
| Users_OnCallPool_None | Not in any pool | לא בשום מאגר |
| Users_OnCallPool_OfficerOnly | Officers only | לקצינים בלבד |
| Users_OnCallPool_Saved | On-call pool updated for {0} | מאגר הכוננות עודכן עבור {0} |
| Error_OnCallPool_OfficerOnly | {0} is for officers only. | {0} מיועד לקצינים בלבד. |
| Error_OnCallPool_UnknownType | Unknown duty type. | סוג כוננות לא מוכר. |
| AuditAction_OnCallPoolChanged | On-call pool changed | מאגר הכוננות שונה |
| Help_Cal_Justice_Q / _A | (B6; text in §9.4) | |
| Help_Admin_Justice_Q / _A | (B6) | |
| Help_Admin_OnCallPool_Q / _A | (B6) | |

- **JS-read keys (`justice-panel.js`, through `loc()`):**
  - only `Justice_Panel_FewestFirst`, `Justice_Panel_OutsideAverage`, `Justice_Panel_AfterThis` are new. Add them to `_LocalizationScript.cshtml` (list at 328-343) in B5. `JsLocalizationAllowlistTests` fails otherwise.
  - `Justice_Panel_TotalNow` / `_AverageNow` are used **server-side** to build `totalText` / `averageText` (§4.9). They are not JS keys.
  - In B5, remove the `_LocalizationScript` entries whose last `loc()` reader the B5 JS rewrite deleted (e.g. `Justice_Panel_Spread`, `_Better`, `_Worse`, `_Unchanged`; grep the new JS to be sure).
  - The resx values themselves go in B6, only if grep finds no other reader.
- **Values to update** (existing keys, both files, B1):
  - `Justice_Panel_NoHolesChores` and `Justice_Panel_NoHolesOnDuty` (§4.8);
  - `Justice_Subtitle` → "Who is above or below the average of the people who could do the work." | "מי מעל או מתחת לממוצע של מי שיכלו לבצע את העבודה." (today: "Decision support for fairer assignments…", `SharedResources.resx:15650`);
  - `Justice_LockBadge_Title` → "You can't open this molecule or desk." | "אין לך גישה לפתוח מולקולה או דסק זה." (today: "…locked to molecule-level — user breakdown unavailable.", 15789);
  - `Justice_Basis_BySize` → "By size" | "לפי גודל" (today "By team size" | "לפי גודל צוות", EN 15734, HE 15698), so the control, Help and release notes use one name.
- **Hebrew arrows:** every new key with a then → now arrow (`Justice_Compare_*` captions and line, `Justice_Panel_AverageNow`, `Justice_Panel_TotalNow`) uses "←" (U+2190) in Hebrew: arrows are not mirrored by the bidi algorithm, so in a right-to-left sentence "←" is the one that points from "then" to "now". `ResxJusticeKeysTests` checks all of them (no Hebrew value of a new key contains "→").
- **Where the less obvious keys are used:** `Justice_Level_JobTypes` / `_Molecules` / `_Desks` = the Chores table title of each group level (`FairnessTable.Title.ResourceKey`); `Justice_Col_AverageDays` = the On-call "Average" header; `Justice_Chip_*_Group_Aria` = the chip's hidden text on group rows (the person-row keys say "average"); `Justice_Compare_SameGroup` = the line under a compared table's caption (§5.3); `AuditAction_OnCallPoolChanged` = the audit label of the Users-page write (§6.4; added to `AuditCoverageLabelsTests.NewActions`, §7.7 B4).
- **Arrows and numbers in Hebrew:** each number inside a compare line is wrapped in `<span dir="ltr">` by the partial (the `{0}`/`{1}`/`{2}` values are inserted already wrapped, then the whole string is `Html.Raw` of encoded parts — never raw user text). A he-IL render test pins the order "קודם 9 ← עכשיו 12 (+3)".
- **CSV text is English constants**, as today's export: headers, the `Tab` value ("Shifts" / "Chores" / "On-call"), built-in duty names ("Hakam" / "Lead"), custom duty `NameEn` (fallback `NameHe`), "Yes" / "No". The CSV never goes through the localizer, so tests with a mocked localizer still produce real text.
- **Test scope:** `ResxJusticeKeysTests` checks the keys of this table except the `Help_*` rows (those are pinned by `HelpPagesContentTests`, B6). `LocalizationDriftTests` also checks EN/HE placeholder parity of the `{0}` / `{1}` keys; the table above already matches.
- **resx cleanup (B6):**
  - delete only `Justice_*` keys whose last reader was deleted, proven by grep over `Pages/`, `Services/`, `wwwroot/js/` and `ShiftManager.Tests/`;
  - the same set from both files (parity tests);
  - never touch `Grant_EditJusticeTargets*` (grant 134 is still seeded).

## 6. Security

### 6.1 Grants
- **No new grant.** `ViewJusticeTable` (133) gates the page (`[Authorize(Policy="Grant:ViewJusticeTable")]`), the fragment handler (same page), the drawer trigger (`<require-grant>`), every per-tab scope check, and the host helper handlers (unchanged gates). Nav stays at `Services/Navigation/NavRegistry.cs:114`.
- **`EditJusticeTargets` (134): recommend leaving it dormant.**
  - It stays seeded and mapped; only its disabled button goes away.
  - Deprecating it now (the `AssignShiftsCollapse` self-heal pattern, `Program.cs:991`) would change role-template mappings and the pinned counts (`RoleTemplateAutoGrantTests.cs:186-200`) for no user benefit.
  - It can be deprecated later in a grant-housekeeping change.
- **`JusticeTarget`:** keep the table, DbSet and config (no destructive migration; user delete still touches it). Stop reading it in B6.

### 6.2 Scope gates (`AnalyticsModel`, reused by `OnGetAsync`, `OnGetFragmentAsync` and `OnGetExportCsvAsync`)
- **Shifts:**
  - read: `mol ∈ GetAccessibleMoleculeIdsForGrantAsync(viewer, "ViewJusticeTable")`, the existing Molecule rule (521-534);
  - `jt` must be in the molecule's job-type list, else it falls back to the default (as at `Shifts.cshtml.cs:279-284`);
  - person rows are terminal, the same exposure as today's `UsersInMolecule` level and the calendar roster.
  - **Desks mode (`rows=desks`):** the same read gate; `FairnessAccess.DrillableCompanyIds` = accessible `ViewJusticeTable` desks ∩ `DesksOfMolecule(mol)` (today's `CompaniesInMolecule` drill set, `Analytics.cshtml.cs:613-627`). Desk rows outside it are 🔒 with numbers and no link.
  - **Desk drill (`rows=people&desk={id}`):** `desk` must be in `DesksOfMolecule(mol)` **and** in `DrillableCompanyIds`, else `Forbid()` — on the page, the fragment and the CSV alike. A hand-typed `desk` of another molecule, an HQ / test desk, or a desk the viewer cannot drill is a 403, never an empty table that hints at existence.
  - `rows` other than `people|desks` → People (`FairnessTokens`; never an exception).
- **Basis:** `basis` only changes arithmetic; it is not a scope input. An unknown value (e.g. `basis=7`, `basis=x`) → BySize (`FairnessTokens`) before it reaches the service.
- **Malformed or extreme parameters** never produce a 500: unknown `tab` / `period` / `host` → defaults; `from=0001-01-01` / `9999-12-31` (main or compare) → resolved without overflow (§4.5); negative or zero ids (`mol=0`, `desk=-1`, `cjt=-5`, `fmol=-1`) → the gate's normal answer (403 for a scope id, empty level for `cjt`, no focus list for `fmol`). Pinned by `AnalyticsParameterFuzzTests` (§7.7 B5).
- **Compare (R11):** `cmp` / `cmpFrom` / `cmpTo` only choose a second date range. The **same** scope, the same `FairnessAccess` and the same gates are used for both builds (§4.2 façade), so a compare period can never show a row, a name or a desk the current period would not. The compare range is capped at 92 days like the main one, so it cannot be used to make the server count an unbounded range.
- **Chores:**
  - read: area reachable = contains an accessible molecule (535-543);
  - `cmol` must be in the area **and** `CanDrill(Molecule)` (573-577);
  - `cdesk` must be in `cmol` **and** `CanDrill(Company)` (568-572);
  - a mismatch → `Forbid()` (as at 182-186);
  - `cjt` is an int ≥ 0 and needs no check: an unknown id gives an empty level, and the read gate already covers the area; `cjt=0` is "No job type" (`HasValue`, never `> 0`); a negative `cjt` is treated as absent;
  - `FairnessAccess` = (accessible molecules ∩ area molecules, accessible companies ∩ area desks), like `ComputeDrillableChildIdsAsync`.
- **On-call (fixes the review BLOCKER):**
  - read = area reachable (as today, `OnCall.cshtml.cs:714-718`);
  - names are A5-gated (§4.7, on-call step 5) with `FairnessAccess.AllPeopleVisible = OnCallCalendarAccess.GetViewableAreaIdsAsync(db, grants, viewer).Contains(area)`;
  - `DrillableMoleculeIds` = accessible `ViewJusticeTable` molecules of the area;
  - so a person is named only if the On-call calendar already shows the viewer that area, or the viewer could already drill into the person's molecule on today's Analytics page;
  - everyone else is a 🔒 per-molecule aggregate that still counts in the average.
- **Shifts:** the exposure is unchanged from today's `UsersInMolecule` level (§1 non-goals).
- **Focus list (drawer):**
  - shown only when `tab == JusticeUrls.TabOfHost(host)` (`onduty` → OnCall);
  - `fmol` must pass the molecule read gate (`fmol ∈ accessible ViewJusticeTable molecules`), else no list;
  - on-call additionally needs `fmol`'s area == `area` (§4.8).
- **Read vs drill (A5):**
  - locked rows render name + value + 🔒 with no href and no tabindex;
  - the drill gate is enforced server-side on every request, so links are never the only guard.
- **Export (fixes 262-265):** the export applies the **same** read **and** drill gates as the view (one resolver, §5.1), including the Desks-mode `desk` check and the compare state. It exports exactly the rows the view shows:
  - Desks mode, Chores group levels and On-call: a 🔒 desk or molecule row is exported as its aggregate row only (`Locked = Yes`), never with names under it;
  - **Shifts People mode lists every pool member of the molecule, including people whose home desk is 🔒 in Desks mode** — exactly what the page shows (today's `UsersInMolecule` exposure, §1 non-goals; only a hand-made single-desk grant sees this). The negative tests pin both sides explicitly (§7.7 B5), so a later narrowing is a deliberate change, not an accident.

### 6.3 Host helper handlers (B5)
- Keep every existing gate and IDOR check:
  - molecule gate;
  - instance re-verification (`Shifts.cshtml.cs:1736-1780` region);
  - target-user molecule check (`Chores.cshtml.cs:930-947`);
  - `TryParseRowId`;
  - on-call molecule derived from the caller's company (`OnCall.cshtml.cs:776-780` comment).
- Only the scope object passed to the service changes (`HoleSelector` 4.9).
- **Period:**
  - the eligibility and preview handlers take optional `from` / `to` (`DateOnly?`), sent by the drawer from the fragment root (§5.2);
  - they are sanitized with `FairnessPeriods.Resolve(Custom, from, to, today)` (92-day cap);
  - if either is missing, use the page's own `CalculateDateRange()` (local `DateTime.Today`, `HelperUrl` carries `ViewMode` and `Start`);
  - the period only shapes the numbers, never access, so it needs no scope check;
  - this removes the UTC bug at all four sites: `ResolveJusticePeriod` at `Shifts.cshtml.cs:1688`, `Chores.cshtml.cs:1035`, `OnCall.cshtml.cs:899`, and the inline one at `OnCall.cshtml.cs:720-724`.
- **Shifts preview:** resolve the instance and its ShiftType's `JobTypeId` exactly like eligibility (1782-1787) instead of `JobTypeId: null` (1872), so preview and eligibility fill `HoleSelector` the same way (§4.9 table).
  - The bound `JobTypeId` (sent by the drawer from `data-fair-jt`) is the calendar's job type. It is used **only** for `GroupJobTypeId` when the shift type has no job type, and only if it is in `JobTypesOfMolecule(MoleculeId)`; otherwise null. It never changes reach.
- **Chores:** `HoleSelector.TargetUserId` = the parsed `user-N` and `CompanyId` = the target's desk, as today (930-947, 961-969). The JSON keeps `targetUserId`.
- **On-call:** if the caller's active-desk molecule's area ≠ the page's `AreaId`, return `{ error = "other_area" }`. The JS already treats any `error` as "back to the main view" (`justice-panel.js:317-320`), and the focus note explains it (§4.8). Otherwise rank against the area pool.
- The chore preview accepts an optional `choreTypeId`. It must belong to the page's molecule (`ChoreTypes` molecule check), else it is ignored and the default weight is used.

### 6.4 Users page POST (IDOR)
`OnPostUserOnCallPoolAsync([FromBody] UserOnCallPoolRequest? request)` where `UserOnCallPoolRequest { int UserId; List<int>? TypeValues }`:
0. `request == null || request.UserId <= 0` → 400. The pattern it copies (2090-2118) dereferences the body without a check; do not copy that. Dedupe `TypeValues`; null means an empty list.
1. `AuthorizeUserEditAsync(request.UserId)`. On failure → JSON 403 (as at 2092-2094).
2. Known = `OnCallPool.KnownTypesAsync` (the same set `IsValidDutyTypeAsync` accepts: built-ins plus active configs). Any requested value not known → 400 with `Error_OnCallPool_UnknownType`.
3. Officer-only types for a non-officer target (`!target.Rank.IsOfficer()`):
   - desired := the **current** derived state (no change either way), so a disabled checkbox can neither add nor silently remove a membership;
   - only a request that would **add** one (currently out, requested in) → 400 with `Error_OnCallPool_OfficerOnly`.
4. Desired = for every other known type, `TypeValues.Contains(t)`. `OnCallPool.SetAsync` writes only the changes (`SetAt = UtcNow`, `SetByUserId = caller`). Save.
5. Audit with the named-argument overload used at `Users.cshtml.cs:2106-2111` (`AuditLogService.cs:44`): `LogUserActionAsync(userId: currentUserId, action: "OnCallPoolChanged", entityType: "User", entityId: target.Id, description: $"Set on-call pool for {name}: Hakam:On, Lead:Off")`.
6. JSON `{ success = true, types = [...] }`.

- The antiforgery token is required: Razor Pages validate it by default on POST, and the request carries the header like the chore-categories call.
- **D1 settled (owner, 2026-12-16): the existing user-edit gate** (`AuthorizeUserEditAsync`) and nothing wider. No `IOnDutyService` is added to `UsersModel`, so the `UsersModel` constructor does not change.

### 6.5 IgnoreQueryFilters, injection, misc
- Every new `IgnoreQueryFilters()` gets `// SECURITY-AUDITED: SAFE — <bound>`. Bounds by site:
  - molecule / area loaded by an id that already passed the grant gate;
  - users bounded by desks of that scope;
  - assignments, chores and duties bounded by that roster.
- **CSV:** every text field (names, desk, job type, duty type, path) goes through `CsvSafe.Field` via `AnalyticsModel.CsvText` (338). Numbers use `InvariantCulture`. UTF-8 BOM is kept.
- **XSS:**
  - the fragment is Razor-encoded HTML inserted with `innerHTML`; no scripts are in it, and none would run;
  - helper JSON strings still pass `escape()` in JS;
  - server-formatted labels in JSON are plain text.
- **Load:** custom range ≤ 92 days, compare range ≤ 92 days, so one request counts at most 2 × 92 days; one query per concern (no N+1); names resolved once per distinct shift type; the compare build reuses no tracked entities (`AsNoTracking` reads), so it doubles the time, not the memory held.

## 7. Test strategy

### 7.1 Layers (what each layer proves, and what it cannot)

| # | Layer | Tool / location | Proves | Cannot prove (covered by) |
|---|---|---|---|---|
| L1 | Pure unit | xUnit, `ShiftManager.Tests/UnitTests/Services/Justice/` | bucketing, average, basis, flags, formats, periods, compare merge — every golden number (§7.4) | that the DB rows reach the maths (L2) |
| L2 | Service on **real SQLite** | xUnit + `SqliteConnection("DataSource=:memory:")` + `EnsureCreated` (the existing fixture style; never `UseInMemoryDatabase`, memory "EF→SQLite gotchas") | who is counted, which rows, done/planned at local today, A5 sets, query budget, golden datasets end-to-end | markup (L3) |
| L3 | Page model + Razor markup | xUnit, `RazorPartialRenderer` collection (anonymous), page models built like the existing Analytics tests | exact numbers in the right `data-fair-col` cells, controls, links, gates, CSV text | real browser layout, JS (L4, L6) |
| L4 | Node JS | `node --test tests/js/` on `tests/js/helpers/page_dom.js` (no HTML parser; fetch stub never resolves — override `page.win.fetch`) | sort, expand, drill vs expand clicks, drawer fragment loading, helper URLs | real CSS / layout (L6) |
| L5 | Migration | xUnit on a **file** copy of `PreP008DatabaseTemplate` (pattern `DeskHiddenShiftTypeMigrationTests.cs:49-80`), plus the manual owner-copy check (§7.8) | additive only; old rows byte-identical; snapshot = model | — |
| L6 | Authorization negatives | xUnit page-model tests (L3 style) with a mocked `IGrantService` | every forbidden read / drill / IDOR returns 403 / 400 and writes nothing | — |
| L7 | e2e browser | Playwright, `tests/e2e/notes-excel`, **lanes 2–5 only**, `-Lane N` on every command | the whole flow in he-IL and en, RTL, 380 px drawer, CSV download, existing p0 flows unchanged | — |
| L8 | Owner walkthrough | the owner, on a spare lane (§10.4) | "the numbers make sense to me" | — |

**Rules for every batch** (from `08_HANDOFF_PLANNED_LATER.md`):
- RED first: the batch's new tests are committed failing (or not compiling against stubs) **before** the code; the batch report quotes the RED run.
- Release build, then `dotnet test -c Release --no-build -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1` (the serialized form `11_PLAN_COLOURS_AUDIT_TAB_GAPS.md:67` also uses), then `node --test tests/js/`.
- **Check the count**, not only "passed": a stale assembly can pass (memory: four-task update). The count must equal §7.3's "after" for that batch, or the report lists every extra case by name.
- Real SQLite for every new query.
- Culture-sensitive tests set `CultureInfo.CurrentCulture` **and** `CurrentUICulture` and restore both (`try/finally`).
- `TimeProvider` is a fixed clock in every test that touches "today"; no test reads the real clock. The test project does **not** reference `Microsoft.Extensions.TimeProvider.Testing` (`ShiftManager.Tests.csproj:13-20`), so B1 adds `ShiftManager.Tests/Helpers/FixedClock.cs` — a public copy of the private `FixedClock : TimeProvider` in `AnalyticsDefaultPeriodTests.cs:58-71` (fixed `GetUtcNow`, custom-offset `LocalTimeZone`) — and every new test uses it. No package is added.
- The host calendar page models have **no** `TimeProvider` (`Shifts.cshtml.cs:470` reads `DateTime.Today`); their period fallback is tested by equality with the page's own `CalculateDateRange()`, plus a source scan, not by a clock edge (§7.7 B5).
- No test prints `SM_TEST_PWD` or any password; e2e uses the env var only.

### 7.2 RED-first order inside each batch
1. **B1:** golden pure tests first (`ShiftBucketsTests`, `FairnessMathTests`, `GroupBasisTests`, `FairnessFormatTests`, `FairnessPeriodsTests`, `FairnessCompareMergeTests`, `FairnessTokensTests`) → then `JusticeScopeRulesTests` → façade / stub tests → `ResxJusticeKeysTests`. Code follows in the same order.
2. **B2:** `JusticeUrlsTests` → `JusticeTableRenderTests` → `JusticeTabsRenderTests` → contrast / CSS-source tests → Node `justice-table.test.js`.
3. **B3:** `JobTypesOfMoleculeTests` (green on today's code first: a pure refactor guard) → `GoldenShiftsChoresTests` → `ShiftsFairnessBuilderTests` → `ShiftsDesksModeTests` → `ChoresFairnessBuilderTests` → focus tests → query budget.
4. **B4:** `UserOnDutyPoolMigrationTests` + `UserOnDutyPoolUpgradeDataTests` → schema → `OnCallPoolTests` → `GoldenOnCallTests` → builder → focus → Users handler (negatives first) → markup.
5. **B5:** `JusticeReachTests` (**green against today's code first**, then the mechanical `HoleSelector` edit) → `AnalyticsAuthorizationNegativeTests` → `AnalyticsQueryParityTests` + `AnalyticsParameterFuzzTests` → `AnalyticsTabsPageTests` → CSV / export tests → `JusticeHostClockSourceTests` → host handler tests → markup scans → Node `justice-panel-fragment.test.js` → performance test → e2e.
6. **B6:** `JusticeRetiredCodeTests` (RED: still finds the old members) → deletions → Help tests → release notes.

### 7.3 Test counts: before → after

**Baseline.** D30 in `06_CONTROLLER_DECISIONS.md:40`: **9638/9638** xUnit on 6.2.1 (`59bdf44`). Node: **1520** is the last recorded figure (6.2.0, `release/RELEASE_NOTES_PLAYTEST.en.md:62`); no later Node count is recorded. Static check of the test project on 2026-12-16 (grep, not a run): 5149 `[Fact]` + 2765 `[InlineData]` rows = 7914 fixed cases, plus 122 `[MemberData]`/`[ClassData]` sources that expand at run time — consistent with 9638, but only a run is authoritative. **B0 (before B1, no code):** Release build + the serialized run + Node on the `notes-excel` tip; record both numbers in the batch log. If another plan (e.g. `11_PLAN_COLOURS_AUDIT_TAB_GAPS.md`) merges first, the baseline moves and the deltas below still apply.

No existing data-driven test grows with the new keys or partials (checked: the only file-enumerating theory source, `AnnotationEndpointsCsrfGuardTests.cs:39-47`, reads `Pages/Api/Calendar/Annotations` only; `StoredColorRazorGuardTests.cs:214` enumerates `*.cshtml` inside one fact). So the deltas below are exact.

| Batch | New xUnit cases (minimum) | Deleted | Net xUnit | Running total | Node |
|---|---|---|---|---|---|
| B0 | — | — | 0 | **9638** | 1520 |
| B1 | 181 | 0 | +181 | 9819 | 1520 |
| B2 | 114 | 0 | +114 | 9933 | +12 → 1532 |
| B3 | 94 | 2 (two stub files) | +92 | 10025 | 1532 |
| B4 | 70 (incl. +1 audit label, +1 user delete) | 1 (last stub file) | +69 | 10094 | 1532 |
| B5 | 121 (incl. +10 export, +2 presets in kept files) | 20 | +101 | 10195 | +15 → 1547 |
| B6 | 4 | 93 (old `Justice*` service tests) | −89 | **10106** | 1547 |

Net: +468 xUnit (9638 → **10106**), +27 Node (1520 → **1547**). The test-design review (§12) added 83 xUnit and 3 Node cases to the first draft's 10023 / 1544.

- Per-file minimums are in §7.7. A batch may add cases; it may not drop one without a named reason in the report. **An unexplained difference is a stop sign** (stale DLL, a lost file, or a theory that silently lost rows).
- B2 ∥ B3 ∥ B4 merge in any order; the running total is order-independent at the end of B4 (10094). They share **no** test file: B1 creates three one-case stub files (`ShiftsBuilderStubTests`, `ChoresBuilderStubTests`, `OnCallBuilderStubTests`); B3 deletes the first two, B4 the third; B3 owns `ShiftsChoresQueryBudgetTests`, B4 owns `OnCallQueryBudgetTests`. (One file edited by two parallel batches would give a modify / delete merge conflict.)
- **Names, not only numbers:** each batch report also lists the new test names (`dotnet test --list-tests` before and after, diffed) against §7.7, so a swapped or renamed case is visible even when the total matches.
- Old-service deletions (B6, 93): 107 cases in `UnitTests/Services/Justice*` (§2.5) − 10 `JusticeAuthorizationTests` kept − 4 `JusticeServiceChoreOnDutyEligibilityTests` already replaced in B5.

### 7.4 Golden datasets (hand-computed; each is one or more named tests)

Fixed dates. "Today" = **Wed 2026-12-16** (local) unless stated. Format rules: §4.4 table; one-decimal values are rounded `MidpointRounding.AwayFromZero` **before** formatting.

**G1 — Shift-span bucketing** (`ShiftBucketsTests`, L1): the 29 rows of the §4.3 table, which already include wrap (`22:00–06:00` Night, `19:00–07:00` Night), end 00:00 (`16:00–00:00` Afternoon, `12:00–00:00` Afternoon), 23:59 (`00:00–23:59` Other, `23:00–23:59` Afternoon, `16:00–23:59` Afternoon), all-day (`08:00–08:00` Other) and ties (`04:00–12:00`, `20:00–04:00`, `23:30–00:30` → Other). Every row was traced by hand through §4.3 rules 1–7.

**G2 — Average and flag rule at 3 and 4 people** (`FairnessMathTests` + `GoldenShiftsChoresTests.People*`, L1 + L2; unit = shifts):

| Set | Totals | Avg | Per row: difference · % · flag |
|---|---|---|---|
| G2a (4 people) | 10, 6, 4, 4 | 6.0 | +4.0 · +67% · ▲ ; 0.0 · 0% · — ; −2.0 · −33% · ▼ ; −2.0 · −33% · ▼ |
| G2b (4, exact edge) | 10, 8, 8, 6 | 8.0 | +2.0 · +25% · ▲ (2 = 25% of 8 and = 2 units) ; 0 ; 0 ; −2.0 · −25% · ▼ |
| G2c (4, under the floor) | 5, 3, 3, 3 | 3.5 | +1.5 · +43% · — (≥ 25% but < 2 units) ; −0.5 · −14% · — ×3 |
| G2d (3 people) | 10, 6, 2 | 6.0 | +4.0 · +67% · — ; 0.0 · 0% · — ; −4.0 · −67% · — ; summary "Too few people to compare (3)." — numbers still printed |

Sentences (en-US): G2a "Above the average (6.0): Dana (+4)." + "Below the average (6.0): Avi (−2), Noa (−2)."; G2c "Everyone is close to the average (3.5)."

**G2e — person cells** (`FairnessMathTests`, L1; the G2a people with Morning counts 6, 3, 1, 2): cell average 12 ÷ 4 = 3.0. Morning: Dana +3.0 · +100% · ▲; second 0.0 · 0% · —; third −2.0 · −67% · ▼; fourth −1.0 · −33% · — (1 < the 2-shift floor). Proves the cell average divides by `CountedPeople`, not by the people with a cell count.

**G3 — By size vs Equal share, a 7-person and a 20-person desk** (`GroupBasisTests` L1 + `GoldenShiftsChoresTests.Desks*` L2; Shifts Desks mode, one molecule, one job type, period Dec 1–31):
- Desk **S**: 7 eligible (DoesShifts + job type), 35 shifts = 30 done + 5 planned (Morning 20, Night 15). **One eligible S person has 0 shifts.** One of S's shifts belongs to an S person but sits on an instance whose `ShiftInstance.CompanyId = L` **and** whose `ShiftAssignment.CompanyId = L` (both provenance stamps point at L; PD-1: still counted at S, the home desk). S also has one **non**-DoesShifts person with 2 shifts (not eligible: not counted anywhere, `People` stays 7).
- Desk **L**: 20 eligible, 73 shifts = 60 done + 13 planned (Morning 50, Night 23). **Two eligible L people have 0 shifts.**
- Traps this data springs (each gives a different number, so the test fails): attribution by either stamp → S 34 / L 74; counting people from assignment rows instead of eligibility → S People 6 (7 if the non-DoesShifts person slips in) / L 18; counting the non-DoesShifts person → S 37 / People 8.
- Level: total 108, 27 people, average 4.0 per person, 2 groups, equal share 54.0.

| Desk | Total cell | Per person | By size: fair share · diff · % · flag | Equal share: fair share · diff · % · flag |
|---|---|---|---|---|
| S | `35 = 30 + 5` | 5.0 | 28.0 · +7.0 · +25% · ▲ (edge: 7 = 25% of 28) | 54.0 · −19.0 · −35% · ▼ |
| L | `73 = 60 + 13` | 3.7 (3.65 rounded away from zero) | 80.0 · −7.0 · −9% (8.75) · — (7 < 25% of 80) | 54.0 · +19.0 · +35% · ▲ |

- Cells, By size: Night S fair share 9.9 (266/27), diff +5.1, +52% ▲; Night L 28.1, −5.1, −18%, —. Morning S 18.1, +1.9, +10%, —; Morning L 51.9, −1.9, −4%, —.
- People mode on the same data: 27 rows, average 4.0; Σ of the people totals = 108 = Σ of the desk totals (regression guard for home-desk attribution).
- **G3b — small desk:** add desk **T**, 3 eligible, 21 shifts (`21 = 18 + 3`, 7.0 per person). Level 129, 30 people, average 4.3, 3 groups, equal share 43.0. T By size: fair share 12.9, diff +8.1, +63% — **no tag** (3 < 4 people), numbers shown. T Equal share: 43.0, −22.0, −51% — no tag.
- **G3c — 0-eligible desk:** desk **Z** with people but none DoesShifts: row greyed "No one here does these shifts", People 0, "—" for fair share / diff / %, not in `GroupsWithPeople` (equal share stays 54.0 in G3).

**G4 — Compare (A/B)** (`FairnessCompareMergeTests` L1, `GoldenShiftsChoresTests.Compare*` L2, `JusticeTableRenderTests.Compare*` L3):
- People, now = G2a (10, 6, 4, 4; avg 6.0); then = (7, 6, 5, 0; avg 4.5). Then / Change per row: 7 / +3; 6 / 0; 5 / −1; 0 / +4. Caption "Average then 4.5 → now 6.0". Flags come from "now" only (same as G2a).
- **G4b — matching by `DomId`, not by order or name** (`FairnessCompareMergeTests`, L1): now p1 "Dana Cohen" 10, p2 "Avi" 6, p3 "Dana Cohen" 4, p4 "Noa" 4; then given **in its own sorted order** p3 9, p2 5, p4 2, p1 0. Expected: p1 then 0 / +10; p2 5 / +1; p3 9 / −5; p4 2 / +2; caption "Average then 4.0 → now 6.0". A zip-by-index or match-by-name bug fails it.
- Desks, now = G3; then = S 28, L 80 (by size: S fair share then 28.0, diff 0). Row S: Then 28, Change +7; L: Then 80, Change −7. Compact line 3 for S: `then 28 → now 35 (+7)`; he-IL: `קודם 28 ← עכשיו 35 (+7)`, each number in its own `dir="ltr"` span.
- Presets (`FairnessPeriodsTests`): Week Dec 13–19 → prev Dec 6–12, month earlier Nov 13–19; Month Dec 1–31 → prev Nov 1–30 (only one option shown); Custom 2027-03-31..2027-04-06 → month earlier 2027-02-28..2027-03-06 (clamped); Custom 2027-03-01..03-31 → month earlier 02-01..02-28, length note "31 vs 28 days"; Custom compare 93 days → capped to 92, `WasCapped`.

**G5 — Not doing chores** (`GoldenShiftsChoresTests.Chores*`, L2; every chore 480 min = 8.0 h; one desk, people level):
- A 16.0 h (2 chores), B 8.0 h (1), C 8.0 h (1), D 0, all DoesChores; E **not** a chore-doer but holds one chore (8.0 h).
- Counted: A–D, Σ 32.0 h, average 8.0 h. A `16.0 = 16.0 + 0.0` (2 chores), +8.0 h, +100%, ▲; D 0.0, −8.0 h, −100%, ▼; B, C 0.0, 0%, —.
- E: greyed under "Not doing chores (1) · not in the average", hours 8.0 shown, "—" for average / difference / %.
- One level up (desk row): People 4 (not 5), hours 32.0 (E's 8.0 h **not** included), per person 8.0, `NotCountedPeople` 1.
- Desk row also: `ItemCount` = **4** chores (A 2 + B 1 + C 1 + D 0; E's chore is not counted). Molecule row and job-type row (the data is one desk, one molecule, one job type): hours 32.0 (not 40.0), People 4, per person 8.0, `ItemCount` 4, `NotCountedPeople` 1. E's own greyed row: 8.0 h, 1 chore. The CSV "Chores" column of the desk row is 4.
- Sentences: "Above the average (8.0h): A (+8h)." + "Below the average (8.0h): D (−8h)." (`ValueText` keeps `.0`; the chip uses `FormatHours`, §4.4).
- **G5c — compare:** then only A has one chore (8.0 h). People: A then 8.0 / change +8.0; B and C 0.0 / +8.0; D 0.0 / 0.0; caption "Average then 2.0 → now 8.0". Desk row: then 8.0, change +24.0, then per person 2.0. E (not counted): then 0.0, change +8.0.
- A waiver holder F (DoesChores, waived one chore type, 1 chore 8.0 h) **is** counted (variant G5b: 5 doers, Σ 40.0 h, avg 8.0).

**G6 — On-call pool** (`GoldenOnCallTests` + `OnCallPoolTests`, L2; type Hakam; period Dec 1–31; today Dec 16):

| Person | Facts | In pool? | Done + planned |
|---|---|---|---|
| P1 | no pool row, never assigned | out (not shown) | — |
| P2 | assigned Dec 10 | in (first assignment) | 1 = 1 + 0 |
| P3 | assigned Dec 20 | in (a future assignment also counts) | 1 = 0 + 1 |
| P4 | assigned Dec 3; switched Off Dec 5 | out → "Switched off" section | 1 = 1 + 0 (shown, not counted) |
| P5 | switched Off Dec 5; assignment **created** Dec 8 for Dec 12 | in (assigned after Off) | 1 = 1 + 0 |
| P6 | assigned Dec 14, then cancelled | out (cancelled only) | — |
| P7 | only a staged draft (`DraftDutyCell.StagedUserIds`, `Models/DraftDutyCell.cs:28`), never committed | out | — |
| P8 | ticked On (Users page), never assigned | in | 0 = 0 + 0 |
| P9 | assigned Dec 16 (today) | in | 1 = 1 + 0 (today counts as done) |
| P10 | assigned Dec 16 and Dec 28 | in | 2 = 1 + 1 |
| P11 | switched Off Dec 5; a duty **dated Dec 20** but **created Dec 3** | out → "Switched off" (the assignment was made before Off) | 1 = 0 + 1 (shown, not counted) |
| P12 | switched Off Dec 5; a duty **dated Dec 2** but **created Dec 8** (entered late) | in (created after Off) | 1 = 1 + 0 |

- P11 and P12 make the rule's column observable: comparing `OnDuty.Date` instead of `CreatedAt` with `SetAt` puts P11 in and P12 out, and the test fails.
- Pool 7 (P2, P3, P5, P8, P9, P10, P12); Σ 7; average 1.0; differences P10 +1.0 (+100%), P8 −1.0 (−100%), the rest 0.0; **no tags** (1 day < the 2-day floor); summary "Everyone is close to the average (1.0)." "Switched off" section: P4 and P11.
- **G6b — compare:** P2 also has two Hakam duties in November (then period Nov 1–30). Then Σ 2 over the same pool of 7, average 0.3 (2 ÷ 7 = 0.29); P2 then 2 / change −1; P10 then 0 / +2; caption "Average then 0.3 → now 1.0".
- Same data under **Lead** (officer-only): none of them is assigned → empty pool text.
- Clock edge (`FixedClock`, local UTC+2, 2026-12-16 00:30 local = 12-15 22:30 UTC): P9's Dec 16 duty is **done**.

**G7 — Exact formats** (`FairnessFormatTests`, en-US and he-IL with a comma-decimal `CurrentCulture`): `9 = 6 + 3`; `12.5 = 8.0 + 4.5`; `6.3`; `+2.7`; `−3.0` (U+2212); `+43%`; `—` for null %; 3.65 → `3.7`; 2.5 → chip `+3`; 90 min → `1.5` (column) and `+1.5h` / `+1.5ש׳` (chip). Digits are always invariant.
- **Midpoints and zero:** `Percent(9, 8)` = 12.5 → `+13%`; `Percent(7, 8)` = −12.5 → `−13%`; 2.25 → `2.3`; −2.25 → `−2.3`; a difference of −0.0167 (a total of 6 against 361 ÷ 60) → `0.0` and `0%`, no sign; the CSV prints `0.0` / `0`, never `-0.0`.
- **Parts rounded on their own:** 20 + 20 minutes → `0.7 = 0.3 + 0.3`.
- **Hours in sentences vs chips:** `ValueText(480 min)` → `8.0h`; chip → `+8h`.

### 7.5 Edge cases (each a named test; layer in brackets)
- **Empty period** (no work, ≥ 4 people) [L2/L3]: zeros, `Expected 0` → no flags, % "—", summary `Justice_Summary_NoWork` "Nothing was done or planned in this period." (new kind `NoWork`, checked before `Even`).
- **Single person** [L1]: average = their total, difference 0, summary TooFew (1).
- **All equal** [L1]: Even, no chips.
- **One group only** (one-desk molecule in Desks mode; one job type at the Chores top level when it is not auto-skipped) [L1/L3]: `GroupsWithPeople = 1` → flags off, summary `Justice_Summary_OneGroup` "Only one group here, so there is nothing to compare it with." (new kind `OneGroup`).
- **Hebrew / RTL names** [L3 + L7]: names inside `<bdi>`; a Hebrew name next to a `dir="ltr"` number keeps the order; sort by name uses the page culture.
- **Very long names** (120 characters, no spaces) [L3 + L7]: full text rendered (no server truncation); the drawer at 380 px has no horizontal scroll (`scrollWidth <= clientWidth` on `.justice-drawer`), CSS `overflow-wrap: anywhere` on the name cell.
- **Names with markup / formula characters** (`<b>`, `<img src=x onerror=alert(1)>`, `=cmd|' /C calc'!A0`) [L3]: HTML-encoded in table cells **and in the summary sentences** (the G2a outlier carries the `<img …>` name: the sentence holds `<bdi>&lt;img src=x onerror=alert(1)&gt;</bdi>` and no `<img`, en-US and he-IL); CSV cell guarded by `CsvSafe.Field`.
- **Duplicate names** (two "Dana Cohen") [L2]: two rows, distinct `DomId`s, both counted.
- **60 people** [L2 + perf, §10.2 W-P]: one table of 60 rows; summary shows 3 names + "and N more"; query budget and time bound hold.
- **0 people in scope** [L1/L3]: NoPeople text, no table body.
- **Compare period with no data** [L1]: every Then 0, Change = now total.
- **Compare = the same dates as now** [L1]: every Change 0.
- **Custom 93 days** (main and compare) [L1/L3]: capped to 92, note shown for each.
- **Leap day** [L1]: Custom 2028-03-29..2028-03-31 → month earlier 2028-02-29..2028-02-29 (Mar 29 − 1 month is Feb 29 exactly; Mar 31 − 1 month clamps to Feb 29), a 1-day range; length note "3 vs 1 days".
- **Unknown tokens and extreme values** (`basis=7`, `rows=9`, `cmp=x`, `period=7`, `tab=9`, `host=zzz`, `from=0001-01-01&period=week`, `from=9999-12-31&period=month`, `cmpFrom=9999-12-31`, `desk=-1`, `cjt=-5`, `mol=0`, `fmol=-1`) [L1 + L3]: defaults or the gate's normal answer, never a 500 (`FairnessTokensTests`, `FairnessPeriodsTests`, `AnalyticsParameterFuzzTests`).
- **`cjt=0` ("No job type")** [L2 + L3]: a person without a job type (P) and one with job type 7 (Q); `cjt=0` lists P's molecule only (People 1), `cjt=7` Q's; every `JusticeUrls` link from that level keeps `cjt=0`.
- **A person with no home desk in the counted desks** (HQ desk) [L2]: not in any table (as today).

### 7.6 Regression guards (must not change)
- **Calendar helper reach:** `JusticeReachTests` (B5) pin today's candidate sets for shifts, chores and on-call before and after the re-base.
- **Existing e2e flows:** `test_p0_07_onduty_scope`, `test_p0_09_assign_scope`, `test_qa02_gaps_l2` (L2-08), `test_ch_chores` pass unchanged (B5 and after B6).
- **Untouched tests stay green unchanged:** `JusticeAuthorizationTests` (10), `AuditCsvSafeTests.TheJusticeExportUsesTheSameGuard` (4), the 8 kept `AnalyticsDefaultPeriodTests`, `tests/js/justice-drill-row.test.js` (10), `RoleTemplateAutoGrantTests` (grants stay at 138; no grant added), `LocalizationDriftTests`, `JsLocalizationAllowlistTests`, `ServedMinifiedDefaultsTests`, `tests/js/minifier-safe-defaults.test.js`, `HelpPagesContentTests` (existing rows).
- **Old links keep working:** `/Admin/Analytics?from=…&to=…`, `…&cmpFrom=…&cmpTo=…`, `…&basis=BySize|EqualShare`, unknown old params ignored (`AnalyticsTabsPageTests.OldLinks*`).
- **Exposure unchanged:** for a fixture with **one job type and no seeded test desk**, People mode shows the same people as today's `UsersInMolecule` (`ShiftsFairnessBuilderTests.People_SameRosterAsUsersInMolecule`, B3, compared with the old service until B6 removes it, then pinned to the proven id list). With several job types or a test desk the new roster is deliberately narrower (job-type cut, test desks out; §1), never wider: the same test also builds a mixed fixture and asserts new ⊆ old.
- **Schema:** the only migration adds one table + its indexes (`UserOnDutyPoolMigrationTests`), `JusticeTargets` rows are untouched (`UserOnDutyPoolUpgradeDataTests` + §7.8).
- **Calendar pages render the same grid:** the host pages' existing render / parity tests (`ShiftsShiftTypeParityTests`, `ChoresRosterParityTests`, `OverviewRosterParityTests`, `OnCallDutyChipTests`) stay green unchanged; only the panel markup changes.
- **No new build warnings** (§10.2 W-W).

### 7.7 Per-batch test lists (minimum case counts in brackets)

All B1 files live in `ShiftManager.Tests/UnitTests/Services/Justice/` (plus the helper `ShiftManager.Tests/Helpers/FixedClock.cs`, §7.1, no cases). Total **181**.

**B1 RED**
- `ShiftBucketsTests.cs` [31]: G1 = the §4.3 table (29 `[InlineData]` rows) + 2 property facts.
- `FairnessMathTests.cs` [25]:
  - average with 0 people;
  - G2e person cells (cell average over `CountedPeople`, the 2-shift floor on a cell);
  - the flag at the edges (G2b): exactly 25% and 2 units → flagged; 24.9% → not; 2 units but < 25% → not; 1.9 units → not; `expected 0` → none;
  - minutes floor 60;
  - person tables: 3 people → disabled, 4 → enabled; group tables: `CountedPeople ≥ 4` and `GroupsWithPeople ≥ 2`;
  - chip text: − (U+2212), 2.5 → "+3" (away from zero), 90 minutes → "+1.5h" / "+1.5ש׳" under en-US / he-IL;
  - `Percent` null when expected 0;
  - summary kinds in order (`NoPeople`, `NoWork`, `TooFew`, `OneGroup`, `Even`, `Outliers` with the "and N more" cut) and the G2a / G2c sentences;
  - `ScaleMax` floor 1 and `ScaleMax` includes `Expected`.
- `GroupBasisTests.cs` [19]: G3 under both bases (rows + cells); a cell of a group row with `People < 4` is never flagged (G3b's T Night cell); G3b small desk (both bases: numbers, no tag); G3c 0-eligible desk; equal share leaves empty groups out of the division; By-size % = per-person % (identity on random-ish fixed data); the raw 2-unit floor on group rows; person rows ignore the basis; **ported** from `JusticeServiceFairnessBasisTests` (5, the 2 / 4 / 6 fixture of §4.4's worked example: by size scales with headcount, equal share equal for all, equal-share differences +50 / −25 / −25, the bases differ for unequal sizes, default = by size) and from `JusticeServiceSharesAndDrillTests` (4 basis intents).
- `FairnessFormatTests.cs` [24]: G7 in en-US and he-IL (comma-decimal `CurrentCulture`), incl. `ValueText` ("6.0", "6.3", "12.5h") and AwayFromZero (3.65 → "3.7", 8.75% → "−9%"); **+8:** ±12.5% → "+13%" / "−13%"; 2.25 / −2.25 → "2.3" / "−2.3"; −0.0167 → "0.0" and "0%" (no sign); parts "0.7 = 0.3 + 0.3"; `ValueText(480 min)` "8.0h" vs chip "+8h".
- `FairnessPeriodsTests.cs` [40]: the 24 cases below + 12 compare cases (G4 presets: prev per kind ×4; month earlier incl. the Mar 31 clamp and the leap day; Month shows one option; custom cap 92/93; a missing custom date → no compare; legacy `cmpFrom`/`cmpTo` without `cmp` → custom; length note values) + 4: a Month from the 1st offers one compare option, a Month from 2027-01-31 offers both (ranges differ); `Prev()` from 0001-01-01 and `Next()` from 9999-12-31 return null without throwing:
  - default month (1st..last of today's month);
  - week from a Wednesday `from` keeps that day; week without `from` = Sunday;
  - 2 weeks;
  - month from the 1st = the calendar month; month from Dec 14 = Dec 14..Jan 13 (the calendar's own month view);
  - each row of the §4.5 "calendar view → drawer period" table gives the calendar's exact days;
  - custom 92 kept, 93 capped (`WasCapped`); `to < from`; missing `to` → month from `from`; only `from` and no kind → month from `from`;
  - `to` ignored for week / 2 weeks / month;
  - prev / next for each kind (month uses `AddMonths`).
- `FairnessCompareMergeTests.cs` [10]: G4b (match by `DomId` with then-rows in their own order and a duplicate name); **ported** `GetComparisonViewAsync_*` intents (4: change correct; rows keep order and fields; the "change is four" example; a row with no work in the other period gets then 0 / change = now) + matched by `DomId` in `Rows` **and** `NotCounted`; a row only in "then" is dropped; table `Then` (average, level total, equal share); flags / summary untouched by "then"; G4 people and desks numbers.
- `FairnessFacadeTests.cs` [4]: `Compare = null` → one build; with compare → two builds, **sequential** (a fake builder asserts no overlap), the same `FairnessAccess` instance both times, the second query has `Period = Custom(compare dates)` and `Compare = null`; the result carries `Then`.
- `JusticeScopeRulesTests.cs` [8] (real SQLite): §4.1 list.
- `FairnessTokensTests.cs` [12] (new, pure): `period` week / 2weeks / month / custom both ways (4); `cmp` prev / month / custom (3); `basis` bysize / equalshare and the old `BySize` / `EqualShare` (2); `rows` people / desks and `tab` shifts / chores / oncall (1); unknown or empty → the default for every family (1); case-insensitive (1).
- Three one-case stub files, `ShiftsBuilderStubTests.cs`, `ChoresBuilderStubTests.cs`, `OnCallBuilderStubTests.cs` [3 in total]: each tab returns `FairnessView.Empty` / an empty focus list through `IJusticeService`. B3 deletes the first two files, B4 the third (no file is shared by parallel batches, §7.3).
- `ResxJusticeKeysTests.cs` [5] (plain facts, **not** a theory per key, so the count stays fixed): every §5.6 new key non-empty in EN; the same in HE; the updated values are the new text (incl. `Justice_Basis_BySize` = "By size" / "לפי גודל"); Hebrew strings with "desk" use דסק; **no Hebrew value of a new key contains "→"** (covers `Justice_Compare_*` and `Justice_Panel_AverageNow` / `TotalNow`).

**B2 RED** (`[Collection(RazorPartialRenderer.CollectionName)]`, hand-built `FairnessView`s from the golden numbers; files in `ShiftManager.Tests/UnitTests/Pages/Justice/` and `UnitTests/Css/`). Total **114** xUnit + **12** Node.
- **`JusticeTableRenderTests`** [45] — everything in this list, plus the **exact-number columns** (R12): for each of the five tables of §5.3 the header order and, per golden row, the text of every `data-fair-col` cell (G2a person table, G3 desks table under both bases, G5 chores people + desk level, G6 on-call); compare columns `then` / `change` and the caption (G4); greyed rows print "—" in expected / diff / %; compact rows (drawer) print lines 1–3 with the same figures; a desk row's expand button sits in the Total cell; he-IL compare line order:
  - bar and the `--done` / `--plan` / `--avg` invariant numbers (render under he-IL with a comma-decimal culture to prove the invariant format);
  - "9 = 6 + 3" total text;
  - chip = glyph + `dir=ltr` number + hidden text;
  - no chip on unflagged rows;
  - `aria-sort` on the Total th;
  - expand button `aria-expanded` / `aria-controls` → the detail row id; only on rows with Details;
  - drillable group row:
    - full page = `tr.drillable[data-drill-href]` + an `<a href>` with the same URL;
    - drawer = `<a data-justice-fragment-link>` and **no** `drillable` class;
    - Chores group rows have no expand button; Shifts desk rows have one, in the Total cell;
  - locked row: no href, no tabindex, 🔒 + hidden text, **and its numbers still printed**;
  - fragment root carries `data-fair-from` / `data-fair-to` (/ `data-fair-jt`);
  - an On-call locked molecule row shows `Justice_LockedGroup_Label` and no person names;
  - greyed section: ⊘ + label + "—", collapsed attribute for on-call;
  - breakdown columns carry `fair-col--breakdown`;
  - Hebrew names inside `<bdi>`;
  - **+1 bidi (he-IL):** in the G3 desk S compact row and the G2a sentences, each of `35 = 30 + 5`, `5.0`, `28.0`, `+7.0`, `(+25%)`, `+4`, `−2` sits inside an element with `dir="ltr"` (regex on the markup);
  - **+10 `Compact_CarriesEveryFullPageNumber`** (theory: the five tables of §5.3 × compare off / on, golden rows): every number in a row's `data-fair-col` cells (full mode) appears in that row's compact text (lines 1–3 + detail), e.g. desk S under compare needs "4.0" (28 ÷ 7, then per person).
- **`JusticeTabsRenderTests`** [26]:
  - tab nav with `aria-current`;
  - period controls (week / 2 weeks / month / custom);
  - capped note (main and compare);
  - **rows switch** on Shifts only, `aria-current` on the active mode; the "← All desks" link and the desk caption when `desk` is set;
  - **basis control** rendered on group tables only; on person tables not rendered, and `Justice_Basis_PersonNote` shown only when `basis` is in the query; the active basis's help line;
  - **compare control**: the four options (three when "previous" and "month earlier" give the same range, §4.5), custom dates inside `<details>` in the drawer, the active chip with its clear link; the length note;
  - group-table sentences use the `_Group` keys;
  - Chores breadcrumb including an auto-skipped crumb;
  - focus list markup keeps the exact `.justice-focus-list__item` + `data-justice-hole-*` attributes of `justice-panel.js:253-263` and the empty state; the label is the localized date + `What`;
  - summary sentences match the §4.4 worked examples (en-US and he-IL);
  - **+2 XSS in sentences** (en-US, he-IL): the G2a over-outlier named `<img src=x onerror=alert(1)>` → the sentence holds `<bdi>&lt;img src=x onerror=alert(1)&gt;</bdi>`, the output contains no `<img`; the under-person named `=cmd|' /C calc'!A0` is encoded text;
  - `NoScope` renders `Justice_NoScope` and no table;
  - only full-page forms carry `data-fair-autosubmit`; drawer selects carry `data-justice-fragment-select`;
  - no `<require-grant>` inside.
- **`JusticeUrlsTests`** [20] (plain unit tests): §5.1 table — every method, round-trip of all parameters, `basis` + compare kept across every link kind, `rows` / `desk` dropped off Shifts, `FullView()` has no `handler` / `host` / `fmol`, `TabOfHost("onduty") == OnCall`; **+2:** links carry the tokens `period=2weeks` / `cmp=prev` / `cmp=month` (never enum names); from a `cjt=0` level, `Drill`, `Crumb`, `Tab`, `Period`, `FullView` and `Csv` all keep `cjt=0`.
- **`Css/JusticeTabsContrastTests`** [18] (`[InlineData]` per pair × light / dark = 9 pairs × 2; same AA helpers as `JusticeLockedRowDimTests`, which keeps running against the old files until B5 deletes it). Text pairs (4.5:1): (1) body text on the table background; (2) muted text (greyed rows, not-counted rows, "—"); (3) locked-row text; (4) over-chip text on `--warning-soft`; (5) under-chip text on `--info-soft`; (6) a flagged breakdown cell's text on its tint; (7) the compare change text. Non-text (3:1, WCAG 1.4.11): (8) the bar fill `--info` and (9) the tick `--text`, each against the row background.
- **`Css/JusticeTabsCssSourceTests`** [5]: **no `opacity` declaration anywhere in `justice-tabs.css`** (rows, dividers, labels, not-counted parts alike) and no `.style.opacity` in `justice.js` / `justice-panel.js` (+1); only logical inline properties in `justice-tabs.css`; `.justice-drawer [hidden]` in `justice-panel.css` (F4; B2 may add this one rule early); `.justice-tabs [hidden]` in `justice-tabs.css`.
- **Node `tests/js/justice-table.test.js`** [12] (real `justice.js` on `page_dom.js`, nodes built with the helper's `node()`):
  - sorting by total / name / bucket / diff / pct reorders `tbody.fair-item` by the `data-sort-*` numbers (not the text) and sets `aria-sort`;
  - compact mode: the sort `<select data-fair-sort-select>` reorders `li.fair-crow` (detail moves inside);
  - the not-counted body stays put;
  - expand toggles `hidden` / `aria-expanded`;
  - clicking the expand button on a person row does not navigate;
  - a Shifts desk row: expand button → expands, name `<a>` → the link's own navigation, elsewhere on the row → `data-drill-href` (three cases);
  - clicking a drillable full-page group row (outside its `<a>`) navigates to `data-drill-href`;
  - a drawer `<a data-justice-fragment-link>` inside a row without `drillable` is **not** handled by `justice.js`;
  - a `form[data-fair-autosubmit]` inside `.justice-drawer` does not submit.
- `justice-drill-row.test.js`: must stay green unchanged.
- During B2, the old Analytics page and its tests are untouched and stay green.

**B3 RED** (real SQLite; files in `ShiftManager.Tests/UnitTests/Services/Justice/`). Total **94** new, **2** deleted.
- **`GoldenShiftsChoresTests`** [8]: G3 People mode (27 rows, avg 4.0, Σ 108); G3 Desks By size; G3 Desks Equal share; G3 / G4 compare (Then / Change per desk and per person); G5 chores people level; G5 chores desk level (People 4, 32.0 h, **`ItemCount` 4**, `NotCountedPeople` 1); **+1** G5 molecule and job-type rows (32.0 h, People 4, `ItemCount` 4 — E excluded at every level); **+1** G5c chores compare. The G3 data includes the §7.4 traps (both provenance stamps on L, 0-shift eligible people, a non-DoesShifts person with shifts). Each builds the data through the real entities (users, desks, `DoesShifts` / `DoesChores`, shift types with real Start / End, instances on both desks, assignments with dates around today) and asserts **every** golden number of §7.4.
- **`ShiftsDesksModeTests`** [14]: home-desk attribution (an assignment on an L-created instance counts at S); eligible = DoesShifts + job type (a non-DoesShifts person of the desk is not in `People`); Σ desk totals = Σ people totals; the 0-eligible desk (G3c); HQ / seeded test desks absent; `ExportKey = Company.Name`; localized desk name; A5: a desk outside `DrillableCompanyIds` → `IsLocked`, numbers kept, not drillable; `DeskId` drill keeps the molecule average (People mode filtered, `Average` / `FlagsEnabled` over the whole pool); cells' expected per bucket by basis; a desk with < 4 people gets no tag; compare `Then` per desk; same `DomId`s in both builds.
- **`ShiftsFairnessBuilderTests`** [24]:
  - pool: excludes DoesShifts=false, GroupUser, inactive, other job type, HQ desk, seeded test desk; Tech ignores the job type; `JobTypeId = null` on a non-Tech molecule = every job type in the pool, only no-job-type shift types counted (same as the calendar);
  - counts:
    - an assignment on another desk's instance of the same molecule **is** counted (PD-1);
    - another molecule's type is not;
    - an area-only type is not;
    - exempt keys are not;
    - a trainee shadow is not;
  - done/planned at local today (`FixedClock`, a UTC-vs-local edge where UTC is still yesterday);
  - buckets per column; details with names;
  - average / flags with 4 people; no flags with 3;
  - job-type options equal `GetJobTypesForMoleculeAsync`;
  - a missing molecule id gives an empty view (no throw);
  - compare: same `DomId`s in both builds; a person with work only in "then" keeps their row (now 0);
  - **`People_SameRosterAsUsersInMolecule`**: People mode roster = today's `UsersInMolecule` roster for the same fixture, compared with `GetJusticeViewAsync` (which exists until B6). In B6, when that method goes, the assertion is changed to the explicit user-id list this comparison proved (count unchanged).
- **`JobTypesOfMoleculeTests`** [7] (new, none exist):
  - active only;
  - same area;
  - `MoleculeId` null / equal / other;
  - Workforce/Helper vs `IsWorkforceOnly`;
  - order `SortOrder`, `Name`;
  - `GetJobTypesForMoleculeAsync` returns the same list.
  - Ported intents: `JusticeServiceAccountTypeAndDoesShiftsTests`, `UsersInMolecule`, the shift part of `WholePeriodSplit`, the shift parts of `LocalizedNames` / `HoleLabelNames`.
- **`ChoresFairnessBuilderTests`** [25]:
  - basis at each group level (job type, molecule, desk): `Expected` by size and by equal share; group rows hold raw hours and `ItemCount`; people level `BasisApplies = false`;
  - compare: same `DomId`s at each level;
  - minutes from `WeightMinutes`; cancelled excluded; legacy chore (MoleculeId null) counted via its desk; another area's chore excluded;
  - a waiver holder counted;
  - a non-doer listed greyed, not in the average, not in group headcounts at any level;
  - a doer with no chores = 0;
  - "No job type" group; **+1** `cjt=0` path: P (no job type) and Q (job type 7) → `cjt=0` gives P's molecule only (People 1), `cjt=7` Q's;
  - per-person group values (derived from raw totals); sibling average = the parent's per-person value;
  - A5 molecule / desk locks; the single-child skip stops at a locked row;
  - a 0-doer group stays in `Rows` with `People = 0`, greyed, not drillable, out of the average and of `FlagsEnabled`;
  - **start path (step 0):** the viewer's job type chosen when M has a doer of it; else the most doers (tie rule; "No job type" last); M without doers → area level; chosen crumbs not auto-skipped, skipped ones are;
  - a missing area id gives an empty view (no throw).
  - Ported from `JusticeChoreWeightingTests` and the A5 part of `SharesAndDrill`.
- **`ShiftCalendarQueriesChoresOfMoleculesTests`** [2]: `ChoresOfMolecules` equals the union of `ChoresOfMolecule`; an empty id set gives no rows.
- **`ShiftsChoresQueryBudgetTests`** [6] (B3's own file; reuses `ShiftManager.Tests/Helpers/AnnotationQueryCounter.cs`, a `DbCommandInterceptor`, as `AnnotationRenderQueryBudgetTests` does): Shifts People, Shifts Desks and Chores each ≤ 10 SQL commands (§9.3 lists 5–7 per tab; the test pins the measured value exactly), with compare exactly 2× the same queries plus none extra — and **independent of the data's size** along every axis that could hide an N+1: people (6 vs 60), and **+2:** Shifts with 2 desks / 3 shift types / 7 days vs 8 desks / 12 types / 92 days; Chores with 1 vs 4 molecules and 1 vs 5 job types. Each pair must give the same count.
- Delete `ShiftsBuilderStubTests.cs` and `ChoresBuilderStubTests.cs` (−2).
- **`WhereToFocusShiftsChoresTests`** [8]:
  - shift holes on any desk of M (not only one desk); an area-overlay type (no `MoleculeId`) gives no hole; a hole on an HQ / test desk is not listed;
  - job-type cut; past excluded; top 5 order;
  - `FocusItem.What` carries the resolved type name and `MoleculeId = hostMoleculeId`;
  - chore holes = doers below their own group average, each on their next free date; one per person.

**B4 RED** (migration tests in `ShiftManager.Tests/UnitTests/Data/`, the rest in `UnitTests/Services/Justice/` and `UnitTests/Pages/`). Total **70** new, **1** deleted.
- **`UserOnDutyPoolMigrationTests`** [4] (facts mirroring `DeskHiddenShiftTypeMigrationTests.cs:49-156`, `[Collection(PreP008DatabaseTemplate.CollectionName)]`, a **file** copy of the template):
  - only the table and its indexes are added; no existing table or index SQL changes;
  - FKs cascade / set-null;
  - round-trip plus `HasPendingModelChanges() == false`;
  - `StartupMigrator` idempotent.
- **`UserOnDutyPoolUpgradeDataTests`** [2] (new; same template): migrate to the migration **before** ours, insert realistic rows (users, desks, `OnDuties` incl. a cancelled one, `JusticeTargets` incl. the seeded globals, `ShiftAssignments`, `Chores`), take a per-table row digest (`SELECT rowid, *` → SHA-1 per row, the same idea as `tests/e2e/notes-excel/db.py:226-258`), apply ours, digest again: (a) every pre-existing table is byte-identical; (b) the new table is empty (pool state is derived, never back-filled).
- **`UserOnDutyPoolSchemaTests`** [3]: unique `(UserId, TypeValue)`; deleting the setter nulls `SetByUserId`; deleting the user removes rows.
- **`GoldenOnCallTests`** [4]: G6 Hakam table (pool of 7, totals, average, no tags, the Switched-off section with P4 and P11); G6 Lead empty pool; the G6 clock edge; **+1** G6b compare.
- **`OnCallPoolTests`** [18] (real SQLite):
  - **+2:** P11 (duty dated after Off but created before it → out) and P12 (duty dated before Off but created after it → in), so a `Date`-for-`CreatedAt` bug fails;
  - G6 rows P1–P12 one by one where not already covered: a staged-only draft (`DraftDutyCell`) → out; cancelled + active mix → in; today's duty → in and done;
  - no row + never assigned → out;
  - no row + assigned (past or future) → in;
  - cancelled only → out;
  - On → in;
  - Off after the last assignment → out;
  - an assignment created after Off → in;
  - per type independent;
  - `SetAsync` writes only diffs;
  - `KnownTypesAsync` includes active custom types and drops inactive ones, ordered by `TypeValue`;
  - officer flags (`DutyTypeRef.OfficerOnly`: Lead and `RequiresOfficerRank`);
  - the `GroupBy((UserId, (int)Type)).Max(CreatedAt)` query translates on real SQLite and compares `CreatedAt` correctly (else the in-memory reduction).
- **`OnCallFairnessBuilderTests`** [15]:
  - `BasisApplies = false`; 🔒 molecule rows: raw days, per person, `Expected = People × Average`;
  - compare: same `DomId`s (people and 🔒 molecule rows) in both builds;
  - one table per known type, with localized names (built-in resx key; custom He / En);
  - area pool;
  - average = Σ ÷ pool;
  - explicit-Off in the collapsed not-counted section with their counts;
  - empty pool text;
  - done/planned;
  - HQ / test desks excluded;
  - **visibility:**
    - with `AllPeopleVisible = false`, pool members of a non-drillable molecule appear only as one locked molecule row (no names, per-person value), still in `Average` / `CountedPeople`;
    - their explicit-Off people appear only in `NotCountedPeople`;
    - with `AllPeopleVisible = true`, every pool member is named.
- **`WhereToFocusOnCallTests`** [5]:
  - area-aware holes (an assignment by a person of another area does **not** fill the hole);
  - order date then `TypeValue`, top 5;
  - names localized (built-in resx; custom He / En);
  - `hostMoleculeId` outside the area → empty.
- **`UsersOnCallPoolHandlerTests`** [12] (`new UsersModel(...)` like the existing 13 files; negatives written first):
  - **+1** `SetAt` is UTC: `Kind == Utc` and within 60 s of `DateTime.UtcNow` (fails on an Israel-time machine if local time is written);
  - **+1** re-tick: Off → On → Off through the handler leaves **one** row for that type, final mode Off, `SetAt` increasing, no unique-index exception;
  - no edit grant → 403 and nothing written (row count and audit count unchanged);
  - a missing antiforgery token is rejected (the handler carries no `[IgnoreAntiforgeryToken]`; source scan);
  - a user of another desk with a desk-scoped editor → 403 (IDOR);
  - unknown type → 400;
  - adding Lead for rank < 9 → 400;
  - a non-officer already in the Lead pool stays in when the request omits Lead (officer-only types keep their current state);
  - a valid change writes only diffs and audits `OnCallPoolChanged` (named `userId:` overload);
  - unticking a derived member writes Off;
  - a null body → 400; duplicate type values are deduped.
- **`UsersOnCallPoolMarkupTests`** [3]: column header, cell, dialog, officer-only markers, `FeedbackModal` on error (source scan like the existing Users markup tests); header `<th>` count == the expander `colSpan` (15).
- **User delete** [+1]: a new case next to the existing delete test (find with `grep -rn "OnPostDeleteUserAsync" ShiftManager.Tests`) asserting the pool rows are gone.
- **`AuditCoverageLabelsTests`** [+1]: `"OnCallPoolChanged"` added to `NewActions` (`ShiftManager.Tests/UnitTests/Services/AuditCoverageLabelsTests.cs:14-37`; one theory reads it, so +1 case), with `AuditAction_OnCallPoolChanged` in both resx files (B1, §5.6).
- **`OnCallQueryBudgetTests`** [2] (B4's own file; same rules as B3): 6 vs 60 people; 2 vs 6 duty types (custom types active). Equal counts; compare exactly 2×.
- Delete `OnCallBuilderStubTests.cs` (−1).

**B5 RED** (files in `ShiftManager.Tests/UnitTests/Pages/Justice/` unless named). Total **121** new (incl. +10 and +2 in kept files), **20** deleted.
- **`AnalyticsAuthorizationNegativeTests`** [19] (L6; written **first**). A 403 case asserts the `ForbidResult` **and** that the mocked `IJusticeService` received no `GetFairnessViewAsync` call (an empty 403 body proves nothing). A 200 case that hides something asserts on the **rendered HTML and the CSV text**:
  - no `ViewJusticeTable` grant → 403 on the page, the fragment and the CSV (3);
  - Shifts `mol` outside the viewer's molecules → 403 (page, fragment, CSV);
  - Shifts Desks: `desk` of another molecule → 403; an HQ / seeded test desk → 403; a desk outside `DrillableCompanyIds` → 403 on the page, the fragment and the CSV (the row itself stays visible, 🔒, in Desks mode);
  - **compare cannot widen:** with `cmp=prev` / a custom range, the row set (`DomId`s) is the same as without compare, a 🔒 desk stays 🔒, and a forbidden `mol` is 403 whatever the compare dates;
  - **+3, a desk-scoped viewer** (a hand-made `ViewJusticeTable` grant on desk S of a molecule with S and L — the one case where a desk is 🔒 inside the viewer's own molecule):
    - Desks mode HTML and CSV: the L row is present with its numbers, `Locked = Yes` in the CSV, no link, and **no name of an L person** anywhere in either;
    - People mode HTML and CSV **list** L's people — today's `UsersInMolecule` exposure, kept on purpose (§1, §6.2) and pinned so that a change is deliberate;
    - `rows=people&desk={L}` → 403 on the page, the fragment and the CSV, with and without compare;
  - **basis cannot widen:** `basis=equalshare` changes no row set (same `DomId`s as BySize);
  - Chores sibling `cmol` / `cdesk` → 403; a `cdesk` of another molecule → 403;
  - On-call: with `AllPeopleVisible = false`, the HTML and the CSV contain no name of a non-drillable molecule's pool member (only the 🔒 aggregate);
  - drawer: `fmol` outside the gate → no focus list, no error leak; `host` / `tab` mismatch → no focus list;
  - an unknown `rows` / `basis` / `cmp` value → defaults, 200, never 500.
- **`AnalyticsTabsPageTests`** [30] (page model with a real `JusticeService`, real SQLite, mocked `IGrantService`):
  - each tab's read gate (403 outside);
  - chores `cmol` / `cdesk` drill gate (403 for sibling);
  - Shifts `rows=desks`: `FairnessAccess.DrillableCompanyIds` = accessible desks ∩ `DesksOfMolecule(mol)`; `rows=people&desk=` allowed only inside it;
  - `basis` / `cmpFrom` / `cmpTo` / `cmp` / `rows` / `desk` bind; `basis=BySize|EqualShare` (old casing) and `bysize|equalshare` bind; `basis=7` → BySize (`FairnessTokens`);
  - **old links** (`OldLinks*`): `from` + `to`; `cmpFrom` + `cmpTo` → custom compare; `scope` / `level` / `workType` ignored;
  - `FairnessAccess` sets;
  - `jt` fallback; Tech;
  - default month; custom cap;
  - fragment handler returns a `PartialViewResult` with `ForDrawer`;
  - the focus list only when `tab == TabOfHost(host)` (incl. `host=onduty` + `tab=oncall`) and `fmol` passes the gate;
  - Chores `fmol` without `area` → area derived;
  - On-call `AllPeopleVisible` comes from `OnCallCalendarAccess` (mock `ViewAllAreas` / grant rows);
  - old params ignored;
  - no query + no accessible molecule → `PageResult` (empty state), not `Forbid`;
  - runs with `Mock.Of<IStringLocalizer<SharedResources>>()` (no localizer dereference, §0).
- **`AnalyticsDefaultPeriodTests`** (9): 8 unchanged; the CSV case rewritten for the Shifts CSV (`…,Night,Other,Key` header; Done / Planned columns split like the table).
- **`AnalyticsScopeOptionsNamesTests`** (3): `BuildModel` edited (no `Level`/`ScopeId`/`WorkType`); the CSV case rewritten for the Chores desk rows (Name = displayed name, last column `Key` = the English `Company.Name`, `FairnessRow.ExportKey`).
- **`AnalyticsExportGuardsTests`** (16 kept / rewritten per §2.5, **+10 new**):
  - per-tab columns and their exact values for G2a (Shifts People), G3 (Shifts Desks, both bases), G5 (Chores desk level), G6 (On-call) (4);
  - compare columns present only when compare is on, with the G4 values (2);
  - export obeys the drill gate **and** the On-call visibility rule (covered by the negatives file; here: the file name carries the basis and the compare marker) (1);
  - the BOM (1);
  - **+2 culture:** the G3 Desks and the G5 CSV built under `CurrentCulture = fr-FR` print `5.0`, `28.0`, `-19.0` (invariant `.`, ASCII `-`, no sign on zero) and quote a name containing a comma.
- **`AnalyticsPeriodPresetsMarkupTests`** (3 rewritten, **+2**): week / 2 weeks / month / custom; no "Last 3 months"; the compare select's options; a Month from the 1st hides "month earlier", a Month from the 31st shows it.
- **Delete in B5** (they scan `Analytics.cshtml` / `justice.css`, now rewritten; replaced by the B2 tests): `JusticeLockedRowDimTests`, `AnalyticsActualSplitMarkupTests`, `AnalyticsDrillRowMarkupTests`.
- **`JusticeReachTests`** [6] — **reach unchanged**: written first and run green against **today's** code, then only their `HoleSelector` construction is updated mechanically; the expected user sets never change (§4.9):
  - shift primary = non-GroupUser `DoesShifts` users of the instance desk, cut by `ShiftType.JobTypeId` (null or equal);
  - shift fallback = all active users of the desk when the primary is empty;
  - chore = non-GroupUser users of the target's desk; chore fallback the same;
  - on-call = all active users of the non-HQ desks of the caller's molecule;
  - **+1 order of the fallback and the job-type cut:** a desk with U1, U2 (DoesShifts, job type B) and U3 (active, not DoesShifts, job type A); a hole whose shift type has job type A → whatever today's code returns (expected: **empty**, because the fallback is decided on the uncut primary list and the job-type cut runs after it, `JusticeService.cs:1602-1622`). A cut-first re-base would list U3.
- **`JusticeHelperRebaseTests`** [14] (rewrite of `JusticeServiceChoreOnDutyEligibilityTests` + the helper part of `WholePeriodSplit`; old file deleted in B5 because `HoleSelector` changes):
  - `GroupJobTypeId`: an untyped shift type compares against the calendar's job type; a typed one against its own;
  - ranking: in-group first, then fewest vs the average;
  - each candidate measured against their own group (chores: same job type + desk);
  - hard-blocked list intact;
  - preview formulas for the three cases of §4.9 (in pool; on-call not in pool → N+1; shift/chore not in pool → average unchanged, no flag);
  - chore weight from the type or 480;
  - D2: candidates outside the compared group are listed last, after the divider, with `inPool = false`; an on-call duty type with an **empty** pool still offers today's reach (pool starts at first assignment, so the first person must be offerable).
- **`JusticeHostHandlerTests`** [14] (new; no C# test covers these handlers today):
  - JSON key sets exactly as §4.9 / §2.3 (top-level unchanged; `candidates[]` / `hardBlocked[]` / preview keys);
  - `from` / `to` honoured and capped; missing → the same range as the page model's own `CalculateDateRange()` for that `ViewMode` / `Start` (asserted by equality; the host models have no `TimeProvider`, so no clock edge here);
  - the Shifts preview uses the ShiftType's job type;
  - on-call `other_area` error;
  - IDOR checks:
    - foreign `MoleculeId` → 403;
    - instance of another molecule → 403;
    - chore target of another molecule → 403;
    - `rowId` garbage → 400.
- **`JusticeHostClockSourceTests`** [1] (source scan): the Justice eligibility / preview handlers of `Pages/Calendar/Shifts.cshtml.cs`, `Chores.cshtml.cs` and `OnCall.cshtml.cs` contain no `DateTime.UtcNow` and no `ResolveJusticePeriod`; the period comes from `FairnessPeriods.Resolve` or `CalculateDateRange()` (the UTC bug of §6.3 cannot come back unnoticed). The real-browser check is the e2e case "grid cell before any fragment" below.
- **`AnalyticsQueryParityTests`** [7] (one `FixedClock`, UTC 2027-03-27T23:30Z with +2 h, i.e. local Sunday 2027-03-28 01:30; each case runs `OnGetAsync`, `OnGetFragmentAsync` and `OnGetExportCsvAsync` and compares the resolved `FairnessQuery` and the CSV header block — Period / Compare / Job type / Basis / Rows):
  - (a) custom 2027-03-10 → 2027-03-01: all three give 03-10..03-10;
  - (b) 2027-01-01 → 2027-06-30: all three give 01-01..04-02, capped;
  - (c) `cmp=month` and a 93-day custom compare: same ranges, capped alike;
  - (d) no `jt`, viewer job type 7: `jt` 7 everywhere;
  - (e) `rows=desks&basis=equalshare`: the same in all three;
  - (f) `period=week`, no `from`: 2027-03-28..2027-04-03 (local Sunday; a UTC bug gives 03-21);
  - (g) the same with `cmp=prev`: 03-21..03-27.
- **`AnalyticsParameterFuzzTests`** [10] (theory): `host=zzz`, `tab=9`, `period=7`, `from=0001-01-01&period=week`, `from=9999-12-31&period=month`, `cmpFrom=9999-12-31&cmpTo=9999-12-31`, `desk=-1`, `cjt=-5`, `mol=0`, `fmol=-1` → 200 or 403 (never an exception), on the page and the fragment, and `JusticeUrls.Prev()` / `Next()` do not throw.
- **`JusticeHostMarkupTests`** [6] (markup scans):
  - the three hosts render `JusticePanelModel` with both URLs, and the `{period}` of the §4.5 table;
  - `Chores.cshtml` keeps `data-justice-molecule-id` (read by e2e `ch_kit.py`);
  - the category selector is gone;
  - `_JusticePanel.cshtml` keeps every hook named in §2.3 and §5.1 (the e2e list);
  - `justice-panel.js` still emits `data-justice-candidate-user`, `justice-candidate__row`, `data-justice-make-real` and `data-justice-user`.
- **`FairnessPerformanceTests`** [2] (`[Trait("Category", "Perf")]`, real SQLite **file** in a temp folder, Release build): the §10.2 W-P fixture (one molecule, 60 eligible people on 4 desks, 92 days, ≈ 1 shift per person per day = ~5,500 assignments, ~1,400 chores, ~600 duties); (a) `GetFairnessViewAsync` for each tab, median of 5 warm runs, asserted under a **loose** ceiling of 1,500 ms (catches a regression of an order of magnitude without being flaky); (b) the same with compare. The measured medians are printed to the test output and copied into the batch report.
- **Delete in B5** (−20): `JusticeLockedRowDimTests` 8, `AnalyticsActualSplitMarkupTests` 3, `AnalyticsDrillRowMarkupTests` 5, `JusticeServiceChoreOnDutyEligibilityTests` 4.
- **B5 exit check (before merge):** `grep -rn "GetJusticeViewAsync\|JusticeQuery\|JusticeRow\|InContextJusticeViewModel\|ParentScope" Pages/ ShiftManager.Tests/` finds **only** the old service-test files that B6 deletes (§2.5) and `ShiftsFairnessBuilderTests.People_SameRosterAsUsersInMolecule` (re-pinned in B6). Anything else is a B5 miss.
- **`JsLocalizationAllowlistTests`** stays green (new keys listed).
- **`ServedMinifiedDefaultsTests`** and `tests/js/minifier-safe-defaults.test.js` stay green.
- **Node `tests/js/justice-panel-fragment.test.js`** [15] (real `justice-panel.js` on `page_dom.js`; override `page.win.fetch`, because the helper's stub never resolves at 127-136):
  - **The fake DOM has no HTML parser:** `innerHTML` is a plain property (`tests/js/helpers/fake_dom.js`, `page_dom.js`). So:
    - (a) assert that the trigger click fetched `FragmentUrl` with `Accept: text/html` and that `[data-justice-content].innerHTML` **equals** the response text;
    - (b) for behaviour after insertion, build the fragment's nodes by hand with the helper's `node()` (fragment root with `data-fair-from` / `-to` / `-jt`, a tab link, focus items, a chore focus item) and dispatch clicks.
  - Cases:
    - a `[data-justice-fragment-link]` click refetches its `href`;
    - a shift focus item → `JusticeEligibility` URL = `HelperUrl` + `&handler=JusticeEligibility&shiftInstanceId=…&date=…&from=…&to=…&JobTypeId=…`, also via `openForHoleByInstance`;
    - an on-call focus item → `rowId=dutytype-0`;
    - a grid cell `[data-justice-hole="1"]` outside the drawer still opens candidates;
    - `activateChoreHoles` promotes the matching chore grid cell and resets it on close;
    - the `inPool:false` divider renders before the first non-member;
    - preview renders `totalText` / `averageText` / `chipAfter`;
    - Esc closes and focus returns to the trigger;
    - the drawer's compare `<select data-justice-fragment-select>` refetches with `cmp=prev`, keeping `basis`;
    - a basis link inside the drawer refetches its `href` (it carries `data-justice-fragment-link`);
    - **+3 never insert a non-fragment:** the fetch stub answers (a) `{ok: true, redirected: true, url: '/Auth/Login…', text: '<html>…'}`, (b) `{ok: true, redirected: false}` with a body lacking `data-justice-fragment-root`, (c) `{ok: false, status: 403}` → `[data-justice-error]` is shown and `[data-justice-content].innerHTML` is unchanged.

**B6** — **4** new, **93** deleted.
- `JusticeRetiredCodeTests` [1] (RED first): a source scan of `Services/`, `Pages/`, `wwwroot/js/` finds none of the retired names (§4.10: `GetJusticeViewAsync`, `GetComparisonViewAsync`, `GetSparklineSeriesAsync`, `GetTargetsAsync`, `GetInContextViewAsync`, `ComputeSharesAndBothBases`, `SumShiftCapacityPerCompanyAsync`, `ResolveExpectedForCompanyOrMolecule`, `JusticeQuery`, `JusticeRow`, `InContextJusticeViewModel`, `justice.css`).
- Delete the old service tests listed in §2.5 together with the old code (−93). **Recount.**
- `ShiftsFairnessBuilderTests.People_SameRosterAsUsersInMolecule`: assertion changed to the proven id list (count unchanged).
- Rewrite the `catParam` cases of `CalendarToolbarLinksKeepTogglesTests` (141-158) when `ChoreCategoryFilter` / `catParam` go (count unchanged: each case is rewritten, none dropped).
- `HelpPagesContentTests` [+3] (`ShiftManager.Tests/UnitTests/Localization/HelpPagesContentTests.cs:50-78` pattern): add a theory `A630Topic_IsAnsweredOnAHelpPage_InBothLanguages` with the stems:
  - `Help_Cal_Justice` (shown on `Pages/My/HelpCalendar.cshtml`);
  - `Help_Admin_Justice` and `Help_Admin_OnCallPool` (shown on `Pages/My/HelpAdmin.cshtml`).

  Both pages are in the test's `HelpPages` list (28-29). The Help text must mention compare and the basis (§9.4): the two Justice rows of the theory also assert that the answer contains "compare" / "השוואה" and "fair share" / "חלק הוגן" (no extra cases).

**Counts:** §7.3 is the single source; each batch report quotes before → after and lists any extra case by name.

**e2e (B5 and again after B6; lanes 2–5 only; `-Lane N` on every command; rebuild and restart the lane after JS/CSS changes, then `ui.served_literal`):**
- Re-run `test_p0_07_onduty_scope`, `test_p0_09_assign_scope`, `test_qa02_gaps_l2` (L2-08) and `test_ch_chores`; they must pass unchanged.
- New opt-in `tests/e2e/notes-excel/test_justice_redesign.py` (`DEFAULT = False`, tags `justice`, `persona`). It covers:
  - the full page: three tabs in he-IL and en; the bar grows from the right in he-IL; chips visible; sort by keyboard; custom 120 days → capped note;
  - **exact numbers:** on the golden lane data (§7.8 fixture) every cell of the G3 Desks table (molecule "Justice Golden A"), the G3b Desks table ("Justice Golden B"), the G5 chores table and the G6 Hakam table reads exactly the §7.4 text, in he-IL and en;
  - **Desks mode:** switch People → Desks → open desk S → 7 people, caption "compared with the whole molecule", "← All desks" returns; Σ desk totals = Σ people totals;
  - **basis:** By size → Equal share changes the Fair share / Difference / % columns and the tags (S ▲ → ▼), **never** the Total column; on a person table the basis control is absent;
  - **compare:** "Previous period" → the Then column equals what the Previous arrow shows for each row; the clear link removes it; custom 93 days → capped note;
  - the drawer from each calendar: the right tab, and the period / job type carried; the compact layout at 380 px with **no horizontal scroll** (also with a 120-character name); full screen at 375 px wide; "Open full view" keeps the state, including basis / rows / compare;
  - **drawer form serialization (real browser; the fake DOM cannot):** change the job-type select, then the compare select → the fetched URL (Playwright `page.on('request')`) carries `handler=Fragment`, `host`, `fmol`, `tab`, `period`, `from`, `jt` and `cmp`; the new fragment root's `data-fair-jt` equals the chosen job type; the focus list is still there;
  - **grid cell before any fragment:** on the Shifts calendar, click a hole cell before opening ⚖ (no fragment root yet, no `data-fair-from`) → candidates load for the calendar's own dates, no error;
  - **full page at 375 px:** `document.documentElement.scrollWidth <= window.innerWidth` on every tab (the table scrolls inside `.fair-scroll`, §5.2);
  - **light and dark theme** screenshots of every tag, bar, greyed and locked row (attached to the batch report; the AA numbers come from the B2 contrast tests);
  - Chores: drill to people; a locked sibling row shows 🔒 and cannot be opened (direct URL → 403);
  - On-call: tick / untick on the Users page and see the not-counted row;
  - On-call as a viewer whose `ViewJusticeTable` reaches an area the On-call calendar does not show them: other molecules appear only as 🔒 rows with no names;
  - Chores drawer: the chore focus items highlight their grid cells, and closing the drawer clears them;
  - CSV download parses with the BOM;
  - no `.toast` errors or page errors; no native dialogs.
- Playtest copy: the four seeded test desks no longer appear; take screenshots for the owner.

### 7.8 Golden lane data and the owner-database migration check
- **Golden lane fixture** (B5): `tests/e2e/notes-excel/fixtures/make_justice_golden.py`, in the style of `fixtures/make_dense_data.py`. It writes into **a stopped lane-N copy** (`run_isolated.ps1 -Lane N -CopyOnly` first; it refuses lane 1 and any path that is not exactly lane N's `app.db`, like `pt_kit.py set-logins`).
  - **Its own area.** On-call and Chores are area-wide (§4.7), so the fixture adds a new area "Justice Golden" (in an existing project). Nothing else lives in it, so the lane's other data cannot change a golden number. Two molecules:
    - **"Justice Golden A"** — desks S, L, Z and an HQ desk:
      - S and L = **G3** exactly, including the §7.4 traps (both provenance stamps on L for one S shift; 0-shift eligible people; the non-DoesShifts person with 2 shifts);
      - Z = the **G5** people A–E (not DoesShifts, so Z is also **G3c**: greyed in Desks mode, People 0, equal share stays 54.0);
      - **G6**: P1–P12 are twelve of L's twenty people, with the Hakam duties, `CreatedAt` values and pool rows of §7.4;
      - the HQ desk holds only the viewer (HQ is excluded from every count, §4.1).
    - **"Justice Golden B"** — desks S2 (7 people, `35 = 30 + 5`), L2 (20, `73 = 60 + 13`) and T (3, `21 = 18 + 3`) = **G3b**: level 129, 30 people, average 4.3, equal share 43.0. G3b is kept out of A because T would change every G3 number (with T in A, S's fair share would be 30.1, not 28.0).
    - Every golden person has the same job type; only A–D are `DoesChores`; every person on S, L, S2, L2 and T is `DoesShifts` except S's one trap person.
  - **Dates.** A fixed **golden window** = today − 20 … today + 7 (28 days). Every "done" item is dated in today − 20 … today, every "planned" item in today + 1 … today + 7, so the split holds on any day. G6's December dates map to offsets from today: Dec 2 → −14, 3 → −13, 5 → −11, 8 → −8, 10 → −6, 12 → −4, 14 → −2, 16 → 0, 20 → +4, 28 → +6; every `CreatedAt` / `SetAt` the table does not name is today − 21. The **then** data (G4 S 28 / L 80, G5c, G6b) lies in the 28 days just before the window, which is what "Previous period" selects for that custom range (§4.5).
  - **Viewer.** `golden-viewer@qa-gen.example` (the `@qa-gen.example` domain on purpose: start-up runs `RepairUserGrantsAsync` for every `@test` / `@shifty.test` address, `make_dense_data.py:52-55`), home desk = Golden A's HQ desk. Grants are copied from an existing area-admin user and rescaled to the golden area, the way `make_dense_data.py:244-251` copies an exemplar's grants, so `ViewJusticeTable` is **area-wide** (both molecules drillable, every on-call name visible) and the calendars of both molecules open. Its password is set with `$env:SM_LANE='N'; python pt_kit.py set-logins golden-viewer@qa-gen.example` (from `SM_TEST_PWD`, never printed).
  - **Manifest.** `golden_manifest.json` next to the lane DB: the window, the then-window, the ids, and the ready links `/Admin/Analytics?tab=shifts&mol=<A>&period=custom&from=<start>&to=<end>` (and the same for B, Chores and On-call).
  - The e2e test and the owner checklist (§10.4) read exactly the §7.4 numbers. If a golden number does not appear on the lane, the code or the fixture is wrong; **the golden number is never edited to fit** (§10.3).
- **Migration on a copy of the owner's database** (B4 exit, repeated at B6). Never the live file of :5000, never lane 1's live file:
  1. **Source** = the newest playtest snapshot from `python tests\e2e\notes-excel\pt_kit.py snapshot` — a read-only online backup of lane 1 (SQLite backup API, source opened `mode=ro`; lane 1 keeps running untouched; `tests/e2e/notes-excel/README.md:279-283`). This is the owner's own data, and taking this snapshot is the one lane-1 read that is allowed (§10.3). The owner's :5000 `app.db` is not used (standing rule) unless the owner says so; the same `db.py` backup route (`db.py:400-426`: online backup, `mode=ro` source, `integrity_check`) would then apply.
  2. **Digest with the migration table included:** `d = db.table_digests(path=<lane N app.db>, ignore=db.DIFF_NOISE_TABLES - {"__EFMigrationsHistory"})` (`db.py:226-244`; the default `ignore` hides `__EFMigrationsHistory`, `db.py:189-191`). Also read `schema = SELECT type, name, sql FROM sqlite_master`.
  3. **Control run (copy A):** `run_isolated.ps1 -Lane N -CopyOnly -SourceDb <snapshot>` → digest + schema `A0`; `run_isolated.ps1 -Lane N -KeepDb -Build <pre-B4 notes-excel sha> -Environment Production` (no dev seeder writes), wait for login 200, `stop_isolated.ps1 -Lane N` → `A1`.
  4. **Real run (copy B):** the same steps with `-Build <B4 sha>` → `B0`, `B1`.
  5. **Pass** (all of):
     - `A0 == B0` (same snapshot);
     - **tables:** `set(B1) − set(B0) == {"UserOnDutyPools"}` and `set(A1) − set(A0)` is empty; `SELECT COUNT(*) FROM UserOnDutyPools` = 0 (an empty table is invisible to `diff_digests`, `db.py:247-258`, so it is checked by name and count);
     - **migration history:** `diff_digests(B0, B1)["__EFMigrationsHistory"]` = exactly one added row (ours), nothing changed or removed;
     - **rows:** every other entry of `diff_digests(B0, B1)` also appears, row for row, in `diff_digests(A0, A1)` (start-up writes both builds make); in particular `JusticeTargets`, `OnDuties`, `Users`, `ShiftAssignments`, `Chores`: no row added, removed or changed beyond copy A's;
     - **schema:** `B1.schema` minus the new table and its indexes equals `B0.schema` (no existing table or index SQL changed);
     - `PRAGMA integrity_check` = ok and `PRAGMA foreign_key_check` empty on copy B.
  6. Record in the batch report: snapshot file name + SHA-256, migration count before → after, both diffs, the table and schema checks. Clean up lane N's copies by exact name.

## 8. Batches

Each batch: a worktree branch `justice/bN-<slug>` from the current `notes-excel` tip → RED tests → code → Release build → full serialized suite (count) + Node → review → `git merge --no-ff` into `notes-excel`. Never merge while a test run is using the main checkout.

**B0 — Baseline (S, no code).** Release build + serialized suite + Node on the `notes-excel` tip; record both counts and the Release build's warning list (§10.2 W-W) in the batch log.

**B1 — Core contract, maths, compare and basis (L).** No UI change. Compare and basis do **not** get their own batch: their maths is pure and lands here (so the contract is frozen once), and each builder / page fills its part in B3 / B4 / B5, which keeps B2 ∥ B3 ∥ B4.
- Adds:
  - `Services/Justice/{FairnessModels,ShiftBuckets,FairnessMath,FairnessFormat,FairnessPeriods,FairnessTokens,FairnessCompareMerge,JusticeScopeRules}.cs` (`FairnessModels` includes `FocusItem`, `FairnessView.Empty`, `FairnessAccess.None` / `Unrestricted`, `FairnessCompare`, `FairnessRowsMode`, the `Then` records; `FairnessPeriods.ResolveCompare`; `FairnessMath.Expected` / `Percent` by basis);
  - `Services/Justice/IFairnessBuilder.cs` and the three **stub** builders `Services/Justice/{Shifts,Chores,OnCall}FairnessBuilder.cs` (§4.1 signatures; bodies return `FairnessView.Empty(q)` / `[]`);
  - the avatar-URL rule as a shared static (`JusticeAvatar.ThumbUrl(fileName, companyId, userId)`, a copy of `JusticeService.cs:1221`; the old private method calls it), so B3 and B4 both use it without depending on each other;
  - the `IJusticeService` additions and the `JusticeService` façade (`switch` on `q.Tab`, and the sequential compare double build, §4.2);
  - all §5.6 keys and value updates (EN + HE) except Help.
- Tests: B1 RED (§7.7, 181 cases), plus the test helper `ShiftManager.Tests/Helpers/FixedClock.cs` (§7.1).
- Depends on: —.
- **Contract freeze:** after B1 merges, B3 / B4 do not change `FairnessModels.cs`, `IFairnessBuilder` or the façade; a needed change goes back through a small follow-up on `notes-excel` first.

**B2 — Shared renderer (L; was M: exact-number columns, compact rows, the rows / basis / compare controls).**
- Adds:
  - `Pages/Shared/Justice/*` (incl. the §5.3 columns per table, compact two/three-line rows, the People | Desks switch, the basis control and note, the compare control and captions);
  - `wwwroot/css/justice-tabs.css`;
  - the `justice.js` rewrite (drill section untouched; sort by `data-sort-*`, the compact sort select).
- Tests: B2 RED (§7.7, 114 xUnit + 12 Node). The old `JusticeLockedRowDimTests` and `AnalyticsDrillRowMarkupTests` are **not** touched here, because they still test the old page.
- The old Analytics page still works: it still links `justice.css` and uses the drill section. The `justice.js` rewrite keeps the old page's A/B and basis scripts **until B5**: delete them in B5 together with the old markup, or the old page breaks between merges.
- Depends on: B1.

**B3 — Shifts (People + Desks) and Chores numbers (L; may split into B3a Shifts / B3b Chores in two worktrees).**
- Adds:
  - `ShiftsFairnessBuilder` (People mode, the `DeskId` drill, **Desks mode**, §4.7 step 7b), `ChoresFairnessBuilder` (group basis);
  - shift / chore where-to-focus;
  - `ShiftCalendarQueries.ChoresOfMolecules`;
  - the `JobTypeService` predicate extraction.
- Fills the bodies of the two B1 stubs (the files already exist).
- Tests: B3 RED (§7.7, 94 new; the two stub files `ShiftsBuilderStubTests.cs` / `ChoresBuilderStubTests.cs` are deleted, −2).
- Depends on: B1.

**B4 — On-call pool (L).**
- Adds:
  - `Models/UserOnDutyPool.cs`;
  - the `AppDbContext` DbSet + config;
  - the migration + snapshot;
  - `Services/OnCallPool.cs`;
  - the `OnCallFairnessBuilder` body + on-call holes (the B1 stub file already exists);
  - the Users page column / dialog / POST / user-delete step, `UserVM`'s two trailing optional parameters and `KnownDutyTypes` (§5.5).
- Tests: B4 RED (§7.7, 70 new; `OnCallBuilderStubTests.cs` deleted, −1) + **the owner-database migration check (§7.8)** before merge.
- Depends on: B1.

**B5 — Wire-up (L).**
- Adds:
  - the `Analytics.cshtml(.cs)` rewrite (full, fragment, CSV, gates), incl. the `rows` / `desk` / `basis` / `cmp` / `cmpFrom` / `cmpTo` binding, the Desks-mode drill gate and the CSV compare columns;
  - `tests/e2e/notes-excel/fixtures/make_justice_golden.py` (§7.8) and `test_justice_redesign.py`;
  - `_JusticePanel.cshtml`, `JusticePanelModel.cs`;
  - the `justice-panel.js` / `justice-panel.css` rewrite;
  - the three host pages (cshtml + handlers; OnCall's `JusticeHelperMoleculeId`);
  - the helper re-base in `JusticeService` + `JusticeViewModels` (4.9), with `ReachTests` written first against today's code;
  - the `_LocalizationScript` keys;
  - removal of the old page's code from `justice.js` (basis / donut / ribbon / A-B / drill menu).
- Tests:
  - B5 RED (§7.7, 121 new incl. kept-file additions, 20 deleted);
  - every test that reads `Analytics.cshtml`, `justice.css` or old `AnalyticsModel` properties, handled per §2.5 (rewritten or deleted in this batch so the suite compiles and passes at merge);
  - the B5 exit check (§7.7);
  - the e2e re-runs and the new e2e (§7.7), on a spare lane;
  - the owner walkthrough (§10.4) is offered after B5 merges, on a spare lane; any finding is fixed before B6.
- Depends on: B2, B3, B4.

**B6 — Retire and document (M).**
- Removes:
  - the dead service members, helpers and records (4.10);
  - `justice.css`;
  - the old service tests (§2.5);
  - `ChoreCategoryFilter` / `ChoreCategories` / `catParam` on the Chores page (§5.1), with the `CalendarToolbarLinksKeepTogglesTests` cases;
  - dead `Justice_*` resx keys (grep-proven).
- Changes the doc-comment `cref` in `Models/JusticeEnums.cs:30` (and the plain-text mention at 32) to plain text (§4.10).
- Adds:
  - Help Q&A EN + HE (§9.4);
  - release notes EN + HE (`docs/notes-excel/release/RELEASE_NOTES.en.md`, `.he.md`, `RELEASE_NOTES_PLAYTEST.en.md`);
  - a D-row in `06_CONTROLLER_DECISIONS.md`;
  - the final e2e.
- `FinalProductPublish` is regenerated **only** when the owner asks, via `scripts/Update-FinalProductPublish.ps1` (`08_HANDOFF_PLANNED_LATER.md:64-66`). Suggest version 6.3.0, because of the schema change.
- Depends on: B5.

**Parallelism**
- After B1, B2 ∥ B3 ∥ B4 touch disjoint files, **test files included** (each deletes only its own stub file and owns its own query-budget file, §7.3).
  - Shared files: resx (B1 added all keys and value updates; nothing after B1 except B6) and `JusticeService.cs` (B1 created the façade and the stubs; B3 / B4 only fill their own builder files and change no shared lines).
  - `JobTypeService.cs` (B3 only); `ShiftCalendarQueries.cs` (B3 only); `Pages/Shared/Justice/*` and `justice.js` (B2 only).
  - Hot files with one owner each: `AppDbContext.cs` + snapshot (B4 only); `Users.cshtml(.cs)` (B4 only).
- With the default 2-agent budget: B2 ∥ B3 first, then B4. Or B3 ∥ B4, then B2.
- B5 then B6 are sequential.

**Batch list (final):** B0 baseline (S) → B1 core + maths + compare + basis (L) → B2 renderer (L) ∥ B3 Shifts People/Desks + Chores (L) ∥ B4 On-call pool + migration (L) → B5 wire-up, gates, CSV, e2e (L) → B6 retire, Help, release notes (M).

## 9. Risks, rollback, performance, docs

### 9.1 Risks
- **Numbers change (expected).** The owner and users need the Help text and release notes (B6). The targets-based "Expected" disappears; "By size" now means "by eligible headcount" (§4.4), so a desk's fair share is a share of the work actually done, not of a quota or of its own slot count. A group-wide shortfall is no longer visible.
- **Compare uses today's group for both periods.** A person who stopped doing shifts last month is not in last month's figures; a newcomer shows 0 for the earlier period. The caption says so (`Justice_Compare_SameGroup`). Keeping history of flags / pools would need a schema change; out of scope.
- **Desk-scoped Justice grants (hand-made only):** such a viewer sees 🔒 desks in Desks mode whose people People mode still lists (today's two different rules, kept; §1 non-goals). No role template creates this case.
- **Small groups under By size:** a 2–3 person desk's per-person figure swings widely; the ≥ 4-people tag rule (D3) keeps it untagged, and the exact numbers stay visible.
- **e2e drawer flows:**
  - `test_p0_09` needs the created hole within the top 5. Holes now come from any counted desk of the molecule (a superset of today's one-desk filter, minus area-overlay types), so more holes compete for the 5 slots on busy test data. Re-run it. If it fails, diagnose and report to the controller before changing either the rule or the test; never weaken the test to pass.
  - `test_p0_07` needs an other-desk candidate in the area and Hakam items in the focus list. Candidate reach is unchanged (caller's molecule), and the focus order keeps Hakam first per day.
  - `test_p0_09` needs the first unblocked candidate to be assignable. Shift reach stays the instance's desk, as today.
- **SQLite translation** of `Max(CreatedAt)` and the composite `GroupBy`. Real-SQLite tests, plus the in-memory reduction fallback (4.6).
- **Stale assets:** a running lane serves its own published copy. Restart it and check with `ui.served_literal` (README "Daily use").
- **resx merge conflicts:** keep both sides; verify no value was lost (B1 front-loads the keys to limit this).
- **Drawer fragment size:** the On-call tab with many custom types × people. Bounded by the area roster; acceptable (§9.3).
- **Two click handlers on drill rows:** avoided because drawer rows carry no `drillable` class and drill targets are real links (5.3). A Node test guards it.
- **Old page between B2 and B5:** `justice.js` is shared. Its old-page sections must survive until B5 deletes the old markup (§8 B2 note).

### 9.2 CSV columns (B5) — the same exact figures as the table (R12)
Numbers: invariant culture, `.` decimals, plain `-` for negatives (no U+2212, no `+`, so spreadsheets read them as numbers); one-decimal values rounded as on screen; `%` as a number without the sign glyph (`43`, `-9`); empty cell where the page shows "—"; `Flag` = `Over` / `Under` / empty.
- **Shifts · People:** `Name,Desk,Total,Done,Planned,Average,Difference,Percent,Flag,Morning,Afternoon,Middle,Night,Other,Key`
- **Shifts · Desks:** `Desk,Eligible,Total,Done,Planned,Per person,Basis,Fair share,Difference,Percent,Flag,Morning,Afternoon,Middle,Night,Other,Locked,Key` (`Basis` = `By size` / `Equal share`; `Locked` = `Yes` / `No`)
- **Chores (current level):** `Name,Kind,People,Hours,Done hours,Planned hours,Chores,Per person hours,Basis,Expected hours,Difference hours,Percent,Flag,Counted,Key`
  - `Kind` = `Job type` / `Molecule` / `Desk` / `Person`; group rows: raw hours + per person + fair share (`Basis` filled); person rows: `Per person hours` empty, `Basis` empty, `Expected hours` = the average;
  - non-doers: `Counted=No`, their Hours filled, Expected / Difference / Percent empty.
- **On-call:** `Duty type,Name,Desk,People,Days,Done,Planned,Per person,Expected,Difference,Percent,Flag,In pool,Locked,Key`
  - one row per visible person per table (`People` 1, `Per person` empty, `Expected` = the average), not-counted visible rows included with `In pool=No`;
  - locked molecule rows appear as one row each (Name = molecule display name, Desk empty, `People` n, raw days, `Per person`, `Expected` = n × average, `Locked=Yes`, Key = the English `Molecule.Name`);
  - **never a person hidden by §6.2**.
- **Compare columns** (only when compare is on), inserted right after `Planned` (Shifts / On-call) or `Planned hours` (Chores): `Then`, `Change` (and on group rows `Then per person`). The header block adds `Compare,from,to`.
- **`Key`, last** (keeps PT-12a / Q18 = A, `Analytics.cshtml.cs:293-294`): `FairnessRow.ExportKey` = the English `Company.Name` / `Molecule.Name` of a desk or molecule row (as `JusticeViewModels.cs:117-121` today; not `Company.Slug`), empty on person and job-type rows. Rows are never identified by displayed text.
- **Header block:** `Justice Report`, `Generated,<UTC> UTC`, `Tab`, `Rows` (Shifts: `People` / `Desks` / `People of <desk>`), `Scope` (CsvSafe), `Job type` (Shifts) / `Path` (Chores), `Period,from,to`, `Basis` (group tables), `Compare,from,to` (when on), `Average` (the level's per-person average), blank line.
- **File name:** `Justice_{Tab}[_Desks]_{from:yyyyMMdd}_{to:yyyyMMdd}[_{BySize|EqualShare}][_vs_{cmpFrom:yyyyMMdd}_{cmpTo:yyyyMMdd}].csv` (basis only for group tables).

### 9.3 Performance
Owner bound: ≤ 60 people per table, a few thousand assignments. The measurable bound and how it is checked are in §10.2 (W-P): a fixed query count independent of the data's size (`ShiftsChoresQueryBudgetTests`, `OnCallQueryBudgetTests`), a loose time ceiling in xUnit, and a lane TTFB target.
- **Shifts:** 1 molecule + 1 desks + 1 users + 1 assignment projection + 1 shift-type load + name resolution (per distinct type).
- **Chores:** 1 molecules + 1 desks + 1 users + 1 chore projection + 1 job-type names.
- **On-call:** 1 desks + 1 users + 1 duty projection + 1 `Max` group + 1 pool rows + 1 config list.
- All are projections; aggregation runs in memory over ≤ a few thousand rows.
- Custom range ≤ 92 days; with compare, two ranges of ≤ 92 days, built one after the other (twice the queries, nothing more).
- The helper's validation cost per candidate is unchanged, because the reach is unchanged. Ranking adds one group computation per request (the area pool for on-call, bounded by the area roster).

### 9.4 Help and release notes (B6, EN + HE)
- **`Help_Cal_Justice_Q/A`** (HelpCalendar): what the ⚖ drawer shows, the three tabs, average and tags, solid vs dashed, the exact numbers ("9 = 6 + 3"), "Compare with", Where to focus.
- **`Help_Admin_Justice_Q/A`** (HelpAdmin): the full page, periods, the job-type picker, **People | Desks**, **By size / Equal share** (what "fair share" means, with the 7-vs-20 desk example), **Compare with** (the three presets; both periods count today's eligible people), the chores drill-down, 🔒 rows, CSV.
- **`Help_Admin_OnCallPool_Q/A`** (HelpAdmin): how someone enters or leaves a duty's pool.
- **Release notes** (`RELEASE_NOTES.en.md`, `.he.md`, `RELEASE_NOTES_PLAYTEST.en.md`) say plainly:
  - the numbers changed: people are compared with the average of the people who could do the work; groups with their fair share; every row shows exact figures;
  - **comparing two periods is still there** (now with presets and both numbers), and **"By size / Equal share" is still there** (now meaning eligible headcount; the old targets and slot counts are no longer used);
  - new: Shifts by desk; the on-call pool on the Users page; one new database table (additive);
  - fixed: the drawer's dates match the calendar; test desks no longer appear.

### 9.5 Rollback
- Per batch: revert its `--no-ff` merge commit. Until B5 the old UI is still live, so B1–B4 reverts are invisible to users.
- B4's migration only adds a table. After reverting B4, the table stays harmlessly, or `Down()` drops it.
- B6 is pure deletion; revert it to restore the old code (dead after B5).

### 9.6 Optional extras (not in scope; listed so they are not lost)
- **X1 — 6-month trend sparkline.** Not nearly free: `GetSparklineSeriesAsync` (`JusticeService.cs:796`) is keyed to the old levels; a per-tab version needs 6 builder runs per table plus SVG and a11y work. Size M on its own.
- **X2 — On-call per-desk breakdown.** Cheap (group the pool members by home desk, the same Desks-mode code with `People` = pool members), size S, but it adds a second A5 rule to On-call (desk locks inside an area). Worth doing only if the owner asks.

## 10. Win criteria and definition of done

Every criterion is binary (pass / fail) and says how it is checked. "Report" = the batch report the implementer hands to the controller.

### 10.1 Per batch

| ID | Batch | Criterion | How it is verified |
|---|---|---|---|
| W-B0 | B0 | Baseline recorded | Report quotes the serialized xUnit total (expected 9638), Node total, and the warning list file name |
| W-B1a | B1 | G1, G2 (incl. G2e cells), G3 (both bases, incl. G3b / G3c), G4 (merge, G4b order / duplicate names, presets), G7 (incl. midpoints, zero sign, parts) pass | `dotnet test --no-build --filter "FullyQualifiedName~ShiftManager.Tests.UnitTests.Services.Justice"`; each golden test name listed in the report |
| W-B1b | B1 | Contract frozen | `FairnessModels.cs`, `IFairnessBuilder`, the façade unchanged by B2–B4 (`git diff <B1 merge>..<B4 merge> -- <those files>` is empty) |
| W-B1c | B1 | All new resx keys in both files, placeholders equal | `ResxJusticeKeysTests`, `LocalizationDriftTests.EveryKeyHasPairInBothFiles`, `PlaceholdersMatchAcrossCultures` green |
| W-B2a | B2 | Every golden number renders in the right cell, page and compact | `JusticeTableRenderTests` green; G3 desks table cell-by-cell |
| W-B2b | B2 | AA contrast of every text carrier, 3:1 of bar / tick, light and dark | `JusticeTabsContrastTests` (18 = 9 pairs × 2 themes) green |
| W-B2c | B2 | No physical CSS properties; no `opacity` anywhere in `justice-tabs.css` or the Justice JS; sentences encode names; every number is in a `dir="ltr"` element; the drawer carries every full-page number | `JusticeTabsCssSourceTests`, `JusticeTabsRenderTests` XSS cases, `JusticeTableRenderTests` bidi + `Compact_CarriesEveryFullPageNumber` green |
| W-B3a | B3 | G3 Desks + People (with the traps) and G5 (incl. upper levels, `ItemCount`, G5c compare) pass through real SQLite | `GoldenShiftsChoresTests` green |
| W-B3b | B3 | Desks Σ = People Σ; People roster = today's `UsersInMolecule` (one job type, no test desk) and never wider | `ShiftsDesksModeTests`, `ShiftsFairnessBuilderTests.People_SameRosterAsUsersInMolecule` green |
| W-B3c | B3 | Query count independent of the data's size | `ShiftsChoresQueryBudgetTests` (people, desks, shift types, days, molecules, job types: equal counts per pair) |
| W-B4a | B4 | G6 passes (P1–P12 incl. the `CreatedAt`-vs-`Date` pair, Lead empty, clock edge, G6b compare); on-call query count independent of people and duty types | `GoldenOnCallTests`, `OnCallPoolTests`, `OnCallQueryBudgetTests` green |
| W-B4b | B4 | Migration additive, old rows untouched (template) | `UserOnDutyPoolMigrationTests`, `UserOnDutyPoolUpgradeDataTests` green |
| W-B4c | B4 | Migration applied to a copy of the owner's playtest database; old data untouched | §7.8 procedure; report shows snapshot SHA-256, the two digest diffs, the new-table / migration-row / schema checks, `integrity_check` ok, `foreign_key_check` empty |
| W-B4d | B4 | Users page POST rejects every forbidden write | `UsersOnCallPoolHandlerTests` negatives green; row and audit counts unchanged in each negative |
| W-B5a | B5 | Every authorization negative passes; page, fragment and CSV resolve the same query; no input produces a 500 | `AnalyticsAuthorizationNegativeTests` (19, incl. the desk-scoped viewer), `AnalyticsQueryParityTests`, `AnalyticsParameterFuzzTests`, `JusticeHostHandlerTests` IDOR cases, `AnalyticsExportGuardsTests` green |
| W-B5b | B5 | Reach unchanged | `JusticeReachTests` green before (on the pre-B5 tip) **and** after |
| W-B5c | B5 | Existing e2e unchanged | `run_e2e.py --lane N --only "test_p0_07*,test_p0_09*,test_qa02_gaps_l2*,test_ch_chores*"` all pass, no edits to those files (`git diff` empty for them) |
| W-B5d | B5 | New e2e passes in he-IL and en, 380 px no horizontal scroll, light + dark screenshots attached | `run_e2e.py --lane N --only "test_justice_redesign*"`; screenshots in the lane evidence folder, listed in the report |
| W-B5e | B5 | Exit grep clean | the §7.7 B5 exit check output pasted in the report |
| W-B6a | B6 | Old code retired, no dangling references | `JusticeRetiredCodeTests` green; `grep -rn` for the §4.10 names in `Services/ Pages/ wwwroot/ ShiftManager.Tests/` finds nothing; `Models/JusticeEnums.cs` crefs changed; no CS1574 |
| W-B6b | B6 | Help and release notes updated, EN + HE, mention compare + basis | `HelpPagesContentTests` (+3) green; the three release-notes files contain the §9.4 bullets (reviewer reads them) |
| W-B6c | B6 | Dead resx keys removed from **both** files, none still read | grep proof in the report; `LocalizationDriftTests` green |

### 10.2 Whole plan

| ID | Criterion | How it is verified |
|---|---|---|
| W-N | Full suite **10106/10106** (= 9638 + 468; or B0's baseline + 468 if another plan merged first), Node **1547/1547** (= 1520 + 27, same rule), on the final `notes-excel` tip; the new test **names** match §7.7 | Release build, `dotnet test -c Release --no-build -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1`, `node --test tests/js/`; the totals quoted; any extra case named; `dotnet test --list-tests` diff vs B0 attached |
| W-G | All seven golden datasets (§7.4) pass, and **no golden expectation was edited after its RED commit** | the named tests green; the e2e reads the G3, G3b, G5 and G6 numbers on the golden lane; `git diff <batch RED commit>..<batch merge> -- <that batch's golden test files>` shows no changed or removed expected-value line (the reviewer reads it) |
| W-W | **No new build warnings** | `dotnet build -c Release --no-incremental -flp:"logfile=<scratch>\warn.log;warningsonly"` on B0 and on the final tip; for every (warning code, file) pair, the **count** on the final tip ≤ B0's count (line numbers ignored), so a new CS8618 in an already-warning file is caught |
| W-R | resx EN / HE parity | `LocalizationDriftTests.EveryKeyHasPairInBothFiles` and `PlaceholdersMatchAcrossCultures` green; `ResxJusticeKeysTests` green |
| W-C | Contrast of every tag, bar, greyed and locked row, light and dark | `JusticeTabsContrastTests` green **and** the light / dark e2e screenshots attached (W-B5d) |
| W-RTL | RTL correct | e2e in he-IL: the bar grows from the right, numbers read left-to-right, compare lines read "קודם 28 ← עכשיו 35 (+7)"; `JusticeTabsCssSourceTests` (logical properties only) green |
| W-A | Authorization negatives pass | W-B4d + W-B5a green on the final tip |
| W-M | Migration safe | W-B4b green and W-B4c done (repeated on the final tip in B6) |
| W-P | **Performance for 60 people**: (1) SQL commands per tab build are a fixed number (≤ 10), the same for 6 and 60 people, and exactly double with compare; (2) the xUnit perf fixture (60 people, 92 days) builds each tab in a median under 1,500 ms (loose ceiling); (3) **on a spare lane with the golden + dense data, the full page of each tab answers with a median TTFB ≤ 500 ms without compare and ≤ 900 ms with compare** (5 warm requests, other lanes idle) | (1) `ShiftsChoresQueryBudgetTests`, `OnCallQueryBudgetTests`; (2) `FairnessPerformanceTests`; (3) a timed `curl -w "%{time_starttransfer}"` loop (or the `bv08`-style probe) against `/Admin/Analytics?tab=…` after login, numbers in the report |
| W-H | Help + release notes | W-B6b |
| W-D | Old code retired | W-B6a |
| W-O | Owner acceptance | §10.4 done by the owner on a spare lane, every step "as expected", or each deviation fixed and re-checked |

### 10.3 What does **not** count as done
- A green run whose **count** differs from §7.3 without each difference named.
- "Tests pass" from a Debug build, a parallel run, or an incremental build after a merge (stale assembly risk).
- Any golden number changed to match the code. A golden number changes only if this plan's rule changes, with the controller's written agreement and the hand calculation redone in the plan.
- A weakened, skipped or deleted existing test that is not in §2.5's fate table (e.g. editing `test_p0_09` to pass).
- A new build warning, even "harmless".
- A key in one resx file only; a Hebrew string with "חברה" for Company (must be דסק).
- Contrast checked only in light theme, or only by eye.
- A migration checked only on an empty template, or on the live `app.db` of :5000 or lane 1.
- The CSV or the fragment showing a name / number the page hides (a negative that only checks the status code).
- The drawer at 380 px needing horizontal scroll, or a figure shown on the full page that the drawer cannot show.
- Help or release notes in one language only, or silent about compare and basis.
- Any reference to retired members left in code, tests or comments (except the migration history).
- Lane 1 touched (the read-only `pt_kit.py snapshot` of §7.8 is the one allowed read), the :5000 app or its `app.db` touched, `SM_TEST_PWD` printed, a push, a merge into dev / release, an amend, or a hand edit of `FinalProductPublish`.

### 10.4 Definition of done and owner acceptance checklist

**Definition of done:** every W-row of §10.1 and §10.2 is "pass" with its evidence in the batch reports; nothing in §10.3 applies; the Opus review of each batch (project rule, `08_HANDOFF_PLANNED_LATER.md`) has no open finding; all batches are merged `--no-ff` into `notes-excel` (not pushed unless the owner asks); the owner has completed the checklist below.

**Owner acceptance checklist** (≤ 15 steps; on a spare lane started from your playtest snapshot plus the golden data (§7.8); the controller gives you the lane address and the account; the password is the one you already use for test accounts):

| # | Do this | You should see |
|---|---|---|
| 1 | Sign in as the golden viewer account the controller names and open the first link the controller gives you (Admin ▸ Justice, molecule **Justice Golden A**, a 4-week window around today). | Three tabs: Shifts, Chores, On-call. Shifts is open on those dates. |
| 2 | Look at the people's Totals. | Each reads "total = done + planned" (for example `5 = 4 + 1`), next to Average **4.0** (108 shifts ÷ 27 people), Difference and %. |
| 3 | Switch **People → Desks**. | Desk **S** (7 people): `35 = 30 + 5`, 5.0 each, fair share 28.0, +7.0, +25%, ▲. Desk **L** (20): `73 = 60 + 13`, 3.7 each, 80.0, −7.0, −9%, no tag. Desk **Z** greyed: "No one here does these shifts". |
| 4 | Switch the basis to **Equal share**. | Only Fair share / Difference / % and the tags change: S 54.0, −19.0, −35% ▼; L 54.0, +19.0, +35% ▲. The totals do not change. |
| 5 | Switch back to **By size**, then click desk **S**. | S's 7 people (one of them with 0), compared with the whole molecule's average (4.0). "← All desks" takes you back. |
| 6 | Open the second link (molecule **Justice Golden B**), Desks. | Desk **T** (3 people): `21 = 18 + 3`, 7.0 each, fair share 12.9, +8.1, +63%, but **no ▲ tag**: fewer than 4 people. |
| 7 | Back on Golden A, Desks: choose **Compare with → Previous period**. | Each row gains "Then" and "Change": S then 28 → now 35, +7; L then 80 → 73, −7. Press the Previous arrow: S shows 28 and L 80, the same as the "Then" column. |
| 8 | Clear the comparison. | The Then / Change columns disappear. |
| 9 | Open the **Chores** tab and go down to Golden A › desk **Z**. | A `16.0 = 16.0 + 0.0` hours, 2 chores, average 8.0, +8.0, +100% ▲; D 0.0, −8.0, −100% ▼; E greyed under "Not doing chores (1) · not in the average". |
| 10 | Open the **On-call** tab, Hakam table. | 7 people, average 1.0; P10 `2 = 1 + 1`, +1.0; nobody tagged (1 day is below the 2-day floor); P4 and P11 in the collapsed "Switched off" section. |
| 11 | On **Admin ▸ Users**, untick **P10**'s Hakam pool, then return to On-call. | P10 is now under "Switched off"; 6 people, average 0.8. |
| 12 | Switch the site to Hebrew and repeat steps 3 and 7. | Same numbers; bars grow from the right; "קודם 28 ← עכשיו 35 (+7)"; "+7.0" and "−19.0" keep their sign on the left. |
| 13 | Switch to the dark theme. | Every tag, bar, greyed and locked row is readable. |
| 14 | Open the **Shifts calendar** of Justice Golden A, press ⚖. | The drawer shows the Shifts tab for the calendar's own dates, in two- or three-line rows with the same numbers, no sideways scrolling; "Open full view" opens the same view on the full page. |
| 15 | On the full page press **Export CSV** and open it in Excel. | The same numbers as on screen, in Hebrew without broken letters, plus Then / Change columns if compare is on. |

## 11. Owner decisions (settled) and plan defaults

**Settled by the owner (2026-12-16):**
- **D1 — who may edit the on-call pool:** the existing user-edit gate (AdminAccess, or "Edit company users" for the person's desk), the same as "Participates in Chores" (§6.4).
- **D2 — drawer candidates outside the compared group:** yes, listed last under "Not counted in this average" (on-call: not in that duty's pool; shifts: no job type / not doing shifts; chores: not doing chores). **Confirmed logic:** the on-call pool starts at a person's first assignment (§4.6), so a person must be offerable **before** they are in the pool; hiding non-members would leave a new duty type, or an empty pool, with no one to offer. Pinned by `JusticeHelperRebaseTests` (§7.7 B5).
- **D3 — group tags need ≥ 4 eligible people in the group itself:** kept, and **generalized** to every group row (Shifts desks, Chores job types / molecules / desks, On-call 🔒 rows) under both bases. By size makes it *more* important, not less: in a 2–3 person desk one person's extra week swings the per-person figure by a third or more (G3b). The exact numbers and % still show; only the ▲ / ▼ tag is withheld.

**Open owner decisions:** none.

**Defaults chosen by the plan (not questions; the owner can veto):**
- custom range cap 92 days;
- week starts Sunday;
- today counts as done;
- HQ desks excluded (as today);
- the four seeded test desks are hidden by exact slug;
- waivers and chore categories don't affect who counts;
- the calendar's own tab doesn't narrow the Shifts tab;
- single-child levels auto-skip;
- on-call "Where to focus" becomes area-aware, and is listed only for the viewer's own area;
- On-call names follow today's visibility (locked 🔒 molecule rows elsewhere);
- the Shifts tab keeps today's exposure for desk-scoped Justice viewers (the whole molecule's people);
- grant 134 stays dormant;
- CSV `Generated` stays in UTC.
- the drawer's period mirrors the calendar view exactly (Month = the calendar's own "start + one month" window, §4.5);
- the drawer's Shifts "Where to focus" leaves out area-wide shift types that belong to no molecule (they are not counted either);
- candidate reach keeps today's odd fallback (when a desk has no eligible people, every active user of the desk is listed) — kept on purpose so nothing changes silently; it can be tightened later as its own change;
- **By size** is the default basis at group levels; capacity / target weighting retired, `JusticeTargets` rows kept dormant (§4.4);
- compare presets: previous period, same dates a month earlier, custom (≤ 92 days); both periods count today's eligible people;
- the drawer gets compare too (select + compact third line);
- Desks mode attributes work to the person's home desk (as today's per-desk view) and lists only counted desks;
- sparkline (X1) and On-call desk breakdown (X2) left out.

## 12. Review log (how this plan was checked, 2026-12-16)

- **Helper 1 — test inventory** (read-only): 168 direct Justice test cases; 47 keep, 57 mechanical edits, 21 substantive rewrites, 43 delete. Per-file fates in §2.5.
- **Helper 2 — calendar rules** (read-only): nothing buckets shifts today; a job-type mismatch is only a warning; HOME / OFFLINE are assignable by everyone (§2.2).
- **Reviewer — breakage hunt** (read-only): 1 BLOCKER (On-call names wider than the On-call calendar → locked per-molecule rows, §4.7 / §6.2), 11 major, 15 minor. All addressed in §2–§9.
- **Citation check** (read-only): ~320 file:line items, 6 wrong lines fixed; 2 substance gaps (no `JobTypeService` tests, no host-handler tests) turned into new B3 / B5 work.
- **Fresh-implementer pass** (read-only): 3 blockers (builder contract, hole-label localization, Chores drawer start state), 15 major, 12 minor; ~85 citations spot-checked, 0 wrong line numbers, 3 wrong meanings (CSV key, on-call roster, shift reach). All addressed: §4.1, §4.2, §4.4, §4.5, §4.7, §4.8, §4.9, §5.1–§5.6, §6.3, §6.4, §7, §8.

**Revision 2 (2026-12-16, the owner's changed requirements + the coordinator's test-strategy request)**
- **Owner requirements folded in:** A/B compare kept and redesigned (R11, §4.2 façade + `FairnessCompareMerge`, §4.5 presets); "By size / Equal share" kept, redefined by eligible headcount (R9, §4.4; capacity / target maths retired, targets dormant); Shifts People | Desks (R10, §4.7 step 7b); exact numbers everywhere (R12, §4.4 formats, §5.2 compact lines, §5.3 columns, §9.2 CSV); D1–D3 settled (§11). Added §7 test strategy (layers, RED order, counts, golden datasets G1–G7, edge cases, regression guards, per-batch lists, golden lane + owner-DB migration check) and §10 win criteria with the owner checklist.
- **Test-design reviewer** (sonnet, read-only; question: "which realistic bugs would still pass these tests?"). It recomputed G1–G7, §4.4's worked example, the period examples and the counts: all matched. 28 findings (5 blocker, 13 major, 10 minor) + 5 false or unbuildable claims. All addressed:
  - golden data that could not tell right from wrong: G6 P11 / P12 (`CreatedAt` vs `Date`), G4b (match by `DomId`, then-rows in their own order, duplicate names), G3 traps (both provenance stamps, 0-shift eligible people, a non-DoesShifts person with shifts), G2e (person cells), G5 upper levels + `ItemCount` + G5c compare, G6b compare, G7 midpoints / zero sign / parts (§7.4);
  - golden lane inconsistent with the checklist (T in the same molecule changes every G3 number): own area, molecules A and B (§7.8, §10.4);
  - unbuildable: `FakeTimeProvider` not referenced → `Helpers/FixedClock.cs`; host page models have no clock → equality test + `JusticeHostClockSourceTests` (§7.1, §7.7 B5);
  - new tests: sentence XSS, bidi `dir="ltr"`, compact completeness (B2); fragment loader rejects redirects / non-fragments (Node B5); `AnalyticsQueryParityTests` (page / fragment / CSV resolve one query, incl. the week default at a UTC-vs-local edge), `AnalyticsParameterFuzzTests`, desk-scoped-viewer negatives (People mode exposure pinned explicitly, tautological 403-body checks replaced), reach-order case, CSV under fr-FR (B5); `cjt=0` (B2 / B3); query budget over desks / types / days / molecules / job types / duty types (B3 / B4); `SetAt` UTC, re-tick upsert, audit label (B4); whole-file `opacity` scan (B2); e2e drawer serialization, grid cell before any fragment, full page at 375 px;
  - win criteria tightened: warnings compared per (code, file) count; test names listed, not only totals; golden expectations unchanged since their RED commit (§10.2);
  - spec fixes: one request resolver for all three handlers (§5.1); full page never switches to compact rows (§5.2); the fragment loader checks `redirected` and the root marker (§5.2); sentence encoding and bidi rules (§4.4); stub and budget test files split per batch, so B2 ∥ B3 ∥ B4 share no file (§7.3).
- **Consistency and citation checker** (sonnet, read-only). Counts, batch lists and all arithmetic reconciled except where noted; all 96 new resx keys confirmed absent from both files; citations correct except 6 imprecise lines. Fixed: the G3 / G3b lane conflict (same as above); URL tokens (`2weeks`, `prev`, `month`) are not enum names → `FairnessTokens` + string binding (§4.1, §5.1); compare chip keys → `Justice_Compare_Active` / `_Clear` + `_SameGroup` (§5.3); R9 wording; the §7.8 digest procedure (the default `ignore` hides `__EFMigrationsHistory`, an empty new table never shows in a diff); Hebrew arrows of `Justice_Panel_AverageNow` / `TotalNow`; a retired name in a code comment; the B5 exit-grep exception; Month prev vs month-earlier decided by comparing ranges (§4.5); contrast pair count 14 → 18; §4.1 file list; orphan / misnamed keys (`Justice_Col_AverageDays`, group chip arias, `Justice_AverageTick_Aria` dropped, `Justice_Basis_BySize` value → "By size"); cell flag rule for small groups; display rounding of parts and of zero; lines 117 → 110-112, 15733-15735, 56-68, 179-196, 49-156, 730-734, `[MemberData]` 122; the unsupported "6.2.0 used db.py" claim removed; the lane-1 snapshot named as the one allowed lane-1 read (§10.3).
- **Counts after revision 2:** xUnit 9638 → **10106** (+468; B1 181, B2 114, B3 94 − 2, B4 70 − 1, B5 121 − 20, B6 4 − 93), Node 1520 → **1547**.
- **Open owner decisions:** none. Lane-1 snapshot (read-only) is the default source for the migration check; the :5000 database is used only if the owner asks.
