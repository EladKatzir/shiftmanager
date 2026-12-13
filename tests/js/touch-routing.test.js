'use strict';
/**
 * UI-05: the bottom sheet asks the router.
 *
 * Before: calendar-bottom-sheet.js decided ONCE, at load, that the device "is touch" (ontouchstart, maxTouchPoints, a coarse
 * primary pointer) and from then on opened the sheet for EVERY click in a cell - also for a mouse click on a touchscreen laptop
 * (BV-20: no Quick Entry, no note box, and an Overview double-click opened the editor AND the sheet).
 * Now, while the annotation switch is on, its capture handler asks `CalendarModes.routeFor(event, cell)` and opens only for
 * the answer 'sheet'; the router knows the pointer of THIS press (pointerdown's pointerType). With the switch off nothing asks
 * anybody: the handler is the code it was.
 *
 * The REAL calendar-bottom-sheet.js and the REAL calendar-modes.js run together in the fake page (tests/js/helpers/page_dom.js).
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const SHEET = 'calendar-bottom-sheet.js';
const MODES = 'calendar-modes.js';

/**
 * A touch-capable page (maxTouchPoints 5, as a touchscreen laptop and a phone both report) with one Shifts row.
 *   modesOn        the server rendered <html data-calendar-modes="on"> and the selector
 *   mode           the stored mode
 *   finePointer    a mouse / trackpad is present (any-pointer: fine)
 *   pointerEvents  the browser has Pointer Events (every current one); false = a browser that only knows touchstart
 *   router         false = calendar-modes.js did not load
 */
function makePage(options) {
    const o = Object.assign({ modesOn: true, mode: 'regular', finePointer: false, pointerEvents: true, router: true }, options || {});
    const page = createPage({ touch: true });
    const doc = page.doc;
    page.win.matchMedia = (query) => ({
        matches: /any-pointer:\s*fine/.test(query) ? o.finePointer : /pointer:\s*coarse/.test(query) ? !o.finePointer : false
    });
    if (o.pointerEvents) page.win.PointerEvent = function PointerEvent() { };
    if (o.modesOn) {
        doc.documentElement.setAttribute('data-calendar-modes', 'on');
        const option = (mode) => node(doc, 'button', { type: 'button', role: 'radio', 'data-calendar-mode-option': mode });
        doc.body.appendChild(node(doc, 'div', {
            id: 'calendarModeSelector', class: 'cal-mode-selector', 'data-scope': '', 'data-mode': o.mode,
            'data-free-text-available': 'false', 'data-quick-entry-available': 'true', 'data-can-assign': 'true'
        }, [option('regular'), option('quickEntry')]));
    }
    const content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, []);
    const plus = node(doc, 'button', { type: 'button', class: 'excel-calendar__add-btn' });
    const cell = node(doc, 'td', { class: 'excel-calendar__cell excel-calendar__cell--readonly', 'data-date': '2026-12-21' }, [content, plus]);
    const label = node(doc, 'span', { class: 'excel-calendar__row-label-name' });
    label.textContent = 'Morning';
    const row = node(doc, 'tr', { 'data-row-id': 'shift-1' }, [node(doc, 'td', { class: 'excel-calendar__row-label' }, [label]), cell]);
    doc.body.appendChild(node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'shifts' },
        [node(doc, 'table', {}, [node(doc, 'tbody', {}, [row])])]));
    loadScripts(page, o.router ? [MODES, SHEET] : [SHEET]);
    domContentLoaded(page);
    return Object.assign(page, {
        cell, content, plus,
        sheetOpen: () => !!page.win.CalendarBottomSheet.isOpen(),
        /** A press the way a browser with Pointer Events reports it: pointerdown (with the pointer's type), then the click. */
        press(target, pointerType) {
            doc.dispatch('pointerdown', target, { pointerType });
            if (pointerType === 'touch') doc.dispatch('touchstart', target);
            return doc.dispatch('click', target);
        }
    });
}

describe('UI-05: the bottom sheet opens only when the router answers "sheet"', () => {
    it('Regular mode, a touch tap on a cell: the sheet opens (as today)', () => {
        const p = makePage();
        const e = p.press(p.content, 'touch');
        assert.deepEqual(e.errors, []);
        assert.equal(p.sheetOpen(), true);
        assert.equal(e.defaultPrevented, true);
    });

    it('Regular mode, a pen tap: the sheet opens', () => {
        const p = makePage();
        p.press(p.content, 'pen');
        assert.equal(p.sheetOpen(), true);
    });

    it('BV-20: Regular mode, a MOUSE click on a touch-capable device does not open the sheet (the click only selects, as on a desktop)', () => {
        const p = makePage({ finePointer: true });
        const e = p.press(p.content, 'mouse');
        assert.equal(p.sheetOpen(), false);
        assert.equal(e.defaultPrevented, false, 'nothing is swallowed: the page\'s own click handlers still get the click');
        assert.equal(e.cancelBubble, false);
    });

    it('BV-20: Quick Entry mode, a mouse click on a touch-capable device is left to Quick Entry', () => {
        const p = makePage({ finePointer: true, mode: 'quickEntry' });
        assert.equal(p.win.CalendarModes.effective(), 'quickEntry', 'a fine pointer is present: the mode is offered');
        const e = p.press(p.content, 'mouse');
        assert.equal(p.sheetOpen(), false);
        assert.equal(e.cancelBubble, false);
    });

    it('Quick Entry mode on a hybrid device, a TOUCH tap: the sheet (routing follows the pointer of this press, in every mode)', () => {
        const p = makePage({ finePointer: true, mode: 'quickEntry' });
        p.press(p.content, 'touch');
        assert.equal(p.sheetOpen(), true);
    });

    it('hybrid switching: touch, then mouse, then touch again - each press is routed by its own pointer', () => {
        const p = makePage({ finePointer: true });
        p.press(p.content, 'touch');
        assert.equal(p.sheetOpen(), true);
        p.win.CalendarBottomSheet.close();
        assert.equal(p.sheetOpen(), false);
        p.press(p.content, 'mouse');
        assert.equal(p.sheetOpen(), false);
        p.press(p.content, 'touch');
        assert.equal(p.sheetOpen(), true);
    });

    it('the + button opens the sheet with any pointer (it never asked the router and still does not)', () => {
        const p = makePage({ finePointer: true });
        p.press(p.plus, 'mouse');
        assert.equal(p.sheetOpen(), true);
    });

    it('a browser without Pointer Events: a touch is known from touchstart, so a tap still opens the sheet', () => {
        const p = makePage({ pointerEvents: false });
        const e = p.doc.tap(p.content);
        assert.deepEqual(e.errors, []);
        assert.equal(p.sheetOpen(), true);
    });
});

describe('UI-05: with the switch off the bottom sheet is what it was', () => {
    it('switch off, touch-capable device: every click in a cell opens the sheet, a mouse click too (today\'s behaviour, unchanged)', () => {
        const p = makePage({ modesOn: false, finePointer: true });
        const e = p.press(p.content, 'mouse');
        assert.equal(p.sheetOpen(), true);
        assert.equal(e.defaultPrevented, true);
    });

    it('switch off, calendar-modes.js absent: a tap opens the sheet', () => {
        const p = makePage({ modesOn: false, router: false });
        p.doc.tap(p.content);
        assert.equal(p.sheetOpen(), true);
    });

    it('switch on but the router did not load: the sheet falls back to today\'s behaviour (never a dead cell)', () => {
        const p = makePage({ router: false });
        p.doc.tap(p.content);
        assert.equal(p.sheetOpen(), true);
    });
});
