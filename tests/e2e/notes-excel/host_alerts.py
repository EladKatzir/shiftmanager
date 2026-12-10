"""HX-03 (controller ruling R74): a baseline capture must not depend on the host's free disk space.

The app's layout renders a system-alert banner (``Pages/Shared/_Layout.cshtml`` -> ``SystemAlertsViewComponent`` ->
``Views/Shared/Components/SystemAlerts/Default.cshtml``: ``.system-alerts`` > ``.system-alert-item``) for a user with the
``ViewSystemAlerts`` grant. Two of its alerts describe the HOST, not the application: "WARNING: Disk space is low ({0}% free)." (below
10 % free) and "CRITICAL: Disk space is critically low ({0}% free). Database may fail." (below 5 %). The committed golden and axe baselines
were captured on a host with more than 10 % free; on a fuller disk every page carries two more DOM nodes and one more axe ``region`` node
and the compare fails for a reason that has nothing to do with the build.

This module removes exactly those two alerts, in the browser, before any probe reads the page - and nothing else:

* **What is matched.** The RENDERED TEXT of a ``.system-alert-item`` (its own text nodes: the dismiss button's x is not part of it, whitespace
  collapsed) against four anchored patterns built from the ``.resx`` values of ``SystemAlert_DiskCritical`` / ``SystemAlert_DiskLow`` in
  ``Resources/SharedResources.resx`` (en) and ``SharedResources.he-IL.resx`` (he), the ``{0}`` number being ``\\d{1,3}([.,]\\d+)?``. Never
  "any ``.system-alert-item``": a backup, notification, security or WAL alert stays in the DOM and in every axe scan.
* **When.** A context init script (``BrowserContext.add_init_script``) runs in every document of the context before the page's own scripts.
  A ``MutationObserver`` on the document removes a matching item the moment its text is parsed (the app's scripts that run later in the document do not see it), and
  a sweep at ``DOMContentLoaded`` / ``load`` catches the rest; whole banners inserted later (innerHTML swaps) are caught by the same
  observer. A ``.system-alerts`` container that THIS script emptied is removed with its last item - exactly what the page's own x button does
  for a dismissable alert - but only after ``DOMContentLoaded`` (while the parser is still inside the container, removing it would send the
  alerts that follow into a detached element) and only that container, never another parent.
* **Where.** NOT in every context: ``ui.new_context`` installs it only while ``exclude_disk_alerts()`` is active, i.e. in the baseline
  producers - ``capture_baselines.py`` (all four kinds), ``golden_scenarios.py`` run as a script, ``test_bv21_a11y`` (axe vs the axe baseline)
  and ``test_bv11_persona`` (personas vs the persona baseline). The ``test_p0_*`` probes keep the page exactly as the app serves it.
* **Evidence.** Each exclusion is reported to the harness (``BrowserContext.expose_function``, no console output). The scope's
  ``meta_fields()`` give ``meta.hostAlerts`` (de-duplicated ``{key, text, count}``; ``[]`` when the host showed no disk alert) and
  ``meta.hostAlertsContexts`` (how many contexts carried the filter: tells "no alert" from "filter not installed").

``python host_alerts.py --selftest`` proves the matchers (all four strings with several numbers; none of the other ``SystemAlert_*`` strings
nor arbitrary text) and the page-side logic in a headless browser against local pages served by a throw-away 127.0.0.1 HTTP server (no ShiftManager instance needed).
"""
import contextlib
import json
import os
import re
import sys

import common
from common import ConfigError

RESX_EN = os.path.join(common.WORKTREE_DIR, "Resources", "SharedResources.resx")
RESX_HE = os.path.join(common.WORKTREE_DIR, "Resources", "SharedResources.he-IL.resx")
DISK_KEYS = ("SystemAlert_DiskCritical", "SystemAlert_DiskLow")
NUMBER_PATTERN = r"\d{1,3}(?:[.,]\d+)?"        # the app prints freePercent.ToString("F1", InvariantCulture): "4.5", "0.3", "9.9"
BINDING = "__smHostAlertExcluded"              # the exposed function the init script reports to
_ESCAPE = re.compile(r"[\\^$.*+?()\[\]{}|/]")  # only characters that are special in BOTH regex dialects (Python re and JS RegExp, non-unicode mode)

