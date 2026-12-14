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

TEMP = common.TEMP_DIR
SCRATCH = os.path.join(TEMP, "sm-qa03b")
OFFSERVER = os.path.join(SCRATCH, "offserver")
CTL = os.path.join(SCRATCH, "ctl")
EVID_OUT = os.environ.get("QA03B_OUT") or r"C:\Users\katzi\Downloads\ShiftManager\.superpowers\sdd\06_IMPLEMENTATION_PLAN\qa-03b-evidence"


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
                res = ui.api_post(page, "/Api/Calendar/QuickAddDayNote", {"date": d, "text": "QA03B-CORE legacy day note"}, allow_reload_prone=True)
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
    p = sub.add_parser("fingerprint")
    p.add_argument("name")
    p.add_argument("--start", default="2026-12-27")
    p.add_argument("--personas", default="moladmin_oren,kabar_hir")
    p.set_defaults(fn=cmd_fingerprint)
    a = ap.parse_args(argv)
    return a.fn(a) or 0


if __name__ == "__main__":
    sys.exit(main())
