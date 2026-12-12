'use strict';
// UI-03a fix round 4 (re-review 3): a save result is bound to the OPENING it came from. readCell hands out an opening
// that carries its own base and text; an editor that moved on to another cell cannot receive the result of the cell it
// left. Plus M-a (writer detection fails closed), M-b (a save through a superseded opening is refused, loudly), M-c
// ("busy" at once).
const test = require('node:test');
const assert = require('node:assert/strict');
const { loadCore, makeWorld, makeTimers, deferred, settle, readJs } = require('./helpers');

const VIEW = { scopeKey: 'shifts:1:2:t5', calendarKey: 'shifts:1:2', tabId: 5, startDate: '2026-01-04', endDate: '2026-01-10', compact: false };
const A = { scope: VIEW.scopeKey, kind: 'slot', date: '2026-01-05', target: 7 };
const B = { scope: VIEW.scopeKey, kind: 'slot', date: '2026-01-06', target: 7 };
const world = (row) => makeWorld(row, VIEW);

function evt(anchor, version) {
    return {
        scopeKey: VIEW.scopeKey, calendarKey: VIEW.calendarKey, tabId: 5, anchorKind: 'slot', date: anchor.date, targetId: 7,
        kind: 'freeText', version, changeType: 'updated'
    };
}

/** Two anchors, each with its own server row and the real optimistic-concurrency rule; POSTs can be gated. */
function twoAnchorWorld(rows) {
    const core = loadCore();
    const timers = makeTimers();
    const server = {};
    for (const k in rows) server[k] = { text: rows[k].text, version: rows[k].version };
    const w = { core, timers, server, posts: [], gates: [], gateAll: false, failed: [], saved: [] };
    const row = (anchor) => server[anchor.date];
    w.answer = (anchor, text, base) => {
        const r = row(anchor);
        if (base !== r.version) return { status: 409, body: { server: { text: r.text, version: r.version, updatedByName: 'Dana', updatedAt: 't' } } };
        const norm = core.normalizeText(text);
        if (r.text === norm) return { status: 200, body: { noChange: true } };
        r.text = norm; r.version++;
        return { status: 200, body: { version: r.version, savedAt: 't' } };
    };
    w.foreign = (anchor, text) => { const r = row(anchor); r.text = text; r.version++; return r.version; };
    w.runtime = core.createRuntime({
        post(anchor, text, base) {
            w.posts.push({ anchor: anchor.date, text, base });
            if (!w.gateAll) return Promise.resolve().then(() => w.answer(anchor, text, base));
            const g = deferred(); w.gates.push(g);
            return g.promise.then(() => w.answer(anchor, text, base));
        },
        fetchCell: async (anchor) => ({ status: 200, body: { freeText: { text: row(anchor).text, version: row(anchor).version }, permissions: { canWriteFreeText: true } } }),
        fetchFragment: async (anchor) => ({ version: row(anchor).version, html: 'x', indicators: [] }),
        dom: { cells: () => [], applyTo() {}, clear() {}, applyIndicators() {} },
        getView: () => VIEW, refreshGrid() {}, refresh() {}, reload() {}, navigateTo() {},
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout
    });
    w.runtime.setHooks({ onSaveFailed: (anchor, f) => w.failed.push(f), onSaved: (anchor, r) => w.saved.push(r) });
    return w;
}

/**
 * The singleton editor of UI-03b, written from the §3 snippets: ONE textarea that moves from cell to cell. It holds an
 * opening, never a version of its own.
 */
