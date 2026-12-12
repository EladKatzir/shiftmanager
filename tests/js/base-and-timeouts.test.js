'use strict';
// UI-03a fix round 1 (review I-1 .. I-4, M-2): the hook argument shape, the base version of an anchor whose version the
// page does not know, a remote change to an open anchor (never a version without its text), transport timeouts with an
// unknown outcome, bounded fragment retries, and the unload warning while a save is in flight.
const test = require('node:test');
const assert = require('node:assert/strict');
const { loadCore, makeTimers, deferred, settle } = require('./helpers');

const VIEW = { scopeKey: 'shifts:1:2:t5', calendarKey: 'shifts:1:2', tabId: 5, startDate: '2026-01-04', endDate: '2026-01-10', compact: false };
const A = { scope: VIEW.scopeKey, kind: 'slot', date: '2026-01-05', target: 7 };
const NEVER = () => new Promise(() => {});

function evt(overrides) {
    return Object.assign({
        scopeKey: VIEW.scopeKey, calendarKey: VIEW.calendarKey, tabId: 5, anchorKind: 'slot', date: '2026-01-05', targetId: 7,
        kind: 'freeText', version: 2, changeType: 'updated'
    }, overrides || {});
}

/**
 * One anchor's server row with the real optimistic-concurrency rule, a runtime on manual timers, and switchable
 * transports: `w.post`, `w.fetchCell`, `w.fetchFragment` can each be replaced by a test (e.g. with NEVER).
 */
function world(row) {
    const core = loadCore();
    const timers = makeTimers();
    const server = { text: row ? row.text : '', version: row ? row.version : 0, exists: !!row };
    const w = { core, timers, server, posts: [], cellReads: 0, fragmentFetches: 0, aborts: 0, navigations: [], cell: { version: null, html: '' } };
    w.answerPost = (anchor, text, baseVersion) => {
        if (baseVersion !== server.version) {
            return { status: 409, body: { server: { text: server.text, version: server.version, updatedByName: 'Dana', updatedAt: 't' } } };
        }
        if (server.text === text) return { status: 200, body: { noChange: true } };
        server.text = text; server.version += 1; server.exists = true;
        return { status: 200, body: { version: server.version, savedAt: 't' } };
    };
    w.post = async (anchor, text, baseVersion) => w.answerPost(anchor, text, baseVersion);
    w.fetchCell = async () => ({
        status: 200,
        body: {
            freeText: server.exists ? { text: server.text, version: server.version, updatedByName: 'Dana', updatedAt: 't' } : null,
            permissions: { canWriteFreeText: true }
        }
    });
    w.fetchFragment = async () => ({ version: server.version, html: 'v' + server.version, indicators: [] });
    w.write = (text) => { server.text = text; server.version += 1; server.exists = true; return server.version; };   // another user
    w.runtime = core.createRuntime({
        post(anchor, text, baseVersion, signal) { w.posts.push({ text, baseVersion, signal }); return w.post(anchor, text, baseVersion, signal); },
        fetchCell(anchor, signal) { w.cellReads++; return w.fetchCell(anchor, signal); },
        fetchFragment(anchor, view, signal) { w.fragmentFetches++; return w.fetchFragment(anchor, view, signal); },
        dom: {
            cells: () => [w.cell],
            applyTo(cell, fragment) { cell.version = fragment.version; cell.html = fragment.html; },
            applyIndicators() {}
        },
        getView: () => VIEW,
        refreshGrid() {}, refresh() {}, reload() {},
        navigateTo(url) { w.navigations.push(url); },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout,
        createAbort() { return { signal: { aborted: false }, abort() { this.signal.aborted = true; w.aborts++; } }; }
    });
    return w;
}

// ---- I-1: one hook shape -------------------------------------------------------------------------------------------------

