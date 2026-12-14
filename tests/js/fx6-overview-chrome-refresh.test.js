'use strict';
/**
 * FX-6 (OV-02 review M2 / M3): the in-place refresh of the Overview swaps ONLY the grid. The toolbar (date picker, date label,
 * Prev / Next), the desk badge and the mode selector are outside it, so two things could leave them stale under a fresh grid:
 *
 *   M3  another tab switched the desk (the switcher cookie is site-wide): this tab's next refresh fetched the OTHER desk's grid and put it
 *       under this desk's chrome (`#calendarModeSelector[data-scope]` still said the old desk);
 *   M2  a wall screen left open over a week boundary (or past midnight in "Next 7 days"): the grid's date headers moved on, the toolbar
 *       still showed the old range, and Prev / Next stayed relative to the old Start.
 *
 * Before OV-02 a refresh reloaded the whole page, which kept everything consistent. Now the OV-02 script listens to
 * `calendar:grid-refreshed` and, when the fresh grid does not belong to the chrome, reloads the page - through the guard-aware
 * `_calendarReloadFallback` of calendar-inline-edit.js, so nothing is reloaded while text is being typed (the refresh is deferred and the
 * replay checks again).
 *
 * What runs here is the page's OWN OV-02 script, cut out of Pages/Calendar/Overview.cshtml, with the REAL calendar-inline-edit.js and the
 * REAL CalendarEditGuard; the page and the network are fakes (the same approach as overview-inplace-refresh.test.js).
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadCore, makeTimers, settle, readJs } = require('./helpers');

const PAGE = fs.readFileSync(path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'Overview.cshtml'), 'utf8').replace(/\r\n/g, '\n');

/** The switch-ON script of OV-02 (it holds no Razor expression: it is plain script). */
function inPlaceSource() {
    const start = PAGE.indexOf('// OV-02');
    assert.ok(start > 0, 'the OV-02 script of Overview.cshtml was not found');
    const end = PAGE.indexOf('</script>', start);
    assert.ok(end > start, 'the OV-02 script is not closed');
    const source = PAGE.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the OV-02 script must hold no Razor expression');
    return source;
}

/**
 * One Overview page. The chrome says desk `scope` and range start `start`; the NEXT fetched page answers with a grid of `fresh.scope` that
 * starts on `fresh.start` (attributes of the grid are what the script reads; null = the attribute / the header is not there).
 */
function page(opts) {
    const o = Object.assign({ scope: 'overview:1', start: '2026-01-04', chrome: true }, opts || {});
    const log = { reloads: 0, swaps: 0, events: [] };
    const timers = makeTimers();
    const listeners = {};
    const byId = {};
    const attr = (map) => (name) => (Object.prototype.hasOwnProperty.call(map, name) && map[name] !== null ? map[name] : null);
    const grid = (scope, start) => ({
        scrollLeft: 0, scrollTop: 0,
        getAttribute: attr({ 'data-annotation-scope': scope }),
        querySelector(sel) { return sel.indexOf('header-day') >= 0 && start ? { getAttribute: attr({ 'data-date': start }) } : null; },
        replaceWith(n) { log.swaps++; state.grid = n; }
    });
    const state = { grid: grid(o.scope, o.start), next: { scope: o.scope, start: o.start } };
    if (o.chrome) {
        byId.calendarModeSelector = { getAttribute: attr({ 'data-scope': o.scope }) };
        byId.datePickerInput = { value: o.start };
    }
    const document = {
        addEventListener(type, fn) { (listeners[type] = listeners[type] || []).push(fn); },
        getElementById(id) { return byId[id] || null; },
        querySelector(sel) { return sel === '.excel-calendar' ? state.grid : null; },
        querySelectorAll() { return []; },
        activeElement: null, body: {}, documentElement: { lang: 'en', getAttribute() { return null; } },
        dispatchEvent(e) { log.events.push(e.type); (listeners[e.type] || []).forEach((fn) => fn(e)); }
    };
    const window = { addEventListener() {}, location: { href: 'http://x/Calendar/Overview?ViewMode=week' }, scrollY: 0, scrollTo() {}, console: { warn() {} } };
    const globals = {
        window, document, console: { warn() {}, log() {}, error() {} },
        location: { reload() { log.reloads++; } },
        fetch() { return Promise.resolve({ ok: true, text: async () => '<html></html>' }); },
        DOMParser: function () { this.parseFromString = () => ({ querySelector: (s) => (s === '.excel-calendar' ? grid(state.next.scope, state.next.start) : null) }); },
        CustomEvent: function (type, init) { this.type = type; this.detail = init && init.detail; },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, URLSearchParams, navigator: {}
    };
    const context = vm.createContext(globals);
    vm.runInContext(readJs('calendar-inline-edit.js'), context, { filename: 'calendar-inline-edit.js' });
    const guard = loadCore().createEditGuard({
        refresh() { context.triggerCalendarRefresh(); },
        reload() { log.reloads++; },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, pollMs: 500, replayDelayMs: 300
    });
    window.CalendarEditGuard = guard;
    vm.runInContext(inPlaceSource(), context, { filename: 'Overview.cshtml(OV-02)' });
    return { context, log, state, guard, timers, byId, listeners };
}

