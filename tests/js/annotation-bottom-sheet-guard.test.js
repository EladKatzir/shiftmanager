'use strict';
/**
 * UI-02-FX2, AF-3: on a phone a tap on an annotation control ALSO opened the cell's bottom sheet.
 *
 * The cause (UI-02 phase B, fix round 1, section 10.5): calendar-bottom-sheet.js listens for `click` on `document` in the CAPTURE phase
 * and opens the sheet for ANY click inside `.excel-calendar__cell` except the `+` button and a chip with an inline `onclick`.
 * calendar-annotation-expand.js listens on `document` in the capture phase too, and ends its handler with `event.stopPropagation()` on
 * the assumption that "the cell / chip handlers below do not see a click on an annotation control". `stopPropagation()` only keeps the
 * event from reaching the next NODE of its path: the bottom sheet's listener is on the SAME node and phase, so it still ran. The pencil
 * and the chip's context indicator have no handler of their own on this branch at all, so nothing stood between them and the sheet.
 *
 * The fix is a guard in the bottom sheet's cell handler (the project's convention: every consumer of a cell click ignores the controls
 * that have an action of their own, by selector - calendar-assignment-details.js has the same list). It swallows nothing, depends on no
 * registration order, and a selector that only annotation markup carries cannot match with the switch off.
 *
 * These tests run the REAL calendar-bottom-sheet.js and calendar-annotation-expand.js together in one fake page whose event dispatch
 * follows the browser (tests/js/helpers/page_dom.js: `stopPropagation()` does not stop the listeners of the same node).
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const fs = require('node:fs');
const path = require('node:path');
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node, JS_DIR } = require('./helpers/page_dom.js');

const SHEET = 'calendar-bottom-sheet.js';
const EXPAND = 'calendar-annotation-expand.js';

/**
 * One annotated Shifts grid: a row with a label, the header of its day and a cell that holds a chip with a context indicator, a chip
 * with an inline onclick, the annotation layer (marker, preview text, expand, pencil, inherited line) and the `+` button.
 * `annotated: false` is the same grid as the switch-off page draws it: no annotation markup at all.
 */
function buildGrid(doc, annotated) {
    const text = (tag, attrs, value) => { const e = node(doc, tag, attrs); e.textContent = value; return e; };
    const parts = {};
    parts.indicator = node(doc, 'button', { type: 'button', class: 'cal-ctx-ind', 'aria-label': 'Has notes or text for this day or shift' });
    parts.chip = node(doc, 'div', { class: 'excel-calendar__assignment', 'data-assignment-id': '11' },
        [text('span', { class: 'excel-calendar__assignment-name' }, 'Bob')].concat(annotated ? [parts.indicator] : []));
    parts.clickChip = node(doc, 'div', { class: 'excel-calendar__assignment', 'data-assignment-id': '12', onclick: 'openSomething()' },
        [text('span', { class: 'excel-calendar__assignment-name' }, 'Eve')]);
    parts.content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, [parts.chip, parts.clickChip]);
    parts.plus = node(doc, 'button', { type: 'button', class: 'excel-calendar__add-btn' });
    const cellChildren = [parts.content];
    if (annotated) {
        parts.marker = node(doc, 'button', { type: 'button', class: 'cal-notes-marker', 'aria-label': 'Notes: 2' });
        parts.text = text('bdi', { class: 'cal-annot__text' }, 'A preview of the text');
        parts.expand = node(doc, 'button', { type: 'button', class: 'cal-annot__expand', 'aria-label': 'Show full text' });
        parts.pencil = node(doc, 'button', { type: 'button', class: 'cal-annot__edit', 'aria-label': 'Edit free text' });
        parts.inherited = node(doc, 'div', { class: 'cal-annot--inherited' });
        parts.inherited.textContent = 'All: from the calendar';
        parts.band = node(doc, 'div', { class: 'cal-annot', 'data-annot-v': '2' },
            [parts.marker, parts.text, parts.expand, parts.pencil, parts.inherited]);
        cellChildren.push(parts.band);
    }
    cellChildren.push(parts.plus);
    parts.cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-21' }, cellChildren);
    parts.bare = node(doc, 'td', { class: 'excel-calendar__cell' }, []);       // a cell with no date: the sheet has nothing to open for
    parts.label = text('span', { class: 'excel-calendar__row-label-name' }, 'Morning');
    parts.row = node(doc, 'tr', { 'data-row-id': 'shift-1', 'data-anchor-kind': 'slot', 'data-anchor-target': '1' },
        [node(doc, 'td', { class: 'excel-calendar__row-label' }, [parts.label]), parts.cell, parts.bare]);
    const headerBand = annotated
        ? [node(doc, 'div', { class: 'cal-annot cal-annot--header' }, [node(doc, 'button', { type: 'button', class: 'cal-annot__edit' })])]
        : [];
    parts.header = node(doc, 'th', { class: 'excel-calendar__header-day', 'data-date': '2026-12-21' }, headerBand);
    const attrs = { class: 'excel-calendar', 'data-calendar-type': 'shifts' };
    if (annotated) Object.assign(attrs, { 'data-annotation-scope': 'shifts:1:1', 'data-annotations-enabled': '' });
    parts.grid = node(doc, 'div', attrs, [node(doc, 'table', {}, [
        node(doc, 'thead', {}, [node(doc, 'tr', {}, [parts.header])]), node(doc, 'tbody', {}, [parts.row])])]);
    doc.body.appendChild(parts.grid);
    return parts;
}

