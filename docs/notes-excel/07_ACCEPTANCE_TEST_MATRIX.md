# 07 — Acceptance Test Matrix

> Executable instructions for the spec's 24 acceptance criteria plus negative (NT) and regression (RT) scenarios.
> Run on the **isolated instance** with a fresh DB copy (`powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1`,
> then `python tests\e2e\notes-excel\run_e2e.py` — P0-06) with the global switch `FF_CALENDAR_ANNOTATIONS` on in that copy only
> (`set_switch.py`). Rows that say "switch off" compare against the golden baseline with `compare_baseline.py`; the expected
> difference is exactly the **always-on delta** (P0-01..04, P0-07..09, P0-11, the P0-10 translation fixes — `04` §9.3 RD-02/RD-09). Layers: **U** unit,
> **I** integration/API (page-model), **D** database assertion, **B** browser E2E, **S** security/permission probe, **M** manual exploratory.

## Shared fixtures

| Alias | Value |
|---|---|
| Calendar **A** | Shifts, molecule 1 (Oren), job type 1 (Alhut) → `shifts:1:1` |
| Calendar **B** | Shifts, molecule 1, job type 3 (Text) → `shifts:1:3` |
| Chores | `chores:1` · On-Duty `onduty:1` (area 190) · Overview `overview:1` (desk Tzafona) · Team = desk 1 × Alhut |
| Assigner 1 / 2 | `moladmin.oren@test` (MoleculeAdmin, desk 1) / `kabar.tzafona@test` (BRDirector, desk 1) |
| Cross-desk | `kabar.hir@test` (BRDirector, desk 2, molecule 1, **he-IL / RTL**) |
| Employee | `emp.tz.alhut@test` (note permission only) · subject employee `alhut1.tzafona@test` (user 74, DoesChores) |
| Other molecule | `moladmin.ella@test` (molecule 2) · row-less owner `owner2@test` (System molecule) |
| Second tenant | Project 2 / Area 2 / Molecule 11 / desk 39 + `bv2.manager@test`, created through the admin UI by `owner2@test` (`evidence/round2/scripts/bv13a_project2_create.py`; password generated per run, never stored) |
| More personas (round 2) | `assigner.oren` (Assigner, AssignChores area-wide) · `trainee.alhut` (Trainee) · `mgr.alhut.tz` (Lead) · `dir.alhut` (Director) · `areaadmin` (AreaAdmin) · `nogrants` (auto-granted employee baseline) · `emp.tz.text` + ManageOnDuty (on-duty-only manager, granted via Admin → Grants) · `group1` (GroupUser) · `mil1` (Mil, member of desks 1 and 2 — desk-switch cases) |
| Mail | `tests/e2e/notes-excel/mail_sink.py` + `run_isolated.ps1 -Mail` (sets `Email__Enabled/ApiUrl/ApiKey/FromAddress` on the isolated instance) |
| Other-molecule subject (AC 11) | a molecule-2 (Ella) desk user with approved leave, viewed by `areaadmin` (area-wide) on Team of that desk and on Shifts By Person of molecule 2 |
| DB fixtures | only through `db.py fixture_write()` (refuses paths outside `%TEMP%\sm-notes-db`; rows prefixed `QA-`) — e.g., F notes, a chore stamped for molecule 2, a legacy non-hex tab color |
| Synthetic data | `fixtures/make_dense_data.py` profiles `dense` (performance) and `rehearsal` (QA-03, sized by `fixtures/sizes.json`) |
| Old client | the `e02fd55` JS served through Playwright route interception (mixed-browser checks) |
| "Dana"/"Avi" | any two Alhut users of desk 1 (e.g., users 74 and 75) |
| Tabs | molecule 1 / Alhut: Geo (`ShiftTabs.Id` 1, desks 1–4) and Tacti (Id 2, desk 5); calendar level `shifts:1:1`, tab levels `shifts:1:1:tab1` / `:tab2` |
| Dates | relative: the first clean future week computed at run time (recorded in the evidence) — never fixed calendar dates |
| DB probes | `select count(*) from ShiftInstances/ShiftAssignments/TimeOffRequests/Chores/CalendarDayNotes/CalendarTextEntries …` before/after |

---

## A. Layout and scope

