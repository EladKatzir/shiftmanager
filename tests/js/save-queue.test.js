'use strict';
// UI-03a: the per-anchor save queue (one in flight per anchor, baseVersion chained from the previous response,
// failure hand-back, in-flight hold of the tab's own events, own-echo filter).
const test = require('node:test');
const assert = require('node:assert/strict');
const { loadCore, deferred, settle } = require('./helpers');

const A = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 };
const B = { scope: 'shifts:1:2', kind: 'person', date: '2026-01-05', target: 31 };

/**
 * A stand-in for POST FreeText with the real optimistic-concurrency rule: a save whose baseVersion is not the stored
 * version answers 409 with the server's text; otherwise the version grows by one. Each call can be held open.
 */
function fakeServer(core, options) {
    const opts = options || {};
    const rows = new Map();          // anchorKey -> { text, version }
    const calls = [];
    const gates = [];                // when manual: one deferred per call, in call order
    function answer(anchor, text, baseVersion) {
        const key = core.anchorKey(anchor);
        const row = rows.get(key) || { text: '', version: 0 };
        if (baseVersion !== row.version) {
            return { status: 409, body: { server: { text: row.text, version: row.version, updatedByName: 'Dana', updatedAt: 't' } } };
        }
        if (row.text === text) return { status: 200, body: { noChange: true } };
        rows.set(key, { text, version: row.version + 1 });
        return { status: 200, body: { version: row.version + 1, savedAt: 't' } };
    }
    function post(anchor, text, baseVersion) {
        const call = { anchor, text, baseVersion };
        calls.push(call);
        if (!opts.manual) return Promise.resolve(answer(anchor, text, baseVersion));
        const gate = deferred();
        gates.push(gate);
        return gate.promise.then((override) => override || answer(anchor, text, baseVersion));
    }
    return {
        post, calls, rows,
        release(index, override) { gates[index].resolve(override); },
        fail(index, error) { gates[index].reject(error || new Error('offline')); },
        write(anchor, text) {   // another user's save
            const key = core.anchorKey(anchor);
            const row = rows.get(key) || { text: '', version: 0 };
            rows.set(key, { text, version: row.version + 1 });
            return row.version + 1;
        }
    };
}

function setup(options) {
    const core = loadCore();
    const server = fakeServer(core, options);
    const events = { saved: [], failed: [], released: [] };
    const queue = core.createSaveQueue({
        post: server.post,
        onSaved(anchor, result) { events.saved.push({ anchor, result }); },
        onSaveFailed(anchor, failure) { events.failed.push({ anchor, failure }); },
        onEventsReleased(list) { events.released.push(...list); }
    });
    return { core, server, events, queue };
}

function freeTextEvent(core, anchor, version) {
    return { key: core.anchorKey(anchor), kind: 'freeText', version };
}

test('a save posts the editor base and resolves with the new version', async () => {
    const { queue, server, events } = setup();
    const result = await queue.enqueueSave(A, 'Dana until 12:00', { baseVersion: 0 });
    assert.deepEqual(server.calls, [{ anchor: A, text: 'Dana until 12:00', baseVersion: 0 }]);
    assert.equal(result.ok, true);
    assert.equal(result.version, 1);
    assert.equal(queue.lastSavedVersion(A), 1);
    assert.equal(events.saved.length, 1);
    assert.equal(events.failed.length, 0);
});

test('only one save per anchor is in flight; the next waits for the response', async () => {
    const { queue, server } = setup({ manual: true });
    queue.enqueueSave(A, 'one', { baseVersion: 0 });
    queue.enqueueSave(A, 'two', { baseVersion: 0 });
    await settle();
    assert.equal(server.calls.length, 1, 'the second save is not sent while the first is in flight');
    assert.equal(queue.isBusy(A), true);
    server.release(0);
    await settle();
    assert.equal(server.calls.length, 2);
    server.release(1);
    await settle();
    assert.equal(queue.isBusy(A), false);
});

test('two saves queued on one anchor never conflict: the second takes its base from the first response', async () => {
    const { queue, server, events } = setup({ manual: true });
    const first = queue.enqueueSave(A, 'one', { baseVersion: 0 });
    const second = queue.enqueueSave(A, 'two', { baseVersion: 0 });   // the editor's base is stale by now
    await settle();
    server.release(0);
    await settle();
    server.release(1);
    const results = await Promise.all([first, second]);
    assert.deepEqual(server.calls.map((c) => c.baseVersion), [0, 1], 'base chained from the previous response');
    assert.deepEqual(results.map((r) => r.ok), [true, true], 'no 409 against the tab\'s own earlier save');
    assert.equal(results[1].version, 2);
    assert.equal(events.failed.length, 0);
    assert.equal(server.rows.get(setup().core.anchorKey(A)).text, 'two');
});

