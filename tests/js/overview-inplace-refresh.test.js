'use strict';
/**
 * OV-02 (behind FF_CALENDAR_ANNOTATIONS): a peer's change refreshes the Overview grid IN PLACE, through CalendarEditGuard - the
 * page never calls location.reload() while an editor or a Quick Entry input holds text, and it does not depend on
 * GET /Api/Calendar/GetOverviewData (the page itself is fetched: it resolves the viewed desk with the tenant resolver).
 *
 * Before: the page's refreshCalendarData() fetched GetOverviewData and then called location.reload() - from the realtime
 * NoteChanged handler directly (handleNoteChanged, bypassing the guard) and from every other event through calendar-realtime.js
 * (onRefresh). An open Free Text editor, notes editor or Quick Entry input was destroyed by it.
 *
 * What runs here is the page's own code, cut out of Pages/Calendar/Overview.cshtml:
 *   - the switch-ON script: the block that starts at the "OV-02" comment inside `@if (modeConfig is not null)`;
 *   - the realtime wiring and the note handler `handleNoteChanged` of the page's main script (unchanged by OV-02);
 *   - for the switch-OFF pins, today's `refreshCalendarData` of the main script, byte for byte (hash) and by behaviour.
 * The REAL calendar-inline-edit.js (triggerCalendarRefresh, the coalescing) and the REAL CalendarEditGuard
 * (calendar-annotations.js createEditGuard) run under them; the page, the network and the clock are fakes.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadCore, makeTimers, deferred, settle, readJs } = require('./helpers');

const OVERVIEW_PAGE = path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'Overview.cshtml');
const PAGE = fs.readFileSync(OVERVIEW_PAGE, 'utf8').replace(/\r\n/g, '\n');

// ---- the page's own source ---------------------------------------------------------------------------------------------

const LEGACY_START = '// Refresh calendar data via AJAX';
const LEGACY_END = '// Update calendar with new filter selections';

/** Today's switch-off refresh function and its handler: "// Refresh calendar data via AJAX" up to the filter section. */
function legacyRefreshSource() {
    const start = PAGE.indexOf(LEGACY_START);
    const end = PAGE.indexOf(LEGACY_END);
    assert.ok(start > 0 && end > start, 'the legacy refresh block of Overview.cshtml was not found');
    // Razor holes of that block (three constants of the request): fill them as the page would.
    return PAGE.slice(start, end)
        .replace("'@Model.StartDate.ToString(\"yyyy-MM-dd\")'", "'2026-01-04'")
        .replace("'@Model.EndDate.ToString(\"yyyy-MM-dd\")'", "'2026-01-10'")
        .replace('@Model.CompanyId;', '7;');
}

function handlerSource() {
    const start = PAGE.indexOf('// Handle real-time note change');
    const end = PAGE.indexOf(LEGACY_END);
    assert.ok(start > 0 && end > start, 'handleNoteChanged was not found');
    return PAGE.slice(start, end);
}

/** The realtime wiring of the main script: from "// Initialize real-time updates" to the legacy refresh block. */
function realtimeSource() {
    const start = PAGE.indexOf('// Initialize real-time updates');
    const end = PAGE.indexOf(LEGACY_START);
    assert.ok(start > 0 && end > start, 'the realtime wiring of Overview.cshtml was not found');
    return PAGE.slice(start, end).replace('companyId: @Model.CompanyId', 'companyId: 7');
}

/** The switch-ON script of OV-02. */
function inPlaceSource() {
    const start = PAGE.indexOf('// OV-02');
    assert.ok(start > 0, 'the OV-02 script of Overview.cshtml was not found');
    const end = PAGE.indexOf('</script>', start);
    assert.ok(end > start, 'the OV-02 script is not closed');
    const source = PAGE.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the OV-02 script must hold no Razor expression (it is plain script)');
    return source;
}

// ---- the fake page -------------------------------------------------------------------------------------------------------

/**
 * One Overview page. `guardOn` installs the real edit guard (the switch-on page); `legacy` runs today's refresh function
 * instead of the OV-02 script. The fake network answers every fetch from `net.respond` (default: an OK page with a grid).
 */
