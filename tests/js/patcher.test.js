'use strict';
// UI-03a: the live patcher (05 §10): level filter, own-echo / in-flight hold through the queue, the open-anchor rule,
// GET CellFragment -> every matching cell, version ordering against data-annot-v, bulk events, after-refresh repair.
const test = require('node:test');
const assert = require('node:assert/strict');
const { loadCore, deferred, settle } = require('./helpers');

const TAB = { scopeKey: 'shifts:1:2:t5', calendarKey: 'shifts:1:2', tabId: 5, startDate: '2026-01-04', endDate: '2026-01-10', compact: false };
const ALL = { scopeKey: 'shifts:1:2', calendarKey: 'shifts:1:2', tabId: null, startDate: '2026-01-04', endDate: '2026-01-10', compact: false };

function evt(over) {
    return Object.assign({
        scopeKey: 'shifts:1:2:t5', calendarKey: 'shifts:1:2', tabId: 5, anchorKind: 'slot', date: '2026-01-05',
        targetId: 7, kind: 'freeText', version: 1, changeType: 'saved'
    }, over || {});
}

// ---- pure rules ---------------------------------------------------------------------------------------------------

test('level filter on a tab: calendar-level events and that tab\'s events only', () => {
    const core = loadCore();
    assert.deepEqual(core.levelFilter(evt(), TAB), { relevant: true, ownLevel: true });
    assert.deepEqual(core.levelFilter(evt({ scopeKey: 'shifts:1:2', tabId: null }), TAB), { relevant: true, ownLevel: false });
    assert.equal(core.levelFilter(evt({ scopeKey: 'shifts:1:2:t6', tabId: 6 }), TAB).relevant, false, 'another tab');
});

test('level filter on All: calendar-level events and every tab\'s events (inherited lines)', () => {
    const core = loadCore();
    assert.deepEqual(core.levelFilter(evt({ scopeKey: 'shifts:1:2', tabId: null }), ALL), { relevant: true, ownLevel: true });
    assert.deepEqual(core.levelFilter(evt(), ALL), { relevant: true, ownLevel: false });
    assert.deepEqual(core.levelFilter(evt({ scopeKey: 'shifts:1:2:t6', tabId: 6 }), ALL), { relevant: true, ownLevel: false });
});

test('level filter drops another calendar of the same hub group and a page without a view', () => {
    const core = loadCore();
    assert.equal(core.levelFilter(evt({ calendarKey: 'shifts:1:9', scopeKey: 'shifts:1:9', tabId: null }), ALL).relevant, false);
    assert.equal(core.levelFilter(evt(), null).relevant, false);
    assert.equal(core.levelFilter(evt(), { scopeKey: '', calendarKey: '', tabId: null }).relevant, false);
    assert.equal(core.levelFilter(null, ALL).relevant, false);
});

test('level filter reads a tab id sent as a string or as undefined', () => {
    const core = loadCore();
    assert.equal(core.levelFilter(evt({ tabId: '5' }), TAB).relevant, true);
    assert.equal(core.levelFilter(evt({ tabId: undefined, scopeKey: 'shifts:1:2' }), TAB).relevant, true);
    assert.equal(core.levelFilter(evt({ tabId: '6', scopeKey: 'shifts:1:2:t6' }), TAB).relevant, false);
});

test('normalizeEvent reads camelCase and PascalCase payloads', () => {
    const core = loadCore();
    const pascal = { ScopeKey: 's', CalendarKey: 'c', TabId: 3, AnchorKind: 'person', Date: '2026-01-05', TargetId: 9, Kind: 'note', Version: 4, ChangeType: 'created' };
    assert.deepEqual(core.normalizeEvent(pascal), {
        scopeKey: 's', calendarKey: 'c', tabId: 3, anchorKind: 'person', date: '2026-01-05', targetId: 9, kind: 'note', version: 4, changeType: 'created'
    });
    assert.equal(core.normalizeEvent(evt({ date: '2026-01-05T00:00:00' })).date, '2026-01-05');
    assert.equal(core.normalizeEvent(null), null);
});

