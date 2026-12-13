'use strict';
/**
 * OD-02 (behind FF_CALENDAR_ANNOTATIONS): a peer's duty change refreshes the On-Call grid IN PLACE, through CalendarEditGuard -
 * the page never calls location.reload() while an editor or a Quick Entry input holds text, and it does not depend on
 * GET /Api/Calendar/GetOnCallData (the page itself is fetched: it resolves the viewed area from its own query string).
 *
 * Before: the page's refreshCalendarData() fetched GetOnCallData and then called location.reload() - from the realtime
 * OnCallChanged handler directly (handleOnCallChanged, bypassing the guard) and from every other event through calendar-realtime.js
 * (onRefresh). An open Free Text editor, notes editor or Quick Entry input was destroyed by it.
 *
 * What runs here is the page's own code, cut out of Pages/Calendar/OnCall.cshtml:
 *   - the switch-ON script: the block that starts at the "OD-02" comment inside `@if (modeConfig is not null)`;
 *   - the realtime wiring and the handler `handleOnCallChanged` of the page's main script (unchanged by OD-02);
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

const ONCALL_PAGE = path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'OnCall.cshtml');
const PAGE = fs.readFileSync(ONCALL_PAGE, 'utf8').replace(/\r\n/g, '\n');

// ---- the page's own source ---------------------------------------------------------------------------------------------

const LEGACY_START = '// Refresh calendar data via AJAX';
const LEGACY_END = '// Update calendar with new filter selections';
const AREA_HOLE = '@(Model.AreaId ?? 0)';

/** Fill the Razor holes of a script the page would fill: the viewed area and the request's date range. */
function fill(source, areaId) {
    return source
        .split(AREA_HOLE).join(String(areaId))
        .replace("'@Model.StartDate.ToString(\"yyyy-MM-dd\")'", "'2026-01-04'")
        .replace("'@Model.EndDate.ToString(\"yyyy-MM-dd\")'", "'2026-01-10'");
}

/** Today's switch-off refresh function and its handler: "// Refresh calendar data via AJAX" up to the filter section. */
function legacyRefreshSource(areaId) {
    const start = PAGE.indexOf(LEGACY_START);
    const end = PAGE.indexOf(LEGACY_END);
    assert.ok(start > 0 && end > start, 'the legacy refresh block of OnCall.cshtml was not found');
    return fill(PAGE.slice(start, end), areaId);
}

/** The realtime wiring of the main script: from "// Initialize real-time updates" to the legacy refresh block. */
function realtimeSource(areaId) {
    const start = PAGE.indexOf('// Initialize real-time updates');
    const end = PAGE.indexOf(LEGACY_START);
    assert.ok(start > 0 && end > start, 'the realtime wiring of OnCall.cshtml was not found');
    return fill(PAGE.slice(start, end), areaId);
}

/** The switch-ON script of OD-02 (comment lines included; the one Razor hole is the viewed area). */
function inPlaceRaw() {
    const start = PAGE.indexOf('// OD-02');
    assert.ok(start > 0, 'the OD-02 script of OnCall.cshtml was not found');
    const end = PAGE.indexOf('</script>', start);
    assert.ok(end > start, 'the OD-02 script is not closed');
    return PAGE.slice(start, end);
}

function inPlaceSource(areaId) {
    const raw = inPlaceRaw();
    const source = fill(raw, areaId);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the OD-02 script must hold no Razor expression but the viewed area');
    return source;
}

// ---- the fake page -------------------------------------------------------------------------------------------------------

/**
 * One On-Call page. `guardOn` installs the real edit guard (the switch-on page); `legacy` runs today's refresh function
 * instead of the OD-02 script. `areaId` 0 = no area selected. The fake network answers every fetch from `net.respond`
 * (default: an OK page with a grid).
 */
function page(opts) {
    const o = Object.assign({ guardOn: true, legacy: false, areaId: 5, href: 'http://x/Calendar/OnCall?AreaId=5&ViewMode=week' }, opts || {});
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
        querySelector(sel) { return sel === '.excel-calendar' ? state.grid : null; },
        dispatchEvent(e) { log.events.push(e.type); }
    };
    const window = { addEventListener() {}, location: { href: o.href }, scrollY: 0, scrollTo() {}, console: { warn() {} } };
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
    // The page's main inline script defines the realtime wiring, the legacy function and the handler; the OD-02 script
    // (switch on) redefines the legacy function. Both are classic scripts of one page: the later declaration wins.
    vm.runInContext(realtimeSource(o.areaId) + '\n' + legacyRefreshSource(o.areaId), context, { filename: 'OnCall.cshtml(main)' });
    if (!o.legacy) vm.runInContext(inPlaceSource(o.areaId), context, { filename: 'OnCall.cshtml(OD-02)' });
    // DOMContentLoaded: the page initialises realtime (only with an area) and hands it `onRefresh: refreshCalendarData` -
    // looked up NOW, after both scripts.
    domReady.forEach((fn) => fn());
    return { context, window, log, state, net, timers, guard };
}

