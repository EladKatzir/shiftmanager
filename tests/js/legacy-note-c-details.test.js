'use strict';
/**
 * LEG-02: the details of a legacy OVERVIEW note ("C": the note text of an Overview / Team cell, the 📋 chip of a By Person row, the
 * 📋 badge of a By Shift / On-Call cell) with the annotation switch on. Three real scripts, run in fake pages:
 *
 *   A. calendar-assignment-details.js, DOM-free core: the request (`type=C`, the scope, `surface=team` only ever added) and the view
 *      of the response (when it was last updated, who CREATED it, never who wrote it; Edit only when the server says so).
 *   B. calendar-assignment-details.js, the popover: a click on a C note asks for `type=C`, renders the answer as text, offers Edit only
 *      when the server says `canEdit` AND the page has the Overview's editor, and hands the note (by its id) to that editor.
 *   C. calendar-overview-notes.js, the editor: opened ON a note by its id, Save / Delete post `{ id, note }` to
 *      `Overview?handler=SaveLegacyNote`; opened any other way it posts to `SaveNote` exactly as before (OV-01).
 *   D. calendar-annotation-access.js: a C note is a keyboard / touch opener like a person note (Enter, the sheet), named by its title
 *      when it is an icon.
 *
 * Run (Node 22, no packages):   node --test tests/js/legacy-note-c-details.test.js
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createPage, loadScripts, domContentLoaded, node: pageNode, JS_DIR } = require('./helpers/page_dom.js');

const DETAILS_PATH = path.join(JS_DIR, 'calendar-assignment-details.js');
const core = require(DETAILS_PATH);

function tick() { return new Promise((resolve) => setImmediate(resolve)); }

// ---- A. the core ------------------------------------------------------------------------------------------------------------------

describe('A. legacyNoteQuery / noteView / offersEdit for a legacy overview note', () => {
    it('type is B unless C is asked for; nothing else is a type', () => {
        assert.equal(new URLSearchParams(core.legacyNoteQuery('7', 'overview:1')).get('type'), 'B');
        assert.equal(new URLSearchParams(core.legacyNoteQuery('7', 'overview:1', 'B')).get('type'), 'B');
        const c = new URLSearchParams(core.legacyNoteQuery('7', 'overview:1', 'C'));
        assert.equal(c.get('type'), 'C');
        assert.equal(c.get('id'), '7');
        assert.equal(c.get('scope'), 'overview:1');
        assert.equal([...c.keys()].length, 3, 'nothing else is sent');
        for (const bad of ['A', 'c', 'CC', '', 'C&x=1', 5, {}]) assert.equal(core.legacyNoteQuery('7', 'overview:1', bad), null, JSON.stringify(bad));
    });

    it('surface=team is added only for "team": it can only narrow what the server offers', () => {
        assert.equal(new URLSearchParams(core.legacyNoteQuery('7', 'overview:1', 'C', 'team')).get('surface'), 'team');
        for (const other of [undefined, null, '', 'Team', 'overview', 'team&x=1']) {
            const params = new URLSearchParams(core.legacyNoteQuery('7', 'overview:1', 'C', other));
            assert.equal(params.has('surface'), false, JSON.stringify(other));
            assert.equal([...params.keys()].length, 3);
        }
    });

    it('a malformed id or scope is refused for C exactly as for B', () => {
        assert.equal(core.legacyNoteQuery('0', 'overview:1', 'C'), null);
        assert.equal(core.legacyNoteQuery('12a', 'overview:1', 'C'), null);
        assert.equal(core.legacyNoteQuery('7', 'overview:1&type=B', 'C'), null);
    });

    it('noteKindOf reads the kind of a flagged element: C for C, B for everything else', () => {
        const el = (value) => ({ getAttribute: (name) => (name === 'data-legacy-note' ? value : null) });
        assert.equal(core.noteKindOf(el('C')), 'C');
        assert.equal(core.noteKindOf(el('B')), 'B');
        assert.equal(core.noteKindOf(el(null)), 'B');
        assert.equal(core.noteKindOf(null), 'B');
    });

    const answer = (extra) => Object.assign({
        type: 'C', id: 77, scope: 'overview:1', date: '2026-12-13', text: 'Gate <b>code</b> 1234', subject: { id: 20, name: 'User 20' },
        lastUpdatedAt: '2026-12-12T09:30:00', edited: true, editorRecorded: false, creator: { name: 'User 21', deleted: false },
        actions: { canEdit: true, canDelete: true }
    }, extra || {});

    it('noteView of a C answer: the last update, the CREATOR, no editor, Edit offered', () => {
        const v = core.noteView(answer());
        assert.equal(v.kind, 'C');
        assert.equal(v.id, 77);
        assert.equal(v.subject, 'User 20');
        assert.equal(v.subjectId, 20);
        assert.equal(v.text, 'Gate <b>code</b> 1234', 'kept as text: the DOM code uses textContent');
        assert.equal(v.lastUpdated.toISOString(), '2026-12-12T09:30:00.000Z', 'the stored UTC value with no offset is UTC');
        assert.equal(v.edited, true);
        assert.equal(v.editorRecorded, false);
        assert.equal(v.creator, 'User 21');
        assert.equal(v.creatorDeleted, false);
        assert.equal(v.canEdit, true);
        assert.equal(v.author, '', 'a C answer never names a writer');
    });

    it('offersEdit is true only for an explicit canEdit: true on a note with an id', () => {
        assert.equal(core.offersEdit({ id: 5, actions: { canEdit: true } }), true);
        for (const data of [null, undefined, {}, { id: 5 }, { id: 5, actions: {} }, { id: 5, actions: { canEdit: false } },
            { id: 5, actions: { canEdit: 'true' } }, { id: 5, actions: { canEdit: 1 } }, { id: 0, actions: { canEdit: true } },
            { id: '5', actions: { canEdit: true } }, { actions: { canEdit: true } }]) {
            assert.equal(core.offersEdit(data), false, JSON.stringify(data));
        }
    });

    it('noteView stays total: a thin answer has no creator, no update, no Edit', () => {
        for (const data of [null, undefined, {}, { type: 'C' }, { type: 'C', creator: 'x', lastUpdatedAt: 5, subject: 3 }]) {
            const v = core.noteView(data);
            assert.equal(v.canEdit, false);
            assert.equal(v.lastUpdated, null);
            assert.equal(v.creator, '');
            assert.equal(v.subjectId, 0);
        }
    });

    it('a B answer keeps its view: no creator, not edited, no Edit', () => {
        const v = core.noteView({ type: 'B', id: 5, authorName: 'X', authorDeleted: false, createdAt: '2026-12-12T09:30:00',
            subject: { id: 20, name: 'U' }, actions: { canDelete: true, canEdit: false } });
        assert.equal(v.kind, 'B');
        assert.equal(v.author, 'X');
        assert.equal(v.canDelete, true);
        assert.equal(v.canEdit, false);
    });
});

// ---- B. the popover ----------------------------------------------------------------------------------------------------------------

const NATIVE_FOCUSABLE = new Set(['BUTTON', 'INPUT', 'SELECT', 'TEXTAREA']);

class Ev {
    constructor(type, init) {
        Object.assign(this, { type, button: 0, ctrlKey: false, metaKey: false, shiftKey: false, altKey: false, key: undefined, target: null,
            defaultPrevented: false, cancelBubble: false }, init || {});
    }
    preventDefault() { this.defaultPrevented = true; }
    stopPropagation() { this.cancelBubble = true; }
}

class Listeners {
    constructor() { this.items = []; }
    add(type, fn, options) {
        const capture = options === true || !!(options && options.capture);
        if (!this.items.some((l) => l.type === type && l.fn === fn && l.capture === capture)) this.items.push({ type, fn, capture });
    }
    remove(type, fn, options) {
        const capture = options === true || !!(options && options.capture);
        this.items = this.items.filter((l) => !(l.type === type && l.fn === fn && l.capture === capture));
    }
}

function runListeners(n, event, phase) {
    for (const l of n.listeners.items.slice()) {
        if (l.type !== event.type || !n.listeners.items.includes(l)) continue;
        if (phase !== 'any' && l.capture !== (phase === 'capture')) continue;
        l.fn.call(n, event);
    }
}

function dispatch(target, event) {
    event.target = target;
    const doc = target.ownerDocument || target;
    const route = [];
    for (let n = target; n; n = n.parentNode) route.push(n);
    if (route[route.length - 1] === doc.documentElement) route.push(doc);
    for (let i = route.length - 1; i >= 1 && !event.cancelBubble; i--) runListeners(route[i], event, 'capture');
    if (!event.cancelBubble) runListeners(route[0], event, 'any');
    for (let i = 1; i < route.length && !event.cancelBubble; i++) runListeners(route[i], event, 'bubble');
    return event;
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

class El {
    constructor(doc, tag) {
        this.ownerDocument = doc;
        this.tagName = tag.toUpperCase();
        this.attrs = new Map();
        this.children = [];
        this.parentNode = null;
        this.listeners = new Listeners();
        this.style = {};
        this.text = '';
    }
    get className() { return this.attrs.get('class') || ''; }
    set className(value) { this.attrs.set('class', String(value)); }
    get classList() { return { contains: (c) => this.className.split(/\s+/).includes(c) }; }
    get offsetWidth() { return 200; }
    get offsetHeight() { return 100; }
    set textContent(value) { for (const c of this.children) c.parentNode = null; this.children = []; this.text = String(value); }
    get textContent() { return this.text + this.children.map((c) => c.textContent).join(''); }
    getBoundingClientRect() { return { left: 100, right: 180, top: 100, bottom: 120, width: 80, height: 20 }; }
    getAttribute(name) { return this.attrs.has(name) ? this.attrs.get(name) : null; }
    setAttribute(name, value) { this.attrs.set(name, String(value)); }
    hasAttribute(name) { return this.attrs.has(name); }
    removeAttribute(name) { this.attrs.delete(name); }
    get tabIndex() {
        if (this.attrs.has('tabindex')) { const n = parseInt(this.attrs.get('tabindex'), 10); return Number.isNaN(n) ? -1 : n; }
        return NATIVE_FOCUSABLE.has(this.tagName) ? 0 : -1;
    }
    get isConnected() { let n = this; while (n.parentNode) n = n.parentNode; return n === this.ownerDocument.documentElement; }
    contains(other) { for (let n = other; n; n = n.parentNode) if (n === this) return true; return false; }
    appendChild(child) {
        if (child.parentNode) child.parentNode.removeChild(child);
        this.children.push(child);
        child.parentNode = this;
        return child;
    }
    removeChild(child) {
        const i = this.children.indexOf(child);
        if (i < 0) return child;
        this.children.splice(i, 1);
        child.parentNode = null;
        const doc = this.ownerDocument;
        if (doc.active && child.contains(doc.active)) doc.active = null;
        return child;
    }
    matches(selector) {
        return selector.split(',').some((part) => {
            const c = parseCompound(part);
            if (c.tag && c.tag !== this.tagName) return false;
            if (!c.classes.every((k) => this.classList.contains(k))) return false;
            return c.attrs.every(([name, value]) => this.hasAttribute(name) && (value === undefined || this.getAttribute(name) === value));
        });
    }
    closest(selector) { for (let n = this; n && n.matches; n = n.parentNode) if (n.matches(selector)) return n; return null; }
    querySelectorAll(selector) {
        const out = [];
        const walk = (n) => { for (const c of n.children) { if (c.matches(selector)) out.push(c); walk(c); } };
        walk(this);
        return out;
    }
    querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
    addEventListener(type, fn, options) { this.listeners.add(type, fn, options); }
    removeEventListener(type, fn, options) { this.listeners.remove(type, fn, options); }
    dispatchEvent(event) { return dispatch(this, event); }
    focus() {
        const doc = this.ownerDocument;
        if (!this.isConnected || !(this.attrs.has('tabindex') || NATIVE_FOCUSABLE.has(this.tagName))) return;
        doc.active = this;
    }
}

class Doc {
    constructor() {
        this.parentNode = null;
        this.listeners = new Listeners();
        this.active = null;
        this.documentElement = new El(this, 'html');
        this.documentElement.clientWidth = 1280;
        this.documentElement.clientHeight = 800;
        this.body = new El(this, 'body');
        this.documentElement.appendChild(this.body);
    }
    createElement(tag) { return new El(this, tag); }
    get activeElement() { return this.active && this.active.isConnected ? this.active : this.body; }
    querySelectorAll(selector) { return this.documentElement.querySelectorAll(selector); }
    querySelector(selector) { return this.documentElement.querySelector(selector); }
    getElementById(id) { return this.documentElement.querySelectorAll('[id="' + id + '"]')[0] || null; }
    addEventListener(type, fn, options) { this.listeners.add(type, fn, options); }
    removeEventListener(type, fn, options) { this.listeners.remove(type, fn, options); }
    dispatchEvent(event) { return dispatch(this, event); }
}

function node(doc, tag, attrs, children) {
    const e = doc.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) e.setAttribute(k, v);
    for (const c of children || []) e.appendChild(c);
    return e;
}

function jsonResponse(body, status) {
    const code = status === undefined ? 200 : status;
    return { ok: code >= 200 && code < 300, status: code, json: () => Promise.resolve(body) };
}

/**
 * A page with ONE grid and ONE cell holding the note under test. `grid`: attributes of the grid root; `note`: { tag, class, attrs }.
 * `editor`: the Overview's note editor exists (window.CalendarOverviewNotes + the #noteModal it opens); every call into it is recorded.
 */
