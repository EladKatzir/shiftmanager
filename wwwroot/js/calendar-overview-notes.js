/**
 * calendar-overview-notes.js — the Overview calendar's double-click and its legacy note editor (OV-01).
 *
 * Before OV-01 this was an inline script of Pages/Calendar/Overview.cshtml that bound `dblclick` to every cell present at
 * DOMContentLoaded. Now ONE delegated `dblclick` listener on the document decides, for any cell (also one swapped in later):
 *
 *   switch off (no <html data-calendar-modes="on">), or switch on for a grid without an annotation scope (a desk without a molecule)
 *       a viewer who may edit notes gets the legacy note editor (the "C" modal) — today's behaviour.
 *   switch on
 *       - a double-click ON a stored legacy note (.excel-calendar__note of a cell that carries data-legacy-overview-note)
 *         opens the legacy editor: an existing note can still be edited and deleted (the server refuses to CREATE one);
 *       - a double-click on a control, a chip or a field inside the cell is left alone;
 *       - otherwise the router is asked: CalendarModes.routeFor(event, cell) === 'freeText' (Regular mode on Overview) opens
 *         the Free Text editor of the cell through CalendarModes.activate. Quick Entry mode keeps the cell; a row the viewer
 *         cannot write, a day outside the grid's write window and a touch double-tap open nothing.
 *
 * C3: Delete sends an empty note and clears the textarea only after the server confirmed the delete.
 *
 * LEG-02: with the switch on, a legacy overview note is opened by its ID (from the details popover's Edit button, or from a
 * double-click on its stored text, which carries data-legacy-id). The editor then remembers the id, and its Save and Delete post
 * `{ id, note }` to `Overview?handler=SaveLegacyNote` - the handler that edits or deletes THAT stored note and creates nothing. An
 * editor opened without an id (an empty cell, a desk whose Overview has no annotation scope, the switch off) posts
 * `{ userId, date, note }` to `SaveNote` exactly as before.
 *
 * The page calls CalendarOverviewNotes.init({ canEditLegacy, messages }) from its inline script. The modal's markup calls
 * openNoteModal / closeNoteModal / saveNote / deleteNote by name (inline handlers), so they stay globals.
 * No native browser dialogs: window.FeedbackModal, looked up at call time.
 */
