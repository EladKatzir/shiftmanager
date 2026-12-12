'use strict';
/**
 * UI-02-FX F9 (ruling R127): the accessible name of an annotation control carries WHAT it is (the server's short label), WHICH ROW
 * (the row's header text) and WHICH DAY (the column's date header text) - NT-38 "names carry date + row + type" - composed on the
 * CLIENT, at zero server bytes (the markup budget, 05 section 14, is not raised). The script that owns the controls
 * (wwwroot/js/calendar-annotation-expand.js) composes the name when the grid is initialised, after a grid refresh and after a cell
 * patch, reading the grid's own header cells (already localised and right-to-left correct).
 *
 * Run (Node 22, no packages):   node --test "tests/js/*.js"
 * The REAL module runs in a `vm` context over a small fake DOM (tests/js/helpers/fake_dom.js). The computed accessible names in
 * a real browser are phase B's job.
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { FakeDocument, node, loadModule } = require('./helpers/fake_dom.js');

const EN = {
    notes: n => 'Notes: ' + n, show: 'Show full text', edit: 'Edit free text',
    row: 'Alhut morning', badge: 'Desk 4', day1: 'Sun', day2: 'Mon', date1: '13/12', date2: '14/12',
    named1: 'Sun 13/12', named2: 'Mon 14/12'
};
const HE = {
    notes: n => 'הערות: ' + n, show: 'הצגת הטקסט המלא', edit: 'עריכת טקסט חופשי',
    row: 'משמרת בוקר', badge: 'דסק 4', day1: 'יום א׳', day2: 'יום ב׳', date1: '13/12', date2: '14/12',
    named1: 'יום א׳ 13/12', named2: 'יום ב׳ 14/12'
};
const D1 = '2026-12-13';
const D2 = '2026-12-14';

/** The grid the server renders: a date header per day (name, date, header band) and one shift row (label cell + two day cells). */
function makePage(L, options) {
    const o = Object.assign({ rowLabel: true, headerCells: true, enabled: true, bareHeaderBand: false }, options || {});
    const doc = new FakeDocument();

    const control = (cls, label) => node(doc, 'button', label === null ? { class: cls } : { class: cls, 'aria-label': label });
    const text = (cls, value) => { const s = node(doc, 'span', { class: cls }); s.textContent = value; return s; };

    const headerDay = (date, dayName, dayDate, band) => {
        const th = node(doc, 'th', { class: 'excel-calendar__header-day', scope: 'col', 'data-date': date });
        th.appendChild(text('excel-calendar__day-name', dayName));
        th.appendChild(text('excel-calendar__day-date', dayDate));
        if (band) th.appendChild(band);
        return th;
    };
    const headerBand = () => node(doc, 'div', { class: 'cal-annot cal-annot--header', 'data-anchor-kind': 'header', 'data-anchor-target': '0', 'data-annot-v': '2' }, [
        control('cal-notes-marker', L.notes(1)),
        control('cal-annot__expand', L.show),
        control('cal-annot__edit', L.edit)
    ]);
    const thead = node(doc, 'thead', { class: 'excel-calendar__header' }, [node(doc, 'tr', {}, o.headerCells
        ? [node(doc, 'th', { class: 'excel-calendar__corner' }), headerDay(D1, L.day1, L.date1, headerBand()), headerDay(D2, L.day2, L.date2, null)]
        : [node(doc, 'th', { class: 'excel-calendar__corner' })])]);

    const cellBand = () => node(doc, 'div', { class: 'cal-annot', 'data-annot-v': '3' }, [
        control('cal-notes-marker', L.notes(2)),
        control('cal-annot__expand', L.show),
        control('cal-annot__edit', L.edit)
    ]);
    const cells = [
        node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': D1 }, [cellBand()]),
        node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': D2 })
    ];
    const rowCells = [];
    if (o.rowLabel) {
        const name = node(doc, 'span', { class: 'excel-calendar__row-label-name' });
        name.appendText('\n    ' + L.row + '\n    ');
        const badge = node(doc, 'span', { class: 'company-badge' });
        badge.textContent = ' ' + L.badge;
        name.appendChild(badge);
        rowCells.push(node(doc, 'td', { class: 'excel-calendar__row-label' }, [node(doc, 'div', { class: 'excel-calendar__row-label-content' }, [name])]));
    }
    const row = node(doc, 'tr', { 'data-row-id': 'shift-100', 'data-anchor-kind': 'slot', 'data-anchor-target': '100', 'data-anchor-writable': 'true' }, rowCells.concat(cells));
    const tbody = node(doc, 'tbody', {}, [row]);
    const gridAttrs = { class: 'excel-calendar', 'data-annotation-scope': 'shifts:1:1' };
    if (o.enabled) gridAttrs['data-annotations-enabled'] = '';
    const grid = node(doc, 'div', gridAttrs, [node(doc, 'table', {}, [thead, tbody])]);
    doc.body.appendChild(grid);

    // the script loads after the grid is in the page: its first pass is the page load
    const { api, sandbox } = loadModule(doc, { Annotation_ShowText: L.show });
    const cell = cells[0];
    const page = {
        doc, api, sandbox, grid, row, cell, text, control, cellBand,
        marker: () => cell.querySelector('.cal-notes-marker'),
        expand: () => cell.querySelector('.cal-annot__expand'),
        edit: () => cell.querySelector('.cal-annot__edit'),
        headerMarker: () => thead.querySelector('.cal-notes-marker'),
        headerExpand: () => thead.querySelector('.cal-annot__expand'),
        headerEdit: () => thead.querySelector('.cal-annot__edit'),
        names: () => [page.marker(), page.expand(), page.edit()].map(c => c.getAttribute('aria-label')),
        /** What the page does after a grid refresh: it fires the event the module already listens to. */
        refresh: () => doc.fire('calendar:grid-refreshed', doc)
    };
    return page;
}

