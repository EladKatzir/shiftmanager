'use strict';
/**
 * FX-FINAL (client I-1): the calendar modes guide (the "?" dialog while the annotation switch is on) is read from the resx files.
 *
 * Before, calendar-quick-entry.js carried the whole guide twice, as hardcoded English and hardcoded Hebrew HTML, behind EN / Hebrew tabs:
 * it ignored the localization bridge, so a wording change in the resx files never reached it. Now every sentence is a `ModesGuide_*`
 * key (read through getLocalizedLabel, so the allowlist test sees it) and ONE panel is built, in the interface language, from nodes.
 *
 *   - every key the script names exists in BOTH resx files, and every ModesGuide_* key of the resx files is used;
 *   - the English panel and the Hebrew panel are built from their own resx values (pieces {0} / {1} are keycap / code nodes,
 *     LTR inside the Hebrew panel); there are no tabs and exactly one panel;
 *   - the English fallbacks in the script's table equal the resx values (a drift between the two would show only when a key is missing);
 *   - a value that looks like markup is shown as text, never parsed;
 *   - the dialog of the Quick Entry guide shown while the switch is OFF is byte-identical to what it was (SHA-256 of the markup of its
 *     header, tab list and both panels, computed from the script at ca00336, the base of this fix wave).
 *
 * The REAL calendar-quick-entry.js runs in the fake page (tests/js/helpers/page_dom.js).
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const { createPage, loadScripts, domContentLoaded, JS_DIR } = require('./helpers/page_dom.js');
const { FakeText } = require('./helpers/fake_dom.js');

const RESOURCES = path.join(__dirname, '..', '..', 'Resources');
const SOURCE = fs.readFileSync(path.join(JS_DIR, 'calendar-quick-entry.js'), 'utf8');

function readGuideResx(file) {
    const xml = fs.readFileSync(path.join(RESOURCES, file), 'utf8');
    const map = {};
    const re = /<data name="(ModesGuide_[^"]+)"[^>]*>\s*<value>([\s\S]*?)<\/value>/g;
    let m;
    while ((m = re.exec(xml))) {
        map[m[1]] = m[2].replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&amp;/g, '&');
    }
    return map;
}
const EN = readGuideResx('SharedResources.resx');
const HE = readGuideResx('SharedResources.he-IL.resx');

/** The keys the script reads: the labelKey / nameKey literals of the table, plus the title read by a literal. */
function keysOfScript() {
    const keys = new Set();
    for (const m of SOURCE.matchAll(/(?:labelKey|nameKey):\s*'(ModesGuide_\w+)'/g)) keys.add(m[1]);
    for (const m of SOURCE.matchAll(/guideText\('(ModesGuide_\w+)'/g)) keys.add(m[1]);
    return keys;
}

/** Opens the guide on a page: `modesOn` = the annotation switch, `lang` = the interface language, `localizer` = window.AppLocalizer. */
function openHelp(options) {
    const o = Object.assign({ modesOn: true, lang: 'en-US', localizer: {} }, options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/Shifts', localizer: o.localizer });
    const { doc, win } = page;
    doc.createTextNode = (value) => new FakeText(value);
    doc.documentElement.lang = o.lang;
    if (o.modesOn) doc.documentElement.setAttribute('data-calendar-modes', 'on');
    win.MutationObserver = function MutationObserver() { this.observe = () => { }; this.disconnect = () => { }; };
    win.localStorage = { getItem: () => null, setItem() { } };
    loadScripts(page, ['calendar-quick-entry.js']);
    domContentLoaded(page);
    win.CalendarQuickEntry.showHelp();
    const modal = doc.querySelector('.quick-entry-help-modal');
    assert.ok(modal, 'the help dialog is in the page');
    return { page, doc, win, modal };
}

const sha = (text) => crypto.createHash('sha256').update(String(text), 'utf8').digest('hex');
const segmentsOf = (value) => value.split(/\{\d+\}/).filter(Boolean);
const all = (root, selector) => root.querySelectorAll(selector);

describe('the keys of the modes guide', () => {
    it('every key the script names is in both resx files, and every ModesGuide_ key of the resx files is used', () => {
        const used = keysOfScript();
        assert.ok(used.size >= 30, 'the script names the guide keys (found ' + used.size + ')');
        for (const key of used) {
            assert.ok(EN[key] !== undefined && EN[key] !== '', key + ' is in SharedResources.resx');
            assert.ok(HE[key] !== undefined && HE[key] !== '', key + ' is in SharedResources.he-IL.resx');
        }
        assert.deepEqual(Object.keys(EN).sort(), [...used].sort(), 'no ModesGuide_ key of SharedResources.resx is unused');
        assert.deepEqual(Object.keys(HE).sort(), [...used].sort(), 'no ModesGuide_ key of SharedResources.he-IL.resx is unused');
    });

    it('the Hebrew texts keep the same placeholders as the English ones', () => {
        for (const key of Object.keys(EN)) {
            const pieces = (v) => (v.match(/\{\d+\}/g) || []).sort().join(',');
            assert.equal(pieces(HE[key]), pieces(EN[key]), key + ': the same {n} pieces in both languages');
        }
    });
});

describe('the English guide', () => {
    const { modal } = openHelp({ localizer: EN });

    it('is one panel in the interface language: no tab list, no tabs', () => {
        assert.equal(all(modal, '[role="tablist"]').length, 0);
        assert.equal(all(modal, '[role="tab"]').length, 0);
        const panels = all(modal, '.quick-entry-help-panel');
        assert.equal(panels.length, 1);
        assert.equal(panels[0].getAttribute('data-lang'), 'en');
        assert.equal(panels[0].getAttribute('dir'), null);
    });

    it('is a labelled dialog whose title and close button come from the localizer', () => {
        assert.equal(modal.getAttribute('role'), 'dialog');
        assert.equal(modal.getAttribute('aria-modal'), 'true');
        assert.equal(modal.getAttribute('aria-labelledby'), 'quickEntryHelpTitle');
        const title = all(modal, 'h3')[0];
        assert.equal(title.getAttribute('id'), 'quickEntryHelpTitle');
        assert.equal(title.textContent, EN.ModesGuide_Title);
        const close = all(modal, '.quick-entry-help-close')[0];
        assert.equal(close.getAttribute('type'), 'button');
        assert.equal(close.getAttribute('onclick'), 'window.CalendarQuickEntry.closeHelp()');
        assert.ok(close.getAttribute('aria-label'), 'the close button is named');
    });

    it('shows every resx text, the keycaps and the command codes', () => {
        const text = all(modal, '.quick-entry-help-panel')[0].textContent;
        for (const key of Object.keys(EN)) {
            if (key === 'ModesGuide_Title') continue;
            for (const part of segmentsOf(EN[key])) assert.ok(text.includes(part), key + ' is shown: ' + part);
        }
        assert.equal(all(modal, '.quick-entry-help-section-title').length, 4);
        assert.equal(all(modal, '.quick-entry-help-avail-row').length, 8);
        assert.equal(all(modal, '.quick-entry-help-avail-check').length, 5);
        assert.equal(all(modal, '.quick-entry-help-cmd-row').length, 4);
        assert.deepEqual(all(modal, '.quick-entry-help-cmd-row code').map((c) => c.textContent), ['/shift', '/chore', '/duty', '/home']);
        assert.deepEqual(all(modal, '.quick-entry-help-kbd-grid kbd').map((k) => k.textContent),
            ['F2', 'Shift+F2', 'Enter', 'Tab', 'Shift+Tab', 'Alt+Enter', 'Esc', '/']);
        const pieces = all(modal, '.quick-entry-help-avail-row span kbd, .quick-entry-help-avail-row span code');
        assert.deepEqual(pieces.map((p) => p.tagName + ':' + p.textContent), ['KBD:Enter', 'CODE:+', 'CODE:/', 'CODE:/chore']);
        assert.ok(pieces.every((p) => p.getAttribute('dir') === null), 'no direction override in the LTR panel');
    });
});

describe('the Hebrew guide', () => {
    const { modal } = openHelp({ lang: 'he-IL', localizer: HE });

    it('is one RTL panel with the Hebrew resx texts and the same pieces, LTR', () => {
        assert.equal(all(modal, '[role="tab"]').length, 0);
        const panel = all(modal, '.quick-entry-help-panel')[0];
        assert.equal(all(modal, '.quick-entry-help-panel').length, 1);
        assert.equal(panel.getAttribute('data-lang'), 'he');
        assert.equal(panel.getAttribute('dir'), 'rtl');
        assert.equal(all(modal, 'h3')[0].textContent, HE.ModesGuide_Title);
        const text = panel.textContent;
        for (const key of Object.keys(HE)) {
            if (key === 'ModesGuide_Title') continue;
            for (const part of segmentsOf(HE[key])) assert.ok(text.includes(part), key + ' is shown: ' + part);
        }
        assert.ok(!text.includes('Three modes') && !text.includes('Availability by Page'), 'no English guide text in the Hebrew panel');
        const pieces = all(modal, '.quick-entry-help-avail-row span kbd, .quick-entry-help-avail-row span code, .quick-entry-help-cmd-row code, .quick-entry-help-kbd-grid kbd');
        assert.equal(pieces.length, 4 + 4 + 8);
        assert.ok(pieces.every((p) => p.getAttribute('dir') === 'ltr'), 'keycaps and codes stay LTR in the RTL panel');
    });
});

describe('the English fallbacks of the table', () => {
    it('equal the resx values: a page without the keys shows the same guide as one with them', () => {
        const text = (localizer) => all(openHelp({ localizer }).modal, '.quick-entry-help-panel')[0].textContent;
        assert.equal(text({}), text(EN));
        const title = (localizer) => all(openHelp({ localizer }).modal, 'h3')[0].textContent;
        assert.equal(title({}), title(EN));
    });
});

describe('a text is never parsed as markup', () => {
    it('a value with tags is shown as text: no element is created from it', () => {
        const hostile = Object.assign({}, EN, {
            ModesGuide_Intro: '<img src=x onerror=alert(1)> intro',
            ModesGuide_Mode_Regular_Text: '<b>bold</b> {0} <script>x()</script>',
            ModesGuide_Title: '<i>title</i>'
        });
        const { modal } = openHelp({ localizer: hostile });
        assert.equal(all(modal, 'img').length + all(modal, 'script').length + all(modal, 'b').length + all(modal, 'i').length, 0);
        assert.ok(all(modal, '.quick-entry-help-panel')[0].textContent.includes('<img src=x onerror=alert(1)> intro'));
        assert.equal(all(modal, 'h3')[0].textContent, '<i>title</i>');
    });
});

describe('the Quick Entry guide shown while the switch is off', () => {
    // SHA-256 of the markup the script at ca00336 produced (computed by running that script in this same fake page).
    const BASE = {
        'en-US': {
            header: '535703676dfd4ae575a30949d9f029a29fcdfd94c2577448b8d9682ae7e3fa09',
            tabs: 'e343bf57f23ef0bccb5a566a2f0d4d7f246cc3367761c0e08375b41a70fa87f0',
            en: '0d50dc3886a5aee9c91d979cce9b5954a8be636a3c59ff12f3e140321f10d96d',
            he: 'ec00e2e17f9215e972f442b1046f7ead467a95020fd616e41049e9ce38339412',
            enDisplay: '', heDisplay: 'none'
        },
        'he-IL': {
            header: '1ef0dd835183201366fd292567bb344d819aaa2f8c1c613ee9826dc7365452fa',
            tabs: 'bf06cadcdb3d3bd5cabdd85a36c678f617cf965956b4e634fef085016b54c943',
            en: '0d50dc3886a5aee9c91d979cce9b5954a8be636a3c59ff12f3e140321f10d96d',
            he: 'ec00e2e17f9215e972f442b1046f7ead467a95020fd616e41049e9ce38339412',
            enDisplay: 'none', heDisplay: ''
        }
    };

    for (const lang of ['en-US', 'he-IL']) {
        it('is byte-identical to the base for ' + lang + ' (tabs, header, both panels), whatever the localizer holds', () => {
            const { modal } = openHelp({ modesOn: false, lang, localizer: Object.assign({}, EN) });
            const enPanel = all(modal, '[role="tabpanel"]').find((p) => p.getAttribute('data-lang') === 'en');
            const hePanel = all(modal, '[role="tabpanel"]').find((p) => p.getAttribute('data-lang') === 'he');
            const base = BASE[lang];
            assert.equal(sha(all(modal, '.quick-entry-help-header')[0].innerHTML), base.header);
            assert.equal(sha(all(modal, '.quick-entry-help-tabs')[0].innerHTML), base.tabs);
            assert.equal(sha(enPanel.innerHTML), base.en);
            assert.equal(sha(hePanel.innerHTML), base.he);
            assert.equal(enPanel.style.display, base.enDisplay);
            assert.equal(hePanel.style.display, base.heDisplay);
            assert.equal(all(modal, '[role="tab"]').length, 0, 'the fake page does not parse the tab markup: the tab buttons exist only as that markup');
        });
    }

    it('does not read a ModesGuide_ key', () => {
        const { modal } = openHelp({ modesOn: false, localizer: Object.assign({}, EN, { ModesGuide_Title: 'SHOULD-NOT-APPEAR' }) });
        assert.ok(!all(modal, '.quick-entry-help-header')[0].innerHTML.includes('SHOULD-NOT-APPEAR'));
    });
});
