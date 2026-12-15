'use strict';
/**
 * PT-08 (owner ruling R165, planner decisions PD-5): in the Free Text editor the arrow keys are Excel-like.
 *
 * While the editor's text box is EMPTY every arrow moves to the neighbouring cell and opens its editor, exactly where Tab / Shift+Tab /
 * Enter / Shift+Enter would (Left / Right = Tab / Shift+Tab, mirrored in right-to-left pages; Up / Down = the same date in the previous /
 * next row). Once there is text the arrows are the caret's. Never routed during an IME composition, with a modifier held, in the
 * full-screen editor, or while a failure notice / conflict panel is showing.
 *
 *   1. the DOM-free key table (`keyAction`) over the shared case table tests/js/helpers/arrow_rule_cases.js (the same rows drive Quick Entry);
 *   2. the page rule: the REAL calendar-freetext-editor.js in the fake page (tests/js/helpers/page_dom.js): an empty box + ArrowDown reads
 *      the cell below, RTL ArrowLeft reads the LATER date, an IME composition never moves, a typed "x" keeps the caret, a saved note is
 *      not empty, and Alt+Arrow stays the period shortcut.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { jsPath } = require('./helpers');
const { createPage, loadScripts, domContentLoaded, node, PageElement, PageEvent } = require('./helpers/page_dom.js');
const { withRealClassList } = require('./helpers/real_classlist.js');
const cases = require('./helpers/arrow_rule_cases.js');

const editorCore = () => require(jsPath('calendar-freetext-editor.js'));

// ---- 1. the key table --------------------------------------------------------------------------------------------------------

function ctxOf(row) {
    return {
        empty: row.empty, rtl: row.rtl, composing: row.composing === 'state',
        fullscreen: row.fullscreen, alert: row.alert, panel: row.panel
    };
}

describe('PT-08: keyAction over the shared R165 case table', () => {
    const rows = cases.filter((row) => row.only !== 'qe');

    it('the table is big enough to mean something (the plan asks for at least 20 rows)', () => {
        assert.ok(rows.length >= 20, 'rows: ' + rows.length);
    });

    for (const row of rows) {
        it(row.name, () => {
            const { keyAction } = editorCore();
            const act = keyAction(cases.eventOf(row), ctxOf(row));
            if (row.expected) assert.deepEqual(act, { action: 'move', dir: row.expected });
            else assert.notEqual(act.action, 'move', 'the arrow must stay the box\'s own: ' + JSON.stringify(act));
        });
    }

    it('Alt+ArrowLeft / Alt+ArrowRight stay "swallow" (the page\'s period shortcut), empty box or not', () => {
        const { keyAction } = editorCore();
        for (const key of ['ArrowLeft', 'ArrowRight']) {
            for (const empty of [true, false]) {
                const act = keyAction({ key, altKey: true }, { empty, rtl: false });
                assert.deepEqual(act, { action: 'swallow' }, key + (empty ? ' (empty)' : ' (typed)'));
            }
        }
    });

    it('without the new context fields (an older caller) an arrow is the box\'s own, as before', () => {
        const { keyAction } = editorCore();
        for (const key of ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown']) {
            assert.deepEqual(keyAction({ key }, {}), { action: 'none' }, key);
            assert.deepEqual(keyAction({ key }, undefined), { action: 'none' }, key);
        }
    });

    it('Enter / Tab keep their meaning whatever the context says about the arrows', () => {
        const { keyAction } = editorCore();
        const ctx = { empty: true, rtl: true };
        assert.deepEqual(keyAction({ key: 'Enter' }, ctx), { action: 'move', dir: 'down' });
        assert.deepEqual(keyAction({ key: 'Enter', shiftKey: true }, ctx), { action: 'move', dir: 'up' });
        assert.deepEqual(keyAction({ key: 'Tab' }, ctx), { action: 'move', dir: 'next' });
        assert.deepEqual(keyAction({ key: 'Tab', shiftKey: true }, ctx), { action: 'move', dir: 'prev' });
    });
});

// ---- 2. the real script in the fake page -------------------------------------------------------------------------------------

const SCOPE = 'shifts:1:1';
const DATES = ['2026-12-20', '2026-12-21', '2026-12-22'];
const ROWS = [7, 8, 9];
const settle = async (n) => { for (let i = 0; i < (n || 12); i++) await new Promise((r) => setImmediate(r)); };

/** An element that records its own listeners: the shared fake does not track element-level ones (the editor's textarea has keydown). */
class LiveElement extends PageElement {
    constructor(doc, tag) { super(doc, tag); this.handlers = []; }
    addEventListener(type, fn) { this.handlers.push({ type, fn }); }
    removeEventListener(type, fn) { this.handlers = this.handlers.filter((h) => !(h.type === type && h.fn === fn)); }
    remove() { if (this.parentNode) this.parentNode.removeChild(this); }
    scrollIntoView() { }
}