for (const [language, L] of [['English', EN], ['Hebrew', HE]]) {
    describe('F9 names, ' + language + ' fixture', () => {
        it('a cell control is named: short label, row header text, date header text', () => {
            const p = makePage(L);
            assert.deepEqual(p.names(), [
                L.notes(2) + ', ' + L.row + ', ' + L.named1,
                L.show + ', ' + L.row + ', ' + L.named1,
                L.edit + ', ' + L.row + ', ' + L.named1
            ]);
        });

        it('the row text is the row label itself: the company badge inside the row header is not part of it', () => {
            const p = makePage(L);
            assert.ok(!p.marker().getAttribute('aria-label').includes(L.badge));
        });

        it('a header-band control carries the date (it has no row): short label + date header text', () => {
            const p = makePage(L);
            assert.equal(p.headerMarker().getAttribute('aria-label'), L.notes(1) + ', ' + L.named1);
            assert.equal(p.headerExpand().getAttribute('aria-label'), L.show + ', ' + L.named1);
            assert.equal(p.headerEdit().getAttribute('aria-label'), L.edit + ', ' + L.named1);
        });
    });
}

describe('F9 idempotent', () => {
    it('running again, a refresh and a direct call never append twice, and the short label is kept once', () => {
        const p = makePage(EN);
        const once = p.names();
        p.api.measure(p.doc);
        p.api.measure(p.doc);
        p.refresh();
        p.api.nameControl(p.marker());
        assert.deepEqual(p.names(), once);
        assert.equal(p.marker().getAttribute('data-annot-label'), 'Notes: 2');
        assert.equal(p.marker().getAttribute('data-annot-name'), once[0]);
    });

    it('a copy of a composed control (attributes and all) is not composed twice', () => {
        const p = makePage(EN);
        const original = p.expand();
        const copy = p.control('cal-annot__expand', original.getAttribute('aria-label'));
        copy.setAttribute('data-annot-label', original.getAttribute('data-annot-label'));
        copy.setAttribute('data-annot-name', original.getAttribute('data-annot-name'));
        p.cell.querySelector('.cal-annot').appendChild(copy);
        p.refresh();
        assert.equal(copy.getAttribute('aria-label'), 'Show full text, Alhut morning, Sun 13/12');
    });
});

