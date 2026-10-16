"""Shared helpers for the notes-excel baseline browser verification (isolated instance only)."""
import json
import os
import sqlite3
import sys
import time

sys.stdout.reconfigure(encoding="utf-8")

BASE = os.environ.get("SM_BASE", "http://127.0.0.1:5199")
PWD = os.environ.get("SM_TEST_PWD", "")
SCRATCH = r"C:\Users\katzi\AppData\Local\Temp\claude\C--Users-katzi-Downloads-ShiftManager\7ed7e101-7e20-4e2f-8782-cd893b1df8b8\scratchpad"
EVID = os.path.join(SCRATCH, "round2", "evidence")
DB = os.environ.get("SM_DB") or os.path.join(SCRATCH, "db", "app_instance.db")
os.makedirs(EVID, exist_ok=True)


def q(sql, params=()):
    """Read-only query against the ISOLATED instance DB copy."""
    conn = sqlite3.connect(f"file:{DB}?mode=ro", uri=True)
    try:
        cur = conn.execute(sql, params)
        cols = [d[0] for d in cur.description] if cur.description else []
        return [dict(zip(cols, r)) for r in cur.fetchall()]
    finally:
        conn.close()


def scalar(sql, params=()):
    rows = q(sql, params)
    if not rows:
        return None
    return list(rows[0].values())[0]


import re as _re


def _redact(body):
    """Strip antiforgery tokens, override tokens and any password-like form/JSON fields from captured bodies."""
    if not body:
        return body
    body = _re.sub(r"((?:__RequestVerificationToken|[A-Za-z]*[Pp]assword)=)[^&]*", lambda m: m.group(1) + "<redacted>", body)
    body = _re.sub(r'("(?:token|overrideToken|__RequestVerificationToken|[A-Za-z]*[Pp]assword)"\s*:\s*")[^"]*', lambda m: m.group(1) + "<redacted>", body)
    return body


class NetLog:
    """Records non-GET requests (and calendar GETs) with bodies + statuses for evidence."""

    def __init__(self, page, label):
        self.label = label
        self.entries = []
        page.on("request", self._on_request)
        page.on("response", self._on_response)

    def _interesting(self, url):
        return ("/Api/" in url or "/Calendar/" in url or "handler=" in url) and not url.endswith((".js", ".css", ".png", ".svg", ".woff2"))

    def _on_request(self, req):
        if req.method != "GET" and self._interesting(req.url):
            self.entries.append({"t": time.time(), "dir": "req", "method": req.method, "url": req.url.replace(BASE, ""), "body": _redact(req.post_data)})

    def _on_response(self, resp):
        req = resp.request
        if req.method != "GET" and self._interesting(req.url):
            body = None
            try:
                body = resp.text()[:600]
            except Exception:
                pass
            self.entries.append({"t": time.time(), "dir": "resp", "method": req.method, "url": req.url.replace(BASE, ""), "status": resp.status, "body": _redact(body)})

    def dump(self):
        return [{k: v for k, v in e.items() if k != "t"} for e in self.entries]

    def clear(self):
        self.entries.clear()


def new_context(browser, **kw):
    ctx = browser.new_context(viewport=kw.pop("viewport", {"width": 1600, "height": 1000}), **kw)
    ctx.set_default_timeout(15000)
    return ctx


def login(context, email, password=None):
    page = context.new_page()
    page.goto(BASE + "/Auth/Login", wait_until="domcontentloaded")
    page.fill('input[name="Email"]', email)
    page.fill('input[name="Password"]', password or PWD)
    # The login form has a JS submit interceptor; submit the form natively.
    with page.expect_navigation(wait_until="domcontentloaded"):
        page.evaluate("() => document.querySelector('form.auth-form').submit()")
    page.wait_for_load_state("networkidle")
    if "/Auth/Login" in page.url:
        raise RuntimeError(f"login failed for {email}: still on {page.url}")
    return page


def goto(page, path):
    page.goto(BASE + path, wait_until="domcontentloaded")
    page.wait_for_load_state("networkidle")
    return page


def shot(page, name, full=False):
    path = os.path.join(EVID, name + ".png")
    page.screenshot(path=path, full_page=full)
    return path


def report(obj):
    print(json.dumps(obj, ensure_ascii=False, indent=1, default=str))
