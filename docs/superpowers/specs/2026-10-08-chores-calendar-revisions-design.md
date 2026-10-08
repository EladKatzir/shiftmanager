# Chores Calendar Revisions — Design

Date: 2026-10-08 · Branch: `feat/chores-calendar-revisions` (cut from `dev`) · Path: architectural (schema migration + cross-file UI/server changes)
Status: **implemented on branch `feat/chores-calendar-revisions` and committed (not pushed); decisions D1 = A and D2 = B confirmed; pending final review / merge decision.** See the CORRECTION markers in §1, §3 and §4 (W3) for one premise that turned out to be wrong.

## 1. Purpose and success criteria

Make `/Calendar/Chores` something an assigner can trust and work in quickly. Success means:

1. **Chores that were created show up** on the grid for every viewer who can see the person's row, regardless of which company the viewer is in. (Your item 3.)
2. **Adding a chore from a row's `+` does not ask who the chore is for** — the row already says. (Item 1.)
3. **A cell can hold a free-text note** ("I'm unavailable") as well as chores, and the *mode* decides which one a typed line becomes. (Item 2, first half.)
4. **A cell shows the person's other commitments by name** — shifts ("party shift 20:00–02:00"), vacation, "day at X", on-duty — and assigning a chore on top of one asks "continue anyway?" using the same modal shifts use. (Item 2, second half.)
5. **A person can have more than one chore on the same day.** (Your decision.)

What you said vs. what I am assuming:

| You said | I am assuming |
|---|---|
| Do all items, most logical order, verify each before continuing | Five workstreams (§4), each ending in a verification gate; I stop and report at each gate |
| Several chores per day: yes | Drop the `Chore` unique index so the schema stops promising a one-per-day rule the product no longer wants. **CORRECTION (2026-10-08):** the index never rejected anything on SQLite (see §3), so the "continue anyway" warning already persisted the second chore; dropping the index is behaviour-neutral |
| Ordinary users may write a note, own cell only | **See §2 (D1 and D2) — this rested on a wrong premise of mine and needs your re-confirmation** |
| "Similar to the modal I like" | Reuse `FeedbackModal.confirm('warning', …)`, which the chore flow already calls (`calendar-inline-edit.js:157`) — no new modal |

## 2. Correction to something I told you

When I asked who may type a note, I said the "ordinary users" option **needed a new grant**. That was wrong.
Verified in the dev DB and the seed: **every role template — Employee, Trainee, Lead, Assigner, and the rest — already holds `WriteOverviewNotes` (id 110) at molecule scope**, and `CanReachUserForNoteAsync` (`GrantService.cs:77`) lets any holder note **any** user in their molecule; self-target is always allowed. This is the deliberate "Issue 3" behavior ("all molecule members write free-text on any calendar within their molecule").

So: **no new grant is needed for notes, and today ordinary users can already note other people's cells** — a wider rule than "own cell only".

A second, related discovery: **deleting a note is looser than the product says it should be.** `DeleteTextEntry` reuses the same reach check (`DeleteTextEntry.cshtml.cs:99`), so any molecule member can delete any person's note. Yet its own error message (`DeleteTextEntry_OwnRowOrManagerOnly`) reads *"You can only delete notes on your own row, or as a manager within your scope"* — the stated intent was never wired into the code. For an "I'm unavailable" note this matters: a colleague could erase it.

`CanReachUserForNoteAsync` has exactly two callers — adding and deleting a text entry — so changing it is contained to those two endpoints (on every calendar that uses them).

### D1 — decision needed: how far may an ordinary user's note reach (add)?

| Option | What it means | Cost |
|---|---|---|
| **A. Keep the current rule (recommended)** | Anyone in the molecule can note any row, as on every other calendar. No grant, no server change. | Smallest; consistent with Issue 3 |
| B. Ordinary users: own row only | Users without an assign-tier grant may add notes only on their own row (change `CanReachUserForNoteAsync`) | Reverses Issue 3 for text entries on every calendar; tests across calendars |
| C. UI-only: show the input on own row only | Server still accepts any row | Cosmetic, not a control — rejected |