function movingEditor(runtime) {
    const e = { opening: null, anchor: null, value: '', notices: [], results: [] };
    e.input = {
        name: 'freeTextEditor',
        anchor: () => e.anchor,
        isDirty: () => !!e.opening && e.value !== e.opening.text,
        saveIfDirty: () => (e.input.isDirty() ? e.save().then((r) => r.ok) : Promise.resolve(true)),
        onRemoteChange(anchor, s) {
            e.notices.push(anchor.date + ':' + s.state);
            if (s.state === 'changedElsewhere') return;
            if (!e.input.isDirty() && e.opening.adopt(s, { text: e.value })) e.value = e.opening.text;
        }
    };
    e.save = () => {
        const p = e.opening.save(e.value);
        p.then((r) => e.results.push(r));
        return p;
    };
    e.open = async (anchor) => {
        const cell = await runtime.readCell(anchor);
        if (!cell.ok) return cell;
        e.anchor = anchor; e.opening = cell.opening; e.value = cell.text;
        assert.equal(runtime.guard.register(e.input), e.input);
        return cell;
    };
    e.close = () => {                                 // save synchronously, then unregister (§3 order)
        if (e.input.isDirty()) e.save();
        runtime.guard.unregister(e.input);
    };
    return e;
}

// ---- the opening ----------------------------------------------------------------------------------------------------------

test('readCell hands out an opening that carries the base and the stored text; its save advances both', async () => {
    const w = world({ text: 'old', version: 1 });
    const cell = await w.runtime.readCell(A);
    const o = cell.opening;
    assert.equal(typeof o.save, 'function');
    assert.deepEqual([o.version, o.text, o.isCurrent()], [1, 'old', true]);
    assert.equal(o.key, w.core.anchorKey(A));

    const first = await o.save('one');
    assert.deepEqual([first.ok, first.version], [true, 2]);
    assert.deepEqual([o.version, o.text], [2, 'one'], 'the opening took the result: the caller holds no version');
    const second = await o.save('two');
    assert.equal(second.ok, true);
    assert.deepEqual([o.version, o.text], [3, 'two']);
    assert.deepEqual(w.posts.map((p) => p.baseVersion), [1, 2]);
    assert.equal(w.server.text, 'two');
});

test('a read that failed and has nothing unsaved gives no opening; "busy" gives none either', async () => {
    const w = world({ text: 'old', version: 1 });
    w.fetchCell = async () => ({ status: 404, body: null });
    const missing = await w.runtime.readCell(A);
    assert.equal(missing.ok, false);
    assert.equal(missing.opening, undefined);

    const w2 = world({ text: 'old', version: 1 });
    const holder = { isDirty: () => false, saveIfDirty: async () => true, anchor: () => A };
    w2.runtime.guard.register(holder);
    const busy = await w2.runtime.readCell(A);
    assert.equal(busy.reason, 'busy');
    assert.equal(busy.opening, undefined);
});

test("the reviewer's sequence: the editor moved from A to B while A's save was in flight — A's result cannot reach B, and the colleague's text on B is a 409, not an overwrite", async () => {
    const w = twoAnchorWorld({ '2026-01-05': { text: 'a1', version: 1 }, '2026-01-06': { text: 'b1', version: 1 } });
    const e = movingEditor(w.runtime);

    await e.open(A);
    const openingA = e.opening;
    e.value = 'a1 + mine';
    w.gateAll = true;
    e.close();                                        // Tab: A's last save is in flight ...
    await e.open(B);                                  // ... and the editor opens B on (1, "b1")
    const openingB = e.opening;
    assert.notEqual(openingB, openingA);
    assert.deepEqual([openingB.version, openingB.text], [1, 'b1']);

    w.gates[0].resolve(); await settle();             // A answers v2
    assert.deepEqual([openingA.version, openingA.text], [2, 'a1 + mine'], "A's result went to A's opening");
    assert.deepEqual([openingB.version, openingB.text], [1, 'b1'], "and not into the editor that now sits on B");
    assert.equal(e.input.isDirty(), false, 'the editor on B is still clean');
    assert.equal(w.saved.length, 1, 'onSaved told the page about A');

    // The editor is typing on B when a colleague saves B.
    e.value = 'b1 + my edit';
    w.foreign(B, 'colleague on B');
    w.runtime.patcher.onAnnotationChanged(evt(B, 2)); await settle();
    assert.deepEqual(e.notices, ['2026-01-06:changedElsewhere']);
    assert.equal(openingB.version, 1, 'the base stays');

    w.gateAll = false;
    const r = await e.save();
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'conflict', 'the user sees both texts');
    assert.equal(r.server.text, 'colleague on B');
    assert.deepEqual(w.posts[w.posts.length - 1], { anchor: '2026-01-06', text: 'b1 + my edit', base: 1 });
    assert.equal(w.server['2026-01-06'].text, 'colleague on B', 'nothing was overwritten');
    assert.equal(w.server['2026-01-05'].text, 'a1 + mine');
});

