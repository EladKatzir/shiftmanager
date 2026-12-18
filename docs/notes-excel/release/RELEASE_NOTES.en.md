# ShiftManager — Release notes: Notes & Excel (English)

Status: DRAFT written by QA-03a on 2026-12-14. The release owner fills in the package version and date before it is published.
Hebrew version: `RELEASE_NOTES.he.md` (needs native-speaker review). In the Hebrew text "Company" is rendered as "דסק" (desk).

- Release package / version: **6.2.1** (FinalProductPublish regenerated with `scripts/Update-FinalProductPublish.ps1 -Version 6.2.1`). Playtest fixes: see `RELEASE_NOTES_PLAYTEST.en.md`.
- Release date: 2026-12-15 (branch `excel-notes`; not yet merged into `dev`/`release`)
- Audience: **every user, every desk, at once.** There is no pilot desk and no per-calendar switch (owner decision 2026-10-15).
- Also in this file: **section 9 is the 6.3.0 release** (Justice redesign, custom shift colours, Audit Log coverage and automatic before/after capture, calendar tabs, home types), built after 6.2.1 on the combined branch `ne/combined`. It is independent of the Notes & Excel feature and of its switch.
- Release package / version for this section: **6.3.0** (FinalProductPublish regenerated with `scripts/Update-FinalProductPublish.ps1 -Version 6.3.0`); release date 2026-12-18 (branch `excel-notes`; not merged into `dev` or `release`; no tag). Final test counts on tip `87acc21` (the code of the release): xUnit 11395 / 11395, Node 1647 / 1647.

---

## 1. In one minute

- Every calendar cell can now carry a **Free Text** (one editable line of text per cell, like a spreadsheet cell) and **Cell Notes** (any number of short notes with author and history).
- Calendars have **three interaction modes** — **Regular** (the default), **Quick Entry** and **Free Text** — remembered per person and per calendar.
- In **Draft Mode** your notes are staged with the draft and published when you commit; if somebody changed the same cell in the meantime a dialog asks which text to keep.
- **Creating a new day note, person text note or Overview note the old way is replaced** by the new Free Text / Cell Notes. Existing old notes stay, labelled "Legacy".
- Several security and correctness fixes ship at the same time and apply even if the Owner later switches the feature off (section 6).
- **Please reload any browser tab that was open during the update** (section 3).

## 2. What changes for everyone

### 2.1 Free Text and Cell Notes — who may write what

| | Free Text (one text per cell) | Cell Notes (many notes per cell) |
|---|---|---|
| **Shared cells** — date headers, shift slots, duty slots | Authorized assigners only (see below) | **Everyone who may add notes and can see the cell** |
| **A person's day** (Shifts By Person, Chores, Overview, Team rows) | That person, or an assigner of that calendar | **Everyone who may add notes and can see the cell**, including colleagues' days |
| **Overview** | Holders of the "write Overview notes" permission for that desk (also on the date header) | Everyone who may add notes and can see the cell |
| **Trainees** | Read-only for shift and duty cells | May add Cell Notes |
| **Team** | Read-only projection of the Overview text of a desk | Read-only |

"Assigner" means the person who is allowed to assign on that calendar: for Shifts the shift-assign permission that covers that shift type; for Chores the chore-assign permission (area-wide for Assigners); for On-Call the on-call editors **of that area** (not every employee of the company).

**This is a change in who can write.** Until now every employee could write a day note on any date and a text note on any colleague's cell. From this release:

- a text on a shared cell or on somebody else's day is a **Free Text only for assigners** (or for the person themselves on their own day);
- everyone else uses **Cell Notes** on those cells — "Add day note" in Quick Entry opens the header's **Add note** for people who are not assigners;
- moderators — administrators and, per calendar, the holders of its assign/manage permission (Shifts: assign shifts; Chores: assign chores; On-Call: manage on-call for that area; Overview: assign shifts, assign chores or manage on-call on that desk) — may **delete** other people's notes, never edit them;
- the history of a Free Text or a note can be read by everyone who can read the cell; the **text of a deleted note** is shown only to its author and to moderators;
- **restoring an older version of a note** (History, Restore) is checked against the version the history panel showed: if the note was changed or deleted in the meantime (another tab, another person) the restore is refused, the panel reloads, and you restore again from the current history. Nothing is overwritten silently.

Limits: a Free Text holds up to **1,000 characters**, a Cell Note up to **2,000**. Text is trimmed; control characters are stripped. A paste that is longer than the limit is cut at the limit without a warning.

### 2.2 Tab levels on Shifts

A Shifts calendar that has tabs has **two levels** of text:

- the **calendar level ("All")** — edited on the All tab and shown, read-only, on every tab;
- the **tab level** — edited on that tab and shown, read-only, on All.

The editor header always says which level you are changing ("Whole calendar" or "This tab: …"). A tab's text is kept, and shown read-only on All, if that tab is later removed. A shared shift row that appears on several calendars (for example the same morning shift on two job types) has a separate text per calendar and per tab, labelled "this calendar".

### 2.3 Modes — Regular is the default

| Mode | What a click or Enter does |
|---|---|
| **Regular** (default) | Works as the calendar always did: a click selects a cell and Enter (or **+**) opens the cell's sheet. On **Overview**, Enter or a double-click opens the Free Text editor; on **Chores**, a click on a cell you may write opens it. |
| **Quick Entry** | The existing Quick Entry bar. Available where it was available before, on a mouse-driven device. |
| **Free Text** | Every cell you may write opens the Free Text editor straight away. Offered only if you can write at least one cell. |

