'use strict';
// UI-03b (R119): the DOM-free decisions of the Free Text editor — key table, next writable anchor, overlay placement,
// the tray of 'staleOpening' texts, merged text — and of draft recovery (storage keys, purge, logout clearing).
const test = require('node:test');
const assert = require('node:assert/strict');
const { jsPath } = require('./helpers');

const editor = () => require(jsPath('calendar-freetext-editor.js'));
const drafts = () => require(jsPath('calendar-annotation-drafts.js'));

const key = (k, extra) => Object.assign({ key: k, shiftKey: false, altKey: false, ctrlKey: false, metaKey: false, isComposing: false }, extra || {});

// ---- key table (05 §9) ----------------------------------------------------------------------------------------------------

test('key table: Enter saves and moves down, Shift+Enter up, Tab next, Shift+Tab previous', () => {
    const { keyAction } = editor();
    assert.deepEqual(keyAction(key('Enter'), {}), { action: 'move', dir: 'down' });
    assert.deepEqual(keyAction(key('Enter', { shiftKey: true }), {}), { action: 'move', dir: 'up' });
    assert.deepEqual(keyAction(key('Tab'), {}), { action: 'move', dir: 'next' });
    assert.deepEqual(keyAction(key('Tab', { shiftKey: true }), {}), { action: 'move', dir: 'prev' });
});

test('key table: Alt+Enter is a newline; Escape discards; Ctrl+Enter saves and closes', () => {
    const { keyAction } = editor();
    assert.deepEqual(keyAction(key('Enter', { altKey: true }), {}), { action: 'newline' });
    assert.deepEqual(keyAction(key('Escape'), {}), { action: 'escape' });
    assert.deepEqual(keyAction(key('Enter', { ctrlKey: true }), {}), { action: 'commit' });
    assert.deepEqual(keyAction(key('Enter', { metaKey: true }), {}), { action: 'commit' });
});

test('key table: IME composition is respected — Enter, Tab and Escape do nothing while composing', () => {
    const { keyAction } = editor();
    for (const k of ['Enter', 'Tab', 'Escape']) {
        assert.deepEqual(keyAction(key(k, { isComposing: true }), {}), { action: 'none' }, k + ' with isComposing');
        assert.deepEqual(keyAction(key(k), { composing: true }), { action: 'none' }, k + ' between compositionstart and compositionend');
        assert.deepEqual(keyAction(key(k, { keyCode: 229 }), {}), { action: 'none' }, k + ' with keyCode 229');
    }
});

test('key table: the full-screen (mobile) editor keeps Enter native; Escape and Ctrl+Enter still act', () => {
    const { keyAction } = editor();
    assert.deepEqual(keyAction(key('Enter'), { fullscreen: true }), { action: 'none' });
    assert.deepEqual(keyAction(key('Enter', { shiftKey: true }), { fullscreen: true }), { action: 'none' });
    assert.deepEqual(keyAction(key('Escape'), { fullscreen: true }), { action: 'escape' });
    assert.deepEqual(keyAction(key('Enter', { ctrlKey: true }), { fullscreen: true }), { action: 'commit' });
});

test('key table: page shortcuts (Alt+Arrow, Ctrl+P) are swallowed while typing; other keys are left alone', () => {
    const { keyAction, isPageShortcut } = editor();
    assert.deepEqual(keyAction(key('ArrowLeft', { altKey: true }), {}), { action: 'swallow' });
    assert.deepEqual(keyAction(key('ArrowRight', { altKey: true }), {}), { action: 'swallow' });
    assert.deepEqual(keyAction(key('p', { ctrlKey: true }), {}), { action: 'swallow' });
    assert.deepEqual(keyAction(key('a'), {}), { action: 'none' });
    assert.deepEqual(keyAction(key('ArrowLeft'), {}), { action: 'none' });
    assert.deepEqual(keyAction(key('Tab', { ctrlKey: true }), {}), { action: 'none' });
    assert.equal(isPageShortcut(key('ArrowLeft', { altKey: true })), true);
    assert.equal(isPageShortcut(key('P', { ctrlKey: true })), true);
    assert.equal(isPageShortcut(key('p')), false);
    assert.equal(isPageShortcut(key('ArrowUp', { altKey: true })), false);
});

test('grid keys: F2 opens the editor, Shift+F2 adds a note, with a modifier or while composing nothing', () => {
    const { gridKeyAction } = editor();
    assert.equal(gridKeyAction(key('F2')), 'edit');
    assert.equal(gridKeyAction(key('F2', { shiftKey: true })), 'addNote');
    assert.equal(gridKeyAction(key('F2', { ctrlKey: true })), 'none');
    assert.equal(gridKeyAction(key('F2', { altKey: true })), 'none');
    assert.equal(gridKeyAction(key('F2', { isComposing: true })), 'none');
    assert.equal(gridKeyAction(key('Enter')), 'none');
});

// ---- next writable anchor ---------------------------------------------------------------------------------------------------

const D = ['2026-01-04', '2026-01-05', '2026-01-06'];
const row = (kind, target, opts) => Object.assign({
    kind, target, writable: true, hidden: false, cells: D.map((date) => ({ date }))
}, opts || {});

test('next anchor: Enter goes down the column and skips read-only, hidden and absent anchors', () => {
    const { nextAnchor } = editor();
    const rows = [
        row('slot', 1),
        row('slot', 2, { writable: false }),
        row('slot', 3, { hidden: true }),
        row('slot', 4, { cells: [{ date: D[0] }, { date: D[2] }] }),      // no cell on D[1]
        row('slot', 5)
    ];
    assert.deepEqual(nextAnchor({ rows }, { row: 0, date: D[1] }, 'down'), { row: 4, date: D[1] });
    assert.deepEqual(nextAnchor({ rows }, { row: 4, date: D[1] }, 'up'), { row: 0, date: D[1] });
});

