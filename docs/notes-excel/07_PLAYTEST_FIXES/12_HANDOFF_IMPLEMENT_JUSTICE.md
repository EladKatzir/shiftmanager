# Handoff: implement the Justice redesign (new session)

Paste this file (or point the new session at it) to start. Written 2026-12-16. The owner approved the plan on 2026-12-16. **You are the controller**: you dispatch builders and reviewers, you merge, you keep the numbers. You do not write product code yourself except to resolve merge conflicts.

## Read first (in this order)

1. `docs/notes-excel/07_PLAYTEST_FIXES/10_PLAN_JUSTICE_REDESIGN.md` — **the plan, approved, final.** Start with its "Owner brief", then §0 (rules), §7 (tests), §8 (batches), §10 (win criteria + owner checklist), §11 (decisions). The builders read the whole file.
2. `docs/notes-excel/07_PLAYTEST_FIXES/08_HANDOFF_PLANNED_LATER.md` — the standing rules (repeated below).
3. `docs/notes-excel/07_PLAYTEST_FIXES/06_CONTROLLER_DECISIONS.md` — last D-rows (D30 = 6.2.1, suite 9638/9638).

## Where things stand

- Repo `C:\Users\katzi\Downloads\ShiftManager`; work branch **`notes-excel`** (pushed as `excel-notes`), tip at the end of planning = `59bdf44` plus any docs commit. **Never merge into `dev` or `release`.**
- **Nothing is implemented.** Only plan documents exist. The plan was checked read-only against `59bdf44`; line numbers drift, builders re-grep.
- **Before cutting any worktree:** run `git status`. If `10_PLAN_JUSTICE_REDESIGN.md` is still untracked, ask the owner to commit it (a worktree branch cannot see untracked files). Do not commit it yourself unasked.
- The plan was written to run **beside or before/after** the colours/audit/tabs plan (`11_…`, handoff `13_HANDOFF_IMPLEMENT_COLOURS_AUDIT_TABS.md`). Ask the owner which order, or whether both sessions run at once. If both run: merge in arrival order, the second rebases and re-runs its tests, the baseline count moves by the other plan's delta, and the plan's deltas still apply.

## What was decided (do not reopen)

- Three tabs **Shifts / Chores / On-call** replace both the Justice drawer and `/Admin/Analytics`; one shared renderer; the drawer is the same content scoped to the calendar.
- Shift hour ranges by the shift's whole span: Morning 08–16, Afternoon 16–24, Night 00–08, Middle 12–20 / 13–21, else Other (ties and straddles per plan §4).
- Chores: staff job type › molecule › desk › person; people with `DoesChores = false` greyed and excluded from every average.
- On-call: per-person, per-duty-type pool, ON at first assignment, sticky until an admin turns it off on the Users page; one new additive table; derived at read time.
- Kept: A/B compare, By size / Equal share (redefined for group rows, by eligible headcount), People | Desks switch, exact numbers everywhere (incl. CSV), Where to focus / what-if / Make it real, 🔒 rows.
- D1 = existing user-edit gate; D2 = outsiders listed last under "Not counted in this average"; D3 = group tag needs ≥ 4 chore-doers. **No open owner questions.**
- Planner defaults the owner can still veto (§11): week starts Sunday; today counts as done; HQ and the four seeded test desks excluded; waivers and chore categories don't change who counts; grant 134 dormant; CSV `Generated` stays UTC; category filters and equity ribbon removed.

## First step in this session

1. **Ask the owner (AskUserQuestion): which model and how many agents.** Memory: the Fable allowance ended; default **max 2 agents at once, cheapest adequate model**; plan §8 says Opus reviews each batch. Do not dispatch before the answer.
2. Run **B0** (no code): Release build, serialized suite, Node; record counts + warning list. Expected 9638 xUnit / 1520 Node (Node is the last recorded figure). Any other number: record it as the new baseline and shift the plan's totals by the same amount.

## Batches (plan §8; each = worktree branch `justice/bN-<slug>` → RED tests → code → Release build → full suite → Opus review → `--no-ff` merge)

B0 baseline (S) → **B1** core, maths, compare, basis (L; freezes `FairnessModels`/`IFairnessBuilder`/façade) → **B2** renderer ∥ **B3** Shifts + Chores ∥ **B4** On-call pool + migration (parallel only as far as the agent budget allows; with 2 agents: B2 ∥ B3, then B4) → **B5** wire-up, gates, CSV, e2e (L) → **B6** retire, Help, release notes (M).
Expected xUnit after each: B1 9819 · B2 +114 · B3 +92 · B4 +69 · B5 +101 · B6 −89 → **10106** at the end; Node 1520 → **1547**. Per-batch lists: plan §7.7. **An unexplained difference blocks the merge.**
B4 needs the owner-database migration check (plan §7.8) on a **read-only copy** of the lane-1 snapshot, never the live `app.db`. After B5 merges, offer the owner the 15-step walkthrough (plan §10.4) on a spare lane; fix findings before B6.

## Rules (from 08_HANDOFF_PLANNED_LATER.md; they hold)

- RED test first; `dotnet build -c Release`, then `dotnet test --no-build -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1`; **check the test count** (a stale DLL can pass); Node `node --test tests/js/`.
- Worktree branch per batch, Opus review, merge `--no-ff` into `notes-excel`. **Never merge while a test run is using the main checkout.** resx conflicts: keep both, check no value was lost; never `tail` git merge output.
- resx: grep a key before adding; add to BOTH `SharedResources.resx` and `.he-IL.resx`; Hebrew "Company" = **דסק**.
- New JS in the ES5 style of `justice-panel.js` (no arrow functions, no destructuring defaults — NUglify).
- Additive migrations only; grants append-only; `IgnoreQueryFilters()` needs a `// SECURITY-AUDITED:` comment; POSTs with ids re-verify scope; colours strict `#RRGGBB`; CSS text-contrast rules; no native `alert()`.
- Never push except `notes-excel` → `excel-notes` when the owner asks; no tags pushed; never amend; **no attribution lines** in commits.
- Never touch the owner's :5000 app or its `app.db`. Test password only in env `SM_TEST_PWD`, never printed.
- Browser checks on **lanes 2–5** (`tests\e2e\notes-excel\run_isolated.ps1 -Lane N`); **lane 1 (:5199) is the owner's playtest — don't use or wipe it.** Stop lanes with `stop_isolated.ps1 -Lane N -RemoveWorktrees`.
- `FinalProductPublish/` is generated: only via `scripts/Update-FinalProductPublish.ps1 -Version X -SkipTests -SkipGit -Confirm:$false` on a clean tree, **and only when the owner asks** (suggest 6.3.0: schema change). It exits 255 (VERIFY_FILES.bat); read the log; revert `packages.lock.json`; never commit `packages/*.zip`.
- Coordinate with the colours plan: its A2 pins three dark-mode text uses from `shift-type-colors.css` so they no longer depend on `justice.css`. Before B6 deletes `justice.css`, check plan 11 §A.3.8 and that nothing there is lost.

## Done means (plan §10)

All batches merged; final tip suite **10106/10106** (or baseline + 468) and Node **1547**, no new warnings; the golden-data tests reproduce the hand-computed numbers; permission negative tests pass; migration check on the copy passes; EN + HE parity; owner walkthrough passed; Help + release notes updated; a D-row added to `06_CONTROLLER_DECISIONS.md`. Report faithfully: say what ran and what was not verified.
