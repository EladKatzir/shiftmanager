# 02 — Architecture and Wiring (current state, `notes-excel` @ `e02fd55`)

> Layer B ("codebase reality") with pointers to Layer C ("runtime reality", see `03_BROWSER_VERIFICATION.md`).
> Every statement is marked **[V]** browser-verified this session, **[C]** read in code this session, or **[M]** carried from
> project memory/earlier reports and re-checked only where stated. Line numbers are from `e02fd55` and will drift.

---

## 1. Platform facts that constrain the design

| Fact | Evidence | Consequence for the redesign |
|---|---|---|
| ASP.NET Core 8 Razor Pages, SQLite, EF Core **9.0.9** (`ShiftManager.csproj`) | [C] | No rowversion on SQLite: optimistic concurrency must use an explicit integer token (`[ConcurrencyCheck]`), the pattern `ShiftInstance.Concurrency` already uses. |
| Migrations run at startup: `await db.Database.MigrateAsync()` (`Program.cs:615`) | [C] | Schema + code ship together; this release applies three migrations on first start (`05` §4: `ApiKeyOwnerHashOnly`, `ApiKeyVacuum`, then `AddCalendarAnnotations`). `migrations script --idempotent` is not supported on SQLite [M]. |
| Static JS/CSS served through **WebOptimizer** (`Program.cs:55-61`, `UseWebOptimizer` `:1899`); publish adds pre-built cache files ("Adding WebOptimizer cache files to publish output") | [C][V] served assets are one-line minified and contain current string literals | After any JS/CSS change: rebuild **and** restart; verify a string literal in the served file. `calendar.css` is `@import`ed from `site.css` (`site.css:13`) with no cache-busting → put new styles in a separately linked file with `asp-append-version`. |
| Code "tenant" = **Company/desk** (`ITenantResolver.GetCurrentTenantId()`, `IBelongsToCompany` query filters) | [C] | The spec's "tenant" (above molecule) is **not** the code's tenant. See §2.2 terminology. |
| Test suite: 2161 tests, all green at `e02fd55` (Release, serialized) | [V] `dotnet test -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1` → Passed 2161, 6 m 38 s | Baseline for every phase gate. Parallel runs produce phantom failures [M]. |
| The user's own dev app runs from `bin\Debug` on :5000/:5001 | [V] process 130456 | `dotnet build`/`test` in Debug is blocked while it runs (CLAUDE.md §3). Use `-c Release`, or publish to a separate folder. |

---

## 2. Organizational hierarchy and identity

### 2.1 Entities [C] (dev data counts [V])

```
Project (1: "Shifty")
 └─ Area (1: "190")                      JobType (6) — AreaId required, MoleculeId optional
     └─ Molecule (10; Type: 0 Workforce, 1 Tech, 2 Helper, 3 System)   e.g. Alhut/BR/Text/Hakam area-wide; ProjectManager/Techno → molecule 6
         └─ Company = "desk" / דסק (37)  (Company.MoleculeId)
             └─ Users (616)  AppUser.CompanyId = HOME desk; CompanyMembership = extra desks (17 rows, some cross-molecule)
```