test('I-1: onSaveFailed receives (anchor, failure) and onSaved receives (anchor, result): two arguments, like onRemoteChange', async () => {
    const w = world({ text: 'theirs', version: 3 });
    const calls = [];
    w.runtime.setHooks({
        onSaveFailed() { calls.push(['failed', Array.from(arguments)]); },
        onSaved() { calls.push(['saved', Array.from(arguments)]); }
    });
    await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 3 });
    assert.equal(calls.length, 2);
    const [failed, saved] = calls;
    assert.equal(failed[0], 'failed');
    assert.equal(failed[1].length, 2, 'exactly two arguments');
    assert.deepEqual(failed[1][0], A, 'first the anchor');
    assert.equal(failed[1][1].reason, 'conflict', 'then the failure');
    assert.equal(failed[1][1].ok, false);
    assert.deepEqual(failed[1][1].anchor, A, 'which also carries the anchor');
    assert.equal(failed[1][1].text, 'mine');
    assert.deepEqual(failed[1][1].server, { text: 'theirs', version: 3, updatedByName: 'Dana', updatedAt: 't' });
    assert.equal(failed[1][0].reason, undefined, 'the first argument is never the failure');
    assert.equal(saved[1].length, 2);
    assert.deepEqual(saved[1][0], A);
    assert.equal(saved[1][1].version, 4);
});

// ---- I-2: the base of an anchor whose version the page does not know ---------------------------------------------------

test('I-2: readCell returns the text and the version together, also for a cleared cell and for a cell never written', async () => {
    const plain = ({ opening, ...rest }) => rest;          // fix round 4: an editable answer also carries its opening
    const cleared = world({ text: '', version: 4 });
    assert.deepEqual(plain(await cleared.runtime.readCell(A)), { ok: true, text: '', version: 4, updatedByName: 'Dana', updatedAt: 't', canWrite: true, unsaved: null });
    const never = world(null);
    assert.deepEqual(plain(await never.runtime.readCell(A)), { ok: true, text: '', version: 0, updatedByName: null, updatedAt: null, canWrite: true, unsaved: null });
    const written = world({ text: 'a long text the preview would clamp', version: 9 });
    const cell = await written.runtime.readCell(A);
    assert.equal(cell.text, 'a long text the preview would clamp');
    assert.equal(cell.version, 9);
});

test('I-2: readCell never rejects: 404, 403, a network error and an answer that is not the endpoint\'s are failures', async () => {
    const w = world(null);
    w.fetchCell = async () => ({ status: 404, body: null });
    assert.deepEqual(await w.runtime.readCell(A), { ok: false, reason: 'notFound', status: 404, unsaved: null });
    w.fetchCell = async () => ({ status: 403, body: null });
    assert.equal((await w.runtime.readCell(A)).reason, 'forbidden');
    w.fetchCell = async () => { throw new Error('offline'); };
    assert.equal((await w.runtime.readCell(A)).reason, 'network');
    w.fetchCell = () => { throw new Error('sync'); };
    assert.equal((await w.runtime.readCell(A)).reason, 'network');
    w.fetchCell = async () => ({ status: 200, body: null });            // a login page
    assert.equal((await w.runtime.readCell(A)).reason, 'server');
    w.fetchCell = async () => ({ status: 200, body: { freeText: { text: 'x' } } });   // no version
    assert.equal((await w.runtime.readCell(A)).reason, 'server');
});

test('I-2: a save without a known base is refused, never sent with 0', async () => {
    const w = world({ text: '', version: 4 });
    const failedHook = [];
    w.runtime.setHooks({ onSaveFailed: (anchor, failure) => failedHook.push(failure) });
    for (const options of [undefined, {}, { baseVersion: null }, { baseVersion: undefined }, { baseVersion: NaN }, { baseVersion: -1 }, { baseVersion: 1.5 }, { baseVersion: '4' }]) {
        const result = await w.runtime.queue.enqueueSave(A, 'mine', options);
        assert.equal(result.ok, false);
        assert.equal(result.reason, 'baseUnknown');
        assert.equal(result.text, 'mine');
        assert.deepEqual(result.anchor, A);
    }
    assert.equal(w.posts.length, 0, 'nothing was sent');
    assert.equal(w.runtime.queue.failures().length, 0, 'nothing was attempted: no hand-back is pending');
    assert.deepEqual(failedHook, [], 'the caller already holds the text');
    assert.equal(await w.runtime.guard.saveAll(), true);
});

test('I-2: an explicit 0 is a known base (a cell never written)', async () => {
    const w = world(null);
    const result = await w.runtime.queue.enqueueSave(A, 'first', { baseVersion: 0 });
    assert.equal(result.ok, true);
    assert.equal(w.posts[0].baseVersion, 0);
});

