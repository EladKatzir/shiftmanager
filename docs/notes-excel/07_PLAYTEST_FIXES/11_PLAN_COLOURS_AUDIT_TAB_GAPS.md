# 11 — Plan: custom shift colours, audit (PT-26 + D27 coverage), calendar-tab gaps

Written 2026-12-16 by a read-only planning agent on `notes-excel` @ `59bdf44`. This is a plan, not code. No product file was changed.
Line numbers were read at `59bdf44`. "UNVERIFIED" marks the few claims that could not be proved by reading code (each one says how to check it).
Justice is out of scope: a parallel agent plans it. The implementation handoff prompt is written by the controller after the owner approves.
Revision 3 (same day): the owner's answers OD-1..OD-4 are built in (solid fill + live preview; palette fixes in; D27 in automatic capture; gap 6 kept), and a test strategy (§5) and win criteria (§6) are added.

## Owner brief

**Your decisions (2026-12-16) are built in.** Solid fill with readable text and a live preview (1), both palette fixes (2), the D27 areas in the automatic before/after log (3), tab gap 6 kept as it is (4). **No decision is open.**

**Colours for custom shifts**
- Whoever creates a custom shift type in Blueprints can give it a colour. Anyone allowed to edit that shift type can later change or remove it.
- A coloured shift is painted solid: its name cell on the Shifts calendar, every person box of that shift (Shifts, My Desk, Team), and its items on Month, Week and Day.
- The text on the colour is black or white, picked automatically. For every possible colour it reaches at least 4.58 : 1 contrast, in light and dark mode (the accessibility rule asks for 4.5).
- Next to the colour picker a live preview shows the shift with its real name, in light AND dark mode, with the contrast number. It warns when a colour is so close to the page background that the shift would not stand out. "No colour" keeps today's look.
- Past days, days of the next or previous month, people busy elsewhere, and other people's items show a paler version of the colour with normal text, instead of greying the text. So the text stays readable there too.
- On paper a coloured shift prints as black text on white with a thick coloured edge, so it reads even when the printer skips background colours.
- A colour key on the Shifts toolbar, My Desk and Team lists the coloured shifts.
- Built-in shifts (morning, afternoon, night, home, offline, Tech) do not change. The Area palette still colours only them.
- **Palette fixes:** the Area palette now works in dark mode too, and its colours now reach Month, Week and Day items. Today, in English, none of them do. Three small badges whose text used a palette colour keep a readable text colour in dark mode.

**Audit log**
- The D27 gaps are closed: edits to programs, master programs, home types, duty rotation, approval rules, distribution lists, announcements and e-mail templates are recorded with names. ADFS (Griffin) sign-ins, successful or failed, are recorded too.
- Every saved change to important data, the D27 areas included, is recorded automatically: who, what, and the value before and after.
  - Passwords, keys and tokens are never stored. Announcement texts and e-mail template messages are recorded only as "changed".
  - A Draft commit makes one summary row.
  - A switch turns the automatic recording off within a minute.

**Calendar tabs**
- Area-wide shifts can be put on a tab.
- Always-on rows are greyed out in the editor and no longer raise a false warning.
- Tabs can be moved left or right, and hidden without deleting them.
- People who belong to two desks appear on both desks' tabs.
- The delete message also counts the tab's notes.
- Two Hebrew wording fixes, and desk names on same-named shifts. Gap 6 stays as it is.
- One limit: a custom shift made from the Schedule Table outside molecule mode cannot be coloured later, because Blueprints does not list it (it never could). Help says so.

**Good to know**
- No database migration and no new permission. The automatic log adds about 1 KB per saved change, and old months are zipped.
- The automatic log does not see bulk "delete many rows" operations; their hand-written summary rows remain the record.
- A hidden tab disappears from the strip. People who had it as their last tab see "All" until it is shown again.

**How we will know it works**
- About 730 new automated tests. The suite goes from 9,638 to an expected **10,370**. Every test must pass, and the count itself is checked, so stale results can't hide.
- The colour maths is checked against a hand-made table (red, green, blue, yellow, greys, the hardest colour), and against all 16.7 million colours.
- The preview and the calendar use the same rule. A test proves they agree on 4,096 sample colours and on every colour near the black/white switch point.
- Every look of a coloured shift is tested in light and dark mode, and again in a real browser: normal, past day, next or previous month, busy elsewhere, someone else's item, trainee pair, print. It is tested with colours that get black text and with colours that get white text. Each must reach 4.5 : 1.
- Security: tests try to colour a built-in shift, to colour another molecule's shift, and to smuggle code in through the colour. All must be refused.
- Audit: every one of the 45 recorded data types has a before/after example. A frozen list of every recorded field must be signed off by a person, so a new secret field cannot slip in unnoticed. A test proves no password, key or token ever reaches the log. Bulk operations, a Draft commit and the off switch each produce exactly the expected rows.
- Each of the 9 tab gaps has its own tests. The one existing test that changes on purpose (gap 1) is named in advance.
- What must not change is guarded: the switch-off pins, all 9,638 existing tests, no new build warnings, and every new text present in English and Hebrew.
- At the end you get a 15-step click-through on a spare test lane, each step with what you should see (§6.6).

**Batches** (size S/M/L; at most 2 agents at a time)

| Wave | Batch | Size |
|---|---|---|
| 1 | A1 colour helper, storage, Blueprints create/edit + live preview | L |
| 1 | B1 D27 coverage: hand-written rows + ADFS sign-ins | M |
| 2 | B2 PT-26 core: automatic capture engine + switch | L |
| 2 | C1 tab editor fixes + reorder/hide (gaps 1-4, 7-9; gap 6 guard) | M |
| 3 | A2 solid fill in every view, faded states, print, colour keys, palette fixes | L |
| 3 | B3 PT-26 bulk operations + audit page before/after view | M |
| 4 | C2 multi-desk people on tab rosters (gap 5) | S |
| 5 | R Help, release notes, FinalProductPublish (controller) | S |

---

## 0. Ground rules for every batch (from `08_HANDOFF_PLANNED_LATER.md`)

- **Branches and merges.**
  - Work in a worktree branch, one per batch, named `ne/<batch>` and cut from the `notes-excel` tip.
  - Merge back with `--no-ff`, after an **Opus review** of the batch diff.
  - Never merge while a test run is using the main checkout.
- **Ask the owner first** which model and how many agents to use. The default is at most 2 at once, on the cheapest model that is good enough.
- **Order of work.**
  - Write the RED test first and watch it fail (§5.3 gives the order per batch).
  - Then implement, build with `dotnet build -c Release`, and run `dotnet test --no-build`.
- **Full suite.**
  - Run it serialized: `-- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1`.
  - **Check the test COUNT** against §5.4. A stale DLL can pass.
  - Node: run `node --test tests/js/` and check its count too.
- **resx.**
  - Grep for every key before adding it. Add each key to BOTH `Resources/SharedResources.resx` and `SharedResources.he-IL.resx`.
  - Hebrew "Company" = **דסק**.
  - On a merge conflict keep both sides. Never `tail` the git merge output.
- **Security rules.**
  - Every `IgnoreQueryFilters()` gets a `// SECURITY-AUDITED:` comment.
  - Every POST that takes ids re-checks scope (IDOR).
  - Colours must be strict `#RRGGBB`, through `Services/ColorUtilities.cs` `SanitizeHexColor`.
  - No native `alert()`: use `window.FeedbackModal.show()` / `Toast`.
- **Text contrast.** Follow memory `css_text_contrast_rules.md`. Every coloured surface sets its own text colour.
- **Protected files.**
  - `wwwroot/css/calendar.css` and `wwwroot/css/components.css` need the owner's OK to edit. **This plan edits neither.**
  - All new CSS goes in a new file, `wwwroot/css/shift-type-colors.css`.
- **Switch-off byte pins** must stay green without being re-captured: `CalendarGridSwitchOffPinTests`, `LegacyNote*SwitchOffPinTests`, `OnCallSwitchOffPinTests`, `ShiftsDeskHideSwitchOffPinTests`.
  - New markup appears ONLY for new data (a coloured custom type, or a hidden tab).
  - So the pinned fixtures render byte-identically.
- **Database.**
  - Migrations are additive only, and none are needed in this plan.
  - Grants are append-only, and none are needed in this plan.
  - The test password lives only in env `SM_TEST_PWD`.
- **Browser checks.**
  - Run on lanes `tests/e2e/notes-excel/run_isolated.ps1 -Lane N` with N = 2..5 (ports 5198..5195). Lane 1 (5199) is the owner's playtest: do not touch it.
  - Never touch :5000 or its `app.db`.
  - Seeded data come from `pt_kit.py`: a read-only snapshot of lane 1, then `set-logins` on the chosen lane only.

---

## 1. Group A — colours for custom shift types (solid fill + live preview)

### A.1 Requirements (owner decisions 2026-12-16)

- **R-A1 Who.** A **custom** shift type (desk, molecule or area scope) can carry a colour.
  - It is set in Blueprints **at creation** by whoever may create that shift type: `CreateShiftTypes` plus the same scope check as `OnPostCreateShiftTypeAsync`.
  - **Editing it later** uses `EditShiftTypes` through `CheckEditGrantForShiftTypeAsync`, the same gate as the rename dialog.
- **R-A2 Look (OD-1 = solid fill).** The shift's cells and chips are painted with a solid background in the chosen colour.
  - All text inside must stay fully readable, in light AND dark mode, for ANY colour, in every state.
  - "All text" means: name, time, assignee names, badges, icons and note markers.
- **R-A3 Preview.** Blueprints CREATE and EDIT both show a LIVE preview that updates while the colour input changes.
  - It shows a sample cell and chip with the shift's actual name (EN/HE as typed) on the fill, in the computed text colour, in BOTH light and dark.
  - It shows a contrast readout.
  - It warns when the colour is very close to the page background.
  - It has a "no colour" option that keeps today's look.
  - The preview JS mirrors the server rule, and a parity test proves it.
- **R-A4 Palette (OD-2 = yes).** The Area palette keeps colouring only the predetermined shifts. Its two bugs are fixed: dark mode, and Month/Week/Day.
- **R-A5** No migration and no grant. The switch-off pins stay byte-identical.

### A.2 Verified current state

**Storage.**
- `Models/ShiftType.cs:151` `public string? RowColor { get; set; }` already exists (column since migration `20260205201420_AddExcelCalendarTables`), so **no migration** is needed.
- Writers today: `Data/SeedData/TechShiftTypeSeed.cs` (:32,:45,:58,:71,:85,:100,:165,:179), `Services/HomeMaterialiserService.cs:164` and `Services/HomeTypeService.cs:481` (`#F8E7B1` for HOME rows). No UI writes it.

**"Custom" in the code** = `Key` starts with `"CUSTOM_"`:
- the badge at `Pages/Owner/_ShiftTypeRow.cshtml:80`, and the display-name helper at `Models/ShiftType.cs:137` (`StringComparison.OrdinalIgnoreCase`);
- Blueprints builds `"CUSTOM_" + Regex.Replace(NewShiftNameEn …)` at `Pages/Owner/Blueprints.cshtml.cs:399-409`;
- the second create path, the Schedule Table "new custom type", is `Pages/Calendar/Table.cshtml.cs:1881-1945`. It builds `CUSTOM_{8 hex}` at :1916 with `CompanyId`, `MoleculeId` (as posted) and `JobTypeId`, and **no RowColor** (:1918-1927).
  - Outside molecule mode the page posts `moleculeId: null` (`Table.cshtml:2061`). The type then has the default `Scope = Molecule` (`ShiftType.cs:47`) and `MoleculeId = null`.
  - Blueprints lists only `MoleculeId == Selected`, Area-scope or Company-scope types (`Blueprints.cshtml.cs:198-201`). `ShiftTypeEditPolicy.cs:40-41` requires `MoleculeId.HasValue` for Molecule scope.
  - **So such a type is neither listed nor editable in Blueprints today.** That is a pre-existing limit, which this plan documents rather than changes.

**Blueprints create.**
- `Pages/Owner/Blueprints.cshtml.cs:355-465`: grant check :376-397, entity :413-426, save via `_concurrencyService.SaveWithConcurrencyHandlingAsync` :429, cache invalidation :438-442, audit `ShiftTypeCreated` :451-453.
- Bind properties :91-99 (`NewShiftNameEn`, `NewShiftNameHe`, `NewShiftStart` default 09:00, `NewShiftEnd` default 17:00, scope/molecule/job type/company). `NewCategoryColor` :106 is the precedent for a colour field.
- Form `Pages/Owner/Blueprints.cshtml:89-166`:
  - grid :92-160: NameEn :94-96, NameHe :100-102 (`dir="rtl"`), Start :106-107, End :111-112, Scope :116-127, Molecule :132-140, JobType :143-151, Company :153-158;
  - submit :162-164.
- The script is inline in `@section Scripts` (:477-478).
- Safer precedent for localized JS strings: `@Html.Raw(Json.Serialize(Localizer["..."].Value))` (`Pages/Admin/Organization/ChoreTemplates/Index.cshtml:377`).

**Blueprints edit precedents.**
- `OnPostUpdateShiftTimesAsync` :531-568 is the template: `FindAsync`, then `CheckEditGrantForShiftTypeAsync` → 403 JSON, then keep the previous value, concurrency save, `InvalidateCachesForShiftType` :1025-1033, and the audit row `ShiftTypeRetimed`.
- `CheckEditGrantForShiftTypeAsync` :1014-1018 calls `Services/ShiftTypeEditPolicy.cs:35-77` `CanEditAsync` (EditShiftTypes scoped by Area/Molecule/Company, plus the job-type step).
- Modals: Edit Name `Blueprints.cshtml:323-354`, Edit Time :382-408.
- JS `saveShiftTimes` :689-725: fetch :700, `RequestVerificationToken` header :704, `FeedbackModal`.
- Row partial `_ShiftTypeRow.cshtml`:
  - `<tr data-shift-id …>` :11; name cell :12-37 (`<strong>@Model.LocalizedName</strong>` :15); actions :162-215; edit-time button :185-191.
  - Markup tests check this partial by substring, so a new button must NOT reuse `edit-name-btn`, `btn-danger` or `data-name-*`.

**Painting today.**
- **By Shift.**
  - `Pages/Calendar/Shifts.cshtml.cs:684-689` sets `ExcelCalendarRow.Color = shiftType.RowColor`.
  - `_CalendarRow.cshtml:23-30` writes `--row-color: #hex` on the `<tr>` (:113-116). **Nothing in `wwwroot` reads it.**
  - The comment at :26-29 requires the style string combinations to stay byte-identical.
  - By Shift chips are built at `Shifts.cshtml.cs:1408-1431`, with no Role.
- **By Person.** `Shifts.cshtml.cs:1534-1540` sets `Role = ShiftType.RowColor`.
  - `_CalendarRow.cshtml:236-237` turns a hex Role into `style="--_role-color: #hex"` (`ExcelCalendarChipStyle.cs:42-48`) plus `data-role-color`.
  - `calendar.css:4506` draws a 3px inline-start edge from it.
- **Chip markup** (`_CalendarRow.cshtml:338-446`). Chips are DIRECT children of `.excel-calendar__cell-content` (:227).
  - Home branch :353-375: icon, label, time, note, remove button.
  - Two-cube trainee branch :376-411: `.excel-calendar__worker-cube` (name, note, remove) and `.excel-calendar__trainee-cube` (medal badge, trainee name, trainee-remove).
  - Plain branch :412-445: name, note, trainee badge, add-trainee, remove.
  - `@chipIndicator` is at :446. `chipClass` is built at :279-284.
  - The cell's other children are `.excel-calendar__note` (:455) and `.excel-calendar__badges` (:460-490).