test('next anchor: at the column end there is no next anchor (the editor closes, focus stays on the cell)', () => {
    const { nextAnchor } = editor();
    const rows = [row('slot', 1), row('slot', 2)];
    assert.equal(nextAnchor({ rows }, { row: 1, date: D[0] }, 'down'), null);
    assert.equal(nextAnchor({ rows }, { row: 0, date: D[0] }, 'up'), null);
});

test('next anchor: an identical mirrored anchor (the same kind and target in another row) is skipped', () => {
    const { nextAnchor } = editor();
    const rows = [row('person', 7), row('person', 7), row('person', 8)];
    assert.deepEqual(nextAnchor({ rows }, { row: 0, date: D[0] }, 'down'), { row: 2, date: D[0] });
    assert.deepEqual(nextAnchor({ rows: [row('person', 7), row('person', 7)] }, { row: 0, date: D[2] }, 'next'), null,
        'wrapping must not land on the mirror of the anchor being left');
});

test('next anchor: Tab moves to the next date and wraps to the next writable row; Shift+Tab reverses', () => {
    const { nextAnchor } = editor();
    const rows = [row('slot', 1), row('slot', 2, { writable: false }), row('slot', 3)];
    assert.deepEqual(nextAnchor({ rows }, { row: 0, date: D[0] }, 'next'), { row: 0, date: D[1] });
    assert.deepEqual(nextAnchor({ rows }, { row: 0, date: D[2] }, 'next'), { row: 2, date: D[0] }, 'row end wraps, skipping the read-only row');
    assert.deepEqual(nextAnchor({ rows }, { row: 2, date: D[0] }, 'prev'), { row: 0, date: D[2] });
    assert.equal(nextAnchor({ rows }, { row: 2, date: D[2] }, 'next'), null, 'last writable anchor of the grid');
    assert.equal(nextAnchor({ rows }, { row: 0, date: D[0] }, 'prev'), null);
});

test('next anchor (PDR-16): in RTL Tab still goes to the LATER date — reading direction, visually leftwards', () => {
    const { nextAnchor } = editor();
    const rows = [row('slot', 1)];
    assert.deepEqual(nextAnchor({ rows, rtl: true }, { row: 0, date: D[0] }, 'next'), { row: 0, date: D[1] });
    assert.deepEqual(nextAnchor({ rows, rtl: true }, { row: 0, date: D[1] }, 'prev'), { row: 0, date: D[0] });
});

test('next anchor: a date outside the write window and a cell that is not writable are skipped', () => {
    const { nextAnchor } = editor();
    const rows = [row('slot', 1, { cells: [{ date: D[0] }, { date: D[1], inWindow: false }, { date: D[2] }] })];
    assert.deepEqual(nextAnchor({ rows }, { row: 0, date: D[0] }, 'next'), { row: 0, date: D[2] });
    const header = row('header', 0, { cells: [{ date: D[0] }, { date: D[1], writable: false }, { date: D[2] }] });
    assert.deepEqual(nextAnchor({ rows: [header] }, { row: 0, date: D[0] }, 'next'), { row: 0, date: D[2] });
});

test('next anchor: an employee who can write only their own row stays in that row', () => {
    const { nextAnchor } = editor();
    const rows = [row('person', 1, { writable: false }), row('person', 2), row('person', 3, { writable: false })];
    assert.deepEqual(nextAnchor({ rows }, { row: 1, date: D[0] }, 'next'), { row: 1, date: D[1] });
    assert.equal(nextAnchor({ rows }, { row: 1, date: D[2] }, 'next'), null);
    assert.equal(nextAnchor({ rows }, { row: 1, date: D[1] }, 'down'), null);
});

test('next anchor: from the date header Enter goes down into the first writable row of that date', () => {
    const { nextAnchor } = editor();
    const rows = [row('header', 0), row('slot', 1, { writable: false }), row('slot', 2)];
    assert.deepEqual(nextAnchor({ rows }, { row: 0, date: D[1] }, 'down'), { row: 2, date: D[1] });
    assert.deepEqual(nextAnchor({ rows }, { row: 2, date: D[1] }, 'up'), { row: 0, date: D[1] });
});

test('next anchor: an unknown start row or direction gives null, never an exception', () => {
    const { nextAnchor } = editor();
    assert.equal(nextAnchor({ rows: [row('slot', 1)] }, { row: 9, date: D[0] }, 'down'), null);
    assert.equal(nextAnchor({ rows: [row('slot', 1)] }, { row: 0, date: D[0] }, 'sideways'), null);
    assert.equal(nextAnchor(null, null, 'down'), null);
});

// ---- overlay placement --------------------------------------------------------------------------------------------------------

const rect = (left, top, width, height) => ({ left, top, right: left + width, bottom: top + height, width, height });

test('placement: the overlay covers the cell, at least 220 px wide, aligned to the cell\'s start edge', () => {
    const { placeOverlay } = editor();
    const p = placeOverlay(rect(300, 200, 120, 40), rect(100, 100, 1000, 600), { minWidth: 220, height: 90 }, false);
    assert.equal(p.left, 300);
    assert.equal(p.top, 200);
    assert.equal(p.width, 220);
    assert.equal(p.flipped, false);
});

test('placement: near the inline-end edge it flips and keeps the cell\'s end edge', () => {
    const { placeOverlay } = editor();
    const p = placeOverlay(rect(950, 200, 120, 40), rect(100, 100, 1000, 600), { minWidth: 220, height: 90 }, false);
    assert.equal(p.left + p.width, 1070, 'the end edge stays on the cell');
    assert.equal(p.flipped, true);
});

