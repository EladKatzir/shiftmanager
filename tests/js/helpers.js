'use strict';
// Shared helpers for the Node unit tests of the calendar protocol code (R119). No packages: Node's built-in runner only.
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

// SM_TEST_JS_DIR points the tests at another copy of the scripts (e.g. the minified output), to check that the minifier
// kept the Node guard and the behaviour. Default: the sources in wwwroot/js.
const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');

function jsPath(name) { return path.join(JS_DIR, name); }

/** The DOM-free core of calendar-annotations.js (module.exports through its Node guard). */
function loadCore() { return require(jsPath('calendar-annotations.js')); }

/** Manual timers: nothing fires until advance(). */
function makeTimers() {
    let now = 0, seq = 0;
    const pending = new Map();
    return {
        setTimeout(fn, ms) { const id = ++seq; pending.set(id, { at: now + (ms || 0), fn }); return id; },
        clearTimeout(id) { pending.delete(id); },
        setInterval(fn, ms) { const id = ++seq; pending.set(id, { at: now + ms, fn, every: ms }); return id; },
        clearInterval(id) { pending.delete(id); },
        count() { return pending.size; },
        now() { return now; },
        advance(ms) {
            const end = now + ms;
            for (;;) {
                let next = null, nextId = null;
                for (const [id, t] of pending) { if (t.at <= end && (next === null || t.at < next.at)) { next = t; nextId = id; } }
                if (!next) break;
                now = next.at;
                if (next.every) next.at = now + next.every; else pending.delete(nextId);
                next.fn();
            }
            now = end;
        }
    };
}

/** A promise with its resolve / reject exposed. */
function deferred() {
    let resolve, reject;
    const promise = new Promise((res, rej) => { resolve = res; reject = rej; });
    return { promise, resolve, reject };
}

/** Let every queued microtask and immediate run. */
async function settle(times) {
    for (let i = 0; i < (times || 3); i++) await new Promise((r) => setImmediate(r));
}

/** Event target for the vm sandboxes: records listeners so a test can count and fire them. */
function makeEventTarget() {
    const listeners = [];
    return {
        listeners,
        addEventListener(type, fn, opts) { listeners.push({ type, fn, opts }); },
        removeEventListener(type, fn) {
            const i = listeners.findIndex((l) => l.type === type && l.fn === fn);
            if (i !== -1) listeners.splice(i, 1);
        },
        count(type) { return listeners.filter((l) => l.type === type).length; },
        fire(type, evt) { listeners.filter((l) => l.type === type).slice().forEach((l) => l.fn(evt || {})); }
    };
}

/** Run a browser script of wwwroot/js inside a vm context built from the given globals. */
function runScript(name, globals) {
    const context = vm.createContext(globals);
    vm.runInContext(fs.readFileSync(jsPath(name), 'utf8'), context, { filename: name });
    return context;
}

function readJs(name) { return fs.readFileSync(jsPath(name), 'utf8'); }

module.exports = { loadCore, makeTimers, deferred, settle, makeEventTarget, runScript, readJs, jsPath };
