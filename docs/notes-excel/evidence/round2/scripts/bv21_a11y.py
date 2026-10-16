"""BV-21: screen-reader proxy. axe-core (test-only, injected from cdnjs into the page under test) + accessible
names of the note-bearing elements. NOT a substitute for NVDA/JAWS/Narrator. ISOLATED instance only."""
import json
from playwright.sync_api import sync_playwright
from bv_common import *
from bv_ui import *

START = "2026-11-15"
AXE = "https://cdnjs.cloudflare.com/ajax/libs/axe-core/4.10.2/axe.min.js"
out = {}

NAMES_JS = r"""() => {
  const pick = (sel, n) => Array.from(document.querySelectorAll(sel)).slice(0, n).map(e => ({
     tag: e.tagName.toLowerCase(), role: e.getAttribute('role'), aria: e.getAttribute('aria-label'), title: e.getAttribute('title'),
     text: (e.textContent || '').replace(/\s+/g, ' ').trim().slice(0, 50), tabindex: e.getAttribute('tabindex') }));
  return { grid: pick('.excel-calendar table, .excel-calendar [role=grid]', 1), headerDay: pick('th.excel-calendar__header-day', 2),
           dayNote: pick('.excel-calendar__day-note', 2), dayNoteDelete: pick('.excel-calendar__day-note-delete', 2),
           cell: pick('.excel-calendar__cell', 2), addBtn: pick('.excel-calendar__add-btn', 2),
           textChip: pick('[data-entry-type="text"]', 2), ovChip: pick('[data-role-color="overview-note"]', 2),
           plainNote: pick('.excel-calendar__note', 2), assignment: pick('.excel-calendar__assignment', 2) };
}"""


def axe(page, include=None):
    page.add_script_tag(url=AXE)
    res = page.evaluate("""async (inc) => { const r = await axe.run(inc ? {include: [inc]} : document, {resultTypes: ['violations']});
        return r.violations.map(v => ({id: v.id, impact: v.impact, nodes: v.nodes.length, help: v.help, sample: v.nodes.slice(0, 2).map(n => n.target.join(' '))})); }""", include)
    return sorted(res, key=lambda v: ({"critical": 0, "serious": 1, "moderate": 2, "minor": 3}.get(v["impact"], 4), -v["nodes"]))


with sync_playwright() as p:
    b = p.chromium.launch(headless=True)
    page = login(new_context(b, bypass_csp=True), "moladmin.oren@test")  # CSP bypass for the test-only axe injection
    goto(page, f"/Calendar/Shifts?Start={START}&Mode=user&MoleculeId=1&JobTypeId=1&Tab=0")
    out["byperson_names"] = page.evaluate(NAMES_JS)
    out["byperson_axe_grid"] = axe(page, ".excel-calendar")
    goto(page, f"/Calendar/Shifts?Start={START}&Mode=shift&MoleculeId=1&JobTypeId=1&Tab=0")
    out["byshift_names"] = page.evaluate(NAMES_JS)
    out["byshift_axe_grid"] = axe(page, ".excel-calendar")
    # day-notes panel (header overflow "+N more" or the chip) and the QE input
    goto(page, f"/Calendar/Overview?Start={START}")
    qe_off(page)
    click_cell_body(page, "user-74", "2026-11-18", dbl=True)
    page.wait_for_timeout(600)
    out["overview_modal_axe"] = axe(page, "#noteModal") if page.evaluate("() => !!document.querySelector('#noteModal.is-open')") else "modal not open"
    out["overview_modal_names"] = page.evaluate("""() => { const m = document.querySelector('#noteModal'); if (!m) return null;
        return {role: m.getAttribute('role'), ariaModal: m.getAttribute('aria-modal'), labelledby: m.getAttribute('aria-labelledby'),
                textareaLabel: (() => { const t = m.querySelector('textarea'); if (!t) return null; const l = t.id && document.querySelector('label[for="' + t.id + '"]');
                    return {aria: t.getAttribute('aria-label'), label: l ? l.textContent.trim() : null, placeholder: t.placeholder}; })(),
                focusInside: m.contains(document.activeElement)}; }""")
    page.keyboard.press("Escape")
    goto(page, f"/Calendar/Chores?Start={START}")
    qe_off(page)
    click_cell_body(page, "user-74", "2026-11-19")
    page.wait_for_timeout(500)
    out["chores_notebox_names"] = page.evaluate("""() => { const t = Array.from(document.querySelectorAll('textarea, input[type=text]')).find(e => e.offsetParent && /note|הערה/i.test(e.placeholder || ''));
        return t ? {aria: t.getAttribute('aria-label'), labelledby: t.getAttribute('aria-labelledby'), placeholder: t.placeholder, focused: document.activeElement === t} : null; }""")
    try:
        out["chores_aria_snapshot_row74"] = page.locator('tr[data-row-id="user-74"]').aria_snapshot()[:1500]
    except Exception as e:
        out["chores_aria_snapshot_row74"] = repr(e)[:200]
    b.close()
report(out)