_patterns_cache = None
_active = None                                 # the HostAlertScope of the running baseline producer (None = filter off)


# --------------------------------------------------------------------------------------------------------------------------
# matchers (built from the .resx values)
# --------------------------------------------------------------------------------------------------------------------------
def normalize_text(text):
    """What the page-side filter compares: whitespace runs collapsed to one space, trimmed."""
    return " ".join((text or "").split())


def resx_values(path):
    """``{key: value}`` of every ``<data>`` entry of a ``.resx`` file (whitespace normalized). Raises ``ConfigError`` when unreadable."""
    import xml.etree.ElementTree as ET
    try:
        root = ET.parse(path).getroot()
    except (OSError, ET.ParseError) as ex:
        raise ConfigError(f"host alerts: cannot read {path!r}: {ex}") from ex
    return {d.get("name"): normalize_text(d.findtext("value") or "") for d in root.iter("data") if d.get("name")}


def _source_of(value):
    """The anchored regex source of one resx value with ``{0}`` as the percent number (same text for Python ``re`` and JS ``RegExp``)."""
    parts = value.split("{0}")
    if len(parts) != 2:
        raise ConfigError(f"host alerts: expected exactly one {{0}} placeholder in {value!r}")
    return "^" + _ESCAPE.sub(lambda m: "\\" + m.group(0), parts[0]) + NUMBER_PATTERN + _ESCAPE.sub(lambda m: "\\" + m.group(0), parts[1]) + "$"


def patterns():
    """-> ``[{key, lang, value, source}]``: the four disk-space alerts (critical / low x en / he), from the checkout's .resx files."""
    global _patterns_cache
    if _patterns_cache is None:
        found = []
        for lang, path in (("en", RESX_EN), ("he", RESX_HE)):
            values = resx_values(path)
            for key in DISK_KEYS:
                if not values.get(key):
                    raise ConfigError(f"host alerts: {key} not found in {path}")
                found.append({"key": key, "lang": lang, "value": values[key], "source": _source_of(values[key])})
        _patterns_cache = found
    return _patterns_cache


def classify(text):
    """-> ``SystemAlert_DiskCritical`` / ``SystemAlert_DiskLow`` for the rendered text of a disk-space alert, ``None`` for anything else."""
    t = normalize_text(text)
    for p in patterns():
        if re.search(p["source"], t):
            return p["key"]
    return None


# --------------------------------------------------------------------------------------------------------------------------
# the page-side filter
# --------------------------------------------------------------------------------------------------------------------------
INIT_JS = r"""(() => {
  const CFG = __CFG__;
  if (window.__smHostAlerts) return;                       // once per document
  const regs = CFG.patterns.map(p => ({ key: p.key, re: new RegExp(p.source) }));
  const state = window.__smHostAlerts = { excluded: [], errors: [] };
  const touched = new Set();                               // the .system-alerts containers this script took an item out of
  const norm = (s) => s.replace(/\s+/g, ' ').trim();
  const ownText = (el) => { let t = ''; for (const n of el.childNodes) { if (n.nodeType === 3) t += n.data; } return norm(t); };
  const report = (key, text) => {
    state.excluded.push({ key, text });
    try { window[CFG.binding]({ key, text, path: location.pathname }); } catch (e) { state.errors.push(String(e)); }
  };
  const handleItem = (item) => {
    if (!item.isConnected) return;
    const text = ownText(item);
    if (!text) return;                                     // text not parsed yet: the next mutation of this item re-checks it
    const hit = regs.find(r => r.re.test(text));
    if (!hit) return;                                      // any other alert stays exactly as the app rendered it
    const parent = item.parentElement;
    item.remove();
    if (parent && parent.classList.contains('system-alerts')) touched.add(parent);
    report(hit.key, text);
  };
  const prune = () => {
    if (document.readyState === 'loading') return;         // the parser may still be inside the container: later alerts would land in a detached element
    for (const c of Array.from(touched)) {
      touched.delete(c);
      if (c.isConnected && !c.querySelector('.system-alert-item')) c.remove();
    }
  };
  const visit = (node) => {
    if (node.nodeType === 3) node = node.parentElement;
    if (!node || node.nodeType !== 1) return;
    const item = node.closest('.system-alert-item');
    if (item) { handleItem(item); return; }
    if (node.firstElementChild) node.querySelectorAll('.system-alert-item').forEach(handleItem);
  };
  const sweep = () => { document.querySelectorAll('.system-alert-item').forEach(handleItem); prune(); };
  new MutationObserver((records) => {
    for (const r of records) {
      const t = r.target.nodeType === 1 ? r.target : r.target.parentElement;
      const around = t && t.closest('.system-alert-item');   // text appended to / a button added inside an item
      if (around) handleItem(around);
      for (const n of r.addedNodes) visit(n);
    }
    prune();
  }).observe(document, { childList: true, subtree: true, characterData: true });
  document.addEventListener('DOMContentLoaded', sweep);
  window.addEventListener('load', sweep);
  if (document.readyState !== 'loading') sweep();
})();"""


