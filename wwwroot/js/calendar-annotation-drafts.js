/**
 * Free Text draft recovery store (UI-03b; 05 §9 "draft recovery").
 *
 * What a user types into the Free Text editor is kept in localStorage until it is saved, so a closed tab, a crash or a
 * lost session does not lose it:
 *
 *     sm.annot.draft.v1:{userId}:{AnchorKey}:{tabId}  ->  {"text": "...", "baseVersion": 3, "savedAt": 1765500000000}
 *
 * `tabId` is one random id per browser tab (sessionStorage `sm.annot.tab`), so two tabs editing the same anchor never
 * overwrite each other's draft, and a `storage` event from another tab id means "being edited in another tab".
 *
 * Loaded only while FF_CALENDAR_ANNOTATIONS is on, from two places:
 *   - Pages/Shared/_Layout.cshtml (every signed-in page): <script src=... data-user-id="{id}">. At load it purges the
 *     entries of other user ids and those older than 14 days (covers Griffin/ADFS logout and session expiry), and a
 *     submit of a logout form (any form posting to /Auth/Logout: the two layout forms) clears this user's entries.
 *     Ruling R133: they are cleared when the form is SUBMITTED, also if the user then chooses "Stay" on the browser's
 *     unload prompt — on a shared computer privacy wins. So a draft is not guaranteed to survive a logout attempt;
 *     the text in an open editor is untouched and is written again at its next input or pagehide. A page without a
 *     numeric user id (error and public pages) purges nothing.
 *   - Pages/Auth/Logout.cshtml (rendered after sign-out, no user id): <script src=... data-clear-all> clears EVERY
 *     sm.annot.draft.v1:* entry.
 *
 * window.CalendarAnnotationDrafts = { userId, tabId, save(anchorKey, text, baseVersion), remove(anchorKey),
 *     removeKey(storageKey), newest(anchorKey), park(storageKey), parkOwn(anchorKey), onOtherTab(fn(anchorKey, editing)), clearUser(),
 *     clearAll() }
 * The editor (calendar-freetext-editor.js) looks it up at call time; without it the editor works, without recovery.
 *
 * The DOM-free core is exported to Node (tests/js/freetext-pure.test.js).
 */
