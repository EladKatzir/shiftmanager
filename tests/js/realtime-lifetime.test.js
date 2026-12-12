'use strict';
// UI-03a: realtime lifetime. calendar-realtime.js chooses at load, from <html data-calendar-modes>, between `pagehide`
// (switch on, so "Stay on page" keeps realtime alive) and today's `beforeunload` (switch off) for dispose, and gains
// resume() for a back-forward-cache restore. The real file runs in a vm sandbox with a fake SignalR.
const test = require('node:test');
const assert = require('node:assert/strict');
const { runScript, makeTimers, makeEventTarget, settle } = require('./helpers');

function page(modes, options) {
    const opts = options || {};
    const timers = makeTimers();
    const windowTarget = makeEventTarget();
    const documentTarget = makeEventTarget();
    const connections = [];
    const refreshes = { count: 0 };

    function makeConnection() {
        const conn = {
            handlers: {}, invoked: [], started: 0, stopped: 0, callbacks: {},
            on(name, fn) { conn.handlers[name] = fn; },
            onreconnecting(fn) { conn.callbacks.reconnecting = fn; },
            onreconnected(fn) { conn.callbacks.reconnected = fn; },
            onclose(fn) { conn.callbacks.close = fn; },
            start() { conn.started++; return Promise.resolve(); },
            stop() { conn.stopped++; return (opts.slowStop ? opts.slowStop.promise : Promise.resolve()).then(() => { if (conn.callbacks.close) conn.callbacks.close(); }); },
            invoke(method, group) { conn.invoked.push([method, group]); return Promise.resolve(); }
        };
        connections.push(conn);
        return conn;
    }
    function HubConnectionBuilder() {
        this.withUrl = () => this; this.withAutomaticReconnect = () => this; this.configureLogging = () => this;
        this.build = makeConnection;
    }

    const indicator = { style: {}, textContent: '' };
    const document = Object.assign(documentTarget, {
        documentElement: { dir: 'ltr', getAttribute(name) { return name === 'data-calendar-modes' ? modes : null; } },
        visibilityState: 'visible',
        getElementById() { return indicator; },
        createElement() { return { style: {} }; },
        body: { appendChild() {} }
    });
    const window = Object.assign(windowTarget, { quickEntryActive: false });
    const Logger = { log() {}, warn() {}, error() {} };
    const globals = {
        window, document, Logger,
        signalR: { HubConnectionBuilder, LogLevel: { Warning: 1 } },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout,
        setInterval: timers.setInterval, clearInterval: timers.clearInterval,
        Date, Math, Promise, console
    };
    runScript('calendar-realtime.js', globals);
    const rt = window.CalendarRealtime;
    function init() {
        rt.initialize({ calendarType: 'shifts', scope: { moleculeId: 3, jobTypeId: null }, onRefresh: async () => { refreshes.count++; }, handlers: {} });
    }
    return { rt, window, document, windowTarget, documentTarget, timers, connections, refreshes, init };
}

function joins(conn) { return conn.invoked.filter((i) => i[0] === 'JoinCalendarGroup').map((i) => i[1]); }

// ---- which unload event disposes ----------------------------------------------------------------------------------

test('switch off: dispose stays on beforeunload, exactly as today (no pagehide, no pageshow)', () => {
    const p = page(null);
    assert.equal(p.windowTarget.count('beforeunload'), 1);
    assert.equal(p.windowTarget.count('pagehide'), 0);
    assert.equal(p.windowTarget.count('pageshow'), 0);
    assert.equal(p.windowTarget.listeners.find((l) => l.type === 'beforeunload').fn, p.rt.dispose);
});

test('switch off: beforeunload disposes the connection (today\'s behaviour)', async () => {
    const p = page(null);
    p.init();
    await settle();
    p.windowTarget.fire('beforeunload');
    await settle();
    assert.equal(p.connections[0].stopped, 1);
    assert.equal(p.rt.getStatus().currentGroup, null);
});

test('switch on: dispose moves to pagehide, so a cancelled navigation ("Stay") keeps realtime alive', async () => {
    const p = page('on');
    assert.equal(p.windowTarget.count('beforeunload'), 0, 'beforeunload no longer disposes');
    assert.equal(p.windowTarget.count('pagehide'), 1);
    assert.equal(p.windowTarget.count('pageshow'), 1);
    p.init();
    await settle();
    assert.equal(p.rt.getStatus().connectionState, 'connected');
    p.windowTarget.fire('beforeunload', { preventDefault() {} });     // the browser asks; the user chooses Stay
    await settle();
    assert.equal(p.connections[0].stopped, 0);
    assert.equal(p.rt.getStatus().connectionState, 'connected');
    assert.equal(p.rt.getStatus().currentGroup, 'shifts-3-0');
});

test('switch on: pagehide disposes', async () => {
    const p = page('on');
    p.init();
    await settle();
    p.windowTarget.fire('pagehide', { persisted: false });
    await settle();
    assert.equal(p.connections[0].stopped, 1);
    assert.equal(p.rt.getStatus().connectionState, 'disconnected');
});

// ---- resume -------------------------------------------------------------------------------------------------------

