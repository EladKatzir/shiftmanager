# Playtest fixes — owner questions (from 04b §3), 2026-12-15

**Already answered by the owner (R172):** Q7 = A (fix N1 now), Q8 = A (refuse in-use delete, system types never deletable, hide instead), Q13 = A (calendar.css edit + width 112 px approved), Q22 = A (capture allow-list + redaction approved), Q23 = A (one summary row per Draft commit), Q1(b) = A (own flag `FF_AUDIT_CHANGE_CAPTURE`, ON by default).

**How to answer the rest:** reply with only the ones you want different, e.g. "Q4 B, Q20 B, Q19b: …". Everything you don't mention takes its **recommendation**. Q34 (release decisions) is asked again at the release-readiness step.

Format: question · options · **recommendation** · tasks it blocks or shapes. "Default applied" = the task is written with the recommendation and runs unless the owner answers otherwise at plan approval. The most urgent five are marked ★.

**Feature switches (non-annotation features)**

- **★ Q1 — Which switch for the three non-annotation features?** (a) Sidebar rules (PT-19/20/21): A always on (zero rules = byte-identical sidebar, pinned by `NavSidebarNoRulesPinTests`) · B behind `FF_CALENDAR_ANNOTATIONS` · C own flag. **Rec A.** (b) Audit change capture (PT-26): A own flag `FF_AUDIT_CHANGE_CAPTURE`, seeded ON (a kill switch if writes get slow) · B always on · C behind `FF_CALENDAR_ANNOTATIONS`. **Rec A.** (c) Storage housekeeping (PT-27/28/30): A config `Housekeeping:Mode` shipped `DryRun`, owner flips to `Apply` after reading the first report · B on (`Apply`) from the first night. **Rec A.** (d) Backups (PT-29): A active at once (today keeps only 2 nightly copies and never deletes manual ones) · B config off by default. **Rec A.** Blocks PT-26 (b); shapes PT-19/20/21/27/28/29/30.
- **Q2 — Command palette (PT-21):** A rebuild it from the visible navigation (removes stale entries and 403s; the palette then lists exactly the sidebar) · B keep the hard-coded list and only remove hidden items · C leave the palette alone (R167 says it must honour hiding, so C contradicts R167). **Rec A.** Blocks PT-21.
- **Q3 — Help → Navigation page:** should it list hidden items? A no filtering (it is a help map of the app) · B honour the rules. **Rec A** (default applied in PT-19).
- **Q4 — Rule matching for a person with several desks:** A match on the home desk/molecule (stable; the sidebar does not change when the desk switcher changes) · B match on the currently viewed desk. **Rec A** (default applied).

**Scheduling data / O4c class**

