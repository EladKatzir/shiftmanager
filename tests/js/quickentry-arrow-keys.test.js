'use strict';
/**
 * PT-09 (owner ruling R165, planner decisions PD-5): in Quick Entry the arrow keys are Excel-like - with the annotation switch ON.
 *
 * While the input is EMPTY every arrow moves to the neighbouring cell and opens its input there, with Tab's skip rules (a past or
 * read-only cell, a cell without cell data, a hidden / lazy-pending row are skipped): Left / Right = Tab / Shift+Tab (mirrored in
 * right-to-left pages, wrapping to the next / previous row), Up / Down = the same date in the previous / next visible row, stopping at
 * the edge of the grid. Once something is typed the arrows are the input's own (Up / Down = the suggestion list, Left / Right = the
 * caret). A slash-command chip with an empty value counts as typed; an IME composition and the modifier keys are never routed; the
 * Chores note box follows the same rule. With the switch OFF nothing changes: Up / Down always move the suggestion highlight.
 *
 *   1. `arrowIntent` over the shared R165 case table tests/js/helpers/arrow_rule_cases.js (the same rows drive Free Text);
 *   2. the REAL calendar-quick-entry.js in the fake page (tests/js/helpers/page_dom.js): a 3-row x 4-date grid, keys fired at the input.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node, PageElement, PageEvent } = require('./helpers/page_dom.js');
const cases = require('./helpers/arrow_rule_cases.js');

const SCOPE = 'shifts:1:2';
const DATES = ['2026-12-20', '2026-12-21', '2026-12-22', '2026-12-23'];     // D1 .. D4

/** An element that records its own listeners (the shared fake does not track element-level ones) and has the few DOM methods Quick Entry calls. */
class LiveElement extends PageElement {
    constructor(doc, tag) { super(doc, tag); this.handlers = []; }
    addEventListener(type, fn) { this.handlers.push({ type, fn }); }
    removeEventListener(type, fn) { this.handlers = this.handlers.filter((h) => !(h.type === type && h.fn === fn)); }
    remove() { if (this.parentNode) this.parentNode.removeChild(this); }
    scrollIntoView() { }
    // the siblings (M-2: the legacy Tab walks the rows with nextElementSibling; the shared fake has none)
    get nextElementSibling() { return this.siblingAt(1); }
    get previousElementSibling() { return this.siblingAt(-1); }
    siblingAt(step) {
        const list = this.parentNode ? this.parentNode.children : [];
        const i = list.indexOf(this);
        return i < 0 ? null : (list[i + step] || null);
    }
    insertBefore(child, ref) {
        if (child.parentNode) child.parentNode.removeChild(child);
        const i = this.nodes.indexOf(ref);
        this.nodes.splice(i < 0 ? this.nodes.length : i, 0, child);
        child.parentNode = this;
        return child;
    }
}

// ---- 1. the truth table ------------------------------------------------------------------------------------------------------

const stOf = (row, modesOn) => ({ modesOn, empty: row.empty, composing: row.composing === 'state', chip: row.chip, prompt: row.prompt, rtl: row.rtl });

describe('PT-09: arrowIntent over the shared R165 case table (switch on)', () => {
    const rows = cases.filter((row) => row.only !== 'ft');

    it('the table is big enough to mean something', () => {
        assert.ok(rows.length >= 20, 'rows: ' + rows.length);
    });

    for (const row of rows) {
        it(row.name, () => {
            const page = makePage({ activate: false });
            const intent = page.win.CalendarQuickEntry.arrowIntent(cases.eventOf(row), stOf(row, true));
            assert.equal(intent, row.expected);
        });
    }

    it('switch OFF: every row answers null - Quick Entry keeps today\'s keys', () => {
        const page = makePage({ activate: false });
        for (const row of rows) {
            assert.equal(page.win.CalendarQuickEntry.arrowIntent(cases.eventOf(row), stOf(row, false)), null, row.name);
        }
    });

    it('no state (an older caller) answers null', () => {
        const page = makePage({ activate: false });
        assert.equal(page.win.CalendarQuickEntry.arrowIntent({ key: 'ArrowDown' }, undefined), null);
        assert.equal(page.win.CalendarQuickEntry.arrowIntent(undefined, { modesOn: true, empty: true }), null);
    });
});

