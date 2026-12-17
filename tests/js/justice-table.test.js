'use strict';
/**
 * Plan 10 (Justice redesign), batch B2, section 5.3: the client half of the ONE Justice table renderer. The server writes the table
 * (Pages/Shared/Justice/_JusticeTable.cshtml); the REAL justice.js adds the behaviour, all of it delegated on the document so it also
 * serves a fragment that arrives after load: sorting (the `tbody.fair-item` blocks of one table, or the `li.fair-crow` rows of the
 * drawer's compact list), the expand button, the collapsed grey section, and the auto-submit of the full page's forms.
 *
 * What is pinned here and why:
 *  - sort keys are the raw `data-sort-*` numbers, never the displayed text ("9 = 6 + 3" sorts below "10 = 7 + 3" as text, above it as a number);
 *  - the grey section (`tbody.fair-notcounted`) is never reordered, and a row's detail travels with the row;
 *  - the three clicks of a Shifts DESK row: the expand button in the Total cell expands, the name `<a>` follows its own link, and a click
 *    anywhere else on the row drills (the existing drill handler's "a click inside a button or a link is not a drill" rule);
 *  - the drawer never navigates away on a form change: only `form[data-fair-autosubmit]` (full page) submits, never inside `.justice-drawer`,
 *    and never for a date input (its dates wait for Apply).
 *
 * Run (Node 22, no packages):   node --test tests/js/justice-table.test.js
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const DRILL = '/Admin/Analytics?tab=shifts&mol=1&rows=people&desk=1&period=month&from=2026-12-01';

/** One `tbody.fair-item`: the row, and (when `detail`) the hidden detail row. `drill` makes the row a full-page drill row. */
function item(doc, id, o) {
    const attrs = { class: 'fair-item', 'data-fair-row': id };
    for (const [k, v] of Object.entries(o.sort || {})) attrs['data-sort-' + k] = v;
    const rowAttrs = { class: o.drill ? 'fair-row drillable' : 'fair-row' };
    if (o.drill) Object.assign(rowAttrs, { tabindex: '0', 'data-drill-href': DRILL });
    const name = o.drill ? node(doc, 'a', { href: DRILL, class: 'name-link' }) : node(doc, 'span', { class: 'name-text' });
    const nameCell = node(doc, 'th', { scope: 'row' }, [name]);
    const expand = o.detail ? node(doc, 'button', { type: 'button', class: 'fair-expand', 'aria-expanded': 'false', 'aria-controls': 'fair-detail-' + id }) : null;
    const total = node(doc, 'td', { class: 'fair-total', 'data-fair-col': 'total' }, expand ? [node(doc, 'span', { class: 'fair-num' }), expand] : [node(doc, 'span', { class: 'fair-num' })]);
    const cells = node(doc, 'tr', rowAttrs, [nameCell, total, node(doc, 'td', { class: 'fair-diff' })]);
    const children = [cells];
    let detail = null;
    if (o.detail) {
        detail = node(doc, 'tr', { id: 'fair-detail-' + id, class: 'fair-detail', hidden: '' }, [node(doc, 'td', { colspan: '3' })]);
        children.push(detail);
    }
    const body = node(doc, 'tbody', attrs, children);
    return { body, row: cells, name, total, expand, detail, nameCell };
}

function header(doc, key, sort) {
    const button = node(doc, 'button', { type: 'button', class: 'fair-sort', 'data-sort-key': key });
    const th = node(doc, 'th', { scope: 'col', 'aria-sort': sort || 'none', 'data-fair-col': key }, [button]);
    return { th, button };
}

