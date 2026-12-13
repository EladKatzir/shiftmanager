'use strict';
// UI-04 fix round: the real FeedbackModal hides its dialog (removes is-open) but the focus stays on the dialog's now-hidden button
// until the browser's next focus fixup, so at the moment the answer arrives document.activeElement is NOT the body. The panel must
// treat that as "focus lost" (B4 Keep editing / Discard, C5 / H1 delete answered no). Run inside a vm context on tests/js/fake-dom.js.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { FakeDocument, FakeEvent } = require('./fake-dom');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const SOURCE = fs.readFileSync(path.join(JS_DIR, 'calendar-cell-notes.js'), 'utf8');
const settle = async (n) => { for (let i = 0; i < (n || 10); i++) await new Promise((r) => setImmediate(r)); };

const ANCHOR = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 };

function cellBody(notes, extra) {
    return Object.assign({ anchor: {}, level: 'calendar', freeText: null, notes: notes || [], inherited: [], permissions: { canAddNote: true, canOpenSource: false } }, extra || {});
}

function boot(options) {
    options = options || {};
    const doc = new FakeDocument();
    if (options.switchOn !== false) doc.documentElement.setAttribute('data-calendar-modes', 'on');
    const requests = [];
    const answers = { cell: options.cell || cellBody([]), labels: { calendar: 'Alhut', level: 'Whole calendar', date: 'Monday', row: 'Morning' } };
    const windowListeners = [];
    const win = {
        innerWidth: options.width || 1280,
        location: { pathname: '/Calendar/Shifts', search: options.search || '', hash: '', origin: 'http://x', assigned: [], replaced: [], assign(url) { this.assigned.push(url); }, replace(url) { this.replaced.push(url); } },
        history: { state: null, length: 2, replaced: [], replaceState(st, t, url) { this.replaced.push(url); const q = url.indexOf('?'); win.location.search = q >= 0 ? url.slice(q) : ''; win.location.pathname = q >= 0 ? url.slice(0, q) : url; } },
        sessionStorage: { data: {}, getItem(k) { return k in this.data ? this.data[k] : null; }, setItem(k, v) { this.data[k] = String(v); }, removeItem(k) { delete this.data[k]; } },
        addEventListener(type, fn, capture) { windowListeners.push({ type, fn, capture: capture === true }); },
        removeEventListener() {},
        listeners: windowListeners,
        AppLocalizer: {},
        Logger: { warn() {} }
    };
    win.window = win;
    const sandbox = {
        window: win, document: doc, console, Promise, setTimeout, clearTimeout, Intl, Date, URLSearchParams, JSON, Object, Array, String, Number, Math, parseInt, isNaN,
        encodeURIComponent, RegExp, Error,
        CustomEvent: class CustomEvent extends FakeEvent { constructor(type, init) { super(type, init); this.detail = init && init.detail; } },
        fetch: async (url, init) => {
            requests.push({ url: String(url), method: (init && init.method) || 'GET', body: init && init.body ? JSON.parse(init.body) : null });
            const u = String(url);
            let body = null;
            if (u.indexOf('/Cell?') >= 0) body = answers.cell;
            else if (u.indexOf('/CellLabels?') >= 0) body = answers.labels;
            else if (u.indexOf('/Note') >= 0) body = { note: { id: 1 } };
            return { status: body ? (init && init.method === 'POST' ? 201 : 200) : 404, text: async () => (body ? JSON.stringify(body) : '') };
        }
    };
    vm.createContext(sandbox);
    if (options.before) options.before(win, doc);
    vm.runInContext(SOURCE, sandbox, { filename: 'calendar-cell-notes.js' });

    function click(target) {
        const e = new FakeEvent('click', { button: 0 });
        e.target = target;
        for (const l of windowListeners.filter((x) => x.type === 'click' && x.capture)) { l.fn.call(win, e); if (e.cancelBubble) return e; }
        target.dispatch(e);
        return e;
    }
    return { doc, win, requests, answers, click };
}

function gridWithMarker(doc, win) {
    const grid = doc.createElement('div'); grid.className = 'excel-calendar'; grid.setAttribute('data-annotations-enabled', ''); grid.setAttribute('data-annotation-scope', 'shifts:1:2'); grid.setAttribute('tabindex', '-1');
    const row = doc.createElement('tr'); row.setAttribute('data-anchor-kind', 'slot'); row.setAttribute('data-anchor-target', '7');
    const cell = doc.createElement('td'); cell.setAttribute('data-date', '2026-01-05'); cell.setAttribute('tabindex', '0');
    const marker = doc.createElement('button'); marker.className = 'cal-notes-marker'; marker.textContent = '2';
    cell.appendChild(marker); row.appendChild(cell); grid.appendChild(row); doc.body.appendChild(grid);
    win.CalendarAnnotations = {
        anchorOf: (el) => (el && typeof el.closest === 'function' && el.closest('td[data-date]') ? Object.assign({ writable: true, cell }, ANCHOR) : null),
        view: () => ({ scopeKey: 'shifts:1:2' })
    };
    return { grid, row, cell, marker };
}

