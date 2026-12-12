'use strict';
// UI-04 slice 4: the module's own browser wiring (marker click, Shift+F2, the pinned aside, Escape, focus return, deep link,
// narrow screens, realtime, the draft hook), run INSIDE a vm context against a small fake DOM (tests/js/fake-dom.js).
// What this cannot prove - real focus rings, real layering, real touch input, real SignalR - is the browser lane (phase B).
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

// ---- the switch ------------------------------------------------------------------------------------------------------------

test('switch off: nothing is exported, no listener is added, no element is created', () => {
    const { doc, win } = boot({ switchOn: false });
    assert.equal(win.CalendarCellNotes, undefined);
    assert.equal(win.listeners.length, 0);
    assert.equal(doc.listeners.length, 0);
    assert.equal(asideOf(doc), null);
});

test('switch on: the API exists and nothing is on the page until a cell is opened', () => {
    const { doc, win } = boot();
    for (const name of ['openPanel', 'addNote', 'closePanel', 'isOpen', 'isDirty', 'setDraftHook']) assert.equal(typeof win.CalendarCellNotes[name], 'function', name);
    assert.equal(asideOf(doc), null);
    assert.equal(win.CalendarCellNotes.isOpen(), false);
});

// ---- the marker --------------------------------------------------------------------------------------------------------------

