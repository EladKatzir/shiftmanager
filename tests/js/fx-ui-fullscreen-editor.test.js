'use strict';
/**
 * FX-UI item 1 (browser finding B1-F3): at 412x915 touch the full-screen Free Text editor's Cancel button was off the screen.
 *
 * The cause: the shell header (`.app-header-right`, 467 px wide) makes the page overflow horizontally, so the LAYOUT viewport (the
 * box a `position: fixed` element is laid out in) is 508 px wide while the screen - the VISUAL viewport - is 412 px. The full-screen
 * editor is `inset: 0` and `position()` only followed the visual viewport vertically (top / height, for the on-screen keyboard), so
 * it spanned the 508 px and Save / Cancel ended up to the right of the screen.
 *
 * The fix sizes the full-screen editor from the visual viewport in BOTH directions: `fullscreenBox` (pure) and `position()`.
 *   1. the pure rule;
 *   2. the real calendar-freetext-editor.js on a fake touch page whose layout viewport is wider than its visual viewport;
 *   3. the source pins (the CSS fallback stays `inset: 0`; the non-full-screen path leaves no inline `right` behind).
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { jsPath } = require('./helpers');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const editorCore = () => require(jsPath('calendar-freetext-editor.js'));
const settle = async (n) => { for (let i = 0; i < (n || 10); i++) await new Promise((r) => setImmediate(r)); };
const ANCHOR = { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-21', target: 1 };

// ---- 1. the pure rule ----------------------------------------------------------------------------------------------------------

test('fullscreenBox: the full-screen editor takes the visual viewport (412x915 on a 412 px screen)', () => {
    const { fullscreenBox } = editorCore();
    assert.deepEqual(fullscreenBox({ offsetLeft: 0, offsetTop: 0, width: 412, height: 915 }), { left: 0, top: 0, width: 412, height: 915 });
});

test('fullscreenBox: the on-screen keyboard shrinks the height, panning moves the left / top edge', () => {
    const { fullscreenBox } = editorCore();
    assert.deepEqual(fullscreenBox({ offsetLeft: 0, offsetTop: 0, width: 412, height: 520 }), { left: 0, top: 0, width: 412, height: 520 });
    assert.deepEqual(fullscreenBox({ offsetLeft: 96, offsetTop: 40, width: 412, height: 520 }), { left: 96, top: 40, width: 412, height: 520 });
});

test('fullscreenBox: fractional values (pinch zoom) are rounded to whole pixels', () => {
    const { fullscreenBox } = editorCore();
    assert.deepEqual(fullscreenBox({ offsetLeft: 10.4, offsetTop: 0.6, width: 205.5, height: 457.4 }), { left: 10, top: 1, width: 206, height: 457 });
});

test('fullscreenBox: no visual viewport, or a degenerate one, gives null (the CSS inset: 0 applies)', () => {
    const { fullscreenBox } = editorCore();
    assert.equal(fullscreenBox(null), null);
    assert.equal(fullscreenBox(undefined), null);
    assert.equal(fullscreenBox({}), null);
    assert.equal(fullscreenBox({ offsetLeft: 0, offsetTop: 0, width: 0, height: 915 }), null);
    assert.equal(fullscreenBox({ offsetLeft: 0, offsetTop: 0, width: 412, height: 0 }), null);
    assert.equal(fullscreenBox({ offsetLeft: 0, offsetTop: 0, width: NaN, height: 915 }), null);
});

test('fullscreenBox: a missing or non-numeric offset counts as 0', () => {
    const { fullscreenBox } = editorCore();
    assert.deepEqual(fullscreenBox({ width: 412, height: 915 }), { left: 0, top: 0, width: 412, height: 915 });
    assert.deepEqual(fullscreenBox({ offsetLeft: NaN, offsetTop: undefined, width: 412, height: 915 }), { left: 0, top: 0, width: 412, height: 915 });
});

// ---- 2. the real script on a touch page whose layout viewport is wider than the screen -----------------------------------------

/**
 * The shared fake page's classList.toggle has no `force` argument and loses its `this` (a bug of the helper, harmless to the tests that
 * never reach a toggle). The editor toggles its full-screen class with `force`, so the elements of THIS page get a real classList.
 * Per instance on purpose: the helper's prototype is shared by every test file of the process.
 */