test('I-2: the first save into a cleared cell uses the version read from GET Cell and does not conflict', async () => {
    const w = world({ text: '', version: 4 });           // cleared by someone: no container in the grid, stored version 4
    const cell = await w.runtime.readCell(A);
    const result = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: cell.version });
    assert.equal(result.ok, true);
    assert.equal(result.version, 5);
    assert.deepEqual(w.posts.map((p) => p.baseVersion), [4]);
});

// ---- I-3: a remote change to an OPEN anchor ----------------------------------------------------------------------------

test('I-3: foreign save while open and dirty: no version and no text are handed over, and the next local save is a real 409', async () => {
    const w = world({ text: 'opened', version: 1 });
    const remote = [];
    const editor = { isDirty: () => true, anchor: () => A, onRemoteChange: (anchor, state) => remote.push({ anchor, state }) };
    w.runtime.guard.register(editor);
    const theirs = w.write('their full text');
    w.runtime.patcher.onAnnotationChanged(evt({ version: theirs }));
    await settle();
    assert.equal(remote.length, 1);
    assert.deepEqual(remote[0].anchor, A);
    assert.equal(remote[0].state.state, 'changedElsewhere');
    assert.equal('version' in remote[0].state, false, 'nothing to adopt');
    assert.equal('text' in remote[0].state, false);
    assert.equal(w.cellReads, 0, 'a dirty editor is not refreshed');

    const result = await w.runtime.queue.enqueueSave(A, 'my text', { baseVersion: 1 });   // the base the editor opened with
    assert.deepEqual(w.posts.map((p) => p.baseVersion), [1], 'the old base is sent');
    assert.equal(result.ok, false);
    assert.equal(result.reason, 'conflict');
    assert.equal(result.server.text, 'their full text');
    assert.equal(w.server.text, 'their full text', 'never a silent overwrite');
});

test('I-3: foreign save while open and clean: the editor receives the version and the FULL text together, read from GET Cell', async () => {
    const w = world({ text: 'opened', version: 1 });
    const gate = deferred();
    w.fetchCell = () => gate.promise;
    const remote = [];
    w.runtime.guard.register({ isDirty: () => false, anchor: A, onRemoteChange: (anchor, state) => remote.push(state) });
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    await settle();
    assert.deepEqual(remote, [], 'nothing is handed over before the text is read');
    assert.equal(w.cellReads, 1);
    gate.resolve({ status: 200, body: { freeText: { text: 'their full text, longer than any preview', version: 2, updatedByName: 'Dana', updatedAt: 't' }, permissions: { canWriteFreeText: true } } });
    await settle();
    assert.equal(remote.length, 1);
    assert.equal(remote[0].state, 'refresh');
    assert.equal(remote[0].kind, 'freeText');
    assert.equal(remote[0].ownLevel, true);
    assert.equal(remote[0].dirty, false);
    assert.equal(remote[0].version, 2);
    assert.equal(remote[0].text, 'their full text, longer than any preview');
});

test('I-3: the version handed over is the one read with the text, not the event\'s', async () => {
    const w = world({ text: 'opened', version: 1 });
    const remote = [];
    w.runtime.guard.register({ isDirty: () => false, anchor: A, onRemoteChange: (anchor, state) => remote.push(state) });
    w.write('second'); w.write('third');                         // two foreign saves; only the first event has arrived
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    await settle();
    assert.deepEqual([remote[0].version, remote[0].text], [3, 'third']);
});

test('I-3: the editor turned dirty while the text was being read: nothing is handed over ("changedElsewhere")', async () => {
    const w = world({ text: 'opened', version: 1 });
    const gate = deferred();
    w.fetchCell = () => gate.promise;
    let dirty = false;
    const remote = [];
    w.runtime.guard.register({ isDirty: () => dirty, anchor: A, onRemoteChange: (anchor, state) => remote.push(state) });
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    await settle();
    dirty = true;
    gate.resolve({ status: 200, body: { freeText: { text: 'theirs', version: 2 }, permissions: {} } });
    await settle();
    assert.equal(remote.length, 1);
    assert.equal(remote[0].state, 'changedElsewhere');
    assert.equal(remote[0].dirty, true);
    assert.equal('version' in remote[0], false);
    assert.equal('text' in remote[0], false);
});