test('three saves on one anchor chain one after another', async () => {
    const { queue, server } = setup();
    const results = await Promise.all([
        queue.enqueueSave(A, 'a', { baseVersion: 0 }),
        queue.enqueueSave(A, 'ab', { baseVersion: 0 }),
        queue.enqueueSave(A, 'abc', { baseVersion: 0 })
    ]);
    assert.deepEqual(server.calls.map((c) => c.baseVersion), [0, 1, 2]);
    assert.deepEqual(results.map((r) => r.version), [1, 2, 3]);
});

test('a later save from a reopened editor with a stale base still uses the tab\'s last saved version', async () => {
    const { queue, server } = setup();
    await queue.enqueueSave(A, 'one', { baseVersion: 0 });
    const again = await queue.enqueueSave(A, 'two', { baseVersion: 0 });   // the grid was not patched yet when it reopened
    assert.equal(again.ok, true);
    assert.deepEqual(server.calls.map((c) => c.baseVersion), [0, 1]);
});

test('an editor base newer than the tab\'s last save wins (someone else saved in between and the editor read it)', async () => {
    const { queue, server } = setup();
    await queue.enqueueSave(A, 'one', { baseVersion: 0 });
    const theirs = server.write(A, 'theirs');
    const result = await queue.enqueueSave(A, 'merged', { baseVersion: theirs });
    assert.equal(result.ok, true);
    assert.equal(server.calls[1].baseVersion, 2);
});

test('someone else\'s save in between is a real conflict (the queue never invents a base)', async () => {
    const { queue, server, events } = setup();
    await queue.enqueueSave(A, 'one', { baseVersion: 0 });
    server.write(A, 'theirs');
    const result = await queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    assert.equal(result.ok, false);
    assert.equal(result.reason, 'conflict');
    assert.equal(result.server.text, 'theirs');
    assert.equal(events.failed.length, 1);
});

test('noChange keeps the chain base', async () => {
    const { queue, server } = setup();
    await queue.enqueueSave(A, 'same', { baseVersion: 0 });
    const noChange = await queue.enqueueSave(A, 'same', { baseVersion: 1 });
    assert.equal(noChange.ok, true);
    assert.equal(noChange.noChange, true);
    await queue.enqueueSave(A, 'other', { baseVersion: 1 });
    assert.deepEqual(server.calls.map((c) => c.baseVersion), [1 - 1, 1, 1]);
    assert.equal(queue.lastSavedVersion(A), 2);
});

test('a 409 hands the anchor back with the local text while a later anchor\'s save proceeds', async () => {
    const { queue, server, events, core } = setup({ manual: true });
    server.rows.set(core.anchorKey(A), { text: 'theirs', version: 4 });
    const first = queue.enqueueSave(A, 'mine', { baseVersion: 3 });
    const other = queue.enqueueSave(B, 'next cell', { baseVersion: 0 });
    await settle();
    assert.equal(server.calls.length, 2, 'different anchors do not wait for each other');
    server.release(1);
    const otherResult = await other;
    assert.equal(otherResult.ok, true, 'the later anchor saved while the first is still in flight');
    server.release(0);
    const result = await first;
    assert.equal(result.ok, false);
    assert.equal(result.reason, 'conflict');
    assert.equal(result.status, 409);
    assert.deepEqual(events.failed.length, 1);
    const failure = events.failed[0];
    assert.deepEqual(failure.anchor, A);
    assert.equal(failure.failure.text, 'mine', 'the local text comes back');
    assert.equal(failure.failure.baseVersion, 3);
    assert.equal(failure.failure.server.version, 4);
    assert.equal(failure.failure.server.text, 'theirs');
    assert.equal(queue.failures().length, 1);
    assert.equal(queue.failures()[0].text, 'mine');
});

for (const [status, reason] of [[400, 'invalid'], [401, 'unauthorized'], [403, 'forbidden'], [404, 'notFound'], [500, 'server'], [503, 'server']]) {
    test('HTTP ' + status + ' hands the anchor back as "' + reason + '" and the other anchor still saves', async () => {
        const { queue, server, events } = setup({ manual: true });
        const first = queue.enqueueSave(A, 'mine', { baseVersion: 0 });
        const other = queue.enqueueSave(B, 'other', { baseVersion: 0 });
        await settle();
        server.release(0, { status, body: status === 400 ? { error: 'ANNOTATION_DATE_OUT_OF_RANGE', message: 'm' } : null });
        server.release(1);
        const [a, b] = await Promise.all([first, other]);
        assert.equal(a.ok, false);
        assert.equal(a.reason, reason);
        assert.equal(a.status, status);
        assert.equal(b.ok, true);
        assert.equal(events.failed[0].failure.text, 'mine');
        if (status === 400) assert.equal(a.error, 'ANNOTATION_DATE_OUT_OF_RANGE');
    });
}