### D2 — decision needed: who may delete a note?

| Option | What it means | Cost |
|---|---|---|
| A. Keep as coded | Any molecule member can delete any note | Contradicts the message users already see; a colleague can erase "I'm unavailable" |
| **B. Wire the stated intent (recommended)** | The row's owner, the note's author, or an assign-tier user within their scope. (The author clause is my addition to the message's wording: otherwise a note added by mistake on someone else's row would be undeletable.) | Small change confined to `DeleteTextEntry`; affects deletion on every calendar; tests |

**Decided (2026-10-08): D1 = A, D2 = B.** Notes keep their molecule-wide add rule; deletion is wired to its stated intent (row owner, note author, or assign-tier within scope). W5 is written to exactly this.

## 3. Findings this design rests on (all verified)

- **Root cause of "chores never appear":** `ChoreService.GetChoresAsync` (`ChoreService.cs:699`) reads `_db.Chores` under the `Chore` company filter (`AppDbContext.cs:919`). `Chore.CompanyId` is the *assignee's* company; the roster is molecule-wide. Your three chores are `CompanyId=4`; you view as admin@local (Owner, company 15). Simulated page query: tenant 15 → 0 rows, tenant 4 → 3, unfiltered → 3. The `moleculeId` parameter (added 2026-02-02, `d3975393`) filters but never bypassed the tenant filter. *(Your active company is inferred from the symptom — see the falsifiable check in §6.)*
- `GetOverlaysAsync` (`ShiftCalendarService.cs:445`) is already molecule-wide and already returns shift **names**; the Chores page passes them as `cell.Overlay.OtherItems`, but `_CalendarRow.cshtml` renders only vacation (icon), day-at (text), text entries and the overview note. `OtherItems` has no renderer anywhere.
- The "continue anyway" modal is already wired for chores; `BusyService` already warns on vacation, shift (not HOME/OFFLINE), on-duty and an existing chore. **CORRECTION (2026-10-08):** this spec first claimed the existing-chore warning "cannot succeed" because of a unique index. That was wrong. The index was `CREATE UNIQUE INDEX "IX_Chores_CompanyId_UserId_Date_CanceledAt" ON "Chores" ("CompanyId","UserId","Date","CanceledAt") WHERE CanceledAt IS NULL`; every indexed row has NULL in the 4th key column and SQLite treats NULLs as distinct in a unique index, so it never rejected anything. Two active same-day chores inserted fine on the pre-change schema (the service test `CreateChoreAsync_SecondChoreSameDay_WithOverrideToken_Persists` passed before the model change; proven in Task 3). The warning therefore always offered a "continue anyway" that worked.
- With Quick Entry **off**, clicking a cell does nothing (`calendar-quick-entry.js:990`). With it **on**, the Chores branch always offers "Create chore" (`:724`) even to users who cannot assign — they get a 403 — and the "Save as text" branch (`:841`) is unreachable on Chores because it is an `else if` behind it.
- `Public/Chores` passes an **unvalidated** query-string `moleculeId` to `GetChoresAsync` (`Public/Chores.cshtml.cs:107`); it is safe today only because the tenant filter protects it.

## 4. Design — five workstreams, in order

Order rationale: W1 first (you cannot verify anything else visually if chores are invisible); W2 is small and independent; W3 (schema) runs before W4 in this order, but W4 does not depend on it: W3 only removes a dead unique index (see the §3 correction), and the "continue anyway" path already worked without it; W5 last because it is the largest UI change.

### W1 — Molecule-wide chore visibility (item 3)

