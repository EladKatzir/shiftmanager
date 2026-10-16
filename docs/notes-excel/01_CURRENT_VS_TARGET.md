# 01 — Current vs Target (traceability matrix)

**Three layers:** *Reported OLD* = what the spec/briefs say; *Actual* = this session's code reading + browser runs (status codes below); *NEW* = agreed target. Disagreements are flagged **≠**. Product intent is never rewritten to match code.

Status: **V** verified end-to-end · **V≠** verified but contradicts/extends the report · **P** partially verified · **C** code-verified only · **B** blocked · **NI** not implemented · **NA** not applicable.

Code keys: `[SH]` `Pages/Calendar/Shifts.cshtml(.cs)` · `[CH]` `Chores` · `[OC]` `OnCall` · `[OV]` `Overview` · `[TM]` `Team` · `[TBL]` `Table.cshtml.cs` · `[ROW]` `_CalendarRow.cshtml` · `[HDR]` `Components/ExcelCalendarTable/Default.cshtml` · `[VM]` `ExcelCalendarTableViewComponent.cs` · `[QE]` `wwwroot/js/calendar-quick-entry.js` · `[IE]` `calendar-inline-edit.js` · `[BS]` `calendar-bottom-sheet.js` · `[KN]` `calendar-keyboard-nav.js` · `[RT]` `calendar-realtime.js` · `[DNP]` `calendar-day-notes-panel.js` · `[SCS]` `ShiftCalendarService.cs` · `[OVB]` `OverviewCalendarBuilder.cs` · `[DNS]` `CalendarDayNoteService.cs` · `[TES]` `CalendarTextEntryService.cs` · `[GS]` `GrantService.cs` · `[HUB]` `Hubs/CalendarHub.cs` · `[VAS]` `VacationApprovalService.cs`. Evidence ids `BV-xx` → `03_BROWSER_VERIFICATION.md`.

---

## 1. Calendar model and identities (spec §1)

| ID | Requirement | Reported OLD | Actual | NEW | Code | Scope / permissions | Gap → tasks | Verify |
|---|---|---|---|---|---|---|---|---|
| R-1.1 | Semantic cell identity, not row/col | n/a | **NI** — only `data-row-id`/`data-date`; A keyed `(m, jt, tab)` | anchors: header, person-day, shift slot, duty slot per calendar | `[DNS]` `CalendarScope`; `[ROW]` | per calendar kind | no shared identity → FND-01 | AC 1, NT-06 |
| R-1.2 | Distinguish tenant/desk/molecule/job type | — | **V≠** code "tenant" = desk; job types are area-scoped; Tech ⇔ null job type; tabs exist | `CalendarRef` + `ScopeKey` | 02 §2 | — | terminology PDR-09; tabs PDR-01 → FND-01 | FND-01 tests |
| R-1.3 | Annotations never create instances/assignments | — | A notes create none **V** (BV-02); assignment path creates instances before validation **C** | strict separation | `[TBL]:870-896` | — | FND-03, SH-01 | AC 4, NT-26 |
| R-1.4 | Deleting assignments keeps annotations and vice versa | — | NI | independent lifecycles | — | — | FND-02 | AC 4 |
| R-1.5 | Free text ≠ events ("vacation" stays text) | QE parses "vacation" etc. **V** | QE creates approved leave on people rows **V** (BV-06) | Free Text mode never parses | `[QE]:123-130,814-853` | — | UI-03 | AC 12, NT-26 |

## 2. Calendar-by-calendar