/** A full-page table: header (name, total, diff, pct, b-morning), the given items, and a grey section. */
function makeTable(items, options) {
    const o = Object.assign({ notCounted: true }, options || {});
    const page = createPage({ touch: false, pathname: '/Admin/Analytics' });
    const doc = page.doc;
    const heads = { name: header(doc, 'name'), total: header(doc, 'total', 'descending'), diff: header(doc, 'diff'), pct: header(doc, 'pct'), 'b-morning': header(doc, 'b-morning') };
    const thead = node(doc, 'thead', {}, [node(doc, 'tr', {}, Object.values(heads).map((h) => h.th))]);
    const built = items.map((spec) => item(doc, spec.id, spec));
    const children = [thead].concat(built.map((b) => b.body));
    let grey = null;
    if (o.notCounted) {
        const toggle = node(doc, 'button', { type: 'button', class: 'fair-toggle', 'aria-expanded': 'false' });
        grey = node(doc, 'tbody', { class: 'fair-notcounted', 'data-collapsed': 'true' }, [
            node(doc, 'tr', { class: 'fair-divider' }, [node(doc, 'th', { colspan: '3' }, [toggle])]),
            node(doc, 'tr', { class: 'fair-row fair-row--muted fair-muted-item', 'data-fair-row': 'p9', hidden: '' }, [node(doc, 'th', { scope: 'row' })]),
        ]);
        grey.toggle = toggle;
        children.push(grey);
    }
    const table = node(doc, 'table', { class: 'fair-table jt', 'data-fair-unit': 'shifts' }, children);
    doc.body.appendChild(node(doc, 'div', { class: 'justice-tabs' }, [node(doc, 'section', { class: 'fair-block' }, [table])]));
    loadScripts(page, ['justice.js']);
    domContentLoaded(page);
    return Object.assign(page, { table, heads, built, grey });
}

const order = (table) => table.querySelectorAll('tbody.fair-item').map((b) => b.getAttribute('data-fair-row'));

const FOUR = [
    { id: 'p1', sort: { name: 'Dana', total: '10', diff: '4', pct: '67', 'b-morning': '6' } },
    { id: 'p2', sort: { name: 'Gil', total: '9', diff: '0', pct: '0', 'b-morning': '3' } },
    { id: 'p3', sort: { name: 'Avi', total: '4', diff: '-2', pct: '', 'b-morning': '1' } },
    { id: 'p4', sort: { name: 'Noa', total: '100', diff: '-2', pct: '-33', 'b-morning': '2' } },
];

describe('Justice table: sorting', () => {
    it('sorts by the raw data-sort numbers, never by the displayed text (total, a time-range column, difference, percent)', () => {
        const p = makeTable(FOUR);
        // the shown text of the totals would sort "10 = 7 + 3" before "9 = 6 + 3" and "100" before "4": the numbers decide
        assert.deepEqual(order(p.table), ['p1', 'p2', 'p3', 'p4']);
        const e = p.doc.dispatch('click', p.heads.total.button);
        assert.deepEqual(e.errors, []);
        assert.deepEqual(order(p.table), ['p3', 'p2', 'p1', 'p4'], 'total, second click on a descending header: ascending');
        p.doc.dispatch('click', p.heads['b-morning'].button);
        assert.deepEqual(order(p.table), ['p1', 'p2', 'p4', 'p3'], 'a time-range column, largest first');
        p.doc.dispatch('click', p.heads.diff.button);
        assert.deepEqual(order(p.table), ['p1', 'p2', 'p3', 'p4'], 'difference: 4, 0, then the two -2 in their table order (a stable sort)');
        p.doc.dispatch('click', p.heads.pct.button);
        assert.deepEqual(order(p.table), ['p1', 'p2', 'p4', 'p3'], 'percent: a blank value (no expected figure) sorts last, not as zero');
    });

    it('sets aria-sort on the active header only, starts names ascending and numbers descending, and flips on a second click', () => {
        const p = makeTable(FOUR);
        const sorts = () => Object.keys(p.heads).map((k) => p.heads[k].th.getAttribute('aria-sort'));
        assert.deepEqual(sorts(), ['none', 'descending', 'none', 'none', 'none']);

        p.doc.dispatch('click', p.heads.name.button);
        assert.deepEqual(sorts(), ['ascending', 'none', 'none', 'none', 'none'], 'the Total header is reset');
        assert.deepEqual(order(p.table), ['p3', 'p1', 'p2', 'p4'], 'Avi, Dana, Gil, Noa');
        p.doc.dispatch('click', p.heads.name.button);
        assert.deepEqual(sorts(), ['descending', 'none', 'none', 'none', 'none']);
        assert.deepEqual(order(p.table), ['p4', 'p2', 'p1', 'p3']);

        p.doc.dispatch('click', p.heads.diff.button);
        assert.deepEqual(sorts(), ['none', 'none', 'descending', 'none', 'none'], 'a number column starts with the biggest');
    });
});

