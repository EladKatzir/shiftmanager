"""P0-04 (DEF-HC, BV-07b): the Overview legacy note ("C") is always visible and safely editable.

Always-on fix, so this test has no switch: it must be GREEN on the build with P0-04 and RED on the base build without it
(``run_isolated.ps1 -Build <sha>`` for each).  It runs on the ISOLATED instance and its database only.

What it proves (each item is a "section"; a failing or crashing section is recorded as a problem and the run continues, so a
RED run on the base build lists everything that is wrong, and still captures the base-build visuals; a harness safety refusal,
``common.ConfigError``, is not a recorded problem: it aborts the run):

 1. Visible.   A C note on a cell that holds a HOME chip (seeded through Quick Entry "day at") is rendered after the chip; so is
               one behind many chips and one behind a shift chip.  Team's own-desk view shows it behind the chip too.
 2. Editable.  Reopening the editor pre-fills the textarea with the stored note, the editor's user name is the clean row-label
               name (no reorder grip), and ``data-legacy-overview-note`` (Overview only) carries the stored text.
 3. Delete.    The Delete button is shown only when a note exists (hidden on an empty cell, with COMPUTED display none), and the
               delete goes through ``FeedbackModal.confirm`` - ``window.confirm`` is instrumented and must never be called.
 4. Safe.      Reopen + cancel / Escape / close leaves the DB row byte-identical and sends no SaveNote request.
 4b. Edit.     Changing the prefilled text of an existing note and saving stores exactly the edited text (byte for byte; a Hebrew
               string in the RTL flow), the cell shows it, and the note is then put back so cleanup finds nothing.
 5. R17.       Over the editor, the confirmation's dialog and backdrop are above the editor, the editor is not reachable while
               it is open, a click on the confirmation's backdrop cancels it and leaves the editor open with the typed text, Escape
               on it closes only the confirmation; after the backdrop click, after Escape and after Cancel focus is back in
               ``#noteText``; Cancel also restores ``body`` overflow to the value it had when the confirmation opened.  The
               confirmation shows what Overview passes to ``FeedbackModal.confirm`` - title and OK label "Delete", Cancel label
               "Cancel" (Hebrew: the he-IL strings in the RTL flow), a message - and a destructive (``btn-danger``) OK button.
 6. Sad paths. A 500-character note (the legacy limit) is clamped to two lines in the cell but whole in the editor and the title;
               a ``<script>`` note is shown as text everywhere and never executes; a cell with many chips shows the note after
               the last chip.
 7. RTL.       The visible / editable / R17 checks again under the he-IL culture cookie (``dir=rtl``).
 8. Warm cache. The new styles are inline ``<style>`` of the page documents (not an external, possibly stale, stylesheet) and apply on
               a warm-cache navigation.  For the real "no hard refresh across a deploy" proof run it twice with one browser profile:
               ``--arg warm=prime --arg warm_profile=<dir>`` on the base build, then ``--arg warm=check --arg warm_profile=<dir>``
               on the build with P0-04.  ``prime`` writes the build it ran on into a marker file in the profile folder; ``check``
               records a problem when the marker is missing or names the build under test (a profile primed by the same build
               proves nothing across builds).
 9. Served.    The minified ``/js/feedback-modal.js`` the instance serves contains the stacking literal of this change.

It also records VISUAL evidence (computed styles, rectangles, element screenshots, the print layout via ``emulate_media``) for the
Overview and Team cells with and without notes: ``--arg compare=<the other build's p0_04 visual json>`` prints the differences.

Opt-in (``DEFAULT = False``): it writes QA fixtures (a day-at, shifts, a chore, a text entry, an on-duty, notes) into the isolated DB
and removes them again; the run fails when anything is left.
"""
import contextlib
import json
import os
import sqlite3

from playwright.sync_api import Error as PlaywrightError
from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import legacy_switch
import scn
import ui

TAGS = ("p0-04", "overview", "note")
DEFAULT = False

PERSONA = common.DEFAULT_PERSONA

QE_INPUT = "input.quick-entry-input"
SERVED_LITERAL = "calc(var(--z-modal, 1050) + 2)"      # feedback-modal.js: the dialog's z-index (R17)
SERVED_LITERAL_BACKDROP = "calc(var(--z-modal, 1050) + 1)"
SHORT_WAIT = 6000      # for something that should appear; the base build never shows some of these, so it must not cost 15 s each

NOTE_C = "QA-P004 C note behind a HOME chip"
NOTE_MANY = "QA-P004 note behind many chips"
NOTE_RTL = "QA-P004 הערה מאחורי שבץ"
NOTE_LONG = (" ".join(f"long{n:02d}" for n in range(1, 120)) + " end")[:500].rstrip()
NOTE_SCRIPT = "<script>window.__p004xss=1</script> & \"quoted\" 'single' <b>bold</b>"
# appended to the prefilled note by the edit-and-save case (the he-IL one is Hebrew with quotes, so the RTL flow stores Hebrew text)
NOTE_EDIT_SUFFIX = {"en": " -- edited by the QA run", "he": " -- נערך: \"שלום\" 'עולם'"}

# What Overview's deleteNote() passes to FeedbackModal.confirm (Pages/Calendar/Overview.cshtml): title and okLabel = Localizer["Delete"],
# cancelLabel = Localizer["Cancel"], message = Localizer["DeleteNoteConfirm"] (checked for being non-empty).  The values are the ones in
# Resources/SharedResources.resx (en) and Resources/SharedResources.he-IL.resx (he).
CONFIRM_STRINGS = {"en": {"title": "Delete", "ok": "Delete", "cancel": "Cancel"},
                   "he": {"title": "מחק", "ok": "מחק", "cancel": "ביטול"}}
WARM_MARKER_FILE = "p004-primed-build.txt"      # written into the browser profile folder by ``--arg warm=prime``

# ----------------------------------------------------------------------------------------------------------------------
# page-side probes
# ----------------------------------------------------------------------------------------------------------------------
DIALOG_SHIM_JS = """(() => {
  const rec = (kind, msg) => { try { window.smRecordDialog(kind, String(msg)); } catch (e) { (window.__smDialogs = window.__smDialogs || []).push([kind, String(msg)]); } };
  window.confirm = (m) => { rec('confirm', m); return false; };
  window.alert = (m) => { rec('alert', m); };
  window.prompt = (m) => { rec('prompt', m); return null; };
})();"""

CELL_JS = r"""(sel) => {
  const c = document.querySelector(sel);
  if (!c) return null;
  const note = c.querySelector('.excel-calendar__note');
  const chips = Array.from(c.querySelectorAll('.excel-calendar__assignment'));
  const cr = c.getBoundingClientRect();
  let n = null;
  if (note) {
    const cs = getComputedStyle(note), r = note.getBoundingClientRect();
    const lh = parseFloat(cs.lineHeight);
    n = { text: note.textContent, title: note.getAttribute('title'), display: cs.display, clamp: cs.getPropertyValue('-webkit-line-clamp'),
          overflow: cs.overflow, fontSize: cs.fontSize, lineHeight: cs.lineHeight, color: cs.color, direction: cs.direction,
          textAlign: cs.textAlign, height: r.height, left: r.left, right: r.right, top: r.top, scrollHeight: note.scrollHeight,
          clientHeight: note.clientHeight, lines: lh ? Math.round(r.height / lh * 100) / 100 : null,
          visible: r.width > 0 && r.height > 0 && cs.visibility !== 'hidden' && cs.display !== 'none',
          insideChip: !!note.closest('.excel-calendar__assignment'),
          afterChips: chips.every(ch => !!(ch.compareDocumentPosition(note) & Node.DOCUMENT_POSITION_FOLLOWING)) };
  }
  return { attr: c.hasAttribute('data-legacy-overview-note') ? c.getAttribute('data-legacy-overview-note') : null,
           chipCount: chips.length, chipTexts: chips.map(a => a.textContent.trim().replace(/\s+/g, ' ').slice(0, 30)),
           homeChips: c.querySelectorAll('.excel-calendar__assignment[data-is-home="1"]').length,
           dayAt: !!c.querySelector('.excel-calendar__badge--dayat'),
           note: n, cellHeight: cr.height, cellLeft: cr.left, cellRight: cr.right,
           scripts: c.querySelectorAll('script').length, injected: c.querySelectorAll('b, img').length,
           xss: window.__p004xss === undefined ? null : window.__p004xss,
           dir: document.documentElement.dir, lang: document.documentElement.lang };
}"""

EDITOR_JS = r"""() => {
  const modal = document.getElementById('noteModal');
  if (!modal) return null;
  const ta = document.getElementById('noteText'), del = document.getElementById('deleteNoteBtn');
  const dcs = getComputedStyle(del), r = del.getBoundingClientRect();
  const row = Array.from(document.querySelectorAll('tbody tr[data-row-id]')).find(t => t.dataset.rowId === 'user-' + document.getElementById('noteUserId').value);
  const nameSpan = row ? row.querySelector('.excel-calendar__row-label-name') : null;
  // Is each control really the topmost element at its centre?  (an id rule once left #noteModal at z-index 1000, UNDER the sticky toolbar
  // (z 1020) and the sticky columns: the title and the X were hidden behind the toolbar at a 1000 px viewport)
  const hit = (e) => { if (!e) return null; const b = e.getBoundingClientRect(); const t = document.elementFromPoint(b.left + b.width / 2, b.top + b.height / 2);
                       return !!t && (t === e || e.contains(t)); };
  const reach = { title: hit(document.getElementById('noteModalTitle')), close: hit(modal.querySelector('.modal__close')), textarea: hit(ta),
                  cancel: hit(modal.querySelector('.btn-ghost')), save: hit(modal.querySelector('.btn-primary')) };
  return { open: modal.classList.contains('is-open'), reach: reach, text: ta.value, userName: document.getElementById('noteUserName').textContent,
           rowName: nameSpan ? nameSpan.textContent.trim() : null, gripInRow: !!(row && row.querySelector('.excel-calendar__row-grip')),
           deleteHidden: del.hidden, deleteDisplay: dcs.display, deleteShown: dcs.display !== 'none' && r.width > 0 && r.height > 0,
           activeId: document.activeElement ? document.activeElement.id : null, bodyOverflow: document.body.style.overflow };
}"""

