'use strict';
/**
 * FX-6 (QA-02b1 a11y): the three axe nodes that B3 recorded and the QA-02b1 round carried over.
 *
 *   heading-order  `#bottom-sheet-title`           the bottom sheet's title was an h3 over a page whose headings stop at h1/h2
 *   heading-order  `h3.assignment-details__title`  the same for the details popover (two builders)
 *   region         `#calAccessChipHint`            the visually hidden "Press Enter to open the details" text sat loose in <body>
 *
 * The fixes are in the three scripts only (no Razor, no CSS): the title classes carry their own size and margin, so the tag
 * change moves no pixel. What axe says in a real page is for the browser lane; this pins the nodes the scripts build.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const fs = require('node:fs');
const path = require('node:path');
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node, JS_DIR } = require('./helpers/page_dom.js');

const ACCESS = 'calendar-annotation-access.js';
const SHEET = 'calendar-bottom-sheet.js';
const DETAILS = 'calendar-assignment-details.js';

function text(doc, tag, attrs, value) { const e = node(doc, tag, attrs); e.textContent = value; return e; }

/** A page with the layout's <main id="main-content"> (or without), an annotated grid with one chip that has details. */
function makePage(options) {
    const o = Object.assign({ main: true, sheet: false, modesOn: true }, options || {});
    const page = createPage({ touch: true, localizer: {} });
    const doc = page.doc;
    // The bottom sheet empties its body with `innerHTML = ''` before it fills it again; the fake DOM has no markup parser.
    const create = doc.createElement.bind(doc);
    doc.createElement = (tag) => {
        const el = create(tag);
        let html = '';
        Object.defineProperty(el, 'innerHTML', { get: () => html, set: (value) => { html = String(value); el.nodes = []; el.text = ''; } });
        return el;
    };
    if (o.modesOn) doc.documentElement.setAttribute('data-calendar-modes', 'on');
    const root = o.main ? node(doc, 'main', { id: 'main-content', class: 'app-content', tabindex: '-1' }) : doc.body;
    if (o.main) doc.body.appendChild(root);
    const chip = node(doc, 'div', { class: 'excel-calendar__assignment', 'data-assignment-id': '11', 'data-details-type': 'shift', 'data-details-id': '11' },
        [text(doc, 'span', { class: 'excel-calendar__assignment-name' }, 'Bob')]);
    const content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, [chip]);
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-21', tabindex: '0' }, [content]);
    const row = node(doc, 'tr', { 'data-row-id': 'shift-1', 'data-anchor-kind': 'slot', 'data-anchor-target': '1', 'data-anchor-writable': 'true' }, [cell]);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'shifts', 'data-annotation-scope': 'shifts:1:1', 'data-annotations-enabled': '' },
        [node(doc, 'table', { class: 'excel-calendar__table' }, [node(doc, 'tbody', {}, [row])])]);
    root.appendChild(grid);
    page.win.CalendarAnnotations = { anchorOf: () => null };
    page.win.CalendarAssignmentDetails = { open: () => true };
    page.win.CalendarModes = { routeFor: () => 'sheet' };
    loadScripts(page, o.sheet ? [SHEET, ACCESS] : [ACCESS]);
    domContentLoaded(page);
    return Object.assign(page, { root, chip, content, cell, grid });
}

const source = (file) => fs.readFileSync(path.join(JS_DIR, file), 'utf8');