/**
 * The page as the browser builds it: the scripts load while the document is 'loading' and the bottom sheet (which wires itself on
 * DOMContentLoaded) registers AFTER the expand script, which wires itself at the top level. `sheetFirst` reverses the registration
 * order (the bottom sheet's listener first), which no page has today but nothing in the code forbids.
 */
function makePage(options) {
    const o = Object.assign({ touch: true, annotated: true, sheetFirst: false }, options || {});
    const page = createPage({ touch: o.touch });
    const grid = buildGrid(page.doc, o.annotated);
    if (o.sheetFirst) {
        loadScripts(page, [SHEET]);
        domContentLoaded(page);
        page.doc.readyState = 'loading';
        loadScripts(page, o.annotated ? [EXPAND] : []);
    } else {
        loadScripts(page, o.annotated ? [SHEET, EXPAND] : [SHEET]);
        domContentLoaded(page);
    }
    const doc = page.doc;
    return Object.assign(page, {
        grid,
        sheets() { return doc.querySelectorAll('.bottom-sheet'); },
        /** True once the bottom sheet began to open (its element is built before anything else happens). */
        sheetStarted() { return page.sheets().length > 0; },
        sheetOpen() { return !!(page.win.CalendarBottomSheet && page.win.CalendarBottomSheet.isOpen()); },
        popoverOpen() { return !!(page.win.CalendarAnnotationExpand && page.win.CalendarAnnotationExpand.isOpen()); },
        popovers() { return doc.querySelectorAll('.cal-annot-popover'); },
        tap(target) { return doc.tap(target); }
    });
}

// ---- A. the harness itself ----------------------------------------------------------------------------------------------------

describe('A. the fake page dispatches like a browser', () => {
    const probe = (label, log, stop) => (e) => { log.push(label); if (stop === 'one') e.stopPropagation(); if (stop === 'all') e.stopImmediatePropagation(); };

    it('stopPropagation() does not stop another listener of the same node and phase (the cause of AF-3)', () => {
        const p = createPage();
        const log = [];
        p.doc.addEventListener('click', probe('first', log, 'one'), true);
        p.doc.addEventListener('click', probe('second', log), true);
        p.doc.addEventListener('click', probe('bubble', log), false);
        p.doc.dispatch('click', p.doc.body);
        assert.deepEqual(log, ['first', 'second'], 'the second capture listener of `document` runs; the bubble phase does not');
    });

    it('stopImmediatePropagation() stops the rest of the node too', () => {
        const p = createPage();
        const log = [];
        p.doc.addEventListener('click', probe('first', log, 'all'), true);
        p.doc.addEventListener('click', probe('second', log), true);
        p.doc.dispatch('click', p.doc.body);
        assert.deepEqual(log, ['first']);
    });

    it('stopPropagation() at the window keeps the document\'s listeners from running (how the other two branches win)', () => {
        const p = createPage();
        const log = [];
        p.win.addEventListener('click', probe('window', log, 'one'), true);
        p.doc.addEventListener('click', probe('document', log), true);
        p.doc.dispatch('click', p.doc.body);
        assert.deepEqual(log, ['window']);
    });

    it('a listener that throws does not end the dispatch', () => {
        const p = createPage();
        const log = [];
        p.doc.addEventListener('click', () => { throw new Error('boom'); }, true);
        p.doc.addEventListener('click', probe('after', log), true);
        const event = p.doc.dispatch('click', p.doc.body);
        assert.deepEqual(log, ['after']);
        assert.equal(event.errors.length, 1);
    });
});