test('I-3: the read failed: nothing is handed over, so the editor keeps its old base and a save conflicts honestly', async () => {
    const w = world({ text: 'opened', version: 1 });
    w.fetchCell = async () => { throw new Error('offline'); };
    const remote = [];
    w.runtime.guard.register({ isDirty: () => false, anchor: A, onRemoteChange: (anchor, state) => remote.push(state) });
    w.write('theirs');
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    await settle();
    assert.equal(remote.length, 1);
    assert.equal(remote[0].state, 'changedElsewhere');
    assert.equal('version' in remote[0], false);
    assert.equal((await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 })).reason, 'conflict');
});

test('I-3: an editor that closed while the text was being read is not called', async () => {
    const w = world({ text: 'opened', version: 1 });
    const gate = deferred();
    w.fetchCell = () => gate.promise;
    const remote = [];
    const editor = { isDirty: () => false, anchor: A, onRemoteChange: (anchor, state) => remote.push(state) };
    w.runtime.guard.register(editor);
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    await settle();
    w.runtime.guard.unregister(editor);
    gate.resolve({ status: 200, body: { freeText: { text: 'theirs', version: 2 }, permissions: {} } });
    await settle();
    assert.deepEqual(remote, []);
});

test('I-3: a note event or an inherited-level event carries no version and no text, and reads nothing', async () => {
    const w = world({ text: 'opened', version: 1 });
    const remote = [];
    w.runtime.guard.register({ isDirty: () => false, anchor: A, onRemoteChange: (anchor, state) => remote.push(state) });
    w.runtime.patcher.onAnnotationChanged(evt({ kind: 'note', version: 1, changeType: 'created' }));
    w.runtime.patcher.onAnnotationChanged(evt({ scopeKey: 'shifts:1:2', tabId: null, version: 8 }));
    await settle();
    assert.deepEqual(remote.map((s) => [s.state, s.kind, s.ownLevel, 'version' in s, 'text' in s]),
        [['refresh', 'note', true, false, false], ['refresh', 'freeText', false, false, false]]);
    assert.equal(w.cellReads, 0);
});

// ---- I-4: timeouts -------------------------------------------------------------------------------------------------------

test('I-4: a POST that never answers is handed back after 20 s with an unknown outcome; saveAll and navigate settle', async () => {
    const w = world({ text: 'opened', version: 1 });
    w.post = NEVER;
    const handedBack = [];
    w.runtime.setHooks({ onSaveFailed: (anchor, failure) => handedBack.push(failure) });
    const first = w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    const second = w.runtime.queue.enqueueSave(A, 'mine, longer', { baseVersion: 1 });
    let savedAll = 'pending', navigated = 'pending';
    w.runtime.guard.saveAll().then((v) => { savedAll = v; });
    w.runtime.guard.navigate('/Calendar/Chores').then((v) => { navigated = v; });
    await settle();
    w.timers.advance(19999);
    await settle();
    assert.equal(savedAll, 'pending');
    assert.equal(w.aborts, 0);
    w.timers.advance(1);
    const result = await first;
    assert.equal(result.ok, false);
    assert.equal(result.reason, 'timeout');
    assert.equal(result.outcomeUnknown, true);
    assert.equal(w.aborts, 1, 'the request is aborted');
    assert.equal(w.posts[0].signal.aborted, true, 'through the signal the transport was given');
    assert.equal((await second).reason, 'superseded');
    await settle();
    assert.equal(handedBack.length, 1);
    assert.equal(handedBack[0].text, 'mine, longer', 'the newest local text');
    assert.equal(handedBack[0].outcomeUnknown, true);
    assert.equal(savedAll, false);
    assert.equal(navigated, false);
    assert.deepEqual(w.navigations, []);
    assert.equal(w.runtime.queue.isBusy(), false);
    assert.equal(w.posts.length, 1);
});

test('I-4: an answer in time clears its timer', async () => {
    const w = world({ text: 'opened', version: 1 });
    assert.equal((await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 })).ok, true);
    await settle();
    w.timers.advance(60000);
    await settle();
    assert.equal(w.aborts, 0);
    assert.equal(w.runtime.queue.failures().length, 0);
});

test('I-4: a network error is also an unknown outcome', async () => {
    const w = world({ text: 'opened', version: 1 });
    w.post = async () => { throw new Error('connection reset'); };
    const result = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    assert.equal(result.reason, 'network');
    assert.equal(result.outcomeUnknown, true);
});

