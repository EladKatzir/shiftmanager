'use strict';
// UI-03a: CalendarEditGuard state machine (registry of open inputs, deferral, replay, saveAll, navigate).
const test = require('node:test');
const assert = require('node:assert/strict');
const { loadCore, makeTimers, deferred, settle } = require('./helpers');

function setup(extra) {
    const core = loadCore();
    const timers = makeTimers();
    const calls = { refresh: 0, reload: 0, navigated: [] };
    const guard = core.createEditGuard(Object.assign({
        refresh() { calls.refresh++; },
        reload() { calls.reload++; },
        navigateTo(url) { calls.navigated.push(url); },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, pollMs: 500, replayDelayMs: 300
    }, extra || {}));
    return { core, timers, calls, guard };
}

function input(state) {
    return { isDirty() { return !!state.dirty; }, isComposing() { return !!state.composing; } };
}

test('shouldDeferRefresh is false with nothing registered', () => {
    const { guard } = setup();
    assert.equal(guard.shouldDeferRefresh(), false);
});

test('a clean open input never blocks live updates', () => {
    const { guard } = setup();
    guard.register(input({ dirty: false }));
    assert.equal(guard.shouldDeferRefresh(), false);
});

test('shouldDeferRefresh is true only while a registered input is dirty or composing', () => {
    const { guard } = setup();
    const state = { dirty: false, composing: false };
    const entry = guard.register(input(state));
    assert.equal(guard.shouldDeferRefresh(), false);
    state.dirty = true;
    assert.equal(guard.shouldDeferRefresh(), true);
    state.dirty = false; state.composing = true;
    assert.equal(guard.shouldDeferRefresh(), true, 'an IME composition defers even with an empty value');
    state.composing = false;
    assert.equal(guard.shouldDeferRefresh(), false);
    state.dirty = true;
    guard.unregister(entry);
    assert.equal(guard.shouldDeferRefresh(), false, 'an unregistered input no longer counts');
});

test('register is idempotent and unregister of an unknown input is harmless', () => {
    const { guard } = setup();
    const entry = input({ dirty: true });
    guard.register(entry); guard.register(entry);
    assert.equal(guard.inputs().length, 1);
    guard.unregister({});
    guard.unregister(entry);
    assert.equal(guard.inputs().length, 0);
});

test('an input whose isDirty throws does not starve refreshes', () => {
    const { guard } = setup();
    guard.register({ isDirty() { throw new Error('boom'); } });
    assert.equal(guard.shouldDeferRefresh(), false);
});

test('a refresh asked for while nothing is dirty runs at once (deferral never starves)', () => {
    const { guard, calls } = setup();
    guard.register(input({ dirty: false }));
    assert.equal(guard.deferRefresh(), false, 'not deferred');
    assert.equal(calls.refresh, 1);
    assert.equal(guard.hasDeferred(), false);
});

test('deferred refreshes replay exactly once after close', () => {
    const { guard, calls, timers } = setup();
    const entry = guard.register(input({ dirty: true }));
    assert.equal(guard.deferRefresh(), true);
    guard.deferRefresh(); guard.deferRefresh();
    assert.equal(calls.refresh, 0, 'nothing runs while dirty');
    assert.equal(guard.flushDeferred(), false, 'flushing while dirty replays nothing');
    assert.equal(calls.refresh, 0);
    guard.unregister(entry);
    timers.advance(300);
    assert.equal(calls.refresh, 1, 'three deferred refreshes replay as one');
    assert.equal(guard.flushDeferred(), false);
    timers.advance(5000);
    assert.equal(calls.refresh, 1, 'and never again');
    assert.equal(timers.count(), 0);
});

test('the replay after close is never in the same tick as the close (Quick Entry sends its POST right after closing)', () => {
    const { guard, calls, timers } = setup();
    const entry = guard.register(input({ dirty: true }));
    guard.deferRefresh(); guard.reload();
    guard.unregister(entry);
    assert.deepEqual([calls.refresh, calls.reload], [0, 0], 'nothing yet');
    timers.advance(299);
    assert.deepEqual([calls.refresh, calls.reload], [0, 0]);
    timers.advance(1);
    assert.equal(calls.reload, 1);
});