test('version ordering: a fragment applies only when it is not older than data-annot-v', () => {
    const core = loadCore();
    assert.equal(core.shouldApplyFragment(4, 5), false);
    assert.equal(core.shouldApplyFragment(5, 5), true, 'same Free Text version: notes or an inherited line may have changed');
    assert.equal(core.shouldApplyFragment(6, 5), true);
    assert.equal(core.shouldApplyFragment(0, null), true, 'a cell without a container has no version');
    assert.equal(core.shouldApplyFragment(undefined, 3), false);
});

test('anchorKey is stable and distinct per scope, kind, date and target', () => {
    const core = loadCore();
    const a = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 };
    assert.equal(core.anchorKey(a), core.anchorKey({ scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: '7' }));
    const keys = new Set([a, { ...a, scope: 'shifts:1:2:t5' }, { ...a, kind: 'person' }, { ...a, date: '2026-01-06' }, { ...a, target: 8 }].map(core.anchorKey));
    assert.equal(keys.size, 5);
});

test('buildChanged: a different build or switch state in a refreshed page', () => {
    const core = loadCore();
    const here = { build: 'abc', annotations: 'on' };
    assert.equal(core.buildChanged(here, { build: 'abc', annotations: 'on' }), false);
    assert.equal(core.buildChanged(here, { build: 'def', annotations: 'on' }), true, 'a deploy');
    assert.equal(core.buildChanged(here, { build: 'abc', annotations: 'off' }), true, 'a switch flip');
    assert.equal(core.buildChanged(here, { build: null, annotations: null }), true, 'switch off: the page carries no meta at all');
    assert.equal(core.buildChanged({ build: null, annotations: null }, { build: 'x', annotations: 'on' }), false, 'this page never knew its build: no prompt');
});

test('indicatorSelector targets the chips of the linked anchor on that date', () => {
    const core = loadCore();
    assert.equal(core.indicatorSelector({ rowId: 'shift-7', shiftTypeId: 7, hasAnnotations: true }, '2026-01-05'),
        'tr[data-row-id^="user-"] td[data-date="2026-01-05"] [data-shift-type-id="7"] .cal-ctx-ind');
    assert.equal(core.indicatorSelector({ rowId: 'user-31', hasAnnotations: false }, '2026-01-05'),
        'tr[data-row-id^="shift-"] td[data-date="2026-01-05"] [data-user-id="31"] .cal-ctx-ind');
    assert.equal(core.indicatorSelector({ rowId: 'dutytype-3', hasAnnotations: true }, '2026-01-05'), null);
    assert.equal(core.indicatorSelector({ rowId: 'user-31"]', hasAnnotations: true }, '2026-01-05'), null, 'ids are digits only');
    assert.equal(core.indicatorSelector({ rowId: 'user-31', hasAnnotations: true }, '2026-01-05" x'), null, 'dates are yyyy-MM-dd only');
});

// ---- orchestration ------------------------------------------------------------------------------------------------

/** Fake grid: per anchor key a list of cells ({ version, html }); records what was applied. */
function world(view, options) {
    const core = loadCore();
    const opts = options || {};
    const cells = new Map();
    const fetches = [];
    const gates = [];
    const indicators = [];
    let gridRefreshes = 0;
    const dom = {
        cells(anchor) { return cells.get(core.anchorKey(anchor)) || []; },
        applyTo(cell, fragment) { cell.version = fragment.version; cell.html = fragment.html; cell.applied = (cell.applied || 0) + 1; },
        applyIndicators(anchor, list) { indicators.push({ anchor, list }); }
    };
    let serverFragment = (anchor) => ({ version: 1, html: '<div>v1</div>', indicators: [] });
    function fetchFragment(anchor, v) {
        fetches.push({ anchor, view: v });
        if (!opts.manual) return Promise.resolve(serverFragment(anchor));
        const gate = deferred();
        gates.push(gate);
        return gate.promise;
    }
    const runtime = core.createRuntime({
        post: opts.post || (async () => ({ status: 200, body: { version: 1, savedAt: 't' } })),
        fetchFragment, dom,
        fetchCell: opts.fetchCell || (async () => ({ status: 200, body: { freeText: { text: 'their text', version: 2 }, permissions: { canWriteFreeText: true } } })),
        getView: () => view,
        refreshGrid() { gridRefreshes++; },
        refresh() {}, reload() {}, navigateTo() {}
    });
    return {
        core, runtime, cells, fetches, gates, indicators,
        gridRefreshes: () => gridRefreshes,
        setFragment(fn) { serverFragment = fn; },
        addCells(anchor, list) { cells.set(core.anchorKey(anchor), list); return list; }
    };
}

