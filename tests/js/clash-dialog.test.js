'use strict';
// UI-06: wwwroot/js/calendar-clash-dialog.js — the pure rules (what may be chosen, what is sent, what is carried over when
// the dialog asks again) and the dialog itself over a small fake document (structure, keyboard, focus, text as text).
const test = require('node:test');
const assert = require('node:assert');
const { jsPath, settle } = require('./helpers');

const clash = require(jsPath('calendar-clash-dialog.js'));

const ANCHOR = { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100 };
const FREE = {
    changeId: 31, op: 'freeTextSet', anchor: ANCHOR,
    live: { text: 'theirs <b>', version: 6, updatedByName: 'Dana', updatedAt: '2026-12-14T08:00:00Z', deleted: false },
    draft: { text: 'mine' }, keepLiveOnly: false
};
const VANISHED = { changeId: 32, op: 'noteEdit', anchor: ANCHOR, live: null, draft: { text: 'my edit' }, keepLiveOnly: true };
const DELETED = {
    changeId: 33, op: 'noteDelete', anchor: ANCHOR,
    live: { text: '', version: 4, updatedByName: 'Omer', updatedAt: '2026-12-14T09:00:00Z', deleted: true },
    draft: { text: null }, keepLiveOnly: true
};

// ---- pure rules ----------------------------------------------------------------------------------------------------------

test('resolutionsOf: Use draft carries the live version shown; Keep live carries none; an unanswered clash gives null', () => {
    assert.strictEqual(clash.resolutionsOf([FREE], {}), null);
    assert.deepStrictEqual(clash.resolutionsOf([FREE], { 31: 'useDraft' }), [{ changeId: 31, choice: 'useDraft', liveVersion: 6 }]);
    assert.deepStrictEqual(clash.resolutionsOf([FREE], { 31: 'keepLive' }), [{ changeId: 31, choice: 'keepLive' }]);
    assert.strictEqual(clash.resolutionsOf([FREE], { 31: 'somethingElse' }), null);
});

test('resolutionsOf: a keep-live-only clash (vanished or deleted note) can never be answered Use draft', () => {
    assert.strictEqual(clash.resolutionsOf([VANISHED], { 32: 'useDraft' }), null);
    assert.deepStrictEqual(clash.resolutionsOf([VANISHED, DELETED], { 32: 'keepLive', 33: 'keepLive' }),
        [{ changeId: 32, choice: 'keepLive' }, { changeId: 33, choice: 'keepLive' }]);
});

test('resolutionsOf: Use draft without a live version to echo is not an answer', () => {
    const odd = Object.assign({}, FREE, { live: { text: 'x', deleted: false } });
    assert.strictEqual(clash.resolutionsOf([odd], { 31: 'useDraft' }), null);
});

test('initialChoices: nothing is preselected the first time; asked again, an answer is kept only for a clash whose live version is the one that was shown', () => {
    assert.deepStrictEqual(clash.initialChoices([FREE, VANISHED]), {});
    const other = Object.assign({}, FREE, { changeId: 40 });
    const moved = Object.assign({}, FREE, { live: Object.assign({}, FREE.live, { version: 7 }) });
    const previous = { 31: { choice: 'useDraft', seenVersion: 6 }, 40: { choice: 'keepLive', seenVersion: 6 }, 32: { choice: 'keepLive', seenVersion: null } };
    assert.deepStrictEqual(clash.initialChoices([moved, other, VANISHED], previous), { 40: 'keepLive', 32: 'keepLive' },
        'the clash that moved again (31) must be answered again; the vanished note is still vanished');
});

// ---- the dialog over a fake document ------------------------------------------------------------------------------------

function fakeDocument() {
    function element(tag) {
        const el = {
            tagName: String(tag).toUpperCase(), children: [], attributes: {}, listeners: {}, parentNode: null, style: {},
            textContent: '', disabled: false, checked: false, hidden: false, focused: 0,
            setAttribute(name, value) { this.attributes[name] = String(value); },
            getAttribute(name) { return Object.prototype.hasOwnProperty.call(this.attributes, name) ? this.attributes[name] : null; },
            removeAttribute(name) { delete this.attributes[name]; },
            appendChild(child) { child.parentNode = this; this.children.push(child); return child; },
            remove() { if (this.parentNode) { const i = this.parentNode.children.indexOf(this); if (i !== -1) this.parentNode.children.splice(i, 1); this.parentNode = null; } },
            addEventListener(type, fn) { (this.listeners[type] || (this.listeners[type] = [])).push(fn); },
            removeEventListener(type, fn) { const l = this.listeners[type] || []; const i = l.indexOf(fn); if (i !== -1) l.splice(i, 1); },
            fire(type, event) { const e = Object.assign({ type, target: this, defaultPrevented: false, preventDefault() { this.defaultPrevented = true; }, stopPropagation() {} }, event || {}); (this.listeners[type] || []).slice().forEach((fn) => fn(e)); return e; },
            focus() { this.focused++; doc.activeElement = this; },
            contains(other) { for (let n = other; n; n = n.parentNode) if (n === this) return true; return false; },
            set innerHTML(v) { throw new Error('the dialog must not use innerHTML'); }
        };
        return el;
    }
    const doc = {
        createElement: element,
        activeElement: null,
        listeners: {},
        addEventListener(type, fn) { (this.listeners[type] || (this.listeners[type] = [])).push(fn); },
        removeEventListener(type, fn) { const l = this.listeners[type] || []; const i = l.indexOf(fn); if (i !== -1) l.splice(i, 1); },
        documentElement: { getAttribute: () => 'rtl', lang: 'he' }
    };
    doc.body = element('body');
    return doc;
}

