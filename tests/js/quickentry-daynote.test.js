'use strict';
/**
 * SH-03 (switch on): Quick Entry "Add day note" on the Shifts calendar opens the HEADER editor instead of writing a legacy day note.
 *
 *   assigner (the header anchor is writable and inside the write window) -> CalendarFreeTextEditor.open(header, { pendingText, pendingMode: 'ask' })
 *   everyone else                                                        -> CalendarCellNotes.addNote(header, { pendingText, opener })
 *   switch off (modes off)                                               -> quickAddDayNote(date, text): today's legacy create, untouched
 *
 * The action stays an explicit pick as P0-03 defined it: Tab commits only an item the user CHOSE (arrow keys / pointer); Enter commits the
 * auto-selected item as it always did - and for this item that now only OPENS an editor: nothing is written until the user saves there.
 * Inside a Shifts draft the item is offered (the editor stages through the draft transport, UI-06) while a typed time-off keyword keeps its hint.
 *
 * The REAL calendar-quick-entry.js runs in the fake page (tests/js/helpers/page_dom.js). The annotation runtime, the editor and the notes panel
 * are recorders (only WHAT is opened matters here); element-level listeners are recorded by a test-local element class, because the shared fake
 * does not track them.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node, PageElement, PageEvent } = require('./helpers/page_dom.js');

const SCOPE = 'shifts:1:2';
const DATE = '2026-12-21';
const HEBREW_DAY_AT = 'יום בים';                  // DEF-HEQE: no space after "יום ב", so it is NOT the "day at" keyword

class LiveElement extends PageElement {
    constructor(doc, tag) { super(doc, tag); this.handlers = []; }
    addEventListener(type, fn) { this.handlers.push({ type, fn }); }
    removeEventListener(type, fn) { this.handlers = this.handlers.filter((h) => !(h.type === type && h.fn === fn)); }
    remove() { if (this.parentNode) this.parentNode.removeChild(this); }
    scrollIntoView() { }
}

/**
 * A Shifts page.
 *   modesOn     <html data-calendar-modes="on"> (the switch)
 *   writable    the header anchor's write flag (assigner); inWriteWindow likewise
 *   draft       a Shifts draft is active (window.__draftSessionId)
 *   editor / notes / annotations   false = that module is not on the page
 *   rowId       the cell's row (shift-5 = By Shift, user-51 = By Person)
 *   readOnly    the grid carries data-readonly="true" (a viewer without write permission)
 */
