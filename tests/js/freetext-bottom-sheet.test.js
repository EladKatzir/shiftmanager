'use strict';
// UI-03b fix round 5 (integration with UI-02-FX2): on a touch page the REAL calendar-bottom-sheet.js (document, capture) and the
// REAL calendar-freetext-editor.js (window, capture) both listen for a click in a cell. A tap on the pencil must reach the
// editor and must not open the sheet; the sheet's new guard only returns, so it takes nothing from the editor.
const test = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

function touchPage(scripts) {
    const page = createPage({ touch: true });
    const doc = page.doc;
    doc.documentElement.setAttribute('data-calendar-modes', 'on');
    const pencil = node(doc, 'button', { type: 'button', class: 'cal-annot__edit' });
    const band = node(doc, 'div', { class: 'cal-annot' }, [pencil]);
    const content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, []);
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-21' }, [content, band]);
    const row = node(doc, 'tr', { 'data-row-id': 'shift-1', 'data-anchor-kind': 'slot', 'data-anchor-target': '1' },
        [node(doc, 'td', { class: 'excel-calendar__row-label' }, []), cell]);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'shifts', 'data-annotation-scope': 'shifts:1:1', 'data-annotations-enabled': '' },
        [node(doc, 'table', {}, [node(doc, 'tbody', {}, [row])])]);
    doc.body.appendChild(grid);
    const reads = [];
    page.win.CalendarAnnotations = {
        anchorOf: (el) => (el === cell || (el && typeof el.closest === 'function' && el.closest('td.excel-calendar__cell[data-date]') === cell)
            ? { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-21', target: 1, writable: true, inWriteWindow: true, cell } : null),
        readCell: (anchor) => { reads.push(anchor.target); return new Promise(() => { }); },      // only that the editor STARTED to open matters
        view: () => ({ scopeKey: 'shifts:1:1' }), setHooks() { }, failures: () => [], clearFailure() { }, isSaving: () => false,
        normalizeText: (x) => String(x == null ? '' : x)
    };
    page.win.CalendarEditGuard = { register() { }, unregister() { }, hasUnsavedWork: () => false, saveAll: async () => true, navigate: async () => true };
    // UI-05: the bottom sheet asks the router. Outside Free Text mode a touch tap on a cell is 'sheet' (calendar-modes.js routeFor).
    page.win.CalendarModes = { registerActivation() { }, onChange() { }, routeFor: () => 'sheet', activate() { } };
    loadScripts(page, scripts);
    domContentLoaded(page);
    return Object.assign(page, { pencil, cell, content, reads, sheetStarted: () => doc.querySelectorAll('.bottom-sheet').length > 0 });
}

test('touch page, both real scripts: a tap on the pencil starts the editor and opens no bottom sheet', () => {
    const p = touchPage(['calendar-bottom-sheet.js', 'calendar-freetext-editor.js']);
    assert.equal(typeof p.win.CalendarFreeTextEditor.open, 'function');
    const e = p.doc.tap(p.pencil);
    assert.deepEqual(p.reads, [1], 'the editor read the cell: its click handler ran');
    assert.equal(e.defaultPrevented, true);
    assert.equal(p.sheetStarted(), false);
});

test('touch page, both real scripts: a tap on the cell body still opens the bottom sheet (the editor leaves it alone outside Free Text mode)', () => {
    const p = touchPage(['calendar-bottom-sheet.js', 'calendar-freetext-editor.js']);
    p.doc.tap(p.content);
    assert.deepEqual(p.reads, []);
    assert.equal(p.sheetStarted(), true, 'the page is a real touch page for the sheet: the first test is not vacuous');
});

test('touch page, the bottom sheet alone: its guard returns for a tap on the pencil (nothing is swallowed, nothing opens)', () => {
    const p = touchPage(['calendar-bottom-sheet.js']);
    const e = p.doc.tap(p.pencil);
    assert.equal(p.sheetStarted(), false);
    assert.equal(e.defaultPrevented, false);
});