### 2.1 Shifts — By Shift (`shift-{id}` rows)
| ID | Area | Reported OLD | Actual | NEW | Code | Scope / perms | Gap → tasks | Verify |
|---|---|---|---|---|---|---|---|---|
| R-SH-1 | Assignments (`+`, QE, chips, remove) | sheet + QE + chips | **V** (BV-01/06); QE Tab commits auto-selected day note **V≠** (BV-04) | preserve; `+` usable in Free Text | `[TBL]`, `[BS]`, `[QE]` | `AssignShifts(m, jt)` | P0-03, UI-01 | RT-01/02, AC 13 |
| R-SH-2 | Cell Free Text on slot/date | none; QE "Add day note" | **V** none | one multiline field per (calendar, shift type, date), empty cells too | — | assigner tier | SH-01 | AC 4, 5, 16 |
| R-SH-3 | Cell Notes on slot | none | NI | many, marker+count | — | any viewer with note permission (PDR-02) | UI-04, SH-01 | AC 7, 17 |
| R-SH-4 | Day header | A chips + overflow | **V** (BV-02) inline cap by width | header Free Text (assigners) + header Cell Notes (any viewer with note permission), per level — calendar and tab (PDR-01/02); A kept | `[HDR]:122-244`, `[DNS]` | A: any note-permission holder writes **V** | SH-01, LEG-01; PDR-02 | AC 1, 20 |
| R-SH-5 | Person context | B text badge, C icon for assigned people | **V** (BV-07) | indicator for **new** By-Person annotations next to the person's chip | `[SH]:1299-1329` | read = calendar viewers | SH-02 | AC 6 |
| R-SH-6 | Empty cells / rows | headers inaccessible with no rows | **V** grid absent with 0 rows (BV-05) | headers + annotations available with 0 rows | `[SH]` `Shifts.cshtml:337` | — | SH-01 | AC 3 |
| R-SH-7 | Scope: not in other job types | — | shared null-job-type rows render on several calendars **C**; area shift types on every molecule **C** | slot text per calendar and per tab (PDR-10) | `[SH]:512-545` | — | FND-01, PDR-10 | NT-06 |

### 2.2 Shifts — By Person (`user-{id}` rows)
| ID | Area | Reported OLD | Actual | NEW | Code | Scope / perms | Gap → tasks | Verify |
|---|---|---|---|---|---|---|---|---|
| R-SP-1 | Assignments + time-off sheet / QE commands | as reported | **V** (BV-06: vacation, day-at) | keep | `[BS]` `addTimeOffSection`, `[QE]`, `QuickAddTimeOff` | time-off: assign tier for target's desk | — | RT-05 |
| R-SP-2 | Person-day Free Text | B and C chips | **V** B chip ×, C read-only chip (BV-02) | one field per (calendar, person, date) | `[SH]:1349-1459` | Free Text: self or assigner; Cell Notes: any viewer with note permission (PDR-03) | SH-02 | AC 6 |
| R-SP-3 | Person-day Cell Notes | none | NI | marker = person-day notes only | — | — | SH-02, UI-04 | AC 7 |
| R-SP-4 | Linked slot context | none | NI | indicator on each shift chip → slot record | — | — | SH-02 | AC 5 |
| R-SP-5 | Day header | A | **V** same notes in both views | same header annotations as By Shift | `[HDR]` | — | SH-01 | AC 1 |
| R-SP-6 | Other structured events (same molecule) | varies | **V≠** chore/duty chips shown but loaded for **all** molecules of the user (`[SCS]:445-600`) | read-only badges, same molecule | `[SCS]`, `[SH]:1395-1418` | viewer of the calendar | EVT-01/02/04 | AC 9 |
| R-SP-7 | Reverse link (no invented rows) | — | NI | no synthetic rows | — | — | SH-02 | AC 6 |