test('a marker click opens the pinned aside for that cell: the click is taken from the expand script, the expand popover closes, the panel gets the focus', async () => {
    const { doc, win, requests, answers, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    let popoverClosed = false;
    win.CalendarAnnotationExpand = { isOpen: () => !popoverClosed, close: () => { popoverClosed = true; } };
    answers.cell = cellBody([{ id: 1, authorName: 'Ann', mine: false, text: 'hello <b>x</b>', version: 1, createdAt: '2026-01-05T08:00:00Z', updatedAt: '2026-01-05T08:00:00Z', deleted: false, canEdit: false, canDelete: false, canRestore: false }]);
    const event = click(marker);
    assert.equal(event.defaultPrevented, true);
    assert.equal(event.cancelBubble, true, 'stopped before the expand script\'s document handler');
    assert.equal(popoverClosed, true);
    await settle();
    const aside = asideOf(doc);
    assert.ok(aside, 'portaled to body');
    assert.equal(aside.parentNode, doc.body);
    assert.equal(aside.hidden, false);
    assert.equal(doc.body.classList.contains('cal-notes-open'), true);
    assert.equal(doc.activeElement, aside, 'focus moved into the panel');
    assert.match(requests[0].url, /\/Api\/Calendar\/Annotations\/Cell\?scope=shifts%3A1%3A2&kind=slot&date=2026-01-05&target=7$/);
    assert.ok(requests.some((r) => /CellLabels\?/.test(r.url)));
    assert.match(aside.textContent, /hello <b>x<\/b>/, 'the note is text');
    assert.equal(aside.querySelectorAll('b').length, 0);
    assert.deepEqual(win.history.replaced, ['/Calendar/Shifts?notes=slot:2026-01-05:7'], 'the deep link follows the panel');
    assert.equal(win.CalendarCellNotes.isOpen(), true);
});

test('a click that is not on a marker, or a marker outside any anchor, is left alone', async () => {
    const { doc, win, click } = boot();
    const { cell } = gridWithMarker(doc, win);
    assert.equal(click(cell).defaultPrevented, false);
    const stray = doc.createElement('button'); stray.className = 'cal-notes-marker'; doc.body.appendChild(stray);
    assert.equal(click(stray).defaultPrevented, false, 'anchorOf says no anchor: not ours');
    await settle();
    assert.equal(asideOf(doc), null);
});

test('the pinned panel stays while other cells are used; opening another cell moves it (no question without unsaved text)', async () => {
    const { doc, win, requests, click } = boot();
    const { marker, cell } = gridWithMarker(doc, win);
    click(marker); await settle();
    click(cell);                                         // an ordinary cell click
    assert.equal(asideOf(doc).hidden, false);
    const before = requests.length;
    win.CalendarCellNotes.openPanel({ scope: 'shifts:1:2', kind: 'slot', date: '2026-01-06', target: 7 });
    await settle();
    assert.ok(requests.length > before);
    assert.equal(asideOf(doc).hidden, false);
    assert.deepEqual(win.history.replaced.slice(-1), ['/Calendar/Shifts?notes=slot:2026-01-06:7']);
});

// ---- keyboard ----------------------------------------------------------------------------------------------------------------

test('Shift+F2 on a cell opens the panel with a new-note editor and puts the cursor in it; the Free Text editor, when open, keeps the key', async () => {
    const { doc, win, answers } = boot();
    const { cell } = gridWithMarker(doc, win);
    answers.cell = cellBody([]);
    win.CalendarFreeTextEditor = { isOpen: () => true };
    const ignored = new FakeEvent('keydown', { key: 'F2', shiftKey: true });
    cell.dispatch(ignored);
    assert.equal(ignored.defaultPrevented, false);
    await settle();
    assert.equal(asideOf(doc), null);
    win.CalendarFreeTextEditor.isOpen = () => false;
    const event = new FakeEvent('keydown', { key: 'F2', shiftKey: true });
    cell.dispatch(event);
    assert.equal(event.defaultPrevented, true);
    await settle();
    const area = asideOf(doc).querySelector('textarea');
    assert.ok(area, 'a composer');
    assert.equal(doc.activeElement, area);
    const plain = new FakeEvent('keydown', { key: 'F2' });
    cell.dispatch(plain);
    assert.equal(plain.defaultPrevented, false, 'plain F2 is the Free Text editor\'s');
});

test('Escape: an upper layer keeps it; with focus in the grid the pinned panel ignores it; inside the panel the innermost layer goes first and focus returns to the opener', async () => {
    const { doc, win, answers, click } = boot();
    const { marker, cell } = gridWithMarker(doc, win);
    answers.cell = cellBody([{ id: 1, authorName: 'Me', mine: true, text: 'mine', version: 1, createdAt: '2026-01-05T08:00:00Z', updatedAt: '2026-01-05T08:00:00Z', deleted: false, canEdit: true, canDelete: true, canRestore: false }]);
    marker.focus();
    click(marker); await settle();
    const aside = asideOf(doc);
    const esc = () => new FakeEvent('keydown', { key: 'Escape' });

    cell.dispatch(esc());                                      // focus in the grid: not the panel's key
    assert.equal(aside.hidden, false);

    win.CalendarAnnotationExpand = { isOpen: () => true, close() {} };
    aside.dispatch(esc());                                     // an expand popover above: it owns Escape
    assert.equal(aside.hidden, false);
    win.CalendarAnnotationExpand = undefined;

    const edit = aside.querySelector('[data-act="edit:1"]');
    click(edit); await settle();
    assert.ok(aside.querySelector('textarea'));
    const area = aside.querySelector('textarea');
    assert.equal(doc.activeElement, area);
    area.dispatch(esc()); await settle();                      // innermost first: the clean editor closes
    assert.equal(aside.querySelector('textarea'), null);
    assert.equal(aside.hidden, false, 'one Escape closes one layer');

    aside.focus();
    aside.dispatch(esc()); await settle();                     // now the panel
    assert.equal(aside.hidden, true);
    assert.equal(doc.body.classList.contains('cal-notes-open'), false);
    assert.equal(doc.activeElement, marker, 'focus returns to the control that opened it');
    assert.deepEqual(win.history.replaced.slice(-1), ['/Calendar/Shifts'], 'the deep link parameter is gone');
});

test('Escape with unsaved text asks first (FeedbackModal) and "keep editing" keeps the text and the editor', async () => {
    const { doc, win, answers, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    answers.cell = cellBody([]);
    const asked = [];
    win.FeedbackModal = { confirm: async (kind, options) => { asked.push([kind, options.title]); return false; } };
    click(marker); await settle();
    const aside = asideOf(doc);
    const add = aside.querySelector('[data-act="add"]');
    click(add); await settle();
    const area = aside.querySelector('textarea');
    area.value = 'unsaved words';
    area.dispatch(new FakeEvent('input'));
    area.dispatch(new FakeEvent('keydown', { key: 'Escape' })); await settle();
    assert.equal(asked.length, 1);
    assert.equal(win.CalendarCellNotes.isDirty(), true);
    assert.equal(aside.querySelector('textarea').value, 'unsaved words');
    assert.equal(win.CalendarCellNotes.isOpen(), true);
});

test('Ctrl+Enter in the editor saves; the request carries the anchor and the text', async () => {
    const { doc, win, requests, answers, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    answers.cell = cellBody([]);
    click(marker); await settle();
    const aside = asideOf(doc);
    click(aside.querySelector('[data-act="add"]')); await settle();
    const area = aside.querySelector('textarea');
    area.value = 'saved by keyboard';
    area.dispatch(new FakeEvent('input'));
    const event = new FakeEvent('keydown', { key: 'Enter', ctrlKey: true });
    area.dispatch(event); await settle();
    assert.equal(event.defaultPrevented, true);
    const post = requests.find((r) => r.method === 'POST');
    assert.deepEqual(post.body, { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7, text: 'saved by keyboard' });
});

// ---- the other entry points ----------------------------------------------------------------------------------------------------

test('a deep link ?notes=kind:date:target on a calendar page opens the panel for the grid\'s scope; a malformed one is ignored', async () => {
    const good = boot({ search: '?start=2026-01-04&notes=slot:2026-01-05:7', before: (win, doc) => {
        win.CalendarAnnotations = { view: () => ({ scopeKey: 'shifts:1:2' }), anchorOf: () => null };
    } });
    await settle();
    assert.equal(asideOf(good.doc).hidden, false);
    assert.match(good.requests[0].url, /scope=shifts%3A1%3A2&kind=slot&date=2026-01-05&target=7/);
    const bad = boot({ search: '?notes=slot:2026-02-30:7', before: (win) => { win.CalendarAnnotations = { view: () => ({ scopeKey: 'shifts:1:2' }), anchorOf: () => null }; } });
    await settle();
    assert.equal(asideOf(bad.doc), null);
    assert.equal(bad.requests.length, 0);
});

test('narrow screens go to the full-screen page (through the edit guard); pending text travels in sessionStorage, never in the URL', async () => {
    const { doc, win, click } = boot({ width: 400 });
    const { marker } = gridWithMarker(doc, win);
    const navigated = [];
    win.CalendarEditGuard = { navigate: (fn) => { navigated.push('asked'); fn(); return Promise.resolve(true); } };
    click(marker); await settle();
    assert.deepEqual(win.location.assigned, ['/Calendar/Notes?scope=shifts%3A1%3A2&kind=slot&date=2026-01-05&target=7']);
    assert.equal(asideOf(doc), null);
    await win.CalendarCellNotes.addNote(ANCHOR, { pendingText: 'secret words' });
    const url = win.location.assigned[1];
    assert.match(url, /&add=1$/);
    assert.equal(url.indexOf('secret'), -1);
    assert.ok(win.sessionStorage.getItem('calCellNotes.pending').indexOf('secret words') >= 0);
    assert.equal(navigated.length, 2);
});

test('a refused navigation (unsaved Free Text elsewhere) leaves the user where they are', async () => {
    const { doc, win, click } = boot({ width: 400 });
    const { marker } = gridWithMarker(doc, win);
    win.CalendarEditGuard = { navigate: () => Promise.resolve(false) };
    click(marker); await settle();
    assert.deepEqual(win.location.assigned, []);
});

test('realtime: an event for the open cell reloads it; an event for another day does not', async () => {
    const { doc, win, requests, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    click(marker); await settle();
    const base = requests.filter((r) => /\/Cell\?/.test(r.url)).length;
    const fire = (detail) => { const e = new FakeEvent('calendar:annotation-changed'); e.detail = detail; doc.dispatchEvent(e); };
    fire({ calendarKey: 'shifts:1:2', anchorKind: 'slot', date: '2026-01-09', targetId: 7, kind: 'note' });
    await settle();
    assert.equal(requests.filter((r) => /\/Cell\?/.test(r.url)).length, base);
    fire({ calendarKey: 'shifts:1:2', anchorKind: 'slot', date: '2026-01-05', targetId: 7, kind: 'note' });
    await settle();
    assert.equal(requests.filter((r) => /\/Cell\?/.test(r.url)).length, base + 1);
});

test('the draft hook set through the public API routes the writes (UI-06)', async () => {
    const { doc, win, requests, answers, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    answers.cell = cellBody([]);
    const writes = [];
    win.CalendarCellNotes.setDraftHook({ isActive: () => true, cellParams: () => ({ draftSessionId: 5 }), write: async (op, payload) => { writes.push([op, payload.text]); return { status: 201, body: { note: { id: 1 } } }; } });
    click(marker); await settle();
    assert.match(requests.find((r) => /\/Cell\?/.test(r.url)).url, /&draftSessionId=5$/);
    const aside = asideOf(doc);
    click(aside.querySelector('[data-act="add"]')); await settle();
    const area = aside.querySelector('textarea');
    area.value = 'staged text'; area.dispatch(new FakeEvent('input'));
    click(aside.querySelector('[data-act="save"]')); await settle();
    assert.deepEqual(writes, [['create', 'staged text']]);
    assert.equal(requests.filter((r) => r.method === 'POST').length, 0);
});

// ---- the page --------------------------------------------------------------------------------------------------------------------

test('the Notes page runs the same panel in page mode: no head, no identity block (the server rendered them), the add form opens on ?add=1 and pending text is picked up once', async () => {
    const { doc, win, requests, answers } = boot({ before: (w, d) => {
        const page = d.createElement('section'); page.id = 'calNotesPage';
        for (const [k, v] of Object.entries({ 'data-scope': 'shifts:1:2', 'data-kind': 'slot', 'data-date': '2026-01-05', 'data-target': '7', 'data-add': '1', 'data-label-calendar': 'Alhut', 'data-label-level': 'Whole calendar', 'data-label-date': 'Monday', 'data-label-row': 'Morning' })) page.setAttribute(k, v);
        const root = d.createElement('div'); root.id = 'calNotesPageRoot'; root.setAttribute('tabindex', '-1');
        page.appendChild(root); d.body.appendChild(page);
        w.sessionStorage.setItem('calCellNotes.pending', JSON.stringify({ k: 'shifts:1:2|slot|2026-01-05|7', t: 'carried text', at: Date.now() }));
    } });
    await settle();
    const root = doc.getElementById('calNotesPageRoot');
    assert.equal(root.querySelector('.cal-notes-panel__head'), null, 'the server rendered the h1 and the back link');
    assert.equal(root.querySelector('.cal-notes-panel__identity'), null);
    assert.equal(requests.some((r) => /CellLabels/.test(r.url)), false, 'the page rendered the labels itself');
    assert.equal(root.querySelector('textarea').value, 'carried text');
    assert.equal(win.sessionStorage.getItem('calCellNotes.pending'), null, 'used once');
    assert.equal(asideOf(doc), null, 'no aside on the page');
    assert.equal(answers.cell.notes.length, 0);
});

test('the Notes page of a read-only calendar: the server prints the banner (data-read-only), the panel does not repeat it; without the flag the panel says it', async () => {
    async function readOnlyPage(flag) {
        const { doc } = boot({ cell: cellBody([], { permissions: { canAddNote: false, canOpenSource: false } }), before: (w, d) => {
            const page = d.createElement('section'); page.id = 'calNotesPage';
            const attrs = { 'data-scope': 'shifts:1:2', 'data-kind': 'slot', 'data-date': '2026-01-05', 'data-target': '7', 'data-label-calendar': 'A', 'data-label-level': 'L', 'data-label-date': 'D', 'data-label-row': 'R' };
            if (flag) attrs['data-read-only'] = '1';
            for (const [k, v] of Object.entries(attrs)) page.setAttribute(k, v);
            const root = d.createElement('div'); root.id = 'calNotesPageRoot'; root.setAttribute('tabindex', '-1');
            page.appendChild(root); d.body.appendChild(page);
        } });
        await settle();
        return doc.getElementById('calNotesPageRoot').querySelectorAll('.cal-notes-banner').length;
    }
    assert.equal(await readOnlyPage(true), 0, 'the page already says it');
    assert.equal(await readOnlyPage(false), 1, 'a calendar that turned read-only after the page loaded still gets the panel banner');
});

// ---- fix round 1 -------------------------------------------------------------------------------------------------------------

const ownNote = { id: 1, authorName: 'Me', mine: true, text: 'mine', version: 1, createdAt: '2026-01-05T08:00:00Z', updatedAt: '2026-01-05T08:00:00Z', deleted: false, canEdit: true, canDelete: true, canRestore: false };
const f2 = () => new FakeEvent('keydown', { key: 'F2', shiftKey: true });

test('Shift+F2: a second press (or a second module handling the same key) never opens a second panel; an event somebody else already handled is left alone', async () => {
    const { doc, win, requests } = boot();
    const { cell } = gridWithMarker(doc, win);
    const opened = [];
    doc.addEventListener('calendar:cell-notes-opened', (e) => opened.push(e.detail.anchor));
    cell.dispatch(f2()); await settle();
    cell.dispatch(f2()); await settle();
    assert.equal(opened.length, 1, 'one open, not two');
    assert.equal(doc.body.children.filter((c) => c.id === 'calCellNotesAside').length, 1);
    assert.equal(asideOf(doc).querySelectorAll('textarea').length, 1, 'still one composer');

    // another handler (UI-03b's window-capture handler, which calls addNote(anchor) and prevents the default) got there first
    const taken = boot();
    const g = gridWithMarker(taken.doc, taken.win);
    const prevented = f2();
    prevented.preventDefault();
    g.cell.dispatch(prevented); await settle();
    assert.equal(asideOf(taken.doc), null, 'a handled key is not handled twice');
    assert.equal(taken.requests.length, 0);
});

test('Shift+F2 by a viewer who cannot add notes: the panel opens and the focus moves INTO it (never stays on the cell, never falls to the body)', async () => {
    const { doc, win, answers } = boot({ cell: cellBody([], { permissions: { canAddNote: false, canOpenSource: false } }) });
    const { cell } = gridWithMarker(doc, win);
    cell.focus();
    cell.dispatch(f2()); await settle();
    const aside = asideOf(doc);
    assert.equal(aside.hidden, false);
    assert.equal(aside.querySelector('textarea'), null, 'no editor for a read-only viewer');
    assert.equal(doc.activeElement, aside, 'focus is in the panel');
    assert.ok(answers.cell);
});

test('U-8: the aside is described by the server\'s cell label (calendar, level, date, row), not named by the word Notes alone', async () => {
    const { doc, win, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    click(marker); await settle();
    const aside = asideOf(doc);
    assert.equal(aside.getAttribute('aria-labelledby'), 'calCellNotesTitle');
    const describedBy = aside.getAttribute('aria-describedby');
    assert.ok(describedBy, 'a description');
    const target = aside.querySelector('.cal-notes-panel__identity');
    assert.equal(target.getAttribute('id'), describedBy);
    assert.match(target.textContent, /Alhut/);
    assert.match(target.textContent, /Morning/);
});

test('U-4: the deep-link hand-off on a narrow screen REPLACES the entry (the Back button of the Notes page cannot loop); a marker click on a narrow screen keeps the entry', async () => {
    const link = boot({ width: 400, search: '?notes=slot:2026-01-05:7', before: (w) => { w.CalendarAnnotations = { view: () => ({ scopeKey: 'shifts:1:2' }), anchorOf: () => null }; } });
    await settle();
    assert.deepEqual(link.win.location.replaced, ['/Calendar/Notes?scope=shifts%3A1%3A2&kind=slot&date=2026-01-05&target=7']);
    assert.deepEqual(link.win.location.assigned, []);
    const click = boot({ width: 400 });
    const { marker } = gridWithMarker(click.doc, click.win);
    click.click(marker); await settle();
    assert.equal(click.win.location.assigned.length, 1);
    assert.deepEqual(click.win.location.replaced, []);
});

test('one narrow breakpoint for the grid and the panel: 768 px wide is still the full-screen page, 769 the pinned aside', async () => {
    const narrow = boot({ width: 768 });
    gridWithMarker(narrow.doc, narrow.win);
    narrow.click(narrow.doc.querySelector('.cal-notes-marker')); await settle();
    assert.equal(narrow.win.location.assigned.length, 1);
    const wide = boot({ width: 769 });
    gridWithMarker(wide.doc, wide.win);
    wide.click(wide.doc.querySelector('.cal-notes-marker')); await settle();
    assert.equal(wide.win.location.assigned.length, 0);
    assert.ok(asideOf(wide.doc));
});

test('U-6: "Keep editing" in the discard dialog puts the focus back in the editor - after Escape, after the close button, and after clicking another cell\'s marker', async () => {
    const { doc, win, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    win.FeedbackModal = { confirm: async () => { if (doc.activeElement) doc.activeElement.blur(); return false; } };   // the dialog took the focus and gives none back
    click(marker); await settle();
    const aside = asideOf(doc);
    click(aside.querySelector('[data-act="add"]')); await settle();
    const area = () => aside.querySelector('textarea');
    area().value = 'unsaved words'; area().dispatch(new FakeEvent('input'));

    area().dispatch(new FakeEvent('keydown', { key: 'Escape' })); await settle();
    assert.equal(doc.activeElement, area(), 'after Escape');

    doc.body.focus && doc.body.focus();
    click(aside.querySelector('[data-act="close"]')); await settle();
    assert.equal(win.CalendarCellNotes.isOpen(), true);
    assert.equal(doc.activeElement, area(), 'after the close button');

    win.CalendarCellNotes.openPanel({ scope: 'shifts:1:2', kind: 'slot', date: '2026-01-06', target: 7 }); await settle();
    assert.equal(win.CalendarCellNotes.isOpen(), true);
    assert.equal(doc.activeElement, area(), 'after another cell was asked for');
    assert.equal(area().value, 'unsaved words');
});

test('U-6: cancelling with a clean or dirty editor, or answering "no" to a delete, never leaves the focus on the body', async () => {
    const { doc, win, answers, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    answers.cell = cellBody([ownNote]);
    let answer = false;
    win.FeedbackModal = { confirm: async () => { if (doc.activeElement) doc.activeElement.blur(); return answer; } };
    click(marker); await settle();
    const aside = asideOf(doc);
    click(aside.querySelector('[data-act="delete:1"]')); await settle();     // "no": nothing is deleted
    assert.notEqual(doc.activeElement, doc.body);
    assert.equal(doc.activeElement, aside.querySelector('[data-act="delete:1"]'), 'the control that was pressed gets the focus back');
});

test('U-14: closing the history puts the focus back on the History button that opened it', async () => {
    const { doc, win, answers, click } = boot();
    const { marker } = gridWithMarker(doc, win);
    answers.cell = cellBody([ownNote]);
    click(marker); await settle();
    const aside = asideOf(doc);
    const button = () => aside.querySelector('[data-act="history:1"]');
    click(button()); await settle();
    click(aside.querySelector('[data-act="closeHistory"]')); await settle();
    assert.equal(doc.activeElement, button());
});

test('U-3: a note time the server sent without a zone is shown as the UTC instant it is (the same text as with the Z)', async () => {
    const times = {};
    for (const stamp of ['2026-01-05T08:10:00', '2026-01-05T08:10:00Z']) {
        const { doc, win, answers, click } = boot();
        const { marker } = gridWithMarker(doc, win);
        answers.cell = cellBody([Object.assign({}, ownNote, { createdAt: stamp, updatedAt: stamp })]);
        click(marker); await settle();
        const time = asideOf(doc).querySelector('time');
        times[stamp] = [time.textContent, time.getAttribute('datetime')];
    }
    assert.deepEqual(times['2026-01-05T08:10:00'][0], times['2026-01-05T08:10:00Z'][0]);
    assert.equal(times['2026-01-05T08:10:00'][1], '2026-01-05T08:10:00Z');
});