test('placement: in RTL the start edge is the right edge; it flips near the left edge', () => {
    const { placeOverlay } = editor();
    const clip = rect(100, 100, 1000, 600);
    const start = placeOverlay(rect(700, 200, 120, 40), clip, { minWidth: 220, height: 90 }, true);
    assert.equal(start.left + start.width, 820);
    assert.equal(start.flipped, false);
    const flipped = placeOverlay(rect(120, 200, 120, 40), clip, { minWidth: 220, height: 90 }, true);
    assert.equal(flipped.left, 120);
    assert.equal(flipped.flipped, true);
});

test('placement: the overlay is clipped to the visible grid — never above its top edge or below its bottom edge', () => {
    const { placeOverlay } = editor();
    const clip = rect(100, 100, 1000, 600);
    const above = placeOverlay(rect(300, 20, 120, 40), clip, { minWidth: 220, height: 90 }, false);
    assert.equal(above.top, 100);
    assert.equal(above.detached, true, 'the cell is scrolled out of view');
    const below = placeOverlay(rect(300, 680, 120, 40), clip, { minWidth: 220, height: 90 }, false);
    assert.equal(below.top + 90, 700);
    const wide = placeOverlay(rect(300, 200, 120, 40), rect(100, 100, 180, 600), { minWidth: 220, height: 90 }, false);
    assert.equal(wide.width, 180, 'never wider than the visible grid');
    assert.equal(wide.left, 100);
});

test('placement: a cell wider than the minimum keeps its own width', () => {
    const { placeOverlay } = editor();
    const p = placeOverlay(rect(300, 200, 400, 40), rect(100, 100, 1000, 600), { minWidth: 220, height: 90 }, false);
    assert.equal(p.width, 400);
});

// ---- counter, merged text, tray --------------------------------------------------------------------------------------------------

test('counter: shown near the limit, flagged at and over it', () => {
    const { counterState } = editor();
    assert.deepEqual(counterState(10, 1000), { visible: false, over: false, text: '10 / 1000' });
    assert.deepEqual(counterState(900, 1000), { visible: true, over: false, text: '900 / 1000' });
    assert.deepEqual(counterState(1000, 1000), { visible: true, over: false, text: '1000 / 1000' });
    assert.deepEqual(counterState(1001, 1000), { visible: true, over: true, text: '1001 / 1000' });
});

test('merged text: mine, then theirs, each once; identical or empty sides are not repeated', () => {
    const { mergeTexts } = editor();
    assert.equal(mergeTexts('mine', 'theirs'), 'mine\ntheirs');
    assert.equal(mergeTexts('same', 'same'), 'same');
    assert.equal(mergeTexts('', 'theirs'), 'theirs');
    assert.equal(mergeTexts('mine', ''), 'mine');
});

test('tray: holds every stale text until the user deals with it; the same text of an anchor is not listed twice', () => {
    const { createTray } = editor();
    const tray = createTray();
    const a = { scope: 's', kind: 'slot', date: D[0], target: 1 };
    const b = { scope: 's', kind: 'slot', date: D[1], target: 1 };
    assert.equal(tray.size(), 0);
    const first = tray.add(a, 'one');
    tray.add(a, 'one');
    tray.add(a, 'two');
    tray.add(b, 'three');
    assert.equal(tray.size(), 3);
    assert.deepEqual(tray.list().map((e) => e.text), ['one', 'two', 'three']);
    assert.equal(tray.get(first.id).anchor, a);
    assert.equal(tray.remove(first.id), true);
    assert.equal(tray.remove(first.id), false);
    assert.equal(tray.size(), 2);
});

test('tray: an empty stale text is nothing to keep', () => {
    const { createTray } = editor();
    const tray = createTray();
    assert.equal(tray.add({ scope: 's', kind: 'slot', date: D[0], target: 1 }, ''), null);
    assert.equal(tray.size(), 0);
});

test('failure notice: every save failure names what the user should do; 404 is "switched off - copy your text" (NT-57)', () => {
    const { failureNotice } = editor();
    assert.equal(failureNotice({ reason: 'notFound' }), 'switchedOff');
    assert.equal(failureNotice({ reason: 'forbidden' }), 'forbidden');
    assert.equal(failureNotice({ reason: 'unauthorized' }), 'forbidden');
    assert.equal(failureNotice({ reason: 'invalid' }), 'invalid');
    assert.equal(failureNotice({ reason: 'timeout', outcomeUnknown: true }), 'unknown');
    assert.equal(failureNotice({ reason: 'network', outcomeUnknown: true }), 'unknown');
    assert.equal(failureNotice({ reason: 'server', outcomeUnknown: true }), 'unknown');
    assert.equal(failureNotice({ reason: 'server' }), 'failed');
    assert.equal(failureNotice({ reason: 'superseded' }), 'failed');
    assert.equal(failureNotice(null), 'failed');
});

// ---- draft recovery: keys ------------------------------------------------------------------------------------------------------

const ANCHOR_KEY = 'shifts:1:2:t5|slot|2026-01-05|7';

test('draft key: sm.annot.draft.v1:{userId}:{AnchorKey}:{tabId}, and it parses back although the anchor key has colons', () => {
    const { draftKey, parseDraftKey } = drafts();
    const k = draftKey(51, ANCHOR_KEY, 'tab9x');
    assert.equal(k, 'sm.annot.draft.v1:51:' + ANCHOR_KEY + ':tab9x');
    assert.deepEqual(parseDraftKey(k), { userId: '51', anchorKey: ANCHOR_KEY, tabId: 'tab9x' });
});

test('draft key: a key of another feature or a malformed one does not parse', () => {
    const { parseDraftKey } = drafts();
    assert.equal(parseDraftKey('sm.other:51:x:y'), null);
    assert.equal(parseDraftKey('sm.annot.draft.v1:51'), null);
    assert.equal(parseDraftKey('sm.annot.draft.v1::a|b|c|d:t'), null);
    assert.equal(parseDraftKey('sm.annot.draft.v1:51:a|b|c|d:'), null);
    assert.equal(parseDraftKey(null), null);
});