test('after a conflict the opening keeps its base; save(text, { overwrite: conflict.server.version }) goes out on the version the user was shown', async () => {
    const w = world({ text: 'old', version: 1 });
    const o = (await w.runtime.readCell(A)).opening;
    w.write('theirs');                                // v2
    const conflict = await o.save('mine');
    assert.equal(conflict.reason, 'conflict');
    assert.deepEqual([o.version, o.text], [1, 'old'], 'a conflict does not move the base');
    const again = await o.save('mine');
    assert.equal(again.reason, 'conflict', 'saving again without the user choosing is still a conflict');
    assert.equal((await o.save('mine', { overwrite: true })).reason, 'conflict', 'overwrite must name the version that was shown');
    assert.equal((await o.save('mine', { overwrite: 7 })).reason, 'conflict', 'a version this opening was never shown moves nothing');
    const forced = await o.save('mine', { overwrite: conflict.server.version });
    assert.equal(forced.ok, true);
    assert.deepEqual(w.posts.map((p) => p.baseVersion), [1, 1, 1, 1, 2]);
    assert.deepEqual([o.version, o.text, w.server.text], [3, 'mine', 'mine']);
});

test('overwrite never goes beyond what the opening was shown: a still newer foreign text is a conflict again', async () => {
    const w = world({ text: 'old', version: 1 });
    const o = (await w.runtime.readCell(A)).opening;
    w.write('theirs');                                // v2 — shown by the conflict
    const shown = await o.save('mine');
    w.write('theirs again');                          // v3 — never shown
    const forced = await o.save('mine', { overwrite: shown.server.version });
    assert.equal(forced.reason, 'conflict');
    assert.equal(forced.server.text, 'theirs again');
    assert.equal(w.server.text, 'theirs again');
});

test('reopening an anchor with an unsaved text: the opening starts on the base the text was written on, and overwrite uses the server version of its conflict', async () => {
    const w = world({ text: 'old', version: 1 });
    const first = (await w.runtime.readCell(A)).opening;
    w.write('theirs');                                // v2
    await first.save('mine');                         // conflict: handed back
    const cell = await w.runtime.readCell(A);
    assert.equal(cell.unsaved.text, 'mine');
    const o = cell.opening;
    assert.deepEqual([o.version, o.text], [1, 'theirs'], 'base of the unsaved text, stored text for the dirty check');
    assert.equal(first.isCurrent(), false);
    const plain = await o.save('mine');
    assert.equal(plain.reason, 'conflict');
    const forced = await o.save('mine', { overwrite: cell.unsaved.server.version });
    assert.equal(forced.ok, true);
    assert.equal(w.server.text, 'mine');
});

test('a read that failed still gives an opening when a text is unsaved (the user must be able to save it)', async () => {
    const w = world({ text: 'old', version: 1 });
    const first = (await w.runtime.readCell(A)).opening;
    w.write('theirs');
    await first.save('mine');
    w.fetchCell = async () => { throw new Error('offline'); };
    const cell = await w.runtime.readCell(A);
    assert.equal(cell.ok, false);
    assert.equal(cell.unsaved.text, 'mine');
    assert.deepEqual([cell.opening.version, cell.opening.text], [1, null]);
});