- **Q5 — Home "my shifts" for a multi-desk user:** A all of the person's own shifts, any desk · B only shifts of the viewed desk. **Rec A** (default applied in PT-13a).
- **Q6 — Stamping rule for a FILLED slot (N4, PT-18):** A slot fill and Draft commit stamp the assignment with the assignee's home desk (as the assign service already does), forward only, no repair of old rows · B leave as is (readers are fixed by PD-1 anyway). **Rec A** (one rule app-wide; touches one line of the Draft commit). Blocks PT-18.
- **★ Q7 — N1 (S1 data loss): desk delete / molecule move deletes OTHER desks' assignments through the cascade.** A fix now with the purge rule C19-1 (keep instances that carry another desk's assignment, re-stamp them to the R78 fallback desk; one shared implementation with purge) · B block desk delete/move while other desks' assignments exist · C defer (data loss stays possible). **Rec A, fix before the merge.** Blocks PT-16.
- **★ Q8 — N2 (S1 data loss): Blueprints delete of a shift type cascades every desk's instances and assignments; system types deletable.** A refuse delete when any assignment or program exists (all desks counted), system HOME/HOME_AM/HOME_PM/OFFLINE never deletable, "hide from my calendar" offered instead; empty instances may be deleted after a confirmation that counts all desks · B soft delete (a new `IsArchived` column; bigger change, every reader filters it) · C only fix the counts in the dialog. **Rec A, fix before the merge.** Blocks PT-06.
- **Q9 — N3 duplicate instances from weekly programs:** A program generation reuses the molecule's existing instance for (type, date) whatever desk stamped it; existing duplicates reported, not repaired · B defer. **Rec A.** Blocks PT-17.
- **Q10 — N5 busy rules (weekly cap, rest, week start) of the instance's creator desk:** A use the candidate's home desk · B defer (documented in release notes). **Rec A if desks really have different caps today; else B.** Blocks PT-35.
- **Q11 — N6 English names in REST v1 / ICS feed / schedule export / archive CSV:** A defer (contracts; list in release notes) · B add localized fields next to the existing ones. **Rec A.** No task.
- **Q12 — N7 authorization:** (1) ShiftGroupings / HomeTypes IDOR → A fix now (PT-36) · B defer. **Rec A** (S2 security bug, small). (2) DutyTypes global table editable by desk Leads; chore types/templates molecule-wide for a desk Lead → grant semantics: A defer to a grants review · B restrict now. **Rec A.** Blocks PT-36.
- **Q36 — Legacy `/Calendar/Table` lets an assign-grant holder rename and re-time a molecule-wide shift type for all desks:** A require the same edit right as Blueprints (PT-37) · B remove the metadata edit from that page · C leave. **Rec A.** Blocks PT-37.

**Calendars / keyboard / Justice**

- **★ Q13 — Weekly-total header (O2 third finding, PT-03) needs an edit in `calendar.css` (protected) and the default width 80 → 112 px in `CalendarColumnPlanner.cs:31`.** A approve both · B page-level override in each page's styles instead of `calendar.css` (duplicated in five pages) · C width only, keep the current colours. **Rec A.** Blocks PT-03.
- **Q14 — R165 details (PD-5):** confirm (a) Left/Right in an empty input = Tab/Shift+Tab incl. wrap to the next row, (b) Up/Down stop at the grid edge, (c) a saved note counts as "not empty" in Free Text (arrows edit its text), (d) a slash-command chip counts as typed. **Rec: confirm all** (default applied).
- **Q15 — Team calendar keyboard navigation (switch on, PT-10):** A add it now (same script as the other grids) · B defer. **Rec A.** Blocks PT-10.
- **Q16 — O6 "Just mine" in By Shift (PD-6):** confirm: shows rows where I am the assignee or the trainee; empty rows and groups hidden; totals of what is shown. **Rec confirm** (default applied).
- **Q17 — Justice (R166) details:** (a) "today" = server local date (PD-7) · (b) default period = the whole current month · (c) chores and day shifts split done/planned like shifts · (d) Expected capacity is attributed to the desk that created the instance while Actual is by the person's desk — A defer (d) to the O8 brainstorm · B fix now. **Rec (a)(b)(c) yes, (d) A.** Shapes PT-14.
- **Q18 — Analytics CSV:** A displayed (localized) name in "Name" + a trailing `Key` column · B keep English. **Rec A** (default applied in PT-12a).
- **Q19 — Names on `/My` and the two "after" Home types:** (a) `/My` lists in the viewer's language → **yes** (default). (b) HOME_AM and HOME_PM both show "אפטר": proposed Hebrew "אפטר (בוקר)" / "אפטר (ערב)", English "After (AM)" / "After (PM)" — owner wording. Shapes PT-12b.
- **Q20 — Admin/Owner CRUD screens (~60 places print English names):** A defer (admin-only, low priority) · B include now. **Rec A.**

**Audit**

