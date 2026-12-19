# ShiftManager 6.2.1 and 6.3.0 — Playtest notes (English)

Companion to `RELEASE_NOTES.en.md`. Sections 1–4 list what changed after the owner's playtest (findings O1–O9) in 6.2.1, on branch `notes-excel` / `excel-notes`, 2026-12-15. Sections 5–13 describe the 6.3.0 build (what to try, deploy notes, **known limitations and open items** in section 12, how it was verified).
Decisions taken on the owner's behalf are in `docs/notes-excel/07_PLAYTEST_FIXES/06_CONTROLLER_DECISIONS.md` (D1–D41; D33–D41 are the 6.3.0 build).
Hebrew version: not written yet (the Hebrew UI texts themselves are in the resx files; "Company" is "דסק").

- Version: **6.2.1** (was 6.1.0; 6.2.1 = 6.2.0 + updated Help pages and the desk-label `&` fix)
- 6.2.1: Help (`/My/Help`, Calendar, Admin guides) now covers calendar notes (Free Text, notes, modes, keys, tab levels, Draft, Legacy notes), tabs (create a tab, choose its shift types), Hide from my calendar, Edit name, digest/Quiet, sidebar rules, housekeeping and backups, in English and Hebrew; outdated menu paths fixed. Full suite 9638/9638. No new migration.
- 6.3.0 (suggested number; sections 5–13): Justice redesign, custom shift colours, Audit Log coverage and automatic before / after capture, calendar tabs, home types. Package version **6.3.0**, date 2026-12-18; final tests on tip `87acc21`: xUnit 11395 / 11395, Node 1647 / 1647.
- Database (6.2.1): **3 new migrations**, all additive (new tables / columns only): `AddSidebarHideRules`, `AuditLogSubjectUser`, `AddDeskHiddenShiftTypes`. They run automatically at start-up; a pre-migration copy of the database is taken first.

## 1. What changes for users

### Calendars (O2, O3, O6, O7)
- **No more empty white band** on the Shifts and Chores tables; the tab strip is no longer covered.
- **Excel-like arrow keys** in Free Text, Quick Entry and Team: with an empty editor the arrows move between cells (in Hebrew, Left = later date); with text typed they move the caret. Tab skips hidden rows, Shift+Tab goes back.
- **"Just mine" works** in every Shifts view (by shift, by person, capacity) and on Chores / On-Call / Overview; it survives week, mode and tab changes. Quick Entry is off while "Just mine" is on (with a message).
- Reordering rows while "Just mine" or a filter hides some rows keeps the hidden rows in their places.
- The calendar corner opens the filter on Shifts, Chores and On-Call; on Overview and Team (no filter) it no longer looks clickable.
- Total column is 116 px so the Hebrew header fits; dark-theme active tab label is readable.

### Blueprints / shift types (O1)
- Each user sees only their own job type's shift types, with Hebrew titles; no duplicates.
- Deleting a shift type that is still in use is **refused with counts** and points to **"Hide from my calendar"** instead.
- **Hide from my calendar** (new, per desk): hides a predefined shift type from that desk's calendar only. A hidden type still shows whenever someone is assigned to it. On that desk its empty slots (Capacity understaffing) and notes on unassigned rows are not shown; nothing is deleted and other desks are unaffected.
- **Edit name** opens with the real English/Hebrew names. Built-in types take their names from the system translation and cannot be renamed here (a note says so).
- Desk delete / molecule move are refused while the desk's shift types carry other desks' shifts.

### Analytics, Justice, Home (O4)
- Analytics drill-down works by click and keyboard; desk and molecule names are in Hebrew.
- Home "This week", Analytics and Justice count a person's shifts correctly even when the shift is filed under another desk of the molecule.
- Justice shows the whole period with done / planned split; "This month" covers the whole month.
- Shift type names are Hebrew everywhere (widgets, tab editor, conflict messages, Owner Programs).
- Desk views (Day/Week/Month/Table) also show a person's shifts on every desk they belong to.

### Sidebar (O5)
- New Owner page **Access → Sidebar rules**: hide sidebar items per role, job type, molecule or desk, with **preview as user**. Hidden items also disappear from the command palette (Ctrl/Cmd+J); the page URL still works. Home and the rules page itself can't be hidden.

### Audit log (O9)
- Audit rows show **names** (people, shifts, desks), also for old rows. On a desk's audit page only that desk's names are shown; the Owner search names everyone.
- More actions are recorded: sign-ins (success, failure, lockout, sign-out), request decisions (time off, swaps), unassign / trainee changes, permission changes, organisation changes, personal-data export, database console use (never the query text), REST API writes.
- Not recorded in 6.2.1 (recorded since, see section 8): edits to programs, master programs, home types, duty rotation, approval rules, distribution lists, announcements, e-mail templates; Griffin/SSO sign-ins. Failed sign-ins for unknown accounts are filed under the lowest-numbered desk (fixed text + IP only).
- CSV export: safe against spreadsheet formulas; the time column is labelled UTC.

### Daily digest e-mails — please read
- The daily digest **was never actually sent** before (the job found nobody). It now works. **After the update, people who once turned the daily digest on will start receiving it** (playtest snapshot: 2 people).
- At most one digest and one day-before reminder per person per day; never to deactivated users; never to people who chose **Quiet** (the one-click opt-out), including people who opted out earlier.

