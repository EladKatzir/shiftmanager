'use strict';
/**
 * UI-05: calendar-annotation-access.js - the touch and keyboard ways into the annotation layer.
 *
 *   A. the DOM-free core (what the sheet offers, where an arrow key goes from a date header);
 *   B. the bottom sheet's entries: "Edit free text", "Notes", "Details: {name}" (the coarse-pointer entry points, R116; the
 *      sheet takes every tap on a cell, a chip's too, so the chip's details are reached from the sheet);
 *   C. the keyboard path to a chip's details: the chips of the FOCUSED cell are tab stops, Enter / Space opens the details;
 *   D. arrow keys between the grid and the controls of the date headers.
 *
 * B-D run the REAL calendar-annotation-access.js (and for B the REAL calendar-bottom-sheet.js) in the fake page.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const path = require('node:path');
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node, JS_DIR } = require('./helpers/page_dom.js');

const ACCESS = 'calendar-annotation-access.js';
const SHEET = 'calendar-bottom-sheet.js';

const core = () => require(path.join(JS_DIR, ACCESS));

// ---- A. core ---------------------------------------------------------------------------------------------------------------

describe('A. core', () => {
    it('loaded by Node, the file exports its DOM-free core and wires nothing', () => {
        const c = core();
        assert.equal(typeof c.sheetEntries, 'function');
        assert.equal(typeof c.headerStep, 'function');
        assert.equal(typeof c.nextWithControl, 'function');
        assert.equal(typeof c.chipName, 'function');
    });

    it('sheetEntries: a writable cell with notes and two chips offers the editor, the notes and each chip\'s details, in that order', () => {
        const entries = core().sheetEntries({ canEditText: true, canOpenNotes: true, noteCount: '2', chips: ['Bob', 'Eve'], canOpenDetails: true });
        assert.deepEqual(entries, [
            { action: 'freeText' },
            { action: 'notes', count: '2' },
            { action: 'details', index: 0, name: 'Bob' },
            { action: 'details', index: 1, name: 'Eve' }
        ]);
    });

    it('sheetEntries: no editor entry for a cell the user cannot write; no notes entry without the notes module; no details without the details module', () => {
        const c = core();
        assert.deepEqual(c.sheetEntries({ canEditText: false, canOpenNotes: true, noteCount: '', chips: [], canOpenDetails: true }), [{ action: 'notes', count: '' }]);
        assert.deepEqual(c.sheetEntries({ canEditText: true, canOpenNotes: false, noteCount: '3', chips: ['Bob'], canOpenDetails: false }), [{ action: 'freeText' }]);
        assert.deepEqual(c.sheetEntries({ canEditText: false, canOpenNotes: false, noteCount: '', chips: [], canOpenDetails: true }), []);
        assert.deepEqual(c.sheetEntries(null), []);
    });

    it('entryLabel: the strings come from the page, with the count and the name put in as text', () => {
        const c = core();
        const S = { editFreeText: 'Edit free text', notes: 'Notes', notesCount: 'Notes ({0})', details: 'Details: {0}' };
        assert.equal(c.entryLabel({ action: 'freeText' }, S), 'Edit free text');
        assert.equal(c.entryLabel({ action: 'notes', count: '' }, S), 'Notes');
        assert.equal(c.entryLabel({ action: 'notes', count: '99+' }, S), 'Notes (99+)');
        assert.equal(c.entryLabel({ action: 'details', index: 0, name: '$& <b>Bob</b>' }, S), 'Details: $& <b>Bob</b>', 'a name is never read as a replacement pattern');
    });

    it('chipName: one line, trimmed, cut at 60 characters', () => {
        const c = core();
        assert.equal(c.chipName('  Bob \n  Cohen '), 'Bob Cohen');
        assert.equal(c.chipName('x'.repeat(80)).length, 60);
        assert.equal(c.chipName(''), '');
    });

    it('headerStep: Down leaves the header; Left / Right follow the reading direction (a later date is on the left in Hebrew)', () => {
        const c = core();
        assert.equal(c.headerStep('ArrowDown', false), 'down');
        assert.equal(c.headerStep('ArrowRight', false), 'next');
        assert.equal(c.headerStep('ArrowLeft', false), 'prev');
        assert.equal(c.headerStep('ArrowRight', true), 'prev');
        assert.equal(c.headerStep('ArrowLeft', true), 'next');
        assert.equal(c.headerStep('ArrowUp', false), null);
        assert.equal(c.headerStep('Enter', false), null);
    });

    it('nextWithControl: the nearest header in that direction that has a control; none = stay', () => {
        const c = core();
        const has = [true, false, false, true, true];
        assert.equal(c.nextWithControl(has, 0, 'next'), 3);
        assert.equal(c.nextWithControl(has, 3, 'prev'), 0);
        assert.equal(c.nextWithControl(has, 4, 'next'), -1);
        assert.equal(c.nextWithControl(has, 0, 'prev'), -1);
    });
});

// ---- the page ------------------------------------------------------------------------------------------------------------

function text(doc, tag, attrs, value) { const e = node(doc, tag, attrs); e.textContent = value; return e; }

/**
 * An annotated Shifts grid: three date headers (the middle one has no control), two rows. Row 1 / day 21 holds two chips with
 * details (the second has a remove button), one "busy elsewhere" ghost and a note marker.
 */