describe('Justice table: the compact list of the drawer', () => {
    it('the "Sort by" select reorders the li.fair-crow rows, each with its detail inside it', () => {
        const page = createPage({ touch: false, pathname: '/Calendar/Shifts' });
        const doc = page.doc;
        const crow = (id, name, total, diff) => {
            const detail = node(doc, 'div', { id: 'fair-detail-' + id, hidden: '' });
            return node(doc, 'li', { class: 'fair-crow', 'data-fair-row': id, 'data-sort-name': name, 'data-sort-total': total, 'data-sort-diff': diff }, [node(doc, 'div', { class: 'fair-crow__l1' }), detail]);
        };
        const rows = [crow('d1', 'Desk S', '35', '7'), crow('d2', 'Desk L', '73', '-7'), crow('d3', 'Desk Z', '0', '0')];
        const list = node(doc, 'ol', { class: 'fair-clist', 'data-fair-sortable': '' }, rows);
        const select = node(doc, 'select', { 'data-fair-sort-select': '' });
        const grey = node(doc, 'ol', { class: 'fair-clist fair-notcounted' }, [crow('p9', 'Eli', '8', '0')]);
        doc.body.appendChild(node(doc, 'div', { class: 'justice-drawer' }, [node(doc, 'section', { class: 'fair-block' }, [select, list, grey])]));
        loadScripts(page, ['justice.js']);
        domContentLoaded(page);
        const ids = () => list.querySelectorAll('li.fair-crow').map((li) => li.getAttribute('data-fair-row'));

        select.value = 'name';
        const e = doc.dispatch('change', select);
        assert.deepEqual(e.errors, []);
        assert.deepEqual(ids(), ['d2', 'd1', 'd3'], 'Desk L, Desk S, Desk Z');
        select.value = 'total';
        doc.dispatch('change', select);
        assert.deepEqual(ids(), ['d2', 'd1', 'd3'], 'largest first: 73, 35, 0');
        select.value = 'diff';
        doc.dispatch('change', select);
        assert.deepEqual(ids(), ['d1', 'd3', 'd2'], 'difference, largest first');
        assert.equal(rows[1].children[1].getAttribute('id'), 'fair-detail-d2', 'the detail stays inside its row');
        assert.deepEqual(grey.children.map((li) => li.getAttribute('data-fair-row')), ['p9'], 'the grey list is not sorted');
    });
});

describe('Justice table: the grey section and the expand button', () => {
    it('the grey section stays last through every sort, and its toggle collapses and opens the muted rows', () => {
        const p = makeTable(FOUR);
        p.doc.dispatch('click', p.heads.name.button);
        p.doc.dispatch('click', p.heads.diff.button);
        assert.equal(p.table.children[p.table.children.length - 1], p.grey, 'tbody.fair-notcounted is never reordered');
        assert.deepEqual(order(p.table).length, 4);

        const muted = p.grey.querySelectorAll('tr.fair-muted-item')[0];
        assert.equal(muted.hidden, true);
        p.doc.dispatch('click', p.grey.toggle);
        assert.equal(p.grey.getAttribute('data-collapsed'), 'false');
        assert.equal(p.grey.toggle.getAttribute('aria-expanded'), 'true');
        assert.equal(muted.hidden, false);
        p.doc.dispatch('click', p.grey.toggle);
        assert.equal(p.grey.getAttribute('data-collapsed'), 'true');
        assert.equal(p.grey.toggle.getAttribute('aria-expanded'), 'false');
        assert.equal(muted.hidden, true);
    });

    it('the expand button toggles aria-expanded and the hidden state of the detail row it controls', () => {
        const p = makeTable([{ id: 'p1', detail: true, sort: { name: 'Dana', total: '10' } }, { id: 'p2', detail: true, sort: { name: 'Gil', total: '6' } }]);
        const [first, second] = p.built;
        assert.equal(first.detail.hidden, true);

        const e = p.doc.dispatch('click', first.expand);
        assert.deepEqual(e.errors, []);
        assert.equal(first.expand.getAttribute('aria-expanded'), 'true');
        assert.equal(first.detail.hidden, false);
        assert.equal(second.detail.hidden, true, 'only the controlled row opens');
        p.doc.dispatch('click', first.expand);
        assert.equal(first.expand.getAttribute('aria-expanded'), 'false');
        assert.equal(first.detail.hidden, true);
    });

    it('the expand button of a person row (a row that is not a drill row) never navigates', () => {
        const p = makeTable([{ id: 'p1', detail: true, sort: { name: 'Dana', total: '10' } }]);
        p.doc.dispatch('click', p.built[0].expand);
        p.doc.dispatch('click', p.built[0].name);
        assert.equal(p.win.location.href, undefined);
    });
});