function makePage(options) {
    const o = Object.assign({
        modesOn: true, writable: true, inWriteWindow: true, draft: false, editor: true, notes: true, annotations: true,
        rowId: 'shift-5', canEnterTimeOff: false, openResult: true, readOnly: false
    }, options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/Shifts' });
    const doc = page.doc;
    const win = page.win;
    doc.createElement = (tag) => new LiveElement(doc, tag);
    if (o.modesOn) {
        doc.documentElement.setAttribute('data-calendar-modes', 'on');
        doc.body.appendChild(node(doc, 'div', {
            id: 'calendarModeSelector', 'data-scope': SCOPE, 'data-calendar-key': SCOPE, 'data-mode': 'quickEntry',
            'data-free-text-available': 'true', 'data-quick-entry-available': 'true', 'data-can-assign': o.writable ? 'true' : 'false'
        }));
    }

    const header = node(doc, 'th', { class: 'excel-calendar__header-day', 'data-date': DATE });
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': DATE, 'data-row-id': o.rowId, tabindex: '0' });
    const cell2 = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-22', 'data-row-id': o.rowId, tabindex: '0' });
    const grid = node(doc, 'div', Object.assign({ class: 'excel-calendar', 'data-calendar-type': 'shifts' }, o.readOnly ? { 'data-readonly': 'true' } : {}), [
        node(doc, 'table', {}, [
            node(doc, 'thead', {}, [node(doc, 'tr', {}, [header])]),
            node(doc, 'tbody', {}, [node(doc, 'tr', { 'data-row-id': o.rowId }, [cell, cell2])])
        ])
    ]);
    doc.body.appendChild(grid);

    win.MutationObserver = function MutationObserver() { this.observe = () => { }; this.disconnect = () => { }; };
    win.localStorage = { getItem: () => null, setItem() { } };
    win.matchMedia = (query) => ({ matches: /any-pointer:\s*fine/.test(query) });
    win.CalendarBottomSheet = {
        extractCellData: (c) => ({ rowId: c.getAttribute('data-row-id'), date: c.getAttribute('data-date'), mode: 'shift', canEnterTimeOff: o.canEnterTimeOff })
    };
    win.fetch = () => Promise.resolve({ ok: true, status: 200, json: async () => ({ success: true, items: [] }), text: async () => '' });
    if (o.draft) win.__draftSessionId = 12;

    const calls = { editor: [], notes: [], legacy: [], toasts: [], anchorOf: [] };
    const gate = { resolve: null };
    if (o.annotations) {
        win.CalendarAnnotations = {
            anchorOf(el) {
                calls.anchorOf.push(el);
                if (el !== header) return null;
                return { scope: SCOPE, kind: 'header', date: DATE, target: 0, writable: o.writable, inWriteWindow: o.inWriteWindow, version: null, cell: header };
            }
        };
    }
    if (o.editor) {
        win.CalendarFreeTextEditor = {
            open(anchor, opts) {
                calls.editor.push({ anchor, opts });
                if (o.openResult === 'pending') return new Promise((resolve) => { gate.resolve = resolve; });
                return Promise.resolve(o.openResult);
            }
        };
    }
    if (o.notes) {
        win.CalendarCellNotes = {
            addNote(anchor, opts) {
                calls.notes.push({ anchor, opts });
                return Promise.resolve(true);
            }
        };
    }
    win.quickAddDayNote = (date, text) => { calls.legacy.push({ date, text }); return Promise.resolve(); };
    win.showToast = (message, kind) => { calls.toasts.push({ message, kind }); };

    loadScripts(page, ['calendar-quick-entry.js']);
    domContentLoaded(page);
    win.CalendarQuickEntry.setActive(true);

    const api = Object.assign(page, {
        calls, header, cell, cell2, grid, gate,
        input: () => doc.querySelector('.quick-entry-input'),
        items: () => doc.querySelectorAll('.quick-entry-dropdown [role="option"]'),
        dayNoteItem: () => doc.querySelector('.quick-entry-item--day-note'),
        hints: () => doc.querySelectorAll('.quick-entry-draft-disabled'),
        fire(el, type, init) {
            const event = new PageEvent(type, Object.assign({ key: undefined, repeat: false }, init || {}));
            event.target = el;
            event.preventDefault = () => { event.defaultPrevented = true; };
            for (const h of el.handlers.slice()) if (h.type === type) h.fn.call(el, event);
            return event;
        },
        /** Opens Quick Entry on a cell and types `text` (the `input` event is what the dropdown listens to). */
        type(text, target) {
            win.CalendarQuickEntry.activateCell(target || cell, {});
            const input = api.input();
            input.value = text;
            api.fire(input, 'input');
            return input;
        },
        key(key, init) { return api.fire(api.input(), 'keydown', Object.assign({ key }, init || {})); },
        pick() { return api.fire(api.dayNoteItem(), 'mousedown'); }
    });
    return api;
}

const settle = () => new Promise((resolve) => setImmediate(resolve));
/** The identity of an anchor: what the editor / notes panel key on (the element refs and flags beside it do not matter here). */
const identity = (a) => ({ scope: a.scope, kind: a.kind, date: a.date, target: a.target });
const HEADER_IDENTITY = { scope: SCOPE, kind: 'header', date: DATE, target: 0 };

describe('SH-03: Quick Entry "Add day note" - switch on', () => {
    it('the option is offered for unmatched text on a By Shift cell, labelled "Add day note"', () => {
        const p = makePage();
        p.type('Fire drill 10:00');
        const item = p.dayNoteItem();
        assert.ok(item, 'the day-note option is in the dropdown');
        assert.match(item.textContent, /Add day note: "Fire drill 10:00"/);
    });

    it('an assigner picking it opens the HEADER Free Text editor with the pending text; nothing is written', async () => {
        const p = makePage({ writable: true });
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.equal(p.calls.editor.length, 1);
        assert.deepEqual(identity(p.calls.editor[0].anchor), HEADER_IDENTITY);
        assert.equal(p.calls.editor[0].anchor.cell, p.header, 'the editor sits over the header');
        assert.equal(p.calls.editor[0].opts.pendingText, 'Fire drill 10:00');
        assert.equal(p.calls.editor[0].opts.pendingMode, 'ask', 'saved text and the addition are shown separately - never auto-overwritten');
        assert.deepEqual(p.calls.notes, []);
        assert.deepEqual(p.calls.legacy, [], 'no legacy day note');
    });

    it('everyone else gets Add note on the header, with the pending text and the header as the opener', async () => {
        const p = makePage({ writable: false });
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.equal(p.calls.notes.length, 1);
        assert.deepEqual(identity(p.calls.notes[0].anchor), HEADER_IDENTITY);
        assert.equal(p.calls.notes[0].opts.pendingText, 'Fire drill 10:00');
        assert.equal(p.calls.notes[0].opts.opener, p.header);
        assert.deepEqual(p.calls.editor, []);
        assert.deepEqual(p.calls.legacy, []);
    });

    it('a writable header outside the write window goes to Add note too (the editor could not save there)', async () => {
        const p = makePage({ writable: true, inWriteWindow: false });
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.equal(p.calls.notes.length, 1);
        assert.deepEqual(p.calls.editor, []);
    });

    it('the text is trimmed and the date is the cell\'s; By Person cells work the same', async () => {
        const p = makePage({ rowId: 'user-51' });
        p.type('  Fire drill 10:00  ');
        p.pick();
        await settle();
        assert.equal(p.calls.editor[0].opts.pendingText, 'Fire drill 10:00');
        assert.equal(p.calls.editor[0].anchor.date, DATE);
    });

    it('the modules are looked up when the item is picked, not when Quick Entry loads', async () => {
        const p = makePage({ editor: false, notes: false });
        p.type('later');
        p.win.CalendarFreeTextEditor = { open(anchor, opts) { p.calls.editor.push({ anchor, opts }); return Promise.resolve(true); } };
        p.pick();
        await settle();
        assert.equal(p.calls.editor.length, 1);
    });

    it('the Quick Entry input closes once the editor is open', async () => {
        const p = makePage();
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.equal(p.input(), null);
    });

    it('when the editor could not open (it answers false) the Quick Entry input stays open with the typed text', async () => {
        const p = makePage({ openResult: false });
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.ok(p.input(), 'nothing is lost');
        assert.equal(p.input().value, 'Fire drill 10:00');
    });

    it('while the editor is still opening a second pick is ignored (one editor, one open)', async () => {
        const p = makePage({ openResult: 'pending' });
        p.type('Fire drill 10:00');
        p.pick();
        p.pick();
        p.key('Enter');
        assert.equal(p.calls.editor.length, 1);
        p.gate.resolve(true);
        await settle();
        assert.equal(p.input(), null);
    });

    it('with no header anchor, or neither the editor nor the notes panel on the page, nothing is written or requested: a hint, and the typed text stays', async () => {
        for (const options of [{ annotations: false }, { editor: false, notes: false }]) {
            const p = makePage(options);
            p.type('Fire drill 10:00');
            p.pick();
            await settle();
            assert.deepEqual(p.calls.legacy, [], 'the legacy create is not a fallback: the server refuses it with the switch on');
            assert.deepEqual(p.calls.editor, []);
            assert.deepEqual(p.calls.notes, []);
            assert.equal(p.calls.toasts.length, 1);
            assert.equal(p.calls.toasts[0].kind, 'warning');
            assert.ok(p.input(), 'the typed text is not lost');
            assert.equal(p.input().value, 'Fire drill 10:00');
        }
    });

    it('a header that is not an annotation anchor (anchorOf answers null) gets the same hint, no write', async () => {
        const p = makePage();
        p.win.CalendarAnnotations.anchorOf = () => null;
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.deepEqual(p.calls.legacy, []);
        assert.equal(p.calls.toasts.length, 1);
        assert.ok(p.input());
    });

    it('an editor that throws does not lose the text or block the next pick', async () => {
        const p = makePage();
        p.win.CalendarFreeTextEditor.open = () => { throw new Error('boom'); };
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.ok(p.input());
        assert.equal(p.input().value, 'Fire drill 10:00');
        p.win.CalendarFreeTextEditor.open = (anchor, opts) => { p.calls.editor.push({ anchor, opts }); return Promise.resolve(true); };
        p.pick();
        await settle();
        assert.equal(p.calls.editor.length, 1);
    });
});

describe('SH-03: P0-03 stays - Tab commits only a chosen item, Enter commits the auto-selected one (which now only opens an editor)', () => {
    it('Tab with the auto-selected fallback only advances: no editor, no note, no legacy write', async () => {
        const p = makePage();
        p.type('zzqq unmatched');
        p.key('Tab');
        await settle();
        assert.deepEqual(p.calls.editor, []);
        assert.deepEqual(p.calls.notes, []);
        assert.deepEqual(p.calls.legacy, []);
    });

    it('the Hebrew "יום בים" typed and Tab: nothing is opened or written (NT-40)', async () => {
        const p = makePage();
        p.type(HEBREW_DAY_AT);
        assert.ok(p.dayNoteItem(), 'it falls through to the day-note option (DEF-HEQE)');
        p.key('Tab');
        await settle();
        assert.deepEqual(p.calls.editor, []);
        assert.deepEqual(p.calls.legacy, []);
    });

    it('Tab after ArrowDown (an explicit choice of the only item) opens the editor', async () => {
        const p = makePage();
        p.type('zzqq unmatched');
        p.key('ArrowDown');
        p.key('Tab');
        await settle();
        assert.equal(p.calls.editor.length, 1);
        assert.equal(p.calls.editor[0].opts.pendingText, 'zzqq unmatched');
    });

    it('Enter on the auto-selected fallback opens the editor with the text - and writes nothing', async () => {
        const p = makePage();
        p.type(HEBREW_DAY_AT);
        p.key('Enter');
        await settle();
        assert.equal(p.calls.editor.length, 1);
        assert.equal(p.calls.editor[0].opts.pendingText, HEBREW_DAY_AT);
        assert.deepEqual(p.calls.legacy, []);
    });

    it('a held Enter (auto-repeat) never opens or confirms anything', async () => {
        const p = makePage();
        p.type('Fire drill 10:00');
        p.key('Enter', { repeat: true });
        await settle();
        assert.deepEqual(p.calls.editor, []);
    });
});

describe('SH-03: inside a Shifts draft', () => {
    it('the option is offered (the editor stages through the draft transport); picking it opens the editor', async () => {
        const p = makePage({ draft: true });
        p.type('Fire drill 10:00');
        assert.ok(p.dayNoteItem(), 'offered, not the grey hint');
        assert.equal(p.hints().length, 0);
        p.pick();
        await settle();
        assert.equal(p.calls.editor.length, 1);
        assert.equal(p.calls.toasts.length, 0, 'no "not part of a shift draft" refusal');
    });

    it('a non-assigner in a draft gets Add note (the notes panel stages through its draft hook)', async () => {
        const p = makePage({ draft: true, writable: false });
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.equal(p.calls.notes.length, 1);
        assert.deepEqual(p.calls.editor, []);
    });

    it('a typed time-off keyword on a people row keeps its draft hint: no live time-off, no day note', async () => {
        const p = makePage({ draft: true, rowId: 'user-51', canEnterTimeOff: true });
        p.type('vacation');
        assert.equal(p.dayNoteItem(), null);
        assert.equal(p.hints().length, 1);
        assert.equal(p.items().length, 0);
    });
});

describe('SH-03: switch off - Quick Entry is today\'s', () => {
    it('the option writes the legacy day note through quickAddDayNote, as before; no editor, no notes panel, no lookup', async () => {
        const p = makePage({ modesOn: false });
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.deepEqual(p.calls.legacy, [{ date: DATE, text: 'Fire drill 10:00' }]);
        assert.deepEqual(p.calls.editor, []);
        assert.deepEqual(p.calls.notes, []);
        assert.deepEqual(p.calls.anchorOf, [], 'the annotation runtime is never asked');
    });

    it('in a shifts draft with the switch off the option is still the grey hint, and picking nothing writes nothing', async () => {
        const p = makePage({ modesOn: false, draft: true });
        p.type('Fire drill 10:00');
        assert.equal(p.dayNoteItem(), null);
        assert.equal(p.hints().length, 1);
        p.key('Enter');
        await settle();
        assert.deepEqual(p.calls.legacy, []);
        assert.deepEqual(p.calls.editor, []);
    });

    it('Enter on the auto-selected fallback commits the legacy note, as P0-03 left it', async () => {
        const p = makePage({ modesOn: false });
        p.type('zzqq unmatched');
        p.key('Enter');
        await settle();
        assert.deepEqual(p.calls.legacy, [{ date: DATE, text: 'zzqq unmatched' }]);
    });
});

describe('FX-6 (QA-02b1 D2 / L1-13): Quick Entry "Add day note" on a read-only grid', () => {
    /** A reader's page: the grid is read-only and the header of this day has no band, so the annotation runtime names no anchor. */
    function readerPage(extra) {
        const p = makePage(Object.assign({ readOnly: true, writable: false }, extra || {}));
        p.win.CalendarAnnotations.anchorOf = () => null;
        return p;
    }

    it('says the calendar is read-only - not "the text could not be opened, try again" - and writes or opens nothing', async () => {
        const p = readerPage();
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.equal(p.calls.toasts.length, 1);
        assert.doesNotMatch(p.calls.toasts[0].message, /could not be opened|Try again/i, 'a reader is not asked to retry');
        assert.match(p.calls.toasts[0].message, /read-only/i);
        assert.equal(p.calls.toasts[0].kind, 'warning');
        assert.deepEqual(p.calls.editor, []);
        assert.deepEqual(p.calls.notes, []);
        assert.deepEqual(p.calls.legacy, []);
    });

    it('uses the localized read-only message when the page carries one', async () => {
        const p = readerPage();
        p.win.AppLocalizer = { QuickEntry_DayNoteReadOnly: 'LOCALIZED READ-ONLY' };
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.equal(p.calls.toasts[0].message, 'LOCALIZED READ-ONLY');
    });

    it('a reader whose header DOES have an anchor (a band with text) still gets Add note', async () => {
        const p = makePage({ readOnly: true, writable: false });
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.equal(p.calls.notes.length, 1, 'the read-only message is for the missing anchor only');
        assert.deepEqual(p.calls.toasts, []);
    });

    it('a writable page with no anchor keeps the "could not be opened" hint (it is a failure there, not a permission)', async () => {
        const p = makePage();
        p.win.CalendarAnnotations.anchorOf = () => null;
        p.type('Fire drill 10:00');
        p.pick();
        await settle();
        assert.equal(p.calls.toasts.length, 1);
        assert.match(p.calls.toasts[0].message, /could not be opened/i);
    });
});
