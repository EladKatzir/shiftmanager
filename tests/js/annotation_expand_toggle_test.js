'use strict';
/**
 * UI-02-FX F6: a second click on the expand button (or the note marker) that opened the popover CLOSES it.
 *
 * Before the fix the capture-phase "outside press" handler treated the opener as outside the popover: the mousedown of the
 * second click closed the popover, and the click that followed opened it again (measured in Chrome: 1 popover removed and 1
 * added per click), so the popover could not be toggled off with the mouse. The press of the opener itself is not an outside press.
 *
 * Run (Node 22, no packages):   node --test "tests/js/*.js"
 *
 * Two layers, both against the REAL module file wwwroot/js/calendar-annotation-expand.js:
 *   A. the DOM-free helper the module exports for Node (`isOutsidePress`);
 *   B. the module's own wiring (click opens, mousedown / touchstart / click on the opener, outside press, Escape) run inside
 *      a `vm` context with a small fake DOM. The browser's real event stream is the browser lane's job.
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const MODULE_PATH = path.join(__dirname, '..', '..', 'wwwroot', 'js', 'calendar-annotation-expand.js');

// ---- a tiny fake DOM (just what the module touches) -----------------------------------------------------------------------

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

class FakeElement {
    constructor(doc, tag) {
        this.ownerDocument = doc;
        this.tagName = tag.toUpperCase();
        this.attrs = new Map();
        this.children = [];
        this.parentNode = null;
        this.style = {};
        this.text = '';
        this.type = '';
    }
    get className() { return this.attrs.get('class') || ''; }
    set className(value) { this.attrs.set('class', String(value)); }
    get classList() { return { contains: c => this.className.split(/\s+/).includes(c) }; }
    get offsetWidth() { return 240; }
    get offsetHeight() { return 120; }
    set textContent(value) { this.children = []; this.text = String(value); }
    get textContent() { return this.text + this.children.map(c => c.textContent).join(''); }
    getBoundingClientRect() { return { left: 100, right: 116, top: 100, bottom: 116, width: 16, height: 16 }; }
    getAttribute(name) { return this.attrs.has(name) ? this.attrs.get(name) : null; }
    setAttribute(name, value) { this.attrs.set(name, String(value)); }
    hasAttribute(name) { return this.attrs.has(name); }
    contains(other) { for (let n = other; n; n = n.parentNode) if (n === this) return true; return false; }
    appendChild(child) {
        if (child.parentNode) child.parentNode.removeChild(child);
        this.children.push(child);
        child.parentNode = this;
        return child;
    }
    removeChild(child) {
        const i = this.children.indexOf(child);
        if (i >= 0) { this.children.splice(i, 1); child.parentNode = null; }
        if (this.ownerDocument.active && child.contains(this.ownerDocument.active)) this.ownerDocument.active = null;
        return child;
    }
    matchesCompound(c) {
        if (c.tag && c.tag !== this.tagName) return false;
        if (!c.classes.every(k => this.classList.contains(k))) return false;
        if (c.notClasses.some(k => this.classList.contains(k))) return false;
        return c.attrs.every(([name, value]) => this.hasAttribute(name) && (value === undefined || this.getAttribute(name) === value));
    }
    /** A selector list of compounds, with the descendant combinator (a space) between compounds. */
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

/** An annotated grid with two cells that each have an expand button, plus a bare cell and a text box outside the grid. */
function makePage() {
    const doc = new FakeDocument();
    const fetched = [];
    const sandbox = {
        document: doc,
        console,
        URLSearchParams,
        AbortController,
        Promise,
        AppLocalizer: {},
        fetch: url => { fetched.push(String(url)); return new Promise(() => { }); },       // the text never arrives: only open / close matter here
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

    const cell = (date, expandClass) => {
        const expand = node(doc, 'button', { class: expandClass || 'cal-annot__expand', 'aria-label': 'Show full text' });
        const band = node(doc, 'div', { class: 'cal-annot', 'data-annot-v': '3' }, [expand]);
        const td = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': date }, [band]);
        return { expand, td };
    };
    const a = cell('2026-12-20');
    const b = cell('2026-12-21', 'cal-notes-marker');
    const row = node(doc, 'tr', { 'data-row-id': 'shift-1', 'data-anchor-kind': 'slot', 'data-anchor-target': '1' }, [a.td, b.td]);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-annotation-scope': 'shifts:1:1', 'data-annotations-enabled': '' },
        [node(doc, 'table', {}, [row])]);
    const textBox = node(doc, 'input', { id: 'search' });
    doc.body.appendChild(grid);
    doc.body.appendChild(textBox);

    const api = sandbox.CalendarAnnotationExpand;
    return {
        doc, api, fetched, grid, textBox,
        expandA: a.expand, expandB: b.expand, cellA: a.td,
        popovers() { return doc.querySelectorAll('.cal-annot-popover'); },
        /** What the browser does for a mouse press: mousedown, then mouseup, then click. */
        press(target) {
            doc.fire('mousedown', target);
            doc.fire('mouseup', target);
            return doc.fire('click', target);
        },
        tap(target) {
            doc.fire('touchstart', target);
            return doc.fire('click', target);
        }
    };
}

