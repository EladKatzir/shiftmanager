# 03 — Baseline Browser Verification (OLD behavior)

> Layer C ("runtime reality"). Nothing here was fixed. Status vocabulary: **VERIFIED END-TO-END**, **PARTIALLY VERIFIED**,
> **BROKEN / CONTRADICTED**, **CODE-VERIFIED ONLY**, **BLOCKED**, **NOT IMPLEMENTED**, **NOT APPLICABLE**.
> Raw machine output: `evidence/raw/*.json`. Screenshots: `evidence/screenshots/`. Scripts: `evidence/scripts/` (they read the
> password from the `SM_TEST_PWD` environment variable; none is stored).

## 1. Environment

| Item | Value |
|---|---|
| Branch / commit | `notes-excel` @ `e02fd55` ("pre notes and excel update"); working tree clean before and after |
| Build | `dotnet publish ShiftManager.csproj -c Release -o <scratchpad>/pub` (exit 0, analyzer warnings only, no tracked-file churn) |
| Test suite | `dotnet test ShiftManager.Tests -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1` → **Passed 2161 / Failed 0 / Skipped 0** (6 m 38 s) |
| Instance | isolated: `dotnet ShiftManager.dll --urls http://127.0.0.1:5199`, `ASPNETCORE_ENVIRONMENT=Development`, `ConnectionStrings__Default` → **SQLite backup copy** of the dev DB taken 2026-10-14 22:57 via the SQLite online-backup API, `Backup__Directory` → scratchpad. The user's own app (:5000) and `app.db` were **not touched**. |
| Static assets | served files are one-line minified and contain current source literals (`calendar:grid-refreshed`, `QuickEntry_AddDayNote`, `dutytype-`, `quickEntryActive`) |
| Browser | Chromium 145.0.7632.6 (Playwright, headless). Desktop 1600×1000; mobile 412×915 `has_touch`, `is_mobile` (`maxTouchPoints=1`, `pointer:coarse`) |
| Language | per-user `PreferredLanguage` (cookie ignored when logged in [M]): `moladmin.oren` en/LTR; `kabar.hir` **he/RTL** [V] |
| Write window | week of **2026-11-01** and **2026-11-08** (future, clean); all created text prefixed `BV-` |

Personas used (dev seed accounts; password = dev seed value in `Data/SeedData/BulkTestUserSeed.cs`):

| Persona | Role template | Desk (company) / molecule | Purpose |
|---|---|---|---|
| `moladmin.oren@test` (23) | MoleculeAdmin | Tzafona (1) / Oren (1) | assigner, all calendars |
| `kabar.tzafona@test` (96) | BRDirector | 1 / 1 | second concurrent manager, same desk |
| `kabar.hir@test` (120) | BRDirector, he-IL | Hir (2) / 1 | cross-desk viewer, RTL |
| `emp.tz.alhut@test` (27) | Employee | 1 / 1 | note-only user |
| `alhut1.tzafona@test` (74) | Employee (DoesChores) | 1 / 1 | subject of notes; employee requester |
| `moladmin.ella@test` (24) | MoleculeAdmin | Hitazmut (6) / Ella (2) | other molecule |
| `owner2@test` (14) | Owner | SystemAdmins (15) / System (9) | row-less calendar |

---

## 2. Results

### BV-01 Reconnaissance of the six views (`bv01_recon.py`, persona moladmin) — VERIFIED END-TO-END (read-only)
| View | Rows | Headers | `+` | QE toggle (`data-can-assign`) | Notes | Evidence |
|---|---|---|---|---|---|---|
| Shifts By Shift | 8 (`shift-55,7,3,8,56,1,2,57`) | 7 | 56 | yes (true) | tabs All/Geo/Tacti; `CalendarPageConfig {moleculeId:1, jobTypeId:1, activeTabId:null}` | `bv01_moladmin_shifts_byshift.png` |
| Shifts By Person | 80 (`user-*`) | 7 | 560 | yes (true) | | `bv01_moladmin_shifts_byperson.png` |
| Chores | 110 | 7 | 770 | yes (true) | `CalendarPageConfig {moleculeId:1}` | `bv01_moladmin_chores.png` |
| On-Call | 3 (`dutytype-0/1/2`) | 7 | 21 | yes (true) | **no `CalendarPageConfig`** | `bv01_moladmin_oncall.png` |
| Overview | 41 | 7 | 287 | yes (**false**) | | `bv01_moladmin_overview.png` |
| Team | 20 | 7 | 140 | yes (false) | `readonly=true`, banner; **`data-calendar-type="overview"`** | `bv01_moladmin_team.png` |

No console errors; `.fill-handle` count 0 on every view.