### Contrast fixes
- Link-buttons in dark theme (e.g. "New rule") are readable app-wide; ordinary dark primary buttons are unchanged (owner decision).
- Analytics locked comparison row is dimmed but readable; "no target" label readable.

## 2. Storage and backups (70 GB host)
- **Backups are zipped** and rotated: 7 daily, 4 weekly, 3 monthly; manual copies capped at 5; safety copies capped. Restore works from a zip (size-checked). Backup names are unique. A nightly backup that fails its integrity check is kept apart (last 3) and never pushes out a good one.
- Files in the backup folder that the app did not write are **never** touched. Old pre-purge copies outside the configured folder are only logged (delete them by hand if you want).
- The **pre-migration copy** is taken only when a database migration is pending (no longer on every restart); newest 3 kept.
- **Housekeeping** (new nightly job, Owner page **System → Housekeeping**): archives old audit / API log rows into verified monthly zips before deleting them; read notifications older than 90 days are deleted; note revisions beyond the newest 20 and older than 90 days are archived then deleted (open drafts kept). **It ships in DryRun** (counts and archives, deletes nothing). Switch `Housekeeping:Mode` to `Apply` when you are happy with the dry-run numbers.
- The old automatic 365-day audit delete is retired; audit rows are kept until Housekeeping runs in Apply.
- **Compact database**: monthly VACUUM after an Apply run that deleted rows (03:30–05:00, only with free disk ≥ 2× DB size), plus a "Compact now" button for the Owner.
- Archives hold personal data: the erasure procedure is in `RUNBOOK.md`.

## 3. Deploy notes
- Verified on 2026-12-15: a copy of the current `dev` database (125 migrations, 616 users) was started under 6.2.0 in Production mode; it migrated to 131 migrations with no errors, the integrity check is ok, and the login + calendar smoke test passed. Full test suite 9566/9566, Node 1520/1520.
- The first nightly backup after the update applies the new rotation limits at once (older backups beyond the limits are removed — only files the app itself wrote).
- Reload browser tabs that were open during the update.
- Housekeeping is DryRun: nothing is deleted until you switch it to Apply.

## 4. Known limitations / later
- Fixed in 6.2.1: a desk's own label containing `&` or `<` showed garbled (`&amp;amp;`); it now shows as typed everywhere (Q-OWNER-2).
- **Planned for later in 6.2.1** (`docs/notes-excel/07_PLAYTEST_FIXES/07_PLANNED_LATER.md`): Justice table simplification (O8), colours for custom shift types like the Area palette, PT-26 (full before/after change capture in the audit log) and the remaining audit coverage listed above.
  - Update: all of these are built in 6.3.0; see sections 5 to 10 below. What is still open: section 12.
- Program "overwrite" that skips another desk's shift says so only in the result data, not yet on screen.
- The daily digest could, rarely, be sent twice if the mail queue is delayed more than 15 minutes.
- Row orders saved during the playtest by the old partial save keep hidden rows without a fixed place.
- A swap approved through the REST API does not re-file the shift under the receiver's desk (REST contract unchanged).
- Draft Mode is dropped when changing weeks (a draft belongs to its week).

## 5. 6.3.0 (after 6.2.1): what is in this build

- **Build:** branch `ne/combined` (Justice redesign, plan 11 and the home-type work, merged). The release code is tip `87acc21` (the final full suite ran on it; the commits after it are documentation, the regenerated `FinalProductPublish/` and its own commit). Pushed only as `excel-notes`; never merged into `dev` or `release`; no tag. Version **6.3.0**, date 2026-12-18, final tests xUnit 11395 / 11395 and Node 1647 / 1647.
- **Full description** (users and administrators): section 9 of `RELEASE_NOTES.en.md` (Hebrew: `RELEASE_NOTES.he.md`). This file is the playtest view: what to try, what to expect, what is open.
- **Click-through:** `docs/notes-excel/07_PLAYTEST_FIXES/16_OWNER_ACCEPTANCE_CHECKLIST.md`. Run it on a spare lane (2 to 5) started from the latest playtest snapshot, never on lane 1 (`:5199`) or `:5000`.
- **Five parts:** Justice (section 6), custom shift colours (7), Audit Log (8), calendar tabs (9), home types (10). Deploy notes and behaviour changes: section 11. **Known limitations and open items: section 12.** How it was verified: section 13.
- **Internal, no effect for users:** a bounded-parallel test framework and a schema-template copy fix parallel test runs (T0); always pass an explicit `xUnit.MaxParallelThreads`.

## 6. Justice redesign (O8)

What to try: the Justice button on the Shifts, Chores and On-Call calendars; the Justice page (Insights ▸ Analytics); the "On-call pool" column on `/Admin/Users` (People ▸ People).

- **Numbers changed on purpose.** People are compared with the average of the people who could do the work; groups (desks, molecules, job types) with their fair share. Each row shows exact figures such as "9 = 6 + 3" (9 in total, 6 done, 3 planned). A ▲ / ▼ tag needs at least 4 people compared, a gap of at least a quarter of the average and at least 2 shifts (1 hour of chores, 2 days of on-call).
- **Three tabs** (Shifts, Chores, On-call) in the drawer and on the full page; periods Week, Two weeks, Month, Custom; People or Desks; By size or Equal share; "Compare with" with presets and both numbers; "Where to focus" and "Make it real".
- **On-call pool:** who is counted for each duty type; filled in when a duty is assigned, editable by hand on the Users page (message "On-call pool updated for <name>"). People switched off are listed apart ("Switched off") and are in no average.
- **Keyboard and dialogs (final fix wave `a5de8ff` and closeout `c84dfe8`):** the drawer keeps keyboard focus, also after moving inside it and after "Make it real"; a closed drawer is inert; dialogs open above the drawer; errors are full sentences in the interface language; custom compare dates also work on the full page.
- **Expect different figures from the old page.** Old desk figures change by design (see section 9.9 of `RELEASE_NOTES.en.md`).
- Open items of this part: L24 in section 12.