function page(opts) {
    const o = Object.assign({ guardOn: true, legacy: false, quickEntryInput: false }, opts || {});
    const log = { fetches: [], reloads: 0, swaps: 0, events: [], realtime: [] };
    const timers = makeTimers();
    const grid = (id) => ({ id, scrollLeft: 0, scrollTop: 0, querySelector() { return null; }, replaceWith(n) { log.swaps++; state.grid = n; } });
    const state = { grid: grid('g0') };
    const fresh = () => grid('fresh');
    const net = {
        gate: null,
        respond() { return { ok: !net.fail, text: async () => '<html></html>' }; },
        fail: false,
        rejects: false
    };
    const domReady = [];
    const document = {
        addEventListener(type, fn) { if (type === 'DOMContentLoaded') domReady.push(fn); }, querySelectorAll() { return []; },
        documentElement: { lang: 'en', getAttribute() { return null; } },
        activeElement: null, body: {},
        querySelector(sel) {
            if (sel === '.excel-calendar') return state.grid;
            if (sel === '.quick-entry-input') return o.quickEntryInput ? { tagName: 'INPUT' } : null;
            return null;
        },
        dispatchEvent(e) { log.events.push(e.type); }
    };
    const window = { addEventListener() {}, location: { href: 'http://x/Calendar/Overview?ViewMode=week' }, scrollY: 0, scrollTo() {}, console: { warn() {} } };
    const globals = {
        window, document, console: { warn() {}, log() {}, error() {} },
        location: { reload() { log.reloads++; } },
        // what the page hands to the realtime module (calendar-realtime.js is not loaded: only the options matter)
        CalendarRealtime: { initialize(options) { log.realtime.push(options); } },
        fetch(url) {
            log.fetches.push(String(url));
            if (net.rejects) return Promise.reject(new Error('offline'));
            const answer = net.respond(url);
            return net.gate ? net.gate.promise.then(() => answer) : Promise.resolve(answer);
        },
        DOMParser: function () { this.parseFromString = () => ({ querySelector: (s) => (s === '.excel-calendar' ? fresh() : null) }); },
        CustomEvent: function (type, init) { this.type = type; this.detail = init && init.detail; },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, URLSearchParams, navigator: {}
    };
    const context = vm.createContext(globals);
    vm.runInContext(readJs('calendar-inline-edit.js'), context, { filename: 'calendar-inline-edit.js' });
    let guard = null;
    if (o.guardOn) {
        guard = loadCore().createEditGuard({
            refresh() { context.triggerCalendarRefresh(); },
            reload() { log.reloads++; },
            setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, pollMs: 500, replayDelayMs: 300
        });
        window.CalendarEditGuard = guard;
    }
    // The page's main inline script defines the realtime wiring, the legacy function and the handler; the OV-02 script
    // (switch on) redefines the legacy function. Both are classic scripts of one page: the later declaration wins.
    vm.runInContext(realtimeSource() + '\n' + legacyRefreshSource() + '\n' + handlerSource(), context, { filename: 'Overview.cshtml(main)' });
    if (!o.legacy) vm.runInContext(inPlaceSource(), context, { filename: 'Overview.cshtml(OV-02)' });
    // DOMContentLoaded: the page initialises realtime and hands it `onRefresh: refreshCalendarData` - looked up NOW, after both scripts.
    domReady.forEach((fn) => fn());
    return { context, window, log, state, net, timers, guard };
}

function input(s) { return { isDirty() { return !!s.dirty; }, isComposing() { return !!s.composing; } }; }

// ---- switch ON ----------------------------------------------------------------------------------------------------------------

test('on: a NoteChanged event swaps the grid in place - one fetch of the page itself, no reload, no GetOverviewData', async () => {
    const p = page();
    p.context.handleNoteChanged({});
    await settle();
    assert.equal(p.log.swaps, 1, 'the grid was swapped in place');
    assert.equal(p.log.reloads, 0, 'no location.reload()');
    assert.equal(p.log.fetches.length, 1);
    assert.equal(p.log.fetches[0], 'http://x/Calendar/Overview?ViewMode=week', 'the page itself (all state is in its query string)');
    assert.ok(!p.log.fetches.some((u) => /GetOverviewData/.test(u)), 'the refresh must not call GetOverviewData');
    assert.ok(p.log.events.includes('calendar:grid-refreshed'), 'the load-time modules re-bind');
});

