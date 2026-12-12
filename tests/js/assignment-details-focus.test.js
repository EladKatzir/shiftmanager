'use strict';
/**
 * EVT-04-FX: the read-only assignment details popover (wwwroot/js/calendar-assignment-details.js) must hand the keyboard
 * focus back to the element that opened it - after Escape, after the close button, after an outside press, and when the
 * grid was refreshed meanwhile.
 *
 * Run (Node 22, no packages):   node --test "tests/js/*.js"
 *   (`node --test tests/js/` with a bare directory does NOT discover tests on Node 22: it tries to load the folder as a module.)
 *
 * Two layers, both against the REAL module file:
 *   A. The DOM-free focus helpers the module exports for Node (`focusIsLost`, `giveFocus`, `returnFocus`), driven with
 *      injected elements and a document.
 *   B. The module's own wiring (open / Escape / close button / outside press / grid refresh) run inside a `vm` context with
 *      a small fake DOM that follows the browser's focus rules that matter here:
 *        - an element that is not focusable (no tabindex attribute, not a native control) cannot take focus;
 *        - an element that STOPS being focusable while it holds the focus loses it (Chrome's "focus fixup", applied
 *          at the next rendering update: `doc.settle()`);
 *        - a mousedown moves the focus to the nearest focusable ancestor of the target, or clears it, AFTER its
 *          listeners ran (so a restore done synchronously inside a mousedown listener is undone by the browser);
 *        - while a `blur` event is dispatched because focus moves, `document.activeElement` is already the body; when the
 *          WINDOW loses focus, the element keeps being `document.activeElement`.
 *      What this cannot prove (real focus rings, real Chrome fixup timing, real pointer streams) is left to the
 *      browser lane.
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const MODULE_PATH = path.join(__dirname, '..', '..', 'wwwroot', 'js', 'calendar-assignment-details.js');

// ---- a tiny fake DOM ------------------------------------------------------------------------------------------------

const NATIVE_FOCUSABLE = new Set(['BUTTON', 'INPUT', 'SELECT', 'TEXTAREA']);

class FakeEvent {
    constructor(type, init) {
        this.type = type;
        this.button = 0;
        this.ctrlKey = false;
        this.metaKey = false;
        this.shiftKey = false;
        this.altKey = false;
        this.key = undefined;
        this.target = null;
        this.defaultPrevented = false;
        this.cancelBubble = false;
        Object.assign(this, init || {});
    }
    preventDefault() { this.defaultPrevented = true; }
    stopPropagation() { this.cancelBubble = true; }
}

class ListenerList {
    constructor() { this.items = []; }
    add(type, fn, options) {
        const capture = options === true || !!(options && options.capture);
        if (!this.items.some(l => l.type === type && l.fn === fn && l.capture === capture)) this.items.push({ type, fn, capture });
    }
    remove(type, fn, options) {
        const capture = options === true || !!(options && options.capture);
        this.items = this.items.filter(l => !(l.type === type && l.fn === fn && l.capture === capture));
    }
    for(type, phase) {
        return this.items.filter(l => l.type === type && (phase === 'any' || l.capture === (phase === 'capture')));
    }
}

function runListeners(node, event, phase) {
    for (const l of node.listeners.for(event.type, phase)) {
        if (!node.listeners.items.includes(l)) continue;   // removed while dispatching
        l.fn.call(node, event);
    }
}

function dispatchEvent(target, event, bubbles) {
    event.target = target;
    if (bubbles === false) {
        runListeners(target, event, 'any');
        return !event.defaultPrevented;
    }
    const doc = target.ownerDocument || target;
    const route = [];
    for (let n = target; n; n = n.parentNode) route.push(n);
    if (route[route.length - 1] === doc.documentElement) route.push(doc);
    for (let i = route.length - 1; i >= 1 && !event.cancelBubble; i--) runListeners(route[i], event, 'capture');
    if (!event.cancelBubble) runListeners(route[0], event, 'any');
    for (let i = 1; i < route.length && !event.cancelBubble; i++) runListeners(route[i], event, 'bubble');
    return !event.defaultPrevented;
}

function parseCompound(text) {
    const out = { tag: null, classes: [], attrs: [] };
    let rest = text.trim();
    let m = /^[a-zA-Z][a-zA-Z0-9]*/.exec(rest);
    if (m) { out.tag = m[0].toUpperCase(); rest = rest.slice(m[0].length); }
    while (rest) {
        if ((m = /^\.([\w-]+)/.exec(rest))) out.classes.push(m[1]);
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
        this.listeners = new ListenerList();
        this.style = {};
        this.notRendered = false;      // display:none - cannot take focus
        this.text = '';
    }
    get className() { return this.attrs.get('class') || ''; }
    set className(value) { this.attrs.set('class', String(value)); }
    get classList() { return { contains: c => this.className.split(/\s+/).includes(c) }; }
    get offsetWidth() { return 200; }
    get offsetHeight() { return 100; }
    set textContent(value) {
        for (const child of this.children) child.parentNode = null;
        this.children = [];
        this.text = String(value);
    }
    get textContent() { return this.text + this.children.map(c => c.textContent).join(''); }
    getBoundingClientRect() { return { left: 100, right: 180, top: 100, bottom: 120, width: 80, height: 20 }; }

    getAttribute(name) { return this.attrs.has(name) ? this.attrs.get(name) : null; }
    setAttribute(name, value) { this.attrs.set(name, String(value)); }
    hasAttribute(name) { return this.attrs.has(name); }
    removeAttribute(name) { this.attrs.delete(name); }
    get tabIndex() {
        if (this.attrs.has('tabindex')) { const n = parseInt(this.attrs.get('tabindex'), 10); return Number.isNaN(n) ? -1 : n; }
        return NATIVE_FOCUSABLE.has(this.tagName) ? 0 : -1;
    }

    get isConnected() {
        let n = this;
        while (n.parentNode) n = n.parentNode;
        return n === this.ownerDocument.documentElement;
    }
    contains(other) {
        for (let n = other; n; n = n.parentNode) if (n === this) return true;
        return false;
    }
    appendChild(child) {
        if (child.parentNode) child.parentNode.removeChild(child);
        this.children.push(child);
        child.parentNode = this;
        return child;
    }
    insertBefore(child, ref) {
        if (child.parentNode) child.parentNode.removeChild(child);
        const i = this.children.indexOf(ref);
        this.children.splice(i < 0 ? this.children.length : i, 0, child);
        child.parentNode = this;
        return child;
    }
    removeChild(child) {
        const i = this.children.indexOf(child);
        if (i < 0) return child;
        this.children.splice(i, 1);
        child.parentNode = null;
        this.ownerDocument.dropFocusIfInside(child);
        return child;
    }
    replaceWith(other) {
        const parent = this.parentNode;
        if (other.parentNode) other.parentNode.removeChild(other);
        parent.children.splice(parent.children.indexOf(this), 1, other);
        other.parentNode = parent;
        this.parentNode = null;
        this.ownerDocument.dropFocusIfInside(this);
    }

    matches(selector) {
        return selector.split(',').some(part => {
            const c = parseCompound(part);
            if (c.tag && c.tag !== this.tagName) return false;
            if (!c.classes.every(k => this.classList.contains(k))) return false;
            return c.attrs.every(([name, value]) => this.hasAttribute(name) && (value === undefined || this.getAttribute(name) === value));
        });
    }
    closest(selector) {
        for (let n = this; n && n.matches; n = n.parentNode) if (n.matches(selector)) return n;
        return null;
    }
    querySelectorAll(selector) {
        const out = [];
        const walk = node => { for (const child of node.children) { if (child.matches(selector)) out.push(child); walk(child); } };
        walk(this);
        return out;
    }
    querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }

    addEventListener(type, fn, options) { this.listeners.add(type, fn, options); }
    removeEventListener(type, fn, options) { this.listeners.remove(type, fn, options); }
    dispatchEvent(event) { return dispatchEvent(this, event); }

    focus() {
        const doc = this.ownerDocument;
        if (!this.isConnected || !doc.isFocusable(this) || doc.active === this) return;
        const previous = doc.active;
        doc.active = null;                                  // while blur runs, document.activeElement is already the body
        if (previous) dispatchEvent(previous, new FakeEvent('blur'), false);
        doc.active = this;
        dispatchEvent(this, new FakeEvent('focus'), false);
    }
}

class FakeDocument {
    constructor() {
        this.parentNode = null;
        this.listeners = new ListenerList();
        this.active = null;
        this.documentElement = new FakeElement(this, 'html');
        this.documentElement.clientWidth = 1280;
        this.documentElement.clientHeight = 800;
        this.body = new FakeElement(this, 'body');
        this.documentElement.appendChild(this.body);
    }
    createElement(tag) { return new FakeElement(this, tag); }
    get activeElement() { return this.active && this.active.isConnected ? this.active : this.body; }
    querySelectorAll(selector) { return this.documentElement.querySelectorAll(selector); }
    querySelector(selector) { return this.documentElement.querySelector(selector); }
    addEventListener(type, fn, options) { this.listeners.add(type, fn, options); }
    removeEventListener(type, fn, options) { this.listeners.remove(type, fn, options); }
    dispatchEvent(event) { return dispatchEvent(this, event); }

    isFocusable(el) {
        if (!el.isConnected || el.notRendered) return false;
        const own = el.getAttribute('tabindex');
        return (own !== null && !Number.isNaN(parseInt(own, 10))) || NATIVE_FOCUSABLE.has(el.tagName);
    }
    dropFocusIfInside(removed) {
        if (this.active && removed.contains(this.active)) this.active = null;
    }
    clearFocus() {
        const previous = this.active;
        this.active = null;
        if (previous) dispatchEvent(previous, new FakeEvent('blur'), false);
    }
    /** Chrome's focus fixup: the focused element is no longer focusable -> the focus is dropped at the next rendering update. */
    settle() {
        if (this.active && !this.isFocusable(this.active)) this.clearFocus();
    }
}

function node(doc, tag, attrs, children) {
    const e = doc.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) e.setAttribute(k, v);
    for (const c of children || []) e.appendChild(c);
    return e;
}

