# Notes & Excel — Go / No-Go checklist (single cutover)

Created by QA-03a on 2026-12-14 on branch `ne/qa-03a` (base `c46a794`). Rule from the plan (QA-03): **every AC / NT / RT row passed or deferred with the owner's approval; 0 open S1/S2; the test-count rule satisfied; performance thresholds met; first start within the configured limit; rollback, restore and redeploy drills passed; on-site checklist passed.**

Status values: **DONE** (evidence named), **PENDING — QA-03b** (browser/lane drills), **PENDING — QA-02** (acceptance matrix run), **PENDING — controller** (suite/merge gates), **PENDING — owner** (needs the owner's decision, name or action), **PASS / FAIL / DEFERRED (approved)** are written over PENDING by whoever finishes the item, with the evidence path and date.

## People and decision record

| Field | Value |
|---|---|
| Release owner (deploys; runs RUNBOOK Parts A and B) | ______________ |
| **Switch owner** — the Owner account responsible for `FF_CALENDAR_ANNOTATIONS` (G-35) | ______________ |
| Escalation path if the switch owner is unreachable (G-35) | ______________ |
| **Hebrew-review owner** — native speaker who signs the Hebrew release note and the new strings (G-25, G-26, G-36) | ______________ |
| Release package version / commit | ______________ |
| **Decision** (GO / NO-GO) — by the user, with date | ______________ |

## A. Code and automated tests

| ID | Item | Evidence required | Status | Notes |
|---|---|---|---|---|
| G-01 | Release state in code: `FF_CALENDAR_ANNOTATIONS` seeded with `F(...)` (enabled) instead of `FDisabled(...)`; stale "enabled by default" header comments of `FeatureFlagSeed.cs` corrected | commit `8df2695` | **DONE** (QA-03a) | only affects a database that does not have the row yet; the production row is absent (RUNBOOK A.1 #1 proves it on the day) |
| G-02 | Seed tests updated first (RED) then GREEN | RED `a11099b`: `FeatureFlagSeedAnnotationTests` + `ServerBootSmokeTests`, 19 run, 2 failed / 17 passed. GREEN `8df2695`: 15 covering filters (FeatureFlag*, Seed*, the 9 `WebApplicationFactory` classes, `AnnotationFeatureTests`, `HebrewDefaultCultureTests`, `LocalizationScriptSwitchTests`, `MilitaryRankIntegrationTests`), serialized, Release: **130 / 130 passed** | **DONE** (QA-03a) | three "switch-off = today's bytes" integration tests (`LayoutCalendarModesSwitchTests`, `LayoutAnnotationMetaSwitchTests`, `AnnotationDraftsScriptSwitchTests`) relied on the seed being OFF; they now switch the real flag off through `IFeatureFlagService.SetFlagAsync` (new helper `Helpers/RealAnnotationSwitch.cs`) — assertions unchanged |
| G-03 | Full serialized xUnit suite on the release candidate, Release, DLL newer than the last edit | controller log, last known 6773/6773 at `2a89e08` (+ the QA-03a changes: 0 new tests, 2 renamed assertions flipped) | PENDING — controller | `dotnet test ShiftManager.Tests/ShiftManager.Tests.csproj -c Release -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1` |
| G-04 | Node tests green | `node --test tests/js/` (last 1217/1217) | PENDING — controller | |
| G-05 | Test-count rule (RT-12): no unexplained drop (baseline 2161 at `e02fd55`) | suite count ≥ previous count; renamed/rewritten tests named in commit messages | PENDING — controller | QA-03a renamed two tests (`...AsAGlobalEnabledRow`, `...SeedsItsSwitchEnabled`), removed none |
| G-06 | **0 open S1/S2** findings; the triage list at the end of this file is closed | QA-03c final validation report | PENDING — controller / QA-03c | |

## B. Acceptance matrix and performance (QA-02)

| ID | Item | Evidence required | Status | Notes |
|---|---|---|---|---|
| G-07 | All 24 AC rows of `07_ACCEPTANCE_TEST_MATRIX.md` passed or deferred with approval | `docs/notes-excel/evidence/qa/matrix_manifest.md` + run logs | PENDING — QA-02 | |
| G-08 | All 76 NT rows passed or deferred | same | PENDING — QA-02 | NT-56, NT-57 and NT-66 are produced by G-18 and G-21 |
| G-09 | All 15 RT rows passed (RT-12 = G-03/G-05; RT-13 = G-18; RT-14 = G-19/G-20; RT-15 = G-21) | same | PENDING — QA-02 / QA-03b | |
| G-10 | Deferrals the owner must approve: real touch hardware (UA-03), screen readers NVDA/Narrator (UA-04), anything QA-02 cannot run | list in the QA-02 report | PENDING — owner | recommendation: approve the deferral and test once on one real phone and one screen reader in week 1 |
| G-11 | Hebrew pass: every Hebrew run asserts no known English fallback strings | QA-02 Hebrew run | PENDING — QA-02 | |
| G-12 | Performance thresholds 05 §14 met on `dense` and `rehearsal` (`perf_strict=1`, other lane idle, incl. the owed "P0-06c B" visit and the paired C26 protocol) | perf evidence JSON | PENDING — QA-02 / QA-03b | accepted deviations (not failures): **C26** On-Call TTFB +33…50 % (owner, 2026-12-12); **RD-12 writer cell 313 B** (owner, "Accept 313 B", recorded in `05` §16 #7, commit `8472992`) |
| G-13 | Cross-tenant isolation suite (QA-01, AC 23, NT-54/NT-55): zero cross-boundary annotation reads/writes; DEF-PRJ rows match the accepted list | QA-01 report + `test_qa01_isolation` log | PENDING — QA-03b (QA-01 running) | |
| G-46 | Harness checks never provoked before (C5): mail-sink send, Production start refused without `ApiKeyHmacSecret`, `Get-ListenerPid` ABORT path, `rehearsal` profile after the tz-aware NOW change | QA-01 / QA-03b logs | PENDING — QA-03b | |

## C. Synthetic rehearsal and drills (QA-03b, Production mode)

| ID | Item | Evidence required | Status |
|---|---|---|---|
| G-47 | Data prepared in the plan's order: `run_isolated.ps1 -CopyOnly` → `make_dense_data.py --stage pre --profile rehearsal` → assert the `FF_CALENDAR_ANNOTATIONS` row is **absent** → release build started with `-KeepDb -Environment Production` (**timed**) → stop → `--stage post` → start again | step log | PENDING — QA-03b |
| G-49 | Off-server backup taken through Owner → Backup and opened (was numbered G-13 twice; the cross-tenant row keeps G-13) | file hash + `integrity_check` | PENDING — QA-03b |
| G-14 | **First start ≤ 90 s** (all three migrations + seeders); if longer, the release owner raises `startupTimeLimit` (G-34); migration log kept | timing + log excerpt | PENDING — QA-03b |
| G-15 | **VACUUM check:** the log/history shows `ApiKeyVacuum` completed (VACUUM + WAL checkpoint, RD-05); no plaintext key bytes remain in `app.db` or `app.db-wal` | history query + byte scan | PENDING — QA-03b |
| G-16 | **Interrupted-VACUUM drill** on a second rehearsal copy: kill the process during `ApiKeyVacuum`, start again — only that migration re-runs, completes, the app starts (no duplicate-column failure) | log | PENDING — QA-03b |
| G-17 | Matrix (G-07..G-09) and performance (G-12) run on the rehearsal data | QA-02 evidence | PENDING — QA-02 / QA-03b |
| G-18 | **Rollback drill (RT-13):** an Owner switches the flag off while (a) a dirty editor is open (NT-57), (b) a draft holds staged annotations (NT-56), (c) a tab from before the switch is open; time to effect recorded; `compare_baseline.py` shows only the always-on delta; legacy creation works; annotations hidden, nothing deleted; switch on → visible again for every desk; re-enable after a hotfix redeploy (the seed does not re-insert; the row keeps its state) | screenshots + timings | PENDING — QA-03b |
| G-19 | **Restore drill (RT-14):** the off-server backup restored to a scratch location, the previous package started on it (`-Build e02fd55 -KeepDb -Environment Production`) — login and calendars work | log | PENDING — QA-03b |
| G-20 | **Redeploy-rollback drill (RT-14):** the previous package on the **migrated** DB starts and core flows work; recorded as reopening the always-on fixes (P0-01..04, P0-07..09, P0-11, P0-10 translation fixes) — last resort only | log + note | PENDING — QA-03b |
| G-21 | **Mixed browsers and caches:** NT-66 (A and B clauses via route interception; C clause: Overview on `-Build e02fd55`, then the release build on the same DB, save from the old tab); a tab left open across the deploy; warm-cache CSS check (RT-15) in Production | logs | PENDING — QA-03b |
| G-22 | API-key inventory statement run on the rehearsal copy (RUNBOOK Appendix 1); orphans and inactive owners listed | result | PENDING — QA-03b |
| G-23 | RUNBOOK Part A dry-run against the rehearsal (steps A.1–A.9, with the corrections it finds) | marked-up RUNBOOK | PENDING — QA-03b |

## D. Documents

| ID | Item | Evidence | Status | Notes |
|---|---|---|---|---|
| G-24 | Release notes EN for all users at once (Free Text vs Cell Notes rights, tab levels, draft staging + commit dialog, modes + Regular default, legacy creation replaced, reload open tabs, API-key changes, scope changes incl. REST 403, always-on fixes, known limitations) | `docs/notes-excel/release/RELEASE_NOTES.en.md` (commit `1a47ee3`) | **DONE (draft)** — owner read-through PENDING — owner | the blanks (package version, first-start time, inventory result) are filled by the release owner after G-14/G-31 |
| G-25 | **Hebrew release notes reviewed by a native speaker** | `RELEASE_NOTES.he.md` (commit `1a47ee3`), marked "needs native-speaker review" | PENDING — owner (reviewer in G-36) | |
| G-26 | **Hebrew review of all new strings** (resx keys added by this release in `SharedResources.he-IL.resx`; also the P0-10 / RD-09 text changes and the spelling כונניות vs כוננויות; UI-04's 14 strings already passed once) | reviewer's marked list | PENDING — owner | |
| G-27 | Production go-live runbook, on-site staging checklist, first-week monitoring plan, switch-off criteria, rollback paths | `RUNBOOK.md` (commit `d00bd30`) | **DONE (draft)** — dry-run in G-23 | |
| G-28 | Release record: rehearsal report (timings, migration log, matrix run, performance numbers, drill results, rollback screenshots) | evidence folder named by QA-03b | PENDING — QA-03b | |
| G-29 | First-week monitoring plan agreed (who checks, when, where the log is) | RUNBOOK Part C | PENDING — owner | the log sources were verified in code: `App_Data\logs\shiftmanager-*.log`, request lines carry status and duration |
| G-30 | RD-12 deviation (313 B writer cell, C25/R114) recorded in `05_PROPOSED_ARCHITECTURE.md` §16 | commit `8472992` | **DONE** (QA-03a) | |

## E. Site, people and owner decisions

| ID | Item | Evidence | Status |
|---|---|---|---|
| G-31 | API-key inventory statement run **on site** (RUNBOOK A.3); the user confirms which integrations write duties/chores and that the owners' grants allow it under P0-07; inactive-owner keys named in the release note | filled table | PENDING — owner |
| G-32 | `site_counts.sql` run on site; counts compared with the rehearsal profile (re-size and re-run the rehearsal if materially different) | 13 numbers | PENDING — owner |
| G-33 | **Production runs one in-process IIS worker** (Maximum Worker Processes = 1, no web garden) — confirmed on site. Why: the "Notify" duplicate guard and its 20-per-hour limit live in the memory of the process (so two workers would count separately and could double-notify), and the flag cache is per process | site configuration | PENDING — owner |
| G-34 | `startupTimeLimit` **set to 300 s unconditionally** (default 120 s; QA-03b: first start 79.6 s idle, 169-244 s while another instance was busy, so a busy site can pass 120 s and be killed inside the migrations) and where it is configured so a redeploy does not drop it | decision | PENDING — owner (recommendation changed by RB-1) |
| G-35 | **Switch owner** named (an Owner account) and the escalation path | fields above | PENDING — owner |
| G-36 | **Hebrew-review owner** named | field above | PENDING — owner |
| G-37 | Release package regenerated by the owner (`scripts/Update-FinalProductPublish.ps1 -Version`), verified (`Verify-FinalProductPublish.ps1`), version and commit recorded | version + commit | PENDING — owner |
| G-38 | Retention of the backups that contain **old plain-text API key text** (the off-server backup, `Backups\app.db.pre-migration-*`, older backups) | decision | PENDING — owner (recommend: keep the verified off-server copy to the end of week 1, then delete all) |
| G-39 | `Archives` folder on site checked and cleaned of complete `archive_csv_*` / `archive_import_*` zips left by failed attempts before the fix (archived personal data) | listing | PENDING — owner |
| G-40 | **On-site staging checklist passed** (RUNBOOK Part B) — only after the synthetic rehearsal is perfect (RD-07) | filled Part B | PENDING — owner |
| G-41 | "Did we do everything correctly?" final validation against the spec, `04` §9.2/§9.3 and this plan (QA-03c; ruling R152 ran it on a Sonnet-class model, not the plan's "strongest" — see decision D-18) | QA-03c report | PENDING — controller |
| G-42 | The user's **go** and the push/package decision (nothing has been pushed; `dev`/`release` untouched) | decision | PENDING — owner |
| G-43 | Golden branch `ne/p0-arc-e02fd55` (`2ae1cd8`, R44a): keep (or tag) vs delete — deleting needs the owner's explicit OK | decision | PENDING — owner |
| G-44 | **Switch-off criteria** (RUNBOOK Part D) confirmed or changed by the owner | decision | PENDING — owner |
| G-48 | **Each site has its own `ApiKeyHmacSecret`** in its production configuration (new random value, not copied from another site, not the development constant; the application refuses to start outside Development without one). It hashes the API keys and also signs the Notify preview tokens and the busy-override tokens. Do not change it after keys were issued. The shipped template has no value; `FinalProductPublish/appsettings.Production.json` is generated and carries one concrete value that every site must replace. | site configuration (value never written into this file) | PENDING — owner |
| G-45 | The site's real deploy procedure: plain file copy, or Owner → Backup → "Prepare for Update / Export Now" (deployment bundle restored at the next start)? The rehearsal covers a file copy only. | statement | PENDING — owner |

## F. Open owner decisions (none blocks code; each has a recommendation)

| # | Decision | One-line recommendation |
|---|---|---|
| C1 / C1b | ImageSharp advisories: avatar decoding is already restricted to JPEG/PNG (UD-01); upgrade 3.1.11 → 4.x feasibility on the offline network | Defer the upgrade; check how NuGet packages reach the offline site first. |
| C14 | GrantService job-type clause not bounded by the row's location (dormant: 0 of 96 job-typed AssignShifts rows in the snapshot) | Small task after release, after a read-only data check on the site data. |
| C28 | Purge of Shifts + Swap requests rolled back on a foreign key when an old swap hung on a removed shift | **FIXED** (FX-3, `cc6abed`): the swap requests that point at a purged assignment are deleted first. Release note section 6 updated. |
| C29 | Note marker 20×20 px on touch; 24 px required by WCAG 2.5.8 AA (week view fixed; month view @412 px not) | Accept the month view at 412 px as a documented exception. |
| C31 | Keyboard path to details popovers | **Addressed by UI-05** (chips of the focused cell are tab stops, Enter/Space opens details); close it. The legacy day-note × in the header keeps `tabindex=-1` (pre-existing). |
| C32 | By Person chip with a long note showed no shift name with the switch OFF (protected `calendar.css`) | **FIXED** (FX-4, `59746b1`, `e856783`): name soft floor, the note shrinks first, also the HOME chip. Release note section 6 updated. |
| C32 (HOME part, browser defect D-B1, S3) | The HOME chip name was 5 px wide (en, 1440) / 0 px (he, 1440 and 412), switch off and on: the time range kept 32 px + margin | **FIXED** (FX-FINAL, `calendar.css` `.chip-time` shrinks first, one line with an ellipsis; flex-model test `CalendarHomeChipNameTests`, which reproduces the measured 5.4 / 0 px before the fix). Browser re-run of `test_b_final` FX4 / FX4touch owed. In the 60 px month column a HOME chip stays its two icons. |
| DEP-1 (S3, QA-03b RT-15 warm cache) | A returning browser kept the OLD `calendar.css`: the layout links `/css/site.css?v=<hash of the file>` (immutable, one year) and the new `calendar.css?v=` hash lives only inside the served text of `site.css`, which a release that leaves `site.css` untouched never re-fetches | **FIXED** (FX-FINAL): `site.css` carries a `/* css-bundle: <hash> */` stamp comment (stripped from the served text) = the hash of the stylesheets it imports, enforced by `SiteCssBundleStampTests` (RED before; the failure prints the value to set), so any change of an imported stylesheet changes the file and its `?v=`. Measured: the file version of `site.css` changes with the stamp, the served text is the same length. RUNBOOK A.0 #2 / B8 / A.10. The guard is a test, and `-SkipTests` publishing bypasses it: the release checklist runs `SiteCssBundleStampTests` explicitly (RUNBOOK A.0 #2). Browser re-run of the warm-cache drill (QA-03b RT-15) owed. |
| C33 | Which browsers do the desks use? (floor Chrome/Edge 88, Firefox ESR 78; some layout refinements use `:has()`, Chrome/Edge 105+, Firefox 121+) | Owner names the browsers; only if older ones are in use, a small JS fallback task. |
| C34 / C41 | Pre-existing: `GET /Api/Calendar/GetOverviewData?companyId=N` named all active accounts of any desk in the caller's molecule, and the eight calendar data endpoints were wider than the pages that use them | **FIXED** (FX-1, always on): the data endpoints answer exactly for what the page offers, inside the caller's Project; `GetOverviewData` only for the active desk. Direct callers of another desk now get 403 (release note section 4.2). |
| C35 | Chores after R93: a switched member's background refresh and live updates still checked the home desk | **FIXED** (FX-1, always on): `GetChoresData` and the legacy hub join accept the active desk's molecule. |
| C36 / R142 | Overview writer's page Scripts section changed with the switch OFF (inline script → file + short init) | Confirm the ruling (accepted). |
| C37 | Quick add / delete of a chore sent no live event (pre-existing) | **FIXED** (FX-2, always on, merged to `notes-excel` as `6418405`): the chore writes and the other silent writers announce one refresh per affected calendar group after the commit. Release note section 6 updated. |
| FX-FINAL / P0-09 concern 2 | The minified `error-states.js` threw "CONFIG is not defined" (NUglify leaves a script-local name inside a destructuring default un-renamed) | **FIXED** (always on): the three scripts with the pattern (`error-states.js`, `partial-data.js`, `error-boundary.js`) read the value in the function body; a lint test and a served-script test keep the pattern out. Found by minifying all 71 scripts with the real NUglify. |
| FX-FINAL / client I-1 (with C42) | The Calendar Modes Guide was hardcoded bilingual JS | **FIXED**: 35 `ModesGuide_*` resx keys (both languages), one panel in the interface language (the EN / עברית tabs are gone while the feature is on). The Hebrew is the old guide's text verbatim; the owner's C42 term decisions now change it in the resx files only. `Calendar_MoreRows` ("N more rows...", feature on) is the one other new key. |
| R158 | Owner purge and archive do not include Free Text, Cell Notes and their histories | **Decided: accepted for this release.** Recorded as DEF-ANNLIFE in `04_GAP_AND_RISK_REGISTER.md`; release note section 7. |
| C38 | Team shows legacy Overview ("C") notes of another desk by the picker rule, not Project-bounded | Record under DEF-PRJ as accepted (confirm in QA-01) or bound the loader in the final fix wave (small). |
| C39 | Page header 96 px too wide at 412 px (pre-existing) | Small always-on header fix with a screenshot round after the owner's play-test. |
| R139 | Lost-update check at draft staging time is done on the server | Confirm. |
| R140 | "Notify" respects the recipient's quiet mode (`personallyActionable=false`) | Confirm (reversible one-liner). |
| R143 | Two DB commands per render with the switch OFF inside the caller's own active draft are accepted as Draft budget | Confirm. |
| D-18 / R152 | The final whole-branch review runs on a Sonnet-class model instead of the plan's "strongest" | Accept, or ask for an independent re-review on the strongest model before the go. |
| — | Already decided and accepted (listed for the record, no action): **C26** On-Call TTFB; **C24** Backup restore unsafe while users are active; **C19 (2)–(6)** archive gaps; **C25** 313 B; **C30** e-mail timeout fix. Owner notes accepted: Free Text limit 1,000 characters (against the spec figure), unversioned note delete, paste over the limit silently cut, notification text drops invisible Unicode format characters, one IIS worker required. | Revisit only if the owner wants a change. |

## G. Findings to triage before G-06 (from the controller ledger; none is rated S1/S2 yet)

| Finding | Source | Rating in the ledger |
|---|---|---|
| F-H-R135-DOCK-OCCLUDES — the docked notes panel can occlude cells | UI-04 B | medium |
| F-C-KEEP-EDITING-FOCUS, F-C-DELETE-OTHER-WORDING, F-G-TWO-H1 | UI-04 B | low |
| F-CH-CELL-404 — `GET Annotations/Cell` 404 when a trainee-level user clicks a colleague's cell (composer still opens) | CH-B | check in the final rounds |
| axe: 2 new moderate nodes with the switch on (heading-order `#bottom-sheet-title`, region `#calAccessChipHint`) | B3 | **fixed in FX-6** (the sheet title is h2 only with the switch on; the chip hint is a labelled region); re-check in the browser matrix |
| Draft/Changes and CommitPreview need the roster gate when Overview drafts are allowed | TM-01 review M-4 | final fix wave |
| OV-02 / OD-02 / SH-03 / TM-01 review minors; the "E. Final whole-branch review list" of `open-items.md` | reviews | final fix wave |
| An existing legacy Overview note: confirm a keyboard/touch path exists now that LEG-02 and UI-05 are merged (earlier owner note said "mouse-only until LEG-02") | owner note | verify in QA-02 |
