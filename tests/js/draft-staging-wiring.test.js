'use strict';
// UI-06: the staging transport against the REAL browser scripts and the REAL notes controller.
//  - calendar-annotations.js in a page that is in the caller's Draft session sends its three transports through
//    window.CalendarDraftStaging (a save is staged, the reads carry the session id); off draft nothing changes; a draft page
//    WITHOUT the staging script refuses a save rather than writing it live.
//  - the Cell Notes controller with the real notes hook lists the staged changes and stages its writes.
const test = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');
const { makePage } = require('./helpers/fake_page');
const { jsPath, settle } = require('./helpers');

const draft = require(jsPath('calendar-draft-commit.js'));
const notesCore = require(jsPath('calendar-cell-notes.js'));

const ANCHOR = { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100 };

function jsonResponse(status, body) {
    return { status, ok: status >= 200 && status < 300, headers: { get: () => 'application/json' }, json: async () => body, text: async () => JSON.stringify(body) };
}

/** A page with the real scripts; `route(method, url, body)` answers every fetch. */
function page(draftSessionId, route, scripts) {
    const calls = [];
    const fetch = async (url, init) => {
        const method = (init && init.method) || 'GET';
        const body = init && init.body ? JSON.parse(init.body) : null;
        calls.push({ method, url: String(url), body });
        const answer = route(method, String(url), body);
        return jsonResponse(answer.status, answer.body);
    };
    const p = makePage({ window: { fetch, CalendarModes: { config: () => ({ draftSessionId }) } } });
    p.context.fetch = fetch;
    for (const name of scripts || ['calendar-annotations.js', 'calendar-clash-dialog.js', 'calendar-draft-commit.js']) p.load(name);
    return { win: p.window, calls };
}

const liveCell = { freeText: { text: 'live', version: 5 }, notes: [], permissions: { canWriteFreeText: true } };

test('browser: on a draft page the editor reads the staged value and its save is staged — no live FreeText request at all', async () => {
    let stagedText = 'earlier draft';
    const { win, calls } = page(7, (method, url, body) => {
        if (method === 'POST' && url === '/Api/Calendar/Annotations/Draft/FreeText') { stagedText = body.text; return { status: 200, body: { changeId: 3, staged: true } }; }
        if (url.indexOf('/Cell?') !== -1) return { status: 200, body: Object.assign({}, liveCell, { staged: { freeText: { changeId: 3, text: stagedText, baseVersion: 5 }, notes: [] } }) };
        return { status: 404, body: null };
    });
    assert.equal(typeof win.CalendarDraftStaging.postFreeText, 'function');
    assert.equal(typeof win.CalendarDraftCommit.commit, 'function');
    assert.equal(typeof win.CalendarClashDialog.choose, 'function');

    const cell = await win.CalendarAnnotations.readCell(ANCHOR);
    assert.equal(cell.ok, true);
    assert.equal(cell.text, 'earlier draft');
    assert.equal(cell.version, 5);
    assert.match(calls[0].url, /\/Api\/Calendar\/Annotations\/Cell\?.*draftSessionId=7$/);

    const result = await cell.opening.save('typed in the draft');
    await settle();
    assert.equal(result.ok, true);
    const posts = calls.filter((c) => c.method === 'POST');
    assert.deepEqual(posts.map((c) => c.url), ['/Api/Calendar/Annotations/Draft/FreeText']);
    assert.deepEqual(posts[0].body, { draftSessionId: 7, scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100, text: 'typed in the draft', baseVersion: 5 });
    assert.equal(calls.some((c) => c.url.split('?')[0] === '/Api/Calendar/Annotations/FreeText'), false);
    assert.equal(await win.CalendarEditGuard.saveAll(), true);
});

test('browser: off draft the same scripts write live, exactly as before', async () => {
    const { win, calls } = page(null, (method, url) => {
        if (method === 'POST') return { status: 200, body: { version: 6, savedAt: 'x' } };
        if (url.indexOf('/Cell?') !== -1) return { status: 200, body: liveCell };
        return { status: 404, body: null };
    });
    assert.equal(win.CalendarDraftStaging.isActive(), false);
    const cell = await win.CalendarAnnotations.readCell(ANCHOR);
    assert.equal(calls[0].url.indexOf('draftSessionId'), -1);
    const result = await cell.opening.save('live text');
    await settle();
    assert.equal(result.ok, true);
    const posts = calls.filter((c) => c.method === 'POST');
    assert.deepEqual(posts.map((c) => c.url), ['/Api/Calendar/Annotations/FreeText']);
    assert.equal(posts[0].body.baseVersion, 5);
});

