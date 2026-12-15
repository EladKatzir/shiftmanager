# Handoff: the "planned for later" items (for a new session)

Paste this file (or point the new session at it) to start. Written 2026-12-15 at the end of the 6.2.x playtest round.

## Where things stand

- Repo: `C:\Users\katzi\Downloads\ShiftManager` (ASP.NET Core 8 Razor Pages, EF Core + SQLite, xUnit, Node tests, Playwright/Python e2e harness).
- Work branch: local `notes-excel`, pushed to GitHub as **`excel-notes`** (https://github.com/EladKatzir/shiftmanager). Its tip at the end of
  this round = the commit "Update FinalProductPublish to v6.2.1" (check `git log -3 excel-notes`). **Not merged** into `dev` or `release`.
- Released package: `FinalProductPublish/` = **6.2.1** (regenerated with `scripts/Update-FinalProductPublish.ps1`).
- Full suite at the end of the round: see `docs/notes-excel/07_PLAYTEST_FIXES/06_CONTROLLER_DECISIONS.md` (last D-rows) for the exact numbers.
- Owner's live playtest: lane 1, http://127.0.0.1:5199 (DB `%TEMP%\sm-notes-db\app.db`). **Do not wipe it without asking.**
  Restart it on a newer build with `tests\e2e\notes-excel\run_isolated.ps1 -Build <sha> -KeepDb -Mail` (lane 1 = no `-Lane`).

## The two items (owner's words: "planning to work later")

### 1. Justice table simplification (playtest item O8)

- Owner (playtest): the Justice drawer on `/Calendar/Shifts` (`Pages/Shared/_JusticePanel.cshtml`, `wwwroot/js/justice-panel.js`,
  `wwwroot/css/justice-panel.css`) and `/Admin/Analytics` are over-complicated. **Wanted: select a user and see how many shifts they do
  per shift type.** Owner: *"brainstorm with me on this one"* → **start with a brainstorm with the owner** (superpowers:brainstorming), no
  code before the owner approves a design.
- Facts already collected (`04b_IMPLEMENTATION_PLAN_PART_B.md` PT-34): the drawer hides with `[hidden]` while `justice-panel.css:402` sets
  `display:flex` (hidden state may leak); resx key `Justice_Widget_EquityRibbon` is missing; enum names render as raw chips; e2e test
  desks appear as rows on the playtest copy.
- Already changed in 6.2.0 (keep): PT-13/R166 — Justice counts split done/planned for the whole period, "today" = server local date,
  default period = whole current month, chores and day shifts split like shifts (`Services/JusticeService.cs`, Q17 in
  `05_OWNER_QUESTIONS.md`). Justice grants: 133/134. Old design notes: memory "Justice Analytics Page" / "Justice Redesign".
- Prepare for the brainstorm: describe in plain words what the drawer and `/Admin/Analytics` compute today, who can see them, and a
  sketch of the "pick a user → count per shift type" view (period picker? desk scope? done vs planned?).

### 2. Colours for custom shift types (like the Area palette)

- Owner: `/Admin/Organization/AreaPalette` sets colours only for the **predetermined** shifts. Custom (desk) shift types should get
  colours the same way.
- Today: `Models/AreaCalendarPalette.cs` has fixed slots (`ShiftMorning`, `ShiftAfternoon`, `ShiftNight`, `ShiftHome`, `OnDuty`, `Chore`,
  `Vacation`); `Pages/Shared/_Layout.cshtml:131-150` writes them as CSS variables (`--shift-morning` ...) in `<style id="area-palette-override">`;
  page `Pages/Admin/Organization/AreaPalette/Index.cshtml(.cs)`, service `Services/AreaPaletteService.cs`. `Models/ShiftType.cs` already
  has `RowColor` (hex, row colour) — find out how a calendar cell picks its colour today for a custom type vs a predetermined one before designing.
- Design questions for the owner (brainstorm): who sets the colour (area admin on the palette page, or the desk on the shift-type page)?
  per area or per desk? text-contrast rule for dark/light themes (see memory "CSS text-contrast rules")?
- Safety: colours must stay strict `#RRGGBB` (`ColorUtilities.SanitizeHexColor`) — CSS injection; new entity/column needs a migration
  (additive only), `IBelongsToCompany` if desk-scoped, and a grant check on save (IDOR).

### Also carried over (lower priority, not asked for now)

- PT-26: full before/after change capture in the audit log (R168).
- Audit coverage still missing: edits to programs, master programs, home types, duty rotation, approval rules, distribution lists,
  announcements, e-mail templates; Griffin/SSO sign-ins (D27).
- Smaller known limitations: `docs/notes-excel/release/RELEASE_NOTES_PLAYTEST.en.md` §4.

## Rules that held this round (keep them)

- Ask the owner which model and how many agents before dispatching (memory "Fable allowance ENDED"); default at most 2 agents.
- Every change: RED test first, Release build (`dotnet build -c Release`, then `dotnet test --no-build`), full suite serialized
  (`-- xUnit.ParallelizeTestCollections=false`); check the test count (a stale DLL can "pass").
- Work in a worktree branch, review (Opus) each batch, merge `--no-ff` into `notes-excel`. Never merge while a test run is using the
  main checkout. resx conflicts: keep both (union) and check no value was lost; never `tail` git merge output.
- Never push except `notes-excel` → `excel-notes` when the owner asks; never merge into `dev`/`release`; no tags pushed; never amend.
- Never touch the owner's :5000 app or its `app.db` (copy it read-only with the SQLite backup API when a migration check is needed).
- Test password only in the env var `SM_TEST_PWD`; never print, log or commit it.
- Browser checks use the lanes (`run_isolated.ps1 -Lane N`, ports 5199..5195); stop with `stop_isolated.ps1 -Lane N -RemoveWorktrees`.
- Hebrew "Company" = דסק. Grep a resx key before adding it.
- FinalProductPublish: only via `scripts/Update-FinalProductPublish.ps1 -Version X -SkipTests -SkipGit -Confirm:$false` on a clean tree;
  it exits 255 because `VERIFY_FILES.bat` waits for a key press (also in 6.1.0) — read the log instead; revert the `packages.lock.json`
  change it makes and never commit `packages/*.zip`.

## Key files

- Owner items and decisions: `docs/notes-excel/07_PLAYTEST_FIXES/00_OWNER_ITEMS_AND_DECISIONS.md`, `06_CONTROLLER_DECISIONS.md`,
  `07_PLANNED_LATER.md`.
- Tabs research (how tabs and per-tab shift types work): `docs/notes-excel/07_PLAYTEST_FIXES/09_TABS_RESEARCH.md` (its "gaps" list = 7 small tab issues found, not fixed).
- Release notes: `docs/notes-excel/release/RELEASE_NOTES.en.md`, `RELEASE_NOTES_PLAYTEST.en.md`.
- e2e harness: `tests/e2e/notes-excel/README.md`.
