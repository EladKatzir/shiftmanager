'use strict';
/**
 * FX-2 round 3 (Team realtime): the Team page (/Calendar/Team) joins the live channel `team-{companyId}` and refreshes IN PLACE when an
 * event arrives.
 *   - calendar-realtime.js builds the group name `team-{companyId}` for calendarType 'team' (and still rejects an unknown type);
 *   - the Team page's script (cut out of Pages/Calendar/Team.cshtml, inside `@if (modeConfig is not null)`, the switch) initializes
 *     CalendarRealtime with `onRefresh` = the page's refreshProjection, which is triggerCalendarRefresh (calendar-inline-edit.js)
 *     through CalendarEditGuard: while a registered input holds typed text the refresh is deferred and replayed once, and the page is
 *     NEVER reloaded (no raw location.reload, no handler of its own: every event falls through to onRefresh).
 *   - with no grid on the page (a desk without a molecule / job type) or no desk id, nothing is initialized.
 *   - switch off: none of it exists in the page (the realtime scripts are inside the gate), so the switch-off bytes stay today's.
 *
 * The REAL calendar-realtime.js, calendar-inline-edit.js and createEditGuard run; the page, the hub, the network and the clock are fakes.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadCore, runScript, makeTimers, makeEventTarget, deferred, settle, readJs } = require('./helpers');

const PAGE = fs.readFileSync(path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'Team.cshtml'), 'utf8').replace(/\r\n/g, '\n');

// ---- calendar-realtime.js: the group name ---------------------------------------------------------------------------------------

function realtimeScript() {
    const timers = makeTimers();
    const windowTarget = makeEventTarget();
    const documentTarget = makeEventTarget();
    const connections = [];
    function makeConnection() {
        const conn = {
            handlers: {}, invoked: [], callbacks: {},
            on(name, fn) { conn.handlers[name] = fn; },
            onreconnecting(fn) { conn.callbacks.reconnecting = fn; },
            onreconnected(fn) { conn.callbacks.reconnected = fn; },
            onclose(fn) { conn.callbacks.close = fn; },
            start() { return Promise.resolve(); },
            stop() { return Promise.resolve(); },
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
        documentElement: { dir: 'ltr', getAttribute() { return null; } },
        visibilityState: 'visible', getElementById() { return indicator; }, createElement() { return { style: {} }; }, body: { appendChild() {} }
    });
    const window = Object.assign(windowTarget, { quickEntryActive: false });
    runScript('calendar-realtime.js', {
        window, document, Logger: { log() {}, warn() {}, error() {} },
        signalR: { HubConnectionBuilder, LogLevel: { Warning: 1 } },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, setInterval: timers.setInterval, clearInterval: timers.clearInterval,
        Date, Math, Promise, console
    });
    return { rt: window.CalendarRealtime, connections, timers, window };
}

test("calendarType 'team' joins the group team-{companyId}", async () => {
    const p = realtimeScript();
    p.rt.initialize({ calendarType: 'team', scope: { companyId: 7 }, onRefresh: async () => {}, handlers: {} });
    await settle();
    assert.equal(p.rt.getStatus().currentGroup, 'team-7');
    assert.deepEqual(p.connections[0].invoked.filter((i) => i[0] === 'JoinCalendarGroup'), [['JoinCalendarGroup', 'team-7']]);
});

test('an unknown calendar type is still rejected, and the other four group names are unchanged', async () => {
    const p = realtimeScript();
    assert.throws(() => p.rt.initialize({ calendarType: 'teams', scope: { companyId: 7 }, onRefresh: async () => {} }), /Unknown calendar type/);
    for (const [type, scope, expected] of [
        ['shifts', { moleculeId: 3, jobTypeId: 5 }, 'shifts-3-5'],
        ['chores', { moleculeId: 3 }, 'chores-3'],
        ['oncall', { areaId: 2 }, 'oncall-2'],
        ['overview', { companyId: 9 }, 'overview-9']
    ]) {
        const q = realtimeScript();
        q.rt.initialize({ calendarType: type, scope, onRefresh: async () => {}, handlers: {} });
        assert.equal(q.rt.getStatus().currentGroup, expected, type);
    }
});

test('a Team event without a page handler falls through to the page refresh (no handler of its own is needed)', async () => {
    const p = realtimeScript();
    let refreshes = 0;
    p.rt.initialize({ calendarType: 'team', scope: { companyId: 7 }, onRefresh: async () => { refreshes++; }, handlers: {} });
    await settle();
    for (const name of ['AssignmentChanged', 'NoteChanged', 'ChoreChanged', 'DayNoteChanged']) {
        p.connections[0].handlers[name]({});
        p.timers.advance(5000);
        await settle();
    }
    assert.equal(refreshes, 4, 'each event refreshed the page once (debounced separately here)');
    // The two annotation events are not a refresh: they go to the page's annotation module (which patches the one cell, or the grid for a
    // bulk change), looked up at event time. Without the module they are ignored - nothing reloads.
    const seen = [];
    p.window.CalendarAnnotations = { onAnnotationChanged(e) { seen.push(['one', e]); }, onBulkChanged(e) { seen.push(['bulk', e]); } };
    p.connections[0].handlers.AnnotationChanged({ calendarKey: 'team:7' });
    p.connections[0].handlers.AnnotationsBulkChanged({ calendarKey: 'team:7' });
    assert.deepEqual(seen.map((s) => s[0]), ['one', 'bulk']);
    assert.equal(refreshes, 4);
});

// ---- the Team page's script ------------------------------------------------------------------------------------------------------

/** The TM-01 script of the page (switch on): the projection refresh and, since round 3, the realtime channel. */
function teamScriptSource() {
    const start = PAGE.indexOf('// TM-01');
    assert.ok(start > 0, 'the TM-01 script of Team.cshtml was not found');
    const end = PAGE.indexOf('</script>', start);
    assert.ok(end > start, 'the TM-01 script is not closed');
    const source = PAGE.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the page script must hold no Razor expression (it is plain script; the desk id comes from a config object)');
    return source;
}

