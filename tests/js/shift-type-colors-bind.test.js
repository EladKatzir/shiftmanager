'use strict';
// Plan 11, batch A1 (A.3.3): the browser wiring of the live colour preview in Blueprints (the create form and the "Edit color" dialog),
// run INSIDE a vm context against the small fake DOM (tests/js/fake-dom.js). The markup it binds is the contract of
// Pages/Owner/_ShiftColorPreview.cshtml (checked by BlueprintsShiftColorMarkupTests). What this cannot prove - real colour pickers, real
// computed colours, the rendered contrast - is the browser lane (plan 5.6).
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { FakeDocument, FakeEvent } = require('./fake-dom');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const SOURCE = fs.readFileSync(path.join(JS_DIR, 'shift-type-colors.js'), 'utf8');

/** An element with the attributes, a style object that records custom properties, and the parent it was appended to. */
function el(doc, parent, tag, attrs) {
    const e = doc.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) e.setAttribute(k, v);
    e.style = { props: {}, setProperty(k, v) { this.props[k] = v; }, removeProperty(k) { delete this.props[k]; } };
    (parent || doc.body).appendChild(e);
    return e;
}

/**
 * The preview as the partial renders it, plus the inputs it reads. `mode` 'create' wires the name / time inputs by id (the create form);
 * 'edit' wires only the picker and the checkbox and carries the row's name and time as data attributes (the dialog).
 */
function page(mode, options) {
    options = options || {};
    const p = mode === 'create' ? 'create' : 'edit';
    const doc = new FakeDocument();
    const inputs = {
        color: el(doc, null, 'input', { id: p + '-color', type: 'color' }),
        none: el(doc, null, 'input', { id: p + '-none', type: 'checkbox' })
    };
    inputs.color.value = '#3B82F6';
    inputs.none.checked = options.noneChecked !== false;
    const rootAttrs = {
        'data-shift-color-preview': '',
        'data-pv-color-input': p + '-color',
        'data-pv-none-input': p + '-none',
        'data-placeholder': 'Shift name',
        'data-person': 'Dana',
        'data-text-black': 'Black',
        'data-text-white': 'White',
        'data-ui-hebrew': options.hebrew ? 'true' : 'false'
    };
    if (mode === 'create') {
        inputs.nameEn = el(doc, null, 'input', { id: 'create-name-en', type: 'text' });
        inputs.nameHe = el(doc, null, 'input', { id: 'create-name-he', type: 'text' });
        inputs.start = el(doc, null, 'input', { id: 'create-start', type: 'time' });
        inputs.end = el(doc, null, 'input', { id: 'create-end', type: 'time' });
        inputs.start.value = '09:00';
        inputs.end.value = '17:00';
        Object.assign(rootAttrs, {
            'data-pv-name-en-input': 'create-name-en', 'data-pv-name-he-input': 'create-name-he',
            'data-pv-start-input': 'create-start', 'data-pv-end-input': 'create-end'
        });
    } else {
        rootAttrs['data-display-name'] = options.name || 'Morning';
        rootAttrs['data-preview-time'] = options.time || '08:00–16:00';
    }
    const root = el(doc, null, 'div', rootAttrs);
    const panes = ['light', 'dark'].map((theme) => {
        const pane = el(doc, root, 'div', { 'data-pv-pane': theme });
        el(doc, pane, 'span', { 'data-pv-name': '' });
        el(doc, pane, 'span', { 'data-pv-person': '' });
        el(doc, pane, 'span', { 'data-pv-time': '' });
        return pane;
    });
    const readout = el(doc, root, 'div', { 'data-role': 'readout', hidden: '' });
    const textName = el(doc, readout, 'strong', { 'data-role': 'text-name' });
    const ratio = el(doc, readout, 'bdi', { 'data-role': 'ratio' });
    const none = el(doc, root, 'p', { 'data-role': 'none' });
    const warnLight = el(doc, root, 'p', { 'data-role': 'warn-light', hidden: '' });
    const warnDark = el(doc, root, 'p', { 'data-role': 'warn-dark', hidden: '' });

    const win = {};
    win.window = win;
    const sandbox = { window: win, document: doc, console };
    vm.createContext(sandbox);
    vm.runInContext(SOURCE, sandbox, { filename: 'shift-type-colors.js' });

    const names = (pane) => pane.querySelector('[data-pv-name]').textContent;
    const fire = (input, type) => input.dispatch(new FakeEvent(type));
    return { doc, win, root, inputs, panes, readout, textName, ratio, none, warnLight, warnDark, names, fire, api: win.ShiftTypeColors };
}