test('a network failure hands the anchor back and the other anchor still saves', async () => {
    const { queue, server, events } = setup({ manual: true });
    const first = queue.enqueueSave(A, 'mine', { baseVersion: 0 });
    const other = queue.enqueueSave(B, 'other', { baseVersion: 0 });
    await settle();
    server.fail(0);
    server.release(1);
    const [a, b] = await Promise.all([first, other]);
    assert.equal(a.ok, false);
    assert.equal(a.reason, 'network');
    assert.equal(b.ok, true);
    assert.equal(events.failed.length, 1);
    assert.equal(events.failed[0].failure.text, 'mine');
});

test('a transport that throws synchronously is a network failure, not an exception', async () => {
    const core = loadCore();
    const failed = [];
    const queue = core.createSaveQueue({ post() { throw new Error('boom'); }, onSaveFailed(a, f) { failed.push(f); } });
    const result = await queue.enqueueSave(A, 'x', { baseVersion: 0 });
    assert.equal(result.reason, 'network');
    assert.equal(failed.length, 1);
});

test('a 200 that is not the endpoint\'s answer (a login page) is a failure, never a silent success', async () => {
    const { queue, server } = setup({ manual: true });
    const first = queue.enqueueSave(A, 'mine', { baseVersion: 0 });
    await settle();
    server.release(0, { status: 200, body: null });
    const result = await first;
    assert.equal(result.ok, false);
    assert.equal(result.reason, 'server');
});

test('a failure takes the saves queued behind it on the same anchor with it, and hands back the newest text once', async () => {
    const { queue, server, events } = setup({ manual: true });
    const first = queue.enqueueSave(A, 'a', { baseVersion: 0 });
    const second = queue.enqueueSave(A, 'ab', { baseVersion: 0 });
    const third = queue.enqueueSave(A, 'abc', { baseVersion: 0 });
    await settle();
    server.release(0, { status: 500, body: null });
    const results = await Promise.all([first, second, third]);
    assert.equal(server.calls.length, 1, 'nothing more is sent for that anchor');
    assert.deepEqual(results.map((r) => r.reason), ['server', 'superseded', 'superseded']);
    assert.equal(events.failed.length, 1, 'one hand-back');
    assert.equal(events.failed[0].failure.text, 'abc', 'with the newest text the user typed');
    assert.equal(queue.isBusy(A), false);
});

test('saving the anchor again clears its failure; the retry uses the base the editor gives', async () => {
    const { queue, server, core } = setup();
    server.rows.set(core.anchorKey(A), { text: 'theirs', version: 4 });
    const conflict = await queue.enqueueSave(A, 'mine', { baseVersion: 3 });
    assert.equal(queue.failures().length, 1);
    const retry = await queue.enqueueSave(A, 'mine', { baseVersion: conflict.server.version });   // "Keep mine"
    assert.equal(retry.ok, true);
    assert.equal(retry.version, 5);
    assert.equal(queue.failures().length, 0);
});

test('clearFailure drops a failure the user discarded', async () => {
    const { queue, server, core } = setup();
    server.rows.set(core.anchorKey(A), { text: 'theirs', version: 4 });
    await queue.enqueueSave(A, 'mine', { baseVersion: 3 });
    assert.equal(queue.clearFailure(A), true);
    assert.equal(queue.failures().length, 0);
    assert.equal(await queue.whenIdle(), true);
});

test('own echo during an in-flight save is held and then dropped, never "changed elsewhere"', async () => {
    const { queue, server, events, core } = setup({ manual: true });
    const save = queue.enqueueSave(A, 'mine', { baseVersion: 0 });
    await settle();
    // The server publishes the event before it answers the POST.
    assert.equal(queue.offerEvent(freeTextEvent(core, A, 1)), 'held');
    assert.equal(events.released.length, 0);
    server.release(0);
    await save;
    await settle();
    assert.equal(events.released.length, 0, 'the held event was the tab\'s own echo');
});

test('an event that arrives after the response with a version the tab saved is its own echo', async () => {
    const { queue, core } = setup();
    await queue.enqueueSave(A, 'mine', { baseVersion: 0 });
    assert.equal(queue.offerEvent(freeTextEvent(core, A, 1)), 'echo');
});

