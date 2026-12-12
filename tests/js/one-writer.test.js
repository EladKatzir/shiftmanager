'use strict';
// UI-03a fix round 3 (re-review I-A, I-B, I-C; empty CellFragment): one Free Text writer per anchor in a tab, a hand-back
// whose text is what the server stores is no failure, and a fragment with empty html removes the cell's container.
const test = require('node:test');
const assert = require('node:assert/strict');
const { loadCore, makeWorld, makeTimers, settle } = require('./helpers');

const VIEW = { scopeKey: 'shifts:1:2:t5', calendarKey: 'shifts:1:2', tabId: 5, startDate: '2026-01-04', endDate: '2026-01-10', compact: false };
const A = { scope: VIEW.scopeKey, kind: 'slot', date: '2026-01-05', target: 7 };
const B = { scope: VIEW.scopeKey, kind: 'slot', date: '2026-01-06', target: 7 };
const NEVER = () => new Promise(() => {});
const world = (row) => makeWorld(row, VIEW);

function evt(overrides) {
    return Object.assign({
        scopeKey: VIEW.scopeKey, calendarKey: VIEW.calendarKey, tabId: 5, anchorKind: 'slot', date: '2026-01-05', targetId: 7,
        kind: 'freeText', version: 2, changeType: 'updated'
    }, overrides || {});
}

/** A Free Text editor as UI-03b will register it: it can save, and it sits on one anchor. */
function editor(anchor, extra) {
    return Object.assign({ name: 'freeTextEditor', isDirty: () => false, saveIfDirty: async () => true, anchor: () => anchor }, extra || {});
}

// ---- I-A: one writer per anchor ------------------------------------------------------------------------------------------

for (const order of ['E1 opened first', 'E2 opened first']) {
    test('I-A: two editors on one anchor are impossible (' + order + '): the second open is "busy" and sends no GET; after the first closes, the second opens on its saved text', async () => {
        const w = world({ text: 'old', version: 1 });
        const names = order === 'E1 opened first' ? ['E1', 'E2'] : ['E2', 'E1'];
        const first = editor(A, { name: names[0] });
        const second = editor(A, { name: names[1] });

        const opened = await w.runtime.readCell(A, { input: first });
        assert.deepEqual([opened.ok, opened.version, opened.text], [true, 1, 'old']);
        assert.equal(w.runtime.guard.register(first), first);

        const refusedOpen = await w.runtime.readCell(A, { input: second });
        assert.equal(refusedOpen.ok, false);
        assert.equal(refusedOpen.reason, 'busy', 'no editable pair is handed out while another writer holds the anchor');
        assert.equal(refusedOpen.unsaved, null);
        assert.equal(w.cellReads, 1, 'GET Cell is not even sent');
        assert.equal(w.runtime.guard.register(second), null, 'and registering it anyway is refused');
        assert.deepEqual(w.runtime.guard.inputs(), [first]);

        // The first editor saves and closes; only then can the second one open — on what the first saved.
        const save = w.runtime.queue.enqueueSave(A, 'text of ' + names[0], { baseVersion: opened.version });
        w.runtime.guard.unregister(first);
        const reopened = await w.runtime.readCell(A, { input: second });
        assert.equal((await save).ok, true);
        assert.deepEqual([reopened.ok, reopened.version, reopened.text], [true, 2, 'text of ' + names[0]]);
        assert.equal(w.runtime.guard.register(second), second);

        const edit = await w.runtime.queue.enqueueSave(A, reopened.text + ' + ' + names[1], { baseVersion: reopened.version });
        assert.equal(edit.ok, true);
        assert.equal(w.server.text, 'text of ' + names[0] + ' + ' + names[1], 'nothing was overwritten');
        assert.deepEqual(w.posts.map((p) => p.baseVersion), [1, 2], 'and no base was lifted');
    });
}

