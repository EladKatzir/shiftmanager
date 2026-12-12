'use strict';
// UI-03a fix round 5 (re-review 4): N1 — the hook of a 'staleOpening' hand-back is never called inside save();
// N2 — an opening's base moves by adopt or by the holder's re-read only for an editor that is CLEAN (it proves it by
// passing the text it shows) or whose user chose to discard the text.
const test = require('node:test');
const assert = require('node:assert/strict');
const { makeWorld, settle } = require('./helpers');

const VIEW = { scopeKey: 'shifts:1:2:t5', calendarKey: 'shifts:1:2', tabId: 5, startDate: '2026-01-04', endDate: '2026-01-10', compact: false };
const A = { scope: VIEW.scopeKey, kind: 'slot', date: '2026-01-05', target: 7 };
const world = (row) => makeWorld(row, VIEW);
const evt = (version) => ({
    scopeKey: VIEW.scopeKey, calendarKey: VIEW.calendarKey, tabId: 5, anchorKind: 'slot', date: A.date, targetId: 7,
    kind: 'freeText', version, changeType: 'updated'
});

// ---- N1 ---------------------------------------------------------------------------------------------------------------------

test("N1: onSaveFailed for a 'staleOpening' is called after save() has returned, never inside it", async () => {
    const w = world({ text: 'old', version: 1 });
    const calls = [];
    w.runtime.setHooks({ onSaveFailed: (anchor, f) => calls.push(f.reason + ':' + f.text) });
    const stale = (await w.runtime.readCell(A)).opening;
    await w.runtime.readCell(A);
    const pending = stale.save('late');
    assert.deepEqual(calls, [], 'not inside save()');
    assert.equal(w.runtime.queue.failureOf(A).text, 'late', 'the hand-back stands at once');
    assert.equal((await pending).reason, 'staleOpening');
    await settle();
    assert.deepEqual(calls, ['staleOpening:late'], 'once');
});

test("N1 (P4): a handler that saves through the same stale opening does not recurse inside save()", async () => {
    const w = world({ text: 'old', version: 1 });
    const stale = (await w.runtime.readCell(A)).opening;
    await w.runtime.readCell(A);
    let depth = 0, deepest = 0, calls = 0;
    w.runtime.setHooks({
        onSaveFailed() {
            calls++;
            depth++; deepest = Math.max(deepest, depth);
            if (calls < 5) stale.save('late again ' + calls);      // what a naive "reopen and close" handler ends up doing
            depth--;
        }
    });
    stale.save('late');
    await settle(10);
    assert.equal(deepest, 1, 'each hook call starts on an empty stack');
    assert.equal(calls, 5);
    assert.equal(w.posts.length, 0);
});

// ---- N2: adopt ----------------------------------------------------------------------------------------------------------------

test('N2: adopt needs proof that the editor is clean — the text it shows — or the user\'s discard; a dirty text moves nothing', async () => {
    const w = world({ text: 'old', version: 1 });
    const o = (await w.runtime.readCell(A)).opening;
    const refresh = { state: 'refresh', kind: 'freeText', version: 2, text: 'theirs' };

    assert.equal(o.adopt(refresh), false, 'no proof');
    assert.equal(o.adopt(refresh, {}), false, 'no proof');
    assert.equal(o.adopt(refresh, { text: 'old + typed' }), false, 'dirty');
    assert.deepEqual([o.version, o.text], [1, 'old'], 'nothing moved');

    assert.equal(o.adopt(refresh, { text: 'old' }), true, 'clean: shows the opening\'s text');
    assert.deepEqual([o.version, o.text], [2, 'theirs']);
    assert.equal(o.adopt({ state: 'refresh', version: 3, text: 'three' }, { text: 'three' }), true, 'already shows the text being adopted');
    assert.equal(o.adopt({ state: 'refresh', version: 4, text: 'four' }, { text: 'three + typed', discard: true }), true, 'the user chose to load the stored text');
    assert.deepEqual([o.version, o.text], [4, 'four']);
});

