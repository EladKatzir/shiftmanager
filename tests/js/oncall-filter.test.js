'use strict';
/**
 * OD-01 / C17 (always on, no feature switch): the On-Call search filter uses the ONE row-visibility rule of UD-05.
 *
 * Before: OnCall.cshtml's inline applyFilter() set the display of everything that carries data-row-id from the search text
 * alone. Every day cell carries data-row-id too, so a search by duty-type name ("Hakam") found the row and then hid every
 * one of its day cells (a cell holds no row label), and a search by a person's name hid the cells of the found rows that do
 * not hold that person. It also showed rows the lazy loader had not reached without telling the loader, and left its
 * "N more rows" row in place.
 * Now it hands the search text to window.CalendarRowVisibility (calendar-lazy-rows.js): a data row is shown only when it
 * matches the search AND its group is not collapsed AND the loader has reached it; a search lifts the lazy window; a group
 * header (On-Call draws none today) would show "(matches/total)" (R96).
 *
 * The REAL calendar-lazy-rows.js and the REAL filter functions of Pages/Calendar/OnCall.cshtml (cut out of the page's inline
 * script: they hold no Razor) run in the fake page. Twin of chores-filter.test.js (CH-01).
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createPage, loadScripts, domContentLoaded, node, PageElement } = require('./helpers/page_dom.js');

const ONCALL_PAGE = path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'OnCall.cshtml');

// What the loader needs from a tbody and the fake DOM does not have (test-local; the helpers stay as they are).
if (!PageElement.prototype.insertBefore) {
    Object.defineProperty(PageElement.prototype, 'nextSibling', {
        get() {
            if (!this.parentNode) return null;
            const all = this.parentNode.nodes;
            return all[all.indexOf(this) + 1] || null;
        }
    });
    PageElement.prototype.insertBefore = function (child, before) {
        if (child.parentNode) child.parentNode.removeChild(child);
        const i = before ? this.nodes.indexOf(before) : -1;
        if (i === -1) this.nodes.push(child); else this.nodes.splice(i, 0, child);
        child.parentNode = this;
        return child;
    };
    PageElement.prototype.remove = function () { if (this.parentNode) this.parentNode.removeChild(this); };
}

/** The page's own filter functions: from the "// Filter modal" comment to the Draft Mode block of the inline script. */
function pageFilterSource() {
    const text = fs.readFileSync(ONCALL_PAGE, 'utf8');
    const start = text.indexOf('// Filter modal');
    const end = text.indexOf('// --- Draft Mode (sub-project D)');
    assert.ok(start > 0 && end > start, 'the filter block of OnCall.cshtml was not found');
    const source = text.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the filter block must hold no Razor expression (it is run as plain script here)');
    return source;
}

/**
 * An On-Call grid: `types` duty-type rows "Hakam 0", "Lead 1", "Hakam 2", ... (no group headers, as the page draws it);
 * every row has two day cells; "Dana" holds the duty of row 1 on the first day and "Omer" the duty of row 2 on the second.
 * `grouped: true` puts the rows under one group header with a count (the page draws none today; the rule must still count).
 */