- The mode is stored **on the server per person and per calendar**, so it follows you from one computer to another.
- **One-time effect:** the old "Quick Entry stays on" setting was kept in each browser. With this release everyone starts in **Regular**; switch Quick Entry on again once.
- On a phone or tablet touch screen the effective mode is Regular (Quick Entry is not offered there); your stored choice is not overwritten.
- The **Modes guide** (the help button next to the mode selector) now opens in the language of the interface only, with that language's own wording; the dialog no longer shows English and Hebrew tabs while the feature is on. The old Quick Entry help, with its two language tabs, is unchanged while the feature is off.
- Keys in the editor: **Enter** saves and moves down the column; **Tab** saves and moves to the next cell in reading direction (to the left in Hebrew), **Shift+Tab** back; **Alt+Enter** inserts a new line; **Escape** discards unsaved changes only; **F2** opens the editor on the focused cell, **Shift+F2** opens Add note. On a phone the editor is a full-screen sheet with Save and Cancel.
- Autosave: clicking outside saves. If a save fails or someone else saved first, the editor stays open with your text and a conflict/retry panel; unsaved text is also recovered after an accidental reload.

### 2.4 Draft Mode: staged notes and the commit dialog

- In an active Draft (Shifts, Chores, On-Call) Free Text and Cell Note changes are **staged with the draft**: only you see them, marked "draft"; they are published when you commit and thrown away when you discard the draft. Overview has no Draft Mode, so its notes are always live.
- **Commit now has an extra step.** If another person changed a cell you staged a note for, the commit shows a dialog with the live text and your draft text and asks, per cell, **Keep live** or **Use draft**. Nothing is overwritten silently, and if something changes again between the preview and your answer you are asked again (the commit answers "409 / clashes").
- If the Owner has switched the feature off while you hold staged notes, the commit still succeeds for the schedule and tells you how many draft note edits were not published.

### 2.5 Old notes: creation is replaced, existing notes stay

With the feature on:

- **New** day notes ("A"), person text notes ("B", Quick Entry text) and Overview notes ("C") **can no longer be created the old way**. A browser tab that still has the old screen shows the message that the screen must be reloaded (the server answers `LEGACY_WRITE_DISABLED`). New text goes into Free Text or Cell Notes.
- **Existing** old notes are not converted or deleted. They show a "Legacy" label and open a details view; day notes keep their old delete rule, person text notes keep today's delete rule, and an existing Overview note is edited or deleted in its details view by the people who could before. The details never claim an author for an Overview note that several people may have overwritten.
- Assignment chips (shift, chore, duty) open a **read-only details popover** with title, type, date, times, assignee, trainee and the assignment's own note (by mouse, by touch through the bottom sheet, or by keyboard: the chips of the focused cell become tab stops, Enter or Space opens the details); context badges on By Person say *which* assignment they stand for.

### 2.6 Live updates

- Changes to notes appear for other viewers within moments, by refreshing the single cell instead of the whole grid.
- Chores, On-Call and Overview now refresh **in place** after another person's change (no full page reload). An open editor or a half-typed Quick Entry is protected and the refresh waits until you are done.
- **Team has no live updates** — it refreshes when you return to the tab or reload.
- Optional **Notify relevant people**: in the notes panel you can notify the people affected by a cell (the person, those assigned to the shift or duty) after a preview of who will be told. It is silent by default. The notification and e-mail contain **no note text** — only the calendar, date, cell, sender and a link that checks permissions again — and are limited to **20 per sender per hour**.

### 2.7 Personal-data export

The personal-data export of a user gains a section with the Overview day Free Text and Cell Notes **about** that user (current text only, no history, no deleted notes). The section appears only when such notes exist and it appears **even if the feature is later switched off**, so a rollback never hides stored personal data.

## 3. After the update: reload your tabs

A browser tab that was open **during** the update keeps running the old screen. Please press **Ctrl+F5** (or close and reopen the tab):

- the old "Add day note" / Quick Entry text / Overview note screens answer that new notes can no longer be created there;
- a tab left open across the update may show a "new version" prompt — accept it to reload; unsaved text typed in the editor is kept as a draft.

Calendar styles and scripts used by the new feature are versioned, so a normal reload picks them up without clearing the cache.

## 4. For administrators and integrators

### 4.1 API keys (always on)

- A key is **shown once, to the person who requested it** ("Reveal" on *My API keys*), never to the approving administrator and no longer on the Owner page. If the requester closes the page before copying it, an administrator regenerates the key and the requester reveals the new one.
- Existing keys **keep working with the same secret** (no rotation). Only their stored plain text is erased.
- REST writes are **credited to the requester**, not to the approving administrator.
- A key whose owner is **deactivated** is refused (HTTP 401) until the owner is reactivated. Keys of deactivated owners found before go-live are listed by the release owner and named to the desk (`ApiKey inventory`, RUNBOOK step 3); at the time of writing: ______________ (release owner fills in).
- Keys without a request record keep working with their creator as owner; an administrator can reissue them later.
- Old **backups and the app's automatic pre-migration copies still contain the old plain-text key text**. Delete old backups according to your site policy (RUNBOOK, backup retention).

### 4.2 Scope changes in existing write paths (always on)