test('A1 preview wiring: the script binds the preview on load and offers its API', () => {
    const t = page('create');
    assert.ok(t.api && typeof t.api.bindPreview === 'function' && typeof t.api.refresh === 'function' && typeof t.api.init === 'function', 'window.ShiftTypeColors');
    assert.equal(typeof t.api.readableTextOn, 'function', 'the rule is exposed next to the wiring');
    assert.equal(t.root.getAttribute('data-pv-bound'), 'true', 'bound once on load');
});

test('A1 preview wiring: picking a colour paints both panes at once (input), the readout waits for the choice (change)', () => {
    const t = page('create', { noneChecked: false });
    t.inputs.color.value = '#FFFF00';
    t.fire(t.inputs.color, 'input');

    for (const pane of t.panes) {
        assert.equal(pane.style.props['--type-fill'], '#FFFF00', 'the fill, in both panes');
        assert.equal(pane.style.props['--type-text'], '#000000', 'black on yellow');
        assert.equal(pane.getAttribute('data-colored'), 'true');
    }
    const before = t.api.contrastRatio('#3B82F6', t.api.readableTextOn('#3B82F6')).toFixed(1) + ':1';
    assert.equal(t.ratio.textContent, before, 'the live region still shows the committed colour: it is not written on every tick of the picker');

    t.fire(t.inputs.color, 'change');
    assert.equal(t.readout.hidden, false);
    assert.equal(t.textName.textContent, 'Black');
    assert.equal(t.ratio.textContent, (t.api.contrastRatio('#FFFF00', '#000000')).toFixed(1) + ':1');
    assert.equal(t.none.hidden, true, 'the "no colour" line gives way to the readout');

    t.inputs.color.value = '#3D5A80';
    t.fire(t.inputs.color, 'input');
    t.fire(t.inputs.color, 'change');
    assert.equal(t.panes[1].style.props['--type-text'], '#FFFFFF', 'white on a dark blue');
    assert.equal(t.textName.textContent, 'White');
});

test('A1 preview wiring: the create form reads the name and the time inputs live, in the language of the page', () => {
    const t = page('create', { noneChecked: false });
    assert.equal(t.names(t.panes[0]), 'Shift name', 'both names empty: the placeholder');
    assert.equal(t.panes[0].querySelector('[data-pv-time]').textContent, '09:00–17:00');

    t.inputs.nameEn.value = 'Late';
    t.fire(t.inputs.nameEn, 'input');
    assert.equal(t.names(t.panes[0]), 'Late');
    assert.equal(t.names(t.panes[1]), 'Late', 'the same name in both panes');

    t.inputs.nameHe.value = 'מאוחר';
    t.fire(t.inputs.nameHe, 'input');
    assert.equal(t.names(t.panes[0]), 'Late', 'an English page keeps the English name once it has one');

    t.inputs.end.value = '23:30';
    t.fire(t.inputs.end, 'input');
    assert.equal(t.panes[1].querySelector('[data-pv-time]').textContent, '09:00–23:30');
    assert.equal(t.panes[0].querySelector('[data-pv-person]').textContent, 'Dana');

    const he = page('create', { noneChecked: false, hebrew: true });
    he.inputs.nameEn.value = 'Late';
    he.inputs.nameHe.value = 'מאוחר';
    he.fire(he.inputs.nameHe, 'input');
    assert.equal(he.names(he.panes[0]), 'מאוחר', 'a Hebrew page shows the Hebrew name');
});

