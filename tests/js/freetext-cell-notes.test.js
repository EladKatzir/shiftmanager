'use strict';
// UI-03b fix round 4 (integration with UI-04): the REAL calendar-freetext-editor.js and the REAL calendar-cell-notes.js in one
// page (script order of _CalendarModeAssets: the editor first), on UI-04's fake DOM. Who owns Shift+F2, and that a marker
// click the editor held back and replayed still reaches the notes panel.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { jsPath } = require('./helpers');
const { FakeDocument, FakeEvent } = require('./fake-dom');

const settle = async (n) => { for (let i = 0; i < (n || 10); i++) await new Promise((r) => setImmediate(r)); };
const ANCHOR = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 };

function boot(options) {
    options = options || {};
    const doc = new FakeDocument();
    doc.documentElement.setAttribute('data-calendar-modes', 'on');
    doc.readyState = 'complete';
    const windowListeners = [];
    const requests = [];
    const win = {
        innerWidth: 1280, innerHeight: 800,
        location: { pathname: '/Calendar/Shifts', search: '', hash: '', origin: 'http://x', href: 'http://x/Calendar/Shifts', assign() {}, replace() {} },
        history: { state: null, length: 2, replaceState() {} },
        sessionStorage: { getItem: () => null, setItem() {}, removeItem() {} },
        addEventListener(type, fn, capture) { windowListeners.push({ type, fn, capture: capture === true || !!(capture && capture.capture) }); },
        removeEventListener() {},
        setTimeout, clearTimeout,
        getSelection: () => null,
        AppLocalizer: {}, Logger: { warn() {} }
    };
    win.window = win;
    const sandbox = {
        window: win, document: doc, console, Promise, setTimeout, clearTimeout, Intl, Date, URLSearchParams, JSON, Object, Array, String, Number, Math,
        parseInt, isNaN, encodeURIComponent, RegExp, Error,
        CustomEvent: class CustomEvent extends FakeEvent { constructor(type, init) { super(type, init); this.detail = init && init.detail; } },
        fetch: async (url) => {
            requests.push(String(url));
            const u = String(url);
            const body = u.indexOf('/CellLabels?') >= 0 ? { calendar: 'Alhut', level: 'Whole calendar', date: 'Monday', row: 'Morning' }
                : u.indexOf('/Cell?') >= 0 ? { anchor: {}, level: 'calendar', freeText: null, notes: [], inherited: [], permissions: { canAddNote: true, canOpenSource: false } } : null;
            return { status: body ? 200 : 404, text: async () => (body ? JSON.stringify(body) : '') };
        }
    };
    vm.createContext(sandbox);

    // The grid: one writable cell with a notes marker.
    const grid = doc.createElement('div'); grid.className = 'excel-calendar'; grid.setAttribute('data-annotations-enabled', ''); grid.setAttribute('data-annotation-scope', 'shifts:1:2');
    const row = doc.createElement('tr'); row.setAttribute('data-anchor-kind', 'slot'); row.setAttribute('data-anchor-target', '7');
    const cell = doc.createElement('td'); cell.className = 'excel-calendar__cell'; cell.setAttribute('data-date', '2026-01-05'); cell.setAttribute('tabindex', '0');
    const marker = doc.createElement('button'); marker.className = 'cal-notes-marker'; marker.textContent = '2';
    cell.appendChild(marker); row.appendChild(cell); grid.appendChild(row); doc.body.appendChild(grid);

    const unsaved = { on: !!options.unsaved, saveAll: 0 };
    let hooks = null;
    win.CalendarAnnotations = {
        anchorOf: (el) => (el && typeof el.closest === 'function' && (el.closest('td[data-date]') || el === cell) ? Object.assign({ writable: true, inWriteWindow: true, cell }, ANCHOR) : null),
        view: () => ({ scopeKey: 'shifts:1:2' }),
        setHooks(h) { hooks = h; }, failures: () => [], clearFailure() {}, isSaving: () => false, readCell: async () => ({ ok: false, reason: 'failed' }),
        normalizeText: (x) => String(x == null ? '' : x)
    };
    win.CalendarEditGuard = {
        register() {}, unregister() {}, navigate: async () => true,
        hasUnsavedWork: () => unsaved.on,
        saveAll: async () => { unsaved.saveAll++; unsaved.on = false; if (options.rerender) options.rerender({ doc, cell, marker }); return true; }
    };
    win.CalendarModes = { registerActivation() {}, onChange() {}, routeFor: () => 'none', activate() {} };

    for (const name of options.scripts || ['calendar-freetext-editor.js', 'calendar-cell-notes.js']) {
        vm.runInContext(fs.readFileSync(jsPath(name), 'utf8'), sandbox, { filename: name });
    }

    // What the notes script was asked for from outside (the editor), and what it then did: one GET Cell per panel it opens.
    // options.editorWork: the EDITOR itself has unsaved work — a save of a cell failed after its editor had moved on (the
    // runtime tells the editor through its onSaveFailed hook; the mark stays until the user resolves it).
    if (options.editorWork) {
        assert.ok(hooks && typeof hooks.onSaveFailed === 'function', 'the editor registered its hooks with the runtime');
        hooks.onSaveFailed({ scope: 'shifts:1:2', kind: 'slot', date: '2026-01-06', target: 9 }, { reason: 'failed', text: 'not saved yet' });
    }
    const opened = [];
    if (win.CalendarCellNotes) {
        const real = win.CalendarCellNotes.addNote;
        win.CalendarCellNotes.addNote = function (anchor, opts) { opened.push({ target: anchor && anchor.target, opener: opts && opts.opener }); return real.call(this, anchor, opts); };
    }
    const cellReads = () => requests.filter((u) => u.indexOf('/Cell?') >= 0).length;

    /** One event through the page as a browser sends it: window capture listeners, then the target and its ancestors, the document last. */
    function send(type, target, init) {
        const e = new FakeEvent(type, Object.assign({ button: 0 }, init || {}));
        e.target = target;
        e.stopImmediatePropagation = function () { this.cancelBubble = true; this.stopped = true; };
        for (const l of windowListeners.filter((x) => x.type === type && x.capture)) { l.fn.call(win, e); if (e.cancelBubble) return e; }
        target.dispatch(e);
        return e;
    }
    // A scripted click() on an element is a fresh click event through the page.
    const clickable = (el) => { el.click = () => send('click', el); return el; };
    clickable(marker);
    return { doc, win, cell, marker, opened, requests, unsaved, send, clickable, cellReads, asides: () => doc.querySelectorAll('#calCellNotesAside').length };
}