STACK_JS = r"""() => {
  const conf = document.getElementById('js-feedback-confirm'), back = document.getElementById('js-feedback-confirm-backdrop');
  const ed = document.getElementById('noteModal');
  if (!conf || !back || !ed) return { present: false };
  const z = e => { const v = parseInt(getComputedStyle(e).zIndex, 10); return Number.isNaN(v) ? null : v; };
  const kind = e => !e ? 'none' : (conf.contains(e) ? 'confirm-box' : (e === back ? 'confirm-backdrop' : (ed.contains(e) ? 'editor' : 'other')));
  const at = (x, y) => kind(document.elementFromPoint(x, y));
  const center = e => { const r = e.getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; };
  const controls = {};
  [['textarea', '#noteText'], ['save', '#noteModal .btn-primary'], ['cancel', '#noteModal .btn-ghost'], ['delete', '#deleteNoteBtn'], ['close', '#noteModal .modal__close']]
    .forEach(([k, s]) => { const e = document.querySelector(s); if (e) { const [x, y] = center(e); controls[k] = at(x, y); } });
  return { present: true, open: conf.classList.contains('is-open'), lang: document.documentElement.lang, confirmZ: z(conf), backdropZ: z(back), editorZ: z(ed),
           outsideTopmost: at(8, 8), controls, bodyOverflow: document.body.style.overflow,
           title: (conf.querySelector('.modal__title') || {}).textContent, message: (conf.querySelector('.feedback-message') || {}).textContent,
           okLabel: (conf.querySelector('[data-action="ok"]') || {}).textContent, okClass: (conf.querySelector('[data-action="ok"]') || {}).className,
           cancelLabel: (conf.querySelector('[data-action="cancel"]') || {}).textContent };
}"""

RESOURCES_JS = r"""() => performance.getEntriesByType('resource')
  .filter(e => /\/(css|js)\//.test(e.name) || e.name.includes('/lib/'))
  .map(e => ({ name: e.name.replace(location.origin, ''), transferSize: e.transferSize, decodedBodySize: e.decodedBodySize, initiator: e.initiatorType }))"""

INLINE_STYLES_JS = r"""() => Array.from(document.querySelectorAll('style')).map(s => s.textContent)
  .filter(t => t.includes('.excel-calendar__note')).map(t => ({ hasClamp: /-webkit-line-clamp\s*:\s*2/.test(t),
                                                               hasHiddenRule: t.includes('#noteModal [hidden]'), length: t.length }))"""


# ----------------------------------------------------------------------------------------------------------------------
# helpers
# ----------------------------------------------------------------------------------------------------------------------
class Section:
    """Run a block of checks; a failed wait or assertion inside it is RECORDED as a problem and the run continues (the next section
    starts from a fresh navigation), so a RED run lists everything, and an unexpected exception type still propagates."""

    def __init__(self, problems, name):
        self.problems, self.name = problems, name

    def __enter__(self):
        return self

    def __exit__(self, et, ev, tb):
        if et is None:
            return False
        if issubclass(et, common.ConfigError):
            return False          # a harness safety refusal (wrong instance, a path outside the allowed folders ...) aborts the run; it is not a finding
        if issubclass(et, (PlaywrightTimeout, PlaywrightError, AssertionError, RuntimeError)):
            first = " | ".join(l.strip() for l in str(ev).splitlines()[:30] if l.strip())[:2400]
            earlier = ev.__context__
            if earlier is not None and earlier is not ev and not ev.__suppress_context__:
                first += f" [raised while handling {type(earlier).__name__}: {(str(earlier).splitlines() or [''])[0][:300]}]"
            self.problems.append(f"{self.name}: section stopped by {et.__name__}: {first}")
            return True
        return False


def check(problems, cond, message):
    if not cond:
        problems.append(message)
    return bool(cond)


def cell(page, ids, day):
    return page.evaluate(CELL_JS, ui.cell_selector(ids.row_user(), day))


def editor(page):
    return page.evaluate(EDITOR_JS)


def overview_url(start):
    return f"/Calendar/Overview?Start={start}"


def open_overview(page, start):
    ui.goto(page, overview_url(start))
    ui.qe_off(page)


def open_editor(page, ids, day, chips=True):
    """Double-click a cell on Overview and wait for the editor.  A cell with chips: centre (the research 'hidden C' case);
    an empty cell: a free body point."""
    ui.reveal_row(page, ids.row_user())
    wait_hidden(page, "noteModal")          # a previous editor fades out and meanwhile still intercepts the mouse
    page.evaluate("""() => { window.__p004ev = []; if (!window.__p004evOn) { window.__p004evOn = true;
        ['mousedown', 'click', 'dblclick'].forEach(t => document.addEventListener(t, e => window.__p004ev.push([t, e.detail, e.target.tagName + '#' + e.target.id + '.' + (e.target.className || '').toString().slice(0, 40) + ' in ' + ((e.target.closest('[id]') || {}).id || '')]), true)); } }""")
    if chips:
        ui.dblclick_cell_center(page, ids.row_user(), day)
    else:
        try:
            ui.click_cell_body(page, ids.row_user(), day, dbl=True)
        except RuntimeError as ex:
            diag = page.evaluate("""(sel) => { const c = document.querySelector(sel); if (!c) return 'no cell'; const r = c.getBoundingClientRect();
                const top = (fx, fy) => { const e = document.elementFromPoint(r.left + r.width * fx, r.top + r.height * fy); return e ? (e.tagName + '.' + (e.className || '').toString().slice(0, 60) + '#' + e.id) : null; };
                return { rect: [r.left, r.top, r.width, r.height], viewport: [innerWidth, innerHeight], centre: top(0.5, 0.5), topLeft: top(0.2, 0.2), bottomRight: top(0.8, 0.8) }; }""",
                                ui.cell_selector(ids.row_user(), day))
            raise AssertionError(f"{ex} - what is on top of the cell: {diag}") from None
    try:
        page.wait_for_selector("#noteModal.is-open", timeout=SHORT_WAIT)
    except PlaywrightTimeout:
        diag = page.evaluate("""() => { const m = document.getElementById('noteModal');
            return { modal: m ? { cls: m.className, visibility: getComputedStyle(m).visibility, opacity: getComputedStyle(m).opacity } : null,
                     qeInput: !!document.querySelector('.quick-entry-input'), sheet: !!document.querySelector('.bottom-sheet--open'),
                     confirmOpen: !!document.querySelector('#js-feedback-confirm.is-open'), events: window.__p004ev, active: document.activeElement && document.activeElement.tagName }; }""")
        raise AssertionError(f"the editor did not open on a double-click in {day} (chips={chips}): {diag}") from None


def wait_hidden(page, element_id, timeout=SHORT_WAIT):
    """Wait until a modal is really out of the way: it fades out (its wrapper keeps ``visibility: visible`` until the transition ends and its
    children inherit the change a frame later), and until then it still intercepts the mouse.  Condition: the wrapper AND every
    descendant compute to ``visibility: hidden``; then two animation frames, so hit-testing has caught up."""
    page.wait_for_function(
        "(id) => { const m = document.getElementById(id); if (!m) return true; if (getComputedStyle(m).visibility !== 'hidden') return false;"
        " return Array.from(m.querySelectorAll('*')).every(e => getComputedStyle(e).visibility === 'hidden'); }",
        arg=element_id, timeout=timeout)
    page.evaluate("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))")


def close_editor_cancel(page):
    page.click("#noteModal .btn-ghost")
    page.wait_for_function("() => !document.getElementById('noteModal').classList.contains('is-open')", timeout=SHORT_WAIT)
    wait_hidden(page, "noteModal")


def save_editor(page):
    origin = ui.doc_origin(page)
    with page.expect_response(lambda r: "handler=SaveNote" in r.url, timeout=15000) as ri:
        page.click("#noteModal .btn-primary")
    status = ri.value.status
    ui.wait_new_document(page, origin)
    return status


def note_row(ids, day):
    rows = db.q("SELECT Id, Text, UpdatedAt, CreatedByUserId, CompanyId FROM CalendarTextEntries WHERE EntryType = 1 AND UserId = ? AND Date = ? ORDER BY Id",
                (ids.subject, day))
    return rows


def seed_note(page, ids, day, text):
    """Store a C note through the Overview endpoint (from the reload-free Shifts page)."""
    res = ui.api_post(page, "/Calendar/Overview?handler=SaveNote", {"userId": ids.subject, "date": day, "note": text})
    ok = res["status"] == 200 and isinstance(res.get("json"), dict) and res["json"].get("success") is True
    return ok, res["status"]