test('I-4: an HTTP answer is a known outcome', async () => {
    const w = world({ text: 'opened', version: 1 });
    w.post = async () => ({ status: 403, body: null });
    const result = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    assert.equal(result.reason, 'forbidden');
    assert.equal('outcomeUnknown' in result, false);
    w.post = async (anchor, text, base) => w.answerPost(anchor, text, base);
    await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    assert.equal(w.cellReads, 0, 'no re-read is needed');
});

async function timedOutSave(w, text) {
    w.post = NEVER;
    const pending = w.runtime.queue.enqueueSave(A, text, { baseVersion: 1 });
    await settle();
    w.timers.advance(20000);
    assert.equal((await pending).reason, 'timeout');
    w.post = async (anchor, t, base) => w.answerPost(anchor, t, base);
}

test('I-4: after an unknown outcome the next save re-reads the base — the server HAD committed: no conflict with the tab\'s own save', async () => {
    const w = world({ text: 'opened', version: 1 });
    await timedOutSave(w, 'mine');
    w.server.text = 'mine'; w.server.version = 2;             // the request did reach the server
    const retry = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    assert.equal(w.cellReads, 1, 'the base was read again before saving');
    assert.equal(w.posts[1].baseVersion, 2);
    assert.equal(retry.ok, true);
    assert.equal(retry.noChange, true);
    assert.equal(w.runtime.queue.lastSavedVersion(A), 2);
    assert.equal(w.runtime.queue.failures().length, 0);
});

test('I-4: after an unknown outcome — the server had NOT committed: the retry saves on the old base', async () => {
    const w = world({ text: 'opened', version: 1 });
    await timedOutSave(w, 'mine');
    const retry = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    assert.equal(w.cellReads, 1);
    assert.equal(w.posts[1].baseVersion, 1);
    assert.equal(retry.ok, true);
    assert.equal(retry.version, 2);
});

test('I-4: after an unknown outcome — someone else\'s text is there: the retry is a real 409, never an overwrite', async () => {
    const w = world({ text: 'opened', version: 1 });
    await timedOutSave(w, 'mine');
    w.write('theirs');
    const retry = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    assert.equal(w.posts[1].baseVersion, 1);
    assert.equal(retry.reason, 'conflict');
    assert.equal(retry.server.text, 'theirs');
    assert.equal(w.server.text, 'theirs');
});

test('I-4: after an unknown outcome — the re-read fails: nothing is sent, the anchor is handed back again and the next attempt re-reads', async () => {
    const w = world({ text: 'opened', version: 1 });
    await timedOutSave(w, 'mine');
    w.fetchCell = async () => { throw new Error('still offline'); };
    const retry = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    assert.equal(retry.ok, false);
    assert.equal(retry.reason, 'network');
    assert.equal(retry.outcomeUnknown, true);
    assert.equal(w.posts.length, 1, 'only the timed-out request was ever sent');
    w.fetchCell = async () => ({ status: 200, body: { freeText: { text: 'opened', version: 1 }, permissions: {} } });
    assert.equal((await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 })).ok, true);
    assert.equal(w.cellReads, 2);
});

test('I-4: a re-read that never answers times out too (10 s): the save settles', async () => {
    const w = world({ text: 'opened', version: 1 });
    await timedOutSave(w, 'mine');
    w.fetchCell = NEVER;
    const retry = w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    await settle();
    w.timers.advance(10000);
    const result = await retry;
    assert.equal(result.reason, 'timeout');
    assert.equal(w.posts.length, 1);
    assert.equal(await w.runtime.guard.saveAll(), false);
});

test('I-4 / M-5: the late echo of a timed-out save that DID commit is not "changed elsewhere"', async () => {
    const w = world({ text: 'opened', version: 1 });
    await timedOutSave(w, 'mine');
    w.server.text = 'mine'; w.server.version = 2;
    const remote = [];
    w.runtime.guard.register({ isDirty: () => true, anchor: A, onRemoteChange: (anchor, state) => remote.push(state) });   // reopened with the text
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    await settle();
    assert.deepEqual(remote, [], 'recognised as this tab\'s own save');
    assert.equal(w.runtime.queue.lastSavedVersion(A), 2);
});

test('I-4 / M-5: an event after a timed-out save that carries someone else\'s text IS "changed elsewhere"', async () => {
    const w = world({ text: 'opened', version: 1 });
    await timedOutSave(w, 'mine');
    w.write('theirs');
    const remote = [];
    w.runtime.guard.register({ isDirty: () => true, anchor: A, onRemoteChange: (anchor, state) => remote.push(state) });
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    await settle();
    assert.deepEqual(remote.map((s) => s.state), ['changedElsewhere']);
    assert.equal(w.cell.html, 'v2', 'and the cell is patched');
});