- **New** `IChoreService.GetChoresForMoleculeAsync(int moleculeId, DateOnly start, DateOnly end, bool includeCanceled = false)`. Bypasses the tenant filter (`IgnoreQueryFilters`, with the repo's `SECURITY-AUDITED` comment), scopes by `MoleculeId == moleculeId` and the date range, includes `ChoreType` only (all the page uses).
- **Authorization boundary:** the Chores page only calls it with a `MoleculeId` it has already validated against `AvailableMolecules` (grant-resolved molecules + the user's own). The method itself does **not** authorize, and its doc comment says so.
- **Remove** the `moleculeId` parameter from `GetChoresAsync` (interface and implementation). It is the trap: a molecule filter on a company-scoped query. Callers:
  - `Pages/Calendar/Chores.cshtml.cs:299` → switch to `GetChoresForMoleculeAsync`.
  - `Pages/Public/Chores.cshtml.cs:107` → **drop the argument** and stay company-scoped. Do **not** point it at the new bypass method: its `moleculeId` is unvalidated, so that would create a cross-molecule read.
  - `Pages/Chores/Calendar.cshtml.cs:92` already passes none.
- **Adjacent fix, same family (recommended; strike it if you disagree):** `ReplaceShiftWithChoreAsync` (`ChoreService.cs:570`) creates chores with **no `MoleculeId`**, which the molecule read can never return. Stamp the assignee company's molecule, exactly as `CreateChoreAsync` does.
- **Tests (written first, must fail before the fix):** two companies in one molecule; chore in B; viewer tenant A → `GetChoresForMoleculeAsync` returns it, a tenant-scoped read does not. Replace `GetChoresAsync_FiltersByMoleculeId`. Add a test that a replaced-shift chore carries a `MoleculeId`.
- **Verify before W2:** unit suite green (compare test *count* to baseline); then in the browser, as a company-A viewer of molecule 1, the three existing chores (Oct 8 בן מזרחי; Oct 9 אגם בן דוד, אביב רוזן) are visible.

### W2 — Drop the redundant user dropdown (item 1)

- On the Chores sheet (`calendar-bottom-sheet.js`, chores block `:388`), do not build the user `<select>`. The assignee comes from `cellData.rowId` (`user-{id}`; all Chores rows use this prefix, mirrored category rows share the id). The person's name is already in the sheet title; show it as read-only context.
- `handleChoreAssign` (`:869`) takes the user id from the row; the eligibility hint (`refreshElig`, `:579`) is seeded from the same id. Chore-type dropdown and title stay.
- Edge: if a row id is not `user-…` on Chores, show the existing "select user" error rather than guessing.
- **Tests:** JS behaviour verified in the browser (the repo has no JS unit harness for the sheet); server contract unchanged.
- **Verify before W3:** `+` on a row opens a sheet with no user picker; assigning creates the chore for that row's person; eligibility hint reflects that person.

### W3 — Several chores per day (migration)

- **Migration `AllowMultipleChoresPerUserPerDay`:** drop `IX_Chores_CompanyId_UserId_Date_CanceledAt`; the non-unique `IX_Chores_CompanyId_UserId_Date` remains for lookups. Remove the unique `HasIndex` block in `AppDbContext.cs:573-578`; update the snapshot.
- **Behaviour:** `CHORE_CONFLICT` stays an *overrideable warning*; after the user confirms, the second chore saves (it already did before the migration — **CORRECTION (2026-10-08)**, see §3; the migration only removes a dead index). No change to `BusyService`'s severity.
- **Unchanged on purpose:** REST v1 still refuses a same-day second chore — `ChoreApiService.cs:187` "V1 has no override mechanism … any warning blocks the create" (verified); stamping still skips such days as `BUSY_OVERRIDE_REQUIRED`; busy-state `hasChore` stays a boolean ("has ≥ 1").
- **Draft Mode** (**CORRECTION 2026-10-08:** this bullet first said the migration made Draft Mode's multi-descriptor cells "consistent"; there was no constraint involved). `DraftChoreService.AddStagedChoreAsync` (`DraftChoreService.cs:212-254`) re-validates each descriptor through `BusyService` with `overrideToken: null`, treats warnings as the assigner's committed intent (`CanProceed` is `errors.Count == 0`), and inserts the chore directly, so several descriptors in one cell commit the same before and after the migration. `DraftChoreServiceTests.Commit_Preserves_A_Descriptor_In_Both_And_Only_Creates_The_New_One` pins one new descriptor (Bathroom) staged beside a preserved baseline chore (Kitchen, id 500): the preserved chore keeps its Id and only the new one is created and notified. It passes with or without the migration. Two NEW descriptors staged in one commit is not separately pinned by a test. Fairness sums weights, so two short chores count correctly.
- Fix the stale `Chore` doc comment ("mutually exclusive with shift assignments") — it describes behaviour that is now a warning.
- **Tests:** create → override → second chore persists (two active rows; `ChoreServiceTests…SecondChoreSameDay_WithOverrideToken_Persists`); a draft cell with one new descriptor staged beside a preserved one commits (covered by `DraftChoreServiceTests.Commit_Preserves_A_Descriptor_In_Both_And_Only_Creates_The_New_One`; two NEW descriptors in one commit is not separately pinned); REST still refuses (`ChoreApiServiceTests.CreateChoreAsync_SecondSameDayChoreForTheSameUser_IsStillRefused`, added in the final fix wave).
- **Verify before W4:** in the browser, add a second chore to a day with one, confirm the modal, see both chips.

### W4 — Commitment chips on the cell (item 2, second half)

- **Server:** extend `FyiOverlayData` (`IShiftCalendarService.cs:10`) with a **trailing optional** `OtherShiftDetails` list (`Name`, `Start`, `End`, `IsHome`), built from the `shiftTypeMap` that `GetOverlaysAsync` already loads. `OtherShifts: List<string>` is **left unchanged** so `Shifts.cshtml.cs:1426`, `GetShiftsData.cshtml.cs:202` and `ShiftCalendarServiceTests` need no change.
- **Chores page** (`BuildCellsForUser`, `Chores.cshtml.cs:565`): for each non-HOME shift add a read-only chip (`Id = 0`, so no ×) with the shift name and a `HH:mm–HH:mm` sub-label. HOME shifts keep their existing chip from `LoadHomeShiftsAsync` — they are **skipped** in the new chips to avoid showing HOME twice. OFFLINE is shown (informational; it still does not raise a warning).
- Vacation and day-at already render (`_CalendarRow.cshtml:267-277`); on-duty already renders as chips. No change to those.
- **Style:** a new `.chip-commitment` variant — dashed border, neutral surface, **full-contrast text** via design tokens. Not the `is-busy-elsewhere` fade (that rule lives inline in `Shifts.cshtml:536` at 45 % opacity and would make a name the assigner must read hard to read). Must satisfy `css_text_contrast_rules` in both themes and RTL. Put it in `calendar.css`; note the `@import` has no cache-bust, so browser checks must hard-refresh.
- **Modal:** unchanged — `quickAddChore` already routes warnings through `FeedbackModal.confirm`. The existing-chore case already worked before W3 (**CORRECTION 2026-10-08**, see §3); W3 only drops a dead index.
- **Tests:** overlay returns shift details with times and localized names; Chores page cell contains a commitment chip for a shift assigned on `/Calendar/Shifts`, none duplicated for HOME; chip is non-removable.
- **Verify before W5:** assign "party shift" to a person on Shifts; their Chores cell shows it; assigning a chore there raises the warning modal; "continue anyway" saves.

### W5 — Notes versus chores (item 2, first half)

Mode decides what a typed line becomes on a Chores cell:

| State | Click a cell → type → Enter |
|---|---|
| Quick Entry **on**, user can assign chores | Chore (as today: type matches + "Create chore: …") |
| Quick Entry **on**, user cannot assign | Note only — **"Create chore" is no longer offered** (removes today's 403) |
| Quick Entry **off**, user may write notes (all molecule members, per §2) | Note |
| No note permission | Nothing |

- **Client (`calendar-quick-entry.js`):** let `handleCellClick` (`:989`) open the inline input in a **note mode** on the Chores calendar even when the toggle is off (`isChoresCalendar()` exists, `:105`). Note mode shows no suggestions, uses a "Note…" placeholder, and Enter calls the existing `quickAddTextEntry` (`calendar-inline-edit.js:670`). Past cells stay inert (server rejects past dates). The `direct-chore` branch (`:724`) is gated on `canUserAssign()` (`:55`). The note-mode listener must survive in-place grid swaps (document-level delegation, as `attachListeners` already does).
- **Mode visibility:** toggle button state (already primary/ghost) plus the placeholder text; new he + en strings.
- **"Just Mine":** Quick Entry is disabled while Just Mine is on (`toggle`, `:1775`); note mode must **not** depend on that guard, because Just Mine is exactly where an ordinary user writes on their own row.
- **Deleting a note:** the chip's × is hidden on read-only grids (`_CalendarRow.cshtml:141`, `showRemove = !isReadOnly && Id > 0`), which is every ordinary user's grid. Carry the note's author id on the chip and show × when the viewer is the row's owner, the note's author, or an editor of the grid. Set `CurrentUserId` on the Chores view model.
- **Server (D2 = B):** in `DeleteTextEntry`, replace the reach check at `:99` with the stated rule — allow if the caller is the entry's row owner, the entry's author (`CreatedByUserId`), or holds an assign-tier grant whose scope covers the row's company; otherwise 403 with the existing `DeleteTextEntry_OwnRowOrManagerOnly` message. `CanReachUserForNoteAsync` is left alone for the add path under D1 = A. (D1 = B would additionally change it, which contains the change to `QuickAddTextEntry` and `DeleteTextEntry`.)
- **Tests:** note-only user is not offered a chore; note round-trip via the existing endpoint; row owner and author can delete, a stranger without assign tier gets 403, an assign-tier user in scope can delete, one out of scope cannot; the × is shown/hidden to match; existing `QuickAddTextEntry` authorization tests untouched.
- **Verify (final):** as an ordinary user, with Quick Entry off, click a cell, type, Enter → note chip appears, survives reload, can be removed by its author; as an assigner with Quick Entry on, a typed line still creates a chore.

## 5. Constraints and process

- **Executable lock (CLAUDE.md §3):** the running `ShiftManager.exe` (pid 128612, :5000) locks the Debug build. Before my first build I will stop and ask you to close it; I will not rebuild while it is running and will not work around a lock. I verify against my own instance on a **copy** of `app.db` so your dev data is untouched; you restart yours afterwards and it migrates (W3).
- **Tests:** `dotnet test` needs **both** xUnit parallelism flags or it reports hundreds of phantom failures; a pass can come from a stale assembly, so every gate records the test **count** against the pre-work baseline.
- **Function-reference gate (CLAUDE.md §1):** before any edit I confirm each referenced function is defined in-file or deliberately global (`window.quickAddChore`, `window.quickAddTextEntry`, `window.FeedbackModal` are exported; the bottom sheet and quick-entry files are IIFEs — I check each edit site).
- **Resources:** every new string goes into both `SharedResources.resx` and `SharedResources.he-IL.resx`; grep a key before adding it (duplicate keys have broken tests before). Chores are "תורנויות" in this UI.
- **Final validation (CLAUDE.md §2.3):** an Opus pass answering "Did we do everything correctly?" before I call it done.
- **Committed, not pushed:** the spec and its implementation plan are committed on branch `feat/chores-calendar-revisions` in `1d6acfb` (a docs-only commit); the implementation follows in later commits on the same branch. Nothing is pushed. Merge to `dev` is pending your decision.

## 6. Falsifiable check for the root cause

Switch the owner company selector to company 4 (or log in as a company-4 user) and open the molecule-1 week: the three chores should appear *before* any fix. If they do not, §3's diagnosis is wrong and I return to investigation.

## 7. Out of scope (deliberately)

Findings from the first analysis that you did not list stay open: realtime never broadcasts live chore changes, a typed chore's title/notes/times are never shown, no chore edit UI, fairness headcount vs roster mismatch, the two legacy chore pages, other tenant-filtered chore readers (reminders, personal timeline, schedule export). Say the word and any of them can be added.