test('on: the realtime onRefresh the page registers is the in-place path as well (every event but NoteChanged reaches it)', async () => {
    const p = page();
    assert.equal(p.log.realtime.length, 1, 'the page initialises realtime once');
    const options = p.log.realtime[0];
    assert.equal(options.calendarType, 'overview');
    assert.equal(typeof options.handlers.onNoteChanged, 'function');
    // calendar-realtime.js calls this for window focus, tab visibility, polling and every event without a handler.
    await options.onRefresh();
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
    assert.ok(!p.log.fetches.some((u) => /GetOverviewData/.test(u)));
});

test('on: a dirty editor / Quick Entry input - events fetch nothing, swap nothing, reload nothing', async () => {
    const p = page();
    const state = { dirty: true };
    p.guard.register(input(state));
    for (let i = 0; i < 4; i++) p.context.handleNoteChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 0, 'nothing is fetched while the input holds text');
    assert.equal(p.log.swaps, 0);
    assert.equal(p.log.reloads, 0, 'zero reloads while dirty');
    assert.equal(p.guard.hasDeferred(), true, 'the refresh is remembered');
});

test('on: the realtime onRefresh while an input is dirty - nothing fetched, nothing reloaded', async () => {
    const p = page();
    p.guard.register(input({ dirty: true }));
    await p.log.realtime[0].onRefresh();
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.reloads, 0);
});

test('on: after the input closes the deferred refresh runs once, in place, and the page is never reloaded', async () => {
    const p = page();
    const entry = p.guard.register(input({ dirty: true }));
    for (let i = 0; i < 4; i++) p.context.handleNoteChanged({});
    await settle();
    p.guard.unregister(entry);
    p.timers.advance(300);
    await settle();
    assert.equal(p.log.fetches.length, 1, 'four events while typing replay as ONE refresh');
    assert.equal(p.log.swaps, 1, 'the peer\'s change is on the grid without a reload');
    assert.equal(p.log.reloads, 0);
    assert.equal(p.guard.hasDeferred(), false);
});

test('on: an IME composition (empty value) defers too', async () => {
    const p = page();
    p.guard.register(input({ dirty: false, composing: true }));
    p.context.handleNoteChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.reloads, 0);
});

test('on: the user starts typing while the fetch is in flight - the fetched grid is dropped, nothing reloads', async () => {
    const p = page();
    p.net.gate = deferred();
    const state = { dirty: false };
    p.guard.register(input(state));
    p.context.handleNoteChanged({});
    await settle();
    state.dirty = true;
    p.net.gate.resolve();
    await settle();
    assert.equal(p.log.swaps, 0, 'no swap over the typed text');
    assert.equal(p.log.reloads, 0);
});

test('on: sad path - the fetch fails while the user types: no reload; with nothing dirty the old reload fallback stays', async () => {
    const typing = page();
    typing.net.gate = deferred();
    const state = { dirty: false };
    typing.guard.register(input(state));
    typing.context.handleNoteChanged({});
    await settle();
    state.dirty = true;
    typing.net.fail = true;
    typing.net.gate.resolve();
    await settle();
    assert.equal(typing.log.reloads, 0, 'a failed fetch never reloads over typed text');

    const idle = page();
    idle.net.fail = true;
    idle.context.handleNoteChanged({});
    await settle();
    assert.equal(idle.log.reloads, 1, 'nothing dirty: the reload fallback of today');

    const offline = page();
    offline.net.rejects = true;
    offline.context.handleNoteChanged({});
    await settle();
    assert.equal(offline.log.reloads, 1);
});

test('on: repeated events coalesce - one in flight plus one trailing', async () => {
    const p = page();
    p.net.gate = deferred();
    for (let i = 0; i < 6; i++) p.context.handleNoteChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 1, 'one request in flight');
    p.net.gate.resolve();
    await settle(6);
    assert.equal(p.log.fetches.length, 2, 'exactly one trailing refresh');
    assert.equal(p.log.swaps, 2);
    assert.equal(p.log.reloads, 0);
});

