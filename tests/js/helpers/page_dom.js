'use strict';
/**
 * A fake PAGE for the tests in which two or more scripts act on the SAME click (UI-02-FX2, AF-3): a window, a document and an element
 * tree with the browser's real event path. `fake_dom.js` stops everything after the first `stopPropagation()` (its `fire` returns as
 * soon as the flag is set, whatever node the next listener is on). That is not what a browser does, and it is exactly the difference that
 * hid AF-3: `stopPropagation()` only keeps the event from reaching the NEXT node of the path, every other listener of the CURRENT node
 * and phase still runs; only `stopImmediatePropagation()` stops those too.
 *
 * Event path of a click on `target` (no shadow DOM, no target-level listeners are tracked):
 *   capture: window, document, html, ..., the target's parent     (the listeners registered with capture = true)
 *   bubble:  the target's parent, ..., html, document, window     (the listeners registered with capture = false)
 * After the listeners of a node ran, a set stop-propagation flag ends the dispatch before the next node. A listener that throws is
 * reported (kept in `event.errors`) and the dispatch goes on, as in a browser.
 *
 * `loadScripts(page, files)` runs REAL script files from wwwroot/js in ONE vm context that shares this page's window and document. With
 * `readyState = 'loading'` while they load and `domContentLoaded()` afterwards it reproduces the real registration order: a script
 * that wires itself at the top level registers first, one that waits for DOMContentLoaded (calendar-bottom-sheet.js) registers last.
 */
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { FakeDocument, FakeElement, FakeEvent, node } = require('./fake_dom.js');

const JS_DIR = path.join(__dirname, '..', '..', '..', 'wwwroot', 'js');

function kebab(name) { return 'data-' + name.replace(/[A-Z]/g, (c) => '-' + c.toLowerCase()); }

class PageElement extends FakeElement {
    get classList() {
        const el = this;
        const list = () => el.className.split(/\s+/).filter(Boolean);
        return {
            contains: (c) => list().includes(c),
            add: (c) => { if (!list().includes(c)) el.className = list().concat(c).join(' '); },
            remove: (c) => { el.className = list().filter((x) => x !== c).join(' '); },
            toggle: (c) => { if (list().includes(c)) this.remove(c); else this.add(c); }
        };
    }
    /** `:scope > .x` (the bottom sheet looks for a trainee badge among a chip's direct children): the fake selector engine has no `:scope`. */
    querySelectorAll(selector) {
        const scoped = /^:scope\s*>\s*(.+)$/.exec(selector);
        if (scoped) return this.children.filter((c) => c.matches(scoped[1]));
        if (selector.includes('^=')) {
            // a list with an attribute-prefix part (`[id^="assigneeSelect-"], select[data-role="assignee-select"]`): the engine has no `^=`
            const parts = selector.split(',').map((s) => s.trim());
            const found = [];
            const walk = (n) => {
                for (const c of n.children) {
                    const hit = parts.some((part) => {
                        const prefix = /^\[([\w-]+)\^="([^"]*)"\]$/.exec(part);
                        return prefix ? (c.getAttribute(prefix[1]) || '').startsWith(prefix[2]) : c.matches(part);
                    });
                    if (hit) found.push(c);
                    walk(c);
                }
            };
            walk(this);
            return found;
        }
        return super.querySelectorAll(selector);
    }
    /** `element.dataset.someName` <-> the attribute `data-some-name` (what the bottom sheet reads from a cell). */
    get dataset() {
        const el = this;
        return new Proxy({}, {
            get: (_t, prop) => (typeof prop === 'string' && el.hasAttribute(kebab(prop)) ? el.getAttribute(kebab(prop)) : undefined),
            set: (_t, prop, value) => { el.setAttribute(kebab(prop), value); return true; }
        });
    }
}

class PageEvent extends FakeEvent {
    constructor(type, init) {
        super(type, init);
        this.immediateStopped = false;
        this.errors = [];
    }
    stopImmediatePropagation() { this.cancelBubble = true; this.immediateStopped = true; }
}