test('adopt takes a version only together with its text, only when it is not older, and only while the opening is current', async () => {
    const w = world({ text: 'old', version: 1 });
    const o = (await w.runtime.readCell(A)).opening;
    assert.equal(o.adopt({ state: 'changedElsewhere', kind: 'freeText' }, { text: 'old' }), false);
    assert.equal(o.adopt({ state: 'refresh', kind: 'note' }, { text: 'old' }), false);
    assert.equal(o.adopt({ state: 'refresh', version: 3 }, { text: 'old' }), false, 'a version without its text');
    assert.equal(o.adopt({ state: 'refresh', version: 3, text: 'three' }, { text: 'old' }), true);
    assert.deepEqual([o.version, o.text], [3, 'three']);
    assert.equal(o.adopt({ state: 'refresh', version: 2, text: 'two' }, { text: 'three' }), false, 'older');
    assert.deepEqual([o.version, o.text], [3, 'three']);

    w.write('x'); w.write('y'); w.write('z');         // v4
    const next = (await w.runtime.readCell(A)).opening;
    assert.equal(o.isCurrent(), false);
    assert.equal(o.adopt({ state: 'refresh', version: 9, text: 'nine' }, { discard: true }), false, 'superseded');
    assert.deepEqual([o.version, next.version], [3, 4]);
});

// ---- M-b: the last save of an editor that was superseded -----------------------------------------------------------------

test('M-b (P6b): a save through an opening that was superseded is refused — nothing is sent, the new editor is not lifted over it, and the text is handed back loudly', async () => {
    const w = world({ text: 'old', version: 1 });
    const failed = [];
    w.runtime.setHooks({ onSaveFailed: (anchor, f) => failed.push(f) });
    const oldOpening = (await w.runtime.readCell(A)).opening;
    const newOpening = (await w.runtime.readCell(A)).opening;       // the editor was reopened before the old one saved
    assert.deepEqual([oldOpening.isCurrent(), newOpening.isCurrent()], [false, true]);

    const late = await oldOpening.save('old editor, late');
    assert.equal(late.ok, false);
    assert.equal(late.reason, 'staleOpening');
    assert.equal(late.text, 'old editor, late');
    assert.equal(w.posts.length, 0, 'nothing was sent');
    assert.equal(failed.length, 1, 'onSaveFailed carries the text');
    assert.equal(failed[0].text, 'old editor, late');
    assert.equal(w.runtime.queue.failureOf(A).text, 'old editor, late', 'and it stands: saveAll is false, the unload warning stays');
    assert.equal(await w.runtime.guard.saveAll(), false);
    assert.equal((await w.runtime.readCell(A, {})).unsaved.text, 'old editor, late', 'the next open shows it');
    assert.equal(w.server.text, 'old');
});

test('M-b: an opening is not superseded by opening ANOTHER anchor, nor by a read that was refused', async () => {
    const w = twoAnchorWorld({ '2026-01-05': { text: 'a1', version: 1 }, '2026-01-06': { text: 'b1', version: 1 } });
    const a = (await w.runtime.readCell(A)).opening;
    await w.runtime.readCell(B);
    assert.equal(a.isCurrent(), true);
    const holder = { isDirty: () => false, saveIfDirty: async () => true, anchor: () => A };
    w.runtime.guard.register(holder);
    assert.equal((await w.runtime.readCell(A)).reason, 'busy');
    assert.equal(a.isCurrent(), true);
    assert.equal((await a.save('a2')).ok, true);
});

// ---- M-a: writer detection fails closed -----------------------------------------------------------------------------------

