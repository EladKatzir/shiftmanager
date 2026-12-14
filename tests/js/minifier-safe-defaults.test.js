'use strict';
/**
 * FX-FINAL (final client review, "minified error-states.js: CONFIG is not defined"): the scripts run for real - error-states.js
 * showToast, partial-data.js createSectionError, error-boundary.js wrapElement - called the way their callers call them, without
 * the optional values. The served scripts are minified by NUglify, which renames a local name but leaves a name inside a
 * destructuring default alone, so these three threw "<name> is not defined" in the browser while the source ran fine.
 *
 * With SM_TEST_JS_DIR pointing at the minified output (see helpers.js) the same tests run against what the browser runs; the
 * C# rule MinifierSafeDestructuringTests and the served check ServedMinifiedDefaultsTests pin it on every `dotnet test`.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { test } = require('node:test');
const assert = require('node:assert/strict');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');

/** A permissive stand-in for a DOM node: every property is another stand-in, every call returns one, lists are empty. */
function stub(seed) {
    const store = Object.assign(Object.create(null), seed || {});
    return new Proxy(function () {}, {
        get(_, key) {
            if (key === Symbol.toPrimitive) return () => '';
            if (key === 'then') return undefined;
            if (key === 'length') return 0;
            if (key in store) return store[key];
            return stub();
        },
        set(_, key, value) { store[key] = value; return true; },
        has() { return true; },
        apply() { return stub(); }
    });
}

function load(file) {
    const context = {
        console: { log() {}, warn() {}, error() {}, info() {}, debug() {} },
        setTimeout() { return 1; }, clearTimeout() {}, setInterval() { return 1; }, clearInterval() {},
        requestAnimationFrame() { return 1; },
        navigator: { onLine: true, language: 'en-US', userAgent: 'node' },
        localStorage: { getItem() { return null; }, setItem() {}, removeItem() {} },
        sessionStorage: { getItem() { return null; }, setItem() {}, removeItem() {} },
        fetch() { return Promise.resolve({ ok: true, status: 200 }); },
        addEventListener() {}, removeEventListener() {}, dispatchEvent() { return true; },
        Date, Math, JSON, Promise, Error
    };
    context.document = stub({ readyState: 'complete', documentElement: stub({ lang: 'en-US', dir: 'ltr' }), body: stub() });
    context.window = context;
    context.AppLocalizer = {};
    vm.createContext(context);
    vm.runInContext(fs.readFileSync(path.join(JS_DIR, file), 'utf8'), context, { filename: file });
    return context;
}

test('FX-FINAL: showToast without a duration uses the default duration (error-states.js)', () => {
    const { ErrorStates } = load('error-states.js');
    assert.equal(typeof ErrorStates.showToast, 'function');
    assert.doesNotThrow(() => ErrorStates.showToast({ level: 'error', message: 'Something failed' }));
    assert.doesNotThrow(() => ErrorStates.showToast({ message: 'info with an explicit duration', duration: 1234 }));
    assert.equal(ErrorStates.config.toastDuration, 5000);
});

test('FX-FINAL: a section error without a title and message uses the localized defaults (partial-data.js)', () => {
    const { PartialData } = load('partial-data.js');
    assert.equal(typeof PartialData.createSectionError, 'function');
    assert.doesNotThrow(() => PartialData.createSectionError({ onRetry() {} }));
    assert.doesNotThrow(() => PartialData.createSectionError({ title: 'T', message: 'M' }));
});

test('FX-FINAL: wrapElement without a componentName names the component after the element (error-boundary.js)', () => {
    const { ErrorBoundary } = load('error-boundary.js');
    assert.equal(typeof ErrorBoundary.wrapElement, 'function');
    const el = stub({ id: 'widget-7' });
    assert.doesNotThrow(() => ErrorBoundary.wrapElement(el, {}));
    assert.equal(el._errorBoundaryOptions.componentName, 'widget-7');
    const anonymous = stub({ id: '' });
    ErrorBoundary.wrapElement(anonymous);
    assert.equal(anonymous._errorBoundaryOptions.componentName, 'WrappedElement');
    const named = stub({ id: 'x' });
    ErrorBoundary.wrapElement(named, { componentName: 'Mine' });
    assert.equal(named._errorBoundaryOptions.componentName, 'Mine');
});
