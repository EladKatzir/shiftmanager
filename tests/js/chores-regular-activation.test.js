'use strict';
/**
 * CH-01 (switch on): on the Chores calendar a Regular click or tap on a person's day opens the Free Text editor when the
 * caller may write that row (own row, or any row for an AssignChores holder) and Add note (Cell Notes) otherwise - never a
 * dead editor, never the legacy note box. 05 section 9, "Regular click / tap per calendar":
 *
 *   Chores | writer (own row, or AssignChores) -> Free Text editor; otherwise Add note | same as click; `+` opens the sheet
 *
 * A Free Text mode press on a row the caller may not write shows the hint AND opens Add note. Everything else is what it was:
 * Quick Entry mode, Enter (the sheet), F2 (the editor, or the hint), the other calendars, a Chores page whose calendar the
 * caller may not view, and the switch off.
 *
 * The REAL calendar-modes.js (the router), calendar-freetext-editor.js (it consumes the route at the window capture phase)
 * and calendar-bottom-sheet.js (it opens only for the answer 'sheet') run together in the fake page. The annotation runtime
 * and the notes panel are recorders: only WHAT is opened matters here.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node, PageElement } = require('./helpers/page_dom.js');

// The editor's click handler asks `closest('#enterDraftBtn, ...')`; the fake selector engine has no `#id` (test-local).
if (!PageElement.prototype.matchesWithIds) {
    const matches = PageElement.prototype.matches;
    PageElement.prototype.matchesWithIds = true;
    PageElement.prototype.matches = function (selector) {
        return matches.call(this, String(selector).replace(/#([\w-]+)/g, '[id="$1"]'));
    };
}

const SCRIPTS = ['calendar-modes.js', 'calendar-freetext-editor.js', 'calendar-bottom-sheet.js'];
const ME = 51;
const COLLEAGUE = 52;

/**
 * A Chores page of an employee: own row writable, a colleague's row not, and a row that is no annotation anchor.
 *   calendar     'chores:1' | 'shifts:1:1' (the page configuration's calendar key and scope)
 *   scope        false = the caller may not view the calendar (no scope on the selector, no anchors on the rows)
 *   mode         the stored mode
 *   finePointer  a mouse is present
 *   inWindow     the cell's date is inside the write window
 */
function makePage(options) {
    const o = Object.assign({ calendar: 'chores:1', scope: true, mode: 'regular', finePointer: true, modesOn: true, inWindow: true }, options || {});
    const page = createPage({ touch: true, pathname: '/Calendar/Chores' });
    const doc = page.doc;
    page.win.matchMedia = (query) => ({
        matches: /any-pointer:\s*fine/.test(query) ? o.finePointer : /pointer:\s*coarse/.test(query) ? !o.finePointer : false
    });
    page.win.PointerEvent = function PointerEvent() { };
    page.win.getSelection = () => null;
    page.win.sessionStorage = { getItem: () => null, setItem() { }, removeItem() { } };
    const scope = o.scope ? o.calendar : '';
    if (o.modesOn) {
        doc.documentElement.setAttribute('data-calendar-modes', 'on');
        const option = (mode) => node(doc, 'button', { type: 'button', role: 'radio', 'data-calendar-mode-option': mode });
        doc.body.appendChild(node(doc, 'div', {
            id: 'calendarModeSelector', class: 'cal-mode-selector', 'data-scope': scope, 'data-calendar-key': scope, 'data-mode': o.mode,
            'data-free-text-available': o.scope ? 'true' : 'false', 'data-quick-entry-available': 'true', 'data-can-assign': 'true',
            'data-legacy-chore-note-mode': 'false'
        }, [option('regular'), option('quickEntry'), option('freeText')]));
    }
    const makeRow = (rowId, anchor) => {
        const content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, []);
        const chip = node(doc, 'div', { class: 'excel-calendar__assignment', 'data-assignment-id': '9' }, []);
        const plus = node(doc, 'button', { type: 'button', class: 'excel-calendar__add-btn' });
        const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-21', 'data-row-id': rowId, tabindex: '0' }, [content, chip, plus]);
        const attrs = { 'data-row-id': rowId };
        if (anchor && o.scope) Object.assign(attrs, { 'data-anchor-kind': 'person', 'data-anchor-target': String(anchor.target), 'data-anchor-writable': String(anchor.writable) });
        const label = node(doc, 'span', { class: 'excel-calendar__row-label-name' });
        label.textContent = rowId;
        const row = node(doc, 'tr', attrs, [node(doc, 'td', { class: 'excel-calendar__row-label' }, [label]), cell]);
        return { row, cell, content, chip, plus };
    };
    const mine = makeRow('user-' + ME, { target: ME, writable: true });
    const theirs = makeRow('user-' + COLLEAGUE, { target: COLLEAGUE, writable: false });
    const plain = makeRow('other-1', null);
    const gridAttrs = { class: 'excel-calendar', 'data-calendar-type': o.calendar.split(':')[0] };
    if (o.scope && o.modesOn) Object.assign(gridAttrs, { 'data-annotation-scope': scope, 'data-annotations-enabled': '' });
    doc.body.appendChild(node(doc, 'div', gridAttrs, [node(doc, 'table', {}, [node(doc, 'tbody', {}, [mine.row, theirs.row, plain.row])])]));

    const reads = [];
    const notes = [];
    const toasts = [];
    // The runtime's anchorOf, as calendar-annotations.js reads it from the server-rendered row.
    page.win.CalendarAnnotations = {
        anchorOf(el) {
            const cell = el && typeof el.closest === 'function' ? el.closest('td[data-date]') : null;
            const row = cell ? cell.closest('tr[data-anchor-kind]') : null;
            if (!row) return null;
            return {
                scope, kind: row.getAttribute('data-anchor-kind'), date: cell.getAttribute('data-date'),
                target: parseInt(row.getAttribute('data-anchor-target'), 10),
                writable: row.getAttribute('data-anchor-writable') === 'true', inWriteWindow: o.inWindow, version: 0, cell
            };
        },
        readCell: (anchor) => { reads.push(anchor.target); return new Promise(() => { }); },
        view: () => ({ scopeKey: scope }), setHooks() { }, failures: () => [], clearFailure() { }, isSaving: () => false,
        normalizeText: (x) => String(x == null ? '' : x)
    };
    page.win.CalendarEditGuard = { register() { }, unregister() { }, hasUnsavedWork: () => false, saveAll: async () => true, navigate: async () => true };
    page.win.CalendarCellNotes = { addNote(anchor, opts) { notes.push({ anchor, opts }); }, isOpen: () => false };
    page.win.Toast = { info: (m) => toasts.push(m), warning: (m) => toasts.push(m), success() { }, error: (m) => toasts.push(m) };
    loadScripts(page, SCRIPTS);
    domContentLoaded(page);

    return Object.assign(page, {
        mine, theirs, plain, reads, notes, toasts,
        sheetOpen: () => !!page.win.CalendarBottomSheet.isOpen(),
        press(target, pointerType) {
            doc.dispatch('pointerdown', target, { pointerType });
            if (pointerType === 'touch') doc.dispatch('touchstart', target);
            return doc.dispatch('click', target, { button: 0 });
        },
        key(target, key, init) { return doc.dispatch('keydown', target, Object.assign({ key }, init || {})); }
    });
}