class PageDocument extends FakeDocument {
    constructor() {
        super();
        this.documentElement = new PageElement(this, 'html');
        this.body = new PageElement(this, 'body');
        this.documentElement.appendChild(this.body);
        this.readyState = 'complete';
        this.window = null;
    }
    createElement(tag) { return new PageElement(this, tag); }
    getElementById(id) {
        const walk = (n) => { for (const c of n.children) { if (c.getAttribute('id') === id) return c; const f = walk(c); if (f) return f; } return null; };
        return walk(this.documentElement);
    }

    /** Dispatches `type` on `target` along the browser's path (see the header). Returns the event. */
    dispatch(type, target, init) {
        const event = new PageEvent(type, init);
        event.target = target;
        const chain = [];
        for (let n = target.parentNode; n; n = n.parentNode) chain.unshift(n);
        const path = [this.window, this].concat(chain);
        const run = (nodeOf, capture) => {
            const listeners = nodeOf === this.window ? this.window.listeners : nodeOf === this ? this.listeners : [];
            for (const l of listeners.slice()) {
                if (l.type !== type || l.capture !== capture || !listeners.includes(l)) continue;
                try { l.fn.call(nodeOf, event); } catch (error) { event.errors.push(error); }
                if (event.immediateStopped) return;
            }
        };
        for (const nodeOf of path) { run(nodeOf, true); if (event.cancelBubble) return event; }
        for (const nodeOf of path.slice().reverse()) { run(nodeOf, false); if (event.cancelBubble) return event; }
        return event;
    }

    /** What a browser does for a touch tap: touchstart, then the click (the compatibility mouse events are not needed here). */
    tap(target) {
        this.dispatch('touchstart', target);
        return this.dispatch('click', target);
    }
}

/** A page: its document, its window (the vm global) and the helpers around them. `touch` makes the page a touch device. */
function createPage(options) {
    const o = Object.assign({ touch: true, pathname: '/Calendar/Shifts', localizer: {} }, options || {});
    const doc = new PageDocument();
    const fetched = [];
    const win = {
        document: doc,
        console,
        URLSearchParams,
        AbortController,
        Promise,
        Date,
        AppLocalizer: o.localizer,
        fetch: (url) => { fetched.push(String(url)); return new Promise(() => { }); },       // nothing ever answers: only what the scripts START matters
        getComputedStyle: () => ({ direction: 'ltr' }),
        matchMedia: (query) => ({ matches: o.touch && /pointer:\s*coarse/.test(query) }),
        navigator: { maxTouchPoints: o.touch ? 5 : 0 },
        location: { pathname: o.pathname, search: '' },
        innerWidth: o.touch ? 412 : 1280,
        innerHeight: o.touch ? 915 : 800,
        requestAnimationFrame: (fn) => { fn(); return 1; },
        setTimeout: (fn) => { fn(); return 1; },
        clearTimeout() { },
        listeners: [],
        addEventListener(type, fn, options2) {
            const capture = options2 === true || !!(options2 && options2.capture);
            if (!win.listeners.some((l) => l.type === type && l.fn === fn && l.capture === capture)) win.listeners.push({ type, fn, capture });
        },
        removeEventListener(type, fn, options2) {
            const capture = options2 === true || !!(options2 && options2.capture);
            win.listeners = win.listeners.filter((l) => !(l.type === type && l.fn === fn && l.capture === capture));
        }
    };
    if (o.touch) win.ontouchstart = null;          // `'ontouchstart' in window`: the first thing calendar-bottom-sheet.js asks
    win.window = win;
    doc.window = win;
    vm.createContext(win);
    return { doc, win, fetched };
}

/** Runs real script files (names under wwwroot/js) in the page, in order, while the document is still 'loading'. */
function loadScripts(page, files) {
    page.doc.readyState = 'loading';
    for (const file of files) {
        vm.runInContext(fs.readFileSync(path.join(JS_DIR, file), 'utf8'), page.win, { filename: file });
    }
}

/** The parser is done: the DOMContentLoaded listeners run (in registration order), as the document turns interactive. */
function domContentLoaded(page) {
    page.doc.readyState = 'interactive';
    for (const l of page.doc.listeners.slice()) if (l.type === 'DOMContentLoaded') l.fn.call(page.doc, new PageEvent('DOMContentLoaded'));
    page.doc.readyState = 'complete';
}

module.exports = { PageDocument, PageElement, PageEvent, createPage, loadScripts, domContentLoaded, node, JS_DIR };