function page(opts) {
    const o = Object.assign({ companyId: 7, noGrid: false, guardOn: true }, opts || {});
    const log = { fetches: [], reloads: 0, swaps: 0, initialized: [] };
    const timers = makeTimers();
    const grid = () => ({ scrollLeft: 0, scrollTop: 0, querySelector() { return null; }, replaceWith() { log.swaps++; } });
    const net = { gate: null, fail: false };
    const docListeners = {};
    const document = {
        visibilityState: 'visible',
        addEventListener(type, fn) { (docListeners[type] = docListeners[type] || []).push(fn); },
        querySelectorAll() { return []; },
        documentElement: { lang: 'en', getAttribute() { return null; } },
        activeElement: null, body: {},
        querySelector(sel) { return sel === '.excel-calendar' && !o.noGrid ? grid() : null; },
        dispatchEvent() {}
    };
    const window = {
        addEventListener() {},
        location: { href: 'http://x/Calendar/Team?SelectedCompanyId=7&SelectedJobTypeId=2' },
        scrollY: 0, scrollTo() {}, console: { warn() {} },
        CalendarRealtime: { initialize(options) { log.initialized.push(options); } }
    };
    if (o.companyId !== null) window.CalendarTeamRealtime = { companyId: o.companyId };
    const globals = {
        window, document, console: { warn() {}, log() {}, error() {} },
        location: { reload() { log.reloads++; } },
        fetch(url) {
            log.fetches.push(String(url));
            const answer = { ok: !net.fail, text: async () => '<html></html>' };
            return net.gate ? net.gate.promise.then(() => answer) : Promise.resolve(answer);
        },
        DOMParser: function () { this.parseFromString = () => ({ querySelector: (s) => (s === '.excel-calendar' ? grid() : null) }); },
        CustomEvent: function (type, init) { this.type = type; this.detail = init && init.detail; },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, URLSearchParams, navigator: {}
    };
    const context = vm.createContext(globals);
    vm.runInContext(readJs('calendar-inline-edit.js'), context, { filename: 'calendar-inline-edit.js' });
    let guard = null;
    if (o.guardOn) {
        guard = loadCore().createEditGuard({
            refresh() { context.triggerCalendarRefresh(); }, reload() { log.reloads++; },
            setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, pollMs: 500, replayDelayMs: 300
        });
        window.CalendarEditGuard = guard;
    }
    vm.runInContext(teamScriptSource(), context, { filename: 'Team.cshtml(TM-01)' });
    return {
        log, net, guard, timers, window, docListeners,
        domReady() { (docListeners.DOMContentLoaded || []).forEach((fn) => fn({})); }
    };
}

function input(s) { return { isDirty() { return !!s.dirty; }, isComposing() { return !!s.composing; } }; }

test('on DOMContentLoaded the page initializes the realtime channel of ITS desk: calendarType team, scope.companyId, no handlers of its own', () => {
    const p = page({ companyId: 7 });
    assert.equal(p.log.initialized.length, 0, 'nothing before the DOM is ready (as the Overview and Shifts pages)');
    p.domReady();
    assert.equal(p.log.initialized.length, 1);
    const options = p.log.initialized[0];
    assert.equal(options.calendarType, 'team');
    assert.deepEqual(JSON.parse(JSON.stringify(options.scope)), { companyId: 7 });
    assert.equal(typeof options.onRefresh, 'function');
    assert.ok(!options.handlers || Object.keys(options.handlers).length === 0, 'every event falls through to onRefresh: no handler that could reload');
});

