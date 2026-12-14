"""QA-03b NT-66 / "a tab left open across the deploy": a daemon that holds REAL old pages (opened on the previous package) open while the server
under them is stopped and the release build is started on the same database, then performs the old clients' writes from those old pages.

    python qa03b_oldtabs.py open [--live] # (run in the background; --live leaves the old pages' own refresh/reload logic running) logs in as the molecule admin, opens Overview / Shifts / Chores, marks them, waits for commands
    python qa03b_oldtabs.py do ACTION     # status | overview-save | shifts-daynote | chores-text | quit   -> prints the daemon's JSON answer

The old pages are the real thing (served by the previous build): their inline scripts and calendar-quick-entry.js / calendar-inline-edit.js are the
old ones.  Commands travel through ``%TEMP%\\sm-qa03b\\ctl`` (cmd-<n>.json -> res-<n>.json).  Nothing is cached in a profile: closing the daemon
closes the browser.  Password from SM_TEST_PWD, never printed.
"""
import json
import os
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
if os.environ.get("SM_LANE", "1") not in ("1", ""):
    raise SystemExit("lane 1 only")
os.environ["SM_LANE"] = "1"

from playwright.sync_api import sync_playwright, Error as PlaywrightError  # noqa: E402

import common  # noqa: E402
import ui  # noqa: E402

SCRATCH = os.path.join(common.TEMP_DIR, "sm-qa03b")
CTL = os.path.join(SCRATCH, "ctl")
EVID_OUT = os.environ.get("QA03B_OUT") or os.path.join(common.TEMP_DIR, "sm-qa03b", "evidence")
MARK = "qa03b-old-tab"
TEXT = "QA03B-OLDTAB"
# Passive recorder installed in every tab BEFORE its first load: wraps window.fetch and keeps {url, method, status, body} of every call in
# window.__qa03bNet.  Reading a response body through Playwright (Response.text()) blocked the first version of this daemon for good on a
# page that had moved on; the page's own copy of the answer is read with an ordinary evaluate instead.
RECORDER_JS = """(() => {
  if (window.__qa03bNet) return; window.__qa03bNet = [];
  const f = window.fetch;
  window.fetch = function (input, init) {
    const url = typeof input === 'string' ? input : (input && input.url) || ''; const method = ((init && init.method) || (input && input.method) || 'GET').toUpperCase();
    const rec = { url: url.slice(0, 160), method: method, status: null, body: null, t: Date.now() }; window.__qa03bNet.push(rec);
    return f.apply(this, arguments).then(r => { rec.status = r.status; r.clone().text().then(t => { rec.body = t.slice(0, 400); }).catch(() => { rec.body = '(unreadable)'; }); return r; },
                                          e => { rec.status = -1; rec.body = String(e).slice(0, 120); throw e; });
  };
})();"""
TOASTS_JS = "() => Array.from(document.querySelectorAll('.toast, .modal--feedback.is-open')).map(t => (t.textContent || '').replace(/\\s+/g, ' ').trim().slice(0, 200))"


def login_retry(ctx, persona, tries=4):
    last = None
    for _ in range(tries):
        try:
            return ui.login(ctx, persona)
        except RuntimeError as ex:      # the previous package's cold-start login bug (C30) answers "Invalid email format." once
            last = ex
    raise last


def pick_date(page):
    """A date column of the page (the 5th, so that it is not 'today')."""
    return page.evaluate("() => { const c = Array.from(document.querySelectorAll('td[data-row-id][data-date]')); return c.length ? c[Math.min(c.length - 1, 4)].dataset.date : null; }")


def open_tabs(freeze_refresh=True):
    out = {}
    pw = sync_playwright().start()
    browser = pw.chromium.launch(headless=True)
    ctx = ui.new_context(browser)
    ctx.add_init_script(RECORDER_JS)
    login_retry(ctx, "moladmin_oren")
    tabs = {}
    for name, path in (("overview", "/Calendar/Overview"), ("shifts", "/Calendar/Shifts"), ("chores", "/Calendar/Chores")):
        page = ctx.new_page()
        ui.goto(page, path)
        page.evaluate("(m) => { window.__qa03bMark = m; }", MARK)
        scripts = page.evaluate("() => Array.from(document.scripts).map(s => s.getAttribute('src')).filter(Boolean).filter(s => /calendar/.test(s))")
        tabs[name] = page
        out[name] = {"url": page.url.replace(ui.base(), ""), "calendarScripts": scripts, "build": common.load_config().build_sha[:7]}
        if freeze_refresh:
            # A real old tab does NOT stay stale for long: the previous build's calendar-realtime.js refreshes the grid on every realtime event, on window focus
            # (> 15 s since the last refresh) and on the click of an editable cell, and calendar-inline-edit.js falls back to location.reload() when that refresh
            # fails (a stopped server) - the first attempt of this drill saw all three tabs reload themselves during the 3-minute restart and land on the release
            # build.  To still exercise the OLD client's write path (a tab whose refresh never ran: frozen/backgrounded tab, laptop asleep over the deploy) the
            # old module's own public dispose() is called: it removes those triggers and the connection and nothing else; the page and its scripts stay the
            # previous build's.  Recorded in the evidence as realtimeDisposed.
            out[name]["realtimeDisposed"] = page.evaluate("() => { try { if (window.CalendarRealtime) { window.CalendarRealtime.dispose(); return true; } return false; } catch (e) { return 'error: ' + e.message; } }")
            page.wait_for_timeout(500)
    return pw, browser, ctx, tabs, out


