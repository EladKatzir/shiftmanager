# ShiftManager 6.2.1 — Playtest fixes (English)

Companion to `RELEASE_NOTES.en.md` (Notes & Excel). This file lists what changed after the owner's playtest (findings O1–O9) on branch `notes-excel` / `excel-notes`, 2026-12-15.
Decisions taken on the owner's behalf are in `docs/notes-excel/07_PLAYTEST_FIXES/06_CONTROLLER_DECISIONS.md` (D1–D26).
Hebrew version: not written yet (the Hebrew UI texts themselves are in the resx files; "Company" is "דסק").

- Version: **6.2.1** (was 6.1.0; 6.2.1 = 6.2.0 + updated Help pages and the desk-label `&` fix)
- 6.2.1: Help (`/My/Help`, Calendar, Admin guides) now covers calendar notes (Free Text, notes, modes, keys, tab levels, Draft, Legacy notes), tabs (create a tab, choose its shift types), Hide from my calendar, Edit name, digest/Quiet, sidebar rules, housekeeping and backups, in English and Hebrew; outdated menu paths fixed. Full suite 9638/9638. No new migration.
- Database: **3 new migrations**, all additive (new tables / columns only): `AddSidebarHideRules`, `AuditLogSubjectUser`, `AddDeskHiddenShiftTypes`. They run automatically at start-up; a pre-migration copy of the database is taken first.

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
- Not yet recorded (later): edits to programs, master programs, home types, duty rotation, approval rules, distribution lists, announcements, e-mail templates; Griffin/SSO sign-ins. Failed sign-ins for unknown accounts are filed under the lowest-numbered desk (fixed text + IP only).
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
- **Planned for later** (`docs/notes-excel/07_PLAYTEST_FIXES/07_PLANNED_LATER.md`): Justice table simplification (O8), colours for custom shift types like the Area palette, PT-26 (full before/after change capture in the audit log) and the remaining audit coverage listed above.
  - Update after 6.2.1: the Justice table simplification (O8) is built; see section 5 below.
- Program "overwrite" that skips another desk's shift says so only in the result data, not yet on screen.
- The daily digest could, rarely, be sent twice if the mail queue is delayed more than 15 minutes.
- Row orders saved during the playtest by the old partial save keep hidden rows without a fixed place.
- A swap approved through the REST API does not re-file the shift under the receiver's desk (REST contract unchanged).
- Draft Mode is dropped when changing weeks (a draft belongs to its week).

## 5. After 6.2.1: Justice redesign (O8, built on `notes-excel`, not pushed)

The "planned later" Justice work from the owner's playtest (O8) is built. The full user and administrator description is section 9 of `RELEASE_NOTES.en.md`; the short version:

- **The numbers changed:** people are compared with the average of the people who could do the work; groups with their fair share; every row shows exact figures ("9 = 6 + 3").
- **Still there:** comparing two periods ("Compare with": previous period, the same dates a month earlier, custom dates; now with both numbers) and "By size / Equal share" (now by eligible headcount; the old targets and slot counts are no longer used).
- **New:** Shifts by desk; the on-call pool on the Users page (People ▸ People).
- **Fixed:** the drawer's dates match the calendar; test desks no longer appear.
- **Database:** one new table, `UserOnDutyPools` (migration `AddUserOnDutyPool`), additive. Migrations since 6.2.0 (and 6.2.1): 1; 8 since 6.1.0.
- **Help:** three new answers, English and Hebrew.