test('I-A: register returns the input when it is registered and null when the anchor already has a Free Text writer', () => {
    const w = world(null);
    const first = editor(A);
    const second = editor(A);
    const changes = [];
    w.runtime.guard.onChange(() => changes.push(w.runtime.guard.inputs().length));
    assert.equal(w.runtime.guard.register(first), first);
    assert.equal(w.runtime.guard.register(first), first, 'registering the same input again is not a second writer');
    assert.equal(w.runtime.guard.register(second), null);
    assert.deepEqual(w.runtime.guard.inputs(), [first]);
    assert.deepEqual(w.runtime.guard.writersFor(w.core.anchorKey(A)), [first]);
    assert.deepEqual(changes, [1], 'a refused registration changes nothing');
    w.runtime.guard.unregister(second);                          // harmless
    assert.deepEqual(w.runtime.guard.inputs(), [first]);
    w.runtime.guard.unregister(first);
    assert.equal(w.runtime.guard.register(second), second, 'free again after the first closed');
});

test('I-A: the refusal is per anchor and only for Free Text writers', async () => {
    const w = world({ text: 'old', version: 1 });
    const onA = editor(A);
    w.runtime.guard.register(onA);
    assert.notEqual(w.runtime.guard.register(editor(B)), null, 'another anchor');
    const quickEntry = { name: 'quickEntry', isDirty: () => true, anchor: A };                 // cannot save
    assert.equal(w.runtime.guard.register(quickEntry), quickEntry);
    const noteEditor = editor(A, { name: 'noteEditor', kind: 'note' });                         // saves notes, not Free Text
    assert.equal(w.runtime.guard.register(noteEditor), noteEditor);
    assert.deepEqual(w.runtime.guard.writersFor(w.core.anchorKey(A)), [onA]);
    const C = { scope: VIEW.scopeKey, kind: 'slot', date: '2026-01-07', target: 7 };
    assert.equal((await w.runtime.readCell(C)).ok, true, 'reading another anchor is not blocked');
    assert.equal((await w.runtime.readCell(B)).reason, 'busy', 'B has its own writer');
});

test('I-A: the editor that holds the anchor can read it again by naming itself; anyone else is "busy"', async () => {
    const w = world({ text: 'old', version: 1 });
    const holder = editor(A);
    w.runtime.guard.register(holder);
    assert.equal((await w.runtime.readCell(A, { input: holder })).ok, true);
    assert.equal((await w.runtime.readCell(A)).reason, 'busy');
    assert.equal((await w.runtime.readCell(A, { input: editor(A) })).reason, 'busy');
    w.runtime.guard.register({ name: 'quickEntry', isDirty: () => true, anchor: A });
    w.runtime.guard.unregister(holder);
    assert.equal((await w.runtime.readCell(A)).ok, true, 'an input that cannot save Free Text does not hold the anchor');
});

test('I-A: a writer that registers on the anchor while GET Cell is out makes that read "busy"', async () => {
    const w = world({ text: 'old', version: 1 });
    const racer = editor(A);
    w.fetchCell = async () => { w.runtime.guard.register(racer); return { status: 200, body: w.cellBody() }; };
    const late = await w.runtime.readCell(A, { input: editor(A) });
    assert.equal(late.ok, false);
    assert.equal(late.reason, 'busy');
});

test('I-A: "busy" still carries the unsaved text of the anchor', async () => {
    const w = world({ text: 'old', version: 1 });
    w.post = async () => ({ status: 403, body: null });
    await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    w.runtime.guard.register(editor(A));
    const refused = await w.runtime.readCell(A);
    assert.equal(refused.reason, 'busy');
    assert.equal(refused.unsaved.text, 'mine');
});

// ---- I-B: a failure whose text is what the server stores -----------------------------------------------------------------

