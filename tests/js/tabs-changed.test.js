'use strict';
/**
 * FX-2 round 2: the calendar tabs admin (Admin > Organization > Tabs) now announces `TabsChanged` to the one Shifts calendar the tab
 * belongs to. The client:
 *   - calendar-realtime.js hands the event to `handlers.onTabsChanged` when the page gave one, and otherwise refreshes the calendar
 *     like every other event (the debounced shadow refresh);
 *   - the Shifts page answers with handleTabsChanged (Pages/Calendar/Shifts.cshtml): a RELOAD, because the tab strip (`.cal-tabs`) sits
 *     OUTSIDE the grid that triggerCalendarRefresh swaps in place. With the annotation switch on the reload goes through
 *     CalendarEditGuard.reload(), which waits for the user to finish typing; with it off it is today's location.reload().
 *
 * The real calendar-realtime.js and the real createEditGuard run here; the page, the hub and the clock are fakes. The page's own
 * handler is cut out of Shifts.cshtml.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadCore, runScript, makeTimers, makeEventTarget, settle, deferred } = require('./helpers');

const PAGE = fs.readFileSync(path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'Shifts.cshtml'), 'utf8').replace(/\r\n/g, '\n');

/** calendar-realtime.js over a fake SignalR; `handlers` are the page's. */
function realtime(handlers) {
    const timers = makeTimers();
    const windowTarget = makeEventTarget();
    const documentTarget = makeEventTarget();
    const connections = [];
    const refreshes = { count: 0 };
    function makeConnection() {
        const conn = {
            handlers: {}, callbacks: {},
            on(name, fn) { conn.handlers[name] = fn; },
            onreconnecting(fn) { conn.callbacks.reconnecting = fn; },
            onreconnected(fn) { conn.callbacks.reconnected = fn; },
            onclose(fn) { conn.callbacks.close = fn; },
            start() { return Promise.resolve(); },
            stop() { return Promise.resolve(); },
            invoke() { return Promise.resolve(); }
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
        documentElement: { dir: 'ltr', getAttribute() { return null; } },
        visibilityState: 'visible',
        getElementById() { return indicator; },
        createElement() { return { style: {} }; },
        body: { appendChild() {} }
    });
    const window = Object.assign(windowTarget, { quickEntryActive: false });
    runScript('calendar-realtime.js', {
        window, document, Logger: { log() {}, warn() {}, error() {} },
        signalR: { HubConnectionBuilder, LogLevel: { Warning: 1 } },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout,
        setInterval: timers.setInterval, clearInterval: timers.clearInterval,
        Date, Math, Promise, console
    });
    window.CalendarRealtime.initialize({
        calendarType: 'shifts', scope: { moleculeId: 3, jobTypeId: 5 },
        onRefresh: async () => { refreshes.count++; }, handlers: handlers || {}
    });
    return { connections, refreshes, timers, window };
}

// ---- calendar-realtime.js ----------------------------------------------------------------------------------------------

test('a TabsChanged event reaches the page\'s onTabsChanged handler with its payload, and runs no shadow refresh of its own', async () => {
    const seen = [];
    const p = realtime({ onTabsChanged: (evt) => seen.push(evt) });
    await settle();
    const evt = { moleculeId: 3, jobTypeId: 5, tabId: 9, changeType: 'created' };
    p.connections[0].handlers.TabsChanged(evt);
    p.timers.advance(5000);
    await settle();
    assert.deepEqual(seen, [evt]);
    assert.equal(p.refreshes.count, 0, 'the page handler decides how to refresh (a reload), not the in-place shadow refresh');
});

test('without an onTabsChanged handler a TabsChanged event falls back to the page\'s normal debounced refresh', async () => {
    const p = realtime({});
    await settle();
    const before = p.refreshes.count;
    p.connections[0].handlers.TabsChanged({ moleculeId: 3, jobTypeId: 5, tabId: 9, changeType: 'deleted' });
    p.connections[0].handlers.TabsChanged({ moleculeId: 3, jobTypeId: 5, tabId: 10, changeType: 'updated' });
    p.timers.advance(5000);
    await settle();
    assert.equal(p.refreshes.count - before, 1, 'two events, one debounced refresh');
});

// ---- the Shifts page ---------------------------------------------------------------------------------------------------

function handlerSource() {
    const start = PAGE.indexOf('function handleTabsChanged');
    assert.ok(start > 0, 'handleTabsChanged was not found in Shifts.cshtml');
    const open = PAGE.indexOf('{', start);
    let depth = 0, end = -1;
    for (let i = open; i < PAGE.length; i++) {
        if (PAGE[i] === '{') depth++;
        else if (PAGE[i] === '}' && --depth === 0) { end = i + 1; break; }
    }
    assert.ok(end > open, 'handleTabsChanged is not closed');
    const source = PAGE.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the handler must hold no Razor expression (it is plain script)');
    return source;
}

/**
 * The handler in a sandbox. `guardOn` installs the real edit guard (the annotation switch on) whose navigate() counts into
 * `log.reloads` through the page's `location.reload`; `queue` is the Free Text save queue the guard waits for; `quickEntryOpen`
 * stands for a `.quick-entry-input` in the DOM (the switch-off Quick Entry has no guard); `visible` is document.visibilityState.
 */