* `ShiftType`: `Scope` Company/Molecule/Area, `MoleculeId?`, `JobTypeId?` (null = shared across job types, or Tech), `CompanyId?`, `CategoryId?`, `AreaId?` (`Models/ShiftType.cs`).
* `ShiftInstance`: **one row per (ShiftTypeId, WorkDate)**, no MoleculeId column, `CompanyId` = shift type's company or the *caller's* company (`Table.cshtml.cs:485,885`). Lookups are `FirstOrDefault(ShiftTypeId && WorkDate)` with no molecule filter.
* `ShiftAssignment`: `UserId?` (null = empty capacity slot), `TraineeUserId?`, `Note` (500, **F**), `SourceTimeOffRequestId?`, `CompanyId` = **employee's** company (`ShiftAssignmentService.cs:427-432`).
* `ShiftTab` (לשונית) per (MoleculeId, JobTypeId?), N:N to shift types (`ShiftTabShiftType`) and companies (`ShiftTabCompany`). Molecule 1 / job type 1 has tabs "Geo", "Tacti" [V].
* `OnDuty`: **global**, no company/molecule/area columns; `Notes` (**E**) (`Models/OnDuty.cs`).
* `Chore`: `CompanyId` (= assignee's company), `MoleculeId?` (nullable legacy), `Notes` (**D**).
* `TimeOffRequest`: `Type` Vacation=0/After=1/DayAt=2, `Status` Pending=0/Approved=1/Declined=2/Canceled=3/**PendingSecondApproval=4**, `Label` (**H**), `Reason` (**G1**), `Private` (approver routing), **`LeaveGroupId`** (fan-out copies of one logical leave across a multi-company user's desks).

### 2.2 Terminology mapping (spec ↔ code)

| Spec term | Code reality | Notes |
|---|---|---|
| Tenant (T) | **No direct equivalent.** Code "tenant" = Company. The org root is `Project`. Dev data: 1 Project, 1 Area. | **Decided (PDR-09):** spec tenant = **Project** (in practice the whole deployment). PDR-09. |
| Desk / company | `Company` (Hebrew UI: דסק) | Overview is desk-scoped. |
| Molecule | `Molecule` | Chores calendar scope; Shifts calendar scope (with job type). |
| Job type | `JobType` — **area-scoped**: the same `JobTypeId` exists in every molecule of the area | A Shifts calendar is `(MoleculeId, JobTypeId)`; JobTypeId alone collides across molecules. |
| "Job Type A's Shifts calendar" | `CalendarScope(MoleculeId, JobTypeId?, TabId?)` (`Services/ICalendarDayNoteService.cs:14`) | `JobTypeId == null` ⇔ Tech molecule [C][M]. `TabId == null` = synthetic "All" view. |
| On-Duty calendar | Page `/Calendar/OnCall`, scoped by **AreaId** (view filter over global OnDuty rows) | Not molecule-scoped. Realtime group `oncall-{areaId}`. |
| Overview | `/Calendar/Overview`, scoped by the **switcher-aware** current company | Rows = users whose HOME company is the desk (`Overview.cshtml.cs:198-224`). |
| Team | `/Calendar/Team`, `(SelectedCompanyId × SelectedJobTypeId)` | Same builder as Overview; `data-calendar-type="overview"` [V]. |

### 2.3 Identity facts that break naive keys [C][V]

* Shift type 1 = "Morning" in Alhut, shift type 4 = "Morning" in Text (same name, different job types) [V DB].
* Shift types 7/8/55/56/57 in molecule 1 have `JobTypeId NULL` → rendered on **both** the Alhut and Text calendars (`Shifts.cshtml.cs:517-521`). A key of `(ShiftTypeId, Date)` would leak an annotation between the two calendars.
* Area-scoped shift types are rendered on every molecule of the area (`Shifts.cshtml.cs:512-515`) but their instances are not loaded by `GetShiftInstancesAsync` (filters `ShiftType.MoleculeId == moleculeId`, `ShiftCalendarService.cs:48-65`).
* A person can appear as **several rows** in one grid (mirrored category rows, distribution-list sections — `Shifts.cshtml.cs:799-802, 979-986`); `data-row-id` is intentionally not unique.
* `user-` row prefix is shared by Shifts-By-Person, Chores, Overview and Team; `_CalendarRow.cshtml:53-55` infers `rowKind="chore"` for every `user-` row (Justice markers).
* Rosters are **home-company based** in every calendar: Shifts By Person (`GetUsersForCalendarAsync`: active, not GroupUser, home company in molecule, job type match), Chores (Standard, active, `DoesChores` or a chore category, company in molecule — `Chores.cshtml.cs:476-487`), Overview (home company == desk, Standard), Team (home company + job type, Standard, active). CompanyMembership only feeds eligibility/tab prioritization, never rosters [C].

---

## 3. Calendars — wiring summary

| | Shifts By Shift | Shifts By Person | Chores | On-Call (On-Duty) | Overview | Team |
|---|---|---|---|---|---|---|
| Page | `Pages/Calendar/Shifts.cshtml(.cs)` `Mode=shift` | same, `Mode=user` | `Pages/Calendar/Chores.cshtml(.cs)` | `Pages/Calendar/OnCall.cshtml(.cs)` | `Pages/Calendar/Overview.cshtml(.cs)` | `Pages/Calendar/Team.cshtml(.cs)` |
| Scope | (Molecule, JobType?, Tab?) | same | Molecule | Area (or all) | current company (switcher-aware) | (Company, JobType), company ∈ ViewShifts∪ViewAllShifts∪own |
| Row id | `shift-{shiftTypeId}` | `user-{id}` | `user-{id}` | `dutytype-{typeValue}` | `user-{id}` | `user-{id}` |
| `data-calendar-type` | shifts | shifts | chores | oncall | overview | **overview** |
| Edit gate (`IsReadOnly=!CanEdit`) | `HasGrantWithScopeAsync(AssignShifts, molecule, jobType)` `:310` | same | `HasGrantAsync(AssignChores)` **unscoped** `:179` | `HasGrantAsync` of ManageOnDuty/AssignHakam/AssignKatzin/**EditOnCallCalendar**, unscoped `:177-180` | `!WriteOverviewNotes` (`OverviewCalendarBuilder.cs:103`) | always read-only (`canEditNotes:false`) |
| Note gate (`CanWriteNote`) | CanEdit ∨ WriteOverviewNotes `:314` | same | same `:180` | same `:181` | `CanEditNotes = WriteOverviewNotes` | — |
| Time-off entry | `CanEnterTimeOff = CanEdit` | same | — | — | `HasCalendarAssignPermissionForCompanyAsync` | same |
| Realtime group | `shifts-{m}-{jt??0}` | same | `chores-{m}` | `oncall-{areaId}` | `overview-{companyId}` | **none** (Team does not initialize realtime) |
| Refresh on event | `triggerCalendarRefresh` (in-place grid swap) | same | **`location.reload()`** (skipped while a QE input is open) `Chores.cshtml:361-383` | **`location.reload()`** `OnCall.cshtml:337-359` | **`location.reload()`** `Overview.cshtml:264-285` | n/a |
| Grid when 0 rows | hidden (`Shifts.cshtml:337`) | hidden | hidden (`Chores.cshtml:241`) | hidden (`OnCall.cshtml:225`) | hidden (`Overview.cshtml:153`) | hidden (`Team.cshtml:190`) |
| Keyboard nav (`calendar-keyboard-nav.js`) | loaded | loaded | loaded | loaded | **not loaded** [V] | not loaded |
| Quick Entry | users + "Add day note" | shifts, chores, duty, time-off | chore types; note mode when QE off | users **and duty types** (B1) | time-off only (`data-can-assign=false`) | time-off only |
| Draft Mode | yes | yes | yes | yes | no | no |

Dev-data sizes for molecule 1 [V]: By Shift 8 rows, By Person 80 rows, Chores 110 rows, On-Call 3 rows, Overview (desk 1) 41 rows, Team (desk 1 × Alhut) 20 rows.

---

## 4. Shared grid component: `ExcelCalendarTable`

Files: `ViewComponents/ExcelCalendarTableViewComponent.cs` (view models + row-order/column-width application), `Pages/Shared/Components/ExcelCalendarTable/Default.cshtml` (table, header, day notes, panel), `_CalendarRow.cshtml` (row + cells). **Confirmed still the single grid for all six views** [C][V].

### 4.1 View model (`ExcelCalendarTableViewModel`)
`StartDate/EndDate/ViewMode`, `IsReadOnly`, `CanEnterTimeOff`, `CalendarType`, `Rows`, `Groups`, `DraftSessionId`, `RequiredGrantNameKeys`, `RowMode`, `TotalRows`, `RowOrderContextKey`, `ColumnWidthContextKey`, `ColumnWidths`, **`DayNotes`** (date → `List<DayNoteView>`), `CanWriteNote`, `DayNotesScopeIsAllTab`, `CurrentUserId`, and the unit-tested rule `CanDeleteDayNote(...)` (`:117-122`).

Cell model: `ExcelCalendarCell { Assignments, Overlay, Note, Capacity, DefaultCapacity }`; chip model `ExcelCalendarAssignment` (Id, Name, SubLabel, **Role**, UserId, ShiftTypeId, DraftChoreKey, IsHome, IsBusyElsewhere, IsCommitment, **IsRemovableByViewer**, SourceTimeOffRequest*); overlay `ExcelCalendarOverlay { HasVacation, DayAtLabel, HasChore, HasOnDuty, HasTextEntry, TextEntryTexts, HasOverviewNote, OverviewNoteText, OtherItems }`.

### 4.2 Rendering rules that matter here [C][V]

| Rule | Location | Effect |
|---|---|---|
| `cell.Note` renders **only when the cell has no assignments** (`else if (!string.IsNullOrEmpty(cell?.Note))`) | `_CalendarRow.cshtml:273-276` | Overview C note disappears behind any chip [V]. |
| `Role` is written into an inline style: `style="--_role-color: {Role}"` and `data-role-color` | `_CalendarRow.cshtml:113-114,162-176` | `OnCall.cshtml.cs:572` sets `Role = o.Notes` → **OnDuty.Notes injected as CSS** [V]. Chore chips use `ChoreType.Color`, overlay chips `cfg.Color`. |
| Note chips are `ExcelCalendarAssignment` with `Role="text-entry"` (B, real Id → ×) or `Role="overview-note"` (C, Id 0, never removable) | `Shifts.cshtml.cs:1430-1453`, `Chores.cshtml.cs:719-742` | Legacy notes compete with assignments for chip space. |
| By Shift / On-Call show B as text badges and C as a 📋 icon with tooltip, **only for assigned people** | `Shifts.cshtml.cs:1299-1329`, `OnCall.cshtml.cs:579-605` | [V] BV-07/07c. |
| `+` button rendered when `!isReadOnly || canEnterTimeOff`; absolute, top 2 px, `inset-inline-end` 2 px, 18 px (36 px always-visible on touch) | `_CalendarRow.cshtml:95-98`, `calendar.css:3526-3557,3754` | A new corner marker must not use the top inline-end corner. |
| Capacity badge is a plain `<div>` "assigned/required" | `_CalendarRow.cshtml:100-106` | [V] read-only. |
| Day notes (A) in `<th>`: up to 0/1/2 inline chips by column width + trigger + `<template>`; × only when `CanDeleteDayNote` | `Default.cshtml:27-41,136-234` | [V] BV-02. |
| Day-notes panel is rendered once per grid and **portaled to `document.body`**; re-adopted after a grid swap | `Default.cshtml:359-392`, `wwwroot/js/calendar-day-notes-panel.js` | Proven pattern for any new panel/editor that must survive refreshes. |
| Row count beyond 50 is hidden (`display:none`) and revealed in batches on scroll | `wwwroot/js/calendar-lazy-rows.js` | [V] cells of hidden rows have zero size until revealed. |

---

## 5. Front-end modules and event flows

| Module | Role | Key facts |
|---|---|---|
| `calendar-inline-edit.js` | Write helpers (`quickAddShift/Chore/OnDuty/TextEntry/DayNote/TimeOff`) and **`triggerCalendarRefresh` → `_doCalendarRefresh`** | Re-fetches `location.href`, `replaceWith` of the whole `.excel-calendar`, restores scroll/focus, fires `calendar:grid-refreshed` (`:19-97`). Focus is sampled **before** the fetch. No awareness of open editors. |
| `calendar-quick-entry.js` (2,194 lines) | Quick Entry: toggle, typeahead, slash palette, note mode (Chores), commit paths, help modal | State in `localStorage['quickEntryActive']` — **per browser, shared by all calendars and accounts** (`:28,1919-1966`). Input is **appended inside the cell** (`:1141`). Blur closes and discards (`:1399-1406`). On-Call routes any picked item by row prefix (`:1542-1544`, **B1**). Tab with no arrowed item advances without commit (`:1364-1377`) — but on Shifts the "Add day note" fallback is auto-selected, so Tab **commits a day note** [V]. Refresh-survival observer watches the old grid node and cannot see `replaceWith` → input lost on refresh [V]. |
| `calendar-bottom-sheet.js` | `+` sheet (desktop+touch) and **touch cell handler** | `isTouchDevice()` = `ontouchstart` ∨ `maxTouchPoints>0` ∨ `pointer:coarse` (`:78-82`) → on touch-capable devices a **capture-phase** click handler opens the sheet for every cell click (`:1413-1431`), pre-empting Quick Entry, Chores note mode and any future click-to-edit [V]. `extractCellData` (`:1333-1403`) is the shared cell parser. |
| `calendar-keyboard-nav.js` | Arrow navigation (RTL-aware), Enter/Space activation | Delegated on `document`; Enter → QE `activateCell` or `+` click (`:166-212`). Loaded on Shifts/Chores/On-Call only. |
| `calendar-realtime.js` | SignalR client + shadow refresh | Groups per §3; default handler = page `onRefresh`; refresh also on `window.focus` (>15 s) and visibility (>30 s) (`:453-481`); legacy cell-click shadow selector `.excel-cell[data-editable]` matches nothing in the v2 grid. |
| `calendar-day-notes-panel.js` | A notes panel | Portal + re-render-in-place on refresh (header comment `:1-37`). |
| `calendar-fill-handle.js` | Fill handle | Targets `.assignment-cell` of the retired Table page → **dead** (0 elements) [V]. |
| Page inline scripts | `CalendarPageConfig` (Shifts: moleculeId, jobTypeId, activeTabId, tabPrioritize; Chores: moleculeId; Overview: moleculeId 0; On-Call: none), filters, draft buttons, Overview note modal + per-cell `dblclick` (`Overview.cshtml:311-414`) | Navigation is plain `<a href>` and `window.location.href = …` (`Shifts.cshtml:616-647`). |

### 5.1 Refresh flow (Shifts)

```
peer write ──SignalR──► CalendarRealtime handler ──► triggerCalendarRefresh()
   (coalesced: one in flight + one trailing)                 │
                                                             ▼
                          fetch(location.href) → DOMParser → liveGrid.replaceWith(fresh)
                                                             │  (every node inside the grid,
                                                             │   incl. an open QE input, is destroyed)
                                                             ▼
                          restore scroll + focus cell → dispatch 'calendar:grid-refreshed'
                          → lazy-rows, groups, sticky shadows, column-resize, row-reorder,
                            day-notes panel (re-portal), quick-entry (closes input if its cell is gone)
```
Overview / On-Call / Chores instead call `location.reload()` from their `refreshCalendarData` [C][V BV-03].

---

## 6. Write paths (UI → handler → endpoint → service → DB → response → refresh)

### 6.1 Shifts [C; V where marked]
| Path | Chain | Notes |
|---|---|---|
| `+` sheet / Quick Entry / Justice "make it real" | `quickAddShift` → `POST /Calendar/Table?handler=AssignEmployee` (`Table.cshtml.cs:801`) → grant check `AssignShifts` scoped to **caller's company** + shift's job type (`:833`) → instance get-or-**create before validation** (`:870-896`) → `ValidateShiftAssignmentAsync` (BusyService) → override token round-trip → `AssignShiftAsync` → SignalR `AssignmentChanged` → audit `ShiftAssigned` → client `triggerCalendarRefresh` | [V] instance 121 created by the first assignment; "already fully staffed" (`SHIFT_FULLY_STAFFED`) on a second user; client normally offers EnsureShiftInstance + `UpdateShiftStaffing`. No notification to the assignee from this handler [M]. |
| Remove (chip × twice) | `POST …handler=ClearAssignment` (`:1068`) → sets `UserId=null`, `TraineeUserId=null` (row kept as empty slot) | [V] assignment 51 kept with `UserId=null`; instance kept; Capacity Mode then shows `0/1`. |
| Other live handlers on the same page | `EnsureShiftInstance` (`:442`), `CreateShiftInstance` (`:571`), `AssignUserToSlot` (`:664`), `UnassignEmployee` (`:996`), `UpdateShiftStaffing` (`:1135`), `DeleteShiftInstance` (`:1282`), `AddTrainee`/`RemoveTrainee` (`:1387`,`:1496`), `ChangeUser` (`:1565`), `UpdateShiftMetadata` (`:1673`), `CreateCustomShiftType` (`:1742`), Draft handlers (`:1886-1987`), `DetachInstance`/`ResetInstanceToProgram` (`:2102`,`:2148`), **`FillRange`** (`:2458`) | `/Calendar/Table` GETs redirect to `/Calendar/Shifts` but POSTs are served (`Program.cs:2137-2194`). Class gate `Grant:ManagerHomeAccess`; per-handler `CanAssignForShiftScopeAsync` uses the **target** scope (`:2985-3005`) except `AssignEmployee`. |
| Alternate writers | Draft commit (`DraftLifecycle`), time-off materialiser (`HomeMaterialiserService`), swap approval, REST `Controllers/Api/V1/ShiftsController.cs` | Not changed by the redesign; must stay unaffected. |

### 6.2 Chores [C; V]
`quickAddChore` / `+` sheet → `POST /Api/Calendar/QuickAddChore` (notes ≤ 1000 accepted, UI sends `notes:null` [M]) → `ChoreService.CreateChoreAsync` (BusyService; past dates refused) → audit + notify assignee → refresh. Delete: `/Api/Calendar/DeleteChore` (Undo toast → `RestoreChore`). Alternate writers: REST `ChoresController`/`ChoreApiService`, `ImportService:980`, `ChoreTemplateService` stamping (`ChoreService.cs:875`), Draft commit (`DraftChoreService.cs:245`), retired `/Chores/Calendar` and `/Public/Chores` POST handlers. [V] untyped chore chip shows the title; notes are not shown anywhere on the Chores calendar; `/My` shows them to the assignee.

### 6.3 On-Duty [C; V]
`quickAddOnDuty` → `POST /Api/Calendar/QuickAddOnDuty` (`CanUserManageOnDutyAsync`, notes ≤ 1000, moleculeId only for override-token scoping) → `OnDutyService.CreateOnDutyAsync` → refresh. Delete `/Api/Calendar/DeleteOnDuty`. Alternate: REST `OnDutyController`/`OnDutyApiService`, `DutyRotationService:320` (generator, no UI caller [M]), Draft commit, retired `/Public/OnDuty` POST. Officer-rank rule enforced for some duty types [V: `OFFICER_RANK_REQUIRED` for Lead].

### 6.4 Time off [C; V]
| Path | Chain |
|---|---|
| Calendar Quick Entry / sheet ("vacation", "after", "day at X"; Hebrew too) | `quickAddTimeOff` → `POST /Api/Calendar/QuickAddTimeOff` → `VacationApprovalService.CreateApprovedManualTimeOffAsync` (assign-tier for the TARGET's company, no self-entry) → `ProcessApprovalSideEffectsAsync` → `HomeMaterialiserService.SyncMaterialisedHomeRowsAsync` (FF_HOME_UNIFICATION). [V] DayAt → approved request + HOME row; Vacation → HOME (day) + HOME_AM "After" (next day). |
| Employee request | `/My/Requests` form (`_TimeOffRequestForm.cshtml` → `OnPostTimeOffAsync`) → Pending (fan-out via `LeaveFanoutService`) → approval flow (`/Requests`). [V] pending request not displayed on calendars. |
| Cancel from calendar HOME chip | `openCancelOrShortenDialog` → `POST /Api/TimeOffRequest/{id}?handler=Cancel` → `CancelRequestAsync` (requester + Pending only, `VacationApprovalService.cs:797-801`) → **400** for approved leave [V B2-A]. |
| Delete approved leave | `/Requests` → `OnPostDeleteTimeOffAsync` (`Requests/Index.cshtml.cs:654`) → removes the request **without** materialiser sync → HOME/After rows remain with `SourceTimeOffRequestId=NULL` [V B2-B]. |

### 6.5 Legacy notes write paths (A/B/C) [C; V]
| | A `CalendarDayNote` | B `CalendarTextEntry` QuickEntry | C `CalendarTextEntry` OverviewNote |
|---|---|---|---|
| UI | Shifts QE "📝 Add day note" (both modes) | Chores cell click with QE off ("Add a note…", 200) | Overview double-click → `#noteModal` |
| Endpoint | `POST /Api/Calendar/QuickAddDayNote` (always inserts; empty rejected; 500; ≤ +2 y; past allowed) | `POST /Api/Calendar/QuickAddTextEntry` (200; today..+2 y) | `POST /Calendar/Overview?handler=SaveNote` (upsert; empty = delete; 500) |
| Authorization | `HasCalendarNotePermissionAsync` + molecule viewable (`ShiftCalendarAccess`) + two-sided Tech/job-type rule + tab belongs to (m, jt) | `HasCalendarNotePermissionAsync` + `CanReachUserForNoteAsync` (molecule-wide note scope) | `HasGrantAsync(WriteOverviewNotes)` + target's HOME company == current desk |
| Delete | `POST /Api/Calendar/DeleteDayNote` (author or `AssignShifts(m, jt)`; null-molecule guard) | `POST /Api/Calendar/DeleteTextEntry` (row owner, author, or assign-tier for the row user's company; refuses C) | same SaveNote with empty text (audit entityId 0) |
| Notification | none | in-app (+gated email) to the subject unless self [V in-app row] | none |
| Audit | `DayNoteSaved`/`DayNoteDeleted` | `TextEntryCreated`/`TextEntryDeleted` | `OverviewNoteCreated/Updated/Deleted` |
| Realtime | `DayNoteChanged` → `shifts-{m}-{jt}` | `TextEntryChanged` → `shifts-{m}-0` (only Tech pages join) [V no live update on Chores] | `NoteChanged` → `overview-{c}` → peers `location.reload()` |

---

## 7. Notes inventory (A–H, retired, admin)

| Id | Model / storage | Represents | Create path (UI) | Writers (code) | Readers (code) | Displayed where | Browser status this session | Edit / delete | Read scope | Notifications | Limits | Audit | Exports/integrations | Activity |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| A | `CalendarDayNote` (MoleculeId, JobTypeId?, TabId?, Date, Text 500, CompanyId=writer desk, CreatedByUserId SetNull) | Message on one date of one Shifts calendar (tab-scoped; All unions) | Shifts QE "Add day note" | `QuickAddDayNote`; migrations | `Shifts.OnGet` → `CalendarDayNoteService.GetDayNotesForCalendarAsync`; `DeleteDayNote` | Shifts headers (both views); panel | **[V]** create, header both views, not other job type, not real tab, not other calendars; delete 403/200 rules | no edit; delete author or AssignShifts(m,jt) | everyone who can open the calendar (cross-desk [V]) | none | 500, past ok, ≤ +2 y | yes | none | 2 historical rows in dev DB (molecule 9, unreachable) |
| B | `CalendarTextEntry` EntryType 0 (UserId, Date, Text 500 col / 200 endpoint, CompanyId = subject's desk) | Short person/day note | Chores cell click (QE off) | `QuickAddTextEntry`; `CalendarTextEntryService.AddAsync` | Shifts (by person chips, by shift badges), Chores chips, On-Call badges, Overview/Team badges | as listed | **[V]** create; chip with × (Chores, By Person); badge on By Shift/On-Call only when assigned; badges on Overview/Team | delete only (rules §6.5) | molecule-wide (no viewer-desk filter) | in-app (+email gate) to subject | 200, today+ | yes | none (not in personal export) | 0 rows in dev DB |
| C | `CalendarTextEntry` EntryType 1 (UserId, Date, CompanyId = desk; one per (user,date,desk) by service only) | One mutable note per person/day per desk | Overview double-click | `Overview.OnPostSaveNoteAsync` → `SetOverviewNoteAsync` | Overview (`cell.Note`), Shifts/Chores chips + By Shift/On-Call icon (viewer desk only), Team (own desk only [V]) | as listed | **[V]** create; hidden behind chips; blank editor on reopen; silent overwrite; Delete always visible; any WriteOverviewNotes holder can overwrite; cross-desk Team shows none | edit/replace/delete by any WriteOverviewNotes holder in the desk | desk-scoped | none | 500, any date | yes (delete entityId 0) | **personal data export** (`UserDataExportService.cs:250-266`) | 0 rows in dev DB |
| D | `Chore.Notes` (+`ChoreTemplate.Notes`) | Details of one chore | Admin → Chore templates → Stamp; no calendar UI | ChoreService, ChoreApiService, ImportService, DraftChoreService, templates | PersonalTimelineService (My), ArchiveService CSV/JSON, GetChoresData JSON, REST DTO, legacy Day/Week/Month | My timeline (assignee only) | **[V]** stored via existing API, absent from Chores chip/tooltip, shown on `/My` | no edit UI | assignee (My); REST/archive | chore create notifies assignee (not note-specific) | 1000 form / 500 template | chore audit | archive, REST, import | — |
| E | `OnDuty.Notes` | Details of one duty | **none** in UI | OnDutyService, OnDutyApiService, DutyRotationService ("Auto-assigned…"), import | PersonalTimelineService, UserDataExportService, ArchiveService, GetOnCallData, REST, **On-Call grid as CSS** | nowhere as text | **[V API-seeded]** rendered into `style` (outline applied) | none | — | — | 1000 (endpoint) | — | personal export, archive, REST | — |
| F | `ShiftAssignment.Note` (500) | Per-assignment annotation | **none** | **no writer found** | `Shifts.cshtml.cs:1374` (By Person `SubLabel`) | By Person grey sub-label if set | code-only | — | — | — | 500 | — | — | dead end |
| G1 | `TimeOffRequest.Reason` | Why leave was requested | My/Requests form; calendar entry stamps "Entered on calendar" [V] | request flows | Requests pages | Requests (approver/requester) | [V] reason stamped on calendar entry | — | approver/requester | request workflow | 500 [M] | request audit | REST TimeOff | — |
| G2 | `SwapRequest.Reason/DeclineReason` | Swap justification | none in web UI [M] | REST, auto-decline | REST | none | not re-checked | — | — | — | — | — | REST | — |
| G3 | `UserChoreExemption.Reason` | Exemption reason | Admin → Chore Types → Exemptions | admin page | same dialog | admin dialog | not re-checked | admin | admin | — | 200 [M] | not audited (dialog says) [M] | — | — |
| H | `TimeOffRequest.Label` | Day-at place | QE "day at X" / time-off form | request flows | overlays (`DayAtLabel`) | badge "Day {X}" / "יום {X}" in By Person, Overview, Chores, own-desk Team | **[V]** created via QE; badge in 4 views; absent from cross-desk Team; By Shift none | removed with leave | per overlay | — | 50 | — | REST TimeOff | — |
| — | `UserDayNote` (retired) | First notes table | none | none (service unused) | Admin/Users deletion cleanup | none | code-only | — | — | — | 500 | — | — | 0 rows |
| — | Grant notes, API-key review notes, `JusticeTarget.Note` | Admin metadata | admin pages | admin services | admin pages | admin only | not re-checked | — | — | — | — | — | — | out of scope |

---

## 8. Authorization primitives [C; V where marked]

* `HasGrantAsync(userId, key)` — any `CanOwn` grant of that type, **ignores scope** (`GrantService.cs:40-48`).
* `HasGrantWithScopeAsync(...)` — cascade Project→Area→Molecule→Department→Company→JobType; a project-scoped grant returns true whenever the grant's project equals the **user's own** project (`:193-211`); JobType mismatch filter only when both sides specify one (`:213-227`); self-scoped grants only for `targetUserId == userId`.
* `HasCalendarNotePermissionAsync` = WriteOverviewNotes ∨ AdminAccess/AssignShifts/AssignChores/ManageOnDuty/EditOnCallCalendar (`:50-63`).
* `HasCalendarAssignPermissionForCompanyAsync(user, company)` — assign tier scoped to a company; excludes WriteOverviewNotes and EditOnCallCalendar (`:65-75`).
* `CanReachUserForNoteAsync` — self, or target's company ∈ WriteOverviewNotes scope, or ∈ assign-grant scope (`:77-114`).
* `GetShiftVisibleCompanyIdsAsync` = ViewShifts ∪ ViewAllShifts companies (`:346-355`).
* `ShiftCalendarAccess.GetViewableMoleculeIdsAsync` = ViewShifts molecules ∪ own (switcher-aware) molecule, active only.

Role templates (dev DB, ScopeMode 0 SameAsRole / 1 Molecule / 2 Area / 4 Project) [V DB]:

| Template | WriteOverviewNotes | AssignShifts | AssignChores | ManageOnDuty | EditOnCallCalendar | ViewShifts / ViewAllShifts | ViewChores |
|---|---|---|---|---|---|---|---|
| Employee | 1 | — | — | — | 2 | 0 / — | 0 |
| Trainee | 1 | — | — | — | — | 0 / — | 0 |
| Lead | 1 | 1 | 1 | — | 2 | 0 / 1 | 0 |
| BRDirector | 1 | 1 | 1 | 1 | 2 | 0 / 1 | 0 |
| Director | 1 | 1 | 1 | 1 | 2 | 1 / 1 | 1 |
| MoleculeAdmin | 1 | 1 | 1 | 1 | 2 | 1 / 1 | 1 |
| Assigner | 1 | — | 2 | — | 0 | 0 / — | 0 |
| DepartmentLead | 1 | 0 | 0 | 0 | 2 | 0 / — | 0 |
| AreaAdmin | 2 | 2 | 2 | 2 | 2 | 2 / 2 | 2 |
| Owner | 4 (+AdminAccess 4) | 4 | 4 | 4 | 4 | 4 / 4 | 4 |

Practical effect [V]: every employee can write notes molecule-wide (A on any viewable calendar, B on colleagues, C on desk colleagues) and can assign **on-call** (21 `+` on On-Call for an Employee).

---

## 9. Realtime (SignalR)

* Hub `Hubs/CalendarHub.cs`; `JoinCalendarGroup` validates against the **raw `CompanyId` claim** (not switcher-aware): overview = exact company; shifts/chores = molecule of the claim company or director access; oncall = area of the claim company or director access (`:107-183`).
* Group names: `CalendarGroups.Shifts(m, jt) = "shifts-{m}-{jt??0}"`, `Chores`, `OnCall`, `Overview` (`:394-407`).
* Events and payloads (`:240-322`): `AssignmentChanged`, `CapacityChanged`, `NoteChanged` (**contains note text**), `TextEntryChanged` (**contains text**), `DayNoteChanged` (ids + tab, no text), `ChoreChanged`, `OnCallChanged`.
* Group membership ≠ per-cell read authorization → event payloads for new annotations must carry **no text**.

---

## 10. Exports and integrations

| Channel | A | B | C | D | E | F | Source |
|---|---|---|---|---|---|---|---|
| ICS feed (`CalendarFeedService.cs:103-123`) | – | – | – | – (title only) | – (type only) | – | [C] |
| Personal data export (`UserDataExportService.cs`) | – | – | **yes** (EntryType 1 about the user) | – | **yes** | – | [C] |
| Archive export (`ArchiveService.cs:537-704`) | – | – | – | yes | yes | – | [C] |
| REST v1 (`ChoreApiService`, `OnDutyApiService`, Shifts) | – | – | – | yes | yes | – | E and D **[V round 2]** (key issued via /My/ApiKeys; E lands in the chip style; D is stored and shown on no calendar) |
| JSON import (`ImportService.cs:980`) | – | – | – | yes | yes | – | E **[V round 2]** — but the export→import round trip is broken (DEF-IMPORT); works only with a hand-edited archive |
| Digests (`DailyNotificationJob`) | – | – | – | – | – | – | [C] no note fields found |

New Free Text / Cell Notes must not appear in any of these without a separate requirement (spec §6, §11).

---

## 11. Lifecycle hooks the new tables must join

| Event | Today | File |
|---|---|---|
| User hard delete | deletes `CalendarTextEntries` about the user, reassigns authored ones to the admin; `CalendarDayNotes` author → NULL (FK SetNull, deliberately not reassigned) | `Pages/Admin/Users.cshtml.cs:2314-2329, 2405-2411` |
| User company transfer | deletes `CalendarTextEntries` about the user | `Services/UserCompanyTransferService.cs:142` |
| Job type delete | pre-check for dependents (day notes: Restrict FK) | `Pages/Admin/Organization/JobTypes/Index.cshtml.cs` |
| Tab delete | day notes `TabId` → NULL (SetNull) | `AppDbContext.cs:783` |
| Molecule delete | day notes cascade | `AppDbContext.cs:756` |

---

## 12. Confirmed wiring vs unused/unreachable code

| Item | Status |
|---|---|
| `ExcelCalendarTable` for all six views | confirmed [C][V] |
| `/Calendar/Table` page UI | unreachable (GET redirect) — POST handlers live [C][M] |
| `calendar-fill-handle.js` | dead [V] |
| Legacy pages `/Calendar/Month|Week|Day`, `/Chores/Calendar`, `/Public/Chores`, `/Public/OnDuty` | redirect logged-in users (GET); POST handlers remain [C] |
| `UserDayNoteService` | unused [C] |
| `DutyRotationService` generator | no UI caller [M] |
| `ShiftAssignment.Note` writer | none [C] |
| Realtime cell-click shadow refresh selector `.excel-cell[data-editable="true"]` | matches nothing in v2 [C] |
| `TextEntryChanged` to `shifts-{m}-0` | effectively undelivered on workforce molecules [V] |
| Quick Entry DOM observer restore | ineffective against full-grid swaps [V] |