test('browser: a draft page without the staging script refuses the save — the text is handed back, nothing is posted', async () => {
    const { win, calls } = page(7, (method, url) => {
        if (url.indexOf('/Cell?') !== -1) return { status: 200, body: liveCell };
        return { status: 200, body: { version: 6 } };
    }, ['calendar-annotations.js']);
    const cell = await win.CalendarAnnotations.readCell(ANCHOR);
    const result = await cell.opening.save('typed');
    assert.equal(result.ok, false);
    assert.equal(result.text, 'typed');
    assert.equal(calls.filter((c) => c.method === 'POST').length, 0);
    assert.equal(await win.CalendarEditGuard.saveAll(), false, 'a commit is held while the text is not stored');
});

// ---- the REAL notes panel on a page (M-1): a note is typed and saved through the panel's own buttons -------------------------

const fs = require('node:fs');
const vm = require('node:vm');
const { FakeDocument, FakeEvent } = require('./fake-dom');

/** A page with a grid cell and its notes marker, and the given real scripts in the order of _CalendarModeAssets. */
function notesPage(draftSessionId, scripts) {
    const doc = new FakeDocument();
    doc.documentElement.setAttribute('data-calendar-modes', 'on');
    doc.readyState = 'complete';
    const requests = [];
    const windowListeners = [];
    const win = {
        innerWidth: 1280,
        location: { pathname: '/Calendar/Shifts', search: '', hash: '', origin: 'http://x', assign() {}, replace() {} },
        history: { state: null, length: 2, replaceState() {} },
        sessionStorage: { getItem: () => null, setItem() {}, removeItem() {} },
        addEventListener(type, fn, capture) { windowListeners.push({ type, fn, capture: capture === true }); },
        removeEventListener() {},
        AppLocalizer: {}, Logger: { warn() {} },
        CalendarModes: { config: () => ({ draftSessionId }) }
    };
    win.window = win;
    const cellBody = { anchor: {}, level: 'calendar', freeText: null, notes: [], inherited: [], permissions: { canAddNote: true, canOpenSource: false } };
    const sandbox = {
        window: win, document: doc, console, Promise, setTimeout, clearTimeout, Intl, Date, URLSearchParams, JSON, Object, Array, String, Number, Math, parseInt, isNaN,
        encodeURIComponent, RegExp, Error,
        CustomEvent: class CustomEvent extends FakeEvent { constructor(type, init) { super(type, init); this.detail = init && init.detail; } },
        fetch: async (url, init) => {
            const method = (init && init.method) || 'GET';
            const u = String(url).split('?')[0];
            requests.push({ method, url: u, query: String(url).split('?')[1] || '', body: init && init.body ? JSON.parse(init.body) : null });
            let status = 404, body = null;
            if (u === '/Api/Calendar/Annotations/Cell') { status = 200; body = draftSessionId && /draftSessionId=/.test(String(url)) ? Object.assign({}, cellBody, { staged: { freeText: null, notes: [] } }) : cellBody; }
            else if (u === '/Api/Calendar/Annotations/CellLabels') { status = 200; body = { calendar: 'Alhut', level: 'Whole calendar', date: 'Monday', row: 'Morning' }; }
            else if (u === '/Api/Calendar/Annotations/Draft/Note') { status = 200; body = { changeId: 5, staged: true }; }
            else if (u === '/Api/Calendar/Annotations/Note') { status = 201; body = { note: { id: 1, text: 'x', version: 1, mine: true } }; }
            const text = body ? JSON.stringify(body) : '';
            return { status, ok: status < 300, headers: { get: () => 'application/json' }, json: async () => body, text: async () => text };
        }
    };
    vm.createContext(sandbox);

    const grid = doc.createElement('div'); grid.className = 'excel-calendar'; grid.setAttribute('data-annotations-enabled', ''); grid.setAttribute('data-annotation-scope', ANCHOR.scope); grid.setAttribute('tabindex', '-1');
    const row = doc.createElement('tr'); row.setAttribute('data-anchor-kind', 'slot'); row.setAttribute('data-anchor-target', String(ANCHOR.target));
    const cell = doc.createElement('td'); cell.setAttribute('data-date', ANCHOR.date); cell.setAttribute('tabindex', '0');
    const marker = doc.createElement('button'); marker.className = 'cal-notes-marker';
    cell.appendChild(marker); row.appendChild(cell); grid.appendChild(row); doc.body.appendChild(grid);
    const refreshed = [];
    win.CalendarAnnotations = {
        anchorOf: (el) => (el && typeof el.closest === 'function' && el.closest('td[data-date]') ? Object.assign({ writable: true, cell }, ANCHOR) : null),
        view: () => ({ scopeKey: ANCHOR.scope }),
        refreshAnchor: (anchor) => refreshed.push(anchor)
    };
    for (const name of scripts) vm.runInContext(fs.readFileSync(jsPath(name), 'utf8'), sandbox, { filename: name });

    function click(target) {
        const e = new FakeEvent('click', { button: 0 });
        e.target = target;
        for (const l of windowListeners.filter((x) => x.type === 'click' && x.capture)) { l.fn.call(win, e); if (e.cancelBubble) return e; }
        target.dispatch(e);
        return e;
    }

    /** Marker -> Add -> type -> Save: the user's own path to a note write. */
    async function addNoteThroughThePanel(text) {
        click(marker); await settle();
        const aside = doc.getElementById('calCellNotesAside');
        click(aside.querySelector('[data-act="add"]')); await settle();
        const area = aside.querySelector('textarea');
        area.value = text; area.dispatch(new FakeEvent('input'));
        click(aside.querySelector('[data-act="save"]')); await settle();
        return aside;
    }
    return { win, doc, requests, refreshed, addNoteThroughThePanel, posts: () => requests.filter((r) => r.method === 'POST') };
}

