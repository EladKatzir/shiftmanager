'use strict';
// TM-01: the Cell Notes panel opened from a TEAM grid is read-only. The Team grid projects the Overview annotations of the viewed
// desk; on the viewer's OWN desk that scope is writable for them (it is their Overview), so the server flags alone would offer an
// Add note box and edit / delete buttons on a page that has no write surface. The panel therefore asks GET Cell with
// `surface=team` - which can only NARROW the answer (every write flag false, the Overview link unchanged) - when it was opened from a
// grid that says data-calendar-surface="team", and the narrow-screen Notes page is opened with the same parameter. The controller is
// the unit under test (a fake server, as in cell-notes-controller.test.js); the DOM-bound lookup is pinned by source.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const core = require(path.join(JS_DIR, 'calendar-cell-notes.js'));

const ANCHOR = { scope: 'overview:1', kind: 'person', date: '2026-01-05', target: 20 };
const OTHER = { scope: 'overview:1', kind: 'person', date: '2026-01-06', target: 20 };
const settle = async (n) => { for (let i = 0; i < (n || 6); i++) await new Promise((r) => setImmediate(r)); };

function makeController() {
    const requests = [];
    const guard = { register(i) { return i; }, unregister() {} };
    const deps = {
        fetchJson: async (method, url) => {
            requests.push({ method, url });
            if (url.indexOf('/CellLabels?') >= 0) return { status: 200, body: { calendar: 'Overview', level: 'Whole calendar', date: 'Monday', row: 'Alice' } };
            return { status: 200, body: { anchor: {}, level: 'calendar', freeText: null, notes: [], inherited: [], permissions: { canAddNote: false, canOpenSource: true } } };
        },
        confirm: async () => true, guard, toast() {}, render() {}, onOpened() {}, onClosed() {}, onBlocked() {}
    };
    return { controller: core.createController(deps), requests };
}

const cellRequests = (requests) => requests.filter((r) => /\/Cell\?/.test(r.url));

test('open from a Team grid: GET Cell carries surface=team', async () => {
    const { controller, requests } = makeController();
    await controller.open(ANCHOR, { surface: 'team' });
    const [cell] = cellRequests(requests);
    assert.match(cell.url, /\/Api\/Calendar\/Annotations\/Cell\?scope=overview%3A1&kind=person&date=2026-01-05&target=20&surface=team$/);
});

test('open from any other grid: GET Cell is exactly what it was (no surface parameter)', async () => {
    const { controller, requests } = makeController();
    await controller.open(ANCHOR);
    await controller.open(OTHER, { surface: null });
    await controller.open(ANCHOR, { surface: 'overview' });
    for (const r of cellRequests(requests)) assert.ok(!/surface/.test(r.url), r.url);
});

test('a refresh of the open cell keeps the surface (a peer change or a re-render must not widen the panel)', async () => {
    const { controller, requests } = makeController();
    await controller.open(ANCHOR, { surface: 'team' });
    await controller.refresh();
    const cells = cellRequests(requests);
    assert.equal(cells.length, 2);
    assert.match(cells[1].url, /&surface=team$/);
});

test('reopening the same cell keeps its surface; opening another cell takes the surface of THAT open', async () => {
    const { controller, requests } = makeController();
    await controller.open(ANCHOR, { surface: 'team' });
    await controller.open(ANCHOR, { surface: 'team' });
    await controller.open(OTHER);
    const cells = cellRequests(requests);
    assert.match(cells[0].url, /surface=team/);
    assert.match(cells[1].url, /surface=team/);
    assert.ok(!/surface/.test(cells[2].url), 'the next cell was opened from a grid that is not Team');
});

test('normalizeSurface: only the exact value "team" is a surface; nothing else is ever sent', () => {
    assert.equal(core.normalizeSurface('team'), 'team');
    for (const bad of ['Team', 'TEAM', ' team', 'team ', 'overview', '', null, undefined, 1, {}, 'team&x=1'])
        assert.equal(core.normalizeSurface(bad), null, String(bad));
});

test('the Notes page link of a Team cell carries the surface, after the anchor and next to add', () => {
    assert.equal(core.notesPageUrl(ANCHOR, { surface: 'team' }),
        '/Calendar/Notes?scope=overview%3A1&kind=person&date=2026-01-05&target=20&surface=team');
    assert.equal(core.notesPageUrl(ANCHOR, { add: true, surface: 'team' }),
        '/Calendar/Notes?scope=overview%3A1&kind=person&date=2026-01-05&target=20&add=1&surface=team');
    assert.equal(core.notesPageUrl(ANCHOR, { add: true }), '/Calendar/Notes?scope=overview%3A1&kind=person&date=2026-01-05&target=20&add=1');
    assert.equal(core.notesPageUrl(ANCHOR, { surface: 'overview' }), '/Calendar/Notes?scope=overview%3A1&kind=person&date=2026-01-05&target=20');
    assert.equal(core.notesPageUrl(ANCHOR), '/Calendar/Notes?scope=overview%3A1&kind=person&date=2026-01-05&target=20');
});

test('source: the panel reads the surface from the grid root (data-calendar-surface) and the Notes page from its own root (data-surface)', () => {
    const source = fs.readFileSync(path.join(JS_DIR, 'calendar-cell-notes.js'), 'utf8');
    assert.ok(/data-calendar-surface/.test(source), 'openPanel asks the grid of the anchor\'s scope');
    assert.ok(/data-surface/.test(source), 'initPage reads the page root');
});