/**
 * A Free Text page: a 3 x 3 grid (rows 7 / 8 / 9, dates 20 / 21 / 22 Dec), every cell writable, the editor open on (rowIndex, dateIndex).
 *   rtl     the grid direction (what getComputedStyle answers)
 *   fullscreen   a touch page: the editor is the full-screen (mobile) one
 *   texts   saved texts by "target|date" (default '' = nothing saved)
 *   locked  rows (targets) that are NOT writable: the editor must skip them as Tab does
 */
async function openEditor(options) {
    const o = Object.assign({ rtl: false, texts: {}, locked: [], rowIndex: 1, dateIndex: 1, fullscreen: false }, options || {});
    const page = createPage({ touch: o.fullscreen });
    const doc = page.doc;
    // A desktop with a mouse: the editor is the overlay, not the full-screen (mobile) one.
    if (!o.fullscreen) page.win.matchMedia = (query) => ({ matches: /any-pointer:\s*fine/.test(query) });
    doc.createElement = (tag) => new LiveElement(doc, tag);
    withRealClassList(doc);
    doc.documentElement.setAttribute('data-calendar-modes', 'on');
    page.win.getComputedStyle = () => ({ direction: o.rtl ? 'rtl' : 'ltr' });

    const cells = {};
    const trs = ROWS.map((target) => {
        const tds = DATES.map((date) => {
            const td = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': date, tabindex: '0' }, []);
            cells[target + '|' + date] = td;
            return td;
        });
        return node(doc, 'tr', {
            'data-row-id': 'shift-' + target, 'data-anchor-kind': 'slot', 'data-anchor-target': String(target),
            'data-anchor-writable': o.locked.includes(target) ? 'false' : 'true'
        }, tds);
    });
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'shifts', 'data-annotation-scope': SCOPE, 'data-annotations-enabled': '' },
        [node(doc, 'table', {}, [node(doc, 'tbody', {}, trs)])]);
    doc.body.appendChild(grid);

    const read = [];
    const anchorOf = (el) => {
        const tr = el.closest('tr');
        if (!tr) return null;
        const target = Number(tr.getAttribute('data-anchor-target'));
        return {
            scope: SCOPE, kind: tr.getAttribute('data-anchor-kind'), date: el.getAttribute('data-date'), target,
            writable: tr.getAttribute('data-anchor-writable') === 'true', inWriteWindow: true, cell: el
        };
    };
    page.win.CalendarAnnotations = {
        anchorOf,
        readCell: async (anchor) => {
            read.push({ kind: anchor.kind, target: anchor.target, date: anchor.date });
            const text = o.texts[anchor.target + '|' + anchor.date] || '';
            const opening = { text, version: 0, save: async () => ({ ok: true, noChange: true }), release() { } };
            return { ok: true, canWrite: true, text, version: 0, opening, updatedByName: null, updatedAt: null };
        },
        view: () => ({ scopeKey: SCOPE }), setHooks() { }, failures: () => [], clearFailure() { }, isSaving: () => false,
        normalizeText: (x) => String(x == null ? '' : x)
    };
    page.win.CalendarEditGuard = { register() { return true; }, unregister() { }, hasUnsavedWork: () => false, saveAll: async () => true, navigate: async () => true };
    page.win.CalendarModes = { registerActivation() { }, onChange() { }, routeFor: () => 'none', activate() { } };
    loadScripts(page, ['calendar-freetext-editor.js']);
    domContentLoaded(page);

    const start = cells[ROWS[o.rowIndex] + '|' + DATES[o.dateIndex]];
    await page.win.CalendarFreeTextEditor.open(anchorOf(start));
    await settle();
    const overlay = doc.querySelector('.cal-ft-editor');
    assert.ok(overlay, 'premise: the editor overlay was built');
    assert.equal(page.win.CalendarFreeTextEditor.isOpen(), true, 'premise: the editor is open');
    const textarea = overlay.querySelector('textarea');
    read.length = 0;                                 // from here on: what the keys cause

    /** A key in the editor's text box, along the browser's path: the window's capture listeners first, then the box's own. */
    const press = (key, init) => {
        const origin = doc.dispatch('keydown', textarea, Object.assign({ key, repeat: false, keyCode: 0 }, init || {}));
        if (!origin.cancelBubble) {
            for (const h of textarea.handlers.slice()) if (h.type === 'keydown') h.fn.call(textarea, origin);
        }
        return origin;
    };
    return {
        page, doc, overlay, textarea, read, press, cells,
        /** The cell the editor is on now (what its last read says). */
        last: () => read[read.length - 1] || null
    };
}

