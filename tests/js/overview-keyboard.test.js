'use strict';
/**
 * OV-02 (switch on): keyboard-only work on the Overview calendar.
 *
 * Before: the Overview page did not load calendar-keyboard-nav.js (arrow keys did nothing on a focused cell), and Enter on a cell in
 * Regular mode meant "the + sheet" (the router's answer for every calendar), which an Overview without time-off rights does not even
 * have since OV-01.
 * Now (switch on): the page loads the keyboard script; the router answers 'freeText' for Enter on an Overview cell in Regular mode
 * WHERE THE EDITOR WOULD OPEN (a writable person row, a day inside the write window) - the keyboard twin of the double-click -
 * and keeps today's answer everywhere else; Quick Entry mode: Enter opens the Quick Entry input; Free Text mode: the editor.
 * The other calendars are untouched (Shifts / Chores / On-Call / Team: Regular Enter = the + sheet).
 *
 * The REAL calendar-modes.js (the router), calendar-freetext-editor.js (it consumes the route at the window capture phase) and
 * calendar-keyboard-nav.js run together in the fake page (tests/js/helpers/page_dom.js). The annotation runtime, the guard and
 * Quick Entry are recorders: only WHAT is opened matters here.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { createPage, loadScripts, domContentLoaded, node, PageElement } = require('./helpers/page_dom.js');

// The editor's click handler asks `closest('#enterDraftBtn, ...')`; the fake selector engine has no `#id` (test-local).
if (!PageElement.prototype.matchesWithIds) {
    const matches = PageElement.prototype.matches;
    PageElement.prototype.matchesWithIds = true;
    PageElement.prototype.matches = function (selector) {
        return matches.call(this, String(selector).replace(/#([\w-]+)/g, '[id="$1"]'));
    };
}

const SCRIPTS = ['calendar-modes.js', 'calendar-freetext-editor.js', 'calendar-keyboard-nav.js'];
const ME = 51;
const COLLEAGUE = 52;
const DATES = ['2026-12-20', '2026-12-21', '2026-12-22'];

/**
 *   calendar   the page configuration's calendar key: 'overview:1' | 'shifts:1:1' | 'chores:1' | 'team:1' | '' (a desk with no scope)
 *   mode       the stored mode
 *   modesOn    the server rendered <html data-calendar-modes="on"> (the annotation switch)
 *   plus       the cells carry the + button (a viewer who may enter time off)
 *   inWindow   the cells' dates are inside the write window
 *   rtl        <html dir="rtl">
 *   guard      false = no edit guard (the editor does not load without one)
 */