describe('Justice table: a Shifts desk row (drillable, with an expand button in its Total cell)', () => {
    const desk = () => makeTable([{ id: 'd1', drill: true, detail: true, sort: { name: 'Desk S', total: '35' } }]);

    it('a click on the expand button expands the detail and does not drill', () => {
        const p = desk();
        p.doc.dispatch('click', p.built[0].expand);
        assert.equal(p.built[0].detail.hidden, false);
        assert.equal(p.built[0].expand.getAttribute('aria-expanded'), 'true');
        assert.equal(p.win.location.href, undefined, 'a click inside a button is not a drill');
    });

    it('a click on the name link is the link\'s own: the row handler does not take the click', () => {
        const p = desk();
        const e = p.doc.dispatch('click', p.built[0].name);
        assert.deepEqual(e.errors, []);
        assert.equal(p.win.location.href, undefined, 'the browser follows the href; the script does not navigate');
        assert.equal(e.defaultPrevented, false, 'the link keeps its default action');
        assert.equal(p.built[0].detail.hidden, true);
    });

    it('a click anywhere else on the row drills to the row\'s data-drill-href', () => {
        const p = desk();
        p.doc.dispatch('click', p.built[0].total.children[0]);
        assert.equal(p.win.location.href, DRILL);
        const q = desk();
        q.doc.dispatch('click', q.built[0].nameCell);
        assert.equal(q.win.location.href, DRILL);
    });
});