// ---- the page: one annotated grid, a heading that is not focusable, a text box that is ------------------------------

function buildCell(doc, rowId, date, chips) {
    return node(doc, 'td', { class: 'excel-calendar__cell', 'data-row-id': rowId, 'data-date': date, tabindex: '0' },
        chips.map(c => {
            // LEG-03: a person note: a text chip or a badge, flagged for the legacy details; it has no details type
            if (c.legacy) {
                const attrs = {
                    class: c.badge ? 'excel-calendar__text-entry' : 'excel-calendar__assignment',
                    'data-legacy-note': 'B', 'data-legacy-id': String(c.legacy)
                };
                // LEG-03 fix round 1: a badge may name its own scope (On-Call "all areas": each holder's own area)
                if (c.scope) attrs['data-legacy-scope'] = c.scope;
                // a chip with its own x (the grey remove button of a saved note chip)
                const kids = c.remove
                    ? [node(doc, 'button', { class: 'excel-calendar__remove-btn', type: 'button' })]
                    : [];
                return node(doc, c.tag || 'div', attrs, kids);
            }
            const attrs = { class: 'excel-calendar__assignment', 'data-details-type': c.type, 'data-user-id': String(c.userId) };
            if (c.id) attrs['data-details-id'] = String(c.id);
            if (c.tabindex !== undefined) attrs.tabindex = c.tabindex;
            return node(doc, c.tag || 'div', attrs);
        }));
}

function buildGrid(doc, opts) {
    const o = Object.assign({ scope: 'shifts:1', enabled: true, rows: null }, opts || {});
    const rows = o.rows || [
        ['user-7', '2026-12-20', [{ type: 'shift', id: 55, userId: 7 }]],
        ['user-8', '2026-12-21', [{ type: 'chore', id: 21, userId: 8 }]],
        ['user-9', '2026-12-22', [{ type: 'duty', id: 0, userId: 9 }]]      // an overlay chip: no id of its own
    ];
    const attrs = { class: 'excel-calendar' };
    // `annotated: false` = a grid with no annotation config (Overview, Team): it may still name a legacy-note scope (LEG-03)
    if (o.annotated !== false) attrs['data-annotation-scope'] = o.scope;
    if (o.annotated !== false && o.enabled) attrs['data-annotations-enabled'] = '';
    if (o.legacyScope) attrs['data-legacy-note-scope'] = o.legacyScope;
    const table = node(doc, 'table', {}, rows.map(r => node(doc, 'tr', {}, [buildCell(doc, r[0], r[1], r[2])])));
    return node(doc, 'div', attrs, [table]);
}

function makePage(opts) {
    const doc = new FakeDocument();
    const timers = [];
    const fetched = [];
    const o = opts || {};
    const sandbox = {
        document: doc,
        console: o.console || console,
        URLSearchParams,
        AbortController,
        Promise,
        AppLocalizer: Object.assign({}, o.localizer || {}),
        // By default the details never arrive: only the focus matters for most tests. A test that needs the popover's content
        // names `respond(url)`, which answers like fetch does (a response-like object, see jsonResponse).
        fetch: url => {
            fetched.push(String(url));
            return o.respond ? Promise.resolve(o.respond(String(url))) : new Promise(() => { });
        },
        getComputedStyle: () => ({ direction: 'ltr' }),
        setTimeout: fn => { timers.push(fn); return timers.length; },
        addEventListener() { },
        removeEventListener() { }
    };
    sandbox.window = sandbox;
    vm.createContext(sandbox);
    vm.runInContext(fs.readFileSync(MODULE_PATH, 'utf8'), sandbox, { filename: 'calendar-assignment-details.js' });

    const heading = node(doc, 'h1', { class: 'page-heading' });
    const textBox = node(doc, 'input', { id: 'search' });
    let grid = buildGrid(doc, opts);
    doc.body.appendChild(heading);
    doc.body.appendChild(textBox);
    doc.body.appendChild(grid);

    const page = {
        doc, sandbox, heading, textBox, fetched,
        get grid() { return grid; },
        api: sandbox.CalendarAssignmentDetails,
        cell(rowId, date) { return doc.querySelectorAll('.excel-calendar__cell').find(c => c.getAttribute('data-row-id') === rowId && c.getAttribute('data-date') === date) || null; },
        chip(rowId, date, index) { return page.cell(rowId, date).querySelectorAll('.excel-calendar__assignment')[index || 0]; },
        /** LEG-03: the person note (chip or badge) with this entry id in that cell of the page's own grid. */
        note(rowId, date, id) {
            const cell = page.grid.querySelectorAll('.excel-calendar__cell').find(c => c.getAttribute('data-row-id') === rowId && c.getAttribute('data-date') === date);
            return cell ? cell.querySelectorAll('[data-legacy-note="B"]').find(n => n.getAttribute('data-legacy-id') === String(id)) : undefined;
        },
        popover() { return doc.querySelector('.assignment-details'); },
        flush() { while (timers.length) timers.shift()(); },
        settle() { doc.settle(); },
        /** The first half of a press: mousedown listeners, then the browser's own focus change. The 0 ms timers have NOT run yet. */
        down(target, init) {
            const down = new FakeEvent('mousedown', init);
            dispatchEvent(target, down);
            if (!down.defaultPrevented) {
                let focusable = target;
                while (focusable && !(focusable.matches && doc.isFocusable(focusable))) focusable = focusable.parentNode;
                if (focusable && focusable !== doc.documentElement && focusable !== doc.body) focusable.focus(); else doc.clearFocus();
            }
            page.settle();
        },
        /** The second half: mouseup and click. */
        up(target, init) {
            dispatchEvent(target, new FakeEvent('mouseup', init));
            dispatchEvent(target, new FakeEvent('click', init));
            page.settle();
        },
        /** What the browser does for a press: mousedown listeners, then ITS focus change, then the 0 ms timers, then mouseup + click. */
        press(target, init) {
            page.down(target, init);
            page.flush();
            page.up(target, init);
            page.flush();
        },
        key(key) {
            dispatchEvent(doc.activeElement, new FakeEvent('keydown', { key }));
            page.settle();
            page.flush();
        },
        /** The grid root is replaced and nothing is announced (no popover is open to hear the event). */
        replaceGrid(freshGrid) {
            grid.replaceWith(freshGrid);
            grid = freshGrid;
            page.settle();
        },
        /** The in-place grid refresh of calendar-inline-edit.js: the grid root is replaced, then the event goes out. */
        refreshWith(freshGrid) {
            grid.replaceWith(freshGrid);
            grid = freshGrid;
            doc.dispatchEvent(new FakeEvent('calendar:grid-refreshed'));
            page.settle();
            page.flush();
        },
        /**
         * The in-place refresh of calendar-inline-edit.js (_doCalendarRefresh), in the order it does things: the grid root is
         * replaced, the cell that held the focus when the refresh STARTED is focused again if it is still there, and only
         * then does the event go out. `focusedCell` = [rowId, date] as noted at the start, or null (the focus was not in a cell).
         */
        refreshLikeInlineEdit(freshGrid, focusedCell) {
            grid.replaceWith(freshGrid);
            grid = freshGrid;
            if (focusedCell) {
                const cell = page.cell(focusedCell[0], focusedCell[1]);
                if (cell) cell.focus();
            }
            doc.dispatchEvent(new FakeEvent('calendar:grid-refreshed'));
            page.settle();
            page.flush();
        },
        who(el) {
            if (!el) return String(el);
            if (el === doc.body) return 'BODY';
            const known = { heading, textBox };
            for (const [name, v] of Object.entries(known)) if (v === el) return name;
            if (el.className.includes('assignment-details')) return 'popover';
            if (el.hasAttribute('data-legacy-note')) return 'note[' + el.getAttribute('data-legacy-id') + ']';
            if (el.className.includes('excel-calendar__assignment')) return 'chip[' + el.getAttribute('data-details-type') + ':' + (el.getAttribute('data-details-id') || 'overlay') + ']';
            if (el.className.includes('excel-calendar__cell')) return 'cell[' + el.getAttribute('data-row-id') + ' ' + el.getAttribute('data-date') + ']';
            if (el.className.includes('excel-calendar')) return 'grid';
            return el.tagName;
        },
        active() { return page.who(doc.activeElement); }
    };
    return page;
}

// ---- A. the DOM-free helpers ----------------------------------------------------------------------------------------

function helpers() { return require(MODULE_PATH); }

function bareDoc() {
    const doc = new FakeDocument();
    const div = (attrs) => doc.body.appendChild(node(doc, 'div', attrs));
    return { doc, div };
}