// ---- 2. the real script in the fake page -------------------------------------------------------------------------------------

/**
 * A page with a grid of 3 rows (users 1 / 2 / 3, or shift rows) x 4 dates, each row ending in a weekly-total cell (a `.excel-calendar__cell` with no date).
 *   modesOn      <html data-calendar-modes="on"> (the switch)
 *   rtl          what getComputedStyle answers for the direction
 *   mode         'shift' (user items in a By Shift grid) | 'user' (shift items; the slash palette is offered to assigners)
 *   chores       a Chores grid in note mode (Quick Entry off: the box is the note box)
 *   cellClass    { 'r|d': 'excel-calendar__cell--past' ... } extra classes by row (1..3) and date (1..4)
 *   rowStyle     { 2: { display: 'none' } } (how the page hides a row: collapsed group, filter, lazy window) / rowClass { 2: 'calendar-lazy-hidden' } (the loader's marker; hides nothing by itself)
 *   noData       cells (r|d) whose extractCellData answers null
 *   groupHeader  a group-header row between rows 1 and 2
 *   activate     Quick Entry is switched on (setActive(true)); false = built, not activated (chores note mode)
 */
function makePage(options) {
    const o = Object.assign({
        modesOn: true, rtl: false, mode: 'shift', chores: false, cellClass: {}, rowStyle: {}, rowClass: {}, noData: [], groupHeader: false, activate: true,
        assigner: true
    }, options || {});
    const page = createPage({ touch: false, pathname: o.chores ? '/Calendar/Chores' : '/Calendar/Shifts' });
    const doc = page.doc;
    const win = page.win;
    doc.createElement = (tag) => new LiveElement(doc, tag);
    win.getComputedStyle = () => ({ direction: o.rtl ? 'rtl' : 'ltr', getPropertyValue: () => '44' });
    if (o.modesOn) {
        doc.documentElement.setAttribute('data-calendar-modes', 'on');
        doc.body.appendChild(node(doc, 'div', {
            id: 'calendarModeSelector', 'data-scope': SCOPE, 'data-calendar-key': SCOPE, 'data-mode': 'quickEntry',
            'data-free-text-available': 'true', 'data-quick-entry-available': 'true', 'data-can-assign': o.assigner ? 'true' : 'false',
            'data-legacy-chore-note-mode': o.chores ? 'true' : 'false'
        }));
    }
    if (!o.modesOn) doc.documentElement.setAttribute('lang', 'en-US');

    // the assignee select Quick Entry reads its suggestions from
    const select = node(doc, 'select', { 'data-role': 'assignee-select', 'data-item-type': o.mode === 'shift' ? 'user' : 'shift' });
    const names = o.mode === 'shift' ? ['Abe Cohen', 'Abby Levi', 'Adam Katz'] : ['Morning', 'Evening', 'Night'];
    names.forEach((name, i) => {
        const opt = node(doc, 'option', {});
        opt.value = String(i + 1);
        opt.textContent = name;
        select.appendChild(opt);
    });
    doc.body.appendChild(select);

    const cells = {};
    const rows = {};
    const trs = [];
    for (let r = 1; r <= 3; r++) {
        const tds = DATES.map((date, i) => {
            const d = i + 1;
            const cls = ['excel-calendar__cell'].concat(o.cellClass[r + '|' + d] ? [o.cellClass[r + '|' + d]] : []).join(' ');
            const td = node(doc, 'td', { class: cls, 'data-date': date, 'data-row-id': 'user-' + r, tabindex: '0' });
            cells[r + '|' + d] = td;
            return td;
        });
        tds.push(node(doc, 'td', { class: 'excel-calendar__cell excel-calendar__cell--total' }));      // the weekly total: no date
        const tr = node(doc, 'tr', { 'data-row-id': 'user-' + r, class: o.rowClass[r] || '' }, tds);
        Object.assign(tr.style, o.rowStyle[r] || {});
        rows[r] = tr;
        trs.push(tr);
        if (r === 1 && o.groupHeader) {
            trs.push(node(doc, 'tr', { class: 'excel-calendar__group-header', 'data-row-id': 'group-1' }, [node(doc, 'th', {})]));
        }
    }
    doc.body.appendChild(node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': o.chores ? 'chores' : 'shifts' }, [
        node(doc, 'table', { class: 'excel-calendar__table' }, [node(doc, 'tbody', {}, trs)])
    ]));

    win.MutationObserver = function MutationObserver() { this.observe = () => { }; this.disconnect = () => { }; };
    win.localStorage = { getItem: () => null, setItem() { } };
    win.matchMedia = (query) => ({ matches: /any-pointer:\s*fine/.test(query) });
    win.CalendarBottomSheet = {
        extractCellData: (c) => {
            const key = Object.keys(cells).find((k) => cells[k] === c);
            if (!key || o.noData.includes(key) || !c.getAttribute('data-date')) return null;
            return { rowId: c.getAttribute('data-row-id'), date: c.getAttribute('data-date'), mode: 'shift' };
        }
    };
    win.fetch = () => Promise.resolve({ ok: true, status: 200, json: async () => ({ success: true, items: [] }), text: async () => '' });
    win.showToast = () => { };

    loadScripts(page, ['calendar-quick-entry.js']);
    domContentLoaded(page);
    if (o.activate) win.CalendarQuickEntry.setActive(true);

    const api = Object.assign(page, {
        cells, rows,
        input: () => doc.querySelector('.quick-entry-input'),
        inputs: () => doc.querySelectorAll('.quick-entry-input'),
        items: () => doc.querySelectorAll('.quick-entry-dropdown [role="option"]'),
        activeItems: () => doc.querySelectorAll('.quick-entry-dropdown [role="option"]').filter((el) => el.classList.contains('quick-entry-item--active')),
        fire(el, type, init) {
            const event = new PageEvent(type, Object.assign({ key: undefined, repeat: false }, init || {}));
            event.target = el;
            for (const h of el.handlers.slice()) if (h.type === type) h.fn.call(el, event);
            return event;
        },
        /** Opens Quick Entry (or the Chores note box) on cell (r, d) with an EMPTY input. */
        open(r, d) {
            win.CalendarQuickEntry.activateCell(cells[r + '|' + d], {});
            const input = api.input();
            assert.ok(input, 'premise: an input opened on cell ' + r + '|' + d);
            assert.equal(input.parentNode, cells[r + '|' + d], 'premise: it sits in that cell');
            input.value = '';                      // a real <input> starts with '' (the fake element has no value of its own)
            return input;
        },
        type(text) { const input = api.input(); input.value = text; api.fire(input, 'input'); return input; },
        key(key, init) { return api.fire(api.input(), 'keydown', Object.assign({ key }, init || {})); },
        /** Where the (one) input is now: "r|d" or null. */
        where() {
            const input = api.input();
            if (!input) return null;
            return Object.keys(cells).find((k) => cells[k] === input.parentNode) || null;
        }
    });
    return api;
}