function noteAnchor(p) {
    assert.equal(p.notes.length, 1, 'Add note is opened exactly once');
    const a = p.notes[0].anchor;
    return { scope: a.scope, kind: a.kind, date: a.date, target: a.target };
}

for (const pointer of ['mouse', 'touch']) {
    const device = pointer === 'mouse' ? { finePointer: true } : { finePointer: false };

    describe('CH-01: Chores, Regular mode, a ' + pointer + ' press on a cell body', () => {
        it('own row (writable): the Free Text editor opens - no note panel, no hint, no sheet', () => {
            const p = makePage(device);
            const e = p.press(p.mine.content, pointer);
            assert.deepEqual(e.errors, []);
            assert.deepEqual(p.reads, [ME], 'the editor started to open on the caller\'s own day');
            assert.equal(p.notes.length, 0);
            assert.deepEqual(p.toasts, []);
            assert.equal(p.sheetOpen(), false);
            assert.equal(e.defaultPrevented, true);
        });

        it('a colleague\'s row (not writable): Add note opens on that person\'s day - no editor, no hint, no sheet', () => {
            const p = makePage(device);
            const e = p.press(p.theirs.content, pointer);
            assert.deepEqual(e.errors, []);
            assert.deepEqual(noteAnchor(p), { scope: 'chores:1', kind: 'person', date: '2026-12-21', target: COLLEAGUE });
            assert.equal(p.notes[0].opts.opener, p.theirs.cell, 'the focus returns to the cell');
            assert.deepEqual(p.reads, [], 'never a dead editor');
            assert.deepEqual(p.toasts, []);
            assert.equal(p.sheetOpen(), false);
        });

        it('the + button keeps its own meaning (the sheet), and a chip keeps its own click', () => {
            const p = makePage(device);
            p.press(p.mine.plus, pointer);
            assert.equal(p.sheetOpen(), true);
            assert.deepEqual(p.reads, []);
            const q = makePage(device);
            const e = q.press(q.mine.chip, 'mouse');
            assert.deepEqual(q.reads, []);
            assert.equal(q.notes.length, 0);
            assert.equal(e.defaultPrevented, false);
        });

        it('a row that is no annotation anchor is left as it was', () => {
            const p = makePage(device);
            const e = p.press(p.plain.content, pointer);
            assert.deepEqual(p.reads, []);
            assert.equal(p.notes.length, 0);
            assert.equal(p.sheetOpen(), pointer === 'touch', 'a tap still opens the sheet, a click only selects');
            if (pointer === 'mouse') assert.equal(e.defaultPrevented, false);
        });

        it('a calendar the caller may not view: nothing new (a tap opens the sheet as today)', () => {
            const p = makePage(Object.assign({ scope: false }, device));
            p.press(p.mine.content, pointer);
            assert.deepEqual(p.reads, []);
            assert.equal(p.notes.length, 0);
            assert.equal(p.sheetOpen(), pointer === 'touch');
        });

        it('own row outside the write window: the hint, nothing opens', () => {
            const p = makePage(Object.assign({ inWindow: false }, device));
            p.press(p.mine.content, pointer);
            assert.deepEqual(p.reads, []);
            assert.equal(p.notes.length, 0);
            assert.equal(p.toasts.length, 1);
        });
    });
}

