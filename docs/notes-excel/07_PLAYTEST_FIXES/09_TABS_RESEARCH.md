# Calendar Tabs (לשוניות) — how they work, from the code (6.2.0, base `e4c6592`)

Written 2026-12-15 by the pt-help agent (read-only research; no product code changed). Paths are relative to the repo root;
line numbers are at `e4c6592`.

## 1. What a tab is, and who sees it

- A tab is a **named view of one Shifts calendar**: one molecule + one job type (Tech molecules have no job type, so one set
  of tabs per Tech molecule). `Models/ShiftTab.cs:3-16`, `Services/IShiftTabService.cs:5-12`.
- It exists **only on the Shifts calendar** (`/Calendar/Shifts`). Chores, On-Call, My Desk (Overview) and Team have no tabs.
- Each tab has: an English name and a Hebrew name (both required, both unique inside that calendar), a colour, a
  "prioritize" switch, a set of **desks** and a set of **shift types**. `Models/ShiftTab.cs:18-30`.
- **"All" is not a stored tab.** It is always the first pill and shows the whole calendar. `Pages/Calendar/Shifts.cshtml:332-357`.
- **Everyone who can open that Shifts calendar sees the tab strip** — there is no per-user or per-role visibility. The strip is
  hidden when the calendar has no tabs. `Pages/Calendar/Shifts.cshtml:332`.
- A tab is **only a view**. It never changes who may be assigned, rest / overlap / weekly-hours checks, or fairness/Justice —
  those always see every shift. `Models/ShiftTab.cs:10-12`, `Pages/Calendar/Shifts.cshtml.cs:791-806`.
- Each person's last clicked tab is remembered on the server, per molecule + job type (follows them to other computers);
  a deleted tab falls back to "All". `Pages/Calendar/Shifts.cshtml.cs:289-315`, `:446-465`; `Services/ShiftTabService.cs:280-305`.

## 2. What a tab shows

**By Shift view** — the rows are the tab's chosen shift types (`Pages/Calendar/Shifts.cshtml.cs:592-597`), plus rows that are on
**every** tab no matter what was chosen (`Services/ShiftTabService.cs:242-243`):
- HOME / After (HOME_AM, HOME_PM) / OFFLINE;
- on a job-typed calendar, every shift type with **no job type** ("shared" rows).

**By Person view** — the people whose **home desk** is one of the tab's desks (no desks chosen = everyone), plus anyone who has a
shift on one of the tab's shift types in the viewed period. Shifts of a person that belong to another tab show greyed and
cannot be clicked ("busy elsewhere"). `Pages/Calendar/Shifts.cshtml.cs:791-806`, `:1504-1512`, `:1546`;
`Services/ShiftCalendarQueries.cs:151-156`.

**The assign sheet** offers the tab's shift types (+ the always-on rows). `Pages/Calendar/Shifts.cshtml.cs:752-760`.

**Prioritize** (on by default for a new tab) — when on AND the tab has at least one desk, the person pickers list "This tab"
first and "Other in molecule" after, and choosing someone from outside the tab's desks shows a warning. It never blocks.
`Services/ShiftTabService.cs:78`, `Pages/Calendar/Shifts.cshtml.cs:304-309`, `wwwroot/js/calendar-tab-prioritization.js:44-66`.

**Empty = all.** No desks chosen = no desk restriction; no shift types chosen = every shift type of the calendar.
`Services/ShiftTabService.cs:240-247`, resx `Tabs_EmptyMeansAll`.

## 3. How to create a tab

1. Sidebar: **Scheduling ▸ Definitions ▸ Tabs** (`/Admin/Organization/Tabs`). `Services/Navigation/NavRegistry.cs:64`.
2. Pick the **molecule**, then the **job type** (skipped for Tech; auto-picked when there is only one). `Pages/Admin/Organization/Tabs/Index.cshtml:36-67`.
3. In **Add tab** fill: Name (English), Name (Hebrew), Colour (defaults to blue — the form always sends a colour),
   "Prioritize users from these companies when assigning", tick **Desks** and **Shift types**, then **Save**.
   `Pages/Admin/Organization/Tabs/Index.cshtml:200-263`.
4. The live preview at the top shows the strip as it will look. New tabs go to the **end** of the strip (creation order).
   `Services/ShiftTabService.cs:66-79`.
5. Edit and Delete are per row. Delete shows an impact message first (shift types, desks, how many people have it as their
   remembered tab, how many old day notes move to "All"). `Pages/Admin/Organization/Tabs/Index.cshtml.cs:247-275`.

Saving is all-or-nothing: if a name clashes or a choice is out of scope, nothing is saved. `Index.cshtml.cs:183-245`.

## 4. Choosing WHICH shift types appear on each tab

- The **Shift types** checklist lists every shift type whose molecule is this molecule and whose job type is this calendar's
  job type or none. `Pages/Admin/Organization/Tabs/Index.cshtml.cs:136-146`.