function memoryStorage(seed) {
    const map = new Map(Object.entries(seed || {}));
    return {
        get length() { return map.size; },
        key(i) { return Array.from(map.keys())[i] === undefined ? null : Array.from(map.keys())[i]; },
        getItem(k) { return map.has(k) ? map.get(k) : null; },
        setItem(k, v) { map.set(k, String(v)); },
        removeItem(k) { map.delete(k); },
        keys() { return Array.from(map.keys()); }
    };
}

const DAY = 24 * 60 * 60 * 1000;

test('draft store: written on input, read back as the newest draft of the anchor across tab ids, removed on save', () => {
    const { createDraftStore, draftKey } = drafts();
    const storage = memoryStorage();
    let now = 1000;
    const mine = createDraftStore({ storage, userId: 51, tabId: 'A', now: () => now });
    const other = createDraftStore({ storage, userId: 51, tabId: 'B', now: () => now });
    mine.save(ANCHOR_KEY, 'first', 3);
    now = 2000;
    other.save(ANCHOR_KEY, 'second', 3);
    assert.deepEqual(JSON.parse(storage.getItem(draftKey(51, ANCHOR_KEY, 'A'))), { text: 'first', baseVersion: 3, savedAt: 1000 });
    const newest = mine.newest(ANCHOR_KEY);
    assert.equal(newest.text, 'second');
    assert.equal(newest.tabId, 'B');
    assert.equal(newest.storageKey, draftKey(51, ANCHOR_KEY, 'B'));
    mine.remove(ANCHOR_KEY);
    assert.equal(storage.getItem(draftKey(51, ANCHOR_KEY, 'A')), null);
    assert.equal(mine.newest(ANCHOR_KEY).text, 'second', 'another tab\'s draft is that tab\'s unsaved text: it stays');
    mine.removeKey(newest.storageKey);
    assert.equal(mine.newest(ANCHOR_KEY), null);
});

test('draft store: another user\'s drafts are never offered', () => {
    const { createDraftStore } = drafts();
    const storage = memoryStorage();
    createDraftStore({ storage, userId: 77, tabId: 'A', now: () => 5 }).save(ANCHOR_KEY, 'not yours', 1);
    assert.equal(createDraftStore({ storage, userId: 51, tabId: 'A', now: () => 6 }).newest(ANCHOR_KEY), null);
});

test('draft store: page load purges other users\' entries, entries older than 14 days and unreadable ones — nothing else', () => {
    const { createDraftStore, draftKey } = drafts();
    const now = 100 * DAY;
    const storage = memoryStorage({
        [draftKey(51, ANCHOR_KEY, 'A')]: JSON.stringify({ text: 'fresh', baseVersion: 1, savedAt: now - DAY }),
        [draftKey(51, ANCHOR_KEY, 'B')]: JSON.stringify({ text: 'old', baseVersion: 1, savedAt: now - 15 * DAY }),
        [draftKey(77, ANCHOR_KEY, 'A')]: JSON.stringify({ text: 'other user', baseVersion: 1, savedAt: now }),
        [draftKey(51, 'x|slot|2026-01-01|1', 'A')]: 'not json',
        'theme': 'dark',
        'sm.annot.tab': 'A'
    });
    const removed = createDraftStore({ storage, userId: 51, tabId: 'A', now: () => now }).purge();
    assert.equal(removed, 3);
    assert.deepEqual(storage.keys().sort(), ['sm.annot.tab', draftKey(51, ANCHOR_KEY, 'A'), 'theme'].sort());
});

test('draft store: logout through the layout form clears that user\'s drafts only; the logged-out page clears every draft', () => {
    const { createDraftStore, draftKey } = drafts();
    const seed = () => memoryStorage({
        [draftKey(51, ANCHOR_KEY, 'A')]: '{"text":"a","baseVersion":1,"savedAt":1}',
        [draftKey(51, ANCHOR_KEY, 'B')]: '{"text":"b","baseVersion":1,"savedAt":1}',
        [draftKey(510, ANCHOR_KEY, 'A')]: '{"text":"c","baseVersion":1,"savedAt":1}',
        'theme': 'dark'
    });
    const one = seed();
    assert.equal(createDraftStore({ storage: one, userId: 51, tabId: 'A' }).clearUser(51), 2);
    assert.deepEqual(one.keys().sort(), [draftKey(510, ANCHOR_KEY, 'A'), 'theme'].sort(), 'user 510 is not user 51');
    const all = seed();
    assert.equal(createDraftStore({ storage: all, userId: null, tabId: 'A' }).clearAll(), 3);
    assert.deepEqual(all.keys(), ['theme']);
});

test('draft store: a storage that throws (private mode, quota) never breaks the editor', () => {
    const { createDraftStore } = drafts();
    const broken = {
        get length() { throw new Error('denied'); },
        key() { throw new Error('denied'); }, getItem() { throw new Error('denied'); },
        setItem() { throw new Error('quota'); }, removeItem() { throw new Error('denied'); }
    };
    const store = createDraftStore({ storage: broken, userId: 51, tabId: 'A', now: () => 1 });
    assert.equal(store.save(ANCHOR_KEY, 'text', 1), false);
    assert.equal(store.newest(ANCHOR_KEY), null);
    assert.equal(store.purge(), 0);
    assert.equal(store.clearAll(), 0);
    store.remove(ANCHOR_KEY);
});

test('draft store: without a user id nothing is written', () => {
    const { createDraftStore } = drafts();
    const storage = memoryStorage();
    assert.equal(createDraftStore({ storage, userId: null, tabId: 'A', now: () => 1 }).save(ANCHOR_KEY, 'text', 1), false);
    assert.equal(storage.length, 0);
});