- **On-duty writes** (On-Call calendar, Quick Entry, Draft Mode, the public on-duty page, REST, duty rotation) are authorized by the **target person's desk**. A caller can only add, remove or stage duties for people they may manage. **REST integrations may now receive 403** for people outside their key owner's scope. AdminAccess alone now allows duty writes.
- **Shift assignments** (live calendar, the + sheet, Draft commit, /Assignments/Manage, Justice "make it real") are authorized by the **shift type's own scope** (its molecule; area-wide types: their area). A molecule-1 administrator can no longer assign into a molecule-2 shift (403). New shift instances are stamped on a desk inside the type's scope. **Existing mis-stamped instances are not repaired.**
- **Calendar data endpoints answer only for what the page offers** (always on). Direct calls to the calendar data endpoints (Shifts, Chores, On-Call, the Overview data) answer for exactly the molecules and areas the calendar page itself offers the caller, inside the caller's Project; a Director, Area-admin or Owner role, or a "view molecule" grant, opens nothing by itself, and a legacy concrete-area scope answers only the caller's own area (Owner: its Project). The Overview data endpoint answers only for the **active desk**. **Integrations or scripts that read another desk's data directly may now receive 403.** The Chores page of a member who switched to a desk in another molecule now refreshes and receives live updates for that desk (R93 follow-up).
- Project-scoped grants and unscoped AdminAccess in the **existing** write paths still pass scope checks across a Project (accepted limitation; the new annotation features are Project-bounded regardless).

### 4.3 The switch and rollback

- One switch, **`FF_CALENDAR_ANNOTATIONS`** (Owner → Feature Flags), global (company and user overrides are ignored). The release seeds it **ON**, so every desk gets the feature on the first start — but only on a database that does not have the row yet; a database that already has the row keeps its stored value.
- Switching **off** returns the old behaviour for everyone at once in the process that saves it, and within about five minutes in any other worker process. Stored notes are **hidden, not deleted**; staged draft notes are dropped at commit with a report; an open editor keeps its text with a "notes are switched off — copy your text" message; creating the old notes works again. The always-on fixes in section 6 stay.
- Redeploying the previous package is a last resort and re-opens the always-on security fixes.

## 5. Visible changes to existing screens (always on)

- Rows that carry an old Overview note are taller (about +33 px on screen, +15.5 px in print) and the note text is visible behind the chips.
- Colors: tab, row, group, duty, chore and shift-category colors that are not a strict `#RRGGBB` no longer render (the default shows instead); administrators can only store `#RRGGBB` or the default. A colored, collapsed row is now hidden on first render.
- Some English texts changed: "Select…" is now "Select"; the dialog close button reads "Close dialog" (Hebrew: "סגור חלון"); a missing-selection message on Team was reworded. About 15 interface strings that Hebrew users used to see in English are now translated.
- Confirmation and message dialogs now always appear **above** any open dialog and restore the page scroll lock.
- Shifts: the search box and group filter **no longer open a collapsed group** (the group header shows the match count); while a search text is active every row is searched, not only the first 50 loaded; the header count of a long group now shows the total. The same filter rule now applies on Chores and On-Call. After an edit the grid refreshes in place and keeps your scrolled rows, focus and scroll position.

## 6. Fixes in this release that stay on even if the feature is switched off

| Fix | What changes for users |
|---|---|
| P0-01 | An on-duty note or a stored tab color can no longer inject styles into a page. |
| P0-02 | On-Call Quick Entry on a duty row offers and accepts **people only**; the `/` command palette no longer opens on On-Call. Message when a non-person is chosen: "On-call duty rows accept people only. Type a person's name." |
| P0-03 | In Quick Entry **Tab commits only an item you chose** (arrow keys or pointing at it with the mouse). Unmatched text plus Tab no longer writes a calendar-wide day note and no longer commits a fallback chore, time-off or person. Enter still commits the top match. |
| P0-04 | The Overview legacy note is always visible, editable and deleted safely (delete asks for confirmation; the box clears only after a successful delete). |
| P0-07 | On-duty write scope — section 4.2. |
| P0-08 | API keys — section 4.1. |
| P0-09 | Shift-assignment scope — section 4.2; includes the Draft Mode commit authorization. |
| P0-10 | The translation gaps in the JavaScript texts (Hebrew users saw English) are fixed. |
| P0-11 | Legacy realtime events and the Overview-note audit entries **no longer contain note text**. |
| UD-01 | Avatar upload accepts only JPEG and PNG (closes a decoder loop on crafted images). |
| UD-02 | Revealing lazily loaded rows no longer un-hides rows of a collapsed group. |
| UD-03 / UD-06 / C21 | Archives: the manifest carries real row counts, the app can re-import its own archives, import no longer fails where a molecule has the same shift-type key under two job types. |
| C22 | A purge can take its pre-purge backup while the app is running. |
| C19-1 | A desk purge deletes only that desk's own archived shift assignments; a shift that still carries another desk's assignments is kept and reported as "kept" (purges in multi-desk molecules therefore free less space). |
| C30 | The first login after an application start no longer answers "Invalid email format." for a valid address when the server is busy (e-mail check timeout 100 ms → 2 s, logged, warmed at start). |
| C17 | Chores and On-Call search/filter follow the Shifts rule (section 5). |
| R93 | **Chores now follow the active desk** of the switcher: a member who switched to a desk in another molecule sees that desk's chores (before, the page used the login desk). |
| Bottom sheet | Re-opening the bottom sheet within a fraction of a second after closing it no longer leaves it invisible. |
| C28 | A purge of Shifts and Swap requests no longer fails when a swap request points at a shift assignment being purged: those swap requests are deleted first, together with the assignment (before, the purge rolled back with a foreign-key error). |
| C32 | A By Person chip with a long assignment note keeps the shift name visible (the note shrinks first), also with the feature switched off. |
| C32 (HOME) | On a HOME chip the shift name stays readable next to its two icons: the time range gives way first (one line, cut with an ellipsis), with the feature switched on or off. |
| C34 / C35 / C41 | The calendar data endpoints answer only for what the page offers (section 4.2); the Overview data endpoint answers only for the active desk; a member switched to a desk in another molecule gets the Chores refresh and live updates of that desk. |
| C37 | Other open calendars now refresh after a chore is added or deleted in Quick Entry, and after the other writes that used to send no live event (roster changes, tab changes, program generation, archive import, purge). |
| Pop-up messages | The pop-up messages (toasts), the section-error panels and the error boundary work in the installed (minified) build: before, a pop-up shown without an explicit duration failed with "CONFIG is not defined" instead of appearing, and the two other helpers had the same defect. |
| Overview note editor | Closing the old note editor gives back the page's earlier scroll state instead of unlocking a page that another dialog still holds; with the feature on, a saved note reloads the page through the unsaved-text guard. |

