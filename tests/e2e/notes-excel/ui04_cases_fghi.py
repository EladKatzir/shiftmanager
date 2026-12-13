"""UI-04 phase B, cases F (live updates), G (/Calendar/Notes), H (keyboard and accessibility) and I (served assets and console)."""
import re

from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import ui
from ui04_cases_cde import (MARKER_IS_JS, NOTE_DELETED_JS, NOTE_GONE_JS, NOTE_LIVE_JS, NOTE_TEXT_JS, PostWatch, btn_sel, differences, li_sel, norm_body, row_of)
from ui04_kit import (AA, API, ASIDE, CLOSED_JS, COLOR_JS, DESC_JS, FOCUS_JS, MARKERS_JS, PERSONAS, SCRIPT, SCRIPT_LITERALS, Section, a, check, err1, ratio, resx)
from probe_kit import set_culture

CSS = "/css/calendar-annotations.css"


class CasesFGHI:
    # ----------------------------------------------------------------------------------------------------------------
    # F - live updates
    # ----------------------------------------------------------------------------------------------------------------
    ACTIVE_JS = """() => { const e = document.activeElement; if (!e) return null; const o = { tag: e.tagName, id: e.id || null, cls: typeof e.className === 'string' ? e.className : '', act: e.getAttribute ? e.getAttribute('data-act') : null,
        start: typeof e.selectionStart === 'number' ? e.selectionStart : null, end: typeof e.selectionEnd === 'number' ? e.selectionEnd : null, value: typeof e.value === 'string' ? e.value : null }; return o; }"""

    def case_f(self):
        P = self.problems["F"]
        i, d, sc = self.ids, self.d, self.scope
        w, e = PERSONAS["writer"], PERSONAS["author2"]
        row = f"user-{i.subject}"
        date = d["d5"]
        with Section(P, "F0/fixtures-and-sessions"):
            n0 = self.new_note(w, sc, "person", date, i.subject, "F initial note by oren", "F0")
            pa = self.page(w, "f1")
            ui.goto(pa, self.shifts_url())
            self.require_feature(pa)
            ui.wait_realtime(pa)
            self.open_cell(pa, "person", date, row)
            self.wait_marker(pa, "person", date, "1", row)
            origin = ui.doc_origin(pa)
        with Section(P, "F1/another-session-adds"):
            nid = self.new_note(e, sc, "person", date, i.subject, "F note added by the employee", "F1")
            ui.wait_fn(pa, NOTE_LIVE_JS, arg=nid, timeout=20000)
            self.wait_marker(pa, "person", date, "2", row)
            check(P, ui.doc_origin(pa) == origin, "F1: the page loaded a new document when another session added a note")
            n = self.note_by_id(self.panel(pa), nid)
            check(P, n is not None and n["text"] == self.tag("F note added by the employee") and not n["mine"], f"F1: the new note shows {a(n)}")
        with Section(P, "F2/unsaved-text-and-focus-survive-a-remote-add"):
            pa.click(ASIDE + " [data-act=add]")
            pa.wait_for_selector("#calNoteText")
            typed = self.tag("F2 typing while others write")
            pa.fill("#calNoteText", typed)
            pa.focus("#calNoteText")
            pa.evaluate("() => { const t = document.getElementById('calNoteText'); t.setSelectionRange(5, 9); }")
            before = pa.evaluate(self.ACTIVE_JS)
            nid2 = self.new_note(e, sc, "person", date, i.subject, "F second note added by the employee", "F2")
            ui.wait_fn(pa, NOTE_LIVE_JS, arg=nid2, timeout=20000)
            after = pa.evaluate(self.ACTIVE_JS)
            s = self.panel(pa)
            check(P, s["editor"] is not None and s["editor"]["value"] == typed, f"F2: the unsaved text changed during a remote add: {a(s['editor'] and s['editor']['value'])}")
            check(P, after["id"] == "calNoteText" and after["start"] == before["start"] and after["end"] == before["end"], f"F2: the focus / selection moved: {before['id']}/{before['start']}-{before['end']} -> {after['id']}/{after['start']}-{after['end']}")
            self.wait_marker(pa, "person", date, "3", row)
        with Section(P, "F3/remote-edit-and-delete"):
            cur = db.scalar("SELECT Version FROM CalendarCellNotes WHERE Id = ?", (nid,))
            res = self.post(e, "NoteEdit", {"noteId": nid, "text": self.tag("F note edited by the employee"), "baseVersion": cur})
            check(P, res["status"] == 200, f"F3: the remote edit answered {res['status']}")
            ui.wait_fn(pa, NOTE_TEXT_JS, arg=[nid, self.tag("F note edited by the employee")], timeout=20000)
            n = self.note_by_id(self.panel(pa), nid)
            check(P, n["edited"] is not None and self.en["CellNotes_Edited"] in n["edited"], f"F3: no 'edited' mark after the remote edit: {a(n['edited'])}")
            s = self.panel(pa)
            check(P, s["editor"] is not None and s["editor"]["value"] == typed and (pa.evaluate(self.ACTIVE_JS) or {}).get("id") == "calNoteText", "F3: the unsaved text / focus did not survive the remote edit")
            res = self.api_delete(e, nid)
            check(P, res["status"] == 200, f"F3: the remote delete answered {res['status']}")
            ui.wait_fn(pa, NOTE_DELETED_JS, arg=nid, timeout=20000)
            n = self.note_by_id(self.panel(pa), nid)
            check(P, n["text"] is None and n["actions"] == ["history"], f"F3: the remotely deleted note shows {a((n['text'], n['actions']))}")
            self.wait_marker(pa, "person", date, "2", row)
            s = self.panel(pa)
            check(P, s["editor"] is not None and s["editor"]["value"] == typed, "F3: the unsaved text did not survive the remote delete")
            check(P, ui.doc_origin(pa) == origin, "F3: the page loaded a new document during the remote changes")
            pa.click(ASIDE + " [data-act=cancel]")
            pa.wait_for_selector(".modal--feedback.is-open", timeout=5000)
            self.confirm_dialog(pa, ok=True)
        with Section(P, "F4/the-edited-note-is-deleted-elsewhere"):
            mine = self.notes["F0"]
            self.start_edit(pa, mine)
            text = self.tag("F4 my unsaved edit")
            pa.fill("#calNoteText", text)
            res = self.post(w, "NoteDelete", {"noteId": mine}, key="s2")
            check(P, res["status"] == 200, f"F4: the second session's delete answered {res['status']}")
            ui.wait_fn(pa, "() => !!document.querySelector('#calCellNotesAside .cal-note-gone')", timeout=20000)
            s = self.panel(pa)
            check(P, s["editor"] is not None and s["editor"]["gone"] and s["editor"]["value"] == text, f"F4: the 'gone' state / typed text: {a(s['editor'])}")
            check(P, pa.evaluate("() => { const g = document.querySelector('#calCellNotesAside .cal-note-gone'); return g && g.getAttribute('role'); }") == "alert", "F4: the 'gone' notice is not role=alert")
            check(P, pa.evaluate("() => !!document.querySelector('#calCellNotesAside [data-act=addAsNew]')"), "F4: no 'add as new' button offers to keep the typed text")
            pa.click(ASIDE + " [data-act=cancel]")
            pa.wait_for_selector(".modal--feedback.is-open", timeout=5000)
            self.confirm_dialog(pa, ok=True)
            self.close_panel(pa)
        with Section(P, "F5/marker-follows-with-the-panel-closed"):
            date2 = d["d4"]
            # a cell with no notes yet: the other session writes the first one, then removes it again
            n_first = self.new_note(e, sc, "person", date2, i.subject, "F5 first note on a quiet cell", "F5")
            ui.wait_fn(pa, MARKER_IS_JS, arg=[self.marker_sel("person", date2, row), "1"], timeout=20000)
            check(P, ui.doc_origin(pa) == origin, "F5: the page loaded a new document when a marker appeared")
            self.api_delete(e, n_first)
            ui.wait_fn(pa, "(sel) => !document.querySelector(sel)", arg=self.marker_sel("person", date2, row), timeout=20000)

    # ----------------------------------------------------------------------------------------------------------------
    # G - /Calendar/Notes
    # ----------------------------------------------------------------------------------------------------------------
    PAGE_BANNER_JS = """() => { const b = document.querySelector('#calNotesPage > .cal-notes-banner'); return b ? b.textContent.replace(/\\s+/g, ' ').trim() : null; }"""

    def notes_page(self, page, scope, kind, date, target, add=False, timeout=15000):
        resp = ui.goto(page, self.notes_url(scope, kind, date, target, add), expect_ok=False)
        if resp is not None and resp.status == 200:
            page.wait_for_selector("#calNotesPageRoot", timeout=timeout)
            self.wait_loaded(page, timeout=timeout)
        return resp

    def case_g(self):
        P = self.problems["G"]
        i, d, sc = self.ids, self.d, self.scope
        w, e, third, t = PERSONAS["writer"], PERSONAS["author2"], PERSONAS["third"], PERSONAS["teamonly"]
        if "Do1" not in self.notes:
            raise AssertionError("G needs the fixtures of case D (run cases D,G together)")
        with Section(P, "G1/the-page-lists-the-cell"):
            for persona in (w, e, third):
                page = self.page(persona, "g")
                resp = self.notes_page(page, sc, "header", d["d4"], 0)
                check(P, resp.status == 200, f"G1 {persona}: the page answered {resp.status}")
                s = self.panel(page)
                check(P, s["surface"] == "page" and s["asideVisible"] == 0, f"G1 {persona}: surface {s['surface']}")
                listed = {n["id"] for n in s["notes"]}
                want = {self.notes[n] for n in ("Do1", "Do2", "De1", "De2", "De3")}
                check(P, want <= listed, f"G1 {persona}: the page lists {sorted(listed)}, expected at least {sorted(want)}")
                for name in ("Do1", "Do2", "De1", "De2", "De3"):
                    n = self.note_by_id(s, self.notes[name])
                    if n:
                        check(P, n["actions"] == self.expected_actions(persona, name), f"G1 {persona}: {name} offers {n['actions']} on the page, the rules give {self.expected_actions(persona, name)}")
                        if n["deleted"]:
                            check(P, n["text"] is None, f"G1 {persona}: the page shows the text of the deleted note {name}")
                idn = s["identity"] or {}
                check(P, bool(idn.get("date") and idn.get("calendar") and idn.get("row")), f"G1 {persona}: the identity block is {a(idn)}")
                check(P, s["title"] == self.en["CellNotes_Title"], f"G1 {persona}: the page title is {a(s['title'])}")
                back = page.evaluate("() => document.getElementById('calNotesBack') && document.getElementById('calNotesBack').getAttribute('href')")
                check(P, back == "/Calendar/Shifts", f"G1 {persona}: the back link is {back}")
                self.ev.setdefault("g", {})[persona] = {"notes": sorted(listed), "h1": page.evaluate("() => document.querySelectorAll('h1').length")}
            h1s = self.ev["g"][w]["h1"]
            if h1s != 1:
                self.finding("F-G-TWO-H1", "low", f"/Calendar/Notes has {h1s} h1 elements (the layout title and the page title): one page, one h1 is the usual rule.", where="G1")
        with Section(P, "G2/add-and-back-link"):
            page = self.page(w, "g")
            resp = self.notes_page(page, sc, "header", d["d4"], 0, add=True)
            check(P, resp.status == 200, f"G2: add=1 answered {resp.status}")
            ui.wait_fn(page, "() => !!document.getElementById('calNoteText')", timeout=8000)
            s = self.panel(page)
            check(P, s["editor"] is not None and s["editor"]["mode"] == "new" and s["editor"]["focused"], f"G2: add=1 did not open a focused new-note editor: {a(s['editor'])}")
            page.fill("#calNoteText", self.tag("G2 added on the page"))
            with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/Note" in r.url) as info:
                page.click("#calNotesPageRoot [data-act=save]")
            check(P, info.value.status == 201, f"G2: saving on the page answered {info.value.status}")
            page.wait_for_selector("#calNotesPageRoot li.cal-note", timeout=8000)
            rows = db.q("SELECT Id FROM CalendarCellNotes WHERE Text = ?", (self.tag("G2 added on the page"),))
            check(P, len(rows) == 1, f"G2: {len(rows)} notes stored")
            for r_ in rows:
                self.note_ids.append(r_["Id"])
            # the save is applied (the editor is gone) before the user leaves: a Back pressed while the save is still being applied is rightly asked about by the unload warning
            ui.wait_fn(page, "() => !document.getElementById('calNoteText') && !(window.CalendarEditGuard && window.CalendarEditGuard.hasUnsavedWork())", timeout=10000)
            page.click("#calNotesBack")
            page.wait_for_url("**/Calendar/Shifts**", timeout=15000)
            check(P, ui.path_of(page.url) == "/Calendar/Shifts", f"G2: the back link led to {page.url}")
        with Section(P, "G3/source-link-and-team-projection"):
            osc = "overview:1"
            self.notes["G3"] = self.new_note(w, osc, "person", d["d4"], i.subject, "G3 overview note on a listed person", "G3")
            self.notes["G3h"] = self.new_note(w, osc, "person", d["d4"], 61, "G3 overview note on a hidden person", "G3h")
            page = self.page(w, "g")
            resp = self.notes_page(page, osc, "person", d["d4"], i.subject)
            s = self.panel(page)
            check(P, resp.status == 200 and s["source"] == "/Calendar/Overview", f"G3: the writer's page has source link {s['source']} (status {resp.status})")
            banner_w = page.evaluate(self.PAGE_BANNER_JS)
            check(P, banner_w is None, f"G3: the writer's page shows a read-only banner: {a(banner_w)}")
            pt = self.page(t, "g")
            resp = self.notes_page(pt, osc, "person", d["d4"], i.subject)
            s = self.panel(pt)
            check(P, resp.status == 200, f"G3: the Team-only viewer's page for a listed person answered {resp.status}")
            banner_t = pt.evaluate(self.PAGE_BANNER_JS)
            check(P, banner_t in (self.en["CellNotes_ReadOnly"], self.he["CellNotes_ReadOnly"]), f"G3: the read-only banner of the Team-only viewer is {a(banner_t)}")
            check(P, s["source"] is None and not s["add"] and not s["editor"], f"G3: the Team-only viewer is offered source={s['source']} add={s['add']}")
            n = self.note_by_id(s, self.notes["G3"])
            check(P, n is not None and n["actions"] == ["history"], f"G3: the listed person's note offers {a(n and n['actions'])} to the Team-only viewer")
            # a hidden person: the page is the same as for an unknown id; the note and the name never appear
            names = [db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (uid,)) for uid in (61, 66)]
            resp61 = self.notes_page(pt, osc, "person", d["d4"], 61)
            body61 = pt.evaluate("() => document.body.innerText")
            html61 = pt.content()
            resp_unk = self.notes_page(pt, osc, "person", d["d4"], 999999)
            body_unk = pt.evaluate("() => document.body.innerText")
            check(P, (resp61.status if resp61 else None) == (resp_unk.status if resp_unk else None), f"G3: a hidden person's page answers {resp61 and resp61.status}, an unknown id's {resp_unk and resp_unk.status}")
            leaked = self.tag("G3 overview note on a hidden person") in body61 or self.tag("G3 overview note on a hidden person") in html61
            if leaked:
                self.finding("F-G-TEAM-PAGE-LEAK", "high", "/Calendar/Notes for the Team-only viewer shows the note text of a person the Team page does not list (the page renders what GET Cell returns; same root cause as the Cell oracle, SEC-1).", where="G3")
            check(P, not leaked, "G3: the hidden person's note text appears on the page of the Team-only viewer")
            check(P, names[0] not in body61 and names[0] not in html61, "G3: the hidden person's name appears on the page of the Team-only viewer")
            if resp61 and resp61.status == 200:
                s61 = self.panel(pt)
                row61 = (s61["identity"] or {}).get("row")
                check(P, row61 in (self.en["CellNotes_RowUnavailable"], self.he["CellNotes_RowUnavailable"]), f"G3: the hidden person's row label is {a(row61)}")
                check(P, not s61["notes"], f"G3: the Team-only viewer's page lists {len(s61['notes'])} notes of a hidden person")
        with Section(P, "G4/many-notes-and-the-empty-state"):
            src = self.notes["Do1"]
            wd = self.d["w2"]
            label = self.label
            cols = ("ScopeKey, CalendarKey, TabId, TabNameEn, TabNameHe, CalendarKind, MoleculeId, JobTypeId, AreaId, DeskCompanyId, AnchorKind, Date, TargetId, SubjectUserId, ShiftTypeId, "
                    "AuthorUserId, Text, Version, CreatedAt, UpdatedAt, DeletedAt, DeletedByUserId, DeletionKind")
            sel = ("s.ScopeKey, s.CalendarKey, s.TabId, s.TabNameEn, s.TabNameHe, s.CalendarKind, s.MoleculeId, s.JobTypeId, s.AreaId, s.DeskCompanyId, s.AnchorKind, ?, s.TargetId, s.SubjectUserId, s.ShiftTypeId, "
                   "s.AuthorUserId, ? || ' G4 note ' || seq.n, 1, s.CreatedAt, s.CreatedAt, NULL, NULL, NULL")
            sql = (f"INSERT INTO CalendarCellNotes ({cols}) WITH RECURSIVE seq(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM seq WHERE n < 100) "
                   f"SELECT {sel} FROM (SELECT * FROM CalendarCellNotes WHERE Id = ?) s, seq")
            count, _ = db.fixture_write(sql, (wd, label, src), label=label)
            check(P, count == 100, f"G4: the fixture inserted {count} notes")
            page = self.page(w, "g")
            import time
            t0 = time.monotonic()
            resp = self.notes_page(page, sc, "header", wd, 0)
            took = time.monotonic() - t0
            s = self.panel(page)
            check(P, resp.status == 200 and len([n for n in s["notes"] if not n["deleted"]]) == 100, f"G4: the page lists {len(s['notes'])} notes of 100 (status {resp.status})")
            geo = page.evaluate("() => ({ docSW: document.documentElement.scrollWidth, docCW: document.documentElement.clientWidth, h: document.documentElement.scrollHeight })")
            check(P, geo["docSW"] <= geo["docCW"] + 1, f"G4: 100 notes made the page scroll sideways: {geo}")
            self.note("many-notes", count=len(s["notes"]), loadSeconds=round(took, 1), pageHeight=geo["h"])
            # an empty cell: the empty state
            page2 = self.page(w, "g")
            empty_date = d["w3"]
            resp = self.notes_page(page2, sc, "header", empty_date, 0)
            s = self.panel(page2)
            check(P, resp.status == 200 and not s["notes"] and s["empty"] and s["emptyText"] == self.en["CellNotes_NoNotes"], f"G4: the empty cell shows {a((s['empty'], s['emptyText'], len(s['notes'])))}")
        with Section(P, "G5/malformed-and-foreign-queries"):
            page = self.page(w, "g")
            refs = {}
            bad = {"badDate": self.notes_url(sc, "header", "2026-02-30", 0), "badKind": self.notes_url(sc, "nonsense", d["d4"], 0), "badScope": self.notes_url("shifts:x:y", "header", d["d4"], 0),
                   "headerWithTarget": self.notes_url(sc, "header", d["d4"], 5), "personZero": self.notes_url(sc, "person", d["d4"], 0), "addTwo": self.notes_url(sc, "header", d["d4"], 0) + "&add=2",
                   "unknownScope": self.notes_url("shifts:999:1", "header", d["d4"], 0)}
            for k, path in bad.items():
                refs[k] = self.page_get(page, path, deliberate=(404,))
                check(P, refs[k]["status"] == 404, f"G5: {k} answered {refs[k]['status']} (expected 404)")
            for k in bad:
                diff = differences(refs["unknownScope"], refs[k])
                check(P, not diff, f"G5: the 404 for {k} differs from the one for an unknown scope: {diff}")

    # ----------------------------------------------------------------------------------------------------------------
    # H - keyboard and accessibility
    # ----------------------------------------------------------------------------------------------------------------
    FOCUSABLES_JS = """() => { const root = document.getElementById('calCellNotesAside'); if (!root) return null;
      const sel = 'a[href], button:not([disabled]), textarea:not([disabled]), input:not([disabled]), select:not([disabled]), [tabindex]';
      return Array.from(root.querySelectorAll(sel)).filter(e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(e).visibility !== 'hidden'; })
        .map(e => ({ tag: e.tagName, act: e.getAttribute('data-act'), id: e.id || null, tabindex: e.getAttribute('tabindex'), name: (e.getAttribute('aria-label') || e.textContent || '').trim().slice(0, 40) })); }"""

    RING_JS = r"""() => { const e = document.activeElement; if (!e || e === document.body) return null; const cs = getComputedStyle(e);
      """ + COLOR_JS + r"""
      const bg = effBg(e.parentElement || e); const oc = parseColor(cs.outlineColor);
      const ow = parseFloat(cs.outlineWidth) || 0;
      return { tag: e.tagName, act: e.getAttribute('data-act'), id: e.id || null, outlineStyle: cs.outlineStyle, outlineWidth: ow, outlineOffset: cs.outlineOffset, outlineColor: oc, boxShadow: cs.boxShadow,
               focusVisible: e.matches(':focus-visible'), bg: bg }; }"""

    def case_h(self):
        P = self.problems["H"]
        i, d, sc = self.ids, self.d, self.scope
        w, e = PERSONAS["writer"], PERSONAS["author2"]
        with Section(P, "H0/fixtures"):
            if "Do1" not in self.notes:
                raise AssertionError("H needs the fixtures of case D (run cases D,H together)")
            self.notes["Hm1"] = self.new_note(w, sc, "header", d["d6"], 0, "H mixed שלום hello", "Hm1", label_last=True)        # first strong character: Latin
            self.notes["Hm2"] = self.new_note(w, sc, "header", d["d6"], 0, "שלום עולם hello", "Hm2", label_last=True)        # first strong character: Hebrew
        self.h_keyboard(P)
        self.h_roles_ring(P)
        self.h_axe(P)
        self.h_contrast(P)
        self.h_rtl(P)
        self.h_touch_and_dock(P)

    def h_keyboard(self, P):
        i, d, sc = self.ids, self.d, self.scope
        w = PERSONAS["writer"]
        row = f"user-{i.subject}"
        with Section(P, "H1/keyboard-path"):
            page = self.page(w, "h")
            ui.goto(page, self.shifts_url())
            self.require_feature(page)
            # 1. Shift+F2 on a focused cell opens the panel for that cell; the editor takes the focus when the cell has no notes
            s = self.open_by_key(page, row, d["d6"])
            check(P, s["asideVisible"] == 1 and s["editor"] is not None and s["editor"]["focused"], f"H1: Shift+F2 on an empty person cell: panel {s['asideVisible']}, editor {a(s['editor'])}")
            page.click(ASIDE + " [data-act=cancel]")
            if page.evaluate("() => !!document.querySelector('.modal--feedback.is-open')"):
                self.confirm_dialog(page, ok=True)
            # 2. a cell with notes: tab order = the DOM order, no positive tabindex, no trap
            s = self.open_by_marker(page, "header", d["d4"])
            nid = self.notes["Do1"]
            page.evaluate("() => document.getElementById('calCellNotesAside').focus()")
            order = page.evaluate(self.FOCUSABLES_JS)
            self.ev.setdefault("h", {})["focusables"] = order
            check(P, len(order) >= 8, f"H1: only {len(order)} focusable controls in the panel of a cell with five notes")
            check(P, order and all(x["tabindex"] in (None, "0", "-1") for x in order), f"H1: positive tabindex inside the panel: {a([x for x in order if x['tabindex'] not in (None, '0', '-1')])}")
            seen = []
            for _ in range(len(order) + 8):
                page.keyboard.press("Tab")
                f = page.evaluate(FOCUS_JS)
                if not f:
                    break
                seen.append((f["inAside"], f["tag"], f["id"], f["tabindex"]))
                if not f["inAside"]:
                    break
            reached = [s_ for s_ in seen if s_[0]]
            check(P, any(not x[0] for x in seen), f"H1: Tab never left the panel after {len(seen)} presses (a keyboard trap?)")
            check(P, len(reached) >= len([x for x in order if x["tabindex"] != "-1"]) - 1, f"H1: Tab reached {len(reached)} of {len(order)} focusable controls of the panel")
            # 3. Enter on a Delete button asks, Escape answers 'no', the note stays and the focus comes back to the button
            page.focus(btn_sel(nid, "delete"))
            page.keyboard.press("Enter")
            page.wait_for_selector(".modal--feedback.is-open", timeout=5000)
            focus_in_dialog = page.evaluate("() => !!document.activeElement && !!document.activeElement.closest('.modal--feedback.is-open')")
            check(P, focus_in_dialog, "H1: the delete question does not take the keyboard focus")
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => !document.querySelector('.modal--feedback.is-open')", timeout=5000)
            check(P, row_of(nid)["DeletedAt"] is None, "H1: Escape on the delete question deleted the note")
            f = page.evaluate(FOCUS_JS)
            self.note("focus-after-delete-question-escape", active=self.panel(page)["active"])
            check(P, f and f["inAside"], f"H1: after answering the delete question 'no' the keyboard focus is on {a(f and (f['tag'], f['cls']))}, not back in the panel")
            if not (f and f["inAside"]):
                self.finding("F-H-FOCUS-AFTER-DELETE-QUESTION", "medium", "After Escape on the 'Delete this note?' question the keyboard focus is on <body>: it is not returned to the Delete button, so a keyboard user loses the place in the panel "
                             "(WCAG 2.4.3). The module's own comment on afterWrite() says it handles 'a dialog was answered no'; here it does not restore the focus.", where="H1")
            page.focus(btn_sel(nid, "delete"))
            # 4. Ctrl+Enter saves from the editor
            page.click(ASIDE + " [data-act=add]")
            page.wait_for_selector("#calNoteText")
            page.fill("#calNoteText", self.tag("H1 saved with the keyboard"))
            posts = PostWatch(page)
            try:
                with page.expect_response(lambda r: r.request.method == "POST" and "/Annotations/Note" in r.url) as info:
                    page.keyboard.press("Control+Enter")
                check(P, info.value.status == 201, f"H1: Ctrl+Enter answered {info.value.status}")
            finally:
                posts.stop()
            for r_ in db.q("SELECT Id FROM CalendarCellNotes WHERE Text = ?", (self.tag("H1 saved with the keyboard"),)):
                self.note_ids.append(r_["Id"])
            ui.wait_fn(page, "() => !document.getElementById('calNoteText')", timeout=10000)          # the save is applied: the editor is gone, nothing is left to ask about
            # 5. the history opens by key and Escape closes it (the panel stays), then Escape closes the panel
            page.focus(btn_sel(nid, "history"))
            page.keyboard.press("Enter")
            ui.wait_fn(page, "() => !!document.querySelector('#calCellNotesAside .cal-notes-history')", timeout=8000)
            page.keyboard.press("Escape")
            ui.wait_fn(page, "() => !document.querySelector('#calCellNotesAside .cal-notes-history')", timeout=5000)
            f = page.evaluate(FOCUS_JS)
            check(P, f and f["inAside"] and f["tag"] == "BUTTON", f"H1: Escape on the history leaves the focus on {a(f)} (expected the History button)")
            check(P, not page.evaluate(CLOSED_JS), "H1: Escape on the history closed the whole panel")
            page.keyboard.press("Escape")
            try:
                ui.wait_fn(page, CLOSED_JS, timeout=8000)
            except PlaywrightTimeout:
                st = page.evaluate("""() => ({ modal: !!document.querySelector('.modal--feedback.is-open'), editor: !!document.getElementById('calNoteText'), history: !!document.querySelector('#calCellNotesAside .cal-notes-history'),
                    hidden: (document.getElementById('calCellNotesAside') || {}).hidden, active: document.activeElement ? document.activeElement.tagName + '.' + document.activeElement.className : null })""")
                check(P, False, f"H1: the last Escape did not close the panel within 8 s: {a(st)}")
            f = page.evaluate(FOCUS_JS)
            check(P, f and f["marker"], f"H1: after the last Escape the focus is {a(f)} (expected the marker that opened the panel)")

    def h_roles_ring(self, P):
        d = self.d
        w = PERSONAS["writer"]
        with Section(P, "H2/roles-names-and-focus-ring"):
            page = self.page(w, "h")
            ui.goto(page, self.shifts_url())
            s = self.open_by_marker(page, "header", d["d4"])
            facts = page.evaluate("""() => { const a = document.getElementById('calCellNotesAside'); const q = (s) => a.querySelector(s);
              const nameOf = (e) => { if (!e) return null; const l = e.getAttribute('aria-labelledby'); if (l) { const t = document.getElementById(l.split(' ')[0]); return t ? t.textContent.trim() : null; } return e.getAttribute('aria-label'); };
              const label = (e) => { if (!e) return null; const f = e.id ? document.querySelector('label[for="' + e.id + '"]') : null; return f ? f.textContent.trim() : nameOf(e); };
              return { tag: a.tagName, role: a.getAttribute('role'), name: nameOf(a), hidden: a.hidden, tabindex: a.getAttribute('tabindex'),
                       closeName: q('.cal-notes-panel__close') ? (q('.cal-notes-panel__close').getAttribute('aria-label') || q('.cal-notes-panel__close').textContent.trim()) : null,
                       headingLevels: Array.from(a.querySelectorAll('h1,h2,h3,h4,h5,h6')).map(h => h.tagName),
                       lists: a.querySelectorAll('ul').length, liCount: a.querySelectorAll('li').length,
                       live: Array.from(a.querySelectorAll('[aria-live], [role=status], [role=alert]')).map(e => (e.getAttribute('role') || '') + '/' + (e.getAttribute('aria-live') || '')),
                       actionNames: Array.from(a.querySelectorAll('.cal-note__actions button')).slice(0, 4).map(b => ({ text: b.textContent.trim(), describedby: b.getAttribute('aria-describedby'), target: b.getAttribute('aria-describedby') && !!document.getElementById(b.getAttribute('aria-describedby')) })),
                       unlabelled: Array.from(a.querySelectorAll('button, a[href], textarea, input')).filter(e => !((e.getAttribute('aria-label') || e.textContent || '').trim() || label(e))).length,
                       marker: (document.querySelector('.cal-notes-marker') || {}).outerHTML ? { role: document.querySelector('.cal-notes-marker').tagName, label: document.querySelector('.cal-notes-marker').getAttribute('aria-label') } : null }; }""")
            self.ev.setdefault("h", {})["roles"] = facts
            check(P, facts["role"] in ("complementary", "dialog", "region") or facts["tag"] == "ASIDE", f"H2: the panel role is {facts['role']} ({facts['tag']})")
            check(P, bool(facts["name"]) and self.en["CellNotes_Title"] in (facts["name"] or ""), f"H2: the panel's accessible name is {a(facts['name'])}")
            check(P, facts["closeName"] and facts["closeName"] == self.en["CellNotes_Close"], f"H2: the close button's name is {a(facts['closeName'])}, expected {a(self.en['CellNotes_Close'])}")
            check(P, facts["unlabelled"] == 0, f"H2: {facts['unlabelled']} controls of the panel have no accessible name")
            check(P, facts["lists"] >= 1 and facts["liCount"] >= 1, "H2: the notes are not list items")
            check(P, any(x for x in facts["live"]), f"H2: no status / alert live region in the panel: {facts['live']}")
            check(P, all(x["describedby"] and x["target"] for x in facts["actionNames"]), f"H2: a note action does not name the note it acts on: {a(facts['actionNames'])}")
            check(P, facts["headingLevels"] and facts["headingLevels"][0] == "H2" and "H1" not in facts["headingLevels"], f"H2: the panel's headings are {facts['headingLevels']} (an aside starts at h2, never h1)")
            check(P, facts["marker"] and "Notes" in (facts["marker"]["label"] or ""), f"H2: the marker's name is {a(facts['marker'])}")
            # the focus ring, reached by the keyboard
            rings = {}
            page.evaluate("() => document.getElementById('calCellNotesAside').focus()")
            for step in range(12):
                page.keyboard.press("Tab")
                r = page.evaluate(self.RING_JS)
                if r is None:
                    continue
                key = r["act"] or r["id"] or r["tag"]
                rings[key] = r
                if not page.evaluate("() => !!document.activeElement.closest('#calCellNotesAside')"):
                    break
            self.ev["h"]["rings"] = {k: {kk: vv for kk, vv in v.items() if kk != "bg"} for k, v in rings.items()}
            check(P, len(rings) >= 3, f"H2: only {len(rings)} controls could be focused by Tab")
            for key, r in rings.items():
                if not (r["tag"] == "BUTTON" or r["tag"] == "TEXTAREA" or r["tag"] == "A"):
                    continue
                visible = (r["outlineStyle"] not in ("none", "hidden") and r["outlineWidth"] >= 1.5) or (r["boxShadow"] not in (None, "none"))
                check(P, r["focusVisible"] and visible, f"H2: the keyboard focus ring of {key} is not visible (outline {r['outlineStyle']} {r['outlineWidth']}px, shadow {r['boxShadow']})")
                if r["outlineColor"] and r["outlineStyle"] not in ("none", "hidden") and r["outlineWidth"] >= 1.5:
                    rr = ratio({"fg": r["outlineColor"][:3], "bg": r["bg"]})
                    check(P, rr is not None and rr >= 3.0, f"H2: the focus ring of {key} has contrast {rr} against its background (need 3:1)")
            self.close_panel(page)

    def h_axe(self, P):
        d = self.d
        w = PERSONAS["writer"]
        for culture, lang in (("en-US", "EN"), ("he-IL", "HE")):
            for width, surface in ((1440, "aside"), (412, "page")):
                with Section(P, f"H3/axe-{lang}-{width}"):
                    key = f"axe-{lang}-{width}"
                    page = self.page(w, key, culture=culture, bypass_csp=True, viewport={"width": width, "height": 900})
                    if surface == "aside":
                        ui.goto(page, self.shifts_url())
                        self.require_feature(page)
                        self.open_by_marker(page, "header", d["d4"])
                        selector = ASIDE
                    else:
                        resp = self.notes_page(page, self.scope, "header", d["d4"], 0)
                        selector = "#calNotesPage"
                    check(P, page.query_selector(selector) is not None, f"H3 {lang} {width}px: {selector} is not on the page (nothing for axe to check)")
                    with self.allow_axe(page):        # axe's own stylesheet re-reads 404 (see allow_axe); nothing else is allowed
                        res = ui.run_axe(page, selector)
                    bad = [v for v in res["violations"] if v["impact"] in ("serious", "critical")]
                    self.ev.setdefault("h", {}).setdefault("axe", {})[f"{lang}-{width}"] = res
                    check(P, not bad, f"H3 {lang} {width}px: axe serious/critical violations in {selector}: {a(bad)}")
                    # with the editor open and a history open too (more states in one pass)
                    if surface == "aside":
                        page.click(ASIDE + " [data-act=add]")
                        page.wait_for_selector("#calNoteText")
                        with self.allow_axe(page):
                            res = ui.run_axe(page, selector)
                        bad = [v for v in res["violations"] if v["impact"] in ("serious", "critical")]
                        check(P, not bad, f"H3 {lang} {width}px (editor open): axe serious/critical violations: {a(bad)}")
                        page.click(ASIDE + " [data-act=cancel]")
                        if page.evaluate("() => !!document.querySelector('.modal--feedback.is-open')"):
                            self.confirm_dialog(page, ok=True)
                        self.close_panel(page)
                    self.drop_page(w, key)

    CONTRAST_JS = r"""() => {
      """ + COLOR_JS + r"""
      const a = document.getElementById('calCellNotesAside'); if (!a) return null;
      const pick = (sel) => Array.from(a.querySelectorAll(sel)).filter(e => e.textContent.trim() && e.getBoundingClientRect().width > 0);
      const groups = { title: '.cal-notes-panel__title', calendar: '.cal-notes-panel__calendar', level: '.cal-notes-panel__level', date: '.cal-notes-panel__date', row: '.cal-notes-panel__row',
        sectionTitle: '.cal-notes-section__title', author: '.cal-note__author', time: '.cal-note__time', edited: '.cal-note__edited', text: '.cal-note__text', deleted: '.cal-note__deleted', hidden: '.cal-note__hidden',
        btn: '.cal-notes-btn:not(.cal-notes-btn--primary):not(.cal-notes-btn--danger)', btnPrimary: '.cal-notes-btn--primary', btnDanger: '.cal-notes-btn--danger', empty: '.cal-notes-empty', status: '.cal-notes-status',
        banner: '.cal-notes-banner', error: '.cal-note-editor__error', counter: '.cal-note-editor__counter', label: '.cal-note-editor__label', historyTitle: '.cal-notes-history__title', revKind: '.cal-rev__kind',
        revText: '.cal-rev__text', revHidden: '.cal-rev__hidden', source: '.cal-notes-source', close: '.cal-notes-panel__close', textarea: '.cal-note-editor__text' };
      const out = {};
      for (const [k, sel] of Object.entries(groups)) { const els = pick(sel); if (els.length === 0) { const tx = Array.from(a.querySelectorAll(sel)).filter(e => e.tagName === 'TEXTAREA'); if (!tx.length) continue; els.push(...tx); }
        out[k] = els.slice(0, 3).map(e => { const p = pairOf(e); return p ? { fg: p.fg, bg: p.bg, size: parseFloat(getComputedStyle(e).fontSize), weight: getComputedStyle(e).fontWeight } : null; }).filter(Boolean); }
      const marker = document.querySelector('.cal-notes-marker'); if (marker) { const p = pairOf(marker); if (p) out.marker = [{ fg: p.fg, bg: p.bg, size: parseFloat(getComputedStyle(marker).fontSize), weight: getComputedStyle(marker).fontWeight }]; }
      return { pairs: out, theme: document.documentElement.getAttribute('data-theme'), asideBg: effBg(a) }; }"""

    def h_contrast(self, P):
        d, sc = self.d, self.scope
        w = PERSONAS["writer"]
        with Section(P, "H4/contrast-light-and-dark"):
            page = self.page(w, "h")
            ui.goto(page, self.shifts_url())
            self.open_by_marker(page, "header", d["d4"])
            # a state that shows the optional parts too: an editor with an over-limit text (error + counter) and a history
            page.click(ASIDE + " [data-act=add]")
            page.wait_for_selector("#calNoteText")
            page.evaluate("""() => { const t = document.getElementById('calNoteText'); t.removeAttribute('maxlength'); t.value = 'x'.repeat(2005); t.dispatchEvent(new Event('input', { bubbles: true })); }""")
            page.click(ASIDE + " [data-act=save]")
            ui.wait_fn(page, "() => !!document.querySelector('#calCellNotesAside .cal-note-editor__error')", timeout=5000)
            page.click(btn_sel(self.notes["De3"], "history"))
            ui.wait_fn(page, "() => document.querySelectorAll('#calCellNotesAside li.cal-rev').length > 0", timeout=10000)
            results = {}
            for theme in ("light", "dark"):
                page.evaluate("(t) => document.documentElement.setAttribute('data-theme', t)", theme)
                ui.wait_fn(page, "(t) => document.documentElement.getAttribute('data-theme') === t", arg=theme, timeout=3000)
                res = page.evaluate(self.CONTRAST_JS)
                results[theme] = res
                low = []
                for group, pairs in res["pairs"].items():
                    for p in pairs:
                        r_ = ratio(p)
                        large = p["size"] >= 24 or (p["size"] >= 18.66 and int(p["weight"]) >= 700)
                        need = 3.0 if large else AA
                        if r_ is not None and r_ < need:
                            low.append(f"{group}={r_}")
                check(P, not low, f"H4 {theme}: text/background contrast below {AA}:1 in {low}")
            lum_light = results["light"]["asideBg"]
            lum_dark = results["dark"]["asideBg"]
            self.ev.setdefault("h", {})["contrast"] = {th: {g: [ratio(p) for p in ps] for g, ps in r_["pairs"].items()} for th, r_ in results.items()}
            if lum_light == lum_dark:
                raise common.Inconclusive("H4: setting data-theme did not change the panel's background: the dark theme could not be exercised")
            page.evaluate("() => document.documentElement.setAttribute('data-theme', 'light')")
            page.click(ASIDE + " [data-act=closeHistory]")
            page.click(ASIDE + " [data-act=cancel]")
            if page.evaluate("() => !!document.querySelector('.modal--feedback.is-open')"):
                self.confirm_dialog(page, ok=True)
            self.close_panel(page)

    def h_rtl(self, P):
        d = self.d
        w = PERSONAS["writer"]
        with Section(P, "H5/rtl-and-mixed-direction-text"):
            page = self.page(w, "rtl", culture="he-IL")
            ui.goto(page, self.shifts_url())
            self.require_feature(page)
            check(P, page.evaluate("() => document.documentElement.dir") == "rtl", "H5: the Hebrew page is not dir=rtl")
            s = self.open_by_marker(page, "header", d["d6"])
            lay = page.evaluate("""() => { const a = document.getElementById('calCellNotesAside'); const r = a.getBoundingClientRect(); const cs = getComputedStyle(document.body);
              return { l: r.left, r: r.right, vw: window.innerWidth, padL: cs.paddingLeft, padR: cs.paddingRight, docSW: document.documentElement.scrollWidth, docCW: document.documentElement.clientWidth }; }""")
            self.ev.setdefault("h", {})["rtlLayout"] = lay
            check(P, lay["l"] < 2 and lay["r"] < lay["vw"] * 0.6, f"H5: in Hebrew the aside is not docked at the left (inline end): {lay}")
            check(P, abs(float(lay["padL"][:-2]) - 416) < 1.5 and float(lay["padR"][:-2]) < 1.5, f"H5: the page padding is {lay['padL']} / {lay['padR']} (expected 416 on the left)")
            check(P, lay["docSW"] <= lay["docCW"] + 1, f"H5: the RTL panel made the page scroll sideways: {lay}")
            kinds = page.evaluate("""() => Array.from(document.querySelectorAll('#calCellNotesAside li.cal-note')).map(li => { const t = li.querySelector('.cal-note__text'); const a = li.querySelector('.cal-note__author');
                return { id: Number(li.getAttribute('data-note-id')), dir: t ? t.getAttribute('dir') : null, computed: t ? getComputedStyle(t).direction : null, textAlign: t ? getComputedStyle(t).textAlign : null,
                         text: t ? t.textContent : null, authorTag: a ? a.tagName : null }; })""")
            by_id = {k["id"]: k for k in kinds}
            m1, m2 = by_id.get(self.notes["Hm1"]), by_id.get(self.notes["Hm2"])
            check(P, m1 is not None and m2 is not None, "H5: the mixed-direction fixtures are not listed")
            if m1 and m2:
                check(P, m1["dir"] == "auto" and m2["dir"] == "auto", f"H5: the note text has dir={m1['dir']}/{m2['dir']} (expected auto)")
                check(P, m1["computed"] == "ltr" and m2["computed"] == "rtl", f"H5: the label-first note computes {m1['computed']} and the Hebrew-first one {m2['computed']} (expected ltr / rtl)")
                check(P, all(k["authorTag"] == "BDI" for k in kinds), f"H5: the author names are not isolated in <bdi>: {[k['authorTag'] for k in kinds][:4]}")
            # the time is a number-like text in an RTL page: it must stay readable (dir not forced wrong)
            tm = page.evaluate("() => { const t = document.querySelector('#calCellNotesAside .cal-note__time'); return t ? { dir: t.getAttribute('dir'), text: t.textContent } : null; }")
            self.note("rtl-time", info=tm)
            # the English panel in LTR docks at the right
            self.close_panel(page)
            self.drop_page(w, "rtl")

    def h_touch_and_dock(self, P):
        d = self.d
        w = PERSONAS["writer"]
        with Section(P, "H6/coarse-pointer-marker-and-bottom-dock"):
            page = self.page(w, "touch", viewport={"width": 412, "height": 915}, has_touch=True, is_mobile=True)
            ui.goto(page, self.shifts_url())
            self.require_feature(page)
            ms = page.evaluate(MARKERS_JS)
            self.ev.setdefault("h", {})["markerSizes"] = {"coarse412": [{"w": m["w"], "h": m["h"]} for m in ms[:4]]}
            self.note("marker-touch-target", coarsePointer=page.evaluate("() => window.matchMedia('(pointer: coarse)').matches"), sizes=sorted({(round(m["w"]), round(m["h"])) for m in ms}))
            self.limit("H6: the marker's hit area on a coarse pointer is recorded, not asserted (24 px minimum is an open owner decision; UI-02-FX2 not merged in this build)")
            self.limit("H3: axe-core's own re-read of site.css @import files 404s on every page (/My, /Calendar/Shifts and an admin page, proven by a scratch run); those 404s (8 file names, 404 only) are listed under deliberateFailures, every other failed request stays a failure")
            check(P, len(ms) >= 1, "H6: no marker on the narrow Shifts page")
            self.drop_page(w, "touch")
            for persona in (w, PERSONAS["author2"]):
                page = self.page(persona, "dock", dock=True)
                ui.goto(page, self.shifts_url())
                self.open_by_marker(page, "header", d["d4"])
                ov = page.evaluate("""() => { const a = document.getElementById('calCellNotesAside'); const ar = a.getBoundingClientRect(); const dock = document.querySelector('.bottom-dock'); if (!dock) return { dock: false };
                  const b = dock.getBoundingClientRect(); const x = Math.max(0, Math.min(ar.right, b.right) - Math.max(ar.left, b.left)); const y = Math.max(0, Math.min(ar.bottom, b.bottom) - Math.max(ar.top, b.top));
                  const occluded = []; let total = 0;
                  for (const el of a.querySelectorAll('button, a[href], textarea')) { el.scrollIntoView({ block: 'center' }); const r = el.getBoundingClientRect(); if (!r.width || !r.height) continue; total++;
                    const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2); if (!top || !(el === top || el.contains(top))) occluded.push({ act: el.getAttribute('data-act'), by: top ? (top.id || top.className || top.tagName) : null }); }
                  return { dock: true, dockRect: { l: b.left, r: b.right, t: b.top, b: b.bottom }, aside: { l: ar.left, r: ar.right, t: ar.top, b: ar.bottom }, overlapX: x, overlapY: y, controls: total, occluded: occluded }; }""")
                self.note("R135-bottom-dock-overlap", persona=persona, info=ov)
                self.ev["h"].setdefault("bottomDock", {})[persona] = ov
                if ov.get("dock") and ov.get("occluded"):
                    self.finding("F-H-R135-DOCK-OCCLUDES", "medium", f"With the shell's .bottom-dock present (LTR) its toggle ({a(ov['occluded'][0]['by'])}) sits over the aside and intercepts presses on {len(ov['occluded'])} of {ov['controls']} panel controls "
                                 f"even after scrolling them to the middle of the panel - the delete / history buttons below it cannot be pressed with a pointer (R135, known, recorded only).", where="H6")
                self.close_panel(page)
                self.drop_page(persona, "dock")

    # ----------------------------------------------------------------------------------------------------------------
    # I - served assets and console
    # ----------------------------------------------------------------------------------------------------------------
    def case_i(self):
        P = self.problems["I"]
        w = PERSONAS["writer"]
        with Section(P, "I1/served-script-and-stylesheet"):
            js = ui.served_text(SCRIPT)
            missing = [lit for lit in SCRIPT_LITERALS if lit not in js]
            check(P, not missing, f"I1: the served {SCRIPT} lacks the literals {missing}")
            self.ev.setdefault("i", {})["scriptBytes"] = len(js)
            lines = js.count("\n")
            self.ev["i"]["scriptLines"] = lines
            check(P, lines < 80 or len(js) / max(lines, 1) > 200, f"I1: the served script looks unminified ({lines} lines, {len(js)} bytes)")
            css = ui.served_text(CSS)
            for lit in (".cal-notes-panel", ".cal-notes-marker", "cal-notes-open"):
                check(P, lit in css, f"I1: the served {CSS} lacks {lit}")
        with Section(P, "I2/endpoint-headers"):
            page = self.actor(w)
            q = self.anchor_q(self.scope, "header", self.d["d4"], 0)
            for name, path in (("CellLabels", API + "CellLabels?" + q), ("Cell", API + "Cell?" + q), ("NoteHistory", API + f"NoteHistory?noteId={self.notes['Do1']}")):
                r = self.get(w, path)
                check(P, r["status"] == 200 and (r["ct"] or "").lower().startswith("application/json"), f"I2: {name} answered {r['status']} {r['ct']}")
                check(P, "no-store" in (r["cc"] or "").lower() or "no-cache" in (r["cc"] or "").lower(), f"I2: {name} cache-control is {r['cc']!r}")
            r = self.page_get(page, self.notes_url(self.scope, "header", self.d["d4"], 0))
            check(P, r["status"] == 200 and "no-store" in (r["cc"] or "").lower(), f"I2: /Calendar/Notes cache-control is {r['cc']!r}")
        with Section(P, "I3/console-and-requests-over-the-whole-run"):
            check(P, not self.console_errors, f"I3: console errors: {a(self.console_errors[:6])}")
            check(P, not self.page_errors, f"I3: page errors: {a(self.page_errors[:6])}")
            check(P, not self.csp, f"I3: CSP violations: {a(self.csp[:6])}")
            check(P, not self.unexpected, f"I3: unexpected failed requests: {a(self.unexpected[:8])}")
            check(P, not self.dialogs, f"I3: native dialogs: {a(self.dialogs[:4])}")
            self.ev.setdefault("i", {})["deliberateFailures"] = {f"{m} {p} {s}": n for (m, p, s), n in self.deliberate.items()}
            self.ev["i"]["abortedBeacons"] = self.aborted
