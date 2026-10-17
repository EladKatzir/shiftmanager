"""Self-check of the harness's own UI helpers (ui.py) against the live isolated instance. Read-only.

Every helper that later tests rely on is exercised once, so a change in the app's markup or a regression in the
harness shows up here and not as a confusing failure inside a feature test:
  served_literal, poll_until, api_post (+ reload-rule guard), NetLog, ReloadWatch, reveal_row, qe_on/qe_off,
  click_cell_body + qe_type, search_select, run_axe (bypass_csp context only).
"""
import common
import ui

TAGS = ("harness",)
# The canary for the harness itself, not for the product: it stays OUT of the default selection and runs with
#   python run_e2e.py --tag harness
# (use it after changing ui.py / common.py / db.py or when the app markup the helpers rely on may have moved).
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA


def run(ctx):
    checks = {}

    # --- served_literal: the instance serves its own published (minified) JS ------------------------------------
    assert ui.served_literal("/js/calendar-quick-entry.js", "quickEntryActive"), "known literal missing from served QE script"
    assert not ui.served_literal("/js/calendar-quick-entry.js", "no-such-literal-9f2c1e"), "served_literal matched a bogus literal"
    checks["served_literal"] = "ok"

    context, page = ctx.login(PERSONA)
    net = ui.NetLog(page, "harness")
    watch = ui.ReloadWatch(page)

    # --- reload rule -----------------------------------------------------------------------------------------------
    ui.goto(page, "/Calendar/Overview?Start=" + common.iso(common.future_week_start()))
    try:
        ui.api_post(page, "/Api/Calendar/QuickAddDayNote", {})
        raise AssertionError("api_post did not refuse to run from the reload-prone Overview page")
    except RuntimeError as ex:
        assert "reload rule" in str(ex)
    checks["reload_guard"] = "ok"

    # --- api_post (no write: an invalid date is a 400), NetLog, ReloadWatch -------------------------------------------
    start = common.iso(common.future_week_start())
    ui.goto_actor_page(page, f"?Start={start}&Mode=user")
    watch.arm()
    # (Playwright delivers events when the script next calls it: wait for the response event, then inspect NetLog.)
    with ui.wait_response(page, "/Api/Calendar/QuickAddDayNote", method="POST", status=400):
        res = ui.api_post(page, "/Api/Calendar/QuickAddDayNote",
                          {"date": "not-a-date", "text": "QA-harness-selfcheck", "moleculeId": 1, "jobTypeId": 1, "tabId": None})
    assert res["status"] == 400 and res["json"] and res["json"].get("success") is False, res
    assert any(e["dir"] == "resp" and e["status"] == 400 and "QuickAddDayNote" in e["url"] for e in net.entries), net.dump()
    assert ctx.db.count("CalendarDayNotes", "Text = ?", ("QA-harness-selfcheck",)) == 0
    watch.assert_none("the Shifts page")
    assert res["truncated"] is False and res["jsonError"] is None and res["bodyLength"] == len(res["body"]), res
    checks["api_post_netlog_reloadwatch"] = "ok"

    # --- api_post parses the COMPLETE response: a JSON body far over the evidence limit must still parse ----------------------
    import json as _json
    big_obj = {"success": True, "items": [{"i": n, "text": "x" * 40} for n in range(120)]}
    big_json = _json.dumps(big_obj)
    big_html = "<html>" + ("y" * 4000) + "</html>"
    assert len(big_json) > ui.EVIDENCE_BODY_LIMIT * 3 and len(big_html) > ui.EVIDENCE_BODY_LIMIT

    def _fake(route):
        body = big_html if route.request.url.endswith("QA-harness-big-html") else big_json
        route.fulfill(status=200, content_type="text/html" if body is big_html else "application/json", body=body)

    page.route("**/Api/Calendar/QA-harness-big-*", _fake)
    try:
        big = ui.api_post(page, "/Api/Calendar/QA-harness-big-json", {})
        assert big["json"] == big_obj, "a valid JSON response over the evidence limit was not parsed"
        assert big["jsonError"] is None and big["truncated"] is True
        assert len(big["body"]) == ui.EVIDENCE_BODY_LIMIT and big["bodyLength"] == len(big_json)
        html = ui.api_post(page, "/Api/Calendar/QA-harness-big-html", {})
        assert html["json"] is None and html["jsonError"] and html["truncated"] is True and html["bodyLength"] == len(big_html)
    finally:
        page.unroute("**/Api/Calendar/QA-harness-big-*")
    empty = ui.parse_api_response(204, "")
    assert empty["json"] is None and empty["jsonError"] == "empty body" and empty["truncated"] is False
    checks["api_post_large_json"] = {"jsonChars": len(big_json), "parsed": True, "evidenceBodyChars": len(big["body"]),
                                     "nonJsonChars": len(big_html), "nonJsonJson": None}

    # --- poll_until (async condition, in-page loop) --------------------------------------------------------------------
    got = ui.poll_until(page, "async () => { window.__t = (window.__t || 0) + 1; return window.__t >= 3; }", timeout=5000, interval=50)
    assert got["ok"] and got["attempts"] >= 3, got
    try:
        ui.poll_until(page, "async () => false", timeout=600, interval=50)
        raise AssertionError("poll_until returned for a condition that never holds")
    except AssertionError as ex:
        assert "timed out" in str(ex), ex
    checks["poll_until"] = got

    # --- lazy rows: reveal the LAST row of the by-person view ---------------------------------------------------------
    info = page.evaluate("""() => { const rows = Array.from(document.querySelectorAll('tbody tr[data-row-id]'));
        const last = rows[rows.length - 1]; return { total: rows.length, lastId: last && last.getAttribute('data-row-id'),
        hiddenBefore: rows.filter(r => r.style.display === 'none').length }; }""")
    assert info["total"] > 0 and info["lastId"], info
    state = ui.reveal_row(page, info["lastId"])
    assert state == "visible", f"reveal_row({info['lastId']}) -> {state}"
    assert page.evaluate("(id) => document.querySelector('tr[data-row-id=\"' + CSS.escape(id) + '\"]').style.display !== 'none'", info["lastId"])
    checks["reveal_row"] = {"rows": info["total"], "hiddenBeforeReveal": info["hiddenBefore"], "state": state}

    # --- Quick Entry: real toggle, a cell click, typing -------------------------------------------------------------------
    ui.goto_actor_page(page, f"?Start={start}&Mode=shift")
    assert ui.qe_available(page), "no #quickEntryToggle for an assigner"
    assert ui.qe_on(page) is True and ui.qe_active(page)
    row_id = page.evaluate("() => document.querySelector('tbody tr[data-row-id]').getAttribute('data-row-id')")
    ui.click_cell_body(page, row_id, start)
    items = ui.qe_type(page, "a")
    assert items, "Quick Entry dropdown stayed empty"
    page.keyboard.press("Escape")
    assert ui.qe_off(page) is True and not ui.qe_active(page)
    checks["quick_entry"] = {"row": row_id, "dropdownRows": len(items)}

    # --- SearchableSelect: click -> type -> option click ------------------------------------------------------------------
    ui.goto(page, "/Admin/AuditLog")
    opt = page.evaluate("""() => { const s = document.getElementById('auditUserId'); const o = Array.from(s.options).find(o => o.value);
        return { value: o.value, label: o.textContent.trim() }; }""")
    picked = ui.search_select(page, "#auditUserId", opt["label"][:3], option_value=opt["value"])
    assert picked == opt["value"], (picked, opt)
    checks["search_select"] = {"value": picked}

    # --- axe: local copy, injected only into a bypass_csp context ------------------------------------------------------------
    axe_ctx = ctx.new_context(bypass_csp=True)
    axe_page = axe_ctx.new_page()
    ui.goto(axe_page, "/Auth/Login")
    axe = ui.run_axe(axe_page)
    assert axe["version"] == "4.10.2", axe["version"]
    checks["axe"] = {"version": axe["version"], "violations": len(axe["violations"]), "passes": axe["passes"]}

    ctx.save("harness_checks", checks)
    return checks