| AC | Steps | Expected (observable) | Tasks | Layers |
|---|---|---|---|---|
| **1** | Assigner 1 on A By Shift → Free Text mode → Monday header: type "Big boss visiting", Enter. Open A By Person, B By Shift, Chores, Overview. | Text in A By Shift **and** A By Person headers; absent from B, Chores, Overview headers. Overview header can hold its own independent text (write "Desk meeting" there; it does not appear on A). DB: one `CalendarFreeTexts` row `ScopeKey='shifts:1:1'`, `AnchorKind=DateHeader`, `TargetId=0`; one `overview:1` row. | FND-01, SH-01, OV-01 | U I D B |
| **2** | Assigner 1: A → Free Text; B → Quick Entry. Switch A By Shift ↔ By Person. Reload. Log out; log in as Assigner 2 in the same browser profile. | A keeps Free Text in both views; B keeps Quick Entry; after reload unchanged; Assigner 2 sees Regular on both (own defaults). DB: two `UserCalendarModePreferences` rows for user 23. | UI-01, FND-06 | U I B |
| **3** | Owner on a row-less calendar (`/Calendar/Shifts?MoleculeId=9&JobTypeId=2`) with the switch on. | Date headers render; owner (assigner) can write header Free Text and add a header note; "No shifts" message still informs. | SH-01 | I B |
| **4** | A By Shift, empty Monday Morning (no instance). Write Free Text + add two Cell Notes. Then assign Dana and remove her. | No new `ShiftInstances`/`ShiftAssignments` rows after the annotation writes (counts equal); after assign+remove the Free Text and both notes remain. | SH-01, FND-03 | D B |

## B. Cross-view annotations

| AC | Steps | Expected | Tasks | Layers |
|---|---|---|---|---|
| **5** | Assign Dana and Avi to Monday Morning (A). By Shift Free Text "Dana until noon; Avi afterward". Open A By Person. | Both Morning chips (Dana's row, Avi's row) show the contextual indicator; both open the **same** slot record (same `AnchorKey`); neither person-day Free Text exists/changes. | SH-02 | I B |
| **6** | A By Person: Dana's Tuesday person-day Free Text "Arriving at 10:00". Case 1: Dana assigned Tuesday Morning. Case 2: not assigned Wednesday with text. | Case 1: By Shift shows indicator next to Dana's chip → opens person-day record. Case 2: no row/chip/indicator invented in By Shift; record visible in By Person. | SH-02 | I B |
| **7** | Add 3 Cell Notes to the Monday Morning slot. Add 1 note to Dana's Monday person-day. | Slot cell marker shows 3; By Person Morning chip shows an indicator; Dana's By Person cell corner marker shows **1** (person-day only). | SH-02, UI-04 | I B |

## C. Calendar independence and event sharing

| AC | Steps | Expected | Tasks | Layers |
|---|---|---|---|---|
| **8** | Chores Free Text on Dana's Monday: "Meeting until 16:00". | Not in Shifts (any view/calendar) nor Overview. DB scope `chores:1`. | CH-01 | D B |
| **9** | Assign Dana a chore (molecule 1) and a shift (A). Open Chores, Shifts By Person, Overview. Repeat with a chore stamped for molecule 2 (fixture). | Chores shows the shift as a read-only context chip; Shifts By Person shows the chore read-only (with title); click → details, no edit controls; molecule-2 chore **not** shown in molecule 1 views. | EVT-01, EVT-02, EVT-04 | U I B |
| **10** | Overview desk 1 (Assigner 1); Team desk 1 × Alhut (Assigner 1) and (Cross-desk director, who may open that Team — PDR-04). | Overview shows the cross-job-type aggregation (no duplicate events); Team shows the desk's Overview Free Text, notes **and legacy C** read-only, labelled "from Overview"; the "Open in Overview" link renders only for a viewer who can open that desk's Overview; Team offers no pencil/Add Note; writes against the projected desk → 403; no Team rows in annotation tables. A user who cannot open that desk's Team (PDR-04) → nothing projected, no counts. | OV-01, EVT-03, TM-01, LEG-02 | I D B S |
| **11** | Create Vacation, Day at X, After for Dana via their supported workflows (QE / time-off form + approval). Create a **pending** request for Avi. View Shifts By Person, Chores, Overview, Team (own desk and authorized cross-desk). Repeat for the **other-molecule subject** (fixtures) viewed by `areaadmin`. | Approved items render consistently (palm-tree / "Day {X}" / HOME and "After" chips) in every view where the person is a row, including cross-desk Team and the other molecule; Avi's pending request appears nowhere as leave; `PendingSecondApproval` likewise hidden; fan-out copies render once; a viewer who cannot open that Team sees none of it (NT-58). No business-rule change (cancellation behavior DEF-B2 unchanged and **not** used by the test). | EVT-03 | U I B |

## D. Interaction and notes