function withRealClassList(doc) {
    const create = doc.createElement.bind(doc);
    doc.createElement = (tag) => {
        const element = create(tag);
        Object.defineProperty(element, 'classList', {
            get() {
                const list = () => element.className.split(/\s+/).filter(Boolean);
                const api = {
                    contains: (c) => list().includes(c),
                    add: (c) => { if (!list().includes(c)) element.className = list().concat(c).join(' '); },
                    remove: (c) => { element.className = list().filter((x) => x !== c).join(' '); },
                    toggle: (c, force) => {
                        const on = force === undefined ? !list().includes(c) : !!force;
                        if (on) api.add(c); else api.remove(c);
                        return on;
                    }
                };
                return api;
            }
        });
        return element;
    };
}

/** A touch page (the editor is full screen there) with one writable cell; `visual` is window.visualViewport (null = unsupported). */
async function openOnTouchPage(visual) {
    const page = createPage({ touch: true });
    const doc = page.doc;
    withRealClassList(doc);
    doc.documentElement.setAttribute('data-calendar-modes', 'on');
    page.win.innerWidth = 508;                       // the layout viewport: wider than the 412 px screen (the page overflows)
    page.win.innerHeight = 915;
    const listeners = [];
    if (visual) {
        page.win.visualViewport = Object.assign({
            addEventListener(type, fn) { listeners.push({ type, fn }); },
            removeEventListener() { }
        }, visual);
    }
    const content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, []);
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': ANCHOR.date }, [content]);
    const row = node(doc, 'tr', { 'data-anchor-kind': 'slot', 'data-anchor-target': '1' }, [cell]);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'shifts', 'data-annotation-scope': ANCHOR.scope, 'data-annotations-enabled': '' },
        [node(doc, 'table', {}, [node(doc, 'tbody', {}, [row])])]);
    doc.body.appendChild(grid);
    const opening = { text: 'stored', version: 3, save: async () => ({ ok: true, noChange: true }), release() { } };
    page.win.CalendarAnnotations = {
        anchorOf: () => null,
        readCell: async () => ({ ok: true, canWrite: true, text: 'stored', version: 3, opening, updatedByName: null, updatedAt: null }),
        view: () => ({ scopeKey: ANCHOR.scope }), setHooks() { }, failures: () => [], clearFailure() { }, isSaving: () => false,
        normalizeText: (x) => String(x == null ? '' : x)
    };
    page.win.CalendarEditGuard = { register() { return true; }, unregister() { }, hasUnsavedWork: () => false, saveAll: async () => true, navigate: async () => true };
    page.win.CalendarModes = { registerActivation() { }, onChange() { }, routeFor: () => 'none', activate() { } };
    loadScripts(page, ['calendar-freetext-editor.js']);
    domContentLoaded(page);
    await page.win.CalendarFreeTextEditor.open(Object.assign({ writable: true, inWriteWindow: true, cell }, ANCHOR));
    await settle();
    const overlay = doc.querySelector('.cal-ft-editor');
    assert.ok(overlay, 'the editor overlay was built');
    assert.equal(page.win.CalendarFreeTextEditor.isOpen(), true, 'the premise: the editor is open');
    assert.ok(overlay.classList.contains('cal-ft-editor--fullscreen'), 'the premise: a touch page gets the full-screen editor');
    const fire = (type) => listeners.filter((l) => l.type === type).forEach((l) => l.fn());
    return { page, doc, overlay, fire, listeners };
}

