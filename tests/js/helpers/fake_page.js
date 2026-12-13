'use strict';
/**
 * A page for the vm: just enough window / document for the REAL browser parts of the calendar scripts to load and publish
 * their window.* objects (calendar-annotations.js, calendar-modes.js, calendar-annotation-expand.js,
 * calendar-annotation-drafts.js, ...). Tests use it to look at the objects the BROWSER gets, not at the DOM-free cores.
 * (Lives in tests/js/helpers so that the test runner does not pick it up as a test file.)
 */
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const { jsPath } = require('../helpers');

function eventTarget() {
    const listeners = [];
    return {
        listeners,
        addEventListener(type, fn, options) { listeners.push({ type, fn, capture: options === true || !!(options && options.capture) }); },
        removeEventListener(type, fn) { const i = listeners.findIndex((l) => l.type === type && l.fn === fn); if (i !== -1) listeners.splice(i, 1); },
        dispatchEvent() { return true; }
    };
}

function memoryStorage() {
    const map = new Map();
    return {
        get length() { return map.size; },
        key(i) { const k = Array.from(map.keys())[i]; return k === undefined ? null : k; },
        getItem(k) { return map.has(k) ? map.get(k) : null; },
        setItem(k, v) { map.set(k, String(v)); },
        removeItem(k) { map.delete(k); },
        keys() { return Array.from(map.keys()); }
    };
}

/** options: { userId, tabId, localStorage, document (extra members), window (extra members) } */
function makePage(options) {
    options = options || {};
    const session = memoryStorage();
    session.setItem('sm.annot.tab', options.tabId || 'tababc1');
    const doc = Object.assign(eventTarget(), {
        documentElement: { getAttribute: (n) => (n === 'data-calendar-modes' ? 'on' : null), lang: 'en', dir: 'ltr' },
        querySelector: () => null, querySelectorAll: () => [], getElementById: () => null,
        body: { appendChild() {}, contains: () => false, classList: { contains: () => false } },
        activeElement: null, visibilityState: 'visible', readyState: 'complete',
        currentScript: {
            hasAttribute: (n) => n === 'data-user-id',
            getAttribute: (n) => (n === 'data-user-id' ? String(options.userId === undefined ? 51 : options.userId) : null)
        }
    }, options.document || {});
    const win = Object.assign(eventTarget(), {
        document: doc, localStorage: options.localStorage || memoryStorage(), sessionStorage: session,
        setTimeout, clearTimeout, setInterval, clearInterval,
        location: { href: 'http://test.local/Calendar/Shifts', assign() {}, reload() {} },
        fetch: async () => ({ status: 500, ok: false, json: async () => null }),
        getSelection: () => null, innerHeight: 800, innerWidth: 1200,
        matchMedia: () => ({ matches: false, addEventListener() {}, addListener() {} })
    }, options.window || {});
    win.window = win;
    const context = vm.createContext({
        window: win, document: doc, console, setTimeout, clearTimeout, setInterval, clearInterval,
        CustomEvent: function (type, init) { this.type = type; this.detail = init && init.detail; },
        AbortController, URL, URLSearchParams, fetch: win.fetch
    });
    return {
        window: win, document: doc, context,
        load(name) {
            // SM_TEST_JS_DIR (the served, minified copies) holds only some of the scripts: the others come from the sources.
            const file = fs.existsSync(jsPath(name)) ? jsPath(name) : path.join(__dirname, '..', '..', '..', 'wwwroot', 'js', name);
            vm.runInContext(fs.readFileSync(file, 'utf8'), context, { filename: name });
            return win;
        }
    };
}

module.exports = { makePage, memoryStorage, eventTarget };