### 2.3 Chores (`user-{id}` rows; roster = DoesChores or category)
| ID | Area | Reported OLD | Actual | NEW | Code | Scope / perms | Gap → tasks | Verify |
|---|---|---|---|---|---|---|---|---|
| R-CH-1 | Assignments | `+` title/type sheet; QE typed/untyped | **V** untyped (BV-04); typed **B** (no active types) | preserve | `QuickAddChore`, `[QE]` | `AssignChores` (unscoped `HasGrantAsync`) | — | RT-03 |
| R-CH-2 | Regular click | opens B note box | **V** (BV-02); on touch → chore sheet without note field **V** | opens Chores Free Text for writers (own row, or AssignChores); **Add note** on a colleague's cell otherwise; same on touch | `[QE]:63-83,1090-1121` | Free Text: self or assigner (PDR-03) | CH-01, UI-05 | AC 21, NT-74 |
| R-CH-3 | Free Text mode | QE free text → "Create chore" | **V** for assigners | literal text, never a chore | `[QE]:772-805` | — | CH-01 | AC 12 |
| R-CH-4 | Cell Notes | none | NI | person-day notes | — | any viewer with note permission (PDR-03) | CH-01 | AC 17 |
| R-CH-5 | Day header | none | **V** no headers annotations (BV-02) | Chores header Free Text + notes, also with 0 rows | `Chores.cshtml:241` | assigner tier | CH-01 | AC 3 |
| R-CH-6 | Chore details (D) | notes not shown; My timeline | **V** (BV-04) | show D in chore details | `PersonalTimelineService.cs:158` | — | EVT-04 | AC 22 |
| R-CH-7 | Other events | varies | **V** shift commitment chips, duty chips, HOME chips | read-only, same molecule | `[CH]:654-717` | — | EVT-01/02 | AC 9 |
| R-CH-8 | Scope source | — | **C≠** claim company, not switcher-aware | switcher-aware | `[CH]:133-163` | — | CH-01 | NT-36 |

### 2.4 On-Duty / On-Call (`dutytype-{n}` rows; area scope)
| ID | Area | Reported OLD | Actual | NEW | Code | Scope / perms | Gap → tasks | Verify |
|---|---|---|---|---|---|---|---|---|
| R-OD-1 | Assignments | `+` user sheet; QE assigns person | **V**; **B1 wrong assignee V** (BV-04b) | preserve, minus B1 | `[QE]:1542-1544`, `QuickAddOnDuty` | on-call `CanEdit` incl. `EditOnCallCalendar` (all employees **V**) — unscoped today; P0-07 scopes every writer to the target person (always on) | P0-02, P0-07 | NT-30, NT-51 |
| R-OD-2 | Free Text duty slot | none; "No matches" | **V** | one field per (area, duty type, date); kept when assignee changes | — | on-call editors of that area (PDR-14) | OD-01 | AC 23 |
| R-OD-3 | Cell Notes | none | NI | marker+count | — | any viewer with note permission, Trainees included (PDR-02) | OD-01 | AC 17 |
| R-OD-4 | Day header | no A | **V** (BV-02) | On-Duty header annotations | `[HDR]` | — | OD-01 | AC 3 |
| R-OD-5 | Person context B/C | badges for assigned | **V** (BV-07c) | keep legacy display | `[OC]:579-605` | — | LEG-02/03 | AC 20 |
| R-OD-6 | OnDuty.Notes (E) | no UI; fed into colour | **V** CSS injection (seeded via API, BV-04) | read-only in duty details; safe rendering | `[OC]:572`, `[ROW]:113` | — | P0-01, EVT-04 | AC 22 |
| R-OD-7 | Live refresh | — | **V** `location.reload()`; duty changes never broadcast (DEF-OCRT) | in place + content-free duty broadcasts (RD-01), switch on | `OnCall.cshtml:337-359` | — | OD-02 | AC 24 |