function makePage(options) {
    const o = Object.assign({ calendar: 'overview:1', mode: 'regular', modesOn: true, plus: true, inWindow: true, rtl: false, guard: true }, options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/Overview' });
    const doc = page.doc;
    const log = [];
    page.win.matchMedia = (query) => ({ matches: /any-pointer:\s*fine/.test(query) });
    page.win.PointerEvent = function PointerEvent() { };
    page.win.getSelection = () => null;
    page.win.getComputedStyle = () => ({ direction: o.rtl ? 'rtl' : 'ltr', getPropertyValue: () => '44' });
    const store = new Map();
    page.win.sessionStorage = {
        getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => { store.set(k, String(v)); }, removeItem: (k) => { store.delete(k); }
    };
    if (o.rtl) doc.documentElement.setAttribute('dir', 'rtl');
    if (o.modesOn) {
        doc.documentElement.setAttribute('data-calendar-modes', 'on');
        const option = (mode) => node(doc, 'button', { type: 'button', role: 'radio', 'data-calendar-mode-option': mode });
        doc.body.appendChild(node(doc, 'div', {
            id: 'calendarModeSelector', class: 'cal-mode-selector', 'data-scope': o.calendar, 'data-calendar-key': o.calendar, 'data-mode': o.mode,
            'data-free-text-available': 'true', 'data-quick-entry-available': 'true', 'data-can-assign': 'false'
        }, [option('regular'), option('quickEntry'), option('freeText')]));
    }

    /** One row of the grid as _CalendarRow.cshtml draws it: a label cell and one cell per date, `data-anchor-*` on the <tr>. */
    function makeRow(rowId, writable) {
        const cells = DATES.map((date) => {
            const plusButton = node(doc, 'button', { type: 'button', class: 'excel-calendar__add-btn' });
            plusButton.click = () => { log.push(['plus', rowId, date]); };
            const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': date, 'data-row-id': rowId, tabindex: '0' },
                [node(doc, 'div', { class: 'excel-calendar__cell-content' }, []), ...(o.plus ? [plusButton] : [])]);
            cell.scrollIntoView = () => { };
            return cell;
        });
        const attrs = { 'data-row-id': rowId };
        if (o.modesOn && o.calendar) Object.assign(attrs, { 'data-anchor-kind': 'person', 'data-anchor-target': rowId.replace('user-', ''), 'data-anchor-writable': String(writable) });
        const label = node(doc, 'span', { class: 'excel-calendar__row-label-name' });
        label.textContent = rowId;
        const row = node(doc, 'tr', attrs, [node(doc, 'td', { class: 'excel-calendar__row-label' }, [label]), ...cells]);
        return { row, cells };
    }
    const mine = makeRow('user-' + ME, true);
    const hidden = makeRow('user-60', true);
    hidden.row.style.display = 'none';                     // a row the lazy window / a filter hides
    const groupHeader = node(doc, 'tr', { class: 'excel-calendar__group-header', 'data-row-id': 'group-1' }, []);
    const theirs = makeRow('user-' + COLLEAGUE, false);
    const tbody = node(doc, 'tbody', {}, [mine.row, hidden.row, groupHeader, theirs.row]);
    const gridAttrs = { class: 'excel-calendar', 'data-calendar-type': 'overview' };
    if (o.modesOn && o.calendar) Object.assign(gridAttrs, { 'data-annotation-scope': o.calendar, 'data-annotations-enabled': '' });
    const container = node(doc, 'div', gridAttrs, [node(doc, 'table', { class: 'excel-calendar__table' }, [tbody])]);
    container.scrollBy = () => { };
    doc.body.appendChild(container);
    // the toolbar's period links (Overview.cshtml: data-cal-nav only with the switch on)
    const nav = (dir) => {
        const a = node(doc, 'a', { 'data-cal-nav': dir, href: '?Start=' + dir });
        a.href = 'http://localhost/Calendar/Overview?Start=' + dir;
        return a;
    };
    doc.body.appendChild(nav('prev'));
    doc.body.appendChild(nav('next'));

    const reads = [];
    const toasts = [];
    const navigated = [];
    page.win.CalendarAnnotations = {
        anchorOf(el) {
            const cell = el && typeof el.closest === 'function' ? el.closest('td[data-date]') : null;
            const row = cell ? cell.closest('tr[data-anchor-kind]') : null;
            if (!row) return null;
            return {
                scope: o.calendar, kind: row.getAttribute('data-anchor-kind'), date: cell.getAttribute('data-date'),
                target: parseInt(row.getAttribute('data-anchor-target'), 10),
                writable: row.getAttribute('data-anchor-writable') === 'true', inWriteWindow: o.inWindow, version: 0, cell
            };
        },
        readCell: (anchor) => { reads.push(anchor.target); return new Promise(() => { }); },
        view: () => ({ scopeKey: o.calendar }), setHooks() { }, failures: () => [], clearFailure() { }, isSaving: () => false,
        normalizeText: (x) => String(x == null ? '' : x)
    };
    if (o.guard) {
        page.win.CalendarEditGuard = {
            register() { }, unregister() { }, hasUnsavedWork: () => false, saveAll: async () => true,
            navigate: (href) => { navigated.push(String(href)); return Promise.resolve(true); }
        };
    }
    page.win.CalendarCellNotes = { addNote() { }, isOpen: () => false };
    page.win.Toast = { info: (m) => toasts.push(m), warning: (m) => toasts.push(m), success() { }, error: (m) => toasts.push(m) };
    const qe = {
        active: false, asked: [],
        setActive(on) { qe.active = !!on; },
        canActivate: () => true,
        // calendar-quick-entry.js: a cell is claimed (its input opens) only while Quick Entry is on
        activateCell(cell, opts) { qe.asked.push({ cell, wantsSheet: opts && opts.wantsSheet }); return qe.active; }
    };
    page.win.CalendarQuickEntry = qe;

    loadScripts(page, o.guard ? SCRIPTS : ['calendar-modes.js', 'calendar-keyboard-nav.js']);
    domContentLoaded(page);

    return Object.assign(page, {
        mine, theirs, hidden, qe, reads, toasts, navigated, log, store,
        key(target, key, init) { return doc.dispatch('keydown', target, Object.assign({ key }, init || {})); },
        focused: () => doc.activeElement
    });
}