function all(root, test) {
    const out = [];
    (function walk(node) { if (test(node)) out.push(node); node.children.forEach(walk); })(root);
    return out;
}
const byClass = (root, name) => all(root, (n) => (n.attributes.class || '').split(' ').indexOf(name) !== -1);
const textOf = (root) => all(root, () => true).map((n) => n.textContent).join('|');

function open(clashes, context) {
    const doc = fakeDocument();
    const opener = doc.createElement('button');
    doc.activeElement = opener;
    const dialog = clash.createDialog({ document: doc, describeAnchor: (a) => a.kind + ' ' + a.date });
    const promise = dialog.choose(clashes, context);
    const root = byClass(doc.body, 'cal-clash')[0];
    return { doc, opener, promise, root, radios: () => all(root, (n) => n.tagName === 'INPUT'), confirm: () => byClass(root, 'cal-clash__confirm')[0], cancel: () => byClass(root, 'cal-clash__cancel')[0] };
}

function pick(radio) { radio.checked = true; radio.fire('change'); }

test('dialog: a modal dialog with both texts, who and when, as TEXT; Confirm is disabled until every clash has an answer', async () => {
    const d = open([FREE]);
    assert.strictEqual(d.root.attributes.role, 'dialog');
    assert.strictEqual(d.root.attributes['aria-modal'], 'true');
    assert.ok(d.root.attributes['aria-labelledby']);
    assert.strictEqual(d.root.attributes.dir, 'rtl', 'the dialog follows the page direction');
    const text = textOf(d.root);
    assert.ok(text.indexOf('theirs <b>') !== -1 && text.indexOf('mine') !== -1 && text.indexOf('Dana') !== -1);
    assert.ok(byClass(d.root, 'cal-clash__text').every((n) => n.attributes.dir === 'auto'), 'user text keeps its own direction');
    assert.strictEqual(d.radios().length, 2);
    assert.strictEqual(d.confirm().disabled, true);
    assert.ok(d.radios().every((r) => !r.checked), 'no answer is preselected');

    pick(d.radios().find((r) => r.attributes.value === 'useDraft'));
    assert.strictEqual(d.confirm().disabled, false);
    d.confirm().fire('click');
    assert.deepStrictEqual(await d.promise, [{ changeId: 31, choice: 'useDraft', liveVersion: 6 }]);
    assert.strictEqual(byClass(d.doc.body, 'cal-clash').length, 0, 'the dialog is removed');
    assert.strictEqual(d.doc.activeElement, d.opener, 'focus goes back to where it was');
});

test('dialog: a vanished or deleted note offers Keep live only, and says why', async () => {
    const d = open([VANISHED, DELETED]);
    assert.deepStrictEqual(d.radios().map((r) => r.attributes.value), ['keepLive', 'keepLive']);
    assert.strictEqual(byClass(d.root, 'cal-clash__only').length, 2);
    assert.strictEqual(d.confirm().disabled, true, 'even a single possible answer is the user\'s to give');
    d.radios().forEach(pick);
    d.confirm().fire('click');
    assert.deepStrictEqual(await d.promise, [{ changeId: 32, choice: 'keepLive' }, { changeId: 33, choice: 'keepLive' }]);
});

test('dialog: Escape and Cancel resolve null (nothing is committed); a click on Confirm while incomplete does nothing', async () => {
    const a = open([FREE]);
    a.confirm().fire('click');
    await settle(1);
    assert.strictEqual(byClass(a.doc.body, 'cal-clash').length, 1);
    a.root.fire('keydown', { key: 'Escape' });
    assert.strictEqual(await a.promise, null);

    const b = open([FREE]);
    b.cancel().fire('click');
    assert.strictEqual(await b.promise, null);
    assert.strictEqual(byClass(b.doc.body, 'cal-clash').length, 0);
});

test('dialog: focus starts inside and Tab never leaves it', () => {
    const d = open([FREE]);
    assert.ok(d.root.contains(d.doc.activeElement), 'focus moved into the dialog');
    const first = d.radios()[0];
    const last = d.cancel();
    d.doc.activeElement = last;
    assert.strictEqual(d.root.fire('keydown', { key: 'Tab', shiftKey: false, target: last }).defaultPrevented, true);
    assert.strictEqual(d.doc.activeElement, first);
    assert.strictEqual(d.root.fire('keydown', { key: 'Tab', shiftKey: true, target: first }).defaultPrevented, true);
    assert.strictEqual(d.doc.activeElement, last);
    // The second radio of the first group (reached with the arrow keys) is the same tab stop: Shift+Tab wraps too.
    const second = d.radios()[1];
    d.doc.activeElement = second;
    assert.strictEqual(d.root.fire('keydown', { key: 'Tab', shiftKey: true, target: second }).defaultPrevented, true);
    assert.strictEqual(d.doc.activeElement, last);
    // In the middle nothing is intercepted: the browser moves the focus.
    d.doc.activeElement = second;
    assert.strictEqual(d.root.fire('keydown', { key: 'Tab', shiftKey: false, target: second }).defaultPrevented, false);
});