### 2.5 Overview (desk scope)
| ID | Area | Reported OLD | Actual | NEW | Code | Scope / perms | Gap → tasks | Verify |
|---|---|---|---|---|---|---|---|---|
| R-OV-1 | Purpose | desk view across job types | **V** desk = switcher-aware company; rows = home-desk users | preserve | `[OV]`, `[OVB]` | any user (own desk) | — | AC 10 |
| R-OV-2 | Regular editing | dblclick → C editor (WriteOverviewNotes) | **V**; blocked when QE on **V≠** (BV-03); unreachable on touch **V** | dblclick → Overview Free Text | `Overview.cshtml:385-408` | `WriteOverviewNotes` (every role) | OV-01 | AC 21 |
| R-OV-3 | Free Text never disappears | C hidden behind chips | **V** + blank editor + silent replace + Delete always visible (BV-07) | always visible | `[ROW]:273-276` | — | P0-04, OV-01 | AC 20 |
| R-OV-4 | Cell Notes + header annotations | none | NI | desk-scoped | — | Free Text: WriteOverviewNotes holders of the desk incl. the header (spec D21); notes: any viewer with note permission | OV-01 | AC 17, NT-65 |
| R-OV-5 | Quick Entry | time-off only | **V** (`data-can-assign=false`) | unchanged | `Overview.cshtml:94-104` | assign tier for desk | — | RT-05 |
| R-OV-6 | Event display | aggregation | **V** | unchanged + compact | `[OVB]` | — | — | AC 10 |
| R-OV-7 | Historical C | one per person/day, desk | **V** any employee can overwrite **V** (BV-05) | Legacy Note details | `[TES]:144-211` | unchanged rights | LEG-02 | AC 20 |
| R-OV-8 | Live refresh / keyboard | — | **V** reload; no keyboard nav | in place; keyboard | `Overview.cshtml:264-285` | — | OV-02 | AC 24 |

### 2.6 Team (summary)
| ID | Area | Reported OLD | Actual | NEW | Code | Scope / perms | Gap → tasks | Verify |
|---|---|---|---|---|---|---|---|---|
| R-TM-1 | Purpose | summary; C read-only | **V≠** C shown only when the viewed desk is the viewer's own desk (tenant filter, BV-05); time-off/chores also dropped cross-desk (BV-06) | keep purpose | `[TM]`, `[OVB]` | picker = ViewShifts ∪ ViewAllShifts desks | EVT-03, TM-01 | AC 10, 11 |
| R-TM-2 | No annotation storage | none | **V** read-only | none | — | — | — | NT-05 |
| R-TM-3 | Overview projection | C only | NI for new | authorized Overview annotations **and legacy C** read-only; the Overview link only when the viewer can open that desk's Overview | — | anyone who can open that desk's Team (PDR-04, RD-06) | TM-01, LEG-02 | AC 10, NT-48 |
| R-TM-4 | Identity in JS | — | **V** `data-calendar-type="overview"` | add `data-calendar-surface="team"` | `[OVB]:105` | — | TM-01 | — |

## 3. Modes, keyboard, visuals (spec §3)
| ID | Requirement | Actual | Gap → tasks | Verify |
|---|---|---|---|---|
| R-MODE-1 | Three modes | **V** only QE on/off | UI-01 | AC 2 |
| R-MODE-2 | Mode per user + tenant + calendar; shared By Shift/By Person; default Regular | **V≠** one flag per browser for all calendars/accounts (BV-03) | FND-06, UI-01; per user × calendar, shared by All, tabs and both views (PDR-13) | AC 2 |
| R-MODE-3 | `+` stays in every mode | **V** (QE hides `+` of the active cell only) | UI-01 | AC 13 |
| R-MODE-4 | Explicit pencil/shortcut in Regular/QE | NI; crowded cells have no clickable body (BV-07) | UI-02 (pencil), UI-03 (F2) | NT-16 |
| R-MODE-5 | Availability rules | QE toggle by `CanWriteNote`/`CanEnterTimeOff` **C** | UI-01 | AC 2 |
| R-MODE-6 | Add Day Note → header editor, no overwrite | **V** creates A rows | SH-03 | AC 21 |
| R-KEY-1 | Enter/Tab/Shift/Alt+Enter/Escape | QE Enter commits top match; Tab discards (On-Call) or **commits day note (Shifts)** **V≠** | P0-03, UI-03; Tab follows reading direction (PDR-16) | AC 14 |
| R-KEY-2 | Autosave on outside click/actions/navigation | **V** QE blur discards; C modal save explicit | UI-03 | AC 15 |
| R-KEY-3 | Refresh must not tear down editors | **V≠** QE input destroyed; Overview/On-Call/Chores reload (BV-03) | UI-03, CH-02, OD-02, OV-02 | AC 24 |
| R-KEY-4 | Touch: usable editor | **V≠** capture handler opens sheet (BV-04d) | UI-05 | AC 24 |
| R-VIS-1 | Two-line preview + expand, full editor | NI | UI-02 | AC 16 |
| R-VIS-2 | Explicit character limits | legacy 50–1000 | 1,000 / 2,000 characters (PDR-08), FND-03 | NT-14 |

