(function () {
    'use strict';

    // === State ===
    var isActive = false;
    var activeCell = null;
    var activeInput = null;
    var dropdown = null;
    var selectedIndex = -1;
    // P0-03: the index of the item the USER chose, or -1. Whatever updateDropdown() pre-selects so that Enter can commit it (the top
    // match, the "Add day note" / "Create chore" / time-off fallback) is not a choice: Tab commits only explicitIndex and otherwise just
    // advances to the next cell. Two gestures choose, the last one wins:
    //   - the arrow keys (keyIndex, set by moveSelection; the visible mark is the --active row);
    //   - the pointer ENTERING an option other than the one it was last over (pointerIndex); its only visible mark is the :hover background,
    //     so the choice ends when the pointer leaves the dropdown and the arrow choice, if there is one, is what is left.
    // Hover never touches selectedIndex, the --active row or aria-activedescendant, so Enter commits what it always did. Everything is
    // reset by clearExplicitChoice() wherever selectedIndex is reset.
    var explicitIndex = -1;
    var keyIndex = -1;
    var pointerIndex = -1;
    var allItems = [];
    var filteredItems = [];
    var isComposing = false;
    var slashCommand = null;
    var choreTypeForTitle = null;
    var promptElement = null;
    var promptResolve = null;
    var promptTimer = null;
    var tooltipElement = null;
    var tooltipTimer = null;
    var tooltipCount = parseInt(localStorage.getItem('qe-tooltip-count') || '0', 10);
    var scrollHandler = null;
    var domObserver = null;
    var savedInputState = null; // { rowId, date, value, selectionStart }

    // === Constants ===
    var MAX_RESULTS_PER_GROUP = 6;
    var TOOLTIP_MAX_SHOWS = 3;
    var LS_KEY_ACTIVE = 'quickEntryActive';
    var LS_KEY_TOOLTIP = 'qe-tooltip-count';

    // Hebrew final-form normalization map
    var HEBREW_FINAL_MAP = {
        '\u05DA': '\u05DB', // final kaf -> kaf
        '\u05DD': '\u05DE', // final mem -> mem
        '\u05DF': '\u05E0', // final nun -> nun
        '\u05E3': '\u05E4', // final pe -> pe
        '\u05E5': '\u05E6'  // final tsadi -> tsadi
    };

    // Slash commands definition
    var SLASH_COMMANDS = [
        { key: 'shift', icon: '\uD83D\uDCC5', labelKey: 'QuickEntry_ShiftsGroup', modes: ['user'] },
        { key: 'chore', icon: '\uD83E\uDDF9', labelKey: 'QuickEntry_ChoresGroup', modes: ['user'] },
        { key: 'duty',  icon: '\uD83D\uDEE1', labelKey: 'QuickEntry_DutyGroup',   modes: ['user'] },
        { key: 'home',  icon: '\uD83C\uDFE0', label: 'HOME',                       modes: ['user', 'shift'] }
    ];

    // --- Helpers ---

    // UI-01: with the annotation switch on, the server renders <html data-calendar-modes="on"> and Quick Entry is one
    // of three modes driven by calendar-modes.js through setActive(). The page configuration then lives on the mode
    // selector (#calendarModeSelector, server-rendered), never on the old toggle, and the localStorage flag is neither
    // read nor written (a rollback restores each browser's previous state). The flag is read from the DOM at call
    // time, not from the existence of window.CalendarModes, so script order does not matter.
    function modesOn() {
        return document.documentElement.getAttribute('data-calendar-modes') === 'on';
    }

    function modesConfigFlag(name) {
        var cfg = document.getElementById('calendarModeSelector');
        return cfg ? cfg.getAttribute(name) === 'true' : false;
    }

    // Reads data-can-assign from the toggle button (set by the page based on Model.CanEdit).
    // Users without assign grants (only WriteOverviewNotes) get false — slash menu is suppressed
    // so they can only type plain free text. Plain-text submission goes through the regular
    // Enter-submit path and is authorized server-side by HasCalendarNotePermissionAsync.
    // Modes on: the same value, from the page configuration (AnnotationConfig.CanAssign).
    function canUserAssign() {
        if (modesOn()) return modesConfigFlag('data-can-assign');
        var btn = document.getElementById('quickEntryToggle');
        return btn ? btn.dataset.canAssign === 'true' : false;
    }

    // The Chores note box on a plain cell click. Switch off: the toggle's presence (it only renders for users with note
    // permission, Model.CanWriteNote in Chores.cshtml) — the server enforces. Modes on: AnnotationConfig.LegacyChoreNoteMode,
    // false — Chores Regular click becomes Free Text / Add note (CH-01, UI-05).
    function choreNoteModeAvailable() {
        if (modesOn()) return modesConfigFlag('data-legacy-chore-note-mode');
        return !!document.getElementById('quickEntryToggle');
    }

    // Chores calendar: a cell click types a NOTE ("I'm unavailable") unless the user is in Quick Entry AND can
    // assign chores, in which case it creates a chore (unchanged).
    function isChoreNoteMode() {
        return isChoresCalendar()
            && choreNoteModeAvailable()
            && !(isActive && canUserAssign());
    }

    function commitNote() {
        if (!activeInput || !activeCell) return;
        var text = (activeInput.value || '').trim();
        var cd = activeInput._cellData;
        if (!text || !cd || !cd.rowId || cd.rowId.indexOf('user-') !== 0) {
            closeInput();
            return;
        }
        var userId = parseInt(cd.rowId.replace('user-', ''), 10);
        var date = cd.date;
        closeInput();
        if (typeof window.quickAddTextEntry === 'function') {
            window.quickAddTextEntry(date, userId, text);
        }
    }

    function getCulture() {
        var lang = document.documentElement.lang || 'en-US';
        return lang.startsWith('he') ? 'he-IL' : 'en-US';
    }

    function getLocalizedLabel(key) {
        if (window.AppLocalizer && window.AppLocalizer[key]) return window.AppLocalizer[key];
        var isHe = getCulture() === 'he-IL';
        var labels = {
            'QuickEntry_ShiftsGroup': isHe ? '\u05DE\u05E9\u05DE\u05E8\u05D5\u05EA' : 'Shifts',
            'QuickEntry_ChoresGroup': isHe ? '\u05EA\u05D5\u05E8\u05E0\u05D5\u05D9\u05D5\u05EA' : 'Chores',
            'QuickEntry_DutyGroup': isHe ? '\u05DB\u05D5\u05E0\u05E0\u05D9\u05D5\u05EA' : 'Day Shifts',
            'QuickEntry_NoMatches': isHe ? '\u05D0\u05D9\u05DF \u05EA\u05D5\u05E6\u05D0\u05D5\u05EA' : 'No matches',
            'QuickEntry_SaveAsText': isHe ? '\u05E9\u05DE\u05D5\u05E8 \u05DB\u05D8\u05E7\u05E1\u05D8' : 'Save as text',
            'QuickEntry_Tooltip': isHe
                ? '\u05D4\u05E7\u05DC\u05D3 \u05DC\u05E9\u05D9\u05D1\u05D5\u05E5, Tab \u05DC\u05DE\u05E2\u05D1\u05E8 \u05D9\u05DE\u05D9\u05E0\u05D4, Escape \u05DC\u05D1\u05D9\u05D8\u05D5\u05DC. \u05D4\u05E7\u05DC\u05D3 / \u05DC\u05EA\u05D5\u05E8\u05E0\u05D5\u05D9\u05D5\u05EA \u05D5\u05E2\u05D5\u05D3.'
                : 'Type to assign, Tab to move right, Escape to cancel. Use / for chores and more.',
            'QuickEntry_DisabledJustMine': isHe
                ? '\u05D1\u05D8\u05DC "\u05E8\u05E7 \u05E9\u05DC\u05D9" \u05DB\u05D3\u05D9 \u05DC\u05D4\u05E9\u05EA\u05DE\u05E9 \u05D1\u05D4\u05E7\u05E6\u05D0\u05D4 \u05DE\u05D4\u05D9\u05E8\u05D4'
                : 'Disable Just Mine to use Quick Entry',
            'QuickEntry_CreateChore': isHe ? '\u05E6\u05D5\u05E8 \u05EA\u05D5\u05E8\u05E0\u05D5\u05EA' : 'Create chore',
            'QuickEntry_TitlePlaceholder': isHe ? '\u05DB\u05D5\u05EA\u05E8\u05EA...' : 'Title...',
            'QuickEntry_DutyRowPeopleOnly': isHe
                ? '\u05D1\u05E9\u05D5\u05E8\u05D5\u05EA \u05DB\u05D5\u05E0\u05E0\u05D5\u05EA \u05E0\u05D9\u05EA\u05DF \u05DC\u05E9\u05D1\u05E5 \u05D0\u05E0\u05E9\u05D9\u05DD \u05D1\u05DC\u05D1\u05D3. \u05D4\u05E7\u05DC\u05D9\u05D3\u05D5 \u05E9\u05DD \u05E9\u05DC \u05D0\u05D3\u05DD.'
                : 'On-call duty rows accept people only. Type a person\'s name.',
            'QuickEntry_EnterYesEscNo': isHe ? 'Enter=\u05DB\u05DF, Esc=\u05DC\u05D0' : 'Enter=yes, Esc=no',
            'QuickEntry_AddDayNote': isHe ? '\u05D4\u05D5\u05E1\u05E3 \u05D4\u05E2\u05E8\u05EA \u05D9\u05D5\u05DD' : 'Add day note',
            'QuickEntry_NotePlaceholder': isHe ? '\u05D4\u05D5\u05E1\u05E3 \u05D4\u05E2\u05E8\u05D4\u2026' : 'Add a note\u2026'
        };
        return labels[key] || key;
    }

    function isHexColor(value) {
        return typeof value === 'string' && /^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6})$/.test(value);
    }

    // '#111' or '#fff', whichever has the better contrast on the hex colour `value` (WCAG relative luminance; 0.179 is the point where
    // black and white text contrast equally). A value that is not a hex colour gets the white text of the chip's original style.
    function readableTextOn(value) {
        if (!isHexColor(value)) return '#fff';
        var hex = value.length === 4 ? value.charAt(1) + value.charAt(1) + value.charAt(2) + value.charAt(2) + value.charAt(3) + value.charAt(3) : value.slice(1);
        function channel(offset) {
            var c = parseInt(hex.substr(offset, 2), 16) / 255;
            return c <= 0.03928 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
        }
        var luminance = 0.2126 * channel(0) + 0.7152 * channel(2) + 0.0722 * channel(4);
        return luminance > 0.179 ? '#111' : '#fff';
    }

    function getCurrentMode() {
        var sel = document.querySelector('[data-role="assignee-select"]');
        if (!sel) return null;
        return sel.dataset.itemType === 'user' ? 'shift' : 'user';
    }

    // Recognizes typed time-off keywords (English + Hebrew) on people rows.
    // "vacation"/"חופש"/"חופשה" -> Vacation; "after"/"אפטר" -> After;
    // "day at X"/"יום ב X" -> DayAt with label X. Returns {type,label} or null.
    function parseTimeOffQuery(q) {
        var s = (q || '').trim();
        if (/^(vacation|חופש|חופשה)$/i.test(s)) return { type: 'vacation', label: null };
        if (/^(after|אפטר)$/i.test(s)) return { type: 'after', label: null };
        var m = /^(?:day at|יום ב)\s+(.+)$/i.exec(s);
        if (m && m[1].trim()) return { type: 'dayat', label: m[1].trim() };
        return null;
    }

    function isChoresCalendar() {
        return !!document.querySelector('.excel-calendar[data-calendar-type="chores"]');
    }

    // On-Call By-Duty calendar: the ROW is a duty type (`dutytype-{TypeValue}`), so only a person can be picked on it (P0-02, DEF-B1).
    function isDutyRowCell(cellData) {
        return !!(cellData && typeof cellData.rowId === 'string' && cellData.rowId.indexOf('dutytype-') === 0);
    }

    function isShiftsCalendar() {
        return !!document.querySelector('.excel-calendar[data-calendar-type="shifts"]');
    }

    // Sub-project B: while a SHIFTS draft is active, the shifts board disables non-shift quick-adds (chore,
    // duty, day-note, text-entry). A chore/on-duty belongs in its OWN draft (C/D), not staged into the
    // shifts sandbox; the user drafts those on the Chores/On-Call calendar instead.
    function isShiftsDraftActive() {
        return isShiftsCalendar() && !!window.__draftSessionId;
    }

    // SH-03 (switch on): "Add day note" no longer creates a legacy day note. It opens the date header's Free Text editor (the caller
    // may write that header, inside the write window) or Add note (everyone else), with the typed text as a PENDING addition - the
    // text is written only when the user saves there. Both stage into an open draft by themselves (UI-06), so a Shifts draft does not
    // refuse it. The modules are looked up here, when an item is picked, never at load: the script order must not decide.
    var dayNoteOpening = false;

    // The header's annotation anchor for the column of `cell`, with the header element (Add note's opener); null when the grid has
    // no such header or the annotation runtime says it is not an anchor.
    function headerAnchorOf(cell, date) {
        var runtime = window.CalendarAnnotations;
        if (!runtime || typeof runtime.anchorOf !== 'function' || !cell) return null;
        if (!/^\d{4}-\d{2}-\d{2}$/.test(String(date || ''))) return null;
        var selector = 'th.excel-calendar__header-day[data-date="' + date + '"]';
        var root = typeof cell.closest === 'function' ? cell.closest('.excel-calendar') : null;
        var header = (root && root.querySelector(selector)) || document.querySelector(selector);
        if (!header) return null;
        var anchor = runtime.anchorOf(header);
        return anchor ? { anchor: anchor, header: header } : null;
    }

    // FX-6 (QA-02b1 D2 / L1-13): a viewer without write permission has a read-only grid, and the header of a day without text has no
    // annotation band for them (anchorOf answers null). "The text could not be opened. Try again." would send them into a retry that
    // can never work, so that case says what is true: this calendar is read-only.
    function isReadOnlyGrid(cell) {
        var root = cell && typeof cell.closest === 'function' ? cell.closest('.excel-calendar') : null;
        root = root || document.querySelector('.excel-calendar');
        return !!root && root.getAttribute('data-readonly') === 'true';
    }

    function cannotOpenDayNote(readOnly) {
        var key = readOnly ? 'QuickEntry_DayNoteReadOnly' : 'FreeText_CannotOpen';
        var fallback = readOnly ? 'This calendar is read-only, so a day note cannot be added here.' : 'The text could not be opened. Try again.';
        var label = getLocalizedLabel(key);
        var message = label && label !== key ? label : fallback;
        if (window.showToast) window.showToast(message, 'warning');
    }

    // Opens the editor (writer) or Add note. The Quick Entry input stays open - with the typed text - until the answer says it opened;
    // a second pick while the first is still opening is ignored. No server call is made here: nothing is written by this action.
    function openDayNoteAnnotation(item, date) {
        if (dayNoteOpening) return;
        var found = headerAnchorOf(activeCell, date);
        var editor = window.CalendarFreeTextEditor;
        var notes = window.CalendarCellNotes;
        var asEditor = !!found && !!found.anchor.writable && !!found.anchor.inWriteWindow && !!editor && typeof editor.open === 'function';
        var asNote = !!found && !asEditor && !!notes && typeof notes.addNote === 'function';
        if (!asEditor && !asNote) { cannotOpenDayNote(!found && isReadOnlyGrid(activeCell)); return; }

        var input = activeInput;
        var result;
        dayNoteOpening = true;
        try {
            result = asEditor
                ? editor.open(found.anchor, { pendingText: item.text, pendingMode: 'ask' })
                : notes.addNote(found.anchor, { pendingText: item.text, opener: found.header });
        } catch (err) {
            result = false;
        }
        Promise.resolve(result).then(function (opened) {
            dayNoteOpening = false;
            if (opened !== false && activeInput === input) closeInput();      // false: it did not open (it said why); the text stays here
        }, function () {
            dayNoteOpening = false;
            cannotOpenDayNote();
        });
    }

    // A typed time-off keyword on a people row that may enter time off: while a Shifts draft is active it keeps its hint (never a live write).
    function isTimeOffKeywordOnPeopleRow(query, cellData) {
        return !!(cellData && cellData.rowId && cellData.rowId.indexOf('user-') === 0 && cellData.canEnterTimeOff && parseTimeOffQuery(query));
    }

    function draftNonShiftHint() {
        return getCulture() === 'he-IL'
            ? 'תורנויות והערות אינן חלק מטיוטת משמרות — השתמשו בטיוטה של לוח התורנויות/כוננויות'
            : "Chores and day-notes aren't part of a shift draft — use the Chores/On-Call calendar's draft";
    }

    // A Chores note is a live per-user text entry (quickAddTextEntry sends no draftSessionId; the date-header day-note is a
    // separate path, quickAddDayNote), so Chores note mode, which writes one per click, would bypass a Chores draft. Note
    // mode is therefore refused while a Chores draft is active. Quick Entry ON as an assigner is not note mode: its chores
    // stage into the draft as usual.
    function isChoresDraftActive() {
        return isChoresCalendar() && !!window.__draftSessionId;
    }

    // Told once per page load: the refusal is silent afterwards, and a toast on every click would nag.
    var choresDraftNoNotesToldOnce = false;

    function notifyChoresDraftNoNotes() {
        if (choresDraftNoNotesToldOnce) return;
        if (typeof showToast === 'function') {
            choresDraftNoNotesToldOnce = true;
            showToast(getCulture() === 'he-IL'
                ? 'הערות אינן חלק מטיוטת תורנויות — צאו ממצב טיוטה כדי להוסיף הערה'
                : "Notes aren't part of a chores draft — leave draft mode to add a note", 'info');
        }
    }

    // Render a non-selectable, greyed hint row (used when a non-shift quick-add is disabled in shifts draft).
    function appendDraftDisabledHint() {
        if (!dropdown) return;
        var hint = document.createElement('div');
        hint.className = 'quick-entry-no-matches quick-entry-draft-disabled';
        hint.setAttribute('aria-disabled', 'true');
        hint.textContent = draftNonShiftHint();
        dropdown.appendChild(hint);
    }

    function isJustMineActive() {
        // PT-04 (M-2): either spelling of the bool is the filter being on - the toolbar link writes "True" (a C# bool), the filter
        // dialog "true" - and a longer value or another parameter that merely ends in the name is not.
        return /[?&]JustMine=true(?:&|$)/i.test(window.location.search);
    }

    // --- Hebrew normalization & fuzzy match ---

    function normalizeHebrew(str) {
        var result = '';
        for (var i = 0; i < str.length; i++) {
            result += HEBREW_FINAL_MAP[str[i]] || str[i];
        }
        return result.toLowerCase();
    }

    function fuzzyMatch(query, text) {
        if (!query) return { match: true, score: 0 };

        var normQuery = normalizeHebrew(query);
        var normText = normalizeHebrew(text);

        if (normText.startsWith(normQuery)) return { match: true, score: 100 };

        var words = normText.split(/\s+/);
        for (var w = 0; w < words.length; w++) {
            if (words[w].startsWith(normQuery)) return { match: true, score: 80 };
        }

        if (normText.indexOf(normQuery) !== -1) return { match: true, score: 60 };

        var qi = 0;
        for (var ti = 0; ti < normText.length && qi < normQuery.length; ti++) {
            if (normText[ti] === normQuery[qi]) qi++;
        }
        if (qi === normQuery.length) return { match: true, score: 40 };

        return { match: false, score: 0 };
    }

    // --- Item loading ---

    // ====================================================================================
    // 3b: per-shift eligibility (fetch-on-focus + two-tier cache + states + disambiguation)
    // All of this is INERT unless window.CalendarPageConfig.categoryEligibilityEnabled is true
    // AND the active cell is a shift-mode user-assignment cell. Flag off => legacy path untouched.
    // ====================================================================================
    var eligibleCache = {};        // "mol:shift" -> { users:[{id,name,companyName}], reason }
    var eligibleInFlight = {};     // "mol:shift" -> Promise (dedupe concurrent focus)
    var qeLiveRegion = null;       // visually-hidden aria-live status region

    function eligibleKey(mol, st) {
        var t = (window.CalendarPageConfig && window.CalendarPageConfig.activeTabId != null)
            ? window.CalendarPageConfig.activeTabId : 0;
        return mol + ':' + st + ':' + t;
    }

    function categoryEligibilityOn() {
        return !!(window.CalendarPageConfig && window.CalendarPageConfig.categoryEligibilityEnabled);
    }

    function shiftTypeIdForCell(cellData) {
        if (cellData && cellData.rowId && cellData.rowId.indexOf('shift-') === 0) {
            var n = parseInt(cellData.rowId.replace('shift-', ''), 10);
            return (!isNaN(n) && n > 0) ? n : 0;
        }
        return 0; // user-mode rows assign a shift TYPE, not a user — no per-shift user filtering
    }

    function fetchEligible(mol, st, allowFallback) {
        var key = eligibleKey(mol, st);
        if (!allowFallback && eligibleCache[key]) return Promise.resolve(eligibleCache[key]);
        if (!allowFallback && eligibleInFlight[key]) return eligibleInFlight[key];
        var t = (window.CalendarPageConfig && window.CalendarPageConfig.activeTabId != null)
            ? window.CalendarPageConfig.activeTabId : 0;
        var url = '/Api/Calendar/GetEligibleUsersForShift?moleculeId=' + mol + '&shiftTypeId=' + st
            + '&tab=' + t + (allowFallback ? '&allowFallback=true' : '');
        var p = fetch(url, { credentials: 'same-origin' })
            .then(function (r) { if (!r.ok) throw new Error('status ' + r.status); return r.json(); })
            .then(function (data) {
                if (!data.success) throw new Error('unsuccessful');
                var entry = { users: data.users || [], reason: data.reason || 'category' };
                eligibleCache[key] = entry;       // session cache (eligibility only; busy is never cached)
                delete eligibleInFlight[key];
                return entry;
            })
            .catch(function (e) { delete eligibleInFlight[key]; throw e; });
        if (!allowFallback) eligibleInFlight[key] = p;
        return p;
    }

    function qeAnnounce(msg) {
        if (!qeLiveRegion) {
            qeLiveRegion = document.createElement('div');
            qeLiveRegion.setAttribute('aria-live', 'polite');
            qeLiveRegion.setAttribute('role', 'status');
            qeLiveRegion.style.cssText = 'position:absolute;width:1px;height:1px;padding:0;margin:-1px;overflow:hidden;clip:rect(0,0,0,0);white-space:nowrap;border:0;';
            document.body.appendChild(qeLiveRegion);
        }
        qeLiveRegion.textContent = msg || '';
    }

    function qeFormatLabel(key, value) {
        return (getLocalizedLabel(key) || '').replace('{0}', value);
    }

    // Buffer Enter pressed during the load window, then replay it once the list arrives.
    function flushBufferedEnter(input) {
        if (!input || !input._bufferedEnter) return;
        input._bufferedEnter = false;
        if (activeInput !== input) return;
        var idx = selectedIndex >= 0 ? selectedIndex : 0;
        var item = filteredItems[idx];
        if (item && !item._hasHardError) {
            if (item.type === '_command') selectSlashCommand(item);
            else selectItem(item);
        }
    }

    // --- eligibility dropdown rendering (state rows are NOT role=option, so arrow-nav + Enter skip them) ---
    function appendEligState(primary, hint) {
        var row = document.createElement('div');
        row.className = 'quick-entry-no-matches quick-entry-elig-state';
        var p = document.createElement('div');
        p.textContent = primary;
        row.appendChild(p);
        if (hint) {
            var h = document.createElement('div');
            h.className = 'quick-entry-elig-hint';
            h.textContent = hint;
            row.appendChild(h);
        }
        dropdown.appendChild(row);
    }

    function appendEligAction(label, onClick) {
        var row = document.createElement('div');
        row.className = 'quick-entry-item quick-entry-elig-action';
        row.setAttribute('role', 'button');
        row.tabIndex = -1;
        row.textContent = label;
        row.addEventListener('mousedown', function (e) { e.preventDefault(); onClick(); });
        dropdown.appendChild(row);
    }

    // PF8: a non-selectable group header ("This tab" / "Other in molecule") separating the eligible rows.
    function appendEligGroupHeader(text) {
        var h = document.createElement('div');
        h.className = 'quick-entry-group-header';
        h.setAttribute('aria-hidden', 'true');
        var s = document.createElement('span');
        s.textContent = text;
        h.appendChild(s);
        dropdown.appendChild(h);
    }

    function renderEligUserOption(item) {
        var idx = filteredItems.length;
        filteredItems.push(item);
        item._hasHardError = false;

        var el = document.createElement('div');
        el.className = 'quick-entry-item quick-entry-item--two-line';
        el.setAttribute('role', 'option');
        el.id = dropdown.id + '-item-' + idx;
        el.dataset.index = idx;

        var nameSpan = document.createElement('span');
        nameSpan.className = 'quick-entry-item__name';
        nameSpan.textContent = item.text;
        el.appendChild(nameSpan);

        // Disambiguation secondary line: company now (sync), busy glyph decorated async below.
        var sub = document.createElement('span');
        sub.className = 'quick-entry-item__sub';
        sub.textContent = item.companyName || '';
        el.appendChild(sub);
        el._subEl = sub;
        item._optionEl = el;

        (function (capturedIdx) {
            el.addEventListener('mousedown', function (e) {
                e.preventDefault();
                selectedIndex = capturedIdx;
                selectItem(filteredItems[capturedIdx]);
            });
        })(idx);

        dropdown.appendChild(el);
    }

    function finishEligDropdown() {
        activeInput.setAttribute('aria-expanded', 'true');
        activeInput.setAttribute('aria-controls', dropdown.id);
        if (filteredItems.length > 0 && selectedIndex < 0) selectedIndex = 0; // top-match for Enter
        positionDropdown();
    }

    // Best-effort busy-glyph decoration of the visible eligible rows (reuses GetBusyStates vocabulary).
    function decorateEligBusy(items) {
        if (!items || items.length === 0 || !activeInput || !activeInput._cellData) return;
        var date = activeInput._cellData.date;
        var molId = window.CalendarPageConfig && window.CalendarPageConfig.moleculeId;
        if (!date || !molId) return;
        var ids = items.map(function (it) { return parseInt(it.id, 10); }).filter(function (n) { return !isNaN(n) && n > 0; });
        if (ids.length === 0) return;
        fetch('/Api/Calendar/GetBusyStates', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
            credentials: 'same-origin',
            body: JSON.stringify({ userIds: ids, date: date, moleculeId: molId, target: null })
        })
        .then(function (r) { return r.ok ? r.json() : null; })
        .then(function (json) {
            if (!json || !json.success || !json.busy) return;
            items.forEach(function (it) {
                var state = json.busy[it.id];
                if (!state || !it._optionEl) return;
                var badges = [];
                if (state.hasShift) {
                    if (state.shift && state.shift.isHome) badges.push('\u{1F3E0}');
                    else if (state.shift && state.shift.isOffline) badges.push('\u{1F4F4}');
                    else badges.push('⏱');
                }
                if (state.hasChore) badges.push('\u{1F9F9}');
                if (state.hasOnDuty) badges.push('\u{1F6E1}');
                if (state.hasVacation) badges.push('\u{1F334}');
                if (state.hasHardError) {
                    it._hasHardError = true; // excluded from Enter auto-commit (server re-validates anyway)
                    it._optionEl.classList.add('quick-entry-item--conflict');
                }
                if (badges.length && it._optionEl._subEl) {
                    it._optionEl._subEl.textContent = badges.join('') + ' ' + (it.companyName || '');
                }
            });
        })
        .catch(function (err) { console.warn('Quick-entry busy decoration failed:', err); });
    }

    // Owns the user-assignment dropdown entirely when eligibility is active. Returns nothing; always
    // renders SOMETHING (loading / no-category+button / no-eligible / no-text-match / the user rows).
    function renderEligibleDropdown(query) {
        var input = activeInput;
        if (input._eligState === 'loading') { appendEligState(getLocalizedLabel('QuickEntry_Loading'), null); finishEligDropdown(); return; }
        if (input._eligState === 'failed') { appendEligState(getLocalizedLabel('QuickEntry_LoadFailedFallback'), null); finishEligDropdown(); return; }

        var elig = input._eligible || { users: [], reason: 'category' };
        if (!elig.users || elig.users.length === 0) {
            if (elig.reason === 'noCategory') {
                appendEligState(getLocalizedLabel('QuickEntry_NoCategorySet'), getLocalizedLabel('QuickEntry_NoCategorySetHint'));
                appendEligAction(getLocalizedLabel('QuickEntry_ShowAllWorkers'), function () {
                    input._eligState = 'loading';
                    updateDropdown(input.value || '');
                    fetchEligible(window.CalendarPageConfig.moleculeId, input._eligShiftTypeId, true)
                        .then(function (entry) {
                            if (activeInput !== input) return;
                            input._eligible = entry; input._eligState = 'ready';
                            loadItems(); updateDropdown(input.value || '');
                        })
                        .catch(function () { if (activeInput === input) { input._eligState = 'failed'; updateDropdown(input.value || ''); } });
                });
            } else {
                appendEligState(getLocalizedLabel('QuickEntry_NoEligibleUsers'), getLocalizedLabel('QuickEntry_NoEligibleUsersHint'));
            }
            finishEligDropdown();
            return;
        }

        var result = filterAndGroup(query);
        var items = (result.groups.user || []).map(function (e) { return e.item; });
        if (items.length === 0) {
            appendEligState(qeFormatLabel('QuickEntry_NoTextMatch', '"' + query.trim() + '"'), null);
            finishEligDropdown();
            return;
        }
        // PF8: apply "this tab" → "other" ordering at RENDER (never baked into eligibleCache — SEL-6).
        if (window.CalendarTabPrioritization && window.CalendarTabPrioritization.isActive()) {
            var parts = window.CalendarTabPrioritization.partition(items);
            if (parts.thisTab.length) {
                appendEligGroupHeader(window.CalendarTabPrioritization.label('this'));
                for (var ti = 0; ti < parts.thisTab.length; ti++) renderEligUserOption(parts.thisTab[ti]);
            }
            if (parts.other.length) {
                appendEligGroupHeader(window.CalendarTabPrioritization.label('other'));
                for (var oi = 0; oi < parts.other.length; oi++) renderEligUserOption(parts.other[oi]);
            }
        } else {
            for (var i = 0; i < items.length; i++) renderEligUserOption(items[i]);
        }
        if (result.overflow.user > 0) {
            var more = document.createElement('div');
            more.className = 'quick-entry-overflow';
            more.textContent = (window.AppLocalizer && window.AppLocalizer.QuickEntry_MoreItems || '+{0} more...').replace('{0}', result.overflow.user);
            dropdown.appendChild(more);
        }
        finishEligDropdown();
        decorateEligBusy(items);
    }

    function loadItems() {
        allItems = [];

        // 3b: per-shift eligibility — when the active cell loaded an eligible set, the user candidates
        // come ONLY from that set (never the whole-molecule page list — no silent fallback). When the
        // flag is off, _eligActive is false and this branch is skipped entirely (legacy behavior).
        if (activeInput && activeInput._eligActive) {
            if (activeInput._eligState === 'ready' && activeInput._eligible && Array.isArray(activeInput._eligible.users)) {
                activeInput._eligible.users.forEach(function (u) {
                    allItems.push({ id: String(u.id), text: u.name, companyName: u.companyName || null,
                                    inTab: !!u.inTab, type: 'user', key: null, color: null });
                });
            }
            // not ready -> no user items yet; updateDropdown renders the loading/empty state row.
        } else {
            var assigneeSelect = document.querySelector('[data-role="assignee-select"]');
            if (!assigneeSelect) return;

            // Skip loading assignee items if the page marks them as Quick Entry-excluded
            // (e.g., Chores page — rows are users, only chore types should appear in dropdown)
            if (assigneeSelect.dataset.quickentrySkip !== 'true') {
                var itemType = assigneeSelect.dataset.itemType;

                var options = assigneeSelect.querySelectorAll('option');
                for (var i = 0; i < options.length; i++) {
                    var opt = options[i];
                    if (!opt.value) continue;
                    allItems.push({
                        id: opt.value,
                        text: opt.textContent.trim(),
                        // Company suffix disambiguates duplicate names in the area-wide on-call pool.
                        companyName: opt.dataset.company || null,
                        type: itemType === 'user' ? 'user' : 'shift',
                        key: opt.dataset.key || null,
                        color: null
                    });
                }
            }
        }

        // Load chore/duty types if their hidden selects exist (enables /chore and /duty slash commands)
        var choreOpts = document.querySelectorAll('[data-role="quickentry-choretype"] option');
        for (var c = 0; c < choreOpts.length; c++) {
            var co = choreOpts[c];
            if (!co.value) continue;
            allItems.push({
                id: co.value,
                text: co.textContent.trim(),
                type: 'chore',
                color: co.dataset.color || null
            });
        }

        var dutyOpts = document.querySelectorAll('[data-role="quickentry-dutytype"] option');
        for (var d = 0; d < dutyOpts.length; d++) {
            var dopt = dutyOpts[d];
            if (!dopt.value) continue;
            allItems.push({
                id: dopt.value,
                text: dopt.textContent.trim(),
                type: 'duty',
                icon: dopt.dataset.icon || null,
                color: dopt.dataset.color || null
            });
        }
    }

    // --- Filter & group ---

    // SEL-6/PF8: when a prioritizing tab is active, move in-tab USER items ahead of the rest so they
    // survive the per-group MAX_RESULTS_PER_GROUP cap (which otherwise truncates in server/alphabetical
    // order, starving the later partition() "This tab" split). Stable: preserves server order within the
    // in-tab and the remaining partitions; the per-group score-sort still runs afterward. Non-user items
    // keep their relative order. Applied to a fresh copy — never baked into allItems/eligibleCache
    // (allItems is rebuilt per load anyway, so ordering here has no cross-load leakage).
    function orderInTabFirst(items) {
        var inTabUsers = [], rest = [];
        for (var i = 0; i < items.length; i++) {
            var it = items[i];
            if (it.type === 'user' && it.inTab) inTabUsers.push(it); else rest.push(it);
        }
        return inTabUsers.concat(rest);
    }

    function filterAndGroup(query) {
        var groups = { shift: [], chore: [], duty: [], user: [] };
        var overflow = { shift: 0, chore: 0, duty: 0, user: 0 };
        var mode = getCurrentMode();

        var source = (window.CalendarTabPrioritization && window.CalendarTabPrioritization.isActive())
            ? orderInTabFirst(allItems) : allItems;

        for (var i = 0; i < source.length; i++) {
            var item = source[i];

            // Slash command filtering
            if (slashCommand) {
                if (slashCommand === 'home') {
                    if (item.type !== 'shift' || item.key !== 'HOME') continue;
                } else if (item.type !== slashCommand) {
                    continue;
                }
            } else if (mode === 'shift') {
                // Shift mode: only show users — except on Chores calendar where chore types are shown
                if (isChoresCalendar()) {
                    if (item.type !== 'chore') continue;
                } else {
                    if (item.type !== 'user') continue;
                }
            }

            var result = fuzzyMatch(query, item.text);
            if (!result.match) continue;

            var group = groups[item.type];
            if (!group) continue;

            if (group.length < MAX_RESULTS_PER_GROUP) {
                group.push({ item: item, score: result.score });
            } else {
                overflow[item.type]++;
            }
        }

        // Sort each group by score descending
        var keys = ['user', 'shift', 'chore', 'duty'];
        for (var k = 0; k < keys.length; k++) {
            groups[keys[k]].sort(function (a, b) { return b.score - a.score; });
        }

        return { groups: groups, overflow: overflow };
    }

    // --- Dropdown rendering ---

    function createDropdown() {
        if (dropdown) return dropdown;
        dropdown = document.createElement('div');
        dropdown.className = 'quick-entry-dropdown';
        dropdown.setAttribute('role', 'listbox');
        dropdown.id = 'qe-dropdown-' + Date.now();
        document.body.appendChild(dropdown);

        dropdown.addEventListener('mousedown', function (e) {
            e.preventDefault(); // prevent blur on input
        });

        // P0-03: a pointer that MOVES into an option other than the one it was last over is the user choosing it (Tab then commits it); a
        // jitter inside the same row is not a new choice, so it never overrides a later arrow choice. 'mousemove', not 'mouseenter' /
        // 'mouseover': Chromium also fires those when a re-render puts a row under a pointer that is merely resting there.
        dropdown.addEventListener('mousemove', function (e) {
            var option = e.target && e.target.closest ? e.target.closest('[role="option"]') : null;
            var idx = option ? parseInt(option.dataset.index, 10) : NaN;
            if (isNaN(idx) || !filteredItems[idx] || idx === pointerIndex) return;
            pointerIndex = idx;
            explicitIndex = idx;
        });
        // The pointer's mark (the :hover background) is gone once it leaves, so its choice is too; an arrow choice is not the pointer's to clear.
        dropdown.addEventListener('mouseleave', function () {
            pointerIndex = -1;
            explicitIndex = keyIndex;
        });

        return dropdown;
    }

    function clearExplicitChoice() {
        explicitIndex = -1;
        keyIndex = -1;
        pointerIndex = -1;
    }

    function removeDropdown() {
        if (dropdown) {
            dropdown.remove();
            dropdown = null;
        }
        selectedIndex = -1;
        clearExplicitChoice();
        filteredItems = [];
    }

    function positionDropdown() {
        if (!dropdown || !activeInput) return;
        var rect = activeInput.getBoundingClientRect();
        var dropHeight = dropdown.offsetHeight || 200;
        var viewportHeight = window.innerHeight;
        var spaceBelow = viewportHeight - rect.bottom - 8;
        var spaceAbove = rect.top - 8;

        var top;
        if (spaceBelow >= dropHeight || spaceBelow >= spaceAbove) {
            top = rect.bottom + 2;
        } else {
            top = rect.top - dropHeight - 2;
        }

        var left = rect.left;
        var dropWidth = dropdown.offsetWidth || 200;
        if (left + dropWidth > window.innerWidth - 8) {
            left = window.innerWidth - dropWidth - 8;
        }
        if (left < 8) left = 8;

        dropdown.style.top = top + 'px';
        dropdown.style.left = left + 'px';
    }

    function updateDropdown(query) {
        if (!activeInput) return;

        createDropdown();
        dropdown.innerHTML = '';
        filteredItems = [];
        selectedIndex = -1;
        clearExplicitChoice();

        var result = filterAndGroup(query);
        var groups = result.groups;
        var overflow = result.overflow;
        var mode = getCurrentMode();

        // 3b: per-shift eligibility owns the user-assignment dropdown (shift-mode, non-chores, no slash
        // command). State rows + the company/busy disambiguation line are rendered there.
        if (activeInput._eligActive && mode === 'shift' && !isChoresCalendar() && !slashCommand) {
            renderEligibleDropdown(query);
            return;
        }

        var groupOrder = mode === 'shift'
            ? (isChoresCalendar() ? ['chore'] : ['user'])
            : ['shift', 'chore', 'duty'];
        if (slashCommand) {
            if (slashCommand === 'home') groupOrder = ['shift'];
            else groupOrder = [slashCommand];
        }

        var totalItems = 0;
        var showHeaders = groupOrder.length > 1;

        for (var g = 0; g < groupOrder.length; g++) {
            var groupKey = groupOrder[g];
            var items = groups[groupKey];
            if (!items || items.length === 0) continue;

            if (showHeaders) {
                var header = document.createElement('div');
                header.className = 'quick-entry-group-header';
                header.setAttribute('aria-hidden', 'true');

                var iconMap = { shift: '\uD83D\uDCC5', chore: '\uD83E\uDDF9', duty: '\uD83D\uDEE1', user: '' };
                var labelMap = { shift: 'QuickEntry_ShiftsGroup', chore: 'QuickEntry_ChoresGroup', duty: 'QuickEntry_DutyGroup' };

                if (iconMap[groupKey]) {
                    var iconSpan = document.createElement('span');
                    iconSpan.textContent = iconMap[groupKey];
                    header.appendChild(iconSpan);
                }
                if (labelMap[groupKey]) {
                    var labelSpan = document.createElement('span');
                    labelSpan.textContent = getLocalizedLabel(labelMap[groupKey]);
                    header.appendChild(labelSpan);
                }
                dropdown.appendChild(header);
            }

            for (var i = 0; i < items.length; i++) {
                var entry = items[i];
                var idx = filteredItems.length;
                filteredItems.push(entry.item);

                var el = document.createElement('div');
                el.className = 'quick-entry-item';
                el.setAttribute('role', 'option');
                el.id = dropdown.id + '-item-' + idx;
                el.dataset.index = idx;

                // FX-FINAL (client minor 6): the colour is concatenated into cssText, so only a hex colour is let through (every source is
                // #RRGGBB already: the server sanitises each data-color); anything else draws no dot.
                if (entry.item.color && isHexColor(entry.item.color)) {
                    var colorDot = document.createElement('span');
                    colorDot.style.cssText = 'display:inline-block;width:10px;height:10px;border-radius:50%;background:' + entry.item.color + ';flex-shrink:0;';
                    el.appendChild(colorDot);
                }

                var textSpan = document.createElement('span');
                textSpan.textContent = entry.item.text;
                el.appendChild(textSpan);

                // Company suffix (e.g. area-wide on-call pool) disambiguates duplicate names.
                if (entry.item.companyName) {
                    var companySpan = document.createElement('span');
                    companySpan.className = 'quick-entry-item__company';
                    companySpan.textContent = ' — ' + entry.item.companyName;
                    el.appendChild(companySpan);
                }

                (function (capturedIdx) {
                    el.addEventListener('mousedown', function (e) {
                        e.preventDefault();
                        selectedIndex = capturedIdx;
                        selectItem(filteredItems[capturedIdx]);
                    });
                })(idx);

                dropdown.appendChild(el);
                totalItems++;
            }

            if (overflow[groupKey] > 0) {
                var more = document.createElement('div');
                more.className = 'quick-entry-overflow';
                more.textContent = (window.AppLocalizer?.QuickEntry_MoreItems || '+{0} more...').replace('{0}', overflow[groupKey]);
                dropdown.appendChild(more);
            }
        }

        if (query.trim().length > 0 && isChoresCalendar() && canUserAssign() &&
            activeInput._cellData && activeInput._cellData.rowId.indexOf('user-') === 0) {
            // On Chores calendar: offer creating a chore with typed text as title — but only to someone who can
            // assign (spec W5). A note-only user would get a 403 on save; their typed line is a note instead.
            var choreItem = { type: 'direct-chore', text: query.trim() };
            var choreIdx = filteredItems.length;
            filteredItems.push(choreItem);

            var choreEl = document.createElement('div');
            choreEl.className = 'quick-entry-item quick-entry-item--text-entry';
            choreEl.setAttribute('role', 'option');
            choreEl.id = dropdown.id + '-item-' + choreIdx;
            choreEl.dataset.index = choreIdx;

            var choreIcon = document.createElement('span');
            choreIcon.className = 'quick-entry-text-icon';
            choreIcon.textContent = '\uD83E\uDDF9';
            choreEl.appendChild(choreIcon);

            var choreLabel = document.createElement('span');
            choreLabel.textContent = (getLocalizedLabel('QuickEntry_CreateChore') || 'Create chore') + ': "' + query.trim() + '"';
            choreEl.appendChild(choreLabel);

            (function (capturedIdx) {
                choreEl.addEventListener('mousedown', function (e) {
                    e.preventDefault();
                    selectedIndex = capturedIdx;
                    selectItem(filteredItems[capturedIdx]);
                });
            })(choreIdx);

            dropdown.appendChild(choreEl);
            if (totalItems === 0) selectedIndex = choreIdx; // Auto-select when no chore type matches
            totalItems++;
        } else if (query.trim().length > 0 && isShiftsDraftActive() &&
            activeInput._cellData && activeInput._cellData.date &&
            (!modesOn() || isTimeOffKeywordOnPeopleRow(query, activeInput._cellData))) {
            // (SH-03: with the switch on a day note stages into the draft through the header editor / Add note, so only a time-off keyword keeps this hint.)
            // Sub-project B: day-notes are not part of a shifts draft — show a greyed hint, no actionable
            // option (direct submission is also blocked in selectItem).
            // Merge note (draft × manual-timeoff): manual time-off is likewise a non-shift quick-add that
            // performs a LIVE write, so it stays suppressed while a shifts draft is active — this branch
            // is ordered BEFORE the time-off branch below so the draft's staging contract wins.
            if (totalItems === 0) appendDraftDisabledHint();
        } else if (query.trim().length > 0 && !(modesOn() && isShiftsDraftActive()) &&
            activeInput._cellData && activeInput._cellData.rowId &&
            activeInput._cellData.rowId.indexOf('user-') === 0 &&
            activeInput._cellData.canEnterTimeOff &&
            parseTimeOffQuery(query)) {
            // Manual time-off entry — people rows only (Overview/Team/Shifts-user). Intercepts the
            // typed keyword BEFORE the day-note fallback; by-shift rows (shift-) fall through to day-note.
            var toParsed = parseTimeOffQuery(query);
            var toItem = { type: 'time-off', timeOffType: toParsed.type, label: toParsed.label,
                           text: query.trim(), date: activeInput._cellData.date };
            var toIdx = filteredItems.length;
            filteredItems.push(toItem);

            var toEl = document.createElement('div');
            toEl.className = 'quick-entry-item quick-entry-item--text-entry quick-entry-item--time-off';
            toEl.setAttribute('role', 'option');
            toEl.id = dropdown.id + '-item-' + toIdx;
            toEl.dataset.index = toIdx;

            var toIcon = document.createElement('span');
            toIcon.className = 'quick-entry-text-icon';
            toIcon.textContent = toParsed.type === 'after' ? '🌅' : (toParsed.type === 'dayat' ? '📍' : '🌴');
            toEl.appendChild(toIcon);

            var toLabelKey = toParsed.type === 'after' ? 'QuickEntry_TimeOff_After'
                : toParsed.type === 'dayat' ? 'QuickEntry_TimeOff_DayAt' : 'QuickEntry_TimeOff_Vacation';
            var toLabel = document.createElement('span');
            toLabel.textContent = getLocalizedLabel(toLabelKey) + (toParsed.label ? (': "' + toParsed.label + '"') : '');
            toEl.appendChild(toLabel);

            (function (capturedIdx) {
                toEl.addEventListener('mousedown', function (e) {
                    e.preventDefault();
                    selectedIndex = capturedIdx;
                    selectItem(filteredItems[capturedIdx]);
                });
            })(toIdx);

            dropdown.appendChild(toEl);
            selectedIndex = toIdx; // explicit keyword -> auto-select so Enter commits
        } else if (query.trim().length > 0 && isShiftsCalendar() &&
            activeInput._cellData && activeInput._cellData.date) {
            // Day-note option — Shifts calendar, ANY mode/row (shift-mode where rows are shift types, or
            // user-mode where rows are workers). NOT gated on totalItems: it appears as a separated trailing
            // option alongside any matches. Replaces the old user-mode-only "save as text" on this calendar
            // so there is exactly one note action, reachable from the default shift-mode view.
            var dnItem = { type: 'day-note', text: query.trim(), date: activeInput._cellData.date };
            var dnIdx = filteredItems.length;
            filteredItems.push(dnItem);

            var dnEl = document.createElement('div');
            dnEl.className = 'quick-entry-item quick-entry-item--text-entry quick-entry-item--day-note';
            dnEl.setAttribute('role', 'option');
            dnEl.id = dropdown.id + '-item-' + dnIdx;
            dnEl.dataset.index = dnIdx;

            var dnIcon = document.createElement('span');
            dnIcon.className = 'quick-entry-text-icon';
            dnIcon.textContent = '📝'; // 📝

            dnEl.appendChild(dnIcon);

            var dnLabel = document.createElement('span');
            dnLabel.textContent = getLocalizedLabel('QuickEntry_AddDayNote') + ': "' + query.trim() + '"';
            dnEl.appendChild(dnLabel);

            (function (capturedIdx) {
                dnEl.addEventListener('mousedown', function (e) {
                    e.preventDefault();
                    selectedIndex = capturedIdx;
                    selectItem(filteredItems[capturedIdx]);
                });
            })(dnIdx);

            dropdown.appendChild(dnEl);
            if (totalItems === 0) selectedIndex = dnIdx; // Auto-select for Enter only when nothing else matched
        } else if (totalItems === 0 && query.trim().length > 0 && getCurrentMode() === 'user' &&
            activeInput._cellData && activeInput._cellData.rowId.indexOf('user-') === 0) {
            // Show "Save as text" option for unmatched text in user-mode (legacy — non-Shifts calendars)
            var textItem = { type: 'text-entry', text: query.trim() };
            var textIdx = filteredItems.length;
            filteredItems.push(textItem);

            var textEl = document.createElement('div');
            textEl.className = 'quick-entry-item quick-entry-item--text-entry';
            textEl.setAttribute('role', 'option');
            textEl.id = dropdown.id + '-item-' + textIdx;
            textEl.dataset.index = textIdx;

            var icon = document.createElement('span');
            icon.className = 'quick-entry-text-icon';
            icon.textContent = '\u270F\uFE0F';
            textEl.appendChild(icon);

            var label = document.createElement('span');
            label.textContent = getLocalizedLabel('QuickEntry_SaveAsText') + ': "' + query.trim() + '"';
            textEl.appendChild(label);

            (function (capturedIdx) {
                textEl.addEventListener('mousedown', function (e) {
                    e.preventDefault();
                    selectedIndex = capturedIdx;
                    selectItem(filteredItems[capturedIdx]);
                });
            })(textIdx);

            dropdown.appendChild(textEl);
            selectedIndex = textIdx; // Auto-select so Enter commits immediately
        } else if (totalItems === 0) {
            var noMatch = document.createElement('div');
            noMatch.className = 'quick-entry-no-matches';
            noMatch.textContent = getLocalizedLabel('QuickEntry_NoMatches');
            dropdown.appendChild(noMatch);
        }

        activeInput.setAttribute('aria-expanded', 'true');
        activeInput.setAttribute('aria-controls', dropdown.id);
        positionDropdown();
    }

    function showSlashPalette(partial) {
        if (!activeInput) return;

        createDropdown();
        dropdown.innerHTML = '';
        filteredItems = [];
        selectedIndex = -1;
        clearExplicitChoice();

        var mode = getCurrentMode();
        var matchText = partial.substring(1).toLowerCase(); // strip leading /

        var draftBlocked = isShiftsDraftActive();
        for (var i = 0; i < SLASH_COMMANDS.length; i++) {
            var cmd = SLASH_COMMANDS[i];
            if (cmd.modes.indexOf(mode) === -1) continue;
            // Sub-project B: /chore and /duty are not part of a shifts draft — hide them from the palette.
            if (draftBlocked && (cmd.key === 'chore' || cmd.key === 'duty')) continue;
            if (matchText && cmd.key.indexOf(matchText) !== 0 && !(cmd.label && cmd.label.toLowerCase().indexOf(matchText) === 0)) continue;

            var idx = filteredItems.length;
            filteredItems.push({ _slashCmd: cmd.key, text: cmd.label || getLocalizedLabel(cmd.labelKey), type: '_command' });

            var el = document.createElement('div');
            el.className = 'quick-entry-item quick-entry-item--command';
            el.setAttribute('role', 'option');
            el.id = dropdown.id + '-item-' + idx;
            el.dataset.index = idx;

            var iconSpan = document.createElement('span');
            iconSpan.textContent = cmd.icon;
            el.appendChild(iconSpan);

            var labelSpan = document.createElement('span');
            labelSpan.textContent = cmd.label || getLocalizedLabel(cmd.labelKey);
            el.appendChild(labelSpan);

            var shortcut = document.createElement('span');
            shortcut.className = 'quick-entry-item__shortcut';
            shortcut.textContent = '/' + cmd.key;
            el.appendChild(shortcut);

            (function (capturedIdx) {
                el.addEventListener('mousedown', function (e) {
                    e.preventDefault();
                    selectSlashCommand(filteredItems[capturedIdx]);
                });
            })(idx);

            dropdown.appendChild(el);
        }

        if (filteredItems.length === 0) {
            var noMatch = document.createElement('div');
            noMatch.className = 'quick-entry-no-matches';
            noMatch.textContent = getLocalizedLabel('QuickEntry_NoMatches');
            dropdown.appendChild(noMatch);
        }

        activeInput.setAttribute('aria-expanded', 'true');
        activeInput.setAttribute('aria-controls', dropdown.id);
        positionDropdown();
    }

    function selectSlashCommand(cmdItem) {
        if (!activeInput || !cmdItem._slashCmd) return;
        slashCommand = cmdItem._slashCmd;

        // Add chip before input
        var chip = document.createElement('span');
        chip.className = 'quick-entry-chip quick-entry-chip--' + slashCommand;
        chip.textContent = cmdItem.text;
        activeInput.parentNode.insertBefore(chip, activeInput);
        activeInput._chip = chip;

        activeInput.value = '';
        activeInput.focus();
        updateDropdown('');
    }

    function moveSelection(delta) {
        if (filteredItems.length === 0) return;

        var items = dropdown ? dropdown.querySelectorAll('[role="option"]') : [];
        if (items.length === 0) return;

        // Remove current highlight
        if (selectedIndex >= 0 && items[selectedIndex]) {
            items[selectedIndex].classList.remove('quick-entry-item--active');
        }

        selectedIndex += delta;
        if (selectedIndex < 0) selectedIndex = items.length - 1;
        if (selectedIndex >= items.length) selectedIndex = 0;

        var selectedItem = items[selectedIndex];
        if (!selectedItem) return;
        keyIndex = selectedIndex;
        explicitIndex = selectedIndex;
        selectedItem.classList.add('quick-entry-item--active');
        selectedItem.scrollIntoView({ block: 'nearest' });

        activeInput.setAttribute('aria-activedescendant', selectedItem.id || '');
    }

    // --- Cell activation (click and keyboard) ---

    // The two cell-level refusals shared by the click and keyboard paths (pure checks, so their order is moot).
    // Note mode only: a Justice-highlighted cell (data-justice-hole="1", set by justice-panel.js) belongs to the
    // candidate drawer, whose own document click handler opens it for this same click. Opening the note box as
    // well would stack both. Quick Entry ON (noteOnly === false) is deliberately left as it was.
    // --past still blocks (QuickAddTextEntry rejects past dates).
    // --readonly no longer blocks: quick-entry owns its own permission tier (WriteOverviewNotes),
    // and the server enforces scope via CanReachUserForNoteAsync. The toggle itself is only visible
    // when the user has note permission (CanWriteNote on the page model), so if this runs
    // the user is already authorized to attempt writes.
    function cellBlocksInput(cell, noteOnly) {
        if (noteOnly && cell.getAttribute('data-justice-hole') === '1') return true;
        return cell.classList.contains('excel-calendar__cell--past');
    }

    // Opens the input on a cell: the shared tail of a click and of a keyboard activation. Returns whether an
    // input opened.
    function openCell(cell, noteOnly) {
        if (noteOnly && isChoresDraftActive()) {
            notifyChoresDraftNoNotes();
            return false;
        }

        if (!window.CalendarBottomSheet || typeof window.CalendarBottomSheet.extractCellData !== 'function') {
            return false;
        }

        var cellData = window.CalendarBottomSheet.extractCellData(cell);
        if (!cellData || !cellData.rowId || !cellData.date) return false;

        openInput(cell, cellData, noteOnly);
        return true;
    }

    // Keyboard twin of clicking a cell body, called by calendar-keyboard-nav.js on Enter/Space at event time.
    //   true  = Quick Entry (or Chores note mode) owns this activation — an input was opened, or the open was
    //           refused (on purpose for a blocked cell or a Chores draft; silently when extractCellData is unavailable or the
    //           cell has no rowId/date, where openCell returns false); the caller must NOT fall back to the "+" sheet.
    //   false = Quick Entry has no claim; the caller keeps its own behaviour.
    // opts.wantsSheet: the caller would otherwise open the "+" sheet. With Quick Entry off that stays the
    // meaning of Enter, so the note box is only reached on such a cell by the caller's Shift variant.
    function activateCell(cell, opts) {
        if (!cell) return false;
        var noteOnly = isChoreNoteMode();
        if (!isActive && !noteOnly) return false;
        if (!isActive && opts && opts.wantsSheet) return false;
        if (cellBlocksInput(cell, noteOnly)) return true;
        openCell(cell, noteOnly);
        return true;
    }

    // --- Cell click handler ---

    function handleCellClick(e) {
        var noteOnly = isChoreNoteMode();
        if (!isActive && !noteOnly) return;

        // A click inside the cell whose note box is already open (e.g. to place the caret) must not re-open it:
        // openInput() would discard the text typed so far.
        if (activeInput && activeInput._noteMode && activeCell && activeCell.contains(e.target)) return;

        var cell = e.target.closest('.excel-calendar__cell');
        if (!cell) return;

        if (cellBlocksInput(cell, noteOnly)) return;

        // Don't intercept clicks on existing assignments or buttons.
        // The trainee picker is a runtime-injected <select> inserted as a sibling of the chip,
        // still inside .excel-calendar__cell — it matches none of the other guards, so name it
        // explicitly (plus a defensive bare `select`) or Quick Entry swallows its clicks (Bug 2).
        if (e.target.closest('.excel-calendar__assignment') ||
            e.target.closest('.excel-calendar__add-btn') ||
            e.target.closest('.excel-calendar__trainee-picker') ||
            e.target.closest('.fill-handle') ||
            e.target.closest('button') ||
            e.target.closest('a') ||
            e.target.closest('select')) {
            return;
        }

        e.preventDefault();
        e.stopPropagation();

        openCell(cell, noteOnly);
    }

    // --- Input lifecycle ---

    // UI-03a (refresh survival, switch on only): the open input registers with window.CalendarEditGuard (calendar-annotations.js,
    // looked up at call time). While it is dirty (a non-empty value) or composing, in-place grid refreshes and reload fallbacks are
    // deferred and replayed after it closes, so a live update no longer takes the typed text with it. It registers no saveIfDirty:
    // Quick Entry text is never saved on navigation and never raises the unload warning, as today. With the switch off, or
    // without the guard, nothing is registered and Quick Entry behaves exactly as before.
    function registerWithEditGuard(input) {
        if (!modesOn()) return;
        var guard = window.CalendarEditGuard;
        if (!guard || typeof guard.register !== 'function') return;
        input._editGuardEntry = {
            name: 'quickEntry',
            isDirty: function () { return (input.value || '') !== ''; },
            isComposing: function () { return isComposing && activeInput === input; }
        };
        guard.register(input._editGuardEntry);
    }

    function unregisterFromEditGuard(input) {
        var entry = input && input._editGuardEntry;
        if (!entry) return;
        input._editGuardEntry = null;
        var guard = window.CalendarEditGuard;
        if (guard && typeof guard.unregister === 'function') guard.unregister(entry);
    }

    function openInput(cell, cellData, noteOnly) {
        closeInput();
        activeCell = cell;
        cell.classList.add('quick-entry-active');

        var input = document.createElement('input');
        input.type = 'text';
        input.className = 'quick-entry-input';
        input.dir = 'auto';
        input.autocomplete = 'off';
        input.setAttribute('role', 'combobox');
        input.setAttribute('aria-expanded', 'false');
        input.setAttribute('aria-haspopup', 'listbox');
        input.setAttribute('aria-autocomplete', 'list');
        input.placeholder = '';

        cell.appendChild(input);
        input.focus();
        activeInput = input;
        registerWithEditGuard(input);
        input._keyboardNavInitialized = true; // Prevent keyboard-nav.js from hijacking space key

        input._cellData = cellData;

        if (noteOnly) {
            // Plain text box: no eligibility fetch, no suggestion dropdown, no slash palette.
            input._noteMode = true;
            input.setAttribute('role', 'textbox');
            input.removeAttribute('aria-expanded');
            input.removeAttribute('aria-haspopup');
            input.removeAttribute('aria-autocomplete');
            input.maxLength = 200;                       // QuickAddTextEntry rejects longer text
            input.placeholder = getLocalizedLabel('QuickEntry_NotePlaceholder');
            input.setAttribute('aria-label', input.placeholder);
            input.addEventListener('keydown', handleKeydown);
            input.addEventListener('compositionstart', function () { isComposing = true; });
            input.addEventListener('compositionend', function () { isComposing = false; });
            input.addEventListener('blur', handleBlur);
            return;
        }

        // 3b: per-shift eligibility fetch-on-focus. Only when the per-company flag is on AND this is a
        // shift-mode user-assignment cell. Otherwise _eligActive stays false and the legacy path runs.
        input._eligActive = false;
        input._eligState = 'idle';
        input._eligShiftTypeId = 0;
        var eligStId = shiftTypeIdForCell(cellData);
        // Tab prioritization (PF8) must group "this tab"/"other" in quick-entry too — the eligible path is
        // what carries the server inTab flags + grouping. Activate it whenever a prioritizing tab is active,
        // not only when the category-eligibility flag is on (E2E BUG #3). No prioritizing tab → legacy path.
        var _tabPrioActive = window.CalendarTabPrioritization && window.CalendarTabPrioritization.isActive();
        if ((categoryEligibilityOn() || _tabPrioActive) && getCurrentMode() === 'shift' && !isChoresCalendar()
            && eligStId > 0 && window.CalendarPageConfig && window.CalendarPageConfig.moleculeId > 0) {
            input._eligActive = true;
            input._eligState = 'loading';
            input._eligShiftTypeId = eligStId;
            input.setAttribute('aria-busy', 'true');
            qeAnnounce(getLocalizedLabel('QuickEntry_Loading'));
            var eligMolId = window.CalendarPageConfig.moleculeId;
            fetchEligible(eligMolId, eligStId, false)
                .then(function (entry) {
                    if (activeInput !== input) return; // focus moved during the fetch
                    input._eligible = entry;
                    input._eligState = 'ready';
                    input.removeAttribute('aria-busy');
                    qeAnnounce(qeFormatLabel('QuickEntry_ResultsAvailable', entry.users.length));
                    loadItems();
                    updateDropdown(input.value || '');
                    flushBufferedEnter(input);
                })
                .catch(function () {
                    if (activeInput !== input) return;
                    input._eligState = 'failed';
                    input.removeAttribute('aria-busy');
                    qeAnnounce(getLocalizedLabel('QuickEntry_LoadFailedFallback'));
                    updateDropdown(input.value || '');
                });
        }

        if (allItems.length === 0) loadItems();

        input.addEventListener('input', handleInput);
        input.addEventListener('keydown', handleKeydown);
        input.addEventListener('compositionstart', function () { isComposing = true; });
        input.addEventListener('compositionend', function () {
            isComposing = false;
            handleInput();
        });
        input.addEventListener('blur', handleBlur);

        scrollHandler = function () { positionDropdown(); };
        window.addEventListener('scroll', scrollHandler, true);

        updateDropdown('');
    }

    function closeInput() {
        dismissPrompt(false);
        dayNoteOpening = false;

        if (scrollHandler) {
            window.removeEventListener('scroll', scrollHandler, true);
            scrollHandler = null;
        }

        if (activeInput) {
            unregisterFromEditGuard(activeInput);
            if (activeInput._chip) {
                activeInput._chip.remove();
                activeInput._chip = null;
            }
            activeInput.removeEventListener('input', handleInput);
            activeInput.removeEventListener('keydown', handleKeydown);
            activeInput.removeEventListener('blur', handleBlur);
            activeInput.remove();
            activeInput = null;
        }

        removeDropdown();

        if (activeCell) {
            activeCell.classList.remove('quick-entry-active');
            activeCell = null;
        }

        selectedIndex = -1;
        clearExplicitChoice();
        slashCommand = null;
        choreTypeForTitle = null;
    }

    // --- Input events ---

    function handleInput() {
        if (isComposing) return;
        if (!activeInput) return;
        if (activeInput._noteMode) return;   // note mode has no suggestions to filter

        savedInputState = saveInputState();
        var value = activeInput.value;

        if (choreTypeForTitle) {
            // In chore title mode, no dropdown needed
            removeDropdown();
            return;
        }

        // Slash palette is only available to users with assign grants (data-can-assign="true").
        // Note-only tier (grant 110) types `/` as literal text — the dropdown never opens.
        // A duty row (On-Call) takes people only, so no command palette there (P0-02).
        if (value.startsWith('/') && !slashCommand && canUserAssign() && !isDutyRowCell(activeInput._cellData)) {
            showSlashPalette(value);
            return;
        }

        updateDropdown(value);
    }

    function handleKeydown(e) {
        if (isComposing) {
            if (e.key === 'Tab') e.preventDefault();
            return;
        }

        // A held key auto-repeats into whatever is focused. The Enter that OPENED this input (keyboard-nav, or the user
        // holding Enter) must never also confirm a suggestion/note, so ignore the repeats; a deliberate commit is a fresh keydown.
        if (e.key === 'Enter' && e.repeat) { e.preventDefault(); return; }

        // PT-09 (R165): with the annotation switch on, an EMPTY input is a cursor - the arrows move to the neighbouring cell and open
        // its input there. Before the note-box and prompt branches: the Chores note box follows the same rule, and arrowIntent itself
        // keeps the keys of an inline prompt, a slash-command chip, typed text and an IME composition.
        var arrowDir = arrowIntent(e, arrowState(e));
        if (arrowDir) {
            e.preventDefault();
            moveToNeighbour(activeCell, arrowDir);      // false at the edge of the grid: the empty input stays where it is
            return;
        }

        if (activeInput && activeInput._noteMode) {
            if (e.key === 'Enter') {
                e.preventDefault();
                var savedNoteCell = activeCell;
                commitNote();   // closeInput() runs inside, before the POST: focus is on BODY until it is put back
                if (savedNoteCell) savedNoteCell.focus({ preventScroll: true });
            } else if (e.key === 'Escape') {
                e.preventDefault();
                var noteCell = activeCell;
                closeInput();
                if (noteCell) noteCell.focus();
            }
            return;
        }

        // If inline prompt is active, handle Enter/Esc for it
        if (promptResolve) {
            if (e.key === 'Enter') {
                e.preventDefault();
                dismissPrompt(true);
                return;
            }
            if (e.key === 'Escape') {
                e.preventDefault();
                dismissPrompt(false);
                return;
            }
            // Allow typing (space, letters, etc.) to pass through to the input;
            // only block navigation keys that could cause unintended side effects
            if (e.key === 'Tab') {
                e.preventDefault();
            }
            return;
        }

        switch (e.key) {
            case 'ArrowDown':
                e.preventDefault();
                moveSelection(1);
                break;
            case 'ArrowUp':
                e.preventDefault();
                moveSelection(-1);
                break;
            case 'Enter':
                e.preventDefault();
                var enterCell = activeCell;
                if (choreTypeForTitle) {
                    commitChoreTitle();
                } else if (activeInput && activeInput._eligActive && activeInput._eligState === 'loading') {
                    // 3b: buffer Enter during the eligibility load window; flushBufferedEnter replays it
                    // once the list arrives, so a fast typist never commits against a stale/empty list.
                    activeInput._bufferedEnter = true;
                } else {
                    // Excel-like confirm: if the user typed but never arrowed to a specific
                    // row, commit the TOP match (index 0) instead of doing nothing. This lets
                    // the user type a name and press Enter to assign, without clicking the row.
                    // filteredItems only ever holds selectable rows (the "no matches"
                    // placeholder is never pushed), so a non-empty list = a valid target.
                    var enterIdx = selectedIndex >= 0 ? selectedIndex : 0;
                    var item = filteredItems[enterIdx];
                    if (item) {
                        if (item._hasHardError) {
                            // 3b: never auto-commit a hard-conflicted user on Enter — require an explicit click.
                        } else if (item.type === '_command') {
                            selectSlashCommand(item);
                        } else {
                            selectItem(item);
                        }
                    }
                }
                // Paths that close the input synchronously (commitChoreTitle, the direct-chore item) leave focus on BODY before the
                // POST resolves; put it back on the cell so the refresh's own focus-restore (calendar-inline-edit.js) can carry it
                // across the grid swap, as Esc already does.
                if (enterCell && !activeInput && document.body.contains(enterCell)) enterCell.focus({ preventScroll: true });
                break;
            case 'Tab':
                e.preventDefault();
                if (choreTypeForTitle) {
                    commitChoreTitle();
                } else if (explicitIndex >= 0 && filteredItems[explicitIndex]) {
                    // Only an item the user chose (arrow keys / pointer) is committed. An auto-selected default is not: Tab means "next
                    // cell", and committing the fallback silently wrote a calendar-wide day note (DEF-B5b). Enter still commits it.
                    var tabItem = filteredItems[explicitIndex];
                    if (tabItem.type === '_command') {
                        selectSlashCommand(tabItem);
                    } else {
                        selectItem(tabItem, e.shiftKey ? 'prev' : true);     // M-2: Shift+Tab commits it too, then goes BACKWARD
                    }
                } else {
                    advanceToNextCell(null, e.shiftKey);
                }
                break;
            case 'Escape':
                e.preventDefault();
                if (slashCommand && !choreTypeForTitle) {
                    // Clear slash command filter
                    if (activeInput._chip) {
                        activeInput._chip.remove();
                        activeInput._chip = null;
                    }
                    slashCommand = null;
                    activeInput.value = '';
                    updateDropdown('');
                } else {
                    var cellToFocus = activeCell;
                    closeInput();
                    if (cellToFocus) cellToFocus.focus();
                }
                break;
        }
    }

    function handleBlur() {
        setTimeout(function () {
            if (dropdown && dropdown.contains(document.activeElement)) return;
            if (activeInput && document.activeElement === activeInput) return;
            if (promptElement) return; // don't close during prompt
            closeInput();
        }, 200);
    }

    // --- Item selection ---

    // advance: falsy = stay; true = commit, then Tab's next cell; 'prev' = commit, then Shift+Tab's previous cell (M-2).
    function selectItem(item, advance) {
        if (!activeInput || !activeCell) return;

        // Sub-project B: in shifts draft mode, non-shift quick-adds are disabled. Guard direct submission
        // (Enter on an auto-selected item) — no-op with a hint. Shift/user/HOME assignments still stage.
        // SH-03: with the switch on a day note is the header editor / Add note, which stage into the draft (UI-06): not refused.
        if (isShiftsDraftActive() && item &&
            (item.type === 'chore' || item.type === 'direct-chore' || item.type === 'duty'
             || (item.type === 'day-note' && !modesOn()) || item.type === 'text-entry')) {
            if (window.showToast) window.showToast(draftNonShiftHint(), 'info');
            closeInput();
            return;
        }

        var cellData = activeInput._cellData;
        var rowId = cellData.rowId;
        var date = cellData.date;

        // On-Call duty rows (P0-02, DEF-B1): the row is a duty TYPE, so the only thing that can be picked is a person. Any other item
        // (a duty type, a chore, a typed note...) must never reach quickAddOnDuty - its id would be sent as the assignee (BV-04b assigned
        // user 1 as the Hakam). Refuse with a hint; no request is sent.
        if (isDutyRowCell(cellData) && (!item || item.type !== 'user')) {
            closeInput();
            if (window.showToast) window.showToast(getLocalizedLabel('QuickEntry_DutyRowPeopleOnly'), 'info');
            return;
        }

        var qeConfirm = function (warningsOrMessage) {
            if (window.FeedbackModal && typeof window.FeedbackModal.confirm === 'function') {
                var opts = Array.isArray(warningsOrMessage)
                    ? { warnings: warningsOrMessage }
                    : { message: typeof warningsOrMessage === 'string' ? warningsOrMessage : '' };
                return window.FeedbackModal.confirm('warning', opts);
            }
            // Fallback to inline prompt if feedback-modal.js failed to load
            var msg = typeof warningsOrMessage === 'string'
                ? warningsOrMessage
                : (Array.isArray(warningsOrMessage)
                    ? warningsOrMessage.map(function (w) { return w.message || w.key || ''; }).join('\n')
                    : '');
            return new Promise(function (resolve) {
                showInlinePrompt(msg, resolve);
            });
        };

        if (item.type === 'chore') {
            choreTypeForTitle = item;
            enterChoreTitle();
            return;
        }

        if (item.type === 'direct-chore') {
            // Direct chore creation — typed text becomes the chore title
            if (rowId.indexOf('user-') === 0) {
                var dcUserId = parseInt(rowId.replace('user-', ''), 10);
                var currentCellDC = activeCell;
                var doAdvanceDC = !!advance;
                // Use the page's chore type filter if one is selected
                var ctFilter = document.getElementById('choreTypeSelect');
                var dcChoreTypeId = (ctFilter && ctFilter.value) ? parseInt(ctFilter.value, 10) : null;
                closeInput();
                var dcPromise = window.quickAddChore(date, dcUserId, item.text, dcChoreTypeId, qeConfirm);
                if (dcPromise && typeof dcPromise.then === 'function') {
                    dcPromise.then(function () {
                        if (doAdvanceDC) advanceToNextCell(currentCellDC, advance === 'prev');
                    });
                } else {
                    if (doAdvanceDC) advanceToNextCell(currentCellDC, advance === 'prev');
                }
            } else {
                closeInput();
            }
            return;
        }

        if (item.type === 'text-entry') {
            // Text entry — only supported in user-mode (rowId = "user-{id}")
            if (rowId.indexOf('user-') === 0) {
                var textUserId = parseInt(rowId.replace('user-', ''), 10);
                var currentCellTE = activeCell;
                var doAdvanceTE = !!advance;
                var tePromise = window.quickAddTextEntry(date, textUserId, item.text);
                if (tePromise && typeof tePromise.then === 'function') {
                    tePromise.then(function () {
                        closeInput();
                        if (doAdvanceTE) advanceToNextCell(currentCellTE, advance === 'prev');
                    });
                } else {
                    closeInput();
                    if (doAdvanceTE) advanceToNextCell(currentCellTE, advance === 'prev');
                }
            } else {
                closeInput();
            }
            return;
        }

        if (item.type === 'day-note') {
            // SH-03: switch on - the header editor / Add note, never a legacy (type A) day note.
            if (modesOn()) {
                openDayNoteAnnotation(item, date);
                return;
            }
            // Day-scoped note — attaches to the DATE (company-wide), not a user. Works in any mode/row.
            var currentCellDN = activeCell;
            var doAdvanceDN = !!advance;
            var dnPromise = window.quickAddDayNote(date, item.text);
            if (dnPromise && typeof dnPromise.then === 'function') {
                dnPromise.then(function () {
                    closeInput();
                    if (doAdvanceDN) advanceToNextCell(currentCellDN, advance === 'prev');
                });
            } else {
                closeInput();
                if (doAdvanceDN) advanceToNextCell(currentCellDN, advance === 'prev');
            }
            return;
        }

        if (item.type === 'time-off') {
            // Manual time-off — creates an approved TimeOffRequest for the user on that day.
            var toUserId = parseInt(rowId.replace('user-', ''), 10);
            var currentCellTO = activeCell;
            var doAdvanceTO = !!advance;
            var toPromise = window.quickAddTimeOff(date, toUserId, item.timeOffType, item.label);
            if (toPromise && typeof toPromise.then === 'function') {
                toPromise.then(function () {
                    closeInput();
                    if (doAdvanceTO) advanceToNextCell(currentCellTO, advance === 'prev');
                });
            } else {
                closeInput();
                if (doAdvanceTO) advanceToNextCell(currentCellTO, advance === 'prev');
            }
            return;
        }

        // Capture cell reference before async work
        var currentCell = activeCell;
        var doAdvance = !!advance;

        var promise;
        // On-Call By-Duty calendar: the ROW is a duty type and the picked item is the assignee. Route by row
        // identity (the `dutytype-` prefix): otherwise the pick would fall through to quickAddShift
        // (NaN/duty-id args → failed assign, and previously an NRE at Table:818). The guard at the top of
        // selectItem guarantees the item is a user here (the on-call assignee <select> is data-item-type="user").
        if (rowId.indexOf('dutytype-') === 0) {
            var qeDutyTypeValue = rowId.substring('dutytype-'.length);
            promise = window.quickAddOnDuty(date, parseInt(item.id, 10), parseInt(qeDutyTypeValue, 10), undefined, qeConfirm);
        } else if (item.type === 'user') {
            // Shifts By-Shift: row is a ShiftType (shift-{id}), the pick is the assignee.
            if (window.CalendarTabPrioritization) window.CalendarTabPrioritization.maybeWarnOffTab(item);
            var shiftTypeId = rowId.replace('shift-', '');
            promise = window.quickAddShift(parseInt(shiftTypeId, 10), date, parseInt(item.id, 10), qeConfirm);
        } else if (item.type === 'shift') {
            var userId = rowId.replace('user-', '');
            promise = window.quickAddShift(parseInt(item.id, 10), date, parseInt(userId, 10), qeConfirm);
        } else if (item.type === 'duty') {
            var dutyUserId = rowId.replace('user-', '');
            // Phase 2d: quickAddOnDuty signature now takes moleculeId before confirmHandler.
            // Quick-entry has no molecule context; pass undefined so server falls back to
            // assignee-company resolution.
            promise = window.quickAddOnDuty(date, parseInt(dutyUserId, 10), parseInt(item.id, 10), undefined, qeConfirm);
        }

        if (promise && typeof promise.then === 'function') {
            promise.then(function () {
                closeInput();
                if (doAdvance) advanceToNextCell(currentCell, advance === 'prev');
            });
        } else {
            closeInput();
            if (doAdvance) advanceToNextCell(currentCell, advance === 'prev');
        }
    }

    // --- Chore title entry ---

    function enterChoreTitle() {
        if (!activeInput || !choreTypeForTitle) return;

        // Remove any existing chip from slash command
        if (activeInput._chip) {
            activeInput._chip.remove();
            activeInput._chip = null;
        }

        removeDropdown();
        slashCommand = null;

        // Add chore type chip
        var chip = document.createElement('span');
        chip.className = 'quick-entry-chip quick-entry-chip--chore';
        if (choreTypeForTitle.color) {
            chip.style.background = choreTypeForTitle.color;
            // FX-FINAL (client minor 6): with the annotation switch on the text colour follows the luminance of the type colour (a light
            // colour keeps readable text); with it off the chip keeps the white text it always had.
            chip.style.color = modesOn() ? readableTextOn(choreTypeForTitle.color) : '#fff';
        }
        chip.textContent = choreTypeForTitle.text;
        activeInput.parentNode.insertBefore(chip, activeInput);
        activeInput._chip = chip;

        activeInput.value = '';
        activeInput.placeholder = getLocalizedLabel('QuickEntry_TitlePlaceholder');
        activeInput.focus();
    }

    function commitChoreTitle() {
        if (!activeInput || !choreTypeForTitle || !activeCell) return;

        var title = activeInput.value.trim();
        if (!title) {
            // The server requires a title for a typed chore (QuickAddChore_TitleRequired). Rather than
            // silently discarding the chosen chore type on an empty-Enter, keep the editor open and hint
            // that a title is needed — the user can type one, or press Esc to abort.
            if (window.showToast) {
                var titleHint = getCulture() === 'he-IL'
                    ? 'יש להזין כותרת למטלה' : 'Enter a title for the chore';
                window.showToast(titleHint, 'info');
            }
            activeInput.focus();
            return;
        }

        var cellData = activeInput._cellData;
        var rowId = cellData.rowId;
        var date = cellData.date;
        var userId = rowId.replace('user-', '');
        var choreTypeId = choreTypeForTitle.id;

        var qeConfirm = function (warningsOrMessage) {
            if (window.FeedbackModal && typeof window.FeedbackModal.confirm === 'function') {
                var opts = Array.isArray(warningsOrMessage)
                    ? { warnings: warningsOrMessage }
                    : { message: typeof warningsOrMessage === 'string' ? warningsOrMessage : '' };
                return window.FeedbackModal.confirm('warning', opts);
            }
            // Fallback to inline prompt if feedback-modal.js failed to load
            var msg = typeof warningsOrMessage === 'string'
                ? warningsOrMessage
                : (Array.isArray(warningsOrMessage)
                    ? warningsOrMessage.map(function (w) { return w.message || w.key || ''; }).join('\n')
                    : '');
            return new Promise(function (resolve) {
                showInlinePrompt(msg, resolve);
            });
        };

        choreTypeForTitle = null;
        window.quickAddChore(date, parseInt(userId, 10), title, parseInt(choreTypeId, 10), qeConfirm);
        closeInput();
    }

    // --- Inline prompt (replaces native confirm) ---

    function showInlinePrompt(msg, resolve) {
        dismissPrompt(false);

        promptResolve = resolve;

        promptElement = document.createElement('div');
        promptElement.className = 'quick-entry-prompt';
        promptElement.setAttribute('role', 'alert');

        var msgEl = document.createElement('div');
        msgEl.textContent = msg;
        promptElement.appendChild(msgEl);

        var hintEl = document.createElement('div');
        hintEl.style.cssText = 'margin-top:4px;font-size:0.6875rem;opacity:0.8;';
        hintEl.textContent = getLocalizedLabel('QuickEntry_EnterYesEscNo');
        promptElement.appendChild(hintEl);

        document.body.appendChild(promptElement);

        // Position near the input
        if (activeInput) {
            var rect = activeInput.getBoundingClientRect();
            promptElement.style.top = (rect.bottom + 4) + 'px';
            promptElement.style.left = rect.left + 'px';
        }

        promptTimer = setTimeout(function () {
            dismissPrompt(false);
        }, 10000);

        if (activeInput) activeInput.focus();
    }

    function dismissPrompt(result) {
        if (promptTimer) {
            clearTimeout(promptTimer);
            promptTimer = null;
        }
        if (promptElement) {
            promptElement.remove();
            promptElement = null;
        }
        if (promptResolve) {
            var fn = promptResolve;
            promptResolve = null;
            fn(result);
        }
    }

    // --- Cell advancement ---

    function advanceToNextCell(fromCell, backwards) {
        var cell = fromCell || activeCell;
        if (!cell) return;

        var row = cell.closest('tr');
        if (!row) return;

        var cells = row.querySelectorAll('.excel-calendar__cell');
        var currentIdx = -1;
        for (var i = 0; i < cells.length; i++) {
            if (cells[i] === cell) { currentIdx = i; break; }
        }

        if (currentIdx === -1) return;

        // M-2: Shift+Tab (backwards) is the same walk the other way round.
        var step = backwards ? -1 : 1;

        // Try the next (Shift+Tab: the previous) cell in the same row
        var nextIdx = currentIdx + step;
        if (nextIdx >= 0 && nextIdx < cells.length) {
            var nextCell = cells[nextIdx];
            if (!nextCell.classList.contains('excel-calendar__cell--readonly') &&
                !nextCell.classList.contains('excel-calendar__cell--past')) {
                var cellData = window.CalendarBottomSheet.extractCellData(nextCell);
                if (cellData && cellData.rowId && cellData.date) {
                    openInput(nextCell, cellData);
                    return;
                }
            }
        }

        // Try the first cell of the next row (Shift+Tab: the last cell of the previous row). M-2: a row that is not displayed (a
        // collapsed group, the filter, the lazy window) is skipped - an input opened in it could not be seen or typed into.
        var nextRow = backwards ? row.previousElementSibling : row.nextElementSibling;
        while (nextRow) {
            if (isLandingRow(nextRow)) {
                var nextRowCells = nextRow.querySelectorAll('.excel-calendar__cell');
                for (var j = backwards ? nextRowCells.length - 1 : 0; j >= 0 && j < nextRowCells.length; j += step) {
                    var candidate = nextRowCells[j];
                    if (!candidate.classList.contains('excel-calendar__cell--readonly') &&
                        !candidate.classList.contains('excel-calendar__cell--past')) {
                        var nextCellData = window.CalendarBottomSheet.extractCellData(candidate);
                        if (nextCellData && nextCellData.rowId && nextCellData.date) {
                            openInput(candidate, nextCellData);
                            return;
                        }
                    }
                }
            }
            nextRow = backwards ? nextRow.previousElementSibling : nextRow.nextElementSibling;
        }

        // Nothing found, just close
        closeInput();
    }

    // --- Excel-like arrows (PT-09, owner ruling R165; switch on only) ---
    //
    // While the input is EMPTY an arrow key moves to the neighbouring cell and opens its input there, with Tab's skip rules: Up / Down =
    // the same date in the previous / next visible row, Left / Right = Tab / Shift+Tab (the later / earlier date; mirrored in a
    // right-to-left page, because the later date is on the left there). Typed text keeps its arrows (Up / Down = the suggestion list,
    // Left / Right = the caret). The shared truth table is tests/js/helpers/arrow_rule_cases.js.

    /**
     * What an arrow key pressed in the input means: 'next' | 'prev' | 'up' | 'down' (move there) or null (the key is the input's own).
     *   st = { modesOn, empty, composing, chip, prompt, rtl }
     *   modesOn    the annotation switch is on (<html data-calendar-modes="on">); off = today's keys, always null
     *   empty      the input holds ''        chip   a slash-command / chore-type chip stands before it: it counts as TYPED
     *   composing  an IME composition is open (the event's own isComposing / keyCode 229 count too)
     *   prompt     the inline Enter-yes / Esc-no prompt is showing
     *   rtl        the grid is right-to-left (only read for Left / Right)
     * Never with Alt (the period shortcut), Ctrl / Meta (word / line jumps) or Shift (selection) held.
     */
    function arrowIntent(e, st) {
        if (!e || !st || !st.modesOn) return null;
        var key = e.key;
        if (key !== 'ArrowUp' && key !== 'ArrowDown' && key !== 'ArrowLeft' && key !== 'ArrowRight') return null;
        if (!st.empty || st.chip || st.prompt) return null;
        if (st.composing || e.isComposing || e.keyCode === 229) return null;
        if (e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return null;
        if (key === 'ArrowDown') return 'down';
        if (key === 'ArrowUp') return 'up';
        var later = st.rtl ? key === 'ArrowLeft' : key === 'ArrowRight';
        return later ? 'next' : 'prev';
    }

    // The direction of the grid around `cell` (computed style; the page's dir attribute when the style says nothing).
    function isRtlAround(cell) {
        var grid = cell && typeof cell.closest === 'function' ? cell.closest('.excel-calendar') : null;
        var node = grid || cell || document.documentElement;
        var dir = typeof window.getComputedStyle === 'function' ? window.getComputedStyle(node).direction : '';
        return dir === 'rtl' || (!dir && (document.documentElement.getAttribute('dir') || '').toLowerCase() === 'rtl');
    }

    // What arrowIntent asks about the open input. The direction is read only for the horizontal keys.
    function arrowState(e) {
        var horizontal = e.key === 'ArrowLeft' || e.key === 'ArrowRight';
        return {
            modesOn: modesOn(),
            empty: !!activeInput && (activeInput.value || '') === '',
            composing: isComposing,
            chip: !!activeInput && (!!activeInput._chip || !!slashCommand || !!choreTypeForTitle),
            prompt: !!promptResolve,
            rtl: horizontal ? isRtlAround(activeCell) : false
        };
    }

    // A row to land on: not a group header, and rendered - not hidden by the row-visibility rule (calendar-lazy-rows.js: a collapsed
    // group, the filter, a row the lazy loader has not reached; every one of them is an inline display: none). The loader's class
    // calendar-lazy-hidden is NOT asked: while a search is active the lazy window is lifted, the rows are displayed and keep the class.
    function isLandingRow(tr) {
        if (tr.classList.contains('excel-calendar__group-header')) return false;
        if (tr.hidden) return false;
        if (tr.style && tr.style.display === 'none') return false;
        return tr.offsetParent !== null;          // null = not rendered; undefined (a DOM without layout) = taken as rendered
    }

    // The cell data Quick Entry would open `cell` with, or null when `cell` is not one to land on. Tab's rule: not a past or a read-only
    // cell, and one with cell data (the weekly-total cell has no date). The Chores note box takes the click path's rule instead
    // (cellBlocksInput): a note may be written on a read-only cell, which is exactly what a note-only user has.
    function landingData(cell, noteOnly) {
        if (noteOnly) {
            if (cellBlocksInput(cell, true)) return null;
        } else if (cell.classList.contains('excel-calendar__cell--readonly') || cell.classList.contains('excel-calendar__cell--past')) {
            return null;
        }
        if (!window.CalendarBottomSheet || typeof window.CalendarBottomSheet.extractCellData !== 'function') return null;
        var data = window.CalendarBottomSheet.extractCellData(cell);
        return data && data.rowId && data.date ? data : null;
    }

    // The cell an arrow leads to: { cell, data } or null (the edge of the grid). Tab's mover in both directions, but a cell that is not
    // one to land on is skipped WITHIN the row too (Tab jumps to the next row there), and rows that are not rendered are skipped.
    function findNeighbour(fromCell, dir, noteOnly) {
        var fromRow = fromCell.closest('tr');
        var table = fromRow ? fromRow.closest('table') : null;
        if (!table) return null;
        var all = table.querySelectorAll('tbody tr[data-row-id]');
        var rows = [];
        for (var i = 0; i < all.length; i++) {
            if (all[i] === fromRow || isLandingRow(all[i])) rows.push(all[i]);
        }
        var r = rows.indexOf(fromRow);
        if (r === -1) return null;

        var data, cells, k;
        if (dir === 'up' || dir === 'down') {
            var date = fromCell.getAttribute('data-date');
            var vertical = dir === 'down' ? 1 : -1;
            for (var v = r + vertical; v >= 0 && v < rows.length; v += vertical) {
                cells = rows[v].querySelectorAll('.excel-calendar__cell');
                for (k = 0; k < cells.length; k++) {
                    if (cells[k].getAttribute('data-date') !== date) continue;
                    data = landingData(cells[k], noteOnly);
                    if (data) return { cell: cells[k], data: data };
                }
            }
            return null;
        }

        var step = dir === 'next' ? 1 : -1;
        for (var h = r; h >= 0 && h < rows.length; h += step) {
            cells = rows[h].querySelectorAll('.excel-calendar__cell');
            if (h === r) {
                k = -1;
                for (var c = 0; c < cells.length; c++) { if (cells[c] === fromCell) { k = c; break; } }
                if (k === -1) return null;
                k += step;
            } else {
                k = step > 0 ? 0 : cells.length - 1;
            }
            for (; k >= 0 && k < cells.length; k += step) {
                data = landingData(cells[k], noteOnly);
                if (data) return { cell: cells[k], data: data };
            }
        }
        return null;
    }

    // Opens the input on the neighbour of `fromCell` in `dir`, in the same kind of box (the Chores note box stays a note box).
    // Returns whether it moved: false at the edge of the grid, where the empty input stays open.
    function moveToNeighbour(fromCell, dir) {
        var cell = fromCell || activeCell;
        if (!cell) return false;
        var noteOnly = !!(activeInput && activeInput._noteMode);
        if (noteOnly && isChoresDraftActive()) return false;
        var target = findNeighbour(cell, dir, noteOnly);
        if (!target) return false;
        openInput(target.cell, target.data, noteOnly);
        return true;
    }

    // --- First-use tooltip ---

    function showFirstUseTooltip() {
        if (tooltipCount >= TOOLTIP_MAX_SHOWS) return;

        var btn = document.getElementById('quickEntryToggle');
        if (!btn) return;

        dismissTooltip();

        tooltipElement = document.createElement('div');
        tooltipElement.className = 'quick-entry-tooltip';
        tooltipElement.textContent = getLocalizedLabel('QuickEntry_Tooltip');

        btn.style.position = btn.style.position || 'relative';
        var parent = btn.parentNode;
        if (parent) {
            parent.style.position = parent.style.position || 'relative';
            parent.appendChild(tooltipElement);
        }

        // Position below button
        var btnRect = btn.getBoundingClientRect();
        var parentRect = parent.getBoundingClientRect();
        tooltipElement.style.top = (btnRect.bottom - parentRect.top + 8) + 'px';
        tooltipElement.style.insetInlineStart = (btnRect.left - parentRect.left) + 'px';

        tooltipElement.addEventListener('click', function () {
            dismissTooltip();
        });

        tooltipCount++;
        localStorage.setItem(LS_KEY_TOOLTIP, String(tooltipCount));

        tooltipTimer = setTimeout(function () {
            dismissTooltip();
        }, 8000);
    }

    function dismissTooltip() {
        if (tooltipTimer) {
            clearTimeout(tooltipTimer);
            tooltipTimer = null;
        }
        if (tooltipElement) {
            tooltipElement.remove();
            tooltipElement = null;
        }
    }

    // --- SignalR DOM save/restore via MutationObserver ---

    function saveInputState() {
        if (!activeInput || !activeCell) return null;
        return {
            rowId: activeCell.dataset.rowId,
            date: activeCell.dataset.date,
            value: activeInput.value,
            selectionStart: activeInput.selectionStart,
            slashCommand: slashCommand,
            choreTypeForTitle: choreTypeForTitle
        };
    }

    function restoreInputState(state) {
        if (!state) return;
        var cell = document.querySelector(
            '.excel-calendar__cell[data-row-id="' + state.rowId + '"][data-date="' + state.date + '"]'
        );
        if (!cell) return;

        var cellData = window.CalendarBottomSheet.extractCellData(cell);
        slashCommand = state.slashCommand;
        choreTypeForTitle = state.choreTypeForTitle;
        openInput(cell, cellData);

        if (activeInput) {
            activeInput.value = state.value;
            if (typeof state.selectionStart === 'number') {
                activeInput.selectionStart = activeInput.selectionEnd = state.selectionStart;
            }
            updateDropdown(state.value);
        }
    }

    function setupDomObserver() {
        if (domObserver) return;
        var table = document.querySelector('.excel-calendar');
        if (!table) return;

        domObserver = new MutationObserver(function (mutations) {
            if (!activeInput || !activeCell) return;

            var inputLost = !document.body.contains(activeInput);
            if (inputLost) {
                var state = savedInputState;
                savedInputState = null;
                restoreInputState(state);
            }
        });

        domObserver.observe(table, { childList: true, subtree: true });
    }

    function teardownDomObserver() {
        if (domObserver) {
            domObserver.disconnect();
            domObserver = null;
        }
        savedInputState = null;
    }

    // --- Event listener management ---

    var calendarTable = null;

    function attachListeners() {
        calendarTable = document.querySelector('.excel-calendar');
        // Delegate the cell-click on `document`, NOT on the .excel-calendar node.
        // triggerCalendarRefresh() (calendar-inline-edit.js) swaps the entire grid via
        // grid.replaceWith(fresh) after every assignment/note save. A listener bound to the
        // old node would be orphaned, leaving the UI "locked" (no input opens) until a full
        // page reload — the Phase 1 lockup bug. handleCellClick already gates on isActive (or
        // Chores note mode) + closest('.excel-calendar__cell'), so document-level delegation is
        // safe and immune to grid swaps. (The bottom-sheet cell handler only binds on touch devices, so there
        // is no desktop conflict; on touch it runs in capture phase and still takes priority.)
        document.addEventListener('click', handleCellClick);
        // Re-point the SignalR DOM observer after each in-place grid refresh.
        document.addEventListener('calendar:grid-refreshed', handleGridRefreshed);
        setupDomObserver();
    }

    // Chores: note mode must work with Quick Entry OFF, so the document-level click handler stays attached.
    // (Document-level delegation also survives the in-place grid swaps, as attachListeners notes.)
    // addEventListener ignores a duplicate (same type + listener), so attachListeners() re-adding it is a no-op.
    function attachNoteModeListener() {
        if (isChoresCalendar() && choreNoteModeAvailable()) {
            document.addEventListener('click', handleCellClick);
        }
    }

    function detachListeners() {
        if (!(isChoresCalendar() && choreNoteModeAvailable())) {
            document.removeEventListener('click', handleCellClick);
        }
        document.removeEventListener('calendar:grid-refreshed', handleGridRefreshed);
        calendarTable = null;
        teardownDomObserver();
    }

    // After an in-place grid refresh, the previous .excel-calendar node — and the
    // MutationObserver bound to it — are detached. Close any input whose cell no longer
    // exists, then re-bind the observer to the fresh grid so live SignalR updates keep
    // restoring in-progress typing. (The click handler lives on document, so it survives
    // the swap untouched.)
    function handleGridRefreshed() {
        if (!isActive) return;
        if (activeCell && !document.body.contains(activeCell)) {
            closeInput();
        }
        teardownDomObserver();
        setupDomObserver();
    }

    // --- Toggle ---

    function toggle() {
        // UI-01: modes on — the selector owns the mode (the toggle is not shown); a legacy caller switches through it.
        if (modesOn()) {
            var modes = window.CalendarModes;
            if (modes && typeof modes.set === 'function') {
                modes.set(isActive ? 'regular' : 'quickEntry');
            }
            return;
        }

        if (isJustMineActive()) {
            if (typeof showToast === 'function') {
                showToast(getLocalizedLabel('QuickEntry_DisabledJustMine'), 'error');
            }
            return;
        }

        if (isActive) {
            isActive = false;
            window.quickEntryActive = false;
            closeInput();
            detachListeners();
            dismissTooltip();
            localStorage.setItem(LS_KEY_ACTIVE, 'false');
        } else {
            isActive = true;
            window.quickEntryActive = true;
            allItems = []; // force reload on next open
            attachListeners();
            showFirstUseTooltip();
            localStorage.setItem(LS_KEY_ACTIVE, 'true');
        }

        // Update button styling
        var btn = document.getElementById('quickEntryToggle');
        if (btn) {
            if (isActive) {
                btn.classList.remove('btn-ghost');
                btn.classList.add('btn-primary');
            } else {
                btn.classList.remove('btn-primary');
                btn.classList.add('btn-ghost');
            }
        }
    }

    // --- setActive (UI-01) ---

    // Idempotent and silent (no toast, no tooltip, no localStorage): the mode router (calendar-modes.js) calls it with the
    // effective mode as often as it likes. Keeps window.quickEntryActive in sync (read by calendar-realtime.js and
    // keyboard-nav.js). Refuses to turn on under Just Mine, like toggle(), but quietly — the router already narrows the
    // effective mode with canActivate(), so a stored Quick Entry under Just Mine never loops a toast.
    // Returns the resulting state.
    function setActive(on) {
        if (!!on === isActive) {
            window.quickEntryActive = isActive;
            return isActive;
        }
        if (on) {
            if (isJustMineActive()) return false;
            isActive = true;
            window.quickEntryActive = true;
            allItems = []; // force reload on next open
            attachListeners();
        } else {
            isActive = false;
            window.quickEntryActive = false;
            closeInput();
            detachListeners();
            dismissTooltip();
        }
        return isActive;
    }

    // Whether Quick Entry may be turned on on this page now (the "surface" half of the effective mode).
    function canActivate() {
        return !isJustMineActive();
    }

    // --- Init from localStorage ---

    function initFromStorage() {
        // UI-01: modes on — the server-stored mode decides; the browser's flag is left untouched for a rollback.
        if (modesOn()) return;
        var saved = localStorage.getItem(LS_KEY_ACTIVE);
        // The #quickEntryToggle button is the only way to turn Quick Entry on (every calendar page renders it
        // only for users who may use it). A page without it must not inherit a stored "on" state, e.g. one left
        // behind by another account in the same browser: it would activate chore/duty entry the server then refuses.
        if (saved === 'true' && document.getElementById('quickEntryToggle')) {
            setTimeout(function () { toggle(); }, 100);
        }
    }

    // --- Help Modal ---

    var helpModal = null;

    function showHelp() {
        if (helpModal) return; // already open
        helpModal = createHelpModal();
        document.body.appendChild(helpModal);
        if (window.ModalFocus && window.ModalFocus.open) {
            window.ModalFocus.open(helpModal, {
                onClose: function () {
                    if (helpModal && helpModal.parentNode) {
                        helpModal.parentNode.removeChild(helpModal);
                    }
                    helpModal = null;
                }
            });
        }
    }

    function closeHelp() {
        if (!helpModal) return;
        var modal = helpModal;
        helpModal = null;
        if (window.ModalFocus && window.ModalFocus.close) {
            window.ModalFocus.close(modal);
        } else {
            var btn = document.getElementById('quickEntryHelp');
            if (btn) btn.focus();
        }
        if (modal.parentNode) {
            modal.parentNode.removeChild(modal);
        }
    }

    function switchHelpTab(lang) {
        if (!helpModal) return;
        var tabs = helpModal.querySelectorAll('[role="tab"]');
        var panels = helpModal.querySelectorAll('[role="tabpanel"]');
        for (var i = 0; i < tabs.length; i++) {
            var isActive = tabs[i].getAttribute('data-lang') === lang;
            tabs[i].setAttribute('aria-selected', isActive ? 'true' : 'false');
            tabs[i].setAttribute('tabindex', isActive ? '0' : '-1');
        }
        for (var j = 0; j < panels.length; j++) {
            panels[j].style.display = panels[j].getAttribute('data-lang') === lang ? '' : 'none';
        }
    }

    function handleHelpTabKeydown(e) {
        if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
            e.preventDefault();
            var current = e.target.getAttribute('data-lang');
            var next = current === 'en' ? 'he' : 'en';
            switchHelpTab(next);
            var nextTab = helpModal.querySelector('[role="tab"][data-lang="' + next + '"]');
            if (nextTab) nextTab.focus();
        }
    }

    function helpCloseLabel(isHe) {
        return (window.AppLocalizer && window.AppLocalizer['Aria_CloseDialog']) || (isHe ? '\u05E1\u05D2\u05D9\u05E8\u05D4' : 'Close');
    }

    function createHelpModal() {
        if (modesOn()) return createModesHelpModal();
        var isHe = getCulture() === 'he-IL';
        var defaultLang = isHe ? 'he' : 'en';

        var modal = document.createElement('div');
        modal.className = 'quick-entry-help-modal';
        modal.setAttribute('role', 'dialog');
        modal.setAttribute('aria-modal', 'true');
        modal.setAttribute('aria-labelledby', 'quickEntryHelpTitle');

        var dialog = document.createElement('div');
        dialog.className = 'quick-entry-help-dialog modal__content';

        // Header
        var header = document.createElement('div');
        header.className = 'quick-entry-help-header';
        var closeLabel = helpCloseLabel(isHe);
        header.innerHTML =
            '<h3 id="quickEntryHelpTitle">' + (isHe ? '\u05DE\u05D3\u05E8\u05D9\u05DA \u05D4\u05E7\u05E6\u05D0\u05D4 \u05DE\u05D4\u05D9\u05E8\u05D4' : 'Quick Entry Guide') + '</h3>' +
            '<button type="button" class="quick-entry-help-close" aria-label="' + closeLabel + '" onclick="window.CalendarQuickEntry.closeHelp()">&times;</button>';
        dialog.appendChild(header);

        // Tabs
        var tablist = document.createElement('div');
        tablist.className = 'quick-entry-help-tabs';
        tablist.setAttribute('role', 'tablist');
        tablist.innerHTML =
            '<button role="tab" class="quick-entry-help-tab" data-lang="en" id="qeHelpTabEn" ' +
                'aria-controls="qeHelpPanelEn" aria-selected="' + (defaultLang === 'en' ? 'true' : 'false') + '" ' +
                'tabindex="' + (defaultLang === 'en' ? '0' : '-1') + '" ' +
                'onclick="window.CalendarQuickEntry.switchTab(\'en\')" ' +
                'onkeydown="window.CalendarQuickEntry._tabKeydown(event)">English</button>' +
            '<button role="tab" class="quick-entry-help-tab" data-lang="he" id="qeHelpTabHe" ' +
                'aria-controls="qeHelpPanelHe" aria-selected="' + (defaultLang === 'he' ? 'true' : 'false') + '" ' +
                'tabindex="' + (defaultLang === 'he' ? '0' : '-1') + '" ' +
                'onclick="window.CalendarQuickEntry.switchTab(\'he\')" ' +
                'onkeydown="window.CalendarQuickEntry._tabKeydown(event)">\u05E2\u05D1\u05E8\u05D9\u05EA</button>';
        dialog.appendChild(tablist);

        // English panel
        var enPanel = document.createElement('div');
        enPanel.setAttribute('role', 'tabpanel');
        enPanel.setAttribute('id', 'qeHelpPanelEn');
        enPanel.setAttribute('aria-labelledby', 'qeHelpTabEn');
        enPanel.setAttribute('data-lang', 'en');
        enPanel.className = 'quick-entry-help-panel';
        enPanel.style.display = defaultLang === 'en' ? '' : 'none';
        enPanel.innerHTML = buildHelpContentEn();
        dialog.appendChild(enPanel);

        // Hebrew panel
        var hePanel = document.createElement('div');
        hePanel.setAttribute('role', 'tabpanel');
        hePanel.setAttribute('id', 'qeHelpPanelHe');
        hePanel.setAttribute('aria-labelledby', 'qeHelpTabHe');
        hePanel.setAttribute('data-lang', 'he');
        hePanel.className = 'quick-entry-help-panel';
        hePanel.dir = 'rtl';
        hePanel.style.display = defaultLang === 'he' ? '' : 'none';
        hePanel.innerHTML = buildHelpContentHe();
        dialog.appendChild(hePanel);

        modal.appendChild(dialog);
        return modal;
    }

    function buildHelpContentEn() {
        return '' +
            '<div class="quick-entry-help-section-title">Getting Started</div>' +
            '<p>Click any empty cell to start typing. Your input searches for employees to assign. ' +
            'Press <kbd>Enter</kbd> to confirm, <kbd>Esc</kbd> to cancel.</p>' +

            '<div class="quick-entry-help-section-title">Commands</div>' +
            '<div class="quick-entry-help-commands">' +
                '<div class="quick-entry-help-cmd-row"><span class="quick-entry-help-cmd-icon">\uD83D\uDCC5</span><code>/shift</code><span>Assign shift</span></div>' +
                '<div class="quick-entry-help-cmd-row"><span class="quick-entry-help-cmd-icon">\uD83E\uDDF9</span><code>/chore</code><span>Assign chore \u2192 select type \u2192 enter title</span></div>' +
                '<div class="quick-entry-help-cmd-row"><span class="quick-entry-help-cmd-icon">\uD83D\uDEE1\uFE0F</span><code>/duty</code><span>Assign on-call duty</span></div>' +
                '<div class="quick-entry-help-cmd-row"><span class="quick-entry-help-cmd-icon">\uD83C\uDFE0</span><code>/home</code><span>HOME shift</span></div>' +
            '</div>' +

            '<div class="quick-entry-help-section-title">Text Notes</div>' +
            '<p>Type any text without <code>/</code> to save it as a calendar note on that cell. ' +
            'Notes appear as \uD83D\uDCDD badges on other calendar views.</p>' +
            '<p style="color:var(--text-muted);font-size:0.75rem;font-style:italic;">Available in user-mode (Shifts and Chores pages).</p>' +

            '<div class="quick-entry-help-section-title">Keyboard</div>' +
            '<div class="quick-entry-help-kbd-grid">' +
                '<kbd>Enter</kbd><span>On a cell: open Quick Entry (when it is on)</span>' +
                '<kbd>Shift+Enter</kbd><span>On a Chores cell with Quick Entry off: add a note</span>' +
                '<kbd>Tab</kbd><span>Next cell</span>' +
                '<kbd>Shift+Tab</kbd><span>Previous cell</span>' +
                '<kbd>Enter</kbd><span>Confirm selection</span>' +
                '<kbd>Esc</kbd><span>Cancel &amp; close</span>' +
                '<kbd>/</kbd><span>Open command palette</span>' +
            '</div>' +

            '<div class="quick-entry-help-section-title">Availability by Page</div>' +
            '<div class="quick-entry-help-avail">' +
                '<div class="quick-entry-help-avail-row"><span class="quick-entry-help-avail-check">\u2713</span><strong>Shifts</strong><span>\u2014 all commands + text notes</span></div>' +
                '<div class="quick-entry-help-avail-row"><span class="quick-entry-help-avail-check">\u2713</span><strong>Chores</strong><span>\u2014 <code>/chore</code> + text notes</span></div>' +
                '<div class="quick-entry-help-avail-row"><span class="quick-entry-help-avail-check">\u2713</span><strong>On-Call</strong><span>\u2014 people only: type a name</span></div>' +
            '</div>';
    }

    function buildHelpContentHe() {
        return '' +
            '<div class="quick-entry-help-section-title">\u05EA\u05D7\u05D9\u05DC\u05EA \u05E2\u05D1\u05D5\u05D3\u05D4</div>' +
            '<p>\u05DC\u05D7\u05E6\u05D5 \u05E2\u05DC \u05EA\u05D0 \u05E8\u05D9\u05E7 \u05DB\u05D3\u05D9 \u05DC\u05D4\u05EA\u05D7\u05D9\u05DC \u05DC\u05D4\u05E7\u05DC\u05D9\u05D3. ' +
            '\u05D4\u05D4\u05E7\u05DC\u05D3\u05D4 \u05DE\u05D7\u05E4\u05E9\u05EA \u05E2\u05D5\u05D1\u05D3\u05D9\u05DD \u05DC\u05E9\u05D9\u05D1\u05D5\u05E5. ' +
            '\u05DC\u05D7\u05E6\u05D5 <kbd dir="ltr">Enter</kbd> \u05DC\u05D0\u05D9\u05E9\u05D5\u05E8, <kbd dir="ltr">Esc</kbd> \u05DC\u05D1\u05D9\u05D8\u05D5\u05DC.</p>' +

            '<div class="quick-entry-help-section-title">\u05E4\u05E7\u05D5\u05D3\u05D5\u05EA</div>' +
            '<div class="quick-entry-help-commands">' +
                '<div class="quick-entry-help-cmd-row"><span class="quick-entry-help-cmd-icon">\uD83D\uDCC5</span><code dir="ltr">/shift</code><span>\u05E9\u05D9\u05D1\u05D5\u05E5 \u05DE\u05E9\u05DE\u05E8\u05EA</span></div>' +
                '<div class="quick-entry-help-cmd-row"><span class="quick-entry-help-cmd-icon">\uD83E\uDDF9</span><code dir="ltr">/chore</code><span>\u05E9\u05D9\u05D1\u05D5\u05E5 \u05EA\u05D5\u05E8\u05E0\u05D5\u05EA \u2192 \u05D1\u05D7\u05D9\u05E8\u05EA \u05E1\u05D5\u05D2 \u2192 \u05D4\u05D6\u05E0\u05EA \u05DB\u05D5\u05EA\u05E8\u05EA</span></div>' +
                '<div class="quick-entry-help-cmd-row"><span class="quick-entry-help-cmd-icon">\uD83D\uDEE1\uFE0F</span><code dir="ltr">/duty</code><span>\u05E9\u05D9\u05D1\u05D5\u05E5 \u05DB\u05D5\u05E0\u05E0\u05D5\u05EA</span></div>' +
                '<div class="quick-entry-help-cmd-row"><span class="quick-entry-help-cmd-icon">\uD83C\uDFE0</span><code dir="ltr">/home</code><span>\u05DE\u05E9\u05DE\u05E8\u05EA \u05D1\u05D9\u05EA</span></div>' +
            '</div>' +

            '<div class="quick-entry-help-section-title">\u05D4\u05E2\u05E8\u05D5\u05EA \u05D8\u05E7\u05E1\u05D8</div>' +
            '<p>\u05D4\u05E7\u05DC\u05D9\u05D3\u05D5 \u05D8\u05E7\u05E1\u05D8 \u05D7\u05D5\u05E4\u05E9\u05D9 \u05DC\u05DC\u05D0 <code dir="ltr">/</code> ' +
            '\u05DB\u05D3\u05D9 \u05DC\u05E9\u05DE\u05D5\u05E8 \u05D4\u05E2\u05E8\u05D4 \u05E2\u05DC \u05D4\u05EA\u05D0. ' +
            '\u05D4\u05E2\u05E8\u05D5\u05EA \u05DE\u05D5\u05E4\u05D9\u05E2\u05D5\u05EA \u05DB\u05E1\u05DE\u05DC \uD83D\uDCDD \u05D1\u05EA\u05E6\u05D5\u05D2\u05D5\u05EA \u05DC\u05D5\u05D7 \u05E9\u05E0\u05D4 \u05D0\u05D7\u05E8\u05D5\u05EA.</p>' +
            '<p style="color:var(--text-muted);font-size:0.75rem;font-style:italic;">\u05D6\u05DE\u05D9\u05DF \u05D1\u05EA\u05E6\u05D5\u05D2\u05EA \u05E2\u05D5\u05D1\u05D3\u05D9\u05DD (\u05D3\u05E4\u05D9 \u05DE\u05E9\u05DE\u05E8\u05D5\u05EA \u05D5\u05EA\u05D5\u05E8\u05E0\u05D5\u05D9\u05D5\u05EA).</p>' +

            '<div class="quick-entry-help-section-title">\u05DE\u05E7\u05E9\u05D9 \u05E7\u05D9\u05E6\u05D5\u05E8</div>' +
            '<div class="quick-entry-help-kbd-grid">' +
                '<kbd dir="ltr">Enter</kbd><span>\u05E2\u05DC \u05EA\u05D0: \u05E4\u05EA\u05D9\u05D7\u05EA \u05D4\u05E7\u05E6\u05D0\u05D4 \u05DE\u05D4\u05D9\u05E8\u05D4 (\u05DB\u05E9\u05D4\u05D9\u05D0 \u05E4\u05E2\u05D9\u05DC\u05D4)</span>' +
                '<kbd dir="ltr">Shift+Enter</kbd><span>\u05E2\u05DC \u05EA\u05D0 \u05D1\u05D3\u05E3 \u05D4\u05EA\u05D5\u05E8\u05E0\u05D5\u05D9\u05D5\u05EA \u05DB\u05E9\u05D4\u05D4\u05E7\u05E6\u05D0\u05D4 \u05D4\u05DE\u05D4\u05D9\u05E8\u05D4 \u05DB\u05D1\u05D5\u05D9\u05D4: \u05D4\u05D5\u05E1\u05E4\u05EA \u05D4\u05E2\u05E8\u05D4</span>' +
                '<kbd dir="ltr">Tab</kbd><span>\u05EA\u05D0 \u05D4\u05D1\u05D0</span>' +
                '<kbd dir="ltr">Shift+Tab</kbd><span>\u05EA\u05D0 \u05E7\u05D5\u05D3\u05DD</span>' +
                '<kbd dir="ltr">Enter</kbd><span>\u05D0\u05D9\u05E9\u05D5\u05E8 \u05D1\u05D7\u05D9\u05E8\u05D4</span>' +
                '<kbd dir="ltr">Esc</kbd><span>\u05D1\u05D9\u05D8\u05D5\u05DC \u05D5\u05E1\u05D2\u05D9\u05E8\u05D4</span>' +
                '<kbd dir="ltr">/</kbd><span>\u05E4\u05EA\u05D9\u05D7\u05EA \u05EA\u05E4\u05E8\u05D9\u05D8 \u05E4\u05E7\u05D5\u05D3\u05D5\u05EA</span>' +
            '</div>' +

            '<div class="quick-entry-help-section-title">\u05D6\u05DE\u05D9\u05E0\u05D5\u05EA \u05DC\u05E4\u05D9 \u05D3\u05E3</div>' +
            '<div class="quick-entry-help-avail">' +
                '<div class="quick-entry-help-avail-row"><span class="quick-entry-help-avail-check">\u2713</span><strong>\u05DE\u05E9\u05DE\u05E8\u05D5\u05EA</strong><span>\u2014 \u05DB\u05DC \u05D4\u05E4\u05E7\u05D5\u05D3\u05D5\u05EA + \u05D4\u05E2\u05E8\u05D5\u05EA \u05D8\u05E7\u05E1\u05D8</span></div>' +
                '<div class="quick-entry-help-avail-row"><span class="quick-entry-help-avail-check">\u2713</span><strong>\u05EA\u05D5\u05E8\u05E0\u05D5\u05D9\u05D5\u05EA</strong><span>\u2014 <code dir="ltr">/chore</code> + \u05D4\u05E2\u05E8\u05D5\u05EA \u05D8\u05E7\u05E1\u05D8</span></div>' +
                '<div class="quick-entry-help-avail-row"><span class="quick-entry-help-avail-check">\u2713</span><strong>\u05DB\u05D5\u05E0\u05E0\u05D9\u05D5\u05EA</strong><span>\u2014 \u05D0\u05E0\u05E9\u05D9\u05DD \u05D1\u05DC\u05D1\u05D3: \u05D4\u05E7\u05DC\u05D9\u05D3\u05D5 \u05E9\u05DD</span></div>' +
            '</div>';
    }

    // --- Three-mode help (UI-01, DEF-B6a; FX-FINAL client I-1) - shown while the annotation switch is on ---
    //
    // The guide is DATA. Every sentence is a resx key (ModesGuide_*), read through getLocalizedLabel(), so the localization allowlist
    // test sees each labelKey / nameKey and the text of both languages lives in the resx files only. ONE panel is built, in the
    // language of the interface (no English / Hebrew tabs), out of nodes and textContent: a translation can never inject markup.
    // `en` / `nameEn` is the English fallback of a key the page did not provide (a Node test pins every fallback to the resx value).
    // A text may carry {0} / {1}: they stand for the keycap / code pieces of `pieces`, which are what the user presses or types and
    // are not translated. The Quick Entry guide shown while the switch is off (buildHelpContentEn / He) is a different, untouched dialog.
    var MODES_GUIDE = [
        { kind: 'title', labelKey: 'ModesGuide_Section_Modes', en: 'Three modes' },
        { kind: 'text', labelKey: 'ModesGuide_Intro', en: 'Pick a mode in the toolbar. Your choice is remembered for each calendar on your account, on any computer. Quick Entry needs a mouse or trackpad: on a touch-only screen the calendar opens in Regular and your choice is kept.' },
        { kind: 'rows', rows: [
            { check: false, nameKey: 'ModesGuide_Mode_Regular_Name', nameEn: 'Regular', labelKey: 'ModesGuide_Mode_Regular_Text',
              en: '\u2014 click selects a cell; {0} or {1} opens the assignment sheet (a tap on touch screens).', pieces: [['kbd', 'Enter'], ['code', '+']]
            },
            { check: false, nameKey: 'ModesGuide_Mode_QuickEntry_Name', nameEn: 'Quick Entry', labelKey: 'ModesGuide_Mode_QuickEntry_Text',
              en: '\u2014 click a cell and type a name to assign; {0} opens commands (assigners). While the box is empty the arrow keys move between cells; type to reach the suggestions.', pieces: [['code', '/']]
            },
            { check: false, nameKey: 'ModesGuide_Mode_FreeText_Name', nameEn: 'Free Text', labelKey: 'ModesGuide_Mode_FreeText_Text',
              en: '\u2014 click a cell to write free text on it; it is saved when you leave the cell. While the box is empty the arrow keys move to the neighbouring cell.'
            }
        ] },
        { kind: 'title', labelKey: 'ModesGuide_Section_Commands', en: 'Quick Entry commands' },
        { kind: 'commands', rows: [
            { icon: '\uD83D\uDCC5', code: '/shift', labelKey: 'ModesGuide_Cmd_Shift', en: 'Assign shift' },
            { icon: '\uD83E\uDDF9', code: '/chore', labelKey: 'ModesGuide_Cmd_Chore', en: 'Assign chore \u2192 select type \u2192 enter title' },
            { icon: '\uD83D\uDEE1\uFE0F', code: '/duty', labelKey: 'ModesGuide_Cmd_Duty', en: 'Assign on-call duty' },
            { icon: '\uD83C\uDFE0', code: '/home', labelKey: 'ModesGuide_Cmd_Home', en: 'HOME shift' }
        ] },
        { kind: 'title', labelKey: 'ModesGuide_Section_Keyboard', en: 'Keyboard' },
        { kind: 'keys', rows: [
            { cap: 'F2', labelKey: 'ModesGuide_Key_F2', en: 'Edit the cell\'s free text (in any mode)' },
            { cap: 'Shift+F2', labelKey: 'ModesGuide_Key_ShiftF2', en: 'Add a note to the cell' },
            { cap: 'Enter', labelKey: 'ModesGuide_Key_Enter', en: 'Free Text: save and go to the cell below. Quick Entry: confirm' },
            { cap: 'Tab', labelKey: 'ModesGuide_Key_Tab', en: 'Save and go to the next cell in reading direction' },
            { cap: 'Shift+Tab', labelKey: 'ModesGuide_Key_ShiftTab', en: 'Save and go to the previous cell' },
            { cap: 'Alt+Enter', labelKey: 'ModesGuide_Key_AltEnter', en: 'New line in free text' },
            { cap: 'Esc', labelKey: 'ModesGuide_Key_Esc', en: 'Cancel & close' },
            { cap: '/', labelKey: 'ModesGuide_Key_Slash', en: 'Quick Entry: open the command palette' }
        ] },
        { kind: 'title', labelKey: 'ModesGuide_Section_Pages', en: 'Availability by Page' },
        { kind: 'rows', rows: [
            { check: true, nameKey: 'ModesGuide_Page_Shifts_Name', nameEn: 'Shifts', labelKey: 'ModesGuide_Page_Shifts_Text',
              en: '\u2014 all three modes; every command'
            },
            { check: true, nameKey: 'ModesGuide_Page_Chores_Name', nameEn: 'Chores', labelKey: 'ModesGuide_Page_Chores_Text',
              en: '\u2014 all three modes; {0}', pieces: [['code', '/chore']]
            },
            { check: true, nameKey: 'ModesGuide_Page_OnCall_Name', nameEn: 'On-Call', labelKey: 'ModesGuide_Page_OnCall_Text',
              en: '\u2014 all three modes; Quick Entry takes people only'
            },
            { check: true, nameKey: 'ModesGuide_Page_Overview_Name', nameEn: 'Overview', labelKey: 'ModesGuide_Page_Overview_Text',
              en: '\u2014 all three modes; Quick Entry enters time off'
            },
            { check: true, nameKey: 'ModesGuide_Page_Team_Name', nameEn: 'Team', labelKey: 'ModesGuide_Page_Team_Text',
              en: '\u2014 Regular and Quick Entry (time off)'
            }
        ] },
        { kind: 'note', labelKey: 'ModesGuide_Footnote', en: 'Free Text is offered where you can write on at least one cell.' }
    ];

    function guideText(key, fallback) {
        var value = getLocalizedLabel(key);
        return value && value !== key ? value : fallback;
    }

    function guideEl(tag, className, text) {
        var el = document.createElement(tag);
        if (className) el.className = className;
        if (text !== undefined) el.textContent = text;
        return el;
    }

    // Fills `parent` with a localized text whose {0} / {1} stand for the keycap / code pieces of `pieces`.
    function fillGuideText(parent, template, pieces, isHe) {
        var parts = String(template).split(/(\{\d+\})/);
        for (var i = 0; i < parts.length; i++) {
            if (!parts[i]) continue;
            var m = /^\{(\d+)\}$/.exec(parts[i]);
            var piece = m && pieces ? pieces[parseInt(m[1], 10)] : null;
            if (piece) {
                var el = guideEl(piece[0], '', piece[1]);
                if (isHe) el.setAttribute('dir', 'ltr');
                parent.appendChild(el);
            } else {
                parent.appendChild(document.createTextNode(parts[i]));
            }
        }
    }

    function buildModesGuidePanel(isHe) {
        var panel = guideEl('div', 'quick-entry-help-panel');
        panel.setAttribute('data-lang', isHe ? 'he' : 'en');
        if (isHe) panel.setAttribute('dir', 'rtl');
        MODES_GUIDE.forEach(function (block) {
            var list;
            if (block.kind === 'title') {
                panel.appendChild(guideEl('div', 'quick-entry-help-section-title', guideText(block.labelKey, block.en)));
            } else if (block.kind === 'text' || block.kind === 'note') {
                var p = guideEl('p', '', guideText(block.labelKey, block.en));
                if (block.kind === 'note') {
                    p.style.color = 'var(--text-muted)';
                    p.style.fontSize = '0.75rem';
                    p.style.fontStyle = 'italic';
                }
                panel.appendChild(p);
            } else if (block.kind === 'rows') {
                list = guideEl('div', 'quick-entry-help-avail');
                block.rows.forEach(function (row) {
                    var line = guideEl('div', 'quick-entry-help-avail-row');
                    if (row.check) line.appendChild(guideEl('span', 'quick-entry-help-avail-check', '\u2713'));
                    line.appendChild(guideEl('strong', '', guideText(row.nameKey, row.nameEn)));
                    var text = guideEl('span');
                    fillGuideText(text, guideText(row.labelKey, row.en), row.pieces, isHe);
                    line.appendChild(text);
                    list.appendChild(line);
                });
                panel.appendChild(list);
            } else if (block.kind === 'commands') {
                list = guideEl('div', 'quick-entry-help-commands');
                block.rows.forEach(function (row) {
                    var line = guideEl('div', 'quick-entry-help-cmd-row');
                    line.appendChild(guideEl('span', 'quick-entry-help-cmd-icon', row.icon));
                    var code = guideEl('code', '', row.code);
                    if (isHe) code.setAttribute('dir', 'ltr');
                    line.appendChild(code);
                    line.appendChild(guideEl('span', '', guideText(row.labelKey, row.en)));
                    list.appendChild(line);
                });
                panel.appendChild(list);
            } else if (block.kind === 'keys') {
                list = guideEl('div', 'quick-entry-help-kbd-grid');
                block.rows.forEach(function (row) {
                    var cap = guideEl('kbd', '', row.cap);
                    if (isHe) cap.setAttribute('dir', 'ltr');
                    list.appendChild(cap);
                    list.appendChild(guideEl('span', '', guideText(row.labelKey, row.en)));
                });
                panel.appendChild(list);
            }
        });
        return panel;
    }

    function createModesHelpModal() {
        var isHe = getCulture() === 'he-IL';

        var modal = guideEl('div', 'quick-entry-help-modal');
        modal.setAttribute('role', 'dialog');
        modal.setAttribute('aria-modal', 'true');
        modal.setAttribute('aria-labelledby', 'quickEntryHelpTitle');

        var dialog = guideEl('div', 'quick-entry-help-dialog modal__content');

        var header = guideEl('div', 'quick-entry-help-header');
        var title = guideEl('h3', '', guideText('ModesGuide_Title', 'Calendar Modes Guide'));
        title.setAttribute('id', 'quickEntryHelpTitle');
        header.appendChild(title);
        var close = guideEl('button', 'quick-entry-help-close', '\u00D7');
        close.setAttribute('type', 'button');
        close.setAttribute('aria-label', helpCloseLabel(isHe));
        close.setAttribute('onclick', 'window.CalendarQuickEntry.closeHelp()');
        header.appendChild(close);
        dialog.appendChild(header);

        dialog.appendChild(buildModesGuidePanel(isHe));
        modal.appendChild(dialog);
        return modal;
    }

    // --- Public API ---

    window.CalendarQuickEntry = {
        toggle: toggle,
        setActive: setActive,
        canActivate: canActivate,
        isActive: function () { return isActive; },
        showHelp: showHelp,
        closeHelp: closeHelp,
        switchTab: switchHelpTab,
        activateCell: activateCell,
        arrowIntent: arrowIntent,
        moveToNeighbour: moveToNeighbour,
        _tabKeydown: handleHelpTabKeydown
    };

    function init() {
        attachNoteModeListener();
        initFromStorage();
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