## 7. Custom shift colours

What to try: Shift Blueprints (`/Owner/Blueprints`): create a custom shift type with a colour; "Edit color" on its row; then every calendar view.

- **Preview = what is painted.** Light box and Dark box with the real name, the text colour the calendar will use (black or white, automatic) and the contrast figure; a note when the colour is very close to the page background (never blocks saving). The text on the colour is at least 4.58 : 1 for every possible colour.
- **Painted solid** in the name cell and person boxes of Shifts (By Shift and By User), on Overview (My Desk) and Team, and on Month, Week and Day. Past days, the dimmed days of Month and Week, busy-elsewhere people and other people's items show a paler version of the colour; print shows black on white with a thick coloured edge (on the right in Hebrew); a colour key on the Shifts toolbar, on Overview and on Team.
- **Only custom shift types** can be coloured; the built-in shifts keep the Area palette. The Area palette now also works in dark mode and reaches the edges of Month, Week and Day items in English; three small badges keep a readable text colour in dark mode.
- **Storage:** the existing `ShiftTypes.RowColor` column; no migration, no new permission. A change is an Audit Log row ("Shift type color changed").
- **Data check before the update (existing coloured custom types):** run this read-only query on the owner's snapshot; a custom type that already holds a colour starts to be painted solid.
  - `SELECT Id, Key, RowColor FROM ShiftTypes WHERE Key LIKE 'CUSTOM_%' AND RowColor IS NOT NULL`
  - RESULT: on the frozen playtest snapshot (`app_20261017.db`): 0 rows (2 custom shift types, none with a colour). The owner's own playtest copy and the production database were not read by this session: run the query there.
- **Month, Week and Day are not reachable in the owner's current flag configuration** (L2 in section 12): to see colours there, turn `FF_EXCEL_CALENDAR_SHIFTS` OFF at `/Owner/FeatureFlags` and restore it afterwards.
- Open items of this part: L2 to L5, L8, L13, L14 and L29.

## 8. Audit Log: coverage and automatic before / after

What to try: `/Admin/AuditLog` (Insights ▸ Audit Log) and the Owner's audit search, after editing things.

- **Named rows for eight more areas** (shift programs, master programs, home types, duty rotations, vacation approval rules, distribution lists, announcements, e-mail templates) and **ADFS sign-ins** ("Sign-in", "Failed Sign-in"). Texts are never stored. Refused changes write no row.
- **Automatic rows** "Automatic: <kind> added / changed / removed" for 45 kinds of data, with a Field / Before / After table; passwords, keys and tokens show "(changed, value not recorded)"; free text written for a restricted reader (announcement and e-mail texts, time-off and swap reasons, permission notes, desk settings text, time-off labels) is only "changed"; a **private** time-off request logs only the operation and its status. Over 200 changes in one save become one row "Automatic: many changes in one save".
- **A Draft commit is one row** ("Draft committed", description "Committed draft <id> (Shifts): N changes", counts per kind in the details). A draft that changed only unrecorded data says "No individual changes were recorded for this operation." Generating from a program, master program or home type, import and purge are one hand-written row each.
- **Viewer:** "Hide automatic change records" (the CSV honours it); the shift-history popover on the calendar shows only the readable rows; the REST audit endpoint is not filtered and returns the automatic rows too.
- **The switch:** `FF_AUDIT_CHANGE_CAPTURE` (global row only, ON by default). OFF stops the automatic rows within about 30 seconds, no restart; a Draft commit then still writes its summary row without a count. Emergency hard-off: `Audit:ChangeCapture:Enabled=false` in `appsettings` (read again every 30 seconds).
- **How it fails:** an automatic row is written in a second transaction after the business change, so an audit failure or a crash between the two loses the audit row, never the business change; every path fails open; there is no flag query inside a save.
- **Not recorded automatically:** mass updates and deletes that run as one database command (about 150 places), raw SQL, detached updates, start-up seeders, migrations, background jobs (including the daily home-rotation job) and the anonymous sign-in. Deleting the actor's own desk loses that row; REST requests made with an API key carry no key id.
- **Size:** about 1 KB per recorded change (plan estimate; for a busy molecule about 5,000 tracked changes a day, about 150 MB a month). Housekeeping ships in DryRun (section 2), so audit rows are kept until it runs in Apply.
- Open items of this part: L6, L7, L10, L11, L12, L15 to L19, L23, L25, L26 and L27.

## 9. Calendar tabs (nine gaps)

What to try: the Tabs admin page (`/Admin/Organization/Tabs`) and the tab strip on Shifts.