function input(s) { return { isDirty() { return !!s.dirty; }, isComposing() { return !!s.composing; } }; }

// ---- switch ON ----------------------------------------------------------------------------------------------------------------

test('on: an OnCallChanged event swaps the grid in place - one fetch of the page itself, no reload, no GetOnCallData', async () => {
    const p = page();
    p.context.handleOnCallChanged({});
    await settle();
    assert.equal(p.log.swaps, 1, 'the grid was swapped in place');
    assert.equal(p.log.reloads, 0, 'no location.reload()');
    assert.equal(p.log.fetches.length, 1);
    assert.equal(p.log.fetches[0], 'http://x/Calendar/OnCall?AreaId=5&ViewMode=week', 'the page itself (all state is in its query string)');
    assert.ok(!p.log.fetches.some((u) => /GetOnCallData/.test(u)), 'the refresh must not call GetOnCallData');
    assert.ok(p.log.events.includes('calendar:grid-refreshed'), 'the load-time modules re-bind');
});

test('on: the realtime onRefresh the page registers is the in-place path as well (every event but OnCallChanged reaches it)', async () => {
    const p = page();
    assert.equal(p.log.realtime.length, 1, 'the page initialises realtime once');
    const options = p.log.realtime[0];
    assert.equal(options.calendarType, 'oncall');
    assert.deepEqual(JSON.parse(JSON.stringify(options.scope)), { areaId: 5 });
    assert.equal(typeof options.handlers.onOnCallChanged, 'function');
    // calendar-realtime.js calls this for window focus, tab visibility, polling and every event without a handler.
    await options.onRefresh();
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
    assert.ok(!p.log.fetches.some((u) => /GetOnCallData/.test(u)));
});

test('on: the handler the page registers for OnCallChanged is the one that refreshes in place', async () => {
    const p = page();
    p.log.realtime[0].handlers.onOnCallChanged({ onDutyId: 9, changeType: 'assigned' });
    await settle();
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
});

test('on: a dirty editor / Quick Entry input - events fetch nothing, swap nothing, reload nothing', async () => {
    const p = page();
    const state = { dirty: true };
    p.guard.register(input(state));
    for (let i = 0; i < 4; i++) p.context.handleOnCallChanged({});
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
    for (let i = 0; i < 4; i++) p.context.handleOnCallChanged({});
    await settle();
    p.guard.unregister(entry);
    p.timers.advance(300);
    await settle();
    assert.equal(p.log.fetches.length, 1, 'four events while typing replay as ONE refresh');
    assert.equal(p.log.swaps, 1, 'the peer\'s duty is on the grid without a reload');
    assert.equal(p.log.reloads, 0);
    assert.equal(p.guard.hasDeferred(), false);
});

test('on: an IME composition (empty value) defers too', async () => {
    const p = page();
    p.guard.register(input({ dirty: false, composing: true }));
    p.context.handleOnCallChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.reloads, 0);
});

test('on: the user starts typing while the fetch is in flight - the fetched grid is dropped, nothing reloads', async () => {
    const p = page();
    p.net.gate = deferred();
    const state = { dirty: false };
    p.guard.register(input(state));
    p.context.handleOnCallChanged({});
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
    typing.context.handleOnCallChanged({});
    await settle();
    state.dirty = true;
    typing.net.fail = true;
    typing.net.gate.resolve();
    await settle();
    assert.equal(typing.log.reloads, 0, 'a failed fetch never reloads over typed text');

    const idle = page();
    idle.net.fail = true;
    idle.context.handleOnCallChanged({});
    await settle();
    assert.equal(idle.log.reloads, 1, 'nothing dirty: the reload fallback of today');

    const offline = page();
    offline.net.rejects = true;
    offline.context.handleOnCallChanged({});
    await settle();
    assert.equal(offline.log.reloads, 1);
});

test('on: repeated events coalesce - one in flight plus one trailing (a rotation run creating many duties)', async () => {
    const p = page();
    p.net.gate = deferred();
    for (let i = 0; i < 30; i++) p.context.handleOnCallChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 1, 'one request in flight');
    p.net.gate.resolve();
    await settle(6);
    assert.equal(p.log.fetches.length, 2, 'exactly one trailing refresh');
    assert.equal(p.log.swaps, 2);
    assert.equal(p.log.reloads, 0);
});

test('on: no area selected - the refresh returns early as today (nothing fetched, nothing reloaded), and realtime is not started', async () => {
    const p = page({ areaId: 0, href: 'http://x/Calendar/OnCall' });
    assert.equal(p.log.realtime.length, 0, 'the page starts realtime only with an area');
    await p.context.refreshCalendarData();
    p.context.handleOnCallChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.swaps, 0);
    assert.equal(p.log.reloads, 0);
});

