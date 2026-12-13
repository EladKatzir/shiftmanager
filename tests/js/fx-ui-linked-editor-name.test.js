'use strict';
/**
 * FX-UI item 4 (browser findings B1-F1 / B1-F2): an editor opened from the OTHER view's chip names only the day.
 *
 * SH-02: a chip's contextual indicator opens the anchor the chip LINKS to - from a By Person chip the SLOT of its shift type (B1-F1),
 * from a By Shift chip the DAY of the person on the chip (B1-F2). The grid of the page the user is on has no row for that anchor, so
 * `describe()` found no row label and the editor's header / accessible name said only "2026-12-21": which shift, or which person, the
 * text belongs to was nowhere on the screen.
 *
 * The fix names the anchor from the chip it was opened from. The server already renders what is needed, and nothing new is added to
 * the markup: the chip's own name element (`.excel-calendar__assignment-name`: the shift's name on a By Person chip, the person's on a
 * By Shift chip) selected by the `data-shift-type-id` / `data-user-id` the chip carries and the anchor's target. The name is read with
 * textContent and written with textContent.
 *
 *   1. the pure rule `linkedNameOf(anchor, chips)`;
 *   2. the real editor in a fake page: the header (`.cal-ft-editor__where`) and the accessible names of the dialog and its text box.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const { jsPath } = require('./helpers');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');
const { withRealClassList } = require('./helpers/real_classlist.js');

const editorCore = () => require(jsPath('calendar-freetext-editor.js'));
const settle = async (n) => { for (let i = 0; i < (n || 10); i++) await new Promise((r) => setImmediate(r)); };
const SCOPE = 'shifts:1:1';
const DATE = '2026-12-21';

// ---- 1. the pure rule -----------------------------------------------------------------------------------------------------------

const chip = (shiftTypeId, userId, name) => ({ shiftTypeId: String(shiftTypeId), userId: String(userId), name });

test('linkedNameOf: a slot anchor (opened from a By Person chip) is named by the shift of the chip with that shift type', () => {
    const { linkedNameOf } = editorCore();
    const chips = [chip(101, 20, 'Evening'), chip(100, 20, 'Morning')];
    assert.equal(linkedNameOf({ scope: SCOPE, kind: 'slot', date: DATE, target: 100 }, chips), 'Morning');
    assert.equal(linkedNameOf({ scope: SCOPE, kind: 'slot', date: DATE, target: 101 }, chips), 'Evening');
});

test('linkedNameOf: a person-day anchor (opened from a By Shift chip) is named by the person of the chip with that user', () => {
    const { linkedNameOf } = editorCore();
    const chips = [chip(100, 21, 'Avi'), chip(100, 20, 'Dana')];
    assert.equal(linkedNameOf({ scope: SCOPE, kind: 'person', date: DATE, target: 20 }, chips), 'Dana');
    assert.equal(linkedNameOf({ scope: SCOPE, kind: 'person', date: DATE, target: 21 }, chips), 'Avi');
});

test('linkedNameOf: nothing to say stays empty - no chip of that id, a chip without a name, another kind, no input', () => {
    const { linkedNameOf } = editorCore();
    assert.equal(linkedNameOf({ kind: 'slot', target: 999 }, [chip(100, 20, 'Morning')]), '');
    assert.equal(linkedNameOf({ kind: 'slot', target: 100 }, [chip(100, 20, '')]), '', 'a remove / add-trainee button carries the ids but no name');
    assert.equal(linkedNameOf({ kind: 'header', target: 0 }, [chip(0, 0, 'x')]), '');
    assert.equal(linkedNameOf({ kind: 'note', target: 100 }, [chip(100, 20, 'x')]), '');
    assert.equal(linkedNameOf(null, [chip(100, 20, 'x')]), '');
    assert.equal(linkedNameOf({ kind: 'slot', target: 100 }, null), '');
    assert.equal(linkedNameOf({ kind: 'slot', target: 100 }, []), '');
});

test('linkedNameOf: a chip whose name is empty does not hide a later chip of the same id that has one', () => {
    const { linkedNameOf } = editorCore();
    assert.equal(linkedNameOf({ kind: 'slot', target: 100 }, [chip(100, 20, ''), chip(100, 21, 'Morning')]), 'Morning');
});

test('linkedNameOf: ids are compared as the numbers they are ("100" and 100 are the same shift type)', () => {
    const { linkedNameOf } = editorCore();
    assert.equal(linkedNameOf({ kind: 'slot', target: 100 }, [{ shiftTypeId: '100', userId: '', name: 'Morning' }]), 'Morning');
    assert.equal(linkedNameOf({ kind: 'slot', target: '100' }, [{ shiftTypeId: '100', userId: '', name: 'Morning' }]), 'Morning');
    assert.equal(linkedNameOf({ kind: 'slot', target: 10 }, [{ shiftTypeId: '100', userId: '', name: 'Morning' }]), '', 'no prefix matching');
});

// ---- 2. the real editor ---------------------------------------------------------------------------------------------------------

/**
 * One grid of the Shifts page with one cell that holds a chip with a context indicator.
 *   byPerson: the row is a person row (`user-20`, anchor kind person) and the chip names its SHIFT; else a shift row (`shift-100`,
 *             anchor kind slot) and the chip names its PERSON. Either way the chip links to the OTHER anchor kind (SH-02).
 *   chipName: the text of the chip's name element ('' = no name element at all)
 */