function makePage(options) {
    const o = Object.assign({ types: 4, observer: true, grouped: false }, options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/OnCall' });
    const doc = page.doc;
    page.win.Logger = { log() { } };
    const observers = [];
    if (o.observer) {
        page.win.IntersectionObserver = function (callback) {
            const self = { callback, observed: null, observe(el) { self.observed = el; }, unobserve() { }, disconnect() { self.observed = null; } };
            observers.push(self);
            return self;
        };
    }
    const tbody = node(doc, 'tbody', {}, []);
    const rows = [];
    let count = null;
    if (o.grouped) {
        count = node(doc, 'span', { class: 'excel-calendar__group-count', 'data-group-total': String(o.types) });
        count.textContent = '(' + o.types + ')';
        tbody.appendChild(node(doc, 'tr', { class: 'excel-calendar__group-header', 'data-group-id': 'duties' }, [node(doc, 'td', {}, [count])]));
    }
    for (let n = 0; n < o.types; n++) {
        const label = node(doc, 'td', { class: 'excel-calendar__row-label' });
        label.textContent = (n % 2 === 0 ? 'Hakam ' : 'Lead ') + n;
        const cells = [];
        for (let d = 0; d < 2; d++) {
            const children = [];
            const holder = n === 1 && d === 0 ? 'Dana' : (n === 2 && d === 1 ? 'Omer' : null);
            if (holder) {
                const name = node(doc, 'span', { class: 'excel-calendar__assignment-name' });
                name.textContent = holder;
                children.push(name);
            }
            // Every day cell carries data-row-id too (the grid resolves interactions from the cell).
            cells.push(node(doc, 'td', { class: 'excel-calendar__cell', 'data-row-id': 'dutytype-' + n, 'data-date': '2026-12-2' + d }, children));
        }
        const attrs = { 'data-row-id': 'dutytype-' + n };
        if (o.grouped) attrs['data-group-id'] = 'duties';
        const row = node(doc, 'tr', attrs, [label].concat(cells));
        row.cells = cells;
        rows.push(row);
        tbody.appendChild(row);
    }
    doc.body.appendChild(node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'oncall' },
        [node(doc, 'table', { class: 'excel-calendar__table' }, [tbody])]));
    const input = node(doc, 'input', { id: 'filterSearchInput', type: 'text' });
    input.value = '';
    const modal = node(doc, 'div', { id: 'filterModal', class: 'cal-filter-modal is-open' }, [input]);
    doc.body.appendChild(modal);

    loadScripts(page, ['calendar-lazy-rows.js']);
    vm.runInContext(pageFilterSource(), page.win, { filename: 'OnCall.cshtml (filter block)' });
    domContentLoaded(page);

    const shown = () => rows.filter((r) => r.style.display !== 'none').map((r) => r.getAttribute('data-row-id'));
    return Object.assign(page, {
        rows, count, input, modal, observers, tbody, shown,
        hiddenCells: () => rows.reduce((all, r) => all.concat(r.cells.filter((c) => c.style.display === 'none')), []),
        lazy: () => rows.filter((r) => r.classList.contains('calendar-lazy-hidden')).map((r) => r.getAttribute('data-row-id')),
        chrome: () => tbody.children.filter((r) => /calendar-lazy-(sentinel|loading)/.test(r.className)),
        search(text) { input.value = text; page.win.applyFilter(); },
        /** The loader's sentinel scrolled into view: one batch. */
        scroll() { for (const ob of observers.slice()) if (ob.observed) ob.callback([{ isIntersecting: true }]); }
    });
}

describe('C17: the On-Call filter asks the one row-visibility rule', () => {
    it('a search by duty-type name shows the matching rows, and no day cell of any row is hidden', () => {
        const p = makePage();
        p.search('  HAKAM ');
        assert.deepEqual(p.shown(), ['dutytype-0', 'dutytype-2']);
        assert.equal(p.hiddenCells().length, 0, 'the filter hid day cells (the old selector matched the cells as well as the rows)');
        assert.equal(p.modal.classList.contains('is-open'), false, 'Apply closes the filter dialog, as before');
    });

    it('a search by a duty holder\'s name shows the rows that hold them, with ALL their day cells', () => {
        const p = makePage();
        p.search('dana');
        assert.deepEqual(p.shown(), ['dutytype-1']);
        assert.equal(p.hiddenCells().length, 0, 'the cells of the found row that do not hold the person were hidden');
        p.search('omer');
        assert.deepEqual(p.shown(), ['dutytype-2']);
    });

    it('a search that matches nothing hides every row; an empty search shows every row', () => {
        const p = makePage();
        p.search('zzz');
        assert.deepEqual(p.shown(), []);
        p.search('');
        assert.equal(p.shown().length, 4);
        assert.equal(p.hiddenCells().length, 0);
    });

    it('Clear empties the box and shows every row again', () => {
        const p = makePage();
        p.search('lead');
        assert.deepEqual(p.shown(), ['dutytype-1', 'dutytype-3']);
        p.win.clearFilter();
        assert.equal(p.input.value, '');
        assert.equal(p.shown().length, 4);
        assert.equal(p.modal.classList.contains('is-open'), false);
    });

    it('the page draws no group header: the count rule runs and changes nothing', () => {
        const p = makePage();
        assert.doesNotThrow(() => p.search('hakam'));
        assert.equal(p.doc.querySelectorAll('.excel-calendar__group-count').length, 0);
    });

    it('R96: were the rows grouped, the header would show (matches/total), and (total) when every row matches', () => {
        const p = makePage({ grouped: true });
        p.search('hakam');
        assert.equal(p.count.textContent, '(2/4)');
        p.win.clearFilter();
        assert.equal(p.count.textContent, '(4)');
    });
});

