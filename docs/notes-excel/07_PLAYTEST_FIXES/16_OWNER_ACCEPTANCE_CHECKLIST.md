# Owner acceptance checklist: ShiftManager 6.3.0

What this is: the click-through the owner does on the combined build before the release. It starts from plan 11 section 6.6 (the 15 steps for colours, audit and tabs), is corrected for how the audit log really behaves after batch B3, and adds the Justice, home-type and tab checks of the other two branches. English only.

What it is not: a test report. Nothing below has been run by the person who wrote it. The facts the controller had to supply (accounts, test person, the build) are filled in below.

## 0. Before you start

| Item | Value |
|---|---|
| Build under test | branch `ne/combined` (the 6.3.0 build). Tip when this file was written: `030bff2` (the docs branch `ne/release-docs` is cut from it). Final sha to test: the tip of `origin/excel-notes` after the push (`git rev-parse origin/excel-notes`); its code is `87acc21` plus the generated `FinalProductPublish/` |
| Where | a spare lane **2 to 5**, never lane 1 (`:5199`, the owner's own playtest copy) and never `:5000`. Lane N listens on `127.0.0.1:(5200 - N)`: lane 2 = 5198, 3 = 5197, 4 = 5196, 5 = 5195. Lane to use: any of 2 to 5 that is free (this build was browser-verified on lanes 2, 3, 4 and 5, each on its own copy) |
| Data | the latest playtest snapshot, so the people, desks and shifts are the ones you know. The controller starts the lane (see `tests\e2e\notes-excel\README.md`, "Browser lanes"): `$snap = python tests\e2e\notes-excel\pt_kit.py latest` (or `snapshot` first for a fresh copy of lane 1, which is only read), then `tests\e2e\notes-excel\run_isolated.ps1 -Lane N -Build <sha> -SourceDb $snap`, then `$env:SM_LANE='N'; $env:SM_TEST_PWD=...; python tests\e2e\notes-excel\pt_kit.py set-logins` (default accounts `yuval@d360.dom` and `talia@d360.dom`). Stop with `stop_isolated.ps1 -Lane N -RemoveWorktrees` |
| Account for parts A to D | a user who may create and edit shift types, manage calendar tabs, read the Audit Log, manage home types and view Justice, and who sees more than one desk. Account: `moladmin.oren@test` (MolAdmin Oren, desk Tzafona) on the frozen test snapshot that the verifiers used; on the owner's playtest copy use an account with the same rights (the e2e README names `moladmin.oren@test` as a molecule admin that still exists there; if it does not, use the default accounts above) |
| Account for part C row C8 | a Squad Leader (מפ"צ) account: `lead.alhut.tzafona@test` on the frozen test snapshot (the account the verifiers used) |
| Test data for part D | one person with a home desk and a second desk. On the frozen test snapshot: `mil1@test` (user id 607; home desk Tzafona, a live membership of desk Hir; desk Camps is the third desk for the negative control). On the owner's copy pick any person who sits on two desks |
| Language | start in English. Rows marked (Hebrew) say when to switch. In the Hebrew interface a Company is a "desk" (דסק) |
| Month, Week and Day | these three views cannot be opened while both `FF_EXCEL_CALENDARS` and `FF_EXCEL_CALENDAR_SHIFTS` are ON: they redirect to Shifts. For rows A10 and A11 turn `FF_EXCEL_CALENDAR_SHIFTS` OFF at `/Owner/FeatureFlags`, and turn it back ON when you finish. Shifts, Overview and Team need no change |
| Numbers | the Justice figures here are the real playtest data, not the golden data of plan 10. Judge the shape (format, tags, wording), not the exact numbers |

Mark each row Pass, Fail or Not done, and write what you saw in the last column. Every Fail goes to the controller, who decides what blocks the release.

## Part A. Colours, audit and tabs (plan 11, section 6.6)

| # | Do this | You should see | Result |
|---|---|---|---|
| A1 | Shift Blueprints (`/Owner/Blueprints`), create a new shift type. Give it an English and a Hebrew name, untick "No color", pick bright yellow | the preview shows your shift's real name on yellow with **black** text, in both the Light box and the Dark box, with a contrast figure of about 19.6 : 1 | |
| A2 | Pick dark navy, then a very light grey (almost white) | navy: **white** text. Light grey: a note that the colour is very close to the page background in light mode (it does not block saving) | |
| A3 | Pick a mid grey and create the shift type | the new row shows a grey swatch and an "Edit color" button | |
| A4 | Click "Edit color", choose purple, Save | the preview changed while you chose; the row's swatch is purple | |
| A5 | Open the Audit Log (Insights ▸ Audit Log, `/Admin/AuditLog`) | a row "Shift type color changed" for this shift type, with the old and the new colour | |
| A6 | Shifts calendar, By Shift view. Assign two people to the new shift today | the shift's name cell and both person boxes are solid purple with readable white text; a colour key ("Shift type colors") on the toolbar lists the shift | |
| A7 | Switch to the dark theme (the Light / Dark choice in the theme picker) | the same purple and the same readable text; the rest of the page is dark | |
| A8 | By User view (the plan calls it "By Person"); add a trainee to one of the two boxes | the person half of the box is purple, the trainee half looks as before | |
| A9 | Look at a past day that has this shift (assign one first if needed) | a paler purple with normal text, fully readable | |
| A10 | Overview (My Desk) and Team, then (with `FF_EXCEL_CALENDAR_SHIFTS` OFF, see section 0) Month, Week and Day, also in Hebrew. In Month look at a past day and at a day of the neighbouring month | the shift is purple everywhere; your own items are solid and other people's items are paler; on past and neighbouring-month days the purple item is still readable while the day number stays faded; Overview and Team show the colour key | |
| A11 | Print preview (Ctrl+P) on Shifts, and (with `FF_EXCEL_CALENDAR_SHIFTS` OFF) on Month | black text on white, with a thick purple edge on the side where reading starts (on the right in Hebrew); nothing faded | |
| A12 | Area palette (`/Admin/Organization/AreaPalette`): change the morning colour, then view Month in English, light and dark (with `FF_EXCEL_CALENDAR_SHIFTS` OFF) | morning items show the palette colour as their edge in both modes. Turn `FF_EXCEL_CALENDAR_SHIFTS` back ON when you finish rows A10 to A12 | |
| A13 | Edit a home type (`/Admin/HomeTypes`), a vacation approval rule and a distribution list. Open the Audit Log | one named row for each (it names the item and says which settings changed), plus rows that read "Automatic: ... changed" whose details are a **Field / Before / After** table, readable in the dark theme; an info line says that mass updates and deletes are not recorded change by change | |
| A14 | Tick "Hide automatic change records" at the top of the Audit Log | the "Automatic: ..." rows disappear and the named rows stay; the CSV export honours the box | |
| A15 | Shifts, Enter Draft Mode, make 3 changes (for example assign 3 people), Commit Draft. Open the Audit Log (with the box unticked) | **one** row "Draft committed" whose description reads "Committed draft <id> (Shifts): N changes", where N is the number of saved changes to recorded data (it can be more than 3, for example when slots are created); open its details: a list of counts per kind that adds up to N; **no** separate "Automatic: ..." row for the individual assignments of that commit | |
| A16 | Tabs admin (`/Admin/Organization/Tabs`): tick an area-wide shift on a tab, move a tab one place earlier, hide another tab, then open Shifts | the area-wide shift appears on that tab; the order changed; the hidden tab is gone from the strip and comes back when you press "Show" | |

### Part A extras (behaviour after batch B3 and the capture switch)

| # | Do this | You should see | Result |
|---|---|---|---|
| A17 | Shifts, Enter Draft Mode, change only calendar notes (no assignment), Commit Draft. Open that row's details | the row says "Draft committed" and the details say "No individual changes were recorded for this operation." (nothing recorded is counted) | |
| A18 | Owner ▸ Feature Flags (`/Owner/FeatureFlags`): switch `FF_AUDIT_CHANGE_CAPTURE` OFF (global row). Wait **about 30 seconds**. Edit a home type, then Commit a Draft with real changes | the home-type edit has its named row but **no** "Automatic: ..." row; the Draft row says "Draft committed" with a description that has **no** count and has no details | |
| A19 | Switch `FF_AUDIT_CHANGE_CAPTURE` ON again. Wait about 30 seconds. Edit a home type | the "Automatic: ..." rows are back | |
| A20 | Approve a vacation request of a person who has rotation HOME days (or enter manual time off on their row), then open the Audit Log | **Expected (decided, ledger item 34; browser-verified on lane 5):** one named time-off row, plus one "Automatic: ShiftAssignment removed" row per assignment of that person that was freed, the rotation HOME rows included (these are real deletions that no named row lists). A second row for the same assignment, or an "Automatic: ... added" row from the HOME materialiser, is a defect | |

## Part B. Justice (plan 10)

| # | Do this | You should see | Result |
|---|---|---|---|
| B1 | Shifts calendar, press **Justice** (the toolbar button) | a drawer opens with three tabs: **Shifts**, **Chores**, **On-call**; a period choice (Week, Two weeks, Month, Custom); rows show totals like "9 = 6 + 3" with the average or fair share and the difference; a ▲ / ▼ tag appears only on rows that pass the rule (at least 4 people compared, a gap of a quarter of the average, at least 2 shifts) | |
| B2 | Press Justice on the **Chores** calendar and on **On-Call** | the drawer opens on each; the three tabs work | |
| B3 | Keyboard only (no mouse): open the drawer, press Tab repeatedly, use the tabs and the period choice, and (where offered) "Make it real" | focus stays inside the drawer (also after switching tabs or pressing "Make it real"); it never drops to the page behind | |
| B4 | Close the drawer, then press Tab repeatedly | focus cannot enter the closed drawer | |
| B5 | In the drawer open "Make it real" or an assign dialog, and the "Compare with" choice | any dialog opens **above** the drawer; error messages are full sentences in the interface language | |
| B6 | In the drawer press "Open full Justice view" | the Justice page (Insights ▸ Analytics) opens with the same three tabs; switch People / Desks and By size / Equal share; use "Compare with" with a custom pair of dates | |
| B7 | `/Admin/Users` (People ▸ People): find the column "On-call pool"; edit one person's pool and Save | a message "On-call pool updated for <name>"; a person switched off for a duty is listed apart ("Switched off") on the Justice On-call tab and is in no average | |
| B8 | (Hebrew) Switch to Hebrew and repeat B1 and B6 | the labels read משמרות / תורנויות / כוננויות, "השוואה עם", "היכן להתמקד", "הפוך למציאות"; the page reads right to left without clipped text | |

## Part C. Home types (hometype branch)

| # | Do this | You should see | Result |
|---|---|---|---|
| C1 | `/Admin/HomeTypes` (Home Types): read the "How home rotations work" panel; open the editor of a rotation | an explanation panel, one editor with a 60-day preview, and a collapsed "Advanced" section | |
| C2 | Assign a person (one with no HOME days yet) to a rotation | a message that names what the sync did; on Shifts (By User) the person's row now has HOME rows on the rotation's days for about **four months** ahead | |
| C3 | On that person's row look under the name | the grey sub-label with the home type's name (hover text "Home rotation: <name>"; in English the English name only); By Shift views show no sub-label | |
| C4 | Give a person one qualification in their profile (Certifications), then three | one: a chip with that text; several: the first text and "+", and the tooltip lists them all; none: no chip. Check Shifts (By User and by category), Chores, Overview and Team | |
| C5 | On another day add a HOME cell **by hand** for the same person, then edit the rotation's rule (for example a different cycle) and Save | the generated HOME days change to the new rule; the hand-added HOME cell stays; days with a real shift or chore are untouched; the success message reports any conflicts | |
| C6 | Open the Shifts calendar in a second browser tab, then in the first tab edit the rotation | the sub-label and HOME cells change in the second tab without a reload | |
| C7 | If the banner "The calendars are not up to date with this rotation yet." shows on a rotation, press "Update the calendars now" | a success message and the banner is gone; the Audit Log has a home-type "generated" row for it. If the banner never shows, mark Not done (it shows only when a sync could not run) | |
| C8 | Sign in as the Squad Leader account (section 0): open the assign list; open a rotation that holds a more senior person | the assign list does not offer people more senior than you; the rotation with a senior person has no Edit, Deactivate or Delete and no Override or Remove for that person (a note says why) | |
| C9 | In the Advanced section choose "Overwrite all" for a person with an approved vacation day | a confirmation first; the vacation day is not deleted | |
| C10 | (Hebrew) Switch to Hebrew and open `/Admin/HomeTypes` and a Shifts By User row | the page and the sub-label read right to left (hover text "סבב בית: ..."); the chip's tooltip or accessible label reads "הסמכות: ..."; the button reads "עדכון לוחות השנה עכשיו" when it shows | |

## Part D. Calendar tabs (plan 11, batch C2 and the Hebrew fix)

| # | Do this | You should see | Result |
|---|---|---|---|
| D1 | Take the person of section 0 (home desk 1, live membership of desk 2). Shifts, By User, open the tab that belongs to desk 2 | the person's row is on that tab and also on All | |
| D2 | Same person, a tab that belongs only to a third desk | the person is **not** on that tab (negative control) | |
| D3 | On the desk-2 tab, add a calendar note on that person's row (needs calendar notes to be available on this lane) | the note is accepted | |
| D4 | Tabs admin, **(Hebrew)**: switch to Hebrew and press "הזזה למקום הקודם" on the second tab, then "הזזה למקום הבא" | no error page; the order of the tabs changes each time (the arrows point the other way in Hebrew) | |
| D5 | Hide a tab, then press "Show" | while hidden it is greyed in the editor with the badge "Hidden" (in the dark theme its text is muted too) and is not in the strip; after "Show" it is back; each action is a row in the Audit Log | |
| D6 | Create a tab, write a calendar note on it, then delete the tab | the confirmation counts the note: "1 calendar note(s) written on this tab stay, read-only, on the All view."; after the delete the note is still on the All view, read-only | |
| D7 | In the tab editor look at the rows that are always on (Home, After, Offline) | they are ticked and disabled with the note "Always shown on every tab"; the coverage warning does not list them as "in no tab" | |
| D8 | Switch the old home desk of a person (if the controller prepared one) and open the old desk's tab | **Expected side effect, not yet seen in a browser:** the person also shows on the old desk's tab (a switched home desk keeps the old desk as a live membership). Write down what you see | |

## After the checklist

- Turn every flag you changed back (`FF_EXCEL_CALENDAR_SHIFTS` ON, `FF_AUDIT_CHANGE_CAPTURE` ON) and tell the controller, then have the lane stopped.
- Known limitations and open items (what you may meet that is not a new bug): `docs/notes-excel/release/RELEASE_NOTES_PLAYTEST.en.md`, section 12.
- Result of the existing-data query (coloured custom shift types): `docs/notes-excel/release/RELEASE_NOTES.en.md`, section 9.10, `RESULT:` 0 rows on the frozen playtest snapshot; run the query on your own copy.
