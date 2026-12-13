'use strict';
/**
 * CH-01 / C17 (always on, no feature switch): the Chores search filter uses the ONE row-visibility rule of UD-05.
 *
 * Before: Chores.cshtml's inline applyFilter() set the display of everything that carries data-row-id from the search text
 * alone. So a search showed rows the lazy loader had not reached without telling the loader (it then re-revealed rows that do
 * not match), left the "N more rows" row in place, and - because every day cell carries data-row-id too - hid the day cells of
 * the very rows it had found.
 * Now it hands the search text to window.CalendarRowVisibility (calendar-lazy-rows.js): a data row is shown only when it
 * matches the search AND its group is not collapsed AND the loader has reached it; a search lifts the lazy window; the group
 * header shows "(matches/total)" (R96).
 *
 * The REAL calendar-lazy-rows.js and the REAL filter functions of Pages/Calendar/Chores.cshtml (cut out of the page's inline
 * script: they hold no Razor) run in the fake page.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createPage, loadScripts, domContentLoaded, node, PageElement } = require('./helpers/page_dom.js');

const CHORES_PAGE = path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'Chores.cshtml');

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
    const text = fs.readFileSync(CHORES_PAGE, 'utf8');
    const start = text.indexOf('// Filter modal');
    const end = text.indexOf('// --- Draft Mode (Spec C)');
    assert.ok(start > 0 && end > start, 'the filter block of Chores.cshtml was not found');
    const source = text.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the filter block must hold no Razor expression (it is run as plain script here)');
    return source;
}

/**
 * A Chores grid: group A (category) with `a` rows, group B with `b` rows; names "Dana 0", "Omer 1", ... alternate so that a
 * search for "dana" matches every other row. One chore chip (assignment name "Kitchen") sits on row 3 of group A.
 */
function makePage(options) {
    const o = Object.assign({ a: 6, b: 4, observer: true }, options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/Chores' });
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
    const headers = {};
    const counts = {};
    const group = (id, size, offset) => {
        const count = node(doc, 'span', { class: 'excel-calendar__group-count', 'data-group-total': String(size) });
        count.textContent = '(' + size + ')';
        counts[id] = count;
        headers[id] = node(doc, 'tr', { class: 'excel-calendar__group-header', 'data-group-id': id }, [node(doc, 'td', {}, [count])]);
        tbody.appendChild(headers[id]);
        for (let i = 0; i < size; i++) {
            const n = offset + i;
            const label = node(doc, 'td', { class: 'excel-calendar__row-label' });
            label.textContent = (n % 2 === 0 ? 'Dana ' : 'Omer ') + n;
            const cellChildren = [];
            if (id === 'chorecategory-1' && i === 3) {
                const name = node(doc, 'span', { class: 'excel-calendar__assignment-name' });
                name.textContent = 'Kitchen';
                cellChildren.push(name);
            }
            // Every day cell carries data-row-id too (the grid resolves interactions from the cell).
            const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-row-id': 'user-' + n, 'data-date': '2026-12-21' }, cellChildren);
            const row = node(doc, 'tr', { 'data-row-id': 'user-' + n, 'data-group-id': id }, [label, cell]);
            row.cell = cell;
            rows.push(row);
            tbody.appendChild(row);
        }
    };
    group('chorecategory-1', o.a, 0);
    group('company-2', o.b, o.a);
    doc.body.appendChild(node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'chores' },
        [node(doc, 'table', { class: 'excel-calendar__table' }, [tbody])]));
    const input = node(doc, 'input', { id: 'filterSearchInput', type: 'text' });
    input.value = '';
    const modal = node(doc, 'div', { id: 'filterModal', class: 'cal-filter-modal is-open' }, [input]);
    doc.body.appendChild(modal);

    loadScripts(page, ['calendar-lazy-rows.js']);
    vm.runInContext(pageFilterSource(), page.win, { filename: 'Chores.cshtml (filter block)' });
    domContentLoaded(page);

    const shown = () => rows.filter((r) => r.style.display !== 'none').map((r) => r.getAttribute('data-row-id'));
    return Object.assign(page, {
        rows, headers, counts, input, modal, observers, tbody, shown,
        lazy: () => rows.filter((r) => r.classList.contains('calendar-lazy-hidden')).map((r) => r.getAttribute('data-row-id')),
        chrome: () => tbody.children.filter((r) => /calendar-lazy-(sentinel|loading)/.test(r.className)),
        search(text) { input.value = text; page.win.applyFilter(); },
        /** The loader's sentinel scrolled into view: one batch. */
        scroll() { for (const ob of observers.slice()) if (ob.observed) ob.callback([{ isIntersecting: true }]); }
    });
}