test('browser (M-1): on a draft page a note saved in the real panel is ONE POST to Draft/Note with the session id - the live /Note endpoint is never called', async () => {
    const p = notesPage(7, ['calendar-cell-notes.js', 'calendar-clash-dialog.js', 'calendar-draft-commit.js']);
    await p.addNoteThroughThePanel('typed in the draft');
    assert.deepEqual(p.posts().map((r) => r.url), ['/Api/Calendar/Annotations/Draft/Note']);
    assert.deepEqual(p.posts()[0].body, { draftSessionId: 7, scope: ANCHOR.scope, kind: 'slot', date: ANCHOR.date, target: 100, text: 'typed in the draft' });
    assert.equal(p.requests.some((r) => r.url === '/Api/Calendar/Annotations/Note'), false);
    assert.match(p.requests.find((r) => r.url === '/Api/Calendar/Annotations/Cell').query, /draftSessionId=7$/);
    assert.equal(p.refreshed.length, 1, 'the grid cell is refreshed for its draft marker');
});

test('browser (M-1): a draft page WITHOUT the staging script refuses the same save - nothing is posted, the typed text stays in the panel', async () => {
    const p = notesPage(7, ['calendar-cell-notes.js']);
    const aside = await p.addNoteThroughThePanel('typed in the draft');
    assert.deepEqual(p.posts(), [], 'neither live nor staged');
    assert.equal(aside.querySelector('textarea').value, 'typed in the draft', 'the editor stays open with the text');
});

test('browser (M-1): the control - off draft the very same steps write live (the write in the two tests above is real)', async () => {
    const p = notesPage(null, ['calendar-cell-notes.js', 'calendar-clash-dialog.js', 'calendar-draft-commit.js']);
    await p.addNoteThroughThePanel('a live note');
    assert.deepEqual(p.posts().map((r) => r.url), ['/Api/Calendar/Annotations/Note']);
    assert.equal(p.posts()[0].body.draftSessionId, undefined);
});

// ---- the notes controller with the real hook ------------------------------------------------------------------------------