def seed_home_chip(page, ids, start, day, label):
    """A HOME chip + a 'day at' badge through Quick Entry 'day at <label>' on the person view (the research BV-06 route)."""
    ui.goto(page, ids.shifts(start, "user"))
    ui.qe_on(page)
    ui.click_cell_body(page, ids.row_user(), day)
    page.wait_for_selector(QE_INPUT, state="visible")
    ui.qe_type(page, f"day at {label}")
    with page.expect_response(lambda r: "QuickAddTimeOff" in r.url) as ri:
        page.keyboard.press("Enter")
    status = ri.value.status
    page.wait_for_function("(sel) => { const c = document.querySelector(sel); return !!c && !!c.querySelector('.excel-calendar__assignment[data-is-home=\"1\"]'); }",
                           arg=ui.cell_selector(ids.row_user(), day), timeout=15000)
    ui.qe_off(page)
    return status


def shot_cell(page, ids, day, name):
    loc = page.locator(ui.cell_selector(ids.row_user(), day)).first
    path = os.path.join(common.evid_dir(), name + ".png")
    loc.scroll_into_view_if_needed()
    loc.screenshot(path=path)
    return os.path.basename(path)


def shot_settled(page, name):
    """Screenshot after every FINITE CSS transition/animation (the modals fade in) has finished, so the picture shows the final state, not a
    half-transparent frame.  Infinite animations (spinners, pulses) are not waited for: they never finish.  Bounded by SHORT_WAIT."""
    page.wait_for_function(
        "() => document.getAnimations().filter(a => a.effect && isFinite(a.effect.getComputedTiming().endTime)).every(a => a.playState !== 'running')",
        timeout=SHORT_WAIT)
    return ui.shot(page, name)


def is_visible_px(v, lo, hi):
    return v is not None and lo <= v <= hi


OVER_MODAL_SETUP_JS = r"""(kind) => {
  // A page modal exactly as the shared stylesheet lays one out: the full-viewport wrapper at --z-modal (what HierarchyTree's modal and the touch
  // bottom sheet sit at), independent of Overview's own #noteModal so the component is tested on its own.
  const host = document.createElement('div');
  host.id = 'p004ModalProbe';
  host.className = 'modal--fullscreen-wrapper is-open';
  host.innerHTML = '<div class="modal__content" style="padding:24px"><button type="button" id="p004ProbeBtn">probe</button></div>';
  document.body.appendChild(host);
  document.body.style.overflow = 'hidden';                      // the lock a page modal holds
  window.__p004ProbeClicks = 0;
  host.addEventListener('click', () => { window.__p004ProbeClicks++; });
  window.__p004Result = 'pending';
  if (kind === 'confirm') window.FeedbackModal.confirm('warning', { message: 'probe' }).then(v => { window.__p004Result = v; });
  else window.FeedbackModal.show('error', 'probe');
  return { hostZ: parseInt(getComputedStyle(host).zIndex, 10) };
}"""

OVER_MODAL_READ_JS = r"""(dialogId) => {
  const host = document.getElementById('p004ModalProbe'), dlg = document.getElementById(dialogId), back = document.getElementById(dialogId + '-backdrop');
  const z = e => { const v = parseInt(getComputedStyle(e).zIndex, 10); return Number.isNaN(v) ? null : v; };
  const kind = e => !e ? 'none' : (dlg.contains(e) ? 'dialog' : (e === back ? 'dialog-backdrop' : (host.contains(e) ? 'page-modal' : 'other')));
  const btn = document.getElementById('p004ProbeBtn').getBoundingClientRect();
  return { hostZ: z(host), dialogZ: z(dlg), backdropZ: z(back), outside: kind(document.elementFromPoint(8, 8)),
           overProbeButton: kind(document.elementFromPoint(btn.left + btn.width / 2, btn.top + btn.height / 2)),
           bodyOverflow: document.body.style.overflow, result: window.__p004Result, probeClicks: window.__p004ProbeClicks };
}"""

OVER_MODAL_TEARDOWN_JS = r"""() => { const h = document.getElementById('p004ModalProbe'); if (h) h.remove(); document.body.style.overflow = ''; }"""

Z_MODAL_JS = "() => getComputedStyle(document.documentElement).getPropertyValue('--z-modal')"


def z_modal_token(page):
    """The page's own ``--z-modal`` design token as an int (None when it is missing or not an integer)."""
    raw = (page.evaluate(Z_MODAL_JS) or "").strip()
    return int(raw) if raw.isdigit() else None


def component_over_modal_checks(problems, page, start):
    """The shared FeedbackModal opened while ANOTHER modal at --z-modal is open: its dialog and backdrop must be above that modal, a click outside
    must dismiss the dialog (not reach the modal underneath), and closing must give the page lock back to the modal, not release it."""
    ui.goto(page, overview_url(start))
    token = z_modal_token(page)
    check(problems, token is not None, "component: the --z-modal design token on <html> is missing or not an integer, so the stacking order cannot be derived")
    for kind, dialog_id in (("confirm", "js-feedback-confirm"), ("show", "js-feedback-modal")):
        setup = page.evaluate(OVER_MODAL_SETUP_JS, kind)
        try:
            page.wait_for_selector(f"#{dialog_id}.is-open", timeout=SHORT_WAIT)
            r = page.evaluate(OVER_MODAL_READ_JS, dialog_id)
            where = f"component/{kind}-over-modal"
            # the page's own token, not a number copied into this file: the page modal sits AT --z-modal, the dialog 2 above it, its backdrop 1 above it
            check(problems, token is not None and setup["hostZ"] == token, f"{where}: the probe modal should sit at the --z-modal token ({token}), is {setup['hostZ']}")
            check(problems, token is not None and r["dialogZ"] == token + 2, f"{where}: the dialog's z-index is {r['dialogZ']}, expected --z-modal + 2 = {token if token is None else token + 2}")
            check(problems, token is not None and r["backdropZ"] == token + 1, f"{where}: the dialog backdrop's z-index is {r['backdropZ']}, expected --z-modal + 1 = {token if token is None else token + 1}")
            check(problems, r["outside"] == "dialog-backdrop", f"{where}: outside the dialog the topmost element is {r['outside']!r}, expected the dialog's backdrop")
            check(problems, r["overProbeButton"] in ("dialog", "dialog-backdrop"), f"{where}: the page modal's button is still reachable under the open dialog ({r['overProbeButton']!r})")
            check(problems, r["bodyOverflow"] == "hidden", f"{where}: body overflow while open is {r['bodyOverflow']!r}")
            page.mouse.click(8, 8)                                  # outside the dialog
            try:
                page.wait_for_function(f"() => !document.getElementById('{dialog_id}').classList.contains('is-open')", timeout=3000)
            except PlaywrightTimeout:
                problems.append(f"{where}: a click outside the dialog did not dismiss it")
            wait_hidden(page, dialog_id)
            after = page.evaluate(OVER_MODAL_READ_JS, dialog_id)
            check(problems, after["probeClicks"] == 0, f"{where}: the click outside the dialog reached the modal underneath ({after['probeClicks']} click(s))")
            check(problems, after["bodyOverflow"] == "hidden", f"{where}: closing the dialog released the page scroll lock held by the modal underneath (body overflow {after['bodyOverflow']!r})")
            if kind == "confirm":
                check(problems, after["result"] is False, f"{where}: a backdrop click must resolve the confirmation to false, got {after['result']!r}")
            STACK_LOG.append({"where": where, "zModalToken": token, **r, "after": after})
        finally:
            page.evaluate(OVER_MODAL_TEARDOWN_JS)
            if page.evaluate("(id) => { const d = document.getElementById(id); return !!d && d.classList.contains('is-open'); }", dialog_id):
                page.keyboard.press("Escape")
                wait_hidden(page, dialog_id)


# ----------------------------------------------------------------------------------------------------------------------
# the checks
# ----------------------------------------------------------------------------------------------------------------------
def check_note_visible(problems, where, c, text, chips_min=1, clamp=True, expect_attr=None):
    """The note is shown after the chip(s), as text, compact."""
    if not check(problems, c is not None, f"{where}: the cell is missing"):
        return
    n = c["note"]
    check(problems, c["chipCount"] >= chips_min, f"{where}: expected at least {chips_min} chip(s), found {c['chipCount']} {c['chipTexts']}")
    if not check(problems, n is not None, f"{where}: the legacy note is NOT rendered in a cell with {c['chipCount']} chip(s) (DEF-HC)"):
        return
    check(problems, n["text"] == text, f"{where}: note text {n['text']!r} != {text!r}")
    check(problems, n["visible"], f"{where}: the note element is not visible ({n})")
    check(problems, n["afterChips"] and not n["insideChip"], f"{where}: the note must follow the chips and not sit inside one ({n['afterChips']}, {n['insideChip']})")
    check(problems, n["title"] == text, f"{where}: the title should carry the whole note, got {n['title']!r}")
    if clamp:
        check(problems, n["clamp"].strip() == "2" and n["overflow"] == "hidden", f"{where}: not clamped to 2 lines (display={n['display']}, line-clamp={n['clamp']!r}, overflow={n['overflow']})")
        check(problems, n["lines"] is not None and n["lines"] <= 2.2, f"{where}: the note is {n['lines']} lines tall (> 2)")
    if expect_attr is not None:
        check(problems, c["attr"] == expect_attr, f"{where}: data-legacy-overview-note is {c['attr']!r}, expected {expect_attr!r}")


def check_editor_reachable(problems, where, state):
    """Every control of the open editor (title, X, textarea, Cancel, Save) is the topmost element at its centre: nothing paints over it."""
    if not state:
        return
    covered = [k for k, v in state["reach"].items() if v is not True]
    check(problems, not covered, f"{where}: parts of the open editor are covered by another layer (not topmost at their centre): {covered}")