// ---- B. the cause, on the real scripts ----------------------------------------------------------------------------------------

describe('B. the cause: the expand script\'s stopPropagation() cannot keep a same-node listener from running', () => {
    it('a document-capture listener registered after the expand script still gets the click on the marker', () => {
        const p = createPage();
        const grid = buildGrid(p.doc, true);
        loadScripts(p, [EXPAND]);
        domContentLoaded(p);
        let seen = null;
        p.doc.addEventListener('click', (e) => { seen = e; }, true);

        const event = p.doc.tap(grid.marker);

        assert.equal(p.win.CalendarAnnotationExpand.isOpen(), true, 'the expand script handled the click (the popover is open)');
        assert.equal(event.defaultPrevented, true);
        assert.ok(seen, 'the later listener ran although the expand script stopped the propagation');
    });
});

// ---- C. a tap on an annotation control never opens the sheet ------------------------------------------------------------------------

for (const sheetFirst of [false, true]) {
    describe(`C. a tap on an annotation control does not open the cell's bottom sheet (${sheetFirst ? 'the sheet registered first' : 'the real registration order'})`, () => {
        it('the note marker opens the popover and not the sheet', () => {
            const p = makePage({ sheetFirst });
            p.tap(p.grid.marker);
            assert.equal(p.popoverOpen(), true, 'the popover');
            assert.equal(p.sheetStarted(), false, 'no bottom sheet was even built');
        });

        it('the expand button opens the popover and not the sheet', () => {
            const p = makePage({ sheetFirst });
            p.tap(p.grid.expand);
            assert.equal(p.popoverOpen(), true);
            assert.equal(p.sheetStarted(), false);
        });

        it('the cell pencil opens nothing: not the sheet, not the popover', () => {
            const p = makePage({ sheetFirst });
            p.tap(p.grid.pencil);
            assert.equal(p.sheetStarted(), false);
            assert.equal(p.popoverOpen(), false);
        });

        it('the chip\'s context indicator does not open the sheet', () => {
            const p = makePage({ sheetFirst });
            p.tap(p.grid.indicator);
            assert.equal(p.sheetStarted(), false, 'the indicator is a control of its own, inside a chip that has no onclick');
        });

        it('a tap inside the open popover does not open the sheet, and neither does the tap that closes it', () => {
            const p = makePage({ sheetFirst });
            p.tap(p.grid.expand);
            assert.equal(p.popoverOpen(), true);
            const popover = p.popovers()[0];
            p.tap(popover.children[0]);                       // its close button
            p.tap(popover.children[1] || popover);            // its body, or the popover itself
            assert.equal(p.sheetStarted(), false);
            p.tap(p.grid.expand);                             // the toggle (a second tap on the opener closes it)
            assert.equal(p.sheetStarted(), false);
        });

        it('a tap on a part of a control (the glyph inside the button) counts as the control', () => {
            const p = makePage({ sheetFirst });
            const glyph = node(p.doc, 'span', {});
            p.grid.pencil.appendChild(glyph);
            const inner = node(p.doc, 'i', {});
            p.grid.marker.appendChild(inner);
            p.tap(glyph);
            p.tap(inner);
            assert.equal(p.sheetStarted(), false);
        });
    });
}

// ---- D. the rest of the cell is exactly as today ------------------------------------------------------------------------------------