describe('PT-09: the real script - an empty input moves between cells (switch on)', () => {
    it('control: Tab moves to the next cell in this harness (what Left / Right must equal)', () => {
        const p = makePage();
        p.open(1, 2);
        p.key('Tab');
        assert.equal(p.where(), '1|3');
    });

    it('ArrowDown opens the same date one row down; ArrowUp one row up; the old input is gone', () => {
        const p = makePage();
        p.open(1, 2);
        const e = p.key('ArrowDown');
        assert.equal(p.where(), '2|2');
        assert.equal(e.defaultPrevented, true);
        assert.equal(p.inputs().length, 1, 'one input at a time');
        p.key('ArrowUp');
        assert.equal(p.where(), '1|2');
    });

    it('LTR: ArrowRight = Tab (the later date), ArrowLeft = Shift+Tab (the earlier date)', () => {
        const right = makePage();
        right.open(1, 2);
        right.key('ArrowRight');
        assert.equal(right.where(), '1|3');
        const left = makePage();
        left.open(1, 2);
        left.key('ArrowLeft');
        assert.equal(left.where(), '1|1');
    });

    it('RTL (Hebrew): ArrowLeft opens the LATER date (D3), ArrowRight the EARLIER one (D1); Up / Down are not mirrored', () => {
        const left = makePage({ rtl: true });
        left.open(1, 2);
        left.key('ArrowLeft');
        assert.equal(left.where(), '1|3', 'the later date is on the left in a right-to-left page');
        const right = makePage({ rtl: true });
        right.open(1, 2);
        right.key('ArrowRight');
        assert.equal(right.where(), '1|1');
        const down = makePage({ rtl: true });
        down.open(1, 2);
        down.key('ArrowDown');
        assert.equal(down.where(), '2|2');
    });

    it('RTL ArrowRight on D1 goes to the previous row\'s LAST editable cell (the Shift+Tab rule); the weekly-total cell is not one', () => {
        const p = makePage({ rtl: true });
        p.open(2, 1);
        p.key('ArrowRight');
        assert.equal(p.where(), '1|4');
    });

    it('LTR ArrowRight on D4 goes to the next row\'s FIRST editable cell (the Tab rule)', () => {
        const p = makePage();
        p.open(1, 4);
        p.key('ArrowRight');
        assert.equal(p.where(), '2|1');
    });

    it('a past neighbour is skipped: ArrowRight from D2 over a past D3 opens D4; ArrowDown over a past cell opens the row after', () => {
        const row = makePage({ cellClass: { '1|3': 'excel-calendar__cell--past' } });
        row.open(1, 2);
        row.key('ArrowRight');
        assert.equal(row.where(), '1|4');
        const column = makePage({ cellClass: { '2|2': 'excel-calendar__cell--past' } });
        column.open(1, 2);
        column.key('ArrowDown');
        assert.equal(column.where(), '3|2');
    });

    it('a read-only neighbour and a cell without cell data are skipped as well', () => {
        const readonly = makePage({ cellClass: { '2|2': 'excel-calendar__cell--readonly' } });
        readonly.open(1, 2);
        readonly.key('ArrowDown');
        assert.equal(readonly.where(), '3|2');
        const noData = makePage({ noData: ['1|3'] });
        noData.open(1, 2);
        noData.key('ArrowRight');
        assert.equal(noData.where(), '1|4');
    });

    it('a hidden row (display: none: collapsed group / filter) and a lazy-pending row are skipped by Up / Down', () => {
        const hidden = makePage({ rowStyle: { 2: { display: 'none' } } });
        hidden.open(1, 2);
        hidden.key('ArrowDown');
        assert.equal(hidden.where(), '3|2');
        // M-1: a row the lazy loader has not reached is hidden the way the page hides it - style.display 'none' (calendar-lazy-rows.js
        // applyRow) - and carries the loader's class; the class alone decides nothing.
        const lazy = makePage({ rowClass: { 2: 'calendar-lazy-hidden' }, rowStyle: { 2: { display: 'none' } } });
        lazy.open(1, 2);
        lazy.key('ArrowDown');
        assert.equal(lazy.where(), '3|2');
        const wrap = makePage({ rowStyle: { 2: { display: 'none' } } });
        wrap.open(1, 4);
        wrap.key('ArrowRight');
        assert.equal(wrap.where(), '3|1', 'the end of row 1 wraps over the hidden row 2');
    });

    it('M-1: a row that carries calendar-lazy-hidden but is DISPLAYED (a search lifts the lazy window) is a row to land on', () => {
        // calendar-lazy-rows.js: while a search text is active the rows past the lazy window are shown and keep their class.
        const p = makePage({ rowClass: { 2: 'calendar-lazy-hidden' } });
        p.open(1, 2);
        p.key('ArrowDown');
        assert.equal(p.where(), '2|2', 'Down lands on the displayed row');
        p.key('ArrowUp');
        assert.equal(p.where(), '1|2', 'and Up comes back');
        const wrap = makePage({ rowClass: { 2: 'calendar-lazy-hidden' } });
        wrap.open(1, 4);
        wrap.key('ArrowRight');
        assert.equal(wrap.where(), '2|1', 'the end of row 1 wraps onto it');
    });

    it('a group-header row between two rows is not a row to land on', () => {
        const p = makePage({ groupHeader: true });
        p.open(1, 2);
        p.key('ArrowDown');
        assert.equal(p.where(), '2|2');
    });

    it('the grid edge: the input STAYS (no wrap, no close) - Up on the first row, Down on the last, Right on the last cell', () => {
        for (const [name, from, key] of [['up', [1, 2], 'ArrowUp'], ['down', [3, 2], 'ArrowDown'], ['end', [3, 4], 'ArrowRight'], ['start', [1, 1], 'ArrowLeft']]) {
            const p = makePage();
            const input = p.open(from[0], from[1]);
            const e = p.key(key);
            assert.equal(p.input(), input, name + ': the same input is still open');
            assert.equal(p.where(), from[0] + '|' + from[1], name + ': on the same cell');
            assert.equal(e.defaultPrevented, true, name + ': an empty input has no use for the key');
        }
    });
});