describe('F9 after a patch', () => {
    it('a container patched in later (a fresh server label) is named on the next refresh / patch pass', () => {
        const p = makePage(EN);
        const second = p.doc.querySelector('td[data-date="' + D2 + '"]');
        second.appendChild(p.cellBand());
        assert.equal(second.querySelector('.cal-notes-marker').getAttribute('aria-label'), 'Notes: 2', 'before the pass: the server label');

        p.refresh();

        assert.equal(second.querySelector('.cal-notes-marker').getAttribute('aria-label'), 'Notes: 2, Alhut morning, Mon 14/12');
        assert.equal(second.querySelector('.cal-annot__edit').getAttribute('aria-label'), 'Edit free text, Alhut morning, Mon 14/12');
    });

    it('a control whose label was replaced by the server (the count changed) is composed from the NEW label, not appended', () => {
        const p = makePage(EN);
        p.marker().setAttribute('aria-label', 'Notes: 3');

        p.api.measure(p.doc);

        assert.equal(p.marker().getAttribute('aria-label'), 'Notes: 3, Alhut morning, Sun 13/12');
        assert.equal(p.marker().getAttribute('data-annot-label'), 'Notes: 3');
    });

    it('a patched container replaces the old one: only the new one is named, once', () => {
        const p = makePage(EN);
        const old = p.cell.querySelector('.cal-annot');
        p.cell.removeChild(old);
        p.cell.appendChild(p.cellBand());
        p.refresh();
        p.refresh();
        assert.equal(p.cell.querySelectorAll('.cal-notes-marker').length, 1);
        assert.equal(p.marker().getAttribute('aria-label'), 'Notes: 2, Alhut morning, Sun 13/12');
    });
});

describe('F9 fallbacks', () => {
    it('no row header: the short label + the date', () => {
        const p = makePage(EN, { rowLabel: false });
        assert.equal(p.marker().getAttribute('aria-label'), 'Notes: 2, Sun 13/12');
    });

    it('no date header: the short label + the row', () => {
        const p = makePage(EN, { headerCells: false });
        assert.equal(p.marker().getAttribute('aria-label'), 'Notes: 2, Alhut morning');
    });

    it('neither: the short label is left as it is, and nothing is stored', () => {
        const p = makePage(EN, { rowLabel: false, headerCells: false });
        assert.deepEqual(p.names(), ['Notes: 2', 'Show full text', 'Edit free text']);
        assert.equal(p.marker().hasAttribute('data-annot-label'), false);
        assert.equal(p.marker().hasAttribute('data-annot-name'), false);
    });

    it('a control with no name (the hidden expand button) is left alone; a grid without the annotation surface is not touched', () => {
        const p = makePage(EN);
        const bare = p.control('cal-annot__expand', null);
        bare.hidden = true;
        p.cell.querySelector('.cal-annot').appendChild(bare);
        p.refresh();
        assert.equal(bare.hasAttribute('aria-label'), false);

        const off = makePage(EN, { enabled: false });
        off.refresh();
        assert.deepEqual(off.names(), ['Notes: 2', 'Show full text', 'Edit free text']);
    });
});

describe('F9 the controls the module itself names and opens', () => {
    it('an expand button revealed because its text overflows is named (the script gives it its short label, then the context)', () => {
        const p = makePage(EN);
        const band = p.cell.querySelector('.cal-annot');
        const preview = p.text('cal-annot__text', 'a long text');
        preview.scrollHeight = 120;
        preview.clientHeight = 40;
        const hidden = p.control('cal-annot__expand', null);
        hidden.hidden = true;
        const box = node(p.doc, 'div', {}, [preview, hidden]);
        band.appendChild(box);

        p.api.measure(p.doc);

        assert.equal(hidden.hidden, false);
        assert.equal(hidden.getAttribute('aria-label'), 'Show full text, Alhut morning, Sun 13/12');
    });

    it('the popover dialog takes the control\'s full name (and is named even when it opens before the first pass)', () => {
        const p = makePage(EN);
        p.marker().setAttribute('aria-label', 'Notes: 5');           // not yet composed: a patch landed just before the click
        p.api.open(p.marker());
        const popover = p.doc.querySelector('.cal-annot-popover');
        assert.equal(popover.getAttribute('aria-label'), 'Notes: 5, Alhut morning, Sun 13/12');
        p.api.close();
    });

    it('the shared floating pencil is named for the cell it is shown over, and again for the next one, never accumulating', () => {
        const p = makePage(EN);
        const pencil = p.control('cal-annot__edit cal-annot__edit--floating', 'Edit free text');
        p.grid.appendChild(pencil);
        const second = p.doc.querySelector('td[data-date="' + D2 + '"]');

        p.api.nameControl(pencil, p.cell);
        assert.equal(pencil.getAttribute('aria-label'), 'Edit free text, Alhut morning, Sun 13/12');
        p.refresh();
        assert.equal(pencil.getAttribute('aria-label'), 'Edit free text, Alhut morning, Sun 13/12', 'the periodic pass leaves it as its owner named it');
        p.api.nameControl(pencil, second);
        assert.equal(pencil.getAttribute('aria-label'), 'Edit free text, Alhut morning, Mon 14/12');
    });
});
