'use strict';
// SH-01 (PDR-10): the level the Free Text editor names in its header. A row that another Shifts calendar also draws (a shift
// type without a job type, an area-wide type: the server marks its <tr> with data-annot-shared) keeps separate text per
// calendar and per tab, and the editor says so: "this calendar" / "this tab". Other rows keep the UI-03b labels.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { jsPath } = require('./helpers');

const editor = () => require(jsPath('calendar-freetext-editor.js'));
const STRINGS = {
    tab: 'This tab: {0}', calendar: 'Whole calendar',
    sharedTab: 'Shared shift: this text is only on this tab ({0})', sharedCalendar: 'Shared shift: this text is only on this calendar'
};

test('level label: a calendar without tabs names no level for an ordinary row (as before)', () => {
    const { levelLabelOf } = editor();
    assert.equal(levelLabelOf({ hasTabs: false, tabName: null, shared: false }, STRINGS), '');
});

test('level label: with tabs an ordinary row keeps "This tab: Geo" / "Whole calendar" (as before)', () => {
    const { levelLabelOf } = editor();
    assert.equal(levelLabelOf({ hasTabs: true, tabName: 'Geo', shared: false }, STRINGS), 'This tab: Geo');
    assert.equal(levelLabelOf({ hasTabs: true, tabName: null, shared: false }, STRINGS), 'Whole calendar');
});

test('level label: a shared row says "this calendar" — also on a calendar that has no tabs', () => {
    const { levelLabelOf } = editor();
    assert.equal(levelLabelOf({ hasTabs: false, tabName: null, shared: true }, STRINGS), STRINGS.sharedCalendar);
    assert.equal(levelLabelOf({ hasTabs: true, tabName: null, shared: true }, STRINGS), STRINGS.sharedCalendar);
});

test('level label: a shared row on a tab says "this tab" with the tab\'s name', () => {
    const { levelLabelOf } = editor();
    assert.equal(levelLabelOf({ hasTabs: true, tabName: 'Geo', shared: true }, STRINGS), 'Shared shift: this text is only on this tab (Geo)');
});

test('level label: a tab name is text, never a template (a "$&" or "{0}" in it is shown as typed)', () => {
    const { levelLabelOf } = editor();
    assert.equal(levelLabelOf({ hasTabs: true, tabName: '$& {0}', shared: true }, STRINGS), 'Shared shift: this text is only on this tab ($& {0})');
    assert.equal(levelLabelOf({ hasTabs: true, tabName: '', shared: false }, STRINGS), 'This tab: ');
});

test('level label: the browser part reads the mark from the row of the cell the editor is on, and its strings from the localizer', () => {
    const source = fs.readFileSync(jsPath('calendar-freetext-editor.js'), 'utf8');
    const wiring = source.slice(source.indexOf('function levelLabel('));
    const body = wiring.slice(0, wiring.indexOf('\n    }') + 6);
    assert.match(body, /levelLabelOf\(/, 'the browser label is the pure rule');
    assert.match(body, /hasAttribute\('data-annot-shared'\)/, 'the mark is the server\'s row attribute');
    assert.match(body, /closestOf\(cell, 'tr\[data-row-id\]'\)/, 'of the row of the cell the editor sits on');
    for (const key of ['FreeText_Level_Tab', 'FreeText_Level_Calendar', 'FreeText_Level_SharedTab', 'FreeText_Level_SharedCalendar']) {
        assert.ok(body.includes("t('" + key + "'"), key + ' comes from the localizer');
    }
    assert.match(source, /levelEl\.textContent = levelLabel\(fixed \? null : cell\);/, 'the editor passes its cell (none for an anchor opened from a chip)');
});
