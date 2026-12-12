'use strict';
/**
 * A very small fake DOM for the Cell Notes mount tests (tests/js/cell-notes-view.test.js, cell-notes-wiring.test.js). It
 * implements only what wwwroot/js/calendar-cell-notes.js uses, and follows the browser rules that matter to the panel:
 *   - an element that is removed from the document while it holds the focus loses it (document.activeElement becomes body);
 *   - moving a focused element with insertBefore / appendChild also blurs it (that is why the mount must not move the textarea);
 *   - textContent = '' / text replaces every child with one text node; textarea.value is a property, not an attribute;
 *   - there is deliberately NO innerHTML / insertAdjacentHTML / outerHTML: a module that uses them fails the test.
 */

class FakeEvent {
    constructor(type, init) {
        this.type = type;
        this.defaultPrevented = false;
        this.cancelBubble = false;
        this.target = null;
        this.key = undefined;
        this.shiftKey = false;
        this.ctrlKey = false;
        this.metaKey = false;
        this.altKey = false;
        this.isComposing = false;
        Object.assign(this, init || {});
    }
    preventDefault() { this.defaultPrevented = true; }
    stopPropagation() { this.cancelBubble = true; }
}

// ---- a minimal selector engine: tag, .class, #id, [attr], [attr="v"], compound, descendant (space), comma lists ------------

