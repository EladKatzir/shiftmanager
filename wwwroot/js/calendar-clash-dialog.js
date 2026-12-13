/**
 * UI-06 (PDR-05, 05 §8): the clash step of a Draft commit.
 *
 *   window.CalendarClashDialog.choose(clashes, context?) -> Promise<AnnotationResolution[] | null>
 *
 * `clashes` is the list of GET Draft/CommitPreview (or of a commit's 409 ANNOTATION_CLASHES):
 *   { changeId, op, anchor, live: { text, version, updatedByName, updatedAt, deleted } | null, draft: { text }, keepLiveOnly }
 * The answer is what the commit sends as `annotationResolutions`: { changeId, choice: 'keepLive' } or
 * { changeId, choice: 'useDraft', liveVersion } — liveVersion is the live version THIS dialog showed (R113: the server
 * refuses a Use draft whose version is no longer the live one, so a newer live edit is never overwritten unseen).
 * null = cancelled: nothing is committed.
 *
 * Rules:
 *   - nothing is preselected: neither side wins without the user choosing it, also when only Keep live is possible
 *     (the note vanished or was deleted — the draft change cannot be applied);
 *   - asked again (context.again, after a 409), an earlier answer is kept only for a clash whose live version is still the
 *     one that was shown (context.previous: changeId -> { choice, seenVersion });
 *   - user text is written with textContent only, each in its own direction (dir="auto").
 *
 * The pure rules are exported for Node (tests/js/clash-dialog.test.js); the dialog is built over an injected document.
 */
