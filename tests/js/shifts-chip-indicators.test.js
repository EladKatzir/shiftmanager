'use strict';
/**
 * SH-02 (behind FF_CALENDAR_ANNOTATIONS): the cross-view contextual indicators of the Shifts page, client side.
 *   1. What a chip's indicator opens: a By Person chip opens the SLOT (shift type, date) of the viewed level, a By Shift chip
 *      the PERSON's day. Two chips of one slot lead to the SAME anchor (AC 5). Pure core `linkedAnchorOf`.
 *   2. A live change of an anchor that no cell of this page shows (a shift slot seen from By Person has no cell there) still
 *      lights / clears the chip indicators of the CellFragment answer, also when the fragment draws nothing.
 *   3. A peer's assignment event refreshes the Shifts grid IN PLACE through CalendarEditGuard: while an editor holds text
 *      nothing is fetched, swapped or reloaded; afterwards the refresh runs once. (The page's own inline code, cut out of
 *      Pages/Calendar/Shifts.cshtml, over the real calendar-inline-edit.js and the real edit guard.)
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { jsPath, loadCore, makeTimers, settle, readJs } = require('./helpers');

const editor = () => require(jsPath('calendar-freetext-editor.js'));
const SCOPE = 'shifts:1:1';

// ---- 1. what an indicator opens ------------------------------------------------------------------------------------------

test('a By Person chip opens the slot of its shift type on the cell date, at the viewed level', () => {
    const { linkedAnchorOf } = editor();
    assert.deepEqual(linkedAnchorOf('user-20', { shiftTypeId: '100', userId: '20' }, '2026-12-13', SCOPE),
        { scope: SCOPE, kind: 'slot', date: '2026-12-13', target: 100 });
});

test('a By Shift chip opens the day of the person on the chip, on the cell date', () => {
    const { linkedAnchorOf } = editor();
    assert.deepEqual(linkedAnchorOf('shift-100', { shiftTypeId: '100', userId: '20' }, '2026-12-13', SCOPE),
        { scope: SCOPE, kind: 'person', date: '2026-12-13', target: 20 });
});

test('AC 5: the chips of Dana and Avi on one slot lead to the SAME slot record (same anchor key)', () => {
    const { linkedAnchorOf, anchorKey } = editor();
    const dana = linkedAnchorOf('user-20', { shiftTypeId: '100', userId: '20' }, '2026-12-13', SCOPE);
    const avi = linkedAnchorOf('user-21', { shiftTypeId: '100', userId: '21' }, '2026-12-13', SCOPE);
    assert.equal(anchorKey(dana), anchorKey(avi));
    assert.notEqual(anchorKey(dana), anchorKey(linkedAnchorOf('user-20', { shiftTypeId: '101', userId: '20' }, '2026-12-13', SCOPE)));
});

test('a chip with nothing to link to opens nothing: no id, a zero or negative id, a non-number, a foreign row, no date or scope', () => {
    const { linkedAnchorOf } = editor();
    assert.equal(linkedAnchorOf('user-20', { shiftTypeId: '', userId: '20' }, '2026-12-13', SCOPE), null, 'a note / chore chip has no shift type');
    assert.equal(linkedAnchorOf('user-20', { shiftTypeId: '0', userId: '20' }, '2026-12-13', SCOPE), null);
    assert.equal(linkedAnchorOf('user-20', { shiftTypeId: '-3', userId: '20' }, '2026-12-13', SCOPE), null);
    assert.equal(linkedAnchorOf('user-20', { shiftTypeId: '10x', userId: '20' }, '2026-12-13', SCOPE), null);
    assert.equal(linkedAnchorOf('shift-100', { shiftTypeId: '100', userId: '' }, '2026-12-13', SCOPE), null, 'a chip without a person');
    assert.equal(linkedAnchorOf('dutytype-3', { shiftTypeId: '100', userId: '20' }, '2026-12-13', SCOPE), null);
    assert.equal(linkedAnchorOf(null, { shiftTypeId: '100', userId: '20' }, '2026-12-13', SCOPE), null);
    assert.equal(linkedAnchorOf('user-20', { shiftTypeId: '100', userId: '20' }, '', SCOPE), null);
    assert.equal(linkedAnchorOf('user-20', { shiftTypeId: '100', userId: '20' }, '2026-12-13', ''), null);
});

// ---- 2. the patcher lights chips for an anchor the page has no cell for ----------------------------------------------------

function patcherPage(fragment) {
    const core = loadCore();
    const applied = [];
    const fetched = [];
    const timers = makeTimers();
    const runtime = core.createPatcher({
        getView: () => ({ scopeKey: SCOPE, calendarKey: 'shifts:1:1', tabId: null, startDate: '2026-12-13', endDate: '2026-12-19', compact: false }),
        fetchFragment: async (anchor) => { fetched.push(anchor); return fragment(anchor); },
        readCell: async () => ({ ok: false }),
        dom: { cells: () => [], applyTo() { throw new Error('there is no cell to patch'); }, applyIndicators: (anchor, list) => applied.push({ anchor, list }) },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout
    });
    return { runtime, applied, fetched };
}

const slotEvent = (kind, changeType) => ({
    scopeKey: SCOPE, calendarKey: 'shifts:1:1', tabId: null, anchorKind: 'slot', date: '2026-12-13', targetId: 100,
    kind: kind || 'freeText', version: 2, changeType: changeType || 'saved'
});

test('By Person: a peer saves a slot text - the fragment is fetched for the slot and its chips light, with no cell to patch', async () => {
    const w = patcherPage(() => ({ version: 2, html: '<div>text</div>', indicators: [{ rowId: 'shift-100', shiftTypeId: 100, hasAnnotations: true }] }));
    w.runtime.onAnnotationChanged(slotEvent());
    await settle();
    assert.equal(w.fetched.length, 1);
    assert.deepEqual(w.fetched[0], { scope: SCOPE, kind: 'slot', date: '2026-12-13', target: 100 });
    assert.equal(w.applied.length, 1, 'the indicators were applied although no cell shows the slot');
    assert.deepEqual(w.applied[0].list, [{ rowId: 'shift-100', shiftTypeId: 100, hasAnnotations: true }]);
});

test('By Person: the peer clears the slot - an EMPTY fragment still switches the chips off (nothing drawn is not nothing said)', async () => {
    const w = patcherPage(() => ({ version: 3, html: '', indicators: [{ rowId: 'shift-100', shiftTypeId: 100, hasAnnotations: false }] }));
    w.runtime.onAnnotationChanged(slotEvent('freeText', 'cleared'));
    await settle();
    assert.equal(w.applied.length, 1);
    assert.equal(w.applied[0].list[0].hasAnnotations, false);
});

test('By Person: a slot NOTE event lights the chips the same way', async () => {
    const w = patcherPage(() => ({ version: 1, html: '<div>n</div>', indicators: [{ rowId: 'shift-100', shiftTypeId: 100, hasAnnotations: true }] }));
    w.runtime.onAnnotationChanged(slotEvent('note', 'created'));
    await settle();
    assert.equal(w.applied.length, 1);
    assert.equal(w.applied[0].list[0].hasAnnotations, true);
});

test('By Shift: a peer writes a person day - the fragment drives the chips of that person', async () => {
    const w = patcherPage(() => ({ version: 1, html: '<div>t</div>', indicators: [{ rowId: 'user-20', hasAnnotations: true }] }));
    w.runtime.onAnnotationChanged({ scopeKey: SCOPE, calendarKey: 'shifts:1:1', tabId: null, anchorKind: 'person', date: '2026-12-13', targetId: 20, kind: 'freeText', version: 1, changeType: 'saved' });
    await settle();
    assert.deepEqual(w.fetched[0], { scope: SCOPE, kind: 'person', date: '2026-12-13', target: 20 });
    assert.equal(w.applied[0].list[0].rowId, 'user-20');
});

// ---- 3. a peer's assignment refreshes the Shifts grid in place, through the guard ---------------------------------------

const SHIFTS_PAGE = fs.readFileSync(path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'Shifts.cshtml'), 'utf8').replace(/\r\n/g, '\n');

function handlersSource() {
    const start = SHIFTS_PAGE.indexOf('function handleAssignmentChanged');
    const end = SHIFTS_PAGE.indexOf('// Update calendar with new filter selections');
    assert.ok(start > 0 && end > start, 'the realtime handlers of Shifts.cshtml were not found');
    const source = SHIFTS_PAGE.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the realtime handlers hold no Razor expression');
    return source;
}

function shiftsPage() {
    const log = { fetches: [], reloads: 0, swaps: 0 };
    const timers = makeTimers();
    const grid = () => ({ scrollLeft: 0, scrollTop: 0, querySelector() { return null; }, replaceWith() { log.swaps++; } });
    const document = {
        addEventListener() {}, querySelectorAll() { return []; }, documentElement: { lang: 'en', getAttribute() { return null; } },
        activeElement: null, body: {}, querySelector: (s) => (s === '.excel-calendar' ? grid() : null), dispatchEvent() {}
    };
    const window = { addEventListener() {}, location: { href: 'http://x/Calendar/Shifts?MoleculeId=1' }, scrollY: 0, scrollTo() {}, console: { warn() {} } };
    const context = vm.createContext({
        window, document, console: { warn() {}, log() {}, error() {} }, location: { reload() { log.reloads++; } },
        fetch(url) { log.fetches.push(String(url)); return Promise.resolve({ ok: true, text: async () => '<html></html>' }); },
        DOMParser: function () { this.parseFromString = () => ({ querySelector: (s) => (s === '.excel-calendar' ? grid() : null) }); },
        CustomEvent: function (type, init) { this.type = type; this.detail = init && init.detail; },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, URLSearchParams, navigator: {}
    });
    vm.runInContext(readJs('calendar-inline-edit.js'), context, { filename: 'calendar-inline-edit.js' });
    const guard = loadCore().createEditGuard({
        refresh() { context.triggerCalendarRefresh(); }, reload() { log.reloads++; },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, pollMs: 500, replayDelayMs: 300
    });
    window.CalendarEditGuard = guard;
    vm.runInContext(handlersSource(), context, { filename: 'Shifts.cshtml(handlers)' });
    return { context, guard, log, timers };
}

const typing = (s) => ({ isDirty: () => !!s.dirty, isComposing: () => !!s.composing });

test('the page routes its realtime refresh through triggerCalendarRefresh and never reloads', () => {
    assert.match(SHIFTS_PAGE, /onRefresh: triggerCalendarRefresh,/);
    const handlers = handlersSource();
    assert.doesNotMatch(handlers, /location\.reload|window\.location/);
    assert.match(handlers, /function handleAssignmentChanged\(evt\) \{\s*triggerCalendarRefresh\(\);/);
    assert.match(handlers, /function handleCapacityChanged\(evt\) \{\s*triggerCalendarRefresh\(\);/);
});

test('a peer\'s assignment while an editor holds text: nothing fetched, swapped or reloaded; after it closes ONE in-place refresh', async () => {
    const p = shiftsPage();
    const entry = p.guard.register(typing({ dirty: true }));
    for (let i = 0; i < 3; i++) p.context.handleAssignmentChanged({});
    p.context.handleCapacityChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 0, 'the typed text is untouched');
    assert.equal(p.log.swaps, 0);
    assert.equal(p.log.reloads, 0);
    assert.equal(p.guard.hasDeferred(), true);
    p.guard.unregister(entry);
    p.timers.advance(300);
    await settle();
    assert.equal(p.log.fetches.length, 1, 'four events replay as one refresh');
    assert.equal(p.log.swaps, 1, 'the new chip (and its indicator) arrives by an in-place swap');
    assert.equal(p.log.reloads, 0);
});

test('with nothing open a peer\'s assignment swaps the grid at once, in place', async () => {
    const p = shiftsPage();
    p.context.handleAssignmentChanged({});
    await settle();
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
});