test('an event refreshes the grid IN PLACE through triggerCalendarRefresh - one fetch of the page itself, a swap, never a reload', async () => {
    const p = page();
    p.domReady();
    await p.log.initialized[0].onRefresh();
    await settle();
    assert.equal(p.log.fetches.length, 1);
    assert.equal(p.log.fetches[0], 'http://x/Calendar/Team?SelectedCompanyId=7&SelectedJobTypeId=2');
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
});

test('a Quick Entry input holding text: the refresh fetches nothing, swaps nothing, reloads nothing - and replays once when it closes', async () => {
    const p = page();
    p.domReady();
    const entry = p.guard.register(input({ dirty: true }));
    for (let i = 0; i < 3; i++) await p.log.initialized[0].onRefresh();
    await settle();
    assert.equal(p.log.fetches.length, 0, 'nothing is fetched while the input holds text');
    assert.equal(p.log.swaps, 0);
    assert.equal(p.log.reloads, 0, 'zero reloads while dirty');
    assert.equal(p.guard.hasDeferred(), true);
    p.guard.unregister(entry);
    p.timers.advance(300);
    await settle();
    assert.equal(p.log.fetches.length, 1, 'three events while typing replay as ONE refresh');
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
});

test('the user starts typing while the fetch is in flight - the fetched grid is dropped, nothing reloads', async () => {
    const p = page();
    p.domReady();
    p.net.gate = deferred();
    const state = { dirty: false };
    p.guard.register(input(state));
    const refreshing = p.log.initialized[0].onRefresh();
    await settle();
    state.dirty = true;
    p.net.gate.resolve();
    await refreshing;
    await settle();
    assert.equal(p.log.swaps, 0, 'no swap over the typed text');
    assert.equal(p.log.reloads, 0);
});

test('no grid on the page (a desk without a molecule or job type): nothing is initialized and a refresh reloads nothing', async () => {
    const p = page({ noGrid: true });
    p.domReady();
    assert.equal(p.log.initialized.length, 0, 'no channel for a page with nothing to refresh');
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.reloads, 0);
});

test('no desk id (or none configured): nothing is initialized', () => {
    for (const companyId of [0, null]) {
        const p = page({ companyId });
        p.domReady();
        assert.equal(p.log.initialized.length, 0, 'companyId=' + companyId);
    }
});

test('without the realtime script (not loaded) the page script still works: no DOMContentLoaded listener, no error', () => {
    const p = page();
    assert.ok(p.window.CalendarRealtime, 'precondition');
    delete p.window.CalendarRealtime;
    // a fresh page without CalendarRealtime
    const q = (() => {
        const log = [];
        const doc = { addEventListener(t) { log.push(t); }, querySelector: () => ({}) , visibilityState: 'visible'};
        const win = { addEventListener() {}, CalendarTeamRealtime: { companyId: 7 } };
        const ctx = vm.createContext({ window: win, document: doc, console });
        vm.runInContext(teamScriptSource(), ctx);
        return log;
    })();
    assert.ok(!q.includes('DOMContentLoaded'), 'no listener is registered when CalendarRealtime does not exist');
});

// ---- the page's source -----------------------------------------------------------------------------------------------------------

test('source: the realtime scripts and the desk config are inside `@if (modeConfig is not null)` (the switch) - the switch-off page is today\'s bytes', () => {
    const gate = PAGE.lastIndexOf('@if (modeConfig is not null)\n    {\n        <script');
    assert.ok(gate > 0, 'the gate that holds the TM-01 script');
    assert.ok(gate > PAGE.lastIndexOf('@section Scripts'), 'in the Scripts section');
    for (const needle of ['lib/signalr/signalr.min.js', 'js/calendar-realtime.js', 'CalendarTeamRealtime']) {
        const first = PAGE.indexOf(needle);
        assert.ok(first > gate, needle + ' appears only after the switch gate');
        assert.equal(PAGE.split(needle).length - 1, needle === 'CalendarTeamRealtime' ? 2 : 1, needle + ' occurrences (config + script, or one include)');
    }
});

test('source: the desk id reaches the script through a config object (Razor int), not through script text', () => {
    assert.ok(/window\.CalendarTeamRealtime\s*=\s*\{\s*companyId:\s*@\(Model\.SelectedCompanyId \?\? 0\)\s*\}/.test(PAGE));
});

test('source: the realtime init names no data endpoint and never reloads on its own', () => {
    const source = teamScriptSource();
    assert.ok(!/GetOverviewData|location\.reload|window\.location|replaceWith|innerHTML|fetch\(/.test(source));
    assert.ok(/calendarType:\s*'team'/.test(source));
    assert.ok(/onRefresh:\s*refreshProjection/.test(source), 'the page refresh IS the guarded in-place refresh');
});
