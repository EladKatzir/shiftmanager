# Handoff: implement custom shift colours, audit coverage + automatic before/after, and the calendar-tab gaps (new session)

Paste this file (or point the new session at it) to start. Written 2026-12-16. The owner approved the plan on 2026-12-16. **You are the controller**: you dispatch builders and reviewers, you merge, you keep the numbers. You do not write product code yourself except to resolve merge conflicts.

## Read first (in this order)

1. `docs/notes-excel/07_PLAYTEST_FIXES/11_PLAN_COLOURS_AUDIT_TAB_GAPS.md` — **the plan, approved, final.** Start with its "Owner brief", then §0 (rules), §4 (batches, conflicts), §5 (tests), §6 (win criteria + owner checklist), §8 (decisions). The builders read the whole file.
2. `docs/notes-excel/07_PLAYTEST_FIXES/08_HANDOFF_PLANNED_LATER.md` — the standing rules (repeated below).
3. `docs/notes-excel/07_PLAYTEST_FIXES/06_CONTROLLER_DECISIONS.md` — last D-rows (D30 = 6.2.1, suite 9638/9638); D25/D27/D29 and `05_OWNER_QUESTIONS.md` Q22/Q23 (audit decisions: allow-list + redaction, one summary row per Draft commit, flag `FF_AUDIT_CHANGE_CAPTURE` ON).

## Where things stand

- Repo `C:\Users\katzi\Downloads\ShiftManager`; work branch **`notes-excel`** (pushed as `excel-notes`), tip at the end of planning = `59bdf44` plus any docs commit. **Never merge into `dev` or `release`.**
- **Nothing is implemented.** Only plan documents exist. The plan was checked read-only against `59bdf44`; line numbers drift, builders re-grep.
- **Before cutting any worktree:** run `git status`. If `11_PLAN_COLOURS_AUDIT_TAB_GAPS.md` is still untracked, ask the owner to commit it (a worktree branch cannot see untracked files). Do not commit it yourself unasked.
- A parallel plan exists: the Justice redesign (`10_…`, handoff `12_HANDOFF_IMPLEMENT_JUSTICE.md`). Ask the owner which goes first or whether both sessions run at once. If both run: merge in arrival order, the second rebases and re-runs its tests, the baseline moves by the other plan's delta. Hot files: `Shifts.cshtml(.cs)` (your A2/C2 vs Justice handlers), resx pair, `Users.cshtml(.cs)` (**you never touch it**). Justice B6 deletes `justice.css`; your A2 pins three dark-mode text uses in `shift-type-colors.css` (plan §A.3.8) — keep them independent of `justice.css`.

## What was decided (do not reopen)

- **Colours:** set in Blueprints at creation (`CreateShiftTypes` + same scope check), edited later via `EditShiftTypes`; stored in the existing `ShiftType.RowColor` (**no migration**); **solid fill** with automatic black/white text (≥ 4.58 : 1 in light AND dark, every state); **live preview** in Blueprints (create and edit) in light + dark with the contrast number, JS/server parity tested; built-in, Tech, HOME and OFFLINE types are not colourable; the Area palette keeps colouring only built-ins.
- **Both palette bugs fixed** (dark mode ignores the palette; Afternoon colour never reaches Month/Week/Day).
- **Audit:** D27 areas get hand-written rows + ADFS sign-ins (reuse `LoginSucceeded`/`LoginFailed`); PT-26 automatic before/after for the allow-listed entities incl. the D27 areas (announcement/e-mail texts = "changed" only); secrets never stored; one summary row per Draft commit; switch `FF_AUDIT_CHANGE_CAPTURE`; bulk deletes keep their hand-written summary rows.
- **Tab gaps:** 1,2,3,4,7,8,9 fixed (reorder/hide included); gap 5 = multi-desk people on each desk's tab; **gap 6 kept as is** (own molecule always manageable). **No open owner questions.** Planner defaults the owner can veto are listed in plan §8.

## First step in this session

1. **Ask the owner (AskUserQuestion): which model and how many agents.** Memory: the Fable allowance ended; default **max 2 agents at once, cheapest adequate model**; plan §4 says Opus reviews A1, B1, B2 (design note BEFORE code, then code), A2, B3, C1; C2 may go to a cheaper model. Do not dispatch before the answer.
2. Wave 1 starts by re-running the serialized suite + Node on the tip. Expected **9638 xUnit**; read Node N0 from the run (the last recorded figure is stale). Any other number: record it as the new baseline and shift the plan's totals by the same amount.