test('an input opened and dirtied right after the close keeps the refresh deferred', () => {
    const { guard, calls, timers } = setup();
    const first = guard.register(input({ dirty: true }));
    guard.deferRefresh();
    guard.unregister(first);
    const second = guard.register(input({ dirty: true }));      // Tab to the next cell, typing at once
    timers.advance(3000);
    assert.equal(calls.refresh, 0);
    guard.unregister(second);
    timers.advance(300);
    assert.equal(calls.refresh, 1);
});

test('an explicit flushDeferred replays at once when nothing is dirty', () => {
    const { guard, calls } = setup();
    const state = { dirty: true };
    guard.register(input(state));
    guard.deferRefresh();
    state.dirty = false;
    assert.equal(guard.flushDeferred(), true);
    assert.equal(calls.refresh, 1);
});

test('a deferred refresh replays when the input turns clean without closing', () => {
    const { guard, calls, timers } = setup();
    const state = { dirty: true };
    guard.register(input(state));
    guard.deferRefresh();
    timers.advance(2000);
    assert.equal(calls.refresh, 0, 'still dirty: still deferred');
    state.dirty = false;
    timers.advance(500);
    assert.equal(calls.refresh, 1, 'the watch replays it within one poll interval');
    timers.advance(5000);
    assert.equal(calls.refresh, 1);
    assert.equal(timers.count(), 0, 'the watch stops once nothing is deferred');
});

test('no timer runs while nothing is deferred', () => {
    const { guard, timers } = setup();
    guard.register(input({ dirty: true }));
    assert.equal(timers.count(), 0);
});

test('a reload asked for while dirty is deferred and replayed once after close', () => {
    const { guard, calls, timers } = setup();
    const entry = guard.register(input({ dirty: true }));
    assert.equal(guard.reload(), false, 'not reloaded now');
    guard.reload();
    assert.equal(calls.reload, 0);
    guard.unregister(entry);
    timers.advance(300);
    assert.equal(calls.reload, 1);
    timers.advance(5000);
    assert.equal(calls.reload, 1);
});

test('a reload asked for while nothing is dirty happens at once', () => {
    const { guard, calls } = setup();
    assert.equal(guard.reload(), true);
    assert.equal(calls.reload, 1);
});

test('a deferred reload supersedes deferred refreshes', () => {
    const { guard, calls, timers } = setup();
    const entry = guard.register(input({ dirty: true }));
    guard.deferRefresh(); guard.reload(); guard.deferRefresh();
    guard.unregister(entry);
    timers.advance(300);
    assert.deepEqual([calls.reload, calls.refresh], [1, 0]);
});

test('a custom refresh runner is replayed once, beside the default one', () => {
    const { guard, calls, timers } = setup();
    const entry = guard.register(input({ dirty: true }));
    let custom = 0;
    const runner = () => { custom++; };
    guard.deferRefresh(runner); guard.deferRefresh(runner); guard.deferRefresh();
    guard.unregister(entry);
    timers.advance(300);
    assert.deepEqual([custom, calls.refresh], [1, 1]);
});

test('a runner that throws does not stop the others', () => {
    const { guard, calls, timers } = setup();
    const entry = guard.register(input({ dirty: true }));
    guard.deferRefresh(() => { throw new Error('boom'); });
    guard.deferRefresh();
    guard.unregister(entry);
    timers.advance(300);
    assert.equal(calls.refresh, 1);
});

test('saveAll resolves true with nothing registered', async () => {
    const { guard } = setup();
    assert.equal(await guard.saveAll(), true);
});

test('saveAll asks every registered input to save and resolves true when all do', async () => {
    const { guard } = setup();
    const seen = [];
    guard.register({ isDirty: () => true, saveIfDirty: async () => { seen.push('a'); return true; } });
    guard.register({ isDirty: () => true, saveIfDirty: () => { seen.push('b'); return true; } });
    guard.register({ isDirty: () => true });   // Quick Entry: no save of its own
    assert.equal(await guard.saveAll(), true);
    assert.deepEqual(seen.sort(), ['a', 'b']);
});