Archive file names now use **UTC** instead of local time. Archive creation and download work on Windows/IIS for the first time; failed attempts before this fix may have left complete `archive_csv_*` / `archive_import_*` zip files (containing archived personal data) in the `Archives` folder under the content root — the release owner checks and cleans that folder on site.

## 7. Known limitations and deferred items

| Ref | Limitation | Plan |
|---|---|---|
| C26 | **On-Call page is about 10 ms slower** (+33…50 % time to first byte vs the old build). Not caused by the notes switch; cause not isolated (candidate: the new per-person on-duty scope checks). | Accepted by the owner; no optimisation task before release. |
| C24 | **Owner → Backup → Restore** copies the live database file unsafely. **Do not restore while users are active.** (The Backup *create* action is safe.) | Separate task after release. |
| C19 (2)–(6) | Archives: re-importing into the same desk fails shift assignments and swaps; time-off type/label and chore notes are not round-tripped; swap `toUserId` is imported by raw id; chores/on-duty of deleted users are not exported. | Archive-fidelity task after release. |
| C29 | The note marker is 20×20 px on touch screens; in the month view at phone width (412 px) it misses the 24×24 px target size of WCAG 2.5.8 (week view is fixed). | Documented exception; decision C29 open. |
| C38 | Team shows legacy Overview ("C") notes of another desk under the Team picker rule, not bounded by the Project rule that new notes obey. | Accepted under DEF-PRJ unless the owner decides otherwise. |
| C39 | On a 412 px phone the page header is about 96 px too wide, so every page scrolls sideways. (The full-screen editor itself is sized to the visible screen.) | Header fix after the owner's play-test. |
| — | **Team has no live updates.** | By design for this release. |
| — | "Notify relevant people": names in notifications, e-mail and the preview lose invisible Unicode format characters (ZWJ in emoji sequences, ZWNJ, soft hyphen, LRM/RLM). Multi-desk members are checked against their home desk and can be under-notified. The 20-per-hour limit and the duplicate guard assume **one** worker process. | Documented. |
| — | The application **must run as one IIS worker process** (no web garden): the "Notify" duplicate guard and its 20-per-hour limit are kept in the memory of the process, so two workers would each count on their own and two simultaneous sends of the same note could notify a person twice; the flag cache is per process too. | Release owner confirms on site (GO_NO_GO G-33). |
| R158 | **Owner purge and archive do not include Free Text, Cell Notes and their histories.** A purge removes shifts and assignments but leaves the notes and Free Texts of those dates in place (hidden while the feature is off); an archive zip does not contain them and an import does not restore them. The personal-data export does include them (section 2.7). | Accepted for this release (owner decision R158); recorded as DEF-ANNLIFE in `docs/notes-excel/04_GAP_AND_RISK_REGISTER.md`. Extend purge and archive after release if the owner wants it. |
| — | Deleting a Cell Note is **unversioned**: a moderator can delete a note after an edit they never saw. It is a soft delete and stays in the history. | Accepted. |
| — | The build stamp that triggers the "new version" prompt is the assembly's module id: a deploy that changes **only** JavaScript or CSS does not change it, so open tabs are not prompted. | Reload tabs after such a deploy. |
| — | Some layout refinements use CSS `:has()` (Chrome/Edge 105+, Firefox 121+); older browsers show the earlier, slightly overlapping layout. | Decision C33 (which browsers do the desks use). |

## 8. Operational notes (release owner)