test('other-tab notice: a storage event of the same user and anchor from ANOTHER tab id says "edited in another tab"', () => {
    const { otherTabEdit, draftKey } = drafts();
    const mine = { userId: 51, tabId: 'A' };
    assert.deepEqual(otherTabEdit({ key: draftKey(51, ANCHOR_KEY, 'B'), newValue: '{"text":"x"}' }, mine), { anchorKey: ANCHOR_KEY, editing: true });
    assert.deepEqual(otherTabEdit({ key: draftKey(51, ANCHOR_KEY, 'B'), newValue: null }, mine), { anchorKey: ANCHOR_KEY, editing: false });
    assert.equal(otherTabEdit({ key: draftKey(51, ANCHOR_KEY, 'A'), newValue: '{}' }, mine), null, 'this tab\'s own key');
    assert.equal(otherTabEdit({ key: draftKey(77, ANCHOR_KEY, 'B'), newValue: '{}' }, mine), null, 'another user');
    assert.equal(otherTabEdit({ key: 'theme', newValue: 'dark' }, mine), null);
    assert.equal(otherTabEdit({ key: null }, mine), null, 'storage.clear()');
});

// ==== fix round 1 ====================================================================================================================

test('U-I1 key table: while a panel or a failure notice shows, Tab moves the FOCUS, never the cell', () => {
    const { keyAction } = editor();
    assert.deepEqual(keyAction(key('Tab'), { panel: true }), { action: 'focus', dir: 'next' });
    assert.deepEqual(keyAction(key('Tab', { shiftKey: true }), { alert: true }), { action: 'focus', dir: 'prev' });
    assert.deepEqual(keyAction(key('Tab'), { panel: false }), { action: 'move', dir: 'next' }, 'nothing to resolve: Tab is the next cell');
    assert.deepEqual(keyAction(key('Tab', { isComposing: true }), { panel: true }), { action: 'none' });
    assert.deepEqual(keyAction(key('Tab', { ctrlKey: true }), { panel: true }), { action: 'none' });
    assert.deepEqual(keyAction(key('Enter'), { alert: true }), { action: 'move', dir: 'down' }, 'Enter keeps its meaning (save / retry in place)');
});

test('U-m2 key table: the full-screen editor keeps the focus inside itself — Tab cycles its controls', () => {
    const { keyAction } = editor();
    assert.deepEqual(keyAction(key('Tab'), { fullscreen: true }), { action: 'focus', dir: 'next' });
    assert.deepEqual(keyAction(key('Tab', { shiftKey: true }), { fullscreen: true }), { action: 'focus', dir: 'prev' });
});

test('U-I1 focus order: textarea, the buttons in order, and round again in both directions', () => {
    const { nextFocusIndex } = editor();
    assert.equal(nextFocusIndex(0, 4, false), 1);
    assert.equal(nextFocusIndex(3, 4, false), 0, 'wraps from the last button to the textarea');
    assert.equal(nextFocusIndex(0, 4, true), 3, 'Shift+Tab on the textarea goes to the last button');
    assert.equal(nextFocusIndex(2, 4, true), 1);
    assert.equal(nextFocusIndex(-1, 4, false), 0, 'focus was elsewhere: start at the textarea');
    assert.equal(nextFocusIndex(-1, 4, true), 3);
    assert.equal(nextFocusIndex(0, 1, false), 0);
    assert.equal(nextFocusIndex(0, 0, false), -1);
});

test('U-I2 what is announced: the panel and the failure are rebuilt only when THEY change, never on a saving flip', () => {
    const { renderSignatures } = editor();
    const base = { viewOnly: false, busy: false, saving: false, failure: 'failed', tooLong: false, changedElsewhere: false, otherTab: false,
        rowGone: false, panel: { type: 'conflict', server: { version: 4 } } };
    const idle = renderSignatures(base);
    const saving = renderSignatures(Object.assign({}, base, { saving: true }));
    assert.deepEqual(saving, idle, 'a save going out or coming back re-announces nothing');
    assert.notEqual(renderSignatures(Object.assign({}, base, { failure: 'forbidden' })).alert, idle.alert);
    assert.equal(renderSignatures(Object.assign({}, base, { failure: 'forbidden' })).panel, idle.panel);
    assert.notEqual(renderSignatures(Object.assign({}, base, { panel: { type: 'conflict', server: { version: 5 } } })).panel, idle.panel);
    assert.notEqual(renderSignatures(Object.assign({}, base, { changedElsewhere: true })).notices, idle.notices);
    assert.equal(renderSignatures(Object.assign({}, base, { changedElsewhere: true })).alert, idle.alert);
    assert.notEqual(renderSignatures(Object.assign({}, base, { panel: null })).panel, idle.panel);
});

// ---- U-I3: what a click in a cell body leaves alone ---------------------------------------------------------------------------------

const fs = require('node:fs');
const path = require('node:path');
const repo = (...parts) => fs.readFileSync(path.join(__dirname, '..', '..', ...parts), 'utf8');
const target = (matching) => ({ closest(selector) { return selector.split(',').map((x) => x.trim()).some((x) => matching.includes(x)) ? {} : null; } });
const noSelection = { isCollapsed: true, toString() { return ''; } };

test('U-I3 a click on a legacy day-note chip or panel, a legacy person-note chip, an assignment chip or the context indicator is not the cell body', () => {
    const { ignoresCellClick, CELL_BODY_IGNORE } = editor();
    for (const selector of ['.excel-calendar__day-notes', '.excel-calendar__day-note', '[data-legacy-note]', '[data-assignment-id]',
        '.excel-calendar__assignment', '.cal-ctx-ind', 'button', 'a']) {
        assert.ok(CELL_BODY_IGNORE.includes(selector), selector);
        assert.equal(ignoresCellClick(target([selector]), noSelection), true, selector);
    }
    assert.equal(ignoresCellClick(target([]), noSelection), false, 'the plain cell body opens the editor');
    assert.equal(ignoresCellClick(target([]), null), false);
});

