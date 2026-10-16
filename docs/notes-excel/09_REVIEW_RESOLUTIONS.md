# 09 — Final Plan Review: Findings and Resolutions (2026-10-16)

Before handoff, five independent reviewers (read-only, strongest model) checked docs 01–08 against the code and the spec.

| Lens | Reviewer | Findings |
|---|---|---|
| Spec coverage and cross-document consistency | R1 | 24 |
| Code grounding | R2 | 23 |
| Security, privacy, data integrity | R3 | 19 |
| Tests, QA, release safety | R4 | 22 |
| Front-end and realtime feasibility | R5 | 20 |
| **Total** | | **108** (16 BLOCKER, 64 MAJOR, 28 MINOR) |

Many findings overlap. The reviewers verified a large share of their claims in code; the main code citations behind the fixes were re-checked before writing them into the plan.

The user decided twelve questions, RD-01…12 (`04` §9.3; RD-08 to RD-12 came from the re-verification and confirmation rounds). Everything else was resolved by applying recorded decisions, or by correcting the plan.

**Where to look.** Every row below names where the fix now lives:
* `06` = task ID;
* `05` = section;
* `07` = test row;
* `04` = register row.

Severity: **B** = blocker, **M** = major, **m** = minor.

## R1 — Spec coverage and consistency

| ID | Sev | Finding | Resolution | Where |
|---|---|---|---|---|
| R1-01 | B | OD-02/AC 24 on On-Call can never pass: nothing broadcasts duty changes; "ask before adding it" contradicted "no task is gated" | User decision RD-01: every duty writer sends a content-free `OnCallChanged` (switch on) | 06 OD-02, P0-07; 04 DEF-OCRT, §9.3; 07 AC 24 |
| R1-02 | B | Cross-desk Team readers (PDR-04) had no read path — `overview:{desk}` was viewable only for the active desk | Resolver: Overview readable for the active desk **or** Team-visible desks (read-only); writes only on the active desk; Overview link only when the viewer can open that Overview; cross-desk director in `test_tm01.py` | 05 §3, §7; 06 FND-01, FND-04, TM-01, UI-04; 07 AC 10, NT-48 |
| R1-03 | M | ~15 tasks were outside the switch while the plan promised "rollback = switch off" | RD-02: explicit always-on set; everything else gated; switch-off target = golden baseline minus the always-on delta | 06 Global Constraints, all tasks' "Switch / rollback"; 05 §13; 07 RT-13 |
| R1-04 | M | No task could build the Draft Mode UI (dialog, staging from editor/panel, three commit pages) | New task **UI-06** (shared commit module, clash dialog, draft-aware fragments, tests on Shifts/Chores/On-Call) | 06 UI-06; 07 NT-29, NT-45..47, NT-56, NT-59 |
| R1-05 | M | Open decisions: DEF-HUB fix-or-limitation; EVT-04 Id=0 "decide in the task"; LEG-05 "if approved" | DEF-HUB fixed (switch on); (type, user, date) resolution mandated; LEG-05 = PDR-07 exactly; NT-32/36 single outcome | 06 FND-05, EVT-04, LEG-05; 04 §9.3; 07 NT-32, NT-36 |
| R1-06 | M | Dependency errors (EVT-02→EVT-04, TM-01→EVT-03, FND-04/OD-01→P0-07/09, UI-01 forward ref, CH-02/OD-02) | Dependencies corrected; EVT-03 moved before TM-01; UI-01 exposes `registerActivation` (UI-03 registers) | 06 phase map, task Dependencies |
| R1-07 | M | P0-07 REST authorization depends on P0-08's owner claim | P0-07 depends on P0-08; release note | 06 P0-07, phase map |
| R1-08 | M | P0-08 underspecified (placeholder hash, reveal state) | Never-shown secret hash at approval, `RevealedAt`, conditional owner reveal, unrevealed keys rejected | 06 P0-08; 07 NT-52 |
| R1-09 | M | "One additive migration" false (P0-08 adds a second, irreversible one) | Migrations listed and ordered (P0-08 before FND-02; three after the confirmation pass split out the VACUUM); QA-03 corrected | 05 §4, §13; 04 MIG-01; 06 FND-02, QA-03; 02 §1 |
| R1-10 | M | LEG-05 contradicted PDR-07 (Shifts/Chores, authored notes) | Rewritten to NT-49 exactly | 06 LEG-05; 07 NT-49 |
| R1-11 | M | Event record differed between 06 and 05; risk of copying the tab filter | One record (05 §10, string kinds); never filtered by tab on the server; client level filter defined | 05 §10; 06 FND-05 |
| R1-12 | M | P0-07 writer list missed Public/OnDuty and the On-Call draft entry | Full writer inventory with a test each | 06 P0-07; 07 NT-51 |
| R1-13 | M | CH-01 undefined for non-assigners on a colleague's cell | Regular click → Add note; Free Text-mode click on read-only → hint + Add note | 06 CH-01; 05 §9 table; 07 NT-74 |
| R1-14 | M | Legacy C on another desk's Team promised but tenant-filtered; widens legacy visibility | User decision RD-06: same rule as new annotations; authorized cross-desk loader; spec deviation #6 | 06 TM-01, LEG-02; 05 §11, §16; 07 NT-48 |
| R1-15 | M | Untested requirements (AC 12 Shifts, AC 13, pencil without mode switch, AC 11 other molecule, PDR-12, availability, AC 16 employee) | Steps and rows added | 06 UI-03, UI-01, SH-01, EVT-03; 07 AC 11/13/16, NT-60..62, NT-64 |
| R1-16 | m | FND-07 changes the draft commit though it is "never change" | Explicit PDR-05 exception + release note | 06 Global Constraints, FND-07, QA-03; 08 §12 |
| R1-17 | m | Overview header Free Text rule vs PDR-02 wording; release note claim | D21 documented (WriteOverviewNotes holders of the desk); release note fixed; NT row | 05 §7; 06 OV-01, QA-03; 07 NT-65 |
| R1-18 | m | Trainee "read-only" (PDR-14) vs notes allowed | Wording clarified from the recorded rules: no duty/shift Free Text, Cell Notes allowed | 04 §9.2 PDR-14; 05 §7; 06 FND-04, OD-01 |
| R1-19 | m | Superseded base text (grammar without tab, UI-02 without tab, FND-06 scopeKey, FND-02 table list, P0-02 vs DEF-B1) | All tasks rewritten with integrated decisions | 06 FND-01, UI-02, FND-06, FND-02, P0-02; 04 DEF-B1 |
| R1-20 | m | 01 R-SH-3 contradicts PDR-02; R-CH-8 points to NT-32; EVT-03 missing in 01/07 AC 10 | Fixed | 01 R-SH-3, R-CH-8, §8; 07 AC 10 |
| R1-21 | m | Traceability table incomplete | Completed (all PDRs, one-go release, RD-01..12, security and new tasks) | 06 traceability |
| R1-22 | m | DEF-COVR and DEF-AUDTXT had no owning step | LEG-02 shows "last updated" (no author claim); P0-11 + FND-05 audit tests | 06 LEG-02, P0-11, FND-05; 07 NT-67 |
| R1-23 | m | Logout draft clearing impossible as written; Griffin/expiry paths | Submit handler on the layout forms + clearing on the logged-out page + purge of other users' / stale keys at load | 06 UI-03; 07 NT-11 |
| R1-24 | m | Missing fields (approach, interfaces, tests) and no model per task | Every task has all fields and a Model line | 06 all tasks |