- That **includes desk (custom) shift types** — a desk-scoped type created in Blueprints carries the molecule
  (`Pages/Owner/Blueprints.cshtml.cs:413-424`), and a custom type created from the Schedule Table carries the molecule the user
  was on (`Pages/Calendar/Table.cshtml.cs:1918-1927`). So they ARE offered. Names follow the viewed desk's translations (PT-12b).
- A shift type can be on several tabs. Tick it on each tab where it should appear.
- A shift type that is on **no** tab is shown only on "All"; the page warns with a list ("N shift types are in no tab…").
  If any tab has **no** shift types ticked, that tab shows everything, so nothing counts as uncovered. `Index.cshtml.cs:165-179`.
- **Desk "Hide from my calendar" (PT-07)** is applied **after** the tab: a type the viewer's desk hides is not drawn on any tab
  (or "All") of that desk unless someone is assigned to it in the viewed period. Other desks are not affected; the tab
  configuration is not changed. `Pages/Calendar/Shifts.cshtml.cs:615-628`, `Services/IDeskShiftVisibilityService.cs:3-8`.
- **Just mine** is applied after the tab as well: only rows with the viewer's own shifts remain; it survives tab switches
  (the tab links carry it). `Pages/Calendar/Shifts.cshtml.cs:630-638`, `Pages/Calendar/Shifts.cshtml:334`.

## 5. Order and colours

- Strip order = creation order; there is **no reorder control** (`Models/ShiftTab.cs:27` "no drag-drop UI"). To reorder you
  must delete and recreate (which loses that tab's memberships and moves its old day notes to "All").
- Colour = a small dot on the pill; only a strict `#RRGGBB` is stored/drawn. `Services/ShiftTabService.cs:77`, `:107`.
- No "inactive" switch in the UI (the column exists, `ShiftTab.IsActive`, but nothing sets it).

## 6. Who may manage tabs

- Permission **Manage Calendar Tabs** (`ManageCalendarTabs`, grant id 138), molecule scope. `Data/SeedData/GrantTypeSeed.cs:358-361`.
- Role templates that get it: Lead (מפ"צ), BRDirector (קב"ר), Director (מ"מ), MoleculeAdmin (מפק"מ), Assigner (משבץ),
  DepartmentLead — their molecule; AreaAdmin (קב"ב) — area; Owner — project. Employees and trainees do not.
  `Data/SeedData/RoleTemplateSeed.cs:1046-1058`.
- The page lists the molecules the grant covers **plus the user's own molecule**. `Index.cshtml.cs:88-92`, `:291-299`.

## 7. Bugs / gaps found (not fixed — product code untouched)

1. **Area-wide shift types of another molecule cannot be put on a tab** (medium). The calendar draws area-wide types of the
   whole area (`Services/ShiftCalendarQueries.cs:50-59`), but the tab editor only lists types whose `MoleculeId` is this
   molecule (`Index.cshtml.cs:137-138`) and the save rejects others (`Services/ShiftTabService.cs:186-189`). Such a type
   (with a job type) therefore disappears from **every tab that has a shift-type selection** and is visible only on "All" —
   and the coverage warning does not mention it either. (The old Help even said "area-wide shifts always stay on Main".)
2. **Coverage warning lists rows that are on every tab anyway** (low). HOME / After / OFFLINE and no-job-type shared types are
   always shown on every tab (`ShiftTabService.cs:242-243`), yet `ComputeUncovered` counts them as "in no tab" when every tab
   has an explicit selection (`Index.cshtml.cs:166-179`) — a false warning.
3. **Ticking/unticking those always-on rows in the editor has no effect** (low, confusing): they are offered as checkboxes
   (`Index.cshtml.cs:137-138`) but ignored by the calendar. Edge: a tab with only always-on rows ticked shows only those rows.
4. **No way to reorder tabs or to hide one temporarily** (gap): `SortOrder` and `IsActive` exist but have no UI.
5. **By Person roster vs. picker priority disagree for multi-desk people** (low): the roster uses the home desk only
   (`Shifts.cshtml.cs:805`), the picker priority also counts other memberships (`ShiftTabService.cs:257-276`).
6. **Own molecule always added** to the manageable molecules (`Index.cshtml.cs:91-92`, `:296-297`): a user whose grant is scoped
   to another molecule can also manage tabs of their own molecule. Probably intended ("mirrors ChoreTypes") — owner to confirm.
7. **Delete confirmation mentions old day notes only**, not the tab's Free Text / Cell Notes (those stay and show read-only on
   "All" per the release notes) — wording gap. resx `Tabs_DeleteConfirm`.
8. **Hebrew wording**: `CalendarTab_OffTabWarning` (he-IL resx line ~8770) says "מהחברות" — should be "מהדסקים" (Company = דסק).
   Also "הכל" (`Calendar_Tab_All`) vs "הכול" (`Tabs_CoverageWarning`, `Tabs_PreviewHint`) spelling differs for the same pill.
9. Two desks' custom shift types with the same name look identical in the checklist (no desk shown next to the name).