const SLOT_ON_TAB = { scope: TAB.scopeKey, kind: 'slot', date: '2026-01-05', target: 7 };

test('an event fetches the fragment once and patches every cell showing the anchor (mirrored rows) and the chip indicators', async () => {
    const w = world(TAB);
    const cells = w.addCells(SLOT_ON_TAB, [{ version: 0 }, { version: null }]);
    w.setFragment(() => ({ version: 1, html: '<div>new</div>', indicators: [{ rowId: 'shift-7', shiftTypeId: 7, hasAnnotations: true }] }));
    w.runtime.patcher.onAnnotationChanged(evt());
    await settle();
    assert.equal(w.fetches.length, 1);
    assert.deepEqual(w.fetches[0].anchor, SLOT_ON_TAB);
    assert.deepEqual(cells.map((c) => c.html), ['<div>new</div>', '<div>new</div>']);
    assert.equal(w.indicators.length, 1);
    assert.equal(w.indicators[0].list[0].hasAnnotations, true);
});

test('an event of an inherited level fetches the fragment of the VIEWED scope', async () => {
    const w = world(TAB);
    w.addCells(SLOT_ON_TAB, [{ version: 3 }]);
    w.setFragment(() => ({ version: 3, html: '<div>inherited line changed</div>', indicators: [] }));
    w.runtime.patcher.onAnnotationChanged(evt({ scopeKey: 'shifts:1:2', tabId: null, version: 9 }));
    await settle();
    assert.equal(w.fetches.length, 1);
    assert.equal(w.fetches[0].anchor.scope, TAB.scopeKey);
    assert.equal(w.cells.get(w.core.anchorKey(SLOT_ON_TAB))[0].html, '<div>inherited line changed</div>');
});

test('an event of another tab or calendar is ignored: no fetch', async () => {
    const w = world(TAB);
    w.runtime.patcher.onAnnotationChanged(evt({ scopeKey: 'shifts:1:2:t6', tabId: 6 }));
    w.runtime.patcher.onAnnotationChanged(evt({ calendarKey: 'shifts:1:9', scopeKey: 'shifts:1:9', tabId: null }));
    await settle();
    assert.equal(w.fetches.length, 0);
});

test('an event for a date outside the displayed range is ignored', async () => {
    const w = world(TAB);
    w.runtime.patcher.onAnnotationChanged(evt({ date: '2026-02-01' }));
    await settle();
    assert.equal(w.fetches.length, 0);
});

test('an older fragment never overwrites a newer data-annot-v', async () => {
    const w = world(TAB, { manual: true });
    const cells = w.addCells(SLOT_ON_TAB, [{ version: 4, html: 'v4' }]);
    w.runtime.patcher.onAnnotationChanged(evt({ version: 5 }));
    await settle();
    // Meanwhile a grid refresh (or another patch) put version 6 into the cell.
    cells[0].version = 6; cells[0].html = 'v6';
    w.gates[0].resolve({ version: 5, html: 'v5', indicators: [] });
    await settle();
    assert.equal(cells[0].html, 'v6');
    assert.equal(cells[0].version, 6);
});

test('each mirrored cell is judged on its own version', async () => {
    const w = world(TAB);
    const cells = w.addCells(SLOT_ON_TAB, [{ version: 7, html: 'newer' }, { version: 2, html: 'old' }]);
    w.setFragment(() => ({ version: 5, html: 'v5', indicators: [] }));
    w.runtime.patcher.onAnnotationChanged(evt({ version: 5 }));
    await settle();
    assert.deepEqual(cells.map((c) => c.html), ['newer', 'v5']);
});

test('a cleared cell (no container) still refuses a fragment older than what this page already applied there', async () => {
    const w = world(TAB, { manual: true });
    const cells = w.addCells(SLOT_ON_TAB, [{ version: null }]);
    w.runtime.patcher.onAnnotationChanged(evt({ version: 6, changeType: 'cleared' }));
    await settle();
    w.gates[0].resolve({ version: 6, html: '', indicators: [] });
    await settle();
    cells[0].version = null;                       // a cleared cell draws no container
    const stale = w.runtime.patcher.refreshAnchor(SLOT_ON_TAB);
    await settle();
    w.gates[1].resolve({ version: 5, html: 'stale v5', indicators: [] });
    await stale;
    assert.equal(cells[0].html, '', 'the older response is dropped');
});