(function () {
    'use strict';

    var SAVE_URL = '/Calendar/Overview?handler=SaveNote';
    var SAVE_BY_ID_URL = '/Calendar/Overview?handler=SaveLegacyNote';
    var EDITABLE_CLASS = 'excel-calendar-cell--editable';
    // Inside a cell, these are never a request to write on the cell: controls, fields (an open editor), chips, annotation UI.
    var NOT_THE_CELL = 'button, a, input, textarea, select, [contenteditable], .excel-calendar__assignment, .cal-notes-marker';

    var options = { canEditLegacy: false, messages: {} };
    var busy = false;
    var openNoteId = 0;   // LEG-02: the id of the stored note the open editor is about; 0 = none (a cell, as before)
    var overflowBeforeOpen = '';   // the body's overflow before the open editor took the scroll lock (FX-FINAL, client minor 1)

    /** A positive integer from an attribute text or a number, else 0. */
    function positiveId(value) {
        var text = typeof value === 'number' ? String(value) : value;
        if (typeof text !== 'string' || !/^[0-9]{1,9}$/.test(text)) return 0;
        var n = parseInt(text, 10);
        return n > 0 ? n : 0;
    }

    /** The details popover (LEG-03) is not part of the editor: it goes away when the editor opens on a note. */
    function closeDetails() {
        var details = window.CalendarAssignmentDetails;
        if (details && typeof details.close === 'function' && typeof details.isOpen === 'function' && details.isOpen()) details.close();
    }

    function modesOn() {
        return document.documentElement.getAttribute('data-calendar-modes') === 'on';
    }

    /** The grid of `cell` draws the annotation surface (the server resolved overview:{desk} for this viewer). A desk whose
     *  scope does not resolve (no molecule) has none: there the legacy editor stays, as with the switch off. */
    function gridOf(cell) {
        return cell ? cell.closest('.excel-calendar') : null;
    }

    function annotationsOn(cell) {
        var grid = gridOf(cell);
        return modesOn() && !!grid && !!grid.getAttribute('data-annotation-scope');
    }

    /** The cell's day is inside the grid's write window (data-annotation-write-from / -to, inclusive ISO dates; the server's
     *  own window, the one the shared pencil uses). No window on the grid: not narrowed here (the editor still asks). */
    function inWriteWindow(cell) {
        var grid = gridOf(cell);
        var date = cell.getAttribute('data-date') || '';
        var from = grid ? grid.getAttribute('data-annotation-write-from') || '' : '';
        var to = grid ? grid.getAttribute('data-annotation-write-to') || '' : '';
        if (!date) return false;
        return (!from || date >= from) && (!to || date <= to);
    }

    function byId(id) {
        return document.getElementById(id);
    }

    function msg(key) {
        return options.messages[key] || '';
    }

    function feedback(text) {
        if (window.FeedbackModal && typeof window.FeedbackModal.show === 'function') {
            window.FeedbackModal.show('error', text);
        }
    }

    // ---- the legacy note editor -------------------------------------------------------------------------------------

    function openNoteModal(userId, date, userName, existingNote, noteId) {
        var modal = byId('noteModal');
        if (!modal) return;
        // LEG-02: a note opened by its id saves and deletes by that id; every other opening (the inline handlers pass four
        // arguments) forgets any earlier one.
        openNoteId = positiveId(noteId);
        if (openNoteId > 0) closeDetails();
        byId('noteUserId').value = userId;
        byId('noteDate').value = date;
        byId('noteUserName').textContent = userName;
        byId('noteDateDisplay').textContent = new Date(date).toLocaleDateString();
        byId('noteText').value = existingNote || '';
        byId('deleteNoteBtn').hidden = !existingNote;

        // Shown via .is-open (the .modal--fullscreen-wrapper pattern), not the [hidden] attribute.
        // FX-FINAL (client minor 1): remember what the body's overflow was before the editor took the scroll lock, only on the
        // opening that really takes it (an editor opened over itself would otherwise record its own 'hidden').
        if (!modal.classList.contains('is-open')) overflowBeforeOpen = document.body.style.overflow;
        modal.classList.add('is-open');
        document.body.style.overflow = 'hidden';
        byId('noteText').focus();
    }

    function closeNoteModal() {
        var modal = byId('noteModal');
        if (!modal) return;
        var wasOpen = modal.classList.contains('is-open');
        modal.classList.remove('is-open');
        // Give back the previous value, not '': another dialog may hold the lock. A close of an editor that is not open touches nothing.
        if (wasOpen) document.body.style.overflow = overflowBeforeOpen;
        overflowBeforeOpen = '';
        openNoteId = 0;
    }

    function isOpen() {
        var modal = byId('noteModal');
        return !!modal && modal.classList.contains('is-open');
    }

    /** Posts `note` for the open cell. Resolves true when the server saved it (the page then reloads). */
    function send(note) {
        var userId = parseInt(byId('noteUserId').value, 10);
        var date = byId('noteDate').value;
        var token = document.querySelector('input[name="__RequestVerificationToken"]');
        // LEG-02: a stored note opened by its id is saved by that id (the server never creates from it); otherwise as before.
        var bySavedNote = openNoteId > 0;
        return window.fetch(bySavedNote ? SAVE_BY_ID_URL : SAVE_URL, {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json',
                'RequestVerificationToken': (token && token.value) || ''
            },
            body: JSON.stringify(bySavedNote ? { id: openNoteId, note: note } : { userId: userId, date: date, note: note })
        }).then(function (response) {
            // The handler answers JSON on its refusals too ({ success: false, error }): read it when there is one.
            return response.json().then(function (result) { return result; }, function () { return null; })
                .then(function (result) {
                    if (response.ok && result && result.success) return true;
                    var code = result && result.error;
                    if (code === 'LEGACY_WRITE_DISABLED') {
                        // Switch on: the server creates no new legacy note. Its own message, not "save failed: CODE".
                        feedback(msg('legacyWriteDisabled') || msg('saveFailed'));
                    } else if (!response.ok || !result) {
                        feedback(msg('saveFailed'));
                    } else {
                        feedback(msg('saveFailed') + ': ' + (code || msg('unknownError')));
                    }
                    return false;
                });
        }, function (err) {
            if (window.console && typeof window.console.error === 'function') window.console.error('Error saving note:', err);
            feedback(msg('saveFailed'));
            return false;
        });
    }

    function finish(saved) {
        busy = false;
        if (saved) {
            closeNoteModal();
            // The grid shows the stored note. With the annotation switch on the edit guard exists: the reload waits for unsaved
            // Free Text in the tray (FX-FINAL, client minor 1); without it (switch off) the page reloads at once, as it always did.
            if (window.CalendarEditGuard && typeof window.CalendarEditGuard.reload === 'function') window.CalendarEditGuard.reload();
            else window.location.reload();
        }
        return saved;
    }

    function saveNote() {
        if (busy || !byId('noteModal')) return Promise.resolve(false);
        busy = true;
        return send(byId('noteText').value).then(finish, function () { busy = false; return false; });
    }

    function deleteNote() {
        if (busy || !byId('noteModal')) return Promise.resolve(false);
        var confirmDelete = window.FeedbackModal && typeof window.FeedbackModal.confirm === 'function'
            ? window.FeedbackModal.confirm('warning', {
                title: msg('deleteTitle'),
                message: msg('deleteConfirm'),
                okLabel: msg('deleteOk'),
                cancelLabel: msg('cancel'),
                destructiveOk: true
            })
            : Promise.resolve(false);
        return Promise.resolve(confirmDelete).then(function (confirmed) {
            if (!confirmed) {
                // Cancelled: the editor is still open; put the caret back where the user was.
                byId('noteText').focus();
                return false;
            }
            // C3: an empty note deletes. The textarea is NOT emptied here: if the delete fails, the text is still there.
            busy = true;
            return send('').then(function (saved) {
                if (saved) byId('noteText').value = '';
                return finish(saved);
            }, function () { busy = false; return false; });
        });
    }

    // ---- the double-click --------------------------------------------------------------------------------------------

    function personOf(row) {
        var rowId = row ? row.getAttribute('data-row-id') || '' : '';
        if (rowId.indexOf('user-') !== 0) return null;
        var id = parseInt(rowId.slice('user-'.length), 10);
        return isFinite(id) && id > 0 ? id : null;
    }

    function openLegacyFor(cell, row, userId, noteId) {
        // The name span only: the label cell also holds the reorder grip glyph and the sublabel.
        var label = row.querySelector('.excel-calendar__row-label-name');
        var userName = label ? String(label.textContent || '').trim() : '';
        // The stored note comes from server data (data-legacy-overview-note), never from the displayed (clamped) text.
        var existing = cell.getAttribute('data-legacy-overview-note') || '';
        openNoteModal(userId, cell.getAttribute('data-date'), userName, existing, noteId);
    }

    function onDoubleClick(e) {
        var target = e.target;
        if (!target || typeof target.closest !== 'function') return;
        var cell = target.closest('.excel-calendar__cell');
        if (!cell) return;
        var row = cell.closest('tr');
        var userId = personOf(row);
        if (userId === null) return;

        if (!annotationsOn(cell)) {
            if (options.canEditLegacy) openLegacyFor(cell, row, userId);
            return;
        }

        // An existing legacy note stays editable from its own text - by its id when the server named it (LEG-02).
        var noteText = target.closest('.excel-calendar__note');
        if (noteText && cell.hasAttribute('data-legacy-overview-note')) {
            if (options.canEditLegacy) {
                var named = noteText.getAttribute('data-legacy-note') === 'C' ? noteText.getAttribute('data-legacy-id') : null;
                openLegacyFor(cell, row, userId, named);
            }
            return;
        }
        if (target.closest(NOT_THE_CELL)) return;
        if (row.getAttribute('data-anchor-writable') !== 'true' || !inWriteWindow(cell)) return;

        var modes = window.CalendarModes;
        if (!modes || typeof modes.routeFor !== 'function' || modes.routeFor(e, cell) !== 'freeText') return;
        e.preventDefault(); // no word selection under the pointer: the editor opens instead
        modes.activate(e, cell);
    }

    function onKeyDown(e) {
        if (e.key !== 'Escape' || !isOpen()) return;
        // Escape inside a FeedbackModal dialog (the delete confirmation, a save error) dismisses only that dialog.
        if (e.target && typeof e.target.closest === 'function' && e.target.closest('.modal--feedback')) return;
        closeNoteModal();
    }

    // ---- the editable hint -------------------------------------------------------------------------------------------

    function markCells() {
        var cells = document.querySelectorAll('.excel-calendar__cell');
        for (var i = 0; i < cells.length; i++) {
            var cell = cells[i];
            if (annotationsOn(cell)) {
                // The cells the viewer writes: a writable row, a day inside the write window.
                var row = cell.closest('tr');
                if (!(row && row.getAttribute('data-anchor-writable') === 'true' && inWriteWindow(cell))) continue;
            } else if (!options.canEditLegacy) {
                continue; // no annotation surface: every cell of a note writer, as before
            }
            cell.classList.add(EDITABLE_CLASS);
        }
    }

    var wired = false;

    function init(opts) {
        opts = opts || {};
        options = { canEditLegacy: !!opts.canEditLegacy, messages: opts.messages || {} };
        if (!wired) {
            wired = true;
            document.addEventListener('dblclick', onDoubleClick);
            document.addEventListener('keydown', onKeyDown);
            document.addEventListener('calendar:grid-refreshed', markCells);
        }
        if (document.readyState === 'loading') {
            document.addEventListener('DOMContentLoaded', markCells);
        } else {
            markCells();
        }
    }

    window.CalendarOverviewNotes = {
        init: init,
        open: openNoteModal,
        close: closeNoteModal,
        save: saveNote,
        remove: deleteNote
    };
    // The modal's inline handlers (Overview.cshtml) call these by name.
    window.openNoteModal = openNoteModal;
    window.closeNoteModal = closeNoteModal;
    window.saveNote = saveNote;
    window.deleteNote = deleteNote;
})();