async function openFromIndicator(options) {
    const o = Object.assign({ byPerson: true, chipName: 'Morning', rowLabel: null, extraChips: [] }, options || {});
    const page = createPage({ touch: false });
    const doc = page.doc;
    withRealClassList(doc);
    doc.documentElement.setAttribute('data-calendar-modes', 'on');
    page.win.matchMedia = (query) => ({ matches: /any-pointer:\s*fine/.test(query) });      // a desktop: the floating editor, not the full-screen one
    page.win.PointerEvent = function PointerEvent() { };
    page.win.getSelection = () => null;
    const text = (cls, value) => { const s = node(doc, 'span', { class: cls }); s.textContent = value; return s; };

    const indicator = node(doc, 'button', { type: 'button', class: 'cal-ctx-ind', 'aria-label': 'Has notes or text for this day or shift' });
    const chipParts = [];
    if (o.chipName) chipParts.push(text('excel-calendar__assignment-name', o.chipName));
    chipParts.push(node(doc, 'button', { type: 'button', class: 'excel-calendar__remove-btn', 'data-assignment-id': '11', 'data-shift-type-id': '100', 'data-user-id': '20' }));
    chipParts.push(indicator);
    const chipEl = node(doc, 'div', { class: 'excel-calendar__assignment', 'data-assignment-id': '11', 'data-user-id': '20', 'data-shift-type-id': '100' }, chipParts);
    const others = o.extraChips.map((c, i) => node(doc, 'div', { class: 'excel-calendar__assignment', 'data-assignment-id': String(30 + i), 'data-user-id': String(c.userId), 'data-shift-type-id': String(c.shiftTypeId) },
        [text('excel-calendar__assignment-name', c.name)]));
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': DATE },
        [node(doc, 'div', { class: 'excel-calendar__cell-content' }, others.concat([chipEl]))]);
    const rowAttrs = o.byPerson
        ? { 'data-row-id': 'user-20', 'data-anchor-kind': 'person', 'data-anchor-target': '20' }
        : { 'data-row-id': 'shift-100', 'data-anchor-kind': 'slot', 'data-anchor-target': '100' };
    const label = text('excel-calendar__row-label-name', o.rowLabel === null ? (o.byPerson ? 'Dana (row)' : 'Morning (row)') : o.rowLabel);
    const row = node(doc, 'tr', rowAttrs, [node(doc, 'td', { class: 'excel-calendar__row-label' }, [label]), cell]);
    const header = node(doc, 'th', { class: 'excel-calendar__header-day', 'data-date': DATE },
        [text('excel-calendar__day-name', 'Mon'), text('excel-calendar__day-date', '21/12')]);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'shifts', 'data-annotation-scope': SCOPE, 'data-annotations-enabled': '' },
        [node(doc, 'table', {}, [node(doc, 'thead', {}, [node(doc, 'tr', {}, [header])]), node(doc, 'tbody', {}, [row])])]);
    doc.body.appendChild(grid);

    const opened = [];
    const opening = { text: '', version: 0, save: async () => ({ ok: true, noChange: true }), release() { } };
    page.win.CalendarAnnotations = {
        anchorOf: () => null,
        readCell: async (anchor) => { opened.push(anchor); return { ok: true, canWrite: true, text: '', version: 0, opening, updatedByName: null, updatedAt: null }; },
        view: () => ({ scopeKey: SCOPE }), setHooks() { }, failures: () => [], clearFailure() { }, isSaving: () => false,
        normalizeText: (x) => String(x == null ? '' : x)
    };
    page.win.CalendarEditGuard = { register() { return true; }, unregister() { }, hasUnsavedWork: () => false, saveAll: async () => true, navigate: async () => true };
    page.win.CalendarModes = { registerActivation() { }, onChange() { }, routeFor: () => 'none', activate() { } };
    loadScripts(page, ['calendar-freetext-editor.js']);
    domContentLoaded(page);

    doc.dispatch('click', indicator, { button: 0 });
    await settle();
    const overlay = doc.querySelector('.cal-ft-editor');
    return {
        page, doc, overlay, opened, cell, indicator,
        where: () => overlay.querySelector('.cal-ft-editor__where').textContent,
        label: () => overlay.getAttribute('aria-label'),
        boxLabel: () => overlay.querySelector('textarea').getAttribute('aria-label')
    };
}