def check_editor_prefill(problems, where, ids, state, text, row_name):
    check(problems, state is not None and state["open"], f"{where}: the editor is not open")
    if not state:
        return
    check_editor_reachable(problems, where, state)
    check(problems, state["text"] == text, f"{where}: the editor textarea holds {state['text']!r}, expected the stored note {text!r} (DEF-HC: it opened blank)")
    check(problems, state["deleteShown"] and not state["deleteHidden"], f"{where}: Delete must be shown when a note exists ({state['deleteHidden']=}, {state['deleteDisplay']=})")
    check(problems, "⋮" not in (state["userName"] or "") and (state["userName"] or "").strip() == row_name,
          f"{where}: the editor names the user {state['userName']!r}, expected the clean row name {row_name!r} (grip present in row: {state['gripInRow']})")


STACK_LOG = []     # every STACK_JS reading of the run (evidence)


def confirm_text_checks(problems, where, s, rtl=False):
    """The delete confirmation (read with STACK_JS) shows what Overview's deleteNote() passes to FeedbackModal.confirm, in the page's culture:
    title and OK label = the localized "Delete", Cancel label = the localized "Cancel", a non-empty message, a destructive OK button."""
    want = CONFIRM_STRINGS["he" if rtl else "en"]
    expect_lang = "he" if rtl else "en"
    check(problems, (s.get("lang") or "").lower().startswith(expect_lang),
          f"{where}: the page culture is {s.get('lang')!r}, expected {expect_lang!r} - the localized-string checks would compare the wrong language")
    check(problems, (s.get("title") or "").strip() == want["title"], f"{where}: the confirmation title is {s.get('title')!r}, expected the localized Delete {want['title']!r}")
    check(problems, (s.get("okLabel") or "").strip() == want["ok"], f"{where}: the confirmation OK label is {s.get('okLabel')!r}, expected the localized Delete {want['ok']!r}")
    check(problems, (s.get("cancelLabel") or "").strip() == want["cancel"], f"{where}: the confirmation Cancel label is {s.get('cancelLabel')!r}, expected the localized Cancel {want['cancel']!r}")
    check(problems, bool((s.get("message") or "").strip()), f"{where}: the confirmation shows no message ({s.get('message')!r})")
    check(problems, "btn-danger" in (s.get("okClass") or "").split(), f"{where}: the destructive confirmation should use btn-danger ({s.get('okClass')!r})")


def stacking_checks(problems, where, page, rtl=False):
    """Run with the delete confirmation open over the editor (R17); also checks the confirmation's strings (``rtl`` = the he-IL flow)."""
    s = page.evaluate(STACK_JS)
    STACK_LOG.append({"where": where, **s})
    if not check(problems, s.get("present") and s.get("open"), f"{where}: the delete confirmation did not open as the FeedbackModal ({s})"):
        return s
    check(problems, s["confirmZ"] is not None and s["editorZ"] is not None and s["confirmZ"] > s["editorZ"],
          f"{where}: the confirmation dialog (z {s['confirmZ']}) must be above the editor (z {s['editorZ']})")
    check(problems, s["backdropZ"] is not None and s["editorZ"] is not None and s["backdropZ"] > s["editorZ"],
          f"{where}: the confirmation backdrop (z {s['backdropZ']}) must be above the editor (z {s['editorZ']})")
    check(problems, s["outsideTopmost"] == "confirm-backdrop", f"{where}: the topmost element outside the dialog is {s['outsideTopmost']!r}, expected the confirmation backdrop")
    bad = {k: v for k, v in s["controls"].items() if v not in ("confirm-box", "confirm-backdrop")}
    check(problems, not bad, f"{where}: editor controls still reachable while the confirmation is open: {bad}")
    confirm_text_checks(problems, where, s, rtl=rtl)
    return s


def wait_confirm_open(page, what):
    try:
        page.wait_for_selector("#js-feedback-confirm.is-open", timeout=SHORT_WAIT)
    except PlaywrightTimeout:
        raise AssertionError(f"{what}: Delete did not open the FeedbackModal confirmation (#js-feedback-confirm); the page used a native confirm instead or nothing") from None


@contextlib.contextmanager
def save_note_requests(page):
    """Collect the URLs of the SaveNote POSTs the page sends while the block runs.  The listener is removed again afterwards, so a flow does
    not leave its ``request`` handler on the page."""
    posts = []

    def on_request(r):
        if r.method == "POST" and "handler=SaveNote" in r.url:
            posts.append(r.url)

    page.on("request", on_request)
    try:
        yield posts
    finally:
        page.remove_listener("request", on_request)


def r17_flow(problems, where, page, ids, day, text, dbrow_before, rtl=False):
    """Delete -> confirmation: strings + stacking; a backdrop click cancels it and keeps the editor + typed text; Escape closes only the
    confirmation; after the backdrop click, Escape and Cancel focus is back in the textarea; Cancel restores body overflow.  Leaves the DB untouched."""
    open_editor(page, ids, day)
    st = editor(page)
    check(problems, st and st["bodyOverflow"] == "hidden", f"{where}: body overflow with the editor open is {st and st['bodyOverflow']!r}, expected 'hidden'")
    page.fill("#noteText", text + " EDITED")
    with save_note_requests(page) as posts:
        _r17_steps(problems, where, page, text, st, rtl)
    check(problems, not posts, f"{where}: SaveNote was sent although nothing was confirmed: {posts}")
    check(problems, note_row(ids, day) == dbrow_before, f"{where}: the stored note changed: {note_row(ids, day)} != {dbrow_before}")


def _r17_steps(problems, where, page, text, st, rtl):
    # (a) backdrop click
    page.click("#deleteNoteBtn", timeout=SHORT_WAIT)
    wait_confirm_open(page, where)
    stacking_checks(problems, where + "/backdrop", page, rtl=rtl)
    page.mouse.click(8, 8)
    try:
        page.wait_for_function("() => !document.getElementById('js-feedback-confirm').classList.contains('is-open')", timeout=3000)
        wait_hidden(page, "js-feedback-confirm")
    except PlaywrightTimeout:
        problems.append(f"{where}/backdrop: a click outside the confirmation did not close it")
    st = editor(page)
    check(problems, st and st["open"], f"{where}/backdrop: a click outside the confirmation closed the EDITOR (it landed on the editor's own backdrop)")
    check(problems, st and st["text"] == text + " EDITED", f"{where}/backdrop: the typed text is {st and st['text']!r}, expected it to survive")
    check(problems, st and st["activeId"] == "noteText", f"{where}/backdrop: focus is on {st and st['activeId']!r} after the backdrop click dismissed the confirmation, expected 'noteText'")
    STACK_LOG.append({"where": where + "/backdrop", "focusAfterDismissal": st and st["activeId"]})

    # (b) Escape on the confirmation closes only the confirmation
    if st and st["open"]:
        page.click("#deleteNoteBtn")
        wait_confirm_open(page, where + "/escape")
        page.keyboard.press("Escape")
        try:
            page.wait_for_function("() => !document.getElementById('js-feedback-confirm').classList.contains('is-open')", timeout=3000)
            wait_hidden(page, "js-feedback-confirm")
        except PlaywrightTimeout:
            problems.append(f"{where}/escape: Escape did not close the confirmation")
        st = editor(page)
        check(problems, st and st["open"] and st["text"] == text + " EDITED", f"{where}/escape: Escape on the confirmation must leave the editor open with its text ({st})")
        check(problems, st and st["activeId"] == "noteText", f"{where}/escape: focus is on {st and st['activeId']!r} after Escape dismissed the confirmation, expected 'noteText'")
        STACK_LOG.append({"where": where + "/escape", "focusAfterDismissal": st and st["activeId"]})

    # (c) Cancel button: focus back in the textarea, overflow restored to what it was when the confirmation opened
    if st and st["open"]:
        overflow_before = st["bodyOverflow"]
        page.click("#deleteNoteBtn")
        wait_confirm_open(page, where + "/cancel")
        check(problems, page.evaluate("() => document.body.style.overflow") == "hidden", f"{where}/cancel: body overflow while the confirmation is open should be 'hidden'")
        page.click("#js-feedback-confirm [data-action=\"cancel\"]")
        page.wait_for_function("() => !document.getElementById('js-feedback-confirm').classList.contains('is-open')", timeout=3000)
        wait_hidden(page, "js-feedback-confirm")
        st = editor(page)
        check(problems, st and st["open"] and st["text"] == text + " EDITED", f"{where}/cancel: Cancel must keep the editor and its text ({st})")
        check(problems, st and st["activeId"] == "noteText", f"{where}/cancel: focus is on {st and st['activeId']!r}, expected 'noteText'")
        STACK_LOG.append({"where": where + "/cancel", "focusAfterDismissal": st and st["activeId"]})
        check(problems, st and st["bodyOverflow"] == overflow_before, f"{where}/cancel: body overflow is {st and st['bodyOverflow']!r}, expected the prior {overflow_before!r}")
        close_editor_cancel(page)
        check(problems, page.evaluate("() => document.body.style.overflow") == "", f"{where}/cancel: body overflow after the editor closed is not restored")


def stored_note_text(ids, day):
    """The text of the day's single stored C note, None when there is not exactly one row."""
    rows = note_row(ids, day)
    return rows[0]["Text"] if len(rows) == 1 else None


def same_bytes(stored, expected):
    """The stored text equals the expected text byte for byte (UTF-8)."""
    return isinstance(stored, str) and stored.encode("utf-8") == expected.encode("utf-8")