(function () {
    'use strict';

    var PREFIX = 'sm.annot.draft.v1:';
    var TAB_KEY = 'sm.annot.tab';
    var MAX_AGE_MS = 14 * 24 * 60 * 60 * 1000;

    function draftKey(userId, anchorKey, tabId) {
        return PREFIX + String(userId) + ':' + String(anchorKey) + ':' + String(tabId);
    }

    /** { userId, anchorKey, tabId } of a storage key, or null. The anchor key itself contains colons (the scope key). */
    function parseDraftKey(key) {
        if (typeof key !== 'string' || key.indexOf(PREFIX) !== 0) return null;
        var rest = key.slice(PREFIX.length);
        var first = rest.indexOf(':');
        var last = rest.lastIndexOf(':');
        if (first <= 0 || last <= first || last === rest.length - 1) return null;
        var anchorKey = rest.slice(first + 1, last);
        if (!anchorKey) return null;
        return { userId: rest.slice(0, first), anchorKey: anchorKey, tabId: rest.slice(last + 1) };
    }

    function parseValue(raw) {
        if (typeof raw !== 'string') return null;
        try {
            var value = JSON.parse(raw);
            if (!value || typeof value.text !== 'string' || typeof value.savedAt !== 'number') return null;
            return value;
        } catch (e) {
            return null;
        }
    }

    /** What a `storage` event says about another tab of the same user: { anchorKey, editing } or null. */
    function otherTabEdit(event, mine) {
        var parsed = parseDraftKey(event && event.key);
        if (!parsed || !mine) return null;
        if (parsed.userId !== String(mine.userId) || parsed.tabId === String(mine.tabId)) return null;
        return { anchorKey: parsed.anchorKey, editing: event.newValue !== null && event.newValue !== undefined };
    }

    /**
     * deps: storage (localStorage-like), userId, tabId, now().
     * Every method swallows storage errors (private mode, quota, disabled storage): recovery is best effort and must
     * never break the editor.
     */
    function createDraftStore(deps) {
        deps = deps || {};
        var storage = deps.storage;
        // Only a numeric id is a user: anything else (an anonymous page, a malformed attribute) is "nobody".
        var userId = /^\d+$/.test(String(deps.userId)) ? String(deps.userId) : null;
        var tabId = String(deps.tabId || '0');
        var now = typeof deps.now === 'function' ? deps.now : function () { return Date.now(); };

        function allKeys() {
            var keys = [];
            try {
                for (var i = 0; i < storage.length; i++) {
                    var key = storage.key(i);
                    if (typeof key === 'string' && key.indexOf(PREFIX) === 0) keys.push(key);
                }
            } catch (e) {
                return [];
            }
            return keys;
        }

        function removeKeys(keys) {
            var removed = 0;
            for (var i = 0; i < keys.length; i++) {
                try { storage.removeItem(keys[i]); removed++; } catch (e) { /* best effort */ }
            }
            return removed;
        }

        function save(anchorKey, text, baseVersion) {
            if (userId === null || !anchorKey) return false;
            try {
                storage.setItem(draftKey(userId, anchorKey, tabId), JSON.stringify({
                    text: String(text), baseVersion: typeof baseVersion === 'number' ? baseVersion : null, savedAt: now()
                }));
                return true;
            } catch (e) {
                return false;
            }
        }

        function removeKey(storageKey) {
            if (!parseDraftKey(storageKey)) return;
            try { storage.removeItem(storageKey); } catch (e) { /* best effort */ }
        }

        /**
         * Moves a draft of THIS tab out of the tab's own slot (one per anchor), under a tab id of its own, and returns
         * its new storage key. The editor parks a draft the moment it OFFERS it for recovery: from then on nothing the
         * tab writes or removes for that anchor (typing, a clean close, a re-read, pagehide) can touch it — it ends only
         * by removeKey (the user's "Use draft" / "Discard draft"), logout or the 14-day purge. Its age is kept.
         * Another tab's draft, a parked one or anything else: returned unchanged.
         */
        function park(storageKey) {
            var parsed = parseDraftKey(storageKey);
            if (!parsed || userId === null || parsed.userId !== userId || parsed.tabId !== tabId) return storageKey;
            try {
                var raw = storage.getItem(storageKey);
                var value = parseValue(raw);
                if (!value) return storageKey;
                var parkedKey = draftKey(userId, parsed.anchorKey, tabId + '.held.' + value.savedAt);
                storage.setItem(parkedKey, raw);
                storage.removeItem(storageKey);
                return parkedKey;
            } catch (e) {
                return storageKey;                   // could not be moved: it stays where it is
            }
        }

        /**
         * Parks whatever sits in THIS tab's own slot of the anchor, whatever its age (the editor calls it before it offers
         * any draft: the draft offered may be another tab's newer one, and this tab's older one must not stay in the slot
         * the editor is about to write and clear). Returns null when the slot is empty, else
         * { storageKey, text, parked } — parked false when it could not be moved (storage full): it is still in the slot.
         */
        function parkOwn(anchorKey) {
            if (userId === null || !anchorKey) return null;
            var ownKey = draftKey(userId, anchorKey, tabId);
            var value = null;
            try { value = parseValue(storage.getItem(ownKey)); } catch (e) { value = null; }
            if (!value) return null;
            var key = park(ownKey);
            return { storageKey: key, text: value.text, parked: key !== ownKey };
        }

        /** Removes THIS tab's draft of the anchor (another tab's draft is that tab's unsaved text). */
        function remove(anchorKey) {
            if (userId === null || !anchorKey) return;
            removeKey(draftKey(userId, anchorKey, tabId));
        }

        /** The newest draft of the anchor for this user across tab ids: { text, baseVersion, savedAt, tabId, storageKey } | null. */
        function newest(anchorKey) {
            if (userId === null || !anchorKey) return null;
            var best = null;
            var keys = allKeys();
            for (var i = 0; i < keys.length; i++) {
                var parsed = parseDraftKey(keys[i]);
                if (!parsed || parsed.userId !== userId || parsed.anchorKey !== anchorKey) continue;
                var value = null;
                try { value = parseValue(storage.getItem(keys[i])); } catch (e) { value = null; }
                if (!value) continue;
                if (!best || value.savedAt > best.savedAt) {
                    best = {
                        text: value.text, baseVersion: typeof value.baseVersion === 'number' ? value.baseVersion : null,
                        savedAt: value.savedAt, tabId: parsed.tabId, storageKey: keys[i]
                    };
                }
            }
            return best;
        }

        /** Page load: entries of other user ids, older than 14 days, or unreadable go. Returns how many were removed. */
        function purge() {
            // A page without a signed-in user (error pages, public pages) knows nobody's drafts: to it every entry would
            // be "another user's". It removes nothing.
            if (userId === null) return 0;
            var stale = [];
            var keys = allKeys();
            var limit = now() - MAX_AGE_MS;
            for (var i = 0; i < keys.length; i++) {
                var parsed = parseDraftKey(keys[i]);
                var value = null;
                try { value = parseValue(storage.getItem(keys[i])); } catch (e) { value = null; }
                if (!parsed || !value || parsed.userId !== userId || value.savedAt < limit) stale.push(keys[i]);
            }
            return removeKeys(stale);
        }

        function clearUser(id) {
            var who = id === null || id === undefined ? userId : String(id);
            if (who === null) return 0;
            return removeKeys(allKeys().filter(function (key) {
                var parsed = parseDraftKey(key);
                return !!parsed && parsed.userId === who;
            }));
        }

        function clearAll() {
            return removeKeys(allKeys());
        }

        return {
            userId: userId, tabId: tabId,
            save: save, remove: remove, removeKey: removeKey, newest: newest, park: park, parkOwn: parkOwn,
            purge: purge, clearUser: clearUser, clearAll: clearAll
        };
    }

    var core = {
        PREFIX: PREFIX,
        MAX_AGE_MS: MAX_AGE_MS,
        draftKey: draftKey,
        parseDraftKey: parseDraftKey,
        otherTabEdit: otherTabEdit,
        createDraftStore: createDraftStore
    };

    // ---- Node guard (unit tests); the browser part below never runs there -------------------------------------------
    if (typeof module !== 'undefined' && module.exports && typeof window === 'undefined') {
        module.exports = core;
    }
    if (typeof window === 'undefined' || typeof document === 'undefined') {
        return;
    }

    // ---- browser wiring ----------------------------------------------------------------------------------------------

    var script = document.currentScript;
    var clearEverything = !!script && script.hasAttribute('data-clear-all');
    var pageUserId = script ? script.getAttribute('data-user-id') : null;

    function safeStorage(name) {
        try { return window[name] || null; } catch (e) { return null; }
    }

    var local = safeStorage('localStorage');
    if (!local) return;

    // One id per browser tab; a duplicated tab copies sessionStorage, so two tabs can share an id — then they share a
    // draft key (last write wins) and do not warn each other. Accepted: the server's version check still protects the text.
    function tabIdOf() {
        var session = safeStorage('sessionStorage');
        var id = null;
        try { id = session ? session.getItem(TAB_KEY) : null; } catch (e) { id = null; }
        if (!id || !/^[a-z0-9]{6,20}$/.test(id)) {
            id = (Math.random().toString(36) + '000000').slice(2, 10) + (Date.now() % 1679616).toString(36);
            try { if (session) session.setItem(TAB_KEY, id); } catch (e) { /* the id then lives for this page only */ }
        }
        return id;
    }

    var store = createDraftStore({ storage: local, userId: pageUserId, tabId: tabIdOf() });

    if (clearEverything) {
        // The logged-out page: nobody is signed in any more, so every draft on this browser goes.
        store.clearAll();
        return;
    }

    store.purge();

    function isLogoutForm(form) {
        if (!form || typeof form.getAttribute !== 'function') return false;
        var action = String(form.getAttribute('action') || '');
        return /\/Auth\/Logout(?:[/?#]|$)/i.test(action);
    }

    // Capture phase on document: the two layout logout forms carry no handler of their own, and nothing may stop this.
    document.addEventListener('submit', function (event) {
        if (isLogoutForm(event.target)) store.clearUser();
    }, true);

    var otherTabListeners = [];
    window.addEventListener('storage', function (event) {
        var edit = otherTabEdit(event, store);
        if (!edit) return;
        for (var i = 0; i < otherTabListeners.length; i++) {
            try { otherTabListeners[i](edit.anchorKey, edit.editing); } catch (e) { /* a listener must not break the others */ }
        }
    });

    window.CalendarAnnotationDrafts = {
        userId: store.userId,
        tabId: store.tabId,
        save: store.save,
        remove: store.remove,
        removeKey: store.removeKey,
        newest: store.newest,
        park: store.park,
        parkOwn: store.parkOwn,
        clearUser: function () { return store.clearUser(); },
        clearAll: store.clearAll,
        onOtherTab: function (fn) { if (typeof fn === 'function') otherTabListeners.push(fn); }
    };
})();