(function () {
    'use strict';

    var KEEP_LIVE = 'keepLive';
    var USE_DRAFT = 'useDraft';

    function isVersion(value) {
        return typeof value === 'number' && isFinite(value) && value >= 0 && Math.floor(value) === value;
    }

    function liveVersionOf(clash) {
        return clash && clash.live && isVersion(clash.live.version) ? clash.live.version : null;
    }

    function canUseDraft(clash) {
        return !!clash && clash.keepLiveOnly !== true && liveVersionOf(clash) !== null;
    }

    /**
     * choices: changeId -> 'keepLive' | 'useDraft'. Null unless EVERY clash has an answer it may have.
     */
    function resolutionsOf(clashes, choices) {
        var list = [];
        choices = choices || {};
        for (var i = 0; i < clashes.length; i++) {
            var clash = clashes[i];
            var choice = choices[clash.changeId];
            if (choice === KEEP_LIVE) {
                list.push({ changeId: clash.changeId, choice: KEEP_LIVE });
            } else if (choice === USE_DRAFT && canUseDraft(clash)) {
                list.push({ changeId: clash.changeId, choice: USE_DRAFT, liveVersion: liveVersionOf(clash) });
            } else {
                return null;
            }
        }
        return list;
    }

    /** What is selected when the dialog opens: nothing — except answers given before for the SAME live version. */
    function initialChoices(clashes, previous) {
        var choices = {};
        if (!previous) return choices;
        for (var i = 0; i < clashes.length; i++) {
            var clash = clashes[i];
            var before = previous[clash.changeId];
            if (!before || before.seenVersion !== liveVersionOf(clash)) continue;
            if (before.choice === KEEP_LIVE || (before.choice === USE_DRAFT && canUseDraft(clash))) choices[clash.changeId] = before.choice;
        }
        return choices;
    }

    var FALLBACK = {
        DraftClash_Title: 'Notes changed while you were drafting',
        DraftClash_Intro: 'Choose what to keep for each one. Nothing is published until you confirm.',
        DraftClash_Again: 'The calendar changed again. Check your choices.',
        DraftClash_Live: 'On the calendar now',
        DraftClash_Draft: 'Your draft',
        DraftClash_KeepLive: 'Keep what is on the calendar',
        DraftClash_UseDraft: 'Use my draft',
        DraftClash_Empty: '(empty)',
        DraftClash_NoteDeleted: '(the note was deleted)',
        DraftClash_NoteGone: '(the note no longer exists)',
        DraftClash_DraftDeletes: '(delete this note)',
        DraftClash_KeepLiveOnly: 'The draft change can no longer be applied.',
        DraftClash_KindFreeText: 'Cell text',
        DraftClash_KindNote: 'Note',
        Draft_Commit: 'Commit Draft',
        Cancel: 'Cancel'
    };

    /**
     * deps: { document, t(key) -> string, describeAnchor(anchor) -> string, formatTime(value) -> string,
     *         lockScroll(), unlockScroll() }   (all but document optional)
     */
    function createDialog(deps) {
        deps = deps || {};
        var doc = deps.document;
        var open = false;
        var serial = 0;

        function t(key) {
            var value = typeof deps.t === 'function' ? deps.t(key) : null;
            return typeof value === 'string' && value !== '' ? value : FALLBACK[key];
        }

        function el(tag, className, text) {
            var node = doc.createElement(tag);
            if (className) node.setAttribute('class', className);
            if (text !== undefined && text !== null) node.textContent = String(text);
            return node;
        }

        function when(value) {
            if (!value) return '';
            try { return typeof deps.formatTime === 'function' ? (deps.formatTime(value) || '') : String(value); } catch (e) { return ''; }
        }

        function where(anchor) {
            try { return typeof deps.describeAnchor === 'function' ? (deps.describeAnchor(anchor) || '') : (anchor ? anchor.date : ''); } catch (e) { return ''; }
        }

        function side(className, label, text, placeholder) {
            var box = el('div', 'cal-clash__side ' + className);
            box.appendChild(el('span', 'cal-clash__label', label));
            var shown = typeof text === 'string' && text !== '' ? text : placeholder;
            var body = el('p', 'cal-clash__text' + (shown === text ? '' : ' cal-clash__text--none'), shown);
            body.setAttribute('dir', 'auto');
            box.appendChild(body);
            return box;
        }

        function liveSide(clash) {
            var live = clash.live;
            var label = t('DraftClash_Live');
            if (live && live.updatedByName) label += ' · ' + live.updatedByName;
            var time = live ? when(live.updatedAt) : '';
            if (time) label += ' · ' + time;
            var placeholder = !live ? t('DraftClash_NoteGone') : live.deleted === true ? t('DraftClash_NoteDeleted') : t('DraftClash_Empty');
            return side('cal-clash__side--live', label, live && live.deleted !== true ? live.text : '', placeholder);
        }

        function draftSide(clash) {
            var text = clash.draft && typeof clash.draft.text === 'string' ? clash.draft.text : '';
            return side('cal-clash__side--draft', t('DraftClash_Draft'), clash.op === 'noteDelete' ? '' : text,
                clash.op === 'noteDelete' ? t('DraftClash_DraftDeletes') : t('DraftClash_Empty'));
        }

        function choose(clashes, context) {
            if (!doc || open || !clashes || clashes.length === 0) return Promise.resolve(clashes && clashes.length === 0 && !open ? [] : null);
            open = true;
            context = context || {};
            var id = ++serial;
            var choices = initialChoices(clashes, context.previous);
            var opener = doc.activeElement || null;
            var focusable = [];

            return new Promise(function (resolve) {
                var backdrop = el('div', 'cal-clash-backdrop');
                var root = el('div', 'cal-clash');
                var titleId = 'calClashTitle' + id;
                root.setAttribute('role', 'dialog');
                root.setAttribute('aria-modal', 'true');
                root.setAttribute('aria-labelledby', titleId);
                root.setAttribute('tabindex', '-1');
                var dir = doc.documentElement && typeof doc.documentElement.getAttribute === 'function' ? doc.documentElement.getAttribute('dir') : null;
                if (dir) root.setAttribute('dir', dir);

                var title = el('h2', 'cal-clash__title', t('DraftClash_Title'));
                title.setAttribute('id', titleId);
                root.appendChild(title);
                if (context.again === true) {
                    var again = el('p', 'cal-clash__again', t('DraftClash_Again'));
                    again.setAttribute('role', 'alert');
                    root.appendChild(again);
                }
                root.appendChild(el('p', 'cal-clash__intro', t('DraftClash_Intro')));

                var confirmButton = el('button', 'cal-clash__confirm cal-notes-btn cal-notes-btn--primary', t('Draft_Commit'));
                confirmButton.setAttribute('type', 'button');
                var cancel = el('button', 'cal-clash__cancel cal-notes-btn', t('Cancel'));
                cancel.setAttribute('type', 'button');

                function sync() {
                    confirmButton.disabled = resolutionsOf(clashes, choices) === null;
                }

                var list = el('ol', 'cal-clash__list');
                clashes.forEach(function (clash) {
                    var item = el('li', 'cal-clash__item');
                    var kind = clash.op === 'freeTextSet' ? t('DraftClash_KindFreeText') : t('DraftClash_KindNote');
                    var place = where(clash.anchor);
                    var legendId = 'calClashItem' + id + '-' + clash.changeId;
                    var legend = el('p', 'cal-clash__where', place ? kind + ' · ' + place : kind);
                    legend.setAttribute('id', legendId);
                    item.appendChild(legend);
                    item.appendChild(liveSide(clash));
                    item.appendChild(draftSide(clash));
                    if (!canUseDraft(clash)) item.appendChild(el('p', 'cal-clash__only', t('DraftClash_KeepLiveOnly')));

                    var group = el('div', 'cal-clash__choices');
                    group.setAttribute('role', 'radiogroup');
                    group.setAttribute('aria-labelledby', legendId);
                    var options = canUseDraft(clash) ? [KEEP_LIVE, USE_DRAFT] : [KEEP_LIVE];
                    options.forEach(function (value) {
                        var label = el('label', 'cal-clash__choice');
                        var radio = el('input', 'cal-clash__radio');
                        radio.setAttribute('type', 'radio');
                        radio.setAttribute('name', 'cal-clash-' + clash.changeId);
                        radio.setAttribute('value', value);
                        radio.checked = choices[clash.changeId] === value;
                        radio.addEventListener('change', function () {
                            if (radio.checked) choices[clash.changeId] = value;
                            sync();
                        });
                        label.appendChild(radio);
                        label.appendChild(el('span', 'cal-clash__choice-text', value === KEEP_LIVE ? t('DraftClash_KeepLive') : t('DraftClash_UseDraft')));
                        group.appendChild(label);
                        focusable.push(radio);
                    });
                    item.appendChild(group);
                    list.appendChild(item);
                });
                root.appendChild(list);

                var footer = el('div', 'cal-clash__footer');
                footer.appendChild(confirmButton);
                footer.appendChild(cancel);
                root.appendChild(footer);
                focusable.push(confirmButton, cancel);

                function close(answer) {
                    if (!open) return;
                    open = false;
                    root.removeEventListener('keydown', onKey);
                    if (typeof doc.removeEventListener === 'function') doc.removeEventListener('keydown', onKeyOutside, true);
                    root.remove();
                    backdrop.remove();
                    if (typeof deps.unlockScroll === 'function') { try { deps.unlockScroll(); } catch (e) { /* the page keeps its own lock */ } }
                    if (opener && typeof opener.focus === 'function') { try { opener.focus(); } catch (e) { /* the opener is gone */ } }
                    resolve(answer);
                }

                function tabStops() {
                    return focusable.filter(function (node) { return node.disabled !== true; });
                }

                function onKey(event) {
                    if (event.key === 'Escape') {
                        event.preventDefault();
                        if (typeof event.stopPropagation === 'function') event.stopPropagation();
                        close(null);
                        return;
                    }
                    if (event.key !== 'Tab') return;
                    var stops = tabStops();
                    if (stops.length === 0) { event.preventDefault(); return; }
                    var at = stops.indexOf(doc.activeElement);
                    var first = stops[0], last = stops[stops.length - 1];
                    // A radio group is ONE tab stop: from any radio of the first group Shift+Tab would leave the dialog.
                    var group = typeof first.getAttribute === 'function' ? first.getAttribute('name') : null;
                    var inFirstGroup = at > 0 && !!group && stops[at].getAttribute('name') === group;
                    if (event.shiftKey && (at <= 0 || inFirstGroup)) { event.preventDefault(); last.focus(); }
                    else if (!event.shiftKey && (at === -1 || at === stops.length - 1)) { event.preventDefault(); first.focus(); }
                }

                /**
                 * A key pressed while the focus is NOT in the dialog (it was taken by a press on the backdrop or by
                 * another script): Escape still cancels, and Tab enters the dialog instead of walking the page behind
                 * it. Keys pressed inside are the dialog's own listener's (onKey), not handled twice.
                 */
                function onKeyOutside(event) {
                    if (!open || (event.target && typeof root.contains === 'function' && root.contains(event.target))) return;
                    if (event.key === 'Escape' || event.key === 'Tab') onKey(event);
                }

                // A press on the backdrop is not a way out: it does not take the focus, and brings it back if it left.
                backdrop.addEventListener('mousedown', function (event) {
                    if (event && typeof event.preventDefault === 'function') event.preventDefault();
                    if (typeof root.contains === 'function' && root.contains(doc.activeElement)) return;
                    (tabStops()[0] || root).focus();
                });

                confirmButton.addEventListener('click', function () {
                    var answer = resolutionsOf(clashes, choices);
                    if (answer !== null) close(answer);
                });
                cancel.addEventListener('click', function () { close(null); });
                root.addEventListener('keydown', onKey);
                if (typeof doc.addEventListener === 'function') doc.addEventListener('keydown', onKeyOutside, true);

                sync();
                doc.body.appendChild(backdrop);
                doc.body.appendChild(root);
                if (typeof deps.lockScroll === 'function') { try { deps.lockScroll(); } catch (e) { /* cosmetic */ } }
                (tabStops()[0] || root).focus();
            });
        }

        return { choose: choose, isOpen: function () { return open; } };
    }

    var core = {
        resolutionsOf: resolutionsOf,
        initialChoices: initialChoices,
        canUseDraft: canUseDraft,
        createDialog: createDialog
    };

    // ---- Node guard (unit tests); the browser part below never runs there -------------------------------------------
    if (typeof module !== 'undefined' && module.exports) {
        module.exports = core;
    }
    if (typeof window === 'undefined' || typeof document === 'undefined') {
        return;
    }
    if (document.documentElement.getAttribute('data-calendar-modes') !== 'on' || window.CalendarClashDialog) {
        return;
    }

    // ---- browser wiring ----------------------------------------------------------------------------------------------

    var lockedOverflow = null;

    /** "Mon 14/12 · Morning": the date and, when the grid shows the row, its label (text only). */
    function describeAnchor(anchor) {
        if (!anchor) return '';
        var parts = [];
        var date = typeof anchor.date === 'string' ? anchor.date.slice(0, 10) : '';
        var match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date);
        if (match) parts.push(match[3] + '/' + match[2] + '/' + match[1]);
        if (anchor.kind && anchor.kind !== 'header') {
            var rows = document.querySelectorAll('.excel-calendar tr[data-anchor-kind][data-anchor-target]');
            for (var i = 0; i < rows.length; i++) {
                if (rows[i].getAttribute('data-anchor-kind') !== String(anchor.kind)
                    || rows[i].getAttribute('data-anchor-target') !== String(anchor.target)) continue;
                var name = rows[i].querySelector('.excel-calendar__row-label-name');
                var text = name ? name.textContent.replace(/\s+/g, ' ').trim() : '';
                if (text) parts.push(text);
                break;
            }
        }
        return parts.join(' · ');
    }

    function formatTime(value) {
        var text = String(value);
        // The server writes UTC without a zone for some values: read those as UTC, never as local time.
        var date = new Date(/[zZ]|[+-]\d{2}:?\d{2}$/.test(text) ? text : text + 'Z');
        if (isNaN(date.getTime())) return '';
        try { return date.toLocaleString(document.documentElement.lang || undefined); } catch (e) { return date.toLocaleString(); }
    }

    var dialog = createDialog({
        document: document,
        t: function (key) { return (window.AppLocalizer || {})[key]; },
        describeAnchor: describeAnchor,
        formatTime: formatTime,
        lockScroll: function () {
            if (lockedOverflow !== null) return;
            lockedOverflow = document.body.style.overflow;
            document.body.style.overflow = 'hidden';
        },
        unlockScroll: function () {
            if (lockedOverflow === null) return;
            document.body.style.overflow = lockedOverflow;       // what the page had (a modal below may hold its own lock)
            lockedOverflow = null;
        }
    });

    window.CalendarClashDialog = {
        choose: function (clashes, context) { return dialog.choose(clashes, context); },
        isOpen: dialog.isOpen,
        describeAnchor: describeAnchor
    };
})();