| AC | Steps | Expected | Tasks | Layers |
|---|---|---|---|---|
| **12** | Free Text mode: in a person cell type an employee's name; in another type "vacation"; in a slot type "day at beach" (Shifts — UI-03; Chores — CH-01). | Stored literally; **no** request to `AssignEmployee`, `QuickAddChore`, `QuickAddOnDuty`, `QuickAddTimeOff`; DB counts of assignments/chores/duties/time off unchanged. | UI-03, CH-01 | D B |
| **13** | Free Text mode: click `+` on a cell with an open, dirty editor; assign someone; close the sheet; use a chip × (two clicks). Repeat with a save forced to fail. | The click is intercepted: the editor saves, closes, then the sheet opens (click replayed); sheet works as today; text and notes unchanged after closing; chip actions work; when the save fails the sheet does **not** open and the retry panel shows. | UI-01, UI-03 | B |
| **14** | Keyboard in the editor: Enter, Tab, Shift+Enter, Shift+Tab, Alt+Enter, Escape (LTR and RTL). Switch to Quick Entry and repeat its shortcuts. | Enter saves + down; Tab saves + next in reading direction; Shift variants reverse; Alt+Enter inserts a newline; Escape discards only unsaved changes; Quick Entry keys unchanged (incl. P0-03 Tab rule). | UI-03 | B |
| **15** | (a) Click outside while editing; (b) navigate week/calendar while editing; (c) force a 500 on save (route interception) then navigate; (d) two sessions edit the same cell, both save. | (a)(b) save completes first; (c) navigation blocked, draft kept, retry offered; (d) second save gets the conflict panel showing both versions; no silent overwrite (DB `Version` increments once per accepted save; revisions show both authors). | UI-03, FND-03 | U D B |
| **16** | Save 12-line text; view in week (100 px) and month (60 px); edit on a past date, today, future; employee tries the same past slot. | Two lines + expand popover in week view, compact glyph + count in month view; full text in editor; past/present/future accepted for authorized writers with full contrast on past columns; the employee sees the text with no editor (slot Free Text is for assigners) and can add a note; `+` past-date behavior unchanged (separate rule). | UI-02, UI-03, SH-01 | B |
| **17** | Empty cell: no marker. Add Note → marker 1. Second author adds → 2. Edit/delete/timestamps/history/URL on desktop and 412 px. Click other cells while the panel is open. | Marker only after the first note; counts accurate; author/time shown; history lists revisions; deep link reopens; mobile full screen; panel stays pinned during ordinary selection. | UI-04 | I B |
| **18** | Author edits/deletes own note; another authorized viewer tries edit; moderator deletes another's note; author restores an old version; moderator tries to restore/edit someone else's text. | Author OK; other viewer 403/no controls; moderator delete OK and recorded as moderator deletion with text preserved in history; author restore creates a new revision; moderator cannot rewrite or restore others' text. | FND-04, UI-04 | U I B S |
| **19** | Create Free Text and notes (no notify). Then use *Notify relevant people* on a person-day and a slot; cancel once, confirm once. | No notifications by default (DB `UserNotifications` unchanged); preview lists exact recipients and channels; cancel sends nothing; confirm sends one per recipient; header anchors do not offer notify. | LEG-04 | U I D B |

## E. Legacy and security

| AC | Steps | Expected | Tasks | Layers |
|---|---|---|---|---|
| **20** | With the switch on, open views containing pre-existing A, B, C (create them first with the switch **off** through their old UI, as in BV-02). | All three remain visible where they were, styled as legacy; C visible even behind chips (P0-04); clicking opens Legacy Note details with original rights (A/B delete per old rules; C edit/delete by WriteOverviewNotes holders of the active desk; C shows "last updated", never a claimed author); C of another desk visible read-only on that desk's Team for viewers who can open it (RD-06); legacy notifications unchanged. | P0-04, LEG-01..03, TM-01 | I B |
| **21** | Switch on: Chores Regular click; Overview double-click; Shifts QE "Add day note" on empty and non-empty header; call the legacy create endpoints directly. | New scoped Free Text created; **no** new `CalendarTextEntries` (B/C) or `CalendarDayNotes` (A) rows; non-empty header shows saved + suggested text and requires Append/Replace; legacy create endpoints return **400** `LEGACY_WRITE_DISABLED` with a localized reload message and write nothing. | CH-01, OV-01, SH-03 | I D B |
| **22** | Seed D/E/F values via existing APIs/import paths (F only via DB fixture, labelled). Open each chip's details. | Values shown read-only as text; no authoring UI for E/F; REST/import tests green; E never in CSS (P0-01). | EVT-04, P0-01 | I B |
| **23** | Probe every annotation surface (cell text, counts, deep links, indicators, history, edits, deletes, notify preview) for: employee, assigners, WriteOverviewNotes-only user, read-only viewer, admin, cross-desk director, other molecule, second tenant. | Each persona gets exactly the 05 §7 matrix; outside scope → 404 without leaking existence/counts; unauthorized writes 403. | FND-04, FND-05, QA-01 | U I S B |
| **24** | Two sessions; S2 types in each calendar's editor **and** in a Quick Entry input while S1 changes assignments (incl. On-Call duties, which now broadcast — RD-01), annotations and commits a draft in the same calendar; repeat in RTL, at 412 px touch, keyboard-only, and on a 2-week `dense` grid. | S2 text, caret, focus survive; refresh applied after close; no page reloads; RTL/touch/keyboard flows usable; performance thresholds of 05 §14 met (`perf_check`). | UI-03, UI-05, CH-02, OD-02, OV-02 | B M |