function shiftsPage(guardOn, options) {
    const opts = options || {};
    const log = { reloads: 0 };
    const timers = makeTimers();
    const window = {};
    const documentTarget = makeEventTarget();
    const state = { quickEntryOpen: !!opts.quickEntryOpen, visible: opts.visible !== false };
    const document = documentTarget;
    Object.defineProperty(document, 'visibilityState', { get() { return state.visible ? 'visible' : 'hidden'; } });
    document.querySelector = (selector) => (selector === '.quick-entry-input' && state.quickEntryOpen ? {} : null);
    const context = vm.createContext({
        window, document, location: { reload() { log.reloads++; } }, console,
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, Promise
    });
    let guard = null;
    if (guardOn) {
        guard = loadCore().createEditGuard({
            refresh() {}, reload() { log.reloads++; }, queue: opts.queue,
            setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, pollMs: 500, replayDelayMs: 300
        });
        window.CalendarEditGuard = guard;
    }
    vm.runInContext(handlerSource(), context, { filename: 'Shifts.cshtml(handleTabsChanged)' });
    return {
        call: (evt) => context.handleTabsChanged(evt), log, guard, timers, state,
        show() { state.visible = true; documentTarget.fire('visibilitychange'); },
        hide() { state.visible = false; documentTarget.fire('visibilitychange'); }
    };
}

function input(state) { return { isDirty() { return !!state.dirty; }, isComposing() { return false; } }; }

/** A save queue the test controls: busy until released. */
function saveQueue() {
    const idle = deferred();
    return { whenIdle: () => idle.promise, isBusy: () => true, failures: () => [], release: (ok) => idle.resolve(ok) };
}

test('the Shifts page registers handleTabsChanged as onTabsChanged', () => {
    assert.ok(PAGE.includes('onTabsChanged: handleTabsChanged'));
});

test('switch off (no edit guard), nothing open: the tab strip is refreshed by a page reload - today\'s path', () => {
    const p = shiftsPage(false);
    p.call({ changeType: 'created' });
    assert.equal(p.log.reloads, 1);
});

test('switch on, nothing being typed and the save queue idle: one reload through the guard', async () => {
    const p = shiftsPage(true);
    p.call({ changeType: 'updated' });
    await settle();
    assert.equal(p.log.reloads, 1);
});

test('switch on, a registered input holds text: no reload while typing, ONE reload after the input closes', async () => {
    const p = shiftsPage(true);
    const entry = p.guard.register(input({ dirty: true }));
    p.call({ changeType: 'deleted' });
    p.call({ changeType: 'updated' });
    p.timers.advance(2000);
    await settle();
    assert.equal(p.log.reloads, 0, 'the typed text is never thrown away');
    assert.equal(p.guard.hasDeferred(), true, 'the reload is remembered');
    p.guard.unregister(entry);
    p.timers.advance(2000);
    await settle();
    assert.equal(p.log.reloads, 1, 'two events while typing replay as one reload');
});

// ---- review FX-2 M-1: the save queue, the switch-off Quick Entry input, visibility, coalescing ----------------------------

test('M-1a switch on: a Free Text save still in flight holds the reload until the queue is idle (the save is never cut off)', async () => {
    const queue = saveQueue();
    const p = shiftsPage(true, { queue });
    p.call({ changeType: 'updated' });
    await settle();
    p.timers.advance(5000);
    await settle();
    assert.equal(p.log.reloads, 0, 'the POST is still in flight');
    queue.release(true);
    await settle();
    assert.equal(p.log.reloads, 1, 'reloaded once the queue drained');
});

test('M-1a switch on: a save that failed keeps the page (and the text); a later event tries again', async () => {
    const failing = saveQueue();
    const p = shiftsPage(true, { queue: failing });
    p.call({ changeType: 'updated' });
    failing.release(false);
    await settle();
    assert.equal(p.log.reloads, 0, 'a failed save keeps the page');
    p.guard.setQueue({ whenIdle: () => Promise.resolve(true), isBusy: () => false, failures: () => [] });
    p.call({ changeType: 'deleted' });
    await settle();
    assert.equal(p.log.reloads, 1, 'the retry (a new event) reloads once the queue is healthy');
});

test('M-1b switch off: an open Quick Entry input is not destroyed - the reload waits until it closes, then runs once', () => {
    const p = shiftsPage(false, { quickEntryOpen: true });
    p.call({ changeType: 'created' });
    p.call({ changeType: 'updated' });
    p.timers.advance(10000);
    assert.equal(p.log.reloads, 0, 'the typed text is never thrown away');
    p.state.quickEntryOpen = false;
    p.timers.advance(2000);
    assert.equal(p.log.reloads, 1, 'two events = one reload, right after the input closed');
});

test('M-1c a hidden tab does not reload in the background: it reloads once when the tab becomes visible', async () => {
    for (const guardOn of [false, true]) {
        const p = shiftsPage(guardOn, { visible: false });
        p.call({ changeType: 'created' });
        p.call({ changeType: 'updated' });
        p.timers.advance(5000);
        await settle();
        assert.equal(p.log.reloads, 0, 'hidden (guard ' + guardOn + ')');
        p.show();
        p.timers.advance(2000);
        await settle();
        assert.equal(p.log.reloads, 1, 'visible again (guard ' + guardOn + ')');
    }
});

test('M-1c a burst of events is ONE reload, and nothing else is scheduled after it', async () => {
    for (const guardOn of [false, true]) {
        const p = shiftsPage(guardOn);
        for (let i = 0; i < 5; i++) p.call({ changeType: 'updated' });
        await settle();
        p.timers.advance(5000);
        await settle();
        assert.equal(p.log.reloads, 1, 'guard ' + guardOn);
    }
});
