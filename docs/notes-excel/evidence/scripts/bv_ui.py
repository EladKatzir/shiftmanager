"""UI helpers shared by the BV scripts."""
import json

FIND_BODY_POINT = """([rowId, date]) => {
  const sel = '.excel-calendar__cell[data-row-id="' + CSS.escape(rowId) + '"][data-date="' + CSS.escape(date) + '"]';
  const cell = document.querySelector(sel);
  if (!cell) return { found: false };
  cell.scrollIntoView({ block: 'center', inline: 'center' });
  const r = cell.getBoundingClientRect();
  const bad = el => !!(el && el.closest && (el.closest('.excel-calendar__add-btn') || el.closest('.excel-calendar__assignment') || el.closest('button') || el.closest('a') || el.closest('select') || el.closest('.excel-calendar__badges') || el.closest('.excel-calendar__note') || el.closest('.excel-calendar__capacity-badge')));
  for (let fy = 0.85; fy >= 0.15; fy -= 0.1) {
    for (let fx = 0.15; fx <= 0.85; fx += 0.1) {
      const x = r.left + r.width * fx, y = r.top + r.height * fy;
      const el = document.elementFromPoint(x, y);
      if (el && cell.contains(el) && !bad(el)) return { found: true, x, y, w: r.width, h: r.height };
    }
  }
  return { found: true, x: null, y: null, w: r.width, h: r.height, note: 'no free point' };
}"""


def cell_selector(row_id, date):
    return f'.excel-calendar__cell[data-row-id="{row_id}"][data-date="{date}"]'


REVEAL_STEP = """([rowId]) => {
  const tr = document.querySelector('tr[data-row-id="' + CSS.escape(rowId) + '"]');
  if (!tr) return 'missing';
  if (tr.style.display !== 'none') return 'visible';
  // Lazy rows (calendar-lazy-rows.js) reveal batches as the user scrolls toward the sentinel.
  const grid = document.querySelector('.excel-calendar');
  if (grid) grid.scrollTop = grid.scrollHeight;
  window.scrollTo(0, document.body.scrollHeight);
  const s = document.querySelector('.calendar-lazy-sentinel');
  if (s) s.scrollIntoView({ block: 'end' });
  return 'hidden';
}"""


def reveal_row(page, row_id, max_steps=25):
    for _ in range(max_steps):
        state = page.evaluate(REVEAL_STEP, [row_id])
        if state != "hidden":
            return state
        page.wait_for_timeout(250)
    return "hidden"


def click_cell_body(page, row_id, date, dbl=False):
    reveal_row(page, row_id)
    pt = page.evaluate(FIND_BODY_POINT, [row_id, date])
    if not pt.get("found"):
        raise RuntimeError(f"cell not found {row_id} {date}")
    if pt.get("x") is None:
        raise RuntimeError(f"no free body point in cell {row_id} {date}: {pt}")
    if dbl:
        page.mouse.dblclick(pt["x"], pt["y"])
    else:
        page.mouse.click(pt["x"], pt["y"])
    return pt


def qe_on(page):
    """Turn Quick Entry ON via the real toggle (no-op if already on)."""
    btn = page.locator("#quickEntryToggle")
    if btn.count() == 0:
        return False
    if "btn-primary" not in (btn.get_attribute("class") or ""):
        btn.click()
        page.wait_for_timeout(300)
    return "btn-primary" in (btn.get_attribute("class") or "")


def qe_off(page):
    btn = page.locator("#quickEntryToggle")
    if btn.count() == 0:
        return False
    if "btn-primary" in (btn.get_attribute("class") or ""):
        btn.click()
        page.wait_for_timeout(300)
    return True


def api_post(page, url, body, table_headers=False):
    """POST from inside the page the way the app's own JS does (same-origin cookies + CSRF headers)."""
    js = """async ([url, body, tableHeaders]) => {
      const h = { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' };
      const tok = document.querySelector('input[name="__RequestVerificationToken"]');
      if (tok) h['RequestVerificationToken'] = tok.value;
      const r = await fetch(url, { method: 'POST', headers: h, credentials: 'same-origin', body: JSON.stringify(body) });
      let text = await r.text();
      return { status: r.status, body: text.slice(0, 800) };
    }"""
    return page.evaluate(js, [url, body, table_headers])


def dropdown_items(page):
    return page.evaluate("""() => Array.from(document.querySelectorAll('.quick-entry-dropdown .quick-entry-item, .quick-entry-dropdown .quick-entry-no-matches, .quick-entry-dropdown .quick-entry-group-header'))
        .map(e => ({ cls: e.className, text: e.textContent.trim().slice(0, 80) }))""")


def dumps(o):
    return json.dumps(o, ensure_ascii=False, default=str)