## Batches (plan §4; worktree branch `ne/<batch>` cut from the `notes-excel` tip → RED tests → code → Release build → full suite → review → `--no-ff` merge)

| Wave | Batch | Size | xUnit after (cumulative) |
|---|---|---|---|
| 1 | **A1** `ne/colour-blueprints` — colour helper, storage, Blueprints create/edit + preview | L | +196 → 9834 (Node +48) |
| 1 | **B1** `ne/audit-d27` — D27 hand-written rows + ADFS sign-ins | M | +123 → 9957 |
| 2 | **B2** `ne/audit-capture-core` — automatic capture engine + switch (starts with a re-entrant-save spike; plan has a fallback; design note reviewed BEFORE code) | L | +103 → 10060 |
| 2 | **C1** `ne/tabs-editor` — gaps 1-4, 7-9 + gap-6 guard | M | +68 → 10128 |
| 3 | **A2** `ne/colour-paint` — solid fill in every view, faded states, print, colour keys, palette fixes | L | +152 → 10280 |
| 3 | **B3** `ne/audit-capture-bulk-viewer` — bulk ops + audit viewer before/after | M | +80 → 10360 |
| 4 | **C2** `ne/tabs-roster` — gap 5 | S | +10 → **10370** |
| 5 | **R** — Help, release notes, version, FinalProductPublish (controller; **only when the owner asks**) | S | 0 |

B2 needs its **full serialized suite and a lane pass** of Draft commit (Shifts, Chores, On-Call) plus a vacation approval that materialises HOME rows. If a batch adds a different number, its report names each file and the difference; **an unexplained difference blocks the merge.** Still UNVERIFIED in the plan: B2 re-entrant save, the browser look of Month/Week/Day, e2e snapshot of a custom type's `RowColor` — verify them and say so.

## Rules (from 08_HANDOFF_PLANNED_LATER.md; they hold)

- RED test first; `dotnet build -c Release`, then `dotnet test --no-build -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1`; **check the test count**; Node `node --test tests/js/`.
- **Never merge while a test run is using the main checkout.** resx conflicts: keep both, check no value was lost; never `tail` git merge output.
- resx: grep a key before adding; BOTH `SharedResources.resx` and `.he-IL.resx`; Hebrew "Company" = **דסק**.
- **`wwwroot/css/calendar.css` and `components.css` need the owner's OK to edit — this plan edits neither**; all new CSS goes in `wwwroot/css/shift-type-colors.css`.
- Switch-off byte pins stay green without re-capture (`CalendarGridSwitchOffPinTests`, `LegacyNote*SwitchOffPinTests`, `OnCallSwitchOffPinTests`, `ShiftsDeskHideSwitchOffPinTests`).
- Colours strict `#RRGGBB` via `ColorUtilities.SanitizeHexColor`; `IgnoreQueryFilters()` needs `// SECURITY-AUDITED:`; POSTs with ids re-verify scope; CSS text-contrast rules (every coloured surface sets its own text colour); no native `alert()`; grants append-only; migrations additive only (none needed here).
- Never push except `notes-excel` → `excel-notes` when the owner asks; no tags pushed; never amend; **no attribution lines** in commits.
- Never touch the owner's :5000 app or its `app.db`. Test password only in env `SM_TEST_PWD`, never printed.
- Browser checks on **lanes 2–5** (`tests\e2e\notes-excel\run_isolated.ps1 -Lane N`); **lane 1 (:5199) is the owner's playtest — don't use or wipe it.** Seed data via `pt_kit.py` (read-only snapshot of lane 1, then `set-logins` on the chosen lane only). Stop lanes with `stop_isolated.ps1 -Lane N -RemoveWorktrees`.
- `FinalProductPublish/` is generated: only via `scripts/Update-FinalProductPublish.ps1 -Version X -SkipTests -SkipGit -Confirm:$false` on a clean tree, only when the owner asks; it exits 255 (VERIFY_FILES.bat); read the log; revert `packages.lock.json`; never commit `packages/*.zip`.

## Done means (plan §6.6)

All 7 batches merged after review; final tip **10370/10370** xUnit (or the figure you accepted) and N0 + 48 Node, no new warnings; the three e2e scripts green; R done (Help, release notes, version, FinalProductPublish if the owner asked); the owner passed the 15-step checklist (plan §6.6) on a spare lane; a D-row added to `06_CONTROLLER_DECISIONS.md`. Report faithfully: say what ran and what was not verified.
