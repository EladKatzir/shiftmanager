'use strict';
// LEG-03: the pure logic of the legacy person-note details (calendar-assignment-details.js). Run with
//   node --test tests/js/legacy-note-details.test.js
// The script is an IIFE that exports its DOM-free core to Node (the R119 pattern) and stops before any DOM wiring when
// there is no window, so it loads here with no jsdom and nothing to download.
const test = require('node:test');
const assert = require('node:assert/strict');
const core = require('../../wwwroot/js/calendar-assignment-details.js');

test('the module exposes its pure core to Node and does not touch a DOM', () => {
    for (const name of ['legacyNoteQuery', 'parseCreatedAt', 'offersDelete', 'noteView', 'LEGACY_ENDPOINT']) {
        assert.ok(name in core, name + ' is exported');
    }
    assert.equal(core.LEGACY_ENDPOINT, '/Api/Calendar/Annotations/LegacyNote');
});

test('legacyNoteQuery builds ?type=B&id=&scope= for a flagged note', () => {
    const q = core.legacyNoteQuery('501', 'shifts:1:1:tab2');
    const p = new URLSearchParams(q);
    assert.equal(p.get('type'), 'B');
    assert.equal(p.get('id'), '501');
    assert.equal(p.get('scope'), 'shifts:1:1:tab2');
    assert.equal([...p.keys()].length, 3, 'nothing else is sent');
});

test('legacyNoteQuery encodes the scope and accepts every scope kind the server names', () => {
    for (const scope of ['shifts:1:1', 'shifts:1:tech', 'shifts:3:2:tab9', 'chores:4', 'onduty:2', 'overview:12']) {
        const q = core.legacyNoteQuery('7', scope);
        assert.ok(q, scope);
        assert.equal(new URLSearchParams(q).get('scope'), scope);
        assert.ok(!q.includes(':'), 'the colons are percent-encoded');
    }
});

test('legacyNoteQuery refuses what the server would call malformed: nothing is ever sent for it', () => {
    for (const id of [null, undefined, '', '0', '-3', '1.5', '12a', ' 12', '1234567890', 'NaN', '0x10']) {
        assert.equal(core.legacyNoteQuery(id, 'overview:1'), null, 'id ' + JSON.stringify(id));
    }
    for (const scope of [null, undefined, '', ' ', 'overview', 'overview:', ':1', 'a b:1', 'overview:1&type=C', '<x>:1',
        'overview:1"onclick', 'x'.repeat(300)]) {
        assert.equal(core.legacyNoteQuery('7', scope), null, 'scope ' + JSON.stringify(scope));
    }
});

test('parseCreatedAt reads a timestamp with no offset as UTC (the server sends the stored UTC value as it is)', () => {
    const d = core.parseCreatedAt('2026-12-12T09:30:00');
    assert.equal(d.toISOString(), '2026-12-12T09:30:00.000Z');
    assert.equal(core.parseCreatedAt('2026-12-12T09:30:00.1234567').toISOString(), '2026-12-12T09:30:00.123Z');
});

test('parseCreatedAt keeps an explicit offset', () => {
    assert.equal(core.parseCreatedAt('2026-12-12T09:30:00Z').toISOString(), '2026-12-12T09:30:00.000Z');
    assert.equal(core.parseCreatedAt('2026-12-12T11:30:00+02:00').toISOString(), '2026-12-12T09:30:00.000Z');
});

test('parseCreatedAt answers null for anything that is not a timestamp', () => {
    for (const bad of [null, undefined, '', 'yesterday', '2026-13-45T00:00:00', 12345, {}, '0001-01-01T00:00:00']) {
        assert.equal(core.parseCreatedAt(bad), null, JSON.stringify(bad));
    }
});

test('offersDelete is true only for an explicit canDelete: true on a note with an id', () => {
    assert.equal(core.offersDelete({ id: 5, actions: { canDelete: true } }), true);
    for (const data of [null, undefined, {}, { id: 5 }, { id: 5, actions: {} }, { id: 5, actions: { canDelete: false } },
        { id: 5, actions: { canDelete: 'true' } }, { id: 5, actions: { canDelete: 1 } }, { id: 0, actions: { canDelete: true } },
        { id: '5', actions: { canDelete: true } }, { actions: { canDelete: true } }]) {
        assert.equal(core.offersDelete(data), false, JSON.stringify(data));
    }
});

const S = { writtenBy: 'Written by', addedOn: 'Added', person: 'Person', date: 'Date', note: 'Note', noNote: 'No note' };

test('noteView names the subject, the text, the author and the dates', () => {
    const v = core.noteView({
        type: 'B', id: 5, scope: 'overview:1', date: '2026-12-13', text: 'Left early\nback at 10', authorName: 'User 21',
        authorDeleted: false, createdAt: '2026-12-12T09:30:00', subject: { id: 20, name: 'User 20' },
        actions: { canDelete: true, canEdit: false }
    }, S);
    assert.equal(v.subject, 'User 20');
    assert.equal(v.text, 'Left early\nback at 10', 'line breaks are the text\'s own (CSS keeps them)');
    assert.equal(v.hasText, true);
    assert.equal(v.author, 'User 21');
    assert.equal(v.authorDeleted, false);
    assert.equal(v.date, '2026-12-13');
    assert.equal(v.created.toISOString(), '2026-12-12T09:30:00.000Z');
    assert.equal(v.canDelete, true);
    assert.equal(v.id, 5);
});

test('noteView never hands markup through: every field is plain data', () => {
    const v = core.noteView({
        id: 9, date: '2026-12-13', text: '<img src=x onerror=alert(1)>', authorName: '<b>x</b>', createdAt: 'x',
        subject: { id: 1, name: '<i>y</i>' }, actions: { canDelete: false }
    }, S);
    assert.equal(v.text, '<img src=x onerror=alert(1)>', 'kept as text: the DOM code uses textContent');
    assert.equal(typeof v.text, 'string');
    assert.equal(v.created, null);
    assert.equal(v.canDelete, false);
});

test('noteView is total: a thin or odd response yields an empty but safe view', () => {
    for (const data of [null, undefined, {}, { id: 'x' }, { text: 5, subject: 'no' }]) {
        const v = core.noteView(data, S);
        assert.equal(v.canDelete, false);
        assert.equal(typeof v.subject, 'string');
        assert.equal(typeof v.text, 'string');
        assert.equal(v.hasText, false);
    }
});

test('noteView marks a note whose text is only blanks as having no text', () => {
    assert.equal(core.noteView({ id: 1, text: '  \n ' }, S).hasText, false);
});
