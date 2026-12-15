# Playtest fixes — owner items, controller diagnosis, owner decisions (2026-12-15)

Branch `notes-excel` @ `a95ecc1` (not pushed). Playtest instance = lane 1 (127.0.0.1:5199), DB copy `%TEMP%\sm-notes-db\app.db` (do not wipe; reproduce on a lane-2 copy made with `run_isolated.ps1 -Lane 2 -SourceDb <lane-1 db>`).
This file is the intake: what the owner reported (their words, condensed), what the controller found in a first pass, and what the owner decided. The controller's first-pass diagnosis is a hypothesis until the item-analysis agent (`01_ITEM_ANALYSIS.md`) confirms it.

Item IDs: `O<n>` = owner's numbering in the order they were reported (first list O1–O5, second list O6–O9).

---

## O1 — Blueprints: duplicate predefined shifts; deleting "Morning" fails
**Owner:** On `/Owner/Blueprints`, user yuval@d360.dom (מ"מ אלחוט, Oren) saw several copies of each predefined shift. Deleting one worked (it left `/Calendar/Shifts` as intended). Deleting the other "Morning" (not a custom shift) failed: `זו אינה משמרת טקסט — אין לך הרשאה לערוך משמרות מסוג אחר`. She wants to choose which predefined shifts appear on her calendar (keep Offline + Home, drop the rest).

**Controller diagnosis (DB + code):**
- yuval = user 622, Role Director, desk 16 "HQ" (כלל צוותי), molecule 1 Oren, JobType 1 Alhut.
- Oren had MORNING/AFTERNOON/NIGHT once per job type: ids 1/2/3 (JobType 1 אלחוט) and 4/5/6 (JobType 3 טקסט) — seeded per job type by `ShiftTypeSeedService.SeedForJobTypeAsync`.
- `Blueprints.cshtml.cs:124-141` lists every shift type of the molecule (all job types, + area + desk scopes); the job type is only a small badge (`Blueprints.cshtml:277-280`). So "duplicates" = one set per job type.
- Audit log: yuval deleted id 1 (אלחוט MORNING) — success. The failing one is id 4 (טקסט MORNING): `CheckEditGrantForShiftTypeAsync` (`Blueprints.cshtml.cs:684-726`) correctly refuses (her EditShiftTypes grants are for JobType 1). Server behaviour is correct; the page invites an action she can't do.
- Deleting a shift type is **molecule-wide**: talia (desk 3 מחנות) deleted אלחוט AFTERNOON/NIGHT (ids 2,3) for all of Oren (audit 264/265).
- Remaining non-טקסט rows on the אלחוט calendar: HOME, OFFLINE, HOME_AM/HOME_PM (both named "After/אפטר"), CUSTOM_TACTICAL_MORNING/NIGHT (JobType null) + אלחוט customs.

**Owner decision (R164):** *Filter + per-desk hide.* Blueprints shows by default only job types the user may edit, with a clear job-type label. Add a per-desk "hide from my calendar" so a desk drops a shift without deleting it for the molecule. Controller's proposals (stated to owner, not objected): who may hide = whoever may edit that shift type (existing `CheckEditGrantForShiftTypeAsync` rule, no grant change); hide applies to viewers whose current desk (`_tenantResolver.GetCurrentTenantId()`) is that desk; a hidden shift that has assignments in the viewed period still renders its row (no assignment disappears).

## O2 — Shifts calendar: tab strip covered + empty space in the table
**Owner:** `<div class="cal-tabs" role="tablist">` is covered by `<div class="excel-calendar excel-calendar--resizable">`; weird empty space in the table (screenshot: table ~1350 px in a ~1880 px container, white area on the inline-end/left side in RTL; the "סה"כ משמ" header clipped).
**Controller hypothesis:** `.cal-tabs` (`Shifts.cshtml:530-538`) has `overflow-x:auto` inside the flex column `.cal-page` → its automatic min-height becomes 0 and it shrinks under the `flex:1 1 auto` `.excel-calendar` (`calendar.css:2749`). Empty space: under `.excel-calendar--resizable` (`table-layout:fixed`, `calendar.css:4855`) the colgroup widths sum to less than the container (check `calendar-column-resize.js` / `CalendarColumnPlanner`). Needs browser confirmation. NOTE: `calendar.css` is owner-protected — a fix there needs the owner's OK (flag in the plan; prefer the page `<style>` / switch-on layer if equivalent).

## O3 — Arrow keys in Quick Entry / Free Text
**Owner:** arrow keys should move between cells while in quick entry / free text mode; today only Tab does.
**Controller diagnosis:** `calendar-keyboard-nav.js:201-218` moves only when the cell itself is focused; once the Quick Entry input is open, `calendar-quick-entry.js:1514-1521` uses Up/Down for the suggestion list and Left/Right stay in the input; Free Text editor (`calendar-freetext-editor.js`) keeps arrows for the caret.
**Owner decision (R165):** *Excel-like.* Empty input → all four arrows move to the neighbour cell and open its input (as Tab does, RTL-aware, same skip rules as keyboard-nav). Once text is typed → Up/Down pick suggestions, Left/Right move the caret. Same rule in Free Text.

## O4 — Analytics + Home
- **O4a** `/Admin/Analytics?...level=CompaniesInMolecule`: the `drill-arr` "› כניסה" does nothing. Diagnosis: `Analytics.cshtml:766-800` emits `data-drill-href` on the row; `justice.js:523-532` only handles Enter/Space keydown — no click handler, the arrow is a `<span>`. Bug.
- **O4b** Company names show in English. Diagnosis: `JusticeService.cs:320/362` and `:463/472` use `Company.Name` (English) instead of `DisplayName` (Hebrew, e.g. "מחנות"); molecules similar (`:385/437`). Bug.
- **O4c** Home "השבוע" card: talia@d360.dom (user 618, desk 3) has 3 "manager morning" shifts this week (Dec 15/16/17) but the card shows 1. Diagnosis: `Home/Index.cshtml.cs:~145-202` loads ShiftAssignments `.Include(ShiftInstance)`; EF applies the ShiftInstance tenant query filter (`AppDbContext.cs:1037`) to the required navigation → INNER JOIN drops instances 121/122 whose `ShiftInstance.CompanyId = 16` (created by yuval, desk HQ); instance 127 has CompanyId 3. Root cause class: molecule-wide shift instances are stamped with the creator's desk, and any "my shifts" read that goes through the ShiftInstance tenant filter loses them. Bug — and a likely systemic class (sweep).
- **O4d** Justice table counts wrong. Diagnosis: `JusticeService.CountActualPerUserAsync` (`:557-590`) counts by `ShiftAssignment.CompanyId` (correct) but caps at `today` (`endCap`), so planned future shifts are not counted (talia: 1 counted on Dec 15; Dec 16/17 future).
  **Owner decision (R166):** *Whole period, split:* count every assigned shift in the selected period, shown as "done" and "planned" separately; fairness includes the plan.
- **O4e** Home page shows shift names in English in Hebrew mode. Diagnosis: `Home/Index.cshtml:95` `ShiftType.Name` (English-only computed property, `Models/ShiftType.cs:107`); `WhoIsOnShiftService.cs:53,160,227` uses `NameEn`/English `FormatShiftName`; PersonalSpine item titles (check source). Localized resolver exists: `ICompanyLocalizationService.ResolveShiftTypeNameAsync(shiftType, companyId, culture)`. Bug.

## O5 — Sidebar customization (new feature)
**Owner:** an Owner-level page to customize the sidebar per job type, per role, per desk and per molecule; e.g. soldiers in Oren אלחוט see only Schedule, Team and My Desk. Base = what each role sees today; "hide"/"unhide" like hiding slides in PowerPoint.
**Owner decisions (R167):**
- Overlap semantics **A — hiding only adds up**: each rule only hides; if any rule matching a person hides an item, it is hidden.
- Page goes in the Owner sidebar's **Access** hub (`NavRegistry.cs` `Hub("Nav2_Access", ...)`).
**Controller design (played back to owner, not objected):**
- Rule = four filters (role template, job type, molecule, desk; each may be "all") + set of hidden nav items. Matching uses the person's primary `RoleTemplateId`, `JobTypeId`, home molecule, home desk.
- Editor shows today's whole `NavRegistry` tree with an eye toggle per item; hiding a hub/subgroup hides its children. Rule header shows how many people it covers; "preview as user…" shows the resulting sidebar.
- Cosmetic only: hidden = not in the sidebar and not in the command palette; a direct link still opens the page; no permission/grant change. Never hideable: Home and the Owner's own pages (lockout guard).
- Identifier of a nav item: must be stable (route or loc key) — the planner picks and pins it.
- Open for the planner to flag as owner questions: feature switch (this is not an annotations feature — behind `FF_CALENDAR_ANNOTATIONS` or its own flag?), which policy gates the page (Owner-only, no new grant).

## O6 — "רק שלי" (Just mine) does nothing
**Owner:** on `/Calendar/Shifts?...Mode=shift&JustMine=True`, the button doesn't make the calendar show only the current user's shifts.
**Diagnosis:** `Shifts.cshtml.cs:705-709` filters only `users` (the person roster); in by-shift mode (`Mode=shift`) rows are shift types and assignments are not filtered. Bug.
**Controller proposal:** by-shift + Just mine shows only the viewer's own assignments and only shift rows where the viewer has one in the period (by-person already works). Check Chores/On-Call for the same toggle.

## O7 — Chores calendar: same empty white space
**Owner:** `/Calendar/Chores` shows the same empty space (screenshot 2: table ~1220 px of ~1930 px). Same root cause as O2 expected → one fix, verified on both pages (and On-Call/Team/Overview if resizable).

## O8 — Justice drawer simplification (DEFERRED by owner — brainstorm after all other items are fixed)
**Owner:** the Justice drawer on `/Calendar/Shifts` (`Pages/Shared/_JusticePanel.cshtml`, `wwwroot/js/justice-panel.js`) and `/Admin/Analytics` are over-complicated. Wanted instead: select a user and see a count of how many shifts they do per shift type. Owner: "brainstorm with me on this one, and we will deal with this only after we fixed all other items."
**Status:** not planned for implementation now. The plan carries it as a placeholder task (PT-xx, state "awaiting brainstorm") so it is not dropped. The analysis/sweep agents may describe what the drawer/page compute today in plain words to prepare that brainstorm.

## O9 — Audit log
- **O9a** `/Admin/AuditLog` says "assigned user 662" — who is that? Show the display name. Data: descriptions are free text and inconsistent (`Assigned user 622 (יובל חסן) to shift type 61...` vs `Assigned user 622 to shift instance 126`, `... by user 618`). Fix both write-time (consistent "name (id)") and display-time (resolve ids in old rows).
- **O9b** Coverage: does the log cover every action? Owner wants every important action covered. Today ~85 action names logged by hand from ~55 files.
  **Owner decision (R168):** *A — automatic safety net + readable entries:* every saved change to important data is logged automatically (who, what, before/after) by a central change-capture (e.g. EF SaveChanges interceptor); the existing hand-written entries stay for readable text.
  Planner must flag: personal data in before/after values (exclude password hashes/salts, tokens, API keys; PDR-07 personal-data export scope), write-path performance, noise (which entities count as "important"), interaction with Draft commit / purge / archive / import.
- **O9c** Size: owner suggested a zipped edition per month, keeping only the current month. **Controller proposal (stated, owner to confirm at plan approval):** keep current + previous month in the DB (searchable), each older month written to a zipped file (verified before rows are deleted), downloadable from an Owner page. Deleting audit rows = legacy-data change → owner confirmation in the plan.
  **Owner decision (R170):** confirmed — current + previous month in the DB, older months zipped (verified before delete). Owner also asked for a storage survey of the whole app (host disk 70 GB) → `03_STORAGE_SURVEY.md`.

---

## Rulings
- R164 O1 per-desk hide + filtered Blueprints (owner). R165 O3 Excel-like arrows (owner). R166 O4d whole period split done/planned (owner). R167 O5 rules hide-only, Access hub (owner). R168 O9b automatic change capture + keep hand-written (owner).
- R169 Agents (owner): Sonnet, at most 2 at once; security reviews on Opus. Owner explicitly asked for three agents for this phase: (1) item analysis, (2) related-issues sweep, (3) an **Opus** agent that writes the final implementation plan — this overrides the hand-over note "planning you do yourself" (owner's instruction). (1) and (2) run in parallel; (3) runs after both, so at most 2 run at once.