// ---- A. the exported helper ----------------------------------------------------------------------------------------------------

describe('A. isOutsidePress, exported for Node', () => {
    const { isOutsidePress } = require(MODULE_PATH);
    const doc = new FakeDocument();
    const popover = node(doc, 'div', {}, [node(doc, 'span', {})]);
    const opener = node(doc, 'button', {}, [node(doc, 'i', {})]);
    const elsewhere = node(doc, 'div', {});

    it('nothing is outside when no popover is open', () => {
        assert.equal(isOutsidePress(null, null, elsewhere), false);
    });
    it('a press inside the popover is not outside', () => {
        assert.equal(isOutsidePress(popover, opener, popover.children[0]), false);
    });
    it('a press on the opener (or inside it) is not outside: its click toggles the popover', () => {
        assert.equal(isOutsidePress(popover, opener, opener), false);
        assert.equal(isOutsidePress(popover, opener, opener.children[0]), false);
    });
    it('a press anywhere else is outside', () => {
        assert.equal(isOutsidePress(popover, opener, elsewhere), true);
        assert.equal(isOutsidePress(popover, null, elsewhere), true);
    });
});

// ---- B. the wiring ------------------------------------------------------------------------------------------------------------

describe('B. the opener toggles the popover', () => {
    it('a click on the expand button opens the popover', () => {
        const p = makePage();
        p.press(p.expandA);
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.popovers().length, 1);
        assert.match(p.fetched[0], /\/Api\/Calendar\/Annotations\/Cell\?/);
    });

    it('a second full press (mousedown + mouseup + click) on the same expand button closes it: it is not reopened', () => {
        const p = makePage();
        p.press(p.expandA);
        assert.equal(p.api.isOpen(), true);

        p.press(p.expandA);

        assert.equal(p.api.isOpen(), false, 'closed by the second click');
        assert.equal(p.popovers().length, 0, 'and not rebuilt by the click that follows the mousedown');
        assert.equal(p.fetched.length, 1, 'no second request: nothing was reopened');
    });

    it('the mousedown alone on the opener leaves the popover open (the click decides)', () => {
        const p = makePage();
        p.press(p.expandA);
        p.doc.fire('mousedown', p.expandA);
        assert.equal(p.api.isOpen(), true);
    });

    it('a touch on the opener (touchstart, then click) toggles it off too', () => {
        const p = makePage();
        p.tap(p.expandA);
        assert.equal(p.api.isOpen(), true);
        p.tap(p.expandA);
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.popovers().length, 0);
    });

    it('the same holds for the note marker as the opener', () => {
        const p = makePage();
        p.press(p.expandB);
        assert.equal(p.api.isOpen(), true);
        p.press(p.expandB);
        assert.equal(p.api.isOpen(), false);
    });

    it('a press on ANOTHER control closes the first popover and opens the second (still one popover)', () => {
        const p = makePage();
        p.press(p.expandA);
        p.press(p.expandB);
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.popovers().length, 1);
        assert.equal(p.fetched.length, 2);
    });

    it('a press outside closes it (unchanged), and focus goes back to the opener', () => {
        const p = makePage();
        p.press(p.expandA);
        p.doc.fire('mousedown', p.textBox);
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.doc.activeElement, p.expandA, 'focus returns to the control that opened it');
    });

    it('a press inside the popover keeps it open (unchanged)', () => {
        const p = makePage();
        p.press(p.expandA);
        p.doc.fire('mousedown', p.popovers()[0].children[1]);
        assert.equal(p.api.isOpen(), true);
    });

    it('Escape closes it (unchanged)', () => {
        const p = makePage();
        p.press(p.expandA);
        p.doc.fire('keydown', p.doc.activeElement, { key: 'Escape' });
        assert.equal(p.api.isOpen(), false);
    });

    it('after a toggle-off, the next click opens it again', () => {
        const p = makePage();
        p.press(p.expandA);
        p.press(p.expandA);
        p.press(p.expandA);
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.popovers().length, 1);
    });
});