describe('CH-01: Chores, the other modes and keys', () => {
    it('Free Text mode, own row: the editor', () => {
        const p = makePage({ mode: 'freeText' });
        p.press(p.mine.content, 'mouse');
        assert.deepEqual(p.reads, [ME]);
        assert.equal(p.notes.length, 0);
    });

    it('Free Text mode, a read-only row: the hint AND Add note', () => {
        const p = makePage({ mode: 'freeText' });
        p.press(p.theirs.content, 'mouse');
        assert.deepEqual(p.reads, []);
        assert.equal(p.toasts.length, 1, 'the hint "you cannot write free text here"');
        assert.deepEqual(noteAnchor(p), { scope: 'chores:1', kind: 'person', date: '2026-12-21', target: COLLEAGUE });
    });

    it('Free Text mode, a touch tap on a read-only row: the hint and Add note, no sheet', () => {
        const p = makePage({ mode: 'freeText', finePointer: false });
        p.press(p.theirs.content, 'touch');
        assert.equal(p.toasts.length, 1);
        assert.equal(p.notes.length, 1);
        assert.equal(p.sheetOpen(), false);
    });

    it('Quick Entry mode: a mouse click is Quick Entry\'s (no editor, no note panel)', () => {
        const p = makePage({ mode: 'quickEntry' });
        assert.equal(p.win.CalendarModes.effective(), 'quickEntry');
        const e = p.press(p.mine.content, 'mouse');
        assert.equal(p.win.CalendarModes.routeFor(e, p.mine.cell), 'quickEntry');
        assert.deepEqual(p.reads, []);
        assert.equal(p.notes.length, 0);
    });

    it('Regular mode, Enter on a cell: still the sheet\'s key (the router answers "sheet")', () => {
        const p = makePage();
        const e = p.key(p.mine.cell, 'Enter');
        assert.equal(p.win.CalendarModes.routeFor(e, p.mine.cell), 'sheet');
        assert.deepEqual(p.reads, []);
        assert.equal(p.notes.length, 0);
    });

    it('F2 on a read-only row: the hint only (Shift+F2 is the Add note key)', () => {
        const p = makePage();
        p.key(p.theirs.cell, 'F2');
        assert.equal(p.toasts.length, 1);
        assert.equal(p.notes.length, 0);
        p.key(p.theirs.cell, 'F2', { shiftKey: true });
        assert.equal(p.notes.length, 1);
    });

    it('F2 on the own row: the editor, in Regular mode too', () => {
        const p = makePage();
        p.key(p.mine.cell, 'F2');
        assert.deepEqual(p.reads, [ME]);
    });
});

describe('CH-01 fix round 1 (M-1): outside the write window nothing opens on a row the caller may not write', () => {
    for (const mode of ['regular', 'freeText']) {
        it(mode + ' mode, a colleague\'s row, a date outside the write window: the hint only - no Add note, no editor', () => {
            const p = makePage({ mode, inWindow: false });
            p.press(p.theirs.content, 'mouse');
            assert.equal(p.notes.length, 0, 'Add note does not open outside the write window');
            assert.deepEqual(p.reads, []);
            assert.equal(p.toasts.length, 1, 'the hint');
        });
    }
});

describe('CH-01: the other calendars and the switch keep their behaviour', () => {
    it('Shifts, Regular mode: a mouse click only selects and a tap opens the sheet', () => {
        const p = makePage({ calendar: 'shifts:1:1' });
        const e = p.press(p.mine.content, 'mouse');
        assert.equal(p.win.CalendarModes.routeFor(e, p.mine.cell), 'none');
        assert.deepEqual(p.reads, []);
        assert.equal(p.notes.length, 0);
        const q = makePage({ calendar: 'shifts:1:1', finePointer: false });
        q.press(q.mine.content, 'touch');
        assert.equal(q.sheetOpen(), true);
        assert.deepEqual(q.reads, []);
    });

    it('Shifts, Free Text mode, a read-only row: the hint only, as before (Add note there is not this task\'s)', () => {
        const p = makePage({ calendar: 'shifts:1:1', mode: 'freeText' });
        p.press(p.theirs.content, 'mouse');
        assert.equal(p.toasts.length, 1);
        assert.equal(p.notes.length, 0);
    });

    it('the switch off: the router answers nothing and a tap opens the sheet as it always did', () => {
        const p = makePage({ modesOn: false, finePointer: false });
        p.press(p.mine.content, 'touch');
        assert.equal(p.sheetOpen(), true);
        assert.deepEqual(p.reads, []);
        assert.equal(p.notes.length, 0);
    });
});