const shiftF2 = { key: 'F2', shiftKey: true, ctrlKey: false, altKey: false, metaKey: false, isComposing: false };

test('both scripts loaded: Shift+F2 on a grid cell opens exactly ONE notes panel — the editor\'s window handler owns the key', async () => {
    const p = boot();
    assert.equal(typeof p.win.CalendarFreeTextEditor.open, 'function');
    assert.equal(typeof p.win.CalendarCellNotes.addNote, 'function');
    const e = p.send('keydown', p.cell, shiftF2);
    await settle();
    assert.equal(e.defaultPrevented, true);
    assert.equal(e.cancelBubble, true, 'stopped: the notes script\'s own document handler never sees it');
    assert.equal(p.opened.length, 1, 'addNote was called once (CalendarCellNotes.addNote(anchor, opts))');
    assert.equal(p.opened[0].target, 7);
    assert.equal(p.opened[0].opener, p.cell, 'the cell is the opener: the focus returns to it when the panel closes');
    assert.equal(p.cellReads(), 1, 'one panel was opened: one read of the cell');
    assert.equal(p.asides(), 1);
    assert.equal(p.win.CalendarCellNotes.isOpen(), true);
});

test('only the notes script loaded (a page without the editor): its own Shift+F2 handler still opens one panel', async () => {
    const p = boot({ scripts: ['calendar-cell-notes.js'] });
    const e = p.send('keydown', p.cell, shiftF2);
    await settle();
    assert.equal(e.defaultPrevented, true);
    assert.equal(p.opened.length, 1);
    assert.equal(p.cellReads(), 1);
    assert.equal(p.asides(), 1);
});

test('both scripts loaded, nothing unsaved: a marker click goes straight to the notes panel, once', async () => {
    const p = boot();
    const e = p.send('click', p.marker);
    await settle();
    assert.equal(e.defaultPrevented, true);
    assert.equal(p.unsaved.saveAll, 0);
    assert.equal(p.cellReads(), 1);
    assert.equal(p.asides(), 1);
    assert.equal(p.win.CalendarCellNotes.isOpen(), true);
});

test('both scripts loaded, unsaved work: the editor holds the marker click, saves, and its REPLAYED click opens the notes panel once', async () => {
    const p = boot({ unsaved: true, editorWork: true });
    const first = p.send('click', p.marker);
    assert.equal(first.defaultPrevented, true);
    assert.equal(p.cellReads(), 0, 'not before the save');
    assert.equal(p.win.CalendarCellNotes.isOpen(), false);
    await settle();
    assert.equal(p.unsaved.saveAll, 1);
    assert.equal(p.cellReads(), 1, 'the notes script\'s window-capture handler saw the replayed click');
    assert.equal(p.asides(), 1);
    assert.equal(p.win.CalendarCellNotes.isOpen(), true);
});

test('both scripts loaded, unsaved work, the cell re-rendered by the save: the click is replayed on the NEW marker', async () => {
    let fresh = null, freshClicks = 0;
    const p = boot({
        unsaved: true, editorWork: true,
        rerender({ doc, cell, marker }) {
            cell.removeChild(marker);
            fresh = doc.createElement('button'); fresh.className = 'cal-notes-marker'; fresh.textContent = '3';
            cell.appendChild(fresh);
            fresh.click = () => { freshClicks++; p.send('click', fresh); };
        }
    });
    p.send('click', p.marker);
    await settle();
    assert.ok(fresh);
    assert.equal(freshClicks, 1);
    assert.equal(p.cellReads(), 1);
    assert.equal(p.win.CalendarCellNotes.isOpen(), true);
});

test('M-1 only an unsaved NOTE in the notes panel (the editor has no work): a marker click is NOT held — the notes script decides (its own discard / keep-editing dialog)', async () => {
    const p = boot({ unsaved: true });                          // the guard reports unsaved work; none of it is the editor's
    const e = p.send('click', p.marker);
    assert.equal(p.unsaved.saveAll, 0, 'the editor did not run saveAll (the notes input would refuse it and take the focus)');
    assert.equal(e.defaultPrevented, true, 'taken by the notes script itself');
    await settle();
    assert.equal(p.unsaved.saveAll, 0);
    assert.equal(p.cellReads(), 1, 'the click reached the notes script directly');
});