test('on: in an On-Call draft the page fetched is the viewer\'s own draft page (DraftMode stays in the query string)', async () => {
    const href = 'http://x/Calendar/OnCall?AreaId=5&ViewMode=week&DraftMode=true';
    const p = page({ href });
    p.context.handleOnCallChanged({});
    await settle();
    assert.equal(p.log.fetches[0], href, 'the draft overlay is rendered by the same page for its owner, so it survives the swap');
    assert.equal(p.log.reloads, 0);
});

test('on: the OD-02 script swaps nothing itself and never reloads - the shared in-place path does, on the grid only', () => {
    const code = inPlaceRaw().split('\n').filter((l) => !l.trim().startsWith('//')).join('\n');
    assert.match(code, /async function refreshCalendarData/);
    assert.match(code, /await triggerCalendarRefresh\(\)/);
    assert.ok(!/replaceWith|outerHTML|innerHTML/.test(code));
    assert.ok(!/location\.reload|location\.href/.test(code), 'the guard-aware refresh decides when (and whether) to reload');
    assert.ok(!/GetOnCallData/.test(code));
});

// ---- switch OFF: today's code, unchanged ------------------------------------------------------------------------------------------

test('off: today\'s refresh block is byte-for-byte unchanged (hash of "// Refresh calendar data via AJAX" ... the filter section)', () => {
    const start = PAGE.indexOf(LEGACY_START);
    const end = PAGE.indexOf(LEGACY_END);
    const hash = crypto.createHash('sha256').update(PAGE.slice(start, end)).digest('hex');
    assert.equal(hash, 'c112a682990f36200b5b2fa4aebc51cf7139335fb59ab3a8d9c773e4c58d6d71');
});

test('off: the realtime wiring is unchanged (onRefresh: refreshCalendarData, onOnCallChanged: handleOnCallChanged)', () => {
    const start = PAGE.indexOf('// Initialize real-time updates');
    const end = PAGE.indexOf(LEGACY_START);
    const hash = crypto.createHash('sha256').update(PAGE.slice(start, end)).digest('hex');
    assert.equal(hash, '0b3819c9f6c64e26282b0a19356196fdaa6c5cae0eb2c09cb13fcbbce5a6888c');
    assert.ok(PAGE.includes('onRefresh: refreshCalendarData,'));
    assert.ok(PAGE.includes('onOnCallChanged: handleOnCallChanged'));
});

test('off: no OD-02 script outside the switch - it sits inside `@if (modeConfig is not null)`, in the Scripts section, after the main script', () => {
    const at = PAGE.indexOf('// OD-02');
    assert.ok(at > 0);
    const before = PAGE.slice(0, at);
    const gate = before.lastIndexOf('@if (modeConfig is not null)');
    assert.ok(gate > 0, 'the OD-02 script is inside an `@if (modeConfig is not null)` block');
    assert.ok(gate > before.lastIndexOf('@section Scripts'), 'in the page\'s Scripts section');
    assert.ok(gate > PAGE.indexOf(LEGACY_START), 'after the main script, so its declaration is the later one');
    assert.equal(PAGE.split('// OD-02').length - 1, 1, 'one OD-02 script');
    assert.ok(!before.slice(gate).includes('}'), 'no block closes between the gate and the script');
});

test('off: with the switch off an OnCallChanged event runs today\'s path - GetOnCallData, then location.reload()', async () => {
    const p = page({ guardOn: false, legacy: true });
    p.net.respond = () => ({ ok: true, json: async () => ({ success: true }), text: async () => '' });
    p.context.handleOnCallChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 1);
    assert.match(p.log.fetches[0], /\/Api\/Calendar\/GetOnCallData\?areaId=5&startDate=2026-01-04&endDate=2026-01-10/);
    assert.equal(p.log.reloads, 1, 'today: a full reload');
    assert.equal(p.log.swaps, 0);
});

test('off: with the switch off the realtime onRefresh is today\'s function (GetOnCallData, then a reload)', async () => {
    const p = page({ guardOn: false, legacy: true });
    p.net.respond = () => ({ ok: true, json: async () => ({ success: true }), text: async () => '' });
    await p.log.realtime[0].onRefresh();
    assert.equal(p.log.fetches.length, 1);
    assert.match(p.log.fetches[0], /GetOnCallData/);
    assert.equal(p.log.reloads, 1);
    assert.equal(p.log.swaps, 0);
});

test('off: with the switch off and no area the old function returns early as well (the baseline OD-02 keeps)', async () => {
    const p = page({ guardOn: false, legacy: true, areaId: 0, href: 'http://x/Calendar/OnCall' });
    await p.context.refreshCalendarData();
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.reloads, 0);
});
