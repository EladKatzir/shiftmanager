from playwright.sync_api import sync_playwright
from bv_common import login, goto, shot, report, new_context
from bv_ui import qe_off, cell_selector, reveal_row
with sync_playwright() as p:
    br = p.chromium.launch(headless=True); ctx = new_context(br); pg = login(ctx, "moladmin.oren@test")
    goto(pg, "/Calendar/Overview?Start=2026-11-08"); qe_off(pg)
    reveal_row(pg, "user-75")
    loc = pg.locator(cell_selector("user-75", "2026-11-12")); loc.scroll_into_view_if_needed(); b = loc.bounding_box()
    pg.mouse.dblclick(b["x"] + b["width"]/2, b["y"] + b["height"]/2)
    pg.wait_for_selector("#noteModal.is-open", timeout=5000); pg.wait_for_timeout(400)
    info = pg.evaluate("""() => { const d = document.getElementById('deleteNoteBtn'); const cs = getComputedStyle(d);
        const t = document.getElementById('noteText'); const tr = t.getBoundingClientRect();
        const cx = tr.left + tr.width/2, cy = tr.top + 8; const topAtTextarea = document.elementFromPoint(cx, cy);
        const title = document.getElementById('noteModalTitle').getBoundingClientRect();
        const topAtTitle = document.elementFromPoint(title.left + 5, title.top + 5);
        const info = document.querySelector('.modal__user-info').getBoundingClientRect();
        const topAtInfo = document.elementFromPoint(info.left + info.width/2, info.top + info.height/2);
        const desc = e => e ? (e.id ? '#' + e.id : '') + '.' + (e.className || e.tagName).toString().split(' ').slice(0,2).join('.') : null;
        return { deleteHiddenProp: d.hidden, deleteDisplay: cs.display, deleteVisible: d.getBoundingClientRect().width > 0 && cs.visibility !== 'hidden',
                 elementAtTextareaTop: desc(topAtTextarea), textareaReachable: t.contains(topAtTextarea) || topAtTextarea === t,
                 elementAtTitle: desc(topAtTitle), elementAtUserInfo: desc(topAtInfo) }; }""")
    shot(pg, "bv07d_overview_modal_layering")
    report(info); br.close()
