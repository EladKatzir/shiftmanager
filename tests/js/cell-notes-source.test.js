'use strict';
// UI-04: static guards over the shipped script (no markup strings, no native dialogs, nothing that could turn user text
// into elements) and the pending-text stash that crosses a page load.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const FILE = path.join(JS_DIR, 'calendar-cell-notes.js');
const core = require(FILE);
const source = fs.readFileSync(FILE, 'utf8');
const code = source.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"\\])\/\/[^\n]*/g, '$1');

test('the script builds no markup from strings and calls no native dialog', () => {
    const forbidden = [
        [/\binnerHTML\b/, 'innerHTML'], [/\bouterHTML\b/, 'outerHTML'], [/\binsertAdjacentHTML\b/, 'insertAdjacentHTML'],
        [/\bdocument\.write\b/, 'document.write'], [/\beval\s*\(/, 'eval'], [/\bnew Function\b/, 'new Function'],
        [/\bsetTimeout\s*\(\s*['"]/, 'setTimeout with a string'], [/\bwindow\.(alert|confirm|prompt)\b/, 'window.alert/confirm/prompt'],
        [/(^|[^.\w$])(alert|prompt)\s*\(/m, 'alert/prompt'], [/(^|[^.\w$])confirm\s*\(/m, 'native confirm'],
        [/\bcreateContextualFragment\b/, 'createContextualFragment'], [/\bDOMParser\b/, 'DOMParser'], [/\.srcdoc\b/, 'srcdoc']
    ];
    for (const [pattern, name] of forbidden) assert.doesNotMatch(code, pattern, name);
});

test('user text only reaches the DOM through textContent / value / setAttribute (the mount is the only writer)', () => {
    assert.match(code, /\.textContent\s*=/);
    const sinks = code.match(/\.(innerText|outerText)\b/g) || [];
    assert.equal(sinks.length, 0);
    assert.doesNotMatch(code, /\.setAttribute\(\s*['"]on/, 'no inline handler attribute');
    assert.doesNotMatch(code, /\.setAttribute\(\s*['"]style['"]/, 'no inline style from data');
});

test('the script reads window.AppLocalizer only through the labels() alias and registers no global but CalendarCellNotes', () => {
    assert.equal((code.match(/AppLocalizer/g) || []).length, 1);
    const globals = (code.match(/window\.[A-Z][A-Za-z]+\s*=[^=]/g) || []).map((g) => g.replace(/\s*=.$/, ''));
    assert.deepEqual(globals, ['window.CalendarCellNotes'], globals.join(','));
});

test('the pending text stash: encoded for one anchor, fresh for ten minutes, never for another cell', () => {
    const anchor = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 };
    const now = 1000000;
    const raw = core.encodePending(anchor, 'typed in quick entry', now);
    assert.equal(typeof raw, 'string');
    assert.equal(core.decodePending(raw, anchor, now + 1000), 'typed in quick entry');
    assert.equal(core.decodePending(raw, Object.assign({}, anchor, { date: '2026-01-06' }), now + 1000), null, 'another cell');
    assert.equal(core.decodePending(raw, anchor, now + 11 * 60 * 1000), null, 'stale');
    assert.equal(core.decodePending(raw, anchor, now - 1), null, 'from the future');
    assert.equal(core.decodePending('not json', anchor, now), null);
    assert.equal(core.decodePending(JSON.stringify({ k: 'x', t: 5, at: now }), anchor, now), null);
    assert.equal(core.decodePending(null, anchor, now), null);
    assert.equal(core.encodePending(anchor, '', now), null, 'nothing to carry');
    assert.equal(core.encodePending({ scope: '', kind: 'slot', date: '2026-01-05', target: 7 }, 'x', now), null);
});