- **First start takes about a minute** because three migrations run in order: `ApiKeyOwnerHashOnly` (rebuilds the API-key table, erases stored plain text — irreversible by design), `ApiKeyVacuum` (compacts the database and checkpoints the log so no key text remains in freed pages) and `AddCalendarAnnotations` (new tables only). Measured start time on the rehearsal: ______________ s (QA-03b). The IIS in-process module waits 120 s by default; if the rehearsal start was longer than 90 s raise `startupTimeLimit` in the site configuration (decision recorded in GO_NO_GO). The VACUUM needs about one database size of free temporary disk space.
- **Stop the application pool for the upgrade** (do not rely on an overlapped recycle) and back up first (Owner → Backup, then copy the file off the server).
- Startup migrations now run under an OS lock file `<database>.migrate.lock`; a stale EF migration-lock row left by a killed start is cleared automatically.
- If a start is killed during `ApiKeyVacuum`, the next start re-runs only that migration.
- **Each site must set its own `ApiKeyHmacSecret`** in its production configuration (`appsettings.Production.json`; the application refuses to start without it outside Development). It hashes the API keys and also signs the one-time preview tokens of "Notify relevant people" and the busy-override tokens, so a value copied from another site would make that site's tokens valid here. Use a new random value per site and do not change it after API keys were issued (their stored hashes depend on it). The shipped template has no value on purpose.
- The full go-live runbook, on-site staging checklist, first-week monitoring plan and rollback paths are in `RUNBOOK.md`.

## 9. What is new in 6.3.0 (after 6.2.1)

Status: built on the combined tree (branch `ne/combined`: the Justice redesign, plan 11 and the home-type work, merged); not pushed and not merged into `dev` or `release`. The package version and the date are set by the release owner (6.3.0 is the suggested number). What was decided and why: `docs/notes-excel/07_PLAYTEST_FIXES/10_PLAN_JUSTICE_REDESIGN.md`, `11_PLAN_COLOURS_AUDIT_TAB_GAPS.md` and `docs/superpowers/plans/2026-12-17-hometype-qualification-chips.md`. What to click through: `16_OWNER_ACCEPTANCE_CHECKLIST.md`. What is still open: `RELEASE_NOTES_PLAYTEST.en.md`, section 12. Nothing in this section is covered by the `FF_CALENDAR_ANNOTATIONS` switch, with one remark in 9.6.

### 9.1 In one minute