describe('FX-6 a11y: #calAccessChipHint is inside the main landmark', () => {
    it('focusing a cell with a details chip creates the hint inside <main id="main-content">, once', () => {
        const p = makePage();
        p.cell.focus();
        p.doc.dispatch('focusin', p.cell);
        const hint = p.doc.getElementById('calAccessChipHint');
        assert.ok(hint, 'the hint exists');
        assert.equal(hint.parentNode, p.root, 'its parent is the <main> landmark');
        assert.notEqual(hint.parentNode, p.doc.body);
        assert.equal(p.chip.getAttribute('aria-describedby'), 'calAccessChipHint', 'the chip still points at it');
        assert.equal(p.doc.querySelectorAll('.cal-access-hint').length, 1);
    });

    it('a page without <main> keeps the old place (the body): the hint is never lost', () => {
        const p = makePage({ main: false });
        p.cell.focus();
        p.doc.dispatch('focusin', p.cell);
        const hint = p.doc.getElementById('calAccessChipHint');
        assert.ok(hint);
        assert.equal(hint.parentNode, p.doc.body);
    });

    it('the hint is the same element for every chip (not one per focus)', () => {
        const p = makePage();
        p.cell.focus();
        p.doc.dispatch('focusin', p.cell);
        const first = p.doc.getElementById('calAccessChipHint');
        p.doc.dispatch('focusin', p.chip);
        assert.equal(p.doc.getElementById('calAccessChipHint'), first);
        assert.equal(p.doc.querySelectorAll('.cal-access-hint').length, 1);
    });
});

describe('FX-6 a11y: headings in the dialogs are h2, not h3', () => {
    it('the bottom sheet builds #bottom-sheet-title as an h2 (and the sheet is labelled by it)', () => {
        const p = makePage({ sheet: true });
        p.doc.tap(p.content);
        assert.equal(p.win.CalendarBottomSheet.isOpen(), true);
        const title = p.doc.querySelector('.bottom-sheet__title');
        assert.ok(title, 'the title node exists');
        assert.equal(title.id, 'bottom-sheet-title');
        assert.equal(title.tagName, 'H2');
        assert.equal(title.className, 'bottom-sheet__title', 'the class that carries the look is unchanged');
        assert.equal(p.doc.querySelector('.bottom-sheet').getAttribute('aria-labelledby'), 'bottom-sheet-title');
    });

    it('review FX-6 I-3: with the switch OFF the sheet title is the h3 it was at e02fd55 (the always-on file changes nothing there)', () => {
        const p = makePage({ sheet: true, modesOn: false });
        assert.equal(p.doc.documentElement.getAttribute('data-calendar-modes'), null, 'the layout marker is absent while the switch is off');
        p.win.CalendarBottomSheet.open({ date: '2026-12-21', userName: 'Bob', assignments: [] });
        const title = p.doc.querySelector('.bottom-sheet__title');
        assert.ok(title, 'the title node exists');
        assert.equal(title.id, 'bottom-sheet-title');
        assert.equal(title.tagName, 'H3', 'switch-off page bytes stay the base ones');
        assert.equal(title.className, 'bottom-sheet__title');
    });

    it('the bottom sheet builds the title from the switch marker only (no other condition)', () => {
        const src = source(SHEET);
        assert.match(src, /document\.createElement\(document\.documentElement\.getAttribute\('data-calendar-modes'\) === 'on' \? 'h2' : 'h3'\)/);
    });

    it('the details popover builds both of its titles (an assignment and a legacy-note view) as h2', () => {
        const src = source(DETAILS);
        const titles = src.match(/el\('h\d', 'assignment-details__title'/g) || [];
        assert.equal(titles.length, 2, 'two builders of the title');
        assert.deepEqual([...new Set(titles)], ["el('h2', 'assignment-details__title'"]);
        assert.equal(/createElement\('h3'\)/.test(src), false);
    });

    it('no stylesheet keys the three titles on the tag, so the tag change moves no pixel', () => {
        const css = (f) => fs.readFileSync(path.join(JS_DIR, '..', 'css', f), 'utf8');
        const details = css('calendar-assignment-details.css');
        assert.equal(/\bh3\b/.test(details), false);
        const block = /\.assignment-details__title\s*\{[^}]*\}/.exec(details);
        assert.ok(block && /font-size/.test(block[0]) && /margin:\s*0/.test(block[0]), 'size and margin are the class\'s own');
        const sheet = /\.bottom-sheet__title\s*\{[^}]*\}/.exec(css('calendar.css'));
        assert.ok(sheet && /font-size/.test(sheet[0]) && /margin:\s*0/.test(sheet[0]));
    });
});
