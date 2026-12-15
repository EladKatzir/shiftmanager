'use strict';
/**
 * PT-32 (sweep N8, always on, no feature switch): the corner cell of the calendar grid ("People ▾" / "Shifts ▾") opens the filter
 * dialog on Chores and On-Call too.
 *
 * Before: calendar.css draws the corner as a dropdown on every calendar (pointer cursor, the ▾ chevron turns primary on hover),
 * but only Shifts wired it (an inline wireFilterHeader in Pages/Calendar/Shifts.cshtml). On Chores and On-Call, which have the same
 * filter dialog (opened only from the toolbar button), a click on the corner did nothing.
 * Now calendar-lazy-rows.js (loaded by every calendar; it already hosts the row filter's rule) wires the corner for any page that
 * defines window.openFilterModal: one delegated click/keydown handler on the document (a grid swapped in by an in-place refresh needs
 * no re-wiring) plus role="button" tabindex="0" on the corner, re-applied after a refresh. A corner Shifts already wired
 * (data-filter-wired="1") is left to Shifts: one click opens the dialog once. Team and Overview define no openFilterModal: nothing is
 * wired there (no filter dialog to open).
 *
 * The REAL calendar-lazy-rows.js and the REAL filter-dialog functions of Pages/Calendar/Chores.cshtml and OnCall.cshtml (cut out of the
 * pages' inline script: they hold no Razor) run in the fake page.
 *
 * Run (Node 22, no packages):   node --test tests/js/corner-opens-filter.test.js
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const PAGES = path.join(__dirname, '..', '..', 'Pages', 'Calendar');

/** The page's own filter-dialog functions: from the "// Filter modal" comment to the Draft Mode block of the inline script. */
function pageFilterSource(file, endMarker) {
    const text = fs.readFileSync(path.join(PAGES, file), 'utf8');
    const start = text.indexOf('// Filter modal');
    const end = text.indexOf(endMarker);
    assert.ok(start > 0 && end > start, 'the filter block of ' + file + ' was not found');
    const source = text.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the filter block must hold no Razor expression (it is run as plain script here)');
    return source;
}

const CHORES = () => pageFilterSource('Chores.cshtml', '// --- Draft Mode (Spec C)');
const ONCALL = () => pageFilterSource('OnCall.cshtml', '// --- Draft Mode (sub-project D)');

/** A grid head: the corner (with the visible mode token and the column-resize handle the grid renders inside it) and one day header. */
function makeGrid(doc) {
    const token = node(doc, 'span', { class: 'excel-calendar__mode-token' });
    const handle = node(doc, 'span', { class: 'excel-calendar__col-resizer', 'data-col-key': 'label' });
    const corner = node(doc, 'th', { class: 'excel-calendar__corner', scope: 'col', 'data-mode': 'users' }, [token, handle]);
    const day = node(doc, 'th', { class: 'excel-calendar__header-day', scope: 'col', 'data-date': '2026-12-13' });
    const thead = node(doc, 'thead', { class: 'excel-calendar__header' }, [node(doc, 'tr', {}, [corner, day])]);
    const tbody = node(doc, 'tbody', {}, []);
    const table = node(doc, 'table', { class: 'excel-calendar__table' }, [thead, tbody]);
    const root = node(doc, 'div', { class: 'excel-calendar' }, [table]);
    return { root, table, corner, token, handle, day };
}

/**
 * A page with a grid and the filter dialog. `filterSource`: the page's real dialog functions (null = a page without a filter
 * dialog: Team, Overview). `prewire` marks the corner the way Shifts' own wiring does.
 */
