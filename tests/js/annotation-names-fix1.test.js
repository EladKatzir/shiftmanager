'use strict';
/**
 * UI-02-FX fix round 1, the small items of the F9 names (review-UI-02-FX, minors):
 *   - the context indicator of a chip (`button.cal-ctx-ind`, "Has notes or text for this day or shift") is an interactive control
 *     with a short label, so it is composed like the others (the short label + the row + the day), hidden or shown;
 *   - the date header text is looked up PER GRID: two grids on one page that share a date must not borrow each other's headers;
 *   - a second pass over an already composed grid writes nothing (no setAttribute with the value the attribute already has), so a
 *     resize frame or a refresh does not churn the DOM.
 *
 * Run (Node 22, no packages):   node --test "tests/js/*.js"
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { FakeDocument, node, loadModule } = require('./helpers/fake_dom.js');

const CTX = 'Has notes or text for this day or shift';
const D1 = '2026-12-13';

/** One grid: a date header (name, date) for D1 and one shift row whose D1 cell holds a chip with a context indicator. */
function makeGrid(doc, ids, dayName, dayDate, rowText, options) {
    const o = Object.assign({ hiddenIndicator: false }, options || {});
    const text = (cls, value) => { const s = node(doc, 'span', { class: cls }); s.textContent = value; return s; };
    const th = node(doc, 'th', { class: 'excel-calendar__header-day', scope: 'col', 'data-date': D1 }, [
        text('excel-calendar__day-name', dayName), text('excel-calendar__day-date', dayDate)]);
    const indicator = node(doc, 'button', { type: 'button', class: 'cal-ctx-ind', 'aria-label': CTX });
    if (o.hiddenIndicator) indicator.hidden = true;
    const marker = node(doc, 'button', { class: 'cal-notes-marker', 'aria-label': 'Notes: 2' });
    const chip = node(doc, 'div', { class: 'excel-calendar__assignment' }, [indicator]);
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': D1 }, [
        chip, node(doc, 'div', { class: 'cal-annot', 'data-annot-v': '1' }, [marker])]);
    const name = node(doc, 'span', { class: 'excel-calendar__row-label-name' });
    name.appendText('\n  ' + rowText + '\n  ');
    const row = node(doc, 'tr', { 'data-row-id': 'r' + ids, 'data-anchor-kind': 'slot', 'data-anchor-target': String(100 + ids) }, [
        node(doc, 'td', { class: 'excel-calendar__row-label' }, [node(doc, 'div', { class: 'excel-calendar__row-label-content' }, [name])]), cell]);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-annotation-scope': 'shifts:' + ids + ':1', 'data-annotations-enabled': '' }, [
        node(doc, 'table', {}, [node(doc, 'thead', {}, [node(doc, 'tr', {}, [th])]), node(doc, 'tbody', {}, [row])])]);
    doc.body.appendChild(grid);
    return { grid, cell, indicator, marker };
}

describe('F9 the context indicator of a chip', () => {
    for (const hidden of [false, true]) {
        it('is composed like the other controls (' + (hidden ? 'hidden' : 'shown') + '): short label, row, day', () => {
            const doc = new FakeDocument();
            const g = makeGrid(doc, 1, 'Sun', '13/12', 'Alhut morning', { hiddenIndicator: hidden });
            loadModule(doc, {});
            assert.equal(g.indicator.getAttribute('aria-label'), CTX + ', Alhut morning, Sun 13/12');
            assert.equal(g.indicator.getAttribute('data-annot-label'), CTX);
        });
    }

    it('is idempotent across passes and takes a fresh server label from a patch', () => {
        const doc = new FakeDocument();
        const g = makeGrid(doc, 1, 'Sun', '13/12', 'Alhut morning');
        const { api } = loadModule(doc, {});
        api.measure(doc);
        api.measure(doc);
        assert.equal(g.indicator.getAttribute('aria-label'), CTX + ', Alhut morning, Sun 13/12');
        g.indicator.setAttribute('aria-label', 'Has notes');
        api.measure(doc);
        assert.equal(g.indicator.getAttribute('aria-label'), 'Has notes, Alhut morning, Sun 13/12');
    });
});

describe('F9 the date header text is looked up per grid', () => {
    it('two grids on one page with the same date are each named from their own header', () => {
        const doc = new FakeDocument();
        const a = makeGrid(doc, 1, 'Sun', '13/12', 'Alhut morning');
        const b = makeGrid(doc, 2, 'Dom', '13.12', 'Turno');
        const { api } = loadModule(doc, {});
        api.measure(doc);
        assert.equal(a.marker.getAttribute('aria-label'), 'Notes: 2, Alhut morning, Sun 13/12');
        assert.equal(b.marker.getAttribute('aria-label'), 'Notes: 2, Turno, Dom 13.12', 'the second grid must not take the first grid\'s header text');
        assert.equal(b.indicator.getAttribute('aria-label'), CTX + ', Turno, Dom 13.12');
    });
});

describe('F9 a second pass writes nothing', () => {
    it('no setAttribute call on a composed control: not the label, not data-annot-label / data-annot-name', () => {
        const doc = new FakeDocument();
        const g = makeGrid(doc, 1, 'Sun', '13/12', 'Alhut morning');
        const { api } = loadModule(doc, {});
        const calls = [];
        for (const c of [g.marker, g.indicator]) {
            const original = c.setAttribute.bind(c);
            c.setAttribute = (name, value) => { calls.push(name + '=' + value); original(name, value); };
        }
        api.measure(doc);
        api.measure(doc);
        assert.deepEqual(calls, [], 'an unchanged name is not written again');
    });
});