test('page: on a 412 px screen with a 508 px layout viewport the full-screen editor is as wide as the SCREEN, from its left edge', async () => {
    const p = await openOnTouchPage({ offsetLeft: 0, offsetTop: 0, width: 412, height: 915 });
    assert.equal(p.overlay.style.width, '412px', 'not the 508 px layout viewport: Save and Cancel stay on the screen');
    assert.equal(p.overlay.style.left, '0px');
    assert.equal(p.overlay.style.top, '0px');
    assert.equal(p.overlay.style.height, '915px');
});

test('page: the inline-end edge is released (right: auto), so the width decides in right-to-left pages too', async () => {
    const p = await openOnTouchPage({ offsetLeft: 0, offsetTop: 0, width: 412, height: 915 });
    assert.equal(p.overlay.style.right, 'auto', 'the CSS inset: 0 would over-constrain the box: in an RTL page `left` would be the one ignored');
});

test('page: the on-screen keyboard (visual viewport resize) shrinks the editor to what is left; Save / Cancel stay above it', async () => {
    const p = await openOnTouchPage({ offsetLeft: 0, offsetTop: 0, width: 412, height: 915 });
    Object.assign(p.page.win.visualViewport, { height: 520 });
    p.fire('resize');
    assert.equal(p.overlay.style.height, '520px');
    assert.equal(p.overlay.style.width, '412px');
});

test('page: panning the page sideways (visual viewport scroll) moves the editor with the screen', async () => {
    const p = await openOnTouchPage({ offsetLeft: 0, offsetTop: 0, width: 412, height: 915 });
    Object.assign(p.page.win.visualViewport, { offsetLeft: 96, offsetTop: 30 });
    p.fire('scroll');
    assert.equal(p.overlay.style.left, '96px');
    assert.equal(p.overlay.style.top, '30px');
    assert.equal(p.overlay.style.width, '412px');
});

test('page: without a visual viewport the editor falls back to the stylesheet (no inline box at all)', async () => {
    const p = await openOnTouchPage(null);
    for (const name of ['left', 'right', 'width', 'top', 'height']) assert.equal(p.overlay.style[name] || '', '', name + ' is left to the CSS (inset: 0)');
});

// ---- 3. the source pins ------------------------------------------------------------------------------------------------------------

const SOURCE = fs.readFileSync(jsPath('calendar-freetext-editor.js'), 'utf8').replace(/\r\n/g, '\n');
const CSS = fs.readFileSync(path.join(__dirname, '..', '..', 'wwwroot', 'css', 'calendar-annotations.css'), 'utf8').replace(/\r\n/g, '\n');

function fullscreenBranch() {
    const start = SOURCE.indexOf('function position() {');
    assert.ok(start > 0, 'position() exists');
    const body = SOURCE.slice(start, SOURCE.indexOf('function queuePosition()', start));
    const fs1 = body.indexOf('if (fullscreen) {');
    return { body, fullscreen: body.slice(fs1, body.indexOf('\n        }\n', fs1)), rest: body.slice(body.indexOf('\n        }\n', fs1)) };
}

test('source: position() sizes the full-screen editor from fullscreenBox(window.visualViewport) in both directions', () => {
    const { fullscreen } = fullscreenBranch();
    assert.match(fullscreen, /fullscreenBox\(window\.visualViewport\)/, 'one rule, from the visual viewport');
    for (const part of ['box.left', 'box.top', 'box.width', 'box.height']) assert.ok(fullscreen.includes(part), part);
    assert.match(fullscreen, /style\.right = box \? 'auto' : ''/, 'the inline-end edge is released with the box');
});

test('source: the non-full-screen path takes the inline right back, so nothing of the full-screen box is left on the overlay', () => {
    const { rest } = fullscreenBranch();
    assert.match(rest, /overlay\.style\.right = '';/);
});

test('source: the stylesheet fallback of the full-screen editor stays inset: 0 (used when the browser has no visual viewport)', () => {
    const rule = CSS.slice(CSS.indexOf('.cal-ft-editor--fullscreen {'));
    const block = rule.slice(0, rule.indexOf('}'));
    assert.match(block, /inset: 0;/);
    assert.match(block, /inline-size: auto;/);
    assert.match(block, /max-inline-size: none;/);
});
