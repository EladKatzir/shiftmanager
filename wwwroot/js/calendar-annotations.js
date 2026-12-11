/**
 * Calendar annotations — minimal core (FND-05).
 *
 * Defines window.CalendarAnnotations, the receiver of the content-free realtime events that
 * calendar-realtime.js dispatches at event time:
 *   onAnnotationChanged(evt) — evt = { scopeKey, calendarKey, tabId, anchorKind, date, targetId, kind, version, changeType }
 *   onBulkChanged(evt)       — evt = { calendarKey, from, to }
 * The events carry no text: a consumer refetches through the authorized endpoints (GET Cell / CellFragment).
 *
 * This core only re-broadcasts them as DOM events ('calendar:annotation-changed',
 * 'calendar:annotations-bulk-changed') so later modules can listen without replacing it. UI-02/UI-03 extend
 * the object (patcher, editor, notes panel); existing members are kept, never overwritten here.
 */
(function () {
    'use strict';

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
