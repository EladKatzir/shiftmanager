'use strict';
/**
 * PT-01 (playtest O2 / O7, always on, no feature switch): the lazy loader's helper rows span the table's REAL column count.
 *
 * Before: calendar-lazy-rows.js wrote `colspan="100"` into the sentinel row and the "N more rows" row. Under
 * `.excel-calendar--resizable .excel-calendar__table { table-layout: fixed }` a cell that spans 100 columns makes the browser
 * create 100 columns, and the width the real <col>s do not use goes to the 91 phantom ones (a 9-column grid: <col> sum 966 px
 * of 1578 px, an empty band beside the calendar). Now both rows take tableColumnCount(table): the number of <col>s of the
 * <colgroup> (a <col span> counts span columns), else the sum of the colspans of the first <thead> row, else 1.
 *
 * The REAL calendar-lazy-rows.js runs in the fake page (pattern of chores-filter.test.js).
 *
 * Run (Node 22, no packages):   node --test tests/js/lazy-rows-colspan.test.js
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node, PageElement } = require('./helpers/page_dom.js');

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

/**
 * A calendar table. `cols`: how many <col> the <colgroup> holds (0 = no <colgroup>); `headerSpans`: the colspan of each <th> of
 * the header row (null = no <thead>); `rowCount` body rows. The grid is 1 label column + 7 day columns + 1 total column = 9.
 */
function makeTable(doc, options) {
    const o = Object.assign({ cols: 9, colSpanAttr: null, headerSpans: [1, 1, 1, 1, 1, 1, 1, 1, 1], rowCount: 60 }, options || {});
    const children = [];
    if (o.cols > 0) {
        const cols = [];
        for (let i = 0; i < o.cols; i++) {
            const attrs = { class: 'excel-calendar__col', 'data-col-key': 'c' + i };
            if (o.colSpanAttr && o.colSpanAttr[i]) attrs.span = String(o.colSpanAttr[i]);
            cols.push(node(doc, 'col', attrs));
        }
        children.push(node(doc, 'colgroup', {}, cols));
    }
    if (o.headerSpans) {
        const ths = o.headerSpans.map((s, i) => node(doc, 'th', s === 1 ? { scope: 'col' } : { scope: 'col', colspan: String(s) }));
        children.push(node(doc, 'thead', { class: 'excel-calendar__header' }, [node(doc, 'tr', {}, ths)]));
    }
    const tbody = node(doc, 'tbody', {}, []);
    const rows = [];
    for (let i = 0; i < o.rowCount; i++) {
        const row = node(doc, 'tr', { 'data-row-id': 'user-' + i }, [node(doc, 'td', { class: 'excel-calendar__row-label' })]);
        rows.push(row);
        tbody.appendChild(row);
    }
    children.push(tbody);
    const table = node(doc, 'table', { class: 'excel-calendar__table' }, children);
    return { table, tbody, rows };
}

function makePage(options) {
    const page = createPage({ touch: false, pathname: '/Calendar/Shifts' });
    page.win.Logger = { log() { } };
    // The sentinel only exists while the loader waits for a scroll: an IntersectionObserver that never fires.
    page.win.IntersectionObserver = function () { return { observe() { }, unobserve() { }, disconnect() { } }; };
    const grid = makeTable(page.doc, options);
    page.doc.body.appendChild(node(page.doc, 'div', { class: 'excel-calendar excel-calendar--resizable' }, [grid.table]));
    loadScripts(page, ['calendar-lazy-rows.js']);
    domContentLoaded(page);
    return Object.assign(page, grid, {
        sentinel: () => grid.tbody.children.filter((r) => /calendar-lazy-sentinel/.test(r.className)),
        loading: () => grid.tbody.children.filter((r) => /calendar-lazy-loading/.test(r.className))
    });
}

/** The colspan the sentinel's cell was written with (the sentinel's cell is set as markup). */
function sentinelColspan(row) {
    const m = /<td[^>]*\scolspan="(\d+)"/.exec(row.innerHTML || '');
    assert.ok(m, 'the sentinel row holds no <td colspan="..."> markup: ' + row.innerHTML);
    return m[1];
}

