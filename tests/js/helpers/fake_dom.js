'use strict';
/**
 * A tiny fake DOM: just what wwwroot/js/calendar-annotation-expand.js touches. Shared by the Node tests of that module
 * (tests/js/annotation-expand-toggle.test.js, tests/js/annotation-names.test.js). It is not a browser: a selector is a list
 * (commas) of compounds (tag, .class, :not(.class), [attr], [attr="value"]) joined by the descendant combinator (a space).
 * `loadModule(doc)` runs the REAL module file inside a `vm` context whose only globals are the document and a few stubs.
 * (Lives in tests/js/helpers so that `node --test "tests/js/*.js"` does not pick it up as a test file.)
 */
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const MODULE_PATH = path.join(__dirname, '..', '..', '..', 'wwwroot', 'js', 'calendar-annotation-expand.js');

class FakeEvent {
    constructor(type, init) {
        this.type = type;
        this.button = 0;
        this.key = undefined;
        this.target = null;
        this.defaultPrevented = false;
        this.cancelBubble = false;
        Object.assign(this, init || {});
    }
    preventDefault() { this.defaultPrevented = true; }
    stopPropagation() { this.cancelBubble = true; }
}

function parseCompound(text) {
    const out = { tag: null, classes: [], notClasses: [], attrs: [] };
    let rest = text.trim();
    let m = /^[a-zA-Z][a-zA-Z0-9]*/.exec(rest);
    if (m) { out.tag = m[0].toUpperCase(); rest = rest.slice(m[0].length); }
    while (rest) {
        if ((m = /^:not\(\.([\w-]+)\)/.exec(rest))) out.notClasses.push(m[1]);
        else if ((m = /^\.([\w-]+)/.exec(rest))) out.classes.push(m[1]);
        else if ((m = /^\[([\w-]+)(?:="([^"]*)")?\]/.exec(rest))) out.attrs.push([m[1], m[2]]);
        else throw new Error('selector not supported by the fake DOM: ' + text);
        rest = rest.slice(m[0].length);
    }
    return out;
}

class FakeText {
    constructor(value) { this.nodeType = 3; this.nodeValue = String(value); this.parentNode = null; }
    get textContent() { return this.nodeValue; }
}

class FakeElement {
    constructor(doc, tag) {
        this.nodeType = 1;
        this.ownerDocument = doc;
        this.tagName = tag.toUpperCase();
        this.attrs = new Map();
        this.nodes = [];
        this.parentNode = null;
        this.style = {};
        this.text = '';
        this.type = '';
        this.scrollHeight = 0;
        this.clientHeight = 0;
    }
    get children() { return this.nodes.filter(n => n.nodeType === 1); }
    get childNodes() { return this.nodes; }
    get parentElement() { return this.parentNode && this.parentNode.nodeType === 1 ? this.parentNode : null; }
    get className() { return this.attrs.get('class') || ''; }
    set className(value) { this.attrs.set('class', String(value)); }
    get classList() { return { contains: c => this.className.split(/\s+/).includes(c) }; }
    get hidden() { return this.attrs.has('hidden'); }
    set hidden(value) { if (value) this.attrs.set('hidden', ''); else this.attrs.delete('hidden'); }
    get offsetWidth() { return 240; }
    get offsetHeight() { return 120; }
    set textContent(value) { this.nodes = []; this.text = String(value); }
    get textContent() { return this.text + this.nodes.map(c => c.textContent).join(''); }
    getBoundingClientRect() { return { left: 100, right: 116, top: 100, bottom: 116, width: 16, height: 16 }; }
    getAttribute(name) { return this.attrs.has(name) ? this.attrs.get(name) : null; }
    setAttribute(name, value) { this.attrs.set(name, String(value)); }
    removeAttribute(name) { this.attrs.delete(name); }
    hasAttribute(name) { return this.attrs.has(name); }
    contains(other) { for (let n = other; n; n = n.parentNode) if (n === this) return true; return false; }
    appendChild(child) {
        if (child.parentNode) child.parentNode.removeChild(child);
        this.nodes.push(child);
        child.parentNode = this;
        return child;
    }
    /** A text node (the module reads a row label's own text nodes, not its badge's). */
    appendText(value) { return this.appendChild(new FakeText(value)); }
    removeChild(child) {
        const i = this.nodes.indexOf(child);
        if (i >= 0) { this.nodes.splice(i, 1); child.parentNode = null; }
        if (this.ownerDocument.active && child.contains && child.contains(this.ownerDocument.active)) this.ownerDocument.active = null;
        return child;
    }
    matchesCompound(c) {
        if (c.tag && c.tag !== this.tagName) return false;
        if (!c.classes.every(k => this.classList.contains(k))) return false;
        if (c.notClasses.some(k => this.classList.contains(k))) return false;
        return c.attrs.every(([name, value]) => this.hasAttribute(name) && (value === undefined || this.getAttribute(name) === value));
    }
    matches(selector) {
        return selector.split(',').some(part => {
            const compounds = part.trim().split(/\s+/).map(parseCompound);
            if (!this.matchesCompound(compounds[compounds.length - 1])) return false;
            let ancestor = this.parentNode;
            for (let i = compounds.length - 2; i >= 0; i--) {
                while (ancestor && !(ancestor.matchesCompound && ancestor.matchesCompound(compounds[i]))) ancestor = ancestor.parentNode;
                if (!ancestor) return false;
                ancestor = ancestor.parentNode;
            }
            return true;
        });
    }
    closest(selector) { for (let n = this; n && n.matches; n = n.parentNode) if (n.matches(selector)) return n; return null; }
    querySelectorAll(selector) {
        const out = [];
        const walk = node => { for (const child of node.children) { if (child.matches(selector)) out.push(child); walk(child); } };
        walk(this);
        return out;
    }
    querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
    addEventListener() { }
    removeEventListener() { }
    focus() { if (this.isConnected) this.ownerDocument.active = this; }
    get isConnected() { let n = this; while (n.parentNode) n = n.parentNode; return n === this.ownerDocument.documentElement; }
}

class FakeDocument {
    constructor() {
        this.parentNode = null;
        this.listeners = [];
        this.active = null;
        this.readyState = 'complete';
        this.documentElement = new FakeElement(this, 'html');
        this.body = new FakeElement(this, 'body');
        this.documentElement.appendChild(this.body);
    }
    createElement(tag) { return new FakeElement(this, tag); }
    get activeElement() { return this.active && this.active.isConnected ? this.active : this.body; }
    contains(el) { return this.documentElement.contains(el); }
    querySelectorAll(selector) { return this.documentElement.querySelectorAll(selector); }
    querySelector(selector) { return this.documentElement.querySelector(selector); }
    addEventListener(type, fn, options) {
        const capture = options === true || !!(options && options.capture);
        if (!this.listeners.some(l => l.type === type && l.fn === fn && l.capture === capture)) this.listeners.push({ type, fn, capture });
    }
    removeEventListener(type, fn, options) {
        const capture = options === true || !!(options && options.capture);
        this.listeners = this.listeners.filter(l => !(l.type === type && l.fn === fn && l.capture === capture));
    }
    /** The module only listens on `document`: capture listeners first (the browser's order), then the bubble ones. */
    fire(type, target, init) {
        const event = new FakeEvent(type, init);
        event.target = target;
        for (const phase of [true, false]) {
            for (const l of this.listeners.slice()) {
                if (l.type !== type || l.capture !== phase || !this.listeners.includes(l)) continue;
                l.fn.call(this, event);
                if (event.cancelBubble) return event;
            }
        }
        return event;
    }
}

function node(doc, tag, attrs, children) {
    const e = doc.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) e.setAttribute(k, v);
    for (const c of children || []) e.appendChild(c);
    return e;
}

/** Runs the real module in a sandbox over `doc`; `localizer` is the page's AppLocalizer. Returns { api, fetched, sandbox }. */
function loadModule(doc, localizer) {
    const fetched = [];
    const sandbox = {
        document: doc,
        console,
        URLSearchParams,
        AbortController,
        Promise,
        AppLocalizer: localizer || {},
        fetch: url => { fetched.push(String(url)); return new Promise(() => { }); },       // the text never arrives: only open / close / names matter here
        getComputedStyle: () => ({ direction: 'ltr' }),
        innerWidth: 1280,
        innerHeight: 800,
        requestAnimationFrame: fn => { fn(); return 1; },
        setTimeout: fn => { fn(); return 1; },
        addEventListener() { },
        removeEventListener() { }
    };
    sandbox.window = sandbox;
    vm.createContext(sandbox);
    vm.runInContext(fs.readFileSync(MODULE_PATH, 'utf8'), sandbox, { filename: 'calendar-annotation-expand.js' });
    return { api: sandbox.CalendarAnnotationExpand, fetched, sandbox };
}

module.exports = { FakeDocument, FakeElement, FakeEvent, FakeText, node, loadModule, MODULE_PATH };