def edit_save_flow(problems, where, page, ids, start, day, original, suffix):
    """The happy path: open a cell that already has a legacy note, change the prefilled text, Save.  The row holds exactly the edited text
    (byte for byte) and the cell shows it.  Then the note is put back through the same editor (which also proves the saved edit is what
    the editor prefills), so the fixture is as it was and cleanup finds nothing."""
    edited = original + suffix
    edit_sent = False
    open_overview(page, start)
    ui.reveal_row(page, ids.row_user())
    try:
        open_editor(page, ids, day)
        st = editor(page)
        check(problems, st and st["text"] == original, f"{where}: before the edit the editor holds {st and st['text']!r}, expected the stored note {original!r}")
        page.fill("#noteText", edited)
        edit_sent = True
        status = save_editor(page)
        check(problems, status == 200, f"{where}: SaveNote answered HTTP {status}")
        stored = stored_note_text(ids, day)
        check(problems, same_bytes(stored, edited), f"{where}: the stored note is {stored!r}, expected exactly the edited text {edited!r}")
        ui.reveal_row(page, ids.row_user())
        check_note_visible(problems, where + "/cell", cell(page, ids, day), edited, expect_attr=edited)
    finally:
        if edit_sent:
            open_overview(page, start)
            ui.reveal_row(page, ids.row_user())
            open_editor(page, ids, day)
            now = editor(page)
            check(problems, now and now["text"] == edited, f"{where}/restore: the reopened editor holds {now and now['text']!r}, expected the saved edit {edited!r}")
            page.fill("#noteText", original)
            save_editor(page)
            stored = stored_note_text(ids, day)
            check(problems, same_bytes(stored, original), f"{where}/restore: the stored note is {stored!r}, expected the original {original!r} back")


def readonly_editor_flow(problems, where, page, ids, start, day_note, text, day_empty, rtl=False):
    """Editor facts on seeded cells: pre-filled with the stored note, Delete shown; empty cell: blank, Delete hidden."""
    open_overview(page, start)
    ui.reveal_row(page, ids.row_user())
    row_name = page.evaluate("(r) => document.querySelector('tr[data-row-id=\"' + r + '\"] .excel-calendar__row-label-name').textContent.trim()", ids.row_user())
    c = cell(page, ids, day_note)
    check_note_visible(problems, where + "/cell", c, text, expect_attr=text)
    if rtl and c:
        check(problems, c["dir"] == "rtl" and c["lang"].startswith("he"), f"{where}: the page is not RTL Hebrew (dir={c['dir']!r}, lang={c['lang']!r})")
        if c["note"]:
            check(problems, c["note"]["direction"] == "rtl", f"{where}: the note's computed direction is {c['note']['direction']!r}")
            check(problems, c["cellLeft"] - 1 <= c["note"]["left"] and c["note"]["right"] <= c["cellRight"] + 1, f"{where}: the note overflows its cell horizontally")
    open_editor(page, ids, day_note)
    check_editor_prefill(problems, where + "/editor", ids, editor(page), text, row_name)
    close_editor_cancel(page)
    open_editor(page, ids, day_empty, chips=False)
    e = editor(page)
    check(problems, e and e["text"] == "" and e["deleteHidden"] and not e["deleteShown"], f"{where}/empty: an empty cell must open a blank editor with Delete hidden ({e})")
    check_editor_reachable(problems, where + "/empty", e)
    cc = cell(page, ids, day_empty)
    check(problems, cc is not None and cc["attr"] is None and cc["note"] is None, f"{where}/empty: an empty cell has no note and no data-legacy-overview-note ({cc and cc['attr']!r})")
    close_editor_cancel(page)
    with Section(problems, where + "/edit-save"):      # before R17: a build without the FeedbackModal stops R17 at the confirmation, this case must still run
        edit_save_flow(problems, where + "/edit-save", page, ids, start, day_note, text, NOTE_EDIT_SUFFIX["he" if rtl else "en"])
    before = note_row(ids, day_note)
    r17_flow(problems, where + "/r17", page, ids, day_note, text, before, rtl=rtl)


# ----------------------------------------------------------------------------------------------------------------------
# visual evidence
# ----------------------------------------------------------------------------------------------------------------------
VISUAL_CASES = [
    # (key, page kind, day key, what it shows)
    ("overview_home_note", "overview", "home", "HOME chip + C note"),
    ("overview_many_note", "overview", "many", "many chips + C note"),
    ("overview_long_note", "overview", "long", "chip + 500-char C note"),
    ("overview_script_note", "overview", "script", "chip + <script> C note"),
    ("overview_empty", "overview", "empty", "empty cell"),
    ("team_home_note", "team", "home", "Team: HOME chip + C note"),
    ("team_empty", "team", "empty", "Team: empty cell"),
]


def capture_visuals(page, ids, start, days, sha, rtl_tag=""):
    """Computed styles, rectangles and element screenshots of the cells, screen and print media."""
    out = {}
    try:
        _capture_visuals(page, ids, start, days, sha, rtl_tag, out)
    finally:
        page.emulate_media(media="screen")      # always put screen media back: a failure above must not leave print media on for the later sections
    return out


def _capture_visuals(page, ids, start, days, sha, rtl_tag, out):
    for media in ("screen", "print"):
        page.emulate_media(media=media)
        for kind, url in (("overview", overview_url(start)), ("team", f"/Calendar/Team?Start={start}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}")):
            ui.goto(page, url)
            page.emulate_media(media=media)
            ui.reveal_row(page, ids.row_user())
            for key, k, daykey, what in VISUAL_CASES:
                if k != kind:
                    continue
                day = days[daykey]
                c = cell(page, ids, day)
                rec = {"what": what, "media": media, "cell": c}
                if c:
                    tr = page.evaluate("(r) => { const t = document.querySelector('tr[data-row-id=\"' + r + '\"]'); return t ? t.getBoundingClientRect().height : null; }", ids.row_user())
                    rec["rowHeight"] = tr
                    rec["screenshot"] = shot_cell(page, ids, day, f"p0_04_{sha}{rtl_tag}_{media}_{key}")
                out[f"{media}/{key}"] = rec
        if media == "print":
            ui.goto(page, overview_url(start))
            page.emulate_media(media="print")
            path = os.path.join(common.evid_dir(), f"p0_04_{sha}{rtl_tag}_print_overview.pdf")
            try:
                page.pdf(path=path, format="A4", landscape=True, print_background=True)
                out["print/pdf"] = os.path.basename(path)
            except PlaywrightError as ex:
                out["print/pdf"] = f"pdf failed: {(str(ex).splitlines() or [''])[0][:120]}"


def visual_diff(base, head):
    """Human-readable differences between two visual captures (evidence, not a failure)."""
    lines = []
    for key in sorted(set(base) & set(head)):
        b, h = base[key], head[key]
        if not isinstance(b, dict) or not isinstance(h, dict) or not b.get("cell") or not h.get("cell"):
            continue
        bc, hc = b["cell"], h["cell"]
        if bc["cellHeight"] != hc["cellHeight"]:
            lines.append(f"{key}: cell height {bc['cellHeight']:.1f} -> {hc['cellHeight']:.1f} px")
        if bool(bc["note"]) != bool(hc["note"]):
            lines.append(f"{key}: note element {'present' if bc['note'] else 'absent'} -> {'present' if hc['note'] else 'absent'}")
        elif bc["note"] and hc["note"]:
            for f in ("display", "clamp", "fontSize", "lineHeight", "color", "title", "height"):
                if bc["note"][f] != hc["note"][f]:
                    lines.append(f"{key}: note {f} {bc['note'][f]!r} -> {hc['note'][f]!r}")
        if bc["attr"] != hc["attr"]:
            lines.append(f"{key}: data-legacy-overview-note {bc['attr']!r} -> {hc['attr']!r}")
    return lines


# ----------------------------------------------------------------------------------------------------------------------
# warm cache
# ----------------------------------------------------------------------------------------------------------------------
def warm_cache_checks(problems, ctx, page, ids, start, day_note, evidence):
    """In-run: a second, normal navigation (no hard refresh) of the Overview document."""
    ui.goto(page, overview_url(start))
    inline = page.evaluate(INLINE_STYLES_JS)
    check(problems, bool(inline) and inline[0]["hasClamp"] and inline[0]["hasHiddenRule"],
          f"warm-cache: the clamp and the '#noteModal [hidden]' rule must be inline <style> of the Overview document: {inline}")
    ui.goto(page, overview_url(start))     # second navigation: static assets come from the HTTP cache
    res = page.evaluate(RESOURCES_JS)
    cached = [r for r in res if r["transferSize"] == 0 and r["decodedBodySize"] > 0]
    evidence["warmCache"] = {"inlineStyles": inline, "resources": len(res), "fromCache": len(cached), "cachedNames": [r["name"] for r in cached][:12]}
    ui.reveal_row(page, ids.row_user())
    c = cell(page, ids, day_note)
    check_note_visible(problems, "warm-cache", c, NOTE_C)
    open_editor(page, ids, day_note)
    e = editor(page)
    check(problems, e and e["deleteShown"], "warm-cache: Delete must be shown on the warm navigation")
    close_editor_cancel(page)


def write_warm_marker(profile, build_sha):
    """``prime``: record, inside the browser profile folder, which build filled its HTTP cache. HX-04: a profile holds cookies and a cache keyed by
    ORIGIN (host and port), so it belongs to one lane; lane 1 writes the bare build sha (as ever), any other lane adds a ``lane=N`` line."""
    path = os.path.join(profile, WARM_MARKER_FILE)
    with open(path, "w", encoding="utf-8") as f:
        f.write(build_sha if common.LANE == 1 else f"{build_sha}\nlane={common.LANE}")
    return path