/** The colspan of the "N more rows" row's cell. */
function loadingColspan(row) {
    const cells = row.children.filter((c) => c.tagName === 'TD');
    assert.equal(cells.length, 1, 'the loading row has exactly one cell');
    return cells[0].getAttribute('colspan');
}

describe('PT-01: the lazy-loader helper rows span exactly the table columns', () => {
    it('sentinel and loading cell span exactly the table columns (9 cols, 60 rows)', () => {
        const p = makePage({ cols: 9, rowCount: 60 });
        assert.equal(p.sentinel().length, 1, 'one sentinel row');
        assert.equal(p.loading().length, 1, 'one "N more rows" row');
        assert.equal(sentinelColspan(p.sentinel()[0]), '9');
        assert.equal(loadingColspan(p.loading()[0]), '9');
    });

    it('no colgroup: the header cells with colspan 2+1+1 give 4', () => {
        const p = makePage({ cols: 0, headerSpans: [2, 1, 1], rowCount: 60 });
        assert.equal(sentinelColspan(p.sentinel()[0]), '4');
        assert.equal(loadingColspan(p.loading()[0]), '4');
    });

    it('neither a colgroup nor a header row: one column (never 0, never the old 100)', () => {
        const p = makePage({ cols: 0, headerSpans: null, rowCount: 60 });
        assert.equal(sentinelColspan(p.sentinel()[0]), '1');
        assert.equal(loadingColspan(p.loading()[0]), '1');
    });

    it('a <col span="3"> counts three columns (8 <col> elements, one of them spanning 3 = 10)', () => {
        const p = makePage({ cols: 8, colSpanAttr: { 2: 3 }, headerSpans: null, rowCount: 60 });
        assert.equal(sentinelColspan(p.sentinel()[0]), '10');
        assert.equal(loadingColspan(p.loading()[0]), '10');
    });

    it('the colgroup wins over the header row (a header that disagrees does not change the count)', () => {
        const p = makePage({ cols: 7, headerSpans: [1, 1, 1], rowCount: 60 });
        assert.equal(sentinelColspan(p.sentinel()[0]), '7');
        assert.equal(loadingColspan(p.loading()[0]), '7');
    });

    it('50 rows or fewer: no helper rows at all (unchanged behaviour)', () => {
        const p = makePage({ cols: 9, rowCount: 50 });
        assert.equal(p.sentinel().length, 0);
        assert.equal(p.loading().length, 0);
        assert.equal(p.rows.filter((r) => r.classList.contains('calendar-lazy-hidden')).length, 0);
    });

    it('more than 50 rows: the rows past the window are still lazy-hidden and the "N more rows" text is unchanged', () => {
        const p = makePage({ cols: 9, rowCount: 60 });
        assert.equal(p.rows.filter((r) => r.classList.contains('calendar-lazy-hidden')).length, 10);
        assert.equal(p.loading()[0].textContent, '10 more rows...');
    });

    it('the column count is exposed read-only as CalendarRowVisibility.columnCount(table)', () => {
        const p = makePage({ cols: 9, rowCount: 10 });
        assert.equal(typeof p.win.CalendarRowVisibility.columnCount, 'function');
        assert.equal(p.win.CalendarRowVisibility.columnCount(p.table), 9);
    });

    it('an in-place refresh (calendar:grid-refreshed) writes the helper rows of the swapped-in grid with ITS column count', () => {
        const p = makePage({ cols: 9, rowCount: 60 });
        const host = p.table.parentNode;
        host.removeChild(p.table);
        const fresh = makeTable(p.doc, { cols: 5, rowCount: 60 });
        host.appendChild(fresh.table);
        for (const l of p.doc.listeners.slice()) if (l.type === 'calendar:grid-refreshed') l.fn.call(p.doc, { type: 'calendar:grid-refreshed' });
        const sentinel = fresh.tbody.children.filter((r) => /calendar-lazy-sentinel/.test(r.className));
        const loading = fresh.tbody.children.filter((r) => /calendar-lazy-loading/.test(r.className));
        assert.equal(sentinel.length, 1);
        assert.equal(sentinelColspan(sentinel[0]), '5');
        assert.equal(loadingColspan(loading[0]), '5');
    });
});