describe('A. focus helpers, exported for Node (no DOM of their own)', () => {
    it('focusIsLost: nothing, the body, the root element or a detached element count as lost; a connected element does not', () => {
        const { focusIsLost } = helpers();
        const { doc, div } = bareDoc();
        assert.equal(focusIsLost(doc), true, 'body is active');
        assert.equal(focusIsLost({ activeElement: null, body: doc.body, documentElement: doc.documentElement }), true);
        assert.equal(focusIsLost({ activeElement: doc.documentElement, body: doc.body, documentElement: doc.documentElement }), true);
        const gone = node(doc, 'div', { tabindex: '0' });
        assert.equal(focusIsLost({ activeElement: gone, body: doc.body, documentElement: doc.documentElement }), true, 'detached');
        const live = div({ tabindex: '0' });
        live.focus();
        assert.equal(focusIsLost(doc), false);
    });

    it('giveFocus: a plain element gets tabindex=-1, keeps it while focused, and loses it only on blur', () => {
        const { giveFocus } = helpers();
        const { doc, div } = bareDoc();
        const a = div({}), b = div({ tabindex: '0' });
        assert.equal(giveFocus(a, doc), true);
        doc.settle();
        assert.equal(doc.activeElement, a, 'focus is still on the element after the browser fixup');
        assert.equal(a.getAttribute('tabindex'), '-1');
        b.focus();
        assert.equal(a.hasAttribute('tabindex'), false, 'removed when the focus left');
    });

    it('giveFocus: the blur listener it adds is gone after the focus left (and still there after a window blur)', () => {
        const { giveFocus } = helpers();
        const { doc, div } = bareDoc();
        const a = div({}), b = div({ tabindex: '0' });
        const blurs = () => a.listeners.items.filter(l => l.type === 'blur').length;
        giveFocus(a, doc);
        assert.equal(blurs(), 1);
        a.dispatchEvent(new FakeEvent('blur'));            // the window lost focus: nothing to clean up yet
        assert.equal(blurs(), 1);
        b.focus();
        assert.equal(blurs(), 0, 'removed after use');
    });

    it('giveFocus: an element with a tabindex of its own keeps it, whatever it is', () => {
        const { giveFocus } = helpers();
        for (const own of ['0', '-1', '3']) {
            const { doc, div } = bareDoc();
            const a = div({ tabindex: own }), b = div({ tabindex: '0' });
            giveFocus(a, doc);
            b.focus();
            assert.equal(a.getAttribute('tabindex'), own, 'tabindex=' + own);
        }
    });

    it('giveFocus: a natively focusable element gets no tabindex', () => {
        const { giveFocus } = helpers();
        const { doc } = bareDoc();
        const button = doc.body.appendChild(node(doc, 'button'));
        assert.equal(giveFocus(button, doc), true);
        assert.equal(button.hasAttribute('tabindex'), false);
    });

    it('giveFocus: an element that cannot take focus returns false and leaves no tabindex behind', () => {
        const { giveFocus } = helpers();
        const { doc, div } = bareDoc();
        const hidden = div({});
        hidden.notRendered = true;
        assert.equal(giveFocus(hidden, doc), false);
        assert.equal(hidden.hasAttribute('tabindex'), false);
    });

    it('giveFocus: losing the WINDOW focus (a blur while the element is still the active one) does not strip the tabindex', () => {
        const { giveFocus } = helpers();
        const { doc, div } = bareDoc();
        const a = div({}), b = div({ tabindex: '0' });
        giveFocus(a, doc);
        a.dispatchEvent(new FakeEvent('blur'));            // the window lost focus: activeElement is still `a`
        doc.settle();
        assert.equal(a.getAttribute('tabindex'), '-1');
        assert.equal(doc.activeElement, a, 'still focused after the window comes back');
        b.focus();
        assert.equal(a.hasAttribute('tabindex'), false, 'a real blur removes it');
    });

    it('returnFocus: the opener first; then the same chip, its cell, the grid root, in that order', () => {
        const { returnFocus } = helpers();
        const { doc, div } = bareDoc();
        const stage = () => ({ chip: div({}), cell: div({ tabindex: '0' }), grid: div({}) });
        const call = (opener, e) => returnFocus({ doc, opener, refind: { chip: () => e.chip, cell: () => e.cell, grid: () => e.grid } });

        let e = stage();
        const live = div({});
        assert.equal(call(live, e), 'opener');
        assert.equal(doc.activeElement, live);

        const detached = node(doc, 'div');
        doc.clearFocus();
        e = stage();
        assert.equal(call(detached, e), 'chip');
        assert.equal(doc.activeElement, e.chip);

        doc.clearFocus();
        e = stage(); e.chip = null;
        assert.equal(call(detached, e), 'cell');
        assert.equal(doc.activeElement, e.cell);

        doc.clearFocus();
        e = stage(); e.chip = null; e.cell = null;
        assert.equal(call(detached, e), 'grid');
        assert.equal(doc.activeElement, e.grid);
        assert.equal(e.grid.getAttribute('tabindex'), '-1', 'a plain grid root gets the temporary tabindex');

        doc.clearFocus();
        e = stage(); e.chip = null; e.cell = null; e.grid = null;
        assert.equal(call(detached, e), 'none');
        assert.equal(doc.activeElement, doc.body, 'nothing to focus: the body, reported as none');
    });

    it('returnFocus: a candidate that does not accept focus is skipped for the next one, leaving no tabindex on it', () => {
        const { returnFocus } = helpers();
        const { doc, div } = bareDoc();
        const hiddenChip = div({});
        hiddenChip.notRendered = true;
        const cell = div({ tabindex: '0' });
        const result = returnFocus({ doc, opener: hiddenChip, refind: { chip: () => null, cell: () => cell, grid: () => null } });
        assert.equal(result, 'cell');
        assert.equal(hiddenChip.hasAttribute('tabindex'), false);
    });

    it('returnFocus: when the focus is somewhere else already it moves nothing and asks no one', () => {
        const { returnFocus } = helpers();
        const { doc, div } = bareDoc();
        const elsewhere = div({ tabindex: '0' }), opener = div({});
        elsewhere.focus();
        let asked = 0;
        const ask = () => { asked++; return null; };
        assert.equal(returnFocus({ doc, opener, refind: { chip: ask, cell: ask, grid: ask } }), 'kept');
        assert.equal(doc.activeElement, elsewhere);
        assert.equal(opener.hasAttribute('tabindex'), false);
        assert.equal(asked, 0);
    });

    it('returnFocus: no opener and no refind functions is not an error', () => {
        const { returnFocus } = helpers();
        const { doc } = bareDoc();
        assert.equal(returnFocus({ doc }), 'none');
        assert.equal(returnFocus({ doc, opener: null, refind: {} }), 'none');
    });
});

// ---- B. the module's own wiring ---------------------------------------------------------------------------------------