test('N2 (P8): a dirty editor that adopts a conflict it was shown without discarding keeps its base — its save is still a conflict', async () => {
    const w = world({ text: 'old', version: 1 });
    const o = (await w.runtime.readCell(A)).opening;
    w.write('theirs');
    const conflict = await o.save('mine');
    assert.equal(conflict.reason, 'conflict');
    assert.equal(o.adopt({ version: conflict.server.version, text: conflict.server.text }, { text: 'mine' }), false);
    assert.equal((await o.save('mine')).reason, 'conflict');
    assert.equal(w.server.text, 'theirs');
    // Discard: the user drops "mine" and loads the server text.
    assert.equal(o.adopt({ version: conflict.server.version, text: conflict.server.text }, { discard: true }), true);
    assert.deepEqual([o.version, o.text], [2, 'theirs']);
});

// ---- N2: the holder's re-read -------------------------------------------------------------------------------------------------

/** The registered editor of the anchor, holding an opening. */
async function openHolder(w) {
    const holder = { name: 'freeTextEditor', value: '', isDirty: () => holder.value !== holder.opening.text, saveIfDirty: async () => true, anchor: () => A };
    const cell = await w.runtime.readCell(A, { input: holder });
    holder.opening = cell.opening; holder.value = cell.text;
    assert.equal(w.runtime.guard.register(holder), holder);
    return holder;
}

test("N2 (rr4c): a dirty holder that reads its anchor again is refused ('dirty', no GET, its opening stays current) — the colleague's text is a conflict, not an overwrite", async () => {
    const w = world({ text: 'a1', version: 1 });
    const holder = await openHolder(w);
    holder.value = 'a1 + mine';
    w.write('colleague');                                      // v2
    w.runtime.patcher.onAnnotationChanged(evt(2)); await settle();
    const reads = w.cellReads;

    const again = await w.runtime.readCell(A, { input: holder, text: holder.value });
    assert.equal(again.ok, false);
    assert.equal(again.reason, 'dirty');
    assert.equal(again.opening, undefined);
    assert.equal(w.cellReads, reads, 'no GET');
    assert.equal(holder.opening.isCurrent(), true);
    assert.equal((await w.runtime.readCell(A, { input: holder })).reason, 'dirty', 'no proof is no re-read either');

    const saved = await holder.opening.save(holder.value);
    assert.equal(saved.reason, 'conflict');
    assert.equal(saved.server.text, 'colleague');
    assert.equal(w.server.text, 'colleague', 'nothing was overwritten');
});

test('N2: a clean holder, and a holder whose user discards, read the anchor again and get a new opening', async () => {
    const w = world({ text: 'a1', version: 1 });
    const holder = await openHolder(w);
    w.write('colleague');
    const clean = await w.runtime.readCell(A, { input: holder, text: holder.value });
    assert.deepEqual([clean.ok, clean.version, clean.text], [true, 2, 'colleague']);
    assert.equal(holder.opening.isCurrent(), false);
    holder.opening = clean.opening; holder.value = 'colleague + mine';

    w.write('colleague again');
    const discarded = await w.runtime.readCell(A, { input: holder, text: holder.value, discard: true });
    assert.deepEqual([discarded.ok, discarded.version, discarded.text], [true, 3, 'colleague again']);
});

test("N2: the first open by an input that is not registered yet needs no proof; 'dirty' still carries the unsaved text", async () => {
    const w = world({ text: 'a1', version: 1 });
    await w.runtime.readCell(A);                               // an earlier opening of the anchor exists
    const fresh = { isDirty: () => false, saveIfDirty: async () => true, anchor: () => A };
    assert.equal((await w.runtime.readCell(A, { input: fresh })).ok, true);

    const holder = await openHolder(w);
    w.write('colleague');
    await holder.opening.save('mine');                         // conflict: stands as the anchor's failure
    const refused = await w.runtime.readCell(A, { input: holder, text: 'mine' });
    assert.equal(refused.reason, 'dirty');
    assert.equal(refused.unsaved.text, 'mine');
});
