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

    // ---- Save queue ---------------------------------------------------------------------------------------------------

    function failureReason(status) {
        if (status === 409) return 'conflict';
        if (status === 400) return 'invalid';
        if (status === 401) return 'unauthorized';
        if (status === 403) return 'forbidden';
        if (status === 404) return 'notFound';
        return 'server';
    }

    function nonNegativeInt(value) {
        var n = typeof value === 'number' ? value : parseInt(value, 10);
        return isFinite(n) && n > 0 ? Math.floor(n) : 0;
    }

    /**
     * Per-anchor save queue for POST FreeText.
     *   deps.post(anchor, text, baseVersion) -> Promise<{ status, body }>   (rejects on a network error)
     *   deps.onSaved(anchor, result), deps.onSaveFailed(anchor, failure), deps.onEventsReleased(events[])
     *
     * Rules:
     *   - one save in flight per anchor; saves of different anchors never wait for each other;
     *   - the base sent is max(the editor's base, the version this tab last saved for the anchor): a save queued behind
     *     another on the same anchor chains from the previous response, and a reopened editor with a stale base never
     *     conflicts with the tab's own earlier save. Only the tab's OWN saves raise it — a version learned from someone
     *     else's event never does, so a foreign change in between is still a real 409;
     *   - a failure (409 / 4xx / 5xx / network / an answer that is not the endpoint's) ends that anchor's chain: the saves
     *     queued behind it are dropped ('superseded') and the anchor is handed back ONCE with the newest text typed;
     *   - Free Text events for an anchor with a save in flight or queued are held and judged when the save resolves:
     *     version <= last saved by this tab = own echo (dropped), otherwise released to the patcher. Events are never
     *     filtered by user: the same user's other tab has a higher version and passes.
     */
    function createSaveQueue(deps) {
        deps = deps || {};
        var log = typeof deps.log === 'function' ? deps.log : noop;
        var hooks = {
            onSaved: deps.onSaved,
            onSaveFailed: deps.onSaveFailed,
            onEventsReleased: deps.onEventsReleased
        };
        var states = {};           // anchorKey -> { anchor, inFlight, pending[], lastSaved, held[], failed }
        var idleWaiters = [];

        function stateOf(anchor, create) {
            var key = typeof anchor === 'string' ? anchor : anchorKey(anchor);
            var state = states[key];
            if (!state && create) {
                state = states[key] = { key: key, anchor: anchor, inFlight: null, pending: [], lastSaved: 0, held: [], failed: null };
            }
            return state || null;
        }

        function busyState(state) {
            return !!state && (state.inFlight !== null || state.pending.length > 0);
        }

        function isBusy(anchor) {
            if (anchor !== undefined && anchor !== null) return busyState(stateOf(anchor, false));
            for (var key in states) {
                if (Object.prototype.hasOwnProperty.call(states, key) && busyState(states[key])) return true;
            }
            return false;
        }

        function failures() {
            var list = [];
            for (var key in states) {
                if (Object.prototype.hasOwnProperty.call(states, key) && states[key].failed) list.push(states[key].failed);
            }
            return list;
        }

        function settleIdle() {
            if (idleWaiters.length === 0 || isBusy()) return;
            var waiters = idleWaiters;
            idleWaiters = [];
            var clean = failures().length === 0;
            for (var i = 0; i < waiters.length; i++) waiters[i](clean);
        }

        /** Resolves when nothing is in flight or queued: true when no failed save is waiting for the user. */
        function whenIdle() {
            return new Promise(function (resolve) {
                idleWaiters.push(resolve);
                settleIdle();
            });
        }

        function enqueueSave(anchor, text, options) {
            var state = stateOf(anchor, true);
            state.anchor = anchor;
            state.failed = null;       // saving again is the retry of a handed-back anchor
            return new Promise(function (resolve) {
                state.pending.push({
                    anchor: anchor,
                    text: text === null || text === undefined ? '' : String(text),
                    baseVersion: nonNegativeInt(options && options.baseVersion),
                    resolve: resolve
                });
                pump(state);
            });
        }

        function pump(state) {
            if (state.inFlight !== null || state.pending.length === 0) return;
            var job = state.pending.shift();
            state.inFlight = job;
            job.sentBase = Math.max(job.baseVersion, state.lastSaved);
            var sent;
            try {
                sent = Promise.resolve(deps.post(job.anchor, job.text, job.sentBase));
            } catch (e) {
                sent = Promise.reject(e);
            }
            sent.then(
                function (response) { complete(state, job, response, null); },
                function (error) { complete(state, job, null, error); });
        }

        function complete(state, job, response, error) {
            state.inFlight = null;
            var status = response && typeof response.status === 'number' ? response.status : 0;
            var body = response ? response.body : null;
            var saved = status === 200 && !!body && typeof body === 'object'
                && (typeof body.version === 'number' || body.noChange === true);

            if (saved) {
                var result = { ok: true, noChange: body.noChange === true, baseVersion: job.sentBase };
                if (typeof body.version === 'number') {
                    state.lastSaved = Math.max(state.lastSaved, body.version);
                    result.version = body.version;
                    result.savedAt = body.savedAt;
                } else {
                    result.version = job.sentBase;
                }
                releaseHeld(state);
                job.resolve(result);
                safeCall(hooks.onSaved, [job.anchor, result], log);
                pump(state);
                settleIdle();
                return;
            }

            var failure = {
                ok: false,
                reason: response ? (status === 200 ? 'server' : failureReason(status)) : 'network',
                status: status,
                anchor: job.anchor,
                text: job.text,
                baseVersion: job.sentBase
            };
            if (body && typeof body === 'object') {
                if (body.server) failure.server = body.server;
                if (body.error) failure.error = body.error;
                if (body.message) failure.message = body.message;
            }
            if (error) failure.cause = error;

            // The chain ends here: what was queued behind carries newer text for the same anchor, so the newest one is
            // what goes back to the user — once.
            var dropped = state.pending;
            state.pending = [];
            var handBack = failure;
            if (dropped.length > 0) {
                handBack = {};
                for (var name in failure) {
                    if (Object.prototype.hasOwnProperty.call(failure, name)) handBack[name] = failure[name];
                }
                handBack.text = dropped[dropped.length - 1].text;
            }
            state.failed = handBack;
            releaseHeld(state);
            job.resolve(failure);
            for (var i = 0; i < dropped.length; i++) {
                dropped[i].resolve({
                    ok: false, reason: 'superseded', status: 0, anchor: dropped[i].anchor, text: dropped[i].text,
                    baseVersion: dropped[i].baseVersion, causedBy: failure
                });
            }
            safeCall(hooks.onSaveFailed, [job.anchor, handBack], log);
            settleIdle();
        }

        function releaseHeld(state) {
            if (state.held.length === 0) return;
            var held = state.held;
            state.held = [];
            var released = [];
            for (var i = 0; i < held.length; i++) {
                if (held[i].version <= state.lastSaved) continue;     // own echo
                released.push(held[i]);
            }
            if (released.length > 0) safeCall(hooks.onEventsReleased, [released], log);
        }

        /**
         * A realtime event for an anchor: evt = { key, kind, version, ... }.
         * 'held'  — a save of this anchor is in flight or queued; the event is judged when it resolves;
         * 'echo'  — a version this tab saved itself: ignore;
         * 'pass'  — someone else's change (or a note event): handle it now.
         */
        function offerEvent(evt) {
            if (!evt || evt.kind !== 'freeText') return 'pass';
            var state = stateOf(evt.key, false);
            if (!state) return 'pass';
            if (busyState(state)) {
                state.held.push(evt);
                return 'held';
            }
            return evt.version <= state.lastSaved ? 'echo' : 'pass';
        }

        function lastSavedVersion(anchor) {
            var state = stateOf(anchor, false);
            return state ? state.lastSaved : 0;
        }

        function clearFailure(anchor) {
            var state = stateOf(anchor, false);
            if (!state || !state.failed) return false;
            state.failed = null;
            settleIdle();
            return true;
        }

        return {
            enqueueSave: enqueueSave,
            isBusy: isBusy,
            whenIdle: whenIdle,
            failures: failures,
            clearFailure: clearFailure,
            offerEvent: offerEvent,
            lastSavedVersion: lastSavedVersion,
            setHooks: function (next) {
                next = next || {};
                if ('onSaved' in next) hooks.onSaved = next.onSaved;
                if ('onSaveFailed' in next) hooks.onSaveFailed = next.onSaveFailed;
                if ('onEventsReleased' in next) hooks.onEventsReleased = next.onEventsReleased;
            }
        };
    }

    // ---- core:more ----

    var core = {
        anchorKey: anchorKey,
        createEditGuard: createEditGuard,
        createSaveQueue: createSaveQueue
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