def init_script():
    """The init script source with the four patterns and the binding name embedded."""
    cfg = {"binding": BINDING, "patterns": [{"key": p["key"], "source": p["source"]} for p in patterns()]}
    return INIT_JS.replace("__CFG__", json.dumps(cfg))


# --------------------------------------------------------------------------------------------------------------------------
# the capture scope
# --------------------------------------------------------------------------------------------------------------------------
class HostAlertScope:
    """What one baseline producer excluded: collected from the contexts ``ui.new_context`` created while the scope was active."""

    def __init__(self):
        self.contexts = 0
        self._seen = {}              # (key, text) -> number of documents the alert was removed from

    def _on_excluded(self, info):
        text = normalize_text(str((info or {}).get("text", "")))
        key = classify(text) or "UNMATCHED"      # Python's own classification is authoritative (the self-test proves both engines agree)
        self._seen[(key, text)] = self._seen.get((key, text), 0) + 1

    def excluded(self):
        return [{"key": k, "text": t, "count": n} for (k, t), n in sorted(self._seen.items())]

    def meta_fields(self):
        """The capture ``meta`` entries: ``hostAlerts`` (``[]`` = the host showed no disk alert) and ``hostAlertsContexts``."""
        return {"hostAlerts": self.excluded(), "hostAlertsContexts": self.contexts}


@contextlib.contextmanager
def exclude_disk_alerts():
    """While active, every context made by ``ui.new_context`` drops the two disk-space alerts (see the module doc). Yields the scope."""
    global _active
    if _active is not None:
        raise RuntimeError("exclude_disk_alerts() is already active (scopes do not nest)")
    init_script()                     # builds the matchers: a missing / unreadable .resx fails HERE, before any browser work
    scope = HostAlertScope()
    _active = scope
    try:
        yield scope
    finally:
        _active = None


def install(context):
    """Called by ``ui.new_context`` for every new context: installs the filter when a scope is active. Returns True when it did."""
    scope = _active
    if scope is None:
        return False
    context.expose_function(BINDING, scope._on_excluded)      # first: the binding is an init script of its own and must exist before ours runs
    context.add_init_script(script=init_script())
    scope.contexts += 1
    return True


# --------------------------------------------------------------------------------------------------------------------------
# self-test
# --------------------------------------------------------------------------------------------------------------------------
SAMPLE_NUMBERS = ("4.5", "9.9", "0.0", "0.3", "4.99", "10.0")


def _positives():
    out = []
    for p in patterns():
        for n in SAMPLE_NUMBERS:
            out.append((p["key"], p["lang"], p["value"].replace("{0}", n)))
    return out