describe('C17: the Chores filter asks the one row-visibility rule', () => {
    it('a search shows exactly the rows whose label matches, and the day cells of a shown row are not hidden', () => {
        const p = makePage();
        p.search('  DANA ');
        assert.deepEqual(p.shown(), ['user-0', 'user-2', 'user-4', 'user-6', 'user-8']);
        for (const row of p.rows) {
            assert.notEqual(row.cell.style.display, 'none', 'a day cell of ' + row.getAttribute('data-row-id') + ' was hidden by the filter');
        }
        assert.equal(p.modal.classList.contains('is-open'), false, 'Apply closes the filter dialog, as before');
    });

    it('a search also matches the chore names on a row', () => {
        const p = makePage();
        p.search('kitchen');
        assert.deepEqual(p.shown(), ['user-3']);
    });

    it('R96: a group header shows (matches/total) while a search narrows it and (total) when every row matches', () => {
        const p = makePage();
        p.search('dana');
        assert.equal(p.counts['chorecategory-1'].textContent, '(3/6)');
        assert.equal(p.counts['company-2'].textContent, '(2/4)');
        p.search('zzz');
        assert.equal(p.counts['chorecategory-1'].textContent, '(0/6)');
        p.search('');
        assert.equal(p.counts['chorecategory-1'].textContent, '(6)');
        assert.equal(p.counts['company-2'].textContent, '(4)');
    });

    it('a collapsed group stays collapsed under a search and after Clear; its header count still shows the matches', () => {
        const p = makePage();
        p.headers['company-2'].className += ' is-collapsed';
        p.search('dana');
        assert.deepEqual(p.shown(), ['user-0', 'user-2', 'user-4']);
        assert.equal(p.counts['company-2'].textContent, '(2/4)');
        p.win.clearFilter();
        assert.equal(p.input.value, '');
        assert.deepEqual(p.shown(), ['user-0', 'user-1', 'user-2', 'user-3', 'user-4', 'user-5']);
    });

    it('Clear empties the box, shows every row again and restores the counts', () => {
        const p = makePage();
        p.search('omer');
        assert.equal(p.shown().length, 5);
        p.win.clearFilter();
        assert.equal(p.input.value, '');
        assert.equal(p.shown().length, 10);
        assert.equal(p.counts['chorecategory-1'].textContent, '(6)');
    });
});

describe('C17: the Chores filter and the lazy window (more than 50 rows)', () => {
    it('before any search the loader hides the rows past row 50 and announces them', () => {
        const p = makePage({ a: 40, b: 40 });
        assert.equal(p.shown().length, 50);
        assert.equal(p.lazy().length, 30);
        assert.equal(p.chrome().length, 2, 'sentinel + "N more rows" row');
    });

    it('a search lifts the lazy window: matching rows past row 50 are shown, and no "N more rows" row is displayed', () => {
        const p = makePage({ a: 40, b: 40 });
        p.search('dana');
        assert.equal(p.shown().length, 40, 'every second row of 80');
        assert.ok(p.shown().includes('user-78'));
        for (const row of p.chrome()) assert.equal(row.style.display, 'none');
        assert.equal(p.lazy().length, 30, 'the loader\'s own state is untouched by a search');
    });

    it('the loader firing during a search reveals no row that does not match', () => {
        const p = makePage({ a: 40, b: 40 });
        p.search('dana');
        p.scroll();
        assert.equal(p.shown().length, 40);
        assert.ok(p.shown().every((id) => parseInt(id.slice(5), 10) % 2 === 0));
    });

    it('an empty search and Clear bring back exactly the lazy window (rows not reached stay pending, the loader row is back)', () => {
        const p = makePage({ a: 40, b: 40 });
        const before = p.shown();
        p.search('dana');
        p.search('');
        assert.deepEqual(p.shown(), before);
        for (const row of p.chrome()) assert.notEqual(row.style.display, 'none');
        p.search('omer');
        p.win.clearFilter();
        assert.deepEqual(p.shown(), before);
        for (const row of p.chrome()) assert.notEqual(row.style.display, 'none');
    });

    it('without a search a lazy-pending row is never shown by the filter (Apply with an empty box)', () => {
        const p = makePage({ a: 40, b: 40 });
        p.win.applyFilter();
        assert.equal(p.shown().length, 50);
        p.scroll();
        assert.equal(p.shown().length, 70, 'the loader still reveals in batches of 20');
    });

    it('R96 counts ignore the lazy window: a group past row 50 counts its matches', () => {
        const p = makePage({ a: 40, b: 40 });
        p.search('dana');
        assert.equal(p.counts['company-2'].textContent, '(20/40)');
    });
});

describe('C17: one copy of the rule', () => {
    it('the page\'s filter block sets no row display of its own', () => {
        const source = pageFilterSource();
        assert.ok(source.includes('CalendarRowVisibility.setFilter('));
        assert.ok(source.includes('CalendarRowVisibility.applyAll('));
        assert.ok(!/row\.style\.display/.test(source), 'the inline copy of the rule is back');
        assert.ok(!source.includes("querySelectorAll('[data-row-id]')"), 'the selector that also matched day cells is back');
    });

    it('Shifts\' window.updateGroupCounts and the Chores filter share the count rule (CalendarRowVisibility.updateCounts)', () => {
        const groups = fs.readFileSync(path.join(__dirname, '..', '..', 'wwwroot', 'js', 'excel-calendar-groups.js'), 'utf8');
        assert.ok(groups.includes('CalendarRowVisibility.updateCounts('));
        const p = makePage();
        assert.equal(typeof p.win.CalendarRowVisibility.updateCounts, 'function');
    });
});

describe('C17: an in-place grid refresh keeps the search in force', () => {
    it('after calendar:grid-refreshed the rows follow the search again, even though opening the dialog emptied the box', () => {
        const p = makePage();
        p.search('dana');
        p.win.openFilterModal();
        assert.equal(p.input.value, '', 'opening the dialog empties the box (as before)');
        // What a swap does: every row comes back displayed.
        for (const row of p.rows) row.style.display = '';
        for (const l of p.doc.listeners.slice()) if (l.type === 'calendar:grid-refreshed') l.fn.call(p.doc, { type: 'calendar:grid-refreshed' });
        assert.deepEqual(p.shown(), ['user-0', 'user-2', 'user-4', 'user-6', 'user-8']);
        assert.equal(p.counts['chorecategory-1'].textContent, '(3/6)');
        assert.equal(p.modal.classList.contains('is-open'), true, 'a refresh does not close the dialog the user has open');
    });
});
