# notes-excel E2E harness (isolated instance)

Every browser test of the calendar Notes & Excel-like redesign runs through this harness against an **isolated
ShiftManager instance on `127.0.0.1:5199`** with a **fresh copy of a frozen DB snapshot**. It never touches the
developer's app (`:5000`) or the dev `app.db` (the snapshot reads it once, `mode=ro`, through the SQLite online-backup API).

Plain Python + Playwright (no pytest) and Windows PowerShell 5.1 (`pwsh` is not installed). All commands below run from the
repository root.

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

# 2. preflight (proves the DB wiring) + all tests
python tests\e2e\notes-excel\run_e2e.py
python tests\e2e\notes-excel\run_e2e.py --only "smoke*"        # glob on the test name
python tests\e2e\notes-excel\run_e2e.py --tag smoke            # tests carrying a tag
python tests\e2e\notes-excel\run_e2e.py --list

# 3. when done
powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\stop_isolated.ps1
```

After a JS/CSS change: **stop -> republish -> start** (run `run_isolated.ps1 -KeepDb` to keep the data), then confirm a
literal of the new code in what the instance serves: `ui.served_literal("/js/calendar-quick-entry.js", "<new literal>")`.
Static files are minified at build time and a running instance serves its own published copy.

### `run_isolated.ps1` modes

| Option | Meaning |
|---|---|
| *(none)* | Build the current checkout (uncommitted changes included, recorded as `buildDirty`) -> `%TEMP%\sm-notes-pub`. |
| `-Build <sha>` | Check the commit out with `git worktree add --detach %TEMP%\sm-notes-wt\<sha>` (your working tree is never touched) and publish to `%TEMP%\sm-notes-pub-<sha>`. |
| `-KeepDb` | Restart on the existing copy (no new copy). The HMAC secret is reused so API keys created earlier still work. |
| `-CopyOnly` | Make the fresh copy and stop; nothing is started. For fixtures that must write to a **stopped** copy. |
| `-SourceDb <path>` | Copy something other than the frozen snapshot (recorded as `sourceIsFrozenSnapshot=false`). |
| `-Environment Development\|Production` | Development (default) runs the dev seeders. Production = release state: no dev seeders (personas come from the snapshot), plain HTTP (`EnableHttpsRedirection=false`). |
| `-Mail` | Start `mail_sink.py` on `127.0.0.1:5299` and point `Email__Enabled/ApiUrl/ApiKey/FromAddress` at it. Without `-Mail`, `Email__Enabled=false`. |

Every mode passes a per-run `ApiKeyHmacSecret` (Production refuses to start without one; API keys the data generator creates
must be hashed with the same secret - it is in `sm-notes-env.json`, field `hmacSecret`). The apphost is started detached from
your terminal's pipes, so a caller waiting for end-of-output (`| tee`, an agent tool) returns as soon as the instance is ready.

Safety rules baked in (CLAUDE.md section 3): the script stops only the process **LISTENING on exactly `127.0.0.1:5199`**, by PID,
and only after verifying its executable is `ShiftManager.exe` under `%TEMP%\sm-notes-pub*`. Anything else on that port is reported
(PID + path) and **never killed** (exit 2); a listener on another address is reported too (exit 3). Nothing is published into a
running instance's folder. A locked file / file in use stops the run with `BLOCKED` (exit 5) - there is no retry.

`stop_isolated.ps1 -RemoveWorktrees` also removes the `-Build` checkouts under `%TEMP%\sm-notes-wt`.

### Files written outside the repository

| Path | Content |
|---|---|
| `%TEMP%\sm-notes-env.json` | `SM_BASE`, `SM_DB`, `SM_EVID`, `pid`, `running`, `buildSha`, `environment`, `connectionString`, `hmacSecret`, source hash, mail sink, timings. Written by `run_isolated.ps1`, read by `common.py`. |
| `%TEMP%\sm-notes-db\app.db` | The isolated database (the only place a test may write). |
| `%TEMP%\sm-notes-src\app_<date>.db` | The frozen snapshot. |
| `%TEMP%\sm-notes-evid\<run id>\` | Evidence of one run: `summary.json`, per-test JSON, screenshots, `fixture_writes.jsonl`. |
| `%TEMP%\sm-notes-logs\` | `instance.out.log` / `instance.err.log`, publish logs, mail sink logs. |

## Modules

| File | Purpose |
|---|---|
| `common.py` | Reads `sm-notes-env.json`; **aborts if `SM_DB` differs from the connection string the instance was started with**, is outside `%TEMP%\sm-notes-db`, or the base URL is not `http://127.0.0.1:5199`; redaction (tokens, passwords, API keys, the known secrets); evidence folder; personas (emails only); relative dates (`future_week_start()`). |
| `db.py` | Read helpers (`q`, `scalar`, `count`, ... always `mode=ro`); `fixture_write(sql, params, label="QA-...")` - the only write path, refuses any file outside `%TEMP%\sm-notes-db`, accepts only INSERT/REPLACE/UPDATE/DELETE, requires inserts to carry the `QA-` label and logs every write; `backup_db` (online backup; also `python db.py backup SRC DST`). |
| `ui.py` | `login`, personas, `goto`, `reveal_row` (lazy rows), `search_select` (SearchableSelect driver), Quick Entry helpers, `served_literal`, `poll_until`, `NetLog`, `ReloadWatch`, `api_post`, axe helpers. |
| `run_e2e.py` | Preflight, discovery (`test_*.py` exposing `run(ctx)`), `--only/--tag/--list/--headed`, `summary.json`. Exit 0 green, 1 failure/error/nothing passed, 2 preflight failed, 3 configuration problem. |
| `set_switch.py` | Flips a flag through Owner -> Feature Flags without a restart and measures the time until `<html data-calendar-modes>` shows it. See *Status*. |
| `mail_sink.py` | Local mail API sink (`read_mail()` to assert). |
| `test_smoke_recon.py` | Login + BV-01-equivalent recon of the six calendar views (relative dates, read-only). |
| `test_harness_ui.py` | Self-check of the `ui.py` helpers. |
| `lib/axe.min.js` | axe-core 4.10.2 (the app CSP blocks CDNs). Inject it only in a context created with `bypass_csp=True`. |