## R2 — Code grounding

| ID | Sev | Finding | Resolution | Where |
|---|---|---|---|---|
| R2-01 | B | DEF-AES survives through Draft Mode (EnterDraft unscoped, staging ownership-only, commit re-auth with the actor's desk, reconcile stamping) and `/Assignments/Manage` | P0-09 covers live, Draft Mode and `/Assignments/Manage` through one shared service; approved as always-on incl. the draft commit change | 06 P0-09; 04 DEF-AES; 07 NT-53 |
| R2-02 | B | Duty-writer inventory incomplete (REST service without actor check, PATCH, rotation, Public/OnDuty, draft entry); grep can't prove writers that never called the method | Full inventory, each with a test; winning criterion no longer relies on grep | 06 P0-07; 07 NT-51 |
| R2-03 | M | Owner/Project-scoped grants and unscoped AdminAccess keep cross-Project writes; QA-01 would fail | User decision RD-04: accepted limitation; QA-01 records the rows; annotations isolated by the Project-bounded resolver | 04 DEF-PRJ, §9.3; 06 P0-07, P0-09, QA-01, FND-01 |
| R2-04 | B | On-Duty annotation read scope copied the unscoped area list (all Projects for ViewAllAreas holders) | On-Duty viewability = Project-bounded areas; the page's own list → separate ticket DEF-OCAREA | 05 §3; 06 FND-01, OD-01; 04 DEF-OCAREA; 07 NT-55 |
| R2-05 | M | Area-scoped shift types: the reused helper never reads AreaId (lock-out or null scope) | User decision RD-03: explicit area branch (assigners of any molecule in the area), both data shapes tested | 06 P0-09, FND-04; 07 NT-63 |
| R2-06 | M | Helpers private / homeless; stamping changes other readers' visibility | Injected `IShiftAssignScope`; deterministic stamping; the differences from today (claim desk vs switched desk, out-of-molecule callers) stated and tested; affected readers listed | 06 P0-09; 05 §5 |
| R2-07 | M | Tab rule omitted rows shown on every tab (HOME/OFFLINE/shared) | Validation through `GetShiftTypeTabMapAsync`; per-tab parity test | 06 FND-01; 05 §3 |
| R2-08 | M | P0-08 schema (unique hash, reveal state, table rebuild) | Placeholder = hash of a never-shown secret; `RevealedAt`; rebuild expected and inspected | 06 P0-08; 05 §4 |
| R2-09 | M | Other `CreatedBy` readers (transfer, user delete, IsKeyOwner); null owner; admin regenerate | Final form (re-verification): `CreatedBy` itself becomes the owner, so transfer and user delete act on the owner's keys without code changes and deleting an approver works; earlier draft: transfer and user delete switched to an owner column; keys deleted with their owner; admins never see a regenerated key; tests rewritten. Re-check 2026-10-16: `IsKeyOwnerAsync` already used the request link (not `CreatedBy`) and fails closed for keys without a request — so the backfill takes the owner from the request; for keys without a request row the user decided they keep working with their creator as owner (RD-08) | 06 P0-08, QA-03 |
| R2-10 | M | Range DTO had no other-level data | `CellAnnotationSummary.Inherited` | 06 FND-03; 05 §6, §9 |
| R2-11 | M | OV-02 swap kills the switch-off C editor (per-cell dblclick) | OV-02 gated; OV-01 replaces the per-cell binding with one delegated handler (legacy modal when off) | 06 OV-01, OV-02 |
| R2-12 | M | Assigners' molecule-scoped EditOnCallCalendar fails an area-level check | (Re-check: the Assigner grant is SameAsRole, i.e. desk scope — `RoleTemplateSeed.cs:974`.) Page rule = grant covers the area or any molecule/desk in it (self-scoped grants excluded); per-target rule for writes; null-area case defined | 06 P0-07; 05 §7 |
| R2-13 | M | Live-update gap also for Assigners and AreaAdmins (hub joins) | Hub joins follow the calendar's view rules (switch on) | 06 FND-05; 05 §10; 07 NT-70 |
| R2-14 | m | FND-07 coupling (constructor/CommitAsync callers, client commit scripts, enum binding) | Optional parameters; UI-06 owns the client; annotation JSON options with string enums | 06 FND-07, UI-06 |
| R2-15 | m | `ViaDraftSessionId` FK behavior unspecified | FK SetNull (Discard semantics unchanged) | 05 §4; 06 FND-02 |
| R2-16 | m | Event record mismatch | One record (05 §10) | 05 §10; 06 FND-05 |
| R2-17 | m | JS wiring gaps (no handler registered, router query, `addNote` pendingText, `isActive` exists, `quickEntryActive` sync) | `window.CalendarAnnotations` dispatched by realtime; `routeFor`; `addNote(anchor, {pendingText})` with target; `setActive` syncs | 06 FND-05, UI-01, UI-04, SH-03 |
| R2-18 | m | Wire formats undefined | Strings in JSON/DOM/events/deep links; ints only in DB/AnchorKey | 05 §6; 06 Global Constraints |
| R2-19 | m | `CanRestoreFreeText`/`NoteFacts` not produced | Added to FND-04 Interfaces | 06 FND-04 |
| R2-20 | m | Mode key should be CalendarKey | `NormalizeKey`; tab scope collapses; `team:{desk}` | 06 FND-06; 05 §4 |
| R2-21 | m | `F(...)` exists; seeding inserts only missing rows | QA-03 switches to `F(...)`; flag row absent asserted | 06 P0-05, QA-03; 04 MIG-08 |
| R2-22 | m | Logout cleanup impossible as written | See R1-23 | 06 UI-03 |
| R2-23 | m | Citation fixes (OnDutyService `:415-431`, GetShiftsData `:101`, no IOnDutyService update, BuildUserBasedCalendar `~:965`, tab clause `:530-538`) | Corrected | 06 P0-07, EVT-01, SH-02, FND-01; 05 §3 |

## R3 — Security, privacy, data integrity

| ID | Sev | Finding | Resolution | Where |
|---|---|---|---|---|
| R3-01 | B | P0-09 missed the draft-commit and `/Assignments/Manage` paths | See R2-01 (user approval obtained for the draft commit change); re-verification added EnsureShiftInstance and FillRange | 06 P0-09 |
| R3-02 | B | On-Duty read rule = unscoped area list → cross-Project read + note write | See R2-04; NT row with a Project-1 Director and Owner | 06 FND-01; 07 NT-55 |
| R3-03 | M | Owner rows can't be closed as specified | See R2-03 (RD-04) | 04 §9.3 |
| R3-04 | M | Area types: null scope or regression | See R2-05 (RD-03) | 06 P0-09 |
| R3-05 | M | Live writers and gates missing (Public/OnDuty, EnterDraft, REST, PATCH, cancel check, rotation); REST reads global | Full P0-07 inventory; REST read leak → DEF-ODREAD (separate) | 06 P0-07; 04 DEF-ODREAD |
| R3-06 | M | Row-id endpoints: existence oracle; draft data without ownership check | Row-id invariant (scope from the row → 404 before 403); draft endpoints owner + Active; foreign changeId rejected | 06 Global Constraints, FND-05, FND-07; 05 §6; 04 SEC-10; 07 NT-54 |
| R3-07 | M | Three different Overview read rules | One rule: active desk + Team-visible desks read-only; writes active desk only | 05 §3, §7; 06 FND-01 |
| R3-08 | M | LegacyNote and AssignmentDetails without read rules / IDOR tests | Per-type read rule + "displayed in scope" check + 404 | 06 LEG-01..03, EVT-04; 07 NT-72 |
| R3-09 | M | Switch off leaves drafts unpublishable or stuck on 409 | Switch off: staging refused, commit drops staged rows with a report, never 409 | 06 FND-07, UI-06; 05 §8; 07 NT-56, RT-13 |
| R3-10 | M | DraftAnnotationChanges FKs break user delete; staged rows never purged | CellNoteId SetNull (vanished note = clash), SubjectUserId Cascade, ShiftTypeId SetNull; staged rows deleted inside the commit | 05 §4, §8; 06 FND-02, FND-07; 07 NT-17 |
| R3-11 | M | Reveal-once has no state, collides with the unique index, races | Never-shown hash + `RevealedAt` + conditional update (exactly one row); parallel-reveal test | 06 P0-08; 07 NT-52 |
| R3-12 | M | Existing keys stay valid while plaintext sits in backups/freed pages; table rebuild; null owner | User decision RD-05: keep keys, null plaintext, VACUUM after the first start (rehearsal, staging and production go-live), accept residual in old backups (release note); keys deleted with their owner and rejected while it is inactive; integrations inventoried | 06 P0-08, QA-03; 04 §9.3; 05 §13 |
| R3-13 | M | Legacy events broadcast note text | Always on (RD-02 item 8): null text in C/B events | 06 P0-11; 04 DEF-LIVETXT; 07 NT-27 |
| R3-14 | M | LEG-05 contradicts PDR-07 | See R1-10; revisions/deleted notes/authors specified | 06 LEG-05 |
| R3-15 | M | Notify could carry text past the read scope | `CanNotify` defined; recipients filtered by `CanRead`; no text in notifications/emails | 06 LEG-04, FND-04; 05 §7; 07 NT-71 |
| R3-16 | m | DEF-AUDTXT unowned; C audit logs text | Always on (RD-02 item 9) for C; annotation audit tested; A/B → DEF-AUDTXT-AB (separate) | 06 P0-11, FND-05; 04 DEF-AUDTXT-AB; 07 NT-67 |
| R3-17 | m | ApplyAsync transaction contract | Enlist in the current transaction, never swallow, events after commit | 06 FND-07; 05 §5, §8 |
| R3-18 | m | Deleted-note revisions; Range span unlimited | Text hidden in every revision of a deleted note; Range ≤ 62 days | 05 §6, §7; 06 FND-03, FND-05; 07 NT-69 |
| R3-19 | m | Tab color written into inline style unvalidated | Always on (RD-02 item 10) in P0-01: render through the existing `ColorUtilities.SanitizeHexColor`; the service applies the same sanitizer (the admin page already did) | 06 P0-01; 04 DEF-TABCSS; 07 NT-68 |

## R4 — Tests, QA, release safety

| ID | Sev | Finding | Resolution | Where |
|---|---|---|---|---|
| R4-01 | B | Switch doesn't cover the release; RT-13 false | See R1-03 (RD-02) | 06 Global Constraints; 07 RT-13 |
| R4-02 | B | Harness would read the stale research DB | `SM_DB` asserted against the instance's connection string; smoke writes a row and finds it | 06 P0-06 |
| R4-03 | B | No reproducible baseline (fixed dates, drifting DB) | Golden baseline at `e02fd55` with relative dates and normalization; `compare_baseline.py` | 06 P0-06, phase gates |
| R4-04 | B | Render tests had no infrastructure | New P0-10: `RazorPartialRenderer` on `WebApplicationFactory` | 06 P0-10 |
| R4-05 | B | Runner can't run (no pwsh/pytest); unsafe netstat stop; publish into a running folder | PowerShell 5.1; plain-Python runner; LISTENING on exactly `127.0.0.1:5199` with path check; stop → publish → start | 06 P0-06; 08 §8, §9 |
| R4-06 | B | Rehearsal has no data source or on-site tooling | User decision RD-07: full synthetic data generated here; manual on-site checklist only after the rehearsal is perfect | 06 QA-03, P0-06; 05 §13 |
| R4-07 | M | No harness switch control; rollback drill incomplete | `set_switch.py` (restart, or timed propagation); RT-13 extended; FND-07 switch-off behavior specified | 06 P0-06, FND-07, QA-03; 07 RT-13 |
| R4-08 | M | Backup rotation, restore, redeploy and first-start timing unrehearsed | Off-server backup, restore and redeploy drills, first start timed vs 120 s | 06 QA-03; 04 MIG-10/11/14; 07 RT-14 |
| R4-09 | M | Old clients never show a 409 hint; test would be vacuous | Legacy endpoints answer 400 + message (A shows it; B/C generic, accepted); test serves the `e02fd55` JS | 06 Phase 3 note, SH-03; 04 MIG-04; 07 NT-66 |
| R4-10 | M | CSS via `@import` not cache-busted | CSS cache rule; warm-cache check | 06 Global Constraints, P0-04, UI-02; 07 RT-15 |
| R4-11 | M | P0-07 missed writers; replaced tests unnamed | See R2-02; `OnDutyServiceTests.cs:557-590` named | 06 P0-07 |
| R4-12 | M | P0-08 reverses tests vs "count must only grow" | Rewritten tests named; count rule = no unexplained drop | 06 Global Constraints, P0-08; 07 RT-12 |
| R4-13 | M | No persona regression check for the security changes | Persona diff in P0-07/P0-09/QA-01 against `baseline/personas_e02fd55.json` (captured with relative dates on the frozen snapshot — re-verification) | 06 P0-07, P0-09, QA-01; 07 NT-73 |
| R4-14 | M | Open/conditional expected results; PDR-12/13 untested | All decided; NT-60, NT-61 added | 07 NT-32, NT-36, NT-60, NT-61; 06 OD-02, EVT-04, LEG-05 |
| R4-15 | M | Performance/accessibility unmeasurable | Absolute thresholds asserted on synthetic profiles; per-view axe baseline; local axe | 05 §14, §15; 06 P0-06, UI-02, UI-05 |
| R4-16 | M | Harness traps and assets missing | Mail sink, SearchableSelect driver, reload rule, MSYS note, DB fixture writer, fresh copy per run, served-literal check, condition waits | 06 P0-06 |
| R4-17 | M | JS localization unchecked | P0-10 allowlist test; Hebrew runs assert no English fallback; native review | 06 P0-10, QA-02, QA-03 |
| R4-18 | M | Go/no-go and post-release support undefined | Checklist, switch owner, first-week monitoring | 06 QA-03 |
| R4-19 | M | Tests that can't run (RT-11 byte-identical, NT-30 import, second context, FND-02 snapshot tests) | Normalized comparison; handmade import file; `CreateContext()`; `ServerBootSmokeTests` named | 07 RT-11, NT-30; 06 P0-10, FND-02 |
| R4-20 | M | Riskiest paths untested (EVT-03 negative, 409 via Chores/On-Call, switch-off drafts, SignalR on IIS) | NT-58, NT-59, NT-56; on-site checklist | 07; 06 EVT-03, UI-06, QA-03 |
| R4-21 | m | ~20 tasks didn't name their test class | Every task names its test classes | 06 all tasks |
| R4-22 | m | Doc/code mismatches (`F(...)`, flag row, TimeProvider, OV-03, one migration) | Fixed | 06 P0-05, QA-03, FND-01, FND-03; 04 DEF-RLD; 05 §13 |

## R5 — Front-end and realtime feasibility

| ID | Sev | Finding | Resolution | Where |
|---|---|---|---|---|
| R5-01 | B | Overview per-cell dblclick: opens C modal next to the editor; dies after swaps with the switch off | One delegated handler (router when on, legacy modal when off); OV-02 gated | 06 OV-01, OV-02 |
| R5-02 | B | Guard ignored Quick Entry; CH-02 removed Chores' only protection | QE input registers with the guard; QE survival tests in CH-02/OD-02/OV-02 | 06 UI-03, CH-02, OD-02, OV-02 |
| R5-03 | B | Realtime disposed on `beforeunload` (dead after "Stay"); navigations bypass the guard | Dispose on `pagehide` (switch on); one navigation helper for every path; `<select>` restored | 06 UI-03; 05 §9, §10 |
| R5-04 | M | Writer receives its own event → false "changed elsewhere"; key handling during saves undefined | Per-anchor save queue with optimistic move and base chaining; events held while the anchor's save is in flight; own-echo filter by version (never by user id) | 06 UI-03; 05 §8, §10; 07 NT-76 |
| R5-05 | M | `GET Cell` can't refresh grid cells (no preview, inherited line, indicators, mirrored rows) | `GET CellFragment` (server-rendered, both levels, indicators); patch every match; drop stale responses | 06 UI-02, UI-03; 05 §6, §10 |
| R5-06 | M | Guard defers only the start of a refresh; reload fallbacks; stale swaps; clean editor blocks updates | Re-check after fetch; fallbacks through the guard; version-checked re-fetch; defer only while dirty/composing | 06 UI-03 |
| R5-07 | M | No owner for the client clash step; commit races autosave; QE blocks "Add day note" in drafts | UI-06 (flush → preview → dialog → commit → re-ask); draft-aware fragments; SH-03 routes QE in drafts | 06 UI-06, SH-03 |
| R5-08 | M | QE toggle carries `data-can-assign`/note mode; `toggle()` not idempotent; overflow clones | Config-based inputs; idempotent silent `setActive`; delegated selector handlers | 06 UI-01 |
| R5-09 | M | QE hidden on coarse pointers while modes are per user; `pointerType` only for Free Text; CH-01 vs UI-05 conflict | Effective mode limited by device; `pointerType` routing in every mode; per-calendar Regular click/tap table | 06 UI-01, UI-05, CH-01; 05 §9 |
| R5-10 | M | "Save first, then act" vs capture-phase handlers and mousedown-based widgets | Intercept only action targets at window capture, await save, close, replay click; no global preventDefault | 06 UI-03; 07 AC 13 |
| R5-11 | M | Overlay repositioning and stacking undefined | Reposition on scroll/resize/visualViewport/ResizeObserver; clip; min width + flip; z-order table | 06 UI-03; 05 §9 |
| R5-12 | M | Preview vs clamp, expand surface, month header, coarse `+`, empty hint, hover-only pencil | Server preview + portaled popover; compact variant; reserved strip; hint kept; pencil always visible on coarse pointers | 06 UI-02 |
| R5-13 | M | Past-cell dimming breaks contrast of writable annotations | Dimming moved to non-annotation children (switch on); explicit marker colors; axe on past/today | 06 UI-02, UI-05; 05 §15 |
| R5-14 | M | Header `<th>` not focusable; header previews re-read | Focusable header buttons in keyboard nav; `aria-hidden` header preview | 06 UI-02, UI-03, UI-05 |
| R5-15 | M | Key behaviors undefined (row/column ends, own-row writers, mobile Enter, global shortcuts, Escape) | Key table; writability from `data-anchor-writable`; Escape targets the top-most layer (matches the z-order), failed-save editors confirm before discarding; shortcuts ignore textareas | 05 §9; 06 UI-03; 07 NT-75 |
| R5-16 | M | Integration contract gaps (no handler registered, payload, bulk events, Team, script order) | Realtime dispatches to `window.CalendarAnnotations`; one payload; bulk event; Team refreshes on load/visibility; written script order | 06 FND-05, FND-07, TM-01, Phase 2 note; 05 §9, §10 |
| R5-17 | M | Team keeps a QE toggle without a key; stale `quickEntryActive` on rollback; parse-order dependency | `team:{desk}` key; server-rendered `data-calendar-modes` flag; stored value untouched so rollback restores it | 06 UI-01, FND-06, TM-01 |
| R5-18 | m | Draft-recovery keys shared across tabs; logout/ADFS/expiry gaps; no userId in config | Per-tab id in the key, `storage` check, `AnnotationConfig.UserId`, logout and load-time purges | 06 UI-03 |
| R5-19 | m | CSS in Scripts section; On-Call has no Styles section; allowlist on every page | CSS in `@section Styles` (On-Call gets one); strings stay in the allowlist (one mechanism, now tested by P0-10) | 06 UI-02, Global Constraints |
| R5-20 | m | A page open across a deploy mixes new HTML with old JS; no reload hint | 400 + message for old A clients; build-meta reload prompt for future deploys | 06 UI-03, SH-03; 04 MIG-04 |

## Re-verification round (2026-10-16)

The five reviewers re-checked their own findings against the updated docs. Results are recorded below as they arrived; anything new was fixed in the docs right away.

| Reviewer | Result | New findings → resolution |
|---|---|---|
| R5 front-end | 18 RESOLVED, 2 PARTIAL (R5-04, R5-15), 0 NOT RESOLVED; verdict: ready once three short edits land | **R5-04:** events arrive before the save response, and a queued second save carried a stale base → in-flight event hold + base chaining (06 UI-03, 05 §8/§10). **R5-15 / N1 (major):** Escape order contradicted the z-order, and a failed earlier save could be discarded under an open sheet → Escape targets the top-most layer, a reopened failed-save editor confirms before discarding, interception awaits `saveAll()` (06 UI-03, 05 §9). **N2:** reconnect after the back-forward cache needs a `CalendarRealtime.resume()` (`calendar-realtime.js:453-481, 571-601`) (06 UI-03). **N3:** `draftSessionId` on `GET Cell`/`CellFragment` (05 §6, 06 UI-02/UI-06). **N4:** C clamp CSS also in Team's Styles (06 P0-04). **N5:** Team refresh through the guard (06 TM-01). **N6:** the selector's QE option uses its own markup so `calendar-quick-entry.css`'s `!important` hide cannot apply (06 UI-05). **N7:** layout switch-state meta → reload prompt (06 UI-03). **N8:** pre-rendered chip indicators toggled by JS; OV-01 switch-off keeps `excel-calendar-cell--editable`; "Alt+Arrow period navigation"; links owned only by the navigation guard (06 UI-02/UI-03/OV-01, 05 §9) |

| R3 security | 17 RESOLVED, 2 PARTIAL (R3-01, R3-12), 0 NOT RESOLVED, no new blocker/major; verdict: ready once two one-line edits land | **R3-01:** two more instance-creation sites — EnsureShiftInstance stamps the caller's desk (`Table.cshtml.cs:483-491`), FillRange authorizes by and copies the source's stamped desk (`:2484, 2558-2692`) → both in P0-09 with a stamping test. **R3-12:** VACUUM only in the rehearsal → also in the on-site checklist and a production go-live runbook (06 QA-03, 05 §13). **N-1:** another user's `draftSessionId` on `GET Cell`/`CellFragment` → 404 test (06 UI-02, 07 NT-54). **N-2:** self-scoped on-call grants would make the holder an area-wide writer → excluded from `CanEditOnCallAreaAsync` (none are seeded today) (06 P0-07, 05 §7). **N-3:** keys of a deactivated owner kept working → middleware rejects inactive owners (06 P0-08). **N-4:** regenerate as one conditional update with `RevealedAt = NULL` (06 P0-08). **N-5:** the Owner Hub export follows DEF-PRJ → caveat added (06 separate tickets, 04 DEF-PRJ, 08 §11, this file) |

| R4 QA/release | 14 RESOLVED, 8 PARTIAL (R4-03/06/07/08/09/13/15/19), 0 NOT RESOLVED; verdict: not ready until the runner and baseline steps are written | **N1 (blocker):** the runner had one mode → `-Build <sha>` (git worktree), `-KeepDb`, `-CopyOnly`, `-Environment`, apphost start (06 P0-06). **N2:** release-state steps ran in Development (dev seeders) → Production mode with the required overrides (06 P0-06, QA-03). **N3:** no VACUUM/inventory tools on site → VACUUM inside the P0-08 migration (`suppressTransaction`), Owner → Backup as the backup tool, single-SELECT inventory and `site_counts.sql` for the read-only console (06 P0-08, QA-03; 05 §13); keys without a request row keep working — user decision RD-08. **N4:** NT-31/NT-34 single outcomes; P0-10 shared collection fixture; `run_e2e.py` preflight and subsets; the existing JS translation gaps are fixed now, always on — user decision RD-09. **Partials:** frozen snapshot with hash (R4-03); documented profiles and staged generation (R4-06); `set_switch` without restart (R4-07); drills on `-Build e02fd55` in Production (R4-08); NT-66 C clause by build swap (R4-09); persona/output/perf baselines captured at `e02fd55` with relative dates (R4-13/15/19) |

| R1 spec | 23 RESOLVED, 1 PARTIAL (R1-15: NT-60 had no step), 0 NOT RESOLVED; verdict: ready once the API-key behavior is confirmed | **N1:** keys without a request row and keys of deactivated owners → user decisions RD-08 (keep working) and RD-10 (refused while inactive), inventory and release note updated, NT-52 extended. **N2:** RD-02 wording now says LEG-01..04 with LEG-05 as the documented exception. **N3:** SH-03 and OD-01 depend on UI-06. **N4:** desk-move case in FND-02 (NT-60). **N5:** LEG-01 owns the `LegacyNote` endpoint scaffold; LEG-02/03 depend on LEG-01 and EVT-04; 05 §9 says B/C details use the popover, A keeps the day-notes panel. **N6:** UI-06 added to the PDR-05 rows of 04 and 01 |
| R2 code | 20 RESOLVED, 3 PARTIAL (R2-02, R2-06, R2-09), 0 NOT RESOLVED; verdict: ready after the DepartmentLead rule and the `CreatedBy` fix | **N1:** desk-scoped AssignShifts (DepartmentLead) would lose molecule-wide types → user decision RD-11 (as today), explicit desk → molecule branch, DepartmentLead persona added. **R2-09:** `CreatedBy` is NOT NULL with a Restrict FK → `CreatedBy` becomes the owner (backfilled from the request; the approver moves to `ApprovedByUserId`), so deleting an approver works and the existing readers become correct (06 P0-08, 05 §4). **R2-02:** Owner-only import and purge writers listed as RD-04 exclusions; the draft staging handlers and the commit check labeled correctly. **R2-06:** the stamping rule's difference from today (claim desk vs active desk) stated and tested. **N2:** per-chip `IsRemovableByViewer` for duty chips. **N3:** company check first for rows with both CompanyId and Scope = Molecule. **Citations:** `keyboard-nav.js:564`, `:417-418`, `CalendarHub.cs:126-183`, CreateShiftInstance `:611`/`:628` |

**Confirmation pass (2026-10-16, after `db5a408`):** R2 code — all seven items RESOLVED, verdict READY; one minor point applied: `IsKeyOwnerAsync` and `ListUserKeysAsync` now use `CreatedBy == userId` (they used the request link, which excluded RD-08 keys without a request row) (06 P0-08).

**Confirmation pass — R4 QA (after `db5a408`):** N1–N4 and all eight partials RESOLVED, verdict READY. New: **NEW-A (major)** the HTML-growth target would fail at `dense` density because annotation text itself adds bytes → user decision RD-12, split budget (05 §14, 06 UI-02); **NEW-B** generated API keys must be hashed with the runner's per-run `ApiKeyHmacSecret` (06 P0-06); **NEW-C** NT-66 row aligned with the build-swap C clause (07).

**Confirmation pass — R3 security (after `db5a408`):** every item RESOLVED, verdict READY after two edits, both applied: **(major)** VACUUM inside the irreversible migration could leave the database un-startable if the first start died mid-VACUUM (EF commits the earlier steps before a suppressed command and records the migration only afterwards) → VACUUM moved to its own final migration `ApiKeyVacuum`, plus an interrupted-VACUUM drill (06 P0-08, QA-03; 05 §4, §13); **(minor)** WAL mode → `PRAGMA wal_checkpoint(TRUNCATE)` after VACUUM and the no-plaintext check covers `app.db` and `app.db-wal`.

**Confirmation pass — R1 spec (after `db5a408`):** all seven items RESOLVED, verdict READY; two wording nits applied (`always_on_delta.json` also filled by the P0-10 translation fixes; DEF-APIKEY names the RD-08/RD-10 cases). **All five reviewers now report READY** (R5 front-end in the re-verification round; R1, R2, R3, R4 in the confirmation pass).

Two corrections from the lead's own validation pass in the same round:
* **P0-01:** reuse the existing `ColorUtilities.SanitizeHexColor`. The Tabs admin page already sanitizes on save, so the remaining gap is render-side plus the service.
* **P0-08:** `IsKeyOwnerAsync` already uses the request link, so the owner backfill comes from the request; keys without a request stay ownerless. Also, P0-07 passes `targetUserId` so self-scoped grants cover only the holder's own duties.

## Items deliberately left outside this release (each recorded as a separate ticket)
* **DEF-PRJ:** Owner/Project-scoped grants and unscoped AdminAccess in existing write paths (RD-04).
* **DEF-OCAREA:** the On-Call page's area list across Projects.
* **DEF-ODREAD:** REST on-duty reads are global.
* **DEF-AUDTXT-AB:** A/B audit descriptions contain note text. Removing it is a product decision because it affects forensics.

All four matter only with a second Project, or are privacy improvements that need a product decision. Annotation endpoints and views are isolated regardless; the Owner Hub personal-data export runs under AdminAccess and follows DEF-PRJ.