- **Justice is rebuilt:** one design with three tabs (Shifts, Chores, On-call), exact figures, in the calendar drawer and on the Analytics page. The on-call pool is a new column on the Users page.
- **Custom shift types can have a colour.** Pick it in Shift Blueprints (live preview; the text turns black or white automatically). It is painted in every calendar view, prints as a coloured edge and has a colour key.
- **The Audit Log covers much more.** Eight more areas write named rows, ADFS sign-ins are recorded, and every saved change to 45 kinds of important data is also recorded automatically (who, what, before and after). A Draft commit is one summary row. The viewer shows before and after as a table and can hide the automatic rows. One switch turns the automatic part off.
- **Calendar tabs:** nine gaps are closed. Area-wide shifts can be put on a tab, tabs can be moved earlier or later and hidden, people who belong to two desks show on both desks' tabs, and more.
- **Home types:** the home type is the grey sub-label under a person's name on the By User views, qualifications show as a chip next to the name, the person's HOME days follow the home type automatically (four months ahead, topped up every day), and Squad Leaders (מפ"צ) and the roles above manage home types.
- **Two database migrations and no new permission type;** the role templates BR Director (קב"ר), Squad Leader (מפ"צ) and Platoon Leader (מ"מ) gain "Manage Home Types". **Please reload any browser tab that was open during the update.**

### 9.2 Justice redesign

- **The numbers changed.** People are now compared with the **average of the people who could do the work**; groups (desks, molecules, job types) are compared with their **fair share**. Every row shows **exact figures**: the total as "9 = 6 + 3" (9 in total, 6 done and 3 planned), the average or fair share, the difference and its percentage. A ▲ / ▼ tag appears only when at least 4 people are compared and the gap is at least a quarter of the average and at least 2 shifts (1 hour of chores, 2 days of on-call). Figures differ from the old page on purpose; that is not an error.
- **Three tabs: Shifts, Chores, On-call**, on the Justice page (Insights ▸ Analytics) and in the calendar drawer (the Justice button on Shifts, Chores and On-Call). Both draw the same tables. Periods are Week, Two weeks, Month and Custom. People who are not counted (switched off for a duty, or not doing chores) are listed apart and are in no average.
- **Comparing two periods is still there** ("Compare with"), now with presets (previous period, the same dates a month earlier, custom dates) and **both numbers** (then, now and the change). Both periods count today's eligible people.
- **"By size / Equal share" is still there** and now means eligible headcount: By size makes a group's fair share follow its number of eligible people (a desk with 7 eligible people next to a desk with 20 should carry 7 of the 27 parts of the work); Equal share expects every group to carry the same total. The old targets and slot counts are **no longer used**.
- **New:** Shifts **by desk** (People | Desks); the **on-call pool** on the Users page (People ▸ People, column "On-call pool"): who is counted for each duty type, filled in automatically when a duty is assigned and editable by hand.
- **Fixed:** the drawer's dates now match the calendar's period; test desks no longer appear in the figures.
- **Keyboard and dialogs:** the drawer keeps your keyboard focus when you move around inside it and after "Make it real"; a closed drawer cannot be tabbed into; dialogs opened from the drawer appear above it; error messages are full sentences in the interface language; custom compare dates also work on the full page.
- **Help:** three new answers in English and Hebrew (the calendar drawer, the Justice page, the on-call pool).

### 9.3 Custom shift colours

- **Give a custom shift type a colour.** In Shift Blueprints a new shift type has "No color" ticked; untick it and pick a colour. Later, whoever may edit that shift type can click "Edit color" on its row to change or remove the colour. Only custom shift types can be coloured. The built-in shifts (morning, afternoon, night, home, offline, Tech) do not change; the Area palette still colours only them.
- **Live preview.** Next to the colour picker the shift is shown with its real name in a Light box and a Dark box, in the text colour the calendar will use, with the contrast figure. A note warns when the colour is very close to the page background in light or dark mode; it never blocks saving. "No color" keeps today's look.
- **Always readable.** The text on the colour is black or white, chosen automatically. For every possible colour it reaches at least 4.58 : 1 contrast (the accessibility rule asks for 4.5), in light and in dark mode.
- **Painted everywhere.** A coloured shift is painted solid: its name cell on the Shifts calendar (By Shift), every person box of that shift (By Shift and By User), its items on Overview (My Desk) and Team, and its items on Month, Week and Day. HOME chips, commitment chips and uncoloured shifts look as before; the trainee half of a box keeps its own colour.
- **Past days and other people.** Past days, the dimmed days of Month and Week, people who are busy elsewhere and other people's items show a paler version of the colour with normal text, instead of greying the text, so they stay readable.
- **Print.** A coloured shift prints as black text on white with a thick coloured edge (on the right in Hebrew), so it reads even when the printer skips background colours.
- **Colour key.** A key that lists the coloured shifts appears on the Shifts toolbar, on Overview (My Desk) and on Team, when there are any.
- **Area palette fixes.** The Area palette now also works in dark mode, and its colours now reach the edge of Month, Week and Day items in English too (before, in English, none did). The small badges whose text used a palette colour keep a readable text colour in dark mode.
- Each change of a colour is recorded in the Audit Log ("Shift type color changed", with the old and the new colour). The colour is stored in the shift type's existing `RowColor` column: no migration.
- Help has a new answer, "How do I give a custom shift its own color?", in English and Hebrew.

### 9.4 Audit Log: coverage and automatic before / after

- **Named rows for eight more areas.** The Audit Log now has one named row for every change in shift programs, master programs, home (HOME) rotation types, duty rotations, vacation approval rules, distribution lists, announcements and e-mail templates. A row names the item and, for an edit, says which settings changed (never the old or new values). A change to the people of a home type or a duty rotation names the person. Generating shifts from a program or a home type writes one row with the number of shifts and the date range, not one row per shift.
- **ADFS sign-ins are in the log.** A successful sign-in is recorded as "Sign-in" and a failed one as "Failed Sign-in". When the person is known (a deactivated account) the row names them; any other failure (no token, a token the ADFS service refused, an identity with no account here, an error) is one row for an unknown account with the caller's network address.
- **A change that was refused or did not happen writes no row.** The only rows for something that did not succeed are the failed sign-ins.
- **Automatic before / after rows.** Every saved change to 45 kinds of important data is also recorded automatically: who, what, and the value before and after. They cover shift assignments, instances and types, chores, on-duty, time off and swaps, permissions and role templates, the key fields of people, desks, molecules and areas, calendar tabs, feature flags and settings, and the eight areas above. A row reads "Automatic: <kind> added / changed / removed" and its details are a Field / Before / After table. Timestamps and row versions do not count as changes. A save that changes nothing recorded writes no row. A single save with more than 200 changes is summarised in one row, "Automatic: many changes in one save".
- **What is never stored:** passwords, keys and tokens ("(changed, value not recorded)" is shown instead); the text of announcements and e-mail template messages, time-off and swap reasons, permission notes and desk settings text (only "changed"); for a **private** time-off request only the operation and its status. An ADFS row never holds a token, an e-mail address or a claim.
- **A Draft commit is one summary row.** "Draft committed" with the description "Committed draft 12 (Shifts): 37 changes" and a list of counts per kind; the commit does not also write one automatic row per change. When the draft changed only data that is not recorded (for example only calendar notes) the details say "No individual changes were recorded for this operation." Generating shifts from a program, master program or home type, importing data and purging data are likewise one hand-written row, not a flood of automatic rows.
- **The viewer** (Audit Log and the Owner's audit search): the details are a readable table, readable in dark mode; a "Hide automatic change records" box hides the automatic rows (the CSV honours it); a note says that bulk operations appear as one summary row and that mass updates and deletes are not recorded change by change; the type filter shows the new names in English and Hebrew; the shift-history popover on the calendar shows only the readable rows, not the automatic ones. The REST audit endpoint and the personal-data export are not changed (the REST endpoint is not filtered, so it returns the automatic rows too, with their details; the CSV has no details column).
- **One switch.** Owner ▸ Feature Flags ▸ `FF_AUDIT_CHANGE_CAPTURE` (the global row only; company and user rows are ignored). It is ON after the update (on a database that already has the row, the stored value is kept). OFF means only the hand-written rows are written; the change takes effect within about 30 seconds and needs no restart. With it off, a Draft commit still writes its summary row, without a count.
- **Size.** About 1 KB per recorded change (an estimate in the plan). Old months are zipped by Housekeeping, which still ships in DryRun (see the 6.2.1 playtest notes, section 2), so until it runs in Apply the audit table only grows.
- **Not recorded automatically:** mass updates and deletes that the app runs as a single database command (about 150 places), raw SQL, and changes made with no signed-in person (start-up seeders, migrations, background jobs, including the daily home-rotation job, and the anonymous sign-in).

### 9.5 Calendar tabs

- **Area-wide shifts can be put on a tab.** The area-wide shift types of the molecule's own area can be ticked in the tab editor, also when they were created in another molecule. A different area's shift type is still refused.
- **Always-on rows are shown disabled.** Home, After and Offline shifts, and (on a job-type calendar) shifts that have no job type, are on every tab anyway; the editor shows them as ticked, disabled boxes with the note "Always shown on every tab", and the coverage warning no longer counts them as "in no tab".
- **Move and hide.** "Move earlier" / "Move later" buttons change the order of the tabs (their arrows point the other way in Hebrew). "Hide" takes a tab off the strip without deleting it and "Show" brings it back; a hidden tab is greyed in the editor with a "Hidden" badge. People whose last tab was hidden see "All" until it is shown again, and the notes written on it stay on it, read-only. Every move, hide and show is in the Audit Log.
- **The delete message counts notes.** Besides the day notes it now says how many calendar notes written on the tab stay, read-only, on the All view.
- **People on two desks show on both desks' tabs** in By User (until now only on their home desk's tab); a cell note on that person's row on the second desk's tab is accepted.
- **Known limit, unchanged:** people who are on an area-wide shift of another molecule are not listed in By User on that molecule's tabs.
- **Same-named shifts are told apart** in the tab editor: a desk's own shift type reads "name — desk", an area-wide one of another molecule "name — Area".
- **Hebrew wording:** the warning for a person who is not from the tab's desks reads "משתמש זה אינו מהדסקים של לשונית זו." and the two admin hints say "הכל", like the tab itself.
- **Unchanged on purpose:** a person who manages tabs can always manage the tabs of their own molecule.
- Help: the two answers that said tabs cannot be reordered and that area-wide shifts of another molecule cannot be put on a tab are replaced.

### 9.6 Home types

- **Sub-label.** A person's home type is the grey sub-label under their name on every By User view (Shifts list and by category, Chores, Overview, Team). By Shift views are unchanged. It shows only for an existing, active home type, and with an English interface it shows the English name only.
- **Qualification chip.** A person's qualifications (the Certifications of their profile) show as a chip next to the name: none, no chip; one, that text; several, the first text and "+"; the tooltip lists them all; long text is cut with an ellipsis.
- **HOME days follow the home type.** When a person is assigned to a home type, removed from it, moved to another one, or the rotation's rule or name changes, the HOME rows that the rotation made for that person (from today onward) are replaced. HOME rows added by hand, rows that come from an approved vacation or After request, and days that already have a shift or a chore are never touched (the conflicts are reported). Days are generated four months ahead and a daily background job keeps every assigned person four months ahead. Open calendars update without a reload.
- **Who manages them.** Squad Leader (מפ"צ), BR Director (קב"ר) and Platoon Leader (מ"מ), besides the roles that already could (Molecule Admin, Area Admin, Owner), can create, edit, delete and assign home types in their molecule, always within their own rank: each can act on people at or below their own role, and a rotation that holds someone more senior cannot be changed, switched off, deleted or regenerated by them (holders of AdminAccess are exempt; "Update the calendars now" stays allowed).
- **The page `/Admin/HomeTypes` is rebuilt:** a "How home rotations work" panel, one editor with a 60-day preview, the generator for a custom date range moved to a collapsed "Advanced" section, localised messages. A rotation whose calendars are behind it shows "The calendars are not up to date with this rotation yet." and a button "Update the calendars now".
- "Overwrite all" in the Advanced generator no longer deletes days that come from an approved vacation or After request, and asks for confirmation first.
- Open calendars: the sync tells them to reload, and the sub-label and HOME cells change without a page reload (checked with two browser tabs on Shifts). The live update of Chores, Overview and Team depends on `FF_CALENDAR_ANNOTATIONS` (item L28, M5, in the playtest notes).
- Rows made before the update carry no mark of where they came from, so they count as manual and are never removed automatically.

### 9.7 Behaviour changes to call out

- **Gap 5 widens tab rosters for multi-desk people.** A person who belongs to two desks now also shows on the second desk's tab. A person whose home desk was switched keeps the old desk as a live membership, so they will also show on the old desk's tab. This side effect has not yet been seen in a browser.
- **Hidden-tab rollback.** If the tab-editor change is ever reverted after someone hid a tab, the tab stays hidden with no way to show it. Before such a revert run `UPDATE ShiftTabs SET IsActive=1` on the database.
- **Two migrations** run at the first start (section 9.8): `AddUserOnDutyPool` and `AddHomeRotationProvenance`.
- **The automatic-capture switch.** `FF_AUDIT_CHANGE_CAPTURE` (global row only) and, for an emergency when the database itself is the problem, the hard-off `Audit:ChangeCapture:Enabled=false` in `appsettings` (read again every 30 seconds). Off: no new automatic rows within about 30 seconds, hand-written rows continue, existing rows are kept, a Draft commit's summary row has no count. On again: capture resumes within about 30 seconds.
- **Role templates:** at the first start the active people with the role templates BR Director (קב"ר), Squad Leader (מפ"צ) and Platoon Leader (מ"מ) receive the existing "Manage Home Types" permission (the start-up repair adds it); the grant count stays 138.
- **Edit profile obeys the rank rule.** On the Edit profile page you can no longer edit a person who is more senior than you, or give a more senior role template than your own (the same rule as the Users page).
- **Programs and duty rotations:** a program update or delete that the service refuses now says so instead of reporting success; the program and master-program pages also check the desk themselves; adding or removing a person, or reordering the queue, of a duty rotation that belongs to another desk is refused ("not found") before anything changes.
- **Tab editor:** with no visible tab (all hidden) the coverage warning is silent; a hidden tab does not count as covering.
- **Which desk an audit row goes under.** A hand-written row goes under the desk of the item it is about. Exceptions: a distribution-list row goes under the desk the editor is viewing; a failed ADFS sign-in of an unknown account goes under the lowest desk (as the password sign-in already does); the Draft-commit summary row goes under the desk of the person who committed.

### 9.8 For administrators

- **Database: two additive migrations.** `AddUserOnDutyPool` (new table `UserOnDutyPools`) and `AddHomeRotationProvenance` (columns `ShiftAssignments.GeneratedByHomeTypeId` and `Users.HomeGeneratedThrough`, plus one index; both columns nullable, no backfill). They run at start-up; the app takes a pre-migration copy first, as for every migration. Plan 11 itself (colours, audit, tabs) has no migration and no new permission type.
- **Permissions.** No new permission type. `ViewJusticeTable` still guards the Justice pages; the on-call pool column rides the Users page's existing edit authorization; "Manage Home Types" is added to the role templates BR Director (קב"ר), Squad Leader (מפ"צ) and Platoon Leader (מ"מ) (molecule scope).
- **Dormant:** the `JusticeTargets` table and the "edit Justice targets" permission stay in place; nothing reads the targets any more and no data is deleted.
- **Removed (no behaviour for users):** the old stylesheet `justice.css`, the old Justice service members and view models, the Chores page's chore-category filter, and about 120 unused Justice texts from both language files.
- **ADFS rows are rate-limited:** the callback is open to anybody, so unknown-account rows are limited to 10 per caller address per 15 minutes. Further failures from that address still show the failure page and are logged elsewhere as before, but add no Audit Log row until the window passes. A sign-in that works is never held back. A callback while ADFS sign-in is switched off writes no row.
- **Storage:** see 9.4 (Size).
- **Reload browser tabs** that were open during the update (scripts and styles of the drawer, the calendars and Blueprints changed).
- **Rollback.** The batches are separate merge commits. Colours: revert the merge; the colours stay in `RowColor`. Automatic capture: switch `FF_AUDIT_CHANGE_CAPTURE` off first (about 30 seconds, no restart) before considering a revert. Tabs: run `UPDATE ShiftTabs SET IsActive=1` first (section 9.7). Justice: the last batch (removal of the old code, which also adds the new Help answers) can be reverted alone; after a revert the new table stays harmlessly. Home types: revert the merge; the migration `AddHomeRotationProvenance` only adds two nullable columns and an index, which the old code ignores (they may stay); HOME rows generated meanwhile stay on the calendars and then behave like rows made by hand, and the daily top-up job stops. This is reasoned from the migration, not rehearsed.

### 9.9 Known limitations

The full list, with where each shows and who decides, is `RELEASE_NOTES_PLAYTEST.en.md`, section 12. The ones every user may meet:

- **Month, Week and Day** cannot be reached while both `FF_EXCEL_CALENDARS` and `FF_EXCEL_CALENDAR_SHIFTS` are ON (they open Shifts instead), so the colours painted there are not visible in that configuration.
- On the `/Calendar` landing page in the explicit dark theme the text of the calendar cards is nearly invisible (a pre-existing rule); in the system dark theme two cards have low contrast.
- On Overview and Team at 375 px in English the page scrolls sideways because of the header (Hebrew is fine).
- The automatic log does not see mass updates and deletes; their hand-written summary rows remain the record.
- A Draft commit's summary row is filed under the desk of the person who committed, so another desk touched by the same draft sees no row for it.
- A hidden tab still accepts a day note and still filters the Shifts data: the strip hides it, but those two server calls ignore the hidden state.
- Old Justice desk figures change, by design: a Shifts desk is measured by its share of the molecule's real work (before: against the slots of the shifts created on that desk); chore and on-call groups are compared with each other (before: against a fixed quota). A shortfall that affects everybody equally is therefore no longer visible; the dormant targets table could bring a quota back if wanted. A comparison of two periods of different length is not scaled; the page says so next to the comparison.
- A pre-existing authorization gap (not part of this release, not fixed): a holder of a molecule-scoped "edit shift types" permission can edit area-wide shift types of any area. See the playtest notes, item L1.
- Hand-written time-off rows still contain dates and the person for a **private** request.
- The approval-rule edit by its id works across desks (the service is deliberately cross-desk); the row is filed under the rule's own desk.
- Only a deactivated account is named in a failed ADFS row: the ADFS error carries no user id.

### 9.10 Existing coloured custom shift types: data check

No screen could set a colour on a custom shift type before this release, so none should carry one, but older data could. A custom type that already holds a colour starts to be painted solid. Before the update, on the owner's snapshot, run this read-only query:

`SELECT Id, Key, RowColor FROM ShiftTypes WHERE Key LIKE 'CUSTOM_%' AND RowColor IS NOT NULL`

The result on the frozen playtest snapshot is below; run the same query on the production database before the update. Nothing is changed automatically.

RESULT: on the frozen playtest snapshot (`app_20261017.db`) the query returns 0 rows (the snapshot holds 2 custom shift types, none with a colour). The owner's own playtest copy and the production database were not read by this session: run the query there.

### 9.11 Internal (no effect for users)

- Test project only: a bounded-parallel test framework and a schema-template copy fix parallel test runs (always pass an explicit `xUnit.MaxParallelThreads`).