function makePage(filterSource, options) {
    const o = Object.assign({ prewire: false }, options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/Chores' });
    const { doc, win } = page;
    win.Logger = { log() { } };
    const grid = makeGrid(doc);
    doc.body.appendChild(grid.root);
    const input = node(doc, 'input', { id: 'filterSearchInput', type: 'text' });
    input.value = 'left over';
    const modal = node(doc, 'div', { id: 'filterModal', class: 'cal-filter-modal' }, [input]);
    modal.style.display = 'none';
    doc.body.appendChild(modal);
    if (o.prewire) grid.corner.setAttribute('data-filter-wired', '1');

    loadScripts(page, ['calendar-lazy-rows.js']);
    if (filterSource) vm.runInContext(filterSource, win, { filename: 'page filter block' });
    domContentLoaded(page);

    return Object.assign(page, grid, {
        modal, input,
        isOpen: () => modal.classList.contains('is-open') && modal.style.display === 'flex',
        click: (target) => doc.dispatch('click', target || grid.corner),
        key: (key, target) => doc.dispatch('keydown', target || grid.corner, { key })
    });
}

for (const [name, source] of [['Chores', CHORES], ['On-Call', ONCALL]]) {
    describe('PT-32: the corner of the ' + name + ' grid opens the page\'s filter dialog', () => {
        it('a click on the corner opens the dialog (display flex, is-open, the search box emptied)', () => {
            const p = makePage(source());
            assert.equal(p.isOpen(), false, 'closed to begin with');
            p.click();
            assert.equal(p.isOpen(), true);
            assert.equal(p.input.value, '', 'openFilterModal clears the box and focuses it, as from the toolbar button');
        });

        it('a click on the visible mode token inside the corner opens it too', () => {
            const p = makePage(source());
            p.click(p.token);
            assert.equal(p.isOpen(), true);
        });

        it('the corner is a keyboard button: role="button", tabindex="0"; Enter and Space open it, other keys do not', () => {
            const p = makePage(source());
            assert.equal(p.corner.getAttribute('role'), 'button');
            assert.equal(p.corner.getAttribute('tabindex'), '0');

            const other = p.key('a');
            assert.equal(p.isOpen(), false);
            assert.equal(other.defaultPrevented, false);

            const enter = p.key('Enter');
            assert.equal(p.isOpen(), true);
            assert.equal(enter.defaultPrevented, true, 'Enter is handled: no second action');

            p.modal.classList.remove('is-open');
            p.modal.style.display = 'none';
            const space = p.key(' ');
            assert.equal(p.isOpen(), true);
            assert.equal(space.defaultPrevented, true, 'Space does not scroll the page');
        });

        it('a click or key on another header cell does not open it', () => {
            const p = makePage(source());
            p.click(p.day);
            p.key('Enter', p.day);
            assert.equal(p.isOpen(), false);
        });

        it('a click on the column-resize handle inside the corner does not open it (it is the drag handle)', () => {
            const p = makePage(source());
            p.click(p.handle);
            assert.equal(p.isOpen(), false);
        });

        it('after an in-place refresh swaps the grid in, the NEW corner works and is a button again', () => {
            const p = makePage(source());
            const host = p.table.parentNode;
            host.removeChild(p.table);
            const fresh = makeGrid(p.doc);
            host.appendChild(fresh.table);
            for (const l of p.doc.listeners.slice()) if (l.type === 'calendar:grid-refreshed') l.fn.call(p.doc, { type: 'calendar:grid-refreshed' });

            assert.equal(fresh.corner.getAttribute('role'), 'button');
            assert.equal(fresh.corner.getAttribute('tabindex'), '0');
            p.click(fresh.corner);
            assert.equal(p.isOpen(), true);
        });
    });
}

describe('PT-32: the corner wiring leaves the other pages as they are', () => {
    it('a page that defines no filter dialog (Team, Overview): a click does nothing, and the corner is not made a button', () => {
        const p = makePage(null);
        assert.doesNotThrow(() => p.click());
        assert.doesNotThrow(() => p.key('Enter'));
        assert.equal(p.isOpen(), false);
        assert.equal(p.corner.getAttribute('role'), null);
        assert.equal(p.corner.getAttribute('tabindex'), null);
    });

    it('a corner Shifts already wired (data-filter-wired="1") is left to Shifts: one click is not a second open', () => {
        const p = makePage(null, { prewire: true });
        let opened = 0;
        p.win.openFilterModal = () => { opened++; };
        p.click();
        p.key('Enter');
        assert.equal(opened, 0, 'the delegated handler stays out of a corner with its own wiring');
    });

    it('an unwired corner calls window.openFilterModal exactly once per click', () => {
        const p = makePage(null);
        let opened = 0;
        p.win.openFilterModal = () => { opened++; };
        p.click();
        assert.equal(opened, 1);
    });
});