def _negatives():
    """The other SystemAlert_* strings (both languages, placeholders filled) and arbitrary text."""
    out = []
    for lang, path in (("en", RESX_EN), ("he", RESX_HE)):
        for key, value in resx_values(path).items():
            if key.startswith("SystemAlert_") and key not in DISK_KEYS:
                out.append((f"{lang}:{key}", value.replace("{0}", "4.5").replace("{1}", "12/10/2026 10:00")))
    low_en, crit_en = patterns()[1]["value"], patterns()[0]["value"]
    low_he, crit_he = patterns()[3]["value"], patterns()[2]["value"]
    out += [
        ("empty", ""), ("spaces", "   "), ("word", "Disk"), ("x-button", "x"),
        ("prefix", "CRITICAL: Disk space is critically low"),
        ("no-number", low_en.replace("{0}", "")), ("letters-as-number", low_en.replace("{0}", "abc")),
        ("negative", low_en.replace("{0}", "-4.5")), ("percent-twice", low_en.replace("{0}", "4.5%")),
        ("low-with-tail", low_en.replace("{0}", "4.5") + " Please act."), ("low-with-head", "Note: " + low_en.replace("{0}", "4.5")),
        ("critical-with-tail", crit_en.replace("{0}", "4.5") + " Extra."), ("critical-body-only", "Disk space is critically low (4.5% free). Database may fail."),
        ("low-wrong-severity", low_en.replace("WARNING", "NOTICE").replace("{0}", "4.5")),
        ("he-low-with-tail", low_he.replace("{0}", "4.5") + " נא לפעול."), ("he-critical-head", "הערה: " + crit_he.replace("{0}", "4.5")),
        ("final-dot-is-literal", low_en.replace("{0}", "4.5")[:-1] + "X"), ("number-dot-is-literal", low_en.replace("{0}", "4X5")),
        ("other-text", "Backup completed successfully."), ("html", "<b>" + low_en.replace("{0}", "4.5") + "</b>"),
    ]
    return out


def _selftest_matchers():
    n_pos = n_neg = 0
    for key, lang, text in _positives():
        got = classify(text)
        assert got == key, f"matcher: {lang} {key} text {text!r} classified as {got!r}"
        noisy = "\n      " + text.replace(" ", "\n\t  ", 1) + "   \r\n"             # the markup around the text collapses to the same string
        assert classify(noisy) == key, f"matcher: whitespace noise around {key} ({lang}) changes the result"
        n_pos += 1
    for label, text in _negatives():
        got = classify(text)
        assert got is None, f"matcher: {label} {text!r} must NOT match a disk alert, was classified as {got!r}"
        n_neg += 1
    # the two severities are not mixed up (low text never counts as critical and the other way round)
    p = {(q["key"], q["lang"]): q["value"] for q in patterns()}
    for lang in ("en", "he"):
        assert classify(p[("SystemAlert_DiskCritical", lang)].replace("{0}", "4.5")) == "SystemAlert_DiskCritical"
        assert classify(p[("SystemAlert_DiskLow", lang)].replace("{0}", "9.9")) == "SystemAlert_DiskLow"
    return n_pos, n_neg


def _dom_page(body, head=""):
    return f"<!DOCTYPE html><html lang='en'><head><meta charset='utf-8'><title>hx03</title>{head}</head><body>{body}</body></html>"


def _item(text, dismissable=False, extra_attr=""):
    button = "<button type='button' aria-label='Dismiss'>×</button>" if dismissable else ""
    return f"<div class='system-alert-item' {extra_attr}>\n  {text}\n  {button}\n</div>"


def _banner(*items):
    return "<div class='system-alerts' style='position: sticky; top: 0; z-index: 1050;'>" + "".join(items) + "</div>"