function buildGrid(doc, options) {
    const o = Object.assign({ annotated: true, writable: true }, options || {});
    const g = { headers: [], controls: {} };
    const days = ['2026-12-21', '2026-12-22', '2026-12-23'];
    days.forEach((day, i) => {
        const band = [];
        if (i !== 1) {
            g.controls[day] = {
                marker: node(doc, 'button', { type: 'button', class: 'cal-notes-marker' }),
                pencil: node(doc, 'button', { type: 'button', class: 'cal-annot__edit' })
            };
            band.push(node(doc, 'div', { class: 'cal-annot cal-annot--header' }, [g.controls[day].marker, g.controls[day].pencil]));
        }
        g.headers.push(node(doc, 'th', { class: 'excel-calendar__header-day', 'data-date': day }, band));
    });

    g.remove = node(doc, 'button', { type: 'button', class: 'excel-calendar__remove-btn' });
    g.bob = node(doc, 'div', { class: 'excel-calendar__assignment', 'data-assignment-id': '11', 'data-details-type': 'shift', 'data-details-id': '11' },
        [text(doc, 'span', { class: 'excel-calendar__assignment-name' }, 'Bob')]);
    g.eve = node(doc, 'div', { class: 'excel-calendar__assignment', 'data-assignment-id': '12', 'data-details-type': 'shift', 'data-details-id': '12' },
        [text(doc, 'span', { class: 'excel-calendar__assignment-name' }, '<b>Eve</b>'), g.remove]);
    g.ghost = node(doc, 'div', { class: 'excel-calendar__assignment is-busy-elsewhere', 'data-details-type': 'shift' },
        [text(doc, 'span', { class: 'excel-calendar__assignment-name' }, 'Ghost')]);
    g.plain = node(doc, 'div', { class: 'excel-calendar__assignment', 'data-assignment-id': '13' },
        [text(doc, 'span', { class: 'excel-calendar__assignment-name' }, 'No details')]);
    g.content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, [g.bob, g.eve, g.ghost, g.plain]);
    g.marker = text(doc, 'button', { type: 'button', class: 'cal-notes-marker' }, '2');
    const band = o.annotated ? [node(doc, 'div', { class: 'cal-annot' }, [g.marker])] : [];

    const cellOf = (day, children, readOnly) => node(doc, 'td', {
        class: 'excel-calendar__cell' + (readOnly === false ? '' : ' excel-calendar__cell--readonly'), 'data-date': day, tabindex: '0'
    }, children);
    g.cell = cellOf(days[0], [g.content].concat(band));
    g.row1cells = [g.cell, cellOf(days[1], []), cellOf(days[2], [])];
    g.row2cells = days.map((day) => cellOf(day, []));
    const rowOf = (id, target, cells, name) => node(doc, 'tr', {
        'data-row-id': id, 'data-anchor-kind': 'slot', 'data-anchor-target': target, 'data-anchor-writable': o.writable ? 'true' : 'false'
    }, [node(doc, 'td', { class: 'excel-calendar__row-label' }, [text(doc, 'span', { class: 'excel-calendar__row-label-name' }, name)])].concat(cells));
    g.groupRow = node(doc, 'tr', { class: 'excel-calendar__group-header', 'data-row-id': 'group-1' }, []);
    g.row1 = rowOf('shift-1', '1', g.row1cells, 'Morning');
    g.row2 = rowOf('shift-2', '2', g.row2cells, 'Evening');

    const attrs = { class: 'excel-calendar', 'data-calendar-type': 'shifts' };
    if (o.annotated) Object.assign(attrs, { 'data-annotation-scope': 'shifts:1:1', 'data-annotations-enabled': '' });
    g.grid = node(doc, 'div', attrs, [node(doc, 'table', { class: 'excel-calendar__table' }, [
        node(doc, 'thead', {}, [node(doc, 'tr', {}, [node(doc, 'th', {}, [])].concat(g.headers))]),
        node(doc, 'tbody', {}, [g.groupRow, g.row1, g.row2])])]);
    doc.body.appendChild(g.grid);
    return g;
}