test('M-a: an input with saveIfDirty is a Free Text writer whatever its kind says, except kind "note"', () => {
    const w = world(null);
    const spread = Object.assign({}, A, { isDirty: () => false, saveIfDirty: async () => true, anchor: () => A });   // kind: 'slot'
    const other = { kind: 'anything', isDirty: () => false, saveIfDirty: async () => true, anchor: () => A };
    assert.equal(spread.kind, 'slot');
    assert.equal(w.runtime.guard.register(spread), spread);
    assert.equal(w.runtime.guard.register(other), null, 'a second saving input is refused whatever kind it declares');
    assert.deepEqual(w.runtime.guard.writersFor(w.core.anchorKey(A)), [spread]);

    const note = { kind: 'note', isDirty: () => false, saveIfDirty: async () => true, anchor: () => A };
    assert.equal(w.runtime.guard.register(note), note, 'the notes editor is not a Free Text writer');
});

test('M-a: Quick Entry (registered without saveIfDirty) is never refused and never blocks an editor', async () => {
    const w = world({ text: 'old', version: 1 });
    const quickEntry = () => ({ name: 'quickEntry', isDirty: () => true, anchor: () => A });
    const q1 = quickEntry(), q2 = quickEntry();
    const writer = { isDirty: () => false, saveIfDirty: async () => true, anchor: () => A };
    assert.equal(w.runtime.guard.register(q1), q1);
    assert.equal((await w.runtime.readCell(A)).ok, true, 'a Quick Entry input does not make the anchor busy');
    assert.equal(w.runtime.guard.register(writer), writer);
    assert.equal(w.runtime.guard.register(q2), q2, 'also beside a writer');
    assert.deepEqual(w.runtime.guard.writersFor(w.core.anchorKey(A)), [writer]);
});

// ---- M-c: "busy" at once ---------------------------------------------------------------------------------------------------

test("M-c: while another writer holds the anchor readCell answers \"busy\" at once — it does not wait for the holder's save in flight", async () => {
    const w = world({ text: 'old', version: 1 });
    w.post = () => new Promise(() => {});             // the holder's POST never answers in this test
    const holder = { isDirty: () => false, saveIfDirty: async () => true, anchor: () => A };
    const opening = (await w.runtime.readCell(A, { input: holder })).opening;
    w.runtime.guard.register(holder);
    opening.save('typing');
    assert.equal(w.runtime.queue.isBusy(A), true);

    let answer = null;
    w.runtime.readCell(A).then((cell) => { answer = cell; });
    await settle();
    assert.notEqual(answer, null, 'answered without the POST settling and without any timer running');
    assert.equal(answer.reason, 'busy');
    assert.equal(w.cellReads, 1);
});

// ---- the browser global ---------------------------------------------------------------------------------------------------

test('the browser global does not offer a bare enqueueSave: an editor saves through its opening', () => {
    const source = readJs('calendar-annotations.js');
    assert.equal(/\.enqueueSave\s*=/.test(source), false);
    assert.equal(/\.readCell\s*=/.test(source), true);
});

test('reopened on an unsaved conflict while the cell moved on again: only the conflict that was shown can be overwritten, the newer text comes back as a conflict first', async () => {
    const w = world({ text: 'old', version: 1 });
    const first = (await w.runtime.readCell(A)).opening;
    w.write('theirs');                                // v2 — the conflict the user is shown
    await first.save('mine');
    w.write('theirs, newer');                         // v3 — stored, but not what the conflict panel shows
    const cell = await w.runtime.readCell(A);
    assert.deepEqual([cell.version, cell.unsaved.server.version], [3, 2]);
    const o = cell.opening;
    assert.equal((await o.save('mine', { overwrite: cell.version })).reason, 'conflict', 'the read alone showed the user nothing');
    const stale = await o.save('mine', { overwrite: cell.unsaved.server.version });
    assert.equal(stale.reason, 'conflict');
    assert.equal(stale.server.text, 'theirs, newer');
    assert.equal(w.server.text, 'theirs, newer');
    assert.equal((await o.save('mine', { overwrite: stale.server.version })).ok, true);
    assert.equal(w.server.text, 'mine');
});
