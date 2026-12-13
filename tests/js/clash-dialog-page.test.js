'use strict';
// UI-06 fix round 1 (M-3): the REAL calendar-freetext-editor.js and the REAL calendar-clash-dialog.js on one page. The clash
// dialog opens while a clean Free Text editor may still be open (the commit saved it): a press inside the dialog, or on its
// backdrop, is not a press "outside" for that editor.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { jsPath } = require('./helpers');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const settle = async (n) => { for (let i = 0; i < (n || 10); i++) await new Promise((r) => setImmediate(r)); };
const ANCHOR = { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-21', target: 1 };

async function pageWithOpenEditor() {
    const page = createPage({});
    const doc = page.doc;
    doc.documentElement.setAttribute('data-calendar-modes', 'on');
    const content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, []);
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': ANCHOR.date }, [content]);
    const row = node(doc, 'tr', { 'data-anchor-kind': 'slot', 'data-anchor-target': '1' }, [cell]);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'shifts', 'data-annotation-scope': ANCHOR.scope, 'data-annotations-enabled': '' },
        [node(doc, 'table', {}, [node(doc, 'tbody', {}, [row])])]);
    const elsewhere = node(doc, 'p', { class: 'page-text' }, []);
    doc.body.appendChild(grid);
    doc.body.appendChild(elsewhere);
    const opening = { text: 'stored', version: 3, save: async () => ({ ok: true, noChange: true }), release() {} };
    page.win.CalendarAnnotations = {
        anchorOf: (el) => (el === cell || (el && typeof el.closest === 'function' && el.closest('td.excel-calendar__cell[data-date]') === cell)
            ? Object.assign({ writable: true, inWriteWindow: true, cell }, ANCHOR) : null),
        readCell: async () => ({ ok: true, canWrite: true, text: 'stored', version: 3, opening, updatedByName: null, updatedAt: null }),
        view: () => ({ scopeKey: ANCHOR.scope }), setHooks() { }, failures: () => [], clearFailure() { }, isSaving: () => false,
        normalizeText: (x) => String(x == null ? '' : x)
    };
    page.win.CalendarEditGuard = { register() { return true; }, unregister() { }, hasUnsavedWork: () => false, saveAll: async () => true, navigate: async () => true };
    page.win.CalendarModes = { registerActivation() { }, onChange() { }, routeFor: () => 'none', activate() { } };
    loadScripts(page, ['calendar-freetext-editor.js', 'calendar-clash-dialog.js']);
    domContentLoaded(page);
    const editor = page.win.CalendarFreeTextEditor;
    await editor.open(Object.assign({ writable: true, inWriteWindow: true, cell }, ANCHOR));
    await settle();
    // The fake DOM's textarea has no value of its own: give it the text the editor was opened with.
    for (const area of doc.querySelectorAll('textarea')) if (typeof area.value !== 'string') area.value = 'stored';
    const press = (target) => doc.dispatch(typeof page.win.PointerEvent === 'function' ? 'pointerdown' : 'mousedown', target, { button: 0 });
    return { page, doc, editor, elsewhere, press };
}

test('page: a press in the clash dialog or on its backdrop leaves an open clean Free Text editor alone; a press elsewhere closes it', async () => {
    const p = await pageWithOpenEditor();
    assert.equal(p.editor.isOpen(), true, 'the premise: the editor is open');

    // The dialog's own elements, as calendar-clash-dialog.js builds them (the class names are pinned below).
    const inside = node(p.doc, 'button', { class: 'cal-clash__confirm' }, []);
    const dialog = node(p.doc, 'div', { class: 'cal-clash', role: 'dialog' }, [inside]);
    const backdrop = node(p.doc, 'div', { class: 'cal-clash-backdrop' }, []);
    p.doc.body.appendChild(backdrop);
    p.doc.body.appendChild(dialog);

    p.press(inside); await settle();
    assert.equal(p.editor.isOpen(), true, 'a press on a dialog button');
    p.press(dialog); await settle();
    assert.equal(p.editor.isOpen(), true, 'a press on the dialog');
    p.press(backdrop); await settle();
    assert.equal(p.editor.isOpen(), true, 'a press on the backdrop');

    const outside = p.press(p.elsewhere); await settle();
    assert.deepEqual(outside.errors, []);
    assert.equal(p.editor.isOpen(), false, 'the control: a press anywhere else is "outside"');
});

test('page: the class names the editor exempts are the ones the dialog draws', () => {
    const dialog = fs.readFileSync(jsPath('calendar-clash-dialog.js'), 'utf8');
    assert.match(dialog, /el\('div', 'cal-clash-backdrop'\)/);
    assert.match(dialog, /el\('div', 'cal-clash'\)/);
});
