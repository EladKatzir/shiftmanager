'use strict';
/**
 * PT-04 fix round 2, F-A (controller decision D23): the row-reorder script sends the page's default order with every save.
 *
 * calendar-row-reorder.js posts the rows that are in the DOM. With Just mine, a calendar tab or a hidden shift type that is a subset of the
 * calendar, so on a user's FIRST save (nothing stored yet) the rows the view hides got no stored position and fell to the end on the next
 * render. The grid root now carries the FULL default order of every namespace (data-reorder-defaults, a JSON object: group id -> row ids,
 * "" = the category order, or the rows of a grid without groups) when its page shows fewer rows than the calendar has; postOrder sends the
 * entry of the namespace it saves as `defaultOrder`, and the server seeds the merge with it while nothing is stored. Without the attribute
 * (a full view, an old page) the request is what it was: no `defaultOrder` key at all.
 *
 * The REAL calendar-row-reorder.js runs in a vm context over the small fake DOM (tests/js/fake-dom.js): the keyboard path (Alt+Arrow on a
 * grip) and the drag-and-drop path both end in the same postOrder.
 *
 * Run (Node 22, no packages):   node --test tests/js/row-reorder-default-order.test.js
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { FakeDocument, FakeEvent } = require('./fake-dom');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const SOURCE = fs.readFileSync(path.join(JS_DIR, 'calendar-row-reorder.js'), 'utf8');

function el(doc, tag, attrs, children) {
    const e = doc.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) e.setAttribute(k, v);
    for (const c of children || []) e.appendChild(c);
    return e;
}

/** A data row: <tr data-row-id data-group-id><td class="excel-calendar__row-label"></td></tr> (the script adds the grip itself). */
function row(doc, id, group) {
    const attrs = { 'data-row-id': id };
    if (group !== undefined) attrs['data-group-id'] = group;
    return el(doc, 'tr', attrs, [el(doc, 'td', { class: 'excel-calendar__row-label' })]);
}

/** A group header with its grip (the server renders the category grip). */
function header(doc, group) {
    return el(doc, 'tr', { class: 'excel-calendar__group-header', 'data-group-id': group }, [
        el(doc, 'td', {}, [el(doc, 'span', { class: 'excel-calendar__group-grip' })])
    ]);
}

/**
 * Boots the script over a grid. `trs`: the body rows in order. `defaults`: the data-reorder-defaults attribute value (a string; undefined
 * = the attribute is absent). Returns the document, the tbody and the requests the script made.
 */
function boot(trs, defaults) {
    const doc = new FakeDocument();
    const tbody = el(doc, 'tbody', {}, trs(doc));
    const attrs = { class: 'excel-calendar', 'data-reorder-context': 'shifts:1:2:shift' };
    if (defaults !== undefined) attrs['data-reorder-defaults'] = defaults;
    const grid = el(doc, 'div', attrs, [el(doc, 'table', {}, [tbody])]);
    doc.body.appendChild(grid);
    const requests = [];
    const win = {
        fetch: undefined,
        showToast() { },
        AppLocalizer: {}
    };
    const sandbox = {
        document: doc,
        window: win,
        console,
        fetch: (url, init) => { requests.push({ url, init, body: JSON.parse(init.body) }); return Promise.resolve({ ok: true }); }
    };
    win.document = doc;
    vm.createContext(sandbox);
    vm.runInContext(SOURCE, sandbox, { filename: 'calendar-row-reorder.js' });
    return { doc, grid, tbody, requests };
}

const gripOf = (tr) => tr.querySelector('.excel-calendar__row-grip');
const altArrow = (doc, grip, key) => grip.dispatch(new FakeEvent('keydown', { key, altKey: true }));
const ids = (tbody, selector) => tbody.querySelectorAll(selector).map((t) => t.getAttribute('data-row-id') || t.getAttribute('data-group-id'));

/** The browser repro of the lane-3 check: category-2 = 61, 62, 60 by default; Just mine hides 62. */
const PARTIAL_DEFAULTS = JSON.stringify({ '': ['category-1', 'category-2'], 'category-2': ['shift-61', 'shift-62', 'shift-60'] });
const partialRows = (doc) => [header(doc, 'category-2'), row(doc, 'shift-61', 'category-2'), row(doc, 'shift-60', 'category-2')];