test('I-B: a 409 on text identical (after normalisation) to the stored text is not a failure: nothing stays handed back', async () => {
    const w = world({ text: 'old', version: 1 });
    const handedBack = [], saved = [];
    w.runtime.setHooks({ onSaveFailed: (anchor, failure) => handedBack.push(failure), onSaved: (anchor, result) => saved.push(result) });
    w.write('same');                                                         // someone else stored the same words: v2
    const result = await w.runtime.queue.enqueueSave(A, 'same \r\n', { baseVersion: 1 });
    assert.equal(w.posts.length, 1);
    assert.equal(result.ok, true);
    assert.equal(result.noChange, true);
    assert.equal(result.version, 2, 'the version the editor now holds text for');
    assert.deepEqual(handedBack, []);
    assert.equal(saved.length, 1);
    assert.equal(w.runtime.queue.failures().length, 0);
    assert.equal(await w.runtime.guard.saveAll(), true, 'navigation is not blocked for ever');
    assert.equal(w.runtime.queue.lastSavedVersion(A), 0, 'it was not this tab\'s save: no base is lifted by it');
    assert.equal(w.server.text, 'same');
});

test('I-B: a 409 on different text stays a conflict, also when a newer text was queued behind an identical one', async () => {
    const w = world({ text: 'old', version: 1 });
    w.write('same');
    assert.equal((await w.runtime.queue.enqueueSave(A, 'other', { baseVersion: 1 })).reason, 'conflict');
    w.runtime.queue.clearFailure(A);

    let release;
    w.post = (anchor, text, base) => new Promise((resolve) => { release = () => resolve(w.answerPost(anchor, text, base)); });
    const first = w.runtime.queue.enqueueSave(A, 'same', { baseVersion: 1 });
    const second = w.runtime.queue.enqueueSave(A, 'same, and more', { baseVersion: 1 });
    await settle();
    release();
    assert.equal((await first).reason, 'conflict');
    assert.equal((await second).reason, 'superseded');
    assert.equal(w.runtime.queue.failures()[0].text, 'same, and more', 'the newest text is NOT stored: it is handed back');
});

test('I-B: readCell drops a standing failure whose text is what the server now stores', async () => {
    const w = world({ text: 'old', version: 1 });
    w.post = async () => ({ status: 403, body: null });
    await w.runtime.queue.enqueueSave(A, ' mine ', { baseVersion: 1 });
    assert.equal(w.runtime.queue.failures().length, 1);
    assert.equal((await w.runtime.readCell(A)).unsaved.text, ' mine ', 'still unsaved while the server holds something else');
    w.write('mine');
    const opened = await w.runtime.readCell(A);
    assert.deepEqual([opened.version, opened.text, opened.unsaved], [2, 'mine', null]);
    assert.equal(w.runtime.queue.failures().length, 0);
    assert.equal(await w.runtime.guard.saveAll(), true);
});

// ---- I-C: the unload warning after a moot hand-back ------------------------------------------------------------------------

test('I-C: a hand-back dropped as moot through the EVENT path detaches the unload warning', async () => {
    const w = world({ text: 'old', version: 1 });
    let armed = 0;
    w.core.createUnloadWarning({ guard: w.runtime.guard, queue: w.runtime.queue, add() { armed++; }, remove() { armed--; } });
    w.post = NEVER;
    const pending = w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    await settle();
    w.timers.advance(20000);
    assert.equal((await pending).reason, 'timeout');
    assert.equal(armed, 1, 'armed: the text was handed back');

    w.server.text = 'mine'; w.server.version = 2;                            // the request had landed
    let idle = 'pending';
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));              // its late echo; nobody calls readCell
    await settle();
    w.runtime.queue.whenIdle().then((v) => { idle = v; });
    await settle();
    assert.equal(w.runtime.queue.failures().length, 0);
    assert.equal(w.runtime.guard.hasUnsavedWork(), false);
    assert.equal(armed, 0, 'the listener is removed (it would cost the back-forward cache)');
    assert.equal(idle, true);
});

// ---- CellFragment with EMPTY html (a cleared-only slot: no text, no notes, no inherited level) -----------------------------

