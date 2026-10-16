from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context
from bv_ui import reveal_row
PROBE = """([row, date]) => {
  const c = document.querySelector('.excel-calendar__cell[data-row-id="'+row+'"][data-date="'+date+'"]');
  const g = document.querySelector('.excel-calendar');
  const label = document.querySelector('.excel-calendar__row-label');
  const lw = label ? label.getBoundingClientRect().right : 0;
  if (g && c) g.scrollLeft = Math.max(0, c.offsetLeft - (lw + 40));
  c.scrollIntoView({block:'center', inline:'nearest'});
  const r = c.getBoundingClientRect();
  const pts = [];
  for (const [fx,fy] of [[0.5,0.85],[0.25,0.85],[0.75,0.85],[0.5,0.5],[0.25,0.3]]) {
    const x = r.left + r.width*fx, y = r.top + r.height*fy, e = document.elementFromPoint(x,y);
    pts.push({x, y, el: e ? (e.className || e.tagName) : null, inCell: !!(e && c.contains(e))});
  }
  return {rect: {l:r.left,t:r.top,w:r.width,h:r.height}, labelRight: lw, pts};
}"""
def state(pg):
    return pg.evaluate("() => ({ sheet: document.querySelectorAll('.bottom-sheet--open').length, qe: !!document.querySelector('.quick-entry-input'), modal: !!document.querySelector('#noteModal.is-open'), fields: Array.from(document.querySelectorAll('.bottom-sheet--open input, .bottom-sheet--open textarea, .bottom-sheet--open select, .bottom-sheet--open button')).map(e => e.tagName+':'+(e.placeholder||e.textContent||e.name||'').trim().slice(0,30)) })")
out = {}
with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    c = new_context(b, viewport={"width": 412, "height": 915}, has_touch=True, is_mobile=True)
    tp = login(c, "moladmin.oren@test")
    tp.evaluate("() => localStorage.setItem('quickEntryActive', 'true')")
    goto(tp, "/Calendar/Shifts?Start=2026-11-01&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    tp.wait_for_timeout(700)
    pr = tp.evaluate(PROBE, ["shift-1", "2026-11-05"])
    good = next((p for p in pr["pts"] if p["inCell"] and "add-btn" not in str(p["el"])), None)
    if good:
        tp.touchscreen.tap(good["x"], good["y"]); tp.wait_for_timeout(900)
    out["shifts_qe_on"] = {"qeActive": tp.evaluate("() => window.quickEntryActive === true"), "probe": pr, "tappedAt": good, "state": state(tp)}
    shot(tp, "bv04c_touch_shifts_qe_on")
    tp.keyboard.press("Escape")
    goto(tp, "/Calendar/Overview?Start=2026-11-01")
    reveal_row(tp, "user-74")
    pr = tp.evaluate(PROBE, ["user-74", "2026-11-07"])
    good = next((p for p in pr["pts"] if p["inCell"] and "add-btn" not in str(p["el"])), None)
    if good:
        tp.touchscreen.tap(good["x"], good["y"]); tp.wait_for_timeout(900)
    out["overview_single_tap"] = {"probe": pr, "tappedAt": good, "state": state(tp)}
    shot(tp, "bv04c_touch_overview_tap")
    report(out)
    b.close()