test('two events in a row: one fetch in flight, one trailing fetch, the newest state wins', async () => {
    const w = world(TAB, { manual: true });
    const cells = w.addCells(SLOT_ON_TAB, [{ version: 0 }]);
    w.runtime.patcher.onAnnotationChanged(evt({ version: 1 }));
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    w.runtime.patcher.onAnnotationChanged(evt({ version: 3 }));
    await settle();
    assert.equal(w.fetches.length, 1, 'no stampede: the anchor has one fetch in flight');
    w.gates[0].resolve({ version: 1, html: 'v1', indicators: [] });
    await settle();
    assert.equal(w.fetches.length, 2, 'exactly one trailing fetch for the events that arrived meanwhile');
    w.gates[1].resolve({ version: 3, html: 'v3', indicators: [] });
    await settle();
    assert.equal(cells[0].html, 'v3');
    assert.equal(w.fetches.length, 2);
});

test('a failed fragment fetch patches nothing and does not throw', async () => {
    const w = world(TAB, { manual: true });
    const cells = w.addCells(SLOT_ON_TAB, [{ version: 2, html: 'keep' }]);
    w.runtime.patcher.onAnnotationChanged(evt({ version: 3 }));
    await settle();
    w.gates[0].reject(new Error('offline'));
    await settle();
    assert.equal(cells[0].html, 'keep');
    w.runtime.patcher.onAnnotationChanged(evt({ version: 4 }));
    await settle();
    w.gates[1].resolve(null);     // 404: the calendar is no longer viewable / the switch went off
    await settle();
    assert.equal(cells[0].html, 'keep');
});

test('own save: the response patches the cell, the echo is ignored (no second fetch, no remote-change callback)', async () => {
    const w = world(TAB);
    const cells = w.addCells(SLOT_ON_TAB, [{ version: 0 }]);
    const remote = [];
    w.runtime.guard.register({ isDirty: () => false, anchor: SLOT_ON_TAB, onRemoteChange: (a, s) => remote.push(s) });
    w.setFragment(() => ({ version: 1, html: 'mine', indicators: [] }));
    const result = await w.runtime.queue.enqueueSave(SLOT_ON_TAB, 'mine', { baseVersion: 0 });
    await settle();
    assert.equal(result.ok, true);
    assert.equal(w.fetches.length, 1, 'the save response refreshes the cell');
    assert.equal(cells[0].html, 'mine');
    w.runtime.patcher.onAnnotationChanged(evt({ version: 1 }));    // the hub sends the writer its own event
    await settle();
    assert.equal(w.fetches.length, 1, 'own echo: nothing to do');
    assert.deepEqual(remote, []);
});

test('own echo that arrives while the save is in flight is not "changed elsewhere", even with the editor back on the anchor and dirty', async () => {
    const gate = deferred();
    const w = world(TAB, { post: () => gate.promise });
    w.addCells(SLOT_ON_TAB, [{ version: 0 }]);
    const remote = [];
    const save = w.runtime.queue.enqueueSave(SLOT_ON_TAB, 'mine', { baseVersion: 0 });
    // Enter, then Shift+Enter back onto the same anchor and typing while the POST is still open:
    w.runtime.guard.register({ isDirty: () => true, anchor: SLOT_ON_TAB, onRemoteChange: (a, s) => remote.push(s) });
    await settle();
    w.runtime.patcher.onAnnotationChanged(evt({ version: 1 }));    // published before the POST answers
    await settle();
    assert.deepEqual(remote, [], 'held, not judged yet');
    gate.resolve({ status: 200, body: { version: 1, savedAt: 't' } });
    await save;
    await settle();
    assert.deepEqual(remote, [], 'it was this tab\'s own version');
});