def net_wait(page, needle, timeout_ms=20000):
    """Wait (condition, no sleeps) until the page's own recorder holds an answered call whose URL contains ``needle``; -> that record."""
    page.wait_for_function("(n) => (window.__qa03bNet || []).some(r => r.url.indexOf(n) >= 0 && r.status !== null && r.body !== null)", arg=needle, timeout=timeout_ms)
    return page.evaluate("(n) => (window.__qa03bNet || []).filter(r => r.url.indexOf(n) >= 0).pop()", needle)


def alive(page):
    try:
        return {"marker": page.evaluate("() => window.__qa03bMark || null"), "url": page.url.replace(ui.base(), "")[:80]}
    except PlaywrightError as ex:
        return {"error": str(ex)[:120]}


def clear_overlays(page):
    """A previous failed attempt leaves the feedback dialog (and the old note modal) open on top of the page: close both the way a user does."""
    try:
        if page.locator(".modal--feedback.is-open").count():
            page.locator(".modal--feedback.is-open .modal__footer button").first.click()
            page.wait_for_function("() => !document.querySelector('.modal--feedback.is-open')", timeout=5000)
        if page.locator("#noteModal.is-open").count():
            page.keyboard.press("Escape")
            page.wait_for_function("() => !document.querySelector('#noteModal.is-open')", timeout=5000)
    except PlaywrightError:
        pass


def do_action(act, tabs):
    res = {"action": act, "t": time.strftime("%H:%M:%S")}
    for _p in tabs.values():
        if act != "status":
            clear_overlays(_p)
    if act == "status":
        res["tabs"] = {k: alive(p) for k, p in tabs.items()}
        return res
    if act == "overview-save":
        page = tabs["overview"]
        res["before"] = alive(page)
        row = page.evaluate("() => { const r = Array.from(document.querySelectorAll('tbody tr[data-row-id^=\"user-\"]')); return r.length ? r[3].dataset.rowId : null; }")
        d = pick_date(page)
        res["row"], res["date"] = row, d
        ui.dblclick_cell_center(page, row, d)
        page.wait_for_selector("#noteModal.is-open", timeout=8000)
        page.fill("#noteText", TEXT + " overview")
        page.locator("#noteModal button.btn-primary").click()
        try:
            rec = net_wait(page, "handler=SaveNote")
            res["status"], res["body"] = rec["status"], common.redact(rec["body"] or "")[:300]
        except PlaywrightError:       # a successful save reloads the page: the recorder went with it; the server log / DB are the evidence then
            res["status"], res["body"] = None, "no answer recorded (page reloaded or call failed)"
        page.wait_for_timeout(800)
        res["shown"] = page.evaluate(TOASTS_JS)
        res["after"] = alive(page)
        page.screenshot(path=os.path.join(EVID_OUT, "d5_oldtab_overview.png"))
        return res
    if act == "shifts-daynote":
        page = tabs["shifts"]
        res["before"] = alive(page)
        d = pick_date(page)
        row = page.evaluate("() => { const r = document.querySelector('tbody tr[data-row-id]'); return r ? r.dataset.rowId : null; }")
        res["row"], res["date"] = row, d
        page.locator("#quickEntryToggle").click()
        page.wait_for_function("() => window.quickEntryActive === true", timeout=10000)
        ui.click_cell_body(page, row, d)
        page.wait_for_selector("input.quick-entry-input", state="visible", timeout=8000)
        page.locator("input.quick-entry-input").press_sequentially(TEXT + " day note")
        page.wait_for_selector(".quick-entry-dropdown .quick-entry-item--day-note", state="visible", timeout=8000)
        page.locator(".quick-entry-dropdown .quick-entry-item--day-note").click()
        rec = net_wait(page, "QuickAddDayNote")
        res["status"], res["body"] = rec["status"], common.redact(rec["body"] or "")[:300]
        page.wait_for_timeout(1500)
        res["shown"] = page.evaluate(TOASTS_JS)
        res["after"] = alive(page)
        page.screenshot(path=os.path.join(EVID_OUT, "d5_oldtab_shifts.png"))
        return res
    if act == "chores-text":
        page = tabs["chores"]
        res["before"] = alive(page)
        d = pick_date(page)
        row = page.evaluate("() => { const r = Array.from(document.querySelectorAll('tbody tr[data-row-id^=\"user-\"]')); return r.length ? r[2].dataset.rowId : null; }")
        res["row"], res["date"] = row, d
        # The old Quick Entry offers a typed line on Chores as "Create chore" to anyone who can assign (the molecule admin), and as a note
        # ("Save as text") only to a note-only user; so the old client's own note writer - window.quickAddTextEntry of the OLD calendar-inline-edit.js
        # that is loaded in this very old tab - is called directly (the same function the old "Save as text" item calls).
        uid = int(row.split("-", 1)[1])
        res["fn"] = page.evaluate("() => typeof window.quickAddTextEntry")
        page.evaluate("([dd, u, t]) => { window.quickAddTextEntry(dd, u, t); }", [d, uid, TEXT + " zzqq text"])
        rec = net_wait(page, "QuickAddTextEntry")
        res["status"], res["body"] = rec["status"], common.redact(rec["body"] or "")[:300]
        page.wait_for_timeout(1500)
        res["shown"] = page.evaluate(TOASTS_JS)
        res["after"] = alive(page)
        page.screenshot(path=os.path.join(EVID_OUT, "d5_oldtab_chores.png"))
        return res
    raise ValueError(act)