test('U-I3 the selectors left alone are the ones the other modules and partials really use', () => {
    const details = repo('wwwroot', 'js', 'calendar-assignment-details.js');
    assert.match(details, /LEGACY_CHIP_SELECTOR = '\[data-legacy-note="B"\]'/);
    assert.match(details, /CHIP_SELECTOR = '\.excel-calendar__assignment\[data-details-type\]'/);
    assert.match(details, /if \(event\.defaultPrevented\) return null;/, 'a prevented click makes the details opener bail: the editor must not prevent it');
    assert.match(repo('Pages', 'Shared', 'Components', 'ExcelCalendarTable', '_CalendarRow.cshtml'), /data-legacy-note=\\"B\\"/);
    assert.match(repo('Pages', 'Shared', 'Components', 'ExcelCalendarTable', '_CalendarRow.cshtml'), /class=\\"cal-ctx-ind\\"/);
    assert.match(repo('Pages', 'Shared', 'Components', 'ExcelCalendarTable', 'Default.cshtml'), /class="excel-calendar__day-notes"/);
    assert.match(repo('wwwroot', 'js', 'calendar-day-notes-panel.js'), /excel-calendar__day-note/);
});

test('U-I3 releasing a text selection inside a cell is not an activation', () => {
    const { ignoresCellClick } = editor();
    assert.equal(ignoresCellClick(target([]), { isCollapsed: false, toString() { return 'Dana until 12'; } }), true);
    assert.equal(ignoresCellClick(target([]), { isCollapsed: false, toString() { return ''; } }), false, 'an empty range is no selection');
});

// ---- U-I4: the overlay never leaves the visible area --------------------------------------------------------------------------------

test('U-I4 placement: an overlay taller than the visible grid is capped to it and starts at its top — Save / Cancel stay on screen', () => {
    const { placeOverlay } = editor();
    const clip = rect(100, 150, 1000, 400);
    const p = placeOverlay(rect(300, 500, 120, 40), clip, { minWidth: 220, height: 900 }, false);
    assert.equal(p.top, 150);
    assert.equal(p.maxHeight, 400);
    assert.ok(p.top + p.maxHeight <= clip.bottom);
});

test('U-I4 placement: a grid too low for the panel gives the overlay the viewport instead (150 % zoom, 768 px)', () => {
    const { placeOverlay } = editor();
    const p = placeOverlay(rect(300, 300, 120, 40), rect(100, 260, 1000, 120), { minWidth: 220, height: 420, viewport: { top: 0, bottom: 512 } }, false);
    assert.ok(p.top >= 4 && p.top + 420 <= 512 - 4, 'fully visible inside the viewport, less a margin');
    assert.equal(p.top + p.maxHeight, 512 - 4, 'it may grow to the bottom margin of the viewport, not further');
    const taller = placeOverlay(rect(300, 300, 120, 40), rect(100, 260, 1000, 120), { minWidth: 220, height: 900, viewport: { top: 0, bottom: 512 } }, false);
    assert.equal(taller.top, 4);
    assert.equal(taller.maxHeight, 512 - 8, 'taller than the viewport: capped to it, and it scrolls inside');
});

test('U-I4 placement: an overlay that fits keeps its place; the cap is still the room below its top edge', () => {
    const { placeOverlay } = editor();
    const p = placeOverlay(rect(300, 200, 120, 40), rect(100, 100, 1000, 600), { minWidth: 220, height: 90 }, false);
    assert.equal(p.top, 200);
    assert.equal(p.maxHeight, 500, 'from its top edge to the bottom of the visible grid: it may grow that far, not further');
});

// ---- small rules --------------------------------------------------------------------------------------------------------------------

test('placeholders: a name with $& or $1 in it is inserted as it is', () => {
    const { fmt } = editor();
    assert.equal(fmt('This text was changed by {0}.', 'A$&B $1 $$'), 'This text was changed by A$&B $1 $$.');
    assert.equal(fmt('no placeholder', 'x'), 'no placeholder');
    assert.equal(fmt('{0}', null), '');
});

test('L-M6 the server\'s normalisation (AnnotationTextNormalizer.Normalize): line ends unified, C0 controls but LF and TAB removed, trimmed', () => {
    const { normalizeText } = editor();
    assert.equal(normalizeText('  a\r\nb\rc\t\u0001d \n'), 'a\nb\nc\td');
    assert.equal(normalizeText(' \r\n\t '), '');
    assert.equal(normalizeText(null), '');
    assert.match(repo('Services', 'Annotations', 'AnnotationTextNormalizer.cs'), /if \(c < ' ' && c != '\\n' && c != '\\t'\)/);
});

test('L-M6 merged text: a side that is only whitespace, or the same text but for whitespace at the ends, is not repeated', () => {
    const { mergeTexts } = editor();
    assert.equal(mergeTexts('mine', '  \n'), 'mine');
    assert.equal(mergeTexts('mine', 'mine\r\n'), 'mine');
    assert.equal(mergeTexts(' \n', 'theirs'), 'theirs');
});

// ---- the shared pencil ------------------------------------------------------------------------------------------------------------

function pencilWorld(overrides) {
    const calls = [];
    const pencil = { hidden: true };
    const cell = { children: [], appendChild(node) { this.children.push(node); calls.push('append'); } };
    const expand = { nameControl(p, c) { calls.push('name'); assert.equal(p, pencil); assert.equal(c, cell); assert.equal(p.hidden, false, 'named once it is shown in its cell'); } };
    return Object.assign({ calls, pencil, cell, expand, anchor: { writable: true, inWriteWindow: true }, ownPencil: false, editorOnCell: false, focusHeld: false }, overrides || {});
}

test('limit 8: the shared pencil shown in a writable cell is given its accessible name by the expand module', () => {
    const { placeSharedPencil } = editor();
    const w = pencilWorld();
    assert.equal(placeSharedPencil(w), true);
    assert.deepEqual(w.calls, ['append', 'name']);
    assert.equal(w.pencil.hidden, false);
});