function makeDetailsPage(options) {
    const o = Object.assign({ scope: 'overview:1', team: false, respond: null, localizer: {}, editor: true, modal: true,
        note: { tag: 'span', class: 'excel-calendar__note', attrs: { title: 'Gate code', 'data-legacy-note': 'C', 'data-legacy-id': '77' } } }, options || {});
    const doc = new Doc();
    const fetched = [];
    const timers = [];
    const opens = [];
    const sandbox = {
        document: doc, console, URLSearchParams, AbortController, Promise, AppLocalizer: Object.assign({}, o.localizer),
        fetch: (url) => { fetched.push(String(url)); return Promise.resolve(o.respond ? o.respond(String(url)) : jsonResponse({})); },
        getComputedStyle: () => ({ direction: 'ltr' }),
        setTimeout: (fn) => { timers.push(fn); return timers.length; },
        addEventListener() { }, removeEventListener() { }
    };
    sandbox.window = sandbox;
    if (o.editor) sandbox.CalendarOverviewNotes = { open: (...args) => { opens.push(args); } };
    vm.createContext(sandbox);
    vm.runInContext(fs.readFileSync(DETAILS_PATH, 'utf8'), sandbox, { filename: 'calendar-assignment-details.js' });

    const noteEl = node(doc, o.note.tag, Object.assign({ class: o.note.class }, o.note.attrs));
    noteEl.textContent = o.note.text || 'Gate code';
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-row-id': 'user-20', 'data-date': '2026-12-13', tabindex: '0' },
        [node(doc, 'div', { class: 'excel-calendar__cell-content' }, [noteEl])]);
    const gridAttrs = { class: 'excel-calendar', 'data-legacy-note-scope': o.scope };
    if (o.team) gridAttrs['data-calendar-surface'] = 'team';
    const grid = node(doc, 'div', gridAttrs, [node(doc, 'table', {}, [node(doc, 'tr', { 'data-row-id': 'user-20' }, [cell])])]);
    doc.body.appendChild(grid);
    if (o.editor && o.modal) doc.body.appendChild(node(doc, 'div', { id: 'noteModal' }));

    return {
        doc, sandbox, fetched, opens, grid, cell, note: noteEl, api: sandbox.CalendarAssignmentDetails,
        popover: () => doc.querySelector('.assignment-details'),
        click(target) { return dispatch(target, new Ev('click')); },
        async open(target) { dispatch(target || noteEl, new Ev('click')); await tick(); await tick(); },
        buttons: () => { const pop = doc.querySelector('.assignment-details'); return pop ? pop.querySelectorAll('.assignment-details__button') : []; },
        text: () => { const p = doc.querySelector('.assignment-details'); return p ? p.textContent : ''; },
        flush() { while (timers.length) timers.shift()(); }
    };
}