describe('B. the popover returns the focus to the element that opened it', () => {
    it('Escape: focus is on the chip (which has no tabindex of its own), and it stays there after the browser fixup', () => {
        const p = makePage();
        const chip = p.chip('user-7', '2026-12-20');
        p.press(chip);
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.active(), 'popover', 'while open, the focus is inside the popover');
        p.key('Escape');
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.active(), 'chip[shift:55]');
    });

    it('Escape: the chip keeps its temporary tabindex=-1 while it is focused and drops it when the focus leaves', () => {
        const p = makePage();
        const chip = p.chip('user-7', '2026-12-20');
        p.press(chip);
        p.key('Escape');
        assert.equal(chip.getAttribute('tabindex'), '-1');
        p.textBox.focus();
        assert.equal(chip.hasAttribute('tabindex'), false, 'gone after the blur');
        assert.equal(p.chip('user-8', '2026-12-21').hasAttribute('tabindex'), false);
    });

    it('close button: focus is on the chip', () => {
        const p = makePage();
        p.press(p.chip('user-8', '2026-12-21'));
        const close = p.popover().querySelector('.assignment-details__close');
        p.press(close);
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.active(), 'chip[chore:21]');
    });

    it('outside press on something that cannot take focus: focus is on the chip, although the browser cleared it first', () => {
        const p = makePage();
        p.press(p.chip('user-7', '2026-12-20'));
        p.press(p.heading);
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.active(), 'chip[shift:55]');
        assert.equal(p.api.lastFocusReturn(), 'opener');
    });

    it('outside press on a control that takes focus (a text box): the focus stays on that control', () => {
        const p = makePage();
        const chip = p.chip('user-7', '2026-12-20');
        p.press(chip);
        p.press(p.textBox);
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.active(), 'textBox');
        assert.equal(chip.hasAttribute('tabindex'), false, 'the chip was never touched');
        assert.equal(p.api.lastFocusReturn(), 'kept');
    });

    it('a second popover opened from another chip while one is open: focus returns to the SECOND chip', () => {
        const p = makePage();
        const first = p.chip('user-7', '2026-12-20'), second = p.chip('user-8', '2026-12-21');
        p.press(first);
        p.press(second);                                  // a press on another chip: closes the first, opens the second
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.active(), 'popover');
        p.key('Escape');
        assert.equal(p.active(), 'chip[chore:21]');
        assert.equal(first.hasAttribute('tabindex'), false, 'the first opener was left alone');
    });

    it('a second popover opened through the API (no press): focus returns to the second opener', () => {
        const p = makePage();
        const first = p.chip('user-7', '2026-12-20'), second = p.chip('user-8', '2026-12-21');
        p.press(first);
        p.api.open(second);
        p.key('Escape');
        assert.equal(p.active(), 'chip[chore:21]');
    });

    it('Escape while the focus is on something else (not lost) moves nothing', () => {
        const p = makePage();
        const chip = p.chip('user-7', '2026-12-20');
        p.press(chip);
        p.textBox.focus();                                // the popover is non-modal: the user can be elsewhere
        p.key('Escape');
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.active(), 'textBox');
        assert.equal(chip.hasAttribute('tabindex'), false);
    });

    it('a chip with a tabindex of its own, or a native control, keeps its markup', () => {
        for (const own of ['0', '-1']) {
            const p = makePage({ rows: [['user-7', '2026-12-20', [{ type: 'shift', id: 55, userId: 7, tabindex: own }]]] });
            const chip = p.chip('user-7', '2026-12-20');
            p.press(chip);
            p.key('Escape');
            assert.equal(p.active(), 'chip[shift:55]', 'tabindex=' + own);
            p.textBox.focus();
            assert.equal(chip.getAttribute('tabindex'), own);
        }
        const p = makePage({ rows: [['user-7', '2026-12-20', [{ type: 'shift', id: 55, userId: 7, tag: 'button' }]]] });
        const button = p.chip('user-7', '2026-12-20');
        p.api.open(button);
        p.key('Escape');
        assert.equal(p.doc.activeElement, button);
        assert.equal(button.hasAttribute('tabindex'), false);
    });

    it('the window losing focus does not strip the temporary tabindex (the chip would lose the focus when the window returns)', () => {
        const p = makePage();
        const chip = p.chip('user-7', '2026-12-20');
        p.press(chip);
        p.key('Escape');
        chip.dispatchEvent(new FakeEvent('blur'));       // window blur: chip is still document.activeElement
        p.settle();
        assert.equal(p.active(), 'chip[shift:55]');
        assert.equal(chip.getAttribute('tabindex'), '-1');
    });

    it('the blur listener of the temporary tabindex is removed after use: none is left on the chip', () => {
        const p = makePage();
        const chip = p.chip('user-7', '2026-12-20');
        const blurs = () => chip.listeners.items.filter(l => l.type === 'blur').length;
        for (let i = 0; i < 5; i++) {                     // open / Escape cycles never pile listeners up
            p.press(chip);
            p.key('Escape');
            assert.equal(blurs(), 1, 'cycle ' + i);
        }
        p.textBox.focus();
        assert.equal(blurs(), 0);
        assert.equal(chip.hasAttribute('tabindex'), false);
    });

    describe('lastFocusReturn() describes the CURRENT close, never an earlier one', () => {
        it('after Escape it says where the focus went; a new popover opening makes it null again', () => {
            const p = makePage();
            p.press(p.chip('user-7', '2026-12-20'));
            assert.equal(p.api.lastFocusReturn(), null, 'nothing has closed yet');
            p.key('Escape');
            assert.equal(p.api.lastFocusReturn(), 'opener');
            p.press(p.chip('user-8', '2026-12-21'));
            assert.equal(p.api.isOpen(), true);
            assert.equal(p.api.lastFocusReturn(), null, 'the earlier close is not this popover\'s');
        });

        it('an outside press with its 0 ms restore still pending reads null, then the result of that restore', () => {
            const p = makePage();
            const chip = p.chip('user-7', '2026-12-20');
            p.press(chip);
            p.key('Escape');
            assert.equal(p.api.lastFocusReturn(), 'opener');
            p.press(chip);                                  // opens again
            p.down(p.heading);                              // the press closes it; the browser cleared the focus; restore pending
            assert.equal(p.api.isOpen(), false);
            assert.equal(p.api.lastFocusReturn(), null, 'not the Escape from before');
            p.flush();
            assert.equal(p.api.lastFocusReturn(), 'opener');
            assert.equal(p.active(), 'chip[shift:55]');
        });

        it('a late 0 ms restore of an earlier press does not leave its answer for the next close to find', () => {
            const p = makePage();
            p.press(p.chip('user-7', '2026-12-20'));        // A open
            p.down(p.chip('user-8', '2026-12-21'));         // press on chip B: A closes, restore pending
            p.up(p.chip('user-8', '2026-12-21'));           // the click opens B BEFORE the timer ran
            assert.equal(p.api.isOpen(), true);
            p.flush();                                      // the timer runs late: the focus is in B's popover ('kept')
            p.down(p.heading);                              // B closes by a press of its own, restore pending
            assert.equal(p.api.lastFocusReturn(), null, 'the answer of the earlier press is gone');
            p.flush();
            assert.equal(p.api.lastFocusReturn(), 'opener');
            assert.equal(p.active(), 'chip[chore:21]');
        });
    });

    it('outside press, and the grid is replaced before the 0 ms restore runs: focus goes to the NEW chip of the same cell', () => {
        const p = makePage();
        p.press(p.chip('user-7', '2026-12-20'));
        p.down(p.heading);                                  // popover closed by the press, focus cleared, restore pending
        assert.equal(p.api.isOpen(), false);
        const oldChip = p.chip('user-7', '2026-12-20');
        p.replaceGrid(buildGrid(p.doc));                    // the refresh lands in between: no popover is left to hear the event
        assert.equal(oldChip.isConnected, false);
        p.flush();
        assert.equal(p.active(), 'chip[shift:55]');
        assert.equal(p.doc.activeElement, p.chip('user-7', '2026-12-20'), 'the NEW element');
        assert.equal(p.api.lastFocusReturn(), 'chip');
    });

    describe('a page with two views that reuse the same row ids and dates', () => {
        const sameCell = [['user-7', '2026-12-20', [{ type: 'shift', id: 55, userId: 7 }]]];
        const emptyCell = [['user-7', '2026-12-20', []]];
        const otherRow = [['user-8', '2026-12-21', [{ type: 'chore', id: 21, userId: 8 }]]];
        /** The shift chip (user-7, 2026-12-20) of the page's OWN grid: `p.chip` would find the first match in the whole document. */
        const ownChip = (p) => p.grid.querySelectorAll('.excel-calendar__assignment')[0];
        /** A grid of ANOTHER view (scope chores:1) that comes FIRST in the document and reuses the row id and date. */
        function withViewBefore(p, rows) {
            const other = buildGrid(p.doc, { scope: 'chores:1', rows });
            p.doc.body.insertBefore(other, p.grid);
            return other;
        }

        it('the chip is gone: the cell of the opener\'s own view takes the focus, not the same-named cell of the other view', () => {
            const p = makePage();
            const other = withViewBefore(p, emptyCell);
            p.press(ownChip(p));
            assert.equal(p.api.isOpen(), true);
            p.refreshWith(buildGrid(p.doc, { rows: emptyCell }));
            const own = p.grid.querySelectorAll('.excel-calendar__cell')[0];
            assert.equal(p.doc.activeElement === own, true, 'the focus is on the cell of the opener\'s own view');
            assert.equal(p.doc.activeElement === other.querySelectorAll('.excel-calendar__cell')[0], false, 'not on the other view\'s cell');
            assert.equal(p.api.lastFocusReturn(), 'cell');
        });

        it('the chip is there again: it is found in its own view, not the identical chip of the other view', () => {
            const p = makePage();
            const other = withViewBefore(p, sameCell);
            p.press(ownChip(p));
            p.refreshWith(buildGrid(p.doc, { rows: sameCell }));
            const own = p.grid.querySelectorAll('.excel-calendar__assignment')[0];
            assert.equal(p.doc.activeElement === own, true, 'the focus is on the chip of the opener\'s own view');
            assert.equal(p.doc.activeElement === other.querySelectorAll('.excel-calendar__assignment')[0], false, 'not on the other view\'s chip');
            assert.equal(p.api.lastFocusReturn(), 'chip');
        });

        it('the row is gone from its own view: the grid root of that view, never a cell of the other view', () => {
            const p = makePage();
            const other = withViewBefore(p, sameCell);
            p.press(ownChip(p));
            p.refreshWith(buildGrid(p.doc, { rows: otherRow }));
            assert.equal(p.doc.activeElement === p.grid, true, 'the focus is on the grid root of the opener\'s own view');
            assert.equal(p.doc.activeElement === other.querySelectorAll('.excel-calendar__cell')[0], false, 'not on the other view\'s cell');
            assert.equal(p.api.lastFocusReturn(), 'grid');
        });
    });

    describe('grid refreshed while the popover is open', () => {
        const gridOf = (p, rows) => buildGrid(p.doc, { rows });
        const rowA = ['user-7', '2026-12-20', [{ type: 'shift', id: 55, userId: 7 }]];
        const rowB = ['user-8', '2026-12-21', [{ type: 'chore', id: 21, userId: 8 }]];

        it('an event with the chip still in the document: back to the chip', () => {
            const p = makePage();
            p.press(p.chip('user-7', '2026-12-20'));
            p.doc.dispatchEvent(new FakeEvent('calendar:grid-refreshed'));
            p.settle();
            assert.equal(p.api.isOpen(), false);
            assert.equal(p.active(), 'chip[shift:55]');
            assert.equal(p.api.lastFocusReturn(), 'opener');
        });

        it('the grid was replaced and the same chip is in its cell again: focus goes to the new chip', () => {
            const p = makePage();
            p.press(p.chip('user-7', '2026-12-20'));
            p.refreshWith(gridOf(p, [rowA, rowB]));
            assert.equal(p.api.isOpen(), false);
            assert.equal(p.active(), 'chip[shift:55]');
            assert.equal(p.api.lastFocusReturn(), 'chip');
            assert.equal(p.doc.activeElement, p.chip('user-7', '2026-12-20'), 'the NEW element, not the detached one');
        });

        it('an overlay chip (no id) is found again by its kind and person', () => {
            const p = makePage();
            p.press(p.chip('user-9', '2026-12-22'));
            p.refreshWith(buildGrid(p.doc));
            assert.equal(p.active(), 'chip[duty:overlay]');
            assert.equal(p.api.lastFocusReturn(), 'chip');
        });

        it('two chips share the cell: the one that opened the popover is found again, not the first of its kind', () => {
            const rows = [['user-7', '2026-12-20', [{ type: 'shift', id: 55, userId: 7 }, { type: 'shift', id: 56, userId: 7 }, { type: 'duty', id: 0, userId: 9 }, { type: 'duty', id: 0, userId: 10 }]]];
            const byId = makePage({ rows });
            byId.press(byId.chip('user-7', '2026-12-20', 1));
            byId.refreshWith(gridOf(byId, rows));
            assert.equal(byId.active(), 'chip[shift:56]');
            assert.equal(byId.doc.activeElement, byId.chip('user-7', '2026-12-20', 1));

            const overlay = makePage({ rows });
            overlay.press(overlay.chip('user-7', '2026-12-20', 3));
            overlay.refreshWith(gridOf(overlay, rows));
            assert.equal(overlay.doc.activeElement, overlay.chip('user-7', '2026-12-20', 3));
            assert.equal(overlay.doc.activeElement.getAttribute('data-user-id'), '10');
        });

        it('the chip is gone but its cell is there: focus goes to the cell, which is already a tab stop', () => {
            const p = makePage();
            p.press(p.chip('user-7', '2026-12-20'));
            p.refreshWith(gridOf(p, [['user-7', '2026-12-20', []], rowB]));
            assert.equal(p.active(), 'cell[user-7 2026-12-20]');
            assert.equal(p.api.lastFocusReturn(), 'cell');
            assert.equal(p.cell('user-7', '2026-12-20').getAttribute('tabindex'), '0', 'its own tabindex is untouched');
        });

        it('the row is gone: focus goes to the grid root of the same view, with a temporary tabindex that blur removes', () => {
            const p = makePage();
            p.press(p.chip('user-7', '2026-12-20'));
            p.refreshWith(gridOf(p, [rowB]));
            assert.equal(p.active(), 'grid');
            assert.equal(p.api.lastFocusReturn(), 'grid');
            assert.equal(p.grid.getAttribute('tabindex'), '-1');
            p.textBox.focus();
            assert.equal(p.grid.hasAttribute('tabindex'), false);
        });

        it('the cell exists but cannot take focus (hidden): the grid root takes it', () => {
            const p = makePage();
            p.press(p.chip('user-7', '2026-12-20'));
            const next = buildGrid(p.doc, { rows: [['user-7', '2026-12-20', []]] });
            next.querySelectorAll('.excel-calendar__cell')[0].notRendered = true;
            p.refreshWith(next);
            assert.equal(p.active(), 'grid');
        });

        it('nothing of the view is left: no error, the body, and the module says so', () => {
            const p = makePage();
            p.press(p.chip('user-7', '2026-12-20'));
            p.refreshWith(node(p.doc, 'div', { class: 'not-a-calendar' }));
            assert.equal(p.api.isOpen(), false);
            assert.equal(p.active(), 'BODY');
            assert.equal(p.api.lastFocusReturn(), 'none');
        });
    });

    it('a grid without the switch attribute is not touched: no popover, no request, no focus change', () => {
        const p = makePage({ enabled: false });
        const chip = p.chip('user-7', '2026-12-20');
        p.press(chip);
        assert.equal(p.api.isOpen(), false);
        assert.deepEqual(p.fetched, []);
        assert.equal(chip.hasAttribute('tabindex'), false);
        assert.equal(p.active(), 'cell[user-7 2026-12-20]', 'the press focused the cell, as before');
    });
});