const asideOf = (doc) => doc.getElementById('calCellNotesAside');


const ownNote = { id: 1, authorName: 'Me', mine: true, text: 'mine', version: 1, createdAt: '2026-01-05T08:00:00Z', updatedAt: '2026-01-05T08:00:00Z', deleted: false, canEdit: true, canDelete: true, canRestore: false };

/** A FeedbackModal like the real one: its dialog takes the focus, is hidden when answered, and the focus is NOT moved off its button. */
function ghostModal(doc, answer) {
    return {
        confirm: async () => {
            const dialog = doc.createElement('div'); dialog.className = 'modal is-open';
            const button = doc.createElement('button'); dialog.appendChild(button); doc.body.appendChild(dialog);
            button.focus();
            dialog.className = 'modal';                      // answered: hidden, the focus stays on the button (browser fixup comes later)
            return typeof answer === 'function' ? answer() : answer;
        }
    };
}

const insidePanel = (doc, aside) => { for (let n = doc.activeElement; n; n = n.parentNode) if (n === aside) return true; return false; };

test('FX-1: answering the delete question "no" while the focus sits on the hidden dialog puts the focus back in the panel', async () => {
    const { doc, win, answers, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    answers.cell = cellBody([ownNote]);
    win.FeedbackModal = ghostModal(doc, false);
    click(marker); await settle();
    const aside = asideOf(doc);
    click(aside.querySelector('[data-act="delete:1"]')); await settle();
    assert.notEqual(doc.activeElement, doc.body);
    assert.ok(insidePanel(doc, aside), 'focus is in the panel');
});

test('FX-1: "Keep editing" after Escape in a dirty editor, with the focus on the hidden dialog, returns the focus to the text', async () => {
    const { doc, win, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    win.FeedbackModal = ghostModal(doc, false);
    click(marker); await settle();
    const aside = asideOf(doc);
    click(aside.querySelector('[data-act="add"]')); await settle();
    const area = () => aside.querySelector('textarea');
    area().value = 'unsaved words'; area().dispatch(new FakeEvent('input'));
    area().dispatch(new FakeEvent('keydown', { key: 'Escape' })); await settle();
    assert.equal(doc.activeElement, area());
    assert.equal(area().value, 'unsaved words');
});

test('FX-1: "Discard" after Escape in a dirty editor, with the focus on the hidden dialog, leaves the focus inside the panel', async () => {
    const { doc, win, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    win.FeedbackModal = ghostModal(doc, true);
    click(marker); await settle();
    const aside = asideOf(doc);
    click(aside.querySelector('[data-act="add"]')); await settle();
    const area = () => aside.querySelector('textarea');
    area().value = 'unsaved words'; area().dispatch(new FakeEvent('input'));
    area().dispatch(new FakeEvent('keydown', { key: 'Escape' })); await settle();
    assert.equal(aside.querySelector('textarea'), null, 'the editor is closed');
    assert.notEqual(doc.activeElement, doc.body);
    assert.ok(insidePanel(doc, aside), 'focus is in the panel');
});

test('FX-1: a panel that does not own the focus is left alone (a user who moved to the grid while the answer was pending)', async () => {
    const { doc, win, answers, click } = boot();
    const { marker, cell } = gridWithMarker(doc, win);
    answers.cell = cellBody([ownNote]);
    win.FeedbackModal = { confirm: async () => { cell.focus(); return false; } };
    click(marker); await settle();
    const aside = asideOf(doc);
    click(aside.querySelector('[data-act="delete:1"]')); await settle();
    assert.equal(doc.activeElement, cell, 'the grid keeps the focus it was given');
});

test('FX-1: core.focusLost - nothing, the body, or a hidden-dialog element outside the panel is lost; an element inside the panel or a live one is not', () => {
    const core = require(path.join(JS_DIR, 'calendar-cell-notes.js'));
    assert.equal(core.focusLost({ hasActive: false }), true);
    assert.equal(core.focusLost({ hasActive: true, isBody: true }), true);
    assert.equal(core.focusLost({ hasActive: true, insideRoot: true }), false);
    assert.equal(core.focusLost({ hasActive: true, insideRoot: false, hidden: true }), true);
    assert.equal(core.focusLost({ hasActive: true, insideRoot: false, hidden: false }), false);
    assert.equal(core.focusLost({ hasActive: true, insideRoot: true, hidden: true }), false, 'hidden inside the panel is the panel\'s own business');
    assert.equal(core.focusLost(null), true);
});