/** A key pressed while the focus is NOT in the dialog: only the document's listeners hear it. */
function keyOnDocument(doc, init) {
    const event = Object.assign({ type: 'keydown', target: doc.body, defaultPrevented: false, preventDefault() { this.defaultPrevented = true; }, stopPropagation() {} }, init);
    (doc.listeners.keydown || []).slice().forEach((fn) => fn(event));
    return event;
}

test('dialog (M-2): a press on the backdrop does not take the focus out of the dialog', () => {
    const d = open([FREE]);
    const backdrop = byClass(d.doc.body, 'cal-clash-backdrop')[0];
    const inside = d.doc.activeElement;
    const press = backdrop.fire('mousedown', {});
    assert.strictEqual(press.defaultPrevented, true, 'the press does not move the focus to the page');
    assert.strictEqual(d.doc.activeElement, inside);

    // Should the focus be outside all the same (another script, a browser that ignores the cancel): the press brings it back.
    d.doc.activeElement = d.doc.body;
    backdrop.fire('mousedown', {});
    assert.ok(d.root.contains(d.doc.activeElement), 'focus is back in the dialog');
});

test('dialog (M-2): with the focus outside the dialog, Escape still cancels and Tab goes into the dialog, never through the page behind', async () => {
    const a = open([FREE]);
    a.doc.activeElement = a.doc.body;
    const tab = keyOnDocument(a.doc, { key: 'Tab', shiftKey: false });
    assert.strictEqual(tab.defaultPrevented, true);
    assert.strictEqual(a.doc.activeElement, a.radios()[0], 'Tab enters at the first stop');
    a.doc.activeElement = a.doc.body;
    const back = keyOnDocument(a.doc, { key: 'Tab', shiftKey: true });
    assert.strictEqual(back.defaultPrevented, true);
    assert.strictEqual(a.doc.activeElement, a.cancel(), 'Shift+Tab enters at the last stop');

    a.doc.activeElement = a.doc.body;
    const escape = keyOnDocument(a.doc, { key: 'Escape' });
    assert.strictEqual(escape.defaultPrevented, true);
    assert.strictEqual(await a.promise, null);
    assert.strictEqual(byClass(a.doc.body, 'cal-clash').length, 0);
    assert.strictEqual((a.doc.listeners.keydown || []).length, 0, 'the document listener goes with the dialog');
});

test('dialog (M-2): a key pressed inside the dialog is handled once (the document listener leaves it to the dialog\'s own)', () => {
    const d = open([FREE]);
    const second = d.radios()[1];
    d.doc.activeElement = second;
    // In the middle of the dialog Tab is the browser's: neither listener intercepts it.
    assert.strictEqual(keyOnDocument(d.doc, { key: 'Tab', shiftKey: false, target: second }).defaultPrevented, false);
    assert.strictEqual(d.doc.activeElement, second);
});

test('dialog: asked again, it says so and keeps only the answers whose live version did not move', async () => {
    const other = Object.assign({}, FREE, { changeId: 40 });
    const moved = Object.assign({}, FREE, { live: Object.assign({}, FREE.live, { version: 7 }) });
    const d = open([moved, other], { again: true, previous: { 31: { choice: 'useDraft', seenVersion: 6 }, 40: { choice: 'keepLive', seenVersion: 6 } } });
    assert.strictEqual(byClass(d.root, 'cal-clash__again').length, 1);
    const checked = d.radios().filter((r) => r.checked).map((r) => r.attributes.name + '=' + r.attributes.value);
    assert.deepStrictEqual(checked, ['cal-clash-40=keepLive']);
    assert.strictEqual(d.confirm().disabled, true);
    pick(d.radios().find((r) => r.attributes.name === 'cal-clash-31' && r.attributes.value === 'useDraft'));
    d.confirm().fire('click');
    assert.deepStrictEqual(await d.promise, [{ changeId: 31, choice: 'useDraft', liveVersion: 7 }, { changeId: 40, choice: 'keepLive' }]);
});

test('dialog: a second choose() while one is open answers null and opens nothing', async () => {
    const doc = fakeDocument();
    const dialog = clash.createDialog({ document: doc });
    const first = dialog.choose([FREE]);
    assert.strictEqual(await dialog.choose([FREE]), null);
    assert.strictEqual(byClass(doc.body, 'cal-clash').length, 1);
    byClass(doc.body, 'cal-clash__cancel')[0].fire('click');
    assert.strictEqual(await first, null);
});