test('page, By Person: the slot editor opened from a chip names the SHIFT (B1-F1)', async () => {
    const p = await openFromIndicator({ byPerson: true, chipName: 'Morning' });
    assert.equal(p.opened.length, 1);
    assert.deepEqual({ kind: p.opened[0].kind, target: p.opened[0].target, date: p.opened[0].date }, { kind: 'slot', target: 100, date: DATE }, 'the premise: it is the slot that opened');
    assert.ok(p.overlay && !p.overlay.hidden, 'the editor is shown');
    assert.equal(p.where(), 'Morning, Mon 21/12', 'the shift, then the day');
    assert.equal(p.label(), 'Free text: Morning, Mon 21/12', 'the dialog\'s accessible name carries it');
    assert.equal(p.boxLabel(), 'Free text: Morning, Mon 21/12', 'and so does the text box');
});

test('page, By Shift: the person-day editor opened from a chip names the PERSON (B1-F2)', async () => {
    const p = await openFromIndicator({ byPerson: false, chipName: 'Dana' });
    assert.deepEqual({ kind: p.opened[0].kind, target: p.opened[0].target }, { kind: 'person', target: 20 }, 'the premise: it is the person day that opened');
    assert.equal(p.where(), 'Dana, Mon 21/12');
    assert.equal(p.label(), 'Free text: Dana, Mon 21/12');
});

test('page: the name is the chip OF THE ANCHOR - other chips in the same cell do not lend theirs', async () => {
    const byPerson = await openFromIndicator({ byPerson: true, chipName: 'Morning', extraChips: [{ shiftTypeId: 101, userId: 20, name: 'Evening' }] });
    assert.equal(byPerson.where(), 'Morning, Mon 21/12');
    const byShift = await openFromIndicator({ byPerson: false, chipName: 'Dana', extraChips: [{ shiftTypeId: 100, userId: 21, name: 'Avi' }] });
    assert.equal(byShift.where(), 'Dana, Mon 21/12');
});

test('page: the name is text - markup in a name is shown as typed, never parsed', async () => {
    const p = await openFromIndicator({ byPerson: false, chipName: '<b>Dana</b> & "co"' });
    assert.equal(p.where(), '<b>Dana</b> & "co", Mon 21/12');
    assert.equal(p.overlay.querySelector('.cal-ft-editor__where').children.length, 0, 'no element was created from it');
});

test('page: a chip with no name element leaves the day alone (today\'s header)', async () => {
    const p = await openFromIndicator({ byPerson: true, chipName: '' });
    assert.equal(p.where(), 'Mon 21/12');
});

test('page: the row label of the page the user is on is NOT what names a linked anchor (it names the OTHER thing)', async () => {
    const p = await openFromIndicator({ byPerson: true, chipName: 'Morning', rowLabel: 'Dana (row)' });
    assert.ok(!p.where().includes('Dana'), 'a By Person row is the person; the slot is the shift');
});

test('page: an editor opened from the grid\'s own pencil is unchanged - it still names the row', async () => {
    const p = await openFromIndicator({ byPerson: false, chipName: 'Dana' });
    // close the linked editor, then open the shift row's own cell through its pencil
    p.page.win.CalendarFreeTextEditor.close();
    await settle();
    const pencil = node(p.doc, 'button', { type: 'button', class: 'cal-annot__edit' });
    p.cell.appendChild(pencil);
    p.page.win.CalendarAnnotations.anchorOf = (el) => (el && typeof el.closest === 'function' && el.closest('td.excel-calendar__cell[data-date]') === p.cell
        ? { scope: SCOPE, kind: 'slot', date: DATE, target: 100, writable: true, inWriteWindow: true, cell: p.cell } : null);
    p.doc.dispatch('click', pencil, { button: 0 });
    await settle();
    assert.equal(p.overlay.querySelector('.cal-ft-editor__where').textContent, 'Morning (row), Mon 21/12');
});