def _selftest_dom():
    """The page-side logic in a headless browser: parse-time exclusion, the dismiss button, containers, dynamic insertion, split text, a
    parser that is still inside the banner, the scope limit and the reported evidence. Local, route-served pages only."""
    import http.server
    import threading

    import ui
    from playwright.sync_api import sync_playwright

    pat = {(p["key"], p["lang"]): p["value"] for p in patterns()}
    crit = pat[("SystemAlert_DiskCritical", "en")].replace("{0}", "4.5")
    low = pat[("SystemAlert_DiskLow", "en")].replace("{0}", "9.9")
    crit_he = pat[("SystemAlert_DiskCritical", "he")].replace("{0}", "4.5")
    low_he = pat[("SystemAlert_DiskLow", "he")].replace("{0}", "7.2")
    other = [resx_values(RESX_EN)[k].replace("{0}", "3") for k in ("SystemAlert_NoBackups", "SystemAlert_WalSize")]
    other_he = resx_values(RESX_HE)["SystemAlert_NoBackups"]
    secure = resx_values(RESX_EN)["SystemAlert_DefaultHmacSecret"]
    results = {}

    state = {"first": None, "release": threading.Event(), "served": threading.Event()}
    page_for = {}

    class Handler(http.server.BaseHTTPRequestHandler):
        def log_message(self, *a):
            pass

        def do_GET(self):
            path = self.path.split("?")[0]
            if path == "/stream":                       # a response that stops INSIDE the banner until the test releases it
                head, tail = state["first"]
                self.send_response(200)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.send_header("Cache-Control", "no-store")
                self.end_headers()
                self.wfile.write(head.encode("utf-8"))
                self.wfile.flush()
                state["served"].set()
                if state["release"].wait(30):
                    self.wfile.write(tail.encode("utf-8"))
                return
            body = page_for.get(path)
            if body is None:
                self.send_error(404)
                return
            data = body.encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    port = server.server_address[1]
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    origin = f"http://127.0.0.1:{port}"

    SNAP = ("() => ({ items: Array.from(document.querySelectorAll('.system-alert-item')).map(i => i.textContent.replace(/\\s+/g, ' ').trim()), "
            "containers: document.querySelectorAll('.system-alerts').length, "
            "containerItems: Array.from(document.querySelectorAll('.system-alerts')).map(c => c.querySelectorAll('.system-alert-item').length), "
            "orphans: document.querySelectorAll('.system-alert-item').length - document.querySelectorAll('.system-alerts .system-alert-item').length })")

    try:
        with sync_playwright() as pw:
            browser = pw.chromium.launch(headless=True)
            try:
                with exclude_disk_alerts() as scope:
                    context = ui.new_context(browser)
                    assert scope.contexts == 1
                    page = context.new_page()

                    # A: static page, critical (no button) + a warning that is not about the disk -> the container stays with exactly the warning
                    page_for["/a"] = _dom_page(_banner(_item(crit), _item(other[0], dismissable=True)) + "<main id='m'>content</main>")
                    page.goto(origin + "/a", wait_until="domcontentloaded")
                    snap = page.evaluate(SNAP)
                    assert snap["items"] == [other[0] + " ×"], snap
                    assert snap["containers"] == 1 and snap["containerItems"] == [1] and snap["orphans"] == 0, snap
                    results["A_static_critical_plus_other"] = snap

                    # B: only the dismissable disk warning (with its button) -> the empty container is removed with it
                    page_for["/b"] = _dom_page(_banner(_item(low, dismissable=True)) + "<main>content</main>")
                    page.goto(origin + "/b", wait_until="domcontentloaded")
                    snap = page.evaluate(SNAP)
                    assert snap == {"items": [], "containers": 0, "containerItems": [], "orphans": 0}, snap
                    results["B_only_disk_low_container_removed"] = snap

                    # C: both disk alerts + a security alert + two more -> only the two disk alerts go; the order of the rest is kept
                    page_for["/c"] = _dom_page(_banner(_item(crit), _item(secure), _item(low, True), _item(other[1], True), _item(other[0], True)))
                    page.goto(origin + "/c", wait_until="domcontentloaded")
                    snap = page.evaluate(SNAP)
                    assert snap["items"] == [secure, other[1] + " ×", other[0] + " ×"], snap
                    assert snap["containers"] == 1 and snap["containerItems"] == [3], snap
                    results["C_two_disk_three_other"] = snap

                    # D: Hebrew page, both Hebrew disk strings + a Hebrew non-disk alert
                    page_for["/d"] = _dom_page(_banner(_item(crit_he), _item(low_he, True), _item(other_he, True)))
                    page.goto(origin + "/d", wait_until="domcontentloaded")
                    snap = page.evaluate(SNAP)
                    assert snap["items"] == [other_he + " ×"] and snap["containerItems"] == [1], snap
                    results["D_hebrew"] = snap

                    # E: no banner at all -> nothing to do, nothing reported
                    page_for["/e"] = _dom_page("<main>content</main>")
                    page.goto(origin + "/e", wait_until="domcontentloaded")
                    assert page.evaluate(SNAP)["containers"] == 0

                    # F: an unrelated element with a disk alert's text is not touched (only .system-alert-item is looked at), and the parent of a
                    # removed item is removed only when it is a .system-alerts container
                    page_for["/f"] = _dom_page(f"<p id='plain'>{crit}</p><div class='other-alert'>{low}</div><section id='wrap'>{_item(crit)}</section>")
                    page.goto(origin + "/f", wait_until="domcontentloaded")
                    assert page.evaluate("() => document.querySelectorAll('#plain, .other-alert').length") == 2
                    assert page.evaluate("() => !!document.getElementById('wrap') && document.querySelectorAll('.system-alert-item').length === 0"), "only a .system-alerts container is removed"

                    # G: a banner inserted after the load (innerHTML swap), a text that arrives in a second step, and a non-disk text that grows
                    page_for["/g"] = _dom_page("<main id='m'>content</main>")
                    page.goto(origin + "/g", wait_until="domcontentloaded")
                    page.evaluate("(h) => document.body.insertAdjacentHTML('afterbegin', h)", _banner(_item(crit), _item(low, True), _item(other[0], True)))
                    page.wait_for_function("() => document.querySelectorAll('.system-alert-item').length === 1")
                    snap = page.evaluate(SNAP)
                    assert snap["items"] == [other[0] + " ×"] and snap["containerItems"] == [1], snap
                    results["G1_dynamic_banner"] = snap
                    # (two separate evaluate calls: the observer sees the partial text first, the rest arrives as a characterData change)
                    page.evaluate("""([a, b]) => { const c = document.querySelector('.system-alerts');
                        const i1 = document.createElement('div'); i1.className = 'system-alert-item'; i1.id = 'late1'; c.appendChild(i1);        // empty item first
                        const i2 = document.createElement('div'); i2.className = 'system-alert-item'; i2.id = 'late2'; c.appendChild(i2);
                        i1.appendChild(document.createTextNode(a.slice(0, 20)));                                                                 // a partial disk text
                        i2.appendChild(document.createTextNode(b.slice(0, 12))); }""", [crit, other[1]])
                    assert page.evaluate("() => !!document.getElementById('late1') && !!document.getElementById('late2')"), "a partial text must not be removed"
                    page.evaluate("""([a, b]) => { document.getElementById('late1').firstChild.appendData(a.slice(20));                          // completed: a characterData change
                        document.getElementById('late2').firstChild.appendData(b.slice(12)); }""", [crit, other[1]])
                    page.wait_for_function("() => !document.getElementById('late1')")
                    snap = page.evaluate(SNAP)
                    assert snap["items"] == [other[0] + " ×", other[1]] and snap["containerItems"] == [2], snap
                    assert page.evaluate("() => !!document.getElementById('late2')"), "a non-disk text that grew must stay"
                    results["G2_split_text"] = snap
                    # a dynamic banner that holds only a disk alert drops its container too
                    page.evaluate("(h) => document.body.insertAdjacentHTML('beforeend', h)", _banner(_item(low, True)))
                    page.wait_for_function("() => document.querySelectorAll('.system-alerts').length === 1")

                    # H: the parser is still INSIDE the banner when the disk alert is complete: the alerts that follow must survive
                    state["first"] = ("<!DOCTYPE html><html><head><meta charset='utf-8'><title>hx03</title></head><body><div class='system-alerts'>"
                                      + _item(crit), _item(other[0], True) + "</div><main>content</main></body></html>")
                    state["release"].clear()
                    state["served"].clear()
                    page.goto(origin + "/stream", wait_until="commit")
                    assert state["served"].wait(15)
                    page.wait_for_function("() => document.querySelectorAll('.system-alert-item').length === 0 && document.querySelectorAll('.system-alerts').length === 1")
                    mid = page.evaluate("() => document.readyState")
                    state["release"].set()
                    page.wait_for_function("() => document.readyState === 'complete'")
                    snap = page.evaluate(SNAP)
                    assert mid == "loading", mid
                    assert snap["items"] == [other[0] + " ×"] and snap["containers"] == 1 and snap["containerItems"] == [1] and snap["orphans"] == 0, snap
                    results["H_parser_inside_banner"] = {"readyStateWhileHeld": mid, **snap}

                    # I: the filter reaches the harness: the scope recorded what was removed, per distinct text, with counts
                    for _ in range(400):                      # the reports travel through the Playwright connection: pump it until the last one is in
                        page.evaluate("() => 0")
                        if scope._seen.get(("SystemAlert_DiskCritical", crit), 0) >= 6 and scope._seen.get(("SystemAlert_DiskLow", low_he), 0) >= 1:
                            break
                    evidence = scope.excluded()
                    keys = {(e["key"], e["text"]) for e in evidence}
                    assert ("SystemAlert_DiskCritical", crit) in keys and ("SystemAlert_DiskLow", low) in keys, evidence
                    assert ("SystemAlert_DiskCritical", crit_he) in keys and ("SystemAlert_DiskLow", low_he) in keys, evidence
                    assert not any(e["key"] == "UNMATCHED" for e in evidence), evidence
                    assert {e["key"] for e in evidence} <= set(DISK_KEYS), evidence
                    counts = {(e["key"], e["text"]): e["count"] for e in evidence}
                    assert counts[("SystemAlert_DiskCritical", crit)] == 6, counts      # pages a, c, f and h once, page g twice (the dynamic banner and the split text)
                    assert page.evaluate("() => window.__smHostAlerts.errors.length") == 0
                    results["I_evidence"] = evidence
                    meta = scope.meta_fields()
                    assert meta["hostAlertsContexts"] == 1 and meta["hostAlerts"] == evidence

                    context.close()

                # J: a scope that excluded nothing records an empty list (and no context)
                assert HostAlertScope().meta_fields() == {"hostAlerts": [], "hostAlertsContexts": 0}

                # K: OUTSIDE the scope a context carries no filter: the page is served as the app renders it
                context2 = ui.new_context(browser)
                page2 = context2.new_page()
                page2.goto(origin + "/c", wait_until="domcontentloaded")
                snap = page2.evaluate(SNAP)
                assert len(snap["items"]) == 5 and snap["containerItems"] == [5], snap
                results["K_outside_scope_untouched"] = {"items": len(snap["items"])}
                context2.close()
            finally:
                browser.close()
    finally:
        state["release"].set()
        server.shutdown()
        server.server_close()
    return results


