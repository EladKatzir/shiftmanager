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
const { loadCore, runScript, makeTimers, makeEventTarget, settle } = require('./helpers');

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

/** The handler in a sandbox; `guardOn` installs the real edit guard whose reload() counts into `log.reloads`. */
function shiftsPage(guardOn) {
    const log = { reloads: 0 };
    const timers = makeTimers();
    const window = {};
    const context = vm.createContext({ window, location: { reload() { log.reloads++; } }, console });
    let guard = null;
    if (guardOn) {
        guard = loadCore().createEditGuard({
            refresh() {}, reload() { log.reloads++; },
            setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, pollMs: 500, replayDelayMs: 300
        });
        window.CalendarEditGuard = guard;
    }
    vm.runInContext(handlerSource(), context, { filename: 'Shifts.cshtml(handleTabsChanged)' });
    return { call: (evt) => context.handleTabsChanged(evt), log, guard, timers };
}

function input(state) { return { isDirty() { return !!state.dirty; }, isComposing() { return false; } }; }

test('the Shifts page registers handleTabsChanged as onTabsChanged', () => {
    assert.ok(PAGE.includes('onTabsChanged: handleTabsChanged'));
});

test('switch off (no edit guard): the tab strip is refreshed by a page reload - today\'s path', () => {
    const p = shiftsPage(false);
    p.call({ changeType: 'created' });
    assert.equal(p.log.reloads, 1);
});

test('switch on, nothing being typed: one reload through the guard', () => {
    const p = shiftsPage(true);
    p.call({ changeType: 'updated' });
    assert.equal(p.log.reloads, 1);
});

test('switch on, a registered input holds text: no reload while typing, ONE reload after the input closes', () => {
    const p = shiftsPage(true);
    const entry = p.guard.register(input({ dirty: true }));
    p.call({ changeType: 'deleted' });
    p.call({ changeType: 'updated' });
    p.timers.advance(2000);
    assert.equal(p.log.reloads, 0, 'the typed text is never thrown away');
    assert.equal(p.guard.hasDeferred(), true, 'the reload is remembered');
    p.guard.unregister(entry);
    p.timers.advance(2000);
    assert.equal(p.log.reloads, 1, 'two events while typing replay as one reload');
});