describe('D. a tap on the rest of the cell still opens the sheet, and the exclusions of today still hold', () => {
    it('positive control: the cell itself, its content area and a chip without onclick open it, and the sheet is fully open', () => {
        for (const pick of [(g) => g.cell, (g) => g.content, (g) => g.chip, (g) => g.chip.children[0]]) {
            const p = makePage();
            const event = p.tap(pick(p.grid));
            assert.equal(p.sheetStarted(), true, 'the sheet was built');
            assert.equal(event.defaultPrevented, true, 'and the click was taken by it');
            assert.equal(event.errors.length, 0, 'without an exception (the fake page is faithful enough to run populateContent)');
            assert.equal(p.sheetOpen(), true);
        }
    });

    it('the preview text and the inherited line are not controls: a tap on them opens the sheet as before', () => {
        for (const pick of [(g) => g.text, (g) => g.inherited, (g) => g.band]) {
            const p = makePage();
            p.tap(pick(p.grid));
            assert.equal(p.sheetStarted(), true);
        }
    });

    it('the + button still opens it (its own handler), a chip with an inline onclick still does not, a cell without a date does not', () => {
        const plus = makePage();
        plus.tap(plus.grid.plus);
        assert.equal(plus.sheetStarted(), true);

        const chip = makePage();
        chip.tap(chip.grid.clickChip);
        chip.tap(chip.grid.clickChip.children[0]);
        assert.equal(chip.sheetStarted(), false);

        const bare = makePage();
        bare.tap(bare.grid.bare);
        assert.equal(bare.sheetStarted(), false);
    });

    it('outside the cells nothing opens it: the date header, its pencil, the row label', () => {
        const p = makePage();
        p.tap(p.grid.header);
        p.tap(p.grid.header.children[0].children[0]);
        p.tap(p.grid.label);
        assert.equal(p.sheetStarted(), false);
    });

    it('a device without touch never wires the cell handler at all', () => {
        const p = makePage({ touch: false });
        p.tap(p.grid.cell);
        assert.equal(p.sheetStarted(), false);
    });
});

// ---- E. nothing is swallowed: the other branches' handlers and the chip's own ones still see what they need ---------------------------

describe('E. the guard swallows nothing, so it coexists with the handlers of ne/ui-03b and ne/ui-04', () => {
    // Simulations of the two merged-later handlers, from their source (read-only worktrees ui-03b / ui-04), registered on the WINDOW in
    // the capture phase, which runs before every `document` listener:
    //   ui-04 calendar-cell-notes.js:1859   a click on `.cal-notes-marker`: preventDefault(), stopPropagation(), close the expand popover,
    //                                       open the notes panel.
    //   ui-03b calendar-freetext-editor.js:2161 onWindowClick (registered at :2338): a click on `.cal-annot__edit` (preventDefault + stopImmediatePropagation, open the
    //                                       editor) and on `.cal-ctx-ind` (the same when the linked anchor exists; `return` untouched when not).
    function wireUi04(p, log) {
        p.win.addEventListener('click', (e) => {
            const marker = e.target.closest('.cal-notes-marker');
            if (!marker) return;
            e.preventDefault();
            e.stopPropagation();
            if (p.win.CalendarAnnotationExpand && p.win.CalendarAnnotationExpand.isOpen()) p.win.CalendarAnnotationExpand.close();
            log.push('panel');
        }, true);
    }
    function wireUi03b(p, log, linked) {
        p.win.addEventListener('click', (e) => {
            if (e.target.closest('.cal-annot__edit')) { e.preventDefault(); e.stopImmediatePropagation(); log.push('editor'); return; }
            if (e.target.closest('.cal-ctx-ind')) {
                if (!linked) return;
                e.preventDefault(); e.stopImmediatePropagation(); log.push('linked editor');
            }
        }, true);
    }

    it('with ui-04 merged a marker tap opens the panel only: neither the popover nor the sheet (it never reaches the document)', () => {
        const p = makePage();
        const log = [];
        wireUi04(p, log);
        p.tap(p.grid.marker);
        assert.deepEqual(log, ['panel']);
        assert.equal(p.popoverOpen(), false);
        assert.equal(p.sheetStarted(), false);
    });

    it('with ui-03b merged a pencil tap opens the editor only', () => {
        const p = makePage();
        const log = [];
        wireUi03b(p, log, true);
        p.tap(p.grid.pencil);
        assert.deepEqual(log, ['editor']);
        assert.equal(p.sheetStarted(), false);
    });

    it('an indicator with no linked anchor is "left exactly as it was" by ui-03b: it still opens no sheet', () => {
        const p = makePage();
        const log = [];
        wireUi03b(p, log, false);
        let reachedBubble = false;
        p.doc.addEventListener('click', () => { reachedBubble = true; }, false);

        const event = p.tap(p.grid.indicator);

        assert.deepEqual(log, []);
        assert.equal(p.sheetStarted(), false);
        assert.equal(event.defaultPrevented, false, 'the guard did not preventDefault');
        assert.equal(event.cancelBubble, false, 'and did not stop the propagation');
        assert.equal(reachedBubble, true, 'a bubble listener (the chip\'s own onclick, the page\'s handlers) still sees the click');
    });

    it('on this branch a pencil tap is still seen by every other listener: the guard only keeps the sheet out', () => {
        const p = makePage();
        let capture = 0, bubble = 0;
        p.win.addEventListener('click', () => { capture++; }, true);
        p.doc.addEventListener('click', () => { bubble++; }, false);
        const event = p.tap(p.grid.pencil);
        assert.equal(capture, 1);
        assert.equal(bubble, 1);
        assert.equal(event.defaultPrevented, false);
        assert.equal(p.sheetStarted(), false);
    });

    it('the marker and the expand control are still handled by the expand script exactly as before (preventDefault, popover, F6 toggle)', () => {
        const p = makePage();
        const event = p.tap(p.grid.marker);
        assert.equal(event.defaultPrevented, true);
        assert.equal(p.popoverOpen(), true);
        p.tap(p.grid.marker);
        assert.equal(p.popoverOpen(), false, 'a second tap on the opener closes it');
        assert.equal(p.sheetStarted(), false);
    });
});