def _selftest_js_parity():
    """The JS RegExp built from the same sources agrees with Python's ``re`` on every positive and negative sample."""
    import ui
    from playwright.sync_api import sync_playwright
    samples = [t for _, _, t in _positives()] + [t for _, t in _negatives()]
    sources = [p["source"] for p in patterns()]
    with sync_playwright() as pw:
        browser = pw.chromium.launch(headless=True)
        try:
            context = ui.new_context(browser)
            page = context.new_page()
            page.set_content("<!DOCTYPE html><title>hx03</title>")
            js = page.evaluate("""([srcs, texts]) => { const res = srcs.map(s => new RegExp(s));
                return texts.map(t => { const n = t.replace(/\\s+/g, ' ').trim(); return res.findIndex(r => r.test(n)); }); }""", [sources, samples])
            context.close()
        finally:
            browser.close()
    for text, got in zip(samples, js):
        expected = next((i for i, s in enumerate(sources) if re.search(s, normalize_text(text))), -1)
        assert got == expected, f"JS and Python disagree on {text!r}: JS pattern {got}, Python pattern {expected}"
    return len(samples)


def selftest():
    n_pos, n_neg = _selftest_matchers()
    print(f"matchers: {len(patterns())} patterns (critical/low x en/he); {n_pos} positive samples all match, {n_neg} negative samples (the other "
          f"SystemAlert_* strings of both languages + arbitrary text) none matches")
    n = _selftest_js_parity()
    print(f"JS RegExp == Python re on all {n} samples")
    results = _selftest_dom()
    for name, value in results.items():
        print(f"dom {name}: {json.dumps(value, ensure_ascii=False)}")
    print("selftest ok: host_alerts (matchers, JS/Python parity, page-side filter: static / dynamic / split text / parser inside the banner / scope limit)")
    return 0


def main(argv):
    if argv == ["--selftest"]:
        return selftest()
    print(__doc__)
    return 0 if argv in ([], ["-h"], ["--help"]) else 3


if __name__ == "__main__":
    import host_alerts as _canonical       # ui.py imports host_alerts by name: run THAT copy, or the scope the self-test opens is not the one ui sees
    sys.exit(_canonical.main(sys.argv[1:]))