test('resume after a back-forward-cache restore reconnects once, rejoins the original group and runs one catch-up refresh', async () => {
    const p = page('on');
    p.init();
    await settle();
    p.windowTarget.fire('pagehide', { persisted: true });
    await settle();
    p.windowTarget.fire('pageshow', { persisted: true });
    await settle();
    assert.equal(p.connections.length, 2, 'one new connection');
    assert.equal(p.connections[1].started, 1);
    assert.deepEqual(joins(p.connections[1]), ['shifts-3-0'], 'the original options are kept');
    assert.equal(p.rt.getStatus().connectionState, 'connected');
    assert.equal(p.rt.getStatus().currentGroup, 'shifts-3-0');
    p.timers.advance(1000);
    await settle();
    assert.equal(p.refreshes.count, 1, 'a catch-up refresh');
});

test('resume adds no duplicate listeners', async () => {
    const p = page('on');
    p.init();
    await settle();
    const before = {
        visibility: p.documentTarget.count('visibilitychange'), focus: p.windowTarget.count('focus'),
        click: p.documentTarget.count('click'), change: p.documentTarget.count('change'), submit: p.documentTarget.count('submit'),
        pagehide: p.windowTarget.count('pagehide'), pageshow: p.windowTarget.count('pageshow')
    };
    for (let i = 0; i < 3; i++) {
        p.windowTarget.fire('pagehide', { persisted: true });
        await settle();
        p.windowTarget.fire('pageshow', { persisted: true });
        await settle();
    }
    const after = {
        visibility: p.documentTarget.count('visibilitychange'), focus: p.windowTarget.count('focus'),
        click: p.documentTarget.count('click'), change: p.documentTarget.count('change'), submit: p.documentTarget.count('submit'),
        pagehide: p.windowTarget.count('pagehide'), pageshow: p.windowTarget.count('pageshow')
    };
    assert.deepEqual(after, before);
    assert.equal(before.visibility, 1);
    assert.equal(before.focus, 1);
});

test('resume is a no-op when realtime was never disposed, and a second resume does nothing more', async () => {
    const p = page('on');
    p.init();
    await settle();
    assert.equal(p.rt.resume(), false);
    assert.equal(p.connections.length, 1);
    p.windowTarget.fire('pagehide', { persisted: true });
    await settle();
    assert.equal(p.rt.resume(), true);
    assert.equal(p.rt.resume(), false, 'already resumed');
    await settle();
    assert.equal(p.connections.length, 2);
});

test('a pageshow that is not a cache restore does not resume', async () => {
    const p = page('on');
    p.init();
    await settle();
    p.windowTarget.fire('pageshow', { persisted: false });
    await settle();
    assert.equal(p.connections.length, 1);
});

test('resume before initialize does nothing (a page that never started realtime)', () => {
    const p = page('on');
    assert.equal(p.rt.resume(), false);
    assert.equal(p.connections.length, 0);
});

test('resume while the old connection is still stopping: the late dispose tail and the old close event do not touch the new connection', async () => {
    const { deferred } = require('./helpers');
    const slowStop = deferred();
    const p = page('on', { slowStop });
    p.init();
    await settle();
    p.windowTarget.fire('pagehide', { persisted: true });      // dispose awaits stop() ... the page is frozen here
    await settle();
    p.windowTarget.fire('pageshow', { persisted: true });      // restored: resume runs first
    await settle();
    assert.equal(p.rt.getStatus().connectionState, 'connected');
    slowStop.resolve();                                        // now the old stop() finishes and its close event fires
    await settle();
    assert.equal(p.rt.getStatus().connectionState, 'connected', 'not knocked back to disconnected');
    assert.equal(p.rt.getStatus().currentGroup, 'shifts-3-0', 'the group was not cleared by the old dispose');
    assert.equal(p.connections.length, 2, 'no reconnect storm');
    assert.equal(p.connections[1].started, 1);
});

test('after resume the periodic and visibility machinery works again (refresh on a realtime event)', async () => {
    const p = page('on');
    p.init();
    await settle();
    p.windowTarget.fire('pagehide', { persisted: true });
    await settle();
    p.windowTarget.fire('pageshow', { persisted: true });
    await settle();
    p.timers.advance(1000);
    await settle();
    const base = p.refreshes.count;
    p.connections[1].handlers.AssignmentChanged({});
    p.timers.advance(1000);
    await settle();
    assert.equal(p.refreshes.count, base + 1, 'shadow refresh is not stuck in a pending state left by dispose');
});

// ---- guarded refresh (switch on) ----------------------------------------------------------------------------------

test('switch on: a shadow refresh is deferred through CalendarEditGuard while an input is dirty, and replayed by the guard', async () => {
    const p = page('on');
    const deferredRunners = [];
    const state = { dirty: true };
    p.window.CalendarEditGuard = { shouldDeferRefresh: () => state.dirty, deferRefresh: (runner) => { deferredRunners.push(runner); return true; } };
    p.init();
    await settle();
    p.rt.refresh();
    p.timers.advance(1000);
    await settle();
    assert.equal(p.refreshes.count, 0, 'the page refresh callback did not run');
    assert.equal(deferredRunners.length, 1);
    state.dirty = false;
    deferredRunners[0]();                                       // the guard replays it after the input closes
    p.timers.advance(1000);
    await settle();
    assert.equal(p.refreshes.count, 1);
});

test('switch off: the guard is never consulted', async () => {
    const p = page(null);
    let asked = 0;
    p.window.CalendarEditGuard = { shouldDeferRefresh: () => { asked++; return true; }, deferRefresh: () => true };
    p.init();
    await settle();
    p.rt.refresh();
    p.timers.advance(1000);
    await settle();
    assert.equal(asked, 0);
    assert.equal(p.refreshes.count, 1);
});
