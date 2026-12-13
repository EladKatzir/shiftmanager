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

// ---- fix round 1 --------------------------------------------------------------------------------------------------------------

describe('UI-05 fix round 1 (I-1): a click that no pointer press announced (assistive technology, a script)', () => {
    // TalkBack, switch access and a synthetic click() activate a cell with a click alone: no pointerdown before it, no pointerType
    // on it. On the base such a click opened the sheet on a touch device; a router that reads "unknown" as "not touch" took that away.
    it('touch-only device (no fine pointer), Regular mode, a bare click on a cell: the sheet opens', () => {
        const p = makePage();
        const e = p.doc.dispatch('click', p.content);
        assert.deepEqual(e.errors, []);
        assert.equal(p.sheetOpen(), true);
        assert.equal(e.defaultPrevented, true);
    });

    it('touch-only device, a click that says its pointer type is empty (Chrome: a PointerEvent with pointerType ""): the sheet opens', () => {
        const p = makePage();
        p.doc.dispatch('click', p.content, { pointerType: '' });
        assert.equal(p.sheetOpen(), true);
    });

    it('a device with a fine pointer (desktop, touchscreen laptop), a bare click: unchanged - no sheet, nothing swallowed', () => {
        const p = makePage({ finePointer: true });
        const e = p.doc.dispatch('click', p.content);
        assert.equal(p.sheetOpen(), false);
        assert.equal(e.defaultPrevented, false);
        assert.equal(e.cancelBubble, false);
    });

    it('a device with a fine pointer, Quick Entry mode, a bare click: Quick Entry\'s (the router does not call it a touch)', () => {
        const p = makePage({ finePointer: true, mode: 'quickEntry' });
        const cell = p.cell;
        assert.equal(p.win.CalendarModes.routeFor({ type: 'click' }, cell), 'quickEntry');
    });

    it('touch-only device: a press that DID announce a mouse stays a mouse (only the unknown is read as touch)', () => {
        const p = makePage();
        p.press(p.content, 'mouse');
        assert.equal(p.sheetOpen(), false);
    });

    it('touch-only device: keys are not presses - Enter is the sheet as before, another key is nothing', () => {
        const p = makePage();
        assert.equal(p.win.CalendarModes.routeFor({ type: 'keydown', key: 'Enter' }, p.cell), 'sheet');
        assert.equal(p.win.CalendarModes.routeFor({ type: 'keydown', key: 'a' }, p.cell), 'none');
        assert.equal(p.win.CalendarModes.routeFor({ type: 'dblclick' }, p.cell), 'none');
    });

    it('switch off, touch-only device, a bare click: the sheet opens (unchanged)', () => {
        const p = makePage({ modesOn: false });
        p.doc.dispatch('click', p.content);
        assert.equal(p.sheetOpen(), true);
    });

    it('switch off, desktop without touch: no sheet module behaviour to change (a bare click opens nothing)', () => {
        const page = createPage({ touch: false });
        const content = node(page.doc, 'div', { class: 'excel-calendar__cell-content' }, []);
        page.doc.body.appendChild(node(page.doc, 'table', {}, [node(page.doc, 'tr', { 'data-row-id': 'shift-1' },
            [node(page.doc, 'td', { class: 'excel-calendar__cell excel-calendar__cell--readonly', 'data-date': '2026-12-21' }, [content])])]));
        loadScripts(page, [SHEET]);
        domContentLoaded(page);
        const e = page.doc.dispatch('click', content);
        assert.deepEqual(e.errors, []);
        assert.equal(!!page.win.CalendarBottomSheet.isOpen(), false);
    });
});

describe('UI-05 fix round 1 (M-1): a browser without Pointer Events tells a touch from a mouse by time', () => {
    /** The page's clock (calendar-modes.js reads Date.now of the page). */
    function clock(p, start) {
        let now = start;
        const real = p.win.Date;
        p.win.Date = Object.assign(function () { return new real(now); }, { now: () => now });
        return { advance(ms) { now += ms; } };
    }
    // The clock is replaced before the scripts read it: Date.now is looked up at call time.

    it('a tap: touchstart, touchend, then the mouse events the browser makes up, then the click - the sheet', () => {
        const p = makePage({ pointerEvents: false, finePointer: true });
        const t = clock(p, 1000000);
        p.doc.dispatch('touchstart', p.content);
        t.advance(80);
        p.doc.dispatch('touchend', p.content);
        t.advance(10);
        p.doc.dispatch('mousedown', p.content);
        p.doc.dispatch('click', p.content);
        assert.equal(p.sheetOpen(), true);
    });

    it('a tap HELD longer than a second is still a touch (the time is taken when the finger lifts too)', () => {
        const p = makePage({ pointerEvents: false, finePointer: true });
        const t = clock(p, 1000000);
        p.doc.dispatch('touchstart', p.content);
        t.advance(1500);
        p.doc.dispatch('touchend', p.content);
        t.advance(10);
        p.doc.dispatch('mousedown', p.content);
        p.doc.dispatch('click', p.content);
        assert.equal(p.sheetOpen(), true);
    });

    it('a real mouse press, long after the last touch: a mouse - no sheet', () => {
        const p = makePage({ pointerEvents: false, finePointer: true });
        const t = clock(p, 1000000);
        p.doc.dispatch('touchstart', p.content);
        p.doc.dispatch('touchend', p.content);
        p.doc.dispatch('click', p.content);
        assert.equal(p.sheetOpen(), true);
        p.win.CalendarBottomSheet.close();
        t.advance(5000);
        p.doc.dispatch('mousedown', p.content);
        p.doc.dispatch('click', p.content);
        assert.equal(p.sheetOpen(), false);
    });

    it('a mouse press with no touch ever before it: a mouse', () => {
        const p = makePage({ pointerEvents: false, finePointer: true });
        clock(p, 1000000);
        p.doc.dispatch('mousedown', p.content);
        p.doc.dispatch('click', p.content);
        assert.equal(p.sheetOpen(), false);
    });

    it('with Pointer Events the fallback is not listening: a mousedown changes nothing about a touch press', () => {
        const p = makePage({ finePointer: true });
        p.doc.dispatch('pointerdown', p.content, { pointerType: 'touch' });
        p.doc.dispatch('mousedown', p.content);
        p.doc.dispatch('click', p.content);
        assert.equal(p.sheetOpen(), true);
    });
});