describe('PT-09: the real script - typed text keeps the arrows (switch on)', () => {
    it('typed "ab": ArrowDown moves the suggestion highlight, the input stays on its cell', () => {
        const p = makePage();
        p.open(1, 2);
        p.type('ab');
        assert.ok(p.items().length > 0, 'premise: there are suggestions for "ab"');
        assert.equal(p.activeItems().length, 0, 'premise: nothing is highlighted yet');
        p.key('ArrowDown');
        assert.equal(p.where(), '1|2');
        assert.equal(p.activeItems().length, 1, 'the highlight moved');
    });

    it('typed text: Left / Right are the caret\'s - nothing moves and the key is not prevented', () => {
        const p = makePage();
        p.open(1, 2);
        p.type('ab');
        for (const key of ['ArrowLeft', 'ArrowRight']) {
            const e = p.key(key);
            assert.equal(p.where(), '1|2', key);
            assert.equal(e.defaultPrevented, false, key + ' must stay the caret\'s');
        }
    });

    it('text typed then deleted: the input is empty again and the arrows move again', () => {
        const p = makePage();
        p.open(1, 2);
        p.type('ab');
        p.type('');
        p.key('ArrowRight');
        assert.equal(p.where(), '1|3');
    });

    it('a slash-command chip with an EMPTY value counts as typed: ArrowDown moves the list, not the cell (PD-5d)', () => {
        const p = makePage({ mode: 'user' });
        p.open(1, 2);
        p.type('/');
        const command = p.doc.querySelector('.quick-entry-item--command');
        assert.ok(command, 'premise: the slash palette is open');
        p.fire(command, 'mousedown');
        assert.ok(p.input()._chip, 'premise: a chip stands before the input');
        assert.equal(p.input().value, '', 'premise: the value is empty');
        for (const key of ['ArrowDown', 'ArrowUp', 'ArrowLeft', 'ArrowRight']) {
            p.key(key);
            assert.equal(p.where(), '1|2', key + ' must not leave the cell while a chip stands');
        }
    });

    it('an IME composition is never routed: compositionstart .. compositionend, isComposing, keyCode 229', () => {
        const p = makePage({ rtl: true });
        p.open(1, 2);
        const input = p.input();
        p.fire(input, 'compositionstart');
        const during = p.key('ArrowLeft');
        assert.equal(p.where(), '1|2', 'inside a composition');
        assert.equal(during.defaultPrevented, false, 'the candidate list keeps the key');
        p.fire(input, 'compositionend');
        p.key('ArrowLeft', { isComposing: true });
        assert.equal(p.where(), '1|2', 'isComposing');
        p.key('ArrowLeft', { keyCode: 229 });
        assert.equal(p.where(), '1|2', 'keyCode 229');
        p.key('ArrowLeft');
        assert.equal(p.where(), '1|3', 'and when it is over the arrow moves again (RTL: the later date)');
    });

    it('Alt / Ctrl / Shift / Meta + arrow are not routed', () => {
        const p = makePage();
        p.open(1, 2);
        for (const init of [{ altKey: true }, { ctrlKey: true }, { shiftKey: true }, { metaKey: true }]) {
            p.key('ArrowRight', init);
            assert.equal(p.where(), '1|2', JSON.stringify(init));
        }
    });
});

