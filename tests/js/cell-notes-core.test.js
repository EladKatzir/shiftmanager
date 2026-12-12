'use strict';
// UI-04 slice 1: the DOM-free decisions of the Cell Notes panel (wwwroot/js/calendar-cell-notes.js): the deep link
// `?notes={kind}:{yyyy-MM-dd}:{target}`, the surface choice, the realtime match, the per-note actions (from the server's
// flags only), the grouping by level, the history rows, the unsaved-edit protection, the Escape order and the focus return.
const test = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const core = require(path.join(JS_DIR, 'calendar-cell-notes.js'));

// ---- the deep link ----------------------------------------------------------------------------------------------------

test('parseNotesLink accepts every anchor kind in its canonical spelling', () => {
    assert.deepEqual(core.parseNotesLink('person:2026-01-05:7'), { kind: 'person', date: '2026-01-05', target: 7 });
    assert.deepEqual(core.parseNotesLink('slot:2026-12-31:12'), { kind: 'slot', date: '2026-12-31', target: 12 });
    assert.deepEqual(core.parseNotesLink('header:2026-01-05:0'), { kind: 'header', date: '2026-01-05', target: 0 });
    assert.deepEqual(core.parseNotesLink('duty:2026-01-05:0'), { kind: 'duty', date: '2026-01-05', target: 0 }, 'the built-in Hakam duty is TypeValue 0');
    assert.deepEqual(core.parseNotesLink('duty:2024-02-29:3'), { kind: 'duty', date: '2024-02-29', target: 3 }, 'a real leap day');
});

test('parseNotesLink rejects everything that is not exactly the canonical spelling', () => {
    const bad = [
        '', null, undefined, 42, {}, 'person', 'person:2026-01-05', 'person:2026-01-05:7:1',
        'Person:2026-01-05:7', 'PERSON:2026-01-05:7', 'people:2026-01-05:7', 'constructor:2026-01-05:7', '__proto__:2026-01-05:7',
        'person:2026-1-5:7', 'person:26-01-05:7', 'person:2026-02-30:7', 'person:2026-13-01:7', 'person:2023-02-29:7', 'person:2026-00-10:7', 'person:2026-01-00:7',
        'person:2026-01-05:', 'person:2026-01-05:07', 'person:2026-01-05:-1', 'person:2026-01-05:1.5', 'person:2026-01-05:abc', 'person:2026-01-05:1e3',
        'person:2026-01-05:0', 'slot:2026-01-05:0', 'header:2026-01-05:1', 'header:2026-01-05:7',
        'person:2026-01-05:99999999999', ' person:2026-01-05:7', 'person:2026-01-05:7 ', 'person:2026-01-05:7\n',
        'javascript:alert(1)', '<script>:2026-01-05:7', 'person:2026-01-05:7' + 'x'.repeat(100)
    ];
    for (const value of bad) assert.equal(core.parseNotesLink(value), null, JSON.stringify(value));
});

test('formatNotesLink is the inverse of parseNotesLink and refuses anchors that do not parse', () => {
    for (const text of ['person:2026-01-05:7', 'header:2026-01-05:0', 'slot:2030-06-30:11', 'duty:2026-01-05:0']) {
        assert.equal(core.formatNotesLink(core.parseNotesLink(text)), text);
    }
    assert.equal(core.formatNotesLink({ kind: 'person', date: '2026-01-05', target: 7, scope: 'shifts:1:1' }), 'person:2026-01-05:7', 'extra fields are ignored');
    assert.equal(core.formatNotesLink({ kind: 'person', date: '2026-02-30', target: 7 }), null);
    assert.equal(core.formatNotesLink({ kind: 'nope', date: '2026-01-05', target: 7 }), null);
    assert.equal(core.formatNotesLink({ kind: 'header', date: '2026-01-05', target: 3 }), null);
    assert.equal(core.formatNotesLink(null), null);
    assert.equal(core.formatNotesLink({ kind: 'person', date: '2026-01-05', target: '7' }), 'person:2026-01-05:7', 'a numeric string target (a data attribute) is the same number');
});