describe('PT-04 F-A: the row-reorder script sends the default order of the namespace it saves', () => {
    it('Alt+ArrowUp on a row of a partial view posts the group\'s full default order next to the visible rows', () => {
        const p = boot(partialRows, PARTIAL_DEFAULTS);
        const tr60 = p.tbody.querySelector('tr[data-row-id="shift-60"]');

        altArrow(p.doc, gripOf(tr60), 'ArrowUp');

        assert.equal(p.requests.length, 1, 'one save');
        const body = p.requests[0].body;
        assert.equal(body.contextKey, 'shifts:1:2:shift');
        assert.equal(body.groupId, 'category-2');
        assert.deepEqual(body.itemIds, ['shift-60', 'shift-61'], 'the visible rows, in their new order');
        assert.deepEqual(body.defaultOrder, ['shift-61', 'shift-62', 'shift-60'], 'and the group\'s whole default order, hidden shift-62 included');
    });

    it('a drop on a row of a partial view posts it too (the drag-and-drop path)', () => {
        const p = boot(partialRows, PARTIAL_DEFAULTS);
        const tr60 = p.tbody.querySelector('tr[data-row-id="shift-60"]');
        const tr61 = p.tbody.querySelector('tr[data-row-id="shift-61"]');
        const dataTransfer = { setData() { } };

        p.grid.dispatch(new FakeEvent('dragstart', { target: gripOf(tr60), dataTransfer }));
        p.tbody.insertBefore(tr60, tr61); // the drag moved it above shift-61
        p.grid.dispatch(new FakeEvent('drop', { target: tr61, dataTransfer }));

        assert.equal(p.requests.length, 1);
        assert.deepEqual(p.requests[0].body.itemIds, ['shift-60', 'shift-61']);
        assert.deepEqual(p.requests[0].body.defaultOrder, ['shift-61', 'shift-62', 'shift-60']);
    });

    it('a category move posts the category-namespace default order (the "" entry)', () => {
        const p = boot((doc) => [
            header(doc, 'category-1'), row(doc, 'shift-1', 'category-1'),
            header(doc, 'category-other'), row(doc, 'shift-9', 'category-other')
        ], JSON.stringify({ '': ['category-1', 'category-2', 'category-other'] }));
        const grip = p.tbody.querySelectorAll('.excel-calendar__group-grip')[1]; // category-other's grip

        altArrow(p.doc, grip, 'ArrowUp');

        assert.equal(p.requests.length, 1);
        assert.equal(p.requests[0].body.groupId, '');
        assert.deepEqual(p.requests[0].body.itemIds, ['category-other', 'category-1']);
        assert.deepEqual(p.requests[0].body.defaultOrder, ['category-1', 'category-2', 'category-other']);
    });

    it('a grid without groups saves its rows under "" and sends the "" entry', () => {
        // _CalendarRow.cshtml always writes data-group-id (empty for a row with no group)
        const p = boot((doc) => [row(doc, 'shift-1', ''), row(doc, 'shift-3', '')], JSON.stringify({ '': ['shift-1', 'shift-2', 'shift-3'] }));
        const tr3 = p.tbody.querySelector('tr[data-row-id="shift-3"]');

        altArrow(p.doc, gripOf(tr3), 'ArrowUp');

        assert.equal(p.requests[0].body.groupId, '');
        assert.deepEqual(p.requests[0].body.itemIds, ['shift-3', 'shift-1']);
        assert.deepEqual(p.requests[0].body.defaultOrder, ['shift-1', 'shift-2', 'shift-3']);
    });

    it('a page that publishes nothing (a full view) sends no defaultOrder key: the request is what it was', () => {
        const p = boot(partialRows, undefined);

        altArrow(p.doc, gripOf(p.tbody.querySelector('tr[data-row-id="shift-60"]')), 'ArrowUp');

        assert.equal(p.requests.length, 1);
        assert.equal('defaultOrder' in p.requests[0].body, false);
        assert.deepEqual(p.requests[0].body.itemIds, ['shift-60', 'shift-61']);
    });

    it('a published order with no entry for the saved group sends no defaultOrder', () => {
        const p = boot(partialRows, JSON.stringify({ 'category-9': ['x', 'y'] }));

        altArrow(p.doc, gripOf(p.tbody.querySelector('tr[data-row-id="shift-60"]')), 'ArrowUp');

        assert.equal(p.requests.length, 1);
        assert.equal('defaultOrder' in p.requests[0].body, false);
    });

    it('an unreadable attribute never blocks the save: the request goes out without defaultOrder', () => {
        for (const broken of ['{not json', '[1,2', '"text"', 'null', '{"category-2":"shift-61"}']) {
            const p = boot(partialRows, broken);
            assert.doesNotThrow(() => altArrow(p.doc, gripOf(p.tbody.querySelector('tr[data-row-id="shift-60"]')), 'ArrowUp'), broken);
            assert.equal(p.requests.length, 1, 'the save is still made for ' + broken);
            assert.equal('defaultOrder' in p.requests[0].body, false, 'no defaultOrder for ' + broken);
        }
    });

    it('the order the DOM is left in is unchanged by this: the moved row is above its neighbour', () => {
        const p = boot(partialRows, PARTIAL_DEFAULTS);

        altArrow(p.doc, gripOf(p.tbody.querySelector('tr[data-row-id="shift-60"]')), 'ArrowUp');

        assert.deepEqual(ids(p.tbody, 'tr[data-row-id]'), ['shift-60', 'shift-61']);
    });
});