test('A1 preview wiring: the dialog reads the name and time of the row, and a reopened dialog shows the next row', () => {
    const t = page('edit', { noneChecked: false, name: 'Morning', time: '08:00–16:00' });
    t.inputs.color.value = '#2E7D32';
    t.api.refresh(t.root);
    assert.equal(t.names(t.panes[0]), 'Morning');
    assert.equal(t.panes[0].querySelector('[data-pv-time]').textContent, '08:00–16:00');
    assert.equal(t.panes[0].style.props['--type-fill'], '#2E7D32');

    // the dialog opens for a second row: it writes the row's data and its colour, then asks for a refresh
    t.root.setAttribute('data-display-name', 'Extra <b>');
    t.root.setAttribute('data-preview-time', '12:00–18:00');
    t.inputs.color.value = '#FFFF00';
    t.api.refresh(t.root);
    assert.equal(t.names(t.panes[1]), 'Extra <b>', 'taken as text');
    assert.equal(t.panes[1].querySelector('[data-pv-time]').textContent, '12:00–18:00');
    assert.equal(t.panes[1].style.props['--type-fill'], '#FFFF00');
    assert.equal(t.textName.textContent, 'Black');
});

test('A1 preview wiring: "No color" switches the picker off and the panes show today\'s look', () => {
    const t = page('create', { noneChecked: false });
    t.inputs.color.value = '#3B82F6';
    t.fire(t.inputs.color, 'change');
    assert.equal(t.panes[0].getAttribute('data-colored'), 'true');
    assert.ok(!t.inputs.color.disabled, "a colour is chosen: the picker is on");

    t.inputs.none.checked = true;
    t.fire(t.inputs.none, 'change');
    assert.equal(t.inputs.color.disabled, true, 'a disabled picker is not posted');
    for (const pane of t.panes) {
        assert.equal(pane.style.props['--type-fill'], undefined, 'no fill');
        assert.equal(pane.style.props['--type-text'], undefined, 'no text colour');
        assert.equal(pane.hasAttribute('data-colored'), false);
    }
    assert.equal(t.readout.hidden, true);
    assert.equal(t.none.hidden, false, 'the readout says there is no colour');
    assert.equal(t.warnLight.hidden && t.warnDark.hidden, true, 'no warnings without a colour');

    t.inputs.none.checked = false;
    t.fire(t.inputs.none, 'change');
    assert.equal(t.inputs.color.disabled, false, 'the picker is back');
    assert.equal(t.panes[0].getAttribute('data-colored'), 'true');
});

test('A1 preview wiring: the stand-out warnings follow the colour distance to each page, and never block', () => {
    const t = page('create', { noneChecked: false });
    const pick = (hex) => { t.inputs.color.value = hex; t.fire(t.inputs.color, 'input'); t.fire(t.inputs.color, 'change'); };

    pick('#FFFFFF');
    assert.equal(t.warnLight.hidden, false, 'white against the light page');
    assert.equal(t.warnDark.hidden, true);

    pick('#1A2332');
    assert.equal(t.warnLight.hidden, true);
    assert.equal(t.warnDark.hidden, false, 'the dark page colour itself');

    pick('#3B82F6');
    assert.equal(t.warnLight.hidden, true);
    assert.equal(t.warnDark.hidden, true, 'a clear blue stands out on both');

    pick('#FFFF00');
    assert.equal(t.warnLight.hidden, true, 'yellow on white is 1.07:1 but plainly visible: distance, not luminance contrast, decides');
    assert.equal(t.panes[0].style.props['--type-fill'], '#FFFF00', 'a warning never stops the preview');
});

test('A1 preview wiring: a time input that carries seconds or milliseconds shows HH:mm only', () => {
    const t = page('create', { noneChecked: false });
    t.inputs.start.value = '09:00:00.000';
    t.inputs.end.value = '17:30:00';
    t.fire(t.inputs.start, 'input');
    assert.equal(t.panes[0].querySelector('[data-pv-time]').textContent, '09:00–17:30');
    assert.equal(t.panes[1].querySelector('[data-pv-time]').textContent, '09:00–17:30', 'both panes');
});

test('A1 preview wiring: a plain HH:mm time input is shown as it is', () => {
    const t = page('create', { noneChecked: false });
    t.inputs.start.value = '09:00';
    t.inputs.end.value = '23:45';
    t.fire(t.inputs.end, 'input');
    assert.equal(t.panes[0].querySelector('[data-pv-time]').textContent, '09:00–23:45');
});