/**
 * The page. `modules` says which of the other annotation modules exist (all by default); every call into them is recorded.
 */
function makePage(options) {
    const o = Object.assign({ annotated: true, writable: true, inWindow: true, modesOn: true, modules: ['annotations', 'editor', 'notes', 'details'], sheet: true }, options || {});
    const page = createPage({ touch: true, localizer: o.localizer || {} });
    const doc = page.doc;
    // The bottom sheet empties its body with `innerHTML = ''` before it fills it again. The fake DOM has no markup parser, so
    // here that assignment just drops the children (what a browser does for an empty string); other values are kept as text.
    const create = doc.createElement.bind(doc);
    doc.createElement = (tag) => {
        const el = create(tag);
        let html = '';
        Object.defineProperty(el, 'innerHTML', { get: () => html, set: (value) => { html = String(value); el.nodes = []; el.text = ''; } });
        return el;
    };
    if (o.rtl) doc.documentElement.setAttribute('dir', 'rtl');
    if (o.modesOn) doc.documentElement.setAttribute('data-calendar-modes', 'on');
    // fix round 1: `before` draws something in the page before the grid (document order matters to a search)
    const before = typeof o.before === 'function' ? o.before({ doc }) : null;
    const g = buildGrid(doc, o);
    const calls = [];
    const has = (name) => o.modules.includes(name);
    if (has('annotations')) {
        page.win.CalendarAnnotations = {
            anchorOf(el) {
                const cell = el && el.closest ? el.closest('td.excel-calendar__cell[data-date]') : null;
                const row = cell ? cell.closest('tr[data-anchor-kind]') : null;
                if (!row || !o.annotated) return null;
                return {
                    scope: 'shifts:1:1', kind: row.getAttribute('data-anchor-kind'), date: cell.getAttribute('data-date'),
                    target: parseInt(row.getAttribute('data-anchor-target'), 10), writable: row.getAttribute('data-anchor-writable') === 'true',
                    inWriteWindow: o.inWindow, version: 0, cell
                };
            }
        };
    }
    if (has('editor')) page.win.CalendarFreeTextEditor = { open: (anchor, opts) => { calls.push(['editor', anchor, opts]); return Promise.resolve(true); } };
    if (has('notes')) page.win.CalendarCellNotes = { openPanel: (anchor, opts) => { calls.push(['notes', anchor, opts]); return Promise.resolve(true); } };
    if (has('details')) page.win.CalendarAssignmentDetails = { open: (chip) => { calls.push(['details', chip]); return true; } };
    page.win.CalendarModes = { routeFor: () => 'sheet' };
    loadScripts(page, o.sheet ? [SHEET, ACCESS] : [ACCESS]);
    domContentLoaded(page);
    return Object.assign(page, g, {
        calls, mirror: before,
        entries: () => doc.querySelectorAll('.bottom-sheet [data-cal-access]'),
        entry: (action, index) => doc.querySelectorAll('.bottom-sheet [data-cal-access="' + action + '"]')[index || 0] || null,
        sheetOpen: () => !!page.win.CalendarBottomSheet.isOpen(),
        key: (target, key, init) => doc.dispatch('keydown', target, Object.assign({ key }, init || {})),
        focus(target) { target.focus(); return doc.dispatch('focusin', target); }
    });
}