test('I-4: a fragment fetch that never answers times out (10 s), is retried twice (after 2 s and 5 s) and then leaves the anchor retryable', async () => {
    const w = world({ text: 'opened', version: 1 });
    w.fetchFragment = NEVER;
    const done = w.runtime.patcher.refreshAnchor(A);
    await settle();
    assert.equal(w.fragmentFetches, 1);
    w.timers.advance(10000); await settle();
    assert.equal(w.fragmentFetches, 1, 'waiting before the first retry');
    w.timers.advance(2000); await settle();
    assert.equal(w.fragmentFetches, 2);
    w.timers.advance(10000); await settle();
    w.timers.advance(5000); await settle();
    assert.equal(w.fragmentFetches, 3);
    w.timers.advance(10000); await settle();
    assert.equal(await done, false, 'gave up: bounded');
    w.timers.advance(600000); await settle();
    assert.equal(w.fragmentFetches, 3, 'no endless retry');
    assert.equal(w.aborts, 3);

    w.fetchFragment = async () => ({ version: 2, html: 'v2', indicators: [] });
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    await settle();
    assert.equal(w.fragmentFetches, 4, 'the next event fetches again');
    assert.equal(w.cell.html, 'v2');
});

test('I-4: a fragment fetch that fails once is retried and patches the cell', async () => {
    const w = world({ text: 'opened', version: 1 });
    let fail = true;
    w.fetchFragment = async () => { if (fail) { fail = false; throw new Error('blip'); } return { version: 1, html: 'patched', indicators: [] }; };
    const done = w.runtime.patcher.refreshAnchor(A);
    await settle();
    assert.equal(w.cell.html, '');
    w.timers.advance(2000);
    assert.equal(await done, true);
    assert.equal(w.cell.html, 'patched');
    assert.equal(w.fragmentFetches, 2);
});

test('I-4: a fragment the server does not give (null: 404 / not viewable) is not retried', async () => {
    const w = world({ text: 'opened', version: 1 });
    w.fetchFragment = async () => null;
    await w.runtime.patcher.refreshAnchor(A);
    w.timers.advance(600000); await settle();
    assert.equal(w.fragmentFetches, 1);
});

// ---- M-2: the unload warning ---------------------------------------------------------------------------------------------

test('M-2: the unload warning is armed while a save is in flight or handed back, even with no editor open', async () => {
    const w = world({ text: 'opened', version: 1 });
    const gate = deferred();
    w.post = () => gate.promise;
    let armed = 0;
    const warning = w.core.createUnloadWarning({
        guard: w.runtime.guard, queue: w.runtime.queue,
        add() { armed++; }, remove() { armed--; }
    });
    assert.equal(armed, 0);
    assert.equal(warning.armed(), false);

    const save = w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });     // the editor has already closed
    await settle();
    assert.equal(armed, 1, 'armed while the save is in flight');
    assert.equal(w.runtime.guard.hasUnsavedWork(), true);

    gate.resolve({ status: 409, body: { server: { text: 'theirs', version: 2 } } });
    await save; await settle();
    assert.equal(armed, 1, 'still armed: the text was handed back and is not saved');

    w.runtime.queue.clearFailure(A);
    assert.equal(armed, 0);

    w.post = async () => ({ status: 200, body: { version: 2, savedAt: 't' } });
    await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    await settle();
    assert.equal(armed, 0, 'a save that succeeded leaves nothing armed');
});

test('M-2: an input that can save arms the warning; a Quick Entry input (no saveIfDirty) never does', () => {
    const w = world(null);
    let armed = 0;
    w.core.createUnloadWarning({ guard: w.runtime.guard, queue: w.runtime.queue, add() { armed++; }, remove() { armed--; } });
    const quickEntry = { isDirty: () => true };
    w.runtime.guard.register(quickEntry);
    assert.equal(armed, 0);
    const editor = { isDirty: () => false, saveIfDirty: async () => true };
    w.runtime.guard.register(editor);
    assert.equal(armed, 1);
    w.runtime.guard.unregister(editor);
    assert.equal(armed, 0);
});
