'use strict';
/**
 * PT-20: the DOM-free decisions of the sidebar-rules editor script (wwwroot/js/sidebar-rules.js, R119): the request addresses it
 * builds, the "covers N people" wording, the flattening of the preview tree and which tree rows a checked hub covers. The
 * DOM glue around them (typeahead, fetch, rendering) is browser-proved in phase B; here it is pinned that the script writes user
 * text only with textContent (a person's name, a rule name or a key must never be parsed as HTML).
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const SCRIPT = path.join(process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js'), 'sidebar-rules.js');
const core = require(SCRIPT);

describe('PT-20 sidebar-rules.js: request addresses', () => {
    it('coverageUrl sends only the filters that are set (a missing filter means "all")', () => {
        assert.equal(core.coverageUrl({ roleTemplateId: '5', jobTypeId: '7', moleculeId: '10', deskCompanyId: '2' }),
            '?handler=Coverage&roleTemplateId=5&jobTypeId=7&moleculeId=10&deskCompanyId=2');
        assert.equal(core.coverageUrl({ roleTemplateId: '', jobTypeId: null, moleculeId: undefined, deskCompanyId: '3' }),
            '?handler=Coverage&deskCompanyId=3');
        assert.equal(core.coverageUrl({}), '?handler=Coverage');
    });

    it('coverageUrl drops a value that is not a positive whole number', () => {
        assert.equal(core.coverageUrl({ roleTemplateId: 'abc', jobTypeId: '-4', moleculeId: '0', deskCompanyId: '2.5' }), '?handler=Coverage');
        assert.equal(core.coverageUrl({ roleTemplateId: 7 }), '?handler=Coverage&roleTemplateId=7', 'a number works as well as a string');
    });

    it('searchUrl needs two characters after trimming, and encodes the text', () => {
        assert.equal(core.searchUrl('a'), null);
        assert.equal(core.searchUrl('   '), null);
        assert.equal(core.searchUrl(null), null);
        assert.equal(core.searchUrl('  ab '), '?handler=SearchUsers&query=ab');
        assert.equal(core.searchUrl('a&b c'), '?handler=SearchUsers&query=a%26b%20c');
        assert.equal(core.searchUrl('אלחוט'), '?handler=SearchUsers&query=' + encodeURIComponent('אלחוט'));
    });

    it('previewUrl accepts only a positive whole user id', () => {
        assert.equal(core.previewUrl(142), '?handler=Preview&userId=142');
        assert.equal(core.previewUrl('142'), '?handler=Preview&userId=142');
        for (const bad of [0, -1, 'x', '', null, undefined, 1.5, NaN]) assert.equal(core.previewUrl(bad), null, String(bad));
    });
});

describe('PT-20 sidebar-rules.js: wording', () => {
    it('coversText picks the singular template for exactly one person', () => {
        assert.equal(core.coversText('Covers 1 person', 'Covers {0} people', 1), 'Covers 1 person');
        assert.equal(core.coversText('Covers 1 person', 'Covers {0} people', 0), 'Covers 0 people');
        assert.equal(core.coversText('Covers 1 person', 'Covers {0} people', 12), 'Covers 12 people');
    });

    it('coversText fills only the number, whatever else the template holds', () => {
        assert.equal(core.coversText('one', 'חל על {0} אנשים ($&)', 4), 'חל על 4 אנשים ($&)');
        assert.equal(core.coversText('one', 'no placeholder', 4), 'no placeholder');
    });
});

describe('PT-20 sidebar-rules.js: preview tree', () => {
    const tree = [
        { key: 'Nav2_Home', label: 'Home', route: '/Home/Index', children: [] },
        {
            key: 'Nav2_Scheduling', label: 'My Schedule', route: null, children: [
                { key: 'Nav2_Sched_Calendars', label: 'Calendars', route: null, children: [{ key: 'Schedule', label: 'Schedule', route: '/Calendar/Shifts', children: [] }] }
            ]
        },
        { key: 'Requests', route: '/My/Requests' }
    ];

    it('previewLines flattens depth-first with the depth of each node', () => {
        const lines = core.previewLines(tree);
        assert.deepEqual(lines.map((l) => [l.depth, l.key]), [[0, 'Nav2_Home'], [0, 'Nav2_Scheduling'], [1, 'Nav2_Sched_Calendars'], [2, 'Schedule'], [0, 'Requests']]);
        assert.deepEqual(lines.map((l) => l.isGroup), [false, true, true, false, false]);
        assert.equal(lines[3].route, '/Calendar/Shifts');
    });

    it('a node with no label shows its key; labels are data, never markup', () => {
        const lines = core.previewLines([{ key: 'K1' }, { key: 'K2', label: '<img src=x onerror=alert(1)>' }]);
        assert.equal(lines[0].label, 'K1');
        assert.equal(lines[1].label, '<img src=x onerror=alert(1)>', 'returned as plain text for textContent');
    });

    it('previewLines survives nothing at all', () => {
        assert.deepEqual(core.previewLines(null), []);
        assert.deepEqual(core.previewLines(undefined), []);
        assert.deepEqual(core.previewLines([]), []);
    });
});

describe('PT-20 sidebar-rules.js: rows covered by a ticked hub', () => {
    const entries = [
        { key: 'Home', parent: '' },
        { key: 'Hub', parent: '' },
        { key: 'Hub_Sub', parent: 'Hub' },
        { key: 'Hub_Sub_Leaf', parent: 'Hub_Sub' },
        { key: 'Hub_Leaf', parent: 'Hub' },
        { key: 'Other', parent: '' },
    ];

    it('everything below a ticked hub is covered, the hub itself is not', () => {
        const covered = core.coveredKeys(entries, ['Hub']);
        assert.deepEqual([...covered].sort(), ['Hub_Leaf', 'Hub_Sub', 'Hub_Sub_Leaf']);
    });

    it('a ticked subgroup covers only its own rows', () => {
        assert.deepEqual([...core.coveredKeys(entries, ['Hub_Sub'])].sort(), ['Hub_Sub_Leaf']);
    });

    it('nothing ticked, or only leaves ticked, covers nothing', () => {
        assert.equal(core.coveredKeys(entries, []).size, 0);
        assert.equal(core.coveredKeys(entries, ['Hub_Leaf', 'Other']).size, 0);
    });

    it('a broken parent chain or a cycle cannot hang the editor', () => {
        const odd = [{ key: 'A', parent: 'B' }, { key: 'B', parent: 'A' }, { key: 'C', parent: 'Missing' }];
        assert.deepEqual([...core.coveredKeys(odd, ['A'])].sort(), ['B'], 'B sits under the ticked A; A is not under itself');
        assert.equal(core.coveredKeys(odd, ['Missing']).size, 1, 'C sits under the (unlisted) ticked key');
    });
});

describe('PT-20 sidebar-rules.js: user text is only ever written as text', () => {
    const source = fs.readFileSync(SCRIPT, 'utf8');

    it('uses textContent and none of the HTML-parsing writers', () => {
        assert.match(source, /textContent/);
        for (const banned of ['innerHTML', 'outerHTML', 'insertAdjacentHTML', 'document.write', 'eval(', 'new Function', 'setAttribute(\'on', 'setAttribute("on']) {
            assert.equal(source.includes(banned), false, `sidebar-rules.js must not use ${banned}`);
        }
    });

    it('does not use the native dialogs (FeedbackModal and Toast are the app\'s surfaces)', () => {
        assert.doesNotMatch(source, /(^|[^.\w])(alert|confirm|prompt)\s*\(/m);
    });
});
