# Calendar Notes & Excel-Like Editing — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. **Respect the Dependencies field of every task** — a parallel start must never reuse a check that an earlier task replaces (e.g., FND-04 needs P0-07 and P0-09 merged on the feature branch first).

**Goal:** Give every ShiftManager calendar one consistent way to write calendar-local Free Text and multi-author Cell Notes on semantic cells, released in **one go for every desk** (one global emergency switch, no pilot), without changing any scheduling rule or losing legacy notes.

**Architecture:** A new annotation data plane (`CalendarFreeText`, `CalendarCellNote` + revision tables) keyed by a canonical calendar `ScopeKey` (Shifts calendars have a calendar level and one level per tab — PDR-01) and a semantic anchor; annotation edits made in Draft Mode are staged and published with the draft (PDR-05); one scope resolver (Project-bounded), one authorizer (pure per-anchor rules shared by endpoints and view models), one service and `/Api/Calendar/Annotations/*` endpoints; a front-end mode router (Regular / Quick Entry / Free Text), a body-portaled Free Text editor and notes panel that survive grid refreshes, content-free realtime events that patch single cells with server-rendered fragments. Legacy A/B/C stay readable and manageable; their creation paths are switch-gated off. Eleven small fixes (security, privacy, translation) ship **always on** (user decisions 2026-10-16, `04` §9.3 RD-02/RD-09); everything else is behind the switch.

**Tech Stack:** ASP.NET Core 8 Razor Pages, EF Core 9.0.9 + SQLite, SignalR, vanilla JS (IIFE modules, WebOptimizer-minified), xUnit + `SqliteDbContextFixture`, Python Playwright for E2E (plain-Python runner, no pytest).

**Spec:** `C:\Users\katzi\Downloads\ShiftManager_Calendar_Redesign_Product_Spec.md` (Decisions 1–43, AC 1–24). Read with `01_CURRENT_VS_TARGET.md`, `04_GAP_AND_RISK_REGISTER.md` (**§9.2 = product decisions, §9.3 = review decisions — both authoritative**), `05_PROPOSED_ARCHITECTURE.md` (§16 = deliberate spec deviations), `09_REVIEW_RESOLUTIONS.md` (how each finding of the final plan review was resolved).