test('saveAll resolves false when an input refuses, rejects or throws', async () => {
    for (const bad of [async () => false, async () => { throw new Error('x'); }, () => { throw new Error('y'); }]) {
        const { guard } = setup();
        guard.register({ isDirty: () => true, saveIfDirty: async () => true });
        guard.register({ isDirty: () => true, saveIfDirty: bad });
        assert.equal(await guard.saveAll(), false);
    }
});

test('saveAll waits for the save queue and resolves false when any queued save fails', async () => {
    const idle = deferred();
    const { guard } = setup({ queue: { whenIdle: () => idle.promise } });
    let done = null;
    guard.saveAll().then((v) => { done = v; });
    await settle();
    assert.equal(done, null, 'still waiting for the queue');
    idle.resolve(false);
    await settle();
    assert.equal(done, false);
});

test('saveAll resolves true when the queue drains clean', async () => {
    const { guard } = setup({ queue: { whenIdle: async () => true } });
    assert.equal(await guard.saveAll(), true);
});

test('navigate awaits saveAll before navigating', async () => {
    const save = deferred();
    const { guard, calls } = setup();
    guard.register({ isDirty: () => true, saveIfDirty: () => save.promise });
    let result = null;
    guard.navigate('/Calendar/Shifts?Start=2026-01-01').then((v) => { result = v; });
    await settle();
    assert.deepEqual(calls.navigated, [], 'no navigation while the save is pending');
    save.resolve(true);
    await settle();
    assert.deepEqual(calls.navigated, ['/Calendar/Shifts?Start=2026-01-01']);
    assert.equal(result, true);
});

test('navigate runs a function target after the save', async () => {
    const { guard, calls } = setup();
    let ran = 0;
    assert.equal(await guard.navigate(() => { ran++; }), true);
    assert.equal(ran, 1);
    assert.deepEqual(calls.navigated, []);
});

test('navigate does not navigate when a save fails', async () => {
    const { guard, calls } = setup();
    guard.register({ isDirty: () => true, saveIfDirty: async () => false });
    let ran = 0;
    assert.equal(await guard.navigate('/x'), false);
    assert.equal(await guard.navigate(() => { ran++; }), false);
    assert.deepEqual(calls.navigated, []);
    assert.equal(ran, 0);
});

test('hasUnsavedWork counts only inputs that can save (Quick Entry never warns on unload)', () => {
    const { guard } = setup();
    guard.register({ isDirty: () => true });
    assert.equal(guard.hasUnsavedWork(), false);
    guard.register({ isDirty: () => true, saveIfDirty: async () => true });
    assert.equal(guard.hasUnsavedWork(), true);
});

test('hasUnsavedWork is true while the queue is busy or holds a failed save', () => {
    let busy = true, failures = [];
    const { guard } = setup({ queue: { whenIdle: async () => true, isBusy: () => busy, failures: () => failures } });
    assert.equal(guard.hasUnsavedWork(), true);
    busy = false;
    assert.equal(guard.hasUnsavedWork(), false);
    failures = [{}];
    assert.equal(guard.hasUnsavedWork(), true);
});

test('inputsFor finds the open inputs of an anchor (object or function anchor)', () => {
    const { guard, core } = setup();
    const a = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 };
    const one = guard.register({ isDirty: () => false, anchor: a });
    const two = guard.register({ isDirty: () => false, anchor: () => Object.assign({}, a) });
    guard.register({ isDirty: () => false, anchor: () => null });
    guard.register({ isDirty: () => false });
    assert.deepEqual(guard.inputsFor(core.anchorKey(a)), [one, two]);
});

test('onChange tells a listener when the registry changes', () => {
    const { guard } = setup();
    let n = 0;
    guard.onChange(() => { n++; });
    const entry = guard.register(input({ dirty: false }));
    guard.unregister(entry);
    assert.equal(n, 2);
});