test('someone else\'s change to the open anchor: dirty -> "changedElsewhere", clean -> "refresh"; the cell is patched either way', async () => {
    for (const dirty of [true, false]) {
        const w = world(TAB);
        const cells = w.addCells(SLOT_ON_TAB, [{ version: 1 }]);
        w.setFragment(() => ({ version: 2, html: 'theirs', indicators: [] }));
        const remote = [];
        w.runtime.guard.register({ isDirty: () => dirty, anchor: () => SLOT_ON_TAB, onRemoteChange: (a, s) => remote.push({ a, s }) });
        w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
        await settle();
        assert.equal(remote.length, 1);
        assert.deepEqual(remote[0].a, SLOT_ON_TAB);
        assert.equal(remote[0].s.state, dirty ? 'changedElsewhere' : 'refresh');
        assert.equal(remote[0].s.kind, 'freeText');
        assert.equal(remote[0].s.version, dirty ? undefined : 2, 'a version is handed over only together with its text (fix round 1, I-3)');
        assert.equal(remote[0].s.text, dirty ? undefined : 'their text');
        assert.equal(remote[0].s.ownLevel, true);
        assert.equal(cells[0].html, 'theirs');
    }
});

test('a note event or an inherited-level event on the open anchor is never "changedElsewhere"', async () => {
    const w = world(TAB);
    w.addCells(SLOT_ON_TAB, [{ version: 1 }]);
    const remote = [];
    w.runtime.guard.register({ isDirty: () => true, anchor: SLOT_ON_TAB, onRemoteChange: (a, s) => remote.push(s) });
    w.runtime.patcher.onAnnotationChanged(evt({ kind: 'note', version: 1, changeType: 'created' }));
    w.runtime.patcher.onAnnotationChanged(evt({ scopeKey: 'shifts:1:2', tabId: null, version: 8 }));
    await settle();
    assert.deepEqual(remote.map((s) => [s.state, s.kind, s.ownLevel]), [['refresh', 'note', true], ['refresh', 'freeText', false]]);
});

test('someone else\'s event held behind an in-flight save is delivered when the save resolves', async () => {
    const gate = deferred();
    const w = world(TAB, { post: () => gate.promise });
    w.addCells(SLOT_ON_TAB, [{ version: 1 }]);
    w.setFragment(() => ({ version: 2, html: 'theirs', indicators: [] }));
    const save = w.runtime.queue.enqueueSave(SLOT_ON_TAB, 'mine', { baseVersion: 1 });
    await settle();
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    await settle();
    assert.equal(w.fetches.length, 0, 'held while the save is in flight');
    gate.resolve({ status: 409, body: { server: { text: 'theirs', version: 2 } } });
    assert.equal((await save).reason, 'conflict');
    await settle();
    assert.equal(w.fetches.length, 1, 'released and patched');
});

test('the hooks the editor sets receive saved and failed saves', async () => {
    let status = 500;
    const w = world(TAB, { post: async () => (status === 500 ? { status: 500, body: null } : { status: 200, body: { version: 1, savedAt: 't' } }) });
    const seen = [];
    w.runtime.setHooks({ onSaveFailed: (anchor, failure) => seen.push(['failed', anchor, failure.text, failure.reason]), onSaved: (anchor, result) => seen.push(['saved', anchor, result.version]) });
    await w.runtime.queue.enqueueSave(SLOT_ON_TAB, 'mine', { baseVersion: 0 });
    status = 200;
    await w.runtime.queue.enqueueSave(SLOT_ON_TAB, 'mine', { baseVersion: 0 });
    assert.deepEqual(seen, [['failed', SLOT_ON_TAB, 'mine', 'server'], ['saved', SLOT_ON_TAB, 1]]);
});

test('AnnotationsBulkChanged refreshes the grid once when it is about this calendar and the displayed days', () => {
    const w = world(TAB);
    w.runtime.patcher.onBulkChanged({ calendarKey: 'shifts:1:2', from: '2026-01-01', to: '2026-01-31' });
    assert.equal(w.gridRefreshes(), 1);
    w.runtime.patcher.onBulkChanged({ calendarKey: 'shifts:1:9', from: '2026-01-01', to: '2026-01-31' });
    w.runtime.patcher.onBulkChanged({ calendarKey: 'shifts:1:2', from: '2026-03-01', to: '2026-03-31' });
    w.runtime.patcher.onBulkChanged(null);
    assert.equal(w.gridRefreshes(), 1);
    w.runtime.patcher.onBulkChanged({ CalendarKey: 'shifts:1:2', From: '2026-01-10', To: '2026-01-12' });
    assert.equal(w.gridRefreshes(), 2);
});