## 4. Synchronization matrix (spec §4)
| ID | Information | Actual today | NEW | Tasks | Verify |
|---|---|---|---|---|---|
| R-SYNC-1 | Shift assignment → other person-day calendars of the same molecule | shown in Chores as commitment chips; Shifts By Person shows own calendar; overlays include **other molecules** too **C** | read-only badge, same molecule only | EVT-01/02 | AC 9 |
| R-SYNC-2 | Chore assignment | shown in Shifts By Person (all molecules) **C** | same molecule; title visible | EVT-01/02 | AC 9 |
| R-SYNC-3 | On-duty assignment | shown on Shifts By Person and Chores **V** | keep (area-level) | EVT-02 | AC 9 |
| R-SYNC-4 | Vacation/Day at/After across molecules | person-day overlays use all approved requests **C**; cross-desk Team drops them **V** | consistent wherever the person is a row; approval-state aware | EVT-03 | AC 11 |
| R-SYNC-5 | Day / person-day / slot Free Text | — | owning calendar only; same-calendar views linked | SH-01/02 | AC 1, 5, 6, 8 |
| R-SYNC-6 | Cell Notes | — | owning cell; Team reads Overview notes | UI-04, TM-01 | AC 7, 10 |
| R-SYNC-7 | Legacy A/B/C visibility | A per calendar **V**; B molecule-wide **V**; C desk **V** | unchanged | LEG-01..03 | AC 20 |
| R-SYNC-8 | No annotation import via event badges | — | badges never carry annotations | EVT-02 | review |

## 5. Free Text and Cell Notes behavior (spec §5)
| ID | Property | NEW | Tasks | Verify |
|---|---|---|---|---|
| R-FT-1 | One value per anchor | unique anchor key | FND-02 | NT-22 |
| R-FT-2 | Context-aware write rights | 05 §7 matrix | FND-04 | AC 23 |
| R-FT-3 | Delete/clear never touches assignments | clear = revision | FND-03 | AC 4 |
| R-FT-4 | Version history + restore as new revision | revisions table | FND-03, UI-04 | AC 18 |
| R-FT-5 | Concurrency token, conflict shows both | `Version` + 409 | FND-03, UI-03 | AC 15 |
| R-FT-6 | Past/present/future dates | date window | FND-01 | AC 16 |
| R-CN-1 | Many notes per anchor, own edit, admin delete | notes table + moderator rule | FND-03/04 | AC 17-18 |
| R-CN-2 | Marker only when readable notes exist; count | marker partial | UI-02/04 | AC 17 |
| R-CN-3 | Side panel desktop / full screen mobile / URL | panel + `/Calendar/Notes` | UI-04 | AC 17 |
| R-CN-4 | Panel pinned; protects unsaved edits | panel state | UI-04 | AC 17 |
| R-CN-5 | Server re-checks URLs, no leakage | 404 policy | FND-05, UI-04 | NT-04 |
| R-COL-1 | Autosave, retry, recovery isolated per user | editor | UI-03 | AC 15, NT-11 |
| R-COL-2 | Live refresh preserves editors | guard + patch | UI-03 | AC 24 |
| R-NOT-1 | Silent by default; explicit notify with preview | notify flow | LEG-04 | AC 19 |
| R-NOT-2 | Legacy notification behavior unchanged | B still notifies on legacy creation (disabled once the release is live) | LEG-03 | AC 20 |