// ---- F. the switch off ---------------------------------------------------------------------------------------------------------------

describe('F. with the switch off the guard cannot match, and the sheet script is the one it always was', () => {
    it('a page with no annotation markup opens the sheet for the cell, a chip and the + exactly as before', () => {
        for (const pick of [(g) => g.cell, (g) => g.chip, (g) => g.plus]) {
            const p = makePage({ annotated: false });
            p.tap(pick(p.grid));
            assert.equal(p.sheetStarted(), true);
        }
        const p = makePage({ annotated: false });
        p.tap(p.grid.clickChip);
        assert.equal(p.sheetStarted(), false, 'the inline-onclick exclusion is untouched');
    });

    it('the guard names four classes, all of them written only by the annotation layer; the guard line is the only one added', () => {
        const source = fs.readFileSync(path.join(JS_DIR, SHEET), 'utf8');
        const m = /var ANNOTATION_CONTROLS = '([^']+)';/.exec(source);
        assert.ok(m, 'the sheet script declares ANNOTATION_CONTROLS');
        const classes = m[1].split(',').map((s) => s.trim());
        assert.deepEqual(classes, ['.cal-notes-marker', '.cal-annot__expand', '.cal-annot__edit', '.cal-ctx-ind']);
        // FX-FINAL (client minor 10): the expand popover is appended to document.body, outside every cell, so a click on it never reaches the
        // cell handler; the entry that named it was dead.
        const uses = source.split('ANNOTATION_CONTROLS').length - 1;
        assert.equal(uses, 2, 'declared once, used once');
        assert.match(source, /if \(e\.target\.closest\(ANNOTATION_CONTROLS\)\) return;/);
        // it sits in the cell handler, right after the "is it a cell" test and before anything is extracted or prevented
        const handler = source.slice(source.indexOf("var cell = e.target.closest('.excel-calendar__cell');"));
        assert.ok(handler.indexOf('ANNOTATION_CONTROLS') < handler.indexOf('extractCellData(cell)'));
        assert.ok(handler.indexOf('ANNOTATION_CONTROLS') < handler.indexOf('e.preventDefault()'));
    });
});