test('the shared pencil works without the expand module, and with one that has no nameControl yet', () => {
    const { placeSharedPencil } = editor();
    assert.equal(placeSharedPencil(pencilWorld({ expand: null })), true);
    assert.equal(placeSharedPencil(pencilWorld({ expand: {} })), true);
});

test('the shared pencil is not shown where the user cannot write, outside the write window, beside a cell\'s own pencil or under the editor', () => {
    const { placeSharedPencil } = editor();
    for (const over of [{ anchor: null }, { anchor: { writable: false, inWriteWindow: true } }, { anchor: { writable: true, inWriteWindow: false } },
        { ownPencil: true }, { editorOnCell: true }]) {
        const w = pencilWorld(over);
        assert.equal(placeSharedPencil(w), false);
        assert.deepEqual(w.calls, []);
        assert.equal(w.pencil.hidden, true);
    }
});

test('U-m6 the shared pencil stays where it is while it holds the keyboard focus', () => {
    const { placeSharedPencil } = editor();
    const shown = pencilWorld({ focusHeld: true });
    shown.pencil.hidden = false;
    assert.equal(placeSharedPencil(shown), false, 'not moved to the cell under the mouse');
    assert.equal(shown.pencil.hidden, false, 'and not hidden');
    const unwritable = pencilWorld({ focusHeld: true, anchor: null });
    unwritable.pencil.hidden = false;
    placeSharedPencil(unwritable);
    assert.equal(unwritable.pencil.hidden, false);
});

// ---- U-I5 ---------------------------------------------------------------------------------------------------------------------------

test('U-I5 draft store: a page without a signed-in user id (error pages, public pages) purges NOTHING', () => {
    const { createDraftStore, draftKey } = drafts();
    const now = 100 * DAY;
    const storage = memoryStorage({
        [draftKey(51, ANCHOR_KEY, 'A')]: JSON.stringify({ text: 'kept', baseVersion: 1, savedAt: now - DAY }),
        [draftKey(51, ANCHOR_KEY, 'B')]: JSON.stringify({ text: 'old, but not this page\'s business', baseVersion: 1, savedAt: now - 15 * DAY })
    });
    for (const userId of [null, undefined, '', 'abc']) {
        assert.equal(createDraftStore({ storage, userId, tabId: 'A', now: () => now }).purge(), 0);
    }
    assert.equal(storage.keys().length, 2);
});

// ==== follow-up after re-review 1 ====================================================================================================

test('R136 key table: Tab cycles inside the editor only while an alert or a panel shows, or full screen', () => {
    const { keyAction } = editor();
    for (const ctx of [{ alert: true }, { panel: true }, { fullscreen: true }]) {
        assert.deepEqual(keyAction(key('Tab'), ctx), { action: 'focus', dir: 'next' }, JSON.stringify(ctx));
        assert.deepEqual(keyAction(key('Tab', { shiftKey: true }), ctx), { action: 'focus', dir: 'prev' });
    }
    // Only Save / Cancel showing (the unsaved state after Use draft / Use this text / Edit merged), or Close in the
    // read-only view: Tab keeps its grid meaning. Save / Cancel stay reachable by Enter / Escape and by pointer.
    assert.deepEqual(keyAction(key('Tab'), { alert: false, panel: false }), { action: 'move', dir: 'next' });
    assert.deepEqual(keyAction(key('Tab', { shiftKey: true }), {}), { action: 'move', dir: 'prev' });
    assert.deepEqual(keyAction(key('Tab'), { buttons: true }), { action: 'move', dir: 'next' }, 'buttons alone are no reason to cycle');
});

test('N1 a button that is locked while it has the focus hands the focus to the textarea first; after a keyboard Save the focus ends on the host cell', () => {
    const { lockButtons, focusAfterClose } = editor();
    let active = null;
    const save = { disabled: false }, keep = { disabled: false };
    active = save;                                              // the user tabbed to Save and pressed Enter
    const rescued = lockButtons([keep, save], true, active, () => { assert.equal(save.disabled, false, 'focus moves BEFORE the button dies'); active = 'textarea'; });
    assert.equal(rescued, true);
    assert.equal(active, 'textarea');
    assert.deepEqual([keep.disabled, save.disabled], [true, true]);
    // the save is stored: the editor closes with the focus still inside it
    assert.equal(focusAfterClose('commit', active === 'textarea'), 'host');

    assert.equal(lockButtons([keep, save], false, 'textarea', () => assert.fail('nothing to rescue')), false);
    assert.deepEqual([keep.disabled, save.disabled], [false, false]);
    assert.equal(lockButtons([keep, save], true, 'textarea', () => assert.fail('focus is not on a button')), false);
});

test('R124 where the focus goes when the editor closes: back to the cell only when the user ended the edit from inside it', () => {
    const { focusAfterClose } = editor();
    for (const reason of ['escape', 'end', 'commit']) assert.equal(focusAfterClose(reason, true), 'host', reason);
    for (const reason of ['escape', 'end', 'commit']) assert.equal(focusAfterClose(reason, false), null, 'focus was moved by the user: left there');
    for (const reason of ['outside', 'move', 'close']) assert.equal(focusAfterClose(reason, true), null, reason);
});

test('N4 the normalisation trims as .NET does: U+0085 is white space, U+FEFF is not (the reviewer\'s two cases)', () => {
    const { normalizeText, mergeTexts } = editor();
    assert.equal(normalizeText('same\uFEFF'), 'same\uFEFF', 'the server keeps a trailing U+FEFF: "same" is another text');
    assert.equal(normalizeText('same\u0085'), 'same', 'the server trims U+0085');
    assert.equal(normalizeText('\u00A0\u2003same\u3000'), 'same');
    assert.equal(mergeTexts('x\u0085', 'x'), 'x\u0085', 'the same text to the server: not repeated');
    assert.equal(mergeTexts('x\uFEFF', 'x'), 'x\uFEFF\nx', 'different texts to the server: both kept');
    assert.equal(normalizeText, require(jsPath('calendar-annotations.js')).normalizeText, 'the runtime\'s own mirror, not a copy');
});