const C_ANSWER = (extra) => Object.assign({
    type: 'C', id: 77, scope: 'overview:1', date: '2026-12-13', text: 'Gate <b>code</b> 1234', subject: { id: 20, name: 'User 20' },
    lastUpdatedAt: '2026-12-12T09:30:00', edited: true, editorRecorded: false, creator: { name: 'User 21', deleted: false },
    actions: { canEdit: true, canDelete: true }
}, extra || {});

describe('B. the popover of a legacy overview note', () => {
    it('a click on the note text asks for type=C with the note id and the grid\'s scope (no surface on the Overview)', async () => {
        const p = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER()) });
        await p.open();
        assert.equal(p.fetched.length, 1);
        const [base, query] = p.fetched[0].split('?');
        assert.equal(base, '/Api/Calendar/Annotations/LegacyNote');
        const q = new URLSearchParams(query);
        assert.equal(q.get('type'), 'C');
        assert.equal(q.get('id'), '77');
        assert.equal(q.get('scope'), 'overview:1');
        assert.equal(q.has('surface'), false);
        assert.equal(p.api.isOpen(), true);
    });

    it('the Team page\'s grid adds surface=team', async () => {
        const p = makeDetailsPage({ scope: 'overview:2', team: true, respond: () => jsonResponse(C_ANSWER()) });
        await p.open();
        assert.equal(new URLSearchParams(p.fetched[0].split('?')[1]).get('surface'), 'team');
    });

    it('a person note (B) keeps asking for type=B', async () => {
        const p = makeDetailsPage({
            respond: () => jsonResponse({ type: 'B', id: 5, authorName: 'X', createdAt: '2026-12-12T09:30:00', subject: { id: 20, name: 'U' }, actions: { canDelete: false } }),
            note: { tag: 'div', class: 'excel-calendar__assignment', attrs: { 'data-legacy-note': 'B', 'data-legacy-id': '5' } }
        });
        await p.open();
        assert.equal(new URLSearchParams(p.fetched[0].split('?')[1]).get('type'), 'B');
    });

    it('a note chip, a badge (with its own scope) and the note text all open', async () => {
        for (const note of [
            { tag: 'div', class: 'excel-calendar__assignment', attrs: { 'data-role-color': 'overview-note', 'data-legacy-note': 'C', 'data-legacy-id': '31' } },
            { tag: 'span', class: 'excel-calendar__badge excel-calendar__badge--note', attrs: { title: 'x', 'data-legacy-note': 'C', 'data-legacy-id': '51', 'data-legacy-scope': 'onduty:2' } }
        ]) {
            const p = makeDetailsPage({ scope: 'onduty:all', respond: () => jsonResponse(C_ANSWER()), note });
            await p.open();
            assert.equal(p.fetched.length, 1, note.class);
            const q = new URLSearchParams(p.fetched[0].split('?')[1]);
            assert.equal(q.get('type'), 'C');
            assert.equal(q.get('id'), note.attrs['data-legacy-id']);
            assert.equal(q.get('scope'), note.attrs['data-legacy-scope'] || 'onduty:all', 'a badge\'s own scope wins');
        }
    });

    it('renders text only: the person, the day, the text, WHEN it was last updated and who CREATED it - never a writer', async () => {
        const p = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER()), localizer: { LastUpdated: 'Last updated', CreatedBy: 'Created by' } });
        await p.open();
        const text = p.text();
        assert.match(text, /User 20/);
        assert.match(text, /2026-12-13/);
        assert.match(text, /Gate <b>code<\/b> 1234/, 'the markup in the text is text');
        assert.equal(p.popover().querySelectorAll('b').length, 0, 'no element was made from the text');
        assert.match(text, /Last updated: .*2026/);
        assert.match(text, /Created by: User 21/);
        assert.doesNotMatch(text, /Written by/);
        assert.doesNotMatch(text, /Added/);
    });

    it('an edited note says nobody records the editor; an unedited one does not', async () => {
        const L = { LegacyNote_EditorNotRecorded: 'Editor not recorded (localized)' };
        const edited = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER()), localizer: L });
        await edited.open();
        assert.match(edited.text(), /Editor not recorded \(localized\)/);

        const unedited = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER({ edited: false, editorRecorded: true })), localizer: L });
        await unedited.open();
        assert.doesNotMatch(unedited.text(), /Editor not recorded/);
        assert.match(unedited.text(), /Created by: User 21/);
    });

    it('the English fallbacks apply when the localizer has no entry', async () => {
        const p = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER()) });
        await p.open();
        assert.match(p.text(), /Last updated:/);
        assert.match(p.text(), /Created by:/);
        assert.match(p.text(), /Who last edited this note is not recorded\./);
    });

    it('Edit is offered only when the server says canEdit AND the page has the Overview editor', async () => {
        const yes = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER()), localizer: { EditNote: 'Edit note' } });
        await yes.open();
        assert.deepEqual(yes.buttons().map((b) => b.textContent), ['Edit note']);

        const readOnly = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER({ actions: { canEdit: false, canDelete: false } })) });
        await readOnly.open();
        assert.equal(readOnly.buttons().length, 0, 'a Team projection / a caller without the right: no control');

        const noEditor = makeDetailsPage({ editor: false, respond: () => jsonResponse(C_ANSWER()) });
        await noEditor.open();
        assert.equal(noEditor.buttons().length, 0, 'a page without the editor never offers Edit');

        const noModal = makeDetailsPage({ modal: false, respond: () => jsonResponse(C_ANSWER()) });
        await noModal.open();
        assert.equal(noModal.buttons().length, 0, 'the editor script alone is not an editor: the modal must be on the page');

        const flag = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER({ actions: { canEdit: 'true' } })) });
        await flag.open();
        assert.equal(flag.buttons().length, 0, 'only an explicit true');
    });

    it('there is no Delete button in the popover: the editor holds Delete', async () => {
        const p = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER()) });
        await p.open();
        assert.equal(p.doc.querySelectorAll('.assignment-details__button--danger').length, 0);
    });

    it('Edit closes the popover (the focus goes back to the note) and opens the editor on THIS note by its id', async () => {
        const p = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER()) });
        await p.open();
        p.click(p.buttons()[0]);
        assert.equal(p.api.isOpen(), false);
        assert.deepEqual(p.opens, [[20, '2026-12-13', 'User 20', 'Gate <b>code</b> 1234', 77]]);
        assert.equal(p.doc.activeElement, p.note, 'focus is back on the note that opened it');
    });

    it('a note that cannot be loaded says so (one answer for 404 and every other failure)', async () => {
        const p = makeDetailsPage({ respond: () => jsonResponse({}, 404), localizer: { LegacyNote_LoadFailed: 'Not loaded (localized)' } });
        await p.open();
        assert.match(p.text(), /Not loaded \(localized\)/);
        assert.equal(p.buttons().length, 0);
    });

    it('a note without an id of its own opens nothing and sends nothing', async () => {
        const p = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER()), note: { tag: 'span', class: 'excel-calendar__note', attrs: { title: 'Gate code' } } });
        await p.open();
        assert.equal(p.fetched.length, 0);
        assert.equal(p.api.isOpen(), false);
    });

    it('a grid that names no legacy scope opens nothing (the switch is off)', async () => {
        const p = makeDetailsPage({ respond: () => jsonResponse(C_ANSWER()) });
        p.grid.removeAttribute('data-legacy-note-scope');
        await p.open();
        assert.equal(p.fetched.length, 0);
    });
});