- **Area-wide shifts** of the molecule's own area can be ticked on a tab; **always-on rows** (Home, After, Offline, and shifts without a job type on a job-type calendar) are shown ticked and disabled ("Always shown on every tab") and no longer count in the coverage warning.
- **Move earlier / Move later** (Hebrew: הזזה למקום הקודם / הזזה למקום הבא), **Hide / Show** with a "Hidden" badge; people whose last tab was hidden see "All"; notes written on a hidden tab stay, read-only. Every move, hide and show is in the Audit Log.
- **Delete message** counts calendar notes: "N calendar note(s) written on this tab stay, read-only, on the All view."
- **People on two desks** show on both desks' tabs (By User). **Same-named types** are told apart ("name — desk" or "name — Area"). Hebrew wording of the off-tab warning and the admin hints is fixed ("משתמש זה אינו מהדסקים של לשונית זו.", "הכל").
- **Two bugs found in the lane-4 browser run and fixed** (`cd6db52`): Hebrew Move earlier / later returned an error (the Hebrew minus sign), and a hidden tab's text was not muted in the dark theme.
- Open items of this part: L9, L20, L21, L22, L23 and L29.

## 10. Home types

What to try: `/Admin/HomeTypes` (Home Types), then a Shifts By User row, Chores, Overview and Team.