test('a newer version is never an echo, whoever wrote it (the same user\'s other tab must update)', async () => {
    const { queue, core } = setup();
    await queue.enqueueSave(A, 'mine', { baseVersion: 0 });
    assert.equal(queue.offerEvent(freeTextEvent(core, A, 2)), 'pass');
    assert.equal(queue.offerEvent(freeTextEvent(core, B, 1)), 'pass', 'an anchor this tab never saved');
});

test('someone else\'s event held during an in-flight save is released when the save resolves', async () => {
    const { queue, server, events, core } = setup({ manual: true });
    server.rows.set(core.anchorKey(A), { text: 'theirs', version: 1 });
    const save = queue.enqueueSave(A, 'mine', { baseVersion: 0 });
    await settle();
    const theirs = freeTextEvent(core, A, 1);
    assert.equal(queue.offerEvent(theirs), 'held');
    server.release(0);
    const result = await save;
    await settle();
    assert.equal(result.reason, 'conflict');
    assert.deepEqual(events.released, [theirs], 'evaluated after the save: not this tab\'s version, so it is delivered');
});

test('events held behind a chain are judged against each response in turn', async () => {
    const { queue, server, events, core } = setup({ manual: true });
    const first = queue.enqueueSave(A, 'one', { baseVersion: 0 });
    const second = queue.enqueueSave(A, 'two', { baseVersion: 0 });
    await settle();
    assert.equal(queue.offerEvent(freeTextEvent(core, A, 1)), 'held');
    server.release(0);
    await first;
    await settle();
    assert.equal(queue.offerEvent(freeTextEvent(core, A, 2)), 'held', 'the second save is in flight now');
    server.release(1);
    await second;
    await settle();
    assert.equal(events.released.length, 0, 'both were own echoes');
});

test('note events are not versioned like Free Text: they pass even while a save is in flight', async () => {
    const { queue, core } = setup({ manual: true });
    queue.enqueueSave(A, 'mine', { baseVersion: 0 });
    await settle();
    assert.equal(queue.offerEvent({ key: core.anchorKey(A), kind: 'note', version: 1 }), 'pass');
});

test('whenIdle waits for every in-flight save and resolves true when all saved', async () => {
    const { queue, server } = setup({ manual: true });
    queue.enqueueSave(A, 'a', { baseVersion: 0 });
    queue.enqueueSave(A, 'ab', { baseVersion: 0 });
    queue.enqueueSave(B, 'b', { baseVersion: 0 });
    let idle = null;
    queue.whenIdle().then((v) => { idle = v; });
    await settle();
    assert.equal(idle, null);
    server.release(0); server.release(1);
    await settle();
    assert.equal(idle, null, 'the chained save on the first anchor is still to come');
    server.release(2);
    await settle();
    assert.equal(idle, true);
});

test('whenIdle resolves false when any queued save fails', async () => {
    const { queue, server } = setup({ manual: true });
    queue.enqueueSave(A, 'a', { baseVersion: 0 });
    queue.enqueueSave(B, 'b', { baseVersion: 0 });
    const idle = queue.whenIdle();
    await settle();
    server.release(0);
    server.release(1, { status: 500, body: null });
    assert.equal(await idle, false);
    assert.equal(await queue.whenIdle(), false, 'and stays false until the failure is retried or discarded');
});

test('whenIdle on an empty queue is true', async () => {
    const { queue } = setup();
    assert.equal(await queue.whenIdle(), true);
});

test('a hook that throws does not break the queue', async () => {
    const core = loadCore();
    const queue = core.createSaveQueue({
        post: async () => ({ status: 200, body: { version: 1, savedAt: 't' } }),
        onSaved() { throw new Error('boom'); }
    });
    const result = await queue.enqueueSave(A, 'x', { baseVersion: 0 });
    assert.equal(result.ok, true);
    assert.equal(queue.isBusy(A), false);
});

test('guard.saveAll with the real queue: false when a queued save fails, true after the retry', async () => {
    const { queue, server, core } = setup({ manual: true });
    const guard = core.createEditGuard({ queue, refresh() {}, reload() {}, navigateTo() {} });
    queue.enqueueSave(A, 'mine', { baseVersion: 0 });
    const all = guard.saveAll();
    await settle();
    server.release(0, { status: 503, body: null });
    assert.equal(await all, false);
    const retry = queue.enqueueSave(A, 'mine', { baseVersion: 0 });
    const again = guard.saveAll();
    await settle();
    server.release(1);
    assert.equal((await retry).ok, true);
    assert.equal(await again, true);
});