test('after a grid refresh, anchors changed while the refresh was fetching are fetched again; older ones are not', async () => {
    const w = world(TAB);
    const before = SLOT_ON_TAB;
    const during = { scope: TAB.scopeKey, kind: 'slot', date: '2026-01-06', target: 7 };
    w.addCells(before, [{ version: 0 }]);
    w.addCells(during, [{ version: 0 }]);
    w.runtime.patcher.onAnnotationChanged(evt({ version: 1 }));
    await settle();
    w.runtime.patcher.noteRefreshStart();                               // _doCalendarRefresh starts its fetch
    w.runtime.patcher.onAnnotationChanged(evt({ date: '2026-01-06', version: 1 }));
    await settle();
    assert.equal(w.fetches.length, 2);
    // The swap lands with HTML rendered BEFORE the second change:
    w.cells.get(w.core.anchorKey(during))[0].version = 0;
    w.cells.get(w.core.anchorKey(before))[0].version = 1;
    w.runtime.patcher.afterGridRefreshed();
    await settle();
    assert.equal(w.fetches.length, 3);
    assert.deepEqual(w.fetches[2].anchor, during);
});

test('after a grid refresh, an anchor whose data-annot-v went backwards is fetched again', async () => {
    const w = world(TAB);
    const cells = w.addCells(SLOT_ON_TAB, [{ version: 0 }]);
    w.setFragment(() => ({ version: 3, html: 'v3', indicators: [] }));
    w.runtime.patcher.onAnnotationChanged(evt({ version: 3 }));
    await settle();
    w.runtime.patcher.noteRefreshStart();
    cells[0].version = 2; cells[0].html = 'older grid';                 // an older page render swapped in
    w.runtime.patcher.afterGridRefreshed();
    await settle();
    assert.equal(cells[0].html, 'v3');
});

test('a fragment fetched before a grid refresh is discarded and fetched again', async () => {
    const w = world(TAB, { manual: true });
    const cells = w.addCells(SLOT_ON_TAB, [{ version: 0 }]);
    w.runtime.patcher.onAnnotationChanged(evt({ version: 1 }));
    await settle();
    w.runtime.patcher.afterGridRefreshed();                             // the grid was replaced meanwhile
    w.gates[0].resolve({ version: 1, html: 'from before the swap', indicators: [] });
    await settle();
    assert.equal(w.fetches.length, 2);
    assert.notEqual(cells[0].html, 'from before the swap');
    w.gates[1].resolve({ version: 1, html: 'fresh', indicators: [] });
    await settle();
    assert.equal(cells[0].html, 'fresh');
});

test('without a view (a page with no annotation grid) every event is ignored', async () => {
    const w = world(null);
    w.runtime.patcher.onAnnotationChanged(evt());
    w.runtime.patcher.onBulkChanged({ calendarKey: 'shifts:1:2', from: '2026-01-01', to: '2026-01-31' });
    await settle();
    assert.equal(w.fetches.length, 0);
    assert.equal(w.gridRefreshes(), 0);
});

test('listeners added with onEvent see every relevant event after the filters', async () => {
    const w = world(TAB);
    const seen = [];
    w.runtime.patcher.onEvent((e) => seen.push(e.version));
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    w.runtime.patcher.onAnnotationChanged(evt({ scopeKey: 'shifts:1:2:t6', tabId: 6, version: 3 }));
    await settle();
    assert.deepEqual(seen, [2]);
});

// ---- write window of the shared floating pencil (grid root data-annotation-write-from / -to) ------------------------

test('inWriteWindow: inclusive bounds; a grid without the attributes has no window to clamp to', () => {
    const { inWriteWindow } = loadCore();
    const view = { writeFrom: '2026-01-05', writeTo: '2026-01-08' };
    assert.equal(inWriteWindow('2026-01-05', view), true);
    assert.equal(inWriteWindow('2026-01-08', view), true);
    assert.equal(inWriteWindow('2026-01-04', view), false);
    assert.equal(inWriteWindow('2026-01-09', view), false);
    assert.equal(inWriteWindow('2026-01-06', { writeFrom: '', writeTo: '' }), true);
    assert.equal(inWriteWindow('2026-01-06', {}), true);
    assert.equal(inWriteWindow('2026-01-06', null), true);
    assert.equal(inWriteWindow('', view), false);
});