- **Q21 — N10 audit write rule (PT-22):** A the audit row joins the caller's own save when the caller has pending work (never saves someone else's half-done work); fail-open kept with an Error log · B audit on a separate scope/connection (on SQLite this can deadlock against the caller's open transaction). **Rec A** (default applied).
- **★ Q22 — Change capture (PT-26) scope:** confirm the allow-list (PT-26 "Design", 30 entities: shifts, chores, on-duty, requests, grants/role templates/memberships, org structure, flags, settings, user role/desk/active fields) and the always-redacted fields (password hash/salt, API-key hash, tokens, encrypted keys, anything named *Hash/*Salt/*Secret/*Token/*ApiKey/*Password); bulk changes (`ExecuteUpdate/Delete`, ~150 places) are NOT captured (their hand-written rows stay). A approve · B add/remove entities. **Rec A.** Blocks PT-26.
- **Q23 — Draft commit and change capture:** A one summary row per commit ("Draft committed: N assignments, M notes …") instead of one row per cell · B one row per cell. **Rec A.** Blocks PT-26.
- **Q24 — Which desk's audit page shows a row:** today rows are stored under the viewed desk; no change proposed. **Rec: no change** (note only).

**Storage (R170/R171)**

- **Q25 — Archives:** one zip per table per month for all desks (not per desk), downloadable by AdminAccess only, UTC month boundaries, kept indefinitely; zips contain personal data and note texts (revisions) → erasure requests (PDR-07) must also cover the zips (manual for now; RUNBOOK). An archived note revision can no longer be restored from the history drawer. **Rec approve.** Blocks PT-27/28 defaults.
- **Q26 — `AuditLog:RetentionDays` (365-day plain delete):** A retire it (R170 replaces it) · B keep as a second, later limit on the DB only. **Rec A.** Also: the history popover shows "older history is in the monthly archive". Blocks PT-27 default.
- **Q27 — Pre-migration backups (`app.db.pre-migration-*`, taken on app start before a migration):** A zip them, keep the last 3 · B leave uncompressed, keep the last 3 (fast rollback after a failed upgrade). **Rec B.** Encrypted backups (`.enc`) are zipped too (little gain; consistent handling). Blocks PT-29 detail.
- **Q28 — VACUUM (survey A9):** A monthly, at night, right after a deleting archive run, only if free disk ≥ 2 × DB size (requests wait during it; measured seconds on the playtest copy) · B never (free pages are reused; the file just stops growing) · C manual button on the Housekeeping page. **Rec A with C as well.** Blocks PT-30.
- **Q29 — Abandoned drafts (survey A7):** no expiry was found; A defer (rows are small) · B add an expiry. **Rec A.**
- **Q30 — `RoleAssignmentAudits`, `ProfileChangeAudits` (survey A8):** A same rule as `AuditLogs` (zip, keep 2 months) · B keep forever (low volume). **Rec B** (they are the only record of role changes before PT-25a).
- **Q31 — Disk items B3–B6 (Serilog logs, Owner archives, avatars/feedback uploads, deployment folders):** A RUNBOOK notes only (avatars/feedback orphan check not done by this plan) · B tasks now. **Rec A.**

**Deferred / release**

- **Q32 — O8 drawer:** fix the cheap defects listed in PT-34 now (hidden-state CSS, missing resx key, raw enum chips), or keep everything for the brainstorm? **Rec: keep for the brainstorm** (avoid double work).
- **Q33 — `FF_CALENDAR_ANNOTATIONS` in the first release:** A ship with the switch, default as on the playtest · B remove the switch. **Rec A.**
- **Q34 — Release decisions (PT-40):** C42 Hebrew terminology sign-off; golden branch `ne/p0-arc-e02fd55` (keep/delete); deleting merged worktrees under `C:\Users\katzi\Downloads\ShiftManager-wt\` (~43, ~32 GB); whether local `dev` (ahead of `origin/dev`) is pushed before the merge; the release version number.
- **Q35 — N11 dead code (`AnalyticsService`, `ShiftCalendarService.AssignUserAsync`):** A delete in a later clean-up · B now. **Rec A.**

---