test('readNotesParam reads exactly one notes parameter from a query string', () => {
    assert.deepEqual(core.readNotesParam('?notes=person:2026-01-05:7'), { kind: 'person', date: '2026-01-05', target: 7 });
    assert.deepEqual(core.readNotesParam('?start=2026-01-04&notes=slot%3A2026-01-05%3A9&view=week'), { kind: 'slot', date: '2026-01-05', target: 9 });
    assert.equal(core.readNotesParam(''), null);
    assert.equal(core.readNotesParam('?start=2026-01-04'), null);
    assert.equal(core.readNotesParam('?notes='), null);
    assert.equal(core.readNotesParam('?notes=person:2026-01-05'), null, 'malformed is ignored, never partially applied');
    assert.equal(core.readNotesParam('?notes=person:2026-01-05:7&notes=person:2026-01-06:7'), null, 'two values are ambiguous');
    assert.equal(core.readNotesParam(undefined), null);
});

test('withNotesParam / withoutNotesParam keep the path, the other parameters and the hash', () => {
    const a = { kind: 'person', date: '2026-01-05', target: 7 };
    assert.equal(core.withNotesParam('/Calendar/Shifts', a), '/Calendar/Shifts?notes=person:2026-01-05:7');
    assert.equal(core.withNotesParam('/Calendar/Shifts?start=2026-01-04#row-3', a), '/Calendar/Shifts?start=2026-01-04&notes=person:2026-01-05:7#row-3');
    assert.equal(core.withNotesParam('/Calendar/Shifts?notes=slot:2026-01-01:2&start=2026-01-04', a), '/Calendar/Shifts?start=2026-01-04&notes=person:2026-01-05:7', 'replaces, never duplicates');
    assert.equal(core.withNotesParam('/Calendar/Shifts?start=1', { kind: 'bad', date: 'x', target: 1 }), '/Calendar/Shifts?start=1', 'an anchor that does not format adds nothing');
    assert.equal(core.withoutNotesParam('/Calendar/Shifts?start=2026-01-04&notes=person:2026-01-05:7#x'), '/Calendar/Shifts?start=2026-01-04#x');
    assert.equal(core.withoutNotesParam('/Calendar/Shifts?notes=person:2026-01-05:7'), '/Calendar/Shifts');
    assert.equal(core.withoutNotesParam('/Calendar/Shifts?start=1'), '/Calendar/Shifts?start=1');
});

test('notesPageUrl builds the full-screen page address from the anchor, with the scope encoded', () => {
    const anchor = { scope: 'shifts:1:2:tab5', kind: 'slot', date: '2026-01-05', target: 7 };
    assert.equal(core.notesPageUrl(anchor), '/Calendar/Notes?scope=shifts%3A1%3A2%3Atab5&kind=slot&date=2026-01-05&target=7');
    assert.equal(core.notesPageUrl(anchor, { add: true }), '/Calendar/Notes?scope=shifts%3A1%3A2%3Atab5&kind=slot&date=2026-01-05&target=7&add=1');
    assert.equal(core.notesPageUrl({ scope: 'x&y', kind: 'slot', date: '2026-01-05', target: 7 }), '/Calendar/Notes?scope=x%26y&kind=slot&date=2026-01-05&target=7');
    assert.equal(core.notesPageUrl({ scope: 's', kind: 'bogus', date: '2026-01-05', target: 7 }), null);
    assert.equal(core.notesPageUrl(null), null);
});

// ---- the surface ------------------------------------------------------------------------------------------------------

test('surfaceFor: narrow screens use the full-screen page, the rest the pinned aside', () => {
    assert.equal(core.surfaceFor(412), 'page');
    assert.equal(core.surfaceFor(767), 'page');
    assert.equal(core.surfaceFor(768), 'page', 'the grid\'s compact layout is max-width: 768px: the same width gets the full-screen page (one constant, U-minor)');
    assert.equal(core.surfaceFor(769), 'aside');
    assert.equal(core.NARROW_MAX, 768);
    assert.equal(core.surfaceFor(1440), 'aside');
    assert.equal(core.surfaceFor(0), 'aside', 'an unknown width is not narrow');
    assert.equal(core.surfaceFor(undefined), 'aside');
    assert.equal(core.surfaceFor(NaN), 'aside');
});

// ---- realtime ---------------------------------------------------------------------------------------------------------