// ---- C. LEG-03: the person notes (the grey text chips and the badges) that open their details get the focus back too ----

describe('C. a legacy person note (a text chip or a badge, on every view) gets the focus back like any other opener', () => {
    // One cell with two notes and a shift chip; a second cell with another note. Entry ids are the notes' own.
    const NOTE_ROWS = [
        ['user-7', '2026-12-20', [{ legacy: 501 }, { legacy: 502, badge: true, tag: 'span' }, { type: 'shift', id: 55, userId: 7 }]],
        ['user-8', '2026-12-21', [{ legacy: 503 }]]
    ];
    const SCOPE_ONLY = [['user-8', '2026-12-21', [{ legacy: 503 }]]];
    // The two kinds of grid the server renders: one with an annotation config (Shifts, Chores, On-Call: both scope
    // attributes, the same value) and one with only the legacy scope (Overview, Team, until they get a config).
    const VIEWS = [
        ['annotated grid (Shifts / Chores / On-Call)', { scope: 'shifts:1:1', legacyScope: 'shifts:1:1' }],
        ['legacy-scope-only grid (Overview / Team)', { annotated: false, scope: 'overview:5', legacyScope: 'overview:5' }]
    ];
    const OPENERS = [['text chip', 501], ['badge', 502]];
    const gridOf = (p, view, rows) => buildGrid(p.doc, Object.assign({}, view, { rows }));

    for (const [viewName, view] of VIEWS) {
        for (const [openerName, id] of OPENERS) {
            describe(viewName + ' - ' + openerName, () => {
                const page = () => makePage(Object.assign({}, view, { rows: NOTE_ROWS }));
                const open = (p) => { const n = p.note('user-7', '2026-12-20', id); p.press(n); return n; };

                it('a click opens the details of exactly that note (LegacyNote?type=B&id=&scope=), focus inside the popover', () => {
                    const p = page();
                    open(p);
                    assert.equal(p.api.isOpen(), true);
                    assert.equal(p.fetched.length, 1);
                    const q = new URLSearchParams(p.fetched[0].split('?')[1]);
                    assert.equal(p.fetched[0].split('?')[0], '/Api/Calendar/Annotations/LegacyNote');
                    assert.equal(q.get('type'), 'B');
                    assert.equal(q.get('id'), String(id));
                    assert.equal(q.get('scope'), view.scope);
                    assert.equal(p.active(), 'popover');
                });

                it('Escape: the focus is on the note (temporary tabindex=-1, gone after the blur)', () => {
                    const p = page();
                    const n = open(p);
                    p.key('Escape');
                    assert.equal(p.api.isOpen(), false);
                    assert.equal(p.active(), 'note[' + id + ']');
                    assert.equal(p.api.lastFocusReturn(), 'opener');
                    assert.equal(n.getAttribute('tabindex'), '-1');
                    p.textBox.focus();
                    assert.equal(n.hasAttribute('tabindex'), false, 'not left behind');
                });

                it('close button: the focus is on the note', () => {
                    const p = page();
                    open(p);
                    p.press(p.popover().querySelector('.assignment-details__close'));
                    assert.equal(p.active(), 'note[' + id + ']');
                });

                it('outside press on something that takes no focus: the focus is on the note, although the browser cleared it first', () => {
                    const p = page();
                    open(p);
                    p.press(p.heading);
                    assert.equal(p.api.isOpen(), false);
                    assert.equal(p.active(), 'note[' + id + ']');
                    assert.equal(p.api.lastFocusReturn(), 'opener');
                });

                it('outside press on a text box: the focus stays there (nothing is stolen)', () => {
                    const p = page();
                    open(p);
                    p.press(p.textBox);
                    assert.equal(p.active(), 'textBox');
                    assert.equal(p.api.lastFocusReturn(), 'kept');
                });

                it('grid refresh, the note is still there: the NEW element of the same note takes the focus', () => {
                    const p = page();
                    open(p);
                    p.refreshWith(gridOf(p, view, NOTE_ROWS));
                    assert.equal(p.api.isOpen(), false);
                    assert.equal(p.active(), 'note[' + id + ']');
                    assert.equal(p.doc.activeElement, p.note('user-7', '2026-12-20', id), 'the NEW element, not the detached one');
                    assert.equal(p.api.lastFocusReturn(), 'chip');
                });

                it('grid refresh, the note was deleted (the Delete button of the popover): its cell takes the focus, a tab stop of its own', () => {
                    const p = page();
                    open(p);
                    const remaining = NOTE_ROWS.map(r => r[0] === 'user-7' ? [r[0], r[1], r[2].filter(c => c.legacy !== id)] : r);
                    p.refreshWith(gridOf(p, view, remaining));
                    assert.equal(p.active(), 'cell[user-7 2026-12-20]');
                    assert.equal(p.api.lastFocusReturn(), 'cell');
                    assert.equal(p.cell('user-7', '2026-12-20').getAttribute('tabindex'), '0', 'its own tabindex is untouched');
                });

                it('grid refresh, the whole row is gone: the grid root of the same view, temporary tabindex removed on blur', () => {
                    const p = page();
                    open(p);
                    p.refreshWith(gridOf(p, view, SCOPE_ONLY));
                    assert.equal(p.active(), 'grid');
                    assert.equal(p.api.lastFocusReturn(), 'grid');
                    assert.equal(p.grid.getAttribute('tabindex'), '-1');
                    p.textBox.focus();
                    assert.equal(p.grid.hasAttribute('tabindex'), false);
                });

                it('grid refresh into something that is no calendar: no error, the body, and the module says so', () => {
                    const p = page();
                    open(p);
                    p.refreshWith(node(p.doc, 'div', { class: 'not-a-calendar' }));
                    assert.equal(p.active(), 'BODY');
                    assert.equal(p.api.lastFocusReturn(), 'none');
                });
            });
        }
    }

    it('two notes share a cell: the one that opened the popover is found again by its entry id, not the first note of the cell', () => {
        const p = makePage(Object.assign({}, VIEWS[1][1], { rows: NOTE_ROWS }));
        p.press(p.note('user-7', '2026-12-20', 502));
        p.refreshWith(gridOf(p, VIEWS[1][1], NOTE_ROWS));
        assert.equal(p.api.lastFocusReturn(), 'chip');
        assert.equal(p.doc.activeElement, p.note('user-7', '2026-12-20', 502));
        assert.equal(p.doc.activeElement === p.note('user-7', '2026-12-20', 501), false);
    });

    it('a note and a shift chip share a cell: a note is never mistaken for the shift chip, nor the shift chip for a note', () => {
        const p = makePage(Object.assign({}, VIEWS[0][1], { rows: NOTE_ROWS }));
        const shiftChip = () => p.chip('user-7', '2026-12-20', 1);      // the text chip of the note is the first .excel-calendar__assignment
        p.press(p.note('user-7', '2026-12-20', 501));
        p.key('Escape');
        p.press(shiftChip());
        assert.equal(p.api.isOpen(), true, 'the shift chip still opens the assignment details');
        p.refreshWith(gridOf(p, VIEWS[0][1], NOTE_ROWS));
        assert.equal(p.active(), 'chip[shift:55]');
    });

    it('opening a shift chip from an open note popover: the SHIFT chip becomes the opener', () => {
        const p = makePage(Object.assign({}, VIEWS[0][1], { rows: NOTE_ROWS }));
        const note = p.note('user-7', '2026-12-20', 501);
        p.press(note);
        p.press(p.chip('user-7', '2026-12-20', 1));
        p.key('Escape');
        assert.equal(p.active(), 'chip[shift:55]');
        assert.equal(note.hasAttribute('tabindex'), false, 'the first opener holds nothing');
    });

    describe('a page with two views that reuse the same row ids, dates and entry ids', () => {
        const view = VIEWS[1][1];
        /** A grid of ANOTHER view (scope overview:9) that comes FIRST in the document and reuses the rows. */
        function withViewBefore(p, rows) {
            const other = buildGrid(p.doc, { annotated: false, scope: 'overview:9', legacyScope: 'overview:9', rows });
            p.doc.body.insertBefore(other, p.grid);
            return other;
        }
        const emptyCell = [['user-7', '2026-12-20', []]];

        it('the note is there again: it is found in its own view, not the identical note of the other view', () => {
            const p = makePage(Object.assign({}, view, { rows: NOTE_ROWS }));
            const other = withViewBefore(p, NOTE_ROWS);
            p.press(p.note('user-7', '2026-12-20', 501));
            p.refreshWith(gridOf(p, view, NOTE_ROWS));
            assert.equal(p.doc.activeElement, p.note('user-7', '2026-12-20', 501));
            assert.equal(other.contains(p.doc.activeElement), false, 'not the other view\'s note');
            assert.equal(p.api.lastFocusReturn(), 'chip');
        });

        it('the note is gone: the cell of its own view takes the focus, never the same-named cell of the other view', () => {
            const p = makePage(Object.assign({}, view, { rows: NOTE_ROWS }));
            const other = withViewBefore(p, emptyCell);
            p.press(p.note('user-7', '2026-12-20', 501));
            p.refreshWith(gridOf(p, view, emptyCell));
            assert.equal(p.grid.contains(p.doc.activeElement), true);
            assert.equal(p.api.lastFocusReturn(), 'cell');
            assert.equal(other.contains(p.doc.activeElement), false);
        });

        it('the row is gone from its own view: the grid root of that view, never a cell of the other view', () => {
            const p = makePage(Object.assign({}, view, { rows: NOTE_ROWS }));
            const other = withViewBefore(p, NOTE_ROWS);
            p.press(p.note('user-7', '2026-12-20', 501));
            p.refreshWith(gridOf(p, view, SCOPE_ONLY));
            assert.equal(p.doc.activeElement === p.grid, true);
            assert.equal(other.contains(p.doc.activeElement), false);
            assert.equal(p.api.lastFocusReturn(), 'grid');
        });
    });

    it('a grid without a legacy scope never opens a note: no popover, no request, no focus change', () => {
        const p = makePage({ rows: NOTE_ROWS });                       // an annotated grid whose notes carry the flag but no scope root
        const n = p.cell('user-7', '2026-12-20').querySelectorAll('[data-legacy-note="B"]')[0];
        p.press(n);
        assert.equal(p.api.isOpen(), false);
        assert.deepEqual(p.fetched, []);
        assert.equal(n.hasAttribute('tabindex'), false);
        assert.equal(p.active(), 'cell[user-7 2026-12-20]');
    });
});