## 6. Notes inventory (spec §6) — see the full table in 02 §7
| Id | NEW requirement | Actual status | Tasks |
|---|---|---|---|
| A | keep chips/delete; Add Day Note → header Free Text; no new A | **V** create/display/delete; header only on Shifts | SH-03, LEG-01 |
| B | keep chips/badges, delete + notification rights; new writing → Free Text | **V** create (Chores), display (5 views), in-app notification; no live propagation | CH-01, LEG-03 |
| C | keep, accessible, Legacy details; new writing → Overview Free Text | **V** + data-loss defect DEF-HC | P0-04, OV-01, LEG-02 |
| D | show in chore details; keep integrations | **V** stored, My timeline only | EVT-04 |
| E | read-only duty details; safe rendering | **V** CSS injection | P0-01, EVT-04 |
| F | read-only shift-assignment details | **C** no writer | EVT-04 |
| G1/G2/G3 | unchanged | G1 **V** "Entered on calendar"; G2/G3 not re-checked | — |
| H | consistent display, tenant-wide | **V** 4 views; cross-desk Team missing | EVT-03 |
| UserDayNote | inventory only | **C** unused | — (no change) |
| Exports | no silent contract change | ICS none; personal export has C and E; archive D/E | LEG-05 (PDR-07: add the user's Overview person-day annotations) |

## 7. Compatibility rules (spec §7)
| Rule | Status today | Plan |
|---|---|---|
| 1 Audit before schema | done in this research | 02 |
| 2 Shared service / adapters | — | FND-01..05 |
| 3 No merge of A/B/C into Free Text | — | no migration of legacy data |
| 4 Explicit scope + cell type | — | `ScopeKey` + anchor |
| 5 Server authorizes everything | partly (legacy endpoints do) | FND-04/05 |
| 6 Legacy chips visible + Legacy details | chips visible except hidden C | P0-04, LEG-01..03 |
| 7 Legacy audit/notifications kept; new revision model | — | FND-03, LEG-03 |
| 8 Dense/mobile/keyboard/a11y/RTL tests | BV-04/05/08 baseline | UI-05, QA-02 |
| 9 Draft/capacity preserved | **V** drafts disable live notes | annotations staged with the draft, clash dialog at commit (PDR-05) — FND-07, UI-06, NT-29, NT-45..47 |
| 10 Reversible rollout, no legacy duplicates | — | one-go release for every desk with a global emergency switch (P0-05, QA-03 synthetic rehearsal); legacy create endpoints answer 400 `LEGACY_WRITE_DISABLED` while on; the approved always-on fixes are not reversible by the switch (RD-02) |

## 8. Acceptance criteria → tasks (summary; full steps in 07)
AC1 FND-01/SH-01/OV-01 · AC2 UI-01/FND-06 · AC3 SH-01 (+CH/OD/OV headers) · AC4 SH-01/FND-03 · AC5–7 SH-02/UI-04 · AC8 CH-01 · AC9 EVT-01/02/04 · AC10 OV-01/EVT-03/TM-01/LEG-02 · AC11 EVT-03 · AC12 UI-03/CH-01 · AC13 UI-01/03 · AC14 UI-03 · AC15 UI-03/FND-03 · AC16 UI-02/03 · AC17 UI-04 · AC18 FND-04/UI-04 · AC19 LEG-04 · AC20 P0-04/LEG-01..03/TM-01 · AC21 SH-03/CH-01/OV-01 · AC22 EVT-04/P0-01 · AC23 FND-04/05/QA-01 · AC24 UI-03/05, CH-02, OD-02, OV-02.