describe('C17: the On-Call filter and the lazy window (more than 50 rows)', () => {
    it('a search lifts the lazy window: matching rows past row 50 are shown, and no "N more rows" row is displayed', () => {
        const p = makePage({ types: 80 });
        assert.equal(p.shown().length, 50);
        assert.equal(p.chrome().length, 2, 'sentinel + "N more rows" row');
        p.search('hakam');
        assert.equal(p.shown().length, 40, 'every second row of 80');
        assert.ok(p.shown().includes('dutytype-78'));
        for (const row of p.chrome()) assert.equal(row.style.display, 'none');
        assert.equal(p.lazy().length, 30, 'the loader\'s own state is untouched by a search');
    });

    it('the loader firing during a search reveals no row that does not match', () => {
        const p = makePage({ types: 80 });
        p.search('hakam');
        p.scroll();
        assert.equal(p.shown().length, 40);
        assert.ok(p.shown().every((id) => parseInt(id.slice('dutytype-'.length), 10) % 2 === 0));
    });

    it('an empty search and Clear bring back exactly the lazy window (rows not reached stay pending, the loader row is back)', () => {
        const p = makePage({ types: 80 });
        const before = p.shown();
        p.search('hakam');
        p.search('');
        assert.deepEqual(p.shown(), before);
        for (const row of p.chrome()) assert.notEqual(row.style.display, 'none');
        p.search('lead');
        p.win.clearFilter();
        assert.deepEqual(p.shown(), before);
        for (const row of p.chrome()) assert.notEqual(row.style.display, 'none');
    });

    it('without a search a lazy-pending row is never shown by the filter (Apply with an empty box)', () => {
        const p = makePage({ types: 80 });
        p.win.applyFilter();
        assert.equal(p.shown().length, 50);
        p.scroll();
        assert.equal(p.shown().length, 70, 'the loader still reveals in batches of 20');
    });
});

describe('C17: one copy of the rule', () => {
    it('the page\'s filter block sets no row display of its own', () => {
        const source = pageFilterSource();
        assert.ok(source.includes('CalendarRowVisibility.setFilter('));
        assert.ok(source.includes('CalendarRowVisibility.applyAll('));
        assert.ok(source.includes('CalendarRowVisibility.updateCounts('));
        assert.ok(!/row\.style\.display/.test(source), 'the inline copy of the rule is back');
        assert.ok(!source.includes("querySelectorAll('[data-row-id]')"), 'the selector that also matched day cells is back');
    });
});

describe('C17: an in-place grid refresh keeps the search in force', () => {
    it('after calendar:grid-refreshed the rows follow the search again, even though opening the dialog emptied the box', () => {
        const p = makePage();
        p.search('hakam');
        p.win.openFilterModal();
        assert.equal(p.input.value, '', 'opening the dialog empties the box (as before)');
        // What a swap does: every row comes back displayed.
        for (const row of p.rows) row.style.display = '';
        for (const l of p.doc.listeners.slice()) if (l.type === 'calendar:grid-refreshed') l.fn.call(p.doc, { type: 'calendar:grid-refreshed' });
        assert.deepEqual(p.shown(), ['dutytype-0', 'dutytype-2']);
        assert.equal(p.modal.classList.contains('is-open'), true, 'a refresh does not close the dialog the user has open');
    });
});