describe('PT-09: the Chores note box follows the same rule', () => {
    it('an empty note box + ArrowRight opens the note box on the next cell', () => {
        const p = makePage({ chores: true, activate: false });
        const input = p.open(1, 2);
        assert.equal(input._noteMode, true, 'premise: it is the note box');
        const e = p.key('ArrowRight');
        assert.equal(p.where(), '1|3');
        assert.equal(p.input()._noteMode, true, 'the neighbour opens as a note box too');
        assert.equal(e.defaultPrevented, true);
        p.key('ArrowDown');
        assert.equal(p.where(), '2|3');
    });

    it('a typed note keeps its caret keys', () => {
        const p = makePage({ chores: true, activate: false });
        p.open(1, 2);
        p.input().value = 'x';
        const e = p.key('ArrowRight');
        assert.equal(p.where(), '1|2');
        assert.equal(e.defaultPrevented, false);
    });

    it('a past neighbour is skipped in the note box as well', () => {
        const p = makePage({ chores: true, activate: false, cellClass: { '1|3': 'excel-calendar__cell--past' } });
        p.open(1, 2);
        p.key('ArrowRight');
        assert.equal(p.where(), '1|4');
    });
});

describe('PT-09: with the switch OFF nothing changes', () => {
    it('ArrowDown on an EMPTY input still moves the suggestion highlight; the input stays on its cell', () => {
        const p = makePage({ modesOn: false });
        p.open(1, 2);
        assert.ok(p.items().length > 0, 'premise: an empty input lists the suggestions');
        const e = p.key('ArrowDown');
        assert.equal(p.where(), '1|2');
        assert.equal(e.defaultPrevented, true);
        assert.equal(p.activeItems().length, 1, 'today: the first press highlights a suggestion');
    });

    it('ArrowLeft / ArrowRight / ArrowUp on an empty input do not move the cell', () => {
        const p = makePage({ modesOn: false });
        p.open(1, 2);
        p.key('ArrowLeft');
        p.key('ArrowRight');
        p.key('ArrowUp');
        assert.equal(p.where(), '1|2');
    });

    it('Tab keeps its meaning', () => {
        const p = makePage({ modesOn: false });
        p.open(1, 2);
        p.key('Tab');
        assert.equal(p.where(), '1|3');
    });
});

