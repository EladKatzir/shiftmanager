/**
 * Calendar annotations — protocol core (FND-05 event receiver; UI-03a: edit guard, save queue, live patcher).
 * Loaded only while FF_CALENDAR_ANNOTATIONS is on (Pages/Shared/_CalendarModeAssets.cshtml), before calendar-modes.js.
 *
 * Two layers in one file:
 *   1. A DOM-free core (createEditGuard, createSaveQueue, createPatcher, createRuntime and the pure rules). It takes every
 *      dependency (transport, timers, DOM adapter) as an argument, is exported for Node through the guard at the end
 *      (`node --test tests/js/`), and is what the unit tests exercise.
 *   2. The browser wiring (bottom): real fetch / DOM adapters, and the globals
 *        window.CalendarEditGuard  = { register, unregister, shouldDeferRefresh, flushDeferred, saveAll, navigate, ... }
 *        window.CalendarAnnotations = { onAnnotationChanged, onBulkChanged, enqueueSave, setHooks, anchorKey, ... }
 *
 * Contract for the editor (UI-03b) and the notes panel (UI-04) — see task-UI-03a-report.md "Contract for UI-03b":
 *   CalendarEditGuard.register(input) with
 *     input = { isDirty(): boolean, isComposing?(): boolean, saveIfDirty?(): Promise<boolean>,
 *               anchor?: Anchor | (() => Anchor | null), onRemoteChange?(anchor, state) }
 *   CalendarAnnotations.enqueueSave(anchor, text, { baseVersion }) -> Promise<SaveResult>   (never rejects)
 *   CalendarAnnotations.setHooks({ onSaveFailed(anchor, failure), onSaved(anchor, result) })
 *   Anchor = { scope, kind: 'header'|'person'|'slot'|'duty', date: 'yyyy-MM-dd', target }
 *
 * JS never builds annotation markup: the patcher only swaps the server-rendered fragment of GET CellFragment.
 */
