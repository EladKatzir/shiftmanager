'use strict';
// UI-03b fix round 4: the editor against the objects the BROWSER really publishes.
// A member the editor uses on another module's window object must exist on that object as the real script builds it in a
// page — not only on the DOM-free core the other tests inject. (The round-2 bug: `park` existed on the core store and not
// on window.CalendarAnnotationDrafts, so nothing was parked in the browser and 520 tests were green.)
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { makePage } = require('./helpers/fake_page');

/** The editor's source without comments and string literals (a member named in prose is not a use). */
function code() {
    // Always the SOURCE (the minifier renames locals); the objects below come from the scripts under test (SM_TEST_JS_DIR).
    return fs.readFileSync(path.join(__dirname, '..', '..', 'wwwroot', 'js', 'calendar-freetext-editor.js'), 'utf8')
        .replace(/\/\*[\s\S]*?\*\//g, ' ')
        .replace(/(^|[^:'"\\])\/\/[^\n]*/g, '$1')
        .replace(/'(?:[^'\\\n]|\\.)*'|"(?:[^"\\\n]|\\.)*"/g, "''");
}

// How the editor reaches each object: the accessor functions and `window.X`, plus every local it assigns one of them to
// (found in the source, e.g. `var store = drafts();`).
const OBJECTS = {
    CalendarAnnotations: ['annotations()', 'api()', 'deps.api()', 'window.CalendarAnnotations'],
    CalendarEditGuard: ['editGuard()', 'guard()', 'deps.guard()', 'window.CalendarEditGuard'],
    CalendarAnnotationDrafts: ['drafts()', 'deps.drafts()', 'window.CalendarAnnotationDrafts'],
    CalendarModes: ['window.CalendarModes'],
    CalendarAnnotationExpand: ['window.CalendarAnnotationExpand'],
    CalendarCellNotes: ['window.CalendarCellNotes']
};
const escape = (text) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

function membersUsed(source, accessors) {
    const used = new Set();
    const names = new Set();
    for (const accessor of accessors) {
        const direct = new RegExp('(?<![\\w.])' + escape(accessor) + '\\.(\\w+)', 'g');
        for (const m of source.matchAll(direct)) used.add(m[1]);
        // locals and object properties that hold the object: `var x = accessor;`, `x = accessor || null`, `expand: accessor`
        const alias = new RegExp('(?:var\\s+|[,{]\\s*)?(\\w+)\\s*[=:]\\s*' + escape(accessor) + '\\s*(?:\\|\\|\\s*null\\s*)?[;,}\\n]', 'g');
        for (const m of source.matchAll(alias)) names.add(m[1]);
    }
    for (const name of names) {
        const viaAlias = new RegExp('(?<![\\w.])(?:o\\.)?' + escape(name) + '\\.(\\w+)', 'g');
        for (const m of source.matchAll(viaAlias)) used.add(m[1]);
    }
    return { used: Array.from(used).sort(), aliases: Array.from(names).sort() };
}

function page() {
    const p = makePage();
    for (const name of ['calendar-annotation-drafts.js', 'calendar-annotations.js', 'calendar-modes.js', 'calendar-annotation-expand.js', 'calendar-cell-notes.js']) p.load(name);
    return p.window;
}

test('every member the editor uses on another module\'s window object exists on the object the real script publishes', () => {
    const source = code();
    const win = page();
    const report = {};
    for (const [objectName, accessors] of Object.entries(OBJECTS)) {
        const object = win[objectName];
        assert.ok(object, objectName + ' is published by its script');
        const { used, aliases } = membersUsed(source, accessors);
        report[objectName] = { used, aliases };
        const missing = used.filter((member) => !(member in object));
        assert.deepEqual(missing, [], objectName + ' lacks members the editor uses (aliases: ' + aliases.join(', ') + ')');
    }
    // The scan really sees the uses (it is not vacuously green):
    assert.ok(report.CalendarAnnotationDrafts.used.includes('park'), JSON.stringify(report.CalendarAnnotationDrafts));
    assert.ok(report.CalendarAnnotationDrafts.used.includes('onOtherTab'));
    assert.ok(report.CalendarAnnotationDrafts.aliases.includes('store'));
    for (const member of ['readCell', 'clearFailure', 'setHooks', 'isSaving', 'normalizeText', 'anchorOf']) {
        assert.ok(report.CalendarAnnotations.used.includes(member), member);
    }
    for (const member of ['register', 'unregister', 'saveAll', 'navigate']) assert.ok(report.CalendarEditGuard.used.includes(member), member);
    assert.ok(report.CalendarModes.used.includes('routeFor'));
    assert.ok(report.CalendarAnnotationExpand.used.includes('nameControl'));
    assert.ok(report.CalendarCellNotes.used.includes('addNote'));
});

test('the drafts object of a page has every member of the DOM-free store the editor tests run on', () => {
    const win = page();
    const core = require(require('./helpers').jsPath('calendar-annotation-drafts.js'));
    const store = core.createDraftStore({ storage: { length: 0, key: () => null, getItem: () => null, setItem() {}, removeItem() {} }, userId: 51, tabId: 'A' });
    const missing = Object.keys(store).filter((member) => member !== 'purge' && !(member in win.CalendarAnnotationDrafts));
    assert.deepEqual(missing, [], 'purge runs at load and is not published; everything else the core offers, the page offers');
});