describe('OV-02: Enter on a focused Overview cell, per mode', () => {
    it('Regular mode, own (writable) row: the Free Text editor opens - no + sheet, Quick Entry is not asked', () => {
        const p = makePage();
        const cell = p.mine.cells[1];
        const e = p.key(cell, 'Enter');
        assert.deepEqual(e.errors, []);
        assert.deepEqual(p.reads, [ME], 'the editor started to open on the caller\'s own day');
        assert.deepEqual(p.log, [], 'the + button was not clicked');
        assert.deepEqual(p.qe.asked, []);
        assert.equal(e.defaultPrevented, true);
        assert.equal(p.win.CalendarModes.routeFor(e, cell), 'freeText');
    });

    it('Regular mode, no + button on the cell (a viewer without time-off rights): the editor still opens', () => {
        const p = makePage({ plus: false });
        const e = p.key(p.mine.cells[0], 'Enter');
        assert.deepEqual(p.reads, [ME]);
        assert.equal(e.defaultPrevented, true);
    });

    it('Regular mode, a row the viewer may not write: Enter keeps today\'s meaning (the + sheet, nothing without one) - never a read-only hint', () => {
        const withPlus = makePage();
        const e = withPlus.key(withPlus.theirs.cells[0], 'Enter');
        assert.deepEqual(withPlus.log, [['plus', 'user-' + COLLEAGUE, DATES[0]]]);
        assert.deepEqual(withPlus.reads, []);
        assert.deepEqual(withPlus.toasts, []);
        assert.equal(withPlus.win.CalendarModes.routeFor(e, withPlus.theirs.cells[0]), 'sheet');

        const noPlus = makePage({ plus: false });
        noPlus.key(noPlus.theirs.cells[0], 'Enter');
        assert.deepEqual(noPlus.log, []);
        assert.deepEqual(noPlus.reads, []);
        assert.deepEqual(noPlus.toasts, []);
    });

    it('Regular mode, a writable row but a day outside the write window: today\'s answer (the + sheet)', () => {
        const p = makePage({ inWindow: false });
        const e = p.key(p.mine.cells[0], 'Enter');
        assert.deepEqual(p.reads, []);
        assert.deepEqual(p.log, [['plus', 'user-' + ME, DATES[0]]]);
        assert.equal(p.win.CalendarModes.routeFor(e, p.mine.cells[0]), 'sheet');
    });

    it('Shift+Enter is not routed: it is still the + sheet (how a time-off user keeps the sheet by keyboard)', () => {
        const p = makePage();
        p.key(p.mine.cells[1], 'Enter', { shiftKey: true });
        assert.deepEqual(p.reads, []);
        assert.deepEqual(p.log, [['plus', 'user-' + ME, DATES[1]]]);
        assert.deepEqual(p.qe.asked.map((a) => a.wantsSheet), [false]);
    });

    it('Quick Entry mode: Enter asks Quick Entry to open its input on the cell - no editor, no + sheet', () => {
        const p = makePage({ mode: 'quickEntry' });
        assert.equal(p.win.CalendarModes.effective(), 'quickEntry');
        assert.equal(p.qe.active, true);
        const cell = p.mine.cells[2];
        const e = p.key(cell, 'Enter');
        assert.deepEqual(p.qe.asked.map((a) => a.cell), [cell]);
        assert.deepEqual(p.reads, []);
        assert.deepEqual(p.log, []);
        assert.equal(e.defaultPrevented, true);
    });

    it('Free Text mode: Enter opens the editor on a writable row, and shows the read-only hint on the other', () => {
        const p = makePage({ mode: 'freeText' });
        p.key(p.mine.cells[0], 'Enter');
        assert.deepEqual(p.reads, [ME]);
        const q = makePage({ mode: 'freeText' });
        q.key(q.theirs.cells[0], 'Enter');
        assert.deepEqual(q.reads, []);
        assert.equal(q.toasts.length, 1, 'the hint');
        assert.deepEqual(q.log, []);
    });

    it('a held Enter opens the editor once (the repeat of the key is not a second activation)', () => {
        const p = makePage();
        p.key(p.mine.cells[1], 'Enter');
        const repeat = p.key(p.mine.cells[1], 'Enter', { repeat: true });
        assert.deepEqual(p.reads, [ME], 'one editor open for one press');
        assert.deepEqual(p.log, [], 'the repeat does not click the + either');
        assert.equal(repeat.errors.length, 0);
    });
});