test('eventMatchesAnchor: the same cell on any level of the same calendar, in either field casing', () => {
    const anchor = { scope: 'shifts:1:2:tab5', kind: 'slot', date: '2026-01-05', target: 7 };
    const evt = { scopeKey: 'shifts:1:2', calendarKey: 'shifts:1:2', tabId: null, anchorKind: 'slot', date: '2026-01-05', targetId: 7, kind: 'note', version: 3, changeType: 'created' };
    assert.equal(core.eventMatchesAnchor(anchor, evt), true, 'a calendar-level event matters to a tab view (the inherited notes)');
    assert.equal(core.eventMatchesAnchor(anchor, Object.assign({}, evt, { tabId: 5, scopeKey: 'shifts:1:2:tab5' })), true);
    assert.equal(core.eventMatchesAnchor(anchor, Object.assign({}, evt, { tabId: 6, scopeKey: 'shifts:1:2:tab6' })), true, 'another tab level is shown read-only too');
    assert.equal(core.eventMatchesAnchor(anchor, Object.assign({}, evt, { kind: 'freeText' })), true);
    assert.equal(core.eventMatchesAnchor({ scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 }, evt), true);
    const pascal = { ScopeKey: 'shifts:1:2', CalendarKey: 'shifts:1:2', TabId: null, AnchorKind: 'slot', Date: '2026-01-05', TargetId: 7, Kind: 'note' };
    assert.equal(core.eventMatchesAnchor(anchor, pascal), true, 'PascalCase from a SignalR JSON protocol');
    assert.equal(core.eventMatchesAnchor(anchor, Object.assign({}, evt, { date: '2026-01-06' })), false);
    assert.equal(core.eventMatchesAnchor(anchor, Object.assign({}, evt, { targetId: 8 })), false);
    assert.equal(core.eventMatchesAnchor(anchor, Object.assign({}, evt, { anchorKind: 'person' })), false);
    assert.equal(core.eventMatchesAnchor(anchor, Object.assign({}, evt, { calendarKey: 'shifts:1:3' })), false);
    assert.equal(core.eventMatchesAnchor(anchor, null), false);
    assert.equal(core.eventMatchesAnchor(null, evt), false);
    assert.equal(core.eventMatchesAnchor(anchor, Object.assign({}, evt, { date: '2026-01-05T00:00:00' })), true, 'a date-time spelling of the same day');
});

test('calendarKeyOfScope strips the tab part', () => {
    assert.equal(core.calendarKeyOfScope('shifts:1:2:tab5'), 'shifts:1:2');
    assert.equal(core.calendarKeyOfScope('shifts:1:tech:tab12'), 'shifts:1:tech');
    assert.equal(core.calendarKeyOfScope('shifts:1:2'), 'shifts:1:2');
    assert.equal(core.calendarKeyOfScope('overview:4'), 'overview:4');
    assert.equal(core.calendarKeyOfScope(7), null);
});

// ---- actions come from the server's flags -----------------------------------------------------------------------------

test('noteActions: exactly what the server flags allow - the client never decides who may edit or delete', () => {
    assert.deepEqual(core.noteActions({ id: 1, mine: true, canEdit: true, canDelete: true, canRestore: false, deleted: false }), ['edit', 'delete', 'history']);
    assert.deepEqual(core.noteActions({ id: 1, mine: true, canEdit: false, canDelete: false, canRestore: false, deleted: false }), ['history'],
        'my own note, but the server says no (a read-only level): no controls');
    assert.deepEqual(core.noteActions({ id: 2, mine: false, canEdit: false, canDelete: true, canRestore: false, deleted: false }), ['delete', 'history'],
        'a moderator sees Delete, never Edit');
    assert.deepEqual(core.noteActions({ id: 3, mine: false, canEdit: false, canDelete: false, canRestore: false, deleted: false }), ['history']);
    assert.deepEqual(core.noteActions({ id: 4, canEdit: true, canDelete: true, canRestore: true, deleted: true }), ['restore', 'history'],
        'a deleted note offers Restore only when the server says so, and never Edit or Delete');
    assert.deepEqual(core.noteActions({ id: 4, canEdit: true, canDelete: true, canRestore: false, deleted: true }), ['history']);
    assert.deepEqual(core.noteActions({ id: 5, canEdit: 'true', canDelete: 1, canRestore: 'yes' }), ['history'], 'only a real true counts');
    assert.deepEqual(core.noteActions({ id: 6, canEdit: true, canDelete: true }, { readOnlyLevel: true }), ['history'], 'notes of another level are read-only');
    assert.deepEqual(core.noteActions(null), []);
});

// ---- grouping ---------------------------------------------------------------------------------------------------------

const note = (id, extra) => Object.assign({ id, authorName: 'A' + id, mine: false, text: 't' + id, version: 1, createdAt: '2026-01-05T08:00:00Z', updatedAt: '2026-01-05T08:00:00Z', deleted: false, canEdit: false, canDelete: false, canRestore: false }, extra || {});