test('on: an open but empty Quick Entry input does not block (nothing to lose); a Quick Entry input with text does', async () => {
    const p = page({ quickEntryInput: true });
    const state = { dirty: false };
    p.guard.register(input(state));       // what calendar-quick-entry.js registers: dirty = non-empty value
    p.context.handleNoteChanged({});
    await settle();
    assert.equal(p.log.swaps, 1, 'an empty input: the refresh runs (calendar-quick-entry.js closes the input whose cell is gone)');
    state.dirty = true;
    p.context.handleNoteChanged({});
    await settle();
    assert.equal(p.log.swaps, 1, 'with text typed: nothing more');
    assert.equal(p.log.reloads, 0);
});

test('on: the legacy note modal (outside the grid) is not what the guard waits for - but the swap never touches it either', () => {
    // The modal #noteModal sits beside the grid, not inside .excel-calendar: the swap replaces the grid node only.
    const modal = PAGE.indexOf('id="noteModal"');
    const grid = PAGE.indexOf('ExcelCalendarTable');
    assert.ok(modal > 0 && grid > 0 && modal > grid, 'the modal follows the grid component in the page, it is not part of it');
    assert.ok(!/replaceWith|outerHTML|innerHTML/.test(inPlaceSource()), 'the OV-02 script itself swaps nothing: the shared in-place path does, on the grid only');
});

// ---- switch OFF: today's code, unchanged ------------------------------------------------------------------------------------------

test('off: today\'s refresh block is byte-for-byte unchanged (hash of "// Refresh calendar data via AJAX" ... the filter section)', () => {
    const start = PAGE.indexOf(LEGACY_START);
    const end = PAGE.indexOf(LEGACY_END);
    const hash = crypto.createHash('sha256').update(PAGE.slice(start, end)).digest('hex');
    assert.equal(hash, '4c29df0b6820b0ce3f7e17716d1f3b0c2f39f0fe1df22278afed0f8f95917c28');
});

test('off: the realtime wiring is unchanged (onRefresh: refreshCalendarData, onNoteChanged: handleNoteChanged)', () => {
    assert.ok(PAGE.includes('onRefresh: refreshCalendarData,'));
    assert.ok(PAGE.includes('onNoteChanged: handleNoteChanged'));
});

test('off: no OV-02 script outside the switch - it sits inside `@if (modeConfig is not null)`', () => {
    const at = PAGE.indexOf('// OV-02');
    assert.ok(at > 0);
    const before = PAGE.slice(0, at);
    const gate = before.lastIndexOf('@if (modeConfig is not null)');
    assert.ok(gate > 0, 'the OV-02 script is inside an `@if (modeConfig is not null)` block');
    assert.ok(gate > before.lastIndexOf('@section Scripts'), 'in the page\'s Scripts section');
    assert.equal(PAGE.split('// OV-02').length - 1, 1, 'one OV-02 script');
});

test('off: with the switch off a NoteChanged event runs today\'s path - GetOverviewData, then location.reload()', async () => {
    const p = page({ guardOn: false, legacy: true });
    p.net.respond = () => ({ ok: true, json: async () => ({ success: true }), text: async () => '' });
    p.context.handleNoteChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 1);
    assert.match(p.log.fetches[0], /\/Api\/Calendar\/GetOverviewData\?companyId=7&startDate=2026-01-04&endDate=2026-01-10/);
    assert.equal(p.log.reloads, 1, 'today: a full reload');
    assert.equal(p.log.swaps, 0);
});

test('off: with the switch off the realtime onRefresh is today\'s function (GetOverviewData, then a reload)', async () => {
    const p = page({ guardOn: false, legacy: true });
    p.net.respond = () => ({ ok: true, json: async () => ({ success: true }), text: async () => '' });
    await p.log.realtime[0].onRefresh();
    assert.equal(p.log.fetches.length, 1);
    assert.match(p.log.fetches[0], /GetOverviewData/);
    assert.equal(p.log.reloads, 1);
    assert.equal(p.log.swaps, 0);
});