// ---- D. LEG-03 fix round 1: delete from the popover (focus, failure), the details the popover shows, per-badge scope ----------

function jsonResponse(body, status) {
    const code = status || 200;
    return { ok: code >= 200 && code < 300, status: code, json: () => Promise.resolve(body) };
}

/** Lets every pending promise settle (the fetch -> json -> render chain of the popover): one macrotask drains the microtasks. */
const later = () => new Promise(resolve => setImmediate(resolve));

const noteBody = (extra) => Object.assign({
    type: 'B', id: 501, scope: 'shifts:1:1', date: '2026-12-20', text: 'Left early', authorName: 'Carol', authorDeleted: false,
    createdAt: '2026-12-12T09:30:00', subject: { id: 7, name: 'Alice' }, actions: { canDelete: true, canEdit: false }
}, extra || {});

describe('D. LEG-03 fix round 1', () => {
    const ROWS = [
        ['user-7', '2026-12-20', [{ legacy: 501 }, { legacy: 502, badge: true, tag: 'span' }]],
        ['user-8', '2026-12-21', [{ legacy: 503 }]]
    ];
    const VIEW = { scope: 'shifts:1:1', legacyScope: 'shifts:1:1' };
    const pageD = (extra) => makePage(Object.assign({ rows: ROWS, respond: () => jsonResponse(noteBody()) }, VIEW, extra || {}));
    const gridD = (p, rows) => buildGrid(p.doc, Object.assign({}, VIEW, { rows }));
    const without = (id) => ROWS.map(r => r[0] === 'user-7' ? [r[0], r[1], r[2].filter(c => c.legacy !== id)] : r);
    const buttonNamed = (p, text) => p.popover().querySelectorAll('button').find(b => b.textContent === text);

    async function openNote(p, id) {
        const n = p.note('user-7', '2026-12-20', id);
        p.press(n);
        await later();
        return n;
    }

    /** The two steps of Delete: the first button asks, the second one confirms. */
    async function confirmDelete(p) {
        p.press(buttonNamed(p, 'Delete note'));
        p.press(buttonNamed(p, 'Delete'));
        await later();
    }

    /**
     * deleteTextEntry as calendar-inline-edit.js has it: an async function that POSTs and reports a failure with a toast and
     * nothing more; on success it toasts and calls triggerCalendarRefresh() WITHOUT awaiting it. That refresh starts by noting
     * the cell that holds the focus, right then (_doCalendarRefresh), and swaps the grid later (the test finishes it with
     * refreshLikeInlineEdit). `outcome`: 'ok' | '403' | '404' | 'network'.
     */
    function deleteStub(p, outcome) {
        const s = { calls: [], toasts: [], refreshStarted: false, noted: undefined };
        s.fn = async function deleteTextEntry(id) {
            s.calls.push(id);
            await Promise.resolve();                         // the POST
            if (outcome !== 'ok') { s.toasts.push('error:' + outcome); return; }
            s.toasts.push('success');
            const active = p.doc.activeElement;
            const cell = active && active.closest ? active.closest('.excel-calendar__cell') : null;
            s.refreshStarted = true;
            s.noted = cell ? [cell.getAttribute('data-row-id'), cell.getAttribute('data-date')] : null;
        };
        return s;
    }

    // ---- I-1: the order of the delete flow ------------------------------------------------------------------------------

    describe('Delete from the popover (the real order: the popover closes, THEN the delete runs)', () => {
        it('the refresh the delete starts notes the opener\'s cell, so the swapped-in cell has the focus afterwards', async () => {
            const p = pageD();
            const s = deleteStub(p, 'ok');
            p.sandbox.deleteTextEntry = s.fn;
            await openNote(p, 501);

            await confirmDelete(p);

            assert.deepEqual(s.calls, [501]);
            assert.equal(p.api.isOpen(), false);
            assert.equal(s.refreshStarted, true);
            assert.deepEqual(s.noted, ['user-7', '2026-12-20'], 'the focus was back on the note when the refresh noted it, not still in the popover');
            p.refreshLikeInlineEdit(gridD(p, without(501)), s.noted);
            assert.equal(p.active(), 'cell[user-7 2026-12-20]', 'the focus is not on the body');
            assert.equal(p.api.lastFocusReturn(), 'kept', 'the refresh itself gave the cell the focus: the module says so, not "opener"');
        });

        it('the cell is gone after the refresh (the whole row left the grid): the grid root takes the focus, never the body', async () => {
            const p = pageD();
            const s = deleteStub(p, 'ok');
            p.sandbox.deleteTextEntry = s.fn;
            await openNote(p, 501);
            await confirmDelete(p);

            p.refreshLikeInlineEdit(gridD(p, [ROWS[1]]), s.noted);

            assert.equal(p.active(), 'grid');
            assert.equal(p.api.lastFocusReturn(), 'grid');
        });

        it('the same note is still there after the refresh: it takes the focus', async () => {
            const p = pageD();
            const s = deleteStub(p, 'ok');
            p.sandbox.deleteTextEntry = s.fn;
            await openNote(p, 501);
            await confirmDelete(p);

            p.refreshLikeInlineEdit(gridD(p, ROWS), null);       // a refresh that kept the note and could not refocus a cell

            assert.equal(p.active(), 'note[501]');
            assert.equal(p.api.lastFocusReturn(), 'chip');
        });

        it('the follow-up is one-shot: a later refresh does not pull the focus back after it was lost again', async () => {
            const p = pageD();
            const s = deleteStub(p, 'ok');
            p.sandbox.deleteTextEntry = s.fn;
            await openNote(p, 501);
            await confirmDelete(p);
            p.refreshLikeInlineEdit(gridD(p, without(501)), s.noted);
            assert.equal(p.active(), 'cell[user-7 2026-12-20]');
            // The focus is lost again WITHOUT a key or a mouse press (those would disarm the net by themselves, N-1), so what
            // is tested here is only that the first refresh used the follow-up up.
            p.doc.clearFocus();
            assert.equal(p.active(), 'BODY');

            p.refreshLikeInlineEdit(gridD(p, without(501)), null);

            assert.equal(p.active(), 'BODY', 'a spent follow-up does not run again');
            assert.equal(p.api.lastFocusReturn(), 'kept', 'and it did not rewrite what the first refresh answered');
        });

        it('opening another popover disarms the follow-up: that popover\'s own refresh handling answers, once', async () => {
            const p = pageD();
            const s = deleteStub(p, '403');
            p.sandbox.deleteTextEntry = s.fn;
            await openNote(p, 501);
            await confirmDelete(p);                               // failed: the follow-up is armed, no refresh came
            p.press(p.note('user-8', '2026-12-21', 503));
            await later();
            assert.equal(p.api.isOpen(), true);

            p.refreshWith(gridD(p, ROWS));

            assert.equal(p.api.lastFocusReturn(), 'chip', 'the open popover restored the focus; nothing ran over it afterwards');
            assert.equal(p.active(), 'note[503]');
        });
    });

    describe('N-3: opening another popover from code disarms the follow-up (no press is there to do it)', () => {
        it('a popover opened and closed by code, then a lost focus and a refresh: the old follow-up does not run', async () => {
            const p = pageD();
            const s = deleteStub(p, '403');
            p.sandbox.deleteTextEntry = s.fn;
            await openNote(p, 501);
            await confirmDelete(p);                               // failed: the follow-up is armed, no refresh came
            p.api.open(p.note('user-8', '2026-12-21', 503));      // from code: no mousedown, no keydown
            await later();
            assert.equal(p.api.isOpen(), true);
            p.api.close();
            p.doc.clearFocus();

            p.refreshWith(gridD(p, ROWS));

            assert.equal(p.active(), 'BODY', 'the follow-up of the earlier delete belongs to a popover that is long gone');
        });
    });

    describe('Delete that fails: feedback and focus', () => {
        for (const outcome of ['403', '404', 'network']) {
            it('a ' + outcome + ' answer: the popover closes, the focus is on the note, the page\'s own toast is the feedback, no refresh', async () => {
                const p = pageD();
                const s = deleteStub(p, outcome);
                p.sandbox.deleteTextEntry = s.fn;
                const note = await openNote(p, 501);

                await confirmDelete(p);

                assert.deepEqual(s.toasts, ['error:' + outcome], 'deleteTextEntry reports a failure itself, once');
                assert.equal(s.refreshStarted, false);
                assert.equal(p.api.isOpen(), false);
                assert.equal(p.doc.activeElement, note);
                assert.equal(p.api.lastFocusReturn(), 'opener');
            });
        }

        it('deleteTextEntry rejects (a bug, not a server answer): reported through handleApiError, popover closed, focus on the note', async () => {
            const p = pageD();
            const reported = [];
            p.sandbox.deleteTextEntry = async () => { throw new Error('boom'); };
            p.sandbox.handleApiError = (response, error) => reported.push([response, error && error.message]);
            const note = await openNote(p, 501);

            await confirmDelete(p);

            assert.deepEqual(reported, [[null, 'boom']]);
            assert.equal(p.api.isOpen(), false);
            assert.equal(p.doc.activeElement, note);
        });

        it('deleteTextEntry throws at once: the same, and nothing escapes the click handler', async () => {
            const p = pageD();
            const reported = [];
            p.sandbox.deleteTextEntry = () => { throw new Error('sync'); };
            p.sandbox.handleApiError = (response, error) => reported.push(error && error.message);
            const note = await openNote(p, 501);

            await confirmDelete(p);

            assert.deepEqual(reported, ['sync']);
            assert.equal(p.doc.activeElement, note);
        });

        it('a rejection with no handleApiError on the page: logged, popover closed, focus on the note, nothing thrown', async () => {
            const warns = [];
            const p = pageD({ console: { warn: (...a) => warns.push(a), log() { }, error() { } } });
            p.sandbox.deleteTextEntry = async () => { throw new Error('boom'); };
            const note = await openNote(p, 501);

            await confirmDelete(p);

            assert.equal(warns.length, 1);
            assert.equal(p.doc.activeElement, note);
        });

        it('deleteTextEntry is not available: nothing closes, the popover says the note could not be deleted, the focus stays inside it', async () => {
            const warns = [];
            const p = pageD({ console: { warn: (...a) => warns.push(a), log() { }, error() { } }, localizer: { LegacyNote_DeleteFailed: 'Could not delete (localized)' } });
            await openNote(p, 501);

            await confirmDelete(p);

            assert.equal(p.api.isOpen(), true);
            assert.equal(p.popover().textContent.includes('Could not delete (localized)'), true);
            assert.equal(p.popover().querySelectorAll('[role="alert"]').length > 0, true, 'announced to a screen reader');
            assert.equal(p.popover().contains(p.doc.activeElement), true, 'the focus did not fall to the body');
            assert.equal(warns.length, 1);
        });

        it('...with no localized string the message is the English default', async () => {
            const p = pageD({ console: { warn() { }, log() { }, error() { } } });
            await openNote(p, 501);

            await confirmDelete(p);

            assert.equal(p.popover().textContent.includes('The note could not be deleted.'), true);
        });
    });

    // ---- M-4: what the popover offers, and in which steps -----------------------------------------------------------------

    describe('Delete is offered by the server\'s verdict, behind a confirmation', () => {
        const CASES = [
            ['canDelete true', noteBody(), true],
            ['canDelete false', noteBody({ actions: { canDelete: false, canEdit: false } }), false],
            ['no actions at all', noteBody({ actions: undefined }), false],
            ['canDelete the string "true"', noteBody({ actions: { canDelete: 'true' } }), false],
            ['canDelete the number 1', noteBody({ actions: { canDelete: 1 } }), false]
        ];
        for (const [name, body, offered] of CASES) {
            it(name + ': Delete is ' + (offered ? '' : 'not ') + 'offered', async () => {
                const p = pageD({ respond: () => jsonResponse(body) });
                await openNote(p, 501);

                assert.equal(!!buttonNamed(p, 'Delete note'), offered);
                assert.equal(p.popover().querySelectorAll('.assignment-details__actions').length, offered ? 1 : 0);
            });
        }

        it('the first press only asks: nothing is deleted, the question is announced, the focus is on Cancel', async () => {
            const p = pageD();
            const s = deleteStub(p, 'ok');
            p.sandbox.deleteTextEntry = s.fn;
            await openNote(p, 501);

            p.press(buttonNamed(p, 'Delete note'));
            await later();

            assert.deepEqual(s.calls, [], 'no request yet');
            assert.equal(p.api.isOpen(), true);
            assert.equal(p.popover().textContent.includes('Delete this note? This cannot be undone.'), true);
            assert.equal(p.popover().querySelectorAll('[role="alert"]').length, 1);
            assert.equal(p.doc.activeElement, buttonNamed(p, 'Cancel'), 'the safe choice has the focus');
            assert.equal(!!buttonNamed(p, 'Delete'), true, 'the confirmation button is there');
        });

        it('Cancel deletes nothing, closes the popover and puts the focus back on the note', async () => {
            const p = pageD();
            const s = deleteStub(p, 'ok');
            p.sandbox.deleteTextEntry = s.fn;
            const note = await openNote(p, 501);
            p.press(buttonNamed(p, 'Delete note'));

            p.press(buttonNamed(p, 'Cancel'));
            await later();

            assert.deepEqual(s.calls, []);
            assert.equal(p.api.isOpen(), false);
            assert.equal(p.doc.activeElement, note);
        });

        it('only the confirmation deletes, and it deletes the note the popover is about', async () => {
            const p = pageD({ respond: () => jsonResponse(noteBody({ id: 502 })) });
            const s = deleteStub(p, 'ok');
            p.sandbox.deleteTextEntry = s.fn;
            await openNote(p, 502);

            await confirmDelete(p);

            assert.deepEqual(s.calls, [502]);
        });
    });

    describe('A press on the chip\'s own x', () => {
        const REMOVABLE = [['user-7', '2026-12-20', [{ legacy: 601, remove: true }]]];

        it('does not open the details: the x keeps its own meaning (no popover, no request)', () => {
            const p = makePage(Object.assign({ rows: REMOVABLE }, VIEW));
            const x = p.cell('user-7', '2026-12-20').querySelectorAll('.excel-calendar__remove-btn')[0];

            p.press(x);

            assert.equal(p.api.isOpen(), false);
            assert.deepEqual(p.fetched, []);
        });

        it('...while a press on the chip itself does', () => {
            const p = makePage(Object.assign({ rows: REMOVABLE }, VIEW));

            p.press(p.note('user-7', '2026-12-20', 601));

            assert.equal(p.api.isOpen(), true);
            assert.equal(p.fetched.length, 1);
        });
    });

    // ---- M-3: the title -------------------------------------------------------------------------------------------------------

    describe('The popover of a person note is titled "Legacy note" (R126)', () => {
        it('with the Annotation_LegacyNote string of the page, as the dialog name and the header', async () => {
            const p = pageD({ localizer: { Annotation_LegacyNote: 'Legacy note (localized)', AssignmentDetails_Dialog: 'Assignment (localized)' } });

            await openNote(p, 501);

            assert.equal(p.popover().getAttribute('aria-label'), 'Legacy note (localized)');
            assert.equal(p.popover().querySelectorAll('.assignment-details__kind')[0].textContent, 'Legacy note (localized)');
        });

        it('with no localized string the English default is "Legacy note"', async () => {
            const p = pageD();

            await openNote(p, 501);

            assert.equal(p.popover().getAttribute('aria-label'), 'Legacy note');
        });

        it('an assignment chip of the same page keeps its own title', () => {
            const p = makePage({ rows: [['user-7', '2026-12-20', [{ legacy: 501 }, { type: 'shift', id: 55, userId: 7 }]]], scope: 'shifts:1:1', legacyScope: 'shifts:1:1' });

            p.press(p.chip('user-7', '2026-12-20', 1));

            assert.equal(p.popover().getAttribute('aria-label'), 'Assignment details');
        });
    });

    describe('What the popover shows', () => {
        it('the note is text: markup in the text or in the names is never parsed', async () => {
            const body = noteBody({ text: '<img src=x onerror=alert(1)>', subject: { id: 7, name: '<b>Alice</b>' }, authorName: '<i>Carol</i>' });
            const p = pageD({ respond: () => jsonResponse(body) });

            await openNote(p, 501);

            const popover = p.popover();
            assert.equal(popover.querySelectorAll('img').length, 0);
            assert.equal(popover.querySelectorAll('b').length + popover.querySelectorAll('i').length, 0);
            assert.equal(popover.textContent.includes('<img src=x onerror=alert(1)>'), true);
            assert.equal(popover.textContent.includes('<b>Alice</b>'), true);
            assert.equal(popover.textContent.includes('Written by: <i>Carol</i>'), true);
        });

        it('a note that could not be loaded says so (404) and offers nothing', async () => {
            const p = pageD({ respond: () => jsonResponse({}, 404), localizer: { LegacyNote_LoadFailed: 'Not loaded (localized)' } });

            await openNote(p, 501);

            assert.equal(p.popover().textContent.includes('Not loaded (localized)'), true);
            assert.equal(p.popover().querySelectorAll('button').filter(b => b.textContent === 'Delete note').length, 0);
        });
    });

    // ---- R126b: On-Call "all areas" -------------------------------------------------------------------------------------------

    describe('A badge that names its own scope (On-Call "all areas": each holder\'s own area)', () => {
        const ALL_AREAS = { annotated: false, legacyScope: 'onduty:all' };
        const BADGES = [['dutytype-0', '2026-12-20', [
            { legacy: 701, badge: true, tag: 'span', scope: 'onduty:2' },
            { legacy: 702, badge: true, tag: 'span', scope: 'onduty:5' },
            { legacy: 703, badge: true, tag: 'span' }
        ]]];
        const pageAll = (extra) => makePage(Object.assign({ rows: BADGES }, ALL_AREAS, extra || {}));
        const scopeOf = (p) => new URLSearchParams(p.fetched[p.fetched.length - 1].split('?')[1]).get('scope');

        it('opens under its own scope, whatever the grid names', () => {
            const p = pageAll();

            p.press(p.cell('dutytype-0', '2026-12-20').querySelectorAll('[data-legacy-id="701"]')[0]);
            assert.equal(scopeOf(p), 'onduty:2');
            p.key('Escape');
            p.press(p.cell('dutytype-0', '2026-12-20').querySelectorAll('[data-legacy-id="702"]')[0]);
            assert.equal(scopeOf(p), 'onduty:5');
        });

        it('a badge without one opens under the grid\'s scope (every other view)', () => {
            const p = pageAll({ legacyScope: 'overview:5' });

            p.press(p.cell('dutytype-0', '2026-12-20').querySelectorAll('[data-legacy-id="703"]')[0]);

            assert.equal(scopeOf(p), 'overview:5');
        });

        it('a malformed own scope opens nothing: no popover, no request, and no fallback to the grid\'s scope', () => {
            const p = makePage(Object.assign({ rows: [['dutytype-0', '2026-12-20', [{ legacy: 704, badge: true, tag: 'span', scope: 'onduty:2 x' }]]] }, ALL_AREAS));

            p.press(p.cell('dutytype-0', '2026-12-20').querySelectorAll('[data-legacy-id="704"]')[0]);

            assert.equal(p.api.isOpen(), false);
            assert.deepEqual(p.fetched, []);
        });

        it('the focus goes back to that badge after Escape and after a refresh (the view is the grid, not the badge\'s scope)', () => {
            const p = pageAll();
            const badge = () => p.cell('dutytype-0', '2026-12-20').querySelectorAll('[data-legacy-id="701"]')[0];
            p.press(badge());
            p.key('Escape');
            assert.equal(p.doc.activeElement, badge());
            assert.equal(p.api.lastFocusReturn(), 'opener');

            p.press(badge());
            p.refreshWith(buildGrid(p.doc, Object.assign({ rows: BADGES }, ALL_AREAS)));

            assert.equal(p.doc.activeElement, badge());
            assert.equal(p.api.lastFocusReturn(), 'chip');
        });
    });

    // ---- N-1: the safety net after a FAILED delete ends with the user's next key or mouse press -----------------------------------

    describe('N-1: after a failed delete, the next key or mouse press ends the follow-up (it never pulls the focus back)', () => {
        async function failedDelete(outcome) {
            const p = pageD();
            const s = deleteStub(p, outcome || '403');
            p.sandbox.deleteTextEntry = s.fn;
            const note = await openNote(p, 501);
            await confirmDelete(p);
            assert.equal(p.doc.activeElement, note);
            assert.equal(p.api.lastFocusReturn(), 'opener');
            return p;
        }

        it('403, then a press on a heading that takes no focus, then a refresh: the focus stays on the body', async () => {
            const p = await failedDelete('403');

            p.press(p.heading);
            assert.equal(p.active(), 'BODY');
            p.refreshWith(gridD(p, ROWS));                        // someone else's edit, a SignalR echo

            assert.equal(p.active(), 'BODY', 'where the user\'s own press put the focus');
            assert.equal(p.api.lastFocusReturn(), 'opener', 'nothing moved the focus after the close, so nothing rewrote the answer');
        });

        it('403, then a key press, then a refresh: the focus is not pulled onto the note', async () => {
            const p = await failedDelete('403');

            p.key('Tab');
            p.refreshWith(gridD(p, ROWS));

            assert.equal(p.active(), 'BODY');
            assert.equal(p.api.lastFocusReturn(), 'opener');
        });

        it('the same for a 404 and for a network failure', async () => {
            for (const outcome of ['404', 'network']) {
                const p = await failedDelete(outcome);
                p.press(p.heading);
                p.refreshWith(gridD(p, ROWS));
                assert.equal(p.active(), 'BODY', outcome);
            }
        });

        it('with no key or press at all, a refresh still catches a focus that was lost: the net works until the user acts', async () => {
            const p = await failedDelete('403');

            p.refreshWith(gridD(p, ROWS));

            assert.equal(p.active(), 'note[501]');
            assert.equal(p.api.lastFocusReturn(), 'chip');
        });

        it('a held key (auto-repeat of the Enter that confirmed) is not the user acting: the net stays', async () => {
            const p = await failedDelete('403');

            p.note('user-7', '2026-12-20', 501).dispatchEvent(new FakeEvent('keydown', { key: 'Enter', repeat: true }));
            p.refreshWith(gridD(p, ROWS));

            assert.equal(p.active(), 'note[501]');
        });

        it('the echo of the confirming double-click is not the user acting: the net stays for the refresh that follows', async () => {
            const p = pageD();
            const s = deleteStub(p, '403');
            p.sandbox.deleteTextEntry = s.fn;
            p.sandbox.__now = 1000;
            vm.runInContext('Date.now = function () { return __now; };', p.sandbox);
            await openNote(p, 501);
            p.press(buttonNamed(p, 'Delete note'));
            p.press(buttonNamed(p, 'Delete'), { detail: 1 });
            await later();

            p.down(p.heading, { detail: 2 });                     // the second press of the double-click: swallowed (it cannot move the focus)
            p.flush();
            p.refreshWith(gridD(p, ROWS));

            assert.equal(p.active(), 'note[501]', 'the net was not ended by the echo');
        });

        it('a successful delete: the press of the user before the refresh ends the net too, and the page\'s own refresh decides', async () => {
            const p = pageD();
            const s = deleteStub(p, 'ok');
            p.sandbox.deleteTextEntry = s.fn;
            await openNote(p, 501);
            await confirmDelete(p);
            p.press(p.heading);                                   // the user clicked away before the refresh landed

            p.refreshLikeInlineEdit(gridD(p, without(501)), null);

            assert.equal(p.active(), 'BODY', 'not this module\'s business any more');
        });
    });

    // ---- N-2: a double-click on the confirming Delete ---------------------------------------------------------------------------

    describe('N-2: the second press of a double-click on the confirming Delete does not fall through to the grid', () => {
        /** Date.now inside the page's context, set by the test: the guard lasts about half a second. */
        function clock(p, start) {
            p.sandbox.__now = start;
            vm.runInContext('Date.now = function () { return __now; };', p.sandbox);
            return { set(ms) { p.sandbox.__now = ms; } };
        }

        async function confirmed(opts) {
            const p = pageD();
            const s = deleteStub(p, 'ok');
            p.sandbox.deleteTextEntry = s.fn;
            const time = clock(p, 1000);
            await openNote(p, 501);
            p.press(buttonNamed(p, 'Delete note'));
            p.press(buttonNamed(p, 'Delete'), { detail: 1 });     // the first click of the double-click: the popover leaves with it
            await later();
            assert.equal(p.api.isOpen(), false);
            return Object.assign({ p, s, time }, opts || {});
        }

        it('the second press lands on the chip that was under the popover and is swallowed: one POST, nothing opens, the focus stays', async () => {
            const { p, s } = await confirmed();
            const under = p.note('user-8', '2026-12-21', 503);
            const before = p.active();
            const fetches = p.fetched.length;

            p.press(under, { detail: 2 });
            await later();

            assert.deepEqual(s.calls, [501], 'exactly one POST');
            assert.equal(p.api.isOpen(), false, 'the note underneath did not open');
            assert.equal(p.fetched.length, fetches, 'and nothing was asked of the server');
            assert.equal(p.active(), before, 'and the focus did not move');
        });

        it('every event of the echo is stopped: mousedown, mouseup, click and dblclick never reach the grid', async () => {
            const { p } = await confirmed();
            const under = p.note('user-8', '2026-12-21', 503);
            const reached = [];
            for (const type of ['mousedown', 'mouseup', 'click', 'dblclick']) under.addEventListener(type, () => reached.push(type));

            for (const type of ['mousedown', 'mouseup', 'click', 'dblclick']) {
                const event = new FakeEvent(type, { detail: 2 });
                under.dispatchEvent(event);
                assert.equal(event.defaultPrevented, true, type + ' is default-prevented (it cannot move the focus either)');
            }

            assert.deepEqual(reached, [], 'none of them reached the element underneath');
        });

        it('a later deliberate click is not blocked: the same double-click half a second later opens the note', async () => {
            const { p, time } = await confirmed();
            time.set(1000 + 700);

            p.press(p.note('user-8', '2026-12-21', 503), { detail: 2 });

            assert.equal(p.api.isOpen(), true);
        });

        it('a new single click inside the window is not swallowed (it is a new press, not the echo) and ends the guard', async () => {
            const { p, time } = await confirmed();
            time.set(1000 + 100);
            const under = p.note('user-8', '2026-12-21', 503);

            p.press(under, { detail: 1 });
            await later();
            assert.equal(p.api.isOpen(), true);
            p.key('Escape');
            p.press(under, { detail: 2 });                        // a double-click of the user's own, still inside the first window

            assert.equal(p.api.isOpen(), true, 'the guard of the first confirmation is gone');
        });

        it('a new single press inside the window ends the guard even when it opens nothing (a press on the page heading)', async () => {
            const { p, time } = await confirmed();
            time.set(1000 + 100);

            p.press(p.heading, { detail: 1 });
            p.press(p.note('user-8', '2026-12-21', 503), { detail: 2 });    // the user's own double-click, still inside the first window

            assert.equal(p.api.isOpen(), true);
        });

        it('the guard removes its own listeners at the first event after its window is over, whatever that event is', async () => {
            const { p, time } = await confirmed();
            const guardListeners = () => p.doc.listeners.items.filter(l => l.capture && ['mouseup', 'click', 'dblclick'].includes(l.type)).length;
            assert.ok(guardListeners() > 0, 'in force right after the confirmation');
            time.set(1000 + 700);

            p.heading.dispatchEvent(new FakeEvent('mouseup', { detail: 2 }));   // not a mousedown: only the end of the window can remove it

            assert.equal(guardListeners(), 0, 'nothing of the confirmation stays registered on the document');
        });

        it('with no confirmation before it, a double-click on a note opens it as usual', async () => {
            const p = pageD();
            clock(p, 1000);

            p.press(p.note('user-8', '2026-12-21', 503), { detail: 2 });

            assert.equal(p.api.isOpen(), true);
        });

        it('the decision is a pure function: an echo is a press with detail above 1 within the window', () => {
            const core = helpers();
            assert.equal(core.isEchoOfDoubleClick(2, 0), true);
            assert.equal(core.isEchoOfDoubleClick(3, core.ECHO_WINDOW_MS), true);
            assert.equal(core.isEchoOfDoubleClick(2, core.ECHO_WINDOW_MS + 1), false);
            assert.equal(core.isEchoOfDoubleClick(1, 10), false);
            assert.equal(core.isEchoOfDoubleClick(0, 10), false);
            assert.equal(core.isEchoOfDoubleClick(undefined, 10), false);
            assert.equal(core.isEchoOfDoubleClick(2, -5), false, 'a clock that went backwards is never an echo');
        });
    });
});
