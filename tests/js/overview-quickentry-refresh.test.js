'use strict';
/**
 * OV-02 (switch on): an in-place grid swap under an open Quick Entry input on the Overview.
 *
 * The edit guard treats a Quick Entry input as dirty only while it holds text, so with an EMPTY input open the refresh runs and the
 * whole .excel-calendar node is replaced: the input's cell is gone. calendar-quick-entry.js listens for `calendar:grid-refreshed`
 * (handleGridRefreshed): an input whose cell no longer exists is closed (nothing to lose - it was empty), Quick Entry itself stays
 * on, its observer is re-pointed at the fresh grid, and the next click or Enter opens a new input on the fresh cell. The same
 * path serves Shifts and Chores today (calendar-inline-edit.js dispatches the event after every swap).
 *
 * The REAL calendar-quick-entry.js runs in the fake page (tests/js/helpers/page_dom.js) with the real edit guard of
 * calendar-annotations.js; the bottom sheet's cell reader, the observer and the network are stubs.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node, PageElement } = require('./helpers/page_dom.js');
const { loadCore } = require('./helpers');

// calendar-quick-entry.js removes its input with Element.remove(); the fake tree has removeChild only (test-local).
if (!PageElement.prototype.remove) {
    PageElement.prototype.remove = function () { if (this.parentNode) this.parentNode.removeChild(this); };
}
// ... and it reads the input's own value attribute through the property.
const ROW = 'user-51';
const DATE = '2026-12-21';

function makePage() {
    const page = createPage({ touch: false, pathname: '/Calendar/Overview' });
    const doc = page.doc;
    const win = page.win;
    doc.documentElement.setAttribute('data-calendar-modes', 'on');
    doc.body.appendChild(node(doc, 'div', {
        id: 'calendarModeSelector', 'data-scope': 'overview:1', 'data-calendar-key': 'overview:1', 'data-mode': 'quickEntry',
        'data-free-text-available': 'true', 'data-quick-entry-available': 'true', 'data-can-assign': 'false'
    }));

    const observed = [];
    win.MutationObserver = function MutationObserver(callback) {
        this.callback = callback;
        this.observe = (target) => { observed.push(target); };
        this.disconnect = () => { };
    };
    win.localStorage = { getItem: () => null, setItem() { } };
    win.matchMedia = (query) => ({ matches: /any-pointer:\s*fine/.test(query) });
    win.CalendarBottomSheet = {
        extractCellData: (cell) => ({ rowId: cell.getAttribute('data-row-id'), date: cell.getAttribute('data-date'), mode: 'user' })
    };
    // an empty answer for everything Quick Entry loads when an input opens
    win.fetch = () => Promise.resolve({ ok: true, status: 200, json: async () => ({ success: true, items: [] }), text: async () => '' });

    const guard = loadCore().createEditGuard({
        refresh() { }, reload() { }, setTimeout, clearTimeout, pollMs: 500, replayDelayMs: 300
    });
    win.CalendarEditGuard = guard;

    function buildGrid(id) {
        const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': DATE, 'data-row-id': ROW, tabindex: '0' }, []);
        const row = node(doc, 'tr', { 'data-row-id': ROW }, [cell]);
        const grid = node(doc, 'div', { class: 'excel-calendar', id }, [node(doc, 'table', {}, [node(doc, 'tbody', {}, [row])])]);
        return { grid, cell };
    }
    const first = buildGrid('grid-1');
    doc.body.appendChild(first.grid);

    loadScripts(page, ['calendar-quick-entry.js']);
    domContentLoaded(page);
    win.CalendarQuickEntry.setActive(true);      // what calendar-modes.js does for the Quick Entry mode

    return Object.assign(page, {
        guard, observed, first,
        input: () => doc.querySelector('.quick-entry-input'),
        /** The in-place swap of calendar-inline-edit.js: the grid node is replaced, then the event is dispatched. */
        swap() {
            const fresh = buildGrid('grid-2');
            first.grid.parentNode.appendChild(fresh.grid);
            first.grid.parentNode.removeChild(first.grid);
            doc.dispatch('calendar:grid-refreshed', fresh.grid, { detail: { grid: fresh.grid } });
            return fresh;
        }
    });
}

describe('OV-02: Quick Entry survives an in-place grid swap', () => {
    it('Quick Entry is on, an input opens on a cell and registers with the guard (dirty only while it holds text)', () => {
        const p = makePage();
        assert.equal(p.win.CalendarQuickEntry.isActive(), true);
        assert.equal(p.win.CalendarQuickEntry.activateCell(p.first.cell, { wantsSheet: false }), true);
        const input = p.input();
        assert.ok(input, 'the input is in the cell');
        assert.equal(p.guard.shouldDeferRefresh(), false, 'empty: the guard lets a refresh through');
        input.value = 'hello';
        assert.equal(p.guard.shouldDeferRefresh(), true, 'with text: the refresh waits');
    });

    it('an EMPTY input whose cell is swapped away is closed; Quick Entry stays on and re-opens on the fresh cell', () => {
        const p = makePage();
        p.win.CalendarQuickEntry.activateCell(p.first.cell, {});
        const orphan = p.input();
        assert.ok(orphan);
        const observedBefore = p.observed.length;

        const fresh = p.swap();

        assert.equal(orphan.parentNode, null, 'the input was taken out of the detached cell (closed), not left behind in it');
        orphan.value = 'typed into the old input';
        assert.equal(p.guard.shouldDeferRefresh(), false, 'the closed input left the guard: it can no longer hold a refresh back');
        assert.equal(p.input(), null);
        assert.equal(p.win.CalendarQuickEntry.isActive(), true, 'Quick Entry is still on');
        assert.equal(p.win.quickEntryActive, true);
        assert.ok(p.observed.length > observedBefore, 'the live-update observer was re-pointed at the fresh grid');
        assert.equal(p.observed[p.observed.length - 1], fresh.grid);

        assert.equal(p.win.CalendarQuickEntry.activateCell(fresh.cell, {}), true, 'the next Enter opens an input on the fresh cell');
        assert.ok(p.input());
        assert.equal(p.input().parentNode, fresh.cell);
    });

    it('a swap with no input open changes nothing but the observer', () => {
        const p = makePage();
        const fresh = p.swap();
        assert.equal(p.input(), null);
        assert.equal(p.win.CalendarQuickEntry.isActive(), true);
        assert.equal(p.observed[p.observed.length - 1], fresh.grid);
    });
});