describe('PT-08: the real editor in the page', () => {
    it('control: in this harness Tab / Shift+Tab / Enter / Shift+Enter reach the controller (what the arrows must equal)', async () => {
        const expected = [['Tab', {}, 22], ['Tab', { shiftKey: true }, 20]];
        for (const [key, init, date] of expected) {
            const p = await openEditor();
            p.press(key, init);
            await settle();
            assert.deepEqual(p.read, [{ kind: 'slot', target: 8, date: '2026-12-' + date }], key + JSON.stringify(init));
        }
        const down = await openEditor();
        down.press('Enter');
        const up = await openEditor();
        up.press('Enter', { shiftKey: true });
        await settle();
        assert.deepEqual(down.read, [{ kind: 'slot', target: 9, date: '2026-12-21' }]);
        assert.deepEqual(up.read, [{ kind: 'slot', target: 7, date: '2026-12-21' }]);
    });

    it('an empty box + ArrowDown reads the cell below on the same date and opens its editor', async () => {
        const p = await openEditor();
        const e = p.press('ArrowDown');
        await settle();
        assert.deepEqual(p.read, [{ kind: 'slot', target: 9, date: '2026-12-21' }]);
        assert.equal(e.defaultPrevented, true, 'the browser must not also move a caret');
    });

    it('an empty box + ArrowUp reads the cell above', async () => {
        const p = await openEditor();
        p.press('ArrowUp');
        await settle();
        assert.deepEqual(p.read, [{ kind: 'slot', target: 7, date: '2026-12-21' }]);
    });

    it('LTR: ArrowRight reads the LATER date of the row (Tab), ArrowLeft the EARLIER one (Shift+Tab)', async () => {
        const right = await openEditor();
        right.press('ArrowRight');
        await settle();
        assert.deepEqual(right.read, [{ kind: 'slot', target: 8, date: '2026-12-22' }]);

        const left = await openEditor();
        left.press('ArrowLeft');
        await settle();
        assert.deepEqual(left.read, [{ kind: 'slot', target: 8, date: '2026-12-20' }]);
    });

    it('RTL (Hebrew): ArrowLeft reads the LATER date (it is on the left), ArrowRight the EARLIER one', async () => {
        const left = await openEditor({ rtl: true });
        left.press('ArrowLeft');
        await settle();
        assert.deepEqual(left.read, [{ kind: 'slot', target: 8, date: '2026-12-22' }], 'ArrowLeft = Tab in a right-to-left page');

        const right = await openEditor({ rtl: true });
        right.press('ArrowRight');
        await settle();
        assert.deepEqual(right.read, [{ kind: 'slot', target: 8, date: '2026-12-20' }], 'ArrowRight = Shift+Tab');
    });

    it('RTL: ArrowDown / ArrowUp are not mirrored', async () => {
        const down = await openEditor({ rtl: true });
        down.press('ArrowDown');
        await settle();
        assert.deepEqual(down.read, [{ kind: 'slot', target: 9, date: '2026-12-21' }]);
    });

    it('Left / Right at the end of a row go on to the next row, as Tab does (the Shift+Tab rule backwards)', async () => {
        const forward = await openEditor({ dateIndex: 2 });
        forward.press('ArrowRight');
        await settle();
        assert.deepEqual(forward.read, [{ kind: 'slot', target: 9, date: '2026-12-20' }], 'the first date of the next row');

        const backward = await openEditor({ dateIndex: 0 });
        backward.press('ArrowLeft');
        await settle();
        assert.deepEqual(backward.read, [{ kind: 'slot', target: 7, date: '2026-12-22' }], 'the last date of the previous row');
    });

    it('a read-only row is skipped exactly as Tab skips it', async () => {
        const p = await openEditor({ locked: [8], rowIndex: 0 });
        p.press('ArrowDown');
        await settle();
        assert.deepEqual(p.read, [{ kind: 'slot', target: 9, date: '2026-12-21' }], 'row 8 is not writable: the key goes on to row 9');
    });

    it('the grid edge: the empty editor STAYS (no wrap, no close) - Up on the first row, Down on the last, Right on the last cell', async () => {
        const up = await openEditor({ rowIndex: 0 });
        up.press('ArrowUp');
        const down = await openEditor({ rowIndex: 2 });
        down.press('ArrowDown');
        const end = await openEditor({ rowIndex: 2, dateIndex: 2 });
        end.press('ArrowRight');
        const lockedBelow = await openEditor({ locked: [9] });
        lockedBelow.press('ArrowDown');
        await settle();
        for (const [name, p] of [['up', up], ['down', down], ['end of the grid', end], ['only read-only rows below', lockedBelow]]) {
            assert.deepEqual(p.read, [], name + ': nothing was opened');
            assert.equal(p.page.win.CalendarFreeTextEditor.isOpen(), true, name + ': the editor is still open where it was');
        }
    });

    it('typed text: every arrow is the caret\'s (no move, the browser keeps the key)', async () => {
        const p = await openEditor();
        p.textarea.value = 'x';
        for (const key of ['ArrowDown', 'ArrowUp', 'ArrowLeft', 'ArrowRight']) {
            const e = p.press(key);
            assert.equal(e.defaultPrevented, false, key + ' must stay the caret\'s');
        }
        await settle();
        assert.deepEqual(p.read, []);
    });

    it('a SAVED note is not empty: its arrows edit it (PD-5c)', async () => {
        const p = await openEditor({ texts: { '8|2026-12-21': 'saved note' } });
        assert.equal(p.textarea.value, 'saved note', 'premise: the editor shows the saved text');
        const e = p.press('ArrowDown');
        await settle();
        assert.equal(e.defaultPrevented, false);
        assert.deepEqual(p.read, []);
    });

    it('IME: an arrow with isComposing, with keyCode 229, or inside a composition never moves the cell', async () => {
        const flag = await openEditor({ rtl: true });
        flag.press('ArrowLeft', { isComposing: true });
        const code = await openEditor({ rtl: true });
        code.press('ArrowLeft', { keyCode: 229 });
        const state = await openEditor({ rtl: true });
        for (const h of state.textarea.handlers.filter((x) => x.type === 'compositionstart')) h.fn.call(state.textarea, new PageEvent('compositionstart'));
        const during = state.press('ArrowDown');
        await settle();
        assert.deepEqual(flag.read, [], 'isComposing');
        assert.deepEqual(code.read, [], 'keyCode 229');
        assert.deepEqual(state.read, [], 'between compositionstart and compositionend');
        assert.equal(during.defaultPrevented, false, 'the candidate list keeps the key');

        // ... and when the composition ends the box is empty again (text was cancelled): the arrow moves.
        for (const h of state.textarea.handlers.filter((x) => x.type === 'compositionend')) h.fn.call(state.textarea, new PageEvent('compositionend'));
        state.press('ArrowDown');
        await settle();
        assert.deepEqual(state.read, [{ kind: 'slot', target: 9, date: '2026-12-21' }]);
    });

    it('Alt+ArrowLeft / Alt+ArrowRight in an empty box are the period shortcut: swallowed, never a cell move', async () => {
        const p = await openEditor();
        const left = p.press('ArrowLeft', { altKey: true });
        const right = p.press('ArrowRight', { altKey: true });
        await settle();
        assert.deepEqual(p.read, []);
        assert.equal(left.defaultPrevented, true, 'Alt+Arrow would otherwise be the browser\'s Back / Forward');
        assert.equal(right.defaultPrevented, true);
    });

    it('the full-screen (mobile) editor keeps its arrows', async () => {
        const p = await openEditor({ fullscreen: true });
        assert.ok(p.overlay.classList.contains('cal-ft-editor--fullscreen'), 'premise: it is the full-screen editor');
        const e = p.press('ArrowDown');
        await settle();
        assert.equal(e.defaultPrevented, false);
        assert.deepEqual(p.read, []);
    });

    it('Ctrl / Shift + arrow in an empty box are not routed', async () => {
        const p = await openEditor();
        p.press('ArrowRight', { ctrlKey: true });
        p.press('ArrowRight', { shiftKey: true });
        await settle();
        assert.deepEqual(p.read, []);
    });
});