def read_warm_marker(profile, build_sha):
    """``check``: -> (primed_build or None, problem or None).  The cross-build claim needs a profile primed by ANOTHER build, so a missing
    marker (the profile was not primed by ``--arg warm=prime``), an empty one, or one naming the build under test is a problem. HX-04: a
    profile primed on the OTHER lane is a problem too (its cache is for another port, its cookies for the same host)."""
    path = os.path.join(profile, WARM_MARKER_FILE)
    if not build_sha:
        return None, "warm-check: the build under test is unknown (no buildSha in the instance configuration), so the cross-build claim cannot be proven"
    if not os.path.isfile(path):
        return None, f"warm-check: {WARM_MARKER_FILE} is missing in the profile folder - the profile was not primed by '--arg warm=prime' on another build"
    with open(path, encoding="utf-8") as f:
        text = f.read()
    lines = text.strip().splitlines()
    primed = lines[0].strip() if lines else ""
    primed_lane = 1                                  # no ``lane=`` line = a lane-1 profile (the marker as it was before HX-04)
    for extra in lines[1:]:
        if extra.strip().startswith("lane="):
            try:
                primed_lane = int(extra.strip()[len("lane="):])
            except ValueError:
                return primed or None, f"warm-check: {WARM_MARKER_FILE} in the profile folder has an unreadable lane line {extra.strip()!r}"
    if not primed:
        return None, f"warm-check: {WARM_MARKER_FILE} in the profile folder is empty"
    if primed_lane != common.LANE:
        return primed, (f"warm-check: the profile was primed on lane {primed_lane}, this run is lane {common.LANE}: its HTTP cache belongs to another "
                        "origin (port) and its cookies to the same host - prime a profile on this lane's base build")
    if primed == build_sha:
        return primed, (f"warm-check: the profile was primed by the SAME build ({build_sha[:7]}) - a warm cache filled by the build under test "
                        "says nothing about a cache filled by another build; prime it on the base build")
    return primed, None


def warm_profile_run(problems, ctx, ids, start, day_note, evidence):
    """Cross-build proof: ``--arg warm=prime|check --arg warm_profile=<dir>`` with ONE persistent browser profile.  ``prime`` (base build)
    loads login + Overview twice to fill the profile's HTTP cache and writes its build into a marker file in the profile folder; ``check``
    (P0-04 build) fails when that marker is missing or names this same build, then loads Overview with that warm cache and NO hard
    refresh and must show the new behaviour."""
    mode, profile = ctx.args.get("warm"), ctx.args.get("warm_profile")
    if not mode:
        return
    if mode not in ("prime", "check") or not profile:
        problems.append("warm: --arg warm must be prime|check and --arg warm_profile=<dir> is required")
        return
    profile = common.resolve_out_path(profile)
    build_sha = ctx.cfg.build_sha
    primed_build = None
    if mode == "check":
        primed_build, marker_problem = read_warm_marker(profile, build_sha)
        if marker_problem:
            problems.append(marker_problem)
    context = ctx.track(ctx.playwright.chromium.launch_persistent_context(
        profile, headless=True, viewport={"width": 1600, "height": 1000}))
    context.set_default_timeout(15000)
    page = context.pages[0] if context.pages else context.new_page()
    # a persistent profile may still hold a session cookie of an earlier build/DB: always log in again
    context.clear_cookies()
    # The FIRST document this run loads is the login page: whatever the profile's HTTP cache holds from the primed run is used (or
    # revalidated with a conditional request) here, before anything of this run could have filled the cache.  That is the "cache is warm"
    # precondition: a stylesheet whose transfer is a small fraction of its decoded size was not downloaded again (the login page loads
    # tokens.css + auth.css: cold ~3.5 KB each, warm ~300 B).  The dev server answers conditional requests with 304, so a warm file
    # shows transferSize ~300, not 0.
    page = context.pages[0] if context.pages else context.new_page()
    ui.goto(page, "/Auth/Login")
    res0 = page.evaluate(RESOURCES_JS)
    page = ui.login(context, PERSONA)
    ui.goto(page, overview_url(start))
    res1 = page.evaluate(RESOURCES_JS)
    ui.goto(page, overview_url(start))
    res2 = page.evaluate(RESOURCES_JS)
    info = {"mode": mode, "profile": profile, "build": build_sha, "primedBuild": primed_build,
            "loginPageLoad": res0, "firstLoad": res1, "secondLoad": res2}
    reused = [r["name"] for r in res0 if "/css/" in r["name"] and r["decodedBodySize"] >= 5000 and r["transferSize"] * 5 < r["decodedBodySize"]]
    info["loginPageReusedFromProfileCache"] = reused
    if mode == "prime":
        if build_sha:
            info["marker"] = write_warm_marker(profile, build_sha)
        else:
            problems.append("warm-prime: the build under test is unknown (no buildSha in the instance configuration), so no marker can be written")
    if mode == "check":
        check(problems, bool(reused),
              "warm-check: the profile's cache does not look warm (no stylesheet was reused on the login page, the first load of this run) - was it primed on the base build with the same profile?")
        inline = page.evaluate(INLINE_STYLES_JS)
        info["inlineStyles"] = inline
        check(problems, bool(inline) and inline[0]["hasClamp"] and inline[0]["hasHiddenRule"], f"warm-check: new page styles missing from the document: {inline}")
        ui.reveal_row(page, ids.row_user())
        c = cell(page, ids, day_note)
        check_note_visible(problems, "warm-check", c, NOTE_C)
        open_editor(page, ids, day_note)
        e = editor(page)
        check(problems, e and e["deleteShown"], "warm-check: Delete must be shown")
        page.fill("#noteText", "warm cache stacking probe")
        page.click("#deleteNoteBtn")
        wait_confirm_open(page, "warm-check")
        stacking_checks(problems, "warm-check/r17", page)
        info["feedbackModalRequest"] = [r for r in res2 if "feedback-modal" in r["name"]]
        page.click("#js-feedback-confirm [data-action=\"cancel\"]")
        close_editor_cancel(page)
    evidence["warmProfile"] = info


# ----------------------------------------------------------------------------------------------------------------------
# run
# ----------------------------------------------------------------------------------------------------------------------
def run(ctx):
    """FX-6: the legacy steps below need ``FF_CALENDAR_ANNOTATIONS`` OFF (the release seed ships it ON): ``legacy_switch`` flips it for the run and puts it back."""
    with legacy_switch.switch_off(ctx):
        return _run(ctx)