// ---- 3. M-2: the legacy Tab / Shift+Tab (always on - decision D6; the switch decides nothing here) ---------------------------------

/**
 * Tab and Shift+Tab in the open input, with the switch ON and OFF alike (the fix is switch-independent):
 *   - Tab skips a row that is not displayed (a collapsed group, the filter, the lazy window: inline display none), as the arrows do;
 *   - Shift+Tab moves BACKWARD (it used to move forward, like Tab): to the previous cell, at the start of a row to the last cell of the
 *     previous displayed row, and it commits a chosen suggestion exactly as Tab does before it moves.
 * The within-row rule is today's (a next cell that is past / read-only / without data hands over to the next row).
 */
for (const modesOn of [false, true]) {
    describe('M-2: Tab / Shift+Tab in the open input (switch ' + (modesOn ? 'ON' : 'OFF') + ')', () => {
        const hiddenRow2 = { rowStyle: { 2: { display: 'none' } } };

        it('control: Tab moves to the next cell; a past next cell hands over to the first landable cell of the next row (today)', () => {
            const p = makePage({ modesOn });
            p.open(1, 2);
            p.key('Tab');
            assert.equal(p.where(), '1|3');
            const past = makePage({ modesOn, cellClass: { '1|3': 'excel-calendar__cell--past' } });
            past.open(1, 2);
            past.key('Tab');
            assert.equal(past.where(), '2|1');
        });

        it('Tab at the end of a row skips a row that is not displayed', () => {
            const p = makePage(Object.assign({ modesOn }, hiddenRow2));
            p.open(1, 4);
            p.key('Tab');
            assert.equal(p.where(), '3|1', 'row 2 is display: none');
        });

        it('Tab with only hidden rows below closes the input (nothing to go to)', () => {
            const p = makePage({ modesOn, rowStyle: { 2: { display: 'none' }, 3: { display: 'none' } } });
            p.open(1, 4);
            p.key('Tab');
            assert.equal(p.where(), null);
        });

        it('Shift+Tab moves to the PREVIOUS cell of the row', () => {
            const p = makePage({ modesOn });
            p.open(1, 3);
            const e = p.key('Tab', { shiftKey: true });
            assert.equal(p.where(), '1|2');
            assert.equal(e.defaultPrevented, true, 'the browser does not take the key');
        });

        it('Shift+Tab at the start of a row goes to the last cell of the previous row (the weekly total has no date: skipped)', () => {
            const p = makePage({ modesOn });
            p.open(2, 1);
            p.key('Tab', { shiftKey: true });
            assert.equal(p.where(), '1|4');
        });

        it('Shift+Tab skips a previous row that is not displayed', () => {
            const p = makePage(Object.assign({ modesOn }, hiddenRow2));
            p.open(3, 1);
            p.key('Tab', { shiftKey: true });
            assert.equal(p.where(), '1|4');
        });

        it('Shift+Tab at the very first cell closes the input; Shift+Tab then Tab comes back to the same cell', () => {
            const first = makePage({ modesOn });
            first.open(1, 1);
            first.key('Tab', { shiftKey: true });
            assert.equal(first.where(), null);
            const back = makePage({ modesOn });
            back.open(1, 3);
            back.key('Tab', { shiftKey: true });
            back.key('Tab');
            assert.equal(back.where(), '1|3');
        });

        it('Shift+Tab with a suggestion CHOSEN commits it like Tab does, then moves backward (Tab: forward)', async () => {
            for (const [init, expected] of [[{ shiftKey: true }, '1|2'], [{}, '1|4']]) {
                const p = makePage({ modesOn });
                const calls = [];
                p.win.quickAddShift = (...args) => { calls.push(args); return Promise.resolve(); };
                p.open(1, 3);
                p.type('ab');
                p.key('ArrowDown');                              // an explicit choice (an auto-selected default is not committed by Tab)
                p.key('Tab', init);
                await new Promise((resolve) => setImmediate(resolve));
                assert.equal(calls.length, 1, 'the chosen suggestion was committed once');
                assert.equal(p.where(), expected, init.shiftKey ? 'Shift+Tab moved backward' : 'Tab moved forward');
            }
        });
    });
}