def daemon(freeze_refresh=True):
    os.makedirs(CTL, exist_ok=True)
    for f in os.listdir(CTL):
        os.remove(os.path.join(CTL, f))
    pw, browser, ctx, tabs, opened = open_tabs(freeze_refresh)
    with open(os.path.join(CTL, "opened.json"), "w", encoding="utf-8") as f:
        json.dump(opened, f, indent=1)
    print("old tabs open:", json.dumps(opened))
    sys.stdout.flush()
    n_done = 0
    while True:
        cmds = sorted(f for f in os.listdir(CTL) if f.startswith("cmd-") and f.endswith(".json"))
        for c in cmds:
            path = os.path.join(CTL, c)
            with open(path, encoding="utf-8") as f:
                act = json.load(f)["action"]
            os.remove(path)
            if act == "quit":
                with open(os.path.join(CTL, c.replace("cmd-", "res-")), "w", encoding="utf-8") as f:
                    json.dump({"action": "quit"}, f)
                browser.close()
                pw.stop()
                return 0
            try:
                res = do_action(act, tabs)
            except Exception as ex:  # noqa: BLE001 - reported to the caller, never swallowed
                res = {"action": act, "error": common.redact("%s: %s" % (type(ex).__name__, ex))[:400]}
            tmp = os.path.join(CTL, c.replace("cmd-", "res-") + ".tmp")
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump(res, f, ensure_ascii=False, indent=1)
            os.replace(tmp, os.path.join(CTL, c.replace("cmd-", "res-")))
            n_done += 1
        tabs["overview"].wait_for_timeout(300)   # keeps Playwright's event loop (and the pages' sockets) serviced


def send(act, timeout=120):
    os.makedirs(CTL, exist_ok=True)
    n = "%d" % int(time.time() * 1000)
    with open(os.path.join(CTL, "cmd-%s.json" % n), "w", encoding="utf-8") as f:
        json.dump({"action": act}, f)
    res_path = os.path.join(CTL, "res-%s.json" % n)
    end = time.time() + timeout
    while time.time() < end:
        if os.path.exists(res_path):
            with open(res_path, encoding="utf-8") as f:
                res = json.load(f)
            out = os.path.join(EVID_OUT, "d5_oldtab_%s.json" % act)
            os.makedirs(EVID_OUT, exist_ok=True)
            with open(out, "w", encoding="utf-8") as f:
                json.dump(res, f, ensure_ascii=False, indent=1)
            print(json.dumps(res, ensure_ascii=False, indent=1))
            return 0 if "error" not in res else 1
        time.sleep(0.3)
    print(json.dumps({"error": "daemon did not answer within %ds" % timeout}))
    return 2


if __name__ == "__main__":
    if len(sys.argv) >= 2 and sys.argv[1] == "open":
        sys.exit(daemon(freeze_refresh="--live" not in sys.argv))
    if len(sys.argv) >= 3 and sys.argv[1] == "do":
        sys.exit(send(sys.argv[2]))
    print(__doc__)
    sys.exit(64)