test('N5 placement: a viewport is given, but an overlay that fits the visible grid stays inside the GRID', () => {
    const { placeOverlay } = editor();
    const clip = rect(100, 150, 1000, 400);                     // bottom 550
    const p = placeOverlay(rect(300, 500, 120, 40), clip, { minWidth: 220, height: 90, viewport: { top: 0, bottom: 900 } }, false);
    assert.equal(p.top, 460, 'pulled up to the grid\'s bottom edge, not left hanging below it in the viewport');
    assert.equal(p.maxHeight, 90);
});

// ==== follow-up 2 ====================================================================================================================

test('draft store: park() moves this tab\'s draft out of the tab\'s own slot; the tab\'s later writes and removes never touch it', () => {
    const { createDraftStore, parseDraftKey } = drafts();
    let now = 1000;
    const storage = memoryStorage();
    const store = createDraftStore({ storage, userId: 51, tabId: 'A', now: () => now });
    store.save(ANCHOR_KEY, 'first', 1);
    const offered = store.newest(ANCHOR_KEY);
    const parked = store.park(offered.storageKey);
    assert.notEqual(parked, offered.storageKey);
    assert.equal(parseDraftKey(parked).anchorKey, ANCHOR_KEY);
    assert.notEqual(parseDraftKey(parked).tabId, 'A');
    assert.equal(storage.keys().length, 1);
    assert.equal(store.newest(ANCHOR_KEY).text, 'first');
    assert.equal(store.newest(ANCHOR_KEY).savedAt, 1000, 'its age is kept (the 14-day purge still applies)');
    assert.equal(store.park(parked), parked, 'parking a parked draft, or another tab\'s, changes nothing');

    now = 2000;
    store.save(ANCHOR_KEY, 'second', 1);
    store.remove(ANCHOR_KEY);
    assert.deepEqual(storage.keys(), [parked]);
    store.save(ANCHOR_KEY, 'second', 1);
    const again = store.park(store.newest(ANCHOR_KEY).storageKey);
    assert.equal(storage.keys().length, 2, 'two undecided drafts do not overwrite each other');
    store.removeKey(again);
    store.removeKey(parked);
    assert.equal(storage.keys().length, 0);
    assert.equal(store.park('not a draft key'), 'not a draft key');
});

test('M1 the Node-only require of the editor sits behind the same guard as its export (a browser global `module` cannot throw at load)', () => {
    const source = fs.readFileSync(path.join(__dirname, '..', '..', 'wwwroot', 'js', 'calendar-freetext-editor.js'), 'utf8');
    const line = source.split('\n').find((l) => l.includes("require('./calendar-annotations.js')"));
    assert.ok(line.includes("typeof module !== 'undefined' && module.exports && typeof window === 'undefined'"), line);
});

// ==== fix round 4 ====================================================================================================================

test('draft store: park() keeps the draft\'s AGE — the 14-day purge counts from when it was typed, not from when it was offered', () => {
    const { createDraftStore } = drafts();
    let now = 100 * DAY;
    const storage = memoryStorage();
    const store = createDraftStore({ storage, userId: 51, tabId: 'A', now: () => now });
    store.save(ANCHOR_KEY, 'typed on day 100', 1);
    now = 110 * DAY;
    const parked = store.park(store.newest(ANCHOR_KEY).storageKey);
    assert.equal(store.newest(ANCHOR_KEY).savedAt, 100 * DAY);
    now = 114 * DAY + 1;
    assert.equal(store.purge(), 1, 'fourteen days after it was typed it goes');
    assert.equal(storage.getItem(parked), null);
});

test('draft store: park() that cannot write the new key (storage full) leaves the draft where it was', () => {
    const { createDraftStore } = drafts();
    const storage = memoryStorage();
    const store = createDraftStore({ storage, userId: 51, tabId: 'A', now: () => 1000 });
    store.save(ANCHOR_KEY, 'kept', 1);
    const original = store.newest(ANCHOR_KEY).storageKey;
    storage.setItem = () => { throw new Error('QuotaExceededError'); };
    assert.equal(store.park(original), original);
    assert.deepEqual(storage.keys(), [original]);
    assert.equal(store.newest(ANCHOR_KEY).text, 'kept');
});

// ==== fix round 5 ====================================================================================================================

test('draft store: parkOwn() parks whatever sits in this tab\'s own slot of the anchor, and says what it did', () => {
    const { createDraftStore } = drafts();
    const storage = memoryStorage();
    const store = createDraftStore({ storage, userId: 51, tabId: 'A', now: () => 1000 });
    assert.equal(store.parkOwn(ANCHOR_KEY), null, 'nothing in the slot');
    store.save(ANCHOR_KEY, 'mine', 3);
    const own = storage.keys()[0];
    const parked = store.parkOwn(ANCHOR_KEY);
    assert.equal(parked.text, 'mine');
    assert.equal(parked.parked, true);
    assert.notEqual(parked.storageKey, own);
    assert.deepEqual(storage.keys(), [parked.storageKey]);
    assert.equal(store.parkOwn(ANCHOR_KEY), null, 'the slot is empty again; a parked draft is not parked twice');

    store.save(ANCHOR_KEY, 'again', 3);
    const slot = storage.keys().find((k) => k !== parked.storageKey);
    storage.setItem = () => { throw new Error('QuotaExceededError'); };
    assert.deepEqual(store.parkOwn(ANCHOR_KEY), { storageKey: slot, text: 'again', parked: false }, 'storage full: it stays, and the caller is told');
    assert.equal(storage.keys().length, 2);
});