### BV-02 Legacy notes A/B/C through their real UI paths (`bv02_legacy.py`, raw `bv02_legacy.json`)
| Step | Expected (reported OLD) | Actual | Status |
|---|---|---|---|
| A create: By Shift, QE on, empty Morning cell 2026-11-02, type text | dropdown offers "Add day note" | only `📝Add day note: "…"`; `POST /Api/Calendar/QuickAddDayNote {date,text,moleculeId:1,jobTypeId:1,tabId:null}` → 200, id 26; row `(M1, JT1, Tab NULL, CompanyId 1, author 23)`; **no ShiftInstance created** | VERIFIED |
| A display | chips in header, overflow | header shows 1 inline chip + "+N more" (column 136 px → cap 1) | VERIFIED |
| A same calendar By Person / other job type (Text) / real tab Geo / Chores / On-Call / Overview headers | visible / hidden / hidden / none / none / none | exactly that | VERIFIED |
| B create: Chores, QE off, click user-74 2026-11-02 | note box "Add a note…", max 200 | placeholder "Add a note…", `maxlength=200`; `POST QuickAddTextEntry` 200; chip with ×; row EntryType 0, CompanyId 1 (subject's desk); **1 in-app notification** to the subject | VERIFIED (email disabled in dev) |
| B display: Shifts By Person / Overview / Team | chip with × / badge / badge | as expected | VERIFIED |
| C create: Overview dblclick user-74 2026-11-03 | modal; save | modal opens with empty text; `POST …SaveNote` 200; page reload; plain text in cell; editor name line contains the "⋮⋮" grip glyph | VERIFIED (glyph defect confirmed) |
| C display: Shifts By Person, Chores (viewer desk 1) / Team | read-only chip / plain text | as expected | VERIFIED |

### BV-03 Concurrency and live refresh (`bv03_refresh.py`, two contexts, raw `bv03_refresh.json`)
| Scenario | Actual | Status |
|---|---|---|
| S2 typing in a Shifts QE input ("S2 typing in progress"); S1 adds a day note | S2 receives the change live (sees S1's note) **but its input is destroyed and the typed text is lost**; focus lands on the cell | **BROKEN** for AC 24 (`bv03_s2_shifts_after_live_refresh.png`) |
| S2 has QE on (state carried in `localStorage` from Shifts), double-clicks an Overview cell | QE input opens; **C modal never opens** | **BROKEN** — mode conflict (`bv03_s2_overview_dblclick_qe_on.png`) |
| S2 typing in the Overview C modal; S1 saves another C | S2 page performs a **full reload** (`navigation.type = reload`); modal and unsaved text lost | **BROKEN** for AC 24 (`bv03_s2_overview_after_live_refresh.png`) |
| S1 writes a B note on Chores; S2 has Chores open | not shown on S2 until manual reload (event goes to `shifts-1-0`) | VERIFIED (gap) |

### BV-04 / 04b / 04c / 04d Reported defects, assignment-specific notes, touch
| Item | Actual | Status |
|---|---|---|
| **B1** On-Call QE: Hakam row, type "Lead", pick the duty-type item under "🛡Day Shifts" | request `{"date":"2026-11-02","assigneeId":1,"onDutyType":0}` → 200 → **user 1 (admin@local, System Administrator) assigned as Hakam**; deleted afterwards | **VERIFIED — still present (HIGH)** (`bv04b_B1_wrong_assignee.png`) |
| B5 on On-Call (no auto-selected fallback): unmatched text + Tab | "No matches"; no POST; input moves to the next cell empty → text discarded | VERIFIED (as reported) |
| B5 on Shifts: unmatched text + Tab | the auto-selected "Add day note" fallback is **committed**: `POST QuickAddDayNote "zzqq unmatched"` → a calendar-wide day note created; input closes | **CONTRADICTED / worse than reported** — unintended write |
| B6 help text | "TEXT NOTES Type any text without / to save it as a calendar note … Available in user-mode (Shifts and Chores pages)"; "Shift+Tab Previous cell"; "On-Call — /duty only" | VERIFIED stale (`bv04b_B6_help.png`) |
| B6 extra `+` (add trainee) on chore and on-call chips | `+` rendered on chore chip and on-duty chip | VERIFIED |
| Fill handle | 0 elements | VERIFIED dead |
| **E** `OnDuty.Notes` (seeded through the existing `QuickAddOnDuty` endpoint, which accepts `notes`; the UI never sends it) | chip `style="--_role-color: red; outline: 4px dashed rgb(255, 0, 0)"`, computed outline 4 px dashed → **CSS declaration injection**; note text never displayed | **VERIFIED via API-seeded data** (`bv04_E_oncall_notes_as_css.png`) |
| **D** `Chore.Notes` (seeded through `QuickAddChore` `notes`) | Chores chip shows the title only, no tooltip; `/My` timeline of the assignee shows the notes | VERIFIED via API-seeded data (`bv04_D_my_timeline.png`) |
| B4 typed chore title hidden | molecule 1 has **no active chore types** in this DB → untyped chore shows its title | **BLOCKED** (code-verified `Chores.cshtml.cs:648`) |
| Touch (412 px, touch emulation): Shifts cell click with QE on | bottom sheet opens; QE input never opens | VERIFIED (DOM click on a touch device; an earlier tap landed on the sticky row label) |
| Touch: Chores cell tap with QE off (note mode) | chore **assignment** sheet opens (fields: "Enter title…", user select); no note field | VERIFIED |
| Touch: Overview tap / double tap | tap → time-off sheet; double tap → no C modal | VERIFIED (C unreachable on touch) |
| Mobile toolbar | QE toggle hidden at 412 px (moved to Tools sheet); page title renders one letter per line | VERIFIED (`bv04_touch_qe_tap.png`) |

### BV-05 Roles, boundaries, server-side authorization (`bv05_roles.py`, raw `bv05_roles.json`)
| Persona / probe | Actual | Status |
|---|---|---|
| Employee on Shifts | `readonly=true`, QE toggle visible (`data-can-assign=false`), 0 `+`, sees A note without × | VERIFIED |
| Employee `DeleteDayNote` (someone else's) | **403** "Only the note's author or a shift assigner can delete it" | VERIFIED |
| Employee `QuickAddDayNote` / delete own | **200** / **200** → note-only users can create A today | VERIFIED |
| Employee `DeleteTextEntry` on a colleague's row (author: admin) | **403** | VERIFIED |
| Employee on On-Call | `readonly=false`, **21 `+`** (EditOnCallCalendar) | VERIFIED |
| Employee overwrites a colleague's C (author 23) via `SaveNote` | **200**; text replaced; `CreatedByUserId` still 23; `UpdatedAt` set; audit "OverviewNoteUpdated" | VERIFIED (silent overwrite, misleading attribution) |
| Cross-desk BR director (he-IL) on Shifts M1/JT1 | `dir=rtl`, `lang=he`; sees A note **with ×** (molecule-wide AssignShifts) | VERIFIED |
| … By Person user-74 | B chip with ×; **no C chip** (C belongs to desk 1) | VERIFIED |
| … Overview | 30 rows (desk 2), user 74 absent; `SaveNote` for user 74 → **400** "User not found in company" | VERIFIED |
| … Team for desk 1 (allowed by ViewAllShifts) | **C note on 2026-11-03 not shown** | **CONTRADICTED** (code intent: Team renders the selected desk's C; tenant query filter drops it) |
| … RTL ArrowLeft | focus moves to the later date | VERIFIED |
| Other-molecule admin: Shifts `?MoleculeId=1` | falls back to own molecule 2; no A notes | VERIFIED |
| … `QuickAddDayNote` M1 / `QuickAddTextEntry` user 27 / `DeleteDayNote` M1 | **403 / 403 / 403** | VERIFIED |
| Owner on System molecule Shifts (has day note 2026-09-18) | "No Shifts Found", **0 headers, grid absent → note unreachable** | VERIFIED (`bv05_owner2_empty_shifts.png`) |
| Keyboard LTR: ArrowRight; Enter with QE off | moves to next date; Enter opens the `+` sheet | VERIFIED |
| Overview keyboard | Enter does nothing; `calendar-keyboard-nav.js` not loaded | VERIFIED |

### BV-06 Structured events: assignments and time off (`bv06_timeoff.py`, raw `bv06.json`)
| Step | Actual | Status |
|---|---|---|
| Assign user 23 to Morning 2026-11-09 (same endpoint as sheet/QE) | instance 121 created (StaffingRequired 1) + assignment | VERIFIED |
| Assign user 74 to the same cell | "This shift is already fully staffed" (`SHIFT_FULLY_STAFFED`) | VERIFIED |
| Remove via chip × (two clicks) | `POST ClearAssignment` → assignment row kept with `UserId=NULL`; instance kept; Capacity Mode shows `0/1` | VERIFIED |
| QE "day at BV-beach" on user-74 2026-11-10 | single option "📍Day at…"; `POST QuickAddTimeOff` 200; request Approved, Type 2, Reason "Entered on calendar"; **HOME row materialised**; badge "Day BV-beach" in By Person, Overview, Chores, own-desk Team; nothing in By Shift | VERIFIED |
| QE "vacation" on 2026-11-11 | Approved Type 0; HOME (11-11) + HOME_AM "After" (11-12) linked to the request; palm-tree badge | VERIFIED |
| **B2-A** HOME chip × twice → "Cancel entire request" | `POST /Api/TimeOffRequest/8?handler=Cancel` → **HTTP 400**; leave stays Approved | **VERIFIED — still present** (`bv06_B2_repro_A.png`) |
| **B2-B** Requests → Approved → Delete | request removed; HOME + HOME_AM remain with `SourceTimeOffRequestId=NULL`; cleared afterwards with × (rows remain as empty slots) | **VERIFIED — still present** |
| Pending request (My → Requests form) 2026-11-13 | Status 0; nothing shown on By Person / Overview | VERIFIED |
| Cross-desk Team (BR director desk 2 viewing desk 1) | HOME chip shown, **Day-at badge missing** | VERIFIED (Team cross-desk gap) |

### BV-07 Hidden C, badges, Draft/Capacity, keyboard (`bv07*.py`)
| Step | Actual | Status |
|---|---|---|
| C saved on a cell with a HOME chip (user 74, 2026-11-10) | note text **not visible anywhere** in the cell | VERIFIED (`bv07b_hiddenC_after_save.png`) |
| Re-open the editor | textarea **empty**; (`hidden` set on Delete but computed `display:flex` → **Delete visible**) | VERIFIED (`bv07b_hiddenC_reopened_blank.png`, `bv07d` probe) |
| Type in the blank editor and save | hidden note **replaced** (audit `OverviewNoteUpdated`) | VERIFIED — data loss |
| By Shift badge for an assigned person with B | chip + text badge "BV-B person text" | VERIFIED |
| On-Call badges (Hakam, user 74) | 11-02: B text badge; 11-03: 📋 badge with C tooltip | VERIFIED (`bv07c_oncall_badges.png`) |
| On-duty Lead for user 74 | 403 `OFFICER_RANK_REQUIRED` | VERIFIED (rule) |
| Draft Mode (Shifts, week 11-15): QE text | only the disabled hint "Chores and day-notes aren't part of a shift draft…"; draft discarded afterwards | VERIFIED (`bv07_draft_shifts_qe.png`) |
| Capacity Mode | badges are `<div>` "0/99", "1/99", "0/1" | VERIFIED |
| A cell with a HOME chip + Day-at badge (136×70 px) | **no free body point** to click: every point is a chip/badge | VERIFIED (design input: body-click activation is not enough) |
| On-Call page during my API writes | page reloaded itself mid-script (OnCallChanged → `location.reload()`) | VERIFIED |

### BV-08 Dense-grid performance baseline (`bv08_perf.py`, localhost, near-empty data)
| View | Cells | DOM nodes | HTML per refresh | DOMContentLoaded | In-place refresh |
|---|---|---|---|---|---|
| By Person 2 weeks | 1,120 | 5,122 | 837 KB | 412 ms | 224 ms |
| By Shift 2 weeks | 112 | 1,518 | 235 KB | 237 ms | 128 ms |
| Chores 2 weeks | 1,540 | 6,298 | 1.04 MB | 949 ms | 269 ms |
| Overview 2 weeks | 574 | 2,847 | 468 KB | 373 ms | 160 ms |
| By Person month | 2,400 | 9,033 | 1.55 MB | 987 ms | 412 ms |

Every live update re-downloads the whole page HTML (a full grid). Real data will be denser.

---

## 3. Not covered / blocked (with the safe follow-up)

| Item | Why | Safe follow-up |
|---|---|---|
| Second tenant (Project) | dev DB has one Project | **Done in round 2 (BV-13)** — fixture created through the admin UI; notes/reads/realtime isolated, on-duty and `AssignEmployee` are not. |
| B3 (UTC past-date) | time-of-day dependent (00:00–03:00 local) | **Done in round 2 (BV-10)** with a simulated server time zone — root cause verified; the exact reported direction needs 00:00–03:00 Israel time. |
| B4 | no active chore types in molecule 1 | **Done in round 2 (BV-09)** — verified on both creation paths and in four views. |
| `AssignEmployee` scoped to caller's company | not exercised | **Done in round 2 (BV-12/13)** — cross-molecule and cross-Project writes succeed (S1). |
| Email notifications | email disabled in dev | **Done in round 2 (BV-15)** with a local mail-API sink. |
| Hebrew Quick Entry keywords, screen readers (NVDA/JAWS) | not run | Hebrew keywords **done (BV-22)**; screen readers: axe-core proxy only (BV-21) — a real NVDA/JAWS/Narrator pass remains manual (Phase 6). |
| Real touch hardware / touchscreen laptops | emulation only | Touch-capable desktop + mouse **emulated (BV-20)**; real devices remain a manual Phase-6 pass. |

## 4. Side effects (isolated DB copy only — the user's `app.db` is untouched)

Created and then **cancelled/cleared** through the app's own paths: on-duties 12–16 (`DeleteOnDuty`), chore 15 (`DeleteChore` → `CanceledAt` set), draft session 4 (Discard removed the row), user 74's assignments 54, 55, 56 and moladmin's 51 (`ClearAssignment` → rows **kept as empty slots** `UserId NULL` on instances 124, 125, 126, 121 — this residue is itself evidence of the clear-leaves-slot behavior).
Created and **left** (disposable copy): day notes 24–31 — note the duplicates: 27/28 come from two BV-03 runs and **29/30/31 "zzqq unmatched" were created by the Shifts Tab defect on each of the three BV-04 runs** (deterministic); note 32 (employee) was created and deleted by its author. B entries 8, 11; C entries 9, 10 (overwritten by the employee), 12 (overwritten via the blank editor); Day-at request 7 + HOME row 52 (cannot be cancelled cleanly — B2); pending request 9.

---

## 5. Round 2 (2026-10-15) — blockers resolved on an isolated copy

> Goal: close the "Not covered / blocked" items of §3, exercise the missing personas, and run the alternate writers that were
> traced in code only. Same rules as round 1: isolated instance, DB copy, no application code changed. Raw output:
> `evidence/round2/raw/`, screenshots `evidence/round2/screenshots/`, scripts `evidence/round2/scripts/`.

### 5.1 Environment (round 2)
| Item | Value |
|---|---|
| DB | fresh SQLite online-backup copy of the dev DB taken 2026-10-15 03:35 (the round-1 copy was archived, not reused) |
| Instance :5199 | same publish of `e02fd55`; additionally `Email__Enabled=true`, `Email__ApiUrl` → a local HTTP mail-API sink on :5299 (records every send) |
| Instance :5198 (BV-10 only) | separate DB copy; a **test-only .NET startup hook** (`DOTNET_STARTUP_HOOKS`, scratchpad) sets the process time zone to UTC-10 so server-local "today" ≠ UTC "today"; application binaries unchanged; stopped by PID afterwards |
| Fixtures created through the real UI | chore type "BV Kitchen" (Admin → Chore Types); on-duty-only manager (Area Admin granted `ManageOnDuty`/area 1 to `emp.tz.text` via Admin → Grants → Assign); **second tenant** (Owner: Projects → Areas → Molecules → Companies + manager); REST API key (requested on /My/ApiKeys, approved by an admin); chore template with notes; Shifts draft session; swap request |
| Fixtures through the endpoints the UI calls | A/B/C display fixtures (`BV2-A/B/C fixture`), assignment for the swap test (the UI create paths were verified in BV-02/BV-06) |
| Personas added | `assigner.oren` (Assigner), `trainee.alhut` (Trainee), `mgr.alhut.tz` (Lead), `dir.alhut` (Director / platoon leader), `areaadmin` (AreaAdmin), `nogrants` (no template — but auto-granted the employee baseline), `emp.tz.text` + ManageOnDuty (on-duty-only manager), `group1` (GroupUser, 2 desks), `mil1` (Mil, 2 desks), `bv2.manager` (Project 2) |
| Secrets | dev seed password via `SM_TEST_PWD`; Project-2 manager password generated per run (`SM_BV2_PWD`, never stored in docs); API key held in memory only; captured request bodies redact antiforgery/override tokens and password fields; credential scan of `evidence/` clean |

### 5.2 BV-09 — B4 typed chore title — **VERIFIED** (was BLOCKED)
| Step | Actual | Status |
|---|---|---|
| Create chore type "BV Kitchen" (Admin → Chore Types, MoleculeAdmin) | 302; ChoreType 3, molecule 1, active, `#16a34a` | VERIFIED |
| QE: type "BV Kit" → pick the type item → "BV-typed title one" → Enter | `QuickAddChore {choreTypeId:3, title:"BV-typed title one"}` → 200 (chore 13) | VERIFIED |
| Chip | text **"BV Kitchen"** only; no `title`/tooltip; the title is not anywhere in the chip HTML | **B4 VERIFIED** (`bv09_B4_typed_chip_qe.png`) |
| + sheet path (type + "BV-typed title two" → Assign) | 200 (chore 15); chip "BV Kitchen" only | VERIFIED (`bv09c_B4_sheet_typed_chip.png`) |
| Same chores in Shifts By Person overlay, Overview, Team | type name only; title absent | VERIFIED |
| Untyped control ("BV-untyped title") | title shown in every view | VERIFIED |

### 5.3 BV-10 — B3 past-date clock — **VERIFIED** (simulated server time zone)
| Step | Actual | Status |
|---|---|---|
| Hook log | `Local=Hawaiian Standard Time DateTime.Now=2026-10-14 14:42 UtcNow=2026-10-15 00:42` | — |
| Grid | "today" column = 14/10 (server local, `Default.cshtml:10`) | VERIFIED |
| Assign on 13/10 (past by both clocks) | `requiresOverride` (past warning) | VERIFIED |
| Assign on **14/10 = the grid's "today"** through the + sheet | modal "Assignment has warnings — **This shift date has already passed**" | **B3 root cause VERIFIED** — `BusyService.cs:765` compares with `DateTime.UtcNow` (`bv10_B3_today_warning.png`) |
| Assign on 15/10 | success, no warning | VERIFIED |
| Reported direction (grid shows D as past, assignment on D gets no warning) | needs server-local date **ahead** of UTC: 00:00–03:00 Israel time, or the hook with UTC+14 after 10:00 UTC; same comparison — not re-run | see Deferred |

### 5.4 BV-11 — Persona matrix (9 personas × 6 views + 8 server probes, cleaned up after each) — **VERIFIED**
Views: RO/RW = grid `data-readonly`; `+N` = add buttons; D = draft button. Probes are HTTP statuses of the real endpoints (A create header day note, A delete someone else's, B on colleague 74 / own row, C on colleague 74, on-duty, chore, shift assign).

| Persona | Shifts By Shift | Chores | On-Call | Overview | Team | A add | A del other | B colleague | B own | C colleague | duty | chore | shift |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| areaadmin (AreaAdmin) | RW +56 D | RW +770 D | RW +21 D | RW +287 | RO +140 | 200 | 200 | 200 | 200 | 200 | 200 | 200 | 200 |
| dir.alhut (Director) | RW +56 D | RW +770 D | RW +21 D | RW +287 | RO +140 | 200 | 200 | 200 | 200 | 200 | 200 | 200 | 200 |
| mgr.alhut.tz (Lead) | RW +56 D | RW +770 D | RW +21 D | RW +287 | RO +140 | 200 | 200 | 200 | 200 | 200 | 200 | 200 | 200 |
| assigner.oren (Assigner) | **RO +0** | RW +770 D | RW +21 D | RW +287 | RO +140 | 200 | 403 | 200 | 200 | 200 | 200 | 200 | **403** |
| emp.tz.text (+ManageOnDuty) | RO +0 | RO +0 | RW +21 D | RW +287 | RO +63 | 200 | 403 | 200 | 200 | 200 | 200 | 403 | 403 |
| nogrants (auto baseline) | RO +0 | RO +0 | RW +21 D | RW +287 | RO +0 | 200 | 403 | 200 | 200 | 200 | 200 | 403 | 403 |
| group1 (GroupUser) | RO +0 | RO +0 | RW +21 D | RW +287 (not a row) | RO +0 | 200 | 403 | 200 | 200 | 200 | 200 | 403 | 403 |
| mil1 (Mil) | RO +0 | RO +0 | RW +21 D | RW +287 (not a row) | RO +0 | 200 | 403 | 200 | 200 | 200 | 200 | 403 | 403 |
| trainee.alhut (Trainee) | RO +0 | RO +0 | **RO +0** | RW +287 | RO +0 | 200 | 403 | 200 | 200 | 200 | **403** | 403 | 403 |

Facts that matter for the PDRs:
* **Every persona — including Trainee, GroupUser, Mil and the "no grants" account — can create A, B on any colleague of the molecule and C on any colleague of the desk.** Note writing is universal today (`WriteOverviewNotes` is auto-granted).
* Assigner holds `AssignChores` **area-wide** (`Grants.AreaId=1`) — Chores editable in every molecule of the area; Shifts read-only.
* Chores body click with Quick Entry off opens the B note box ("Add a note…", 200 chars) for **every** persona.
* Overview shows 287 `+` to everyone; for a non-manager the `+` opens an "Add assignment / Select user" sheet that cannot do anything (BV-23). Manual time-off itself is server-guarded (`HasCalendarAssignPermissionForCompanyAsync`, 403).

### 5.5 BV-12 — DEF-AES `AssignEmployee` scope — **VERIFIED, S1 security**
| Probe | Actual | Status |
|---|---|---|
| MoleculeAdmin of molecule 1 (AssignShifts molecule 1) → `AssignEmployee {shiftTypeId 9 (molecule 2 Morning), userId 35 (molecule 2)}` | **200** (assignments 54, 55); the new `ShiftInstance` is stamped **CompanyId 1** (caller's desk; `Table.cshtml.cs:833` grant check uses the caller's company, `:885` instance company) | **BROKEN** |
| Molecule 2's own calendar | shows "Emp Hit Alhut" in the cell | VERIFIED (`bv12_AES_ella_sees_cross_molecule_assignment.png`) |
| Molecule-2 admin removes it | **403** "Insufficient permissions to assign shifts" (instance carries desk 1) | BROKEN — owner locked out |
| Molecule-1 admin removes it | 200 | — |
| UI reachability | the Shifts page refuses `MoleculeId=2` for this admin (falls back) → exploitation needs a crafted request | — |

### 5.6 BV-13 — Second tenant (Project 2) and isolation — **PARTIALLY HOLDS**
Creation (all through the admin pages, Owner `owner2@test` whose grants are scoped to Project 1): Project 2 → Area 2 → Molecule 11 (an HQ desk is created automatically) → desk 39 "BV2Desk" + manager `bv2.manager@test`. The manager gets BRDirector-template grants scoped to molecule 11 on first login and lands on `/My/Onboarding`.

| Probe (Project-2 manager → Project 1) | Actual | Status |
|---|---|---|
| Shifts `MoleculeId=1`, Chores `MoleculeId=1`, On-Call `AreaId=1`, Overview `CompanyId=1` | fall back to own molecule/area/desk; no Project-1 text in HTML | HOLDS |
| Team `SelectedCompanyId=1` | AccessDenied | HOLDS |
| A create / A delete fixture / B create / B delete fixture / C save / chore create | 403 / 403 / 403 / 403 / 400 / 403 | HOLDS |
| `GetShiftsData` / `GetOverviewData` / `GetChoresData` / `GetOnCallData` for Project 1 | 403 ×4 | HOLDS |
| SignalR: own `HubConnection` joins `overview-1`, `shifts-1-1`, `shifts-1-0`, `chores-1`, `oncall-1`; Project 1 writes C, B, A, duty | Project-2 listener received **nothing** (joins are silently refused). Project-1 control listener received `NoteChanged` **with the C text**, `TextEntryChanged` **with the B text**, `DayNoteChanged` (ids only) | HOLDS (AC-09 content leak inside a tenant confirmed) |
| `QuickAddOnDuty` for Project-1 user 74 | **200** (on-duty rows 16–18) | **BROKEN — cross-tenant write** |
| `AssignEmployee` Project-1 shift type for user 74 | **200** (assignments 56, 57; new instances stamped **desk 39**) | **BROKEN** |
| Project-1 admin clears those assignments | **403**; only the Project-2 manager can | BROKEN — owner locked out |
| Project-1 molecule admin deletes the Project-2 manager's on-duty row | 200 | **BROKEN — cross-tenant delete** |
| Project-1 Owner → Project 2: A / B | 403 / 403 | HOLDS |
| Project-1 Owner → Project 2: `QuickAddOnDuty` for the Project-2 manager; `GetShiftsData molecule 11` | **200** / **200 with Project-2 data** | BROKEN (DEF-PRJ at runtime) |
| Project-1 Owner → Team desk 39 | AccessDenied | HOLDS |

Root causes: `OnDutyService.CanUserManageOnDutyAsync` (`OnDutyService.cs:145-154`) is an **unscoped** `HasGrantAsync` over AssignHakamDuties / AssignKatzinDuties / ManageOnDuty / **EditOnCallCalendar** (every employee holds the last one), and `OnDuty` has no tenant column ("intentionally NOT company-scoped", `ImportService.cs:878`). `NotifyOnCallChangedAsync` (`CalendarHub.cs:384`) has **no callers**: a listener joined to `oncall-1` received nothing after an on-duty create — the On-Call grid has no live updates for duty changes.

### 5.7 BV-14…18 — Alternate writers (traced in code only in round 1)
| Writer | Actual | Status |
|---|---|---|
| **REST v1** — key requested on /My/ApiKeys (MoleculeAdmin), approved with scopes `onduty:*`, `chore:*` (AreaAdmin) → `POST /api/v1/on-duty` with notes `"BV2 REST note; outline: 4px dotted lime"` | 201; On-Call chip `style="--_role-color: BV2 REST note; outline: 4px dotted lime"`, computed outline 4 px dotted lime | **DEF-E VERIFIED through a supported external channel** (`bv14_E_rest_notes_as_css.png`) |
| (same) | the one-time key is shown only to the **approver**, never to the requester; the service also stores `PlainTextKey` (`ApiKeyService.cs:156,357`) | observation (security, separate) |
| **REST v1 chore with notes** (BV-25, run 2026-10-15 after the round: key approved with `chore:write,chore:read`) → `POST /api/v1/chores {userId 74, date 2026-12-08, title, notes}` | 201; `Chore.Notes` stored and returned by `GET /api/v1/chores/21`; notes shown neither on the Chores grid nor on the By Person overlay; `DELETE` → 204 (cancelled); the write is attributed to the **approving admin** (`CreatedBy` 25), not to the requester; the REST DTO has no chore-type field | **VERIFIED** (D via REST) |
| Chore template with notes → Stamp (Admin → Chore Templates) | chore 20 created with `Notes` copied; notes not shown on Chores or By Person | VERIFIED (D written through the UI) |
| **Shifts Draft Mode** — enter → stage via the + sheet → Commit | staging returns `{draft:true}`, no live row; commit → live assignment 58, session status 1 | VERIFIED |
| (same) a second manager typing in a QE input on the same calendar | 1 grid refresh; **input destroyed, typed text lost**; sees the new assignment | VERIFIED (another DEF-RQE trigger) |
| **Swap** — employee requests on /My/Requests; manager clicks Approve on /Requests | the web form has only "your shift" (no target person) → request stored with `ToUserId NULL` → Approve **silently sets Declined** (`Requests/Index.cshtml.cs:516`); assignment unchanged; no message | **BROKEN — web swaps can never succeed** |
| **Archive import** — Owner exports (/Owner/DataLifecycle) and re-imports the **unmodified** file | "Company mismatch: Archive is for '' (ID: 0)" — manifest written camelCase, read case-sensitively (`ImportService.cs:73`) | **BROKEN round trip** |
| (same) with a hand-edited manifest | on-duty lines need `userEmail` but the exporter writes `userId` (`ImportService.cs:496,697,773,888`) → Failed; importing into desk 1 crashes "An item with the same key has already been added. Key: afternoon"; the result dialog says **"Success"** with "Failed: 1" | BROKEN ×3 + misleading success |
| (same) with all three worked around, into the Owner's own desk | on-duty 22 inserted with notes; chip style injection (dashed 4 px magenta) | DEF-E writer VERIFIED (import) |

### 5.8 BV-15 — Email delivery (local mail-API sink) — **VERIFIED**
| Event | Actual | Status |
|---|---|---|
| B note created on a colleague | "Calendar entry added" email **to the subject**, containing the date and the **full note text**; no author | VERIFIED (52 sends captured; `bv_mail_capture_summary.json`) |
| Language | follows the **writer's** culture (a he-IL manager's note produced a Hebrew email to an en-US recipient); the footer "Too many emails? Switch to Quiet mode" is English in both (appended on the background sender, `MailService.cs:139`, default culture) | DEFECT |
| Other sends | chore assigned/canceled (calendar `allDayEvent` endpoint), on-duty assigned/canceled, permissions changed | VERIFIED |
| A day notes, C overview notes | no email | VERIFIED |

### 5.9 BV-19 — Switched desk (multi-desk member, real context switcher) — **VERIFIED**
| Step | Actual | Status |
|---|---|---|
| `mil1@test` switches Tzafona → Hir | Overview shows desk 2 (30 rows) and the desk-2 C note | correct |
| Chores after the switch | C chips still those of desk 1 (user 74); the desk-2 C note is hidden | **DEF-CCL VERIFIED** |
| A desk-2 C is saved while both are on Overview | switched member: no event, no reload, note not shown; native desk-2 user: reloaded and shows it | **DEF-HUB VERIFIED** |

### 5.10 BV-20 — Touch-capable desktop used with a mouse — **VERIFIED (emulation)**
Chromium context 1600×1000 with `has_touch` (`maxTouchPoints=1`; Chromium also reports `pointer: coarse`) vs. a plain desktop control.
| Check | Touch-capable | Control |
|---|---|---|
| Quick Entry toggle | **hidden** at 1600 px | visible |
| QE on (from storage), mouse click on a Shifts cell | bottom sheet; no QE input | QE input |
| Chores mouse click, QE off | sheet; no note box | note box |
| Overview mouse double-click | C editor **and** sheet both open | editor only |
Real touchscreen laptops report `pointer: fine`, but `isTouchDevice()` is an OR that includes `'ontouchstart' in window` and `maxTouchPoints > 0` (`calendar-bottom-sheet.js:78-82`), so the routing is the same.

### 5.11 BV-21 — Screen-reader proxy (axe-core 4.10.2 + accessible names; **not** a real screen reader) — PARTIALLY VERIFIED
| Element | Finding |
|---|---|
| Grid | `table role=grid`; cells `role=gridcell tabindex=0` |
| Cell accessible name | e.g. "Add Assignment BV Kitchen BV2-B fixture" — no date or person; notes indistinguishable from assignments and chores |
| Day-note chip | `<span>` with a `title` tooltip only; its delete button has an `aria-label` but `tabindex=-1` (not reachable by keyboard) |
| Overview C editor | `role=dialog`, `aria-modal=true`, labelled — but **focus is not moved into the dialog** |
| Chores note box | `aria-label="Add a note…"`, receives focus |
| axe violations | By Person grid: `color-contrast` (serious) ×8 (group count badges); Overview editor: `heading-order` (moderate); By Shift grid: none |

### 5.12 BV-22 — Hebrew Quick Entry (`kabar.hir`, he-IL, RTL)
| Input | Suggestions | Status |
|---|---|---|
| חופש / חופשה / vacation | 🌴 vacation | VERIFIED |
| אפטר | the **"After" shift row** and the **"After" time-off** together | VERIFIED (PDR-06 ambiguity is live in QE) |
| יום ב ים (with a space) | 📍 Day at "ים" | VERIFIED |
| **יום בים** (natural Hebrew) | only "📝 Add day note: …" — Enter/Tab would write a calendar-wide day note (`calendar-quick-entry.js:127` requires a space after ב) | DEFECT |
| מטבח on Chores | finds "BV מטבח" (the type's Hebrew name) | VERIFIED |

### 5.13 BV-23 / BV-24 — Other checks
| Check | Actual | Status |
|---|---|---|
| Overview `+` for a non-manager | 287 `+`; opens "Add assignment — Select user" (dead end) | DEFECT (UX) |
| Team for a non-manager | read-only, 0 `+` | VERIFIED |
| Cross-desk Team (desk-2 director viewing desk 1) | **chores missing** (typed and untyped); B present | **DEF-TEAMX chores VERIFIED** |
| Own-desk Team | C missing on cells that have chips (inherits DEF-HC) | VERIFIED |

### 5.14 Side effects (round 2; isolated copies only — the user's :5000 app and `app.db` untouched)
Left in the copy: chore type 3 "BV Kitchen" and chores 13–15; chore template 2; Project 2 / Area 2 / Molecule 11 / desks 38 (HQ) and 39 / user 618 + its auto-grants; grant 18356 (ManageOnDuty for user 28); API keys 1–3 (**revoked**); swap request 1 (Declined); draft session 4 (committed); `BV2-` day notes, text entries and C notes (fixtures and realtime tests); on-duty rows 8–22 (**all canceled**); assignments cleared through the UI endpoint (empty slots 54/55 on molecule-2 instances 122/123 stamped desk 1, 56/57 on instances 124/126 stamped desk 39, 58, 59 — the stamping is itself evidence); archive files in the scratch publish `Archives/`; API key 4 (revoked) and chore 21 (cancelled) from BV-25. Time-zone instance copy: assignment 51 (user 74, 2026-10-15) and empty slots.