## Global Constraints
- Branch: work on `notes-excel` or short-lived branches cut from it. **Never push, merge to `dev`/`release`, or force anything without the user's explicit approval.**
- User CLAUDE.md applies verbatim: declare the model per task (each task below names one — "Sonnet" = the default tier of CLAUDE.md §2.1, "Strongest" = §2.3; escalate to the strongest model after two non-converging iterations); verify every function reference exists in-file or is intentionally global (most JS files are IIFEs — expose via `window.X` explicitly and look such globals up **at call time**, never at parse time); executable-lock policy (the user's `bin\Debug` app on :5000 locks Debug builds — build/test with `-c Release` or ask the user to stop it; never kill it); **no workarounds**; deferment transparency with a "Deferred Items" section in every summary.
- Tests: `dotnet test ShiftManager.Tests/ShiftManager.Tests.csproj -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1`. Baseline **2161/2161** at `e02fd55`. **No unexplained drop:** the passing count may fall only by tests a task deliberately rewrites or removes, each named in that task and its commit message (e.g., P0-07, P0-08); otherwise it must grow. Always check the count (a stale assembly can "pass" old tests).
- Browser verification for every UI-affecting task on an **isolated instance with a fresh DB copy** — `powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1` then `python tests\e2e\notes-excel\run_e2e.py` (P0-06; Windows PowerShell 5.1 — `pwsh` is not installed) — never against the user's :5000 app or `app.db`. After JS/CSS changes: stop → republish → start, then confirm a string literal in the served file (`ui.served_literal()`).
- New internal endpoints live under `/Api/Calendar/...` (already whitelisted; CSRF = `X-Requested-With` via `ApiAuthenticationMiddleware`), carry `[Authorize]` + `[IgnoreAntiforgeryToken]`; JS fetches use `credentials: 'same-origin'` and `X-Requested-With: XMLHttpRequest`. Wire format: anchor kinds, modes and resolution choices are **strings** (`05` §6); annotation endpoints use their own `JsonSerializerOptions` with a camelCase `JsonStringEnumConverter` — never a global converter (that would change existing API contracts).
- **Row-id invariant** (every endpoint that receives a row id — note, draft session, staged change, legacy note, assignment): load the row, derive its scope from the row itself, run the scope resolver (not viewable → **404**), and only then the authorizer (→ 403). Ids that do not belong to the given parent are 404 (a `changeId` outside the session inside a commit body → 400, nothing applied); the caller's own draft session that is no longer active → 409 `DRAFT_INACTIVE`.
- Every `IgnoreQueryFilters()` needs a `SECURITY-AUDITED:` comment. Annotation entities are **not** `IBelongsToCompany`.
- Localization: grep the key in both `.resx` files before adding (duplicates break tests); every new UI string goes to `Resources/SharedResources.resx` **and** `SharedResources.he-IL.resx`; JS strings additionally to the allowlist `Pages/Shared/_LocalizationScript.cshtml` (P0-10 adds a test that enforces this). Hebrew "Company" = **דסק**.
- UI rules: no native `alert/confirm/prompt` (use `window.FeedbackModal` / `Toast`); CSS logical properties (RTL); colored backgrounds follow the project contrast rules; no CSP nonce changes; no response headers after `await next()`.
- **CSS cache rule:** CSS changed by this release goes only into files linked directly with `asp-append-version` (new `wwwroot/css/calendar-annotations.css`) or into a page's `@section Styles` — **never** into `calendar.css`/`components.css` (pulled in by `site.css` `@import`, not cache-busted after a deploy — DEF-STALE). Pages without a Styles section (On-Call) get one.
- No new `GrantType` (reuse existing grants). The single switch `FF_CALENDAR_ANNOTATIONS` is **appended** to `Data/SeedData/FeatureFlagSeed.cs` with the existing `FDisabled(...)` helper during development; QA-03 changes that entry to the existing enabled helper `F(...)` (no new helper). Seeding inserts only missing names (`Program.cs:1486-1497`), so the flip only affects databases where the row does not exist yet.
- **Release = one cutover for every desk** (user decision 2026-10-15): no pilot desk, no per-calendar flags, no partial merges to `dev`/`release` — the whole plan merges and ships once, after QA-02/QA-03.
- **Switch coverage (user decision 2026-10-16, `04` §9.3 RD-02):** only these ship **always on** — P0-01 (on-duty notes and tab colors never reach CSS), P0-02, P0-03, P0-04, P0-07, P0-08, P0-09 (incl. the Draft Mode commit authorization and slot stamping), P0-11 (no note text in legacy realtime events or audit rows), and P0-10's fixes for the existing JS translation gaps (RD-09). **Everything else** — every annotation feature, mode router, in-place refreshes (CH-02, OD-02, OV-02), hub-join changes, duty broadcasts, projections (EVT-01..04), legacy details and gating (LEG-01..04) — is behind `IAnnotationFeature`. The one deliberate exception is LEG-05's export section: it appears only when a user has annotations (so it is invisible until the switch has been on) and then ignores the switch, so a rollback never hides stored personal data. With the switch off the app must match the golden baseline **minus the always-on fixes** (the "always-on delta", P0-06 `compare_baseline.py`).
- Do not change scheduling business rules (BusyService, approvals, cancellation, capacity, eligibility). **Draft commit** changes only where the user approved them: P0-09 (commit re-authorization and stamping by the shift type's scope) and FND-07 (annotation pass, 409 `ANNOTATION_CLASHES` — the PDR-05 exception; release note). Do not edit `FinalProductPublish/` (generated).
- Authorization always passes the **target** scope (never the caller's desk, never an all-null scope): on-duty by the target user's desk (P0-07), shifts by the shift type's scope including area-wide types (P0-09, RD-03), annotations through the Project-bounded resolver first (FND-01). Project-scoped grants and unscoped `AdminAccess` in existing (non-annotation) write paths are an **accepted limitation** for this release (DEF-PRJ, RD-04).
- Limits (PDR-08, decided): Free Text ≤ **1000**, Cell Note ≤ **2000** characters after normalization. Annotation dates: `2000-01-01 ≤ date ≤ today+2y` (today from an injected `TimeProvider`), past allowed (Decision 42). `GET Range` spans ≤ 62 days.
- **All 16 PDRs were decided on 2026-10-15** (`04` §9.2) and the review decisions on 2026-10-16 (`04` §9.3); no task is gated and no expected result is left open. Where a task mentions a PDR or RD, apply the decision recorded there.

## Review Focus
1. **Two managers save the same anchor seconds apart** with a stale `baseVersion` → 409, both texts preserved, explicit resolution; a writer's own realtime echo never shows "changed elsewhere" (FND-03, FND-05, UI-03).
2. **A live refresh or page reload while an editor or a Quick Entry input is open** → typed text, caret and focus survive; the refresh is applied after close; realtime survives a cancelled navigation (UI-03, CH-02, OD-02, OV-02).
3. **Shared null-job-type shift rows, mirrored person rows and tabs** → an annotation lands on the anchor of the calendar **and level (All or tab)** being viewed, never duplicated or leaked to the other job type or another tab; the other level shows it read-only; rows that render on every tab (HOME/OFFLINE/shared) stay annotatable (FND-01 per-tab parity test, SH-01/SH-02, NT-41/42).
4. **Touchscreen laptops (`maxTouchPoints>0`) used with a mouse** → routing by `pointerType` in every mode (UI-01, UI-05).
5. **Hebrew RTL with long multiline text in 100 px / 60 px columns** → two-line clamp, expand popover, Tab follows reading direction (UI-02/UI-03).
6. **Security fixes in every path, including Draft Mode and REST** → P0-07/P0-08/P0-09 writer inventories, each with a test; persona regression diff shows only the intended cells changed.

---

## Phase map and dependencies

```
Phase 0  P0-10 test infra   P0-06 E2E harness + golden baseline   P0-05 global switch
         P0-01 P0-02 P0-03 P0-04 P0-11 (always-on fixes)
         P0-08 API keys (migrations 1-2) ──► P0-07 on-duty scope        P0-09 shift-assign scope (live, Draft Mode, /Assignments/Manage)
            │                                  │                          │
Phase 1  FND-01 identity ──► FND-02 schema (migration 3) ──► FND-03 service ──► FND-05 API+realtime ──► FND-07 draft staging
            └──────────────► FND-04 authorizer (needs P0-07, P0-09) ──────┘          FND-06 mode pref
Phase 2  UI-01 modes ─► UI-02 render ─► UI-03 Free Text editor ─► UI-04 Cell Notes ─► UI-05 touch/a11y ─► UI-06 draft UI
            (built and browser-tested first on Shifts By Shift)
Phase 3  SH-01 ─► SH-02 ─► SH-03 │ CH-01 ─► CH-02 │ OD-01 ─► OD-02 │ OV-01 ─► OV-02 │ EVT-03 ─► TM-01
Phase 4  EVT-01 ─┐  EVT-04 ─► EVT-02
Phase 5  LEG-01 │ LEG-02 (after TM-01) │ LEG-03 │ LEG-04 │ LEG-05
Phase 6  QA-01 ─► QA-02 ─► QA-03
```

Shared foundations: FND-01..07 and UI-01..06. Vertical slices: each SH/CH/OD/OV/TM task is demonstrable alone once the foundations exist. Calendars are **built** one at a time on the feature branch, but nothing is merged or released piecemeal: the whole plan ships in **one release for every desk** (QA-03). Phase gates are development milestones, not release stages. Migrations are created in this order only: P0-08 (`ApiKeyOwnerHashOnly`, then the VACUUM-only `ApiKeyVacuum`) before FND-02 (`AddCalendarAnnotations`) — they regenerate the EF model snapshot in turn.

### Phase completion gates
| Phase | Gate (all must hold) |
|---|---|
| 0 | Each fix has a failing-then-passing test; the security fixes re-run the BV-12/BV-13 probes (403; the Owner rows recorded as the accepted DEF-PRJ limitation) and the persona regression diff against `baseline/personas_e02fd55.json` changes only the intended cells; full suite green under the count rule; harness smoke proves it writes and reads the instance's own DB; golden baseline captured at `e02fd55`; screenshots before/after |
| 1 | All three migrations apply on a fresh DB copy (`ServerBootSmokeTests` + isolated runner); service/authorizer/validator/API and draft-staging tests green (existing draft tests unchanged in substance); with the switch off, `compare_baseline.py` shows only the always-on delta |
| 2 | On Shifts By Shift with the switch on: modes, Free Text editing, notes panel, draft staging UI, refresh survival (editor **and** Quick Entry input), touch, keyboard, RTL pass their browser tests; with the switch off `compare_baseline.py` shows only the always-on delta (this off-path is the rollback guarantee and is re-checked at every later gate) |
| 3 | Per calendar: its AC rows in `07_ACCEPTANCE_TEST_MATRIX.md` pass in two concurrent sessions; legacy creation refused only while the switch is on; switch-off diff = always-on delta |
| 4 | Projection ACs (9, 10, 11) pass, including pending-leave, other-molecule and cross-desk Team checks and their negative tests; switch-off diff = always-on delta |
| 5 | Legacy ACs (20, 21, 22) and notification AC 19 pass; export coverage per PDR-07 in place; switch-off diff = always-on delta |
| 6 | Full matrix executed with evidence on the whole feature; **synthetic-data release rehearsal** passed (backup → migrations timed → matrix → performance thresholds → switch-off rollback incl. staged drafts and open editors → restore drill → redeploy-rollback drill → switch on); only then the on-site staging checklist; Opus final validation answers "Did we do everything correctly?" with no open S1/S2 |

---
## Phase 0 — Safety prerequisites, test infrastructure, security fixes (no redesign UI)

> P0-01..04, P0-07..09, P0-11 and P0-10's translation-gap fixes are the **always-on set** (`04` §9.3 RD-02, RD-09): they are not behind the switch, their rollback is a revert (or redeploy), and the switch-off baseline is "golden baseline minus these fixes".

### P0-01 — On-duty notes and tab colors never reach CSS (always on)
- **Objective:** close the verified CSS-injection path (DEF-E) before duty details start displaying notes, and the same class on calendar tabs (SEC-09 / DEF-TABCSS, RD-02 item 10).
- **Model:** Sonnet — localized, test-first.
- **Current state:** `Pages/Calendar/OnCall.cshtml.cs:572` sets `Role = o.Notes`; `_CalendarRow.cshtml:113-114` emits `style="--_role-color: {Role}"`. BV-04: notes `red; outline: 4px dashed …` rendered a dashed outline. Writers: the internal endpoint, REST v1 and archive import (BV-14, BV-18). `Pages/Calendar/Shifts.cshtml:327` writes `style="background:@t.Color"` without validation; the only UI writer, the Tabs admin page, already sanitizes with the existing `ColorUtilities.SanitizeHexColor` on create and rename (`Pages/Admin/Organization/Tabs/Index.cshtml.cs:187-188, 220-221`), but `ShiftTabService.CreateAsync`/`RenameAsync` themselves store any trimmed string (`Services/ShiftTabService.cs:56, :85`) — values stored before that sanitization or by a future caller reach CSS. The strict `#RRGGBB` helper already exists: `Services/ColorUtilities.cs:18`.
- **Target state:** on-call chips never carry notes in `style` or `data-role-color`; `--_role-color` and the tab dot background are emitted only for strict `#RRGGBB` values (defense in depth); `ShiftTabService.CreateAsync`/`RenameAsync` apply the same sanitizer as the admin page (invalid → no color — the page's behavior is unchanged); chip and tab appearance unchanged for valid values and token roles (`chore`, `duty`, `text-entry`, `overview-note`, `shift` keep their CSS selectors at `calendar.css:4506-4663`).
- **Relevant code:** `OnCall.cshtml.cs` `BuildCellsForDutyType` (`:551-611`); `_CalendarRow.cshtml:113-114,162-176`; `Shifts.cshtml:327`; `Services/ShiftTabService.cs:33-90`; `Services/ColorUtilities.cs` (reuse — no new hex regex); `Pages/Admin/Organization/Tabs/Index.cshtml.cs:174-221`.
- **Proposed approach:** reuse `ColorUtilities.SanitizeHexColor`; new static helper `ViewComponents/ExcelCalendarChipStyle.cs` — `public static string? SafeRoleColorStyle(string? role)` (null or `"--_role-color: #RRGGBB"`, built on `ColorUtilities.SanitizeHexColor`); set `Role = null` for on-call chips (notes are normally null → identical look); `_CalendarRow.cshtml` computes `assignStyle` through `SafeRoleColorStyle`; `data-role-color` only for token roles; the tab dot renders `style` only when `ColorUtilities.SanitizeHexColor(t.Color)` is non-null; `ShiftTabService` calls the same sanitizer.
- **Interfaces:** Produces `ExcelCalendarChipStyle.SafeRoleColorStyle(string?)`; consumes the existing `ColorUtilities.SanitizeHexColor(string?)` (also used by UI-02 for tab dots on inherited lines).
- **Dependencies:** P0-10 (render test helper) for the partial test; the helper tests need nothing.
- **Steps:**
  - [ ] `ShiftManager.Tests/UnitTests/ViewComponents/ExcelCalendarChipStyleTests.cs`: hex → style; `"red; outline:…"` → null; `"chore"` → null; null → null; `"#12345"`/`"#1234567"` → null.
  - [ ] `UnitTests/Pages/OnCallDutyChipTests.cs`: `BuildCellsForDutyType` with `Notes="x; y"` → chip `Role` null.
  - [ ] `UnitTests/Services/ShiftTabColorSanitizeTests.cs`: `CreateAsync`/`RenameAsync` with `"red;x"` → stored as null; `"#A1B2C3"` stored.
  - [ ] `UnitTests/ViewComponents/CalendarRowChipStyleRenderTests.cs` (P0-10 renderer): a chip with role `"red; outline:…"` renders no `style`.
  - [ ] Run (fail) → implement → run (pass) → full suite.
  - [ ] E2E `tests/e2e/notes-excel/test_p0_01_css_injection.py`: on-duty with CSS-like notes via `POST /Api/Calendar/QuickAddOnDuty` (accepts `notes`) → chip `style` has no `outline`, computed `outline-style` `none`; a tab whose DB color is `red;outline:4px dashed` (DB fixture writer, test DB only) → tab dot has no inline style; delete fixtures.
  - [ ] Commit `fix(calendar): on-duty notes and tab colors never reach inline CSS`.
- **Happy path:** an on-duty with notes renders the normal chip; notes are not visible on the grid (they appear in EVT-04 details); valid tab colors unchanged.
- **Sad paths:** notes containing `;`, `}`, `url(`, quotes, Hebrew; null notes; custom duty types with a valid hex row color (unaffected); legacy non-hex tab colors already stored (render without color, no error).
- **Automated tests:** the four classes above.
- **Browser tests:** E2E above + screenshot compare of chore/text-entry/overview-note chips on Chores and By Person and of the tab strip.
- **Winning criteria:** injected declarations never reach `style`; computed styles of all chip types and valid tab dots unchanged.
- **Regression risks:** chips relying on non-hex named colors (none found; ShiftType `RowColor` is hex); existing tabs with non-hex colors lose their dot color (render default — release note if any exist in the rehearsal data).
- **Switch / rollback:** always on; revert the commit (no data change).
- **Evidence:** test output; before/after screenshots of the same seeded on-duty and tab.
- **Status/blockers:** none.

### P0-02 — On-Call Quick Entry offers and accepts only people on duty rows (always on)
- **Objective:** remove the verified wrong-assignee path (DEF-B1, S1).
- **Model:** Sonnet.
- **Current state:** on `dutytype-` rows `selectItem` sends `item.id` of any item as `assigneeId` (`calendar-quick-entry.js:1542-1544`); On-Call loads duty types into the same dropdown (`OnCall.cshtml:254`) and users load as type `shift` (no `data-item-type`, `:246`). BV-04b assigned user 1 as Hakam.
- **Target state:** the dropdown on a duty row lists only users; any non-user item reaching `selectItem` on a duty row is refused with a hint and no request is sent.
- **Relevant code:** `wwwroot/js/calendar-quick-entry.js` (`loadItems` `:481-546`, `filterAndGroup` `:565-612`, `selectItem` `:1410-1570`, slash commands `:41-46`, help `:2094-2170`); `Pages/Calendar/OnCall.cshtml:244-259`.
- **Proposed approach:** (1) `data-item-type="user"` on `#assigneeSelect-oncall` so `getCurrentMode()` treats the duty row like a By-Shift slot; (2) stop rendering `#dutyTypeSelect-quickentry` on On-Call (it only feeds `/duty`, meaningless on a duty row); (3) in `selectItem`, for `rowId` starting `dutytype-`, require `item.type === 'user'` else `closeInput()` + toast; (4) update the On-Call line of the help modal (EN+HE).
- **Interfaces:** none new (internal IIFE).
- **Dependencies:** P0-06.
- **Steps:**
  - [ ] E2E `test_p0_02_oncall_qe_people_only.py` (fails today): On-Call, QE on, Hakam cell, type "Lead" → no item under a "Day Shifts" header; picking any listed item → request `assigneeId` is a user id present in `#assigneeSelect-oncall`.
  - [ ] Implement (1)–(4); stop → republish → start; `served_literal()` of the new toast key.
  - [ ] E2E passes LTR and RTL; the B5-on-On-Call scenario unchanged.
  - [ ] Commit `fix(quick-entry): on-call duty rows offer and accept only people`.
- **Happy path:** type a person's name on a duty row → that person assigned to that duty type.
- **Sad paths:** typing a duty-type name → no duty items; Hebrew final letters; empty query; officer-rank requirement → server error shown unchanged.
- **Automated tests:** E2E only (the repo has no JS unit framework; `04` DEF-B1's "JS unit" column is superseded).
- **Browser tests:** as above, LTR and RTL.
- **Winning criteria:** the BV-04b scenario can no longer create an assignment for a non-chosen user.
- **Regression risks:** `/duty` slash command disappears on On-Call (intended); By User (Shifts) `/duty` unaffected.
- **Switch / rollback:** always on; revert.
- **Evidence:** request log showing correct `assigneeId`; screenshot of the people-only dropdown.
- **Status/blockers:** none.

### P0-03 — Quick Entry Tab never commits an auto-selected fallback (always on)
- **Objective:** stop silent calendar-wide day notes (DEF-B5b, S1) — required before SH-03 reroutes "Add day note".
- **Model:** Sonnet.
- **Current state:** `updateDropdown` auto-selects the day-note option when nothing else matches (`:889`); Tab commits whenever `selectedIndex >= 0` (`:1368-1374`). BV-04 created "zzqq unmatched" on each run.
- **Target state:** Tab commits only an item the user explicitly navigated to (arrow keys / hover); otherwise Tab behaves as "advance" (DEF-B5a discard stays — separate ticket). Enter's "commit top match" unchanged.
- **Relevant code:** `calendar-quick-entry.js` `moveSelection` (`:1013-1045`), `updateDropdown` (`:666-932`), `handleKeydown` Tab branch (`:1364-1377`).
- **Proposed approach:** module flag `selectionIsExplicit` set in `moveSelection` and on item `mouseenter`, reset in `updateDropdown`/`closeInput`; the Tab branch checks it.
- **Interfaces:** none new.
- **Dependencies:** P0-06.
- **Steps:** [ ] E2E `test_p0_03_qe_tab_no_autocommit.py` (Shifts By Shift, unmatched text + Tab → zero POSTs, no new `CalendarDayNotes` row; Hebrew "יום בים" + Tab → zero POSTs — DEF-HEQE path) fails → [ ] implement → [ ] passes; arrow-down + Tab still commits → [ ] commit `fix(quick-entry): Tab commits only an explicitly selected item`.
- **Happy path:** arrow to a user + Tab → assigned and moves on.
- **Sad paths:** IME composition (existing guard), slash palette, chore title mode.
- **Automated tests:** E2E only.
- **Browser tests:** above, LTR and RTL.
- **Winning criteria:** no request on Tab without explicit selection (network log).
- **Regression risks:** users who relied on Tab-to-commit-top-match (none documented; help text says Tab moves).
- **Switch / rollback:** always on; revert.
- **Evidence:** network log + DB count before/after.
- **Status/blockers:** none.

### P0-04 — Overview legacy note (C) is always visible and safely editable (always on)
- **Objective:** remove the verified data-loss path (DEF-HC) and its satellites (Delete always visible, "⋮⋮" glyph, native `confirm`).
- **Model:** Sonnet.
- **Current state:** `_CalendarRow.cshtml:273-276` renders `cell.Note` only when no chips; the editor reads the text from that hidden element (`Overview.cshtml:399`) and opens blank; saving replaces the hidden note; `#deleteNoteBtn[hidden]` is overridden by `.btn{display:flex}`; name read from `.excel-calendar__row-label` (includes grip); delete uses `confirm()` (`:378`). BV-07b.
- **Target state:** a C note is visible in its Overview cell even with chips (compact, 2-line clamp, legacy style); the editor is pre-filled from server data; Delete shows only when a note exists; FeedbackModal confirmation; clean name. Team's own-desk view shows C behind chips too (same partial).
- **Relevant code:** `OverviewCalendarBuilder.cs:399-403` (`cell.Note`), `_CalendarRow.cshtml:272-276`, `Overview.cshtml:166-194,311-414` (modal + script).
- **Proposed approach:** render `cell.Note` in an independent `@if` after the chips; `data-legacy-overview-note="@cell.Note"` on the `<td>` only on Overview (view-model flag `ExcelCalendarTableViewModel.RenderNoteAttribute`); editor reads `cell.dataset.legacyOverviewNote`; CSS (`#noteModal [hidden]{display:none !important}` in Overview; the compact note clamp in **both Overview's and Team's `@section Styles`** — Team renders the same partial, `Team.cshtml:283`) (CSS cache rule — not `calendar.css`); name from `.excel-calendar__row-label-name`; `await window.FeedbackModal.confirm('warning', { message })`.
- **Interfaces:** `ExcelCalendarTableViewModel.RenderNoteAttribute` (bool, default false).
- **Dependencies:** P0-06, P0-10.
- **Steps:** [ ] render test `UnitTests/ViewComponents/CalendarRowNoteRenderingTests.cs` (P0-10 renderer: cell with assignment + Note renders `.excel-calendar__note`; attribute only when the flag is set) fails → implement → passes; [ ] E2E `test_p0_04_overview_legacy_note.py`: create C on a cell with a HOME chip (seed via QE "day at"), note text visible; reopen editor → textarea contains it, Delete visible; empty cell → Delete hidden; delete via FeedbackModal; no `window.confirm` call (instrumented); [ ] commit `fix(overview): legacy notes stay visible and editable behind chips`.
- **Happy path:** user sees the note under a shift chip, edits it, saves.
- **Sad paths:** very long note (clamp), RTL, note with `<script>` text (encoded), empty save = delete (existing semantics), many chips.
- **Automated tests:** render test above.
- **Browser tests:** E2E above, LTR/RTL; warm-cache check that the new styles load without a hard refresh.
- **Winning criteria:** BV-07b sequence no longer loses data; no `confirm()` call (grep + instrumented E2E).
- **Regression risks:** taller Overview cells; print layout (`calendar-print.js`).
- **Switch / rollback:** always on; revert.
- **Evidence:** before/after screenshots of the same cell; DB text unchanged after reopen+cancel.
- **Status/blockers:** none. (LEG-02 later restyles this as Legacy Note details when the switch is on.)

### P0-05 — One global emergency switch (one-go release; no pilot, no per-calendar flags)
- **Objective:** the whole redesign is released at once for every desk; a single global switch keeps unfinished work dark during development and is the emergency rollback after release.
- **Model:** Sonnet.
- **Current state:** no flags for this work; `FeatureFlagService` resolves User+Company → Company → Global with a 1-minute cache and a 5-minute warm cache, invalidated only in the process that saves (`Services/FeatureFlagService.cs:25-26, 44-54, 162-164`); seeding is idempotent by name and inserts only missing rows (`Program.cs:1486-1497`); helpers `FDisabled(...)` (`Data/SeedData/FeatureFlagSeed.cs:139`) and `F(...)` (enabled, `:150-162`) exist.
- **Target state:** one flag `FF_CALENDAR_ANNOTATIONS`, appended with `FDisabled(...)`; `IAnnotationFeature.IsEnabledAsync()` reads it **globally** (user/desk override rows ignored, so desks never split); every switch-gated task calls `IAnnotationFeature` (server) and reads `AnnotationConfig.Enabled` (client) — never the flag name directly.
- **Relevant code:** `Data/SeedData/FeatureFlagSeed.cs` (append to `Flags` and `GetFeatureFlags()`), `Services/FeatureFlagService.cs` (`IsEnabledAsync(flagName)` without user/company = global), DI in `Program.cs`, `Pages/Owner/FeatureFlags.cshtml(.cs)` (toggle UI used by the harness and by the release owner).
- **Proposed approach:** thin `AnnotationFeature : IAnnotationFeature` over `IFeatureFlagService` global resolution; no new caching. Document the propagation: the process that saves the flag sees the change at once; other processes (web garden) within ≤ 5 minutes — production runs one in-process worker (verify in QA-03).
- **Interfaces:** Produces `public interface IAnnotationFeature { Task<bool> IsEnabledAsync(); }`.
- **Dependencies:** none.
- **Steps:** [ ] `UnitTests/Services/Annotations/AnnotationFeatureTests.cs` (global off → false; global on → true; a company or user override row does **not** change the result) → [ ] `UnitTests/Data/FeatureFlagSeedAnnotationTests.cs` (flag exists, disabled during development) → [ ] implement → [ ] commit `feat(annotations): global emergency switch (dark during development)`.
- **Happy path:** switch on → every calendar shows the redesign for every user; switch off → behavior equals the golden baseline minus the always-on fixes.
- **Sad paths:** an older DB without the row → appended at startup; a stale company/user override row is ignored.
- **Automated tests:** the two classes above.
- **Browser tests:** none (P0-06 `set_switch` exercises the Owner page).
- **Winning criteria:** exactly one flag; global read; the seed default changes only in QA-03 (to `F(...)`).
- **Regression risks:** none (unused until later tasks).
- **Switch / rollback:** this is the switch.
- **Evidence:** test output; Feature Flags page screenshot.
- **Status/blockers:** none.

### P0-06 — Isolated E2E harness, fixtures and golden baseline
- **Objective:** make every browser test repeatable on this machine without touching the user's app or data, assert against the right database, and give the switch-off rollback guarantee a measurable baseline.
- **Model:** Sonnet.
- **Current state:** research scripts live in `docs/notes-excel/evidence/scripts/` and `evidence/round2/scripts/`; `bv_common.py` **hard-codes the research DB copy in the session scratchpad** (that file still exists — porting it as-is would make every "no new rows" assertion read a stale DB); the mail sink and instance starter exist only in the research scratchpad; scripts use fixed dates (2026-11-01, -08, -15) that will be in the past during implementation; `pwsh` and `pytest` are **not installed** (Windows PowerShell 5.1 and Playwright are); `tests/visual/` holds one JS spec.
- **Target state:** `tests/e2e/notes-excel/` containing:
  - **Frozen source snapshot:** `snapshot.ps1` makes one SQLite online backup of the dev `app.db` (`mode=ro`) to `%TEMP%\sm-notes-src\app_<yyyyMMdd>.db` and records its SHA-256 in `baseline/source_snapshot.json`; every run copies from this snapshot (never from the live dev DB), every golden file stores the hash, and `compare_baseline.py` refuses to compare across different hashes. Re-capturing = a new snapshot **and** new goldens, explicitly. The snapshot already contains the dev seed accounts, so Production-mode runs (below) have personas without re-seeding.
  - `run_isolated.ps1` (Windows PowerShell 5.1: `powershell -ExecutionPolicy Bypass -File …`) with modes:
    - `-Build <sha>` — default the current checkout → `%TEMP%\sm-notes-pub`; another commit (e.g. `e02fd55`) is checked out with `git worktree add %TEMP%\sm-notes-wt\<sha> <sha>` (a separate read-only checkout — the working tree is never touched) and published to `%TEMP%\sm-notes-pub-<sha>`;
    - `-KeepDb` — restart on the existing copy (no new copy); `-CopyOnly` — make the fresh copy and stop without starting; `-SourceDb <path>` — default the frozen snapshot;
    - `-Environment Development|Production` — default Development for feature tests; **Production** for release-state steps (no dev seeders — `BulkTestUserSeed.cs:568-570`; `EnableHttpsRedirection=false` for local HTTP, `Program.cs:1875`). In **every** mode the runner generates one per-run secret `SM_HMAC_SECRET` and passes it as `ApiKeyHmacSecret` (Production refuses to start without it — `Program.cs:2116-2121`); the data generator hashes the API keys it creates with the same secret (`ApiAuthenticationMiddleware.HashApiKey`, `:415-425`), so keys authenticate in Development and Production runs alike (the frozen snapshot holds no API keys — the dev DB has none); `-Mail` — mail-sink overrides `Email__Enabled/ApiUrl/ApiKey/FromAddress`.
    - Steps: (1) find a process **LISTENING on exactly `127.0.0.1:5199`** (`Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort 5199 -State Listen`), verify its executable is `ShiftManager.exe` under a `%TEMP%\sm-notes-pub*` folder, stop it by PID (never by image name; abort and report otherwise); (2) only then publish the selected build (never into a running instance's folder — CLAUDE.md §3); (3) unless `-KeepDb`, a fresh copy from the source with the online-backup API to `%TEMP%\sm-notes-db\app.db`, deleting stale `-wal`/`-shm`; stop here if `-CopyOnly`; (4) start the **apphost** `ShiftManager.exe` from the publish folder on `127.0.0.1:5199` with `ASPNETCORE_ENVIRONMENT`, `ConnectionStrings__Default`, `Backup__Directory` (+ the Production/mail overrides); (5) wait for `/Auth/Login` 200 (timeout 180 s, the elapsed time recorded); (6) write `%TEMP%\sm-notes-env.json` with `SM_BASE`, `SM_DB`, `SM_EVID`, PID, build sha, environment and the exact connection string.
  - `stop_isolated.ps1` (same LISTENING + path check; also removes stale worktrees on request).
  - `common.py`: reads `sm-notes-env.json` / env vars; **fails if `SM_DB` differs from the connection string the instance was started with**; redaction of tokens/passwords in captured bodies; evidence folder per run.
  - `db.py`: read helpers (`mode=ro`) and `fixture_write()` for test-only DB fixtures (e.g., F notes, legacy tab colors, chores stamped for another molecule) that **refuses any path outside `%TEMP%\sm-notes-db`** and labels rows `QA-`.
  - `ui.py`: login, persona helper, lazy-row reveal, **SearchableSelect driver** (real click → type → option click), Quick Entry helpers, `served_literal(path, text)`, condition waits only (`wait_for_function`, network/SignalR signals — no fixed sleeps), the **reload rule** (Overview/On-Call/Chores reload themselves on live events while the switch is off: run API calls from the Shifts page and listeners from `/My`).
  - `mail_sink.py` (moved from the research scratchpad) and `set_switch.py` (Owner → Feature Flags page; saving invalidates the flag cache in the same process — `FeatureFlagService.cs:162-164` — so **no restart** is needed or allowed (a restart would lose the DB unless `-KeepDb`); it then polls a calendar page until `<html data-calendar-modes>` shows the expected state and records the time to effect for RT-13).
  - `fixtures/make_second_tenant.py` (from `bv13a_project2_create.py`, through the admin UI), `fixtures/bv11_fixtures.py` (ported, relative dates) and `fixtures/make_dense_data.py` — synthetic data on a **stopped** isolated copy, in two stages: `--stage pre` (data that exists before the release: users, desks, shift/chore/duty assignments, time off, legacy A/B/C, drafts — on the `e02fd55` schema) and `--stage post` (annotations, revisions and staged draft changes — on the migrated schema). Profiles in `fixtures/sizes.json`, documented defaults: **`dense`** = 1 molecule × 3 job types, 200 rows, 2 weeks; `post`: Free Text on 50 % of cells (avg. 120 characters), 3 Cell Notes on 30 %, legacy A/B/C on 10 %. **`rehearsal`** = 1 Project, 3 areas, 12 molecules, 60 desks, 3,000 users, 26 weeks of shifts/chores/duties at normal staffing, time off for 10 % of users per week, 2,000 A + 5,000 B + 5,000 C legacy notes, 100 active API keys (incl. some without a request row), 50 open drafts; `post`: 20,000 Free Texts, 30,000 Cell Notes. The user may override the sizes with the counts from `fixtures/site_counts.sql` (QA-03).
  - **Baselines at `e02fd55`** (FX-6 note: the golden build is the branch tip `ne/p0-arc-e02fd55` = `e02fd55` + the P0-ARC archive fixes, run with `run_isolated.ps1 -Build <that exact sha>`; plain `e02fd55` is refused (R22/R39) and the harness README and `baselines.py` are authoritative; originally: all with `run_isolated.ps1 -Build e02fd55`, the frozen snapshot and **relative dates** — first clean future week computed at run time; normalized: ids, dates, timestamps → placeholders; each stores the snapshot hash): `golden_e02fd55.json` (BV-01..BV-08-equivalent recon) with `compare_baseline.py` (prints only differences not listed in `baseline/always_on_delta.json`, filled by P0-01..04, P0-07..09, P0-11 and P0-10's translation fixes); `personas_e02fd55.json` (ported `bv11_fixtures.py` + `bv11_persona.py`) — the persona regression diff of P0-07/P0-09/QA-01 compares against this file, never the research JSON; `outputs_e02fd55/` (ICS feed, archive export, REST v1 chore/on-duty GETs, an import of a handmade file into a fresh copy with a DB diff, personal-data export) for RT-11; `axe_e02fd55.json` (per-view violations); `perf_e02fd55.json` (05 §14 procedure — the old build measured on a copy of the same post-migration `dense` file, which it runs on while ignoring the new tables).
  - `run_e2e.py`: plain-Python runner (no pytest): a **preflight** first proves the DB wiring (writes one `QA-` row through an existing API, finds it in `SM_DB`, removes it) and aborts on failure; then discovers `test_*.py` (each exposes `run(ctx)`), with `--only <glob>` and `--tag <name>` subsets; writes a JSON summary to `SM_EVID`; exits non-zero on failure.
  - `lib/axe.min.js` (local copy of axe-core 4.10.2 — the app CSP blocks CDNs; inject with `bypass_csp=True` in the test context only).
  - `README.md` (PowerShell 5.1 commands; Git Bash needs `MSYS_NO_PATHCONV=1` for `/paths`; heredocs with quotes break — write scripts as files; personas without passwords; password via `SM_TEST_PWD`).
- **Relevant code:** `docs/notes-excel/evidence/scripts/*.py`, `evidence/round2/scripts/*.py`; `Program.cs` honours `ConnectionStrings__Default` (`:138`) and `Backup__Directory`.
- **Proposed approach:** port the research helpers, replacing every hard-coded path with `common.py` configuration; the smoke test proves the DB wiring end to end.
- **Interfaces:** Produces the harness modules above; consumed by every browser test.
- **Dependencies:** none.
- **Steps:**
  - [ ] Create the folder, scripts and README.
  - [ ] `snapshot.ps1` → frozen snapshot + hash.
  - [ ] `test_smoke_recon.py`: login, BV-01-equivalent recon (the preflight has already proven the DB wiring).
  - [ ] Capture every `e02fd55` baseline above; `compare_baseline.py` of the same build → no differences.
  - [ ] Port `bv11_fixtures.py`, `bv11_persona.py`, `bv12_aes_probe.py`, `bv13d_isolation.py`, `bv08_perf.py` (asserted thresholds, 05 §14 procedure), `bv21_a11y.py` (local axe) as harness tests, all with relative dates.
  - [ ] Prove each runner mode once: `-Build e02fd55`, `-KeepDb`, `-CopyOnly`, `-Environment Production`.
  - [ ] Commit `test(e2e): isolated notes-excel harness and golden baseline`.
- **Happy path:** a fresh session runs `run_isolated.ps1`, then `python tests\e2e\notes-excel\run_e2e.py`, and the smoke test is green.
- **Sad paths:** port 5199 held by a process outside `%TEMP%\sm-notes-pub` → report its PID and stop (never kill it); DB copy fails → abort; login fails → clear message, no retry loop; `SM_DB` mismatch → abort before any test.
- **Automated tests:** n/a (test infrastructure).
- **Browser tests:** smoke + baseline capture/compare.
- **Winning criteria:** smoke green; baseline captured and self-compare clean; no hard-coded research paths (grep `scratchpad` → 0 hits).
- **Regression risks:** none (test-only).
- **Switch / rollback:** n/a; delete the folder.
- **Evidence:** smoke output; golden baseline file.
- **Status/blockers:** none (Python + Playwright present; pytest deliberately not required).

### P0-07 — On-duty writes scoped to the target person (DEF-ODX, always on)
- **Objective:** only people allowed to edit on-call **for the target person** can create, change or delete that person's duties — through every writer, including REST, Draft Mode, the legacy public page and the rotation service. Today anyone holding one of four grants anywhere can, across areas and Projects (BV-13). User decision 2026-10-15.
- **Model:** Strongest — multi-file security change with grant-cascade semantics.
- **Current state:** `OnDutyService.CanUserManageOnDutyAsync(int userId)` (`Services/OnDutyService.cs:145-154`) is an unscoped `HasGrantAsync` over AssignHakamDuties, AssignKatzinDuties, ManageOnDuty and EditOnCallCalendar. **Writer inventory** (every path that writes `OnDuties`):
  1. `OnDutyService.CreateForActorAsync` (gate near `:296`) — used by `QuickAddOnDuty` (`Pages/Api/Calendar/QuickAddOnDuty.cshtml.cs:150`), `DraftDutyService` commit (`:142`) and `Pages/Public/OnDuty.cshtml.cs:196`.
  2. `OnDutyService.CancelForActorAsync` (cancel checks `:415-431`, unscoped ManageOnDuty/EditOnCallCalendar at `:417-418`; old method at `:427`) — used by `DeleteOnDuty` (`:82`), `DraftDutyService` commit (`:157`) and `Pages/Public/OnDuty.cshtml.cs:268`.
  3. `Pages/Public/OnDuty.cshtml.cs:152-290` — live POST handlers on an `[AllowAnonymous]` page class (`:16`; handlers require login; only GETs are redirected, `Program.cs:2145-2147`).
  4. `Pages/Calendar/OnCall.cshtml.cs:883` — draft entry gate with a client-supplied, nullable `AreaId` (`:948`); the draft staging handlers (`OnCall.cshtml.cs:891-909`, ownership check only); `DraftDutyService.cs:123` — the commit-time `AuthorizeCellAsync`.
  7. Owner-only maintenance writers: archive import `ImportService.ImportOnDutyAsync` (`ImportService.cs:878-995`) and `PurgeService` (`:372-385`), both behind `Grant:SystemConfiguration` (`Pages/Owner/DataLifecycle.cshtml.cs:18`) — out of scope as Owner tools under RD-04 (listed so the inventory is complete).
  5. REST: `Services/Api/OnDutyApiService.cs` `CreateOnDutyAsync` (`:124`), `UpdateOnDutyAsync` (`:190`), `DeleteOnDutyAsync` (`:227`) — **no actor authorization at all**; `Controllers/Api/V1/OnDutyController.cs` PATCH `UpdateOnDuty` (`:265-316`) reads no actor claim.
  6. `Services/DutyRotationService.cs:315-325` — writes rows behind only the page policy `Grant:ManageOnDuty` (`Pages/Admin/DutyRotation/Index.cshtml.cs:16`).
  The On-Call page `CanEdit` is unscoped (`OnCall.cshtml.cs:177-180`); `OnDuty` has no tenant column (`ImportService.cs:878`). Verified: Project-2 manager created duties for a Project-1 user (200 ×3); Project-1 admin deleted a Project-2 user's duty (BV-13d/e).
- **Target state:** one rule in one place — `CanManageDutyForUserAsync(actorUserId, targetUserId)`: resolve the target's home desk; true iff the actor holds AdminAccess, or one of the four grants via `HasGrantWithScopeAsync(actor, grant, companyId: targetDesk, targetUserId: targetUserId)` (the hierarchy lookup cascades company-, molecule- and area-scoped grants — e.g., Assigners hold EditOnCallCalendar at SameAsRole, i.e. their desk, `RoleTemplateSeed.cs:974`, and keep managing that desk's people; passing `targetUserId` lets a self-scoped grant cover only the holder's own duties — `Services/GrantService.cs:133-135, 182-189`); target without a desk → false (never an all-null scope). Every writer above calls it (REST with the actor from the `UserId` claim, which P0-08 makes the key owner; PATCH gains the actor; rotation per queued user; draft staging **and** commit re-authorization per cell). Page rule `CanEditOnCallAreaAsync(actor, areaId)`: AdminAccess, or one of the four grants whose scope covers the area or any molecule/desk inside it — computed over the actor's grant rows **excluding self-scoped (all-null) grants** (`GetAccessibleAreaIdsForGrantAsync` would map those to the holder's own molecule/area, `GrantService.cs:505-509`; a self-scoped grant covers only the holder's own duties through the per-target rule; no role template seeds one, `RoleTemplateSeed.cs:966-978`); no area selected ("all areas") → read-only unless AdminAccess; draft entry requires an area the actor can edit (AdminAccess may enter without one, as today). The assignee picker lists only users the actor may manage (server-filtered with the same rule), and each duty chip's `IsRemovableByViewer` is computed from the per-target rule (`_CalendarRow.cshtml:141-150`), so desk-scoped holders such as Assigners never see a × that answers 403. The unscoped method is removed. Owner/Project-scoped grants and unscoped AdminAccess remain an **accepted limitation** (DEF-PRJ, RD-04).
- **Relevant code:** the inventory above; `Services/GrantService.cs:133-261` (`HasGrantWithScopeAsync`), `:515` (`GetAccessibleAreaIdsForGrantAsync`).
- **Proposed approach:** put both methods on `IOnDutyService` (they are needed by pages, the REST service, the rotation service and FND-04 — never copied); resolve target → desk once per request; authorization only — officer-rank, busy and other scheduling rules untouched.
- **Interfaces:** Produces `Task<bool> IOnDutyService.CanManageDutyForUserAsync(int actorUserId, int targetUserId)` and `Task<bool> IOnDutyService.CanEditOnCallAreaAsync(int actorUserId, int? areaId)`; `OnDutyApiService.CreateOnDutyAsync/UpdateOnDutyAsync/DeleteOnDutyAsync` gain `int actorUserId`. Consumed by FND-04 (On-Duty writers), OD-01, OD-02.
- **Dependencies:** P0-06, **P0-08** (REST actor = key owner; until then the claim is the approving admin).
- **Steps:**
  - [ ] Failing tests — `UnitTests/Services/OnDutyScopeTests.cs`: EditOnCallCalendar holder (area scope) → create/cancel for an area-1 user 200, area-2 or Project-2 user 403; Assigner (desk-scoped grant) → own-desk user 200, another desk's user 403; a self-scoped grant holder → own duty 200, someone else's 403, and `CanEditOnCallAreaAsync` false; Trainee (no grant) 403; AdminAccess 200; target without desk 403. `UnitTests/Pages/OnDutyWriterGateTests.cs`: QuickAddOnDuty, DeleteOnDuty, Public/OnDuty create and cancel, OnCall EnterDraft (area in scope 200, out of scope 403, null area 403 unless AdminAccess). `UnitTests/Services/DraftDutyScopeTests.cs`: staging refuses an out-of-scope target; commit re-authorizes per cell (grant removed → reported unauthorized, not applied). `UnitTests/Services/Api/OnDutyApiServiceScopeTests.cs`: REST create/update/delete for an out-of-scope user → error; PATCH uses the actor. `UnitTests/Services/DutyRotationScopeTests.cs`: rotation skips (and reports) users outside the actor's scope.
  - [ ] Replace `ShiftManager.Tests/.../OnDutyServiceTests.cs:557-590` (they test the removed method) — named in the commit message (count rule).
  - [ ] Implement; full suite.
  - [ ] Re-run the BV-13 probes on the isolated instance (403 except the Owner rows, recorded as DEF-PRJ) and the persona regression diff against `baseline/personas_e02fd55.json` (P0-06): only on-duty write cells of out-of-scope targets change.
  - [ ] Commit `fix(oncall): scope every duty write to the target person`.
- **Happy path:** an area-1 employee assigns and removes area-1 duties exactly as today; an Assigner keeps editing their desk's people.
- **Sad paths:** target without a company/area → 403; duty row whose user was deleted → AdminAccess only; area-wide vs molecule-scoped grants; multi-desk member (the target's home desk decides); REST integration writing outside the key owner's scope → 403 (release note); rotation run containing out-of-scope users.
- **Automated tests:** the five classes above.
- **Browser tests:** `test_p0_07_onduty_scope.py` (adapted `bv13d_isolation.py`): Project-2 manager → Project-1 duty 403; Project-1 admin → Project-2 duty delete 403; same-area editing in the UI unchanged; picker lists only manageable users.
- **Winning criteria:** every inventory item has a passing scope test (a grep cannot prove writers that never called the old method); BV-13 duty leaks closed except the accepted Owner rows; on-call collaboration inside the actor's scope unchanged.
- **Regression risks:** area-wide on-call editors; Assigners can manage only their own desk's duties (the scope their template grants — release note); draft duty commits; REST integrations (QA-03 inventories them); duty rotation runs.
- **Switch / rollback:** always on; revert the commit (redeploying the previous package reopens the leak — last resort only).
- **Evidence:** test output; probe log and persona diff before/after.
- **Separate tickets raised (not in this task):** REST on-duty **reads** are global (`OnDutyApiService.cs:47`, DEF-ODREAD); the On-Call page's area list is unscoped across Projects for ViewAllAreas holders (`OnCall.cshtml.cs:261-268`, DEF-OCAREA) — single Project in production; annotations are Project-bounded regardless (FND-01).
- **Status/blockers:** none.

### P0-08 — API keys: hash only, revealed once to their owner, REST writes credited to the owner (DEF-APIKEY, always on)
- **Objective:** an API key exists only as a hash; only the person who requested it ever sees it, once; REST writes are attributed to that person, not to the approving admin. User decisions 2026-10-15 (fix) and 2026-10-16 (RD-05: keep existing keys working, erase stored plaintext, VACUUM, accept residual copies in older backups).
- **Model:** Strongest — security, migration with an irreversible data step, concurrency of reveal.
- **Current state:** `ApiKeyService.ApproveRequestAsync` (`Services/ApiKeyService.cs:123`, returns `(string? apiKey, ApiKeyRequest? request, string? error)`) stores `KeyHash` **and** `PlainTextKey` "for owner access" (`:156`; regenerate `:334-357`); `/My/ApiKeys` shows `PlainTextKey` to Owners (`Pages/My/ApiKeys.cshtml:72-76, 337-341`); the one-time `GeneratedApiKey` is shown on the **approver's** page (`ApiKeys.cshtml.cs:210`); keys are created with `CreatedBy = reviewerId`; the middleware's REST identity is `UserId = apiKey.CreatedBy` (`Middleware/ApiAuthenticationMiddleware.cs:172`) → REST writes are credited to the approver (BV-14, BV-25). `KeyHash` is NOT NULL with a UNIQUE index (`Models/Api/ApiKey.cs:16`, `Data/AppDbContext.cs:1097-1098`). Other readers of `CreatedBy`: `UserCompanyTransferService.cs:59, 147-148` (deletes the mover's keys) and `Pages/Admin/Users.cshtml.cs:2339` (user delete) — both therefore act on the **approver's** keys. `ApiKeyService.IsKeyOwnerAsync` (`:248-250`, revoke/regenerate) already identifies the owner through the request link (`ApiKeyRequests.GeneratedApiKeyId` + `RequestedBy`) and treats a key without a request row as owned by nobody (fail closed); regenerate updates the key in place (same id, `:334-360`). Startup copies `app.db` to `Backups/app.db.pre-migration-*` before migrating (`Program.cs:557-583`).
- **Target state:**
  - **`CreatedBy` becomes the key's owner** (the requester): it stays NOT NULL with its Restrict FK (`AppDbContext.cs:1106-1111`), so no second owner column is added. New columns `ApprovedByUserId` (FK SetNull — the approving admin) and `RevealedAt` (nullable).
  - Approval stores the hash of a **random secret that is never shown** (satisfies NOT NULL + UNIQUE; nobody can authenticate with it), `CreatedBy` = requester (today the reviewer, `ApiKeyService.cs:162`), `ApprovedByUserId` = approver, `RevealedAt = null`.
  - **Reveal** (owner only): generate a new secret, store its hash, set `RevealedAt` — one conditional update `WHERE Id=@id AND CreatedBy=@me AND RevealedAt IS NULL AND IsActive` that must affect exactly one row (a second or parallel reveal gets "already revealed"); the key is shown once.
  - **Regenerate** (owner, or an admin as a security action): one conditional `ExecuteUpdate` sets a new never-shown hash **and** `RevealedAt = NULL` together (`WHERE Id AND IsActive AND (CreatedBy = me OR caller is admin)`, exactly one row), so a racing reveal can never leave `RevealedAt` set over a hash nobody saw → only the owner can reveal; admins never see a key.
  - Middleware: the `UserId` claim stays `CreatedBy` (`ApiAuthenticationMiddleware.cs:172`) — now the owner, so REST writes are credited to the requester without an identity change; keys with `RevealedAt` null or an **inactive owner** are rejected (401) — user decision RD-10: deactivation keeps grants (`Pages/Admin/Users.cshtml.cs:1160-1170`), so without this a departed employee's key would keep writing duties under P0-07; reactivation restores the key.
  - Readers stay as they are and become correct: company transfer (`UserCompanyTransferService.cs:59, 147-148`) and user hard delete (`Pages/Admin/Users.cshtml.cs:2339`) already key on `CreatedBy`, which now means the owner — so they act on the user's **own** keys, and deleting an approving admin only nulls `ApprovedByUserId` (SetNull) instead of failing on the Restrict FK. `IsKeyOwnerAsync` (`:248-250`, used by revoke and regenerate) and the owner's key list `ListUserKeysAsync` (`:284-299`) switch from the request link to `CreatedBy == userId` — one ownership rule, which also covers keys without a request row (RD-08), so their owner can list, revoke and regenerate them like any other key.
  - `PlainTextKey` never written or read; marked `[Obsolete]` until a later cleanup migration.
  - Migration `<timestamp>_ApiKeyOwnerHashOnly`: add the columns; first copy today's `CreatedBy` (the approver) into `ApprovedByUserId`, then backfill `CreatedBy` from the request (`ApiKeyRequests.GeneratedApiKeyId` → `RequestedBy`; regenerate keeps the key id, so the link holds); a key **without** a request row keeps its `CreatedBy` and keeps working — today's REST identity for it (user decision RD-08; QA-03 and the on-site inventory list such keys so an admin can reissue them properly later); `RevealedAt = CreatedAt` for existing keys (they keep working by hash — **no rotation**, RD-05); then `UPDATE ApiKeys SET PlainTextKey = NULL` (irreversible by design — approved). EF rebuilds the SQLite `ApiKeys` table to add FKs — expected; inspect the generated SQL.
  - A **separate, final migration** `<timestamp>_ApiKeyVacuum` holds only `migrationBuilder.Sql("VACUUM;", suppressTransaction: true)` followed by `migrationBuilder.Sql("PRAGMA wal_checkpoint(TRUNCATE);", suppressTransaction: true)` (the app runs in WAL mode, `Program.cs:636`), so freed pages and stale WAL frames no longer hold plaintext. It is separate because EF commits the steps before a suppressed command and records the migration only afterwards: if the first start dies during VACUUM (IIS `startupTimeLimit`, a full disk — VACUUM needs about one DB-size of temporary space), only this idempotent migration re-runs on the next start, never the irreversible data steps. It runs at the release's first start everywhere, so no VACUUM tool is needed on site (there is no Python or sqlite3 there; the app's only other VACUUM is inside a purge, `PurgeService.cs:135-138`, and the Database Console is read-only); the rehearsal times it.
  - The migration's `VACUUM` leaves no plaintext in freed pages; plaintext in **pre-existing** backups (incl. the startup pre-migration copy) is an accepted residual (RD-05, release note: delete old backups per site policy).
- **Relevant code:** `Models/Api/ApiKey.cs`; `Services/ApiKeyService.cs:120-360`; `Services/IApiKeyService.cs:39, 91`; `Pages/My/ApiKeys.cshtml(.cs)`; `Middleware/ApiAuthenticationMiddleware.cs:160-180`; `Services/UserCompanyTransferService.cs`; `Pages/Admin/Users.cshtml.cs:2339`.
- **Proposed approach:** change the signatures (no always-null tuple elements): `Task<(ApiKeyRequest? request, string? error)> ApproveRequestAsync(...)`, `Task<(bool ok, string? error)> RegenerateApiKeyAsync(...)`, new `Task<(string? apiKey, string? error)> RevealApiKeyAsync(int keyId, int requesterUserId)`; update every caller (≈23 test references to `ApproveRequestAsync`).
- **Interfaces:** as above; P0-07 consumes the owner-based `UserId` claim.
- **Dependencies:** P0-06. **Migrations 1 and 2** (`ApiKeyOwnerHashOnly`, `ApiKeyVacuum`) — must be created before FND-02.
- **Steps:**
  - [ ] Failing tests — `UnitTests/Services/ApiKeyRevealTests.cs`: approval stores no plaintext and returns no key; two pending approvals coexist (unique placeholder hashes); owner's first reveal returns a key that authenticates, a second reveal is refused; two parallel reveals → exactly one succeeds; non-owner (incl. the approver) reveal → refused; regenerate by owner or admin → no key returned, owner can reveal once; revoked key → reveal refused. `UnitTests/Middleware/ApiKeyOwnerIdentityTests.cs`: claim = owner (the requester); unrevealed key → 401; owner deactivated → 401, reactivated → works again (RD-10); owner deleted → keys gone. A reveal racing an admin regenerate leaves a consistent state (either revealed with the shown hash, or unrevealed). `UnitTests/Services/ApiKeyOwnerReadersTests.cs`: company transfer deletes the mover's owned keys, not the approver's approvals; user delete removes owned keys; **deleting the approver succeeds and the owner's key survives** (`ApprovedByUserId` nulled). Migration test: `ApprovedByUserId` = old `CreatedBy`; `CreatedBy` = requester; a key without a request row keeps its `CreatedBy` and still authenticates (RD-08), and its owner sees it in `ListUserKeysAsync` and can revoke and regenerate it.
  - [ ] Rewrite (named in the commit): `ApiKeyServiceTests.cs:192-208` (approval returned an `sk_` key), `:423-436` (regenerate returned the key to the reviewer), `ApiKeyOwnershipTests.cs:129-137` (admin received a regenerated key).
  - [ ] Migration test (`UnitTests/Data/ApiKeyOwnerMigrationTests.cs`, real SQLite file in WAL mode): pre-existing key with plaintext → after both migrations plaintext null, owner backfilled, still authenticates; **no plaintext bytes in `app.db` or `app.db-wal`**; an interrupted `ApiKeyVacuum` (process killed during VACUUM) → the next start re-runs only that migration and completes.
  - [ ] Implement; full suite under the count rule.
  - [ ] Browser test `test_p0_08_api_keys.py` (adapted `bv25_rest_chore.py`): request → approve (approver sees no key) → requester reveals once → REST chore write credited to the requester → second reveal refused → DB has no plaintext.
  - [ ] Commit `fix(api-keys): hash-only keys revealed once to their owner`.
- **Happy path:** request → admin approves → requester reveals and copies the key once → REST calls are credited to the requester.
- **Sad paths:** requester closes the page before copying (regenerate, reveal again); revoked key; approver tries to reveal → refused; legacy keys keep working with a backfilled owner, incl. keys without a request row (owner = creator, RD-08 — listed for later reissue); a deactivated owner's key is refused until reactivation (RD-10 — listed in the inventory, release note); owner deleted → keys deleted with them.
- **Automated tests:** the classes above.
- **Browser tests:** above.
- **Winning criteria:** `PlainTextKey` never written or read (grep), no plaintext in the DB after migration + VACUUM, REST attribution = owner, no admin path returns a key.
- **Regression risks:** anyone relying on the Owner page to re-read a key must regenerate (release note); integrations whose backfilled owner lacks the grants their REST calls need (QA-03 inventory).
- **Switch / rollback:** always on; revert the commit (nulled plaintext cannot come back — by design; the added columns are harmless to the previous package).
- **Evidence:** test output, migration SQL, DB query, browser log.
- **Status/blockers:** none.

### P0-09 — Shift assignment authorized by the shift type's own scope, in every path (DEF-AES, always on)
- **Objective:** only people allowed to assign shifts **in the shift type's scope and job type** can assign or clear it — live, through Draft Mode and through `/Assignments/Manage` — and new slots are stamped deterministically inside that scope (BV-12: the Oren admin assigned an Ella employee into an Ella shift; Ella's admin got 403 when removing it). User decisions 2026-10-15 (fix) and 2026-10-16 (always on including the Draft Mode commit change — the approved exception to "never change draft commit"; RD-03 area-wide types).
- **Model:** Strongest — multi-file security change touching the draft commit path.
- **Current state:**
  - Live: `OnPostAssignEmployeeAsync` checks `HasGrantWithScopeAsync(AssignShifts, companyId: <caller's desk>, jobTypeId)` (`Pages/Calendar/Table.cshtml.cs:833`); a new instance is stamped `shiftType.GetEffectiveCompanyId(<caller's desk>)` (`:885`; CreateShiftInstance `:611` for the instance and `:628` for its slots) — the "caller's desk" being the login claim (`CompanyContext.GetCompanyIdOrThrow`, `CompanyContext.cs:35-43`, used at `:811`), not the switched desk; DraftModeService (`:204-205`) and `/Assignments/Manage` (`:97`) use `Users.CompanyId`; one instance is shared per (type, date) (`:870-872`); `ClearAssignment` authorizes against the stamped `ShiftInstance.CompanyId` (`:1087`) → the owning molecule's admins are locked out. The scope helper `CanAssignForShiftTypeAsync` (`:3002-3005`) is **private** to `TableModel`, never passes `AreaId`, and its AdminAccess short-circuit (`:2987`) is unscoped.
  - Draft Mode: `OnPostEnterDraftAsync` accepts any MoleculeId/JobTypeId with no scope check (`:1886-1894`); `DraftClear`/`DraftAddTrainee`/`DraftRemoveTrainee` check ownership only (`:1896-1925`); `DraftModeService.AuthorizeCellAsync` re-authorizes at commit with `st.CompanyId ?? actingCompanyId` (`Services/DraftModeService.cs:171-190`) and reconcile stamps new instances with `GetEffectiveCompanyId(actingCompanyId)` (`:203-216`) → a manager with AssignShifts anywhere can commit clears, assigns and trainee edits on another molecule's or Project's shifts.
  - Two more instance-creation sites: `OnPostEnsureShiftInstanceAsync` authorizes by the shift type (`Table.cshtml.cs:462`) but stamps `shiftType.GetEffectiveCompanyId(<caller's desk>)` (`:483-491`); `OnPostFillRangeAsync` authorizes by the **source instance's stamped desk** (`:2484`) and copies `sourceInstance.CompanyId` into every new instance (`:2558-2560, :2617-2619, :2690-2692`) — an old mis-stamp spreads and the owning molecule cannot fill from it.
  - `/Assignments/Manage` (linked from `Pages/Admin/Index.cshtml:313`): GET creates and persists an instance for any `ShiftTypeId` stamped with the caller's desk; its access test `currentUser.CompanyId == companyId` is always true for molecule-scoped types (`Pages/Assignments/Manage.cshtml.cs:97-116`); Remove (`:301`) authorizes by the stamped desk.
  - Area-wide types (`ShiftScope.Area`, `Models/Support/Enums.cs:110-114`) keep the creator's `MoleculeId` (`Owner/Blueprints.cshtml.cs:236`) or have none (fixture shape `ShiftTabServiceTests.cs:186`); they render on every molecule of the area (`Shifts.cshtml.cs:513-515`).
- **Target state:** one injected service owns the rule and the stamping:
  - `CanAssignAsync(userId, shiftType)`: AdminAccess (accepted unscoped, RD-04); **`st.CompanyId` set → company check first** (as today's helper, `Table.cshtml.cs:3003` — the `ShiftScopeRedesign` migration left rows with both a CompanyId and Scope = Molecule, `Migrations/20260324030331_ShiftScopeRedesign.cs:59-71`) → `HasGrantWithScopeAsync(AssignShifts, companyId: st.CompanyId, jobTypeId: st.JobTypeId)`; **Molecule** scope → `(moleculeId: st.MoleculeId, jobTypeId)` **or** a desk-scoped (SameAsRole) AssignShifts grant, job-type compatible, whose desk belongs to `st.MoleculeId` — user decision RD-11: DepartmentLeads (`RoleTemplateSeed.cs:613`, the only desk-scoped AssignShifts template) keep today's reach on molecule-wide types (any assignee in the molecule), an explicit query because `HasGrantWithScopeAsync` has no desk → molecule cascade (`GrantService.cs:249-271`); **Area** scope (RD-03) → true iff the user holds AssignShifts, job-type-compatible (grant job type null or equal), whose scope covers `st.AreaId` or **any molecule/desk inside that area** — an explicit branch with its own query; never an all-null scope; a type with neither molecule nor area → false.
  - `ResolveInstanceCompanyIdAsync(shiftType, actorUserId, assigneeUserId)` (deterministic): Company scope → `st.CompanyId`; Molecule scope → the actor's active (switcher-aware) desk if it belongs to `st.MoleculeId`, else the assignee's home desk if it belongs there, else the lowest-Id active desk of that molecule; Area scope → the same order bounded by `st.AreaId`. **This differs from today** for switched multi-desk members (today the login-claim desk is stamped even after switching) and for callers whose claim desk lies outside the molecule (today's mis-stamps); for every other caller the result equals today's. Only those cases change visibility through the tenant filters on `ShiftInstance`/`ShiftAssignment` (`AppDbContext.cs:890-894`) and Justice's HQ exclusion (`JusticeService.cs:319`) — tested.
  - Every path uses it: AssignEmployee (live and draft staging), every instance-creation site (CreateShiftInstance `:611` and its slots `:628`, AssignEmployee `:885`, EnsureShiftInstance `:483-491`, the three FillRange sites, reconcile — none may copy or default the desk), ClearAssignment, FillRange and the other instance-based handlers (authorized through the instance's shift type, not its stamped desk), `OnPostEnterDraftAsync` (molecule viewable via `ShiftCalendarAccess` + `CanAssign` for (m, jt) — via a `CanAssignForCalendarAsync(userId, moleculeId, jobTypeId)` overload), the three staging handlers (refuse shift types not renderable in the draft's (m, jt) and per-cell `CanAssignAsync`), `DraftModeService.AuthorizeCellAsync` and reconcile stamping, `/Assignments/Manage` GET/POST/Remove (authorize first; look up the instance by (ShiftTypeId, WorkDate) as `Table.cshtml.cs:870-872` does; stamp via the service).
  - A read-only query lists existing mis-stamped instances (instance desk's molecule ≠ shift type's molecule / area) for the rehearsal — any data repair only with explicit approval. Legacy mis-stamped slots become clearable by the owning molecule.
- **Relevant code:** `Pages/Calendar/Table.cshtml.cs:442-491, 571-640, 801-900, 1068-1133, 1886-1925, 2458-2700, 2973-3005`; `Services/CompanyContext.cs:35-43`; `Services/DraftModeService.cs:171-216`; `Pages/Assignments/Manage.cshtml.cs:90-120, 301`; `Services/GrantService.cs:133-261`.
- **Proposed approach:** new `Services/ShiftAssignScope.cs` (`IShiftAssignScope`), registered in DI; `TableModel`'s private helpers delegate to it (no copies); validation and eligibility (BusyService) untouched.
- **Interfaces:** Produces `IShiftAssignScope { Task<bool> CanAssignAsync(int userId, ShiftType shiftType); Task<bool> CanAssignForCalendarAsync(int userId, int moleculeId, int? jobTypeId); Task<int?> ResolveInstanceCompanyIdAsync(ShiftType shiftType, int actorUserId, int? assigneeUserId); }`; consumed by `TableModel`, `DraftModeService`, `/Assignments/Manage`, FND-04 (ShiftSlot and header/person-day writes).
- **Dependencies:** P0-06.
- **Steps:**
  - [ ] Failing tests — `UnitTests/Services/ShiftAssignScopeTests.cs`: company/molecule/area branches; a type with both CompanyId and Scope = Molecule → company check; area type with `MoleculeId` set and with `MoleculeId` null; sibling-molecule assigner on an area type → allowed (RD-03); **DepartmentLead (desk-scoped grant) on a molecule-wide type of their molecule → allowed for any assignee in the molecule, on another molecule's type → denied (RD-11)**; job-type mismatch → denied; no scope → denied; stamping order per branch, incl. a switched multi-desk member (active desk stamped) and a caller whose claim desk is outside the molecule. `UnitTests/Pages/AssignEmployeeScopeTests.cs`: molecule-1 admin → molecule-2 shift 403 and no instance created; molecule-2 admin → 200 stamped in molecule 2; ClearAssignment of a mis-stamped instance by the molecule-2 admin 200, by the molecule-1 admin 403. `UnitTests/Services/DraftModeScopeTests.cs`: EnterDraft on a foreign molecule → 403; staging a foreign shift type → refused; a cross-molecule draft commit → reported Unauthorized and **creates no instance**; reconcile stamps inside the molecule. `UnitTests/Pages/AssignmentsManageScopeTests.cs`: foreign shift type → AccessDenied and no instance written. `UnitTests/Pages/InstanceStampingTests.cs`: EnsureShiftInstance and FillRange called by an AreaAdmin or an area-type assigner whose desk is outside the molecule → new instances stamped inside the shift type's scope; FillRange from a mis-stamped source → authorized for the owning molecule, refused for the foreign one, new instances stamped by the service (never copied).
  - [ ] Implement; full suite (existing draft tests unchanged in substance).
  - [ ] Re-run `bv12_aes_probe.py` (403) and the persona regression diff against `baseline/personas_e02fd55.json` (which includes a **DepartmentLead** persona — added to the ported `bv11_fixtures.py`) — AreaAdmin assigning across molecules of the area, DepartmentLead on Tech shifts (RD-11) and Justice "make it real" (explicit instance id) still pass.
  - [ ] Run the mis-stamped-instance query on a fresh dev copy; record the count.
  - [ ] Commit `fix(shifts): authorize assignment by the shift type's scope in every path`.
- **Happy path:** molecule admins assign and clear their own molecule's shifts exactly as today, live and in drafts.
- **Sad paths:** area-scoped types (sibling-molecule assigners allowed, other areas denied); Tech molecules (null job type); a user with AssignShifts in two molecules; legacy mis-stamped instances; a draft entered before the fix and committed after (commit re-authorizes).
- **Automated tests:** the four classes above.
- **Browser tests:** `test_p0_09_assign_scope.py` (re-run of `bv12_aes_probe.py` → 403; normal assign/clear through the `+` sheet and a draft commit unchanged — RT-01, RT-06).
- **Winning criteria:** cross-molecule assignment 403 in every path; no lock-out; RT-01..RT-06 unchanged; persona diff shows only intended cells.
- **Regression risks:** AreaAdmins (area grant) and area-type assigners; Justice "make it real"; the draft commit path (covered by the existing DraftLifecycle tests and RT-06).
- **Switch / rollback:** always on; revert the commit.
- **Evidence:** test output; probe log and persona diff before/after; mis-stamped-instance count.
- **Status/blockers:** none.

### P0-10 — Test infrastructure: Razor partial renderer, fixture contexts, JS localization check
- **Objective:** make the planned render tests writable (no current helper can render `.cshtml`), let tests open a second DB context, and stop JS localization from silently falling back to English.
- **Model:** Sonnet.
- **Current state:** the cited render precedent tests a static C# method (`DayNoteDeleteVisibilityTests.cs:43-45`); only `IntegrationTests/ServerBootSmokeTests.cs` boots the app (`WebApplicationFactory`); `ShiftManager.Tests/Helpers/SqliteDbContextFixture.cs` exposes one `Db` and keeps its connection private (`:44-50`); `LocalizationDriftTests` check `.resx` only — nothing checks the JS allowlist (`Pages/Shared/_LocalizationScript.cshtml`), and missing keys fall back to English (`calendar-inline-edit.js:769`).
- **Target state:** `ShiftManager.Tests/Helpers/RazorPartialRenderer.cs` (built on `WebApplicationFactory<Program>`: `IRazorViewEngine` + `ActionContext` + `ViewDataDictionary<TModel>` → HTML string), proven first on an existing partial; `SqliteDbContextFixture.CreateContext()` returning a new `AppDbContext` on the same connection; `UnitTests/Localization/JsLocalizationAllowlistTests.cs` (every `AppLocalizer.X` key used in `wwwroot/js/**/*.js` is in the allowlist and in both `.resx` files).
- **Relevant code:** the files above; `ShiftManager.Tests/ShiftManager.Tests.csproj` (already references the web project).
- **Proposed approach:** reuse `ServerBootSmokeTests`' factory setup (shared-cache in-memory SQLite, `ServerBootSmokeTests.cs:205`) inside **one shared xUnit collection fixture** — every factory boot runs the startup seeders, so boot once per test run. The allowlist test parses code, not comments (e.g., `site.js:1339` mentions a key in a comment).
- **Interfaces:** Produces `Task<string> RazorPartialRenderer.RenderAsync<TModel>(string viewPath, TModel model)`, `AppDbContext SqliteDbContextFixture.CreateContext()`.
- **Dependencies:** none.
- **Steps:** [ ] `UnitTests/Helpers/RazorPartialRendererTests.cs` renders `_CalendarRow.cshtml` for a known cell and asserts a known class → [ ] `CreateContext()` + a test proving two contexts see each other's commits → [ ] `JsLocalizationAllowlistTests` → fix the existing gaps it finds (~15 keys, e.g. `Realtime_Disconnected` at `calendar-realtime.js:517`, `TodayCalendar` at `site.js:1315`): add each to the allowlist and both `.resx` files — **always on** (RD-09), each listed in the commit and in `baseline/always_on_delta.json` → [ ] commit `test: razor partial renderer, second fixture context, JS localization check`.
- **Happy path:** later tasks write render tests in a few lines.
- **Sad paths:** partial needing services from DI (renderer uses the app's service provider); the allowlist test finding existing missing keys (fix them — this is the defect the test exists for).
- **Automated tests:** the three classes above.
- **Browser tests:** none.
- **Winning criteria:** renderer proven on an existing partial; allowlist test green.
- **Regression risks:** none (test-only, plus any allowlist entries added).
- **Switch / rollback:** test infrastructure is test-only; the translation-gap fixes are always on (RD-09) — revert to undo.
- **Evidence:** test output.
- **Status/blockers:** none.

### P0-11 — No note text in legacy realtime events or the Overview note audit (always on)
- **Objective:** close AC-09 for legacy notes (RD-02 items 8 and 9): realtime groups are broader than cell read rights, and audit readers are not necessarily cell readers.
- **Model:** Sonnet.
- **Current state:** saving C broadcasts the full text (`Pages/Calendar/Overview.cshtml.cs:294-296`, `CalendarNoteChangedEvent.Note`); creating B does too (`Pages/Api/Calendar/QuickAddTextEntry.cshtml.cs:163-165`, `CalendarTextEntryChangedEvent.Text`); deletes already send null (`Overview.cshtml.cs:272-274`, `DeleteTextEntry.cshtml.cs:143-145`); A events carry no text. No client reads the text fields (`Overview.cshtml:288-290`, `calendar-realtime.js:173-189`). The C save audit stores the note text (`Overview.cshtml.cs:286-291`, DEF-AUDTXT).
- **Target state:** both events always send `null` text (records unchanged — the fields are already nullable); the C audit description holds ids, date, change type and text **length** only. (A/B audit descriptions also contain text — raised as a separate ticket DEF-AUDTXT-AB, not changed here.)
- **Relevant code:** the lines above; `Hubs/CalendarHub.cs:272-285` (records).
- **Proposed approach:** pass `null`; build the audit description from length.
- **Interfaces:** none.
- **Dependencies:** none.
- **Steps:** [ ] `UnitTests/Pages/LegacyNoteEventPayloadTests.cs` (mock `ICalendarNotificationService`: C save and B create send null text) and `UnitTests/Pages/OverviewNoteAuditTests.cs` (description contains no note text) fail → implement → pass → [ ] browser check `test_p0_11_payloads.py` (captured SignalR frames for C save and B create carry no text; Overview/Chores live behavior unchanged) → [ ] commit `fix(calendar): legacy note events and overview audit carry no note text`.
- **Happy path:** peers refresh exactly as before; no text travels over SignalR.
- **Sad paths:** none (no consumer).
- **Automated tests:** the two classes above.
- **Browser tests:** above.
- **Winning criteria:** frames and audit rows free of note text.
- **Regression risks:** none (fields unread).
- **Switch / rollback:** always on; revert.
- **Evidence:** captured frames; test output.
- **Status/blockers:** none.

---
## Phase 1 — Foundation (backend; no visible change with the switch off)

### FND-01 — Calendar identity, Project-bounded scope resolver, anchor validator
- **Objective:** one source of truth for "which calendar, which level and which cell" (G-01, AC-05), isolated per Project (PDR-09) even where grant checks are not (DEF-PRJ).
- **Model:** Strongest — identity rules + behavior-preserving refactor of the Shifts predicates.
- **Current state:** scope rules are duplicated per page (`Shifts.cshtml.cs:194-360,477-500`, `Chores.cshtml.cs:121-282`, `OnCall.cshtml.cs:123-310`, `Overview.cshtml.cs:93-224`, `QuickAddDayNote.cshtml.cs:99-229`); the Shifts shift-type predicate is at `Shifts.cshtml.cs:512-545` with the tab clause at `:530-538`; rows that render on **every** tab (HOME/HOME_PM/HOME_AM/OFFLINE and shared null-job-type rows) come from `ShiftTabService.GetShiftTypeTabMapAsync` (`Services/ShiftTabService.cs:217-226`, used at `Shifts.cshtml.cs:705`); the On-Call area list is unscoped across Projects for ViewAllAreas holders (`OnCall.cshtml.cs:261-268`); a Workforce molecule without job types renders Shifts with `jobTypeId:null`, the Tech value (DEF-WFJT, BV-13b).
- **Target state:** `CalendarRef`/`CellAnchor` (05 §3) with `TabId`, `ScopeKey`, `CalendarKey`; `ICalendarScopeResolver`, `ICalendarAnchorValidator`, and **shared predicates** used by both grid builders and the validator. Resolution order for every scope: parse → **the calendar's Project must equal the caller's active-desk Project** (else NotFound — annotations stay Project-isolated even for Project-scoped grants) → per-kind viewability (05 §3): Shifts `ShiftCalendarAccess`; Chores the page rule; **On-Duty** = active areas of the caller's Project that the On-Call page would offer (ViewAllAreas → all of them; otherwise own area ∪ areas covered by an on-call grant via `GetAccessibleAreaIdsForGrantAsync`), never the unscoped list; **Overview** = readable when the desk is the caller's active (switcher-aware) desk **or** a desk the caller can open on Team (`IGrantService.GetShiftVisibleCompanyIdsAsync`, read-only — `CalendarContext.ReadOnlyReason = TeamProjection`); writable only for the active desk.
- **Relevant code:** new `Services/Annotations/CalendarIdentity.cs`, `CalendarScopeResolver.cs`, `CalendarAnchorValidator.cs`; refactor (behavior-preserving) `Shifts.cshtml.cs:512-545` into `Services/ShiftCalendarQueries.cs` `IQueryable<ShiftType> ShiftTypesForCalendar(IQueryable<ShiftType> q, int moleculeId, int? areaId, int? jobTypeId)` plus the tab view through `GetShiftTypeTabMapAsync`, and the roster predicate of `ShiftCalendarService.GetUsersForCalendarAsync`; reuse `ShiftCalendarAccess`, `IGrantService.GetShiftVisibleCompanyIdsAsync` (`Services/GrantService.cs:346`), `GetAccessibleAreaIdsForGrantAsync` (`:515`), `ITenantResolver`.
- **Proposed approach:** strict `ScopeKey` grammar: `^shifts:[1-9]\d*:(tech|[1-9]\d*)(:tab[1-9]\d*)?$`, `^chores:[1-9]\d*$`, `^onduty:[1-9]\d*$`, `^overview:[1-9]\d*$`; `tech` derived **only from `Molecule.Type`** (a non-Tech calendar without a job type → `Invalid`, no key, UI hint). Tab level valid only for an **active** `ShiftTab` of the same (m, jt) and only for anchors in that tab's view: ShiftSlot ∈ the tab map's rows for that tab (tab selection ∪ HOME/OFFLINE ∪ shared null-job-type rows; empty selection = all job-type shifts); PersonDay ∈ the tab roster incl. cross-over rows; inactive tab → write refused, read allowed. Date window `2000-01-01 ≤ date ≤ today+2y` with `TimeProvider`. Validator returns `AnchorValidationResult { Ok, Error (NotFound|Forbidden|Invalid), SubjectFacts }`.
- **Interfaces:** Produces `CalendarRef.TryParse(string, out CalendarRef)`, `CalendarRef.ScopeKey`, `CalendarRef.CalendarKey`, `CalendarRef.CalendarLevel`, `CellAnchor.AnchorKey`, `Task<CalendarContext> ICalendarScopeResolver.ResolveAsync(string scopeKey, int userId)` (`CalendarContext { Ref, CanView, ReadOnlyReason?, ProjectId }`), `Task<AnchorValidationResult> ICalendarAnchorValidator.ValidateAsync(CellAnchor anchor)`, `record SubjectFacts(int? SubjectUserId, int? SubjectHomeDeskId, bool InRoster)`.
- **Dependencies:** P0-05 (enum location).
- **Steps:**
  - [ ] `UnitTests/Services/Annotations/CalendarIdentityTests.cs`: round-trip every kind incl. `shifts:1:1:tab1` and `shifts:6:tech`; `CalendarKey` of a tab scope; reject `shifts:1`, `shifts:0:1`, `shifts:1:1:tab0`, `chores:-1`, `overview:1:2`, whitespace, Hebrew digits.
  - [ ] `UnitTests/Services/Annotations/CalendarScopeResolverTests.cs` (SQLite fixture, two Projects): Project-2 calendar for a Project-1 caller → NotFound **even with Project-scoped grants** (Owner); On-Duty area of another Project → NotFound; ViewAllAreas holder → every area of their Project, none of the other; Overview of a Team-visible desk → readable, read-only; Overview of another desk not Team-visible → NotFound; switched desk → active desk readable and writable.
  - [ ] `UnitTests/Services/Annotations/CalendarAnchorValidatorTests.cs`: shared null-job-type shift accepted on **both** Alhut and Text calendars; Text-only shift rejected on Alhut; area shift accepted; Tech calendar with job type → Invalid; Workforce molecule without job types → Invalid (never `shifts:{m}:tech`); PersonDay subject outside roster → Invalid; Overview subject from another desk → Forbidden; duty TypeValue unknown → Invalid; date bounds with a fake `TimeProvider`; tab of another (m, jt) → Invalid; inactive tab write → Invalid; ShiftSlot outside the tab's view → Invalid; **HOME/OFFLINE and a shared row on a tab → valid**; PersonDay of a non-roster user on a tab → Invalid.
  - [ ] `UnitTests/Pages/ShiftsShiftTypeParityTests.cs`: rows of `ShiftsModel.BuildShiftBasedCalendarAsync` == validator-accepted shift types for the same (m, jt), **for Tab=null and for every active tab** of the fixture.
  - [ ] Implement; full suite green (existing Shifts tests prove the refactor is behavior-preserving).
  - [ ] Commit `feat(annotations): calendar identity, Project-bounded resolution and anchor validation`.
- **Happy path:** `shifts:1:1` + ShiftSlot 56 (null job type) validates; the same anchor under `shifts:1:3` is a different calendar; `shifts:1:1:tab1` accepts HOME rows.
- **Sad paths:** malformed keys; molecule not viewable (NotFound); switched desk; inactive molecule; Project mismatch.
- **Automated tests:** the four classes above.
- **Browser tests:** none (backend).
- **Winning criteria:** parity test green for every tab; no duplicated predicate left in the validator; Project isolation proven for an Owner.
- **Regression risks:** the Shifts refactor (covered by existing tests + parity test).
- **Switch / rollback:** unused while the switch is off; revert (no schema).
- **Evidence:** test list + counts.
- **Status/blockers:** none.

### FND-02 — Annotation schema, entities, migration, lifecycle
- **Objective:** persistence per 05 §4.
- **Model:** Sonnet (FK semantics reviewed by the Strongest model at the Phase 1 gate).
- **Current state:** no annotation tables; nearest precedent is `CalendarDayNote` (`AppDbContext.cs:738-788`); P0-08 created migrations 1 and 2.
- **Target state:** the six tables of 05 §4 — `CalendarFreeTexts`, `CalendarFreeTextRevisions`, `CalendarCellNotes`, `CalendarCellNoteRevisions`, `UserCalendarModePreferences` (column `CalendarKey`), `DraftAnnotationChanges` — with `CalendarKey`, `TabId` + tab-name snapshots and `ViaDraftSessionId`, the listed indexes and FK behaviours, applied by **migration 3** at startup.
- **Relevant code:** new `Models/Annotations/CalendarFreeText.cs`, `CalendarFreeTextRevision.cs`, `CalendarCellNote.cs`, `CalendarCellNoteRevision.cs`, `UserCalendarModePreference.cs`, `DraftAnnotationChange.cs`, enums `AnnotationChangeKind`, `NoteDeletionKind`, `CalendarInteractionMode`, `DraftAnnotationOp`; `Data/AppDbContext.cs` (DbSets + `OnModelCreating` block modelled on `CalendarDayNote`); migration `Migrations/<UTC timestamp>_AddCalendarAnnotations.cs`.
- **Proposed approach:** indexes and FKs exactly as 05 §4: unique non-null anchor key; typed scope FKs SetNull; SubjectUser Cascade; author/editor SetNull; `ViaDraftSessionId` FK SetNull (provenance only — the existing Discard semantics are not changed); `DraftAnnotationChanges`: DraftSession Cascade, **CellNoteId SetNull** (a staged edit/delete whose note vanished is a clash with only "keep live"), **SubjectUserId Cascade**, **ShiftTypeId SetNull**, TabId SetNull. No query filters (not `IBelongsToCompany`). `Version` `[ConcurrencyCheck]`.
- **Interfaces:** Produces the six DbSets.
- **Dependencies:** FND-01 (enums), P0-08 (migration order).
- **Steps:**
  - [ ] `UnitTests/Data/CalendarAnnotationSchemaTests.cs` (SQLite fixture + `CreateContext()`): unique violation on a duplicate Free Text anchor; two notes on one anchor allowed; deleting the subject user deletes PersonDay rows + revisions **and staged changes about them, even when a staged change references their person-day note** (NT-17 variant); deleting the author nulls `AuthorUserId`; deleting a job type nulls `JobTypeId` but the row stays readable by `ScopeKey`; deleting a tab nulls `TabId`, row readable; moving the subject to another desk keeps their person-day rows under the original scope (PDR-12, NT-60); discarding a draft deletes its changes; deleting a committed session nulls `ViaDraftSessionId` and keeps revisions; concurrency: two contexts update the same row → `DbUpdateConcurrencyException`.
  - [ ] Add entities/config; create the migration with the repo's EF tooling (`dotnet ef --version`; same invocation as recent migrations); inspect the generated SQL — **new tables only, no rebuild of existing tables**.
  - [ ] `IntegrationTests/ServerBootSmokeTests` green (it applies all migrations at boot); apply on a fresh DB copy via the isolated runner and confirm the tables (`db.py`).
  - [ ] `UnitTests/Pages/Users*` delete tests green; full suite.
  - [ ] Commit `feat(annotations): schema for free text, cell notes, revisions and draft staging`.
- **Happy path:** migration applies on a DB copy; one Free Text and two notes on one anchor insert; a duplicate Free Text anchor fails.
- **Sad paths:** migration on a DB with no molecules; on the dev DB copy (616 users); on the `rehearsal` synthetic profile (timed in QA-03).
- **Automated tests:** the schema class; `ServerBootSmokeTests`.
- **Browser tests:** none.
- **Winning criteria:** additive migration (new tables only); model snapshot matches; lifecycle tests green; `Admin/Users` delete still works.
- **Regression risks:** startup migration failure on production-like data (QA-03 rehearsal).
- **Switch / rollback:** switch off; tables harmless. Down migration only with explicit approval (drops text).
- **Evidence:** migration file diff, schema dump, test output.
- **Status/blockers:** none.

### FND-03 — Annotation service (Free Text + Cell Notes + history)
- **Objective:** all reads/writes and concurrency semantics (05 §5, §8).
- **Model:** Strongest — optimistic concurrency and history semantics.
- **Current state:** no service; legacy services are append-only (`CalendarDayNoteService`) or upsert without versions (`CalendarTextEntryService.SetOverviewNoteAsync`).
- **Target state:** the service API below with the semantics of 05 §8; reads return the viewed level **and the other level** (PDR-01); server-side previews.
- **Relevant code:** new `Services/Annotations/ICalendarAnnotationService.cs`, `CalendarAnnotationService.cs`, `AnnotationTextNormalizer.cs`; DTO records in `Services/Annotations/AnnotationViews.cs`.
- **Proposed approach:** two indexed queries per range read (`CalendarKey, Date`), grouped in memory into own level + inherited levels; preview = normalized text cut at ≤ 200 characters on a word boundary, `HasMore` when cut or longer than two lines; `TimeProvider` for all timestamps; deleted-note revision text returned only when the caller passes `includeDeletedText` (the endpoint decides via the authorizer).
- **Interfaces:** Produces
  - `Task<AnnotationRange> GetRangeAsync(CalendarRef cal, DateOnly from, DateOnly to)` → `AnnotationRange { IReadOnlyDictionary<(AnnotationAnchorKind Kind, DateOnly Date, int Target), CellAnnotationSummary> Cells }`, `CellAnnotationSummary(string? FreeTextPreview, bool FreeTextHasMore, int FreeTextVersion, int NoteCount, IReadOnlyList<InheritedLevelSummary> Inherited)`, `InheritedLevelSummary(string Level /* "calendar" | "tab" */, int? TabId, string? TabNameEn, string? TabNameHe, bool Removed, string? Preview, bool HasMore, int NoteCount)`.
  - `Task<CellAnnotationDetail> GetCellAsync(CellAnchor a)` (own level full text + notes; inherited levels read-only).
  - `Task<SaveResult> SaveFreeTextAsync(CellAnchor a, string text, int baseVersion, int editorUserId)` with `SaveResult` = `Saved(int Version) | NoChange | Conflict(ServerFreeText) | Invalid(string ErrorKey)`; error keys (also resx keys): `ANNOTATION_TOO_LONG`, `ANNOTATION_INVALID_ANCHOR`, `ANNOTATION_DATE_OUT_OF_RANGE`, `ANNOTATION_NOTE_NOT_FOUND`, `ANNOTATION_VERSION_NOT_FOUND`.
  - `GetFreeTextHistoryAsync(CellAnchor a)`, `RestoreFreeTextAsync(CellAnchor a, int version, int baseVersion, int userId)`.
  - `CreateNoteAsync(CellAnchor a, string text, int authorId)`, `EditNoteAsync(int noteId, string text, int baseVersion, int userId)`, `DeleteNoteAsync(int noteId, int userId, bool asModerator)`, `RestoreNoteAsync(int noteId, int version, int userId)`, `GetNoteHistoryAsync(int noteId, bool includeDeletedText)`, `Task<NoteFacts?> GetNoteFactsAsync(int noteId)` (for the row-id invariant).
- **Dependencies:** FND-02. Authorization is the caller's job (FND-04/FND-05) — the service asserts only data rules.
- **Steps:** [ ] `UnitTests/Services/Annotations/CalendarAnnotationServiceTests.cs`: create v1; edit with correct base → v2 + revision; stale base → Conflict with server text; identical text → NoChange and no revision; clear → Cleared revision, `GetRangeAsync` omits it; restore → new revision; concurrent insert race (two contexts via `CreateContext()`) → Conflict; normalization (CRLF, controls, trim, max length → Invalid); preview cut and `HasMore`; **range returns inherited levels** (calendar-level value on a tab, every tab level incl. a removed tab on All, note counts per level); notes: create/edit/stale/soft-delete excluded from counts/moderator delete keeps text in revision/restore by author; deleted-note history without text unless `includeDeletedText`; range = one query per table (SQL count via a `DbCommandInterceptor`) → [ ] implement → [ ] commit `feat(annotations): service with optimistic concurrency, history and inherited levels`.
- **Happy path:** save v1 → v2 → history shows both; restore v1 → v3 carrying v1's text.
- **Sad paths:** stale base, insert race, over-length, control characters, unknown note id, restore of an unknown version.
- **Automated tests:** the class above (SQLite fixture, never InMemory).
- **Browser tests:** none.
- **Winning criteria:** all listed cases pass.
- **Regression risks:** none (new code).
- **Switch / rollback:** unused while the switch is off.
- **Evidence:** test list and counts.
- **Status/blockers:** none.

### FND-04 — Annotation authorizer (one rule set for endpoints and views)
- **Objective:** server-enforced permissions per 05 §7 (G-01, SEC-01, SEC-05).
- **Model:** Strongest — authorization.
- **Current state:** page-level booleans per calendar (`CanEdit`, `CanWriteNote`, `CanEditNotes`, `CanEnterTimeOff`) plus legacy endpoint checks; no per-anchor rules.
- **Target state:** the permissions object and pure rules of 05 §7 (decided matrix, `04` §9.2/§9.3), used by endpoints **and** view models.
- **Relevant code:** new `Services/Annotations/ICalendarAnnotationAuthorizer.cs`, `CalendarAnnotationAuthorizer.cs`, `CalendarAnnotationPermissions.cs` (immutable: per-calendar booleans + caller id + desk/molecule/area facts + `ReadOnlyReason`); uses `IShiftAssignScope` (P0-09), `IOnDutyService.CanEditOnCallAreaAsync` (P0-07), `IGrantService` (`HasGrantWithScopeAsync`, `HasCalendarAssignPermissionForCompanyAsync`), `ShiftCalendarAccess`, `ITenantResolver`, today's Overview `SaveNote` authorization for the active desk (`Overview.cshtml.cs:227-306`).
- **Proposed approach:** all grant lookups for one calendar in `GetPermissionsAsync` (one round trip per render); pure members afterwards. Never pass a null scope (reject null molecule/company/area first — `DeleteDayNote.cshtml.cs:96-108` precedent). A_cal: Shifts ShiftSlot = `IShiftAssignScope.CanAssignAsync(user, shiftType)` (incl. area-wide types, RD-03), header/person-day = `CanAssignForCalendarAsync(user, m, jt)`; Chores = AssignChores for the molecule (area-wide for Assigners); On-Duty = `CanEditOnCallAreaAsync(user, area)`; Overview = today's SaveNote rule, **active desk only**. A Team-visible Overview desk yields read-only permissions.
- **Interfaces:** Produces `Task<CalendarAnnotationPermissions> GetPermissionsAsync(CalendarContext ctx, int userId)`; pure members `bool CanRead(CellAnchor)`, `bool CanWriteFreeText(CellAnchor, SubjectFacts)`, `bool CanRestoreFreeText(CellAnchor, SubjectFacts)`, `bool CanCreateNote(CellAnchor)`, `bool CanEditNote(NoteFacts)`, `(bool Allowed, bool AsModerator) CanDeleteNote(NoteFacts)`, `bool CanRestoreNote(NoteFacts)`, `bool CanSeeDeletedNoteText(NoteFacts)`, `bool CanNotify(CellAnchor)`; record `NoteFacts(int NoteId, int? AuthorUserId, bool IsDeleted, CellAnchor Anchor)`. `Task<IReadOnlyList<int>> FilterRecipientsAsync(CellAnchor anchor, IEnumerable<int> userIds)` on the authorizer for LEG-04 (each recipient must pass `CanRead` with their own permissions).
- **Dependencies:** FND-01, **P0-07, P0-09** (the scoped checks it consumes).
- **Steps:** [ ] `UnitTests/Services/Annotations/CalendarAnnotationAuthorizerTests.cs`: persona matrix — Employee, Lead, BRDirector, MoleculeAdmin, Assigner (AssignChores area-wide, EditOnCallCalendar desk-scoped — SameAsRole), Trainee, GroupUser, Mil (two desks), the template-less auto-granted account, an on-duty-only manager (Employee + ManageOnDuty), Owner, other-molecule admin, other-desk director (Team-visible), a Project-2 manager — × anchor kinds × actions, expected values from 05 §7; null-scope rejection; Tech calendar; switched desk; area-wide shift type (sibling-molecule assigner allowed); Overview Team-visible desk read-only (all writes false); deleted-note text visibility; CanNotify → [ ] `UnitTests/Services/Annotations/AnnotationPermissionEquivalenceTests.cs` scaffolding (filled per calendar in Phase 3) → [ ] implement → [ ] commit `feat(annotations): authorizer with pure per-anchor rules`.
- **Happy path:** MoleculeAdmin on calendar A writes header/slot/person Free Text; Employee writes only their own person-day Free Text but adds notes anywhere they can view; other-molecule admin: nothing (404 upstream).
- **Sad paths:** null molecule/company scope; Tech calendar; switched desk; Owner with Project-scoped grants (isolated upstream by the Project-bounded resolver).
- **Automated tests:** the two classes above.
- **Browser tests:** none (covered by slices and QA-01).
- **Winning criteria:** matrix green; **no unscoped `HasGrantAsync` for any annotation write**; Free Text and Cell Note creation are separate rules (PDR-02/03); Trainee: duty/shift Free Text denied (no assign/on-call grant), Cell Notes allowed (PDR-02 — note permission is auto-granted).
- **Regression risks:** none if `GrantService` semantics are not modified (do not modify them).
- **Switch / rollback:** unused while the switch is off.
- **Evidence:** persona-matrix test output.
- **Status/blockers:** none.

### FND-05 — Annotation API endpoints, content-free realtime event, authorization-aware hub joins
- **Objective:** HTTP surface + live updates (05 §6, §10; AC-09) that reach every viewer of a calendar and nobody else.
- **Model:** Strongest — realtime protocol and hub authorization.
- **Current state:** legacy endpoints under `/Api/Calendar` only; legacy events carry text until P0-11; hub joins use the claim desk (`overview-{c}` must equal the claim company; `shifts-`/`chores-` require the claim desk's molecule or DirectorHubAccess — `Hubs/CalendarHub.cs:140-183`, DirectorHubAccess only for BRDirector, Director, MoleculeAdmin, Owner) → switched members (DEF-HUB, BV-19), Assigners on area-wide Chores and AreaAdmins on sibling molecules get no events; no page registers an annotation handler.
- **Target state:** the endpoints of 05 §6 (except `CellFragment` — UI-02, it renders UI-02's partial; Draft/* — FND-07; LegacyNote — LEG-01..03; AssignmentDetails — EVT-04; Notify — LEG-04); a content-free `AnnotationChanged` event (record per 05 §10) sent to the calendar's existing group; **when the switch is on**, `ValidateGroupAccessAsync` authorizes a join with the same view rules as the calendar (resolver of FND-01 for the group's calendar kind: switcher-aware desk + memberships for `overview-`, `ShiftCalendarAccess` for `shifts-`, the Chores rule for `chores-`, Project-bounded areas for `oncall-`) — with the switch off the legacy join rules are unchanged; `calendar-realtime.js` dispatches `AnnotationChanged` to `window.CalendarAnnotations.onAnnotationChanged(evt)` looked up at event time (no per-page registration to forget).
- **Relevant code:** new `Pages/Api/Calendar/Annotations/{Range,Cell,FreeText,FreeTextHistory,FreeTextRestore,Note,NoteEdit,NoteDelete,NoteRestore,NoteHistory,Mode}.cshtml(.cs)` (pattern: `Pages/Api/Calendar/QuickAddDayNote.cshtml.cs`); `Hubs/CalendarHub.cs` (`CalendarAnnotationChangedEvent`, `AnnotationsBulkChangedEvent`, `NotifyAnnotationChangedAsync` on `ICalendarNotificationService` `:324-392`, `ValidateGroupAccessAsync` `:126-183`); `wwwroot/js/calendar-realtime.js` (`connection.on('AnnotationChanged' | 'AnnotationsBulkChanged', …)`); new minimal `wwwroot/js/calendar-annotations.js` defining `window.CalendarAnnotations` (UI-02/UI-03 extend it).
- **Proposed approach:** each handler: parse JSON (annotation `JsonSerializerOptions`, string enums) → `CalendarRef.TryParse` (400) → switch (404 when off) → resolver (404 if not viewable, incl. Project mismatch) → **row-id invariant** for note ids (load row → its scope → resolver 404 → authorizer 403) → validator → authorizer → service → audit (`IAuditLogService.LogAsync` with ids, kinds and text **length**, never text — DEF-AUDTXT) → publish event → JSON. `Range` refuses spans > 62 days (400). Events are never filtered by tab on the server; the client filter is in 05 §10.
- **Interfaces:** Consumes FND-01..04. Produces the JSON contracts of 05 §6; `CalendarAnnotationChangedEvent(string ScopeKey, string CalendarKey, int? TabId, string AnchorKind, DateOnly Date, int TargetId, string Kind, int Version, string ChangeType)`; `AnnotationsBulkChangedEvent(string CalendarKey, DateOnly From, DateOnly To)`; `window.CalendarAnnotations = { onAnnotationChanged(evt), onBulkChanged(evt) }` (minimal).
- **Dependencies:** FND-03, FND-04, P0-05, P0-11 (legacy events must carry no text before joins widen).
- **Steps:** [ ] page-model tests per endpoint in `UnitTests/Pages/Annotations/{Range,Cell,FreeText,FreeTextHistory,FreeTextRestore,Note,NoteEdit,NoteDelete,NoteRestore,NoteHistory,Mode}EndpointTests.cs` (pattern `UnitTests/Pages/QuickAddDayNoteTests.cs`): 404 when the switch is off; 404 cross-molecule, cross-desk (Overview) and cross-Project (incl. an Owner); **foreign `noteId` → 404, not 403**; Team-visible Overview desk: reads 200, writes 403; 403 employee writing a slot; 409 stale; 400 range > 62 days; 200 paths emit exactly one event with no text (mock `ICalendarNotificationService`) and one audit row with the real entity id and no text → [ ] `UnitTests/Hubs/CalendarHubJoinTests.cs`: switch on — `mil1` switched to desk 2 joins `overview-2`; an Assigner joins `chores-{sibling molecule}`; an AreaAdmin joins `shifts-{sibling}-{jt}`; a Project-2 user joining Project-1 groups → refused; switch off — legacy results unchanged → [ ] implement → [ ] commit `feat(annotations): API endpoints, realtime event and authorization-aware hub joins`.
- **Happy path:** `POST FreeText` (base 0) → 200 v1 → peers receive `AnnotationChanged` → `GET Cell` returns the text (UI-02 then patches cells through `GET CellFragment`).
- **Sad paths:** switch off (404), malformed scope (400), out of scope (404), forbidden (403), stale (409), oversize (400), range too wide (400), hub disconnected (existing reconnect shadow refresh).
- **Automated tests:** the endpoint and hub classes above.
- **Browser tests:** NT-27 (captured frame without text) and NT-70 (joins) run in QA-02; SH-01 uses the live path.
- **Winning criteria:** every endpoint re-derives scope server-side; no endpoint trusts client permission flags; joins follow view rights when the switch is on and are unchanged when it is off.
- **Regression risks:** middleware whitelist unchanged (prefix covered); event names must not collide with existing ones; hub join change limited to the switch-on path.
- **Switch / rollback:** switch off (endpoints answer 404; legacy join rules).
- **Evidence:** test output; a captured SignalR frame without text.
- **Status/blockers:** none (DEF-HUB is fixed here, not documented as a limitation — `04` §9.3).

### FND-06 — Interaction-mode preference persistence
- **Objective:** per user + calendar mode (D22, AC 2; DEF-QELS) — including Team, which keeps a Quick Entry toggle.
- **Model:** Sonnet.
- **Current state:** one Quick Entry flag in `localStorage` per browser (DEF-QELS); no server preference; Team has a QE toggle (`Team.cshtml:81-82`) but no annotation scope.
- **Target state:** `UserCalendarModePreferences` (column `CalendarKey`) + service + endpoint. Keys: the **CalendarKey** of an annotation calendar (a `:tab{id}` scope collapses to its calendar — PDR-13) or the mode-only key `team:{desk}` for Team (modes Regular | QuickEntry).
- **Relevant code:** `Services/Annotations/CalendarModePreferenceService.cs` (+ interface), endpoint `Pages/Api/Calendar/Annotations/Mode.cshtml(.cs)`; pattern `Services/CalendarColumnWidthService.cs` + `Pages/Api/Calendar/SaveColumnWidths.cshtml.cs`.
- **Proposed approach:** the endpoint accepts a `scope` (any valid ScopeKey or `team:{desk}`), normalizes it to the stored key, checks viewability (Team: the Team picker rule), validates the mode against the calendar's available modes.
- **Interfaces:** Produces `Task<CalendarInteractionMode> GetAsync(int userId, string calendarKey)` (default Regular), `Task SetAsync(int userId, string calendarKey, CalendarInteractionMode mode)`, `static string NormalizeKey(string scopeOrKey)`.
- **Dependencies:** FND-01, FND-02.
- **Steps:** [ ] `UnitTests/Services/Annotations/CalendarModePreferenceServiceTests.cs` (default Regular; per-calendar isolation; By Shift/By Person share `shifts:m:jt`; **`shifts:1:1:tab2` → stored and read as `shifts:1:1`**; `team:1` stores Regular/QuickEntry only; two users isolated) → [ ] `UnitTests/Pages/Annotations/ModeEndpointTests.cs` (viewable scope; FreeText on `team:` → 400; invalid mode 400; non-viewable 404) → [ ] implement → [ ] commit `feat(annotations): per-user calendar mode preference`.
- **Happy path:** set Free Text on `shifts:1:1` → reads back Free Text on All, on every tab and in By Person; `shifts:1:3` still Regular.
- **Sad paths:** invalid mode (400); non-viewable scope (404); concurrent sets (last write wins — acceptable for a preference).
- **Automated tests:** the two classes above.
- **Browser tests:** in UI-01.
- **Winning criteria:** AC 2 server part green; PDR-13 tab sharing proven.
- **Regression risks:** none.
- **Switch / rollback:** unused while the switch is off.
- **Evidence:** test output.
- **Status/blockers:** none.

### FND-07 — Draft staging for annotations (PDR-05)
- **Objective:** annotation edits made in Draft Mode are staged, visible only to the drafter, and published or discarded with the draft; clashes with live edits are resolved explicitly at commit (`04` §9.2 PDR-05; `05` §4, §5, §6, §8). This is the **approved PDR-05 exception** to "never change draft commit" (release note).
- **Model:** Strongest — transactions and concurrency on the draft commit path.
- **Current state:** Draft Mode refuses notes (Shifts disables day notes/text entries; Chores refuses note mode) [V BV-07]; `DraftLifecycle.CommitAsync` applies per-surface reconcilers inside one transaction with per-cell drift → skip, marks the session committed, commits, then broadcasts once **only if scheduling cells were applied** (`Services/DraftLifecycle.cs:70-131`); 8 tests construct `new DraftLifecycle(db, reconcilers)` and 25 call `CommitAsync(id, user)`; no `JsonStringEnumConverter` is registered (`Program.cs:469-474`).
- **Target state:** `IDraftAnnotationStaging` over `DraftAnnotationChanges`: stage Free Text / note add-edit-delete, overlay listing, `PreviewClashesAsync`, `ApplyAsync` inside the commit transaction; endpoints `/Api/Calendar/Annotations/Draft/{FreeText,Note,NoteEdit,NoteDelete,Changes,CommitPreview}`; the three commit handlers accept `annotationResolutions` and answer **409 `ANNOTATION_CLASHES`** with nothing applied when a clash has no resolution; applied changes become ordinary revisions with `ViaDraftSessionId`; the session's staged rows are **deleted inside the commit transaction**; discard cascades; `GET Cell` accepts an optional `draftSessionId` (owner only — same 404/409 rules) and overlays the drafter's staged values (UI-02's `CellFragment` reuses the same overlay).
  - **Switch off:** Draft/* endpoints answer 404; at commit the annotation pass is skipped, the session's staged rows are deleted in the same transaction and the result reports `annotationsNotPublished: n` (shown by the commit UI); **never 409** — scheduling work is never blocked by annotations.
  - **Transaction contract:** `ApplyAsync` enlists in `Database.CurrentTransaction` (never opens its own), never catches `DbUpdateException`, and returns the scopes to notify; events are sent **after** `tx.CommitAsync()` — per applied anchor, or one `AnnotationsBulkChanged(CalendarKey, From, To)` when a CalendarKey has more than 20 applied changes.
- **Relevant code:** `Services/DraftLifecycle.cs` (annotation pass before `session.Status = DraftSessionStatus.Committed`), `Services/IDraftLifecycle.cs:23`, commit handlers `Pages/Calendar/Table.cshtml.cs:1927`, `Pages/Calendar/Chores.cshtml.cs:1111`, `Pages/Calendar/OnCall.cshtml.cs:912`; new `Services/Annotations/IDraftAnnotationStaging.cs`, `DraftAnnotationStaging.cs`; `Pages/Api/Calendar/Annotations/Draft/*.cshtml(.cs)`.
- **Proposed approach:** stage = the live write's validation (FND-01/03) and authorization (FND-04) persisted as a `DraftAnnotationChange` (upsert per anchor for FreeTextSet; NoteAdd keyed by `StagedNoteKey`; NoteEdit/NoteDelete per live `CellNoteId`; `BaseVersion` = live version at first staging); scope = the draft's `CalendarKey` (calendar level + its tabs) and week; Overview has no draft. Draft endpoints and `CommitPreview` require **session owner == caller** (precedent `OnCall.cshtml.cs:873-874`) — an unknown or another user's session → 404; the caller's own session that is no longer Active (committed/discarded elsewhere) → 409 `DRAFT_INACTIVE`; `annotationResolutions` entries whose `changeId` is not in the session → 400, nothing applied. Commit: re-authorize every change, re-check versions, treat a vanished note (`CellNoteId` null) as a clash with only *keep live*, require a resolution per clash, apply, delete staged rows, collect scopes; an unresolved clash throws `AnnotationClashException` → rollback → 409 with the clash list. `DraftLifecycle` gains an **optional** constructor parameter `IDraftAnnotationStaging? annotationStaging = null` and `CommitAsync(..., IReadOnlyList<AnnotationResolution>? resolutions = null)` so existing constructions and calls compile unchanged. Resolutions bind through the annotation `JsonSerializerOptions` (`"keepLive"|"useDraft"`). Scheduling reconcilers and their skip policy are untouched.
- **Interfaces:** Consumes FND-01..05. Produces `Task<StageResult> StageFreeTextAsync(int draftSessionId, CellAnchor a, string text, int userId)`, `StageNoteAddAsync(int draftSessionId, CellAnchor a, string text, int userId)`, `StageNoteEditAsync(int draftSessionId, int cellNoteId, string text, int userId)`, `StageNoteDeleteAsync(int draftSessionId, int cellNoteId, int userId)`, `Task<IReadOnlyList<StagedAnnotationView>> GetStagedAsync(int draftSessionId)`, `Task<IReadOnlyList<AnnotationClash>> PreviewClashesAsync(int draftSessionId)`, `Task<AnnotationApplyResult> ApplyAsync(DraftSession session, IReadOnlyList<AnnotationResolution> resolutions, int actingUserId)`, `Task<int> DropStagedAsync(DraftSession session)` (switch-off path); `record AnnotationResolution(int ChangeId, AnnotationResolutionChoice Choice)` with `KeepLive | UseDraft`; `AnnotationClashException(IReadOnlyList<AnnotationClash> Clashes)`; commit result field `annotationsNotPublished`.
- **Dependencies:** FND-02, FND-03, FND-04, FND-05.
- **Steps:**
  - [ ] `UnitTests/Services/Annotations/DraftAnnotationStagingTests.cs` (SQLite fixture): stage Free Text → no live row, other users' `GetRangeAsync` unchanged, drafter's `GetStagedAsync` shows it; staging twice → one change row; anchor outside the draft's calendar or week → Invalid; caller without write permission → Forbidden; NoteAdd/Edit/Delete staging; discard deletes the changes; preview: none when live unchanged, clash when the live version moved, clash when a staged edit targets a deleted or vanished note, note adds never clash.
  - [ ] `UnitTests/Services/DraftLifecycleAnnotationTests.cs`: commit applies staged Free Text (revision with `ViaDraftSessionId`) and notes and **deletes the staged rows**; KeepLive skips; UseDraft writes a new revision (history keeps the live one); unresolved clash → exception and **nothing** applied, scheduling cells included; clash appearing after the preview → exception again; grant removed before commit → reported unauthorized, not applied; tab deactivated → tab-level change refused and reported; **switch off → scheduling applied, staged rows dropped, `annotationsNotPublished` = n, no exception**; a `DbUpdateException` inside apply surfaces (not swallowed) and rolls back; events only after commit, bulk event above 20 changes; existing draft tests unchanged.
  - [ ] Endpoint tests `UnitTests/Pages/Annotations/DraftEndpointsTests.cs` (unknown or another user's session → 404, also on `GET Cell?draftSessionId=`; own committed/discarded session → 409 `DRAFT_INACTIVE`; foreign changeId in resolutions → 400) and commit-handler tests for the three pages (409 `ANNOTATION_CLASHES` body shape).
  - [ ] Implement; full suite green; commit `feat(annotations): stage annotations in draft mode with commit-time clash resolution`.
- **Happy path:** a manager drafts week 15/11, stages "Avi all day" on Monday Morning and a note on Tuesday's header, commits; both appear live with one realtime event per anchor; colleagues saw nothing before the commit.
- **Sad paths:** live edit after staging (clash); live edit between preview and commit (409, ask again); drafter loses AssignShifts (unauthorized list); draft discarded; tab deactivated; date outside the draft week (refused at staging); switch turned off with staged rows (dropped and reported, commit succeeds).
- **Automated tests:** the classes above.
- **Browser tests:** UI-06 (`test_ui06_draft_annotations.py` on Shifts, Chores and On-Call).
- **Winning criteria:** atomic commit per request with explicit clash resolution; no live write or realtime event before commit; staged rows never outlive their session's commit; switch off never blocks a commit.
- **Regression risks:** the draft commit path for scheduling cells — covered by the existing DraftLifecycle tests and RT-06.
- **Switch / rollback:** switch off → staging refused, commits drop staged annotations with a report.
- **Evidence:** test output.
- **Status/blockers:** none.

---
## Phase 2 — Reusable interaction layer (built and browser-tested on Shifts By Shift first)

> Everything in this phase is behind the switch. With the switch off, markup, scripts and behavior stay as in the golden baseline.
> **Script order on calendar pages (switch on):** `calendar-annotations.js` (config, API client, `CalendarEditGuard`, patcher, `window.CalendarAnnotations`) → `calendar-modes.js` → `calendar-freetext-editor.js` → `calendar-cell-notes.js` → `calendar-clash-dialog.js` → `calendar-draft-commit.js` → then the existing calendar scripts. Cross-module calls always look the other module's global up **at call time** (precedent `calendar-keyboard-nav.js:194-195`), so the order is defensive, not load-bearing.

### UI-01 — Three-mode selector and activation router
- **Objective:** Regular / Quick Entry / Free Text as explicit, remembered modes (D8, D22, §3; AC 2, AC 13 mode part).
- **Model:** Strongest — couples to Quick Entry, the bottom sheet and keyboard navigation.
- **Current state:** a Quick Entry toggle (`#quickEntryToggle` in `Shifts.cshtml:270-286`, `Chores.cshtml:189`, `OnCall.cshtml:166`, `Overview.cshtml:97`, `Team.cshtml:81`) whose state is one `localStorage` flag per browser [V BV-03]; the toggle element **carries data Quick Entry depends on**: `data-can-assign` (`calendar-quick-entry.js:54-57`) gates `/` (`:1270`) and "Create chore" (`:772`), and its presence turns on Chores note mode (`:63-67, 1888-1897`); `toggle()` is not idempotent and shows a toast under JustMine (`:1919-1925`); `isActive()` exists (`:2176`); `window.quickEntryActive` is read by `calendar-realtime.js:406,475` and `keyboard-nav.js:564`; overflow-sheet clones lose listeners and ids (`calendar-tools-overflow.js:14-17,50-57`); QE is hidden on coarse pointers (`calendar-quick-entry.css:6-10`); at 412 px the toggle lives in the Tools overflow sheet [V].
- **Target state (switch on):** a segmented control rendered by `Pages/Shared/_CalendarModeSelector.cshtml` from `AnnotationConfig`: availability — Quick Entry iff today's toggle would render **and** a fine pointer is present; Free Text iff the caller has ≥1 writable anchor; initial mode server-rendered from FND-06 (no flicker); **effective mode** = stored mode limited by device capability and surface (e.g., stored Quick Entry on a phone → Regular) without overwriting the stored value. `canAssign` and the Chores note-mode flag move into page config (`AnnotationConfig.CanAssign`, `AnnotationConfig.LegacyChoreNoteMode` = false when the switch is on), so Quick Entry no longer reads them from the toggle element. Quick Entry gains an idempotent, silent `setActive(bool)` that keeps `window.quickEntryActive` in sync. Quick Entry init reads the server-rendered flag `<html data-calendar-modes="on">` (not the existence of `window.CalendarModes` — no parse-order dependency) and then skips its `localStorage` read/write — the stored value is left untouched, so a rollback restores each browser's previous Quick Entry state. Selector handlers are delegated on `document` (they work in overflow-sheet clones and close the sheet). `window.CalendarModes = { current(), effective(), set(mode), onChange(fn), registerActivation(mode, handler), routeFor(event, cell) }` — `routeFor` returns `'sheet' | 'quickEntry' | 'freeText' | 'none'` and is consulted by the bottom sheet, keyboard navigation and the Overview double-click (UI-05, OV-01); UI-03 registers the Free Text handler (no forward reference). Changing the mode first awaits `CalendarEditGuard.saveAll()`. Help modal rewritten for 3 modes, F2, Shift+F2, Alt+Enter (DEF-B6a). Team: Regular / Quick Entry only, key `team:{desk}`.
- **Relevant code:** `calendar-quick-entry.js` (`setActive`, config reads, `initFromStorage` `:1958-1966`, `localStorage` writes `:1933,1940`, help builders `:2094-2170`); `calendar-tools-overflow.js`; `Pages/Calendar/{Shifts,Chores,OnCall,Overview,Team}.cshtml` (selector partial + config); `Pages/Shared/_Layout.cshtml` (html data attribute when the switch is on).
- **Proposed approach:** keep the QE module intact; add the config-based inputs and `setActive`; the router owns activation decisions and delegates to registered handlers.
- **Interfaces:** Consumes FND-06 `POST /Api/Calendar/Annotations/Mode`. Produces `window.CalendarModes` (above), `AnnotationConfig { ScopeKey, CalendarKey, TabId, Enabled, UserId, Mode, FreeTextModeAvailable, QuickEntryAvailable, CanAssign, LegacyChoreNoteMode, DraftSessionId? }` (the effective mode is computed client-side from `Mode` and the device).
- **Dependencies:** FND-05, FND-06, P0-05.
- **Steps:**
  - [ ] `UnitTests/Pages/AnnotationConfigTests.cs` (availability follows the authorizer; `CanAssign` equals today's toggle attribute; `DraftSessionId` only for the owner of an active draft).
  - [ ] E2E `test_ui01_modes.py` (fails first): AC 2 (A → Free Text; B → Quick Entry; By Shift↔By Person keep it; reload keeps; second persona on the same profile sees Regular); NT-62 (Free Text hidden for a viewer without writable anchors; Quick Entry hidden where today's toggle is absent; stored Quick Entry on a coarse-pointer context → effective Regular, stored value unchanged); assigner keeps `/` and "Create chore"; JustMine causes no toast loop; the selector works inside the 412 px overflow sheet; mode change with a dirty editor saves first (NT-18).
  - [ ] Implement partial + JS + QE changes → stop/republish/start → `served_literal()` → E2E green in EN and HE.
  - [ ] Switch off: `compare_baseline.py` shows only the always-on delta (toggle and `localStorage` behavior unchanged).
  - [ ] Commit `feat(calendar): three interaction modes with per-calendar memory`.
- **Happy path:** manager picks Free Text on Alhut, switches to By Person, still Free Text; Text calendar remains Quick Entry.
- **Sad paths:** Free Text unavailable → option hidden; preference save fails → mode still changes locally, toast, retry on next change; Draft Mode → all three modes stay, writes go to the draft (UI-06); Just Mine unchanged.
- **Automated tests:** the page-model class above.
- **Browser tests:** `test_ui01_modes.py`.
- **Winning criteria:** AC 2 passes; switch-off diff = always-on delta.
- **Regression risks:** QE users lose the "remembered on" state once while the switch is on (default Regular — release note); QE features that read the toggle attributes (now read from config).
- **Switch / rollback:** switch off (whole feature).
- **Evidence:** E2E output, screenshots of the selector (desktop, mobile, RTL).
- **Status/blockers:** none.

### UI-02 — Server rendering of previews, note markers, inherited levels; `GET CellFragment`
- **Objective:** show annotations in cells and headers (D31, D25, D32; AC 16-17) without breaking crowded, dense or past cells.
- **Model:** Sonnet.
- **Current state:** cells render chips, badges and legacy notes only; headers render A chips (`Default.cshtml:136-234`); header `<th>` cells are not focusable (`:131-133`) and the A previews are `aria-hidden` to avoid being re-read for every cell of the column (`:145-150`); past cells/headers are dimmed with opacity 0.5/0.45 (`calendar.css:3306-3310, 2829-2832`) and today's header forces `--primary-contrast` (`:2812-2816`); on coarse pointers `+` is 36 px (`:3751-3758`) inside ~50 px of content (`:3716-3719`); the empty-slot hint is CSS content (`:4617`); month columns are 60 px (`:3725-3727`).
- **Target state:** `ExcelCalendarTableViewModel` gains `Annotations` and `AnnotationConfig` (05 §9); `Pages/Shared/Components/ExcelCalendarTable/_CellAnnotation.cshtml` renders per anchor:
  - own level: server preview (FND-03) under a two-line CSS clamp; `button.cal-annot__expand` when `HasMore` or the clamp overflows → a **portaled expand popover** (full text via `GET Cell`; never grows the row);
  - **compact variant** (month view and headers): glyph + count only; preview in the popover;
  - one compact **inherited line** (`.cal-annot--inherited`: "All: …" on a tab; "Geo: … · Tacti: …" on All; `(removed tab)`) with tab dots through `ColorUtilities.SanitizeHexColor`, and an inherited-notes indicator ("from All" / "from tabs (n)") — markers count only the viewed level;
  - `button.cal-notes-marker` in a reserved strip at the **top inline-start** corner (clear of `+` at top inline-end); the empty-slot hint stays visible;
  - writers' pencil `button.cal-annot__edit` — on hover/focus with a fine pointer, **always visible with a coarse pointer**;
  - header controls are real `<button>`s (focusable, added to keyboard navigation in UI-03); the header preview is `aria-hidden="true"` and the buttons carry the accessible names;
  - anchors carry `data-anchor-kind` (`header|person|slot|duty`), `data-anchor-target`, `data-anchor-writable` (from the authorizer — never inferred from `--readonly`/`--past` classes) and `data-annot-v` (version);
  - every chip that can carry a contextual indicator renders a hidden `button.cal-ctx-ind`, shown by the server when the linked anchor has annotations; live patches only toggle it;
  - staged values in a draft render with a "draft" marker (UI-06 supplies the data).
  - Past dimming: with annotations enabled, `calendar-annotations.css` moves the past/today dimming from the cell to its non-annotation children, so annotation layers keep full contrast; markers use explicit color tokens.
  - New endpoint **`GET /Api/Calendar/Annotations/CellFragment?scope&kind&date&target[&draftSessionId]`** → `{ version, html, indicators:[{ rowId, shiftTypeId?, hasAnnotations }] }` rendering `_CellAnnotation` for both levels; with `draftSessionId` (owner only, same 404/409 rules as Draft/*) it renders the drafter's staged values — UI-06; same pipeline as FND-05.
- **Relevant code:** `ViewComponents/ExcelCalendarTableViewComponent.cs:5-123`, `_CalendarRow.cshtml:85-306`, `Default.cshtml:122-244`; new `wwwroot/css/calendar-annotations.css` linked from each calendar page's `@section Styles` with `asp-append-version` (**add a Styles section to `OnCall.cshtml`**); `Pages/Api/Calendar/Annotations/CellFragment.cshtml(.cs)`.
- **Proposed approach:** one partial used by full renders and by `CellFragment` so server and client rendering can never drift; JS never builds annotation markup.
- **Interfaces:** Produces `_CellAnnotation` partial, `CellAnnotationView { Preview, HasMore, Version, NoteCount, CanWrite, CanAddNote, Inherited[], Staged? }`, `GET CellFragment`. Consumes `GetRangeAsync(CalendarRef.Shifts(m, jt, tabId), StartDate, EndDate)`.
- **Dependencies:** FND-03, FND-05, FND-07 (staged overlay for `draftSessionId`), UI-01 (config), P0-10 (renderer).
- **Steps:**
  - [ ] `UnitTests/ViewComponents/CellAnnotationRenderTests.cs` (P0-10 renderer): preview encoded; marker only when count > 0; pencil only when `CanWrite`; header variant = buttons + `aria-hidden` preview; compact variant; inherited line with tab name and safe dot; draft marker; data attributes present.
  - [ ] `UnitTests/Pages/ShiftsAnnotationLoadTests.cs`: annotations load only when the switch is on; the tab id is passed; the Text calendar excludes Alhut slot text.
  - [ ] `UnitTests/Pages/Annotations/CellFragmentEndpointTests.cs`: 404 off / out of scope / foreign Project; **another user's `draftSessionId` → 404** (never another drafter's staged text); html equals the partial for the same data; indicators for By Person chips. The same draft probe for `GET Cell`.
  - [ ] CSS (logical properties, dark mode, contrast rules, 60/100/136 px columns, `+` collision at 18 px and 36 px, past/today columns).
  - [ ] Performance check (`perf_check` on the `dense` profile; both parts of the 05 §14 budget — overhead with zero annotations, and markup per annotated anchor excluding text — RD-12).
  - [ ] Commit `feat(calendar): render free text previews, note markers and inherited levels`.
- **Happy path:** a slot with Free Text shows two lines and an expand control; a header with two notes shows marker "2"; on Geo the All-level header text shows as a read-only line.
- **Sad paths:** Hebrew/English mixed text (`<bdi dir="auto">`), 1000-char text, 30 lines, emoji, literal `<b>`; month view 60 px; capacity badge + marker + `+` together; crowded cell (pencil reachable); coarse pointer.
- **Automated tests:** the three classes above.
- **Browser tests:** screenshots LTR/RTL, light/dark, week/month; overlap probe (`elementFromPoint`) marker vs `+`; axe on past and today columns against the per-view baseline (NT-38); warm-cache check that `calendar-annotations.css` loads after a deploy without a hard refresh.
- **Winning criteria:** markers never overlap `+`; 2-line clamp in both directions; screen-reader names on markers and header buttons; no new contrast violations; performance thresholds met.
- **Regression risks:** cell height growth in dense grids; print stylesheet; header height publisher (`--excel-calendar-header-height`).
- **Switch / rollback:** switch off (whole feature).
- **Evidence:** screenshots and the performance JSON.
- **Status/blockers:** none.

### UI-03 — Free Text editor (portaled), Excel keys, save queue, conflicts, recovery, refresh survival
- **Objective:** the core editing experience (D9, D23, D33-D35; AC 12, 13, 14-16, 24; DEF-RQE).
- **Model:** Strongest — concurrency of saves, realtime and refresh protocol.
- **Current state:** the QE input lives inside the cell, dies on refresh, and blur discards text (BV-03); the C modal needs an explicit Save; no autosave, recovery or refresh guard exists. Couplings found by the review: `_doCalendarRefresh` reloads the page on a missing grid, non-OK response, parse or network error (`calendar-inline-edit.js:40,63,68,95`) and a fetch already in flight can swap older HTML over newer patches (`:58-75`); the writer's own event comes back (`Clients.Group` includes the sender — `CalendarHub.cs:351`); `calendar-realtime.js:613` disposes realtime on `beforeunload` and never reconnects (`:134,:325,:571-594`); several navigations bypass link capture (Draft Enter/Commit/Discard `Shifts.cshtml:791,825,846`; Chores category filter `Chores.cshtml:126`; `crossPeriod` `calendar-keyboard-nav.js:111-118`); capture-phase handlers on `+` (`calendar-bottom-sheet.js:1453-1469`) and the A trigger (`calendar-day-notes-panel.js:207-214`) stop propagation; QE and SearchableSelect act on mousedown (`calendar-quick-entry.js:363`, `searchable-select.js:64,99,152`); Alt+Arrow and Ctrl+P handlers fire regardless of focus (`Shifts.cshtml:853-867`, `Chores.cshtml:540-548`); Escape is also handled by `Overview.cshtml:411-415` and `calendar-bottom-sheet.js:161`; logout is a POST from `_Layout.cshtml:563,649` and `Logout.cshtml` renders after sign-out without a user id; Chores' only refresh protection skips while a `.quick-entry-input` exists (`Chores.cshtml:367`).
- **Target state:** `wwwroot/js/calendar-freetext-editor.js` exposing `window.CalendarFreeTextEditor = { open(anchor, opts), isOpen(), isDirty(), saveIfDirty() /* Promise<boolean> */, close() }` where `anchor = { scope, kind, date, target }` (`kind` = `header|person|slot|duty`) and `opts = { pendingText?, pendingMode? /* "append"|"replace" */, readOnly? }`; registers itself with `CalendarModes.registerActivation('freeText', …)`.
  - **Overlay:** `textarea` appended to `body`, `dir="auto"`, `maxlength` 1000, live counter near the limit; repositioned on grid/window scroll, resize, `visualViewport` changes, a `ResizeObserver` on the anchor and the sticky thead, and after `calendar:grid-refreshed`; clipped to the visible grid; min width 220 px, flips sides near an edge; z-order (low → high): grid, sticky thead, pinned notes aside, editor overlay and expand popover, bottom sheet, modal dialogs (FeedbackModal, clash dialog). The header shows the target level ("This tab: Geo" / "Whole calendar") and "draft" when staging.
  - **Key table (05 §9):** Enter = save + next writable anchor down the column (skips read-only, absent and identical mirrored anchors; at the column end the editor closes and focus stays on the cell); Tab = save + next writable anchor in reading direction (RTL: leftwards — PDR-16), wrapping to the next row; Shift variants reverse; **Alt+Enter** newline (full-screen mobile editor: Enter = newline, explicit Save/Cancel); Escape = discard unsaved changes only; F2 opens on the focused cell (body or header) in any mode for writers, Shift+F2 = add note; IME composition respected. **Escape always targets the top-most layer** (the z-order, high → low): modal dialogs (FeedbackModal, clash dialog, the Overview C modal) → bottom sheet → expand popover → editor → notes aside; an editor that was reopened after a failed save never discards on Escape without a FeedbackModal confirmation. Page shortcuts (Alt+Arrow period navigation, Ctrl+P) ignore events whose target is a textarea/input/contenteditable. Writability comes from `data-anchor-writable`.
  - **Save protocol:** per-anchor queue — Enter/Tab enqueue the save and move on at once; one in-flight save per anchor; a save queued behind another on the **same** anchor takes its `baseVersion` from the previous save's response (never the editor's stale base — a user never conflicts with their own earlier save); on failure (409/4xx/5xx/network) the editor reopens that anchor with the local text, the retry/conflict panel and an "unsaved" mark; text typed in the next anchor is unaffected. **In-flight hold:** the server publishes the event before it answers, so `AnnotationChanged` events for an anchor with a save in flight are held and evaluated when that save resolves; the tab records `lastSavedVersion[AnchorKey]` and an event with a version ≤ that value is its **own echo** and is ignored (events are never filtered by user id — the same user's other tab must update).
  - **Autosave and actions:** click outside saves; **action interception** at window capture phase, only for in-grid action targets (`+`, A trigger, chip ×, note marker — links belong to the navigation guard below, so each target has exactly one owner): stop the event, await `CalendarEditGuard.saveAll()` (the whole queue, not only the current anchor), close the editor, replay `el.click()` (none of today's capture handlers checks `isTrusted`); if any save fails the action is skipped and the failed anchor's editor reopens with its panel. No global `pointerdown.preventDefault()`.
  - **Navigation guard** (sole owner of links): `CalendarEditGuard.navigate(urlOrFn)` awaits `saveAll()` before every navigation: capture-phase `a[href]` in `.cal-page` (mode, tab and view links included), wrappers of `updateCalendarFilters`/`navigateToDate`, tab and mode links, Draft Enter/Commit/Discard on all three draft pages, the Chores category filter, `crossPeriod`; a blocked `<select>` navigation restores the previous value. `beforeunload` warning while dirty.
  - **Realtime lifetime (switch on):** `calendar-realtime.js` chooses at load, from `<html data-calendar-modes>`, between `pagehide` (switch on) and today's `beforeunload` (switch off) for `dispose`, so "Stay on page" keeps realtime alive. Today `dispose` nulls `connection`/`currentGroup`, sets `isDisposing` for good and clears the shadow-refresh timer that is created only once at load (`:571-601`), and `setupVisibilityHandler` adds listeners on every call (`:453-481`) — so a new `CalendarRealtime.resume()` (called on `pageshow` with `persisted`) keeps the original options, resets the disposal state, never adds visibility listeners twice, restarts the timer and runs a guarded catch-up refresh.
  - **Conflict panel:** local text and server text (who/when): *Keep mine* / *Use theirs* / *Edit merged*.
  - **Draft recovery:** `localStorage` key `sm.annot.draft.v1:{userId}:{AnchorKey}:{tabId}` (`tabId` per browser tab, from `sessionStorage`) holding `{text, baseVersion, savedAt}`, written on input (debounced), removed on save; on open the newest draft for that anchor across tab ids is offered when newer than the server version; a `storage` event for the same anchor shows "being edited in another tab"; the two layout logout forms clear `sm.annot.draft.v1:{userId}:*` in a submit handler, and `Pages/Auth/Logout.cshtml` (rendered after sign-out) clears every `sm.annot.draft.v1:*` key; at page load, entries of other user ids or older than 14 days are purged (covers Griffin/ADFS logout and session expiry).
  - **Refresh survival — `CalendarEditGuard`** (in `calendar-annotations.js`; active only when the switch is on): registry of open inputs — the Free Text editor, the notes aside's note editor **and the Quick Entry input** (QE registers it; dirty = non-empty value or composing); `shouldDeferRefresh()` is true only while a registered input is **dirty or composing** (a clean open editor never blocks live updates); `_doCalendarRefresh` checks the guard again after its fetch resolves and routes its `location.reload()` fallbacks through the guard (deferred while dirty, replayed after close); after `calendar:grid-refreshed` anchors whose `data-annot-v` went backwards are re-fetched; with nothing registered the refresh behaves exactly as today.
  - **Patcher** (`window.CalendarAnnotations.onAnnotationChanged`): level filter of 05 §10; for the open anchor — dirty → "changed elsewhere" (the save will 409), clean → refresh in place; other anchors → `GET CellFragment` → patch **every** matching element (mirrored rows) only inside annotation containers and toggle the server-pre-rendered hidden `button.cal-ctx-ind` of matching chips (by shift type + date — JS never builds markup), preserving focus, dropping responses older than `data-annot-v`; refreshes an open notes aside for that anchor; `AnnotationsBulkChanged` → guarded grid refresh.
  - **Build and switch check (switch on):** `_Layout` emits `<meta name="sm-build" content="…">` and `<meta name="sm-annotations" content="on|off">`; an in-place refresh whose HTML carries a different build **or switch state** shows a reload prompt (future deploys; a switch flip while tabs are open).
- **Relevant code:** `calendar-inline-edit.js` (guard hook), `calendar-keyboard-nav.js:30,166-212` (F2/Enter routing, header targets), `calendar-realtime.js:571-613`, `calendar-quick-entry.js` (guard registration), `Pages/Shared/_Layout.cshtml:563,649`, `Pages/Auth/Logout.cshtml`, the page scripts listed above.
- **Proposed approach:** all protocol pieces live in `calendar-annotations.js` (guard, queue, patcher) so every page gets the same behavior; page scripts only call `CalendarEditGuard.navigate`.
- **Interfaces:** Consumes `GET Cell`, `GET CellFragment`, `POST FreeText`, `GET FreeTextHistory`. Produces `window.CalendarFreeTextEditor` and `window.CalendarEditGuard = { register(input), unregister(input), shouldDeferRefresh(), flushDeferred(), saveAll(), navigate(urlOrFn) }`.
- **Dependencies:** UI-01, UI-02, FND-05.
- **Steps:**
  - [ ] E2E `test_ui03_editor_keys.py`: the key table in LTR and RTL incl. row end, column end, an employee who can write only their own row, the mobile full-screen editor, Escape priority, page shortcuts ignored while typing; focus lands on the moved-to cell (NT-19).
  - [ ] `test_ui03_autosave_and_nav.py`: click outside saves; week navigation, Draft Enter, the Chores category select and `crossPeriod` save first; forced 500 (route interception) keeps the text, blocks navigation and restores the select; **AC 13** (`+` with a dirty editor → saved → editor closed → sheet opens; assign; chip × twice) and a failing save → sheet not opened — also when an **earlier** anchor's queued save fails after `+` (the failed editor reopens; Escape on it asks before discarding); NT-09, NT-10.
  - [ ] `test_ui03_conflict.py`: two contexts, stale save → conflict panel with both texts; each resolution; own echo never shows "changed elsewhere" — including Enter then Shift+Enter back onto an anchor whose save is still in flight (server delayed by route interception) and typing; two saves queued on one anchor → no 409; the same user's second tab updates (NT-07, NT-76).
  - [ ] `test_ui03_refresh_survival.py`: S2 typing in the editor **and** in a Quick Entry input; S1 assigns, saves annotations, commits a Draft, the hub reconnects → S2 text, caret, focus intact; deferred refresh applied after close; a refresh fetch failing while S2 is dirty → no reload; `window.__calendarRefreshCount` (Development only) unchanged while dirty (NT-12, NT-37).
  - [ ] `test_ui03_recovery.py`: type, close the tab, reopen → offered; second tab → "being edited in another tab"; logout through the layout form clears; another user's drafts never offered (NT-11).
  - [ ] `test_ui03_realtime_after_stay.py`: dirty editor, navigate, choose "Stay" → realtime still delivers events; back/forward navigation restored from the back-forward cache → `resume()` reconnects once (no duplicate listeners) and a catch-up refresh runs.
  - [ ] **AC 12 (Shifts part)** in Free Text mode: a person's name, "vacation" and "day at beach" stay literal; zero requests to scheduling endpoints; DB counts unchanged (NT-26).
  - [ ] **NT-64:** F2 and the pencil open the editor in Regular and Quick Entry without changing the mode.
  - [ ] Implement → all green → commit `feat(calendar): free text editor with save queue, conflicts and refresh survival`.
- **Happy path:** type "Dana until 12:00; Avi afterward", Tab → saved, next cell opens immediately.
- **Sad paths:** network failure, 403 (permission revoked mid-session), 409, 404 (calendar no longer viewable or the switch turned off — the text is kept with "notes are switched off — copy your text", NT-57), browser refresh, navigation, very long text, emoji/RTL, read-only target, a lazily hidden row, a cell removed by a refresh (keep the editor with a "row no longer displayed" notice, allow save/cancel).
- **Automated tests:** C# coverage is in FND-03/05; this task is browser-tested (no JS unit framework in the repo).
- **Browser tests:** the eight E2E items above.
- **Winning criteria:** AC 12 (Shifts part), 13, 14, 15, 16 (editor part), 24 (editor part) pass; zero full-grid swaps while dirty; realtime survives a cancelled navigation.
- **Regression risks:** deferral must never starve refreshes when nothing is dirty; Quick Entry behavior unchanged except that it survives refreshes while the switch is on.
- **Switch / rollback:** switch off (guard inactive, realtime lifetime and refresh paths as today).
- **Evidence:** E2E logs + a GIF of refresh survival.
- **Status/blockers:** none.

### UI-04 — Cell Notes: marker, Add Note, pinned panel, mobile full screen, deep link, history
- **Objective:** D10-D12, D24-D26, D37; AC 17-18.
- **Model:** Sonnet.
- **Current state:** only the A day-notes panel exists (`calendar-day-notes-panel.js`) — modal, header-only.
- **Target state:** `wwwroot/js/calendar-cell-notes.js` (`window.CalendarCellNotes = { openPanel(anchor), addNote(anchor, opts) }`, `opts = { pendingText? }`): marker click / Shift+F2 / "Add note" opens a desktop **non-modal pinned `<aside>`** (portaled; survives refresh) showing owning calendar label, level, date, cell identity, notes grouped by level (this level per rules; the other level read-only — "from All" / "from tabs"), author, text, created/updated, actions from server flags (`canEdit`, `canDelete`); Add Note for every viewer with note permission; moderators see Delete (never Edit); deleted-note text — including its earlier revisions — only for the author and moderators (PDR-15); the panel stays pinned while ordinary cells are selected; switching anchor or closing protects unsaved note edits (its note editor registers with `CalendarEditGuard`); refreshes on `AnnotationChanged` for its anchor; history view per note and for Free Text; deep link `?notes={kind}:{yyyy-MM-dd}:{target}` (kind as string); narrow screens use `Pages/Calendar/Notes.cshtml` (`/Calendar/Notes?scope=…&kind=…&date=…&target=…`, full-screen). Team-visible Overview desks open read-only; the "Open in Overview" link renders only when the viewer can open that desk's Overview (`permissions.canOpenSource`). In a draft, writes go to `Draft/*` (UI-06).
- **Relevant code:** `calendar-day-notes-panel.js` (portal pattern), `Default.cshtml:359-392`, new `Pages/Calendar/Notes.cshtml(.cs)`.
- **Proposed approach:** reuse the portal pattern; all labels and actions from `GET Cell`.
- **Interfaces:** Consumes the note endpoints of FND-05. Produces `window.CalendarCellNotes`.
- **Dependencies:** FND-05, UI-02, UI-03 (guard).
- **Steps:** [ ] `UnitTests/Pages/CalendarNotesPageTests.cs` (404 outside scope incl. foreign Project, no title/count leak; renders for a viewer; Team-visible desk read-only, no source link without Overview access) → [ ] E2E `test_ui04_notes_panel.py` (first note via Add Note; marker 1; second author → 2; author edits; other author cannot; moderator deletes → 1, history "deleted by moderator", text hidden from others incl. older revisions; author restores; panel pinned while clicking other cells; deep link reopens; mobile full screen; Escape order; RTL side) → implement → [ ] commit `feat(calendar): cell notes panel with history and deep links`.
- **Happy path:** manager clicks marker "3" on Monday Morning; the panel lists three notes; adding a fourth updates the marker to 4.
- **Sad paths:** unauthorized deep link → 404 page; deleted note not counted; concurrent edit → 409; panel open during refresh; RTL panel side (inline-end).
- **Automated tests:** the page class above.
- **Browser tests:** `test_ui04_notes_panel.py`.
- **Winning criteria:** AC 17, 18 pass; counts equal readable notes.
- **Regression risks:** z-index with sticky headers (portal avoids the thead stacking context).
- **Switch / rollback:** switch off (whole feature).
- **Evidence:** E2E output + screenshots desktop/mobile.
- **Status/blockers:** none.

### UI-05 — Touch routing and accessibility
- **Objective:** usable Free Text, Quick Entry and notes on touch, hybrid devices and keyboard-only (spec §3, §7.8; DEF-TOUCH, DEF-A11Y for new UI).
- **Model:** Sonnet.
- **Current state:** touch-capable devices route every cell click to the bottom sheet in capture phase (`calendar-bottom-sheet.js:78-82,1406-1431`, DEF-TOUCH); on a touch-capable desktop used with a mouse the QE toggle is hidden at 1600 px, a mouse click opens the sheet instead of QE or the Chores note box, and an Overview double-click opens the C editor **and** the sheet (BV-20); notes have no ARIA; header cells are not focusable.
- **Target state:** routing uses the event's `pointerType` (captured on `pointerdown`) in **every** mode through `CalendarModes.routeFor` — the bottom-sheet capture handler asks the router and opens only when it answers `'sheet'`; the per-calendar Regular click/tap table of 05 §9 (Chores: Regular click **and** tap open the Free Text editor for writers or "Add note" otherwise, `+` opens the sheet; Shifts/On-Call: Regular keeps today's behavior, tap opens the sheet; Overview: double-click / pencil open the editor, tap opens the sheet; Team: read-only, tap as today); the Quick Entry option is offered whenever a fine pointer is present (`any-pointer: fine`): the selector's option uses its own markup (not `.quick-entry-toggle`), so the coarse-pointer `display:none !important` rule of `calendar-quick-entry.css:6-10` — linked in the Scripts section, after the Styles section — cannot hide it, and its visibility rule lives in `calendar-annotations.css`; narrow touch screens use the full-screen editor; ARIA: editor `aria-label` "Free text — {row}, {date}", markers with counts, cell and marker names include **date + row + entry type**, panel landmarks, a live region for save/conflict status, focus moves into dialogs/full-screen editor and returns on close, every delete/expand control keyboard-reachable (no `tabindex=-1`), focusable header buttons in keyboard navigation.
- **Relevant code:** `calendar-bottom-sheet.js:78-82,1406-1431`, `calendar-modes.js`, `calendar-freetext-editor.js`, `calendar-cell-notes.js`, `calendar-keyboard-nav.js`, `calendar-quick-entry.css:6-10`.
- **Proposed approach:** one routing decision point (`routeFor`) for click, dblclick, tap, Enter and F2.
- **Interfaces:** Consumes `CalendarModes.routeFor(event, cell)`.
- **Dependencies:** UI-03, UI-04.
- **Steps:** [ ] E2E `test_ui05_touch.py` (412 px touch: Free Text tap opens the full-screen editor and saves; Regular tap follows the per-calendar table; desktop with `navigator.maxTouchPoints` patched to 1 via `add_init_script` + mouse: QE option visible, Free Text click opens the inline editor, Overview double-click opens only the editor) → [ ] `test_ui05_a11y.py` (local axe vs the per-view baseline incl. past/today columns; keyboard-only walkthrough: edit, add note, header F2, panel close) → implement → [ ] commit `feat(calendar): touch and accessible annotation interactions`.
- **Happy path:** a phone user taps a cell in Free Text mode, types in the full-screen editor, saves.
- **Sad paths:** hybrid pen/touch/mouse switching; rotation while editing; on-screen keyboard covering the editor (scroll into view).
- **Automated tests:** none server-side.
- **Browser tests:** the two E2E files above (NT-20, NT-38).
- **Winning criteria:** AC 24 (touch/keyboard part) passes; no new axe violations vs the per-view baseline.
- **Regression risks:** existing touch users of the `+` sheet (Regular mode unchanged where the table says so).
- **Switch / rollback:** switch off (whole feature).
- **Evidence:** E2E output, screenshots.
- **Status/blockers:** real touch hardware and a real screen reader (NVDA/Narrator) are checked in QA-02 or explicitly deferred there (UA-03/UA-04) — **explicit deferment**.

### UI-06 — Draft staging UI (Shifts, Chores, On-Call)
- **Objective:** the client side of PDR-05 — staging from the editor and the notes panel, staged rendering, and the commit clash step on all three draft calendars (FND-07 is server-only).
- **Model:** Strongest — commit flow races and three page integrations.
- **Current state:** the commit UIs are inline scripts that treat any `!data.success` as a generic error (`Shifts.cshtml:796-838`, `Chores.cshtml:503-525`, `OnCall.cshtml:480-503`); `FeedbackModal` offers only `show` and a yes/no `confirm` (`feedback-modal.js:397-448,509`); Quick Entry blocks "Add day note" in drafts (`calendar-quick-entry.js:806-813,1415-1421`); `GET Cell` serves live data.
- **Target state (switch on):**
  - While the page is in an active draft (`AnnotationConfig.DraftSessionId`), the editor and the notes panel write to `Draft/*`; `GET Cell` and `GET CellFragment` called with `draftSessionId` (from `AnnotationConfig.DraftSessionId`) return the drafter's staged values with a "draft" marker; a live change to an anchor that has a staged change shows a "changed live" badge instead of overwriting the staged display.
  - New `wwwroot/js/calendar-clash-dialog.js`: `window.CalendarClashDialog.choose(clashes) → Promise<AnnotationResolution[] | null>` — per clash the live text (who/when) and the draft text, *Keep live* / *Use draft* (vanished note: *Keep live* only), keyboard accessible, RTL, FeedbackModal styling.
  - New `wwwroot/js/calendar-draft-commit.js`: `window.CalendarDraftCommit.commit({ commitUrl, payload })` = flush (`CalendarEditGuard.saveAll()` incl. pending staged saves) → `GET Draft/CommitPreview` → dialog when clashes exist → POST commit with `annotationResolutions` → on 409 `ANNOTATION_CLASHES` re-run the dialog with the returned list → show the existing result summary plus `annotationsNotPublished` when present.
  - The three inline commit handlers call it; with the switch off they keep today's flow and only add the `annotationsNotPublished` message when it is > 0 (reachable only after a rollback with drafts in flight — NT-56).
  - Quick Entry "Add day note" inside a draft opens the header editor/notes targeting `Draft/*` (SH-03 routes it).
- **Relevant code:** the inline commit scripts above; `calendar-freetext-editor.js`, `calendar-cell-notes.js`; `Draft/*` endpoints (FND-07).
- **Proposed approach:** one shared commit module; pages pass their commit URL and payload.
- **Interfaces:** Produces `window.CalendarClashDialog`, `window.CalendarDraftCommit`. Consumes FND-07 endpoints and commit handlers.
- **Dependencies:** UI-03, UI-04, FND-07.
- **Steps:** [ ] E2E `test_ui06_draft_annotations.py` on **Shifts, Chores and On-Call**: staged text invisible to S2 and no event before commit (NT-45); commit dialog with one clash; Keep live / Use draft outcomes; a live edit between preview and commit → 409 → the dialog asks again, nothing applied (NT-46, NT-59); discard → nothing remains; commit while the editor is dirty → flushed into the draft first; drafter loses the grant → reported (NT-47); switch off with staged rows → commit succeeds and reports "not published" (NT-56) → implement → [ ] commit `feat(calendar): stage annotations in drafts with a commit clash dialog`.
- **Happy path:** a manager stages notes in a draft, commits, resolves one clash, and everyone sees the result after commit.
- **Sad paths:** commit raced by an in-flight staged save (flush first); `DRAFT_INACTIVE` during staging (draft committed elsewhere → editor keeps text, message); dialog cancelled (nothing committed).
- **Automated tests:** covered by FND-07 server tests; `UnitTests/Pages/AnnotationConfigTests.cs` (DraftSessionId exposure).
- **Browser tests:** above, on all three calendars.
- **Winning criteria:** NT-29, NT-45, NT-46, NT-47, NT-56, NT-59 pass on all three calendars.
- **Regression risks:** the scheduling commit flow (RT-06 on all three calendars).
- **Switch / rollback:** switch off (today's commit flow).
- **Evidence:** E2E log with screenshots of the clash dialog (LTR/RTL).
- **Status/blockers:** none.

---
## Phase 3 — Calendar integrations (one vertical slice at a time; all behind the switch)

> Legacy create endpoints answer **HTTP 400** with `{ success:false, error:"LEGACY_WRITE_DISABLED", message:"<localized: notes changed — reload the page>" }` while the switch is on. 400 is the status the old A client displays verbatim (`calendar-inline-edit.js:749-764`); the old B client (`:686-692`) and the old Overview modal (`Overview.cshtml:360-374`) show their generic error text — accepted for tabs left open across the deploy (MIG-04, NT-66; the release note asks users to reload open tabs). Nothing is written in any case.

### SH-01 — Shifts By Shift: slot and header Free Text + Cell Notes; headers on row-less calendars
- **Objective:** first complete slice (§2.1; AC 1, 3, 4, 7 slot part, 16).
- **Model:** Sonnet.
- **Current state:** no slot/header annotations; header only shows A chips; no grid when 0 rows (`Shifts.cshtml:337`) [V BV-05].
- **Target state (switch on):** ShiftSlot anchors on every `shift-{id}` cell, header anchors on every date; identity per level — `shifts:{m}:{jt|tech}` on All, `…:tab{id}` on a tab (PDR-01); empty cells annotatable; rows rendered on every tab (HOME/OFFLINE/shared) annotatable on each level; when `Rows` is empty the page still renders the grid header so header annotations stay reachable; legacy A chips remain; slot Free Text by assigners (incl. area-wide types per RD-03) while every viewer with note permission adds notes; shared rows labeled "this calendar / this tab".
- **Relevant code:** `Shifts.cshtml.cs` `OnGetAsync` (`:194-400`), `BuildShiftBasedCalendarAsync` (`:502-644`); `Shifts.cshtml:337-371` (empty state — render `ExcelCalendarTable` with zero rows when the switch is on).
- **Proposed approach:** the page model fills `Annotations` and `AnnotationConfig` (UI-02) from `GetRangeAsync(CalendarRef.Shifts(m, jt, tabId), …)` and `GetPermissionsAsync`.
- **Interfaces:** Consumes FND-01..05, UI-01..05.
- **Dependencies:** UI-01..UI-05, FND-04.
- **Steps:** [ ] Shifts part of `UnitTests/Services/Annotations/AnnotationPermissionEquivalenceTests.cs` (view flags == endpoint decisions for every persona × anchor × level) → [ ] `UnitTests/Pages/ShiftsRowlessHeaderTests.cs` (zero rows + switch on → header model present; switch off → today's empty state) → [ ] E2E `test_sh01.py`: AC 1 (header text in both views of A, not B, not Chores); AC 3 (row-less calendar header editable by an assigner); AC 4 (empty Morning slot: Free Text + two notes; `ShiftInstances`/`ShiftAssignments` counts unchanged; assign then remove → annotations remain); NT-06 (shared "Tactical Morning" isolation); NT-41/42 (two levels on molecule 1 / Alhut with Geo and Tacti, deactivate/reactivate Geo, HOME row annotatable on a tab); AC 16 (12-line text in week and month; past/today/future writes by an assigner; the employee sees the text with no editor on the slot and can add a note) → implement → [ ] commit `feat(shifts): slot and header annotations on By Shift`.
- **Happy path:** assigner writes "Dana until 12:00; Avi afterward" on Monday Morning; reload; By Person; back — still on the slot.
- **Sad paths:** employee (read-only Free Text) sees text without a pencil but can add a note; other-molecule admin cannot reach (404); Tech calendar; Draft Mode (staged — UI-06); Capacity Mode badges + markers; past date allowed for annotations while the past-date assignment rule is unchanged.
- **Automated tests:** the two classes above.
- **Browser tests:** `test_sh01.py`.
- **Winning criteria:** listed ACs and NTs pass; DB proves no instance/assignment side effects.
- **Regression risks:** Shifts render time (+2 queries), empty-state UX.
- **Switch / rollback:** switch off (whole feature).
- **Evidence:** E2E output, DB counts before/after, screenshots.
- **Status/blockers:** none.

### SH-02 — Shifts By Person: person-day annotations and cross-view contextual indicators
- **Objective:** §2.2; D19, D30, D32; AC 5, 6, 7.
- **Model:** Sonnet.
- **Current state:** By Person shows shift chips, B chips with ×, read-only C chips and chore/duty context chips; no person-day Free Text or indicators [V BV-02/07].
- **Target state (switch on):** PersonDay anchors on `user-{id}` cells per level (mirrored rows show the same anchor); header anchors identical to By Shift; By Person shift chips show `cal-ctx-ind` when the slot (shift type, date) of this calendar/level has Free Text or notes — click opens that slot's annotations; By Shift person chips show `cal-ctx-ind` when that person's PersonDay of this calendar has annotations; **no** synthetic rows; the By Person corner marker counts only person-day notes; person-day Free Text = Self ∨ assigner, notes by any viewer with note permission (PDR-03); on a tab, the tab's person-day value is editable and the calendar-level value read-only (PDR-01). `GET CellFragment` returns the indicator flags so live patches update chips too.
- **Relevant code:** `Shifts.cshtml.cs` `BuildUserBasedCalendarAsync` (`:646-965`), `BuildCellsForUser` (`:1349-1459`), `BuildCellsForShiftType` (`:1250-1336`); chip markup `_CalendarRow.cshtml:162-270` (indicator inside the chip; none on `is-busy-elsewhere` ghosts, which are `pointer-events:none`).
- **Proposed approach:** indicator flags computed from the same range map as the cells.
- **Interfaces:** Consumes the range map and `CellFragment.indicators`.
- **Dependencies:** SH-01.
- **Steps:** [ ] `UnitTests/Pages/ShiftsIndicatorTests.cs` (flags from the same range map; ghost chips carry no indicator; mirrored rows share counts) → [ ] E2E `test_sh02.py`: AC 5 (Dana+Avi on Morning, slot text, both By Person chips show an indicator to the same record; person Free Text untouched), AC 6 (Dana person-day text: By Shift indicator only on days she is assigned; no synthetic row), AC 7 (3 slot notes → slot marker 3; By Person indicator; By Person corner marker counts only person-day notes); a live slot change updates the By Person chip indicator in another session → implement → [ ] commit `feat(shifts): person-day annotations and cross-view indicators`.
- **Happy path:** Dana's "Arriving at 10:00" appears in her By Person cell; By Shift shows an indicator beside her Morning chip.
- **Sad paths:** person on two shifts the same day (two chips, two indicators, same person-day); trainee chips; HOME chips; person removed from the roster after writing; distribution-list grouping.
- **Automated tests:** the class above.
- **Browser tests:** `test_sh02.py`.
- **Winning criteria:** ACs 5–7 pass in two sessions.
- **Regression risks:** chip width in 100 px columns (the indicator must not crush names).
- **Switch / rollback:** switch off (whole feature).
- **Evidence:** E2E output + screenshots.
- **Status/blockers:** none.

### SH-03 — Quick Entry "Add day note" opens the header editor or Add note; A creation gated
- **Objective:** D15; §3 "Quick Entry / Add Day Note"; AC 21 (part).
- **Model:** Sonnet.
- **Current state:** `selectItem('day-note')` → `quickAddDayNote` → new A row (`calendar-quick-entry.js:1497-1512`) [V BV-02]; Quick Entry refuses "Add day note" in drafts (`:806-813,1415-1421`); Hebrew "יום בים" falls through to "Add day note" (DEF-HEQE, BV-22).
- **Target state (switch on):** choosing the option — assigners: `CalendarFreeTextEditor.open({ scope, kind:'header', date, target:0 }, { pendingText })`; if the header already has text the editor shows **saved text and the suggested addition separately** with *Append* / *Replace* / *Cancel* — never auto-overwrites; everyone else: `CalendarCellNotes.addNote({ scope, kind:'header', date, target:0 }, { pendingText })` (PDR-02). Inside a draft the same actions target `Draft/*` (UI-06). The action stays an explicit pick (never the Tab/Enter auto-selected fallback — P0-03). `POST /Api/Calendar/QuickAddDayNote` answers 400 `LEGACY_WRITE_DISABLED` (phase note above).
- **Relevant code:** `calendar-quick-entry.js:806-813,854-889,1415-1421,1497-1512`; `Pages/Api/Calendar/QuickAddDayNote.cshtml.cs:68-301` (switch check before insert).
- **Proposed approach:** Quick Entry looks up `window.CalendarFreeTextEditor` / `window.CalendarCellNotes` at selection time.
- **Interfaces:** Consumes `CalendarFreeTextEditor.open`, `CalendarCellNotes.addNote(anchor, { pendingText })`.
- **Dependencies:** SH-01, P0-03, UI-04, UI-06 (draft case).
- **Steps:** [ ] `UnitTests/Pages/QuickAddDayNoteLegacyGateTests.cs` (switch on → 400 `LEGACY_WRITE_DISABLED` with message and no row; switch off → unchanged 200) → [ ] E2E `test_sh03.py` (empty header: pending text prefilled → save; non-empty: Append keeps both, Replace, Cancel leaves saved text; zero new `CalendarDayNotes`; non-assigner → Add note with the pending text (NT-50); Hebrew "יום בים" never writes without an explicit pick (NT-40); inside a draft → staged) → [ ] `test_sh03_old_client.py` (route interception serves the `e02fd55` JS: the old "Add day note" shows the server's reload message; nothing written — NT-66) → implement → [ ] commit `feat(shifts): quick entry day note opens the header editor`.
- **Happy path:** assigner types "Fire drill 10:00" in Quick Entry on By Shift, picks "Add day note", the header editor opens pre-filled, Enter saves the header Free Text.
- **Sad paths:** header already has text; caller not an assigner; old cached JS posts `QuickAddDayNote` → 400 with the reload message.
- **Automated tests:** the class above.
- **Browser tests:** the two E2E files above.
- **Winning criteria:** AC 21 (Add Day Note clause) passes; legacy A chips still render and delete.
- **Regression risks:** Quick Entry dropdown ordering and Enter auto-select (unchanged except P0-03).
- **Switch / rollback:** switch off restores A creation.
- **Evidence:** E2E output; DB showing zero new `CalendarDayNotes`.
- **Status/blockers:** none.

### CH-01 — Chores: person-day and header annotations; Regular click opens Free Text or Add note; B creation gated
- **Objective:** §2.3; D20; AC 8, 12 (Chores part), 21 (Chores clause).
- **Model:** Sonnet.
- **Current state:** Regular click on a person cell opens the B note box (`isChoreNoteMode` `calendar-quick-entry.js:63-83`) [V BV-02]; scope uses the claim company, not the switched desk (DEF-CCL, `Chores.cshtml.cs:133-163,326`, BV-19); today every employee writes B on any colleague (04 §9.1).
- **Target state (switch on):** PersonDay + header anchors `chores:{m}`; Regular click and tap (05 §9 table) on a cell the caller may write (own row, or any row for AssignChores holders — area-wide for Assigners) open the Chores Free Text editor; on a colleague's cell without that right they open **Add note** (Cell Notes) — never a dead editor; a Free Text-mode click on a read-only cell shows a hint plus Add note; Free Text never turns into "Create chore"; Quick Entry mode unchanged for assigners (note mode removed: `LegacyChoreNoteMode=false`); own molecule and desk-scoped projections resolved switcher-aware (`ITenantResolver`); `QuickAddTextEntry` answers 400 `LEGACY_WRITE_DISABLED`; legacy B chips remain (LEG-03 adds details); Chores drafts stage annotations (UI-06).
- **Relevant code:** `Pages/Calendar/Chores.cshtml.cs:121-361`; `Chores.cshtml:189-200,262-275`; `calendar-quick-entry.js` note mode; `Pages/Api/Calendar/QuickAddTextEntry.cshtml.cs`.
- **Proposed approach:** the router's Regular click handler for Chores asks the anchor's `data-anchor-writable` to choose editor vs Add note.
- **Interfaces:** Consumes UI-01..UI-04.
- **Dependencies:** UI-01..UI-05, FND-04.
- **Steps:** [ ] `UnitTests/Pages/ChoresAnnotationTests.cs` (scope switcher-aware with `mil1` switched; annotations loaded for `chores:m`; switch on → B create 400; switch off → unchanged) → [ ] Chores part of the equivalence test → [ ] E2E `test_ch01.py`: AC 8 ("Meeting until 16:00" in Chores Free Text, absent from Shifts/Overview); Regular click opens Free Text (no `CalendarTextEntries` row); AC 12 Chores part (typing "vacation" or a person's name stays literal — no `QuickAddChore`/`QuickAddTimeOff` request); header annotations without rows; employee on own row → editor; employee on a colleague → Add note (NT-74) → implement → [ ] commit `feat(chores): chores-local annotations; regular click writes free text or adds a note`.
- **Happy path:** assigner clicks Dana's Monday on Chores (Regular) → Free Text editor → "Meeting until 16:00" → saved; no chore created.
- **Sad paths:** non-chore-doers have no row (no anchor); Draft Mode; switched desk.
- **Automated tests:** the class above + equivalence.
- **Browser tests:** `test_ch01.py`.
- **Winning criteria:** AC 8, AC 12 (Chores part) and the Chores clause of AC 21 pass.
- **Regression risks:** users of QE-off note mode now write Free Text or notes (intended — release note); Chores draft refusal wording.
- **Switch / rollback:** switch off restores note mode and B creation.
- **Evidence:** E2E output; DB counts (`CalendarTextEntries` unchanged, `CalendarFreeTexts` +1).
- **Status/blockers:** none.

### CH-02 — Chores live refresh in place (no page reload)
- **Objective:** AC 24 on Chores (DEF-RLD) without losing Quick Entry input.
- **Model:** Sonnet.
- **Current state:** realtime refresh calls `location.reload()` unless a `.quick-entry-input` exists; skipped refreshes are never replayed (`Chores.cshtml:340-400`, check at `:367`) [C].
- **Target state (switch on):** `refreshCalendarData` calls `triggerCalendarRefresh()` (in-place swap through `CalendarEditGuard`, which protects the Free Text editor, the notes editor and the Quick Entry input); deferred refreshes are replayed after close; the Chores draft-staging reload stays. **Switch off:** today's reload path, unchanged.
- **Relevant code:** `Pages/Calendar/Chores.cshtml:340-400`; `wwwroot/js/calendar-inline-edit.js:19-97`; `calendar-annotations.js` guard (UI-03).
- **Proposed approach:** branch on `AnnotationConfig.Enabled`.
- **Interfaces:** Consumes `triggerCalendarRefresh`, `CalendarEditGuard`.
- **Dependencies:** CH-01, UI-03.
- **Steps:** [ ] E2E `test_ch02_inplace_refresh.py` (two sessions: S2 typing in Free Text **and**, separately, in a Quick Entry chore-title input; S1 creates a chore → S2 keeps the text; after closing, S2 sees the chore without a reload — `performance.getEntriesByType('navigation')[0].type` stays `navigate`; switch off → reload behavior identical to the baseline) fails → implement → passes → [ ] RT-03/RT-06 re-run → [ ] commit `fix(chores): refresh the grid in place instead of reloading`.
- **Happy path:** a peer's chore appears without a page flash; an open editor or QE input is untouched.
- **Sad paths:** fetch failure → reload only when nothing is dirty; repeated events coalesce (one in flight + one trailing).
- **Automated tests:** none server-side (JS only).
- **Browser tests:** E2E above.
- **Winning criteria:** no reload while an editor or QE input is dirty; chores visible after close.
- **Regression risks:** collapsed groups/lazy rows/row reorder re-binding after swaps (`calendar:grid-refreshed` listeners — RT-08).
- **Switch / rollback:** switch off (reload path).
- **Evidence:** E2E log with navigation types; screenshot.
- **Status/blockers:** none.

### OD-01 — On-Duty: duty-slot and header annotations
- **Objective:** §2.4; AC 23 (part); PDR-05 on On-Call.
- **Model:** Sonnet.
- **Current state:** no duty-slot or header annotations; Quick Entry free text yields "No matches" [V]; B/C badges show for assigned people [V BV-07c].
- **Target state (switch on):** DutySlot anchors on `dutytype-{n}` cells and header anchors, scope `onduty:{areaId}` for areas the resolver allows (Project-bounded — FND-01; the page may still list other Projects' areas for ViewAllAreas holders, DEF-OCAREA: those grids show "annotations unavailable for this area"); disabled when no area; Free Text writers = on-call editors of that area (`CanEditOnCallAreaAsync`, incl. Assigners whose desk-scoped grant lies in the area; self-scoped grants excluded — PDR-14); Cell Notes by any viewer with note permission (Trainees: notes yes, Free Text no); legacy B/C badges unchanged; E handled by P0-01/EVT-04; slot text stays when the assignee changes; **On-Call drafts stage duty annotations** (UI-06 covers On-Call).
- **Relevant code:** `OnCall.cshtml.cs:123-494,551-611`; `OnCall.cshtml:225-259`; area list `:250-310`.
- **Proposed approach:** page model as SH-01; permissions from FND-04.
- **Interfaces:** Consumes FND-01..05, UI layer.
- **Dependencies:** UI-01..UI-06 (UI-06 for the draft case), FND-04 (and through it P0-07).
- **Steps:** [ ] `UnitTests/Pages/OnCallAnnotationTests.cs` (scope from `AreaId`; no area → none; Project-2 area → none; On-Duty part of the equivalence test) → [ ] E2E `test_od01.py` (Hakam/date Free Text survives an assignee change; note count; employee with EditOnCallCalendar writes duty Free Text in own area; Trainee: Free Text read-only, note allowed; another area independent text; Project-2 user and other-area user cannot read or write `onduty:1` (NT-34, NT-55); staged duty annotation in a draft (with UI-06)) → implement → [ ] commit `feat(oncall): duty-slot and header annotations`.
- **Happy path:** "Backup if Noa sick" on Hakam 19/10 stays while assignees change.
- **Sad paths:** custom duty type deactivated later (anchor kept, row hidden); user without area; officer-rank errors unchanged.
- **Automated tests:** page + equivalence tests.
- **Browser tests:** `test_od01.py`.
- **Winning criteria:** duty annotations independent of assignments; area and Project isolation proven.
- **Regression risks:** On-Call grid height with markers (3 rows only).
- **Switch / rollback:** switch off (whole feature).
- **Evidence:** E2E output, DB rows `ScopeKey='onduty:1'`.
- **Status/blockers:** none.

### OD-02 — On-Call live refresh in place and duty broadcasts
- **Objective:** AC 24 on On-Call (DEF-RLD, DEF-OCRT) — RD-01: duty changes reach peers.
- **Model:** Sonnet.
- **Current state:** `OnCall.cshtml:320-365` refreshes only on `OnCallChanged` and then calls `location.reload()` (only when an area is selected); `NotifyOnCallChangedAsync` (`Hubs/CalendarHub.cs:384`) has **no callers**, and the draft-duty reconciler returns no groups and broadcasts nothing (`Services/DraftDutyService.cs:164-172`) → peers never see duty changes (BV-13). The event record `CalendarOnCallChangedEvent` (`CalendarHub.cs:310-318`) carries ids, date, type and change type — no notes.
- **Target state (switch on):** every successful duty create/update/cancel from the P0-07 writer inventory (`CreateForActorAsync`, `CancelForActorAsync`, REST `OnDutyApiService` create/update/delete, `DutyRotationService`, the draft-duty reconciler via `NotifyGroupsFor`/`BroadcastAsync`) sends one `OnCallChanged` to `oncall-{areaId}` after its transaction commits (best-effort); the page refreshes in place through `CalendarEditGuard` and replays after editors close. **Switch off:** nothing is sent and the page reloads as today.
- **Relevant code:** the writer inventory in P0-07; `Pages/Calendar/OnCall.cshtml:320-365`; `Services/DraftDutyService.cs:164-172`.
- **Proposed approach:** one helper `IOnCallBroadcaster.NotifyAsync(int areaId, CalendarOnCallChangedEvent evt)` that checks `IAnnotationFeature` and swallows notification failures (logged), called by each writer.
- **Interfaces:** Produces `IOnCallBroadcaster`.
- **Dependencies:** OD-01, UI-03, P0-07.
- **Steps:** [ ] `UnitTests/Services/OnCallBroadcastTests.cs` (each writer: switch on → exactly one event to `oncall-{area}` with no notes; switch off → none; a failed send does not fail the write) → [ ] E2E `test_od02_inplace_refresh.py` (S2 typing in Free Text **and** in Quick Entry on On-Call; S1 assigns a duty → S2 keeps the text; after closing, the duty appears without a reload; a REST duty create updates peers; switch off → no event, no reload — baseline) → implement → [ ] RT-04 re-run → [ ] commit `feat(oncall): live duty updates refresh in place`.
- **Happy path:** a colleague's duty assignment appears in every open On-Call view of that area within seconds.
- **Sad paths:** no area selected (returns early — keep); fetch failure → reload only when nothing is dirty; rotation run creating many duties (events coalesce on the client).
- **Automated tests:** the class above.
- **Browser tests:** E2E above.
- **Winning criteria:** AC 24 on On-Call passes; no reload while dirty.
- **Regression risks:** draft overlay rendering after swaps (RT-06).
- **Switch / rollback:** switch off (no broadcasts, reload path).
- **Evidence:** E2E log; captured `OnCallChanged` frames.
- **Status/blockers:** none.

### OV-01 — Overview: desk-scoped person-day and header annotations; double-click opens Free Text; C creation gated
- **Objective:** §2.5; D17, D18, D21; AC 10 (Overview part), 21 (Overview clause).
- **Model:** Sonnet.
- **Current state:** double-click is bound **per cell** at load and opens the C modal (`Overview.cshtml:385-408`); C hidden behind chips (fixed in P0-04); Quick Entry on blocks double-click (DEF-QEDBL) [V]; C unreachable on touch [V]; Overview shows `+` to non-managers, opening a dead-end sheet (DEF-OVPLUS, BV-23).
- **Target state:** one **delegated** `dblclick` handler on the document replaces the per-cell binding: switch on → `CalendarModes.routeFor` (Regular double-click and F2 → Overview Free Text editor; Quick Entry mode → time-off commands unchanged); switch off → the legacy C modal (works on any cell, including cells swapped in later), and the cells keep today's `excel-calendar-cell--editable` marking (`Overview.cshtml:405`) so the switch-off baseline is unchanged. With the switch on: PersonDay + header anchors `overview:{active desk}`; Free Text writers = WriteOverviewNotes holders of the desk per D21 (incl. the date header — the spec names WriteOverviewNotes for Overview, which is broader than PDR-02's "assigners" for Shifts/Chores/On-Duty shared cells; release note); Overview Free Text never hidden by chips; `SaveNote` refuses to **create** a C (400 `LEGACY_WRITE_DISABLED`) but still edits/deletes an existing C (LEG-02 moves this UI into Legacy details); the grid header renders with 0 rows; Regular mode offers no `+` action the viewer cannot perform; Overview has no Draft Mode.
- **Relevant code:** `Overview.cshtml.cs:93-306`, `Overview.cshtml:152-414`, `OverviewCalendarBuilder.cs:48-115,305-409`.
- **Proposed approach:** page model as SH-01; the router owns activation.
- **Interfaces:** Consumes FND-01..05, UI layer.
- **Dependencies:** UI-01..UI-05.
- **Steps:** [ ] `UnitTests/Pages/OverviewAnnotationTests.cs` (scope = switcher-aware desk; subject in desk; switch on → create-C 400; edit existing C 200; switch off unchanged) → [ ] Overview part of the equivalence test → [ ] E2E `test_ov01.py` (desk text independent from the Shifts header text — AC 1 last clause; text visible with a shift chip; Quick Entry-mode double-click does not hijack editing; touch Free Text tap opens the editor; an employee writes the Overview date-header Free Text of their desk (NT-65); no `+` for a non-manager; switch off: C double-click works before and after a live update) → implement → [ ] commit `feat(overview): desk-scoped annotations; double-click writes free text`.
- **Happy path:** desk manager double-clicks Dana's Tuesday, writes "Back after lunch", it stays visible beside her shift chip.
- **Sad paths:** subject from another desk (404); switched desk; legacy C present on the same cell (both visible, distinct styles).
- **Automated tests:** page + equivalence tests.
- **Browser tests:** `test_ov01.py`.
- **Winning criteria:** AC 10 (Overview) and AC 21 (Overview clause) pass; zero new `CalendarTextEntries` rows.
- **Regression risks:** Overview time-off Quick Entry (RT-05).
- **Switch / rollback:** switch off (legacy modal through the delegated handler).
- **Evidence:** E2E output, DB counts.
- **Status/blockers:** none.

### OV-02 — Overview live refresh in place and keyboard navigation
- **Objective:** AC 24 on Overview; Excel keys need cell navigation.
- **Model:** Sonnet.
- **Current state:** `Overview.cshtml:232-300` → `location.reload()` on live events [V BV-03]; `calendar-keyboard-nav.js` not loaded [V BV-05].
- **Target state (switch on):** in-place `triggerCalendarRefresh()` via the guard (editor, notes editor and Quick Entry input survive); keyboard navigation loaded on Overview with Enter per mode (Regular → Free Text editor, Quick Entry → QE input). **Switch off:** reload as today, no keyboard script.
- **Relevant code:** `Pages/Calendar/Overview.cshtml:232-300`; `calendar-keyboard-nav.js:166-212`.
- **Proposed approach:** branch on `AnnotationConfig.Enabled`.
- **Interfaces:** Consumes the guard and the router.
- **Dependencies:** UI-03, OV-01.
- **Steps:** [ ] E2E `test_ov02.py` (two sessions: the editor and a QE input survive a peer's save, no reload; keyboard-only: arrows, Enter opens the editor, Tab moves; switch off → reload as baseline) fails → implement → passes → [ ] commit `feat(overview): in-place refresh and keyboard navigation`.
- **Happy path:** a keyboard-only desk manager edits a week of notes.
- **Sad paths:** fetch failure → reload only when nothing is dirty; RTL arrows.
- **Automated tests:** none server-side.
- **Browser tests:** E2E above.
- **Winning criteria:** no reloads while dirty; keyboard flow complete.
- **Regression risks:** Overview print and the time-off sheet.
- **Switch / rollback:** switch off.
- **Evidence:** E2E log.
- **Status/blockers:** Team keyboard navigation stays out of scope (Team has no Free Text mode) — **explicit deferment**.

### EVT-03 — Time-off and chores projection consistency for authorized cross-desk views (built before TM-01)
- **Objective:** D5, D28; AC 11; DEF-TEAMX.
- **Model:** Sonnet.
- **Current state:** person-day overlays use all approved requests of the user (good); the Overview/Team builder uses tenant-filtered `TimeOffRequests` and `Chores`, so Team for another desk drops them [V BV-06, BV-24].
- **Target state (switch on):** `OverviewCalendarBuilder.LoadVacationsAsync`/`LoadChoresAsync` use `IgnoreQueryFilters()` over the already-authorized row users (SECURITY-AUDITED comment), de-duplicate fan-out copies by `LeaveGroupId ?? Id`; status filter stays `Approved` (never Pending or `PendingSecondApproval`); "After" rendered as today (PDR-06). **Switch off:** today's tenant-filtered loads.
- **Relevant code:** `Services/OverviewCalendarBuilder.cs:117-151,248-277`.
- **Proposed approach:** the builder receives the authorized row-user set from its caller (Overview/Team page models already authorize the desk) and filters strictly by it.
- **Interfaces:** none new.
- **Dependencies:** P0-05.
- **Steps:** [ ] `UnitTests/Services/OverviewCalendarBuilderTimeOffTests.cs` (cross-desk Team shows approved leave + Day-at label + chores; pending and PendingSecondApproval hidden; two fan-out copies render once; **a viewer who cannot open that desk's Team gets no data** — page-level 403/empty; rows outside the authorized user set never loaded; switch off → today's result) → implement → [ ] E2E: Day-at for a desk-1 user visible to a desk-2 director on Team(desk 1); pending request invisible everywhere; **AC 11 other-molecule clause** (molecule-2 subject viewed by `areaadmin` on Team of that desk and on Shifts By Person of molecule 2); unauthorized viewer sees nothing (NT-58) → [ ] commit `fix(team): show approved time off and chores for authorized cross-desk views`.
- **Happy path:** desk-2 director planning on Team(desk 1) sees Dana's approved vacation.
- **Sad paths:** declined/canceled requests; multi-day ranges crossing the visible window; fan-out copies.
- **Automated tests:** the class above (positive **and** negative).
- **Browser tests:** E2E above.
- **Winning criteria:** AC 11 rows of 07 pass; negative tests green.
- **Regression risks:** Overview counts if de-duplication is wrong (tested).
- **Switch / rollback:** switch off.
- **Evidence:** test output, screenshots.
- **Status/blockers:** none.

### TM-01 — Team: read-only projection of authorized Overview annotations and legacy C
- **Objective:** §2.6; D16, D41; AC 10 (Team part); RD-06.
- **Model:** Sonnet.
- **Current state:** Team shows C only for the viewer's own desk (tenant filter — `CalendarTextEntryService.cs:193-201`, used at `OverviewCalendarBuilder.cs:62`) [V BV-05]; own-desk Team hid C behind chips until P0-04; no realtime script (`Team.cshtml:227-240`); read-only grid; the picker uses `GetShiftVisibleCompanyIdsAsync` (`Team.cshtml.cs:160`).
- **Target state (switch on):** Team loads the Overview annotations of `SelectedCompanyId` when the caller can open **that desk's Team** (the picker rule — the same rule FND-01 uses for read-only Overview scope, PDR-04); renders them read-only (band + marker, label "from Overview"); clicking opens the read-only notes panel (UI-04) whose "Open in Overview" link renders only when the viewer can open that desk's Overview; no Team storage, no Free Text mode, no pencil; **legacy C** for that desk shown read-only under the same rule (RD-06) through an authorized cross-desk loader (`IgnoreQueryFilters` + the Team rule, SECURITY-AUDITED); refresh on load and on `visibilitychange` through `CalendarEditGuard` (Team has no realtime; with the switch on it loads `calendar-annotations.js`, and its Quick Entry time-off input registers with the guard so a refresh never closes typed text); Team mode key `team:{desk}` (FND-06); `data-calendar-surface="team"`.
- **Relevant code:** `Team.cshtml.cs:137-300`, `OverviewCalendarBuilder` (range loading), `CalendarTextEntryService.cs:193-201`, `Team.cshtml`.
- **Proposed approach:** reuse the Overview range read through the resolver's read-only Team path; no new write surface.
- **Interfaces:** Consumes FND-01 (read-only Overview scope), UI-02/UI-04.
- **Dependencies:** OV-01, FND-04, EVT-03, UI-04.
- **Steps:** [ ] `UnitTests/Pages/TeamAnnotationProjectionTests.cs` (authorized desk → projected incl. legacy C; unauthorized desk → none and no counts; writes against a Team-projected desk → 403; own desk unchanged) → [ ] E2E `test_tm01.py` (own desk read-only, including cells with chips; cross-desk director sees desk 1's Overview annotations **and C** read-only (NT-48); the Overview link only when allowed; unauthorized desk shows nothing (NT-05)) → implement → [ ] commit `feat(team): read-only projection of overview annotations`.
- **Happy path:** a lead sees desk notes for their desk's Alhut team without editing; a molecule-wide director plans another desk's week with its notes visible.
- **Sad paths:** cross-desk viewer without Overview access (no link); job type with zero users (header projection still shown when the grid renders).
- **Automated tests:** the class above.
- **Browser tests:** `test_tm01.py`.
- **Winning criteria:** AC 10 Team clause; NT-05; NT-48.
- **Regression risks:** Team saved views and time-off entry (`CanEnterTimeOff`).
- **Switch / rollback:** switch off (today's Team).
- **Evidence:** E2E output.
- **Status/blockers:** none.

---
## Phase 4 — Structured-event projections (no change to scheduling rules; all behind the switch)

### EVT-01 — Same-molecule filter for cross-calendar assignment badges
- **Objective:** D27, D29; AC 9 ("no automatic regular-assignment badge in unrelated Molecule N").
- **Model:** Sonnet.
- **Current state:** `ShiftCalendarService.GetOverlaysAsync` (`:445-600`) loads **all** chores, on-duties and shift assignments of the molecule's users regardless of where they belong [C].
- **Target state (switch on):** chores filtered to `Chore.MoleculeId == m` (legacy `MoleculeId NULL` → the chore company's molecule); "other shifts" only for shift types whose `MoleculeId == m` or area types of `m`'s area; on-duty unchanged (area-level, and the person is a row of `m`). Time off unchanged (EVT-03). **Switch off:** today's overlays.
- **Relevant code:** `Services/ShiftCalendarService.cs:445-600`; consumers `Shifts.cshtml.cs:721`, `Chores.cshtml.cs:308`, `Pages/Api/Calendar/GetShiftsData.cshtml.cs:101`.
- **Proposed approach:** the filter is internal to `GetOverlaysAsync`, gated by `IAnnotationFeature`.
- **Interfaces:** `GetOverlaysAsync(int moleculeId, DateOnly start, DateOnly end)` signature unchanged.
- **Dependencies:** P0-05.
- **Steps:** [ ] `UnitTests/Services/ShiftCalendarServiceOverlayScopeTests.cs` (SQLite: user of molecule 1 with a chore stamped molecule 2 → absent on molecule 1 overlays; legacy null-molecule chore → resolved via company; area shift type present; switch off → unchanged) → implement → [ ] commit `feat(calendar): cross-calendar badges stay within the molecule`.
- **Happy path:** Dana's chore in M shows on Shifts By Person of M.
- **Sad paths:** multi-company users (rosters are home-desk based — 02 §2.3); legacy chores.
- **Automated tests:** the class above + existing `ShiftCalendarServiceTests`.
- **Browser tests:** AC 9 E2E (a chore stamped for molecule 2 through the DB fixture writer).
- **Winning criteria:** AC 9 molecule clause.
- **Regression risks:** a planner who relied on seeing a person's other-molecule shifts (the spec wants them hidden).
- **Switch / rollback:** switch off.
- **Evidence:** test output, screenshot.
- **Status/blockers:** none.

### EVT-04 — Read-only assignment details (D, E, F) for shift, chore and duty chips
- **Objective:** D14, D43; AC 22.
- **Model:** Sonnet.
- **Current state:** chips have no details view; `Chore.Notes` visible only on `/My`; `OnDuty.Notes` nowhere (and was CSS, fixed in P0-01); `ShiftAssignment.Note` only as a By-Person sub-label; context chips are overlays with `Id=0` [V].
- **Target state (switch on):** clicking a chip body (not ×, not indicator) opens a read-only popover from `GET /Api/Calendar/Annotations/AssignmentDetails?type=shift|chore|duty&id=&scope=` — or, for overlay chips with `Id=0`, `&user=&date=` (resolution by **(type, user, date)** is mandatory) — showing title/type/times/assignee and the assignment-specific note as text. Read rule (row-id invariant): load the assignment; it must be **displayed in the given scope** (shift: its shift type renders on that calendar/level; chore: same molecule on Chores, or an EVT-01-visible overlay of a row user on Shifts By Person; duty: same area on On-Call, or a row user's overlay) and the caller must be able to view that scope; otherwise 404. No editing.
- **Relevant code:** new `Services/Annotations/AssignmentDetailsService.cs`, `Pages/Api/Calendar/Annotations/AssignmentDetails.cshtml(.cs)`, `wwwroot/js/calendar-assignment-details.js`.
- **Proposed approach:** reuse the validator's renderability predicates and EVT-01's overlay filter so "displayed in scope" means exactly what the grid shows.
- **Interfaces:** Produces `IAssignmentDetailsService.GetAsync(string type, int? id, int? userId, DateOnly? date, CalendarContext ctx)`.
- **Dependencies:** FND-04, EVT-01.
- **Steps:** [ ] `UnitTests/Services/Annotations/AssignmentDetailsServiceTests.cs` (chore notes, duty notes as plain text, shift note; (type, user, date) resolution; canceled → 404) and `UnitTests/Pages/Annotations/AssignmentDetailsEndpointTests.cs` (other molecule / other Project / not displayed in scope → 404; switch off → 404) → [ ] E2E (seed via existing APIs as in BV-04; details show text; HTML-special characters encoded; ×, trainee `+`, drag/reorder still work) → implement → [ ] commit `feat(calendar): read-only assignment details`.
- **Happy path:** a manager clicks a duty chip and reads "Auto-assigned from rotation …".
- **Sad paths:** canceled assignment (404); chip of a staged draft (no id and not live → no details control).
- **Automated tests:** the two classes above.
- **Browser tests:** E2E above (NT-24).
- **Winning criteria:** AC 22 passes; REST/import paths untouched (existing tests green).
- **Regression risks:** chip click previously did nothing — `×`, trainee `+`, and drag/reorder must still work.
- **Switch / rollback:** switch off.
- **Evidence:** E2E output, screenshot.
- **Status/blockers:** none.

### EVT-02 — Read-only context badges show identity (titles) and open details
- **Objective:** D27; spec §9 "don't obscure assignment identity further" (DEF-B4 for new badges).
- **Model:** Sonnet.
- **Current state:** the chore overlay item name = type name when typed (`ShiftCalendarService.cs:558-566`) [C]; context chips are non-removable (`Id=0`) [V].
- **Target state (switch on):** chore context badges (Shifts By Person) show the typed chore's title (`FyiOverlayItem` name `"{Type} · {Title}"`); shift commitment chips (Chores) keep name + times; all context badges stay non-removable (`IsCommitment`) and open EVT-04 details (by type, user, date).
- **Relevant code:** `ShiftCalendarService.cs:558-566`; `Shifts.cshtml.cs:1395-1418`; `Chores.cshtml.cs:676-717`.
- **Proposed approach:** label change inside the gated overlay path.
- **Interfaces:** none new.
- **Dependencies:** EVT-01, EVT-04.
- **Steps:** [ ] `UnitTests/Pages/ContextBadgeIdentityTests.cs` (chip names/tooltips; switch off unchanged) → [ ] E2E (activate a test chore type on the isolated copy; the typed chore's title shows in the Shifts By Person badge; click opens details) → implement → [ ] commit `feat(calendar): context badges keep assignment identity`.
- **Happy path:** "Kitchen · Night cleanup" badge on Dana's Shifts cell.
- **Sad paths:** very long titles (ellipsis + tooltip); Hebrew titles.
- **Automated tests:** the class above.
- **Browser tests:** E2E above.
- **Winning criteria:** no context badge loses the assignment title.
- **Regression risks:** chip width in 100 px columns.
- **Switch / rollback:** switch off.
- **Evidence:** screenshot.
- **Status/blockers:** the legacy Chores chip title (DEF-B4 on the Chores calendar itself) is a **separate** ticket — **explicit deferment**.

---

## Phase 5 — Legacy and integration hardening

> `GET /Api/Calendar/Annotations/LegacyNote?type=A|B|C&id=&scope=` (LEG-01..03) follows the row-id invariant: load the note with `IgnoreQueryFilters()` (SECURITY-AUDITED), check that it is displayed in the given scope under that type's rule below, check the caller can view that scope — otherwise 404.

### LEG-01 — Legacy Note details for A (day notes)
- **Objective:** D13, D36, D40; AC 20 (A part).
- **Model:** Sonnet.
- **Current state:** A chips + panel with per-note delete [V BV-02/05]; not distinguished from new annotations.
- **Target state (switch on):** header A chips get a distinct "legacy" style and label; the day-notes panel (`calendar-day-notes-panel.js`) becomes "Legacy day notes" with the original delete rule (`DeleteDayNote`); no edit. Read rule for `LegacyNote?type=A`: the note's own calendar (molecule, job type, tab semantics of `CalendarDayNoteService`) is the scope and is viewable by the caller. Styles in `calendar-annotations.css` (CSS cache rule).
- **Relevant code:** `Default.cshtml:136-234,359-392`; `calendar-day-notes-panel.js`; `ExcelCalendarTableViewModel.CanDeleteDayNote`.
- **Proposed approach:** class + label switch on the existing chips.
- **Interfaces:** Produces the `LegacyNote` endpoint scaffold (`Pages/Api/Calendar/Annotations/LegacyNote.cshtml(.cs)`: row-id invariant, per-type dispatch, 404 rules — shared by LEG-02/LEG-03) and its A branch; A details stay in the restyled day-notes panel.
- **Dependencies:** UI-02, P0-10.
- **Steps:** [ ] render test `UnitTests/ViewComponents/LegacyDayNoteRenderTests.cs` (legacy class + label when the switch is on; none when off) + extend `DayNoteDeleteVisibilityTests` (rule unchanged) + `UnitTests/Pages/Annotations/LegacyNoteEndpointTests.cs` (A: viewable calendar 200; other molecule / Project 404) → [ ] E2E (chip opens the legacy panel; delete per persona unchanged) → [ ] commit `feat(shifts): legacy day notes clearly labelled`.
- **Happy path:** the header shows new Free Text and a separately styled legacy chip.
- **Sad paths:** many legacy notes (overflow trigger); deactivated tab badge.
- **Automated tests:** the classes above.
- **Browser tests:** E2E above.
- **Winning criteria:** legacy chips distinguishable; rights unchanged.
- **Regression risks:** variable header height (`--excel-calendar-header-height` publisher).
- **Switch / rollback:** switch off.
- **Evidence:** screenshots.
- **Status/blockers:** none.

### LEG-02 — Legacy Note details for C (overview notes)
- **Objective:** D13, D17, D40; AC 20 (C part); DEF-COVR (display); RD-06.
- **Model:** Sonnet.
- **Current state:** C edited through the double-click modal; hidden-text defect fixed by P0-04; Team shows C only for the viewer's desk until TM-01 [V]; any WriteOverviewNotes holder can overwrite a colleague's C while `CreatedByUserId` keeps the original author (DEF-COVR).
- **Target state (switch on):** clicking a C element (Overview, Team, By Person chip, By Shift/On-Call 📋 badge) opens Legacy Note details (`LegacyNote?type=C`): read rule = the subject's desk is the caller's active desk (Overview) or a desk the caller can open on Team (read-only, RD-06); the details show the text and "last updated <date>" — **never** claiming authorship (DEF-COVR); Overview writers (today's rights, active desk) can edit/delete the **existing** note through a new handler `Overview?handler=SaveLegacyNote` that requires the note id and refuses creation; audit with the real id and no text (P0-11 rule); legacy last-write-wins kept.
- **Relevant code:** `Overview.cshtml.cs:227-306` (keep `SaveNote` for switch-off), `CalendarTextEntryService.cs:144-201`.
- **Proposed approach:** one details component for every surface; actions from the server.
- **Interfaces:** Produces the C branch of `LegacyNote`; `Overview?handler=SaveLegacyNote`.
- **Dependencies:** OV-01, TM-01, LEG-01 (endpoint scaffold), EVT-04 (details popover module).
- **Steps:** [ ] `UnitTests/Pages/OverviewLegacyNoteTests.cs` (edit existing 200; unknown or missing id 404; other desk 404; Team-visible desk read-only (edit 403); audit row with the real id and no text; "last updated" shown, no author claim) → [ ] E2E `test_leg02.py` (open C details from Overview, from Team cross-desk (read-only), from a By Person chip and from a By Shift 📋 badge; edit on Overview; refused edit from Team) → [ ] commit `feat(overview): legacy note details with original rights`.
- **Happy path:** a desk manager corrects an old C through Legacy details.
- **Sad paths:** concurrent edits (legacy last-write-wins — no new promise); deleted subject.
- **Automated tests:** the class above.
- **Browser tests:** `test_leg02.py`.
- **Winning criteria:** C rights unchanged; no C creation path left while the switch is on, on every desk that has an Overview calendar (FX-6, LEG-02 review M-3: a desk with no molecule has no `overview:{desk}` scope to write Free Text into, so it still creates through the legacy modal - a deliberate OV-01 decision, not widened by LEG-02); authorship never misattributed.
- **Regression risks:** personal-data export of C unchanged (RT-11).
- **Switch / rollback:** switch off.
- **Evidence:** E2E output.
- **Status/blockers:** none.

### LEG-03 — Legacy Note details for B (person text entries) on every view
- **Objective:** D13, D40; AC 20 (B part).
- **Model:** Sonnet.
- **Current state:** × only on Chores and By Person; badges elsewhere have no actions [V]; per-viewer removability computed only on Chores (`Chores.cshtml.cs:562-614`).
- **Target state (switch on):** every B chip/badge (Chores, By Person, By Shift, On-Call, Overview, Team) opens Legacy Note details (`LegacyNote?type=B`) showing text, author, date; read rule = the B's subject is a row of the given scope and the caller can view that scope; delete offered exactly when `DeleteTextEntry` would allow it — `IsRemovableByViewer` computed for all calendars via a shared helper `LegacyTextEntryRemovability.ComputeAsync` (extracted from Chores).
- **Relevant code:** `Chores.cshtml.cs:562-614` (extract), `Shifts.cshtml.cs`, `OnCall.cshtml.cs`, `OverviewCalendarBuilder.cs`, `DeleteTextEntry.cshtml.cs:96-118`.
- **Proposed approach:** extract, then reuse.
- **Interfaces:** Produces `LegacyTextEntryRemovability.ComputeAsync(...)`, the B branch of `LegacyNote`.
- **Dependencies:** UI-02, LEG-01 (endpoint scaffold), EVT-04 (details popover module).
- **Steps:** [ ] `UnitTests/Pages/LegacyTextEntryRemovabilityEquivalenceTests.cs` (view rule == `DeleteTextEntry` rule for every persona) + B cases in `LegacyNoteEndpointTests` (subject not a row of the scope → 404) → [ ] E2E `test_leg03.py` (an assigner removes an outdated B from a By Shift badge; an employee opens B details read-only on Overview; a cross-desk viewer per the rules) → [ ] commit `feat(calendar): legacy person notes manageable from every view`.
- **Happy path:** an assigner removes an outdated B note from the By Shift badge.
- **Sad paths:** note on a deactivated user's row; cross-desk viewer (delete only per rules).
- **Automated tests:** the classes above; existing `ChoresTextEntryRemovabilityTests` unchanged.
- **Browser tests:** `test_leg03.py`.
- **Winning criteria:** no × that 403s; no hidden × the server would allow.
- **Regression risks:** existing Chores removability tests.
- **Switch / rollback:** switch off.
- **Evidence:** equivalence test output.
- **Status/blockers:** none.

### LEG-04 — Optional "Notify relevant people"
- **Objective:** D38; AC 19 — without carrying text past the read scope.
- **Model:** Sonnet.
- **Current state:** new annotations do not exist; B creation notifies the subject automatically (legacy behavior, unchanged); B emails use the writer's language, an always-English footer and no author (DEF-MAIL, BV-15).
- **Target state (switch on):** silent by default; in the notes panel / Free Text editor an explicit *Notify relevant people* opens a preview (`GET NotifyPreview`): sender must pass `CanNotify` (= can create a note on the anchor); candidate recipients — PersonDay → subject unless self; ShiftSlot → users assigned to that shift/date in this calendar; DutySlot → users on that duty/date in this area; DateHeader → not offered — then **filtered by `FilterRecipientsAsync`** (each recipient must be able to read the cell; dropped people are listed as "cannot see this cell" and not notified); channels (in-app; email per existing preferences); *Send* posts the preview token (HMAC over anchor + recipient ids + source version) → the server re-resolves and must match. Notification and email carry **no annotation text** — calendar, date, cell, sender name and a deep link that re-authorizes; email subject/body/footer in the **recipient's** `PreferredLanguage`. New `NotificationType` value **appended** to `Models/Support/Enums.cs`; rate limit (20 sends per user per hour); audit (ids only).
- **Relevant code:** `Services/NotificationService.cs:57,176` (`NotifyAsync`), `Services/Notifications/NotificationCategory.cs`, `Models/Support/Enums.cs:60`, `BusyService.cs:930-961` (HMAC token precedent), `ShiftCalendarAccess.cs:22-25` (shared/area types — why the read filter matters).
- **Proposed approach:** `IAnnotationNotifyService` resolves candidates, filters through the authorizer, issues and verifies tokens.
- **Interfaces:** Produces `IAnnotationNotifyService { PreviewAsync(anchor, noteId?, userId); SendAsync(previewToken, userId); }`.
- **Dependencies:** UI-03, UI-04, FND-04, P0-06 (mail sink).
- **Steps:** [ ] `UnitTests/Services/Annotations/AnnotationNotifyServiceTests.cs` (recipient resolution per anchor; a recipient outside the read scope is dropped; token mismatch rejected; sender without `CanNotify` → 403; rate limit; notification and email bodies contain no annotation text; he-IL writer → en-US recipient rendered in English with the author named) → [ ] E2E `test_leg04.py` (preview lists exact names; cancel sends nothing; send creates one in-app notification per recipient; the mail sink captures emails without note text — NT-39, NT-71) → [ ] commit `feat(annotations): optional notify with recipient preview`.
- **Happy path:** an assigner notifies Dana and Avi about the split-shift explanation; they open the deep link and read it.
- **Sad paths:** recipients changed between preview and send (token mismatch → refresh preview); self-only anchor; email disabled; rate limit reached.
- **Automated tests:** the class above.
- **Browser tests:** `test_leg04.py`.
- **Winning criteria:** AC 19 passes; zero notifications without explicit confirmation; no text outside the read scope.
- **Regression risks:** notification preferences/mutes (`NotificationCategoryMute`).
- **Switch / rollback:** switch off.
- **Evidence:** DB `UserNotifications` rows, mail-sink capture, screenshots.
- **Status/blockers:** none.

### LEG-05 — Personal-data export: Overview person-day annotations (PDR-07)
- **Objective:** keep the export's coverage of notes about a person — exactly PDR-07: the user's **Overview person-day** Free Text and Cell Notes; nothing else.
- **Model:** Sonnet.
- **Current state:** the export includes C (OverviewNote) about the user with `Id, Date, Text, CreatedAt` (`UserDataExportService.cs:245-266`) and E.
- **Target state:** a `calendarAnnotationsAboutUser` section listing, for `overview:*` PersonDay anchors whose subject is the user, the current Free Text (`Date`, `Text`, `UpdatedAt`) and non-deleted Cell Notes (`Date`, `Text`, `CreatedAt`, `UpdatedAt`) — mirroring the OverviewNote section (no author ids, no revisions); deleted notes, Shifts/Chores person-day annotations, notes the user authored about others and annotations on other people's days are excluded; legacy C and on-duty sections unchanged. The section is emitted only when the user has such annotations (exports stay identical while none exist — RT-11) and deliberately **ignores the switch**, so a rollback never hides stored personal data (the documented exception in Global Constraints).
- **Relevant code:** `Services/UserDataExportService.cs`.
- **Proposed approach:** one query on `CalendarFreeTexts`/`CalendarCellNotes` by `SubjectUserId` and `CalendarKind = Overview`.
- **Interfaces:** additive JSON section only.
- **Dependencies:** FND-02.
- **Steps:** [ ] `UnitTests/Services/UserDataExportAnnotationTests.cs` (NT-49: Overview person-day Free Text + notes about the user present; Shifts/Chores ones absent; others' days absent; authored-about-others absent; deleted notes absent; no section when none) → implement → [ ] commit `feat(export): include overview person-day annotations in personal data export`.
- **Happy path:** export of user 74 lists the Overview person-day annotations about them.
- **Sad paths:** deleted notes; cleared Free Text (empty → omitted).
- **Automated tests:** the class above.
- **Browser tests:** none (service-level; the export page is unchanged).
- **Winning criteria:** NT-49 exactly.
- **Regression risks:** export consumers — additive section, absent when empty.
- **Switch / rollback:** see target state (exception); revert removes the section.
- **Evidence:** export JSON sample.
- **Status/blockers:** none.

---
## Phase 6 — QA and release

### QA-01 — Second-tenant fixture and isolation suite
- **Objective:** prove no leakage across Project/desk/molecule/job type (AC 23) and record the accepted limitation precisely.
- **Model:** Sonnet.
- **Current state:** BV-13 (round 2): notes, reads, Team and realtime joins isolated; on-duty and `AssignEmployee` leaked (fixed by P0-07/P0-09); the Project-1 Owner's Project-scoped grants pass existing scope checks (DEF-PRJ — accepted for this release, RD-04).
- **Target state:** `tests/e2e/notes-excel/fixtures/make_second_tenant.py` (through the admin UI, from `bv13a_project2_create.py`) on the **isolated copy only**; probes for every annotation surface — Range, Cell, CellFragment, writes, history, Draft/*, CommitPreview, LegacyNote, AssignmentDetails, NotifyPreview, deep links, counts, SignalR joins — return 404/nothing across Project, molecule, desk and job type **for every persona including the Project-1 Owner** (the resolver is Project-bounded); foreign `noteId`/`draftSessionId`/`changeId` → 404/400 (NT-54); a Project-1 Director and Owner probing `onduty:{Project-2 area}` → 404 (NT-55); the existing (non-annotation) BV-13 write probes → 403 for every persona **except** the Owner's Project-scoped rows, which are recorded as the accepted DEF-PRJ limitation (not failures); persona regression diff after P0-07/P0-09 against `baseline/personas_e02fd55.json` (NT-73).
- **Relevant code:** seeding conventions in `Data/SeedData/BulkTestUserSeed.cs` (grant repair runs for `@test` emails at startup).
- **Proposed approach:** one probe table driven by persona × surface × target tenant.
- **Interfaces:** none.
- **Dependencies:** FND-05, FND-07, UI-04, EVT-04, LEG-01..04, P0-07, P0-09.
- **Steps:** [ ] fixture script → [ ] `test_qa01_isolation.py` (probe table + expected results above) → [ ] commit `test(e2e): cross-tenant isolation for annotations`.
- **Happy path:** every cross-boundary annotation probe returns 404; same-tenant authorized probes 200.
- **Sad paths:** Owner with Project-scoped grants probing Project 2 — annotations 404; existing duty/shift rows recorded as DEF-PRJ.
- **Automated tests:** none new (E2E task).
- **Browser tests:** `test_qa01_isolation.py`.
- **Winning criteria:** zero cross-boundary annotation reads/writes; DEF-PRJ rows match the accepted list exactly (no new rows).
- **Regression risks:** none (test-only, isolated DB).
- **Switch / rollback:** n/a.
- **Evidence:** probe log.
- **Status/blockers:** none.

### QA-02 — Full acceptance matrix run
- **Objective:** execute `07_ACCEPTANCE_TEST_MATRIX.md` end to end.
- **Model:** Sonnet.
- **Current state:** baseline evidence in 03 and the golden baseline (P0-06); features built.
- **Target state:** every AC/NT/RT row executed on the isolated instance — two concurrent browsers, EN + HE (Hebrew runs also assert that no known English fallback strings appear), desktop + 412 px touch + touch-capable desktop with a mouse, keyboard-only, the `dense` profile with asserted performance thresholds (05 §14), local axe against the per-view baseline, the mixed old/new browser check (NT-66) — with evidence under `docs/notes-excel/evidence/qa/`; real touch hardware and NVDA/Narrator recorded or explicitly deferred with the user's approval.
- **Relevant code:** `tests/e2e/notes-excel/*`, `07_ACCEPTANCE_TEST_MATRIX.md`.
- **Proposed approach:** `run_e2e.py` with a matrix manifest; failures reopen the owning task.
- **Interfaces:** none.
- **Dependencies:** all feature tasks, QA-01.
- **Steps:** [ ] run, record, fix regressions in their owning task, re-run until green.
- **Happy path:** the whole matrix passes after fixes.
- **Sad paths:** flaky two-session timing (wait on network/SignalR signals, never fixed sleeps); stale served assets (verify literals first).
- **Automated tests:** the full xUnit suite (RT-12).
- **Browser tests:** the matrix.
- **Winning criteria:** all AC/NT/RT rows pass or have a user-approved deferral.
- **Regression risks:** n/a (verification task).
- **Switch / rollback:** n/a.
- **Evidence:** QA report + artifacts.
- **Status/blockers:** real devices (UA-03), screen readers (UA-04).

### QA-03 — Final validation and single-cutover release readiness
- **Objective:** release the whole redesign in **one go for every desk** (user decision 2026-10-15) after a rehearsal on full synthetic data here; the on-site staging check happens only after that rehearsal is perfect (RD-07).
- **Model:** Strongest — final validation (CLAUDE.md §2.3).
- **Current state:** depends on QA-02. The app's own pre-migration copy runs on every start, copies only `app.db` (no WAL) and keeps two copies (`Program.cs:557-583`) — it is not a release backup; startup takes ≈ 45 s on the dev DB and the in-process IIS module's default `startupTimeLimit` is 120 s (`FinalProductPublish/web.config:8` sets none); the flag seed inserts only missing rows; on site there is no Python/Playwright.
- **Target state:** the release state is in code, the synthetic rehearsal and every drill below pass, and the user has the go/no-go evidence.
- **Steps:**
  - [ ] **Release state in code:** change the `FF_CALENDAR_ANNOTATIONS` seed entry from `FDisabled(...)` to the existing `F(...)`; update the seed test.
  - [ ] **Synthetic rehearsal data, in this order:** `run_isolated.ps1 -CopyOnly` (fresh copy of the frozen snapshot, not started) → `make_dense_data.py --stage pre --profile rehearsal` (P0-06 default sizes, or the user's real counts from `fixtures/site_counts.sql`) → assert the `FF_CALENDAR_ANNOTATIONS` row is **absent** (release target state) → release build started with `-KeepDb -Environment Production` (**first start timed**: all three migrations, incl. the `ApiKeyVacuum` VACUUM) → stop → `--stage post` → `-KeepDb -Environment Production` again. Every release-state step below (first start, warm cache, old tab, drills) runs in **Production** so dev seeders never skew it.
  - [ ] **Backup:** the Owner → Backup page (a consistent `VACUUM INTO` copy, `Pages/Owner/Backup.cshtml.cs:100-106`) — the same tool the site uses — then copy the file **off the server** (not left in `Backups/`); verify it opens.
  - [ ] **First start:** deploy the release publish; time the first start (all three migrations + seeders) — target ≤ 90 s; if longer, the release owner raises `startupTimeLimit` in the site configuration (decision recorded); keep the migration log.
  - [ ] **VACUUM check:** the migration log shows `ApiKeyVacuum` completed (VACUUM + WAL checkpoint, RD-05); no plaintext bytes remain in `app.db` or `app.db-wal`.
  - [ ] **Interrupted-VACUUM drill:** on a second rehearsal copy, kill the process while `ApiKeyVacuum` runs, then start again — only that migration re-runs, it completes, and the app starts (no duplicate-column failure).
  - [ ] **Matrix and performance:** the QA-02 suite on the rehearsal data; performance thresholds (05 §14) on the `rehearsal` profile.
  - [ ] **Rollback drill (RT-13):** an Owner switches the flag off on the Owner page while (a) a dirty editor is open (NT-57), (b) a draft holds staged annotations (NT-56), (c) a tab from before the switch is open; record the time to effect; `compare_baseline.py` shows only the always-on delta; legacy creation works; annotations hidden, nothing deleted; switch on → visible again for every desk; re-enable after a hotfix redeploy (the seed does not re-insert; the row keeps its state).
  - [ ] **Restore drill (RT-14):** restore the off-server backup to a scratch location and start the previous package on it (`-Build e02fd55 -KeepDb -Environment Production` on the restored file) — login and calendars work.
  - [ ] **Redeploy-rollback drill (RT-14):** start the previous package (`-Build e02fd55 -KeepDb -Environment Production`) on the **migrated** DB — confirm it starts and core flows work, and record that it **reopens the always-on fixes** (P0-01..04, P0-07..09, P0-11, the P0-10 translation fixes) — last resort only.
  - [ ] **Mixed browsers and caches:** NT-66 — A and B clauses via route interception; the C clause (inline script in `Overview.cshtml:345-376`) by opening Overview on `-Build e02fd55`, then starting the release build on the **same** DB (`-KeepDb`) and saving from the old tab; a tab left open across the deploy; warm-cache CSS check (RT-15) in Production.
  - [ ] **Integrations inventory:** on the rehearsal copy and — before go-live — **on site** with this single statement in the Owner Database Console (read-only; one SELECT, no semicolons; no secret columns): `SELECT k.Id, k.Name, k.CompanyId, k.CreatedAt, k.LastUsedAt, (SELECT COUNT(*) FROM ApiKeyRequests r WHERE r.GeneratedApiKeyId = k.Id) AS RequestRows, (SELECT u.IsActive FROM Users u WHERE u.Id = COALESCE((SELECT r2.RequestedBy FROM ApiKeyRequests r2 WHERE r2.GeneratedApiKeyId = k.Id), k.CreatedBy)) AS OwnerActive FROM ApiKeys k WHERE k.IsActive = 1` — keys with `RequestRows = 0` keep working with their creator as owner (RD-08) and are listed for an admin to reissue later; keys with `OwnerActive = 0` stop working at release (RD-10) and are named in the release note; confirm with the user which integrations write duties/chores and whether those owners' grants allow it under P0-07.
  - [ ] **Release notes (EN + HE) for all users at once:** Free Text vs Cell Notes rights (shared cells and colleagues' days: Free Text by assigners or the person; Cell Notes open to everyone with note permission; Overview Free Text by WriteOverviewNotes holders of the desk — spec D21; Trainees add notes); tab levels; draft staging and the commit dialog (PDR-05 change to draft commit); modes and the Regular default; legacy note creation replaced; reload tabs that were open during the deploy; API keys (revealed once to the requester, no longer shown on the Owner page, REST credited to the owner, keys of deactivated owners refused until reactivation — the inventory lists them; old backups may contain old key text — delete them per site policy); on-duty and shift-assignment scope changes (REST integrations may receive 403).
  - [ ] **Hebrew review** of all new strings by a native speaker.
  - [ ] **Go/no-go checklist:** every AC/NT/RT row passed or deferred with approval; 0 open S1/S2; test-count rule satisfied; performance thresholds met; first start within the configured limit; rollback, restore and redeploy drills passed; on-site checklist passed.
  - [ ] **Switch owner:** the user names the Owner account responsible for the switch and the escalation path.
  - [ ] **First-week monitoring plan:** daily check of the app log for migration errors, 5xx on `/Api/Calendar/Annotations/*`, `LEGACY_WRITE_DISABLED` counts (old tabs), `ANNOTATION_CLASHES` rate, SignalR connection errors, slow calendar requests; the criteria for switching off.
  - [ ] **Only after the synthetic rehearsal is perfect — on-site staging checklist (manual):** Owner → Backup and copy the file off the server; the API-key inventory statement above; deploy to the staging IIS; first-start time and migration log (incl. the VACUUM step); two browsers with two users (Free Text save and conflict, notes, live update, draft commit with a clash); SignalR transport (WebSockets vs long polling — UA-08); switch off/on; warm-cache CSS; a tab open across the deploy.
  - [ ] **Production go-live runbook** (for the release owner): Owner → Backup, copy off the server → API-key inventory statement → deploy → first start (timed; migration log kept, VACUUM step confirmed — RD-05) → two-browser smoke check → the switch owner confirms the flag state.
  - [ ] **Opus final validation:** "Did we do everything correctly?" against the spec, `04` §9.2/§9.3 and this plan.
  - [ ] Hand the push/package decision to the user.
- **Relevant code:** `Data/SeedData/FeatureFlagSeed.cs`, `tests/e2e/notes-excel/fixtures/*` (incl. `site_counts.sql` — one SELECT, no semicolons, so the Owner Database Console accepts it: `SELECT (SELECT COUNT(*) FROM Users) AS Users, (SELECT COUNT(*) FROM Companies) AS Desks, (SELECT COUNT(*) FROM Molecules) AS Molecules, (SELECT COUNT(*) FROM Areas) AS Areas, (SELECT COUNT(*) FROM ShiftInstances) AS ShiftInstances, (SELECT COUNT(*) FROM ShiftAssignments) AS ShiftAssignments, (SELECT COUNT(*) FROM Chores) AS Chores, (SELECT COUNT(*) FROM OnDuties) AS OnDuties, (SELECT COUNT(*) FROM TimeOffRequests) AS TimeOffRequests, (SELECT COUNT(*) FROM CalendarDayNotes) AS DayNotes, (SELECT COUNT(*) FROM CalendarTextEntries) AS TextEntries, (SELECT COUNT(*) FROM ApiKeys) AS ApiKeys, (SELECT COUNT(*) FROM DraftSessions) AS Drafts` — table names = the `AppDbContext` DbSets), `Pages/Owner/Backup.cshtml.cs`, `Pages/Owner/DatabaseConsole.cshtml.cs:70-91`, `scripts/Update-FinalProductPublish.ps1` (user-run release step).
- **Proposed approach:** run the drills as scripts where the harness reaches; on-site steps as a printed checklist.
- **Interfaces:** none.
- **Dependencies:** QA-02; P0-07, P0-08, P0-09 (security fixes in this release).
- **Happy path:** the user approves; one package; on its first start every desk has the redesign.
- **Sad paths:** the rehearsal finds a gap → reopen the owning task; the migration fails on the copy → stop and report; an incident after release → the switch owner turns `FF_CALENDAR_ANNOTATIONS` off (legacy behavior back for everyone except the always-on fixes, no redeploy), fix, switch on.
- **Automated tests:** seed test update.
- **Browser tests:** the drills above.
- **Winning criteria:** go/no-go checklist complete; no open S1/S2; every deferment listed.
- **Regression risks:** release-wide by design — mitigated by the rehearsal, the drills and the switch (MIG-09).
- **Switch / rollback:** switch off (immediate in the saving process; ≤ 5 minutes in any other worker); redeploying the previous package is a last resort that reopens the always-on fixes; no down-migration.
- **Evidence:** rehearsal report (timings, migration log, matrix run, performance numbers, drill results, rollback screenshots), release notes, on-site checklist.
- **Status/blockers:** user approval.

---

## Separate tickets raised by the research and the review (not tasks of this plan)
Each needs its own approval and branch; none is a dependency of the redesign except where a task above says so. DEF-ODX, DEF-APIKEY and DEF-AES moved into this plan as P0-07, P0-08 and P0-09 (user decision 2026-10-15).

| Ticket | Why | Priority |
|---|---|---|
| DEF-B2a / DEF-B2b | Approved-leave cancel → 400; delete leaves orphan HOME/After rows | High |
| DEF-SWAP | Web swap approval always declines (no target person in the form) (BV-17) | High for swap users |
| DEF-PRJ | Project-scoped grants and unscoped `AdminAccess` pass existing (non-annotation) scope checks for any target in the holder's Project; BV-13 Owner rows. **Accepted for this release** (one Project in production, RD-04); annotation endpoints and views are isolated by the Project-bounded resolver, but the Owner Hub personal-data export (AdminAccess over all users, `Pages/Owner/Hub/ExportUserData.cshtml.cs:22, 61-63`) follows DEF-PRJ — LEG-05's annotation section included | Medium (before a second Project) |
| DEF-OCAREA | On-Call page area list is unscoped across Projects for ViewAllAreas holders (`OnCall.cshtml.cs:261-268`) — annotations are Project-bounded regardless | Medium (before a second Project) |
| DEF-ODREAD | REST v1 on-duty reads are global (`OnDutyApiService.cs:47`) | Medium |
| DEF-IMPORT | Archive export→import round trip broken three ways; failure shown as success (BV-18) | Medium |
| DEF-HEQE | Hebrew "יום בX" not recognised as Day-at; falls to "Add day note" (BV-22) | Medium (Hebrew users) |
| DEF-MAIL | B emails in the writer's language, English footer, no author (BV-15) | Medium |
| DEF-B3 | Past-date warning uses UTC (BV-10) | Medium |
| DEF-AUDTXT-AB | A/B audit descriptions store the note text (`QuickAddDayNote.cshtml.cs:261`, `DeleteDayNote.cshtml.cs:171`, `QuickAddTextEntry.cshtml.cs:133`, `DeleteTextEntry.cshtml.cs:127`) — removing it loses deleted-text forensics, so it needs a product decision | Low |
| DEF-B4 legacy chip, DEF-B6*, DEF-FH, DEF-MTITLE, DEF-QEAFTER | see 04 §1 | Low |

## Decision → task traceability

| Decisions | Tasks |
|---|---|
| 1 split shifts via Free Text | SH-01, UI-03 |
| 2, 27, 29 contextual sharing, same molecule | EVT-01, EVT-02, EVT-04 |
| 3, 4, 18 calendar-local annotations, Overview desk scope | FND-01, SH-01, CH-01, OD-01, OV-01 |
| 5, 28 tenant-wide time off | EVT-03 |
| 6, 8, 22 three modes, remembered per calendar | UI-01, FND-06 |
| 7 `+` usable in Free Text | UI-01, UI-03 (save → close → replay before `+`) |
| 9, 31 one multiline field, two-line preview, empty cells | FND-02/03, UI-02, UI-03, SH-01 |
| 10, 11, 24, 25, 26, 12 Cell Notes rules, marker, panel, deep link | FND-03/04, UI-04 |
| 13, 36, 40 legacy kept and distinct | P0-04, LEG-01..03 |
| 14, 43 assignment notes in details | P0-01, EVT-04 |
| 15 Add Day Note → header editor | SH-03 |
| 16, 41 Team read-only projection | TM-01, LEG-02 |
| 17 Overview double-click → Free Text | OV-01 |
| 19, 30, 32 cross-view indicators | SH-02 |
| 20 Chores Regular click → Free Text | CH-01 |
| 21 context-aware write rights | FND-04, OV-01 (D21 Overview writers) |
| 23 concurrent edit detection | FND-03, UI-03 |
| 33, 34, 35 keys, autosave, safe navigation | UI-03, OV-02 |
| 37 version history | FND-03, UI-04 |
| 38 silent by default, optional notify | LEG-04 |
| 39 readers = cell viewers | FND-01, FND-04, LEG-04 (recipient filter) |
| 42 past/present/future annotation dates | FND-01 (date window), SH-01 (AC 16) |
| PDR-01 tabs (two levels) | FND-01, FND-02, FND-03, UI-02, UI-03, UI-04, SH-01, SH-02 |
| PDR-02/03 split Free Text vs Cell Notes rights | FND-04, UI-04, SH-03, CH-01, OD-01 |
| PDR-04 Team read scope | FND-01, TM-01, EVT-03, LEG-02 |
| PDR-05 draft staging | FND-07, UI-01, UI-02, UI-04, UI-06, SH-03, CH-01, OD-01 |
| PDR-06 "After" as today | EVT-03 |
| PDR-07 export | LEG-05 |
| PDR-08 limits | FND-03, UI-03 |
| PDR-09 tenant = Project | FND-01 (Project-bounded resolver), QA-01 |
| PDR-10 per calendar and per tab | FND-01, SH-01 |
| PDR-11 moderators · PDR-14 On-Duty writers · PDR-15 history | FND-04, UI-04, OD-01, P0-07 |
| PDR-12 lifecycle (cascade, desk move, removed tabs) | FND-02, NT-17, NT-42, NT-60 |
| PDR-13 mode per calendar · PDR-16 Tab direction | FND-06, UI-01, UI-03 |
| One-go release, one switch | P0-05, P0-06 (golden baseline), QA-03 |
| RD-01 duty broadcasts | OD-02 |
| RD-02 always-on set | P0-01..04, P0-07..09, P0-11, P0-10 (translation fixes — RD-09) |
| RD-03 area-wide shift types | P0-09, FND-04 |
| RD-04 DEF-PRJ accepted | P0-07, P0-09, QA-01, separate ticket |
| RD-05 API keys: no rotation, VACUUM | P0-08, QA-03 |
| RD-06 legacy C on cross-desk Team | TM-01, LEG-02 |
| RD-07 synthetic rehearsal, then on-site | P0-06 (generator), QA-03 |
| RD-08 orphan API keys keep working | P0-08, QA-03 |
| RD-09 existing JS translation gaps fixed, always on | P0-10, QA-03 |
| RD-10 keys of deactivated owners refused | P0-08, QA-03 |
| RD-11 DepartmentLead keeps today's reach on molecule-wide shifts | P0-09 |
| RD-12 split performance budget (05 §14) | UI-02, P0-06, QA-02/03 |
| Security fixes DEF-ODX / DEF-APIKEY / DEF-AES | P0-07, P0-08, P0-09 |
| Test infrastructure, legacy privacy | P0-10, P0-11 |

Every acceptance criterion 1–24 is mapped to tasks and tests in `07_ACCEPTANCE_TEST_MATRIX.md`; every finding of the final plan review is mapped in `09_REVIEW_RESOLUTIONS.md`.