The preflight writes one `QA-` day note through the instance's own API, finds it in `SM_DB`, and removes it again - a run
aborts (exit 2) if the harness is not reading the database the instance writes to.

## Rules every test follows

* **No fixed sleeps.** Use `wait_for_function` / `expect_response` / `poll_until`. A `wait_for_function` predicate must be
  synchronous - Playwright does not await a returned Promise, so an `async` predicate "passes" immediately; use `ui.poll_until`
  for conditions that need `fetch`.
* **Reload rule.** Overview, On-Call and Chores call `location.reload()` on live events while the annotation switch is off.
  Run API calls from the Shifts page (`ui.goto_actor_page`) and wait for live events on `/My` (`ui.goto_listener_page`);
  `ui.api_post` refuses to run on a reload-prone page.
* **Lazy rows** hide rows past ~50 until scrolled: `ui.reveal_row` before touching a row by id.
* **SearchableSelect** needs real interaction: `ui.search_select` (click, type, click the option), never `select_option`.
* **CSP.** The app blocks CDN scripts and `eval`; axe is injected from `lib/` only in a `bypass_csp` context.
* **Fixed dates go stale.** Use `common.future_week_start()`; never `2026-11-01`.
* **Personas are listed without passwords** (`common.PERSONAS`); the password always comes from `SM_TEST_PWD`.

## Git Bash notes

* Paths that start with `/` are rewritten by MSYS: prefix commands with `MSYS_NO_PATHCONV=1` when you pass them (e.g. `/Calendar/Shifts`).
* Heredocs containing quotes break easily: write multi-line scripts to a file instead.
* The PowerShell scripts are plain ASCII (Windows PowerShell 5.1 reads BOM-less files in the ANSI code page).

## Status of `set_switch.py`

`FF_CALENDAR_ANNOTATIONS` and `<html data-calendar-modes>` do not exist yet (P0-05 adds them). Until then only the Owner-page
toggle is proven (on an existing, behaviourally inert flag, with `--no-probe` and with a generic attribute probe); the
`data-calendar-modes` probe itself is **unproven until P0-05**.