describe('OV-02: the router change is Overview\'s alone, and only with the switch on', () => {
    for (const calendar of ['shifts:1:1', 'chores:1', 'team:1']) {
        it(calendar + ': Regular Enter stays the + sheet (the router answers "sheet")', () => {
            const p = makePage({ calendar });
            const e = p.key(p.mine.cells[1], 'Enter');
            assert.equal(p.win.CalendarModes.routeFor(e, p.mine.cells[1]), 'sheet');
            assert.deepEqual(p.reads, [], 'no editor');
            assert.deepEqual(p.log, [['plus', 'user-' + ME, DATES[1]]]);
        });
    }

    it('an Overview with no annotation scope (a desk whose scope does not resolve): Enter is today\'s', () => {
        const p = makePage({ calendar: '' });
        const e = p.key(p.mine.cells[1], 'Enter');
        assert.equal(p.win.CalendarModes.routeFor(e, p.mine.cells[1]), 'sheet');
        assert.deepEqual(p.reads, []);
        assert.deepEqual(p.log, [['plus', 'user-' + ME, DATES[1]]]);
    });

    it('the Free Text editor did not load (no edit guard): the router makes no claim, Enter is the + sheet', () => {
        const p = makePage({ guard: false });
        const e = p.key(p.mine.cells[1], 'Enter');
        assert.equal(p.win.CalendarModes.routeFor(e, p.mine.cells[1]), 'sheet');
        assert.deepEqual(p.log, [['plus', 'user-' + ME, DATES[1]]]);
    });

    it('switch off (no data-calendar-modes): nobody is asked; Enter is Quick Entry, then the + button - exactly today\'s keyboard script', () => {
        const p = makePage({ modesOn: false, calendar: 'overview:1' });
        assert.equal(p.win.CalendarModes.routeFor({ type: 'keydown', key: 'Enter' }, p.mine.cells[1]), 'none');
        p.key(p.mine.cells[1], 'Enter');
        assert.equal(p.qe.asked.length, 1, 'Quick Entry is asked first');
        assert.deepEqual(p.log, [['plus', 'user-' + ME, DATES[1]]]);
        assert.deepEqual(p.reads, []);
    });
});

