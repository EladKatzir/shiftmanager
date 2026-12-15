'use strict';
/**
 * PT-32 follow-up, F-B (lane-3 browser check): the corner cell of the calendar grid ("People ▾" / "Shifts ▾") looked clickable on Overview
 * and Team - a pointer cursor and the ▾ caret (calendar.css draws both on every corner) - but those two pages have no filter dialog, so a
 * click did nothing. The clickable look belongs only where a filter exists (Shifts, Chores, On-Call).
 *
 * The rule lives where PT-32 put the corner behaviour: calendar-lazy-rows.js, loaded by every calendar, which already knows whether the
 * page defines window.openFilterModal. A page that defines none gets data-filter-none="1" on its corner (and on the corner of a grid an
 * in-place refresh swaps in); site.css turns that attribute into the plain look (cursor, no caret). The markup the server writes does not
 * change, so every switch-off byte pin is untouched. A corner that can open the filter is never marked; neither is one Shifts wired itself
 * (data-filter-wired="1"; Shifts defines window.openFilterModal too).
 *
 * The REAL calendar-lazy-rows.js runs in the fake page (tests/js/helpers/page_dom.js).
 *
 * Run (Node 22, no packages):   node --test tests/js/corner-no-filter-affordance.test.js
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

/** A grid head: the corner with its visible mode token (and the chevron inside it) and one day header. */
function makeGrid(doc) {
    const chevron = node(doc, 'span', { class: 'excel-calendar__mode-chevron' });
    const token = node(doc, 'span', { class: 'excel-calendar__mode-token' }, [chevron]);
    const corner = node(doc, 'th', { class: 'excel-calendar__corner', scope: 'col', 'data-mode': 'users' }, [token]);
    const day = node(doc, 'th', { class: 'excel-calendar__header-day', scope: 'col', 'data-date': '2026-12-13' });
    const thead = node(doc, 'thead', { class: 'excel-calendar__header' }, [node(doc, 'tr', {}, [corner, day])]);
    const table = node(doc, 'table', { class: 'excel-calendar__table' }, [thead, node(doc, 'tbody', {}, [])]);
    const root = node(doc, 'div', { class: 'excel-calendar' }, [table]);
    return { root, table, corner, chevron };
}

/**
 * A page with a grid. `hasFilter`: the page defines window.openFilterModal (Shifts, Chores, On-Call) or not (Team, Overview).
 * `prewire` marks the corner the way Shifts' own wiring does.
 */
function makePage(hasFilter, options) {
    const o = Object.assign({ prewire: false }, options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/Team' });
    const { doc, win } = page;
    win.Logger = { log() { } };
    const grid = makeGrid(doc);
    doc.body.appendChild(grid.root);
    if (o.prewire) grid.corner.setAttribute('data-filter-wired', '1');
    if (hasFilter) win.openFilterModal = () => { };
    loadScripts(page, ['calendar-lazy-rows.js']);
    domContentLoaded(page);
    return Object.assign(page, grid);
}

/** The page's in-place refresh: the grid is replaced by a freshly rendered one and the refresh event fires. */
function refresh(p) {
    const host = p.table.parentNode;
    host.removeChild(p.table);
    const fresh = makeGrid(p.doc);
    host.appendChild(fresh.table);
    for (const l of p.doc.listeners.slice()) if (l.type === 'calendar:grid-refreshed') l.fn.call(p.doc, { type: 'calendar:grid-refreshed' });
    return fresh;
}

describe('PT-32 F-B: the corner looks clickable only where there is a filter to open', () => {
    it('a page without a filter dialog (Team, Overview) marks its corner data-filter-none="1"', () => {
        const p = makePage(false);
        assert.equal(p.corner.getAttribute('data-filter-none'), '1');
        assert.equal(p.corner.getAttribute('role'), null, 'and it stays a plain cell: not a button');
        assert.equal(p.corner.getAttribute('tabindex'), null);
    });

    it('a page with a filter dialog (Shifts, Chores, On-Call) leaves its corner unmarked: pointer and caret stay', () => {
        const p = makePage(true);
        assert.equal(p.corner.hasAttribute('data-filter-none'), false);
        assert.equal(p.corner.getAttribute('role'), 'button', 'it is the keyboard button PT-32 made it');
    });

    it('a corner Shifts wired itself (data-filter-wired="1") is not marked', () => {
        const p = makePage(true, { prewire: true });
        assert.equal(p.corner.hasAttribute('data-filter-none'), false);
    });

    it('the grid an in-place refresh swaps in is marked too (Team / Overview refresh their grid)', () => {
        const p = makePage(false);
        const fresh = refresh(p);
        assert.equal(fresh.corner.getAttribute('data-filter-none'), '1');
    });

    it('the grid an in-place refresh swaps in stays unmarked on a page that has a filter', () => {
        const p = makePage(true);
        const fresh = refresh(p);
        assert.equal(fresh.corner.hasAttribute('data-filter-none'), false);
        assert.equal(fresh.corner.getAttribute('role'), 'button');
    });

    it('the mark is only set on the corner, not on another header cell', () => {
        const p = makePage(false);
        const day = p.doc.querySelector('.excel-calendar__header-day');
        assert.equal(day.hasAttribute('data-filter-none'), false);
    });

    it('a page that defines its filter dialog later than the first marking is corrected by the next refresh', () => {
        const p = makePage(false);
        assert.equal(p.corner.getAttribute('data-filter-none'), '1');
        p.win.openFilterModal = () => { };
        const fresh = refresh(p);
        assert.equal(fresh.corner.hasAttribute('data-filter-none'), false, 'the mark follows what the page can do now');
        assert.equal(fresh.corner.getAttribute('role'), 'button');
    });

    it('a click on a marked corner still does nothing (no error, no dialog)', () => {
        const p = makePage(false);
        assert.doesNotThrow(() => p.doc.dispatch('click', p.corner));
        assert.doesNotThrow(() => p.doc.dispatch('keydown', p.corner, { key: 'Enter' }));
    });
});