def _run(ctx):
    ids = scn.Ids()
    window = db.clean_window(weeks=2)
    start = window.d(0)
    label = db.qa_label("p004")
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    problems, notes, console, page_errors, dialogs = [], [], [], [], []
    STACK_LOG.clear()
    evidence = {"build": ctx.cfg.build_sha, "window": window.record(), "label": label}
    days = {"home": window.d(2), "many": window.d(3), "long": window.d(4), "script": window.d(5), "empty": window.d(1),
            "rtl_note": window.d(8), "rtl_empty": window.d(9)}
    evidence["days"] = days
    row_name = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (ids.subject,))

    context, page = ctx.login(PERSONA)
    page.on("console", lambda m: console.append(m.text) if m.type == "error" else None)
    page.on("pageerror", lambda e: page_errors.append(str(e)))
    page.on("dialog", lambda d: (dialogs.append(("native-" + d.type, d.message)), d.dismiss()))
    context.expose_function("smRecordDialog", lambda kind, msg: dialogs.append((kind, msg)))
    context.add_init_script(DIALOG_SHIM_JS)

    created = {"time_off": [], "assign": [], "chore": [], "onduty": [], "text": []}
    try:
        # ---------------------------------------------------------------------------------------- fixtures
        ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
        page.evaluate("() => window.confirm('p004 shim probe')")
        if not any(k == "confirm" and m == "p004 shim probe" for k, m in dialogs):
            problems.append("harness: the window.confirm instrumentation did not record its probe call - the 'no native confirm' check would prove nothing")
        dialogs[:] = [d for d in dialogs if d[1] != "p004 shim probe"]

        with Section(problems, "fixture/home-chip"):
            status = seed_home_chip(page, ids, start, days["home"], f"QA-p004-{common.run_id()}")
            check(problems, status == 200, f"fixture/home-chip: QuickAddTimeOff answered HTTP {status}")
        created["time_off"] = [r["Id"] for r in db.q("SELECT Id FROM TimeOffRequests WHERE UserId = ? AND StartDate = ? ORDER BY Id", (ids.subject, days["home"]))]
        evidence["homeChipRequests"] = created["time_off"]

        ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
        made = {}
        # many chips (three shifts, a chore, an on-duty) + a text entry; a shift behind the long note and behind the <script> note; one for the RTL cell
        plan = [("many_morning", "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ids.st_morning, "date": days["many"], "userId": ids.subject}),
                ("many_chore1", "/Api/Calendar/QuickAddChore", {"date": days["many"], "assigneeId": ids.subject, "title": "QA-P004-CHORE-1", "notes": None, "moleculeId": ids.mol}),
                ("many_chore2", "/Api/Calendar/QuickAddChore", {"date": days["many"], "assigneeId": ids.subject, "title": "QA-P004-CHORE-2", "notes": None, "moleculeId": ids.mol}),
                ("many_chore3", "/Api/Calendar/QuickAddChore", {"date": days["many"], "assigneeId": ids.subject, "title": "QA-P004-CHORE-3", "notes": None, "moleculeId": ids.mol}),
                ("many_onduty", "/Api/Calendar/QuickAddOnDuty", {"date": days["many"], "assigneeId": ids.subject, "onDutyType": 0}),
                ("long_shift", "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ids.st_afternoon, "date": days["long"], "userId": ids.subject}),
                ("script_shift", "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ids.st_afternoon, "date": days["script"], "userId": ids.subject}),
                ("rtl_shift", "/Calendar/Table?handler=AssignEmployee", {"shiftTypeId": ids.st_morning, "date": days["rtl_note"], "userId": ids.subject})]
        for key, url, body in plan:
            made[key] = scn.post_override(page, url, body)
        made["many_text"] = scn.brief(ui.api_post(page, "/Api/Calendar/QuickAddTextEntry", {"userId": ids.subject, "date": days["many"], "text": "QA-P004-B"}))
        for key, text, day in (("note_many", NOTE_MANY, days["many"]), ("note_long", NOTE_LONG, days["long"]),
                               ("note_script", NOTE_SCRIPT, days["script"]), ("note_rtl", NOTE_RTL, days["rtl_note"])):
            ok, st = seed_note(page, ids, day, text)
            made[key] = {"status": st, "ok": ok}
        bad = {k: v.get("status") for k, v in made.items() if v.get("status") != 200}
        check(problems, not bad, f"fixtures: these calls did not answer 200: {bad}")
        refused = {k: (v.get("json") or {}).get("error") for k, v in made.items() if isinstance(v.get("json"), dict) and v["json"].get("success") is False}
        check(problems, not refused, f"fixtures: the app refused these calls (HTTP 200, success=false): {refused}")
        evidence["fixtures"] = {k: v.get("status") for k, v in made.items()}

        # ---------------------------------------------------------------------------------------- 2/1. create C behind the HOME chip
        with Section(problems, "create/home"):
            open_overview(page, start)
            ui.reveal_row(page, ids.row_user())
            c0 = cell(page, ids, days["home"])
            check(problems, c0 and c0["homeChips"] >= 1 and c0["dayAt"], f"create/home: the seeded cell must hold a HOME chip and the day-at badge ({c0})")
            check(problems, c0 and c0["note"] is None and c0["attr"] is None, "create/home: the cell must start without a note")
            open_editor(page, ids, days["home"])
            e = editor(page)
            check(problems, e and e["text"] == "" and e["deleteHidden"] and not e["deleteShown"], f"create/home: a cell without a note opens a blank editor with Delete hidden ({e})")
            check_editor_reachable(problems, "create/home", e)
            check(problems, e and "⋮" not in (e["userName"] or "") and (e["userName"] or "").strip() == e["rowName"],
                  f"create/home: the editor names the user {e and e['userName']!r}, expected the clean row name {e and e['rowName']!r} (a reorder grip {e and e['gripInRow']} is in the row label)")
            page.fill("#noteText", NOTE_C)
            status = save_editor(page)
            check(problems, status == 200, f"create/home: SaveNote answered HTTP {status}")
        rows = note_row(ids, days["home"])
        check(problems, len(rows) == 1 and rows[0]["Text"] == NOTE_C, f"create/home: stored rows {rows}")

        # ---------------------------------------------------------------------------------------- visual evidence (all notes exist now)
        with Section(problems, "visuals"):
            visuals = capture_visuals(page, ids, start, days, sha)
            evidence["visual"] = visuals
            ctx.save("visual", {"build": ctx.cfg.build_sha, "days": days, "cases": visuals})

        # ---------------------------------------------------------------------------------------- 1. visible behind chips
        with Section(problems, "visible"):
            open_overview(page, start)
            ui.reveal_row(page, ids.row_user())
            ch = cell(page, ids, days["home"])
            check_note_visible(problems, "visible/home", ch, NOTE_C, expect_attr=NOTE_C)
            check(problems, ch and ch["homeChips"] >= 1, "visible/home: the HOME chip must still be there")
            cm = cell(page, ids, days["many"])
            check(problems, cm and cm["chipCount"] >= 4, f"visible/many: expected >= 4 chips, found {cm and cm['chipCount']} {cm and cm['chipTexts']}")
            check_note_visible(problems, "visible/many", cm, NOTE_MANY, chips_min=4, expect_attr=NOTE_MANY)
            ui.shot(page, f"p0_04_{sha}_overview_visible")
            evidence["visibleCells"] = {"home": ch, "many": cm}

        # ---------------------------------------------------------------------------------------- 6. sad paths: long, <script>
        with Section(problems, "long"):
            cl = cell(page, ids, days["long"])
            check(problems, 300 < len(NOTE_LONG) <= 500, f"long: fixture text must be a long note within the 500-character limit, is {len(NOTE_LONG)}")
            check_note_visible(problems, "long", cl, NOTE_LONG, expect_attr=NOTE_LONG)
            if cl and cl["note"]:
                check(problems, cl["note"]["scrollHeight"] > cl["note"]["clientHeight"], f"long: a {len(NOTE_LONG)}-character note must be clipped by the clamp (scrollHeight {cl['note']['scrollHeight']} vs {cl['note']['clientHeight']})")
            open_editor(page, ids, days["long"])
            e = editor(page)
            check(problems, e and e["text"] == NOTE_LONG, f"long: the editor must hold the whole note, got {len(e['text']) if e else None} characters")
            close_editor_cancel(page)
            evidence["longCell"] = cl
        with Section(problems, "script"):
            cs_ = cell(page, ids, days["script"])
            check_note_visible(problems, "script", cs_, NOTE_SCRIPT, expect_attr=NOTE_SCRIPT)
            check(problems, cs_ and cs_["scripts"] == 0 and cs_["injected"] == 0 and cs_["xss"] is None,
                  f"script: the note must stay text (script elements {cs_ and cs_['scripts']}, injected elements {cs_ and cs_['injected']}, executed {cs_ and cs_['xss']})")
            open_editor(page, ids, days["script"])
            e = editor(page)
            check(problems, e and e["text"] == NOTE_SCRIPT, f"script: the editor must show the exact text, got {e and e['text']!r}")
            close_editor_cancel(page)
            check(problems, page.evaluate("() => window.__p004xss === undefined"), "script: the note's script executed")

        # ---------------------------------------------------------------------------------------- 2/3. reopen, DB unchanged, Delete shown / hidden
        with Section(problems, "reopen"):
            open_overview(page, start)
            ui.reveal_row(page, ids.row_user())
            before = note_row(ids, days["home"])
            with save_note_requests(page) as posts:
                open_editor(page, ids, days["home"])
                check_editor_prefill(problems, "reopen", ids, editor(page), NOTE_C, row_name)
                shot_settled(page, f"p0_04_{sha}_editor_reopened")
                page.fill("#noteText", NOTE_C + " -- typed, then cancelled")
                close_editor_cancel(page)                                   # Cancel button
                open_editor(page, ids, days["home"])
                again = editor(page)["text"]
                check(problems, again == NOTE_C, f"reopen: after a cancelled edit the editor must show the stored note again, got {again!r}")
                page.fill("#noteText", "typed, then Escape")
                page.keyboard.press("Escape")                               # Escape
                page.wait_for_function("() => !document.getElementById('noteModal').classList.contains('is-open')", timeout=SHORT_WAIT)
                wait_hidden(page, "noteModal")
                open_editor(page, ids, days["home"])
                # The X: a REAL click when nothing covers it.  When something does, that is recorded as a problem and the X's own handler is dispatched
                # so the rest of the section still runs (a RED run on a build whose editor sits under the sticky toolbar lists everything).
                evidence["editorCloseButton"] = page.evaluate("""() => { const x = document.querySelector('#noteModal .modal__close'); const r = x.getBoundingClientRect();
                    const e = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2); const c = document.querySelector('#noteModal .modal__content').getBoundingClientRect();
                    const tb = document.querySelector('.overview-calendar__toolbar').getBoundingClientRect();
                    return { reachable: !!e && (e === x || x.contains(e)), topmost: e ? (e.tagName + '#' + e.id + '.' + (e.className || '').toString().slice(0, 40)) : null,
                             closeRect: [r.left, r.top, r.width, r.height].map(Math.round), editorRect: [c.left, c.top, c.width, c.height].map(Math.round),
                             toolbarRect: [tb.left, tb.top, tb.width, tb.height].map(Math.round), scrollY: window.scrollY }; }""")
                if evidence["editorCloseButton"]["reachable"]:
                    page.click("#noteModal .modal__close", timeout=SHORT_WAIT)    # the X
                else:
                    problems.append(f"reopen: the editor's X is covered by {evidence['editorCloseButton']['topmost']} (close {evidence['editorCloseButton']['closeRect']}, toolbar {evidence['editorCloseButton']['toolbarRect']})")
                    page.dispatch_event("#noteModal .modal__close", "click")
                page.wait_for_function("() => !document.getElementById('noteModal').classList.contains('is-open')", timeout=SHORT_WAIT)
                wait_hidden(page, "noteModal")
            check(problems, not posts, f"reopen: cancelling sent SaveNote requests: {posts}")
            check(problems, note_row(ids, days["home"]) == before, f"reopen: the stored note changed after reopen + cancel: {note_row(ids, days['home'])} != {before}")
            check(problems, page.evaluate("() => document.body.style.overflow") == "", "reopen: body overflow not restored after the editor closed")

        # ---------------------------------------------------------------------------------------- 5. R17 stacking + the FeedbackModal delete
        with Section(problems, "r17"):
            open_overview(page, start)
            before = note_row(ids, days["home"])
            r17_flow(problems, "r17", page, ids, days["home"], NOTE_C, before)

        with Section(problems, "delete"):
            open_overview(page, start)
            ui.reveal_row(page, ids.row_user())
            native_before = len(dialogs)
            open_editor(page, ids, days["home"])
            page.click("#deleteNoteBtn", timeout=SHORT_WAIT)
            wait_confirm_open(page, "delete")
            s = page.evaluate(STACK_JS)
            confirm_text_checks(problems, "delete", s, rtl=False)
            evidence["deleteConfirm"] = {k: s.get(k) for k in ("lang", "title", "message", "okLabel", "cancelLabel", "okClass")}
            shot_settled(page, f"p0_04_{sha}_confirm_over_editor")
            origin = ui.doc_origin(page)
            with page.expect_response(lambda r: "handler=SaveNote" in r.url, timeout=15000) as ri:
                page.click("#js-feedback-confirm [data-action=\"ok\"]")
            check(problems, ri.value.status == 200, f"delete: SaveNote answered HTTP {ri.value.status}")
            ui.wait_new_document(page, origin)
            check(problems, note_row(ids, days["home"]) == [], f"delete: the note row is still stored: {note_row(ids, days['home'])}")
            ui.reveal_row(page, ids.row_user())
            cd = cell(page, ids, days["home"])
            check(problems, cd and cd["note"] is None and cd["attr"] is None, f"delete: the cell still shows a note ({cd and cd['note']})")
            check(problems, cd and cd["homeChips"] >= 1, "delete: the HOME chip must be unaffected by deleting the note")
            new_dialogs = dialogs[native_before:]
            check(problems, not any(k in ("confirm", "native-confirm") for k, _ in new_dialogs), f"delete: a native confirm was used: {new_dialogs}")

        # ---------------------------------------------------------------------------------------- Team
        with Section(problems, "team/seed"):
            ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
            ok, st = seed_note(page, ids, days["home"], NOTE_C)
            check(problems, ok, f"team/seed: SaveNote answered HTTP {st}")
        with Section(problems, "team"):
            ui.goto(page, f"/Calendar/Team?Start={start}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}")
            ui.reveal_row(page, ids.row_user())
            ct = cell(page, ids, days["home"])
            check_note_visible(problems, "team/home", ct, NOTE_C)
            check(problems, ct and ct["attr"] is None, f"team/home: Team must not carry data-legacy-overview-note ({ct and ct['attr']!r})")
            ce = cell(page, ids, days["empty"])
            check(problems, ce and ce["note"] is None and ce["attr"] is None, "team/empty: an empty Team cell has no note")
            ui.shot(page, f"p0_04_{sha}_team")
            evidence["teamCell"] = ct

        # ---------------------------------------------------------------------------------------- 7. RTL
        with Section(problems, "rtl"):
            rctx = ctx.new_context()
            rctx.expose_function("smRecordDialog", lambda kind, msg: dialogs.append((kind, msg)))
            rctx.add_init_script(DIALOG_SHIM_JS)
            rpage = ui.login(rctx, PERSONA)
            # the login rewrites the culture cookie from the user's preference: set he-IL AFTER it (the README's cookie recipe)
            rctx.add_cookies([{"name": ".AspNetCore.Culture", "value": "c=he-IL|uic=he-IL", "url": ui.base()}])
            rpage.on("pageerror", lambda e: page_errors.append(str(e)))
            readonly_editor_flow(problems, "rtl", rpage, ids, window.d(7), days["rtl_note"], NOTE_RTL, days["rtl_empty"], rtl=True)
            ui.shot(rpage, f"p0_04_{sha}_overview_rtl")
            ui.goto(rpage, f"/Calendar/Team?Start={window.d(7)}&SelectedCompanyId={ids.desk}&SelectedJobTypeId={ids.jt}")
            ui.reveal_row(rpage, ids.row_user())
            ctr = cell(rpage, ids, days["rtl_note"])
            check_note_visible(problems, "rtl/team", ctr, NOTE_RTL)
            visuals_rtl = capture_visuals(rpage, ids, start, days, sha, rtl_tag="_rtl")
            ctx.save("visual_rtl", {"build": ctx.cfg.build_sha, "days": days, "cases": visuals_rtl})
            ctx.close_context(rctx, "rtl")

        # ---------------------------------------------------------------------------------------- LTR read flow on a second seeded cell
        with Section(problems, "ltr-readflow"):
            readonly_editor_flow(problems, "ltr", page, ids, start, days["script"], NOTE_SCRIPT, days["empty"])

        # ---------------------------------------------------------------------------------------- 8. warm cache
        with Section(problems, "warm-cache"):
            ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
            seed_note(page, ids, days["home"], NOTE_C)
            warm_cache_checks(problems, ctx, page, ids, start, days["home"], evidence)
        with Section(problems, "warm-profile"):
            warm_profile_run(problems, ctx, ids, start, days["home"], evidence)

        # ---------------------------------------------------------------------------------------- 5b. the component over another modal
        with Section(problems, "component"):
            component_over_modal_checks(problems, page, start)

        # ---------------------------------------------------------------------------------------- 9. served literal
        with Section(problems, "served"):
            text = ui.served_text("/js/feedback-modal.js")
            evidence["servedFeedbackModal"] = {"bytes": len(text), "hasDialogZ": SERVED_LITERAL in text, "hasBackdropZ": SERVED_LITERAL_BACKDROP in text}
            check(problems, SERVED_LITERAL in text and SERVED_LITERAL_BACKDROP in text,
                  f"served: /js/feedback-modal.js does not contain the stacking literals {SERVED_LITERAL!r} / {SERVED_LITERAL_BACKDROP!r} (stale publish?)")

        # ---------------------------------------------------------------------------------------- no native dialogs anywhere
        native = [d for d in dialogs if d[0] in ("confirm", "alert", "prompt") or d[0].startswith("native-")]
        evidence["nativeDialogs"] = native
        check(problems, not native, f"window.confirm / alert / prompt were called {len(native)} time(s) during the run: {native[:5]}")
    finally:
        # ---------------------------------------------------------------------------------------- cleanup (through the app, then labelled DB deletes)
        leftovers = {}
        try:
            ui.goto_actor_page(page, f"?Start={start}&Mode=shift&Tab=0")
            for d in days.values():
                ui.api_post(page, "/Calendar/Overview?handler=SaveNote", {"userId": ids.subject, "date": d, "note": ""})
            for r in db.q("SELECT sa.Id FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE sa.UserId = ? AND substr(si.WorkDate, 1, 10) >= ? AND substr(si.WorkDate, 1, 10) <= ? AND sa.SourceTimeOffRequestId IS NULL",
                          (ids.subject, window.d(0), window.d(13))):
                ui.api_post(page, "/Calendar/Table?handler=ClearAssignment", {"assignmentId": r["Id"]})
            for r in db.q("SELECT Id FROM Chores WHERE UserId = ? AND Date >= ? AND Date <= ? AND CanceledAt IS NULL AND Title LIKE 'QA-P004-%'", (ids.subject, window.d(0), window.d(13))):
                ui.api_post(page, "/Api/Calendar/DeleteChore", {"id": r["Id"]})
            for r in db.q("SELECT Id FROM OnDuties WHERE UserId = ? AND Date >= ? AND Date <= ? AND CanceledAt IS NULL", (ids.subject, window.d(0), window.d(13))):
                ui.api_post(page, "/Api/Calendar/DeleteOnDuty", {"id": r["Id"]})
            for r in db.q("SELECT Id FROM CalendarTextEntries WHERE Text LIKE 'QA-P004-%' AND EntryType = 0"):
                ui.api_post(page, "/Api/Calendar/DeleteTextEntry", {"id": r["Id"]})
        except Exception as ex:  # noqa: BLE001 - recorded; the labelled deletes below still run
            notes.append(f"cleanup through the app failed: {type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}")
        try:
            for rid in created["time_off"]:
                db.fixture_write("DELETE FROM ShiftAssignments WHERE SourceTimeOffRequestId = ?", (rid,), label=label)
                db.fixture_write("DELETE FROM TimeOffRequests WHERE Id = ?", (rid,), label=label)
        except sqlite3.Error as ex:
            notes.append(f"labelled delete of the day-at failed: {ex}")
        leftovers = {
            "notes": db.count("CalendarTextEntries", "EntryType = 1 AND UserId = ? AND Date >= ? AND Date <= ?", (ids.subject, window.d(0), window.d(13))),
            "textEntries": db.count("CalendarTextEntries", "Text LIKE 'QA-P004-%'"),
            "timeOff": sum(db.count("TimeOffRequests", "Id = ?", (rid,)) for rid in created["time_off"]),
            "assignments": db.scalar("SELECT COUNT(*) FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId WHERE sa.UserId = ? AND substr(si.WorkDate, 1, 10) >= ? AND substr(si.WorkDate, 1, 10) <= ?",
                                     (ids.subject, window.d(0), window.d(13))),
            "chores": db.count("Chores", "Title LIKE 'QA-P004-%' AND CanceledAt IS NULL"),
            "onDuties": db.count("OnDuties", "UserId = ? AND Date >= ? AND Date <= ? AND CanceledAt IS NULL", (ids.subject, window.d(0), window.d(13))),
        }
    evidence["cleanup"] = leftovers
    evidence["stackReadings"] = list(STACK_LOG)
    evidence["consoleErrors"] = console[:20]          # recorded only: the app logs console errors on healthy pages too
    evidence["pageErrors"] = page_errors[:20]
    evidence["notes"] = notes
    if any(v for v in leftovers.values()):
        problems.append(f"cleanup left fixtures behind: {leftovers}")
    if page_errors:
        problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")

    cmp_path = ctx.args.get("compare")
    if cmp_path and evidence.get("visual"):
        with open(cmp_path, encoding="utf-8") as f:
            other = json.load(f)
        evidence["visualDiffVsOther"] = visual_diff(other.get("cases", {}), evidence["visual"])
    evidence["problems"] = problems
    ctx.save("evidence", evidence)
    ctx.notes.extend(notes)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "problems": 0, "cleanup": leftovers, "visualDiff": evidence.get("visualDiffVsOther")}