// ---- B. the bottom sheet's entries -------------------------------------------------------------------------------------------

describe('B. the bottom sheet offers the annotation layer (coarse-pointer entry points)', () => {
    it('a writable cell: "Edit free text", "Notes (2)" and one "Details" entry per chip that has details', () => {
        const p = makePage();
        const e = p.doc.tap(p.content);
        assert.deepEqual(e.errors, []);
        assert.equal(p.sheetOpen(), true);
        assert.deepEqual(p.entries().map((b) => [b.getAttribute('data-cal-access'), b.textContent]), [
            ['freeText', 'Edit free text'], ['notes', 'Notes (2)'], ['details', 'Details: Bob'], ['details', 'Details: <b>Eve</b>']
        ], 'the ghost ("busy elsewhere") and the chip without details are not offered; a name is text, never markup');
        assert.equal(p.entries().every((b) => b.tagName === 'BUTTON' && b.getAttribute('type') === 'button'), true);
        assert.equal(p.entries().some((b) => b.hasAttribute('tabindex')), false, 'every entry is a plain button: keyboard-reachable');
        assert.equal(p.doc.querySelectorAll('.bottom-sheet .cal-access-sheet').length, 1);
    });

    it('the strings are the page\'s (AppLocalizer), in its language', () => {
        const p = makePage({ localizer: { CalAccess_SheetTitle: 'טקסט והערות', CalAccess_EditFreeText: 'עריכת טקסט חופשי', CalAccess_NotesCount: 'הערות ({0})', CalAccess_Details: 'פרטים: {0}' } });
        p.doc.tap(p.content);
        assert.deepEqual(p.entries().map((b) => b.textContent).slice(0, 3), ['עריכת טקסט חופשי', 'הערות (2)', 'פרטים: Bob']);
        assert.equal(p.doc.querySelector('.bottom-sheet .cal-access-sheet__title').textContent, 'טקסט והערות');
    });

    it('"Edit free text" closes the sheet and opens the editor on that cell\'s anchor', () => {
        const p = makePage();
        p.doc.tap(p.content);
        const e = p.doc.dispatch('click', p.entry('freeText'));
        assert.deepEqual(e.errors, []);
        assert.equal(p.sheetOpen(), false);
        assert.equal(p.calls.length, 1);
        assert.equal(p.calls[0][0], 'editor');
        // (copied with a spread: the object was made in the page's own realm)
        assert.deepEqual({ ...p.calls[0][1] }, { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-21', target: 1 });
        assert.equal(p.calls[0][2].cell, p.cell);
    });

    it('"Notes" closes the sheet and opens the notes of that cell, with the cell as the opener (the focus goes back to it)', () => {
        const p = makePage();
        p.doc.tap(p.content);
        p.doc.dispatch('click', p.entry('notes'));
        assert.equal(p.sheetOpen(), false);
        assert.equal(p.calls[0][0], 'notes');
        assert.deepEqual({ ...p.calls[0][1] }, { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-21', target: 1 });
        assert.equal(p.calls[0][2].opener, p.cell);
    });

    it('"Details: Eve" closes the sheet and opens the details of THAT chip', () => {
        const p = makePage();
        p.doc.tap(p.content);
        p.doc.dispatch('click', p.entry('details', 1));
        assert.equal(p.sheetOpen(), false);
        assert.deepEqual(p.calls, [['details', p.eve]]);
    });

    it('a cell without notes says "Notes" (the way to the first note on touch)', () => {
        const p = makePage();
        p.doc.tap(p.row1cells[1]);
        assert.deepEqual(p.entries().map((b) => b.textContent), ['Edit free text', 'Notes']);
    });

    it('a cell the user cannot write, or a date outside the write window: no editor entry', () => {
        const readOnly = makePage({ writable: false });
        readOnly.doc.tap(readOnly.content);
        assert.equal(readOnly.entry('freeText'), null);
        assert.notEqual(readOnly.entry('notes'), null);

        const past = makePage({ inWindow: false });
        past.doc.tap(past.content);
        assert.equal(past.entry('freeText'), null);
    });

    it('a grid without annotations (Overview / Team today): only the details entries; nothing at all when no chip has details', () => {
        const p = makePage({ annotated: false });
        p.doc.tap(p.content);
        assert.deepEqual(p.entries().map((b) => b.getAttribute('data-cal-access')), ['details', 'details']);
        p.win.CalendarBottomSheet.close();
        p.doc.tap(p.row1cells[1]);
        assert.equal(p.sheetOpen(), true);
        assert.equal(p.entries().length, 0);
        assert.equal(p.doc.querySelectorAll('.bottom-sheet .cal-access-sheet').length, 0, 'no empty section');
    });

    it('a module that is not on the page is not offered', () => {
        const p = makePage({ modules: ['annotations'] });
        p.doc.tap(p.content);
        assert.equal(p.entries().length, 0);
    });

    it('the sheet opened twice shows the entries once (they are rebuilt with the sheet)', () => {
        const p = makePage();
        p.doc.tap(p.content);
        p.win.CalendarBottomSheet.close();
        p.doc.tap(p.content);
        assert.equal(p.entries().length, 4);
    });

    it('a chip that left the grid while the sheet was open opens nothing (and nothing throws)', () => {
        const p = makePage();
        p.doc.tap(p.content);
        p.content.removeChild(p.bob);
        const e = p.doc.dispatch('click', p.entry('details', 0));
        assert.deepEqual(e.errors, []);
        assert.deepEqual(p.calls, []);
    });

    it('switch off (no data-calendar-modes): the module does nothing and exports nothing', () => {
        const p = makePage({ modesOn: false });
        assert.equal(p.win.CalendarAnnotationAccess, undefined);
        p.doc.tap(p.content);
        assert.equal(p.sheetOpen(), true);
        assert.equal(p.entries().length, 0);
    });
});

// ---- C. chips by keyboard ---------------------------------------------------------------------------------------------------

describe('C. a keyboard path to a chip\'s details', () => {
    const armed = (chip) => chip.getAttribute('tabindex') === '0' && chip.hasAttribute('data-cal-access-stop');

    it('the chips of the focused cell become tab stops (only those with details); the hint names the key', () => {
        const p = makePage({ sheet: false });
        assert.equal(p.bob.hasAttribute('tabindex'), false, 'at rest a chip is not a tab stop: the grid has one stop per cell');
        p.focus(p.cell);
        assert.equal(armed(p.bob), true);
        assert.equal(armed(p.eve), true);
        assert.equal(p.ghost.hasAttribute('tabindex'), false);
        assert.equal(p.plain.hasAttribute('tabindex'), false);
        const hint = p.doc.getElementById(p.bob.getAttribute('aria-describedby'));
        assert.notEqual(hint, null);
        assert.equal(hint.textContent, 'Press Enter to open the details');
        assert.equal(p.doc.querySelectorAll('.cal-access-hint').length, 1);
    });

    it('focus moving inside the cell keeps them; focus leaving the cell takes them out of the tab order again', () => {
        const p = makePage({ sheet: false });
        p.focus(p.cell);
        p.focus(p.bob);
        assert.equal(armed(p.bob), true);
        p.focus(p.remove);
        assert.equal(armed(p.eve), true);
        p.focus(p.row1cells[1]);
        assert.equal(p.bob.hasAttribute('tabindex'), false);
        assert.equal(p.bob.hasAttribute('data-cal-access-stop'), false);
        assert.equal(p.bob.hasAttribute('aria-describedby'), false);
        assert.equal(p.eve.hasAttribute('tabindex'), false);
    });

    it('Enter on a focused chip opens its details; so does Space; the key goes no further', () => {
        const p = makePage({ sheet: false });
        p.focus(p.cell);
        p.focus(p.bob);
        const enter = p.key(p.bob, 'Enter');
        assert.deepEqual(p.calls, [['details', p.bob]]);
        assert.equal(enter.defaultPrevented, true);
        assert.equal(enter.cancelBubble, true, 'the grid\'s own Enter (the + sheet, Quick Entry) does not also act');
        const space = p.key(p.bob, ' ');
        assert.equal(p.calls.length, 2);
        assert.equal(space.defaultPrevented, true);
    });

    it('a modified key, a held key and a key on a control INSIDE the chip are not taken', () => {
        const p = makePage({ sheet: false });
        p.focus(p.cell);
        p.focus(p.eve);
        assert.equal(p.key(p.eve, 'Enter', { ctrlKey: true }).defaultPrevented, false);
        assert.equal(p.key(p.eve, 'Enter', { altKey: true }).defaultPrevented, false);
        assert.equal(p.key(p.eve, 'Enter', { repeat: true }).defaultPrevented, true, 'a held Enter opens nothing more, and does nothing else either');
        assert.equal(p.key(p.remove, 'Enter').defaultPrevented, false, 'the remove button keeps its own Enter');
        assert.equal(p.key(p.cell, 'Enter').defaultPrevented, false, 'Enter on the cell itself stays the grid\'s');
        assert.deepEqual(p.calls, []);
    });

    it('the focus coming back to a chip from its details (a temporary tabindex="-1" set by the details module) keeps it a tab stop', () => {
        const p = makePage({ sheet: false });
        p.focus(p.cell);
        p.focus(p.doc.body);                          // the popover took the focus
        p.bob.setAttribute('tabindex', '-1');         // what calendar-assignment-details.js giveFocus() does
        p.focus(p.bob);
        assert.equal(armed(p.bob), true);
    });

    it('a chip that has a tab stop of its own is never touched', () => {
        const p = makePage({ sheet: false });
        p.bob.setAttribute('tabindex', '0');
        p.focus(p.cell);
        assert.equal(p.bob.hasAttribute('data-cal-access-stop'), false);
        p.focus(p.row1cells[1]);
        assert.equal(p.bob.getAttribute('tabindex'), '0');
    });

    it('without the details module no chip is made a tab stop (a stop that opens nothing)', () => {
        const p = makePage({ sheet: false, modules: ['annotations'] });
        p.focus(p.cell);
        assert.equal(p.bob.hasAttribute('tabindex'), false);
    });

    it('after the grid was refreshed the chips of the cell that holds the focus are tab stops again', () => {
        const p = makePage({ sheet: false });
        p.focus(p.cell);
        const fresh = node(p.doc, 'div', { class: 'excel-calendar__assignment', 'data-details-type': 'shift', 'data-details-id': '14' }, []);
        p.content.appendChild(fresh);
        p.doc.dispatch('calendar:grid-refreshed', p.doc.body);
        assert.equal(armed(fresh), true);
    });
});

// ---- D. date headers by arrow keys -------------------------------------------------------------------------------------------

describe('D. arrow keys reach the controls of the date headers', () => {
    it('Up from a cell of the first row goes to that date\'s header control (the first one that is shown)', () => {
        const p = makePage({ sheet: false });
        p.focus(p.cell);
        const e = p.key(p.cell, 'ArrowUp');
        assert.equal(p.doc.activeElement, p.controls['2026-12-21'].marker);
        assert.equal(e.defaultPrevented, true);
    });

    it('a hidden control is skipped; a header without a control keeps the focus where it is', () => {
        const p = makePage({ sheet: false });
        p.controls['2026-12-21'].marker.hidden = true;
        p.focus(p.cell);
        p.key(p.cell, 'ArrowUp');
        assert.equal(p.doc.activeElement, p.controls['2026-12-21'].pencil);

        p.focus(p.row1cells[1]);
        p.key(p.row1cells[1], 'ArrowUp');
        assert.equal(p.doc.activeElement, p.row1cells[1]);
    });

    it('Up from a lower row is the grid\'s own (nothing here moves the focus)', () => {
        const p = makePage({ sheet: false });
        p.focus(p.row2cells[0]);
        p.key(p.row2cells[0], 'ArrowUp');
        assert.equal(p.doc.activeElement, p.row2cells[0]);
    });

    it('a hidden first row does not count: Up from the first VISIBLE row goes to the header', () => {
        const p = makePage({ sheet: false });
        p.row1.style.display = 'none';
        p.focus(p.row2cells[0]);
        p.key(p.row2cells[0], 'ArrowUp');
        assert.equal(p.doc.activeElement, p.controls['2026-12-21'].marker);
    });

    it('Down from a header control goes to the first visible row\'s cell of that date', () => {
        const p = makePage({ sheet: false });
        const pencil = p.controls['2026-12-23'].pencil;
        p.focus(pencil);
        const e = p.key(pencil, 'ArrowDown');
        assert.equal(p.doc.activeElement, p.row1cells[2]);
        assert.equal(e.defaultPrevented, true);
    });

    it('Right / Left move between the headers that have a control, following the reading direction', () => {
        const ltr = makePage({ sheet: false });
        ltr.focus(ltr.controls['2026-12-21'].pencil);
        ltr.key(ltr.controls['2026-12-21'].pencil, 'ArrowRight');
        assert.equal(ltr.doc.activeElement, ltr.controls['2026-12-23'].marker, 'the header in between has no control');
        ltr.key(ltr.controls['2026-12-23'].marker, 'ArrowRight');
        assert.equal(ltr.doc.activeElement, ltr.controls['2026-12-23'].marker, 'the last one: the focus stays');
        ltr.key(ltr.controls['2026-12-23'].marker, 'ArrowLeft');
        assert.equal(ltr.doc.activeElement, ltr.controls['2026-12-21'].marker);

        const rtl = makePage({ sheet: false, rtl: true });
        rtl.focus(rtl.controls['2026-12-21'].pencil);
        rtl.key(rtl.controls['2026-12-21'].pencil, 'ArrowLeft');
        assert.equal(rtl.doc.activeElement, rtl.controls['2026-12-23'].marker, 'in Hebrew the later date is on the left');
    });

    it('Alt / Ctrl / Meta arrows are left alone (Alt+Arrow is the period navigation)', () => {
        const p = makePage({ sheet: false });
        p.focus(p.cell);
        assert.equal(p.key(p.cell, 'ArrowUp', { altKey: true }).defaultPrevented, false);
        assert.equal(p.doc.activeElement, p.cell);
        const pencil = p.controls['2026-12-21'].pencil;
        p.focus(pencil);
        assert.equal(p.key(pencil, 'ArrowDown', { ctrlKey: true }).defaultPrevented, false);
        assert.equal(p.doc.activeElement, pencil);
    });

    it('a grid without the annotation layer: nothing moves', () => {
        const p = makePage({ sheet: false, annotated: false });
        p.focus(p.cell);
        assert.equal(p.key(p.cell, 'ArrowUp').defaultPrevented, false);
        assert.equal(p.doc.activeElement, p.cell);
    });
});

// ---- fix round 1 --------------------------------------------------------------------------------------------------------------

describe('fix round 1 (M-2): the sheet\'s entries act on the cell that was tapped', () => {
    /** The same row id and date drawn a second time, EARLIER in the document (a mirrored / repeated row), anchored elsewhere. */
    function mirror(p) {
        const cell = node(p.doc, 'td', { class: 'excel-calendar__cell excel-calendar__cell--readonly', 'data-date': '2026-12-21', tabindex: '0' }, []);
        const row = node(p.doc, 'tr', { 'data-row-id': 'shift-1', 'data-anchor-kind': 'slot', 'data-anchor-target': '9', 'data-anchor-writable': 'true' }, [cell]);
        p.doc.body.appendChild(node(p.doc, 'div', { class: 'excel-calendar', 'data-annotation-scope': 'shifts:1:1', 'data-annotations-enabled': '' },
            [node(p.doc, 'table', {}, [node(p.doc, 'tbody', {}, [row])])]));
        // first in the document: a search for "row shift-1, 21 December" finds this one
        return { cell, isFirst: () => p.doc.querySelectorAll('td.excel-calendar__cell[data-date]')[0] === cell };
    }

    it('a row drawn twice: "Notes" and "Edit free text" open the tapped cell, not the first cell with that row id and date', () => {
        const p = makePage({ before: mirror });
        assert.equal(p.mirror.isFirst(), true, 'the other cell is the first match in the document');
        p.doc.tap(p.content);
        p.doc.dispatch('click', p.entry('notes'));
        assert.equal(p.calls[0][1].target, 1);
        assert.equal(p.calls[0][2].opener, p.cell);
        p.doc.tap(p.content);
        p.doc.dispatch('click', p.entry('freeText'));
        assert.equal(p.calls[1][1].target, 1);
        assert.equal(p.calls[1][2].cell, p.cell);
        assert.equal(p.entries().length > 2, true, 'and the chips of the tapped cell are offered');
    });

    it('a sheet opened without a cell (CalendarBottomSheet.open with plain data): the cell is found by row id and date, as before', () => {
        const p = makePage();
        p.win.CalendarBottomSheet.open({ rowId: 'shift-1', date: '2026-12-21', rowLabel: 'Morning', isReadOnly: true, assignments: [] });
        p.doc.dispatch('click', p.entry('notes'));
        assert.equal(p.calls[0][2].opener, p.cell);
    });

    it('a cell that is no longer in the page when the sheet is filled is not used', () => {
        const p = makePage();
        const gone = node(p.doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-21' }, []);
        p.win.CalendarBottomSheet.open({ rowId: 'shift-1', date: '2026-12-21', rowLabel: 'Morning', isReadOnly: true, assignments: [], cell: gone });
        p.doc.dispatch('click', p.entry('notes'));
        assert.equal(p.calls[0][2].opener, p.cell, 'falls back to the cell the data names');
    });
});

describe('fix round 1: a chip that is a tab stop has a role and a name (WCAG 4.1.2)', () => {
    it('while armed: role="group" and aria-label "Details: {name}" (the page\'s string); both gone when the focus leaves the cell', () => {
        const p = makePage({ sheet: false });
        assert.equal(p.bob.hasAttribute('role'), false, 'at rest the chip is the server\'s markup');
        assert.equal(p.bob.hasAttribute('aria-label'), false);
        p.focus(p.cell);
        assert.equal(p.bob.getAttribute('role'), 'group');
        assert.equal(p.bob.getAttribute('aria-label'), 'Details: Bob');
        assert.equal(p.eve.getAttribute('role'), 'group');
        assert.equal(p.eve.getAttribute('aria-label'), 'Details: <b>Eve</b>', 'the name is text');
        assert.equal(p.ghost.hasAttribute('role'), false);
        assert.equal(p.plain.hasAttribute('role'), false);
        p.focus(p.row1cells[1]);
        for (const chip of [p.bob, p.eve]) {
            for (const name of ['role', 'aria-label', 'tabindex', 'aria-describedby', 'data-cal-access-stop']) {
                assert.equal(chip.hasAttribute(name), false, name + ' is taken back');
            }
        }
    });

    it('the label is the page\'s language', () => {
        const p = makePage({ sheet: false, localizer: { CalAccess_Details: 'פרטים: {0}' } });
        p.focus(p.cell);
        assert.equal(p.bob.getAttribute('aria-label'), 'פרטים: Bob');
    });

    it('a role or a label the chip already has is the server\'s: never replaced, never removed', () => {
        const p = makePage({ sheet: false });
        p.bob.setAttribute('role', 'listitem');
        p.eve.setAttribute('aria-label', 'Eve, morning shift');
        p.focus(p.cell);
        assert.equal(p.bob.getAttribute('role'), 'listitem');
        assert.equal(p.bob.getAttribute('aria-label'), 'Details: Bob');
        assert.equal(p.eve.getAttribute('role'), 'group');
        assert.equal(p.eve.getAttribute('aria-label'), 'Eve, morning shift');
        p.focus(p.row1cells[1]);
        assert.equal(p.bob.getAttribute('role'), 'listitem');
        assert.equal(p.bob.hasAttribute('aria-label'), false);
        assert.equal(p.eve.hasAttribute('role'), false);
        assert.equal(p.eve.getAttribute('aria-label'), 'Eve, morning shift');
    });

    it('switch off: a focused cell\'s chips get nothing at all (the markup is the server\'s)', () => {
        const p = makePage({ sheet: false, modesOn: false });
        p.focus(p.cell);
        for (const name of ['role', 'aria-label', 'tabindex', 'aria-describedby', 'data-cal-access-stop']) {
            assert.equal(p.bob.hasAttribute(name), false);
        }
        assert.equal(p.doc.getElementById('calAccessChipHint'), null);
    });
});