---

## Negative and edge scenarios (NT)

| ID | Scenario | Expected | Tasks | Layers |
|---|---|---|---|---|
| NT-01 | Employee POSTs FreeText on a ShiftSlot / header of A | 403; no row | FND-04/05 | S I |
| NT-02 | Other-molecule admin GETs Range/Cell of A | 404 (no existence oracle) | FND-05 | S I |
| NT-03 | Non-author edits or deletes a note (no moderator grant) | 403 | FND-04 | S I |
| NT-04 | Deep link to a second-tenant anchor | 404 page; no calendar name/count in HTML | UI-04, QA-01 | S B |
| NT-05 | Team for an unauthorized desk | no projected text, markers or counts in HTML/JSON | TM-01 | S B |
| NT-06 | Write slot text on shared row "Tactical Morning" in A | absent on B; DB `ScopeKey='shifts:1:1'` only | FND-01, SH-01 | D B |
| NT-07 | Two users type in the same cell, save 1 s apart | second gets 409 + both texts | FND-03, UI-03 | U B |
| NT-08 | Save with a stale `baseVersion` via API | 409 with server version | FND-03 | U I |
| NT-09 | Network drop during save | editor keeps text; retry; no duplicate row | UI-03 | B |
| NT-10 | Navigate away while a save is pending | navigation waits; on failure stays | UI-03 | B |
| NT-11 | Browser refresh with unsaved text; logout | `beforeunload` prompt (where supported); draft offered on reopen; a second tab of the same user shows "being edited in another tab"; logout through the layout form clears drafts; another user's drafts never offered | UI-03 | B |
| NT-12 | Live refresh while editing (each calendar) | = AC 24 | UI-03 | B |
| NT-13 | Empty cells and row-less calendars | annotatable headers; empty cells annotatable | SH-01, CH-01, OD-01, OV-01 | B |
| NT-14 | 1001-char Free Text / 2001-char note | 400 `ANNOTATION_TOO_LONG`; editor keeps text, counter red | FND-03, UI-03 | U B |
| NT-15 | 30-line text | 2-line preview; expand shows all; editor shows all | UI-02 | B |
| NT-16 | Cell with 4 chips + badges + Free Text | Free Text band visible; pencil reachable (crowded cell) | UI-02 | B |
| NT-17 | Delete a user with person-day annotations — also while a draft holds a staged edit of their person-day note; reassign a slot | person-day rows, revisions and staged changes about them cascade (PDR-12) and the delete succeeds; slot annotations untouched by reassignment | FND-02 | U D |
| NT-18 | Change mode while editing | save first, then switch | UI-01, UI-03 | B |
| NT-19 | Focus after save | focus on the moved-to cell (not BODY) | UI-03 | B |
| NT-20 | Touch: Regular tap vs Free Text tap; touch-capable desktop used with a mouse (BV-20 baseline: QE toggle hidden, sheet pre-empts) | mode selector visible; sheet vs editor routed by `pointerType` as specified | UI-05 | B |
| NT-21 | Pending / PendingSecondApproval leave | never rendered as leave | EVT-03 | U B |
| NT-22 | Double-submit of the same note; fan-out leave copies | one note (idempotency via client disable + server); one leave badge | FND-03, EVT-03 | U B |
| NT-23 | Legacy A/B/C after the switch is turned on | all visible and manageable; details from every view (C from Overview, Team, By Person, By Shift 📋) | LEG-01..03 | B |
| NT-24 | D/E/F values present | shown only in details; not counted as Cell Notes | EVT-04 | B |
| NT-25 | Assignment validation unchanged | all BusyService/assign tests green; BV-06 assign/remove scenario identical | RT-01..05 | U B |
| NT-26 | **No unintended writes** | typing "vacation"/a name/"day at X" in Free Text, saving notes on empty shift cells, Chores Regular click, Overview double-click → zero rows in `TimeOffRequests`, `ShiftAssignments`, `ShiftInstances`, `Chores`, `OnDuties`, `CalendarDayNotes`, `CalendarTextEntries` | UI-03, SH-01, CH-01, OV-01 | D B |
| NT-27 | SignalR payload inspection | `AnnotationChanged` frames contain no text/author; legacy `NoteChanged` (C save) and `TextEntryChanged` (B create) frames carry `null` text — always on, switch on or off | FND-05, P0-11 | I B |
| NT-28 | Overview annotation of desk 1 viewed from desk 2's Overview page | not visible (the Overview page shows only the active desk; the Team projection is NT-48) | OV-01 | S B |
| NT-29 | Draft Mode on Shifts/Chores/On-Call | annotation edits are staged (drafter only, "draft" marker), published on commit, discarded with the draft; scheduling overlay and commit rules unchanged (PDR-05) | FND-07, UI-06 | U B |
| NT-30 | P0 regressions: B1 duty pick, Shifts Tab auto-commit, OnDuty notes CSS (written via the internal endpoint, **REST v1**, and an archive import from a **handmade import file** — the export→import round trip itself is broken, DEF-IMPORT), hidden C | all fixed (P0 E2E), switch on and off | P0-01..04 | B |
| NT-31 | Malformed `ScopeKey` / anchor values | grammar violations (negative ids, `shifts:1`, `shifts:1:1:tab0`, script text, unknown kind) → 400; well-formed keys naming something that does not exist or is not viewable → 404; never a 500 | FND-01/05 | U I |
| NT-32 | Switched-desk user (membership) on Overview | annotations of the active desk; live updates received (switch on — hub joins follow the view rules) | FND-05, OV-01 | I B |
| NT-33 | Project-2 manager probes every annotation surface of Project 1 (Range, Cell, writes, history, deep link, counts, notify preview, SignalR join) | 404 / nothing received; zero rows written | QA-01, FND-05 | S I B |
| NT-34 | `onduty:1` duty-slot/header annotations by: an other-area employee (no ViewAllAreas); an other-area Director (ViewAllAreas, no on-call grant covering area 1); a Project-2 user | employee: 404 for reads and writes; Director: read 200, write 403; Project-2 user: 404; no row (the duty-assignment leak itself is fixed by P0-07, see NT-51) | FND-04, OD-01 | S I |
| NT-35 | Workforce molecule without job types (BV-13b) | annotations unavailable with a hint; never keyed `shifts:{m}:tech` | FND-01 | U B |
| NT-36 | Member switched to another desk on Chores and Overview (`mil1@test`) | projections and live updates follow the **active** desk (switch on) | CH-01, OV-01, FND-05 | I B |
| NT-37 | Another manager commits a Draft while S2 edits Free Text | S2's editor, text, caret survive; refresh applied after close | UI-03 | B |
| NT-38 | Accessibility: local axe on grids (incl. past and today columns), editor, panel, clash dialog; keyboard-only run incl. header F2 | no new violations against the per-view `e02fd55` baseline; names carry date + row + type; dialogs take and return focus; delete/expand reachable | UI-02, UI-05 | B |
| NT-39 | Notify with a he-IL writer and an en-US recipient | email subject/body/footer in English (recipient), author named; no B legacy email | LEG-04 | I |
| NT-40 | Hebrew "יום בים" typed in Quick Entry on Shifts and Chores | no write without an explicit pick; never a silent header annotation | SH-03, P0-03 | B |
| NT-41 | Tabs, two levels (molecule 1 / Alhut: Geo, Tacti): assigner writes "Fire drill" on All's Monday header and "Geo briefing" on Geo's | All: "Fire drill" editable + read-only line "Geo: Geo briefing"; Geo: "Geo briefing" editable + "All: Fire drill" read-only; Tacti: only "All: Fire drill" read-only; DB scope keys `shifts:1:1` and `shifts:1:1:tab1` | FND-01, SH-01 | U D B |
| NT-42 | Deactivate tab Geo after NT-41, then reactivate | All shows "Geo briefing" read-only as "(removed tab)"; writes to Geo refused while inactive; reactivation restores it on Geo | FND-01, FND-02, UI-02 | U B |
| NT-43 | Permission split: employee on a shift slot / header; on own vs colleague's person-day; Trainee and an on-call employee on On-Duty (own area vs other area/Project) | slot/header: Free Text 403, Add Note 201; own person-day Free Text 200, colleague's 403, note on colleague's day 201; Trainee duty Free Text 403, note 201; on-call employee duty Free Text 200 in own area, 404 elsewhere | FND-04, FND-05 | U I |
| NT-44 | Moderator (AssignShifts holder) on another author's note | delete 200 with `deletedAs:"moderator"`; edit and restore 403; deleted text visible only to author and moderators | FND-04, UI-04 | U I B |
| NT-45 | Draft staging: S1 in Draft Mode stages slot Free Text and a header note; S2 watches the same calendar (Shifts, Chores, On-Call) | S2 sees nothing and gets no realtime event until commit; after commit both appear with one event per anchor; the session's staged rows are gone; discard instead → nothing remains | FND-07, UI-06 | U I B |
| NT-46 | Draft clash: S1 stages "Avi all day" (base v1); S2 saves "Dana until noon" live (v2); S1 commits | commit dialog shows both versions; Keep live → v2 stays; Use draft → v3 "Avi all day" with history keeping v2; a live edit between preview and commit → 409 `ANNOTATION_CLASHES` and the dialog asks again, nothing applied | FND-07, UI-06 | U I B |
| NT-47 | Drafter loses AssignShifts, or the tab is deactivated, before commit | affected staged changes reported unauthorized/refused and not applied; scheduling cells follow today's skip rules | FND-07, UI-06 | U I B |
| NT-48 | Team read scope: molecule-wide director of desk 2 opens Team for desk 1; a user who cannot open that Team probes it (page and `GET Range/Cell/NoteHistory` with `overview:1`) | director sees desk 1's Overview annotations **and legacy C** read-only (and the chores/leave fixed by EVT-03); writes → 403; the other user gets 404 — no text, markers or counts | FND-01, TM-01, EVT-03, LEG-02 | S I B |
| NT-49 | Personal-data export for a user with Overview, Shifts By Person and Chores person-day annotations, a deleted note about them, and notes they wrote about others | export contains the current Overview person-day Free Text and non-deleted Cell Notes about the user (no revisions, no author ids); not the Shifts/Chores ones, not the deleted note, not their notes about others; no section for a user without such annotations; legacy C and on-duty notes unchanged | LEG-05 | I |
| NT-51 | On-duty scope (P0-07): area-1 editor creates/deletes a duty for an area-1 user, an area-2 user, a Project-2 user; an Assigner (desk-scoped grant) for an own-desk and another desk's user; a self-scoped grant holder for their own and someone else's duty; Trainee; `Pages/Public/OnDuty` create/cancel; On-Call draft entry with an out-of-scope or empty area; REST create/update/delete out of scope; rotation run with an out-of-scope user | 200 / 403 / 403; Assigner 200 / 403; self-scoped holder 200 / 403 and no area edit mode; Trainee 403; Public/OnDuty and draft entry 403 (empty area: AdminAccess only); REST 403; rotation skips and reports; on-call editing inside the actor's scope unchanged. Owner rows recorded as DEF-PRJ (RD-04) | P0-07 | U I B |
| NT-52 | API keys (P0-08): two pending approvals; request → approve → reveal; approver tries to reveal; second and parallel reveals; regenerate by owner and by admin; REST write; DB inspection after migration + VACUUM; pre-existing key | approvals coexist; approval shows no key; requester sees it once; approver refused; exactly one parallel reveal succeeds; regenerate returns no key and the owner reveals once (admins never see a key); REST write credited to the requester; no plaintext stored; old key still authenticates — incl. a key without a request row (RD-08); a deactivated owner's key → 401 until reactivation (RD-10); deleting the approving admin succeeds and the key survives | P0-08 | U I B |
| NT-53 | Shift assignment scope (P0-09): Oren admin assigns into an Ella shift — live, through a Draft commit, and through `/Assignments/Manage`; Ella admin assigns; Ella admin clears a pre-existing mis-stamped slot; Oren admin enters a Draft on Ella's calendar; a DepartmentLead assigns someone from another desk of their molecule to a Tech shift | 403 and no instance in every path (draft commit reports Unauthorized); 200 with the slot stamped in Ella; 200 (no lock-out); draft entry 403; DepartmentLead 200 (as today, RD-11) | P0-09 | U I B |
| NT-50 | Non-assigner uses Quick Entry "Add day note" on Shifts | opens header **Add note** with the pending text; no Free Text write; assigner gets the header Free Text editor | SH-03 | B |
| NT-54 | Row-id probes: foreign `noteId` on NoteEdit/NoteDelete/NoteRestore/NoteHistory; another user's `draftSessionId` on Draft/*, CommitPreview, `GET Cell` and `GET CellFragment`; the caller's own committed/discarded session; a `changeId` from another session in `annotationResolutions` | foreign ids 404 (never 403 — no existence oracle); own inactive session 409 `DRAFT_INACTIVE`; foreign `changeId` → 400 and nothing applied | FND-05, FND-07, QA-01 | S I |
| NT-55 | Project bound: a Project-1 Director and the Project-1 Owner probe `onduty:{Project-2 area}` (read, note, Free Text) and every annotation scope of Project 2 | 404 for both — annotations are Project-bounded even for Project-scoped grants | FND-01, QA-01 | S I |
| NT-56 | Switch turned off while drafts on Shifts/Chores/On-Call hold staged annotations; commit each | commit succeeds, scheduling applied, staged annotations dropped with "N draft note edits were not published"; never 409; Draft/* endpoints 404 | FND-07, UI-06, QA-03 | U I B |
| NT-57 | Switch turned off while a dirty editor is open | the next save gets 404; the editor keeps the text with "notes are switched off — copy your text"; draft recovery keeps it | UI-03, QA-03 | B |
| NT-58 | EVT-03 negative: a user who cannot open desk X's Team requests it; rows outside the authorized user set | no leave, chores or C of desk X; the builder never loads rows outside the authorized set | EVT-03 | U S |
| NT-59 | Draft clash through the **Chores** and **On-Call** commit flows (live edit between preview and commit) | 409 → the dialog asks again; nothing applied | UI-06 | B |
| NT-60 | PDR-12 desk move: the subject of Overview person-day annotations moves to another desk | rows kept under their original scope; not shown on the new desk's Overview; shown again if they return; Shifts/Chores person-day annotations stay on their calendar while the person is a row | FND-02 | U D |
| NT-61 | PDR-13: Free Text chosen on All | the same mode on every tab and on By Person of that calendar; another calendar unaffected; Team keeps its own `team:{desk}` mode | FND-06, UI-01 | U B |
| NT-62 | Mode availability | Free Text hidden for a viewer without writable anchors; Quick Entry hidden where today's toggle is absent; stored Quick Entry on a coarse-pointer device → effective Regular, stored value unchanged | UI-01 | I B |
| NT-63 | Area-wide shift type (RD-03), with `MoleculeId` set and with `MoleculeId` null: an assigner of a sibling molecule in the area; an assigner of another area | sibling: assign, clear and slot Free Text allowed; other area: 403/404; never an all-null scope | P0-09, FND-04 | U I |
| NT-64 | F2 and the pencil in Regular and Quick Entry modes | open the Free Text editor for writers without changing the mode; nothing for read-only viewers | UI-03 | B |
| NT-65 | Overview date-header Free Text by an employee holding WriteOverviewNotes (spec D21) | allowed on their active desk; another desk → 404 | OV-01 | I B |
| NT-66 | Mixed browsers after the switch is on: old A and B clients via route interception serving the `e02fd55` JS; the old C save (inline in `Overview.cshtml:345-376`) via a tab opened on `-Build e02fd55`, then the release build started on the same DB (`-KeepDb`) | old "Add day note" shows the server's reload message; old B note and old C save show their generic error; nothing written | SH-03, QA-03 | B |
| NT-67 | Audit rows | C save audit (always on) and every annotation audit hold ids, kinds and text length — never note text | P0-11, FND-05 | U |
| NT-68 | Tab color injection: save `red;outline:4px dashed` as a tab color (admin page and service); a legacy non-hex color already in the DB (fixture writer) | stored as no color — the admin page's existing behavior, now also enforced in `ShiftTabService`; the legacy value renders no inline style | P0-01 | U B |
| NT-69 | `GET Range` with a span over 62 days | 400 | FND-05 | I |
| NT-70 | Hub joins with the switch on: `mil1` switched to desk 2; an Assigner on a sibling molecule's Chores; an AreaAdmin on a sibling molecule's Shifts; a Project-2 listener — then the same with the switch off | switch on: the first three receive `AnnotationChanged`, the Project-2 listener nothing; switch off: legacy join results | FND-05 | U B |
| NT-71 | Notify on a shared/area shift slot whose assignee cannot read the cell | that person is listed as "cannot see this cell" and not notified; notifications and emails carry no annotation text | LEG-04 | U I |
| NT-72 | `LegacyNote` and `AssignmentDetails` for an item not displayed in the given scope (other molecule or Project; B whose subject is not a row; chip id from another calendar) | 404 | LEG-01..03, EVT-04 | S I |
| NT-73 | Persona regression diff after P0-07/P0-09 (ported `bv11_persona.py` with relative dates vs `baseline/personas_e02fd55.json`) | only the intended on-duty and shift-assignment cells change | P0-07, P0-09, QA-01 | B |
| NT-74 | Chores: employee clicks a colleague's cell (Regular); Free Text-mode click on a read-only cell | Add note opens (never a dead editor); Free Text mode shows a hint plus Add note | CH-01 | B |
| NT-75 | Mobile full-screen editor and shortcuts | Enter inserts a newline, explicit Save/Cancel; Alt+Arrow period navigation and Ctrl+P ignored while typing; Escape closes the top-most layer first (modal → sheet → popover → editor → aside); an editor reopened after a failed save asks before discarding | UI-03 | B |
| NT-76 | Own echo and second tab | the writer's own `AnnotationChanged` never shows "changed elsewhere" — also when it arrives before the save response while the user is back on that anchor; two queued saves on one anchor never 409 each other; the same user's second tab updates | UI-03 | B |

## Regression scenarios (RT) — existing workflows must behave exactly as in `03_BROWSER_VERIFICATION.md`

| ID | Workflow | Check |
|---|---|---|
| RT-01 | Shift assign via `+` sheet, Quick Entry, capacity increase prompt | same requests/responses as BV-06; override modal unchanged |
| RT-02 | Remove via chip × (two clicks), trainee add/remove | `ClearAssignment` semantics unchanged |
| RT-03 | Chores create/undo/restore; typed chores | unchanged |
| RT-04 | On-call assign/delete; officer-rank error | unchanged (except P0-02 people-only list) |
| RT-05 | Time-off QE entries (vacation/after/day at), Requests flows | unchanged (DEF-B2 still present until its separate fix) |
| RT-06 | Draft Mode enter/stage/commit/discard on all three calendars | unchanged |
| RT-07 | Legacy day-note delete rules (BV-05) | unchanged |
| RT-08 | Row reorder, column resize, lazy rows, groups, tabs, distribution lists, filter modal | unchanged after in-place refresh changes |
| RT-09 | Keyboard arrow navigation (LTR/RTL), Enter opens `+` sheet in Regular | unchanged |
| RT-10 | Justice drawer, print, Capacity Mode badges | unchanged |
| RT-11 | ICS feed, archive export, REST v1 chores/on-duty, import, personal-data export | outputs equal to `baseline/outputs_e02fd55/` (P0-06, frozen snapshot) **after normalization** (timestamps, generated ids and archive `CreatedAt` → placeholders); no annotation fields; the export's annotation section absent while a user has none |
| RT-12 | Full xUnit suite | all green; count ≥ 2161 plus new tests, minus only the tests a task names as rewritten/removed (no unexplained drop) |
| RT-13 | Rollback rehearsal (QA-03): with annotations stored, an Owner switches `FF_CALENDAR_ANNOTATIONS` off — while a dirty editor is open, a draft holds staged annotations and a pre-switch tab is open — then on; then on again after a hotfix redeploy | off: `compare_baseline.py` shows only the always-on delta; legacy creation works again; annotations hidden and nothing deleted; NT-56 and NT-57 behave as specified; time to effect recorded; on: annotations visible again for every desk at once; after the redeploy the flag keeps its state |
| RT-14 | Backup, restore and redeploy drills (QA-03, Production mode, `-Build e02fd55`) | an Owner → Backup copy kept off the server restores and starts; the previous package starts on the migrated DB with core flows working (and is recorded as reopening the always-on fixes) |
| RT-15 | Warm-cache assets after deploy | a browser with a warm cache gets the new CSS/JS without a hard refresh (versioned links only); served literals present |

---

## Coverage matrix

| Requirement area | U | I | D | B | S | M |
|---|---|---|---|---|---|---|
| Identity & scope (§1, D3, D4, D18) | FND-01 tests | API scope tests | ScopeKey assertions | AC 1, 8, NT-06 | NT-02, NT-04 | — |
| Tabs, two levels (PDR-01) | FND-01 tests | Range inherited items | `ScopeKey` with `:tab{id}` | NT-41, NT-42 | NT-43 | — |
| Draft staging (PDR-05) | FND-07 tests | Draft endpoints, commit 409 | `DraftAnnotationChanges` deleted at commit | NT-45, NT-46, NT-56, NT-59 (UI-06) | NT-47, NT-54 | — |
| Security fixes (P0-07/08/09) and Project bound | scope tests | endpoint/REST tests | no instance/duty written out of scope | NT-51..53, NT-73 | NT-54, NT-55, NT-63, QA-01 | — |
| Always-on privacy (P0-01, P0-11) | CSS/audit tests | payload tests | — | NT-30, NT-68 | NT-27, NT-67 | — |
| Switch-off rollback | seed/feature tests | — | nothing deleted | RT-13, NT-56, NT-57 | — | rehearsal |
| Free Text storage & concurrency (D9, D23) | FND-03 | FND-05 | AC 4, 15 | AC 14-16 | NT-01 | — |
| Cell Notes & history (D10-D12, D24-D26, D37) | FND-03/04 | FND-05 | revisions | AC 17-18 | NT-03 | — |
| Modes & keys (D8, D22, D33-D35) | FND-06 | Mode endpoint | prefs rows | AC 2, 12-15 | — | keyboard-only |
| Cross-view indicators (D19, D30, D32) | page tests | — | — | AC 5-7 | — | — |
| Event projections (D5, D27-D29) | EVT tests | builder tests | — | AC 9-11 | NT-05 | — |
| Team projection (D16, D41) | — | TM tests | no Team rows | AC 10 | NT-05 | — |
| Legacy (D13, D15, D17, D20, D36, D40) | render tests | 400 gating tests | no new A/B/C | AC 20-21, NT-66 | NT-72 | — |
| Assignment notes (D14, D43) | details tests | details API | — | AC 22 | IDOR | — |
| Notifications (D38) | recipient tests | notify API | notifications rows | AC 19 | token tamper | — |
| Security (§7.5) | authorizer matrix | endpoint 403/404 | — | AC 23 | QA-01 suite | — |
| Collaboration (§5) | — | — | versions | AC 15, 24 | — | multi-PC |
| UX/RTL/mobile/a11y (§7.8) | — | — | — | AC 24, NT-15/20 | — | NVDA, real touch |
| Performance | — | — | — | `perf_check` thresholds (05 §14) on `dense` / `rehearsal` | — | on-site staging timing |