function notesWorld() {
    const requests = [];
    const cell = {
        level: 'calendar', freeText: null, inherited: [],
        notes: [
            { id: 11, text: 'old', version: 2, mine: true, deleted: false, canEdit: true, canDelete: true, canRestore: false, authorName: 'Ann', createdAt: '2026-12-01T08:00:00Z', updatedAt: '2026-12-01T08:00:00Z' },
            { id: 12, text: 'to go', version: 1, mine: true, deleted: false, canEdit: true, canDelete: true, canRestore: false, authorName: 'Ann', createdAt: '2026-12-01T09:00:00Z', updatedAt: '2026-12-01T09:00:00Z' }
        ],
        permissions: { canAddNote: true, canWriteFreeText: true }
    };
    const stagedNotes = [
        { changeId: 6, op: 'noteEdit', noteId: 11, stagedNoteKey: null, text: 'edited in draft' },
        { changeId: 7, op: 'noteDelete', noteId: 12, stagedNoteKey: null, text: null }
    ];
    let nextChange = 8;
    const refreshed = [];
    const staging = draft.createStaging({
        sessionId: () => 7,
        afterNoteStaged: (anchor) => refreshed.push(anchor),
        request: async (method, url, body) => {
            requests.push({ method, url, body: body || null, via: 'hook' });
            if (url === '/Api/Calendar/Annotations/Draft/Note') {
                stagedNotes.push({ changeId: nextChange++, op: 'noteAdd', noteId: null, stagedNoteKey: 'k', text: body.text });
                return { status: 200, body: { changeId: nextChange - 1, staged: true } };
            }
            return { status: 200, body: { changeId: 1, staged: true } };
        }
    });
    const controller = notesCore.createController({
        fetchJson: async (method, url, body) => {
            requests.push({ method, url, body: body || null, via: 'panel' });
            if (method === 'GET' && url.indexOf('/Cell?') !== -1) {
                return url.indexOf('draftSessionId=7') !== -1
                    ? { status: 200, body: Object.assign({}, cell, { staged: { freeText: null, notes: stagedNotes.slice() } }) }
                    : { status: 200, body: cell };
            }
            if (method === 'GET') return { status: 200, body: { calendar: 'C', level: 'L', date: 'D', row: 'R' } };
            return { status: 500, body: null };
        },
        confirm: async () => true,
        guard: { register(i) { return i; }, unregister() {} },
        toast: () => {}, render: () => {}, onOpened: () => {}, onClosed: () => {}, onBlocked: () => {}
    });
    controller.setDraftHook(staging.notesHook);
    return { controller, requests, refreshed };
}

test('notes panel in a draft: the staged edit, deletion and add are listed as draft changes with the right actions', async () => {
    const { controller, requests } = notesWorld();
    await controller.open(ANCHOR);
    const live = controller.getState().groups.live;
    assert.deepEqual(live.map((n) => [n.id, n.text, n.staged || null]), [[11, 'edited in draft', 'edit'], [12, 'to go', 'delete']]);
    assert.deepEqual(notesCore.noteActions(live[0]), ['edit', 'delete', 'history']);
    assert.deepEqual(notesCore.noteActions(live[1]), ['history'], 'a note staged for deletion is not edited or deleted again');
    assert.match(requests.find((r) => r.url.indexOf('/Cell?') !== -1).url, /&draftSessionId=7$/);

    controller.startAdd('a new staged note');
    assert.equal((await controller.saveEditor()).ok, true);
    const posts = requests.filter((r) => r.method === 'POST');
    assert.deepEqual(posts.map((r) => [r.via, r.url]), [['hook', '/Api/Calendar/Annotations/Draft/Note']]);
    assert.deepEqual(posts[0].body, { draftSessionId: 7, scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100, text: 'a new staged note' });

    const after = controller.getState().groups.live;
    const added = after.find((n) => n.staged === 'add');
    assert.equal(added.text, 'a new staged note');
    assert.deepEqual(notesCore.noteActions(added), [], 'a note that exists only in the draft has no id to act on');
});

test('notes panel in a draft: the staged labels are drawn as text; a staged add has no time', async () => {
    const { controller } = notesWorld();
    await controller.open(ANCHOR);
    controller.startAdd('new one');
    await controller.saveEditor();
    const tree = notesCore.buildPanel(controller.getState(), {});
    const texts = [];
    (function walk(node) {
        if (!node || typeof node !== 'object') return;
        if (Array.isArray(node)) { node.forEach(walk); return; }
        if (typeof node.text === 'string') texts.push(node.text);
        if (node.attrs && /cal-note__draft/.test(node.attrs.class || '')) texts.push('[draft]');
        walk(node.children);
    })(tree);
    const joined = texts.join('|');
    assert.match(joined, /Draft: edited/);
    assert.match(joined, /Draft: will be deleted/);
    assert.match(joined, /Draft: new note/);
    assert.equal(texts.filter((x) => x === '[draft]').length, 3);
});