- **Chip CSS.**
  - Base: `calendar.css:3327` (`background: var(--accent-soft)`). `.has-trainee` outer: transparent (:4469). Worker cube: accent-soft (:4488). Trainee cube: info-soft/info (:4492).
  - Remove buttons (:3346-3363) have an OPAQUE token background (`--danger-soft` #FDE8E8 / #3D2020; the rgba is only a fallback). `--danger` is not touched by the theme engine.
  - The add-trainee button (:3373-3389) is TRANSLUCENT (`color-mix(in srgb, var(--primary) 14%, transparent)`). Its text is `var(--primary)`, which the theme engine replaces with the user's preset.
    - Per the reviewer (presets in `theme-picker.js:13-22`), primary on surface fails 4.5 : 1 for 4 of the 8 presets in light mode and 4 of 8 in dark mode.
    - So its colour cannot be kept on a new background.
  - Hover rules: :3365 and :3391.
  - `.chip-home` (:4744) and `.chip-commitment` (:4807) use `!important`.
  - The note text is muted (:4597).
  - `.is-friend` uses an inset box-shadow (site.css:7346).
- **Cell states.**
  - `--today` (:3301): border + rgba bg on the cell.
  - `--past` (:3306): `opacity:.5; filter:grayscale(40%)` on the whole cell.
  - With annotations on, `calendar-annotations.css:613-622` moves the dimming to the cell's children, including `.excel-calendar__cell-content`. That selector is (0,6,0).
  - `--readonly` (:3312): cursor only.
  - Draft mode is only a page outline (`calendar.css:2613`).
  - Busy elsewhere: `Shifts.cshtml:579-583` sets `opacity:.45; filter:grayscale(.75); pointer-events:none` on the chip.
  - There is no weekend class.
- **Row label.** `calendar.css:3145` (sticky, `background: var(--surface)`).
  - Dark `td { color: var(--text) }` at site.css:6868 / :7091 is (0,2,1).
  - Sublabel muted (:4588). `.company-badge` has its own surface (:3167/:3182).
  - The row-reorder grip is injected by JS as the td's FIRST child (`wwwroot/js/calendar-row-reorder.js:175-186`), so it is not in the markup. Its style is `calendar.css:4841-4846`: `color: var(--text-muted)`, `opacity: 0`, and `.7` on `tr[data-row-id]:hover` / focus, which is (0,3,1).
- **My Desk / Team.**
  - `Services/OverviewCalendarBuilder.cs`: `OverviewShiftItem` :261-267, load :289-299, add :331/:342-344, chip :449-461 with `Role = "shift"`.
  - The chip is blue only under `.overview-calendar` (`calendar.css:4675-4697`).
- **Month / Week / Day.**
  - `ColorClass = $"shift-{Key.ToLowerInvariant()}"` at `Month.cshtml.cs:351,373`, `Week.cshtml.cs:268,289` and `Day.cshtml.cs:243,264`. It is rendered at `Month.cshtml:306,367`, `Week.cshtml:242,292` and `Day.cshtml:163`.
  - Page styles: `.calendar-item{background:var(--bg); border:2px solid var(--border)}` (Month.cshtml:786-795, Week :501-523), and `.day-item` (Day :342-369).
  - `.personal` is a gradient + `border-color: var(--primary)` (Month :803-808). `.other` has `opacity:.7` (Month :811-813).
  - **The day ANCESTORS are dimmed too.** These rules sit on the cell or column, not on the item, so opacity on the item cannot undo them:
    - `site.css:798-801` `.calendar-cell.other-month {opacity:.6}`, and :.8 on hover;
    - `site.css:810-815` `.calendar-cell.past-date {opacity:.55; filter:grayscale(.3)}`;
    - the v2 versions `site.css:4095-4110` (`[data-ui-version="v2"]` past .6 (hover .8), other-month .4 (hover .6)); Month and Week render `data-ui-version="v2"` (`Month.cshtml:27`, `Week.cshtml:27`);
    - `calendar.css:1037` `.week-column.past-date {opacity:.7}`.
  - The classes are set at `Month.cshtml:282-286` and `Week.cshtml:215-219`. Month loads items for all 42 grid days (`Month.cshtml.cs:216-231`), so other-month cells hold items too.
  - Day has no dimmed ancestor.
  - Item children: `item-header/-icon/-title/-assignee/-time/-staffing/-manage-link/-main/-details/-description`, `detail-label/-value`, `manage-icon`, `trainee-badge`, `btn-delete-item`, `item-actions`.
- **Theme tokens** (`wwwroot/css/tokens.css`):
  - light: `--surface #FFFFFF` :32, `--text #1A1F2B` :39;
  - dark `:root[data-theme="dark"]` :146: `--surface #1A2332` :163, `--text #E8EDF5` :170;
  - prefers-dark :553-554 (`--surface` :571, `--text` :578).
  - `wwwroot/js/theme-engine.js:88-103` overrides `--primary`, `--primary-contrast`, `--accent-soft`, `--info`, `--info-soft` (and their -hover/-rgb) with `!important` from the user's theme colour. **It never touches `--surface` or `--text`.** The solid fill therefore uses only our own variables plus `--surface`/`--text`.
- **Existing JS helper.** `wwwroot/js/calendar-quick-entry.js:156-165` `readableTextOn` returns `#111`/`#fff` (threshold 0.179). Its worst case is only **4.12 : 1** (at `#687597`), so it is **not reused** and stays untouched. `tests/js/fx-final-client-minors.test.js:116-148` pins it.
- **Area palette.**
  - `_Layout.cshtml:131-156` emits `<style id="area-palette-override">:root{…}` at (0,1,0) after site.css (:130), from values validated before storage but NOT re-sanitized at render.
  - **Bug 1:** the dark blocks (0,2,0) win, so the palette is ignored in dark mode.
  - **Bug 2 (corrected finding):** `components.css:1938-1956` `.shift-morning/-middle/-noon/-night` (0,1,0) lose to the page `.calendar-item{border; background}` rules, which come later. So **in English no palette colour reaches Month/Week/Day items**. In Hebrew only the edge shows (`rtl.css:393-442` (0,2,0)), and not on `.personal` items. There is no `.shift-afternoon` rule at all.
  - **Dark-mode text uses of palette colours** (they would follow the palette once bug 1 is fixed):
    - site.css:7308-7311 `:root[data-theme="dark"] .rank-badge.officer {color: var(--shift-morning)}`;
    - calendar.css:3481-3484 `.excel-calendar__badge--onduty {color: var(--shift-hakam)}`;
    - components.css:2337-2340 `.busy-badge--home/--chore/--onduty/--vacation {color: var(--shift-home|--chore|--shift-hakam|--vacation) !important}`;
    - justice.css:173-176 `[data-theme="dark"] .drill-chip-branch {color: var(--chore) !important}`, :458-461 `[data-theme="dark"] .drill-menu-item.dm-molecule`, and :507 `.ab-period-pill-b {color: var(--onduty) !important}`.
  - Every palette colour has `-soft` and `-text` partner tokens (tokens.css :85-129, dark :216-260, prefers-dark :624-666). The palette does NOT override the partners.
  - Palette colours are also used as BACKGROUNDS whose text is not a partner token. Examples: `justice.css:298` `.wt-pill--shifts.active {background: var(--shift-night); color: var(--primary-contrast)}`, and the My Desk legend dot `Overview.cshtml:587-590`.
    - In dark mode these will now follow the palette.
    - `.wt-pill--chores.active` and the drill hover rules pair `--chore` with `--chore-text`, which are BOTH `#F4D35E` in dark mode today. That is a pre-existing invisible-text bug that this plan neither causes nor fixes. It belongs to the Justice redesign.
- **print.css** sets `print-color-adjust: exact !important` on `html, body` (:22-25), and the property inherits. It also draws a black 4pt `::before` "mine" bar at physical `left` on `.calendar-item.personal` / `.day-item.personal` (:1331-1340).
- **Sanitizers.**
  - `ColorUtilities.SanitizeHexColor` (`Services/ColorUtilities.cs:18-23`) trims, then strictly matches `^#[0-9A-Fa-f]{6}$`.
  - `ViewComponents/StoredColorStyle.Declaration(prop, color)` returns `"{prop}: #HEX"` (no semicolon) or null.
  - `ExcelCalendarChipStyle.SafeRoleColorStyle/Attribute`.
- **Legends today.** On-Call `OnCall.cshtml:200-208` + `_OnCallLegendItem.cshtml`; Chores `Chores.cshtml:227`; My Desk `Overview.cshtml:147-159`. The Shifts toolbar has none (Just-mine group :191-200, Draft :202). Team has a `cal-toolbar` (:35-36) and no legend.
- **Guards in tests.**
  - `StoredColorRazorGuardTests` (Razor writing a stored colour into a CSS context without a sanitizer). **Its member regex (:58-59) only knows `Color|RowColor|TabColor`.** The new members (`ColorHex`, `TypeColor`, `TypeFill`, `TypeText`) would be invisible to it, so A1 widens it (§5.2).
  - `CalendarGridSwitchOffPinTests`: its fixture row `shift-100` has `Color = "#3b82f6"`, so new markup keys on a NEW property, never on `Color`.
  - `IOverviewCalendarBuilder.BuildAsync` is Moq-set-up in `OverviewLegacyNoteAttributeTests.cs:59` and Strict-mocked in `TeamCrossDeskProjectionTests.cs:134`: do not change its signature.

### A.3 Design

#### A.3.1 The text-colour rule (server helper, JS mirror, parity)

**Server.** In `Services/ColorUtilities.cs`, next to `SanitizeHexColor`, add:
- `public static double RelativeLuminance(string hex)`: WCAG 2.x.
  - For each channel, c = v/255; c ≤ 0.03928 ? c/12.92 : ((c+0.055)/1.055)^2.4.
  - L = 0.2126 R + 0.7152 G + 0.0722 B.
- `public static double ContrastRatio(string a, string b)` = (Lmax+0.05)/(Lmin+0.05).
- `public static string? ReadableTextOn(string? hex)`. It returns `null` unless `SanitizeHexColor` accepts the value. Otherwise it returns **`"#000000"` when (L+0.05)/0.05 ≥ 1.05/(L+0.05)** (black gives at least as much contrast; ties go to black), else `"#FFFFFF"`.
  - Equivalent threshold: L ≥ √0.0525 − 0.05 = 0.179129.

**Guarantee.**
- With pure black and white, the two ratios multiply to 21. So the better one is always at least √21 = **4.5826 : 1**, for every one of the 16.7 million colours.
- The worst colours sit at L = 0.17913 (e.g. `#CF0DCC`, `#038901`, `#028904`).
- The fill and its text do not depend on the theme, so this holds in light and dark alike.

**`Services/ShiftTypeColors.cs` (new, static, pure):**
- `IsCustom(ShiftType t)` → `t.Key.StartsWith("CUSTOM_", StringComparison.OrdinalIgnoreCase)`.
- `CustomColor(ShiftType t)` → `IsCustom(t) ? ColorUtilities.SanitizeHexColor(t.RowColor)?.ToUpperInvariant() : null`.
- `TextOn(string? hex)` → `ColorUtilities.ReadableTextOn(hex)`.
- Every painting site keys off `CustomColor(...) != null`. So HOME, OFFLINE, Tech and the built-ins render byte-identically, whatever `RowColor` they carry.

**JS mirror (new `wwwroot/js/shift-type-colors.js`).** It uses the pattern of `wwwroot/js/sidebar-rules.js:14-15,105-117`: an IIFE with a pure `core` object, `module.exports = core` when `module` exists, and a DOM part only when `document` exists.
- `core` holds:
  - `isHexColor`;
  - `relativeLuminance`, `contrastRatio`;
  - `readableTextOn` (same formula, returns `"#000000"`/`"#FFFFFF"`/`null`);
  - `rgbDistance`;
  - `STAND_OUT_MIN_DISTANCE = 64`;
  - `previewState(hex, noColor, nameEn, nameHe, uiIsHebrew, timeText)`. It returns `{ colored, fill, text, ratio, ratioText, warnLight, warnDark, name }`, with `ratioText` = one decimal.
- The DOM part, `bindPreview(root)`, writes only `textContent` and CSS custom properties. It never uses `innerHTML`.
- No UI literal lives in the JS: every string comes from `data-*` attributes rendered by the partial.

**Parity.**
- One shared fixture, `tests/js/fixtures/shift-type-readable-text.json` (new folder; `tests/js/index.js` loads only `*.test.js`, so a fixture there is safe). It holds:
  1. the golden rows of §5.5.1;
  2. a 4096-character string of `b`/`w`, one per colour of the channel grid 0,17,…,255 (R-major, then G, then B);
  3. the **127** colours whose luminance lies within 2×10⁻⁶ of the threshold (61 below, 66 above). The nearest of all 16.7 million is `#CF0DCC`, at +6.0×10⁻⁹ (exhaustive search; re-checked by the test reviewer).
- Floating-point differences between C# `Math.Pow` and JS `Math.pow` are about 10⁻¹⁶, seven orders of magnitude below that gap. So parity cannot flip at the boundary, and no epsilon is needed.
- The xUnit test and the Node test assert the SAME file. The file is generated once from the C# helper, and its named rows are checked against the hand-computed table of this plan.

#### A.3.2 Storage, create and edit (Blueprints)

**Create.**
- New bind properties `NewShiftColor` (string?) and `NewShiftNoColor` (bool, default **true**: a new type is uncoloured unless the user opts in).
- After the key (:409): `RowColor = NewShiftNoColor ? null : ColorUtilities.SanitizeHexColor(NewShiftColor)?.ToUpperInvariant()`. An invalid value becomes null, the same rule as `ShiftCategoryService.cs:47`, and the type is still created.
- The `ShiftTypeCreated` description (:453) gains `colour {#HEX|none}`.
- No extra check: creation is gated by :376-397.
- **Form:** a full-width block after the grid (:160) holds:
  - a `<label>` + `<input type="color" asp-for="NewShiftColor" value="#3B82F6">`;
  - a checkbox `asp-for="NewShiftNoColor"` (`Blueprints_NoColor`, checked by default) that disables the picker while ticked;
  - the hint `Blueprints_ColorHint`;
  - the preview partial (A.3.3) with id prefix `create`.

**Edit.** New handler `OnPostUpdateShiftColorAsync([FromBody] UpdateShiftColorRequest request)` next to :531. The DTO `UpdateShiftColorRequest { int ShiftTypeId; string? Color; bool Clear; }` sits next to the DTOs at :1037-1069. It mirrors :531-568:
1. `FindAsync`. If not found → `{success:false}`.
2. `CheckEditGrantForShiftTypeAsync` → **403** JSON (`errorMessage`).
3. `!ShiftTypeColors.IsCustom(shiftType)` → **409** with `Blueprints_ColorOnlyCustom`. A crafted POST cannot colour a built-in.
4. `newColor = request.Clear ? null : SanitizeHexColor(request.Color)?.ToUpperInvariant()`. If `!Clear && newColor == null` → **400** with `Blueprints_InvalidColor`.
5. If the previous value equals the new one (ordinal, ignoring case) → `{success:true, changed:false}`, with no audit row.
6. Otherwise: concurrency save, `InvalidateCachesForShiftType`, then the audit row **`ShiftTypeColorChanged`**: `$"Changed the colour of shift type {await AuditLabelAsync(shiftType)} from {previous ?? "none"} to {newColor ?? "none"}."`

**Row partial `_ShiftTypeRow.cshtml`.**
- In the name cell (:15), a swatch `<span class="shift-type-swatch" style="@StoredColorStyle.Declaration("--type-fill", Model.ColorHex)"></span>` when `Model.ColorHex != null`.
- In the actions cell, after the edit-time button (:191), an **"Edit colour"** button `class="btn btn-sm btn-ghost edit-color-btn"`. It shows only when `Model.CanEdit && Model.IsCustom`, and carries:
  - `data-shift-id`;
  - `data-color="@Model.ColorHex"` (sanitized);
  - `data-display-name="@Model.LocalizedName"` (attribute-encoded);
  - `data-preview-time="@($"{start:HH\:mm}–{end:HH\:mm}")"`.
- `ShiftTypeRowViewModel` gains `ColorHex` (string?, already sanitized) and `IsCustom` (bool).

**Modal `editColorModal`.** A copy of the Edit Time modal (:382-408) that holds:
- the colour input `#editColorValue`;
- a "No colour" checkbox;
- the preview partial (id prefix `edit`);
- Save and Cancel.

JS `saveShiftColor()` follows :700: the same token header, `FeedbackModal` on error, and a page reload on success (as `saveShiftTimes` does).

**Schedule Table path.** A type made from the Schedule Table ("new custom type", `Table.cshtml.cs:1916`) starts **uncoloured**.
- **Made in molecule mode** (`MoleculeId` set): Blueprints lists it, and an editor can colour it. An A1 test covers this.
- **Made outside molecule mode** (`MoleculeId` null): Blueprints does not list it and the edit policy refuses it (A.2). It stays uncoloured. An A1 test pins this documented limit.
- Fixing that is out of scope: it would change which types Blueprints shows. The Help answer says exactly this.

#### A.3.3 Live preview (create and edit)

**New partial `Pages/Owner/_ShiftColorPreview.cshtml`**, with model `(string IdPrefix)`, used in the create form and in `editColorModal`:
- `<div class="shift-color-preview" role="group" aria-labelledby="{p}-pv-title">`, titled `Blueprints_ColorPreview`.
- Two panes, `.shift-color-preview__pane--light` and `--dark`, headed by the existing `ThemePicker_LightMode` ("Light" / "בהיר") and `ThemePicker_DarkMode` ("Dark" / "כהה").
- Each pane holds:
  - a **row-label sample** (`.shift-color-preview__label`: the shift name);
  - a **chip sample** (`.shift-color-preview__chip`: the sample person `Blueprints_ColorPreviewPerson` + the time).
- **Name.**
  - Hebrew UI: NameHe, else NameEn, else the placeholder `Blueprints_ColorPreviewNamePlaceholder`.
  - English UI: NameEn, else NameHe, else the placeholder.
  - Create reads the two name inputs live. Edit reads `data-display-name`.
  - The name element has `dir="auto"`, so a Hebrew name reads right-to-left inside an English page.
- **Time.** Create reads the Start/End inputs. Edit reads `data-preview-time`.
- **Readout** (`aria-live="polite"`, updated on `change`, not on every `input`): `<span>Blueprints_ColorPreviewTextIs</span> <strong data-role="text-name">Black|White</strong> · <span>Blueprints_ColorPreviewContrast</span> <bdi dir="ltr" data-role="ratio">5.3:1</bdi>`.
  - The ratio sits in a `<bdi dir="ltr">`, so "5.3:1" never reorders in Hebrew.
  - With "No colour" the readout shows `Blueprints_ColorPreviewNone`.
- **Warnings** (`role="status"`, hidden unless true): `Blueprints_ColorCloseToLight` when `rgbDistance(colour, #FFFFFF) < 64`, and `Blueprints_ColorCloseToDark` when `rgbDistance(colour, #1A2332) < 64`.
  - Luminance contrast is the wrong yardstick here: yellow on white is 1.07 : 1, yet plainly visible.
  - The warning never blocks saving.
- **No colour.** The picker is disabled and the panes show today's look: label on the surface, chip on accent-soft, theme text, no outline.
- **Pane colours** are literal variables, pinned to `tokens.css` by a test:
  - light: `--pv-surface #FFFFFF` (:32), `--pv-text #1A1F2B` (:39), `--pv-chip #D6E9F8` (:27), `--pv-border #CBD5E1` (:46);
  - dark: `#1A2332` (:163), `#E8EDF5` (:170), `#1A3040` (:158), `#3D4B5E` (:177).
  - Tokens are scoped to `:root`, so a nested `data-theme` would not work. This follows the precedent of `AreaPalette/Index.cshtml:125-130`.
- **Strings** reach the JS through `data-*` attributes on the preview root, rendered by `@Localizer[...]` (attribute-encoded). There is no string inside `<script>`.
- **Scripts.** `<script src="~/js/shift-type-colors.js" asp-append-version="true"></script>` is placed in `Blueprints.cshtml` `@section Scripts` BEFORE the inline script.
- **Same rule as the calendar.** The preview chip uses the same `--type-fill` / `--type-text` pair and the same `ReadableTextOn` rule (parity-tested). The browser check compares the preview's computed text colour with the painted chip's.

#### A.3.4 Painting: markers, values, CSS

All new CSS goes in **`wwwroot/css/shift-type-colors.css`**.
- A1 creates the file (preview + swatch rules) and links it in `_Layout.cshtml` with `asp-append-version="true"`.
- The link goes **after the `}` that closes `@if (__paletteOverride != null)` (:136-156) and before the print.css link (:157)**. Inside the `@if` it would load only for areas with a palette.
- WebOptimizer minifies `css/**/*.css` (`Program.cs:55-62`).
- Every rule is scoped to a marker that only new data emits.

| Surface | Server value (new properties) | Markup |
|---|---|---|
| Shifts By Shift row | `ExcelCalendarRow.TypeColor` = `ShiftTypeColors.CustomColor(shiftType)` and `TypeText` = `TextOn(TypeColor)`, set at `Shifts.cshtml.cs:688` | `_CalendarRow.cshtml:23-30`: only when `row.TypeColor != null`, `style = $"{Declaration("--row-color", row.TypeColor)}; {Declaration("--row-text", row.TypeText)}"`. The `rowStyle` combinations at :25 stay as written; uncoloured rows are byte-identical. The marker ` data-type-colored` is folded into ONE builder with the annotation anchors (comment :83): `rowTailAttributes = row.TypeColor == null ? rowAnchorAttributes : new HtmlContentBuilder().AppendHtml(" data-type-colored").AppendHtml(rowAnchorAttributes ?? HtmlString.Empty)`, written in place of `@rowAnchorAttributes` at :116 |
| Shifts By Shift chip | `ExcelCalendarAssignment.TypeFill` + `TypeText`, set at :1408-1431 from the row's type | `_CalendarRow.cshtml:279-284`: when `assignment.TypeFill != null && !IsHome && !IsCommitment`, `chipClass += " chip-type-colored"`; `assignStyle` (:237) becomes `(assignStyle.Length > 0 ? assignStyle + "; " : "") + Declaration("--type-fill", TypeFill) + "; " + Declaration("--type-text", TypeText)` |
| Shifts By Person chip | same, at :1534-1540; `Role` stays `RowColor` (unchanged behaviour) | same |
| My Desk + Team | `OverviewShiftItem` gains `TypeColor` (:261-267, filled at :331/:342-344); the chip at :449-461 uses `Role = TypeColor ?? "shift"` and sets `TypeFill`/`TypeText` | same chip markup; a hex Role no longer matches `[data-role-color="shift"]`, so the blue gives way to the type colour |
| Month / Week / Day | `CalendarItemViewModel` gains `TypeColor` + `TypeText`, set at the 6 `ColorClass` sites; `ColorClass += " shift-type-colored"` when set | `Month.cshtml:306,367`, `Week.cshtml:242,292`, `Day.cshtml:163`: `style="@itemTypeStyle"`, where `itemTypeStyle = item.TypeColor == null ? null : $"{Declaration("--type-fill", …)}; {Declaration("--type-text", …)}"`. Razor drops a null attribute, so uncoloured items are unchanged |

**Solid look (screen).** Every rule below is inside `@media screen`.
- **One colour declaration.** Each coloured surface declares `background: var(--stc-bg); color: var(--stc-ink)` exactly once. The solid and pale rules only set the two custom properties:
  - solid: `--stc-bg: var(--type-fill)` (or `var(--row-color)`), `--stc-ink: var(--type-text)` (or `var(--row-text)`);
  - pale: `--stc-bg: color-mix(in srgb, var(--type-fill) 30%, var(--surface))`, `--stc-ink: var(--text)`.
- Children that carry their own text colour get `color: var(--stc-ink)`.
- So a specificity slip can never pair a pale background with the solid ink.

| Surface / state | Background | Text | Minimum contrast | Rule notes |
|---|---|---|---|---|
| By Shift name cell | `var(--row-color)` | `var(--row-text)` | 4.58 | `.excel-calendar tr[data-type-colored] > .excel-calendar__row-label` (0,3,1) beats dark `td` (0,2,1). Text-only children get the ink. `.company-badge` keeps its own surface. The cell stays opaque (sticky) |
| Row-reorder grip (JS-injected first child of the name cell) | — | `var(--stc-ink)` | 4.58 when shown | `.excel-calendar tr[data-type-colored] > .excel-calendar__row-label > .excel-calendar__row-grip { color: var(--stc-ink) }`, and `tr[data-type-colored]:hover > … > .excel-calendar__row-grip, … :focus { opacity: 1 }` at (0,5,1), which beats `calendar.css:4845` (0,3,1). Hidden (opacity 0) when the row is not hovered, as today |
| Chip, plain | `var(--type-fill)` | `var(--type-text)` | 4.58 | `.excel-calendar .excel-calendar__assignment.chip-type-colored:not(.has-trainee)` (0,4,0). Children name, note, `chip-label`, `chip-time`, `chip-icon` get the ink |
| Chip, two-cube trainee | worker cube: fill; outer: transparent (unchanged); trainee cube: unchanged info-soft/info | ink only inside the worker cube | 4.58 | `….chip-type-colored.has-trainee .excel-calendar__worker-cube`. The ink rule is scoped so the trainee cube's children never get it |
| Chip buttons | remove / trainee-remove: unchanged (opaque `--danger-soft`); add-trainee: `var(--surface)` when not hovered | remove: unchanged `--danger`; add-trainee: `var(--text)` when not hovered (its `--primary` follows the user's theme preset and fails on surface for half the presets) | danger on danger-soft 6.41 (light) / 6.03 (dark); text on surface 16.47 / 13.43 | `.chip-type-colored .excel-calendar__add-trainee-btn:not(:hover)`; hover rules unchanged (the hover pair `--primary` / `--primary-contrast` is self-consistent, `calendar.css:3391-3394`) |
| Chip hover / focus | unchanged | unchanged | — | a 1px outline in `color-mix(in srgb, var(--stc-ink) 35%, transparent)` with `outline-offset:-1px`, 2px on hover, applied `:not(:focus-visible)`, so the focus ring wins. No filter, no background change. `outline` is used, not box-shadow, because `.is-friend` uses an inset box-shadow |
| Today / hover / read-only / draft cell | cell only | — | chip unaffected (its fill is opaque) | no rule needed |
| Past day (A.3.5) | pale: `color-mix(in srgb, var(--type-fill) 30%, var(--surface))` | `var(--text)` | light ≥ 7.81, dark ≥ 4.99 | `opacity:1; filter:none` on the coloured chip's path |
| Busy elsewhere | pale | `var(--text)` | same | `opacity:1; filter:none`, dashed outline; `pointer-events:none` stays |
| Month/Week/Day own item (`.personal`) and items with no owner class | `var(--type-fill) !important` (shorthand kills the `.personal` gradient) | `var(--type-text) !important` | 4.58 | the `.personal` primary border stays. Children `item-*`, `detail-*`, `manage-icon` get the ink `!important`; `.item-manage-link` is underlined; `.btn-delete-item` gets `background: var(--surface) !important; opacity: 1 !important` |
| Month/Week/Day others' item (`.other`) | pale `!important` | `var(--text) !important` | ≥ 4.99 | `opacity: 1 !important` replaces the .7 fade; pale vs solid still tells "mine" from "theirs" |
| Month past day, other-month day, Week past column (A.3.5) | pale | `var(--text)` | ≥ 4.99 | the dimmed ANCESTOR is restored with `:has()`, and its other children are re-dimmed |
| Legend entry | swatch drawn as a 6px BORDER in the colour, plus a 1px `var(--border-strong)` outline | theme text on the toolbar | theme text (unchanged) | border-drawn, so it prints. The container gets `role="group"` + `aria-label`. `.overview-calendar__legend:has(.shift-type-legend__item) { flex-wrap: wrap }` keeps several entries from overflowing on desktop (`Overview.cshtml:564-571` wraps only at ≤ 768px, :787) |
| HOME, commitment, built-in, uncoloured custom | unchanged | unchanged | — | never marked |

Dark mode is the same table. The fill and its text depend only on the colour. The pale state uses the theme's own `--surface`/`--text`, and its worst case was computed for each theme.

**Cascade guards.**
- The new rules beat every competing rule by specificity. They use `!important` only on Month/Week/Day, whose page `<style>` blocks load after `_Layout`.
- Two A2 CSS tests (§5.2) fail if a future `!important` colour or background rule on a chip, row label or item, or a new coloured child class, would break this.

**RTL.** Only logical properties are used (`border-inline-start`, `inset-inline-*`, `outline-offset`). The text colour applies equally to Hebrew. No `left`/`right` (a CSS test checks).

#### A.3.5 Faded states keep the text readable

Today these states fade the WHOLE chip (text included) with opacity and grayscale. For coloured shifts they show the **pale look** instead: 30% colour over the surface, with full-strength theme text.
- Light-mode worst case: black at 30% over `#FFFFFF`, against `#1A1F2B`, is **7.81 : 1**.
- Dark-mode worst case: white at 30% over `#1A2332`, against `#E8EDF5`, is **4.99 : 1**.
- `color-mix` in sRGB is linear per channel and luminance rises with every channel, so these corners are the true minima. A test also checks every colour on the grid.

- **Past day, annotations on.** The dimming sits on `.excel-calendar__cell-content` (calendar-annotations.css:619, (0,6,0)). The rules:
  1. `.excel-calendar[data-annotations-enabled] .excel-calendar__cell--past > .excel-calendar__cell-content:not(.cal-annot):not(.excel-calendar__add-btn):not(.cal-annot__edit):has(> .chip-type-colored) { opacity: 1; filter: none; }` — (0,8,0); the three `:not()` only lift the specificity.
  2. `… > .excel-calendar__cell-content:has(> .chip-type-colored) > :not(.chip-type-colored) { opacity: .5; filter: grayscale(40%); }` — uncoloured chips, notes and badges in the same cell keep today's fade.
- **Past day, annotations off** (the switch-off look).
  - `.excel-calendar:not([data-annotations-enabled]) .excel-calendar__cell--past:has(> .excel-calendar__cell-content > .chip-type-colored)` gets `opacity:1; filter:none; background: color-mix(in srgb, var(--surface-soft) 50%, var(--surface))` (the same mix as calendar-annotations.css:616).
  - Its other children get `.5` + grayscale, as in rule 2.
  - Its add button gets `filter: grayscale(40%) opacity(50%)`, mirroring calendar-annotations.css:628-629.
- **The pale fill** applies to:
  - `.excel-calendar .excel-calendar__cell--past .excel-calendar__assignment.chip-type-colored:not(.has-trainee)` and its two-cube twin `… .chip-type-colored.has-trainee .excel-calendar__worker-cube`;
  - `.excel-calendar .excel-calendar__assignment.chip-type-colored.is-busy-elsewhere:not(.has-trainee)` (and its worker cube). This one also gets `opacity: 1; filter: none` and a dashed outline.
  - These rules set only `--stc-bg` / `--stc-ink`. They are (0,5,0), so they beat the solid rule (0,4,0) whatever the source order, and they are written after it anyway.
  - A CSS test computes both specificities.
- **Month and Week.** The dimming sits on the day ANCESTOR (A.2), so an item rule cannot undo it. When a day holds a coloured item:
  - The ancestor is restored: `:is(.calendar-cell.past-date, .calendar-cell.other-month, .week-column.past-date):has(.shift-type-colored) { opacity: 1 !important; filter: none !important; }`. The `!important` is needed because the v2 and hover rules (up to (0,4,0)) and the page `<style>` blocks load after our file.
  - The ancestor's other content is re-dimmed to today's values: `.cell-date` and every `.calendar-item:not(.shift-type-colored)` inside it get the cell's own opacity (.55 + grayscale(.3) past; .6 other-month; .4 / .6 in v2; .7 Week past). The values are copied from A.2, and a CSS test pins them.
  - The coloured items inside these ancestors take the pale look.
- `:has()` is already used 31 times in the app's CSS (`calendar-annotations.css:189`, with the support note at :295). Browsers without it keep today's fade, which is a graceful fallback.

#### A.3.6 Print

Inside `@media print`, every coloured surface prints as **black text on white with a 4px coloured `border-inline-start`**:
- `--stc-ink:#000; color:#000 !important; background:#fff !important; opacity:1 !important; filter:none !important; outline:none !important; border-inline-start: 4px solid var(--type-fill, var(--row-color)) !important;`
- **Why:** print.css already turns the calendar pages black-on-white on purpose. It does force `print-color-adjust: exact` on `html, body` (:22-25), so fills would print in Chrome. But a browser or printer that ignores that would print white text on white paper, and borders always print. Contrast on paper is 21 : 1.
- **Month/Week/Day:** print.css's black-on-white `!important` rules stay. Our edge rule uses (0,3,0) selectors (`.calendar-item.shift-type-colored.personal`, `.other`, and the plain (0,2,0) form). They beat print.css:748-752, :847-850 and :1266-1269, which are (0,2,0) `!important` and load later.
- **Day items** keep their 6px edge (`components.css:1973-2000`).
- **The "mine" bar.** print.css's black 4pt `::before` bar (:1331-1340) stays, because it is the only "mine" marker on paper.
  - In LTR it sits just inside the coloured edge.
  - In Hebrew it is on the left while the coloured edge is on the right. That is a pre-existing physical-left rule; this plan accepts it and does not edit print.css.
- Our custom class names never match print.css's `[class*="shift-morning"]`… rules (:906-937).
- The legend swatch is a border, so it prints too.

#### A.3.7 Colour keys (legends)

- **Data.** `ExcelCalendarTableViewModel` gains `List<ShiftTypeLegendEntry> TypeColorLegend = new()`, with `record ShiftTypeLegendEntry(string Name, string Color)`.
- **Shifts.** The page fills it where it builds `CalendarData` (:710 By Shift, :860 By Person), from the drawn types that have a custom colour, with localized names (`localizedNames` :677-682). A desk-hidden type is not drawn, so it is not listed.
- **Overview and Team.** `OverviewCalendarBuilder` fills it on the view model it already returns, with the distinct coloured custom types of the period. Its signature is unchanged.
- **New partial `Pages/Calendar/_ShiftTypeLegendItem.cshtml`.** It renders `<span class="shift-type-legend__item"><span class="shift-type-legend__swatch" style="@StoredColorStyle.Declaration("--type-fill", Model.Color)" aria-hidden="true"></span>@Model.Name</span>`, and nothing when the colour is invalid.
- **Where it shows:**
  - Shifts: after the Just-mine group (:200), in `<div class="cal-toolbar__legend shift-type-legend" role="group" aria-label="@Localizer["Calendar_ShiftTypeLegend_Aria"]">`, only when the list is non-empty (ARIA does not allow naming a plain div, hence `role="group"`);
  - My Desk: inside the legend at `Overview.cshtml:147-159`;
  - Team: in the `cal-toolbar` row (:35-36), only when non-empty.
- Month/Week/Day get no legend: each item already shows the shift name.

#### A.3.8 Area palette fixes (inside batch A2; OD-2 = yes)

1. **Dark mode.** At `_Layout.cshtml:139`, change `:root {` to `:root, :root[data-theme="dark"], :root:not([data-theme="light"]) {`. The dark selectors are (0,2,0) and come after tokens.css, so they win.
   - Wrap every value at :140-152 in `ColorUtilities.SanitizeHexColor(...)` and test the sanitized value in each `@if`. This is defence in depth: today the values are validated only before storage.
2. **Dark-mode text pins.** Once the palette applies in dark mode, a palette colour tuned for light mode would become dark-mode TEXT in the nine places listed in A.2.
   - The new CSS file re-points each of them, in dark mode only (`:root[data-theme="dark"] …` and the prefers-dark form), to the colour's `-text` partner token. The palette never overrides the partners.
     - morning → `--shift-morning-text`;
     - hakam/onduty → `--shift-hakam-text`;
     - home → `--shift-home-text`;
     - chore → `--chore-text`;
     - vacation → `--vacation-text`.
   - Light mode is unchanged.
   - Visible change in dark mode: three badges get a slightly lighter, readable tint (busy-home `#C9A6DC`→`#D4B8E3`, on-duty `#E08A7D`→`#F2BDB5`, vacation `#9DC1DD`→`#B8D6E6`). The other pins are the same colour as today.
   - The three justice.css selectors are pinned from OUR file, so justice.css is not edited. The controller tells the Justice planner, because its redesign may rename those classes; a dead pin is harmless.
3. **Month/Week/Day edges.** Add these rules, inside `@media screen`:
   - `.calendar-item.shift-morning, .day-item.shift-morning { border-inline-start: 4px solid var(--shift-morning) !important; }`;
   - the same for `.shift-middle` and `.shift-afternoon` (both `--shift-afternoon`), `.shift-noon` (`var(--shift-noon, var(--warning))`) and `.shift-night`.
   - `.day-item` uses **6px**, keeping the Day view's thicker edge (`components.css:1973-2000`; `rtl.css:434-442`).
   - This makes the palette edge visible in English, in Hebrew, and on `.personal` items. There is no tint, so text contrast is unchanged.
4. **Palette colours used as backgrounds.** They follow the palette in dark mode after fix 1. A2 lists them all in a test (§5.2) with the text colour each is paired with.
   - A pair whose dark-mode contrast would fall below 4.5 : 1 for the token default gets a dark pin to the `-soft` partner, or is reported to the controller if it is in justice.css.
   - The known pre-existing `--chore` / `--chore-text` pair (both `#F4D35E` in dark mode) is reported, not fixed.

#### A.3.9 Not painted (by design)

- Chores "commitment" chips (neutral on purpose, `calendar.css:4807-4817`).
- HOME chips (`.chip-home`).
- `<option>` lists in the assign sheet.
- Home spine and My pages.
- The legacy Schedule Table page names (`Table.cshtml:1616-1629`).
- Whole empty day cells: only the name cell and the person boxes are painted, so the today/past/read-only/draft markers of the cell stay visible.

### A.4 Security

- **Create.** The existing grant and scope check (:376-397) covers the colour, and the value is sanitized.
- **Edit (IDOR).** The id comes from the body. The handler:
  - re-loads the row;
  - calls `CheckEditGrantForShiftTypeAsync`;
  - refuses non-custom types (409);
  - refuses non-`#RRGGBB` values (400).
  - CSRF: the JSON POST carries the `RequestVerificationToken` header, like `UpdateShiftTimes`.
- **Output.**
  - Every sink goes through `StoredColorStyle.Declaration` / `SanitizeHexColor`, including the palette values now re-sanitized at render.
  - `TypeText` is always one of two constants, but it goes through `Declaration` anyway.
  - Render tests feed the 20 `StoredColorPayloads.Invalid` values straight into the view models, to prove each sink re-sanitizes.
  - `StoredColorRazorGuardTests` must stay green without allow-list changes.
  - A1 **widens its member regex** (:58-59) to `Color|RowColor|TabColor|ColorHex|TypeColor|TypeFill|TypeText`, so a raw read of a new member in a CSS context fails the guard. None of these names exists in the code today (grepped), so the widening cannot break the current tree.
  - The 5 Month/Week/Day style sinks are full pages, so A2 checks them by source (§5.2 `ShiftTypeColorRazorSinkTests`).
- **Preview.** The name is set with `textContent` only. A Node source test forbids `innerHTML` in the new JS. A markup test renders a name holding `<img src=x onerror=…>` and checks that it stays encoded text.

### A.5 Localization (grep each key first; EN | HE)

| Key | EN | HE |
|---|---|---|
| `Blueprints_Color` | Color | צבע |
| `Blueprints_NoColor` | No color | ללא צבע |
| `Blueprints_ColorHint` | Only custom shift types can have a color. The text on it turns black or white automatically so it stays readable. Built-in shifts use the area palette. | רק לסוגי משמרת מותאמים אפשר לבחור צבע. צבע הטקסט עליו נבחר אוטומטית (שחור או לבן) כדי שיישאר קריא. משמרות מובנות נצבעות לפי פלטת האזור. |
| `Blueprints_EditColor` | Edit color | עריכת צבע |
| `Modal_EditShiftTypeColor` | Edit shift type color | עריכת צבע סוג משמרת |
| `Blueprints_ColorOnlyCustom` | Only custom shift types can be colored. | רק לסוגי משמרת מותאמים אפשר לבחור צבע. |
| `Blueprints_InvalidColor` | Choose a color. | נא לבחור צבע. |
| `Blueprints_ColorPreview` | Preview | תצוגה מקדימה |
| `Blueprints_ColorPreviewTextIs` | Text on this color: | צבע הטקסט על הצבע הזה: |
| `Blueprints_ColorPreviewContrast` | contrast | ניגודיות |
| `Blueprints_ColorTextBlack` | Black | שחור |
| `Blueprints_ColorTextWhite` | White | לבן |
| `Blueprints_ColorCloseToLight` | This color is very close to the page background in light mode, so the shift may not stand out. | הצבע קרוב מאוד לרקע העמוד במצב בהיר, ולכן המשמרת עלולה לא לבלוט. |
| `Blueprints_ColorCloseToDark` | This color is very close to the page background in dark mode, so the shift may not stand out. | הצבע קרוב מאוד לרקע העמוד במצב כהה, ולכן המשמרת עלולה לא לבלוט. |
| `Blueprints_ColorPreviewNone` | No color: the shift looks as it does today. | ללא צבע: המשמרת תיראה כמו היום. |
| `Blueprints_ColorPreviewNamePlaceholder` | Shift name | שם המשמרת |
| `Blueprints_ColorPreviewPerson` | Dana Cohen | דנה כהן |
| `Calendar_ShiftTypeLegend_Aria` | Shift type colors | צבעי סוגי משמרת |
| `AuditAction_ShiftTypeColorChanged` | Shift type color changed | צבע סוג משמרת שונה |
| `Help_FAQ_ShiftTypeColor_Q` | How do I give a custom shift its own color? | איך נותנים למשמרת מותאמת צבע משלה? |
| `Help_FAQ_ShiftTypeColor_A` | see A.6 | see A.6 |

The pane titles reuse `ThemePicker_LightMode` / `ThemePicker_DarkMode`.

### A.6 Help and docs

- **Help FAQ.** In `Help.cshtml`, insert it after `Help_FAQ_EditShiftTypeName` (:368-371).
  - The answer says:
    - the colour is set when creating the type in Blueprints (untick "No color", pick a colour; the preview shows it in light and dark mode);
    - it is changed later with "Edit color" (quote `Blueprints_EditColor`);
    - the text turns black or white automatically;
    - past days and other people's items show a paler shade;
    - on paper it prints as black text with a coloured edge;
    - built-in shifts use the area palette;
    - shifts made from the Schedule Table start without a colour. Those made in molecule mode can be coloured later in Blueprints; those made outside it cannot.
  - The Hebrew answer uses דסק for desk.
  - Add the stem to `HelpPagesContentTests` (topic list :61-63; UI-label pair `[InlineData("Help_FAQ_ShiftTypeColor_A", "Blueprints_EditColor")]` near :110).
- **Release notes** EN/HE in batch R, including one line on the existing data check (§7).

---

## 2. Group B — audit

### B.0 Verified infrastructure (shared by B1-B3)

- **Row.** `Models/AuditLog.cs`: `Details` is `string?` (:65) with no max length; `Description` is `string` (:60).
- **Indexes.** `Data/AppDbContext.cs:565-579`: (CompanyId,Timestamp), (CompanyId,UserId,Timestamp), (CompanyId,Action), (CompanyId,SubjectUserId,Timestamp), (CompanyId,EntityType,EntityId). The FK to Users and Companies is Restrict (:581-591).
- **Writer.** `Services/AuditLogService.cs`:
  - `AuditEntry` record :19-26;
  - `LogAsync` requires an authenticated user (:93-97);
  - actor lookup with `IgnoreQueryFilters` :140-143;
  - `CompanyId = entry.CompanyId ?? tenant` :169/:208;
  - **`PersistAsync` :240-272**: the row joins the caller's save when other work is pending, else it is saved at once; it is detached on failure;
  - `DescribeUnstorable` drops CompanyId ≤ 0 (:278-289);
  - everything is fail-open.
- **Helpers.**
  - `Services/AuditLogServiceExtensions.cs`: `TryLogCurrentUserAsync(user, entry)` :32-39; `TryLogUserActionAsync` :20; `TryLogApiKeyActionAsync` :47.
  - `ISystemAuditWriter` (`Services/SystemAuditWriter.cs:14-62`; it files under the lowest desk).
  - `AuditText` (`Services/AuditText.cs:20-101`; `Person`/`Entity`/`ShiftType` format `"{name} ({id})"`).
- **Viewers.**
  - `Pages/Admin/AuditLog.cshtml` and `Pages/Owner/Hub/AuditSearch.cshtml`. Labels come from `AuditAction_{Action}` / `AuditEntity_{EntityType}` (AuditLog.cshtml:114,126,190,199; AuditSearch.cshtml:503,515,580,582).
  - Details are rendered raw-encoded in `<pre class="details-pre">` (AuditLog.cshtml:226-231; AuditSearch.cshtml:614-619).
  - **`.details-pre { background: white }` has no text colour** (AuditLog.cshtml:63, AuditSearch.cshtml:304-313). It is unreadable in dark mode. B3 fixes it.
  - The CSV (`AuditLog.cshtml.cs:123-149`) has no Details column. REST `Controllers/Api/V1/AuditLogsController.cs:148` returns Details.
  - The shift-history popover `Pages/Api/Calendar/ShiftHistory.cshtml.cs:70-149` filters EntityType ∈ {ShiftAssignment, ShiftInstance, Chore, OnDuty}.
  - The personal export `Services/UserDataExportService.cs:194-209` exports `Description` only.
  - Archive: `Services/Housekeeping/MonthlyArchiver.cs:330` (`SELECT r.*`); `HousekeepingTable.cs:58` (R170).
- **Existing labels** (grepped). `AuditEntity_` exists for ShiftAssignment, ShiftInstance, ShiftType, Chore, OnDuty, OnDutyTypeConfig, Grant, AppUser, User, company, molecule and area. It is missing for every other catalog name (B1, C1 and B3 add them).
- **Registration.**
  - `Program.cs:147-161`: `AddSingleton<CompanyIdInterceptor>()` :148, `AddDbContext` :150, `.AddInterceptors(interceptor)` :156, `AppDbContextModelCacheKeyFactory.Register(opt)` :160.
  - `IAuditLogService` scoped :291; feature-flag service :314; `AddHttpContextAccessor` :131.
- **Pattern.** `Data/CompanyIdInterceptor.cs:16-136`: a singleton that creates a scope per save.
- **Flags.**
  - `Data/SeedData/FeatureFlagSeed.cs`: `F(...)` = seeded ON, idempotent by name; constants at :278.
  - `FeatureFlagService.IsEnabledAsync` caches for 1 minute (:25, :44-58).
  - Switch pattern: `Services/Annotations/AnnotationFeature.cs:16-19`.
- **Versions.** EF Core 9.0.9 (`ShiftManager.csproj:84`) on .NET 8. SQLite in WAL mode with `busy_timeout=5000` (`Program.cs:714-730`).
- **Tracked vs bulk writes.**
  - `ExecuteUpdate/ExecuteDelete` appears in **147 call sites in 13 files**. A SaveChanges interceptor cannot see these.
  - **The entity is `Grant`** (`AppDbContext.cs:180`), not `UserGrant`.
- **Hand-written bulk rows** exist at `ArchiveService.cs:210`, `ImportService.cs:407` and `PurgeService.cs:166`.
  - `DraftLifecycle.CommitAsync` (`Services/DraftLifecycle.cs:91-…`, explicit transaction :118) writes none.
  - It is called from `Chores.cshtml.cs:1161`, `OnCall.cshtml.cs:1021` and `Table.cshtml.cs:2102`.

### B1 — D27 coverage: hand-written rows (+ ADFS sign-ins)

**Goal.** Close the D27 list with readable, named rows (R168 keeps hand-written rows). B2 adds automatic before/after on top: the D27 entities are on the capture list (OD-3 = yes).

**Rules for every site:**
- The row goes **after** the successful service call: never on a refused or failed path, except sign-in failures.
- Use `TryLogCurrentUserAsync(User, new AuditEntry(...))`.
- A page that lacks the service gets **`IAuditLogService? auditLog = null` as the LAST constructor parameter**, so existing tests still compile (precedent `Login.cshtml.cs:52`).
- Names go through `AuditText.Entity(id, name)`. Guard: `AuditDescriptionsNoBareIdsSourceTests`.
- `CompanyId` is the tenant, except where noted.
- No free text, message body or e-mail content goes into Description or Details.

| Area (page, handler line) | Service write (load of "before") | Action(s) → EntityType | Description / Details |
|---|---|---|---|
| Programs `Pages/Owner/Programs.cshtml.cs` (already injects the service; placeholders `// Audit log` at :153, :226, :262, :314) | Create :91 → `ShiftProgramService.cs:45`; Update :171 → :151 (loaded :168); Delete :244 → :210 (soft; page loads :253); Generate :280 → `ApplyProgramToDateRangeAsync` :467 → `GenerateInstancesAsync` :235 | `ShiftProgramCreated` / `ShiftProgramUpdated` / `ShiftProgramDeleted` / `ShiftProgramGenerated` → `ShiftProgram` | Update: "changed: Name, Days…" (property names only). Generate: ONE row "Generated N shift instances from {program} for {from}..{to}" |
| Master programs `Pages/Owner/MasterPrograms.cshtml.cs` (injects, never calls) | Create :78 → `MasterProgramService.cs:49`; Update :104 → :147 (loaded :163); Delete :135 → :214 (page loads :142); Generate :163 → :239 | `MasterProgramCreated` / `Updated` / `Deleted` / `Generated` → `MasterProgram` | Generate: one row with counts |
| Home types `Pages/Admin/HomeTypes/Index.cshtml.cs` (no service) | Create :235, Edit :286 (`ht` loaded :288), Delete :321 (:323), ToggleActive :335, AssignUsers :351 → `HomeTypeService.cs:161`, UnassignUser :379, Generate :393 → :218, SaveOverride :455 → :427 | `HomeTypeCreated` / `HomeTypeUpdated` / `HomeTypeDeleted` / `HomeTypeActiveChanged` / `HomeTypeUsersAssigned` / `HomeTypeUserUnassigned` / `HomeTypeGenerated` / `HomeTypeOverrideSaved` → `HomeType` | CompanyId = `ht.CompanyId` (the molecule's first desk, :263-266). Assign: "Assigned N people", plus `SubjectUserId` when one person. Unassign: `SubjectUserId` |
| Duty rotation `Pages/Admin/DutyRotation/Index.cshtml.cs` (`Grant:ManageOnDuty`, no service) | Create :131, Update :170 (service loads :100), Delete :206, AddUser :222, RemoveUser :244, Reorder :266 → `DutyRotationService.cs` :36/:92/:119/:137/:177/:193 | `DutyRotationCreated` / `Updated` / `Deleted` / `DutyRotationMemberAdded` / `DutyRotationMemberRemoved` / `DutyRotationReordered` → `DutyRotation` | Member rows carry `SubjectUserId`. Reorder: "new order of N members" (no list) |
| Approval rules `Pages/Admin/Settings/ApprovalRules.cshtml.cs` (`Grant:SystemConfiguration`, no service) | Create :55 → `VacationApprovalService.CreateRuleAsync` :739; Update :92 → :754 (loaded :757); Delete :135 → :784 (:787) | `ApprovalRuleCreated` / `Updated` / `Deleted` → `VacationApprovalRule` | **Trap:** the page uses the CompanyId CLAIM (:159). Pass `CompanyId: rule.CompanyId` so the row lands on the rule's desk |
| Distribution lists `Pages/Calendar/ManageDistributionLists.cshtml.cs` (JSON, no service) | Create :131 → `DistributionListService.cs:85`; Update :137 → :124 (loaded with Members :126, diff :144-149); Delete :143 → :168 | `DistributionListCreated` / `Updated` / `Deleted` → `DistributionList` | Update: "+N / -M members" (counts). The grant re-check stays in the service (:188-189) |
| Announcements `Pages/Admin/Announcements.cshtml.cs` (no service) | Create :122 → `AnnouncementService.cs:72`; ToggleActive :169 (loaded :171); Delete :191 (:193) | `AnnouncementCreated` / `AnnouncementActiveChanged` / `AnnouncementDeleted` → `Announcement` | Title only, never `Content` (`Models/Announcement.cs:24,29`), via `AuditText.Entity` |
| E-mail templates `Pages/Owner/EmailTemplates.cshtml.cs` (`Grant:AdminAccess`, no service) | SaveTemplate :83 → `EmailTemplateService.cs:46` (existing :54); Reset :128; ApplyToAllCompanies :163 (loop :199-226, one save :228) | `EmailTemplateSaved` / `EmailTemplateReset` / `EmailTemplateAppliedToAllDesks` → `EmailTemplate` | Template TYPE only, never `CustomMessage` (`Models/EmailTemplateCustomization.cs:20,27`). Apply-to-all = **ONE** row "applied to N desks" |
| ADFS sign-in `Pages/Auth/GriffinCallback.cshtml.cs` (`[AllowAnonymous]`, no tenant, ctor :46-64) | Success: `SignInAsync` :249-256, uid parsed :263. Failures: :98-123 (empty/invalid token), :143-160 (exception), :162-233 (`authResult` failure; refusal page :209-229; signup redirect :182-206) | **reuse** `LoginSucceeded` / `LoginFailed` → `User` | Add `IAuditLogService? auditLog = null, ISystemAuditWriter? systemAudit = null` as the last ctor params. Success: `TryLogUserActionAsync(uid, new AuditEntry("LoginSucceeded","User",uid,$"Signed in with ADFS as {AuditText.Person(uid, name)}", SubjectUserId: uid, CompanyId: claim desk > 0 ? … : null))`. No account (bad token, not registered, exception): lowest desk via the system writer, as `Login.cshtml.cs:167-178` (D28): `"Failed ADFS sign-in for an unknown account"`, Details `FromIp={ip}`, **never** the token, e-mail or claims. Known user refused (if such a branch exists at :162-233): `"ADFS sign-in refused for {AuditText.Person(...)}: {reason code}"`. The per-request re-auth in `GriffinAuthenticationMiddleware` is NOT a sign-in and is not logged |

**Bypasses (not audited, by design).**
- The startup seeders: `Program.cs:1796-1858`, :1859-1884, :1903.
- `DutyRotationService.AssignNextAsync` (:230) and `GenerateAssignmentsAsync` (:509), which are never called.
- No REST v1 controller and no hosted job writes these areas.

**Localization.**
- One `AuditAction_<Action>` per new action: 34 actions (4 + 4 + 8 + 6 + 3 + 3 + 3 + 3).
- Plus `AuditEntity_` for `ShiftProgram`, `MasterProgram`, `HomeType`, `DutyRotation`, `VacationApprovalRule`, `DistributionList`, `Announcement` and `EmailTemplate`.
- EN and HE; the HE text must differ from the EN text.
- Example: `AuditAction_HomeTypeCreated` "Home type created" / "סוג בית נוצר".
- `AuditAction_ApprovalSettingsChanged` already exists. Keep each page's existing Hebrew noun (read its `*_PageTitle` key).

**Docs.** Release notes (B1 paragraph). No Help change.

### B2 — PT-26 core: automatic change capture

**Decided:**
- R168: automatic capture plus the hand-written rows.
- R172: Q22 = A (allow-list + redaction); Q23 = A (one row per Draft commit); Q1(b) = A (own flag `FF_AUDIT_CHANGE_CAPTURE`, seeded ON).
- OD-3 = yes: the D27 entities are on the list.

**Step 0: design note + spike (mandatory, before any product code).**
- Write `task-PT-26-design.md` (≤ 2 pages). It gets an Opus review, then the controller's go.
- Then run a throw-away **spike test**. A `SaveChangesInterceptor` adds a row and calls `SaveChangesAsync` again from `SavedChangesAsync`, under an AsyncLocal guard, on real SQLite (`SqliteDbContextFixture`).
  - Cases: implicit transaction; explicit `BeginTransactionAsync` + commit; explicit + rollback; `SaveWithConcurrencyHandlingAsync`.
  - Expected: it works, because EF 9 has already accepted changes before `SaveChangesCompleted`. **UNVERIFIED until the spike runs.**
- Fallback: a second `AppDbContext` on `Database.GetDbConnection()` with `Database.UseTransaction(current)`. **Never a separate connection**, because the SQLite single writer would block.
- If neither works: stop and ask the controller.

**Files (new):**
- `Data/AuditChangeCaptureInterceptor.cs`: a `SaveChangesInterceptor` singleton. Pending snapshots live in a `ConditionalWeakTable<DbContext, PendingCapture>`. It overrides the sync and async `SavingChanges` / `SavedChanges` / `SaveChangesFailed`.
- `Services/Audit/AuditCaptureCatalog.cs`: the allow-list, the per-entity rules and the redaction.
- `Services/Audit/AuditCaptureSwitch.cs`: `IAuditCaptureSwitch { bool IsOn }` (singleton), plus `AuditCaptureSwitchRefresher : BackgroundService`.
  - Every 30 s it reads `IFeatureFlagService.IsEnabledAsync(Flags.AuditChangeCapture)` (the global row) in its own scope. **No flag query ever runs inside a save.**
  - It starts ON.
  - **Each read is wrapped in try/catch.** On an exception (for example "database is locked") it keeps the last value and logs a Warning. In .NET 8 an unhandled `BackgroundService` exception stops the host by default.
  - A missing flag row counts as ON (the seeded default). Seeding inserts only missing names (`FeatureFlagSeed.cs:135-139`), so a re-seed never re-enables a flag the owner switched off.
- `Services/Audit/AuditBulkScope.cs`: `IAuditBulkScope` (scoped).
  - `Begin(string? summaryAction, string entityType, int? entityId, string description)` returns an `AuditBulkHandle : IAsyncDisposable` with `Complete()`.
  - It is ambient through `AsyncLocal`. `summaryAction == null` = **suppress-only**.
- `Services/Audit/AuditChangeDetails.cs`: the JSON writer/reader (`v:1`).

**Files (modified):**
- `Program.cs`:
  - `AddSingleton<AuditChangeCaptureInterceptor>()` next to :148;
  - `.AddInterceptors(interceptor, captureInterceptor)` at :156;
  - `AddSingleton<IAuditCaptureSwitch, AuditCaptureSwitch>()` + `AddHostedService<AuditCaptureSwitchRefresher>()` + `AddScoped<IAuditBulkScope, AuditBulkScope>()` near :291.
- `Data/SeedData/FeatureFlagSeed.cs`: the constant `AuditChangeCapture = "FF_AUDIT_CHANGE_CAPTURE"` next to :278, plus `F(Flags.AuditChangeCapture, "Records every saved change to important data in the audit log automatically (who, what, before/after). Off = only the hand-written audit rows. Kill switch if saving ever gets slow; takes effect within a minute.", now)`.

**When capture runs (all must hold):**
1. `IsOn`.
2. No AsyncLocal "writing audit" guard is set.
3. `IHttpContextAccessor.HttpContext?.User` is authenticated, with a numeric `NameIdentifier` or an API principal's `UserId` claim (`AuditLogServiceExtensions.cs:50`).

So **startup seeders, migrations, background jobs and the anonymous sign-in flow are never captured**. The 543-user dev seeder writes nothing.

**What is captured.**
- Entries of allow-listed CLR types in state Added, Modified or Deleted, read in `SavingChanges` after `DetectChanges`.
- Before = `OriginalValues`, after = `CurrentValues`. Scalar properties only (FK shadow properties included), no navigations.
- Modified: only properties whose original ≠ current. **A Modified entry with no captured property changed writes nothing.** Example: `AppUser.FailedLoginAttempts` on a sign-in is not in the AppUser list.
- **Bookkeeping properties are ignored** for "changed" and never stored:
  - `CreatedAt`, `UpdatedAt`, `CreatedBy`, `UpdatedBy`, `UpdatedByUserId`, `GrantedAt`, `JoinedAt`, `AddedAt`, `LastGeneratedAt`, `RowVersion`;
  - every property EF marks as a concurrency token (`IProperty.IsConcurrencyToken`, e.g. `ShiftInstance.cs:28`).
  - So a save that only bumps a timestamp or a stamp writes no row.
- Store-generated keys of Added entries are read in `SavedChanges` from the kept `EntityEntry`. Deleted entries keep their key values.
- The `changed` list and the before/after objects are in **ordinal property-name order**, so the output is the same on every run.

**Allow-list (45 types; OD-3 = yes):**
- `ShiftAssignment`, `ShiftInstance`, `ShiftType`, `ShiftCategory`, `ShiftGrouping`;
- `Chore`, `ChoreType`, `ChoreCategory`, `ChoreTemplate`;
- `OnDuty`, `OnDutyTypeConfig`; `TimeOffRequest`, `SwapRequest`;
- **`Grant`**, `RoleTemplate`, `RoleTemplateGrant`, `CompanyMembership`;
- `AppUser` (only `CompanyId, Role, RoleTemplateId, JobTypeId, IsActive, DisplayName, Email`);
- `Company`, `Molecule`, `Area`, `JobType`;
- `ShiftTab`, `ShiftTabCompany`, `ShiftTabShiftType`;
- `FeatureFlag`, `CompanySettings`, `MoleculeSettings`;
- `DeskHiddenShiftType`, `SidebarHideRule`, `SidebarHideRuleItem`;
- D27: `ShiftProgram`, `ProgramDay`, `MasterProgram`, `MasterProgramItem`, `HomeType`, `HomeTypeOverride`, `DutyRotation`, `DutyRotationEntry` (NOT `DutyRotationLog`), `VacationApprovalRule`, `MoleculeApprovalSettings`, `DistributionList`, `DistributionListMember`, `Announcement`, `EmailTemplateCustomization`.
- All of these exist (`AppDbContext.cs` DbSets :52-229).

Never captured: `AuditLog` itself; revisions, staging, telemetry, logs, preferences, column widths, row orders, feed tokens and API keys.

**Redaction.**
- Properties named `PasswordHash`, `PasswordSalt`, `KeyHash`, `PlainTextKey`, `EncryptedApiKey`, `Token` or `SecurityStamp`, or whose name ends with `Hash`, `Salt`, `Secret`, `Token`, `ApiKey` or `Password`, are written as `"<changed>"` in both before and after.
- **Do not** redact by `…Key`: `ShiftType.Key`, `NameKey` and `ApproverGrantKey` are not secrets.
- **Changed-only** (the text is never recorded): `Announcement.Content` (`Models/Announcement.cs:29`) and `EmailTemplateCustomization.CustomMessage` (`Models/EmailTemplateCustomization.cs:27`). `Announcement.Title` is recorded (≤ 200 chars).

**Row shape:**
- `Action = $"Auto:{EntityType}:{Added|Modified|Deleted}"`.
- `EntityType` = the catalog name, **reusing the hand-written strings**: `ShiftType`, `ShiftAssignment`, `ShiftInstance`, `Chore`, `OnDuty`, `Grant`, `AppUser`, lowercase `company`/`molecule`/`area`, and `EmailTemplate` for `EmailTemplateCustomization`.
- `EntityId` = the real int key. Composite-key links (`ShiftTabShiftType`, `ShiftTabCompany`) get null, with their keys in Details.
- `CompanyId` = the entity's own `CompanyId` when it is `IBelongsToCompany` and > 0, else the tenant. 0 means the row is dropped, with an error log.
- `SubjectUserId` = the entity's `UserId` when it has one; for `AppUser`, its own `Id`.
- Actor = the request user. It is read once per request (cached in `HttpContext.Items`) with `IgnoreQueryFilters` on the **same context**, plus a `// SECURITY-AUDITED:` comment. IP and User-Agent are copied as `AuditLogService.cs:163-165` does.
- `Description` = an English one-liner via `AuditText.Entity(id, name)`, e.g. `"ShiftType Night North (412) changed: RowColor"`. It never holds values.
- `Details` = `{"v":1,"op":"Modified","changed":["RowColor"],"before":{"RowColor":"#112233"},"after":{"RowColor":"#445566"}}`.
  - Strings ≤ 200 chars (else cut + `"…"`); `byte[]` → `"<binary>"`; DateTime as ISO-8601 UTC; enums by name; DateOnly/TimeOnly as ISO.
  - **Whole Details ≤ 4000 chars**: past that, drop values longest-first and set `"truncated":true`.

**Write path.**
- In `SavedChanges`, build the rows and add them to the same context. If an `AuditBulkScope` is active, count instead.
- **Cap per save: 200 captured entries.** A single unscoped save that touches more writes ONE row instead:
  - Action `Auto:Bulk`, EntityType `Multiple`, EntityId null;
  - Details in the same `counts` shape as the Draft summary;
  - Description "Saved N changes at once: …".
  - This keeps a tracked mass save (e.g. a deactivation that removes many tracked assignments) from writing thousands of rows.
- Counts across several `SaveChanges` calls inside one bulk scope are **summed** per entity and operation.
- The snapshot is cleared in `SavedChanges` AND `SaveChangesFailed`, so a retry by `SaveWithConcurrencyHandlingAsync` captures only what the retry saves.
- The bulk scope's AsyncLocal is restored on dispose, including after an exception.
- Then, under the guard, call `SaveChanges(Async)` once: one extra save per business save, in the same transaction. (EF may split a large insert into several commands, so the measurable rule is "one extra `SaveChanges`", not "one INSERT".)
- On failure: detach the rows, log an Error, never throw.
- Inside an explicit transaction the rows commit or roll back with it.
- In `SaveChangesFailed`: drop the snapshot.

**Interaction with the hand-written writer.**
- `PersistAsync` adds its row to the same context. `AuditLog` is excluded, so there is no recursion.
- Both rows appear (R168).

**Performance.**
- Per save that touches catalog entities: one actor lookup per request plus one extra `SaveChanges` (at most 200 rows, the B2 cap).
- Other saves: one `ChangeTracker.Entries()` pass.

### B3 — PT-26 bulk operations + viewer

**Bulk-scope callers.** Each site wraps its body in `await using var bulk = _bulkScope.Begin(...)` and calls `bulk.Complete()` after success. Dispose writes the summary row only when the scope completed and `summaryAction != null`.

| Site | Mode | Why |
|---|---|---|
| `Services/DraftLifecycle.cs:91` `CommitAsync` (declare the scope BEFORE `tx` at :118 so `tx` is disposed first; `Complete()` after the commit) | summary `DraftCommitted` → `DraftSession`, EntityId = session id, Details `{"v":1,"op":"Bulk","counts":{"ShiftAssignment":{"Added":3,"Deleted":1}}}`, Description "Committed draft {id} ({surface}): N changes" | Q23 = A |
| `Services/ShiftProgramService.cs:235` `GenerateInstancesAsync` (+ :467) | suppress-only | B1 writes `ShiftProgramGenerated` |
| `Services/MasterProgramService.cs:239` | suppress-only | B1 `MasterProgramGenerated` |
| `Services/HomeTypeService.cs:218` (generate) | suppress-only | B1 `HomeTypeGenerated` |
| `Services/HomeMaterialiserService.cs:27` `SyncMaterialisedHomeRowsAsync` | suppress-only | runs inside approvals that already write `TimeOffRequestApproved…` |
| `Services/ImportService.cs:270` | suppress-only | hand-written :407 |
| `Services/PurgeService.cs:80` | suppress-only | hand-written :166 |
| `Services/ArchiveService.cs` (create path near :210) | suppress-only **only if it saves catalog entities** (read it; if it only reads, no scope) | hand-written :210 |

**Not wrapped:** `Pages/Admin/Users.cshtml.cs`, `Pages/Admin/Companies.cshtml.cs`, `Services/UserCompanyTransferService.cs` and `CompanyMoleculeTransferService.cs`. They are mostly `ExecuteDelete/Update`, which capture cannot see. This keeps `Users.cshtml.cs` out of the audit batches, which avoids a Justice conflict.

**Viewer.**
- **New `Services/AuditLabels.cs` (static):** `ActionLabel(IStringLocalizer, string action)` and `EntityLabel(...)`.
  - `Auto:{Entity}:{Op}` → `string.Format(L["AuditAuto_Label"], EntityLabel(entity), L[$"AuditAuto_{Op}"])`.
  - Other actions use the current lookup, falling back to the raw name.
  - It replaces the 8 inline lookups.
- **New partial `Pages/Shared/_AuditDetails.cshtml`:**
  - v1 JSON → an encoded `<table class="audit-change-table">` (Field / Before / After). `"<changed>"` shows as `AuditDetails_Redacted`. There is a `truncated` note, and the Bulk `counts` show as a small list.
  - Anything else → today's `<pre>`.
  - Used at AuditLog.cshtml:226-231 and AuditSearch.cshtml:614-619.
- **Dark-mode fix:** `.details-pre` gets `background: var(--surface-soft); color: var(--text);` on both pages. The new table uses tokens only.
- **Filter:** `Services/AuditLogFilter.cs` gets `hideAutomatic` (`!Action.StartsWith("Auto:")`).
  - A checkbox `AuditLog_HideAutomatic` on both pages; the CSV honours it. The default shows all.
  - An info line `AuditLog_AutoCaptureNote` on both pages.
- `Pages/Api/Calendar/ShiftHistory.cshtml.cs:70-76` adds `&& !al.Action.StartsWith("Auto:")`.
- REST and the personal export are unchanged.

**Localization (B3).**
- `AuditAuto_Label` "Automatic: {0} {1}" / "אוטומטי: {0} {1}"
- `AuditAuto_Added` "added" / "נוסף"; `AuditAuto_Modified` "changed" / "שונה"; `AuditAuto_Deleted` "removed" / "הוסר"
- `AuditAuto_BulkLabel` "Automatic: many changes in one save" / "אוטומטי: שינויים רבים בשמירה אחת" (the label of `Auto:Bulk`)
- `AuditDetails_Field` "Field" / "שדה"; `AuditDetails_Before` "Before" / "לפני"; `AuditDetails_After` "After" / "אחרי"
- `AuditDetails_Redacted` "(changed, value not recorded)" / "(שונה, הערך לא נשמר)"
- `AuditDetails_Truncated` "Some values were shortened." / "חלק מהערכים קוצרו."
- `AuditLog_HideAutomatic` "Hide automatic change records" / "הסתרת רישומי שינוי אוטומטיים"
- `AuditLog_AutoCaptureNote` "Changes made in bulk (bulk delete/update) are recorded only by their summary row." / "שינויים שנעשו בבת אחת (מחיקה או עדכון גורפים) נרשמים רק בשורת הסיכום שלהם."
- `AuditAction_DraftCommitted` "Draft committed" / "טיוטה פורסמה". Grep the Draft Mode Hebrew wording first and match it.
- **`AuditEntity_` for the 26 capture names that have no label today** (grepped):
  - DraftSession, ShiftCategory, ShiftGrouping, ChoreType, ChoreCategory, ChoreTemplate, TimeOffRequest, SwapRequest, RoleTemplate, RoleTemplateGrant, CompanyMembership, JobType, ShiftTabCompany, ShiftTabShiftType, FeatureFlag, CompanySettings, MoleculeSettings, DeskHiddenShiftType, SidebarHideRule, SidebarHideRuleItem;
  - ProgramDay, MasterProgramItem, HomeTypeOverride, DutyRotationEntry, MoleculeApprovalSettings, DistributionListMember.
  - B1 adds the other 8 D27 names, and C1 adds `ShiftTab`.

---

## 3. Group C — the 9 calendar-tab gaps (09 §7, re-verified at `59bdf44`)

**Files:**
- `Pages/Admin/Organization/Tabs/Index.cshtml.cs` (318 lines) and `Index.cshtml`;
- `Services/ShiftTabService.cs` (307 lines);
- `Services/ShiftCalendarQueries.cs` (158 lines);
- `Pages/Calendar/Shifts.cshtml.cs`;
- `Services/Annotations/CalendarAnchorValidator.cs`.

Every line reference in 09 still holds at this commit. The tests for each gap are in §5.2 and their fixtures in §5.5.4.

| # | Verified at | Minimal fix |
|---|---|---|
| 1 Area-wide types of another molecule cannot be put on a tab | editor list `Index.cshtml.cs:137-140` (`st.MoleculeId == MoleculeId`); save guard `ShiftTabService.cs:187-189`; calendar universe `ShiftCalendarQueries.cs:28-38` + `ShiftTypesOfMolecule` :50-59 | Editor: `ShiftCalendarQueries.ShiftTypesForCalendar(_db.ShiftTypes.IgnoreQueryFilters(), MoleculeId.Value, molecule.AreaId, JobTypeId)` (`molecule` is loaded at :108). Service: the same universe for the validity count (load `AreaId` of `tab.MoleculeId` with `IgnoreQueryFilters`, `// SECURITY-AUDITED:` molecule-scoped). Security: the set grows only by the area-wide types of the molecule's OWN area, which the calendar already draws as rows; another area's type is still refused. Known limit, unchanged: `ShiftCalendarQueries.AssignmentsForCalendar` (:130-141) reads assignments only where `ShiftType.MoleculeId == moleculeId`, so the people of an area type of ANOTHER molecule do not appear in By Person (`CalendarAnchorValidatorTests:442`). The Help answer says so. **Existing test changed on purpose:** `ShiftTabServiceTests.cs:195` asserts that area type 300 (`AreaId = 1`, the molecule's own area) is refused; the refusal case moves to a type with `AreaId = 2`, and the acceptance case for area 1 is added |
| 2 Coverage warning lists always-on rows | `Index.cshtml.cs:166-167` + `ComputeUncovered` :171-179; always-on rule `ShiftTabService.cs:242-243` | New `ShiftCalendarQueries.IsOnEveryTab(int? calendarJobTypeId, int? typeJobTypeId, string key)` = `(calendarJobTypeId.HasValue && typeJobTypeId == null) \|\| ShiftType.IsHomeKey(key) \|\| key == ShiftType.KEY_OFFLINE`. Use it at :242-243 (pure refactor) and filter those ids out before `ComputeUncovered` |
| 3 Ticking always-on rows does nothing | checklist `Index.cshtml:247-259` | Render always-on types as `disabled` checkboxes, checked as stored, with the note `Tabs_AlwaysOnNote`. Update rule, with R = ticked regular ids, SR = stored regular ids, SA = stored always-on ids: (a) R non-empty → save R ∪ SA; (b) R empty and SR non-empty → save ∅ ("show all"); (c) R empty and SR empty → save SA unchanged. Create saves R. Always-on ids in the POST are ignored and recomputed server-side |
| 4 No reorder / no temporary hide | `ShiftTab.SortOrder`/`IsActive` (`Models/ShiftTab.cs:27-28`); the strip reads `includeInactive:false` (`ShiftTabService.cs:39-45`, `Shifts.cshtml.cs:293`); remembered tab falls back to All (`Shifts.cshtml.cs:453-465`); annotations treat inactive tabs as read-only (`Services/Annotations/CalendarLookup.cs:65-75`, `CalendarAnnotationService.cs:57-76`); day notes of the tab still show on All (`Models/CalendarDayNote.cs:31-33`) | `IShiftTabService.MoveAsync(int tabId, int delta)` first normalises the tabs of the same (molecule, job type) to 0..n-1, ties broken by Id. The job type may be null (Tech), and inactive tabs are included. It then swaps `SortOrder` with the neighbour. A no-op (first −1, last +1) writes nothing, announces nothing and logs no audit row; the same applies to hiding a hidden tab. `SetActiveAsync(int tabId, bool active)`. Both call `AnnounceAsync` (:28-31). Page handlers `OnPostMoveAsync(int tabId, int delta)` (delta ∈ {-1,+1}, else 400) and `OnPostSetActiveAsync(int tabId, bool active)`, each with `IsUserAuthorizedForMoleculeAsync(tab.MoleculeId)` (IDOR, as :251) and an audit row `ShiftTabMoved` / `ShiftTabHidden` / `ShiftTabShown`. UI: ◀ ▶ buttons (logical; in RTL "earlier" points right) and Hide/Show per row; a hidden tab row is greyed with the badge `Tabs_HiddenBadge` and its preview pill dimmed. The Moq-only fakes of `IShiftTabService` (7 test files) are unaffected by new members |
| 5 By Person roster vs picker priority disagree for multi-desk people | roster `Shifts.cshtml.cs:796-807` → `ShiftCalendarQueries.IsOnTabRoster` :151-156 (home desk only); picker `ShiftTabService.cs:257-276` (home desk OR non-deleted membership); validator `CalendarAnchorValidator.cs:180-206` | Align the roster with the picker: overload `IsOnTabRoster(IReadOnlySet<int> tabCompanyIds, int homeDeskId, IReadOnlySet<int> memberDeskIds, bool hasCrossOverRow)` = `tabCompanyIds.Count == 0 \|\| tabCompanyIds.Contains(homeDeskId) \|\| tabCompanyIds.Overlaps(memberDeskIds) \|\| hasCrossOverRow`. The page loads memberships for the roster ids once (`CompanyMemberships.IgnoreQueryFilters().Where(!IsDeleted && userIds)`, SECURITY-AUDITED); the validator loads them for the subject. Only people already on the molecule roster can appear |
| 6 Own molecule always manageable | `Index.cshtml.cs:88-92`, `:290-299` | **No change (owner confirmed keep, OD-4).** A guard test pins this behaviour (§5.5.4) |
| 7 Delete confirmation names only day notes | `OnGetCheckTabUsageAsync` `Index.cshtml.cs:261-275`; resx `Tabs_DeleteConfirm` (en :16285, he :16245) | Count `CalendarFreeTexts` (non-empty `Text`) + `CalendarCellNotes` with `TabId == tabId` (no query filter on these: `CalendarFreeText.cs:11-14`). When > 0, append `Tabs_DeleteConfirmNotes`: "{0} calendar note(s) written on this tab stay, read-only, on the All view." / "{0} הערות לוח שנכתבו בלשונית זו יישארו, לקריאה בלבד, בתצוגת הכל." |
| 8 Hebrew wording | he-IL `CalendarTab_OffTabWarning` :8770-8771 "מהחברות"; `Calendar_Tab_All` :8761-8762 "הכל"; `Tabs_CoverageWarning` :16248-16249 and `Tabs_PreviewHint` :16255-16256 "הכול" | `CalendarTab_OffTabWarning` → "משתמש זה אינו מהדסקים של לשונית זו." The two admin strings change to **"הכל"** (matching the pill, which is not touched) |
| 9 Same-named custom types look identical | names built at `Index.cshtml.cs:143-146` | Suffix: desk-scoped type (`CompanyId` set) → `"{name} — {desk LocalizedName}"` from `moleculeCompanies` (:130-134); area type of another molecule (after #1) → `"{name} — {L["ShiftScope_Area"]}"`. Applies to the checklist and the chips (`Index.cshtml:162-168`) |

**Batching:**
- **C1** = gaps 1, 2, 3, 4, 7, 8, 9, plus the gap 6 guard test.
- **C2** = gap 5. `Shifts.cshtml.cs` is a hot file (A2 + Justice), so C2 runs after A2.

**Localization (C1):**
- `Tabs_AlwaysOnNote` "Always shown on every tab" / "מוצג תמיד בכל הלשוניות"
- `Tabs_MoveEarlier` "Move earlier" / "הזזה למקום הקודם"
- `Tabs_MoveLater` "Move later" / "הזזה למקום הבא"
- These are not directional, because the arrow flips in RTL. `TabsHebrewWordingTests` pins the exact Hebrew of every C1 key.
- `Tabs_Hide` "Hide" / "הסתרה"; `Tabs_Show` "Show" / "הצגה"
- `Tabs_HiddenBadge` "Hidden" / "מוסתרת"
- `Tabs_DeleteConfirmNotes` (above)
- `AuditAction_ShiftTabMoved` / `ShiftTabHidden` / `ShiftTabShown`, plus `AuditEntity_ShiftTab` (missing today)
- Grep each key first.

**Help (C1).** REPLACE two sentences that become false, in EN and HE:
- `Help_FAQ_ManageTabs_A` ends "Tabs appear in the order they were created and cannot be reordered." (EN :9705, HE :9671). Replace it with a sentence about the move earlier/later and hide/show buttons, quoting `Tabs_Hide` (add `[InlineData("Help_FAQ_ManageTabs_A", "Tabs_Hide")]` at `HelpPagesContentTests.cs:109`).
- In `Help_FAQ_TabsShiftTypes_A`, the sentence "Area-wide shift types created in another molecule cannot be put on a tab yet…" (EN :18635, HE :18595). Replace it with: area-wide shift types of the molecule's area can be ticked; people on an area-wide shift of another molecule are not listed in By Person.

Constraints on the new text:
- Keep the labels these answers must quote (`HelpPagesContentTests.cs:109-111`): `Grant_ManageCalendarTabs`, `Blueprints_HideFromMyCalendar` and `JustMine`.
- `TheTabAnswers_NoLongerDescribeTheRetiredModel` (:131-139) bans, case-sensitively:
  - the substring "Main", so "Maintain" also fails;
  - "at most one tab" and "Blueprints, pick";
  - "ראשי" and "לשונית אחת לכל היותר".
- Use "דסק" for desk.
- `Blueprints_AreaShiftNoTab` (EN :17082, HE :17042) is unused. Leave it.

---

## 4. Batches, order, parallelism, conflicts

| Wave | Batch (branch) | Size | Touches | Depends on | Runs beside |
|---|---|---|---|---|---|
| 1 | **A1** `ne/colour-blueprints` | L | `Services/ColorUtilities.cs`, `Services/ShiftTypeColors.cs` (new), `wwwroot/js/shift-type-colors.js` (new), `wwwroot/css/shift-type-colors.css` (new: preview + swatch), `_Layout.cshtml` (1 link line), `Pages/Owner/Blueprints.cshtml(.cs)`, `_ShiftTypeRow.cshtml`, `ShiftTypeRowViewModel.cs`, `Pages/Owner/_ShiftColorPreview.cshtml` (new), resx, `Help.cshtml` (1 FAQ), tests + `tests/js/shift-type-colors.test.js` + `tests/js/fixtures/shift-type-readable-text.json` | — | B1 |
| 1 | **B1** `ne/audit-d27` | M | 9 pages (Programs, MasterPrograms, HomeTypes, DutyRotation, ApprovalRules, ManageDistributionLists, Announcements, EmailTemplates, GriffinCallback), resx, `AuditCoverageLabelsTests`, tests (+ a new `Helpers/GriffinAuditKit.cs`) | — | A1 (resx and `AuditCoverageLabelsTests`: keep both) |
| 2 | **B2** `ne/audit-capture-core` | L | new `Data/AuditChangeCaptureInterceptor.cs`, `Services/Audit/*`, `Program.cs` (:148-161, :291), `FeatureFlagSeed.cs`, tests | B1 merged | C1 |
| 2 | **C1** `ne/tabs-editor` | M | Tabs `Index.cshtml(.cs)`, `ShiftTabService.cs`, `IShiftTabService.cs`, `ShiftCalendarQueries.cs` (adds `IsOnEveryTab`), resx, `Help.cshtml` (2 answers), tests | — | B2 |
| 3 | **A2** `ne/colour-paint` (ex-A2 + ex-A3) | L | `ExcelCalendarTableViewComponent.cs`, `_CalendarRow.cshtml`, `Shifts.cshtml(.cs)`, `OverviewCalendarBuilder.cs`, `Overview.cshtml`, `Team.cshtml`, Month/Week/Day `.cshtml(.cs)`, `CalendarItemViewModel.cs`, `Pages/Calendar/_ShiftTypeLegendItem.cshtml` (new), `shift-type-colors.css`, `_Layout.cshtml` (palette selector + sanitize), tests | A1 | B3 |
| 3 | **B3** `ne/audit-capture-bulk-viewer` | M | `DraftLifecycle.cs`, `ShiftProgramService.cs`, `MasterProgramService.cs`, `HomeTypeService.cs`, `HomeMaterialiserService.cs`, `ImportService.cs`, `PurgeService.cs`, (`ArchiveService.cs`), `AuditLog.cshtml(.cs)`, `AuditSearch.cshtml(.cs)`, `AuditLogFilter.cs`, `_AuditDetails.cshtml` (new), `AuditLabels.cs` (new), `ShiftHistory.cshtml.cs`, resx | B2 | A2 |
| 4 | **C2** `ne/tabs-roster` | S | `ShiftCalendarQueries.cs`, `Shifts.cshtml.cs` (:796-807 only), `CalendarAnchorValidator.cs` | C1, A2 (same files) | — |
| 5 | **R** controller | S | release notes EN/HE, `RELEASE_NOTES_PLAYTEST.en.md`, version, FinalProductPublish regen, the read-only data check of §7 | all | — |

**Conflicts.**
- No two batches in the same wave edit the same product file.
- Shared files are resolved keep-both: the resx pair, `Help.cshtml` (different sections), `AuditCoverageLabelsTests.cs` (list lines) and `PlanElevenResxParityTests.cs` (list lines).
- Only B2 touches `Program.cs`.
- `_Layout.cshtml` is touched by A1 (a link line) and then by A2 (the palette block), one after the other.

**Hot files and the parallel Justice redesign.** Justice edits `Pages/Admin/Users.cshtml(.cs)` and the Justice handlers of `Shifts.cshtml.cs`, `Chores.cshtml.cs` and `OnCall.cshtml.cs`.
- **No batch here touches `Users.cshtml(.cs)`.**
- **`Shifts.cshtml.cs`** is touched by A2 (:684-689 row, :1408-1431 and :1534-1540 chips, the legend list) and by C2 (:796-807). If Justice merges in the same window, merge in arrival order; the second branch rebases and re-runs its tests.
- **`Shifts.cshtml`** is touched by A2 (legend after :200). Same rule.
- **justice.css** is NOT edited. A2 pins three of its dark-mode text uses from `shift-type-colors.css` (A.3.8), and the controller tells the Justice planner.

**PT-26 (B2 + B3) touches many shared writers.** B3 therefore needs:
- the full serialized suite;
- a lane pass of Draft commit on Shifts, Chores and On-Call;
- a vacation approval that materialises HOME rows.

**Review gates.** Opus reviews A1, B1, B2 (the design note BEFORE code, then the code), A2, B3 and C1. C2 can be reviewed by a cheaper model if the controller agrees.

---

## 5. Test strategy

### 5.1 Layers

| Layer | What it proves | Tools / precedent |
|---|---|---|
| Service / unit | colour maths, `ShiftTypeColors`, capture catalog, redaction, Details JSON, bulk scope, `IsOnEveryTab`, `IsOnTabRoster`, `ShiftTabService` move/hide | xUnit + FluentAssertions, real SQLite (`Helpers/SqliteDbContextFixture.cs`); never `UseInMemoryDatabase` for query tests |
| Page model | Blueprints create/edit, D27 handlers, Griffin callback, Tabs handlers, Shifts/Overview/Team/Month/Week/Day builders | `Helpers/BlueprintsPageKit.cs`, `ShiftsPageKit.cs`, `OverviewPageKit.cs`, `TeamPageKit.cs`, `PageAuditKit.cs`, `LoginAuditKit.cs`; `LegacyCalendarViewsCrossDeskTests` for Month/Week/Day |
| Razor markup | markers appear only for new data; sinks re-sanitize; pins byte-identical | `Helpers/RazorPartialRenderer.cs` (collection as `CalendarRowColorRenderTests`); `StoredColorPayloads.InvalidData()` |
| CSS / contrast | contrast in every state and theme, selector scope, cascade guards, descendant coverage, token pins, palette dark pins | `Helpers/CssTestHelpers.cs` (`LocateRepoRoot`, `ReadRepoFile`); luminance pattern of `Css/CalTabDarkThemeTests.cs:101` |
| Node / JS | JS mirror of the rule, parity with C#, preview state, no `innerHTML`, no UI literals | `node --test tests/js/` (Node 22, `node:test`); module pattern `tests/js/sidebar-rules-core.test.js:12-17` |
| Localization | every new key in EN + HE, HE ≠ EN, דסק not חברה | `AuditCoverageLabelsTests` pattern (`Localization/…`); new `PlanElevenResxParityTests` |
| Migration / schema | no migration, no grant | existing `HasPendingModelChanges()` tests (e.g. `Data/AuditLogSubjectMigrationTests.cs:77`) stay green; `git diff --stat <base>..HEAD -- Migrations/ Data/SeedData/GrantTypeSeed.cs` is empty |
| Authorization negatives / IDOR | refused callers change nothing and write no audit row | the page kits above, with principals without the grant or with another molecule's grant |
| E2E / browser | computed colours, opacity and contrast in real Chrome; preview = painted; print; RTL; dark (explicit and `prefers-color-scheme`) | Playwright/Python under `tests/e2e/notes-excel/` (`run_e2e.py --lane N --only …`, `pt_kit.py`), lanes 2-5 only |
| Manual owner walkthrough | the owner sees what was promised | §6.6, on a spare lane |

### 5.2 New and changed test files (exact names and case counts)

xUnit paths are under `ShiftManager.Tests/`. A theory counts one case per data row.

**A1 (+196 xUnit, +48 Node)**

| File | Cases | Content |
|---|---|---|
| `UnitTests/Services/ColorUtilitiesReadableTextTests.cs` | 53 | 26 golden rows (§5.5.1, including lowercase `#ffff00`); 1 grid string = fixture; 1 near-threshold list = fixture; 1 exhaustive minimum ≥ 4.5825 over all 16,777,216 colours (256-entry channel table); 23 invalid inputs (20 `StoredColorPayloads.Invalid` + null + "" + "   ") → null; 1 `ContrastRatio` symmetric and 1.0 for equal colours |
| `UnitTests/Services/ShiftTypeColorsTests.cs` | 16 | `IsCustom` theory ×8 (`CUSTOM_X`, `custom_x`, `CUSTOMX`, MORNING, HOME, OFFLINE, a Tech seed key, ""); `CustomColor` theory ×7 (custom+valid → UPPERCASE; custom+null; custom+invalid; MORNING/HOME `#F8E7B1`/OFFLINE/Tech with a RowColor → null); `TextOn` delegates ×1 |
| `UnitTests/Pages/BlueprintsShiftColorCreateTests.cs` | 25 | valid colour stored uppercase; "no colour" ticked → null even with a colour posted; 20 invalid payloads → null and the type is still created; audit description names `#HEX`; and "none"; without `CreateShiftTypes` → refused, nothing stored |
| `UnitTests/Pages/BlueprintsShiftColorEditTests.cs` | 37 | no EditShiftTypes → 403 unchanged; EditShiftTypes for another molecule (IDOR) → 403; another area (area type) → 403; desk type of another desk → 403; EditShiftTypes for the right molecule but another job type (the `ShiftTypeEditPolicy` job-type step) → 403; unknown id → `success:false`; MORNING / HOME / Tech → 409 (×3); 20 invalid payloads → 400 unchanged; `Clear` → null + audit "to none"; same value in another case → `changed:false`, no audit; change → exactly one `ShiftTypeColorChanged` "from #X to #Y"; cache: molecule, area and desk types each `Verify` the matching invalidation once (×3, as `BlueprintsEditNameTests.cs:135`); a Schedule-Table type made in molecule mode can be coloured; one made outside it (`MoleculeId` null) → 403 (pins the documented limit) |
| `UnitTests/Pages/BlueprintsShiftColorMarkupTests.cs` | 28 | custom + CanEdit → swatch + `edit-color-btn` with sanitized `data-color`; custom + !CanEdit → no button; built-in → neither; 20 invalid stored colours → no swatch, no `data-color` value, no `StoredColorPayloads.Marker`; create form has the colour input, the "no colour" box checked by default and the preview with both panes; the form also emits the hidden `NewShiftNoColor` = `false` input (without it, unticking posts nothing and the default `true` wins); the edit modal holds the preview; the script tag order (`shift-type-colors.js` before the inline script); a name `<img src=x onerror=alert(1)>` stays encoded |
| `UnitTests/Pages/StoredColorRazorGuardTests.cs` (existing) | +4 | after widening the member regex: flags a raw `@item.TypeColor` in a `style=`; flags a raw `ColorHex` in `data-color=`; does not flag `StoredColorStyle.Declaration("--type-fill", x.TypeFill)`; does not flag `SanitizeHexColor(x.TypeText)` (as the existing Guard_Flags/DoesNotFlag self-tests) |
| `UnitTests/Localization/PlanElevenResxParityTests.cs` (new; later batches append) | 19 | one row per A1 key of A.5 except `AuditAction_*`: present in EN + HE, non-empty, HE ≠ EN, HE contains no חברה/חברות |
| `UnitTests/Services/AuditCoverageLabelsTests.cs` (existing) | +1 | `ShiftTypeColorChanged` |
| `UnitTests/…/HelpPagesContentTests.cs` (existing) | +2 | topic stem; `[InlineData("Help_FAQ_ShiftTypeColor_A", "Blueprints_EditColor")]` |
| `UnitTests/Css/ShiftColorPreviewTokenPinTests.cs` | 8 | each `--pv-*` literal (4 light, 4 dark) equals its tokens.css value |
| `UnitTests/Css/ShiftTypeColorCssScopeTests.cs` | 3 | every selector carries a marker (`.shift-color-preview`, `.shift-type-swatch`, later the A2 markers); logical properties only; `_Layout.cshtml` links the file OUTSIDE the palette `@if` (brace-matched) and before print.css |
| `tests/js/shift-type-colors.test.js` (Node) | 42 | 26 golden rows (26 tests); grid string (1); near-threshold list (1); invalid inputs (1 test over the 23 values); symmetry (1); `rgbDistance` warnings ×5 (`#E8EDF5`/white warn, `#F8F8F8`/white warn, `#202A3A`/dark warn, `#000000`/dark no warn (66), `#F8E7B1`/white no warn (82)); `previewState` ×6 (colour, no colour, empty names → placeholder, Hebrew name kept as typed, invalid hex → treated as no colour, `ratioText` one decimal); source check (1 test, two assertions: no `innerHTML`, no UI literal) |
| `tests/js/shift-type-colors-bind.test.js` (Node, uses the existing `tests/js/fake-dom.js`) | 6 | `bindPreview`: an `input` event updates both panes' `--type-fill`/`--type-text`; the readout changes on `change`; the create prefix reads the name inputs while the edit prefix reads `data-display-name`; reopening the edit modal for a second row shows the second row's colour and name; ticking "No colour" sets `disabled` on the picker and shows the no-colour look; the warning element's `hidden` follows the distance rule |

**B1 (+123)**

| File | Cases | Content |
|---|---|---|
| `AuditCoverageLabelsTests` | +42 | the 34 new actions in `NewActions`; a new theory `TheEntityHasAnEnglishAndAHebrewLabel` with 8 D27 entity names |
| `UnitTests/Pages/AuditCoverageD27Tests.cs` | 73 | one success case per handler (34): exactly one row with action, EntityType, EntityId and readable name; one failure case per handler (34): the service returns false / not found / 0 instances, or the grant check refuses, and no row is written (so a row logged before the result is checked fails); ApprovalRules writes under `rule.CompanyId` when the claim desk differs; DistributionList update "+2 / -1 members"; Announcement row holds no `Content` sentinel; EmailTemplate row holds no `CustomMessage` sentinel; HomeType single assign carries `SubjectUserId` |
| `UnitTests/Pages/AuditCoverageGriffinTests.cs` (+ `Helpers/GriffinAuditKit.cs` over `PageAuditKit` with a mocked `IGriffinService`) | 7 | success; unknown account; bad token shape; exception path; not-registered redirect; known-user refusal (if the branch exists, else replaced by a second success variant without a desk claim); the middleware re-auth writes nothing |
| `UnitTests/Security/AuditNoSecretsTests.cs` (existing) | +1 | the Griffin token / e-mail / claim sentinels appear in no field of any row |

**B2 (+103)**

| File | Cases | Content |
|---|---|---|
| `UnitTests/Data/AuditChangeCaptureInterceptorTests.cs` | 28 | Added / Modified / Deleted ShiftAssignment (3); non-catalog entity → no row; explicit tx rollback → none, commit → rows, finishes < 5 s (3); `AuditLog` never captured, and the hand-written + auto rows both land (2); no HttpContext / unauthenticated / seeder → none (3); switch off → none and identical business data; Modified with only non-captured properties → none; only bookkeeping / concurrency stamp changed → none; API principal → actor = key owner; five entities in one save → one extra `SaveChanges` in the same transaction; CompanyId from entity vs tenant, and 0 → dropped (2); SubjectUserId for ShiftAssignment and AppUser (2); Description holds no value; `ExecuteDeleteAsync` on ShiftAssignments → no Auto row (pins the documented limit); lifecycle ×4: a save that fails on a constraint leaves no snapshot (the next save writes only its own rows), a concurrency retry by `SaveWithConcurrencyHandlingAsync` writes one set of rows, a second `SaveChanges` with nothing new replays nothing, sync `SaveChanges` is captured; 201 entities in one unscoped save → exactly one `Auto:Bulk` row with the summed counts |
| `UnitTests/Services/Audit/AuditCaptureCatalogGoldenTests.cs` | 45 | one row per allow-listed type: the golden change of §5.5.2 or, for types without an explicit golden, the generic rule there. Every row also asserts the expected `CompanyId`, `SubjectUserId` and `EntityId` (null for the two composite-key links) |
| `UnitTests/Services/Audit/AuditCaptureCatalogRedactionTests.cs` | 8 | AppUser `PasswordHash`/`PasswordSalt` + `FailedLoginAttempts` only → no row; `DisplayName` + `PasswordHash` → only `DisplayName`; synthetic catalog type with `…Token` → `"<changed>"`; a sentinel never in `Details`/`Description`; model enumeration (every secret-pattern property of every catalog type is redacted); `Announcement.Content` changed-only; `EmailTemplateCustomization.CustomMessage` changed-only; **frozen inventory**: the full list of captured properties per type (read from the EF model) equals the checked-in file `UnitTests/Services/Audit/AuditCaptureInventory.txt` (one `Type.Property: recorded \| redacted \| changed-only \| ignored` line each). A new or renamed property fails the test until a person classifies it, which catches secrets with names the pattern does not know (`Passphrase`, `Pwd`, `Credential`, `OtpCode`, `ConnectionString`) |
| `UnitTests/Services/Audit/AuditCaptureSwitchTests.cs` | 5 | starts ON; the refresher flips within one tick; no flag query runs inside a save (command counter); the flag service throws → the refresher keeps the last value and the host keeps running; a missing flag row → ON |
| `UnitTests/Data/AuditCaptureWritePathBudgetTests.cs` | 3 | one assign → exactly 1 extra `SaveChanges` + at most 1 actor SELECT per request (`Helpers/AnnotationQueryCounter.cs`); a non-catalog save → 0 extra commands; 1,000 tracked entities under a bulk scope finish within 10 s with 0 `Auto:` rows |
| `UnitTests/Services/Audit/AuditChangeDetailsTests.cs` | 10 | string cut at 200 + "…"; 4000 cap with `truncated:true` (longest dropped first); format theory ×5 (enum by name, DateOnly, TimeOnly, DateTime UTC ISO, `byte[]` → `<binary>`); a cut that would split a surrogate pair (emoji at 199-200) keeps valid UTF-16; quotes, backslashes and `</script>` round-trip as valid JSON; U+2028 is escaped |
| `UnitTests/Data/FeatureFlagSeedAuditCaptureTests.cs` (new; precedent `FeatureFlagSeedAnnotationTests.cs`) | 2 | `FF_AUDIT_CHANGE_CAPTURE` seeded ON; an existing row switched OFF stays OFF after a re-seed |
| `IntegrationTests/AuditCaptureBootTests.cs` (new; the `ServerBootSmokeTests` WebApplicationFactory pattern) | 2 | the real `Program.cs` wiring: an authenticated save of a ShiftType produces an `Auto:ShiftType:Modified` row; the switch and its refresher are registered |

**C1 (+68)**

| File | Cases | Content |
|---|---|---|
| `UnitTests/Services/ShiftTabAreaTypesTests.cs` | 6 | a sibling molecule's area type is listed; it saves; another area's type → `SetShiftTypesForTabAsync` false and the create rolls back (transaction `Index.cshtml.cs:194`); the coverage warning names an uncovered area type; an area type of the right area but another job type → refused; a DESK-scoped type of another molecule that carries the same `AreaId` → refused (the predicate must test `Scope == Area`) |
| `UnitTests/Services/ShiftTabServiceTests.cs` (existing, :177-197) | +1 | the :195 rejection moves to `AreaId = 2`; a new acceptance case for `AreaId = 1` (the deliberate flip) |
| `UnitTests/Services/ShiftTabCoverageTests.cs` | 10 | HOME / OFFLINE / shared never "uncovered" (3); a real uncovered type still is; `IsOnEveryTab` truth table ×6 (including: Tech calendar, a null-job-type type is NOT always-on) |
| `UnitTests/Pages/ShiftTabAlwaysOnEditorTests.cs` | 6 | markup disabled + note; rules (a), (b), (c); a crafted POST adding an always-on id does not change the saved set, on Edit and on Create (2) |
| `UnitTests/Services/ShiftTabReorderHideTests.cs` | 18 | move first −1 no-op; move last +1 no-op; order persists; normalised 0..n-1; inactive tabs keep their slot; hidden tab not in `GetTabsForMoleculeAsync(...false)`; remembered hidden tab → All; restored when shown; audit rows ×3; two job types in one molecule → a move never touches the other job type's order; Tech (null job type) tabs move among themselves; tied `SortOrder` values → the move still swaps (normalised first); a no-op move or re-hide writes no audit row and no announcement; `?tabId=` of a hidden tab in the URL → All; a cell-note save on a hidden tab is refused (the existing read-only rule, pinned) |
| `UnitTests/Pages/ShiftTabPageAuthorizationTests.cs` | 6 | Move and SetActive, each with another molecule's tab → Forbid and nothing changed (2); each without `ManageCalendarTabs` → Forbid (2); delta 0, +2 and −2 → 400 (1 fact, three calls); unknown tab id → NotFound (1) |
| `UnitTests/Pages/ShiftTabOwnMoleculeGuardTests.cs` | 2 | gap 6 pinned: a grant for molecule X only, working in molecule Y → Y is listed, and a POST for Y is allowed |
| `UnitTests/Pages/ShiftTabDeleteImpactTests.cs` | 4 | with notes → the count is in the message; without → unchanged; an empty-text free text is not counted; notes of ANOTHER tab are not counted |
| `UnitTests/Localization/TabsHebrewWordingTests.cs` | 3 | no `Tabs_*`/`CalendarTab_*` HE value contains חברה/חברות; the three strings say "הכל"; the exact HE text of every new C1 key (catches typos the parity test cannot) |
| `UnitTests/Pages/ShiftTabNameDisambiguationTests.cs` | 4 | desk suffix; area suffix; plain name unchanged; Hebrew culture suffix |
| `AuditCoverageLabelsTests` | +4 | 3 actions + `ShiftTab` entity row |
| `PlanElevenResxParityTests` | +7 | the 7 `Tabs_*` keys |
| `HelpPagesContentTests` | +1 | `ManageTabs_A` quotes `Tabs_Hide` |

**A2 (+152)**

| File | Cases | Content |
|---|---|---|
| `UnitTests/ViewComponents/ShiftTypeColorRenderTests.cs` | 32 | row: marker + `--row-color: #X; --row-text: #000000` (1); with annotation anchors → one tail, marker first (1); collapsed coloured row keeps the `; display: none;` form (1); chip: class + vars (1); Role edge + type vars together (1); `has-trainee` chip class (1); HOME chip with TypeFill set → no class (1); commitment → no class (1); 20 invalid payloads into `TypeColor`/`TypeText`/`TypeFill` → no marker, no Marker text (20); default model byte-identical to the `CalendarGridSwitchOffPinTests.Rows()` rendering (1); legend item valid / invalid colour → nothing (2); the legend container has `role="group"` + `aria-label` (1) |
| `UnitTests/Pages/ShiftsTypeColorBuilderTests.cs` | 11 | By Shift coloured row has `TypeColor`/`TypeText`; Tech/HOME/MORNING/OFFLINE with a RowColor → null (×4); By Shift chips get `TypeFill`; By Person chip `TypeFill` and Role unchanged; a Draft-staged chip of a coloured type gets `TypeFill` (the overlay path); legend lists only drawn coloured custom types (desk-hidden excluded); legend names localized (he); no coloured types → empty legend and toolbar markup unchanged |
| `UnitTests/Pages/ShiftTypeColorRazorSinkTests.cs` | 5 | one fact per Month/Week/Day item site (`Month.cshtml:306,367`, `Week.cshtml:242,292`, `Day.cshtml:163`): the element that carries `item.ColorClass` also carries `style="@itemTypeStyle"`, and `itemTypeStyle` is built only through `StoredColorStyle.Declaration` (source check; these pages are not renderable by `RazorPartialRenderer`) |
| `UnitTests/Services/OverviewTypeColorTests.cs` | 4 | coloured → Role hex + TypeFill; others keep `"shift"`; Team the same; legend filled (builder signature unchanged) |
| `UnitTests/Pages/MonthWeekDayTypeColorTests.cs` | 9 | 3 pages × (custom coloured → TypeColor + class + style; built-in → none; invalid stored → none) |
| `UnitTests/Css/ShiftTypeColorContrastTests.cs` | 54 | 25 distinct golden colours × 2 themes = 50 rows (each asserts solid ≥ 4.5 for row label, chip, worker cube and item, and pale ≥ 4.5 for past, busy, other and the Month/Week dimmed days, from the parsed CSS + tokens.css); exhaustive pale minimum over the 16-step grid (1); chip buttons in coloured chips ≥ 4.5 in both themes: remove on danger-soft, add-trainee `var(--text)` on `var(--surface)` (1); the pale percentage parsed from the CSS is ≤ 30 and mixes with `var(--surface)` (1); legend swatch outline `--border-strong` present (1) |
| `UnitTests/Css/ShiftTypeColorCssScopeTests.cs` | +17 | outer chip rule excludes `.has-trainee`; worker-cube rule present and the ink rule never reaches `.excel-calendar__trainee-cube`; Month/Week/Day rules use the `background` shorthand + `!important` inside `@media screen`; the print block sets `#000`/`#fff` + `border-inline-start` for every marker; faded overrides exist for each faded rule (annotations on, annotations off, busy, `.other`); the outline rule is `:not(:focus-visible)`; the legend swatch is border-drawn; the palette edge rules for the 5 classes are inside `@media screen`; the palette dark pins cover both dark forms; no `left`/`right`; computed specificity: every pale selector > the solid selector it overrides; `background`/`color` are declared only in the one `--stc-bg`/`--stc-ink` rule per surface (solid and pale rules set only the variables); the Month/Week ancestor restore covers `.calendar-cell.past-date`, `.calendar-cell.other-month`, `.week-column.past-date` with `!important`; the re-dim values equal the A.2 values (`.55`+`grayscale(.3)`, `.6`, `.4`, `.7`); the grip rule exists and its specificity beats `calendar.css:4845`; the add-trainee rule is `:not(:hover)` with `color: var(--text)`; `.day-item` palette edges are 6px and the legend container wraps |
| `UnitTests/Css/AreaPaletteBackgroundUseTests.cs` | 1 | lists every `background`/`background-color` use of a palette variable in `wwwroot/css/*.css` and page `<style>` blocks with the text colour of the same rule; every pair is on the known list of A.3.8 fix 4 (pinned, reported or ≥ 4.5 : 1 with the dark token defaults), so a new pair fails |
| `UnitTests/Css/ShiftTypeColorDescendantCoverageTests.cs` | 4 | for the row label, chip, worker cube and Month/Week/Day item: every class used inside that element in its markup file that has a `color` declaration in any loaded CSS (calendar.css, site.css, components.css, calendar-annotations.css, the page `<style>` blocks) is in exactly one list: INK (gets `--stc-ink`) or OWN-SURFACE (it has its own opaque background) |
| `UnitTests/Css/ShiftTypeColorCascadeGuardTests.cs` | 1 | every `!important` `color`/`background` declaration whose selector targets `excel-calendar__assignment`, `worker-cube`, `row-label`, `calendar-item` or `day-item` is on a known list (chip-home, chip-commitment, hover/confirming, print.css, our file); a new one fails |
| `UnitTests/Pages/AreaPaletteOverrideLayoutTests.cs` | 3 | selector list holds `:root[data-theme="dark"]` and `:root:not([data-theme="light"])`; every value is wrapped in `SanitizeHexColor`; the order is palette `@if`, our link, print.css |
| `UnitTests/Css/AreaPaletteDarkTextPinTests.cs` | 10 | theory ×9: each known text use of a palette colour has a dark pin to its `-text` partner; 1 fact: no other `color:` use of a palette colour exists in `wwwroot/css/*.css` (min files and tokens.css excluded) or in a page `<style>` block |
| `PlanElevenResxParityTests` | +1 | `Calendar_ShiftTypeLegend_Aria` |

**B3 (+80)**

| File | Cases | Content |
|---|---|---|
| `UnitTests/Services/Audit/AuditBulkScopeTests.cs` | 16 | Draft commit of 3 added + 1 removed → exactly ONE `DraftCommitted` row (golden §5.5.2) and 0 `Auto:` rows; refused or rolled-back commit → none; suppress-only sites ×6 (ShiftProgram, MasterProgram, HomeType generate, HomeMaterialiser, Import, Purge): 0 `Auto:` rows + their hand-written row; import of 300 rows → 0 `Auto:` rows + the :407 row; nested scope (an approval inside a commit); Chores and On-Call commits (×2); after the scope is disposed, the next save on the same request is captured again; after an exception inside the scope, the next save is captured; two parallel tasks, only one inside a scope → the other is captured; a commit that saves twice (Added in save 1, Modified + Deleted in save 2) → one summary whose counts are summed |
| `UnitTests/Pages/AuditDetailsRenderTests.cs` | 15 | v1 → table; a `<script>` value stays text; legacy → `<pre>`; redacted → label; truncated → note; Bulk counts → list; Hebrew culture headers; legacy shapes never throw and fall back to `<pre>` ×8 (plain text, empty, `42`, `[1,2]`, `"x"`, an object without `v`, `{"v":2}`, a v1 object without `before`/`after`) |
| `UnitTests/Services/AuditLabelsTests.cs` | 5 | `Auto:` label in EN and in HE; unknown entity → raw name; existing actions unchanged; `Auto:Bulk` → `AuditAuto_BulkLabel` |
| `UnitTests/Pages/ShiftHistoryExcludesAutoRowsTests.cs` | 1 | the popover lists no `Auto:` rows |
| `UnitTests/Pages/AuditLogHideAutomaticTests.cs` | 2 | page filter; CSV honours it |
| `UnitTests/Css/AuditDetailsDarkContrastTests.cs` | 2 | `.details-pre` declares background and text tokens on both pages |
| `PlanElevenResxParityTests` | +12 | the 12 AuditAuto_/AuditDetails_/AuditLog_ keys (4 + `AuditAuto_BulkLabel`, 5, 2) |
| `AuditCoverageLabelsTests` | +27 | `DraftCommitted` action + 26 entity labels |

**C2 (+10)**

| File | Cases | Content |
|---|---|---|
| `UnitTests/Services/ShiftTabRosterMembershipTests.cs` | 10 | home A + membership B, tab {B} → on the roster; the anchor validator accepts; deleted membership → not on the roster AND the validator refuses (2); tab {} → everyone; `IsOnTabRoster` overload truth table ×5 |

**E2E scripts (new; not part of the xUnit count):**
- `tests/e2e/notes-excel/test_p11a_shift_colours.py` (lane 2);
- `test_p11b_audit.py` (lane 3);
- `test_p11c_tab_gaps.py` (lane 4).

Their content is in §5.6.

### 5.3 RED-first order per batch

Each step = write the tests, see them fail for the right reason, implement, see them pass.
- **A1:**
  1. `ColorUtilitiesReadableTextTests` + the fixture + the Node test (both fail: the functions are missing) → helper + JS core.
  2. `ShiftTypeColorsTests` → `ShiftTypeColors`.
  3. `BlueprintsShiftColorCreateTests` → the create path.
  4. `BlueprintsShiftColorEditTests` → handler + DTO.
  5. `BlueprintsShiftColorMarkupTests` → row partial, modal, preview partial.
  6. Token-pin + CSS-scope tests → the css file + link.
  7. resx parity, labels, Help tests → resx + Help.
  8. The e2e preview part.
- **B1:**
  1. `AuditCoverageLabelsTests` rows.
  2. One D27 page at a time: success + refusal test → the call site.
  3. Griffin tests + `AuditNoSecretsTests` sentinel → the callback.
- **B2:**
  1. Step 0 spike.
  2. Golden + interceptor tests for ShiftAssignment → interceptor skeleton.
  3. Catalog golden theory → catalog.
  4. Redaction → redaction.
  5. Details tests → `AuditChangeDetails`.
  6. Switch + budget tests → switch + refresher.
- **C1:**
  1. `ShiftTabServiceTests` flip + area tests → gap 1.
  2. Coverage → gap 2.
  3. Always-on editor → gap 3.
  4. Reorder/hide + authorization → gap 4.
  5. Delete impact → gap 7.
  6. Hebrew → gap 8.
  7. Names → gap 9.
  8. Gap 6 guard: must pass at once; it pins current behaviour.
- **A2:**
  1. Render tests → view models + `_CalendarRow`.
  2. Builder tests → Shifts/Overview/Month/Week/Day.
  3. Contrast, scope, descendant and cascade tests → the CSS.
  4. Palette layout + dark pin tests → `_Layout` + pins.
  5. The e2e script.
- **B3:**
  1. Bulk scope tests → scope at each site.
  2. Labels → `AuditLabels`.
  3. Details render → partial.
  4. Filter + ShiftHistory + dark css tests.
- **C2:** roster tests → overload + page + validator.

### 5.4 Expected counts

**Baseline.** **9,638 / 9,638** xUnit cases (D30, on the merged tip `59bdf44`, `06_CONTROLLER_DECISIONS.md:40`). There is one test project (`ShiftManager.Tests/ShiftManager.Tests.csproj`).
- Static cross-check: 5,149 `[Fact]` + 2,765 `[InlineData]` rows + 119 `MemberData/ClassData` theories (the remaining ~1,724 cases) is consistent. The data sources that enumerate repo files do not grow with this plan (`AnnotationEndpointsCsrfGuardTests` scans only `Pages/Api/Calendar/Annotations`; `StoredColorRazorGuardTests` scans inside a fact).
- Wave 1 starts by re-running the serialized suite on the tip. If it is not 9,638, the controller records the new baseline and every figure below shifts by the same amount.

**Node baseline N0.** Read it from `node --test tests/js/` on the tip (75 test files today; the last recorded figure, 1296 at `a95ecc1`, is stale).

| Batch | xUnit delta | Cumulative if merged in this order | Node delta |
|---|---|---|---|
| A1 | +196 | 9,834 | +48 |
| B1 | +123 | 9,957 | 0 |
| B2 | +103 | 10,060 | 0 |
| C1 | +68 | 10,128 | 0 |
| A2 | +152 | 10,280 | 0 |
| B3 | +80 | 10,360 | 0 |
| C2 | +10 | **10,370** | 0 |
| R | 0 | **10,370** | 0 |

- **After: 10,370 / 10,370 xUnit (+732), and N0 + 48 Node.**
- If a batch adds a different number, its report lists each file and the difference with a reason. The controller then adjusts the expected figure BEFORE the merge. An unexplained difference blocks the merge.
- Within a wave, the cumulative figure depends on merge order; the deltas do not.

### 5.5 Golden data (hand-computed; asserted by the tests)

#### 5.5.1 Text colour on a fill (A1, A2)

Columns:
- **text** = what `ReadableTextOn` returns;
- **solid** = contrast of that text on the fill (the same in both themes);
- **pale L / pale D** = theme text on 30% colour over the theme surface (light `#1A1F2B` on a mix with `#FFFFFF`; dark `#E8EDF5` on a mix with `#1A2332`);
- **dist L / dist D** = RGB distance to the surface (a warning shows below 64).

Values come from the WCAG formula, rounded to two decimals; the tests compare at 0.01.

| Colour | L | text | solid | pale L | pale D | dist L | dist D |
|---|---|---|---|---|---|---|---|
| `#000000` | 0.0000 | white | 21.00 | 7.81 | 15.07 | 442 | 66 |
| `#FFFFFF` | 1.0000 | black | 21.00 | 16.47 | 4.99 | 0 (warn) | 378 |
| `#FF0000` | 0.2126 | black | 5.25 | 9.65 | 10.88 | 361 | 237 |
| `#00FF00` | 0.7152 | black | 15.30 | 14.01 | 6.13 | 361 | 227 |
| `#0000FF` | 0.0722 | white | 8.59 | 8.44 | 12.83 | 361 | 210 |
| `#FFFF00` | 0.9278 | black | 19.56 | 15.85 | 5.30 | 255 | 321 |
| `#00FFFF` | 0.7874 | black | 16.75 | 14.63 | 5.73 | 255 | 302 |
| `#FF00FF` | 0.2848 | black | 6.70 | 10.28 | 9.66 | 255 | 309 |
| `#808080` | 0.2159 | black | 5.32 | 11.66 | 9.03 | 220 | 159 |
| `#777777` | 0.1845 | black | 4.69 | 11.36 | 9.42 | 236 | 143 |
| `#767676` | 0.1812 | black | 4.62 | 11.32 | 9.46 | 237 | 141 |
| `#757575` | 0.1779 | white | 4.61 | 11.29 | 9.50 | 239 | 140 |
| `#CF0DCC` (worst; nearest to the threshold, +6.0e-9) | 0.1791 | black | 4.58 | 9.97 | 10.61 | 252 | 239 |
| `#038901` (threshold −7.5e-8) | 0.1791 | white | 4.58 | 10.80 | 9.80 | 377 | 115 |
| `#028904` (threshold +1.1e-6) | 0.1791 | black | 4.58 | 10.80 | 9.80 | 375 | 114 |
| `#3B82F6` | 0.2355 | black | 5.71 | 11.56 | 8.86 | 233 | 220 |
| `#3D5A80` | 0.0986 | white | 7.06 | 10.32 | 10.78 | 285 | 102 |
| `#008000` | 0.1544 | white | 5.14 | 10.56 | 10.15 | 382 | 109 |
| `#800080` | 0.0615 | white | 9.42 | 8.91 | 12.73 | 312 | 133 |
| `#F8E7B1` (HOME) | 0.8028 | black | 17.06 | 15.48 | 5.59 | 82 | 322 |
| `#FFB547` | 0.5476 | black | 11.95 | 13.90 | 6.73 | 198 | 272 |
| `#E8EDF5` | 0.8432 | black | 17.86 | 15.71 | 5.43 | 31 (warn) | 348 |
| `#1A2332` | 0.0165 | white | 15.78 | 8.75 | 13.43 | 378 | 0 (warn) |
| `#F8F8F8` | 0.9387 | black | 19.77 | 16.18 | 5.16 | 12 (warn) | 366 |
| `#202A3A` | 0.0227 | white | 14.45 | 8.94 | 13.09 | 366 | 12 (warn) |

The 26th row is `#ffff00` (lowercase), which gives the same result as `#FFFF00`.

Guaranteed minima:
- solid ≥ √21 = **4.5826**, for every colour;
- pale light ≥ **7.81** (at black); pale dark ≥ **4.99** (at white).
- The print look is black on white: 21.00.
- Chip buttons (tokens):
  - remove: danger on danger-soft: **6.41** light / **6.03** dark;
  - add-trainee in a coloured chip: text on surface: **16.47** / **13.43**. It does not depend on the user's theme preset, which can push primary-on-surface below 4.5;
  - text on accent-soft (the no-colour look): 13.23 / 11.59.

#### 5.5.2 Audit capture fixtures (B2, B3)

The `changed` list and the before/after keys are in ordinal order. Values follow the format rules of B2.

| Entity | Change | Expected row |
|---|---|---|
| `ShiftAssignment` | Modified `Note` null → "swap ok" | `Auto:ShiftAssignment:Modified`; `changed:["Note"]`, `before:{"Note":null}`, `after:{"Note":"swap ok"}`; SubjectUserId = `UserId`; CompanyId = the assignment's |
| `ShiftAssignment` | Added (user 7, instance 31) | `op:"Added"`; `after` holds `IsTraineeShift:false, Note:null, ShiftInstanceId:31, SourceTimeOffRequestId:null, TraineeUserId:null, UserId:7` (+ `CompanyId`, `Id`); no `CreatedAt`, no `RowVersion`; EntityId = the new id |
| `ShiftAssignment` | Deleted | `op:"Deleted"`, `before` = last values, EntityId kept |
| `ShiftType` | `RowColor` `#112233` → `#445566` | Description `"ShiftType {name} ({id}) changed: RowColor"` |
| `Grant` | `CanGive` false → true | SubjectUserId = `UserId` |
| `CompanyMembership` | `DoesShifts` true → false | SubjectUserId = `UserId` |
| `AppUser` | `Role` Employee → Manager | `after:{"Role":"Manager"}`; SubjectUserId = `Id` |
| `AppUser` | only `PasswordHash`, `PasswordSalt`, `FailedLoginAttempts` | **no row** |
| `ShiftTab` | `IsActive` true → false and `SortOrder` 0 → 1 | `changed:["IsActive","SortOrder"]` |
| `ShiftTabShiftType` | Added (tab 5, type 9) | EntityId null; `after:{"ShiftTabId":5,"ShiftTypeId":9}` |
| `FeatureFlag` | `IsEnabled` true → false | (switching `FF_AUDIT_CHANGE_CAPTURE` itself is recorded, as the save happens while capture is still on) |
| `Announcement` | `Content` "SENTINEL-body" → "x" | `before:{"Content":"<changed>"}`, `after:{"Content":"<changed>"}`; the sentinel appears in no column |
| `Announcement` | `Title` "A" → "B" | recorded as values |
| `EmailTemplateCustomization` | `CustomMessage` changed | `"<changed>"` both sides; EntityType `EmailTemplate` |
| `VacationApprovalRule` | `MaxAutoApproveDays` 0 → 3 | values recorded |
| `DistributionListMember` | Deleted | `before` has `DistributionListId`, `UserId`; SubjectUserId = `UserId`; `AddedAt` absent |
| `HomeType` | `Name` "Rotation A" → "Rotation B" | Description `"HomeType Rotation B ({id}) changed: Name"`; a bump of `UpdatedAt` alone → no row |
| `DutyRotationEntry` | `Position` 1 → 2 | SubjectUserId = `UserId` |
| `MoleculeApprovalSettings` | `DualApprovalDayThreshold` 7 → 5 | `UpdatedAt`/`UpdatedByUserId` absent; CompanyId = tenant (the entity has no CompanyId) |
| `ShiftProgram` | `DefaultStaffingRequired` 1 → 2 | `UpdatedAt` absent |
| **Generic rule (the other 29 types)** | the first writable scalar `string`/`int`/`bool` property in ordinal order that is NOT a key, a foreign key, `CompanyId`, `IsDeleted`, redacted, changed-only or bookkeeping is changed to a fixed new value (`"x"`, +1, `!b`). A type with no such property (a pure link) is tested with an Added row instead | exactly that property in `changed`, with before/after formatted by the B2 rules; EntityType = catalog name; the expected `CompanyId`/`SubjectUserId`/`EntityId`. The chosen property per type is written in the frozen inventory file, so a reviewer sees it and the test cannot silently pick something else |
| **Draft commit** (3 Added + 1 Deleted ShiftAssignment) | — | exactly 1 row: `DraftCommitted`, EntityType `DraftSession`, EntityId = session id, Description `"Committed draft {id} (Shifts): 4 changes"`, Details `{"v":1,"op":"Bulk","counts":{"ShiftAssignment":{"Added":3,"Deleted":1}}}`; 0 `Auto:` rows |
| **Bulk** `ExecuteDeleteAsync` on ShiftAssignments | — | 0 `Auto:` rows (the documented limit) |
| **Cap**: one unscoped save of 201 tracked ShiftAssignments (Added) | — | exactly 1 row: `Auto:Bulk`, EntityType `Multiple`, EntityId null, Details `{"v":1,"op":"Bulk","counts":{"ShiftAssignment":{"Added":201}}}` |
| **Switch** off, then on | — | off: 0 `Auto:` rows and identical business data; on (after one refresher tick): rows resume |
| **ADFS success** (user 12 "Dana Levi", desk claim 3) | — | `LoginSucceeded`, `User`, EntityId 12, `"Signed in with ADFS as Dana Levi (12)"`, SubjectUserId 12, CompanyId 3 |
| **ADFS unknown account** | — | `LoginFailed`, `User`, EntityId null, `"Failed ADFS sign-in for an unknown account"`, Details `"FromIp=10.0.0.5"`, CompanyId = the lowest desk id |
| **ADFS secrets** | token `SENTINEL-griffin-token-…`, e-mail `sentinel@adfs.test`, claim values | none of them appears in Action, EntityType, Description or Details of any row |

#### 5.5.3 Contrast per state (A2), built from 5.5.1

For each of the 25 colours, in light and dark:

| State | Expected |
|---|---|
| name cell, chip, worker cube, Month/Week/Day own item, plain item | = the solid column |
| past day (grid, annotations on and off), busy elsewhere, others' item, Month past / other-month day, Week past column | = the pale columns |
| print | 21.00 |
| trainee cube | unchanged |
| uncoloured custom, built-in | unchanged |

All values must be ≥ 4.5.

#### 5.5.4 Tab-gap fixtures (C1, C2)

| Gap | World | Expected |
|---|---|---|
| 1 | Area A1 holds molecules M1 and M2; area A2 holds M3. Type T1 = Area scope, `AreaId` A1, created in M2; T2 = Area scope, `AreaId` A2 | the M1 editor lists T1, not T2; saving {T1} on an M1 tab → true; saving {T2} → false and the whole create rolls back. **Flip:** `ShiftTabServiceTests.cs:195` (type 300, `AreaId = 1`) is now accepted; the refusal case uses `AreaId = 2` |
| 2 | calendar job type J; types HOME, OFFLINE, S (JobTypeId null), R1 (J), R2 (J); tab {R1} | uncovered = {R2}; a Tech calendar (job type null): S is NOT always-on |
| 3 | stored {R1, HOME} | (a) tick R1, R2 → {R1, R2, HOME}; (b) untick all with SR = {R1} → ∅; (c) stored {HOME} only, nothing ticked → {HOME}; a POST adding OFFLINE → ignored |
| 4 | tabs t0, t1 (hidden), t2 in one (molecule, job type); user U remembered t2 | move t0 +1 → t1, t0, t2, normalised 0..2; move t0 −1 when first → unchanged; delta 2 → 400; hide t2 → strip [t0]; U opens Shifts → All; show t2 → U is back on t2; M3's tab from an M1 manager → refused; rows `ShiftTabMoved`, `ShiftTabHidden`, `ShiftTabShown` |
| 5 | person P: home desk D1, live membership D2; tab {D2} | P is on the By Person roster; the anchor validator accepts P; membership `IsDeleted` → not on it; tab {} → everyone |
| 6 | user with `ManageCalendarTabs` for molecule X only, working in a desk of molecule Y | Y is listed and a POST for Y is allowed (owner confirmed keep) |
| 7 | tab with 2 free texts (one with empty `Text`) + 1 cell note | the message contains "2"; a tab without notes → the message is unchanged |
| 8 | he-IL resx | exact strings of §3, gap 8 |
| 9 | desk type "Night" of desk D1, molecule type "Night", area type "Night" of another molecule | "Night — {D1 name}", "Night", "Night — {ShiftScope_Area}" (EN and HE) |

### 5.6 E2E checks on a spare lane

Lanes: A on lane 2, B on lane 3, C on lane 4. Each lane starts from the latest `pt_kit.py snapshot`, then `set-logins`.

**`test_p11a_shift_colours.py`**
1. **Preview.**
   - For `#FFFF00`, `#777777`, `#757575`, `#0000FF`, `#F8F8F8` and `#202A3A`: set the create input, then read the computed `color` of both preview chips. It must equal the 5.5.1 text column.
   - The readout must name black/white and show the ratio (1 decimal).
   - The light warning must show only for `#F8F8F8`, and the dark one only for `#202A3A`.
   - Repeat in the edit modal.
2. **Painted = preview.** Run steps 2-6 for THREE colours: `#777777` (black text), `#3D5A80` (white text) and `#CF0DCC` (the worst case). For each, create a type, assign people on a past day, today and a future day (one with a trainee). On Shifts By Shift and By Person (light and dark via `data-theme`, plus `prefers-color-scheme: dark` with the theme on auto; EN and HE):
   - the computed background of the name cell, chip and worker cube = the fill;
   - the computed `color` of EVERY text element inside them (name, note, time, icon, trainee badge, the grip on hover, the add-trainee button) = the preview's, or its own listed surface pair;
   - their effective opacity is 1: walk up from the element to `<body>`, and multiply every `opacity`; any `filter` on the way must be `none`;
   - contrast computed in the page is ≥ 4.5.
   - Computed `color-mix` values come back as `color(srgb …)`, so parse both formats.
   - Also a Draft-staged chip (Draft mode on, one staged assignment).
3. **Past day, with annotations ON and again OFF** (switch at /Owner/FeatureFlags on the lane), and busy elsewhere (when the snapshot has one): pale background, `var(--text)` colour, effective opacity 1, contrast ≥ 4.5; an uncoloured chip in the same cell is still faded.
4. **Trainee pair:** worker cube filled; trainee cube unchanged (info-soft).
5. **My Desk and Team:** chip filled; legend entry present.
6. **Month, Week and Day:**
   - own item solid with its primary border;
   - others' item pale;
   - a past day and an other-month day in Month, and a past column in Week: the coloured item's effective opacity (ancestor walk) is 1 and its contrast ≥ 4.5; the day number and an uncoloured item in the same cell are still dimmed;
   - in HE, the coloured print edge is on the right.
7. **Print** (`emulate_media(media="print")`): coloured chip background `rgb(255, 255, 255)`, colour `rgb(0, 0, 0)`, `border-inline-start-color` = the fill, on Shifts and Month.
8. **Palette:** set a palette on lane 2's area; in dark mode `getComputedStyle(documentElement).getPropertyValue('--shift-morning')` = the palette value; Month MORNING item `border-inline-start-color` = the palette value (EN); `.busy-badge--home` colour in dark = `--shift-home-text`.
9. **A non-default user theme colour** (theme engine): coloured chips are unchanged.
10. **Regression:** re-run `test_p0_01_appearance.py`, `test_p0_01b_appearance.py` and `test_p0_01b_color_sinks.py`. If the snapshot's `CUSTOM_TACTICAL_MORNING` already has a RowColor (UNVERIFIED), its chips now carry `chip-type-colored`, which is expected.

**`test_p11b_audit.py`**
1. Edit one item of each D27 area on its page: a named row appears in /Admin/AuditLog.
2. Edit a shift type's time: one hand-written row + one `Auto:ShiftType:Modified` row with a Field/Before/After table, readable in dark mode (computed contrast ≥ 4.5).
3. "Hide automatic" hides the auto row; the CSV follows.
4. Commit a draft with 3 changes on Shifts, Chores and On-Call: one summary row each.
5. Approve a vacation that materialises HOME rows: no `Auto:` HOME flood.
6. The shift-history popover shows no `Auto:` rows.
7. Switch `FF_AUDIT_CHANGE_CAPTURE` off at /Owner/FeatureFlags; after 60 s an edit writes no auto row.
8. ADFS cannot run on a lane (no Griffin); it is covered by the unit tests only.

**`test_p11c_tab_gaps.py`**
1. Tick an area-wide shift of a sibling molecule and save.
2. Always-on rows are disabled, with the note.
3. Move a tab left and right; the strip order follows.
4. Hide a tab: it leaves the strip; a user who had it lands on All; Show brings it back.
5. A multi-desk person appears on the second desk's tab in By Person.
6. The delete confirmation counts notes.
7. HE: "דסקים", "הכל".

### 5.7 Edge cases (each is covered by a test or an e2e step)

- **Colour values:**
  - the 20 injection payloads (`;`, `}`, `url(`, quotes, Hebrew, 3/5/7-digit, `#GGGGGG`, full-width letters, `red`, `rgb()`);
  - null, empty and whitespace;
  - lowercase input (stored uppercase);
  - surrounding spaces (trimmed, accepted).
- **Hebrew/RTL:**
  - a Hebrew name in an English preview (`dir="auto"`);
  - the ratio inside `<bdi dir="ltr">`;
  - the print edge on the right;
  - the ◀ ▶ direction;
  - HE Help.
- **Print:** grid and Month/Week/Day, with background printing off (the edge still shows).
- **Dark mode:** explicit `data-theme="dark"`, and `prefers-color-scheme: dark` with the theme on auto.
- **Trainee two-cube chips** in normal and past states.
- **Month/Week dimmed days:** past day, other-month day (v2 .4 opacity), Week past column.
- **User theme presets:** the add-trainee button reads the same under every preset, because it no longer uses `--primary` when not hovered.
- **A Schedule-Table type made outside molecule mode:** not colourable (pinned).
- **Legacy audit Details** of any JSON shape, or not JSON at all.
- **A tracked mass save over the cap** (one `Auto:Bulk` row).
- **Colour equal to the page surface** (`#FFFFFF` light, `#1A2332` dark): a warning, and the 35% outline still marks the chip.
- **Tabs:**
  - a hidden tab that is someone's last tab;
  - hiding the only visible tab (the strip shows only All);
  - moving across a hidden tab.
- **Others:**
  - a collapsed coloured row;
  - a desk-hidden coloured type (not in the legend);
  - an area-wide coloured custom type on another molecule's calendar (painted; the colour belongs to the type);
  - an edit to the same colour in another case (no audit row).

### 5.8 Regression guards (must not change)

- **Pins:**
  - `CalendarGridSwitchOffPinTests`, `LegacyNote*SwitchOffPinTests`, `OnCallSwitchOffPinTests`, `ShiftsDeskHideSwitchOffPinTests`: green with no re-capture;
  - `StoredColorRazorGuardTests`: green with no allow-list change.
- **Existing tests:**
  - `tests/js/fx-final-client-minors.test.js` (the old `readableTextOn` stays as it is);
  - `OverviewLegacyNoteAttributeTests` and `TeamCrossDeskProjectionTests` (builder signature);
  - `AuditLogPageFixesTests`, `AuditLogPageNamesOldRowsTests`, `AuditNoSecretsTests`, `AuditDescriptionsNoBareIdsSourceTests`;
  - `HelpPagesContentTests`, including `TheTabAnswers_NoLongerDescribeTheRetiredModel`;
  - `CalendarAnchorValidatorTests:385-446`;
  - all other `ShiftTabServiceTests` cases.
- **Unchanged files:** `git diff <base>..HEAD --stat` shows NO change to:
  - `wwwroot/css/calendar.css`, `components.css`, `tokens.css`, `justice.css`, `print.css`, `rtl.css`;
  - `wwwroot/js/calendar-quick-entry.js`;
  - `Migrations/`, `Data/AppDbContextModelSnapshot.cs`, the grant seeds;
  - `Pages/Admin/Users.cshtml(.cs)`.
- **E2E:** re-run `test_p0_01_appearance.py`, `test_p0_01b_*`, `test_evt02fx_chip_layout.py` and `test_leg03_legacy_person_notes.py` on the A2 lane.

### 5.9 Manual owner walkthrough

The 15 steps of §6.6, done by the owner on a spare lane after batch R. Every other check is automated.

---

## 6. Win criteria

Each statement is binary. "How" names the evidence the batch report must attach.

### 6.1 Every batch

| Criterion | How |
|---|---|
| RED first | the report lists each new test and the failing run before the fix (name + failure reason) |
| Suite passes with the exact count | serialized run on the merged tip: `Passed: N, Failed: 0, Skipped: 0`, where N = the §5.4 figure (or the controller-adjusted one) |
| Node passes | `node --test tests/js/` = N0 + 48 after A1, unchanged after the other batches, 0 failures |
| No new build warnings | `dotnet build -c Release` warning count ≤ the baseline W0 (captured on `59bdf44` before wave 1), and no warning names a file the batch added or changed |
| resx parity | `PlanElevenResxParityTests` + `AuditCoverageLabelsTests` green; `git diff` shows the same new key names in both resx files |
| Guards hold | §5.8 list green; the protected-file `git diff --stat` is empty |
| No migration, no grant | `git diff --stat <base>..HEAD -- Migrations/ Data/AppDbContextModelSnapshot.cs Data/SeedData/GrantTypeSeed.cs` is empty |
| Security comments | every new `IgnoreQueryFilters()` has `// SECURITY-AUDITED:` (grep of the diff) |
| Review | an Opus review (or the agreed cheaper model for C2) with no open blocker |

### 6.2 Batch-specific

| Batch | Criterion | How |
|---|---|---|
| A1 | the helper returns the 5.5.1 text column for all 26 rows; the minimum over all colours ≥ 4.5825 | `ColorUtilitiesReadableTextTests` |
| A1 | C# and JS agree on the fixture (grid + 127 boundary colours) | the xUnit and Node tests read the same file |
| A1 | the preview's DOM wiring works (events, both id prefixes, modal reuse, "No colour") and the form can actually save "colour on" | `shift-type-colors-bind.test.js`; the hidden-input markup case |
| A1 | a raw read of any new colour member in a CSS context fails the guard | `StoredColorRazorGuardTests` self-tests |
| A1 | built-in types cannot be coloured; another molecule's type cannot be coloured; injected values are refused | `BlueprintsShiftColorEditTests` (403/409/400 cases) |
| A1 | the preview shows the golden text colour in both panes, and the warnings only for `#F8F8F8` (light) and `#202A3A` (dark) | e2e §5.6 a-1 |
| B1 | all 34 D27 handlers write exactly one named row; refused calls write none; ADFS success and failure rows match 5.5.2 | `AuditCoverageD27Tests`, `AuditCoverageGriffinTests` |
| B2 | the spike passed, or the fallback was chosen and the controller wrote a ruling before product code | design note + spike output in the report |
| B2 | the 45 golden rows match; no secret is ever stored; bookkeeping-only saves write nothing; the switch works | `AuditCaptureCatalogGoldenTests`, `…RedactionTests`, `…InterceptorTests`, `…SwitchTests` |
| B2 | exactly one extra `SaveChanges` per business save, in the same transaction; at most 200 rows per save (else one `Auto:Bulk` row); 1,000 scoped entities in < 10 s | `AuditCaptureWritePathBudgetTests`, `AuditChangeCaptureInterceptorTests` |
| B2 | the real `Program.cs` wiring captures; a failing flag read never stops the host; a re-seed never re-enables the switch | `AuditCaptureBootTests`, `AuditCaptureSwitchTests`, `FeatureFlagSeedAuditCaptureTests` |
| B2 | every captured property is classified by a person | `AuditCaptureInventory.txt` matches the model (redaction test) |
| C1 | gaps 1-4, 7-9 behave as in 5.5.4; gap 6 is unchanged; `ShiftTabServiceTests:195` is flipped exactly as planned | C1 test files |
| A2 | every state of 5.5.3 is ≥ 4.5 in both themes, for black-text and white-text colours, with effective opacity 1 (ancestor walk) | `ShiftTypeColorContrastTests`, `ShiftTypeColorCssScopeTests` + e2e §5.6 a-2..a-7 |
| A2 | the painted text colour equals the preview's for the same colour | e2e §5.6 a-2 |
| A2 | the palette applies in dark mode, the Month/Week/Day edges show in EN, and the dark text pins hold | `AreaPalette*Tests` + e2e a-8 |
| B3 | a Draft commit = one summary row and no auto rows; suppress-only sites write no auto rows; the details table is readable in dark mode | `AuditBulkScopeTests`, `AuditDetailsDarkContrastTests`, e2e b-2/b-4 |
| C2 | multi-desk people appear on their second desk's tab, and the validator agrees | `ShiftTabRosterMembershipTests` + e2e c-5 |
| R | Help and release notes EN/HE updated; FinalProductPublish regenerated by the script on a clean tree; `packages.lock.json` reverted; no `packages/*.zip` committed | controller checklist |

### 6.3 Per group

| Group | Done when |
|---|---|
| A — colours | A1 + A2 merged; every requirement R-A1..R-A5 is traceable to a passing test; every colour of 5.5.1 is ≥ 4.5 in every state and theme (unit + browser); preview = painted; the palette fixes work; the Help answer is in EN + HE |
| B — audit | B1 + B2 + B3 merged; audit rows exist for every D27 area and for ADFS sign-ins, and never for a failed call; automatic before/after rows exist for all 45 types; no secret appears in any stored before/after (sentinel tests + the person-classified frozen inventory); the bulk, cap and Draft rules hold; the viewer shows the table, never fails on old Details, and can hide auto rows |
| C — tabs | C1 + C2 merged; each of the 9 gaps has a passing fixture (gap 6 = the guard); Help EN/HE is updated and `HelpPagesContentTests` is green |

### 6.4 Whole plan

| Criterion | How |
|---|---|
| Suite **10,370 / 10,370** and Node N0 + 48 on the final `notes-excel` tip. A different figure passes only if every difference was itemized per file in a batch report and accepted by the controller BEFORE that batch merged | one serialized run after R |
| No new build warnings vs W0 | build log |
| All three e2e scripts green on spare lanes, plus the §5.8 e2e re-runs | `run_e2e.py` output |
| Owner acceptance checklist passed | §6.6, signed off by the owner in chat |
| Release notes EN/HE + Help EN/HE updated | diff |
| Every UNVERIFIED item of this plan resolved and noted in the batch reports | report text |

### 6.5 What counts as NOT done

- A test count lower than expected, or different without an itemized reason.
- Any switch-off pin re-captured, or a `StoredColorRazorGuardTests` allow-list change.
- Any coloured state with text contrast below 4.5 : 1 in either theme, or any coloured surface whose effective opacity (ancestor walk) is below 1 in a state the e2e visits. The visited states are normal, hover, today, past with annotations on and off, busy elsewhere, Draft-staged, trainee pair, Month past / other-month, Week past, `.other`, and print.
- The preview and the painted cell showing different text colours for the same colour.
- A built-in, HOME, OFFLINE or Tech shift painted by this feature.
- Any edit to `calendar.css`, `components.css`, `tokens.css`, `justice.css`, `print.css`, `rtl.css` or `calendar-quick-entry.js`.
- A migration or a grant added.
- A D27 area or an ADFS outcome without a row.
- Any secret, announcement text or e-mail message found in a stored before/after.
- Automatic capture code merged before the B2 spike result and the controller's go.
- Help or release notes not updated in both languages.
- Lane 1 or :5000 touched.
- `packages/*.zip` committed.
- The implementation handoff prompt written by an agent instead of the controller.

### 6.6 Definition of done, and owner acceptance checklist

**Definition of done.**
- All 7 batches are merged `--no-ff` into `notes-excel` after their reviews.
- The final tip passes 10,370 / 10,370 xUnit (or the figure the controller accepted per §6.4) and N0 + 48 Node, with no new warnings.
- The three e2e scripts are green.
- R is done: Help, release notes, version, FinalProductPublish.
- The owner has passed the checklist below.
- The controller has recorded a D-row.

**Owner acceptance checklist.** Use a spare lane (2-5) started from the latest playtest snapshot, signed in as a user who may create and edit shift types, manage tabs and read the audit log. The controller names the account.

| # | Do this | You should see |
|---|---|---|
| 1 | Blueprints → new shift type, name it in English and Hebrew, untick "No color", pick bright yellow | the preview shows your shift's name on yellow with **black** text in both the Light and Dark boxes, and "contrast 19.6:1" |
| 2 | Pick dark navy, then a very light grey (almost white) | navy → **white** text; light grey → a note that it is very close to the background in light mode |
| 3 | Pick a mid grey and create the shift type | the new row shows a grey swatch and an "Edit color" button |
| 4 | Click "Edit color", choose purple, Save | the preview updated while you chose; the row swatch is purple |
| 5 | Audit log | a row "Shift type color changed … from #… to #…" |
| 6 | Shifts calendar, By Shift, assign two people to the new shift today | the shift's name cell and both person boxes are purple with readable white text; a colour key on the toolbar lists the shift |
| 7 | Switch to dark mode | the same purple, the same readable text; the rest of the page is dark |
| 8 | By Person view; add a trainee to one of them | the person half of the box is purple, the trainee half looks as before |
| 9 | Look at a past day with this shift | a paler purple with normal dark (or light) text, fully readable |
| 10 | My Desk, Team, then Month/Week/Day (also in Hebrew); in Month, look at a past day and a day of last month | the shift is purple everywhere; your own item is solid, other people's items are paler; on past and last-month days the purple item is readable while the day number stays faded |
| 11 | Print preview (Ctrl+P) on Shifts and Month | black text on white, with a thick purple edge (on the right in Hebrew) |
| 12 | Area palette: change the morning colour, then view Month in English, light and dark | morning items show the palette edge in both modes |
| 13 | Edit a home type, an approval rule and a distribution list; open the audit log | one named row for each, plus "Automatic: … changed" rows whose details show Field / Before / After, readable in dark mode; "Hide automatic" hides them |
| 14 | Shifts in Draft mode: make 3 changes, commit | ONE audit row "Draft committed … 3 changes" |
| 15 | Tabs admin: tick an area-wide shift, move a tab left, hide another, then open Shifts | the area-wide shift appears on that tab; the order changed; the hidden tab is gone from the strip and comes back when shown |

---

## 7. Risks, rollback, performance and storage

**Risks and mitigations:**
- **Re-entrant save (B2).** Mitigation: the spike is step 0, with a fallback that shares the connection and transaction, and a stop if both fail. The deadlock test must finish in < 5 s.
- **Noise.** Auto rows outnumber hand-written ones. Mitigations:
  - bookkeeping-only saves write nothing;
  - the viewer filter;
  - the label helper;
  - the ShiftHistory exclusion.
- **Missed secrets.** Mitigations:
  - the model-enumeration redaction test;
  - the AppUser property allow-list;
  - changed-only text for `Announcement.Content` and `EmailTemplateCustomization.CustomMessage`.
- **Invisible bulk writes** (147 `ExecuteUpdate/Delete`). Accepted (D25/04 plan). It is stated on the audit page and pinned by a test.
- **Draft commit rollback.** The summary row is written only after `Complete()`, which follows `tx.CommitAsync()`.
- **Existing coloured custom types.** A `CUSTOM_` type that already has a `RowColor` (none is written by the app today, but older data could hold one) will start painting solid after A2.
  - R runs a read-only check on a pt_kit snapshot: `SELECT Id, Key, RowColor FROM ShiftTypes WHERE Key LIKE 'CUSTOM_%' AND RowColor IS NOT NULL`.
  - The result goes in the release notes. Nothing is changed automatically.
- **`:has()` support.** Browsers without it keep today's fade for coloured chips in past cells (graceful). The app already relies on `:has()` in 31 places.
- **Palette in dark mode.** Light-tuned palette colours now show in dark mode as fills and edges. Text uses are pinned to the `-text` partners (A.3.8).
  - A new text use added later is caught by `AreaPaletteDarkTextPinTests`. That test may fail on Justice CSS that uses a palette colour as text; the fix is a pin, and the controller tells the Justice planner.
- **Theme engine.** `--primary` follows the user's theme preset, and half the presets give primary-on-surface below 4.5 : 1. Inside coloured chips the add-trainee button therefore uses `var(--text)` on `var(--surface)` when not hovered. Outside coloured chips nothing changes; that is a pre-existing issue, outside this plan.
- **Month/Week dimmed ancestors.** The `!important` ancestor restore is the one place where our file overrides app rules by force. It applies only to a day cell or column that holds a coloured item (`:has`), and it re-applies today's dimming to everything else inside. A CSS test pins the copied values, so a later change to the original values shows up as a failing test.
- **The frozen audit inventory** must be updated by hand whenever a captured entity gains a property. That is the point (a person classifies every new field), and the failure message says which line to add.
- **Pins.** All markup is conditional on new data. A changed pin means a bug, not a re-capture.
- **Hidden tab after a rollback.** If C1 were reverted after someone hid a tab, the tab would stay hidden with no UI to unhide it. Rollback must first run `UPDATE ShiftTabs SET IsActive=1` (one line in the release-notes runbook).
- **Gap 5** widens tab rosters for multi-desk people: a visible behaviour change, called out in the owner brief.

**Rollback per batch:** revert the `--no-ff` merge commit.
- Colours: the data stays in `RowColor`. After a revert, By Person chips of coloured custom types keep the old 3px edge, which is harmless.
- PT-26: switch `FF_AUDIT_CHANGE_CAPTURE` off at /Owner/FeatureFlags (≤ 60 s, no restart) before considering a revert.
- No migrations, so there is nothing to undo in the schema.

**Performance:**
- Colours: no new query; the type is already loaded at every site.
- Legend: one in-memory pass.
- The `ReadableTextOn` call is a few float operations per drawn type.
- PT-26: per business save that touches catalog entities, +1 INSERT batch and ≤ 1 actor SELECT per request. Other saves: one change-tracker pass.
- C2: +1 membership query per Shifts By-Person render with a tab active, and +1 per anchor validation.

**Storage (host 70 GB):**
- An auto row is ~0.5-1.5 KB (Details ≤ 4 KB).
- A busy molecule at ~5,000 tracked changes a day makes ~150 MB a month. Only the current and previous month stay in the DB (R170); zipped months compress about 10×.

**FinalProductPublish.**
- Regenerate it only in batch R: `scripts/Update-FinalProductPublish.ps1 -Version <x> -SkipTests -SkipGit -Confirm:$false` on a clean tree.
- It exits 255, so read the log. Revert `packages.lock.json`. Never commit `packages/*.zip`. The untracked 6.2.1 zips stay where they are.
- Suggested version: 6.3.0 (new features, no breaking change, no migration). The controller decides.

---

## 8. Decisions

**Owner decisions (recorded 2026-12-16):**

| | Decision | Where it lands |
|---|---|---|
| OD-1 | Solid fill; text fully readable; live preview | A.1, A.3.1-A.3.6 |
| OD-2 | Fix both palette bugs | A.3.8, inside batch A2 |
| OD-3 | D27 entities on the capture list; announcement and e-mail texts changed-only | B2 allow-list and redaction |
| OD-4 | Keep tab gap 6 | §3 row 6 + guard test |

**Owner decisions still open: none.**

**Planner decisions** (listed so the owner can object):
- Built-in, Tech, HOME and OFFLINE types cannot be coloured.
- The Schedule Table "new custom type" starts uncoloured. One made outside molecule mode stays uncoloured, because Blueprints neither lists nor edits it today; changing that is out of scope.
- Faded Month/Week days hold a readable coloured item: only that item is restored, and the rest of the day stays faded.
- The print "mine" bar stays on the physical left in Hebrew (pre-existing print.css rule, not edited).
- More than 200 automatic changes in one unscoped save are summarised in one row.
- Only the name cell and person boxes are painted, not whole day cells.
- Faded states (past days, busy elsewhere, others' items) use the paler shade with normal text instead of greying the text.
- Print shows a coloured edge on white instead of the fill.
- The legend uses a border-drawn swatch.
- In dark mode, the palette's text uses keep their readable `-text` colours.
- ADFS sign-ins reuse the `LoginSucceeded`/`LoginFailed` actions.
- "Apply e-mail template to all desks" writes one row.
- Bookkeeping fields (`CreatedAt`, `UpdatedAt`, …) are not recorded as changes.
- Multi-desk people appear on each of their desks' tabs (gap 5).
- The admin tab hints say "הכל" like the pill.
- The audit viewer can hide automatic rows (shown by default).

---

## 9. How this plan was checked (review log)

**Round 1 (tint design).** Three read-only sonnet helpers:
1. an audit write-path sweep;
2. a colour inventory;
3. an adversarial review.

Ten defects were fixed:
- `ShiftTabServiceTests:195` flips;
- the `.personal` gradient and print `!important`;
- the legend carrier;
- the `_Layout` link placement;
- one `<tr>` builder;
- trainee chips;
- the gap 3 rule;
- the Help sentences replaced;
- `OrdinalIgnoreCase`;
- the D27 action count is 34.

**Round 2 (solid fill).** Two read-only sonnet helpers:
1. a CSS state inventory for chips, cells, row labels, Month/Week/Day, print and legends;
2. the JS/Node/parity facts.

Planner re-checks found:
- **Corrected finding:** in English no palette colour reaches Month/Week/Day at all (not only Afternoon).
- The old JS `readableTextOn` bottoms out at 4.12 : 1, so it is not reused.
- The faded states would break readability, so the pale look was chosen. Ancestor opacity cannot be undone by a child, so the fix uses `:has()`.
- White text would vanish on paper, so print uses an edge.
- Remove buttons are opaque already; only add-trainee needed a surface.
- Nine dark-mode text uses of palette colours, so pins were added.
- The theme engine never touches `--surface`/`--text`.
- The bookkeeping and concurrency fields would flood the log, so they are ignored.
- The real property names: `Announcement.Content` and `EmailTemplateCustomization.CustomMessage`.
- 26 entity labels are missing.

**Round 3 (adversarial solid-fill pass + test-design attack).** Two read-only sonnet helpers.

The planner re-read the code behind every finding before taking it in.
- These were confirmed by the planner: `site.css` :798-815 and :4095-4110, `calendar.css` :1037 and :4841-4846, `calendar-row-reorder.js` :175-186, `Blueprints.cshtml.cs` :196-201, `ShiftTypeEditPolicy.cs` :38-44, `print.css` :22-25 and :1329-1340, `components.css` :1972-1980, `StoredColorRazorGuardTests.cs` :58-59, `FeatureFlagSeed.cs` :135-139, `tests/js/fake-dom.js`, `ServerBootSmokeTests`, and the threshold search.
- `Table.cshtml:2061` was confirmed too. The theme-preset ratios are taken from the reviewer, and the fix removes the dependency on them.

*Design review (solid fill)*, 8 findings, all taken:
1. **High:** Month/Week dim the day ANCESTOR (past .55/.6, other-month .6/.4, Week past .7). An item rule cannot undo it, so coloured items fell to about 1.4-3.6 : 1. Fixed with a `:has()` ancestor restore + re-dim (A.3.5), a CSS test and an e2e ancestor walk.
2. The add-trainee `--primary` text fails for half the theme presets. Fixed: `var(--text)` on `var(--surface)` when not hovered.
3. The pale selectors were (0,4,0), tying the solid rule. Fixed: `:not(.has-trainee)` added → (0,5,0); a single `--stc-bg`/`--stc-ink` declaration per surface; a specificity test.
4. A Schedule-Table type made outside molecule mode is neither listed nor editable in Blueprints. This resolved an UNVERIFIED item: documented, pinned by a test, Help corrected, owner brief note.
5. The JS-injected row grip on the fill (1.0-1.8 : 1). Fixed with an ink rule + full opacity on hover.
6. The Day palette edge shrank from 6px to 4px. Fixed.
7. Legend: `role="group"`; wrap in the My Desk legend.
8. The print rationale was corrected (print.css forces exact colour). The "mine" bar is kept and its RTL side is noted as pre-existing.

*Test-design attack ("which realistic bugs would still pass?")*, 16 gaps plus count errors, all taken:
- Month/Week sinks invisible to the guard → regex widened (+4) + `ShiftTypeColorRazorSinkTests` (+5).
- `bindPreview` untested → Node bind tests (+6) + the hidden `NewShiftNoColor=false` input case (+1).
- e2e only used black-ink colours → three colours and every text element, annotations on and off.
- Edit job-type 403 + cache verifies (+4) + the null-molecule Table type (+1).
- Palette background uses → inventory test (+1).
- Draft-staged chip (+1).
- No wiring test → `AuditCaptureBootTests` (+2).
- The refresher could stop the host; missing row; re-seed → try/catch design + tests (+3).
- Interceptor lifecycle (+4) + the new 200-row cap (+1); bulk-scope leaks and summed counts (+4).
- The tautological redaction test → a person-classified frozen inventory (+1); the generic golden made non-vacuous (excludes keys, FKs, CompanyId, IsDeleted) + expected id columns.
- Only 8 of 34 B1 failure paths tested → +26.
- Details parsing of legacy shapes (+8) and surrogate/escaping (+3).
- "One INSERT batch" was not measurable → "one extra SaveChanges" + a 1,000-entity time bound (+1).
- Tabs: job-type isolation, Tech, ties, no-op audit (+4), hidden tab by URL and annotation write (+2), IDOR moved to the page layer (+5 net), gap 1/3/7 edge cases (+4), the Hebrew typo "קודימה" → "למקום הקודם/הבא" + exact-string test (+1); validator refuses a deleted membership (+1).
- Count fixes: the B3 parity list had 11 keys for "+12" (now 12 with `AuditAuto_BulkLabel`); "other 25" → 29; the nearest threshold colour is `#CF0DCC` (+6.0e-9), not `#038901`; the Node arithmetic made explicit; the seed test file named.

New total: **+732 → 10,370**, and Node **+48**.

**Still UNVERIFIED** (each has a named check):
- the B2 re-entrant save (spike, step 0);
- whether a GriffinCallback branch refuses a KNOWN user (B1 reads :162-233);
- whether the e2e snapshot's custom type carries a RowColor (A2 e2e re-run);
- the theme-preset ratios for `--primary` (reviewer-computed; the design no longer depends on them).
