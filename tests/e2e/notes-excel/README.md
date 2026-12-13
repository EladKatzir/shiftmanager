# notes-excel E2E harness (isolated instance)

Every browser test of the calendar Notes & Excel-like redesign runs through this harness against an **isolated
ShiftManager instance on `127.0.0.1:5199`** with a **fresh copy of a frozen DB snapshot**. It never touches the
developer's app (`:5000`) or the dev `app.db` (the snapshot reads it once, `mode=ro`, through the SQLite online-backup API).

Plain Python + Playwright (no pytest) and Windows PowerShell 5.1 (`pwsh` is not installed). All commands below run from the
repository root.

**Two agents, two lanes (HX-04).** Everything on this page describes **lane 1**, which is what you get when you give no lane. A second,
fully separate instance - **lane 2**, `127.0.0.1:5198` - can run at the same time for another agent: see [Two lanes](#two-lanes-hx-04)
(`-Lane 2` / `--lane 2` on every command; **a command without a lane acts on lane 1**).

## One-time prerequisites

* .NET 8 SDK, `git`, Python 3.11 with `playwright` and its Chromium (`python -m playwright install chromium`).
* `SM_TEST_PWD` = the password of the seeded `@test` personas. It is the `TEST_PASSWORD` constant in
  `Data/SeedData/BulkTestUserSeed.cs`; export it in your shell, **never commit it** (the harness redacts it from evidence).
* One frozen source snapshot (`baseline/source_snapshot.json` pins its SHA-256; the file lives in `%TEMP%\sm-notes-src`):

  ```powershell
  powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\snapshot.ps1
  ```

  It only reports when the snapshot is intact. Re-capturing needs `-Force` **and implies new golden baselines**.

## Daily use

```powershell
# 1. build the current checkout, copy the snapshot, start the instance (about 1-2.5 minutes; stops a previous instance first)
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1

# 2. preflight (proves the DB wiring) + the default tests
python tests\e2e\notes-excel\run_e2e.py
python tests\e2e\notes-excel\run_e2e.py --only "smoke*"        # glob on the test name
python tests\e2e\notes-excel\run_e2e.py --tag smoke            # tests carrying a tag
python tests\e2e\notes-excel\run_e2e.py --tag persona --tag security   # opt-in tests (see "Which tests run when")
python tests\e2e\notes-excel\run_e2e.py --list
python tests\e2e\notes-excel\run_e2e.py --only "bv08*" --arg perf_window=manifest --arg perf_baseline=default   # --arg KEY=VALUE -> ctx.args ("Performance baseline")

# 3. when done
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\stop_isolated.ps1
```

After a JS/CSS change: **stop -> republish -> start** (run `run_isolated.ps1 -KeepDb` to keep the data), then confirm a
literal of the new code in what the instance serves: `ui.served_literal("/js/calendar-quick-entry.js", "<new literal>")`.
Static files are minified at build time and a running instance serves its own published copy.

### Which tests run when

`run_e2e.py` without `--only` / `--tag` runs every `test_*.py` **except** those that declare `DEFAULT = False` - today the opt-in
set (they write fixtures / probes into the isolated DB, or are slow). A test selected with `--only` / `--tag` always runs.

| Tag | Tests | Default? |
|---|---|---|
| `smoke` | `test_smoke_recon` - login + BV-01-equivalent recon of the six views (read-only) | yes |
| `harness` | `test_harness_ui` - self-check of the `ui.py` helpers. **The canary for the harness itself**: run it after changing `ui.py` / `common.py` / `db.py` or when the app markup the helpers rely on may have moved | no |
| `persona`, `probe` | `test_bv11_persona` - persona capability matrix + probes vs `baseline/personas_e02fd55.json` (NT-73) | no |
| `security`, `probe` | `test_bv12_aes_probe` (`--arg aes=fixed\|baseline`), `test_bv13d_isolation` (`--arg iso=fixed\|baseline`) | no |
| `perf` | `test_bv08_perf` - 05 section 14 procedure on the dense data of `make_dense_data.py`; `--arg perf_window=manifest --arg perf_baseline=default` compares with `baseline/perf_e02fd55.json`, `--arg perf_record=default` records it (plain e02fd55 only), `--arg perf_strict=1` fails on any sub-check that could not be evaluated, on any caveat and on an INCONCLUSIVE comparison. A comparison ends `pass`, `fail` or **`inconclusive`** (own runner state, exit 4: a growth inside the measured noise, or a machine whose speed differs from the recording's). The committed `perf_e02fd55.json` is procedure revision 1 and is REFUSED until it is re-recorded (fix round 1). The paired experiment is `perf_paired.py`. See "Performance baseline". **Refuses to run (before any request) while the other lane's instance is listening** (HX-04: a timing run needs the machine quiet), and `--arg perf_record=default` is refused on any lane but 1 (the committed baseline has one canonical writer; record from lane 2 only with another `--arg perf_record=<file>`) | no |
| `a11y` | `test_bv21_a11y` - local axe-core on the six views + accessible names; "no new violations" vs `baseline/axe_e02fd55.json` | no |
| `p0-01`, `security`, `css` | `test_p0_01_css_injection` - an on-duty note and a stored tab colour never reach inline CSS (Shifts tab strip, On-Call chips, `/Admin/Organization/Tabs`); RED on a build without P0-01, GREEN with it. No silent no-op: the `--row-color` check fails when it compared no duty-type row, and the tab LINK's own inline style is checked as well as its descendants'. Writes QA- fixtures (on-duty rows, QA tabs) and removes them again | no |
| `p0-01`, `appearance` | `test_p0_01_appearance` - computed styles + row screenshots of every chip kind and tab dot; run FIRST on a fresh copy of the base build, then on the P0-01 build with `--arg compare=<the first run's test_p0_01_appearance_appearance.json>` (must show no difference). `--arg compare=` REFUSES (before anything is written) a file that cannot be read, is not an evidence JSON of this test, records no build, or comes from the SAME build; a run fails unless a chip of each of the five role tokens (`chore`, `duty`, `text-entry`, `overview-note`, `shift`) exists on BOTH builds. The QA tabs are named `QA-appearance-valid` / `QA-appearance-nocolor` on every build (the strip is compared), so the run's label (`QA-appearance-<run id>`) is NOT in the rows: it rides only in the SQL comment of the INSERT (what `db.fixture_write` requires) and in `fixture_writes.jsonl`; leftovers are found by the name pattern `QA-appearance-%`. The cleanup checks every endpoint answer and counts the live rows left (any > 0 fails the run; `test_p0_01_appearance_appearance_cleanup.json`) | no |
| `p0-04`, `overview`, `note` | `test_p0_04_overview_legacy_note` - the Overview legacy note (C) is visible behind chips, the editor is pre-filled and shows Delete only when a note exists, Delete goes through `FeedbackModal.confirm` (never `window.confirm`), and the confirmation stacks above the editor (R17: backdrop click / Escape / Cancel keep the editor and its text; focus returns to `#noteText` after each of the three; the page scroll lock is restored; the confirmation's title / OK / Cancel labels are the localized Delete / Delete / Cancel strings and its OK button is `btn-danger`). Editing the prefilled text of an existing note and saving stores exactly the edited text (byte for byte, Hebrew in the RTL flow), then puts the note back. LTR and he-IL RTL; long, `<script>` and many-chip notes; Team's own-desk cells. RED on a build without P0-04, GREEN with it. Writes QA- fixtures and removes them again. `--arg compare=<the other build's test_p0_04_overview_legacy_note_visual.json>` lists the visual differences (cell/row heights, note styles, screen and print); `--arg warm=prime --arg warm_profile=<dir>` on the base build, then `--arg warm=check --arg warm_profile=<dir>` on the P0-04 build, proves the new behaviour appears on a normal navigation with a browser profile whose HTTP cache was filled by the base build (no hard refresh); `prime` writes its build into `p004-primed-build.txt` in the profile folder and `check` fails when that marker is missing or names the build under test | no |
| `p0-11`, `security`, `realtime`, `audit` | `test_p0_11_payloads` - no legacy note text in realtime events or in the Overview note audit row (AC-09). Captures the SignalR WebSocket frames (`page.on('websocket')`, `framereceived`) that real peers receive: the Overview peer (`kabar.tzafona@test`, a real Overview page that reloads on `NoteChanged`; the capture hangs on the Page so it survives the reload) for an Overview note create / update / delete by `moladmin.oren@test` (event C, group `overview-{desk}`), and the Tech-molecule Shifts peer (`emp.tech.tao@test`, group `shifts-{techMolecule}-0`; B's group is joined only by a Tech Shifts page, a workforce molecule never joins it) for a Quick Entry create / delete by `emp.tech.pie@test` (event B). Latin + Hebrew `QA-P011-` markers. Asserts (a) the frames WERE received after the peer joined the group, (b) no raw or decoded frame holds a marker and the `note` / `text` property is null, (c) the audit row of each C save reads `<created\|updated> overview note <id> for user <uid> on <date> (<n> characters)` and holds no marker text, (d) live behaviour as before: the Overview peer reloads exactly once per C event and shows the stored note; the Tech Shifts peer refreshes in place (no navigation) and shows / drops the entry chip. The B audit rows still hold text (DEF-AUDTXT-AB, recorded as evidence, not asserted). RED on a build without P0-11, GREEN with it. Writes QA- fixtures (and the audit rows their saves produce) and removes them again | no |
| `p0-08`, `security`, `api-keys` | `test_p0_08_api_keys` - API keys are hash-only and revealed once to their owner. `moladmin.oren@test` requests on `/My/ApiKeys`, `areaadmin@test` approves with chore scopes (and a second request with `expiresInDays = -1` for an expired, unrevealed key), all through the page's own controls. Each lettered assertion needs at least one executed check: (a) the approver's response body and DOM hold no `sk_` token and no `#copyApiKeyBtn` (also after the owner's reveal), the key row is owned by the requester (`CreatedBy`), records the approver (`ApprovedByUserId`) and is unrevealed; (b) the requester reveals once (`#copyApiKeyBtn[data-api-key]`, `Cache-Control: no-store`, gone on the next load; the key is held in memory only and registered with `common.register_secret`); (c) `POST /api/v1/chores` with that key is credited to the requester (`Chores.CreatedBy` and the response's `createdBy`, never the approver); (d) a second reveal is refused (the form is gone, and a direct POST of the Reveal handler gives `ApiKey_Error_AlreadyRevealed`, no key, same hash, the key still works); (e) the approver's Reveal POST on the still-unrevealed key gives `ApiKey_Error_NotOwner`; (f) "closed the page before copying": a new page shows no key, the owner regenerates (no key in that response), the old key gets 401, the owner reveals once more, the new key works; (g) `PlainTextKey` is NULL in every row, the bytes of every revealed key appear 0 times in `app.db` and `app.db-wal` (control: the new key's stored hash IS found there), no audit row holds a key; (h) the real page renders the partial `_ApiKeyRevealState` by name for real keys in every state (unrevealed: status 200 + the Reveal form; revealed: the mask; expired and unrevealed: the expiry line, no form); (i) a revoked key (revoked through the page's admin revoke control) gets 401. The English messages are read from `Resources/SharedResources.resx` of the checkout that runs the harness, so run the harness from the P0-08 checkout (its resx holds the keys) against an instance built from the base sha (`run_isolated.ps1 -Build <base sha>`); that is how the RED is produced. From a checkout whose resx lacks a P0-08 key, `message()` raises `ConfigError` and aborts the run: that records no RED. On a build without the Reveal flow the key the approval page showed is used for (c)/(i) and recorded as `keySource`. RED on a build without P0-08, GREEN with it; needs a FRESH copy (refuses one that holds its `QA-P008-` rows). Writes QA- fixtures and removes them again; a before/after digest of every domain table must show no difference | no |
| `p0-01b`, `security`, `css` | `test_p0_01b_color_sinks` - a stored color reaches inline CSS only as a strict `#RRGGBB`, at every sink. Writes `QA-P001B-` fixtures (per payload: an on-duty type, a shift category + a shift type with a row color, a chore category + type + a membership of the subject user, an inactive job type, a calendar tab; payloads: the BV-04 `red; outline:4px dashed`, `}`, `url(`, quotes, Hebrew, a named color, 3-digit `#fff`, a valid hex followed by a smuggled declaration, `url(//...)`, and one valid `#1E88E5` control) and reads every sink: `--row-color` (On-Call and Shifts rows), `--group-color` (Chores and Shifts groups), the On-Call legend dot, `/Admin/Config` icon and badge, the Chores legend dot (default `#6B7280`) with its distinct `chore-pattern-0..5` classes, the `/Owner/Blueprints` dot (default `#888`; only its `background:` declaration is pinned, as is the `/Admin/Config` badge's) and its `data-color`, the quick-entry `<option data-color>` of Chores and Shifts (by-person view) PLUS the real JS sink (Quick Entry is driven on Chores and the color dot of each fixture item in the dropdown is read); On-Call's `#dutyTypeSelect-quickentry` and its JS color dot were retired by P0-02 (R70: the sink is removed, not changed - the test asserts that the select stays absent), and the admin swatches / `data-color` of ChoreTypes (a bad color shows no dot and its cell shows the existing `-`), DutyTypes, JobTypes and Tabs. For every payload: no fragment of it in the inline style, computed `outline-style: none`, the sink's documented fallback (no inline color, or its default color), the valid control rendered exactly, HTTP 200; no payload marker in any `style` / `data-color` of any visited page. Then the client collapse path of a colored row on the Shifts by-shift view (the row is revealed first - lazy rows past the 50th are `display: none` - then collapse by the header -> hidden, reload -> still hidden, expand -> shown with `--row-color` unchanged) and, on the Shifts by-person view (> 50 rows), a RECORDED (not asserted) observation whether a lazy-row reveal shows rows of a collapsed group. Cleanup deletes every fixture row; the test fails if a `QA-P001B-` row remains or the digest of the touched tables differs. The evidence file is written on every exit, also when the fixtures or the cleanup raise (`aborted` holds the error, `fixtures` the rows created so far); the cleanup still runs and the run still fails. RED on a build without P0-01b (`run_isolated.ps1 -Build 4325cff`), GREEN with it; needs a FRESH copy (refuses one that holds `QA-P001B-` rows). The admin pages are opened by the first persona that gets in (`moladmin_oren`, `areaadmin`, `owner2`, `kabar_tzafona`); the actors are recorded in the evidence | no |
| `p0-01b`, `appearance` | `test_p0_01b_appearance` - valid stored colors render exactly as before the always-on guard: computed styles (`color`, `background-color`, the border colors, `outline-style` / `outline-color`, `display`, `background-image`), the custom properties `--row-color` / `--group-color`, the inline `style` and `data-color`, and an element screenshot (sha256) of every sink that renders a valid color: On-Call and Shifts rows, Chores / Shifts group headers, On-Call and Chores legend dots, the `/Admin/Config` icon and badge, `/Owner/Blueprints` dots, the ChoreTypes / DutyTypes / JobTypes / Tabs swatches and dots, and the `data-color` of the quick-entry option lists. Colors come from the frozen snapshot where it holds one; `QA-P001B-ap-*` fixtures with a valid `#RRGGBB` (mixed case) only where it has none (shift category + type, chore category + type, calendar tab); the fixtures are removed again and the digest of the touched tables must not differ. Run FIRST on a fresh copy of the base build (`run_isolated.ps1 -Build 4325cff`; writes `test_p0_01b_appearance_appearance.json` + the screenshots), then on a fresh copy of the head with `--arg compare=<that JSON>`: 0 differences in computed styles, custom properties, `data-color` and the normalized inline style are required; screenshot hash differences are listed (`screenshotsDiffer`, also in the run notes) and need an explanation. `--arg compare=` REFUSES a file captured from the same `buildSha`, from an unfinished run, or without a `buildSha`, before anything is written. Not covered: the colored COLLAPSED server-rendered row (R56/R57; no producer sets it, R58). Needs a FRESH copy (refuses one that holds `QA-P001B-` rows); run it before a baseline capture, never on the capture's copy | no |
| `p0-02`, `quick-entry`, `on-call` | `test_p0_02_oncall_qe_people_only` - On-Call Quick Entry on a duty row (`tr[data-row-id=dutytype-N]`) offers and accepts only people (DEF-B1). LTR (en-US) and RTL (he-IL), each: (1) `#assigneeSelect-oncall` has `data-item-type="user"` and On-Call renders no `#dutyTypeSelect-quickentry` / `[data-role=quickentry-dutytype]`; (2) opening a Hakam cell lists only users, no group header; (3) BV-04b: the Lead duty type's name and "Lead" typed in a Hakam cell offer no item under a "Day Shifts" header and only users, the first listed person is picked and the `QuickAddOnDuty` request carries that person's id (a build that still offers a duty item is picked too and the wrong `assigneeId` is recorded: the bug, `assigneeId` 1); (4) sad paths: every duty-type name offers no duty item, Hebrew final letters (a user whose Hebrew name holds one is found with the final and the plain letter), empty query; (5) happy path: typing a person's name assigns THAT person to THAT duty type (request body + DB row); (6) officer rank: a non-officer on the Lead row gets the server's 403 `OFFICER_RANK_REQUIRED` message shown unchanged in the feedback modal; (7) B5 on On-Call (bv04 `B5_oncall_tab`): `No matches`, Tab moves to the next cell with an empty input and sends nothing; (7b) a duty row shows no slash command palette (`/`, `/d`, `/duty` open nothing; control: `/` on a Shifts cell does open it); (8) guard: with the markup tampered back to the pre-fix shape (`data-item-type` removed, a duty-type select injected) picking the duty item sends NO request, closes the input and shows the localized `QuickEntry_DutyRowPeopleOnly` hint; (9) the served minified `/js/calendar-quick-entry.js` holds that key. The app learns the user's language from the culture cookie (`PreferredLanguageLearningMiddleware`), so the LTR flow pins en-US and the run puts the persona's stored `PreferredLanguage` back (asserted; the RTL context is closed first - its open page keeps re-learning he-IL - and the value is read again at the very end). Assigns through the app's own endpoint and cancels every row it made (any live row left fails the run). RED on a build without P0-02 (`run_isolated.ps1 -Build 607c53c`), GREEN with it; use a FRESH copy | no |
| `p0-03`, `quick-entry` | `test_p0_03_qe_tab_no_autocommit` - Quick Entry's Tab commits only an item the user explicitly navigated to (DEF-B5b): ArrowUp / ArrowDown or a pointer that ENTERS a different option than the one it was last over (a jitter inside the same row never overrides a later arrow choice, hover never moves the keyboard highlight, and a pointer choice ends when the pointer leaves the dropdown while an arrow choice does not); whatever a render auto-selected (the "Add day note" fallback on Shifts, the "Create chore" fallback on Chores) is not a choice and Tab then just advances to the next cell. LTR (en-US) and RTL (he-IL), each on a fresh page load per case: (1)(2) unmatched text and the Hebrew "יום בים" (DEF-HEQE) + Tab on a Shifts By Shift cell: the day-note fallback is offered, no write request, no new `CalendarDayNotes` row, the input moves to the next cell and is empty; (3) text that matches people + Tab with no arrow / hover: nothing is assigned; (4) Chores: unmatched text + Tab: no `QuickAddChore`, no `Chores` row; (5) ArrowDown + Tab: one `AssignEmployee` for the highlighted person (request body + DB row); (6) pointer over the 4th person + Tab: `AssignEmployee` for THAT person; (7)(8) arrow / hover on the day-note fallback itself + Tab: it commits; (9)(10) Enter still commits the auto-selected fallback and the top match; (11) ArrowDown, then one more typed character, Tab: the choice is forgotten, nothing is assigned; (12) IME composition in progress + Tab: nothing is sent, the input stays; (13) the `/` palette: Tab alone advances, ArrowDown + Tab still inserts the `/home` chip; (14) pointer over the 3rd person, ArrowDown, a 2 px jitter inside the 3rd row, Tab: the HIGHLIGHTED (1st) person is assigned; (15) ArrowDown, the pointer moves onto the 4th row, Tab: the 4th is assigned and the keyboard highlight stayed on the 1st; (16) pointer over the day-note fallback, then out of the dropdown, Tab: nothing is sent; (17) ArrowDown, the pointer enters the 4th row and leaves, Tab: the arrow choice (1st) is assigned; (18) the served minified JS holds the `mousemove` and `mouseleave` listeners. A "write" is any non-GET request except telemetry, the SignalR hub and the read-only busy lookup (`NOISE`). The people lists are the legacy ones (`FF_CATEGORY_BASED_SHIFT_ELIGIBILITY` is off on the snapshot; the eligibility list auto-selects its top person through the same `selectedIndex` and is not exercised). Assigns and clears through the app's own endpoints; the empty slots / shift instances an assign + clear leaves behind and the cancelled chores are removed with a labelled `db.fixture_write` (FK cascade), so the DB counts end as they began and any row left fails the run. The run puts the persona's stored `PreferredLanguage` back (asserted). RED on a build without P0-03 (`run_isolated.ps1 -Build a754d7d`; cases 14, 16, 17 and the `mouseleave` literal are RED on `9b1d25a`, the build before fix round 1), GREEN with it | no |
| `ui-02`, `rendering`, `annotations` | `test_ui02_rendering` - phase B of UI-02 (server rendering of previews, note markers, inherited levels, `GET CellFragment`) in a real browser, EN and he-IL (RTL), 1440 and 412 px (coarse pointer), the week and the month view. Flips `FF_CALENDAR_ANNOTATIONS` through the Owner page, writes a dataset through the app's own endpoints (`ui02_kit.Dataset`: header / slot / person / duty annotations, notes, three QA tabs - one deleted so its level reads "removed tab" - and Dana's chips) and removes every row again (digest of the touched tables equal before / after; switch and `PreferredLanguage` restored and asserted). Cases: served assets; grid root attributes (scope, write window N3, the ONE hidden shared pencil, no per-cell pencil on empty cells I-2); previews (2-line clamp, expand shown only on overflow, long token, 30 lines + emoji, HTML as text, bidi); inherited levels on All and on a tab (dots only via `#RRGGBB`, `from All` / `from tabs (n)`, `(removed tab)`); chip indicators (By Shift -> person-day, By Person -> slot; hidden when the linked anchor is empty; never on chores / duties); `CellFragment` (shape, version equal in grid / fragment / GET Cell, markup equal to the grid's container, compact, 400 / 401 / 404 codes, foreign draftSessionId); Chores and On-Call grids; Overview and Team (assets only); a reader; RTL; phone; month; and `switch-off`: the five pages with the stored rows still in the DB show none of it (no markup, no link, no script, no text, endpoint 404). `findings` (app defects seen, not failing the run) are in the result and the evidence. Fix round 1 (build `0da4d64`, the UI-02-FX fixes) turned the recorded findings into assertions: the date header is as high with the switch on as off and `--excel-calendar-header-height` is the thead's height, the controls of one cell do not intrude into each other (F2), the month marker clears the `+` (F5), a cleared-only slot's fragment is empty (F3), names are `<short label>, <row>, <day>`, Chores / On-Call are checked on snapshot weeks that really have chips. RED on the build before UI-02 (`run_isolated.ps1 -Build f44e733`): every switch-on case fails except the parts that do not depend on the layer (`switch-off`, and the empty-week part of `row-heights`); on `e5ff956` (before the FX fixes) `row-heights`, the F2 / F5 checks and the names fail. **No timed budget** (CellFragment p95, TTFB, bytes on dense data) - that is the later perf visit **Fix round 2 (GREEN on `e67e360`)**: the per-cell pencil of a fine pointer rests at opacity 0 (asserted for every annotated cell); `GET CellFragment` for a never-written slot is an empty `html` with version 0, a writer's untouched header is the pencil-only container, a reader's untouched header is empty like the grid; the shared pencil's rest state is read with the pointer parked outside the grid (UI-03b shows it in the empty writable cell under the pointer); the past day is yesterday, so the chip / dimming cases also run on a Sunday and a Monday. | no |
| `ui-02`, `popover`, `ui02-a11y` | `test_ui02_interaction` - phase B of UI-02, what a user can DO today (no editor yet): the expand popover opened from the expand button and from the marker (full text + notes + the other level, `textContent` only, portaled to `<body>`, `z-index` between the sticky header and the bottom sheet / modals (F8), focus in and back to the opener), closed by Escape / outside mousedown / the close button / refresh / resize / page scroll, a second real click or tap on the same opener closes it, with no remove-and-add (F6), the I-5 / N2 scroll rules (wheel and End INSIDE the 3000-character popover keep it open, keep the focus and move nothing behind it, from a page that has room to scroll in that direction), placement (inside the viewport, flips above, not covered by the sticky header), keyboard (tab order marker -> expand -> pencil, Enter / Space / Escape, visible focus), he-IL and phone (tap, tap outside); past-day dimming (annotation not dimmed, chips .5, `+` at .04 resting / .35 hover, header .45); the print rule; axe (colour contrast and every other rule on the annotation nodes, light / dark / he-IL / phone, plus the open popover and the current week with no exemption for today's header; the week-view cell marker must pass `target-size` on a coarse pointer, the other controls' `target-size` is recorded as a finding). Same dataset, cleanup and digest rules as `test_ui02_rendering`. RED on the build before UI-02 (the expand script does not exist) **Fix round 2 (GREEN on `e67e360`, with UI-02-FX2 / UI-03b / UI-04 / UI-05 merged)**: the notes marker opens the notes panel (`aside#calCellNotesAside`; on a 412 px phone the page `/Calendar/Notes`) and no longer the text popover (UI-04); on a phone a tap on the expand control / the marker / inside the popover never opens the cell's bottom sheet (AF-3), one popover per tap, a second tap and an outside tap close it (F6 on touch), a tap on the cell itself opens the sheet with the `Text and notes` entries (UI-05); F8 is also the browser's hit test where the popover lies over the sticky label column, with the z-index forced to 1 as the control; today's band contrast is measured against the first opaque background, with a recolour control. | no |
| `ui-02`, `fix-round`, `ui02-a11y`, `browser` | `test_ui02_fixround` - UI-02 phase B fix round 1: the browser proof of the UI-02-FX fixes (build `0da4d64`), every item a HARD assertion with its measured numbers in the evidence JSON. Sections (`--arg sections=a,b` runs a subset while developing; the evidence runs are whole): `header-empty-band` (F7 / N1: the empty writable header band is out of flow, in the date line, clear of the date text / the resizer / the legacy chip row, hidden at rest on a fine pointer, 24 px on touch, focus ring checked by keyboard focus, computed overflow and pixels outside each side, EN / HE / month / phone, column widths 140..40 px with R131b recorded below ~100), `header-height` (thead on == off, `--excel-calendar-header-height`, the month on touch +22 px), `cell-controls` (F2 / R128 / R131 / C29 / F5: pairwise intersections of marker / expand / pencil / inherited line / `+` / badge, the preview's reserve against the last line's `Range` rect, the 24 px marker box, the month marker / `+` gap, EN / HE x fine / coarse x week / month, the mixed-direction probe: a Hebrew text on the English page and an English text on the Hebrew page), `crowded-cell` (NT-16: badge + marker + `+` + pencil + expand + four chips, each hits itself), `names` (F9 / R127: CDP accessible names `<short>, <row>, <day> <dd/MM>` EN and HE, header controls, chip indicator, the popover dialog, idempotence after `calendar:grid-refreshed` and the app's own in-place refresh), `count-cap` (`99` / `99+`, full count in the name, Hebrew visual order, raw bytes `99&#x2B;`, month on touch), `contrast` (F1: header text carriers >= 4.5 light and dark, today / past / weekend, inherited line, axe color-contrast on annotation nodes), `pencil-inert` (Plan A section 8 case 5, with a calibration click proving the probe can see a flow open), `today-header`. Rulings that win over a check: R131 (a fine pointer's pencil may overlap the last line, a coarse pointer's may not), R131b, the touch month header is +22 px in flow, C29 (24 px only for the week-view cell marker on a coarse pointer). Opt-in; evidence carries the test file's sha256, the harness HEAD and the other lane's listeners before / after. RED on `e5ff956` (before the FX fixes) the F1 / F2 / F5 / F7 / F8 / F9 / C29 / `99+` assertions fail for the missing fixes **Fix round 2 (GREEN on `e67e360`)**: `cell-controls` reads the reserve from the container `.cal-annot` (UI-02-FX2 AF-1: 12 px fine / 16 px coarse on the page's inline-start side while the expand control is shown, 16 px inline-end for a coarse pointer's pencil, the `<bdi>` preview carries none; AF-2: the month's inherited line 16 / 20 px clear of the pencil), with the pre-fix rule injected as the negative control; `pencil-inert` became `pencil-acts` (UI-03b: the cell pencil, the shared pencil and the chip's context indicator open the Free Text editor on the right anchor; phone: full screen, never the bottom sheet; UI-05 sheet entries; switch off: the plain sheet); the contrast needs an opaque background and one visible carrier per header; the width series pins the table so the column really is 140..40 px (also RTL, touch 100 / 92 / 80); a legacy-chip week in `header-height`. | no |
| `leg-01`, `legacy-notes`, `day-notes`, `annotations`, `axe`, `tech-calendar` | `test_leg01_legacy_day_notes` - LEG-01 phase B: with `FF_CALENDAR_ANNOTATIONS` ON the legacy day-note chips of the Shifts date header and the day-notes panel are labelled as legacy (`--legacy` classes, tooltip first line "Legacy note", panel title "Legacy day notes", trigger aria-label "Legacy day notes for ..."), a chip click opens the panel, Escape returns the focus to the trigger, and `GET /Api/Calendar/Annotations/LegacyNote` (type A) returns one day note. Cases `A`-`F`, `T` and `H` (each a recorded section list, so a RED build lists everything missing): `A` switch OFF baseline (no legacy class / `data-annotations-enabled`, the plain labels, `LegacyNote` 404 for everything, the six page reads Shifts by person / by shift, Chores, On-Call, Overview, Team free of annotation markers, one refused delete, header / panel / page markup hashed into `offBaseline`; `--arg compare=<the other build's test_leg01_legacy_day_notes_evidence.json>` requires the OFF hashes to be identical and REFUSES a file of the same build); `B` labels, panel (dashed rows, focus into the panel, keyboard path, scroll lock), chip click, `+N` overflow, deactivated-tab badge, deleted-author label, tab semantics (All shows every tab's notes, a real tab only its own; day notes are molecule-scoped), panel scroll with 8 notes, header geometry ON vs OFF (the Free Text edit row of UI-02 adds its own height for writers; with it hidden the header equals OFF), the other pages; `C` the endpoint contract (200 shape and `Cache-Control: no-store`, 401 anonymous, 400 for every malformed variant, 404 for another molecule / Project / tab / unknown id / types B and C, never 403); `D` the offered x per persona ON == OFF, `canDelete` == offered x, refused deletes (403, note kept), real clicks deleting as author and as an AssignShifts holder; `E` a persona who SWITCHED desk (`group1` desk 1 -> 6, control `mil1` desk 1 -> 2): `canDelete` equals the real `DeleteDayNote` verdict; `F` a header with BOTH a Free Text band (created through `POST /Api/Calendar/Annotations/FreeText`) and legacy chips: band first, no overlap, both readable; `T` the Tech calendar (molecule 6 Shikma; a day note WITHOUT a job type is the Tech calendar's own note - NULL is a value): notes written through `QuickAddDayNote` by `lead.pm.yekev` (AssignShifts on the molecule) and `emp.tech.pie` (note permission only, another desk): switch OFF = today (plain labels, `LegacyNote` 404, one refused delete, the Tech page hashed into `offBaseline` for `--arg compare=`); switch ON = legacy chips and panel, grid scope `shifts:6:tech`, every desk of the molecule sees every note, `LegacyNote` 200 through the Tech scope only (404 through a job-typed scope of the same molecule, another molecule's scope, a tab scope, a viewer who cannot see the molecule, and a job-typed note through a Tech scope), the offered x ON == OFF == the rule, `canDelete` == offered x, refusals (403, note kept), real x clicks as the author and as a non-author AssignShifts holder (`kabar.yekev`), and the 400 of `QuickAddDayNote` for a job type on a Tech molecule / none on a job-typed one; `H` en-US and he-IL x 1440 and 412 px x light and dark: chip look, WCAG contrast of the computed colors, axe on the header cell and the open panel (serious / critical fail), screenshots. Day notes are created through the app's own `QuickAddDayNote` (it always inserts and rejects empty text; deleting is `DeleteDayNote`); raw `db.fixture_write` only for the deactivated tab, the deleted author and the Free Text rows (the app only clears the text). RED on a build without LEG-01 (e5ff956), GREEN with it (2be7e88). The run puts the switch and `moladmin_oren`'s `PreferredLanguage` back (asserted); a before/after digest of the seven annotation tables (`CalendarDayNotes`, `ShiftTabs`, `CalendarFreeTexts`, `CalendarFreeTextRevisions`, `CalendarCellNotes`, `CalendarCellNoteRevisions`, `DraftAnnotationChanges`) must show no difference. Not covered by that digest and not removed: the shared Project-2 tenant of case `C6` (`fixtures/make_second_tenant.py`: Project / Area / Molecule / desk / manager; idempotent, shared with BV-13d and P0-07), which stays in the throw-away DB copy | no |
| `ui-04`, `cell-notes`, `notes-panel`, `annotations`, `axe` | `test_ui04_cell_notes` - UI-04 phase B (modules `ui04_kit.py`, `ui04_cases_ab.py`, `ui04_cases_cde.py`, `ui04_cases_fghi.py`): the Cell Notes panel (`aside#calCellNotesAside`), `/Calendar/Notes`, `GET .../CellLabels` and the note endpoints through the real UI as the right personas. Opt-in; `--arg cases=A,B` runs a subset (the cases that need the fixtures of `D` are `D` with `G`/`H`), `--arg compare=<other build's test_ui04_cell_notes_evidence.json>` compares the switch-OFF markup hashes (refuses a file of the same build). Cases: `A` switch OFF (no markup / script / stylesheet, notes page and every annotation endpoint 404, Shift+F2 inert); `B` open / close / placement (marker and Shift+F2 open ONE panel, CellLabels identity EN/HE, four close paths + focus return, Escape ladder, deep link, docked >= 1100 px narrows the grid (R134), overlay below, full page <= 768 px); `C` CRUD (add without reload, empty refused, edit with version check, conflict overwrite / use theirs / keep editing, delete + undo by author, moderator delete + only-moderator undo, history + restore a version, one POST per double press / held Enter, 2000 limit typed / pasted / over, hostile text as text); `D` authorization parity (offered actions == the rules == GET Cell flags for writer / employee / third persona, every offered action succeeds, refused writes 403/404 and change nothing, another desk / molecule indistinguishable from an unknown id, the Team-projection name gate of CellLabels and the hidden-person oracle (SEC-1)); `E` timestamps in the viewer's zone (America/Los_Angeles EN, Asia/Kolkata HE) == DB UTC, `Z` on every endpoint; `F` live updates (add / edit / delete from a second session without reload, unsaved text and focus kept, the edited note deleted elsewhere, marker follows with the panel closed); `G` `/Calendar/Notes` (per persona, add=1, back link, source link, Team projection, 100 notes, empty state, malformed queries == unknown scope); `H` keyboard (Shift+F2, Tab order, no trap, Ctrl+Enter, Escape ladder), roles / names / focus ring, axe EN/HE x 1440/412, contrast light/dark, RTL dock + `dir=auto` / `<bdi>`, coarse-pointer marker size and the R135 `.bottom-dock` overlap (recorded); `I` served script literals, endpoint headers, no console / page / CSP / unexpected failed requests over the run. Every note is written through the app's own endpoints (the 100-note fixture of `G4` is the one raw `fixture_write`); the clean-up removes every `CalendarCellNotes` / `CalendarCellNoteRevisions` row created after the run started, puts the switch and each persona's stored language back, and the seven annotation tables' digest must be unchanged | no |
| `b1`, `sh-01`, `sh-02`, `sh-03`, `ui-03`, `ui-06`, `shifts`, `draft`, `annotations` | `test_b1_shifts` - B1, the combined phase-B round for the Shifts calendar (module `b1_kit.py`, on top of `ch_kit.py` / `ui04_kit.py` / `ui02_kit.py`). Opt-in; `--arg cases=SH01a,UI03a` runs a subset (always ends RED with a `PARTIAL RUN` line). Needs the switch row flippable through the Owner page and starts with it OFF (the harness preflight writes a legacy day note). Week a holds SH-01 / SH-02 / SH-03, week b UI-03 / UI-06. Cases: `SH01a` slot + header text save and show after a reload, By Person shows the header text, the other job type does not, no legacy row; `SH01b` Cell Note on a slot; `SH01c` the row-less calendar (System / BR) takes header text; `SH01d` switch OFF (no annotation UI, endpoints 404, legacy Quick Entry day note still writes); `SH02` person-day text lights the By Shift chip and a slot text the By Person chip, the chip opens the linked editor; `SH03a` Quick Entry day note: empty header prefill, pending panel Append / Replace / Cancel; `SH03b` an old client `POST QuickAddDayNote` with the switch ON -> 400 `LEGACY_WRITE_DISABLED`; `SH03c` a held Enter acts once; `UI03a` Enter / Shift+Enter / Tab / Shift+Tab / Alt+Enter / Escape; `UI03b` a peer's save on another cell never touches the typed text (no reload); `UI03c` conflict panel on the same cell (Keep mine / Use theirs); `UI03d` reload with an unsaved draft (unload prompt) -> recovery panel (Use / Discard draft); `UI03e` he-IL RTL (Tab = next date, Alt+Arrow stays in the editor); `UI03f` / `UI03g` 412 px touch (tap -> full-screen editor, Save button; Cancel button on the screen); `UI06a` a staged Free Text is private and a clean commit publishes it; `UI06b` a colleague's live edit before the commit -> clash dialog (Cancel keeps the draft, Keep live / Use my draft per cell). Peer = `kabar_tzafona` (`assigner_oren` cannot write Shifts annotations). A beforeunload prompt of a dirty editor is recorded and must be expected; the 409 `DRAFT_INACTIVE` read right after a commit is the designed signal (`readsLive`) and allowed only in the commit window. Fixtures: annotation rows, assignments / instances, draft sessions and staged rows, stored mode preferences; removed by id floor / label (children first), the digest of the touched tables must be unchanged | no |
| `ch-01`, `ch-02`, `chores`, `annotations`, `refresh` | `test_ch_chores` - CH-B, phase B of CH-01 and CH-02 (module `ch_kit.py`): the Chores page in a real browser. Opt-in; `--arg cases=CH01,CH02a` runs a subset (a subset is a development run and always ends RED with a `PARTIAL RUN` line). Switch ON: `CH01` entry points (Regular click on own / colleague / any row per R112, silent Add note, Free Text mode hint, Enter / `+` -> sheet, F2 / Shift+F2, a drag opens nothing, Quick Entry mode unchanged, Quick Entry offered only to CanEdit, outside the write window = hint only, touch 412 px, he-IL); `CH02a` dirty Free Text editor, `CH02b` non-empty Quick Entry input, `CH02c` dirty notes composer survive a peer event (no GetChoresData, no grid fetch, navigation type `navigate`, text and caret kept, one in-place replay after it closes); `CH02d` empty open Quick Entry input survives the swap and still creates a chore; `CH02e` burst -> one in flight + one trailing; `CH02f` failed fetch (500, abort) -> reload only when nothing is dirty; `CH02g` filter / lazy window / chips / Quick Entry after a swap; `C17on` / `C17off` the Chores search on the shared row-visibility rule in both switch states; `R93on` / `R93off` a switched member sees the active desk's molecule (same-molecule control and a forged cookie change nothing); `CH02h` switch OFF = the reload baseline. The peer event is a Draft Mode commit by `assigner_oren` (the only writer that publishes `ChoreChanged`); the clean-up removes the peer chores, draft sessions / cells and stored mode preferences, flips the switch back, and the digest of the touched tables must be unchanged | no |
| `ui-01`, `ac-2`, `nt-62`, `modes`, `quick-entry` | `test_ui01_modes` - UI-01 phase B: the three-mode selector (Regular / Quick Entry / Free Text) and its activation router with `FF_CALENDAR_ANNOTATIONS` ON; the switch is flipped through the Owner page and put back, the BV-11a on-duty fixture is created first (the persona baseline was captured with it). LTR (en-US) and RTL (he-IL, the culture cookie set after the login), cases: C1 (AC 2) Free Text picked on Shifts By Shift -> one `POST /Api/Calendar/Annotations/Mode` (204, body `{scope, mode}`) and the `UserCalendarModePreferences` row; By Person (toolbar link), tab Geo and a reload keep it, the SERVER-rendered selector already says so (no flicker, no POST on load); Chores stays Regular; Quick Entry on the Text calendar does not touch Alhut; a second persona in the SAME browser profile (a left-over `quickEntryActive` flag included) sees Regular, QE stays off, and the flag is neither read nor written; C2 (NT-62) the selector offers Quick Entry exactly where today's toggle renders (on Chores only to a CanEdit user) and Free Text only with a writable anchor (persona x six views, en only; Team never Free Text; a viewer none); a stored Quick Entry on a touch-only context (`has_touch`, no fine pointer) is effective Regular, its option hidden, the stored value untouched, and the same page on a fine pointer is Quick Entry again; C3 (R112) a Chores note writer WITHOUT CanEdit gets no Quick Entry option and no legacy note box (one on the Chores roster writes through Free Text, stored and effective; one off the roster has only Regular), a CanEdit assigner keeps the `/` palette and "Create chore", Overview / Team Quick Entry offers no assign commands; C4 Just Mine: a stored Quick Entry loads as effective Regular with no toast, clicking it gives exactly one toast and changes nothing; C5 412 px: the selector is in the Tools overflow sheet (44 px targets, no duplicate id), a pick closes the sheet and applies, no Quick Entry on a touch device; light / dark contrast of the checked option; C6 (NT-18, a dirty Free Text editor is saved before a mode switch) is NOT run: the editor is UI-03 - listed for UI-03's phase B, `CalendarEditGuard` is not stubbed; C7 a failing store (HTTP 500, a dropped request): the mode still changes locally, one localized warning toast, nothing stored, the next change stores its own mode; C8 keyboard: one tab stop, arrows move AND select (RTL: ArrowLeft = next), Home / End, Tab leaves; C9 switch OFF (en only): no `data-calendar-modes`, selector, mode assets or `window.CalendarModes`, the Mode endpoint 404 and never called, today's toggle and `localStorage` flag behaviour, the Chores note box, 30 persona views (5 personas x 6 views) equal to the committed `personas_e02fd55.json`, and the normalized HTML of the six views of three personas recorded (`--arg compare=<other build's ui01_modes_evidence.json>` COMPARES them with that build's pages, with the host's disk-space percentage masked only inside the "Disk space ... (N% free)" alert: a difference FAILS the run, `--arg compare_strict=0` only lists it), and the Just Mine toast of the old toggle is asserted. Every pick that stores is checked for HTTP 204 and the stored key (`shifts:N:N`, `chores:N`, `onduty:N`, `overview:N`, `team:{desk}`). The only rows the test creates are `UserCalendarModePreferences` (through the selector itself), removed with a labelled `db.fixture_write`; a DB digest taken after the fixtures and again at the end must show no change in `UserCalendarModePreferences`, `CalendarFreeTexts`, `CalendarTextEntries`, `CalendarDayNotes`, `ShiftAssignments`, `Chores` and the `FeatureFlags` rows (time stamps aside) (`digestDiff` in the evidence); a left-over row, a page error, a native dialog, a changed row or a switch that is not back fails the run. Needs a FRESH copy (it refuses stored modes). The run puts each persona's stored `PreferredLanguage` back (asserted). RED on a build without UI-01 (`run_isolated.ps1 -Build e7a791d`), GREEN with it | no |
| `evt-04`, `nt-24`, `ac-22`, `details` | `test_evt_04_assignment_details` - the read-only assignment details (D14, D43). With `FF_CALENDAR_ANNOTATIONS` ON a click on the body of a shift, chore or duty chip opens ONE read-only popover from `GET /Api/Calendar/Annotations/AssignmentDetails` (title, type, date, times, assignee, trainee, the assignment's own note as TEXT); with it OFF the grid carries no `data-details-*` / `data-annotation*`, no script, and the endpoint answers 404. Cases: B1 switch off = today (Shifts By Shift and By Person, Chores, On-Call; again after ON then OFF), B2 markup of the four views (and the served, minified script), B3 popover content + Escape / close button / outside click + a second chip replaces the first, B4 the (type, user, date) form of the overlay chips, B4b NT-24 (the D / E / F assignment notes are shown only in the details: the Cell / Range answers count no Cell Note and no Free Text for those cells, no note marker sits there, the D and E text is in none of the four grids; the E duty is created through `QuickAddOnDuty`), B5 NT-72 (every not-found shape answers the SAME 404, malformed = 400, anonymous = 401, `no-store`), B6 personas (`emp_tz_alhut`, the Project 2 manager), B7 he-IL RTL placement + Hebrew strings, B8 regression (ghost chip, Quick Entry, the x, trainee `+` / x, row reorder by Alt+Arrow AND by a real pointer drag of the grips), B9 read-only digests + no dialog / page error + row counts, B10 the keyboard focus after real presses and a real refresh (EVT-04-FX, R121 / R124): a press on a cell or on the Quick Entry input keeps that control, a second chip pressed while the first is open takes the focus, a real in-place grid refresh puts it on the new chip of the same cell, the served minified script carries the focus API. Focus return is STRICT, with no opt-out: after Escape, the close button, a press outside at a point that takes no focus, and a synthetic refresh the opener holds the focus after two frames and after 1 s, a temporary `tabindex="-1"` is there while it is focused and gone after Tab / a press away, the chip markup is otherwise unchanged, and the keys Enter / Space / arrows on the focused chip do nothing; the he-IL page is checked the same way (B7). RED on a build before EVT-04 (`run_isolated.ps1 -Build 5816d0f`), GREEN with it. RED for the focus checks on a build before EVT-04-FX (`-Build 2be7e88`). Findings that are NOT failures are recorded in the evidence (`findings`: `NAME-COLLAPSED`); the deferred limits (chips are not keyboard tab stops; touch is captured by the bottom sheet; alt-tab / window focus is not simulated) are listed under `limits`. The number of presses repeated because they met an in-place grid refresh is written to the run notes (a case that needs more than one repeat fails), and each popover-placement check records whether it ran or was skipped as clamped (`placementCheck` observations). Writes `QA-evt04-` fixtures (chores, a duty, shifts incl. one made by the refresh check, a chore type, a tab row, row-order / mode-preference rows) and removes them again; the switch is put back. Shared helpers: `evt_details_kit.py` | no |
| `evt-02`, `ac-9`, `badges`, `details` | `test_evt_02_context_badges` - context badges say WHICH assignment they are (D27, R-SYNC-2/3/8). With `FF_CALENDAR_ANNOTATIONS` ON a Shifts By Person chore badge reads `{type} · {title}` (times after the title, an untyped chore reads its title, markup is text, a 200-character title ellipsizes without widening its column), its tooltip is the full name, it stays a non-removable Id 0 badge, and a click opens the EVT-04 details of that person and day (a cell with two chores lists both; the duty badge opens the duty details); the Chores page keeps its commitment / HOME / duty chips (name, times, tooltip, no x) and they open the shift / duty details; another molecule's chore is not identifiable and no chore note is in the grid or in `GetShiftsData`. With it OFF today's badge (the type name alone, no tooltip, no `data-details-*`, the other molecule's chore shows by type name as before). Cases: A1 badges, A2 clicks + writes still work (x, trainee, Quick Entry), A3 Chores page + he-IL RTL (Escape and outside-press focus return; the head clip of a narrow English badge is measured and recorded as the finding `RTL-BADGE-HEAD-CLIP`) + light / dark contrast >= 4.5:1, A4 switch off (before and after ON), A5 personas (`emp_tz_alhut`, `moladmin_ella`, the Project 2 manager), A6 read-only digests. RED on a build before EVT-02 (`run_isolated.ps1 -Build a9865aa`), GREEN with it. Writes `QA-evt02-` fixtures (chores, a duty created through `QuickAddOnDuty`, shifts, a HOME row, three chore types) and removes them again. Shares `evt_details_kit.py` with EVT-04 | no |
| `leg-03`, `legacy-notes`, `person-notes`, `details`, `annotations`, `axe` | `test_leg03_legacy_person_notes` - LEG-03 phase B: with `FF_CALENDAR_ANNOTATIONS` ON a click on the BODY of a legacy person text entry (type B, QuickEntry) - the grey chip of Shifts By Person and Chores, the note badge of Shifts By Shift (also under a tab), On-Call (one area and "all areas"), Overview (also `UsersFilter=inactive`) and Team - opens the read-only details popover titled "Legacy note" / "הערה ישנה" from `GET /Api/Calendar/Annotations/LegacyNote?type=B&id=&scope=` (the grid's `data-legacy-note-scope` or the badge's own `data-legacy-scope`), with the existing manage actions: the chip's own x and the popover's two-step Delete are offered exactly when the real `DeleteTextEntry` allows it. Cases (each a recorded section list, so a RED build lists everything missing): `A` switch OFF (no `data-legacy-*`, nothing opens, no details script on Overview / Team, `LegacyNote` 404 for everything, nine page variants hashed into `offBaseline`; `--arg compare=<the other build's evidence json>` requires the OFF hashes to be identical and refuses a file of the same build; the box of the chip / badge measured in en LTR / he RTL x light / dark); `B` per view: request, 200 + `no-store`, subject, text (hostile markup shown as text), author, time, title, no other panel opens, the chip's x deletes without opening the popover; `C` Escape / close button / outside press / grid refresh (synthetic and real in-place) for a chip and a badge of every view, focus read from `document.activeElement`; `D` delete parity per persona (Employee, Lead, BRDirector, Assigner template, a switched GroupUser and Mil member, a Director of another desk on Team): the verdict of the real handler is probed on a twin note and compared with chip x + `data-removable`, popover Delete and `canDelete`; an offered action is performed (never 403), a refused one is refused when sent directly; `E` delete from a badge on every badge view (confirmation text, Cancel, success toast, note gone, focus on the cell / grid root), a failed delete (404 after another session deleted the note; focus stays on the opener, then the body after a blank press and a refresh pushed by another session), a double click on the confirming Delete over other chips (one POST, nothing underneath opens or arms), Enter held on the confirm (one POST); `F` non-live holders: On-Call and By Shift with an active Draft (a staged-only holder's badge is plain, By Person opens the same note), a note read through a deactivated tab scope (200, read-only, no write); `G` probes through the browser session: every malformed request 400 (`onduty:all` included), another molecule / desk / Project the same 404 as an unknown id and never 403, an edited `data-legacy-scope` / grid scope, a viewer of one area (the desk-6 molecule is moved into a QA Area for the probe and restored), anonymous 401; `H` legacy look (the computed BOX of the chip / badge identical OFF vs ON in light, dark, RTL - the colours and the name's dashed underline are the intended change; UI-02-FX2 AF-4: no border on any side of the chip, ON and OFF, with the pre-fix style injected as a negative control; contrast >= 4.5; axe serious / critical on the popover and a cell, en and he, 1440 and 412 px; touch emulation: a read-only cell's sheet opens without an x, and its UI-05 `Details` entry opens the legacy popover with one `LegacyNote` request); `I` the served minified `/js/calendar-assignment-details.js` holds the new string literals. Notes are created through `QuickAddTextEntry`, assignments / duties / drafts through the app's own handlers; raw `db.fixture_write` only for the note on a deactivated person, the deactivated tab, the QA Project / Area / Molecule and the labelled deletes of the cleanup. The run puts the switch and `moladmin_oren`'s `PreferredLanguage` back; a before / after digest of the tables it can write must show no difference. Run `--arg cases=A,B` for development only (a run that names cases is tagged `partial` and fails: not a verdict). RED on the build before LEG-03 (`9b434c5`); with LEG-03 every case but `H` was green and `H` failed on finding F1 (the chip's revived 3 px border) until UI-02-FX2 AF-4; GREEN on `72253eb` (fix round 1: the shown time is compared with the DB `CreatedAt`, the By Shift / On-Call badge delete runs as the desk's Lead, the On-Call draft's live holder is asserted, press retries are reported) | no |
| `c30`, `login`, `cold-start`, `security` | `test_c30_login_cold_start` - C30 browser proof (`--arg role=control|fixed`). Cold-starts the application on the lane's port (the test starts the already published apphost itself, as `run_isolated.ps1` step 4 does, because the script republishes on every start), applies CPU load (a pool of python busy-loop processes it starts and stops by PID; `load_from=launch|seeded|ready`, `pin_cores=N` squeezes the application and the pool onto the last N logical CPUs for the first request) and makes the FIRST request of the process the login of the valid seeded address through the real form. Control (`-Build fd975eb`, before C30): reproduces "Invalid email format." or ends INCONCLUSIVE (exit 4). Fixed (`-Build 0e5a583`): every first login succeeds, exactly one `Input validators warmed: 4 of 4` line before the startup banner, no timeout / warm-up-failure line, a timeout line (if any) holds no address. Both: a malformed address is still refused with the normal message and a syntactically valid unknown address gets the wrong-credentials answer; time-to-first-200 recorded. Evidence has counts and EventId patterns only (never a raw log line). Needs `SM_TEST_PWD`. Opt-in | no |
| `evt-02-fx`, `layout`, `chip`, `rtl`, `css` | `test_evt02fx_chip_layout` - EVT-02-FX browser proof (`FF_CALENDAR_ANNOTATIONS` ON; `--arg role=A|B`, default from git ancestry of the running build: B holds `5aa2714`). Pixel widths of a chip's name / note / spill (a control outside the content box) of real chips at the real column width and with the column forced to the rr1 review's content widths (week 94 / 66, month 44 / 42, touch 86 / 58), real mouse hover on a fine pointer, the real context indicator and trainee badge; each state is compared with "today" on the SAME DOM (name `flexBasis 0%`, note `flexShrink 1` / `maxInlineSize 100%` set inline), with a CSS Flexbox 9.7 model of the fix (`--selftest` reproduces the 24 rr1 table rows) and with the rr1 numbers where the page's ch and the note's natural width match theirs or the state's outcome does not depend on them; an in-page sweep (control sets x note lengths x widths 30-138 px) of fix vs today; served minified CSS literals; HOME / commitment chips equal with the fix's rules on / off on the same DOM; `unicode-bidi: plaintext` heads / tails on the LTR and RTL page; switch OFF = today. Contexts: 1440 px fine EN, 1440 px fine HE-IL, 412 px touch EN / HE-IL (`has_touch` + `is_mobile`), light and dark. Chromium; `--arg firefox=1` tries an installed Firefox binary. RED on a build before EVT-02-FX (`-Build 0da4d64`), GREEN on `0e5a583`. Writes `QA-evt02fx-` fixtures (assignments through `AssignEmployee`, notes / trainee / HOME row raw, two slot Cell Notes through the Note endpoint) and removes them again (digests compared before / after) | no |
| `b2`, `ov-01`, `ov-02`, `tm-01`, `leg-02`, `overview`, `team` | `test_b2_overview_team` - B2, the combined phase-B browser round for Overview and Team (module `b2_kit.py`; build 85674a4 with everything merged). Opt-in; `--arg cases=OV01a,TM01a` runs a subset (a development run: always ends RED with a `PARTIAL RUN` line). The legacy C notes (SaveNote) are seeded with the switch OFF, the OV-02 baseline runs, then the switch is flipped ON for the rest and put back. OV-01: `OV01a` writer double-click -> Free Text -> save -> visible after reload, `OV01b` header text, `OV01c` chip details on Overview carry no note row (Shifts control does), `OV01d` a NEW legacy C is refused (400 LEGACY_WRITE_DISABLED). LEG-02: `LEG02a/b/c/d` details (Created by, Last updated), Edit saves BY ID (SaveLegacyNote), Team viewer read-only (`surface=team`), the clipboard chip / badge on Shifts. TM-01: `TM01a` Team shows the desk's Overview text read-only with the label, `TM01b` hidden person (SEC-1) answers like an unknown id, `TM01c` a desk the viewer cannot open shows nothing, `TM01d` Notes Back returns to the same desk / week, `TM01e` tab focus on a Team page. OV-02: `OV02a` peer save while the Free Text editor holds text, `OV02b` non-empty / `OV02c` empty Quick Entry input, `OV02d` keyboard (arrows, Enter per mode, Shift+Enter / Space / `+` sheet, time-off save, note-only writer), `OV02e` fetch failure, `OV02f` next7 edge arrow (M1), `OV02g` / `OV02h` / `OV02j` / `OV02i` toolbar staleness, second tab on another desk, 0 -> N rows, held Enter (M2 / M3 / M5 / M6, observed), `OV02off` switch OFF baseline. Should: `S1` he-IL arrows, `S2` print, `S3` 412 px touch. The peer is a real second session (`kabar_tzafona`) editing a seeded legacy note by id = a real `NoteChanged` event. Clean-up: rows above the start id floors (children first) and the digest of the touched tables must be unchanged | no |
| `b3`, `od-01`, `od-02`, `ui-05`, `leg-04`, `ui-06`, `on-call`, `touch`, `annotations` | `test_b3_oncall_touch` - phase-B round B3: the browser proof of OD-01, OD-02, UI-05, LEG-04, UI-06 (Chores and On-Call) and the re-run of the CH-B case R93off, in ONE run (`FF_CALENDAR_ANNOTATIONS`; cases `OD01`, `C17on`, `OD02a`, `OD02b`, `IME01`, `UI05a`-`UI05c`, `LEG04`, `UI06C`, `UI06O`, `HE01`, `LEG04lim`, then switch OFF: `C17off`, `OD02c`, `UI05d`, `R93off`; `--arg cases=OD01,UI05a` runs a subset = a development run, always RED with a `PARTIAL RUN` line). On-Call: Free Text on a duty slot / in a date header and a Cell Note on a duty slot are saved, stored under `onduty:{area}` and shown to a second person; C17 on On-Call with a 57-row QA fixture of custom duty types (`OnDutyTypeConfigs`, removed again) so the page has a lazy window; OD-02: a peer's duty (`QuickAddOnDuty` by `areaadmin`, real `OnCallChanged` frame captured with `page.on('websocket')`) does not disturb a dirty Free Text editor, a non-empty Quick Entry input or a running Hebrew IME composition (`Input.imeSetComposition`) - no reload, no `GetOnCallData`, no grid fetch, navigation type unchanged, ONE in-place replay after the input closes - and with the switch OFF no `OnCallChanged` frame is sent and the legacy refresh is `GetOnCallData` + reload; UI-05 at 412x915 touch (tap on a free point of the cell opens the sheet with the right 44 px entries, each entry leads to the right place), keyboard (Tab to the chip, Enter opens the details, Escape returns) and axe on the touch grid / sheet / editor against the switch-OFF grid (pre-existing / C29-class target size / new; only NEW serious or critical fails); LEG-04: preview, confirmation, ONE mail to the holder through the mail sink (no note text), one in-app notification, the repeat says already notified and sends nothing, the 21st send of the hour is refused with the limit message (needs a fresh lane: the limit is per process and per hour); UI-06: the drafter stages a text (ONE `POST Draft/FreeText`), the colleague does not see it, the commit publishes it (Chores and On-Call); he-IL / RTL. **Needs the mail sink** (`run_isolated.ps1 -Lane N -Build <sha> -Mail`) and a FRESH lane for a counted run. Fixtures (peer duties, annotations, drafts, duty types, notifications, audit rows) are removed and the digest of the touched tables must equal its start value | no |
| `rc1`, `ui-03`, `ov-02`, `sh-02`, `bottom-sheet`, `annotations`, `shifts`, `overview` | `test_rc1_recheck` - RC1, the short browser re-check of the four fixes of fix wave UI-A (FX-UI-A): it subclasses the B1 round (`test_b1_shifts.Run`) and adds what the existing cases `UI03g`, `OV02f`, `SH02` do not cover, in ONE run with the switch ON (`FF_CALENDAR_ANNOTATIONS`; cases `RC1a`-`RC1d`; `--arg cases=RC1c` runs a subset = a development run, always RED with a `PARTIAL RUN` line; `--arg variants=412-en,375-he` narrows `RC1a`). `RC1a` the full-screen Free Text editor on a phone: 412x915 and 375x812, LTR en and RTL he-IL, each with and without a SIMULATED on-screen keyboard (an own `height` property on `visualViewport` + its `resize` event - it tests the editor's response to a shrinking visual viewport, it is not a real IME), each ending in a touch on Cancel (nothing written) and on Save (stored): the box equals the visual viewport, Save / Cancel lie inside it, and a finger at the place where a button is DRAWN (layout centre minus the visual viewport's offset - after typing the browser may pan it sideways and Playwright's `Locator.tap` then misses) clicks that button. `RC1b` Overview `ViewMode=next7`: no `data-cal-nav` in the served HTML or the DOM, ArrowRight on the last day / ArrowLeft on the first day neither reload nor move the focus; control `ViewMode=week`: both links carry it and ArrowRight on the last day crosses into the next week (focus on its first day). `RC1c` the bottom sheet (the `.bottom-sheet` that holds `#bottom-sheet-title`; the Tools sheet is another one) closed and re-opened 0 / 50 / 100 / 250 ms later by a scripted `close()` + `open(extractCellData(cell))` on a 412 px touch page: still shown, open, page-locked and untranslated 0.7 s later (the old stale hide was due after 0.3 s), a touch on its close button hides it after one animation; `open()` + immediate `close()` ends closed. `RC1d` the editor opened from the other view's chip names the shift (By Person -> slot) / the person (By Shift -> person-day) in its header and accessible name, en and he-IL; the grid cell's own editor still names its row. RED on `928f408` (before the wave), GREEN on `2a89e08`. Personas: `moladmin_oren`, `mgr_alhut_tz` (he-IL screens). Writes QA- fixtures and removes them again (digest of the touched tables must be unchanged) |
| `qa02`, `gaps`, `lane1`, `annotations`, `shifts`, `draft`, `touch` | `test_qa02_gaps_l1` - QA-02 part B lane 1, the 17 gap cases of `qa02_matrix_manifest.md` that no earlier spec proves (on top of `b1_kit.py` / `ch_kit.py` / `ui04_kit.py` / `ui02_kit.py`; Oren / Alhut calendar plus the row-less System / BR calendar). Opt-in; `--arg cases=L1-01,L1-05` runs a subset (always ends RED with a `NOT IMPLEMENTED` / `PARTIAL RUN` line when a case is left out). The switch is forced ON and put back at the end; one calendar day per case. Cases: `L1-01` slot text + Cell Notes on an empty slot write no instance / assignment, assign through the `+` sheet and remove through the chip x keep text and notes, By Person chip indicator; `L1-02` the row-less calendar, en and he (header Free Text, header Cell Note, scope keys, "no shifts" stays); `L1-03` a colleague's name / "vacation" in Free Text mode writes FreeText rows only; `L1-04` key matrix (editor keys in he-IL, Quick Entry keys, F2 / Shift+F2 / pencil, arrows + Enter, focus never on BODY after a close; the viewer persona here is `moladmin_oren` in he-IL); `L1-05` forced failures (click outside / period Next / mode change save first, a 500 keeps the draft + retry, one Retry = one row, aborted request, a HELD save makes navigation wait); `L1-06` the `+` of another cell behind a dirty editor; `L1-07` 12 lines, past / today / future, 1001 characters, the employee on a past slot; `L1-08` Draft Mode (private stage, Discard, one frame per anchor, clash dialog, concurrent commit vs an open editor); `L1-09` the drafter loses the AssignShifts grant / the tab (changed through DB fixture writes and restored) before the commit; `L1-10` second tab notice, logout clears drafts, the next user is never offered them; `L1-11` tabs at two levels, read-only cross-level lines, deactivated tab, tab deleted in the admin page; `L1-12` a workforce molecule without job types (the second-tenant fixture): hint, no write controls, no `:tech` key; `L1-13` Quick Entry "Add day note" for a non-assigner and for the assigner; `L1-14` touch 412 en / he and a mouse on a touch-capable 1280 px browser; `L1-15` own echo / queued saves / second tab; `L1-16` the pre-annotation JS (`e02fd55`, read with `git show`) served against the switched-on server; `L1-17` Shifts regression pack (Quick Entry assign, capacity prompt, override modal, tabs / lists / filter after an in-place refresh). Fixtures: annotation rows, assignments / instances, draft sessions, grants and tab flags changed by L1-09 / L1-11, the second tenant (left in the lane DB); removed or restored by id floor / label, and the digest of the touched tables (+ `Grants`) must be unchanged | no |
| `full` | all of the above | no |

### `run_isolated.ps1` modes

| Option | Meaning |
|---|---|
| `-Lane 1\|2` | Which instance (default 1 = everything on this page; 2 = the second lane, see [Two lanes](#two-lanes-hx-04)). `SM_LANE` does the same when `-Lane` is not given - set it in the SAME command line, never "once per shell" (an agent's tool calls do not keep environment variables; a command without a lane acts on lane 1); the two must agree; anything else is refused (exit 64). Ports are never free-form: `-MailPort` is accepted only when it equals the lane's mail port. |
| *(none)* | Build the current checkout (uncommitted changes included, recorded as `buildDirty`) -> `%TEMP%\sm-notes-pub`. |
| `-Build <sha>` | Check the commit out with `git worktree add --detach %TEMP%\sm-notes-wt\<sha>` (your working tree is never touched) and publish to `%TEMP%\sm-notes-pub-<sha>`. |
| `-KeepDb` | Restart on the existing copy (no new copy). The HMAC secret is reused so API keys created earlier still work. |
| `-CopyOnly` | Make the fresh copy and stop; nothing is started. For fixtures that must write to a **stopped** copy (`fixtures/make_dense_data.py`). |
| `-SourceDb <path>` | Copy something other than the frozen snapshot (recorded as `sourceIsFrozenSnapshot=false`). |
| `-Environment Development\|Production` | Development (default) runs the dev seeders. Production = release state: no dev seeders (personas come from the snapshot), plain HTTP (`EnableHttpsRedirection=false`). |
| `-Mail` | Start `mail_sink.py` on `127.0.0.1:5299` and point `Email__Enabled/ApiUrl/ApiKey/FromAddress` at it. Without `-Mail`, `Email__Enabled=false`. |
| `-StartupTimeoutSec <n>` | How long to wait for `/Auth/Login` (**default 420**, controller ruling R13). Measured on this machine: 74-120 s idle, 228.7 s and 271.6 s while a parallel job ran the full xUnit suite, 419.9 s on a generated dense copy before the generator was fixed. The elapsed time is always recorded (`startupSeconds` in the env file); a timeout names this parameter and the elapsed time (exit 6, process tree - and the optional mail sink - stopped and verified). |

Every mode passes a per-run `ApiKeyHmacSecret` (Production refuses to start without one). **Where tests find it:** the secret is
the field `hmacSecret` of `%TEMP%\sm-notes-env.json`, exposed as `Config.hmac_secret` by `common.load_config()` (the plan calls it
`SM_HMAC_SECRET`; it is deliberately **not** an environment variable). API keys written by a generator must be hashed with it
exactly like `ApiAuthenticationMiddleware.HashApiKey` (base64 of HMAC-SHA256) - see `output_probes.hash_api_key`. It is redacted from all
evidence and must never be committed. The apphost is started detached from your terminal's pipes, so a caller waiting for
end-of-output (`| tee`, an agent tool) returns as soon as the instance is ready.

Safety rules baked in (CLAUDE.md section 3): the script stops only the process **LISTENING on exactly `127.0.0.1:5199`**, by PID,
and only after verifying its executable is `ShiftManager.exe` under `%TEMP%\sm-notes-pub*`. Anything else on that port is reported
(PID + path) and **never killed** (exit 2); a listener on another address is reported too (exit 3). Nothing is published into a
running instance's folder. A locked file / file in use stops the run with `BLOCKED` (exit 5) - there is no retry. When start-up
fails (exit 6), or the process that answers is not the one the script started, the started process tree is stopped **and verified
gone** (`Stop-StartedTree` waits for every PID to exit; if one does not, the script ends with `BLOCKED`, exit 5). The
timeout message of the readiness wait names the last HTTP status / exception seen.

**`-Mail` caveat:** the mail sink is accepted only if the process listening on its port is a child of the `cmd.exe` the script
started *and* runs the interpreter `Get-Command python` resolved. With a launcher shim (the Microsoft Store `python.exe` alias, some
venv launchers) the listener is a different executable and the script aborts with `runs '<path>', expected '<path>'`
(and stops what it started). Use a real `python.exe` first on `PATH`.

`stop_isolated.ps1 -RemoveWorktrees` also removes the `-Build` checkouts under `%TEMP%\sm-notes-wt`.

### Files written outside the repository

| Path | Content |
|---|---|
| `%TEMP%\sm-notes-env.json` | `SM_BASE`, `SM_DB`, `SM_EVID`, `pid`, `running`, `buildSha`, `environment`, `connectionString`, `hmacSecret`, source hash, mail sink, timings. Written by `run_isolated.ps1`, read by `common.py`. |
| `%TEMP%\sm-notes-db\app.db` | The isolated database (the only place a test may write). `dense_manifest.json` next to it is written by the generator. |
| `%TEMP%\sm-notes-src\app_<date>.db` | The frozen snapshot. |
| `%TEMP%\sm-notes-evid\<run id>\` | Evidence of one run: `summary.json`, per-test JSON, screenshots, `fixture_writes.jsonl`. |
| `%TEMP%\sm-notes-logs\` | `instance.out.log` / `instance.err.log`, publish logs, mail sink logs. |

Lane 2 writes the same names with the suffix `-l2` (`sm-notes-env-l2.json`, `sm-notes-db-l2\`, ...): see [Two lanes](#two-lanes-hx-04). The dense performance
data files live in `%TEMP%\sm-notes-dense\` (lane 2: `sm-notes-dense-l2\`), see "Performance baseline".

## Two lanes (HX-04)

Two agents can each have a browser lane **at the same time**. A *lane* is a complete, separate copy of everything the harness creates; the
two lanes share nothing but the frozen source snapshot, which both only read.

| | **Lane 1** (default - no lane given) | **Lane 2** |
|---|---|---|
| App | `127.0.0.1:5199` | `127.0.0.1:5198` |
| Mail sink (`-Mail`) | `127.0.0.1:5299` | `127.0.0.1:5298` |
| DB copy | `%TEMP%\sm-notes-db\app.db` | `%TEMP%\sm-notes-db-l2\app.db` |
| Env file (read by `common.py`) | `%TEMP%\sm-notes-env.json` | `%TEMP%\sm-notes-env-l2.json` (also records `"lane": 2`) |
| Logs | `%TEMP%\sm-notes-logs` | `%TEMP%\sm-notes-logs-l2` |
| Evidence root | `%TEMP%\sm-notes-evid` | `%TEMP%\sm-notes-evid-l2` |
| `-Build <sha>` checkout | `%TEMP%\sm-notes-wt\<sha>` | `%TEMP%\sm-notes-wt-l2\<sha>` |
| Publish folder | `%TEMP%\sm-notes-pub` / `sm-notes-pub-<sha>` | `%TEMP%\sm-notes-pub-l2` / `sm-notes-pub-<sha>-l2` |
| Dense performance data files (`dense_M0.db`, `dense_M1.db`; see "Performance baseline") | `%TEMP%\sm-notes-dense` | `%TEMP%\sm-notes-dense-l2` |
| **Shared, read-only** | `%TEMP%\sm-notes-src` (the frozen snapshot; each lane copies it with the SQLite online-backup API, `mode=ro`) | same |

The dense data files are the only other folder a lane writes (`db.py backup <app.db> <file>`) and starts from (`run_isolated.ps1 -SourceDb <file>`,
`perf_paired.py --m1 / --m0`). **Each lane has its own folder, and a lane starts only from its own** (decision: the other lane may regenerate or delete its
files at any time, and a shared folder would make two agents overwrite each other's `dense_M0.db`): `run_isolated.ps1` refuses a `-SourceDb` inside the other
lane's dense folder and `perf_paired.py` refuses such a `--m1` / `--m0`. A file outside both folders is fine.

Lane 1 is exactly what the harness was before HX-04: no lane given = lane 1, same ports, same folders, same env file bytes (it does not gain a
`lane` key), same messages. Only lanes 1 and 2 exist; every name above derives from the lane number - a port or folder is never given free-form
(`-MailPort` is only accepted when it equals the lane's own, and `SM_ENV_FILE`, which has always been there, is still validated against the lane).

### Start, test, stop

```powershell
# lane 2: write the lane on EVERY command (a PowerShell / Bash tool call of an agent does not keep environment variables from the call before)
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1 -Lane 2 -Build <sha>
python tests\e2e\notes-excel\run_e2e.py --lane 2 --only "smoke*"
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\stop_isolated.ps1 -Lane 2 -RemoveWorktrees
# a Python entry point without a --lane option (set_switch.py, capture_baselines.py, perf_paired.py, fixtures\*.py ...): SM_LANE in the SAME command line
$env:SM_LANE = '2'; python tests\e2e\notes-excel\set_switch.py on --no-probe
```

* **A command without a lane acts on lane 1.** That default is what keeps lane 1 exactly as it was, and it is the one dangerous mistake of a lane-2 agent:
  `stop_isolated.ps1` without `-Lane 2` stops the OTHER agent's instance; `run_isolated.ps1` without `-Lane 2` stops it, deletes and republishes lane 1's
  publish folder and replaces lane 1's DB copy; `run_e2e.py` without `--lane 2` tests lane 1.
* **Never rely on `SM_LANE` "once per shell".** The Bash / PowerShell tool calls of an agent do not keep environment variables from one call to the next, so a
  lane set earlier is gone when the next command runs and that command silently acts on lane 1. Pass `-Lane 2` (the PowerShell scripts) or `--lane 2`
  (`run_e2e.py`) on **every** command, or set `SM_LANE` in the same command line (`$env:SM_LANE = '2'; python ...` in PowerShell, `SM_LANE=2 python ...` in
  Bash). The Python entry points other than `run_e2e.py` (`set_switch.py`, `capture_baselines.py`, `perf_paired.py`, `fixtures\*.py`, ...) have no `--lane`
  option and take the lane from `SM_LANE` only, so for them the same command line is the only way. `-Lane` / `--lane` and `SM_LANE` must agree; `run_e2e.py`
  and `perf_paired.py` pass their lane on to the processes they start.
* The first `-Build` of a lane takes a full publish (about 150 MB under `%TEMP%`, a checkout of the repository under `sm-notes-wt-l2`):
  delete them when you are done (`stop_isolated.ps1 -Lane 2 -RemoveWorktrees` removes the checkouts of THAT lane only; remove the publish folder
  and the lane's DB / log / evidence folders yourself, by exact name - see Rules, 5).

### Why every lane publishes its own copy of a build

`run_isolated.ps1` deletes and rebuilds its publish folder on every start (a running instance's folder is never published into, because the
previous instance is stopped first), and the app WRITES into its own publish folder (the owner archives land in `<publish folder>\Archives`;
`output_probes.py` reads them there). A publish folder shared by two running instances would therefore be rebuilt under the other lane, and
two apps would share archives. The safest choice is **no sharing**: lane 2 builds from its own checkout (`dotnet publish` also writes `obj\` /
`bin\` into the checkout it runs in, so two lanes cannot share a checkout either) into `sm-notes-pub[-<sha>]-l2`. A lane can only ever delete
a publish folder that carries its own suffix (`run_isolated.ps1` proves it before it removes anything); the price is one extra publish per lane.

### Guards (per lane)

* **`stop_isolated.ps1`** considers only the listener on its OWN lane's `127.0.0.1` port, by PID, and only when the executable is
  `ShiftManager.exe` in that lane's publish folder: lane 1 = `sm-notes-pub*` but never a `...-l2` folder, lane 2 = `sm-notes-pub[-<7 hex>]-l2`
  exactly. The other lane's instance, the owner's app on `:5000` and anything else are reported (PID + path) and never killed; the mail sink is
  stopped only when it is the PID in this lane's env file, runs `mail_sink.py` and was started with this lane's `--port`. `-RemoveWorktrees`
  removes only the checkouts under this lane's `sm-notes-wt[-l2]`.
* **`run_isolated.ps1`** takes its start-up stop from the same script with the same lane, refuses `-SourceDb` = either lane's instance DB, and
  proves that the publish folder it is about to delete is a publish folder of its lane.
* **Python (`common.py`)** fixes the lane at import (`SM_LANE`, default 1) and `load_config()` aborts unless the env file belongs to that lane:
  its `lane` key (absent = 1), `SM_BASE` = the lane's URL, `SM_DB` inside the lane's DB folder and equal to the connection string the instance
  started with, `SM_EVID` inside the lane's evidence root, `publishDir` a publish folder of the lane, the mail sink on the lane's port; an `SM_BASE`
  / `SM_DB` / `SM_EVID` environment variable may only confirm them. `verify_instance()` additionally needs the PID in the lane's env file to be
  the listener on the lane's port. A lane-2 test therefore cannot reach lane 1's instance, database or evidence folder - and the reverse - even
  with a hand-edited or swapped env file (`SM_ENV_FILE`). `db.fixture_write` / `fixture_insert_many` accept only files inside the lane's DB folder.
* **`test_bv08_perf`** refuses to run (before any request) while the other lane's instance listens on its port, on any address, and
  `--arg perf_record=default` (or a path to the committed `baseline/perf_e02fd55.json`) is refused on any lane but 1, up front: the committed baseline
  has one canonical writer (a session baseline in a file under `%TEMP%` stays possible on lane 2).
* **`perf_paired.py`** refuses to start while the other lane's instance listens, and again before every instance it starts; every child it starts gets the
  lane explicitly (`run_isolated.ps1 -Lane N`, `stop_isolated.ps1 -Lane N`, `SM_LANE=N`), and a failed start of a counted instance prints the exit code only.
* **`capture_baselines.py`** writes the committed baseline files from lane 1 only (a lane-2 capture needs `--out`); `baselines.py` normalizes a
  lane-2 publish folder (`sm-notes-pub[-<sha>]-l2`) to the same `sm-notes-pub-<build>` placeholder as lane 1's.

### Browser state

Cookies belong to a *host*, not to a port: two instances on `127.0.0.1` would share (and overwrite) the auth cookie in ONE browser profile.
The harness never shares a profile: each `run_e2e.py` process launches its own Chromium and every context comes from `ui.new_context()` =
`browser.new_context()` (a fresh, in-memory cookie jar; no `storage_state`, cookie file or user-data folder is written anywhere), so two
concurrent runs - one per lane - cannot see each other's cookies. The one on-disk profile, P0-04's `--arg warm_profile=<dir>` (HTTP cache +
cookies), is keyed by lane: its marker file records the lane (lane 1 keeps the bare build sha as ever) and `--arg warm=check` refuses a profile
primed on the other lane. **Do not drive both lanes from one hand-opened browser** (your own Chrome, a Playwright MCP session): use one profile
per lane, or the second login replaces the first.

### Rules

1. **One agent per lane.** Never start, stop or test on a lane you were not given; never delete the other lane's folders.
2. **Performance only with the other lane idle** (no instance, and no build or test run next to it): `test_bv08_perf` checks the listener, the
   rest is on you.
3. **A timing-sensitive result obtained while both lanes ran is re-run alone before it counts** (perf numbers, TTFB, anything with a
   threshold on milliseconds, a flaky wait that passed only on the second try). Say in the report which lane was busy.
4. Committed baselines (`capture_baselines.py` without `--out`, `test_bv08_perf --arg perf_record=default`) are written from lane 1 only, on a fresh copy of the golden build, as before.
5. Clean up what your lane created (publish folder, `-Build` checkout, DB copy, logs, evidence you do not need, dense data files): disk is tight.
   **Never clean up with a `sm-notes-*` wildcard** (nor `sm-notes-pub*`, `sm-notes-db*`, `sm-notes-evid*`, `sm-notes-dense*`): lane 1's names are
   PREFIXES of lane 2's, so a wildcard run from lane 1 deletes lane 2's folders (and `sm-notes-src`, the snapshot both lanes share). Lane 1 removes
   exact names it created (`sm-notes-pub-<sha>`, `sm-notes-db`, ...); lane 2 touches only names that carry `-l2` (`sm-notes-pub-<sha>-l2`,
   `sm-notes-db-l2`, `sm-notes-env-l2.json`, ...), which no lane-1 name does. List what a pattern would match before deleting anything.

`python tests\e2e\notes-excel\lane.py --selftest` is the offline proof (no instance, no browser; runs a few PowerShell and Python
sub-processes): the lane table, "no lane = today's constants", the PowerShell mirror giving the same decisions as Python (including which
`ShiftManager.exe` each lane's stop script may stop), cross-lane refusals of base URL / DB / evidence / publish folder / mail port / env file,
the perf, perf-record and baseline guards, the dense-data folder rule, the warm-profile marker and the `--lane` option.

## Modules

| File | Purpose |
|---|---|
| `lane.py`, `lane.ps1` | HX-04: the lane table (ports, folder names, env file) - `lane.py` for Python (`common.py` applies it at import from `SM_LANE`), `lane.ps1` for `run_isolated.ps1` / `stop_isolated.ps1`. `python tests\e2e\notes-excel\lane.py --selftest` is the offline proof (see [Two lanes](#two-lanes-hx-04)). |
| `common.py` | Reads the lane's env file (`sm-notes-env.json`; lane 2: `sm-notes-env-l2.json`); **aborts if `SM_DB` differs from the connection string the instance was started with**, is outside `%TEMP%\sm-notes-db`, or the base URL is not `http://127.0.0.1:5199`; redaction (tokens, passwords, API keys, Python-repr `{'password': '...'}` fragments, the known secrets, `register_secret()` for run-time keys); evidence folder; personas (emails only); `Window` = the run's relative dates. |
| `db.py` | Read helpers (`q`, `scalar`, `count`, ... always `mode=ro`); `clean_window()` / `first_clean_week()` (the first future weeks without calendar data); `table_digests` / `diff_digests` (DB diff); `fixture_write(sql, params, label="QA-...")` and `fixture_insert_many` - the only write paths, refuse any file outside `%TEMP%\sm-notes-db`, require the `QA-` label and audit every write; `backup_db`. |
| `ui.py` | `login`, personas, `goto`, `reveal_row` (lazy rows), `search_select` (SearchableSelect driver), Quick Entry helpers, `confirm_remove` (two-click chip removal), `served_literal`, `poll_until`, `observe` (bounded wait for something that may NOT happen), `wait_realtime`, `doc_origin` / `wait_new_document` (page reload detection), `NetLog`, `ReloadWatch`, `GridRefreshHold` (keeps the in-place grid refresh pending while a probe reads the grid before it), `api_post`, axe helpers. |
| `ch_kit.py` | CH-B kit (not a test): `ChBase` (on `ui04_kit.Base`; `open_chores`, `peer` = a real `ChoreChanged` event through a committed Chores draft, `select_mode`, `close_all`, fixture clean-up), `Net` (request / navigation recorder), `PageFetchRoute` (pass / hold / 500 / abort the in-place grid fetch), in-page probes |
| `probe_kit.py` | Shared probe building blocks (R76): `Section` (a failed wait or assertion is recorded and the run continues; `ConfigError` aborts), `check`, `has_hebrew`, and the culture helpers `set_culture` (the cookie, set after the login), `preferred_language` and `restore_preferred_language` (one request in the stored culture; close the user's pages in other cultures first). New probes import these; the older P0 probes still carry local copies (a separate harness chore). |
| `run_e2e.py` | Preflight, discovery (`test_*.py` exposing `run(ctx)`), `--only/--tag/--arg/--list/--headed`, `summary.json`. Exit 0 green, 1 failure/error/nothing passed, 2 preflight failed (any login / Playwright timeout / API / DB error during the proof is reported as a preflight failure), 3 configuration problem, 4 nothing failed but a test was **inconclusive** (status `inconclusive`: the test ran to the end and could not reach a verdict; raised as `common.Inconclusive`; today only `test_bv08_perf` does). |
| `set_switch.py` | Flips a flag through Owner -> Feature Flags without a restart and measures the time until `<html data-calendar-modes>` shows it. See *Status*. |
| `mail_sink.py` | Local mail API sink (`read_mail()` to assert). |
| `ui02_kit.py` | UI-02 phase B: the shared (non-test) kit of `test_ui02_rendering` / `test_ui02_interaction` / `test_ui02_fixround` - the annotation `Dataset` (written through the app's endpoints), `Fixtures` (labelled QA tabs, assignments, id-based cleanup), the DOM probes (`GRID_JS`, `CELL_JS`, `POPOVER_JS`, `COMPARE_JS`), `Env` / `run_with_dataset` (switch, cleanup, digest equality, `PreferredLanguage` guard) the fix round's probes (`HEAD_JS`, `CTRL_JS`), `build_fx` (99 / 100 / 250 / 1234 notes cloned in the DB with the `QA-` label, a legacy chip, the crowded cell, the mixed-direction cells), `identity` (test file sha256, harness HEAD) and the axe wrapper. Has no `run(ctx)`, so the runner does not discover it. |
| `ui02_warm_cache.py` | UI-02 phase B, NOT a `test_*` file (run by hand, two phases, ONE persistent browser profile that survives the instance restart): the warm-cache check "`calendar-annotations.css` loads after a deploy without a hard refresh". `--lane N --phase prime --profile %TEMP%\sm-ui02-warm-N` on the old build (`-Build f44e733` or `e5ff956`) fills the profile's HTTP cache (the second visit must report `transferSize` 0 or the phase fails) and records the stylesheet / script URLs and `?v=` tokens; after `run_isolated.ps1 -Build <new>` the same command with `--phase check` navigates plainly and requires a different token, the new URL linked and not the old one, the `--marker` rule (default `.cal-annot-popover`; for `e5ff956` -> `0da4d64` use `:has(> .cal-annot__edit) > .cal-annot--inherited`, same value in both phases) absent before and present in the stylesheet in effect after, and the expand script defining `window.CalendarAnnotationExpand`. Both phases restore the switch to what it was and record the other lane's listeners before / after; delete the profile folder (+ its `.prime.json`) by exact name afterwards. |
| `scn.py` | `Ids` (every entity id the research scripts hard-coded, resolved by name / e-mail from the DB), `brief`, `post_override`, DOM probes. |
| `baselines.py` | Normalization, baseline file format, comparison, the always-on delta. |
| `capture_baselines.py` | Captures the baselines (`golden`, `personas`, `axe`, `outputs`, or `all`). |
| `compare_baseline.py` | Prints only the differences that `baseline/always_on_delta.json` does not list. |
| `host_alerts.py` | HX-03 / R74: drops the host's two disk-space system alerts from every page of a baseline capture (see "The host's disk-space alert"); `--selftest`. |
| `perf_paired.py` | Paired, interleaved performance experiment (P0-06c fix round 1): fresh instances of e02fd55 / head switch OFF / head switch ON (optionally a named commit and its parent) on the M1 and M0 data files, with a per-request SQL command count. Not run by `run_e2e.py`; see "Performance baseline", "Paired experiment". `--selftest` is offline. |
| `golden_scenarios*.py` | The BV-01..BV-08-equivalent scenarios behind `golden_e02fd55.json`. |
| `persona_matrix.py` | The BV-11 persona matrix behind `personas_e02fd55.json`. |
| `axe_views.py` | BV-21 axe + accessible names behind `axe_e02fd55.json`. |
| `output_probes.py` | The RT-11 outputs behind `outputs_e02fd55/`. |
| `fixtures/` | `make_second_tenant.py`, `bv11_fixtures.py`, `make_dense_data.py`, `sizes.json`, `site_counts.sql`. |
| `lib/axe.min.js` | axe-core 4.10.2 (the app CSP blocks CDNs). Inject it only in a context created with `bypass_csp=True`. |

The preflight writes one `QA-` day note through the instance's own API, finds it in `SM_DB`, and removes it again - a run
aborts (exit 2) if the harness is not reading the database the instance writes to.

## Fixtures (`fixtures/`)

All fixture scripts are idempotent, run against the isolated instance, create data through the same pages / endpoints the UI uses
(except the synthetic generator, which writes SQLite on a stopped copy) and label what they create `QA-`.

* **`bv11_fixtures.py`** - `display` (one legacy A/B/C note by the molecule admin), `onduty` (`areaadmin@test` grants `ManageOnDuty` to
  `emp.tz.text@test` through Admin -> Grants), and **`deptlead`**: no seeded user carries the `DepartmentLead` role template (the
  only desk-scoped `AssignShifts` template, `RoleTemplateSeed.cs` template 9; needed by P0-09 / RD-11), so `owner2@test` creates
  `qa.deptlead.tz@test` (desk 1 "Tzafona", job type Alhut, password `SM_TEST_PWD`) on Admin -> Users -> Add. Persona alias `deptlead_tz`.
  `python tests\e2e\notes-excel\fixtures\bv11_fixtures.py [display|onduty|deptlead|all]`.
* **`make_second_tenant.py`** - Project 2 / Area / Molecule / desk + `bv2.manager@test` through the admin UI as `owner2@test`
  (ported from `bv13a_project2_create.py`). The manager's password is `common.second_tenant_password()`, derived from the run's
  HMAC secret: nothing is written down and every script of the run computes the same value.
* **`make_dense_data.py --stage pre --profile dense|rehearsal`** - synthetic data on a **stopped** copy
  (`run_isolated.ps1 -Build e02fd55 -CopyOnly` first, then `run_isolated.ps1 -KeepDb ...` to start on it). Sizes in `sizes.json`:
  **`dense`** = 1 molecule x 3 job types, 200 person rows per job-type calendar, 2 weeks; **`rehearsal`** = totals of 1 Project, 3 areas,
  12 molecules, 60 desks, 3,000 users, 26 weeks of shifts / chores / duties, time off for 10 % of the users per week, 2,000 A + 5,000 B +
  5,000 C legacy notes, 100 API keys (20 without a request row), 50 open drafts. The numbers are TOTALS counting what the snapshot
  already holds; override them with the counts of `site_counts.sql`. `--stage post` (annotations, revisions, staged draft changes) is described under
  "Synthetic data, stage post" below. Things the app's start-up code taught the generator (all documented in `make_dense_data.py`):
  generated users use `@qa-gen.example` - **not** `@test` (start-up runs `RepairUserGrantsAsync` for every `@test` user: 7+ minutes for
  ~1,100 users); approved vacations are generated **with** their materialised HOME / HOME_AM rows (otherwise start-up back-fills them one
  at a time, ~0.4 s each); cloned job types get unique names (start-up crashes on two molecule-less job types named `BR`); a run that
  fails half-way leaves a partial copy - make a fresh one. It writes `dense_manifest.json` into the lane's DB folder (`%TEMP%\sm-notes-db\`; lane 2: `sm-notes-db-l2\`; profile, the window it
  filled, counts); `test_bv08_perf --arg perf_window=manifest` measures that window. Start the generated copy with
  `run_isolated.ps1 -KeepDb` (`-Environment Production` skips the dev seeders). Measured on this machine: dense copy (1,124 users) starts in 88 s,
  rehearsal (3,000 users, 70k assignments) in 91 s in Production.
* **`make_dense_data.py --stage post --profile dense|rehearsal`** (P0-06c) - the annotation rows, written on the **same stopped copy** after
  `--stage pre`, in the shapes `CalendarAnnotationService` / the draft staging write them (`Models/Annotations`, migration
  `AddCalendarAnnotations`; revisions with their versions, soft-deleted notes with the text kept, staged `DraftAnnotationChanges` under the partial
  unique indexes). Order: `run_isolated.ps1 -CopyOnly` -> `--stage pre` -> **one start of a build that carries the migration on that copy**
  (`run_isolated.ps1 -KeepDb`: the app migrates at start-up; the copy made for `-Build e02fd55` has no annotation tables, so the stage refuses it)
  -> `stop_isolated.ps1` -> `python db.py backup <app.db> <file>` (file **M0**: zero annotation rows) -> `--stage post` -> `python db.py backup
  <app.db> <file>` (file **M1**). It refuses unless the instance is stopped, the tables exist, `dense_manifest.json` belongs to this copy and the
  copy holds no annotation rows yet; it ends with `PRAGMA foreign_key_check` / `integrity_check` and fails the run on any finding. What it writes
  (`sizes.json` -> `post`): cells = every header, person-day, shift-slot (MORNING / AFTERNOON / NIGHT) and duty-slot cell of the data window
  of every calendar (Shifts per job type, Chores, On-Call per area, Overview per desk). A Free Text on `freeTextPctOfCells` of the cells (dense
  50 %, mean 131 characters, 12 % of them 200-440 characters so previews are cut; 3 % saved empty = `Cleared`; 25 % with edit history, 3 versions at
  most), Cell Notes on `cellNotesPctOfCells` of the cells, `cellNotesPerCell` each (dense 30 % x 3; 5 % author-deleted, 1 % moderator-deleted, 10 %
  edited), tab-level Free Texts on `tabHeaderPct` of the days for every active tab of a Shifts calendar (what the All level shows as inherited
  lines), and `stagedPerDraft` staged changes (FreeTextSet, NoteAdd, NoteEdit, NoteDelete in turn) per open Shifts draft. Text is
  `<QA label> <words>`: English and Hebrew words, Basic Multilingual Plane, no HTML-special characters, so the UTF-8 length of a preview is what the
  page must contain. `legacyMigratedPctOfCells` is read as "at least this share of the Free Text cells lies on a cell that also carries a legacy
  A / B / C text" (there is no legacy-to-annotation conversion: 05 section 12 leaves the legacy notes where they are; the realised share is in the manifest). The
  manifest gets a `post` section: row counts, site counts, the window, and per calendar and anchor kind inside the 14-day perf window
  `cells` (annotated anchors), `previewBytes` (UTF-8 bytes of the Free Text previews, `build_preview` = `AnnotationTextNormalizer.BuildPreview`) and
  `inheritedPreviewBytes` (tab-level lines). Measured here: dense, 2.8 s, 11,868 Free Texts (+15,468 revisions), 21,345 Cell Notes (+24,708
  revisions), 20 staged changes; M0 9.4 MB, M1 33.5 MB.
* **`site_counts.sql`** - the one-SELECT, no-semicolon query for the Owner Database Console (QA-03).

## Baselines at `e02fd55` (`baseline/`)

**The golden build is `e02fd55` + the P0-ARC archive fixes** (controller rulings R22 / R39 / R41): the local branch `ne/p0-arc-e02fd55`, tip
`2ae1cd8b7a548bd5f3c397aed105aaf265915526` = `e02fd55` plus four cherry-picks: `cecbc6f` (`ArchiveService` finishes writing each zip before
hashing it) and `805cda6` (its test-only review fixes), then `fc38d30` (the zips are named from the stored UTC creation time, so the Owner
download handlers find them) and `2980e71` (its test-only review fixes); nothing else differs from `e02fd55`. The branch only keeps the recorded
build reproducible; it is never merged or pushed. A committed capture starts the build with `run_isolated.ps1 -Build <GOLDEN_BUILD_SHA>` (the capture
command below), which needs that commit to resolve in this repository, and the branch is what keeps it there: it must exist with its tip equal to
`GOLDEN_BUILD_SHA` (`baselines.py`). It is kept until the user decides at the final review; if it is ever removed, a new committed capture needs
the branch re-created by cherry-picking the `from` commits of `GOLDEN_PATCHES` onto `e02fd55`, and `GOLDEN_PATCHES` (and the shas in this README)
updated - re-created picks get new shas, so the guard refuses the old ones. Why: on plain `e02fd55` every Owner archive creation fails on Windows
("Archive creation failed ... being used by another process", no archive row), and once that is fixed every download answers 404 on a machine whose
zone is not UTC (the file is named from the local clock, the handlers look for the UTC `CreatedAt` of the audit row), so baselines captured there would record those failures
instead of real, downloadable archives. The file names keep `e02fd55` (the base the redesign is measured against). `meta.build` is the full sha
of the build that was running; `meta.goldenBase` (full `e02fd55` sha) and `meta.goldenPatches` (the four cherry-picks and the commits they came
from) say what a golden-build capture is made of. `capture_baselines.py` writes the committed files **only** from exactly that build (full sha, no
prefix match, not dirty, fresh copy, not `-KeepDb`); plain `e02fd55` and the earlier golden tip `52d33ab` are refused. History of the files: when
the first golden build replaced plain `e02fd55`, only `outputs_e02fd55/` changed (the two archive-creation messages); golden, axe and personas
showed 0 differences in two captures of that build and stayed as captured on plain `e02fd55`. When the download fix was added, only the download
status in `outputs_e02fd55/` changed (404 -> 200); the other three files again showed 0 differences and stay as they were (their `meta.build`
is still `e02fd55`); a new capture of them from the golden build changes no `data`, but it does change `meta` (`build`, `goldenBase`,
`goldenPatches`, `note`, `capturedAt`). Exception, HX-01 (R65 / R67): `golden_e02fd55.json` was re-captured from the golden build (`2ae1cd8`) with the fixed 30-day month probe; its only `data` change is `bv08/shifts_byperson_month/domNodes` 9003 -> 8952 (the old probe's span held the fixture rows the scenarios leave in the window), and its `meta.build` is now the golden tip (`goldenBase` / `goldenPatches` / `probeChoices` recorded).

**Known on the golden build** (recorded as it is, a fix would change this baseline): `validationOfUnmodifiedExport` is "Validation Failed"
because the exporter writes a camelCase `manifest.json` and `ImportService` reads PascalCase names. Not part of P0-ARC. (On the golden build the
harness records the NDJSON download answering 200, `archive_export_desk1/downloadNdjsonStatus`; it does not probe the CSV download. Both download
handlers, CSV and NDJSON, are covered by the xUnit tests `ARC07_DownloadCsv_ReturnsTheCsvZipJustCreated` and
`ARC08_DownloadNdjson_ReturnsTheImportZipJustCreated_WithTheRecordedHash` in `ShiftManager.Tests/UnitTests/Services/ArchiveDownloadTests.cs`.)

| File | Content | Captured by |
|---|---|---|
| `source_snapshot.json` | SHA-256 of the frozen source DB every run copies | `snapshot.ps1` |
| `golden_e02fd55.json` | BV-01..BV-08-equivalent recon (what the switch-off app must still do) | `capture_baselines.py golden` |
| `personas_e02fd55.json` | persona capability matrix (11 personas incl. the DepartmentLead) - the persona regression diff of P0-07 / P0-09 / QA-01 compares against **this** file, never the research JSON | `... personas` |
| `axe_e02fd55.json` | axe violations per view (LTR + RTL persona) + accessible names | `... axe` |
| `outputs_e02fd55/` | ICS feed, REST v1 chore / on-duty GETs, personal-data export, archive export (CSV + NDJSON zips: real archives, the page reports "Archive created successfully!", the NDJSON download answers 200, the zips are parsed from disk), archive round trip, hand-made import with a DB diff (`outputs.json` is the compared index) | `... outputs` |
| `always_on_delta.json` | intended differences, one entry per deliberate always-on change (entries exist for P0-01, P0-04, P0-11 and P0-02; every later always-on task adds its own) | the always-on tasks |

**Capture procedure** (committed baselines only from the golden build - the exact sha above - and a *fresh* copy; **every** capture - also one with `--out` -
must start from a fresh copy, which `capture_baselines.py` verifies by comparing row counts with the snapshot; `--allow-dirty` is the
explicit development opt-out: it **requires `--out`** (a capture on a copy that is not fresh can never become a committed baseline), marks the
file `freshCopy: false` and refuses `--compare`; `baselines.compare` / `compare_baseline.py` refuse such a file on either side. `--out` must
be an absolute Windows path **with a drive letter** that lies inside `%TEMP%` or the worktree and not inside `baseline/` - a POSIX-style
`/c/Users/...` would be resolved by Windows Python on the drive root and silently write to `C:\c\Users\...`):

```powershell
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1 -Build 2ae1cd8b7a548bd5f3c397aed105aaf265915526
python tests\e2e\notes-excel\capture_baselines.py all            # order: golden, axe, outputs, personas
```

**Compare** a capture of any build (e.g. the new build with the switch off) with the goldens - on a fresh copy, same order. The
outputs and personas baselines depend on what the earlier captures of the session left behind (notification texts in the personal-data
export, persona fixtures), so compare with `all`, not kind by kind:

```powershell
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1          # the build under test
python tests\e2e\notes-excel\capture_baselines.py all --out $env:TEMP\sm-notes-cmp --compare
python tests\e2e\notes-excel\compare_baseline.py tests\e2e\notes-excel\baseline\golden_e02fd55.json $env:TEMP\sm-notes-cmp\golden_e02fd55.json
```

`compare_baseline.py` **refuses** (exit 3) to compare files captured from different snapshot hashes, of different kinds or with
`freshCopy: false`; it prints only the differences not covered by `always_on_delta.json`; it exits 1 when there are any **or** when a
delta entry matched nothing (`--allow-unused` for exploratory runs). A capture that contains a `_harnessError` marker (a step of the harness itself failed:
login, a missing element ...; the marker cannot collide with an application `error` field) is refused.

**The host's disk-space alert is not part of a capture (HX-03, R74).** For a user with the `ViewSystemAlerts` grant the layout shows a
system-alert banner, and two of its alerts describe the HOST: "WARNING: Disk space is low ({0}% free)." (under 10 % free) and "CRITICAL: Disk
space is critically low ({0}% free). Database may fail." (under 5 %), Hebrew `אזהרה: מקום בדיסק נמוך ({0}% פנוי).` and `קריטי: מקום בדיסק נמוך
באופן קריטי ({0}% פנוי). מסד הנתונים עלול להיכשל.`. The committed golden and axe baselines come from a host with more than 10 % free, so on a fuller disk
every page carried 2 more DOM nodes (bv08 `domNodes`) and 1 more axe `region` node and a compare failed for a reason that has nothing to do with
the build. `host_alerts.py` removes exactly those two alerts, in the browser, before any probe reads the page:

* **Matched by rendered text**, never "any `.system-alert-item`": four anchored patterns built from the `.resx` values of `SystemAlert_DiskCritical` /
  `SystemAlert_DiskLow` (both languages; `{0}` = `\d{1,3}([.,]\d+)?`) against the item's own text (whitespace collapsed, the dismiss button's x not
  included). A backup, notification, security or WAL alert stays in the DOM and in the axe scan. A `.system-alerts` container this emptied is
  removed with its last item (what the page's own x button does), after `DOMContentLoaded` only.
* **Mechanism:** a context init script (`BrowserContext.add_init_script`) with a `MutationObserver` - the item goes the moment its text is parsed, before the
  app's own scripts run - plus a sweep at `DOMContentLoaded` / `load` and the same observer for banners inserted later. An item is reported through
  `BrowserContext.expose_function` (no console output).
* **Scope:** only inside `host_alerts.exclude_disk_alerts()`, which `ui.new_context` consults: the baseline producers - `capture_baselines.py` (all four
  kinds), `golden_scenarios.py` run as a script, `test_bv21_a11y` and `test_bv11_persona` (same payloads, compared with the same baselines). The `test_p0_*`
  probes get the page exactly as the app serves it.
* **Evidence:** every capture's `meta` has `hostAlerts` (de-duplicated `{key, text, count}`; `[]` when the host showed no disk alert) and
  `hostAlertsContexts` (how many contexts carried the filter, so "no alert" is told from "filter not installed"). `capture_baselines.py` prints it.
* **Proof, offline:** `python tests\e2e\notes-excel\host_alerts.py --selftest` - the matchers match all four strings with several numbers and none of the other
  `SystemAlert_*` strings nor arbitrary text, the JS and Python patterns agree, and the page-side logic runs in a headless browser against local pages
  (static, dynamic, split text, a parser still inside the banner, a non-disk alert left in place and counted, outside the scope nothing is touched).

**What is normalized - and what is not.** The rule: mask only values that legitimately differ between two correct runs - values
derived from the run date, ids created during the run, secrets. **Stable values of the frozen snapshot are never masked.**

| Value | Treatment |
|---|---|
| timestamps at or after the run threshold (instance start - 3 h) | `<ts>`; older ones (frozen rows) stay literal |
| dates from the session **anchor** (first clean future week) to the end of the window span, **after** the snapshot's last calendar day + 1 (`db.snapshot_last_date()`) | `W+n` = days from the first day of this capture's window (negative for dates of earlier captures of the session, e.g. in notifications); also inside ISO timestamps (`W+2T08:00:00`), iCalendar dates, `Sunday 22/11` and `Nov 17, 2026` |
| dates before the anchor, and dates up to the day after the snapshot's last calendar day (2026-11-04 = a snapshot shift after the anchor of an early run; 2026-11-05 = the archive cutoff derived from it) | frozen snapshot values: **literal** |
| ids named `dayNoteId`, `assignmentId`, `onDutyId`, ... (the call just created the row); `#36` in "approved request #36" and `/Api/TimeOffRequest/36` | `<id>` |
| `id` / `Id` / `_rowid` / `EntityId` / `SourceTimeOffRequestId` / `shiftInstanceId` ... | `<id>` only when their record is run-derived (carries a run timestamp or a window date); ids of seeded rows stay |
| the window, `today`, the week list | recorded in `meta`, **not** in `data` |
| the Windows user-profile path `C:\Users\<name>` (a machine-specific path inside any string) | `<profile>` |
| the isolated publish folder name `sm-notes-pub` / `sm-notes-pub-<7-hex sha>` (the folder `run_isolated.ps1` creates and names after the build under test), only as a whole path segment after `\` or `/` | `sm-notes-pub-<build>` (`sm-notes-db`, `sm-notes-evid` and longer names that merely start like it stay untouched) |
| long tokens / GUIDs | not masked: secrets are redacted by `common.redact` (key names and the known literals) and every file is scanned before a commit |

"Comparable across days" rests on two proofs: `python tests\e2e\notes-excel\compare_baseline.py --selftest` normalizes the SAME logical
capture under seven run dates (Sundays, the days around the end of the frozen data, a date far away) and requires identical output while
frozen values stay untouched; and a real capture with `SM_WINDOW_SHIFT_WEEKS=3` (every window moved three weeks later) compared with the
committed baselines: 0 differences in golden, axe, outputs and personas (see the task report). A weaker, partial check: an earlier capture
of 2026-10-18 (anchor 10-25) against one of 2026-10-20 (anchor 11-08) gave 0 differences in golden and axe, 4 in outputs (all the archive
cutoff, which led to treating the snapshot horizon as a frozen value) and was not compared for personas.
The shifted capture also exposed a probe that depended on the run date - the golden read the default
`/My` page, which lists `[today, today + 1 month)`, so a chore three weeks further out vanished; the probe now passes an explicit range
(`/My?range=custom&customStart=..&customEnd=..`). A probe that reads a page with a today-relative horizon must do the same.
A second run-date dependence was the BV-08 month probe (`shifts_byperson_month`): the month view spans `Start .. Start + (days of Start's month) - 1` (`Pages/Calendar/Shifts.cshtml.cs`), so opened at the window start it counted 30 day columns in November and 31 in December (`cells`, `headers`, `domNodes`). The probe now opens the month view on the 1st of the first **30-day** month (April, June, September, November) that starts on or after the day AFTER the 3-week window (`w.day(21)`), so the compare against the committed golden no longer depends on the length of the run date's month (R65, HX-01). It must start after the window, not at it: bv01-bv07 leave fixture rows at window offsets +1 .. +12, a month that started inside that range would contain some of them (the old probe's 9003 held 51 DOM nodes of them; the clean month counts 8952), and `bv08_shape` refuses to run (`RuntimeError`) when the chosen month holds calendar data (`db.week_is_clean`). The chosen month and the day columns the view showed are recorded in the capture's `meta.probeChoices` (`bv08MonthStart`, `bv08MonthDays`), never in `data`. Known and measured: the clean month counts 8953 DOM nodes on a fresh copy and 8952 after the scenarios have run (golden build and head agree); the committed value is the post-scenario one. A probe that shows a calendar month must pick a month of a fixed length the same way.

**`always_on_delta.json` format.** Each always-on task adds entries for the differences it causes on purpose:

```json
{"format": 1,
 "entries": [
   {"id": "P0-07-onduty-scope", "task": "P0-07", "kind": "personas",
    "path": "/personas/emp_tz_text/probes/onduty_assign/*",
    "change": "changed", "old": 200, "new": 403,
    "reason": "on-duty writes are authorized against the target user's desk"}]}
```

`id`, `task`, `kind`, `path` and `reason` are required; `kind` is exactly one of `golden|personas|axe|outputs` (no `*`); `path` is an `fnmatch`
glob over the flattened `/a/b/0/c` path (`*` matches across `/`) and must contain at least two literal segments (no catch-all patterns);
`change` is `changed|added|removed|any`; `old` / `new` (optional) must equal the values exactly. The file is validated on every load.
`compare_baseline.py --show-listed` prints what the delta covers.

Notes: ICS shifts are stored as local clock times (Israel DST rules are applied in `output_probes.israel_offset_hours`); the feed
covers `today-7 .. today+120`, so only the events of the run's own window are compared. The REST key is created with
`db.fixture_write` (hash = `HashApiKey` with the run's secret), removed afterwards, and never written anywhere. The archive cutoff
is the day after the last row of the frozen snapshot, so the desk-1 archive holds the frozen seed data only. **The hand-made archive
import (and the archive exports) run on the shared capture copy under the fixed-order rule above, not on a dedicated fresh copy**; the
DB diff is taken immediately before and after the import. The archive-creation message is recorded without the zip sizes
(`output_probes.neutralise`): they move by a byte or two between correct runs (two captures of the golden build: 847 / 846 B and 1458 / 1457 B);
the content of both zips is recorded in full. The first login of some personas changes their data (`nogrants`: template
NULL -> Employee), so `RoleTemplateId` is not part of the persona payload.

## Performance baseline (`baseline/perf_e02fd55.json`, P0-06c)

05 section 14 measures the new build against `e02fd55` **on the same data**. `e02fd55` predates the annotation schema, so the baseline is split
on purpose, and the split is what the file records:

* the baseline measures the **pre-release** build: plain `e02fd55` (not the P0-ARC golden tip: perf is unaffected by its archive-only picks) on a copy
  of two **post-migration** data files made from the frozen snapshot - **M0** (the dense pre stage, zero annotation rows) and **M1** (M0 plus
  `--stage post`). The old build ignores the annotation tables, which the recording proves: M0 and M1 give byte-identical HTML for all six views
  (`data.sets.overhead` and `data.sets.annotated`);
* a head build is then measured on a copy of the same file with `FF_CALENDAR_ANNOTATIONS` ON: **M0 = phase `overhead`** (05 section 14 (a): HTML
  <= +10 %, median TTFB <= +15 %), **M1 = phase `annotated`** (b: median TTFB <= +25 %, markup <= 250 bytes per annotated anchor excluding the text);
* the annotation sub-checks that need the UI or the endpoints (markup per anchor, `GET Range` / `GET CellFragment`, 2 queries per render) run only against a
  head build and are reported **not evaluated** - never as a pass - until the page / endpoint exists (`--arg perf_strict=1` fails on any such
  sub-check, so it fails by design until the last of them has an owner's test: see "Deferred checks and their owners" below). The service-level query count
  is asserted in xUnit (below), and so is the page-level count since SH-01 (`ShiftsPageAnnotationQueryCountTests`); neither is measured by this test.

The commands below are lane 1's. On lane 2: `-Lane 2` on every PowerShell script, `--lane 2` on `run_e2e.py`, `$env:SM_LANE = '2';` in the SAME command line of
every other Python command (see "Two lanes"), `sm-notes-db-l2` / `sm-notes-dense-l2` instead of `sm-notes-db` / `sm-notes-dense`. A performance run needs the OTHER lane
idle, and `perf_record=default` (the committed baseline) is lane 1 only.

```powershell
# data files (once; the dense data stays valid while the snapshot and the generator are unchanged). Needs SM_TEST_PWD only for the E2E steps.
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1 -CopyOnly
python tests\e2e\notes-excel\fixtures\make_dense_data.py --stage pre --profile dense
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1 -KeepDb       # head migrates the copy
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\stop_isolated.ps1
python tests\e2e\notes-excel\db.py backup $env:TEMP\sm-notes-db\app.db $env:TEMP\sm-notes-dense\dense_M0.db
python tests\e2e\notes-excel\fixtures\make_dense_data.py --stage post --profile dense
python tests\e2e\notes-excel\db.py backup $env:TEMP\sm-notes-db\app.db $env:TEMP\sm-notes-dense\dense_M1.db

# record the baseline (only on plain e02fd55; once per data set; no -KeepDb)
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1 -Build e02fd55 -SourceDb $env:TEMP\sm-notes-dense\dense_M0.db
python tests\e2e\notes-excel\run_e2e.py --only "bv08*" --arg perf_window=manifest --arg perf_record=default      # ... and the same with dense_M1.db

# compare a head build (switch ON; per data set)
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1 -SourceDb $env:TEMP\sm-notes-dense\dense_M0.db
python tests\e2e\notes-excel\set_switch.py on --no-probe
python tests\e2e\notes-excel\run_e2e.py --only "bv08*" --arg perf_window=manifest --arg perf_baseline=default   # phase = the data set the copy is
```

The comparison refuses (through `baselines.require_comparable`, the check `compare_baseline.py` uses for every other kind) a baseline of another
kind, of another frozen snapshot (`meta.snapshotSha256` is the hash of the FROZEN snapshot, taken from the manifest - the data files are not the
snapshot), or marked `freshCopy: false`; it requires the isolated DB to still equal the data file it was copied from (`baselines.assert_fresh_copy`, before and after the
measurement); it requires the data identity of the baseline set (profile, seeds, inserted rows, annotation rows, site counts) and the same
procedure; and it requires the switch ON (a head build; the e02fd55 build itself can be compared with its own baseline to see the noise). A baseline can be re-recorded only by
plain e02fd55 on a fresh copy of a data file (`assert_recordable`); `--arg perf_record=<path inside %TEMP% or the worktree, not baseline/>` writes a
session baseline instead (use it when the machine state differs from the committed recording: timings are not comparable across machine states).

**The committed `perf_e02fd55.json` is refused until it is re-recorded (fix round 1, intentional).** It was recorded with procedure revision 1 (the
discarded first sweep was the agreement partner of the second, two sweeps within 20 % agreed, no noise per view recorded). Revision 2 (below) changes what
a recording means, so `meta.procedure` differs and the comparison stops with `performance comparison refused: the baseline was recorded with procedure
revision 1 ... re-record the baseline`. The old file is left in place on purpose, clearly refused rather than quietly reused or replaced by a made-up one;
it must be re-recorded with `perf_record=default` on plain e02fd55 for **each** data file (M0 and M1, a quiet machine, `perf_calibration_max_ms` = the
fast state's calibration) in a later browser visit, and committed with that visit. Until then every comparison against `default` ends in this refusal; a
comparison against a session baseline (`perf_record=<path>` then `perf_baseline=<path>`, both revision 2) works.

**Method details that matter.** *Settle*: the first requests after an instance start are slower than the steady state (same build and file: 217
vs 167 ms median for By-Person, 45 vs 28 ms for On-Call), so each view first runs untimed rounds of 5 requests until a round has agreed with the one before
it twice in a row (each within 15 % of its predecessor, i.e. three rounds in a row; at least 3, at most 40 rounds). *Sweeps* (procedure revision 2): the
first complete sweep over the views only warms the instance and is thrown away; it is **not** an agreement partner of any later sweep. Measured sweeps
follow (at most 6; 7 in all) until the **last three measured sweeps agree**: per view their median TTFBs lie within **7 %** of each other
(`(max - min) / median`; about half of the smallest budget, 15 %). The recorded value per view is the **median of those three** (the sweep with the
middle median, so its samples and p95 are one real sweep), stored with the three medians (`sweepMedians`) and their spread (`noise`). Three sweeps that
never agree are a caveat (a recording is refused; a comparison judges with that wide a noise band) - the quiet check below only looks at the start and the end of a run, the agreement
catches a disturbance in between. *Quiet machine*: another job's `dotnet test` run on this host raised the medians of the small pages by 25-45 %; the test waits (bounded,
`--arg perf_quiet_wait=<s>`) for no other test host / build process and CPU <= 20 %, records the load (`host`), refuses to RECORD on a busy machine and
lists a busy machine as a caveat of a comparison. *Anchors per view* come from the post stage's manifest (`VIEW_CALENDARS` in the test: By-Person =
header + person-day of `shifts:<m>:<jt>`, By-Shift = header + slot, Chores = header + person-day, On-Call = header + duty slot, Overview = header +
person-day of the persona's desk; Team is not an annotation calendar). *Markup per anchor* = (HTML growth - preview bytes) / annotated anchors. Since SH-01
the sub-check is gated on what the page itself says (review M1), not on a byte heuristic: after the sweeps each view is fetched once more, untimed, and the
record keeps `annotationSurface` = `{enabled: the grid root carries data-annotations-enabled, layers: the number of class="cal-annot" layers, contentLayers:
those with stored text (data-annot-v)}`. No attribute, no CONTENT layer (the perf persona is a writer and a writer's empty headers each draw a pencil layer, so
`layers` alone proves nothing - fix round 1), or an HTML growth below the preview bytes the page must contain: NOT EVALUATED, with the reason (`perf_strict=1`
fails on it). Otherwise: judged. The growth is taken against **this build on the M0 data** when the run gets
`--arg perf_head_m0=<path of the perf_measured evidence file of this build, phase overhead, same switch state>` (head-M1 minus head-M0: only the annotations
differ; another build, phase or switch state is refused). Without it the growth is against the baseline build and so includes every always-on change since
e02fd55: an over-estimate - a pass stays a pass, a failure says that the exact figure needs `perf_head_m0`. A record without `annotationSurface` (older than
SH-01) is judged by the old rule (HTML grew by at least the preview bytes). The gate, the same-build rule and the refusals are in the offline self-test;
**they have not run against a live instance yet** (first use: the "P0-06c B" visit).

**Recorded and measured (2026-12-12, procedure revision 1 - historic, see the refusal note above).** `perf_e02fd55.json` holds the plain e02fd55 build (`e02fd55fd9`, clean) on the dense files of this session
(M0 9.4 MB, M1 33.5 MB; 2 weeks 2026-12-20..2027-01-02, 3 job-type calendars of 200 rows, 508 generated users), recorded in the machine's fast state (CPU
calibration 58 ms, quiet before and after, two agreeing sweeps). HTML median By-Person 4.44 MB, By-Shift 2.36 MB, Chores 8.87 MB, On-Call 0.32 MB, Overview 1.97 MB,
Team 0.77 MB - identical on M0 and M1, so the old build does ignore the annotation rows. Head `6dc3865` with the switch ON, same machine state (calibration 58 ms, four
runs, quiet before and after): HTML +0.03 % (Chores) to +1.39 % (Overview) on both files (budget 10 %); median TTFB within budget on By-Person (+1 %), By-Shift
(+10..+14 %), Chores (-1..+11 %), Overview (-1..+2 %) and Team (-1..+1 %), but **On-Call +33..+34 % on M0 (budget 15 %) and +47..+50 % on M1 (budget 25 %)** (28.4 ms ->
38 ms, 27.6 -> 41 ms). **The annotation switch is not the cause; the cause is unproven.** What was measured: one instance, on one data file that the notes
do not name (it was not recorded which of M0 / M1), gave On-Call 37.8 ms ON, 38.2 ms OFF, 41.6 ms ON (`set_switch.py`, a scratch script that is not committed), so
the flag itself did not move the page there. That does not say what did: the P0-07 per-target authorization of `Pages/Calendar/OnCall.cshtml.cs` (`c91899d`)
is a candidate by elimination only, a build-by-build bisect on a noisy machine did not settle it, and the head showed a small data-dependent step the baseline
does not (On-Call 38.0 / 37.7 ms on M0, 41.4 / 40.6 ms on M1, two instances per side) that nothing explains yet. This is a finding of the harness, not a harness failure; the (a) / (b) rows of the
budget are read against e02fd55, so the decision (accept as an always-on delta, optimise, or move the comparison base) belongs to the plan and should wait for
the paired experiment below (`perf_paired.py`), which separates "the switch" from "always-on work" and says which data file every figure came from.

**A TTFB baseline is only valid for the machine state it was recorded in**: on this host the same build moved by up to 2.4x between states (CPU calibration 58 ms fast
state, 139 ms slow state; On-Call 28 ms in the fast state and 41-46 ms in the slow one, for e02fd55 itself), a parallel `dotnet test` of another job moves the small pages by
25-95 %, and the first run after a start is slow. The run therefore records the calibration and the host load. A comparison whose CPU calibration is more than 20 % off the
recording's **in either direction** (a faster machine hides a regression, a slower one invents one), or that changed by more than 20 % during the run, is
**inconclusive**, not a caveat. Trust a TTFB failure only when it reproduces in runs that report `quietBefore`, an idle `after`, agreeing sweeps and a calibration within 20 % of the
baseline's; re-record a session baseline (`perf_record=<path>` on e02fd55) when the machine's fast state is not what the committed one was recorded in.

**Verdicts of a comparison: pass, fail, inconclusive.** A median TTFB growth is judged against its limit with the **measured noise band of that view** (the larger
of the `noise` of this run and of the baseline, the relative spread of its three agreeing sweeps): beyond the limit by more than the band = fail, below it
by at least the band = pass, **inside the band = inconclusive** (By-Shift at +10..14 % against 15 % is such a case: no verdict on it is decided by the app alone). HTML
size, markup per anchor and the structural rules are deterministic and stay strict; a failure of one of them is a failure whatever the machine did. A machine-state
reason (calibration off in either direction, speed changed during the run, a baseline without calibration) makes every timing verdict of the run inconclusive.
Inconclusive is its own state: the test raises `common.Inconclusive`, `run_e2e.py` prints `[INCONCLUSIVE]`, records status `inconclusive` in `summary.json` with the
numbers, and exits **4** (0 green, 1 failure). It is never a pass. `--arg perf_strict=1` makes it a failure, like every not-evaluated sub-check and every caveat
(the release gate QA-02 / QA-03 runs with it). What to do with an inconclusive run: repeat it on a quiet machine, or settle the question with `perf_paired.py`.

**Server-side query counter (decision).** "Annotation queries per grid render = 2" cannot be observed from a browser, and a counter in the app would
be production code for a test. It is asserted in xUnit instead, with a test-only EF `DbCommandInterceptor` (`ShiftManager.Tests/Helpers/AnnotationQueryCounter.cs`,
`ShiftManager.Tests/UnitTests/Services/Annotations/AnnotationQueryBudgetTests.cs`): exactly 2 commands (one on `CalendarFreeTexts`, one on
`CalendarCellNotes`) for a range read of every calendar kind and tab level, unchanged for empty / one-row / 400+ anchors and at the longest allowed
span (62 days), and the counter itself is checked against an N+1 read. The page-level count ("per render") exists since SH-01:
`ShiftManager.Tests/UnitTests/Pages/ShiftsPageAnnotationQueryCountTests.cs` runs one render of the Shifts page (the real page model's `OnGetAsync`, the mode
configuration `Shifts.cshtml` builds, the grid component with its annotation loader) on one context that carries the counter, and asserts exactly 2 commands
on the annotation content tables (one `CalendarFreeTexts`, one `CalendarCellNotes`, none on the revision tables) in both views, on All and on a tab, in the
week / two-week / month view, on a calendar without rows, for a reader and an assigner, and unchanged by the amount of data. **What does not count as an
annotation query:** the mode preference (`UserCalendarModePreferences`, the mode selector's stored mode) has its own budget of exactly 1 command per render;
draft staging (`DraftAnnotationChanges`) is 0 commands in a render without an active draft of the caller (a render inside a draft may read the staged changes
once - UI-06). With the switch off all of them are 0. The `PAGE_QUERIES_NOT_EVALUATED` entry (fix round 1, review I3) was removed with that test; the perf
test's self-test fails if the xUnit file is missing.

**Paired experiment (`perf_paired.py`, fix round 1, review I2).** One head instance against one recorded baseline can say that the head is slower, not why, and the same build moves
by up to 2.4x between machine states. The paired protocol runs in ONE quiet window, starts FRESH instances (fresh copy of the data file, restart through
`run_isolated.ps1 -Build <sha> -SourceDb <file>`) in the order A-B-C-A-B-C-A-B-C and takes the same measurement from each (settle, warm-ups, 30 samples, one
discarded sweep, the middle of three agreeing sweeps; On-Call and By-Shift by default): **A** e02fd55, **B** head with `FF_CALENDAR_ANNOTATIONS` OFF, **C** head with it ON
(set through `set_switch.py --no-probe`), on **both** data files (M1 = annotated, M0 = overhead), at least 3 instances per arm and file (`--rounds`, refused below 3). Optional
extra arms: `--commit <sha>` adds that commit **and its parent** (flag as stored in the data file, OFF), e.g. `--commit c91899d` for the P0-07 candidate: X vs P says whether
the commit itself adds always-on time. Every instance records its CPU calibration (before / after) and the host load; an instance whose machine was busy, whose sweeps
never agreed, whose speed changed during it, or whose calibration is more than 20 % off the median of the whole window is listed and **excluded**, and an arm with fewer than 3
clean instances makes its row **inconclusive**. Reading a row: B ~ C and both above A beyond the noise = **always-on work, the switch is not the cause**; C above B beyond the
noise = the switch costs time; all three within the noise = no difference. The noise is the spread `(max - min) / median` of an arm's instance medians. **Every figure in the
output names its data file** (label, role, file name, sha256 prefix), and the evidence JSON (`perf_paired_result.json`) repeats it per instance.

```powershell
# prerequisites: SM_TEST_PWD set, nothing listening on THIS lane's port (127.0.0.1:5199; lane 2: 5198 - the script refuses otherwise: each start replaces the lane's isolated
# instance) and the OTHER lane idle (also refused, at the start and before every instance), a quiet machine, the two data files of the lane's own dense folder and
# dense_manifest.json (in the lane's DB folder) of make_dense_data.py (see the data-file commands above; regenerate them if they were deleted)
python tests\e2e\notes-excel\perf_paired.py --m1 $env:TEMP\sm-notes-dense\dense_M1.db --m0 $env:TEMP\sm-notes-dense\dense_M0.db --head <head sha> [--commit c91899d] [--views oncall,shifts_byshift] [--rounds 3]
# lane 2 (no --lane option: the lane goes in the same command line):
$env:SM_LANE = '2'; python tests\e2e\notes-excel\perf_paired.py --m1 $env:TEMP\sm-notes-dense-l2\dense_M1.db --m0 $env:TEMP\sm-notes-dense-l2\dense_M0.db --head <head sha>
python tests\e2e\notes-excel\perf_paired.py --selftest        # offline, no instance or browser: the pure logic (plan order, noise rule, exclusion, SQL counting)
```

Cost: every instance is one publish + start-up (about 3-4 minutes); the default plan is 18 timed + 6 counted instances, roughly 1.5 hours. Exit 0 = every row
conclusive, 4 = at least one inconclusive, 1 = a measurement failed (the partial evidence is saved), 3 = configuration. It publishes into the lane's `%TEMP%\sm-notes-pub-<sha>` folders
(lane 2: `sm-notes-pub-<sha>-l2`) and checks out `%TEMP%\sm-notes-wt\<sha>` (lane 2: `sm-notes-wt-l2`): remove them afterwards (`stop_isolated.ps1 [-Lane 2] -RemoveWorktrees`, then
delete the publish folders it created, by exact name). It was **written but not run** in fix
round 1 (the browser lane was held by another job); its pure logic is self-tested, the first live run is the first proof of the plumbing.

*SQL command count per request (cross-check).* It is obtainable without any app change: the app logs through Serilog (console sink -> `instance.out.log`, the correlation id in
every line, `X-Correlation-Id` honoured on the way in and echoed back) and EF Core logs each `Executed DbCommand` at Information under
`Microsoft.EntityFrameworkCore.Database.Command`, which `appsettings` keeps at Warning. A separate set of fresh instances (command logging slows the app: never time those) starts with
the environment override `Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command=Information`; every GET carries its own `X-Correlation-Id` and the
commands logged under it are counted (`tagged`; commands logged meanwhile without the id are reported as `untagged`), after two untimed warm-up requests per view. A count
that differs between identical requests is reported `unstable`; if no command line carries the id the result is **UNAVAILABLE**, never 0. A P0-07 style per-target authorization would
show as extra commands that scale with users / grants (1,124 users, 10,668 grants in the dense data). `--no-sql-count` skips the phase. The override and the attribution are read
from `Program.cs` / `appsettings.json` / `CorrelationIdMiddleware` (the same at e02fd55 and head) and were **not exercised live**.

**Deferred checks and their owners.** Nothing below is hidden: rows two to four are listed by the perf test itself as not evaluated while they cannot be judged (`perf_strict=1` fails on them); the last three are process items. Each has an owner.

| Check | Owner / trigger |
|---|---|
| Page-level annotation query count (the commands one grid render sends = 2) | **DONE in SH-01**: `ShiftsPageAnnotationQueryCountTests` (xUnit); the `PAGE_QUERIES_NOT_EVALUATED` entry is gone. Chores / On-Call / Overview pages add their own page-level test with the same counter (CH-01, OD-01, OV-01) |
| Markup bytes per annotated anchor (<= 250) | **Live since SH-01** (gate = `data-annotations-enabled` + drawn `cal-annot` layers; `--arg perf_head_m0` for head-M1 minus head-M0 on the same build). Proven offline only: its first live run is the "P0-06c B" visit; views whose page does not draw annotations yet stay not evaluated until their task (CH-01, OD-01, OV-01) |
| `GET Annotations/CellFragment` p95 <= 100 ms and <= 5 KB (404 until the endpoint exists) | **UI-02 phase B** (CellFragment) |
| `GET Annotations/Range` p95 <= 200 ms (the endpoint exists on notes-excel since FND-05; at this branch's base it answers 404) | **the controller, once, right after this branch is merged**: run the perf test with the switch ON so the never-run `measure()` branch for Range executes for real |
| `perf_strict=1` as a gate | **QA-02 / QA-03**: run the perf test with `--arg perf_strict=1`; it fails on any item above that is still not evaluated, on any caveat and on an inconclusive comparison |
| Re-recording `perf_e02fd55.json` with procedure revision 2 (M0 and M1) | the next browser visit (see "The committed `perf_e02fd55.json` is refused") |
| C26 (On-Call TTFB +33..50 %): what is the cause, accept / optimise / move the base | the controller, **after** a `perf_paired.py` run |

## Ported research probes

The research scripts of `docs/notes-excel/evidence/**/scripts/` live on as harness tests with relative dates, ids resolved by name and
condition waits:

| Research script | Harness |
|---|---|
| `bv01..bv08*.py` | `golden_scenarios*.py` -> `golden_e02fd55.json` |
| `bv11_fixtures.py`, `bv11a_grant_onduty.py`, `bv11_persona.py` | `fixtures/bv11_fixtures.py`, `persona_matrix.py`, `test_bv11_persona.py` -> `personas_e02fd55.json` |
| `bv12_aes_probe.py` | `test_bv12_aes_probe.py` |
| `bv13a_project2_create.py`, `bv13b_p2_login.py`, `bv13d_isolation.py` | `fixtures/make_second_tenant.py`, `test_bv13d_isolation.py` |
| `bv08_perf.py` | `test_bv08_perf.py` -> `perf_e02fd55.json` (recorded on plain e02fd55 on the two dense data files; see "Performance baseline") |
| `bv14_rest.py`, `bv18*_archive*.py`, `bv25_rest_chore.py` | `output_probes.py` -> `outputs_e02fd55/` (`bv25`'s request -> approve -> REST chore flow also lives on as `test_p0_08_api_keys.py`, with the reveal) |
| `bv21_a11y.py` | `axe_views.py`, `test_bv21_a11y.py` -> `axe_e02fd55.json` |

`--arg aes=baseline` / `--arg iso=baseline` make the security probes assert TODAY's (vulnerable) behaviour so the probes themselves can
be proven on `e02fd55`; the default (`fixed`) asserts the behaviour after P0-07 / P0-09.

## Rules every test follows

* **No fixed sleeps.** Use `wait_for_function` / `expect_response` / `poll_until` / `observe` (a bounded condition wait for something
  that may never happen). A `wait_for_function` predicate must be synchronous - Playwright does not await a returned Promise, so an
  `async` predicate "passes" immediately; use `ui.poll_until` for conditions that need `fetch`.
* **Reload rule.** Overview, On-Call and Chores call `location.reload()` on live events while the annotation switch is off.
  Run API calls from the Shifts page (`ui.goto_actor_page`) and wait for live events on `/My` (`ui.goto_listener_page`);
  `ui.api_post` refuses to run on a reload-prone page.
* **`NetLog` records no response bodies.** Reading one is a blocking call: inside the `response` handler it makes a concurrent
  `page.expect_response(...)` miss its response, and later `Response.text()` can block for minutes on a page that has moved on.
  `api_post` returns its bodies; use `expect_response` when a test needs one.
* **Lazy rows** hide rows past ~50 until scrolled: `ui.reveal_row` before touching a row by id (`click_cell_body` raises if the row
  is still hidden). The reveal is an IntersectionObserver chain, and an observer only calls back when the sentinel's intersection
  CHANGES: a scroll that reaches the sentinel in the frame in which the previous batch moved it changes nothing and the reveal stalls
  (HX-02: 2 of 40 loads of the Chores page stopped at 70 or 90 of 110 rows; the old loop then ran its 40 steps, two minutes, and gave
  `'hidden'`, which made bv02 abort and bv04's touch tap record `tapped: false`). `reveal_row` therefore scrolls away from the sentinel
  and waits for 3 animation frames (a condition, not a sleep) whenever a scroll reveals nothing, so the next scroll is a real change.
  A caller must not record a `'hidden'` result as data (bv04's touch `tap` raises on it).
* **A save's grid refresh is a race for any read right after it.** After a save on a calendar page `triggerCalendarRefresh()`
  (`calendar-inline-edit.js`) fetches the page's own URL and swaps the whole `.excel-calendar` some 15-45 ms after the response; the
  save itself draws nothing. A probe that reads cells straight away sees the grid before or after the swap depending on the speed of
  the machine. Choose the state on purpose: `with ui.GridRefreshHold(page) as hold:` keeps the refresh pending (a Playwright route on
  the `fetch` GET of the page's own URL) while the probe reads the BEFORE grid, `hold.release()` lets it through, and the DRAWN grid is
  awaited by a condition: the expected chip plus `ui.GRID_REFRESH_IDLE_EXPR` (no refresh in flight, none queued - a late swap would
  replace an element under a click). bv06 part 3 (HX-02): the committed `vacation_create.d3` / `d4` are the BEFORE grid (d3 = the
  leftover After chip of part 2's day-at, d4 empty; the vacation's own chips exist only after the swap), and
  `B2_repro_A_calendar_cancel` starts from the DRAWN grid and clicks the vacation's own chip (`data-source-request-id`), whose dialog
  says "(Vacation)".
* **SearchableSelect** needs real interaction: `ui.search_select` (click, type, click the option), never `select_option`.
* **CSP.** The app blocks CDN scripts and `eval`; axe is injected from `lib/` only in a `bypass_csp` context.
* **Fixed dates go stale.** Use `db.clean_window()` / `common.future_week_start()`; never `2026-11-01`.
* **Personas are listed without passwords** (`common.PERSONAS`); the password always comes from `SM_TEST_PWD`.
* **Secrets** (the HMAC secret, API keys, ICS tokens, the second-tenant password) are registered for redaction and never stored.

## Git Bash notes

* Paths that start with `/` are rewritten by MSYS: prefix commands with `MSYS_NO_PATHCONV=1` when you pass them (e.g. `/Calendar/Shifts`).
* Heredocs containing quotes break easily: write multi-line scripts to a file instead.
* The PowerShell scripts are plain ASCII (Windows PowerShell 5.1 reads BOM-less files in the ANSI code page).

## Status of `set_switch.py`

`FF_CALENDAR_ANNOTATIONS` exists since P0-05 (seeded dark, `IsEnabled = 0`), so the Owner-page toggle is now proven on the real flag
(on the P0-01 build, `set_switch.py on|off --no-probe --screenshot <name>`: DB row `0 -> 1 -> 0`, card text `Disabled -> Enabled ->
Disabled`; `--screenshot` saves the flag's card and the page into the evidence folder after the save). `<html data-calendar-modes>` does
**not** exist yet - no page reads `IAnnotationFeature` - so the probe path (without `--no-probe`) is **still unproven**; it needs the
task that adds the attribute.