const input = (s) => ({ isDirty() { return !!s.dirty; }, isComposing() { return false; } });

// ---- M3: the desk ----------------------------------------------------------------------------------------------------------------

test('M3: a refresh that brings another desk\'s grid reloads the page (the chrome is the old desk)', async () => {
    const p = page({ scope: 'overview:1' });
    p.state.next = { scope: 'overview:2', start: '2026-01-04' };
    await p.context.refreshCalendarData();
    await settle();
    assert.equal(p.log.swaps, 1, 'the grid was swapped first (the in-place path is unchanged)');
    assert.equal(p.log.reloads, 1, 'then the page reloads: its desk badge, mode selector and realtime group must follow the grid');
});

test('M3: the same desk reloads nothing', async () => {
    const p = page({ scope: 'overview:1' });
    await p.context.refreshCalendarData();
    await settle();
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
});

// ---- M2: the range ---------------------------------------------------------------------------------------------------------------

test('M2: a refresh whose first date header is not the date picker\'s date reloads the page (the week or the day moved on)', async () => {
    const p = page({ start: '2026-01-04' });
    p.state.next = { scope: 'overview:1', start: '2026-01-11' };
    await p.context.refreshCalendarData();
    await settle();
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 1);
});

test('M2: the same range reloads nothing', async () => {
    const p = page({ start: '2026-01-04' });
    await p.context.refreshCalendarData();
    await settle();
    assert.equal(p.log.reloads, 0);
});

// ---- never a false alarm -----------------------------------------------------------------------------------------------------------

test('a grid without the attributes, or a page without the toolbar, is never "stale" (no reload loop on a partial page)', async () => {
    for (const [name, p, next] of [
        ['grid has no scope and no header date', page(), { scope: null, start: null }],
        ['page has no selector and no picker', page({ chrome: false }), { scope: 'overview:9', start: '2030-01-01' }]
    ]) {
        p.state.next = next;
        await p.context.refreshCalendarData();
        await settle();
        assert.equal(p.log.swaps, 1, name);
        assert.equal(p.log.reloads, 0, name);
    }
});

test('the check runs on the refresh event only - loading the page, or an unrelated event, never reloads', () => {
    const p = page();
    // calendar-inline-edit.js registers its own delegated click handler; the OV-02 script adds exactly one listener, on the refresh event
    assert.deepEqual(Object.keys(p.listeners).sort(), ['calendar:grid-refreshed', 'click']);
    assert.equal(p.listeners['calendar:grid-refreshed'].length, 1);
    assert.equal(p.log.reloads, 0);
});

// ---- typing -----------------------------------------------------------------------------------------------------------------------

test('while text is being typed the reload waits: nothing reloads, the refresh is remembered, and the replay reloads once the input closes', async () => {
    const p = page({ scope: 'overview:1' });
    const typing = { dirty: true };
    const entry = p.guard.register(input(typing));
    // the event arrives with a stale grid while the input is dirty (a swap that completed before the user started typing)
    p.state.next = { scope: 'overview:2', start: '2026-01-04' };
    const stale = { detail: { grid: { getAttribute: (n) => (n === 'data-annotation-scope' ? 'overview:2' : null), querySelector: () => null } }, type: 'calendar:grid-refreshed' };
    p.context.document.dispatchEvent(stale);
    await settle();
    assert.equal(p.log.reloads, 0, 'zero reloads while dirty');
    assert.equal(p.guard.hasDeferred(), true, 'the refresh is remembered');
    p.guard.unregister(entry);
    p.timers.advance(300);
    await settle();
    assert.equal(p.log.reloads, 1, 'the replayed refresh finds the chrome still stale and reloads, once');
});

test('the script is the one the page emits only with the switch on (inside the modeConfig block): the switch-off page is unchanged', () => {
    const at = PAGE.indexOf('// OV-02');
    const before = PAGE.slice(0, at);
    assert.ok(/@if \(modeConfig is not null\)\s*\{\s*<script>\s*$/.test(before), 'the OV-02 script opens inside @if (modeConfig is not null)');
});