- **Sub-label and chip:** the grey home-type sub-label under the person's name and the qualification chip (none: no chip, one: its text, several: the first text and "+", tooltip with all) on the By User views of Shifts, Chores, Overview and Team; By Shift is unchanged.
- **HOME days follow the home type:** assigning, removing, moving a person or editing the rotation's rule or name replaces the HOME rows the rotation made for that person from today on. Manual HOME rows, vacation and After rows and days with a real shift or chore are never touched (conflicts are reported). Four months are generated ahead and a daily background job (`HomeRotationTopUpJob`) tops everybody up. Open Shifts calendars update without a reload.
- **Who manages them:** BR Director (קב"ר), Squad Leader (מפ"צ) and Platoon Leader (מ"מ) now hold "Manage Home Types" (existing permission 125), within their rank: the assign list offers only people at or below their role and a rotation that holds someone more senior is read-only for them ("Update the calendars now" stays allowed).
- **The page is rebuilt:** an explanation panel, one editor with a 60-day preview, the custom date-range generator in a collapsed "Advanced" section. "Overwrite all" no longer deletes days from an approved vacation or After request and asks for confirmation. The banner "The calendars are not up to date with this rotation yet." comes with "Update the calendars now" (it writes a home-type "generated" Audit Log row).
- **Edit Profile** now applies the rank rule (no editing a more senior person, no more senior role template than your own).
- Rows made before the update carry no mark of where they came from, so they count as manual and are never removed automatically.
- Open items of this part: L14, L20 and L28.

## 11. Deploy notes and behaviour changes (6.3.0)

- **Two migrations, both additive:** `AddUserOnDutyPool` (new table `UserOnDutyPools`; it was already part of the Justice work) and `AddHomeRotationProvenance` (columns `ShiftAssignments.GeneratedByHomeTypeId` and `Users.HomeGeneratedThrough`, both nullable, plus one index, no backfill). They run at start-up after a pre-migration copy of the database. Plan 11 (colours, audit, tabs) has no migration.
- **No new permission type** (count stays 138). At the first start the active people with role templates 2 (BR Director), 3 (Squad Leader) and 5 (Platoon Leader) receive the existing "Manage Home Types" permission (start-up repair list `{2,3,5,7}`).
- **Gap 5 widens tab rosters** for multi-desk people; a person whose home desk was switched keeps the old desk as a live membership and also shows on the old desk's tab (L20).
- **Hidden-tab rollback:** before reverting the tab-editor change run `UPDATE ShiftTabs SET IsActive=1` on the database, or hidden tabs stay hidden with no way to show them.
- **Audit capture switch** `FF_AUDIT_CHANGE_CAPTURE` and its hard-off: section 8. Switch it OFF before considering a revert of the audit batches.
- **Hand-written audit rows** go under the desk of the item; exceptions: distribution list (the desk the editor views), failed ADFS sign-in of an unknown account (lowest desk) and the Draft-commit summary (the committer's desk, L6). ADFS unknown-account rows are limited to 10 per caller address per 15 minutes; a callback while ADFS is switched off writes no row.
- **Program and duty-rotation pages:** a refused program update or delete now says so; the program and master-program pages check the desk themselves; duty-rotation add, remove and reorder on another desk's rotation are refused ("not found").
- **With no visible tab** (all hidden) the tab coverage warning is silent.
- **Reload browser tabs** that were open during the update.
- **Removed:** `justice.css` (replaced by `justice-panel.css` and `justice-tabs.css`), the old Justice service members and view models, the Chores page's chore-category filter and about 120 unused Justice texts. The `JusticeTargets` table and its permission stay, dormant.
- **Release steps** (controller, last session): version bump, `scripts/Update-FinalProductPublish.ps1 -Version <x> -SkipTests -SkipGit -Confirm:$false`, then the push `git push origin notes-excel:excel-notes`. `FinalProductPublish/` is generated and is never edited by hand. Version 6.3.0, 2026-12-18.

## 12. Known limitations and open items

"Who decides" says whether the owner must rule, a later task exists, or it is accepted. Source: the merge ledger (`docs/notes-excel/07_PLAYTEST_FIXES/14_MERGE_LEDGER_PLAN11.md`, section 7 and 9, items 24 to 33) and `15_JUSTICE_FINAL_MERGE_NOTES.md`.

| # | Item | Where it shows | Who decides / status |
|---|---|---|---|
| L1 | **High priority, pre-existing security gap, not fixed.** `GrantService.MatchesAnyGrant`'s own-molecule fallback ignores the area (about `GrantService.cs:323-326`); `ShiftTypeEditPolicy` (about :39-40) passes only the area id for an Area-scope type. A holder of a molecule-scoped "edit shift types" permission (role templates 2, 3, 5) can edit, rename, re-time, colour, delete or hide the Area-scope shift types of ANY area | the Blueprints handlers (about `Blueprints.cshtml.cs:484, 548, 594, 646, 809, 897`) and the legacy Table page. The same area-only call pattern is at `AreaPalette/Index.cshtml.cs:40` and `Admin/Settings/Index.cshtml.cs:104` (not verified exploitable) | **Owner decides.** Reviewer's narrow fix: in `ShiftTypeEditPolicy`'s Area branch also require a CanOwn grant that really reaches the type's area, plus 4 tests. `GrantService` itself is not to be changed without a separate audited batch (D40) |
| L2 | **Month, Week, Day (and Table) cannot be opened while both `FF_EXCEL_CALENDARS` and `FF_EXCEL_CALENDAR_SHIFTS` are ON:** they redirect to `/Calendar/Shifts` (`Program.cs` about 2250-2275). The colours painted on Month, Week and Day (and the Day Manage icon) are therefore dormant in the owner's configuration | any Month, Week or Day link while both flags are ON | **Owner decides** whether that configuration is intended. A human who wants to see those views turns `FF_EXCEL_CALENDAR_SHIFTS` OFF (the e2e script does) |
| L3 | **The `/Calendar` landing page in the explicit dark theme (`data-theme="dark"`): the text of the calendar cards is nearly invisible** (shifts card title 1.0 : 1 and 1.7 : 1 on the two gradient stops, on-call 1.14 : 1 and 1.04 : 1). `site.css:6757` `:root[data-theme="dark"] a{color:var(--primary)}` beats `.calendar-card{color:#FFF}`; pre-existing (since `fcc3d00`) | `/Calendar` landing page, dark theme chosen with the theme button | Not fixed (outside plan 11). A one-rule fix exists (a dark-scoped `.calendar-card` colour override with higher specificity). **Owner decides** |
| L4 | **Other dark-mode contrast items, pre-existing:** `.calendar-card--shifts` white on #5B9BD5 about 2.96 : 1 and `.calendar-card--oncall` white on #E08A7D about 2.59 : 1 in the system dark scheme; dark `--chore` and `--chore-text` are both #F4D35E, so the chore badge has no contrast in dark mode | the landing page cards (system dark); the chore badge in dark mode | Reported, not fixed. **Owner decides** |
| L5 | **Overview and Team at 375 px, English only:** the page scrolls sideways (scroll width 507 px) because of the header (`.app-header-right`, the language toggle); Hebrew is 375 px | Overview (My Desk) and Team on a phone-width screen in English | Pre-existing observation, not fixed. **Owner decides** |
| L6 | **The `DraftCommitted` summary row is filed under the committer's desk only.** Another desk touched by a molecule-wide Shifts or area-wide On-Call draft sees no row for it (before B2 there were no rows at all) | the Audit Log of the other desk | **Owner decides** (left open on purpose) |
| L7 | **The entity filter is case-insensitive through `LOWER(EntityType)`,** so it cannot use the (CompanyId, EntityType, EntityId) index (50-row pages). A case-insensitive IN list would keep the index | the type filter of the Audit Log | Accepted; revisit if the log gets slow |
| L8 | **Table page "Add custom shift row" outside molecule mode fails at save** (`CK_ShiftType_Molecule_Scope`; pre-existing). The row is unstorable, so the plan's claim that such a type "cannot be coloured" never applies and the Help and notes must not make it | the legacy Table page | Pre-existing; **owner decides** whether to fix |
| L9 | **Hidden tabs are still accepted** by `QuickAddDayNote.cshtml.cs` (about :238) and still filtered by `GetShiftsData.cshtml.cs` (about :112-123, which also keeps a third copy of the always-on rule). The tab strip hides them; those two server calls ignore the hidden state | Quick Entry day notes and the Shifts data call on a hidden tab | Open follow-up outside C1's files; **owner decides** |
| L10 | **Private leave:** the hand-written `TimeOffRequestCreated` row (`Pages/My/Requests.cshtml.cs:338-341`) writes the dates and the person for a PRIVATE request, against the private-leave ruling. The automatic row adds no exposure (operation and status only) | the Audit Log, a private time-off request | **Owner decides** |
| L11 | **Shadow foreign keys with no CLR property:** `Announcement.CreatorId` and `SwapRequest.ReviewerId` (no fluent mapping) are a latent EF bug class; the automatic capture ignores them | the data model | Needs its own task; reported, not fixed |
| L12 | **Production SQLite busy wait is the 30 s Microsoft.Data.Sqlite default,** not 5 s. `PRAGMA busy_timeout` at `Program.cs:741` covers one start-up connection and the comment at `:726` about a connection-string key is wrong (not edited). The automatic audit save uses a 5 s command timeout when there is no caller transaction | `Program.cs` | Documentation fix only; **owner decides** whether to correct the comment |
| L13 | **`test_p0_01_appearance` (e2e) failed as seeded:** it needs `FF_CALENDAR_ANNOTATIONS` OFF (its legacy seeds answer 400 with it ON) and has no `legacy_switch` wrapper; with the flag flipped by hand it passes. Not a product bug | the e2e suite | Test gap, not edited; **controller or owner decides** |
| L14 | **Existing coloured custom types:** the data check of section 7. Frozen playtest snapshot: 0 rows. The owner's copy and production were not read | a snapshot of the real data | Owner runs the query once before the update |
| L15 | **B1 minor F1:** an ADFS failure of a known user, other than a deactivated one, is filed as "unknown account" (the ADFS error carries no user id) | the Audit Log, failed sign-ins | Open minor; **owner decides** |
| L16 | **B1 minor F2:** the HomeTypes assign row counts people with the same molecule filter as the service. It must be re-checked now that the hometype branch has its rank filter, or `AssignUsersAsync` should return the changed ids | the Audit Log row of "assign people to a home type" | Open minor; **controller re-checks** on the combined build |
| L17 | **B1 minor F5:** a person outside the desk is written "#id (deleted)"; `SaveUserOverrideAsync` accepts any user id (pre-existing) | the Audit Log, home-type overrides | Open minor, partly pre-existing; **owner decides** |
| L18 | **B1 minor F6:** two test gaps (the service Fail after the guard passes; a HomeTypes delete that returns false) | the test suite | Open minor |
| L19 | **B1 minor F8:** name lookups run outside the audit service's never-throw boundary | the audit helpers | Open minor |
| L20 | **A switched home desk keeps the old desk as a live membership** (`CompanyMembershipService.cs:95-117`), so such a person also shows on the old desk's tab after gap 5. Expected, but **not yet seen in a browser** (no person was switched in the lane-4 run) | Shifts By User on the old desk's tab | Owner playtest (row D8 of the checklist); **owner decides** whether it is acceptable |
| L21 | **With no visible tab the coverage warning is silent,** and a hidden tab does not count as covering (a behaviour change of C1, pinned by 2 tests) | the tab editor | Accepted by the controller; listed for the owner |
| L22 | **People on an area-wide shift of another molecule are not listed in By User** on that molecule's tabs (known limit of gap 1, unchanged) | Shifts By User on a tab | Known limit |
| L23 | **Gap 6 unchanged:** a person who manages tabs can always manage the tabs of their own molecule (owner decision OD-4); pinned by a guard test | the tab editor | Owner confirmed (keep) |
| L24 | **Justice open items** (`15_JUSTICE_FINAL_MERGE_NOTES.md`): the owner walkthrough was waived (the whole-branch reviews and the golden e2e replace it); `test_qa02_gaps_l2` step L2-08 is load-sensitive; time to first byte was not measured; 11 server minors and 6 client minors are open; follow-ups: the feedback dialog never returns focus app-wide, the eligibility error is silent, `Users.cshtml` uses String.replace (about lines 1807, 1923, 2144), the on-call-pool dialog loses the choices on retry, `CsvSafe` has no leading-space guard, the fifth seeded desk `test-company` is not hidden, two unused keys (`Justice_Subtitle`, `Justice_LockBadge_Title`); `test_evt02fx_chip_layout` fails identically before Justice; lane start-up takes 75 to 270 s | Justice pages and the e2e suite | Not blocking per the Justice controller; **owner decides** the follow-ups |
| L25 | **Automatic capture row-loss modes:** two transactions per implicit save (an audit failure or a crash between them loses the audit row, never the business change); deleting the actor's own desk loses that row; REST requests made with an API key carry no key id | the Audit Log | By design (ledger item 11); listed so nobody is surprised |
| L26 | **The audit table only grows until Housekeeping runs in Apply** (it ships in DryRun); size estimate about 1 KB per recorded change | the database size | **Owner decides** when to switch Housekeeping to Apply |
| L27 | **Decided, not a defect:** approving a vacation (`ProcessApprovalSideEffectsAsync`, no bulk scope) or entering manual time off writes one "Automatic: ShiftAssignment removed" row per assignment of the person in that range that is freed, rotation HOME rows included. These are real deletions that no hand-written row lists, so the automatic rows are what an auditor wants. Browser-verified on lanes 5 (two approvals, one manual time off: exactly one row per freed assignment with the same ids, one named time-off row, no automatic "added" row from the HOME materialiser, a person with no assignments in range got none) | the Audit Log after a vacation approval (row A20 of the checklist) | Recorded; nothing to do |
| L28 | **Home-type deferred minors** (its merge handoff): M1 an After or vacation HOME_AM row is not restored after a stamped row is removed; M2 conflicts are not shown on assign or override; M3 a rename-only Edit re-syncs and re-adds days a person deleted by hand; M5 the live update of Chores, Overview and Team depends on `FF_CALENDAR_ANNOTATIONS`; M6 the qualification chip wraps instead of shrinking at very narrow widths (fine at 224 px and 375 px); M9 a stale class-level comment in `HomeTypeService`, no CancellationToken, and assigning to a nonexistent home type still says "Users assigned"; pre-existing M8: `ProfileService.UpdateProfileAsync` applies `dto.Role` with no rank check, so the Edit Profile guard does not cover the hidden Role field. Rows made before the update are unmarked and count as manual | the home-type pages, the calendars | Deferred; none blocks the merge; **owner decides** |
| L29 | **Not verified in a browser** (ledger items 26, 29, 31): the switched-home-desk side effect (L20), a saved theme cookie combined with a system colour scheme, a mobile viewport for the tabs, the Draft-mode staged chip, hover-only colours, a pixel comparison of the old and new build, real printer or PDF output | see the checklist | Owner playtest or later task |
| L30 | **Not done by this session:** the owner's 15-step checklist (`16_OWNER_ACCEPTANCE_CHECKLIST.md`) and the decisions of L1, L2, L6 and the other owner items; the push does not release anything (no tag, nothing into `dev` or `release`) | the release | Owner |
| L31 | **Home-type HOME weeks put people on every tab of their molecule** (existing rule `ShiftCalendarQueries.IsOnEveryTab` / `IsOnTabRoster`: HOME is an always-on shift type, so a HOME row counts as a cross-over row). In a week that has a HOME row, a person assigned to a home type is listed on every tab of the molecule, including desks they do not belong to; in a week without HOME rows they stay on their own desks' tabs. The home type's 4-month generation makes this visible. Seen in a browser (lane 4, `test_p11e`); rule not changed | Shifts, By User and By Shift, a tab other than the person's desk, in a week with HOME rows | **Owner decides** |
| L32 | **Contrast tokens that are app-wide and not changed:** white text on the primary blue `#5B9BD5` is 2.96 : 1 in the dark theme (`.btn--primary` such as home types Generate, "Update the calendars now", the Save of the override editor and of the on-call pool dialog, the Users page "Export CSV"; also L4); the shared `.alert--warning` (`--warning` on `--warning-soft`) is 2.14 : 1 in the light theme (the home-types banner now uses the page text colour instead). Found by the verifiers; the fix is a token change that touches every page | many pages | **Owner decides** |
| L33 | **375 px phone emulation in English:** the shell header (`.app-header-right`) makes every page 507 px wide (same as L5), and a fixed overlay then centres on the wider layout viewport: the override editor's Save is off-screen there (Hebrew and a 375 px desktop window are fine). Pre-existing, not in the editor | a phone-sized English window | **Owner decides** (fix in the shell header) |
| L34 | **Two `ShiftAssigned` audit rows per assignment through the By-Shift quick path** (`Table.cshtml.cs` and `ShiftAssignmentService` both log); the same code path exists before this release | the Audit Log after a quick assign | Open minor |
| L35 | **This machine's C: drive is 95 % full** (about 5 % free): the application's own "Disk space is low" banner (below 10 % free) shows during testing here and makes banner-sensitive e2e tests flaky (`test_rc1_recheck`, `test_leg03_legacy_person_notes`). Not a product defect; free disk space before trusting a lane run | the host | Owner |

### 12a. Fixed after 6.3.0 (branch `ne/post-release-fixes`, NOT in the released 6.3.0 package)

The owner's answers to section 12 (L26 agreed: Housekeeping stays on DryRun for a week, check the database size, then switch to Apply; no code). Each fix has its own commit and a test that fails on the old code.

| Item | Fix | Check |
|---|---|---|
| L1 | `ShiftTypeEditPolicy`: an Area-scope shift type now also needs an "edit shift types" grant that really reaches its area (an Area grant on that area, or a Project grant on its project). `GrantService` is unchanged (the root fix stays a separate audited batch). A molecule-scoped holder is refused every area type and still edits their own molecule's types | 13 new tests |
| L3 | Dark `/Calendar` cards use the dark ink (`#0F172A`) at rest, hover, press and focus, in the explicit dark theme and in the system dark scheme (`!important`, because `components.css` turns an anchor's hover text primary in every theme). Lowest dark contrast measured in the browser: 5.25 : 1. The light theme (white on the pastel gradient, navy hover) is unchanged: that is L4 | 9 tests, lane 4 |
| L8 | The Table page shows "Add custom shift row" only in molecule mode, and the handler answers 400 without a molecule | 1 test (the page itself is unreachable while L2's redirect is on) |
| L9 | A hidden tab is an unknown tab for `QuickAddDayNote` (403) and `GetShiftsData` (the data of All) | 2 tests |
| L10 | A private time-off request's `TimeOffRequestCreated` row says "Requested private time off for {person}": no dates, no type | 1 test |
| L12 | The `Program.cs` comment now says what the code does (the 5 s `busy_timeout` covers one start-up connection; every other connection waits 30 s) | comment only |
| L31 | `ShiftCalendarQueries.PullsOntoTab`: HOME, OFFLINE and shared rows still show on every tab but no longer pull a person onto one. Used by the Shifts page roster and `CalendarAnchorValidator` (still one query). People of the tab's desks and members are unchanged; an outsider who works a type of the tab is on it and keeps their HOME chip. Reversible by returning `false` from `PullsOntoTab`'s negation | 3 pinned tests updated, 12 new, `test_p11e` updated, lane 4 |
| L34 | The Table page no longer writes its own `ShiftAssigned` row; `ShiftAssignmentService` writes the one | 1 test |
| FinalProductPublish script | `Remove-DirectoryContents` really empties the folder (`-LiteralPath` with `*` matched nothing). The next regeneration drops `wwwroot/css/justice.css`, `docs/pages-inventory.json`, `TEST_RESULTS_2026-01-06.json`, `test-results-2026-01-04.json`, `UI_UX_AUDIT_REPORT.json`, `UPGRADE_TO_v2.9.0.txt` and `logs/.gitkeep`; checked on a scratch folder, not by a full regeneration | scratch run |

Still open, not counted as easy: L5/L33 (the shell header has a fixed height, so wrapping its controls at 375 px overlaps the page: tried and reverted; needs a decision on which header controls collapse on a phone), L4/L32 (token batch), L11, L24, the L28 minors, M8 (explained, not fixed) and the `GrantService` root fix.

Verified on the fix branch: full serialized xUnit 11434/11434 (11395 + 39 new), Node 1647/1647; lane 4 browser runs `test_post_release_fixes`, `test_p11c_tab_gaps` (c2=1), `test_p11d_hometype_combined` and `test_p11e_tabs_hometype_combined` PASS.

### 12b. Fixed after 6.3.1 (branch `ne/post-release-fixes-2`, NOT in the 6.3.1 package)

The owner chose to ship Housekeeping as Apply (replacing the one-week DryRun of L26) after an independent review of the delete rules found no path that deletes a note's current text or anything the app needs (current text lives in the note row; only the older revisions beyond the newest 20 and older than 90 days are archived and then deleted, after a verified zip).

| Item | Change | Check |
|---|---|---|
| L26 | `Housekeeping:Mode` ships as `Apply` in `appsettings.json`; the in-app help (English and Hebrew), RUNBOOK F.2 and the two tests that pinned DryRun say so. A site that carries its own `appsettings` over an upgrade keeps its own mode. The first archive run is local day 1 to 7 of a month (first: 2027-01-01); read notifications older than 90 days go from the first night | 224 Housekeeping tests, all pass |
| Revision rules | New tests: a deleted cell note keeps its text and newest revisions; a version gap is ranked by row count; a duplicate version keeps more rows, never fewer; `RevisionsKept` below 1 or unreadable falls back to 20 | 7 tests |
| F2 | `AssignUsersAsync` returns the ids it assigned; the "assign people to a home type" audit row names exactly those people | 3 tests |
| M3 | Editing a home type re-syncs the calendar rows only when its rule changed; a rename keeps a day a person deleted by hand, leaves `UpdatedAt` alone (no regenerate banner) and still tells the open calendars | 3 tests |
| M8 | Edit Profile no longer passes the posted legacy Role to the profile service (a role change goes through the role template, which the rank guard checks) | 1 test |

What users lose after Apply, by design: note versions older than 90 days beyond the newest 20 of a note (no longer in the history panel; recoverable by hand from the archive zip), audit rows older than the previous month (gone from the audit pages, API, personal-data export), and read notifications older than 90 days (a repeated "notify" on an unchanged note then notifies again).

## 13. How it was verified

All figures are from the merge ledger and the Justice and home-type hand-offs; nothing here was re-run for these notes.

- **Plan 11 stage suites** (serialized, `xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1`): stages 1 and 2 on `b32f4d1`: xUnit 11018 passed / 0 failed, Node 1618 / 0. Stage 3 on `f2bcd2a`: 11214 passed, 1 failed, 11215 total (a real EventId collision, fixed in `2a00853`; the failed test and its neighbours re-ran green, 77/77 and 56/56), Node 1618 / 0.
- **Justice alone** (`notes-excel` `1bc2948`): xUnit 10154, Node 1597, golden e2e on lane 3 passed, regression 21 of 22 (the failing `test_evt02fx_chip_layout` fails identically before Justice), migration check on a copy of the owner database passed.
- **Home types alone** (`feat/hometype-sync`, tip `3b12b11` code): xUnit 10305 / 10305, Node 1568, an independent review (4 Important issues fixed), browser-verified in Hebrew and English, light and dark, 375 px.
- **Browser runs on lanes:** colours (lane 2, build `b32f4d1`): `test_p11a_shift_colours` passed with 0 problems, 113 coverage keys each measured at least once, lowest text contrast 4.58 : 1. Tabs (lane 4, build `cd6db52`): `test_p11c_tab_gaps` passed with 0 problems, including a real tab-delete click-through.
- **Combined tree** (`ne/combined`): the full serialized suite on the first combined tip `030bff2`: 11383 passed, 4 failed, 11387 total (4 test-fixture failures of the home-type audit tests, fixed). On the final code tip `87acc21`: **xUnit 11395 / 11395 passed, Node 1647 / 1647**, build 0 errors. Resource files: English and Hebrew both 6482 keys, no duplicates.
- **Browser runs on the merged build** (each lane on its own copy of the frozen snapshot, builds `9147a49` to `cc4ed46`): colours PASS (113 coverage keys, lowest contrast 4.58 : 1); tab gaps PASS (9 sections) and the new combined tabs and home types script PASS; audit PASS (all sections of `test_p11b_audit`, the announcements and home-type checks of `test_p11f`), whose viewer check found the audit action badges at 2.96 : 1 light / 1.74 : 1 dark (fixed); home types (`test_p11d`, 12 sections) found an invisible and then off-screen override editor, a chip weekday at 4.16 : 1 and a banner at 2.14 : 1 (all fixed, re-verified with real clicks at 1600, 1280 and 375 px; the one remaining failure is 375 px phone emulation in English, caused by the existing header overflow, L33). Justice (lane 3, golden database): `test_justice_redesign` PASS (0 problems, 14 contrast probes over 1744 elements, 400 golden cells), the four protected tests 4/4, the 22-test regression set 19 as before plus `test_evt02fx_chip_layout` failing as it did before Justice; two tests that passed for Justice failed here only because this machine's C: drive is 95 % full (the app's own "Disk space is low" banner intercepts taps) and pass with only that banner excluded; the new combined script found only the existing dark-theme contrast of `.btn-primary` (L32).
- **Not verified by anyone:** ADFS sign-in audit rows, the appsettings hard-off of the capture, import and purge audit, the shift-history popover, OS-level dark mode (only `data-theme`), print on a real printer, Chores/Overview/Team live updates, the qualification chip through the real profile form, the switched-home-desk side effect (L20).
