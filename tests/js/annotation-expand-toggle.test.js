'use strict';
/**
 * UI-02-FX F6: a second click on the expand button (or the note marker) that opened the popover CLOSES it.
 *
 * Before the fix the capture-phase "outside press" handler treated the opener as outside the popover: the mousedown of the
 * second click closed the popover, and the click that followed opened it again (measured in Chrome: 1 popover removed and 1
 * added per click), so the popover could not be toggled off with the mouse. The press of the opener itself is not an outside press.
 *
 * Run (Node 22, no packages):   node --test "tests/js/*.js"
 *
 * Two layers, both against the REAL module file wwwroot/js/calendar-annotation-expand.js:
 *   A. the DOM-free helper the module exports for Node (`isOutsidePress`);
 *   B. the module's own wiring (click opens, mousedown / touchstart / click on the opener, outside press, Escape) run inside
 *      a `vm` context with a small fake DOM. The browser's real event stream is the browser lane's job.
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { FakeDocument, node, loadModule, MODULE_PATH } = require('./helpers/fake_dom.js');

/** An annotated grid with two cells that each have an expand button, plus a bare cell and a text box outside the grid. */
function makePage() {
    const doc = new FakeDocument();
    const { api, fetched } = loadModule(doc);

    const cell = (date, expandClass) => {
        const expand = node(doc, 'button', { class: expandClass || 'cal-annot__expand', 'aria-label': 'Show full text' });
        const band = node(doc, 'div', { class: 'cal-annot', 'data-annot-v': '3' }, [expand]);
        const td = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': date }, [band]);
        return { expand, td };
    };
    const a = cell('2026-12-20');
    const b = cell('2026-12-21', 'cal-notes-marker');
    const row = node(doc, 'tr', { 'data-row-id': 'shift-1', 'data-anchor-kind': 'slot', 'data-anchor-target': '1' }, [a.td, b.td]);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-annotation-scope': 'shifts:1:1', 'data-annotations-enabled': '' },
        [node(doc, 'table', {}, [row])]);
    const textBox = node(doc, 'input', { id: 'search' });
    doc.body.appendChild(grid);
    doc.body.appendChild(textBox);

    return {
        doc, api, fetched, grid, textBox,
        expandA: a.expand, expandB: b.expand, cellA: a.td,
        popovers() { return doc.querySelectorAll('.cal-annot-popover'); },
        /** What the browser does for a mouse press: mousedown, then mouseup, then click. */
        press(target) {
            doc.fire('mousedown', target);
            doc.fire('mouseup', target);
            return doc.fire('click', target);
        },
        tap(target) {
            doc.fire('touchstart', target);
            return doc.fire('click', target);
        }
    };
}

// ---- A. the exported helper ----------------------------------------------------------------------------------------------------

describe('A. isOutsidePress, exported for Node', () => {
    const { isOutsidePress } = require(MODULE_PATH);
    const doc = new FakeDocument();
    const popover = node(doc, 'div', {}, [node(doc, 'span', {})]);
    const opener = node(doc, 'button', {}, [node(doc, 'i', {})]);
    const elsewhere = node(doc, 'div', {});

    it('nothing is outside when no popover is open', () => {
        assert.equal(isOutsidePress(null, null, elsewhere), false);
    });
    it('a press inside the popover is not outside', () => {
        assert.equal(isOutsidePress(popover, opener, popover.children[0]), false);
    });
    it('a press on the opener (or inside it) is not outside: its click toggles the popover', () => {
        assert.equal(isOutsidePress(popover, opener, opener), false);
        assert.equal(isOutsidePress(popover, opener, opener.children[0]), false);
    });
    it('a press anywhere else is outside', () => {
        assert.equal(isOutsidePress(popover, opener, elsewhere), true);
        assert.equal(isOutsidePress(popover, null, elsewhere), true);
    });
});

// ---- B. the wiring ------------------------------------------------------------------------------------------------------------

describe('B. the opener toggles the popover', () => {
    it('a click on the expand button opens the popover', () => {
        const p = makePage();
        p.press(p.expandA);
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.popovers().length, 1);
        assert.match(p.fetched[0], /\/Api\/Calendar\/Annotations\/Cell\?/);
    });

    it('a second full press (mousedown + mouseup + click) on the same expand button closes it: it is not reopened', () => {
        const p = makePage();
        p.press(p.expandA);
        assert.equal(p.api.isOpen(), true);

        p.press(p.expandA);

        assert.equal(p.api.isOpen(), false, 'closed by the second click');
        assert.equal(p.popovers().length, 0, 'and not rebuilt by the click that follows the mousedown');
        assert.equal(p.fetched.length, 1, 'no second request: nothing was reopened');
    });

    it('the mousedown alone on the opener leaves the popover open (the click decides)', () => {
        const p = makePage();
        p.press(p.expandA);
        p.doc.fire('mousedown', p.expandA);
        assert.equal(p.api.isOpen(), true);
    });

    it('a touch on the opener (touchstart, then click) toggles it off too', () => {
        const p = makePage();
        p.tap(p.expandA);
        assert.equal(p.api.isOpen(), true);
        p.tap(p.expandA);
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.popovers().length, 0);
    });

    it('the same holds for the note marker as the opener', () => {
        const p = makePage();
        p.press(p.expandB);
        assert.equal(p.api.isOpen(), true);
        p.press(p.expandB);
        assert.equal(p.api.isOpen(), false);
    });

    it('a press on ANOTHER control closes the first popover and opens the second (still one popover)', () => {
        const p = makePage();
        p.press(p.expandA);
        p.press(p.expandB);
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.popovers().length, 1);
        assert.equal(p.fetched.length, 2);
    });

    it('a press outside closes it (unchanged), and focus goes back to the opener', () => {
        const p = makePage();
        p.press(p.expandA);
        p.doc.fire('mousedown', p.textBox);
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.doc.activeElement, p.expandA, 'focus returns to the control that opened it');
    });

    it('a press inside the popover keeps it open (unchanged)', () => {
        const p = makePage();
        p.press(p.expandA);
        p.doc.fire('mousedown', p.popovers()[0].children[1]);
        assert.equal(p.api.isOpen(), true);
    });

    it('Escape closes it (unchanged)', () => {
        const p = makePage();
        p.press(p.expandA);
        p.doc.fire('keydown', p.doc.activeElement, { key: 'Escape' });
        assert.equal(p.api.isOpen(), false);
    });

    it('after a toggle-off, the next click opens it again', () => {
        const p = makePage();
        p.press(p.expandA);
        p.press(p.expandA);
        p.press(p.expandA);
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.popovers().length, 1);
    });
});