function grid(cells, fragments) {
    const core = loadCore();
    const timers = makeTimers();
    const log = { applied: [], cleared: [], indicators: 0, fetches: 0 };
    const runtime = core.createRuntime({
        post: async () => ({ status: 200, body: { version: 1, savedAt: 't' } }),
        fetchFragment: async () => { log.fetches++; return fragments.shift(); },
        dom: {
            cells: () => cells,
            applyTo(cell, fragment) { cell.version = fragment.version; cell.html = fragment.html; log.applied.push(cell.name); },
            clear(cell, fragment) { cell.version = null; cell.html = null; log.cleared.push(cell.name); },   // no container left
            applyIndicators() { log.indicators++; }
        },
        getView: () => VIEW, refreshGrid() {}, refresh() {}, reload() {}, navigateTo() {},
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout
    });
    return { core, runtime, timers, log };
}

test('empty fragment: the container is removed from every mirrored cell that has one, nothing else is touched, and it is not an error', async () => {
    const cells = [{ name: 'by-shift', version: 3, html: '<div>text</div>' }, { name: 'by-person', version: 3, html: '<div>text</div>' }, { name: 'bare', version: null, html: null }];
    const g = grid(cells, [{ version: 4, html: '', indicators: [{ rowId: 'shift-7', hasAnnotations: false }] }]);
    assert.equal(await g.runtime.patcher.refreshAnchor(A), true);
    assert.deepEqual(g.log.cleared, ['by-shift', 'by-person'], 'both rendered containers are removed');
    assert.deepEqual(g.log.applied, [], 'nothing is drawn');
    assert.deepEqual(cells.map((c) => [c.version, c.html]), [[null, null], [null, null], [null, null]], 'the bare cell is left alone');
    assert.equal(g.log.indicators, 1, 'the chip indicators still follow the fragment');
    g.timers.advance(600000); await settle();
    assert.equal(g.log.fetches, 1, 'no retry: an empty answer is an answer');
});

test('empty fragment over a cell that has no container: nothing to remove, the version is still remembered for ordering', async () => {
    const cells = [{ name: 'bare', version: null, html: null }];
    const g = grid(cells, [
        { version: 5, html: ' \n', indicators: [] },                         // whitespace only is empty too
        { version: 4, html: '<div>stale v4</div>', indicators: [] },
        { version: 6, html: '<div>v6</div>', indicators: [] }
    ]);
    await g.runtime.patcher.refreshAnchor(A);
    assert.deepEqual([g.log.cleared, g.log.applied], [[], []]);
    await g.runtime.patcher.refreshAnchor(A);
    assert.deepEqual(g.log.applied, [], 'an answer older than the cleared version is dropped although the cell shows no version');
    assert.equal(cells[0].html, null);
    await g.runtime.patcher.refreshAnchor(A);
    assert.deepEqual(g.log.applied, ['bare'], 'a newer one is drawn');
    assert.equal(cells[0].html, '<div>v6</div>');
});

test('empty fragment older than what a cell shows does not remove it', async () => {
    const cells = [{ name: 'newer', version: 7, html: '<div>v7</div>' }];
    const g = grid(cells, [{ version: 6, html: '', indicators: [] }]);
    await g.runtime.patcher.refreshAnchor(A);
    assert.deepEqual(g.log.cleared, []);
    assert.equal(cells[0].html, '<div>v7</div>');
});

test('empty fragment with an adapter that has no clear(): applyTo receives it (the browser adapter removes the container there too)', async () => {
    const core = loadCore();
    const cells = [{ version: 3, html: 'x' }];
    const seen = [];
    const runtime = core.createRuntime({
        post: async () => ({ status: 200, body: {} }),
        fetchFragment: async () => ({ version: 4, html: '', indicators: [] }),
        dom: { cells: () => cells, applyTo(cell, fragment) { seen.push(fragment.html); cell.version = fragment.version; }, applyIndicators() {} },
        getView: () => VIEW, refreshGrid() {}, refresh() {}, reload() {}, navigateTo() {}
    });
    await runtime.patcher.refreshAnchor(A);
    assert.deepEqual(seen, ['']);
});
