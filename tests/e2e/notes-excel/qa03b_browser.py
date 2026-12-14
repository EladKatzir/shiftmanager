"""QA-03b release drills - browser-side helpers (lane 1 only).  Every command prints one JSON document and writes it to the evidence folder.

    backup                 Owner -> Backup: create, DOWNLOAD (the off-server copy), verify (sha256 + integrity_check + Users count), delete the copy in Backups\\
    warm PHASE             RT-15: PHASE=old (on the previous build) fills a persistent browser profile; PHASE=new (after the upgrade) reloads NORMALLY and
                           records what the browser asked the server, what it got (200/304/cache) and whether calendar.css / site.css are the served ones
    core NAME              core flows on whatever build is running: login (owner, molecule admin), the calendar pages, console / 5xx watch, a legacy day note
    oldtabs-open           daemon: opens old Overview / Shifts / Chores tabs on the RUNNING build (the previous package) and keeps them open
    oldtabs-do ACTION      talk to the daemon (save-overview | day-note | text-entry | report | quit)

Not a pytest suite: plain Playwright like the rest of the harness.  Password from SM_TEST_PWD (never printed).
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import sqlite3
import sys
import time
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
if os.environ.get("SM_LANE", "1") not in ("1", ""):
    raise SystemExit("qa03b_browser.py works on lane 1 only; refusing")
os.environ["SM_LANE"] = "1"

from playwright.sync_api import sync_playwright, Error as PlaywrightError  # noqa: E402

import common  # noqa: E402
import db  # noqa: E402
import ui  # noqa: E402
from qa03b_oldtabs import RECORDER_JS  # noqa: E402

TEMP = common.TEMP_DIR
SCRATCH = os.path.join(TEMP, "sm-qa03b")
OFFSERVER = os.path.join(SCRATCH, "offserver")
CTL = os.path.join(SCRATCH, "ctl")
EVID_OUT = os.environ.get("QA03B_OUT") or os.path.join(common.TEMP_DIR, "sm-qa03b", "evidence")


def write_out(name, obj):
    os.makedirs(EVID_OUT, exist_ok=True)
    path = os.path.join(EVID_OUT, name if name.endswith(".json") else name + ".json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(common.redact_obj(obj), f, ensure_ascii=False, indent=1, default=str)
    return path


def emit(name, obj):
    write_out(name, obj)
    common.report(obj)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


class Watch:
    """Console errors, page errors, failed requests and 5xx responses of every page of a context."""

    def __init__(self, context, label):
        self.label = label
        self.console, self.pageerrors, self.failed, self.s5xx = [], [], [], []
        context.on("page", self._page)
        for p in context.pages:
            self._page(p)

    def _page(self, page):
        page.on("console", lambda m: self.console.append({"type": m.type, "text": common.redact(m.text)[:300], "url": page.url.replace(ui.base(), "")[:80]}) if m.type == "error" else None)
        page.on("pageerror", lambda e: self.pageerrors.append(common.redact(str(e))[:300]))
        page.on("requestfailed", lambda r: self.failed.append({"url": r.url.replace(ui.base(), "")[:100], "err": (r.failure or "")[:80] if isinstance(r.failure, str) else str(r.failure)[:80]}))
        page.on("response", lambda r: self.s5xx.append({"url": r.url.replace(ui.base(), "")[:100], "status": r.status}) if r.status >= 500 else None)

    def summary(self):
        return {"consoleErrors": self.console[:20], "pageErrors": self.pageerrors[:20], "failedRequests": self.failed[:20], "responses5xx": self.s5xx[:20]}


# ---------------------------------------------------------------------------------------------------------------------------- backup
def cmd_backup(args):
    out = {"step": "Owner -> Backup", "build": common.load_config().build_sha}
    live_users = db.scalar("SELECT COUNT(*) FROM Users")
    os.makedirs(OFFSERVER, exist_ok=True)
    backups_dir = os.path.join(os.path.dirname(db.db_path()), "backups")
    before = set(os.listdir(backups_dir)) if os.path.isdir(backups_dir) else set()
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        ctx, page = ui.open_persona(browser, "owner2", accept_downloads=True)
        try:
            ui.goto(page, "/Owner/Backup")
            t0 = time.monotonic()
            page.locator('form[method="post"] button:has(> *), form[method="post"] button').filter(has_text=re.compile("Create|New Backup|גיבוי", re.I)).first.click()
            page.wait_for_load_state("networkidle")
            out["createSeconds"] = round(time.monotonic() - t0, 2)
            dlg = page.locator(".modal--feedback.is-open")
            if dlg.count():        # the "Backup created successfully" confirmation covers the page until it is dismissed
                out["confirmation"] = (dlg.first.inner_text() or "").strip()[:120]
                dlg.locator(".modal__footer button").first.click()
                page.wait_for_function("() => !document.querySelector('.modal--feedback.is-open')")
            links = page.locator('a[href*="handler=DownloadBackup"]')
            names = [re.search(r"backupFileName=([^&]+)", links.nth(i).get_attribute("href")).group(1) for i in range(links.count())]
            new = [n for n in names if n.startswith("backup_") and n not in before]
            out["listedBackups"] = names
            if not new:
                raise RuntimeError("the Backup page lists no new backup_*.db after Create New Backup")
            name = sorted(new)[-1]
            out["backupFile"] = name
            t1 = time.monotonic()
            with page.expect_download() as dl:
                page.locator('a[href*="backupFileName=%s"]' % name).first.click()
            dst = os.path.join(OFFSERVER, name)
            dl.value.save_as(dst)
            out["downloadSeconds"] = round(time.monotonic() - t1, 2)
            page.screenshot(path=os.path.join(EVID_OUT, "backup_page_after_create.png"))
        finally:
            ctx.close()
            browser.close()
    server_copy = os.path.join(backups_dir, name)
    out["serverCopyBytes"] = os.path.getsize(server_copy)
    out["offServerCopy"] = dst
    out["offServerBytes"] = os.path.getsize(dst)
    out["sha256ServerCopy"] = sha256(server_copy)
    out["sha256OffServerCopy"] = sha256(dst)
    out["sizeEqual"] = out["serverCopyBytes"] == out["offServerBytes"]
    out["sha256Equal"] = out["sha256ServerCopy"] == out["sha256OffServerCopy"]
    con = sqlite3.connect("file:%s?mode=ro" % dst.replace("\\", "/"), uri=True)
    out["integrity_check"] = con.execute("PRAGMA integrity_check").fetchone()[0]
    out["usersInBackup"] = con.execute("SELECT COUNT(*) FROM Users").fetchone()[0]
    out["usersLive"] = live_users
    out["historyTopInBackup"] = [r[0] for r in con.execute("SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 2")]
    con.close()
    out["opensAndMatches"] = out["integrity_check"] == "ok" and out["usersInBackup"] == out["usersLive"]
    # RUNBOOK A.2 step 4: the only copy must be the off-server one - delete the copy in Backups\ (file-system delete of that exact file)
    os.remove(server_copy)
    out["serverCopyDeleted"] = not os.path.exists(server_copy)
    emit("d4_backup", out)
    return 0 if out["opensAndMatches"] and out["sha256Equal"] else 1


# ---------------------------------------------------------------------------------------------------------------------------- RT-15 warm cache
WARM_PAGES = ["/Calendar/Shifts", "/Calendar/Chores", "/Calendar/Overview", "/Calendar/OnCall"]
WATCH_RE = re.compile(r"/(css|js)/")


def served_hash(path_with_query):
    """SHA-256 of what the server serves RIGHT NOW for that URL (fresh request, no cache)."""
    req = urllib.request.Request(ui.base() + path_with_query, headers={"Cache-Control": "no-cache"})
    with urllib.request.urlopen(req, timeout=30) as r:
        return hashlib.sha256(r.read()).hexdigest()[:16], dict((k.lower(), v) for k, v in r.headers.items() if k.lower() in ("cache-control", "etag", "last-modified"))


def cmd_warm(args):
    prof = os.path.join(SCRATCH, "prof", "warm")
    os.makedirs(prof, exist_ok=True)
    out = {"phase": args.phase, "build": common.load_config().build_sha, "pages": {}}
    with sync_playwright() as pw:
        ctx = pw.chromium.launch_persistent_context(prof, headless=True, viewport={"width": 1600, "height": 1000})
        ctx.set_default_timeout(20000)
        try:
            page = ctx.pages[0] if ctx.pages else ctx.new_page()
            cdp = ctx.new_cdp_session(page)
            cdp.send("Network.enable")
            log = []

            def on_resp(p):
                u = p["response"]["url"]
                if WATCH_RE.search(u):
                    log.append({"url": u.replace(ui.base(), ""), "status": p["response"]["status"], "fromDiskCache": p["response"].get("fromDiskCache", False),
                                "fromPrefetchCache": p["response"].get("fromPrefetchCache", False), "protocol": p["response"].get("protocol"),
                                "cacheControl": (p["response"].get("headers") or {}).get("Cache-Control")})
            cdp.on("Network.responseReceived", on_resp)
            # log in only if the profile has no session (cookies survive in the profile)
            page.goto(ui.base() + "/Calendar/Shifts", wait_until="domcontentloaded")
            if "/Auth/Login" in page.url:
                page.fill('input[name="Email"]', common.persona_email("moladmin_oren"))
                page.fill('input[name="Password"]', common.get_password())
                with page.expect_navigation(wait_until="domcontentloaded"):
                    page.evaluate("() => document.querySelector('form.auth-form').submit()")
            page.wait_for_load_state("networkidle")
            for pth in WARM_PAGES:
                log.clear()
                page.goto(ui.base() + pth, wait_until="domcontentloaded")   # a NORMAL navigation (what F5 / a link click does), never a hard refresh
                page.wait_for_load_state("networkidle")
                css_links = page.evaluate("() => Array.from(document.querySelectorAll('link[rel=stylesheet]')).map(l => l.getAttribute('href'))")
                out["pages"][pth] = {"finalUrl": page.url.replace(ui.base(), ""), "stylesheets": css_links,
                                     "assetResponses": [dict(e) for e in log], "assetCount": len(log)}
            # what does THIS browser's HTTP cache hold for the key stylesheets, compared with what the server serves now?
            page.goto(ui.base() + "/Calendar/Shifts", wait_until="domcontentloaded")
            page.wait_for_load_state("networkidle")
            links = page.evaluate("() => Array.from(document.querySelectorAll('link[rel=stylesheet]')).map(l => l.getAttribute('href')).filter(h => /site\\.css|calendar-annotations\\.css|calendar-assignment-details\\.css/.test(h))")
            probes = ["/css/calendar.css"] + links
            cache_view = {}
            for u in probes:
                r = page.evaluate("""async (u) => { try { const r = await fetch(u, { cache: 'force-cache' }); const t = await r.text();
                    const b = new TextEncoder().encode(t); const d = await crypto.subtle.digest('SHA-256', b);
                    return { status: r.status, len: b.length, sha: Array.from(new Uint8Array(d)).map(x => x.toString(16).padStart(2, '0')).join('').slice(0, 16) }; } catch (e) { return { error: String(e) }; } }""", u)
                try:
                    srv, hdr = served_hash(u)
                except Exception as ex:  # noqa: BLE001
                    srv, hdr = None, {"error": str(ex)[:80]}
                # served_hash hashes raw bytes; the in-page digest hashes UTF-8 of the decoded text: equal for valid UTF-8
                cache_view[u] = {"browserCacheForceCache": r, "serverNowSha16": srv, "serverHeaders": hdr, "browserHasServedVersion": (r.get("sha") == srv) if srv else None}
            out["cacheVsServer"] = cache_view
            out["gotNewCalendarCss"] = cache_view.get("/css/calendar.css", {}).get("browserHasServedVersion")
        finally:
            ctx.close()
    emit("d6_warm_%s" % args.phase, out)
    return 0


# ---------------------------------------------------------------------------------------------------------------------------- core flows + page fingerprints
CORE_PAGES = ["/Calendar/Shifts", "/Calendar/Chores", "/Calendar/OnCall", "/Calendar/Overview", "/Calendar/Team", "/My"]
FP_PAGES = ["/Calendar/Shifts?Start=%(start)s", "/Calendar/Chores?Start=%(start)s", "/Calendar/OnCall?Start=%(start)s", "/Calendar/Overview?Start=%(start)s"]
FP_JS = r"""() => {
  const norm = u => (u || '').replace(/([?&])v=[^&]*/, '$1').replace(/[?&]$/, '');
  const classes = {}; const tags = {};
  document.querySelectorAll('body *').forEach(e => {
    if (e.closest('script,style,svg')) return;
    tags[e.tagName] = (tags[e.tagName] || 0) + 1;
    (e.getAttribute('class') || '').split(/\s+/).filter(Boolean).forEach(c => { classes[c] = (classes[c] || 0) + 1; });
  });
  const grid = document.querySelector('.excel-calendar') || document.querySelector('main') || document.body;
  const txt = (grid.innerText || '').replace(/\s+/g, ' ').trim();
  let h = 0; for (let i = 0; i < txt.length; i++) { h = (h * 31 + txt.charCodeAt(i)) | 0; }
  return {
    htmlAttrs: Array.from(document.documentElement.attributes).map(a => a.name + '=' + a.value).sort(),
    styles: Array.from(document.querySelectorAll('link[rel=stylesheet]')).map(l => norm(l.getAttribute('href'))).sort(),
    scripts: Array.from(document.scripts).map(s => norm(s.getAttribute('src'))).filter(Boolean).sort(),
    rows: document.querySelectorAll('tbody tr[data-row-id]').length, cells: document.querySelectorAll('td[data-row-id][data-date]').length,
    chips: document.querySelectorAll('.excel-calendar__assignment').length, legacyNotes: document.querySelectorAll('.excel-calendar__note').length,
    qeToggle: !!document.querySelector('#quickEntryToggle'), modeSelector: !!document.querySelector('[data-calendar-mode-option]'),
    annotLayer: document.querySelectorAll('[class*="cal-annot"], [class*="cal-ft"], [class*="cal-notes"]').length,
    textLen: txt.length, textHash: h, classCounts: classes, tagCounts: tags, title: document.title
  };
}"""


def login_retry(ctx, persona, tries=4):
    last = None
    for _ in range(tries):
        try:
            return ui.login(ctx, persona)
        except RuntimeError as ex:      # the previous package answers "Invalid email format." to the first login after a start (C30)
            last = ex
    raise last


def cmd_core(args):
    out = {"name": args.name, "build": common.load_config().build_sha[:7], "environment": common.load_config().environment, "personas": {}}
    ok = True
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        try:
            for persona in ("owner2", "moladmin_oren"):
                ctx = ui.new_context(browser)
                w = Watch(ctx, persona)
                t0 = time.monotonic()
                page = login_retry(ctx, persona)
                rec = {"loginSeconds": round(time.monotonic() - t0, 2), "pages": {}}
                for pth in CORE_PAGES:
                    t1 = time.monotonic()
                    resp = page.goto(ui.base() + pth, wait_until="domcontentloaded")
                    page.wait_for_load_state("networkidle")
                    rec["pages"][pth] = {"status": resp.status if resp else None, "url": page.url.replace(ui.base(), "")[:60], "seconds": round(time.monotonic() - t1, 2),
                                         "rows": page.evaluate("() => document.querySelectorAll('tbody tr[data-row-id]').length"), "title": page.title()[:60]}
                    ok = ok and bool(resp) and resp.status == 200 and "/Auth/Login" not in page.url
                rec["watch"] = w.summary()
                ok = ok and not w.s5xx
                out["personas"][persona] = rec
                ctx.close()
            # a legacy write through the app's own endpoint (what the Quick Entry does), then removed again
            if args.legacy:
                ctx = ui.new_context(browser)
                page = login_retry(ctx, "moladmin_oren")
                ui.goto(page, "/Calendar/Shifts")
                d = page.evaluate("() => { const c = Array.from(document.querySelectorAll('td[data-row-id][data-date]')); return c[Math.min(c.length - 1, 5)].dataset.date; }")
                before = db.scalar("SELECT COUNT(*) FROM CalendarDayNotes")
                res = ui.api_post(page, "/Api/Calendar/QuickAddDayNote", {"date": d, "text": "QA03B-CORE legacy day note", "moleculeId": 1, "jobTypeId": 1}, allow_reload_prone=True)
                after = db.scalar("SELECT COUNT(*) FROM CalendarDayNotes")
                out["legacyDayNote"] = {"status": res["status"], "date": d, "rowsBefore": before, "rowsAfter": after, "body": (res.get("body") or "")[:160]}
                ok = ok and res["status"] == 200 and after == before + 1
                label = db.qa_label("qa03b-core-cleanup")
                db.fixture_write("DELETE FROM CalendarDayNotes WHERE Text = 'QA03B-CORE legacy day note'", (), label=label)
                out["legacyDayNote"]["rowsAfterCleanup"] = db.scalar("SELECT COUNT(*) FROM CalendarDayNotes")
                ctx.close()
        finally:
            browser.close()
    out["pass"] = ok
    emit("core_%s" % args.name, out)
    return 0 if ok else 1


def cmd_fingerprint(args):
    start = args.start
    out = {"name": args.name, "build": common.load_config().build_sha[:7], "start": start, "personas": {}}
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        try:
            for persona in args.personas.split(","):
                ctx = ui.new_context(browser)
                w = Watch(ctx, persona)
                page = login_retry(ctx, persona)
                rec = {}
                for tmpl in FP_PAGES:
                    pth = tmpl % {"start": start}
                    resp = page.goto(ui.base() + pth, wait_until="domcontentloaded")
                    page.wait_for_load_state("networkidle")
                    page.wait_for_timeout(1500)
                    fp = page.evaluate(FP_JS)
                    fp["status"] = resp.status if resp else None
                    rec[pth.split("?")[0]] = fp
                rec["_watch"] = w.summary()
                out["personas"][persona] = rec
                ctx.close()
        finally:
            browser.close()
    emit("fingerprint_%s" % args.name, out)
    return 0


# ---------------------------------------------------------------------------------------------------------------------------- Appendix 1 through the real console
def runbook_statements():
    """Every statement of RUNBOOK Appendix 1 exactly as written (the fenced one-liners after a bold heading)."""
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "docs", "notes-excel", "release", "RUNBOOK.md")
    txt = open(path, encoding="utf-8").read()
    txt = txt[txt.index("## Appendix 1"):txt.index("## Appendix 2")]
    out = {}
    for m in re.finditer(r"\*\*([^*\n]+)\*\*[^\n]*\n\n```\n(.+?)\n```", txt):
        out[m.group(1).strip()] = m.group(2).strip()
    return out


def cmd_console(args):
    stmts = runbook_statements()
    out = {"name": args.name, "build": common.load_config().build_sha[:7], "statements": {}}
    ok = True
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        ctx, page = ui.open_persona(browser, "owner2")
        try:
            for title, sql in stmts.items():
                ui.goto(page, "/Owner/DatabaseConsole")
                page.fill("#Query", sql)
                t0 = time.monotonic()
                with page.expect_navigation(wait_until="domcontentloaded"):
                    page.locator('form:has(#Query) button[type="submit"]').first.click()
                page.wait_for_load_state("networkidle")
                cols = page.locator(".results-table thead th").all_inner_texts()
                rows = [r for r in page.locator(".results-table tbody tr").all()]
                shown = []
                for r in rows[:5]:
                    shown.append([c.strip()[:60] for c in r.locator("td").all_inner_texts()])
                msg = page.evaluate("() => (document.querySelector('.feedback, .alert, [role=alert], .toast') || {}).innerText || ''")
                rec = {"sql": sql[:90] + ("..." if len(sql) > 90 else ""), "columns": cols, "rowCount": len(rows), "firstRows": shown, "seconds": round(time.monotonic() - t0, 2), "message": msg.strip()[:160]}
                if not cols:       # a statement with no rows renders no table: record what the page says instead
                    rec["pageSaid"] = (page.evaluate("() => (document.querySelector('main') || document.body).innerText") or "").replace("\n", " ")[-260:]
                rec["ok"] = bool(cols) or ("error" not in rec.get("pageSaid", "").lower() and "failed" not in rec.get("pageSaid", "").lower())
                ok = ok and rec["ok"]
                out["statements"][title] = rec
        finally:
            ctx.close()
            browser.close()
    out["pass"] = ok
    emit("console_%s" % args.name, out)
    return 0 if ok else 1


# ---------------------------------------------------------------------------------------------------------------------------- NT-66 A / B (route interception)
def git_show(commit, path):
    import subprocess
    repo = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."))
    return subprocess.run(["git", "-C", repo, "show", f"{commit}:{path}"], capture_output=True, check=True).stdout


def cmd_nt66ab(args):
    """NT-66 clauses A and B on the CURRENT instance (release build, switch ON): the page's own scripts are replaced by the previous package's
    (``git show e02fd55:...``) through route interception, the way a browser with cached old JS behaves.  A = the old Quick Entry 'day note' of Shifts,
    B = the old text entry of Chores (the stale ``quickAddTextEntry``).  Expect: HTTP 400 LEGACY_WRITE_DISABLED, the server's localized reload message for
    A, a generic error for B, and no row written (legacy and annotation tables unchanged)."""
    import faulthandler
    faulthandler.dump_traceback_later(170, exit=True)        # a hang must end in a traceback, never in a silent wait
    old = "e02fd55"
    qe_old, ie_old = git_show(old, "wwwroot/js/calendar-quick-entry.js"), git_show(old, "wwwroot/js/calendar-inline-edit.js")
    tables = ["CalendarDayNotes", "CalendarTextEntries", "Chores", "ShiftAssignments", "CalendarFreeTexts", "CalendarCellNotes", "DraftAnnotationChanges", "UserCalendarModePreferences"]
    before = {t: db.count(t) for t in tables}
    out = {"build": common.load_config().build_sha[:7], "oldScripts": old, "sha256": {"quickEntry": hashlib.sha256(qe_old).hexdigest()[:16], "inlineEdit": hashlib.sha256(ie_old).hexdigest()[:16]},
           "switchOn": db.scalar("SELECT IsEnabled FROM FeatureFlags WHERE Name = 'FF_CALENDAR_ANNOTATIONS' AND CompanyId IS NULL AND UserId IS NULL"), "before": before, "checks": {}}
    served = []

    def serve(route):
        url = route.request.url
        served.append(url.replace(ui.base(), "")[:80])
        route.fulfill(status=200, content_type="application/javascript", body=qe_old if "calendar-quick-entry.js" in url else ie_old)

    def check(name, ok, detail=None):
        out["checks"][name] = {"pass": bool(ok), "detail": detail}
        print(("PASS " if ok else "FAIL ") + name + (f"  {detail}" if not ok else ""), flush=True)

    toasts_js = "() => Array.from(document.querySelectorAll('.toast')).map(t => (t.textContent || '').replace(/Dismiss\\d*$/, '').replace(/\\s+/g, ' ').trim().slice(0, 200))"
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        try:
            ctx = ui.new_context(browser)
            w = Watch(ctx, "nt66ab")
            page = login_retry(ctx, "moladmin_oren")
            for pat in ("**/js/calendar-quick-entry.js*", "**/js/calendar-inline-edit.js*"):
                page.route(pat, serve)
            dialogs = []
            page.on("dialog", lambda d: (dialogs.append({"type": d.type, "message": common.redact(d.message)[:160], "url": page.url.replace(ui.base(), "")[:60]}), d.dismiss()))
            out["dialogs"] = dialogs
            # ---- A: the old Quick Entry day note on Shifts
            ui.goto(page, f"/Calendar/Shifts?Start={args.start}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
            check("A/old-scripts-served", any("quick-entry" in h for h in served) and any("inline-edit" in h for h in served), served)
            page.locator("#quickEntryToggle").dispatch_event("click")        # the old script binds its own toggle; the switched-on page hides the button, so the click is dispatched
            page.wait_for_function("() => window.quickEntryActive === true", timeout=10000)
            cell = page.evaluate("""() => { const td = Array.from(document.querySelectorAll('tbody td.excel-calendar__cell[data-row-id][data-date]')).find(t => { const tr = t.closest('tr'); return tr && tr.style.display !== 'none' && !t.querySelector('.cal-annot__text'); }); return td ? { row: td.getAttribute('data-row-id'), date: td.getAttribute('data-date') } : null; }""")
            ui.click_cell_body(page, cell["row"], cell["date"])
            page.wait_for_selector("input.quick-entry-input", state="visible", timeout=8000)
            page.locator("input.quick-entry-input").press_sequentially("QA03B-NT66 old day note")
            page.wait_for_selector(".quick-entry-dropdown .quick-entry-item--day-note", state="visible", timeout=8000)
            with ui.wait_response(page, "QuickAddDayNote", method="POST") as info:
                page.locator(".quick-entry-dropdown .quick-entry-item--day-note").click()
            body = None
            try:
                body = info.value.json()
            except Exception:       # noqa: BLE001 - recorded as such
                body = None
            ui.observe(page, "() => !!document.querySelector('.toast')", ms=4000)
            toasts = page.evaluate(toasts_js)
            out["A"] = {"cell": cell, "status": info.value.status, "error": (body or {}).get("error") if isinstance(body, dict) else None, "serverMessage": (body or {}).get("message") if isinstance(body, dict) else None, "toasts": toasts}
            check("A/answer-400-LEGACY_WRITE_DISABLED", info.value.status == 400 and isinstance(body, dict) and body.get("error") == "LEGACY_WRITE_DISABLED", out["A"])
            check("A/user-sees-the-servers-reload-message", bool(body) and bool(body.get("message")) and any(body["message"][:30] in t for t in toasts), out["A"])
            page.screenshot(path=os.path.join(EVID_OUT, "d5_nt66_A_old_day_note.png"))
            # ---- B: the old text entry on Chores (its own page, as the QA-02 case does: a clean page, the stale scripts routed again)
            page.close()
            pb = ctx.new_page()
            pb.add_init_script(RECORDER_JS)         # the page's own record of its fetch calls: reading a response body through Playwright (Response.json()) blocks for good on this page
            for pat in ("**/js/calendar-quick-entry.js*", "**/js/calendar-inline-edit.js*"):
                pb.route(pat, serve)
            pb.on("dialog", lambda d: (dialogs.append({"type": d.type, "message": common.redact(d.message)[:160], "url": pb.url.replace(ui.base(), "")[:60]}), d.dismiss()))
            ui.goto(pb, f"/Calendar/Chores?Start={args.start}")
            row = pb.evaluate("() => { const r = Array.from(document.querySelectorAll('tbody tr[data-row-id^=\"user-\"]')).find(t => t.style.display !== 'none'); return r ? r.getAttribute('data-row-id') : null; }")
            has_fn = pb.evaluate("() => typeof window.quickAddTextEntry === 'function'")
            check("B/old-script-exposes-quickAddTextEntry", bool(row) and has_fn, {"row": row, "hasFn": has_fn})
            out["B"] = {"row": row}
            if row and has_fn:
                uid = int(row.split("-", 1)[1])
                called = pb.evaluate("([dd, u]) => { try { window.quickAddTextEntry(dd, u, 'QA03B-NT66 old text entry'); return 'called'; } catch (e) { return 'threw ' + e; } }", [args.start, uid])
                pb.wait_for_function("() => (window.__qa03bNet || []).some(r => r.url.indexOf('QuickAddTextEntry') >= 0 && r.status !== null && r.body !== null)", timeout=15000)
                rec_b = pb.evaluate("() => (window.__qa03bNet || []).filter(r => r.url.indexOf('QuickAddTextEntry') >= 0).pop()")
                ui.observe(pb, "() => !!document.querySelector('.toast')", ms=8000)
                try:
                    body_b = json.loads(rec_b["body"])
                except Exception:       # noqa: BLE001 - recorded as such
                    body_b = None
                out["B"].update({"call": called, "status": rec_b["status"], "error": body_b.get("error") if isinstance(body_b, dict) else None, "toasts": pb.evaluate(toasts_js)})
                check("B/answer-400-LEGACY_WRITE_DISABLED", rec_b["status"] == 400 and isinstance(body_b, dict) and body_b.get("error") == "LEGACY_WRITE_DISABLED", out["B"])
                check("B/user-sees-an-error-message", bool(out["B"]["toasts"]), out["B"])
                pb.screenshot(path=os.path.join(EVID_OUT, "d5_nt66_B_old_text_entry.png"))
            out["watch"] = w.summary()
            ctx.close()
        finally:
            browser.close()
    after = {t: db.count(t) for t in tables}
    out["after"] = after
    check("nothing-written", after == before, {"before": before, "after": after})
    out["pass"] = all(c["pass"] for c in out["checks"].values())
    write_out("d5_nt66_AB", out)
    print("NT-66 A/B:", "PASS" if out["pass"] else "FAIL", flush=True)
    return 0 if out["pass"] else 1


def cmd_fpdiff(args):
    """Compare two ``fingerprint`` files (same pages, same data): scalar fields, the stylesheet/script lists and the per-class DOM counts that differ."""
    def load(n):
        with open(os.path.join(EVID_OUT, "fingerprint_%s.json" % n), encoding="utf-8") as f:
            return json.load(f)
    a, b = load(args.a), load(args.b)
    out = {"a": args.a, "b": args.b, "buildA": a.get("build"), "buildB": b.get("build"), "personas": {}}
    scalar = ("status", "rows", "cells", "chips", "legacyNotes", "qeToggle", "modeSelector", "annotLayer", "textLen", "textHash", "title")
    for persona, pa in a["personas"].items():
        pb = b["personas"].get(persona)
        if not pb:
            continue
        rec = {}
        for page, fa in pa.items():
            if page == "_watch":
                continue
            fb = pb.get(page, {})
            d = {k: {"a": fa.get(k), "b": fb.get(k)} for k in scalar if fa.get(k) != fb.get(k)}
            for k in ("styles", "scripts", "htmlAttrs"):
                sa, sb = set(fa.get(k) or []), set(fb.get(k) or [])
                if sa != sb:
                    d[k] = {"onlyA": sorted(sa - sb), "onlyB": sorted(sb - sa)}
            ca, cb = fa.get("classCounts") or {}, fb.get("classCounts") or {}
            cd = {c: {"a": ca.get(c, 0), "b": cb.get(c, 0)} for c in sorted(set(ca) | set(cb)) if ca.get(c, 0) != cb.get(c, 0)}
            if cd:
                d["classCountDiffs"] = cd
            rec[page] = d if d else "identical"
        out["personas"][persona] = rec
    emit("fpdiff_%s_vs_%s" % (args.a, args.b), out)
    return 0


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("backup").set_defaults(fn=cmd_backup)
    p = sub.add_parser("warm")
    p.add_argument("phase", choices=["old", "new"])
    p.set_defaults(fn=cmd_warm)
    p = sub.add_parser("core")
    p.add_argument("name")
    p.add_argument("--legacy", action="store_true")
    p.set_defaults(fn=cmd_core)
    p = sub.add_parser("nt66ab")
    p.add_argument("--start", default="2026-12-27")
    p.set_defaults(fn=cmd_nt66ab)
    p = sub.add_parser("console")
    p.add_argument("name")
    p.set_defaults(fn=cmd_console)
    p = sub.add_parser("fingerprint")
    p.add_argument("name")
    p.add_argument("--start", default="2026-12-27")
    p.add_argument("--personas", default="moladmin_oren,kabar_hir")
    p.set_defaults(fn=cmd_fingerprint)
    p = sub.add_parser("fpdiff")
    p.add_argument("a")
    p.add_argument("b")
    p.set_defaults(fn=cmd_fpdiff)
    a = ap.parse_args(argv)
    return a.fn(a) or 0


if __name__ == "__main__":
    sys.exit(main())