function matchesSimple(el, simple) {
    const parts = simple.match(/(\[[^\]]+\]|[.#]?[A-Za-z0-9_-]+|\*)/g) || [];
    for (const part of parts) {
        if (part === '*') continue;
        if (part[0] === '.') { if (!el.className.split(/\s+/).includes(part.slice(1))) return false; }
        else if (part[0] === '#') { if (el.id !== part.slice(1)) return false; }
        else if (part[0] === '[') {
            const m = /^\[([^=\]]+)(?:=(?:"([^"]*)"|'([^']*)'|([^\]]*)))?\]$/.exec(part);
            const name = m[1];
            const value = m[2] !== undefined ? m[2] : m[3] !== undefined ? m[3] : m[4];
            if (!el.hasAttribute(name)) return false;
            if (value !== undefined && el.getAttribute(name) !== value) return false;
        } else if (el.tagName.toLowerCase() !== part.toLowerCase()) return false;
    }
    return true;
}

function matchesSelector(el, selector) {
    return selector.split(',').some((alt) => {
        const chain = alt.trim().split(/\s+/);
        if (!matchesSimple(el, chain[chain.length - 1])) return false;
        let at = el.parentNode;
        for (let i = chain.length - 2; i >= 0; i--) {
            while (at && !(at.nodeType === 1 && matchesSimple(at, chain[i]))) at = at.parentNode;
            if (!at) return false;
            at = at.parentNode;
        }
        return true;
    });
}

class FakeText {
    constructor(doc, data) { this.nodeType = 3; this.ownerDocument = doc; this.data = String(data); this.parentNode = null; }
    get textContent() { return this.data; }
}

class FakeElement {
    constructor(doc, tag) {
        this.nodeType = 1;
        this.ownerDocument = doc;
        this.tagName = String(tag).toUpperCase();
        this.attrs = new Map();
        this.childNodes = [];
        this.parentNode = null;
        this.listeners = [];
        this._value = '';
        this.style = {};
    }
    // ---- attributes
    setAttribute(name, value) { this.attrs.set(name, String(value)); }
    getAttribute(name) { return this.attrs.has(name) ? this.attrs.get(name) : null; }
    hasAttribute(name) { return this.attrs.has(name); }
    removeAttribute(name) { this.attrs.delete(name); }
    getAttributeNames() { return Array.from(this.attrs.keys()); }
    get className() { return this.getAttribute('class') || ''; }
    set className(v) { this.setAttribute('class', v); }
    get id() { return this.getAttribute('id') || ''; }
    set id(v) { this.setAttribute('id', v); }
    get hidden() { return this.hasAttribute('hidden'); }
    set hidden(v) { if (v) this.setAttribute('hidden', ''); else this.removeAttribute('hidden'); }
    get value() { return this._value; }
    set value(v) { this._value = String(v); }
    // ---- tree
    get children() { return this.childNodes.filter((n) => n.nodeType === 1); }
    get firstChild() { return this.childNodes[0] || null; }
    get textContent() { return this.childNodes.map((n) => n.textContent).join(''); }
    set textContent(text) {
        this.childNodes.forEach((n) => this._detached(n));
        this.childNodes = [];
        if (String(text) !== '') {
            const t = new FakeText(this.ownerDocument, text);
            t.parentNode = this;
            this.childNodes.push(t);
        }
    }
    _detached(node) {
        node.parentNode = null;
        const doc = this.ownerDocument;
        if (doc && doc.activeElement && (doc.activeElement === node || (node.nodeType === 1 && node.contains(doc.activeElement)))) doc.activeElement = doc.body;
    }
    contains(other) {
        for (let n = other; n; n = n.parentNode) if (n === this) return true;
        return false;
    }
    appendChild(node) { return this.insertBefore(node, null); }
    insertBefore(node, ref) {
        if (node.parentNode) node.parentNode.removeChild(node);
        const at = ref ? this.childNodes.indexOf(ref) : this.childNodes.length;
        this.childNodes.splice(at < 0 ? this.childNodes.length : at, 0, node);
        node.parentNode = this;
        return node;
    }
    removeChild(node) {
        const at = this.childNodes.indexOf(node);
        if (at < 0) throw new Error('removeChild: not a child');
        this.childNodes.splice(at, 1);
        this._detached(node);
        return node;
    }
    remove() { if (this.parentNode) this.parentNode.removeChild(this); }
    matches(selector) { return matchesSelector(this, selector); }
    closest(selector) {
        for (let n = this; n && n.nodeType === 1; n = n.parentNode) if (matchesSelector(n, selector)) return n;
        return null;
    }
    querySelectorAll(selector) { return findAll(this, (n) => matchesSelector(n, selector)); }
    querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
    get isConnected() { for (let n = this; n; n = n.parentNode) if (n.nodeType === 9) return true; return false; }
    get classList() {
        const el = this;
        const names = () => el.className.split(/\s+/).filter(Boolean);
        return {
            add(c) { if (!names().includes(c)) el.className = names().concat(c).join(' '); },
            remove(c) { el.className = names().filter((x) => x !== c).join(' '); },
            contains(c) { return names().includes(c); }
        };
    }
    // ---- events
    addEventListener(type, fn, options) {
        const capture = options === true || !!(options && options.capture);
        if (!this.listeners.some((l) => l.type === type && l.fn === fn && l.capture === capture)) this.listeners.push({ type, fn, capture });
    }
    removeEventListener(type, fn, options) {
        const capture = options === true || !!(options && options.capture);
        this.listeners = this.listeners.filter((l) => !(l.type === type && l.fn === fn && l.capture === capture));
    }
    dispatch(event) {
        event.target = event.target || this;
        const path = [];
        for (let n = this; n; n = n.parentNode) path.push(n);
        if (this.ownerDocument) path.push(this.ownerDocument);
        for (const n of path.slice().reverse()) {
            for (const l of (n.listeners || []).filter((x) => x.type === event.type && x.capture)) l.fn.call(n, event);
            if (event.cancelBubble) return event;
        }
        for (const n of path) {
            for (const l of (n.listeners || []).filter((x) => x.type === event.type && !x.capture)) l.fn.call(n, event);
            if (event.cancelBubble) return event;
        }
        return event;
    }
    focus() {
        const doc = this.ownerDocument;
        if (!doc.isFocusable(this)) return;
        const previous = doc.activeElement;
        if (previous === this) return;
        doc.activeElement = this;
        if (previous && previous.dispatch) previous.dispatch(new FakeEvent('blur'));
        this.dispatch(new FakeEvent('focus'));
    }
    blur() { if (this.ownerDocument.activeElement === this) this.ownerDocument.activeElement = this.ownerDocument.body; }
}

class FakeDocument {
    constructor() {
        this.nodeType = 9;
        this.listeners = [];
        this.body = new FakeElement(this, 'body');
        this.documentElement = new FakeElement(this, 'html');
        this.documentElement.parentNode = this;
        this.documentElement.appendChild(this.body);
        this.readyState = 'complete';
        this.activeElement = this.body;
        this.defaultView = { innerWidth: 1280, matchMedia: () => ({ matches: false }) };
    }
    createElement(tag) { return new FakeElement(this, tag); }
    getElementById(id) { return findAll(this.documentElement, (n) => n.id === id)[0] || null; }
    querySelectorAll(selector) { return findAll(this.documentElement, (n) => matchesSelector(n, selector)); }
    querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
    dispatchEvent(event) { event.target = event.target || this; for (const l of this.listeners.filter((x) => x.type === event.type)) l.fn.call(this, event); return true; }
    createTextNode(text) { return new FakeText(this, text); }
    addEventListener(type, fn, options) { FakeElement.prototype.addEventListener.call(this, type, fn, options); }
    removeEventListener(type, fn, options) { FakeElement.prototype.removeEventListener.call(this, type, fn, options); }
    isFocusable(el) {
        if (!this.body.contains(el) || el.hasAttribute('disabled') || el.hasAttribute('hidden')) return false;
        return ['BUTTON', 'TEXTAREA', 'INPUT', 'A', 'SELECT'].includes(el.tagName) ? !(el.tagName === 'A' && !el.hasAttribute('href')) : el.hasAttribute('tabindex');
    }
}

/** Every element below `root` (depth first, document order) for which `test` is true. */
function findAll(root, test) {
    const out = [];
    (function walk(n) {
        for (const c of n.childNodes) {
            if (c.nodeType !== 1) continue;
            if (test(c)) out.push(c);
            walk(c);
        }
    })(root);
    return out;
}

module.exports = { FakeDocument, FakeElement, FakeEvent, FakeText, findAll };