// ---- C. the editor ----------------------------------------------------------------------------------------------------------------

const NOTES = 'calendar-overview-notes.js';
const MODES = 'calendar-modes.js';
const MESSAGES = {
    saveFailed: 'Save failed', unknownError: 'Unknown error', deleteTitle: 'Delete', deleteConfirm: 'Delete this note?',
    deleteOk: 'Delete', cancel: 'Cancel', legacyWriteDisabled: 'Write a free text instead'
};

/**
 *   scope     the grid has an annotation scope (switch on, the desk's Overview resolves); false = a desk without one
 *   noteAttrs the stored note text span's attributes (the C marking the server writes with the switch on)
 */
function makeEditorPage(options) {
    const o = Object.assign({ scope: true, modesOn: true, noteAttrs: { 'data-legacy-note': 'C', 'data-legacy-id': '77' }, note: 'stored note' }, options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/Overview' });
    const doc = page.doc;
    page.win.matchMedia = (query) => ({ matches: /any-pointer:\s*fine/.test(query) });
    if (o.modesOn) doc.documentElement.setAttribute('data-calendar-modes', 'on');
    const token = pageNode(doc, 'input', { type: 'hidden', name: '__RequestVerificationToken' });
    token.value = 'TOKEN';
    doc.body.appendChild(token);

    const tbody = pageNode(doc, 'tbody', {}, []);
    const grid = pageNode(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'overview', 'data-legacy-note-scope': 'overview:1' }, [pageNode(doc, 'table', {}, [tbody])]);
    if (o.modesOn && o.scope) grid.setAttribute('data-annotation-scope', 'overview:1');
    doc.body.appendChild(grid);

    const noteEl = pageNode(doc, 'span', Object.assign({ class: 'excel-calendar__note', title: o.note }, o.noteAttrs), []);
    noteEl.textContent = o.note;
    const content = pageNode(doc, 'div', { class: 'excel-calendar__cell-content' }, [noteEl]);
    const cell = pageNode(doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-21', 'data-legacy-overview-note': o.note }, [content]);
    const label = pageNode(doc, 'span', { class: 'excel-calendar__row-label-name' });
    label.textContent = 'Alice';
    const rowAttrs = { 'data-row-id': 'user-20' };
    if (o.modesOn && o.scope) Object.assign(rowAttrs, { 'data-anchor-kind': 'person', 'data-anchor-target': '20', 'data-anchor-writable': 'true' });
    tbody.appendChild(pageNode(doc, 'tr', rowAttrs, [pageNode(doc, 'td', { class: 'excel-calendar__row-label' }, [label]), cell]));

    const el = {};
    const mk = (tag, id, attrs) => { el[id] = pageNode(doc, tag, Object.assign({ id }, attrs || {})); return el[id]; };
    doc.body.appendChild(pageNode(doc, 'div', { id: 'noteModal', class: 'modal--fullscreen-wrapper' }, [
        mk('input', 'noteUserId', { type: 'hidden' }), mk('input', 'noteDate', { type: 'hidden' }), mk('strong', 'noteUserName'),
        mk('span', 'noteDateDisplay'), mk('textarea', 'noteText'), mk('button', 'deleteNoteBtn', { hidden: '' })
    ]));
    el.noteModal = doc.getElementById('noteModal');
    el.noteText.value = '';

    const posted = [];
    const shown = [];
    const state = { response: { ok: true, status: 200, body: { success: true } }, confirm: true, reloads: 0, detailsClosed: 0, detailsOpen: false };
    page.win.fetch = (url, init) => {
        posted.push({ url: String(url), body: init && init.body ? JSON.parse(init.body) : null });
        const r = state.response;
        return Promise.resolve({ ok: r.ok, status: r.status, json: () => Promise.resolve(r.body) });
    };
    page.win.FeedbackModal = { show: (severity, message) => { shown.push({ severity, message }); }, confirm: () => Promise.resolve(state.confirm) };
    page.win.location.reload = () => { state.reloads++; };
    page.win.console = { error() { }, warn() { }, log() { } };
    page.win.CalendarAssignmentDetails = { isOpen: () => state.detailsOpen, close: () => { state.detailsClosed++; state.detailsOpen = false; } };

    loadScripts(page, o.modesOn ? [MODES, NOTES] : [NOTES]);
    if (o.modesOn) page.win.CalendarModes.registerActivation('freeText', () => { });
    page.win.CalendarOverviewNotes.init({ canEditLegacy: true, messages: MESSAGES });
    domContentLoaded(page);

    return Object.assign(page, {
        el, posted, shown, state, cell, content, noteEl,
        dbl: (target) => doc.dispatch('dblclick', target, { pointerType: 'mouse' }),
        modalOpen: () => el.noteModal.classList.contains('is-open')
    });
}

describe('C. the editor saves and deletes an opened note by its id', () => {
    it('a double-click on the stored text of a C note (switch on) opens the editor on it; Save posts { id, note } to SaveLegacyNote', async () => {
        const p = makeEditorPage();
        const e = p.dbl(p.noteEl);
        assert.deepEqual(e.errors, []);
        assert.equal(p.modalOpen(), true);
        assert.equal(p.el.noteText.value, 'stored note');
        assert.equal(p.el.deleteNoteBtn.hidden, false);
        p.el.noteText.value = 'edited note';

        const saved = await p.win.saveNote();

        assert.equal(saved, true);
        assert.equal(p.posted.length, 1);
        assert.equal(p.posted[0].url, '/Calendar/Overview?handler=SaveLegacyNote');
        assert.deepEqual(p.posted[0].body, { id: 77, note: 'edited note' }, 'the id and the text - nothing that could create a note');
        assert.equal(p.state.reloads, 1);
    });

    it('Delete posts { id, note: "" } to SaveLegacyNote, and clears the text only after the server confirmed', async () => {
        const p = makeEditorPage();
        p.dbl(p.noteEl);

        const deleted = await p.win.deleteNote();

        assert.equal(deleted, true);
        assert.equal(p.posted[0].url, '/Calendar/Overview?handler=SaveLegacyNote');
        assert.deepEqual(p.posted[0].body, { id: 77, note: '' });
        assert.equal(p.el.noteText.value, '');
    });

    it('the popover\'s Edit (CalendarOverviewNotes.open with the id as 5th argument) does the same, and closes an open popover', async () => {
        const p = makeEditorPage({ noteAttrs: {} });
        p.state.detailsOpen = true;

        p.win.CalendarOverviewNotes.open(20, '2026-12-13', 'Alice', 'Gate code', 88);
        p.el.noteText.value = 'new text';
        await p.win.saveNote();

        assert.equal(p.state.detailsClosed, 1, 'the details popover goes away when the editor opens on a note');
        assert.deepEqual(p.posted[0].body, { id: 88, note: 'new text' });
        assert.equal(p.posted[0].url, '/Calendar/Overview?handler=SaveLegacyNote');
    });

    it('opened WITHOUT an id (the inline handlers pass four arguments) it posts to SaveNote exactly as before', async () => {
        const p = makeEditorPage({ noteAttrs: {} });
        p.win.openNoteModal(20, '2026-12-21', 'Alice', 'stored note');
        p.el.noteText.value = 'text';

        await p.win.saveNote();

        assert.equal(p.posted[0].url, '/Calendar/Overview?handler=SaveNote');
        assert.deepEqual(p.posted[0].body, { userId: 20, date: '2026-12-21', note: 'text' });
    });

    it('an id is forgotten when the editor closes: the next opening of an empty cell posts to SaveNote', async () => {
        const p = makeEditorPage();
        p.win.CalendarOverviewNotes.open(20, '2026-12-13', 'Alice', 'x', 77);
        p.win.closeNoteModal();
        p.win.openNoteModal(20, '2026-12-22', 'Alice', '');
        p.el.noteText.value = 'fresh';

        await p.win.saveNote();

        assert.equal(p.posted[0].url, '/Calendar/Overview?handler=SaveNote');
        assert.deepEqual(p.posted[0].body, { userId: 20, date: '2026-12-22', note: 'fresh' });
    });

    it('an id is forgotten when another note is opened without one', async () => {
        const p = makeEditorPage();
        p.win.CalendarOverviewNotes.open(20, '2026-12-13', 'Alice', 'x', 77);
        p.win.CalendarOverviewNotes.open(21, '2026-12-14', 'Bob', 'y');
        p.el.noteText.value = 'y2';

        await p.win.saveNote();

        assert.equal(p.posted[0].url, '/Calendar/Overview?handler=SaveNote');
    });

    it('only a positive integer is an id: anything else opens the editor the old way', async () => {
        for (const bad of [0, -3, 1.5, 'abc', '12a', null, undefined, {}, NaN]) {
            const p = makeEditorPage({ noteAttrs: {} });
            p.win.CalendarOverviewNotes.open(20, '2026-12-13', 'Alice', 'x', bad);
            p.el.noteText.value = 't';
            await p.win.saveNote();
            assert.equal(p.posted[0].url, '/Calendar/Overview?handler=SaveNote', JSON.stringify(bad));
        }
    });

    it('a stored note whose text carries no id (older markup, or the switch on without an annotation scope) is edited as before', async () => {
        const noId = makeEditorPage({ noteAttrs: {} });
        noId.dbl(noId.noteEl);
        noId.el.noteText.value = 'a';
        await noId.win.saveNote();
        assert.equal(noId.posted[0].url, '/Calendar/Overview?handler=SaveNote');

        const noScope = makeEditorPage({ scope: false });
        noScope.dbl(noScope.noteEl);
        noScope.el.noteText.value = 'b';
        await noScope.win.saveNote();
        assert.equal(noScope.posted[0].url, '/Calendar/Overview?handler=SaveNote', 'a desk without an Overview scope cannot use the by-id handler');
    });

    it('a refusal is reported and the editor stays open (404: gone / not yours; 403: read-only)', async () => {
        for (const status of [403, 404]) {
            const p = makeEditorPage();
            p.state.response = { ok: false, status, body: { success: false, error: status === 403 ? 'Forbidden' : 'Not found' } };
            p.dbl(p.noteEl);
            p.el.noteText.value = 'x';

            const saved = await p.win.saveNote();

            assert.equal(saved, false);
            assert.equal(p.modalOpen(), true);
            assert.equal(p.state.reloads, 0);
            assert.equal(p.shown.length, 1);
            assert.equal(p.shown[0].message, 'Save failed');
        }
    });
});

// ---- D. the keyboard and touch paths ------------------------------------------------------------------------------------------------

describe('D. a C note is a keyboard / touch opener like a person note', () => {
    const ACCESS = 'calendar-annotation-access.js';

    function makeAccessPage() {
        const page = createPage({ touch: true });
        const doc = page.doc;
        doc.documentElement.setAttribute('data-calendar-modes', 'on');
        const text = pageNode(doc, 'span', { class: 'excel-calendar__note', title: 'Gate code', 'data-legacy-note': 'C', 'data-legacy-id': '77' });
        text.textContent = 'Gate code';
        const badge = pageNode(doc, 'span', { class: 'excel-calendar__badge excel-calendar__badge--note', title: 'Desk <note> text', 'data-legacy-note': 'C', 'data-legacy-id': '78' });
        const plain = pageNode(doc, 'span', { class: 'excel-calendar__note', title: 'Plain' });
        const cell = pageNode(doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-21', tabindex: '0' },
            [pageNode(doc, 'div', { class: 'excel-calendar__cell-content' }, [text, badge, plain])]);
        const other = pageNode(doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-22', tabindex: '0' }, []);
        const grid = pageNode(doc, 'div', { class: 'excel-calendar', 'data-legacy-note-scope': 'overview:1' },
            [pageNode(doc, 'table', {}, [pageNode(doc, 'tr', { 'data-row-id': 'user-20' }, [cell, other])])]);
        doc.body.appendChild(grid);
        const calls = [];
        page.win.CalendarAssignmentDetails = { open: (chip) => { calls.push(chip); return true; } };
        loadScripts(page, [ACCESS]);
        domContentLoaded(page);
        return {
            page, doc, text, badge, plain, cell, other, calls,
            focus(target) { target.focus(); return doc.dispatch('focusin', target); },
            key: (target, key) => doc.dispatch('keydown', target, { key })
        };
    }

    it('the C notes of the focused cell become tab stops with a name; a note without an id does not', () => {
        const p = makeAccessPage();
        p.focus(p.cell);
        assert.equal(p.text.getAttribute('tabindex'), '0');
        assert.equal(p.badge.getAttribute('tabindex'), '0');
        assert.equal(p.plain.hasAttribute('tabindex'), false);
        assert.equal(p.text.getAttribute('aria-label'), 'Details: Gate code');
        assert.equal(p.badge.getAttribute('aria-label'), 'Details: Desk <note> text', 'an icon badge is named by its title');
    });

    it('Enter on a focused C note opens its details', () => {
        const p = makeAccessPage();
        p.focus(p.cell);
        p.focus(p.badge);
        const enter = p.key(p.badge, 'Enter');
        assert.deepEqual(p.calls, [p.badge]);
        assert.equal(enter.defaultPrevented, true);
    });

    it('the notes are tab stops only while the focus is in their cell', () => {
        const p = makeAccessPage();
        p.focus(p.cell);
        p.focus(p.other);
        assert.equal(p.text.hasAttribute('tabindex'), false);
        assert.equal(p.badge.hasAttribute('tabindex'), false);
    });
});