describe('Justice table: the full page versus the drawer', () => {
    it('a drillable group row of the full page navigates on a click outside its link, and sorting a header never navigates', () => {
        const p = makeTable([{ id: 'd1', drill: true, sort: { name: 'Desk S', total: '35' } }, { id: 'd2', drill: true, sort: { name: 'Desk L', total: '73' } }]);
        p.doc.dispatch('click', p.heads.total.button);
        assert.equal(p.win.location.href, undefined, 'a header button is not a row');
        p.doc.dispatch('click', p.built[1].row.children[2]);
        assert.equal(p.win.location.href, DRILL);
    });

    it('a data-justice-fragment-link in a row that is not drillable is left to justice-panel.js: justice.js neither navigates nor cancels it', () => {
        const page = createPage({ touch: false, pathname: '/Calendar/Shifts' });
        const doc = page.doc;
        const link = node(doc, 'a', { href: DRILL, 'data-justice-fragment-link': '' });
        const cell = node(doc, 'td', {}, [node(doc, 'span', { class: 'fair-num' })]);
        const row = node(doc, 'li', { class: 'fair-crow', 'data-fair-row': 'd1' }, [node(doc, 'div', { class: 'fair-crow__l1' }, [link]), cell]);
        doc.body.appendChild(node(doc, 'div', { class: 'justice-drawer' }, [node(doc, 'ol', { class: 'fair-clist', 'data-fair-sortable': '' }, [row])]));
        loadScripts(page, ['justice.js']);
        domContentLoaded(page);

        const e = doc.dispatch('click', link);
        assert.deepEqual(e.errors, []);
        assert.equal(e.defaultPrevented, false);
        assert.equal(page.win.location.href, undefined);
        doc.dispatch('click', cell);
        assert.equal(page.win.location.href, undefined, 'a drawer row has no data-drill-href: nothing to follow');
    });

    it('only form[data-fair-autosubmit] submits on change: never inside the drawer, never for a date input', () => {
        const page = createPage({ touch: false, pathname: '/Admin/Analytics' });
        const doc = page.doc;
        const submitted = [];
        const form = (attrs, children) => {
            const f = node(doc, 'form', Object.assign({ method: 'get' }, attrs), children);
            f.requestSubmit = () => submitted.push(f.getAttribute('class'));
            f.submit = f.requestSubmit;
            return f;
        };
        const select = node(doc, 'select', { name: 'cmp' });
        const date = node(doc, 'input', { type: 'date', name: 'cmpFrom' });
        const auto = form({ class: 'full-page', 'data-fair-autosubmit': '' }, [select, date]);
        const plain = form({ class: 'plain' }, [node(doc, 'select', { name: 'x' })]);
        const inDrawerSelect = node(doc, 'select', { name: 'cmp', 'data-justice-fragment-select': '' });
        const drawerForm = form({ class: 'drawer', 'data-fair-autosubmit': '' }, [inDrawerSelect]);
        doc.body.appendChild(auto);
        doc.body.appendChild(plain);
        doc.body.appendChild(node(doc, 'div', { class: 'justice-drawer' }, [drawerForm]));
        loadScripts(page, ['justice.js']);
        domContentLoaded(page);

        doc.dispatch('change', select);
        assert.deepEqual(submitted, ['full-page'], 'a select of an autosubmit form submits');
        doc.dispatch('change', date);
        assert.deepEqual(submitted, ['full-page'], 'a date waits for Apply');
        doc.dispatch('change', plain.children[0]);
        assert.deepEqual(submitted, ['full-page'], 'a form without data-fair-autosubmit does not submit');
        const e = doc.dispatch('change', inDrawerSelect);
        assert.deepEqual(e.errors, []);
        assert.deepEqual(submitted, ['full-page'], 'inside .justice-drawer nothing submits: the calendar would navigate away');
    });
    it('M7 (final fix): Apply with both compare dates filled means a custom comparison on the full page, without choosing "Custom dates" first', () => {
        const page = createPage({ touch: false, pathname: '/Admin/Analytics' });
        const doc = page.doc;
        const build = (attrs, kind, from, to) => {
            const select = node(doc, 'select', { name: 'cmp' });
            select.value = kind;
            const apply = node(doc, 'button', { type: 'submit', class: 'btn btn-ghost btn-sm justice-form__apply' });
            const fromInput = node(doc, 'input', { type: 'date', name: 'cmpFrom' });
            const toInput = node(doc, 'input', { type: 'date', name: 'cmpTo' });
            fromInput.value = from;      // the fake DOM keeps a control's value as a property, not from its attribute
            toInput.value = to;
            const f = node(doc, 'form', Object.assign({ method: 'get', class: 'justice-form justice-form--compare', 'data-fair-autosubmit': '' }, attrs), [
                select, fromInput, toInput, apply]);
            return { form: f, select, apply };
        };
        const none = build({}, '', '2026-11-01', '2026-11-07');
        const preset = build({}, 'prev', '2026-11-01', '2026-11-07');
        const half = build({}, '', '', '2026-11-07');
        const viaList = build({}, 'prev', '2026-11-01', '2026-11-07');
        const inDrawer = build({ 'data-justice-fragment-form': '' }, '', '2026-11-01', '2026-11-07');
        [none, preset, half, viaList].forEach((x) => doc.body.appendChild(x.form));
        doc.body.appendChild(node(doc, 'div', { class: 'justice-drawer' }, [inDrawer.form]));
        loadScripts(page, ['justice.js']);
        domContentLoaded(page);

        const e1 = doc.dispatch('submit', none.form, { submitter: none.apply });
        assert.deepEqual(e1.errors, []);
        assert.equal(none.select.value, 'custom', 'no kind chosen, both dates filled: the dates are what the person means');
        doc.dispatch('submit', preset.form, { submitter: preset.apply });
        assert.equal(preset.select.value, 'custom', 'typed dates win over a preset still shown in the list');
        doc.dispatch('submit', half.form, { submitter: half.apply });
        assert.equal(half.select.value, '', 'one date only: the form goes as it stands');
        doc.dispatch('submit', viaList.form);
        assert.equal(viaList.select.value, 'prev', 'a submit that did not come from Apply (the list auto-submits) keeps the list\'s choice');
        doc.dispatch('submit', inDrawer.form, { submitter: inDrawer.apply });
        assert.equal(inDrawer.select.value, '', 'the drawer\'s forms are the panel\'s business');
    });
});