describe('OV-02: arrows move between cells (LTR and RTL), Tab is left to the browser', () => {
    it('LTR: Right / Left move along the row, Down / Up between the visible rows on the same day (hidden rows and group headers are skipped)', () => {
        const p = makePage();
        p.mine.cells[1].focus();
        p.key(p.mine.cells[1], 'ArrowRight');
        assert.equal(p.focused(), p.mine.cells[2]);
        p.key(p.mine.cells[2], 'ArrowLeft');
        assert.equal(p.focused(), p.mine.cells[1]);
        p.key(p.mine.cells[1], 'ArrowDown');
        assert.equal(p.focused(), p.theirs.cells[1], 'the hidden row and the group header are skipped');
        p.key(p.theirs.cells[1], 'ArrowUp');
        assert.equal(p.focused(), p.mine.cells[1]);
        p.key(p.mine.cells[1], 'ArrowUp');
        assert.equal(p.focused(), p.mine.cells[1], 'the top row: no period change');
    });

    it('RTL: Left goes to the LATER day, Right to the earlier one', () => {
        const p = makePage({ rtl: true });
        p.mine.cells[1].focus();
        p.key(p.mine.cells[1], 'ArrowLeft');
        assert.equal(p.focused(), p.mine.cells[2]);
        p.key(p.mine.cells[2], 'ArrowRight');
        assert.equal(p.focused(), p.mine.cells[1]);
    });

    it('LTR: Right on the last day goes to the NEXT period through the edit guard and leaves a focus hint; Left on the first day to the previous', () => {
        const p = makePage();
        p.key(p.mine.cells[2], 'ArrowRight');
        assert.deepEqual(p.navigated, ['http://localhost/Calendar/Overview?Start=next']);
        assert.deepEqual(JSON.parse(p.store.get('calKbdFocus')), { rowId: 'user-' + ME, edge: 'first' });
        p.key(p.mine.cells[0], 'ArrowLeft');
        assert.deepEqual(p.navigated[1], 'http://localhost/Calendar/Overview?Start=prev');
        assert.equal(JSON.parse(p.store.get('calKbdFocus')).edge, 'last');
    });

    it('RTL: Left on the last day is the NEXT period (reading direction), Right on the first day the previous one', () => {
        const p = makePage({ rtl: true });
        p.key(p.mine.cells[2], 'ArrowLeft');
        assert.deepEqual(p.navigated, ['http://localhost/Calendar/Overview?Start=next']);
        p.key(p.mine.cells[0], 'ArrowRight');
        assert.deepEqual(p.navigated[1], 'http://localhost/Calendar/Overview?Start=prev');
    });

    it('Tab is not claimed: the browser moves the focus to the next cell (every cell is tabindex 0) and nothing is opened', () => {
        const p = makePage();
        const e = p.key(p.mine.cells[1], 'Tab');
        assert.equal(e.defaultPrevented, false);
        assert.deepEqual(p.reads, []);
        assert.deepEqual(p.log, []);
        const row = fs.readFileSync(path.join(__dirname, '..', '..', 'Pages', 'Shared', 'Components', 'ExcelCalendarTable', '_CalendarRow.cshtml'), 'utf8');
        assert.ok(/<td class="excel-calendar__cell [\s\S]*?tabindex="0">/.test(row), 'the data cells of every calendar (Overview too) are focusable');
    });

    it('typing inside a cell\'s input (Quick Entry) is not navigation: arrows there are the input\'s', () => {
        const p = makePage({ mode: 'quickEntry' });
        const input = node(p.doc, 'input', { type: 'text', class: 'quick-entry-input' });
        p.mine.cells[1].appendChild(input);
        const e = p.key(input, 'ArrowRight');
        assert.equal(e.defaultPrevented, false);
        assert.equal(p.focused(), p.doc.body, 'the focus did not move to another cell');
    });
});