(function () {
    'use strict';

    // =================================================================================================================
    // 1. DOM-free core
    // =================================================================================================================

    function noop() { }

    function safeCall(fn, args, log) {
        if (typeof fn !== 'function') return undefined;
        try {
            return fn.apply(null, args || []);
        } catch (e) {
            if (typeof log === 'function') log('callback failed', e);
            return undefined;
        }
    }

    /** The identity of an anchor inside this tab: scope + kind + date + target. */
    function anchorKey(anchor) {
        if (!anchor) return '';
        return String(anchor.scope) + '|' + String(anchor.kind) + '|' + String(anchor.date) + '|' + String(anchor.target);
    }

    function resolveAnchor(input) {
        if (!input) return null;
        var anchor = input.anchor;
        if (typeof anchor === 'function') {
            try { anchor = anchor.call(input); } catch (e) { anchor = null; }
        }
        return anchor || null;
    }

    // ---- CalendarEditGuard ------------------------------------------------------------------------------------------

    /**
     * Registry of open inputs (Free Text editor, note editor, Quick Entry input) and the deferral state machine.
     *   deps.refresh()        the default in-place refresh to replay (triggerCalendarRefresh)
     *   deps.reload()         a full page reload
     *   deps.navigateTo(url)  location.assign
     *   deps.queue            the save queue ({ whenIdle, isBusy, failures }) — optional, settable with setQueue
     *   deps.setTimeout / clearTimeout / pollMs   the watch that replays a deferred refresh when an input turns clean
     *                                             without closing (so deferral can never starve a refresh)
     */
    function createEditGuard(deps) {
        deps = deps || {};
        var log = typeof deps.log === 'function' ? deps.log : noop;
        var setTimer = deps.setTimeout || (typeof setTimeout === 'function' ? setTimeout : null);
        var clearTimer = deps.clearTimeout || (typeof clearTimeout === 'function' ? clearTimeout : null);
        var pollMs = deps.pollMs > 0 ? deps.pollMs : 500;
        var queue = deps.queue || null;

        var inputs = [];
        var listeners = [];
        var deferredRunners = [];      // each replayed once
        var deferredReload = false;
        var watch = null;

        function truthy(input, method) {
            if (!input || typeof input[method] !== 'function') return false;
            try {
                return !!input[method]();
            } catch (e) {
                // A broken registrant must not freeze the calendar: it counts as clean.
                log(method + ' threw; the input is treated as clean', e);
                return false;
            }
        }

        function blocks(input) {
            return truthy(input, 'isDirty') || truthy(input, 'isComposing');
        }

        function shouldDeferRefresh() {
            for (var i = 0; i < inputs.length; i++) {
                if (blocks(inputs[i])) return true;
            }
            return false;
        }

        function hasDeferred() {
            return deferredReload || deferredRunners.length > 0;
        }

        function stopWatch() {
            if (watch !== null && clearTimer) clearTimer(watch);
            watch = null;
        }

        function startWatch() {
            if (watch !== null || !setTimer) return;
            watch = setTimer(function () {
                watch = null;
                flushDeferred();
            }, pollMs);
        }

        function notifyChange() {
            for (var i = 0; i < listeners.length; i++) safeCall(listeners[i], [api], log);
        }

        function register(input) {
            if (!input) return input;
            if (inputs.indexOf(input) === -1) {
                inputs.push(input);
                notifyChange();
            }
            return input;
        }

        function unregister(input) {
            var index = inputs.indexOf(input);
            if (index === -1) return;
            inputs.splice(index, 1);
            notifyChange();
            flushDeferred();
        }

        /** Replays what was deferred — once — unless an input is still dirty or composing. Returns true if it replayed. */
        function flushDeferred() {
            if (!hasDeferred()) { stopWatch(); return false; }
            if (shouldDeferRefresh()) { startWatch(); return false; }
            stopWatch();
            var reload = deferredReload;
            var runners = deferredRunners;
            deferredReload = false;
            deferredRunners = [];
            if (reload) {
                // A reload makes every pending in-place refresh moot.
                safeCall(deps.reload, [], log);
                return true;
            }
            for (var i = 0; i < runners.length; i++) safeCall(runners[i], [], log);
            return true;
        }

        function defaultRefresh() {
            safeCall(deps.refresh, [], log);
        }

        /**
         * Ask for a refresh that must not run while the user is typing. Runs it now when nothing blocks (returns false);
         * otherwise remembers it — once per runner — and returns true.
         */
        function deferRefresh(runner) {
            var run = typeof runner === 'function' ? runner : defaultRefresh;
            if (!shouldDeferRefresh()) {
                safeCall(run, [], log);
                return false;
            }
            if (deferredRunners.indexOf(run) === -1) deferredRunners.push(run);
            startWatch();
            return true;
        }

        /** A full page reload that waits for the user to finish typing. Returns true when it reloaded now. */
        function reload() {
            if (!shouldDeferRefresh()) {
                safeCall(deps.reload, [], log);
                return true;
            }
            deferredReload = true;
            startWatch();
            return false;
        }

        /** Saves every dirty registered input and waits for the whole save queue. Resolves false if anything failed. */
        function saveAll() {
            var snapshot = inputs.slice();
            var saves = [];
            for (var i = 0; i < snapshot.length; i++) {
                if (typeof snapshot[i].saveIfDirty !== 'function') continue;
                saves.push(saveOne(snapshot[i]));
            }
            return Promise.all(saves).then(function (results) {
                var ok = results.every(function (r) { return r; });
                if (!queue || typeof queue.whenIdle !== 'function') return ok;
                return Promise.resolve(queue.whenIdle()).then(
                    function (idle) { return ok && idle !== false; },
                    function () { return false; });
            });
        }

        function saveOne(input) {
            try {
                return Promise.resolve(input.saveIfDirty()).then(
                    function (r) { return r !== false; },
                    function (e) { log('saveIfDirty rejected', e); return false; });
            } catch (e) {
                log('saveIfDirty threw', e);
                return Promise.resolve(false);
            }
        }

        /** Every navigation goes through here: save first; navigate only when everything saved. */
        function navigate(target) {
            return saveAll().then(function (ok) {
                if (!ok) return false;
                if (typeof target === 'function') {
                    target();
                } else if (target !== null && target !== undefined && typeof deps.navigateTo === 'function') {
                    deps.navigateTo(String(target));
                }
                return true;
            });
        }

        /** True while leaving the page would lose something this guard could have saved (the unload warning). */
        function hasUnsavedWork() {
            for (var i = 0; i < inputs.length; i++) {
                if (typeof inputs[i].saveIfDirty === 'function' && blocks(inputs[i])) return true;
            }
            if (queue) {
                if (typeof queue.isBusy === 'function' && queue.isBusy()) return true;
                if (typeof queue.failures === 'function' && queue.failures().length > 0) return true;
            }
            return false;
        }

        function inputsFor(key) {
            return inputs.filter(function (input) {
                var anchor = resolveAnchor(input);
                return !!anchor && anchorKey(anchor) === key;
            });
        }

        var api = {
            register: register,
            unregister: unregister,
            shouldDeferRefresh: shouldDeferRefresh,
            flushDeferred: flushDeferred,
            saveAll: saveAll,
            navigate: navigate,
            // beyond the six of the plan: what _doCalendarRefresh, calendar-realtime.js and the patcher need
            deferRefresh: deferRefresh,
            reload: reload,
            hasDeferred: hasDeferred,
            hasUnsavedWork: hasUnsavedWork,
            inputs: function () { return inputs.slice(); },
            inputsFor: inputsFor,
            onChange: function (fn) { if (typeof fn === 'function') listeners.push(fn); },
            setQueue: function (q) { queue = q || null; }
        };
        return api;
    }

    // ---- core:more ----

    var core = {
        anchorKey: anchorKey,
        createEditGuard: createEditGuard
    };

    // ---- Node guard (unit tests); the browser part below never runs there -------------------------------------------
    if (typeof module !== 'undefined' && module.exports) {
        module.exports = core;
    }
    if (typeof window === 'undefined' || typeof document === 'undefined') {
        return;
    }

    // =================================================================================================================
    // 2. Browser wiring
    // =================================================================================================================

    var api = window.CalendarAnnotations || {};

    function broadcast(name, detail) {
        try {
            document.dispatchEvent(new CustomEvent(name, { detail: detail }));
        } catch (e) {
            if (window.Logger && typeof window.Logger.warn === 'function') {
                window.Logger.warn('CalendarAnnotations', name + ' dispatch failed:', e);
            }
        }
    }

    if (typeof api.onAnnotationChanged !== 'function') {
        api.onAnnotationChanged = function (evt) {
            broadcast('calendar:annotation-changed', evt);
        };
    }

    if (typeof api.onBulkChanged !== 'function') {
        api.onBulkChanged = function (evt) {
            broadcast('calendar:annotations-bulk-changed', evt);
        };
    }

    window.CalendarAnnotations = api;
})();