test('groupCell: this level first (live notes, deleted ones apart), the other levels read-only', () => {
    const cell = {
        level: 'tab',
        freeText: { text: 'plan', version: 2, updatedByName: 'Dana', updatedAt: '2026-01-05T08:00:00Z' },
        notes: [note(1), note(2, { deleted: true }), note(3)],
        inherited: [
            { level: 'calendar', tabId: null, tabName: null, removed: false, freeText: { text: 'all text', version: 1 }, notes: [note(10)] },
            { level: 'tab', tabId: 6, tabName: 'Geo', removed: true, freeText: null, notes: [] }
        ],
        permissions: { canAddNote: true, canOpenSource: true }
    };
    const g = core.groupCell(cell);
    assert.equal(g.level, 'tab');
    assert.deepEqual(g.live.map((n) => n.id), [1, 3]);
    assert.deepEqual(g.deleted.map((n) => n.id), [2]);
    assert.equal(g.freeText.text, 'plan');
    assert.equal(g.canAddNote, true);
    assert.equal(g.others.length, 1, 'a level with no text and no notes is not listed');
    assert.deepEqual(g.others[0], { kind: 'calendar', tabId: null, tabName: null, removed: false, freeText: { text: 'all text', version: 1 }, notes: [note(10)] });
});

test('groupCell: from tabs when viewing All; a cleared Free Text and a missing body are empty, never a crash', () => {
    const g = core.groupCell({
        level: 'calendar', freeText: { text: '', version: 3 }, notes: [],
        inherited: [{ level: 'tab', tabId: 5, tabName: 'Tacti', removed: false, freeText: null, notes: [note(20)] }, { level: 'tab', tabId: 6, tabName: 'Geo', removed: true, notes: [note(21)] }],
        permissions: { canAddNote: false }
    });
    assert.equal(g.level, 'calendar');
    assert.equal(g.freeText, null, 'a cleared Free Text shows nothing');
    assert.deepEqual(g.others.map((o) => [o.kind, o.tabName, o.removed]), [['tab', 'Tacti', false], ['tab', 'Geo', true]]);
    assert.equal(g.canAddNote, false);
    const empty = core.groupCell({});
    assert.deepEqual([empty.live, empty.deleted, empty.others, empty.freeText, empty.canAddNote], [[], [], [], null, false]);
    assert.doesNotThrow(() => core.groupCell(null));
});

test('groupCell: readOnlyHint when the viewer can neither add nor act on any note', () => {
    assert.equal(core.groupCell({ notes: [note(1)], permissions: { canAddNote: false } }).readOnlyHint, true);
    assert.equal(core.groupCell({ notes: [note(1, { canDelete: true })], permissions: { canAddNote: false } }).readOnlyHint, false);
    assert.equal(core.groupCell({ notes: [], permissions: { canAddNote: true } }).readOnlyHint, false);
});

// ---- history ----------------------------------------------------------------------------------------------------------

test('historyRows: the change kinds by name, text hidden when the server withheld it', () => {
    const rows = core.historyRows([
        { version: 4, text: null, changeKind: 'moderatorDeleted', editorName: 'Mod', editedAt: '2026-01-05T10:00:00Z' },
        { version: 3, text: 'second', changeKind: 'edited', editorName: 'Ann', editedAt: '2026-01-05T09:00:00Z' },
        { version: 2, text: 'first', changeKind: 'created', editorName: 'Ann', editedAt: '2026-01-05T08:00:00Z' },
        { version: 5, text: 'x', changeKind: 'restored' }, { version: 6, text: 'x', changeKind: 'deleted' }, { version: 7, text: '', changeKind: 'cleared' },
        { version: 8, text: 'x', changeKind: 'somethingNew' }
    ]);
    assert.deepEqual(rows.map((r) => r.kind), ['moderatorDeleted', 'edited', 'created', 'restored', 'deleted', 'cleared', 'unknown']);
    assert.equal(rows[0].textHidden, true);
    assert.equal(rows[1].textHidden, false);
    assert.equal(rows[1].text, 'second');
    assert.equal(rows[0].editorName, 'Mod');
    assert.deepEqual(core.historyRows(null), []);
    assert.deepEqual(core.historyRows([null, 5]), []);
});

// ---- unsaved-edit protection ------------------------------------------------------------------------------------------

test('decideLeave: ask only when something unsaved would be thrown away', () => {
    assert.equal(core.decideLeave({ open: true, sameAnchor: false, dirty: true }), 'confirm', 'switching the anchor with an unsaved note');
    assert.equal(core.decideLeave({ open: true, sameAnchor: false, dirty: false }), 'proceed');
    assert.equal(core.decideLeave({ open: true, sameAnchor: true, dirty: true }), 'proceed', 'the same anchor again keeps the editor as it is');
    assert.equal(core.decideLeave({ open: false, sameAnchor: false, dirty: true }), 'proceed', 'nothing is open');
    assert.equal(core.decideLeave({ open: true, sameAnchor: false, dirty: true, closing: true }), 'confirm');
    assert.equal(core.decideLeave(null), 'proceed');
});

// ---- Escape order -----------------------------------------------------------------------------------------------------

test('escapeTarget: every layer above the aside owns Escape; inside the aside the innermost layer goes first', () => {
    const inPanel = { focusInPanel: true };
    for (const upper of ['modalOpen', 'sheetOpen', 'popoverOpen', 'freeTextEditorOpen']) {
        assert.equal(core.escapeTarget(Object.assign({ focusInPanel: true, historyOpen: true, editorOpen: true }, { [upper]: true })), 'ignore', upper);
    }
    assert.equal(core.escapeTarget({ focusInPanel: false }), 'ignore', 'focus in the grid: the aside stays pinned');
    assert.equal(core.escapeTarget(Object.assign({ conflictOpen: true, editorOpen: true, historyOpen: true }, inPanel)), 'keepEditing');
    assert.equal(core.escapeTarget(Object.assign({ historyOpen: true, editorOpen: true }, inPanel)), 'closeHistory');
    assert.equal(core.escapeTarget(Object.assign({ editorOpen: true }, inPanel)), 'cancelEditor');
    assert.equal(core.escapeTarget(inPanel), 'closePanel');
    assert.equal(core.escapeTarget(null), 'ignore');
});

// ---- focus return -----------------------------------------------------------------------------------------------------

test('chooseFocusReturn: opener, then the same control, the cell, the grid - and never against the user\'s own press', () => {
    const all = { activeLost: true, opener: true, control: true, cell: true, grid: true };
    assert.equal(core.chooseFocusReturn(all), 'opener');
    assert.equal(core.chooseFocusReturn(Object.assign({}, all, { opener: false })), 'control');
    assert.equal(core.chooseFocusReturn(Object.assign({}, all, { opener: false, control: false })), 'cell');
    assert.equal(core.chooseFocusReturn(Object.assign({}, all, { opener: false, control: false, cell: false })), 'grid');
    assert.equal(core.chooseFocusReturn({ activeLost: true }), 'none');
    assert.equal(core.chooseFocusReturn(Object.assign({}, all, { activeLost: false })), 'kept', 'focus the user moved elsewhere stays there');
    assert.equal(core.chooseFocusReturn(null), 'none');
});

// ---- fix round 1, U-3: a timestamp without a zone is UTC (the server stores UTC) ----------------------------------------------------

test('utcIso: a timestamp without a zone designator is read as UTC; one with a zone is left alone; anything else is not a time', () => {
    assert.equal(core.utcIso('2026-01-05T08:10:00'), '2026-01-05T08:10:00Z');
    assert.equal(core.utcIso('2026-01-05T08:10:00.1234567'), '2026-01-05T08:10:00.1234567Z');
    assert.equal(core.utcIso('2026-01-05T08:10'), '2026-01-05T08:10Z');
    assert.equal(core.utcIso('2026-01-05T08:10:00Z'), '2026-01-05T08:10:00Z');
    assert.equal(core.utcIso('2026-01-05T08:10:00+02:00'), '2026-01-05T08:10:00+02:00');
    assert.equal(core.utcIso('2026-01-05T08:10:00-0500'), '2026-01-05T08:10:00-0500');
    assert.equal(core.utcIso(''), '');
    assert.equal(core.utcIso(null), '');
    assert.equal(core.utcIso(42), '');
    assert.equal(core.utcIso('yesterday'), 'yesterday', 'not ours to guess: shown as it came');
});

test('parseTimestamp: the same instant with or without the Z - never the viewer\'s local reading of a zone-less string', () => {
    const z = core.parseTimestamp('2026-01-05T08:10:00Z');
    assert.equal(z.getTime(), Date.UTC(2026, 0, 5, 8, 10, 0));
    assert.equal(core.parseTimestamp('2026-01-05T08:10:00').getTime(), z.getTime());
    assert.equal(core.parseTimestamp('2026-01-05T10:10:00+02:00').getTime(), z.getTime());
    assert.equal(core.parseTimestamp('nonsense'), null);
    assert.equal(core.parseTimestamp(undefined), null);
});
